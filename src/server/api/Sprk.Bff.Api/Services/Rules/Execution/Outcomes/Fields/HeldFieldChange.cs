using System.Text;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

/// <summary>One held field change to raise: the field the engine (or a feed) could not write, the values and why.</summary>
/// <param name="SourceActionId">The run's source Action: the held change is filed under it, as every engine row (task 402, C4).</param>
/// <param name="EngineRightId">Task 411c R3 (uac-r2 ruling C): the right the held change is about, stamped as its <c>sprk_engineright</c>:
/// the held Task's own stamp, read K3-checked by the caller (recalculation's apply and rollback). Empty: refused, never another lookup.</param>
/// <param name="Stamp">The stamp of the write that was held (its rule, version, release and hash: the derivation's provenance).</param>
/// <param name="TargetId">The row whose field was held.</param>
/// <param name="Column">The held field (an allow-list key).</param>
/// <param name="CurrentValue">The stored value (null when empty).</param>
/// <param name="ProposedValue">The value the writer proposed.</param>
/// <param name="ReasonCode">Why it was held (<see cref="FieldTrustOrder"/> codes).</param>
internal sealed record HeldFieldChangeRequest(
    Guid SourceActionId, Guid EngineRightId, EngineEventStamp Stamp, Guid TargetId, string Column, object? CurrentValue, object ProposedValue, string? ReasonCode)
{
    /// <summary>How the proposed value was derived (readable text; client data, so it goes into the Task's description only, never a log).</summary>
    public string? Derivation { get; init; }

    /// <summary>The correlation id of the run.</summary>
    public string? CorrelationId { get; init; }
}

/// <summary>How raising a held change ended.</summary>
internal enum HeldFieldChangeOutcome
{
    /// <summary>The held change Task was created.</summary>
    Raised,

    /// <summary>The same proposal (row, field, value) is already held: nothing new (idempotent).</summary>
    AlreadyRaised,

    /// <summary>The one server create refused it for good.</summary>
    Refused,

    /// <summary>A check of the create faulted: retry.</summary>
    Unavailable,
}

/// <summary>The result, with the held change's event id when there is one.</summary>
internal sealed record HeldFieldChangeResult(HeldFieldChangeOutcome Outcome, Guid? HeldChangeId, string? Code = null);

/// <summary>The held change's key, parsed back (<see cref="HeldFieldChange.TryParseKey"/>).</summary>
/// <param name="TargetId">The row whose field was held.</param>
/// <param name="Column">The held field.</param>
/// <param name="RaisedOver">The canonical value the held change was raised over (<see langword="null"/>: the field was empty).</param>
/// <param name="ProposedValue">The canonical proposed value.</param>
internal sealed record HeldFieldChangeKey(Guid TargetId, string Column, string? RaisedOver, string ProposedValue);

/// <summary>
/// A held field change (spaarke-rules-engine-r1 task 404; FR-17, FR-18; U-05 option A): a <c>sprk_event</c> Task of the catalog type
/// <see cref="TypeCode"/> ("Held field change"), filed under the run's source Action, showing the field, the old and the new value and how the
/// new value was derived. No new table. Accepting one is <see cref="AcceptHeldChangeService"/>.
/// </summary>
/// <remarks>
/// <para><b>Where the proposal is read from.</b> The machine-readable proposal (row, field, the value it was raised over, the proposed value)
/// is the Task's intent key (<see cref="KeyFor"/>), an engine stamp. Writer-only is a BFF rule (task 305: every BFF generic writer refuses
/// it); the column is NOT field-secured (<c>scripts/rules/Deploy-RulesEventSchema.ps1</c>), so a person with write access to the Task can
/// change it through a form or <c>Xrm.WebApi</c>. The acceptance therefore checks the key's row against the row the caller authorized
/// (<see cref="AcceptHeldChangeService.HeldChangeTargetMismatchCode"/>). The description is for people; the acceptance never reads it.</para>
/// <para><b>Idempotent.</b> The key is the claim (alternate key <c>sprk_event_intentkey</c>): the same proposal over the same stored value, from
/// a repeat delivery or a later run, finds the Task already held and creates nothing. A different value, or the same value over a different
/// stored value, is a new proposal. <b>Length.</b> Every field that can reach a held change is a Date Only column of <c>sprk_event</c>
/// (<see cref="UpdateFieldHandler.WriteFieldAsync"/> refuses any other kind), so a key is at most 81 characters
/// (<c>hfc:</c> + 32 + the longest allow-list key, 22, + two dates + three separators), well inside the column's 200; nothing is hashed. A
/// longer key (a future text field) is refused, fail closed (<see cref="UpdateFieldHandler.ProposalUnkeyableCode"/>).</para>
/// <para><b>Assignment.</b> The Task is owned as its source Action (the ownership resolver of the one server create). It is not assigned to a
/// person (<c>sprk_assignedto</c>): the engine create names no lookup (task 403 allowlist, uac-r2 F4), as for every engine Task (task notes).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="IEngineEventCreator"/> (the engine create and its claim),
/// the executor's confirmation items (a whole intent awaiting a person, never a field). (2) Extension: the creator is the write; this class only
/// shapes a held field's row. (3) Cost of doing nothing: a held write is only a code in a run record: nobody sees the proposed value or can
/// accept it (FR-17 "held change").</para>
/// </remarks>
internal sealed class HeldFieldChange
{
    /// <summary>The catalog Task type code (<c>content/docketing/catalog/GENERIC.json</c>, label "Held field change").</summary>
    internal const string TypeCode = "SYS.HELD_FIELD_CHANGE";

    /// <summary>The key prefix.</summary>
    internal const string KeyPrefix = "hfc:";

    private const int KeyMaxLength = 200;
    private const int NameMaxLength = 200;
    private const int DescriptionMaxLength = 2000;

    private readonly IEngineEventCreator _creator;
    private readonly ILogger<HeldFieldChange> _logger;

    public HeldFieldChange(IEngineEventCreator creator, ILogger<HeldFieldChange> logger)
    {
        _creator = creator ?? throw new ArgumentNullException(nameof(creator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The key's mark for an empty stored value.</summary>
    private const string EmptyMark = "-";

    /// <summary>
    /// The key of a proposal over <paramref name="currentValue"/> (<c>hfc:{target}:{column}:{current or -}:{proposed}</c>), or
    /// <see langword="null"/> when it cannot be one (a separator in a part, or too long: the caller refuses, fail closed).
    /// </summary>
    internal static string? KeyFor(Guid targetId, string column, object? currentValue, object proposedValue)
    {
        var value = FieldProvenance.Canonical(proposedValue);
        var current = FieldProvenance.Canonical(currentValue) ?? EmptyMark;
        if (targetId == Guid.Empty || string.IsNullOrWhiteSpace(column) || column.Contains(':', StringComparison.Ordinal) || value is null
            || current.Contains(':', StringComparison.Ordinal) || (currentValue is not null && current == EmptyMark))
        {
            return null;
        }

        var key = $"{KeyPrefix}{targetId:N}:{column}:{current}:{value}";
        return key.Length <= KeyMaxLength ? key : null;
    }

    /// <summary>The proposal a key names, or <see langword="null"/> when it is not a held change's key.</summary>
    internal static HeldFieldChangeKey? TryParseKey(string? key)
    {
        if (key is null || !key.StartsWith(KeyPrefix, StringComparison.Ordinal))
            return null;
        var parts = key[KeyPrefix.Length..].Split(':', 4);
        return parts.Length == 4 && Guid.TryParseExact(parts[0], "N", out var target) && target != Guid.Empty
               && parts[1].Length > 0 && parts[2].Length > 0 && parts[3].Length > 0
            ? new HeldFieldChangeKey(target, parts[1], parts[2] == EmptyMark ? null : parts[2], parts[3])
            : null;
    }

    /// <summary>Raises the held change (or finds it already held).</summary>
    internal async Task<HeldFieldChangeResult> RaiseAsync(EngineRunRoute route, HeldFieldChangeRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(request);
        if (KeyFor(request.TargetId, request.Column, request.CurrentValue, request.ProposedValue) is not { } key)
            return new HeldFieldChangeResult(HeldFieldChangeOutcome.Refused, null, UpdateFieldHandler.ProposalUnkeyableCode);

        // Task 411c R3 (uac-r2 ruling C): no right, no held change (the creator would throw); refused with a code, never another lookup.
        if (request.EngineRightId == Guid.Empty)
        {
            _logger.LogWarning("[RULES-FIELD] No held change raised for event {TargetId}, run {RunId}: no engine right ({Code}).",
                request.TargetId, route.RunId, UpdateFieldHandler.NoEngineRightCode);
            return new HeldFieldChangeResult(HeldFieldChangeOutcome.Refused, null, UpdateFieldHandler.NoEngineRightCode);
        }

        var create = new EngineEventCreate(
            request.SourceActionId, request.EngineRightId, key, request.Stamp, EngineConfirmationState.Pending, EngineConfidenceBand.Yellow)
        {
            Columns = Columns(request),
            IsTask = true, // task 404: a HeldFieldChange Task follows Assigned To (owner 2026-12-10)
        };
        var created = await _creator.CreateAsync(route, create, request.CorrelationId, ct).ConfigureAwait(false);
        EngineClaimHolder? holder = null;
        if (created.Outcome == EngineEventCreateOutcome.ClaimHeld)
        {
            // Task 405a (uac-r2): claim holders are verified like run rows. One that is not is refused with the code; its id is never reported.
            holder = await _creator.FindClaimAsync(key, ct).ConfigureAwait(false);
            if (holder is { Verified: false })
            {
                _logger.LogWarning(RulesExecutionEvents.ClaimHolderUnverified,
                    "[RULES-FIELD] Held change for event {TargetId}, run {RunId}: its claim is held by row {HolderId}, which is not verified ({Code}).",
                    request.TargetId, route.RunId, holder.EventId, ExecutorCodes.ClaimHolderUnverified);
                return new HeldFieldChangeResult(HeldFieldChangeOutcome.Refused, null, ExecutorCodes.ClaimHolderUnverified);
            }
        }

        var result = created.Outcome switch
        {
            EngineEventCreateOutcome.Created => new HeldFieldChangeResult(HeldFieldChangeOutcome.Raised, created.EventId),
            EngineEventCreateOutcome.ClaimHeld => new HeldFieldChangeResult(HeldFieldChangeOutcome.AlreadyRaised, holder?.EventId ?? created.EventId),
            EngineEventCreateOutcome.Refused => new HeldFieldChangeResult(HeldFieldChangeOutcome.Refused, null, created.Code),
            _ => new HeldFieldChangeResult(HeldFieldChangeOutcome.Unavailable, null, created.Code),
        };

        // Ids and codes only (ADR-015): never the field's values or the derivation.
        _logger.LogInformation("[RULES-FIELD] Held change for event {TargetId}, run {RunId}: {Outcome} ({HeldChangeId}).",
            request.TargetId, route.RunId, result.Outcome, result.HeldChangeId);
        return result;
    }

    /// <summary>The held change Task's ordinary columns: name, type code, and the description a person reads.</summary>
    internal static IReadOnlyDictionary<string, object?> Columns(HeldFieldChangeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = $"Held change: {request.Column}";
        var text = new StringBuilder()
            .Append("Held field change (").Append(request.ReasonCode ?? "held").AppendLine(").")
            .Append("Field: ").AppendLine(request.Column)
            .Append("Record: ").AppendLine(request.TargetId.ToString("D"))
            .Append("Current value: ").AppendLine(FieldProvenance.Canonical(request.CurrentValue) ?? "(empty)")
            .Append("Proposed value: ").AppendLine(FieldProvenance.Canonical(request.ProposedValue))
            .Append("Proposed by: rule ").Append(request.Stamp.RuleKey).Append(" version ").Append(request.Stamp.RuleVersion)
            .Append(", release ").AppendLine(request.Stamp.ReleaseId);
        if (!string.IsNullOrWhiteSpace(request.Derivation))
            text.Append("Derivation: ").Append(request.Derivation);
        var description = text.ToString().TrimEnd();

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [CreateTaskHandler.NameColumn] = name.Length > NameMaxLength ? name[..NameMaxLength] : name,
            [CreateTaskHandler.TypeCodeColumn] = TypeCode,
            [PlanExecutor.DescriptionColumn] = description.Length > DescriptionMaxLength ? description[..DescriptionMaxLength] : description,
        };
    }
}
