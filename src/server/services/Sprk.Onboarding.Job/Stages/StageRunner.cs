using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Onboarding.Job.Stages;

/// <summary>
/// What every stage with a run does around its work (task 031): it adopts the run <c>--correlation-id</c> names, and ends that run,
/// whatever happens. A stage hands in its work and is told its run's id.
/// </summary>
/// <remarks>
/// Without an adopted run the work does not start. After adoption the run ends as Completed or as Failed with a stable code. It is ended
/// with a token of its own, limited by <see cref="CompletionLimit"/>, so that a host stop or a stage time-out still records it.
/// Between the two it asks whether the job's own user holds the rollback role (task 042, <see cref="RollbackRole"/>): the BFF asked before the
/// start, and the role can have been given since. The rollback stage does not run through here.
/// </remarks>
public sealed class StageRunner(
    JobInvocation invocation, ImportBatchStageRuns runs, IGenericEntityService dataverse, TimeProvider time, ILogger<StageRunner> logger)
{
    /// <summary>The time to end a run. It is shorter than the 30 seconds a container has after a stop.</summary>
    public static readonly TimeSpan CompletionLimit = TimeSpan.FromSeconds(20);

    /// <summary>Runs <paramref name="work"/> under the adopted run of <paramref name="stage"/>.</summary>
    /// <exception cref="StageRefusedException">There is no run to adopt, the work refused, or the run could not be completed.</exception>
    public async Task RunAsync(string stage, Guid batchId, Func<Guid, CancellationToken, Task> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (!Guid.TryParse(invocation.CorrelationId, out var runId) || runId == Guid.Empty)
        {
            throw new StageRefusedException(ImportBatchStageRuns.NotQueuedCode);
        }

        // A fault here ends no run: another execution may be the one that has it.
        var adopted = await runs.AdoptAsync(runId, batchId, stage, ct).ConfigureAwait(false);
        if (!adopted.Succeeded)
        {
            throw new StageRefusedException(adopted.Code ?? ImportBatchStageRuns.NotQueuedCode);
        }

        try
        {
            if (await IsRollbackRoleHeldAsync(ct).ConfigureAwait(false))
            {
                throw new StageRefusedException(RollbackRole.HeldCode);
            }

            await work(runId, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await EndAsFailedAsync(runId, batchId, CodeOf(ex, ct)).ConfigureAwait(false);
            throw;
        }

        var completed = await EndAsync(runId, batchId, ImportBatchStageRunOutcome.Completed, null).ConfigureAwait(false);
        if (!completed.Succeeded)
        {
            throw new StageRefusedException(completed.Code ?? ImportBatchStageRuns.NotRunningCode);
        }
    }

    /// <summary>True also when it cannot be told.</summary>
    private async Task<bool> IsRollbackRoleHeldAsync(CancellationToken ct)
    {
        try
        {
            return await new SdkColumnReadPermissionSource(dataverse).ReadOwnUserIdAsync(ct).ConfigureAwait(false) is not { } user
                || await RollbackRole.IsHeldAsync(dataverse, user, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("The roles of the job's own user could not be read. ExceptionType={ExceptionType}", ex.GetType().Name);
            return true;
        }
    }

    private static string CodeOf(Exception ex, CancellationToken ct) => ex switch
    {
        StageRefusedException refused => refused.Code,
        OperationCanceledException when ct.IsCancellationRequested => StageCodes.Cancelled,
        _ => StageCodes.Failed,
    };

    /// <summary>Records the failure. A fault while doing so is logged and does not hide why the stage failed.</summary>
    private async Task EndAsFailedAsync(Guid runId, Guid batchId, string code)
    {
        try
        {
            var ended = await EndAsync(runId, batchId, ImportBatchStageRunOutcome.Failed, code).ConfigureAwait(false);
            if (!ended.Succeeded)
            {
                logger.LogError("Stage run not ended. RunId={RunId} BatchId={BatchId} FailureCode={FailureCode} Code={Code}", runId, batchId, code, ended.Code);
            }
        }
        catch (Exception ex)
        {
            logger.LogError("Stage run not ended. RunId={RunId} BatchId={BatchId} FailureCode={FailureCode} ExceptionType={ExceptionType}",
                runId, batchId, code, ex.GetType().Name);
        }
    }

    private async Task<ImportBatchStageRunResult> EndAsync(Guid runId, Guid batchId, ImportBatchStageRunOutcome outcome, string? code)
    {
        using var limit = new CancellationTokenSource(CompletionLimit, time);
        return await runs.CompleteAsync(runId, batchId, outcome, code, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
    }
}
