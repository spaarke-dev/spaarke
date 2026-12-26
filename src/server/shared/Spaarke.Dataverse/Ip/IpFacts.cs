using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029a (DEF-24, #4043; design-4043 §8, §11): the reference facts the IP rule cores read. A core never
/// reads Dataverse or the clock itself; the host loads these facts first (the BFF a one-row snapshot, onboarding's job a batch
/// snapshot) and the core decides over them (contract §2.2). The loaders are the BFF's (design-4043 §12 decision 5).
/// </summary>
/// <remarks>
/// <para><b>Read state.</b> Every numbering fact here is read app-only (the allocator never reads as the caller, so a row the caller
/// cannot see still counts), so a record is either there (<see cref="FactState.Present"/>) or not (<see cref="FactState.Absent"/>).
/// Facts read as the caller (slice 029b onward) carry their own readable/unreadable state in the value (§12 decision 1).</para>
/// <para>ADR-010: static fact kinds; no DI registration.</para>
/// </remarks>
public static class IpFacts
{
    /// <summary>The key of the firm's family numbering setting (the environment variable it is stored in).</summary>
    public const string FamilyNumberingSettingKey = "sprk_IpFamilyNumbering";

    /// <summary>The key of the host's clock reading.</summary>
    public const string ClockKey = "utc-now";

    /// <summary>The firm's family numbering setting: the pattern to number by, or why it is not usable.</summary>
    public static readonly ReferenceFactKind<string, IpNumberingSetting> NumberingSetting =
        new("ip.numbering-setting", StringComparer.Ordinal);

    /// <summary>"Now", supplied by the host (design-4043 §12 decision 3): the cores read no clock.</summary>
    public static readonly ReferenceFactKind<string, IpClock> Clock = new("ip.clock", StringComparer.Ordinal);

    /// <summary>One text column of one record (a client's number, a family's number, an office's code, a filing type's suffix).
    /// Absent when the record does not exist.</summary>
    public static readonly ReferenceFactKind<IpRecordColumn, IpRecordText> RecordText = new("ip.record-text");

    /// <summary>The highest sequence already used in one numbering scope (<see cref="IpSequenceScope"/>).</summary>
    public static readonly ReferenceFactKind<IpSequenceScope, IpSequenceHighest> SequenceHighest = new("ip.sequence-highest");

    /// <summary>
    /// A normalised reference number already held by a row of a table (<see cref="IpHeldNumberKey"/>; the alternate key
    /// <c>sprk_referencenumbernorm</c>). Absent when no row holds it.
    /// </summary>
    public static readonly ReferenceFactKind<IpHeldNumberKey, IpHeldNumber> HeldNumber = new("ip.held-number");
}

/// <summary>The firm's family numbering setting: <see cref="Pattern"/> to number by, or <see cref="Error"/> when it is not usable.</summary>
public sealed record IpNumberingSetting(IpNumberPattern? Pattern, string? Error);

/// <summary>The host's reading of the clock.</summary>
public sealed record IpClock(DateTimeOffset UtcNow);

/// <summary>A record's text column, by table, id and column (table and column compared in lower case).</summary>
public sealed record IpRecordColumn
{
    /// <param name="table">The record's table.</param>
    /// <param name="id">The record's id.</param>
    /// <param name="column">The text column.</param>
    public IpRecordColumn(string table, Guid id, string column)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        Table = table.Trim().ToLowerInvariant();
        Id = id;
        Column = column.Trim().ToLowerInvariant();
    }

    /// <summary>The record's table.</summary>
    public string Table { get; }

    /// <summary>The record's id.</summary>
    public Guid Id { get; }

    /// <summary>The text column.</summary>
    public string Column { get; }
}

/// <summary>A text column's value on a record that exists; <c>null</c> when the column is empty.</summary>
public sealed record IpRecordText(string? Text);

/// <summary>Which rows one numbering sequence counts (<see cref="IpSequenceScope"/>).</summary>
public enum IpSequenceFilter
{
    /// <summary>Every family (a firm-wide family pattern).</summary>
    Firm,

    /// <summary>One client's families (<see cref="IpSequenceScope.ClientId"/>).</summary>
    Client,

    /// <summary>One IP type's families (<see cref="IpSequenceScope.IpType"/>).</summary>
    IpType,

    /// <summary>One family's rights at one office (<see cref="IpSequenceScope.FamilyId"/>, <see cref="IpSequenceScope.OfficeId"/>;
    /// a null office counts the rights with no office).</summary>
    FamilyAndOffice,
}

/// <summary>
/// One numbering sequence: the rows it counts and how a sequence is read out of their numbers. The host reads the numbers of the
/// rows <see cref="Filter"/> selects (those starting with <see cref="LeadingLiteral"/>) and keeps the highest
/// <see cref="IpNumbering.HighestOf"/> finds.
/// </summary>
/// <param name="Table">The numbered table.</param>
/// <param name="Filter">Which rows count.</param>
/// <param name="ClientId">The client, for <see cref="IpSequenceFilter.Client"/>.</param>
/// <param name="IpType">The IP type, for <see cref="IpSequenceFilter.IpType"/>.</param>
/// <param name="FamilyId">The family, for <see cref="IpSequenceFilter.FamilyAndOffice"/>.</param>
/// <param name="OfficeId">The office, for <see cref="IpSequenceFilter.FamilyAndOffice"/> (null: rights with no office).</param>
/// <param name="LeadingLiteral">The text every counted family number starts with (empty: no prefix filter).</param>
/// <param name="MatchPattern">The regular expression whose <c>seq</c> group is a number's sequence.</param>
public sealed record IpSequenceScope(
    string Table,
    IpSequenceFilter Filter,
    Guid? ClientId,
    long? IpType,
    Guid? FamilyId,
    Guid? OfficeId,
    string LeadingLiteral,
    string MatchPattern);

/// <summary>The highest sequence a scope's rows hold; 0 when none.</summary>
public sealed record IpSequenceHighest(long Highest);

/// <summary>A normalised reference number in a table (the table in lower case; the number compared ordinally).</summary>
public sealed record IpHeldNumberKey
{
    /// <param name="table">The numbered table.</param>
    /// <param name="norm">The normalised number (<see cref="IpNumberPattern.Normalize"/>); empty is allowed and held by no row.</param>
    public IpHeldNumberKey(string table, string norm)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(norm);
        Table = table.Trim().ToLowerInvariant();
        Norm = norm;
    }

    /// <summary>The numbered table.</summary>
    public string Table { get; }

    /// <summary>The normalised number.</summary>
    public string Norm { get; }
}

/// <summary>The row that holds a number.</summary>
public sealed record IpHeldNumber(Guid RowId);
