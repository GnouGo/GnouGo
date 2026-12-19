#:package Microsoft.CodeAnalysis.CSharp@5.9.0

using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.Json.Nodes;

const string project = "src/GnOuGo.Flow.Planning";
var revision = args.SingleOrDefault();
var files = (revision is null
    ? Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
        .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
    : Git("ls-tree", "-r", "--name-only", revision, "--", project).Where(file => file.EndsWith(".cs", StringComparison.Ordinal)))
    .Select(file => {
        var lines = revision is null ? File.ReadAllLines(file) : Git("show", $"{revision}:{file}");
        var root = CSharpSyntaxTree.ParseText(string.Join('\n', lines)).GetRoot();
        var nodes = root.DescendantNodes().ToArray();
        return new {
            name = Path.GetFileName(file),
            lines = lines.Length,
            source = lines.Count(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal)),
            nodes = nodes.Count(Decision),
            methods = nodes.OfType<MethodDeclarationSyntax>().Select(method => new {
                name = method.Identifier.Text, nodes = method.DescendantNodes().Count(Decision)
            }).ToArray()
        };
    }).ToArray();

foreach (var compact in new[] { false, true })
{
    var part = files.Where(file => !compact || file.name.StartsWith("PlanningCompactConstruction.", StringComparison.Ordinal)).ToArray();
    var methods = part.SelectMany(file => file.methods).ToArray();
    Console.WriteLine(new JsonObject {
        ["compact"] = compact, ["files"] = part.Length, ["lines"] = part.Sum(file => file.lines),
        ["source"] = part.Sum(file => file.source), ["methods"] = methods.Length, ["nodes"] = part.Sum(file => file.nodes),
        ["largest"] = new JsonArray(methods.OrderByDescending(method => method.nodes).ThenBy(method => method.name, StringComparer.Ordinal)
            .Take(5).Select(method => (JsonNode)new JsonObject { ["method"] = method.name, ["nodes"] = method.nodes }).ToArray())
    }.ToJsonString());
}

static bool Decision(SyntaxNode node) => node is IfStatementSyntax or ConditionalExpressionSyntax or CaseSwitchLabelSyntax or CasePatternSwitchLabelSyntax
    or SwitchExpressionArmSyntax or ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax
    or DoStatementSyntax or CatchClauseSyntax or BinaryPatternSyntax ||
    node.IsKind(SyntaxKind.LogicalAndExpression) || node.IsKind(SyntaxKind.LogicalOrExpression);

// Measure the comparison revision in memory, without changing the checkout.
static string[] Git(params string[] arguments)
{
    var start = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var lines = new List<string>();
    while (process.StandardOutput.ReadLine() is { } line) lines.Add(line);
    process.WaitForExit();
    if (process.ExitCode != 0) throw new InvalidOperationException("Failed to read the requested source revision.");
    return lines.ToArray();
}
