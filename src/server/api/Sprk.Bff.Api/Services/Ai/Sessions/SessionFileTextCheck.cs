using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.Safety;

namespace Sprk.Bff.Api.Services.Ai.Sessions;

/// <summary>
/// The prompt check of the text of session files. A text is checked once: at the upload, before it goes to any store, or at
/// the first read of a file that came in without text. The result is kept on the file's entry in the session, with the hash
/// of the text it belongs to. Everything that hands a file's text to a model gets its files through
/// <see cref="EnsureCheckedAsync"/> and leaves out the ones that are <see cref="ChatSessionFile.IsNotUsable"/> or
/// <see cref="ChatSessionFile.IsNotReached"/>.
/// </summary>
/// <remarks>
/// Checks run while <see cref="PromptShieldChatMiddleware.IsChatPipelineEnabled"/>; a stored result stands. Scoped: within a
/// request each text is read and checked once, and all checks share one time limit. ADR-015: logs carry ids and results, never a file name or text.
/// </remarks>
public sealed class SessionFileTextCheck
{
    /// <summary>How many files are checked at the same time.</summary>
    private const int MaxFilesAtOnce = 4;

    /// <summary>
    /// How long one request starts checks at a read. A check that was started is finished, so every read gets further: its
    /// results are kept, and the next read starts with the files that were not reached.
    /// </summary>
    internal static readonly TimeSpan ReadTimeLimit = TimeSpan.FromSeconds(20);

    /// <summary>The stored texts read in this request, by file id.</summary>
    private readonly ConcurrentDictionary<string, string> _storedTexts = new(StringComparer.Ordinal);

    /// <summary>The checks of this request, running or done, by the hash of the text.</summary>
    private readonly ConcurrentDictionary<string, Lazy<Task<SessionFileCheck?>>> _checks = new(StringComparer.Ordinal);

    /// <summary>When the first read of this request that needed a check began.</summary>
    private readonly Lazy<long> _readStarted;

    private readonly IPromptShieldService? _shield;
    private readonly ChatSessionManager _sessionManager;
    private readonly SessionFileRehydrationService? _rehydration;
    private readonly RagIndexingPipeline? _indexingPipeline;
    private readonly ITenantCache _cache;
    private readonly ILogger<SessionFileTextCheck> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly bool _isOn;

    public SessionFileTextCheck(
        IConfiguration configuration,
        IPromptShieldService? shield,
        ChatSessionManager sessionManager,
        SessionFileRehydrationService? rehydration,
        RagIndexingPipeline? indexingPipeline,
        ITenantCache cache,
        ILogger<SessionFileTextCheck> logger,
        TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _readStarted = new Lazy<long>(_timeProvider.GetTimestamp);
        _shield = shield;
        _sessionManager = sessionManager;
        _rehydration = rehydration;
        _indexingPipeline = indexingPipeline;
        _cache = cache;
        _logger = logger;
        _isOn = shield is not null && PromptShieldChatMiddleware.IsChatPipelineEnabled(configuration);
    }

    /// <summary>What the person and the model are told of a refused file. The same for every file, without a reason.</summary>
    public static string RefusedNote(string fileName) =>
        $"The assistant cannot use the content of \"{ModelFileName.Of(fileName)}\". You can still open the file.";

    /// <summary>What the person and the model are told of a file whose text could not be checked in full.</summary>
    public static string NotInFullNote(string fileName) =>
        $"The text of \"{ModelFileName.Of(fileName)}\" could not be checked in full, for example because it is very long, so the assistant does not use it. "
        + "You can still open the file, or add the part you need as a smaller file.";

    /// <summary>What the person and the model are told of a file that this read did not reach.</summary>
    public static string NotReachedNote(string fileName) =>
        $"\"{ModelFileName.Of(fileName)}\" was not read this time and is not part of this answer. Ask again to include it.";

    /// <summary>The note of a file that is left out.</summary>
    public static string LeftOutNote(string fileName, SessionFileUse why) => why switch
    {
        SessionFileUse.NotReached => NotReachedNote(fileName),
        SessionFileUse.NotInFull => NotInFullNote(fileName),
        _ => RefusedNote(fileName),
    };

    /// <summary>Whether the text of a file from <see cref="EnsureCheckedAsync"/> may be used, and if not, why.</summary>
    public static SessionFileUse UseOf(ChatSessionFile file) =>
        file.IsNotReached ? SessionFileUse.NotReached : UseOf(file.TextCheck);

    public static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The result that stands for a text: a refusal of the same text stays, and no answer does not replace a result.</summary>
    public static SessionFileCheck? Merge(SessionFileCheck? stored, SessionFileCheck? found) =>
        found is null || (stored is { State: SessionFileCheckState.Refused } && stored.TextHash == found.TextHash) ? stored : found;

    /// <summary>The stored text of a file as this request read it, so that it is not read again; else null.</summary>
    public string? StoredTextOf(string fileId) => _storedTexts.GetValueOrDefault(fileId);

    /// <summary>
    /// Checks a text. Null when there is no result. Callers with the same text share one check: it runs on when one of them is
    /// cancelled, within the time limits of the service.
    /// </summary>
    public async Task<SessionFileCheck?> CheckTextAsync(string text, CancellationToken cancellationToken)
    {
        if (!_isOn)
        {
            return null;
        }

        var hash = HashOf(text);
        var check = _checks.GetOrAdd(hash, _ => new Lazy<Task<SessionFileCheck?>>(() => ScanAsync(hash, text)));
        try
        {
            return await check.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch when (check.Value.IsFaulted || check.Value.IsCanceled)
        {
            _checks.TryRemove(KeyValuePair.Create(hash, check));
            throw;
        }
    }

    private async Task<SessionFileCheck?> ScanAsync(string hash, string text)
    {
        var result = await _shield!.ScanAsync(new PromptShieldRequest(string.Empty, [text]), CancellationToken.None).ConfigureAwait(false);
        SessionFileCheckState? state = result switch
        {
            { IsBlocked: true } => SessionFileCheckState.Refused,
            { FailedOpen: false } => SessionFileCheckState.Passed,
            { InputNotAccepted: true } => SessionFileCheckState.NotInFull,
            _ => null,
        };
        return state is { } known ? new SessionFileCheck(hash, known) : null;
    }

    /// <summary>
    /// The files with their results, in the same order. A file without one is checked now: its text as the session has it,
    /// else the text of the stored file. A file that the time limit did not reach is marked
    /// <see cref="ChatSessionFile.IsNotReached"/>.
    /// </summary>
    public async Task<IReadOnlyList<ChatSessionFile>> EnsureCheckedAsync(
        string tenantId, string sessionId, IReadOnlyList<ChatSessionFile> files, CancellationToken cancellationToken)
    {
        if (!_isOn || files.All(HasResult))
        {
            return files;
        }

        var found = new SessionFileCheck?[files.Count];
        var notReached = new bool[files.Count];
        IReadOnlyDictionary<string, SessionFileCheck> kept;
        try
        {
            await Parallel.ForEachAsync(
                Enumerable.Range(0, files.Count).Where(i => !HasResult(files[i])),
                new ParallelOptions { MaxDegreeOfParallelism = MaxFilesAtOnce, CancellationToken = cancellationToken },
                async (i, token) =>
                {
                    if (IsTimeUp())
                    {
                        notReached[i] = true;
                        return;
                    }

                    try
                    {
                        if (await ReadTextAsync(tenantId, sessionId, files[i], token).ConfigureAwait(false) is { } text)
                        {
                            found[i] = await CheckTextAsync(text, token).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        _logger.LogWarning(
                            "Session file check timed out: SessionId={SessionId}, FileId={FileId}", sessionId, files[i].FileId);
                    }
                }).ConfigureAwait(false);
        }
        finally
        {
            // Also when the request was cancelled, so that the next read does not start over.
            kept = await KeepAsync(
                tenantId, sessionId,
                Enumerable.Range(0, files.Count)
                    .Where(i => found[i] is not null)
                    .ToDictionary(i => files[i].FileId, i => found[i]!, StringComparer.Ordinal)).ConfigureAwait(false);
        }

        var left = notReached.Count(n => n);
        if (left > 0)
        {
            _logger.LogInformation(
                "Session file check stopped at the time limit: SessionId={SessionId}, NotReached={NotReached}", sessionId, left);
        }

        return files
            .Select((f, i) => kept.TryGetValue(f.FileId, out var check) ? f with { TextCheck = check }
                : notReached[i] && !f.IsNotUsable ? f with { IsNotReached = true }
                : f)
            .ToList();
    }

    private bool IsTimeUp() => _timeProvider.GetElapsedTime(_readStarted.Value) >= ReadTimeLimit;

    /// <summary>
    /// Whether a text just read again from the stored file may be used: decided by the entry's result when it belongs to this
    /// text, else by a check now, when the time limit of the request allows one.
    /// </summary>
    public async Task<SessionFileUse> MayUseAsync(
        string tenantId, string sessionId, ChatSessionFile file, string text, CancellationToken cancellationToken)
    {
        if (file.TextCheck is { } known && known.TextHash == HashOf(text))
        {
            return UseOf(known);
        }

        if (_isOn && !_checks.ContainsKey(HashOf(text)) && IsTimeUp())
        {
            return file.IsNotUsable ? UseOf(file.TextCheck) : SessionFileUse.NotReached;
        }

        if (await CheckTextAsync(text, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return UseOf(file.TextCheck);
        }

        var kept = await KeepAsync(
            tenantId, sessionId, new Dictionary<string, SessionFileCheck>(StringComparer.Ordinal) { [file.FileId] = found })
            .ConfigureAwait(false);
        return UseOf(kept[file.FileId]);
    }

    private static SessionFileUse UseOf(SessionFileCheck? check) => check?.State switch
    {
        SessionFileCheckState.Refused => SessionFileUse.Refused,
        SessionFileCheckState.NotInFull => SessionFileUse.NotInFull,
        _ => SessionFileUse.Allowed,
    };

    /// <summary>
    /// Removes what was made from a text that is not used: the search passages and the cached text. The file itself stays, so it can be
    /// opened. Best effort: the readers go by the result on the entry.
    /// </summary>
    /// <param name="passageCount">How many passages the entry named; they are removed by id, before the search for others.</param>
    public async Task RemoveTextCopiesAsync(string tenantId, string sessionId, string fileId, int passageCount)
    {
        try
        {
            await _cache.RemoveAsync(
                tenantId, SessionUploadCacheKeys.TextResource, SessionUploadCacheKeys.CacheId(sessionId, fileId),
                SessionUploadCacheKeys.Version, ct: CancellationToken.None).ConfigureAwait(false);
            if (_indexingPipeline is not null)
            {
                await _indexingPipeline.DeleteSessionFileChunksAsync(
                        fileId, tenantId, sessionId, CancellationToken.None, justWrittenChunkCount: passageCount)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Text copies of a session file not removed: SessionId={SessionId}, FileId={FileId}, Fault={Fault}",
                sessionId, fileId, ex.GetType().Name);
        }
    }

    /// <summary>The entry with this result. A file that is not used keeps nothing that was made from its text.</summary>
    public static ChatSessionFile WithCheck(ChatSessionFile file, SessionFileCheck? found)
    {
        var updated = file with { TextCheck = Merge(file.TextCheck, found) };
        return updated.IsNotUsable
            ? updated with
            {
                ExtractedText = null,
                SummaryText = null,
                ClassifiedDocType = null,
                ClassifiedConfidence = null,
                Sections = [],
                TableMetadata = [],
                Citations = [],
            }
            : updated;
    }

    public static int PassageCount(ChatSessionFile file) =>
        file.SearchDocumentIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;

    private static bool HasResult(ChatSessionFile file) =>
        file.TextCheck is { } check
        && (string.IsNullOrWhiteSpace(file.ExtractedText) || check.TextHash == HashOf(file.ExtractedText));

    private async Task<string?> ReadTextAsync(
        string tenantId, string sessionId, ChatSessionFile file, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(file.ExtractedText))
        {
            return file.ExtractedText;
        }

        if (StoredTextOf(file.FileId) is { } known)
        {
            return known;
        }

        if (_rehydration is null)
        {
            return null;
        }

        var read = await _rehydration.ReadStoredTextAsync(tenantId, sessionId, file, cancellationToken).ConfigureAwait(false);
        return read.ExtractedText is { } text ? _storedTexts[file.FileId] = text : null;
    }

    /// <summary>Puts the results on the entries of the session as it is stored now, and returns the ones that stand.</summary>
    private async Task<IReadOnlyDictionary<string, SessionFileCheck>> KeepAsync(
        string tenantId, string sessionId, IReadOnlyDictionary<string, SessionFileCheck> found)
    {
        if (found.Count == 0)
        {
            return found;
        }

        var kept = new Dictionary<string, SessionFileCheck>(found, StringComparer.Ordinal);
        var passages = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            var stored = await _sessionManager.GetSessionToSaveAsync(tenantId, sessionId, CancellationToken.None).ConfigureAwait(false);
            var files = (stored.UploadedFiles ?? [])
                .Select(f => found.TryGetValue(f.FileId, out var check) ? WithCheck(f, check) : f)
                .ToList();
            foreach (var file in files.Where(f => found.TryGetValue(f.FileId, out var check) && f.TextCheck?.TextHash == check.TextHash))
            {
                kept[file.FileId] = file.TextCheck!;
                passages[file.FileId] = PassageCount(file);
            }

            await _sessionManager.UpdateSessionCacheAsync(stored with { UploadedFiles = files }, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Results of the file check not saved: SessionId={SessionId}, Files={FileCount}, Fault={Fault}",
                sessionId, found.Count, ex.GetType().Name);
        }

        foreach (var (fileId, check) in kept)
        {
            _logger.LogInformation(
                "Session file checked: SessionId={SessionId}, FileId={FileId}, State={State}", sessionId, fileId, check.State);
            if (UseOf(check) != SessionFileUse.Allowed)
            {
                await RemoveTextCopiesAsync(tenantId, sessionId, fileId, passages.GetValueOrDefault(fileId)).ConfigureAwait(false);
            }
        }

        return kept;
    }
}

/// <summary>What <see cref="SessionFileTextCheck.MayUseAsync"/> says of a text.</summary>
public enum SessionFileUse
{
    Allowed,
    Refused,

    /// <summary>The text could not be checked in full.</summary>
    NotInFull,

    /// <summary>The time limit of the request came before the check. The text is not used now; the next read asks again.</summary>
    NotReached,
}
