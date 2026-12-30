using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GnOuGo.AI.Core.Tests;

public sealed class NativeStreamingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task StructuredContentExcludesReasoningAndPreservesEscapesAcrossDeltas()
    {
        var spaces = new string(' ', 5000);
        string Delta(string text) => Event(new { id = "r", choices = new[] { new { index = 0, delta = new { content = text, reasoning_content = spaces } } } });
        var body = ": " + spaces + "\n\n" + Delta("{\"value\":\"quoted\\") + Delta("\"" + spaces) +
            Delta("\\\\") + Delta("\"" + spaces[..4095]) + Delta("}") +
            Event(new { id = "r", choices = new[] { new { index = 0, delta = new { }, finish_reason = "stop" } } }) +
            "data: [DONE]\n\n";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
        var assembled = await NativeStreamingResponse.ReadAsync(stream, LLMTransportResolver.ChatCompletions, new(),
            () => Task.CompletedTask, Ct, detectStructuralWhitespace: true);
        Assert.Equal("quoted\"" + spaces + "\\", JsonNode.Parse(assembled["choices"]![0]!["message"]!["content"]!.ToString())!["value"]!.ToString());
    }


    [Theory]
    [InlineData(LLMTransportResolver.Messages)]
    [InlineData(LLMTransportResolver.Responses)]
    public async Task WhitespaceStallBelongsToOneNativeOutputBlock(string protocol)
    {
        string Delta(int index, string fragment) => protocol == LLMTransportResolver.Messages
            ? Event(new { type = "content_block_delta", index, delta = new { type = "input_json_delta", partial_json = fragment } })
            : Event(new { type = "response.output_text.delta", output_index = 0, content_index = index, delta = fragment });
        string Start(int index) => Event(new { type = "content_block_start", index,
            content_block = new { type = "tool_use", id = "tool" + index, name = AnthropicLLMProvider.StructuredOutputToolName } });

        var header = protocol == LLMTransportResolver.Messages
            ? Event(new { type = "message_start", message = new { id = "r" } }) + Start(0) + Start(1)
            : "";
        var body = header + Delta(0, "{" + new string(' ', 4095)) + Delta(1, "{\"value\":\"") + Delta(0, "\t");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
        await Assert.ThrowsAsync<StructuredOutputStalledException>(() => NativeStreamingResponse.ReadAsync(
            stream, protocol, new(), () => Task.CompletedTask, Ct, detectStructuralWhitespace: true));
    }

    [Fact]
    public async Task OllamaThinkingDoesNotContributeToStructuredOutputWhitespace()
    {
        var line = JsonSerializer.Serialize(new { message = new { content = "{", thinking = new string(' ', 5000) }, done = false });
        var finish = JsonSerializer.Serialize(new { message = new { content = new string(' ', 4095) + "}" }, done = true, done_reason = "stop" });
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(line + "\n" + finish + "\n"));
        var assembled = await NativeStreamingResponse.ReadAsync(stream, LLMTransportResolver.OllamaChat, new(),
            () => Task.CompletedTask, Ct, detectStructuralWhitespace: true);
        Assert.Empty(JsonNode.Parse(assembled["message"]!["content"]!.ToString())!.AsObject());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedOllamaPaddingNeverDispatchesAgain(bool consecutive)
    {
        var journal = new Journal();
        var padding = consecutive ? new string(' ', 4096) :
            string.Concat(Enumerable.Repeat(new string(' ', 130) + "0,", 128));
        var body = string.Concat(("[" + padding).Chunk(177).Select(chunk =>
            JsonSerializer.Serialize(new { message = new { content = new string(chunk) }, done = false }) + "\n"));
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("ollama", body))));
        IDisposable Scope() => new LLMHttpRetryContext("request", journal, new() { MaxAttempts = 3, MaxUncertainRetries = 0 },
            maxStructuralWhitespaceRegenerations: 1).Activate();
        using (Scope())
            await Assert.ThrowsAsync<StructuredOutputStalledException>(() => Client(http, "ollama").CallAsync(Request(true), Ct));
        var attempt = Assert.Single(journal.State!.Attempts);
        Assert.Equal(StructuredOutputStalledException.Failure, attempt.Failure);
        Assert.NotNull(attempt.PartialBodyBase64);
        Assert.Null(attempt.AssembledBody);
        Assert.NotEqual(true, attempt.UsageKnown);
        Assert.False(StructuredOutputStalledException.IsRecordedRegeneration(attempt));
        using (Scope())
            await Assert.ThrowsAnyAsync<Exception>(() => Client(http, "ollama").CallAsync(Request(true), Ct));
        Assert.Equal(1, httpCalls(http));
    }

    [Fact]
    public async Task CompletedLengthReceiptWinsOverPaddingInTheLastDelta()
    {
        var journal = new Journal();
        var body = JsonSerializer.Serialize(new { message = new { content = "{}" + new string(' ', 4096) },
            done = true, done_reason = "length", prompt_eval_count = 35, eval_count = 1024 }) + "\n";
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("ollama", body))));
        using var scope = new LLMHttpRetryContext("request", journal, new() { MaxAttempts = 3, MaxUncertainRetries = 0 },
            maxStructuralWhitespaceRegenerations: 1).Activate();
        var response = await Client(http, "ollama").CallAsync(Request(true), Ct);
        Assert.Equal(1024, response.Usage!["completion_tokens"]!.GetValue<long>());
        var attempt = Assert.Single(journal.State!.Attempts);
        Assert.True(attempt.ProtocolComplete);
        Assert.True(attempt.UsageKnown);
        Assert.Equal("length", attempt.TerminationStatus);
        Assert.Equal(1, httpCalls(http));
    }

    [Fact]
    public void IndentationQuotedContentAndInterveningDataDoNotAccumulateAsPadding()
    {
        var monitor = new StructuralWhitespaceMonitor();
        for (var index = 0; index < 512; index++)
        {
            monitor.Observe(new string(' ', 64) + "1,\"escaped\\");
            monitor.Observe("\"" + new string(' ', 96) + "\",");
            monitor.Observe(new string('\t', 128) + "\"" + new string('v', 64) + "\",");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstOutputTimingExcludesInitialEnvelopesAndReasoningAndSurvivesColdReload(bool incomplete)
    {
        var initial = Event(new { id = "r", choices = new[] { new { index = 0, delta = new { role = "assistant", content = "", reasoning_content = "controlled reasoning" } } } });
        var body = initial + (incomplete ? "" : Fixture("openai"));
        var journal = new Journal();
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("openai", new FragmentStream(
            Encoding.UTF8.GetBytes(body), delayAt: Encoding.UTF8.GetByteCount(initial), pause: TimeSpan.FromMilliseconds(120))))));
        using (Context(journal))
        {
            if (incomplete) await Assert.ThrowsAnyAsync<Exception>(() => Client(http, "openai").CallAsync(Request(), Ct));
            else Assert.NotNull((await Client(http, "openai").CallAsync(Request(), Ct)).Usage);
        }
        var encoded = JsonSerializer.Serialize(journal.State!, LLMHttpRetryJsonContext.Default.LLMHttpRetryState);
        var observed = JsonNode.Parse(encoded)!["Attempts"]![0]!;
        if (incomplete) Assert.Null(observed["FirstOutputAtUtc"]);
        else
        {
            var first = observed["FirstOutputAtUtc"]!.GetValue<DateTimeOffset>();
            var attempt = journal.State!.Attempts[0];
            Assert.True(attempt.StartedAtUtc <= attempt.SendInvokedAtUtc);
            Assert.True(attempt.SendInvokedAtUtc <= attempt.HeadersReceivedAtUtc);
            Assert.True(attempt.HeadersReceivedAtUtc <= attempt.FirstByteAtUtc);
            Assert.True(first - journal.State!.Attempts[0].FirstByteAtUtc >= TimeSpan.FromMilliseconds(90));
            Assert.True(first <= journal.State.Attempts[0].CompletedAtUtc);
        }
        var restored = JsonSerializer.Deserialize(encoded, LLMHttpRetryJsonContext.Default.LLMHttpRetryState)!;
        Assert.Equal(encoded, JsonSerializer.Serialize(restored, LLMHttpRetryJsonContext.Default.LLMHttpRetryState));
        Assert.Equal(1, httpCalls(http));
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("copilot")]
    [InlineData("anthropic")]
    [InlineData("ollama")]
    public async Task FragmentedNativeStructuredResponseHasDurableTerminalAndFinalUsage(string type)
    {
        var journal = new Journal();
        JsonObject? sent = null;
        using var http = NewHttp(new Handler(async request =>
        {
            sent = JsonNode.Parse(await request.Content!.ReadAsStringAsync(Ct))!.AsObject();
            return Response(type, Fixture(type));
        }));
        var client = Client(http, type);
        using var context = Context(journal);
        var response = await client.CallAsync(Request(structured: true), Ct);
        Assert.True(sent!["stream"]!.GetValue<bool>());
        if (type == "ollama")
        {
            Assert.Equal(1024, sent["options"]!["num_predict"]!.GetValue<int>());
            Assert.True(JsonNode.DeepEquals(Request(structured: true).StructuredOutputSchema, sent["format"]));
        }
        if (type is "openai" or "copilot") Assert.Equal(1024, sent["max_completion_tokens"]!.GetValue<int>());
        Assert.Equal("café", response.Json!["value"]!.GetValue<string>());
        Assert.NotNull(response.Usage);
        var attempt = Assert.Single(journal.State!.Attempts);
        Assert.True(attempt.ProtocolComplete);
        Assert.True(attempt.ResponseBodyComplete);
        Assert.True(attempt.UsageKnown);
        Assert.NotNull(attempt.AssembledBody);
        Assert.Null(attempt.PartialBodyBase64);
        Assert.NotNull(attempt.FirstByteAtUtc);
        Assert.Contains("café", attempt.AssembledBody.Replace("\\u00E9", "é"));
        Assert.True(journal.Saves >= 3);
        Assert.Equal(1, httpCalls(http));
    }

    [Theory]
    [InlineData("copilot", "complete")] [InlineData("ollama", "complete")]
    [InlineData("copilot", "partial")] [InlineData("ollama", "partial")]
    [InlineData("copilot", "changed_prompt")] [InlineData("ollama", "changed_prompt")]
    [InlineData("copilot", "streaming")] [InlineData("ollama", "streaming")]
    public async Task LegacyOmittedOutputBoundPermitsOnlyExactCompletedReceiptRecovery(string type, string condition)
    {
        var provider = Provider(type); provider.RequestPolicy.StreamingMode = LLMStreamingMode.NonStreaming;
        var old = type == "ollama" ? ChatRequestBuilder.OllamaFull("deployment", "bounded") : ChatRequestBuilder.OpenAiFull("deployment", "bounded");
        var endpoint = type == "ollama" ? "https://gateway.example/v1/api/chat" : "https://gateway.example/v1/chat/completions";
        var body = type == "ollama" ? "{\"message\":{\"content\":\"old\"},\"done\":true,\"prompt_eval_count\":3,\"eval_count\":2}" : "{\"choices\":[{\"message\":{\"content\":\"old\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":2}}";
        var journal = new Journal { State = new() {
            Fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("POST\n" + endpoint + "\n" + Encoding.UTF8.GetString(old)))),
            Attempts = [new() { Id = "old-attempt", Status = condition == "partial" ? null : 200, Body = condition == "partial" ? null : body,
                PartialBody = condition == "partial" ? "partial" : null, ContentType = "application/json", ResponseBodyComplete = condition != "partial" }]
        } };
        var unchanged = JsonSerializer.Serialize(journal.State, LLMHttpRetryJsonContext.Default.LLMHttpRetryState);
        using var http = NewHttp(new Handler(_ => throw new InvalidOperationException("Receipt recovery must not dispatch.")));
        var request = Request(); if (condition == "changed_prompt") request.Prompt += " changed";
        if (condition == "streaming") provider.RequestPolicy.StreamingMode = LLMStreamingMode.Streaming;
        using var context = Context(journal);
        var client = new RoutingLLMClient(http, Options(provider));
        if (condition == "complete") Assert.Equal("old", (await client.CallAsync(request, Ct)).Text);
        else await Assert.ThrowsAnyAsync<Exception>(() => client.CallAsync(request, Ct));
        Assert.Equal(0, httpCalls(http)); Assert.Equal(0, journal.Saves);
        Assert.Equal(unchanged, JsonSerializer.Serialize(journal.State, LLMHttpRetryJsonContext.Default.LLMHttpRetryState));
    }

    [Theory]
    [InlineData("openai", "truncated")]
    [InlineData("copilot", "truncated")]
    [InlineData("anthropic", "truncated")]
    [InlineData("ollama", "truncated")]
    [InlineData("openai", "error")]
    [InlineData("copilot", "error")]
    [InlineData("anthropic", "error")]
    [InlineData("ollama", "error")]
    [InlineData("openai", "malformed")]
    [InlineData("anthropic", "malformed")]
    [InlineData("ollama", "malformed")]
    public async Task PartialStreamNeverReturnsAResponseOrRetriesEvenAcrossRecovery(string type, string failure)
    {
        var journal = new Journal();
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response(type, Fixture(type, failure)))));
        var client = Client(http, type);
        using (Context(journal))
        {
            var error = await Assert.ThrowsAsync<LLMProviderException>(() => client.CallAsync(Request(), Ct));
            Assert.Equal(1, error.AttemptCount);
            Assert.Equal(LLMProviderFailureKind.Transport, error.Kind);
        }
        var attempt = Assert.Single(journal.State!.Attempts);
        Assert.Null(attempt.Status);
        Assert.NotEqual(true, attempt.ProtocolComplete);
        Assert.NotNull(attempt.PartialBodyBase64);
        using (Context(journal)) await Assert.ThrowsAnyAsync<Exception>(() => Client(http, type).CallAsync(Request(), Ct));
        Assert.Equal(1, httpCalls(http));
        Assert.Single(journal.State!.Attempts);
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("copilot")]
    [InlineData("anthropic")]
    [InlineData("ollama")]
    public async Task MissingUsageRemainsUnknown(string type)
    {
        var journal = new Journal();
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response(type, Fixture(type, "no-usage")))));
        using var context = Context(journal);
        var response = await Client(http, type).CallAsync(Request(), Ct);
        Assert.Null(response.Usage);
        Assert.False(journal.State!.Attempts.Single().UsageKnown);
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("copilot")]
    [InlineData("anthropic")]
    [InlineData("ollama")]
    public async Task CancellationAfterPartialBytesIsRetainedAndNotRetried(string type)
    {
        var journal = new Journal();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var bytes = Encoding.UTF8.GetBytes(Fixture(type, "truncated"));
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response(type, new FragmentStream(bytes, waitAtEnd: true)))));
        using var context = Context(journal);
        var task = Client(http, type).CallAsync(Request(), cancel.Token);
        await journal.FirstPartial.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal("cancelled", journal.State!.Attempts.Single().Failure);
        Assert.NotNull(journal.State.Attempts.Single().PartialBodyBase64);
        Assert.Equal(1, httpCalls(http));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TerminalPublicationFailureRecoversOnlyDurablyCompletedEvidence(bool persisted)
    {
        var journal = new Journal { FailTerminal = true, PersistBeforeFailure = persisted };
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("openai", Fixture("openai")))));
        using (Context(journal)) await Assert.ThrowsAsync<IOException>(() => Client(http, "openai").CallAsync(Request(), Ct));
        journal.FailTerminal = false;
        using (Context(journal))
        {
            if (persisted) Assert.Equal("{\"value\":\"café\"}", (await Client(http, "openai").CallAsync(Request(), Ct)).Text);
            else await Assert.ThrowsAnyAsync<Exception>(() => Client(http, "openai").CallAsync(Request(), Ct));
        }
        Assert.Equal(1, httpCalls(http));
        Assert.Single(journal.State!.Attempts);
    }

    [Theory]
    [InlineData("openai")] [InlineData("copilot")] [InlineData("anthropic")] [InlineData("ollama")]
    public async Task ConfirmedTransientErrorUsesOneRetryOwnerAndFreshStreamAssembly(string type)
    {
        var journal = new Journal();
        var calls = 0;
        using var http = NewHttp(new Handler(_ => Task.FromResult(++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{\"error\":{\"type\":\"server_error\"}}") }
            : Response(type, Fixture(type)))));
        using var context = Context(journal);
        var response = await Client(http, type).CallAsync(Request(), Ct);
        Assert.Equal("{\"value\":\"café\"}", response.Text);
        Assert.Equal(2, calls);
        Assert.Equal(2, journal.State!.Attempts.Count);
        Assert.Equal(2, journal.State.Attempts.Select(a => a.Id).Distinct().Count());
        Assert.Null(journal.State.Attempts[0].AssembledBody);
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("copilot")]
    [InlineData("anthropic")]
    [InlineData("ollama")]
    public async Task UnknownCustomRouteRejectsExplicitStreamingBeforeSend(string type)
    {
        using var http = NewHttp(new Handler(_ => throw new InvalidOperationException("Must not dispatch")));
        var provider = Provider(type);
        provider.RequestPolicy.StreamingSupport = null;
        provider.ModelTransportOverrides = null;
        var client = new RoutingLLMClient(http, Options(provider));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.CallAsync(Request(), Ct));
        Assert.Equal(0, httpCalls(http));
    }

    [Fact]
    public void AutoAndExactDeploymentOverridesResolveBeforeDispatch()
    {
        var provider = Provider("openai");
        provider.RequestPolicy.StreamingMode = LLMStreamingMode.Auto;
        Assert.True(LLMTransportResolver.Resolve("deployment", provider, false).IsStreaming);
        provider.ModelTransportOverrides = new() { ["deployment"] = new() { StreamingMode = LLMStreamingMode.NonStreaming } };
        Assert.False(LLMTransportResolver.Resolve("deployment", provider, false).IsStreaming);
        Assert.False(LLMTransportResolver.Resolve("other", provider, false).IsStreaming);
        Assert.True(LLMTransportResolver.Resolve("other", provider, false, new() { SupportsStreaming = true }).IsStreaming);
        provider.RequestPolicy.StreamingSupport = null;
        Assert.False(LLMTransportResolver.Resolve("other", provider, false).IsStreaming);
        Assert.Throws<InvalidOperationException>(() => LLMTransportResolver.Resolve("other", new() { Type = "anthropic", RequestPolicy = new() { StreamingMode = LLMStreamingMode.Streaming } }, true));
    }

    [Fact]
    public async Task ExactConfiguredOverrideSurvivesExistingVendorPrefixWireNormalization()
    {
        var provider = Provider("copilot");
        provider.RequestPolicy.StreamingMode = LLMStreamingMode.NonStreaming;
        provider.ModelTransportOverrides = new() { ["vendor/deployment"] = new() { StreamingMode = LLMStreamingMode.Streaming,
            StreamingSupport = new() { [LLMTransportResolver.ChatCompletions] = true } } };
        using var http = NewHttp(new Handler(async message =>
        {
            var body = JsonNode.Parse(await message.Content!.ReadAsStringAsync(Ct))!;
            Assert.Equal("deployment", body["model"]!.ToString());
            Assert.True(body["stream"]!.GetValue<bool>());
            return Response("copilot", Fixture("copilot"));
        }));
        var request = Request(); request.Model = "vendor/deployment";
        Assert.NotEmpty((await new RoutingLLMClient(http, Options(provider)).CallAsync(request, Ct)).Text);
    }

    [Fact]
    public void RouteSupportAloneCannotGrantUnknownOrExcludedModelSupport()
    {
        var provider = Provider("openai"); provider.ModelTransportOverrides = null;
        Assert.Throws<InvalidOperationException>(() => LLMTransportResolver.Resolve("deployment", provider, false));
        Assert.True(LLMTransportResolver.Resolve("deployment", provider, false, new() { SupportsStreaming = true }).IsStreaming);
        provider.ModelTransportOverrides = new() { ["deployment"] = new() { StreamingSupport = new() { [LLMTransportResolver.ChatCompletions] = true } } };
        Assert.Throws<InvalidOperationException>(() => LLMTransportResolver.Resolve("deployment", provider, false, new() { SupportsStreaming = false }));
    }

    [Theory]
    [InlineData("openai", "https://api.openai.com/v1", true)]
    [InlineData("openai", "https://api.openai.com/custom", false)]
    [InlineData("openai", "https://native.openai.azure.com/openai/deployments/exact", true)]
    [InlineData("openai", "https://native.openai.azure.com/custom", false)]
    [InlineData("anthropic", "", true)]
    [InlineData("anthropic", "https://api.anthropic.com/custom", false)]
    [InlineData("ollama", "http://127.0.0.1:11434", true)]
    [InlineData("ollama", "http://127.0.0.1:11434/custom", false)]
    public void NativeCapabilityRequiresTheActualBuiltProtocolRouteNotOnlyItsHostname(string type, string url, bool native)
    {
        var provider = new ModelProviderOptions { Type = type, Url = url };
        var selection = LLMTransportResolver.Resolve("exact", provider, false, new() { SupportsStreaming = true });
        Assert.Equal(native ? LLMStreamingMode.Streaming : LLMStreamingMode.NonStreaming, selection.EffectiveMode);
        provider.RequestPolicy.StreamingMode = LLMStreamingMode.Streaming;
        if (native) Assert.True(LLMTransportResolver.Resolve("exact", provider, false, new() { SupportsStreaming = true }).IsStreaming);
        else Assert.Throws<InvalidOperationException>(() => LLMTransportResolver.Resolve("exact", provider, false, new() { SupportsStreaming = true }));
    }

    [Fact]
    public async Task NativeToolArgumentsAreAssembledBeforeExistingParserReceivesThem()
    {
        var stream = Event(new { id = "r", choices = new[] { new { index = 0, delta = new { tool_calls = new[] { new { index = 0, id = "call", type = "function", function = new { name = "lookup", arguments = "{\"id\":" } } } } } } })
            + Event(new { id = "r", choices = new[] { new { index = 0, delta = new { tool_calls = new[] { new { index = 0, function = new { arguments = "7}" } } } }, finish_reason = "tool_calls" } } }) + "data: [DONE]\n\n";
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("openai", stream))));
        var response = await Client(http, "openai").CallAsync(Request(), Ct);
        var call = Assert.Single(response.ToolCalls!);
        Assert.Equal("lookup", call.Name);
        Assert.Equal(7, call.Arguments!["id"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task AzureEmptyIdentityAnnotationsDoNotCreateAnotherGenerationOrEraseItsId(bool filtered)
    {
        var prelude = Event(new { id = "", created = 0, model = "", choices = Array.Empty<object>(), prompt_filter_results = new[] { new { prompt_index = 0, content_filter_results = new { hate = new { filtered = false } } } } });
        var generated = Event(new { id = "real-response", created = 42, model = "deployment", choices = new[] { new { index = 0, delta = new { content = "ok" }, finish_reason = "stop" } } });
        var annotation = Event(new { id = "", created = 0, model = "", choices = new[] { new { index = 0, content_filter_results = new { hate = new { filtered } }, finish_reason = filtered ? "content_filter" : null } } });
        var usage = Event(new { id = "", created = 0, model = "", choices = Array.Empty<object>(), usage = new { prompt_tokens = 10, completion_tokens = 1 } });
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("openai", prelude + generated + annotation + usage + "data: [DONE]\n\n"))));
        var journal = new Journal();
        using var context = Context(journal);
        var response = await Client(http, "openai").CallAsync(Request(), Ct);
        Assert.Equal("ok", response.Text);
        Assert.Equal("real-response", response.Raw!["id"]!.ToString());
        Assert.Equal("deployment", response.Raw["model"]!.ToString());
        Assert.Equal(filtered ? "content_filter" : "stop", response.Raw["choices"]![0]!["finish_reason"]!.ToString());
        Assert.NotNull(response.Raw["prompt_filter_results"]);
        Assert.NotNull(response.Raw["choices"]![0]!["stream_filter_annotations"]);
        Assert.Equal("real-response", journal.State!.Attempts.Single().ProviderResponseId);
        Assert.True(journal.State.Attempts.Single().UsageKnown);
    }

    [Fact]
    public async Task RefusalAndOutputLimitArePreservedAsTerminalOutcomes()
    {
        foreach (var finish in new[] { "length", "content_filter" })
        {
            var stream = Event(new { id = "r", choices = new[] { new { index = 0, delta = new { refusal = "Cannot comply" }, finish_reason = finish } } }) + "data: [DONE]\n\n";
            using var http = NewHttp(new Handler(_ => Task.FromResult(Response("openai", stream))));
            var response = await Client(http, "openai").CallAsync(Request(), Ct);
            Assert.Equal(finish, response.Raw!["choices"]![0]!["finish_reason"]!.GetValue<string>());
            Assert.Equal("Cannot comply", response.Raw["choices"]![0]!["message"]!["refusal"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task ResponsesTerminalObjectPreservesOutputAndUsageWithoutChangingBackgroundRoute()
    {
        var body = Event(new { type = "response.created", sequence_number = 0, response = new { id = "resp_1", status = "in_progress" } })
            + Event(new { type = "response.output_text.delta", sequence_number = 1, delta = "ok" })
            + Event(new { type = "response.completed", sequence_number = 2, response = new { id = "resp_1", status = "completed", output = new[] { new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "ok" } } } }, usage = new { input_tokens = 3, output_tokens = 1 } } });
        using var http = NewHttp(new Handler(async req =>
        {
            Assert.EndsWith("/responses", req.RequestUri!.AbsolutePath);
            var sent = JsonNode.Parse(await req.Content!.ReadAsStringAsync(Ct))!;
            Assert.True(sent["background"]!.GetValue<bool>());
            Assert.True(sent["stream"]!.GetValue<bool>());
            return Response("openai", body);
        }));
        var request = Request(); request.UseBackgroundMode = true;
        var response = await Client(http, "openai").CallAsync(request, Ct);
        Assert.Equal("ok", response.Text);
        Assert.NotNull(response.Usage);
    }

    [Fact]
    public async Task ActualStreamFlagAvoidsControlledGatewayBufferedLongCallFailure()
    {
        var bytes = Encoding.UTF8.GetBytes(Fixture("openai"));
        var prefix = Encoding.UTF8.GetByteCount(Fixture("openai")[..(Fixture("openai").IndexOf("\n\n", StringComparison.Ordinal) + 2)]);
        using var http = NewHttp(new Handler(async req =>
        {
            var body = JsonNode.Parse(await req.Content!.ReadAsStringAsync(Ct))!;
            if (body["stream"]?.GetValue<bool>() == true)
                return Response("openai", new FragmentStream(bytes, delayAt: prefix, pause: TimeSpan.FromMilliseconds(250)));
            await Task.Delay(100, Ct); // Scaled gateway cutoff while buffering a non-streaming generation.
            return new HttpResponseMessage(HttpStatusCode.GatewayTimeout) { Content = new StringContent("buffered generation cutoff") };
        }));
        var journal = new Journal();
        using (Context(journal)) Assert.NotEmpty((await Client(http, "openai").CallAsync(Request(), Ct)).Text);
        var attempt = journal.State!.Attempts.Single();
        Assert.True(attempt.LastByteAtUtc - attempt.FirstByteAtUtc >= TimeSpan.FromMilliseconds(200));
        Assert.True(attempt.ProtocolComplete);
        var provider = Provider("openai"); provider.RequestPolicy.StreamingMode = LLMStreamingMode.NonStreaming;
        await Assert.ThrowsAsync<LLMProviderException>(() => new RoutingLLMClient(http, Options(provider)).CallAsync(Request(), Ct));
        Assert.Equal(2, httpCalls(http));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task ExplicitShorterHttpDeadlineStillCoversBodyAfterHeaders(bool streaming)
    {
        var journal = new Journal();
        var provider = Provider("openai");
        provider.RequestPolicy.StreamingMode = streaming ? LLMStreamingMode.Streaming : LLMStreamingMode.NonStreaming;
        using var http = NewHttp(new Handler(_ =>
        {
            var text = streaming ? Fixture("openai") : "{\"choices\":[{\"message\":{\"content\":\"complete\"}}]}";
            var response = Response("openai", new FragmentStream(Encoding.UTF8.GetBytes(text), delayAt: 1, pause: TimeSpan.FromMilliseconds(500)));
            if (!streaming) response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return Task.FromResult(response);
        }));
        var client = new RoutingLLMClient(http, Options(provider));
        http.Timeout = TimeSpan.FromMilliseconds(100); // An explicit caller override after provider construction.
        using var context = new LLMHttpRetryContext("deadline", journal, new() { MaxAttempts = 3, MaxUncertainRetries = 0,
            AttemptTimeoutMilliseconds = 1000, BaseDelayMilliseconds = 1, MaxDelayMilliseconds = 1 }).Activate();
        var error = await Assert.ThrowsAsync<LLMProviderException>(() => client.CallAsync(Request(), Ct));
        Assert.Equal(LLMProviderFailureKind.Timeout, error.Kind);
        var attempt = Assert.Single(journal.State!.Attempts);
        Assert.Equal("timeout", attempt.Failure); Assert.Null(attempt.Status);
        Assert.NotEqual(true, attempt.ProtocolComplete); Assert.NotNull(attempt.PartialBody);
        Assert.Equal(1, httpCalls(http));
    }

    [Theory]
    [InlineData(true, HttpStatusCode.TooManyRequests)]
    [InlineData(false, HttpStatusCode.TooManyRequests)]
    [InlineData(true, HttpStatusCode.Accepted)]
    [InlineData(false, HttpStatusCode.OK)]
    public async Task BackgroundReceiptRateLimitSurvivesRestartAndOnlyRetrievesTheOriginalId(bool streaming, HttpStatusCode pollStatus)
    {
        var journal = new Journal();
        var start = DateTimeOffset.UnixEpoch;
        var now = start;
        List<(string Method, DateTimeOffset At)> sends = [];
        using var http = NewHttp(new Handler(req =>
        {
            sends.Add((req.Method.Method, now));
            if (req.Method == HttpMethod.Post)
                return Task.FromResult(streaming ? Response("openai", Event(new { type = "response.created", sequence_number = 0,
                    response = new { id = "resp_timing", status = "in_progress" } })) :
                    new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("""{"id":"resp_timing","status":"queued"}""") });
            Assert.EndsWith("/responses/resp_timing", req.RequestUri!.AbsolutePath);
            Assert.Equal(HttpRequestHelper.JournalRetryOwner, req.Headers.GetValues(HttpRequestHelper.RetryOwnerHeader).Single());
            if (sends.Count == 2)
            {
                var body = pollStatus == HttpStatusCode.TooManyRequests ? """{"error":{"code":"rate_limit_exceeded"}}""" :
                    """{"id":"resp_timing","status":"in_progress"}""";
                var poll = new HttpResponseMessage(pollStatus) { Content = new StringContent(body) };
                poll.Headers.TryAddWithoutValidation("x-ms-retry-after-ms", "2500");
                poll.Headers.TryAddWithoutValidation("x-request-id", "private-poll-id");
                return Task.FromResult(poll);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"id":"resp_timing","status":"completed","output":[],"usage":{"input_tokens":3,"output_tokens":1}}""") });
        }));
        var policy = new LLMProviderRetryPolicyOptions { MaxAttempts = 3, MaxUncertainRetries = 0, MaxTotalDelayMilliseconds = 100 };
        Task<HttpResponseMessage> Send() => HttpRequestHelper.SendWithTransientRetryAsync(http, () =>
        {
            var request = HttpRequestHelper.CreateJsonPost("https://gateway.example/v1/responses", """{"background":true}"""u8.ToArray());
            var mode = streaming ? LLMStreamingMode.Streaming : LLMStreamingMode.NonStreaming;
            request.Options.Set(LLMTransportResolver.SelectionKey, new(mode, mode, LLMTransportResolver.Responses, "test"));
            return request;
        }, HttpCompletionOption.ResponseHeadersRead, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "test", policy,
            (wait, _) => { now += wait; return Task.CompletedTask; }, upper => upper, () => now, Ct);
        using (new LLMHttpRetryContext("capture", journal, policy).Activate())
        {
            var failure = await Assert.ThrowsAsync<HttpRequestException>(Send);
            Assert.Equal(pollStatus, failure.StatusCode);
            var metadata = HttpRequestHelper.GetRetryMetadata(failure)!;
            Assert.Equal(start.AddMilliseconds(2500), metadata.NotBeforeUtc);
            Assert.Equal(2500, metadata.RetryAfterMilliseconds);
            Assert.Equal(pollStatus == HttpStatusCode.TooManyRequests ? "provider_rejection" : "receipt_retrieval", metadata.FailurePhase);
            Assert.Equal(Assert.Single(Assert.Single(journal.State!.Attempts).ReceiptRetrievals!).RequestId, metadata.PhysicalRequestId);
            Assert.Equal(64, metadata.ProviderRequestIdHash?.Length);
        }
        now = start.AddSeconds(1);
        using (new LLMHttpRetryContext("capture", journal, policy).Activate()) await Assert.ThrowsAsync<HttpRequestException>(Send);
        now = start.AddMilliseconds(2450);
        using (new LLMHttpRetryContext("capture", journal, policy).Activate())
        using (var recovered = await Send()) Assert.Contains("completed", await recovered.Content.ReadAsStringAsync(Ct));
        Assert.Equal([("POST", start), ("GET", start), ("GET", start.AddMilliseconds(2500))], sends);
        Assert.Equal(2, Assert.Single(journal.State!.Attempts).ReceiptRetrievals!.Count);
    }

    [Theory]
    [InlineData("network", "response_headers", LLMProviderFailureKind.Transport)]
    [InlineData("timeout", "response_body", LLMProviderFailureKind.Timeout)]
    [InlineData("truncated", "response_body", LLMProviderFailureKind.Transport)]
    public async Task InterruptedPollingExposesThePhysicalPhaseAndRecoversOnlyTheOriginalReceipt(
        string failure, string phase, LLMProviderFailureKind kind)
    {
        var journal = new Journal();
        List<HttpMethod> calls = [];
        using var http = NewHttp(new Handler(req =>
        {
            calls.Add(req.Method);
            if (req.Method == HttpMethod.Post) return Task.FromResult(Response("openai", Event(new
                { type = "response.created", sequence_number = 0, response = new { id = "resp_poll", status = "in_progress" } })));
            Assert.EndsWith("/responses/resp_poll", req.RequestUri!.AbsolutePath);
            if (calls.Count == 2 && failure == "network") throw new HttpRequestException("private-fixture-marker");
            var body = calls.Count == 2 ? new FragmentStream("""{"id":"resp"""u8.ToArray(), waitAtEnd: failure == "timeout") :
                new FragmentStream("""{"id":"resp_poll","status":"completed","output":[],"usage":{"input_tokens":3,"output_tokens":1}}"""u8.ToArray());
            var result = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
            result.Headers.TryAddWithoutValidation("x-request-id", "private-fixture-marker");
            return Task.FromResult(result);
        }));
        var policy = new LLMProviderRetryPolicyOptions { MaxAttempts = 3, MaxUncertainRetries = 0, AttemptTimeoutMilliseconds = 500 };
        var request = Request();
        request.UseBackgroundMode = true;
        using (new LLMHttpRetryContext("poll", journal, policy).Activate())
        {
            var error = await Assert.ThrowsAsync<LLMProviderException>(() => Client(http, "openai").CallAsync(request, Ct));
            Assert.Equal(kind, error.Kind);
            Assert.Equal(phase, error.FailurePhase);
            var poll = Assert.Single(Assert.Single(journal.State!.Attempts).ReceiptRetrievals!);
            Assert.Equal(poll.RequestId, error.PhysicalRequestId);
            Assert.Equal(poll.Status, error.StatusCode);
            Assert.Equal(poll.ProviderRequestIdHash, error.ProviderRequestIdHash);
            Assert.DoesNotContain("private-fixture-marker", error.Message);
        }
        using (new LLMHttpRetryContext("poll", journal, policy).Activate())
            Assert.NotNull((await Client(http, "openai").CallAsync(request, Ct)).Usage);
        Assert.Equal([HttpMethod.Post, HttpMethod.Get, HttpMethod.Get], calls);
        Assert.Single(journal.State!.Attempts);
    }

    [Fact]
    public async Task RestartOfADeferredGenerationRetainsTheCumulativeWaitAllowance()
    {
        var journal = new Journal();
        var now = DateTimeOffset.UnixEpoch;
        var start = now;
        List<DateTimeOffset> times = [];
        using var http = NewHttp(new Handler(_ =>
        {
            times.Add(now);
            var response = new HttpResponseMessage(times.Count <= 2 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
                { Content = new StringContent("{}") };
            if (!response.IsSuccessStatusCode) response.Headers.TryAddWithoutValidation("retry-after-ms", "80");
            return Task.FromResult(response);
        }));
        var policy = new LLMProviderRetryPolicyOptions { MaxAttempts = 3, MaxUncertainRetries = 0, MaxTotalDelayMilliseconds = 100 };
        async Task<HttpStatusCode> Send()
        {
            using var scope = new LLMHttpRetryContext("capture", journal, policy).Activate();
            using var reply = await HttpRequestHelper.SendWithTransientRetryAsync(http,
                () => HttpRequestHelper.CreateJsonPost("https://gateway.example/v1/chat/completions", "{}"u8.ToArray()),
                HttpCompletionOption.ResponseHeadersRead, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "test", policy,
                (wait, _) => { now += wait; return Task.CompletedTask; }, upper => upper, () => now, Ct);
            return reply.StatusCode;
        }
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Send());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Send());
        Assert.Equal([start, start.AddMilliseconds(80)], times);
        now = start.AddMilliseconds(145);
        Assert.Equal(HttpStatusCode.OK, await Send());
        Assert.Equal([start, start.AddMilliseconds(80), start.AddMilliseconds(160)], times);
        Assert.Equal(95, journal.State!.DelayMilliseconds);
    }

    [Fact]
    public async Task RepeatedReceiptRejectionsShareOneWaitBudgetAcrossRestarts()
    {
        var journal = new Journal();
        var now = DateTimeOffset.UnixEpoch;
        var origin = now;
        List<DateTimeOffset> gets = [];
        using var http = NewHttp(new Handler(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
                { Content = new StringContent("""{"id":"resp_wait","status":"queued"}""") });
            gets.Add(now);
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}") };
            response.Headers.TryAddWithoutValidation("retry-after-ms", "80");
            return Task.FromResult(response);
        }));
        var policy = new LLMProviderRetryPolicyOptions { MaxAttempts = 3, MaxUncertainRetries = 0, MaxTotalDelayMilliseconds = 100 };
        Task<HttpResponseMessage> Send() => HttpRequestHelper.SendWithTransientRetryAsync(http, () =>
        {
            var request = HttpRequestHelper.CreateJsonPost("https://gateway.example/v1/responses", """{"background":true}"""u8.ToArray());
            request.Options.Set(LLMTransportResolver.SelectionKey, new(LLMStreamingMode.NonStreaming, LLMStreamingMode.NonStreaming, LLMTransportResolver.Responses, "test"));
            return request;
        }, HttpCompletionOption.ResponseHeadersRead, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "test", policy,
            (wait, _) => { now += wait; return Task.CompletedTask; }, upper => upper, () => now, Ct);
        for (var invocation = 0; invocation < 2; invocation++)
        {
            using var scope = new LLMHttpRetryContext("capture", journal, policy).Activate();
            var error = await Assert.ThrowsAsync<HttpRequestException>(Send);
            Assert.Equal(origin.AddMilliseconds(160), HttpRequestHelper.GetRetryMetadata(error)!.NotBeforeUtc);
        }
        Assert.Equal([origin, origin.AddMilliseconds(80)], gets);
        Assert.Single(journal.State!.Attempts);
    }

    [Fact]
    public async Task BackgroundStreamRecoveryRetrievesTheSameResponseWithoutAnotherPostOrCharge()
    {
        var posts = 0; var gets = 0; var journal = new Journal();
        using var http = NewHttp(new Handler(req =>
        {
            if (req.Method == HttpMethod.Post)
            {
                posts++;
                return Task.FromResult(Response("openai", Event(new { type = "response.created", sequence_number = 0, response = new { id = "resp_kept", status = "in_progress" } })));
            }
            gets++;
            Assert.EndsWith("/responses/resp_kept", req.RequestUri!.AbsolutePath);
            Assert.Equal("test", req.Headers.Authorization!.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"resp_kept\",\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"role\":\"assistant\",\"content\":[{\"type\":\"output_text\",\"text\":\"retrieved\"}]}],\"usage\":{\"input_tokens\":3,\"output_tokens\":1}}", Encoding.UTF8, "application/json") });
        }));
        var request = Request(); request.UseBackgroundMode = true;
        using (Context(journal)) Assert.Equal("retrieved", (await Client(http, "openai").CallAsync(request, Ct)).Text);
        var retained = JsonSerializer.Serialize(journal.State, LLMHttpRetryJsonContext.Default.LLMHttpRetryState);
        using (Context(journal)) Assert.Equal("retrieved", (await Client(http, "openai").CallAsync(request, Ct)).Text);
        Assert.Equal(retained, JsonSerializer.Serialize(journal.State, LLMHttpRetryJsonContext.Default.LLMHttpRetryState));
        Assert.Equal(1, posts); Assert.Equal(1, gets);
        var attempt = Assert.Single(journal.State!.Attempts);
        Assert.Single(attempt.ReceiptRetrievals!);
        Assert.NotNull(attempt.PartialBodyBase64);
        Assert.Equal("transport", attempt.StreamFailure);
        Assert.True(attempt.ProtocolComplete);
    }

    [Fact]
    public async Task ExpiredGenerationTimerCannotStartInlineRetrievalWhenUtcClockLags()
    {
        var journal = new Journal(); var posts = 0; var gets = 0;
        var capturedUtc = DateTimeOffset.UtcNow;
        using var http = NewHttp(new Handler(req =>
        {
            if (req.Method != HttpMethod.Post) { gets++; throw new InvalidOperationException("Expired generation attempted receipt retrieval."); }
            posts++;
            return Task.FromResult(Response("openai", new FragmentStream(Encoding.UTF8.GetBytes(Event(new
            {
                type = "response.created", sequence_number = 0,
                response = new { id = "resp_clock", status = "in_progress" }
            })), waitAtEnd: true)));
        }));
        var policy = new LLMProviderRetryPolicyOptions { MaxAttempts = 3, MaxUncertainRetries = 0, AttemptTimeoutMilliseconds = 250 };
        using var context = new LLMHttpRetryContext("clock", journal, policy).Activate();
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => HttpRequestHelper.SendWithTransientRetryAsync(
            http, () =>
            {
                var request = HttpRequestHelper.CreateJsonPost("https://gateway.example/v1/responses", "{\"stream\":true,\"background\":true}"u8.ToArray());
                request.Options.Set(LLMTransportResolver.SelectionKey,
                    new(LLMStreamingMode.Streaming, LLMStreamingMode.Streaming, LLMTransportResolver.Responses, "controlled native route"));
                return request;
            }, HttpCompletionOption.ResponseHeadersRead, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            "controlled generation", policy,
            static (_, _) => Task.CompletedTask, static upper => upper, () => capturedUtc, Ct));
        Assert.Equal(LLMProviderFailureKind.Timeout, LLMProviderFailureClassifier.Classify(error).Kind);
        var attempt = Assert.Single(journal.State!.Attempts);
        Assert.Equal("resp_clock", attempt.ProviderResponseId);
        Assert.Equal("timeout", attempt.Failure);
        Assert.Null(attempt.ReceiptRetrievals);
        Assert.Equal(1, posts); Assert.Equal(0, gets);
    }

    [Fact]
    public async Task BackgroundRecoveryKeepsTheActualDeadlineAndColdRecoveryOnlyRetrievesTheReceipt()
    {
        var journal = new Journal(); var posts = 0; var gets = 0;
        using (var http = NewHttp(new Handler(req =>
        {
            if (req.Method != HttpMethod.Post) { gets++; throw new InvalidOperationException("The generation deadline cannot be extended by retrieval."); }
            posts++;
            return Task.FromResult(Response("openai", new FragmentStream(Encoding.UTF8.GetBytes(Event(new { type = "response.created",
                sequence_number = 0, response = new { id = "resp_deadline", status = "in_progress" } })), waitAtEnd: true)));
        })))
        {
            var client = Client(http, "openai"); http.Timeout = TimeSpan.FromMilliseconds(150);
            var request = Request(); request.UseBackgroundMode = true;
            using var context = Context(journal);
            var failure = await Assert.ThrowsAsync<LLMProviderException>(() => client.CallAsync(request, Ct));
            Assert.Equal(LLMProviderFailureKind.Timeout, failure.Kind);
        }
        var original = Assert.Single(journal.State!.Attempts);
        Assert.Equal(TimeSpan.FromMilliseconds(150), original.DeadlineAtUtc - original.StartedAtUtc);
        Assert.Equal(0, gets); Assert.Equal("timeout", original.Failure); Assert.Null(original.Status);
        using (var http = NewHttp(new Handler(req =>
        {
            Assert.Equal(HttpMethod.Get, req.Method); Assert.EndsWith("/responses/resp_deadline", req.RequestUri!.AbsolutePath); gets++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"resp_deadline\",\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"role\":\"assistant\",\"content\":[{\"type\":\"output_text\",\"text\":\"retrieved\"}]}],\"usage\":{\"input_tokens\":3,\"output_tokens\":1}}", Encoding.UTF8, "application/json") });
        })))
        {
            var request = Request(); request.UseBackgroundMode = true;
            using var context = Context(journal);
            Assert.Equal("retrieved", (await Client(http, "openai").CallAsync(request, Ct)).Text);
        }
        Assert.Equal(1, posts); Assert.Equal(1, gets); Assert.Single(journal.State.Attempts);
        Assert.Equal(original.DeadlineAtUtc, journal.State.Attempts.Single().DeadlineAtUtc);
    }

    [Fact]
    public async Task InitialAnthropicZeroIsNotFinalUsageWhenFinalUsageIsMissing()
    {
        var stream = Fixture("anthropic").Replace("\"usage\":{\"output_tokens\":5}", "\"usage\":null", StringComparison.Ordinal);
        var journal = new Journal();
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("anthropic", stream))));
        using var context = Context(journal);
        var response = await Client(http, "anthropic").CallAsync(Request(), Ct);
        Assert.Null(response.Usage?["output_tokens"]);
        Assert.False(journal.State!.Attempts.Single().UsageKnown);
    }

    [Theory]
    [InlineData("anthropic")]
    [InlineData("ollama")]
    public async Task NativeToolsRemainCompleteArgumentsWithoutDispatchingThem(string type)
    {
        string body;
        if (type == "anthropic")
            body = Event(new { type = "message_start", message = new { id = "r", role = "assistant" } })
                + Event(new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id = "call", name = "lookup", input = new { } } })
                + Event(new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = "{\"id\":" } })
                + Event(new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = "7}" } })
                + Event(new { type = "content_block_stop", index = 0 })
                + Event(new { type = "message_delta", delta = new { stop_reason = "tool_use" } }) + Event(new { type = "message_stop" });
        else body = "{\"message\":{\"content\":\"\",\"tool_calls\":[{\"function\":{\"name\":\"lookup\",\"arguments\":{\"id\":7}}}]},\"done\":false}\n{\"message\":{\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\"}\n";
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response(type, body))));
        var response = await Client(http, type).CallAsync(Request(), Ct);
        Assert.Equal(7, Assert.Single(response.ToolCalls!).Arguments!["id"]!.GetValue<int>());
    }

    [Fact]
    public async Task PartialLocalInferenceCannotTriggerRetryOrCloudFallback()
    {
        var runtime = new PartialLocalRuntime();
        using var http = NewHttp(new Handler(_ => throw new InvalidOperationException("Cloud fallback must not dispatch")));
        var options = new LLMOptions { DefaultProvider = "embedded", DefaultModel = "deployment", Fallback = new() { Provider = "cloud", Model = "deployment" },
            Models = new() { ["embedded"] = new() { Type = "local", RequestPolicy = new() { StreamingMode = LLMStreamingMode.Streaming,
                StreamingSupport = new() { [LLMTransportResolver.Local] = true } },
                ModelTransportOverrides = new() { ["deployment"] = new() { StreamingSupport = new() { [LLMTransportResolver.Local] = true } } } }, ["cloud"] = Provider("openai") } };
        var client = new RoutingLLMClient(options, [new LocalLLMProvider(runtime), new OpenAiLLMProvider(http)]);
        await Assert.ThrowsAnyAsync<Exception>(() => client.CallAsync(Request(), Ct));
        Assert.Equal(1, runtime.Calls);
        Assert.Equal(0, httpCalls(http));
    }
    private sealed class PartialLocalRuntime : ILocalLLMRuntime, ILocalLLMStreamingRuntime
    {
        internal int Calls;
        public bool SupportsNativeStreaming => true;
        public Task<LLMClientResponse> CallAsync(LLMClientRequest request, CancellationToken ct = default)
        {
            Calls++;
            throw new LocalLLMException(LocalLLMFailureKind.Inference, "native inference interrupted", generationStarted: true);
        }
    }

    private static LLMClientRequest Request(bool structured = false) => new() { Model = "deployment", Prompt = "bounded", MaxOutputTokens = 1024,
        StructuredOutputSchema = structured ? JsonNode.Parse("{\"type\":\"object\",\"properties\":{\"value\":{\"type\":\"string\"}},\"required\":[\"value\"],\"additionalProperties\":false}") : null };
    private static LLMOptions Options(ModelProviderOptions provider) => new() { DefaultProvider = "test", DefaultModel = "deployment", Models = new() { ["test"] = provider } };
    private static ModelProviderOptions Provider(string type) => new()
    {
        Type = type, Url = "https://gateway.example/v1", ApiKey = "test",
        RequestPolicy = new() { StreamingMode = LLMStreamingMode.Streaming, StreamingSupport = new() {
            [LLMTransportResolver.ChatCompletions] = true, [LLMTransportResolver.Messages] = true, [LLMTransportResolver.OllamaChat] = true, [LLMTransportResolver.Responses] = true } },
        RetryPolicy = new() { BaseDelayMilliseconds = 1, MaxDelayMilliseconds = 1 },
        ModelTransportOverrides = new() { ["deployment"] = new() { StreamingSupport = new() {
            [LLMTransportResolver.ChatCompletions] = true, [LLMTransportResolver.Messages] = true, [LLMTransportResolver.OllamaChat] = true, [LLMTransportResolver.Responses] = true } } }
    };
    [Theory]
    [InlineData("annotation")]
    [InlineData("body")]
    [InlineData("incomplete")]
    [InlineData("usage")]
    [InlineData("decision")]
    public async Task DualJournalRecoveryRequiresTheSameCompleteNativeReceipt(string difference)
    {
        var owner = new Journal(); var financial = new Journal(); var sends = 0;
        using var http = NewHttp(new Handler(_ => { sends++; return Task.FromResult(Response("openai", Fixture("openai"))); }));
        using (IndependentContext(owner))
        using (LLMHttpRetryContext.RequireAdditionalJournal(financial))
            await Client(http, "openai").CallAsync(Request(), Ct);
        var received = Assert.Single(owner.State!.Attempts);
        Assert.Equal("completed; no retry", received.RetryDecision);
        received.RetryDecision = difference == "decision" ? "cancelled; no retry" : null;
        if (difference == "body") received.Body += " ";
        if (difference == "incomplete") received.ProtocolComplete = false;
        if (difference == "usage") received.UsageKnown = false;
        var original = JsonSerializer.Serialize(owner.State);
        using (IndependentContext(owner))
        using (LLMHttpRetryContext.RequireAdditionalJournal(financial))
        {
            if (difference == "annotation")
                Assert.Equal("{\"value\":\"café\"}", (await Client(http, "openai").CallAsync(Request(), Ct)).Text);
            else await Assert.ThrowsAsync<InvalidOperationException>(() => Client(http, "openai").CallAsync(Request(), Ct));
        }
        Assert.Equal(original, JsonSerializer.Serialize(owner.State));
        Assert.Equal(1, sends);
    }

    [Theory]
    [InlineData("openai")] [InlineData("copilot")] [InlineData("anthropic")] [InlineData("ollama")]
    public async Task CapturedIndependentGenerationRetainsPartialAttemptAndAppliesOnlyFreshCompletion(string type)
    {
        var journal = new Journal(); var financial = new Journal(); var calls = 0;
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response(type,
            ++calls == 1 ? Fixture(type, "truncated") : Fixture(type)))));
        using (IndependentContext(journal))
        using (LLMHttpRetryContext.RequireAdditionalJournal(financial))
        {
            Assert.Equal("{\"value\":\"café\"}", (await Client(http, type).CallAsync(Request(), Ct)).Text);
            Assert.Equal(2, calls);
            Assert.Equal(JsonSerializer.Serialize(journal.State), JsonSerializer.Serialize(financial.State));
        }
        var old = journal.State!.Attempts[0];
        Assert.Equal("abandoned; independent tool-free generation retry", old.RetryDecision);
        Assert.NotNull(old.PartialBodyBase64); Assert.Null(old.Body); Assert.Null(old.AssembledBody); Assert.Null(old.Status);
        Assert.True(journal.State.Attempts[1].ProtocolComplete);
        Assert.NotEqual(old.Id, journal.State.Attempts[1].Id);
        var snapshot = JsonSerializer.Serialize(journal.State);
        using (IndependentContext(journal))
            Assert.Equal("{\"value\":\"café\"}", (await Client(http, type).CallAsync(Request(), Ct)).Text);
        Assert.Equal(snapshot, JsonSerializer.Serialize(journal.State)); Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("truncated", 2)] [InlineData("malformed", 1)] [InlineData("error", 1)]
    public async Task IndependentGenerationIsBoundedAndDoesNotRetryProtocolOrProviderErrors(string failure, int expected)
    {
        var journal = new Journal();
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("openai", Fixture("openai", failure)))));
        using (IndependentContext(journal))
            await Assert.ThrowsAnyAsync<Exception>(() => Client(http, "openai").CallAsync(Request(), Ct));
        Assert.Equal(expected, httpCalls(http));
        var snapshot = JsonSerializer.Serialize(journal.State);
        using (IndependentContext(journal))
            await Assert.ThrowsAnyAsync<Exception>(() => Client(http, "openai").CallAsync(Request(), Ct));
        Assert.Equal(expected, httpCalls(http)); Assert.Equal(snapshot, JsonSerializer.Serialize(journal.State));
    }

    [Fact]
    public async Task IndependentGenerationNeverFollowsCancellationOrReusesAnUnfinishedOwner()
    {
        var journal = new Journal();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("openai",
            new FragmentStream(Encoding.UTF8.GetBytes(Fixture("openai", "truncated")), waitAtEnd: true)))));
        using (IndependentContext(journal))
        {
            var call = Client(http, "openai").CallAsync(Request(), cancel.Token);
            await journal.FirstPartial.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        }
        using (IndependentContext(journal))
            await Assert.ThrowsAnyAsync<Exception>(() => Client(http, "openai").CallAsync(Request(), Ct));
        Assert.Equal(1, httpCalls(http)); Assert.Equal("cancelled", Assert.Single(journal.State!.Attempts).Failure);
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("copilot")]
    [InlineData("anthropic")]
    public async Task CapturedIndependentGenerationCanReplaceAnUnterminatedSseFrame(string type)
    {
        var journal = new Journal();
        var calls = 0;
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response(type,
            ++calls == 1 ? "data: {\"unfinished\":" : Fixture(type)))));
        using (IndependentContext(journal))
            Assert.Equal("café", (await Client(http, type).CallAsync(Request(structured: true), Ct)).Json!["value"]!.GetValue<string>());
        Assert.Equal(2, calls);
        var attempts = journal.State!.Attempts;
        Assert.Equal(2, attempts.Count);
        Assert.Equal("abandoned; independent tool-free generation retry", attempts[0].RetryDecision);
        Assert.NotNull(attempts[0].PartialBodyBase64);
        Assert.Null(attempts[0].AssembledBody);
        Assert.NotEqual(true, attempts[0].UsageKnown);
        Assert.True(attempts[1].ProtocolComplete);
    }

    [Fact]
    public async Task TimedOutProgressWritesDoNotReplaceExhaustedProviderFailureWithStaleCancellation()
    {
        var journal = new TimedOutProgressJournal();
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("openai", Fixture("openai", "truncated")))));
        using var context = new LLMHttpRetryContext("request", journal,
            new() { MaxAttempts = 3, MaxUncertainRetries = 1, AttemptTimeoutMilliseconds = 100,
                BaseDelayMilliseconds = 1, MaxDelayMilliseconds = 1 }, 5_000).Activate();
        var failure = await Assert.ThrowsAsync<LLMProviderException>(() => Client(http, "openai").CallAsync(Request(), Ct));
        Assert.Equal(LLMProviderFailureKind.Timeout, failure.Kind);
        Assert.True(failure.RetryExhausted);
        Assert.Equal(2, failure.AttemptCount);
        Assert.Equal(2, httpCalls(http));
        Assert.All(journal.Inner.State!.Attempts, a => { Assert.Equal("timeout", a.Failure); Assert.NotNull(a.PartialBodyBase64); });
        Assert.Equal("blocked; captured retry allowance exhausted", journal.Inner.State.Attempts[^1].RetryDecision);
    }

    private sealed class TimedOutProgressJournal : ILLMHttpRetryJournal
    {
        internal Journal Inner { get; } = new();
        public Task<LLMHttpRetryState?> LoadAsync(CancellationToken ct) => Inner.LoadAsync(ct);
        public async Task SaveAsync(LLMHttpRetryState state, CancellationToken ct)
        {
            if (state.Attempts.LastOrDefault() is { Failure: null, PartialBodyBase64: not null } && ct.CanBeCanceled)
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            await Inner.SaveAsync(state, ct);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task GenuineProgressStorageFailureNeverAuthorizesIndependentGeneration(bool unrelatedCancellation)
    {
        var expected = unrelatedCancellation ? (Exception)new OperationCanceledException("Storage cancelled without the supplied token.") : new IOException("Storage failed.");
        var journal = new FailedProgressJournal(expected);
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("openai", Fixture("openai", "truncated")))));
        using var context = new LLMHttpRetryContext("request", journal,
            new() { MaxAttempts = 3, MaxUncertainRetries = 1, BaseDelayMilliseconds = 1, MaxDelayMilliseconds = 1 }, 5_000).Activate();
        var actual = await Record.ExceptionAsync(() => Client(http, "openai").CallAsync(Request(), Ct));
        Assert.Same(expected, actual);
        Assert.Equal(1, httpCalls(http));
        Assert.NotNull(Assert.Single(journal.Inner.State!.Attempts).PartialBodyBase64);
    }

    private sealed class FailedProgressJournal(Exception failure) : ILLMHttpRetryJournal
    {
        internal Journal Inner { get; } = new();
        public Task<LLMHttpRetryState?> LoadAsync(CancellationToken ct) => Inner.LoadAsync(ct);
        public Task SaveAsync(LLMHttpRetryState state, CancellationToken ct)
        {
            if (state.Attempts.LastOrDefault() is { Failure: null, PartialBodyBase64: not null } && ct.CanBeCanceled) throw failure;
            return Inner.SaveAsync(state, ct);
        }
    }

    private static IDisposable IndependentContext(Journal journal) => new LLMHttpRetryContext("request", journal,
        new() { MaxAttempts = 3, MaxUncertainRetries = 1, BaseDelayMilliseconds = 1, MaxDelayMilliseconds = 1 }, 10_000).Activate();

    [Theory]
    [InlineData("openai", false)] [InlineData("copilot", false)] [InlineData("anthropic", false)]
    [InlineData("anthropic", true)]
    public async Task ObservedExhaustionOrFinalUsageCannotRegenerateWhenTheLastProtocolMarkerIsLost(string type, bool finalUsage)
    {
        var body = Fixture(type, finalUsage ? null : "no-usage");
        body = type == "anthropic"
            ? body.Replace(Event(new { type = "message_stop" }), "", StringComparison.Ordinal)
            : body.Replace("data: [DONE]\n\n", "", StringComparison.Ordinal);
        if (!finalUsage) body = type == "anthropic"
            ? body.Replace("\"stop_reason\":\"end_turn\"", "\"stop_reason\":\"max_tokens\"", StringComparison.Ordinal)
            : body.Replace("\"finish_reason\":\"stop\"", "\"finish_reason\":\"length\"", StringComparison.Ordinal);
        var journal = new Journal();
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response(type, body))));
        using (IndependentContext(journal))
            await Assert.ThrowsAsync<LLMProviderException>(() => Client(http, type).CallAsync(Request(), Ct));
        Assert.Equal(1, httpCalls(http));
        var attempt = Assert.Single(journal.State!.Attempts);
        Assert.Equal(finalUsage ? "end_turn" : type == "anthropic" ? "max_tokens" : "length", attempt.TerminationStatus);
        Assert.Equal(finalUsage, attempt.UsageKnown == true);
        Assert.NotEqual(true, attempt.ProtocolComplete);
    }

    [Theory]
    [InlineData("length")] [InlineData("usage_without_terminal")]
    public async Task IndependentPolicyDoesNotRegenerateReceivedExhaustionOrUsage(string outcome)
    {
        var body = Fixture("openai");
        body = outcome == "length" ? body.Replace("\"finish_reason\":\"stop\"", "\"finish_reason\":\"length\"", StringComparison.Ordinal)
            : body.Replace("data: [DONE]\n\n", "", StringComparison.Ordinal);
        var journal = new Journal();
        using var http = NewHttp(new Handler(_ => Task.FromResult(Response("openai", body))));
        using (IndependentContext(journal))
        {
            if (outcome == "length")
                Assert.Equal("length", (await Client(http, "openai").CallAsync(Request(), Ct)).Raw!["choices"]![0]!["finish_reason"]!.ToString());
            else await Assert.ThrowsAnyAsync<Exception>(() => Client(http, "openai").CallAsync(Request(), Ct));
        }
        Assert.Equal(1, httpCalls(http)); Assert.True(journal.State!.Attempts.Single().UsageKnown);
    }
    private static RoutingLLMClient Client(HttpClient http, string type) => new(http, Options(Provider(type)));
    private static IDisposable Context(Journal journal) => new LLMHttpRetryContext("request", journal, new() { MaxAttempts = 3, MaxUncertainRetries = 0, BaseDelayMilliseconds = 1, MaxDelayMilliseconds = 1 }).Activate();
    private static HttpResponseMessage Response(string type, string text) => Response(type, new FragmentStream(Encoding.UTF8.GetBytes(text)));
    private static HttpResponseMessage Response(string type, Stream stream)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(type == "ollama" ? "application/x-ndjson" : "text/event-stream");
        return response;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpClient, Handler> Handlers = new();
    private static HttpClient NewHttp(Handler handler) { var http = new HttpClient(handler); Handlers.Add(http, handler); return http; }
    private static int httpCalls(HttpClient http) => Handlers.GetValue(http, _ => throw new InvalidOperationException()).Calls;
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { Calls++; return send(request); }
    }
    private static string Event<T>(T value) => "data: " + JsonSerializer.Serialize(value) + "\n\n";
    private static string Fixture(string type, string? failure = null)
    {
        var usage = failure != "no-usage";
        string start, end;
        if (type == "anthropic")
        {
            start = Event(new { type = "message_start", message = new { id = "r", type = "message", role = "assistant", usage = usage ? new { input_tokens = 10, output_tokens = 0 } : null } })
                + Event(new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } })
                + Event(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = "{\"value\":\"café\"}" } });
            end = Event(new { type = "content_block_stop", index = 0 })
                + Event(new { type = "message_delta", delta = new { stop_reason = "end_turn" }, usage = usage ? new { output_tokens = 5 } : null }) + Event(new { type = "message_stop" });
        }
        else if (type == "ollama")
        {
            start = "{\"message\":{\"role\":\"assistant\",\"content\":\"{\\\"value\\\":\\\"café\\\"}\"},\"done\":false}\n";
            end = usage ? "{\"message\":{\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\",\"prompt_eval_count\":10,\"eval_count\":5}\n" : "{\"message\":{\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\"}\n";
        }
        else
        {
            start = Event(new { id = "r", choices = new[] { new { index = 0, delta = new { content = "{\"value\":\"ca" } } } })
                + Event(new { id = "r", choices = new[] { new { index = 0, delta = new { content = "fé\"}" } } } });
            end = Event(new { id = "r", choices = new[] { new { index = 0, delta = new { }, finish_reason = "stop" } } });
            if (usage) end += Event(new { id = "r", choices = Array.Empty<object>(), usage = new { prompt_tokens = 10, completion_tokens = 5, total_tokens = 15 } });
            end += "data: [DONE]\n\n";
        }
        return failure switch
        {
            "truncated" => start,
            "error" => start + (type == "ollama" ? "{\"error\":\"failed\"}\n" : Event(new { type = "error", error = new { type = "overloaded_error" } })),
            "malformed" => start + (type == "ollama" ? "{broken\n" : "data: {broken\n\n") + end,
            _ => start + end
        };
    }
    private sealed class Journal : ILLMHttpRetryJournal
    {
        internal LLMHttpRetryState? State;
        internal int Saves;
        internal bool FailTerminal, PersistBeforeFailure;
        internal TaskCompletionSource FirstPartial = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<LLMHttpRetryState?> LoadAsync(CancellationToken ct) => Task.FromResult(State is null ? null : Clone(State));
        public Task SaveAsync(LLMHttpRetryState state, CancellationToken ct)
        {
            Saves++;
            var fail = FailTerminal && state.Attempts.LastOrDefault()?.ProtocolComplete == true;
            if (!fail || PersistBeforeFailure) State = Clone(state);
            if (state.Attempts.LastOrDefault()?.PartialBodyBase64 is not null) FirstPartial.TrySetResult();
            if (fail) throw new IOException("durable publication interrupted");
            return Task.CompletedTask;
        }
        private static LLMHttpRetryState Clone(LLMHttpRetryState state) => JsonSerializer.Deserialize(JsonSerializer.Serialize(state, LLMHttpRetryJsonContext.Default.LLMHttpRetryState), LLMHttpRetryJsonContext.Default.LLMHttpRetryState)!;
    }
    private sealed class FragmentStream(byte[] bytes, bool waitAtEnd = false, int? delayAt = null, TimeSpan? pause = null) : Stream
    {
        private int _offset;
        private bool _paused;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_paused && delayAt is { } boundary && _offset >= boundary)
            { _paused = true; await Task.Delay(pause ?? TimeSpan.Zero, cancellationToken); }
            if (_offset == bytes.Length && waitAtEnd) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            var count = Math.Min(Math.Min(3, buffer.Length), bytes.Length - _offset);
            if (!_paused && delayAt is { } next && _offset < next) count = Math.Min(count, next - _offset);
            bytes.AsMemory(_offset, count).CopyTo(buffer); _offset += count;
            return count;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => bytes.Length;
        public override long Position { get => _offset; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
