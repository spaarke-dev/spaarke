using System.Security.Claims;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>The filters of one queue page.</summary>
internal sealed record ReviewQueueFilter(
    int PageSize, string? Continuation, Guid? OwnerId, ConfidenceBand? Band, string? OfficeCode, int? MinAgeDays);

/// <summary>
/// The reads of the review queue (spaarke-rules-engine-r1 task 501; FR-29): the waiting yellow and red candidates of the rights the caller can
/// read, and the labelled examples. Dispositions are <see cref="CandidateDispositions"/>, not here.
/// </summary>
/// <remarks>
/// <para><b>Visibility.</b> A candidate of a page is shown only when the caller can read its right (<see cref="ICandidateAccess"/>, asked once per
/// right per page). A check that faults fails the whole page: the fault is not turned into "cannot read", and never into "can".</para>
/// <para><b>Paging.</b> One store page per call, and the store's own continuation. A page from which candidates were left out is simply shorter:
/// no total is counted or returned.</para>
/// </remarks>
internal sealed class ReviewQueueService
{
    internal const int DefaultPageSize = 25;
    internal const int MaxPageSize = 100;
    internal const int MaxContinuationLength = 4096;
    internal const int MaxAgeDays = 36500;

    private readonly ICandidateStore _store;
    private readonly ICandidateAccess _access;
    private readonly TimeProvider _time;

    public ReviewQueueService(ICandidateStore store, ICandidateAccess access, TimeProvider time)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>The day ages are counted from (UTC).</summary>
    internal DateOnly Today => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

    /// <summary>One page of the queue, or null when the continuation is not one the store issued.</summary>
    internal async Task<ReviewQueuePage?> ListAsync(ReviewQueueFilter filter, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(caller);

        var today = Today;
        var page = await _store.QueryAsync(
            new CandidateQuery(
                CandidateQueryScope.Open, filter.PageSize, filter.Continuation, filter.OwnerId, filter.Band, filter.OfficeCode,
                filter.MinAgeDays is { } days ? today.AddDays(-days) : null),
            ct).ConfigureAwait(false);
        if (page is null)
            return null;

        var readable = new Dictionary<Guid, bool>();
        var items = new List<ReviewQueueItem>(page.Items.Count);
        foreach (var candidate in page.Items.Where(ReviewQueueStatus.IsWaiting))
        {
            if (!readable.TryGetValue(candidate.RightId, out var allowed))
                readable[candidate.RightId] = allowed = await _access.CanCallerReadAsync(candidate.RightId, caller, ct).ConfigureAwait(false);
            if (allowed)
                items.Add(ReviewCardBuilder.Item(candidate, today));
        }

        return new ReviewQueuePage(items, page.Continuation);
    }

    /// <summary>One page of labelled examples (rules administrators only: the route's gate), or null for a continuation the store did not issue.</summary>
    internal async Task<LabelledExamplePage?> LabelledExamplesAsync(int pageSize, string? continuation, CancellationToken ct)
    {
        var page = await _store.QueryAsync(new CandidateQuery(CandidateQueryScope.Corrected, pageSize, continuation), ct).ConfigureAwait(false);
        if (page is null)
            return null;

        var examples = page.Items
            .Where(c => c.State == CandidateState.Corrected)
            .Select(LabelledExampleExporter.From)
            .OfType<LabelledExample>()
            .ToList();
        return new LabelledExamplePage(examples, page.Continuation);
    }
}
