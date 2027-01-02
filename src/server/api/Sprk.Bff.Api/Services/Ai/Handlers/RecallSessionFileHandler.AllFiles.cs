using System.Text;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;

namespace Sprk.Bff.Api.Services.Ai.Handlers;

/// <summary>
/// The recall over every file of the session (<c>allFiles: true</c>).
/// </summary>
/// <remarks>
/// Each file is searched on its own, with its own id in the filter, so each file gets its own answer: found, no match,
/// not ranked (a short file, handed over whole), or not read with the reason. "None of the files" is said only when every
/// file was read and ranked and none matched.
/// </remarks>
public sealed partial class RecallSessionFileHandler
{
    /// <summary>The scopes that search. summary and full_text return one file without searching it.</summary>
    internal static readonly IReadOnlyList<string> AllFilesScopes = [ScopeRelevantSections, ScopeTables, ScopeCitations];

    private static readonly string AllFilesScopeError =
        $"With 'allFiles': true, 'scope' must be one of: {string.Join(", ", AllFilesScopes)}.";

    // The state of one file.
    internal const string FileStateFound = "found";
    internal const string FileStateNoMatch = "no_match";
    internal const string FileStateNotRead = "not_read";

    /// <summary>
    /// The ranker did not score the file, and it is short enough to hand over whole: its text is in the answer and the
    /// reader decides whether it matches.
    /// </summary>
    internal const string FileStateNotRanked = "not_ranked";

    // Why a file was not read. A search that failed and a rebuild that is not searchable yet keep the codes of the
    // one-file recall (OutcomeSearchUnavailable, TruncationReasonRehydrating).

    /// <summary>The file is no longer in the index and could not be put back.</summary>
    internal const string NotReadRebuildFailed = "rebuild_failed";

    /// <summary>The search returned nothing, and the check whether the index holds the file failed.</summary>
    internal const string NotReadProbeFailed = "probe_failed";

    /// <summary>The manifest names no chunks of the file and the index returned none.</summary>
    internal const string NotReadNotIndexed = "not_indexed";

    /// <summary>More than <see cref="AllFilesMaxFiles"/> files in the session.</summary>
    internal const string NotReadFileLimit = "file_limit";

    /// <summary><see cref="AllFilesMaxRebuilds"/> files were already rebuilt in this call.</summary>
    internal const string NotReadRebuildLimit = "rebuild_limit";

    /// <summary>No passage searched matches, but the file has, or can have, passages that were not searched.</summary>
    internal const string NotReadMorePassages = "more_passages_than_searched";

    /// <summary>
    /// Not every passage got a score from the semantic ranker (it ranks the closest 50, and can be busy), none of the
    /// others matches, and the file has too many passages to hand over whole (<see cref="FileStateNotRanked"/>).
    /// The plain search score is on another scale and cannot be compared with <see cref="SessionSearchMinScore"/>.
    /// </summary>
    internal const string NotReadNotRanked = "not_ranked";

    /// <summary>The file was not ranked, and its whole text did not fit next to the other files.</summary>
    internal const string NotReadNotRankedNoRoom = "not_ranked_no_room";

    /// <summary>
    /// None of the file's passages fit in the answer. On a file that is <see cref="FileStateFound"/>: some did not. Also the
    /// truncation_reason when every file was read and only passages were left out.
    /// </summary>
    internal const string ReasonAnswerSizeLimit = "answer_size_limit";

    /// <summary>truncation_reason, and telemetry outcome: at least one file of the session was not read.</summary>
    internal const string TruncationReasonFilesNotRead = "files_not_read";

    /// <summary>Files searched per call: the most a session can hold.</summary>
    internal const int AllFilesMaxFiles = ChatSession.MaxUploadedFiles;

    /// <summary>Files searched at the same time, so one call does not take the search service's capacity.</summary>
    internal const int AllFilesMaxParallel = 4;

    /// <summary>Rebuilds per call: each extracts and indexes a whole file again while the user waits.</summary>
    internal const int AllFilesMaxRebuilds = 2;

    /// <summary>Characters of passage text per call: the budget full_text has for one file.</summary>
    internal const int AllFilesMaxChars = FullTextMaxChars;

    /// <summary>
    /// Passages asked for per file. "No match" needs every passage of the file, not only the closest ones. Keep it well below
    /// the passages a file has when its text is cut at extraction (<c>MaxInputTokens</c>), so such a file is never "no match".
    /// </summary>
    internal const int AllFilesTopK = 100;

    /// <summary>What the search of one file gave. A null reason with no passages is "no match".</summary>
    private sealed record FileRead(ChatSessionFile File, IReadOnlyList<RagSearchResult> Passages, bool ExactMatch, string? NotReadReason)
    {
        /// <summary>The passages are the whole file, and the ranker did not score them all (<see cref="FileStateNotRanked"/>).</summary>
        internal bool NotRanked { get; init; }

        internal static FileRead NotRead(ChatSessionFile file, string reason) => new(file, [], false, reason);
    }

    /// <summary>The rebuilds one all-files recall may still start. Shared by the searches that run at the same time.</summary>
    private sealed class RebuildAllowance(int count)
    {
        private int _left = count;

        internal bool TryTake() => Interlocked.Decrement(ref _left) >= 0;
    }

    private async Task<(RecallSessionFilePayload Payload, string Outcome)> HandleAllFilesAsync(
        ChatInvocationContext context,
        IReadOnlyList<ChatSessionFile> files,
        ParsedArgs args,
        CancellationToken cancellationToken)
    {
        var sessionId = context.ChatSessionId.ToString("N");
        files = await _textCheck.EnsureCheckedAsync(context.TenantId!, sessionId, files, cancellationToken).ConfigureAwait(false);
        var rebuilds = new RebuildAllowance(AllFilesMaxRebuilds);
        var reads = files.Select(f => FileRead.NotRead(f, NotReadFileLimit)).ToArray();

        await Parallel.ForEachAsync(
            Enumerable.Range(0, Math.Min(files.Count, AllFilesMaxFiles)),
            new ParallelOptions { MaxDegreeOfParallelism = AllFilesMaxParallel, CancellationToken = cancellationToken },
            async (i, token) => reads[i] = await ReadFileAsync(context.TenantId!, sessionId, files[i], args, rebuilds, token)
                .ConfigureAwait(false)).ConfigureAwait(false);

        var included = TakeWithinSizeLimit(reads, args.Query);
        var states = reads.Select((read, i) => StateOf(read, included[i].Count)).ToList();

        if (_recentlyDiscussedTracker is not null)
        {
            foreach (var found in states.Where(s => s.State == FileStateFound))
            {
                await _recentlyDiscussedTracker
                    .MarkAsync(context.TenantId!, sessionId, found.FileId, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var allRead = states.All(s => s.State != FileStateNotRead);
        var truncationReason = !allRead
            ? TruncationReasonFilesNotRead
            : states.Any(s => s.Reason is not null) ? ReasonAnswerSizeLimit : null;

        return (new RecallSessionFilePayload
        {
            Content = ComposeAllFilesContent(states, included, args.Purpose),
            Citations = included
                .SelectMany((passages, i) => passages.Select(p => new RecallCitation(
                    Page: p.ChunkIndex + 1,
                    Paragraph: null,
                    Section: ModelFileName.Of(files[i].FileName),
                    Text: p.Content ?? string.Empty)))
                .ToList(),
            ScopeTruncated = truncationReason is not null,
            TruncationReason = truncationReason,
            Files = states,
            AllFilesRead = allRead
        }, truncationReason ?? OutcomeOk);
    }

    private async Task<FileRead> ReadFileAsync(
        string tenantId,
        string sessionId,
        ChatSessionFile file,
        ParsedArgs args,
        RebuildAllowance rebuilds,
        CancellationToken cancellationToken)
    {
        if (SessionFileTextCheck.UseOf(file) is var use and not SessionFileUse.Allowed)
        {
            return FileRead.NotRead(file, ReasonOf(use));
        }

        // A quote is decided by the text alone, so it reads the file's passages and needs no ranking.
        // Otherwise there is no minimum score here: a passage can hold the text and score low, so the score is applied below.
        var isQuote = string.Equals(args.Purpose, PurposeQuote, StringComparison.Ordinal);
        var options = SectionSearchOptions(tenantId, sessionId, file.FileId, AllFilesTopK, minScore: 0f) with
        {
            ReportEachResult = false
        };

        SessionFileSearch search;
        try
        {
            search = await SearchSessionFileAsync(tenantId, sessionId, file, isQuote ? "*" : args.Query, options, cancellationToken, rebuilds)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // A time-out of this file's search, not of the call: the other files still get their answer.
            _logger.LogWarning(
                "RecallSessionFileHandler search timed out for fileId={FileId}: {ErrorType}", file.FileId, ex.GetType().Name);
            return FileRead.NotRead(file, OutcomeSearchUnavailable);
        }

        if (search.NotReadReason is { } reason)
        {
            return FileRead.NotRead(file, reason);
        }

        // Without chunk ids in the manifest there is no list to check against, so the passage's own file id is checked.
        var passages = search.Results.Where(r => string.Equals(r.DocumentId, file.FileId, StringComparison.Ordinal)).ToList();
        if (passages.Count == 0 && ManifestChunkIds(file).Count == 0)
        {
            return FileRead.NotRead(file, NotReadNotIndexed);
        }

        var withText = PassagesWithText(passages, args.Query);
        var matches = isQuote
            ? withText
            : withText
                .Concat(passages.Where(r => r.SemanticScore >= SessionSearchMinScore).Except(withText))
                .Take(Math.Max(TopKFor(args.Purpose), withText.Count))
                .ToList();
        if (matches.Count > 0)
        {
            return new FileRead(file, matches, withText.Count > 0, null);
        }

        // "No match" needs every passage: none beyond the ones asked for, none missing from the index, and none that the
        // index has and the manifest does not list.
        var everyPassageSearched = search.Returned < AllFilesTopK
            && search.Returned == passages.Count
            && passages.Count >= ManifestChunkIds(file).Count;
        if (!everyPassageSearched)
        {
            return FileRead.NotRead(file, NotReadMorePassages);
        }

        if (isQuote || passages.TrueForAll(r => r.SemanticScore is not null))
        {
            return new FileRead(file, [], false, null);
        }

        return passages.Count <= TopKFor(args.Purpose)
            ? new FileRead(file, passages.OrderBy(p => p.ChunkIndex).ToList(), false, null) { NotRanked = true }
            : FileRead.NotRead(file, NotReadNotRanked);
    }

    /// <summary>
    /// The passages that have the text. When no single one has it, the consecutive passages it runs across, or none.
    /// </summary>
    private static IReadOnlyList<RagSearchResult> PassagesWithText(IReadOnlyList<RagSearchResult> passages, string text)
    {
        var single = passages.Where(p => ContainsText(p, text)).ToList();
        if (single.Count > 0)
        {
            return single;
        }

        var ordered = passages.OrderBy(p => p.ChunkIndex).ToList();
        if (!ContainsText(Joined(ordered), text))
        {
            return [];
        }

        var last = Enumerable.Range(1, ordered.Count).First(count => ContainsText(Joined(ordered.Take(count)), text));
        var length = Enumerable.Range(1, last).First(count => ContainsText(Joined(ordered.Take(last).TakeLast(count)), text));
        return ordered.Take(last).TakeLast(length).ToList();
    }

    /// <summary>The text of the passages in their order. What a passage repeats of the one before it is left out.</summary>
    private static string Joined(IEnumerable<RagSearchResult> ordered)
    {
        var text = new StringBuilder();
        RagSearchResult? previous = null;
        foreach (var passage in ordered)
        {
            var content = passage.Content ?? string.Empty;
            if (previous is null)
            {
                text.Append(content);
            }
            else if (passage.ChunkIndex != previous.ChunkIndex + 1)
            {
                // A passage is missing in between, so nothing may match across the gap.
                text.Append('\0').Append(content);
            }
            else
            {
                text.Append(content.AsSpan(RepeatedLength(previous.Content ?? string.Empty, content)));
            }
            previous = passage;
        }
        return text.ToString();
    }

    /// <summary>How many characters at the start of <paramref name="next"/> are the end of <paramref name="previous"/>.</summary>
    private static int RepeatedLength(string previous, string next)
    {
        for (var length = Math.Min(previous.Length, next.Length); length > 0; length--)
        {
            if (previous.AsSpan(previous.Length - length).SequenceEqual(next.AsSpan(0, length)))
            {
                return length;
            }
        }
        return 0;
    }

    /// <summary>
    /// The passages that fit in <see cref="AllFilesMaxChars"/>, per file. Files with the text of the query come first, and
    /// within them each file's first passage before any second one, so one long file does not push the others out. Files that
    /// were not ranked come last, each as a whole or not at all: a part of such a file does not tell what it holds.
    /// </summary>
    private static IReadOnlyList<RagSearchResult>[] TakeWithinSizeLimit(FileRead[] reads, string query)
    {
        var included = reads.Select(_ => new List<RagSearchResult>()).ToArray();
        var left = AllFilesMaxChars;

        var candidates = reads
            .SelectMany((read, fileIndex) => (read.NotRanked ? [] : read.Passages)
                .OrderByDescending(p => ContainsText(p, query))
                .Select((passage, rank) => (read.ExactMatch, Rank: rank, FileIndex: fileIndex, Passage: passage)))
            .OrderByDescending(c => c.ExactMatch)
            .ThenBy(c => c.Rank)
            .ThenBy(c => c.FileIndex);

        foreach (var candidate in candidates)
        {
            var length = candidate.Passage.Content?.Length ?? 0;
            if (length <= left)
            {
                left -= length;
                included[candidate.FileIndex].Add(candidate.Passage);
            }
        }

        for (var i = 0; i < reads.Length; i++)
        {
            var length = reads[i].Passages.Sum(p => p.Content?.Length ?? 0);
            if (reads[i].NotRanked && length <= left)
            {
                left -= length;
                included[i].AddRange(reads[i].Passages);
            }
        }

        return included;
    }

    private static RecallFileState StateOf(FileRead read, int includedPassages)
    {
        var (state, reason) = read switch
        {
            { NotReadReason: { } notRead } => (FileStateNotRead, notRead),
            { Passages.Count: 0 } => (FileStateNoMatch, null),
            { NotRanked: true } when includedPassages == 0 => (FileStateNotRead, NotReadNotRankedNoRoom),
            _ when includedPassages == 0 => (FileStateNotRead, ReasonAnswerSizeLimit),
            { NotRanked: true } => (FileStateNotRanked, null),
            _ when includedPassages < read.Passages.Count => (FileStateFound, ReasonAnswerSizeLimit),
            _ => (FileStateFound, (string?)null)
        };
        return new RecallFileState(read.File.FileId, ModelFileName.Of(read.File.FileName), state, reason, state == FileStateFound && read.ExactMatch);
    }

    /// <summary>The result in plain words, then the passages under the name of their file.</summary>
    private static string ComposeAllFilesContent(
        IReadOnlyList<RecallFileState> states, IReadOnlyList<RagSearchResult>[] included, string purpose)
    {
        var notRead = states.Where(s => s.State == FileStateNotRead).ToList();
        var found = states.Count(s => s.State == FileStateFound);
        var notRanked = states.Where(s => s.State == FileStateNotRanked).ToList();
        var leftOut = states.Where(s => s.State == FileStateFound && s.Reason is not null).ToList();

        var content = new StringBuilder($"Searched {states.Count - notRead.Count} of {states.Count} files. ");
        var isQuote = string.Equals(purpose, PurposeQuote, StringComparison.Ordinal);
        content.Append((states.All(s => s.State == FileStateNoMatch), isQuote) switch
        {
            (true, true) => "None of the files has this exact text. A file can still say it in other words: "
                + $"to find that, search again with purpose '{PurposeAnswerQuestion}'.",
            (true, false) => "None of the files has a matching passage.",
            (false, true) => $"Files with this exact text: {found}.",
            (false, false) => $"Files with a matching passage: {found}."
        });

        if (notRanked.Count > 0)
        {
            content.Append(" These files could not be ranked for this question, so their whole text is below; read it and "
                    + "decide for yourself whether they match: ")
                .AppendJoin("; ", notRanked.Select(s => s.FileName))
                .Append('.');
        }

        if (notRead.Count > 0)
        {
            content.Append(" These files were not read, so nothing can be said about what they hold: ")
                .AppendJoin("; ", notRead.Select(s => $"{s.FileName} ({InWords(s.Reason!)})"))
                .Append('.');
        }

        if (leftOut.Count > 0)
        {
            content.Append(" These files have more matching passages than fit in this answer: ")
                .AppendJoin("; ", leftOut.Select(s => s.FileName))
                .Append('.');
        }

        for (var i = 0; i < included.Length; i++)
        {
            if (included[i].Count > 0)
            {
                var text = string.Join("\n\n", included[i].Select(p => p.Content));
                content.Append($"\n\n=== File: {states[i].FileName} ===\n")
                    .Append(string.Equals(purpose, PurposeExtractDates, StringComparison.Ordinal) ? WithExtractedDates(text) : text);
            }
        }

        return content.ToString();
    }

    private static string InWords(string reason) => reason switch
    {
        ReasonNotUsable => "the assistant cannot use its content; the user can open it",
        ReasonNotInFull => "its text could not be checked in full, for example because it is very long; the user can open it or add a smaller part of it",
        ReasonNotReached => "it was not read this time; search again to include it",
        OutcomeSearchUnavailable => "the search did not work",
        TruncationReasonRehydrating => "it is being made searchable again; try again shortly",
        NotReadRebuildFailed => "it is no longer searchable and could not be restored",
        NotReadProbeFailed => "it could not be checked whether it is searchable",
        NotReadNotIndexed => "it was never made searchable",
        NotReadFileLimit => $"one search covers {AllFilesMaxFiles} files",
        NotReadRebuildLimit => "it has to be made searchable again; search again to include it",
        NotReadMorePassages => "it has more passages than were searched",
        NotReadNotRanked => "only a part of its passages could be ranked for this question, and none of those matches",
        NotReadNotRankedNoRoom => "it could not be ranked for this question and its whole text did not fit in this answer; "
            + $"read this file alone with scope '{ScopeFullText}'",
        ReasonAnswerSizeLimit => "its passages did not fit in this answer; ask for this file alone",
        _ => reason
    };

    /// <summary>The state of one file in a recall over all files.</summary>
    /// <param name="FileId">The file's id, usable as <c>fileId</c> in a next recall.</param>
    /// <param name="FileName">The file's name.</param>
    /// <param name="State">"found" | "no_match" | "not_ranked" | "not_read".</param>
    /// <param name="Reason">Why the file was not read; on a found file "answer_size_limit" when passages were left out; else null.</param>
    /// <param name="ExactMatch">True when a passage of the file contains the text of the query.</param>
    public sealed record RecallFileState(
        [property: JsonPropertyName("file_id")] string FileId,
        [property: JsonPropertyName("file_name")] string FileName,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("reason")] string? Reason,
        [property: JsonPropertyName("exact_match")] bool ExactMatch);
}
