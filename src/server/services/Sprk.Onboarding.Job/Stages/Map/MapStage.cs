using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.CodeLists;
using Sprk.Onboarding.Job.Mapping.LoadOrder;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Mapping.Versioning;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Map;

/// <summary>
/// Applies the newest mapping version to the rows of the batch's last extract and stages the mapped rows (spec FR-06, task 034). It writes
/// to staging and to its own run only: no table of the descriptors, and not the batch.
/// </summary>
/// <remarks>
/// <para><b>Order</b> (<c>projects/spaarke-data-onboarding-r1/notes/034-validation-design.md</c> section 4). Everything that can refuse is
/// asked first, then the code lists and the users are prepared, then the rows go to this run's own tables, then the counts. The summary
/// comes last, when the last extract is still the one that was read: rows without the summary of their run are not to be read.</para>
/// <para><b>A stop</b> at a source set or a column that is not there, at a code list or at a user who was not told writes a summary with its
/// cause and no tables. A field that cannot be mapped stops nothing: the row carries its code.</para>
/// <para><b>Logs</b> carry ids, target tables, counts and codes.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="ExtractStage"/>. Extension: a stage does one thing and is one
/// process. Cost of doing nothing: there are no mapped rows to validate or load.</para>
/// </remarks>
public sealed class MapStage(
    StageRunner runner,
    ImportBatchStageRuns runs,
    ImportBatchStore batches,
    ExtractReader extracts,
    MappingVersionStore mappings,
    MappingDefinitionLoader loader,
    LoadOrderPlanner planner,
    TransformFunctionRegistry functions,
    CodeListTranslator codeLists,
    CodeListCounts codeListCounts,
    UsersMapResolver users,
    UserMapCounts userCounts,
    IStagingStore staging,
    IOptions<OnboardingJobOptions> options,
    ILogger<MapStage> logger) : IOnboardingStage
{
    private static readonly IReadOnlyDictionary<string, long> NoCauses = new Dictionary<string, long>();

    public string Name => StageNames.Map;

    public Task RunAsync(Guid batchId, CancellationToken ct) => runner.RunAsync(Name, batchId, (runId, token) => MapAsync(runId, batchId, token), ct);

    private async Task MapAsync(Guid runId, Guid batchId, CancellationToken ct)
    {
        var batch = await batches.ReadAsync(batchId, [ImportBatchStore.CustomerIdColumn, ImportBatchStore.SourceSystemColumn], ct).ConfigureAwait(false)
            ?? throw new StageRefusedException(ImportBatchStore.NotFoundCode);
        if (batch.Status is not ImportBatchStatus.Staged)
        {
            throw new StageRefusedException(ImportBatchStateMachine.WrongStateCode);
        }

        var lastExtract = await LastExtractAsync(batchId, ct).ConfigureAwait(false);
        if (lastExtract is not { Status: ImportBatchStageRuns.StatusCompleted })
        {
            throw new StageRefusedException(StageCodes.ExtractNotFinished);
        }

        var extract = await extracts.ReadSummaryAsync(batchId, ct).ConfigureAwait(false);
        if (extract is null || extract.RunId != lastExtract.RunId)
        {
            throw new StageRefusedException(StageCodes.ExtractSummaryMissing);
        }

        var version = await mappings.GetLatestAsync(batch, ct).ConfigureAwait(false) ?? throw new StageRefusedException(StageCodes.MappingMissing);
        var definition = loader.Load(version.Files.Definition).Definition ?? throw new StageRefusedException(StageCodes.MappingInvalid);
        var summary = new MappingSummary
        {
            MapRunId = runId,
            ExtractRunId = extract.RunId,
            MappingVersion = version.Version,
            MappingHash = version.Hash,
        };

        var isExtractsVersion = version.Version == extract.MappingVersion;
        if (!isExtractsVersion && !await NamesSameSourceAsync(batch, definition.Source, extract.MappingVersion, ct).ConfigureAwait(false))
        {
            throw await StopAsync(batchId, summary, new MappingStop(StageCodes.ExtractOutdated, [], NoCauses, []), lastExtract, ct).ConfigureAwait(false);
        }

        var (sources, missing) = SourcesOf(definition, extract);
        if (missing.Count > 0)
        {
            var code = isExtractsVersion ? StageCodes.MappingSourceUnknown : StageCodes.ExtractOutdated;
            throw await StopAsync(batchId, summary, new MappingStop(code, [], NoCauses, missing), lastExtract, ct).ConfigureAwait(false);
        }

        await PrepareAsync(definition, batchId, summary, lastExtract, ct).ConfigureAwait(false);

        var writer = new MappedRowWriter(staging, batchId, runId, options.Value.ExtractRowsPerPart);
        var tables = new List<MappedTableCounts>();
        foreach (var steps in planner.Plan(definition).Steps.Where(step => step.Pass == 1).GroupBy(step => step.Table, StringComparer.Ordinal))
        {
            List<EntityMapper> entities = [.. steps.Select(step => definition.Entities.Single(entity => entity.Name == step.MappingEntity))
                .Select(entity => new EntityMapper(definition, entity, sources[entity.Name].Set, sources[entity.Name].AbsentColumns, functions, users))];
            var (parts, rows) = await writer.WriteAsync(steps.Key, RowsAsync(batchId, extract, entities, ct), ct).ConfigureAwait(false);
            var counts = entities.ConvertAll(entity => entity.Counts);
            tables.Add(new MappedTableCounts(steps.Key, parts, rows, counts));
            logger.LogInformation(
                "Table mapped. BatchId={BatchId} RunId={RunId} Table={Table} Parts={Parts} Rows={Rows} Filtered={Filtered} WithFieldError={WithFieldError}",
                batchId, runId, steps.Key, parts, rows, counts.Sum(count => count.Filtered), counts.Sum(count => count.WithFieldError));
        }

        await codeListCounts.WriteAsync(staging, batchId, runId, ct).ConfigureAwait(false);
        await userCounts.WriteAsync(staging, batchId, runId, ct).ConfigureAwait(false);
        await PutSummaryAsync(batchId, summary with { Tables = tables }, lastExtract, ct).ConfigureAwait(false);
        logger.LogInformation(
            "Rows mapped. BatchId={BatchId} RunId={RunId} ExtractRunId={ExtractRunId} MappingVersion={MappingVersion} Tables={Tables} Rows={Rows}",
            batchId, runId, extract.RunId, version.Version, tables.Count, tables.Sum(table => table.Rows));
    }

    /// <summary>Whether the extract's version can be read and names the source format and options the newest one names.</summary>
    private async Task<bool> NamesSameSourceAsync(ImportBatchSnapshot batch, MappingSource newest, int extractVersion, CancellationToken ct)
    {
        // The newest version was found under both.
        var version = await mappings.GetAsync(
                (string)batch.Extra[ImportBatchStore.CustomerIdColumn]!, (string)batch.Extra[ImportBatchStore.SourceSystemColumn]!, extractVersion, ct)
            .ConfigureAwait(false);
        var used = version is null ? null : loader.Load(version.Files.Definition).Definition?.Source;
        return used is not null && used.Format == newest.Format && used.Options.ToHashSet().SetEquals(newest.Options);
    }

    /// <summary>
    /// The source set of each entity by the entity's name, with the columns the entity reads and no row of the set has; and what of the
    /// entities' sets and columns is missing. A column of a set whose columns come from its rows is absent, one of any other set is missing.
    /// A set without a row, read or unreadable, is not asked for its columns.
    /// </summary>
    private static (Dictionary<string, (ExtractedSet Set, IReadOnlyList<string> AbsentColumns)> Sources, List<MappingStopSource> Missing) SourcesOf(
        MappingDefinition definition, ExtractSummary extract)
    {
        var sources = new Dictionary<string, (ExtractedSet, IReadOnlyList<string>)>(StringComparer.Ordinal);
        var missing = new List<MappingStopSource>();
        foreach (var entity in definition.Entities)
        {
            if (extract.Sets.SingleOrDefault(set => set.Name == entity.Source) is not { } set)
            {
                missing.Add(new MappingStopSource(entity.Name, entity.Source, []));
                continue;
            }

            List<string> absent = set is { Rows: 0, Errors: 0 } ? []
                : [.. EntityMapper.SourceColumns(definition, entity).Except(set.Columns, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            sources[entity.Name] = (set, absent);
            if (absent.Count > 0 && !set.ColumnsFromData)
            {
                missing.Add(new MappingStopSource(entity.Name, null, absent));
            }
        }

        return (sources, missing);
    }

    /// <summary>Writes the summary of a run that stops before its first row.</summary>
    /// <returns>What the caller throws.</returns>
    private async Task<StageRefusedException> StopAsync(
        Guid batchId, MappingSummary summary, MappingStop stop, ImportBatchLastStageRun lastExtract, CancellationToken ct)
    {
        await PutSummaryAsync(batchId, summary with { Stop = stop }, lastExtract, ct).ConfigureAwait(false);
        return new StageRefusedException(stop.Code);
    }

    /// <summary>Makes the code lists and the users ready. When one cannot be, the run stops here, with a summary that says why.</summary>
    private async Task PrepareAsync(
        MappingDefinition definition, Guid batchId, MappingSummary summary, ImportBatchLastStageRun lastExtract, CancellationToken ct)
    {
        var errors = await codeLists.PrepareAsync(definition, ct).ConfigureAwait(false);
        if (errors.Count > 0)
        {
            var stop = new MappingStop(
                StageCodes.CodeListsInvalid,
                [.. errors.Select(error => new MappingStopCodeList(error.List, TransformValues.Text(error.Target), error.Reason))],
                NoCauses,
                []);
            throw await StopAsync(batchId, summary, stop, lastExtract, ct).ConfigureAwait(false);
        }

        try
        {
            // The batch is Staged, so the answers serve the report; the load asks again.
            await users.PrepareAsync(definition, batchId, summary.MapRunId, OwnerAnswerUse.Preview, ct).ConfigureAwait(false);
        }
        catch (StageRefusedException ex) when (ex.Code == UserCodes.Undecided)
        {
            var causes = await UserMapCounts.CausesAsync(staging, batchId, summary.MapRunId, ct).ConfigureAwait(false);
            throw await StopAsync(batchId, summary, new MappingStop(ex.Code, [], causes, []), lastExtract, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The mapped rows of one table: those of its first entity, then those of the next.</summary>
    private async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> RowsAsync(
        Guid batchId, ExtractSummary extract, List<EntityMapper> entities, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var entity in entities)
        {
            await foreach (var row in extracts.ReadRowsAsync(batchId, extract, entity.Set, ct).ConfigureAwait(false))
            {
                if (entity.Map(row) is { } mapped)
                {
                    yield return mapped;
                }
            }
        }
    }

    /// <summary>Writes the summary of this run, when the last extract is still <paramref name="lastExtract"/>.</summary>
    private async Task PutSummaryAsync(Guid batchId, MappingSummary summary, ImportBatchLastStageRun lastExtract, CancellationToken ct)
    {
        if (await LastExtractAsync(batchId, ct).ConfigureAwait(false) != lastExtract)
        {
            throw new StageRefusedException(ImportBatchStore.ChangedCode);
        }

        await staging.PutReportAsync(batchId, StagingReportName.MappingSummary, MappingSummaryReader.Write(summary), overwrite: true, ct).ConfigureAwait(false);
    }

    /// <summary>The batch's last extract run, or null when there is none.</summary>
    /// <exception cref="StageRefusedException">The last run cannot be told.</exception>
    private async Task<ImportBatchLastStageRun?> LastExtractAsync(Guid batchId, CancellationToken ct)
    {
        var history = await runs.ReadLatestAsync(batchId, StageNames.Extract, ct).ConfigureAwait(false);
        return history.Code is { } code ? throw new StageRefusedException(code) : history.Run;
    }
}
