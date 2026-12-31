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
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): the follow-up of a changed right. Every five minutes it goes through the open change requests
/// (<see cref="IpProcessingJobStore"/>, job type <see cref="ProcessingJobType.IpFactsChanged"/>), oldest first: it copies a corrected date of a PCT application
/// or a European patent to the rights that take theirs from it, and tells the rules engine about the changed right and every right that descends from it.
/// </summary>
/// <remarks>
/// <para><b>Two settings.</b> A run works when <see cref="IpPctFilingDateCorrection.EnabledKey"/> or <see cref="IpRenewalsOptions.EnabledKey"/> is on. Both are read
/// once, at the start of the run, and the heartbeat and the result say which is on. The engine is told under either. Dates are copied, and Actions moved, under
/// the first alone: with it off a run writes its own change request rows and nothing else (<see cref="CopyAsync"/> has the one gate).</para>
/// <para><b>A row that waits for the setting.</b> With the copy's setting off a row that owes a copy stays open: what is not copied counts as left over, under
/// <see cref="IpPctFilingDateCorrection.SettingOffCode"/>. A row that owes none closes by the usual rule. When nothing but the setting holds a row back
/// (<see cref="IpFactsChange.WaitsForSetting"/>: the engine answered for every right in a pass that started late enough to close it), its next pass starts
/// <see cref="RareInterval"/> after that one, whatever the row's age. The setting may go on in between: the row waits for that pass, which copies and closes it.
/// Nothing is copied before it, except while a younger correction of the same right is open: then every run copies, as for an old row. A row that something else
/// holds back too keeps the rhythm below.</para>
/// <para><b>One row.</b> A row starts a pass, or goes on with the one it is in. At the start of a pass the date is copied
/// (<see cref="IpPctFilingDateCorrection.CopyAsync"/>): the date the changed right has now, to the rights below it that take it and hold the replaced date or none.
/// Then <see cref="IIpRulesEngineGateway.FactsChangedAsync"/> is called for the changed right first and its descendants after it, in the order of their ids,
/// whatever the rights hold; for the changed right alone when no kind of the row reaches further (<see cref="IpFactsChange.ReachesDescendants"/>).
/// The place is kept in the row after every <see cref="ChunkSize"/> rights and whenever the row is left, on the row's own version.</para>
/// <para><b>The copy does not wait for the engine.</b> In a row younger than <see cref="RareAfter"/> every run copies first and then goes on with the walk, while
/// the pass under way is one that can't close the row (it started before <see cref="LateAfter"/>, or left a right without the date), and while the row waits for
/// its next pass. A copy in the middle of a pass never stops its walk.</para>
/// <para><b>Level by level.</b> The phase rights of a PCT application take its date, and the validations and the unitary patent of a European patent take that
/// one's, also when it is itself a phase right. So the copy goes on below a right that others take their date from, but only when that right holds the
/// corrected date now, read there or given by this run. Below one with another date, or one that is not there yet, nothing is written. A validation that has the
/// date and whose creating Action still runs from the replaced one is not done: its Action is moved
/// (<see cref="IpLateActionMove.MoveLateActionAsync"/>), again with every pass until it is.</para>
/// <para><b>The answers.</b> Refused: the right and the code are noted (<see cref="IpFactsChange.WithRefused"/>) and the pass goes on. Unavailable, or a call that
/// faults: the pass goes on past the right and says so (<see cref="IpFactsPlace.NotAllAnswered"/>). <see cref="UnansweredInARow"/> such rights in a row, of one row
/// or of several, mean that the engine is not there: the place stays at the last right before them, and this run tells the engine nothing more. The dates of the
/// other rows are still copied.</para>
/// <para><b>What names a request</b> to the engine: the right, the change id and the start of the pass. All three are the same when a run goes on with a pass from
/// the stored row. A later pass has another start, and the engine reads the facts again for it. Accepted means that the engine has stored the request durably and
/// reads the facts after that.</para>
/// <para><b>Closing.</b> A row is closed only by a complete pass that started at least <see cref="LateAfter"/> after the row was created, whose copy at its start
/// left nothing over on any level and gave no right the date that others take it from (<see cref="SettlesAfter"/>), and in which the engine answered for every
/// right. Any other complete pass is followed by a new one: with the next run, or, when the engine
/// did not answer for every right, at least <see cref="UnansweredInterval"/> after its start. The replaced date and the place are removed on closing. A closed row
/// with a refused right has the status Failed, any other Completed. A row whose change did not happen, or whose outcome is not known, is closed by the same rule.</para>
/// <para><b>Several corrections of one right.</b> A row of a filing date stays open while a younger one of the same right is open, and the pass that closes it
/// starts after that one is closed: a right between the levels can hold the date that only the younger row replaces, and the rights below it the one that only
/// this row replaces. So the rows are closed from the youngest to the oldest. The rows of other rights, rows of other facts and rows that can't be used hold
/// nothing back. Which row is the youngest is taken from the run's list; while the changed right was itself changed so late that the list may not have the row of
/// it, no pass closes a row either (<see cref="Run.ListIsBehind"/>). A row older than <see cref="RareAfter"/> starts no pass while it waits for a younger one,
/// but copies with every run. Its closing pass starts when the younger ones are closed, at the latest at its next daily pass.</para>
/// <para><b>A row that can't finish.</b> From <see cref="RareAfter"/> after the row's creation a new pass starts at most once in <see cref="RareInterval"/>:
/// the start of a complete pass that could not close the row is kept in it (<see cref="IpFactsChange.LastPassOn"/>), and a pass that is under way for that long is
/// given up, at any place, for a new one. Until then it goes on with every run, without copying again. The row stays open and on the administrators' list
/// (<see cref="IpUnfinishedList"/>), which also names the rights that hold another date than the one they take it from. A person opens such a right, removes what
/// keeps it from being changed or gives it that date ("Set dates"); the next pass then finds nothing left over and closes the row. Which rights the copy could
/// not give the date, and why, is in the row and the log (<see cref="IpFactsChange.NotCopied"/>).</para>
/// <para><b>A read that faults</b> while the copy looks for the rights (the changed right, its type, the rights below it, their types) is no pass: nothing is
/// stored, the row counts as faulted, and the next run tries again. What is read but can't be used (a type that isn't there, a date that is no date) leaves the
/// right over, and the walk goes on.</para>
/// <para><b>Rows that can't be used</b> (not created and last modified by this application, or with another content) are counted and left as they are.</para>
/// <para><b>Limits of a run.</b> <see cref="MaxCopiesPerRun"/> copied dates, <see cref="MaxSignalsPerRun"/> rights the engine answered for and
/// <see cref="RunTimeLimit"/>. The copy of one row takes at most <see cref="CopyTimeLimit"/>, looked at before each right after the first. The tree has no depth
/// limit; a right is visited once, so a circle ends.</para>
/// <para><b>Taking turns.</b> A run starts with the row after the last one that had its turn: a row that is cut off by a limit of the run has had it only when it was
/// the run's first, and otherwise comes first in the next run. The copies of a row start after the right that was tried last. Both are kept in memory: the job is
/// one instance per process, and one run of it is made at a time. After a restart the oldest row and the first right come first.</para>
/// <para><b>ADR-036 A1.</b> Registered through <c>AddScheduledJob</c>, disabled, and behind the two settings above. One heartbeat for each attempt. A list of rows
/// that can't be read throws, so the attempt is recorded failed; a row that faults is counted, the others go on, and the run says so. Every step can be
/// repeated.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecalculationJobHandler</c> and the sweeps of the rules engine start from the engine's own
/// Tasks and rules. (2) Extension: none reads the IP module's change requests or copies a date between rights. (3) Cost of doing nothing: the change requests stay
/// open, rights a request did not come to keep the earlier date, and the engine is not told about a changed right.</para>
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

    /// <summary>
    /// How long a right that others take their date from (a European patent that is itself a phase right) is unchanged when a pass that may close the row
    /// starts. <see cref="LateAfter"/> counts from the row, and the copy can give such a right the date long after that. A right below it that was checked
    /// against its earlier date just before is written up to <see cref="LongestWrite"/> later, so only a pass that starts after that has seen it.
    /// </summary>
    internal static readonly TimeSpan SettlesAfter = LongestWrite + ClockMargin;

    /// <summary>From this age on a new pass over an open row starts at most once in <see cref="RareInterval"/>.</summary>
    internal static readonly TimeSpan RareAfter = TimeSpan.FromHours(24);

    /// <summary>The least time between the starts of two passes over a row older than <see cref="RareAfter"/>, and over one of any age that only the setting of the copy
    /// holds back (<see cref="IpFactsChange.WaitsForSetting"/>).</summary>
    internal static readonly TimeSpan RareInterval = TimeSpan.FromHours(24);

    /// <summary>The least time between the starts of two passes over a younger row when the engine did not answer for every right in the first.</summary>
    internal static readonly TimeSpan UnansweredInterval = TimeSpan.FromHours(1);

    /// <summary>From this age on an open row is counted as old.</summary>
    internal static readonly TimeSpan OldAfter = TimeSpan.FromHours(1);

    internal const int ChunkSize = 25;
    internal const int MaxCopiesPerRun = 200;
    internal const int MaxSignalsPerRun = 1000;
    internal static readonly TimeSpan RunTimeLimit = TimeSpan.FromMinutes(4);

    /// <summary>The longest one run copies dates for one row.</summary>
    internal static readonly TimeSpan CopyTimeLimit = TimeSpan.FromMinutes(1);

    /// <summary>So many rights in a row without an answer mean that the engine is not there.</summary>
    internal const int UnansweredInARow = 3;

    /// <summary>The code that is noted when the engine's own is not a plain code.</summary>
    internal const string OtherRefusalCode = "ip_facts_changed.refused";

    private const string ModifiedOnColumn = "modifiedon";
    private const int PageSize = 5000;
    private const int InBatchSize = 100;

    private static readonly Regex PlainCode = new(@"^[A-Za-z0-9_.\-]{1,100}\z", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _time;
    private readonly ILogger<IpFactsChangedJob> _logger;

    /// <summary>The last row that had its turn (class remarks, "Taking turns").</summary>
    private IpOpenJobRow? _lastRow;

    /// <summary>For each open row the right its copy tried last.</summary>
    private readonly Dictionary<Guid, Guid> _lastCopyTried = [];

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
        "Copies a corrected filing date of a PCT application or a European patent to the rights that take it, and tells the rules engine about changed rights and their descendants. " +
        "Runs when Ip:PctFilingDateCorrection:Enabled or Rules:IpRenewals:Enabled is on; dates are copied only when the first is on.";

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _time.GetTimestamp();
        var counts = new RunCounts();
        try
        {
            // Read once: a setting that changes during the run counts from the next one on.
            counts.PctSetting = IpPctFilingDateCorrection.IsOn(_configuration);
            counts.RenewalsSetting = IpRenewalsOptions.IsOn(_configuration[IpRenewalsOptions.EnabledKey]);
            if (!counts.PctSetting && !counts.RenewalsSetting)
            {
                counts.Off = true;
                return new JobRunResult(true, null, 0, _time.GetElapsedTime(started), Serialize(counts), Skipped: true);
            }

            using var scope = _scopes.CreateScope();
            var entities = scope.ServiceProvider.GetRequiredService<IGenericEntityService>();
            var listedOn = _time.GetUtcNow().UtcDateTime;
            var open = await IpProcessingJobStore.OpenRowsAsync(entities, ProcessingJobType.IpFactsChanged, cancellationToken).ConfigureAwait(false);
            var now = _time.GetUtcNow().UtcDateTime;
            counts.Open = open.Count;
            counts.OlderThanAnHour = open.Count(r => now - r.CreatedOn >= OldAfter);
            counts.NotTrusted = open.Count(r => !r.Trusted);

            var run = new Run(counts.PctSetting, entities, scope.ServiceProvider.GetRequiredService<IIpRulesEngineGateway>(),
                IpPctFilingDateCorrection.WithTypesOnce(ApplicationReads(entities)), counts, () => _time.GetElapsedTime(started) >= RunTimeLimit, listedOn);
            foreach (var row in open)
            {
                if (IpFactsChange.TryRead(row.Content, out var change) && change!.Kinds.Contains(IpFactsChangeKind.FilingDate))
                    run.YoungestCorrection[change.RightId] = row.Id;
            }

            foreach (var gone in _lastCopyTried.Keys.Except(open.Select(r => r.Id)).ToList())
                _lastCopyTried.Remove(gone);
            var first = true;
            foreach (var row in InTurn([.. open.Where(r => r.Trusted)]))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (run.TimeIsUp())
                    break;
                var free = !run.MetALimit();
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

                if (free && (first || !run.MetALimit()))
                    _lastRow = row;
                first = false;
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
                "[IP-FACTS-CHANGED] heartbeat run={CorrelationId} off={Off} pctSetting={PctSetting} renewalsSetting={RenewalsSetting} open={Open} "
                + "olderThanAnHour={OlderThanAnHour} notTrusted={NotTrusted} refused={Refused} copied={Copied} otherDate={OtherDate} accepted={Accepted} closed={Closed} faulted={Faulted}",
                context.CorrelationId, counts.Off, counts.PctSetting, counts.RenewalsSetting, counts.Open, counts.OlderThanAnHour, counts.NotTrusted, counts.Refused,
                counts.Copied, counts.OtherDate, counts.Accepted, counts.Closed, counts.Faulted);
        }
    }

    /// <summary>The rows from the one after <see cref="_lastRow"/> on, then the ones before it. When that row is closed, from the first one that is not older.</summary>
    private IEnumerable<IpOpenJobRow> InTurn(List<IpOpenJobRow> rows)
    {
        if (_lastRow is not { } last)
            return rows;
        var at = rows.FindIndex(r => r.Id == last.Id);
        var from = at >= 0 ? at + 1 : Math.Max(0, rows.FindIndex(r => r.CreatedOn >= last.CreatedOn));
        return rows.Skip(from).Concat(rows.Take(from));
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
        var rareFrom = open.CreatedOn + RareAfter;
        var rare = now.UtcDateTime >= rareFrom;
        var waits = change.Kinds.Contains(IpFactsChangeKind.FilingDate)
            && run.YoungestCorrection.TryGetValue(change.RightId, out var youngest) && youngest != row.Id;
        bool IsLate(IpFactsPlace place) => place.StartedOn.UtcDateTime >= open.CreatedOn + LateAfter;
        bool CanClose(IpFactsPlace place) => IsLate(place) && place.NotAllCopied != true;

        var underWay = change.Place is { } at && !(rare && now - at.StartedOn >= RareInterval);
        if (underWay)
        {
            // Rights told before in this pass were told what they held then: with a mark or an early start the pass does not close the row, and a later one tells them.
            if (!rare && !CanClose(change.Place!))
            {
                var (step, notCopied) = await CopyAsync(row.Id, change, startsRarePass: false, run, ct).ConfigureAwait(false);
                // Something else held an earlier copy of this pass back: then the setting is not the only thing that does.
                var onlySetting = change.CopyWaitsForSetting;
                change = change with { NotCopied = notCopied };
                if (!onlySetting)
                    change = change.WithoutSettingCode();
                if (step != CopyStep.Done)
                    change = change with { Place = change.Place! with { NotAllCopied = true } };
            }
        }
        else
        {
            var daily = rare || change.WaitsForSetting;
            if (now - change.LastPassOn < (daily ? RareInterval : UnansweredInterval) || (rare && waits))
            {
                if (!daily || waits)
                    await CopyAsync(row.Id, change, startsRarePass: false, run, ct).ConfigureAwait(false);
                return;
            }

            change = change with { Place = IpFactsPlace.StartingAt(now), Refused = null, MoreRefused = null, LastPassOn = null };
            var (step, notCopied) = await CopyAsync(row.Id, change, startsRarePass: rare, run, ct).ConfigureAwait(false);
            if (step == CopyStep.LimitReached)
                return; // The next run starts the pass again, with fewer rights left.
            change = change with { NotCopied = notCopied };
            if (waits)
                change = change.WithoutSettingCode();
            if (step == CopyStep.NotAll || waits)
                change = change with { Place = change.Place! with { NotAllCopied = true } };
        }

        var pass = new Pass(change, row);
        if (!await WalkAsync(pass, run, ct).ConfigureAwait(false))
        {
            if (pass.SinceKept > 0 || underWay || rare)
                await KeepAsync(pass, pass.Change, ProcessingJobStatus.Pending, run, ct).ConfigureAwait(false);
            return;
        }

        var place = pass.Change.Place!;
        var unanswered = place.NotAllAnswered == true;
        if (!CanClose(place) || unanswered || waits)
        {
            // Only the setting holds the row back, or the pass started when the row was old already: the next one is a day away.
            var onlySetting = IsLate(place) && !unanswered && !waits && pass.Change.CopyWaitsForSetting;
            var later = unanswered || onlySetting || (rare && !waits && place.StartedOn.UtcDateTime >= rareFrom);
            var kept = onlySetting ? pass.Change : pass.Change.WithoutSettingCode();
            await KeepAsync(pass, kept with { Place = null, LastPassOn = later ? place.StartedOn : null }, ProcessingJobStatus.Pending, run, ct)
                .ConfigureAwait(false);
            return;
        }

        var status = pass.Change.Refused is { Count: > 0 } ? ProcessingJobStatus.Failed : ProcessingJobStatus.Completed;
        if (await KeepAsync(pass, pass.Change with { Place = null, ReplacedDate = null, NotCopied = null }, status, run, ct).ConfigureAwait(false))
            run.Counts.Closed++;
    }

    /// <summary>Tells the engine about the rights after the pass's place. False: the row is left before the last one (the engine is not there, or a limit of
    /// the run).</summary>
    private async Task<bool> WalkAsync(Pass pass, Run run, CancellationToken ct)
    {
        if (run.TellsNoMore())
            return false;

        var changed = pass.Change.RightId;
        var from = pass.Change.Place!.After;
        if (from is null && !await TellAsync(changed, pass, run, ct).ConfigureAwait(false))
            return false;
        if (pass.Change.ReachesDescendants)
        {
            foreach (var right in await DescendantsAsync(changed, run.Entities, ct).ConfigureAwait(false))
            {
                if (from is { } last && last != changed && IpPctFilingDateCorrection.ByText.Compare(right, last) <= 0)
                    continue;
                if (!await TellAsync(right, pass, run, ct).ConfigureAwait(false))
                    return false;
                if (pass.SinceKept >= ChunkSize && !await KeepAsync(pass, pass.Change, ProcessingJobStatus.Pending, run, ct).ConfigureAwait(false))
                    return false;
            }
        }

        pass.GoPastUnanswered();
        return true;
    }

    /// <summary>
    /// Tells the engine about one right. With its answer the place moves to it; without one the right is passed over (<see cref="Pass.GoPastUnanswered"/>),
    /// unless it is the last of <see cref="UnansweredInARow"/>. False: the row is left here (the engine is not there, or a limit of the run).
    /// </summary>
    private async Task<bool> TellAsync(Guid rightId, Pass pass, Run run, CancellationToken ct)
    {
        if (run.TellsNoMore())
        {
            pass.GoPastUnanswered();
            return false;
        }

        var outcome = IpFactsChangedOutcome.Unavailable;
        var reason = "unavailable";
        try
        {
            outcome = await run.Engine.FactsChangedAsync(rightId, pass.Row.Id, pass.Change.Place!.StartedOn, pass.Change.PersonId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            reason = ex.GetType().Name;
        }

        if (outcome.Kind is not (IpFactsChangedOutcomeKind.Accepted or IpFactsChangedOutcomeKind.Refused))
        {
            _logger.LogWarning("[IP-FACTS-CHANGED] change {ChangeId}: the engine did not answer for right {RightId} ({Reason})", pass.Row.Id, rightId, reason);
            pass.Unanswered = rightId;
            run.Unanswered++;
            return !run.EngineIsAway;
        }

        run.Unanswered = 0;
        pass.GoPastUnanswered();
        if (outcome.Kind == IpFactsChangedOutcomeKind.Accepted)
        {
            run.Counts.Accepted++;
        }
        else
        {
            var code = outcome.Code is { } given && PlainCode.IsMatch(given) ? given : OtherRefusalCode;
            pass.Change = pass.Change.WithRefused(rightId, code);
            run.Counts.Refused++;
            _logger.LogWarning("[IP-FACTS-CHANGED] change {ChangeId}: the engine refused right {RightId} | Code: {Code}", pass.Row.Id, rightId, code);
        }

        run.Signals++;
        pass.MoveTo(rightId);
        return true;
    }

    /// <summary>Stores what the row says now, on its version. False: the row does not hold what this run wrote, and this run leaves it.</summary>
    private async Task<bool> KeepAsync(Pass pass, IpFactsChange change, ProcessingJobStatus status, Run run, CancellationToken ct)
    {
        if (pass.Lost)
            return false;
        var content = change.ToContent();
        if (status == pass.Row.Status && string.Equals(content, pass.Row.Content, StringComparison.Ordinal))
            return true;
        if (await IpProcessingJobStore.MoveOnAsync(run.Entities, ProcessingJobType.IpFactsChanged, pass.Row, content, status, ct).ConfigureAwait(false) is not { } now)
        {
            _logger.LogWarning("[IP-FACTS-CHANGED] change {ChangeId} does not hold what this run wrote and is left for the next run", pass.Row.Id);
            pass.Lost = true;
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
        /// <summary>Some rights could not be read or written, or one that others take the date from got it just now; the pass does not close the row. The
        /// default.</summary>
        NotAll = 0,

        /// <summary>No right is left that should get the date.</summary>
        Done,

        /// <summary>This run copied as many dates as it may, or for as long as it may, or it can't say for an old row whether a younger one is open; the next one
        /// goes on.</summary>
        LimitReached,
    }

    /// <summary>Copies the date of the row's right for one row, level by level (see the class remarks), within the limits of the run and
    /// <see cref="CopyTimeLimit"/>, and says which rights could not get it. A read that faults while it looks for the rights throws.</summary>
    private async Task<(CopyStep Step, IReadOnlyList<IpRefusedRight>? NotCopied)> CopyAsync(
        Guid rowId, IpFactsChange change, bool startsRarePass, Run run, CancellationToken ct)
    {
        if (!change.Kinds.Contains(IpFactsChangeKind.FilingDate))
            return (CopyStep.Done, null);

        // The right as it is now: only the date of a right that gives it on is copied, and only the one it has.
        var started = _time.GetTimestamp();
        var limit = WriteTimeLimit.Starting(_time, IpInternationalFilingDateRule.MaxParentAge);
        var (state, right) = await IpFilingTypeReader.ReadRowAsync(run.Read, IpFamilyInvariant.RightTable, change.RightId,
            [IpFilingTypeReader.LookupSelect(IpIdentity.FilingTypeColumn), IpBaseDateMap.FilingDateColumn, ModifiedOnColumn], ct).ConfigureAwait(false);
        if (state == IpRecordReadState.Missing)
            return (CopyStep.Done, null);
        var left = new LeftOver();
        var source = state == IpRecordReadState.Read
            ? await IpPctFilingDateCorrection.SourceCodeAsync(run.Read, IpFilingTypeReader.LookupOf(right!, IpIdentity.FilingTypeColumn), ct).ConfigureAwait(false)
            : default;
        if (source is { Read: true, Code: null })
            return (CopyStep.Done, null);
        if (source.Code is not { } code || !TryDateOf(right!, out var date))
        {
            left.Add(change.RightId, IpPctFilingDateCorrection.NotReadCode);
            return left.Answer(CopyStep.NotAll);
        }

        left.NotSettled = run.ListIsBehind(right!);
        if (startsRarePass && left.NotSettled)
            return left.Answer(CopyStep.LimitReached);

        var tried = false;
        IReadOnlyList<IpDateToCopy> sources = [new(change.RightId, code, date, change.ReplacedDate, change.PersonId)];
        while (sources.Count > 0)
        {
            var takers = await TakersBelowAsync(sources, left, run, ct).ConfigureAwait(false);

            // THE gate of the copy: without its setting nothing is written, to no right and to no Action. What is owed counts as left over.
            if (!run.CopiesDates && takers.Count > 0)
            {
                _logger.LogInformation("[IP-FACTS-CHANGED] change {ChangeId}: {Count} right(s) wait for the date, first {RightIds} | Code: {Code}",
                    rowId, takers.Count, string.Join(",", takers.Take(20).Select(t => t.Id)), IpPctFilingDateCorrection.SettingOffCode);
                left.WaitForSetting(takers.Select(t => t.Id));
                return left.Answer(CopyStep.NotAll);
            }

            var given = new List<IpDateToCopy>();

            // From the right after the one that was tried last, so one that takes long does not hold back the same ones every time.
            var from = _lastCopyTried.TryGetValue(rowId, out var last)
                ? Math.Max(0, takers.FindIndex(t => IpPctFilingDateCorrection.ByText.Compare(t.Id, last) > 0))
                : 0;
            foreach (var (rightId, givesOnAs, copy) in takers.Skip(from).Concat(takers.Take(from)))
            {
                if (tried && _time.GetElapsedTime(started) >= CopyTimeLimit)
                    return left.Answer(left.Tried ? CopyStep.NotAll : CopyStep.LimitReached);
                if (run.Copies >= MaxCopiesPerRun || run.TimeIsUp())
                    return left.Answer(CopyStep.LimitReached);

                tried = true;
                KeepTurn(rowId, rightId);
                var (outcome, notYet) = await IpPctFilingDateCorrection.CopyAsync(run.Read, run.Entities, _configuration, rightId, copy, limit, _logger, ct)
                    .ConfigureAwait(false);
                switch (outcome)
                {
                    case IpDateCopyOutcome.Followed:
                        run.Copies++;
                        run.Counts.Copied++;
                        if (givesOnAs is not null)
                            given.Add(copy with { SourceRightId = rightId, SourceCode = givesOnAs });
                        break;
                    case IpDateCopyOutcome.NotYet:
                        left.Add(rightId, notYet!);
                        left.Tried = true;
                        break;
                }
            }

            // The rights below one that got the date just now: this run goes on there, and a later pass closes the row (SettlesAfter).
            left.NotSettled |= given.Count > 0;
            sources = given;
        }

        return left.Answer(left.Any ? CopyStep.NotAll : CopyStep.Done);
    }

    /// <summary>
    /// The rights that should get the date they take from one of <paramref name="sources"/>, and the same on every level below that is reached through rights
    /// that hold the date already: in the order of their ids, each with its own filing type's code when others take their date from it. What can't be used, and
    /// a right on the way that was changed too short a time ago (<see cref="SettlesAfter"/>), is noted in <paramref name="left"/>.
    /// </summary>
    private async Task<List<(Guid Id, string? GivesOnAs, IpDateToCopy Copy)>> TakersBelowAsync(
        IReadOnlyList<IpDateToCopy> sources, LeftOver left, Run run, CancellationToken ct)
    {
        // The walk ends: the one filing type that takes its date from a parent and gives it on, EP-PAT-EPCT, takes it from a PCT application, which takes none.
        var takers = new List<(Guid Id, string? GivesOnAs, IpDateToCopy Copy)>();
        var seen = sources.Select(s => s.SourceRightId).ToHashSet();
        while (sources.Count > 0)
        {
            var bySource = sources.ToDictionary(s => s.SourceRightId);
            var holding = new List<IpDateToCopy>();
            var follows = new Dictionary<Guid, IpDateToCopy>();
            var below = await BelowAsync([.. bySource.Keys],
                [IpClassificationRules.ParentColumn, IpIdentity.FilingTypeColumn, IpBaseDateMap.FilingDateColumn, ModifiedOnColumn], run.Entities, ct).ConfigureAwait(false);
            foreach (var row in below)
            {
                var copy = bySource[IpFilingTypeReader.LookupOf(row, IpClassificationRules.ParentColumn)
                    ?? throw new InvalidOperationException("The right that a filing date comes from was not answered.")];
                var type = IpFilingTypeReader.LookupOf(row, IpIdentity.FilingTypeColumn);
                var takes = await IpPctFilingDateCorrection.TakesDateFromAsync(run.Read, type, copy.SourceCode, ct).ConfigureAwait(false);
                if (takes == false || !seen.Add(row.Id))
                    continue;
                var givesOn = takes is null ? default : await IpPctFilingDateCorrection.SourceCodeAsync(run.Read, type, ct).ConfigureAwait(false);
                if (!givesOn.Read || !TryDateOf(row, out var held))
                {
                    left.Add(row.Id, IpPctFilingDateCorrection.NotReadCode);
                    continue;
                }

                switch (IpPctFilingDateCorrection.Settled(held, copy))
                {
                    case null:
                        takers.Add((row.Id, givesOn.Code, copy));
                        break;
                    case IpDateCopyOutcome.OtherDate:
                        run.Counts.OtherDate++;
                        break;
                    case IpDateCopyOutcome.Followed when givesOn.Code is { } code && copy.Date is not null:
                        left.NotSettled |= row.GetAttributeValue<DateTime?>(ModifiedOnColumn) is not { } modified
                            || _time.GetUtcNow().UtcDateTime - modified < SettlesAfter;
                        holding.Add(copy with { SourceRightId = row.Id, SourceCode = code });
                        break;
                    case IpDateCopyOutcome.Followed when IpInternationalFilingDate.IsOrigin(IpFilingDateOrigin.EuropeanPatent, copy.SourceCode)
                                                         && copy is { Date: not null, Replaced: not null } && copy.Replaced != copy.Date:
                        follows.Add(row.Id, copy);
                        break;
                }
            }

            // A validation that has the date and whose creating Action still runs from the replaced one: created in between, or not moved by the last try.
            if (follows.Count > 0)
            {
                foreach (var (rightId, actions) in await IpCreatingActionWriter.ReadActionsOfManyAsync(run.Entities, follows.Keys, ct).ConfigureAwait(false))
                {
                    if (actions.Any(a => IpCreatingActionWriter.BaseDateOf(a) == follows[rightId].Replaced
                                         && IpCreatingActionRaiser.BaseDateColumnOf(IpCreatingActionWriter.CodeOf(a)) == IpBaseDateMap.FilingDateColumn))
                    {
                        takers.Add((rightId, null, follows[rightId]));
                    }
                }
            }

            sources = holding;
        }

        takers.Sort((a, b) => IpPctFilingDateCorrection.ByText.Compare(a.Id, b.Id));
        return takers;
    }

    /// <summary>What one copy could not finish.</summary>
    private sealed class LeftOver
    {
        private readonly List<IpRefusedRight> _rights = [];
        private readonly List<IpRefusedRight> _waitForSetting = [];

        /// <summary>A right that others take the date from got it, or was changed, too short a time ago; the changed right itself included.</summary>
        public bool NotSettled { get; set; }

        /// <summary>One of the rights was tried, and not only read.</summary>
        public bool Tried { get; set; }

        public bool Any => NotSettled || _rights.Count > 0;

        public void Add(Guid rightId, string code) => _rights.Add(new(rightId, code));

        /// <summary>The rights that would get the date now if the setting of the copy were on.</summary>
        public void WaitForSetting(IEnumerable<Guid> rights) =>
            _waitForSetting.AddRange(rights.Select(id => new IpRefusedRight(id, IpPctFilingDateCorrection.SettingOffCode)));

        /// <summary>The rights and why; those that wait for the setting only when nothing else is left over.</summary>
        public (CopyStep Step, IReadOnlyList<IpRefusedRight>? NotCopied) Answer(CopyStep step)
        {
            var rights = Any ? _rights : _waitForSetting;
            return (step, rights.Count == 0 ? null : [.. rights.Take(IpFactsChange.MaxNotCopied)]);
        }
    }

    /// <summary>The next run's copy for this row starts after <paramref name="rightId"/>.</summary>
    private void KeepTurn(Guid rowId, Guid rightId) => _lastCopyTried[rowId] = rightId;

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
    private sealed class Run(
        bool copiesDates, IGenericEntityService entities, IIpRulesEngineGateway engine, IpRecordLookup read, RunCounts counts, Func<bool> timeIsUp, DateTime listedOn)
    {
        /// <summary>Whether the setting of the copy (<see cref="IpPctFilingDateCorrection.EnabledKey"/>) was on when the run started.</summary>
        public bool CopiesDates => copiesDates;

        public IGenericEntityService Entities => entities;
        public IIpRulesEngineGateway Engine => engine;
        public IpRecordLookup Read => read;
        public RunCounts Counts => counts;
        public Func<bool> TimeIsUp => timeIsUp;

        /// <summary>For each right with an open row of its filing date the youngest of them, as this run listed them.</summary>
        public Dictionary<Guid, Guid> YoungestCorrection { get; } = [];

        public int Copies { get; set; }
        public int Signals { get; set; }

        /// <summary>How many rights the engine did not answer for since its last answer.</summary>
        public int Unanswered { get; set; }

        public bool EngineIsAway => Unanswered >= UnansweredInARow;

        /// <summary>Whether <paramref name="right"/> was changed so late that the row of that change may be missing in this run's list. The row is stored before the
        /// change or with it; <c>modifiedon</c> can be from before the end of the call that stored it.</summary>
        public bool ListIsBehind(Entity right) =>
            right.GetAttributeValue<DateTime?>(ModifiedOnColumn) is not { } modified || modified > listedOn - LongestCall - ClockMargin;

        /// <summary>The engine is told nothing more in this run.</summary>
        public bool TellsNoMore() => EngineIsAway || Signals >= MaxSignalsPerRun || TimeIsUp();

        /// <summary>A row that comes now does not get all it may need.</summary>
        public bool MetALimit() => TellsNoMore() || Copies >= MaxCopiesPerRun;
    }

    /// <summary>A row while this run is on it: what it will say, the row as stored, and how often its place moved since it was stored.</summary>
    private sealed class Pass(IpFactsChange change, IpJobRow row)
    {
        public IpFactsChange Change { get; set; } = change;
        public IpJobRow Row { get; set; } = row;
        public int SinceKept { get; set; }

        /// <summary>Somebody else changed the row: nothing more is stored in it.</summary>
        public bool Lost { get; set; }

        /// <summary>The last right the engine did not answer for, while the place is still before it.</summary>
        public Guid? Unanswered { get; set; }

        public void MoveTo(Guid rightId)
        {
            Change = Change with { Place = Change.Place! with { After = rightId } };
            SinceKept++;
        }

        /// <summary>Moves the place past the rights the engine did not answer for, and says so in it.</summary>
        public void GoPastUnanswered()
        {
            if (Unanswered is not { } right)
                return;
            MoveTo(right);
            Change = Change with { Place = Change.Place! with { NotAllAnswered = true } };
            Unanswered = null;
        }
    }

    /// <summary>The counts of one run (its heartbeat and its result).</summary>
    private sealed class RunCounts
    {
        /// <summary>Neither setting is on: the run did nothing.</summary>
        public bool Off { get; set; }

        /// <summary><see cref="IpPctFilingDateCorrection.EnabledKey"/> was on when the run started.</summary>
        public bool PctSetting { get; set; }

        /// <summary><see cref="IpRenewalsOptions.EnabledKey"/> was on when the run started.</summary>
        public bool RenewalsSetting { get; set; }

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
