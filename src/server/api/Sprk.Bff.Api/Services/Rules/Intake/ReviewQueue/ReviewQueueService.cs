using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>The filters of one queue page.</summary>
internal sealed record ReviewQueueFilter(
    int PageSize, string? Continuation, Guid? OwnerId, ConfidenceBand? Band, string? OfficeCode, int? MinAgeDays);

/// <summary>The applied rules release, read as <c>ReleaseRulesReader.ReadCurrentContentAsync</c> reads it: the words an export may carry.</summary>
internal delegate Task<ReleaseContentRead> ReviewQueueRelease(CancellationToken ct);

/// <summary>
/// The reads of the review queue (spaarke-rules-engine-r1 task 501; FR-29): the waiting yellow and red candidates of the rights the caller can
/// read, the labelled examples, and the cases a docketing administrator has to look at. Dispositions are <see cref="CandidateDispositions"/>, not here.
/// </summary>
/// <remarks>
/// <para><b>Visibility.</b> A candidate is shown only when the caller can read its right (<see cref="ICandidateAccess.CanCallerReadManyAsync"/>): the rights of the
/// next rows are asked together, <see cref="RightsPerAsk"/> at most, and each once per request. Nothing says that one was left out: no count, and a page is filled from further rows.</para>
/// <para><b>A check that faults</b> leaves that right's candidates out and marks the page incomplete; when no check answered at all, the read
/// fails. The page is also incomplete when the store left rows out (<see cref="CandidatePage.LeftOut"/>); that says nothing about whose they are.</para>
/// <para><b>Paging.</b> Store pages are read until one readable candidate more than the page holds is found, the store has no more, or
/// <see cref="ScanBudget"/> rows have been looked at. The continuation (<see cref="ReviewQueueCursor"/>) is returned only in the first and the
/// last case.</para>
/// <para><b>The reviewer.</b> The card checks the stored reviewer again (<see cref="ReviewerAsync"/>). The list does not: it shows the reviewer as stored, because
/// one check takes several reads for each row. Reading changes nothing in the store.</para>
/// </remarks>
internal sealed class ReviewQueueService
{
    internal const int DefaultPageSize = 25;
    internal const int MaxPageSize = 100;
    internal const int MaxContinuationLength = 4096;
    internal const int MaxAgeDays = 36500;

    /// <summary>The most rows one list request looks at.</summary>
    internal const int ScanBudget = 500;

    /// <summary>The most rights asked about at once.</summary>
    internal const int RightsPerAsk = FactResolverCandidateAccess.RightsPerQuery;

    /// <summary>A right is listed when more than this many days have passed since the first day its office's answer could not be written.</summary>
    internal const int OfficeAnswerWaitDays = 7;

    /// <summary>The office connectors, switched on or not: an answer that waits stays listed.</summary>
    private static readonly string[] Connectors = [OdpPollerJob.Feed.ConnectorId, TsdrPollerJob.Feed.ConnectorId];

    /// <summary>The listing a continuation of the attention list is bound to. No scope and filter of the queue give this one.</summary>
    private const string AttentionListing = "attention";

    private readonly ICandidateStore _store;
    private readonly ICandidateAccess _access;
    private readonly ReviewQueueRelease _release;
    private readonly ConnectorCursorStore _connectors;
    private readonly RunRecorder _runs;
    private readonly IDataProtector _protector;
    private readonly TimeProvider _time;
    private readonly ILogger<ReviewQueueService> _logger;

    public ReviewQueueService(
        ICandidateStore store, ICandidateAccess access, ReviewQueueRelease release, ConnectorCursorStore connectors, RunRecorder runs,
        IDataProtectionProvider dataProtection, TimeProvider time, ILogger<ReviewQueueService> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _release = release ?? throw new ArgumentNullException(nameof(release));
        _connectors = connectors ?? throw new ArgumentNullException(nameof(connectors));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        ArgumentNullException.ThrowIfNull(dataProtection);
        _protector = dataProtection.CreateProtector(ReviewQueueCursor.Purpose);
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The day ages are counted from (UTC).</summary>
    internal DateOnly Today => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

    /// <summary>
    /// What the card says of the candidate's reviewer (<see cref="ReviewReviewer"/>): whether the stored one may review it now. A check that does not answer is
    /// "unknown", neither "none" nor "assigned".
    /// </summary>
    internal async Task<string> ReviewerAsync(DocketCandidate candidate, CancellationToken ct)
    {
        if (candidate.OwnerId is not { } owner)
            return ReviewReviewer.None;

        try
        {
            return await _access.CanUserReadAsync(candidate.RightId, owner, ct).ConfigureAwait(false) ? ReviewReviewer.Assigned : ReviewReviewer.None;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-REVIEW] the reviewer of candidate {CandidateId} could not be checked ({ExceptionType}).", candidate.Id, ex.GetType().Name);
            return ReviewReviewer.Unknown;
        }
    }

    /// <summary>One page of the queue, or null when the continuation is not this caller's for these filters.</summary>
    internal async Task<ReviewQueuePage?> ListAsync(ReviewQueueFilter filter, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(caller);

        var holder = HolderOf(caller);
        var listing = ReviewQueueCursor.Listing(CandidateQueryScope.Open, filter);
        if (!TryStart(holder, listing, filter.Continuation, out var after))
            return null;

        var today = Today;
        DateOnly? receivedOnOrBefore = filter.MinAgeDays is { } days ? today.AddDays(-days) : null;
        var readable = new Dictionary<Guid, bool?>();
        var items = new List<ReviewQueueItem>(filter.PageSize);
        var looked = 0;
        var more = false;
        var leftOut = false;

        while (true)
        {
            var page = await _store.QueryAsync(
                new CandidateQuery(
                    CandidateQueryScope.Open, ScanBudget - looked, after, filter.OwnerId, filter.Band, filter.OfficeCode,
                    receivedOnOrBefore),
                ct).ConfigureAwait(false);
            EnsureProgress(page);
            leftOut |= page.LeftOut;

            var taken = 0;
            foreach (var candidate in page.Items)
            {
                if (Matches(candidate, filter, receivedOnOrBefore))
                {
                    if (!readable.ContainsKey(candidate.RightId))
                    {
                        var next = page.Items.Skip(taken).Where(c => Matches(c, filter, receivedOnOrBefore)).Select(c => c.RightId)
                            .Where(id => !readable.ContainsKey(id)).Distinct().Take(RightsPerAsk).ToList();
                        await AskAsync(next, caller, readable, ct).ConfigureAwait(false);
                    }

                    if (readable[candidate.RightId] == true)
                    {
                        if (items.Count == filter.PageSize)
                        {
                            more = true; // one more exists: the next page starts before it
                            break;
                        }

                        items.Add(ReviewCardBuilder.Item(candidate, today));
                    }
                }

                after = CandidatePosition.Of(candidate);
                taken++;
                if (++looked == ScanBudget)
                    break;
            }

            var rowsRemain = page.HasMore || taken < page.Items.Count;
            if (more || !rowsRemain)
                break;
            if (looked >= ScanBudget)
            {
                more = true;
                break;
            }
        }

        var unanswered = readable.Values.Count(allowed => allowed is null);
        if (unanswered > 0 && unanswered == readable.Count)
            throw new CandidateUnavailableException("No read check answered.");

        var continuation = more && after is not null ? ReviewQueueCursor.Issue(_protector, holder, listing, after, _time.GetUtcNow()) : null;
        return new ReviewQueuePage(items, continuation, Incomplete: unanswered > 0 || leftOut);
    }

    /// <summary>Asks about <paramref name="rightIds"/> together and writes each answer down; a right that has none is not readable.</summary>
    private async Task AskAsync(IReadOnlyCollection<Guid> rightIds, ClaimsPrincipal caller, Dictionary<Guid, bool?> readable, CancellationToken ct)
    {
        IReadOnlyDictionary<Guid, bool?>? answers = null;
        try
        {
            answers = await _access.CanCallerReadManyAsync(rightIds, caller, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-REVIEW] the read check of {Count} rights faulted ({ExceptionType}).", rightIds.Count, ex.GetType().Name);
        }

        foreach (var id in rightIds)
            readable[id] = answers?.GetValueOrDefault(id);
        if (rightIds.Where(id => readable[id] is null).ToList() is { Count: > 0 } open)
        {
            _logger.LogWarning("[RULES-REVIEW] {Count} rights, the first {RightId}, have no answer to the read check; their candidates are left out.",
                open.Count, open[0]);
        }
    }

    /// <summary>
    /// One page of labelled examples (rules administrators only: the route's gate), or null for a continuation that is not this caller's. The
    /// applied release must be readable: it says which codes and names an example may carry.
    /// </summary>
    internal async Task<LabelledExamplePage?> LabelledExamplesAsync(int pageSize, string? continuation, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var holder = HolderOf(caller);
        var listing = ReviewQueueCursor.Listing(CandidateQueryScope.Corrected);
        if (!TryStart(holder, listing, continuation, out var after))
            return null;

        var page = await _store.QueryAsync(new CandidateQuery(CandidateQueryScope.Corrected, pageSize, after), ct).ConfigureAwait(false);
        EnsureProgress(page);

        var release = await _release(ct).ConfigureAwait(false);
        if (release is not { State: ReleaseContentState.Found, Content: { } content })
            throw new CandidateUnavailableException("The applied rules release cannot be read.");

        var words = LabelledExampleWords.Of(content.Catalog);
        var examples = page.Items
            .Where(c => c.State == CandidateState.Corrected)
            .Select(c => LabelledExampleExporter.From(c, words))
            .OfType<LabelledExample>()
            .ToList();
        var next = page is { HasMore: true, Items.Count: > 0 }
            ? ReviewQueueCursor.Issue(_protector, holder, listing, CandidatePosition.Of(page.Items[^1]), _time.GetUtcNow())
            : null;
        return new LabelledExamplePage(examples, next);
    }

    /// <summary>
    /// One page of the cases whose right the caller can read (task 500b; docketing administrators only: the route's gate), or null for a continuation that is not
    /// this caller's. All rights are asked before a page is cut, so <see cref="AttentionPage.NotAllShown"/> does not depend on the page. The order is the candidate's
    /// id, or the right's where a case has no candidate, so nothing about a candidate can be read from its place.
    /// </summary>
    internal async Task<AttentionPage?> AttentionAsync(int pageSize, string? continuation, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var holder = HolderOf(caller);
        if (!TryStart(holder, AttentionListing, continuation, out var after))
            return null;

        var found = await _store.CasesAsync(ct).ConfigureAwait(false);
        var (waiting, mayBeMore) = await OfficeAnswersWaitingAsync(ct).ConfigureAwait(false);
        var (closes, othersClosed) = await ClosesNotFinishedAsync(ct).ConfigureAwait(false);
        List<CandidateCase> cases = [.. found.Cases, .. waiting, .. closes.Select(c => c.Case)];
        var readable = new Dictionary<Guid, bool?>();
        foreach (var rights in cases.Select(c => c.RightId).Distinct().Chunk(RightsPerAsk))
            await AskAsync(rights, caller, readable, ct).ConfigureAwait(false);
        if (readable.Count > 0 && readable.Values.All(allowed => allowed is null))
            throw new CandidateUnavailableException("No read check answered.");

        // Task 405as: the right of such a case is the one its Task names, so the caller must be able to read the Task too.
        var ofTasks = closes.Where(c => c.AsksForTask).Select(c => c.Case).ToHashSet();
        var tasks = await ReadableTasksAsync([.. ofTasks.Where(c => readable[c.RightId] == true).Select(c => c.TaskId!.Value).Distinct()], caller, ct).ConfigureAwait(false);
        var shown = cases.Where(c => readable[c.RightId] == true && (!ofTasks.Contains(c) || tasks.Contains(c.TaskId!.Value))).ToList();
        var following = shown.GroupBy(c => c.CandidateId ?? c.TaskId ?? c.RightId).Where(g => after is null || g.Key.CompareTo(after.Id) > 0).OrderBy(g => g.Key).Take(pageSize + 1).ToList();
        var page = following.Take(pageSize).ToList();
        var next = following.Count > page.Count
            ? ReviewQueueCursor.Issue(_protector, holder, AttentionListing, new CandidatePosition(DateOnly.MinValue, page[^1].Key), _time.GetUtcNow())
            : null;
        return new AttentionPage([.. page.SelectMany(g => g.OrderBy(c => c.Kind, StringComparer.Ordinal))], next, found.LeftOut || mayBeMore || othersClosed || shown.Count < cases.Count);
    }

    /// <summary>
    /// The rights whose office answer could not be written for more than <see cref="OfficeAnswerWaitDays"/> days, one case each. <c>MayBeMore</c>: a connector's list
    /// could not be read or is full, so there may be others.
    /// </summary>
    private async Task<(IReadOnlyList<CandidateCase> Cases, bool MayBeMore)> OfficeAnswersWaitingAsync(CancellationToken ct)
    {
        var lastDay = Today.AddDays(-OfficeAnswerWaitDays);
        var rights = new HashSet<Guid>();
        var mayBeMore = false;
        foreach (var connector in Connectors)
        {
            try
            {
                var listed = await _connectors.ReadUnwrittenAsync(connector, ct).ConfigureAwait(false);
                mayBeMore |= listed.Count >= ConnectorCursorStore.MaxUnwrittenListed;
                rights.UnionWith(listed.Where(e => e.Since < lastDay).Select(e => e.RightId));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                mayBeMore = true;
                _logger.LogWarning("[RULES-REVIEW] a list of office answers that wait could not be read ({ExceptionType}).", ex.GetType().Name);
            }
        }

        return ([.. rights.Select(right => new CandidateCase(null, CandidateCaseKind.OfficeAnswerWaiting, null, right))], mayBeMore);
    }

    /// <summary>
    /// The closes that were not finished as the person left them, one case each: those with a list (task 408b-2) and the ordinary ones (task 405as), which are shown only to who can read the Task.
    /// <c>MayBeMore</c>: one of the two could not be read, or holds a row that cannot be used.
    /// </summary>
    private async Task<(IReadOnlyList<(CandidateCase Case, bool AsksForTask)> Cases, bool MayBeMore)> ClosesNotFinishedAsync(CancellationToken ct)
    {
        var cases = new List<(CandidateCase Case, bool AsksForTask)>();
        var mayBeMore = false;
        await AddAsync(async () =>
        {
            var page = await _runs.CloseChoiceCasesAsync(ct).ConfigureAwait(false);
            cases.AddRange(page.Closes.Where(c => c.Choice.Listed).Select(c => (Case(c.Choice.Ended, c.RightId, c.Choice.TaskId), false)));
            return page.LeftOut;
        }).ConfigureAwait(false);
        await AddAsync(async () =>
        {
            var page = await _runs.CloseFinishCasesAsync(ct).ConfigureAwait(false);
            cases.AddRange(page.Rows.Where(c => c.Finish.Listed).Select(c => (Case(c.Finish.Ended, c.RightId, c.Finish.TaskId), true)));
            return page.LeftOut;
        }).ConfigureAwait(false);
        return (cases, mayBeMore);

        static CandidateCase Case(string? code, Guid rightId, Guid taskId) => new(null, CandidateCaseKind.CloseNotFinished, code, rightId, taskId);

        async Task AddAsync(Func<Task<bool>> read)
        {
            try
            {
                mayBeMore |= await read().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                mayBeMore = true;
                _logger.LogWarning("[RULES-REVIEW] the closes that were not finished could not be read ({ExceptionType}).", ex.GetType().Name);
            }
        }
    }

    /// <summary>Which of the Tasks the caller can read. One without an answer is not among them, and its case counts as not shown.</summary>
    private async Task<IReadOnlySet<Guid>> ReadableTasksAsync(IReadOnlyCollection<Guid> taskIds, ClaimsPrincipal caller, CancellationToken ct)
    {
        if (taskIds.Count == 0)
            return new HashSet<Guid>();
        try
        {
            var answers = await _access.CanCallerReadTasksAsync(taskIds, caller, ct).ConfigureAwait(false);
            return taskIds.Where(id => answers.GetValueOrDefault(id) == true).ToHashSet();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-REVIEW] the read check of {Count} Tasks faulted ({ExceptionType}).", taskIds.Count, ex.GetType().Name);
            return new HashSet<Guid>();
        }
    }

    // The routes refuse a caller without these claims before a read starts.
    private static ReviewQueueCursor.Holder HolderOf(ClaimsPrincipal caller) =>
        ReviewQueueCursor.Holder.Of(caller) ?? throw new CandidateUnavailableException("The caller cannot be identified.");

    private bool TryStart(ReviewQueueCursor.Holder holder, string listing, string? continuation, out CandidatePosition? after)
    {
        after = continuation is null ? null : ReviewQueueCursor.Read(_protector, holder, listing, continuation, _time.GetUtcNow());
        return continuation is null || after is not null;
    }

    // A page that says more rows follow and holds none would be read for ever.
    private static void EnsureProgress(CandidatePage page)
    {
        if (page is { HasMore: true, Items.Count: 0 })
            throw new CandidateUnavailableException("The candidate store returned no rows and says more follow.");
    }

    // The store may answer the filters from copied columns, with more than was asked: the candidate itself is checked.
    private static bool Matches(DocketCandidate candidate, ReviewQueueFilter filter, DateOnly? receivedOnOrBefore) =>
        ReviewQueueStatus.IsWaiting(candidate)
        && (filter.OwnerId is not { } owner || candidate.OwnerId == owner)
        && (filter.Band is not { } band || candidate.ShownBand == band)
        && (receivedOnOrBefore is not { } day || CandidatePosition.Of(candidate).ReceivedOn <= day);
}
