namespace GnOuGo.AI.Core;

/// <summary>Lexical state for decoded structured content across native deltas.</summary>
internal sealed class StructuralWhitespaceMonitor
{
    internal const int Limit = 4096;
    private bool _quoted;
    private bool _escaped;
    private int _run;

    internal void Observe(string? fragment)
    {
        foreach (var character in fragment.AsSpan())
        {
            if (_quoted)
            {
                if (_escaped) _escaped = false;
                else if (character == '\\') _escaped = true;
                else if (character == '"') _quoted = false;
            }
            else if (character is ' ' or '\t' or '\r' or '\n')
            {
                if (++_run == Limit) throw new StructuredOutputStalledException();
                continue;
            }
            else if (character == '"') _quoted = true;
            _run = 0;
        }
    }
}

public sealed class StructuredOutputStalledException() : Exception(
    "Structured generation stopped after 4096 consecutive JSON whitespace characters outside a string.")
{
    public const string Failure = "structural_whitespace";
    public const string Regenerate = "abandoned; regenerate tool-free structured output after whitespace stall";

    public static bool IsRecordedRegeneration(LLMHttpAttempt? attempt) =>
        attempt is { Failure: Failure, StreamFailure: Failure, TerminationStatus: Failure, RetryDecision: Regenerate,
            CompletedAtUtc: not null, ObservedStatus: >= 200 and < 300, Status: null, Body: null, AssembledBody: null,
            ProtocolComplete: not true, UsageKnown: not true };
}
