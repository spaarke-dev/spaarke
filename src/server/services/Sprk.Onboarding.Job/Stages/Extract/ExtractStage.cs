using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Versioning;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Extract;

/// <summary>
/// Copies the batch's source rows into staging, every column and row as read (spec FR-01, task 031). It writes nothing to Dataverse but
/// the batch's move to Staged and its own run.
/// </summary>
/// <remarks>
/// <para><b>Order</b> (<c>projects/spaarke-data-onboarding-r1/notes/031-stages-design.md</c> section 1, agreed with uac-r2). Everything
/// that can refuse is asked first. Then the move to Staged, which voids an earlier validation. Only then is staging written: the rows in
/// this run's own tables, the summary when the batch still stands as this run left it, and last the removal of the rows other runs had left
/// before the move.</para>
/// <para><b>Logs</b> carry ids, set keys, counts and codes. Set, file and column names stand in the summary only.</para>
/// </remarks>
public sealed class ExtractStage(
    StageRunner runner,
    ImportBatchStageRuns runs,
    ImportBatchStore batches,
    SdkColumnReadPermissionSource permissions,
    MappingVersionStore mappings,
    MappingDefinitionLoader loader,
    SourceAdapterRegistry adapters,
    IStagingStore staging,
    IOptions<OnboardingJobOptions> options,
    ILogger<ExtractStage> logger) : IOnboardingStage
{
    public string Name => StageNames.Extract;

    public Task RunAsync(Guid batchId, CancellationToken ct) => runner.RunAsync(Name, batchId, (runId, token) => ExtractAsync(runId, batchId, token), ct);

    private async Task ExtractAsync(Guid runId, Guid batchId, CancellationToken ct)
    {
        var run = await runs.ReadAdoptedAsync(runId, batchId, Name, ct).ConfigureAwait(false)
            ?? throw new StageRefusedException(ImportBatchStageRuns.NotRunningCode);
        var proven = await ProvenApprovalColumnsAsync(batchId, ct).ConfigureAwait(false);
        var batch = await batches.ReadAsync(
                batchId, [ImportBatchStore.CustomerIdColumn, ImportBatchStore.SourceSystemColumn, ImportBatchStore.ApprovedFallbackTeamColumn], ct)
            .ConfigureAwait(false)
            ?? throw new StageRefusedException(ImportBatchStore.NotFoundCode);
        if (!ImportBatchStore.MayStageForRun(batch, run, proven))
        {
            throw new StageRefusedException(ImportBatchStateMachine.WrongStateCode);
        }

        try
        {
            var (mappingVersion, adapter, source) = await SourceAsync(batchId, batch, ct).ConfigureAwait(false);
            var sets = await SetsAsync(adapter, source, ct).ConfigureAwait(false);

            // Before the move: a later run writes its rows after its own move, so they are never on this list.
            var left = (await staging.ListTablesAsync(batchId, StagingArea.Raw, ct).ConfigureAwait(false))
                .Where(table => StagingPaths.IsExtractTable(table) && !StagingPaths.IsExtractTableOf(runId, table)).ToList();

            var move = await batches.StageForRunAsync(batch, run, proven, ct).ConfigureAwait(false);
            if (!move.Succeeded)
            {
                throw new StageRefusedException(move.Code ?? ImportBatchStateMachine.WrongStateCode);
            }

            var writer = new ExtractWriter(staging, batchId, runId, options.Value.ExtractRowsPerPart);
            var staged = new List<ExtractedSet>(sets.Count);
            foreach (var set in sets)
            {
                var key = FormattableString.Invariant($"set_{staged.Count + 1:D3}");
                var copied = await writer.CopyAsync(key, set, adapter.StreamRowsAsync(source, set.Name, ct), ct).ConfigureAwait(false);
                staged.Add(copied);
                logger.LogInformation("Source set staged. BatchId={BatchId} RunId={RunId} Set={Set} Rows={Rows} Errors={Errors}",
                    batchId, runId, key, copied.Rows, copied.Errors);
            }

            await writer.FlushErrorsAsync(ct).ConfigureAwait(false);
            await StillThisRunsAsync(batchId, move, ct).ConfigureAwait(false);

            var summary = new ExtractSummary { RunId = runId, MappingVersion = mappingVersion, Sets = staged };
            await staging.PutReportAsync(batchId, StagingReportName.ExtractSummary, ExtractReader.Write(summary), overwrite: true, ct).ConfigureAwait(false);

            foreach (var table in left)
            {
                await staging.RemoveRawTableAsync(batchId, table, ct).ConfigureAwait(false);
            }

            logger.LogInformation("Extract staged. BatchId={BatchId} RunId={RunId} Sets={Sets} Rows={Rows} Errors={Errors} RemovedTables={Removed}",
                batchId, runId, staged.Count, staged.Sum(set => set.Rows), staged.Sum(set => set.Errors), left.Count);
        }
        catch (SourceReadException ex)
        {
            // Its message may name a file or a column, so it is dropped: the log gets its code, the run the stage's own, and no report is written.
            logger.LogError("Source unreadable. BatchId={BatchId} RunId={RunId} SourceCode={SourceCode}", batchId, runId, ex.Code);
            throw new StageRefusedException(StageCodes.SourceUnreadable);
        }
    }

    /// <summary>The approval columns this identity is proven able to read. A question that fails proves none.</summary>
    private async Task<IReadOnlySet<string>> ProvenApprovalColumnsAsync(Guid batchId, CancellationToken ct)
    {
        try
        {
            return await ColumnReadProof.ProvenAsync(
                permissions, ImportBatchStore.EntityName, ImportBatchStore.ApprovalColumns, orAdministrator: false, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            logger.LogError("Approval columns not proven readable. BatchId={BatchId} ExceptionType={ExceptionType}", batchId, ex.GetType().Name);
            return new HashSet<string>();
        }
    }

    /// <summary>The adapter and the source the newest mapping version of the batch's customer and source system names.</summary>
    private async Task<(int MappingVersion, ISourceAdapter Adapter, SourceReference Source)> SourceAsync(Guid batchId, ImportBatchSnapshot batch, CancellationToken ct)
    {
        var version = await LatestMappingAsync(batch, ct).ConfigureAwait(false) ?? throw new StageRefusedException(StageCodes.MappingMissing);
        var definition = loader.Load(version.Files.Definition).Definition ?? throw new StageRefusedException(StageCodes.MappingInvalid);
        var adapter = adapters.Find(definition.Source.Format) ?? throw new StageRefusedException(StageCodes.SourceFormatUnknown);
        var system = (string)batch.Extra[ImportBatchStore.SourceSystemColumn]!; // the mapping was found under it
        return (version.Version, adapter, new SourceReference(StagingPaths.SourcePrefix(batchId), definition.Source.Options, system));
    }

    private async Task<MappingVersion?> LatestMappingAsync(ImportBatchSnapshot batch, CancellationToken ct)
    {
        if (batch.Extra[ImportBatchStore.CustomerIdColumn] is not string customer || batch.Extra[ImportBatchStore.SourceSystemColumn] is not string system)
        {
            return null;
        }

        try
        {
            return await mappings.GetLatestAsync(customer, system, ct).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            return null; // no mapping can stand under a customer or a source system of another form
        }
    }

    private static async Task<IReadOnlyList<SourceSet>> SetsAsync(ISourceAdapter adapter, SourceReference source, CancellationToken ct)
    {
        var sets = (await adapter.ReadSchemaAsync(source, ct).ConfigureAwait(false)).Sets;
        return sets.Count == 0 ? throw new StageRefusedException(StageCodes.SourceEmpty)
            : sets.SelectMany(set => set.Columns).Contains(ExtractReader.RowNumberColumn, StringComparer.OrdinalIgnoreCase)
                ? throw new StageRefusedException(StageCodes.SourceColumnReserved)
                : sets;
    }

    /// <summary>Refuses unless the batch still stands as this run's own move left it: the summary must not describe a batch that went on.</summary>
    private async Task StillThisRunsAsync(Guid batchId, ImportBatchTransitionResult move, CancellationToken ct)
    {
        var now = await batches.ReadAsync(batchId, [ImportBatchStore.ApprovedFallbackTeamColumn], ct).ConfigureAwait(false);
        if (now is not { Status: ImportBatchStatus.Staged, HoldsAnApprovalValue: false }
            || move.StatusChangedOn is null
            || ImportBatchStore.WholeSeconds(now.StatusChangedOn) != move.StatusChangedOn)
        {
            throw new StageRefusedException(ImportBatchStore.ChangedCode);
        }
    }
}
