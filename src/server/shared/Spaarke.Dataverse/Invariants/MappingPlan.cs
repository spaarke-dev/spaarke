using System.Collections.Frozen;
using System.Collections.Immutable;
using Spaarke.Dataverse.FieldMapping;

namespace Spaarke.Dataverse.Invariants;

/// <summary>What a load knows of the field-mapping rules between two tables (<see cref="MappingPlan"/>).</summary>
public enum MappingPlanState
{
    /// <summary>It could not be told: the profile, its rules or a table's column metadata could not be read. The default.</summary>
    Undetermined,

    /// <summary>No active profile maps from the source table to the target table. This is an answer.</summary>
    NoProfile,

    /// <summary>More than one active profile maps from the source table to the target table, so which rules apply is not told.</summary>
    SeveralProfiles,

    /// <summary>One active profile, with its rules and both tables' columns.</summary>
    Found,
}

/// <summary>
/// The active field-mapping rules from one source table to one target table, with what is needed to apply them (contract row 3,
/// invariant I-3; spaarke-data-onboarding-r1 task 015 slice 4d-4). The value of the <see cref="Fact"/> an onboarding load asks for.
/// </summary>
/// <remarks>
/// <para><b>What a loader must prove.</b></para>
/// <list type="number">
/// <item>Every key gets an entry. A read that failed is <see cref="Undetermined"/>, never <see cref="NoProfile"/>; so is one without any
/// record type, without the target table's, or without any rule of the profile, active or not.</item>
/// <item>Every active profile of the pair was read: none is <see cref="NoProfile"/>, two or more is <see cref="SeveralProfiles"/>.</item>
/// <item>Every active rule of the profile was read.</item>
/// <item><c>sourceColumns</c> and <c>targetColumns</c> are the WHOLE metadata of the two tables, by logical name: a column missing
/// from it is taken as one the table does not have. With no active rule nothing reads them, and they may be empty. A flag the metadata
/// did not state is null, never false, and so is every other part.
/// What has to be stated: of each source column a rule reads, whether it is field-secured; of each target column a rule fills, its type,
/// whether a create may set it for a new row and whether an update may for a stored one, and by its type the smallest and the largest
/// value of a number, the tables of a lookup (never an empty list) and the options of a choice. A target that would be filled but for a
/// part that is not stated leaves the row undecided. The one part that may be missing is <see cref="ColumnMetadata.MaxLength"/>:
/// Dataverse itself refuses a text that is too long.</item>
/// <item>Rules may be given in any order. They apply by execution order, and two rules with the same one apply by rule id, which
/// <see cref="Found"/> sees to; of two rules onto one column, the later one is what is filled.</item>
/// <item>For a key that names a record type, <c>sourceTable</c> is the table <see cref="RegardingRecordUrlCheck.RecordTypeTable"/>
/// gives for it.</item>
/// <item><c>conferringColumns</c> is the target's list from Spaarke's own answer: the union of its canonical and its bound registry of
/// access-conferring columns. An empty list is an answer. A list that was not received, or that does not name the table, is null,
/// which leaves an Update undecided.</item>
/// </list>
/// <para><b>Value equality</b>, rule by rule in the order they apply and column by column, so two reads that return the same rules in
/// another order are equal and fill the same. The rules are copied into their normal form.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="FieldMappingProfileEntity"/>, which holds no metadata and
/// cannot say "could not be read". Extension: it is the profile reader's own model. Cost of doing nothing: a load could not tell a
/// failed read from a table that maps nothing.</para>
/// </remarks>
public sealed class MappingPlan : IEquatable<MappingPlan>
{
    private static readonly FrozenDictionary<string, ColumnMetadata> NoColumns = FrozenDictionary<string, ColumnMetadata>.Empty;

    private MappingPlan(
        MappingPlanState state,
        string? sourceTable = null,
        IEnumerable<FieldMappingRuleEntity>? rules = null,
        IReadOnlyDictionary<string, ColumnMetadata>? sourceColumns = null,
        IReadOnlyDictionary<string, ColumnMetadata>? targetColumns = null,
        IEnumerable<string>? conferringColumns = null,
        Guid? profileId = null)
    {
        State = state;
        ProfileId = profileId;
        SourceTable = sourceTable?.Trim().ToLowerInvariant();
        Rules = rules is null
            ? []
            : [.. rules.Where(r => r.IsActive).Select(MappingColumnRules.NormalizedRule).OrderBy(r => r.ExecutionOrder).ThenBy(r => r.Id)];
        SourceColumns = sourceColumns?.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase) ?? NoColumns;
        TargetColumns = targetColumns?.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase) ?? NoColumns;
        ConferringColumns = conferringColumns?.Select(c => c.Trim()).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The fact, by target table and source (<see cref="MappingPlanKey"/>).</summary>
    public static readonly ReferenceFactKind<MappingPlanKey, MappingPlan> Fact =
        new("MappingPlan", EqualityComparer<MappingPlanKey>.Default);

    /// <summary>It could not be told.</summary>
    public static MappingPlan Undetermined { get; } = new(MappingPlanState.Undetermined);

    /// <summary>No active profile maps between the two tables.</summary>
    public static MappingPlan NoProfile { get; } = new(MappingPlanState.NoProfile);

    /// <summary>More than one active profile maps between the two tables.</summary>
    public static MappingPlan SeveralProfiles { get; } = new(MappingPlanState.SeveralProfiles);

    /// <summary>The one active profile's rules. An inactive rule is not kept.</summary>
    /// <param name="sourceTable">The table the rules read.</param>
    /// <param name="rules">The profile's active rules, in any order.</param>
    /// <param name="sourceColumns">The source table's whole column metadata.</param>
    /// <param name="targetColumns">The target table's whole column metadata.</param>
    /// <param name="conferringColumns">The target's access-conferring columns; null when they are not known.</param>
    /// <param name="profileId">The profile the rules are of (<see cref="ProfileId"/>).</param>
    public static MappingPlan Found(
        string sourceTable,
        IEnumerable<FieldMappingRuleEntity> rules,
        IReadOnlyDictionary<string, ColumnMetadata> sourceColumns,
        IReadOnlyDictionary<string, ColumnMetadata> targetColumns,
        IEnumerable<string>? conferringColumns,
        Guid? profileId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTable);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(sourceColumns);
        ArgumentNullException.ThrowIfNull(targetColumns);
        return new MappingPlan(MappingPlanState.Found, sourceTable, rules, sourceColumns, targetColumns, conferringColumns, profileId);
    }

    /// <summary>Undetermined, no profile, several, or found.</summary>
    public MappingPlanState State { get; }

    /// <summary>The active profile, for a report and for the hash of the rules; null when the plan is not found, or its reader did not say.
    /// It decides nothing.</summary>
    public Guid? ProfileId { get; }

    /// <summary>The table the rules read, lower case; null unless the plan is found.</summary>
    public string? SourceTable { get; }

    /// <summary>The active rules, in normal form and in the order they apply: by execution order, then by rule id.</summary>
    public ImmutableArray<FieldMappingRuleEntity> Rules { get; }

    /// <summary>The source table's columns.</summary>
    public IReadOnlyDictionary<string, ColumnMetadata> SourceColumns { get; }

    /// <summary>The target table's columns.</summary>
    public IReadOnlyDictionary<string, ColumnMetadata> TargetColumns { get; }

    /// <summary>The target's access-conferring columns. Null is "not known", which is not the same as empty.</summary>
    public IReadOnlySet<string>? ConferringColumns { get; }

    /// <inheritdoc />
    public bool Equals(MappingPlan? other) =>
        other is not null
        && State == other.State
        && SourceTable == other.SourceTable
        && ProfileId == other.ProfileId
        && Rules.Select(RuleValues).SequenceEqual(other.Rules.Select(RuleValues))
        && SameColumns(SourceColumns, other.SourceColumns)
        && SameColumns(TargetColumns, other.TargetColumns)
        && (ConferringColumns is null) == (other.ConferringColumns is null)
        && (ConferringColumns is null || ConferringColumns.SetEquals(other.ConferringColumns!));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as MappingPlan);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(State, SourceTable, Rules.Length, SourceColumns.Count, TargetColumns.Count, ConferringColumns?.Count);

    /// <summary>The state and the number of rules.</summary>
    public override string ToString() => State == MappingPlanState.Found ? $"{State} ({Rules.Length} rules)" : State.ToString();

    /// <summary>Everything a rule says, so two rules are the same when they would do the same.</summary>
    private static (Guid, string?, Guid, (string?, int, string?, int), (int, int, bool, string?, string?), (bool, int, bool, int)) RuleValues(
        FieldMappingRuleEntity rule) =>
        (rule.Id, rule.Name, rule.ProfileId,
            (rule.SourceField, rule.SourceFieldType, rule.TargetField, rule.TargetFieldType),
            (rule.MappingType, rule.CompatibilityMode, rule.IsRequired, rule.DefaultValue, rule.Expression),
            (rule.IsCascadingSource, rule.ExecutionOrder, rule.IsActive, rule.SyncMode));

    private static bool SameColumns(
        IReadOnlyDictionary<string, ColumnMetadata> left, IReadOnlyDictionary<string, ColumnMetadata> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var other) && SameColumn(pair.Value, other));

    /// <summary>The record's own equality, with its two lists compared by value.</summary>
    private static bool SameColumn(ColumnMetadata left, ColumnMetadata right) =>
        left with { Targets = null, OptionValues = null } == right with { Targets = null, OptionValues = null }
        && SameList(left.Targets, right.Targets)
        && SameList(left.OptionValues, right.OptionValues);

    private static bool SameList<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) =>
        left is null ? right is null : right is not null && left.SequenceEqual(right);
}

/// <summary>
/// Which rules a <see cref="MappingPlan"/> is asked for: a target table, and the source by its table or, for a regarding pair, by its
/// record type. Facts are asked before any derivation, and a pair gives a record type, not a table, so the loader resolves the type.
/// </summary>
public readonly record struct MappingPlanKey
{
    private MappingPlanKey(string targetTable, string? sourceTable, Guid? recordTypeId)
    {
        TargetTable = targetTable;
        SourceTable = sourceTable;
        RecordTypeId = recordTypeId;
    }

    /// <summary>The table whose rows are filled, lower case.</summary>
    public string TargetTable { get; }

    /// <summary>The source's table, lower case; null when the key names a record type.</summary>
    public string? SourceTable { get; }

    /// <summary>The <c>sprk_recordtype_ref</c> row that names the source's table; null when the key names the table.</summary>
    public Guid? RecordTypeId { get; }

    /// <summary>The rules from <paramref name="sourceTable"/> to <paramref name="targetTable"/>.</summary>
    public static MappingPlanKey OfTable(string targetTable, string sourceTable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetTable);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTable);
        return new MappingPlanKey(targetTable.Trim().ToLowerInvariant(), sourceTable.Trim().ToLowerInvariant(), null);
    }

    /// <summary>The rules to <paramref name="targetTable"/> from the table <paramref name="recordTypeId"/> names.</summary>
    public static MappingPlanKey OfRecordType(string targetTable, Guid recordTypeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetTable);
        return new MappingPlanKey(targetTable.Trim().ToLowerInvariant(), null, recordTypeId);
    }
}
