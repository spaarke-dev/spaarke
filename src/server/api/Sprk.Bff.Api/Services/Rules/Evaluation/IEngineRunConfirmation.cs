namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2a; uac-r2 2026-12-11, run-binding and run token item 6): whether an engine run id names a run the
/// server recorded whose Confirm-gated intent <c>intentId</c> is still open and regards a right or family of <c>familyId</c>. The IP family
/// wizard's commit and completion bind a rules-engine run to its wizard run row only when this answers
/// <see cref="EngineRunConfirmationResult.Known"/>; every other answer is the commit's one generic refusal.
/// </summary>
/// <remarks>
/// <para><b>Owner.</b> The rules engine implements it (task 406, spaarke-rules-engine-r1) from its own run record. Until then the BFF
/// registers <see cref="UnavailableEngineRunConfirmation"/> (TryAdd), which knows no run, so the engine path fails closed.</para>
/// <para><b>Callers are pinned.</b> Only the IP family wizard's run binding (<c>IpWizardRunBinding.BindAsync</c>, the one run-id rule of the
/// commit and completion paths) may call <see cref="VerifyAsync"/>, after the caller passed the commit's gate fresh
/// (<c>Spaarke.ArchTests.IpWizardRunBindingGuardTests</c>).</para>
/// <para><b>One answer for every "no".</b> An unknown run, a decided intent, another intent of the run, another family's run and a fault are
/// all <see cref="EngineRunConfirmationResult.NotKnown"/>, with no reason, so the answer is not an existence oracle.</para>
/// </remarks>
public interface IEngineRunConfirmation
{
    /// <summary>
    /// <see cref="EngineRunConfirmationResult.Known"/> when <paramref name="runId"/> is a recorded engine run whose open Confirm-gated
    /// intent <paramref name="intentId"/> regards a right or family of <paramref name="familyId"/>; otherwise
    /// <see cref="EngineRunConfirmationResult.NotKnown"/>.
    /// </summary>
    Task<EngineRunConfirmationResult> VerifyAsync(Guid runId, Guid familyId, Guid intentId, CancellationToken ct);
}

/// <summary>Task 037b (b2a): <see cref="IEngineRunConfirmation.VerifyAsync"/>'s answer: <see cref="Known"/> or the one <see cref="NotKnown"/>.</summary>
public abstract record EngineRunConfirmationResult
{
    private EngineRunConfirmationResult()
    {
    }

    /// <summary>The single "no" answer: no reason, no detail.</summary>
    public static EngineRunConfirmationResult NotKnown { get; } = new NotKnownResult();

    /// <summary>The run is recorded and its intent is open, Confirm-gated and regards this family.</summary>
    /// <param name="RunId">The engine run.</param>
    /// <param name="ActionEventId">The Action event the run evaluated.</param>
    /// <param name="RightId">The right the intent regards.</param>
    /// <param name="FamilyId">The right's family.</param>
    /// <param name="IntentId">The open intent.</param>
    /// <param name="WizardAction">The family wizard action code the intent proposes (e.g. <c>pct-national-phase</c>), derived by the engine
    /// from the intent itself, never from the request; the binding compares it with the request's action (uac-r2 b2a pass 2, F4).</param>
    public sealed record Known(Guid RunId, Guid ActionEventId, Guid RightId, Guid FamilyId, Guid IntentId, string WizardAction)
        : EngineRunConfirmationResult;

    private sealed record NotKnownResult : EngineRunConfirmationResult;
}

/// <summary>
/// Task 037b (b2a): the fail-closed default of <see cref="IEngineRunConfirmation"/> until the rules engine registers its own (task 406): it
/// knows no engine run, so an engine-path commit or completion is always the generic refusal. Registered with <c>TryAdd</c> in
/// <c>RulesModule.Evaluation.cs</c>.
/// </summary>
/// <remarks>Component justification (CLAUDE.md §11): (1) Existing: <see cref="RunRecorder"/> writes engine runs but answers no "is this intent
/// open and Confirm-gated" question, and <c>sprk_processingjob</c> is not the engine's run record. (2) Extension: the answer belongs to the
/// engine's own store (task 406); a BFF-side reading of it now would be a second copy of the engine's rules. (3) Cost of doing nothing: with no
/// registration the IP run binding cannot be built, and an engine run id would have nothing to be verified against.</remarks>
internal sealed class UnavailableEngineRunConfirmation : IEngineRunConfirmation
{
    /// <inheritdoc />
    public Task<EngineRunConfirmationResult> VerifyAsync(Guid runId, Guid familyId, Guid intentId, CancellationToken ct) =>
        Task.FromResult(EngineRunConfirmationResult.NotKnown);
}
