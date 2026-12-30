using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// The comms Responsive-Intelligence action orchestrator (spec FR-13). When task 041's policy gate
/// AUTHORIZES an assessed communication, this executes the configured RI action end-to-end by CONVERGING
/// four already-built seams — it builds NO new infrastructure, only composes existing ones in the correct
/// order:
/// <list type="number">
///   <item>the Layer-A action seam (task 031 <see cref="IActionSeam"/>, ADR-013) creates the domain
///     record (a follow-up <c>task</c>) — never a direct Dataverse write;</item>
///   <item>the Layer-B outbox (task 012 <see cref="OutboxService"/>) durably records a
///     <c>kind=communication-assessed</c> row FIRST;</item>
///   <item>the Layer-C delivery leg (task 020 <see cref="SignalRDeliveryService"/>) best-effort pings
///     AFTER the outbox write (outbox-before-ping, ADR-041/043);</item>
///   <item>the ONE platform appnotification writer (<see cref="NotificationService.CreateNotificationAsync"/>)
///     mirrors the action so it surfaces in Daily Briefing (spec Success Criterion 2).</item>
/// </list>
/// </summary>
/// <remarks>
/// <para>
/// <b>Called ONLY on authorize.</b> <see cref="RuleGatedAssessedConsumer"/> runs the task-041 gate and
/// invokes this service exclusively inside its <c>if (decision.Authorize)</c> branch. A DENY short-circuits
/// upstream — no seam call, no outbox row, no ping, no appnotification occur for a denied assessment
/// (spec constraint / acceptance criterion). This service additionally re-checks
/// <see cref="CommunicationRuleDecision.Authorize"/> defensively and returns immediately if false.
/// </para>
/// <para>
/// <b>Recipients (#4240, owner decision 2026-12-13).</b> The notice (outbox row, ping, bell) goes to the union, deduplicated by
/// systemuserid, of (A) the internal people on the message — the SAME candidate set the <c>communication-arrived</c> notice uses
/// (<see cref="CommunicationFanOutTargetingService"/>: junction participants narrowed by the internal-only and private-thread
/// gates), (B) the people assigned to the communication's parent matter, project or work assignment (its
/// <c>sprk_regarding{matter,project,workassignment}</c> lookups; the assignee contact columns
/// <see cref="AssigneeColumns"/>) — only when the thread is confirmed Open, since a private message's subject goes only to its
/// participants — each contact mapped to a systemuser ONLY through <see cref="ContactUserRepresentation"/>'s
/// stored link and counted only when it represents exactly one enabled user, and (C) the owner when it is a user — on a thread not confirmed Open, only when the owner is also one of (A), otherwise withheld
/// (<see cref="NotificationOwnerRefusal.PrivateThreadCode"/>, ids only, one count). Before,
/// the notice went to <c>ownerid</c> alone; communications are team-owned (D-11), so in practice nobody was notified. Every
/// candidate then passes, in this order, the #4177 gates: external skip, the recipient access check ON THE COMMUNICATION
/// (never the parent: being assigned to the matter must not by itself put a Secure or Restricted communication's subject in a
/// bell), the outbox row, the ping, the bell. One recipient's failure never stops the rest. The follow-up task is ONE task,
/// as before.
/// </para>
/// <para>
/// <b>Seam action = a <c>task</c>, mirror = the appnotification.</b> The domain action is created via
/// <see cref="IActionSeam.CreateTaskAsync"/> (a distinct record from the appnotification), and the visibility
/// mirror via <see cref="NotificationService.CreateNotificationAsync"/> — the ONE appnotification writer
/// platform-wide. Choosing the task (not the seam's <see cref="IActionSeam.CreateNotificationAsync"/>) for the
/// domain action keeps the two writes distinct and avoids a second appnotification write path.
/// </para>
/// <para>
/// <b>Non-fatal + spine-is-dumb-transport.</b> The whole execution is wrapped so any failure (re-read, seam,
/// outbox, ping, mirror) is logged and swallowed — it NEVER propagates to the enrichment persist path that
/// triggered the assessment (NFR-05), mirroring <see cref="CommunicationArrivedProducer"/>. The outbox envelope
/// carries IDENTIFIERS + minimal display metadata + <c>regardingRecordId</c> ONLY — no body, no privileged
/// content, no pre-authorized action token (NFR-02/NFR-03).
/// </para>
/// <para>
/// <b>Placement Justification (root §10 / §11).</b> New component — nothing else executes the comms-RI action
/// path at the authorize point. It cannot extend <see cref="RuleGatedAssessedConsumer"/> (that type is the gate
/// consumer; keeping the multi-seam execution in a dedicated collaborator keeps the consumer a thin decide-then-
/// delegate). Cost-of-doing-nothing: an authorized assessment produces no observable outcome (no record, no
/// Daily-Briefing notification) — spec Success Criterion 2 fails. It lives in <c>Services/Communication/</c>
/// beside the gate + the arrived producer, depends "up" into the Notifications spine infra + the ADR-013
/// <see cref="IActionSeam"/> facade (never AI-internal types — ADR-013 clean), and adds ZERO new access logic and
/// ZERO new Dataverse write path (the seam + <see cref="NotificationService"/> are the only writers). Concrete
/// singleton (ADR-010) — all deps are singletons.
/// </para>
/// <para>
/// <b>#4240 component justification (§11).</b> No new type and no new registration: the recipient sources are the existing
/// <see cref="CommunicationFanOutTargetingService"/> (a new constructor dependency, already registered unconditionally) and the
/// existing scoped <see cref="ContactUserRepresentation"/> (resolved from a scope per action, as the access check is); the parent
/// read is one app-only <see cref="IGenericEntityService.RetrieveAsync"/> per parent. Extension over invention: the per-recipient
/// gates are <see cref="NotificationOwnerRefusal"/>'s, unchanged. Cost of doing nothing: a team-owned communication (the normal
/// case, D-11) notifies nobody.
/// </para>
/// </remarks>
public sealed class CommunicationRiActionService
{
    private const string CommunicationEntity = "sprk_communication";

    private const string ThreadEntity = "sprk_communicationthread";
    private const string SystemUserEntity = "systemuser";
    private const string OwnerField = "ownerid";
    private const string IsInternalOnlyField = "sprk_isinternalonly"; // fan-out contract (fail closed when absent)
    private const string CreatedOnField = "createdon";                 // fan-out contract (private-thread point-forward grant)
    private const string ThreadPrivacyStateField = "sprk_privacystate"; // fan-out contract (fail closed when absent)
    private const string ThreadLookupField = "sprk_communicationthread";
    private const string CommunicationTypeField = "sprk_communicationtype";
    private const string RegardingIdField = "sprk_regardingrecordid";
    private const string RegardingTypeField = "sprk_regardingrecordtype";

    /// <summary>
    /// #4240: the parent records whose assignees are recipients, and the communication lookup that names each. The three core
    /// parents that carry the five assignee columns (<see cref="Sprk.Bff.Api.Services.Ai.Membership.MembershipOptions"/>'s registry;
    /// <c>sprk_servicerequest</c> carries only <c>sprk_assignedtointernal</c>, and only on dev so far, so it is not read).
    /// </summary>
    private static readonly (string Table, string Lookup)[] AssigneeParents =
    {
        ("sprk_matter", "sprk_regardingmatter"),
        ("sprk_project", "sprk_regardingproject"),
        ("sprk_workassignment", "sprk_regardingworkassignment"),
    };

    /// <summary>
    /// #4240: the internal assignee contact columns read off each parent (all five exist on sprk_matter, sprk_project and
    /// sprk_workassignment). <c>sprk_assignedtoexternal</c> is never read: no communication notices to external people.
    /// </summary>
    internal static readonly string[] AssigneeColumns =
    {
        "sprk_assignedattorney1", "sprk_assignedattorney2", "sprk_assignedparalegal1", "sprk_assignedparalegal2", "sprk_assignedtointernal",
    };

    /// <summary>
    /// Columns re-read off the assessed <c>sprk_communication</c> row — exactly what the RI action + the
    /// task-013 envelope need (owner, thread grouping, channel label, regarding pointer), the fan-out contract
    /// (<c>sprk_isinternalonly</c>, <c>createdon</c>) and the parent lookups (#4240). Direction comes from the signal.
    /// </summary>
    private static readonly string[] CommunicationColumns =
        new[] { OwnerField, ThreadLookupField, CommunicationTypeField, RegardingIdField, RegardingTypeField, IsInternalOnlyField, CreatedOnField }
            .Concat(AssigneeParents.Select(p => p.Lookup))
            .ToArray();

    private static readonly string[] ThreadColumns = { ThreadPrivacyStateField };

    private readonly IActionSeam _seam;
    private readonly OutboxService _outbox;
    private readonly SignalRDeliveryService _delivery;
    private readonly NotificationService _notifications;
    private readonly IGenericEntityService _entityService;
    private readonly ISystemUserIdentityResolver _identityResolver;
    private readonly CommunicationFanOutTargetingService _targeting;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<CommunicationRiActionService> _logger;
    private readonly TimeProvider _clock;
    private int _bindingColumnMissingWarned; // 0 until the first "binding column missing" Warning (K1: once per process, as a singleton)

    public CommunicationRiActionService(
        IActionSeam seam,
        OutboxService outbox,
        SignalRDeliveryService delivery,
        NotificationService notifications,
        IGenericEntityService entityService,
        ISystemUserIdentityResolver identityResolver,
        CommunicationFanOutTargetingService targeting,
        IServiceScopeFactory scopeFactory,
        ILogger<CommunicationRiActionService> logger,
        TimeProvider? clock = null)
    {
        _seam = seam ?? throw new ArgumentNullException(nameof(seam));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _delivery = delivery ?? throw new ArgumentNullException(nameof(delivery));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _entityService = entityService ?? throw new ArgumentNullException(nameof(entityService));
        _identityResolver = identityResolver ?? throw new ArgumentNullException(nameof(identityResolver));
        _targeting = targeting ?? throw new ArgumentNullException(nameof(targeting));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _clock = clock ?? TimeProvider.System; // optional so direct constructions (seam tests) need not supply one; DI supplies the registered TimeProvider
    }

    /// <summary>
    /// Executes the RI action path for an AUTHORIZED assessed communication: seam record → outbox row →
    /// best-effort ping → appnotification mirror (in that order). Fully non-fatal (NFR-05): never throws.
    /// A non-authorize <paramref name="decision"/> is a defensive no-op (the caller already short-circuits).
    /// </summary>
    /// <param name="signal">The assessed-communication signal (task 040) that the gate authorized.</param>
    /// <param name="decision">The task-041 gate decision — MUST be <see cref="CommunicationRuleDecision.Authorize"/> true.</param>
    /// <param name="ct">Cancellation token from the enrichment path.</param>
    public async Task ExecuteAuthorizedActionsAsync(
        CommunicationAssessedSignal signal,
        CommunicationRuleDecision decision,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(decision);

        // Belt-and-suspenders: DENY produces NO side effect (the caller only calls on authorize; this guards
        // against a future caller wiring it unconditionally).
        if (!decision.Authorize)
        {
            return;
        }

        try
        {
            if (signal.CommunicationId == Guid.Empty)
            {
                return;
            }

            // 1) Re-read the assessed communication for the owner (the task's), thread (envelope grouping),
            //    channel (display label), regarding pointer, and the recipients' sources (#4240). A read failure aborts the whole action
            //    (non-fatal) — better no action than a partial/mis-targeted one.
            Entity communication;
            try
            {
                communication = await _entityService
                    .RetrieveAsync(CommunicationEntity, signal.CommunicationId, CommunicationColumns, ct)
                    .ConfigureAwait(false);
                communication.Id = signal.CommunicationId;
            }
            catch (Exception ex)
            {
                // Exception TYPE only: its message and stack can carry what the fault names.
                _logger.LogWarning(
                    "[comms-ri] could not re-read assessed communication {CommunicationId} ({ExceptionType}); no RI action taken (non-fatal).",
                    signal.CommunicationId, ex.GetType().Name);
                return;
            }

            var ownerRef = communication.GetAttributeValue<EntityReference>(OwnerField);
            if (ownerRef is null || ownerRef.Id == Guid.Empty)
            {
                _logger.LogInformation(
                    "[comms-ri] assessed communication {CommunicationId} has no owner; cannot target an RI action (non-fatal).",
                    signal.CommunicationId);
                return;
            }

            // A communication owned by a team (its record's business-unit team, I-6) names no user on the task: the task takes its
            // owner from its parent. For the notice (#4240) a user owner is one more candidate; a team owner is none.
            var ownerIsUser = string.Equals(ownerRef.LogicalName, SystemUserEntity, StringComparison.OrdinalIgnoreCase);

            var recipientSystemUserId = ownerRef.Id;
            var threadRef = communication.GetAttributeValue<EntityReference>(ThreadLookupField);
            var threadId = threadRef?.Id ?? Guid.Empty;
            var channel = MapChannel(communication.GetAttributeValue<OptionSetValue>(CommunicationTypeField));
            var regardingId = communication.GetAttributeValue<string>(RegardingIdField);
            // 🔴 sprk_regardingrecordtype is a LOOKUP to sprk_recordtype_ref, NOT a string. Reading it as
            // <string> threw InvalidCastException ("Unable to cast EntityReference to System.String"), and
            // because this whole method is wrapped in a swallow-and-log guard (NFR-05), the RI action died
            // silently: no seam task, no outbox row, no ping, no appnotification — and the caller had already
            // logged "AUTHORIZED executing RI action", so the logs read as a success.
            //
            // It could only ever throw when the field was POPULATED, which requires a RESOLVED association,
            // which only reaches this code when the policy gate AUTHORIZES. The gate had never authorized in
            // this environment (no sprk_communicationrule rows existed until 2026-09-29), so the defect was
            // unreachable and therefore undiscovered from task 042 until the first authorize.
            // Found by: App Insights exception at 18:59:21 sharing its timestamp with the AUTHORIZE trace.
            var regardingType = RegardingNameFields.ReadRegardingTypeLabel(communication);

            var subject = BuildActionSubject(signal);

            // 2) Layer-A seam (ADR-013): create the domain RI action (a follow-up task regarding the
            //    communication, owned by the responsible user). A Spaarke task is a sprk_event (event type = Task),
            //    which regards the communication via its typed sprk_regardingcommunication lookup. Never a direct
            //    Dataverse write. Degraded success (TaskId == Guid.Empty) is logged but does not abort below.
            // 🔴 Due dates added 2026-09-29. Before that both were left null, and DailyBriefingCollector's task
            // channels select tasks BY DUE DATE, so no RI task could ever surface in the briefing, however correctly
            // it was written. (Since D-27 those channels read sprk_duedate only; sprk_finalduedate is informational.)
            // The day counts are DECLARED on the
            // matched sprk_communicationrule row (sprk_taskduedays / sprk_taskfinalduedays), falling back
            // to CommsPolicyOptions — the same rule-wins-over-options pattern as the confidence threshold, so
            // an operator retunes the SLA by editing a row rather than shipping code.
            // Task 098: sprk_duedate / sprk_finalduedate are Date Only. The days count from the RECIPIENT's today,
            // in their own Dataverse time zone — the former createdAtUtc.AddDays(n) took the UTC date, so a signal raised
            // after ~20:00 Eastern dated the task a day late (the two ONTOLOGY DEV SEED 005 values hand-corrected in the
            // conversion). UTC midnight of that calendar date is what the SDK stores as the date (probed live).
            // A team owner has no time zone of its own: its task is dated from the UTC date, with no per-user read.
            var (recipientToday, todayFallback) = ownerIsUser
                ? await DataverseUserTimeZone.TodayForUserAsync(
                    _entityService, recipientSystemUserId, _clock.GetUtcNow(), ct).ConfigureAwait(false)
                : (DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime), (string?)null);
            if (todayFallback is not null)
            {
                _logger.LogWarning(
                    "[comms-ri] Task due dates count from the UTC date ({Reason}) for communication {CommunicationId}.",
                    todayFallback, signal.CommunicationId);
            }

            var taskResult = await _seam.CreateTaskAsync(
                new CreateTaskRequest
                {
                    Subject = subject,
                    Description = BuildActionDescription(signal, decision),
                    DueDate = recipientToday.AddDays(decision.TaskDueDays).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                    FinalDueDate = recipientToday.AddDays(decision.TaskFinalDueDays).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                    RegardingObjectId = signal.CommunicationId,
                    RegardingObjectType = CommunicationEntity,
                    // A team-owned communication has no user to name: both stay null so the task's owner comes from its parent (the
                    // communication's team, task 146), as before #4177.
                    OwnerId = ownerIsUser ? recipientSystemUserId : null,
                    // Task 152: the task is FOR the recipient the signal was raised for — their linked contact names it.
                    ActingUserId = ownerIsUser ? recipientSystemUserId : null,
                },
                ct).ConfigureAwait(false);

            if (!taskResult.Success || taskResult.TaskId == Guid.Empty)
            {
                _logger.LogWarning(
                    "[comms-ri] Layer-A seam task create returned degraded/failed for communication {CommunicationId} (Success={Success}, Error={Error}); continuing to surface the assessment.",
                    signal.CommunicationId, taskResult.Success, taskResult.Error);
            }

            // #4240: the notice's recipients — the people on the message (A), the people assigned to its parent (B), and a user owner —
            // deduplicated by systemuserid BEFORE the per-recipient gates below.
            var recipients = await ResolveRecipientsAsync(
                communication, ownerIsUser ? ownerRef.Id : null, threadRef, ct).ConfigureAwait(false);

            // 3) Layer-B outbox FIRST (kind=communication-assessed). IDs + minimal display metadata +
            //    regardingRecordId only (NFR-02/03). Must precede the ping (ordering is structural —
            //    PingUserAsync requires the outboxRowId this write returns). Built once: it describes the communication.
            var envelope = BuildEnvelope(signal, threadId, channel, regardingId);
            var description = BuildActionDescription(signal, decision);

            var deliveredCount = 0;
            var refusedCount = 0;
            var externalSkippedCount = 0;
            var accessRefusedCount = 0;
            var accessUnverifiedCount = 0;
            var outboxFailedCount = 0;
            var bellFailedCount = 0;
            // The recipient access check (#1548) is scoped; one scope per action, shared by its recipients (as the arrived producer).
            using var recipientAccess = new NotificationRecipientAccessLease(_scopeFactory);
            foreach (var recipient in recipients)
            {
                // #4177 (review F1), per recipient (#4240): the notice names the communication (its subject is the bell's title), so the
                // recipient must be internal (no communication notices to external users this release; a read that throws counts as
                // external) and able to read THE COMMUNICATION (the bell's check, NotificationRecipientAccess) — never the parent record.
                // Anything but Allowed skips the outbox row, the ping and the bell for this recipient, coded and counted.
                if (await NotificationOwnerRefusal.IsExternalOrUnresolvableAsync(
                    _identityResolver, _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, recipient, ct)
                    .ConfigureAwait(false))
                {
                    NotificationOwnerRefusal.ReportRecipientSkipped(
                        _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, recipient,
                        NotificationKind.CommunicationAssessed, NotificationOwnerRefusal.ExternalRecipientCode,
                        NotificationOwnerTelemetry.ReasonExternalRecipient);
                    externalSkippedCount++;
                    continue;
                }

                var access = await NotificationOwnerRefusal.CheckRecipientAccessAsync(
                    recipientAccess, _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, recipient,
                    CommunicationEntity, signal.CommunicationId, ct).ConfigureAwait(false);
                if (access != NotificationRecipientDecision.Allowed)
                {
                    if (NotificationOwnerRefusal.ReportAccessWithheld(
                            _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, recipient,
                            NotificationKind.CommunicationAssessed, access))
                        accessRefusedCount++;
                    else
                        accessUnverifiedCount++;
                    continue;
                }

                Guid? outboxRowId;
                try
                {
                    outboxRowId = await _outbox.WriteAsync(
                        recipient,
                        NotificationKind.CommunicationAssessed,
                        envelope,
                        regardingRecordId: string.IsNullOrWhiteSpace(regardingId) ? null : regardingId,
                        regardingRecordType: string.IsNullOrWhiteSpace(regardingType) ? null : regardingType,
                        expiresAt: null,
                        cancellationToken: ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (NotificationOwnerRefusal.IsOwnerReadRefusal(ex))
                {
                    // #4177: Dataverse refused the recipient as the row's owner (no Read on the outbox). Coded and counted, not lost
                    // silently. No row, so no ping; the appnotification mirror below does not depend on the row.
                    NotificationOwnerRefusal.ReportOwnerReadMissing(
                        _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, recipient,
                        NotificationKind.CommunicationAssessed, ex);
                    outboxRowId = null;
                    refusedCount++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // #4240: any other write fault is this recipient's, not the action's (as the arrived producer, #4177 review K): coded
                    // (exception TYPE only) and counted; no row, so no ping and no bell for this one; the rest still get theirs.
                    NotificationOwnerRefusal.ReportOutboxWriteFailed(
                        _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, recipient,
                        NotificationKind.CommunicationAssessed, ex);
                    outboxFailedCount++;
                    continue;
                }

                // 4) Layer-C ping AFTER the outbox write. Best-effort: a delivery failure never rolls back the
                //    durable outbox row or the created records (the poll fallback carries the truth).
                if (outboxRowId is { } rowId)
                {
                    deliveredCount++;
                    await _delivery
                        .PingUserAsync(rowId, recipient, NotificationKind.CommunicationAssessed, ct)
                        .ConfigureAwait(false);
                }

                // 5) Appnotification mirror via the ONE platform writer (NotificationService), so the RI action is
                //    visible in Daily Briefing (Success Criterion 2). Explicit call — the narrator does NOT write
                //    appnotification (substrate correction 2026-07-20). A fault is this recipient's alone (#4240).
                try
                {
                    await _notifications.CreateNotificationAsync(
                        userId: recipient,
                        title: subject,
                        body: description,
                        category: "communication",
                        priority: 200000000, // Informational
                        actionUrl: null,
                        regardingId: signal.CommunicationId,
                        aiMetadata: null,
                        cancellationToken: ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // Coded (exception TYPE only) and counted, as an outbox fault is.
                    NotificationOwnerRefusal.ReportBellWriteFailed(
                        _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, recipient,
                        NotificationKind.CommunicationAssessed, ex);
                    bellFailedCount++;
                }
            }

            // Counts only: no recipient ids in the closing line.
            _logger.LogInformation(
                "[comms-ri] executed authorized RI action for communication {CommunicationId} (rule {RuleId}) → task {TaskId}; "
                + "{CandidateCount} candidate(s), {DeliveredCount} outbox row(s) written; {RefusedCount} refused as the outbox row's owner; "
                + "{ExternalSkippedCount} skipped as external; {AccessRefusedCount} refused and {AccessUnverifiedCount} unverified by the "
                + "recipient access check; {OutboxFailedCount} skipped on an outbox write fault; {BellFailedCount} bell fault(s); privilegeFlagged={PrivilegeFlagged}.",
                signal.CommunicationId, decision.MatchedRuleId, taskResult.TaskId, recipients.Count, deliveredCount, refusedCount,
                externalSkippedCount, accessRefusedCount, accessUnverifiedCount, outboxFailedCount, bellFailedCount, decision.PrivilegeFlagged);
        }
        catch (Exception ex)
        {
            // NFR-05: the RI action path is non-fatal — a failure here NEVER fails the enrichment persist that
            // produced the assessment.
            _logger.LogWarning(
                "[comms-ri] RI action path failed (non-fatal) for communication {CommunicationId} ({ExceptionType}).",
                signal.CommunicationId, ex.GetType().Name);
        }
    }

    /// <summary>
    /// #4240: the notice's candidates, deduplicated by systemuserid in a fixed order (a user owner, then A, then B): (A) the people on
    /// the message through <see cref="CommunicationFanOutTargetingService"/> (the arrived notice's set, its external skips coded
    /// under this producer), and (B) <see cref="ParentAssigneeUsersAsync"/> (only when the thread is confirmed Open); a user owner (C) is added when the thread is confirmed Open, or on any other thread only when also in (A). Fail closed: a source that cannot be read contributes
    /// nobody, and the others still do. Every candidate still passes the per-recipient gates.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> ResolveRecipientsAsync(
        Entity communication, Guid? userOwner, EntityReference? threadRef, CancellationToken ct)
    {
        var ordered = new List<Guid>();
        var seen = new HashSet<Guid>();
        void Add(Guid id)
        {
            if (id != Guid.Empty && seen.Add(id))
                ordered.Add(id);
        }

        // (A) The thread's privacy posture, as the arrived producer reads it: a missing thread or a failed read is null, which the
        // fan-out treats as private (fail closed), never over-fans.
        Entity? thread = null;
        if (threadRef is not null && threadRef.Id != Guid.Empty)
        {
            try
            {
                thread = await _entityService.RetrieveAsync(ThreadEntity, threadRef.Id, ThreadColumns, ct).ConfigureAwait(false);
                thread.Id = threadRef.Id;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "[comms-ri] could not read thread {ThreadId} of communication {CommunicationId} ({ExceptionType}); treating it as private (fail closed).",
                    threadRef.Id, communication.Id, ex.GetType().Name);
            }
        }

        var threadConfirmedOpen = CommunicationInternalOnlyFloor.IsConfirmedOpen(thread);

        var participants = new List<Guid>();
        try
        {
            var fanOut = await _targeting.GetEligibleRecipientsAsync(
                communication, thread, ct, NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationKind.CommunicationAssessed)
                .ConfigureAwait(false);
            participants.AddRange(fanOut.Recipients);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "[comms-ri] the participants of communication {CommunicationId} could not be read ({ExceptionType}); none of them is notified (fail closed).",
                communication.Id, ex.GetType().Name);
        }

        // (C) A user owner: on a confirmed-Open thread, always a candidate. On any other thread (Private, unset, unreadable, absent: fail
        // closed) only when the owner is also on the message (in A, after the fan-out's own gates); otherwise withheld, ids only, no
        // access check, row, ping or bell. The owner stays first in the order (as before).
        if (userOwner is { } owner)
        {
            if (threadConfirmedOpen || participants.Contains(owner))
                Add(owner);
            else
                NotificationOwnerRefusal.ReportOwnerWithheldPrivateThread(
                    _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationKind.CommunicationAssessed, communication.Id);
        }

        foreach (var id in participants)
            Add(id);

        // (B) The people assigned to the parent record, only when the thread is confirmed Open: a private message's subject goes
        // only to its participants (the gate that narrows (A)). A Private, unset, unreadable or absent thread is not Open (fail closed).
        foreach (var id in await ParentAssigneeUsersAsync(communication, threadConfirmedOpen, ct).ConfigureAwait(false))
            Add(id);

        return ordered;
    }

    /// <summary>
    /// #4240 (B): the systemusers assigned to the communication's parent matter, project or work assignment. Each parent named by
    /// one of <see cref="AssigneeParents"/>' lookups is read app-only for <see cref="AssigneeColumns"/>; each assignee contact maps to
    /// a systemuser ONLY through <see cref="ContactUserRepresentation"/> (the stored link, or the oid binding the binder confirms —
    /// never a name or an email). A contact counts only when it is active, carries no removal marker, and represents exactly one
    /// enabled person; anything else drops that person with <see cref="NotificationOwnerRefusal.AssigneeUnresolvedCode"/>, ids only,
    /// and one count. A user flagged external is left in here: the per-recipient external gate skips it with the external code.
    /// When the thread is not confirmed Open (<paramref name="threadConfirmedOpen"/> false) nobody is returned and no parent is read:
    /// each parent is withheld with <see cref="NotificationOwnerRefusal.PrivateThreadCode"/>, ids only, and one count.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> ParentAssigneeUsersAsync(Entity communication, bool threadConfirmedOpen, CancellationToken ct)
    {
        // The assignee contacts, each with the parent that named it (for the ids-only diagnostic), deduplicated.
        var contacts = new List<(Guid ContactId, string ParentTable, Guid ParentId)>();
        var seenContacts = new HashSet<Guid>();
        foreach (var (table, lookup) in AssigneeParents)
        {
            if (communication.GetAttributeValue<EntityReference>(lookup) is not { } parentRef || parentRef.Id == Guid.Empty)
                continue;

            if (!threadConfirmedOpen)
            {
                NotificationOwnerRefusal.ReportParentAssigneesWithheld(
                    _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationKind.CommunicationAssessed,
                    communication.Id, table, parentRef.Id);
                continue;
            }

            Entity parent;
            try
            {
                parent = await _entityService.RetrieveAsync(table, parentRef.Id, AssigneeColumns, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                NotificationOwnerRefusal.ReportAssigneeUnresolved(
                    _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, table, parentRef.Id, null,
                    NotificationOwnerRefusal.AssigneeOutcome.ParentUnreadable, ex);
                continue;
            }

            foreach (var column in AssigneeColumns)
            {
                if (parent.GetAttributeValue<EntityReference>(column) is { } contactRef && contactRef.Id != Guid.Empty
                    && seenContacts.Add(contactRef.Id))
                {
                    contacts.Add((contactRef.Id, table, parentRef.Id));
                }
            }
        }

        if (contacts.Count == 0)
            return Array.Empty<Guid>();

        var users = new List<Guid>();
        // ContactUserRepresentation is scoped (ExternalAccessModule); this service is a singleton, so one scope per action.
        using var scope = _scopeFactory.CreateScope();
        ContactUserRepresentation? people = null;
        Exception? resolveFault = null;
        try
        {
            people = scope.ServiceProvider.GetService<ContactUserRepresentation>();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            resolveFault = ex;
        }

        foreach (var (contactId, parentTable, parentId) in contacts)
        {
            var (userId, outcome, fault, bindingColumnMissing) = people is null
                ? (null, NotificationOwnerRefusal.AssigneeOutcome.Unreadable, resolveFault, false)
                : await SingleEnabledUserAsync(people, contactId, ct).ConfigureAwait(false);
            if (userId is { } id)
            {
                users.Add(id);
                continue;
            }

            // An environment without the binding column drops EVERY assignee on EVERY action: that Warning is logged once per process
            // (this service is a singleton, ADR-010); the drop is still counted each time, and its line stays at Debug.
            var repeatedColumnMissing = bindingColumnMissing && Interlocked.Exchange(ref _bindingColumnMissingWarned, 1) == 1;
            NotificationOwnerRefusal.ReportAssigneeUnresolved(
                _logger, NotificationOwnerRefusal.ProducerCommunicationRiAction, parentTable, parentId, contactId, outcome!, fault,
                repeatedColumnMissing ? LogLevel.Debug : null);
        }

        return users;
    }

    /// <summary>
    /// #4240: the ONE enabled person <paramref name="contactId"/> represents (<see cref="ContactUserRepresentation"/>), or why not.
    /// <c>rootIsRestricted: false</c> so a flagged-external user is not hidden here: the per-recipient external gate skips it, coded
    /// as external. A missing binding column fails closed (the removal marker cannot be read). Never throws but for cancellation.
    /// </summary>
    private static async Task<(Guid? UserId, string? Outcome, Exception? Fault, bool BindingColumnMissing)> SingleEnabledUserAsync(
        ContactUserRepresentation people, Guid contactId, CancellationToken ct)
    {
        ContactRepresentation representation;
        try
        {
            representation = await people.ResolveAsync(
                contactId, rootIsRestricted: false, BindingColumnMissingPolicy.FailClosed, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, NotificationOwnerRefusal.AssigneeOutcome.Unreadable, ex, false);
        }

        switch (representation.Status)
        {
            case ContactRepresentationStatus.Read when representation.Contact is { IsRemoved: true }:
                return (null, NotificationOwnerRefusal.AssigneeOutcome.ContactRemoved, null, false);
            case ContactRepresentationStatus.Read:
                break;
            case ContactRepresentationStatus.NotFound:
            case ContactRepresentationStatus.Inactive:
                return (null, NotificationOwnerRefusal.AssigneeOutcome.ContactInactive, null, false);
            case ContactRepresentationStatus.ColumnMissing:
                // The binding column is not provisioned: the removal marker cannot be read, so the person is dropped (fail closed).
                return (null, NotificationOwnerRefusal.AssigneeOutcome.Unreadable, representation.Fault, true);
            default: // Unreadable
                return (null, NotificationOwnerRefusal.AssigneeOutcome.Unreadable, representation.Fault, false);
        }

        var enabled = representation.Users
            .Where(u => u.Eligibility == InternalShareEndpoints.ShareEligibility.Eligible)
            .Select(u => u.SystemUserId)
            .Distinct()
            .ToList();
        return enabled.Count switch
        {
            1 => (enabled[0], null, null, false),
            > 1 => (null, NotificationOwnerRefusal.AssigneeOutcome.SeveralUsers, null, false),
            _ => (null, representation.Users.Count == 0
                ? NotificationOwnerRefusal.AssigneeOutcome.NoUser
                : NotificationOwnerRefusal.AssigneeOutcome.IneligibleUser, null, false),
        };
    }

    /// <summary>
    /// Builds the <see cref="CommunicationEnvelope"/> (kind=communication-assessed) — IDs + minimal display
    /// metadata only (NFR-02/03). <c>Snippet</c> is always null (content is never placed on the spine).
    /// </summary>
    private static CommunicationEnvelope BuildEnvelope(
        CommunicationAssessedSignal signal, Guid threadId, string channel, string? regardingId)
        => new CommunicationEnvelope
        {
            Kind = NotificationKind.CommunicationAssessed,
            CommunicationId = signal.CommunicationId,
            ThreadId = threadId,
            Channel = channel,
            Direction = MapDirection(signal.Direction),
            RegardingRecordId = regardingId ?? string.Empty,
            SenderDisplay = SenderDisplayFor(channel),
            Snippet = null, // NFR-02/03: content is NEVER placed on the spine.
            BadgeDelta = 1, // one assessed communication warrants attention.
        }.Validate();

    /// <summary>Short, address-free action title (NFR-02/03 — display metadata, never content).</summary>
    private static string BuildActionSubject(CommunicationAssessedSignal signal)
        => string.IsNullOrWhiteSpace(signal.Subject)
            ? "Assessed communication needs review"
            : $"Review assessed communication: {signal.Subject}";

    private static string BuildActionDescription(CommunicationAssessedSignal signal, CommunicationRuleDecision decision)
        => $"An inbound communication was assessed and authorized for a responsive action " +
           $"(confidence {decision.Confidence:0.00} ≥ threshold {decision.Threshold:0.00}). Open the communication to review.";

    /// <summary>Maps <c>sprk_communicationtype</c> → the envelope channel label. Falls back to "message" for
    /// an unclassifiable type (so a valid authorized assessment still surfaces; the label is display-only and
    /// the client re-fetches real details via the access-gated BFF).</summary>
    private string MapChannel(OptionSetValue? type)
    {
        switch (type?.Value)
        {
            case (int)CommunicationType.Email:
                return "email";
            case (int)CommunicationType.Message:
            case (int)CommunicationType.TeamsMessage:
                return "message";
            case (int)CommunicationType.SMS:
                return "sms";
            default:
                _logger.LogInformation(
                    "[comms-ri] communication has an unclassifiable sprk_communicationtype ({Type}); using channel label 'message' (display-only).",
                    type?.Value);
                return "message";
        }
    }

    private static string MapDirection(CommunicationDirection direction)
        => direction == CommunicationDirection.Outgoing ? "outbound" : "inbound";

    /// <summary>
    /// NFR-02/03: <c>senderDisplay</c> is a privacy-safe channel label, never an address (matching
    /// <see cref="CommunicationArrivedProducer"/> — <c>sprk_communication</c> has no display-name column).
    /// </summary>
    private static string SenderDisplayFor(string channel)
        => channel == "email" ? "Assessed email" : "Assessed message";
}
