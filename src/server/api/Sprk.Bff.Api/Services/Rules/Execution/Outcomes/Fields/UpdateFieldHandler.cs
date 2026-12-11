using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

/// <summary>One field write: an allow-listed field of one row, its proposed value, and the route and stamp it is written under.</summary>
/// <param name="Route">The run (or, for an acceptance, the held change) writing.</param>
/// <param name="TargetId">The row.</param>
/// <param name="Field">The field (an allow-list key).</param>
/// <param name="Stamp">The rule stamp the write carries (for an engine Task: the Task's own rule key).</param>
internal sealed record FieldWriteRequest(EngineRunRoute Route, Guid TargetId, string Field, EngineEventStamp Stamp)
{
    /// <summary>The proposed value of a date field.</summary>
    public DateOnly? Date { get; init; }

    /// <summary>The proposed value of a code field.</summary>
    public string? Text { get; init; }

    /// <summary>The run's source Action, under which a held change is filed. Required for an engine write that may be held.</summary>
    public Guid SourceActionId { get; init; }

    /// <summary>How the value was derived (readable; into a held change's description only).</summary>
    public string? Derivation { get; init; }

    /// <summary>The person accepting a held change (the acceptance route only).</summary>
    public Guid? AcceptedBy { get; init; }

    /// <summary>The value the accepted held change was raised over (the acceptance route only; <see cref="EngineEventUpdate.RaisedOver"/>).</summary>
    public DateOnly? RaisedOver { get; init; }

    /// <summary>The correlation id of the run.</summary>
    public string? CorrelationId { get; init; }
}

/// <summary>How a field write ended.</summary>
internal enum FieldWriteOutcome
{
    /// <summary>Written (or already the value).</summary>
    Written,

    /// <summary>Not written: a held change awaits a person (<see cref="FieldWriteResult.HeldChangeId"/>).</summary>
    Held,

    /// <summary>Refused for good, nothing written (<see cref="FieldWriteResult.Code"/> is the diagnostic).</summary>
    Refused,

    /// <summary>The row does not exist.</summary>
    NotFound,

    /// <summary>The row changed under the write: nothing written; re-read and retry.</summary>
    Conflict,
}

/// <summary>The result of a field write: the outcome, the diagnostic code, the field and the held change when one was raised.</summary>
internal sealed record FieldWriteResult(FieldWriteOutcome Outcome, string? Code, string Field, Guid? HeldChangeId = null);

/// <summary>
/// The <see cref="IntentKind.UpdateField"/> outcome handler and THE engine field-write path (spaarke-rules-engine-r1 task 404; FR-17, FR-18;
/// design 8.1 UpdateField, 14.1): allow-list, then target, then the engine route (<see cref="EngineEventWriter"/>, whose manual-value guard is
/// the trust order over the field's provenance, <see cref="TrustOrderManualValueGuard"/>), then a held change when the guard holds. Accepting
/// a held change (<see cref="AcceptHeldChangeService"/>) and recalculation (task 413) write through <see cref="WriteFieldAsync"/> too.
/// </summary>
/// <remarks>
/// <para><b>Fail closed.</b> A field not on <see cref="FieldAllowList"/> is refused (<see cref="NotAllowListedCode"/>). A field of the IP right
/// is refused (<see cref="TargetNotWritableCode"/>): the engine has no write path to the IP module's table until task 405 / IP OQ-3, and this
/// handler invents none. An intent naming an event column is refused (<see cref="NoTargetCode"/>): an intent names no event row. Diagnostics
/// are codes and ids (ADR-015).</para>
/// <para><b>Not registered as an <see cref="IOutcomeHandler"/> in R1 (D-404-1).</b> Every field a rule names (<c>asset.dates.expiry</c>,
/// <c>asset.status.stageCode</c>) is an IP field, so <see cref="ApplyAsync"/> would refuse every intent; registered, a Confirm-gated intent
/// would still leave a confirmation item whose confirmation can only be refused. So <c>RulesModule.FieldOutcomes.cs</c> registers the class
/// concretely only (the field-write path of the acceptance and of task 413), the registry finds no UpdateField handler, and the executor holds
/// every UpdateField intent as <c>HeldNoHandler</c> with no row. The task that gives it a writable target (405 / 413) registers it in the
/// registry; its <see cref="IOutcomeHandler"/> members are kept for that.</para>
/// <para><b>Idempotent on the intent id (task 402 D4).</b> A refusal is decided from the intent alone, so a repeat delivery refuses again and
/// writes nothing. On the write path, a repeat finds the value already written (unchanged: no provenance change), and a repeat hold finds its
/// held change already raised (keyed by row, field, the value it was raised over and the proposed value).</para>
/// <para><b>Claim row.</b> The executor claims every intent with a <c>sprk_event</c> row; this handler's is named for the field
/// (<see cref="ClaimColumns"/>). No draft form (<see cref="CanDraft"/> false).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the field-mapping writers (copy at create time, no trust order),
/// <see cref="EngineEventWriter"/> (the engine's update route), the generic update cores (no allow-list, inventory D3). (2) Extension: the
/// writer is extended (its allow-list members, provenance) and is the write; this class is the per-kind handler the registry (task 402)
/// leaves to a task, plus the one place a field write is routed and its hold turned into a held change. (3) Cost of doing nothing: a held
/// change can never be accepted and recalculation (task 413) cannot write an allow-listed field under the trust order (design 14.1: silent
/// overwrites, or none at all).</para>
/// </remarks>
internal sealed class UpdateFieldHandler : IOutcomeHandler
{
    internal const string NotAllowListedCode = "rules.field.not_allow_listed";
    internal const string TargetNotWritableCode = "rules.field.target_not_writable";
    internal const string NoTargetCode = "rules.field.no_target";
    internal const string ValueKindCode = "rules.field.value_kind";
    internal const string ProposalUnkeyableCode = "rules.field.proposal_unkeyable";
    internal const string NoSourceActionCode = "rules.field.no_source_action";

    /// <summary>Every code of this handler, for the length test (each fits <c>sprk_errorcode</c>, 50).</summary>
    internal static readonly IReadOnlyList<string> Codes =
        [NotAllowListedCode, TargetNotWritableCode, NoTargetCode, ValueKindCode, ProposalUnkeyableCode, NoSourceActionCode];

    private readonly EngineEventWriter _writer;
    private readonly HeldFieldChange _held;
    private readonly ILogger<UpdateFieldHandler> _logger;

    public UpdateFieldHandler(EngineEventWriter writer, HeldFieldChange held, ILogger<UpdateFieldHandler> logger)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _held = held ?? throw new ArgumentNullException(nameof(held));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public IntentKind Kind => IntentKind.UpdateField;

    /// <inheritdoc />
    public bool CanDraft => false;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = Intent(context);
        var name = $"Update field: {intent.Field} ({intent.Rule.RuleKey})";
        return new Dictionary<string, object?>(StringComparer.Ordinal) { [PlanExecutor.NameColumn] = name.Length > 200 ? name[..200] : name };
    }

    /// <inheritdoc />
    public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = Intent(context);
        var code = FieldList(intent.Field) switch
        {
            null => NotAllowListedCode,
            { Target: FieldTarget.IpRight } => TargetNotWritableCode,
            _ => NoTargetCode,
        };

        _logger.LogWarning("[RULES-FIELD] Refused an UpdateField intent: run {RunId}, action {ActionId}, {Code}.",
            context.Request.RunId, context.Request.ActionEventId, code);
        return Task.FromResult(OutcomeApplyResult.Refused(code));
    }

    /// <inheritdoc />
    /// <remarks>Nothing of its own to undo: a refused intent wrote nothing; the executor releases the claim row.</remarks>
    public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Writes one field under the trust order, or holds it as a held change (see the class remarks).</summary>
    internal async Task<FieldWriteResult> WriteFieldAsync(FieldWriteRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var allowed = FieldList(request.Field);
        if (allowed is null || allowed.Target != FieldTarget.EngineEvent)
        {
            var code = allowed is null ? NotAllowListedCode : TargetNotWritableCode;
            _logger.LogWarning("[RULES-FIELD] Refused a field write: event {TargetId}, run {RunId}, {Code}.", request.TargetId, request.Route.RunId, code);
            return new FieldWriteResult(FieldWriteOutcome.Refused, code, request.Field);
        }

        if (allowed.ValueKind != RuleValueKind.Date || request.Date is not { } date || request.Text is not null)
            return new FieldWriteResult(FieldWriteOutcome.Refused, ValueKindCode, request.Field);

        var update = new EngineEventUpdate(request.TargetId, request.Stamp) { AcceptedBy = request.AcceptedBy, RaisedOver = request.RaisedOver };
        update = allowed.Key == EngineEventColumns.FinalDueDate ? update with { FinalDueDate = date } : update with { BaseDate = date };

        var written = await _writer.UpdateAsync(request.Route, update, ct).ConfigureAwait(false);
        switch (written.Outcome)
        {
            case EngineEventWriteOutcome.Written:
                return new FieldWriteResult(FieldWriteOutcome.Written, null, request.Field);
            case EngineEventWriteOutcome.NotFound:
                return new FieldWriteResult(FieldWriteOutcome.NotFound, null, request.Field);
            case EngineEventWriteOutcome.Conflict:
                return new FieldWriteResult(FieldWriteOutcome.Conflict, written.ReasonCode, request.Field);
            case EngineEventWriteOutcome.Refused:
                return new FieldWriteResult(FieldWriteOutcome.Refused, written.ReasonCode, request.Field);
        }

        // Held: the write did not happen; raise the held change a person accepts or declines.
        if (request.SourceActionId == Guid.Empty)
            return new FieldWriteResult(FieldWriteOutcome.Refused, NoSourceActionCode, request.Field);

        var hold = written.Held.FirstOrDefault(h => h.Column == allowed.Key);
        var raised = await _held.RaiseAsync(request.Route, new HeldFieldChangeRequest(
            request.SourceActionId, request.Stamp, request.TargetId, allowed.Key,
            written.HeldCurrentValues.TryGetValue(allowed.Key, out var current) ? current : null, date, hold?.ReasonCode)
        {
            Derivation = request.Derivation,
            CorrelationId = request.CorrelationId,
        }, ct).ConfigureAwait(false);

        return raised.Outcome switch
        {
            HeldFieldChangeOutcome.Raised or HeldFieldChangeOutcome.AlreadyRaised =>
                new FieldWriteResult(FieldWriteOutcome.Held, hold?.ReasonCode, request.Field, raised.HeldChangeId),
            HeldFieldChangeOutcome.Refused => new FieldWriteResult(FieldWriteOutcome.Refused, raised.Code, request.Field),

            // A check of the create faulted: a fault, so the caller's run is retried (the value is still unwritten).
            _ => throw new InvalidOperationException("rules.field.held_change_unavailable: the held change could not be created; retry."),
        };
    }

    private static AllowedField? FieldList(string? field) => FieldAllowList.Find(field);

    private static UpdateFieldIntent Intent(OutcomeContext context) =>
        context.Intent as UpdateFieldIntent
        ?? throw new ArgumentException($"The UpdateField handler was given a {context.Intent.Kind} intent.", nameof(context));
}
