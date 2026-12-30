using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Recalculation;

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
/// <para><b>The key alone is not the authority.</b> <c>sprk_intentkey</c> and <c>sprk_rulekey</c> are writer-only by a BFF rule (task 305),
/// so the acceptance also requires the following. A writer check (<see cref="RunRecorder.IntegrityOf"/>, the rules run's rule;
/// <see cref="HeldChangeNotIntactCode"/>) refuses a row a person created, and a row whose LAST writer was a person (or anyone on a
/// person's behalf). It looks at the last writer only, so a later app-only write to the row (a re-file through <c>CoreAncestorRestamper</c>, the secure-child or stamp jobs) makes a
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
/// <para><b>A renewal period's date</b> (task 405n, slice 2c). When the target is a Task of a renewal period, the request must name the version of the held
/// change the person looked at (<see cref="RenewalItemCodes.VersionRequired"/>, <see cref="RenewalItemCodes.Updated"/>), and what the date was planned from
/// must still be so, and the period must not lie before a reinstatement of the right (<see cref="HeldRenewalItem"/>). The first is what the change set of the recalculation that raised it recorded
/// (<see cref="InputsOfAsync"/>): the set must hold this Action, this Task and field and exactly this date. The write is for the version the target had before
/// the facts were read, under the right's lease. Last before the write the Task, its source Action and the Action its date was planned by are asked the check
/// of an apply (<see cref="UpdateFieldHandler.HeldSecureAsync"/>): when one of them waits, so does the acceptance (task 405ad). For any other target nothing changes, except that a version, when given, is checked.</para>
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
    private readonly RenewalRightGuard _renewals;
    private readonly ChangeSetStore _changeSets;
    private readonly AnsweringPair _pair;
    private readonly ILogger<AcceptHeldChangeService> _logger;

    public AcceptHeldChangeService(
        IGenericEntityService dataverse, UpdateFieldHandler fields, RenewalRightGuard renewals, ChangeSetStore changeSets,
        CorrectedCompletionActions corrected, ILogger<AcceptHeldChangeService> logger)
    {
        _pair = new AnsweringPair(dataverse, corrected);
        _renewals = renewals ?? throw new ArgumentNullException(nameof(renewals));
        _changeSets = changeSets ?? throw new ArgumentNullException(nameof(changeSets));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _fields = fields ?? throw new ArgumentNullException(nameof(fields));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Applies the held change <paramref name="heldChangeId"/> to <paramref name="targetId"/>, the row the caller authorized the person for, as
    /// accepted by <paramref name="acceptedBy"/> (a system user id). <paramref name="version"/> is the held change's row version the person looked at; null when
    /// the request names none.
    /// </summary>
    internal async Task<FieldWriteResult> AcceptAsync(Guid heldChangeId, Guid targetId, Guid acceptedBy, string? version, CancellationToken ct)
    {
        if (heldChangeId == Guid.Empty || targetId == Guid.Empty || acceptedBy == Guid.Empty)
            return new FieldWriteResult(FieldWriteOutcome.Refused, NotAHeldChangeCode, string.Empty);

        var row = await ReadAsync(heldChangeId, ct).ConfigureAwait(false);
        if (row is null)
            return new FieldWriteResult(FieldWriteOutcome.NotFound, null, string.Empty);

        // uac-r2 (task 422): refuses a row a person created, or one whose LAST writer was a person or wrote on a person's behalf, before its key
        // is read; unverifiable (no creator, no app identity) fails closed. Last writer only: a later app-only write makes a person-edited row pass
        // again (task 422 K1), so this is a filter, not the bound (target Write, key target = targetId, the stale check, the allow-list).
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var integrity = RunRecorder.IntegrityOf(row, app);
        if (integrity != RunIntegrity.Intact)
        {
            _logger.LogWarning("[RULES-FIELD] Refused to accept event {EventId}: not written by this application alone ({Integrity}).", heldChangeId, integrity);
            return new FieldWriteResult(FieldWriteOutcome.Refused, HeldChangeNotIntactCode, string.Empty);
        }

        // Task 405h: the key and the stamp are acted on from the verified row only. The target row is verified in the writer's own read.
        var verdict = EngineRowSeal.VerifyAndLog(row, app, _logger, "accept a held change");
        if (verdict.IsSealReason)
            return new FieldWriteResult(FieldWriteOutcome.Refused, ExecutorCodes.SealRefused, string.Empty);

        var own = verdict.Verified;
        var key = HeldFieldChange.TryParseKey(own?.IntentKey);
        if (own is null || key is null
            || !string.Equals(own.TypeCode, HeldFieldChange.TypeCode, StringComparison.Ordinal)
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

        // Task 405n: open is the status's own meaning (EventStatusCode), never the row being active. No status read: not open.
        if (row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is not { } status || !EventStatusCode.IsOpenWork(status.Value))
            return new FieldWriteResult(FieldWriteOutcome.Refused, HeldChangeClosedCode, key.Column);

        // Task 405n: the version first.
        var now = new HeldChangeNow(heldChangeId, row.GetAttributeValue<string>(CreateTaskHandler.NameColumn), EngineEventWriter.VersionOf(row), date);
        if (version is not null && !string.Equals(version, now.Version, StringComparison.Ordinal))
            return Refused(heldChangeId, key.Column, RenewalItemCodes.Updated, now);

        var write = new FieldWriteRequest(new EngineRunRoute(EngineRunKind.HeldChangeAccept, heldChangeId), key.TargetId, key.Column, own.Stamp)
        {
            Date = date,
            AcceptedBy = acceptedBy,
            RaisedOver = raisedOver,
        };

        VerifiedEngineRow? target;
        try
        {
            target = await ReadTargetAsync(targetId, app, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-FIELD] Held change {HeldChangeId}: its target {TargetId} could not be read ({ExceptionType}); nothing written.",
                heldChangeId, targetId, ex.GetType().Name);
            return Refused(heldChangeId, key.Column, RenewalItemCodes.Unavailable, null);
        }

        // A target that is not there or not verified is refused by the writer, in the read its write is bound to.
        if (target is null || RenewalTaskMember.AnyPeriodOf(target.MemberKey) is not { } period)
            return Accepted(await _fields.WriteFieldAsync(write, ct).ConfigureAwait(false));

        if (version is null)
            return Refused(heldChangeId, key.Column, RenewalItemCodes.VersionRequired, null);
        if (own.RightId is null || own.RightId != target.RightId || own.SourceActionId is null || own.SourceActionId != target.SourceActionId)
        {
            _logger.LogWarning("[RULES-FIELD] Refused to accept held change {HeldChangeId}: it and its target {TargetId} do not name the same right and Action.",
                heldChangeId, targetId);
            return new FieldWriteResult(FieldWriteOutcome.Refused, HeldChangeTargetMismatchCode, key.Column);
        }

        // The change set holds no plan, so whether the plan carried the period's two alternatives is not known here: a standing abandonment is an end, as before.
        var inputs = await InputsOfAsync(own, target, key.Column, date, ct).ConfigureAwait(false);
        await using var held = await HeldRenewalItem.AskAsync(
            _renewals, own, inputs, target.RuleKey, target.MemberKey!, period, [heldChangeId, targetId], ip: null, _logger, ct).ConfigureAwait(false);
        if (held.GoesOn && !string.Equals(held.VersionOf(heldChangeId), version, StringComparison.Ordinal))
            return Refused(heldChangeId, key.Column, RenewalItemCodes.Updated, now with { Version = held.VersionOf(heldChangeId) });
        if (held.GoesOn)
            await held.ReadyAsync(ct).ConfigureAwait(false);
        if (!held.GoesOn)
            return Refused(heldChangeId, key.Column, RenewalItemCodes.CodeOf(held.Answer), held.Answer == HeldRenewalAnswer.NotAvailable ? null : now);

        // Task 405ad (uac-r2 2026-12-26): an acceptance is an apply, so it asks what an apply asks, about the Task and both Actions.
        Task<string?> WaitsNowAsync() =>
            WaitsAsync(heldChangeId, targetId, [own.SourceActionId.Value, inputs.ActionId ?? own.SourceActionId.Value], own.RightId.Value, ct);

        // Task 405ad: under the lease, last: the Action the date was planned by still answers for the Task.
        try
        {
            if (await _pair.RefusalOfAsync(own.SourceActionId.Value, inputs.ActionId, own.RightId.Value, ct).ConfigureAwait(false) is { } refusal)
            {
                // As at an apply, the secure answer goes before this one, which shows the held change.
                if (await WaitsNowAsync().ConfigureAwait(false) is { } first)
                    return Refused(heldChangeId, key.Column, first, ShownWith(first));

                // Another Action answers now: a next calculation can bring another date. Every other cause stays until a person has looked at it.
                _logger.LogInformation("[RULES-FIELD] Held change {HeldChangeId}: its date is not the one to write now ({Code}).", heldChangeId, refusal);
                return Refused(heldChangeId, key.Column, refusal == RecalculationCodes.AnsweringActionChanged ? RenewalItemCodes.OutOfDate : RenewalItemCodes.CannotTell, now);
            }
        }
        catch (RenewalGuardUnavailableException)
        {
            return Refused(heldChangeId, key.Column, RenewalItemCodes.Unavailable, null);
        }

        // Last before the write.
        if (await WaitsNowAsync().ConfigureAwait(false) is { } waits)
            return Refused(heldChangeId, key.Column, waits, ShownWith(waits));

        return Accepted(await _fields.WriteFieldAsync(write with { ExpectedRowVersion = held.VersionOf(targetId) }, ct).ConfigureAwait(false)) with { Note = held.Note };

        // Only the answer about a deleted source Action shows the held change: it is given when neither the Task nor an Action waits.
        HeldChangeNow? ShownWith(string code) => code == RenewalItemCodes.SourceActionDeleted ? now : null;

        FieldWriteResult Accepted(FieldWriteResult result)
        {
            _logger.LogInformation("[RULES-FIELD] Held change {HeldChangeId} accepted by {UserId} for event {TargetId}: {Outcome} {Code}.",
                heldChangeId, acceptedBy, key.TargetId, result.Outcome, result.Code);
            return result;
        }
    }

    /// <summary>
    /// Why a renewal date is not written now for the Task <paramref name="taskId"/> or one of <paramref name="actions"/>, or null:
    /// <see cref="UpdateFieldHandler.HeldSecureWaitingCode"/> when one is secure, Restricted or cannot be told (<see cref="UpdateFieldHandler.HeldSecureAsync"/>, and for an
    /// Action <see cref="UpdateFieldHandler.HeldSecureActionAsync"/>, with <paramref name="rightId"/>, the held change's own), <see cref="RenewalItemCodes.Unavailable"/>
    /// when a read faults, and otherwise <see cref="RenewalItemCodes.SourceActionDeleted"/> when the source Action of one of <paramref name="actions"/> was deleted. None says which row it is about.
    /// </summary>
    private async Task<string?> WaitsAsync(Guid heldChangeId, Guid taskId, IReadOnlyList<Guid> actions, Guid rightId, CancellationToken ct)
    {
        try
        {
            if ((await _fields.HeldSecureAsync(taskId, ct).ConfigureAwait(false)).Reason is not null)
                return UpdateFieldHandler.HeldSecureWaitingCode;
            string? sourceDeleted = null;
            foreach (var action in actions.Distinct())
            {
                var answer = await _fields.HeldSecureActionAsync(action, rightId, ct).ConfigureAwait(false);
                if (answer.RightCode == RecalculationCodes.SourceActionDeleted)
                    sourceDeleted = RenewalItemCodes.SourceActionDeleted;
                else if (answer is { Reason: not null, IsRefused: false }) // one that is not verified does not wait: the question about the pair refuses it
                    return UpdateFieldHandler.HeldSecureWaitingCode;
            }

            return sourceDeleted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-FIELD] Held change {HeldChangeId}: whether its date may be written could not be read ({ExceptionType}); nothing written.",
                heldChangeId, ex.GetType().Name);
            return RenewalItemCodes.Unavailable;
        }
    }

    private FieldWriteResult Refused(Guid heldChangeId, string column, string code, HeldChangeNow? now)
    {
        _logger.LogInformation("[RULES-FIELD] Held change {HeldChangeId} was not accepted ({Code}); nothing written.", heldChangeId, code);
        return new FieldWriteResult(FieldWriteOutcome.Refused, code, column) { Now = now };
    }

    /// <summary>The target, verified (<see cref="EngineRowSeal.Verify"/>), or null when it is not there or not verified.</summary>
    private async Task<VerifiedEngineRow?> ReadTargetAsync(Guid targetId, Guid app, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(EngineRowSeal.ReadColumns), TopCount = 1 };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, targetId);
        var row = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        return row is null ? null : EngineRowSeal.Verify(row, app).Verified;
    }

    /// <summary>
    /// What the held date was planned from (task 405n; uac-r2 2026-12-24): what the change set of the run named on the held change recorded for its Action. None
    /// when that run stored no change set (a rollback's run), or the set does not hold exactly this change, or it recorded nothing for the Action. Not readable
    /// when the set is there and cannot be read, or the read faults.
    /// </summary>
    private async Task<HeldItemInputs> InputsOfAsync(VerifiedEngineRow held, VerifiedEngineRow target, string column, DateOnly date, CancellationToken ct)
    {
        ChangeSetLoadResult set;
        try
        {
            _ = Guid.TryParseExact(held.Row.GetAttributeValue<string>(EngineEventColumns.RunId), "D", out var run);
            set = await _changeSets.LoadAsync(run, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-FIELD] Held change {HeldChangeId}: the change set of its run could not be read ({ExceptionType}).", held.EventId, ex.GetType().Name);
            return new HeldItemInputs(Readable: false);
        }

        if (set.Outcome == ChangeSetLoadOutcome.NotFound)
            return new HeldItemInputs(Readable: true);
        if (set is not { Outcome: ChangeSetLoadOutcome.Found, ChangeSet: { } changes })
        {
            _logger.LogWarning("[RULES-FIELD] Held change {HeldChangeId}: the change set of its run cannot be read now ({Outcome}).", held.EventId, set.Outcome);
            return new HeldItemInputs(Readable: false);
        }

        var item = changes.Items.FirstOrDefault(i => i.Kind == ChangeSetItemKind.Changed && i.TaskId == target.EventId && i.After == date
                                                         && string.Equals(i.Column, column, StringComparison.Ordinal)
                                                         && i.Key.SourceActionId == held.SourceActionId
                                                         && string.Equals(i.Key.RuleKey, target.RuleKey, StringComparison.Ordinal)
                                                         && string.Equals(i.Key.MemberKey, target.MemberKey, StringComparison.Ordinal));
        var recorded = item is null ? null : changes.RenewalOf(item);
        return new HeldItemInputs(Readable: true, recorded?.Inputs, recorded?.FamilyId, item?.AnsweringActionId);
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
            ColumnSet = new ColumnSet(EngineRowSeal.With(
                EventStateColumns.StatusCode, CreateTaskHandler.NameColumn, EngineEventColumns.RunId, EngineEventWriter.VersionNumberColumn,
                RunRecorder.ModifiedByColumn, RunRecorder.ModifiedOnBehalfByColumn)),
            TopCount = 1,
        };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, eventId);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }
}
