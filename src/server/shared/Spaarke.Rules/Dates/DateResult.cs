using System.Text;
using NodaTime;
using NodaTime.Text;

namespace Spaarke.Rules.Dates;

/// <summary>Whether a date computation produced a date.</summary>
public enum DateOutcome
{
    /// <summary>A computed date.</summary>
    Date = 0,

    /// <summary>An anchor fact is missing: no date, and <see cref="DateResult.MissingAttributes"/> names the facts (spec FR-03).</summary>
    CannotEvaluate = 1,
}

/// <summary>
/// One step of a date derivation, for the trace every date carries (spec FR-02, FR-03). Rendered as
/// <c>anchor 2018-09-05</c>, <c>anniversary 8 -> 2026-09-05</c>, <c>endOfMonth -> due 2026-09-30</c> (golden case-027).
/// </summary>
public sealed class DateTraceStep
{
    /// <summary>The anchor operator's name.</summary>
    public const string AnchorOperator = "anchor";

    /// <summary>Creates a trace step.</summary>
    public DateTraceStep(string operatorName, string? argument, string? savedAs, LocalDate? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(operatorName);
        Operator = operatorName;
        Argument = argument;
        SavedAs = savedAs;
        Value = value;
    }

    /// <summary>The operator (<c>anchor</c>, <c>plus</c>, <c>endOfMonth</c> ...).</summary>
    public string Operator { get; }

    /// <summary>The operator's argument as text (a period, a year count, a fact or saved name); null when it takes none.</summary>
    public string? Argument { get; }

    /// <summary>The name the value was saved under; null when not saved.</summary>
    public string? SavedAs { get; }

    /// <summary>The value after the step; null only for an anchor whose facts are missing.</summary>
    public LocalDate? Value { get; }

    /// <summary>
    /// The step as one line of text, culture-independent (dates in ISO <c>uuuu-MM-dd</c>). An anchor reads
    /// <c>anchor [name] date</c> (or <c>anchor facts missing</c>); every other step reads <c>op [argument] -> [name] date</c>.
    /// </summary>
    public string Render()
    {
        var text = new StringBuilder(Operator);
        if (Operator == AnchorOperator)
        {
            AppendWord(text, SavedAs);
            if (Value is { } anchorDate)
            {
                AppendWord(text, LocalDatePattern.Iso.Format(anchorDate));
            }
            else
            {
                AppendWord(text, Argument);
                AppendWord(text, "missing");
            }

            return text.ToString();
        }

        AppendWord(text, Argument);
        text.Append(" ->");
        AppendWord(text, SavedAs);
        AppendWord(text, Value is { } value ? LocalDatePattern.Iso.Format(value) : "missing");
        return text.ToString();
    }

    /// <inheritdoc cref="Render"/>
    public override string ToString() => Render();

    private static void AppendWord(StringBuilder text, string? word)
    {
        if (!string.IsNullOrEmpty(word))
        {
            text.Append(' ').Append(word);
        }
    }
}

/// <summary>
/// The result of a date computation: the <b>computed</b> date, the <b>rolled</b> date with its roll reason, and the step trace
/// (spec FR-02: "every computed date carries both the computed and the rolled date with the roll reason").
/// </summary>
/// <remarks>
/// The roll (forward, none or backward, SV-01) needs calendars and is completed by task 104. Until a roll is applied,
/// <see cref="Rolled"/> and <see cref="RollReason"/> are null and the pair carries the computed date only. A rolled date may be
/// earlier than the computed one (backward roll), so the pair has no ordering invariant.
/// </remarks>
public sealed class DateResult
{
    private DateResult(
        DateOutcome outcome,
        LocalDate? computed,
        LocalDate? windowOpen,
        IReadOnlyList<string> missingAttributes,
        IReadOnlyList<DateTraceStep> trace)
    {
        if (trace.Count == 0)
        {
            throw new ArgumentException("Every date result carries a non-empty trace.", nameof(trace));
        }

        Outcome = outcome;
        Computed = computed;
        WindowOpen = windowOpen;
        MissingAttributes = missingAttributes;
        Trace = trace;
    }

    /// <summary><see cref="DateOutcome.Date"/>, or <see cref="DateOutcome.CannotEvaluate"/> when an anchor fact is missing.</summary>
    public DateOutcome Outcome { get; }

    /// <summary>The computed (unrolled) date; null when the outcome is <see cref="DateOutcome.CannotEvaluate"/>.</summary>
    public LocalDate? Computed { get; }

    /// <summary>The rolled date; null until a roll is applied (task 104).</summary>
    public LocalDate? Rolled => null;

    /// <summary>Why the rolled date differs, or not, from the computed one; null until a roll is applied (task 104).</summary>
    public string? RollReason => null;

    /// <summary>The first day of the window when the computation used <c>window</c>; the computed date is its close.</summary>
    public LocalDate? WindowOpen { get; }

    /// <summary>The missing anchor facts, in the order they were asked for; empty when the outcome is a date.</summary>
    public IReadOnlyList<string> MissingAttributes { get; }

    /// <summary>The derivation, one step per operator applied; never empty.</summary>
    public IReadOnlyList<DateTraceStep> Trace { get; }

    /// <summary>The trace as text lines (<see cref="DateTraceStep.Render"/>).</summary>
    public IReadOnlyList<string> RenderTrace() => Trace.Select(step => step.Render()).ToArray();

    internal static DateResult ForDate(LocalDate computed, LocalDate? windowOpen, IReadOnlyList<DateTraceStep> trace) =>
        new(DateOutcome.Date, computed, windowOpen, [], trace);

    internal static DateResult CannotEvaluate(IReadOnlyList<string> missingAttributes, IReadOnlyList<DateTraceStep> trace) =>
        new(DateOutcome.CannotEvaluate, null, null, missingAttributes, trace);
}
