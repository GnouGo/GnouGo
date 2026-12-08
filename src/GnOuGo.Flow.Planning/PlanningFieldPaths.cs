using System.Globalization;
using System.Text.Json.Nodes;

namespace GnOuGo.Flow.Planning;

/// <summary>Read and escape exact JSON pointer coordinates.</summary>
internal static class PlanningFieldPaths
{
    internal static string Escape(string value) => value.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
    private static string Token(string value) => value.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
    private static JsonNode? Read(JsonNode root, string path)
    {
        JsonNode? current = root;
        foreach (var token in Parts(path)) current = current switch
        {
            JsonObject obj => obj[token],
            JsonArray array when Index(token, array.Count) is { } index => array[index],
            _ => throw new InvalidOperationException("The exact field does not exist: " + path)
        };
        return current;
    }
    internal static JsonNode? ReadOptional(JsonNode root, string path)
    { try { return Read(root, path); } catch (InvalidOperationException) { return null; } }
    private static IEnumerable<string> Parts(string path)
    {
        if (path.Length == 0) yield break;
        if (!path.StartsWith('/')) throw new InvalidOperationException("An absolute field pointer is required.");
        foreach (var token in path.Split('/').Skip(1))
        {
            for (var i = 0; i < token.Length; i++) if (token[i] == '~' && (++i == token.Length || token[i] is not ('0' or '1'))) throw new InvalidOperationException("Invalid pointer escape.");
            yield return Token(token);
        }
    }
    private static int? Index(string token, int count) => int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
        token == index.ToString(CultureInfo.InvariantCulture) && index >= 0 && index < count ? index : null;
}
