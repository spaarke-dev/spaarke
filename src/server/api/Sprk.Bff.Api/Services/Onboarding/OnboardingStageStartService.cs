using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>What a request to start a stage came to (<see cref="OnboardingStageStartService.StartAsync"/>).</summary>
public enum OnboardingStageStartOutcome
{
    /// <summary>The run is recorded and its start was accepted, or may have been (<see cref="OnboardingStageStartResult.IsConfirmed"/>).</summary>
    Accepted,

    /// <summary>No stage of this name is started here.</summary>
    UnknownStage,

    /// <summary>No job is configured.</summary>
    NotConfigured,

    /// <summary>The migration user holds the rollback role, or that is not known.</summary>
    RollbackRoleHeld,

    /// <summary>There is no such batch.</summary>
    NotFound,

    /// <summary>The batch's status does not allow the stage.</summary>
    WrongState,

    /// <summary>The batch is Approved and the request does not say that the approval may be lost.</summary>
    ApprovalWouldBeVoided,

    /// <summary>The runs of the batch cannot be told, or it has as many as can be judged.</summary>
    RunsUnclear,

    /// <summary>A run of the batch is open, or the run of this start was there already.</summary>
    AlreadyRunning,

    /// <summary>No team resolves that would own the run.</summary>
    OwnerUnresolved,

    /// <summary>The batch's row changed since it was read.</summary>
    Changed,

    /// <summary>The start was not answered as accepted, and its run is closed. It does not say that nothing was started.</summary>
    StartFailed,

    /// <summary>Something the start needs could not be read or written.</summary>
    Unavailable,
}

/// <summary>The result of <see cref="OnboardingStageStartService.StartAsync"/>.</summary>
/// <param name="Outcome">What it came to.</param>
/// <param name="RunId">The run, once this request created one.</param>
/// <param name="ExecutionName">The execution's name in Azure, when it is known.</param>
/// <param name="IsConfirmed">For <see cref="OnboardingStageStartOutcome.Accepted"/>: whether the start is known to have worked.</param>
public sealed record OnboardingStageStartResult(
    OnboardingStageStartOutcome Outcome, Guid? RunId = null, string? ExecutionName = null, bool IsConfirmed = false);

/// <summary>The person who starts a stage: the caller the route's filter granted, and no one else.</summary>
internal sealed class OnboardingStageStarter : IImportBatchStageStarter
{
    /// <exception cref="ArgumentException">The decision grants nothing, or names nobody.</exception>
    public OnboardingStageStarter(OnboardingCapabilityDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        SystemUserId = decision is { IsGranted: true, SystemUserId: { } person } && person != Guid.Empty
            ? person : throw new ArgumentException("Only an authorized caller starts a stage.", nameof(decision));
    }

    /// <inheritdoc />
    public Guid SystemUserId { get; }
}

/// <summary>
/// Starts a stage of an import batch for a person (spaarke-data-onboarding-r1 task 042; <c>notes/042-stage-start.md</c>): it settles what is
/// open, records the run and the person, and starts the onboarding job once.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> The batch is read before its runs, the run is created before the batch is written, and both stand before the job is
/// started. Of two requests at once, the one whose batch write is lost closes its own run and starts nothing.</para>
/// <para><b>The run is this request's.</b> Only the request that created a run starts or closes it. One that finds the run there owns nothing:
/// it writes, closes and starts nothing.</para>
/// <para><b>After the run is created</b> the request's own cancellation no longer counts: every run ends as started or closed, or is left for the
/// next start to settle (<see cref="NeverStartedAfter"/>).</para>
/// <para>Component justification (CLAUDE.md §11): Existing: <see cref="OnboardingBatchCreateService"/>. Extension: it creates batches and writes
/// their settings, and starts nothing. Cost of doing nothing: no stage can be started in a way that records who started it.</para>
/// </remarks>
public sealed class OnboardingStageStartService(
    ImportBatchStore batches,
    ImportBatchStageRuns runs,
    OnboardingStageRunCreator creator,
    OnboardingJobStarter job,
    IGenericEntityService entities,
    IOptions<OnboardingAdminOptions> options,
    TimeProvider time,
    ILogger<OnboardingStageStartService> logger)
{
    /// <summary>A run of the batch is waiting or running (409): no stage is started, and nothing is approved or confirmed meanwhile.</summary>
    public const string AlreadyRunningCode = "ONBOARDING_STAGE_ALREADY_RUNNING";

    /// <summary>How old a Queued run is before the next start closes it.</summary>
    internal static readonly TimeSpan NeverStartedAfter = TimeSpan.FromMinutes(15);

    /// <summary>The least time a Running run without an execution is waited for; the job's own time limit counts when it is longer.</summary>
    internal static readonly TimeSpan LeastExecutionTime = TimeSpan.FromHours(24);

    /// <summary>What is added to the longer of the two.</summary>
    internal static readonly TimeSpan ExecutionMargin = TimeSpan.FromHours(1);

    /// <summary>Starts <paramref name="stage"/> on <paramref name="batchId"/>.</summary>
    /// <param name="batchId">The batch; the caller may operate it.</param>
    /// <param name="stage">The stage's name, in its exact case.</param>
    /// <param name="voidApproval">The person said that the approval may be lost.</param>
    /// <param name="caller">The decision about the caller.</param>
    /// <param name="ct">Cancellation; it counts until the run is created.</param>
    public async Task<OnboardingStageStartResult> StartAsync(
        Guid batchId, string stage, bool voidApproval, OnboardingCapabilityDecision caller, CancellationToken ct)
    {
        var starter = new OnboardingStageStarter(caller);
        if (!ImportBatchStageStarts.Stages.Contains(stage, StringComparer.Ordinal))
        {
            return new(OnboardingStageStartOutcome.UnknownStage);
        }

        if (!job.IsConfigured)
        {
            return new(OnboardingStageStartOutcome.NotConfigured);
        }

        if (await IsRollbackRoleHeldAsync(batchId, ct).ConfigureAwait(false))
        {
            return new(OnboardingStageStartOutcome.RollbackRoleHeld);
        }

        ImportBatchSnapshot? batch;
        ImportBatchStageRunStart run;
        try
        {
            batch = await batches.ReadAsync(batchId, [], ct).ConfigureAwait(false);
            if (batch is null)
            {
                return new(OnboardingStageStartOutcome.NotFound);
            }

            switch (ImportBatchStageStarts.Check(stage, batch.Status, voidApproval))
            {
                case ImportBatchStageStartCheck.Allowed:
                    break;
                case ImportBatchStageStartCheck.WouldVoidTheApproval:
                    return new(OnboardingStageStartOutcome.ApprovalWouldBeVoided);
                default:
                    return new(OnboardingStageStartOutcome.WrongState);
            }

            // After the batch: a start that created its run later than this read has not yet written the batch, and one of the two writes is lost.
            var before = await runs.ReadBatchRunsAsync(batchId, ct).ConfigureAwait(false);
            if (!before.MayAddRun)
            {
                return new(OnboardingStageStartOutcome.RunsUnclear);
            }

            if (!await SettleAsync(before.Open, ct).ConfigureAwait(false))
            {
                return new(OnboardingStageStartOutcome.AlreadyRunning);
            }

            var attempt = before.Latest.TryGetValue(stage, out var last) ? last.Attempt + 1 : 1;
            var voided = batch.Status == ImportBatchStatus.Approved
                ? new OnboardingVoidedApproval(batch.ApprovalId, batch.ApprovedReportHash, batch.TriggerPolicyHash, batch.ApprovedMappingVersion) : null;
            run = await creator.CreateRunAsync(batchId, stage, attempt, starter.SystemUserId, ct, voided).ConfigureAwait(false);
        }
        catch (OnboardingStageRunOwnerRefusedException)
        {
            return new(OnboardingStageStartOutcome.OwnerUnresolved);
        }
        catch (OnboardingStageRunStartedByAnotherPersonException)
        {
            return new(OnboardingStageStartOutcome.AlreadyRunning);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A create that failed may have landed. This request does not know the run as its own, so it leaves it to the next start.
            logger.LogError("Import batch {BatchId}: the start of {Stage} could not be prepared ({Fault})", batchId, stage, ex.GetType().Name);
            return new(OnboardingStageStartOutcome.Unavailable);
        }

        return run.Created
            ? await StartOwnRunAsync(batch, stage, voidApproval, starter, run.RunId).ConfigureAwait(false)
            : new(OnboardingStageStartOutcome.AlreadyRunning);
    }

    private async Task<OnboardingStageStartResult> StartOwnRunAsync(
        ImportBatchSnapshot batch, string stage, bool voidApproval, OnboardingStageStarter starter, Guid runId)
    {
        try
        {
            var moved = await batches.StageForStartAsync(batch, stage, starter, voidApproval, CancellationToken.None).ConfigureAwait(false);
            if (!moved.Succeeded)
            {
                await CloseAsync(batch.Id, runId, ImportBatchStageRuns.BatchNotChangedCode).ConfigureAwait(false);
                return new(OnboardingStageStartOutcome.Changed, runId);
            }
        }
        catch (Exception ex)
        {
            logger.LogError("Import batch {BatchId}: not staged for run {RunId} ({Fault}); nothing is started", batch.Id, runId, ex.GetType().Name);
            await CloseAsync(batch.Id, runId, ImportBatchStageRuns.StartFailedCode).ConfigureAwait(false);
            return new(OnboardingStageStartOutcome.Unavailable, runId);
        }

        OnboardingJobStart start;
        try
        {
            start = await job.StartAsync(stage, batch.Id, runId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            start = new OnboardingJobStart(OnboardingJobStartOutcome.Failed, Reason: ex.GetType().Name);
        }

        if (start.Outcome != OnboardingJobStartOutcome.Failed)
        {
            return new(OnboardingStageStartOutcome.Accepted, runId, start.ExecutionName, start.Outcome == OnboardingJobStartOutcome.Started);
        }

        // Failed does not say that nothing was started. The run decides: once it is closed no execution can take it, and one that took it did start.
        var closed = await CloseAsync(batch.Id, runId, ImportBatchStageRuns.StartFailedCode).ConfigureAwait(false);
        logger.LogError("Import batch {BatchId}: the start of {Stage} as run {RunId} failed ({Reason}); the run: {Closed}",
            batch.Id, stage, runId, start.Reason, closed);
        return closed switch
        {
            ImportBatchRunClose.Closed => new(OnboardingStageStartOutcome.StartFailed, runId),
            ImportBatchRunClose.Adopted => new(OnboardingStageStartOutcome.Accepted, runId, IsConfirmed: true),
            _ => new(OnboardingStageStartOutcome.Accepted, runId),
        };
    }

    /// <summary>Closes the run this request created. A fault leaves it to the next start.</summary>
    private async Task<ImportBatchRunClose> CloseAsync(Guid batchId, Guid runId, string code)
    {
        try
        {
            return await runs.CloseUnstartedAsync(runId, batchId, code, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError("Import batch {BatchId}: run {RunId} could not be closed ({Fault})", batchId, runId, ex.GetType().Name);
            return ImportBatchRunClose.NotClosed;
        }
    }

    /// <summary>Closes the open runs whose work cannot go on. False when one of them may still work, in which case nothing is closed, or changed
    /// since it was read.</summary>
    private async Task<bool> SettleAsync(IReadOnlyList<ImportBatchOpenRun> open, CancellationToken ct)
    {
        var toClose = new List<(ImportBatchOpenRun Run, string Code)>();
        foreach (var run in open)
        {
            if (await EndOfAsync(run, ct).ConfigureAwait(false) is not { } code)
            {
                logger.LogInformation("Import batch {BatchId}: run {RunId} of {Stage} is open; no stage is started", run.BatchId, run.RunId, run.Stage);
                return false;
            }

            toClose.Add((run, code));
        }

        foreach (var (run, code) in toClose)
        {
            if (!await runs.CloseOpenAsync(run, code, ct).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The code an open run is closed with, or null while it may still work.</summary>
    private async Task<string?> EndOfAsync(ImportBatchOpenRun run, CancellationToken ct)
    {
        if (run.Stage is null || !ImportBatchStageStarts.Stages.Contains(run.Stage, StringComparer.Ordinal))
        {
            return null;
        }

        var now = time.GetUtcNow().UtcDateTime;
        switch (run.Status)
        {
            case ImportBatchStageRuns.StatusQueued:
                return run is { StartedOn: null, CreatedOn: { } created } && now - created >= NeverStartedAfter
                    ? ImportBatchStageRuns.NeverStartedCode : null;

            case ImportBatchStageRuns.StatusRunning:
                var execution = await job.ReadExecutionAsync(run.RunId, ct).ConfigureAwait(false);
                return execution.State switch
                {
                    OnboardingJobExecutionState.Ended => ImportBatchStageRuns.ExecutionEndedCode,
                    OnboardingJobExecutionState.NotFound
                        when execution.ReplicaTimeout is { } limit && run.StartedOn is { } started
                            && now - started > (limit > LeastExecutionTime ? limit : LeastExecutionTime) + ExecutionMargin
                        => ImportBatchStageRuns.ExecutionNotFoundCode,
                    _ => null,
                };

            default:
                return null;
        }
    }

    /// <summary>True also when it cannot be told.</summary>
    private async Task<bool> IsRollbackRoleHeldAsync(Guid batchId, CancellationToken ct)
    {
        if (!Guid.TryParse(options.Value.MigrationApplicationUserId, out var user) || user == Guid.Empty)
        {
            logger.LogError("Import batch {BatchId}: no stage is started, because the migration user is not configured", batchId);
            return true;
        }

        try
        {
            return await RollbackRole.IsHeldAsync(entities, user, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("Import batch {BatchId}: the roles of the migration user could not be read ({Fault}); no stage is started", batchId, ex.GetType().Name);
            return true;
        }
    }
}
