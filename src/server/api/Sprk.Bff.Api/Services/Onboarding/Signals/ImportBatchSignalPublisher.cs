using System.Text.Json;
using Microsoft.Extensions.Options;
using Spaarke.Contracts.Onboarding;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Onboarding.Signals;

/// <summary>
/// The BFF's sender of a batch signal (spaarke-data-onboarding-r1 task 063, FR-18, ADR-004 A2, ADR-017). Task 062 calls it for
/// <see cref="ImportBatchSignalType.Released"/> after the release is written in Dataverse; the job sends Loaded and RolledBack through
/// its own sender, from the same contract.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> (1) Read the batch; (2) refuse unless its stored status is the one the signal needs
/// (<c>ONBOARDING_SIGNAL_STATUS_NOT_WRITTEN</c>: a signal is never sent ahead of its status); (3) build the envelope from the shared
/// contract (it is validated before it is returned); (4) send ONE message to the signals queue through
/// <see cref="JobSubmissionService.SubmitToNamedQueueAsync"/>. A send fault propagates to the caller and never changes the batch's
/// status: the status is already in Dataverse, so the caller retries the send and the consumer's atomic claim absorbs a repeat.</para>
/// <para><b>Same message as the job's.</b> The envelope's fields and values come from <see cref="ImportBatchSignalContract"/>, so a
/// signal is the same message from either host; <see cref="JobSubmissionService"/> serialises it as the Job Contract JSON and adds only
/// the optional <c>isAtMaxAttempts</c> that every Job Contract message carries.</para>
/// <para><b>Logging (ADR-015).</b> Batch id, signal type, key and codes only.</para>
/// <para>Placement Justification (bff-extensions): release is a BFF action (the approver's identity comes from their token), so the BFF
/// sends Released; the job sends its own stages' signals; one shared contract. §11: <i>Existing</i> - <c>JobSubmissionService.SubmitToNamedQueueAsync</c>
/// (the intake engine's request queue, <c>IntakeEngineDispatcher</c>). <i>Extension</i> - the dispatcher is intake-specific. <i>Cost of doing nothing</i> - the rules
/// engine gets no Released signal and cannot finalise its docket build.</para>
/// </remarks>
public sealed class ImportBatchSignalPublisher
{
    private readonly ImportBatchStore _store;
    private readonly JobSubmissionService _jobs;
    private readonly IOptions<OnboardingSignalOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<ImportBatchSignalPublisher> _logger;

    public ImportBatchSignalPublisher(
        ImportBatchStore store,
        JobSubmissionService jobs,
        IOptions<OnboardingSignalOptions> options,
        TimeProvider time,
        ILogger<ImportBatchSignalPublisher> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Sends the signal for <paramref name="batchId"/> when its stored status says it may, and nothing otherwise.
    /// </summary>
    /// <param name="batchId">The batch.</param>
    /// <param name="type">The signal; the batch must already be in a status it accepts (<see cref="ImportBatchSignalContract.AcceptedBatchStatuses"/>).</param>
    /// <param name="correlationId">The caller's correlation id (NFR-06); one the contract does not accept is replaced by the batch id.</param>
    /// <param name="releaseId">Optional: the rules release the batch was approved against.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Sent, or refused with a stable code (nothing was sent).</returns>
    /// <exception cref="Azure.Messaging.ServiceBus.ServiceBusException">The send failed; the batch's status is unchanged.</exception>
    internal async Task<ImportBatchSignalSendResult> SendAsync(
        Guid batchId, ImportBatchSignalType type, string? correlationId, string? releaseId, CancellationToken ct)
    {
        var facts = await ImportBatchSignalFacts.ReadAsync(_store, batchId, ct).ConfigureAwait(false);
        var refusal = ImportBatchSignalContract.TryPrepare(facts, type, correlationId, releaseId, _time.GetUtcNow(), out var envelope);
        if (refusal is not null)
        {
            _logger.LogWarning("Import batch {BatchId}: signal {SignalType} not sent ({Code})", batchId, type, refusal);
            return ImportBatchSignalSendResult.Refused(refusal);
        }

        var wire = envelope!;
        _ = wire.ToJson(); // the contract refuses to build a message its consumer would refuse; nothing has been sent yet

        var job = new JobContract
        {
            JobId = wire.JobId,
            JobType = wire.JobType,
            SubjectId = wire.SubjectId,
            CorrelationId = wire.CorrelationId,
            IdempotencyKey = wire.IdempotencyKey,
            Attempt = wire.Attempt,
            MaxAttempts = wire.MaxAttempts,
            CreatedAt = wire.CreatedAt,
            Payload = JsonDocument.Parse(ImportBatchSignalContract.SerializePayload(wire.Payload)),
        };

        await _jobs.SubmitToNamedQueueAsync(job, _options.Value.QueueName, ct).ConfigureAwait(false);

        _logger.LogInformation("Import batch {BatchId}: signal {SignalType} sent with key {IdempotencyKey}", batchId, type, wire.IdempotencyKey);
        return ImportBatchSignalSendResult.Ok;
    }
}
