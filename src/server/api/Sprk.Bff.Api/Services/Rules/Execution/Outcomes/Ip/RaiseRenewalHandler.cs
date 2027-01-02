using System.Globalization;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// The <see cref="IntentKind.RaiseRenewal"/> outcome handler (spaarke-rules-engine-r1 task 405a; FR-04, FR-18; IP fact contract §3.3 W3): the
/// renewal period a cycle plan raises is written to the IP module through IP's own W3 writer, and nowhere else.
/// <see cref="IpRenewalPeriod.FromIntent"/> builds the period from the intent and the run (the job-verified right, the run's release and run
/// id), then <see cref="IpRenewalPeriodWriter.WriteAsync"/> writes the <c>sprk_iprenewal</c> row and the right's next renewal date in one
/// transaction. The renewal's Tasks are not this handler's: they stay the plan's own CreateTask intents (owner decision 2026-12-17).
/// </summary>
/// <remarks>
/// <para><b>Switch (task 405b, uac-r2 ruling 2026-12-22).</b> <see cref="IsEnabled"/> is <see cref="IpRenewalsOptions.Enabled"/>
/// (<c>Rules:IpRenewals:Enabled</c>), default OFF. Off, the registry answers as if this handler were not registered: the intent ends
/// HeldNoHandler, W3 is never called, and the period's Tasks are created as before task 405a (OFF is not a refusal, so the executor's
/// refused-period rule does not fire). <see cref="RaiseAsync"/> also refuses when off (<see cref="Codes.SwitchedOff"/>), so a path that skips
/// the registry still cannot write.</para>
/// <para><b>One owner (ADR-002 WP-1).</b> The handler writes no IP table. IP's W3 is the one owner of the renewal row and its invariants (one
/// open period per right, the period not already recorded, the owner rule, the right active, and provider scope "off", which IP adds to W3);
/// the handler maps W3's answer. The W3 members it calls are IL-pinned to <see cref="RaiseAsync"/> (<c>IpRenewalPeriodWriterCallerGuardTests</c>), and
/// the writer comes from DI (IP's factory, <c>IpModule.AddIpModule</c>), never constructed here.</para>
/// <para><b>The answer (<see cref="ResultOf"/>).</b> Every <see cref="IpRenewalWriteOutcome"/> member is mapped by name, with no default branch:
/// Written, Updated and AlreadyWritten are Done, with W3's <see cref="IpRenewalWriteResult.PeriodStanding"/> passed through (task 405c); Refused is a final <see cref="OutcomeApplyResult.Refused"/> with IP's own code (for example
/// <c>ip_renewal.after_abandon</c>); Unavailable (also when the right's family, which a renewal decision needs, is not known) throws
/// <see cref="RaiseRenewalUnavailableException"/>, a handler fault, so the executor
/// releases the claim and the job retries the run, and on the final delivery it is <see cref="OutcomeApplyResult.StillOwed"/> with IP's code:
/// the rest of the plan runs and the run then fails, so a re-drive raises the period; NotDecided, which W3 never answers (it is W5's), is refused with
/// <see cref="Codes.UnexpectedOutcome"/>.</para>
/// <para><b>Guard (task 405n).</b> <see cref="RaiseAsync"/> takes a <see cref="RenewalWriteProof"/>: the right's lease was held and the plan's inputs were
/// equal when <see cref="RenewalRightGuard"/> gave it. W3 writes only while the period's row is in the state the proof carries, which was read before those
/// inputs; a row that changed since is W3's Unavailable (<c>ip_renewal.changed</c>), and the next delivery goes through the guard again.
/// <see cref="ApplyAsync"/> always faults.</para>
/// <para><b>Standing instruction (task 405f).</b> The intent's standing decision goes to W3 as planned. None means "not known", never "no instruction".</para>
/// <para><b>Idempotent.</b> Two deliveries of one run may both reach <see cref="RaiseAsync"/>. W3's row id is deterministic per (right, design
/// item, period), a create never overwrites, and a re-send with the same values is AlreadyWritten, so a second delivery writes nothing.</para>
/// <para><b>Paid by another channel (task 405b part 2, ruling R3.3).</b> A plan creates no Tasks for a period it plans as paid by another channel, and IP
/// raises nothing for one W3 wrote so. <see cref="RaiseAsync"/> therefore records its Completed Action itself, under the run's own Action, keyed by the period, with the period's due date as the base
/// date (<see cref="RecordPaidElsewhereAsync"/>). That evaluation plans the next period. The chain ends: one completion Action per period, and W3 takes no
/// period above <see cref="IpRenewalRowId.MaxPeriod"/>. What IP holds is what its row says (<see cref="IpRenewalRowReader"/>), read after W3 applied: W3
/// sets the outcome only when it creates the row, so a period written earlier as open stays open, whatever the plan says now. Then W3's answer
/// stands: nothing is recorded, the code is logged (<see cref="Codes.NotPaidElsewhere"/>), and the period stays an ordinary open one that its own close or
/// payment completes. The same for a row that is missing or not this application's own. A row that cannot be read, or a record that cannot be made now, is
/// retried like W3's own Unavailable; W3 then answers AlreadyWritten and the same claim is resumed. On the final delivery it is still
/// owed (<see cref="OutcomeApplyResult.StillOwed"/>): the run fails, and its re-drive records it. A row that is stated as closed by mistake
/// (<see cref="RenewalMistakeStatements"/>, task 405ad) does not count as paid: W3's answer stands and nothing is recorded; the settling raise records the
/// Action of the true outcome.</para>
/// <para><b>Identity.</b> Background only: this runs inside <c>rules.evaluate</c> as the BFF's managed identity. W3 takes no principal and
/// records the application as the writer (OQ-2). No new identity, privilege or app user.</para>
/// <para><b>Gates.</b> No draft form (<see cref="CanDraft"/> false): Auto applies; Draft and Confirm are held for confirmation and Manual is a
/// review item, by the executor, which never calls this handler for them.</para>
/// <para><b>Office zone (uac-r2 405 binding).</b> <see cref="OfficeZoneOf"/> resolves the period's office zone from trusted release data only,
/// as the executor does for the period's due-date Task, and passes its <c>ZoneId</c> to <see cref="IpRenewalPeriod.FromIntent"/> (IP task 064h).
/// That is the only source of the zone: never the intent's payload. No zone (a code instead) reaches W3 as null, and W3 still writes the period.</para>
/// <para><b>Not here (task 405c).</b> A monitor-only right's instruction Task is a separate CreateTask intent the planner emits; dropping it
/// needs a scope fact the planner reads.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: IP's W3 writer (the renewal row's one owner) and the executor's
/// closed handler registry (intent dispatch). (2) Extension: this is the per-kind handler that registry leaves to a task; it calls W3 unchanged,
/// with no new service, interface or endpoint. (3) Cost of doing nothing: every RaiseRenewal intent ends HeldNoHandler, so no renewal period
/// ever reaches the IP record (FR-04, FR-18).</para>
/// </remarks>
internal sealed class RaiseRenewalHandler : IRenewalOutcomeHandler
{
    /// <summary>The engine's own codes for a RaiseRenewal intent (ADR-015). Each fits <c>sprk_errorcode</c> (50). IP's codes pass through as IP gave them.</summary>
    internal static class Codes
    {
        /// <summary>W3 answered an outcome it never gives (NotDecided is W5's): refused for good, never guessed at.</summary>
        public const string UnexpectedOutcome = "rules.renewal.unexpected_outcome";

        /// <summary>The switch is off, and a caller reached <see cref="RaiseAsync"/> without the registry (defence in depth): refused, W3 not called.</summary>
        public const string SwitchedOff = "rules.exec.ip_renewals_off";

        /// <summary>Paid by another channel: IP's row of the period could not be read, so its completion is not recorded yet: retried.</summary>
        public const string RowUnavailable = "rules.renewal.row_unavailable";

        /// <summary>Logged only. Paid by another channel: IP has no row of the period. Nothing recorded; W3's answer stands.</summary>
        public const string RowMissing = "rules.renewal.row_missing";

        /// <summary>Logged only. Paid by another channel: IP's row of the period is not one this application created for this right and period, or its outcome is a value this version does not know. Nothing recorded;
        /// W3's answer stands.</summary>
        public const string RowUntrusted = "rules.renewal.row_untrusted";

        /// <summary>Logged only. The plan says paid by another channel and IP's row holds another outcome, or none yet. Nothing recorded; the row is left as it
        /// is and W3's answer stands.</summary>
        public const string NotPaidElsewhere = "rules.renewal.not_paid_elsewhere";

        /// <summary>Logged only. IP's row says paid by another channel, and that is stated as a mistake (task 405ad). Nothing recorded; W3's answer stands.</summary>
        public const string MistakeStated = "rules.renewal.mistake_stated";

        /// <summary>Whether the period is stated as closed by mistake could not be read, so its completion is not recorded yet: retried.</summary>
        public const string MistakeUnavailable = "rules.renewal.mistake_unavailable";

        /// <summary>Every code, for the length test.</summary>
        internal static readonly IReadOnlyList<string> All =
            [UnexpectedOutcome, SwitchedOff, RowUnavailable, RowMissing, RowUntrusted, NotPaidElsewhere, MistakeStated, MistakeUnavailable];
    }

    private const int NameMaxLength = 200;

    private readonly IGenericEntityService _dataverse;
    private readonly IpRenewalPeriodWriter _writer;
    private readonly CompletionActionEnqueuer _actions;
    private readonly RenewalMistakeStatements _mistakes;
    private readonly ILogger<RaiseRenewalHandler> _logger;

    public RaiseRenewalHandler(
        IGenericEntityService dataverse, IpRenewalPeriodWriter writer, CompletionActionEnqueuer actions, RenewalMistakeStatements mistakes, IOptions<IpRenewalsOptions> options,
        ILogger<RaiseRenewalHandler> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _mistakes = mistakes ?? throw new ArgumentNullException(nameof(mistakes));
        IsEnabled = (options ?? throw new ArgumentNullException(nameof(options))).Value.Enabled;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public IntentKind Kind => IntentKind.RaiseRenewal;

    /// <inheritdoc />
    public bool CanDraft => false;

    /// <inheritdoc />
    public bool IsEnabled { get; }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = Intent(context);
        var name = $"Renewal: period {PeriodText(intent)} ({intent.Rule.RuleKey})";
        return new Dictionary<string, object?>(StringComparer.Ordinal) { [PlanExecutor.NameColumn] = name.Length > NameMaxLength ? name[..NameMaxLength] : name };
    }

    /// <summary>
    /// Never applies: a renewal is raised only through <see cref="RaiseAsync"/>, which needs the guard's proof (task 405n). A caller that has none is a
    /// fault, so it cannot be a way round.
    /// </summary>
    public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct) =>
        throw new InvalidOperationException("A renewal period is raised only with the guard's proof.");

    /// <summary>
    /// Builds the period from the intent and the run, and writes it through W3 with the row state <paramref name="proof"/> carries. The ONE caller of W3's
    /// write and of the payload's factory (<c>IpRenewalPeriodWriterCallerGuardTests</c>). The proof must be for this run, right, rule and period; using it
    /// renews the right's lease.
    /// </summary>
    /// <exception cref="RenewalGuardUnavailableException">The lease is no longer held: W3 is not called and the run is retried.</exception>
    public async Task<OutcomeApplyResult> RaiseAsync(OutcomeContext context, RenewalWriteProof proof, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(proof);
        var intent = Intent(context);
        var request = context.Request;

        if (!IsEnabled)
        {
            _logger.LogWarning("[RULES-RENEWAL] run {RunId}: intent {IntentId} refused ({Code}): right={RightId}.",
                request.RunId, intent.IntentId, Codes.SwitchedOff, request.RightId);
            return OutcomeApplyResult.Refused(Codes.SwitchedOff);
        }

        // The right is the job-verified one (the Action's own, checked against the payload); the release and run are the run's. The office zone
        // is resolved from trusted release data only (uac-r2 405 binding), never from the payload.
        var zone = OfficeZoneOf(request, intent);
        if (zone.Code == PlanExecutor.OfficeZoneCalendarsUnavailableCode)
        {
            _logger.LogWarning("[RULES-RENEWAL] run {RunId}: intent {IntentId} waits for the calendars of its release ({Code}): right={RightId}.",
                request.RunId, intent.IntentId, zone.Code, request.RightId);
            return UnavailableOf(zone.Code, request.FinalDelivery);
        }

        var period = IpRenewalPeriod.FromIntent(intent, request.RightId, request.ReleaseId, request.RunId, officeZoneId: zone.ZoneId);

        var expected = await proof.SpendAsync(request.RightId, request.RunId, intent.Rule.RuleKey, intent.PeriodNumber, ct).ConfigureAwait(false)
                       ?? throw new InvalidOperationException("A renewal period is raised only with the state of its row.");
        var result = await _writer.WriteAsync(period, expected, ct).ConfigureAwait(false);

        var answer = ResultOf(result, request.FinalDelivery);
        if (answer.Applied)
        {
            _logger.LogInformation(
                "[RULES-RENEWAL] run {RunId}: intent {IntentId} written to IP ({Outcome}, {Code}): right={RightId} renewal={RenewalId}.",
                request.RunId, intent.IntentId, result.Outcome, result.Code, request.RightId, result.RenewalId);
        }
        else if (answer.FailsRun)
        {
            _logger.LogWarning(
                "[RULES-RENEWAL] run {RunId}: intent {IntentId} is still owed after the final delivery ({Outcome}, {Code}): right={RightId} renewal={RenewalId}; the run fails.",
                request.RunId, intent.IntentId, result.Outcome, answer.Code, request.RightId, result.RenewalId);
        }
        else
        {
            _logger.LogWarning(
                "[RULES-RENEWAL] run {RunId}: intent {IntentId} refused ({Outcome}, {Code}): right={RightId} renewal={RenewalId}.",
                request.RunId, intent.IntentId, result.Outcome, answer.Code, request.RightId, result.RenewalId);
        }

        if (!answer.Applied || intent.PaidOtherChannel != true)
            return answer;
        try
        {
            return await RecordPaidElsewhereAsync(request, intent, answer, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (request.FinalDelivery && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            // A fault of the record or of the queue on the final delivery: still owed like every other one there, so the rest of the plan runs.
            _logger.LogWarning("[RULES-RENEWAL] run {RunId}: intent {IntentId}: its completion Action is not recorded ({ExceptionType}, {Code}): right={RightId}.",
                request.RunId, intent.IntentId, ex.GetType().Name, ExecutorCodes.HandlerFault, request.RightId);
            return OutcomeApplyResult.StillOwed(ExecutorCodes.HandlerFault);
        }
    }

    /// <summary>
    /// Records the completion Action of a period IP holds as paid by another channel (see the class remarks), once IP's own row of the period says so. Only
    /// <see cref="RaiseAsync"/> calls it, after the switch and W3; <paramref name="written"/> (W3's own answer, with the period's standing) is the answer unless the record failed. Nothing
    /// here changes IP's row.
    /// </summary>
    private async Task<OutcomeApplyResult> RecordPaidElsewhereAsync(
        PlanExecutionRequest request, RaiseRenewalIntent intent, OutcomeApplyResult written, CancellationToken ct)
    {
        var row = await IpRenewalRowReader.ReadAsync(_dataverse, request.RightId, intent.PeriodNumber, await ApplicationIdAsync(ct).ConfigureAwait(false), ct)
            .ConfigureAwait(false);
        switch (row.State)
        {
            case IpRenewalRowState.Found when row.Outcome == IpFactCodes.OutcomePaidOtherChannel:
                break;
            case IpRenewalRowState.Found:
                return AsWritten(Codes.NotPaidElsewhere);
            case IpRenewalRowState.Missing:
                return AsWritten(Codes.RowMissing);
            case IpRenewalRowState.Untrusted:
                return AsWritten(Codes.RowUntrusted);
            default:
                _logger.LogWarning("[RULES-RENEWAL] run {RunId}: right={RightId}: IP's renewal row could not be read ({ExceptionType}).",
                    request.RunId, request.RightId, row.FaultType);
                return NotRecorded(Codes.RowUnavailable, retry: true);
        }

        switch (await _mistakes.OfPeriodAsync(request.RightId, intent.PeriodNumber, ct).ConfigureAwait(false))
        {
            case RenewalMistake.NotStated:
                break;
            case RenewalMistake.Stated:
                return AsWritten(Codes.MistakeStated);
            default:
                return NotRecorded(Codes.MistakeUnavailable, retry: true);
        }

        var action = await _actions.ResolvePeriodActionAsync(
            request.ReleaseId, intent.Rule.RuleKey, intent.Rule.Version, ContentCompletionOutcome.Completed, ct).ConfigureAwait(false);
        if (action.TypeCode is not { } typeCode)
            return NotRecorded(action.Code!, action.Retry);

        var stamp = new EngineEventStamp(
            intent.Rule.RuleKey, intent.Rule.Version.ToString(CultureInfo.InvariantCulture), request.ReleaseId, intent.Rule.ContentHash);
        var recorded = await _actions.RecordPeriodAsync(
            new RenewalPeriodCompletion(request.ActionEventId, request.RightId, intent.PeriodNumber, typeCode, intent.DueDate, stamp, intent.IntentId),
            request.CorrelationId, ct).ConfigureAwait(false);
        if (recorded.Code == CompletionCodes.DeletedByPerson)
        {
            // Task 405an: it was recorded and a person deleted it since. The period stands as IP has it, and a refusal here would give the period's own claim back.
            _logger.LogWarning("[RULES-RENEWAL] run {RunId}: intent {IntentId}: a person deleted its completion Action ({Code}), so it is not recorded again: right={RightId}.",
                request.RunId, intent.IntentId, recorded.Code, request.RightId);
            return written;
        }

        return recorded.State is CompletionRecordState.Enqueued or CompletionRecordState.AlreadyRecorded
            ? written
            : NotRecorded(recorded.Code ?? Codes.UnexpectedOutcome, recorded.State == CompletionRecordState.Unavailable);

        OutcomeApplyResult AsWritten(string code)
        {
            _logger.LogWarning("[RULES-RENEWAL] run {RunId}: intent {IntentId}: IP's row does not count as paid by another channel, so no completion Action is recorded ({Code}): right={RightId}.",
                request.RunId, intent.IntentId, code, request.RightId);
            return written;
        }

        OutcomeApplyResult NotRecorded(string code, bool retry)
        {
            _logger.LogWarning("[RULES-RENEWAL] run {RunId}: intent {IntentId}: its completion Action is not recorded ({Code}): right={RightId}.",
                request.RunId, intent.IntentId, code, request.RightId);
            if (!retry)
                return OutcomeApplyResult.Refused(code);

            // Task 405c's rule for the period row holds for its completion too: still owed after the final delivery, so the run ends Failed.
            return UnavailableOf(code, request.FinalDelivery);
        }
    }

    /// <summary>This application's own id, or empty when it cannot be read now (the row reader then answers Unreadable).</summary>
    private async Task<Guid> ApplicationIdAsync(CancellationToken ct)
    {
        try
        {
            return await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Guid.Empty;
        }
    }

    /// <summary>
    /// Nothing to undo here: the executor calls this after a refusal or a fault, and the W3 row is IP's. IP owns undoing its own rows
    /// (<c>UndoService</c>: "the IP renewal rows a completion raises through W3 are the IP module's to undo"). A W3 refusal
    /// wrote nothing, or leaves the row as W3 stored it when W5 then refused the period's decision. An Unavailable may have a stored period behind it: <c>standing_pending</c> has one, and W3 can't tell whether a create whose
    /// answer was lost landed (<c>changed</c>, <c>unavailable</c>). That row is right as it stands and the next delivery judges it, so there is
    /// never an effect of this handler's own to undo. The executor then releases the claim.
    /// </summary>
    public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// The executor's answer for one W3 result. Every <see cref="IpRenewalWriteOutcome"/> member is named and there is no default branch, so a
    /// member IP adds fails the build (CS8509, an error under <c>-warnaserror</c>) until it is mapped here. Only CS8524 (a cast integer that
    /// names no member) is silenced: such a value throws <see cref="System.Runtime.CompilerServices.SwitchExpressionException"/>, a handler
    /// fault, never a guessed answer. Unavailable on the FINAL delivery (task 405c, uac-r2 2026-12-22) is <see cref="OutcomeApplyResult.StillOwed"/>
    /// with IP's code, for every period: the period's Tasks wait with it, the rest of the plan runs, and the run then ends Failed, never complete.
    /// This differs from the Notify handlers, whose final delivery is a counted drop (<c>RulesNoticeDelivery</c>): a notice may be dropped, a period may not.
    /// </summary>
    /// <exception cref="RaiseRenewalUnavailableException">W3 answered Unavailable before the final delivery: the run is retried.</exception>
    internal static OutcomeApplyResult ResultOf(IpRenewalWriteResult result, bool finalDelivery)
    {
        ArgumentNullException.ThrowIfNull(result);
#pragma warning disable CS8524 // Unnamed enum values only; every named member is mapped below (CS8509 still fires for a new one).
        return result.Outcome switch
        {
            IpRenewalWriteOutcome.Written => OutcomeApplyResult.Done with { PeriodStanding = result.PeriodStanding, DecidedOn = result.DecidedOn },
            IpRenewalWriteOutcome.Updated => OutcomeApplyResult.Done with { PeriodStanding = result.PeriodStanding, DecidedOn = result.DecidedOn },
            IpRenewalWriteOutcome.AlreadyWritten => OutcomeApplyResult.Done with { PeriodStanding = result.PeriodStanding, DecidedOn = result.DecidedOn },
            IpRenewalWriteOutcome.Refused => OutcomeApplyResult.Refused(result.Code),
            IpRenewalWriteOutcome.Unavailable => UnavailableOf(result.Code, finalDelivery),
            IpRenewalWriteOutcome.NotDecided => OutcomeApplyResult.Refused(Codes.UnexpectedOutcome),
        };
#pragma warning restore CS8524
    }

    /// <summary>What cannot be written now: a fault for the job to retry, and on the final delivery still owed, with the same code.</summary>
    private static OutcomeApplyResult UnavailableOf(string code, bool finalDelivery) =>
        finalDelivery ? OutcomeApplyResult.StillOwed(code) : throw new RaiseRenewalUnavailableException(code);

    /// <summary>
    /// The office zone of the renewal period (uac-r2 405 binding), from trusted release data only: <see cref="PlanExecutor.OfficeZoneOf"/>, the
    /// one resolver, on the intent's own trace (405a review F2: no copy). The CycleSchedule evaluator builds the RaiseRenewal intent's trace from
    /// the due date's trace, the same trace as the period's <c>/due</c> Task, so the period gets that Task's zone. <see cref="RaiseAsync"/> passes
    /// its <c>ZoneId</c> to <c>FromIntent</c> (IP task 064h); a decision with no zone passes null, except one: when the calendars of the plan's release
    /// cannot be read (<see cref="PlanExecutor.OfficeZoneCalendarsUnavailableCode"/>), W3 is not called and the period is retried like W3's own Unavailable,
    /// because W3 stores the zone it is given and null would clear a stored one.
    /// </summary>
    internal static OfficeZoneDecision OfficeZoneOf(PlanExecutionRequest request, RaiseRenewalIntent intent) => PlanExecutor.OfficeZoneOf(request, intent);

    private static string PeriodText(RaiseRenewalIntent intent) =>
        intent.ThroughPeriodNumber is { } through && through != intent.PeriodNumber
            ? string.Create(CultureInfo.InvariantCulture, $"{intent.PeriodNumber}-{through}")
            : intent.PeriodNumber.ToString(CultureInfo.InvariantCulture);

    private static RaiseRenewalIntent Intent(OutcomeContext context) =>
        context.Intent as RaiseRenewalIntent
        ?? throw new InvalidOperationException($"The RaiseRenewal handler was given a {context.Intent.Kind} intent.");
}

/// <summary>
/// W3 answered Unavailable (a lease held, a read or write that faulted, the standing hand-off still pending, or a right whose family is not known, which a renewal decision needs:
/// <see cref="IpRenewalPeriodRules.FamilyUnknownCode"/>): nothing final happened, so
/// <see cref="RaiseRenewalHandler"/> throws this and the executor treats it as a handler fault, releases the intent's claim and fails the run
/// for the job to retry; the re-send finishes what is left. The same when IP's row of a period paid by another channel cannot be read, or its completion
/// Action cannot be recorded, now (task 405b part 2). Carries IP's code, the record's or the handler's; never a message (the executor logs the type only,
/// ADR-015).
/// </summary>
internal sealed class RaiseRenewalUnavailableException : Exception
{
    public RaiseRenewalUnavailableException(string code)
        : base(code) => Code = code;

    /// <summary>IP's retryable code (for example <c>ip_renewal.busy</c>).</summary>
    public string Code { get; }
}
