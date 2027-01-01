using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>The stable codes of <see cref="ChangeSetStore"/> (ids and codes only in logs and results, ADR-015).</summary>
internal static class ChangeSetStoreCodes
{
    /// <summary>413a decision 4: more than <see cref="RecalculationChangeSet.MaxItems"/> items. Nothing is stored.</summary>
    internal const string TooLarge = "rules.recalc.too_large";

    /// <summary>
    /// The change set fails <see cref="RecalculationChangeSet.Problem"/>. Nothing is stored. A stored one that fails it is
    /// <see cref="RecalculationCodes.CalculateAgain"/> to whoever would apply it or roll it back.
    /// </summary>
    internal const string Invalid = "rules.recalc.invalid";

    /// <summary>The owner resolver refused the simulation row. Nothing is stored.</summary>
    internal const string OwnerUnresolved = "rules.recalc.owner_unresolved";

    /// <summary>The Stored File service refused the report. The row is marked Failed.</summary>
    internal const string ReportRefused = "rules.recalc.report_refused";

    /// <summary>A row already exists for the run with other counts, kind or status. Nothing is changed.</summary>
    internal const string Conflict = "rules.recalc.conflict";
}

internal enum ChangeSetSaveOutcome
{
    /// <summary>The row and its report were written by this call (or completed after an earlier attempt stopped part-way).</summary>
    Stored = 1,

    /// <summary>The run's change set was already stored whole: nothing was written.</summary>
    AlreadyStored = 2,

    /// <summary>Refused with <see cref="ChangeSetSaveResult.Code"/>.</summary>
    Refused = 3,
}

/// <summary>The answer of <see cref="ChangeSetStore.SaveAsync"/>.</summary>
/// <param name="DetailCode">With <see cref="ChangeSetStoreCodes.OwnerUnresolved"/>, the resolver's code; with
/// <see cref="ChangeSetStoreCodes.ReportRefused"/>, the Stored File refusal code (and the owner code after a <c>|</c> when there is one).</param>
internal sealed record ChangeSetSaveResult(
    ChangeSetSaveOutcome Outcome, Guid? SimulationId = null, Guid? ReportFileId = null, string? Code = null, string? DetailCode = null)
{
    internal bool IsStored => Outcome is ChangeSetSaveOutcome.Stored or ChangeSetSaveOutcome.AlreadyStored;

    internal static ChangeSetSaveResult Refused(string code, string? detail = null) => new(ChangeSetSaveOutcome.Refused, Code: code, DetailCode: detail);
}

internal enum ChangeSetLoadOutcome
{
    Found = 1,
    NotFound = 2,

    /// <summary>The row exists but its status is not Completed (still storing, or Failed).</summary>
    NotCompleted = 3,

    /// <summary>The report has no scan verdict yet: retry later.</summary>
    ReportPending = 4,

    /// <summary>The report is missing or Malicious.</summary>
    ReportUnavailable = 5,

    /// <summary>The row or the report does not hold a well-formed change set of this run (fail closed): <see cref="RecalculationCodes.CalculateAgain"/>.</summary>
    Invalid = 6,
}

/// <summary>The answer of <see cref="ChangeSetStore.LoadAsync"/>: the change set only when <see cref="ChangeSetLoadOutcome.Found"/>.</summary>
internal sealed record ChangeSetLoadResult(ChangeSetLoadOutcome Outcome, RecalculationChangeSet? ChangeSet = null)
{
    /// <summary>
    /// The refusal of an apply or a rollback of a stored change set that is not valid (task 405n, slice 2g), the same one as
    /// <see cref="RecalculationWriteResult.RefusedCode"/> gives; null for every other answer.
    /// </summary>
    internal string? RefusedCode => Outcome == ChangeSetLoadOutcome.Invalid ? RecalculationCodes.CalculateAgain : null;
}

/// <summary>
/// Stores and reads a recalculation change set (spaarke-rules-engine-r1 task 413a-2; <c>notes/task-413-design-escalation.md</c>, 413a
/// decision 4): one <c>sprk_rulesimulation</c> row, kind Recalculation, carrying counts and statuses only, and the per-line diff ALWAYS as a
/// Stored File (purpose Rules simulation report, parent the row) through <see cref="StoredFileService.CreateRulesChangeSetReportFileAsync"/>. A change set of
/// more than <see cref="RecalculationChangeSet.MaxItems"/> items is refused with <see cref="ChangeSetStoreCodes.TooLarge"/> before anything
/// is read or written.
/// </summary>
/// <remarks>
/// <para><b>Secure partitions.</b> Nothing is stored about them, not even their count (uac-r2 answer to D2; 303 condition b and owner
/// decision U-22: the counts exclude secure events and carry no aggregate for them). <see cref="RecalculationChangeSet.SecureWaiting"/> is
/// never read here; a loaded change set has it <see langword="null"/>.</para>
/// <para><b>Owner (413a-2b, D6).</b> The row AND the report are owned by the customer's restricted-content owner team above the BFF
/// application user's own business unit (<see cref="RecordOwnershipContext.ForRulesChangeSet"/>: the row through <see cref="OwnerQuestionOf"/>,
/// the report through <see cref="StoredFileService.CreateRulesChangeSetReportFileAsync"/>), for a person-started and a job-started change set
/// alike. The requester is recorded and decides nothing. A refused row writes nothing; a refused report marks the row Failed.</para>
/// <para><b>Writer-only table.</b> <c>sprk_rulesimulation</c> is <c>RecordTableRule.CreatedOnlyByItsWriter</c> (task 413a-2, D4): every
/// generic create, update and delete path refuses it, so this store and the later impact-report writer (414) are its only writers.</para>
/// <para><b>Retry.</b> The row id and the report file id are derived from the run id
/// (<see cref="ReleaseManifestRow.RecalculationSimulationIdFor"/>, <see cref="ReleaseManifestRow.RecalculationReportFileIdFor"/>) and the
/// report bytes are deterministic, so a retry meets its first attempt's row and blob and completes them; a row of the run with other counts
/// is a <see cref="ChangeSetStoreCodes.Conflict"/>.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing — <see cref="StoredFileService"/> (the file; 413a-2b adds only its change-set owner question) and
/// <see cref="IGenericEntityService"/> (the row); no writer of <c>sprk_rulesimulation</c> exists (303 handed it to 413/414). Extension — the
/// release importer writes a different table with a different owner rule (Official product content), so it cannot be extended to this row.
/// Cost of doing nothing — a recalculation has nowhere to keep its before-values, so it can be neither approved nor rolled back (FR-24).
/// No DI registration here: the module (<c>RulesModule.Recalculation.cs</c>) registers it in 413a-4.</para>
/// </remarks>
internal sealed class ChangeSetStore
{
    /// <summary>The table (<c>docs/data-model/sprk_rulesimulation.md</c>); the same name as <see cref="StoredFileSchema.RuleSimulationTable"/>. A
    /// literal, so the census scanners see which table this file creates.</summary>
    internal const string Table = "sprk_rulesimulation";

    internal const string NameColumn = "sprk_name";
    internal const string KindColumn = "sprk_kind";
    internal const string StatusColumn = "sprk_status";
    internal const string CreatedCountColumn = "sprk_createdcount";
    internal const string ChangedCountColumn = "sprk_changedcount";
    internal const string SupersededCountColumn = "sprk_supersededcount";
    internal const string UnchangedCountColumn = "sprk_unchangedcount";
    internal const string HeldCountColumn = "sprk_heldcount";
    internal const string ErrorCountColumn = "sprk_errorcount";
    internal const string ReportFileColumn = "sprk_reportfile";
    internal const string CompletedOnColumn = "sprk_completedon";

    /// <summary><c>sprk_kind</c> Recalculation (task 303, working decision Q-303-1).</summary>
    internal const int KindRecalculation = 100000004;

    internal const int StatusRunning = 100000001;
    internal const int StatusCompleted = 100000002;
    internal const int StatusFailed = 100000003;

    /// <summary>Every column this store writes or reads, and no other.</summary>
    internal static readonly string[] Columns =
    [
        NameColumn, RuleDomains.PolicyDomainColumn, KindColumn, StatusColumn, CreatedCountColumn, ChangedCountColumn, SupersededCountColumn,
        UnchangedCountColumn, HeldCountColumn, ErrorCountColumn, ReportFileColumn, CompletedOnColumn,
    ];

    private readonly IGenericEntityService _entities;
    private readonly StoredFileService _files;
    private readonly IRecordOwnershipResolver _owners;
    private readonly TimeProvider _time;
    private readonly ILogger<ChangeSetStore> _logger;

    public ChangeSetStore(
        IGenericEntityService entities, StoredFileService files, IRecordOwnershipResolver owners, TimeProvider time, ILogger<ChangeSetStore> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _owners = owners ?? throw new ArgumentNullException(nameof(owners));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The simulation row's name: a code, never client data.</summary>
    internal static string NameOf(Guid runId) => "Recalculation " + runId.ToString("D");

    /// <summary>
    /// Stores <paramref name="changeSet"/>: the row (Running, with its counts), then the report file, then the row's report lookup with
    /// status Completed. A refused report marks the row Failed. A fault propagates (the caller retries; the retry completes the row).
    /// </summary>
    /// <param name="requestedBy">The acting user (system user id): the person who started or approves the run, or <see langword="null"/>.</param>
    public async Task<ChangeSetSaveResult> SaveAsync(RecalculationChangeSet changeSet, Guid? requestedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        if (changeSet.Problem() is not null)
        {
            _logger.LogWarning("Recalculation change set {RunId} refused before any write ({Code})", changeSet.RunId, ChangeSetStoreCodes.Invalid);
            return ChangeSetSaveResult.Refused(ChangeSetStoreCodes.Invalid);
        }

        if (changeSet.IsTooLarge)
        {
            _logger.LogWarning(
                "Recalculation change set {RunId} refused before any write: {ItemCount} items, at most {MaxItems} ({Code})",
                changeSet.RunId, changeSet.Items.Count, RecalculationChangeSet.MaxItems, ChangeSetStoreCodes.TooLarge);
            return ChangeSetSaveResult.Refused(ChangeSetStoreCodes.TooLarge);
        }

        var rowId = ReleaseManifestRow.RecalculationSimulationIdFor(changeSet.RunId);
        var fileId = ReleaseManifestRow.RecalculationReportFileIdFor(changeSet.RunId);
        var bytes = ChangeSetReport.Write(changeSet);

        var existing = await ReadRowAsync(rowId, ct).ConfigureAwait(false);
        if (existing is null)
        {
            var created = await CreateRowAsync(changeSet, rowId, requestedBy, ct).ConfigureAwait(false);
            if (created.Refusal is { } refusal)
                return refusal;
            existing = created.Row!;
        }

        // The row this run's change set lives in, written now or by an earlier attempt: it must hold exactly these counts.
        if (!SameChangeSet(existing, changeSet))
        {
            _logger.LogWarning("Recalculation change set {RunId}: row {SimulationId} holds another change set ({Code})", changeSet.RunId, rowId, ChangeSetStoreCodes.Conflict);
            return ChangeSetSaveResult.Refused(ChangeSetStoreCodes.Conflict);
        }

        var status = existing.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value;
        if (status == StatusCompleted && existing.GetAttributeValue<EntityReference>(ReportFileColumn)?.Id == fileId)
            return new ChangeSetSaveResult(ChangeSetSaveOutcome.AlreadyStored, rowId, fileId);
        if (status is not (StatusRunning or StatusFailed))
        {
            _logger.LogWarning("Recalculation change set {RunId}: row {SimulationId} has status {Status} ({Code})", changeSet.RunId, rowId, status, ChangeSetStoreCodes.Conflict);
            return ChangeSetSaveResult.Refused(ChangeSetStoreCodes.Conflict);
        }

        var spec = new StoredFileRowSpec
        {
            FileId = fileId,
            Purpose = StoredFilePurpose.RulesSimulationReport,
            Parent = new StoredFileParent(StoredFileParentKind.RuleSimulation, rowId),
            Name = "recalculation-" + changeSet.RunId.ToString("D") + ".json",
            ContentType = ChangeSetReport.ContentType,
        };
        StoredFileCreateResult file;
        await using (var content = new MemoryStream(bytes, writable: false))
        {
            file = await _files.CreateRulesChangeSetReportFileAsync(spec, content, requestedBy, ct).ConfigureAwait(false);
        }

        if (!file.IsCreated)
        {
            _logger.LogWarning(
                "Recalculation change set {RunId}: report {FileId} refused ({FileCode}, owner {OwnerCode}); row {SimulationId} marked Failed ({Code})",
                changeSet.RunId, fileId, file.RefusalCode, file.OwnerRefusalCode, rowId, ChangeSetStoreCodes.ReportRefused);
            await _entities.UpdateAsync(Table, rowId, new Dictionary<string, object> { [StatusColumn] = new OptionSetValue(StatusFailed) }, ct)
                .ConfigureAwait(false);
            var detail = file.OwnerRefusalCode is null ? file.RefusalCode : file.RefusalCode + "|" + file.OwnerRefusalCode;
            return ChangeSetSaveResult.Refused(ChangeSetStoreCodes.ReportRefused, detail);
        }

        await _entities.UpdateAsync(Table, rowId, new Dictionary<string, object>
        {
            [ReportFileColumn] = new EntityReference(StoredFileSchema.Entity, fileId),
            [StatusColumn] = new OptionSetValue(StatusCompleted),
            [CompletedOnColumn] = _time.GetUtcNow().UtcDateTime,
        }, ct).ConfigureAwait(false);

        _logger.LogInformation(
            "Recalculation change set {RunId} stored: row {SimulationId}, report {FileId}, {ItemCount} items",
            changeSet.RunId, rowId, fileId, changeSet.Items.Count);
        return new ChangeSetSaveResult(ChangeSetSaveOutcome.Stored, rowId, fileId);
    }

    /// <summary>
    /// Reads the change set of <paramref name="runId"/>: the row (kind Recalculation, domain Docketing, Completed, its report lookup the
    /// run's own file id) and the report through <see cref="StoredFileService.OpenForProcessingAsync"/> (scan Clean or not scanned). The
    /// row's counts must equal the report's; anything else is <see cref="ChangeSetLoadOutcome.Invalid"/> (fail closed).
    /// </summary>
    public async Task<ChangeSetLoadResult> LoadAsync(Guid runId, CancellationToken ct)
    {
        if (runId == Guid.Empty)
            return new ChangeSetLoadResult(ChangeSetLoadOutcome.NotFound);

        var rowId = ReleaseManifestRow.RecalculationSimulationIdFor(runId);
        var fileId = ReleaseManifestRow.RecalculationReportFileIdFor(runId);
        var row = await ReadRowAsync(rowId, ct).ConfigureAwait(false);
        if (row is null)
            return new ChangeSetLoadResult(ChangeSetLoadOutcome.NotFound);

        if (row.GetAttributeValue<OptionSetValue>(KindColumn)?.Value != KindRecalculation
            || row.GetAttributeValue<OptionSetValue>(RuleDomains.PolicyDomainColumn)?.Value != RuleDomains.PolicyDomainDocketing)
        {
            return Invalid(runId, "the row is not a Docketing recalculation");
        }

        if (row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value != StatusCompleted)
            return new ChangeSetLoadResult(ChangeSetLoadOutcome.NotCompleted);

        if (row.GetAttributeValue<EntityReference>(ReportFileColumn)?.Id != fileId)
            return Invalid(runId, "the row's report is not the run's own file");

        var read = await _files.OpenForProcessingAsync(fileId, ct).ConfigureAwait(false);
        switch (read.Outcome)
        {
            case StoredFileProcessingOutcome.Ok when read.Content is not null:
                break;
            case StoredFileProcessingOutcome.Pending:
                return new ChangeSetLoadResult(ChangeSetLoadOutcome.ReportPending);
            default:
                _logger.LogWarning("Recalculation change set {RunId}: report {FileId} unavailable ({Outcome})", runId, fileId, read.Outcome);
                return new ChangeSetLoadResult(ChangeSetLoadOutcome.ReportUnavailable);
        }

        if (ChangeSetReport.Read(read.Content.ToMemory().Span, runId) is not { } report)
            return Invalid(runId, "the report is not a well-formed report of the run");

        var changeSet = new RecalculationChangeSet(runId, report.Items)
        {
            ReleaseId = report.ReleaseId,
            UnchangedCount = CountOf(row, UnchangedCountColumn) ?? -1,
            HeldCount = CountOf(row, HeldCountColumn) ?? -1,
            ErrorCount = CountOf(row, ErrorCountColumn) ?? -1,
            NotSelectedCount = report.NotSelectedCount,
            Origin = report.Origin,
            Renewals = report.Renewals,
            Omitted = report.Omitted,
            NotCalculated = report.NotCalculated,
            LeftOutByPerson = report.LeftOutByPerson,
            SecureWaiting = null,
        };
        return changeSet.Problem() is null && !changeSet.IsTooLarge && SameChangeSet(row, changeSet)
            ? new ChangeSetLoadResult(ChangeSetLoadOutcome.Found, changeSet)
            : Invalid(runId, "the row's counts do not match its report");
    }

    private ChangeSetLoadResult Invalid(Guid runId, string why)
    {
        _logger.LogWarning("Recalculation change set {RunId} cannot be read: {Why} ({Code})", runId, why, ChangeSetStoreCodes.Invalid);
        return new ChangeSetLoadResult(ChangeSetLoadOutcome.Invalid);
    }

    private async Task<(Entity? Row, ChangeSetSaveResult? Refusal)> CreateRowAsync(
        RecalculationChangeSet changeSet, Guid rowId, Guid? requestedBy, CancellationToken ct)
    {
        // 413a-2b (D6): the customer's restricted-content owner team above the application user's own business unit (OwnerQuestionOf),
        // for a person-started and a job-started change set alike; the requester decides nothing. Asked at write time, never cached.
        var owner = await _owners.ResolveOwnerAsync(OwnerQuestionOf(requestedBy), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
        {
            _logger.LogWarning(
                "Recalculation change set {RunId}: no owner resolved ({OwnerCode}); nothing was written ({Code})",
                changeSet.RunId, owner.RefusalCode, ChangeSetStoreCodes.OwnerUnresolved);
            return (null, ChangeSetSaveResult.Refused(ChangeSetStoreCodes.OwnerUnresolved, owner.RefusalCode));
        }

        var row = new Entity(Table, rowId)
        {
            [NameColumn] = NameOf(changeSet.RunId),
            [RuleDomains.PolicyDomainColumn] = new OptionSetValue(RuleDomains.PolicyDomainDocketing),
            [KindColumn] = new OptionSetValue(KindRecalculation),
            [StatusColumn] = new OptionSetValue(StatusRunning),
            [CreatedCountColumn] = changeSet.CreatedCount,
            [ChangedCountColumn] = changeSet.ChangedTaskCount,
            [SupersededCountColumn] = changeSet.SupersededCount,
            [UnchangedCountColumn] = changeSet.UnchangedCount,
            [HeldCountColumn] = changeSet.HeldCount,
            [ErrorCountColumn] = changeSet.ErrorCount,
        };
        owner.ApplyTo(row);
        try
        {
            await _entities.CreateAsync(row, ct).ConfigureAwait(false);
            return (row, null);
        }
        catch (Exception createFault) when (createFault is not OperationCanceledException)
        {
            // A concurrent attempt of the same run wrote the row first: carry on with what it wrote (the caller compares it).
            var again = await ReadRowAsync(rowId, ct).ConfigureAwait(false);
            if (again is null)
            {
                throw;
            }

            return (again, null);
        }
    }

    /// <summary>
    /// 413a-2b (D6): the simulation row's owner question — <see cref="RecordOwnershipContext.ForRulesChangeSet"/>, no parent, no caller.
    /// <paramref name="requestedBy"/> is recorded as the person who asked and decides nothing about the owner. The ONE call site of the
    /// change-set question for a row (<c>RulesChangeSetOwnerCallerGuardTests</c>).
    /// </summary>
    internal static RecordOwnershipContext OwnerQuestionOf(Guid? requestedBy) =>
        RecordOwnershipContext.ForRulesChangeSet(Table) with { RequestedBy = RecordRequester.Of(systemUserId: requestedBy) };

    /// <summary>True when <paramref name="row"/> is this run's recalculation row with exactly the counts of <paramref name="changeSet"/>.</summary>
    private static bool SameChangeSet(Entity row, RecalculationChangeSet changeSet) =>
        row.GetAttributeValue<OptionSetValue>(KindColumn)?.Value == KindRecalculation
        && row.GetAttributeValue<OptionSetValue>(RuleDomains.PolicyDomainColumn)?.Value == RuleDomains.PolicyDomainDocketing
        && string.Equals(row.GetAttributeValue<string>(NameColumn), NameOf(changeSet.RunId), StringComparison.Ordinal)
        && CountOf(row, CreatedCountColumn) == changeSet.CreatedCount
        && CountOf(row, ChangedCountColumn) == changeSet.ChangedTaskCount
        && CountOf(row, SupersededCountColumn) == changeSet.SupersededCount
        && CountOf(row, UnchangedCountColumn) == changeSet.UnchangedCount
        && CountOf(row, HeldCountColumn) == changeSet.HeldCount
        && CountOf(row, ErrorCountColumn) == changeSet.ErrorCount;

    private static int? CountOf(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value) && value is int count ? count : null;

    private async Task<Entity?> ReadRowAsync(Guid rowId, CancellationToken ct)
    {
        var query = new QueryExpression(Table) { ColumnSet = new ColumnSet(Columns), TopCount = 1 };
        query.Criteria.AddCondition(Table + "id", ConditionOperator.Equal, rowId);
        var found = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return found.Entities.FirstOrDefault();
    }
}
