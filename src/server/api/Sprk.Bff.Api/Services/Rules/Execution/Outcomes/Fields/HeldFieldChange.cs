using System.Text;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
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

/// <summary>How the held change of a proposal that was made before stands now (task 405n; <see cref="HeldFieldChange.StandingOf"/>).</summary>
internal enum HeldChangeStanding
{
    /// <summary>Open work: a person can still settle it.</summary>
    Open,

    /// <summary>A newer recalculation closed it (<see cref="EngineEventWriter.ReplaceHeldChangesAsync"/>), and nobody has written it since.</summary>
    Replaced,

    /// <summary>Closed, and the Task's own field says a person accepted it.</summary>
    Accepted,

    /// <summary>A person closed it as cancelled, abandoned or not applicable, and the Task's field does not say it was accepted.</summary>
    Declined,

    /// <summary>A person closed it; the row does not say whether they accepted it.</summary>
    ClosedByPerson,

    /// <summary>Closed, and the row does not say by whom.</summary>
    ClosedUnclear,
}

/// <summary>
/// Task 405n (uac-r2 2026-12-24): the codes of a proposal whose held change is there already and is not open, with the words a person reads for each. The words
/// name no date: the Task's date now and the plan's date are beside them as fields (<see cref="FieldWriteResult.DateNow"/>, <see cref="FieldWriteResult.DatePlanned"/>).
/// </summary>
internal static class HeldChangeSettled
{
    internal const string Accepted = "rules.field.held_accepted_before";
    internal const string Declined = "rules.field.held_declined_before";
    internal const string Closed = "rules.field.held_closed_before";
    internal const string Unclear = "rules.field.held_closed_unclear";

    internal static readonly IReadOnlyList<string> Codes = [Accepted, Declined, Closed, Unclear];

    private const string Dates =
        "Compare the Task's date now with the date the plan gives. The Task's date can still be changed by hand; once it is the date the plan gives, this is no longer shown. If you may not change the Task, ask someone who may.";

    /// <summary>What a person reads for <paramref name="code"/>, or null for any other code.</summary>
    internal static string? TextOf(string? code) => code switch
    {
        Accepted => "A person accepted this date change before and its item is closed, so it was not proposed again. " + Dates,
        Declined => "A person declined this date change before, so it was not proposed again. " + Dates,
        Closed => "A person closed the item of this date change before, so it was not proposed again. " + Dates,
        Unclear => "The item of this date change is closed and does not show who closed it, so it was not proposed again. " + Dates,
        ExecutorCodes.ClaimHolderUnverified => "The item of this date change could not be verified, so it is not used and the date was not proposed again. " + Dates,
        _ => null,
    };
}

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

    /// <summary>
    /// How the held change <paramref name="row"/> stands (verified by the caller), from what the rows show. Accepted is read from the entry of the field it is about
    /// in <paramref name="targetProvenance"/>, which an acceptance writes. "A person" is the outcome's recorded closer or, without one, the row's last writer.
    /// </summary>
    internal static HeldChangeStanding StandingOf(Entity row, Guid app, string? targetProvenance, string column)
    {
        ArgumentNullException.ThrowIfNull(row);
        var status = row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value;
        if (status is { } value && EventStatusCode.IsOpenWork(value))
            return HeldChangeStanding.Open;
        if (EngineEventWriter.WasReplaced(row, app))
            return RunRecorder.IntegrityOf(row, app) == RunIntegrity.Intact ? HeldChangeStanding.Replaced : HeldChangeStanding.ClosedUnclear;

        if (FieldProvenance.Read(targetProvenance) is { } fields && fields.TryGetValue(column, out var entry)
            && string.Equals(entry.HeldChange, row.Id.ToString("D"), StringComparison.OrdinalIgnoreCase) && IsPerson(entry.AcceptedBy, app))
            return HeldChangeStanding.Accepted;

        var outcome = row.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value;
        var closedByPerson = outcome is not null
                             && FieldProvenance.Read(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance)) is { } own
                             && own.TryGetValue(EngineEventColumns.CompletionOutcome, out var closed) && IsPerson(closed.ClosedBy, app);
        var writtenByPerson = row.GetAttributeValue<EntityReference>(RunRecorder.ModifiedByColumn) is { } writer && writer.Id != Guid.Empty
                              && (writer.Id != app || row.GetAttributeValue<EntityReference>(RunRecorder.ModifiedOnBehalfByColumn) is not null);
        if (status is null || !closedByPerson && !writtenByPerson)
            return HeldChangeStanding.ClosedUnclear;

        return status == EventStatusCode.Cancelled || outcome == EngineEventWriter.ReplacedOutcome
               || outcome == CompletionOutcomeChoice.Of(ContentCompletionOutcome.Abandoned)
            ? HeldChangeStanding.Declined
            : HeldChangeStanding.ClosedByPerson;
    }

    private static bool IsPerson(string? id, Guid app) => Guid.TryParse(id, out var person) && person != Guid.Empty && person != app;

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
