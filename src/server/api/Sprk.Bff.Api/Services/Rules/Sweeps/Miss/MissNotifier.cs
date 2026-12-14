using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Miss;

/// <summary>What the miss notice of one Task did: delivered recipients and every drop, by stable code.</summary>
internal sealed record MissNoticeResult(int Delivered, IReadOnlyDictionary<string, int> Counts);

/// <summary>
/// The miss notice (spaarke-rules-engine-r1 task 411d; FR-21; uac-r2 ruling, path b): when the sweep marks a Task missed, each of the Task's
/// slot assignees is told, through THE rules notice delivery (<see cref="RulesNoticeDelivery"/>, the Notify outcome's own per-recipient gates in
/// the same order: one enabled systemuser, the external skip, the access check on the Task, the deterministic outbox row, the already-delivered
/// skip, the transient retry). No second notification path (ADR-047).
/// </summary>
/// <remarks>
/// <para><b>Recipients.</b> Exactly the Task's slot assignees (<c>sprk_assignedto</c>, <c>sprk_assignedto1</c>, <c>sprk_assignedto2</c>), the
/// contacts de-duplicated, each to its ONE enabled person (<see cref="NotifyRecipients.SingleEnabledUserAsync"/>), the persons de-duplicated.
/// No eligible assignee: a coded, counted drop (<see cref="NoAssigneeCode"/>). No fallback recipient (owner to decide; the single seam is
/// <see cref="FallbackRecipients"/>).</para>
/// <para><b>The notice.</b> Kind <see cref="NotificationKind.RulesNotice"/>, outcome kind <see cref="RulesNoticeEnvelope.TaskMissedOutcomeKind"/>,
/// the rule key from the Task's stamp, and the Task ONLY (<c>sprk_event</c>, its id): no matter or right name or number. The access check is asked
/// on the Task. The outbox row id is <see cref="NotifyHandler.OutboxRowIdFor"/>(<see cref="IntentKeyOf"/>(Task, due date), recipient), so a
/// re-run never notifies twice, and a Task whose due date moved and was then missed again is a new notice.</para>
/// <para><b>Faults.</b> A contact read that fails, an access check that could not be made or an outbox write that failed throws
/// <see cref="NotifyTransientFaultException"/> before the final delivery; the sweep then leaves the Task unmarked and the next run retries it.
/// The drops of an attempt that throws are not counted (they are held in <see cref="RulesNoticeCounts"/> until the notice settles).</para>
/// <para>App-only; logs carry ids and codes only (ADR-015).</para>
/// <para>§11: (1) Existing: <see cref="NotifyHandler"/> (a Notify intent's notice) and <see cref="RulesNoticeDelivery"/>. (2) Extension: the
/// handler takes an executor intent and a planned role, which a sweep has neither of; this class only names the Task's assignees and calls the
/// shared delivery. (3) Cost of doing nothing: a missed deadline is marked but nobody is told (FR-21).</para>
/// </remarks>
internal sealed class MissNotifier
{
    /// <summary>No slot assignee resolves to an eligible person (and no fallback): a coded, counted drop.</summary>
    internal const string NoAssigneeCode = "miss.notice.no_assignee";

    /// <summary>One slot's contact represents no single enabled person: that assignee is dropped, coded and counted.</summary>
    internal const string AssigneeUnresolvedCode = "miss.notice.assignee_unresolved";

    /// <summary>One slot's contact could not be read on the final delivery: that assignee is dropped, coded and counted.</summary>
    internal const string AssigneeUnreadableCode = "miss.notice.assignee_unreadable";

    /// <summary>The notice's record table: the Task.</summary>
    internal const string TaskTable = EngineEventColumns.Table;

    private readonly ContactUserRepresentation _people;
    private readonly RulesNoticeDelivery _delivery;
    private readonly ILogger<MissNotifier> _logger;

    public MissNotifier(
        ContactUserRepresentation people,
        ISystemUserIdentityResolver identities,
        IServiceScopeFactory scopes,
        OutboxService outbox,
        SignalRDeliveryService delivery,
        ILogger<MissNotifier> logger)
    {
        _people = people ?? throw new ArgumentNullException(nameof(people));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _delivery = new RulesNoticeDelivery(identities, scopes, outbox, delivery, _logger);
    }

    /// <summary>The intent key of the miss of <paramref name="taskId"/> decided on <paramref name="dueDate"/> (the outbox row id's input).</summary>
    internal static string IntentKeyOf(Guid taskId, DateOnly dueDate) =>
        $"{taskId:D}|{dueDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}|miss";

    /// <summary>
    /// THE fallback seam (task 411d): who is told when no slot assignee is eligible. R1: nobody (the owner is asked; the drop is coded and
    /// counted). A fallback added here passes the same delivery gates.
    /// </summary>
    internal static IReadOnlyList<Guid> FallbackRecipients(Entity task) => [];

    /// <summary>Tells the Task's assignees it was missed. Throws <see cref="NotifyTransientFaultException"/> for a fault before the final delivery.</summary>
    internal async Task<MissNoticeResult> NotifyAsync(Entity task, DateOnly dueDate, Guid runId, bool finalDelivery, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(task);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var pending = new RulesNoticeCounts();
        var ruleKey = task.GetAttributeValue<string>(EngineEventColumns.RuleKey);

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
            _logger.LogInformation(
                "[RULES-MISS] miss notice of Task {TaskId}: assignee contact {ContactId} dropped ({Code}, {Outcome}).", task.Id, contactId, code, outcome);
            Count(counts, code);
        }

        if (users.Count == 0)
            users.AddRange(FallbackRecipients(task));

        if (users.Count == 0)
        {
            _logger.LogInformation("[RULES-MISS] miss notice of Task {TaskId} delivered to nobody ({Code}).", task.Id, NoAssigneeCode);
            Count(counts, NoAssigneeCode);
            pending.Flush();
            return new MissNoticeResult(0, counts);
        }

        var intentKey = IntentKeyOf(task.Id, dueDate);
        var delivered = 0;
        foreach (var user in users)
        {
            var refusal = await _delivery.DeliverAsync(
                new RulesNoticeRequest(
                    NotifyHandler.OutboxRowIdFor(intentKey, user), user, (TaskTable, task.Id), ruleKey, RulesNoticeEnvelope.TaskMissedOutcomeKind,
                    runId, finalDelivery),
                pending, ct).ConfigureAwait(false);
            if (refusal is null)
                delivered++;
            else
                Count(counts, refusal);
        }

        pending.Flush();
        return new MissNoticeResult(delivered, counts);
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
