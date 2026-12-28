using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029b: the facts the family, identity and classification cores read about OTHER records (a right's
/// filing type, office, parent and stage, and the office's own filing types). Each is read as the caller on the BFF write path,
/// so each value carries its read state (design-4043 §12 decision 1): a record that does not exist is
/// <see cref="FactState.Absent"/> (or <see cref="IpReadState.Missing"/> inside a value), a record the caller cannot read is
/// <see cref="IpReadState.Unreadable"/>, and neither is ever <see cref="FactState.NotLoaded"/>. That keeps today's refusals:
/// missing is the uniform not-found, unreadable is <see cref="IpRefusalCodes.CheckFailed"/> (undecided).
/// </summary>
/// <remarks>
/// <para>Every key is a value the row supplies (a lookup id), so a host with a fixed snapshot can ask for all of them before any
/// core runs (contract §2.2). The parent's filing-type code is part of the parent fact for that reason: its key would otherwise be
/// a value of another fact.</para>
/// <para>The BFF loads them one at a time, in the order the cores ask (<c>IpRuleFactLoaders</c>), so its reads are the ones it
/// made before the move.</para>
/// </remarks>
public static class IpRuleFacts
{
    /// <summary>A filing type (<c>sprk_ipfilingtype_ref</c>) as the classification rules read it, keyed by its id.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpFilingType>> FilingType = new("ip.filing-type");

    /// <summary>A filing type's identity discriminator part (<c>sprk_identitydiscriminator</c>), keyed by the filing type's id.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpRecordText>> FilingTypeDiscriminator = new("ip.filing-type-discriminator");

    /// <summary>An office (<c>sprk_countryregion_ref</c>): its ST.3 code, kind and treaty flags, keyed by its id.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpOffice>> Office = new("ip.office");

    /// <summary>A right's procedural parent: its filing type, its office, its filing type's code and its filing date, keyed by the parent's id.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpParentFacts>> ParentRight = new("ip.parent-right");

    /// <summary>Whether a stage (<c>sprk_ipstage_ref</c>) is a Planned one, keyed by the stage's id.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpStageLifecycle>> Stage = new("ip.stage-lifecycle");

    /// <summary>
    /// The live, non-generic filing types of a generic filing type's IP type, route and filing kind, keyed by the GENERIC filing
    /// type's id (its route and kind are read from it). Unreadable when the list could not be read or a row did not parse.
    /// </summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IReadOnlyList<IpFilingType>>> FilingTypeSiblings = new("ip.filing-type-siblings");

    // ── Task 029c: links and parties ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>A right's IP type, keyed by the right's id (a link's from-right). A host whose batch stages the right answers for it too.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpRightIpType>> RightIpType = new("ip.right-ip-type");

    /// <summary>A link type (<c>sprk_iplinktype_ref</c>): its code and the right IP types it applies to, keyed by its id.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpLinkTypeFacts>> LinkType = new("ip.link-type");

    /// <summary>The type codes of the links a right already has (stored rows), keyed by the right's id.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpLinkCodes>> ExistingLinkTypes = new("ip.existing-link-types");

    /// <summary>
    /// The type codes of the links a host's batch stages for a right (rows not yet written), keyed by the right's id. The host
    /// supplies it (onboarding: the links of the same released batch); the core never reads staged rows itself. Absent = none staged.
    /// </summary>
    public static readonly ReferenceFactKind<Guid, IpLinkCodes> StagedLinkTypes = new("ip.staged-link-types");

    /// <summary>The inventor links (id and order) a right or family already has (stored rows), keyed by the right or family.</summary>
    public static readonly ReferenceFactKind<IpPartyTarget, IpCallerRead<IpInventorOrders>> InventorOrders = new("ip.inventor-orders");

    /// <summary>The inventor links a host's batch stages for a right or family, keyed by the right or family. Absent = none staged.</summary>
    public static readonly ReferenceFactKind<IpPartyTarget, IpInventorOrders> StagedInventorOrders = new("ip.staged-inventor-orders");

    /// <summary>Task 029d: a stage row as the status core reads it (code, IP type, lifecycle, ST.27 state and stage).</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpStageFacts>> StageStatus = new("ip.stage-status");

    /// <summary>Task 029d: a closed-reason row as the status core reads it.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpClosedReasonFacts>> ClosedReason = new("ip.closed-reason");

    /// <summary>
    /// Task 029d (uac-r2 ruling, design-4043 §7 (a)): the import batch's release state, keyed by the batch id of the
    /// <see cref="Invariants.InvariantPrincipal.Migration"/> principal. The import host supplies it; the BFF never loads it.
    /// </summary>
    public static readonly ReferenceFactKind<Guid, IpImportBatchState> ImportBatch = new("ip.import-batch");

    // ── Task 051: trademark classes and design items ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Task 051: the right a class row or design item sits on: its IP type and its office with the office's read state, keyed by the
    /// right's id. The office rides in the right's fact because its key is a value of the right, which a fixed snapshot cannot ask for.
    /// </summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpRightClassFacts>> RightClassContext = new("ip.right-class-context");

    /// <summary>Task 051: the ids of the class rows (design items) already stored on a right, keyed by table and right.</summary>
    public static readonly ReferenceFactKind<IpClassDesignKey, IpCallerRead<IpClassDesignRows>> ClassDesignRows = new("ip.class-design-rows");

    /// <summary>
    /// Task 051: the ids of the class rows (design items) a host's batch stages for a right (rows not yet written), keyed by table and
    /// right. The host supplies it (onboarding: the rows of the same released batch). Absent = none staged.
    /// </summary>
    public static readonly ReferenceFactKind<IpClassDesignKey, IpClassDesignRows> StagedClassDesignRows = new("ip.staged-class-design-rows");

    // ── DEF-40: the base-date rule ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A filing type's creating Action code (<c>sprk_creatingactioncode</c>), keyed by the filing type's id: the code the base-date rule maps
    /// to the base date a right in an active stage needs (<see cref="IpBaseDateMap"/>).
    /// </summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpCreatingActionCode>> FilingTypeCreatingAction = new("ip.filing-type-creating-action");
}

/// <summary>A filing type's creating Action code; <c>null</c> when the filing type was read and has none (a missing value, never the exemption).</summary>
public sealed record IpCreatingActionCode(string? Code);

/// <summary>A right's IP type (<c>sprk_iptype</c>); <c>null</c> when the right was read but has none readable.</summary>
public sealed record IpRightIpType(long? IpType);

/// <summary>A stage row (<c>sprk_ipstage_ref</c>): the part the status core needs.</summary>
public sealed record IpStageFacts(Guid Id, string Code, long IpType, long Lifecycle, long? St27State, long? St27Stage);

/// <summary>A closed-reason row (<c>sprk_ipclosedreason_ref</c>): the part the status core and the Decision question need.</summary>
public sealed record IpClosedReasonFacts(Guid Id, string Code, bool NonRoutine, long? St27State, bool ContinuedInLaterFilings);

/// <summary>An import batch's state: whether it is Released (only a Released batch may land closed rights).</summary>
public sealed record IpImportBatchState(bool Released);

/// <summary>A link type as the link rule reads it: its code and its applicable right IP types (<c>null</c> when not readable).</summary>
public sealed record IpLinkTypeFacts(string? Code, IReadOnlyList<long>? Applicable)
{
    /// <summary>Value equality, the list by its elements (<see cref="IpValueEquality"/>).</summary>
    public bool Equals(IpLinkTypeFacts? other) =>
        other is not null && string.Equals(Code, other.Code, StringComparison.Ordinal) && IpValueEquality.ListEquals(Applicable, other.Applicable);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Code, IpValueEquality.ListHash(Applicable));
}

/// <summary>Link type codes (one entry per link).</summary>
public sealed record IpLinkCodes(IReadOnlyList<string> Codes)
{
    /// <summary>Value equality, the codes by their elements in order (<see cref="IpValueEquality"/>).</summary>
    public bool Equals(IpLinkCodes? other) => other is not null && IpValueEquality.ListEquals(Codes, other.Codes);

    /// <inheritdoc/>
    public override int GetHashCode() => IpValueEquality.ListHash(Codes);
}

/// <summary>The right or family a party row sits on (exactly one is set on a valid row).</summary>
public sealed record IpPartyTarget(Guid? FamilyId, Guid? RightId);

/// <summary>Inventor links, as the order rule reads them.</summary>
public sealed record IpInventorOrders(IReadOnlyList<IpInventorOrder> Links)
{
    /// <summary>Value equality, the links by their elements in order (<see cref="IpValueEquality"/>).</summary>
    public bool Equals(IpInventorOrders? other) => other is not null && IpValueEquality.ListEquals(Links, other.Links);

    /// <inheritdoc/>
    public override int GetHashCode() => IpValueEquality.ListHash(Links);
}

/// <summary>What a read of one record came to (decision 1: the read state travels with the value).</summary>
public enum IpReadState
{
    /// <summary>The record was read and parsed.</summary>
    Read = 0,

    /// <summary>The record does not exist: the uniform not-found.</summary>
    Missing = 1,

    /// <summary>The record exists but could not be read, or is not shaped as a rule needs: the rule fails closed.</summary>
    Unreadable = 2,
}

/// <summary>A record read as the caller, with its <see cref="IpReadState"/>; <see cref="Value"/> is set only when it was read.</summary>
public sealed record IpCallerRead<T>(IpReadState State, T? Value)
    where T : class
{
    /// <summary>The record does not exist.</summary>
    public static IpCallerRead<T> Missing { get; } = new(IpReadState.Missing, null);

    /// <summary>The record could not be read.</summary>
    public static IpCallerRead<T> Unreadable { get; } = new(IpReadState.Unreadable, null);

    /// <summary>The record, read.</summary>
    public static IpCallerRead<T> Of(T? value) => new(IpReadState.Read, value);

    /// <summary>Value equality: a list value (<c>IpCallerRead&lt;IReadOnlyList&lt;…&gt;&gt;</c>) by its elements (<see cref="IpValueEquality"/>).</summary>
    public bool Equals(IpCallerRead<T>? other) =>
        other is not null && State == other.State && IpValueEquality.ValueEquals(Value, other.Value);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(State, IpValueEquality.ValueHash(Value));
}

/// <summary>A stage as the classification rules read it: whether its lifecycle is Planned.</summary>
public sealed record IpStageLifecycle(bool IsPlanned);

/// <summary>
/// A right's procedural parent as the parent rule reads it: the parent's filing type and office, and the parent's filing type's
/// code (<see cref="IpCallerRead{T}.Of"/> <c>null</c> when the parent names no filing type).
/// </summary>
/// <param name="FilingDate">The parent's filing date, for the filing date of a right that takes it from its parent (<see cref="IpInternationalFilingDate"/>).
/// <c>null</c>: a loader that does not read it, which that rule takes as not read, never as "no date".</param>
public sealed record IpParentFacts(
    Guid? FilingTypeId, Guid? OfficeId, IpCallerRead<string> FilingTypeCode, IpCallerRead<IpRecordedDate>? FilingDate = null);

/// <summary>A date column that was read; <c>null</c> when it is empty.</summary>
public sealed record IpRecordedDate(DateOnly? Date);
