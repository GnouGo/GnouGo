using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Workspace;

namespace GnOuGo.Agent.Server.Planning;

internal sealed class BaselineWorkspace
{
    private readonly string _workspace;
    private readonly string _sourcePath;
    private readonly string _destinationPath;
    internal string Source { get; }
    internal string Destination { get; }

    internal BaselineWorkspace(string workspace, string parent, string oldName, string newName)
    {
        _workspace = Path.GetFullPath(workspace);
        var segments = parent?.Split('/') ?? [];
        if (segments.Length == 0 || segments[0] != GnOuGoWorkspace.WorkflowWorkspacesSubfolder ||
            segments.Append(oldName).Append(newName).Any(s => !SafeSegment(s)) ||
            string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
            throw new PlanningConflictException("Select distinct named workspaces below the workflow directory.");
        Source = parent + "/" + oldName;
        Destination = parent + "/" + newName;
        _sourcePath = Path.GetFullPath(Path.Combine(_workspace, Source));
        _destinationPath = Path.GetFullPath(Path.Combine(_workspace, Destination));
        CheckLinks(_sourcePath);
        CheckLinks(_destinationPath);
    }

    private static bool SafeSegment(string value) => !string.IsNullOrWhiteSpace(value) && value is not ("." or "..") &&
        !value.EndsWith('.') && !value.EndsWith(' ') && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        value.IndexOfAny(['/', '\\', ':']) < 0;

    private static void CheckLinks(string path)
    {
        for (var entry = new DirectoryInfo(path); entry is not null; entry = entry.Parent)
            if (entry.LinkTarget is not null || File.Exists(entry.FullName) &&
                (File.GetAttributes(entry.FullName) & FileAttributes.ReparsePoint) != 0)
                throw new PlanningConflictException("A linked resource cannot be rebound across owners.");
    }

    internal string BindText(string original)
    {
        // Match whole directory names, including paths embedded in natural-language requirements.
        string ReplaceRoot(string text, string from, string to) => Regex.Replace(text,
            Regex.Escape(from) + @"(?=$|[/\\\s.,;:)\x22'])", _ => to, RegexOptions.CultureInvariant);
        return ReplaceRoot(ReplaceRoot(original, _sourcePath, _destinationPath), Source, Destination);
    }

    internal void BindPlan(JsonNode node)
    {
        if (node is JsonArray array)
        {
            foreach (var child in array) if (child is not null) BindPlan(child);
            return;
        }
        if (node is not JsonObject row) return;
        if (row["kind"]?.ToString() == "string" && row["text"] is JsonValue literal)
            row["text"] = BindLiteral(literal.GetValue<string>());
        if (row["objective"] is JsonValue objective) row["objective"] = BindText(objective.GetValue<string>());
        foreach (var child in row) if (child.Value is not null) BindPlan(child.Value);
    }

    private string BindLiteral(string text)
    {
        var portable = text.Replace('\\', '/');
        var absolute = Path.IsPathRooted(text) || portable.StartsWith('/') || portable.Length >= 2 && portable[1] == ':';
        var root = absolute ? _sourcePath.Replace('\\', '/') : Source;
        if (portable != root && !portable.StartsWith(root + "/", StringComparison.Ordinal))
        {
            if (absolute || portable.StartsWith("workflows/", StringComparison.OrdinalIgnoreCase) ||
                portable.Split('/').Any(s => s == "..") || portable.Contains(Source, StringComparison.OrdinalIgnoreCase) ||
                portable.StartsWith(".GnOuGo/", StringComparison.OrdinalIgnoreCase))
                throw new PlanningConflictException("A baseline resource does not belong to the selected source directory.");
            return text;
        }
        var suffix = portable[root.Length..].TrimStart('/');
        if (suffix.Length > 0 && suffix.Split('/').Any(s => !SafeSegment(s)))
            throw new PlanningConflictException("A baseline resource has an invalid workspace path.");
        var destination = Path.GetFullPath(Path.Combine(_destinationPath, suffix));
        CheckLinks(Path.Combine(_sourcePath, suffix));
        CheckLinks(destination);
        return absolute ? destination : GnOuGoWorkspace.ToWorkspaceRelativePath(destination, _workspace)!;
    }
}
