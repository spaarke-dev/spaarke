using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>What is decided about one mapped row that is not simply loaded as it stands.</summary>
public enum RowAction
{
    /// <summary>The row is not loaded: a check refused it.</summary>
    Reject = 1,

    /// <summary>The row is not loaded: another row of the batch stands for it.</summary>
    Drop = 2,

    /// <summary>The row is not loaded: its record exists.</summary>
    Skip = 3,

    /// <summary>The row is loaded into a record that exists.</summary>
    Match = 4,

    /// <summary>One column of the row, a parent key, names another row.</summary>
    Repoint = 5,

    /// <summary>The row is loaded without one column, an optional lookup. A record that exists keeps what it has there.</summary>
    Without = 6,
}

/// <summary>
/// One decision about one mapped row. A row has one of <see cref="RowAction.Reject"/>, <see cref="RowAction.Drop"/> and
/// <see cref="RowAction.Skip"/> alone, or at most one <see cref="RowAction.Match"/> with at most one <see cref="RowAction.Repoint"/> or
/// <see cref="RowAction.Without"/> per column. Anything else contradicts itself and is refused.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="RowFinding"/>. Extension: it holds words for people and
/// several may name one row. Cost of doing nothing: the load cannot tell which rows were approved.</remarks>
public readonly record struct RowDecision
{
    private RowDecision(StagedRowPosition position, RowAction action) => (Position, Action) = (position, action);

    /// <summary>The row.</summary>
    public StagedRowPosition Position { get; }

    public RowAction Action { get; }

    /// <summary>The record that exists, with <see cref="RowAction.Skip"/> and <see cref="RowAction.Match"/>.</summary>
    public Guid? RecordId { get; private init; }

    /// <summary>That record's row version as it was read.</summary>
    public string? RowVersion { get; private init; }

    /// <summary>What ties the row to the record, with <see cref="RowAction.Match"/>: never <see cref="RecordTie.Skip"/>.</summary>
    public RecordTie? Tie { get; private init; }

    /// <summary>The dedupe rule that found the record, with <see cref="RecordTie.Update"/>.</summary>
    public string? Rule { get; private init; }

    /// <summary>The column that is changed or left out, with <see cref="RowAction.Repoint"/> and <see cref="RowAction.Without"/>.</summary>
    public string? Column { get; private init; }

    /// <summary>The parent key the row holds in <see cref="Column"/>.</summary>
    public string? From { get; private init; }

    /// <summary>The parent key that takes its place.</summary>
    public string? To { get; private init; }

    /// <summary>The parent's column that holds <see cref="To"/>, or null when it is the one by which the mapping names the parent.</summary>
    public string? By { get; private init; }

    public static RowDecision Reject(StagedRowPosition position) => Checked(new(position, RowAction.Reject));

    public static RowDecision Drop(StagedRowPosition position) => Checked(new(position, RowAction.Drop));

    public static RowDecision Skip(StagedRowPosition position, Guid recordId, string rowVersion) =>
        Checked(new(position, RowAction.Skip) { RecordId = recordId, RowVersion = rowVersion });

    public static RowDecision Match(StagedRowPosition position, Guid recordId, string rowVersion, RecordTie tie, string? rule = null) =>
        Checked(new(position, RowAction.Match) { RecordId = recordId, RowVersion = rowVersion, Tie = tie, Rule = rule });

    public static RowDecision Repoint(StagedRowPosition position, string column, string from, string to, string? by = null) =>
        Checked(new(position, RowAction.Repoint) { Column = column, From = from, To = to, By = by });

    public static RowDecision Without(StagedRowPosition position, string column, string from) =>
        Checked(new(position, RowAction.Without) { Column = column, From = from });

    /// <summary>The order of a list: the position, then the action by name, then the column.</summary>
    internal static int Compare(RowDecision left, RowDecision right) =>
        ComparePositions(left.Position, right.Position) is var position and not 0 ? position
        : string.CompareOrdinal(NameOf(left.Action), NameOf(right.Action)) is var action and not 0 ? action
        : string.CompareOrdinal(left.Column, right.Column);

    internal static int ComparePositions(StagedRowPosition left, StagedRowPosition right) =>
        left.Part != right.Part ? left.Part.CompareTo(right.Part) : left.RowNumber.CompareTo(right.RowNumber);

    /// <summary>Whether this decision may stand directly after <paramref name="previous"/> in a list.</summary>
    internal bool MayFollow(RowDecision previous) =>
        Compare(previous, this) < 0
        && (previous.Position != Position || (Action is RowAction.Repoint or RowAction.Without
            && previous.Action is RowAction.Match or RowAction.Repoint or RowAction.Without));

    /// <summary>The decision as a staged row.</summary>
    internal IReadOnlyDictionary<string, object?> ToRow()
    {
        var row = new Dictionary<string, object?>(7, StringComparer.Ordinal)
        {
            ["part"] = (long)Position.Part,
            ["row"] = Position.RowNumber,
            ["action"] = NameOf(Action),
        };
        if (RecordId is { } record)
        {
            row["recordId"] = record.ToString("D");
            row["rowVersion"] = RowVersion;
        }

        if (Tie is { } tie)
        {
            row["kind"] = NameOf(tie);
        }

        if (Rule is not null)
        {
            row["rule"] = Rule;
        }

        if (Column is not null)
        {
            row["column"] = Column;
            row["from"] = From;
        }

        if (To is not null)
        {
            row["to"] = To;
        }

        if (By is not null)
        {
            row["by"] = By;
        }

        return row;
    }

    /// <summary>The decision a staged row holds.</summary>
    /// <exception cref="StageRefusedException">It holds none.</exception>
    internal static RowDecision FromRow(IReadOnlyDictionary<string, object?> row)
    {
        if (row.GetValueOrDefault("part") is not (long and >= 0 and <= int.MaxValue and var part) || row.GetValueOrDefault("row") is not long number)
        {
            throw Invalid();
        }

        var action = Enum.GetValues<RowAction>().SingleOrDefault(action => NameOf(action) == row.GetValueOrDefault("action") as string);
        return Checked(new RowDecision(new StagedRowPosition((int)part, number), action)
        {
            RecordId = Guid.TryParseExact(row.GetValueOrDefault("recordId") as string, "D", out var record) ? record : null,
            RowVersion = row.GetValueOrDefault("rowVersion") as string,
            Tie = row.GetValueOrDefault("kind") is { } kind ? TieOf(kind) : null,
            Rule = row.GetValueOrDefault("rule") as string,
            Column = row.GetValueOrDefault("column") as string,
            From = row.GetValueOrDefault("from") as string,
            To = row.GetValueOrDefault("to") as string,
            By = row.GetValueOrDefault("by") as string,
        });
    }

    internal static StageRefusedException Invalid() => new(StageCodes.DecisionsInvalid);

    private static RowDecision Checked(RowDecision decision)
    {
        var namesRecord = decision is { RecordId: { } record, RowVersion.Length: > 0 } && record != Guid.Empty;
        var namesNoRecord = decision is { RecordId: null, RowVersion: null };
        var namesColumn = decision is { Column.Length: > 0, From.Length: > 0 } && decision.Column[0] != '$';
        var namesNoColumn = decision is { Column: null, From: null, To: null, By: null };
        var namesNoTie = decision is { Tie: null, Rule: null };
        var namesTie = decision is { Tie: RecordTie.Update, Rule.Length: > 0 } or { Tie: RecordTie.SourceKey or RecordTie.AnotherBatch, Rule: null };
        var isWhole = decision.Action switch
        {
            RowAction.Reject or RowAction.Drop => namesNoRecord && namesNoTie && namesNoColumn,
            RowAction.Skip => namesRecord && namesNoTie && namesNoColumn,
            RowAction.Match => namesRecord && namesTie && namesNoColumn,
            RowAction.Repoint => namesNoRecord && namesNoTie && namesColumn && decision is { To.Length: > 0, By: null or { Length: > 0 } },
            RowAction.Without => namesNoRecord && namesNoTie && namesColumn && decision is { To: null, By: null },
            _ => false,
        };
        return isWhole && decision.Position is { Part: >= 0, RowNumber: >= 1 } ? decision : throw Invalid();
    }

    private static RecordTie TieOf(object name)
    {
        foreach (var tie in Enum.GetValues<RecordTie>())
        {
            if (NameOf(tie) is { } known && known.Equals(name))
            {
                return tie;
            }
        }

        throw Invalid();
    }

    /// <summary>The name of a tie of a <see cref="RowAction.Match"/>, or null for another.</summary>
    internal static string? NameOf(RecordTie? tie) => tie switch
    {
        RecordTie.SourceKey => "sourceKey",
        RecordTie.AnotherBatch => "anotherBatch",
        RecordTie.Update => "key",
        _ => null,
    };

    private static string? NameOf(RowAction action) => action switch
    {
        RowAction.Reject => "reject",
        RowAction.Drop => "drop",
        RowAction.Skip => "skip",
        RowAction.Match => "match",
        RowAction.Repoint => "repoint",
        RowAction.Without => "without",
        _ => null,
    };
}
