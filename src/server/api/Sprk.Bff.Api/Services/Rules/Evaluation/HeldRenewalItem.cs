using NodaTime;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>What the comparison of a held renewal item says. Nothing else about it leaves <see cref="HeldRenewalItem"/>.</summary>
internal enum HeldRenewalAnswer
{
    /// <summary>What the item was planned from is still so.</summary>
    Equal,

    /// <summary>It is not, or nobody can say that it is and another read would not say more. Which input it was is not told.</summary>
    OutOfDate,

    /// <summary>It cannot be said now: the same request can be sent again.</summary>
    NotAvailable,

    /// <summary>Task 405d: the right was reinstated after the item's period, so there is nothing left to confirm or accept, whatever it was planned from.</summary>
    NotNeeded,
}

/// <summary>What a held item was planned from, as its caller read it back from where the item's own run stored it.</summary>
/// <param name="Readable">False when it could not be read now. True with nothing <paramref name="Recorded"/>: it was read, and there is none.</param>
/// <param name="Recorded">The inputs, or null.</param>
/// <param name="FamilyId">The family the item's run was for, as it recorded it.</param>
/// <param name="ActionId">
/// The Action whose run planned the item last, from that trusted run (<see cref="RunRecorder.ReadPlanOfItemAsync"/>); null: the item's own source Action.
/// </param>
/// <param name="Plan">The item's own plan, believed by the caller; null: the caller has no plan of it (an accepted date: its change set holds none).</param>
internal readonly record struct HeldItemInputs(
    bool Readable, RenewalInputs? Recorded = null, Guid? FamilyId = null, Guid? ActionId = null, OutcomePlan? Plan = null);

/// <summary>The codes and texts a person meets when a held renewal item is confirmed or accepted (task 405n, slice 2c). One of each for both routes.</summary>
internal static class RenewalItemCodes
{
    /// <summary>409: the item was planned from something else than what is so now (or nothing says what it was planned from). Nothing is written.</summary>
    internal const string OutOfDate = "rules.renewal.item_out_of_date";

    /// <summary>
    /// 409 (task 405ad): it cannot be told which outcome of the earlier period the date follows from, and no next calculation changes that: a person has to look at
    /// the records first. Nothing is written.
    /// </summary>
    internal const string CannotTell = "rules.renewal.outcome_cannot_tell";

    /// <summary>Task 405ad: the Action the date follows from is not calculated any more, because its own source Action was deleted. Nothing is written.</summary>
    internal const string SourceActionDeleted = "rules.renewal.source_action_deleted";

    /// <summary>409: the item is not at the version the person looked at. Nothing is written; the answer carries the new version and dates.</summary>
    internal const string Updated = "rules.renewal.item_updated";

    /// <summary>400: a renewal item is confirmed or accepted only with the version the person looked at.</summary>
    internal const string VersionRequired = "rules.renewal.version_required";

    /// <summary>409: the period has its Task already, under another key. Nothing is written.</summary>
    internal const string PeriodTaskExists = "rules.renewal.period_task_exists";

    /// <summary>409: a Task of the period exists that cannot be verified as the period's. Nothing is written.</summary>
    internal const string PeriodTaskUnproven = "rules.renewal.period_task_unproven";

    /// <summary>
    /// The acceptance's 503: the comparison, or the lease of the right, is not available now (the confirmation keeps its own 503 code). Also the note beside a
    /// result when the comparison could not be made while the renewal switch is off.
    /// </summary>
    internal const string Unavailable = "rules.renewal.unavailable";

    /// <summary>
    /// The one text of an out-of-date held Task, whatever the cause. It names what becomes of the item: the next calculation may plan another period, and then shows
    /// this one (<see cref="NotPlanned"/>). It does not say to close the item: a closed item keeps its key.
    /// </summary>
    internal const string OutOfDateText =
        "This item is out of date: what it was planned from has changed, so nothing was written. The next calculation of the right replaces this item, or shows that its renewal period is no longer planned.";

    /// <summary>
    /// The one text of an out-of-date held date. A date a person enters by hand is found by the next recalculation and never overwritten (the engine's manual-value
    /// guard), so this text names that way too. A held Task has no such sentence: nothing finds a Task that a person made by hand beside it.
    /// </summary>
    internal const string OutOfDateDateText = OutOfDateText + " Until then you can enter the date by hand.";

    internal const string SourceActionDeletedText =
        "The Action this date follows from is not calculated any more, because the Action it came from was deleted. Nothing was written. You can enter the date by hand.";

    internal const string CannotTellText =
        "It cannot be checked which outcome of the earlier renewal period holds, so nothing was written. Ask an administrator to check the renewal's records. Until then you can enter the date by hand.";

    internal const string UpdatedConfirmText = "This item was updated while you were looking at it. Check the new dates, then confirm again.";

    internal const string UpdatedAcceptText = "This item was updated while you were looking at it. Check the new dates, then accept again.";

    internal const string VersionRequiredText = "The request needs the version of the item you were looking at.";

    internal const string PeriodTaskExistsText = "This renewal period already has this Task, so nothing was written.";

    internal const string PeriodTaskUnprovenText =
        "This renewal period has another item or Task whose rules marking could not be verified, so nothing was written. Ask an administrator to check it.";

    /// <summary>
    /// Task 405n (slice 2e): the item's renewal period has an outcome, so a check pass shows the item and leaves it as it is (a run's review item, with
    /// <see cref="NotNeededText"/>). Task 405d: also the 409 of a confirmation or an acceptance when the right was reinstated after the item's period
    /// (<see cref="ReinstatedText"/>); for any other period with an outcome those answer <see cref="OutOfDate"/>. The engine never closes the item.
    /// Task 405ap: also any run's review item for an open item, or an open Task, beside the period's do-not-pay record.
    /// </summary>
    internal const string NotNeeded = "rules.renewal.held_item_not_needed";

    internal const string NotNeededText =
        "This item is no longer needed: the renewal period it was made for is settled. Close it.";

    /// <summary>The refusal's text for <see cref="NotNeeded"/> (task 405d). It never says that the period is settled: a fee of it may still have to be paid.</summary>
    internal const string ReinstatedText =
        "The right was reinstated after this renewal period, so this item is no longer needed. A fee that is still to be paid has its own Task. You can close this item.";

    /// <summary>
    /// Task 405n (uac-r2, 2026-12-24): the plan of now does not hold the item's renewal period, and the period has no outcome, so it may be planned again. A code of
    /// a run's review item, like <see cref="NotNeeded"/>. Its text does not say to close the item: a closed item keeps its key and would hold the period's Task back
    /// (<see cref="Execution.Core.ExecutorCodes.PeriodBlockedByClosedItem"/>).
    /// </summary>
    internal const string NotPlanned = "rules.renewal.held_item_not_planned";

    internal const string NotPlannedText =
        "The renewal period this item was made for is not planned now. The item can be deleted: if the period is planned again, its Task is made again.";

    internal const string UnavailableText = "Whether this item is still up to date could not be checked now, so nothing was written. Try again.";

    /// <summary>THE one place that chooses the code of an item that does not go on, for the confirmation and the acceptance alike.</summary>
    internal static string CodeOf(HeldRenewalAnswer answer) => answer switch
    {
        HeldRenewalAnswer.OutOfDate => OutOfDate,
        HeldRenewalAnswer.NotNeeded => NotNeeded,
        _ => Unavailable,
    };

    /// <summary>THE one place that chooses the text of a refusal with <paramref name="code"/> (<see cref="CodeOf"/>).</summary>
    /// <param name="code">The code.</param>
    /// <param name="heldDate">True for a held date a person accepts, false for a held Task a person confirms.</param>
    internal static string RefusalTextOf(string code, bool heldDate) => code switch
    {
        OutOfDate => heldDate ? OutOfDateDateText : OutOfDateText,
        NotNeeded => ReinstatedText,
        CannotTell => CannotTellText,
        SourceActionDeleted => SourceActionDeletedText,
        _ => UnavailableText,
    };
}

/// <summary>
/// One held item of a renewal period that a person confirms or accepts (spaarke-rules-engine-r1 task 405n, slice 2c; uac-r2 2026-12-24): the lease of its
/// right, the versions of the rows the write is for, and whether what the item was planned from is still so.
/// </summary>
/// <remarks>
/// <para><b>The one fact caller.</b> <see cref="AskAsync"/> is the only method outside a background job that reads a right's facts as the background run
/// (<c>RulesBackgroundFactCallerTests</c>). It takes the item as <see cref="VerifiedEngineRow"/>, and the right, the source Action and the run are the item's
/// own, so no id of a request reaches the read. (When another Action's evaluation planned the item last, the Action is that run's: the values recorded are its.)
/// Exactly two methods call it (the confirmation and the acceptance), each after its caller's own access checks.
/// What leaves it is a <see cref="HeldRenewalAnswer"/>; the more exact reason goes to the log as a code.</para>
/// <para><b>On the evaluation side,</b> like <see cref="RenewalInputsReader"/>: nothing under <c>Services/Rules/Execution</c> names a fact type.</para>
/// <para><b>Order.</b> <see cref="AskAsync"/> takes the lease, reads the versions, then the facts. The caller makes its other checks and calls
/// <see cref="ReadyAsync"/> last: the lease is renewed and the period's own row is read once more. The write is conditional on <see cref="VersionOf"/>.</para>
/// <para><b>A standing abandonment</b> (uac-r2, 2026-12-24). The do-not-pay record belongs to such a period. For another item it is an end, except when the item's
/// own plan carries the period's two alternatives (<see cref="PlanExecutor.CarriesAlternatives"/>): then IP is asked how the period stands now
/// (<see cref="AskIpAsync"/>), as the executor's own choice of the side rests on IP's answer. IP is asked only when everything else is as it was planned, and again as
/// the first of the last steps before the write. Its answer is not kept anywhere.</para>
/// <para><b>A right with a reinstatement</b> (task 405d; uac-r2, 2026-12-24). In both positions of the switch, in this order: the reinstatement cannot be read now:
/// not available. It is not trusted: out of date. The item's period is at or below the skip limit: not needed, also when nothing else changed. Only then the
/// comparison decides, and an item that is not equal does not go on. It is read first of all and once more under the renewed lease, just before the write
/// (<see cref="ReadyAsync"/>), never taken from the stored plan; any difference between the two reads is out of date, also when only one of them found a
/// reinstatement (<see cref="RenewalRightGuard.Session.AreSame"/>).</para>
/// <para><b>The renewal switch</b> is asked in <see cref="RenewalInputsReader.DecidesHeldItem"/> only. While it is off, and the right has no reinstatement, the
/// comparison refuses and delays nothing, and what it says is <see cref="Note"/>. The lease, the versions and the reinstatement hold in both positions.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RenewalRightGuard"/>, and <c>RenewalTaskWrites</c>, the same shape for a
/// recalculation's dates. (2) Extension: that class works from a change set and a job's caller and answers per date; the guard knows no held item and answers
/// more than a person may be told. (3) Cost of doing nothing: a held item could be confirmed or accepted although its period was planned again since.</para>
/// </remarks>
internal sealed class HeldRenewalItem : IAsyncDisposable
{
    private readonly RenewalRightGuard.Session _guard;
    private readonly PlanExecutionRequest _request;
    private readonly string _ruleKey;
    private readonly int _period;
    private readonly int _throughPeriod;
    private readonly bool _isRecord;
    private readonly Guid _itemId;
    private readonly IpRenewalDecisionWriter? _ip;
    private readonly ILogger _logger;
    private RenewalWriteProof? _proof;
    private bool _ipSaidOpen;
    private IpLastingReinstatement? _reinstatement;

    private HeldRenewalItem(
        RenewalRightGuard.Session guard, PlanExecutionRequest request, string ruleKey, string memberKey, int period, int throughPeriod, Guid itemId, IpRenewalDecisionWriter? ip, ILogger logger)
    {
        _guard = guard;
        _request = request;
        _ruleKey = ruleKey;
        _period = period;
        _throughPeriod = throughPeriod;
        _isRecord = CycleMemberKeys.IsDoNotPayRecord(memberKey);
        _itemId = itemId;
        _ip = ip;
        _logger = logger;
    }

    /// <summary>What the comparison says.</summary>
    public HeldRenewalAnswer Answer { get; private set; }

    /// <summary>Whether the item may go on to its write: never false because of the comparison alone while the renewal switch is off and the right has no reinstatement.</summary>
    public bool GoesOn { get; private set; }

    /// <summary>What to show beside the result when the item goes on although the comparison is not <see cref="HeldRenewalAnswer.Equal"/>; else null.</summary>
    public string? Note => !GoesOn ? null : Answer switch
    {
        HeldRenewalAnswer.Equal => null,
        HeldRenewalAnswer.OutOfDate => RenewalItemCodes.OutOfDate,
        _ => RenewalItemCodes.Unavailable,
    };

    /// <summary>Whether <paramref name="version"/> is a row version as Dataverse gives it (<c>versionnumber</c>): digits, without a leading zero.</summary>
    internal static bool IsVersion(string version) =>
        long.TryParse(version, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
        && string.Equals(number.ToString(System.Globalization.CultureInfo.InvariantCulture), version, StringComparison.Ordinal);

    /// <summary>
    /// Takes the lease of the item's right, reads the versions of <paramref name="rows"/> and compares what the item was planned from with what is so now. The
    /// caller disposes the answer, which gives the lease back. It writes nothing.
    /// </summary>
    /// <param name="guard">The renewal guard.</param>
    /// <param name="item">The verified held item. Its own right, source Action and run are used.</param>
    /// <param name="inputs">What it was planned from.</param>
    /// <param name="ruleKey">The rule whose plan holds the period.</param>
    /// <param name="memberKey">The member key of the period's Task the item is, or is about.</param>
    /// <param name="period">The period that key names.</param>
    /// <param name="rows">The rows whose versions the write needs.</param>
    /// <param name="ip">IP's answer about a period, for an item whose own plan carries the period's two alternatives; null: the caller has no plan of the item.</param>
    /// <param name="logger">The caller's log.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal static async Task<HeldRenewalItem> AskAsync(
        RenewalRightGuard guard, VerifiedEngineRow item, HeldItemInputs inputs, string ruleKey, string memberKey, int period,
        IReadOnlyCollection<Guid> rows, IpRenewalDecisionWriter? ip, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(item);
        if (item.RightId is not { } right || item.SourceActionId is not { } source)
            throw new InvalidOperationException("A held renewal item names its right and its source Action.");
        var action = inputs.ActionId ?? source;
        _ = Guid.TryParseExact(item.Row.GetAttributeValue<string>(EngineEventColumns.RunId), "D", out var run);

        // Nothing is executed from this request: the guard compares the recorded inputs, so its plan holds no intents.
        var plan = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = action.ToString("D"), ActionTypeCode = inputs.Recorded?.ActionTypeCode ?? string.Empty },
            AsOf = default(LocalDate),
            Release = item.ReleaseId,
            EngineVersion = EvaluateActionJobHandler.EngineVersion,
            CalendarVersions = [],
            Intents = [],
            Diagnostics = [],
        };
        var request = new PlanExecutionRequest(run, action, right, inputs.FamilyId, item.ReleaseId, string.Empty, string.Empty, plan,
            RenewalInputs: inputs.Recorded, Caller: FactCaller.ForBackgroundRun());
        var alternatives = inputs.Plan is { } own && PlanExecutor.PeriodOf(memberKey) is { } key && PlanExecutor.CarriesAlternatives(own, ruleKey, key);
        // The last term the period covers, where the item's own plan says it; else the period itself.
        var through = inputs.Plan?.Intents.OfType<RaiseRenewalIntent>()
            .FirstOrDefault(r => r.PeriodNumber == period && string.Equals(r.Rule.RuleKey, ruleKey, StringComparison.Ordinal))?.ThroughPeriodNumber ?? period;
        var asked = new HeldRenewalItem(guard.BeginHeldItem(request, through), request, ruleKey, memberKey, period, through, item.EventId, alternatives ? ip : null, logger);
        try
        {
            await asked.CompareAsync(inputs, rows, ct).ConfigureAwait(false);
            return asked;
        }
        catch
        {
            await asked.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task CompareAsync(HeldItemInputs inputs, IReadOnlyCollection<Guid> rows, CancellationToken ct)
    {
        try
        {
            _reinstatement = await _guard.ReadReinstatementAsync(_period, ct).ConfigureAwait(false);
        }
        catch (RenewalGuardUnavailableException ex)
        {
            Stop(HeldRenewalAnswer.NotAvailable, ex.Code);
            return;
        }

        if (StopsFor(_reinstatement))
            return;

        if (!inputs.Readable && _guard.Decides)
        {
            Stop(HeldRenewalAnswer.NotAvailable, ExecutorCodes.RenewalInputsUnavailable);
            return;
        }

        RenewalPass pass;
        try
        {
            pass = await _guard.PassAsync(_ruleKey, _period, rows, raises: false, ct).ConfigureAwait(false);
        }
        catch (RenewalGuardUnavailableException ex)
        {
            Stop(HeldRenewalAnswer.NotAvailable, ex.Code);
            return;
        }

        _proof = pass.Proof;
        var (answer, code) = AnswerOf(inputs, pass.Now);
        // Last, so that changed facts answer "out of date" and never "not now" because IP could not answer.
        if (_proof is not null && answer == HeldRenewalAnswer.Equal && pass.Now.Row == IpRenewalPeriodRowState.StandingAbandoned && _ip is not null && !_isRecord)
        {
            (answer, code) = await AskIpAsync(_ip, ct).ConfigureAwait(false);
            _ipSaidOpen = answer == HeldRenewalAnswer.Equal;
        }

        if (_proof is null || ((_guard.Decides || _reinstatement is not IpLastingReinstatement.None) && answer != HeldRenewalAnswer.Equal))
        {
            Stop(answer == HeldRenewalAnswer.Equal ? HeldRenewalAnswer.OutOfDate : answer, code);
            return;
        }

        GoOn(answer, code);
    }

    /// <summary>Whether the right's reinstatement alone ends the item: it is not trusted, or the item's period is at or below its limit (task 405d).</summary>
    private bool StopsFor(IpLastingReinstatement reinstatement)
    {
        if (RenewalRightGuard.Session.RefusalOf(reinstatement, _period, _throughPeriod) is not { } code)
            return false;
        Stop(code == ExecutorCodes.PeriodSettled ? HeldRenewalAnswer.NotNeeded : HeldRenewalAnswer.OutOfDate, code);
        return true;
    }

    private void GoOn(HeldRenewalAnswer answer, string code)
    {
        (Answer, GoesOn) = (answer, true);
        if (answer != HeldRenewalAnswer.Equal)
        {
            _logger.LogInformation("[RULES-RENEWAL] held item {ItemId}, run {RunId}: the comparison of its inputs answers {Code}; it is not held back.",
                _itemId, _request.RunId, code);
        }
    }

    /// <summary>
    /// How IP says the item's period stands now, as an answer about the item. Open: the period has no end, and what the comparison said stays. A period that stands
    /// abandoned, or is settled, leaves nothing to confirm. Anything else is "not now", with IP's code for the log. The one place that asks.
    /// </summary>
    private async Task<(HeldRenewalAnswer Answer, string Code)> AskIpAsync(IpRenewalDecisionWriter ip, CancellationToken ct)
    {
        var read = await ip.ReadPeriodStandingAsync(IpRenewalRowId.RowIdOf(_request.RightId, designItemId: null, _period), _request.RightId, _period, ct).ConfigureAwait(false);
        return read.Standing switch
        {
            IpRenewalPeriodStanding.Open => (HeldRenewalAnswer.Equal, string.Empty),
            IpRenewalPeriodStanding.StandingAbandoned => (HeldRenewalAnswer.OutOfDate, ExecutorCodes.PeriodStandingAbandoned),
            IpRenewalPeriodStanding.Settled => (HeldRenewalAnswer.OutOfDate, ExecutorCodes.PeriodSettled),
            _ => (HeldRenewalAnswer.NotAvailable, read.RefusedCode ?? read.UnavailableCode ?? ExecutorCodes.RenewalInputsUnavailable),
        };
    }

    /// <summary>The one reading of a pass for a person: three answers, and a code for the log.</summary>
    private (HeldRenewalAnswer Answer, string Code) AnswerOf(HeldItemInputs inputs, RenewalInputsNow now)
    {
        if (!inputs.Readable)
            return (HeldRenewalAnswer.NotAvailable, ExecutorCodes.RenewalInputsUnavailable);
        if (inputs.Recorded is null)
            return (HeldRenewalAnswer.OutOfDate, ExecutorCodes.RenewalSuperseded);
        if (EndedCodeOf(now.Row, ipDecides: _ip is not null) is { } ended)
            return (HeldRenewalAnswer.OutOfDate, ended);
        // Equal inputs under another planner are not an equal plan: the running planner may give the period other dates.
        if (RenewalInputsReader.PlannerOf(inputs.Recorded) != RenewalPlannerAnswer.Same)
            return (HeldRenewalAnswer.OutOfDate, ExecutorCodes.RenewalSuperseded);
        return now.Inputs switch
        {
            RenewalInputsAnswer.Equal => (HeldRenewalAnswer.Equal, string.Empty),
            RenewalInputsAnswer.NotComputable => (HeldRenewalAnswer.NotAvailable, PlanExecutor.CodeOf(now.Inputs)),
            _ => (HeldRenewalAnswer.OutOfDate, PlanExecutor.CodeOf(now.Inputs)),
        };
    }

    /// <summary>
    /// Why the period's own row leaves nothing to confirm or accept: it is settled, or cannot be told. A standing abandonment is no end here for the do-not-pay
    /// record, nor when <paramref name="ipDecides"/>: IP is asked, or has just said that the period is open.
    /// </summary>
    private string? EndedCodeOf(IpRenewalPeriodRowState row, bool ipDecides) =>
        row == IpRenewalPeriodRowState.StandingAbandoned && (_isRecord || ipDecides) ? null : PlanExecutor.CodeOf(row);

    private void Stop(HeldRenewalAnswer answer, string code)
    {
        (Answer, GoesOn) = (answer, false);
        _logger.LogInformation("[RULES-RENEWAL] held item {ItemId}, run {RunId}: {Answer} ({Code}); nothing written.", _itemId, _request.RunId, answer, code);
    }

    /// <summary>The version one of the named rows had before the facts were read, for the write.</summary>
    public string VersionOf(Guid row) => (_proof ?? throw new InvalidOperationException("The item does not go on.")).VersionOf(row);

    /// <summary>The Task the period already has for <paramref name="task"/>'s member, the item itself (its own row, by its id) not counted. Under the lease. A fault is thrown.</summary>
    public Task<PeriodTaskLookup> FindOtherTaskAsync(RenewalPeriodTaskGuard periodTasks, CreateTaskIntent task, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(periodTasks);
        return periodTasks.FindAsync(_request, task, _itemId, ct);
    }

    /// <summary>
    /// The last steps before the write: when IP said that an abandoned period is open, it is asked once more; then the lease is renewed (IP's answer takes several
    /// reads) and the right's reinstatement is read again (task 405d); and while the comparison decides the period's own row is read last, so an outcome that arrived
    /// since the facts were read is seen. Afterwards <see cref="GoesOn"/> says whether to write.
    /// </summary>
    /// <remarks>
    /// When that last read says the period stands abandoned and IP was not asked in this step, because the row did not say so before, the item is out of date: the
    /// person can ask again, and IP is asked then.
    /// </remarks>
    public async Task ReadyAsync(CancellationToken ct)
    {
        var proof = _proof ?? throw new InvalidOperationException("The item does not go on.");
        try
        {
            var asked = _ipSaidOpen;
            if (asked && await AskIpAsync(_ip!, ct).ConfigureAwait(false) is var (answer, code) && answer != HeldRenewalAnswer.Equal)
            {
                if (_guard.Decides)
                {
                    Stop(answer, code);
                    return;
                }

                GoOn(answer, code);
            }

            _ = await proof.SpendAsync(_request.RightId, _request.RunId, _ruleKey, _period, ct).ConfigureAwait(false);
            var reinstatement = await _guard.ReadReinstatementAsync(_period, ct).ConfigureAwait(false);
            if (StopsFor(reinstatement))
                return;
            if (!RenewalRightGuard.Session.AreSame(_reinstatement, reinstatement) || (reinstatement is not IpLastingReinstatement.None && Answer != HeldRenewalAnswer.Equal))
            {
                Stop(Answer == HeldRenewalAnswer.NotAvailable ? HeldRenewalAnswer.NotAvailable : HeldRenewalAnswer.OutOfDate, ExecutorCodes.RenewalSuperseded);
                return;
            }

            if (_guard.Decides && EndedCodeOf(await proof.ReadPeriodRowAsync(ct).ConfigureAwait(false), ipDecides: asked) is { } ended)
                Stop(HeldRenewalAnswer.OutOfDate, ended);
        }
        catch (RenewalGuardUnavailableException ex)
        {
            Stop(HeldRenewalAnswer.NotAvailable, ex.Code);
        }
    }

    /// <summary>Gives the lease back.</summary>
    public ValueTask DisposeAsync() => _guard.DisposeAsync();
}
