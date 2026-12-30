using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>How a handler applies an intent: for real (the Auto gate), or as a draft a person sends (the Draft gate, when it can draft).</summary>
internal enum OutcomeApplyMode
{
    /// <summary>Make the effect.</summary>
    Apply,

    /// <summary>Make a draft of the effect for a person to review and send (FR-36; external email is draft only, D-DK-08).</summary>
    Draft,
}

/// <summary>What a handler is given for one intent.</summary>
/// <param name="Request">The run being executed.</param>
/// <param name="Intent">The intent.</param>
/// <param name="Gate">The effective gate (<see cref="GatePolicy"/>).</param>
/// <param name="Route">The engine run route every engine write of the run carries.</param>
/// <param name="ClaimEventId">The row holding the intent's claim, once claimed.</param>
internal sealed record OutcomeContext(PlanExecutionRequest Request, PlanIntent Intent, ContentGate Gate, EngineRunRoute Route, Guid? ClaimEventId = null);

/// <summary>
/// A handler's answer: applied, refused for good with a stable code (a refusal is recorded and the plan goes on), or still owed after the final
/// delivery (<see cref="StillOwed"/>: the plan goes on, then the run fails).
/// </summary>
internal sealed record OutcomeApplyResult(bool Applied, string? Code = null)
{
    /// <summary>Applied.</summary>
    public static OutcomeApplyResult Done { get; } = new(true);

    /// <summary>Refused for good (retrying will not help).</summary>
    public static OutcomeApplyResult Refused(string code) => new(false, code);

    /// <summary>
    /// Task 405c (uac-r2 2026-12-22): not applied on the run's final delivery, and not refused either: the effect is still owed. The rest of the
    /// plan runs, and then the execution fails with <paramref name="code"/>, so the run is Failed and a re-drive of it finishes this intent.
    /// </summary>
    public static OutcomeApplyResult StillOwed(string code) => new(false, code) { FailsRun = true };

    /// <summary>True only for <see cref="StillOwed"/>.</summary>
    public bool FailsRun { get; init; }

    /// <summary>
    /// Task 405c: how IP says the renewal period stands, from the RaiseRenewal handler's own W3 answer at this delivery; null from every other
    /// handler. The executor chooses the period's Tasks from it, and takes null as not confirmed.
    /// </summary>
    public IpRenewalPeriodStanding? PeriodStanding { get; init; }

    /// <summary>
    /// Task 405ap: the moment of the standing decision (UTC, at the stored second), as IP gives it with <see cref="IpRenewalPeriodStanding.StandingAbandoned"/>; null with
    /// every other standing and from every other handler. The period's do-not-pay record is closed on its UTC day. Never logged.
    /// </summary>
    public DateTime? DecidedOn { get; init; }
}

/// <summary>
/// One intent kind's handler (tasks 403 to 407 build them; task 402 builds the loop that calls them). The executor takes the intent's claim
/// first (one <c>sprk_event</c> row keyed by the intent id, with the columns <see cref="ClaimColumns"/> gives); only the delivery that took the
/// claim, or a later delivery of the SAME run resuming it, calls <see cref="ApplyAsync"/>.
/// </summary>
/// <remarks>
/// <para><b>Contract.</b> <see cref="ClaimColumns"/> never names a stamp, the origin, the owner or a filing lookup (the creator writes those,
/// and refuses a handler that names them). For an event-shaped outcome (a Task) the claim row IS the effect, so <see cref="ApplyAsync"/> may
/// do nothing more. <see cref="ApplyAsync"/> must be idempotent on the intent id: two deliveries of one run may both reach it.
/// <see cref="CompensateAsync"/> undoes what <see cref="ApplyAsync"/> did for THIS intent only; the executor then releases the claim.</para>
/// <para>A thrown exception is a fault (the run is retried); <see cref="OutcomeApplyResult.Refused"/> is a permanent refusal.</para>
/// </remarks>
internal interface IOutcomeHandler
{
    /// <summary>The kind this handler applies.</summary>
    IntentKind Kind { get; }

    /// <summary>Whether this kind has a draft form (FR-36). A Draft gate on a kind without one is held for confirmation instead.</summary>
    bool CanDraft { get; }

    /// <summary>
    /// Whether this deployment lets the handler run (task 405b). A handler that is switched off is as if it were not registered: the registry
    /// answers <see cref="OutcomeHandlerStatus.NotAvailable"/> and its intents are held (<see cref="IntentState.HeldNoHandler"/>), never refused.
    /// </summary>
    bool IsEnabled => true;

    /// <summary>The claim row's ordinary columns for this intent at this gate (Web API names, JSON values).</summary>
    IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context);

    /// <summary>Applies (or drafts) the intent after its claim was taken.</summary>
    Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct);

    /// <summary>Undoes this intent's own partial effect after a fault.</summary>
    Task CompensateAsync(OutcomeContext context, CancellationToken ct);
}

/// <summary>
/// The handler of <see cref="IntentKind.RaiseRenewal"/> (task 405n): it applies only with the renewal guard's proof, so the executor calls
/// <see cref="RaiseAsync"/> and <see cref="IOutcomeHandler.ApplyAsync"/> faults.
/// </summary>
internal interface IRenewalOutcomeHandler : IOutcomeHandler
{
    /// <summary>Raises the period, using <paramref name="proof"/> for the one write.</summary>
    Task<OutcomeApplyResult> RaiseAsync(OutcomeContext context, RenewalWriteProof proof, CancellationToken ct);
}
