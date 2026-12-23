using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

/// <summary>What one delivery did. <see cref="Faulted"/>: at least one recipient could not be decided, so the job is retried.</summary>
internal sealed record ReminderNoticeResult(int Delivered, bool Faulted, IReadOnlyDictionary<string, int> Counts, bool HeldBack = false);

/// <summary>
/// spaarke-rules-engine-r1 task 412 (FR-22, ADR-047): the recipients of one reminder and their notices, through the Notify outcome's own
/// per-recipient delivery (<see cref="RulesNoticeDelivery"/>), which checks each person's access to the Task when it sends. There is no second
/// notification path, and nothing tells one recipient about another.
/// </summary>
/// <remarks>
/// An assigned Task's reminder goes to its current assignees (<see cref="ReminderResolver.AssigneesRole"/>), read from the Task as the miss sweep
/// does. A role that names a person resolves on the source Action's record (<see cref="NotifyRecipients"/>); a team role resolves to its notice group
/// (<see cref="NoticeGroups"/>). When nobody could be reached, and no read faulted, the reminder goes to Assigned Paralegal 1, as the notices of
/// tasks 407c and 411d do.
/// </remarks>
internal sealed class ReminderNotifier
{
    internal const string RoleUnresolvedCode = "reminder.notice.role_unresolved";
    internal const string RoleUnreadableCode = "reminder.notice.role_unreadable";
    internal const string GroupNotUsedCode = "reminder.notice.group_not_used";
    internal const string FallbackCode = "reminder.notice.fallback";
    internal const string OriginRefusedCode = "reminder.notice.origin_refused";
    internal const string NotARecipientCode = "reminder.notice.not_a_recipient";
    internal const string FaultCode = "reminder.notice.fault";
    internal const string HeldBackCode = "reminder.notice.held_back";

    private readonly IGenericEntityService _dataverse;
    private readonly ContactUserRepresentation _people;
    private readonly IConfiguration _configuration;
    private readonly RulesNoticeDelivery _delivery;
    private readonly ILogger<ReminderNotifier> _logger;

    public ReminderNotifier(
        IGenericEntityService dataverse, ContactUserRepresentation people, IConfiguration configuration, ISystemUserIdentityResolver identities,
        IServiceScopeFactory scopes, OutboxService outbox, SignalRDeliveryService delivery, ILogger<ReminderNotifier> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _people = people ?? throw new ArgumentNullException(nameof(people));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _delivery = new RulesNoticeDelivery(identities, scopes, outbox, delivery, _logger);
    }

    /// <summary>
    /// Sends to every recipient of <paramref name="reminders"/>; with <paramref name="only"/>, to that person if still a recipient.
    /// <paramref name="stillWanted"/> is asked for each person right before their notice, so a snooze set while the delivery runs is honoured.
    /// </summary>
    internal async Task<ReminderNoticeResult> NotifyAsync(
        Entity task, IReadOnlyList<ResolvedReminder> reminders, IReadOnlySet<Guid> snoozedBy, Guid? only, ReminderSettings settings,
        string intentKey, Guid runId, Guid app, bool finalDelivery, Func<Guid, CancellationToken, Task<bool>> stillWanted, CancellationToken ct)
    {
        var groups = settings.NoticeGroups;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var pending = new RulesNoticeCounts();
        var (faulted, delivered, heldBack) = (false, 0, false);

        var action = task.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id ?? Guid.Empty;
        try
        {
            var refusal = action == Guid.Empty
                ? EngineTaskOrigin.Reasons.TaskIntent
                : await EngineTaskOrigin.RefusalAsync(_dataverse, task, action, app, ct).ConfigureAwait(false);
            if (refusal is not null)
            {
                _logger.LogInformation("[RULES-REMINDER] Task {TaskId}: no recipient ({Code}, {Reason}).", task.Id, OriginRefusedCode, refusal);
                ReminderResolver.Count(counts, OriginRefusedCode);
                return new ReminderNoticeResult(0, false, counts);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Fault(task.Id, ex, counts);
        }

        var people = new HashSet<Guid>();
        foreach (var role in reminders.Select(r => r.RecipientRole).Distinct(StringComparer.Ordinal))
        {
            faulted |= role == ReminderResolver.AssigneesRole
                ? !await AddAssigneesAsync(people, task, counts, ct).ConfigureAwait(false)
                : !await AddRecipientsAsync(people, role, action, groups, task.Id, counts, ct).ConfigureAwait(false);
        }

        var ruleKey = task.GetAttributeValue<string>(EngineEventColumns.RuleKey);
        if (only is { } person)
        {
            if (!people.Contains(person) && !faulted)
            {
                // The snoozing person may have been the fallback recipient.
                faulted |= !await AddRecipientsAsync(people, ReminderResolver.FallbackRole, action, groups, task.Id, counts, ct).ConfigureAwait(false);
            }

            if (people.Contains(person))
                await SendAsync(person).ConfigureAwait(false);
            else if (!faulted)
                ReminderResolver.Count(counts, NotARecipientCode);
        }
        else
        {
            foreach (var user in people.Where(u => !snoozedBy.Contains(u)).Order())
                await SendAsync(user).ConfigureAwait(false);

            // A person who snoozed it was reached: the fallback is only for a reminder nobody has.
            if (delivered == 0 && !faulted && !heldBack && !people.Overlaps(snoozedBy))
            {
                ReminderResolver.Count(counts, FallbackCode);
                var fallback = new HashSet<Guid>();
                faulted |= !await AddRecipientsAsync(fallback, ReminderResolver.FallbackRole, action, NoticeGroupSettings.None, task.Id, counts, ct)
                    .ConfigureAwait(false);
                foreach (var user in fallback.Where(u => !people.Contains(u) && !snoozedBy.Contains(u)))
                    await SendAsync(user).ConfigureAwait(false);
            }
        }

        pending.Flush();
        return new ReminderNoticeResult(delivered, faulted, counts, heldBack);

        // One person's fault never stops the others: it is retried, and the ones already sent are found by their row ids.
        async Task SendAsync(Guid user)
        {
            try
            {
                if (!await stillWanted(user, ct).ConfigureAwait(false))
                {
                    heldBack = true;
                    ReminderResolver.Count(counts, HeldBackCode);
                    return;
                }

                var refusal = await _delivery.DeliverAsync(
                    new RulesNoticeRequest(
                        NotifyHandler.OutboxRowIdFor(intentKey, user), user, (EngineEventColumns.Table, task.Id), ruleKey,
                        RulesNoticeEnvelope.ReminderOutcomeKind, runId, finalDelivery, ExternalFaultIsTransient: true),
                    pending, ct).ConfigureAwait(false);
                if (refusal is null)
                {
                    delivered++;
                    return;
                }

                faulted |= !MissNotifier.IsSettledRefusal(refusal);
                ReminderResolver.Count(counts, refusal);
            }
            catch (NotifyTransientFaultException ex)
            {
                faulted = true;
                ReminderResolver.Count(counts, ex.Code);
            }
        }
    }

    /// <summary>The users of the Task's own slots. False when a contact could not be read, so the recipients are not known.</summary>
    private async Task<bool> AddAssigneesAsync(HashSet<Guid> people, Entity task, Dictionary<string, int> counts, CancellationToken ct)
    {
        var read = true;
        foreach (var contact in MissNotifier.SlotContacts(task))
        {
            var (user, outcome, _) = await NotifyRecipients.SingleEnabledUserAsync(_people, contact, ct).ConfigureAwait(false);
            if (user is { } found)
            {
                people.Add(found);
                continue;
            }

            var unreadable = outcome == NotifyRecipients.Outcomes.Unreadable;
            read &= !unreadable;
            _logger.LogInformation("[RULES-REMINDER] Task {TaskId}: assignee {ContactId} has no user to tell ({Outcome}).", task.Id, contact, outcome);
            ReminderResolver.Count(counts, unreadable ? RoleUnreadableCode : RoleUnresolvedCode);
        }

        return read;
    }

    /// <summary>False when a read faulted, so the recipients are not known.</summary>
    private async Task<bool> AddRecipientsAsync(
        HashSet<Guid> people, string role, Guid action, NoticeGroupSettings groups, Guid taskId, Dictionary<string, int> counts, CancellationToken ct)
    {
        if (!TaskAssigneeRoles.TryColumnOf(role, out _) && groups.TryTeamOf(role, out var team))
        {
            var group = await NoticeGroups.ResolveAsync(_dataverse, _configuration, team, groups.MaxMembers, ct).ConfigureAwait(false);
            switch (group.Status)
            {
                case NoticeGroupStatus.Resolved:
                    people.UnionWith(group.Members.Where(m => m.IsEnabledPerson).Select(m => m.SystemUserId));
                    return true;
                case NoticeGroupStatus.Unreadable:
                    ReminderResolver.Count(counts, RoleUnreadableCode);
                    return false;
                default:
                    _logger.LogWarning("[RULES-REMINDER] Task {TaskId}: notice group {TeamId} not used ({Code}, {Outcome}).",
                        taskId, team, GroupNotUsedCode, group.Outcome);
                    ReminderResolver.Count(counts, GroupNotUsedCode);
                    return true;
            }
        }

        var recipient = await NotifyRecipients.ResolveAsync(_dataverse, _people, action, role, _logger, ct).ConfigureAwait(false);
        switch (recipient.Status)
        {
            case NotifyRecipientStatus.Resolved when recipient.SystemUserId is { } user:
                people.Add(user);
                return true;
            case NotifyRecipientStatus.Unreadable:
            case NotifyRecipientStatus.BindingColumnMissing: // who the contact is was not read: a snooze must not be settled by it
                ReminderResolver.Count(counts, RoleUnreadableCode);
                return false;
            default:
                _logger.LogInformation("[RULES-REMINDER] Task {TaskId}: a recipient role names nobody ({Code}, {Outcome}).",
                    taskId, RoleUnresolvedCode, recipient.Outcome);
                ReminderResolver.Count(counts, RoleUnresolvedCode);
                return true;
        }
    }

    private ReminderNoticeResult Fault(Guid taskId, Exception ex, Dictionary<string, int> counts)
    {
        _logger.LogWarning("[RULES-REMINDER] Task {TaskId}: its origin could not be read ({ExceptionType}); retried.", taskId, ex.GetType().Name);
        ReminderResolver.Count(counts, FaultCode);
        return new ReminderNoticeResult(0, true, counts);
    }
}
