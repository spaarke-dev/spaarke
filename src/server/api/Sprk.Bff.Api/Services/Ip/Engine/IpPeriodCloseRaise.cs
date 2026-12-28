using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S4): tells the rules engine, after the row was written, that a person closed a period, stated
/// that it was closed by mistake, or recorded its true outcome. It never throws and never changes the caller's answer; it logs one line with ids and codes.
/// </summary>
/// <remarks>
/// <para><b>What is lost.</b> A raise the engine did not take is an Error (<see cref="FailedCode"/>): the period's Tasks, or the statement's Task, wait until the
/// request is sent again, which raises under the same key. Not lost are <see cref="IpRaiseOutcomeKind.NoEngine"/>
/// (no engine, or one that does not take this raise yet) and, for a close only, the two final refusals <see cref="PeriodNeverRaisedCode"/> and
/// <see cref="PeriodEndedNotPaidCode"/>. Every other refusal counts as lost, whatever its code.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpReopenRaise"/>, <see cref="IpReinstatementRaise"/> and
/// <see cref="IpCreatingActionRaiser"/>. Extension: each is about the right and names no period; the gateway they share is the one extended. Cost of doing
/// nothing: the next period never starts after a person's close.</para>
/// </remarks>
internal static class IpPeriodCloseRaise
{
    /// <summary>The code of a raise that was not taken; the reason's own code is logged beside it.</summary>
    internal const string FailedCode = "ip_period_close.raise_failed";

    internal const string NotWiredCode = "ip_engine.period_close_no_gateway";
    internal const string FaultCode = "ip_engine.period_close_fault";

    /// <summary>A final refusal of a close: the engine never raised this period, so it has nothing to complete and a repeat changes nothing. A statement
    /// or a true outcome asks for more than a completion, so for them it is a refusal as any other.</summary>
    internal const string PeriodNeverRaisedCode = "rules.ip_completion.period_never_raised";

    /// <summary>The other final refusal of a close: the row the engine read says that the period ended as not paid, so no Task is closed and a repeat changes
    /// nothing. For a statement or a true outcome it is a refusal as any other, too.</summary>
    internal const string PeriodEndedNotPaidCode = "rules.ip_completion.period_ended_not_paid";

    /// <summary>With a raise that was taken: the Task for it is already closed. The engine defines this code.</summary>
    internal const string TaskClosedCode = "rules.ip_correction.task_closed";

    /// <summary>The codes of a raise that was taken and leaves nothing to say: the engine did it, or had nothing to do for it. Any other code says something.</summary>
    private static readonly string[] FinishedCodes =
    [
        RulesEngineIpGateway.EnqueuedCode, RulesEngineIpGateway.AlreadyEnqueuedCode, IpRenewalCorrectionCodes.NotInForce, IpRenewalCorrectionCodes.PeriodSkipped,
        IpRenewalCorrectionCodes.RightClosed, PeriodNeverRaisedCode,
    ];

    /// <summary>Raises the close that <paramref name="facts"/> record: Paid by another channel completes the period, Not payable has a raise of its own.</summary>
    internal static Task<IpRaiseOutcome> AfterCloseAsync(
        Func<IIpRulesEngineGateway?>? resolveGateway, IpPeriodCloseFacts facts, DateTimeOffset occurredAt, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var raise = new IpPeriodClosedRaise(
            IpFactReadModel.ContractVersion, facts.RenewalId, facts.RightId, facts.DesignItemId, facts.PeriodNumber, facts.Outcome, facts.DueDate, facts.RecordId, occurredAt);
        return RaiseAsync(
            resolveGateway,
            gateway => raise.Kind == IpPeriodClosedRaise.NotPayableKind
                ? gateway.RaisePeriodNotPayableAsync(raise, facts.ClosedBy, CancellationToken.None)
                : gateway.RaisePeriodCompletedAsync(raise, facts.ClosedBy, CancellationToken.None),
            raise.Kind, raise.RenewalId, raise.RightId, raise.DecisionRecordId, logger);
    }

    /// <summary>Raises the statement that a period was closed by mistake.</summary>
    internal static Task<IpRaiseOutcome> AfterStatementAsync(
        Func<IIpRulesEngineGateway?>? resolveGateway, IpMistakeStatementFacts facts, DateOnly dueDate, DateOnly lastPayableDate, DateTimeOffset occurredAt,
        Guid actingUserId, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return RaiseMistakeAsync(
            resolveGateway,
            new IpClosedByMistakeRaise(
                IpFactReadModel.ContractVersion, facts.RenewalId, facts.RightId, facts.DesignItemId, facts.PeriodNumber, facts.RecordId, StatementId: null,
                OutcomeCode: null, dueDate, lastPayableDate, occurredAt),
            actingUserId, logger);
    }

    /// <summary>Raises the true outcome of such a period, also when it is the outcome the period already had.</summary>
    internal static Task<IpRaiseOutcome> AfterTrueOutcomeAsync(
        Func<IIpRulesEngineGateway?>? resolveGateway, IpTrueOutcomeFacts facts, DateOnly dueDate, DateOnly lastPayableDate, DateTimeOffset occurredAt, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return RaiseMistakeAsync(
            resolveGateway,
            new IpClosedByMistakeRaise(
                IpFactReadModel.ContractVersion, facts.RenewalId, facts.RightId, facts.DesignItemId, facts.PeriodNumber, facts.RecordId, facts.StatementId,
                facts.TrueOutcome, dueDate, lastPayableDate, occurredAt),
            facts.RecordedBy, logger);
    }

    /// <summary>Whether the engine still has to be told: anything but taken, no engine, or a final refusal of a close.</summary>
    /// <param name="kind">The raise's kind (<see cref="IpPeriodClosedRaise.Kind"/>, <see cref="IpClosedByMistakeRaise.Kind"/>).</param>
    internal static bool IsLost(string kind, IpRaiseOutcome outcome) => outcome.Kind switch
    {
        IpRaiseOutcomeKind.Enqueued or IpRaiseOutcomeKind.AlreadyEnqueued or IpRaiseOutcomeKind.NoEngine => false,
        IpRaiseOutcomeKind.Refused => !(IsPeriodNeverRaised(outcome) || IsPeriodEndedNotPaid(outcome)) || kind is not (IpPeriodClosedRaise.CompletedKind or IpPeriodClosedRaise.NotPayableKind),
        _ => true,
    };

    /// <summary>Whether the engine took the raise.</summary>
    internal static bool IsTaken(IpRaiseOutcome outcome) => outcome.Kind is IpRaiseOutcomeKind.Enqueued or IpRaiseOutcomeKind.AlreadyEnqueued;

    /// <summary>Whether the engine took the raise and nothing is left to say about it.</summary>
    internal static bool IsFinished(IpRaiseOutcome outcome) => IsTaken(outcome) && !outcome.IsUnassigned && FinishedCodes.Contains(outcome.Code, StringComparer.Ordinal);

    /// <summary>Whether the engine planned nothing because its renewals are switched off, whether or not it took the raise.</summary>
    internal static bool IsSwitchedOff(IpRaiseOutcome outcome) => outcome.Code == IpRenewalCompletionCodes.SwitchedOff;

    /// <summary>Whether the engine answered a close with <see cref="PeriodNeverRaisedCode"/>.</summary>
    internal static bool IsPeriodNeverRaised(IpRaiseOutcome outcome) => outcome is { Kind: IpRaiseOutcomeKind.Refused, Code: PeriodNeverRaisedCode };

    /// <summary>Whether the engine answered a close with <see cref="PeriodEndedNotPaidCode"/>.</summary>
    internal static bool IsPeriodEndedNotPaid(IpRaiseOutcome outcome) => outcome is { Kind: IpRaiseOutcomeKind.Refused, Code: PeriodEndedNotPaidCode };

    private static Task<IpRaiseOutcome> RaiseMistakeAsync(
        Func<IIpRulesEngineGateway?>? resolveGateway, IpClosedByMistakeRaise raise, Guid actingUserId, ILogger logger) =>
        RaiseAsync(
            resolveGateway, gateway => gateway.RaiseClosedByMistakeAsync(raise, actingUserId, CancellationToken.None),
            raise.Kind, raise.RenewalId, raise.RightId, raise.DecisionRecordId, logger);

    /// <summary>The one path of every raise. The gateway is resolved inside the try, and the request's cancellation never reaches it.</summary>
    private static async Task<IpRaiseOutcome> RaiseAsync(
        Func<IIpRulesEngineGateway?>? resolveGateway, Func<IIpRulesEngineGateway, Task<IpRaiseOutcome>> raise, string kind, Guid renewalId, Guid rightId,
        Guid recordId, ILogger logger)
    {
        IpRaiseOutcome? outcome;
        try
        {
            outcome = resolveGateway?.Invoke() is { } gateway
                ? await raise(gateway).ConfigureAwait(false)
                : new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, NotWiredCode);
        }
        catch (Exception)
        {
            outcome = null;
        }

        outcome ??= new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, FaultCode);
        // The switch is off by decision: the period is met again once it is on, so this is not a fault.
        var switchedOff = IsSwitchedOff(outcome);
        if (IsLost(kind, outcome))
        {
            logger.Log(switchedOff ? LogLevel.Warning : LogLevel.Error,
                "[IP-ENGINE] period raise not taken | Kind: {Kind} | RenewalId: {RenewalId} | RightId: {RightId} | RecordId: {RecordId} | Code: {Code} | Reason: {Reason}",
                kind, renewalId, rightId, recordId, FailedCode, outcome.Code);
        }
        else
        {
            logger.Log(switchedOff ? LogLevel.Warning : LogLevel.Information,
                "[IP-ENGINE] period raise | Kind: {Kind} | RenewalId: {RenewalId} | RightId: {RightId} | RecordId: {RecordId} | Code: {Code}",
                kind, renewalId, rightId, recordId, outcome.Code);
        }

        return outcome;
    }
}
