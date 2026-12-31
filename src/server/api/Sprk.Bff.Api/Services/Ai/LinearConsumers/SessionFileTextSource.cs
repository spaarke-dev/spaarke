using System.Collections.ObjectModel;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Sessions;

namespace Sprk.Bff.Api.Services.Ai.LinearConsumers;

/// <summary>
/// Fetches the extracted text for a set of chat-session-uploaded files from the
/// <c>spaarke-session-files</c> Azure AI Search index and concatenates it into a
/// single string suitable for a prompted-executor consumer (e.g., the summarize dispatch path).
/// </summary>
/// <remarks>
/// R7 Wave 12.3 (2026-07-02). The chat-summarize consumer needs text from files
/// uploaded into a chat session — the source of truth is the session-files RAG
/// index (see architecture §5.2.1). This mirrors the retrieval pattern in
/// <see cref="Sprk.Bff.Api.Services.Ai.Handlers.RecallSessionFileHandler"/> but
/// pulls ALL chunks for the target files rather than a top-K subset.
/// </remarks>
public interface ISessionFileTextSource
{
    /// <summary>
    /// Retrieves + concatenates the extracted text for the specified session files.
    /// </summary>
    /// <param name="tenantId">Tenant claim (ADR-014).</param>
    /// <param name="sessionId">Chat session id.</param>
    /// <param name="files">The session-file records to summarize. Each carries a
    /// <see cref="ChatSessionFile.SearchDocumentIdsCsv"/> enumerating the chunk ids
    /// that own its content.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// Concatenated text (chunks ordered by fileId → chunkIndex) plus a display
    /// name suitable for logging.
    /// </returns>
    Task<SessionFileText> FetchAsync(
        string tenantId,
        string sessionId,
        IReadOnlyList<ChatSessionFile> files,
        CancellationToken cancellationToken);
}

/// <summary>Result of <see cref="ISessionFileTextSource.FetchAsync"/>.</summary>
public sealed record SessionFileText
{
    /// <summary>Concatenated extracted text. Empty when no chunks resolved.</summary>
    public string ExtractedText { get; init; } = string.Empty;

    /// <summary>
    /// Display label — first file name when a single file is present, or
    /// "session-files-combined" for multi-file input. Passed to
    /// the consuming pipeline for logging + prompt substitution.
    /// </summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>Total chunks resolved across all files (observability).</summary>
    public int ChunkCount { get; init; }

    /// <summary>What to tell the person when there is no text because the assistant does not use these files; else null.</summary>
    public string? LeftOutNote { get; init; }

    /// <summary>
    /// The asked-for files whose text is not in <see cref="ExtractedText"/>, by id, each with the use this call found for it;
    /// <see cref="SessionFileUse.Allowed"/> is a file without text to read.
    /// </summary>
    public IReadOnlyDictionary<string, SessionFileUse> UnusedFiles { get; init; } =
        ReadOnlyDictionary<string, SessionFileUse>.Empty;
}

/// <summary>
/// <see cref="ISessionFileTextSource"/> implementation backed by
/// <see cref="IRagService"/> session-scoped search.
/// </summary>
public sealed class SessionFileTextSource : ISessionFileTextSource
{
    /// <summary>
    /// Per-file <c>TopK</c> upper bound. Session files are typically ≤50 chunks
    /// (per <c>RagIndexingPipeline</c> chunking config); 200 covers the tail while
    /// keeping the search cost bounded.
    /// </summary>
    private const int MaxChunksPerFile = 200;

    /// <summary>
    /// Broad wildcard-style query. Session-scoped searches AND with
    /// <c>sessionId eq '...'</c>, so this returns every chunk for the session
    /// regardless of textual match. Using a common word ("the") + all-toggles
    /// yields consistent recall across languages without hitting the semantic
    /// ranker's "no matches" degenerate path.
    /// </summary>
    private const string RetrieveAllQuery = "the";

    private readonly IRagService _ragService;
    private readonly SessionFileTextCheck _textCheck;
    private readonly ILogger<SessionFileTextSource> _logger;

    // spaarkeai-compose-r8 FR-B02 (task 061) — lazy re-index from the durable byte copy. OPTIONAL with a
    // default so existing unit tests construct this type unchanged; DI registers
    // SessionFileRehydrationService unconditionally (AiPersistenceModule), so production always supplies
    // one. Null means "no durable recovery", i.e. exactly the pre-task-061 behaviour.
    private readonly SessionFileRehydrationService? _rehydration;

    public SessionFileTextSource(
        IRagService ragService,
        SessionFileTextCheck textCheck,
        ILogger<SessionFileTextSource> logger,
        SessionFileRehydrationService? rehydration = null)
    {
        _ragService = ragService;
        _textCheck = textCheck;
        _logger = logger;
        _rehydration = rehydration;
    }

    public async Task<SessionFileText> FetchAsync(
        string tenantId,
        string sessionId,
        IReadOnlyList<ChatSessionFile> files,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(files);

        if (files.Count == 0)
        {
            return new SessionFileText { DisplayName = "session-files-empty" };
        }

        // Before any text is read: from the entry, the index or the stored copy.
        files = await _textCheck.EnsureCheckedAsync(tenantId, sessionId, files, cancellationToken).ConfigureAwait(false);
        var leftOut = files.Where(f => SessionFileTextCheck.UseOf(f) != SessionFileUse.Allowed).ToList();
        if (leftOut.Count == 0)
        {
            return await ReadUsableFilesAsync(tenantId, sessionId, files, cancellationToken).ConfigureAwait(false);
        }

        var usable = files.Except(leftOut).ToList();
        var text = usable.Count == 0
            ? new SessionFileText { DisplayName = files[0].FileName }
            : await ReadUsableFilesAsync(tenantId, sessionId, usable, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text.ExtractedText))
        {
            return text with { LeftOutNote = NoteFor(leftOut.Select(f => (f.FileName, SessionFileTextCheck.UseOf(f)))) };
        }

        // Named in the text, so a summary never leaves a file out in silence.
        var head = usable.Count == 1 ? $"=== File: {ModelFileName.Of(usable[0].FileName)} ===\n" : string.Empty;
        var left = string.Concat(leftOut.Select(f => $"\n\n=== File: {ModelFileName.Of(f.FileName)} ===\n{LeftOutFileText(SessionFileTextCheck.UseOf(f))}"));
        return text with
        {
            ExtractedText = head + text.ExtractedText + left,
            DisplayName = "session-files-combined",
            UnusedFiles = text.UnusedFiles
                .Concat(leftOut.Select(f => KeyValuePair.Create(f.FileId, SessionFileTextCheck.UseOf(f))))
                .ToDictionary(StringComparer.Ordinal),
        };
    }

    /// <summary>Stands in a combined text for a file the assistant does not use.</summary>
    private static string LeftOutFileText(SessionFileUse why) => why switch
    {
        SessionFileUse.NotReached => "[This file was not read this time and is not part of this answer. Say so to the user.]",
        SessionFileUse.NotInFull =>
            "[The text of this file could not be checked in full, so it is not part of this answer. Say so to the user.]",
        _ => "[The assistant cannot use the content of this file.]",
    };

    private static string NoteFor(IEnumerable<(string FileName, SessionFileUse Why)> leftOut) =>
        string.Join(" ", leftOut.Select(f => SessionFileTextCheck.LeftOutNote(f.FileName, f.Why)));

    private async Task<SessionFileText> ReadUsableFilesAsync(
        string tenantId, string sessionId, IReadOnlyList<ChatSessionFile> files, CancellationToken cancellationToken)
    {
        // R7 Wave 12.3 Phase 12.3a UAT fix (2026-07-03): PREFER inline ExtractedText.
        // At upload time ChatDocumentEndpoints now persists the extracted text on each
        // ChatSessionFile record (same text fed into the RAG indexing pipeline). Reading
        // it here bypasses the Azure AI Search index-catchup race that caused summarize
        // to fail when users typed "summarize this document" within seconds of upload.
        // Pattern mirrors WorkspaceFileEndpoints which has read text directly all along.
        var allHaveInlineText = files.All(f => !string.IsNullOrWhiteSpace(f.ExtractedText));
        if (allHaveInlineText)
        {
            var inlineText = files.Count == 1
                ? files[0].ExtractedText!
                : BuildMultiFileInlineText(files);
            var inlineDisplayName = files.Count == 1
                ? files[0].FileName
                : "session-files-combined";
            _logger.LogInformation(
                "SessionFileTextSource: read {FileCount} file(s) inline ({TextChars} chars, no RAG hop). SessionId={SessionId}",
                files.Count, inlineText.Length, sessionId);
            return new SessionFileText
            {
                ExtractedText = inlineText,
                DisplayName = inlineDisplayName,
                ChunkCount = 0,
            };
        }

        // Fallback: at least one file lacks inline text (pre-persistence sessions from
        // before this fix deployed). Use the legacy RAG-based path so existing sessions
        // don't break mid-flight.
        _logger.LogInformation(
            "SessionFileTextSource: {InlineCount}/{TotalCount} file(s) have inline text — falling back to RAG for the rest. SessionId={SessionId}",
            files.Count(f => !string.IsNullOrWhiteSpace(f.ExtractedText)), files.Count, sessionId);

        // Build allowed-chunk-id set from every target file's SearchDocumentIdsCsv.
        var allowedChunkIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            allowedChunkIds.UnionWith(ChunkIds(file));
        }

        if (allowedChunkIds.Count == 0)
        {
            _logger.LogWarning(
                "SessionFileTextSource: session {SessionId} had {FileCount} files but no chunk ids in SearchDocumentIdsCsv — nothing to search.",
                sessionId, files.Count);
            return await ReadEachFileAsync(tenantId, sessionId, files, [], cancellationToken).ConfigureAwait(false);
        }

        // Session-scoped RAG search. TopK sized to cover the union of file chunks
        // (each file ≤ MaxChunksPerFile). MinScore=0 disables score filtering so
        // low-relevance chunks (e.g., appendices) still surface.
        var topK = Math.Min(MaxChunksPerFile * files.Count, 500);
        var options = new RagSearchOptions
        {
            TenantId = tenantId,
            SessionId = sessionId,
            SessionFileIds = files.Select(f => f.FileId).ToList(),
            TopK = topK,
            MinScore = 0f,
            UseSemanticRanking = false,
            UseVectorSearch = false,
            UseKeywordSearch = true,
        };

        RagSearchResponse response;
        try
        {
            response = await _ragService
                .SearchAsync(RetrieveAllQuery, options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "SessionFileTextSource: session-scoped RAG search failed. TenantId={TenantId} SessionId={SessionId}",
                tenantId, sessionId);
            throw new InvalidOperationException(
                "Session-file text retrieval failed. See inner exception.", ex);
        }

        // Post-filter to just the allowed chunk ids, group by DocumentId (each
        // file maps to a distinct DocumentId in the session-files index), then
        // sort within each group by ChunkIndex to preserve document order.
        var chunks = response.Results
            .Where(r => allowedChunkIds.Contains(r.Id))
            .GroupBy(r => r.DocumentId ?? r.DocumentName ?? string.Empty)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .SelectMany(g => g.OrderBy(r => r.ChunkIndex))
            .ToList();

        // Not every file has chunks: the index lost them (FR-B02), a rebuild or a new upload put back one file only (#470), or a file just
        // uploaded is not searchable yet. Then every file gives its own text: inline, else its chunks, else the durable copy.
        if (!files.All(f => ChunkIds(f).Any(id => chunks.Exists(c => c.Id == id))))
        {
            return await ReadEachFileAsync(tenantId, sessionId, files, chunks, cancellationToken).ConfigureAwait(false);
        }

        // Concatenate. For multi-file, prefix each file's block with a header so
        // the LLM can reference file boundaries in the summary.
        var text = files.Count == 1
            ? string.Join("\n\n", chunks.Select(c => c.Content))
            : BuildMultiFileText(chunks, files);

        var displayName = files.Count == 1
            ? files[0].FileName
            : "session-files-combined";

        _logger.LogInformation(
            "SessionFileTextSource: retrieved {ChunkCount} chunks across {FileCount} file(s) ({TextChars} chars). SessionId={SessionId}",
            chunks.Count, files.Count, text.Length, sessionId);

        return new SessionFileText
        {
            ExtractedText = text,
            DisplayName = displayName,
            ChunkCount = chunks.Count,
        };
    }

    /// <summary>
    /// Concatenate inline <see cref="ChatSessionFile.ExtractedText"/> across multiple
    /// files with per-file headers matching the RAG-based <see cref="BuildMultiFileText"/>
    /// output shape. This keeps the SUM-CHAT@v1 prompt's file-boundary references stable
    /// regardless of whether text came inline or from RAG.
    /// </summary>

    /// <summary>
    /// The text of every file from where it can be had. The durable copy (FR-B02) comes last, because it costs a re-extraction per file; its
    /// text is used directly, because the index it rebuilds is not searchable at once. A file without any text is named as unreadable, so a
    /// summary never leaves one out in silence; when no file has text, the result is empty.
    /// </summary>
    private async Task<SessionFileText> ReadEachFileAsync(
        string tenantId,
        string sessionId,
        IReadOnlyList<ChatSessionFile> files,
        IReadOnlyList<RagSearchResult> chunks,
        CancellationToken cancellationToken)
    {
        var read = new List<ChatSessionFile>(files.Count);
        var leftOut = new List<(string FileName, SessionFileUse Why)>();
        var unused = new Dictionary<string, SessionFileUse>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var text = file.ExtractedText;
            SessionFileUse? leftOutAs = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                var ids = ChunkIds(file);
                text = string.Join("\n\n", chunks.Where(c => ids.Contains(c.Id)).Select(c => c.Content));
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                var rebuilt = await TryRehydrateAsync(tenantId, sessionId, file, cancellationToken).ConfigureAwait(false);
                text = rebuilt?.ExtractedText;
                if (rebuilt?.Outcome == SessionFileRehydrationOutcome.LeftOut)
                {
                    leftOut.Add((file.FileName, rebuilt.Use));
                    leftOutAs = rebuilt.Use;
                    text = files.Count > 1 ? LeftOutFileText(rebuilt.Use) : null;
                }
            }
            if (leftOutAs is not null || string.IsNullOrWhiteSpace(text))
            {
                unused[file.FileId] = leftOutAs ?? SessionFileUse.Allowed;
            }
            read.Add(file with { ExtractedText = text });
        }

        var unreadable = read.Count(f => string.IsNullOrWhiteSpace(f.ExtractedText));
        _logger.LogInformation(
            "SessionFileTextSource: read {FileCount} file(s) one by one, {ChunkCount} chunks, {UnreadableCount} without text. SessionId={SessionId}",
            files.Count, chunks.Count, unreadable, sessionId);
        if (leftOut.Count > 0 && unreadable + (files.Count > 1 ? leftOut.Count : 0) == read.Count)
        {
            return new SessionFileText { DisplayName = files[0].FileName, LeftOutNote = NoteFor(leftOut) };
        }
        if (unreadable == read.Count)
        {
            return new SessionFileText { DisplayName = files[0].FileName };
        }

        return new SessionFileText
        {
            ExtractedText = read.Count == 1
                ? read[0].ExtractedText!
                : BuildMultiFileInlineText(read
                    .Select(f => string.IsNullOrWhiteSpace(f.ExtractedText) ? f with { ExtractedText = UnreadableFileText } : f)
                    .ToList()),
            DisplayName = read.Count == 1 ? read[0].FileName : "session-files-combined",
            ChunkCount = chunks.Count,
            UnusedFiles = unused,
        };
    }

    /// <summary>Rebuilds one file from its durable byte copy (FR-B02); null when that is not possible.</summary>
    private async Task<SessionFileRehydrationResult?> TryRehydrateAsync(
        string tenantId, string sessionId, ChatSessionFile file, CancellationToken cancellationToken)
    {
        if (_rehydration is null || !_rehydration.IsAvailable)
        {
            return null;
        }

        try
        {
            var result = await _rehydration.RehydrateAsync(
                tenantId, sessionId, file,
                (text, ct) => _textCheck.MayUseAsync(tenantId, sessionId, file, text, ct),
                _textCheck.StoredTextOf(file.FileId),
                cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(result.ExtractedText))
            {
                _logger.LogInformation(
                    "SessionFileTextSource: no durable text recovered for FileId={FileId}. Outcome={Outcome}",
                    file.FileId, result.Outcome);
            }
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "SessionFileTextSource: lazy re-index threw for FileId={FileId}: {ErrorType}",
                file.FileId, ex.GetType().Name);
            return null;
        }
    }

    private const string UnreadableFileText = "[The text of this file could not be read.]";

    private static string[] ChunkIds(ChatSessionFile file)
        => (file.SearchDocumentIdsCsv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static string BuildMultiFileInlineText(IReadOnlyList<ChatSessionFile> files)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < files.Count; i++)
        {
            if (i > 0) sb.AppendLine();
            sb.AppendLine($"=== File: {ModelFileName.Of(files[i].FileName)} ===");
            sb.AppendLine(files[i].ExtractedText ?? string.Empty);
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Concatenate chunks with per-file headers so the LLM can distinguish file
    /// boundaries in its summary (satisfies the SUM-CHAT@v1 prompt's
    /// "references file names when distinguishing multi-file content" rule).
    /// </summary>
    private static string BuildMultiFileText(
        IReadOnlyList<RagSearchResult> chunks,
        IReadOnlyList<ChatSessionFile> files)
    {
        // Map DocumentId (or DocumentName) → user-facing file name from the manifest.
        var fileNameByDocId = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            foreach (var chunkId in (file.SearchDocumentIdsCsv ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // The chunk id pattern is "{documentId}_s_{index}" (see
                // ChatDocumentEndpoints §upload + RagIndexingPipeline). Strip the
                // suffix to recover the DocumentId key.
                var underscoreIdx = chunkId.IndexOf("_s_", StringComparison.Ordinal);
                if (underscoreIdx > 0)
                {
                    var docId = chunkId[..underscoreIdx];
                    fileNameByDocId[docId] = file.FileName;
                }
            }
        }

        var sb = new System.Text.StringBuilder();
        string? currentGroupKey = null;
        foreach (var chunk in chunks)
        {
            var key = chunk.DocumentId ?? chunk.DocumentName ?? string.Empty;
            if (key != currentGroupKey)
            {
                if (sb.Length > 0) sb.AppendLine();
                var displayName = fileNameByDocId.TryGetValue(key, out var name)
                    ? name
                    : chunk.DocumentName ?? "unknown-file";
                sb.AppendLine($"=== File: {ModelFileName.Of(displayName)} ===");
                currentGroupKey = key;
            }
            sb.AppendLine(chunk.Content ?? string.Empty);
        }

        return sb.ToString().TrimEnd();
    }
}
