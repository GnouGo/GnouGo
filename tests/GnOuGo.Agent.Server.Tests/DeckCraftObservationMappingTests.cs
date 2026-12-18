using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Scripting;

namespace GnOuGo.Agent.Server.Tests;

public sealed class DeckCraftObservationMappingTests
{
    [Theory]
    [InlineData(18, "Original")]
    [InlineData(20, "Revision")]
    public void ReferenceProjectionsPreserveAllFieldsFromEncodedInspections(int centre, string title)
    {
        var mappings = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures",
            "deckcraft-observation-mappings.json")))!.AsObject();
        var receipts = new JsonArray();
        var slides = new JsonArray();
        void Observe(string shapes, string? heading = null)
        {
            var index = receipts.Count;
            var result = new JsonObject { ["index"] = index, ["notes"] = "note " + index, ["shapes"] = JsonNode.Parse(shapes) };
            if (heading is not null) result["title"] = heading;
            var inspection = new JsonObject { ["result"] = result };
            var observations = new JsonArray(new JsonObject { ["kind"] = "render" },
                new JsonObject { ["inspection"] = inspection.ToJsonString() });
            receipts.Add(new JsonObject { ["index"] = index, ["sourceObservations"] = observations }.ToJsonString());
            slides.Add(new JsonObject { ["index"] = index });
        }

        Observe("[]", title);
        Observe("""[{"kind":"shape","text":"A"},{"kind":"shape","text":"B"},{"kind":"shape","text":"A"}]""");
        Observe("""[{"kind":"table","table":{"cells":[["Étape","N"],["Test","18"]]}}]""");
        Observe($$$"""
            [{"kind":"chart","chart":{"title":"Totals","type":"Column","categories":["N","C","S"],
              "series":[{"name":"Count","values":[12,{{{centre}}},24]}]}}]
            """);
        Observe("""[{"kind":"picture"},{"kind":"shape","placeholder":"obj","text":"Owner"}]""");
        Observe("""[{"placeholder":"title","text":"Ignore"},{"placeholder":"obj","text":"Révision"}]""");
        Observe("""[{"kind":"shape","text":"Go"},{"kind":"shape","text":" "},{"preset":"lineInv"},{"preset":"line"}]""");
        Observe("""[{"placeholder":"obj","text":"End"}]""");

        var actual = new JsonObject();
        var sandbox = new JintSandbox();
        void Project(string family, params (string Key, JsonNode? Value)[] inputs)
        {
            var source = new JsonObject();
            foreach (var (key, value) in inputs) source.Add(key, value!.DeepClone());
            var mapping = mappings[family]!;
            var script = mapping["script"]!.GetValue<string>();
            JintSandbox.ValidateMapping(script);
            var output = sandbox.ExecuteMapping(script, source, TestContext.Current.CancellationToken)!.AsObject();
            Assert.Equal(mapping["fields"]!.AsArray().Select(f => f!.GetValue<string>()), output.Select(f => f.Key));
            foreach (var (key, value) in output) actual.Add(key, value!.DeepClone());
        }

        Project("order", ("receipts", receipts), ("document", new JsonObject { ["slides"] = slides }));
        Project("text", ("titleReceipt", receipts[0]), ("pictureReceipt", receipts[4]),
            ("exampleReceipt", receipts[5]), ("summaryReceipt", receipts[7]));
        Project("chart", ("receipt", receipts[3]));
        Project("table", ("receipt", receipts[2]));
        Project("objects", ("stage", receipts[1]), ("picture", receipts[4]));
        Project("diagram", ("receipt", receipts[6]));
        var expected = JsonNode.Parse($$"""
            {
              "indices":[0,1,2,3,4,5,6,7], "documentIndices":[0,1,2,3,4,5,6,7],
              "notes":["note 0","note 1","note 2","note 3","note 4","note 5","note 6","note 7"],
              "title":["{{title}}"], "illustrationSlideText":["Owner"], "accentedSlideText":["Révision"], "summarySlideText":["End"],
              "chartTitle":["Totals"], "seriesName":["Count"], "categories":["N","C","S"], "values":[12,{{centre}},24],
              "chartType":["Column"], "chartKinds":["chart"], "table":[["Étape","N"],["Test","18"]], "tableKinds":["table"],
              "stageKinds":["shape","shape","shape"], "stageTexts":["A","B","A"], "pictureKinds":["picture"],
              "diagramKinds":["shape"], "diagramTexts":["Go"], "linePresets":["lineInv","line"]
            }
            """);
        Assert.True(JsonNode.DeepEquals(expected, actual));
    }
}
