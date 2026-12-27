using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>How a raise about a mistake ended (<see cref="IpRenewalCorrectionIntake"/>).</summary>
internal enum IpRenewalCorrectionState
{
    /// <summary>Done by this call: a Task was made or ended, or an Action recorded; or there was nothing to do (<see cref="IpRenewalCorrectionResult.Code"/> says why).</summary>
    Taken,

    /// <summary>It was done before; nothing new.</summary>
    AlreadyTaken,

    /// <summary>Not taken as things are now (<see cref="IpRenewalCorrectionResult.Code"/>). Never final for IP: the raise can come again.</summary>
    Refused,

    /// <summary>Something could not be read or written now: raise it again later.</summary>
    Unavailable,
}

/// <summary>The result: its state, a stable code (ADR-015), the correction Task and the completion Action, when there is one. Never a stored value.</summary>
internal sealed record IpRenewalCorrectionResult(IpRenewalCorrectionState State, string? Code = null, Guid? TaskId = null, Guid? ActionEventId = null)
{
    /// <summary>The correction Task was made and is assigned to nobody: no one it could be for can read the right.</summary>
    internal bool IsUnassigned { get; init; }
}

/// <summary>The stable codes of <see cref="IpRenewalCorrectionIntake"/> (ADR-015). Each fits <c>sprk_errorcode</c> (50 characters).</summary>
internal static class IpRenewalCorrectionCodes
{
    /// <summary>An empty id, a period out of range, or a raise that is neither a statement nor a true outcome.</summary>
    internal const string InvalidRequest = "rules.ip_correction.invalid_request";

    /// <summary>A contract version this intake does not read.</summary>
    internal const string ContractUnsupported = "rules.ip_correction.contract_unsupported";

    /// <summary>The raise names a design item; the engine plans one series per right.</summary>
    internal const string DesignItemUnsupported = "rules.ip_correction.design_item_unsupported";

    /// <summary>The renewal id is not IP's id of (right, period), or the statement is about another renewal.</summary>
    internal const string RenewalMismatch = "rules.ip_correction.renewal_mismatch";

    /// <summary>The right's statements could not be read: raise it again.</summary>
    internal const string StatementsUnavailable = "rules.ip_correction.statements_unavailable";

    /// <summary>The statement, or the true outcome that answers it, is not a trusted record. Shown for review (logged as an error); no Task is made or ended.</summary>
    internal const string StatementNotTrusted = "rules.ip_correction.statement_not_trusted";

    /// <summary>Answered with Taken: the statement is not in force, so no Task is made.</summary>
    internal const string NotInForce = "rules.ip_correction.not_in_force";

    /// <summary>Answered with Taken: a reinstatement leaves the period behind, so no Task is made.</summary>
    internal const string PeriodSkipped = "rules.ip_correction.period_skipped";

    /// <summary>Answered with Taken: the right is Closed, so no Task is made.</summary>
    internal const string RightClosed = "rules.ip_correction.right_closed";

    /// <summary>Whether the right is Closed could not be read: raise it again.</summary>
    internal const string RightUnavailable = "rules.ip_correction.right_unavailable";

    /// <summary>A true outcome was raised and its statement is still in force: the row does not hold that outcome. Nothing ended.</summary>
    internal const string StillInForce = "rules.ip_correction.still_in_force";

    /// <summary>A true outcome was raised and the reader does not say what it is: the answers do not agree, or the statement is of an earlier row or not there.
    /// Nothing ended.</summary>
    internal const string OutcomeNotKnown = "rules.ip_correction.outcome_not_known";

    /// <summary>No engine row of the right's renewal periods has an Action that is confirmed to be about the right, so there is nothing to file the Task under.</summary>
    internal const string NoSourceAction = "rules.ip_correction.no_source_action";

    /// <summary>The right has more renewal rows than one read takes.</summary>
    internal const string TooManyRows = "rules.ip_correction.too_many_rows";

    /// <summary>Answered with AlreadyTaken: the statement is in force and its Task is closed. No other Task is made.</summary>
    internal const string TaskClosed = "rules.ip_correction.task_closed";

    /// <summary>The correction Task changed while it was being ended: raise it again.</summary>
    internal const string TaskChanged = "rules.ip_correction.task_changed";

    /// <summary>A read or a write faulted: raise it again.</summary>
    internal const string Unavailable = "rules.ip_correction.unavailable";

    /// <summary>The reason of an end: the true outcome was recorded.</summary>
    internal const string MistakeSettled = "rules.ip_correction.mistake_settled";

    /// <summary>The reason of an end: the right lapsed (rule 17).</summary>
    internal const string RightLapsed = "rules.ip_correction.right_lapsed";

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All =
    [
        InvalidRequest, ContractUnsupported, DesignItemUnsupported, RenewalMismatch, StatementsUnavailable, StatementNotTrusted, NotInForce, PeriodSkipped, RightClosed,
        RightUnavailable, StillInForce, OutcomeNotKnown, NoSourceAction, TooManyRows, TaskClosed, TaskChanged, Unavailable, MistakeSettled, RightLapsed,
    ];
}

/// <summary>
/// The engine's entry for IP's two raises about a renewal period that was closed by mistake (spaarke-rules-engine-r1 task 405ad, rules 9 to 13 and 17). Stated:
/// one lasting Task that asks for the true outcome. Settled: that Task ends, and the completion Action of the true outcome is recorded.
/// </summary>
/// <remarks>
/// <para><b>The payload is a claim.</b> It names a period and a Decision Record. Whether a statement is in force, what the true outcome is, the dates, and whether a
/// reinstatement leaves the period behind all come from IP's reader (<see cref="RenewalMistakeStatements"/>), so the order in which the raises arrive does not matter: a
/// true outcome before its statement ends nothing and is taken, and the statement that comes later finds none in force.</para>
/// <para><b>Stated</b> (rules 9 and 10). The Task is <see cref="RightNoticeKinds.ClosedByMistake"/> of <see cref="RightNotice"/>, keyed by the statement's Decision Record,
/// so another mistake on the same row is another Task. When that Task is there and is closed, the
/// answer says so (<see cref="IpRenewalCorrectionCodes.TaskClosed"/>). Once it is there IP is asked again: an answer that arrived in between ends it. Its dates are the row's, also when they are over. It goes to the people of the period's own Tasks, else to those
/// of the engine's normal order for the right's Action, else to nobody, and the result says so. No Task when the statement is not in force or the period was skipped, or while the
/// right is Closed; when a record is not trusted, no Task is made or ended because of it. A trusted true outcome counts
/// also when only the statement it answers is not trusted: the Task ends with it, and nothing of the statement is used (<see cref="RenewalMistakeStatements.IsAnswered"/>).
/// The period is not opened again and no other period is touched.</para>
/// <para><b>Settled</b> (rules 12 and 13). (1) The statement has ended with a true outcome, as the reader says. (2) The open Task of that statement ends with the outcome that
/// belongs to it (<see cref="TaskOutcomeOf"/>); by itself this records nothing. (3) With <see cref="IpRenewalsOptions"/> on, <see cref="IpRenewalCompletionIntake"/> records the
/// completion Action, with all of its own checks; one Action per right, type and period, so an Action that is there keeps its date. Off: the Task ends, no Action is recorded, and
/// the answer is taken with <see cref="IpRenewalCompletionCodes.SwitchedOff"/>, so IP still has a step open: the same raise records the Action once the switch is on. Each step can
/// be repeated.</para>
/// <para><b>The switch.</b> Both raises are taken in both positions; only step 3 asks it.</para>
/// <para><b>Made again</b> (rule 11). <see cref="MakeAgainAsync"/> makes the Task with the first key when no row holds it, else with the next attempt number. Nothing calls it yet; a later slice adds the check that does.</para>
/// <para><b>Callers.</b> IP's gateway, after IP's own access check (ArchTest <c>IpRenewalCorrectionIntakeCallerGuardTests</c>). Logs carry ids, period numbers and codes.</para>
/// <para><b>Placement (CLAUDE.md section 10).</b> In the BFF, beside the completion intake it uses, called in-process by IP: no endpoint, no package, no background work.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="IpRenewalCompletionIntake"/> takes the outcome of a period and stops while the switch
/// is off. (2) Extension: these raises are taken in both positions, and make or end a Task instead of closing a period. (3) Cost of doing nothing: a stated mistake has no
/// Task, and nobody is reminded that the fee may still be owed.</para>
/// </remarks>
internal sealed class IpRenewalCorrectionIntake
{
    /// <summary>The contract major version read here (section 1: a minor version only adds).</summary>
    private const string ContractMajor = "1.";

    private const string CreatedOnColumn = "createdon";

    private static readonly string[] Columns = EngineRowSeal.With([CreatedOnColumn, .. TaskAssigneeRoles.Slots.Select(s => s.Column)]);

    private readonly IGenericEntityService _dataverse;
    private readonly RenewalMistakeStatements _statements;
    private readonly RightNotice _notices;
    private readonly CompletionActionEnqueuer _actions;
    private readonly IpRenewalCompletionIntake _completions;
    private readonly IOptions<IpRenewalsOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<IpRenewalCorrectionIntake> _logger;

    public IpRenewalCorrectionIntake(
        IGenericEntityService dataverse, RenewalMistakeStatements statements, RightNotice notices, CompletionActionEnqueuer actions, IpRenewalCompletionIntake completions,
        IOptions<IpRenewalsOptions> options, TimeProvider time, ILogger<IpRenewalCorrectionIntake> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _statements = statements ?? throw new ArgumentNullException(nameof(statements));
        _notices = notices ?? throw new ArgumentNullException(nameof(notices));
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _completions = completions ?? throw new ArgumentNullException(nameof(completions));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Takes the statement that a period was closed by mistake, or its true outcome (see the class remarks). Safe to repeat. Never throws, except for the caller's own
    /// cancellation: a fault is <see cref="IpRenewalCorrectionState.Unavailable"/>.
    /// </summary>
    internal async Task<IpRenewalCorrectionResult> RaiseAsync(IpClosedByMistakeRaise raise, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(raise);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (Problem(raise) is { } invalid)
            return Ended(raise.RaiseKey, raise.RightId, raise.PeriodNumber, new(IpRenewalCorrectionState.Refused, invalid));

        return await GuardedAsync(raise.RaiseKey, raise.RightId, raise.PeriodNumber, ct, () => raise.StatementId is { } statement
            ? SettleAsync(raise, statement, correlationId, ct)
            : EnsureTaskAsync(raise.RightId, raise.PeriodNumber, raise.DecisionRecordId, raise.RaiseKey, again: false, correlationId, ct)).ConfigureAwait(false);
    }

    /// <summary>
    /// Rule 11: the correction Task of a statement that is in force and has no open one, for the check a later slice adds. The first key when no row holds it, else the
    /// statement with the next attempt number. A Task that is open is the answer; every condition of a first Task is asked again.
    /// </summary>
    internal Task<IpRenewalCorrectionResult> MakeAgainAsync(Guid rightId, int period, Guid statementId, string correlationId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        var key = IpClosedByMistakeRaise.KeyOf(IpRenewalRowId.RowIdOf(rightId, designItemId: null, period), IpClosedByMistakeRaise.StatedKind, statementId);
        return GuardedAsync(key, rightId, period, ct, () => EnsureTaskAsync(rightId, period, statementId, key, again: true, correlationId, ct));
    }

    /// <summary>The outcome the correction Task ends with for a true outcome of IP; null for a text that is none.</summary>
    internal static ContentCompletionOutcome? TaskOutcomeOf(string? trueOutcome) => trueOutcome switch
    {
        IpRenewalDecisionKey.OutcomePaid or IpRenewalDecisionKey.OutcomePaidOtherChannel => ContentCompletionOutcome.Completed,
        IpRenewalDecisionKey.OutcomeNotPayable => ContentCompletionOutcome.NotApplicable,
        IpRenewalDecisionKey.OutcomeAbandoned => ContentCompletionOutcome.Abandoned,
        _ => null,
    };

    /// <summary>What is wrong with the payload alone, or null. The renewal id must be IP's own id of (right, period).</summary>
    private static string? Problem(IpClosedByMistakeRaise raise) =>
        raise.RenewalId == Guid.Empty || raise.RightId == Guid.Empty || raise.PeriodNumber is < 1 or > IpRenewalRowId.MaxPeriod || raise.DecisionRecordId == Guid.Empty
        || raise.StatementId == Guid.Empty || raise.StatementId == raise.DecisionRecordId ? IpRenewalCorrectionCodes.InvalidRequest
        : raise.ContractVersion is null || !raise.ContractVersion.StartsWith(ContractMajor, StringComparison.Ordinal) ? IpRenewalCorrectionCodes.ContractUnsupported
        : raise.DesignItemId is not null ? IpRenewalCorrectionCodes.DesignItemUnsupported
        : raise.RenewalId != IpRenewalRowId.RowIdOf(raise.RightId, designItemId: null, raise.PeriodNumber) ? IpRenewalCorrectionCodes.RenewalMismatch
        : null;

    private async Task<IpRenewalCorrectionResult> GuardedAsync(string key, Guid rightId, int period, CancellationToken ct, Func<Task<IpRenewalCorrectionResult>> take)
    {
        try
        {
            return Ended(key, rightId, period, await take().ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The type, never the message (ADR-015).
            _logger.LogWarning("[RULES-IP-CORRECTION] raise {RaiseKey}: right={RightId}: a read or a write faulted ({ExceptionType}).", key, rightId, ex.GetType().Name);
            return Ended(key, rightId, period, new(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.Unavailable));
        }
    }

    // ── Stated ──

    private async Task<IpRenewalCorrectionResult> EnsureTaskAsync(
        Guid rightId, int period, Guid statementId, string raiseKey, bool again, string correlationId, CancellationToken ct)
    {
        var (stated, no) = await WantedAsync(rightId, period, statementId, ct).ConfigureAwait(false);
        if (no is not null)
        {
            // Answered already. A Task that an earlier try of this raise left open, because the last question below could not be asked, ends now.
            return no.Code == IpRenewalCorrectionCodes.NotInForce ? await EndIfAnsweredAsync(rightId, period, statementId, raiseKey, ct).ConfigureAwait(false) ?? no : no;
        }

        var subject = statementId.ToString("D");
        var attempt = 1;
        if (again)
        {
            var tasks = await _notices.TasksOfAsync(rightId, RightNoticeKinds.ClosedByMistake, subject, ct).ConfigureAwait(false);
            if (tasks.Code is not null)
                return new(tasks.IsFault ? IpRenewalCorrectionState.Unavailable : IpRenewalCorrectionState.Refused, tasks.Code);
            attempt = tasks.Tasks.Select(t => t.Attempt).DefaultIfEmpty(0).Max() + 1;
        }

        var (origin, noOrigin) = await OriginOfAsync(rightId, period, ct).ConfigureAwait(false);
        if (origin is null)
            return noOrigin!;

        var today = TodayIn(origin.OfficeZone);
        var made = await _notices.MakeAsync(
            new EngineRunRoute(EngineRunKind.Evaluation, CompletionActionKey.RunIdFor(RightNotice.MemberKeyOf(RightNoticeKinds.ClosedByMistake, subject, attempt)!, raiseKey)),
            new RightNoticeRequest(origin.SourceAction, rightId, RightNoticeKinds.ClosedByMistake, subject, token => StillWantedAsync(rightId, period, statementId, token))
            {
                Attempt = attempt,
                PeriodNumber = period,
                DueDate = stated!.DueDate,
                FinalDate = stated.LastPayableDate,
                PassedDates = new[] { stated.DueDate, stated.LastPayableDate }.OfType<DateOnly>().Where(d => d < today).Distinct().ToList(),
                OfficeTimeZone = origin.OfficeZone,
                People = origin.People,
                CorrelationId = correlationId,
            }, ct).ConfigureAwait(false);
        // A true outcome that is recorded while the Task is made ends it here: IP is asked again now that the Task is there.
        if (made is { Outcome: RightNoticeOutcome.Made or RightNoticeOutcome.AlreadyThere }
            && await EndIfAnsweredAsync(rightId, period, statementId, raiseKey, ct).ConfigureAwait(false) is { } ended)
        {
            return ended;
        }

        return made.Outcome switch
        {
            RightNoticeOutcome.Made => new(IpRenewalCorrectionState.Taken, null, made.TaskId) { IsUnassigned = made.IsUnassigned },
            RightNoticeOutcome.AlreadyThere => new(IpRenewalCorrectionState.AlreadyTaken, made.IsOpen ? null : IpRenewalCorrectionCodes.TaskClosed, made.TaskId),
            RightNoticeOutcome.NotWanted => new(IpRenewalCorrectionState.Taken, IpRenewalCorrectionCodes.NotInForce),
            RightNoticeOutcome.Refused => new(IpRenewalCorrectionState.Refused, made.Code),
            _ => new(IpRenewalCorrectionState.Unavailable, made.Code),
        };
    }

    /// <summary>
    /// Ends the open Task of <paramref name="statementId"/> when the statement has a true outcome now; null when it has none that counts. What cannot be read or ended
    /// is Unavailable, so the raise comes again. The Action of the outcome belongs to the outcome's own raise.
    /// </summary>
    private async Task<IpRenewalCorrectionResult?> EndIfAnsweredAsync(Guid rightId, int period, Guid statementId, string raiseKey, CancellationToken ct)
    {
        if (await _statements.ReadAsync(rightId, ct).ConfigureAwait(false) is not { } statements)
            return new(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.StatementsUnavailable);
        if (statements.InForce.Any(s => s.StatementId == statementId)
            || AnswerTo(statements, statementId) is not { } settled || settled.RenewalId != IpRenewalRowId.RowIdOf(rightId, designItemId: null, period)
            || TaskOutcomeOf(settled.TrueOutcome) is not { } outcome)
        {
            return null;
        }

        var (ended, stopped) = await EndTaskAsync(rightId, statementId, raiseKey, outcome, ct).ConfigureAwait(false);
        return stopped ?? new(IpRenewalCorrectionState.Taken, IpRenewalCorrectionCodes.NotInForce, ended);
    }

    /// <summary>The true outcome of <paramref name="statementId"/> that counts: of a trusted statement, or a trusted one of a statement that is not; else null.</summary>
    private static IpSettledMistake? AnswerTo(IpMistakeStatements statements, Guid statementId) =>
        statements.Settled.FirstOrDefault(s => s.StatementId == statementId)
        ?? statements.SettledNotTrusted.FirstOrDefault(s => s.StatementId == statementId && RenewalMistakeStatements.IsAnswered(s));

    /// <summary>
    /// The statement when a Task is to be there for it (rules 9 and 10), or how the raise ends without one. Every read that fails is Unavailable, never "none".
    /// </summary>
    private async Task<(IpClosedByMistake? Stated, IpRenewalCorrectionResult? No)> WantedAsync(Guid rightId, int period, Guid statementId, CancellationToken ct)
    {
        if (await _statements.ReadAsync(rightId, ct).ConfigureAwait(false) is not { } statements)
            return (null, new(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.StatementsUnavailable));
        if (statements.InForce.FirstOrDefault(s => s.StatementId == statementId) is not { } stated)
            return (null, new(IpRenewalCorrectionState.Taken, IpRenewalCorrectionCodes.NotInForce));
        if (!stated.Trusted)
            return (null, new(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.StatementNotTrusted));
        if (stated.RenewalId != IpRenewalRowId.RowIdOf(rightId, designItemId: null, period))
            return (null, new(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.RenewalMismatch));
        if (stated.SkippedByReinstatement == true)
            return (null, new(IpRenewalCorrectionState.Taken, IpRenewalCorrectionCodes.PeriodSkipped));

        var (state, faultType) = await EvaluateActionJobHandler.SubjectStateOfAsync(_dataverse, rightId, ct).ConfigureAwait(false);
        switch (state)
        {
            case EvaluateActionJobHandler.SubjectState.Evaluate:
                return (stated, null);
            case EvaluateActionJobHandler.SubjectState.Closed:
                return (null, new(IpRenewalCorrectionState.Taken, IpRenewalCorrectionCodes.RightClosed));
            default:
                _logger.LogWarning("[RULES-IP-CORRECTION] right={RightId}: its lifecycle could not be read ({ExceptionType}).", rightId, faultType);
                return (null, new(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.RightUnavailable));
        }
    }

    /// <summary>Asked just before the Task is made: every condition again. An answer that could not be read is a fault, which the notice retries.</summary>
    private async Task<bool> StillWantedAsync(Guid rightId, int period, Guid statementId, CancellationToken ct)
    {
        var (stated, no) = await WantedAsync(rightId, period, statementId, ct).ConfigureAwait(false);
        return no is { State: IpRenewalCorrectionState.Unavailable }
            ? throw new InvalidOperationException($"Whether the correction Task is still wanted could not be read ({no.Code}).")
            : stated is not null;
    }

    /// <summary>What the correction Task takes from the engine's own rows: the Action it is filed under, the period's people, and the office's zone.</summary>
    private sealed record Origin(Guid SourceAction, IReadOnlyList<Guid> People, string? OfficeZone);

    /// <summary>
    /// The origin of a correction Task: the Action the period was raised under, else the one of its latest Task, else the one of the right's latest renewal row; each
    /// only when it is confirmed to be about the right. The people are those of the period's Tasks, open or closed, the latest first. Without any, and without a claim row of the
    /// period, the mark of the period says whether a person deleted the Action it was raised under (task 405an): then there is no Task to file, and the period is corrected by hand.
    /// </summary>
    private async Task<(Origin? Origin, IpRenewalCorrectionResult? No)> OriginOfAsync(Guid rightId, int period, CancellationToken ct)
    {
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (await IpRenewalCompletionIntake.ReadPeriodRowsAsync(_dataverse, rightId, Columns, ct).ConfigureAwait(false) is not { } rows)
            return (null, new(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.TooManyRows));

        var own = rows
            .OrderByDescending(r => r.GetAttributeValue<DateTime?>(CreatedOnColumn) ?? DateTime.MinValue).ThenBy(r => r.Id)
            .Select(r => (Row: r, Verified: EngineRowSeal.VerifyAndLog(r, app, _logger, "origin of a correction Task").Verified))
            .Where(r => r.Verified is { } v && v.RightId == rightId)
            .Select(r => (r.Row, Verified: r.Verified!))
            .ToList();
        var ofPeriod = own.Where(r => RenewalTaskMember.AnyPeriodOf(r.Verified.MemberKey) == period).ToList();
        var tasks = ofPeriod.Where(r => RenewalTaskMember.TaskPeriodOf(r.Verified.MemberKey) is not null).ToList();
        var people = tasks.SelectMany(t => TaskAssigneeRoles.Slots.Select(s => t.Row.GetAttributeValue<EntityReference>(s.Column)?.Id)).OfType<Guid>()
            .Where(p => p != Guid.Empty).Distinct().ToList();
        var zone = ofPeriod.Select(r => r.Verified.OfficeTimeZone).FirstOrDefault(z => !string.IsNullOrWhiteSpace(z));

        var claim = IpRenewalCompletionIntake.ClaimOf(rows, rightId, period, app, _logger)?.SourceAction;
        var candidates = new[] { claim }.Concat(tasks.Select(t => t.Verified.SourceActionId)).Concat(own.Select(r => r.Verified.SourceActionId))
            .OfType<Guid>().Where(a => a != Guid.Empty).Distinct();
        foreach (var action in candidates)
        {
            if (await _actions.ConfirmedRightOfAsync(action, app, ct).ConfigureAwait(false) == rightId)
                return (new Origin(action, people, zone), null);
        }

        if (rows.Any(r => RenewalTaskMember.ClaimPeriodOf(r.GetAttributeValue<string>(EngineEventColumns.MemberKey)) == period))
            return (null, new(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.NoSourceAction));
        return (null, (await RunRecorder.ReadDeletedPeriodAsync(_dataverse, rightId, period, ct).ConfigureAwait(false)).State switch
        {
            ActionDeletedState.Found => new(IpRenewalCorrectionState.Refused, IpRenewalCompletionCodes.MistakeAfterDelete),
            ActionDeletedState.NotFound => new(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.NoSourceAction),
            _ => new(IpRenewalCorrectionState.Unavailable, IpRenewalCompletionCodes.DeletedUnreadable),
        });
    }

    /// <summary>Today at the office, or the UTC day when its zone is not known.</summary>
    private DateOnly TodayIn(string? officeZone)
    {
        var zone = officeZone is null ? null : DateTimeZoneProviders.Tzdb.GetZoneOrNull(officeZone);
        return Instant.FromDateTimeOffset(_time.GetUtcNow()).InZone(zone ?? DateTimeZone.Utc).Date.ToDateOnly();
    }

    // ── Settled ──

    private async Task<IpRenewalCorrectionResult> SettleAsync(IpClosedByMistakeRaise raise, Guid statementId, string correlationId, CancellationToken ct)
    {
        if (await _statements.ReadAsync(raise.RightId, ct).ConfigureAwait(false) is not { } statements)
            return new(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.StatementsUnavailable);
        if (statements.InForce.FirstOrDefault(s => s.StatementId == statementId) is { } standing)
            return new(IpRenewalCorrectionState.Refused, standing.Trusted ? IpRenewalCorrectionCodes.StillInForce : IpRenewalCorrectionCodes.StatementNotTrusted);
        var answer = AnswerTo(statements, statementId);
        if (answer is null && statements.SettledNotTrusted.Any(s => s.StatementId == statementId))
            return new(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.StatementNotTrusted);
        if (answer is not { } settled || TaskOutcomeOf(settled.TrueOutcome) is not { } outcome)
            return new(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.OutcomeNotKnown);
        if (settled.RenewalId != raise.RenewalId)
            return new(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.RenewalMismatch);

        var (endedTask, stopped) = await EndTaskAsync(raise.RightId, statementId, raise.RaiseKey, outcome, ct).ConfigureAwait(false);
        if (stopped is not null)
            return stopped;
        if (!_options.Value.Enabled)
            return new(endedTask is null ? IpRenewalCorrectionState.AlreadyTaken : IpRenewalCorrectionState.Taken, IpRenewalCompletionCodes.SwitchedOff, endedTask);

        // The Task's own end records nothing; the period's completion Action is recorded here, under all of the completion intake's checks. It dates it from IP's row.
        // When the outcome was decided comes from its trusted Decision Record, as IP's reader answered above (AnswerTo gives no other), never from the raise.
        var recorded = await _completions.RaiseAsync(
            new IpRenewalCompletion(raise.ContractVersion, raise.RenewalId, raise.RightId, DesignItemId: null, raise.PeriodNumber, CompletionKindOf(settled.TrueOutcome!), settled.TrueOutcome!,
                LocalDate.FromDateOnly(raise.DueDate), IpPeriodClosedRaise.ActorKind, raise.DecisionRecordId, Instant.FromDateTimeOffset(raise.OccurredAt))
            {
                SettlesMistake = true,
                SettledAt = settled.SettledOn is { } on ? Instant.FromDateTimeUtc(IpRenewalDecisionKey.ToStoredSecond(on)) : null,
            },
            correlationId, ct).ConfigureAwait(false);
        return recorded.State switch
        {
            IpRenewalCompletionState.Enqueued => new(IpRenewalCorrectionState.Taken, null, endedTask, recorded.ActionEventId),
            IpRenewalCompletionState.AlreadyRecorded =>
                new(endedTask is null ? IpRenewalCorrectionState.AlreadyTaken : IpRenewalCorrectionState.Taken, null, endedTask, recorded.ActionEventId),
            // The engine never raised the period, so it has no completion Action to record: the next period comes from the facts.
            IpRenewalCompletionState.Refused when recorded.Code == IpRenewalCompletionCodes.PeriodNeverRaised =>
                new(endedTask is null ? IpRenewalCorrectionState.AlreadyTaken : IpRenewalCorrectionState.Taken, recorded.Code, endedTask),
            IpRenewalCompletionState.Refused => new(IpRenewalCorrectionState.Refused, recorded.Code, endedTask),
            _ => new(IpRenewalCorrectionState.Unavailable, recorded.Code, endedTask),
        };
    }

    /// <summary>What the completion intake takes for a true outcome that <see cref="TaskOutcomeOf"/> knows.</summary>
    private static IpRenewalOutcomeKind CompletionKindOf(string trueOutcome) => trueOutcome switch
    {
        IpRenewalDecisionKey.OutcomeNotPayable => IpRenewalOutcomeKind.NotPayable,
        IpRenewalDecisionKey.OutcomeAbandoned => IpRenewalOutcomeKind.LapseInstructed,
        _ => IpRenewalOutcomeKind.Completed,
    };

    /// <summary>
    /// Ends the open Task of <paramref name="statementId"/>, of whatever attempt, and of no other statement. The Task that was ended, or null when none was open; or
    /// how the raise stops: nothing is recorded while the Task may still be open.
    /// </summary>
    private async Task<(Guid? Ended, IpRenewalCorrectionResult? Stopped)> EndTaskAsync(
        Guid rightId, Guid statementId, string raiseKey, ContentCompletionOutcome outcome, CancellationToken ct)
    {
        var subject = statementId.ToString("D");
        var tasks = await _notices.TasksOfAsync(rightId, RightNoticeKinds.ClosedByMistake, subject, ct).ConfigureAwait(false);
        if (tasks.Code is not null)
            return (null, new(tasks.IsFault ? IpRenewalCorrectionState.Unavailable : IpRenewalCorrectionState.Refused, tasks.Code));

        Guid? ended = null;
        foreach (var task in tasks.Tasks.Where(t => t.IsOpen))
        {
            if (task.RowVersion is not { } version)
                return (ended, new(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.TaskChanged, task.TaskId));
            var write = await _notices.EndAsync(
                new RightNoticeEnd(task.TaskId, version, rightId, RightNoticeKinds.ClosedByMistake, outcome, IpRenewalCorrectionCodes.MistakeSettled, TodayIn(null),
                    CompletionActionKey.RunIdFor(RightNotice.MemberKeyOf(RightNoticeKinds.ClosedByMistake, subject, task.Attempt)!, raiseKey)), ct).ConfigureAwait(false);
            switch (write.Outcome)
            {
                case EngineEventWriteOutcome.Written:
                    ended = task.TaskId;
                    break;
                case EngineEventWriteOutcome.NotFound:
                    break; // deleted since the read: nothing is left open
                case EngineEventWriteOutcome.Conflict:
                    return (ended, new(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.TaskChanged, task.TaskId));
                default:
                    return (ended, new(IpRenewalCorrectionState.Refused, write.ReasonCode ?? IpRenewalCorrectionCodes.TaskChanged, task.TaskId));
            }
        }

        return (ended, null);
    }

    /// <summary>One line per raise. What a person has to look at is an error: a record that is not trusted, and an outcome or an Action that nothing tells.</summary>
    private IpRenewalCorrectionResult Ended(string key, Guid rightId, int period, IpRenewalCorrectionResult result)
    {
        var level = result.State is IpRenewalCorrectionState.Taken or IpRenewalCorrectionState.AlreadyTaken ? (result.IsUnassigned ? LogLevel.Warning : LogLevel.Information)
            : result.Code is IpRenewalCorrectionCodes.StatementNotTrusted or IpRenewalCorrectionCodes.OutcomeNotKnown or IpRenewalCorrectionCodes.NoSourceAction
                or IpRenewalCompletionCodes.MistakeAfterDelete or CompletionCodes.DeletedByPerson ? LogLevel.Error
            : LogLevel.Warning;
        _logger.Log(level, "[RULES-IP-CORRECTION] raise {RaiseKey}: {State} ({Code}): right={RightId} period={Period} task={TaskId} action={ActionEventId}, unassigned: {Unassigned}.",
            key, result.State, result.Code, rightId, period, result.TaskId, result.ActionEventId, result.IsUnassigned);
        return result;
    }
}
