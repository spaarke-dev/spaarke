using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>What the look-up found for one member of a period.</summary>
/// <param name="ExistingId">The Task the period already has for this member, under another key; null when there is none.</param>
/// <param name="LookalikeId">A row that names the member and is not the engine's own Task for it; null when there is none.</param>
/// <param name="UnprovenId">
/// A Task of this right that this application created and that nobody can say is the period's: it is not verified (task 405h), or its source Action is empty.
/// No second one is created. Null when there is none, or when the period's Task was found.
/// </param>
/// <param name="OtherTypeId">
/// The engine's own Task of this right for the same rule and member, with another Task type (slice 2g): the rule's Task type was changed since it was made. No
/// second one is created. Null when there is none, or when the period's Task was found.
/// </param>
/// <param name="ToShow">
/// Task 405ag: the engine's own Tasks for the member that a person has to look at because of what their source Actions say now, whatever else was found. Null when
/// there is none.
/// </param>
/// <param name="Open">
/// Task 405ap: asked for a do-not-pay record, the period's open work, by id. When there is any that counts (<see cref="PeriodOpenRow.OfTheSlot"/>) it answers first, and no record
/// is made. An item that is held under the key of the plan's own open side is among it, open or closed. Null when there is none, and for every other Task.
/// </param>
/// <param name="OwnTask">
/// Task 405ap: asked for a do-not-pay record, whether a Task of the plan's own open side exists, in any state. An item that is still held, or that a person closed, is none.
/// </param>
/// <param name="OwnTaskOpen">Asked for a do-not-pay record: whether such a Task is open work (<see cref="EngineTaskRow.IsOpenWork"/>).</param>
/// <param name="Records">
/// Asked for a do-not-pay record: those the period has already, by id, under any key, the plan's own included; null when there is none. Each is a verified record of the right for the member, judged by
/// its state like every row of the member, of the plan's Task type or of its rule: a row that keeps the record's create from making a second one. Which decision it is of is asked beside
/// that (<see cref="PeriodRecord.DecidedOn"/>).
/// </param>
/// <param name="OwnCompleted">Asked for a do-not-pay record: the verified Tasks of the plan's own open side that are completed, by id; null when there is none.</param>
internal readonly record struct PeriodTaskLookup(
    Guid? ExistingId, Guid? LookalikeId, Guid? UnprovenId = null, Guid? OtherTypeId = null, IReadOnlyList<PeriodTaskToShow>? ToShow = null,
    IReadOnlyList<PeriodOpenRow>? Open = null, bool OwnTask = false, bool OwnTaskOpen = false, IReadOnlyList<PeriodRecord>? Records = null,
    IReadOnlyList<VerifiedEngineRow>? OwnCompleted = null)
{
    /// <summary>The first of <see cref="Records"/>.</summary>
    public Guid? RecordId => Records?[0].Own.EventId;

    /// <summary>The record the period has already beside other work of the period. It is the answer, and no create is tried: the record could be deleted in between.</summary>
    public Guid? RecordBesideWork => Open is not null || OwnTask ? RecordId : null;
}

/// <summary>A do-not-pay record that a renewal period has (task 405ap).</summary>
/// <param name="Own">The verified row.</param>
/// <param name="DecidedOn">The moment of the decision it is of, in UTC; null when the row doesn't say (<see cref="FieldProvenance.DecidedOnOf"/>).</param>
internal readonly record struct PeriodRecord(VerifiedEngineRow Own, DateTime? DecidedOn);

/// <summary>One row of a renewal period that may keep its do-not-pay record from being made: an open one, or a closed held item with the plan's own key (task 405ap).</summary>
/// <param name="Id">The row.</param>
/// <param name="Code">Why: <see cref="ExecutorCodes.HeldItemKeepsKey"/>, <see cref="ExecutorCodes.PeriodOpenSideKept"/>, <see cref="ExecutorCodes.PeriodTaskUnproven"/> or
/// <see cref="ExecutorCodes.PeriodTaskOtherType"/>.</param>
/// <param name="Own">The verified row; null for one that is not verified.</param>
/// <param name="Action">What its own source Action says now, for a verified row.</param>
/// <param name="OfTheSlot">Whether the row counts whatever the rules of now are: its rule is known to be one of the slot's, or the row is not verified. False: the content in force decides
/// (<c>PlanExecutor.FindForRecordAsync</c>).</param>
/// <param name="IsClosed">Whether it is a held item that a person closed.</param>
internal readonly record struct PeriodOpenRow(Guid Id, string Code, VerifiedEngineRow? Own, SourceActionRight Action, bool OfTheSlot, bool IsClosed = false)
{
    /// <summary>Whether it is an item that was held for a person, and not a Task.</summary>
    public bool IsHeldItem => Own is { } own && string.IsNullOrWhiteSpace(own.TypeCode);

    /// <summary>The code of the period's Tasks when this row is why neither side is made: an item with the plan's own key is open work of the period to them.</summary>
    public string IntentCode => Code == ExecutorCodes.HeldItemKeepsKey ? ExecutorCodes.PeriodOpenSideKept : Code;
}

/// <summary>A verified Task of the period and the code it is shown with (<see cref="ExecutorCodes.PeriodTaskActionMoved"/> or <see cref="ExecutorCodes.ActionWithoutRight"/>).</summary>
internal readonly record struct PeriodTaskToShow(VerifiedEngineRow Own, string Code);

/// <summary>One item of a renewal period that was held for a person and never confirmed (<see cref="RenewalPeriodTaskGuard.FindHeldAsync"/>).</summary>
/// <param name="Own">The verified row. Who wrote it last is not asked: its seal says that what the engine relies on is as the engine wrote it.</param>
/// <param name="Action">
/// What its own source Action says now. When that is another right than the item's (task 405ae; uac-r2, 2026-12-24), or no right any more (task 405ag), no evaluation of
/// the item's right plans it again and its confirmation is refused, so it is only shown.
/// </param>
internal readonly record struct HeldPeriodItem(VerifiedEngineRow Own, SourceActionRight Action = SourceActionRight.RowsRight)
{
    /// <summary>Whether its own source Action is about another right now.</summary>
    public bool ActionMoved => Action == SourceActionRight.AnotherRight;

    /// <summary>Whether its own source Action has no right any more.</summary>
    public bool ActionWithoutRight => Action == SourceActionRight.NoRight;

    /// <summary>Whether it still waits: its own status says so, whether or not the row is active. False: a person closed it without confirming it.</summary>
    public bool IsOpen => Own.Row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is { } status && EventStatusCode.IsOpenWork(status.Value);

    /// <summary>The run whose plan the item is of, as the row names it.</summary>
    public string? RunId => Own.Row.GetAttributeValue<string>(EngineEventColumns.RunId);

    /// <summary>Whether a person does it (the Manual gate's band), and not only confirms it.</summary>
    public bool IsToDo => Own.Row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfidenceBand)?.Value == (int)EngineConfidenceBand.Red;
}

/// <summary>
/// One Task per period member (spaarke-rules-engine-r1 task 405n, G1): before a renewal Task is created, the engine Task the right already has for the same
/// Task type and the same member (instruction, due, grace, do-not-pay), under any key: another Action's, or an older rule version's.
/// </summary>
/// <remarks>
/// <para><b>Open, closed, active or inactive.</b> All count: a completed or inactive Task is still the period's. There is no filter on state.</para>
/// <para><b>What counts</b> (uac-r2 K3; task 405h). A verified row (<see cref="EngineRowSeal.Verify"/>) of this right, Task type and member, whose intent key is
/// the CreateTask id of the member under its source Action (<see cref="EngineTaskRow.CreatingVersionOf(VerifiedEngineRow, Guid)"/>). The right is the one in the
/// row's seal, whatever its source Action names now (task 405ag; uac-r2, 2026-12-25).</para>
/// <para><b>With a mark, and without</b> (task 405ah, D6). A period that was planned after a closing of its right has a mark in its keys, and its Task from before
/// keeps its own key. A Task of the same part of the period under another mark, or under none, is the period's as long as it is open work, so there are never two
/// open ones. One that is finished is of the time before the closing and stands in nobody's way.</para>
/// <para><b>What its source Action says now</b> (task 405ag). About another right, or without a right: the row is still the period's Task, and it is among
/// <see cref="PeriodTaskLookup.ToShow"/> so that every run shows it. An Action that cannot be read is thrown, so it is retried and never taken for one of the two. A Task
/// whose Action is about this right answers before one whose Action is not.</para>
/// <para><b>A person looks</b> (uac-r2 2026-12-23; task 405h). A row this application created whose seal is missing or different, and that names the member or
/// whose intent key does, answers "cannot tell" (<see cref="PeriodTaskLookup.UnprovenId"/>), never "none" and never "exists". A Task whose source Action was
/// deleted is one of these, because its seal covers that link. Another read would say the same, so it is no retry. The read therefore takes every engine row
/// of this right, whatever Task type it names.</para>
/// <para><b>Another Task type</b> (uac-r2 2026-12-24, slice 2g). A verified Task that is the same rule's for the same member, and has another Task type than the
/// plan gives, is told apart (<see cref="PeriodTaskLookup.OtherTypeId"/>): a person looks, and no second Task is made. The rule key is part of it, so two rules of
/// one slot may use one member with two Task types, and each has its Task. A row without a Task type (a held item, a claim) is not a Task and does not count. The
/// period's Task under the plan's own type answers first.</para>
/// <para><b>A look-alike</b>, a row that names the member and that this application did not create for nobody, or whose intent key is not its source Action's,
/// suppresses nothing; its id goes on the outcome for the daily check to show.</para>
/// <para><b>Before a do-not-pay record</b> (task 405ap; uac-r2). Asked for a Task that is planned closed, the look-up also lists the period's open work, under any
/// key (<see cref="PeriodTaskLookup.Open"/>; <see cref="OpenCodeOf"/> says which rows): a closed Task never hides it, whatever the order of the ids. The read then also takes the rows with
/// the plan's own keys, whatever right they name: one that is not verified is shown to a person, and one that is verified for another right is that right's. A held item with the
/// key of the plan's own open side is listed also when a person closed it, because it keeps its key; its code says to delete it, unless its rule has a Task of its own
/// (<see cref="PeriodTaskLookup.OwnTask"/>). That code is decided here for every rule of the plan, so an item has one code in a run. The records the period has already are told beside all
/// that (<see cref="PeriodTaskLookup.Records"/>), from the same rows, each with the moment of the decision it is of.</para>
/// <para><b>In a check pass</b> (task 405ap; uac-r2, 2026-12-29) a Task with the key of the plan's own open side does not keep the record from being made once it is known to be closed: it is
/// verified, and its status is one this build knows and no open work. One whose status is another, or that is not verified, is listed as open work, whatever its state. Beside a closed Task a held
/// item with such a key has the code that says to delete it.</para>
/// <para><b>The one row left out.</b> For a create, the row with the plan's own key: the intent's own claim answers it, as before. For a held item, its own row and
/// no other, by its id (uac-r2 2026-12-24): an item keeps the key it was made with while it is planned again under another, so the row with the plan's key may be the
/// period's Task. A row with that key that is another held item or a claim has no Task type, and is not a Task here either.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the intent-key claim, and <c>EngineOpenBlockReader</c>. (2) Extension: the key
/// holds the Action and the rule version, so a claim cannot span them; the reader answers about open blocks, not a period's members. (3) Cost of doing
/// nothing: a new release, or the completion of a period's Task, would give the period a second Task.</para>
/// </remarks>
internal sealed class RenewalPeriodTaskGuard
{
    private readonly IGenericEntityService _entities;
    private readonly ILogger<RenewalPeriodTaskGuard> _logger;

    public RenewalPeriodTaskGuard(IGenericEntityService entities, ILogger<RenewalPeriodTaskGuard> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Looks the member up, now. A read that faults, or an answer that is not whole, is thrown.</summary>
    /// <param name="request">The run, whose right is read.</param>
    /// <param name="task">The Task whose member is looked up.</param>
    /// <param name="heldItem">The held item it is asked for, which is left out by its id; null for a create, which leaves the row with the Task's own key out.</param>
    /// <param name="ct">The caller's cancellation.</param>
    public async Task<PeriodTaskLookup> FindAsync(PlanExecutionRequest request, CreateTaskIntent task, Guid? heldItem, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(task);
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(EngineRowSeal.With(EngineEventColumns.ConfirmationState, EventStateColumns.StateCode, EventStateColumns.StatusCode)) };
        if (task.ClosedOutcome is not null)
            query.ColumnSet.AddColumn(EngineEventColumns.FieldProvenance);
        var ownKeys = task.ClosedOutcome is null ? null : TasksOfPeriod(request, task).Select(i => i.IntentId).ToHashSet(StringComparer.Ordinal);
        query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, request.RightId);
        if (ownKeys is not null)
        {
            query.Criteria.FilterOperator = LogicalOperator.Or;
            query.Criteria.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.In, [.. ownKeys]);
        }

        var answer = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The period's Tasks read answered no result.");
        if (answer.MoreRecords)
            throw new InvalidOperationException("The right has more engine rows than one read returns.");

        List<PeriodOpenRow>? open = null;
        // Of every rule of the plan: the keys of the period's open side, with the rule each is of.
        var openSide = ownKeys is null ? [] : OpenSideOfPeriod(request, task).DistinctBy(i => i.IntentId).ToDictionary(i => i.IntentId, i => i.Rule.RuleKey, StringComparer.Ordinal);
        var ofTheOpenSide = answer.Entities.Where(r => openSide.ContainsKey(r.GetAttributeValue<string>(EngineEventColumns.IntentKey) ?? string.Empty)).ToList();
        HashSet<string> rulesWithTask = new(StringComparer.Ordinal), rulesOfItems = rulesWithTask;
        HashSet<Guid> notTold = [];
        var ownTaskOpen = false;
        List<VerifiedEngineRow>? ownCompleted = null;
        if (ofTheOpenSide.Count > 0)
        {
            var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var tasks = ofTheOpenSide.Select(r => EngineRowSeal.Verify(r, me).Verified).OfType<VerifiedEngineRow>()
                .Where(own => own.RightId == request.RightId && !IsHeldItem(own)).ToList();
            rulesWithTask.UnionWith(tasks.Select(own => openSide[own.IntentKey!]));
            var ownTasks = tasks.Where(own => string.Equals(openSide[own.IntentKey!], task.Rule.RuleKey, StringComparison.Ordinal)).OrderBy(own => own.EventId).ToList();
            ownTaskOpen = ownTasks.Exists(own => EngineTaskRow.IsOpenWork(own.Row));
            if (ownTasks.Where(own => StatusOf(own.Row) == EventStatusCode.Completed).ToList() is { Count: > 0 } completed)
                ownCompleted = completed;
            if (request.CheckPeriod is not null)
            {
                rulesOfItems = tasks.Where(own => EngineTaskRow.IsOpenWork(own.Row)).Select(own => openSide[own.IntentKey!]).ToHashSet(StringComparer.Ordinal);
                notTold.UnionWith(ownTasks.Where(own => !EngineTaskRow.IsOpenWork(own.Row) && !IsKnownClosed(own.Row)).Select(own => own.EventId));
                notTold.UnionWith(ofTheOpenSide.Where(r => string.Equals(openSide[r.GetAttributeValue<string>(EngineEventColumns.IntentKey)], task.Rule.RuleKey, StringComparison.Ordinal)
                    && EngineRowSeal.Verify(r, me).Verified is null).Select(r => r.Id));
            }
        }

        List<PeriodRecord>? records = null;
        foreach (var row in answer.Entities.Where(r => ownKeys is not null && CycleMemberKeys.IsDoNotPayRecord(r.GetAttributeValue<string>(EngineEventColumns.MemberKey))).OrderBy(r => r.Id))
        {
            var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (EngineRowSeal.Verify(row, me).Verified is { } own && own.RightId == request.RightId && IsRecordOf(own, task, request.ActionEventId))
                (records ??= []).Add(new PeriodRecord(own, FieldProvenance.DecidedOnOf(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance))));
        }

        var ownTask = rulesWithTask.Contains(task.Rule.RuleKey);
        foreach (var row in answer.Entities.Where(r => ownKeys is not null && (IsOpen(r) || ofTheOpenSide.Contains(r))).OrderBy(r => r.Id))
        {
            var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var verdict = EngineRowSeal.Verify(row, me);
            var isOpen = IsOpen(row) || notTold.Contains(row.Id);
            if (verdict.Verified is { } own)
            {
                if (own.RightId != request.RightId)
                    continue;

                // A held item with the key of the open side; a closed one keeps its key too, and is asked about for its own rule only.
                var keyOf = IsHeldItem(own) && own.IntentKey is { } key ? openSide.GetValueOrDefault(key) : null;
                if (!isOpen && !string.Equals(keyOf, task.Rule.RuleKey, StringComparison.Ordinal))
                    continue;
                if ((keyOf is null ? OpenCodeOf(request, task, own) : rulesOfItems.Contains(keyOf) ? ExecutorCodes.PeriodOpenSideKept : ExecutorCodes.HeldItemKeepsKey) is { } code)
                    (open ??= []).Add(new PeriodOpenRow(row.Id, code, own, await RightOfSourceAsync(own, request, ct).ConfigureAwait(false),
                        PlanExecutor.SlotOf(request, task, RenewalTaskMember.AnyPeriodOf(task.MemberKey)!.Value).CoversRule(own.RuleKey), IsClosed: !isOpen));
            }
            else if (!isOpen)
            {
                continue;
            }
            else if (EngineTaskRow.IsAppCreated(row, me) && (verdict.IsSealReason || EngineRowSeal.HasSeal(row))
                     && (ownKeys!.Contains(row.GetAttributeValue<string>(EngineEventColumns.IntentKey) ?? string.Empty) || MayConcern(row, task, request.ActionEventId, PeriodParts)))
            {
                EngineRowSeal.LogRefused(_logger, row.Id, verdict.Reason, "period Task");
                (open ??= []).Add(new PeriodOpenRow(row.Id, ExecutorCodes.PeriodTaskUnproven, null, SourceActionRight.NotVerified, OfTheSlot: true));
            }
        }

        // Of the rows a do-not-pay record is asked for, one that only its key brought here is no row of this right, and the open ones have their answer.
        var others = answer.Entities.Where(r => heldItem is { } item
                ? r.Id != item
                : !string.Equals(r.GetAttributeValue<string>(EngineEventColumns.IntentKey), task.IntentId, StringComparison.Ordinal))
            .Where(r => ownKeys is null || (r.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight)?.Id == request.RightId && open?.Exists(o => o.Id == r.Id) != true))
            .OrderBy(r => r.Id).ToList();
        if (others.Count == 0)
            return new PeriodTaskLookup(null, null, Open: open, OwnTask: ownTask, OwnTaskOpen: ownTaskOpen, Records: records, OwnCompleted: ownCompleted);

        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        Guid? existing = null, existingElsewhere = null, lookalike = null, unproven = null, otherType = null;
        List<PeriodTaskToShow>? toShow = null;
        foreach (var row in others)
        {
            var verdict = EngineRowSeal.Verify(row, app);
            if (verdict.Verified is { } own)
            {
                if (own.RightId != request.RightId || !IsOfMember(own.MemberKey, row, task))
                    continue;

                if (!string.Equals(own.TypeCode, task.TypeCode, StringComparison.Ordinal))
                {
                    if (!string.IsNullOrWhiteSpace(own.TypeCode) && string.Equals(own.RuleKey, task.Rule.RuleKey, StringComparison.Ordinal)
                        && EngineTaskRow.CreatingVersionOf(own, own.SourceActionId ?? request.ActionEventId) is not null)
                    {
                        // Of the two, only "no right any more" is shown here: a moved Action's Task of another type keeps the answer of its type.
                        if (await RightOfSourceAsync(own, request, ct).ConfigureAwait(false) == SourceActionRight.NoRight)
                            (toShow ??= []).Add(new PeriodTaskToShow(own, ExecutorCodes.ActionWithoutRight));
                        otherType ??= row.Id;
                    }

                    continue;
                }

                if (EngineTaskRow.CreatingVersionOf(own, own.SourceActionId ?? request.ActionEventId) is not null)
                {
                    var now = await RightOfSourceAsync(own, request, ct).ConfigureAwait(false);
                    if (now is SourceActionRight.AnotherRight or SourceActionRight.NoRight)
                    {
                        existingElsewhere ??= row.Id;
                        (toShow ??= []).Add(new PeriodTaskToShow(own,
                            now == SourceActionRight.NoRight ? ExecutorCodes.ActionWithoutRight : ExecutorCodes.PeriodTaskActionMoved));
                    }
                    else
                    {
                        existing ??= row.Id;
                    }

                    continue;
                }

                if (own.SourceActionId is null)
                    unproven ??= row.Id;
                else
                    lookalike ??= row.Id;
                continue;
            }

            if ((existing ?? existingElsewhere) is not null)
                continue; // The period's Task was found: no other row is asked about.

            // Task 405h: a row this application created that is not verified is never the period's Task, and no second one is created beside it.
            if (EngineTaskRow.IsAppCreated(row, app) && (verdict.IsSealReason || EngineRowSeal.HasSeal(row)))
            {
                var concerns = MayConcern(row, task, request.ActionEventId);
                // Task 500b: a row with a docket candidate's own stamps, unchanged, is no engine row, and not a refused one.
                if (concerns || !CandidateRow.HasCandidateStamps(row, app))
                    EngineRowSeal.LogRefused(_logger, row.Id, verdict.Reason, concerns ? "period Task" : "period Task, a row of another member");
                if (concerns)
                    unproven ??= row.Id;
            }
            else if (Names(row, task))
            {
                lookalike ??= row.Id;
            }
        }

        return (existing ?? existingElsewhere) is { } found
            ? new PeriodTaskLookup(found, null, ToShow: toShow, Open: open, OwnTask: ownTask, OwnTaskOpen: ownTaskOpen, Records: records, OwnCompleted: ownCompleted)
            : new PeriodTaskLookup(null, lookalike, unproven, otherType, toShow, open, ownTask, ownTaskOpen, records, ownCompleted);
    }

    /// <summary>
    /// Task 405n (slice 2e): the held renewal Tasks of one period and slot, now, under any key: verified rows of the right whose rule is one of the
    /// slot's and whose member is a Task of the period, not confirmed. One that a person closed is among them (<see cref="HeldPeriodItem.IsOpen"/>), because it keeps its
    /// key, and so is one whose own Action is about another right now, or about none (<see cref="HeldPeriodItem.Action"/>). An item has no Task type yet, so <see cref="FindAsync"/> never takes one for the period's Task; and a row that is not verified is that look-up's to
    /// answer. A read that faults, or an answer that is not whole, is thrown.
    /// </summary>
    public async Task<IReadOnlyList<HeldPeriodItem>> FindHeldAsync(PlanExecutionRequest request, RenewalCheckPeriod period, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(period);
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(EngineEventColumns.RunId, EngineEventColumns.ConfirmationState, EngineEventColumns.ConfidenceBand,
                EventStateColumns.StatusCode)),
        };
        query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, request.RightId);
        var answer = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The period's held items read answered no result.");
        if (answer.MoreRecords)
            throw new InvalidOperationException("The right has more engine rows than one read returns.");

        var pending = answer.Entities.Where(r => r.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value == (int)EngineConfirmationState.Pending)
            .OrderBy(r => r.Id).ToList();
        if (pending.Count == 0)
            return [];

        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var found = new List<HeldPeriodItem>();
        foreach (var row in pending)
        {
            if (EngineRowSeal.Verify(row, app).Verified is { TypeCode: null } own && period.CoversRule(own.RuleKey) && period.CoversMember(own.MemberKey)
                && RenewalTaskMember.ClaimPeriodOf(own.MemberKey) is null)
            {
                found.Add(new HeldPeriodItem(own, await RightOfSourceAsync(own, request, ct).ConfigureAwait(false)));
            }
        }

        return found;
    }

    /// <summary>
    /// Task 405ap: the right's open Tasks of its renewal periods (instruction, due, grace), now, under any key and with their description: verified rows of the right that a CreateTask intent
    /// made, whatever their source Action says now. A do-not-pay record is none of them, also when a person reopened it, and neither is a held item or a row that is not verified. A read that
    /// faults, or an answer that is not whole, is thrown.
    /// </summary>
    /// <remarks>
    /// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="FindAsync"/> and <see cref="FindHeldAsync"/>. (2) Extension: the first answers about one member that is planned,
    /// the second about held items; neither gives the open Tasks of every period with their description. (3) Cost of doing nothing: an open Task that the plan does not make again would keep a
    /// description that is no longer right about its period's instruction.
    /// </remarks>
    public async Task<IReadOnlyList<VerifiedEngineRow>> FindOpenAsync(PlanExecutionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(EngineEventColumns.ConfirmationState, EventStateColumns.StateCode, EventStateColumns.StatusCode, PlanExecutor.DescriptionColumn)),
        };
        query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, request.RightId);
        var answer = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The right's open Tasks read answered no result.");
        if (answer.MoreRecords)
            throw new InvalidOperationException("The right has more engine rows than one read returns.");

        var open = answer.Entities.Where(EngineTaskRow.IsOpenWork).OrderBy(r => r.Id).ToList();
        if (open.Count == 0)
            return [];

        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        return open.Select(r => EngineRowSeal.Verify(r, app).Verified).OfType<VerifiedEngineRow>()
            .Where(own => RenewalTaskMember.TaskPeriodOf(own.MemberKey) is not null && own.SourceActionId is { } source && EngineTaskRow.IsCreateTaskRowOf(own, source)).ToList();
    }

    /// <summary>
    /// Task 405ap: whether the period has its do-not-pay record, in any state, for a pass whose plan may hold none. It is <see cref="FindAsync"/>'s answer, and no look-up of its own, for each
    /// rule of the slot. A rule whose record the plan holds is asked with it, so the answer is the one of its create, also about a record of a rule that is not in use any more
    /// (<see cref="PeriodTaskLookup.RecordId"/>). Without one the record's Task type is not known, and only a record of the slot's own rules counts: asked with a Task that names the rule and
    /// the record's member alone, without a key (so no row is left out) and without a Task type (so the record's own is "another one", <see cref="PeriodTaskLookup.OtherTypeId"/>, which the
    /// look-up gives for a verified Task of the right and that rule only). A read that faults, or an answer that is not whole, is thrown.
    /// </summary>
    public async Task<bool> HasRecordAsync(PlanExecutionRequest request, RenewalCheckPeriod period, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(period);
        foreach (var rule in period.RuleKeys)
        {
            var planned = request.Plan.Intents.OfType<CreateTaskIntent>().FirstOrDefault(i =>
                i.ClosedOutcome is not null && string.Equals(i.Rule.RuleKey, rule, StringComparison.Ordinal) && period.CoversMember(i.MemberKey));
            var record = planned ?? new CreateTaskIntent
            {
                IntentId = string.Empty,
                MemberKey = period.Period + "/" + CycleMemberKeys.DoNotPayPart,
                TypeCode = string.Empty,
                EventKind = PlanEventKind.Task,
                Gate = ContentGate.Auto,
                Trace = new DerivationTrace
                {
                    Rule = new PlanRuleReference { RuleKey = rule, Version = 1, ContentHash = string.Empty },
                    EffectiveDate = request.Plan.AsOf,
                    Steps = [],
                    Facts = [],
                    Authorities = [],
                },
            };
            if (await FindAsync(request, record, null, ct).ConfigureAwait(false) is { RecordId: not null } or { OtherTypeId: not null })
                return true;
        }

        return false;
    }

    /// <summary>The parts of a renewal period that are Tasks.</summary>
    private static readonly string[] PeriodParts = [CycleMemberKeys.InstructionPart, CycleMemberKeys.DuePart, CycleMemberKeys.GracePart, CycleMemberKeys.DoNotPayPart];

    /// <summary>The plan's Tasks of <paramref name="task"/>'s rule and period, itself among them.</summary>
    private static IEnumerable<CreateTaskIntent> TasksOfPeriod(PlanExecutionRequest request, CreateTaskIntent task) => request.Plan.Intents.OfType<CreateTaskIntent>().Where(i =>
        string.Equals(i.Rule.RuleKey, task.Rule.RuleKey, StringComparison.Ordinal) && PlanExecutor.SamePeriod(i.MemberKey, task.MemberKey));

    /// <summary>The plan's open side of <paramref name="record"/>'s period, for every rule that plans it (task 405ap).</summary>
    private static IEnumerable<PlanIntent> OpenSideOfPeriod(PlanExecutionRequest request, CreateTaskIntent record) => request.Plan.Intents.Where(i =>
        PlanExecutor.SideOf(i) == PlanAlternative.OpenTasks && PlanExecutor.SamePeriod(i.MemberKey, record.MemberKey));

    /// <summary>Whether a verified row is an item that was held for a person and never confirmed, open or closed, and not a Task.</summary>
    private static bool IsHeldItem(VerifiedEngineRow own) => string.IsNullOrWhiteSpace(own.TypeCode)
        && own.Row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value == (int)EngineConfirmationState.Pending;

    /// <summary>Whether a verified row of the right is the do-not-pay record that <paramref name="record"/>, the one the plan holds, would be a second one of.</summary>
    private static bool IsRecordOf(VerifiedEngineRow own, CreateTaskIntent record, Guid action) =>
        !string.IsNullOrWhiteSpace(own.TypeCode) && IsOfMember(own.MemberKey, own.Row, record) && EngineTaskRow.IsDoNotPayRecord(own, own.SourceActionId ?? action)
        && (string.Equals(own.TypeCode, record.TypeCode, StringComparison.Ordinal) || string.Equals(own.RuleKey, record.Rule.RuleKey, StringComparison.Ordinal));

    /// <summary>
    /// Whether a row is open before a do-not-pay record: open work, or an item that still waits for a person (uac-r2, 2026-12-28). The second condition alone says that
    /// an open held item counts.
    /// </summary>
    private static bool IsOpen(Entity row) => EngineTaskRow.IsOpenWork(row)
        || (row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value == (int)EngineConfirmationState.Pending
            && EventStatusCode.IsOpenWork(row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value ?? 0));

    /// <summary>Whether the status of a row is one this build knows and is no open work. A row whose status is not known, or that is inactive with the status of open work, is not told.</summary>
    private static bool IsKnownClosed(Entity row) => StatusOf(row) is { } status && EventStatusCode.IsDefined(status) && !EventStatusCode.IsOpenWork(status);

    private static int? StatusOf(Entity row) => row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value;

    /// <summary>
    /// The code with which a verified open row of the right may keep <paramref name="record"/>, the period's do-not-pay record, from being made; null: it does not (task 405ap).
    /// </summary>
    /// <remarks>
    /// The row counts when it is a Task, or an item still held, of this period, whatever part it is and whatever mark its key has, also when the plan holds no Task for it. One whose key is not
    /// the one of what it says it was made from has the code of a Task that is not proven. A Task of a plan's rule and part with another Task type has the code that says so. A
    /// do-not-pay record is no open work, also when a person reopened it. Whether the row's rule is one of the slot's is asked beside this.
    /// </remarks>
    private static string? OpenCodeOf(PlanExecutionRequest request, CreateTaskIntent record, VerifiedEngineRow own)
    {
        if (RenewalTaskMember.TaskPeriodOf(own.MemberKey) is not { } period || period != RenewalTaskMember.AnyPeriodOf(record.MemberKey))
            return null;
        if (string.IsNullOrWhiteSpace(own.TypeCode))
            return ExecutorCodes.PeriodOpenSideKept;
        if (EngineTaskRow.CreatingVersionOf(own, own.SourceActionId ?? request.ActionEventId) is null)
            return ExecutorCodes.PeriodTaskUnproven;
        return TasksOfPeriod(request, record).FirstOrDefault(i => RenewalTaskMember.IsSamePart(i.MemberKey, own.MemberKey)) is { } planned
               && string.Equals(planned.Rule.RuleKey, own.RuleKey, StringComparison.Ordinal) && !string.Equals(planned.TypeCode, own.TypeCode, StringComparison.Ordinal)
            ? ExecutorCodes.PeriodTaskOtherType
            : ExecutorCodes.PeriodOpenSideKept;
    }

    /// <summary>Whether an unverified row says it is <paramref name="task"/>'s: its Task type and its member.</summary>
    private static bool Names(Entity row, CreateTaskIntent task) =>
        string.Equals(row.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn), task.TypeCode, StringComparison.Ordinal)
        && IsOfMember(row.GetAttributeValue<string>(EngineEventColumns.MemberKey), row, task);

    /// <summary>
    /// Whether <paramref name="memberKey"/>, the one of <paramref name="row"/>, is <paramref name="task"/>'s: the same key, whatever the row's state is; or the same part of
    /// the same period under another mark, or none, when the row is open work (task 405ah, D6).
    /// </summary>
    private static bool IsOfMember(string? memberKey, Entity row, CreateTaskIntent task) =>
        string.Equals(memberKey, task.MemberKey, StringComparison.Ordinal)
        || (EngineTaskRow.IsOpenWork(row) && RenewalTaskMember.IsSamePart(memberKey, task.MemberKey));

    /// <summary>
    /// Whether an unverified row this application created may be <paramref name="task"/>'s, so that a person looks: it names the member, under any Task type, or
    /// its intent key is the member's under the Action it names or <paramref name="action"/>, the run's own; for open work also the key of the period without its mark
    /// (task 405ah). It never says that the row is the period's Task.
    /// </summary>
    private static bool MayConcern(Entity row, CreateTaskIntent task, Guid action)
    {
        if (IsOfMember(row.GetAttributeValue<string>(EngineEventColumns.MemberKey), row, task))
            return true;
        if (!int.TryParse(row.GetAttributeValue<string>(EngineEventColumns.RuleVersion), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            return false;
        Guid?[] actions = [row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id, action];
        IReadOnlyList<string> members = EngineTaskRow.IsOpenWork(row) ? RenewalTaskMember.BothForms(task.MemberKey) : [task.MemberKey];
        return actions.Any(a => a is { } id && members.Any(member => EngineTaskRow.CreatingVersionOf(row.GetAttributeValue<string>(EngineEventColumns.IntentKey), id,
            row.GetAttributeValue<string>(EngineEventColumns.RuleKey), version, member) is not null));
    }

    /// <summary>The same for any of <paramref name="parts"/> of <paramref name="task"/>'s period (task 405ap), and for a member key that names one of them under any mark.</summary>
    private static bool MayConcern(Entity row, CreateTaskIntent task, Guid action, string[] parts) =>
        (RenewalTaskMember.GuardedTaskPeriodOf(row.GetAttributeValue<string>(EngineEventColumns.MemberKey)) is { } named && named == RenewalTaskMember.AnyPeriodOf(task.MemberKey))
        || parts.Any(part => MayConcern(row, task with { MemberKey = PlanExecutor.PeriodOf(task.MemberKey) + "/" + part }, action));

    /// <summary>
    /// What the row's source Action says now of the right in the row's seal. The request's own Action is about it (the job checked it), and an Action that is gone
    /// says nothing against the row. A read that faults is thrown.
    /// </summary>
    private async Task<SourceActionRight> RightOfSourceAsync(VerifiedEngineRow row, PlanExecutionRequest request, CancellationToken ct)
    {
        if (row.SourceActionId is not { } source || source == request.ActionEventId || await EvaluateActionJobHandler.ReadActionAsync(_entities, source, ct).ConfigureAwait(false) is not { } action)
            return SourceActionRight.RowsRight;
        var own = await EvaluateActionJobHandler.ActionRightOfAsync(_entities, action.Row, ct).ConfigureAwait(false);
        if (own.SealReason is { } reason)
            EngineRowSeal.LogRefused(_logger, source, reason, "Action of a period Task");
        return SourceActionNow.Of(action.Row, own, request.RightId);
    }
}

/// <summary>What the source Action of an engine row says now of the right in the row's seal (task 405ag; uac-r2, 2026-12-25).</summary>
internal enum SourceActionRight
{
    /// <summary>It is about the row's right.</summary>
    RowsRight,

    /// <summary>It is about another right: it was moved.</summary>
    AnotherRight,

    /// <summary>It names no right: the right was deleted, or the value was emptied. The two look the same.</summary>
    NoRight,

    /// <summary>It names a right and is not verified as the engine's own, so nothing is said of a move.</summary>
    NotVerified,
}

/// <summary>
/// THE one place that says whether an Action that was read moved, or has no right any more, for the runs, the close and the confirmation alike (task 405ag). The Action is
/// one that was read; one that cannot be read or is gone is the reader's to answer. Pure.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EvaluateActionJobHandler.ActionRightOfAsync"/> and
/// <see cref="IpCreatingActionWriter.IsIpAction"/>, which this asks. (2) Extension: the first gives one right or one of several codes, and what a code means for a row is
/// asked in two places. (3) Cost of doing nothing: a run and a close could say two things about one Action.
/// </remarks>
internal static class SourceActionNow
{
    /// <summary>What <paramref name="action"/>, whose own right is <paramref name="right"/>, says of <paramref name="rowsRight"/>.</summary>
    /// <param name="action">The Action, read with the columns of <see cref="EngineRowSeal.ReadColumns"/>.</param>
    /// <param name="right">Its own right, or why it has none to trust.</param>
    /// <param name="rowsRight">The right in the seal of the row that was made from it.</param>
    internal static SourceActionRight Of(Entity action, EvaluateActionJobHandler.ActionRight right, Guid rowsRight)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(right);
        if (right.RightId is { } named)
            return named == rowsRight ? SourceActionRight.RowsRight : SourceActionRight.AnotherRight;

        // An engine Action whose right was emptied no longer matches its seal: that it names no right at all is what a person is told.
        return right.Code is EvaluateActionJobHandler.RightAbsentCode or EvaluateActionJobHandler.EngineRightMissingCode
               || (action.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight) is null
                   && action.GetAttributeValue<EntityReference>(EngineEventRegardingLock.RightColumn) is null)
            ? SourceActionRight.NoRight
            : SourceActionRight.NotVerified;
    }

    /// <summary>
    /// Whether <paramref name="action"/> is one of IP's own (<see cref="IpCreatingActionWriter.IsIpAction"/>); null: that cannot be told, because the application
    /// <paramref name="me"/> or the creator is not known. An id of another version is never IP's.
    /// </summary>
    internal static bool? IsIpAction(Entity action, Guid me)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (action.Id.Version != 8)
            return false;
        return me == Guid.Empty || action.GetAttributeValue<EntityReference>(IpCreatingActionWriter.CreatedByColumn) is null
            ? null
            : IpCreatingActionWriter.IsIpAction(action, me);
    }
}
