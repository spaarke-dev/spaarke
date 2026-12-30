using System.Text.Json.Serialization;

namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// What the pipeline knows about one target table (spec FR-11, design §6.6). A descriptor is data: one JSON file under
/// <c>Registry/Descriptors/</c>, in the row shape of the reference packs, read and checked by <see cref="TableDescriptorRegistry"/>.
/// Table names stand only in those files, so a new table is a new file and no change of code.
/// </summary>
/// <remarks>
/// Two facts are held elsewhere and not repeated here: the landing columns, the same on every table
/// (<c>Spaarke.Dataverse.Bulk.LandingColumns</c>; the bulk writer sets them), and which record invariants apply to a table
/// (<c>Spaarke.Dataverse.Invariants.RecordInvariants.Entries</c>).
/// </remarks>
public sealed record TableDescriptor
{
    /// <summary>The table's logical name.</summary>
    public required string Table { get; init; }

    /// <summary>The entity set name of the Web API.</summary>
    public required string EntitySet { get; init; }

    /// <summary>The primary key column.</summary>
    public required string PrimaryKey { get; init; }

    /// <summary>The alternate key over the source system and the source id (FR-13).</summary>
    public required string AlternateKeyName { get; init; }

    /// <summary>The columns a mapping may fill, lookups apart (those are <see cref="ParentLookups"/>). A landing column is never listed.</summary>
    public required IReadOnlyList<string> Columns { get; init; }

    /// <summary>The columns of <see cref="Columns"/> that together are a row's display name.</summary>
    public IReadOnlyList<string> NameColumns { get; init; } = [];

    /// <summary>The lookups a mapping may fill. The load order follows from those that <see cref="ParentLookup.OrdersTheLoad"/> (FR-08).</summary>
    public IReadOnlyList<ParentLookup> ParentLookups { get; init; } = [];

    /// <summary>
    /// The names of record invariants that must be registered for this table; the job does not start when one is not. The list asks for
    /// invariants, it does not select them: every invariant registered for the table runs, named here or not.
    /// </summary>
    public IReadOnlyList<string> Invariants { get; init; } = [];

    /// <summary>
    /// True when the table's rows are the people a person lookup names: <c>user_ref</c> fills a lookup to such a table, and a user's
    /// contact and a contact's source key are read from it.
    /// </summary>
    public bool HoldsPeople { get; init; }

    /// <summary>True when the table has the record-source choice that the writer stamps as migrated (FR-17).</summary>
    public bool HasSourceChoice { get; init; }

    /// <summary>What a trigger policy may test on this table (D-ON-23), or null when it may test nothing.</summary>
    public TriggerPolicyFacts? TriggerPolicy { get; init; }

    /// <summary>Whether a mapping may fill <paramref name="column"/>: a column or a lookup of this descriptor.</summary>
    public bool Holds(string column) =>
        Columns.Contains(column, StringComparer.Ordinal) || ParentLookups.Any(lookup => string.Equals(lookup.Column, column, StringComparison.Ordinal));
}

/// <summary>One lookup of a table: the column, the navigation property that binds it, and the table it points at.</summary>
public sealed record ParentLookup
{
    /// <summary>The lookup column's logical name.</summary>
    public required string Column { get; init; }

    /// <summary>The navigation property a Web API write binds (case-sensitive).</summary>
    public required string NavigationProperty { get; init; }

    /// <summary>The logical name of the table the lookup points at.</summary>
    public required string TargetTable { get; init; }

    /// <summary>The entity set name of the target table.</summary>
    public required string TargetEntitySet { get; init; }

    /// <summary>
    /// True when the target is a reference table: its rows come from the reference packs, never from a load, so it has no descriptor and
    /// is no step of the load order. False: the target has a descriptor of its own.
    /// </summary>
    public bool Reference { get; init; }

    /// <summary>
    /// True when the lookup is filled in a second pass, by an update after the rows of every table are there (FR-08). Set where the
    /// lookup would close a cycle or points at its own table. Never on a lookup to a reference table: its rows are there before a load.
    /// </summary>
    public bool Deferred { get; init; }

    /// <summary>
    /// True when a row loads without this lookup, with a warning, where its parent is missing, is more than one, or is rejected (D-ON-30).
    /// Every other lookup rejects the row. Only on a <see cref="Deferred"/> lookup, never on one that files the row, and never on a table
    /// with record rules: they judge a row before it is known which of its parents are rejected.
    /// </summary>
    public bool Optional { get; init; }

    /// <summary>What follows for a record without this lookup, in words for the person who approves a load. Every
    /// <see cref="Optional"/> lookup has it, and no other.</summary>
    public string? WithoutIt { get; init; }

    /// <summary>Whether the target table loads before this one: the lookup is filled at create, from rows of the same load.</summary>
    [JsonIgnore]
    public bool OrdersTheLoad => !Reference && !Deferred;
}

/// <summary>
/// The trigger-policy facts of one table (owner D-ON-23): the columns a policy may test, by kind, and the defaults of the
/// "initial-import" preset. Every column named here is one the descriptor holds.
/// </summary>
public sealed record TriggerPolicyFacts
{
    /// <summary>The table's status column, or null when a policy may not test the status.</summary>
    public string? StatusColumn { get; init; }

    /// <summary>The columns tested by value: choices and reference lookups.</summary>
    public IReadOnlyList<string> CodeColumns { get; init; } = [];

    /// <summary>The columns tested by date.</summary>
    public IReadOnlyList<string> DateColumns { get; init; } = [];

    /// <summary>The status codes of a record that is still worked on. The preset baselines a code in neither list and stamps nothing on it.</summary>
    public IReadOnlyList<int> ActiveStatusCodes { get; init; } = [];

    /// <summary>The status codes of a record that is no longer in use; the preset stamps it Don't Monitor. Empty on a table without that column.</summary>
    public IReadOnlyList<int> InactiveStatusCodes { get; init; } = [];

    /// <summary>The date column the preset's cutoff applies to, or null when the table has none.</summary>
    public string? RecordDateColumn { get; init; }

    /// <summary>Every column the block gives a kind: the status column, the code columns, the date columns.</summary>
    [JsonIgnore]
    public IEnumerable<string> PolicyColumns => new[] { StatusColumn }.OfType<string>().Concat(CodeColumns).Concat(DateColumns);
}
