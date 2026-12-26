using System.Security.Cryptography;
using System.Text;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// #2625: one run of <see cref="IncomingCommunicationProcessor"/> over one mailbox message: the lock it holds and the markers it
/// leaves, both in <see cref="IIdempotencyService"/> and keyed on the Graph message id, so a later delivery knows what is done.
/// </summary>
/// <remarks>
/// The markers and the lock both fail open (a cache fault reads as "no marker" and grants the lock), so neither is the proof that a
/// file is stored: the per-file checks of the storage step hold without them. Without a cache (a bare test host) there is no lock and
/// no marker. No file name is written to the cache: a stored name is hashed (<see cref="FileKey"/>).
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

    /// <summary>The LAST write of a run.</summary>
    internal const string Finished = "finished";

    internal const string Arrived = "arrived";
    internal const string Notified = "notified";
    internal const string Alerted = "alerted";
    internal const string ServerSendYes = "serversend:yes";
    internal const string ServerSendNo = "serversend:no";

    private readonly IIdempotencyService? _idempotency;
    private readonly string _owner;
    private readonly ILogger _logger;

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

    /// <summary>The lock's key, and the prefix of every marker.</summary>
    internal static string KeyFor(string graphMessageId) => $"comm-inbound:{graphMessageId}";

    /// <summary>The key part of one file: its step and its planned stored name, hashed.</summary>
    internal static string FileKey(string step, string storedName) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{step}:{storedName}")));

    internal static string FileMarker(string fileKey) => $"file:{fileKey}";

    /// <summary>An upload of the file was begun, in whatever container.</summary>
    internal static string UploadMarker(string fileKey) => $"container:{fileKey}";

    /// <summary>An upload of the file was begun in <paramref name="driveId"/>.</summary>
    internal static string UploadMarker(string fileKey, string driveId) => UploadMarker(FileKey(fileKey, driveId));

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

    public Task<bool> HasAsync(string marker, CancellationToken ct) =>
        _idempotency?.IsEventProcessedAsync($"{KeyFor(GraphMessageId)}:{marker}", ct) ?? Task.FromResult(false);

    /// <summary>Not cancellable: the work the marker stands for is done.</summary>
    public Task MarkAsync(string marker) =>
        _idempotency?.MarkEventAsProcessedAsync($"{KeyFor(GraphMessageId)}:{marker}", MarkerRetention, CancellationToken.None)
        ?? Task.CompletedTask;

    /// <summary>What an earlier run answered to "is this a send of this server itself"; <see langword="null"/>: not known.</summary>
    public async Task<bool?> ReadServerSendAsync(CancellationToken ct) =>
        await HasAsync(ServerSendYes, ct) ? true
        : await HasAsync(ServerSendNo, ct) ? false
        : null;

    /// <summary>Takes the lock and reads it back: the acquire reads, then writes, so two runs can both be granted it.</summary>
    /// <exception cref="InboundEmailUnfinishedException">Another run holds it.</exception>
    public async Task AcquireAsync(CancellationToken ct)
    {
        if (_idempotency is null)
        {
            return;
        }

        if (!await _idempotency.TryAcquireProcessingLockAsync(KeyFor(GraphMessageId), _owner, LockDuration, ct))
        {
            throw NotAcquired();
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
