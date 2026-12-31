using System.Security.Cryptography;
using System.Text;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// #2625: one run of <see cref="IncomingCommunicationProcessor"/> over one mailbox message: the lock it holds and the markers it
/// leaves, both in <see cref="IIdempotencyService"/> under the Graph message id, so a later delivery knows what is done.
/// </summary>
/// <remarks>
/// <para>What was done FOR A ROW (a file stored, a notice sent) also carries the row's id: an email whose row was deleted and that is
/// delivered again gets a new row, and starts over.</para>
/// <para>The markers fail open (a cache fault reads as "no marker") and the run goes on without a lock that cannot be asked for, so neither is the proof that
/// a file is stored: the per-file checks of the storage step hold without them. Where "no marker" would end the email's processing, it
/// is believed only of a cache that answers (<see cref="FirstSeenAsync"/>). Without a cache (a bare test host) there is no lock and no
/// marker. No file name is written to the cache: a stored name is hashed (<see cref="FileKey"/>).</para>
/// </remarks>
internal sealed class InboundRun
{
    /// <summary>How long a marker lives: a dead-lettered email an administrator resubmits within this time is still resumed.</summary>
    internal static readonly TimeSpan MarkerRetention = TimeSpan.FromDays(14);

    /// <summary>How long the lock holds without a renewal. Shorter than the retry window (<see cref="JobContract.RetryWindow"/>), so
    /// the lock of a run that died expires while the job still has a delivery left.</summary>
    internal static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(5);

    /// <summary>Written just before the create: a row without it is never resumed.</summary>
    internal const string Started = "started";

    /// <summary>The email was read before it was too old for the email door (intake-pipeline-r1 task 040).</summary>
    internal const string SeenInTime = "intake:in-time";

    /// <summary>The email door is done with an email whose run is not repeated. Not <see cref="Finished"/>: whether that run finished is not
    /// known, and an earlier job of the email that is sent again would take it for complete (#4825).</summary>
    internal const string DoorDone = "intake:done";

    /// <summary>The LAST write of a run.</summary>
    internal const string Finished = "finished";

    /// <summary>The administrators were told that the email may not be in Spaarke. It has no row to name.</summary>
    internal const string AlertedAbsent = "alerted:absent";

    internal const string ServerSendYes = "serversend:yes";
    internal const string ServerSendNo = "serversend:no";

    private readonly IIdempotencyService? _idempotency;
    private readonly string _owner;
    private readonly ILogger _logger;

    /// <summary>The run began the email's processing, or found it begun, with <see cref="_serverSend"/> as far as it is known.</summary>
    private bool _started;
    private bool? _serverSend;

    /// <param name="jobId">The job of this delivery. The lock owner adds a per-run id, so a redelivery of the same job cannot take the
    /// lock over while the first run still works.</param>
    public InboundRun(IIdempotencyService? idempotency, string graphMessageId, Guid jobId, ILogger logger)
    {
        _idempotency = idempotency;
        GraphMessageId = graphMessageId;
        _owner = $"{jobId:N}:{Guid.NewGuid():N}";
        _logger = logger;
    }

    public string GraphMessageId { get; }

    /// <summary>The email's row, once it is known. From then on a failure of the run is an unfinished email, not a failed capture.</summary>
    public Guid? CommunicationId { get; set; }

    /// <summary>The job of this delivery was made longer ago than a marker lives, so what its earlier deliveries wrote may have expired.</summary>
    public bool IsOlderThanItsMarkers { get; init; }

    /// <summary>The row exists and an earlier job of it was sent again after its markers expired (#4825): the run must not end as done.</summary>
    public bool MayBeUnfinished { get; set; }

    /// <summary>The lock's key, and the prefix of every marker.</summary>
    internal static string KeyFor(string graphMessageId) => $"comm-inbound:{graphMessageId}";

    /// <summary>The key part of one file: its step and its planned stored name, hashed.</summary>
    internal static string FileKey(string step, string storedName) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{step}:{storedName}")));

    internal static string FileMarker(Guid communicationId, string fileKey) => $"{communicationId:N}:file:{fileKey}";

    /// <summary>An upload of the file was begun, in whatever container.</summary>
    internal static string UploadMarker(Guid communicationId, string fileKey) => $"{communicationId:N}:container:{fileKey}";

    /// <summary>An upload of the file was begun in <paramref name="driveId"/>.</summary>
    internal static string UploadMarker(Guid communicationId, string fileKey, string driveId) =>
        UploadMarker(communicationId, FileKey(fileKey, driveId));

    internal static string ArrivedMarker(Guid communicationId) => $"{communicationId:N}:arrived";

    internal static string NotifiedMarker(Guid communicationId) => $"{communicationId:N}:notified";

    /// <summary>The administrators were told about the filed email. Its row's id is not always known.</summary>
    internal static string AlertedMarker(Guid? communicationId) => communicationId is { } id ? $"{id:N}:alerted" : "alerted";

    /// <summary>
    /// The id a file's row always gets: a version-5 UUID of the communication, the step and the planned stored name, as
    /// <c>InquiryDispositionService.TodoIdFor</c> derives its To Do's. A second create of the same file then fails on the id instead of
    /// making a second row.
    /// </summary>
    internal static Guid RowIdFor(Guid communicationId, string step, string storedName)
    {
        var name = Encoding.UTF8.GetBytes($"{step}:{storedName}");
        var input = new byte[16 + name.Length];
        communicationId.ToByteArray(bigEndian: true).CopyTo(input, 0);
        name.CopyTo(input, 16);

        var bytes = SHA1.HashData(input)[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50); // version 5
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>An earlier delivery of the job did not succeed.</summary>
    public bool IsRetry { get; init; }

    private string MarkerKey(string marker) => $"{KeyFor(GraphMessageId)}:{marker}";

    public Task<bool> HasAsync(string marker, CancellationToken ct) =>
        _idempotency?.IsEventProcessedAsync(MarkerKey(marker), ct) ?? Task.FromResult(false);

    /// <summary>Not cancellable: the work the marker stands for is done.</summary>
    public Task MarkAsync(string marker) =>
        _idempotency?.MarkEventAsProcessedAsync(MarkerKey(marker), MarkerRetention, CancellationToken.None) ?? Task.CompletedTask;

    // The email door began to copy the email, or failed on it (intake-pipeline-r1 task 040). By the email's row: two mailboxes can hand it in.
    private static string IntakeBegunKey(Guid communicationId) => $"comm-intake:{communicationId:N}:begun";

    public Task<bool> HasIntakeBegunAsync(Guid communicationId, CancellationToken ct) =>
        _idempotency?.IsEventProcessedAsync(IntakeBegunKey(communicationId), ct) ?? Task.FromResult(false);

    public Task MarkIntakeBegunAsync(Guid communicationId) =>
        _idempotency?.MarkEventAsProcessedAsync(IntakeBegunKey(communicationId), MarkerRetention, CancellationToken.None) ?? Task.CompletedTask;

    /// <summary>
    /// The first of <paramref name="markers"/> that is there; <see langword="null"/> when none is. A marker read answers a cache fault
    /// as "not there", so when none is seen the cache is asked for the lock this run holds: only a cache that answers with it is
    /// believed, after one more read (the first may have been the fault).
    /// </summary>
    /// <exception cref="InboundEmailUnfinishedException">The cache does not answer: the markers are not known.</exception>
    private async Task<string?> FirstSeenAsync(CancellationToken ct, params string[] markers)
    {
        if (await ReadAsync() is { } seen)
        {
            return seen;
        }

        if (_idempotency is null)
        {
            return null;
        }

        if (await _idempotency.IsProcessingLockHeldAsync(KeyFor(GraphMessageId), ct) != true)
        {
            throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.StateUnknown, CommunicationId);
        }

        return await ReadAsync();

        async Task<string?> ReadAsync()
        {
            foreach (var marker in markers)
            {
                if (await HasAsync(marker, ct))
                {
                    return marker;
                }
            }

            return null;
        }
    }

    /// <summary>How the last run over the email's row ended: <see cref="Finished"/>, <see cref="Started"/> (it did not finish), or
    /// <see langword="null"/>: no run of it is known.</summary>
    /// <exception cref="InboundEmailUnfinishedException">It could not be read.</exception>
    public async Task<string?> ReadStateAsync(CancellationToken ct)
    {
        var state = await FirstSeenAsync(ct, Finished, Started);
        _started = state == Started;
        return state;
    }

    /// <summary>What an earlier run answered to "is this a send of this server itself"; <see langword="null"/>: not known.</summary>
    /// <exception cref="InboundEmailUnfinishedException">It could not be read.</exception>
    public async Task<bool?> ReadServerSendAsync(CancellationToken ct) =>
        _serverSend = await FirstSeenAsync(ct, ServerSendYes, ServerSendNo) switch
        {
            ServerSendYes => true,
            ServerSendNo => false,
            _ => null,
        };

    /// <summary>
    /// Just before the row is created: a row whose run stops at any later point is then known to be unfinished, with the answer to the
    /// server-send question it must not ask again. What a run over an earlier, deleted row of the same message left is cleared first.
    /// </summary>
    /// <exception cref="InboundEmailUnfinishedException">It could not be cleared or recorded; nothing is created.</exception>
    public async Task StartAsync(bool serverSend, CancellationToken ct)
    {
        foreach (var marker in _idempotency is null ? [] : new[] { Finished, serverSend ? ServerSendNo : ServerSendYes })
        {
            // True: read back as gone, also when it was never there.
            if (!await _idempotency!.ClearEventProcessedAsync(MarkerKey(marker), ct))
            {
                ct.ThrowIfCancellationRequested();
                throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.NotStarted, communicationId: null);
            }
        }

        (_started, _serverSend) = (true, serverSend);
        await WriteStartedAsync();

        // A write the cache lost is not reported: read back, or the row would later pass for an older one that nobody resumes.
        if (_idempotency is not null
            && !(await HasAsync(serverSend ? ServerSendYes : ServerSendNo, ct) && await HasAsync(Started, ct)))
        {
            ct.ThrowIfCancellationRequested();
            throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.NotStarted, communicationId: null);
        }
    }

    /// <summary>Writes what <see cref="StartAsync"/> wrote once more, when the run ends unfinished: a marker the cache lost would
    /// otherwise end the resume. Nothing for a run that did not get that far.</summary>
    public Task KeepStartedAsync() => _started ? WriteStartedAsync() : Task.CompletedTask;

    /// <summary><see cref="Started"/> last: it says that the server-send answer is known.</summary>
    private async Task WriteStartedAsync()
    {
        if (_serverSend is { } serverSend)
        {
            await MarkAsync(serverSend ? ServerSendYes : ServerSendNo);
        }

        await MarkAsync(Started);
    }

    /// <summary>Takes the lock (one atomic take, so one of two runs gets it), then renews it. When the lock's store gives no answer, the run
    /// goes on without the lock unless the renewal sees another run hold it (#4300): the per-file checks hold without it.</summary>
    /// <exception cref="InboundEmailUnfinishedException">Another run holds it.</exception>
    public async Task AcquireAsync(CancellationToken ct)
    {
        if (_idempotency is null)
        {
            return;
        }

        try
        {
            if (!await _idempotency.TryAcquireProcessingLockAsync(KeyFor(GraphMessageId), _owner, LockDuration, ct))
            {
                throw NotAcquired();
            }
        }
        catch (ProcessingLockUnavailableException ex)
        {
            // Not the end of the check: the store may be back by now, and the renewal below still stops a run whose lock another holds.
            _logger.LogWarning(ex, "The inbound run's lock could not be asked for.");
        }

        await RenewAsync(ct);
    }

    /// <summary>Renews the lock. A refused renewal stops the run only when another run is seen to hold the lock; a cache fault does
    /// not, because the per-file checks hold without it.</summary>
    /// <exception cref="InboundEmailUnfinishedException">Another run holds it.</exception>
    public async Task RenewAsync(CancellationToken ct)
    {
        if (_idempotency is null
            || await _idempotency.RenewProcessingLockAsync(KeyFor(GraphMessageId), _owner, LockDuration, ct))
        {
            return;
        }

        if (await _idempotency.IsProcessingLockHeldAsync(KeyFor(GraphMessageId), ct) == true)
        {
            throw NotAcquired();
        }

        _logger.LogInformation("The inbound run's lock could not be renewed and nobody else holds it; the run goes on without it.");
    }

    public Task ReleaseAsync() =>
        _idempotency?.ReleaseProcessingLockAsync(KeyFor(GraphMessageId), _owner, CancellationToken.None) ?? Task.CompletedTask;

    private InboundEmailUnfinishedException NotAcquired() => new(InboundEmailUnfinishedReason.LockNotAcquired, CommunicationId);
}
