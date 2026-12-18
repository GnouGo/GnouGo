using System.Text.Json;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class PlanningReadGuardTests
{
    [Fact]
    public void WideInputsPreserveEveryRequiredProducerWithoutSerializingTheGuard()
    {
        static PlanningValue Input() => new()
        {
            Kind = "object",
            Members = Enumerable.Range(0, 80).Select(i =>
                new PlanningMember($"field{i}", new() { Kind = "output", Source = $"source{i}" })).ToList()
        };
        var required = PlanningValues.ReadGuard(Input());
        var independent = PlanningValues.ReadGuard(Input());
        Assert.NotNull(required);
        Assert.NotNull(independent);
        Assert.Same(required, PlanningValues.And(required, independent));
        for (var i = 0; i < 80; i++)
            Assert.True(PlanningValues.ContainsGuard(required, new() { Kind = "present", Source = $"source{i}" }));
        var different = Input();
        different.Members[0].Value.Source = "other";
        Assert.False(PlanningValues.ContainsGuard(PlanningValues.ReadGuard(different), required));
    }

    [Fact]
    public void GuardComparisonMatchesPersistedValueIdentity()
    {
        const string input = """
            {"kind":"object","members":[{"name":"field","value":{"kind":"predicate","text":"equal","items":[
                {"kind":"output","source":"step","resultChannel":"structured","path":["x","y"]},
                {"kind":"number","number":9007199254740993}]}}]}
            """;
        static PlanningValue Read(string text) => JsonSerializer.Deserialize(text, PlanningJsonContext.Default.PlanningValue)!;
        var value = Read(input);
        Assert.True(PlanningValues.Same(value, Read(input)));
        foreach (var (before, after) in new[]
        {
            ("field", "other"), ("equal", "not_equal"), ("step", "producer"), ("structured", "raw"),
            ("\"x\",\"y\"", "\"y\",\"x\""), ("9007199254740993", "9007199254740992"),
            ("\"kind\":\"output\"", "\"kind\":\"input\"")
        })
            Assert.False(PlanningValues.Same(value, Read(input.Replace(before, after, StringComparison.Ordinal))));
        Assert.False(PlanningValues.Same(new() { Kind = "boolean", Boolean = true }, new() { Kind = "boolean", Boolean = false }));
    }
}
