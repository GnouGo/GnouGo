using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    [Theory]
    [InlineData("step")]
    [InlineData("binding")]
    public void AdaptiveContributionIdentityPreservesDependenciesAcrossLocalRenames(string field)
    {
        var (state, _) = Ready(false);
        string Identity(string name, string input)
        {
            var body = new PlanningConstructionExtension { Tasks = [
                new() { Id = name, Kind = "operation", Operation = "read", Objective = name,
                    Inputs = [new("target", new() { Kind = "string", Text = input })] },
                new() { Id = "finish", Kind = "operation", Operation = "read", Objective = "Follow",
                    Inputs = [new("target", new() { Kind = "output", Source = name, Port = "next" })] }] };
            return PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, new JsonObject {
                [field] = new JsonObject { ["kind"] = "contribute",
                    ["extension"] = PlanningConstruction.Node(body, PlanningJsonContext.Default.PlanningConstructionExtension) } });
        }
        Assert.Equal(Identity("one", "seed"), Identity("renamed", "seed"));
        Assert.NotEqual(Identity("one", "seed"), Identity("one", "changed"));
    }
}
