using System.Text;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>What the commit or completion asks to bind: the caller, the server's re-derivation of the run, and the run handle the request carries.</summary>
/// <param name="CallerToken">The request's bearer token (the gate asks Dataverse as the caller).</param>
/// <param name="Subject">What the run writes, for the gate.</param>
/// <param name="Action">The wizard action code.</param>
/// <param name="InputsHash">The inputs hash the server re-derived from its own re-composition (<see cref="IpWizardRunInputs.InputsHash.Canonical.Of"/>,
/// the only way to make one), never from the request. <see langword="null"/> on the engine path, whose hash comes from
/// <see cref="EngineCompose"/> after the engine answered; a token request without one is refused.</param>
/// <param name="RunToken">The browser wizard's run token, issued by the preview.</param>
/// <param name="EngineRunId">A rules-engine run id (the Decide lane). On the engine path <paramref name="Subject"/> names only the family (the
/// basis right, approvers and action come from the engine's proposal through <see cref="EngineCompose"/>).</param>
/// <param name="EngineIntentId">The engine run's Confirm-gated intent; required with <paramref name="EngineRunId"/>.</param>
/// <remarks>Printed (<c>ToString</c>, so any log or exception message that formats the request) with both tokens redacted (uac-r2 b2a review K4).</remarks>
internal sealed record IpWizardBindRequest(
    string? CallerToken, IpWizardGateSubject Subject, string Action, IpWizardRunInputs.InputsHash? InputsHash, string? RunToken, Guid? EngineRunId,
    Guid? EngineIntentId)
{
    /// <summary>What a printed request shows in place of a token.</summary>
    internal const string Redacted = "[redacted]";

    /// <summary>
    /// Task 037b engine path ("stricter form", uac-r2 2026-12-11, item 5): the commit's composition of the members from the engine's proposal,
    /// exactly as the preview composes them. The binding calls it only after the family-scope gate passed and the engine answered Known for
    /// this run, family and intent; <see langword="null"/> (any failure: a read, an office not valid for its filing type, a basis outside the
    /// family, an action not allowed for the basis) refuses.
    /// </summary>
    internal IpWizardEngineCompose? EngineCompose { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("CallerToken = ").Append(CallerToken is null ? "null" : Redacted)
            .Append(", Subject = ").Append(Subject)
            .Append(", Action = ").Append(Action)
            .Append(", InputsHash = ").Append(InputsHash)
            .Append(", RunToken = ").Append(RunToken is null ? "null" : Redacted)
            .Append(", EngineRunId = ").Append(EngineRunId)
            .Append(", EngineIntentId = ").Append(EngineIntentId);
        return true;
    }
}

/// <summary>
/// Task 037b engine path: what the commit composed from the engine's proposal, for the binding to gate and bind: the full gate's subject (the
/// proposal's basis right, the family, the approvers), the wizard action and the inputs hash of that one composition.
/// </summary>
internal sealed record IpWizardEngineComposed(IpWizardGateSubject Subject, string Action, IpWizardRunInputs.InputsHash InputsHash);

/// <summary>Task 037b engine path: the commit's composition of an engine proposal (<see cref="IpWizardBindRequest.EngineCompose"/>).</summary>
internal delegate Task<IpWizardEngineComposed?> IpWizardEngineCompose(EngineRunConfirmationResult.Known known, CancellationToken ct);

/// <summary>Where a refusal was decided: for the server log and tests only, never in a response (the response is one refusal).</summary>
internal enum IpWizardBindStage
{
    None,
    Gate,
    Run,
}

/// <summary>
/// The run-id rule's answer: <see cref="Bindable"/> with the run id (and whether its run row exists already), or refused. No row content
/// (uac-r2 b1 review K2): a caller sees a run only through rows re-read as that caller.
/// </summary>
internal sealed record IpWizardBindResult(bool Bindable, Guid RunId, bool RunRowExists, IpWizardBindStage RefusedAt, string ReasonCode)
{
    /// <summary>On a bind, THE bound run (task 037b b2b, K4): the only thing <see cref="IpWizardRunWriter.StartAsync"/> starts or resumes.
    /// <c>null</c> on a refusal.</summary>
    internal IpWizardBoundRun? Run { get; init; }

    internal static IpWizardBindResult Refused(IpWizardBindStage stage, string reasonCode) => new(false, Guid.Empty, false, stage, reasonCode);
}

/// <summary>
/// Task 037b (b2b; uac-r2 b1+b2a pass 2, K4): a run the binding bound. Minted only by <see cref="IpWizardRunBinding"/> (its constructor is
/// referenced only by <c>BindRunAsync</c>, pinned by <c>IpWizardRunBindingGuardTests</c>), after the caller gate passed fresh and the run
/// handle was verified, so <see cref="IpWizardRunWriter.StartAsync"/> never takes a raw run id, action or inputs.
/// </summary>
/// <remarks>A class, not a record: no <c>with</c> copy can change a bound value. Printed with ids and codes only.</remarks>
internal sealed class IpWizardBoundRun
{
    /// <summary>Only <c>IpWizardRunBinding.BindRunAsync</c> calls this (IL pin); tests build one directly.</summary>
    internal IpWizardBoundRun(
        Guid runId, Guid familyId, Guid basisRightId, string action, IpWizardRunInputs.InputsHash inputsHash, Guid callerId, bool rowExists)
    {
        RunId = runId;
        FamilyId = familyId;
        BasisRightId = basisRightId;
        Action = action;
        InputsHash = inputsHash;
        CallerId = callerId;
        RowExists = rowExists;
    }

    /// <summary>The verified run id (the token's, or the engine's).</summary>
    internal Guid RunId { get; }

    /// <summary>The family the gate checked.</summary>
    internal Guid FamilyId { get; }

    /// <summary>The basis right the gate checked.</summary>
    internal Guid BasisRightId { get; }

    /// <summary>The wizard action code.</summary>
    internal string Action { get; }

    /// <summary>The inputs hash the handle was compared with (the server's re-composition).</summary>
    internal IpWizardRunInputs.InputsHash InputsHash { get; }

    /// <summary>The caller's systemuser id, resolved by the gate under the caller's token (the run's starter).</summary>
    internal Guid CallerId { get; }

    /// <summary>Whether the run's row existed when the binding read it.</summary>
    internal bool RowExists { get; }

    public override string ToString() =>
        $"IpWizardBoundRun {{ Run = {IpWizardRunTokenProtector.RunReference(RunId)}, FamilyId = {FamilyId}, Action = {Action}, RowExists = {RowExists} }}";
}

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2a; uac-r2 2026-12-11, run-binding and run token): THE run-id rule of the family wizard's commit and
/// completion. Only a run id the server knows binds: a token the preview issued, or an engine run the rules engine confirms.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> (1) The caller gate (<see cref="IpWizardCallerGate"/>), fresh, for whoever calls, BEFORE anything is unprotected or
/// looked up; a gate failure is answered as the gate's (stage <see cref="IpWizardBindStage.Gate"/>) even with a valid token. (2) The handle:
/// an engine run id with its intent (task 037b stricter form: the gate in (1) is the family-scope one) goes to
/// <see cref="IEngineRunConfirmation.VerifyAsync"/> (Known for this run, family and intent, with the derived wizard run id and a non-empty
/// proposal on the run's right), then the commit composes the proposal (<see cref="IpWizardBindRequest.EngineCompose"/>) and the FULL gate runs
/// fresh on that composition's subject; only the derived id binds; otherwise the run token is unprotected (<see cref="IpWizardRunTokenProtector.TryRead"/>: tampered, expired, other version or
/// purpose refuse) and its family, basis right, action and inputs hash must equal the server's own; a request with neither (a raw GUID), or
/// with both, refuses. (3) Only then, with a verified id, the run row is looked up as the application (<see cref="IpWizardRunWriter.FindAsync"/>);
/// a row bound to another family, basis, action or inputs refuses (<see cref="IpWizardRunWriter.Matches"/>); never the person.</para>
/// <para><b>One refusal (uac-r2 run token item 4, b1 review K1).</b> Every refusal is <see cref="IpWizardCallerGate.Refusal"/> in the
/// response, whatever the stage and reason, so the answer never tells an unknown id from another family's or from one the caller cannot
/// reach. The reason is logged as a code with ids only; the token never (at most <see cref="IpWizardRunTokenProtector.RunReference"/>).</para>
/// <para><b>Writes nothing.</b> The commit (b2b) starts or resumes the run through <see cref="IpWizardRunWriter.StartAsync"/> only with the id
/// answered here.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="IpWizardRunWriter"/> binds a row to its family and inputs
/// but (by design, b1) does not decide whether an id is one the server knows. (2) Extension: putting the gate, the token and the engine
/// question into the writer would make the application-only writer depend on the caller's token. (3) Cost of doing nothing: the commit and the
/// completion would each re-implement the rule that uac-r2's run-binding item 1 and run token items 1-4 require to be one.</para>
/// </remarks>
internal sealed class IpWizardRunBinding
{
    private readonly IpWizardCallerGate _gate;
    private readonly IpWizardRunTokenProtector _tokens;
    private readonly IEngineRunConfirmation _engine;
    private readonly IpWizardRunWriter _runs;
    private readonly ILogger<IpWizardRunBinding> _logger;

    public IpWizardRunBinding(
        IpWizardCallerGate gate, IpWizardRunTokenProtector tokens, IEngineRunConfirmation engine, IpWizardRunWriter runs,
        ILogger<IpWizardRunBinding> logger)
    {
        _gate = gate;
        _tokens = tokens;
        _engine = engine;
        _runs = runs;
        _logger = logger;
    }

    /// <summary>Applies the rule to <paramref name="request"/>. Never throws, except the caller's own cancellation.</summary>
    internal async Task<IpWizardBindResult> BindAsync(IpWizardBindRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Task 037b engine path: the engine's answer names the basis right and the proposal, so only the family-scope checks can run before it
        // is asked; BindRunAsync then runs the full gate fresh on the subject composed from the proposal, before anything is bound.
        var engine = request.EngineRunId is not null || request.EngineIntentId is not null;
        var (gate, callerId) = engine
            ? await _gate.CheckFamilyScopeAsync(request.CallerToken, request.Subject.FamilyId, ct).ConfigureAwait(false)
            : await _gate.CheckCallerAsync(request.CallerToken, request.Subject, ct).ConfigureAwait(false);
        if (!gate.Passed)
            return IpWizardBindResult.Refused(IpWizardBindStage.Gate, gate.ReasonCode);
        if (callerId is not { } caller || caller == Guid.Empty)
            return IpWizardBindResult.Refused(IpWizardBindStage.Gate, "caller_unresolved");

        IpWizardBindResult result;
        try
        {
            result = await BindRunAsync(request, caller, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            result = IpWizardBindResult.Refused(IpWizardBindStage.Run, "fault:" + ex.GetType().Name);
        }

        if (!result.Bindable)
        {
            _logger.LogWarning("[IP-WIZARD] run not bindable | FamilyId: {FamilyId} | BasisRightId: {BasisRightId} | Reason: {Reason}",
                request.Subject.FamilyId, request.Subject.BasisRightId, result.ReasonCode);
        }

        return result;
    }

    private async Task<IpWizardBindResult> BindRunAsync(IpWizardBindRequest request, Guid callerId, CancellationToken ct)
    {
        var subject = request.Subject;
        var action = request.Action;
        var inputsHash = request.InputsHash;
        Guid runId;
        var hasToken = !string.IsNullOrWhiteSpace(request.RunToken);
        var hasEngine = request.EngineRunId is not null || request.EngineIntentId is not null;
        if (hasToken == hasEngine)
            return IpWizardBindResult.Refused(IpWizardBindStage.Run, hasToken ? "two_handles" : "no_server_known_handle");

        if (hasEngine)
        {
            if (request.EngineRunId is not { } engineRun || engineRun == Guid.Empty || request.EngineIntentId is not { } intent || intent == Guid.Empty)
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "engine_handle_incomplete");
            if (request.EngineCompose is not { } compose)
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "engine_compose_missing");
            // uac-r2 b2b pass 2: the engine is told WHO commits (the gate's caller, resolved under the caller's token), so it can answer Known
            // only for the intent's confirmer; otherwise any family writer who passes the gate would become the run's starter.
            var answer = await _engine.VerifyAsync(engineRun, subject.FamilyId, intent, callerId, ct).ConfigureAwait(false);
            // F4 (uac-r2 b2a review) and the stricter form (uac-r2 2026-12-11): the engine's answer must be about THIS run, family and intent;
            // the wizard run id is the engine's derivation for (run, intent) and never the engine run id; the proposal's basis right is the
            // run's right; the proposal names at least one member; the action is one the wizard knows. The wizard request carries no
            // action-event id, so the engine's ActionEventId has nothing to be compared with here.
            if (answer is not EngineRunConfirmationResult.Known known
                || known.RunId != engineRun || known.FamilyId != subject.FamilyId || known.IntentId != intent)
            {
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "engine_run_not_known");
            }

            if (known.WizardRunId != EngineWizardRunId.Derive(engineRun, intent) || known.WizardRunId == engineRun)
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "engine_wizard_run_not_derived");
            if (known.Proposal is not { } proposal || proposal.BasisRightId != known.RightId || known.RightId == Guid.Empty)
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "engine_proposal_basis_mismatch");
            if (proposal.Members.IsDefaultOrEmpty)
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "engine_proposal_empty");
            if (!IpWizardActionMap.TryGet(known.WizardAction, out _))
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "engine_action_unknown");

            // Item 5: the members composed from the proposal exactly as the preview composes them (the commit's callback), then the FULL gate,
            // fresh, as the same caller, on the subject that composition names (basis right, approvers), before anything is bound.
            if (await compose(known, ct).ConfigureAwait(false) is not { } composed)
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "engine_proposal_not_composable");
            if (composed.Subject.FamilyId != subject.FamilyId || composed.Subject.BasisRightId != known.RightId
                || !string.Equals(composed.Action, known.WizardAction, StringComparison.Ordinal))
            {
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "engine_composition_mismatch");
            }

            var (full, fullCaller) = await _gate.CheckCallerAsync(request.CallerToken, composed.Subject, ct).ConfigureAwait(false);
            if (!full.Passed)
                return IpWizardBindResult.Refused(IpWizardBindStage.Gate, full.ReasonCode);
            if (fullCaller != callerId)
                return IpWizardBindResult.Refused(IpWizardBindStage.Gate, "caller_changed");

            runId = known.WizardRunId;
            subject = composed.Subject;
            action = composed.Action;
            inputsHash = composed.InputsHash;
        }
        else
        {
            if (_tokens.TryRead(request.RunToken) is not { } token)
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "token_unreadable");
            if (token.FamilyId != subject.FamilyId || token.BasisRightId != subject.BasisRightId
                || !string.Equals(token.Action, request.Action, StringComparison.Ordinal))
            {
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "token_binding_mismatch");
            }

            if (inputsHash is null)
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "inputs_missing");
            if (!string.Equals(token.InputsHash, inputsHash.Value, StringComparison.Ordinal))
                return IpWizardBindResult.Refused(IpWizardBindStage.Run, "inputs_drift");

            runId = token.RunId;
        }

        // Only a verified id reaches the run table (b1 review K1): a row's existence proves nothing by itself.
        var row = await _runs.FindAsync(runId, ct).ConfigureAwait(false);
        if (row is not null && !IpWizardRunWriter.Matches(row, subject.FamilyId, subject.BasisRightId, action, inputsHash!.Value))
            return IpWizardBindResult.Refused(IpWizardBindStage.Run, "run_row_bound_elsewhere");

        _logger.LogInformation("[IP-WIZARD] run bindable | Run: {RunRef} | FamilyId: {FamilyId} | RowExists: {RowExists}",
            IpWizardRunTokenProtector.RunReference(runId), subject.FamilyId, row is not null);
        return new IpWizardBindResult(true, runId, row is not null, IpWizardBindStage.None, "bindable")
        {
            Run = new IpWizardBoundRun(runId, subject.FamilyId, subject.BasisRightId, action, inputsHash!, callerId, row is not null),
        };
    }
}
