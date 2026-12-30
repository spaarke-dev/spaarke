using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Moq;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>
/// The Service Bus boundary of the intake DLQ admin tests (spaarke-intake-pipeline-r1 task 023): a <see cref="ServiceBusClient"/>
/// whose receivers read per-queue dead-letter queues held here, and whose senders record what was sent to which queue. Everything
/// above it, the REAL <see cref="DeadLetterQueueService"/> with its allow-list included, runs as production does.
/// </summary>
/// <remarks>
/// Behaves as the broker does for a dead-letter queue: receiving a deferred message by sequence number throws
/// <see cref="ServiceBusFailureReason.MessageNotFound"/> (a dead-lettered message is not deferred), a batch receive peek-locks the
/// messages it returns (a later receive on the same receiver skips them until they are abandoned), and completing one removes it.
/// <see cref="ReceiverFault"/> makes opening a DLQ receiver fail (an unavailable queue). Not thread safe: one test at a time.
/// </remarks>
internal sealed class FakeDlqServiceBus
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Dictionary<string, List<ServiceBusReceivedMessage>> _deadLetters = new(StringComparer.OrdinalIgnoreCase);
    private long _sequence = 1000;

    /// <summary>A message sent to a queue, with whether the run's re-drive marker had already been written when it was sent.</summary>
    public sealed record SentMessage(string Queue, ServiceBusMessage Message, bool MarkerWrittenBeforeSend);

    public List<SentMessage> Sent { get; } = new();

    /// <summary>Every (queue, sequence number) completed (removed from its DLQ).</summary>
    public List<(string Queue, long Sequence)> Completed { get; } = new();

    /// <summary>Every (queue, sequence number) abandoned (released back to its DLQ).</summary>
    public List<(string Queue, long Sequence)> Abandoned { get; } = new();

    /// <summary>Every receive-batch call: the queue and how many messages it returned.</summary>
    public List<(string Queue, int Count)> ReceiveBatches { get; } = new();

    /// <summary>Every queue a receiver was opened on (the sub-queue is always the dead-letter queue).</summary>
    public List<string> ReceiverQueues { get; } = new();

    /// <summary>Returns an exception to throw when a receiver is opened on the named queue, or null.</summary>
    public Func<string, Exception?>? ReceiverFault { get; set; }

    /// <summary>Reports whether the re-drive marker is written yet; read at the moment of every send.</summary>
    public Func<bool> MarkerWritten { get; set; } = () => false;

    /// <summary>Returns an exception to throw when this message is sent (a send that fails), or null. Nothing is recorded for a failed send.</summary>
    public Func<ServiceBusMessage, Exception?>? SendFault { get; set; }

    /// <summary>The most messages one peek returns: the broker may return fewer than asked for.</summary>
    public int PeekPage { get; set; } = int.MaxValue;

    /// <summary>Makes a peek from this sequence number on (null for the first page) fail.</summary>
    public Func<long?, Exception?>? PeekFault { get; set; }

    /// <summary>Another receiver holds every message: a peek still shows them, a receive returns none.</summary>
    public bool LockedByAnother { get; set; }

    /// <summary>Thrown after a message is removed: the broker did it, but its answer was lost.</summary>
    public Exception? AnswerLost { get; set; }

    public ServiceBusClient Client { get; }

    public FakeDlqServiceBus()
    {
        var client = new Mock<ServiceBusClient>();
        client.Setup(c => c.CreateReceiver(It.IsAny<string>(), It.IsAny<ServiceBusReceiverOptions>()))
            .Returns((string queue, ServiceBusReceiverOptions options) =>
            {
                if (options.SubQueue != SubQueue.DeadLetter)
                {
                    throw new InvalidOperationException("The admin DLQ service only opens dead-letter receivers.");
                }

                ReceiverQueues.Add(queue);
                if (ReceiverFault?.Invoke(queue) is { } fault)
                {
                    throw fault;
                }

                return CreateReceiver(queue);
            });
        client.Setup(c => c.CreateSender(It.IsAny<string>())).Returns((string queue) => CreateSender(queue));
        Client = client.Object;
    }

    public void Reset()
    {
        _deadLetters.Clear();
        Sent.Clear();
        Completed.Clear();
        Abandoned.Clear();
        ReceiveBatches.Clear();
        ReceiverQueues.Clear();
        ReceiverFault = null;
        MarkerWritten = () => false;
        SendFault = null;
        PeekPage = int.MaxValue;
        PeekFault = null;
        LockedByAnother = false;
        AnswerLost = null;
    }

    public IReadOnlyList<ServiceBusReceivedMessage> DeadLettersOf(string queue) =>
        _deadLetters.TryGetValue(queue, out var messages) ? messages.ToList() : [];

    /// <summary>Dead-letters a job (a JSON Job Contract body). <paramref name="secret"/> is put in the payload, a property and the error text.</summary>
    public ServiceBusReceivedMessage AddDeadLetter(
        string queue, JobContract job, string reason = "MaxRetriesExceeded", int deliveryCount = 5, string? secret = null,
        DateTimeOffset? enqueued = null, IReadOnlyDictionary<string, object>? extra = null)
    {
        if (secret is not null)
        {
            job.Payload = JsonDocument.Parse($"{{\"text\":\"{secret}\"}}");
        }

        return Add(queue, JsonSerializer.Serialize(job, Json), reason, deliveryCount, secret, enqueued, extra);
    }

    /// <summary>Dead-letters a body that is not a Job Contract.</summary>
    public ServiceBusReceivedMessage AddRaw(string queue, string body, string reason, int deliveryCount = 1) =>
        Add(queue, body, reason, deliveryCount, secret: null);

    private ServiceBusReceivedMessage Add(
        string queue, string body, string reason, int deliveryCount, string? secret,
        DateTimeOffset? enqueued = null, IReadOnlyDictionary<string, object>? extra = null)
    {
        // The broker carries the dead-letter reason and description as application properties (DeadLetterReason, DeadLetterErrorDescription).
        var properties = new Dictionary<string, object> { ["DeadLetterReason"] = reason };
        if (secret is not null)
        {
            properties["DeadLetterErrorDescription"] = $"failed on {secret}";
            properties["note"] = secret;
        }

        foreach (var (name, value) in extra ?? new Dictionary<string, object>())
        {
            properties[name] = value;
        }

        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString(body),
            messageId: Guid.NewGuid().ToString("N"),
            properties: properties,
            sequenceNumber: ++_sequence,
            deliveryCount: deliveryCount,
            enqueuedTime: enqueued ?? new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero).AddMinutes(_sequence));
        if (!_deadLetters.TryGetValue(queue, out var list))
        {
            _deadLetters[queue] = list = new List<ServiceBusReceivedMessage>();
        }

        list.Add(message);
        return message;
    }

    private ServiceBusReceiver CreateReceiver(string queue)
    {
        List<ServiceBusReceivedMessage> Messages() =>
            _deadLetters.TryGetValue(queue, out var list) ? list : (_deadLetters[queue] = new List<ServiceBusReceivedMessage>());

        // Peek-lock: a received message is locked to this receiver until it is completed or abandoned, and a later receive does not return it
        // (as the broker does). A receiver is per operation, so the lock set is per receiver.
        var locked = new HashSet<long>();

        var receiver = new Mock<ServiceBusReceiver>();
        receiver.Setup(r => r.PeekMessagesAsync(It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
            .Returns((int max, long? from, CancellationToken _) => PeekFault?.Invoke(from) is { } fault
                ? Task.FromException<IReadOnlyList<ServiceBusReceivedMessage>>(fault)
                : Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>(
                Messages().Where(m => m.SequenceNumber >= (from ?? 0)).OrderBy(m => m.SequenceNumber).Take(Math.Min(max, PeekPage)).ToList()));

        // A dead-lettered message is not a deferred one: the broker answers MessageNotFound (it does not return null), so a caller that
        // receives by sequence number from a DLQ must handle it and fall back to scanning.
        receiver.Setup(r => r.ReceiveDeferredMessageAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns((long sequence, CancellationToken _) => Task.FromException<ServiceBusReceivedMessage>(
                new ServiceBusException($"The message {sequence} was not found.", ServiceBusFailureReason.MessageNotFound)));
        receiver.Setup(r => r.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns((int max, TimeSpan? _, CancellationToken _) =>
            {
                var batch = Messages().Where(m => !LockedByAnother && !locked.Contains(m.SequenceNumber)).OrderBy(m => m.SequenceNumber).Take(max).ToList();
                locked.UnionWith(batch.Select(m => m.SequenceNumber));
                ReceiveBatches.Add((queue, batch.Count));
                return Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>(batch);
            });
        receiver.Setup(r => r.CompleteMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<CancellationToken>()))
            .Returns((ServiceBusReceivedMessage message, CancellationToken _) =>
            {
                Messages().Remove(message);
                locked.Remove(message.SequenceNumber);
                Completed.Add((queue, message.SequenceNumber));
                return AnswerLost is { } lost ? Task.FromException(lost) : Task.CompletedTask;
            });
        receiver.Setup(r => r.AbandonMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<IDictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((ServiceBusReceivedMessage message, IDictionary<string, object>? _, CancellationToken _) =>
            {
                locked.Remove(message.SequenceNumber);
                Abandoned.Add((queue, message.SequenceNumber));
                return Task.CompletedTask;
            });
        receiver.Setup(r => r.DisposeAsync()).Returns(() =>
        {
            // Closing a receiver releases its locks: what it still holds is back in the queue.
            locked.Clear();
            return ValueTask.CompletedTask;
        });
        return receiver.Object;
    }

    private ServiceBusSender CreateSender(string queue)
    {
        var sender = new Mock<ServiceBusSender>();
        sender.Setup(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
            .Returns((ServiceBusMessage message, CancellationToken _) =>
            {
                if (SendFault?.Invoke(message) is { } fault)
                {
                    return Task.FromException(fault);
                }

                Sent.Add(new SentMessage(queue, message, MarkerWritten()));
                return Task.CompletedTask;
            });
        return sender.Object;
    }
}
