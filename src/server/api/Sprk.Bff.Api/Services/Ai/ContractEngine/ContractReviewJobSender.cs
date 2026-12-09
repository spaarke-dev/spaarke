using System.Text.Json;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>
/// Builds and sends the one follow-up job of a general contract review (<see cref="ContractReviewJob.JobType"/>; specialist-legal-agents-contracts-r2
/// task 020, ADR-004). The ONLY place that builds that job: <see cref="ContractEngineCompletionHandler"/> calls it when a <c>review-segment</c>
/// dispatch (or, task 021, a redline summary's <c>markup</c> dispatch) completes, the way <see cref="Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineDispatcher"/> sends the timeout of a dispatch. It
/// reads and writes no run record: the job type, the key and the payload are this type's, the marker that records the send is the caller's.
/// </summary>
/// <remarks>
/// <para>The message carries ids only (the run, the operation and the attempt of the dispatch it continues) and the run's correlation id. The
/// <see cref="JobContract.JobId"/> is derived from the dispatch, so a re-sent message is recognisably the same job; the idempotency key is
/// <see cref="ContractReviewJob.IdempotencyKey"/> (one job per run).</para>
/// <para>A send fault throws. The caller then returns a failed outcome, the delivery is retried, and the retry finds no marker and sends again
/// with the same key.</para>
/// <para>ADR-015: ids and closed codes only in logs.</para>
/// </remarks>
public sealed class ContractReviewJobSender
{
    private readonly JobSubmissionService _jobs;
    private readonly TimeProvider _time;
    private readonly ILogger<ContractReviewJobSender> _logger;

    public ContractReviewJobSender(JobSubmissionService jobs, TimeProvider time, ILogger<ContractReviewJobSender> logger)
    {
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Sends the follow-up job of the review whose <paramref name="dispatch"/> completed.</summary>
    /// <param name="dispatch">The completed <c>review-segment</c> or <c>markup</c> dispatch (a valid one: another operation is an <see cref="ArgumentException"/>).</param>
    /// <param name="correlationId">An engine-safe correlation id (<c>IntakeEngineJson.IsEngineSafeCorrelationId</c>); the run id is used when it is not.</param>
    public async Task SendAsync(IntakeEngineDispatchId dispatch, string? correlationId, CancellationToken ct)
    {
        if (!dispatch.IsValid || !ContractReviewJob.IsContinuationOperation(dispatch.Operation))
        {
            throw new ArgumentException("The follow-up job continues a review-segment or a markup dispatch.", nameof(dispatch));
        }

        var job = new JobContract
        {
            JobId = dispatch.JobIdFor(ContractReviewJob.JobType),
            JobType = ContractReviewJob.JobType,
            SubjectId = dispatch.RunId.ToString("D"),
            CorrelationId = IntakeEngineJson.IsEngineSafeCorrelationId(correlationId) ? correlationId! : dispatch.RunId.ToString("D"),
            IdempotencyKey = ContractReviewJob.IdempotencyKey(dispatch.RunId),
            Attempt = 1,
            MaxAttempts = JobContract.MaxDeliveryCount,
            CreatedAt = _time.GetUtcNow(),
            Payload = JsonSerializer.SerializeToDocument(
                new ContractReviewJobPayload(dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt), IntakeEngineJson.Options),
        };

        await _jobs.SubmitJobAsync(job, ct).ConfigureAwait(false);
        _logger.LogInformation("Contract run {RunId}: the review follow-up job was sent", dispatch.RunId);
    }
}
