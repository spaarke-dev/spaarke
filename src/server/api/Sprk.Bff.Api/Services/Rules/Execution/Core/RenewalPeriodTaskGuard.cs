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
/// An engine Task about this right that names the member and whose source Action is empty: whether it is the period's cannot be told, so no second one is
/// created. Null when there is none, or when the period's Task was found.
/// </param>
internal readonly record struct PeriodTaskLookup(Guid? ExistingId, Guid? LookalikeId, Guid? UnprovenId = null);

/// <summary>
/// One Task per period member (spaarke-rules-engine-r1 task 405n, G1): before a renewal Task is created, the engine Task the right already has for the same
/// Task type and the same member (instruction, due, grace, do-not-pay), under any key: another Action's, or an older rule version's.
/// </summary>
/// <remarks>
/// <para><b>Open, closed, active or inactive.</b> All count: a completed or inactive Task is still the period's. There is no filter on state.</para>
/// <para><b>What counts</b> (uac-r2 K3). A row this application created for nobody, about this right (<see cref="EngineEventColumns.ReadEngineRight"/>), whose
/// intent key is the CreateTask id of THIS member under the row's own source Action (<see cref="EngineTaskRow.CreatingVersionOf(string, Guid, string, int, string)"/>):
/// the key decides the member, never the member column alone. When its source Action can still be read, that Action must be about the same right.</para>
/// <para><b>An empty source Action</b> (uac-r2 2026-12-23; the Action was deleted, or the field was edited). The key may still prove the member under the
/// Action this run was started from: then the Task exists. If it does not, a row that names the member answers "cannot tell"
/// (<see cref="PeriodTaskLookup.UnprovenId"/>), never "none". Another read would say the same, so it is no retry.</para>
/// <para><b>A look-alike</b>, a row that names the member and does not count, suppresses nothing; its id goes on the outcome for the daily check to show.</para>
/// <para><b>The same key</b> is not this look-up's: the intent's own claim answers it, as before.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the intent-key claim, and <c>EngineOpenBlockReader</c>. (2) Extension: the key
/// holds the Action and the rule version, so a claim cannot span them; the reader answers about open blocks, not a period's members. (3) Cost of doing
/// nothing: a new release, or the completion of a period's Task, would give the period a second Task.</para>
/// </remarks>
internal sealed class RenewalPeriodTaskGuard
{
    private readonly IGenericEntityService _entities;

    public RenewalPeriodTaskGuard(IGenericEntityService entities) => _entities = entities ?? throw new ArgumentNullException(nameof(entities));

    /// <summary>Looks the member up, now. A read that faults, or an answer that is not whole, is thrown.</summary>
    public async Task<PeriodTaskLookup> FindAsync(PlanExecutionRequest request, CreateTaskIntent task, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(task);
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet([.. EngineEventColumns.EngineRightReadColumns, EngineEventColumns.IntentKey, EngineEventColumns.MemberKey, EngineEventColumns.SourceAction]),
        };
        query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, request.RightId);
        query.Criteria.AddCondition(CreateTaskHandler.TypeCodeColumn, ConditionOperator.Equal, task.TypeCode);
        var answer = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The period's Tasks read answered no result.");
        if (answer.MoreRecords)
            throw new InvalidOperationException("The right has more Tasks of one type than one read returns.");

        var others = answer.Entities.Where(r => !string.Equals(r.GetAttributeValue<string>(EngineEventColumns.IntentKey), task.IntentId, StringComparison.Ordinal))
            .OrderBy(r => r.Id).ToList();
        if (others.Count == 0)
            return default;

        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        Guid? lookalike = null, unproven = null;
        foreach (var row in others)
        {
            var trusted = EngineRowSeal.Verify(row, app).Verified?.RightId == request.RightId;
            if (trusted && Binds(row, SourceOf(row) ?? request.ActionEventId, task.MemberKey)
                && await SourceIsAboutAsync(row, request, ct).ConfigureAwait(false))
            {
                return new PeriodTaskLookup(row.Id, null);
            }

            if (!string.Equals(row.GetAttributeValue<string>(EngineEventColumns.MemberKey), task.MemberKey, StringComparison.Ordinal))
                continue;
            if (trusted && SourceOf(row) is null)
                unproven ??= row.Id;
            else
                lookalike ??= row.Id;
        }

        return new PeriodTaskLookup(null, lookalike, unproven);
    }

    /// <summary>The row's source Action; null when the link is empty.</summary>
    private static Guid? SourceOf(Entity row) =>
        row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction) is { } source && source.Id != Guid.Empty ? source.Id : null;

    /// <summary>Whether the row's intent key is the CreateTask id of <paramref name="memberKey"/> under <paramref name="action"/>.</summary>
    private static bool Binds(Entity row, Guid action, string memberKey) =>
        action != Guid.Empty
        && int.TryParse(row.GetAttributeValue<string>(EngineEventColumns.RuleVersion), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
        && EngineTaskRow.CreatingVersionOf(row.GetAttributeValue<string>(EngineEventColumns.IntentKey), action,
            row.GetAttributeValue<string>(EngineEventColumns.RuleKey), version, memberKey) is not null;

    /// <summary>
    /// Whether the row's source Action is about the right the row names. The request's own Action is (the job checked it), and an Action that is gone says
    /// nothing against the row.
    /// </summary>
    private async Task<bool> SourceIsAboutAsync(Entity row, PlanExecutionRequest request, CancellationToken ct)
    {
        if (SourceOf(row) is not { } source || source == request.ActionEventId || await EvaluateActionJobHandler.ReadActionAsync(_entities, source, ct).ConfigureAwait(false) is not { } action)
            return true;
        return (await EvaluateActionJobHandler.ActionRightOfAsync(_entities, action.Row, ct).ConfigureAwait(false)).RightId is not { } right || right == request.RightId;
    }
}
