using System.Text.Json.Nodes;

namespace GnOuGo.AI.Local.Tests;

public sealed class ArrayGrammarTests
{
    [Theory]
    [InlineData(null, 0, "(json-integer (\",\" ws json-integer)*)?")]
    [InlineData(128, 1, "json-integer (\",\" ws json-integer)*")]
    [InlineData(128, 2, "json-integer \",\" ws json-integer (\",\" ws json-integer)*")]
    [InlineData(3, 0, "(json-integer (\",\" ws json-integer (\",\" ws json-integer)?)?)?")]
    [InlineData(3, 2, "json-integer \",\" ws json-integer (\",\" ws json-integer)?")]
    public void TypedArraysPreserveItemsAndRequiredPrefix(int? maximum, int minimum, string elements)
    {
        var schema = new JsonObject
        {
            ["type"] = "array",
            ["items"] = new JsonObject { ["type"] = "integer" },
            ["minItems"] = minimum
        };
        if (maximum.HasValue)
            schema["maxItems"] = maximum.Value;

        Assert.Contains($"\"[\" ws {elements} \"]\" ws", JsonSchemaGbnfConverter.Convert(schema));
    }
}
