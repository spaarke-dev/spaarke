using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Sprk.Bff.Api.Infrastructure.Cache;

namespace Sprk.Bff.Api.Services.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 011 (spec FR-15, FR-02, FR-03, FR-10; ADR-009, ADR-015 (owner D-004), ADR-032).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: ITenantCache and the chat-upload staging in Api/Ai/ChatDocumentEndpoints.cs (DocBinaryResource, 4 h TTL), which is
//     endpoint-private, keyed by chat session (no caller oid) and holds no draft state; McpIdempotency (a retry key over ITenantCache).
//   Extension: this IS the extension: a thin typed wrapper that gives the same cache its own resources, keyed tenant + oid + draft id.
//     Calling the chat code was not possible (private, session-keyed).
//   Cost of doing nothing: staged files, hints and the pre-fill result could not move from spaarke_create_record to the job and the
//     widget (FR-01, FR-03, FR-06), and FR-15a (another caller reads "not found") would have no owner.
// =====================================================================================================================

/// <summary>
/// The draft store: create drafts and update proposals, with their staged files and pre-fill state, in <see cref="ITenantCache"/>
/// (spec FR-15). One owner of how a draft is keyed, bounded, expired, read, updated and deleted; the tools (tasks 023, 024, 026, 042,
/// 043) and the pre-fill job call it and never build a key.
/// </summary>
/// <remarks>
/// <para><b>Keys (ADR-009).</b> Every entry goes through <see cref="ITenantCache"/> with the owner's <c>tid</c> as the tenant and the
/// caller's <c>oid</c> and the draft id inside the resource id, at <see cref="CacheVersion"/>:
/// <c>spaarke:tenant:{tid}:record-draft-meta:{oid}:{draftId}:v1</c> (the metadata), <c>record-draft-file:{oid}:{draftId}:{fileId}</c>
/// (one entry per file, so no value exceeds about 14 MB of JSON), <c>record-draft-idem:{oid}:{sha256(key)}</c> (a retry key's claim,
/// whose value is the draft id) and <c>record-draft-lock:{oid}:{draftId}</c> (a short lock around an update). Another caller or tenant
/// reads a different key, so its read misses: <see cref="RecordDraftOutcome.NotFound"/>, the same result as an unknown id (no
/// "forbidden" answer exists to tell them apart).</para>
/// <para><b>Lifetime.</b> Every entry of a new draft is written with a TTL of exactly 4 hours (<see cref="DraftLifetime"/>, owner
/// D-004). A draft's end of life is fixed at creation (<see cref="RecordDraft.ExpiresAtUtc"/>): an update rewrites the metadata
/// with the TIME LEFT (at most 4 hours), so an update never keeps the metadata alive past the files' expiry or extends the
/// 4 hours ADR-015 approved.</para>
/// <para><b>No authorization is stored (ADR-009 MUST NOT, FR-15d).</b> A draft holds the user's words, the files and the pre-fill result.
/// Whether the caller may create or update is decided again by the commit and save tools every time.</para>
/// <para><b>An unavailable cache is an outcome, never an exception (ADR-032, FR-15e).</b> There is no Null <c>ITenantCache</c>; a
/// Redis fault or a refused write is an exception from the cache. Every method turns it into
/// <see cref="RecordDraftOutcome.Unavailable"/> with <see cref="UnavailableReasonCode"/>. A create that fails part-way removes what it
/// wrote (best effort) before returning. (A caller's own cancellation still throws <see cref="OperationCanceledException"/>.)</para>
/// <para><b>Limits (FR-02).</b> At most 5 files, 10 MB each, 30 MB in all, decoded. The tools enforce them first; the store refuses
/// over-limit input too, with <see cref="RecordDraftOutcome.LimitExceeded"/> and nothing stored. Size check (Redis): the draft's
/// biggest entry is one 10 MB file as base64 JSON (about 13.4 MB); Azure Managed Redis allows values up to 512 MB, and the chat upload
/// already stores 50 MB entries the same way (the task notes record the tier and the capacity arithmetic).</para>
/// <para><b>Retry key (FR-01d, FR-10d).</b> <see cref="CreateAsync"/> with an <see cref="RecordDraftNew.IdempotencyKey"/> writes the
/// draft first and then claims the key with <see cref="ITenantCache.TrySetIfAbsentAsync{T}"/>; a caller that loses the claim removes its
/// own copy and returns the first draft. (A retry that finds the key already pointing at a live draft returns it before writing anything.) A claim therefore only ever points at a fully written draft. The key is hashed; it is
/// never stored or logged. The claim is per caller: the same key from another oid is another draft.</para>
/// <para><b>Updates (<see cref="UpdateAsync"/>).</b> Hints, pre-fill state and proposal are the only parts that change; the id, kind,
/// record type, files and end of life never do. A read, change and write runs under a short lock on the draft (taken and released with
/// <see cref="ITenantCache.TrySetIfAbsentAsync{T}"/> / <see cref="ITenantCache.RemoveIfValueAsync{T}"/>), so the job's stage write
/// and a tool's proposal write cannot overwrite each other: the second waits, reads the first's result and applies its change to it.
/// A lock that cannot be taken within about a second is <see cref="RecordDraftOutcome.Unavailable"/>. Between two updates the rule
/// is last write wins on the parts they both change; <see cref="RecordDraft.Revision"/> counts the writes.</para>
/// <para><b>Logs (ADR-015, NFR-05).</b> A line carries the operation, tenant id, oid and draft id (opaque ids), the file count, the
/// byte total, the outcome and the latency. Never a file name, file content, hint or field value, or the retry key.</para>
/// <para><b>ADR-010.</b> A concrete singleton (<see cref="ITenantCache"/> is one); the cache is the test seam.</para>
/// </remarks>
internal sealed class RecordDraftStore
{
    /// <summary>The reason code of every call the cache failed (FR-15e).</summary>
    internal const string UnavailableReasonCode = "record.draft_store_unavailable";

    /// <summary>The reason code of an unknown, expired or another caller's draft or file.</summary>
    internal const string NotFoundReasonCode = "record.draft_not_found";

    /// <summary>The reason code of more than <see cref="MaxFiles"/> files (FR-02).</summary>
    internal const string TooManyFilesReasonCode = "record.files_too_many";

    /// <summary>The reason code of a file over <see cref="MaxFileBytes"/> or a set over <see cref="MaxTotalBytes"/> (FR-02).</summary>
    internal const string FilesTooLargeReasonCode = "record.files_too_large";

    /// <summary>How long a draft lives (owner D-004; the chat upload's 4 hours).</summary>
    internal static readonly TimeSpan DraftLifetime = TimeSpan.FromHours(4);

    /// <summary>The most files a draft holds.</summary>
    internal const int MaxFiles = 5;

    /// <summary>The most decoded bytes one file holds: 10 MB.</summary>
    internal const long MaxFileBytes = 10L * 1024 * 1024;

    /// <summary>The most decoded bytes a draft's files hold in all: 30 MB.</summary>
    internal const long MaxTotalBytes = 30L * 1024 * 1024;

    /// <summary>The key version of every entry (an explicit constant, ADR-009).</summary>
    internal const int CacheVersion = 1;

    /// <summary>The metadata entry's resource.</summary>
    internal const string MetaResource = "record-draft-meta";

    /// <summary>The file-bytes entries' resource.</summary>
    internal const string FileResource = "record-draft-file";

    /// <summary>The retry-key claim's resource.</summary>
    internal const string IdempotencyResource = "record-draft-idem";

    /// <summary>The update lock's resource.</summary>
    internal const string LockResource = "record-draft-lock";

    private static readonly TimeSpan LockDuration = TimeSpan.FromSeconds(10);
    private const int LockAttempts = 20;
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(50);

    private readonly ITenantCache _cache;
    private readonly ILogger<RecordDraftStore> _logger;
    private readonly TimeProvider _time;

    public RecordDraftStore(ITenantCache cache, ILogger<RecordDraftStore> logger, TimeProvider time)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>
    /// Stores a new draft (its files, then its metadata) and returns it. With a retry key that the owner already used, stores nothing new
    /// and returns the first draft (<see cref="RecordDraftResult{T}.Created"/> <c>false</c>). Files over the limits are
    /// <see cref="RecordDraftOutcome.LimitExceeded"/>; a cache fault is <see cref="RecordDraftOutcome.Unavailable"/> with nothing left behind
    /// (a caller's own cancellation also removes what was written before it rethrows). A draft with files starts with the pre-fill stage
    /// <see cref="RecordPreFillStage.Queued"/>.
    /// </summary>
    public async Task<RecordDraftResult<RecordDraft>> CreateAsync(RecordDraftOwner owner, RecordDraftNew request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(request);
        var sw = Stopwatch.StartNew();
        var files = request.Files;
        var totalBytes = files.Sum(f => (long)f.Content.Length);

        var limit = CheckLimits(files, totalBytes);
        if (limit is not null)
        {
            return Finish<RecordDraft>(RecordDraftResult<RecordDraft>.LimitExceeded(limit), "create", owner, null, files.Count, totalBytes, sw);
        }

        // The retry key is scoped by kind and record type as well as by caller: the same words used for a create and for an update (or for a
        // matter and a project) are different requests and never return each other's draft. Whether the same key with different inputs is a
        // mistake is the tool's to decide (McpIdempotency fingerprints them); the store only answers "the first draft under this key".
        var idemHash = string.IsNullOrEmpty(request.IdempotencyKey) ? null : Hash($"{request.Kind}|{request.RecordType}|{request.IdempotencyKey}");
        var claimId = idemHash is null ? null : IdempotencyCacheId(owner, idemHash);
        if (claimId is not null)
        {
            // The common retry: the key already points at a live draft. Answer it without writing anything.
            var early = await ReadClaimAsync(owner, claimId, ct);
            if (!early.Ok)
            {
                return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "create", owner, null, files.Count, totalBytes, sw, early.Error);
            }

            if (early.Draft is { } first)
            {
                return Finish(RecordDraftResult<RecordDraft>.Ok(first, created: false), "create", owner, first.DraftId, first.Files.Count, first.Files.Sum(f => f.SizeBytes), sw);
            }
        }

        var now = _time.GetUtcNow();
        var writes = new DraftWrites(NewId());
        var draftId = writes.DraftId;
        var descriptors = new List<RecordDraftFile>(files.Count);

        try
        {
            // 1. Files first, one entry each (the chat-upload pattern). Metadata last: a draft is visible only once its files are there.
            foreach (var file in files)
            {
                var fileId = NewId();
                writes.FileIds.Add(fileId); // before the write: a write that committed and then faulted is still rolled back
                var set = await CallAsync(() => _cache.SetAsync(owner.TenantId, FileResource, FileCacheId(owner, draftId, fileId), CacheVersion, file.Content, DraftLifetime, ct: ct), ct);
                if (!set.Ok)
                {
                    await RollbackAsync(owner, writes);
                    return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "create", owner, draftId, files.Count, totalBytes, sw, set.Error);
                }

                descriptors.Add(new RecordDraftFile(
                    fileId,
                    file.Name,
                    string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType,
                    file.Content.LongLength));
            }

            var draft = new RecordDraft(
                draftId,
                request.Kind,
                request.RecordType,
                now,
                now + DraftLifetime,
                Revision: 1,
                request.Hints,
                descriptors,
                PreFill: descriptors.Count > 0 ? new RecordPreFillState(RecordPreFillStage.Queued) : null,
                Proposal: request.Proposal,
                IdempotencyKeyHash: idemHash);

            writes.MetaMaybeWritten = true;
            var meta = await CallAsync(() => _cache.SetAsync(owner.TenantId, MetaResource, MetaCacheId(owner, draftId), CacheVersion, draft, DraftLifetime, ct: ct), ct);
            if (!meta.Ok)
            {
                await RollbackAsync(owner, writes);
                return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "create", owner, draftId, files.Count, totalBytes, sw, meta.Error);
            }

            // 2. The retry key, claimed only now that the draft is whole.
            if (claimId is not null)
            {
                writes.ClaimId = claimId; // from here a rollback also removes the claim, if it holds this draft id
                var claim = await CallAsync(() => _cache.TrySetIfAbsentAsync(owner.TenantId, IdempotencyResource, claimId, CacheVersion, draftId, DraftLifetime, ct: ct), ct);
                if (!claim.Ok)
                {
                    await RollbackAsync(owner, writes);
                    return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "create", owner, draftId, files.Count, totalBytes, sw, claim.Error);
                }

                if (!claim.Value)
                {
                    // Lost the claim: someone (a retry, or an overlapping call) stored the first draft. Drop ours and return theirs.
                    var current = await ReadClaimAsync(owner, claimId, ct);
                    if (!current.Ok)
                    {
                        await RollbackAsync(owner, writes);
                        return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "create", owner, draftId, files.Count, totalBytes, sw, current.Error);
                    }

                    if (current.Draft is { } existing)
                    {
                        await RollbackAsync(owner, writes);
                        return Finish(RecordDraftResult<RecordDraft>.Ok(existing, created: false), "create", owner, existing.DraftId, existing.Files.Count, existing.Files.Sum(f => f.SizeBytes), sw);
                    }

                    // The claim is stale: its draft is gone (evicted, or expired a moment ago). Remove that claim (only while it still names
                    // that draft) and take the key over once; if someone else takes it first the caller retries.
                    if (current.StaleId is { } stale)
                    {
                        var removed = await CallAsync(() => _cache.RemoveIfValueAsync(owner.TenantId, IdempotencyResource, claimId, CacheVersion, stale, ct: ct), ct);
                        if (!removed.Ok)
                        {
                            await RollbackAsync(owner, writes);
                            return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "create", owner, draftId, files.Count, totalBytes, sw, removed.Error);
                        }
                    }

                    var retake = await CallAsync(() => _cache.TrySetIfAbsentAsync(owner.TenantId, IdempotencyResource, claimId, CacheVersion, draftId, DraftLifetime, ct: ct), ct);
                    if (!retake.Ok || !retake.Value)
                    {
                        await RollbackAsync(owner, writes);
                        return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "create", owner, draftId, files.Count, totalBytes, sw, retake.Error);
                    }
                }
            }

            return Finish(RecordDraftResult<RecordDraft>.Ok(draft, created: true), "create", owner, draftId, files.Count, totalBytes, sw);
        }
        catch (OperationCanceledException)
        {
            // The caller gave up (a Copilot call's 30 s limit) part-way through a large stage: do not leave up to 40 MB of entries for 4 hours.
            await RollbackAsync(owner, writes);
            throw;
        }
    }

    /// <summary>
    /// Reads a draft's metadata. An unknown id, another caller's or tenant's draft and an expired draft are all
    /// <see cref="RecordDraftOutcome.NotFound"/>.
    /// </summary>
    public async Task<RecordDraftResult<RecordDraft>> GetAsync(RecordDraftOwner owner, string draftId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var sw = Stopwatch.StartNew();
        if (!IsKeyId(draftId))
        {
            return Finish(RecordDraftResult<RecordDraft>.NotFound(), "get", owner, null, 0, 0, sw);
        }

        var read = await ReadMetaAsync(owner, draftId, ct);
        if (!read.Ok)
        {
            return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "get", owner, draftId, 0, 0, sw, read.Error);
        }

        if (read.Value is not { } draft || draft.ExpiresAtUtc <= _time.GetUtcNow())
        {
            return Finish(RecordDraftResult<RecordDraft>.NotFound(), "get", owner, draftId, 0, 0, sw);
        }

        return Finish(RecordDraftResult<RecordDraft>.Ok(draft), "get", owner, draftId, draft.Files.Count, draft.Files.Sum(f => f.SizeBytes), sw);
    }

    /// <summary>
    /// Reads one staged file's descriptor and bytes. The draft must exist for this owner (a file of an unknown, other caller's or
    /// other tenant's draft is <see cref="RecordDraftOutcome.NotFound"/>).
    /// </summary>
    public async Task<RecordDraftResult<RecordDraftFileContent>> GetFileAsync(RecordDraftOwner owner, string draftId, string fileId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var sw = Stopwatch.StartNew();
        if (!IsKeyId(draftId) || !IsKeyId(fileId))
        {
            return Finish(RecordDraftResult<RecordDraftFileContent>.NotFound(), "get-file", owner, null, 0, 0, sw);
        }

        var meta = await ReadMetaAsync(owner, draftId, ct);
        if (!meta.Ok)
        {
            return Finish(RecordDraftResult<RecordDraftFileContent>.Unavailable(), "get-file", owner, draftId, 0, 0, sw, meta.Error);
        }

        var descriptor = meta.Value is { } draft && draft.ExpiresAtUtc > _time.GetUtcNow()
            ? draft.Files.FirstOrDefault(f => f.FileId == fileId)
            : null;
        if (descriptor is null)
        {
            return Finish(RecordDraftResult<RecordDraftFileContent>.NotFound(), "get-file", owner, draftId, 0, 0, sw);
        }

        var bytes = await CallAsync(() => _cache.GetAsync<byte[]>(owner.TenantId, FileResource, FileCacheId(owner, draftId, fileId), CacheVersion, ct: ct), ct);
        if (!bytes.Ok)
        {
            return Finish(RecordDraftResult<RecordDraftFileContent>.Unavailable(), "get-file", owner, draftId, 1, 0, sw, bytes.Error);
        }

        if (bytes.Value is not { } content)
        {
            return Finish(RecordDraftResult<RecordDraftFileContent>.NotFound(), "get-file", owner, draftId, 1, 0, sw);
        }

        return Finish(RecordDraftResult<RecordDraftFileContent>.Ok(new RecordDraftFileContent(descriptor, content)), "get-file", owner, draftId, 1, content.LongLength, sw);
    }

    /// <summary>
    /// Changes a draft's hints, pre-fill state and proposal: <paramref name="change"/> receives the draft as it is now and returns
    /// the draft to keep; only <see cref="RecordDraft.Hints"/>, <see cref="RecordDraft.PreFill"/> and <see cref="RecordDraft.Proposal"/>
    /// are taken from it (the id, kind, record type, files and end of life never change). Runs under a short lock on the draft, so
    /// two updates apply one after the other and an update cannot write a draft back after a delete; see the class remarks. The metadata
    /// is rewritten with the time the draft has left.
    /// </summary>
    public async Task<RecordDraftResult<RecordDraft>> UpdateAsync(RecordDraftOwner owner, string draftId, Func<RecordDraft, RecordDraft> change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(change);
        var sw = Stopwatch.StartNew();
        if (!IsKeyId(draftId))
        {
            return Finish(RecordDraftResult<RecordDraft>.NotFound(), "update", owner, null, 0, 0, sw);
        }

        var token = NewId();
        var (state, lockError) = await AcquireLockAsync(owner, draftId, token, ct);
        if (state != LockState.Held)
        {
            return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "update", owner, draftId, 0, 0, sw, lockError);
        }

        try
        {
            var read = await ReadMetaAsync(owner, draftId, ct);
            if (!read.Ok)
            {
                return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "update", owner, draftId, 0, 0, sw, read.Error);
            }

            var now = _time.GetUtcNow();
            if (read.Value is not { } current || current.ExpiresAtUtc <= now)
            {
                return Finish(RecordDraftResult<RecordDraft>.NotFound(), "update", owner, draftId, 0, 0, sw);
            }

            var proposed = change(current);
            var next = current with
            {
                Hints = proposed.Hints,
                PreFill = proposed.PreFill,
                Proposal = proposed.Proposal,
                Revision = current.Revision + 1,
            };

            var left = next.ExpiresAtUtc - now;
            var ttl = left < DraftLifetime ? left : DraftLifetime;
            var set = await CallAsync(() => _cache.SetAsync(owner.TenantId, MetaResource, MetaCacheId(owner, draftId), CacheVersion, next, ttl, ct: ct), ct);
            if (!set.Ok)
            {
                return Finish(RecordDraftResult<RecordDraft>.Unavailable(), "update", owner, draftId, next.Files.Count, 0, sw, set.Error);
            }

            return Finish(RecordDraftResult<RecordDraft>.Ok(next), "update", owner, draftId, next.Files.Count, next.Files.Sum(f => f.SizeBytes), sw);
        }
        finally
        {
            await ReleaseLockAsync(owner, draftId, token, warnIfNotHeld: true);
        }
    }

    /// <summary>
    /// Deletes a draft: every file entry, the retry-key claim and the metadata (last, so a delete that fails part-way can be repeated).
    /// <see cref="RecordDraftResult{T}.Value"/> is <c>true</c> when Ok. A draft that is not there for this owner is
    /// <see cref="RecordDraftOutcome.NotFound"/> and nothing is removed. It takes the same lock as <see cref="UpdateAsync"/>, so an update
    /// in flight finishes first and a later one finds nothing: a delete is never undone by a stage write that was already running.
    /// </summary>
    public async Task<RecordDraftResult<bool>> DeleteAsync(RecordDraftOwner owner, string draftId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var sw = Stopwatch.StartNew();
        if (!IsKeyId(draftId))
        {
            return Finish(RecordDraftResult<bool>.NotFound(), "delete", owner, null, 0, 0, sw);
        }

        var token = NewId();
        var (state, lockError) = await AcquireLockAsync(owner, draftId, token, ct);
        if (state != LockState.Held)
        {
            return Finish(RecordDraftResult<bool>.Unavailable(), "delete", owner, draftId, 0, 0, sw, lockError);
        }

        try
        {
            var read = await ReadMetaAsync(owner, draftId, ct);
            if (!read.Ok)
            {
                return Finish(RecordDraftResult<bool>.Unavailable(), "delete", owner, draftId, 0, 0, sw, read.Error);
            }

            if (read.Value is not { } draft)
            {
                return Finish(RecordDraftResult<bool>.NotFound(), "delete", owner, draftId, 0, 0, sw);
            }

            foreach (var file in draft.Files)
            {
                var remove = await CallAsync(() => _cache.RemoveAsync(owner.TenantId, FileResource, FileCacheId(owner, draftId, file.FileId), CacheVersion, ct: ct), ct);
                if (!remove.Ok)
                {
                    return Finish(RecordDraftResult<bool>.Unavailable(), "delete", owner, draftId, draft.Files.Count, 0, sw, remove.Error);
                }
            }

            if (draft.IdempotencyKeyHash is { } hash)
            {
                var release = await CallAsync(() => _cache.RemoveIfValueAsync(owner.TenantId, IdempotencyResource, IdempotencyCacheId(owner, hash), CacheVersion, draftId, ct: ct), ct);
                if (!release.Ok)
                {
                    return Finish(RecordDraftResult<bool>.Unavailable(), "delete", owner, draftId, draft.Files.Count, 0, sw, release.Error);
                }
            }

            var meta = await CallAsync(() => _cache.RemoveAsync(owner.TenantId, MetaResource, MetaCacheId(owner, draftId), CacheVersion, ct: ct), ct);
            if (!meta.Ok)
            {
                return Finish(RecordDraftResult<bool>.Unavailable(), "delete", owner, draftId, draft.Files.Count, 0, sw, meta.Error);
            }

            return Finish(RecordDraftResult<bool>.Ok(true), "delete", owner, draftId, draft.Files.Count, draft.Files.Sum(f => f.SizeBytes), sw);
        }
        finally
        {
            await ReleaseLockAsync(owner, draftId, token, warnIfNotHeld: true);
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static string? CheckLimits(IReadOnlyList<RecordDraftFileInput> files, long totalBytes)
    {
        if (files.Count > MaxFiles)
        {
            return TooManyFilesReasonCode;
        }

        if (files.Any(f => f.Content.LongLength > MaxFileBytes) || totalBytes > MaxTotalBytes)
        {
            return FilesTooLargeReasonCode;
        }

        return null;
    }

    private Task<CacheCall<RecordDraft?>> ReadMetaAsync(RecordDraftOwner owner, string draftId, CancellationToken ct) =>
        CallAsync(() => _cache.GetAsync<RecordDraft>(owner.TenantId, MetaResource, MetaCacheId(owner, draftId), CacheVersion, ct: ct), ct);

    /// <summary>What <see cref="CreateAsync"/> has written so far, so a failure or a cancellation removes all of it.</summary>
    private sealed class DraftWrites(string draftId)
    {
        public string DraftId { get; } = draftId;

        public List<string> FileIds { get; } = [];

        public bool MetaMaybeWritten { get; set; }

        public string? ClaimId { get; set; }
    }

    private readonly record struct ClaimRead(bool Ok, RecordDraft? Draft, string? StaleId, Exception? Error);

    /// <summary>
    /// What a retry key's claim points at: the live draft, or (when the claim names a draft that is gone or expired) its id as
    /// <see cref="ClaimRead.StaleId"/>, or neither when there is no claim.
    /// </summary>
    private async Task<ClaimRead> ReadClaimAsync(RecordDraftOwner owner, string claimId, CancellationToken ct)
    {
        var claimed = await CallAsync(() => _cache.GetAsync<string>(owner.TenantId, IdempotencyResource, claimId, CacheVersion, ct: ct), ct);
        if (!claimed.Ok)
        {
            return new ClaimRead(false, null, null, claimed.Error);
        }

        if (claimed.Value is not { } named)
        {
            return new ClaimRead(true, null, null, null);
        }

        if (!IsKeyId(named))
        {
            return new ClaimRead(true, null, named, null);
        }

        var draft = await ReadMetaAsync(owner, named, ct);
        if (!draft.Ok)
        {
            return new ClaimRead(false, null, null, draft.Error);
        }

        return draft.Value is { } d && d.ExpiresAtUtc > _time.GetUtcNow()
            ? new ClaimRead(true, d, null, null)
            : new ClaimRead(true, null, named, null);
    }

    /// <summary>Removes what a failed, superseded or cancelled create wrote. Best effort and never throws: the draft's TTL ends whatever it misses.</summary>
    private async Task RollbackAsync(RecordDraftOwner owner, DraftWrites writes)
    {
        foreach (var fileId in writes.FileIds)
        {
            await TryRemoveAsync(owner, FileResource, FileCacheId(owner, writes.DraftId, fileId), writes.DraftId);
        }

        if (writes.MetaMaybeWritten)
        {
            await TryRemoveAsync(owner, MetaResource, MetaCacheId(owner, writes.DraftId), writes.DraftId);
        }

        if (writes.ClaimId is { } claimId)
        {
            // Compare-and-delete: only a claim that names THIS draft (it may have committed with its reply lost); never another call's.
            try
            {
                await _cache.RemoveIfValueAsync(owner.TenantId, IdempotencyResource, claimId, CacheVersion, writes.DraftId, ct: CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "RecordDraftStore: rollback could not remove the retry-key claim. TenantId={TenantId} Oid={Oid} DraftId={DraftId}", owner.TenantId, owner.Oid, writes.DraftId);
            }
        }
    }

    private async Task TryRemoveAsync(RecordDraftOwner owner, string resource, string cacheId, string draftId)
    {
        try
        {
            await _cache.RemoveAsync(owner.TenantId, resource, cacheId, CacheVersion, ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "RecordDraftStore: rollback could not remove an entry. TenantId={TenantId} Oid={Oid} DraftId={DraftId} Resource={Resource}", owner.TenantId, owner.Oid, draftId, resource);
        }
    }

    private enum LockState
    {
        Held,
        Busy,
        Faulted,
    }

    /// <summary>
    /// Takes the draft's lock (an atomic set-if-absent holding a token new to this call), waiting about a second for another holder.
    /// A fault leaves nothing behind: a set that committed with its reply lost is removed again, by its own token.
    /// </summary>
    private async Task<(LockState State, Exception? Error)> AcquireLockAsync(RecordDraftOwner owner, string draftId, string token, CancellationToken ct)
    {
        for (var attempt = 0; attempt < LockAttempts; attempt++)
        {
            var take = await CallAsync(() => _cache.TrySetIfAbsentAsync(owner.TenantId, LockResource, MetaCacheId(owner, draftId), CacheVersion, token, LockDuration, ct: ct), ct);
            if (!take.Ok)
            {
                await ReleaseLockAsync(owner, draftId, token, warnIfNotHeld: false);
                return (LockState.Faulted, take.Error);
            }

            if (take.Value)
            {
                return (LockState.Held, null);
            }

            await Task.Delay(LockRetryDelay, _time, ct);
        }

        return (LockState.Busy, null);
    }

    /// <summary>
    /// Releases the lock only while it still holds this call's token (compare-and-delete), so a lock that lapsed is never another call's to
    /// delete. Best effort; a lapse (the update ran longer than the lock) is logged, not silent.
    /// </summary>
    private async Task ReleaseLockAsync(RecordDraftOwner owner, string draftId, string token, bool warnIfNotHeld)
    {
        try
        {
            var released = await _cache.RemoveIfValueAsync(owner.TenantId, LockResource, MetaCacheId(owner, draftId), CacheVersion, token, ct: CancellationToken.None);
            if (!released && warnIfNotHeld)
            {
                _logger.LogWarning("RecordDraftStore: the draft lock lapsed before its holder finished. TenantId={TenantId} Oid={Oid} DraftId={DraftId}", owner.TenantId, owner.Oid, draftId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "RecordDraftStore: could not release the draft lock. TenantId={TenantId} Oid={Oid} DraftId={DraftId}", owner.TenantId, owner.Oid, draftId);
        }
    }

    private readonly record struct CacheCall<T>(bool Ok, T? Value, Exception? Error);

    /// <summary>Runs one cache operation; a fault (anything but the caller's own cancellation) becomes a failed call.</summary>
    private static async Task<CacheCall<T>> CallAsync<T>(Func<Task<T>> op, CancellationToken ct)
    {
        try
        {
            return new CacheCall<T>(true, await op().ConfigureAwait(false), null);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            return new CacheCall<T>(false, default, ex);
        }
    }

    private static async Task<CacheCall<bool>> CallAsync(Func<Task> op, CancellationToken ct)
    {
        try
        {
            await op().ConfigureAwait(false);
            return new CacheCall<bool>(true, true, null);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            return new CacheCall<bool>(false, false, ex);
        }
    }

    private RecordDraftResult<T> Finish<T>(RecordDraftResult<T> result, string operation, RecordDraftOwner owner, string? draftId, int fileCount, long bytes, Stopwatch sw, Exception? error = null)
    {
        var level = result.Outcome == RecordDraftOutcome.Unavailable ? LogLevel.Warning
            : result.Outcome == RecordDraftOutcome.LimitExceeded ? LogLevel.Information
            : LogLevel.Debug;
        if (_logger.IsEnabled(level))
        {
            // Opaque ids, counts, sizes, outcome and latency only (ADR-015, NFR-05): no file name, content, hint or field value.
            _logger.Log(
                level,
                error,
                "RecordDraftStore {Operation}: Outcome={Outcome} Reason={Reason} TenantId={TenantId} Oid={Oid} DraftId={DraftId} Files={FileCount} Bytes={Bytes} ElapsedMs={ElapsedMs}",
                operation,
                result.Outcome,
                result.ReasonCode,
                owner.TenantId,
                owner.Oid,
                draftId,
                fileCount,
                bytes,
                sw.ElapsedMilliseconds);
        }

        return result;
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>A draft or file id the store issued: exactly 32 lower-case hex digits. Anything else cannot name an entry.</summary>
    private static bool IsKeyId(string? value)
    {
        if (value is null || value.Length != 32)
        {
            return false;
        }

        foreach (var c in value)
        {
            if (!(c is >= '0' and <= '9' || c is >= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string MetaCacheId(RecordDraftOwner owner, string draftId) => $"{owner.Oid}:{draftId}";

    private static string FileCacheId(RecordDraftOwner owner, string draftId, string fileId) => $"{owner.Oid}:{draftId}:{fileId}";

    private static string IdempotencyCacheId(RecordDraftOwner owner, string keyHash) => $"{owner.Oid}:{keyHash}";
}
