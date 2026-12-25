using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Notifications.Envelopes;

/// <summary>
/// The rules engine's notice envelope (spaarke-rules-engine-r1 task 407a, P4; kind <see cref="NotificationKind.RulesNotice"/>): what a
/// docketing rule's Notify outcome puts on the spine. IDENTIFIERS ONLY (NFR-02/NFR-03, ADR-015): the record the notice names, the rule key
/// and the outcome kind. No title, no snippet, no template text, no fact value, no record text: the client opens the record through the BFF,
/// which checks access again. Five properties, pinned by <c>EnvelopeSerializationTests</c>.
/// </summary>
/// <remarks>
/// Component justification (root CLAUDE.md §11). <i>Existing:</i> <see cref="CommunicationEnvelope"/> and <see cref="SuggestionEnvelope"/>.
/// <i>Extension:</i> neither fits: the communication envelope names a message and a thread, the suggestion envelope carries a title and an
/// action hint, and a rules notice must carry neither. <i>Cost of doing nothing:</i> a Notify outcome has no typed envelope, so the
/// outbox would carry a free-form payload, which ADR-047 forbids.
/// </remarks>
public sealed record RulesNoticeEnvelope
{
    /// <summary>The outcome kind a rules notice carries (<see cref="OutcomeKind"/>) for a Notify outcome.</summary>
    public const string NotifyOutcomeKind = "Notify";

    /// <summary>
    /// The outcome kind of the miss notice (task 411d): the miss sweep marked the Task the notice names missed. The notice names only that
    /// Task (<c>sprk_event</c>); the rule key is the Task's stamp.
    /// </summary>
    public const string TaskMissedOutcomeKind = "task-missed";

    /// <summary>
    /// The outcome kind of the notice that an overdue Task could not be verified (task 405ac; uac-r2, 2026-12-24). The notice names only that Task
    /// (<c>sprk_event</c>); <see cref="RuleKey"/> is empty, because a rule the Task states is not proven.
    /// </summary>
    public const string TaskUnverifiedOutcomeKind = "task-unverified";

    /// <summary>
    /// What a person reads for <see cref="TaskUnverifiedOutcomeKind"/>, word for word. Never part of an envelope, which holds ids and codes only: a surface
    /// that shows the notice shows these words. They name no date, right, rule or reason.
    /// </summary>
    public const string TaskUnverifiedText =
        "This Task appears to be overdue, but its record could not be verified. Please check it with your docketing team.";

    /// <summary>
    /// The outcome kind of a reminder (task 412): the Task the notice names (<c>sprk_event</c>) is coming due. No date and no offset travel here;
    /// the client reads the Task.
    /// </summary>
    public const string ReminderOutcomeKind = "reminder";

    /// <summary>Discriminator. MUST be <see cref="NotificationKind.RulesNotice"/> (enforced by <see cref="Validate"/>).</summary>
    [JsonPropertyName("kind")]
    public required NotificationKind Kind { get; init; }

    /// <summary>The record the notice names (the record whose role named the recipient). Dataverse record id.</summary>
    [JsonPropertyName("regardingRecordId")]
    public required string RegardingRecordId { get; init; }

    /// <summary>The Dataverse logical name of that record (an identifier), so the client can open it.</summary>
    [JsonPropertyName("regardingRecordType")]
    public required string RegardingRecordType { get; init; }

    /// <summary>The rule key of the rule that planned the notice (a content code, never rule text). Empty for <see cref="TaskUnverifiedOutcomeKind"/>.</summary>
    [JsonPropertyName("ruleKey")]
    public required string RuleKey { get; init; }

    /// <summary>The outcome kind (<see cref="NotifyOutcomeKind"/>, <see cref="TaskMissedOutcomeKind"/>, <see cref="TaskUnverifiedOutcomeKind"/> or <see cref="ReminderOutcomeKind"/>).</summary>
    [JsonPropertyName("outcomeKind")]
    public required string OutcomeKind { get; init; }

    /// <summary>Fail-fast guard: rejects an envelope whose <see cref="Kind"/> is not <see cref="NotificationKind.RulesNotice"/>.</summary>
    /// <exception cref="InvalidOperationException"><see cref="Kind"/> is not <see cref="NotificationKind.RulesNotice"/>.</exception>
    public RulesNoticeEnvelope Validate()
    {
        if (Kind != NotificationKind.RulesNotice)
        {
            throw new InvalidOperationException(
                $"RulesNoticeEnvelope.Kind must be '{NotificationKind.RulesNotice}' (rules engine task 407a); got '{Kind}'.");
        }

        return this;
    }
}
