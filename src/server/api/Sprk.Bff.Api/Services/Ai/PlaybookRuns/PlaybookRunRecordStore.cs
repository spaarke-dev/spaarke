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
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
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
/// user's instructions and node output (text, structured data, tool results, warnings, previews) are never written. The ONE exception is
/// the redline summary of task 021 (<see cref="RecordRedlineSummaryAsync"/>): one <c>change:</c> row per substantive change of a counterparty's
/// markup holds that change's clause number, the position topic, and a bounded one-line model-written summary in <c>sprk_outputjson</c> (an
/// existing column; nothing else ever writes it). Defined here, per ADR-015: location, those rows of that run; authorization, only the starter reads
/// them (<see cref="GetOwnedReviewRunDetailAsync"/>), and only once the run is Completed; retention and deletion, the same unresolved known limit as every
/// run row (notes 005, limit 6). No document text, clause text, position text or removed/added text is stored.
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
    internal const string CreatedOnColumn = "createdon";

    internal const string PlaybookColumn = "sprk_playbookid";
    internal const string TriggeredByColumn = "sprk_triggeredby";
    internal const string InputContextColumn = "sprk_inputcontextjson";

    /// <summary>The node-run Memo column the redline summary rows (task 021) keep their one bounded JSON object in; written by no other method of this store.</summary>
    internal const string OutputJsonColumn = "sprk_outputjson";
    internal const string CorrelationIdColumn = "sprk_correlationid";
    internal const string ErrorCodeColumn = "sprk_errorcode";
    internal const string RegardingEntityTypeColumn = "sprk_regardingentitytype";
    internal const string RegardingRecordIdColumn = "sprk_regardingrecordid";
    internal const string SummaryColumn = "sprk_summary";
    internal const string RunKindColumn = "sprk_runkind";
    internal const string ActionColumn = "sprk_analysisactionid";
    internal const string BindingColumn = "sprk_playbookconsumerid";
    internal const string ParentRunColumn = "sprk_parentrunid";

    // specialist-legal-agents-contracts-r2 task 012 (FR-05, FR-06, FR-10, FR-13; columns confirmed by mcp-r2 2026-12-07).
    internal const string ProfileVersionColumn = "sprk_profileversion";
    internal const string ProfileHashColumn = "sprk_profilehash"; // owner decision 2026-12-08 (FR-15); confirmed by mcp-r2 2026-12-08
    internal const string GateDecisionColumn = "sprk_gatedecision";
    internal const string RouteCodeColumn = "sprk_routecode";
    internal const string ReviewRefColumn = "sprk_reviewref";
    internal const string ConversationHashColumn = "sprk_conversationhash";
    internal const string AgentHashColumn = "sprk_agenthash";
    internal const string ProfileVersionEntity = "sprk_agentprofileversion";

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
    private const int RouteCodeMaxLength = 50;
    private const int HashMaxLength = 128;

    /// <summary>How many rows a route-code lookup reads at most (a 4-character code can repeat across conversations).</summary>
    private const int RouteCodeLookupTop = 10;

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

    /// <summary>Measures and bounds the on-behalf-of person's step, so a test spends its budget without real seconds (#4548).</summary>
    private readonly TimeProvider _time;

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
    /// <param name="time">#4548: the clock of the on-behalf-of person's step. Optional: absent, the system clock.</param>
    public PlaybookRunRecordStore(
        IGenericEntityService dataverse,
        Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Configuration.AnalysisOptions>? analysisOptions = null,
        IHttpContextAccessor? httpContextAccessor = null,
        ILogger<PlaybookRunRecordStore>? logger = null,
        TimeProvider? time = null)
    {
        _dataverse = dataverse;
        _systemRunRecordsEnabled = analysisOptions?.Value.SystemRunRecordsEnabled ?? false;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
        _time = time ?? TimeProvider.System;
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
    public Task WriteRunAsync(PlaybookRunRecord run, CancellationToken cancellationToken) =>
        _dataverse.UpsertAsync(RowOf(run), cancellationToken);

    /// <summary>The whole <c>sprk_playbookrun</c> row of <paramref name="run"/>, keyed by the run id.</summary>
    private Entity RowOf(PlaybookRunRecord run)
    {
        var entity = new Entity(RunEntity, run.RunId)
        {
            [NameColumn] = Truncate($"{RunNamePrefix(run.Kind)} {run.RunId:D}", NameMaxLength),
            [RunKindColumn] = new OptionSetValue((int)run.Kind),
            // FR-14 (task 030): every row says why the run started. A row written before the column existed has none and reads as Person.
            [TriggerSourceColumn] = new OptionSetValue(ToTriggerSourceOption(run.TriggerSource)),
            // Task 061: sprk_inputcontextjson v1 (RunInputContext). Its documentIds member is the v0 one, so this file's v0 reader reads it.
            // Task 063f: a run no person started also stores its on-behalf-of scope (StoredOnBehalfOfScope); a person's run stores none.
            // contracts-r2 tasks 020/021: a review run also stores its review keys (type, side, operation) at the top level.
            [InputContextColumn] = DurableWorkflows.RunInputContext.Serialize(
                run.DocumentIds, run.Arguments, review: ReviewKeysOf(run), onBehalfOfScope: StoredOnBehalfOfScope(run)),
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

        foreach (var (column, value) in ReviewFields(run))
        {
            entity[column] = value;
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

        return entity;
    }

    // ---- The two writes of a durable run (DurableRunRecorder). Neither is an upsert, so neither replaces a row written meanwhile. ----

    /// <summary>
    /// Creates the run's row, only when there is none: <see langword="true"/> when this call created it, <see langword="false"/> when a row
    /// with this run id exists (it is left as it is, whatever its state). One create on the primary key, never a read followed by an upsert:
    /// Dataverse refuses a second row with the id. Throws when the create failed and no row is there.
    /// </summary>
    internal async Task<bool> CreateRunIfAbsentAsync(PlaybookRunRecord run, CancellationToken cancellationToken)
    {
        try
        {
            await _dataverse.CreateAsync(RowOf(run), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The id may already exist: read the row by its id. Any other failure is the caller's.
            if (await ReadRunRowToEndAsync(run.RunId, cancellationToken).ConfigureAwait(false) is not null)
            {
                return false;
            }

            throw;
        }
    }

    /// <summary>
    /// Records how a run ended. On an existing row: one write conditional on the version just read (<see cref="UpdateIfUnchangedAsync"/>) of
    /// the status, the completion time and the error code only, so who the run acts for, its regarding, its documents and its start stay as
    /// they were written at the start; when <paramref name="subjectDocumentIds"/> names a document the row does not list, the person's read
    /// scope goes from full to status in the same write (<see cref="RunInputContext.LowerScopeToStatus"/>). A row that changed is read again,
    /// <see cref="EndRunAttempts"/> times in all. A later end replaces an earlier one.
    /// </summary>
    /// <remarks>
    /// With no row (the read answered with no record; a read that failed throws and nothing is written): <paramref name="run"/> is created
    /// as given, or nothing is written when <paramref name="onlyWhenRecorded"/>. A create that finds a row by then is read again and ends on
    /// that row.
    /// </remarks>
    internal async Task<PlaybookRunEndWrite> RecordRunEndAsync(
        PlaybookRunRecord run, IReadOnlyCollection<Guid> subjectDocumentIds, bool onlyWhenRecorded, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < EndRunAttempts; attempt++)
        {
            if (await ReadRunRowToEndAsync(run.RunId, cancellationToken).ConfigureAwait(false) is not { } row)
            {
                if (onlyWhenRecorded)
                {
                    return PlaybookRunEndWrite.NotRecorded;
                }

                if (await CreateRunIfAbsentAsync(run, cancellationToken).ConfigureAwait(false))
                {
                    return PlaybookRunEndWrite.Created;
                }

                continue;
            }

            var fields = new Dictionary<string, object>
            {
                [StatusColumn] = new OptionSetValue(ToRunOption(run.State)),
                [CompletedOnColumn] = run.CompletedAt is { } completedAt ? completedAt.UtcDateTime : DBNull.Value,
                // Cleared when this end has no code, so the code of an earlier end does not stay on the row.
                [ErrorCodeColumn] = string.IsNullOrEmpty(run.ErrorCode) ? DBNull.Value : Truncate(run.ErrorCode, ShortTextMaxLength),
            };

            var inputContext = row.GetAttributeValue<string>(InputContextColumn);
            var recorded = RunInputContext.Read(inputContext).DocumentIds;
            if (subjectDocumentIds.Any(id => id != Guid.Empty && !recorded.Contains(id))
                && RunInputContext.LowerScopeToStatus(inputContext) is { } lowered)
            {
                fields[InputContextColumn] = lowered;
            }

            if (await UpdateIfUnchangedAsync(RunEntity, row, fields, cancellationToken).ConfigureAwait(false))
            {
                return PlaybookRunEndWrite.Updated;
            }
        }

        return PlaybookRunEndWrite.KeptChanging;
    }

    /// <summary>How often an end is written at most while the row keeps changing.</summary>
    private const int EndRunAttempts = 3;

    /// <summary>
    /// The run's own row with its version and input context, or <see langword="null"/> when the query answered with no record. A failed
    /// query, or one with no answer, throws: it never reads as "no row".
    /// </summary>
    private async Task<Entity?> ReadRunRowToEndAsync(Guid runId, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = new ColumnSet(StatusColumn, InputContextColumn, VersionColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RunIdColumn, ConditionOperator.Equal, runId);
        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        return (rows?.Entities ?? throw new InvalidOperationException("The run row could not be read.")).FirstOrDefault();
    }

    /// <summary>
    /// What the record of the durable run <paramref name="runId"/> says the run was started with, read app-only, for the runner itself and never
    /// for a caller's read; <see langword="null"/> when the query answered with no record. Nothing is interpreted: an empty column is null here,
    /// not a default. A failed query, or one with no answer, throws.
    /// </summary>
    internal async Task<DurableRunRecordedStart?> ReadDurableRunStartAsync(Guid runId, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = new ColumnSet(RunKindColumn, TriggerSourceColumn, TriggeredByColumn, InputContextColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RunIdColumn, ConditionOperator.Equal, runId);
        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        return (rows?.Entities ?? throw new InvalidOperationException("The run row could not be read.")).FirstOrDefault() is { } row
            ? new DurableRunRecordedStart(
                row.Id,
                row.GetAttributeValue<OptionSetValue>(RunKindColumn)?.Value,
                row.GetAttributeValue<OptionSetValue>(TriggerSourceColumn)?.Value,
                row.GetAttributeValue<EntityReference>(TriggeredByColumn)?.Id,
                row.GetAttributeValue<string>(InputContextColumn))
            : null;
    }

    // ---- How a read reports a stored run: one place for the REST status and detail and the MCP status and results. ----

    /// <summary>
    /// <paramref name="run"/> as a read reports it at <paramref name="now"/>. A run that is not stale
    /// (<see cref="StoredPlaybookRun.AsTimedOutIfStale"/>, limit by trigger source) is reported as stored. A stale run is reported timed out,
    /// unless its durable run row says more (<see cref="ReadLivenessAsync"/>). The stored row is not changed. Call it only on a run a read
    /// decision returned to the caller.
    /// </summary>
    internal async Task<StoredPlaybookRun> AsReportedAsync(StoredPlaybookRun run, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (run.AsTimedOutIfStale(now, StoredRunStaleness.LimitFor(run.TriggerSource)) is not { } timedOut)
        {
            return run;
        }

        return await ReadLivenessAsync(run.RunId, run.TriggerSource, run.State, cancellationToken).ConfigureAwait(false) switch
        {
            null => timedOut,
            { State: PlaybookRunState.Running } => run,
            { } ended => run with { State = ended.State, CompletedAt = ended.CompletedAt, ErrorMessage = null, ErrorCode = ended.ErrorCode },
        };
    }

    /// <summary>A coded run as a read reports it: the same rule as <see cref="AsReportedAsync(StoredPlaybookRun, DateTimeOffset, CancellationToken)"/>.</summary>
    internal async Task<StoredCodedRun> AsReportedAsync(StoredCodedRun run, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (run.AsTimedOutIfStale(now, StoredRunStaleness.LimitFor(run.TriggerSource)) is not { } timedOut)
        {
            return run;
        }

        return await ReadLivenessAsync(run.RunId, run.TriggerSource, run.State, cancellationToken).ConfigureAwait(false) switch
        {
            null => timedOut,
            { State: PlaybookRunState.Running } => run,
            { } ended => run with { State = ended.State, CompletedAt = ended.CompletedAt, ErrorCode = ended.ErrorCode },
        };
    }

    /// <summary>
    /// What the durable run row with this run's id says about a run its record leaves Running, or <see langword="null"/>: a person's run and
    /// a run recorded in any other state are never asked about; no such row, a fault or the time limit is no answer.
    /// </summary>
    private async Task<DurableRunLiveness?> ReadLivenessAsync(
        Guid runId, PlaybookRunTriggerSource source, PlaybookRunState recorded, CancellationToken cancellationToken) =>
        source != PlaybookRunTriggerSource.Person && recorded == PlaybookRunState.Running
            ? await DurableRunLiveness.ReadAsync(_dataverse, runId, _time, _logger, cancellationToken).ConfigureAwait(false)
            : null;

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

    // ---------------------------------------------------------------------------------------------------------------------------
    // Task 014 part B (specialist-legal-agents-contracts-r2): the engine-dispatch row of a contract review run. ADDITIVE to this store:
    // no existing method, mapping or read changes behaviour (the stored-run reads skip these rows through ONE rule,
    // EngineNodeRunName.IsEngineRow). Agreed with spaarkeai-mcp-bff-api-r2 (conditions A-F) and consolidation-r1, 2026-12-08.
    // ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>Dataverse's row version column: the token <see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/> checks.</summary>
    private const string VersionColumn = "versionnumber";

    /// <summary>The error code a dispatch row is closed with when its parent run is no longer running (the engine's result is not used).</summary>
    public const string ParentNotRunningCode = "parent_not_running";

    /// <summary>
    /// Creates the Running row of one engine dispatch (<see cref="EngineNodeRunName.Build"/>): <c>Sequence</c> is the attempt, no node, no
    /// action, no completion time. Written BEFORE the request is sent, so a completion always finds it (consolidation-r1 condition 1). Throws
    /// on failure: the caller must then not dispatch.
    /// </summary>
    /// <remarks>
    /// One row per dispatch: its id is derived from the run id and the row name (<see cref="EngineNodeRunName.RowId"/>) and the row is looked
    /// up by run id + name first. Running: already recorded, nothing is created (<see cref="EngineDispatchRow.AlreadyRunning"/>). Completed,
    /// Failed or Skipped: the attempt already ended, nothing is created (<see cref="EngineDispatchRow.AlreadyEnded"/>). None: created with
    /// the derived id; if that create fails and the row is there on a re-read (a concurrent create won), the same rules apply.
    /// </remarks>
    public async Task<EngineDispatchRow> CreateEngineDispatchRowAsync(Guid runId, string operation, int attempt, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("A dispatch row needs its run.", nameof(runId));
        }

        var name = EngineNodeRunName.Build(operation, attempt);
        if (ClassifyDispatchRow(await FindEngineRowAsync(runId, name, runningOnly: false, cancellationToken).ConfigureAwait(false)) is { } existing)
        {
            return existing;
        }

        var entity = new Entity(NodeRunEntity, EngineNodeRunName.RowId(runId, name))
        {
            [NameColumn] = name,
            [NodeRunRunColumn] = new EntityReference(RunEntity, runId),
            [StatusColumn] = new OptionSetValue(ToNodeOption(PlaybookNodeRunOutcome.Running)),
            [SequenceColumn] = attempt,
            [StartedOnColumn] = startedAt.UtcDateTime,
        };

        try
        {
            await _dataverse.CreateAsync(entity, cancellationToken).ConfigureAwait(false);
            return EngineDispatchRow.Created;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The id may already exist (a concurrent dispatch created the row between the lookup and the create): read it again.
            if (ClassifyDispatchRow(await FindEngineRowAsync(runId, name, runningOnly: false, cancellationToken).ConfigureAwait(false)) is { } raced)
            {
                return raced;
            }

            throw;
        }
    }

    private static EngineDispatchRow? ClassifyDispatchRow(Entity? row) =>
        row is null
            ? null
            : TryFromNodeOption(row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value) == PlaybookNodeRunOutcome.Running
                ? EngineDispatchRow.AlreadyRunning
                : EngineDispatchRow.AlreadyEnded;

    /// <summary>
    /// The stored state of one dispatch row (by run id + name): its outcome and the closed code it was ended with, or <see langword="null"/>
    /// when no such row exists. The handlers use it to finish a run a lost race or a failed write left Running.
    /// </summary>
    public async Task<EngineRowState?> GetEngineRowStateAsync(Guid runId, string operation, int attempt, CancellationToken cancellationToken)
    {
        var row = await FindEngineRowAsync(runId, EngineNodeRunName.Build(operation, attempt), runningOnly: false, cancellationToken).ConfigureAwait(false);
        if (row is null || TryFromNodeOption(row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value) is not { } outcome)
        {
            return null;
        }

        return new EngineRowState(outcome, row.GetAttributeValue<string>(ErrorMessageColumn));
    }

    /// <summary>
    /// Ends the Running row of one engine dispatch, once. Looks the row up by run id + name + Running (never by the name alone) in its own
    /// query; a row that is already Completed, Failed or Skipped is <see cref="EngineNodeRunCompletion.AlreadyTerminal"/> and nothing is
    /// written; none at all is <see cref="EngineNodeRunCompletion.NotFound"/>. The parent run must still be Running: if it is not (completed,
    /// failed, cancelled), the row is marked Failed (<see cref="ParentNotRunningCode"/>), never Completed, and the result is
    /// <see cref="EngineNodeRunCompletion.ParentNotRunning"/>. The write is conditional on the row version read
    /// (<see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>, <c>UpdateRequest.ConcurrencyBehavior = IfRowVersionMatches</c>), so of
    /// two concurrent completions exactly one writes; the other gets <see cref="EngineNodeRunCompletion.AlreadyTerminal"/> with no second
    /// write and no exception.
    /// </summary>
    /// <param name="outcome">Only <see cref="PlaybookNodeRunOutcome.Completed"/> or <see cref="PlaybookNodeRunOutcome.Failed"/>.</param>
    /// <param name="errorCode">A closed code (never content) stored on a failed row; ignored for a completed one.</param>
    public async Task<EngineNodeRunCompletion> CompleteEngineNodeRunAsync(
        Guid runId,
        string operation,
        int attempt,
        PlaybookNodeRunOutcome outcome,
        string? errorCode,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken)
    {
        if (outcome is not (PlaybookNodeRunOutcome.Completed or PlaybookNodeRunOutcome.Failed))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "An engine dispatch ends Completed or Failed.");
        }

        var name = EngineNodeRunName.Build(operation, attempt);

        // 1. The Running row of THIS run's dispatch, in its own query.
        var running = await FindEngineRowAsync(runId, name, runningOnly: true, cancellationToken).ConfigureAwait(false);
        if (running is null)
        {
            // 2. None is running: a terminal row means this is a duplicate or late completion; none at all means no dispatch was recorded.
            var any = await FindEngineRowAsync(runId, name, runningOnly: false, cancellationToken).ConfigureAwait(false);
            return any is null ? EngineNodeRunCompletion.NotFound : EngineNodeRunCompletion.AlreadyTerminal;
        }

        // 3. The parent run must still be Running, even if this row reads Running (consolidation-r1 / mcp-r2 condition C).
        // A Running run that the read-time stale rule (#3178) reads as timed out is not running either.
        var parent = await ReadRunRowAsync(runId, cancellationToken).ConfigureAwait(false);
        if (EffectiveRunState(parent, completedAt) != PlaybookRunState.Running)
        {
            await TryEndEngineRowAsync(running, PlaybookNodeRunOutcome.Failed, ParentNotRunningCode, completedAt, cancellationToken).ConfigureAwait(false);
            return EngineNodeRunCompletion.ParentNotRunning;
        }

        return await TryEndEngineRowAsync(running, outcome, outcome == PlaybookNodeRunOutcome.Failed ? errorCode : null, completedAt, cancellationToken).ConfigureAwait(false)
            ? EngineNodeRunCompletion.Completed
            : EngineNodeRunCompletion.AlreadyTerminal;
    }

    /// <summary>
    /// What the review identity wrote for <paramref name="runId"/>: the run's state, or <see langword="null"/> when there is no such row, it
    /// is not a review run (no <c>sprk_reviewref</c>: the marker <see cref="GetOwnedReviewRunAsync"/> uses) or its state is not one this
    /// code knows (fail closed). An engine completion's run id is untrusted, so the completion path checks it here before it changes anything.
    /// </summary>
    /// <remarks>
    /// A run still Running whose latest activity is older than <see cref="PlaybookRunLimits.StaleRunningAfter"/> before
    /// <paramref name="now"/> (<see cref="StoredRunStaleness"/>, the rule every read applies) is reported <see cref="PlaybookRunState.Failed"/>:
    /// it is not running, so nothing more is dispatched for it.
    /// </remarks>
    public async Task<ReviewRunHeader?> GetReviewRunHeaderAsync(Guid runId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = await ReadRunRowAsync(runId, cancellationToken).ConfigureAwait(false);
        if (row is null || string.IsNullOrEmpty(row.GetAttributeValue<string>(ReviewRefColumn)))
        {
            return null;
        }

        return EffectiveRunState(row, now) is { } state ? new ReviewRunHeader(runId, state) : null;
    }

    /// <summary>The run row's state as a read reports it: a Running run past the stale limit is Failed; an unknown state is <see langword="null"/>.</summary>
    private static PlaybookRunState? EffectiveRunState(Entity? row, DateTimeOffset now)
    {
        if (row is null || TryFromRunOption(row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value) is not { } state)
        {
            return null;
        }

        var lastActivity = StoredRunStaleness.Latest(
            ToOffset(row.GetAttributeValue<DateTime?>(ModifiedOnColumn)),
            ToOffset(row.GetAttributeValue<DateTime?>(CompletedOnColumn)),
            ToOffset(row.GetAttributeValue<DateTime?>(StartedOnColumn)));
        return StoredRunStaleness.IsStale(state, lastActivity, now, PlaybookRunLimits.StaleRunningAfter) ? PlaybookRunState.Failed : state;
    }

    /// <summary>
    /// Ends a run Failed with <paramref name="errorCode"/> (an existing failure code, so a read gives it its category), only while it is
    /// still Running, conditional on the row version read: true when this call wrote it, false when the run was not Running (or changed
    /// meanwhile) and nothing was written. Writes status, completion time and code only; the rest of the row is left as it is.
    /// </summary>
    /// <remarks>
    /// A lost race (the row changed between the read and the write) is read again and retried, up to <see cref="FailRunAttempts"/> times in
    /// all, while the run is still Running. Returns false as soon as the run is not Running (another writer ended it); throws
    /// <see cref="InvalidOperationException"/> when every attempt lost the race and the run is still Running, so the caller retries.
    /// </remarks>
    public async Task<bool> FailRunIfRunningAsync(Guid runId, string errorCode, DateTimeOffset completedAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(errorCode);
        for (var attempt = 0; attempt < FailRunAttempts; attempt++)
        {
            var row = await ReadRunRowAsync(runId, cancellationToken).ConfigureAwait(false);
            if (row is null || TryFromRunOption(row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value) != PlaybookRunState.Running)
            {
                return false;
            }

            var fields = new Dictionary<string, object>
            {
                [StatusColumn] = new OptionSetValue(ToRunOption(PlaybookRunState.Failed)),
                [CompletedOnColumn] = completedAt.UtcDateTime,
                [ErrorCodeColumn] = Truncate(errorCode, ShortTextMaxLength),
            };
            if (await UpdateIfUnchangedAsync(RunEntity, row, fields, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
        }

        throw new InvalidOperationException("The run row kept changing; it could not be ended.");
    }

    private const int FailRunAttempts = 3;

    // ---------------------------------------------------------------------------------------------------------------------------
    // Task 020 (specialist-legal-agents-contracts-r2): a general contract review's run row. ADDITIVE to this store: no existing method,
    // mapping or read changes behaviour. Every state change of a review run after its start goes through UpdateIfUnchangedAsync (the
    // conditional write on the row version read), so a Cancelled or ended run is never moved back to Running or Completed (K2: the identity
    // service's own upserts are unconditional). No new column is written through it: the touch writes the status, the end writes status and
    // completed-on.
    // ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What a general contract review's completion needs from the run row (<see cref="ReviewRunContext"/>), or <see langword="null"/> when there is
    /// no such row, it is not a review run (no <c>sprk_reviewref</c>) or its state is not one this code knows (fail closed). The state is the
    /// one a read reports (<see cref="PlaybookRunLimits.StaleRunningAfter"/>). Read app-only: the completion has no caller.
    /// </summary>
    public async Task<ReviewRunContext?> ReadReviewRunContextAsync(Guid runId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = new ColumnSet(
                StatusColumn, ReviewRefColumn, VersionColumn, ModifiedOnColumn, StartedOnColumn, CompletedOnColumn,
                TriggeredByColumn, ProfileHashColumn, InputContextColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RunIdColumn, ConditionOperator.Equal, runId);
        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        var row = rows?.Entities?.FirstOrDefault();
        if (row is null || string.IsNullOrEmpty(row.GetAttributeValue<string>(ReviewRefColumn)) || EffectiveRunState(row, now) is not { } state)
        {
            return null;
        }

        var input = ReadInputContext(row.GetAttributeValue<string>(InputContextColumn));
        var startedBy = row.GetAttributeValue<EntityReference>(TriggeredByColumn)?.Id;
        return new ReviewRunContext(
            runId, state, startedBy is { } id && id != Guid.Empty ? id : null, row.GetAttributeValue<string>(ProfileHashColumn), input?.ReviewType, input?.ReviewSide, input?.ReviewOperation);
    }

    /// <summary>
    /// Keeps a review run alive across a step: rewrites its status as Running under the row version read, so <c>modifiedon</c> moves and the
    /// 60-minute stale rule (<see cref="PlaybookRunLimits.StaleRunningAfter"/>) counts from this step, not from the run's start. True when the
    /// run was Running (as a read reports it, so a stale run is not) and the write landed; false when it is not Running, and nothing is written
    /// (a Cancelled, Failed or Completed run is never moved). Only the status is written.
    /// </summary>
    public Task<bool> TouchRunIfRunningAsync(Guid runId, DateTimeOffset now, CancellationToken cancellationToken) =>
        WriteIfRunningAsync(
            runId, now, () => new Dictionary<string, object> { [StatusColumn] = new OptionSetValue(ToRunOption(PlaybookRunState.Running)) }, cancellationToken);

    /// <summary>
    /// Ends a review run Completed, only while it is Running (as a read reports it), conditional on the row version read: true when this call
    /// wrote it, false when the run was not Running (ended, cancelled, or stale) and nothing was written. Writes status and completed-on only.
    /// </summary>
    public Task<bool> CompleteRunIfRunningAsync(Guid runId, DateTimeOffset completedAt, CancellationToken cancellationToken) =>
        WriteIfRunningAsync(
            runId,
            completedAt,
            () => new Dictionary<string, object>
            {
                [StatusColumn] = new OptionSetValue(ToRunOption(PlaybookRunState.Completed)),
                [CompletedOnColumn] = completedAt.UtcDateTime,
            },
            cancellationToken);

    /// <summary>
    /// The one conditional write of the two methods above: read the row, require Running, write under the version read; a lost race is read
    /// again (up to <see cref="FailRunAttempts"/> times in all). Throws <see cref="InvalidOperationException"/> when every attempt lost the race
    /// and the run is still Running, so the caller retries.
    /// </summary>
    private async Task<bool> WriteIfRunningAsync(Guid runId, DateTimeOffset now, Func<Dictionary<string, object>> fields, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < FailRunAttempts; attempt++)
        {
            var row = await ReadRunRowAsync(runId, cancellationToken).ConfigureAwait(false);
            if (EffectiveRunState(row, now) != PlaybookRunState.Running)
            {
                return false;
            }

            if (await UpdateIfUnchangedAsync(RunEntity, row!, fields(), cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
        }

        throw new InvalidOperationException("The run row kept changing; it could not be updated.");
    }

    /// <summary>
    /// Records one outcome per position of a general contract review as <c>sprk_playbooknoderun</c> rows (<see cref="PositionOutcomeRowName"/>),
    /// in the order given (<c>Sequence</c> 1..N). Idempotent: a topic that already has a row on this run is left as it is (the first outcome
    /// recorded wins), so a repeated completion creates nothing and a partly written set is finished. Throws on a store fault, so the caller
    /// retries; a row written before the fault stays.
    /// </summary>
    /// <remarks>
    /// Conditional on the run still reading Running, as the touch and the end are (<see cref="TouchRunIfRunningAsync"/>,
    /// <see cref="CompleteRunIfRunningAsync"/>; stale-aware at <paramref name="at"/>): read once, before the first row is created. A run that is
    /// Cancelled, Failed, Completed, stale or gone gets no row and the result is <see langword="false"/>. A cancel that lands after this check and
    /// before the end still leaves its rows, which no read of a non-Completed run shows (the end is the conditional write that matters).
    /// </remarks>
    /// <returns><see langword="true"/> when the outcomes are recorded (or already were); <see langword="false"/> when the run was not Running and nothing was written.</returns>
    public async Task<bool> RecordPositionOutcomesAsync(
        Guid runId, IReadOnlyList<StoredPositionOutcome> outcomes, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("Position outcomes need their run.", nameof(runId));
        }

        var rows = outcomes.Select((o, index) => (Outcome: o, Name: PositionOutcomeRowName.Build(o.TopicId, o.Outcome), Sequence: index + 1)).ToList();
        if (rows.Select(r => r.Outcome.TopicId).Distinct(StringComparer.Ordinal).Count() != rows.Count)
        {
            throw new ArgumentException("Two outcomes name the same topic.", nameof(outcomes));
        }

        // Nothing is created for a run that is not Running (a cancel that landed during the model call, an end by another delivery, a stale run).
        if (EffectiveRunState(await ReadRunRowAsync(runId, cancellationToken).ConfigureAwait(false), at) != PlaybookRunState.Running)
        {
            return false;
        }

        var existing = await ReadPositionOutcomeRowsAsync(runId, cancellationToken).ConfigureAwait(false);
        var recorded = existing.Select(e => e.TopicId).ToHashSet(StringComparer.Ordinal);
        foreach (var (outcome, name, sequence) in rows)
        {
            if (recorded.Contains(outcome.TopicId))
            {
                continue;
            }

            // The id derives from the run and the topic only (not the outcome), so two deliveries that each saw "no row" and then wrote
            // different outcomes for one topic collide on the primary key: the second create fails and the first outcome stays.
            var entity = new Entity(NodeRunEntity, PositionOutcomeRowName.RowId(runId, outcome.TopicId))
            {
                [NameColumn] = name,
                [NodeRunRunColumn] = new EntityReference(RunEntity, runId),
                [StatusColumn] = new OptionSetValue(ToNodeOption(PlaybookNodeRunOutcome.Completed)),
                [SequenceColumn] = sequence,
                [StartedOnColumn] = at.UtcDateTime,
                [CompletedOnColumn] = at.UtcDateTime,
            };
            try
            {
                await _dataverse.CreateAsync(entity, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // A concurrent delivery created this topic's row between the pre-read and this create: it is recorded (the first outcome
                // wins), so go on. Any other fault leaves the topic with no row, and it is thrown so the caller retries.
                var now = await ReadPositionOutcomeRowsAsync(runId, cancellationToken).ConfigureAwait(false);
                if (now.Any(e => string.Equals(e.TopicId, outcome.TopicId, StringComparison.Ordinal)))
                {
                    continue;
                }

                throw;
            }
        }

        return true;
    }

    /// <summary>
    /// The position-outcome rows of a run, in sequence order (a row whose name is not a position outcome is ignored). One outcome per topic:
    /// when a topic has more than one row (a writer older than the topic-keyed row id), the one created first is kept (the lower
    /// row id breaks a tie), so every reader sees the same single outcome.
    /// </summary>
    private async Task<IReadOnlyList<StoredPositionOutcome>> ReadPositionOutcomeRowsAsync(Guid runId, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(NodeRunEntity) { ColumnSet = new ColumnSet(NameColumn, SequenceColumn, CreatedOnColumn) };
        query.Criteria.AddCondition(NodeRunRunColumn, ConditionOperator.Equal, runId);
        query.Criteria.AddCondition(NameColumn, ConditionOperator.BeginsWith, PositionOutcomeRowName.Prefix);
        query.AddOrder(SequenceColumn, OrderType.Ascending);
        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        var found = new List<(int Sequence, DateTime CreatedOn, Guid Id, StoredPositionOutcome Outcome)>();
        foreach (var row in rows?.Entities ?? Enumerable.Empty<Entity>())
        {
            if (PositionOutcomeRowName.TryParse(row.GetAttributeValue<string>(NameColumn), out var topicId, out var outcome))
            {
                found.Add((
                    row.GetAttributeValue<int?>(SequenceColumn) ?? 0,
                    row.GetAttributeValue<DateTime?>(CreatedOnColumn) ?? DateTime.MaxValue,
                    row.Id,
                    new StoredPositionOutcome(topicId, outcome)));
            }
        }

        // First created wins per topic (a row id breaks a tie, so every read agrees); the survivors are then in sequence order.
        return found
            .OrderBy(f => f.CreatedOn).ThenBy(f => f.Id)
            .DistinctBy(f => f.Outcome.TopicId, StringComparer.Ordinal)
            .OrderBy(f => f.Sequence)
            .Select(f => f.Outcome)
            .ToList();
    }

    /// <summary>
    /// Task 021: records the summary of a counterparty's markup as <c>sprk_playbooknoderun</c> rows, through the same create path as the position outcomes:
    /// one <c>change:{changeId}@{rating}</c> row per substantive change (<see cref="RedlineChangeRowName"/>; the clause, topic and summary in
    /// <c>sprk_outputjson</c>, <c>Sequence</c> 1..N in the order given), then ONE closing row <c>change:end@{N}</c> holding the format-only changes (their
    /// count and the first <see cref="RedlineChangeRowName.MaxFormatOnlyListed"/> ids and clauses), the reader's warning codes, the Action version that wrote the
    /// summary and the number of model calls (batches) it took, and the commit: a summary is read back only when the
    /// closing row exists and its N equals the number of change rows, so a write that faulted part way is invisible until a retry finishes it. No column is
    /// added and nothing is written through <c>UpdateIfUnchangedAsync</c>.
    /// </summary>
    /// <remarks>
    /// Idempotent and Running-only, exactly as <see cref="RecordPositionOutcomesAsync"/>: every row id derives from the run and the change id (a repeated or
    /// concurrent delivery creates one row per change and the first answer stays); the run is read once before the first create and a run that is not Running
    /// (cancelled, ended, stale, gone) gets nothing and <see langword="false"/>. Throws on a store fault so the caller retries; a row written before the fault stays.
    /// </remarks>
    /// <returns><see langword="true"/> when the summary is recorded (or already was); <see langword="false"/> when the run was not Running and nothing was written.</returns>
    public async Task<bool> RecordRedlineSummaryAsync(Guid runId, StoredRedlineSummary summary, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("A redline summary needs its run.", nameof(runId));
        }

        var rows = summary.Items.Select((item, index) => (Item: item, Name: RedlineChangeRowName.Build(item.ChangeId, item.Rating), Sequence: index + 1)).ToList();
        if (rows.Select(r => r.Item.ChangeId).Distinct(StringComparer.Ordinal).Count() != rows.Count)
        {
            throw new ArgumentException("Two items name the same change.", nameof(summary));
        }

        var closingName = RedlineChangeRowName.BuildEnd(rows.Count);
        var closing = RedlineChangeRowName.SerializeEnd(summary);

        // Nothing is created for a run that is not Running (a cancel that landed during the model call, an end by another delivery, a stale run).
        if (EffectiveRunState(await ReadRunRowAsync(runId, cancellationToken).ConfigureAwait(false), at) != PlaybookRunState.Running)
        {
            return false;
        }

        var existing = await ReadRedlineRowsAsync(runId, cancellationToken).ConfigureAwait(false);
        var recorded = existing.Changes.Select(c => c.ChangeId).ToHashSet(StringComparer.Ordinal);
        foreach (var (item, name, sequence) in rows)
        {
            if (recorded.Contains(item.ChangeId))
            {
                continue;
            }

            var entity = RedlineRow(runId, RedlineChangeRowName.RowId(runId, item.ChangeId), name, sequence, at);
            entity[OutputJsonColumn] = RedlineChangeRowName.SerializeChange(item);
            await CreateRedlineRowAsync(entity, runId, cancellationToken, async () =>
                (await ReadRedlineRowsAsync(runId, cancellationToken).ConfigureAwait(false)).Changes.Any(c => string.Equals(c.ChangeId, item.ChangeId, StringComparison.Ordinal)))
                .ConfigureAwait(false);
        }

        // The closing row last: it is what makes the summary readable, so it is written only once every change row is.
        if (!existing.HasEnd)
        {
            var entity = RedlineRow(runId, RedlineChangeRowName.EndRowId(runId), closingName, rows.Count + 1, at);
            entity[OutputJsonColumn] = closing;
            await CreateRedlineRowAsync(entity, runId, cancellationToken, async () =>
                (await ReadRedlineRowsAsync(runId, cancellationToken).ConfigureAwait(false)).HasEnd)
                .ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// Whether the run's redline summary is committed: its closing row exists and counts exactly the change rows stored (the same test the
    /// read uses, <see cref="RedlineRows.IsCommitted"/>). A run is completed only after this reads true, so a Completed redline run always
    /// has a readable summary, even when an earlier delivery left a closing row that counts a different set.
    /// </summary>
    public async Task<bool> IsRedlineSummaryCommittedAsync(Guid runId, CancellationToken cancellationToken) =>
        (await ReadRedlineRowsAsync(runId, cancellationToken).ConfigureAwait(false)).IsCommitted;

    private static Entity RedlineRow(Guid runId, Guid rowId, string name, int sequence, DateTimeOffset at) =>
        new(NodeRunEntity, rowId)
        {
            [NameColumn] = name,
            [NodeRunRunColumn] = new EntityReference(RunEntity, runId),
            [StatusColumn] = new OptionSetValue(ToNodeOption(PlaybookNodeRunOutcome.Completed)),
            [SequenceColumn] = sequence,
            [StartedOnColumn] = at.UtcDateTime,
            [CompletedOnColumn] = at.UtcDateTime,
        };

    /// <summary>Creates one redline row; a create that fails because a concurrent delivery created the same row first (checked by <paramref name="nowRecorded"/>) is a success, any other fault is thrown.</summary>
    private async Task CreateRedlineRowAsync(Entity entity, Guid runId, CancellationToken cancellationToken, Func<Task<bool>> nowRecorded)
    {
        try
        {
            await _dataverse.CreateAsync(entity, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (!await nowRecorded().ConfigureAwait(false))
            {
                throw;
            }
        }
    }

    /// <summary>
    /// The redline summary of a run: its change rows and its closing row, parsed (a row whose name or content is not what <see cref="RedlineChangeRowName"/>
    /// writes is ignored). One entry per change id (the row created first wins; a row id breaks a tie), in sequence order. The summary is
    /// <see cref="RedlineRows.IsCommitted"/> only when the closing row exists and counts exactly these changes.
    /// </summary>
    private async Task<RedlineRows> ReadRedlineRowsAsync(Guid runId, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(NodeRunEntity) { ColumnSet = new ColumnSet(NameColumn, SequenceColumn, CreatedOnColumn, OutputJsonColumn) };
        query.Criteria.AddCondition(NodeRunRunColumn, ConditionOperator.Equal, runId);
        query.Criteria.AddCondition(NameColumn, ConditionOperator.BeginsWith, RedlineChangeRowName.Prefix);
        query.AddOrder(SequenceColumn, OrderType.Ascending);
        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        var changes = new List<(int Sequence, DateTime CreatedOn, Guid Id, StoredRedlineItem Item)>();
        (DateTime CreatedOn, Guid Id, int Count, StoredRedlineSummary Content)? end = null;
        foreach (var row in rows?.Entities ?? Enumerable.Empty<Entity>())
        {
            var name = row.GetAttributeValue<string>(NameColumn);
            var created = row.GetAttributeValue<DateTime?>(CreatedOnColumn) ?? DateTime.MaxValue;
            var content = row.GetAttributeValue<string>(OutputJsonColumn);
            if (RedlineChangeRowName.TryParseEnd(name, out var count))
            {
                if (RedlineChangeRowName.TryReadEnd(content, out var endContent)
                    && (end is null || (created, row.Id).CompareTo((end.Value.CreatedOn, end.Value.Id)) < 0))
                {
                    end = (created, row.Id, count, endContent);
                }
            }
            else if (RedlineChangeRowName.TryParse(name, out var changeId, out var rating) && RedlineChangeRowName.TryReadChange(content, changeId, rating, out var item))
            {
                changes.Add((row.GetAttributeValue<int?>(SequenceColumn) ?? 0, created, row.Id, item));
            }
        }

        var distinct = changes
            .OrderBy(c => c.CreatedOn).ThenBy(c => c.Id)
            .DistinctBy(c => c.Item.ChangeId, StringComparer.Ordinal)
            .OrderBy(c => c.Sequence)
            .Select(c => c.Item)
            .ToList();
        return new RedlineRows(distinct, end is { } e ? e.Count : null, end?.Content);
    }

    /// <summary>The committed redline summary of a run, or <see langword="null"/> when none is (no closing row, or one that counts other than the change rows).</summary>
    private async Task<StoredRedlineSummary?> ReadRedlineSummaryAsync(Guid runId, CancellationToken cancellationToken)
    {
        var rows = await ReadRedlineRowsAsync(runId, cancellationToken).ConfigureAwait(false);
        return rows.IsCommitted && rows.End is { } end ? end with { Items = rows.Changes } : null;
    }

    /// <summary>The rows of a redline summary: the change items, and the closing row's count and content (its <c>Items</c> empty: the changes are the rows').</summary>
    private sealed record RedlineRows(IReadOnlyList<StoredRedlineItem> Changes, int? EndCount, StoredRedlineSummary? End)
    {
        public bool HasEnd => EndCount is not null;

        public bool IsCommitted => EndCount is { } count && count == Changes.Count;
    }

    /// <summary>
    /// Task 022 part B: records a key-term run's table as <c>sprk_playbooknoderun</c> rows, the way <see cref="RecordRedlineSummaryAsync"/> records a redline summary: one
    /// <c>cell:{documentId:N}@{columnId}</c> row per cell (<see cref="KeyTermCellRowName"/>; the bounded cell in <c>sprk_outputjson</c>, <c>Sequence</c> 1..N agreement by agreement,
    /// each agreement's cells in column order), then ONE closing row <c>cell:end@{N}</c> holding the columns in order, the agreements and the Action version, and the commit: a table
    /// is read back only when the closing row exists and its N equals the number of cell rows and every agreement has a cell for every column, so a write that faulted part way is
    /// invisible until a retry finishes it. No column is added and nothing is written through <c>UpdateIfUnchangedAsync</c>.
    /// </summary>
    /// <remarks>
    /// Idempotent and Running-only, exactly as <see cref="RecordRedlineSummaryAsync"/>: every row id derives from the run, the agreement and the column (a repeated or concurrent
    /// delivery creates one row per cell and the first answer stays); the run is read once before the first create and a run that is not Running (cancelled, ended, stale, gone) gets
    /// nothing and <see langword="false"/>. A table over the store's bounds (<see cref="KeyTermCellRowName.MaxAgreements"/>, <see cref="KeyTermCellRowName.MaxColumns"/>, the facade's
    /// <see cref="AgreementKeyTermsLimits"/>), with a value outside a closed set, or that is not a full agreements x columns grid, is an <see cref="ArgumentException"/> and nothing is
    /// written. Throws on a store fault so the caller retries; a row written before the fault stays. ADR-015: nothing here is logged.
    /// <para><b>The WHOLE table, in ONE call.</b> The closing row counts every cell of the run and names all its columns and agreements, and the first closing row written stays. A writer that
    /// calls this once per agreement is wrong: its second call describes a different shape from the closing row the first one wrote, and is answered <see langword="false"/>. A caller
    /// with several agreements gathers all their cells first.</para>
    /// </remarks>
    /// <returns>
    /// <see langword="true"/> when the table is recorded (or already was); <see langword="false"/> when the run was not Running, or when a closing row already exists that describes a
    /// different shape (columns, agreements or count) from this table: nothing is written then, and the stored table is the one that closing row describes.
    /// </returns>
    public async Task<bool> RecordKeyTermCellsAsync(Guid runId, StoredKeyTermCells table, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("A key-term table needs its run.", nameof(runId));
        }

        var ordered = KeyTermCellRowName.Validate(table);
        var rows = ordered.Select((cell, index) => (Cell: cell, Name: KeyTermCellRowName.Build(cell.DocumentId, cell.Cell.ColumnId), Content: KeyTermCellRowName.SerializeCell(cell.Cell), Sequence: index + 1)).ToList();
        var closingName = KeyTermCellRowName.BuildEnd(rows.Count);
        var closing = KeyTermCellRowName.SerializeEnd(table);

        // Nothing is created for a run that is not Running (a cancel that landed during the model call, an end by another delivery, a stale run).
        if (EffectiveRunState(await ReadRunRowAsync(runId, cancellationToken).ConfigureAwait(false), at) != PlaybookRunState.Running)
        {
            return false;
        }

        var existing = await ReadKeyTermRowsAsync(runId, cancellationToken).ConfigureAwait(false);

        // A closing row that already exists decides the shape of the run's table; a request of another shape is not "recorded" (it would be answered true and then never be read).
        if (existing is { HasEnd: true, End: { } stored, Agreements: { } storedAgreements }
            && (existing.EndCount != rows.Count
                || !stored.Columns.SequenceEqual(table.Columns)
                || !storedAgreements.SequenceEqual(table.Agreements)))
        {
            return false;
        }

        var recorded = existing.Cells.Select(c => (c.DocumentId, c.Cell.ColumnId)).ToHashSet();
        foreach (var (cell, name, content, sequence) in rows)
        {
            if (recorded.Contains((cell.DocumentId, cell.Cell.ColumnId)))
            {
                continue;
            }

            var entity = RedlineRow(runId, KeyTermCellRowName.RowId(runId, cell.DocumentId, cell.Cell.ColumnId), name, sequence, at);
            entity[OutputJsonColumn] = content;
            await CreateRedlineRowAsync(entity, runId, cancellationToken, async () =>
                (await ReadKeyTermRowsAsync(runId, cancellationToken).ConfigureAwait(false)).Cells.Any(c => c.DocumentId == cell.DocumentId && string.Equals(c.Cell.ColumnId, cell.Cell.ColumnId, StringComparison.Ordinal)))
                .ConfigureAwait(false);
        }

        // The closing row last: it is what makes the table readable, so it is written only once every cell row is.
        if (!existing.HasEnd)
        {
            var entity = RedlineRow(runId, KeyTermCellRowName.EndRowId(runId), closingName, rows.Count + 1, at);
            entity[OutputJsonColumn] = closing;
            await CreateRedlineRowAsync(entity, runId, cancellationToken, async () =>
                (await ReadKeyTermRowsAsync(runId, cancellationToken).ConfigureAwait(false)).HasEnd)
                .ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// Whether the run's key-term table is committed: its closing row exists, counts exactly the cell rows stored and every agreement has a cell for every column (the same test the
    /// read uses). A run is completed only after this reads true, so a Completed key-term run always has a readable table.
    /// </summary>
    public async Task<bool> IsKeyTermCellsCommittedAsync(Guid runId, CancellationToken cancellationToken) =>
        (await ReadKeyTermRowsAsync(runId, cancellationToken).ConfigureAwait(false)).IsCommitted;

    /// <summary>
    /// The key-term rows of a run: its cell rows and its closing row, parsed (a row whose name or content is not what <see cref="KeyTermCellRowName"/> writes is ignored). One entry per
    /// agreement and column (the row created first wins; a row id breaks a tie). The table is <see cref="KeyTermRows.IsCommitted"/> only when the closing row exists, counts exactly the
    /// cells stored and the cells are the full agreements x columns grid the closing row names.
    /// </summary>
    private async Task<KeyTermRows> ReadKeyTermRowsAsync(Guid runId, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(NodeRunEntity) { ColumnSet = new ColumnSet(NameColumn, SequenceColumn, CreatedOnColumn, OutputJsonColumn) };
        query.Criteria.AddCondition(NodeRunRunColumn, ConditionOperator.Equal, runId);
        query.Criteria.AddCondition(NameColumn, ConditionOperator.BeginsWith, KeyTermCellRowName.Prefix);
        query.AddOrder(SequenceColumn, OrderType.Ascending);
        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        var cells = new List<(int Sequence, DateTime CreatedOn, Guid Id, StoredKeyTermCell Cell)>();
        (DateTime CreatedOn, Guid Id, int Count, StoredKeyTermCells Content, IReadOnlyList<Guid> Agreements)? end = null;
        foreach (var row in rows?.Entities ?? Enumerable.Empty<Entity>())
        {
            var name = row.GetAttributeValue<string>(NameColumn);
            var created = row.GetAttributeValue<DateTime?>(CreatedOnColumn) ?? DateTime.MaxValue;
            var content = row.GetAttributeValue<string>(OutputJsonColumn);
            if (KeyTermCellRowName.TryParseEnd(name, out var count))
            {
                if (KeyTermCellRowName.TryReadEnd(content, out var endContent, out var agreements)
                    && (end is null || (created, row.Id).CompareTo((end.Value.CreatedOn, end.Value.Id)) < 0))
                {
                    end = (created, row.Id, count, endContent, agreements);
                }
            }
            else if (KeyTermCellRowName.TryParse(name, out var documentId, out var columnId) && KeyTermCellRowName.TryReadCell(content, columnId, out var cell))
            {
                cells.Add((row.GetAttributeValue<int?>(SequenceColumn) ?? 0, created, row.Id, new StoredKeyTermCell(documentId, cell)));
            }
        }

        var distinct = cells
            .OrderBy(c => c.CreatedOn).ThenBy(c => c.Id)
            .DistinctBy(c => (c.Cell.DocumentId, c.Cell.Cell.ColumnId))
            .OrderBy(c => c.Sequence)
            .Select(c => c.Cell)
            .ToList();
        return new KeyTermRows(distinct, end is { } e ? e.Count : null, end?.Content, end?.Agreements);
    }

    /// <summary>The committed key-term table of a run, or <see langword="null"/> when none is (no closing row, one that counts other than the cell rows, or a grid with a cell missing). Agreement by agreement, columns in the closing row's order.</summary>
    private async Task<StoredKeyTermCells?> ReadKeyTermCellsAsync(Guid runId, CancellationToken cancellationToken)
    {
        var rows = await ReadKeyTermRowsAsync(runId, cancellationToken).ConfigureAwait(false);
        if (!rows.IsCommitted || rows.End is not { } end || rows.Agreements is not { } agreements)
        {
            return null;
        }

        var ordered = agreements
            .SelectMany(document => end.Columns.Select(column => rows.Cells.First(c => c.DocumentId == document && string.Equals(c.Cell.ColumnId, column.ColumnId, StringComparison.Ordinal))))
            .ToList();
        return end with { Cells = ordered };
    }

    /// <summary>The rows of a key-term table: the cells, and the closing row's count, content and agreements (its <c>Cells</c> empty: the cells are the rows').</summary>
    private sealed record KeyTermRows(IReadOnlyList<StoredKeyTermCell> Cells, int? EndCount, StoredKeyTermCells? End, IReadOnlyList<Guid>? Agreements)
    {
        public bool HasEnd => EndCount is not null;

        public bool IsCommitted =>
            EndCount is { } count && End is { } end && Agreements is { } agreements
            && count == Cells.Count && count == agreements.Count * end.Columns.Count
            && agreements.All(document => end.Columns.All(column => Cells.Any(c => c.DocumentId == document && string.Equals(c.Cell.ColumnId, column.ColumnId, StringComparison.Ordinal))));
    }

    /// <summary>
    /// A general contract review for the caller who started it (the same owner rule as <see cref="GetOwnedReviewRunAsync"/>, inside the
    /// query), or <see langword="null"/> when there is no such row, it is not a review run, it is another caller's, or its state is not one
    /// this code knows. The state is the one a read reports (a Running run past <see cref="PlaybookRunLimits.StaleRunningAfter"/> is Failed
    /// with <see cref="PlaybookRunReasonCodes.TimedOut"/>). A Completed run carries its recorded outcomes; any other state carries none.
    /// </summary>
    public async Task<StoredReviewRunDetail?> GetOwnedReviewRunDetailAsync(
        Guid runId, string callerOid, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (ReviewRunQuery(callerOid, top: 1) is not { } query)
        {
            return null;
        }

        query.ColumnSet.AddColumns(StatusColumn, ErrorCodeColumn, ModifiedOnColumn, InputContextColumn);
        query.Criteria.AddCondition(RunIdColumn, ConditionOperator.Equal, runId);
        query.Criteria.AddCondition(ReviewRefColumn, ConditionOperator.NotNull);
        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        var row = rows?.Entities?.FirstOrDefault();
        if (row is null || ToOwnedReviewRun(row, callerOid) is not { } run || EffectiveRunState(row, now) is not { } state)
        {
            return null;
        }

        var stored = TryFromRunOption(row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value);
        var code = row.GetAttributeValue<string>(ErrorCodeColumn);
        if (stored == PlaybookRunState.Running && state == PlaybookRunState.Failed)
        {
            code = PlaybookRunReasonCodes.TimedOut;
        }

        var input = ReadInputContext(row.GetAttributeValue<string>(InputContextColumn));
        // A redline summary run (task 021) has no position outcomes: its Completed read carries the committed redline summary instead.
        var isRedline = string.Equals(input?.ReviewOperation, ReviewRunContext.MarkupOperation, StringComparison.Ordinal);
        // A key-term run (task 022 part B) has no position outcomes either: its Completed read carries the committed key-term table.
        var isKeyTerms = string.Equals(input?.ReviewOperation, KeyTermCellRowName.RunOperation, StringComparison.Ordinal);
        var outcomes = state == PlaybookRunState.Completed && !isRedline && !isKeyTerms
            ? await ReadPositionOutcomeRowsAsync(runId, cancellationToken).ConfigureAwait(false)
            : [];
        var redline = state == PlaybookRunState.Completed && isRedline
            ? await ReadRedlineSummaryAsync(runId, cancellationToken).ConfigureAwait(false)
            : null;
        var keyTerms = state == PlaybookRunState.Completed && isKeyTerms
            ? await ReadKeyTermCellsAsync(runId, cancellationToken).ConfigureAwait(false)
            : null;
        return new StoredReviewRunDetail(
            run, state, state == PlaybookRunState.Failed ? code : null, input?.ReviewType, input?.ReviewSide, outcomes, input?.ReviewOperation, redline, keyTerms);
    }

    private async Task<Entity?> ReadRunRowAsync(Guid runId, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = new ColumnSet(StatusColumn, ReviewRefColumn, VersionColumn, ModifiedOnColumn, StartedOnColumn, CompletedOnColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RunIdColumn, ConditionOperator.Equal, runId);
        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        return rows?.Entities?.FirstOrDefault();
    }

    /// <summary>One dispatch row of this run by its name: the Running one (<paramref name="runningOnly"/>) or any state. Always run id + name.</summary>
    private async Task<Entity?> FindEngineRowAsync(Guid runId, string name, bool runningOnly, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(NodeRunEntity)
        {
            ColumnSet = new ColumnSet(NameColumn, StatusColumn, StartedOnColumn, ErrorMessageColumn, VersionColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(NodeRunRunColumn, ConditionOperator.Equal, runId);
        query.Criteria.AddCondition(NameColumn, ConditionOperator.Equal, name);
        if (runningOnly)
        {
            query.Criteria.AddCondition(StatusColumn, ConditionOperator.Equal, ToNodeOption(PlaybookNodeRunOutcome.Running));
        }

        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        return rows?.Entities?.FirstOrDefault();
    }

    /// <summary>Ends one Running dispatch row conditionally: true when this call wrote it, false when it lost a race.</summary>
    private async Task<bool> TryEndEngineRowAsync(
        Entity row, PlaybookNodeRunOutcome outcome, string? errorCode, DateTimeOffset completedAt, CancellationToken cancellationToken)
    {
        var fields = new Dictionary<string, object>
        {
            [StatusColumn] = new OptionSetValue(ToNodeOption(outcome)),
            [CompletedOnColumn] = completedAt.UtcDateTime,
        };

        if (row.GetAttributeValue<DateTime?>(StartedOnColumn) is { } startedOn)
        {
            fields[DurationColumn] = (int)Math.Clamp((completedAt.UtcDateTime - startedOn).TotalMilliseconds, 0, int.MaxValue);
        }

        if (!string.IsNullOrEmpty(errorCode))
        {
            fields[ErrorMessageColumn] = Truncate(errorCode, ShortTextMaxLength);
        }

        return await UpdateIfUnchangedAsync(NodeRunEntity, row, fields, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/> on the version <paramref name="row"/> was read at: true when written,
    /// false when the row changed since (Dataverse <c>ConcurrencyVersionMismatch</c>, surfaced as <see cref="System.Data.DBConcurrencyException"/>).
    /// A row read without a version is a programming error, never an unconditional write.
    /// </summary>
    private async Task<bool> UpdateIfUnchangedAsync(string entity, Entity row, Dictionary<string, object> fields, CancellationToken cancellationToken)
    {
        var version = row.GetAttributeValue<long?>(VersionColumn)
            ?? (long.TryParse(row.RowVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null);
        if (version is null)
        {
            throw new InvalidOperationException($"The {entity} row was read without a row version; a conditional update is not possible.");
        }

        try
        {
            await _dataverse.UpdateIfRowVersionMatchesAsync(
                entity, row.Id, version.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), fields, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (System.Data.DBConcurrencyException)
        {
            return false;
        }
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
            // Task 014 part B: an engine-dispatch row (any state) is the contract agents' record of an engine job, never a node of the
            // run: the one exclusion rule (EngineNodeRunName.IsEngineRow) keeps the node view, the metrics, CurrentNodeId and every MCP
            // run tool byte-identical to a run with no such row. Task 020: the same rule covers a position-outcome row and the review's
            // continuation marker.
            if (EngineNodeRunName.IsEngineRow(
                    nodeRow.GetAttributeValue<string>(NameColumn), nodeRow.GetAttributeValue<EntityReference>(NodeRunNodeColumn) is not null))
            {
                continue;
            }

            if (TryFromNodeOption(nodeRow.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value) is not { } outcome
                || outcome == PlaybookNodeRunOutcome.Running)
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
    /// when there is no such row, it is neither a coded Binding run nor an intake run (coded, no Binding), or the caller may not read it.
    /// Identifiers, state and timings only (ADR-015).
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
            || row.GetAttributeValue<OptionSetValue>(RunKindColumn)?.Value != (int)PlaybookRunKind.Coded)
        {
            return null;
        }

        // An intake run is coded and has no Binding; any other coded run is read through its Binding.
        var bindingId = row.GetAttributeValue<EntityReference>(BindingColumn) is { } binding && binding.Id != Guid.Empty ? binding.Id : (Guid?)null;
        if (bindingId is null && ReadTriggerSource(row) != PlaybookRunTriggerSource.Intake)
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
            bindingId,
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

    /// <summary>
    /// specialist-legal-agents-contracts-r2 task 012 (FR-06): a stored review run (one that carries a review ref) by its run id, for
    /// the caller who started it, or <see langword="null"/> when there is no such row, it is not a review run, or it is another
    /// caller's. Identifiers, hashes and times only (ADR-015).
    /// </summary>
    /// <remarks>
    /// Starter-only, and outside the scope of any widening of run reads to admins or document readers (consolidation-r1 task 031):
    /// nobody but the starter may resolve a review ref or route code. The owner rule runs inside the query (<see cref="ReviewRunQuery"/>).
    /// </remarks>
    public async Task<StoredReviewRun?> GetOwnedReviewRunAsync(Guid runId, string callerOid, CancellationToken cancellationToken)
    {
        if (ReviewRunQuery(callerOid, top: 1) is not { } query)
        {
            return null;
        }

        query.Criteria.AddCondition(RunIdColumn, ConditionOperator.Equal, runId);
        query.Criteria.AddCondition(ReviewRefColumn, ConditionOperator.NotNull);
        return (await ReadReviewRunsAsync(query, callerOid, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
    }

    /// <summary>
    /// specialist-legal-agents-contracts-r2 task 012 (FR-13): the caller's newest stored runs (up to 10) that carry
    /// <paramref name="routeCode"/> (the canonical form). A short code can repeat across runs, so the caller of this method decides
    /// which row, if any, the code stands for.
    /// </summary>
    /// <remarks>
    /// Starter-only, and outside the scope of any widening of run reads to admins or document readers (consolidation-r1 task 031).
    /// The owner rule runs inside the query, so other callers' rows with the same code never push the caller's row out of the top 10.
    /// </remarks>
    public async Task<IReadOnlyList<StoredReviewRun>> FindOwnedReviewRunsByRouteCodeAsync(
        string routeCode, string callerOid, CancellationToken cancellationToken)
    {
        if (ReviewRunQuery(callerOid, top: RouteCodeLookupTop) is not { } query)
        {
            return [];
        }

        query.Criteria.AddCondition(RouteCodeColumn, ConditionOperator.Equal, routeCode);
        query.AddOrder(StartedOnColumn, OrderType.Descending);
        return await ReadReviewRunsAsync(query, callerOid, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// specialist-legal-agents-contracts-r2 task 012 (FR-13): the caller's newest review runs (up to 10) in one conversation (by its
    /// keyed hash) that started no later than <paramref name="notAfter"/>. Used to tell the run a reply belongs to from an older run of
    /// the same chat.
    /// </summary>
    /// <remarks>
    /// Starter-only, and outside the scope of any widening of run reads to admins or document readers (consolidation-r1 task 031).
    /// The owner rule runs inside the query.
    /// </remarks>
    public async Task<IReadOnlyList<StoredReviewRun>> FindOwnedReviewRunsInConversationAsync(
        string conversationHash, string callerOid, DateTimeOffset notAfter, CancellationToken cancellationToken)
    {
        if (ReviewRunQuery(callerOid, top: RouteCodeLookupTop) is not { } query)
        {
            return [];
        }

        query.Criteria.AddCondition(ConversationHashColumn, ConditionOperator.Equal, conversationHash);
        query.Criteria.AddCondition(StartedOnColumn, ConditionOperator.LessEqual, notAfter.UtcDateTime);
        query.Criteria.AddCondition(ReviewRefColumn, ConditionOperator.NotNull);
        query.AddOrder(StartedOnColumn, OrderType.Descending);
        return await ReadReviewRunsAsync(query, callerOid, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The link alias that carries the starter's Entra object id back on each review row.</summary>
    internal const string StarterAlias = "starter";

    /// <summary>
    /// A review-run query restricted to rows the caller started: an inner join from <c>sprk_triggeredby</c> to <c>systemuser</c> on the
    /// caller's Entra object id, so the filter runs in Dataverse and the whole read is one call. <see langword="null"/> when the caller's
    /// oid is not a GUID (no row can match).
    /// </summary>
    private static QueryExpression? ReviewRunQuery(string callerOid, int top)
    {
        if (!Guid.TryParse(callerOid, out var oid) || oid == Guid.Empty)
        {
            return null;
        }

        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = new ColumnSet(
                RouteCodeColumn, ReviewRefColumn, ConversationHashColumn, StartedOnColumn, CompletedOnColumn, TriggeredByColumn),
            TopCount = top,
        };
        var starter = query.AddLink(SystemUserEntity, TriggeredByColumn, "systemuserid", JoinOperator.Inner);
        starter.EntityAlias = StarterAlias;
        starter.Columns = new ColumnSet(SystemUserOidColumn);
        starter.LinkCriteria.AddCondition(SystemUserOidColumn, ConditionOperator.Equal, oid);

        // Issue #1576: a disabled systemuser keeps its oid. Its runs are not the caller's to read back (fail closed).
        starter.LinkCriteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
        return query;
    }

    private async Task<IReadOnlyList<StoredReviewRun>> ReadReviewRunsAsync(
        QueryExpression query, string callerOid, CancellationToken cancellationToken)
    {
        var rows = await _dataverse.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
        var owned = new List<StoredReviewRun>();
        foreach (var row in rows?.Entities ?? Enumerable.Empty<Entity>())
        {
            if (ToOwnedReviewRun(row, callerOid) is { } run)
            {
                owned.Add(run);
            }
        }

        return owned;
    }

    /// <summary>The row as a review run, after a second owner check on the joined starter oid (the query already filtered on it).</summary>
    private static StoredReviewRun? ToOwnedReviewRun(Entity row, string callerOid)
    {
        var joined = row.GetAttributeValue<AliasedValue>($"{StarterAlias}.{SystemUserOidColumn}")?.Value;
        var startedByOid = joined switch
        {
            Guid id when id != Guid.Empty => id.ToString("D"),
            string text => text,
            _ => null,
        };
        if (!IsSameOid(startedByOid, callerOid))
        {
            return null;
        }

        return new StoredReviewRun(
            row.Id,
            row.GetAttributeValue<string>(RouteCodeColumn),
            row.GetAttributeValue<string>(ReviewRefColumn),
            row.GetAttributeValue<string>(ConversationHashColumn),
            ToOffset(row.GetAttributeValue<DateTime?>(StartedOnColumn)),
            ToOffset(row.GetAttributeValue<DateTime?>(CompletedOnColumn)));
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
            var personStepStarted = _time.GetTimestamp();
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
                        runId, row, reader.Id, ReadAccessCheckBudget - _time.GetElapsedTime(personStepStarted),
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

        return await CanOpenSubjectAsync(runId, subject, ReadTriggerSource(row), http, caller, callerOid, cancellationToken).ConfigureAwait(false)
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
    /// <para>An <see cref="PlaybookRunTriggerSource.Intake"/> run is decided on the service request it is regarding, or on nothing: never on a
    /// document, also when the regarding is empty, unreadable or another table. Only an intake run is decided on a service request.</para>
    /// </summary>
    internal static PlaybookRunRegarding? SubjectOf(Entity row)
    {
        if (ReadTriggerSource(row) == PlaybookRunTriggerSource.Intake)
        {
            return ReadRegarding(row) is { } request && IsServiceRequest(request) ? request : null;
        }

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

    private static bool IsServiceRequest(PlaybookRunRegarding record) =>
        string.Equals(record.EntityLogicalName, AnalysisAuthorizationFilter.ServiceRequestLogicalName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The entity set the caller's Read on a run's subject record is asked on: for an intake run a service request only, for any other run
    /// the records <see cref="SemanticSearchAuthorizationFilter.TryResolveAuthorizableEntitySet"/> accepts.
    /// </summary>
    private static bool TryResolveSubjectEntitySet(PlaybookRunRegarding record, PlaybookRunTriggerSource source, out string entitySet)
    {
        if (source != PlaybookRunTriggerSource.Intake)
        {
            return SemanticSearchAuthorizationFilter.TryResolveAuthorizableEntitySet(record.EntityLogicalName, out entitySet);
        }

        entitySet = AnalysisAuthorizationFilter.ServiceRequestEntitySet;
        return IsServiceRequest(record);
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
        Guid runId, PlaybookRunRegarding subject, PlaybookRunTriggerSource source, HttpContext http, ClaimsPrincipal caller, string callerOid,
        CancellationToken cancellationToken)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(ReadAccessCheckBudget);
        try
        {
            var check = string.Equals(subject.EntityLogicalName, DocumentEntity, StringComparison.OrdinalIgnoreCase)
                ? CanOpenDocumentAsync(http, caller, subject.RecordId, bound.Token)
                : CanOpenRecordAsync(http, callerOid, subject, source, bound.Token);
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
        HttpContext http, string callerOid, PlaybookRunRegarding record, PlaybookRunTriggerSource source, CancellationToken cancellationToken)
    {
        if (!TryResolveSubjectEntitySet(record, source, out var entitySet)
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
                .WaitAsync(remaining, _time, cancellationToken).ConfigureAwait(false);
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
                .WaitAsync(ReadAccessCheckBudget, _time, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Task 012: the review columns a run carries. Each is written only when set, so another writer's rows are unchanged.</summary>
    private static IEnumerable<(string Column, object Value)> ReviewFields(PlaybookRunRecord run)
    {
        if (run.ProfileVersionId is { } profileVersionId && profileVersionId != Guid.Empty)
        {
            yield return (ProfileVersionColumn, new EntityReference(ProfileVersionEntity, profileVersionId));
        }

        if (!string.IsNullOrEmpty(run.GateDecision))
        {
            yield return (GateDecisionColumn, Truncate(run.GateDecision, ShortTextMaxLength));
        }

        // Identity values are compared for equality (on read, or against a recomputed profile hash), so a shortened value would never
        // match again: refuse, never truncate.
        if (!string.IsNullOrEmpty(run.ProfileHash))
        {
            yield return (ProfileHashColumn, Whole(run.ProfileHash, ProfileHashColumn, HashMaxLength));
        }

        if (!string.IsNullOrEmpty(run.RouteCode))
        {
            yield return (RouteCodeColumn, Whole(run.RouteCode, RouteCodeColumn, RouteCodeMaxLength));
        }

        if (!string.IsNullOrEmpty(run.ReviewRef))
        {
            yield return (ReviewRefColumn, Whole(run.ReviewRef, ReviewRefColumn, ShortTextMaxLength));
        }

        if (!string.IsNullOrEmpty(run.ConversationHash))
        {
            yield return (ConversationHashColumn, Whole(run.ConversationHash, ConversationHashColumn, HashMaxLength));
        }

        if (!string.IsNullOrEmpty(run.AgentHash))
        {
            yield return (AgentHashColumn, Whole(run.AgentHash, AgentHashColumn, HashMaxLength));
        }
    }

    /// <summary>The value unchanged, or an <see cref="ArgumentException"/> naming the column (never the value) when it is too long.</summary>
    private static string Whole(string value, string column, int maxLength) =>
        value.Length <= maxLength
            ? value
            : throw new ArgumentException($"The value for {column} is longer than {maxLength} characters; it is not written.", nameof(value));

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

    /// <summary>
    /// <c>sprk_noderunstatus</c>: 0 Pending, 1 Running, 2 Completed, 3 Failed, 4 Skipped. The orchestrator writes 2, 3 and 4; 1 is the
    /// engine-dispatch row of a contract review run while its engine job runs (task 014 part B). 0 is never written. Every outcome is
    /// mapped explicitly: a new member must be added here, never reach a default branch.
    /// </summary>
    internal static int ToNodeOption(PlaybookNodeRunOutcome outcome) => outcome switch
    {
        PlaybookNodeRunOutcome.Running => 1,
        PlaybookNodeRunOutcome.Completed => 2,
        PlaybookNodeRunOutcome.Failed => 3,
        PlaybookNodeRunOutcome.Skipped => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown node outcome."),
    };

    internal static PlaybookNodeRunOutcome? TryFromNodeOption(int? value) => value switch
    {
        1 => PlaybookNodeRunOutcome.Running,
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

    /// <summary>The identifiers-only document ids of <c>sprk_inputcontextjson</c> (the v0 member every version keeps); the review keys are read by <see cref="DurableWorkflows.RunInputContext"/>.</summary>
    private sealed record InputContext(IReadOnlyList<Guid> DocumentIds);

    /// <summary>
    /// Task 020/021: the review keys (type, side, operation) a run carries, for <see cref="DurableWorkflows.RunInputContext.Serialize"/>
    /// (top-level members, written only when set); null when the run is not a review run.
    /// </summary>
    private static DurableWorkflows.StoredReviewKeys? ReviewKeysOf(PlaybookRunRecord run) =>
        run.ReviewType is null && run.ReviewSide is null && run.ReviewOperation is null
            ? null
            : new DurableWorkflows.StoredReviewKeys(run.ReviewType, run.ReviewSide, run.ReviewOperation);

    /// <summary>The review keys of a stored row, read through <see cref="DurableWorkflows.RunInputContext.Read"/> (any version); null when it has none.</summary>
    private static DurableWorkflows.StoredReviewKeys? ReadInputContext(string? inputContextJson) => DurableWorkflows.RunInputContext.Read(inputContextJson).Review;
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

    /// <summary>
    /// Task 014 part B: an engine-dispatch row (<see cref="EngineNodeRunName"/>) whose engine job has not completed. Never a playbook
    /// node's outcome and never part of a stored run's node view (<see cref="EngineNodeRunName.IsEngineRow"/>).
    /// </summary>
    Running,
}

/// <summary>The record subject of a run: a Dataverse table logical name and a row id.</summary>
public sealed record PlaybookRunRegarding(string EntityLogicalName, Guid RecordId);

/// <summary>The start of a durable run as its record has it stored (<see cref="PlaybookRunRecordStore.ReadDurableRunStartAsync"/>).</summary>
/// <param name="RunId">The record's own id.</param>
/// <param name="Kind">The stored <see cref="PlaybookRunKind"/> option, or null.</param>
/// <param name="TriggerSource">The stored <see cref="PlaybookRunTriggerSource"/> option, or null.</param>
/// <param name="StartedBy">The stored starter, or null.</param>
/// <param name="InputContextJson">The stored input context, as it is.</param>
internal sealed record DurableRunRecordedStart(Guid RunId, int? Kind, int? TriggerSource, Guid? StartedBy, string? InputContextJson);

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

/// <summary>What <see cref="PlaybookRunRecordStore.RecordRunEndAsync"/> did.</summary>
internal enum PlaybookRunEndWrite
{
    /// <summary>The existing row carries the end.</summary>
    Updated,

    /// <summary>There was no row; one was created with the end.</summary>
    Created,

    /// <summary>There was no row and the caller asked for none.</summary>
    NotRecorded,

    /// <summary>The row changed before every write; the end is not recorded.</summary>
    KeptChanging,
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

    // ---- specialist-legal-agents-contracts-r2 task 012: review runs (ReviewIdentityService sets these; other writers leave them null). ----

    /// <summary>The most specific <c>sprk_agentprofileversion</c> the run compiled (FR-15); <see cref="ProfileHash"/> names the whole set.</summary>
    public Guid? ProfileVersionId { get; init; }

    /// <summary>
    /// The compiled profile's version hash (<c>sha256:</c> + 64 hex over every compiled layer and the compiler version, FR-15): the one
    /// value that identifies exactly which firm, role, person and matter versions the run used.
    /// </summary>
    public string? ProfileHash { get; init; }

    /// <summary>The <c>GateOutcome</c> name the one confirmation gate decided (FR-04).</summary>
    public string? GateDecision { get; init; }

    /// <summary>The canonical route code, for example <c>SPK-C-7F2K</c> (FR-13).</summary>
    public string? RouteCode { get; init; }

    /// <summary>The server-issued review id (FR-06).</summary>
    public string? ReviewRef { get; init; }

    /// <summary>Keyed hash of <c>X-Microsoft-AI-ConversationId</c>; never the raw value (FR-10, NFR-02).</summary>
    public string? ConversationHash { get; init; }

    /// <summary>Keyed hash of <c>X-Microsoft-AI-AgentId</c>; null when the caller sent none (FR-10, NFR-02).</summary>
    public string? AgentHash { get; init; }

    /// <summary>
    /// Task 020: the agreement type key of a general contract review, kept in <c>sprk_inputcontextjson</c> (no new column) with
    /// <see cref="ReviewSide"/>. Null for every other run, whose stored input context is then byte-identical to before.
    /// </summary>
    public string? ReviewType { get; init; }

    /// <summary>Task 020: the side of a general contract review (see <see cref="ReviewType"/>).</summary>
    public string? ReviewSide { get; init; }

    /// <summary>
    /// Task 021: the engine operation a review run continues from, kept in <c>sprk_inputcontextjson</c> (no new column) next to the type and side: <c>markup</c>
    /// for a redline summary. Null for a general contract review (whose one dispatch is <c>review-segment</c>), and then the stored input context is
    /// byte-identical to before.
    /// </summary>
    public string? ReviewOperation { get; init; }
}

/// <summary>
/// Task 020: what a general contract review's completion needs from the run row: its state as a read reports it, its starter, the profile
/// hash recorded at start and the review's type and side. Read app-only (the completion has no caller); ids, hashes and keys only (ADR-015).
/// </summary>
/// <param name="RunId">The run.</param>
/// <param name="State">The state as a read reports it (a Running run past the stale limit is Failed).</param>
/// <param name="StartedBy">The starter's <c>systemuserid</c> (<c>sprk_triggeredby</c>), or null when the row has none.</param>
/// <param name="ProfileHash">The compiled profile's version hash recorded at start, or null.</param>
/// <param name="ReviewType">The agreement type key, or null when the run is not a general contract review.</param>
/// <param name="ReviewSide">The side, or null when the run is not a general contract review.</param>
/// <param name="ReviewOperation">Task 021: <c>markup</c> for a redline summary run; null for a general contract review (<see cref="ContinuesFrom"/>).</param>
public sealed record ReviewRunContext(
    Guid RunId, PlaybookRunState State, Guid? StartedBy, string? ProfileHash, string? ReviewType, string? ReviewSide, string? ReviewOperation = null)
{
    /// <summary>
    /// The engine operation whose completion this run's follow-up job continues: <c>review-segment</c> for a general contract review (no
    /// <see cref="ReviewOperation"/>), the recorded operation for a redline summary. The completion handler and the job both compare the dispatch they hold
    /// with this, so a dispatch of the other function never continues the run.
    /// </summary>
    public string ContinuesFrom => ReviewOperation ?? ReviewSegmentOperation;

    /// <summary>The engine operation of a general contract review. Intake's <c>ContractEngineOperations.ReviewSegment</c>, copied because
    /// the run-record writer may not name intake's namespace (consolidation 063a, RunnerCoreDependencyDirectionTests); a unit test
    /// pins the two equal.</summary>
    public const string ReviewSegmentOperation = "review-segment";

    /// <summary>The engine operation of a redline summary (task 021). Intake's <c>ContractEngineOperations.Markup</c>; same rule as
    /// <see cref="ReviewSegmentOperation"/>.</summary>
    public const string MarkupOperation = "markup";
}

/// <summary>One recorded position outcome of a general contract review: the topic and one of the position outcome codes.</summary>
public sealed record StoredPositionOutcome(string TopicId, string Outcome);

/// <summary>
/// Task 020: a general contract review read back for its starter (<see cref="PlaybookRunRecordStore.GetOwnedReviewRunDetailAsync"/>): the
/// identity, the state as a read reports it, the closed failure code and, for a Completed run, one outcome per position in force.
/// </summary>
public sealed record StoredReviewRunDetail(
    StoredReviewRun Run,
    PlaybookRunState State,
    string? ErrorCode,
    string? ReviewType,
    string? ReviewSide,
    IReadOnlyList<StoredPositionOutcome> Outcomes,
    string? ReviewOperation = null,
    StoredRedlineSummary? Redline = null,
    StoredKeyTermCells? KeyTerms = null);

/// <summary>One recorded change of a redline summary: the change's id, its clause (null when it has none), the position topic (null when no position covers it), a rating code and one line.</summary>
public sealed record StoredRedlineItem(string ChangeId, string? Clause, string? Topic, string Rating, string Summary);

/// <summary>One format-only change of a counterparty's markup: its id and clause. No text: a format-only change is only listed.</summary>
public sealed record StoredFormatOnlyChange(string ChangeId, string? Clause);

/// <summary>
/// A redline summary as stored (<see cref="PlaybookRunRecordStore.RecordRedlineSummaryAsync"/>): the items in document order, the count of format-only changes and the first few of
/// them, the reader's warning codes, the Action version that wrote the summary and the number of model calls it took. The last three live on the closing row.
/// </summary>
public sealed record StoredRedlineSummary(IReadOnlyList<StoredRedlineItem> Items, int FormatOnlyCount, IReadOnlyList<StoredFormatOnlyChange> FormatOnly)
{
    /// <summary>The distinct warning codes of the markup reader (<see cref="AgreementRedlineWarnings"/>: the closed set, in its order); empty when it raised none. Codes only, never a message.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>The Action name and version that wrote the summary (<see cref="AgreementRedlineSummaryAction.Version"/>); null on a summary written before it was recorded.</summary>
    public string? ActionVersion { get; init; }

    /// <summary>How many model calls (batches of <see cref="AgreementRedlineLimits.SummaryBatchSize"/> changes) the summary took; 0 when no call was made or it was not recorded.</summary>
    public int Batches { get; init; }
}

/// <summary>
/// Task 021: the names, ids and content of the node-run rows of a redline summary: <c>change:{changeId}@{rating}</c> per change and the closing row
/// <c>change:end@{count}</c>, for example <c>change:c3@deviates</c> and <c>change:end@12</c>. A <c>change:</c> row belongs to the review run it was written to
/// and, like the engine and position rows, is hidden from every playbook run read by the one exclusion rule (<see cref="EngineNodeRunName.IsEngineRow"/>).
/// The id of each row derives from the run and the change id (<see cref="RowId"/>; the rating is not part of it), so a repeated or concurrent delivery creates one
/// row per change and the first answer stays. ADR-015: the NAME carries a change id and a rating code (and a count) only; the content is the bounded JSON of
/// <see cref="SerializeChange"/>, written to <c>sprk_outputjson</c> by that one store method and read by that one store method.
/// </summary>
public static class RedlineChangeRowName
{
    /// <summary>The prefix of every redline row name.</summary>
    public const string Prefix = "change:";

    /// <summary>The most format-only changes listed in the closing row (the rest are counted): the bound the facade's limits state.</summary>
    internal const int MaxFormatOnlyListed = 50;

    private const string EndToken = "end";

    private const char Separator = '@';

    /// <summary>The longest stored summary line, clause, topic and change id the store accepts (the facade's limits are tighter; these only keep a row bounded whoever writes it).</summary>
    private const int MaxSummaryChars = 400;

    private const int MaxLabelChars = 100;

    /// <summary>The id of the row that records a change on a run: a name-based id over the run and the change id ONLY (never the rating).</summary>
    public static Guid RowId(Guid runId, string changeId)
    {
        if (changeId is null || !ChangeIdPattern.IsMatch(changeId))
        {
            throw new ArgumentException("A redline row names a change id.", nameof(changeId));
        }

        return EngineNodeRunName.RowId(runId, string.Concat(Prefix, changeId));
    }

    /// <summary>The id of the closing row of a run.</summary>
    public static Guid EndRowId(Guid runId) => EngineNodeRunName.RowId(runId, string.Concat(Prefix, EndToken));

    /// <summary>The row name of a change and a rating code. Anything that is not a change id and a lower-case rating code is an <see cref="ArgumentException"/>.</summary>
    public static string Build(string changeId, string rating)
    {
        if (changeId is null || !ChangeIdPattern.IsMatch(changeId) || rating is null || !RatingPattern.IsMatch(rating))
        {
            throw new ArgumentException("A redline row names a change id and a rating code.");
        }

        return string.Concat(Prefix, changeId, Separator.ToString(), rating);
    }

    /// <summary>Reads a name written by <see cref="Build"/>; anything else (including the closing row) is false.</summary>
    public static bool TryParse(string? name, out string changeId, out string rating)
    {
        changeId = string.Empty;
        rating = string.Empty;
        if (name is null || !name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var separator = name.LastIndexOf(Separator);
        if (separator <= Prefix.Length)
        {
            return false;
        }

        var id = name[Prefix.Length..separator];
        var code = name[(separator + 1)..];
        if (!ChangeIdPattern.IsMatch(id) || !RatingPattern.IsMatch(code))
        {
            return false;
        }

        changeId = id;
        rating = code;
        return true;
    }

    /// <summary>The closing row's name: <c>change:end@{count}</c>.</summary>
    public static string BuildEnd(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return string.Concat(Prefix, EndToken, Separator.ToString(), count.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Reads a name written by <see cref="BuildEnd"/>; anything else is false.</summary>
    public static bool TryParseEnd(string? name, out int count)
    {
        count = 0;
        var head = string.Concat(Prefix, EndToken, Separator.ToString());
        return name is not null && name.StartsWith(head, StringComparison.Ordinal)
            && int.TryParse(name.AsSpan(head.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out count)
            && BuildEnd(count) == name;
    }

    /// <summary>The bounded JSON a change row keeps: <c>{"clause","topic","summary"}</c> (null members omitted). Throws when a value is over the store's own bounds.</summary>
    internal static string SerializeChange(StoredRedlineItem item)
    {
        if (item.Summary is null || item.Summary.Length == 0 || item.Summary.Length > MaxSummaryChars
            || (item.Clause is not null && (item.Clause.Length == 0 || item.Clause.Length > MaxLabelChars))
            || (item.Topic is not null && !TopicPattern.IsMatch(item.Topic)) || (item.Topic is not null && item.Topic.Length > MaxLabelChars))
        {
            throw new ArgumentException("A redline item is over the store's bounds.", nameof(item));
        }

        return System.Text.Json.JsonSerializer.Serialize(new ChangeContent(item.Clause, item.Topic, item.Summary), ContentJson);
    }

    /// <summary>Reads a change row's content; false (the row is ignored) when it is not what <see cref="SerializeChange"/> writes.</summary>
    internal static bool TryReadChange(string? content, string changeId, string rating, out StoredRedlineItem item)
    {
        item = new StoredRedlineItem(changeId, null, null, rating, string.Empty);
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        try
        {
            var read = System.Text.Json.JsonSerializer.Deserialize<ChangeContent>(content, ContentJson);
            if (read?.Summary is not { Length: > 0 } summary || summary.Length > MaxSummaryChars
                || (read.Topic is not null && !TopicPattern.IsMatch(read.Topic)))
            {
                return false;
            }

            item = new StoredRedlineItem(changeId, read.Clause, read.Topic, rating, summary);
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The closing row's JSON: <c>{"formatOnlyCount","formatOnly":[{"changeId","clause"}],"warnings":[code],"actionVersion","batches"}</c>, the list cut at
    /// <see cref="MaxFormatOnlyListed"/>. <c>warnings</c> are the reader's closed codes (<see cref="AgreementRedlineWarnings"/>); <c>actionVersion</c> and <c>batches</c> say which
    /// prompt wrote the summary and in how many calls (omitted when not set). Throws when a value is over the store's own bounds or a warning is not a code of the set.
    /// </summary>
    internal static string SerializeEnd(StoredRedlineSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentOutOfRangeException.ThrowIfNegative(summary.FormatOnlyCount);
        ArgumentNullException.ThrowIfNull(summary.FormatOnly);
        ArgumentNullException.ThrowIfNull(summary.Warnings);
        var listed = summary.FormatOnly.Take(MaxFormatOnlyListed).ToList();
        if (listed.Any(f => f is null || !ChangeIdPattern.IsMatch(f.ChangeId) || (f.Clause is not null && (f.Clause.Length == 0 || f.Clause.Length > MaxLabelChars))))
        {
            throw new ArgumentException("A format-only change is over the store's bounds.", nameof(summary));
        }

        if (summary.Warnings.Any(w => !AgreementRedlineWarnings.IsKnown(w))
            || (summary.ActionVersion is not null && !ActionVersionPattern.IsMatch(summary.ActionVersion))
            || summary.Batches < 0 || summary.Batches > MaxBatches)
        {
            throw new ArgumentException("A redline summary's warnings, action version or batch count is over the store's bounds.", nameof(summary));
        }

        return System.Text.Json.JsonSerializer.Serialize(
            new EndContent(
                Math.Max(summary.FormatOnlyCount, listed.Count), listed, AgreementRedlineWarnings.Distinct(summary.Warnings), summary.ActionVersion,
                summary.Batches > 0 ? summary.Batches : null),
            ContentJson);
    }

    /// <summary>
    /// Reads the closing row's content into a summary with no items (the change rows are the items); false (the row is ignored, so the summary is not committed) when it is
    /// not what <see cref="SerializeEnd"/> writes. The optional members are read leniently: a warning code outside the set reads as <c>other</c>, an action version or a batch
    /// count that is not well formed reads as not recorded.
    /// </summary>
    internal static bool TryReadEnd(string? content, out StoredRedlineSummary end)
    {
        end = new StoredRedlineSummary([], 0, []);
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        try
        {
            var read = System.Text.Json.JsonSerializer.Deserialize<EndContent>(content, ContentJson);
            if (read?.FormatOnly is null || read.FormatOnlyCount < read.FormatOnly.Count || read.FormatOnly.Count > MaxFormatOnlyListed
                || read.FormatOnly.Any(f => f is null || f.ChangeId is null || !ChangeIdPattern.IsMatch(f.ChangeId)))
            {
                return false;
            }

            end = new StoredRedlineSummary([], read.FormatOnlyCount, read.FormatOnly)
            {
                Warnings = AgreementRedlineWarnings.Distinct(read.Warnings ?? []),
                ActionVersion = read.ActionVersion is { } version && ActionVersionPattern.IsMatch(version) ? version : null,
                Batches = read.Batches is { } batches and > 0 and <= MaxBatches ? batches : 0,
            };
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private sealed record ChangeContent(string? Clause, string? Topic, string? Summary);

    private sealed record EndContent(
        int FormatOnlyCount, IReadOnlyList<StoredFormatOnlyChange> FormatOnly, IReadOnlyList<string>? Warnings = null, string? ActionVersion = null, int? Batches = null);

    /// <summary>The most model calls a summary can take: one per change at the very most.</summary>
    private const int MaxBatches = AgreementRedlineLimits.MaxSubstantiveChanges;

    private static readonly System.Text.Json.JsonSerializerOptions ContentJson = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // The change id the markup reader writes (c1, c2, ...), bounded; the rating and topic shapes the position rows use. \z so a trailing newline fails.
    private static readonly System.Text.RegularExpressions.Regex ChangeIdPattern = new(
        @"^c[1-9][0-9]{0,5}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    // The Action name and version (AGREEMENT-REDLINE-SUMMARY@v1), bounded.
    private static readonly System.Text.RegularExpressions.Regex ActionVersionPattern = new(
        @"^[A-Z][A-Z0-9-]{0,62}@v[1-9][0-9]{0,2}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    private static readonly System.Text.RegularExpressions.Regex RatingPattern = new(
        @"^[a-z][a-z_]{0,39}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    private static readonly System.Text.RegularExpressions.Regex TopicPattern = new(
        @"^[a-z]+\.[a-z0-9-]+\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking);
}

/// <summary>
/// Task 020: the name of the node-run row that records one position's outcome on a general contract review run:
/// <c>position:{topicId}@{outcome}</c>, for example <c>position:msa.term@deviates_edited</c>. A review run has no playbook, so no
/// playbook run read returns its node rows (<see cref="PlaybookRunRecordStore.GetOwnedRunAsync"/> refuses a run with no playbook); the
/// review read here is the only reader, and the one exclusion rule (<see cref="EngineNodeRunName.IsEngineRow"/>) hides these rows from a
/// playbook run's node view all the same, so a row written to a run that has a playbook can never show as one of its nodes. The id of each row derives from the run id and the topic (<see cref="RowId"/>; the outcome is not part of it),
/// so a repeated or a concurrent completion creates one row per topic and the first outcome stays. ADR-015: the name carries a topic id and an outcome code only.
/// </summary>
public static class PositionOutcomeRowName
{
    /// <summary>The prefix of every position-outcome row name.</summary>
    public const string Prefix = "position:";

    private const char OutcomeSeparator = '@';

    /// <summary>The longest row name (the store's <c>sprk_name</c> bound): a longer one is refused, never shortened.</summary>
    internal const int MaxNameLength = 200;

    /// <summary>
    /// The id of the row that records a topic's outcome on a run: a name-based id over the run and the topic ONLY (never the outcome), so a
    /// second create for the same topic fails on the primary key whatever outcome it carries, and the first outcome recorded is the one that stays.
    /// </summary>
    public static Guid RowId(Guid runId, string topicId)
    {
        if (topicId is null || !TopicPattern.IsMatch(topicId))
        {
            throw new ArgumentException("A position outcome row names a topic id.", nameof(topicId));
        }

        return EngineNodeRunName.RowId(runId, string.Concat(Prefix, topicId));
    }

    /// <summary>The row name for a topic and an outcome code. Anything that is not a topic id and a lower-case outcome code is an <see cref="ArgumentException"/>.</summary>
    public static string Build(string topicId, string outcome)
    {
        if (topicId is null || !TopicPattern.IsMatch(topicId) || outcome is null || !OutcomePattern.IsMatch(outcome)
            || Prefix.Length + topicId.Length + 1 + outcome.Length > MaxNameLength)
        {
            throw new ArgumentException("A position outcome row names a topic id and an outcome code.");
        }

        return string.Concat(Prefix, topicId, OutcomeSeparator.ToString(), outcome);
    }

    /// <summary>Reads a name written by <see cref="Build"/>; anything else is false.</summary>
    public static bool TryParse(string? name, out string topicId, out string outcome)
    {
        topicId = string.Empty;
        outcome = string.Empty;
        if (name is null || !name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var separator = name.LastIndexOf(OutcomeSeparator);
        if (separator <= Prefix.Length)
        {
            return false;
        }

        var topic = name[Prefix.Length..separator];
        var code = name[(separator + 1)..];
        if (!TopicPattern.IsMatch(topic) || !OutcomePattern.IsMatch(code))
        {
            return false;
        }

        topicId = topic;
        outcome = code;
        return true;
    }

    // The same shapes the agent-positions schema and the position-plan facade enforce (topic ids and outcome codes), with \z so a trailing newline fails.
    private static readonly System.Text.RegularExpressions.Regex TopicPattern = new(
        @"^[a-z]+\.[a-z0-9-]+\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    private static readonly System.Text.RegularExpressions.Regex OutcomePattern = new(
        @"^[a-z][a-z_]{0,39}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking);
}

/// <summary>
/// Task 012: a stored review run read back for its starter (<see cref="PlaybookRunRecordStore.GetOwnedReviewRunAsync"/>): identifiers,
/// the conversation hash and the start time only.
/// </summary>
public sealed record StoredReviewRun(
    Guid RunId,
    string? RouteCode,
    string? ReviewRef,
    string? ConversationHash,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt = null);

/// <summary>Task 014 part B: a review run's id and state (<see cref="PlaybookRunRecordStore.GetReviewRunHeaderAsync"/>).</summary>
public sealed record ReviewRunHeader(Guid RunId, PlaybookRunState State);

/// <summary>The closed result of <see cref="PlaybookRunRecordStore.CreateEngineDispatchRowAsync"/>.</summary>
public enum EngineDispatchRow
{
    /// <summary>The Running row was created by this call.</summary>
    Created,

    /// <summary>A Running row of this dispatch already exists: nothing was created.</summary>
    AlreadyRunning,

    /// <summary>The row of this dispatch is already Completed, Failed or Skipped: nothing was created; the attempt cannot be dispatched again.</summary>
    AlreadyEnded,
}

/// <summary>An engine-dispatch row's outcome and the closed code it was ended with (<see cref="PlaybookRunRecordStore.GetEngineRowStateAsync"/>).</summary>
public sealed record EngineRowState(PlaybookNodeRunOutcome Outcome, string? ErrorCode);

/// <summary>The closed result of <see cref="PlaybookRunRecordStore.CompleteEngineNodeRunAsync"/>.</summary>
public enum EngineNodeRunCompletion
{
    /// <summary>This call moved the dispatch row from Running to Completed or Failed.</summary>
    Completed,

    /// <summary>The row was already Completed, Failed or Skipped, or another completion won the race: nothing was written by this call.</summary>
    AlreadyTerminal,

    /// <summary>No dispatch row of this name exists on this run: this dispatch was never recorded.</summary>
    NotFound,

    /// <summary>The parent run is no longer Running: the row was marked Failed (never Completed) and the engine's result is not to be used.</summary>
    ParentNotRunning,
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
/// identifiers, state, timings and the stable error code only. An intake run has no Binding: <see cref="BindingId"/> is null.
/// </summary>
public sealed record StoredCodedRun(
    Guid RunId,
    Guid? BindingId,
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
                .Where(n => n.Outcome is PlaybookNodeRunOutcome.Completed or PlaybookNodeRunOutcome.Failed) // Skipped and Running are not detail rows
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
