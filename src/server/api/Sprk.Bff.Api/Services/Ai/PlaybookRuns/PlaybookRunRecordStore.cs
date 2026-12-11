// spaarkeai-mcp-bff-api-r2 task 005 (FR-13) — durable playbook run status.

using System.Security.Claims;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.PlaybookRuns;

/// <summary>
/// Reads and writes the durable record of a playbook run: one <c>sprk_playbookrun</c> row per run and one
/// <c>sprk_playbooknoderun</c> row per node the run reached. This is the one writer for every AI run kind
/// (<see cref="PlaybookRunKind"/>: engine, prompted, coded; the owner's run-record decision, 2026-11-25), so one
/// component owns the row shape (ADR-002). <see cref="PlaybookOrchestrationService"/> writes the engine's runs on the
/// run's own execution path (start, each node, completion — no background work, ADR-052) and reads them back here when
/// a run is not in its in-memory map. Other kinds' callers belong to the projects that own those runs; they take the
/// same <see cref="PlaybookRunRecord"/> request.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a separate class</b> (root CLAUDE.md §11): the orchestration service keeps ownership of run state; this type
/// only maps that state to the two existing tables and back. It goes through the app-only <see cref="IGenericEntityService"/>
/// (the BFF managed identity): the run record is the BFF's record of its own execution on organization-owned tables,
/// so a caller without create rights on them must not lose their run's status. The caller is recorded in
/// <c>sprk_triggeredby</c>. <see cref="IGenericEntityService"/> is the Dataverse seam tests double (ADR-038), so this
/// class needs no interface of its own (ADR-010).
/// </para>
/// <para>
/// <b>ADR-015.</b> Only identifiers, timings, counts, tokens, a node's numeric confidence score, the redacted error text
/// the REST run routes already return, and a summary built from counts are written. Document content, prompts, the
/// user's instructions and node output (text, structured data, tool results, warnings, previews) are never written.
/// </para>
/// <para>
/// Every method throws on failure. The caller decides what a failure means (for a write: log it and carry on).
/// Columns and choices: <c>projects/spaarkeai-mcp-bff-api-r2/notes/005-schema.md</c>.
/// </para>
/// </remarks>
public sealed class PlaybookRunRecordStore
{
    internal const string RunEntity = "sprk_playbookrun";
    internal const string RunIdColumn = "sprk_playbookrunid";
    internal const string NodeRunEntity = "sprk_playbooknoderun";

    internal const string NameColumn = "sprk_name";
    internal const string StatusColumn = "sprk_status";
    internal const string StartedOnColumn = "sprk_startedon";
    internal const string CompletedOnColumn = "sprk_completedon";
    internal const string ErrorMessageColumn = "sprk_errormessage";
    internal const string ModifiedOnColumn = "modifiedon";

    internal const string PlaybookColumn = "sprk_playbookid";
    internal const string TriggeredByColumn = "sprk_triggeredby";
    internal const string InputContextColumn = "sprk_inputcontextjson";
    internal const string CorrelationIdColumn = "sprk_correlationid";
    internal const string ErrorCodeColumn = "sprk_errorcode";
    internal const string RegardingEntityTypeColumn = "sprk_regardingentitytype";
    internal const string RegardingRecordIdColumn = "sprk_regardingrecordid";
    internal const string SummaryColumn = "sprk_summary";
    internal const string RunKindColumn = "sprk_runkind";
    internal const string ActionColumn = "sprk_analysisactionid";
    internal const string BindingColumn = "sprk_playbookconsumerid";
    internal const string ParentRunColumn = "sprk_parentrunid";

    /// <summary>FR-14 (spaarke-ai-platform-consolidation-r1 task 030, #3660): why the run started (<see cref="PlaybookRunTriggerSource"/>).</summary>
    internal const string TriggerSourceColumn = "sprk_triggersource";

    /// <summary>
    /// FR-24a / FR-15 (task 062; name agreed with mcp-r2 2026-12-08): the person the run acts on behalf of (lookup to <c>systemuser</c>,
    /// optional). Server-set from a verified source only (<see cref="PlaybookRunRecord.OnBehalfOf"/>); no request, tool or run argument
    /// reaches it.
    /// </summary>
    internal const string OnBehalfOfColumn = "sprk_onbehalfofuser";

    internal const string NodeRunRunColumn = "sprk_playbookrunid";
    internal const string NodeRunNodeColumn = "sprk_playbooknodeid";
    internal const string SequenceColumn = "sprk_sequence";
    internal const string DurationColumn = "sprk_durationms";
    internal const string TokensInColumn = "sprk_tokensin";
    internal const string TokensOutColumn = "sprk_tokensout";
    internal const string ConfidenceColumn = "sprk_confidence";

    internal const string PlaybookEntity = "sprk_analysisplaybook";
    internal const string NodeEntity = "sprk_playbooknode";
    internal const string ActionEntity = "sprk_analysisaction";
    internal const string BindingEntity = "sprk_playbookconsumer";
    internal const string SystemUserEntity = "systemuser";
    internal const string SystemUserOidColumn = "azureactivedirectoryobjectid";

    /// <summary>The table a linked run is regarding (task 037a).</summary>
    internal const string AnalysisEntity = "sprk_analysis";

    private const int NameMaxLength = 200;
    private const int ShortTextMaxLength = 100;
    private const int SummaryMaxLength = 4000;
    private const int ErrorMessageMaxLength = 100000;

    /// <summary><c>sprk_confidence</c> is a Decimal column, precision 10, range ±1000 (Add-PlaybookRunColumns.ps1).</summary>
    private const int ConfidenceDecimals = 10;

    private const double ConfidenceMaxMagnitude = 1000d;

    private static readonly JsonSerializerOptions InputContextJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// FR-14 (task 030): the upper bound on one fail-safe write (<see cref="TryWriteRunAsync"/>), the same bound the engine puts on its own
    /// record calls, so a slow Dataverse never holds a run.
    /// </summary>
    internal static readonly TimeSpan WriteBudget = TimeSpan.FromSeconds(5);

    /// <summary>Outcome code of a run record write that failed or timed out (the run carries on). The engine logs the same code.</summary>
    internal const string WriteFailedOutcome = "playbook_run_persist_failed";

    private readonly IGenericEntityService _dataverse;

    /// <summary>FR-14 / NFR-02 (task 030): <c>Analysis:SystemRunRecordsEnabled</c>, read once per scope. Off unless configured.</summary>
    private readonly bool _systemRunRecordsEnabled;

    /// <summary>
    /// FR-15 (task 031): the request a read decision asks in, for the admin policy and the caller's document or record access. Absent (a
    /// fixture, a background scope) means only a run's starter reads it, as before task 031.
    /// </summary>
    private readonly IHttpContextAccessor? _httpContextAccessor;

    private readonly ILogger<PlaybookRunRecordStore>? _logger;

    /// <summary>Task 037a: the analysis this scope's runs are regarding (<see cref="LinkRunsToAnalysis"/>).</summary>
    private Guid? _linkedAnalysis;

    /// <param name="dataverse">The app-only Dataverse seam.</param>
    /// <param name="analysisOptions">
    /// FR-14 (task 030): carries the System-run switch (<see cref="Sprk.Bff.Api.Configuration.AnalysisOptions.SystemRunRecordsEnabled"/>). Optional so
    /// existing fixtures construct without it; absent means the switch is off.
    /// </param>
    /// <param name="httpContextAccessor">
    /// FR-15 (task 031): the current request, where the read decision finds the admin policy and the caller's own access checks
    /// (<see cref="DecideReadAsync"/>). Optional: absent, a read is the starter's only.
    /// </param>
    /// <param name="logger">FR-15 (task 031): logs a faulted access check by outcome code, run id and error type only (ADR-015).</param>
    public PlaybookRunRecordStore(
        IGenericEntityService dataverse,
        Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Configuration.AnalysisOptions>? analysisOptions = null,
        IHttpContextAccessor? httpContextAccessor = null,
        ILogger<PlaybookRunRecordStore>? logger = null)
    {
        _dataverse = dataverse;
        _systemRunRecordsEnabled = analysisOptions?.Value.SystemRunRecordsEnabled ?? false;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
    }

    /// <summary>
    /// FR-14 / NFR-02 (task 030): whether a run that started for <paramref name="source"/> gets a row. A person's run always does. A run no
    /// person started (schedule, intake, app-only, system) does only when <c>Analysis:SystemRunRecordsEnabled</c> is on: it is off by
    /// default until run-record retention is decided (owner item A11, #3179; mcp-r2's volume condition, 2026-12-08). Every writer asks this
    /// BEFORE its first write, so a run that is not recorded writes nothing at all (no run row, no node rows).
    /// </summary>
    public bool Records(PlaybookRunTriggerSource source) => source == PlaybookRunTriggerSource.Person || _systemRunRecordsEnabled;

    /// <summary>
    /// FR-14 / NFR-02 (task 030): <see cref="WriteRunAsync"/>, fail-safe. Bounded by <see cref="WriteBudget"/> even if the Dataverse client
    /// ignores its token; never throws: a failed or timed-out write is logged with its outcome code, the operation, the run id, the error
    /// type and the elapsed time only (ADR-015), and returns <c>false</c>. The run's outcome never depends on it.
    /// </summary>
    internal async Task<bool> TryWriteRunAsync(PlaybookRunRecord run, string operation, ILogger logger)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var bound = new CancellationTokenSource(WriteBudget);
            await WriteRunAsync(run, bound.Token).WaitAsync(WriteBudget).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Playbook run record write failed; the run continues - Outcome: {Outcome}, Operation: {Operation}, RunId: {RunId}, RunKind: {RunKind}, TriggerSource: {TriggerSource}, ErrorType: {ErrorType}, ElapsedMs: {ElapsedMs}",
                WriteFailedOutcome, operation, run.RunId, run.Kind, run.TriggerSource, ex.GetType().Name, stopwatch.ElapsedMilliseconds);
            return false;
        }
    }

    /// <summary>
    /// FR-24a (task 062): the user <c>sprk_onbehalfofuser</c> carries for <paramref name="run"/>. A person's run acts for the person who
    /// started it, so for <see cref="PlaybookRunTriggerSource.Person"/> it is always the starter (<see cref="PlaybookRunRecord.TriggeredBy"/>),
    /// whatever <see cref="PlaybookRunRecord.OnBehalfOf"/> says: nothing new opens for a person's run (FR-15). Any other source carries the
    /// value its server-side producer verified (the schedule's owner, task 064; the intake requester, task 063), or none.
    /// </summary>
    internal static Guid? EffectiveOnBehalfOf(PlaybookRunRecord run)
    {
        var user = run.TriggerSource == PlaybookRunTriggerSource.Person ? run.TriggeredBy : run.OnBehalfOf;
        return user is { } id && id != Guid.Empty ? id : null;
    }

    /// <summary>
    /// Task 063f (mcp-r2's binding, 2026-12-11): the <c>onBehalfOfScope</c> stored for <paramref name="run"/>. A person's run stores none
    /// (its reads ignore the key), so its input context is byte-identical to before. Every other run stores it explicitly:
    /// <see cref="RunOnBehalfOfScope.Full"/> only when the run names an on-behalf-of person (<see cref="EffectiveOnBehalfOf"/>) AND its
    /// server-side producer passed Full (<see cref="PlaybookRunRecord.OnBehalfOfScope"/>, from <c>RunOnBehalfOfResolver</c>); otherwise
    /// <see cref="RunOnBehalfOfScope.Status"/>. Every upsert writes the whole record, so a terminal write built from the start record stores
    /// the same bytes; it never re-decides.
    /// </summary>
    internal static RunOnBehalfOfScope? StoredOnBehalfOfScope(PlaybookRunRecord run)
    {
        if (run.TriggerSource == PlaybookRunTriggerSource.Person)
        {
            return null;
        }

        return EffectiveOnBehalfOf(run) is not null && run.OnBehalfOfScope == RunOnBehalfOfScope.Full
            ? RunOnBehalfOfScope.Full
            : RunOnBehalfOfScope.Status;
    }

    /// <summary>
    /// Creates or updates the run's <c>sprk_playbookrun</c> row, keyed by the run id (an upsert on the primary key).
    /// </summary>
    /// <remarks>
    /// An upsert, so every write carries the whole run and any write can be repeated: a final write still lands when the
    /// start write failed, timed out after Dataverse committed it, or was never made.
    /// </remarks>
    public Task WriteRunAsync(PlaybookRunRecord run, CancellationToken cancellationToken)
    {
        var entity = new Entity(RunEntity, run.RunId)
        {
            [NameColumn] = Truncate($"{RunNamePrefix(run.Kind)} {run.RunId:D}", NameMaxLength),
            [RunKindColumn] = new OptionSetValue((int)run.Kind),
            // FR-14 (task 030): every row says why the run started. A row written before the column existed has none and reads as Person.
            [TriggerSourceColumn] = new OptionSetValue(ToTriggerSourceOption(run.TriggerSource)),
            // Task 061: sprk_inputcontextjson v1 (RunInputContext). Its documentIds member is the v0 one, so this file's v0 reader reads it.
            // Task 063f: a run no person started also stores its on-behalf-of scope (StoredOnBehalfOfScope); a person's run stores none.
            [InputContextColumn] = DurableWorkflows.RunInputContext.Serialize(
                run.DocumentIds, run.Arguments, review: null, onBehalfOfScope: StoredOnBehalfOfScope(run)),
        };

        // sprk_playbookid is optional since the run-record decision: a prompted or coded run has no playbook.
        if (run.PlaybookId is { } playbookId)
        {
            entity[PlaybookColumn] = new EntityReference(PlaybookEntity, playbookId);
        }

        if (run.ActionId is { } actionId)
        {
            entity[ActionColumn] = new EntityReference(ActionEntity, actionId);
        }

        if (run.BindingId is { } bindingId)
        {
            entity[BindingColumn] = new EntityReference(BindingEntity, bindingId);
        }

        if (run.ParentRunId is { } parentRunId)
        {
            entity[ParentRunColumn] = new EntityReference(RunEntity, parentRunId);
        }

        foreach (var (column, value) in RunStateFields(run))
        {
            entity[column] = value;
        }

        // FR-14 (task 030): sprk_triggeredby is optional. It is written only when a person started the run; a run no person started leaves
        // it empty, so the owner reads below return null for it (no starter to match).
        if (run.TriggeredBy is { } triggeredBy && triggeredBy != Guid.Empty)
        {
            entity[TriggeredByColumn] = new EntityReference(SystemUserEntity, triggeredBy);
        }

        // FR-24a (task 062): the person the run acts on behalf of, written only when the server knows one (EffectiveOnBehalfOf).
        if (EffectiveOnBehalfOf(run) is { } onBehalfOf)
        {
            entity[OnBehalfOfColumn] = new EntityReference(SystemUserEntity, onBehalfOf);
        }

        if (!string.IsNullOrEmpty(run.CorrelationId))
        {
            entity[CorrelationIdColumn] = Truncate(run.CorrelationId, ShortTextMaxLength);
        }

        // Task 037a: a run linked to its analysis is regarding that analysis, whatever record parameter it was given
        // (037-decisions §4, "both present": the analysis wins).
        if ((_linkedAnalysis is { } analysisId ? new PlaybookRunRegarding(AnalysisEntity, analysisId) : run.Regarding) is { } regarding)
        {
            entity[RegardingEntityTypeColumn] = Truncate(regarding.EntityLogicalName, ShortTextMaxLength);
            entity[RegardingRecordIdColumn] = regarding.RecordId.ToString("D");
        }

        return _dataverse.UpsertAsync(entity, cancellationToken);
    }

    /// <summary>
    /// spaarkeai-mcp-bff-api-r2 task 037a (D-037-engine): every run this store writes from now on, in this scope, is regarding the
    /// analysis <paramref name="analysisId"/> (<c>sprk_regardingentitytype</c> = <c>sprk_analysis</c>,
    /// <c>sprk_regardingrecordid</c> = its id), in place of the record the run's parameters name.
    /// </summary>
    /// <remarks>
    /// Only <c>DetachedPlaybookRunner</c> calls it, on the detached run's own scope, with the analysis it has just created for the caller
    /// (<c>PlaybookRunAnalysisIdGuardTests</c>). The store is scoped, so the link never reaches another request's runs; a run the engine
    /// starts inside the same run (the legacy wrapper's) is that analysis's run too. Set once: a second, different id is a programming
    /// error and throws.
    /// </remarks>
    internal void LinkRunsToAnalysis(Guid analysisId)
    {
        if (analysisId == Guid.Empty)
        {
            throw new ArgumentException("The analysis id is empty.", nameof(analysisId));
        }

        if (_linkedAnalysis is { } linked && linked != analysisId)
        {
            throw new InvalidOperationException("This scope's runs are already linked to another analysis.");
        }

        _linkedAnalysis = analysisId;
    }

    /// <summary>The analysis this scope's runs are linked to (<see cref="LinkRunsToAnalysis"/>), if any.</summary>
    internal Guid? LinkedAnalysis => _linkedAnalysis;

    /// <summary>Creates one <c>sprk_playbooknoderun</c> row for a node the run reached.</summary>
    public Task CreateNodeRunAsync(PlaybookNodeRunRecord node, CancellationToken cancellationToken)
    {
        var entity = new Entity(NodeRunEntity)
        {
            [NameColumn] = Truncate(node.Name, NameMaxLength),
            [NodeRunRunColumn] = new EntityReference(RunEntity, node.RunId),
            [StatusColumn] = new OptionSetValue(ToNodeOption(node.Outcome)),
            [SequenceColumn] = node.Sequence,
            [StartedOnColumn] = node.StartedAt.UtcDateTime,
            [CompletedOnColumn] = node.CompletedAt.UtcDateTime,
        };

        // sprk_playbooknodeid is optional since the run-record decision: an Action run's row has no playbook node.
        if (node.NodeId is { } nodeId && nodeId != Guid.Empty)
        {
            entity[NodeRunNodeColumn] = new EntityReference(NodeEntity, nodeId);
        }

        if (node.ActionId is { } actionId)
        {
            entity[ActionColumn] = new EntityReference(ActionEntity, actionId);
        }

        if (node.DurationMs is { } durationMs)
        {
            entity[DurationColumn] = (int)Math.Clamp(durationMs, 0, int.MaxValue);
        }

        if (node.TokensIn is { } tokensIn)
        {
            entity[TokensInColumn] = tokensIn;
        }

        if (node.TokensOut is { } tokensOut)
        {
            entity[TokensOutColumn] = tokensOut;
        }

        if (node.Confidence is { } confidence && double.IsFinite(confidence) && Math.Abs(confidence) <= ConfidenceMaxMagnitude)
        {
            entity[ConfidenceColumn] = Math.Round((decimal)confidence, ConfidenceDecimals);
        }

        var error = ProblemDetailsHelper.Redact(node.ErrorMessage);
        if (!string.IsNullOrEmpty(error))
        {
            entity[ErrorMessageColumn] = Truncate(error, ErrorMessageMaxLength);
        }

        return _dataverse.CreateAsync(entity, cancellationToken);
    }

    /// <summary>
    /// Reads a stored run and its node rows for its starter, the person it acts on behalf of (<c>sprk_onbehalfofuser</c>, task 062) or an
    /// administrator (<see cref="PlaybookRunReadScope.Full"/>): the detail read.
    /// See <see cref="GetOwnedRunAsync(Guid, ClaimsPrincipal, PlaybookRunReadScope, CancellationToken)"/>.
    /// </summary>
    public Task<StoredPlaybookRun?> GetOwnedRunAsync(Guid runId, ClaimsPrincipal caller, CancellationToken cancellationToken) =>
        GetOwnedRunAsync(runId, caller, PlaybookRunReadScope.Full, cancellationToken);

    /// <summary>
    /// Reads a stored run and its node rows for a caller the read rule lets read it (<see cref="DecideReadAsync"/>, FR-15): the run's
    /// starter (<c>sprk_triggeredby</c> → <c>systemuser.azureactivedirectoryobjectid</c>), an administrator, or, for a
    /// <see cref="PlaybookRunReadScope.Status"/> read of a run no person started only, a caller who can open the document or record it
    /// worked on (that reader's status leaves out the free-text error: <see cref="StoredPlaybookRun.ToStatus"/>). Task 062: the person the
    /// run acts on behalf of (<c>sprk_onbehalfofuser</c>) reads it as its starter does, at either scope. <see langword="null"/>
    /// when no row has this run id or the caller may not read it: one answer, so a denied caller does not learn the run exists. The decision
    /// runs before the node rows are read, so a denied caller's request costs no node query.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="caller">The request's principal (never a token). The run row is read app-only, as every read of this store is.</param>
    /// <param name="scope">What the read answers: the status only, or everything (detail, results).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<StoredPlaybookRun?> GetOwnedRunAsync(
        Guid runId, ClaimsPrincipal caller, PlaybookRunReadScope scope, CancellationToken cancellationToken)
    {
        var runQuery = new QueryExpression(RunEntity)
        {
            ColumnSet = ReadColumns(
                PlaybookColumn, StatusColumn, StartedOnColumn, CompletedOnColumn, ErrorMessageColumn,
                TriggeredByColumn, InputContextColumn, ErrorCodeColumn, ModifiedOnColumn, TriggerSourceColumn),
            TopCount = 1,
        };
        runQuery.Criteria.AddCondition(RunIdColumn, ConditionOperator.Equal, runId);

        var runs = await _dataverse.RetrieveMultipleAsync(runQuery, cancellationToken).ConfigureAwait(false);
        var row = runs.Entities.FirstOrDefault();
        if (row is null)
        {
            return null;
        }

        // A row with no playbook id is a prompted or coded run (the run-record decision made sprk_playbookid optional).
        // It has no PlaybookRunStatus shape (a playbook id is part of it), so this playbook run read does not return it:
        // the playbook run routes answer it like an unknown run id. A reader for the other kinds is a later addition to
        // this store. Checked before the owner lookup, so it costs no further query.
        if (row.GetAttributeValue<EntityReference>(PlaybookColumn) is not { } playbook || playbook.Id == Guid.Empty)
        {
            return null;
        }

        var (grant, startedByOid) = await DecideReadAsync(runId, row, caller, scope, cancellationToken).ConfigureAwait(false);
        if (grant == PlaybookRunReadGrant.None)
        {
            return null;
        }

        var nodeQuery = new QueryExpression(NodeRunEntity)
        {
            ColumnSet = new ColumnSet(
                NameColumn, NodeRunNodeColumn, StatusColumn, SequenceColumn, StartedOnColumn, CompletedOnColumn,
                DurationColumn, TokensInColumn, TokensOutColumn, ConfidenceColumn, ErrorMessageColumn),
        };
        nodeQuery.Criteria.AddCondition(NodeRunRunColumn, ConditionOperator.Equal, runId);
        nodeQuery.AddOrder(SequenceColumn, OrderType.Ascending);

        var nodeRows = await _dataverse.RetrieveMultipleAsync(nodeQuery, cancellationToken).ConfigureAwait(false);
        var nodes = new List<StoredPlaybookNodeRun>(nodeRows.Entities.Count);
        foreach (var nodeRow in nodeRows.Entities)
        {
            if (TryFromNodeOption(nodeRow.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value) is not { } outcome)
            {
                continue; // Pending / Running are never written by the orchestrator; ignore a foreign row.
            }

            nodes.Add(new StoredPlaybookNodeRun(
                NodeId: nodeRow.GetAttributeValue<EntityReference>(NodeRunNodeColumn)?.Id ?? Guid.Empty,
                Name: nodeRow.GetAttributeValue<string>(NameColumn) ?? string.Empty,
                Outcome: outcome,
                Sequence: nodeRow.GetAttributeValue<int?>(SequenceColumn) ?? 0,
                DurationMs: nodeRow.GetAttributeValue<int?>(DurationColumn),
                TokensIn: nodeRow.GetAttributeValue<int?>(TokensInColumn),
                TokensOut: nodeRow.GetAttributeValue<int?>(TokensOutColumn),
                Confidence: nodeRow.GetAttributeValue<decimal?>(ConfidenceColumn) is { } confidence ? (double)confidence : null,
                ErrorMessage: nodeRow.GetAttributeValue<string>(ErrorMessageColumn),
                CompletedAt: ToOffset(nodeRow.GetAttributeValue<DateTime?>(CompletedOnColumn)),
                StartedAt: ToOffset(nodeRow.GetAttributeValue<DateTime?>(StartedOnColumn))));
        }

        nodes.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));

        var statusValue = row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value;
        var state = TryFromRunOption(statusValue)
            ?? throw new InvalidOperationException($"sprk_playbookrun {runId} has an unknown sprk_status value {statusValue}.");

        return new StoredPlaybookRun(
            RunId: runId,
            PlaybookId: playbook.Id,
            State: state,
            StartedAt: ToOffset(row.GetAttributeValue<DateTime?>(StartedOnColumn)) ?? DateTimeOffset.MinValue,
            CompletedAt: ToOffset(row.GetAttributeValue<DateTime?>(CompletedOnColumn)),
            ErrorMessage: row.GetAttributeValue<string>(ErrorMessageColumn),
            DocumentIds: ReadDocumentIds(row.GetAttributeValue<string>(InputContextColumn)),
            StartedByOid: startedByOid,
            Nodes: nodes,
            ErrorCode: row.GetAttributeValue<string>(ErrorCodeColumn),
            ModifiedAt: ToOffset(row.GetAttributeValue<DateTime?>(ModifiedOnColumn)),
            TriggerSource: ReadTriggerSource(row))
        {
            ReadGrant = grant,
        };
    }

    /// <summary>
    /// spaarkeai-mcp-bff-api-r2 task 037b: what a stored run is regarding and the documents it ran on, for its starter, the person it acts
    /// on behalf of (<c>sprk_onbehalfofuser</c>, task 062) or an administrator
    /// (the same decision as <see cref="GetOwnedRunAsync(Guid, ClaimsPrincipal, CancellationToken)"/>, <see cref="DecideReadAsync"/>, at
    /// <see cref="PlaybookRunReadScope.Full"/>: the results read, which a document reader does not get, FR-15), or <see langword="null"/>
    /// when there is no such run, it is not a playbook run, or the caller may not read it. Identifiers only (ADR-015): no node row, no output. Read app-only,
    /// as every read of this store is; the results it points at are read as the caller.
    /// </summary>
    public async Task<PlaybookRunLink?> GetOwnedRunLinkAsync(Guid runId, ClaimsPrincipal caller, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = ReadColumns(PlaybookColumn, TriggeredByColumn, InputContextColumn, RegardingEntityTypeColumn, RegardingRecordIdColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RunIdColumn, ConditionOperator.Equal, runId);

        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        var row = rows.Entities.FirstOrDefault();
        if (row?.GetAttributeValue<EntityReference>(PlaybookColumn) is not { } playbook || playbook.Id == Guid.Empty)
        {
            return null;
        }

        if ((await DecideReadAsync(runId, row, caller, PlaybookRunReadScope.Full, cancellationToken).ConfigureAwait(false)).Grant
            == PlaybookRunReadGrant.None)
        {
            return null;
        }

        return new PlaybookRunLink(ReadRegarding(row), ReadDocumentIds(row.GetAttributeValue<string>(InputContextColumn)));
    }

    /// <summary>
    /// A stored coded Binding run for its starter, the person it acts on behalf of (<c>sprk_onbehalfofuser</c>, task 062) or an
    /// administrator (<see cref="PlaybookRunReadScope.Full"/>). See
    /// <see cref="GetOwnedCodedRunAsync(Guid, ClaimsPrincipal, PlaybookRunReadScope, CancellationToken)"/>.
    /// </summary>
    public Task<StoredCodedRun?> GetOwnedCodedRunAsync(Guid runId, ClaimsPrincipal caller, CancellationToken cancellationToken) =>
        GetOwnedCodedRunAsync(runId, caller, PlaybookRunReadScope.Full, cancellationToken);

    /// <summary>
    /// spaarkeai-mcp-bff-api-r2 task 032c: a stored CODED run (<see cref="PlaybookRunKind.Coded"/>, routed through a Binding) for a caller the
    /// read rule lets read it at <paramref name="scope"/> (the same decision as
    /// <see cref="GetOwnedRunAsync(Guid, ClaimsPrincipal, PlaybookRunReadScope, CancellationToken)"/>, <see cref="DecideReadAsync"/>), or <see langword="null"/>
    /// when there is no such row, it is not a coded Binding run, or the caller may not read it. Identifiers, state and timings only (ADR-015).
    /// <see cref="StoredCodedRun.StartedByOid"/> carries the starter, so a starter-only action (cancel) can tell the starter from a reader.
    /// </summary>
    /// <remarks>
    /// A sibling of <see cref="GetOwnedRunAsync(Guid, ClaimsPrincipal, PlaybookRunReadScope, CancellationToken)"/>, not a branch in it: that read backs the REST run status and detail routes, whose answer
    /// for a run with no playbook (an unknown run) stays byte-identical. Read app-only, as every read of this store is.
    /// </remarks>
    public async Task<StoredCodedRun?> GetOwnedCodedRunAsync(
        Guid runId, ClaimsPrincipal caller, PlaybookRunReadScope scope, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = ReadColumns(
                RunKindColumn, BindingColumn, StatusColumn, StartedOnColumn, CompletedOnColumn, ErrorCodeColumn, TriggeredByColumn, ModifiedOnColumn,
                RegardingEntityTypeColumn, RegardingRecordIdColumn, TriggerSourceColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RunIdColumn, ConditionOperator.Equal, runId);

        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        var row = rows?.Entities?.FirstOrDefault();
        if (row is null
            || row.GetAttributeValue<OptionSetValue>(RunKindColumn)?.Value != (int)PlaybookRunKind.Coded
            || row.GetAttributeValue<EntityReference>(BindingColumn) is not { } binding
            || binding.Id == Guid.Empty)
        {
            return null;
        }

        var (grant, startedByOid) = await DecideReadAsync(runId, row, caller, scope, cancellationToken).ConfigureAwait(false);
        if (grant == PlaybookRunReadGrant.None)
        {
            return null;
        }

        var statusValue = row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value;
        var state = TryFromRunOption(statusValue)
            ?? throw new InvalidOperationException($"sprk_playbookrun {runId} has an unknown sprk_status value {statusValue}.");

        return new StoredCodedRun(
            runId,
            binding.Id,
            state,
            ToOffset(row.GetAttributeValue<DateTime?>(StartedOnColumn)) ?? DateTimeOffset.MinValue,
            ToOffset(row.GetAttributeValue<DateTime?>(CompletedOnColumn)),
            row.GetAttributeValue<string>(ErrorCodeColumn),
            ReadRegarding(row),
            ToOffset(row.GetAttributeValue<DateTime?>(ModifiedOnColumn)),
            ReadTriggerSource(row))
        {
            StartedByOid = startedByOid,
        };
    }

    /// <summary>Same Entra object id: both parse as GUIDs and are equal (case and format insensitive).</summary>
    internal static bool IsSameOid(string? storedOid, string callerOid) =>
        Guid.TryParse(storedOid, out var stored) && Guid.TryParse(callerOid, out var caller) && stored == caller;

    // ---- FR-15 (spaarke-ai-platform-consolidation-r1 task 031): the one run-row read decision ---------------------------------------------
    // ADR-008 tension, Path C (spec "ADR Tensions"): the document or record a run worked on comes from the run row, not from the request, so
    // no endpoint filter can name it. The decision is a service-side check under A1, here in the store's reads, so REST (through
    // PlaybookOrchestrationService) and MCP (through DetachedPlaybookRunner) apply the same rule. No new access algorithm: the admin test is
    // the registered "SystemAdmin" policy, the document test is IAiAuthorizationService, the record test is AuthorizationService's
    // entity-generic caller check. The run row stays an app-only read (ADR-028); the caller's token stays in the request, inside those checks.
    // uac-r2 (#4013): end users hold no Dataverse privilege on sprk_playbookrun, so this rule is the only way a non-starter reads a row; no
    // role grant is involved. The review-run reads of specialist-legal-agents-contracts-r2 do NOT use this decision (they stay starter-only).

    /// <summary>The registered policy that names an administrator (<c>AuthorizationModule</c>: the Admin or SystemAdmin app role).</summary>
    internal const string AdminPolicy = "SystemAdmin";

    /// <summary>The run-row value naming a document subject (<c>sprk_regardingentitytype</c>; the app-only analysis writes it).</summary>
    internal const string DocumentEntity = "sprk_document";

    /// <summary>
    /// The bound on the ONE document or record access check a read makes for a run no person started (mcp-r2's budget condition: the MCP
    /// tool budget is 30 s, the REST read's whole store call 5 s). Past it the check answers "may not read", never a fault.
    /// </summary>
    internal static readonly TimeSpan ReadAccessCheckBudget = TimeSpan.FromSeconds(3);

    /// <summary>Outcome code of an admin or access check that faulted or ran past its budget (the read answers as for an unknown run).</summary>
    internal const string ReadAccessCheckFailedOutcome = "playbook_run_read_check_failed";

    /// <summary>
    /// FR-15 seam for task 062 ("on behalf of"): the lookup columns to <c>systemuser</c> whose person reads a run as its starter does. Today
    /// the starter, and (task 062) <see cref="OnBehalfOfColumn"/>; every read selects them (<see cref="ReadColumns"/>) and
    /// <see cref="DecideReadAsync"/> grants an on-behalf-of person <see cref="PlaybookRunReadGrant.OnBehalfOf"/>. That grant is
    /// starter-equivalent for status and for detail and results (<c>Full</c>), and never for cancel (starter only). Task 063f: on a run no
    /// person started, only when the stored scope is Full (<see cref="OnBehalfOfScopeOf"/>); otherwise the person reads the status only
    /// (<see cref="PlaybookRunReadGrant.OnBehalfOfStatus"/>). A disabled or unreadable user reaches nothing.
    /// </summary>
    internal static readonly IReadOnlyList<string> PersonReaderColumns = [TriggeredByColumn, OnBehalfOfColumn];

    /// <summary>The columns <see cref="DecideReadAsync"/> reads from a run row; every owner read selects them (<see cref="ReadColumns"/>).</summary>
    private static readonly string[] ReadAccessColumns =
        [.. PersonReaderColumns, TriggerSourceColumn, InputContextColumn, RegardingEntityTypeColumn, RegardingRecordIdColumn];

    /// <summary>A read's own columns plus the decision's, each once.</summary>
    private static ColumnSet ReadColumns(params string[] columns) =>
        new([.. columns.Concat(ReadAccessColumns).Distinct(StringComparer.Ordinal)]);

    /// <summary>
    /// FR-15: whether <paramref name="caller"/> may read the run <paramref name="row"/>, and the run's starter oid. In order, cheapest first:
    /// <list type="number">
    ///   <item>the starter (<c>sprk_triggeredby</c>): <see cref="PlaybookRunReadGrant.Starter"/>. The same lookup and comparison as before
    ///   task 031, so the starter's read and answer are unchanged and cost no further call;</item>
    ///   <item>the person the run acts on behalf of (<c>sprk_onbehalfofuser</c>, task 062): <see cref="PlaybookRunReadGrant.OnBehalfOf"/>.
    ///   For a person's run that user is the starter, so nothing new opens. Task 063f: for a run no person started, that person reads it
    ///   as a starter does only when the run's stored scope is Full (<see cref="OnBehalfOfScopeOf"/>); otherwise a Status read is
    ///   <see cref="PlaybookRunReadGrant.OnBehalfOfStatus"/> and a Full read goes on to step 3. The person's lookup reads
    ///   <c>isdisabled</c> too (K-a: a disabled or unreadable user matches nobody) and is bounded by <see cref="ReadAccessCheckBudget"/>
    ///   and caught (K-b: a fault matches nobody and is logged);</item>
    ///   <item>an administrator (the <see cref="AdminPolicy"/> policy, evaluated on the principal's claims): <see cref="PlaybookRunReadGrant.Admin"/>,
    ///   any run;</item>
    ///   <item>for a <see cref="PlaybookRunReadScope.Status"/> read of a run no person started only (<see cref="IsUnattended"/>: trigger source
    ///   Schedule, Intake, AppOnly or System AND no <c>sprk_triggeredby</c>), a caller who can open the run's subject (<see cref="SubjectOf"/>): ONE access check, as the caller, bounded by
    ///   <see cref="ReadAccessCheckBudget"/>: <see cref="PlaybookRunReadGrant.SubjectReader"/>. A person's run stays its starter's and the
    ///   administrators'. A <see cref="PlaybookRunReadScope.Full"/> read (detail, results) never reaches this step: FR-15 gives such a reader
    ///   the status and failure reason only, never what the run produced.</item>
    /// </list>
    /// Anything else, and any fault in steps 3 and 4, is <see cref="PlaybookRunReadGrant.None"/>: the caller gets the unknown-run answer.
    /// </summary>
    /// <remarks>
    /// Steps 3 and 4 ask in the current request (<see cref="IHttpContextAccessor"/>), and only when its principal has the caller's oid: the
    /// policy and the access checks resolve from its services, and the access checks take the caller's token from it themselves. With no such
    /// request (a fixture, a background scope) only the starter reads.
    /// </remarks>
    private async Task<(PlaybookRunReadGrant Grant, string? StartedByOid)> DecideReadAsync(
        Guid runId, Entity row, ClaimsPrincipal caller, PlaybookRunReadScope scope, CancellationToken cancellationToken)
    {
        var startedByOid = await ReadTriggeredByOidAsync(
            row.GetAttributeValue<EntityReference>(TriggeredByColumn), cancellationToken).ConfigureAwait(false);
        var callerOid = CallerResolution.ResolveObjectId(caller);
        if (callerOid is null)
        {
            return (PlaybookRunReadGrant.None, startedByOid);
        }

        if (IsSameOid(startedByOid, callerOid))
        {
            return (PlaybookRunReadGrant.Starter, startedByOid);
        }

        var starterId = row.GetAttributeValue<EntityReference>(TriggeredByColumn)?.Id ?? Guid.Empty;
        // Task 063f (uac-r2 F1): a status-scope on-behalf-of person is remembered, not answered at once, so an administrator who is also that
        // person still gets the admin step's answer.
        var statusScopePerson = false;
        foreach (var column in PersonReaderColumns.Where(c => c != TriggeredByColumn))
        {
            var reader = row.GetAttributeValue<EntityReference>(column);
            if (reader is null || reader.Id == Guid.Empty || reader.Id == starterId)
            {
                // No such person, or the starter again (already compared above): no further lookup.
                continue;
            }

            // Task 063f (uac-r2, second pass): the person's lookup and the read-time No Access step share ONE ReadAccessCheckBudget, so the
            // person's step never runs past it (the engine bounds the whole store call at 5 s).
            var personStepStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!await IsOnBehalfOfCallerAsync(runId, reader, callerOid, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            // Task 063f (uac-r2 and mcp-r2, 2026-12-11): how far the on-behalf-of person reads is the scope decided at the start. A
            // person's run reads Full as before (the key is ignored; no further check). Any other run reads Full only when its stored key
            // says "full" AND, at this read, no No Access entry walls the person off the run's subject (uac-r2 F2); a wall, an unverifiable
            // answer, a fault or the budget passing leaves the person at status scope.
            if (OnBehalfOfScopeOf(row) == RunOnBehalfOfScope.Full
                && (ReadTriggerSource(row) == PlaybookRunTriggerSource.Person
                    || await IsNotWalledOffSubjectAsync(
                        runId, row, reader.Id, ReadAccessCheckBudget - System.Diagnostics.Stopwatch.GetElapsedTime(personStepStarted),
                        cancellationToken).ConfigureAwait(false)))
            {
                return (PlaybookRunReadGrant.OnBehalfOf, startedByOid);
            }

            // A status-scope person: a Status read is granted below, after the admin step; a Full read is not on this grant.
            statusScopePerson |= scope == PlaybookRunReadScope.Status;
        }

        var http = _httpContextAccessor?.HttpContext;
        if (http?.RequestServices is null || !IsSameOid(CallerResolution.ResolveObjectId(http.User), callerOid))
        {
            return (statusScopePerson ? PlaybookRunReadGrant.OnBehalfOfStatus : PlaybookRunReadGrant.None, startedByOid);
        }

        if (await IsAdminAsync(runId, http, caller).ConfigureAwait(false))
        {
            return (PlaybookRunReadGrant.Admin, startedByOid);
        }

        if (statusScopePerson)
        {
            return (PlaybookRunReadGrant.OnBehalfOfStatus, startedByOid);
        }

        if (scope != PlaybookRunReadScope.Status || !IsUnattended(row) || SubjectOf(row) is not { } subject)
        {
            return (PlaybookRunReadGrant.None, startedByOid);
        }

        return await CanOpenSubjectAsync(runId, subject, http, caller, callerOid, cancellationToken).ConfigureAwait(false)
            ? (PlaybookRunReadGrant.SubjectReader, startedByOid)
            : (PlaybookRunReadGrant.None, startedByOid);
    }

    /// <summary>
    /// FR-15: a run no person started (030's trigger sources other than Person) with no recorded starter. A row with no
    /// <c>sprk_triggersource</c> reads as Person (<see cref="ReadTriggerSource"/>), so every row from before task 030 stays starter-only.
    /// </summary>
    internal static bool IsUnattended(Entity row) =>
        ReadTriggerSource(row) != PlaybookRunTriggerSource.Person
        && (row.GetAttributeValue<EntityReference>(TriggeredByColumn)?.Id ?? Guid.Empty) == Guid.Empty;

    /// <summary>
    /// Task 063f (mcp-r2's binding, 2026-12-11): how far the on-behalf-of person of <paramref name="row"/> reads it. A person's run (030: a
    /// row with no trigger source reads as Person) ignores the key and reads Full, as before. Any other run reads Full only when its
    /// <c>sprk_inputcontextjson</c> says exactly <c>"full"</c>; a missing, unreadable or unknown value is Status (fail closed).
    /// </summary>
    internal static RunOnBehalfOfScope OnBehalfOfScopeOf(Entity row) =>
        ReadTriggerSource(row) == PlaybookRunTriggerSource.Person
        || RunInputContext.Read(row.GetAttributeValue<string>(InputContextColumn)).OnBehalfOfScope == RunOnBehalfOfScope.Full
            ? RunOnBehalfOfScope.Full
            : RunOnBehalfOfScope.Status;

    /// <summary>
    /// FR-15: the ONE record whose access decides a non-starter's read of a run no person started (mcp-r2's budget condition: one check per
    /// read, never a loop over <c>sprk_inputcontextjson</c>): the run's first document (<see cref="RunInputContext.Read"/>, v0 and v1),
    /// else the record it is regarding when that is a document or a record the existing caller check can answer (matter, project, work
    /// assignment, invoice: <see cref="SemanticSearchAuthorizationFilter.TryResolveAuthorizableEntitySet"/>). <see langword="null"/> when
    /// the run has neither, and nobody but an administrator (or its starter or on-behalf-of person, steps 1 and 2) reads it.
    /// </summary>
    internal static PlaybookRunRegarding? SubjectOf(Entity row)
    {
        var firstDocument = RunInputContext.Read(row.GetAttributeValue<string>(InputContextColumn)).DocumentIds
            .FirstOrDefault(id => id != Guid.Empty);
        if (firstDocument != Guid.Empty)
        {
            return new PlaybookRunRegarding(DocumentEntity, firstDocument);
        }

        return ReadRegarding(row) is { } regarding
               && (string.Equals(regarding.EntityLogicalName, DocumentEntity, StringComparison.OrdinalIgnoreCase)
                   || SemanticSearchAuthorizationFilter.TryResolveAuthorizableEntitySet(regarding.EntityLogicalName, out _))
            ? regarding
            : null;
    }

    /// <summary>The <see cref="AdminPolicy"/> policy on the caller's principal. No policy service, an unknown policy or a fault: not an administrator.</summary>
    private async Task<bool> IsAdminAsync(Guid runId, HttpContext http, ClaimsPrincipal caller)
    {
        try
        {
            if (http.RequestServices.GetService<Microsoft.AspNetCore.Authorization.IAuthorizationService>() is not { } policies)
            {
                return false;
            }

            return (await Microsoft.AspNetCore.Authorization.AuthorizationServiceExtensions
                .AuthorizeAsync(policies, caller, AdminPolicy).ConfigureAwait(false)).Succeeded;
        }
        catch (Exception ex)
        {
            LogCheckFailed(runId, "admin", ex);
            return false;
        }
    }

    /// <summary>
    /// The caller's Read on <paramref name="subject"/>, asked once: a document through <see cref="IAiAuthorizationService"/> (Read, plus the
    /// external document narrowing), a record through <see cref="Spaarke.Core.Auth.AuthorizationService.GetCallerRecordAccessAsync"/> (Read).
    /// Both evaluate AS THE CALLER and take the caller's token from the request themselves (it is never passed to or kept by this store). A
    /// missing service, a fault or the budget passing answers false.
    /// </summary>
    private async Task<bool> CanOpenSubjectAsync(
        Guid runId, PlaybookRunRegarding subject, HttpContext http, ClaimsPrincipal caller, string callerOid, CancellationToken cancellationToken)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(ReadAccessCheckBudget);
        try
        {
            var check = string.Equals(subject.EntityLogicalName, DocumentEntity, StringComparison.OrdinalIgnoreCase)
                ? CanOpenDocumentAsync(http, caller, subject.RecordId, bound.Token)
                : CanOpenRecordAsync(http, callerOid, subject, bound.Token);
            return await check.WaitAsync(ReadAccessCheckBudget, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogCheckFailed(runId, subject.EntityLogicalName, ex);
            return false;
        }
    }

    private static async Task<bool> CanOpenDocumentAsync(HttpContext http, ClaimsPrincipal caller, Guid documentId, CancellationToken cancellationToken)
    {
        if (http.RequestServices.GetService<IAiAuthorizationService>() is not { } documents)
        {
            return false;
        }

        var result = await documents.AuthorizeAsync(caller, [documentId], http, cancellationToken).ConfigureAwait(false);
        return result.Success && result.AuthorizedDocumentIds.Contains(documentId);
    }

    private static async Task<bool> CanOpenRecordAsync(
        HttpContext http, string callerOid, PlaybookRunRegarding record, CancellationToken cancellationToken)
    {
        if (!SemanticSearchAuthorizationFilter.TryResolveAuthorizableEntitySet(record.EntityLogicalName, out var entitySet)
            || http.RequestServices.GetService<Spaarke.Core.Auth.AuthorizationService>() is not { } records)
        {
            return false;
        }

        var snapshot = await records.GetCallerRecordAccessAsync(
            callerOid, entitySet, record.RecordId, TokenHelper.ExtractBearerTokenOrNull(http), cancellationToken).ConfigureAwait(false);
        return Spaarke.Core.Auth.OperationAccessPolicy.HasRequiredRights(snapshot.AccessRights, "read");
    }

    private void LogCheckFailed(Guid runId, string check, Exception ex) =>
        _logger?.LogWarning(
            "Playbook run read check failed; the read answers as for an unknown run - Outcome: {Outcome}, RunId: {RunId}, Check: {Check}, ErrorType: {ErrorType}",
            ReadAccessCheckFailedOutcome, runId, check, ex.GetType().Name);

    /// <summary>What the run is regarding (<c>sprk_regardingentitytype</c> / <c>sprk_regardingrecordid</c>), or <see langword="null"/>.</summary>
    private static PlaybookRunRegarding? ReadRegarding(Entity row)
    {
        var regardingType = row.GetAttributeValue<string>(RegardingEntityTypeColumn);
        return !string.IsNullOrWhiteSpace(regardingType)
               && Guid.TryParse(row.GetAttributeValue<string>(RegardingRecordIdColumn), out var regardingId)
               && regardingId != Guid.Empty
            ? new PlaybookRunRegarding(regardingType, regardingId)
            : null;
    }

    // ---- FR-04 (spaarke-ai-platform-consolidation-r1 task 013, #3658): the shared cancel request -------------------------------------
    // A run's stop is shared state, so a cancel taken on one BFF instance reaches the instance running the run (ADR-009: the existing
    // distributed cache through ITenantCache; no new store, column or table). It lives beside the run record because the engine and the
    // detached runner both use it; it is not a Dataverse write.

    /// <summary>The cache resource of a recorded stop (key <c>tenant:{tid}:playbook-run-cancel:{runId}:v1</c>).</summary>
    internal const string CancelRequestResource = "playbook-run-cancel";

    internal const int CancelRequestVersion = 1;

    /// <summary>A recorded stop outlives any run that could read it (<see cref="PlaybookRunLimits.StaleRunningAfter"/>), then expires.</summary>
    internal static readonly TimeSpan CancelRequestTtl = PlaybookRunLimits.StaleRunningAfter;

    /// <summary>The bound on one between-steps read of the stop, so a slow cache never holds a run.</summary>
    internal static readonly TimeSpan CancelCheckBudget = TimeSpan.FromSeconds(2);

    /// <summary>Outcome code of a between-steps read that faulted or timed out (the run carries on).</summary>
    internal const string CancelCheckFailedOutcome = "playbook_run_cancel_check_failed";

    /// <summary>
    /// Records a stop for run <paramref name="runId"/> under the caller's tenant. The caller's ownership of the run is checked BEFORE this
    /// (<c>IPlaybookRunAi.CancelAsCallerAsync</c>). <c>false</c> when nothing can be recorded (no tenant claim, no cache); a cache fault throws.
    /// </summary>
    internal static async Task<bool> RequestCancelAsync(HttpContext caller, Guid runId, CancellationToken cancellationToken)
    {
        var tenantId = Infrastructure.Authentication.TenantResolution.ResolveTenantId(caller.User);
        if (tenantId is null || runId == Guid.Empty || caller.RequestServices?.GetService<Infrastructure.Cache.ITenantCache>() is not { } cache)
        {
            return false;
        }

        await cache.SetStringAsync(
            tenantId, CancelRequestResource, runId.ToString("D"), CancelRequestVersion, "1", ttl: CancelRequestTtl, ct: cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Whether a stop is recorded for run <paramref name="runId"/> under the tenant of the principal the run acts as
    /// (<paramref name="runContext"/>: the run's own caller context, the request's or the detached one). Read between steps by
    /// the run's own execution path (no background work, ADR-052). Never throws: a run with no request services, tenant or cache has no
    /// shared stop, and a faulted or slow read (bounded by <see cref="CancelCheckBudget"/>) is logged with its outcome code and error type
    /// only (ADR-015) and reads as "not cancelled", so the run carries on.
    /// </summary>
    internal static async Task<bool> IsCancelRequestedAsync(HttpContext? runContext, Guid runId, ILogger logger)
    {
        try
        {
            var tenantId = Infrastructure.Authentication.TenantResolution.ResolveTenantId(runContext?.User);
            if (tenantId is null || runId == Guid.Empty || runContext?.RequestServices?.GetService<Infrastructure.Cache.ITenantCache>() is not { } cache)
            {
                return false;
            }

            using var bound = new CancellationTokenSource(CancelCheckBudget);
            var stop = await cache
                .GetStringAsync(tenantId, CancelRequestResource, runId.ToString("D"), CancelRequestVersion, ct: bound.Token)
                .WaitAsync(CancelCheckBudget)
                .ConfigureAwait(false);
            return stop is not null;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Playbook run cancel check failed; the run continues - Outcome: {Outcome}, RunId: {RunId}, ErrorType: {ErrorType}",
                CancelCheckFailedOutcome, runId, ex.GetType().Name);
            return false;
        }
    }

    private async Task<string?> ReadTriggeredByOidAsync(EntityReference? triggeredBy, CancellationToken cancellationToken)
    {
        if (triggeredBy is null || triggeredBy.Id == Guid.Empty)
        {
            return null;
        }

        var query = new QueryExpression(SystemUserEntity)
        {
            ColumnSet = new ColumnSet(SystemUserOidColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, triggeredBy.Id);

        var users = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        var oid = users.Entities.FirstOrDefault()?.GetAttributeValue<Guid?>(SystemUserOidColumn);
        return oid is { } value && value != Guid.Empty ? value.ToString("D") : null;
    }

    /// <summary>Check name logged when the read-time No Access veto faults or runs past its budget (uac-r2 F2).</summary>
    internal const string OnBehalfOfNoAccessCheck = "on_behalf_of_no_access";

    /// <summary>
    /// Task 063f (uac-r2 F2, 2026-12-11): whether THE No Access decision still lets <paramref name="personId"/> reach the run's stored subject:
    /// the record it is regarding and every document in <c>sprk_inputcontextjson</c>, each asked through the evaluator's shared No Access
    /// step (<see cref="Sprk.Bff.Api.Services.Ai.Nodes.NotificationRecipientAccess.CheckNoAccessAsync"/>: every governing root, a document's
    /// core ancestors included, and every secure record they are filed under), as the start decision asked it. All of them, one after
    /// another, inside what is left of the person's one <see cref="ReadAccessCheckBudget"/> after the lookup (<paramref name="remaining"/>;
    /// a linked token and <c>WaitAsync</c>). Anything but Allowed on every one
    /// (a wall, an unverifiable answer, no subject, no request or evaluator to ask with, a fault, the budget passing) is <c>false</c>; a
    /// fault or timeout is logged with the outcome code, run id, check and error type only. A lost Read with no wall is NOT checked here
    /// (accepted as K1: the results body is still read as the caller). Only the caller's own cancellation propagates.
    /// </summary>
    private async Task<bool> IsNotWalledOffSubjectAsync(
        Guid runId, Entity row, Guid personId, TimeSpan remaining, CancellationToken cancellationToken)
    {
        var targets = new List<(string Table, Guid Id)>();
        if (ReadRegarding(row) is { } regarding)
        {
            targets.Add((regarding.EntityLogicalName.Trim().ToLowerInvariant(), regarding.RecordId));
        }

        foreach (var documentId in RunInputContext.Read(row.GetAttributeValue<string>(InputContextColumn)).DocumentIds)
        {
            if (documentId != Guid.Empty && !targets.Contains((DocumentEntity, documentId)))
            {
                targets.Add((DocumentEntity, documentId));
            }
        }

        if (targets.Count == 0)
        {
            return false;
        }

        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            if (remaining <= TimeSpan.Zero)
            {
                // The lookup used the whole shared budget: nothing is left to ask with.
                throw new TimeoutException();
            }

            bound.CancelAfter(remaining);
            var access = _httpContextAccessor?.HttpContext?.RequestServices?
                .GetService<Sprk.Bff.Api.Services.Ai.Nodes.NotificationRecipientAccess>();
            if (access is null)
            {
                return false;
            }

            return await AllNotWalledAsync(access, personId, targets, bound.Token)
                .WaitAsync(remaining, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogCheckFailed(runId, OnBehalfOfNoAccessCheck, ex);
            return false;
        }
    }

    private static async Task<bool> AllNotWalledAsync(
        Sprk.Bff.Api.Services.Ai.Nodes.NotificationRecipientAccess access, Guid personId, List<(string Table, Guid Id)> targets,
        CancellationToken token)
    {
        foreach (var (table, id) in targets)
        {
            if (await access.CheckNoAccessAsync(personId, table, id, token).ConfigureAwait(false)
                != Sprk.Bff.Api.Services.Ai.Nodes.NotificationRecipientDecision.Allowed)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The <c>systemuser</c> column K-a reads with the on-behalf-of person's oid.</summary>
    internal const string SystemUserDisabledColumn = "isdisabled";

    /// <summary>Check name logged when the on-behalf-of lookup faults or runs past its budget (K-b).</summary>
    internal const string OnBehalfOfCheck = "on_behalf_of";

    /// <summary>
    /// Task 063f (uac-r2 K-a and K-b, 2026-12-11): whether <paramref name="person"/> is the caller. One app-only lookup of the person's oid
    /// and <c>isdisabled</c>, bounded by <see cref="ReadAccessCheckBudget"/> (a linked token and <c>WaitAsync</c>, so a client that ignores
    /// its token is still cut off) and caught. A person who is disabled, whose flag cannot be read, or who is not there matches nobody (K-a).
    /// A fault or timeout matches nobody and is logged with the outcome code, run id, check and error type only (K-b); the decision then goes
    /// on to the admin and subject steps. Only the caller's own cancellation propagates.
    /// </summary>
    private async Task<bool> IsOnBehalfOfCallerAsync(Guid runId, EntityReference person, string callerOid, CancellationToken cancellationToken)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(ReadAccessCheckBudget);
        try
        {
            var query = new QueryExpression(SystemUserEntity)
            {
                ColumnSet = new ColumnSet(SystemUserOidColumn, SystemUserDisabledColumn),
                TopCount = 1,
            };
            query.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, person.Id);

            var users = await _dataverse.RetrieveMultipleAsync(query, bound.Token)
                .WaitAsync(ReadAccessCheckBudget, cancellationToken).ConfigureAwait(false);
            var user = users?.Entities?.FirstOrDefault();
            if (user?.GetAttributeValue<bool?>(SystemUserDisabledColumn) is not false)
            {
                return false;
            }

            return user.GetAttributeValue<Guid?>(SystemUserOidColumn) is { } oid && oid != Guid.Empty && IsSameOid(oid.ToString("D"), callerOid);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogCheckFailed(runId, OnBehalfOfCheck, ex);
            return false;
        }
    }

    private static IEnumerable<(string Column, object Value)> RunStateFields(PlaybookRunRecord run)
    {
        yield return (StatusColumn, new OptionSetValue(ToRunOption(run.State)));
        yield return (StartedOnColumn, run.StartedAt.UtcDateTime);

        if (run.CompletedAt is { } completedAt)
        {
            yield return (CompletedOnColumn, completedAt.UtcDateTime);
        }

        if (!string.IsNullOrEmpty(run.ErrorMessage))
        {
            yield return (ErrorMessageColumn, Truncate(ProblemDetailsHelper.Redact(run.ErrorMessage)!, ErrorMessageMaxLength));
        }

        if (!string.IsNullOrEmpty(run.ErrorCode))
        {
            yield return (ErrorCodeColumn, Truncate(run.ErrorCode, ShortTextMaxLength));
        }

        if (!string.IsNullOrEmpty(run.Summary))
        {
            yield return (SummaryColumn, Truncate(run.Summary, SummaryMaxLength));
        }
    }

    private static string RunNamePrefix(PlaybookRunKind kind) => kind switch
    {
        PlaybookRunKind.Engine => "Playbook run",
        PlaybookRunKind.Prompted => "Prompted run",
        PlaybookRunKind.Coded => "Coded run",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown run kind."),
    };

    /// <summary>
    /// FR-14 (task 030): <c>sprk_triggersource</c>, a local choice on <c>sprk_playbookrun</c> (Spaarke's 100000000+ values,
    /// <c>scripts/dataverse/Add-PlaybookRunColumns.ps1</c>). Throws for a value outside the enum, as <see cref="RunNamePrefix"/> does for a kind.
    /// </summary>
    internal static int ToTriggerSourceOption(PlaybookRunTriggerSource source) => Enum.IsDefined(source)
        ? (int)source
        : throw new ArgumentOutOfRangeException(nameof(source), source, "Unknown trigger source.");

    /// <summary>
    /// FR-14 (task 030, mcp-r2's condition): the trigger source a stored row reads as. A row with no <c>sprk_triggersource</c> (every row
    /// written before the column, and there is no backfill) or with a value this build does not know reads as
    /// <see cref="PlaybookRunTriggerSource.Person"/>: before task 030 only a person's runs were recorded.
    /// </summary>
    internal static PlaybookRunTriggerSource ReadTriggerSource(Entity row) =>
        row.GetAttributeValue<OptionSetValue>(TriggerSourceColumn)?.Value is { } value && Enum.IsDefined(typeof(PlaybookRunTriggerSource), value)
            ? (PlaybookRunTriggerSource)value
            : PlaybookRunTriggerSource.Person;

    /// <summary><c>sprk_playbookrunstatus</c>: 0 Pending, 1 Running, 2 Completed, 3 Failed, 4 Cancelled (read on dev 2026-11-25).</summary>
    internal static int ToRunOption(PlaybookRunState state) => state switch
    {
        PlaybookRunState.Pending => 0,
        PlaybookRunState.Running => 1,
        PlaybookRunState.Completed => 2,
        PlaybookRunState.Failed => 3,
        PlaybookRunState.Cancelled => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown run state."),
    };

    private static PlaybookRunState? TryFromRunOption(int? value) => value switch
    {
        0 => PlaybookRunState.Pending,
        1 => PlaybookRunState.Running,
        2 => PlaybookRunState.Completed,
        3 => PlaybookRunState.Failed,
        4 => PlaybookRunState.Cancelled,
        _ => null,
    };

    /// <summary><c>sprk_noderunstatus</c>: 2 Completed, 3 Failed, 4 Skipped (0 Pending and 1 Running are not written).</summary>
    internal static int ToNodeOption(PlaybookNodeRunOutcome outcome) => outcome switch
    {
        PlaybookNodeRunOutcome.Completed => 2,
        PlaybookNodeRunOutcome.Failed => 3,
        PlaybookNodeRunOutcome.Skipped => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown node outcome."),
    };

    private static PlaybookNodeRunOutcome? TryFromNodeOption(int? value) => value switch
    {
        2 => PlaybookNodeRunOutcome.Completed,
        3 => PlaybookNodeRunOutcome.Failed,
        4 => PlaybookNodeRunOutcome.Skipped,
        _ => null,
    };

    private static Guid[] ReadDocumentIds(string? inputContextJson)
    {
        if (string.IsNullOrWhiteSpace(inputContextJson))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<InputContext>(inputContextJson, InputContextJson)?.DocumentIds?.ToArray() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static DateTimeOffset? ToOffset(DateTime? value) =>
        value is { } dateTime ? new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)) : null;

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    /// <summary>The identifiers-only content of <c>sprk_inputcontextjson</c>.</summary>
    private sealed record InputContext(IReadOnlyList<Guid> DocumentIds);
}

/// <summary>Outcome of a node as stored on its <c>sprk_playbooknoderun</c> row.</summary>
public enum PlaybookNodeRunOutcome
{
    /// <summary>The node stored a successful output.</summary>
    Completed,

    /// <summary>The node stored a failed output.</summary>
    Failed,

    /// <summary>The node was skipped before it produced an output (branch not selected, dependency skip).</summary>
    Skipped,
}

/// <summary>The record subject of a run: a Dataverse table logical name and a row id.</summary>
public sealed record PlaybookRunRegarding(string EntityLogicalName, Guid RecordId);

/// <summary>
/// How a run executed (<c>sprk_runkind</c>, a choice on <c>sprk_playbookrun</c>). The numeric values are the choice's
/// option values (Spaarke's 100000000+ convention, <c>scripts/dataverse/Add-PlaybookRunColumns.ps1</c>).
/// </summary>
public enum PlaybookRunKind
{
    /// <summary>A playbook run on the node engine (<see cref="PlaybookOrchestrationService"/>).</summary>
    Engine = 100000000,

    /// <summary>A single prompted Action run.</summary>
    Prompted = 100000001,

    /// <summary>A coded-workflow run.</summary>
    Coded = 100000002,
}

/// <summary>
/// FR-14 (spaarke-ai-platform-consolidation-r1 task 030, #3660): why a run started (<c>sprk_triggersource</c>, a local choice on
/// <c>sprk_playbookrun</c>; agreed with mcp-r2, the owner of the run columns, 2026-12-08). The numeric values are the choice's option values
/// (Spaarke's 100000000+ convention, <c>scripts/dataverse/Add-PlaybookRunColumns.ps1</c>). Orthogonal to <see cref="PlaybookRunKind"/>: the
/// kind says how the run executed, the source says what started it. A stored row without a value reads as <see cref="Person"/>.
/// </summary>
public enum PlaybookRunTriggerSource
{
    /// <summary>A person started the run (an HTTP route, Copilot, a detached caller run). The only source that sets <c>sprk_triggeredby</c>.</summary>
    Person = 100000000,

    /// <summary>A schedule started it (<c>PlaybookSchedulerJob</c>'s per-user fan-out). No person is in the run.</summary>
    Schedule = 100000001,

    /// <summary>The intake pipeline started it (reserved for the runner core, task 063; nothing writes it yet).</summary>
    Intake = 100000002,

    /// <summary>App-only document analysis started it (the profile-on-upload and Office profile jobs, <c>AppOnlyAnalysisService</c>).</summary>
    AppOnly = 100000003,

    /// <summary>Any other background job with no person in the run (e.g. the insights-ingest job).</summary>
    System = 100000004,
}

/// <summary>
/// The run-level values written to <c>sprk_playbookrun</c>: the one write request for every run kind.
/// </summary>
/// <remarks>
/// <b>Extension point.</b> This is an object with init-only members, not a positional parameter list, so a later
/// addition (another column, or a write mode such as a "required" mode that fails closed for a gated side-effect run) is
/// one more member with a default. No existing caller changes. Today every write is fail-safe: the store throws, and its
/// caller logs <c>playbook_run_persist_failed</c> and carries on. The engine writes <see cref="Kind"/>
/// <see cref="PlaybookRunKind.Engine"/> and sets none of the Action, Binding or parent-run references.
/// </remarks>
public sealed record PlaybookRunRecord
{
    public required Guid RunId { get; init; }

    /// <summary>The playbook (engine runs); <c>null</c> for a prompted or coded run.</summary>
    public Guid? PlaybookId { get; init; }

    public PlaybookRunKind Kind { get; init; } = PlaybookRunKind.Engine;

    /// <summary>
    /// FR-14 (task 030): why the run started, written on every row (<c>sprk_triggersource</c>). Defaults to
    /// <see cref="PlaybookRunTriggerSource.Person"/>, the only source whose run has a starter (<see cref="TriggeredBy"/>).
    /// </summary>
    public PlaybookRunTriggerSource TriggerSource { get; init; } = PlaybookRunTriggerSource.Person;

    public required PlaybookRunState State { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? CompletedAt { get; init; }

    public string? ErrorMessage { get; init; }

    public string? ErrorCode { get; init; }

    /// <summary>The person who started the run (<c>sprk_triggeredby</c>, optional since task 030); <c>null</c> when no person did.</summary>
    public Guid? TriggeredBy { get; init; }

    /// <summary>
    /// FR-24a (task 062): the person the run acts on behalf of (<c>sprk_onbehalfofuser</c>, optional), set by SERVER code from a verified
    /// source only; <c>null</c> when none. It is never read from a request, an MCP tool input or a run argument (<c>onBehalfOf*</c> is a
    /// reserved argument name). For a <see cref="PlaybookRunTriggerSource.Person"/> run the writer uses <see cref="TriggeredBy"/>
    /// whatever this says (<see cref="PlaybookRunRecordStore.EffectiveOnBehalfOf"/>). Tasks 064 (the schedule's owner) and 063 (the intake
    /// requester) set it for their runs. It carries an id, no token, and authorizes nothing beyond FR-15 reads of this row.
    /// </summary>
    public Guid? OnBehalfOf { get; init; }

    /// <summary>
    /// Task 063f (uac-r2 and mcp-r2 bindings, 2026-12-11): how far the on-behalf-of person may read a run no person started, decided once at
    /// the start by server code (<c>RunOnBehalfOfResolver</c>) and stored as <c>onBehalfOfScope</c> in <c>sprk_inputcontextjson</c>
    /// (<see cref="PlaybookRunRecordStore.StoredOnBehalfOfScope"/>). <c>null</c> stores Status. Ignored for a person's run. Never read from a
    /// request, a tool input or a run argument; a terminal write carries the start record's value, it never re-decides.
    /// </summary>
    public RunOnBehalfOfScope? OnBehalfOfScope { get; init; }

    public string? CorrelationId { get; init; }

    public PlaybookRunRegarding? Regarding { get; init; }

    public IReadOnlyList<Guid> DocumentIds { get; init; } = [];

    /// <summary>
    /// Task 061 (FR-24a): the run's arguments, stored in <c>sprk_inputcontextjson</c> v1 as references and small values only
    /// (<see cref="DurableWorkflows.RunInputContext"/>); <c>null</c> stores none. Never read back into model-visible text.
    /// </summary>
    public RunArguments? Arguments { get; init; }

    public string? Summary { get; init; }

    /// <summary>The <c>sprk_analysisaction</c> a prompted or coded run executed.</summary>
    public Guid? ActionId { get; init; }

    /// <summary>The <c>sprk_playbookconsumer</c> (Binding) row the run was routed through.</summary>
    public Guid? BindingId { get; init; }

    /// <summary>The <c>sprk_playbookrun</c> that started this run (a nested run).</summary>
    public Guid? ParentRunId { get; init; }
}

/// <summary>The node-level values written to <c>sprk_playbooknoderun</c>.</summary>
public sealed record PlaybookNodeRunRecord
{
    public required Guid RunId { get; init; }

    /// <summary>The playbook node (engine runs); <c>null</c> (or empty) for an Action run's row.</summary>
    public Guid? NodeId { get; init; }

    public required string Name { get; init; }

    public required PlaybookNodeRunOutcome Outcome { get; init; }

    public required int Sequence { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }

    public long? DurationMs { get; init; }

    public int? TokensIn { get; init; }

    public int? TokensOut { get; init; }

    public double? Confidence { get; init; }

    public string? ErrorMessage { get; init; }

    /// <summary>The <c>sprk_analysisaction</c> the row stands for (a prompted or coded run).</summary>
    public Guid? ActionId { get; init; }
}

/// <summary>
/// FR-15 (spaarke-ai-platform-consolidation-r1 task 031): why the run-row read decision let a caller read a run (internal to the store's
/// reads; the answer a caller gets does not carry it).
/// </summary>
internal enum PlaybookRunReadGrant
{
    /// <summary>Not readable: the caller gets the unknown-run answer.</summary>
    None,

    /// <summary>The caller started the run (<c>sprk_triggeredby</c>).</summary>
    Starter,

    /// <summary>Task 062: the person the run acts on behalf of (<c>sprk_onbehalfofuser</c>); read as the starter is, never cancel.</summary>
    OnBehalfOf,

    /// <summary>The caller passes the SystemAdmin policy: every run.</summary>
    Admin,

    /// <summary>A run no person started, and the caller can open the document or record it worked on.</summary>
    SubjectReader,

    /// <summary>
    /// Task 063f: the on-behalf-of person (<c>sprk_onbehalfofuser</c>) of a run no person started whose stored scope is Status: a Status
    /// read only, with the subject reader's fields (no free-text error); never the detail, the results or cancel.
    /// </summary>
    OnBehalfOfStatus,
}

/// <summary>
/// FR-15 (spaarke-ai-platform-consolidation-r1 task 031): what a run read answers, which decides who may make it.
/// </summary>
public enum PlaybookRunReadScope
{
    /// <summary>
    /// Everything the run has (the detail route, the results read): its starter, the person it acts on behalf of (<c>sprk_onbehalfofuser</c>,
    /// task 062) and administrators only. The default.
    /// </summary>
    Full = 0,

    /// <summary>
    /// The run's status only (state, counts, timings, failure category and reason code; no free text): the <see cref="Full"/> readers, and
    /// also a reader of the document or record a run no person started worked on.
    /// </summary>
    Status = 1,
}

/// <summary>
/// Task 037b: what a stored run is regarding and the documents it ran on (identifiers only), from <c>sprk_regardingentitytype</c> /
/// <c>sprk_regardingrecordid</c> and <c>sprk_inputcontextjson</c>.
/// </summary>
public sealed record PlaybookRunLink(PlaybookRunRegarding? Regarding, Guid[] DocumentIds);

/// <summary>
/// Task 032c: a stored coded Binding run read back for its starter (<see cref="PlaybookRunRecordStore.GetOwnedCodedRunAsync"/>):
/// identifiers, state, timings and the stable error code only.
/// </summary>
public sealed record StoredCodedRun(
    Guid RunId,
    Guid BindingId,
    PlaybookRunState State,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string? ErrorCode,
    PlaybookRunRegarding? Regarding,
    DateTimeOffset? ModifiedAt = null,
    PlaybookRunTriggerSource TriggerSource = PlaybookRunTriggerSource.Person)
{
    /// <summary>
    /// FR-15 (task 031): the Entra oid of the run's starter (<c>sprk_triggeredby</c>), or <see langword="null"/> for a run no person started.
    /// The read may now return the row to the on-behalf-of person (task 062), an administrator or a document reader too; an action only the
    /// starter may take (cancel) compares
    /// this, as the engine's run does with <see cref="StoredPlaybookRun.StartedByOid"/>.
    /// </summary>
    public string? StartedByOid { get; init; }

    /// <summary>The latest sign of life of the run (#3178): the newest of the row's <c>modifiedon</c>, its start and its completion.</summary>
    public DateTimeOffset? LastActivityAt => StoredRunStaleness.Latest(ModifiedAt, CompletedAt, StartedAt);

    /// <summary>
    /// #3178: this Binding run as a read reports it, by the same rule as <see cref="StoredPlaybookRun.AsTimedOutIfStale"/>
    /// (<see cref="StoredRunStaleness"/>): a run still Pending or Running with no update past <paramref name="limit"/> was lost (a restart
    /// mid-run, or a final write that failed) and reads Failed with <see cref="PlaybookRunReasonCodes.TimedOut"/>. <c>null</c> when not
    /// stale. Pure: the stored row is not changed.
    /// </summary>
    public StoredCodedRun? AsTimedOutIfStale(DateTimeOffset now, TimeSpan limit) =>
        StoredRunStaleness.IsStale(State, LastActivityAt, now, limit)
            ? this with { State = PlaybookRunState.Failed, ErrorCode = PlaybookRunReasonCodes.TimedOut, CompletedAt = null }
            : null;
}

/// <summary>
/// #3178: the one read-time staleness rule for a stored run, shared by <see cref="StoredPlaybookRun"/> (playbook runs, REST and MCP status)
/// and <see cref="StoredCodedRun"/> (Binding runs, MCP) so the two cannot drift: a run still Pending or Running whose latest activity is more
/// than the limit (<see cref="PlaybookRunLimits.StaleRunningAfter"/>) before now was lost. A run with no recorded time is never stale.
/// </summary>
internal static class StoredRunStaleness
{
    /// <summary>The newest of the given times, ignoring null and <see cref="DateTimeOffset.MinValue"/> (an unknown start); <c>null</c> if none.</summary>
    public static DateTimeOffset? Latest(params DateTimeOffset?[] times)
    {
        DateTimeOffset? latest = null;
        foreach (var time in times)
        {
            if (time is { } value && value != DateTimeOffset.MinValue && (latest is null || value > latest))
            {
                latest = value;
            }
        }

        return latest;
    }

    /// <summary>
    /// FR-14 (task 030, mcp-r2's staleness condition): how long a stored run of <paramref name="source"/> may say Running with no update
    /// before a read reports it timed out. A person's run: <see cref="PlaybookRunLimits.StaleRunningAfter"/> (60 minutes; every caller run
    /// is capped at 50). A run no person started has no such cap (a scheduled fan-out, an app-only analysis, a background job), so the
    /// 60-minute rule would report a legitimate long run as lost: it gets <see cref="UnattendedStaleRunningAfter"/>.
    /// </summary>
    public static TimeSpan LimitFor(PlaybookRunTriggerSource source) =>
        source == PlaybookRunTriggerSource.Person ? PlaybookRunLimits.StaleRunningAfter : UnattendedStaleRunningAfter;

    /// <summary>
    /// FR-14 (task 030): the staleness limit of a run no person started: 24 hours. No such run has a cap shorter than a day; the scheduler
    /// starts each playbook at most once a day, so a scheduled run still Running a day later has been overtaken by the next one.
    /// </summary>
    public static readonly TimeSpan UnattendedStaleRunningAfter = TimeSpan.FromHours(24);

    /// <summary>True when the run is Pending or Running and its <paramref name="lastActivity"/> is more than <paramref name="limit"/> before <paramref name="now"/>.</summary>
    public static bool IsStale(PlaybookRunState state, DateTimeOffset? lastActivity, DateTimeOffset now, TimeSpan limit) =>
        state is PlaybookRunState.Running or PlaybookRunState.Pending && lastActivity is { } last && now - last > limit;
}

/// <summary>A node row read back from <c>sprk_playbooknoderun</c>.</summary>
public sealed record StoredPlaybookNodeRun(
    Guid NodeId,
    string Name,
    PlaybookNodeRunOutcome Outcome,
    int Sequence,
    int? DurationMs,
    int? TokensIn,
    int? TokensOut,
    double? Confidence,
    string? ErrorMessage,
    DateTimeOffset? CompletedAt = null,
    DateTimeOffset? StartedAt = null);

/// <summary>
/// A run read back from Dataverse, mapped to the same response types the in-memory run produces
/// (<see cref="PlaybookRunStatus"/>, <see cref="PlaybookRunDetail"/>). Fields the store never holds (ADR-015) come back
/// null: <see cref="PlaybookRunStatus.Outputs"/>, <see cref="NodeRunDetail.OutputPreview"/> and
/// <see cref="PlaybookRunDetail.UserContext"/>.
/// </summary>
public sealed record StoredPlaybookRun(
    Guid RunId,
    Guid PlaybookId,
    PlaybookRunState State,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string? ErrorMessage,
    Guid[] DocumentIds,
    string? StartedByOid,
    IReadOnlyList<StoredPlaybookNodeRun> Nodes,
    string? ErrorCode = null,
    DateTimeOffset? ModifiedAt = null,
    PlaybookRunTriggerSource TriggerSource = PlaybookRunTriggerSource.Person)
{
    /// <summary>The error text of a run read as timed out (#3178): fixed and non-sensitive.</summary>
    internal const string TimedOutMessage = "The run did not finish and was marked timed out.";

    /// <summary>FR-15 (task 031): why the read decision returned this run to the caller (<see cref="PlaybookRunStatus.ReadGrantedToNonStarter"/>).</summary>
    internal PlaybookRunReadGrant ReadGrant { get; init; }

    /// <summary>
    /// The latest sign of life of the run: the newest of the run row's <c>modifiedon</c>, its start and completion, and each node row's
    /// start and completion. <c>null</c> when the record holds no time at all (a record with none is never judged stale).
    /// </summary>
    public DateTimeOffset? LastActivityAt =>
        StoredRunStaleness.Latest([.. Nodes.SelectMany(n => new[] { n.StartedAt, n.CompletedAt }), ModifiedAt, CompletedAt, StartedAt]);

    /// <summary>
    /// #3178: this run as a read reports it. A run still Pending or Running whose <see cref="LastActivityAt"/> is more than
    /// <paramref name="limit"/> before <paramref name="now"/> was lost (a restart, or a final write that failed): it reads Failed with
    /// <see cref="PlaybookRunReasonCodes.TimedOut"/> (category transient). <c>null</c> when the run is not stale. Pure: the stored row is
    /// not changed.
    /// </summary>
    public StoredPlaybookRun? AsTimedOutIfStale(DateTimeOffset now, TimeSpan limit) =>
        StoredRunStaleness.IsStale(State, LastActivityAt, now, limit)
            ? this with
            {
                State = PlaybookRunState.Failed,
                ErrorMessage = TimedOutMessage,
                ErrorCode = PlaybookRunReasonCodes.TimedOut,
                CompletedAt = null,
            }
            : null;

    /// <summary>
    /// The run's metrics, derived the way <see cref="PlaybookRunContext.GetMetrics"/> counts them: every node that stored
    /// an output (Completed or Failed row) is in the total, tokens are summed over successful nodes, and skipped nodes
    /// are counted separately.
    /// </summary>
    public PlaybookRunMetrics GetMetrics(DateTimeOffset now)
    {
        var completed = Nodes.Where(n => n.Outcome == PlaybookNodeRunOutcome.Completed).ToList();
        var failed = Nodes.Count(n => n.Outcome == PlaybookNodeRunOutcome.Failed);

        return new PlaybookRunMetrics
        {
            TotalNodes = completed.Count + failed,
            CompletedNodes = completed.Count,
            FailedNodes = failed,
            SkippedNodes = Nodes.Count(n => n.Outcome == PlaybookNodeRunOutcome.Skipped),
            TotalTokensIn = completed.Sum(n => n.TokensIn ?? 0),
            TotalTokensOut = completed.Sum(n => n.TokensOut ?? 0),
            Duration = (CompletedAt ?? now) - StartedAt,
        };
    }

    /// <summary>The status the run status route serializes; <paramref name="now"/> ends the duration of an unfinished run.</summary>
    public PlaybookRunStatus ToStatus(DateTimeOffset now) => new()
    {
        RunId = RunId,
        PlaybookId = PlaybookId,
        State = State,
        StartedAt = StartedAt,
        CompletedAt = CompletedAt,
        CurrentNodeId = Nodes.Count == 0 ? null : Nodes[^1].NodeId,
        // FR-15: a document or record reader gets the status without the run's free-text error (it can quote the run's inputs); the
        // failure category says why it failed. Task 063f: so does an on-behalf-of person at Status scope.
        ErrorMessage = ReadGrant is PlaybookRunReadGrant.SubjectReader or PlaybookRunReadGrant.OnBehalfOfStatus ? null : ErrorMessage,
        Metrics = GetMetrics(now),
        Outputs = null,
        StartedByOid = StartedByOid,
        FailureCode = State == PlaybookRunState.Failed ? ErrorCode : null,
        FailureCategory = State == PlaybookRunState.Failed ? PlaybookFailureCategories.FromCode(ErrorCode) : null,
        ReadGrant = ReadGrant,
    };

    /// <summary>The detail the run detail route serializes.</summary>
    public PlaybookRunDetail ToDetail(DateTimeOffset now)
    {
        var metrics = GetMetrics(now);

        return new PlaybookRunDetail
        {
            RunId = RunId,
            PlaybookId = PlaybookId,
            State = State.ToString(),
            StartedAt = StartedAt,
            CompletedAt = CompletedAt,
            DurationMs = CompletedAt.HasValue ? (long)(CompletedAt.Value - StartedAt).TotalMilliseconds : null,
            TotalNodes = metrics.TotalNodes,
            CompletedNodes = metrics.CompletedNodes,
            FailedNodes = metrics.FailedNodes,
            SkippedNodes = metrics.SkippedNodes,
            TotalTokensIn = metrics.TotalTokensIn,
            TotalTokensOut = metrics.TotalTokensOut,
            ErrorMessage = ErrorMessage,
            DocumentIds = DocumentIds,
            UserContext = null,
            NodeDetails = Nodes
                .Where(n => n.Outcome != PlaybookNodeRunOutcome.Skipped)
                .Select(n => new NodeRunDetail
                {
                    NodeId = n.NodeId,
                    NodeName = n.Name,
                    OutputVariable = n.Name,
                    Success = n.Outcome == PlaybookNodeRunOutcome.Completed,
                    DurationMs = n.DurationMs,
                    TokensIn = n.TokensIn,
                    TokensOut = n.TokensOut,
                    Confidence = n.Confidence,
                    ErrorMessage = ProblemDetailsHelper.Redact(n.ErrorMessage),
                    OutputPreview = null,
                })
                .ToArray(),
        };
    }
}
