using System.Text.Json;
using Spaarke.Scheduling;

namespace Sprk.Bff.Api.Services.Access;

/// <summary>
/// unified-access-control-r2 task 149 (C10 part 2, sharees) — every two minutes, brings every child of every secure record
/// into line with its root's shares (<see cref="SecureChildShareSynchronizer.ReconcileAllAsync"/>).
/// </summary>
/// <remarks>
/// <para><b>Why it exists.</b> The share endpoints fan out to the children in the request, but four writers of a secure
/// child's access never pass through them:
/// <list type="bullet">
/// <item>a CHILD CREATED or RE-FILED under a secure record — about thirty BFF writer sites (task 146's census), the client
/// writers task 147 routes, and everything still to come; the ownership resolver decides the owner before the row exists,
/// so it cannot mirror;</item>
/// <item>the model-driven app's OWN Share and Unshare on a secure root (the Share privilege is held at Deep by Spaarke Core
/// User and Spaarke Office Add In User; owner C4 keeps it). An Unshare that does not reach the children is an over-share
/// for as long as nothing repairs it;</item>
/// <item>a fan-out that partly failed (the endpoint names the counts; this completes it);</item>
/// <item>any other root-share writer: task 143's No Access enforcer calls the synchronizer after it removes a root share
/// (wired in task 149 r3), and task 142's Assigned-To materializer calls it after a confirmed root share write (the binding
/// 142 x 149 merge-order obligation, notes/task-149 §14, discharged at the batch 4 integration); this job completes what
/// either could not.</item>
/// </list>
/// No relationship cascades Share/Unshare/Reparent (live metadata, 2026-10-02), so without this job none of the four would
/// ever reach the children. The cadence bounds every one of them to about two minutes — the owner's "minutes, never hourly"
/// (round 3, R3/R4) — and it is the "reconcile(root) runs on a schedule" condition the task's deployment gate names: tasks
/// 146 and 149 may reach a shared environment only with it enabled.</para>
/// <para><b>Writes are on.</b> Unlike the report-only jobs of tasks 137 and 141, this job IS the mechanism: report-only would
/// leave every new child invisible to the people shared on its root. Everything it writes is bounded by the root's own
/// shares (never wider), and a read it cannot complete writes nothing for the rows it concerns. The admin
/// <c>/api/admin/jobs/{jobId}/disable</c> endpoint stops it (per instance, ADR-036 A1 §2).</para>
/// <para><b>ADR-036 A1.</b> Rule 3: the unit of work is a child's share set, and the synchronizer is idempotent (it writes
/// only the difference and reads it back), so a repeated tick is harmless and no claim marker is needed. Rule 4: a run that
/// could not read the children (status Failed) throws after the heartbeat, because a retry this tick can still do the work;
/// a run that mirrored some children and not others returns <c>Success = false</c> — the next tick revisits every child.
/// Rule 5: one heartbeat per attempt. Rule 6: registered through <c>AddScheduledJob</c> in <c>ExternalAccessModule</c>.</para>
/// <para><b>Placement</b> (ADR-052; CLAUDE.md §10): in the BFF on the in-process scheduler — BFF identity, BFF domain code (the
/// same synchronizer the share endpoints call), low volume (one query per child table plus batched share reads), and the
/// scheduler's lease gives one dispatch per tick. No package, store or interface.</para>
/// <para><b>Direct 1:1 messages (uac-r2 task 198 Part C).</b> After the secure children, each run brings every message owned by
/// the Direct-message owner team (fm task 054a) into line with its thread's participants
/// (<see cref="DirectMessageParticipantShares"/>): the participants the Restricted bar allows get Read on the message and its
/// content rows, and no other user keeps a direct share on the message. This is the durable re-grant: a grant that did not land,
/// a Direct team or Secure team that could not be told, content rows created after the grant, and an unfile or secure exit
/// back to the Direct team all leave the ROW in a state this pass finds — no queue, column or marker is written. Each run takes,
/// up to <see cref="MaxDirectMessagesPerRun"/> messages: the ones an earlier run left incomplete (carried, per instance), the
/// Direct-team messages and content rows modified since this pass's watermark, then the next slice of a rolling sweep over every
/// Direct-team message in id order (the backstop that survives a restart). A capped run logs it and carries the rest. A carry past
/// <see cref="MaxDirectCarried"/> holds the watermark, as a listing or sweep fault does, so the dropped messages are listed again;
/// a listed message this instance finished after its latest listed change is then skipped (#2731), so a held window re-lists
/// without re-working what is done, and the carry drains; a run that drops messages from its carry is not a success (#2746). A
/// capped listing that stops at the window's own start keys the watermark by its last row's id, so rows sharing one instant past
/// the cap are listed by the next runs (#2745). Writes are
/// on, like the secure mirror; there is no report-only switch on this job, and no new setting. When the Direct team is not
/// configured the pass does nothing; when it cannot be resolved it writes nothing and the run is not a success.</para>
/// </remarks>
public sealed partial class SecureChildShareReconciliationJob : IScheduledJob
{
    /// <summary>Task 198 Part C: the most Direct-team messages one run reconciles; the rest are carried to the next run.</summary>
    internal const int MaxDirectMessagesPerRun = 200;

    /// <summary>Task 198 Part C: the most rows one recent-changes listing reads per table; past it the watermark is held.</summary>
    internal const int MaxDirectListedPerTable = 500;

    /// <summary>Task 198 Part C: the rolling sweep's largest slice per run (within <see cref="MaxDirectMessagesPerRun"/>).</summary>
    internal const int DirectSweepSlice = 100;

    /// <summary>Fix round 1 R4: the part of every run's budget kept for the sweep, however many messages are carried or recent.</summary>
    internal const int DirectSweepReserve = 50;

    /// <summary>The most Messages still owned by an application user one run looks at (<see cref="MoveUnownedMessagesAsync"/>), taken from
    /// the carried and recent part of <see cref="MaxDirectMessagesPerRun"/>, never from the sweep's reserve.</summary>
    internal const int MaxUnownedMessagesPerRun = 25;

    /// <summary>How old such a Message is before this job moves it: the path that created it has finished with it by then.</summary>
    internal static readonly TimeSpan UnownedMessageMinAge = TimeSpan.FromMinutes(10);

    /// <summary>How old such a Message may be: an older one is left as it is.</summary>
    internal static readonly TimeSpan UnownedMessageMaxAge = TimeSpan.FromDays(7);

    /// <summary>The most unshared Messages, and the most refused ones, remembered so each is logged once per instance; past it the record
    /// starts again.</summary>
    internal const int MaxUnsharedRemembered = 5000;

    /// <summary>Task 198 Part C: the most messages carried between runs; past it the watermark is held (#2731: and the messages
    /// already finished are skipped when the held window is listed again).</summary>
    internal const int MaxDirectCarried = 1000;

    /// <summary>#2731: the most finished messages remembered for the skip while a window is held; past it the oldest are
    /// forgotten (and worked again if listed). Bounds the per-instance state however long a window stays held.</summary>
    internal const int MaxDirectFinishedRemembered = 5000;

    /// <summary>Fix round 1 R4: how many runs in a row one message may stay incomplete before it is backed off.</summary>
    internal const int MaxDirectAttempts = 3;

    /// <summary>Fix round 1 R4: how long a backed-off message waits before its next attempt (logged as an error each time).</summary>
    internal static readonly TimeSpan DirectBackoff = TimeSpan.FromMinutes(30);

    /// <summary>Task 198 Part C: how far back the first run on an instance looks for recently changed Direct messages.</summary>
    internal static readonly TimeSpan DirectInitialLookback = TimeSpan.FromMinutes(60);

    /// <summary>Task 198 Part C: each run's watermark is its start minus this overlap (clock skew, in-flight writes).</summary>
    internal static readonly TimeSpan DirectOverlap = TimeSpan.FromMinutes(1);

    // Task 198 Part C: the Direct pass's watermark, carried messages and sweep cursor — per instance, in this singleton, as the
    // sibling jobs keep theirs (ADR-052 §5). A restart loses them; the rolling sweep then reaches every Direct message again.
    private readonly object _directGate = new();
    private DateTimeOffset? _directWatermark;

    // #2745: per listed table, the last row id its listing read AT the watermark's instant (a capped listing that stopped at the
    // window's own start, so the instant is at least one run old). The next listing of that table goes on past (watermark, id), so
    // more changed rows than the cap sharing one modifiedon (stored to the second: a bulk write) are all listed. Set and cleared
    // only with the watermark; a held run keeps both.
    private readonly Dictionary<string, Guid> _directAfterId = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _directPending = new();
    private Guid? _directSweepCursor;

    // The Messages still owned by an application user: the last id looked at, and those already logged as shared with nobody or as not
    // the Direct team's to own.
    private Guid? _unownedCursor;
    private readonly HashSet<Guid> _unsharedLogged = new();
    private readonly HashSet<Guid> _refusedLogged = new();

    // Fix round 1 R4: per carried message, how many runs in a row it stayed incomplete, and (once backed off) when it is next tried.
    private readonly Dictionary<Guid, (int Failures, DateTimeOffset? RetryAt)> _directAttempts = new();

    // #2731: per message reconciled complete, the start of the run that finished it. A held window is listed again; a message
    // finished after its latest listed change is skipped. Only listed messages are recorded; entries are pruned as the watermark
    // passes them and capped at MaxDirectFinishedRemembered, so it stays bounded however long a window is held.
    private readonly Dictionary<Guid, DateTimeOffset> _directFinishedAt = new();

    /// <summary>Stable job id — the scheduler's run history and admin endpoints key off it.</summary>
    public const string JobIdConstant = "secure-child-share-reconciliation";

    /// <summary>Every two minutes: the window in which a new child, a re-file or an MDA Share/Unshare is not yet mirrored.</summary>
    internal const string DefaultCronSchedule = "*/2 * * * *";

    // The synchronizer is resolved per run from a scope, as the sibling jobs resolve their Dataverse seams: constructing the
    // job — which the scheduler's registry does at startup — then needs nothing beyond the framework.
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SecureChildShareReconciliationJob> _logger;

    public SecureChildShareReconciliationJob(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<SecureChildShareReconciliationJob> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public string JobId => JobIdConstant;

    /// <inheritdoc />
    public string DisplayName => "Secure Child Share Reconciliation";

    /// <inheritdoc />
    public string Description =>
        "Shares every child of a secure project, matter or work assignment with exactly the internal users and teams its " +
        "root is shared with (never Assign, never wider; Share only where the root share holds it), and removes every other share on it. Catches new and " +
        "re-filed children and model-driven-app Share/Unshare of a secure root (task 149).";

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var started = _timeProvider.GetTimestamp();
        var startedAt = _timeProvider.GetUtcNow();
        SecureChildShareSyncResult result;
        DirectMessageRun direct;
        ExternalTeamRun external;
        using (var scope = _scopeFactory.CreateScope())
        {
            result = await scope.ServiceProvider.GetRequiredService<SecureChildShareSynchronizer>()
                .ReconcileAllAsync(cancellationToken).ConfigureAwait(false);

            // Task 198 Part C: the Direct-team messages, after the secure children. Its own window; never throws.
            direct = await ReconcileDirectMessagesAsync(scope.ServiceProvider, startedAt, context.RunId, cancellationToken)
                .ConfigureAwait(false);

            // uac-r2 task 191c: the External-team share, after the Direct pass. Its own window; never throws for a Dataverse fault.
            external = await ReconcileExternalTeamAsync(scope.ServiceProvider, startedAt, context.RunId, cancellationToken)
                .ConfigureAwait(false);
        }
        var duration = _timeProvider.GetElapsedTime(started);
        var complete = result.IsComplete && direct.Ok && external.Ok;

        // Task 191c: the External-team pass's own heartbeat line (counts only; row ids are in the per-table report lines).
        _logger.Log(
            external.Clean ? LogLevel.Information : LogLevel.Warning,
            "[EXTERNAL-TEAM-SHARE] heartbeat status={Status} writes={Writes} reownWrites={ReownWrites} carriedIn={CarriedIn} " +
            "walkedAgain={WalkedAgain} listed={Listed} swept={Swept} examined={Examined} undecided={Undecided} teamGrants={TeamGrants} teamChanges={TeamChanges} " +
            "teamRevokes={TeamRevokes} flaggedUserRevokes={FlaggedUserRevokes} reowns={Reowns} written={Written} reowned={Reowned} " +
            "externalTeamOwned={ExternalTeamOwned} directOwnedFlaggedShares={DirectOwnedFlagged} carried={Carried} " +
            "sweepPassComplete={SweepPassComplete} failure={Failure} runId={RunId}",
            external.Status, external.WritesEnabled, external.ReownWritesEnabled, external.CarriedIn, external.WalkedAgain, external.Listed, external.Swept,
            external.Examined, external.Undecided, external.TeamGrants, external.TeamChanges, external.TeamRevokes,
            external.FlaggedUserRevokes, external.Reowns, external.Written, external.Reowned, external.ExternalTeamOwned,
            external.DirectOwnedFlaggedShares, external.Carried, external.SweepPassComplete, external.Failure, context.RunId);

        // THE HEARTBEAT (ADR-036 A1 rule 5) — every attempt, including one with nothing to do.
        _logger.Log(
            complete ? LogLevel.Information : LogLevel.Warning,
            "[SECURE-CHILD-SHARES] heartbeat status={Status} inScope={InScope} updated={Updated} unchanged={Unchanged} " +
            "notUpdated={NotUpdated} held={Held} outsideSecureRoots={Outside} granted={Granted} changed={Changed} " +
            "revoked={Revoked} hardDenyWiderThanRead={HardDenyWiderThanRead} hardDenyUnchecked={HardDenyUnchecked} " +
            "hardDenyNarrowFailed={HardDenyNarrowFailed} detail={Detail} directStatus={DirectStatus} " +
            "directExamined={DirectExamined} directGranted={DirectGranted} directRevoked={DirectRevoked} " +
            "directIncomplete={DirectIncomplete} directCarried={DirectCarried} directCapReached={DirectCapReached} " +
            "directUnowned={DirectUnowned} directUnownedMoved={DirectUnownedMoved} directUnownedKept={DirectUnownedKept} " +
            "attempt={Attempt} durationMs={DurationMs} trigger={Trigger} runId={RunId} correlationId={CorrelationId}",
            result.Status, result.ChildrenInScope, result.ChildrenUpdated, result.ChildrenUnchanged,
            result.ChildrenNotUpdated, result.ChildrenHeld, result.ChildrenOutsideSecureRoots, result.SharesGranted,
            result.SharesChanged, result.SharesRevoked, result.HardDenyWiderThanRead, result.HardDenyUnchecked,
            result.HardDenyNarrowFailed, result.Detail, direct.Status, direct.Examined, direct.Granted, direct.Revoked,
            direct.Incomplete, direct.Carried, direct.CapReached,
            direct.Unowned.Listed, direct.Unowned.Moved, direct.Unowned.KeptOwner,
            context.Attempt, (long)duration.TotalMilliseconds, context.Trigger, context.RunId, context.CorrelationId);

        if (result.Status == SecureChildShareSyncStatus.Failed)
        {
            // ADR-036 A1 rule 4: nothing was decided, and a retry this tick can still do the work.
            throw new InvalidOperationException(
                $"The secure-child share reconciliation could not run: {result.Detail}. Nothing was written.");
        }

        return new JobRunResult(
            Success: complete,
            ErrorMessage: complete
                ? null
                : $"{result.ChildrenNotUpdated} child(ren) not updated and {result.ChildrenHeld} held"
                  + (result.HardDenyNarrowFailed > 0 || result.HardDenyUnchecked > 0
                      ? $"; {result.HardDenyNarrowFailed} hard-deny row(s) not narrowed to Read and " +
                        $"{result.HardDenyUnchecked} unchecked"
                      : "")
                  + (direct.Ok
                      ? ""
                      : $"; Direct messages: {direct.Status}, {direct.Incomplete} not complete, {direct.BackedOff} backed off" +
                        (direct.ListingCapped ? ", a recent-changes listing capped" : "") +
                        (direct.CarryDropped > 0
                            ? $", {direct.CarryDropped} dropped from a full carry ({direct.CarryDroppedUnlisted} not listed this run)"
                            : "") +
                        (direct.Unowned.Faulted > 0 ? $", {direct.Unowned.Faulted} not moved to the Direct team for a fault" : "") +
                        ((direct.Failure ?? direct.Unowned.Failure) is { } directFailure ? $" ({directFailure})" : ""))
                  + (external.Ok
                      ? ""
                      : $"; External team: {external.Status}, {external.Failures} row(s) carried for a fault, {external.Carried} carried in all" +
                        (external.Failure is null ? "" : $" ({external.Failure})"))
                  + "; the next run retries.",
            ProcessedItems: result.ChildrenInScope + direct.Examined + external.Examined,
            Duration: duration,
            ResultJson: JsonSerializer.Serialize(new
            {
                status = result.Status.ToString(),
                inScope = result.ChildrenInScope,
                updated = result.ChildrenUpdated,
                unchanged = result.ChildrenUnchanged,
                notUpdated = result.ChildrenNotUpdated,
                held = result.ChildrenHeld,
                outsideSecureRoots = result.ChildrenOutsideSecureRoots,
                granted = result.SharesGranted,
                changed = result.SharesChanged,
                revoked = result.SharesRevoked,
                hardDenyWiderThanRead = result.HardDenyWiderThanRead,
                hardDenyUnchecked = result.HardDenyUnchecked,
                hardDenyNarrowFailed = result.HardDenyNarrowFailed,
                detail = result.Detail,
                // Task 198 Part C: the Direct-team messages brought into line with their thread's participants.
                directMessages = new
                {
                    status = direct.Status,
                    since = direct.Since?.UtcDateTime,
                    carriedIn = direct.CarriedIn,
                    listed = direct.Listed,
                    skippedFinished = direct.SkippedFinished,
                    swept = direct.Swept,
                    examined = direct.Examined,
                    granted = direct.Granted,
                    revoked = direct.Revoked,
                    incomplete = direct.Incomplete,
                    carried = direct.Carried,
                    capReached = direct.CapReached,
                    listingCapped = direct.ListingCapped,
                    backedOff = direct.BackedOff,
                    sweepPassComplete = direct.SweepPassComplete,
                    // #2746: a carry past its cap: the messages it dropped, and those this run did not list (reached
                    // only by the sweep, unless a later run lists them).
                    carryDropped = direct.CarryDropped,
                    carryDroppedUnlisted = direct.CarryDroppedUnlisted,
                    incompleteMessages = direct.IncompleteIds.Take(50).ToArray(),
                    failure = direct.Failure,
                    // The Messages still owned by an application user (the create's backstop).
                    unowned = direct.Unowned.Listed,
                    unownedMoved = direct.Unowned.Moved,
                    unownedUnshared = direct.Unowned.Unshared,
                    unownedKept = direct.Unowned.KeptOwner,
                    unownedFaulted = direct.Unowned.Faulted,
                    unownedChanged = direct.Unowned.Changed,
                    unownedFailure = direct.Unowned.Failure,
                },
                // Task 191c: the External Collaborators team share (planned when its writes are off, made when on).
                externalTeam = new
                {
                    status = external.Status,
                    writesEnabled = external.WritesEnabled,
                    reownWritesEnabled = external.ReownWritesEnabled,
                    carriedIn = external.CarriedIn,
                    // #2795: the family walks that stopped short in an earlier run and were walked again in this one.
                    walkedAgain = external.WalkedAgain,
                    listed = external.Listed,
                    swept = external.Swept,
                    examined = external.Examined,
                    undecided = external.Undecided,
                    teamGrants = external.TeamGrants,
                    teamChanges = external.TeamChanges,
                    teamRevokes = external.TeamRevokes,
                    flaggedUserRevokes = external.FlaggedUserRevokes,
                    reowns = external.Reowns,
                    written = external.Written,
                    reowned = external.Reowned,
                    externalTeamOwned = external.ExternalTeamOwned,
                    directOwnedFlaggedShares = external.DirectOwnedFlaggedShares,
                    carried = external.Carried,
                    failures = external.Failures,
                    leftToSweep = external.LeftToSweep,
                    sweepPassComplete = external.SweepPassComplete,
                    failure = external.Failure,
                },
                attempt = context.Attempt,
            }));
    }

    /// <summary>What the Direct-message pass did in one run (task 198 Part C).</summary>
    internal sealed record DirectMessageRun(string Status)
    {
        internal const string StatusOk = "ok";
        internal const string StatusNotConfigured = "not-configured";
        internal const string StatusUnavailable = "unavailable";
        internal const string StatusTeamUnknown = "direct-team-unknown";
        internal const string StatusListingFailed = "listing-failed";

        public DateTimeOffset? Since { get; init; }
        public int CarriedIn { get; init; }
        public int Listed { get; init; }

        /// <summary>#2731: listed messages not worked because this instance finished them after their latest listed change.</summary>
        public int SkippedFinished { get; init; }

        public int Swept { get; init; }
        public int Examined { get; init; }
        public int Granted { get; init; }
        public int Revoked { get; init; }
        public int Incomplete { get; init; }
        public int Carried { get; init; }
        public bool CapReached { get; init; }

        /// <summary>Fix round 1 R4: a recent-changes listing reached its cap this run (more changed rows wait).</summary>
        public bool ListingCapped { get; init; }

        /// <summary>Fix round 1 R4: carried messages not tried this run because they are backed off.</summary>
        public int BackedOff { get; init; }

        public bool SweepPassComplete { get; init; }

        /// <summary>#2746: messages dropped by a carry past <see cref="MaxDirectCarried"/> this run (the watermark is held).</summary>
        public int CarryDropped { get; init; }

        /// <summary>#2746: of <see cref="CarryDropped"/>, the messages this run did not list — reached only by the sweep, unless a
        /// later run lists them.</summary>
        public int CarryDroppedUnlisted { get; init; }

        public IReadOnlyList<Guid> IncompleteIds { get; init; } = [];
        public string? Failure { get; init; }

        /// <summary>The Messages still owned by an application user that this run looked at, and moved to the Direct team.</summary>
        public UnownedMessages Unowned { get; init; } = UnownedMessages.None;

        /// <summary>
        /// Nothing undecided: not configured, unavailable (no lookup registered), or a pass that finished every message it tried,
        /// listed every changed row (no capped listing), holds no backed-off message, dropped none from its carry (#2746) and met no
        /// fault on the Messages still owned by an application user (one refused for a definite reason, or changed meanwhile, is none).
        /// A run that is not OK reports <c>Success = false</c>; the scheduler retries only a run that throws, so the next tick
        /// is the retry.
        /// </summary>
        public bool Ok => Status is StatusNotConfigured or StatusUnavailable
            || (Status == StatusOk && Incomplete == 0 && Failure is null && !ListingCapped && BackedOff == 0 && CarryDropped == 0
                && Unowned.Failure is null);
    }

    /// <summary>What <see cref="MoveUnownedMessagesAsync"/> did.</summary>
    /// <param name="Listed">Messages looked at.</param>
    /// <param name="Moved">Now owned by the Direct team.</param>
    /// <param name="Unshared">Left as they are: nobody holds a direct Read share.</param>
    /// <param name="KeptOwner">Shared, but not moved: refused for a definite reason (each logged once), or <paramref name="Faulted"/>.</param>
    /// <param name="Faulted">The part of <paramref name="KeptOwner"/> a fault stopped (logged); looked at again.</param>
    /// <param name="Changed">Changed after they were listed: nothing to do this run.</param>
    /// <param name="Failure">Why the listing, or one of them, could not be read or written; <c>null</c>: no fault.</param>
    internal sealed record UnownedMessages(
        int Listed, int Moved, int Unshared, int KeptOwner, int Faulted, int Changed, string? Failure)
    {
        internal static readonly UnownedMessages None = new(0, 0, 0, 0, 0, 0, null);
    }

    /// <summary>
    /// The backstop of the Message create: a Message filed under no record, in a Direct thread that is not the per-user master thread,
    /// still owned by an APPLICATION user, <see cref="UnownedMessageMinAge"/> to <see cref="UnownedMessageMaxAge"/> old. One that at
    /// least one person holds a direct Read share on is moved to the Direct team by the owner step
    /// (<see cref="Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.MoveSharedMessageAsync"/>); one shared with nobody,
    /// or that the step may not assign for a definite reason, is logged once and left; one that changed meanwhile is nothing to do.
    /// Only a fault makes the run not Ok. At most <see cref="MaxUnownedMessagesPerRun"/> a run, by id from a per-instance cursor that starts
    /// again after the last, so one that cannot be moved does not hold back the others. Never throws (cancellation aside); a fault is
    /// reported and holds nothing back.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — the Direct pass lists only messages the Direct team owns.
    /// (2) Extension — one more listing in that pass, over its budget; no new job, setting or table. (3) Cost of doing nothing — a
    /// Message whose owner step did not run or did not land keeps its first owner.</remarks>
    private async Task<UnownedMessages> MoveUnownedMessagesAsync(
        IServiceProvider services, Spaarke.Dataverse.IGenericEntityService dataverse, DateTimeOffset startedAt, Guid runId, CancellationToken ct)
    {
        if (services.GetService<Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep>() is not { } step)
            return UnownedMessages.None;

        List<Microsoft.Xrm.Sdk.Entity> rows;
        try
        {
            Guid? after;
            lock (_directGate)
                after = _unownedCursor;

            var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(DirectMessageParticipantShares.CommunicationTable)
            {
                ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet("owninguser", DirectMessageParticipantShares.ThreadLookup),
                TopCount = MaxUnownedMessagesPerRun,
                NoLock = true,
            };
            query.Criteria.AddCondition("sprk_communicationtype", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal,
                (int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.Message);
            query.Criteria.AddCondition("createdon", Microsoft.Xrm.Sdk.Query.ConditionOperator.GreaterEqual, (startedAt - UnownedMessageMaxAge).UtcDateTime);
            query.Criteria.AddCondition("createdon", Microsoft.Xrm.Sdk.Query.ConditionOperator.LessEqual, (startedAt - UnownedMessageMinAge).UtcDateTime);
            foreach (var column in DirectMessageParticipantShares.FilingColumns
                         .Union(Sprk.Bff.Api.Services.Communication.Engine.RegardingFieldMap.AllRegardingFields, StringComparer.OrdinalIgnoreCase))
                query.Criteria.AddCondition(column, Microsoft.Xrm.Sdk.Query.ConditionOperator.Null);
            if (after is { } cursor)
                query.Criteria.AddCondition("sprk_communicationid", Microsoft.Xrm.Sdk.Query.ConditionOperator.GreaterThan, cursor);
            query.AddOrder("sprk_communicationid", Microsoft.Xrm.Sdk.Query.OrderType.Ascending);
            query.AddLink("systemuser", "owninguser", "systemuserid").LinkCriteria
                .AddCondition("applicationid", Microsoft.Xrm.Sdk.Query.ConditionOperator.NotNull);
            var thread = query.AddLink(
                DirectMessageParticipantShares.ThreadTable, DirectMessageParticipantShares.ThreadLookup,
                DirectMessageParticipantShares.ThreadTable + "id").LinkCriteria;
            thread.AddCondition(DirectMessageParticipantShares.ThreadTypeColumn, Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal,
                DirectMessageParticipantShares.ThreadTypeDirect);
            thread.AddCondition(DirectMessageParticipantShares.DefaultThreadColumn, Microsoft.Xrm.Sdk.Query.ConditionOperator.NotEqual, true);

            rows = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.Where(e => e.Id != Guid.Empty).ToList() ?? [];
            lock (_directGate)
                _unownedCursor = rows.Count < MaxUnownedMessagesPerRun ? null : rows[^1].Id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[DIRECT-SHARES] run={RunId}: the Messages still owned by an application user could not be listed; they are " +
                "listed again next run.", runId);
            return UnownedMessages.None with { Failure = "the Messages owned by an application user could not be listed" };
        }

        int moved = 0, unshared = 0, kept = 0, faulted = 0, changed = 0;
        const string notMoved = "a Message owned by an application user could not be moved";
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("owninguser")?.Id is not { } owner
                || row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(DirectMessageParticipantShares.ThreadLookup)?.Id is not { } threadId)
            {
                kept++;
                continue;
            }

            try
            {
                var (move, reason) = await step.MoveSharedMessageAsync(row.Id, threadId, owner, ct).ConfigureAwait(false);
                switch (move)
                {
                    case Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.SharedMessageMove.Moved:
                        moved++;
                        break;
                    case Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.SharedMessageMove.NoReader:
                        unshared++;
                        if (FirstTime(_unsharedLogged, row.Id))
                        {
                            _logger.LogInformation("[DIRECT-SHARES] run={RunId}: Message {Id} is owned by an application user and shared with " +
                                "no person; it is left as it is.", runId, row.Id);
                        }

                        break;
                    case Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.SharedMessageMove.KeepsOwner:
                        kept++;
                        if (FirstTime(_refusedLogged, row.Id))
                        {
                            _logger.LogInformation("[DIRECT-SHARES] run={RunId}: Message {Id}, owned by an application user, is not the " +
                                "Direct-message owner team's to own ({Reason}); it keeps its owner.", runId, row.Id, reason);
                        }

                        break;
                    case Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.SharedMessageMove.Changed:
                        changed++;
                        break;
                    default:
                        kept++;
                        faulted++;
                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                kept++;
                faulted++;
                _logger.LogError(ex, "[DIRECT-SHARES] run={RunId}: Message {Id}, owned by an application user, could not be moved to the " +
                    "Direct-message owner team; it is looked at again.", runId, row.Id);
            }
        }

        if (moved > 0 || changed > 0 || faulted > 0)
        {
            _logger.Log(faulted > 0 ? LogLevel.Warning : LogLevel.Information,
                "[DIRECT-SHARES] run={RunId}: of {Listed} Message(s) owned by an application user, {Moved} moved to the Direct-message owner " +
                "team, {Kept} kept their owner ({Faulted} for a fault), {Changed} changed meanwhile and {Unshared} are shared with nobody.",
                runId, rows.Count, moved, kept, faulted, changed, unshared);
        }

        return new UnownedMessages(rows.Count, moved, unshared, kept, faulted, changed, faulted > 0 ? notMoved : null);

        bool FirstTime(HashSet<Guid> logged, Guid id)
        {
            lock (_directGate)
            {
                if (logged.Count >= MaxUnsharedRemembered)
                    logged.Clear();
                return logged.Add(id);
            }
        }
    }

    /// <summary>
    /// Task 198 Part C — the Direct-team messages: carried, recently changed (the message or a content row), then the rolling
    /// sweep, and the Messages still owned by an application user (<see cref="MoveUnownedMessagesAsync"/>); at most
    /// <see cref="MaxDirectMessagesPerRun"/> in all, each Direct-team message through <see cref="DirectMessageParticipantShares.ReconcileAsync"/>.
    /// Fix round 1 R4: the listings are ordered by <c>modifiedon</c> and a capped listing moves the watermark only to its last row
    /// (#2745: when that row is at the window's own start, keyed by its id per table, so the next listing goes on past it even at
    /// the same instant);
    /// <see cref="DirectSweepReserve"/> of every run is the sweep's; a message incomplete <see cref="MaxDirectAttempts"/> runs in a
    /// row is backed off for <see cref="DirectBackoff"/> (an error log each time), so it cannot fill the budget. #2731: the recent
    /// messages are worked oldest change first across every table; the carry keeps the incomplete, then the backed-off, then the
    /// left-over messages, so a carry past its cap drops the newest listed changes and holds the watermark. A listed message this
    /// instance finished after its latest listed change (less <see cref="DirectOverlap"/>) is skipped, never a carried one; the
    /// finished record is pruned as the watermark passes it. Never throws (cancellation aside).
    /// </summary>
    private async Task<DirectMessageRun> ReconcileDirectMessagesAsync(
        IServiceProvider services, DateTimeOffset startedAt, Guid runId, CancellationToken ct)
    {
        var lookup = services.GetService<Sprk.Bff.Api.Infrastructure.Dataverse.DirectMessageOwnerTeam>();
        var dataverse = services.GetService<Spaarke.Dataverse.IGenericEntityService>();
        var shares = services.GetService<IDataverseRecordShareService>();
        var configuration = services.GetService<IConfiguration>();
        if (lookup is null || dataverse is null || shares is null || configuration is null)
        {
            _logger.LogWarning("[DIRECT-SHARES] run={RunId}: the Direct-message lookup or a Dataverse seam is not registered; the " +
                "Direct-message pass did not run.", runId);
            return new DirectMessageRun(DirectMessageRun.StatusUnavailable);
        }

        DateTimeOffset since;
        List<Guid> carried;
        Guid? sweepAfter;
        Dictionary<Guid, (int Failures, DateTimeOffset? RetryAt)> attempts;
        Dictionary<Guid, DateTimeOffset> finishedAt;
        Dictionary<string, Guid> afterIds;
        lock (_directGate)
        {
            // #2709: the first run's window start is stored before anything can fail. A run that holds the watermark (a
            // listing or sweep fault, a carry past its cap, an unresolved Direct team) then leaves the next run listing from
            // here; recomputing the look-back from each later run's own start would slide the window past what was never listed.
            _directWatermark ??= startedAt - DirectInitialLookback;
            since = _directWatermark.Value;
            carried = _directPending.OrderBy(id => id).ToList();
            sweepAfter = _directSweepCursor;
            attempts = new Dictionary<Guid, (int, DateTimeOffset?)>(_directAttempts);
            finishedAt = new Dictionary<Guid, DateTimeOffset>(_directFinishedAt);
            afterIds = new Dictionary<string, Guid>(_directAfterId, StringComparer.OrdinalIgnoreCase);
        }

        // The Direct team, by its RESOLVED id only (K3: a refusal carries no id and lists nothing).
        Sprk.Bff.Api.Infrastructure.Dataverse.DirectMessageOwnerTeamResolution resolution;
        try
        {
            resolution = await lookup.ResolveDirectMessageOwnerTeamAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            resolution = new Sprk.Bff.Api.Infrastructure.Dataverse.DirectMessageOwnerTeamResolution(null, "unreadable", ex);
        }

        if (resolution.IsNotConfigured && resolution.Fault is null)
            return new DirectMessageRun(DirectMessageRun.StatusNotConfigured);
        if (!resolution.IsResolved || resolution.TeamId is not { } team || team == Guid.Empty)
        {
            // Nothing can be listed or granted; what is carried stays carried and the watermark stays.
            _logger.LogWarning("[DIRECT-SHARES] run={RunId}: the Direct-message owner team cannot be resolved ({Refusal}); no Direct " +
                "message is granted this run, and {Carried} carried message(s) wait for the next.", runId, resolution.Refusal,
                carried.Count);
            return new DirectMessageRun(DirectMessageRun.StatusTeamUnknown)
            {
                Since = since,
                CarriedIn = carried.Count,
                Carried = carried.Count,
                Incomplete = carried.Count,
                Failure = "the Direct-message owner team cannot be resolved",
            };
        }

        bool BackedOff(Guid id) => attempts.TryGetValue(id, out var a) && a.RetryAt is { } retryAt && retryAt > startedAt;

        // ── Listing: recently changed messages and content rows, oldest change first ──
        // #2731: each message's earliest and latest change in the window, across its own row and its content rows. The recent
        // messages are worked oldest change first across every table, so a carry past its cap drops the NEWEST changes; the
        // latest change decides whether a message this instance already finished needs working again (below).
        var firstChange = new Dictionary<Guid, DateTimeOffset>();
        var lastChange = new Dictionary<Guid, DateTimeOffset>();
        var cappedAt = new List<(string Table, DateTimeOffset? Horizon, Guid LastId)>();
        string? failure = null;

        // fm task 056: the message reads also select a private message's reference and filing columns (only when they exist), so a
        // private message filed outside the BFF is found and unfiled below.
        var privateFilingColumns = await Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep
            .PrivateFilingSelectionAsync(dataverse, _logger, ct).ConfigureAwait(false);
        var filedPrivate = new List<Microsoft.Xrm.Sdk.Entity>();
        try
        {
            var listings = new List<(string Table, string? Lookup)> { (DirectMessageParticipantShares.CommunicationTable, null) };
            listings.AddRange(DirectMessageParticipantShares.ContentRows.Select(c => (c.Table, (string?)c.MessageLookup)));
            foreach (var (table, messageLookup) in listings)
            {
                var (rows, horizon, lastId, capped) = await ListAsync(dataverse, table, messageLookup, team, since,
                    afterIds.TryGetValue(table, out var afterId) ? afterId : null, ct,
                    privateFilingColumns, filedPrivate).ConfigureAwait(false);
                foreach (var (id, changedAt) in rows)
                {
                    // A row without modifiedon (Dataverse always returns it) is the earliest change for ordering and the latest
                    // for the skip, so it is worked early and never skipped: missing data fails toward working the message.
                    var earliest = changedAt ?? since;
                    var latest = changedAt ?? DateTimeOffset.MaxValue;
                    if (!firstChange.TryGetValue(id, out var first) || earliest < first)
                        firstChange[id] = earliest;
                    if (!lastChange.TryGetValue(id, out var last) || latest > last)
                        lastChange[id] = latest;
                }

                if (capped)
                    cappedAt.Add((table, horizon, lastId));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            failure = "the recently changed Direct messages could not be listed";
            _logger.LogError(ex, "[DIRECT-SHARES] run={RunId}: the recently changed Direct messages could not be listed; the window is " +
                "listed again next run.", runId);
        }

        var recent = firstChange.OrderBy(c => c.Value).ThenBy(c => c.Key).Select(c => c.Key).ToList();
        var listingCapped = cappedAt.Count > 0;
        if (listingCapped)
        {
            _logger.LogWarning("[DIRECT-SHARES] run={RunId}: {Capped} recent-changes listing(s) reached the cap of {Cap}; the watermark " +
                "moves at most to the last row listed, so the rest is listed by the next runs.", runId, cappedAt.Count,
                MaxDirectListedPerTable);
        }

        // #2731: a held window is listed again, so a recent message this instance finished after its latest listed change (with the
        // overlap's margin) needs nothing: it is skipped. Working it again re-filled the carry each run, so a carry past its cap
        // never drained. A carried message is never skipped: it is not finished.
        var carriedSet = carried.ToHashSet();
        var skippedFinished = recent
            .Where(id => !carriedSet.Contains(id) && finishedAt.TryGetValue(id, out var at) && lastChange[id] < at - DirectOverlap)
            .ToHashSet();

        // ── The Messages the Direct team should own but does not yet (its own listing; its faults hold nothing back) ──
        var unowned = await MoveUnownedMessagesAsync(services, dataverse, startedAt, runId, ct).ConfigureAwait(false);

        // ── The budget: carried and recent first (all but the sweep's reserve), then the sweep ──
        var candidates = carried.Concat(recent.Where(id => !skippedFinished.Contains(id))).Where(id => id != Guid.Empty).Distinct().ToList();
        var deferred = candidates.Where(BackedOff).ToList();
        var priority = candidates.Where(id => !BackedOff(id)).ToList();
        var work = priority.Take(MaxDirectMessagesPerRun - DirectSweepReserve - unowned.Listed).ToList();
        var leftOver = priority.Skip(work.Count).ToList();

        var sweepTake = Math.Min(DirectSweepSlice, MaxDirectMessagesPerRun - work.Count - unowned.Listed);
        var swept = new List<Guid>();
        var sweepPassComplete = false;
        var sweepRead = false;
        try
        {
            var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(DirectMessageParticipantShares.CommunicationTable)
            {
                ColumnSet = privateFilingColumns.Count == 0
                    ? new Microsoft.Xrm.Sdk.Query.ColumnSet(false)
                    : new Microsoft.Xrm.Sdk.Query.ColumnSet(privateFilingColumns.ToArray()),
                TopCount = sweepTake,
                NoLock = true,
            };
            query.Criteria.AddCondition("owningteam", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, team);
            if (sweepAfter is { } after)
                query.Criteria.AddCondition("sprk_communicationid", Microsoft.Xrm.Sdk.Query.ConditionOperator.GreaterThan, after);
            query.AddOrder("sprk_communicationid", Microsoft.Xrm.Sdk.Query.OrderType.Ascending);
            var sweptRows = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.ToList() ?? [];
            swept = sweptRows.Select(e => e.Id).Where(id => id != Guid.Empty).ToList();
            filedPrivate.AddRange(sweptRows.Where(Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.NeedsPrivateFilingClear));
            sweepPassComplete = swept.Count < sweepTake;
            sweepRead = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            failure ??= "the Direct-message sweep could not be read";
            _logger.LogError(ex, "[DIRECT-SHARES] run={RunId}: the Direct-message sweep could not be read; it resumes next run.", runId);
        }

        // fm task 056: a private message is never filed; one filed outside the BFF is unfiled before its shares are reconciled. Each
        // clear never throws, writes nothing on a fault (the listing or the sweep finds the row again), and the run goes on.
        foreach (var row in filedPrivate.DistinctBy(r => r.Id))
        {
            await Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep
                .ClearPrivateFilingAsync(dataverse, row, _logger, ct).ConfigureAwait(false);
        }

        var inWork = work.ToHashSet();
        foreach (var id in swept)
        {
            if (BackedOff(id))
                deferred.Add(id);
            else if (inWork.Add(id))
                work.Add(id);
        }

        deferred = deferred.Distinct().ToList();
        var capReached = leftOver.Count > 0;
        if (capReached)
        {
            _logger.LogWarning("[DIRECT-SHARES] run={RunId}: {Total} carried or recent Direct messages are due, past this run's budget " +
                "of {Budget}; {LeftOver} are carried to the next run.", runId, priority.Count,
                MaxDirectMessagesPerRun - DirectSweepReserve - unowned.Listed, leftOver.Count);
        }

        // ── Reconcile each ──
        var reconciler = new DirectMessageParticipantShares(
            dataverse, shares, lookup, configuration,
            services.GetService<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>() is { } resolver ? resolver.ProbeColumnsAsync : null,
            services.GetService<Spaarke.Dataverse.DataverseWebApiClient>(), _logger,
            // uac-r2 197b: THE external visibility predicate (191h seam) for flagged participants; scoped, so this run's scope.
            services.GetService<Sprk.Bff.Api.Infrastructure.ExternalAccess.AppOnlyExternalVisibility>());
        var incomplete = new List<Guid>();
        var finished = new List<Guid>();
        int granted = 0, revoked = 0;
        // 198 pass 2 N2 (ontology): a participant this pass grants on the MESSAGE also gets its gate Decision Records (D-215), through the
        // one mirror the live grant calls. Only after a pass that granted, so a steady state costs nothing. Registered by SignalsModule.
        var gateRecords = services.GetService<Sprk.Bff.Api.Services.Signals.GateDecisionRecordSharing>();
        foreach (var id in work)
        {
            ct.ThrowIfCancellationRequested();
            var outcome = await reconciler.ReconcileAsync(id, team, ct).ConfigureAwait(false);
            granted += outcome.Granted.Count;
            revoked += outcome.Revoked.Count + (outcome.HiddenRevoked?.Count ?? 0) // 197b: flagged participants on hidden rows too
                + (outcome.FilesRevoked?.Count ?? 0); // #4501: non-participants on the message's files
            if (gateRecords is not null && outcome.Granted.Any(g => g.Table == DirectMessageParticipantShares.CommunicationTable))
                await gateRecords.MirrorCommunicationSharesAsync(id, ct).ConfigureAwait(false); // never throws (cancellation is logged)
            if (outcome.Complete)
            {
                attempts.Remove(id);
                finished.Add(id);
                continue;
            }

            incomplete.Add(id);
            var failures = (attempts.TryGetValue(id, out var before) ? before.Failures : 0) + 1;
            DateTimeOffset? retryAt = null;
            if (failures >= MaxDirectAttempts)
            {
                retryAt = startedAt + DirectBackoff;
                _logger.LogError("[DIRECT-SHARES] run={RunId}: Direct message {Id} has stayed incomplete {Failures} runs in a row ({Detail}); " +
                    "it is backed off and tried again after {RetryAt:o}.", runId, id, failures, outcome.Detail ?? outcome.Status.ToString(),
                    retryAt);
            }

            attempts[id] = (failures, retryAt);
        }

        // ── Carry, watermark, cursor ──
        // #2731: the incomplete and backed-off messages first, so a carry past its cap drops the left-over tail: the newest listed
        // changes (recent is worked oldest first), which the held window lists again.
        var carry = incomplete.Concat(deferred).Concat(leftOver).Distinct().ToList();
        var carryOverflow = carry.Count > MaxDirectCarried;
        var carryDropped = 0;
        var unlisted = 0;
        if (carryOverflow)
        {
            // A dropped message this run did not list (one carried in) is reached only by the sweep — certainly so when the listing
            // was complete; when it faulted or was capped, the next runs may still list it.
            carryDropped = carry.Count - MaxDirectCarried;
            unlisted = carry.Skip(MaxDirectCarried).Count(id => !firstChange.ContainsKey(id));
            if (failure is null && !listingCapped)
            {
                _logger.LogWarning("[DIRECT-SHARES] run={RunId}: {Carry} messages to carry, past the cap of {Cap}; the watermark is held, so " +
                    "the dropped messages this run listed are listed again (those already finished are skipped), and the {Unlisted} " +
                    "dropped message(s) it did not list are reached by the sweep.", runId, carry.Count, MaxDirectCarried, unlisted);
            }
            else
            {
                _logger.LogWarning("[DIRECT-SHARES] run={RunId}: {Carry} messages to carry, past the cap of {Cap}; the watermark is held, so " +
                    "the dropped messages this run listed are listed again (those already finished are skipped); the listing was " +
                    "incomplete, so the {Unlisted} dropped message(s) it did not list are listed again by a later run or reached by " +
                    "the sweep.", runId, carry.Count, MaxDirectCarried, unlisted);
            }
        }

        // The watermark moves with its keys: per listed table, the last row id already listed at the watermark's instant (#2745).
        (DateTimeOffset At, Dictionary<string, Guid> AfterIds)? watermark = null;
        if (failure is null && !carryOverflow)
        {
            if (!listingCapped)
            {
                watermark = (startedAt - DirectOverlap, new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase));
            }
            else if (cappedAt.All(c => c.Horizon is not null))
            {
                // The capped listings were read in (modifiedon, id) order: everything before the earliest last row is listed. A
                // watermark that moves to that instant carries no key, so the next run lists the whole instant again: a row stamped
                // with it but committed after this read (possibly with a lower id) is still listed. #2745: only a capped listing
                // that stops at the window's own start (an instant at least one run old) keys the watermark by its last row's id,
                // and the next runs list on from that key, so more rows than the cap sharing one instant are all listed (stepping
                // one tick past the instant left the rest to the sweep).
                var horizon = cappedAt.Min(c => c.Horizon!.Value);
                var nextAfterIds = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
                if (horizon == since)
                {
                    // The watermark does not move, so a key this run listed from still holds (that listing went past it).
                    foreach (var (table, afterId) in afterIds)
                        nextAfterIds[table] = afterId;

                    foreach (var (table, _, lastId) in cappedAt.Where(c => c.Horizon == horizon))
                    {
                        if (afterIds.TryGetValue(table, out var previous) && previous == lastId)
                        {
                            // Cannot happen while modifiedon is stored to the second: the listing went past this key, so its last
                            // row's id is higher. If it does, the same rows came back and this table makes no progress here.
                            _logger.LogError("[DIRECT-SHARES] run={RunId}: the {Table} listing at {Since:o} ended on the row it " +
                                "started after; the key did not advance, and the rows past the cap at that instant are reached " +
                                "only by the sweep.", runId, table, since);
                        }

                        nextAfterIds[table] = lastId;
                    }
                }

                watermark = (horizon, nextAfterIds);
            }
        }

        int carriedOut;
        lock (_directGate)
        {
            _directPending.Clear();
            _directPending.UnionWith(carry.Take(MaxDirectCarried));
            _directAttempts.Clear();
            foreach (var (id, attempt) in attempts.Where(a => _directPending.Contains(a.Key)))
                _directAttempts[id] = attempt;

            // #2731: what this run finished AND listed (a skip only ever applies to a listed message, so a swept or carried-only
            // message is not recorded), and no longer what it left incomplete (an incomplete message is worked again).
            foreach (var id in finished.Where(firstChange.ContainsKey))
                _directFinishedAt[id] = startedAt;
            foreach (var id in incomplete)
                _directFinishedAt.Remove(id);
            if (watermark is { } moved)
            {
                var next = moved.At;
                _directWatermark = next;
                _directAfterId.Clear();
                foreach (var (table, afterId) in moved.AfterIds)
                    _directAfterId[table] = afterId;

                // Every change listed from here on is at or after the watermark, so an entry finished within the overlap of it
                // can no longer skip anything.
                foreach (var id in _directFinishedAt.Where(f => f.Value - DirectOverlap <= next).Select(f => f.Key).ToList())
                    _directFinishedAt.Remove(id);
            }

            // A window held for long keeps every entry; past the cap the oldest go. Forgetting one only means working it again.
            if (_directFinishedAt.Count > MaxDirectFinishedRemembered)
            {
                foreach (var id in _directFinishedAt.OrderBy(f => f.Value).ThenBy(f => f.Key)
                             .Take(_directFinishedAt.Count - MaxDirectFinishedRemembered).Select(f => f.Key).ToList())
                    _directFinishedAt.Remove(id);
            }

            if (sweepRead && sweepPassComplete)
                _directSweepCursor = null;
            else if (sweepRead && swept.Count > 0)
                _directSweepCursor = swept[^1];
            carriedOut = _directPending.Count;
        }

        return new DirectMessageRun(failure is null ? DirectMessageRun.StatusOk : DirectMessageRun.StatusListingFailed)
        {
            Since = since,
            CarriedIn = carried.Count,
            Listed = recent.Distinct().Count(),
            SkippedFinished = skippedFinished.Count,
            Swept = swept.Count,
            Examined = work.Count,
            Granted = granted,
            Revoked = revoked,
            Incomplete = incomplete.Count,
            Carried = carriedOut,
            CapReached = capReached || listingCapped,
            ListingCapped = listingCapped,
            BackedOff = deferred.Count,
            SweepPassComplete = sweepPassComplete,
            CarryDropped = carryDropped,
            CarryDroppedUnlisted = unlisted,
            IncompleteIds = incomplete,
            Failure = failure,
            Unowned = unowned,
        };
    }

    /// <summary>
    /// The Direct-team messages changed since <paramref name="since"/>, each with the row's <c>modifiedon</c> (null when the row
    /// carries none): the messages themselves (<paramref name="messageLookup"/> null), or the messages a content table's changed
    /// rows name — in (<c>modifiedon</c>, row id) order, at most <see cref="MaxDirectListedPerTable"/> rows. #2745: with
    /// <paramref name="afterId"/>, the rows changed AT <paramref name="since"/> are listed only past that row id (this table's
    /// rows up to it were listed by an earlier run). <c>Capped</c> when the cap was reached; <c>Horizon</c> is then the last
    /// listed row's <c>modifiedon</c> (null when it carries none) and <c>LastId</c> its own row id. A fault propagates (the
    /// caller holds the window). fm task 056: a message listing also selects <paramref name="privateFilingColumns"/> (empty: as
    /// before) and adds each private message holding a filing column to <paramref name="filedPrivate"/>.
    /// </summary>
    private static async Task<(List<(Guid Id, DateTimeOffset? ChangedAt)> Rows, DateTimeOffset? Horizon, Guid LastId, bool Capped)> ListAsync(
        Spaarke.Dataverse.IGenericEntityService dataverse, string table, string? messageLookup, Guid team, DateTimeOffset since,
        Guid? afterId, CancellationToken ct, IReadOnlyList<string> privateFilingColumns, List<Microsoft.Xrm.Sdk.Entity> filedPrivate)
    {
        var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(table)
        {
            ColumnSet = messageLookup is null
                ? new Microsoft.Xrm.Sdk.Query.ColumnSet(privateFilingColumns.Prepend("modifiedon")
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
                : new Microsoft.Xrm.Sdk.Query.ColumnSet(messageLookup, "modifiedon"),
            TopCount = MaxDirectListedPerTable,
            NoLock = true,
        };
        query.Criteria.AddCondition("owningteam", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, team);
        query.Criteria.AddCondition("modifiedon", Microsoft.Xrm.Sdk.Query.ConditionOperator.GreaterEqual, since.UtcDateTime);
        if (afterId is { } after)
        {
            // #2745: the key set (modifiedon, id) — within modifiedon >= since, (modifiedon > since) OR (id > after): the same rows
            // as (modifiedon > since) OR (modifiedon = since AND id > after), with no equality test on a date-time.
            var past = new Microsoft.Xrm.Sdk.Query.FilterExpression(Microsoft.Xrm.Sdk.Query.LogicalOperator.Or);
            past.AddCondition("modifiedon", Microsoft.Xrm.Sdk.Query.ConditionOperator.GreaterThan, since.UtcDateTime);
            past.AddCondition(table + "id", Microsoft.Xrm.Sdk.Query.ConditionOperator.GreaterThan, after);
            query.Criteria.AddFilter(past);
        }

        query.AddOrder("modifiedon", Microsoft.Xrm.Sdk.Query.OrderType.Ascending);
        query.AddOrder(table + "id", Microsoft.Xrm.Sdk.Query.OrderType.Ascending);
        var rows = ((await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
            ?? Enumerable.Empty<Microsoft.Xrm.Sdk.Entity>()).ToList();
        if (messageLookup is null)
            filedPrivate.AddRange(rows.Where(Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.NeedsPrivateFilingClear));
        // Null when a row carries no modifiedon; the caller decides what that means.
        static DateTimeOffset? ChangedAt(Microsoft.Xrm.Sdk.Entity e) => e.GetAttributeValue<DateTime?>("modifiedon") is { } at
            ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc))
            : null;
        var listed = rows
            .Select(e => (Id: messageLookup is null ? e.Id : e.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(messageLookup)?.Id ?? Guid.Empty,
                ChangedAt: ChangedAt(e)))
            .Where(r => r.Id != Guid.Empty)
            .ToList();
        var capped = rows.Count >= MaxDirectListedPerTable;
        DateTimeOffset? horizon = capped && rows[^1].GetAttributeValue<DateTime?>("modifiedon") is { } last
            ? new DateTimeOffset(DateTime.SpecifyKind(last, DateTimeKind.Utc))
            : null;
        return (listed, horizon, capped ? rows[^1].Id : Guid.Empty, capped);
    }
}
