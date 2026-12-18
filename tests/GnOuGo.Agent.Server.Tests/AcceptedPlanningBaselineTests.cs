using GnOuGo.Agent.Server.Planning;
using GnOuGo.Agent.Shared;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Planning;
using GnOuGo.Flow.Planning.Capabilities;
using System.Text.Json.Nodes;

namespace GnOuGo.Agent.Server.Tests;

public sealed class AcceptedPlanningBaselineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Parent = "workflows/qualification";

    private sealed class PastClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddDays(-7);
    }

    [Theory]
    [InlineData("saved")]
    [InlineData("wrong_hash")]
    [InlineData("unsaved")]
    [InlineData("fenced")]
    public async Task ExpiredSavedPlanIsOnlyAnInputToANewProtectedStagedImport(string variant)
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var past = new EfPlanningSessionStore(fixture, fixture.Records, new(2, new PastClock()));
        var source = Source();
        source.Yaml = "name: retained";
        source.Status = variant == "unsaved" ? PlanningStatus.Stopped : PlanningStatus.Saved;
        source.SavedAgentId = "saved-agent";
        source.ApprovedHash = variant == "wrong_hash" ? "wrong" : Assert.IsType<string>(source.ComputeArtifactHash());
        Assert.True(await past.TrySaveAsync(source, null, Ct));
        var tenant = source.Request.TenantId;
        var id = source.Request.SessionId;
        var head = await fixture.Records.GetAsync(EfPlanningSessionStore.Heads, tenant, id, "test", Ct);
        Assert.NotNull(head);
        if (variant == "fenced") await fixture.Records.UpsertAsync(EfPlanningSessionStore.Expired, tenant, id, "{}", "test", Ct);
        using var service = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), PlanningSessionLifecycleTests.AgentCatalog());
        var reference = Reference(source) with { AwaitScopedRevision = true };
        Task<PlanningSession> Start(AcceptedPlanSourceDto selected, string prompt = "") =>
            service.StartAsync(new("second", prompt) { AcceptedPlanSource = selected }, "strict", new("test-operator"), Ct);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Start(reference, "Additional request"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Start(reference with { Revision = 8 }));
        if (variant == "saved")
        {
            var staged = await Start(reference);
            Assert.NotEqual(id, staged.Request.SessionId);
            Assert.True(ServerLiveReviewWait.CanOfferScopedRevision(staged));
            Assert.Equal(0, staged.ModelCalls);
            Assert.Equal("req_0", Assert.Single(staged.Requirements!.Outcomes).Id);
            Assert.Null(staged.ApprovedHash);
            Assert.Null(staged.SavedAgentId);
        }
        else await Assert.ThrowsAsync<KeyNotFoundException>(() => Start(reference));
        Assert.Null(await service.GetAsync(id, Ct));
        await Assert.ThrowsAsync<PlanningConflictException>(() => fixture.Store.TryAcquireLeaseAsync(tenant, id, Ct));
        Assert.Equal(head.Value, (await fixture.Records.GetAsync(EfPlanningSessionStore.Heads, tenant, id, "test", Ct))!.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Review the file producer.")]
    public async Task ImportedCheckpointCanReceiveAScopedReconstructionBeforeFirstDispatch(string additional)
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var source = Source();
        Assert.True(await fixture.Store.TrySaveAsync(source, null, Ct));
        using var service = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), PlanningSessionLifecycleTests.AgentCatalog());
        var staged = await service.StartAsync(new("second", additional)
        {
            AcceptedPlanSource = Reference(source) with { AwaitScopedRevision = true }
        }, "strict", new("test-operator"), Ct);
        Assert.Equal(PlanningStatus.Stopped, staged.Status);
        Assert.Equal(source.Request.Prompt + (additional.Length == 0 ? "" : "\n\n" + additional), staged.Request.Prompt);
        Assert.Equal("req_0", Assert.Single(staged.Requirements!.Outcomes).Id);
        Assert.Equal("request:0:clause:0", Assert.Single(staged.Construction!.Compact!.RequirementSources["req_0"]));
        Assert.True(ServerLiveReviewWait.CanOfferScopedRevision(staged));
        Assert.Equal(0, staged.ModelCalls);
        Assert.Null(staged.PendingCall);
        var replacement = PlanningConstruction.Clone(staged.Plan!).Root.Tasks.Single();
        replacement.Objective = "Return the observed file reference without changing it.";
        var revised = await service.SubmitAsync(staged.Request.SessionId, new()
        {
            Kind = "revise", ExpectedRevision = staged.Revision, PreserveRequirements = true,
            Text = replacement.Objective, ReconstructedTasks = [replacement]
        }, Ct);
        Assert.Equal(PlanningConstruction.Hash(staged.Plan), PlanningConstruction.Hash(revised.Plan));
        Assert.Equal(replacement.Objective, revised.Construction!.Candidate!.Plan.Root.Tasks.Single().Objective);
        Assert.Equal(0, revised.ModelCalls);
        Assert.Null(revised.ApprovedHash);
        Assert.Equal(staged.Request.Prompt, revised.Request.Prompt);
        Assert.Equal("req_0", Assert.Single(revised.Construction.Requirements).Id);
    }

    [Fact]
    public async Task ServerCreatesIndependentlyOwnedBaselineAndReopensRequirements()
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var source = Source();
        Assert.True(await fixture.Store.TrySaveAsync(source, null, Ct));
        using var service = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), PlanningSessionLifecycleTests.AgentCatalog());
        var reference = Reference(source);
        async Task<PlanningSession> Start(AcceptedPlanSourceDto selected, PlanningDiagnosticGrant? grant = null) =>
            await service.StartAsync(new("second", "Deliver the resulting file.") { AcceptedPlanSource = selected }, "strict", grant, Ct);
        var grant = new PlanningDiagnosticGrant("test-operator");
        await Assert.ThrowsAsync<ArgumentException>(() => service.StartAsync(new("second", "") { AcceptedPlanSource = reference }, "strict", grant, Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Start(reference));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Start(reference with { SessionId = Guid.NewGuid().ToString("N") }, grant));
        await Assert.ThrowsAsync<PlanningConflictException>(() => Start(reference with { Revision = 8 }, grant));
        await Assert.ThrowsAsync<PlanningConflictException>(() => Start(reference with { PlanHash = new string('0', 64) }, grant));
        var created = await Start(reference, grant);
        var stored = Assert.IsType<PlanningSession>(await service.GetAsync(created.Request.SessionId, Ct));
        Assert.NotEqual(source.Request.SessionId, stored.Request.SessionId);
        Assert.Equal(0, stored.ModelCalls);
        Assert.Null(stored.PendingCall);
        Assert.Null(stored.ApprovedHash);
        Assert.Null(stored.ApprovalReview);
        Assert.Null(stored.SavedAgentId);
        Assert.Null(stored.Yaml);
        Assert.Null(stored.Usage);
        var checkpoint = Assert.Single(stored.Construction!.Checkpoints);
        Assert.Equal(PlanningConstruction.Hash(stored.Plan), checkpoint.PlanHash);
        Assert.Empty(checkpoint.Reviews);
        Assert.Empty(checkpoint.ClosedRequirementIds!);
        Assert.Equal("in_progress", Assert.Single(stored.Construction.Requirements).Status);
        Assert.Equal("workflows/qualification/second/input.txt", stored.Plan!.Root.Tasks[0].Outputs[0].Value.Text);
        Assert.NotEqual(reference.PlanHash, checkpoint.PlanHash);
        Assert.Contains("Deliver the resulting file.", stored.Request.Prompt);
        Assert.Equal(reference.PlanHash, stored.Request.Options[AcceptedPlanningBaseline.SourceOption]!["sourcePlanHash"]!.ToString());
        Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.Verify(stored));
        var original = Assert.IsType<PlanningSession>(await service.GetAsync(source.Request.SessionId, Ct));
        Assert.Equal(source.ApprovedHash, original.ApprovedHash);
        Assert.Equal(reference.PlanHash, PlanningConstruction.Hash(original.Plan));
    }

    [Theory]
    [InlineData("workflows/qualification/sibling/input.txt")]
    [InlineData("workflows/qualification/first/../sibling/input.txt")]
    [InlineData("../outside.txt")]
    public void RejectsWrongResourceOwnerOrTraversal(string path)
    {
        var source = Source(path);
        var target = new PlanningSession { Request = new() { TenantId = "planning-tests", Name = "second" }, Construction = new() };
        Assert.Throws<PlanningConflictException>(() => AcceptedPlanningBaseline.Prepare(target, source, Reference(source), Path.GetTempPath()));
    }

    [Fact]
    public void RejectsCrossTenantSourceBeforeRebinding()
    {
        var source = Source();
        var target = new PlanningSession { Request = new() { TenantId = "different", Name = "second" }, Construction = new() };
        Assert.Throws<PlanningConflictException>(() => AcceptedPlanningBaseline.Prepare(target, source, Reference(source), Path.GetTempPath()));
        Assert.Null(target.Request.Baseline);
    }

    [Fact]
    public async Task ServerRechecksPreviouslyResolvedCapabilities()
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var source = Source();
        source.Discovery.Resolved.Add(new() { Id = "missing", Server = "retired", Kind = "tool", Method = "old_operation",
            StepType = "mcp.call", Version = "old" });
        Assert.True(await fixture.Store.TrySaveAsync(source, null, Ct));
        using var service = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), PlanningSessionLifecycleTests.AgentCatalog());
        await Assert.ThrowsAsync<PlanningConflictException>(() => service.StartAsync(new PlanningStartDto("second", "Deliver it.")
            { AcceptedPlanSource = Reference(source) }, "strict", new("test-operator"), Ct));
        Assert.Single(await service.ListAsync(Ct));
    }

    [Theory]
    [InlineData("compatible")]
    [InlineData("implicit")]
    [InlineData("wrong_source")]
    [InlineData("wrong_destination")]
    [InlineData("changed_effect")]
    [InlineData("lost_port")]
    public async Task SchemaChangeRechecksThePinnedRuntimeAndCompilesTheImportedProducer(string variant)
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var source = Source();
        var agent = PlanningSessionLifecycleTests.AgentCatalog();
        var tools = new FakeMcpSession("Evidence");
        var schema = JsonNode.Parse("""{"type":"object","properties":{"receipt":{"type":"string"}},"required":["receipt"]}""")!.AsObject();
        async Task<PlanningCapability> Capture()
        {
            tools.WithTool("read", "Read the observed result.", JsonNode.Parse("""{"type":"object","properties":{}}"""), schema);
            return CapabilityDiscovery.Tool(tools.ServerName, (await tools.ListToolsAsync(Ct)).Single());
        }
        var original = await Capture();
        if (variant == "changed_effect") original.EffectKind = "write";
        original.Version = CapabilityContractIdentity.Version(original);
        source.Catalog!.Capabilities.Add(original);
        source.Discovery.Resolved.Add(original);
        source.Plan!.Root.Tasks.Add(new() { Id = "observation", Kind = "operation", Operation = original.Id, Objective = "Read the evidence." });
        source.Plan.Root.Outputs = [new("result", new() { Kind = "output", Source = "observation", Port = "receipt" })];
        source.Construction!.Checkpoints[0].PlanHash = PlanningConstruction.Hash(source.Plan);
        source.Construction.Checkpoints[0].TaskIds.Add("observation");
        Assert.True(await fixture.Store.TrySaveAsync(source, null, Ct));
        if (variant == "lost_port") { schema["properties"]!.AsObject().Remove("receipt"); schema.Remove("required"); }
        schema["properties"]!["sourceId"] = new JsonObject { ["type"] = "string" };
        var destination = await Capture();
        var version = CapabilityContractIdentity.Version(destination);
        var reference = Reference(source) with { AwaitScopedRevision = true, SchemaChanges = variant == "implicit" ? null :
            [new(original.Id, variant == "wrong_source" ? version : original.Version, variant == "wrong_destination" ? "missing" : version)] };
        using var service = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), agent,
            mcpFactory: new FakeMcpClientFactory(agent, tools));
        Task<PlanningSession> Start() => service.StartAsync(new("second", "Deliver the result.") { AcceptedPlanSource = reference },
            "strict", new("test-operator"), Ct);
        if (variant != "compatible")
        {
            await Assert.ThrowsAsync<PlanningConflictException>(Start);
            Assert.Single(await service.ListAsync(Ct));
            return;
        }
        var imported = await Start();
        Assert.Equal(PlanningStatus.Stopped, imported.Status);
        Assert.Equal(version, imported.Catalog!.Capabilities.Single(c => c.Id == original.Id).Version);
        Assert.Equal(version, imported.Discovery.Resolved.Single(c => c.Id == original.Id).Version);
        Assert.Equal(original.Version, imported.Request.Options[AcceptedPlanningBaseline.SourceOption]!["schemaChanges"]![0]!["sourceVersion"]!.ToString());
        Assert.Empty(imported.Construction!.Checkpoints.Single().ClosedRequirementIds!);
        Assert.Null(imported.ApprovalReview);
        Assert.Equal(0, imported.ModelCalls);
        Assert.Equal(original.Version, (await service.GetAsync(source.Request.SessionId, Ct))!.Catalog!.Capabilities.Single().Version);
    }

    [Fact]
    public async Task ServerRejectsUnresolvedProducerBeforePublishingOwner()
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var source = Source();
        source.Plan!.Root.Outputs = [new("result", new() { Kind = "output", Source = "missing", Port = "data" })];
        source.Construction!.Checkpoints[0].PlanHash = PlanningConstruction.Hash(source.Plan);
        Assert.True(await fixture.Store.TrySaveAsync(source, null, Ct));
        using var service = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), PlanningSessionLifecycleTests.AgentCatalog());
        await Assert.ThrowsAsync<PlanningConflictException>(() => service.StartAsync(new("second", "Deliver it.") { AcceptedPlanSource = Reference(source) },
            "strict", new("test-operator"), Ct));
        Assert.Single(await service.ListAsync(Ct));
    }

    private static AcceptedPlanSourceDto Reference(PlanningSession source) =>
        new(source.Request.SessionId, source.Revision, PlanningConstruction.Hash(source.Plan), Parent);

    private static PlanningSession Source(string path = "workflows/qualification/first/input.txt")
    {
        const string text = "Produce the workspace file reference.";
        var plan = new TaskPlan { Root = new() { Tasks = [new() { Id = "producer", Kind = "value", Objective = text,
            Outputs = [new("data", new() { Kind = "string", Text = path })] }] } };
        var original = new PlanningSession
        {
            Revision = 9, Status = PlanningStatus.Approved, ApprovedHash = "old-approval", ModelCalls = 3,
            Request = new() { Name = "first", TenantId = "planning-tests", Prompt = text }, Plan = plan, Catalog = new(),
            Requirements = new() { Summary = text, Outcomes = [new("req_0", text)], Inputs = [], Outputs = [] },
            Construction = new() { Compact = new() { Sources = [
                new() { Id = "request:0", Kind = "page", Text = text, Version = PlanningGraphCompiler.Fingerprint(text), Indexed = true },
                new() { Id = "request:0:clause:0", Kind = "requirement", Text = text, Version = PlanningGraphCompiler.Fingerprint(text),
                    Indexed = true, Inputs = [], Outputs = [] }], RequirementSources = new() { ["req_0"] = ["request:0:clause:0"] } },
                Checkpoints = [new() { Sequence = 1, BaseHash = PlanningConstruction.Hash(null), PlanHash = PlanningConstruction.Hash(plan),
                    TaskIds = ["producer"], RequirementIds = ["req_0"], ClosedRequirementIds = ["req_0"], Reviews = [new() { ["outcome"] = "ok" }] }] }
        };
        return original;
    }
}
