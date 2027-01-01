using Cronos;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>When this application started. Made once, when the services are registered.</summary>
internal sealed record RenewalCheckAppStart(DateTimeOffset On);

/// <summary>How the daily check stands. Two answers and nothing else: no time, no id and no count leaves this area.</summary>
/// <param name="IsLate">The check should have run to its end by now and did not. False: a pass ended in time, or the renewals are off. Null: not known yet.</param>
/// <param name="RaisesFindings">The renewals are on and the check is in mode Raise, so it keeps the finding Tasks and says itself how many are assigned to nobody.</param>
internal readonly record struct RenewalCheckStanding(bool? IsLate, bool RaisesFindings);

/// <summary>
/// spaarke-rules-engine-r1 task 405m: is the daily renewal check late? Asked by the sweep of the system alerts, because a check that does not run cannot say so itself.
/// </summary>
/// <remarks>
/// <para><b>Renewals off</b> (<c>Rules:IpRenewals:Enabled</c>): not late, and nothing is read. <b>Renewals on and the mode not Raise</b>: late, and nothing is read: only a
/// check in that mode counts here, whenever another one ended last.</para>
/// <para><b>Otherwise late</b> when the run-state row is not one this application wrote; or when no pass ended in the last <see cref="EndsWithin"/> and either the first try since the last
/// complete pass started longer ago than that, or there was no try and one could begin for more than <see cref="TriesWithin"/>. It is the FIRST try, so a check that starts again every
/// day and never ends is late; and an old pass alone is not enough, so a check that was off for days is not late when it is switched on.</para>
/// <para><b>Not known yet</b> while a first try has its <see cref="EndsWithin"/>, or while there is no try and the hour for one is not over. Only a pass that ended says "not late": a try that
/// began says nothing about its end. A try can begin at the first tick of the job after this application started, or at the daily start of that tick's day (UTC) when the tick comes
/// before it. The day is that tick's and not today, so the hour does not begin again each day.</para>
/// <para><b>A read that fails is thrown</b>: it is no answer. It reads one row, by named columns (<see cref="RenewalCheckStore.ReadPassTimesAsync"/>), and nothing of the scheduler or the alerts.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RenewalCheckSweep"/> knows the pass and <c>SystemAlertSweepJob</c> watches other sources.
/// (2) Extension: the first does not run when this question matters, and the second would have to know the check's table and settings. (3) Cost of doing nothing: a check that never
/// ends looks the same as one without findings.</para>
/// </remarks>
internal sealed class RenewalCheckLateness
{
    /// <summary>A pass ends each day; two hours more than a day are allowed.</summary>
    internal static readonly TimeSpan EndsWithin = TimeSpan.FromHours(26);

    /// <summary>The check ticks every 15 minutes, so a try begins well within this time of the first moment at which it can.</summary>
    internal static readonly TimeSpan TriesWithin = TimeSpan.FromHours(1);

    /// <summary>The schedule the job is registered with; the scheduler counts from it in the same way.</summary>
    private static readonly CronExpression Schedule = CronExpression.Parse(RenewalCheckJob.DefaultCronSchedule);

    private readonly IGenericEntityService _dataverse;
    private readonly RenewalCheckStore _store;
    private readonly RenewalCheckAppStart _appStart;
    private readonly RenewalCheckOptions _options;
    private readonly IpRenewalsOptions _renewals;
    private readonly TimeProvider _clock;

    public RenewalCheckLateness(
        IGenericEntityService dataverse, RenewalCheckStore store, RenewalCheckAppStart appStart, IOptions<RenewalCheckOptions> options, IOptions<IpRenewalsOptions> renewals, TimeProvider clock)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _appStart = appStart ?? throw new ArgumentNullException(nameof(appStart));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _renewals = (renewals ?? throw new ArgumentNullException(nameof(renewals))).Value;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>Asks once. Throws when the row, or who this application is, cannot be read.</summary>
    internal async Task<RenewalCheckStanding> AskAsync(CancellationToken ct)
    {
        if (!_renewals.Enabled)
            return new RenewalCheckStanding(IsLate: false, RaisesFindings: false);
        if (RenewalCheckOptions.ModeOf(_options.Mode) != RenewalCheckMode.Raise)
            return new RenewalCheckStanding(IsLate: true, RaisesFindings: false);

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            throw new InvalidOperationException("The identity of this application is not known.");
        return new RenewalCheckStanding(IsLate(await _store.ReadPassTimesAsync(app, ct).ConfigureAwait(false), _clock.GetUtcNow()), RaisesFindings: true);
    }

    private bool? IsLate(RenewalPassTimes pass, DateTimeOffset now)
    {
        if (!pass.IsTrusted)
            return true;
        if (pass.LastCompletedOn is { } ended && now - ended <= EndsWithin)
            return false;
        var isOverdue = pass.FirstTryOn is { } first ? now - first > EndsWithin : now - CanTryFrom() > TriesWithin;
        return isOverdue ? true : null;
    }

    /// <summary>The first moment at which this application can begin a try: the first tick after its start, or the daily start of that tick's day when that is later.</summary>
    private DateTimeOffset CanTryFrom()
    {
        var start = RenewalCheckOptions.DailyStartOf(_options.DailyStartUtc) ?? throw new InvalidOperationException("The daily start of the renewal check is not a time of day.");
        var tick = Schedule.GetNextOccurrence(_appStart.On.UtcDateTime, TimeZoneInfo.Utc) ?? throw new InvalidOperationException("The schedule of the renewal check has no next tick.");
        var ofThatDay = DateOnly.FromDateTime(tick).ToDateTime(start, DateTimeKind.Utc);
        return new DateTimeOffset(tick >= ofThatDay ? tick : ofThatDay, TimeSpan.Zero);
    }
}
