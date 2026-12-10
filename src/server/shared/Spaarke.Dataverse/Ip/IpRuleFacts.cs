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

    /// <summary>A right's procedural parent: its filing type, its office and its filing type's code, keyed by the parent's id.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpParentFacts>> ParentRight = new("ip.parent-right");

    /// <summary>Whether a stage (<c>sprk_ipstage_ref</c>) is a Planned one, keyed by the stage's id.</summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IpStageLifecycle>> Stage = new("ip.stage-lifecycle");

    /// <summary>
    /// The live, non-generic filing types of a generic filing type's IP type, route and filing kind, keyed by the GENERIC filing
    /// type's id (its route and kind are read from it). Unreadable when the list could not be read or a row did not parse.
    /// </summary>
    public static readonly ReferenceFactKind<Guid, IpCallerRead<IReadOnlyList<IpFilingType>>> FilingTypeSiblings = new("ip.filing-type-siblings");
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
}

/// <summary>A stage as the classification rules read it: whether its lifecycle is Planned.</summary>
public sealed record IpStageLifecycle(bool IsPlanned);

/// <summary>
/// A right's procedural parent as the parent rule reads it: the parent's filing type and office, and the parent's filing type's
/// code (<see cref="IpCallerRead{T}.Of"/> <c>null</c> when the parent names no filing type).
/// </summary>
public sealed record IpParentFacts(Guid? FilingTypeId, Guid? OfficeId, IpCallerRead<string> FilingTypeCode);
