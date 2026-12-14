using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Notifications;

/// <summary>
/// #4177: the one place the notice producers classify and report a recipient that cannot own its outbox row. Each
/// <c>sprk_notificationoutbox</c> row is owned by its recipient (<see cref="OutboxService.WriteAsync{TEnvelope}"/>), and Dataverse
/// refuses an owner whose roles hold no Read on the table (0x80040299). The producers are non-fatal by design (NFR-05), so before this
/// the refusal fell into their catch-all and the notice was lost silently. Each refusal now gets a coded log line and a count on
/// <see cref="NotificationOwnerTelemetry"/>.
/// </summary>
/// <remarks>
/// Component justification (root CLAUDE.md §11). <i>Existing:</i> <c>ExternalInviteService.IsOwnerPrivilegeRefusal</c> classifies the
/// same code, but only from the Web API client's <see cref="DataverseWebApiClient.ErrorCodeOf"/>, and is private to external access; the
/// outbox writes through the ServiceClient, which carries the code as a typed fault. <i>Extension:</i> the three producers
/// (<c>DailyBriefingSuggestionProducer</c>, <c>CommunicationArrivedProducer</c>, <c>CommunicationRiActionService</c>) would each copy
/// the same classification, log line and counter. <i>Cost of doing nothing:</i> a notice for a recipient without outbox Read is lost
/// with no signal (#4177).
/// </remarks>
public static class NotificationOwnerRefusal
{
    /// <summary>The log code of a notice Dataverse refused because the recipient's roles hold no Read on the outbox table.</summary>
    public const string OwnerReadMissingCode = "notification.owner.read_missing";

    /// <summary>The log code of a notice refused because its target is a team, which cannot own a per-user outbox row.</summary>
    public const string TeamOwnerCode = "notification.owner.team_refused";

    /// <summary>The log code of a communication notice skipped because its recipient is not internal (<c>sprk_isexternal</c> true, or unresolvable). No communication notices to external users this release (owner decision, #4177).</summary>
    public const string ExternalRecipientCode = "notification.recipient.external_skipped";

    /// <summary>The log code of a notice skipped because the recipient access check answered Refused.</summary>
    public const string AccessRefusedCode = "notification.recipient.access_refused";

    /// <summary>The log code of a notice skipped because the recipient access check could not be made (fail closed).</summary>
    public const string AccessUnverifiedCode = "notification.recipient.access_unverified";

    /// <summary>The log code of a recipient skipped because its outbox write failed for a reason that is not the owner-Read refusal (a fault).</summary>
    public const string OutboxWriteFailedCode = "notification.outbox.write_failed";

    /// <summary>Producer tag: <c>DailyBriefingSuggestionProducer</c> (the briefing's caller).</summary>
    public const string ProducerDailyBriefingSuggestion = "daily-briefing-suggestion";

    /// <summary>Producer tag: the rules engine's Notify outcome (<c>Services/Rules/Execution/Outcomes/Notify/NotifyHandler</c>, task 407a).</summary>
    public const string ProducerRulesNotice = "rules-notice";

    /// <summary>Producer tag: <c>CommunicationArrivedProducer</c> (each fan-out recipient).</summary>
    public const string ProducerCommunicationArrived = "communication-arrived";

    /// <summary>Producer tag: <c>CommunicationRiActionService</c> (the assessed communication's owner).</summary>
    public const string ProducerCommunicationRiAction = "communication-ri-action";

    /// <summary>"Read Privilege Check For Owner failed": the owner named on a create holds no Read on the table.</summary>
    internal const int OwnerReadPrivilegeErrorCode = unchecked((int)0x80040299);

    private const string OwnerReadPrivilegeErrorCodeText = "0x80040299";

    /// <summary>
    /// True when <paramref name="ex"/>, or any inner exception, is Dataverse's 0x80040299: a typed
    /// <see cref="System.ServiceModel.FaultException{TDetail}"/> of <see cref="OrganizationServiceFault"/> with that code (the
    /// ServiceClient, wrapped in <c>InvalidOperationException</c> by <c>DataverseServiceClientImpl.CreateAsync</c>), an exception whose
    /// <see cref="Exception.HResult"/> is the code (the client's <c>DataverseOperationException</c>), or a Web API failure that recorded
    /// it (<see cref="DataverseWebApiClient.ErrorCodeOf"/>). Exact code only: no message match (Dataverse messages are localized), and
    /// 0x80040220 (the BFF identity's own missing privilege) is not an owner fault. Pure.
    /// </summary>
    public static bool IsOwnerReadRefusal(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is System.ServiceModel.FaultException<OrganizationServiceFault> { Detail.ErrorCode: OwnerReadPrivilegeErrorCode })
                return true;
            if (e.HResult == OwnerReadPrivilegeErrorCode)
                return true;
        }

        return string.Equals(DataverseWebApiClient.ErrorCodeOf(ex), OwnerReadPrivilegeErrorCodeText, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reports a notice Dataverse refused for its owner: a Warning carrying <see cref="OwnerReadMissingCode"/>, and one count of
    /// <see cref="NotificationOwnerTelemetry.ReasonOwnerReadMissing"/>. Ids only; the exception's TYPE is logged, not the exception
    /// itself (its message and stack can carry what the fault names; #4177 F4). <paramref name="count"/> false logs only: the caller counts
    /// the drop itself, once (rules-engine 407c: a notice group's drops are counted when the intent settles, not on each retry).
    /// </summary>
    public static void ReportOwnerReadMissing(ILogger logger, string producer, Guid recipientSystemUserId, NotificationKind kind, Exception ex, bool count = true)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(ex);
        logger.LogWarning(
            "[{Producer}] notice not written ({Code}): Dataverse refused recipient {RecipientId} as the owner of the {Kind} outbox row "
            + "(0x80040299, Read Privilege Check For Owner; {ExceptionType}). Every role that receives notices must hold Read on "
            + "sprk_notificationoutbox at Basic (#4177).",
            producer, OwnerReadMissingCode, recipientSystemUserId, kind, ex.GetType().Name);
        if (count)
            NotificationOwnerTelemetry.RecordOwnerRefused(producer, NotificationOwnerTelemetry.ReasonOwnerReadMissing);
    }

    /// <summary>
    /// Reports a notice skipped before any write because of who the recipient is or what they may read: a line carrying
    /// <paramref name="code"/> (Warning for <see cref="AccessUnverifiedCode"/>, a fault; Information for the two settled rule answers, which a
    /// busy thread would otherwise flood; one of <see cref="ExternalRecipientCode"/>,
    /// <see cref="AccessRefusedCode"/>, <see cref="AccessUnverifiedCode"/>), and one count of <c>notification.recipient_skipped</c> with
    /// <paramref name="reason"/> (the matching <c>NotificationOwnerTelemetry.Reason*</c>). Ids only. Never silent (#4177).
    /// <paramref name="count"/> false logs only: the caller counts the drop itself, once.
    /// </summary>
    public static void ReportRecipientSkipped(
        ILogger logger, string producer, Guid recipientSystemUserId, NotificationKind kind, string code, string reason, bool count = true)
    {
        ArgumentNullException.ThrowIfNull(logger);
        logger.Log(
            string.Equals(code, AccessUnverifiedCode, StringComparison.Ordinal) ? LogLevel.Warning : LogLevel.Information,
            "[{Producer}] notice not written ({Code}): recipient {RecipientId} is skipped for the {Kind} notice before any write.",
            producer, code, recipientSystemUserId, kind);
        if (count)
            NotificationOwnerTelemetry.RecordRecipientSkipped(producer, reason);
    }

    /// <summary>
    /// Reports a recipient whose outbox write failed for a reason that is not the owner-Read refusal: a Warning carrying
    /// <see cref="OutboxWriteFailedCode"/> and the exception TYPE only (never the exception: its message can carry what the fault names),
    /// and one count of <see cref="NotificationOwnerTelemetry.ReasonOutboxWriteFailed"/>. The producer goes on with the other recipients.
    /// <paramref name="count"/> false logs only: the caller counts the drop itself, once.
    /// </summary>
    public static void ReportOutboxWriteFailed(ILogger logger, string producer, Guid recipientSystemUserId, NotificationKind kind, Exception ex, bool count = true)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(ex);
        logger.LogWarning(
            "[{Producer}] notice not written ({Code}): the {Kind} outbox write for recipient {RecipientId} failed ({ExceptionType}); "
            + "this recipient is skipped (#4177).",
            producer, OutboxWriteFailedCode, kind, recipientSystemUserId, ex.GetType().Name);
        if (count)
            NotificationOwnerTelemetry.RecordRecipientSkipped(producer, NotificationOwnerTelemetry.ReasonOutboxWriteFailed);
    }

    /// <summary>
    /// <see cref="ISystemUserIdentityResolver.IsExternalAsync"/>, failing closed: a read that throws is "cannot tell", so the user is treated
    /// as external (the resolver's own rule for a missing row). Only the caller's cancellation propagates. <paramref name="source"/> is the log tag (the fan-out's "FANOUT", or a producer tag). Shared by the communication fan-out
    /// and the RI action (#4177).
    /// </summary>
    internal static async Task<bool> IsExternalOrUnresolvableAsync(
        ISystemUserIdentityResolver identityResolver, ILogger logger, string source, Guid systemUserId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(identityResolver);
        ArgumentNullException.ThrowIfNull(logger);
        try
        {
            return await identityResolver.IsExternalAsync(systemUserId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "[{Source}] could not tell whether systemuser {SystemUserId} is external ({ExceptionType}); treating as external (fail closed).",
                source, systemUserId, ex.GetType().Name);
            return true;
        }
    }

    /// <summary>
    /// The recipient's access to <paramref name="recordTable"/> <paramref name="recordId"/>, from <paramref name="lease"/>
    /// (<see cref="NotificationRecipientAccess.CheckAsync"/>, the check every bell write passes). The check never throws but for the caller's
    /// cancellation; one that cannot be resolved at all is Unverified, as <c>NotificationActionCore</c> treats it. Shared by the producers (#4177).
    /// </summary>
    internal static async Task<NotificationRecipientDecision> CheckRecipientAccessAsync(
        NotificationRecipientAccessLease lease, ILogger logger, string producer, Guid recipientSystemUserId,
        string recordTable, Guid recordId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(logger);
        try
        {
            return await lease.Get().CheckAsync(recipientSystemUserId, recordTable, recordId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "[{Producer}] the recipient access check for {Recipient} on {Table} {RecordId} could not run ({ExceptionType}); fail closed.",
                producer, recipientSystemUserId, recordTable, recordId, ex.GetType().Name);
            return NotificationRecipientDecision.Unverified;
        }
    }

    /// <summary>
    /// Reports a recipient the access check did not allow (<see cref="NotificationRecipientDecision.Refused"/> or Unverified) as a skip, with
    /// the matching code and reason. Returns true for Refused, false for Unverified. <paramref name="count"/> false logs only.
    /// </summary>
    internal static bool ReportAccessWithheld(
        ILogger logger, string producer, Guid recipientSystemUserId, NotificationKind kind, NotificationRecipientDecision decision, bool count = true)
    {
        var refused = decision == NotificationRecipientDecision.Refused;
        ReportRecipientSkipped(
            logger, producer, recipientSystemUserId, kind,
            refused ? AccessRefusedCode : AccessUnverifiedCode,
            refused ? NotificationOwnerTelemetry.ReasonAccessRefused : NotificationOwnerTelemetry.ReasonAccessUnverified, count);
        return refused;
    }

    /// <summary>
    /// Reports a notice refused because its target is not a user (a team owner): a Warning carrying <see cref="TeamOwnerCode"/>, and
    /// one count of <see cref="NotificationOwnerTelemetry.ReasonTeamOwner"/>.
    /// </summary>
    public static void ReportTeamOwner(ILogger logger, string producer, EntityReference owner, Guid regardingId)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(owner);
        logger.LogWarning(
            "[{Producer}] notice refused ({Code}): the target {OwnerType} {OwnerId} of {RegardingId} is not a user; an outbox row is owned "
            + "by the one user it is for, so no notice was written (the follow-up task was) (#4177).",
            producer, TeamOwnerCode, owner.LogicalName, owner.Id, regardingId);
        NotificationOwnerTelemetry.RecordOwnerRefused(producer, NotificationOwnerTelemetry.ReasonTeamOwner);
    }
}
