using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Signals;

/// <summary>
/// spaarke-intake-pipeline-r1 task 025: an <see cref="IWorkItemClaimHandler"/> at the module boundary, for the readers of THE claim fact
/// (the worklist row's <c>claim</c>, the decision plan's <c>prerequisites</c>). It answers <see cref="DescribeAsync"/> from
/// <see cref="Claims"/> (null: the describe faulted) and records each call. The real intake handler, its read and its claim chain are
/// pinned by <c>IntakeWorkItemClaimHandlerTests</c> and <c>SignalClaimContractTests</c>. <see cref="ClaimAsync"/> is never called by a
/// reader: it fails the test.
/// </summary>
/// <remarks>Global namespace, like <c>ReadableDocumentsUserClient</c>.</remarks>
public sealed class ScriptedWorkItemClaimHandler(string coreTable) : IWorkItemClaimHandler
{
    public string CoreTable { get; } = coreTable;

    /// <summary>The claim state per core record id; null makes every describe answer null (a fault).</summary>
    public Dictionary<Guid, WorklistClaim>? Claims { get; set; } = new();

    /// <summary>Each describe call's ids, in order.</summary>
    public List<IReadOnlyCollection<Guid>> Asked { get; } = new();

    public Task<IReadOnlyDictionary<Guid, WorklistClaim>?> DescribeAsync(
        IDataverseUserClient caller, IReadOnlyCollection<Guid> coreIds, CancellationToken ct)
    {
        Asked.Add(coreIds.ToArray());
        return Task.FromResult<IReadOnlyDictionary<Guid, WorklistClaim>?>(
            Claims is null ? null : Claims.Where(kv => coreIds.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));
    }

    /// <summary>Task 015b: what <see cref="ReadRefusedEditsAsync"/> answers (default: nothing to show).</summary>
    public WorkItemRefusedEditsRead RefusedEdits { get; set; } = WorkItemRefusedEditsRead.None;

    /// <summary>#4478: whether items of this handler's kind can have such edits (default: they can, as the intake handler's).</summary>
    public bool CanHaveRefusedEdits { get; set; } = true;

    /// <summary>Each refused-edits read's core id, in order.</summary>
    public List<Guid> RefusedAsked { get; } = new();

    public Task<WorkItemRefusedEditsRead> ReadRefusedEditsAsync(Guid coreId, CancellationToken ct)
    {
        RefusedAsked.Add(coreId);
        return Task.FromResult(RefusedEdits);
    }

    public Task<WorkItemClaimResult> ClaimAsync(HttpContext http, Guid coreId, CancellationToken ct) =>
        throw new InvalidOperationException("A reader of the claim fact never claims.");
}
