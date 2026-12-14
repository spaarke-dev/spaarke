using System.Security.Cryptography;
using System.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

/// <summary>
/// The <see cref="IntentKind.Notify"/> outcome handler (spaarke-rules-engine-r1 task 407a; FR-18; design 8.1 Notify; ADR-047): a notice rule's
/// Notify intent becomes at most one <c>sprk_notificationoutbox</c> row per (intent, recipient) (kind <see cref="NotificationKind.RulesNotice"/>)
/// for the one person its role names, then a best-effort SignalR ping. A role reassigned between two deliveries gives the new person a second
/// row (a different recipient, so a different row id; the new person is checked in full). R1 never sends email.
/// </summary>
/// <remarks>
/// <para><b>Fixed order, per recipient</b> (uac-r2 ruling C, 2026-12-13): resolve (<see cref="NotifyRecipients.ResolveAsync"/>) → external
/// skip (<see cref="NotificationOwnerRefusal.IsExternalOrUnresolvableAsync"/>; a read that throws counts as external) → the recipient access
/// check on the record the notice names, asked fresh at delivery (<see cref="NotificationRecipientAccess.CheckAsync"/> through a
/// <see cref="NotificationRecipientAccessLease"/>; only Allowed delivers) → the outbox row → the ping (write before ping, ADR-047). Every drop
/// is coded (a <see cref="Codes"/> value on the intent's outcome, and a log line) and counted (<see cref="NotificationOwnerTelemetry"/>), with
/// ids only. A DEFINITE answer (an unmapped or external role, an unresolved or removed contact, a recipient flagged external, a refused
/// access check, the owner-Read refusal, an unprovisioned binding column) is a permanent refusal (<see cref="OutcomeApplyResult.Refused"/>):
/// the executor records it and goes on with the plan, so one recipient's failure never stops the rest. Only the caller's cancellation and the
/// transient faults below propagate (as exceptions).</para>
/// <para><b>A transient fault is retried, not dropped (uac-r2 rulings 2026-12-13).</b> Three cases are faults, not answers: a read that failed
/// (<see cref="Codes.RecipientUnreadable"/>), an access check that could not be made (<see cref="Codes.AccessUnverified"/>) and an outbox write
/// that failed for a reason other than the owner-Read refusal (<see cref="Codes.OutboxWriteFailed"/>). Each throws
/// <see cref="NotifyTransientFaultException"/>, which the executor treats as a handler fault: this intent's claim is released, the run fails and
/// the job retries it (<see cref="PlanExecutor"/>; <c>EvaluateActionJobHandler</c>: five deliveries, 1/2/4/8 minutes). The retry re-claims only
/// the intent that faulted; an intent already delivered is called again, finds its row under the deterministic id (a duplicate) and sends no
/// second ping, so a retried run never notifies a recipient twice. To keep that retry from re-judging a notice that is already delivered, the
/// handler reads the row at its deterministic id right after the recipient resolves (<see cref="AlreadyDeliveredAsync"/>, app-only,
/// <see cref="OutboxService.ExistsAsync"/>): a row found means delivered, so no external check, no access check, no ping and no count. The
/// lookup may only SKIP; not found or a read that faults takes the full path (a fault never skips and never throws). The job alone knows the retry budget, so it passes
/// <see cref="Sprk.Bff.Api.Services.Rules.Evaluation.PlanExecutionRequest.FinalDelivery"/>: on the FINAL delivery the same three cases end as
/// the coded, counted drop (a <see cref="OutcomeApplyResult.Refused"/>) they used to be, and the run completes with that recipient dropped. A
/// fault that is retried is logged with its code and the exception type only and is not counted; the count is made once, by the final drop.</para>
/// <para><b>Dedupe (P3, uac-r2 condition).</b> The row id is deterministic, from the intent key AND the recipient (<see cref="OutboxRowIdFor"/>,
/// built like <c>RunRecorder.RunIdFor</c>), so one recipient's row never suppresses another's. A second create with that id fails as a
/// duplicate (<see cref="OutboxService.IsDuplicateRow"/>), atomically even between two concurrent deliveries, and is treated as already
/// delivered: no second row, no second ping. <c>sprk_notificationoutbox</c> is writer-only (<c>RecordTableRules</c>, #4168), so no generic
/// create, update or upsert path can plant a row under a guessed id to silence a notice.</para>
/// <para><b>Notice groups (task 407c; owner decision 2026-12-13; uac-r2 round 2 item 9 amended, Path B).</b> A TEAM role code the docketing
/// settings map to a notice group (<see cref="GateSettings.NoticeGroups"/>) goes to that team's members (<see cref="NoticeGroups"/>: an Access
/// team that grants nothing, never a uac-r2 security team, read app-only, at most <see cref="NoticeGroups.MaxMembers"/> members or refused
/// whole). Each member runs the SAME per-recipient pipeline (<see cref="DeliverAsync"/>, its own row id per (intent, member)). A group that
/// is missing, ineligible or empty (or unreadable on the final delivery) falls back to Assigned Paralegal 1 under the same gates; members and
/// the fallback are deduped against the other Auto Notify intents of the same rule. Every drop, skip and fallback is coded and counted.</para>
/// <para><b>Envelope (P4).</b> <see cref="RulesNoticeEnvelope"/>: the record id and table, the rule key, the outcome kind. No text.</para>
/// <para><b>Gates.</b> No draft form (<see cref="CanDraft"/> false): Auto applies; Draft and Confirm are held for confirmation and Manual is a
/// review item, by the executor (task 402), which never calls this handler for them. The claim row is named for the role and the rule.</para>
/// <para><b>Synthetic facts.</b> Nothing here reads facts. A run on synthetic facts is marked by its Review diagnostic (task 408's pre-master
/// rulings); a commit or confirm refuses synthetic facts before any handler runs. This handler adds no reach.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="OutboxService"/>, <see cref="SignalRDeliveryService"/>,
/// the #4177 per-recipient helpers (<see cref="NotificationOwnerRefusal"/>), <see cref="NotificationRecipientAccess"/>,
/// <see cref="ContactUserRepresentation"/> and task 421's role map, all called unchanged (the outbox gains an optional row id). (2) Extension:
/// this is the per-kind handler the closed registry (task 402) leaves to a task; no producer exists for a rule's notice. (3) Cost of doing
/// nothing: a notice rule has no effect (FR-18); its intent stays HeldNoHandler.</para>
/// </remarks>
internal sealed class NotifyHandler : IOutcomeHandler
{
    /// <summary>The stable codes of a Notify intent that delivered nothing (ADR-015). Each fits <c>sprk_errorcode</c> (50).</summary>
    internal static class Codes
    {
        /// <summary>The run names no source Action, so no role can be read.</summary>
        public const string NoSourceAction = "rules.notify.no_source_action";

        /// <summary>The role is not one of task 421's closed role codes (a team or a content label): not mapped (owner ruling B).</summary>
        public const string RoleNotInMap = "rules.notify.role_not_in_map";

        /// <summary>The role is the external assignee: no notices to external people this release.</summary>
        public const string ExternalRole = "rules.notify.external_role";

        /// <summary>The role's contact does not resolve to exactly one enabled systemuser (or the role is empty).</summary>
        public const string RecipientUnresolved = "rules.notify.recipient_unresolved";

        /// <summary>
        /// The record, the contact or its link could not be read (a fault: retried, and this code only on the final delivery), or the contact's
        /// binding column is not provisioned (a settled answer: this code on any delivery, not retried). Fail closed.
        /// </summary>
        public const string RecipientUnreadable = "rules.notify.recipient_unreadable";

        /// <summary>The recipient is flagged external, or whether it is could not be read.</summary>
        public const string RecipientExternal = "rules.notify.recipient_external";

        /// <summary>The recipient access check answered Refused.</summary>
        public const string AccessRefused = "rules.notify.access_refused";

        /// <summary>The recipient access check could not be made: fail closed. A fault: retried, and this code only on the final delivery.</summary>
        public const string AccessUnverified = "rules.notify.access_unverified";

        /// <summary>Dataverse refused the recipient as the row's owner (no Read on the outbox, 0x80040299).</summary>
        public const string OwnerReadMissing = "rules.notify.owner_read_missing";

        /// <summary>The outbox write failed for another reason (a fault): retried, and this code only on the final delivery.</summary>
        public const string OutboxWriteFailed = "rules.notify.outbox_write_failed";

        /// <summary>Every code, for the length test.</summary>
        internal static readonly IReadOnlyList<string> All =
        [
            NoSourceAction, RoleNotInMap, ExternalRole, RecipientUnresolved, RecipientUnreadable, RecipientExternal, AccessRefused,
            AccessUnverified, OwnerReadMissing, OutboxWriteFailed, GroupMissing, GroupIneligible, GroupEmpty, GroupUnreadable, GroupTooLarge,
            GroupUnconfigured, GroupMemberIneligible, GroupMemberDuplicate, GroupNoneDelivered,
        ];

        // ── Task 407c: notice groups. The six fallback codes are logged and counted; the intent then ends as its fallback recipient does. ──

        /// <summary>The notice group's team does not exist: the notice falls back to Assigned Paralegal 1 (logged and counted).</summary>
        public const string GroupMissing = "rules.notify.group_missing";

        /// <summary>The team may not be a notice group (a uac-r2 security team, not an Access team, system-managed, holds a role): falls back.</summary>
        public const string GroupIneligible = "rules.notify.group_ineligible";

        /// <summary>The team has no member that is an enabled person: falls back.</summary>
        public const string GroupEmpty = "rules.notify.group_empty";

        /// <summary>The team, its roles or its members could not be read (a fault): retried; on the final delivery it falls back.</summary>
        public const string GroupUnreadable = "rules.notify.group_unreadable";

        /// <summary>The team has more members than the settings cap: never truncated; falls back (owner decision 2026-12-13).</summary>
        public const string GroupTooLarge = "rules.notify.group_too_large";

        /// <summary>The role is a notice team role code the settings map to no group: falls back (owner decision 2026-12-13).</summary>
        public const string GroupUnconfigured = "rules.notify.group_unconfigured";

        /// <summary>One member is not an enabled person (disabled, an application or non-interactive account): that member is dropped.</summary>
        public const string GroupMemberIneligible = "rules.notify.group_member_ineligible";

        /// <summary>One member is also the resolved recipient of another Auto Notify intent of the same rule in the plan: that member is skipped (deduped).</summary>
        public const string GroupMemberDuplicate = "rules.notify.group_member_duplicate";

        /// <summary>No member of the group was delivered or covered by another intent (every member was dropped by a gate).</summary>
        public const string GroupNoneDelivered = "rules.notify.group_none_delivered";
    }

    /// <summary>Task 407c count reasons (<c>notification.recipient_skipped</c>, producer rules-notice): the group was not used and the notice fell back.</summary>
    internal const string ReasonGroupFallback = "notice-group-fallback";

    /// <summary>Task 407c: a member was dropped because it is not an enabled person.</summary>
    internal const string ReasonGroupMemberIneligible = "notice-group-member-ineligible";

    /// <summary>Task 407c: a member was skipped because another intent of the same rule already notifies that person.</summary>
    internal const string ReasonGroupMemberDuplicate = "notice-group-duplicate";

    /// <summary>
    /// The count reason of a recipient dropped before a systemuser was known (the role's contact did not resolve, or the role is not mapped):
    /// the same tag values as #4240's assignee reasons, so the two producers' drops read alike in one query (task 407a notes, "Follow-ups").
    /// </summary>
    internal const string ReasonRecipientUnresolved = "assignee-unresolved";

    /// <summary>The count reason of a recipient dropped because a read failed before a systemuser was known (fail closed).</summary>
    internal const string ReasonRecipientUnreadable = "assignee-unreadable";

    private const int NameMaxLength = 200;
    private const string Producer = NotificationOwnerRefusal.ProducerRulesNotice;

    private readonly IGenericEntityService _dataverse;
    private readonly ContactUserRepresentation _people;
    private readonly ISystemUserIdentityResolver _identities;
    private readonly IServiceScopeFactory _scopes;
    private readonly OutboxService _outbox;
    private readonly SignalRDeliveryService _delivery;
    private readonly ILogger<NotifyHandler> _logger;
    private readonly GateSettings _settings;
    private readonly IConfiguration _configuration;

    public NotifyHandler(
        IGenericEntityService dataverse,
        ContactUserRepresentation people,
        ISystemUserIdentityResolver identities,
        IServiceScopeFactory scopes,
        OutboxService outbox,
        SignalRDeliveryService delivery,
        ILogger<NotifyHandler> logger,
        GateSettings settings,
        IConfiguration configuration)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _people = people ?? throw new ArgumentNullException(nameof(people));
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _delivery = delivery ?? throw new ArgumentNullException(nameof(delivery));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public IntentKind Kind => IntentKind.Notify;

    /// <inheritdoc />
    public bool CanDraft => false;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = Intent(context);
        var name = $"Notify: {intent.RecipientRole} ({intent.Rule.RuleKey})";
        return new Dictionary<string, object?>(StringComparer.Ordinal) { [PlanExecutor.NameColumn] = name.Length > NameMaxLength ? name[..NameMaxLength] : name };
    }

    /// <inheritdoc />
    public async Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = Intent(context);
        var sourceActionId = context.Request.ActionEventId;
        var finalDelivery = context.Request.FinalDelivery;
        if (sourceActionId == Guid.Empty)
        {
            NotificationOwnerTelemetry.RecordRecipientSkipped(Producer, ReasonRecipientUnresolved);
            return Refuse(Codes.NoSourceAction, intent, sourceActionId, null);
        }

        // Task 407c: a team role code the settings map to a notice group (never a person role code: those keep their contact column). A
        // closed notice team role code the settings map to no group falls back (owner decision 2026-12-13), coded and counted.
        if (!TaskAssigneeRoles.TryColumnOf(intent.RecipientRole, out _))
        {
            if (_settings.NoticeGroups.TryTeamOf(intent.RecipientRole, out var teamId))
                return await ApplyGroupAsync(context, intent, sourceActionId, teamId, finalDelivery, ct).ConfigureAwait(false);
            if (ContentEnumNames.TryParse<RuleNoticeTeamRole>(intent.RecipientRole, out _))
                return await ApplyUnconfiguredAsync(context, intent, sourceActionId, finalDelivery, ct).ConfigureAwait(false);
        }

        // 1) Resolve: the role's one enabled person, through the closed map and ContactUserRepresentation only.
        var recipient = await NotifyRecipients.ResolveAsync(_dataverse, _people, sourceActionId, intent.RecipientRole, _logger, ct).ConfigureAwait(false);
        if (recipient is not { Status: NotifyRecipientStatus.Resolved, SystemUserId: { } user, Record: { } record })
            return Unresolved(intent, sourceActionId, recipient, finalDelivery);

        return await DeliverAsync(context, intent, sourceActionId, user, record, finalDelivery, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 407c: a notice to a NOTICE GROUP (<see cref="NoticeGroups"/>). The record the notice names is read as for any role (the source
    /// Action's core record, else the source Action), then the group: a group that is missing, ineligible, empty or larger than the settings
    /// cap (never truncated), or unreadable on the final delivery, falls back to <see cref="NoticeGroups.FallbackRole"/> (coded and counted,
    /// never silent; owner decisions 2026-12-13); unreadable before the final delivery is a fault the run retries. Each member then passes
    /// <see cref="DeliverAsync"/>, the same gates as any recipient, in systemuserid order, after two member drops of its own: not an enabled
    /// person (coded, counted), and already notified by another Auto Notify intent of the same rule in this plan (a person intent, or an
    /// earlier group intent: <see cref="CoveredByOtherIntentsAsync"/>; deduped, coded, counted).
    /// A member's transient fault propagates (the run is retried; members already delivered are found by the delivered-row lookup).
    /// Done when at least one member was delivered or covered by another intent; otherwise <see cref="Codes.GroupNoneDelivered"/>.
    /// </summary>
    /// <remarks>uac-r2 407c pass 1 K2: every drop this intent counts (the fallback, a member not an enabled person, a duplicate, a
    /// member's refusal) is held in <see cref="PendingCounts"/> and counted only when the intent SETTLES on this delivery (Done or Refused).
    /// An attempt that throws for a retry counts nothing, so a member fault no longer recounts the drops before it; the delivery that
    /// settles the intent (at the latest the final one) counts each once.</remarks>
    private async Task<OutcomeApplyResult> ApplyGroupAsync(
        OutcomeContext context, NotifyIntent intent, Guid sourceActionId, Guid teamId, bool finalDelivery, CancellationToken ct)
    {
        var pending = new PendingCounts();
        var result = await ApplyGroupCoreAsync(context, intent, sourceActionId, teamId, finalDelivery, pending, ct).ConfigureAwait(false);
        pending.Flush();
        return result;
    }

    private async Task<OutcomeApplyResult> ApplyGroupCoreAsync(
        OutcomeContext context, NotifyIntent intent, Guid sourceActionId, Guid teamId, bool finalDelivery, PendingCounts pending, CancellationToken ct)
    {
        (string Table, Guid Id)? recordRef;
        try
        {
            (_, _, recordRef) = await EngineEventCreator.ReadRoleRecordAsync(
                _dataverse, sourceActionId, [TaskAssigneeRoles.ColumnByRole[NoticeGroups.FallbackRole]], _logger, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unresolved(intent, sourceActionId, new NotifyRecipient(NotifyRecipientStatus.Unreadable, null, null, null, NotifyRecipients.Outcomes.ParentUnreadable, ex), finalDelivery, pending);
        }

        if (recordRef is not { } record)
            return Unresolved(intent, sourceActionId, new NotifyRecipient(NotifyRecipientStatus.Unreadable, null, null, null, NotifyRecipients.Outcomes.ParentUnreadable), finalDelivery, pending);

        var group = await NoticeGroups.ResolveAsync(_dataverse, _configuration, teamId, _settings.NoticeGroups.MaxMembers, ct).ConfigureAwait(false);
        switch (group.Status)
        {
            case NoticeGroupStatus.Unreadable when !finalDelivery:
                _logger.LogWarning(
                    "[{Producer}] notice not written ({Code}, {Outcome}): notice group {TeamId} could not be read ({ExceptionType}); the run is retried (rule {RuleKey}).",
                    Producer, Codes.GroupUnreadable, group.Outcome, teamId, group.Fault?.GetType().Name ?? "none", intent.Rule.RuleKey);
                throw new NotifyTransientFaultException(Codes.GroupUnreadable, group.Fault);
            case NoticeGroupStatus.Unreadable:
                return await FallBackAsync(context, intent, sourceActionId, teamId, Codes.GroupUnreadable, group.Outcome, group.Fault, finalDelivery, pending, ct).ConfigureAwait(false);
            case NoticeGroupStatus.Missing:
                return await FallBackAsync(context, intent, sourceActionId, teamId, Codes.GroupMissing, group.Outcome, null, finalDelivery, pending, ct).ConfigureAwait(false);
            case NoticeGroupStatus.Ineligible:
                return await FallBackAsync(context, intent, sourceActionId, teamId, Codes.GroupIneligible, group.Outcome, null, finalDelivery, pending, ct).ConfigureAwait(false);
            case NoticeGroupStatus.Empty:
                return await FallBackAsync(context, intent, sourceActionId, teamId, Codes.GroupEmpty, group.Outcome, null, finalDelivery, pending, ct).ConfigureAwait(false);
            case NoticeGroupStatus.TooLarge:
                // Owner decision 2026-12-13: over the settings cap falls back (never a truncated list).
                return await FallBackAsync(context, intent, sourceActionId, teamId, Codes.GroupTooLarge, group.Outcome, null, finalDelivery, pending, ct).ConfigureAwait(false);
            case NoticeGroupStatus.Resolved:
                break;
            default:
                throw new InvalidOperationException($"Unknown notice group status {group.Status}.");
        }

        var covered = await CoveredByOtherIntentsAsync(context, intent, sourceActionId, ct).ConfigureAwait(false);
        var reached = false;
        foreach (var member in group.Members)
        {
            if (!member.IsEnabledPerson)
            {
                _logger.LogInformation(
                    "[{Producer}] notice not written ({Code}): member {RecipientId} of notice group {TeamId} is not an enabled person (rule {RuleKey}).",
                    Producer, Codes.GroupMemberIneligible, member.SystemUserId, teamId, intent.Rule.RuleKey);
                pending.Skipped(ReasonGroupMemberIneligible);
                continue;
            }

            if (covered.Contains(member.SystemUserId))
            {
                LogDuplicate(member.SystemUserId, teamId, intent, pending);
                reached = true;
                continue;
            }

            var result = await DeliverAsync(context, intent, sourceActionId, member.SystemUserId, record, finalDelivery, ct, pending).ConfigureAwait(false);
            reached |= result == OutcomeApplyResult.Done;
        }

        return reached ? OutcomeApplyResult.Done : Refuse(Codes.GroupNoneDelivered, intent, sourceActionId, null);
    }

    /// <summary>
    /// Task 407c (owner decision 2026-12-13): a closed notice team role code the settings map to no group falls back as a group that cannot be
    /// used does (<see cref="Codes.GroupUnconfigured"/>, counted as <see cref="ReasonGroupFallback"/> when the intent settles; no team read).
    /// </summary>
    private async Task<OutcomeApplyResult> ApplyUnconfiguredAsync(
        OutcomeContext context, NotifyIntent intent, Guid sourceActionId, bool finalDelivery, CancellationToken ct)
    {
        var pending = new PendingCounts();
        var result = await FallBackAsync(
            context, intent, sourceActionId, Guid.Empty, Codes.GroupUnconfigured, NoticeGroups.Outcomes.Unconfigured, null, finalDelivery, pending, ct).ConfigureAwait(false);
        pending.Flush();
        return result;
    }

    /// <summary>
    /// Task 407c: the group was not used (<paramref name="code"/>, logged and counted as <see cref="ReasonGroupFallback"/>), so the notice goes
    /// to the one person <see cref="NoticeGroups.FallbackRole"/> names, through the same resolution and the same gates as a person role
    /// (a fault there is retried as in 407a). A fallback person another Auto Notify intent of the rule already notifies is deduped.
    /// </summary>
    private async Task<OutcomeApplyResult> FallBackAsync(
        OutcomeContext context, NotifyIntent intent, Guid sourceActionId, Guid teamId, string code, string? outcome, Exception? fault,
        bool finalDelivery, PendingCounts pending, CancellationToken ct)
    {
        _logger.LogWarning(
            "[{Producer}] notice group not used ({Code}, {Outcome}): group {TeamId} ({ExceptionType}); falling back to {FallbackRole} (rule {RuleKey}).",
            Producer, code, outcome, teamId, fault?.GetType().Name ?? "none", NoticeGroups.FallbackRole, intent.Rule.RuleKey);
        pending.Skipped(ReasonGroupFallback);

        var recipient = await NotifyRecipients.ResolveAsync(_dataverse, _people, sourceActionId, NoticeGroups.FallbackRole, _logger, ct).ConfigureAwait(false);
        if (recipient is not { Status: NotifyRecipientStatus.Resolved, SystemUserId: { } user, Record: { } record })
            return Unresolved(intent, sourceActionId, recipient, finalDelivery, pending);

        var covered = await CoveredByOtherIntentsAsync(context, intent, sourceActionId, ct).ConfigureAwait(false);
        if (covered.Contains(user))
        {
            LogDuplicate(user, teamId, intent, pending);
            return OutcomeApplyResult.Done;
        }

        return await DeliverAsync(context, intent, sourceActionId, user, record, finalDelivery, ct, pending).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 407c dedupe: the people the OTHER Notify intents of the same rule in this plan notify at an effective Auto gate (so they are
    /// delivered in this run, not held): (1) through a person role (the closed map, not the external role), resolved through the same
    /// <see cref="NotifyRecipients.ResolveAsync"/>; (2) owner decision 2026-12-13, a member in two of one rule's groups gets one notice:
    /// through an EARLIER notice team intent (ordinal <see cref="PlanIntent.IntentId"/> order, so exactly one of two group intents delivers a
    /// shared member), whose recipients are its group's enabled members, or its fallback person when that group cannot be used or is not
    /// configured. A role that does not resolve, or a group or role whose read faults, covers nobody: the member is then notified here too
    /// (a possible second notice is preferred to a lost one). Never throws but for cancellation.
    /// <para>uac-r2 PR fix, the limit of that rule: "a second notice rather than a lost one" holds only when THIS prediction read faults. The
    /// prediction cannot see the other intent's own timing-dependent gates. When the other intent then drops a covered person itself, this
    /// intent has already skipped them as <see cref="Codes.GroupMemberDuplicate"/>, and that person gets no notice from either intent. Such
    /// drops: a final-delivery outbox fault, an identity read fault, an access check that cannot be answered, a group fault that turns into its
    /// fallback, or a member added after it settled. The drop is not silent: the other intent codes and counts it on its own delivery.</para>
    /// </summary>
    private async Task<IReadOnlySet<Guid>> CoveredByOtherIntentsAsync(OutcomeContext context, NotifyIntent intent, Guid sourceActionId, CancellationToken ct)
    {
        var covered = new HashSet<Guid>();
        foreach (var other in context.Request.Plan.Intents.OfType<NotifyIntent>())
        {
            if (string.Equals(other.IntentId, intent.IntentId, StringComparison.Ordinal)
                || !string.Equals(other.Rule.RuleKey, intent.Rule.RuleKey, StringComparison.Ordinal)
                || string.Equals(other.RecipientRole, NotifyRecipients.ExternalRoleCode, StringComparison.Ordinal)
                || GatePolicy.Effective(other, _settings) != ContentGate.Auto)
            {
                continue;
            }

            if (TaskAssigneeRoles.TryColumnOf(other.RecipientRole, out _))
            {
                var resolved = await NotifyRecipients.ResolveAsync(_dataverse, _people, sourceActionId, other.RecipientRole, _logger, ct).ConfigureAwait(false);
                if (resolved is { Status: NotifyRecipientStatus.Resolved, SystemUserId: { } user })
                    covered.Add(user);
            }
            else if (string.CompareOrdinal(other.IntentId, intent.IntentId) < 0
                     && (_settings.NoticeGroups.TryTeamOf(other.RecipientRole, out _) || ContentEnumNames.TryParse<RuleNoticeTeamRole>(other.RecipientRole, out _)))
            {
                await AddGroupRecipientsAsync(covered, other.RecipientRole, sourceActionId, ct).ConfigureAwait(false);
            }
        }

        return covered;
    }

    /// <summary>
    /// The people an earlier notice team intent notifies (see <see cref="CoveredByOtherIntentsAsync"/>): its group's enabled members when the
    /// group resolves; its fallback person when the group is missing, ineligible, empty, too large or not configured; nobody when the group
    /// read faults.
    /// </summary>
    private async Task AddGroupRecipientsAsync(HashSet<Guid> covered, string role, Guid sourceActionId, CancellationToken ct)
    {
        if (_settings.NoticeGroups.TryTeamOf(role, out var teamId))
        {
            var group = await NoticeGroups.ResolveAsync(_dataverse, _configuration, teamId, _settings.NoticeGroups.MaxMembers, ct).ConfigureAwait(false);
            if (group.Status == NoticeGroupStatus.Unreadable)
                return;
            if (group.Status == NoticeGroupStatus.Resolved)
            {
                covered.UnionWith(group.Members.Where(m => m.IsEnabledPerson).Select(m => m.SystemUserId));
                return;
            }
        }

        var fallback = await NotifyRecipients.ResolveAsync(_dataverse, _people, sourceActionId, NoticeGroups.FallbackRole, _logger, ct).ConfigureAwait(false);
        if (fallback is { Status: NotifyRecipientStatus.Resolved, SystemUserId: { } user })
            covered.Add(user);
    }

    private void LogDuplicate(Guid user, Guid teamId, NotifyIntent intent, PendingCounts pending)
    {
        _logger.LogInformation(
            "[{Producer}] notice not written ({Code}): {RecipientId} (notice group {TeamId}) is notified by another intent of rule {RuleKey}.",
            Producer, Codes.GroupMemberDuplicate, user, teamId, intent.Rule.RuleKey);
        pending.Skipped(ReasonGroupMemberDuplicate);
    }

    /// <summary>
    /// uac-r2 407c pass 1 K2: the drops one notice group intent counts on this delivery, counted only by <see cref="Flush"/>, which
    /// <see cref="ApplyGroupAsync"/> calls when the intent settles. An attempt that throws for a retry never flushes, so its drops are not
    /// counted twice.
    /// </summary>
    private sealed class PendingCounts
    {
        private readonly List<(bool OwnerRefused, string Reason)> _counts = [];

        public void Skipped(string reason) => _counts.Add((false, reason));

        public void OwnerRefused(string reason) => _counts.Add((true, reason));

        public void Flush()
        {
            foreach (var (ownerRefused, reason) in _counts)
            {
                if (ownerRefused)
                    NotificationOwnerTelemetry.RecordOwnerRefused(Producer, reason);
                else
                    NotificationOwnerTelemetry.RecordRecipientSkipped(Producer, reason);
            }

            _counts.Clear();
        }
    }

    /// <summary>
    /// The per-recipient pipeline after resolve (407a, unchanged for a person role; task 407c runs every notice group member and the
    /// fallback through it): the delivered-row lookup, the external skip, the access check on <paramref name="record"/>, the outbox row under
    /// <see cref="OutboxRowIdFor"/>(intent, <paramref name="user"/>), then the ping.
    /// </summary>
    private async Task<OutcomeApplyResult> DeliverAsync(
        OutcomeContext context, NotifyIntent intent, Guid sourceActionId, Guid user, (string Table, Guid Id) record, bool finalDelivery, CancellationToken ct,
        PendingCounts? pending = null)
    {
        // 1b) Already delivered (uac-r2 pass 1): a retry skips a recipient whose row exists, before any re-judging. Only ever a skip.
        var rowId = OutboxRowIdFor(intent.IntentId, user);
        if (await AlreadyDeliveredAsync(rowId, user, context, intent, ct).ConfigureAwait(false))
            return OutcomeApplyResult.Done;

        // 2) External skip: no notices to external users this release; a read that throws counts as external.
        if (await NotificationOwnerRefusal.IsExternalOrUnresolvableAsync(_identities, _logger, Producer, user, ct).ConfigureAwait(false))
        {
            NotificationOwnerRefusal.ReportRecipientSkipped(
                _logger, Producer, user, NotificationKind.RulesNotice, NotificationOwnerRefusal.ExternalRecipientCode,
                NotificationOwnerTelemetry.ReasonExternalRecipient, count: pending is null);
            pending?.Skipped(NotificationOwnerTelemetry.ReasonExternalRecipient);
            return Refuse(Codes.RecipientExternal, intent, sourceActionId, user);
        }

        // 3) The recipient access check on the record the notice names, asked now (uac-r2 P2): only Allowed delivers.
        using (var lease = new NotificationRecipientAccessLease(_scopes))
        {
            var access = await NotificationOwnerRefusal.CheckRecipientAccessAsync(lease, _logger, Producer, user, record.Table, record.Id, ct)
                .ConfigureAwait(false);
            if (access != NotificationRecipientDecision.Allowed)
            {
                if (access != NotificationRecipientDecision.Refused && !finalDelivery)
                {
                    // Could not be checked: a fault, not an answer. The run is retried; the drop is counted once, on the final delivery.
                    _logger.LogWarning(
                        "[{Producer}] notice not written ({Code}): the recipient access check for {RecipientId} could not be made; the run is retried (rule {RuleKey}).",
                        Producer, NotificationOwnerRefusal.AccessUnverifiedCode, user, intent.Rule.RuleKey);
                    throw new NotifyTransientFaultException(Codes.AccessUnverified);
                }

                var refused = NotificationOwnerRefusal.ReportAccessWithheld(_logger, Producer, user, NotificationKind.RulesNotice, access, count: pending is null);
                pending?.Skipped(refused ? NotificationOwnerTelemetry.ReasonAccessRefused : NotificationOwnerTelemetry.ReasonAccessUnverified);
                return Refuse(refused ? Codes.AccessRefused : Codes.AccessUnverified, intent, sourceActionId, user);
            }
        }

        // 4) The outbox row FIRST, under the deterministic id of (intent, recipient).
        var envelope = new RulesNoticeEnvelope
        {
            Kind = NotificationKind.RulesNotice,
            RegardingRecordId = record.Id.ToString("D"),
            RegardingRecordType = record.Table,
            RuleKey = intent.Rule.RuleKey,
            OutcomeKind = RulesNoticeEnvelope.NotifyOutcomeKind,
        }.Validate();
        try
        {
            await _outbox.WriteAsync(
                user, NotificationKind.RulesNotice, envelope,
                regardingRecordId: envelope.RegardingRecordId, regardingRecordType: envelope.RegardingRecordType,
                expiresAt: null, rowId: rowId, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (OutboxService.IsDuplicateRow(ex))
        {
            // A delivery of this run already wrote this recipient's row (the claim admits only this run): delivered, so no second ping.
            _logger.LogInformation(
                "[{Producer}] notice already delivered: outbox row {OutboxRowId} for recipient {RecipientId} exists (run {RunId}, rule {RuleKey}).",
                Producer, rowId, user, context.Request.RunId, intent.Rule.RuleKey);
            return OutcomeApplyResult.Done;
        }
        catch (Exception ex) when (NotificationOwnerRefusal.IsOwnerReadRefusal(ex))
        {
            NotificationOwnerRefusal.ReportOwnerReadMissing(_logger, Producer, user, NotificationKind.RulesNotice, ex, count: pending is null);
            pending?.OwnerRefused(NotificationOwnerTelemetry.ReasonOwnerReadMissing);
            return Refuse(Codes.OwnerReadMissing, intent, sourceActionId, user);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (!finalDelivery)
            {
                // A fault, not an answer: the run is retried. The row id is deterministic, so a retry that finds the row written (a create
                // that succeeded but whose answer was lost) reads the duplicate as delivered. Counted once, on the final delivery.
                _logger.LogWarning(
                    "[{Producer}] notice not written ({Code}): the {Kind} outbox write for recipient {RecipientId} failed ({ExceptionType}); the run is retried (rule {RuleKey}).",
                    Producer, NotificationOwnerRefusal.OutboxWriteFailedCode, NotificationKind.RulesNotice, user, ex.GetType().Name, intent.Rule.RuleKey);
                throw new NotifyTransientFaultException(Codes.OutboxWriteFailed, ex);
            }

            NotificationOwnerRefusal.ReportOutboxWriteFailed(_logger, Producer, user, NotificationKind.RulesNotice, ex, count: pending is null);
            pending?.Skipped(NotificationOwnerTelemetry.ReasonOutboxWriteFailed);
            return Refuse(Codes.OutboxWriteFailed, intent, sourceActionId, user);
        }

        // 5) The ping, AFTER the row (best-effort: SignalRDeliveryService swallows its own faults; the row and the poll carry the truth).
        await _delivery.PingUserAsync(rowId, user, NotificationKind.RulesNotice, ct).ConfigureAwait(false);
        return OutcomeApplyResult.Done;
    }

    /// <summary>
    /// True when this recipient's row for this intent is already in the outbox (an earlier delivery of this run wrote it). Only ever a SKIP: a
    /// row found means delivered; not found, or a read that faults, answers false and the caller takes the full path. A fault never skips and
    /// never throws (ids and exception type only are logged); only the caller's cancellation propagates.
    /// </summary>
    private async Task<bool> AlreadyDeliveredAsync(Guid rowId, Guid user, OutcomeContext context, NotifyIntent intent, CancellationToken ct)
    {
        try
        {
            if (!await _outbox.ExistsAsync(rowId, user, ct).ConfigureAwait(false))
                return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "[{Producer}] notice delivery lookup failed for outbox row {OutboxRowId} recipient {RecipientId} ({ExceptionType}); taking the full path (rule {RuleKey}).",
                Producer, rowId, user, ex.GetType().Name, intent.Rule.RuleKey);
            return false;
        }

        _logger.LogInformation(
            "[{Producer}] notice already delivered: outbox row {OutboxRowId} for recipient {RecipientId} exists (run {RunId}, rule {RuleKey}); no recheck, no ping.",
            Producer, rowId, user, context.Request.RunId, intent.Rule.RuleKey);
        return true;
    }

    /// <summary>
    /// Nothing to undo: the executor calls this only after a refusal, and every refusal here is decided before the outbox row is written (a
    /// written row is <see cref="OutcomeApplyResult.Done"/>). The executor then releases the claim.
    /// </summary>
    public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// The deterministic outbox row id of one notice: a name-based Guid (SHA-256, version 5 bits, RFC 4122 variant) over the intent key AND the
    /// recipient, built like <c>RunRecorder.RunIdFor</c>. Two recipients of one intent get two ids; a retry of one gets the same id.
    /// </summary>
    internal static Guid OutboxRowIdFor(string intentKey, Guid recipientSystemUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(intentKey);
        if (recipientSystemUserId == Guid.Empty)
            throw new ArgumentException("The recipient is required.", nameof(recipientSystemUserId));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"rules-notice|{intentKey}|{recipientSystemUserId:N}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    private OutcomeApplyResult Unresolved(NotifyIntent intent, Guid sourceActionId, NotifyRecipient recipient, bool finalDelivery, PendingCounts? pending = null)
    {
        var (code, reason, level) = recipient.Status switch
        {
            NotifyRecipientStatus.RoleNotInMap => (Codes.RoleNotInMap, ReasonRecipientUnresolved, LogLevel.Warning),
            NotifyRecipientStatus.ExternalRole => (Codes.ExternalRole, NotificationOwnerTelemetry.ReasonExternalRecipient, LogLevel.Information),
            // Unreadable is a fault (retried below, dropped only on the final delivery); BindingColumnMissing is a settled answer (dropped on any delivery).
            NotifyRecipientStatus.Unreadable or NotifyRecipientStatus.BindingColumnMissing => (Codes.RecipientUnreadable, ReasonRecipientUnreadable, LogLevel.Warning),
            _ => (Codes.RecipientUnresolved, ReasonRecipientUnresolved, LogLevel.Information),
        };

        // A read that failed is a fault, not an answer: the run is retried, and the drop is counted once, on the final delivery.
        var retry = recipient.Status == NotifyRecipientStatus.Unreadable && !finalDelivery;

        // Ids and codes only: the role code is a content code (truncated), never a name, an email or record text.
        _logger.Log(
            level,
            "[{Producer}] notice not written ({Code}, {Outcome}): sourceAction={ActionId} role={Role} contact={ContactId} record={Table}({RecordId}) rule={RuleKey} ({ExceptionType}){Disposition}.",
            Producer, code, recipient.Outcome, sourceActionId, Truncate(intent.RecipientRole), recipient.ContactId, recipient.Record?.Table,
            recipient.Record?.Id, intent.Rule.RuleKey, recipient.Fault?.GetType().Name ?? "none", retry ? "; the run is retried" : string.Empty);
        if (retry)
            throw new NotifyTransientFaultException(code, recipient.Fault);

        if (pending is null)
            NotificationOwnerTelemetry.RecordRecipientSkipped(Producer, reason);
        else
            pending.Skipped(reason);
        return OutcomeApplyResult.Refused(code);
    }

    private OutcomeApplyResult Refuse(string code, NotifyIntent intent, Guid sourceActionId, Guid? recipient)
    {
        // The per-recipient helpers above already logged and counted the gate's own drop; this line ties it to the intent.
        _logger.LogInformation(
            "[{Producer}] Notify intent of rule {RuleKey} delivered nothing ({Code}): sourceAction={ActionId} recipient={RecipientId}.",
            Producer, intent.Rule.RuleKey, code, sourceActionId, recipient);
        return OutcomeApplyResult.Refused(code);
    }

    private static string Truncate(string? code) => code is null ? "(none)" : code.Length <= 64 ? code : code[..64];

    private static NotifyIntent Intent(OutcomeContext context) =>
        context.Intent as NotifyIntent
        ?? throw new InvalidOperationException($"The Notify handler was given a {context.Intent.Kind} intent.");
}

/// <summary>
/// A Notify intent's transient fault (a read that failed, an access check that could not be made, an outbox write that failed): thrown by
/// <see cref="NotifyHandler"/> so the executor treats it as a handler fault, releases the intent's claim and fails the run for the job to
/// retry (task 407a, uac-r2 rulings 2026-12-13). Carries the stable code and, for the log's benefit, the exception behind it; never a message
/// (the executor logs the type only, ADR-015).
/// </summary>
internal sealed class NotifyTransientFaultException : Exception
{
    public NotifyTransientFaultException(string code, Exception? inner = null)
        : base(code, inner) => Code = code;

    /// <summary>The <see cref="NotifyHandler.Codes"/> value the intent ends with if the retries run out.</summary>
    public string Code { get; }
}
