using System.Collections;

namespace Sprk.Onboarding.Job.Stages.Validate.Dedupe;

/// <summary>What ties a row to a record that exists.</summary>
public enum RecordTie
{
    /// <summary>The record holds the row's source key, and this batch wrote it: the row updates it.</summary>
    SourceKey,

    /// <summary>The record holds the row's source key, and another load wrote it: the writer refuses the row.</summary>
    AnotherBatch,

    /// <summary>The record has the row's dedupe key, and the rule says skip.</summary>
    Skip,

    /// <summary>The record has the row's dedupe key, and the rule says update.</summary>
    Update,
}

/// <summary>A record that exists, as it was read. Only the search by a dedupe key reads whether it is inactive.</summary>
internal readonly record struct ExistingRecord(Guid Id, string RowVersion, RecordTie Tie, string? Rule, bool IsInactive = false)
{
    /// <summary>Whether only a dedupe key ties the row to the record.</summary>
    public bool IsByKey => Tie is RecordTie.Skip or RecordTie.Update;
}

/// <summary>The row that stands for a dropped one.</summary>
/// <param name="Row">The number of the row that stands for it, itself not dropped.</param>
/// <param name="SourceId">That row's source id.</param>
/// <param name="Dropped">The dropped row's source id.</param>
/// <param name="Rule">The rule that dropped it.</param>
/// <param name="Record">The record with the dropped row's source id, or null when there is none.</param>
/// <param name="DiffersIn">The columns of <see cref="DedupeDecisions.AccessColumns"/> in which the two rows differ.</param>
internal sealed record Survivor(int Row, string SourceId, string Dropped, string Rule, ExistingRecord? Record, IReadOnlyList<string> DiffersIn);

/// <summary>Why a person has to judge a row.</summary>
/// <param name="Code">The reason code.</param>
/// <param name="Rule">The rule that found it, or null when it was the source id.</param>
/// <param name="Record">The one record with the row's dedupe key, when the reason is about it.</param>
internal readonly record struct Refusal(string Code, string? Rule, ExistingRecord? Record = null);

/// <summary>
/// What the dedupe rules and the source keys decide about the rows of one map run, by the row numbers of <see cref="KeyIndex"/>. A row that
/// stands in no member is a new record.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="RowDecision"/>. Extension: it is one line of the finished
/// list, which a later rejection changes. Cost of doing nothing: the parents, the check and the decision lists each decide who survives.</remarks>
internal sealed class DedupeResult(int rows)
{
    /// <summary>The rows whose values are not written: dropped or skipped.</summary>
    public BitArray Gone { get; } = new(rows);

    /// <summary>The dropped rows.</summary>
    public Dictionary<int, Survivor> Survivors { get; } = [];

    /// <summary>The rows with a record; no dropped row is among them.</summary>
    public Dictionary<int, ExistingRecord> Records { get; } = [];

    /// <summary>The row to which only a dedupe key ties the record.</summary>
    public Dictionary<Guid, int> RowsByKey { get; } = [];

    /// <summary>The rows that a person has to judge.</summary>
    public Dictionary<int, Refusal> Refused { get; } = [];

    /// <summary>The columns of dedupe rules that cannot be compared: the rules with them were not applied.</summary>
    public List<(string Table, string Rule, string Column)> Unsupported { get; } = [];

    /// <summary>The row that is loaded in the place of <paramref name="row"/>: itself unless it was dropped.</summary>
    public int StandingFor(int row) => Survivors.TryGetValue(row, out var survivor) ? survivor.Row : row;
}
