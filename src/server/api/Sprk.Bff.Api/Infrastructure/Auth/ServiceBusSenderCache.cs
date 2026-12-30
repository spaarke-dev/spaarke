using System.Collections.Concurrent;
using Azure.Messaging.ServiceBus;

namespace Sprk.Bff.Api.Infrastructure.Auth;

/// <summary>
/// One <see cref="ServiceBusSender"/> (one AMQP link) per queue or topic, shared by every send site that uses the same
/// <see cref="ServiceBusClient"/>. Registered as a DI singleton next to the client by <c>JobProcessingModule</c>.
/// </summary>
/// <remarks>
/// <para><b>Component Justification (CLAUDE.md §11)</b>:
/// (1) <i>Existing</i> — <c>JobMessageRetry.RetrySender</c> already holds a lazy, lock-guarded sender per processor queue; every other
/// send site built its own sender per send. (2) <i>Extension</i> — <c>RetrySender</c> is the model and now delegates here (it is private
/// to the retry helper and per processor, so it cannot be shared by the other sites as it stands). (3) <i>Cost of doing nothing</i> —
/// each new sender opens a link, about 300 ms measured on dev, on the create path of every job submission, Office finalization hop and
/// membership event; <c>JobSubmissionService</c> also never disposed the sender it built, a link leak per submission.</para>
/// <para><b>Lifetime.</b> The cache owns every sender it hands out: callers must NOT dispose a sender they got from <see cref="Get"/>.
/// The cache disposes them all when the host shuts down.</para>
/// <para><b>Concurrency.</b> <see cref="Get"/> creates the sender for an entity name exactly once, however many threads ask at the same
/// time (<see cref="ConcurrentDictionary{TKey, TValue}"/> of <see cref="Lazy{T}"/> with <see cref="LazyThreadSafetyMode.ExecutionAndPublication"/>).</para>
/// <para><b>Faulted senders.</b> A sender that reports <see cref="ServiceBusSender.IsClosed"/> (disposed, or closed with its client or
/// connection) is replaced by a fresh one on the next <see cref="Get"/>; it is never handed out again. A failed
/// <c>CreateSender</c> is not cached: the next call retries.</para>
/// <para><b>One cache per client.</b> A sender belongs to the <see cref="ServiceBusClient"/> that created it. A site that uses a
/// different client (another namespace or credential) must use its own cache over that client; never pass one client's cache to a site
/// that holds another client.</para>
/// </remarks>
public sealed class ServiceBusSenderCache : IAsyncDisposable
{
    private readonly ServiceBusClient _client;
    private readonly ILogger<ServiceBusSenderCache>? _logger;
    private readonly ConcurrentDictionary<string, Lazy<ServiceBusSender>> _senders = new(StringComparer.Ordinal);
    private int _disposed;

    public ServiceBusSenderCache(ServiceBusClient client, ILogger<ServiceBusSenderCache>? logger = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _logger = logger;
    }

    /// <summary>
    /// The shared sender for <paramref name="entityName"/> (a queue or topic), created on first use. The caller must not dispose it.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The cache has been disposed (the host is shutting down).</exception>
    public ServiceBusSender Get(string entityName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityName);

        while (true)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            var slot = _senders.GetOrAdd(entityName, static (name, client) => NewSlot(client, name), _client);

            ServiceBusSender sender;
            try
            {
                sender = slot.Value;
            }
            catch
            {
                // Lazy caches a factory exception; drop the slot so the next call retries rather than rethrowing it forever.
                _senders.TryRemove(new KeyValuePair<string, Lazy<ServiceBusSender>>(entityName, slot));
                throw;
            }

            if (!sender.IsClosed)
            {
                return sender;
            }

            // Closed: swap in a fresh slot. Only one racing caller wins the swap; the others loop and read the winner's slot.
            // The closed sender needs no disposal (closed already).
            if (_senders.TryUpdate(entityName, NewSlot(_client, entityName), slot))
            {
                _logger?.LogWarning(
                    "Service Bus sender for {EntityName} was closed; replacing it with a new one", entityName);
            }
        }
    }

    /// <summary>Closes every sender the cache created. Failures to close one do not stop the rest.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var (entityName, slot) in _senders)
        {
            if (!slot.IsValueCreated)
            {
                continue;
            }

            try
            {
                await slot.Value.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Error disposing the Service Bus sender for {EntityName} during shutdown", entityName);
            }
        }

        _senders.Clear();
    }

    private static Lazy<ServiceBusSender> NewSlot(ServiceBusClient client, string entityName) =>
        new(() => client.CreateSender(entityName), LazyThreadSafetyMode.ExecutionAndPublication);
}
