using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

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
internal readonly record struct PeriodTaskLookup(Guid? ExistingId, Guid? LookalikeId, Guid? UnprovenId = null, Guid? OtherTypeId = null);

/// <summary>One item of a renewal period that was held for a person and never confirmed (<see cref="RenewalPeriodTaskGuard.FindHeldAsync"/>).</summary>
/// <param name="Own">The verified row. Who wrote it last is not asked: its seal says that what the engine relies on is as the engine wrote it.</param>
/// <param name="ActionMoved">
/// Whether its own source Action, read now, is about another right than the item (task 405ae; uac-r2, 2026-12-24). No evaluation of the item's right plans it again and
/// its confirmation is refused, so it is only shown.
/// </param>
internal readonly record struct HeldPeriodItem(VerifiedEngineRow Own, bool ActionMoved = false)
{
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
/// the CreateTask id of the member under its source Action (<see cref="EngineTaskRow.CreatingVersionOf(VerifiedEngineRow, Guid)"/>). When its source Action can
/// still be read, that Action must be about the same right.</para>
/// <para><b>A person looks</b> (uac-r2 2026-12-23; task 405h). A row this application created whose seal is missing or different, and that names the member or
/// whose intent key does, answers "cannot tell" (<see cref="PeriodTaskLookup.UnprovenId"/>), never "none" and never "exists". A Task whose source Action was
/// deleted is one of these, because its seal covers that link. Another read would say the same, so it is no retry. The read therefore takes every engine row
/// of this right, whatever Task type it names.</para>
/// <para><b>Another Task type</b> (uac-r2 2026-12-24, slice 2g). A verified Task that is the same rule's for the same member, and has another Task type than the
/// plan gives, is told apart (<see cref="PeriodTaskLookup.OtherTypeId"/>): a person looks, and no second Task is made. The rule key is part of it, so two rules of
/// one slot may use one member with two Task types, and each has its Task. A row without a Task type (a held item, a claim) is not a Task and does not count. The
/// period's Task under the plan's own type answers first.</para>
/// <para><b>A look-alike</b>, a row that names the member and that this application did not create for nobody, or that is about another right's Action,
/// suppresses nothing; its id goes on the outcome for the daily check to show.</para>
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
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(EngineRowSeal.ReadColumns) };
        query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, request.RightId);
        var answer = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The period's Tasks read answered no result.");
        if (answer.MoreRecords)
            throw new InvalidOperationException("The right has more engine rows than one read returns.");

        var others = answer.Entities.Where(r => heldItem is { } item
                ? r.Id != item
                : !string.Equals(r.GetAttributeValue<string>(EngineEventColumns.IntentKey), task.IntentId, StringComparison.Ordinal))
            .OrderBy(r => r.Id).ToList();
        if (others.Count == 0)
            return default;

        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        Guid? lookalike = null, unproven = null, otherType = null;
        foreach (var row in others)
        {
            var verdict = EngineRowSeal.Verify(row, app);
            if (verdict.Verified is { } own)
            {
                if (own.RightId != request.RightId || !string.Equals(own.MemberKey, task.MemberKey, StringComparison.Ordinal))
                    continue;

                if (!string.Equals(own.TypeCode, task.TypeCode, StringComparison.Ordinal))
                {
                    if (otherType is null && !string.IsNullOrWhiteSpace(own.TypeCode) && string.Equals(own.RuleKey, task.Rule.RuleKey, StringComparison.Ordinal)
                        && EngineTaskRow.CreatingVersionOf(own, own.SourceActionId ?? request.ActionEventId) is not null
                        && await SourceIsAboutAsync(own, request, ct).ConfigureAwait(false))
                    {
                        otherType = row.Id;
                    }

                    continue;
                }

                if (EngineTaskRow.CreatingVersionOf(own, own.SourceActionId ?? request.ActionEventId) is not null
                    && await SourceIsAboutAsync(own, request, ct).ConfigureAwait(false))
                {
                    return new PeriodTaskLookup(row.Id, null);
                }

                if (own.SourceActionId is null)
                    unproven ??= row.Id;
                else
                    lookalike ??= row.Id;
                continue;
            }

            // Task 405h: a row this application created that is not verified is never the period's Task, and no second one is created beside it.
            if (EngineTaskRow.IsAppCreated(row, app) && (verdict.IsSealReason || EngineRowSeal.HasSeal(row)))
            {
                var concerns = MayConcern(row, task, request.ActionEventId);
                EngineRowSeal.LogRefused(_logger, row.Id, verdict.Reason, concerns ? "period Task" : "period Task, a row of another member");
                if (concerns)
                    unproven ??= row.Id;
            }
            else if (Names(row, task))
            {
                lookalike ??= row.Id;
            }
        }

        return new PeriodTaskLookup(null, lookalike, unproven, otherType);
    }

    /// <summary>
    /// Task 405n (slice 2e): the held renewal Tasks of one period and slot, now, under any key: verified rows of the right whose rule is one of the
    /// slot's and whose member is a Task of the period, not confirmed. One that a person closed is among them (<see cref="HeldPeriodItem.IsOpen"/>), because it keeps its
    /// key, and so is one whose own Action is about another right now (<see cref="HeldPeriodItem.ActionMoved"/>). An item has no Task type yet, so <see cref="FindAsync"/> never takes one for the period's Task; and a row that is not verified is that look-up's to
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
                found.Add(new HeldPeriodItem(own, ActionMoved: !await SourceIsAboutAsync(own, request, ct).ConfigureAwait(false)));
            }
        }

        return found;
    }

    /// <summary>Whether an unverified row says it is <paramref name="task"/>'s: its Task type and its member.</summary>
    private static bool Names(Entity row, CreateTaskIntent task) =>
        string.Equals(row.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn), task.TypeCode, StringComparison.Ordinal)
        && string.Equals(row.GetAttributeValue<string>(EngineEventColumns.MemberKey), task.MemberKey, StringComparison.Ordinal);

    /// <summary>
    /// Whether an unverified row this application created may be <paramref name="task"/>'s, so that a person looks: it names the member, under any Task type, or
    /// its intent key is the member's under the Action it names or <paramref name="action"/>, the run's own. It never says that the row is the period's Task.
    /// </summary>
    private static bool MayConcern(Entity row, CreateTaskIntent task, Guid action)
    {
        if (string.Equals(row.GetAttributeValue<string>(EngineEventColumns.MemberKey), task.MemberKey, StringComparison.Ordinal))
            return true;
        if (!int.TryParse(row.GetAttributeValue<string>(EngineEventColumns.RuleVersion), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            return false;
        Guid?[] actions = [row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id, action];
        return actions.Any(a => a is { } id && EngineTaskRow.CreatingVersionOf(row.GetAttributeValue<string>(EngineEventColumns.IntentKey), id,
            row.GetAttributeValue<string>(EngineEventColumns.RuleKey), version, task.MemberKey) is not null);
    }

    /// <summary>
    /// Whether the row's source Action is about the right the row names. The request's own Action is (the job checked it), and an Action that is gone says
    /// nothing against the row.
    /// </summary>
    private async Task<bool> SourceIsAboutAsync(VerifiedEngineRow row, PlanExecutionRequest request, CancellationToken ct)
    {
        if (row.SourceActionId is not { } source || source == request.ActionEventId || await EvaluateActionJobHandler.ReadActionAsync(_entities, source, ct).ConfigureAwait(false) is not { } action)
            return true;
        var own = await EvaluateActionJobHandler.ActionRightOfAsync(_entities, action.Row, ct).ConfigureAwait(false);
        if (own.SealReason is { } reason)
            EngineRowSeal.LogRefused(_logger, source, reason, "Action of a period Task");
        return own.RightId is not { } right || right == request.RightId;
    }
}
