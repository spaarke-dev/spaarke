using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>A workflow run to start over documents.</summary>
/// <param name="WorkflowKey">The workflow (<see cref="DurableWorkflowDefinition.Key"/>).</param>
/// <param name="StartedBy">The <c>systemuser</c> who starts it, from the server's own resolution of the caller.</param>
/// <param name="DocumentIds">Every document the run covers: 1 to <see cref="DurableRunState.MaxDocuments"/>, none twice.</param>
/// <param name="IdempotencyKey">The caller's own key: the same person's same key names the same run. Never stored.</param>
/// <param name="CorrelationId">End-to-end correlation id.</param>
public sealed record DurableDocumentRunStart(
    string WorkflowKey, Guid StartedBy, IReadOnlyList<Guid> DocumentIds, string IdempotencyKey, string CorrelationId);

/// <summary>
/// The rows of the workflow runs (<c>sprk_processingjob</c>, job type 7, harness key <c>wf:{key}</c>): the runner core's row store over
/// <see cref="DurableRunState"/>, and the one create of a run over documents.
/// </summary>
/// <remarks>
/// <para><b>Owner.</b> A run over documents is always owned by the Secure Record owner team. The ownership resolver is asked over all its
/// documents first; when it refuses or cannot be asked, nothing is written. The team it answers is not used.</para>
/// <para><b>Columns.</b> The documents and the starter are in the run's state only. The row names no document, no service request and no
/// person, and holds no result or payload.</para>
/// <para>§11: <i>Existing</i> - <see cref="DurableRunRowStore{TState}.TryCreateRunAsync"/> owns a run from the one record it is filed under, a
/// service request. <i>Extension</i> - its parents are lookups of the row, and a run over documents has none. <i>Cost of doing nothing</i> -
/// no run over documents can be started.</para>
/// </remarks>
public class DurableRunStore : DurableRunRowStore<DurableRunState>
{
    /// <summary>The lookup of a run that is filed under a service request; empty on every workflow run. Read, so such a row is told apart.</summary>
    internal const string RequestColumn = "sprk_servicerequest";

    private readonly IGenericEntityService _entities;

    public DurableRunStore(IGenericEntityService entities, TimeProvider time)
        : base(entities, time, DurableRunState.Codec, [RequestColumn])
    {
        _entities = entities;
    }

    /// <summary>The run that <paramref name="start"/> names: its workflow, its starter and the starter's own key.</summary>
    public static Guid RunIdFor(DurableDocumentRunStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentException.ThrowIfNullOrWhiteSpace(start.IdempotencyKey);
        return DurableRunIds.For(start.WorkflowKey, $"{start.StartedBy:N}|{start.IdempotencyKey}");
    }

    /// <summary>
    /// Creates the run row, Pending, or says why not. Idempotent on <see cref="RunIdFor"/>: a row that is there already is reported, never
    /// written. In this order, each step only after the one before it: the start is valid; the documents are accepted; the owner team is
    /// one; the create.
    /// </summary>
    /// <returns>
    /// <see cref="DurableRunCreateOutcome.OwnerRefused"/> with <see cref="DurableRunCodes.StartInvalid"/>,
    /// <see cref="DurableRunCodes.DocumentsNotAccepted"/> or <see cref="DurableRunCodes.OwnerUnavailable"/>: nothing was written.
    /// </returns>
    public virtual async Task<DurableRunCreation> TryCreateDocumentRunAsync(
        DurableDocumentRunStart start, IRecordOwnershipResolver ownership, IConfiguration configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(configuration);
        if (start.StartedBy == Guid.Empty || !DurableRunState.AreAccepted(start.DocumentIds)
            || !RunArgumentNames.IsWellFormed(start.WorkflowKey) || string.IsNullOrWhiteSpace(start.IdempotencyKey))
        {
            return Refused(DurableRunCodes.StartInvalid);
        }

        if (!await AreDocumentsAcceptedAsync(start.DocumentIds, ownership, ct).ConfigureAwait(false))
        {
            return Refused(DurableRunCodes.DocumentsNotAccepted);
        }

        var runId = RunIdFor(start);
        var state = new DurableRunState(runId, start.StartedBy, start.DocumentIds);
        try
        {
            return await OpenDocumentRunRowAsync(runId, state, start, ProcessingJobType.IntakeRun, configuration, ct).ConfigureAwait(false)
                ? new(DurableRunCreateOutcome.Created)
                : Refused(DurableRunCodes.OwnerUnavailable);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (await ExistingRunAsync(runId, row => IsSameRun(row, start), ct).ConfigureAwait(false) is { } existing)
            {
                return existing;
            }

            throw;
        }
    }

    private static DurableRunCreation Refused(string code) => new(DurableRunCreateOutcome.OwnerRefused, code);

    /// <summary>Whether the ownership resolver answers an owner for a row filed under every one of <paramref name="documentIds"/>.</summary>
    private static async Task<bool> AreDocumentsAcceptedAsync(
        IReadOnlyList<Guid> documentIds, IRecordOwnershipResolver ownership, CancellationToken ct)
    {
        try
        {
            var parents = documentIds.Select(id => (RecordOwnershipParent?)new RecordOwnershipParent(RunOnBehalfOfResolver.DocumentEntity, id));
            return (await ownership.ResolveOwnerAsync(RecordOwnershipContext.ForParents(parents), ct).ConfigureAwait(false)).IsOwned;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>The run's row, owned by the Secure Record owner team. False, and nothing written, when there is not exactly one such team.</summary>
    private async Task<bool> OpenDocumentRunRowAsync(
        Guid runId, DurableRunState state, DurableDocumentRunStart start, ProcessingJobType jobType, IConfiguration configuration, CancellationToken ct)
    {
        var (teamId, _) = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync(_entities, configuration, ct).ConfigureAwait(false);
        if (teamId is not { } ownerTeamId || ownerTeamId == Guid.Empty)
            return false;

        var harnessKey = DurableRunIds.HarnessKeyFor(start.WorkflowKey);
        var row = new Entity(RunEntity, runId)
        {
            [RunJobType] = new OptionSetValue((int)jobType),
            ["ownerid"] = new EntityReference("team", ownerTeamId),
            [RunName] = $"{harnessKey} {runId:D}",
            [RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Pending),
            [RunCorrelation] = start.CorrelationId,
            [RunIdempotencyKey] = runId.ToString("N"),
            [RunHarnessKey] = harnessKey,
            [RunState] = DurableRunState.Codec.Serialize(state, runId),
        };

        // a row of the application's own store, created before the work it records
        await _entities.CreateAsync(row, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>The row is the run <paramref name="start"/> means: its workflow, its starter and its whole document list.</summary>
    private static bool IsSameRun(DurableRunRow<DurableRunState> row, DurableDocumentRunStart start) =>
        row.JobType == DurableRunJobType
        && row.Parent(RequestColumn) is null
        && row.HarnessKey == DurableRunIds.HarnessKeyFor(start.WorkflowKey)
        && !row.State.IsUnreadable
        && row.State.StartedBy == start.StartedBy
        && row.State.DocumentIds.SequenceEqual(start.DocumentIds);
}
