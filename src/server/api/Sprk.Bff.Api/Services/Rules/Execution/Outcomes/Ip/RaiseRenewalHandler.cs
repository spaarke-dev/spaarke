using System.Globalization;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// The <see cref="IntentKind.RaiseRenewal"/> outcome handler (spaarke-rules-engine-r1 task 405a; FR-04, FR-18; IP fact contract §3.3 W3): the
/// renewal period a cycle plan raises is written to the IP module through IP's own W3 writer, and nowhere else.
/// <see cref="IpRenewalPeriod.FromIntent"/> builds the period from the intent and the run (the job-verified right, the run's release and run
/// id), then <see cref="IpRenewalPeriodWriter.WriteAsync"/> writes the <c>sprk_iprenewal</c> row and the right's next renewal date in one
/// transaction. The renewal's Tasks are not this handler's: they stay the plan's own CreateTask intents (owner decision 2026-12-17).
/// </summary>
/// <remarks>
/// <para><b>One owner (ADR-002 WP-1).</b> The handler writes no IP table. IP's W3 is the one owner of the renewal row and its invariants (one
/// open period per right, the period not already recorded, the owner rule, the right active, and provider scope "off", which IP adds to W3);
/// the handler maps W3's answer. Both W3 members are IL-pinned to <see cref="ApplyAsync"/> (<c>IpRenewalPeriodWriterCallerGuardTests</c>), and
/// the writer comes from DI (IP's factory, <c>IpModule.AddIpModule</c>), never constructed here.</para>
/// <para><b>The answer (<see cref="ResultOf"/>).</b> Every <see cref="IpRenewalWriteOutcome"/> member is mapped by name, with no default branch:
/// Written, Updated and AlreadyWritten are Done; Refused is a final <see cref="OutcomeApplyResult.Refused"/> with IP's own code (for example
/// <c>ip_renewal.after_abandon</c>); Unavailable throws <see cref="RaiseRenewalUnavailableException"/>, a handler fault, so the executor
/// releases the claim and the job retries the run; NotDecided, which W3 never answers (it is W5's), is refused with
/// <see cref="Codes.UnexpectedOutcome"/>.</para>
/// <para><b>Idempotent.</b> Two deliveries of one run may both reach <see cref="ApplyAsync"/>. W3's row id is deterministic per (right, design
/// item, period), a create never overwrites, and a re-send with the same values is AlreadyWritten, so a second delivery writes nothing.</para>
/// <para><b>Identity.</b> Background only: this runs inside <c>rules.evaluate</c> as the BFF's managed identity. W3 takes no principal and
/// records the application as the writer (OQ-2). No new identity, privilege or app user.</para>
/// <para><b>Gates.</b> No draft form (<see cref="CanDraft"/> false): Auto applies; Draft and Confirm are held for confirmation and Manual is a
/// review item, by the executor, which never calls this handler for them.</para>
/// <para><b>Office zone (uac-r2 405 binding).</b> <see cref="OfficeZoneOf"/> resolves the period's office zone from trusted release data only,
/// as the executor does for the period's due-date Task. It is not passed on yet: <see cref="IpRenewalPeriod.FromIntent"/> has no zone parameter
/// until IP task 064h adds it (notes/task-405a-renewal-periods.md).</para>
/// <para><b>Not here (task 405c).</b> A monitor-only right's instruction Task is a separate CreateTask intent the planner emits; dropping it
/// needs a scope fact the planner reads.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: IP's W3 writer (the renewal row's one owner) and the executor's
/// closed handler registry (intent dispatch). (2) Extension: this is the per-kind handler that registry leaves to a task; it calls W3 unchanged,
/// with no new service, interface or endpoint. (3) Cost of doing nothing: every RaiseRenewal intent ends HeldNoHandler, so no renewal period
/// ever reaches the IP record (FR-04, FR-18).</para>
/// </remarks>
internal sealed class RaiseRenewalHandler : IOutcomeHandler
{
    /// <summary>The engine's own codes for a RaiseRenewal intent (ADR-015). Each fits <c>sprk_errorcode</c> (50). IP's codes pass through as IP gave them.</summary>
    internal static class Codes
    {
        /// <summary>W3 answered an outcome it never gives (NotDecided is W5's): refused for good, never guessed at.</summary>
        public const string UnexpectedOutcome = "rules.renewal.unexpected_outcome";

        /// <summary>Every code, for the length test.</summary>
        internal static readonly IReadOnlyList<string> All = [UnexpectedOutcome];
    }

    private const int NameMaxLength = 200;

    private readonly IpRenewalPeriodWriter _writer;
    private readonly ILogger<RaiseRenewalHandler> _logger;

    public RaiseRenewalHandler(IpRenewalPeriodWriter writer, ILogger<RaiseRenewalHandler> logger)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public IntentKind Kind => IntentKind.RaiseRenewal;

    /// <inheritdoc />
    public bool CanDraft => false;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = Intent(context);
        var name = $"Renewal: period {PeriodText(intent)} ({intent.Rule.RuleKey})";
        return new Dictionary<string, object?>(StringComparer.Ordinal) { [PlanExecutor.NameColumn] = name.Length > NameMaxLength ? name[..NameMaxLength] : name };
    }

    /// <summary>
    /// Builds the period from the intent and the run, and writes it through W3. The ONE caller of both pinned W3 members
    /// (<c>IpRenewalPeriodWriterCallerGuardTests</c>).
    /// </summary>
    public async Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = Intent(context);
        var request = context.Request;

        // The right is the job-verified one (the Action's own, checked against the payload); the release and run are the run's.
        var period = IpRenewalPeriod.FromIntent(intent, request.RightId, request.ReleaseId, request.RunId);
        var result = await _writer.WriteAsync(period, ct).ConfigureAwait(false);

        var answer = ResultOf(result);
        if (answer.Applied)
        {
            _logger.LogInformation(
                "[RULES-RENEWAL] run {RunId}: intent {IntentId} written to IP ({Outcome}, {Code}): right={RightId} renewal={RenewalId}.",
                request.RunId, intent.IntentId, result.Outcome, result.Code, request.RightId, result.RenewalId);
        }
        else
        {
            _logger.LogWarning(
                "[RULES-RENEWAL] run {RunId}: intent {IntentId} refused ({Outcome}, {Code}): right={RightId} renewal={RenewalId}.",
                request.RunId, intent.IntentId, result.Outcome, answer.Code, request.RightId, result.RenewalId);
        }

        return answer;
    }

    /// <summary>
    /// Nothing to undo here: the executor calls this after a refusal or a fault, and the W3 row is IP's. IP owns undoing its own rows
    /// (<c>UndoService</c>: "the IP renewal rows a completion raises through W3 are the IP module's to undo"). A W3 refusal or an
    /// Unavailable wrote nothing, and a written row is Done, so there is never a partial effect of this handler's own to undo. The executor
    /// then releases the claim.
    /// </summary>
    public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// The executor's answer for one W3 result. Every <see cref="IpRenewalWriteOutcome"/> member is named and there is no default branch, so a
    /// member IP adds fails the build (CS8509, an error under <c>-warnaserror</c>) until it is mapped here. Only CS8524 (a cast integer that
    /// names no member) is silenced: such a value throws <see cref="System.Runtime.CompilerServices.SwitchExpressionException"/>, a handler
    /// fault, never a guessed answer.
    /// </summary>
    /// <exception cref="RaiseRenewalUnavailableException">W3 answered Unavailable: retryable, so the run is retried.</exception>
    internal static OutcomeApplyResult ResultOf(IpRenewalWriteResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
#pragma warning disable CS8524 // Unnamed enum values only; every named member is mapped below (CS8509 still fires for a new one).
        return result.Outcome switch
        {
            IpRenewalWriteOutcome.Written => OutcomeApplyResult.Done,
            IpRenewalWriteOutcome.Updated => OutcomeApplyResult.Done,
            IpRenewalWriteOutcome.AlreadyWritten => OutcomeApplyResult.Done,
            IpRenewalWriteOutcome.Refused => OutcomeApplyResult.Refused(result.Code),
            IpRenewalWriteOutcome.Unavailable => throw new RaiseRenewalUnavailableException(result.Code),
            IpRenewalWriteOutcome.NotDecided => OutcomeApplyResult.Refused(Codes.UnexpectedOutcome),
        };
#pragma warning restore CS8524
    }

    /// <summary>
    /// The office zone of the renewal period (uac-r2 405 binding), from trusted release data only: the calendars of the release the plan was
    /// evaluated under (<see cref="PlanExecutionRequest.OfficeZones"/>), for the calendar the period's dates were rolled on. The resolution is
    /// <see cref="PlanExecutor.OfficeZoneOf"/>'s, on the intent's own trace: the CycleSchedule evaluator builds the RaiseRenewal intent's trace
    /// from the due date's trace, the same trace as the period's <c>/due</c> Task, so the period gets that Task's zone. The roll calendars of the
    /// trace decide it; a due date no roll moved takes the plan's calendars; none, an unknown calendar, two zones or an id the pinned-TZDB check
    /// refuses give no zone and a code. Never UTC or the server's zone; never a payload or a user-editable column. Pure.
    /// </summary>
    internal static OfficeZoneDecision OfficeZoneOf(PlanExecutionRequest request, RaiseRenewalIntent intent)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(intent);
        if (request.OfficeZones is not { } zones)
            return new OfficeZoneDecision(null, PlanExecutor.OfficeZoneCalendarsUnavailableCode);

        var rolled = intent.Trace.Steps.Select(step => step.Roll?.CalendarId).OfType<string>().Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal).ToList();
        var calendars = rolled.Count > 0
            ? rolled
            : request.Plan.CalendarVersions.Select(CalendarIdOf).Distinct(StringComparer.Ordinal).ToList();
        if (calendars.Count == 0)
            return new OfficeZoneDecision(null, PlanExecutor.OfficeZoneNoCalendarCode);

        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var calendar in calendars)
        {
            if (!zones.TryGetValue(calendar, out var zone))
                return new OfficeZoneDecision(null, PlanExecutor.OfficeZoneCalendarUnknownCode);
            found.Add(zone);
        }

        if (found.Count != 1)
            return new OfficeZoneDecision(null, PlanExecutor.OfficeZoneAmbiguousCode);
        var id = found.Single();
        return EngineEventColumns.ZoneIdProblem(id) is { } problem ? new OfficeZoneDecision(null, problem) : new OfficeZoneDecision(id, null);
    }

    /// <summary>The calendar id of a plan calendar entry (<c>USPTO 2027.1</c>: the text before the first space), as <see cref="PlanExecutor"/> reads it.</summary>
    private static string CalendarIdOf(string entry)
    {
        var space = entry.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? entry : entry[..space];
    }

    private static string PeriodText(RaiseRenewalIntent intent) =>
        intent.ThroughPeriodNumber is { } through && through != intent.PeriodNumber
            ? string.Create(CultureInfo.InvariantCulture, $"{intent.PeriodNumber}-{through}")
            : intent.PeriodNumber.ToString(CultureInfo.InvariantCulture);

    private static RaiseRenewalIntent Intent(OutcomeContext context) =>
        context.Intent as RaiseRenewalIntent
        ?? throw new InvalidOperationException($"The RaiseRenewal handler was given a {context.Intent.Kind} intent.");
}

/// <summary>
/// W3 answered Unavailable (a lease held, a read or write that faulted, or the standing hand-off still pending): nothing final happened, so
/// <see cref="RaiseRenewalHandler"/> throws this and the executor treats it as a handler fault, releases the intent's claim and fails the run
/// for the job to retry; the re-send finishes what is left. Carries IP's code; never a message (the executor logs the type only, ADR-015).
/// </summary>
internal sealed class RaiseRenewalUnavailableException : Exception
{
    public RaiseRenewalUnavailableException(string code)
        : base(code) => Code = code;

    /// <summary>IP's retryable code (for example <c>ip_renewal.busy</c>).</summary>
    public string Code { get; }
}
