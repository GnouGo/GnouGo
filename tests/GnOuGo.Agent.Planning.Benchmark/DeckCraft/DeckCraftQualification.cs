using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Integrations;
using GnOuGo.Flow.Core.Planning;

internal static class DeckCraftQualification
{
    internal const string Version = "deckcraft-eight-slides-v2";
    private const string Source = "4a980c33ddf37eb64157777fcaeab6d19baa5878";
    private static string Fixture(string name) => Path.Combine("tests", "GnOuGo.Agent.Planning.Benchmark", "DeckCraft", name);
    internal static string IllustrationDigest() => Hash(Fixture("panel-k.png"));
    internal static bool ReleasedStagedInput(JsonArray events) => events.OfType<JsonObject>().Any(e =>
        e["server"]?.ToString() == "GnOuGo.Document.Mcp" && e["tool"]?.ToString() == "document_release_temporary" &&
        e["error"]?.GetValue<bool>() == false && e["result"]?["released"]?.GetValue<bool>() == true);
    private static string Hash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    internal static string PrepareDirectory(string workspace, string campaign, string run, bool requireExisting = false)
    {
        var path = Path.GetFullPath(Path.Combine(workspace, "workflows", campaign, run));
        var directory = requireExisting ? new DirectoryInfo(path) : Directory.CreateDirectory(path);
        for (var p = directory; p is not null; p = p.Parent)
            if (p.LinkTarget is not null) throw new PlanningConflictException("A linked DeckCraft workspace is outside the run grant.");
        var source = Fixture("panel-k.png");
        var owned = Path.Combine(path, "illustration.png");
        if (!requireExisting && Path.Exists(owned))
            throw new PlanningConflictException("A fresh run cannot adopt an existing file as its staged input.");
        if (new FileInfo(owned).LinkTarget is not null) throw new PlanningConflictException("The staged input is linked.");
        if (!File.Exists(owned))
        {
            if (requireExisting) throw new PlanningConflictException("The captured DeckCraft illustration is missing.");
            File.Copy(source, owned, false);
        }
        if (Hash(owned) != Hash(source)) throw new PlanningConflictException("The illustration changed.");
        return path;
    }

    internal static string ExistingDirectory(string workspace, string campaign, string run)
    {
        var folder = new DirectoryInfo(Path.GetFullPath(Path.Combine(workspace, "workflows", campaign, run)));
        if (!folder.Exists) throw new PlanningConflictException("The original DeckCraft workspace is missing.");
        for (var dir = folder; dir is not null; dir = dir.Parent)
            if (dir.LinkTarget is not null) throw new PlanningConflictException("The DeckCraft workspace changed.");
        return folder.FullName;
    }

    internal static async Task<(int OutputTokens, int InputTokens)> ReviewCapacityAsync(ILLMCapabilityResolver resolver,
        string? provider, string model, int workflowOutputLimit, CancellationToken ct)
    {
        if (await resolver.SupportsVisionAsync(provider, model, ct) != true)
            throw new PlanningConflictException("The configured model has no verified vision capability for this presentation.");
        var output = LiveWorkflowEvaluation.BoundExecutionOutput(BusinessAgentTaskRunner.MaximumDecisionOutputTokens, workflowOutputLimit);
        var input = await resolver.InputTokenAllowanceAsync(provider, model, output, ct);
        return input is > 0 ? (output, input.Value) :
            throw new PlanningConflictException("The configured model has no verified input allowance for visual review.");
    }

    internal static string PublicationContinuation(string relative) =>
        "Reuse the imported creation, review, revision and save tasks. Preserve their original requirements and verify the completed workflow through fresh reviews. " +
        $"Complete the public delivery after final verification. Publish {relative}/before.pptx and {relative}/after.pptx with document_publish. " +
        $"Return presentationPath as {relative}/after.pptx and return beforeDownload and afterDownload from the respective downloadPath receipts. " +
        "The qualification caller then downloads both references, verifies the same origin, HTTP success, size and SHA-256 against the run-owned files, and records that evidence.";

    internal static string Brief(string directory, string relative, (int OutputTokens, int InputTokens) capacity)
    {
        return File.ReadAllText(Fixture("scenario.md")) +
            "\nConstruct the eight editable slides and save before.pptx in the same business block. Evaluate cross-slide visual consistency in the image-bearing review passes of the reopened deck. " +
            $"\nThe run owns {directory}. Use absolute file arguments under that directory. The supplied file is illustration.png. " +
            $"Declare a caller output named presentationPath with the delivered workspace path {relative}/after.pptx. " +
            $"After final verification use two explicit document_publish calls with filePath {relative}/before.pptx and {relative}/after.pptx. " +
            "Return beforeDownload and afterDownload to the caller from the two Files downloadPath receipts. " +
            "The qualification caller uses those references to download both files from the same-origin Files endpoint. " +
            "It accepts delivery only when each HTTP 200 response has the same byte count and SHA-256 as its corresponding run-owned presentation. " +
            "The pinned registry publishes slide.notes (text, zero-based index) and chart.data (optional categories, levels, series and shape id). Use list_commands filtered by the exact command ID before run_command or batch. " +
            "When selecting a correction step, select go_to_slide together with its edit operations. inspect_slide reads by index without selecting that slide. go_to_slide selects the slide and clears shape selection. " +
            "Use the integer native shape IDs returned by inspect_slide. Bind chart.data params.id and set_text id to the observed integer. For shape.fill, shape.move and shape.resize, discover the exact command and pass the observed integers in params.ids. " +
            "Extract the observed chart's typed data, check the exact category order and original Dossiers values with deterministic guards, and assemble the replacement series deterministically from the two unchanged observed values and the requested Centre value. " +
            "Keep opaque inspections available as evidence. To index a collection of these observations, encode each item as JSON text in the collecting loop and retain its order, or inspect a slide directly by its known index for an explicit edit. " +
            "The specialized insert_table accepts rows, cols and data as rows of strings. " +
            "The configured business agent receives each successful render_slide image in its next multimodal decision. " +
            "Its mcp.result evidence pins the approved tool ID and request; the projected image block contains image.sha256. " +
            $"The runner can return that observed digest and a structured visual assessment. At its maximum of {capacity.OutputTokens} output tokens per visual decision, the configured deployment has a conservative input allowance of {capacity.InputTokens} tokens for the entire request, including its images. Allow for the image-bearing call and prior decisions in each task budget. Each actual request is admitted at dispatch. " +
            "Keep before.pptx as evidence. In each pass render each slide once in its review iteration. Compare the observed palette, typography and layout recorded by the eight image-bearing decisions to assess cross-slide consistency. Return a structured findings array, empty if clear. " +
            "Use zero-based slide numbers. Each finding includes slide, sha256, region, problem, severity, proposedCorrection and uncertainty. " +
            "Use the same closed finding object in the review runner's output schema and the review group's original findings input. Set additionalProperties to false on each findings item so the initial decision's observed findings bind directly into final review. " +
            "Finish the assessment while its image is in the actual vision request. Select the affected slide before editing. " +
            "Use a nullable prior digest in the reusable review context. The initial pass supplies null and empty original findings. The final pass supplies each slide's observed before-render digest and original findings, and its image-bearing decision returns a resolutions array in its finish payload with slide, beforeSha256, afterSha256, problem and description. " +
            "Copy the original problem and describe the observed fix. Finish with eight reviewed renders from the reopened delivery.";
    }

    internal static Dictionary<string, McpServerOptions> Configuration(string? directory)
    {
        var binary = Environment.GetEnvironmentVariable("GNOUGO_DECKCRAFT_CLI") ?? throw new InvalidOperationException("Set GNOUGO_DECKCRAFT_CLI to the qualified binary.");
        var settings = DeckCraftMcp.ForWorkspace(binary, directory ?? throw new InvalidOperationException("DeckCraft requires a run directory."));
        _ = Capture(settings);
        return new(StringComparer.Ordinal) { ["DeckCraft"] = settings };
    }

    internal static JsonObject Capture(McpServerOptions config)
    {
        var binary = config.Command!;
        var receipt = JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(binary)!, "installation.json")))!;
        var digest = Hash(binary);
        if (receipt["source"]?.ToString() != Source || receipt["cli_sha256"]?.ToString() != digest ||
            receipt["patch_sha256"]?.ToString() != Hash(Path.Combine("packaging", "deckcraft", "editable-column-chart.patch")))
            throw new PlanningConflictException("The DeckCraft binary or workbook patch differs from its build receipt.");
        return new() { ["transport"] = "stdio", ["source"] = Source, ["patch_sha256"] = receipt["patch_sha256"]!.DeepClone(),
            ["binary_sha256"] = digest, ["target"] = receipt["target"]!.DeepClone() };
    }

    internal static bool Allows(string tool) => tool is "new_presentation" or "open_presentation" or "save_presentation" or
        "inspect_document" or "inspect_slide" or "render_slide" or "add_slide" or "go_to_slide" or "add_shape" or
        "add_text_box" or "set_text" or "insert_picture" or "insert_table" or "insert_chart" or "list_commands" or "batch" or "run_command";

    internal static void CheckArguments(string tool, JsonObject args, string root)
    {
        static void Deny() => throw new PlanningConflictException("The DeckCraft arguments exceed the approved presentation scope.");
        if (tool == "list_commands" && string.IsNullOrWhiteSpace(args["filter"]?.ToString())) Deny();
        if (tool is "open_presentation" or "save_presentation" or "insert_picture")
        {
            var path = args["path"]?.ToString();
            if (path is null || !Path.IsPathFullyQualified(path) || new FileInfo(path).LinkTarget is not null) Deny();
            var allowed = tool == "insert_picture" ? new[] { "illustration.png" } : ["before.pptx", "after.pptx"];
            if (!allowed.Any(name => Path.GetFullPath(path!) == Path.GetFullPath(Path.Combine(root, name)))) Deny();
        }
        if (tool == "render_slide" && args["path"] is not null) Deny();
        if (tool == "run_command") CheckCommand(args);
        if (tool == "batch")
        {
            if (args["commands"] is not JsonArray { Count: > 0 and <= 128 } commands) throw new PlanningConflictException("Invalid presentation batch.");
            foreach (var item in commands) CheckCommand(item);
        }
        static void CheckCommand(JsonNode? item)
        {
            if (item?["command"]?.ToString() is not ("slide.notes" or "chart.data" or
                "table.style" or "table.cellFill" or "shape.fill" or "shape.move" or "shape.resize" or
                "text.size" or "text.color" or "text.bold" or "slide.background")) Deny();
        }
    }

    internal static JsonNode? Observe(McpCallResult result)
    {
        if (result.ContentBlocks?.OfType<JsonObject>().FirstOrDefault(b => b["type"]?.ToString() == "image") is not { } block)
            return result.Content?.DeepClone();
        var bytes = Convert.FromBase64String(block["data"]!.GetValue<string>());
        return new JsonObject { ["mimeType"] = block["mimeType"]?.DeepClone(), ["size"] = bytes.Length,
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
    }

    internal static async Task<JsonObject> VerifyAsync(JsonObject report, string workspace, string evidenceDirectory, WorkflowRun journal, CancellationToken ct)
    {
        var folder = Path.Combine(workspace, report["workspace_relative"]!.ToString());
        var evidence = new JsonObject { ["version"] = Version, ["passed"] = false };
        var events = report["events"]!.AsArray().OfType<JsonObject>().Where(e => e["server"]?.ToString() == "DeckCraft" && e["error"]?.GetValue<bool>() == false).ToArray();
        var archive = new JsonArray();
        IWorkflowImageStore imageStore = LiveWorkflowEvaluation.ExecutionStore(workspace);
        foreach (var render in events.Where(e => e["tool"]?.ToString() == "render_slide"))
        {
            if (render["result"]?["sha256"]?.ToString() is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigitLower)) continue;
            var bytes = await imageStore.GetAsync(journal.TenantId, journal.RunId, digest, ct);
            if (bytes is null || Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest) continue;
            var name = "renders/" + digest + ".png";
            Directory.CreateDirectory(Path.Combine(evidenceDirectory, "renders"));
            await File.WriteAllBytesAsync(Path.Combine(evidenceDirectory, name), bytes, ct);
            archive.Add(new JsonObject { ["slide"] = render["arguments"]?["slide"]?.DeepClone(),
                ["started"] = render["started"]?.DeepClone(), ["sha256"] = digest, ["file"] = name });
        }
        evidence["renders"] = archive;
        if (journal.FinalizationCompleted)
            evidence["staged_illustration_released"] = report["verified_publication"]?.GetValue<bool>() == true
                ? ReleasedStagedInput(report["events"]!.AsArray()) && !Path.Exists(Path.Combine(folder, "illustration.png"))
                : ReleaseIllustration(report, workspace, folder);
        if (journal.Result?.Success != true || !journal.FinalizationCompleted) return evidence;
        var initialOpen = Array.FindIndex(events, e => e["tool"]?.ToString() == "open_presentation" &&
            e["arguments"]?["path"]?.ToString() is { } path && Path.GetFullPath(path) == Path.GetFullPath(Path.Combine(folder, "before.pptx")));
        var reopened = Array.FindLastIndex(events, e => e["tool"]?.ToString() == "open_presentation" &&
            e["arguments"]?["path"]?.ToString() is { } path && Path.GetFullPath(path) == Path.GetFullPath(Path.Combine(folder, "after.pptx")));
        var finalRenders = events.Skip(reopened + 1).Where(e => e["tool"]?.ToString() == "render_slide" && e["result"]?["sha256"] is not null).ToArray();
        var reviews = report["vision_receipts"]?.AsArray().OfType<JsonObject>().ToArray() ?? [];
        var visual = VisualReview(events, reviews, initialOpen, reopened);
        evidence["visual_report"] = visual;
        var expected = report["workspace_relative"]!.ToString() + "/after.pptx";
        var caller = report["caller_response"];
        var correctOutput = journal.Result.Outputs?["presentationPath"]?.ToString() == expected &&
            caller?["run"]?.ToString() == journal.RunId && caller["agent"]?.ToString() == report["run"]?.ToString() &&
            CallerPath(caller["text"]?.ToString()) == expected &&
            (!ServerFileDelivery.Required(report) ||
             ServerFileDelivery.Received(report, folder, "before.pptx", journal.Result.Outputs?["beforeDownload"]?.ToString()) &&
             ServerFileDelivery.Received(report, folder, "after.pptx", journal.Result.Outputs?["afterDownload"]?.ToString()));
        var start = new ProcessStartInfo("python") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(Fixture("verify-deck.py")); start.ArgumentList.Add(folder);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var err = process.StandardError.ReadToEndAsync(ct);
        try { await process.WaitForExitAsync(ct); } catch { if (!process.HasExited) process.Kill(true); throw; }
        evidence["structural"] = process.ExitCode == 0 ? JsonNode.Parse(await output) : JsonValue.Create(await err);
        evidence["caller_output_matches"] = correctOutput;
        var requiresStructuredQuality = report["session"]?["construction"]?["checkpoints"] is JsonArray checkpoints &&
            checkpoints.Any(checkpoint => checkpoint?["fragment"]?["reconstructedTasks"] is JsonArray paths &&
                paths.Any(path => path?.ToString() == "/tasks/step_17_final_quality"));
        var reportedQuality = StructuredQuality(journal.Result.Outputs?["qualityReport"]);
        if (requiresStructuredQuality || reportedQuality is not null) evidence["workflow_quality"] = reportedQuality?.DeepClone();
        evidence["reopened_slide_coverage"] = visual["final_complete"]!.DeepClone();
        evidence["initial_vision_observed"] = visual["initial_complete"]!.DeepClone();
        evidence["final_vision_coverage"] = finalRenders.Length >= 8 && finalRenders.All(e => reviews.Any(r => Reviewed(e, r)));
        var cycles = CorrectionCycles(events, reviews);
        evidence["correction_cycles"] = cycles;
        var archived = archive.OfType<JsonObject>().Select(r => r["sha256"]!.ToString()).ToHashSet();
        evidence["passed"] = process.ExitCode == 0 && correctOutput &&
            (!requiresStructuredQuality && reportedQuality is null || reportedQuality?["status"]?.ToString() == "sufficient") &&
            cycles is > 0 and <= 2 && visual["corrections_verified"]!.GetValue<bool>() &&
            evidence["staged_illustration_released"]?.GetValue<bool>() == true &&
            visual["initial"]!.AsArray().Concat(visual["final"]!.AsArray()).All(r => archived.Contains(r!["sha256"]!.ToString())) &&
            finalRenders.All(e => archived.Contains(e["result"]!["sha256"]!.ToString())) && evidence["reopened_slide_coverage"]!.GetValue<bool>() &&
            evidence["initial_vision_observed"]!.GetValue<bool>() && evidence["final_vision_coverage"]!.GetValue<bool>() &&
            finalRenders.All(e => reviews.Any(r => Reviewed(e, r) && Findings(r) is { Count: 0 }));
        return evidence;
    }

    internal static JsonObject? StructuredQuality(JsonNode? output)
    {
        if (output is not JsonValue value || !value.TryGetValue<string>(out var text) || !text.TrimStart().StartsWith('{')) return null;
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static bool ReleaseIllustration(JsonObject report, string workspace, string folder)
    {
        var campaign = report["campaign"]!.ToString();
        var run = report["run"]!.ToString();
        if (new[] { campaign, run }.Any(s => s.Length == 0 || !s.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) ||
            Path.GetFullPath(folder) != Path.GetFullPath(Path.Combine(workspace, "workflows", campaign, run))) return false;
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
            if (dir.LinkTarget is not null) return false;
        var file = new FileInfo(Path.Combine(folder, "illustration.png"));
        if (file.LinkTarget is not null) return false;
        if (!file.Exists) return true;
        if (Hash(file.FullName) != Hash(Fixture("panel-k.png"))) return false;
        file.Delete();
        return !File.Exists(file.FullName);
    }

    internal sealed class CorrectionLimit
    {
        private readonly object _gate = new();
        private bool _pending;
        private int _passes;

        internal void Observe(JsonObject review)
        {
            if (Findings(review) is { Count: > 0 }) lock (_gate) _pending = true;
        }

        internal void BeforeTool(string tool)
        {
            if (!IsMutation(tool)) return;
            lock (_gate)
            {
                if (!_pending) return;
                if (_passes >= 2) throw new PlanningConflictException("The two visual correction passes are exhausted.");
                _passes++;
                _pending = false;
            }
        }
    }

    private static bool IsMutation(string? tool) => tool is "run_command" or "batch" or "add_slide" or
        "set_text" or "add_text_box" or "add_shape" or "insert_table" or "insert_chart" or "insert_picture";

    internal static JsonObject VisualReview(JsonObject[] events, JsonObject[] reviews, int initialOpen, int finalOpen)
    {
        var initial = new JsonArray();
        var final = new JsonArray();
        var result = new JsonObject { ["initial"] = initial, ["final"] = final, ["initial_complete"] = false,
            ["final_complete"] = false, ["corrections_verified"] = false };
        if (initialOpen < 0 || finalOpen <= initialOpen || finalOpen >= events.Length) return result;

        // A render of a subsequently changed in-memory document cannot attest to the opened file.
        var firstEdit = Array.FindIndex(events, initialOpen + 1, e => IsMutation(e["tool"]?.ToString()) ||
            e["tool"]?.ToString() == "open_presentation");
        if (firstEdit < 0 || firstEdit > finalOpen) return result;
        var initialValid = Collect(initial, initialOpen + 1, firstEdit, Timestamp(events[firstEdit], "started"));
        var finalValid = Collect(final, finalOpen + 1, events.Length, null);
        result["initial_complete"] = initialValid && Complete(initial);
        result["final_complete"] = finalValid && Complete(final) && final.All(r => r!["findings"]!.AsArray().Count == 0) &&
            !events.Skip(finalOpen + 1).Any(e => IsMutation(e["tool"]?.ToString()) ||
            e["tool"]?.ToString() == "open_presentation");
        var edits = new HashSet<int>();
        int? selected = null;
        foreach (var evt in events[(initialOpen + 1)..finalOpen])
        {
            var tool = evt["tool"]?.ToString();
            if (tool == "go_to_slide") selected = evt["arguments"]?["index"]?.GetValue<int>();
            if (tool == "inspect_document") selected = SelectedSlide(evt) ?? selected;
            if (tool is "new_presentation" or "open_presentation" or "add_slide") selected = null;
            if (IsMutation(tool) && selected.HasValue) edits.Add(selected.Value);
        }
        var findings = initial.OfType<JsonObject>().SelectMany(render =>
            render["findings"]!.AsArray().Select(finding => (render, finding))).ToArray();
        result["corrections_verified"] = findings.Length > 0 && findings.All(pair =>
        {
            var (render, finding) = pair;
            var slide = render["slide"]!.GetValue<int>();
            var digest = render["sha256"]!.ToString();
            return finding is JsonObject issue && edits.Contains(slide) &&
                issue["slide"]?.ToString() == render["slide"]!.ToString() && issue["sha256"]?.ToString() == digest &&
                new[] { "region", "problem", "severity", "proposedCorrection", "uncertainty" }.All(key => !string.IsNullOrWhiteSpace(issue[key]?.ToString())) &&
                final.OfType<JsonObject>().Any(reviewed => reviewed["slide"]!.GetValue<int>() == slide && reviewed["sha256"]!.ToString() != digest &&
                    reviewed["resolutions"]!.AsArray().OfType<JsonObject>().Any(resolution => resolution["slide"]?.ToString() == render["slide"]!.ToString() &&
                        resolution["beforeSha256"]?.ToString() == digest && resolution["afterSha256"]?.ToString() == reviewed["sha256"]!.ToString() &&
                        resolution["problem"]?.ToString() == issue["problem"]!.ToString() && !string.IsNullOrWhiteSpace(resolution["description"]?.ToString())));
        });
        return result;

        static bool Complete(JsonArray renders) => renders.Select(r => r!["slide"]!.GetValue<int>()).ToHashSet().SetEquals(Enumerable.Range(0, 8));
        static int? SelectedSlide(JsonObject evt) => evt["result"] is JsonObject document &&
            document["selection"] is JsonObject selection && selection["slide"] is JsonValue number && number.TryGetValue<int>(out var index) ? index : null;

        bool Collect(JsonArray target, int from, int to, DateTimeOffset? until)
        {
            var observed = new HashSet<(JsonObject Receipt, int Index)>();
            var reported = new HashSet<(JsonObject Receipt, int Index)>();
            int? current = null;
            foreach (var evt in events[from..to])
            {
                switch (evt["tool"]?.ToString())
                {
                    case "go_to_slide": current = evt["arguments"]?["index"]?.GetValue<int>(); break;
                    case "inspect_document": current = SelectedSlide(evt) ?? current; break;
                    case "new_presentation" or "open_presentation" or "add_slide" or "batch" or "run_command": current = null; break;
                    case "render_slide":
                        if ((evt["arguments"]?["slide"]?.GetValue<int>() ?? current) is not int slide ||
                            evt["result"]?["sha256"]?.ToString() is not string sha) break;
                        foreach (var review in reviews.Where(r => Reviewed(evt, r) &&
                            (until is null || Timestamp(r, "received") <= until)))
                        {
                            var assessment = Assessment(review)!;
                            var local = new JsonArray();
                            var findings = assessment["findings"]!.AsArray();
                            for (var i = 0; i < findings.Count; i++)
                            {
                                if (findings[i] is not JsonObject issue) return false;
                                reported.Add((review, i));
                                if (issue["slide"]?.ToString() != slide.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                                    issue["sha256"]?.ToString() != sha) continue;
                                local.Add(issue.DeepClone());
                                observed.Add((review, i));
                            }
                            target.Add(new JsonObject { ["slide"] = slide, ["sha256"] = sha, ["request"] = review["request"]?.DeepClone(),
                                ["findings"] = local, ["resolutions"] = assessment["resolutions"]?.DeepClone() as JsonArray ?? [] });
                        }
                        break;
                }
            }
            return observed.SetEquals(reported);
        }
    }

    internal static int CorrectionCycles(JsonObject[] events, JsonObject[] reviews)
    {
        // Several findings from the same review pass can precede a single edit pass.
        var findings = reviews.Where(r => Findings(r) is { Count: > 0 }).Select(r => Timestamp(r, "received"))
            .Where(t => t.HasValue).Order().ToArray();
        var mutations = events.Where(e => IsMutation(e["tool"]?.ToString()))
            .Select(e => Timestamp(e, "started")).Where(t => t.HasValue).Order().ToArray();
        var passes = 0;
        var next = 0;
        foreach (var mutation in mutations)
        {
            if (next == findings.Length || findings[next] > mutation) continue;
            passes++;
            while (next < findings.Length && findings[next] <= mutation) next++;
        }
        return passes;
    }

    private static string? CallerPath(string? text)
    {
        if (text is null || !text.TrimStart().StartsWith('{')) return text;
        try { return JsonNode.Parse(text)?["presentationPath"]?.ToString(); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static DateTimeOffset? Timestamp(JsonObject receipt, string field)
    {
        if (receipt[field] is not JsonValue value) return null;
        // Live vision receipts hold typed instants. Formatting them first loses
        // subsecond ordering and can introduce a locale-specific calendar date.
        if (value.TryGetValue<DateTimeOffset>(out var timestamp)) return timestamp;
        return value.TryGetValue<string>(out var text) &&
            DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out timestamp) ? timestamp : null;
    }

    private static bool Reviewed(JsonObject render, JsonObject review) =>
        Timestamp(review, "started") >= Timestamp(render, "started") && Findings(review) is not null &&
        review["images"]?.AsArray().Any(i => i?.ToString() == render["result"]!["sha256"]!.ToString()) == true;

    private static JsonArray? Findings(JsonObject review) => Assessment(review)?["findings"] as JsonArray;

    private static JsonObject? Assessment(JsonObject review)
    {
        var response = review["response"] as JsonObject;
        if (response?["findings"] is JsonArray) return response;
        if (response?["action"]?.ToString() != "finish" || response["payload"] is not JsonValue payload ||
            !payload.TryGetValue<string>(out var json)) return null;
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }
}
