using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>The result of creating a stage run (the BFF's <c>OnboardingStageRunCreator</c>): the row's id, and whether THIS call created it.</summary>
/// <param name="RunId">The <c>sprk_processingjob</c> row's id: the same for the same batch, stage and attempt.</param>
/// <param name="Created">False when the run already existed (a repeated start); nothing was written then.</param>
public readonly record struct ImportBatchStageRunStart(Guid RunId, bool Created);

/// <summary>A queued stage run as <see cref="ImportBatchStageRuns.FindQueuedAsync"/> read it.</summary>
/// <param name="RunId">The run's id: the job's <c>--correlation-id</c>.</param>
/// <param name="BatchId">The batch the run belongs to (the same one the caller asked for).</param>
/// <param name="Stage">The stage the run is for (<c>sprk_currentstage</c>).</param>
/// <param name="RowVersion">The row version the read saw: the condition of the adoption.</param>
public sealed record ImportBatchStageRun(Guid RunId, Guid BatchId, string Stage, string RowVersion);

/// <summary>
/// A run this execution adopted, with the person the BFF recorded on it. Only <see cref="ImportBatchStageRuns.ReadAdoptedAsync"/> builds
/// one, from the run's row: the constructor is internal and nothing can be set, so no caller can state a person of its own.
/// </summary>
public sealed record ImportBatchAdoptedRun
{
    internal ImportBatchAdoptedRun(Guid runId, Guid batchId, Guid? personId)
    {
        RunId = runId;
        BatchId = batchId;
        PersonId = personId;
    }

    /// <summary>The run's id: the job's <c>--correlation-id</c>.</summary>
    public Guid RunId { get; }

    /// <summary>The batch the run belongs to.</summary>
    public Guid BatchId { get; }

    /// <summary>The person who started the run (<c>sprk_createdbyperson</c>); null when the row gave none, empty or hidden from the reader.</summary>
    public Guid? PersonId { get; }
}

/// <summary>The last run of a stage of a batch, as <see cref="ImportBatchStageRuns.ReadLatestAsync"/> read it.</summary>
/// <param name="RunId">The run's id.</param>
/// <param name="Attempt">The run's attempt number, from 1.</param>
/// <param name="Status">The run's <c>sprk_status</c>: <see cref="ImportBatchStageRuns.StatusCompleted"/> and its siblings.</param>
public sealed record ImportBatchLastStageRun(Guid RunId, int Attempt, int Status);

/// <summary>
/// What <see cref="ImportBatchStageRuns.ReadLatestAsync"/> found. Three answers: no run (both null), the last run (<paramref name="Run"/>),
/// or unclear (<paramref name="Code"/>). A caller reads <paramref name="Code"/> first: unclear is not "no run".
/// </summary>
/// <param name="Run">The last run, or null.</param>
/// <param name="Code"><see cref="ImportBatchStageRuns.RunsUnclearCode"/> when the last run cannot be told, otherwise null.</param>
public sealed record ImportBatchStageRunHistory(ImportBatchLastStageRun? Run, string? Code);

/// <summary>A stage run of a batch that has not ended, as <see cref="ImportBatchStageRuns.ReadBatchRunsAsync"/> read it. A value the row did not
/// give is null.</summary>
public sealed record ImportBatchOpenRun(
    Guid RunId, Guid BatchId, string? Stage, int? Status, DateTime? CreatedOn, DateTime? StartedOn, string? RowVersion)
{
    /// <summary>When a baseline run last gave a sign of life (<see cref="ImportBatchStageRuns.HasNoProgress"/>); null for every other stage.</summary>
    public DateTime? LastSignOn { get; init; }
}

/// <summary>The runs of a batch (<see cref="ImportBatchStageRuns.ReadBatchRunsAsync"/>).</summary>
/// <param name="Code"><see cref="ImportBatchStageRuns.RunsUnclearCode"/> when they cannot be told; everything else is then empty.</param>
/// <param name="Count">How many runs the batch has, of every stage.</param>
/// <param name="Open">Each run that is not Completed or Failed, also one whose stage or status is not known.</param>
/// <param name="Latest">The last run of each stage of <see cref="ImportBatchStageStarts.Stages"/> that has one.</param>
public sealed record ImportBatchRuns(
    string? Code, int Count, IReadOnlyList<ImportBatchOpenRun> Open, IReadOnlyDictionary<string, ImportBatchLastStageRun> Latest)
{
    /// <summary>Whether the last extract, map or validate run is Failed. What stands on the batch is then older than the last try to replace it, so
    /// no approval or load passes over it.</summary>
    public bool EndsInAFailedRun =>
        EndsFailed(ImportBatchStageRuns.ExtractStage) || EndsFailed(ImportBatchStageRuns.MapStage) || EndsFailed(ImportBatchStageRuns.ValidateStage);

    /// <summary>Whether the last extract or map run is Failed. A match confirmation asks this one: a validation that found matches to confirm
    /// ends as Failed itself, and one that was closed left no pairs.</summary>
    public bool EndsInAFailedExtractOrMap => EndsFailed(ImportBatchStageRuns.ExtractStage) || EndsFailed(ImportBatchStageRuns.MapStage);

    private bool EndsFailed(string stage) => Latest.TryGetValue(stage, out var last) && last.Status == ImportBatchStageRuns.StatusFailed;

    /// <summary>Whether the batch may get one more run: with more runs than <see cref="ImportBatchStageRuns.MaxRunsPerStage"/> no read of them is
    /// clear any more, and nothing could change that.</summary>
    public bool MayAddRun => Code is null && Count < ImportBatchStageRuns.MaxRunsPerStage;
}

/// <summary>What closing a run whose start failed came to (<see cref="ImportBatchStageRuns.CloseUnstartedAsync"/>).</summary>
public enum ImportBatchRunClose
{
    /// <summary>The run is Failed and was never adopted: no execution can take it any more.</summary>
    Closed,

    /// <summary>An execution adopted the run: the start did work.</summary>
    Adopted,

    /// <summary>Neither is known.</summary>
    NotClosed,
}

/// <summary>How a stage run ended (<see cref="ImportBatchStageRuns.CompleteAsync"/>).</summary>
public enum ImportBatchStageRunOutcome
{
    /// <summary>The stage finished; <c>sprk_status</c> becomes Completed.</summary>
    Completed,

    /// <summary>The stage failed; <c>sprk_status</c> becomes Failed and the stable code is recorded.</summary>
    Failed,
}

/// <summary>The result of adopting or completing a stage run. Nothing was changed unless <see cref="Succeeded"/>.</summary>
/// <param name="Succeeded">True when the run was moved.</param>
/// <param name="Code">The stable code (ADR-019) when it was not: <see cref="ImportBatchStageRuns.NotQueuedCode"/> or <see cref="ImportBatchStageRuns.NotRunningCode"/>.</param>
/// <param name="Stage">The run's stage when it was moved; null otherwise.</param>
public readonly record struct ImportBatchStageRunResult(bool Succeeded, string? Code, string? Stage);

/// <summary>The pairs that a person may confirm now, as <see cref="ImportBatchStageRuns.ReadPairsFileAsync"/> read it.</summary>
/// <param name="MapRunId">The batch's last map run, which is finished.</param>
/// <param name="Sha256">The hash of the pairs file that the batch's last validation wrote.</param>
public sealed record ImportBatchPairsFile(Guid MapRunId, string Sha256);

/// <summary>
/// The JOB's side of an onboarding batch's stage runs: one <c>sprk_processingjob</c> row of job type 8 per batch, stage and attempt
/// (spec FR-02, ADR-017). The job finds its queued run, adopts it (Queued to Running) and completes it. There is no second run
/// table (task 011, project gotcha 1).
/// </summary>
/// <remarks>
/// <para><b>The job creates no run.</b> Only the BFF creates a run (<c>OnboardingStageRunCreator</c>, tasks 042, 045 and 062): it
/// resolves the run's owner team through the ownership resolver over the run's <c>sprk_importbatch</c> lookup and stamps the person who
/// asked. This class has no create and no method that takes an owner, and an ArchTest keeps the job's code from creating a run
/// (uac-r2, 2026-12-08). It shares only the run's identity rules (<see cref="RunIdFor"/>, <see cref="IdempotencyKeyFor"/>,
/// <see cref="ValidateRunKey"/>, <see cref="IsStageRunOf"/>) and column names with the BFF's creator.</para>
/// <para><b>Adoption.</b> <see cref="AdoptAsync"/> is ONE conditional update (<c>IfRowVersionMatches</c>) of Queued to Running. It
/// matches the run id (the job's <c>--correlation-id</c>), the batch id (<c>--batch</c>), the stage (<c>--stage</c>), the job type,
/// the Queued status, an empty start date and the row version the read saw, so two executions can never adopt one run: the second
/// reads Running, or loses the version race, and a run set back to Pending after it started is never adopted again. An unknown run,
/// another batch's or another stage's run, a run that is not Queued or already started, and a lost race all fail closed with
/// <see cref="NotQueuedCode"/>; nothing is created or changed.</para>
/// <para><b>No person.</b> Adoption and completion write the status, its dates and a failure code, never a person column: the job acts for
/// nobody (census <c>PersonLessWriters</c>). The person is the BFF's, stamped when the run was created.</para>
/// <para><b>Baseline.</b> The run of a baseline pass is the BFF's from begin to end (<see cref="ReadBaselineAsync"/> and its siblings).</para>
/// <para><b>Status.</b> Queued is <c>sprk_status</c> Pending (0) and Running is In progress (1), the processing-job choice the other job
/// types use; no new choice value is created.</para>
/// </remarks>
public partial class ImportBatchStageRuns
{
    /// <summary>The <c>sprk_processingjob.sprk_jobtype</c> option "Onboarding stage". Mirrors <c>ProcessingJobType.OnboardingStage</c> in the BFF; a test pins both.</summary>
    public const int JobType = 8;

    /// <summary>The longest correlation id the column holds (<c>sprk_correlationid</c>, text 36).</summary>
    public const int MaxCorrelationIdLength = 36;

    /// <summary>The longest failure code kept (a stable code, never a message).</summary>
    public const int MaxFailureCodeLength = 100;

    /// <summary>The stable code of a run that cannot be adopted: unknown, another batch's, not Queued, or lost to another adopter (ADR-019).</summary>
    public const string NotQueuedCode = "ONBOARDING_STAGE_RUN_NOT_QUEUED";

    /// <summary>The stable code of a run that cannot be completed: unknown, another batch's, not Running, or changed meanwhile (ADR-019).</summary>
    public const string NotRunningCode = "ONBOARDING_STAGE_RUN_NOT_RUNNING";

    /// <summary>The stable code of a stage whose last run cannot be told from its run rows (ADR-019).</summary>
    public const string RunsUnclearCode = "ONBOARDING_STAGE_RUNS_UNCLEAR";

    /// <summary>The last run of a stage that the call builds on is Failed (<see cref="ImportBatchRuns.EndsInAFailedRun"/>): that stage is started
    /// again first.</summary>
    public const string LastRunFailedCode = "ONBOARDING_LAST_STAGE_RUN_FAILED";

    /// <summary>The most runs that one read takes: of one stage (<see cref="ReadLatestAsync"/>), or of the whole batch
    /// (<see cref="ReadBatchRunsAsync"/>).</summary>
    public const int MaxRunsPerStage = 500;

    /// <summary><c>sprk_status</c> Pending (0): a Queued run.</summary>
    public const int StatusQueued = 0;

    /// <summary><c>sprk_status</c> In progress (1): a Running run.</summary>
    public const int StatusRunning = 1;

    /// <summary><c>sprk_status</c> Completed (2).</summary>
    public const int StatusCompleted = 2;

    /// <summary><c>sprk_status</c> Failed (3).</summary>
    public const int StatusFailed = 3;

    /// <summary>The run table.</summary>
    public const string RunEntity = "sprk_processingjob";

    /// <summary><c>sprk_jobtype</c>.</summary>
    public const string JobTypeColumn = "sprk_jobtype";

    /// <summary><c>sprk_status</c>.</summary>
    public const string StatusColumn = "sprk_status";

    /// <summary><c>sprk_importbatch</c>: the run's batch lookup, the ownership parent.</summary>
    public const string BatchColumn = "sprk_importbatch";

    /// <summary><c>sprk_name</c>.</summary>
    public const string NameColumn = "sprk_name";

    /// <summary><c>sprk_currentstage</c>.</summary>
    public const string StageColumn = "sprk_currentstage";

    /// <summary><c>sprk_idempotencykey</c> (text 64).</summary>
    public const string IdempotencyKeyColumn = "sprk_idempotencykey";

    /// <summary><c>sprk_correlationid</c>.</summary>
    public const string CorrelationColumn = "sprk_correlationid";

    /// <summary><c>sprk_initiatedby</c>: the person who started the run (written by the BFF at create, never by the job).</summary>
    public const string InitiatedByColumn = "sprk_initiatedby";

    /// <summary>
    /// The prefix of a batch signal claim's <c>sprk_idempotencykey</c> (<c>onb-sig:{batchId:N}:{signal}</c>, <see cref="ImportBatchSignalClaim"/>).
    /// A stage run's key is <c>onboarding-stage-{runId:N}</c>, so the prefix tells the two job type 8 rows apart.
    /// </summary>
    public const string SignalClaimKeyPrefix = "onb-sig:";

    /// <summary><c>sprk_result</c>: on a run of <see cref="ValidateStage"/>, the hash of the pairs file it wrote and, when it blocked, of its
    /// report; on a run of <see cref="BaselineStage"/>, its <see cref="ImportBatchBaselineProgress"/>.</summary>
    public const string ResultColumn = "sprk_result";

    /// <summary>The code of a run whose write to the batch was answered as lost, so nothing was started. The answer can follow a write that
    /// did land, so no reader takes the code as proof of what the batch holds.</summary>
    public const string BatchNotChangedCode = "ONBOARDING_STAGE_RUN_BATCH_NOT_CHANGED";

    /// <summary>The code of a validation that wrote its report, which blocks: the batch stays Staged.</summary>
    public const string ValidationBlockedCode = "ONBOARDING_VALIDATION_BLOCKED";

    /// <summary>The code of a run whose execution could not be started.</summary>
    public const string StartFailedCode = "ONBOARDING_STAGE_START_FAILED";

    /// <summary>The code of a run that no execution took in time.</summary>
    public const string NeverStartedCode = "ONBOARDING_STAGE_RUN_NEVER_STARTED";

    /// <summary>The code of a run whose execution ended without ending it.</summary>
    public const string ExecutionEndedCode = "ONBOARDING_STAGE_EXECUTION_ENDED";

    /// <summary>The code of a run whose execution is not to be found and can no longer be running.</summary>
    public const string ExecutionNotFoundCode = "ONBOARDING_STAGE_EXECUTION_NOT_FOUND";

    /// <summary>The stage that copies the source rows.</summary>
    public const string ExtractStage = "extract";

    /// <summary>The stage that describes the copied rows.</summary>
    public const string ProfileStage = "profile";

    /// <summary>The stage that maps the rows.</summary>
    public const string MapStage = "map";

    /// <summary>The stage that validates the mapped rows.</summary>
    public const string ValidateStage = "validate";

    /// <summary>The baseline pass. It is no stage of <see cref="ImportBatchStageStarts.Stages"/>: no start route takes it.</summary>
    public const string BaselineStage = "baseline";

    private const string PairsProperty = "pairs";
    private const string BlockedReportProperty = "blockedReport";
    private const string StartedColumn = "sprk_starteddate";
    private const string CreatedOnColumn = "createdon";
    private const string CompletedColumn = "sprk_completeddate";
    private const string ErrorCodeColumn = "sprk_errorcode";
    private const string RowVersionColumn = "versionnumber";

    /// <summary>The columns that say whether a row is a given batch, stage and attempt's run (the creator's duplicate check).</summary>
    public static readonly IReadOnlyList<string> IdentityColumns = [BatchColumn, JobTypeColumn, StageColumn, IdempotencyKeyColumn];

    private static readonly string[] ReadColumns = [BatchColumn, JobTypeColumn, StatusColumn, StageColumn, StartedColumn, RowVersionColumn];

    /// <summary>The same stage-name rule as the job's <c>--stage</c> argument.</summary>
    [GeneratedRegex("^[a-z][a-z0-9-]{0,39}$")]
    private static partial Regex StageNamePattern();

    private readonly IGenericEntityService _entities;
    private readonly TimeProvider _time;
    private readonly ILogger<ImportBatchStageRuns> _logger;

    /// <param name="entities">The Dataverse seam. It must model row versions: <see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>.</param>
    /// <param name="time">The clock the run's start and end dates are stamped from.</param>
    /// <param name="logger">Logs ids and stage names only.</param>
    public ImportBatchStageRuns(IGenericEntityService entities, TimeProvider time, ILogger<ImportBatchStageRuns> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The idempotency key of a stage run: batch + stage + attempt, folded into the run's id.</summary>
    public static string IdempotencyKeyFor(Guid batchId, string stage, int attempt) => $"onboarding-stage-{RunIdFor(batchId, stage, attempt):N}";

    /// <summary>The id of the run of <paramref name="stage"/>, <paramref name="attempt"/>, for <paramref name="batchId"/>: a name-based Guid (SHA-256, version 5 layout).</summary>
    public static Guid RunIdFor(Guid batchId, string stage, int attempt)
    {
        ValidateRunKey(batchId, stage, attempt);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"onboarding-stage|{batchId:N}|{stage}|{attempt}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // version 5 (name-based) in the Guid byte layout
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }

    /// <summary>Throws when <paramref name="batchId"/>, <paramref name="stage"/> or <paramref name="attempt"/> cannot name a stage run.</summary>
    public static void ValidateRunKey(Guid batchId, string stage, int attempt)
    {
        if (batchId == Guid.Empty)
        {
            throw new ArgumentException("A stage run belongs to a batch.", nameof(batchId));
        }

        if (string.IsNullOrEmpty(stage) || !StageNamePattern().IsMatch(stage))
        {
            throw new ArgumentException("A stage name is lowercase letters, digits and hyphens, starting with a letter, at most 40 characters.", nameof(stage));
        }

        if (attempt < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(attempt), "An attempt number starts at 1.");
        }
    }

    /// <summary>
    /// True when <paramref name="row"/> (read with <see cref="IdempotencyKeyColumn"/>) is a batch signal claim (<see cref="ImportBatchSignalClaim"/>),
    /// not a stage run. Both are <c>sprk_processingjob</c> rows of job type 8 for a batch; every reader that lists a batch's job type 8
    /// rows as stage runs must skip the claims.
    /// </summary>
    public static bool IsSignalClaim(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetAttributeValue<string>(IdempotencyKeyColumn)?.StartsWith(SignalClaimKeyPrefix, StringComparison.Ordinal) == true;
    }

    /// <summary>
    /// The query form of <see cref="IsSignalClaim"/>: a filter that keeps a row with no key or a key that does not start with
    /// <see cref="SignalClaimKeyPrefix"/>. Add it to a query's criteria (<c>query.Criteria.AddFilter(...)</c>); a row of unknown shape is
    /// kept, never dropped, so a fail-closed reader sees it.
    /// </summary>
    public static FilterExpression NotASignalClaimFilter()
    {
        var filter = new FilterExpression(LogicalOperator.Or);
        filter.AddCondition(IdempotencyKeyColumn, ConditionOperator.Null);
        filter.AddCondition(IdempotencyKeyColumn, ConditionOperator.DoesNotBeginWith, SignalClaimKeyPrefix);
        return filter;
    }

    /// <summary>True when <paramref name="row"/> (read with <see cref="IdentityColumns"/>) is the stage run of this batch, stage and attempt.</summary>
    public static bool IsStageRunOf(Entity row, Guid batchId, string stage, int attempt)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value == JobType
               && row.GetAttributeValue<EntityReference>(BatchColumn)?.Id == batchId
               && string.Equals(row.GetAttributeValue<string>(StageColumn), stage, StringComparison.Ordinal)
               && string.Equals(row.GetAttributeValue<string>(IdempotencyKeyColumn), IdempotencyKeyFor(batchId, stage, attempt), StringComparison.Ordinal);
    }

    /// <summary>
    /// The last run of <paramref name="stage"/> for <paramref name="batchId"/>: the one with the highest attempt number. A run's id names
    /// its attempt (<see cref="RunIdFor"/>), so each row of the batch and stage, signal claims left out, is matched to a number from 1 to
    /// the count of rows. Unclear (<see cref="RunsUnclearCode"/>): a row that fits none of these numbers (which a gap below the highest
    /// gives), more than <see cref="MaxRunsPerStage"/> rows, a page the server cut, or a last run without a status.
    /// </summary>
    public virtual async Task<ImportBatchStageRunHistory> ReadLatestAsync(Guid batchId, string stage, CancellationToken ct)
    {
        ValidateRunKey(batchId, stage, 1);

        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = new ColumnSet(StatusColumn, IdempotencyKeyColumn),
            TopCount = MaxRunsPerStage + 1, // one more, to notice an overflow
        };
        query.Criteria.AddCondition(BatchColumn, ConditionOperator.Equal, batchId);
        query.Criteria.AddCondition(JobTypeColumn, ConditionOperator.Equal, JobType);
        query.Criteria.AddCondition(StageColumn, ConditionOperator.Equal, stage);
        query.Criteria.AddFilter(NotASignalClaimFilter());

        var page = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var rows = page.Entities.Where(row => !IsSignalClaim(row)).ToList();
        if (page.MoreRecords || rows.Count > MaxRunsPerStage)
        {
            return Unclear();
        }

        if (rows.Count == 0)
        {
            return new ImportBatchStageRunHistory(null, null);
        }

        return LastOf(rows, batchId, stage) is { } last ? new ImportBatchStageRunHistory(last, null) : Unclear();

        ImportBatchStageRunHistory Unclear()
        {
            _logger.LogWarning("Stage runs of batch {BatchId}: the last run of stage {Stage} is unclear ({Rows} rows)", batchId, stage, page.Entities.Count);
            return new ImportBatchStageRunHistory(null, RunsUnclearCode);
        }
    }

    /// <summary>The run with the highest attempt number among all <paramref name="rows"/> of one stage; null when a row fits no attempt from 1 to
    /// their count, or the last one has no status.</summary>
    private static ImportBatchLastStageRun? LastOf(IReadOnlyCollection<Entity> rows, Guid batchId, string stage)
    {
        var attempts = Enumerable.Range(1, rows.Count).ToDictionary(attempt => RunIdFor(batchId, stage, attempt));
        Entity? last = null;
        foreach (var row in rows)
        {
            if (!attempts.Remove(row.Id, out var attempt))
            {
                return null;
            }

            if (attempt == rows.Count)
            {
                last = row;
            }
        }

        return last?.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value is { } status
            ? new ImportBatchLastStageRun(last.Id, rows.Count, status) : null;
    }

    /// <summary>
    /// Every run of the batch in one read, over all stages; signal claims are left out. Unclear (<see cref="RunsUnclearCode"/>): more than
    /// <see cref="MaxRunsPerStage"/> rows, a page the server cut, or a stage of <see cref="ImportBatchStageStarts.Stages"/> whose last run
    /// <see cref="ReadLatestAsync"/> could not tell. A read fault propagates.
    /// </summary>
    /// <remarks>Component justification (CLAUDE.md §11): Existing: <see cref="ReadLatestAsync"/>. Extension: it reads one stage and only its last
    /// run. Cost of doing nothing: a start would not see a run of another stage that is still open.</remarks>
    public virtual async Task<ImportBatchRuns> ReadBatchRunsAsync(Guid batchId, CancellationToken ct)
    {
        if (batchId == Guid.Empty)
        {
            throw new ArgumentException("A stage run belongs to a batch.", nameof(batchId));
        }

        var query = new QueryExpression(RunEntity)
        {
            ColumnSet = new ColumnSet(StatusColumn, IdempotencyKeyColumn, StageColumn, StartedColumn, CreatedOnColumn, ResultColumn, RowVersionColumn),
            TopCount = MaxRunsPerStage + 1, // one more, to notice an overflow
        };
        query.Criteria.AddCondition(BatchColumn, ConditionOperator.Equal, batchId);
        query.Criteria.AddCondition(JobTypeColumn, ConditionOperator.Equal, JobType);
        query.Criteria.AddFilter(NotASignalClaimFilter());

        var page = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var rows = page.Entities.Where(row => !IsSignalClaim(row)).ToList();
        var latest = new Dictionary<string, ImportBatchLastStageRun>(StringComparer.Ordinal);
        var isClear = !page.MoreRecords && rows.Count <= MaxRunsPerStage;
        foreach (var stage in isClear ? ImportBatchStageStarts.Stages : [])
        {
            var own = rows.Where(row => string.Equals(row.GetAttributeValue<string>(StageColumn), stage, StringComparison.Ordinal)).ToList();
            if (own.Count == 0)
            {
                continue;
            }

            if (LastOf(own, batchId, stage) is not { } last)
            {
                isClear = false;
                break;
            }

            latest[stage] = last;
        }

        if (!isClear)
        {
            _logger.LogWarning("Stage runs of batch {BatchId} are unclear ({Rows} rows)", batchId, page.Entities.Count);
            return new ImportBatchRuns(RunsUnclearCode, 0, [], new Dictionary<string, ImportBatchLastStageRun>());
        }

        var open = rows
            .Where(row => row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value is not (StatusCompleted or StatusFailed))
            .Select(row => new ImportBatchOpenRun(
                row.Id, batchId, row.GetAttributeValue<string>(StageColumn), row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value,
                row.GetAttributeValue<DateTime?>(CreatedOnColumn), row.GetAttributeValue<DateTime?>(StartedColumn), RowVersionOf(row))
            { LastSignOn = LastSignOf(row) })
            .ToList();
        return new ImportBatchRuns(null, rows.Count, open, latest);
    }

    /// <summary>
    /// Closes an open run as Failed with <paramref name="failureCode"/>, conditioned on the row version <paramref name="run"/> was read with:
    /// one that showed it Queued and not started, or Running. An execution adopts a run only while it is Queued, so a run that was closed while
    /// Queued never starts work. That a Running one has no execution left is for the caller to know.
    /// </summary>
    /// <returns>False, and nothing is changed, for a run of a stage that <see cref="ImportBatchStageStarts.Stages"/> does not name, for every
    /// other state, and when the row changed since it was read. A run of <see cref="BaselineStage"/> is closed only when
    /// <see cref="HasNoProgress"/> says so, and with <see cref="BaselineNoProgressCode"/>.</returns>
    /// <remarks>
    /// <para>The onboarding job never calls it. Enforced by: <c>StageStartCallerGuardTests</c>.</para>
    /// <para>Component justification (CLAUDE.md §11): Existing: <see cref="CompleteAsync"/>. Extension: it is the job's, for a run it adopted
    /// itself; it reads the row anew and so would close a run that changed after the caller judged it. Cost of doing nothing: a run whose
    /// execution is gone blocks its batch for good.</para>
    /// </remarks>
    public virtual async Task<bool> CloseOpenAsync(ImportBatchOpenRun run, string failureCode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ValidateFailureCode(failureCode);
        var isItsStageClosable = string.Equals(run.Stage, BaselineStage, StringComparison.Ordinal)
            ? failureCode == BaselineNoProgressCode && HasNoProgress(run, _time.GetUtcNow().UtcDateTime)
            : run.Stage is not null && ImportBatchStageStarts.Stages.Contains(run.Stage, StringComparer.Ordinal);
        if (!isItsStageClosable
            || !(run is { Status: StatusQueued, StartedOn: null } or { Status: StatusRunning })
            || string.IsNullOrWhiteSpace(run.RowVersion))
        {
            _logger.LogWarning("Stage run {RunId} of batch {BatchId} was not closed: its state does not allow it", run.RunId, run.BatchId);
            return false;
        }

        return await TryCloseAsync(run.RunId, run.BatchId, run.RowVersion, failureCode, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Closes a run that was created for a start that did not happen, unless an execution has adopted it meanwhile. It reads the row, and reads
    /// it once more when the write is lost: a run found Failed without a start is closed, whoever closed it. A fault propagates.
    /// </summary>
    /// <remarks>Only the request that created the run may call it: a request that was given a run that was there already owns nothing to close,
    /// because another request may be starting it. The onboarding job never calls it. Enforced by: <c>StageStartCallerGuardTests</c>.</remarks>
    public virtual async Task<ImportBatchRunClose> CloseUnstartedAsync(Guid runId, Guid batchId, string failureCode, CancellationToken ct)
    {
        ValidateFailureCode(failureCode);
        for (var read = 1; read <= 2; read++)
        {
            var row = runId == Guid.Empty || batchId == Guid.Empty ? null : await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (row is null
                || row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != JobType
                || row.GetAttributeValue<EntityReference>(BatchColumn)?.Id != batchId)
            {
                return ImportBatchRunClose.NotClosed;
            }

            var wasStarted = row.GetAttributeValue<DateTime?>(StartedColumn) is not null;
            switch (row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value)
            {
                case StatusRunning or StatusCompleted:
                case StatusFailed when wasStarted:
                    return ImportBatchRunClose.Adopted;
                case StatusFailed:
                    return ImportBatchRunClose.Closed;
                case StatusQueued when !wasStarted && RowVersionOf(row) is { Length: > 0 } rowVersion:
                    if (await TryCloseAsync(runId, batchId, rowVersion, failureCode, ct).ConfigureAwait(false))
                    {
                        return ImportBatchRunClose.Closed;
                    }

                    break;
                default:
                    return ImportBatchRunClose.NotClosed;
            }
        }

        return ImportBatchRunClose.NotClosed;
    }

    private static void ValidateFailureCode(string? failureCode)
    {
        if (string.IsNullOrWhiteSpace(failureCode) || failureCode.Length > MaxFailureCodeLength)
        {
            throw new ArgumentException($"A failed stage needs a stable failure code of 1 to {MaxFailureCodeLength} characters.", nameof(failureCode));
        }
    }

    private async Task<bool> TryCloseAsync(Guid runId, Guid batchId, string rowVersion, string failureCode, CancellationToken ct)
    {
        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [StatusColumn] = new OptionSetValue(StatusFailed),
            [CompletedColumn] = _time.GetUtcNow().UtcDateTime,
            [ErrorCodeColumn] = failureCode,
        };
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, rowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogInformation("Stage run {RunId} of batch {BatchId} was not closed: it changed since it was read", runId, batchId);
            return false;
        }

        _logger.LogInformation("Stage run {RunId} of batch {BatchId}: closed ({FailureCode})", runId, batchId, failureCode);
        return true;
    }

    /// <summary>
    /// The Queued run <paramref name="runId"/> of <paramref name="batchId"/> for <paramref name="stage"/>, or null: the run does not
    /// exist, is not an onboarding stage run, belongs to another batch, is for another stage, is not Queued, has already started
    /// (<c>sprk_starteddate</c> set: a run set back to Pending is never adopted again), or the read carried no row version. Any other
    /// read fault propagates (the job then exits without running anything).
    /// </summary>
    public virtual async Task<ImportBatchStageRun?> FindQueuedAsync(Guid runId, Guid batchId, string stage, CancellationToken ct)
    {
        if (runId == Guid.Empty || batchId == Guid.Empty || string.IsNullOrEmpty(stage) || !StageNamePattern().IsMatch(stage))
        {
            return null;
        }

        var row = await ReadRunAsync(runId, ct).ConfigureAwait(false);
        if (row is null
            || row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != JobType
            || row.GetAttributeValue<EntityReference>(BatchColumn)?.Id != batchId
            || !string.Equals(row.GetAttributeValue<string>(StageColumn), stage, StringComparison.Ordinal)
            || row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value != StatusQueued
            || row.GetAttributeValue<DateTime?>(StartedColumn) is not null
            || RowVersionOf(row) is not { Length: > 0 } rowVersion)
        {
            return null;
        }

        return new ImportBatchStageRun(runId, batchId, stage, rowVersion);
    }

    /// <summary>
    /// Adopts the run: ONE update, conditioned on the row version the read saw, that moves it Queued to Running and stamps its start.
    /// Fails closed with <see cref="NotQueuedCode"/> when <paramref name="runId"/> is unknown, belongs to another batch, is for another
    /// stage than <paramref name="stage"/>, is not Queued (another execution has it, or it already ran), has already started, or
    /// changed between the read and the update. Nothing is created or changed then.
    /// </summary>
    /// <param name="runId">The run: the job's <c>--correlation-id</c>.</param>
    /// <param name="batchId">The batch: the job's <c>--batch</c>.</param>
    /// <param name="stage">The stage: the job's <c>--stage</c>; it must equal the run's <c>sprk_currentstage</c>.</param>
    /// <param name="ct">Cancellation.</param>
    public virtual async Task<ImportBatchStageRunResult> AdoptAsync(Guid runId, Guid batchId, string stage, CancellationToken ct)
    {
        var run = await FindQueuedAsync(runId, batchId, stage, ct).ConfigureAwait(false);
        if (run is null)
        {
            _logger.LogWarning("Stage run {RunId} of batch {BatchId} was not adopted: no such Queued, unstarted run for this stage", runId, batchId);
            return new ImportBatchStageRunResult(false, NotQueuedCode, null);
        }

        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [StatusColumn] = new OptionSetValue(StatusRunning),
            [StartedColumn] = _time.GetUtcNow().UtcDateTime,
        };

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogWarning("Stage run {RunId} of batch {BatchId} was not adopted: another execution changed it first", runId, batchId);
            return new ImportBatchStageRunResult(false, NotQueuedCode, null);
        }

        _logger.LogInformation("Stage run {RunId} of batch {BatchId}: stage {Stage} adopted", runId, batchId, run.Stage);
        return new ImportBatchStageRunResult(true, null, run.Stage);
    }

    /// <summary>
    /// Ends the run this execution adopted: moves it Running to Completed, or to Failed with the stable <paramref name="failureCode"/>,
    /// conditioned on the row version it reads. Fails closed with <see cref="NotRunningCode"/> when the run is unknown, belongs to
    /// another batch, is not Running or changed between the read and the update; nothing is changed then.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="batchId">The batch.</param>
    /// <param name="outcome">How the stage ended.</param>
    /// <param name="failureCode">The stable code (1 to 100 characters) of a failed stage; required for <see cref="ImportBatchStageRunOutcome.Failed"/>, refused otherwise.</param>
    /// <param name="ct">Cancellation.</param>
    public virtual async Task<ImportBatchStageRunResult> CompleteAsync(
        Guid runId, Guid batchId, ImportBatchStageRunOutcome outcome, string? failureCode, CancellationToken ct)
    {
        if (!Enum.IsDefined(outcome))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome), "Not a stage run outcome.");
        }

        if (outcome == ImportBatchStageRunOutcome.Failed)
        {
            ValidateFailureCode(failureCode);
        }
        else if (failureCode is not null)
        {
            throw new ArgumentException("A failure code goes only with a failed stage.", nameof(failureCode));
        }

        var row = runId == Guid.Empty || batchId == Guid.Empty ? null : await ReadRunAsync(runId, ct).ConfigureAwait(false);
        if (row is null
            || row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != JobType
            || row.GetAttributeValue<EntityReference>(BatchColumn)?.Id != batchId
            || row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value != StatusRunning
            || RowVersionOf(row) is not { Length: > 0 } rowVersion)
        {
            _logger.LogWarning("Stage run {RunId} of batch {BatchId} was not completed: no such Running run", runId, batchId);
            return new ImportBatchStageRunResult(false, NotRunningCode, null);
        }

        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [StatusColumn] = new OptionSetValue(outcome == ImportBatchStageRunOutcome.Completed ? StatusCompleted : StatusFailed),
            [CompletedColumn] = _time.GetUtcNow().UtcDateTime,
        };
        if (outcome == ImportBatchStageRunOutcome.Failed)
        {
            write[ErrorCodeColumn] = failureCode!;
        }

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, rowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogWarning("Stage run {RunId} of batch {BatchId} was not completed: it changed since it was read", runId, batchId);
            return new ImportBatchStageRunResult(false, NotRunningCode, null);
        }

        var stage = row.GetAttributeValue<string>(StageColumn);
        _logger.LogInformation("Stage run {RunId} of batch {BatchId}: stage {Stage} {Outcome}", runId, batchId, stage, outcome);
        return new ImportBatchStageRunResult(true, null, stage);
    }

    /// <summary>
    /// Notes on the running validation the hash of the pairs file it wrote, conditioned on the row version it reads. The BFF takes the hash from
    /// here, so that what a person is shown is what the batch's last validation wrote. Fails closed with <see cref="NotRunningCode"/>, as
    /// <see cref="CompleteAsync"/> does.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="sha256"/> is no hash.</exception>
    public virtual Task<ImportBatchStageRunResult> NotePairsFileAsync(Guid runId, Guid batchId, string sha256, CancellationToken ct) =>
        NoteAsync(runId, batchId, PairsProperty, sha256, ct);

    /// <summary>
    /// Notes on the running validation the hash of its report, which blocks. The batch holds the hash of a report that does not, and only of
    /// that. The note is for showing the report to a person: no approval reads it (ArchTest). Beside <see cref="NotePairsFileAsync"/>, whose
    /// conditions it has; each keeps the other's note.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="sha256"/> is no hash.</exception>
    public virtual Task<ImportBatchStageRunResult> NoteBlockedReportAsync(Guid runId, Guid batchId, string sha256, CancellationToken ct) =>
        NoteAsync(runId, batchId, BlockedReportProperty, sha256, ct);

    private async Task<ImportBatchStageRunResult> NoteAsync(Guid runId, Guid batchId, string property, string sha256, CancellationToken ct)
    {
        if (!MatchPairs.IsHash(sha256))
        {
            throw new ArgumentException("A hash is 64 lower-case hex characters.", nameof(sha256));
        }

        var row = runId == Guid.Empty || batchId == Guid.Empty ? null : await ReadRunAsync(runId, ct, [.. ReadColumns, ResultColumn]).ConfigureAwait(false);
        if (row is null
            || row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != JobType
            || row.GetAttributeValue<EntityReference>(BatchColumn)?.Id != batchId
            || !string.Equals(row.GetAttributeValue<string>(StageColumn), ValidateStage, StringComparison.Ordinal)
            || row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value != StatusRunning
            || RowVersionOf(row) is not { Length: > 0 } rowVersion)
        {
            _logger.LogWarning("Stage run {RunId} of batch {BatchId}: no such running validation; its {Note} hash was not noted", runId, batchId, property);
            return new ImportBatchStageRunResult(false, NotRunningCode, null);
        }

        var notes = new SortedDictionary<string, string>(StringComparer.Ordinal) { [property] = sha256 };
        foreach (var other in new[] { PairsProperty, BlockedReportProperty }.Where(other => other != property))
        {
            if (NotedOn(row, other) is { } kept)
            {
                notes[other] = kept;
            }
        }

        var write = new Dictionary<string, object>(StringComparer.Ordinal) { [ResultColumn] = JsonSerializer.Serialize(notes) };
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, rowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogWarning("Stage run {RunId} of batch {BatchId}: it changed since it was read; its {Note} hash was not noted", runId, batchId, property);
            return new ImportBatchStageRunResult(false, NotRunningCode, null);
        }

        return new ImportBatchStageRunResult(true, null, ValidateStage);
    }

    /// <summary>
    /// The pairs file of the batch's last validation, with the batch's last map run; or null: a run is unclear, the last map run is not
    /// completed, the last validation has not ended, or it noted no file. That the file is about this map run is for the reader of the file to
    /// compare. A read fault propagates.
    /// </summary>
    public virtual async Task<ImportBatchPairsFile?> ReadPairsFileAsync(Guid batchId, CancellationToken ct)
    {
        if (await ReadLatestAsync(batchId, MapStage, ct).ConfigureAwait(false) is not { Code: null, Run: { Status: StatusCompleted } map }
            || await ReadLatestAsync(batchId, ValidateStage, ct).ConfigureAwait(false)
                is not { Code: null, Run: { Status: StatusCompleted or StatusFailed } validation }
            || await ReadRunAsync(validation.RunId, ct, [ResultColumn]).ConfigureAwait(false) is not { } row)
        {
            return null;
        }

        return NotedOn(row, PairsProperty) is { } pairs ? new ImportBatchPairsFile(map.RunId, pairs) : null;
    }

    /// <summary>
    /// The hash of the report that the validation <paramref name="runId"/> noted, or null: it is no Failed validation of the batch with
    /// <see cref="ValidationBlockedCode"/>, or it noted none. That it is the batch's last one is for the caller to know. A read fault
    /// propagates.
    /// </summary>
    public virtual async Task<string?> ReadBlockedReportHashAsync(Guid runId, Guid batchId, CancellationToken ct) =>
        await ReadRunAsync(runId, ct, [.. ReadColumns, ErrorCodeColumn, ResultColumn]).ConfigureAwait(false) is { } row
        && row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value == JobType
        && row.GetAttributeValue<EntityReference>(BatchColumn)?.Id == batchId
        && string.Equals(row.GetAttributeValue<string>(StageColumn), ValidateStage, StringComparison.Ordinal)
        && row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value == StatusFailed
        && string.Equals(row.GetAttributeValue<string>(ErrorCodeColumn), ValidationBlockedCode, StringComparison.Ordinal)
            ? NotedOn(row, BlockedReportProperty) : null;

    /// <summary>The hash that a run's row notes under <paramref name="property"/>, or null.</summary>
    private static string? NotedOn(Entity row, string property)
    {
        try
        {
            using var result = JsonDocument.Parse(row.GetAttributeValue<string>(ResultColumn) ?? "null");
            return result.RootElement.ValueKind == JsonValueKind.Object
                && result.RootElement.TryGetProperty(property, out var hash) && hash.ValueKind == JsonValueKind.String
                && MatchPairs.IsHash(hash.GetString()) ? hash.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The run this execution adopted, with the person it records, for a stage that must know who started it. Null when the run is
    /// unknown, is not an onboarding stage run, belongs to another batch, is for another stage or is not Running. A run without a
    /// readable person is returned with none; whoever needs the person refuses then.
    /// </summary>
    /// <remarks>Component justification (CLAUDE.md §11): Existing: <see cref="FindQueuedAsync"/>. Extension: it answers for a Queued run
    /// and is every stage's; only a stage that compares the person should read it. Cost of doing nothing: the
    /// extract could not tell whether the batch's stager is the person who started its run.</remarks>
    public virtual async Task<ImportBatchAdoptedRun?> ReadAdoptedAsync(Guid runId, Guid batchId, string stage, CancellationToken ct)
    {
        var row = runId == Guid.Empty || batchId == Guid.Empty
            ? null
            : await ReadRunAsync(runId, ct, [.. ReadColumns, RecordCreatorPersonColumn.LogicalName]).ConfigureAwait(false);
        return row is not null
            && row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value == JobType
            && row.GetAttributeValue<EntityReference>(BatchColumn)?.Id == batchId
            && string.Equals(row.GetAttributeValue<string>(StageColumn), stage, StringComparison.Ordinal)
            && row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value == StatusRunning
                ? new ImportBatchAdoptedRun(runId, batchId, ImportBatchStore.PersonIn(row, RecordCreatorPersonColumn.LogicalName))
                : null;
    }

    /// <summary>The row, or null when it does not exist (Dataverse's ObjectDoesNotExist fault); any other fault propagates.</summary>
    private async Task<Entity?> ReadRunAsync(Guid runId, CancellationToken ct, string[]? columns = null)
    {
        try
        {
            return await _entities.RetrieveAsync(RunEntity, runId, columns ?? ReadColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ImportBatchStore.IsRecordNotFound(ex))
        {
            return null;
        }
    }

    private static string? RowVersionOf(Entity row) =>
        row.RowVersion ?? (row.Contains(RowVersionColumn) ? Convert.ToString(row[RowVersionColumn], System.Globalization.CultureInfo.InvariantCulture) : null);
}
