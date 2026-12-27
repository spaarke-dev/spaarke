using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): the follow-up of a changed right. Every five minutes it goes through the open change requests
/// (<see cref="IpProcessingJobStore"/>, job type <see cref="ProcessingJobType.IpFactsChanged"/>), oldest first: it copies a corrected date of a PCT application
/// to the phase rights below it, and tells the rules engine about the changed right and every right that descends from it.
/// </summary>
/// <remarks>
/// <para><b>One row.</b> A row starts a pass, or goes on with the one it is in. At the start of a pass the date is copied
/// (<see cref="IpPctFilingDateCorrection.CopyAsync"/>): the date the PCT application has now, to the phase rights that hold the replaced date or none.
/// Then <see cref="IIpRulesEngineGateway.FactsChangedAsync"/> is called for the changed right first and its descendants after it, in the order of their ids,
/// whatever the rights hold; for the changed right alone when no kind of the row reaches further (<see cref="IpFactsChange.ReachesDescendants"/>). The place is kept in the row after every <see cref="ChunkSize"/> rights and whenever the row is left, on the row's own version.</para>
/// <para><b>The answers.</b> Unavailable, or a call that faults: the row is left at its place until the next run. Refused: the right and the code are noted
/// (<see cref="IpFactsChange.WithRefused"/>) and the pass goes on.</para>
/// <para><b>What names a request</b> to the engine: the right, the change id and the start of the pass. All three are the same when a run goes on with a pass from
/// the stored row. A later pass has another start, and the engine reads the facts again for it. Accepted means that the engine has stored the request durably and
/// reads the facts after that.</para>
/// <para><b>Closing.</b> A row is closed only by a complete pass that started at least <see cref="LateAfter"/> after the row was created and whose copy left
/// nothing over. Any other complete pass is followed by a new one. The replaced date and the place are removed on closing. A closed row with a refused right
/// has the status Failed, any other Completed. A row whose change did not happen, or whose outcome is not known, is closed by the same rule.</para>
/// <para><b>A row that can't finish.</b> From <see cref="RareAfter"/> after the row's creation a new pass starts at most once in <see cref="RareInterval"/>:
/// the start of a complete pass that could not close the row is kept in it (<see cref="IpFactsChange.LastPassOn"/>), and a pass the engine has not answered
/// yet keeps its place. A pass that has told the engine about a right goes on with every run, and one that faulted or met a limit of the run before that is not
/// counted as a pass: the next run starts it. The row stays open and on the administrators' list (<see cref="IpUnfinishedList"/>), which also names the phase
/// rights that hold another date. A person opens such a right, removes what keeps it from being changed or gives it the PCT application's filing date
/// ("Set dates"); the next pass then finds nothing left over and closes the row.</para>
/// <para><b>Rows that can't be used</b> (not created and last modified by this application, or with another content) are counted and left as they are.</para>
/// <para><b>Limits of a run.</b> <see cref="MaxCopiesPerRun"/> copied dates, <see cref="MaxSignalsPerRun"/> rights the engine answered for and
/// <see cref="RunTimeLimit"/>. The tree has no depth limit; a right is visited once, so a circle ends.</para>
/// <para><b>ADR-036 A1.</b> Registered through <c>AddScheduledJob</c>, disabled, and behind <see cref="IpPctFilingDateCorrection.EnabledKey"/>, read at the start
/// of a run. One heartbeat for each attempt. A list of rows that can't be read throws, so the attempt is recorded failed; a row that faults is counted, the
/// others go on, and the run says so. Every step can be repeated.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecalculationJobHandler</c> and the sweeps of the rules engine start from the engine's own
/// Tasks and rules. (2) Extension: none reads the IP module's change requests or copies a date between rights. (3) Cost of doing nothing: the change requests stay
/// open, phase rights a request did not come to keep the earlier date, and the engine is not told about a changed right.</para>
/// <para>ADR-015: ids, codes, counts and exception types are logged, never a date.</para>
/// </remarks>
public sealed class IpFactsChangedJob : IScheduledJob
{
    public const string JobIdConstant = "ip-facts-changed";

    /// <summary>Every five minutes.</summary>
    internal const string DefaultCronSchedule = "*/5 * * * *";

    /// <summary>The per-attempt heartbeat.</summary>
    public static readonly EventId Heartbeat = new(9497, "IpFactsChangedHeartbeat");

    /// <summary>The longest time one call that is on its way can take: the default of the Dataverse client, which the server keeps. The Web API calls take less.</summary>
    internal static readonly TimeSpan LongestCall = TimeSpan.FromMinutes(4);

    /// <summary>
    /// The longest time from before a right's parent is read to the moment the write that was decided on it is stored: the read may be used for
    /// <see cref="IpInternationalFilingDateRule.MaxParentAge"/>, the send may take <see cref="WriteTimeLimit.MaxCommitTime"/>, and the one call that is on its way
    /// then may still be stored. The same for a change request row that is stored before its own change.
    /// </summary>
    internal static readonly TimeSpan LongestWrite = IpInternationalFilingDateRule.MaxParentAge + WriteTimeLimit.MaxCommitTime + LongestCall;

    /// <summary>How far the clocks of this server and of Dataverse may be apart.</summary>
    internal static readonly TimeSpan ClockMargin = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long after its row's creation the pass that closes the row starts at the earliest. It is at least twice <see cref="LongestWrite"/> and
    /// <see cref="ClockMargin"/>: the change itself may be stored after its row, and a right that was checked just before that is written later still.
    /// </summary>
    internal static readonly TimeSpan LateAfter = TimeSpan.FromMinutes(30);

    /// <summary>From this age on a new pass over an open row starts at most once in <see cref="RareInterval"/>.</summary>
    internal static readonly TimeSpan RareAfter = TimeSpan.FromHours(24);

    /// <summary>The least time between the starts of two passes over a row older than <see cref="RareAfter"/>.</summary>
    internal static readonly TimeSpan RareInterval = TimeSpan.FromHours(24);

    /// <summary>From this age on an open row is counted as old.</summary>
    internal static readonly TimeSpan OldAfter = TimeSpan.FromHours(1);

    internal const int ChunkSize = 25;
    internal const int MaxCopiesPerRun = 200;
    internal const int MaxSignalsPerRun = 1000;
    internal static readonly TimeSpan RunTimeLimit = TimeSpan.FromMinutes(4);

    /// <summary>The code that is noted when the engine's own is not a plain code.</summary>
    internal const string OtherRefusalCode = "ip_facts_changed.refused";

    private const int PageSize = 5000;
    private const int InBatchSize = 100;

    private static readonly Regex PlainCode = new(@"^[A-Za-z0-9_.\-]{1,100}\z", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _time;
    private readonly ILogger<IpFactsChangedJob> _logger;

    public IpFactsChangedJob(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time, ILogger<IpFactsChangedJob> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string JobId => JobIdConstant;

    /// <inheritdoc />
    public string DisplayName => "IP Changed Facts Follow-up";

    /// <inheritdoc />
    public string Description =>
        "Copies a corrected filing date of a PCT application to the phase rights below it, and tells the rules engine about changed rights and their descendants. " +
        "Runs only when Ip:PctFilingDateCorrection:Enabled is on.";

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _time.GetTimestamp();
        var counts = new RunCounts();
        try
        {
            if (!IpPctFilingDateCorrection.IsOn(_configuration))
            {
                counts.Off = true;
                return new JobRunResult(true, null, 0, _time.GetElapsedTime(started), Serialize(counts), Skipped: true);
            }

            using var scope = _scopes.CreateScope();
            var entities = scope.ServiceProvider.GetRequiredService<IGenericEntityService>();
            var open = await IpProcessingJobStore.OpenRowsAsync(entities, ProcessingJobType.IpFactsChanged, cancellationToken).ConfigureAwait(false);
            var now = _time.GetUtcNow().UtcDateTime;
            counts.Open = open.Count;
            counts.OlderThanAnHour = open.Count(r => now - r.CreatedOn >= OldAfter);
            counts.NotTrusted = open.Count(r => !r.Trusted);

            var run = new Run(entities, scope.ServiceProvider.GetRequiredService<IIpRulesEngineGateway>(),
                IpPctFilingDateCorrection.WithTypesOnce(ApplicationReads(entities)), counts, () => _time.GetElapsedTime(started) >= RunTimeLimit);
            foreach (var row in open.Where(r => r.Trusted))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (run.TimeIsUp())
                    break;
                try
                {
                    await FollowAsync(row, run, cancellationToken).ConfigureAwait(false);
                    counts.Looked++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    counts.Faulted++;
                    _logger.LogWarning("[IP-FACTS-CHANGED] change {ChangeId} is left for the next run ({ExceptionType})", row.Id, ex.GetType().Name);
                }
            }

            return new JobRunResult(
                Success: counts.Faulted == 0,
                ErrorMessage: counts.Faulted == 0 ? null : $"ip_facts_changed.retry: {counts.Faulted} change request(s) are tried again by the next run.",
                ProcessedItems: counts.Looked,
                Duration: _time.GetElapsedTime(started),
                ResultJson: Serialize(counts));
        }
        finally
        {
            _logger.LogInformation(Heartbeat,
                "[IP-FACTS-CHANGED] heartbeat run={CorrelationId} off={Off} open={Open} olderThanAnHour={OlderThanAnHour} notTrusted={NotTrusted} refused={Refused} "
                + "copied={Copied} otherDate={OtherDate} accepted={Accepted} closed={Closed} faulted={Faulted}",
                context.CorrelationId, counts.Off, counts.Open, counts.OlderThanAnHour, counts.NotTrusted, counts.Refused, counts.Copied, counts.OtherDate,
                counts.Accepted, counts.Closed, counts.Faulted);
        }
    }

    /// <summary>One row, from its place to the end of its pass, or to where this run leaves it.</summary>
    private async Task FollowAsync(IpOpenJobRow open, Run run, CancellationToken ct)
    {
        var answer = await IpProcessingJobStore.ReadAsync(run.Entities, ProcessingJobType.IpFactsChanged, open.Id, ct).ConfigureAwait(false);
        if (answer.Outcome == IpJobRowOutcome.Missing || answer.Row is { Status: not ProcessingJobStatus.Pending })
            return;
        if (answer.Row is not { } row || !IpFactsChange.TryRead(row.Content, out var stored))
        {
            run.Counts.NotTrusted++;
            _logger.LogWarning("[IP-FACTS-CHANGED] change {ChangeId} can't be used and is left as it is | Code: {Code}", open.Id, IpProcessingJobStore.NotTrusted);
            return;
        }

        var change = stored!;
        var now = _time.GetUtcNow();
        var rare = now.UtcDateTime >= open.CreatedOn + RareAfter;
        if (change.Place is null || (rare && change.Place.After is null && now - change.Place.StartedOn >= RareInterval))
        {
            if (rare && now - change.LastPassOn < RareInterval)
                return;

            change = change with { Place = IpFactsPlace.StartingAt(now), Refused = null, MoreRefused = null, LastPassOn = null };
            switch (await CopyAsync(change, run, ct).ConfigureAwait(false))
            {
                case CopyStep.LimitReached:
                    return; // The next run starts the pass again, with fewer rights left.
                case CopyStep.NotAll:
                    change = change with { Place = change.Place with { NotAllCopied = true } };
                    break;
            }
        }

        var pass = new Pass(change, row);
        var walked = pass.Change.Place!.After is not null || await SignalAsync(change.RightId, pass, run, ct).ConfigureAwait(false);
        if (walked && change.ReachesDescendants)
        {
            var after = pass.Change.Place!.After!.Value;
            foreach (var right in await DescendantsAsync(change.RightId, run.Entities, ct).ConfigureAwait(false))
            {
                if (after != change.RightId && IpPctFilingDateCorrection.ByText.Compare(right, after) <= 0)
                    continue;
                if (!(walked = await SignalAsync(right, pass, run, ct).ConfigureAwait(false)))
                    break;
                if (pass.SinceKept >= ChunkSize && !await KeepAsync(pass, pass.Change, ProcessingJobStatus.Pending, run, ct).ConfigureAwait(false))
                    return;
            }
        }

        if (!walked)
        {
            if (pass.SinceKept > 0 || rare)
                await KeepAsync(pass, pass.Change, ProcessingJobStatus.Pending, run, ct).ConfigureAwait(false);
            return;
        }

        var place = pass.Change.Place!;
        if (place.StartedOn.UtcDateTime < open.CreatedOn + LateAfter || place.NotAllCopied == true)
        {
            await KeepAsync(pass, pass.Change with { Place = null, LastPassOn = rare ? place.StartedOn : null }, ProcessingJobStatus.Pending, run, ct)
                .ConfigureAwait(false);
            return;
        }

        var status = pass.Change.Refused is { Count: > 0 } ? ProcessingJobStatus.Failed : ProcessingJobStatus.Completed;
        if (await KeepAsync(pass, pass.Change with { Place = null, ReplacedDate = null }, status, run, ct).ConfigureAwait(false))
            run.Counts.Closed++;
    }

    /// <summary>Tells the engine about one right and moves the place to it. False: the row is left here (no answer, or this run's limit).</summary>
    private async Task<bool> SignalAsync(Guid rightId, Pass pass, Run run, CancellationToken ct)
    {
        if (run.Signals >= MaxSignalsPerRun || run.TimeIsUp())
            return false;

        var outcome = IpFactsChangedOutcome.Unavailable;
        try
        {
            outcome = await run.Engine.FactsChangedAsync(rightId, pass.Row.Id, pass.Change.Place!.StartedOn, pass.Change.PersonId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[IP-FACTS-CHANGED] change {ChangeId}: the engine did not answer for right {RightId} ({ExceptionType})",
                pass.Row.Id, rightId, ex.GetType().Name);
        }

        switch (outcome.Kind)
        {
            case IpFactsChangedOutcomeKind.Accepted:
                run.Counts.Accepted++;
                break;
            case IpFactsChangedOutcomeKind.Refused:
                var code = outcome.Code is { } given && PlainCode.IsMatch(given) ? given : OtherRefusalCode;
                pass.Change = pass.Change.WithRefused(rightId, code);
                run.Counts.Refused++;
                _logger.LogWarning("[IP-FACTS-CHANGED] change {ChangeId}: the engine refused right {RightId} | Code: {Code}", pass.Row.Id, rightId, code);
                break;
            default:
                return false;
        }

        run.Signals++;
        pass.SinceKept++;
        pass.Change = pass.Change with { Place = pass.Change.Place! with { After = rightId } };
        return true;
    }

    /// <summary>Stores what the row says now, on its version. False: somebody else changed the row, and this run leaves it.</summary>
    private async Task<bool> KeepAsync(Pass pass, IpFactsChange change, ProcessingJobStatus status, Run run, CancellationToken ct)
    {
        var content = change.ToContent();
        if (status == pass.Row.Status && string.Equals(content, pass.Row.Content, StringComparison.Ordinal))
            return true;
        if (await IpProcessingJobStore.MoveOnAsync(run.Entities, ProcessingJobType.IpFactsChanged, pass.Row, content, status, ct).ConfigureAwait(false) is not { } now)
        {
            _logger.LogWarning("[IP-FACTS-CHANGED] change {ChangeId} was changed meanwhile and is left as it is", pass.Row.Id);
            return false;
        }

        pass.Row = now;
        pass.SinceKept = 0;
        return true;
    }

    // =====================================================================================
    // The copy, as the application
    // =====================================================================================

    private enum CopyStep
    {
        /// <summary>Some rights could not be read or written; the pass does not close the row. The default.</summary>
        NotAll = 0,

        /// <summary>No right is left that should get the date.</summary>
        Done,

        /// <summary>This run copied as many dates as it may.</summary>
        LimitReached,
    }

    private async Task<CopyStep> CopyAsync(IpFactsChange change, Run run, CancellationToken ct)
    {
        if (!change.Kinds.Contains(IpFactsChangeKind.FilingDate))
            return CopyStep.Done;

        var typeColumn = IpFilingTypeReader.LookupSelect(IpIdentity.FilingTypeColumn);
        try
        {
            // The right as it is now: only a PCT application's date is copied, and only the one it has.
            var limit = WriteTimeLimit.Starting(_time, IpInternationalFilingDateRule.MaxParentAge);
            var (state, right) = await IpFilingTypeReader.ReadRowAsync(run.Read, IpFamilyInvariant.RightTable, change.RightId,
                [typeColumn, IpBaseDateMap.FilingDateColumn], ct).ConfigureAwait(false);
            if (state == IpRecordReadState.Missing)
                return CopyStep.Done;
            if (state != IpRecordReadState.Read
                || await IpPctFilingDateCorrection.IsPctApplicationAsync(run.Read, IpFilingTypeReader.LookupOf(right!, IpIdentity.FilingTypeColumn), ct)
                    .ConfigureAwait(false) is not { } isPct)
            {
                return CopyStep.NotAll;
            }

            if (!isPct)
                return CopyStep.Done;
            if (!TryDateOf(right!, out var date))
                return CopyStep.NotAll;

            var copy = new IpDateToCopy(change.RightId, date, change.ReplacedDate, change.PersonId);
            var below = await BelowAsync([change.RightId], [IpIdentity.FilingTypeColumn, IpBaseDateMap.FilingDateColumn], run.Entities, ct).ConfigureAwait(false);
            var all = CopyStep.Done;
            foreach (var row in below.OrderBy(r => r.Id, IpPctFilingDateCorrection.ByText))
            {
                var phase = await IpInternationalFilingDateRule.IsPhaseRightAsync(
                    run.Read, IpFilingTypeReader.LookupOf(row, IpIdentity.FilingTypeColumn), ct).ConfigureAwait(false);
                if (phase == false)
                    continue;
                if (phase is null || !TryDateOf(row, out var held))
                {
                    all = CopyStep.NotAll;
                    continue;
                }

                var settled = IpPctFilingDateCorrection.Settled(held, copy);
                if (settled is not null)
                {
                    if (settled == IpDateCopyOutcome.OtherDate)
                        run.Counts.OtherDate++;
                    continue;
                }

                if (run.Copies >= MaxCopiesPerRun || run.TimeIsUp())
                    return CopyStep.LimitReached;
                switch (await IpPctFilingDateCorrection.CopyAsync(run.Read, run.Entities, row.Id, copy, limit, _logger, ct).ConfigureAwait(false))
                {
                    case IpDateCopyOutcome.Followed:
                        run.Copies++;
                        run.Counts.Copied++;
                        break;
                    case IpDateCopyOutcome.NotYet:
                        all = CopyStep.NotAll;
                        break;
                }
            }

            return all;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[IP-FACTS-CHANGED] the rights below {RightId} could not all be read ({ExceptionType})", change.RightId, ex.GetType().Name);
            return CopyStep.NotAll;
        }
    }

    private static bool TryDateOf(Entity right, out DateOnly? date) =>
        IpInternationalFilingDate.TryReadDate(right.Attributes.TryGetValue(IpBaseDateMap.FilingDateColumn, out var value) ? value : null, out date);

    // =====================================================================================
    // The rights, read as the application
    // =====================================================================================

    /// <summary>Every right that descends from <paramref name="rightId"/>, once each and without it, in the order of their ids.</summary>
    private static async Task<IReadOnlyList<Guid>> DescendantsAsync(Guid rightId, IGenericEntityService entities, CancellationToken ct)
    {
        var seen = new HashSet<Guid> { rightId };
        IReadOnlyList<Guid> level = [rightId];
        while (level.Count > 0)
            level = [.. (await BelowAsync(level, [], entities, ct).ConfigureAwait(false)).Select(r => r.Id).Where(seen.Add)];
        seen.Remove(rightId);
        return IpPctFilingDateCorrection.InOrder(seen);
    }

    private static async Task<List<Entity>> BelowAsync(IReadOnlyList<Guid> parents, string[] columns, IGenericEntityService entities, CancellationToken ct)
    {
        var rows = new List<Entity>();
        foreach (var batch in parents.Chunk(InBatchSize))
        {
            var query = new QueryExpression(IpFamilyInvariant.RightTable)
            {
                ColumnSet = new ColumnSet(columns),
                PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 },
            };
            query.Criteria.AddCondition(IpClassificationRules.ParentColumn, ConditionOperator.In, batch.Cast<object>().ToArray());
            query.AddOrder("sprk_iprightid", OrderType.Ascending);
            while (true)
            {
                var page = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                rows.AddRange(page.Entities);
                if (!page.MoreRecords)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }

        return rows;
    }

    /// <summary>The application's reader in the shape the shared rules take: a lookup asked as <c>_column_value</c> is read by its own name.</summary>
    private static IpRecordLookup ApplicationReads(IGenericEntityService entities) => async (table, id, columns, ct) =>
    {
        try
        {
            return await entities.RetrieveAsync(table, id,
                [.. columns.Select(c => c.StartsWith('_') && c.EndsWith("_value", StringComparison.Ordinal) ? c[1..^"_value".Length] : c)], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    };

    private static string Serialize(RunCounts counts) => JsonSerializer.Serialize(counts, ResultJsonOptions);

    /// <summary>What one run shares between its rows.</summary>
    private sealed class Run(IGenericEntityService entities, IIpRulesEngineGateway engine, IpRecordLookup read, RunCounts counts, Func<bool> timeIsUp)
    {
        public IGenericEntityService Entities => entities;
        public IIpRulesEngineGateway Engine => engine;
        public IpRecordLookup Read => read;
        public RunCounts Counts => counts;
        public Func<bool> TimeIsUp => timeIsUp;
        public int Copies { get; set; }
        public int Signals { get; set; }
    }

    /// <summary>A row while this run is on it: what it will say, the row as stored, and how many rights were signalled since it was stored.</summary>
    private sealed class Pass(IpFactsChange change, IpJobRow row)
    {
        public IpFactsChange Change { get; set; } = change;
        public IpJobRow Row { get; set; } = row;
        public int SinceKept { get; set; }
    }

    /// <summary>The counts of one run (its heartbeat and its result).</summary>
    private sealed class RunCounts
    {
        public bool Off { get; set; }
        public int Open { get; set; }
        public int OlderThanAnHour { get; set; }
        public int NotTrusted { get; set; }
        public int Refused { get; set; }
        public int Looked { get; set; }
        public int Copied { get; set; }
        public int OtherDate { get; set; }
        public int Accepted { get; set; }
        public int Closed { get; set; }
        public int Faulted { get; set; }
    }
}
