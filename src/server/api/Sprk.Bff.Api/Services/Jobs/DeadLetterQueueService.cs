using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Models.Jobs;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Jobs;

/// <summary>
/// Service for managing dead-lettered messages in the Service Bus DLQ.
/// Provides capabilities to list, inspect, and re-drive failed job messages.
/// </summary>
/// <remarks>
/// <para><b>Which queue.</b> Every operation takes an optional trailing <c>queueName</c>; omitted, it is the BFF jobs queue
/// (<c>ServiceBus:QueueName</c>), exactly as before. A name is accepted only when it is on the closed allow-list
/// (<see cref="AllowedQueueNames"/>: the jobs queue, for the intake pipeline the engine request queue and the engine
/// completion queue, and the communication queue, all read from configuration); any other name throws <see cref="ArgumentException"/>
/// before a receiver is opened, so the service never reads or writes an arbitrary queue (spaarke-intake-pipeline-r1 task 023, ADR-004).
/// The intake admin routes have their own closed list and do not offer the communication queue.</para>
/// <para><b>Never re-driven.</b> A message dead-lettered <c>WrongQueue</c> was judged by its consumer not to belong on that
/// queue; re-sending it would put it back on the same queue, so it is refused on every queue and stays in the DLQ.</para>
/// </remarks>
public class DeadLetterQueueService
{
    /// <summary>The dead-letter reason of a message that does not belong on the queue it was found on.</summary>
    public const string WrongQueueReason = "WrongQueue";

    /// <summary>
    /// The dead-letter reason of an inbound e-mail that had left the mailbox before its first delivery. Nobody has to do anything, so it
    /// does not count as held (<see cref="CountHeldEmailsAsync"/>).
    /// </summary>
    public const string LeftMailboxReason = "LeftMailbox";

    /// <summary>The application property that marks a message sent again from a DLQ.</summary>
    public const string RedriveTimestampProperty = "RedriveTimestamp";

    /// <summary>The highest number <see cref="CountHeldEmailsAsync"/> gives: 100 means 100 or more.</summary>
    public const int MaxHeldEmailCount = 100;

    /// <summary>The most messages <see cref="CountHeldEmailsAsync"/> reads.</summary>
    public const int MaxHeldEmailMessages = 1000;

    /// <summary>Messages received per batch when scanning a DLQ for one sequence number.</summary>
    public const int ScanBatchSize = 50;

    /// <summary>
    /// The most batches one scan receives (and so the most messages it holds locked at once): a sequence number deeper than
    /// <see cref="MaxScanMessages"/> messages into the DLQ is reported as not received rather than scanned for without end.
    /// </summary>
    public const int MaxScanBatches = 20;

    /// <summary>The scan bound in messages: <see cref="ScanBatchSize"/> x <see cref="MaxScanBatches"/>.</summary>
    public const int MaxScanMessages = ScanBatchSize * MaxScanBatches;

    private readonly ServiceBusClient _serviceBusClient;
    private readonly ServiceBusSenderCache _senderCache;
    private readonly CommunicationTelemetry _telemetry;
    private readonly ILogger<DeadLetterQueueService> _logger;
    private readonly ServiceBusOptions _serviceBusOptions;
    private readonly IOptionsMonitor<IntakePipelineOptions>? _intakeOptions;
    private readonly string _queueName;
    private readonly string _dlqPath;

    public DeadLetterQueueService(
        ServiceBusClient serviceBusClient,
        CommunicationTelemetry telemetry,
        IOptions<ServiceBusOptions> serviceBusOptions,
        ILogger<DeadLetterQueueService> logger,
        IOptionsMonitor<IntakePipelineOptions>? intakeOptions = null,
        ServiceBusSenderCache? senderCache = null)
    {
        _serviceBusClient = serviceBusClient ?? throw new ArgumentNullException(nameof(serviceBusClient));
        // The shared per-queue sender for re-drives; null builds a private cache (standalone construction).
        _senderCache = senderCache ?? new ServiceBusSenderCache(serviceBusClient);
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _serviceBusOptions = serviceBusOptions?.Value ?? throw new ArgumentNullException(nameof(serviceBusOptions));
        _intakeOptions = intakeOptions;
        _queueName = _serviceBusOptions.QueueName;
        _dlqPath = $"{_queueName}/$deadletterqueue";
    }

    /// <summary>The BFF jobs queue: the default of every operation.</summary>
    public string JobsQueueName => _queueName;

    /// <summary>
    /// The intake engine's request queue (<c>IntakePipeline:Engine:RequestQueueName</c>), or null when the engine is not deployed on this
    /// stamp. The name has a default, so it says nothing by itself: the engine exists only when a staging endpoint is set
    /// (<see cref="IntakeEngineOptions.IsConfigured"/>, the gate the dispatcher uses before it sends to this queue).
    /// </summary>
    public string? EngineRequestQueueName =>
        _intakeOptions?.CurrentValue.Engine is { IsConfigured: true } engine ? Configured(engine.RequestQueueName) : null;

    /// <summary>The intake engine's completion queue (<c>ServiceBus:IntakeEngineCompletionQueueName</c>), or null on a stamp with no engine.</summary>
    public string? EngineCompletionQueueName => Configured(_serviceBusOptions.IntakeEngineCompletionQueueName);

    /// <summary>
    /// The queue of the inbound e-mails (<c>ServiceBus:CommunicationQueueName</c>). Null when it is not configured, and when it has the
    /// name of a queue above: a shared queue also holds other jobs, so its messages cannot be counted as e-mails.
    /// </summary>
    public string? CommunicationQueueName =>
        Configured(_serviceBusOptions.CommunicationQueueName) is { } name
        && !JobQueueNames.Contains(name, StringComparer.OrdinalIgnoreCase) ? name : null;

    /// <summary>The closed set of queues whose dead-letter queue this service reads and re-drives: the four above, as configured.</summary>
    public IReadOnlyList<string> AllowedQueueNames =>
        CommunicationQueueName is { } communication ? [.. JobQueueNames, communication] : JobQueueNames;

    private List<string> JobQueueNames =>
        new[] { _queueName, EngineRequestQueueName, EngineCompletionQueueName }
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string? Configured(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    /// <summary>The queue an operation targets: the jobs queue when <paramref name="queueName"/> is empty, else the allow-listed name.</summary>
    private string ResolveQueue(string? queueName)
    {
        if (string.IsNullOrWhiteSpace(queueName))
        {
            return _queueName;
        }

        var allowed = AllowedQueueNames.FirstOrDefault(name => string.Equals(name, queueName.Trim(), StringComparison.OrdinalIgnoreCase));
        return allowed ?? throw new ArgumentException("The queue is not on the dead-letter allow-list.", nameof(queueName));
    }

    /// <summary>
    /// Gets a summary of the DLQ status including message count and breakdown by reason.
    /// </summary>
    public async Task<DlqSummary> GetSummaryAsync(CancellationToken ct = default, string? queueName = null)
    {
        var queue = ResolveQueue(queueName);
        _logger.LogDebug("Getting DLQ summary for queue {QueueName}", queue);

        await using var receiver = _serviceBusClient.CreateReceiver(
            queue,
            new ServiceBusReceiverOptions
            {
                SubQueue = SubQueue.DeadLetter,
                ReceiveMode = ServiceBusReceiveMode.PeekLock
            });

        var summary = new DlqSummary
        {
            QueueName = queue,
            MessageCount = 0,
            SizeBytes = 0,
            OldestMessageTimestamp = null,
            ReasonCounts = []
        };

        var reasonCounts = new Dictionary<string, int>();
        DateTime? oldestTimestamp = null;
        long totalSize = 0;
        int count = 0;

        // Peek messages to build summary (max 100 for performance)
        var messages = await receiver.PeekMessagesAsync(100, cancellationToken: ct);

        foreach (var message in messages)
        {
            count++;
            totalSize += message.Body.ToMemory().Length;

            var timestamp = message.EnqueuedTime.UtcDateTime;
            if (oldestTimestamp == null || timestamp < oldestTimestamp)
            {
                oldestTimestamp = timestamp;
            }

            var reason = message.DeadLetterReason ?? "Unknown";
            reasonCounts[reason] = reasonCounts.GetValueOrDefault(reason, 0) + 1;
        }

        return new DlqSummary
        {
            QueueName = queue,
            MessageCount = count,
            SizeBytes = totalSize,
            OldestMessageTimestamp = oldestTimestamp,
            ReasonCounts = reasonCounts
        };
    }

    /// <summary>
    /// How many different inbound e-mails are held in the DLQ of <see cref="CommunicationQueueName"/> (admin-monitoring-list-r1 FR-22), at
    /// most <see cref="MaxHeldEmailCount"/>. Two messages about one e-mail have the same subject id, the mailbox message id, and count
    /// once. A message without a readable id counts as one e-mail. A message with <see cref="LeftMailboxReason"/> does not count.
    /// </summary>
    /// <returns>Zero only when the queue was read to its end, that is, until a page came back empty.</returns>
    /// <exception cref="InvalidOperationException">
    /// There is no communication queue, or no held e-mail was among the first <see cref="MaxHeldEmailMessages"/> messages, so nothing is
    /// known about the rest. A read that fails throws as well.
    /// </exception>
    public async Task<int> CountHeldEmailsAsync(CancellationToken ct = default)
    {
        var (emails, complete) = await ReadHeldEmailsAsync(ct, enough: MaxHeldEmailCount);
        return emails.Count > 0 || complete
            ? Math.Min(emails.Count, MaxHeldEmailCount)
            : throw new InvalidOperationException($"No held e-mail among the first {MaxHeldEmailMessages} messages; the rest was not read.");
    }

    /// <summary>
    /// The held e-mails, oldest first, each once however many messages are about it (admin-monitoring-list-r1 FR-22, FR-27): what
    /// <see cref="CountHeldEmailsAsync"/> counts. A read that fails throws.
    /// </summary>
    /// <param name="enough">Reads no further page once this many e-mails are found. Null to read on.</param>
    /// <returns>
    /// The e-mails among the first <see cref="MaxHeldEmailMessages"/> messages, and whether the queue was read to its end, that is, until a
    /// page came back empty. Only then is an e-mail that is not among them no longer held.
    /// </returns>
    public async Task<(IReadOnlyList<HeldEmailMessages> Emails, bool Complete)> ReadHeldEmailsAsync(
        CancellationToken ct = default, int? enough = null)
    {
        var queue = CommunicationQueueName ?? throw new InvalidOperationException("There is no separate communication queue.");
        await using var receiver = _serviceBusClient.CreateReceiver(
            queue,
            new ServiceBusReceiverOptions
            {
                SubQueue = SubQueue.DeadLetter,
                ReceiveMode = ServiceBusReceiveMode.PeekLock
            });

        var held = new List<(string? MailboxMessageId, ServiceBusReceivedMessage Message)>();
        long? from = null;
        var complete = false;
        for (var read = 0; read < MaxHeldEmailMessages && !(enough <= held.Select(KeyOf).Distinct(StringComparer.Ordinal).Count());)
        {
            // A page can hold fewer messages than asked for; only an empty one is the end.
            var page = await receiver.PeekMessagesAsync(Math.Min(100, MaxHeldEmailMessages - read), from, ct);
            if (page.Count == 0)
            {
                complete = true;
                break;
            }

            held.AddRange(page.Where(message => message.DeadLetterReason != LeftMailboxReason).Select(message => (SubjectIdOf(message), message)));
            read += page.Count;
            from = page[^1].SequenceNumber + 1;
        }

        var emails = held
            .GroupBy(KeyOf, StringComparer.Ordinal) // upper and lower case are different in a mailbox message id
            .Select(same => (same.First().MailboxMessageId, First: same.MinBy(item => item.Message.SequenceNumber).Message, Count: same.Count()))
            .OrderBy(email => email.First.SequenceNumber)
            .Select(email => new HeldEmailMessages(email.MailboxMessageId, MapToDlqMessage(email.First), email.Count))
            .ToList();
        return (emails, complete);

        static string KeyOf((string? MailboxMessageId, ServiceBusReceivedMessage Message) item) =>
            item.MailboxMessageId ?? $"message {item.Message.SequenceNumber}";
    }

    /// <summary>The subject id of a job message, or null when the message is not a job or has none.</summary>
    private static string? SubjectIdOf(ServiceBusReceivedMessage message)
    {
        try
        {
            using var body = JsonDocument.Parse(message.Body.ToMemory());
            return body.RootElement.ValueKind == JsonValueKind.Object
                && body.RootElement.TryGetProperty("subjectId", out var id)
                && id.ValueKind == JsonValueKind.String
                && id.GetString() is { } text
                && !string.IsNullOrWhiteSpace(text) ? text : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Every message in the DLQ of <see cref="CommunicationQueueName"/>, oldest first, <paramref name="max"/> at a time (admin-monitoring-list-r1
    /// FR-22), those with <see cref="LeftMailboxReason"/> included.
    /// </summary>
    /// <returns>The messages, and the sequence number to go on from: null only when the queue was read to its end.</returns>
    public async Task<(IReadOnlyList<DlqMessage> Messages, long? NextFromSequenceNumber)> ListCommunicationMessagesAsync(
        int max, long fromSequenceNumber = 0, CancellationToken ct = default)
    {
        var queue = CommunicationQueueName ?? throw new ArgumentException("There is no separate communication queue.");
        await using var receiver = _serviceBusClient.CreateReceiver(
            queue,
            new ServiceBusReceiverOptions
            {
                SubQueue = SubQueue.DeadLetter,
                ReceiveMode = ServiceBusReceiveMode.PeekLock
            });

        var messages = new List<DlqMessage>();
        long? from = fromSequenceNumber > 0 ? fromSequenceNumber : null;
        while (messages.Count < max)
        {
            // A page can hold fewer messages than asked for; only an empty one is the end.
            var page = await receiver.PeekMessagesAsync(max - messages.Count, from, ct);
            if (page.Count == 0)
            {
                return (messages, null);
            }

            messages.AddRange(page.Select(MapToDlqMessage));
            from = page[^1].SequenceNumber + 1;
        }

        return (messages, from);
    }

    /// <summary>
    /// Deletes one message from a DLQ. It cannot be brought back.
    /// </summary>
    /// <returns>
    /// False when the message could not be received, so nothing was deleted: it is gone, another receiver holds it, or it is deeper than
    /// <see cref="MaxScanMessages"/> messages into the DLQ.
    /// </returns>
    public async Task<bool> RemoveMessageAsync(long sequenceNumber, string queueName, CancellationToken ct = default)
    {
        await using var receiver = _serviceBusClient.CreateReceiver(
            ResolveQueue(queueName),
            new ServiceBusReceiverOptions
            {
                SubQueue = SubQueue.DeadLetter,
                ReceiveMode = ServiceBusReceiveMode.PeekLock
            });

        if (await ReceiveBySequenceNumberAsync(receiver, sequenceNumber, ct) is not { } message)
        {
            return false;
        }

        await receiver.CompleteMessageAsync(message, ct);
        return true;
    }

    /// <summary>
    /// Lists messages in the DLQ with pagination support.
    /// </summary>
    public async Task<DlqListResponse> ListMessagesAsync(
        int maxMessages = 50,
        long fromSequenceNumber = 0,
        CancellationToken ct = default,
        string? queueName = null)
    {
        var queue = ResolveQueue(queueName);
        _logger.LogDebug(
            "Listing DLQ messages for queue {QueueName}, max {MaxMessages}, from sequence {FromSequence}",
            queue, maxMessages, fromSequenceNumber);

        await using var receiver = _serviceBusClient.CreateReceiver(
            queue,
            new ServiceBusReceiverOptions
            {
                SubQueue = SubQueue.DeadLetter,
                ReceiveMode = ServiceBusReceiveMode.PeekLock
            });

        var messages = new List<DlqMessage>();
        var summary = await GetSummaryAsync(ct, queue);

        // Peek messages starting from sequence number
        IReadOnlyList<ServiceBusReceivedMessage> peekedMessages;
        if (fromSequenceNumber > 0)
        {
            peekedMessages = await receiver.PeekMessagesAsync(
                maxMessages + 1,
                fromSequenceNumber,
                ct);
        }
        else
        {
            peekedMessages = await receiver.PeekMessagesAsync(maxMessages + 1, cancellationToken: ct);
        }

        var hasMore = peekedMessages.Count > maxMessages;
        var messagesToProcess = peekedMessages.Take(maxMessages);

        foreach (var message in messagesToProcess)
        {
            messages.Add(MapToDlqMessage(message));
        }

        _telemetry.RecordDlqListOperation(messages.Count);

        return new DlqListResponse
        {
            Summary = summary,
            Messages = messages,
            TotalCount = summary.MessageCount,
            HasMore = hasMore
        };
    }

    /// <summary>
    /// Gets a specific DLQ message by its sequence number.
    /// </summary>
    public async Task<DlqMessage?> GetMessageAsync(long sequenceNumber, CancellationToken ct = default, string? queueName = null)
    {
        var queue = ResolveQueue(queueName);
        _logger.LogDebug(
            "Getting DLQ message {SequenceNumber} from queue {QueueName}",
            sequenceNumber, queue);

        await using var receiver = _serviceBusClient.CreateReceiver(
            queue,
            new ServiceBusReceiverOptions
            {
                SubQueue = SubQueue.DeadLetter,
                ReceiveMode = ServiceBusReceiveMode.PeekLock
            });

        var messages = await receiver.PeekMessagesAsync(1, sequenceNumber, ct);
        var message = messages.FirstOrDefault();

        if (message == null || message.SequenceNumber != sequenceNumber)
        {
            _logger.LogWarning("DLQ message {SequenceNumber} not found", sequenceNumber);
            return null;
        }

        return MapToDlqMessage(message);
    }

    /// <summary>
    /// Re-drives messages from DLQ back to the main queue for reprocessing.
    /// </summary>
    public async Task<RedriveResponse> RedriveMessagesAsync(
        RedriveRequest request,
        CancellationToken ct = default,
        string? queueName = null)
    {
        var queue = ResolveQueue(queueName);
        _logger.LogInformation(
            "Re-driving messages from DLQ for queue {QueueName}: SequenceNumbers={SequenceNumbers}, MaxMessages={MaxMessages}, ReasonFilter={ReasonFilter}",
            queue,
            request.SequenceNumbers?.Count ?? 0,
            request.MaxMessages,
            request.ReasonFilter);

        var response = new RedriveResponse
        {
            SuccessCount = 0,
            FailureCount = 0,
            Errors = []
        };

        await using var receiver = _serviceBusClient.CreateReceiver(
            queue,
            new ServiceBusReceiverOptions
            {
                SubQueue = SubQueue.DeadLetter,
                ReceiveMode = ServiceBusReceiveMode.PeekLock
            });

        // The shared per-queue sender: the cache owns its lifetime, so it is not disposed at the end of the call.
        var sender = _senderCache.Get(queue);

        var messagesToRedrive = new List<ServiceBusReceivedMessage>();

        if (request.SequenceNumbers != null && request.SequenceNumbers.Count > 0)
        {
            // Re-drive specific messages by sequence number
            foreach (var seqNum in request.SequenceNumbers.Take(request.MaxMessages))
            {
                try
                {
                    // A dead-lettered message is not a deferred one: the broker answers MessageNotFound (it does not return null),
                    // which means "scan the DLQ for it", not "failed".
                    ServiceBusReceivedMessage? message = null;
                    try
                    {
                        message = await receiver.ReceiveDeferredMessageAsync(seqNum, ct);
                    }
                    catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessageNotFound)
                    {
                        // fall through to the peek-and-scan below
                    }

                    if (message != null)
                    {
                        messagesToRedrive.Add(message);
                    }
                    else
                    {
                        // Try to receive by peeking and matching
                        var peeked = await receiver.PeekMessagesAsync(1, seqNum, ct);
                        var target = peeked.FirstOrDefault(m => m.SequenceNumber == seqNum);
                        if (target != null)
                        {
                            // Need to receive it properly
                            var received = await ReceiveBySequenceNumberAsync(receiver, seqNum, ct);
                            if (received != null)
                            {
                                messagesToRedrive.Add(received);
                            }
                            else
                            {
                                response.FailureCount++;
                                response.Errors.Add(new RedriveError
                                {
                                    SequenceNumber = seqNum,
                                    Error = "Could not receive message for re-drive"
                                });
                            }
                        }
                        else
                        {
                            response.FailureCount++;
                            response.Errors.Add(new RedriveError
                            {
                                SequenceNumber = seqNum,
                                Error = "Message not found in DLQ"
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    response.FailureCount++;
                    response.Errors.Add(new RedriveError
                    {
                        SequenceNumber = seqNum,
                        Error = ex.Message
                    });
                    _logger.LogWarning(ex, "Failed to retrieve DLQ message {SequenceNumber}", seqNum);
                }
            }
        }
        else
        {
            // Re-drive all messages (up to MaxMessages) optionally filtered by reason
            var received = await receiver.ReceiveMessagesAsync(
                request.MaxMessages,
                TimeSpan.FromSeconds(5),
                ct);

            foreach (var message in received)
            {
                // Apply reason filter if specified
                if (!string.IsNullOrEmpty(request.ReasonFilter) &&
                    !string.Equals(message.DeadLetterReason, request.ReasonFilter, StringComparison.OrdinalIgnoreCase))
                {
                    // Don't re-drive, abandon to keep in DLQ
                    await receiver.AbandonMessageAsync(message, cancellationToken: ct);
                    continue;
                }

                messagesToRedrive.Add(message);
            }
        }

        // Re-drive each message
        foreach (var message in messagesToRedrive)
        {
            if (string.Equals(message.DeadLetterReason, WrongQueueReason, StringComparison.Ordinal))
            {
                // Never re-driven: the consumer judged it does not belong on this queue, so it would only come back (task 023).
                response.FailureCount++;
                response.Errors.Add(new RedriveError
                {
                    SequenceNumber = message.SequenceNumber,
                    Error = "A WrongQueue message is not re-driven"
                });
                try
                {
                    await receiver.AbandonMessageAsync(message, cancellationToken: ct);
                }
                catch
                {
                    // Ignore abandon errors
                }

                continue;
            }

            try
            {
                // Parse job contract to update attempt count
                var bodyString = message.Body.ToString();
                var job = JsonSerializer.Deserialize<JobContract>(bodyString, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                if (job != null)
                {
                    // Reset attempt count for re-drive
                    var newJob = new JobContract
                    {
                        JobId = job.JobId,
                        JobType = job.JobType,
                        SubjectId = job.SubjectId,
                        CorrelationId = job.CorrelationId,
                        IdempotencyKey = job.IdempotencyKey,
                        Attempt = 1, // A re-driven message is a fresh first attempt: 1 is the job contract's own default (and the dispatcher's), and a consumer that requires attempt >= 1 (the intake engine) rejects 0
                        MaxAttempts = job.MaxAttempts,
                        Payload = job.Payload,
                        CreatedAt = job.CreatedAt
                    };
                    var newBody = JsonSerializer.Serialize(newJob, new JsonSerializerOptions
                    {
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                    });

                    var newMessage = new ServiceBusMessage(newBody)
                    {
                        MessageId = Guid.NewGuid().ToString(),
                        CorrelationId = job.CorrelationId,
                        ContentType = "application/json",
                        Subject = job.JobType
                    };

                    // Copy application properties
                    newMessage.ApplicationProperties["OriginalMessageId"] = message.MessageId;
                    newMessage.ApplicationProperties["OriginalSequenceNumber"] = message.SequenceNumber;
                    newMessage.ApplicationProperties[RedriveTimestampProperty] = DateTime.UtcNow.ToString("O");
                    newMessage.ApplicationProperties["OriginalDeadLetterReason"] = message.DeadLetterReason ?? "";

                    await sender.SendMessageAsync(newMessage, ct);
                    await receiver.CompleteMessageAsync(message, ct);

                    response.SuccessCount++;
                    _logger.LogInformation(
                        "Re-drove message {OriginalSequenceNumber} as new message {NewMessageId}",
                        message.SequenceNumber, newMessage.MessageId);
                }
                else
                {
                    // Not a valid job contract, re-send as-is
                    var newMessage = new ServiceBusMessage(message.Body)
                    {
                        MessageId = Guid.NewGuid().ToString(),
                        ContentType = message.ContentType,
                        Subject = message.Subject
                    };

                    await sender.SendMessageAsync(newMessage, ct);
                    await receiver.CompleteMessageAsync(message, ct);

                    response.SuccessCount++;
                }
            }
            catch (Exception ex)
            {
                response.FailureCount++;
                response.Errors.Add(new RedriveError
                {
                    SequenceNumber = message.SequenceNumber,
                    Error = ex.Message
                });

                // Abandon message to keep in DLQ
                try
                {
                    await receiver.AbandonMessageAsync(message, cancellationToken: ct);
                }
                catch
                {
                    // Ignore abandon errors
                }

                _logger.LogWarning(ex, "Failed to re-drive DLQ message {SequenceNumber}", message.SequenceNumber);
            }
        }

        response.Message = $"Re-drive completed: {response.SuccessCount} succeeded, {response.FailureCount} failed";

        _telemetry.RecordDlqRedriveOperation(response.SuccessCount, response.FailureCount);

        _logger.LogInformation(
            "DLQ re-drive completed for queue {QueueName}: {SuccessCount} succeeded, {FailureCount} failed",
            queue, response.SuccessCount, response.FailureCount);

        return response;
    }

    /// <summary>
    /// Receives a DLQ message by sequence number, which the broker offers only for deferred messages, by receiving batches of
    /// <see cref="ScanBatchSize"/> until the target is among them, the DLQ is exhausted (an empty batch) or <see cref="MaxScanBatches"/>
    /// batches have been received. The messages stay locked while the scan runs (an abandoned message returns to the head of the
    /// DLQ, so releasing one per batch would only receive the same messages again); once it ends, every message but the target is
    /// abandoned back to the DLQ. A target deeper than <see cref="MaxScanMessages"/> messages is not found (null).
    /// </summary>
    private async Task<ServiceBusReceivedMessage?> ReceiveBySequenceNumberAsync(
        ServiceBusReceiver receiver,
        long targetSequenceNumber,
        CancellationToken ct)
    {
        var held = new List<ServiceBusReceivedMessage>();
        ServiceBusReceivedMessage? target = null;
        try
        {
            for (var batchIndex = 0; batchIndex < MaxScanBatches && target is null; batchIndex++)
            {
                var batch = await receiver.ReceiveMessagesAsync(ScanBatchSize, TimeSpan.FromSeconds(2), ct);
                if (batch.Count == 0)
                {
                    break;
                }

                held.AddRange(batch);
                target = batch.FirstOrDefault(m => m.SequenceNumber == targetSequenceNumber);
            }
        }
        finally
        {
            // Release everything that is not the target, also when the scan was cut short by a fault or cancellation.
            foreach (var other in held.Where(m => !ReferenceEquals(m, target)))
            {
                try
                {
                    await receiver.AbandonMessageAsync(other, cancellationToken: CancellationToken.None);
                }
                catch (Exception ex) when (ex is ServiceBusException or InvalidOperationException)
                {
                    // The lock already expired (or the receiver closed): the broker has released the message.
                    _logger.LogDebug("A scanned DLQ message {SequenceNumber} could not be abandoned ({ExceptionType})", other.SequenceNumber, ex.GetType().Name);
                }
            }
        }

        return target;
    }

    /// <summary>
    /// Maps a Service Bus message to a DlqMessage model.
    /// </summary>
    private DlqMessage MapToDlqMessage(ServiceBusReceivedMessage message)
    {
        DlqJobInfo? jobInfo = null;
        string? rawBody = null;

        try
        {
            var bodyString = message.Body.ToString();
            var job = JsonSerializer.Deserialize<JobContract>(bodyString, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });

            if (job != null)
            {
                jobInfo = new DlqJobInfo
                {
                    CreatedAt = job.CreatedAt,
                    JobId = job.JobId,
                    JobType = job.JobType,
                    SubjectId = job.SubjectId,
                    CorrelationId = job.CorrelationId,
                    IdempotencyKey = job.IdempotencyKey,
                    Attempt = job.Attempt,
                    MaxAttempts = job.MaxAttempts
                };
            }
            else
            {
                rawBody = bodyString;
            }
        }
        catch
        {
            rawBody = message.Body.ToString();
        }

        var properties = new Dictionary<string, object?>();
        foreach (var prop in message.ApplicationProperties)
        {
            properties[prop.Key] = prop.Value;
        }

        return new DlqMessage
        {
            MessageId = message.MessageId,
            SequenceNumber = message.SequenceNumber,
            EnqueuedTime = message.EnqueuedTime.UtcDateTime,
            DeadLetterReason = message.DeadLetterReason,
            DeadLetterErrorDescription = message.DeadLetterErrorDescription,
            DeliveryCount = message.DeliveryCount,
            Job = jobInfo,
            RawBody = rawBody,
            Properties = properties
        };
    }
}

/// <summary>One held e-mail and the messages about it.</summary>
/// <param name="MailboxMessageId">The id of the e-mail in its mailbox. Null when the message is not a job or names none: it then stands for itself.</param>
/// <param name="First">The message with the lowest sequence number.</param>
/// <param name="Count">How many messages are about this e-mail.</param>
public sealed record HeldEmailMessages(string? MailboxMessageId, DlqMessage First, int Count);
