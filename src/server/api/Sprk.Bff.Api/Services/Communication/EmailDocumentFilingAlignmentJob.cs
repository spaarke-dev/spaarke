using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Scheduling;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 158 (uac-r2 condition j; owner rulings 2026-12-06): the safety net behind task 154's
/// email-document mirror. Every run retries EVERY communication that carries the mirror's retry marker
/// (<see cref="EmailDocumentFilingMirror.PendingMarkerColumn"/>), whenever it was last modified, through
/// <see cref="EmailDocumentFilingMirror.RetryMarkedAsync"/> — a pass with no person and no write of C's filing, under uac-r2
/// gate F1 (<c>NoPersonScope</c> with the marker's pending ids; the marker's prior alone vouches for nothing).
/// </summary>
/// <remarks>
/// <para><b>Component justification</b> (CLAUDE.md §11). <i>Existing</i> — the mirror (<see cref="EmailDocumentFilingMirror"/>)
/// aligns a communication's email documents at the moment its filing is written and, when some cannot be moved, marks C; it
/// owns every per-document rule and write, and <c>SecureChildReconciliationJob</c> is the nearest scheduled sweep (another
/// project's, keyed on recency with its own watermarks). <i>Extension</i> — the mirror runs only when a writer calls it, so
/// nothing brings it back to a marked C; <c>SecureChildReconciliationJob</c> reads recent changes (a marked C that nobody
/// touches again is outside any recency window) and re-owns documents without writing a record lookup, so it cannot become the
/// retry without taking on the mirror's rules; this job is only the marker's reader and calls the mirror's own entry (one
/// owner per invariant, never a second copy of the per-document write). <i>Cost of doing nothing</i> — a communication marked
/// <c>refile_unfinished</c> (a document write that conflicted, a fault, an index outage) keeps its email documents on the old
/// record for good, hidden from external callers behind the marker (<c>CommunicationOpenThreadGate</c>) with nothing to repair
/// it: the email and its Document stay misaligned, which the 2026-11-27 rule forbids.</para>
/// <para><b>Each run</b> lists communications with <c>sprk_documentfilingpending</c> not null, regardless of
/// <c>modifiedon</c>, in id order after a per-instance cursor, at most <see cref="MaxPerRunKey"/> per run (default
/// <see cref="DefaultMaxPerRun"/>), so a communication that stays stuck never starves the others: the cursor moves past it and
/// the pass starts again at the top when the end is reached. For each one the mirror's retry runs in a scope of its own; a
/// per-communication fault is counted and the run continues. The marker is cleared only by the mirror's conditional clear,
/// after its read-back shows every document that follows C aligned; an invalid or overflow marker moves nothing, stays, and
/// the mirror logs an Error naming C (uac-r2 conditions j, rule E).</para>
/// <para><b>Stale markers</b> (condition l). A marker whose <c>since</c> is older than <see cref="RetryWindowMinutesKey"/>
/// (default <see cref="DefaultRetryWindowMinutes"/>) is counted and logged at Warning with the communication ids (capped at
/// <see cref="MaxListedIds"/> in the log and the report): the retry has not cleared it in that long, so a person should look.</para>
/// <para><b>Write switch.</b> <see cref="WritesEnabledKey"/> fails closed (#3876): only a value that parses to <c>true</c> lets the
/// run write; absent, empty, <c>false</c> or unrecognised (logged at Warning), the run only reports — it lists and classifies the
/// markers by reading them and calls nothing that writes.</para>
/// <para><b>Result</b> (<see cref="JobRunResult.ResultJson"/> of the scheduled tick, ids and counts only): <c>examined</c>, <c>retried</c> (the mirror
/// was run), <c>aligned</c> (no marker left on C), <c>stillPending</c> (the marker stays, valid), <c>invalid</c> (invalid or
/// overflow marker), <c>stale</c> (an old marker the run did not clear), and <c>failed</c> (the retry threw, so C's state is unknown; counted apart from
/// <c>stillPending</c> so a fault is never read as an ordinary pending marker), and <c>parked</c> (task 158 fix round 3: a marked
/// row that is not a confirmed email now, decided from the listing: not retried, nothing written, its marker kept for the confirm
/// that brings it back). In report mode <c>retried</c> and
/// <c>aligned</c> are 0 and <c>stillPending</c> counts the valid markers a run would retry.</para>
/// <para><b>ADR-036 A1.</b> Rule 1: the scheduler's lease. Rule 2: no state but the cursor; each run reads the markers afresh.
/// Rule 3: the unit of work is the marker itself, claimed by observed state — the mirror's document writes are conditional on
/// each row version and its marker clear on C's, so a re-run (or a second instance after a lease handover) writes nothing twice
/// and a communication already cleared is not listed. Rule 4: a listing that cannot be read is a FAILED run (never "nothing to
/// do"); a per-communication fault is counted and the run continues, so the job never throws — the next tick, two minutes on,
/// is the retry. Rule 5: one heartbeat per attempt. Rule 6: <c>AddScheduledJob</c> in <c>CommunicationModule</c>, beside the
/// mirror.</para>
/// <para><b>Placement</b> (ADR-052; CLAUDE.md §10): in the BFF on the in-process scheduler — a BFF-owned marker on a BFF-owned
/// column, written by the BFF identity, low volume (markers exist only after an unfinished re-file). No new package, store
/// or host; the manual run route is described with the manual run (<c>EmailDocumentFilingAlignmentJob.ManualRun.cs</c>). It lists through the app-only
/// <see cref="IGenericEntityService"/> and takes the mirror from a scope of its own per communication (the mirror is Scoped).</para>
/// </remarks>
public sealed partial class EmailDocumentFilingAlignmentJob : IScheduledJob
{
    /// <summary>Stable job id — the admin trigger, status and history routes (and task 158's manual run route) key off it.</summary>
    public const string JobIdConstant = "email-document-filing-alignment";

    /// <summary>Every 2 minutes.</summary>
    internal const string DefaultCronSchedule = "*/2 * * * *";

    /// <summary>Communications retried per run (<c>EmailDocumentFilingAlignment__MaxPerRun</c>).</summary>
    public const string MaxPerRunKey = "EmailDocumentFilingAlignment:MaxPerRun";

    /// <summary>Minutes a marker may stay before it is reported as stale (<c>EmailDocumentFilingAlignment__RetryWindowMinutes</c>).</summary>
    public const string RetryWindowMinutesKey = "EmailDocumentFilingAlignment:RetryWindowMinutes";

    /// <summary>
    /// The write switch (<c>EmailDocumentFilingAlignment__WritesEnabled</c>). Fails closed (#3876): only <c>true</c> lets a run
    /// write; absent, empty, <c>false</c> or unrecognised = the run only reports (<see cref="WritesEnabled"/>).
    /// </summary>
    public const string WritesEnabledKey = "EmailDocumentFilingAlignment:WritesEnabled";

    /// <summary>
    /// #3876: whether <see cref="WritesEnabledKey"/> lets this job write — <see langword="true"/> only for a value that parses to
    /// <c>true</c>. Absent, empty or <c>false</c> is off; any other value is off too, with a Warning (naming the key, not the value),
    /// so a typo such as <c>0</c> or <c>no</c> never leaves writes on. The one reading of the switch: the scheduled retry, the
    /// manual run and the manual run route all ask it. Task 158 fix round 3: an ABSENT key is logged once per process at
    /// Information ("writes are off because the key is not set"), so an environment that never set it can see why the retry
    /// only reports; <paramref name="absentLogged"/> is that once (the process-wide one unless a caller passes its own).
    /// </summary>
    public static bool WritesEnabled(IConfiguration configuration, ILogger? logger = null) =>
        WritesEnabled(configuration, logger, AbsentLoggedOnce);

    internal static bool WritesEnabled(IConfiguration configuration, ILogger? logger, Once absentLogged)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(absentLogged);
        var value = configuration[WritesEnabledKey];
        if (bool.TryParse(value, out var enabled))
            return enabled;

        if (!string.IsNullOrWhiteSpace(value))
        {
            logger?.LogWarning(
                "{Key} holds a value that is neither true nor false; writes are off (fail closed).", WritesEnabledKey);
        }
        else if (value is null && logger is not null && absentLogged.First())
        {
            logger.LogInformation("Email-document filing: writes are off because {Key} is not set.", WritesEnabledKey);
        }

        return false;
    }

    /// <summary>The process-wide once for the "not set" Information line.</summary>
    private static readonly Once AbsentLoggedOnce = new();

    /// <summary>True for the first caller only (thread-safe).</summary>
    internal sealed class Once
    {
        private int _done;

        public bool First() => Interlocked.Exchange(ref _done, 1) == 0;
    }

    internal const int DefaultMaxPerRun = 50;

    /// <summary>The most communications one run retries, whatever is configured (each pass reads up to 500 documents).</summary>
    internal const int MaxPerRunCeiling = 200;

    internal const int DefaultRetryWindowMinutes = 30;

    /// <summary>Each id list in the report and the Warning holds at most this many ids; all are counted.</summary>
    internal const int MaxListedIds = 50;

    internal const string StatusOk = "ok";
    internal const string StatusPartial = "partial";
    internal const string StatusError = "error";
    internal const string StatusCancelled = "cancelled";

    internal const string LogPrefix = "[EMAIL-FILING-ALIGNMENT]";

    private const string CommunicationTable = "sprk_communication";
    private const string CommunicationPk = "sprk_communicationid";
    private const string AssociationStatusColumn = "sprk_associationstatus"; // (CommunicationTypeColumn: ManualRun.cs)

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EmailDocumentFilingAlignmentJob> _logger;

    /// <summary>The last communication of the previous run of this pass; null = the next run starts the pass.</summary>
    private Guid? _cursor;

    public EmailDocumentFilingAlignmentJob(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<EmailDocumentFilingAlignmentJob> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string JobId => JobIdConstant;

    /// <inheritdoc />
    public string DisplayName => "Email Document Filing Alignment";

    /// <inheritdoc />
    public string Description =>
        "Retries every communication that carries the email-document mirror's retry marker, whenever it was last modified: a "
        + "pass with no person that moves only the documents the marker lists (or that are filed to exactly the communication's "
        + "records), clears the marker once they are aligned, and reports markers older than the retry window. Runs every 2 "
        + "minutes; report-only unless " + WritesEnabledKey + " is true.";

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Task 158 part 2C2: an administrator's manual run (the typed route's value) is the backfill pass, not the marker retry.
        if (ManualRunOf(context) is { } manual)
            return await ExecuteManualAsync(manual, context, cancellationToken).ConfigureAwait(false);

        if (context.Parameters?.ContainsKey(EmailDocumentFilingManualRun.ParameterKey) == true)
        {
            _logger.LogWarning(
                "{Prefix} The run's {Key} parameter was not used: a manual run starts only from the admin route, as a manual run. "
                + "This run is the scheduled retry. trigger={Trigger} correlationId={CorrelationId}",
                LogPrefix, EmailDocumentFilingManualRun.ParameterKey, context.Trigger, context.CorrelationId);
        }

        var started = _timeProvider.GetTimestamp();
        var writes = WritesEnabled(_configuration, _logger);
        var configuredBatch = PositiveInt(_configuration[MaxPerRunKey], DefaultMaxPerRun);
        var batch = Math.Min(configuredBatch, MaxPerRunCeiling);
        var window = TimeSpan.FromMinutes(PositiveInt(_configuration[RetryWindowMinutesKey], DefaultRetryWindowMinutes));
        var report = new AlignmentReport();
        var problems = new List<string>();
        var status = StatusOk;

        try
        {
            await RunAsync(writes, batch, window, report, problems, context, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            status = StatusCancelled;
            problems.Add("Cancelled before the run finished.");
        }
        // A scheduled job's last line of defence: record the failure, never let it escape unrecorded.
        catch (Exception ex)
        {
            status = StatusError;
            problems.Add(ex.Message);
            _logger.LogError(ex, "{Prefix} Run failed. correlationId={CorrelationId}", LogPrefix, context.CorrelationId);
        }

        if (status == StatusOk)
        {
            // ADR-003: a listing that could not be read is a FAILED run, never "nothing to do".
            if (report.EnumerationFailed)
                status = StatusError;
            else if (report.Failed > 0)
                status = StatusPartial;
        }

        if (report.Stale.Count > 0)
        {
            // Condition l: the markers the retry has not cleared within the window. Ids and counts only.
            _logger.LogWarning(
                "{Prefix} {Count} email-document retry marker(s) are older than {WindowMinutes} minutes and are still set: "
                + "communications {CommunicationIds}{More}. correlationId={CorrelationId}",
                LogPrefix, report.Stale.Count, (int)window.TotalMinutes, string.Join(",", report.Stale.Listed),
                report.Stale.Count > report.Stale.Listed.Count ? " (more not listed)" : string.Empty, context.CorrelationId);
        }

        var duration = _timeProvider.GetElapsedTime(started);
        var mode = writes ? "apply" : "report";
        var level = status != StatusOk || report.Stale.Count > 0 || report.Invalid.Count > 0 ? LogLevel.Warning : LogLevel.Information;

        // THE HEARTBEAT (ADR-036 A1 rule 5): one line per attempt, with nothing to do as well. Counts only.
        _logger.Log(
            level,
            "{Prefix} heartbeat status={Status} mode={Mode} examined={Examined} retried={Retried} aligned={Aligned} "
            + "stillPending={StillPending} parked={Parked} invalid={Invalid} stale={Stale} failed={Failed} passComplete={PassComplete} "
            + "attempt={Attempt} durationMs={DurationMs} trigger={Trigger} runId={RunId} correlationId={CorrelationId}",
            LogPrefix, status, mode, report.Examined, report.Retried, report.Aligned, report.StillPending.Count, report.Parked.Count,
            report.Invalid.Count,
            report.Stale.Count, report.Failed, report.PassComplete, context.Attempt, (long)duration.TotalMilliseconds, context.Trigger,
            context.RunId, context.CorrelationId);

        return new JobRunResult(
            Success: status == StatusOk,
            ErrorMessage: problems.Count > 0 ? string.Join(" ", problems) : null,
            ProcessedItems: report.Examined,
            Duration: duration,
            ResultJson: JsonSerializer.Serialize(
                new
                {
                    status,
                    mode,
                    writesEnabled = writes,
                    attempt = context.Attempt,
                    batch = new { configured = configuredBatch, effective = batch, clamped = configuredBatch > batch },
                    retryWindowMinutes = (int)window.TotalMinutes,
                    startAfter = report.StartAfter,
                    endAt = report.EndAt,
                    passComplete = report.PassComplete,
                    enumerationFailed = report.EnumerationFailed,
                    examined = report.Examined,
                    retried = report.Retried,
                    aligned = report.Aligned,
                    stillPending = report.StillPending.Count,
                    parked = report.Parked.Count,
                    invalid = report.Invalid.Count,
                    stale = report.Stale.Count,
                    failed = report.Failed,
                    communications = new
                    {
                        stillPending = report.StillPending.ToJson(),
                        parked = report.Parked.ToJson(),
                        invalid = report.Invalid.ToJson(),
                        stale = report.Stale.ToJson(),
                    },
                },
                ResultJsonOptions));
    }

    private async Task RunAsync(
        bool writes, int batch, TimeSpan window, AlignmentReport report, List<string> problems, JobRunContext context,
        CancellationToken ct)
    {
        report.StartAfter = _cursor;

        IReadOnlyList<Entity> marked;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var entityService = scope.ServiceProvider.GetRequiredService<IGenericEntityService>();
            marked = (await entityService.RetrieveMultipleAsync(BuildMarkedQuery(_cursor, batch), ct).ConfigureAwait(false)).Entities;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            report.EnumerationFailed = true;
            problems.Add($"The communications that carry a retry marker could not be read ({ex.Message}).");
            _logger.LogError(ex, "{Prefix} The marked communications could not be read; the run is FAILED. correlationId={CorrelationId}",
                LogPrefix, context.CorrelationId);
            return;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var communication in marked)
        {
            ct.ThrowIfCancellationRequested();
            report.Examined++;
            report.EndAt = communication.Id;

            var marker = EmailDocumentFilingPendingMarker.Parse(
                communication.GetAttributeValue<string>(EmailDocumentFilingMirror.PendingMarkerColumn));
            var old = marker.State == EmailDocumentFilingPendingMarker.MarkerState.Valid && now - marker.Since > window;

            // Task 158 fix round 3: a marked C that is not a confirmed email (unconfirmed by an Undo, or no email) is PARKED: its
            // marker is kept for the confirm that brings it back. Not retried, nothing written, counted apart from stillPending.
            if (marker.State != EmailDocumentFilingPendingMarker.MarkerState.Absent
                && EmailDocumentFilingMirror.IsParked(communication))
            {
                report.Parked.Add(communication.Id);

                // Task 158 round 6 (item 4, uac-r2 Q1 limit 3): its "unfiled at create" entries are void (C's status changed since
                // the create) and one shot: consumed here, never left to linger or to be honoured should C's binding match again.
                // Only those entries leave the marker (conditional on C's row version); its parked state, prior and pending stay.
                if (writes && marker.State == EmailDocumentFilingPendingMarker.MarkerState.Valid && marker.Created.Count > 0)
                {
                    try
                    {
                        using var scope = _scopeFactory.CreateScope();
                        await scope.ServiceProvider.GetRequiredService<EmailDocumentFilingMirror>()
                            .ConsumeParkedCreateEntriesAsync(communication.Id, marker.Created.Keys.ToArray()).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        _logger.LogWarning(ex,
                            "{Prefix} The unfiled-at-create entries of parked communication {CommunicationId} were not consumed; the "
                            + "next run tries again. correlationId={CorrelationId}", LogPrefix, communication.Id, context.CorrelationId);
                    }
                }

                continue;
            }

            if (!writes)
            {
                if (old)
                    report.Stale.Add(communication.Id);

                // Report only: classified by reading the marker, nothing is written.
                if (marker.State == EmailDocumentFilingPendingMarker.MarkerState.Absent)
                    continue;
                if (marker.State == EmailDocumentFilingPendingMarker.MarkerState.Invalid || marker.Overflow)
                    report.Invalid.Add(communication.Id);
                else
                    report.StillPending.Add(communication.Id);
                continue;
            }

            report.Retried++;
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var mirror = scope.ServiceProvider.GetRequiredService<EmailDocumentFilingMirror>();
                switch (await mirror.RetryMarkedAsync(communication.Id, ct).ConfigureAwait(false))
                {
                    case EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned:
                        report.Aligned++;
                        break;
                    case EmailDocumentFilingMirror.MarkerRetryOutcome.InvalidMarker:
                        report.Invalid.Add(communication.Id);
                        break;
                    case EmailDocumentFilingMirror.MarkerRetryOutcome.Parked:
                        // C was unconfirmed between the listing and the retry: parked, nothing written.
                        report.Retried--;
                        report.Parked.Add(communication.Id);
                        break;
                    default:
                        report.StillPending.Add(communication.Id);
                        if (old)
                            report.Stale.Add(communication.Id);
                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The next run lists the marker again (it was not cleared): count it, say which, and carry on.
                report.Failed++;
                if (old)
                    report.Stale.Add(communication.Id);
                _logger.LogWarning(ex,
                    "{Prefix} The retry of communication {CommunicationId} faulted; its marker stays and the next run tries again. "
                    + "correlationId={CorrelationId}", LogPrefix, communication.Id, context.CorrelationId);
            }
        }

        report.PassComplete = marked.Count < batch;
        _cursor = report.PassComplete ? null : report.EndAt;
    }

    /// <summary>
    /// The next <paramref name="take"/> communications that carry a retry marker (any value, any state, however long ago they
    /// were modified) after <paramref name="after"/>, in id order, with the marker, the type and the association status (task 158
    /// fix round 3: a row that is not a confirmed email is parked, which the run decides from this listing, without a read or a
    /// write of its own).
    /// </summary>
    internal static QueryExpression BuildMarkedQuery(Guid? after, int take)
    {
        var query = new QueryExpression(CommunicationTable)
        {
            ColumnSet = new ColumnSet(
                EmailDocumentFilingMirror.PendingMarkerColumn, CommunicationTypeColumn, AssociationStatusColumn),
            TopCount = take,
        };
        query.Criteria.AddCondition(EmailDocumentFilingMirror.PendingMarkerColumn, ConditionOperator.NotNull);
        if (after is { } cursor)
            query.Criteria.AddCondition(CommunicationPk, ConditionOperator.GreaterThan, cursor);

        query.AddOrder(CommunicationPk, OrderType.Ascending);
        return query;
    }

    private static int PositiveInt(string? raw, int fallback) =>
        int.TryParse(raw, out var value) && value > 0 ? value : fallback;

    private sealed class AlignmentReport
    {
        public Guid? StartAfter { get; set; }

        public Guid? EndAt { get; set; }

        public bool PassComplete { get; set; }

        public bool EnumerationFailed { get; set; }

        public int Examined { get; set; }

        public int Retried { get; set; }

        public int Aligned { get; set; }

        public int Failed { get; set; }

        public CountedIds StillPending { get; } = new();

        /// <summary>Task 158 fix round 3: marked rows that are not a confirmed email (their marker is kept, nothing ran).</summary>
        public CountedIds Parked { get; } = new();

        public CountedIds Invalid { get; } = new();

        public CountedIds Stale { get; } = new();
    }

    /// <summary>Every id counted; at most <see cref="MaxListedIds"/> listed.</summary>
    private sealed class CountedIds
    {
        private readonly List<Guid> _listed = [];

        public int Count { get; private set; }

        public IReadOnlyList<Guid> Listed => _listed;

        public void Add(Guid id)
        {
            Count++;
            if (_listed.Count < MaxListedIds)
                _listed.Add(id);
        }

        public object ToJson() => new { total = Count, listed = _listed.Count, communicationIds = _listed };
    }
}
