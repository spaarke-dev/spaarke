using Spaarke.Dataverse.FieldMapping;

namespace Spaarke.Dataverse.Invariants;

/// <summary>What the field mapping of one row came to (<see cref="FilingParentFill"/>).</summary>
public enum FilingParentFillState
{
    /// <summary>It could not be told: the row is refused. The default.</summary>
    Undecided,

    /// <summary>The row gets nothing from a parent, and <see cref="FilingParentFill.Reason"/> says why. The row is accepted.</summary>
    Nothing,

    /// <summary>The rules were applied: <see cref="FilingParentFill.Targets"/> says what became of each column.</summary>
    Applied,

    /// <summary>The parent is Secure while the owner answer says the row is not: the row is refused.</summary>
    SourceSecure,

    /// <summary>The regarding pair names a kind of record nothing is filed under: the row is refused.</summary>
    NotAFilingSource,
}

/// <summary>
/// What a loaded row gets from its filing parent by the field-mapping rules (contract row 3, invariant I-3;
/// spaarke-data-onboarding-r1 task 015 slice 4d-4), column by column. A report of a load, and the check of a finished batch, read it
/// from <see cref="FieldMappingFromFilingParentDerivation.PlanFor"/>.
/// </summary>
/// <remarks>It holds values in <see cref="Fill"/> only. <see cref="Reason"/>, <see cref="Explanation"/>, <see cref="Targets"/> and
/// <see cref="SecuredCopies"/> name columns, rules and codes, never a value. Nothing here is logged.</remarks>
/// <param name="State">What it came to.</param>
/// <param name="Reason">Why nothing was applied, a <see cref="LoadedMappingReason"/> or <see cref="FieldMappingReason"/>; null when the
/// rules were applied.</param>
/// <param name="Column">The column at fault, for a refusal.</param>
/// <param name="Explanation">Why the row is refused, in words; null when it is not.</param>
/// <param name="Source">The record the values come from, once it is known.</param>
/// <param name="Fill">The values to fill, each in the type its column takes.</param>
/// <param name="Targets">Each rule target's outcome, in ordinal order; empty when the rules were not reached.</param>
/// <param name="SecuredCopies">The columns of <paramref name="Fill"/> copied from a field-secured column of the source, by rule, source
/// column and target column.</param>
public sealed record FilingParentFill(
    FilingParentFillState State,
    string? Reason,
    string? Column,
    string? Explanation,
    MappingSourceRecord? Source,
    IReadOnlyDictionary<string, object> Fill,
    IReadOnlyList<MappedTargetOutcome> Targets,
    IReadOnlyList<SecuredSourceCopy> SecuredCopies)
{
    private static readonly IReadOnlyDictionary<string, object> NoValues = new Dictionary<string, object>();

    /// <summary>What the engine warned about the rules, as rule and code; empty when the rules were not applied. A rule whose target a load
    /// never fills is not in it: its outcome in <see cref="Targets"/> says why.</summary>
    public IReadOnlyList<MappingRuleWarning> RuleWarnings { get; init; } = [];

    /// <summary>For a row refused because a rule writes a choice or a linked record as text and its label or name was not there: that column
    /// of the source. Null otherwise.</summary>
    public string? SourceColumnWithoutText { get; init; }

    /// <summary>A refusal: undecided, a Secure source, or a pair that names no filing parent.</summary>
    internal static FilingParentFill Refused(
        FilingParentFillState state, string? column, string explanation, MappingSourceRecord? source = null) =>
        new(state, null, column, explanation, source, NoValues, [], []);

    /// <summary>A definite nothing.</summary>
    internal static FilingParentFill Nothing(
        string reason, MappingSourceRecord? source = null, IReadOnlyList<MappedTargetOutcome>? targets = null) =>
        new(FilingParentFillState.Nothing, reason, null, null, source, NoValues, targets ?? [], []);

    /// <summary>The state, the reason and the number of values. It holds no value and no id.</summary>
    public override string ToString() => $"{State} {Reason} ({Fill.Count} filled)";
}

/// <summary>
/// Why a load's field mapping left something out, beside the shared codes of <see cref="FieldMappingReason"/>: of a whole row, or of one
/// column. None refuses the row.
/// </summary>
/// <remarks><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="FieldMappingReason"/>, whose codes are published by
/// Repair's report. Extension: these answers exist on the load only. Cost of doing nothing: a report could not say why a rule filled
/// nothing.</remarks>
public static class LoadedMappingReason
{
    /// <summary>The row is filed under nothing.</summary>
    public const string NoParent = "loaded_mapping.no_parent";

    /// <summary>The row names more than one record, or a pair that names none, so no one record is its source.</summary>
    public const string SourceUnclear = "loaded_mapping.source_unclear";

    /// <summary>The regarding pair names a party of the row's table (a contact, an organization, an account), which files nothing, so a load
    /// maps nothing from it.</summary>
    public const string PairNamesAParty = "loaded_mapping.pair_names_a_party";

    /// <summary>No active profile maps from the source's table, or it has no active rule.</summary>
    public const string NoRules = "loaded_mapping.no_rules";

    /// <summary>The source supplies the column, by a value or by its declaration (<see cref="InvariantRow.SuppliedColumns"/>).</summary>
    public const string SuppliedBySource = "loaded_mapping.supplied_by_source";

    /// <summary>Another writer supplies the column (<see cref="RecordColumnSupply"/>).</summary>
    public const string SuppliedElsewhere = "loaded_mapping.supplied_elsewhere";

    /// <summary>The stored value was not read, so whether the column is empty is not known.</summary>
    public const string StoredValueNotRead = "loaded_mapping.stored_value_not_read";

    /// <summary>The column gives access on some table, and a load fills it on a new row only.</summary>
    public const string AssignedOnUpdate = "loaded_mapping.assigned_on_update";

    /// <summary>The load itself sets the column.</summary>
    public const string LandingColumn = "loaded_mapping.landing_column";

    /// <summary>Only Spaarke sets the column.</summary>
    public const string SetBySpaarke = "loaded_mapping.set_by_spaarke";

    /// <summary>The column decides what the row is filed under, or whether it may be.</summary>
    public const string DecidesFiling = "loaded_mapping.decides_filing";

    /// <summary>The value would mark an ordinary document as an email.</summary>
    public const string EmailMark = "loaded_mapping.email_mark";

    /// <summary>A rule onto the column reads an access-model column of the source (<see cref="AccessModelSourceColumns"/>), which is never
    /// copied, and nothing else gave the column a value.</summary>
    public const string ReadsAccessModelColumn = "loaded_mapping.reads_access_model_column";
}
