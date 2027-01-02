using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class ReadConflictTests
{
    [Fact]
    public void AmbiguousObservationCanBeChallengedEvenWithoutAPrimaryChain()
    {
        var context = new JsonObject
        {
            ["requirements"] = new JsonArray(new JsonObject { ["original"] = "Read the current platform of bus M-02." }),
            ["independent"] = new JsonObject { ["first"] = "Previous platform", ["conflicts"] = new JsonArray("producer order") }
        };
        var first = HybridWorkflowPlanner.ConstructionReviewSchema(context);
        var challenge = JsonNode.Parse("""
            {"decision":{"verdict":"challenge","reason":"The original specifies current.","quote":"current platform"}}
            """)!;
        Assert.Empty(PlanningContractValidation.ValidateInstance(challenge, first));
        var ok = BusinessReviewProtocolTests.Report("ok");
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(ok, first));
        context["challengeUsed"] = true;
        var second = HybridWorkflowPlanner.ConstructionReviewSchema(context);
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(challenge, second));
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(ok, second));
    }

    [Fact]
    public void TypographicPunctuationIsBoundVerbatimInTheReviewMenu()
    {
        const string instruction = "Relever la référence du livre. Ajouter «É» avant l’identifiant.";
        var context = new JsonObject
        {
            ["requirements"] = new JsonArray(new JsonObject { ["original"] = instruction }),
            ["readFlow"] = new JsonObject { ["quoteRequired"] = true,
                ["argumentLinks"] = new JsonArray(new JsonObject { ["check"] = 1, ["prefix"] = "É" }) }
        };
        var schema = HybridWorkflowPlanner.ConstructionReviewSchema(context);
        var report = BusinessReviewProtocolTests.Report("ok");
        var decision = report["decision"]!;
        decision["expected"] = new JsonArray(new JsonObject { ["prefix"] = "É", ["suffix"] = "" });
        decision["quote"] = "Ajouter «É» avant l’identifiant.";
        Assert.Empty(PlanningContractValidation.ValidateInstance(report, schema));
        Assert.True(HybridWorkflowPlanner.TextExpectationsMatch(context, report));
        decision["quote"] = "Ajouter «É» avant l'identifiant.";
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(report, schema));
        Assert.False(HybridWorkflowPlanner.TextExpectationsMatch(context, report));
    }
}
