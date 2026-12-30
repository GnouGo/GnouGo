namespace GnOuGo.AI.Core;

/// <summary>Lexical state for decoded structured content across native deltas.</summary>
internal sealed class StructuralWhitespaceMonitor
{
    internal const int Limit = 4096;
    private const int IndentationAllowance = 64;
    private const int ExcessLimit = 8192;
    private bool _quoted;
    private bool _escaped;
    private int _run;
    private int _excess;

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
                // Separators can break every run while the model spends nearly all
                // its output on padding. Allow indentation at each gap and credit
                // real output (including every character of a string) against it.
                if (_run > IndentationAllowance && ++_excess == ExcessLimit)
                    throw new StructuredOutputStalledException(accumulated: true);
                continue;
            }
            else if (character == '"') _quoted = true;
            _run = 0;
            if (_excess > 0) _excess--;
        }
    }
}

public sealed class StructuredOutputStalledException : Exception
{
    public StructuredOutputStalledException() : this(false) { }
    internal StructuredOutputStalledException(bool accumulated) : base(accumulated
        ? "Structured generation stopped after repeated excessive JSON padding outside strings."
        : "Structured generation stopped after 4096 consecutive JSON whitespace characters outside a string.")
        => Accumulated = accumulated;

    internal bool Accumulated { get; }
    public const string Failure = "structural_whitespace";
    public const string Regenerate = "abandoned; regenerate tool-free structured output after whitespace stall";

    public static bool IsRecordedRegeneration(LLMHttpAttempt? attempt) =>
        attempt is { Failure: Failure, StreamFailure: Failure, TerminationStatus: Failure, RetryDecision: Regenerate,
            CompletedAtUtc: not null, ObservedStatus: >= 200 and < 300, Status: null, Body: null, AssembledBody: null,
            ProtocolComplete: not true, UsageKnown: not true };
}
