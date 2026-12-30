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

    /// <summary>The most runs of one stage of one batch that <see cref="ReadLatestAsync"/> reads.</summary>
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

    /// <summary><c>sprk_result</c>: on a run of <see cref="ValidateStage"/>, the hash of the pairs file it wrote.</summary>
    public const string ResultColumn = "sprk_result";

    /// <summary>The stage that maps the rows.</summary>
    public const string MapStage = "map";

    /// <summary>The stage that validates the mapped rows.</summary>
    public const string ValidateStage = "validate";

    private const string PairsProperty = "pairs";
    private const string StartedColumn = "sprk_starteddate";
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

        var attempts = Enumerable.Range(1, rows.Count).ToDictionary(attempt => RunIdFor(batchId, stage, attempt));
        Entity? last = null;
        foreach (var row in rows)
        {
            if (!attempts.Remove(row.Id, out var attempt))
            {
                return Unclear();
            }

            if (attempt == rows.Count)
            {
                last = row;
            }
        }

        return last?.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value is { } status
            ? new ImportBatchStageRunHistory(new ImportBatchLastStageRun(last.Id, rows.Count, status), null)
            : Unclear();

        ImportBatchStageRunHistory Unclear()
        {
            _logger.LogWarning("Stage runs of batch {BatchId}: the last run of stage {Stage} is unclear ({Rows} rows)", batchId, stage, page.Entities.Count);
            return new ImportBatchStageRunHistory(null, RunsUnclearCode);
        }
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
            if (string.IsNullOrWhiteSpace(failureCode) || failureCode.Length > MaxFailureCodeLength)
            {
                throw new ArgumentException($"A failed stage needs a stable failure code of 1 to {MaxFailureCodeLength} characters.", nameof(failureCode));
            }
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
    public virtual async Task<ImportBatchStageRunResult> NotePairsFileAsync(Guid runId, Guid batchId, string sha256, CancellationToken ct)
    {
        if (!MatchPairs.IsHash(sha256))
        {
            throw new ArgumentException("A hash is 64 lower-case hex characters.", nameof(sha256));
        }

        var row = runId == Guid.Empty || batchId == Guid.Empty ? null : await ReadRunAsync(runId, ct).ConfigureAwait(false);
        if (row is null
            || row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != JobType
            || row.GetAttributeValue<EntityReference>(BatchColumn)?.Id != batchId
            || !string.Equals(row.GetAttributeValue<string>(StageColumn), ValidateStage, StringComparison.Ordinal)
            || row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value != StatusRunning
            || RowVersionOf(row) is not { Length: > 0 } rowVersion)
        {
            _logger.LogWarning("Stage run {RunId} of batch {BatchId}: no such running validation; its pairs file was not noted", runId, batchId);
            return new ImportBatchStageRunResult(false, NotRunningCode, null);
        }

        var write = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [ResultColumn] = JsonSerializer.Serialize(new Dictionary<string, string> { [PairsProperty] = sha256 }),
        };
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, rowVersion, write, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogWarning("Stage run {RunId} of batch {BatchId}: it changed since it was read; its pairs file was not noted", runId, batchId);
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

        try
        {
            using var result = JsonDocument.Parse(row.GetAttributeValue<string>(ResultColumn) ?? "null");
            return result.RootElement.ValueKind == JsonValueKind.Object
                && result.RootElement.TryGetProperty(PairsProperty, out var pairs) && pairs.ValueKind == JsonValueKind.String
                && MatchPairs.IsHash(pairs.GetString())
                ? new ImportBatchPairsFile(map.RunId, pairs.GetString()!) : null;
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
