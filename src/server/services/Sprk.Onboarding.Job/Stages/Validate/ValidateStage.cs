using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Mapping.Versioning;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// Checks the mapped rows of the batch's last map run, writes the validation report, and moves the batch from Staged to Validated when nothing
/// blocks (spec FR-09, task 034). It writes to staging, to its own run, and that one move.
/// </summary>
/// <remarks>
/// <para><b>Order</b> (<c>projects/spaarke-data-onboarding-r1/notes/034-validation-design.md</c> section 4). The batch is read first, in one
/// read, and moved last, on the row version of that read: whatever changed on the batch in between, the move does not happen. The report is
/// written before the move.</para>
/// <para><b>Outcomes.</b> What cannot be trusted ends the run without a report. What a check, the trigger policy or the owner route finds goes
/// to the report; when it blocks, the run ends as <see cref="StageCodes.ValidationBlocked"/> and the batch stays Staged. The batch never
/// becomes Failed here.</para>
/// <para><b>Logs</b> carry ids, target tables, section names, counts and codes.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="MapStage"/>. Extension: a stage does one thing and is one
/// process. Cost of doing nothing: no batch can become Validated.</para>
/// </remarks>
public sealed class ValidateStage(
    StageRunner runner,
    ImportBatchStageRuns runs,
    ImportBatchStore batches,
    SdkColumnReadPermissionSource permissions,
    ExtractReader extracts,
    MappingSummaryReader mappings,
    MappingVersionStore versions,
    MappingDefinitionLoader loader,
    PolicyStep policies,
    OwnerStep owners,
    ValidationCheckRegistry checks,
    KeyIndexes indexes,
    DedupeDecisions dedupe,
    ParentCascade parents,
    DecisionLists decisions,
    AcceptedRows accepted,
    ValidationReportWriter reports,
    IStagingStore staging,
    IGenericEntityService dataverse,
    IOptions<ValidationOptions> options,
    ILogger<ValidateStage> logger) : IOnboardingStage
{
    public string Name => StageNames.Validate;

    public Task RunAsync(Guid batchId, CancellationToken ct) => runner.RunAsync(Name, batchId, (runId, token) => ValidateAsync(runId, batchId, token), ct);

    private async Task ValidateAsync(Guid runId, Guid batchId, CancellationToken ct)
    {
        var batch = await ReadBatchAsync(batchId, ct).ConfigureAwait(false);
        var (lastExtract, lastMap, stopped) = await LastRunsAsync(batchId, ct).ConfigureAwait(false);
        var context = await ReadContextAsync(batch, lastExtract, lastMap, stopped, ct).ConfigureAwait(false);

        var policy = await policies.DecideAsync(
            batch.Extra[ImportBatchStore.TriggerPolicyRequestColumn] as string, context.Definition, ct).ConfigureAwait(false);
        var owner = await owners.AskAsync(batchId, batch.FallbackTeamId, context.Definition.Entities.Select(entity => entity.Table), ct).ConfigureAwait(false);

        context = context with { ConferringColumns = owner.ConferringColumns, FirstOwnerAnswers = owner.Response };

        if (context.Mapping.Tables?.Sum(table => table.Rows) > options.Value.MaxRowsPerBatch)
        {
            throw new StageRefusedException(StageCodes.BatchTooLarge);
        }

        await using var csv = new RowsCsv(staging, batchId);
        var findings = new ValidationFindings(csv, context.Tables, AllOrNothingTables(context.Definition));
        Take(findings, RequiredChecks.TriggerPolicy, policy.Content, blocks: policy.Policy is null);
        Take(findings, OwnerStep.SectionName, owner.Content, owner.Blocks);
        await CheckAsync(runId, context, findings, ct).ConfigureAwait(false);
        IReadOnlyDictionary<string, List<RowDecision>> lookups = new Dictionary<string, List<RowDecision>>();
        if (context.Mapping.Stop is null)
        {
            lookups = await parents.RejectChildrenAsync(runId, context, findings, ct).ConfigureAwait(false); // after every check: each may reject a parent
        }

        // Which rows take an existing record is that check's to say; without it nobody knows.
        var recordsKnown = checks.Find(RequiredChecks.Dedupe) is not null;
        var tables = new Dictionary<string, ValidationReportTable>(StringComparer.Ordinal);
        foreach (var table in context.Mapping.Tables ?? [])
        {
            var counts = await AcceptAsync(context, table, findings, lookups[table.Table], policy.Policy, recordsKnown, ct).ConfigureAwait(false);
            tables[table.Table] = counts;
            logger.LogInformation(
                "Table validated. BatchId={BatchId} RunId={RunId} Table={Table} Mapped={Mapped} Rejected={Rejected} Dropped={Dropped} Skipped={Skipped} Warned={Warned} Accepted={Accepted}",
                batchId, runId, table.Table, counts.Mapped, counts.Rejected, counts.Dropped, counts.Skipped, counts.Warned, counts.Accepted.Rows);
        }

        var blocked = findings.Blocks;
        var hash = await reports.WriteAsync(
            new ValidationReport
            {
                BatchId = batchId,
                ExtractRunId = context.ExtractRunId,
                MapRunId = context.MapRunId,
                MappingVersion = context.Mapping.MappingVersion,
                MappingHash = context.Mapping.MappingHash,
                Blocked = blocked,
                BlockingChecks = findings.Blocking,
                NotBuilt = findings.NotBuilt,
                NotRun = findings.NotRun,
                TriggerPolicyHash = blocked ? null : policy.Policy!.Hash,
                FallbackTeam = owner.FallbackTeam,
                FallbackTeamPeople = owner.People,
                Tables = tables,
                Sections = findings.Sections,
                Profile = context.Profile.ToDictionary(section => section.Key, section => section.Value),
                CheckedAtVerify = InvariantCheck.CheckedAtVerify,
                RowsCsv = await csv.WriteAsync(ct).ConfigureAwait(false),
            },
            runId,
            ct).ConfigureAwait(false);
        logger.LogInformation(
            "Report written. BatchId={BatchId} RunId={RunId} MapRunId={MapRunId} ReportHash={ReportHash} Blocked={Blocked} BlockingChecks={BlockingChecks} NotBuilt={NotBuilt} NotRun={NotRun}",
            batchId, runId, context.MapRunId, hash, blocked, string.Join(",", findings.Blocking.Order(StringComparer.Ordinal)), findings.NotBuilt.Count, findings.NotRun.Count);
        if (blocked)
        {
            await NoteBlockedReportAsync(runId, batchId, hash, ct).ConfigureAwait(false);
            throw new StageRefusedException(StageCodes.ValidationBlocked);
        }

        // A start that did not write the batch shows only here.
        if (await LastRunAsync(batchId, StageNames.Extract, ct).ConfigureAwait(false) != lastExtract
            || await LastRunAsync(batchId, StageNames.Map, ct).ConfigureAwait(false) != lastMap)
        {
            throw new StageRefusedException(ImportBatchStore.ChangedCode);
        }

        var moved = await batches.TransitionAsync(
            batch,
            ImportBatchStatus.Validated,
            failureCode: null,
            new Dictionary<string, object>
            {
                [ImportBatchStore.MappingVersionColumn] = context.Mapping.MappingVersion,
                [ImportBatchStore.ReportHashColumn] = hash,
                [ImportBatchStore.TriggerPolicyColumn] = policy.Policy!.ToCanonicalJson(),
            },
            ct).ConfigureAwait(false);
        if (!moved.Succeeded)
        {
            throw new StageRefusedException(moved.Code ?? ImportBatchStore.ChangedCode);
        }
    }

    /// <summary>The batch in one read. A secured column that came back empty counts as empty only when this identity is proven to read it.</summary>
    private async Task<ImportBatchSnapshot> ReadBatchAsync(Guid batchId, CancellationToken ct)
    {
        var batch = await batches.ReadAsync(
                batchId,
                [ImportBatchStore.CustomerIdColumn, ImportBatchStore.SourceSystemColumn, ImportBatchStore.TriggerPolicyRequestColumn, ImportBatchStore.FallbackTeamColumn],
                ct).ConfigureAwait(false)
            ?? throw new StageRefusedException(ImportBatchStore.NotFoundCode);
        if (batch.Status is not ImportBatchStatus.Staged)
        {
            throw new StageRefusedException(ImportBatchStateMachine.WrongStateCode);
        }

        List<string> empty = [.. new[] { ImportBatchStore.TriggerPolicyRequestColumn, ImportBatchStore.FallbackTeamColumn }
            .Where(column => batch.Extra[column] is null or "")];
        if (empty.Count > 0 && !await AreReadableAsync(batchId, empty, ct).ConfigureAwait(false))
        {
            throw new StageRefusedException(StageCodes.BatchColumnUnreadable);
        }

        return batch;
    }

    /// <summary>Whether every one of <paramref name="columns"/> is proven readable. A question that fails proves none.</summary>
    private async Task<bool> AreReadableAsync(Guid batchId, List<string> columns, CancellationToken ct)
    {
        try
        {
            var proven = await ColumnReadProof.ProvenAsync(permissions, ImportBatchStore.EntityName, columns, orAdministrator: false, ct).ConfigureAwait(false);
            return columns.TrueForAll(proven.Contains);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            logger.LogError("Batch columns not proven readable. BatchId={BatchId} ExceptionType={ExceptionType}", batchId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// The last extract, which is finished, and the last map run, which is finished or stopped at a code list or at an undecided user. After
    /// such a stop the map's summary is given too.
    /// </summary>
    private async Task<(ImportBatchLastStageRun Extract, ImportBatchLastStageRun Map, MappingSummary? Stopped)> LastRunsAsync(Guid batchId, CancellationToken ct)
    {
        if (await LastRunAsync(batchId, StageNames.Extract, ct).ConfigureAwait(false) is not { Status: ImportBatchStageRuns.StatusCompleted } extract)
        {
            throw new StageRefusedException(StageCodes.ExtractNotFinished);
        }

        var map = await LastRunAsync(batchId, StageNames.Map, ct).ConfigureAwait(false);
        if (map is { Status: ImportBatchStageRuns.StatusCompleted })
        {
            return (extract, map, null);
        }

        // Only these two stops are the batch's own to correct, so only they are worth a report.
        if (map is { Status: ImportBatchStageRuns.StatusFailed }
            && await mappings.ReadAsync(batchId, ct).ConfigureAwait(false) is { Stop.Code: UserCodes.Undecided or StageCodes.CodeListsInvalid } summary
            && summary.MapRunId == map.RunId)
        {
            return (extract, map, summary);
        }

        throw new StageRefusedException(StageCodes.MapNotFinished);
    }

    /// <summary>The batch's last run of <paramref name="stage"/>, or null when there is none.</summary>
    /// <exception cref="StageRefusedException">The last run cannot be told.</exception>
    private async Task<ImportBatchLastStageRun?> LastRunAsync(Guid batchId, string stage, CancellationToken ct)
    {
        var history = await runs.ReadLatestAsync(batchId, stage, ct).ConfigureAwait(false);
        return history.Code is { } code ? throw new StageRefusedException(code) : history.Run;
    }

    /// <summary>The summaries of the last runs, the profile of that extract, and the mapping version that was applied.</summary>
    private async Task<ValidationContext> ReadContextAsync(
        ImportBatchSnapshot batch, ImportBatchLastStageRun lastExtract, ImportBatchLastStageRun lastMap, MappingSummary? stopped, CancellationToken ct)
    {
        var extract = await extracts.ReadSummaryAsync(batch.Id, ct).ConfigureAwait(false);
        if (extract?.RunId != lastExtract.RunId)
        {
            throw new StageRefusedException(StageCodes.ExtractSummaryMissing);
        }

        var mapping = stopped ?? await mappings.ReadAsync(batch.Id, ct).ConfigureAwait(false);
        if (mapping is null || mapping.MapRunId != lastMap.RunId || mapping.ExtractRunId != extract!.RunId || (stopped is null && !mapping.IsFinished))
        {
            throw new StageRefusedException(StageCodes.MapSummaryMissing);
        }

        var profile = (await staging.GetReportAsync(batch.Id, StagingReportName.Profile, ct).ConfigureAwait(false)) is { } stored ? JsonNode.Parse(stored) : null;
        if (profile?["extractRunId"]?.GetValue<Guid>() != extract.RunId || profile["sections"] is not JsonObject sections)
        {
            throw new StageRefusedException(StageCodes.ProfileOutdated);
        }

        var version = await VersionAsync(batch, mapping.MappingVersion, ct).ConfigureAwait(false) ?? throw new StageRefusedException(StageCodes.MappingMissing);
        var definition = version.Hash == mapping.MappingHash ? loader.Load(version.Files.Definition).Definition : null;
        return definition is null
            ? throw new StageRefusedException(StageCodes.MappingInvalid)
            : new ValidationContext(batch.Id, definition, mapping, extract, sections);
    }

    private async Task<MappingVersion?> VersionAsync(ImportBatchSnapshot batch, int version, CancellationToken ct)
    {
        if (batch.Extra[ImportBatchStore.CustomerIdColumn] is not string customer || batch.Extra[ImportBatchStore.SourceSystemColumn] is not string system)
        {
            return null;
        }

        try
        {
            return await versions.GetAsync(customer, system, version, ct).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            return null; // no mapping can stand under a customer or a source system of another form
        }
    }

    /// <summary>Runs the required checks in their order, and says of each that does not run why.</summary>
    private async Task CheckAsync(Guid runId, ValidationContext context, ValidationFindings findings, CancellationToken ct)
    {
        foreach (var name in RequiredChecks.Names.Where(name => name != RequiredChecks.TriggerPolicy))
        {
            if (checks.Find(name) is not { } check)
            {
                findings.NotBuilt.Add(name);
                if (RequiredChecks.NotBlocking.Contains(name))
                {
                    findings.Sections[name] = new JsonObject { ["state"] = RequiredChecks.NotChecked };
                }
            }
            else if (context.Mapping.Stop is { Code: StageCodes.CodeListsInvalid } stop && name == RequiredChecks.UnmappedCodeValues)
            {
                Take(findings, name, new JsonObject { ["errors"] = ErrorsOf(stop) }, blocks: true);
            }
            else if (context.Mapping.Stop is { } reason && !(reason.Code == UserCodes.Undecided && name == RequiredChecks.UnresolvedUsers))
            {
                findings.NotRun[name] = reason.Code;
            }
            else
            {
                var result = await check.CheckAsync(context, finding => findings.AddAsync(name, finding, ct), ct).ConfigureAwait(false);
                Take(findings, name, result.Content, result.Blocks && !RequiredChecks.NotBlocking.Contains(name));
                if (result.PairsFile is { } pairs)
                {
                    var stored = await staging.PutPairsFileAsync(context.BatchId, pairs, ct).ConfigureAwait(false);
                    var noted = await runs.NotePairsFileAsync(runId, context.BatchId, stored, ct).ConfigureAwait(false);
                    if (!noted.Succeeded)
                    {
                        throw new StageRefusedException(noted.Code ?? ImportBatchStore.ChangedCode);
                    }
                }

                logger.LogInformation("Checked. BatchId={BatchId} RunId={RunId} Section={Section} Blocks={Blocks}",
                    context.BatchId, runId, name, findings.Blocking.Contains(name));
            }

            if (name == RequiredChecks.Schema)
            {
                context = context with { RejectedBySchema = context.Tables.ToDictionary(table => table, table => (IReadOnlySet<StagedRowPosition>)findings.Rejected(table).ToHashSet()) };
            }
        }

        foreach (var name in checks.Names.Where(name => name == RequiredChecks.TriggerPolicy || !RequiredChecks.Names.Contains(name, StringComparer.Ordinal)))
        {
            findings.Blocking.Add(name);
            findings.Sections.TryAdd(name, new JsonObject { ["state"] = "not run: the list of required checks does not name this check" });
        }
    }

    /// <summary>Notes on the run which report blocks, for a person to see. Without the note there is none to see; the run ends the same.</summary>
    private async Task NoteBlockedReportAsync(Guid runId, Guid batchId, string hash, CancellationToken ct)
    {
        try
        {
            if (!(await runs.NoteBlockedReportAsync(runId, batchId, hash, ct).ConfigureAwait(false)).Succeeded)
            {
                logger.LogWarning("The report that blocks was not noted. BatchId={BatchId} RunId={RunId}", batchId, runId);
            }
        }
        catch (Exception ex)
        {
            logger.LogError("The report that blocks was not noted. BatchId={BatchId} RunId={RunId} ExceptionType={ExceptionType}",
                batchId, runId, ex.GetType().Name);
        }
    }

    private static JsonArray ErrorsOf(MappingStop stop) => new([.. stop.CodeLists.Select(error =>
        (JsonNode)new JsonObject { ["list"] = error.List, ["target"] = error.Target, ["reason"] = error.Reason })]);

    private static void Take(ValidationFindings findings, string name, JsonObject content, bool blocks)
    {
        findings.Sections[name] = content;
        if (blocks)
        {
            findings.Blocking.Add(name);
        }
    }

    /// <summary>The texts of the reference rows that the accepted rows name, where the policy tests such a lookup of the table. The rows are
    /// streamed once more for it, so that the reference rows are read in pages.</summary>
    private async Task<ReferenceTexts> TextsOfAsync(
        ValidationContext context, string table, StagedDecisionList list, ImportTriggerPolicy? policy, CancellationToken ct)
    {
        var texts = new ReferenceTexts();
        if (policy is null || policy.CodeColumns.All(entry => entry.Table != table))
        {
            return texts;
        }

        var named = new HashSet<(TriggerPolicyCodeColumn Source, Guid Id)>();
        await foreach (var row in accepted.ReadAsync(context.BatchId, context.Mapping, list, ct).ConfigureAwait(false))
        {
            named.UnionWith(PolicyStep.ReferencesOf(policy, table, row));
        }

        foreach (var source in named.GroupBy(reference => reference.Source, reference => reference.Id))
        {
            await texts.ReadAsync(dataverse, source.Key, source, ct).ConfigureAwait(false);
        }

        return texts;
    }

    /// <summary>Writes the table's decision list, and hashes and counts the rows it leaves, in one pass.</summary>
    private async Task<ValidationReportTable> AcceptAsync(
        ValidationContext context, MappedTableCounts table, ValidationFindings findings, List<RowDecision> lookups, ImportTriggerPolicy? policy,
        bool recordsKnown, CancellationToken ct)
    {
        var rejected = findings.Rejected(table.Table);
        var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
        var decided = await dedupe.OfAsync(context, ct).ConfigureAwait(false);
        var (first, end) = (index.FirstOf(table.Table), index.FirstOf(table.Table) + index.RowsOf(table.Table));
        var ties = new long[Enum.GetValues<RecordTie>().Length];
        long dropped = 0;
        var list = await decisions.WriteAsync(context.BatchId, table.Table, DecisionsOf(), ct).ConfigureAwait(false);
        long updates = 0;
        var monitoring = new long[Enum.GetValues<RowMonitoring>().Length];
        var columns = policy is null
            ? new Dictionary<string, ColumnMetadata>()
            : await dataverse.GetColumnMetadataAsync(table.Table, ct).ConfigureAwait(false);
        var texts = await TextsOfAsync(context, table.Table, list, policy, ct).ConfigureAwait(false);
        var content = await accepted.HashAsync(context.BatchId, context.Mapping, list, row =>
        {
            updates += row.RecordId is null ? 0 : 1;
            if (policy is not null)
            {
                monitoring[(int)PolicyStep.MonitoringOf(policy, table.Table, row, columns, texts)]++;
            }
        }, ct).ConfigureAwait(false);

        // The schema check rejects a row whose date the load cannot write, so a date is undecided only when a column changed since. A lookup is
        // when the row it names has no text.
        var undecided = monitoring[(int)RowMonitoring.Undecided];
        if (undecided > 0)
        {
            findings.Blocking.Add(RequiredChecks.TriggerPolicy);
            AddOf(findings.Sections[RequiredChecks.TriggerPolicy], "undecided", table.Table, undecided);
        }

        if (recordsKnown)
        {
            AddOf(findings.Sections[RequiredChecks.Dedupe], "decided", table.Table, new JsonObject
            {
                ["dropped"] = dropped,
                ["skipped"] = ties[(int)RecordTie.Skip],
                ["repointed"] = lookups.Count(line => line.Action is RowAction.Repoint),
                ["updatesBySourceKey"] = ties[(int)RecordTie.SourceKey],
                ["updatesByKey"] = ties[(int)RecordTie.Update],
                ["updatesOfAnotherBatch"] = ties[(int)RecordTie.AnotherBatch],
            });
        }

        return new ValidationReportTable
        {
            In = table.Entities.Sum(entity => entity.In),
            Filtered = table.Entities.Sum(entity => entity.Filtered),
            Mapped = table.Rows,
            Rejected = rejected.Count,
            Dropped = dropped,
            Skipped = ties[(int)RecordTie.Skip],
            Warned = findings.Warned(table.Table),
            Creates = recordsKnown ? content.Rows - updates : null,
            Updates = recordsKnown ? updates : null,
            Live = CountOf(RowMonitoring.Live),
            Baselined = CountOf(RowMonitoring.Baselined),
            DontMonitor = CountOf(RowMonitoring.DontMonitor),
            Decisions = list,
            Accepted = content,
        };

        long? CountOf(RowMonitoring kind) => policy is null || undecided > 0 ? null : monitoring[(int)kind];

        // A rejected row has the line that rejects it and no other.
        IEnumerable<RowDecision> DecisionsOf()
        {
            foreach (var position in rejected)
            {
                yield return RowDecision.Reject(position);
            }

            foreach (var row in decided.Survivors.Keys.Where(row => row >= first && row < end))
            {
                if (index.PositionOf(row) is var position && !rejected.Contains(position))
                {
                    dropped++;
                    yield return RowDecision.Drop(position);
                }
            }

            foreach (var (row, record) in decided.Records.Where(record => record.Key >= first && record.Key < end))
            {
                if (index.PositionOf(row) is var position && !rejected.Contains(position))
                {
                    ties[(int)record.Tie]++;
                    yield return record.Tie is RecordTie.Skip
                        ? RowDecision.Skip(position, record.Id, record.RowVersion)
                        : RowDecision.Match(position, record.Id, record.RowVersion, record.Tie, record.Rule);
                }
            }

            foreach (var decision in lookups)
            {
                yield return decision;
            }
        }
    }

    /// <summary>Adds to the member <paramref name="name"/> of the section what holds for <paramref name="table"/>.</summary>
    private static void AddOf(JsonObject section, string name, string table, JsonNode counts)
    {
        if (section[name] is not JsonObject tables)
        {
            section[name] = tables = [];
        }

        tables[table] = counts;
    }

    /// <summary>The tables of which one rejected row holds the batch back: those an entity of the mapping marks so.</summary>
    internal static HashSet<string> AllOrNothingTables(MappingDefinition definition) =>
        [.. definition.Entities.Where(entity => definition.QualityRules.GetValueOrDefault(entity.Name)?.AllOrNothing == true).Select(entity => entity.Table)];
}
