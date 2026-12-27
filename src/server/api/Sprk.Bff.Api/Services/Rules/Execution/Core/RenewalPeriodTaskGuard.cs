using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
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
/// <param name="ToShow">
/// Task 405ag: the engine's own Tasks for the member that a person has to look at because of what their source Actions say now, whatever else was found. Null when
/// there is none.
/// </param>
internal readonly record struct PeriodTaskLookup(
    Guid? ExistingId, Guid? LookalikeId, Guid? UnprovenId = null, Guid? OtherTypeId = null, IReadOnlyList<PeriodTaskToShow>? ToShow = null);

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
            ? new PeriodTaskLookup(found, null, ToShow: toShow)
            : new PeriodTaskLookup(null, lookalike, unproven, otherType, toShow);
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
