using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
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
/// read, and the labelled examples. Dispositions are <see cref="CandidateDispositions"/>, not here.
/// </summary>
/// <remarks>
/// <para><b>Visibility.</b> A candidate is shown only when the caller can read its right (<see cref="ICandidateAccess"/>, asked once per right per
/// request). Nothing says that one was left out: no count, and a page is filled from further rows.</para>
/// <para><b>A check that faults</b> leaves that right's candidates out and marks the page incomplete; when no check answered at all, the read
/// fails.</para>
/// <para><b>Paging.</b> Store pages are read until one readable candidate more than the page holds is found, the store has no more, or
/// <see cref="ScanBudget"/> rows have been looked at. The continuation (<see cref="ReviewQueueCursor"/>) is returned only in the first and the
/// last case.</para>
/// </remarks>
internal sealed class ReviewQueueService
{
    internal const int DefaultPageSize = 25;
    internal const int MaxPageSize = 100;
    internal const int MaxContinuationLength = 4096;
    internal const int MaxAgeDays = 36500;

    /// <summary>The most rows one list request looks at.</summary>
    internal const int ScanBudget = 500;

    private const int StorePageSize = 100;

    private readonly ICandidateStore _store;
    private readonly ICandidateAccess _access;
    private readonly ReviewQueueRelease _release;
    private readonly IDataProtector _protector;
    private readonly TimeProvider _time;
    private readonly ILogger<ReviewQueueService> _logger;

    public ReviewQueueService(
        ICandidateStore store, ICandidateAccess access, ReviewQueueRelease release, IDataProtectionProvider dataProtection, TimeProvider time,
        ILogger<ReviewQueueService> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _release = release ?? throw new ArgumentNullException(nameof(release));
        ArgumentNullException.ThrowIfNull(dataProtection);
        _protector = dataProtection.CreateProtector(ReviewQueueCursor.Purpose);
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The day ages are counted from (UTC).</summary>
    internal DateOnly Today => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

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
        var readable = new Dictionary<Guid, bool>();
        var answered = 0;
        var faulted = 0;
        var items = new List<ReviewQueueItem>(filter.PageSize);
        var looked = 0;
        var more = false;

        while (true)
        {
            var page = await _store.QueryAsync(
                new CandidateQuery(
                    CandidateQueryScope.Open, Math.Min(StorePageSize, ScanBudget - looked), after, filter.OwnerId, filter.Band, filter.OfficeCode,
                    receivedOnOrBefore),
                ct).ConfigureAwait(false);
            EnsureProgress(page);

            var taken = 0;
            foreach (var candidate in page.Items)
            {
                if (Matches(candidate, filter, receivedOnOrBefore))
                {
                    if (!readable.TryGetValue(candidate.RightId, out var allowed))
                    {
                        try
                        {
                            allowed = await _access.CanCallerReadAsync(candidate.RightId, caller, ct).ConfigureAwait(false);
                            answered++;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                        {
                            // Not answered is not readable. Id and type only (ADR-015).
                            _logger.LogWarning("[RULES-REVIEW] the read check of right {RightId} faulted ({ExceptionType}); its candidates are left out.",
                                candidate.RightId, ex.GetType().Name);
                            faulted++;
                        }

                        readable[candidate.RightId] = allowed;
                    }

                    if (allowed)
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

        if (faulted > 0 && answered == 0)
            throw new CandidateUnavailableException("No read check answered.");

        var continuation = more && after is not null ? ReviewQueueCursor.Issue(_protector, holder, listing, after, _time.GetUtcNow()) : null;
        return new ReviewQueuePage(items, continuation, Incomplete: faulted > 0);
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
        && (filter.Band is not { } band || candidate.Band == band)
        && (receivedOnOrBefore is not { } day || CandidatePosition.Of(candidate).ReceivedOn <= day);
}
