using System.Security.Claims;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>
/// Who had a part in an import batch, and whether a caller may read it: one definition for the batch's approval, the confirmation of its
/// matches and its reports (spaarke-data-onboarding-r1 tasks 036c, 034 and 042).
/// </summary>
internal static class ImportBatchPeople
{
    /// <summary>The most stage runs whose persons are read.</summary>
    internal const int MaxStageRuns = 500;

    /// <summary>
    /// The <c>sprk_createdbyperson</c> of every stage run of the batch (job type 8), null for a run that names nobody; null for the whole
    /// list when there are more than <see cref="MaxStageRuns"/> (the check could not be complete). A batch signal claim
    /// (<see cref="ImportBatchStageRuns.IsSignalClaim"/>) is a job type 8 row of the batch but not a stage run: it names nobody, so counting
    /// it would make the check fail on a batch whose runs all name a person, and would spend the <see cref="MaxStageRuns"/> allowance.
    /// </summary>
    internal static async Task<IReadOnlyList<Guid?>?> StageRunPersonsAsync(IGenericEntityService entities, Guid batchId, CancellationToken ct)
    {
        var query = new QueryExpression(ImportBatchStageRuns.RunEntity)
        {
            ColumnSet = new ColumnSet(RecordCreatorPerson.Column, ImportBatchStageRuns.IdempotencyKeyColumn),
            TopCount = MaxStageRuns + 1,
            NoLock = true,
        };
        query.Criteria.AddCondition(ImportBatchStageRuns.BatchColumn, ConditionOperator.Equal, batchId);
        query.Criteria.AddCondition(ImportBatchStageRuns.JobTypeColumn, ConditionOperator.Equal, ImportBatchStageRuns.JobType);
        query.Criteria.AddFilter(ImportBatchStageRuns.NotASignalClaimFilter());
        var rows = ((IReadOnlyList<Entity>?)(await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities ?? [])
            .Where(r => !ImportBatchStageRuns.IsSignalClaim(r)) // the query already excludes them; this keeps the rule true of any substitute
            .ToList();
        if (rows.Count > MaxStageRuns)
        {
            return null;
        }

        return rows.Select(r => r.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column)?.Id).ToList();
    }

    /// <summary>
    /// The batch's creator, its stager and the person of every stage run; or null when one of them is not known, or no stage run is recorded.
    /// </summary>
    /// <param name="entities">The application's reads.</param>
    /// <param name="batch">The batch, read with <see cref="ImportBatchStore.CreatedByPersonColumn"/>.</param>
    /// <param name="ct">Cancellation.</param>
    internal static async Task<StagedBy?> StagedByAsync(IGenericEntityService entities, ImportBatchSnapshot batch, CancellationToken ct)
    {
        var runs = await StageRunPersonsAsync(entities, batch.Id, ct).ConfigureAwait(false);
        return PersonOf(batch, ImportBatchStore.CreatedByPersonColumn) is { } creator
            && batch.StagedById is { } stager && stager != Guid.Empty
            && runs is { Count: > 0 } && runs.All(person => person is { } known && known != Guid.Empty)
            ? new StagedBy(creator, stager, [.. runs.Select(person => person!.Value).Distinct()]) : null;
    }

    /// <summary>A person lookup read into the snapshot's extras; null when absent or empty.</summary>
    internal static Guid? PersonOf(ImportBatchSnapshot batch, string column) =>
        batch.Extra.TryGetValue(column, out var value) && value is Guid id && id != Guid.Empty ? id : null;

    /// <summary>
    /// The batch, for a person who is shown what an import holds; or null, one answer for all: the caller is flagged external, is not
    /// <paramref name="person"/>, may not read the batch themselves, or there is no such batch. A read fault propagates.
    /// </summary>
    /// <remarks>Every route that shows a batch's rows or reports asks this, besides its filter, which knows the team and the batch's owner only.</remarks>
    /// <param name="access">What the question is asked with.</param>
    /// <param name="batchId">The batch.</param>
    /// <param name="person">The person whom the route's filter resolved.</param>
    /// <param name="principal">The caller.</param>
    /// <param name="bearerToken">Their token.</param>
    /// <param name="ct">Cancellation.</param>
    internal static async Task<ImportBatchSnapshot?> OpenForAsync(
        BatchReaderAccess access, Guid batchId, Guid person, ClaimsPrincipal? principal, string? bearerToken, CancellationToken ct)
    {
        var caller = await CallerExternality.ClassifyCallerAsync(principal, access.Callers, access.Identities, ct).ConfigureAwait(false);
        return !caller.IsExternal && caller.SystemUserId == person
            && await CallerMayReadAsync(access.Probe, bearerToken, batchId, ct).ConfigureAwait(false)
            ? await access.Batches.ReadAsync(batchId, [ImportBatchStore.CreatedByPersonColumn], ct).ConfigureAwait(false) : null;
    }

    /// <summary>What <see cref="OpenForAsync"/> asks with.</summary>
    internal readonly record struct BatchReaderAccess(
        ImportBatchStore Batches, CallerRecordAccessProbe Probe, ICallerSystemUserResolver Callers, ISystemUserIdentityResolver Identities);

    /// <summary>The caller's own Read on the batch (their token). No Read, or an access refusal, is "not readable"; another fault propagates.</summary>
    internal static async Task<bool> CallerMayReadAsync(CallerRecordAccessProbe probe, string? callerBearerToken, Guid batchId, CancellationToken ct)
    {
        try
        {
            var rights = await probe.GetCallerRightsForAuthorizationGateAsync(
                callerBearerToken, StoredFileSchema.EntitySetOf(StoredFileParentKind.ImportBatch), batchId, ct).ConfigureAwait(false);
            return rights.HasFlag(AccessRights.Read);
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Who created and staged a batch.</summary>
/// <param name="Creator">The batch's creator.</param>
/// <param name="Stager">Who staged it last.</param>
/// <param name="StageRunPersons">The person of every stage run, each once.</param>
internal sealed record StagedBy(Guid Creator, Guid Stager, IReadOnlyList<Guid> StageRunPersons)
{
    /// <summary>Whether <paramref name="person"/> is one of them.</summary>
    public bool Includes(Guid person) => person == Creator || person == Stager || StageRunPersons.Contains(person);
}
