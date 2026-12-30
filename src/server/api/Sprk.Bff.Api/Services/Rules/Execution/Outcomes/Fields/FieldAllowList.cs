using Spaarke.Rules.Model;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

/// <summary>Who wrote a field's value, ranked by the trust order (U-05 / D-DK-12, owner 2026-12-10): the higher number wins.</summary>
internal enum FieldValueSource
{
    /// <summary>A system default.</summary>
    Default = 0,

    /// <summary>The rule engine.</summary>
    Engine = 1,

    /// <summary>An authoritative office feed (USPTO ODP/TSDR with one-click review; tasks 704 and 706).</summary>
    Feed = 2,

    /// <summary>A person: a form, the SPA, a Do-lane action, a confirmed proposal, or an accepted held change.</summary>
    Human = 3,
}

/// <summary>Where an allow-listed field lives, which decides whether the engine can write it yet.</summary>
internal enum FieldTarget
{
    /// <summary>A column of an engine-created <c>sprk_event</c>, written through <see cref="EngineEventWriter"/>.</summary>
    EngineEvent,

    /// <summary>
    /// A field of the IP right (the IP module's table). The engine has no write path to it yet (task 405, IP OQ-3 names the writer), so every
    /// write to it is refused, fail closed.
    /// </summary>
    IpRight,
}

/// <summary>One field the <c>UpdateField</c> outcome may write.</summary>
/// <param name="Key">The field: the <c>sprk_event</c> column, or the asset field path a rule names (<c>asset.dates.expiry</c>).</param>
/// <param name="Target">Where it lives.</param>
/// <param name="ValueKind">The kind of value it holds.</param>
/// <param name="Ladder">The sources that may hold it, highest first (U-05 option A; <c>sprk_finalduedate</c> has no feed).</param>
/// <param name="LegalStatus">A legal-status field (design 14.1); the owner allows an administrator to set it Auto as well as Never.</param>
internal sealed record AllowedField(string Key, FieldTarget Target, RuleValueKind ValueKind, IReadOnlyList<FieldValueSource> Ladder, bool LegalStatus);

/// <summary>
/// The <c>UpdateField</c> allow-list (spaarke-rules-engine-r1 task 404; FR-17, FR-18; design 14.1): the "yes" rows of the field-write
/// inventory (<c>notes/block-id-and-field-writes.md</c> section 4) and <c>asset.dates.expiry</c> (owner Q-213-2, 2026-12-09). A field not
/// here is refused, fail closed (<see cref="UpdateFieldHandler.NotAllowListedCode"/>).
/// </summary>
/// <remarks>
/// <para><b>Not on the list, on purpose.</b> <c>sprk_duedate</c> (its one owner is <c>EventStateColumns</c>, issue #3933; a recalculated
/// working due date is task 413's, through that owner: it is an engine-only field, <see cref="EngineOnlyFields"/>, which
/// <see cref="FindForWrite"/> finds and <see cref="Find"/> never does); the status triple (closes are CloseTask, Q-404-1); <c>sprk_assignedto</c>,
/// <c>sprk_priority</c>, <c>sprk_description</c>, <c>sprk_eventname</c>, the type, the origin, the filing lookups (person-owned or fixed
/// after create, section 4.1); the IP lifecycle and closed reason (section 4.3).</para>
/// <para><b>The engine-event entries</b>, with <see cref="EngineOnlyFields"/>, are exactly the field members of <see cref="EngineEventUpdate"/>
/// (the writer cannot name any other column); a test keeps the two in step.</para>
/// </remarks>
internal static class FieldAllowList
{
    private static readonly IReadOnlyList<FieldValueSource> HumanFeedEngine =
        [FieldValueSource.Human, FieldValueSource.Feed, FieldValueSource.Engine, FieldValueSource.Default];

    /// <summary>The statutory bar: a person over the engine, no feed reports it (owner, 2026-12-10).</summary>
    private static readonly IReadOnlyList<FieldValueSource> HumanEngine =
        [FieldValueSource.Human, FieldValueSource.Engine, FieldValueSource.Default];

    /// <summary>The list, in a fixed order.</summary>
    internal static readonly IReadOnlyList<AllowedField> Fields =
    [
        new(EngineEventColumns.FinalDueDate, FieldTarget.EngineEvent, RuleValueKind.Date, HumanEngine, LegalStatus: false),
        new(EngineEventColumns.BaseDate, FieldTarget.EngineEvent, RuleValueKind.Date, HumanFeedEngine, LegalStatus: false),
        new("asset.dates.expiry", FieldTarget.IpRight, RuleValueKind.Date, HumanFeedEngine, LegalStatus: false),
        new("asset.status.stageCode", FieldTarget.IpRight, RuleValueKind.Code, HumanFeedEngine, LegalStatus: true),
    ];

    /// <summary>
    /// The fields only the ENGINE writes, which no rule can name (task 413a-1, design escalation D1(a) and point 7): the working due date
    /// <c>sprk_duedate</c>, moved by recalculation through <see cref="EngineEventUpdate.DueDate"/>, whose one update owner is
    /// <c>EventStateColumns</c> (#3933; the writer builds the column with it). Ladder Human &gt; Engine &gt; Default, as the statutory bar:
    /// no feed reports a working due date. Never returned by <see cref="Find"/>, so an <c>UpdateField</c> intent naming it is still refused
    /// <see cref="UpdateFieldHandler.NotAllowListedCode"/> and the release importer never treats it as a rule's field.
    /// </summary>
    internal static readonly IReadOnlyList<AllowedField> EngineOnlyFields =
    [
        new(Spaarke.Dataverse.EventStateColumns.DueDate, FieldTarget.EngineEvent, RuleValueKind.Date, HumanEngine, LegalStatus: false),
    ];

    /// <summary>
    /// The entry a RULE may name for <paramref name="field"/> (ordinal: <c>SPRK_FinalDueDate</c> is not on the list), or <see langword="null"/>.
    /// Never an engine-only field (<see cref="EngineOnlyFields"/>): rules cannot name the working due date.
    /// </summary>
    internal static AllowedField? Find(string? field) =>
        field is null ? null : Fields.FirstOrDefault(f => string.Equals(f.Key, field, StringComparison.Ordinal));

    /// <summary>
    /// The entry the ENGINE may write for <paramref name="field"/>: <see cref="Find"/>, or an engine-only field (<see cref="EngineOnlyFields"/>),
    /// else <see langword="null"/>. Used only by the write path (<see cref="UpdateFieldHandler.WriteFieldAsync"/>, which the acceptance and
    /// recalculation call) and the trust-order guard (<see cref="TrustOrderManualValueGuard"/>); never by a rule-facing check (task 413a-1).
    /// </summary>
    internal static AllowedField? FindForWrite(string? field) =>
        Find(field) ?? (field is null ? null : EngineOnlyFields.FirstOrDefault(f => string.Equals(f.Key, field, StringComparison.Ordinal)));
}
