using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;

namespace Sprk.Rules.Job;

internal sealed class ServiceBusRunMessage(ServiceBusReceiver receiver, ServiceBusReceivedMessage message) : IRunMessage
{
    public ReadOnlyMemory<byte> Body => message.Body.ToMemory();

    public int DeliveryCount => message.DeliveryCount;

    public Task RenewLockAsync(CancellationToken ct) => receiver.RenewMessageLockAsync(message, ct);

    public Task CompleteAsync(CancellationToken ct) => receiver.CompleteMessageAsync(message, ct);

    public Task DeadLetterAsync(string reason, string code, CancellationToken ct) => receiver.DeadLetterMessageAsync(message, reason, code, ct);
}

internal sealed class ServiceBusCompletionSender(ServiceBusSender sender, TimeProvider time) : ICompletionSender
{
    public Task SendAsync(RunRequest request, string outcome, CancellationToken ct) => sender.SendMessageAsync(
        new ServiceBusMessage(request.ToCompletion(outcome, time.GetUtcNow()))
        {
            MessageId = request.CompletionId,
            CorrelationId = request.CorrelationId,
            ContentType = "application/json",
            Subject = Spaarke.Rules.Runs.RulesRunContract.CompletionJobType,
        },
        ct);
}

internal sealed class BlobRunStore(BlobContainerClient container) : IRunStore
{
    internal static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(60);

    public async Task<byte[]?> ReadAsync(string path, CancellationToken ct)
    {
        try
        {
            var content = await container.GetBlobClient(path).DownloadContentAsync(ct).ConfigureAwait(false);
            return content.Value.Content.ToArray();
        }
        catch (RequestFailedException ex) when (ex.ErrorCode == BlobErrorCode.BlobNotFound)
        {
            return null;
        }
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken ct) =>
        await container.GetBlobClient(path).ExistsAsync(ct).ConfigureAwait(false);

    public async Task CreateIfAbsentAsync(string path, byte[] content, CancellationToken ct)
    {
        try
        {
            await container.GetBlobClient(path).UploadAsync(
                BinaryData.FromBytes(content),
                new BlobUploadOptions { Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All } },
                ct).ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (ex.ErrorCode == BlobErrorCode.BlobAlreadyExists)
        {
        }
    }

    public async Task<IRunLease?> TryLeaseAsync(string path, CancellationToken ct)
    {
        var lease = container.GetBlobClient(path).GetBlobLeaseClient();
        try
        {
            await lease.AcquireAsync(LeaseDuration, cancellationToken: ct).ConfigureAwait(false);
            return new BlobRunLease(lease);
        }
        catch (RequestFailedException ex) when (ex.ErrorCode == BlobErrorCode.LeaseAlreadyPresent)
        {
            return null;
        }
    }

    private sealed class BlobRunLease(BlobLeaseClient lease) : IRunLease
    {
        public Task RenewAsync(CancellationToken ct) => lease.RenewAsync(cancellationToken: ct);

        public Task ReleaseAsync(CancellationToken ct) => lease.ReleaseAsync(cancellationToken: ct);
    }
}
