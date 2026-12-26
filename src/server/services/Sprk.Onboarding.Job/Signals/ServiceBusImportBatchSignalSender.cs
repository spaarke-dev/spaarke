using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using Spaarke.Contracts.Onboarding;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Onboarding.Job.Signals;

/// <summary>
/// The onboarding job's sender of a batch signal (spaarke-data-onboarding-r1 task 063, FR-18, ADR-004 A2, ADR-017, ADR-052). Task 061's
/// verify stage sends <see cref="ImportBatchSignalType.Loaded"/> and task 062's rollback sends <see cref="ImportBatchSignalType.RolledBack"/>
/// AFTER writing the status; the BFF sends Released from the same contract (<c>ImportBatchSignalPublisher</c>).
/// </summary>
/// <remarks>
/// <para><b>Order.</b> (1) Read the batch; (2) refuse unless its stored status is the one the signal needs
/// (<c>ONBOARDING_SIGNAL_STATUS_NOT_WRITTEN</c>); (3) build the envelope from the shared contract (validated before it is returned);
/// (4) send ONE message. A send fault propagates to the stage and never changes the batch's status: the status is already in Dataverse,
/// so the stage's retry re-sends the same signal (the same key, the same job id) and the consumer's atomic claim absorbs the repeat.</para>
/// <para><b>Placement (ADR-052).</b> The job never references <c>Sprk.Bff.Api</c>: the contract file is linked, and Service Bus is reached
/// through the job's own managed identity (<c>SignalServiceCollectionExtensions</c>), like its Dataverse and Blob clients. No key, SAS or connection string.</para>
/// <para><b>Wire.</b> The body is the contract's JSON (<see cref="ImportBatchSignalEnvelope.ToJson"/>): the BFF's <c>JobSubmissionService</c>
/// message properties are reproduced (<c>MessageId</c> = the idempotency key, correlation id, subject = job type, content type JSON,
/// <c>JobType</c>, <c>Attempt</c> and <c>CreatedAt</c> application properties), so a consumer cannot tell the two hosts apart.
/// Logging (ADR-015): batch id, signal type, key and codes only.</para>
/// </remarks>
internal sealed class ServiceBusImportBatchSignalSender
{
    private readonly ImportBatchStore _store;
    private readonly ServiceBusSender _sender;
    private readonly TimeProvider _time;
    private readonly ILogger<ServiceBusImportBatchSignalSender> _logger;

    public ServiceBusImportBatchSignalSender(
        ImportBatchStore store, ServiceBusSender sender, TimeProvider time, ILogger<ServiceBusImportBatchSignalSender> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Sends the signal for <paramref name="batchId"/> when its stored status says it may, and nothing otherwise.
    /// </summary>
    /// <param name="batchId">The batch (the job's <c>--batch</c>).</param>
    /// <param name="type">The signal; the batch must already be in a status it accepts (<see cref="ImportBatchSignalContract.AcceptedBatchStatuses"/>).</param>
    /// <param name="correlationId">The run's correlation id (the job's <c>--correlation-id</c>); one the contract does not accept is replaced by the batch id.</param>
    /// <param name="releaseId">Optional: the rules release the batch was approved against.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Sent, or refused with a stable code (nothing was sent).</returns>
    /// <exception cref="ServiceBusException">The send failed; the batch's status is unchanged.</exception>
    public async Task<ImportBatchSignalSendResult> SendAsync(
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
        var message = new ServiceBusMessage(wire.ToJson())
        {
            MessageId = wire.IdempotencyKey,
            CorrelationId = wire.CorrelationId,
            ContentType = "application/json",
            Subject = wire.JobType,
            ApplicationProperties =
            {
                ["JobType"] = wire.JobType,
                ["Attempt"] = wire.Attempt,
                ["CreatedAt"] = wire.CreatedAt.ToString("o"),
            },
        };

        await _sender.SendMessageAsync(message, ct).ConfigureAwait(false);

        _logger.LogInformation("Import batch {BatchId}: signal {SignalType} sent with key {IdempotencyKey}", batchId, type, wire.IdempotencyKey);
        return ImportBatchSignalSendResult.Ok;
    }
}
