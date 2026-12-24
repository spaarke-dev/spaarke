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
internal readonly record struct PeriodTaskLookup(Guid? ExistingId, Guid? LookalikeId, Guid? UnprovenId = null);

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
/// <para><b>A look-alike</b>, a row that names the member and that this application did not create for nobody, or that is about another right's Action,
/// suppresses nothing; its id goes on the outcome for the daily check to show.</para>
/// <para><b>The same key</b> is not this look-up's: the intent's own claim answers it, as before.</para>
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
    public async Task<PeriodTaskLookup> FindAsync(PlanExecutionRequest request, CreateTaskIntent task, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(task);
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(EngineRowSeal.ReadColumns) };
        query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, request.RightId);
        var answer = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The period's Tasks read answered no result.");
        if (answer.MoreRecords)
            throw new InvalidOperationException("The right has more engine rows than one read returns.");

        var others = answer.Entities.Where(r => !string.Equals(r.GetAttributeValue<string>(EngineEventColumns.IntentKey), task.IntentId, StringComparison.Ordinal))
            .OrderBy(r => r.Id).ToList();
        if (others.Count == 0)
            return default;

        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        Guid? lookalike = null, unproven = null;
        foreach (var row in others)
        {
            var verdict = EngineRowSeal.Verify(row, app);
            if (verdict.Verified is { } own)
            {
                if (own.RightId != request.RightId || !string.Equals(own.TypeCode, task.TypeCode, StringComparison.Ordinal)
                    || !string.Equals(own.MemberKey, task.MemberKey, StringComparison.Ordinal))
                {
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

        return new PeriodTaskLookup(null, lookalike, unproven);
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
        return (await EvaluateActionJobHandler.ActionRightOfAsync(_entities, action.Row, ct).ConfigureAwait(false)).RightId is not { } right || right == request.RightId;
    }
}
