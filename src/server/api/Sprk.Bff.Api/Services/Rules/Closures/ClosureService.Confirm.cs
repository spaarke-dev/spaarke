using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>A confirmation's answer: the confirmation, or the refusal. Exactly one is set.</summary>
internal sealed record ConfirmResult(TaskConfirmResponse? Value, ClosureRefusal? Refusal)
{
    public static ConfirmResult Ok(TaskConfirmResponse value) => new(value, null);

    public static ConfirmResult Refused(ClosureRefusal refusal) => new(null, refusal);

    public static ConfirmResult Refused(int status, string code, string detail, string? reason = null) => new(null, new ClosureRefusal(status, code, detail, reason));
}

// The confirm route of the closure area (spaarke-rules-engine-r1 task 409b; design D2, notes/task-409-closure-endpoints.md; ADR-041).
internal sealed partial class ClosureService
{
    /// <summary>The columns a confirmation reads of the held item: the origin check's, the block marking, the run, the gate state and what it would write.</summary>
    private static readonly string[] ConfirmColumns = EngineRowSeal.With(
        EngineEventColumns.RunId, EngineEventColumns.ConfirmationState, EngineEventColumns.ConfidenceBand,
        EventStateColumns.StatusCode, EventStateColumns.StateCode, EventStateColumns.DueDate, EngineEventColumns.FinalDueDate);

    /// <summary>
    /// Confirms the held item <paramref name="itemId"/> as the person <paramref name="caller"/> (recorded by their system user id): turns it into the Task its run's stored plan describes, in one
    /// conditional write (<see cref="EngineEventWriter.ConfirmAsync"/>). A fault anywhere answers 503 <see cref="ClosureCodes.Unavailable"/> rather
    /// than the global 500, as the close does; a cancelled request stays cancelled.
    /// </summary>
    /// <remarks>
    /// <para><b>Order (design D2; each step fails closed and nothing is written on a refusal).</b> The route filters (internal caller, Write on the
    /// item as the caller) have already answered. Then: (1) the request shape (400); (2) the item read app-only (uniform 404 when gone); (3) an engine
    /// row with a source Action (422); (3a) the caller's Read and Write on that Action, as the caller (task 409c, the close's check: 403
    /// <see cref="ClosureCodes.SourceActionNotWritable"/>, the same for an absent Action); (4) <see cref="EngineTaskOrigin.RefusalAsync"/> BEFORE any right check or plan read (422
    /// <see cref="ClosureCodes.StampMismatch"/>: created by this application for nobody, its intent key a CreateTask intent of its source Action and
    /// member key, the Action present); (5) the right, as the close asks it (task 408b B1: 503 when the item's own cannot be trusted, 422 <see cref="ClosureCodes.RightLinkMismatch"/>
    /// when the Action's is not the same, the uniform 404 when the request names another); (6) the
    /// state: Confirmed already is a 200 no-op (<see cref="TaskConfirmResponse.Repeated"/>), a Pending Red item is a person's review, not a
    /// confirmation (422 <see cref="ClosureCodes.NotConfirmable"/>), anything else but Pending and Yellow is 409 <see cref="ClosureCodes.NotPending"/>;
    /// (7) the run's stored plan, believed only as the block close believes it (409 <see cref="ClosureCodes.PlanNotStored"/> when it was not stored,
    /// 422 <see cref="ClosureCodes.PlanUntrusted"/> when the run row is not this application's); (7a) the fact source that run recorded (422
    /// <see cref="ClosureCodes.SyntheticFacts"/> for Synthetic, 422 <see cref="ClosureCodes.FactSourceUnknown"/> when it cannot be read: fail closed,
    /// <see cref="RunFactSourceRefusal"/>); (8) the plan's CreateTask intent that is the item's own
    /// (<see cref="ClosureCodes.IntentNotInPlan"/>); (9) ONE conditional write (<see cref="ClosureCodes.RowChanged"/> on a conflict, <see cref="ClosureCodes.NotPending"/>
    /// when it stopped being a held item meanwhile). The values written are the intent's own (<see cref="CreateTaskHandler.EffectOf"/>), never a
    /// body's: the interactive commit's run binding is respected, confirm acts on runs the engine recorded.</para>
    /// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: this service's close (the same checks and seams), the engine
    /// writer (<see cref="EngineEventWriter.ConfirmAsync"/> is its sibling of <see cref="EngineEventWriter.CloseAsync"/>), and
    /// <see cref="CreateTaskHandler"/> (the intent's columns). (2) Extension: the close cannot confirm (it writes an outcome and a status, not a
    /// Task's columns); this adds only the order and the answers over the existing pieces, in the one service that already holds the origin check,
    /// the right seam and the stored-plan read. (3) Cost of doing nothing: a Confirm-gated intent (ADR-041) is held forever and no Task ever exists
    /// for it (FR-28).</para>
    /// </remarks>
    internal async Task<ConfirmResult> ConfirmAsync(Guid itemId, TaskConfirmRequest? request, ClosureCaller caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentOutOfRangeException.ThrowIfEqual(caller.SystemUserId, Guid.Empty);

        try
        {
            return await ConfirmCoreAsync(itemId, request, caller, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-CONFIRM] Item {ItemId}: the confirmation faulted ({ExceptionType}); answered unavailable.", itemId, ex.GetType().Name);
            return ConfirmResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable, "The item could not be confirmed now. Try again.");
        }
    }

    private async Task<ConfirmResult> ConfirmCoreAsync(Guid itemId, TaskConfirmRequest? request, ClosureCaller caller, CancellationToken ct)
    {
        var confirmer = caller.SystemUserId;

        // (1) Shape. Nothing about a record is told here: the route filter has answered for the item already.
        if (itemId == Guid.Empty || request?.RightId is not { } rightId || rightId == Guid.Empty)
            return ConfirmResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.InvalidRequest, "The request needs the rightId of the item.");

        // (2) The item, app-only.
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(ConfirmColumns), TopCount = 1 };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, itemId);
        var item = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (item is null)
            return ConfirmResult.Refused(ClosureRefusal.NotFound);

        // (3) An engine row that names its source Action (never the person-editable regarding lookup, as the close).
        if (!EngineEventColumns.IsEngineStamped(item))
            return ConfirmResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.NotEngineTask, "Only an item the rules engine created can be confirmed here.");
        if (item.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id is not { } action || action == Guid.Empty)
            return ConfirmResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.NoSourceAction, "The item names no source Action.");

        // (3a) Task 409c (uac-r2 ruling a): the confirm files a Task under the Action, so the caller must hold Read and Write on it, asked as the close
        // asks it and before the origin check (#4436: that check tells whether the Action exists).
        if (!await CallerMayChangeActionAsync(caller, itemId, action, ct).ConfigureAwait(false))
        {
            _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: the caller may not change its source Action {ActionId}; nothing written.", itemId, action);
            return ConfirmResult.Refused(StatusCodes.Status403Forbidden, ClosureCodes.SourceActionNotWritable,
                "Confirming this item creates its Task under the Action it was raised by, and you cannot change that Action.");
        }

        // (4) The stamps are writer-only on BFF paths only (not field-secured): before anything acts on the source Action, re-derive its link from what a
        // person cannot set natively (uac-r2 409a K3): created by this application for nobody, an intent key that is a CreateTask intent of that Action.
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (await EngineTaskOrigin.RefusalAsync(_dataverse, item, action, app, ct).ConfigureAwait(false) is { } stampRefusal)
        {
            // Task 405h: the item is not verified, so nothing is confirmed.
            if (EngineTaskOrigin.Reasons.IsSeal(stampRefusal))
                return ConfirmResult.Refused(SealRefusal(itemId, stampRefusal, "confirm", "The item's rules marking could not be verified, so it cannot be confirmed here. Ask an administrator to check the item."));

            _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: its link to its source Action is not the engine's ({Reason}); nothing written.", itemId, stampRefusal);
            return ConfirmResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.StampMismatch,
                "The item's rules marking does not match the Action it names, so it cannot be confirmed here.");
        }

        // Task 405h: what the engine stamped is read from the verified row from here on.
        var own = EngineRowSeal.Verify(item, app).Verified!;

        // (5) The right (task 408b B1), as the close asks it, BEFORE any write.
        switch (await RightSource(item, action, rightId, app, ct).ConfigureAwait(false))
        {
            case ClosureRightCheck.Matches:
                break;
            case ClosureRightCheck.LinkMismatch:
                _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: its right and its source Action {ActionId}'s are not the same ({Code}); nothing written.",
                    itemId, action, ActionEvaluationCodes.RightLinkMismatch);
                return ConfirmResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.RightLinkMismatch,
                    "The item and the Action it was raised by do not agree on what they are about, so the item cannot be confirmed here.");
            case ClosureRightCheck.SourceActionUnproven:
                _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: its source Action {ActionId} names no source Action and is not verified ({Code}); nothing written.",
                    itemId, action, ClosureCodes.SourceActionUnproven);
                return ConfirmResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.SourceActionUnproven,
                    "The Action this item was raised by no longer names the Action it came from and could not be verified, so the item cannot be confirmed here. Ask an administrator to check that Action.");
            case ClosureRightCheck.RequestMismatch:
                _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: the confirmation names a right that is not the item's; nothing written.", itemId);
                return ConfirmResult.Refused(ClosureRefusal.NotFound);
            case ClosureRightCheck.NoTrustedRight:
                _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: it has no trusted right of its own; nothing written.", itemId);
                return ConfirmResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.RightUnavailable,
                    "The item cannot be confirmed here: it does not carry a right the server can trust.");
            default:
                _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: its right cannot be confirmed on the server; nothing written.", itemId);
                return ConfirmResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable,
                    "The item cannot be confirmed here: its right cannot be confirmed.");
        }

        // (6) The gate state: a confirmed item again is a no-op (design D2), so confirming twice makes nothing twice.
        var state = item.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value;
        if (state == (int)EngineConfirmationState.Confirmed)
            return ConfirmResult.Ok(new TaskConfirmResponse(itemId, nameof(EngineConfirmationState.Confirmed), Repeated: true));
        if (state != (int)EngineConfirmationState.Pending)
            return ConfirmResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.NotPending, "The item is not awaiting a confirmation.");
        if (item.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfidenceBand)?.Value != (int)EngineConfidenceBand.Yellow)
        {
            return ConfirmResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.NotConfirmable,
                "The item awaits a person's review, not a confirmation, so it cannot be confirmed here.");
        }

        // uac-r2 F2-1a: the writer's whole held-item test, here, before anyone is recorded (a value a person entered natively is never overwritten).
        if (!EngineTaskOrigin.IsHeldItem(item))
            return ConfirmResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.NotPending, "The item is not awaiting a confirmation.");

        // (7) The run's stored plan, believed only as the block close believes it.
        var (planState, plan, settingsVersion, factSource) = await ReadStoredPlanAsync(item, action, rightId, ct).ConfigureAwait(false);
        if (planState == BlockPlanState.Untrusted)
        {
            _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: the run holding its plan is not trusted; nothing written.", itemId);
            return ConfirmResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.PlanUntrusted,
                "The rules run that held the item cannot be trusted, so it cannot be confirmed here.");
        }

        if (plan is null)
        {
            _logger.LogInformation("[RULES-CONFIRM] Item {ItemId}: the run that held it did not store its plan; nothing written.", itemId);
            return ConfirmResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.PlanNotStored,
                "The rules run that held the item did not store its plan, so it cannot be confirmed here.");
        }

        // (7a) uac-r2 pre-master ruling (2026-12-13): a plan evaluated over the development-only synthetic portfolio is never confirmed into a Task. The
        // confirm reads no facts, so it asks the source the run recorded on the same trusted row; a source this build does not know fails closed.
        if (RunFactSourceRefusal(factSource) is { } sourceRefusal)
        {
            _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: the run that held it is refused by its fact source ({Code}); nothing written.", itemId, sourceRefusal.ErrorCode);
            return ConfirmResult.Refused(sourceRefusal);
        }

        // (8) The plan's own CreateTask intent for this item: its intent key, and the rule, member, block and group the row carries.
        var intent = plan.Intents.OfType<CreateTaskIntent>().FirstOrDefault(i =>
            string.Equals(i.IntentId, own.IntentKey, StringComparison.Ordinal)
            && string.Equals(i.Rule.RuleKey, own.RuleKey, StringComparison.Ordinal)
            && string.Equals(i.Rule.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), own.RuleVersion, StringComparison.Ordinal)
            && string.Equals(i.MemberKey, own.MemberKey, StringComparison.Ordinal)
            && string.Equals(i.BlockId, own.BlockId, StringComparison.Ordinal)
            && string.Equals(i.ClosureGroup, own.ClosureGroup, StringComparison.Ordinal)
            && EngineTaskOrigin.IsCreateTaskIntentOf(own.IntentKey, action, i.Rule.RuleKey, i.Rule.Version, i.MemberKey));
        if (intent is null)
        {
            _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: its run's stored plan holds no intent that is the item's own; nothing written.", itemId);
            return ConfirmResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.IntentNotInPlan,
                "The rules run's plan does not hold this item, so it cannot be confirmed here.");
        }

        // (8a) Task 421 K3: the assignee map the create would have applied, under the settings version THIS run recorded (never the one in force now).
        // A version that cannot be read leaves every slot blank with a code (421 K2); it never fails the confirmation and never guesses a map. Only a Task is
        // assigned, so nothing is read for a system Action.
        var effect = CreateTaskHandler.EffectOf(intent);
        var (assigneeSettings, assigneesUnavailable) = effect.IsTask
            ? await AssigneeSettingsOfRunAsync(itemId, settingsVersion, ct).ConfigureAwait(false)
            : (null, null);
        var assigneeRoles = assigneeSettings is null
            ? null
            : TaskAssigneeRoles.Effective(intent.TypeCode, intent.Rule.RuleKey, intent.Assignees, assigneeSettings);

        // (8b) WHO confirmed, where a person cannot write (binding for 406): a Completed run row of this application, naming the authenticated caller, the intent, the Task and the
        // intent's version and plan hash now. OPENED before the write (a confirmation with no record answers nobody) and COMPLETED only when the write is Written (uac-r2 F2-1b):
        // a refused or conflicted write leaves an InProgress row, which never answers.
        var opened = await _runs.BeginConfirmationAsync(action, rightId,
            new RunConfirmation(confirmer, intent.IntentId, itemId, intent.Rule.RuleKey, intent.Rule.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), PlanJson.Hash(plan)), ct).ConfigureAwait(false);

        // (9) One conditional write of the Task the intent describes, as the person (provenance), under the confirmation's run id.
        var confirm = new EngineEventConfirm(
            itemId,
            own.Stamp,
            action, effect, confirmer)
        {
            ExpectedRightId = rightId,
            AssigneeRoles = assigneeRoles,
            AssigneesUnavailable = assigneesUnavailable,
        };
        var written = await _writer.ConfirmAsync(new EngineRunRoute(EngineRunKind.Confirmation, ConfirmationRunId.For(itemId)), confirm, ct).ConfigureAwait(false);
        switch (written.Outcome)
        {
            case EngineEventWriteOutcome.Written:
                // uac-r2 ruling (421 K3-a): a Task confirmed with its slots unfilled is never silent: the answer carries the code, and the event is counted.
                var confirmed = new TaskConfirmResponse(itemId, nameof(EngineConfirmationState.Confirmed), Repeated: false, AssigneesNotFilled: written.AssigneesNotFilled);
                if (written.AssigneesNotFilled is { } notFilled)
                {
                    _logger.LogWarning(RulesClosureEvents.ConfirmAssigneesNotFilled,
                        "[RULES-CONFIRM] Item {ItemId} confirmed into its Task with its assignee slots NOT filled ({Code}).", itemId, notFilled);
                }

                try
                {
                    await _runs.CompleteConfirmationAsync(opened, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // uac-r2 pass 2 F1: the Task IS confirmed. Answering 503 would make the retry a Repeated no-op and the confirmer would stay unrecorded for good,
                    // silently; so answer Ok, leave the record InProgress (it never answers: fail closed), and say so loudly.
                    _logger.LogError("[RULES-CONFIRM] Item {ItemId}: confirmed, confirmer not recorded ({ExceptionType}).", itemId, ex.GetType().Name);
                    return ConfirmResult.Ok(confirmed);
                }

                _logger.LogInformation("[RULES-CONFIRM] Item {ItemId} confirmed into its Task.", itemId);
                return ConfirmResult.Ok(confirmed);
            case EngineEventWriteOutcome.NotFound:
                return ConfirmResult.Refused(ClosureRefusal.NotFound);
            case EngineEventWriteOutcome.Conflict:
            case EngineEventWriteOutcome.Refused when written.ReasonCode == EngineEventWriter.MatchKeyChangedCode:
                return ConfirmResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.RowChanged, "The item changed while it was confirmed. Try again.");
            case EngineEventWriteOutcome.Refused when written.ReasonCode == EngineEventWriter.NotHeldItemCode:
                return ConfirmResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.NotPending, "The item is no longer awaiting a confirmation. Try again.");
            default:
                _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: the confirmation was refused ({ReasonCode}); nothing written.", itemId, written.ReasonCode);
                return ConfirmResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.WriteRefused, "The item cannot be confirmed.", written.ReasonCode);
        }
    }

    /// <summary>
    /// Step (7a) of the confirm (uac-r2 pre-master ruling, 2026-12-13): null when the run recorded a real fact source (<see cref="FactSource.Fixture"/>
    /// or <see cref="FactSource.Ip"/>, by exact name); 422 <see cref="ClosureCodes.SyntheticFacts"/> for <see cref="FactSource.Synthetic"/>; and 422
    /// <see cref="ClosureCodes.FactSourceUnknown"/> for anything else (none recorded, another spelling, a number): fail closed.
    /// </summary>
    internal static ClosureRefusal? RunFactSourceRefusal(string? recordedSource) => recordedSource switch
    {
        nameof(FactSource.Fixture) or nameof(FactSource.Ip) => null,
        nameof(FactSource.Synthetic) => new ClosureRefusal(StatusCodes.Status422UnprocessableEntity, ClosureCodes.SyntheticFacts,
            "The rules run that held the item read synthetic facts, so it cannot be confirmed."),
        _ => new ClosureRefusal(StatusCodes.Status422UnprocessableEntity, ClosureCodes.FactSourceUnknown,
            "Where the rules run that held the item read its facts cannot be confirmed, so it cannot be confirmed here."),
    };

    /// <summary>Task 421 K3: the run recorded no settings version, so the assignee map it applied is unknown.</summary>
    internal const string AssigneeSettingsVersionMissing = "settings_version_missing";

    /// <summary>Task 421 K3: the run's settings version could not be read now, so the assignee map it applied is unknown.</summary>
    internal const string AssigneeSettingsUnreadable = "settings_unreadable";

    /// <summary>
    /// Task 421 K3 (binding hand-off to 409b): the Task assignee overrides of the settings version the run recorded
    /// (<see cref="RulesRunState.SettingsVersion"/>), read as the evaluation reads a redelivery's version (<see cref="DocketingRunSettingsLoader.LoadGatesForAsync"/>):
    /// the unversioned run has none. Otherwise null with a code: no recorded version, no settings service, or a version that cannot be read
    /// (logged; the confirmation goes on with every slot left blank, 421 K2). Cancellation propagates.
    /// </summary>
    private async Task<(TaskAssigneeSettings? Settings, string? Unavailable)> AssigneeSettingsOfRunAsync(Guid itemId, string? settingsVersion, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(settingsVersion))
        {
            _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: its run recorded no settings version; no assignee slot is filled ({Code}).", itemId, AssigneeSettingsVersionMissing);
            return (null, AssigneeSettingsVersionMissing);
        }

        if (string.Equals(settingsVersion, EvaluateActionJobHandler.UnversionedSettings, StringComparison.Ordinal))
            return (TaskAssigneeSettings.None, null);

        if (_services.GetService<DocketingRunSettingsLoader>() is not { } loader)
        {
            _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: no settings service to read version {SettingsVersion}; no assignee slot is filled ({Code}).",
                itemId, settingsVersion, AssigneeSettingsUnreadable);
            return (null, AssigneeSettingsUnreadable);
        }

        try
        {
            await loader.LoadGatesForAsync(settingsVersion, ct).ConfigureAwait(false);
            return (loader.Gates.Assignees, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CONFIRM] Item {ItemId}: settings version {SettingsVersion} could not be read ({ExceptionType}); no assignee slot is filled ({Code}).",
                itemId, settingsVersion, ex.GetType().Name, AssigneeSettingsUnreadable);
            return (null, AssigneeSettingsUnreadable);
        }
    }
}
