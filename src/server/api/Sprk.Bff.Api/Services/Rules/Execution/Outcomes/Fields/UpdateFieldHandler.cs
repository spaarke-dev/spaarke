using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Recalculation;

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

    /// <summary>
    /// Task 411c R3 (uac-r2 ruling C): the right a held change is stamped with (<c>sprk_engineright</c>): the target Task's own stamp, read
    /// K3-checked by the caller. Empty: a held write raises no held change and is refused (<see cref="UpdateFieldHandler.NoEngineRightCode"/>),
    /// never stamped from another lookup. Asked only on the hold path; a write that is not held never reads it.
    /// </summary>
    public Guid EngineRightId { get; init; }

    /// <summary>How the value was derived (readable; into a held change's description only).</summary>
    public string? Derivation { get; init; }

    /// <summary>The person accepting a held change (the acceptance route only).</summary>
    public Guid? AcceptedBy { get; init; }

    /// <summary>The value the accepted held change was raised over (the acceptance route only; <see cref="EngineEventUpdate.RaisedOver"/>).</summary>
    public DateOnly? RaisedOver { get; init; }

    /// <summary>
    /// The value the caller expects the field to hold now (<see cref="EngineEventUpdate.ExpectedCurrent"/>; task 413a-1, design escalation
    /// point 3: recalculation's apply expects the before-value, its rollback the after-value). <see langword="null"/>: no expectation. A
    /// mismatch is held, so the hold path below (the K3 secure check, then a held change) applies to it as to any other hold.
    /// </summary>
    public ExpectedFieldValue? ExpectedCurrent { get; init; }

    /// <summary>Task 413a-3 F1-1: <see cref="EngineEventUpdate.RequireOpenWork"/>, passed to the writer.</summary>
    public bool RequireOpenWork { get; init; }

    /// <summary>Task 413a-3 F1-2: <see cref="EngineEventUpdate.ExpectedMatch"/>, passed to the writer.</summary>
    public (Guid SourceActionId, string MemberKey)? ExpectedMatch { get; init; }

    /// <summary>Task 413a-3 F1-3: <see cref="EngineEventUpdate.ExpectedRunId"/>, passed to the writer.</summary>
    public Guid? ExpectedRunId { get; init; }

    /// <summary>Task 405n: <see cref="EngineEventUpdate.ExpectedRowVersion"/>, passed to the writer.</summary>
    public string? ExpectedRowVersion { get; init; }

    /// <summary>
    /// Task 405n: a write that is held raises no held change and is refused with the hold's own code (a rollback's date of a renewal Task: it is left as it is
    /// and shown in the rollback's result).
    /// </summary>
    public bool RaisesNoHeldChange { get; init; }

    /// <summary>
    /// Task 405n (slice 2c): a decision for the field settles the open held changes there are for it on the same row
    /// (<see cref="EngineEventWriter.ReplaceHeldChangesAsync"/>): a recalculation's date of a renewal Task, under that right's lease. The held change of this
    /// write replaces them; a date that is written, that stands (<see cref="DateStands"/>), or whose own held change is closed for good leaves none open. Any
    /// other answer settles nothing.
    /// </summary>
    public bool ReplacesHeldChanges { get; init; }

    /// <summary>
    /// Task 405n: <see cref="Date"/> is the value the field holds already. Every check of the write is made and nothing is written to the row
    /// (<see cref="EngineEventUpdate.LookOnly"/>); the answer is <see cref="FieldWriteOutcome.Stands"/>, or the refusal.
    /// </summary>
    public bool DateStands { get; init; }

    /// <summary>Task 405n: a preview (<see cref="EngineEventUpdate.LookOnly"/>). Nothing is written and no held change is raised; the answer is the write's own.</summary>
    public bool LookOnly { get; init; }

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

    /// <summary>Task 405n: it would be written, or already is the value; nothing was, because the request only looks (<see cref="FieldWriteRequest.LookOnly"/>).</summary>
    WouldWrite,

    /// <summary>Task 405n: the field holds the date already (<see cref="FieldWriteRequest.DateStands"/>).</summary>
    Stands,

    /// <summary>
    /// Task 405n: not written, and not held: this proposal's held change (<see cref="FieldWriteResult.HeldChangeId"/>) is there already and is closed
    /// (<see cref="FieldWriteResult.Code"/>: a <see cref="HeldChangeSettled"/> code). It stays closed and no other is raised.
    /// </summary>
    HeldChangeClosed,
}

/// <summary>
/// The uac-r2 K3 check's answer (<see cref="UpdateFieldHandler.HeldSecureAsync"/>): <see cref="Reason"/> is a fixed word when the target is
/// secure, Restricted or cannot be told (<see langword="null"/>: ordinary), and <see cref="Roots"/> the secure roots found above it (empty
/// when there are none or the answer stopped before the walk). Ids only.
/// </summary>
internal sealed record HeldSecureAnswer(string? Reason, IReadOnlyList<(string Table, Guid Id)> Roots)
{
    internal static HeldSecureAnswer NotSecure { get; } = new(null, []);

    internal static HeldSecureAnswer Because(string reason) => new(reason, []);

    /// <summary>Task 405ad: the row is an Action that says it is the engine's (<see cref="UpdateFieldHandler.HeldSecureActionAsync"/>). Not said of a row held by its links.</summary>
    public bool OfEngineAction { get; init; }

    /// <summary>
    /// Task 405ad: why it cannot be told which right an engine Action is about (<see cref="EvaluateActionJobHandler.ActionRight"/>'s code), or that its source
    /// Action was deleted and its right is ordinary (<see cref="RecalculationCodes.SourceActionDeleted"/>). <see cref="Reason"/> is set
    /// too, so whoever asks before a write writes nothing. It does not end by itself: a calculation counts it apart (<c>NotCalculatedActions</c>).
    /// </summary>
    public string? RightCode { get; init; }

    /// <summary>
    /// Task 405ad: nothing here waits: the right the caller asked with, or the proven one of an Action whose source was deleted, is ordinary. The engine Action itself is
    /// not verified now, so a write that depends on it is refused by <see cref="RightCode"/>, which is set.
    /// </summary>
    public bool IsRefused { get; init; }
}

/// <summary>The result of a field write: the outcome, the diagnostic code, the field and the held change when one was raised.</summary>
internal sealed record FieldWriteResult(FieldWriteOutcome Outcome, string? Code, string Field, Guid? HeldChangeId = null)
{
    /// <summary>Task 405n: a code to show beside a write that went on although the comparison of a renewal item was not "equal" (the renewal switch is off).</summary>
    public string? Note { get; init; }

    /// <summary>Task 405n: the held change as it is now, for the refusals that show it (<see cref="AcceptHeldChangeService"/>). Null on every other result.</summary>
    public HeldChangeNow? Now { get; init; }

    /// <summary>Task 405n: the field's date now, beside a <see cref="HeldChangeSettled"/> text. Client data: shown to the caller, never logged (ADR-015).</summary>
    public DateOnly? DateNow { get; init; }

    /// <summary>Task 405n: the date the plan gives, beside a <see cref="HeldChangeSettled"/> text. Client data, as <see cref="DateNow"/>.</summary>
    public DateOnly? DatePlanned { get; init; }
}

/// <summary>What a refused acceptance shows of the held change, which its caller can read (task 405n).</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its title.</param>
/// <param name="Version">Its row version now; null when it was not read.</param>
/// <param name="ProposedDate">The date it proposes.</param>
internal sealed record HeldChangeNow(Guid Id, string? Name, string? Version, DateOnly ProposedDate);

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
/// <para><b>No held change on a secure or Restricted target (uac-r2 K3, notes/fix-404-k3-held-secure.md).</b> A held change carries the
/// current and proposed values in its key (<c>sprk_intentkey</c>, not field-secured) and its description. So before one is raised the target
/// is read and asked, by the definitions the codebase already uses (<see cref="HeldSecureReasonAsync"/>): Restricted on the row itself
/// (<see cref="InheritedAccessPermission.RanksAsRestricted"/>: Restricted or no known level), under a secure root of its family
/// (<see cref="SecureChildShareSynchronizer.SecureRootsAboveAsync"/>, the ownership resolver's upward walk), or isolated itself (owned by the
/// Secure Record owner team, <see cref="SecureChildShareSynchronizer.IsSecureOwnerTeamAsync"/>), the composition
/// <c>ExistingDocumentIsolationCheck</c> uses. Any of them, or an answer that cannot be told (a missing row, an undetermined family, an
/// ambiguous Secure Record owner team), raises nothing and refuses with <see cref="HeldSecureWaitingCode"/>; a read fault propagates, so the
/// run is retried. Ids and codes only are logged. Secure targets wait for 413c's opaque-token storage.</para>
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

    /// <summary>
    /// uac-r2 K3: the write was held, and the target is secure or Restricted (or that cannot be told), so no held change is raised: its key and
    /// description would carry the values. It waits for 413c's opaque-token storage.
    /// </summary>
    internal const string HeldSecureWaitingCode = "rules.field.held_secure_waiting";

    /// <summary>
    /// Task 411c R3 (uac-r2 ruling C): the write was held and the caller has no trusted engine right for the target, so no held change is
    /// raised (every engine row carries its right; none is taken from another lookup).
    /// </summary>
    internal const string NoEngineRightCode = "rules.field.no_engine_right";

    /// <summary>Every code of this handler, for the length test (each fits <c>sprk_errorcode</c>, 50).</summary>
    internal static readonly IReadOnlyList<string> Codes =
        [NotAllowListedCode, TargetNotWritableCode, NoTargetCode, ValueKindCode, ProposalUnkeyableCode, NoSourceActionCode, HeldSecureWaitingCode, NoEngineRightCode,
            .. HeldChangeSettled.Codes];

    private const string OwningTeamColumn = "owningteam";
    private const string OwningUserColumn = "owninguser";

    /// <summary>
    /// The columns the K3 check reads of the target: its lineage columns (<see cref="SecureChildLineage"/>, the one map; a column not read
    /// counts as absent and could only leave a root out), its owner, and its Access Permission.
    /// </summary>
    internal static readonly string[] HeldSecureColumns = HeldSecureColumnsOf(SecureChildLineage.Children[EngineEventColumns.Table]);

    private readonly EngineEventWriter _writer;
    private readonly HeldFieldChange _held;
    private readonly IGenericEntityService _dataverse;
    private readonly SecureChildShareSynchronizer _shares;
    private readonly ILogger<UpdateFieldHandler> _logger;

    public UpdateFieldHandler(
        EngineEventWriter writer, HeldFieldChange held, IGenericEntityService dataverse, SecureChildShareSynchronizer shares, ILogger<UpdateFieldHandler> logger)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _held = held ?? throw new ArgumentNullException(nameof(held));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _shares = shares ?? throw new ArgumentNullException(nameof(shares));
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

        // The engine's write lookup (task 413a-1): a rule-nameable field, or the engine-only working due date. A rule's intent never gets here
        // (ApplyAsync refuses every intent through the rule lookup).
        var allowed = FieldAllowList.FindForWrite(request.Field);
        if (allowed is null || allowed.Target != FieldTarget.EngineEvent)
        {
            var code = allowed is null ? NotAllowListedCode : TargetNotWritableCode;
            _logger.LogWarning("[RULES-FIELD] Refused a field write: event {TargetId}, run {RunId}, {Code}.", request.TargetId, request.Route.RunId, code);
            return new FieldWriteResult(FieldWriteOutcome.Refused, code, request.Field);
        }

        if (allowed.ValueKind != RuleValueKind.Date || request.Date is not { } date || request.Text is not null)
            return new FieldWriteResult(FieldWriteOutcome.Refused, ValueKindCode, request.Field);

        var update = new EngineEventUpdate(request.TargetId, request.Stamp)
        {
            AcceptedBy = request.AcceptedBy,
            RaisedOver = request.RaisedOver,
            ExpectedCurrent = request.ExpectedCurrent,
            RequireOpenWork = request.RequireOpenWork,
            ExpectedMatch = request.ExpectedMatch,
            ExpectedRunId = request.ExpectedRunId,
            ExpectedRowVersion = request.ExpectedRowVersion,
            LookOnly = request.LookOnly || request.DateStands,
        };
        update = allowed.Key switch
        {
            EngineEventColumns.FinalDueDate => update with { FinalDueDate = date },
            EngineEventColumns.BaseDate => update with { BaseDate = date },
            EventStateColumns.DueDate => update with { DueDate = date },
            _ => throw new InvalidOperationException($"{NotAllowListedCode}: the engine-event field {allowed.Key} has no writer member."),
        };

        // Task 405n: the run holds nothing for the field, so no held change of it stays open.
        var nothingHeld = new EngineEventHeldReplacement(request.Stamp, request.SourceActionId, request.TargetId, allowed.Key);
        var written = await _writer.UpdateAsync(request.Route, update, ct).ConfigureAwait(false);
        switch (written.Outcome)
        {
            case EngineEventWriteOutcome.Written:
                if (request.ReplacesHeldChanges)
                    await ReplaceOlderAsync(request.Route, nothingHeld, ct).ConfigureAwait(false);
                return new FieldWriteResult(FieldWriteOutcome.Written, null, request.Field);
            case EngineEventWriteOutcome.WouldWrite when request.DateStands:
                if (request.ReplacesHeldChanges)
                    await ReplaceOlderAsync(request.Route, nothingHeld, ct).ConfigureAwait(false);
                return new FieldWriteResult(FieldWriteOutcome.Stands, null, request.Field);
            case EngineEventWriteOutcome.WouldWrite:
                return new FieldWriteResult(FieldWriteOutcome.WouldWrite, null, request.Field);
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

        // uac-r2 K3: never a held change (values in its key and description) on a secure or Restricted target, or one that cannot be told.
        if (await HeldSecureReasonAsync(request.TargetId, ct).ConfigureAwait(false) is { } reason)
        {
            _logger.LogWarning("[RULES-FIELD] No held change raised for event {TargetId}, run {RunId}: the target is {Reason} ({Code}).",
                request.TargetId, request.Route.RunId, reason, HeldSecureWaitingCode);
            return new FieldWriteResult(FieldWriteOutcome.Refused, HeldSecureWaitingCode, request.Field);
        }

        var hold = written.Held.FirstOrDefault(h => h.Column == allowed.Key);
        if (request.RaisesNoHeldChange)
            return new FieldWriteResult(FieldWriteOutcome.Refused, hold?.ReasonCode, request.Field);
        if (request.LookOnly)
            return new FieldWriteResult(FieldWriteOutcome.Held, hold?.ReasonCode, request.Field);

        var proposal = new HeldFieldChangeRequest(
            request.SourceActionId, request.EngineRightId, request.Stamp, request.TargetId, allowed.Key,
            written.HeldCurrentValues.TryGetValue(allowed.Key, out var current) ? current : null, date, hold?.ReasonCode)
        {
            Derivation = request.Derivation,
            CorrelationId = request.CorrelationId,
        };
        var raised = await _held.RaiseAsync(request.Route, proposal, ct).ConfigureAwait(false);
        if (raised is { Outcome: HeldFieldChangeOutcome.AlreadyRaised, HeldChangeId: { } there }
            && await SettledCodeAsync(request, there, allowed.Key, ct).ConfigureAwait(false) is { } settled)
        {
            if (settled == ExecutorCodes.ClaimHolderUnverified)
                return Shown(new FieldWriteResult(FieldWriteOutcome.Refused, settled, request.Field));
            if (request.ReplacesHeldChanges)
                await ReplaceOlderAsync(request.Route, nothingHeld, ct).ConfigureAwait(false);
            return Shown(new FieldWriteResult(FieldWriteOutcome.HeldChangeClosed, settled, request.Field, there));
        }

        if (request.ReplacesHeldChanges && raised is { Outcome: HeldFieldChangeOutcome.Raised or HeldFieldChangeOutcome.AlreadyRaised, HeldChangeId: { } kept })
        {
            var description = (string)HeldFieldChange.Columns(proposal)[PlanExecutor.DescriptionColumn]!;
            await ReplaceOlderAsync(request.Route, nothingHeld with { KeptId = kept, Description = description }, ct).ConfigureAwait(false);
        }

        return raised.Outcome switch
        {
            HeldFieldChangeOutcome.Raised or HeldFieldChangeOutcome.AlreadyRaised =>
                new FieldWriteResult(FieldWriteOutcome.Held, hold?.ReasonCode, request.Field, raised.HeldChangeId),
            HeldFieldChangeOutcome.Refused when raised.Code == ExecutorCodes.ClaimHolderUnverified =>
                Shown(new FieldWriteResult(FieldWriteOutcome.Refused, raised.Code, request.Field)),
            HeldFieldChangeOutcome.Refused => new FieldWriteResult(FieldWriteOutcome.Refused, raised.Code, request.Field),

            // A check of the create faulted: a fault, so the caller's run is retried (the value is still unwritten).
            _ => throw new InvalidOperationException("rules.field.held_change_unavailable: the held change could not be created; retry."),
        };

        FieldWriteResult Shown(FieldWriteResult result) => result with { DateNow = DateOf(current), DatePlanned = date };
    }

    private static DateOnly? DateOf(object? value) => value switch
    {
        DateOnly date => date,
        DateTime time => DateOnly.FromDateTime(time),
        _ => null,
    };

    /// <summary>
    /// Task 405n (uac-r2 2026-12-24): the code of the held change <paramref name="heldId"/>, which this proposal found there already, when it is not one a person
    /// can still settle; null when it is open, or when a replacement closed it and <see cref="ReplaceOlderAsync"/> opens it again. Read app-only. Gone since it was
    /// found: a fault, so the caller's run is retried.
    /// </summary>
    private async Task<string?> SettledCodeAsync(FieldWriteRequest request, Guid heldId, string column, CancellationToken ct)
    {
        var row = await ReadRowAsync(heldId, EngineRowSeal.With(
                EngineEventColumns.FieldProvenance, EngineEventColumns.CompletionOutcome, EventStateColumns.StatusCode,
                Evaluation.RunRecorder.ModifiedByColumn, Evaluation.RunRecorder.ModifiedOnBehalfByColumn), ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("rules.field.held_change_unavailable: the held change is gone since it was found; retry.");
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (EngineRowSeal.VerifyAndLog(row, app, _logger, "the held change of a proposal").Verified is null)
            return ExecutorCodes.ClaimHolderUnverified;

        var target = await ReadRowAsync(request.TargetId, [EngineEventColumns.FieldProvenance], ct).ConfigureAwait(false);
        var standing = HeldFieldChange.StandingOf(row, app, target?.GetAttributeValue<string>(EngineEventColumns.FieldProvenance), column);
        var code = standing switch
        {
            HeldChangeStanding.Open => null,
            HeldChangeStanding.Replaced when request.ReplacesHeldChanges => null,
            HeldChangeStanding.Accepted => HeldChangeSettled.Accepted,
            HeldChangeStanding.Declined => HeldChangeSettled.Declined,
            HeldChangeStanding.ClosedByPerson => HeldChangeSettled.Closed,
            _ => HeldChangeSettled.Unclear,
        };
        if (code is not null)
        {
            _logger.LogInformation("[RULES-FIELD] The held change {HeldChangeId} for event {TargetId}, run {RunId}, is closed and stays so ({Code}).",
                heldId, request.TargetId, request.Route.RunId, code);
        }

        return code;
    }

    private async Task<Entity?> ReadRowAsync(Guid id, string[] columns, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(columns), TopCount = 1, NoLock = false };
        query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.Equal, id);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    /// <summary>
    /// Task 405n: settles the open held changes of the field the run decided (<see cref="EngineEventWriter.ReplaceHeldChangesAsync"/>, whose one caller this is).
    /// Not written: a fault, so the caller's run is retried and does it then.
    /// </summary>
    private async Task ReplaceOlderAsync(EngineRunRoute route, EngineEventHeldReplacement replacement, CancellationToken ct)
    {
        var replaced = await _writer.ReplaceHeldChangesAsync(route, replacement, ct).ConfigureAwait(false);
        if (replaced.Outcome != EngineEventWriteOutcome.Written)
            throw new InvalidOperationException($"rules.field.held_change_unavailable: the older held changes were not replaced ({replaced.Outcome}); retry.");
    }

    /// <summary>
    /// uac-r2 K3: why no held change may be raised on <paramref name="targetId"/> (a fixed word for the log), or <see langword="null"/> when it
    /// may. The definitions are the codebase's, composed as <c>ExistingDocumentIsolationCheck</c> composes them: Restricted on the row itself
    /// (<see cref="InheritedAccessPermission.RanksAsRestricted"/>), a secure root above it (<see cref="SecureChildShareSynchronizer.SecureRootsAboveAsync"/>),
    /// or the row itself owned by the Secure Record owner team (<see cref="SecureChildShareSynchronizer.IsSecureOwnerTeamAsync"/>). An answer
    /// that cannot be told is a reason too (fail closed). A Dataverse fault propagates: nothing was written, and the run is retried.
    /// <para>uac-r2 edges, closed for this path only (the synchronizer is unchanged for its other callers): (1) a Restricted PARENT whose
    /// cascade has not reached the event yet: every lineage parent the row names, on a table that carries the column, is read as the app and
    /// refuses when it ranks as Restricted; a parent that does not come back is undetermined. (2) A Secure Record business unit whose owner
    /// team is missing or ambiguous refuses (<see cref="SecureChildShareSynchronizer.SecureOwnerTeamAsync(CancellationToken)"/>, the
    /// mapping copy gate's resolution, which tells "not set up" from "set up but not found"); only an environment with no Secure Record
    /// business unit at all has no secure record.</para>
    /// </summary>
    internal async Task<string?> HeldSecureReasonAsync(Guid targetId, CancellationToken ct) =>
        (await HeldSecureAsync(targetId, ct).ConfigureAwait(false)).Reason;

    /// <summary>
    /// <see cref="HeldSecureReasonAsync"/> with the secure roots found above the target (task 413a-3: recalculation counts one waiting
    /// partition per distinct secure root, and a secure target with no root as its own partition). The same check, not a copy.
    /// </summary>
    internal Task<HeldSecureAnswer> HeldSecureAsync(Guid targetId, CancellationToken ct) =>
        HeldSecureRowAsync(SecureChildLineage.Children[EngineEventColumns.Table], targetId, ct);

    /// <summary>
    /// Task 405ad: <see cref="HeldSecureAsync"/> of an Action, and for an Action that says it is the engine's also of the right it is about. That right is no parent
    /// of the row: the walk from the row goes up its source Action, whose link is empty once that Action is deleted. The right is the Action's sealed one
    /// (<see cref="EvaluateActionJobHandler.ActionRightOfAsync"/>); when the Action is not verified now, it is <paramref name="recordedRight"/>, the right
    /// the caller's own trusted record has for it, or null. That right only says whether the Action waits (secure, Restricted or undetermined). When it is ordinary, the answer
    /// is the code of why the Action is not verified (<see cref="HeldSecureAnswer.IsRefused"/>). No right at all is undetermined, with its code
    /// (<see cref="HeldSecureAnswer.RightCode"/>). A person's Action is answered as before. A read fault propagates.
    /// <para>An Action not verified because its source Action was deleted, as <see cref="SourceDeletedAction"/> proves it: its proven right is asked about too, and when that one
    /// is ordinary the answer has a code of its own, <see cref="RecalculationCodes.SourceActionDeleted"/>. That answer has a <see cref="HeldSecureAnswer.Reason"/> as every
    /// held one has: it is never a permission to write. The right is compared here and given to nobody. When it cannot be read whether the source Action exists,
    /// <see cref="RenewalGuardUnavailableException"/>: tried again.</para>
    /// </summary>
    internal async Task<HeldSecureAnswer> HeldSecureActionAsync(Guid actionId, Guid? recordedRight, CancellationToken ct)
    {
        var ofRow = await HeldSecureAsync(actionId, ct).ConfigureAwait(false);
        if (ofRow.Reason is not null)
            return ofRow;
        if (await EvaluateActionJobHandler.ReadActionAsync(_dataverse, actionId, ct).ConfigureAwait(false) is not { } action)
            return HeldSecureAnswer.Because("unreadable");
        if (!EvaluateActionJobHandler.ClaimsEngine(action.Row))
            return ofRow;

        var own = await EvaluateActionJobHandler.ActionRightOfAsync(_dataverse, action.Row, ct).ConfigureAwait(false);
        var sourceDeleted = own.Code == ExecutorCodes.SealRefused
            ? await SourceDeletedAction.AskToCompareRightsAsync(_dataverse, action.Row, ct).ConfigureAwait(false)
            : null;
        if (sourceDeleted?.Reason == SourceDeletedAction.Unreadable)
            throw new RenewalGuardUnavailableException(EvaluateActionJobHandler.SourceActionUnreadableCode);
        if ((own.RightId ?? sourceDeleted?.Action?.RightId ?? recordedRight) is not { } right || right == Guid.Empty)
            return HeldSecureAnswer.Because("undetermined") with { OfEngineAction = true, RightCode = own.Code };
        var ofRight = await HeldSecureRowAsync(SecureChildLineage.Children[EngineEventColumns.EngineRightTable], right, ct).ConfigureAwait(false);
        if (ofRight.Reason is null && own.RightId is null)
        {
            return sourceDeleted?.Action is not null
                ? HeldSecureAnswer.Because("source_deleted") with { OfEngineAction = true, RightCode = RecalculationCodes.SourceActionDeleted, IsRefused = true }
                : HeldSecureAnswer.Because("not_verified") with { OfEngineAction = true, RightCode = own.Code, IsRefused = true };
        }

        return ofRight with { OfEngineAction = true };
    }

    /// <summary>The check of <see cref="HeldSecureAsync"/>, for a row of any lineage table.</summary>
    private async Task<HeldSecureAnswer> HeldSecureRowAsync(SecureChildLineage.Table lineage, Guid targetId, CancellationToken ct)
    {
        var query = new QueryExpression(lineage.LogicalName) { ColumnSet = new ColumnSet(HeldSecureColumnsOf(lineage)), TopCount = 1, NoLock = false };
        query.Criteria.AddCondition(lineage.IdColumn, ConditionOperator.Equal, targetId);
        var row = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (row is null)
            return HeldSecureAnswer.Because("unreadable");
        if (await RestrictedReasonAsync(_dataverse, lineage, row, ct).ConfigureAwait(false) is { } restricted)
            return HeldSecureAnswer.Because(restricted);

        // Edge 2: a Secure Record business unit whose owner team is missing or ambiguous cannot tell a secure record: fail closed.
        var secureTeam = await _shares.SecureOwnerTeamAsync(ct).ConfigureAwait(false);
        if (secureTeam.Refusal is not null)
            return HeldSecureAnswer.Because("undecided");
        if (secureTeam.TeamId is null)
            return HeldSecureAnswer.NotSecure; // no Secure Record business unit in this environment: no record is secure

        var above = await _shares.SecureRootsAboveAsync([row], ct).ConfigureAwait(false);
        switch (above.Status)
        {
            case SecureChildShareSyncStatus.Completed:
                break;
            default:
                return HeldSecureAnswer.Because("undecided"); // the Secure Record owner team cannot be told (or changed since the read above)
        }

        if (above.Undetermined.Count > 0)
            return HeldSecureAnswer.Because("undetermined");
        if (above.Roots.Count > 0)
            return new HeldSecureAnswer("secure", above.Roots);

        return row.GetAttributeValue<EntityReference>(OwningTeamColumn)?.Id is { } team && team != Guid.Empty
               && await _shares.IsSecureOwnerTeamAsync(team, ct).ConfigureAwait(false)
            ? HeldSecureAnswer.Because("secure")
            : HeldSecureAnswer.NotSecure;
    }

    /// <summary><see cref="HeldSecureColumns"/> of any lineage table.</summary>
    private static string[] HeldSecureColumnsOf(SecureChildLineage.Table lineage) =>
        [.. RestrictedColumns(lineage).Union(lineage.LineageColumns), OwningTeamColumn, OwningUserColumn];

    /// <summary>
    /// The columns <see cref="RestrictedReasonAsync"/> reads from a row of <paramref name="lineage"/>'s table: its Access Permission and every
    /// lineage lookup.
    /// </summary>
    internal static IReadOnlyList<string> RestrictedColumns(SecureChildLineage.Table lineage) =>
        [InheritedAccessPermission.Column, .. lineage.Lookups.Keys];

    /// <summary>
    /// The Restricted step of <see cref="HeldSecureAsync"/>, shared with the connectors' watched-rights read (task 502).
    /// <c>"restricted"</c> when the row, or a lineage parent it names on a table that carries the column, ranks as Restricted;
    /// <c>"undetermined"</c> when such a parent does not come back; otherwise <see langword="null"/>. A read fault propagates.
    /// <para>The row must have been read with <see cref="RestrictedColumns"/> of <paramref name="lineage"/> (Dataverse leaves an empty column
    /// out of a row, so the method cannot notice).</para>
    /// <para>Answers the Restricted question only; Secure Records are not covered. <see cref="HeldSecureAsync"/> remains the full check before
    /// a write.</para>
    /// <para><paramref name="read"/>, when given, keeps each parent row so rows that share a parent read it once. A parent that is not found is
    /// kept as undetermined; a faulted read is not kept. It lives for one pass: the caller creates it for one read and does not hold it.</para>
    /// </summary>
    internal static async Task<string?> RestrictedReasonAsync(
        IGenericEntityService dataverse, SecureChildLineage.Table lineage, Entity row, CancellationToken ct,
        IDictionary<(string Table, Guid Id), Entity?>? read = null)
    {
        if (InheritedAccessPermission.RanksAsRestricted(row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value))
            return "restricted";

        // Edge 1: a Restricted parent whose cascade has not reached the row yet.
        foreach (var (column, parentTable) in lineage.Lookups)
        {
            if (row.GetAttributeValue<EntityReference>(column) is not { } parent || parent.Id == Guid.Empty
                || !InheritedAccessPermission.SourceCarriesColumn(parentTable))
                continue;

            if (read is null || !read.TryGetValue((parentTable, parent.Id), out var parentRow))
            {
                var parentQuery = new QueryExpression(parentTable)
                {
                    ColumnSet = new ColumnSet(InheritedAccessPermission.Column),
                    TopCount = 1,
                    NoLock = false,
                };
                parentQuery.Criteria.AddCondition(parentTable + "id", ConditionOperator.Equal, parent.Id);
                parentRow = (await dataverse.RetrieveMultipleAsync(parentQuery, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
                if (read is not null)
                    read[(parentTable, parent.Id)] = parentRow;
            }

            if (parentRow is null)
                return "undetermined";
            if (InheritedAccessPermission.RanksAsRestricted(parentRow.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value))
                return "restricted";
        }

        return null;
    }

    private static AllowedField? FieldList(string? field) => FieldAllowList.Find(field);

    private static UpdateFieldIntent Intent(OutcomeContext context) =>
        context.Intent as UpdateFieldIntent
        ?? throw new ArgumentException($"The UpdateField handler was given a {context.Intent.Kind} intent.", nameof(context));
}
