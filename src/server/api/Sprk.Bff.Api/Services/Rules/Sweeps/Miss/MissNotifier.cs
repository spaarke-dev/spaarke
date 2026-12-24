using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Miss;

/// <summary>What the miss notice of one Task did: delivered recipients and every drop, by stable code.</summary>
internal sealed record MissNoticeResult(int Delivered, IReadOnlyDictionary<string, int> Counts);

/// <summary>Task 405ac: what telling one assignee of an overdue Task that is not verified came to. A fault is no answer: it is thrown.</summary>
internal enum UnverifiedNoticeAnswer
{
    /// <summary>The Task, read again, is no longer an open, overdue Task that is not verified, or no longer names this assignee: nothing sent, nothing settled.</summary>
    NotAsked,

    /// <summary>Told, now or by an earlier run.</summary>
    Told,

    /// <summary>This assignee is not a person who can be told: not one enabled person, external, or not able to read the Task.</summary>
    CannotBeTold,
}

/// <summary>
/// The miss notice (spaarke-rules-engine-r1 task 411d; FR-21; uac-r2 ruling, path b): when the sweep marks a Task missed, each of the Task's
/// slot assignees is told, through THE rules notice delivery (<see cref="RulesNoticeDelivery"/>, the Notify outcome's own per-recipient gates in
/// the same order: one enabled systemuser, the external skip, the access check on the Task, the deterministic outbox row, the already-delivered
/// skip, the transient retry). No second notification path (ADR-047).
/// </summary>
/// <remarks>
/// <para><b>Recipients.</b> Exactly the Task's slot assignees (<c>sprk_assignedto</c>, <c>sprk_assignedto1</c>, <c>sprk_assignedto2</c>), the
/// contacts de-duplicated, each to its ONE enabled person (<see cref="NotifyRecipients.SingleEnabledUserAsync"/>), the persons de-duplicated.
/// No resolvable assignee: counted <see cref="NoAssigneeCode"/>.</para>
/// <para><b>Fallback (owner decision 2026-12-14, "never orphan a task"; uac-r2 conditions).</b> When no slot assignee is ELIGIBLE (none
/// resolves, or every one that resolves is refused for good: unresolved, external, access Refused, owner read missing), the notice goes to the
/// one person the 421 role <see cref="FallbackRole"/> names (<see cref="FallbackRecipientsAsync"/>, THE seam): read exactly as the
/// Notify outcome's notice-group fallback reads it (<see cref="NotifyRecipients.ResolveAsync"/> on the Task's source Action: its core record's
/// Assigned Paralegal 1, else the Action's own), app-only, and only after the Task's link to that Action is proven the engine's
/// (<see cref="EngineTaskOrigin.RefusalAsync"/>, the K3 ruling). The paralegal passes the SAME delivery gates (the access check on the TASK) under
/// the same row id of (Task, due date, recipient), so a later run that finds an eligible assignee never doubles up for one person. Counted
/// <see cref="FallbackCode"/>; no paralegal, or one the gates refuse: a coded, counted drop (<see cref="FallbackUnresolvedCode"/>,
/// <see cref="FallbackIneligibleCode"/>). An assignee dropped only by a FAULT (a contact read, an access check not made, an outbox write) never
/// triggers the fallback: before the final delivery it throws for a retry, and on the final delivery it is a counted drop with no fallback.</para>
/// <para><b>The notice.</b> Kind <see cref="NotificationKind.RulesNotice"/>, outcome kind <see cref="RulesNoticeEnvelope.TaskMissedOutcomeKind"/>,
/// the rule key from the Task's stamp, and the Task ONLY (<c>sprk_event</c>, its id): no matter or right name or number. The access check is asked
/// on the Task. The outbox row id is <see cref="NotifyHandler.OutboxRowIdFor"/>(<see cref="IntentKeyOf"/>(Task, due date), recipient), so a
/// re-run never notifies twice, and a Task whose due date moved and was then missed again is a new notice.</para>
/// <para><b>Faults.</b> A contact read that fails, an access check that could not be made or an outbox write that failed throws
/// <see cref="NotifyTransientFaultException"/> before the final delivery; the sweep then leaves the Task unmarked and the next run retries it.
/// The drops of an attempt that throws are not counted (they are held in <see cref="RulesNoticeCounts"/> until the notice settles).</para>
/// <para><b>An overdue Task that is not verified (task 405ac; uac-r2, 2026-12-24).</b> <see cref="TellUnverifiedAsync"/> tells one assignee through the same
/// delivery, under a key of its own (<see cref="UnverifiedKeyOf"/>: the Task alone, no due date), so the ordinary notice of a Task that is verified later is
/// sent in full. The envelope holds the Task's id and no rule, and the words are <see cref="RulesNoticeEnvelope.TaskUnverifiedText"/>. No fallback person, and
/// no final delivery: a fault is thrown every time, for a retry.</para>
/// <para>App-only; logs carry ids and codes only (ADR-015).</para>
/// <para>§11: (1) Existing: <see cref="NotifyHandler"/> (a Notify intent's notice) and <see cref="RulesNoticeDelivery"/>. (2) Extension: the
/// handler takes an executor intent and a planned role, which a sweep has neither of; this class only names the Task's assignees and calls the
/// shared delivery. (3) Cost of doing nothing: a missed deadline is marked but nobody is told (FR-21).</para>
/// </remarks>
internal sealed class MissNotifier
{
    /// <summary>
    /// The 421 role code of the fallback person: Assigned Paralegal 1, the same role the Notify outcome's notice-group fallback names (a unit
    /// test pins the two equal; this file may not name a notice-group type, <c>NoticeGroupGrantsNothingGuardTests</c>).
    /// </summary>
    internal const string FallbackRole = "assignedParalegal1";

    /// <summary>No slot assignee resolves to a person: counted (the fallback is then asked).</summary>
    internal const string NoAssigneeCode = "miss.notice.no_assignee";

    /// <summary>No slot assignee was eligible, so the notice fell back to <see cref="FallbackRole"/> (owner decision 2026-12-14): counted.</summary>
    internal const string FallbackCode = "miss.notice.fallback";

    /// <summary>The fallback names nobody: the Task's link to its source Action is not the engine's, the role is empty, or its contact is not one enabled person.</summary>
    internal const string FallbackUnresolvedCode = "miss.notice.fallback_unresolved";

    /// <summary>The fallback person was refused by the delivery gates (its own code is counted too), or is an assignee already refused.</summary>
    internal const string FallbackIneligibleCode = "miss.notice.fallback_ineligible";

    /// <summary>The fallback could not be read on the final delivery (before it, the read fault is retried).</summary>
    internal const string FallbackUnreadableCode = "miss.notice.fallback_unreadable";

    /// <summary>One slot's contact represents no single enabled person: that assignee is dropped, coded and counted.</summary>
    internal const string AssigneeUnresolvedCode = "miss.notice.assignee_unresolved";

    /// <summary>One slot's contact could not be read on the final delivery: that assignee is dropped, coded and counted.</summary>
    internal const string AssigneeUnreadableCode = "miss.notice.assignee_unreadable";

    /// <summary>The notice's record table: the Task.</summary>
    internal const string TaskTable = EngineEventColumns.Table;

    private readonly IGenericEntityService _dataverse;
    private readonly ContactUserRepresentation _people;
    private readonly RulesNoticeDelivery _delivery;
    private readonly ILogger<MissNotifier> _logger;

    public MissNotifier(
        IGenericEntityService dataverse,
        ContactUserRepresentation people,
        ISystemUserIdentityResolver identities,
        IServiceScopeFactory scopes,
        OutboxService outbox,
        SignalRDeliveryService delivery,
        ILogger<MissNotifier> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _people = people ?? throw new ArgumentNullException(nameof(people));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _delivery = new RulesNoticeDelivery(identities, scopes, outbox, delivery, _logger);
    }

    /// <summary>The intent key of the miss of <paramref name="taskId"/> decided on <paramref name="dueDate"/> (the outbox row id's input).</summary>
    internal static string IntentKeyOf(Guid taskId, DateOnly dueDate) =>
        $"{taskId:D}|{dueDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}|miss";

    /// <summary>Task 405ac: the key of the notice that <paramref name="taskId"/> is overdue and not verified: the Task alone, and never the key of a miss.</summary>
    internal static string UnverifiedKeyOf(Guid taskId) => $"{taskId:D}|overdue-unverified";

    /// <summary>
    /// THE fallback seam (task 411d; owner decision 2026-12-14): the one person told when no slot assignee is eligible, or the code of why there
    /// is none. <paramref name="task"/> is the sweep's K3-trusted row; its source Action is used only when its link to it is the engine's
    /// (<see cref="EngineTaskOrigin.RefusalAsync"/>); the person is the 421 role <see cref="FallbackRole"/> read through THE role
    /// reader (<see cref="NotifyRecipients.ResolveAsync"/>, as the Notify outcome's notice-group fallback reads it). A read fault throws
    /// <see cref="NotifyTransientFaultException"/> before the final delivery; on it, it is <see cref="FallbackUnreadableCode"/>.
    /// </summary>
    internal async Task<(Guid? User, string? DropCode)> FallbackRecipientsAsync(Entity task, Guid app, bool finalDelivery, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(task);
        var sourceAction = task.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id ?? Guid.Empty;
        string? refusal;
        try
        {
            refusal = sourceAction == Guid.Empty
                ? EngineTaskOrigin.Reasons.TaskIntent
                : await EngineTaskOrigin.RefusalAsync(_dataverse, task, sourceAction, app, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return FallbackFault(task.Id, ex, finalDelivery);
        }

        if (refusal is not null)
        {
            _logger.LogInformation(
                "[RULES-MISS] miss notice of Task {TaskId}: no fallback ({Code}): its link to its source Action is not the engine's ({Reason}).",
                task.Id, FallbackUnresolvedCode, refusal);
            return (null, FallbackUnresolvedCode);
        }

        var paralegal = await NotifyRecipients.ResolveAsync(_dataverse, _people, sourceAction, FallbackRole, _logger, ct).ConfigureAwait(false);
        switch (paralegal.Status)
        {
            case NotifyRecipientStatus.Resolved when paralegal.SystemUserId is { } user:
                return (user, null);
            case NotifyRecipientStatus.Unreadable:
                return FallbackFault(task.Id, paralegal.Fault, finalDelivery);
            default:
                _logger.LogInformation(
                    "[RULES-MISS] miss notice of Task {TaskId}: no fallback ({Code}, {Outcome}, contact {ContactId}).",
                    task.Id, FallbackUnresolvedCode, paralegal.Outcome, paralegal.ContactId);
                return (null, FallbackUnresolvedCode);
        }
    }

    /// <summary>Tells the Task's assignees it was missed. Throws <see cref="NotifyTransientFaultException"/> for a fault before the final delivery.</summary>
    internal async Task<MissNoticeResult> NotifyAsync(Entity task, DateOnly dueDate, Guid runId, Guid app, bool finalDelivery, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(task);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var pending = new RulesNoticeCounts();
        var ruleKey = task.GetAttributeValue<string>(EngineEventColumns.RuleKey);

        // A drop that is a fault, not an answer (counted only on the final delivery): never a reason to fall back (uac-r2 condition 1).
        var faultDropped = false;
        var users = new List<Guid>();
        foreach (var contactId in SlotContacts(task))
        {
            var (user, outcome, fault) = await NotifyRecipients.SingleEnabledUserAsync(_people, contactId, ct).ConfigureAwait(false);
            if (user is { } found)
            {
                if (!users.Contains(found))
                    users.Add(found);
                continue;
            }

            if (outcome == NotifyRecipients.Outcomes.Unreadable && !finalDelivery)
            {
                _logger.LogWarning(
                    "[RULES-MISS] miss notice of Task {TaskId} not written ({Code}): contact {ContactId} could not be read ({ExceptionType}); the Task is retried.",
                    task.Id, AssigneeUnreadableCode, contactId, fault?.GetType().Name ?? "none");
                throw new NotifyTransientFaultException(AssigneeUnreadableCode, fault);
            }

            var code = outcome == NotifyRecipients.Outcomes.Unreadable ? AssigneeUnreadableCode : AssigneeUnresolvedCode;
            faultDropped |= code == AssigneeUnreadableCode;
            _logger.LogInformation(
                "[RULES-MISS] miss notice of Task {TaskId}: assignee contact {ContactId} dropped ({Code}, {Outcome}).", task.Id, contactId, code, outcome);
            Count(counts, code);
        }

        if (users.Count == 0)
        {
            _logger.LogInformation("[RULES-MISS] miss notice of Task {TaskId}: no assignee resolves to a person ({Code}).", task.Id, NoAssigneeCode);
            Count(counts, NoAssigneeCode);
        }

        var intentKey = IntentKeyOf(task.Id, dueDate);
        var delivered = 0;
        foreach (var user in users)
        {
            var refusal = await DeliverAsync(task, intentKey, user, ruleKey, runId, finalDelivery, pending, ct).ConfigureAwait(false);
            if (refusal is null)
                delivered++;
            else
            {
                faultDropped |= !IsSettledRefusal(refusal);
                Count(counts, refusal);
            }
        }

        // The fallback (owner decision 2026-12-14): only when no assignee was eligible, never when one was dropped by a fault.
        if (delivered == 0 && !faultDropped)
        {
            Count(counts, FallbackCode);
            var (fallback, dropCode) = await FallbackRecipientsAsync(task, app, finalDelivery, ct).ConfigureAwait(false);
            if (fallback is { } person && users.Contains(person))
            {
                _logger.LogInformation(
                    "[RULES-MISS] miss notice of Task {TaskId}: fallback {RecipientId} is an assignee already refused ({Code}).", task.Id, person, FallbackIneligibleCode);
                Count(counts, FallbackIneligibleCode);
            }
            else if (fallback is { } paralegal)
            {
                var refusal = await DeliverAsync(task, intentKey, paralegal, ruleKey, runId, finalDelivery, pending, ct).ConfigureAwait(false);
                if (refusal is null)
                    delivered++;
                else
                {
                    Count(counts, refusal);

                    // An answer about the paralegal is ineligible; a fault (an access check not made, an outbox write) is not (uac-r2 F2).
                    Count(counts, IsSettledRefusal(refusal) ? FallbackIneligibleCode : FallbackUnreadableCode);
                }
            }
            else
            {
                Count(counts, dropCode ?? FallbackUnresolvedCode);
            }
        }

        if (delivered == 0)
            _logger.LogInformation("[RULES-MISS] miss notice of Task {TaskId} delivered to nobody.", task.Id);

        pending.Flush();
        return new MissNoticeResult(delivered, counts);
    }

    /// <summary>
    /// Task 405ac: tells the person <paramref name="contactId"/> represents that the Task is overdue and could not be verified, once per Task and person.
    /// The Task is read again just before sending and must still be what the sweep decided on, with this assignee. Only its id, its assignees and what
    /// <see cref="MissDecision.Decide"/> answers are used. The code says why an assignee cannot be told. Every fault is thrown.
    /// </summary>
    internal async Task<(UnverifiedNoticeAnswer Answer, string? Code)> TellUnverifiedAsync(
        Guid taskId, Guid contactId, Guid runId, Guid app, Instant now, CancellationToken ct)
    {
        var (person, outcome, fault) = await NotifyRecipients.SingleEnabledUserAsync(_people, contactId, ct).ConfigureAwait(false);
        if (person is not { } user)
        {
            if (outcome == NotifyRecipients.Outcomes.Unreadable)
                throw new NotifyTransientFaultException(AssigneeUnreadableCode, fault);
            return (UnverifiedNoticeAnswer.CannotBeTold, AssigneeUnresolvedCode);
        }

        var task = await _dataverse.RetrieveAsync(TaskTable, taskId, [.. MissQuery.Columns], ct).ConfigureAwait(false);
        if (MissDecision.Decide(task, app, now).Unproven is null || !SlotContacts(task).Contains(contactId))
            return (UnverifiedNoticeAnswer.NotAsked, null);

        var pending = new RulesNoticeCounts();
        var refusal = await _delivery.DeliverAsync(
            new RulesNoticeRequest(
                NotifyHandler.OutboxRowIdFor(UnverifiedKeyOf(taskId), user), user, (TaskTable, taskId), RuleKey: string.Empty,
                RulesNoticeEnvelope.TaskUnverifiedOutcomeKind, runId, FinalDelivery: false, ExternalFaultIsTransient: true),
            pending, ct).ConfigureAwait(false);
        pending.Flush();
        return refusal is null ? (UnverifiedNoticeAnswer.Told, null) : (UnverifiedNoticeAnswer.CannotBeTold, refusal);
    }

    /// <summary>
    /// True for a delivery code that is an ANSWER about this recipient (a refusal for good), false for a fault dropped on the final delivery
    /// (an access check not made, an outbox write that failed).
    /// </summary>
    internal static bool IsSettledRefusal(string code) =>
        code is NotifyHandler.Codes.RecipientExternal or NotifyHandler.Codes.AccessRefused or NotifyHandler.Codes.OwnerReadMissing;

    /// <summary>One recipient through THE rules notice delivery: the notice names the Task only, the access check is asked on the Task.</summary>
    private Task<string?> DeliverAsync(
        Entity task, string intentKey, Guid user, string ruleKey, Guid runId, bool finalDelivery, RulesNoticeCounts pending, CancellationToken ct) =>
        _delivery.DeliverAsync(
            new RulesNoticeRequest(
                NotifyHandler.OutboxRowIdFor(intentKey, user), user, (TaskTable, task.Id), ruleKey, RulesNoticeEnvelope.TaskMissedOutcomeKind,
                runId, finalDelivery, ExternalFaultIsTransient: true),
            pending, ct);

    private (Guid? User, string? DropCode) FallbackFault(Guid taskId, Exception? fault, bool finalDelivery)
    {
        _logger.LogWarning(
            "[RULES-MISS] miss notice of Task {TaskId}: the fallback could not be read ({Code}, {ExceptionType}); {Next}.",
            taskId, FallbackUnreadableCode, fault?.GetType().Name ?? "none", finalDelivery ? "dropped on the final delivery" : "the Task is retried");
        if (!finalDelivery)
            throw new NotifyTransientFaultException(FallbackUnreadableCode, fault);
        return (null, FallbackUnreadableCode);
    }

    /// <summary>The Task's slot contacts in slot order, de-duplicated; a slot that is empty or holds no contact is skipped.</summary>
    internal static IReadOnlyList<Guid> SlotContacts(Entity task)
    {
        var contacts = new List<Guid>();
        foreach (var column in MissQuery.SlotColumns)
        {
            if (task.GetAttributeValue<EntityReference>(column) is { Id: var id } reference && id != Guid.Empty
                && string.Equals(reference.LogicalName, "contact", StringComparison.OrdinalIgnoreCase) && !contacts.Contains(id))
            {
                contacts.Add(id);
            }
        }

        return contacts;
    }

    private static void Count(Dictionary<string, int> counts, string code) => counts[code] = counts.GetValueOrDefault(code) + 1;
}
