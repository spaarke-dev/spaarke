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
/// <see cref="EnsureCheckedAsync"/> and leaves out the ones that are <see cref="ChatSessionFile.IsRefused"/>.
/// </summary>
/// <remarks>
/// Checks run while <see cref="PromptShieldChatMiddleware.IsChatPipelineEnabled"/>; a stored result stands. Scoped: within a
/// request each text is read and checked once. ADR-015: logs carry ids and results, never a file name or text.
/// </remarks>
public sealed class SessionFileTextCheck
{
    /// <summary>How many files are checked at the same time.</summary>
    private const int MaxFilesAtOnce = 4;

    /// <summary>How long one read of a session's files spends on checks; the results until then are kept.</summary>
    private static readonly TimeSpan ReadBudget = TimeSpan.FromSeconds(20);

    /// <summary>The stored texts read in this request, by file id.</summary>
    private readonly ConcurrentDictionary<string, string> _storedTexts = new(StringComparer.Ordinal);

    /// <summary>What was answered in this request, by the hash of the text.</summary>
    private readonly ConcurrentDictionary<string, SessionFileCheck?> _answers = new(StringComparer.Ordinal);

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
        $"The assistant cannot use the content of \"{fileName}\". You can still open the file.";

    public static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The result that stands for a text: a refusal of the same text stays, and no answer does not replace a result.</summary>
    public static SessionFileCheck? Merge(SessionFileCheck? stored, SessionFileCheck? found) =>
        found is null || (stored is { State: SessionFileCheckState.Refused } && stored.TextHash == found.TextHash) ? stored : found;

    /// <summary>The stored text of a file as this request read it, so that it is not read again; else null.</summary>
    public string? StoredTextOf(string fileId) => _storedTexts.GetValueOrDefault(fileId);

    /// <summary>Checks a text. Null when there is no result.</summary>
    public async Task<SessionFileCheck?> CheckTextAsync(string text, CancellationToken cancellationToken)
    {
        if (!_isOn)
        {
            return null;
        }

        var hash = HashOf(text);
        if (_answers.TryGetValue(hash, out var answered))
        {
            return answered;
        }

        var result = await _shield!.ScanAsync(new PromptShieldRequest(string.Empty, [text]), cancellationToken).ConfigureAwait(false);
        SessionFileCheckState? state = result switch
        {
            { IsBlocked: true } => SessionFileCheckState.Refused,
            { FailedOpen: false } => SessionFileCheckState.Passed,
            { InputNotAccepted: true } => SessionFileCheckState.NotInFull,
            _ => null,
        };
        return _answers[hash] = state is { } known ? new SessionFileCheck(hash, known) : null;
    }

    /// <summary>
    /// The files with their results, in the same order. A file without one is checked now: its text as the session has it,
    /// else the text of the stored file.
    /// </summary>
    public async Task<IReadOnlyList<ChatSessionFile>> EnsureCheckedAsync(
        string tenantId, string sessionId, IReadOnlyList<ChatSessionFile> files, CancellationToken cancellationToken)
    {
        if (!_isOn || files.All(HasResult))
        {
            return files;
        }

        var found = new SessionFileCheck?[files.Count];
        using var budget = new CancellationTokenSource(ReadBudget, _timeProvider);
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, cancellationToken);
        await Parallel.ForEachAsync(
            Enumerable.Range(0, files.Count).Where(i => !HasResult(files[i])),
            new ParallelOptions { MaxDegreeOfParallelism = MaxFilesAtOnce, CancellationToken = cancellationToken },
            async (i, _) =>
            {
                try
                {
                    if (!limited.IsCancellationRequested
                        && await ReadTextAsync(tenantId, sessionId, files[i], limited.Token).ConfigureAwait(false) is { } text)
                    {
                        found[i] = await CheckTextAsync(text, limited.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(
                        "Session file check ran out of time: SessionId={SessionId}, FileId={FileId}", sessionId, files[i].FileId);
                }
            }).ConfigureAwait(false);

        var results = Enumerable.Range(0, files.Count)
            .Where(i => found[i] is not null)
            .ToDictionary(i => files[i].FileId, i => found[i]!, StringComparer.Ordinal);
        var kept = await KeepAsync(tenantId, sessionId, results).ConfigureAwait(false);
        return files.Select(f => kept.TryGetValue(f.FileId, out var check) ? f with { TextCheck = check } : f).ToList();
    }

    /// <summary>
    /// Whether a text just read again from the stored file may be used: decided by the entry's result when it belongs to this
    /// text, else by a check now.
    /// </summary>
    public async Task<bool> MayUseAsync(
        string tenantId, string sessionId, ChatSessionFile file, string text, CancellationToken cancellationToken)
    {
        if (file.TextCheck is { } known && known.TextHash == HashOf(text))
        {
            return known.State != SessionFileCheckState.Refused;
        }

        if (await CheckTextAsync(text, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return !file.IsRefused;
        }

        var kept = await KeepAsync(
            tenantId, sessionId, new Dictionary<string, SessionFileCheck>(StringComparer.Ordinal) { [file.FileId] = found })
            .ConfigureAwait(false);
        return kept[file.FileId].State != SessionFileCheckState.Refused;
    }

    /// <summary>
    /// Removes what was made from a refused text: the search passages and the cached text. The file itself stays, so it can be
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

    /// <summary>The entry with this result. A refused file keeps nothing that was made from its text.</summary>
    public static ChatSessionFile WithCheck(ChatSessionFile file, SessionFileCheck? found)
    {
        var updated = file with { TextCheck = Merge(file.TextCheck, found) };
        return updated.IsRefused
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
            if (check.State == SessionFileCheckState.Refused)
            {
                await RemoveTextCopiesAsync(tenantId, sessionId, fileId, passages.GetValueOrDefault(fileId)).ConfigureAwait(false);
            }
        }

        return kept;
    }
}
