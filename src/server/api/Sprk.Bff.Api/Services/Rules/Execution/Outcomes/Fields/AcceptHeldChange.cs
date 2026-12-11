using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

/// <summary>
/// Accepting a held field change (spaarke-rules-engine-r1 task 404; FR-17, FR-18): the proposed value is applied through the one field-write
/// path (<see cref="UpdateFieldHandler.WriteFieldAsync"/>, on the route <see cref="EngineRunKind.HeldChangeAccept"/> whose run id is the held
/// change), and the field's provenance records a person's override (<see cref="FieldProvenanceEntry.Override"/>, the held change and the
/// person), so the engine never overwrites the accepted value afterwards.
/// </summary>
/// <remarks>
/// <para><b>What is applied.</b> The proposal is read from the held change's intent key (<see cref="HeldFieldChange.KeyFor"/>), never from its
/// description. The held change must be an open, engine-stamped Task of <see cref="HeldFieldChange.TypeCode"/>. A repeat acceptance finds the
/// value already written and writes no new value.</para>
/// <para><b>The key is not unforgeable.</b> <c>sprk_intentkey</c> and <c>sprk_rulekey</c> are writer-only by a BFF rule (task 305), not by
/// Dataverse field security (<c>scripts/rules/Deploy-RulesEventSchema.ps1</c>: none of the engine columns is field-secured), so a person
/// with write access to the held Task can edit them through a form or <c>Xrm.WebApi</c>, and a person with create access can make a row
/// that looks like one. A writer check (<see cref="RunRecorder.IntegrityOf"/>, the rules run's rule; <see cref="HeldChangeNotIntactCode"/>)
/// refuses a row a person created, and a row whose LAST writer was a person (or anyone on a person's behalf). It looks at the last writer
/// only, so a later app-only write to the row (a re-file through <c>CoreAncestorRestamper</c>, the secure-child or stamp jobs) makes a
/// person-edited row pass it again: it is a filter, not the bound. The bound is the caller's Write on the target row (the
/// route filter), the row the key names must be that authorized row (<see cref="HeldChangeTargetMismatchCode"/>), the target must still hold
/// the value the held change was raised over (<see cref="HeldChangeStaleCode"/>, checked by the writer in the same read its conditional
/// update is bound to), and only an allow-listed date is written. So an acceptance writes only an allow-listed date of a row the person may
/// write, over the value they were shown. The lasting fix (task 422 K1) is an unforgeable key (413c's opaque token, or an HMAC over the key);
/// it must land before the accept route is mapped in any environment.</para>
/// <para><b>Caller.</b> The accept endpoint, <c>POST /api/rules/events/{targetId}/held-changes/{heldChangeId}/accept</c>
/// (<c>Api/Rules/RulesFieldOutcomesEndpoints.cs</c>, task 422), is the only caller (ArchTest <c>AcceptHeldChangeCallerGuardTests</c>). Its
/// filters authorize the person BEFORE this runs (an internal user; Read on the held change and Write on the target row, both as the caller,
/// ADR-008), and it passes that target row's id and the person's system user id. The held Task is closed through the person's complete route
/// afterwards. This class writes app-only through the engine route (ArchTest <c>EngineEventWriterCallerGuardTests</c>: only
/// <c>Services/Rules/Execution</c> calls it).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>EventDueAssigneeWrite</c> (the person's due date; never the
/// statutory bar), the confirmation apply of tasks 408/409 (whole intents, not held fields). (2) Extension: the write itself is the handler's
/// field-write path; this class only turns a held change into that request. (3) Cost of doing nothing: a held change can never be accepted, so
/// a correct engine value stays unapplied and the override is not recorded (FR-17).</para>
/// </remarks>
internal sealed class AcceptHeldChangeService
{
    internal const string NotAHeldChangeCode = "rules.field.not_a_held_change";
    internal const string HeldChangeClosedCode = "rules.field.held_change_closed";
    internal const string HeldChangeStaleCode = "rules.field.held_change_stale";
    internal const string HeldChangeTargetMismatchCode = "rules.field.held_change_target_mismatch";
    internal const string HeldChangeNotIntactCode = "rules.field.held_change_not_intact";

    private readonly IGenericEntityService _dataverse;
    private readonly UpdateFieldHandler _fields;
    private readonly ILogger<AcceptHeldChangeService> _logger;

    public AcceptHeldChangeService(IGenericEntityService dataverse, UpdateFieldHandler fields, ILogger<AcceptHeldChangeService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _fields = fields ?? throw new ArgumentNullException(nameof(fields));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Applies the held change <paramref name="heldChangeId"/> to <paramref name="targetId"/>, the row the caller authorized the person for, as
    /// accepted by <paramref name="acceptedBy"/> (a system user id).
    /// </summary>
    internal async Task<FieldWriteResult> AcceptAsync(Guid heldChangeId, Guid targetId, Guid acceptedBy, CancellationToken ct)
    {
        if (heldChangeId == Guid.Empty || targetId == Guid.Empty || acceptedBy == Guid.Empty)
            return new FieldWriteResult(FieldWriteOutcome.Refused, NotAHeldChangeCode, string.Empty);

        var row = await ReadAsync(heldChangeId, ct).ConfigureAwait(false);
        if (row is null)
            return new FieldWriteResult(FieldWriteOutcome.NotFound, null, string.Empty);

        // uac-r2 (task 422): refuses a row a person created, or one whose LAST writer was a person or wrote on a person's behalf, before its key
        // is read; unverifiable (no creator, no app identity) fails closed. Last writer only: a later app-only write makes a person-edited row pass
        // again (task 422 K1), so this is a filter, not the bound (target Write, key target = targetId, the stale check, the allow-list).
        var integrity = RunRecorder.IntegrityOf(row, await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false));
        if (integrity != RunIntegrity.Intact)
        {
            _logger.LogWarning("[RULES-FIELD] Refused to accept event {EventId}: not written by this application alone ({Integrity}).", heldChangeId, integrity);
            return new FieldWriteResult(FieldWriteOutcome.Refused, HeldChangeNotIntactCode, string.Empty);
        }

        var key = HeldFieldChange.TryParseKey(row.GetAttributeValue<string>(EngineEventColumns.IntentKey));
        if (key is null
            || !EngineEventColumns.IsEngineStamped(row)
            || !string.Equals(row.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn), HeldFieldChange.TypeCode, StringComparison.Ordinal)
            || !TryParseDate(key.ProposedValue, out var date)
            || !TryParseRaisedOver(key.RaisedOver, out var raisedOver))
        {
            _logger.LogWarning("[RULES-FIELD] Refused to accept event {EventId}: not a held field change.", heldChangeId);
            return new FieldWriteResult(FieldWriteOutcome.Refused, NotAHeldChangeCode, key?.Column ?? string.Empty);
        }

        if (key.TargetId != targetId)
        {
            _logger.LogWarning("[RULES-FIELD] Refused to accept held change {HeldChangeId}: it names another row than the authorized {TargetId}.",
                heldChangeId, targetId);
            return new FieldWriteResult(FieldWriteOutcome.Refused, HeldChangeTargetMismatchCode, key.Column);
        }

        if (row.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode) is { Value: not 0 })
            return new FieldWriteResult(FieldWriteOutcome.Refused, HeldChangeClosedCode, key.Column);

        var stamp = new EngineEventStamp(
            row.GetAttributeValue<string>(EngineEventColumns.RuleKey),
            row.GetAttributeValue<string>(EngineEventColumns.RuleVersion),
            row.GetAttributeValue<string>(EngineEventColumns.ReleaseId),
            row.GetAttributeValue<string>(EngineEventColumns.ContentHash));

        var result = await _fields.WriteFieldAsync(
            new FieldWriteRequest(new EngineRunRoute(EngineRunKind.HeldChangeAccept, heldChangeId), key.TargetId, key.Column, stamp)
            {
                Date = date,
                AcceptedBy = acceptedBy,
                RaisedOver = raisedOver,
            }, ct).ConfigureAwait(false);

        _logger.LogInformation("[RULES-FIELD] Held change {HeldChangeId} accepted by {UserId} for event {TargetId}: {Outcome} {Code}.",
            heldChangeId, acceptedBy, key.TargetId, result.Outcome, result.Code);
        return result;
    }

    private static bool TryParseDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    /// <summary>The raised-over value: none (the field was empty) or a date; anything else is not a held change's key.</summary>
    private static bool TryParseRaisedOver(string? text, out DateOnly? value)
    {
        value = null;
        if (text is null)
            return true;
        if (!TryParseDate(text, out var date))
            return false;
        value = date;
        return true;
    }

    private async Task<Entity?> ReadAsync(Guid eventId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(
                EngineEventColumns.Source, EngineEventColumns.RuleKey, EngineEventColumns.RuleVersion, EngineEventColumns.ReleaseId,
                EngineEventColumns.ContentHash, EngineEventColumns.IntentKey, CreateTaskHandler.TypeCodeColumn, EventStateColumns.StateCode,
                RunRecorder.CreatedByColumn, RunRecorder.ModifiedByColumn, RunRecorder.CreatedOnBehalfByColumn, RunRecorder.ModifiedOnBehalfByColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, eventId);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }
}
