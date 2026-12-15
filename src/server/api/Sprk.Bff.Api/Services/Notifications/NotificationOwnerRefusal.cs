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

    /// <summary>The log code of a communication notice skipped because its recipient is not internal (<c>sprk_isexternal</c> true, or unresolvable). No communication notices to external users this release (owner decision, #4177).</summary>
    public const string ExternalRecipientCode = "notification.recipient.external_skipped";

    /// <summary>The log code of a notice skipped because the recipient access check answered Refused.</summary>
    public const string AccessRefusedCode = "notification.recipient.access_refused";

    /// <summary>The log code of a notice skipped because the recipient access check could not be made (fail closed).</summary>
    public const string AccessUnverifiedCode = "notification.recipient.access_unverified";

    /// <summary>The log code of a recipient skipped because its outbox write failed for a reason that is not the owner-Read refusal (a fault).</summary>
    public const string OutboxWriteFailedCode = "notification.outbox.write_failed";

    /// <summary>#4240: the log code of a recipient whose appnotification (bell) write failed (a fault); the outbox row and ping, if any, stand.</summary>
    public const string BellWriteFailedCode = "notification.bell.write_failed";

    /// <summary>#4240: the log code of a parent's assignees withheld because the communication's thread is not confirmed Open: a private message's subject goes only to its participants.</summary>
    public const string PrivateThreadCode = "notification.recipient.private_thread";

    /// <summary>
    /// #4240: the log code of a person assigned to a communication's parent record who is not notified because the assignee
    /// contact does not resolve, through <c>ContactUserRepresentation</c>'s stored link, to exactly one enabled systemuser (or the
    /// parent or the contact could not be read). The line carries one of the <see cref="AssigneeOutcome"/> values.
    /// </summary>
    public const string AssigneeUnresolvedCode = "notification.recipient.assignee_unresolved";

    /// <summary>#4240: why a parent assignee was not notified (<see cref="AssigneeUnresolvedCode"/>). A closed set; ids-only log values.</summary>
    public static class AssigneeOutcome
    {
        /// <summary>The contact represents no systemuser.</summary>
        public const string NoUser = "no-user";

        /// <summary>The contact represents more than one enabled systemuser: none is picked.</summary>
        public const string SeveralUsers = "several-users";

        /// <summary>The contact represents only users who are disabled, or are not people (application, non-interactive).</summary>
        public const string IneligibleUser = "ineligible-user";

        /// <summary>The contact does not exist, or is inactive.</summary>
        public const string ContactInactive = "contact-inactive";

        /// <summary>The contact carries the external-access removal marker (or the marker could not be proven empty).</summary>
        public const string ContactRemoved = "contact-removed";

        /// <summary>A read failed (the contact, its link, its binding column, or the resolver itself): fail closed.</summary>
        public const string Unreadable = "unreadable";

        /// <summary>The parent record's assignee columns could not be read: fail closed, none of its assignees is notified.</summary>
        public const string ParentUnreadable = "parent-unreadable";
    }

    /// <summary>Producer tag: <c>DailyBriefingSuggestionProducer</c> (the briefing's caller).</summary>
    public const string ProducerDailyBriefingSuggestion = "daily-briefing-suggestion";

    /// <summary>Producer tag: the rules engine's Notify outcome (<c>Services/Rules/Execution/Outcomes/Notify/NotifyHandler</c>, task 407a).</summary>
    public const string ProducerRulesNotice = "rules-notice";

    /// <summary>Producer tag: <c>CommunicationArrivedProducer</c> (each fan-out recipient).</summary>
    public const string ProducerCommunicationArrived = "communication-arrived";

    /// <summary>Producer tag: <c>CommunicationRiActionService</c> (the people on the assessed communication and the people assigned to its parent, #4240).</summary>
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
    /// #4240: reports a parent assignee who is not a recipient: a line carrying <see cref="AssigneeUnresolvedCode"/> and
    /// <paramref name="outcome"/> (one of <see cref="AssigneeOutcome"/>; Warning for the two read faults, Information for a data
    /// answer), and one count of <c>notification.recipient_skipped</c> with <see cref="NotificationOwnerTelemetry.ReasonAssigneeUnreadable"/>
    /// (a fault) or <see cref="NotificationOwnerTelemetry.ReasonAssigneeUnresolved"/>. Ids only: the contact (null when the parent itself
    /// was unreadable), the parent, the exception TYPE when there was one. <paramref name="level"/> overrides the line's level (the count is
    /// never skipped): a caller that would repeat the same environment-wide Warning on every action passes a lower one after the first.
    /// </summary>
    /// <remarks>Component justification (root CLAUDE.md §11). <i>Existing:</i> <see cref="ReportRecipientSkipped"/> codes a skipped
    /// systemuser; a dropped assignee has no systemuser (its contact did not resolve to one), so its line names the contact and the
    /// parent. <i>Extension:</i> added here, the one place the notice producers code and count a skip, on the same counter.
    /// <i>Cost of doing nothing:</i> an assignee who is not notified leaves no signal (#4240 requires each drop coded and counted).</remarks>
    internal static void ReportAssigneeUnresolved(
        ILogger logger, string producer, string parentTable, Guid parentId, Guid? contactId, string outcome, Exception? fault = null,
        LogLevel? level = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        var isFault = outcome is AssigneeOutcome.Unreadable or AssigneeOutcome.ParentUnreadable;
        logger.Log(
            level ?? (isFault ? LogLevel.Warning : LogLevel.Information),
            "[{Producer}] assignee not notified ({Code}, {Outcome}): contact {ContactId} on {ParentTable} {ParentId} does not resolve to "
            + "exactly one enabled systemuser ({ExceptionType}).",
            producer, AssigneeUnresolvedCode, outcome, contactId, parentTable, parentId, fault?.GetType().Name ?? "none");
        NotificationOwnerTelemetry.RecordRecipientSkipped(
            producer, isFault ? NotificationOwnerTelemetry.ReasonAssigneeUnreadable : NotificationOwnerTelemetry.ReasonAssigneeUnresolved);
    }

    /// <summary>
    /// #4240: reports a recipient whose appnotification (bell) write failed: a Warning carrying <see cref="BellWriteFailedCode"/> and the
    /// exception TYPE only (never the exception), and one count of <see cref="NotificationOwnerTelemetry.ReasonBellWriteFailed"/>. The
    /// producer goes on with the other recipients.
    /// </summary>
    public static void ReportBellWriteFailed(ILogger logger, string producer, Guid recipientSystemUserId, NotificationKind kind, Exception ex)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(ex);
        logger.LogWarning(
            "[{Producer}] bell not written ({Code}): the {Kind} appnotification for recipient {RecipientId} failed ({ExceptionType}); "
            + "the other recipients still get theirs.",
            producer, BellWriteFailedCode, kind, recipientSystemUserId, ex.GetType().Name);
        NotificationOwnerTelemetry.RecordRecipientSkipped(producer, NotificationOwnerTelemetry.ReasonBellWriteFailed);
    }

    /// <summary>
    /// #4240: reports a parent whose assignees are withheld because the communication's thread is not confirmed Open (Private, no privacy
    /// value, unreadable or absent: fail closed): an Information line carrying <see cref="PrivateThreadCode"/>, and one count of
    /// <see cref="NotificationOwnerTelemetry.ReasonPrivateThread"/>. Ids only (the communication, the parent). The parent is not read.
    /// </summary>
    internal static void ReportParentAssigneesWithheld(
        ILogger logger, string producer, NotificationKind kind, Guid communicationId, string parentTable, Guid parentId)
    {
        ArgumentNullException.ThrowIfNull(logger);
        logger.LogInformation(
            "[{Producer}] assignees not notified ({Code}): the {Kind} notice names communication {CommunicationId}, whose thread is not confirmed Open, "
            + "so the assignees of {ParentTable} {ParentId} are withheld (a private message's subject goes only to its participants).",
            producer, PrivateThreadCode, kind, communicationId, parentTable, parentId);
        NotificationOwnerTelemetry.RecordRecipientSkipped(producer, NotificationOwnerTelemetry.ReasonPrivateThread);
    }

    /// <summary>
    /// #4240 (owner decision): reports a user owner who is not notified because the communication's thread is not confirmed Open and the owner
    /// is not on the message: an Information line carrying <see cref="PrivateThreadCode"/> with the role marker <c>owner</c>, and one count of
    /// <see cref="NotificationOwnerTelemetry.ReasonPrivateThread"/>. Ids only: the communication, no owner id and no content.
    /// </summary>
    internal static void ReportOwnerWithheldPrivateThread(ILogger logger, string producer, NotificationKind kind, Guid communicationId)
    {
        ArgumentNullException.ThrowIfNull(logger);
        logger.LogInformation(
            "[{Producer}] owner not notified ({Code}): the {Kind} notice names communication {CommunicationId}, whose thread is not confirmed Open, "
            + "and the owner is not on the message (role={Role}).",
            producer, PrivateThreadCode, kind, communicationId, "owner");
        NotificationOwnerTelemetry.RecordRecipientSkipped(producer, NotificationOwnerTelemetry.ReasonPrivateThread);
    }
}
