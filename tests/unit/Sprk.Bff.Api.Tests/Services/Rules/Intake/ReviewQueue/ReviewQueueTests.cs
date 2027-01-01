using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.DualPath;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Connectors;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.ReviewQueue;

/// <summary>
/// spaarke-rules-engine-r1 task 501: the review queue's reads, card and labelled examples over the intake's in-memory fakes. The attention list (task 500b) is in
/// <c>ReviewQueueTests.Attention.cs</c>.
/// </summary>
public sealed partial class ReviewQueueTests
{
    private static readonly DateOnly Today = new(2026, 12, 12);
    private static readonly Guid Action = Guid.Parse("50000000-0000-4000-8000-0000000000ac");

    private readonly InMemoryCandidateStore _store = new();
    private readonly FakeCandidateAccess _access = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(Today.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero));
    private readonly FaultableTenantCache _cache = new(FeedWorld.NewCache());
    private readonly EphemeralDataProtectionProvider _protection = new();
    private readonly ListLogger<ReviewQueueService> _log = new();
    private ReviewQueueRelease _release = _ => Task.FromResult(new ReleaseContentRead(ReleaseContentState.NotFound));

    private readonly FakeCloseRecords _runs = new();

    private ReviewQueueService Service(ICandidateStore? store = null) => new(store ?? _store, _access, _release, new ConnectorCursorStore(_cache), _runs, _protection, _time, _log);

    private static ClaimsPrincipal Person(string objectId = "oid-a", string tenant = "tenant-a") =>
        new(new ClaimsIdentity([new Claim("oid", objectId), new Claim("tid", tenant)], "test"));

    private static ReviewQueueFilter Filter(
        int pageSize = 25, string? continuation = null, Guid? owner = null, ConfidenceBand? band = null, string? office = null, int? age = null) =>
        new(pageSize, continuation, owner, band, office, age);

    /// <summary>A candidate received on the given day of December, of a right the caller can read or one they cannot.</summary>
    private DocketCandidate Received(int day, bool readable = true, Guid? owner = null)
    {
        var candidate = Cand.Candidate(Cand.Signal(right: readable ? Cand.Right : Cand.OtherRight)) with
        {
            Sources = [new CandidateSource(CandidateChannel.OfficeFeed, "feed-1", new DateOnly(2026, 12, day))],
            OwnerId = owner,
        };
        _store.Put(candidate);
        _access.Walled.Add(Cand.OtherRight);
        return candidate;
    }

    /// <summary>The committed release, read by the reader the module registers.</summary>
    private static async Task<ReviewQueueRelease> CommittedReleaseAsync()
    {
        var rig = new RulesStoreRig();
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        return new ReleaseRulesReader(rig.Store, new VerifiedReleaseCache(), NullLogger<ReleaseRulesReader>.Instance).ReadCurrentContentAsync;
    }

    private DocketCandidate Put(
        ConfidenceBand band = ConfidenceBand.Yellow, CandidateState state = CandidateState.Pending, Guid? action = null, Guid? owner = null,
        Guid? right = null, IReadOnlyList<ExtractedFact>? facts = null, ProposedPlan? plan = null)
    {
        var candidate = Cand.Candidate(Cand.Signal(right: right, facts: facts, plan: plan)) with
        {
            Band = band,
            State = state,
            ActionEventId = action,
            OwnerId = owner,
        };
        _store.Put(candidate);
        return candidate;
    }

    private Task<ReviewQueuePage?> ListAsync(ReviewQueueFilter? filter = null, ICandidateStore? store = null) =>
        Service(store).ListAsync(filter ?? Filter(), Person(), CancellationToken.None);

    [Fact(DisplayName = "501: the queue holds waiting candidates only: open and finishing, never confirmed, corrected or dismissed")]
    public async Task TheQueue_HoldsWaitingCandidatesOnly()
    {
        var open = Put();
        var confirming = Put(state: CandidateState.Confirmed);
        var correcting = Put(state: CandidateState.Corrected);
        Put(state: CandidateState.Confirmed, action: Action);
        Put(state: CandidateState.Corrected, action: Action);
        Put(state: CandidateState.Dismissed);

        var page = await ListAsync();

        page!.Items.Select(i => (i.CandidateId, i.Status)).Should().BeEquivalentTo(new[]
        {
            (open.Id, "open"),
            (confirming.Id, "finishing"),
            (correcting.Id, "finishing"),
        });
    }

    [Theory(DisplayName = "501: the status is finishing while a confirmed or corrected candidate has no Action id")]
    [InlineData(nameof(CandidateState.Pending), false, "open")]
    [InlineData(nameof(CandidateState.Confirmed), false, "finishing")]
    [InlineData(nameof(CandidateState.Corrected), false, "finishing")]
    [InlineData(nameof(CandidateState.Confirmed), true, "confirmed")]
    [InlineData(nameof(CandidateState.Corrected), true, "corrected")]
    [InlineData(nameof(CandidateState.Dismissed), false, "dismissed")]
    public void Status_FollowsStateAndAction(string stateName, bool recorded, string expected)
    {
        var state = Enum.Parse<CandidateState>(stateName);
        var candidate = Cand.Candidate() with { State = state, ActionEventId = recorded ? Action : null };

        ReviewQueueStatus.Of(candidate).Should().Be(expected);
    }

    [Fact(DisplayName = "501 AC5: a red item shows its owner; an unowned one is flagged as needing one, red or yellow, while it waits")]
    public async Task AnUnownedItem_NeedsAnOwner()
    {
        var unowned = Put(ConfidenceBand.Red);
        var owned = Put(ConfidenceBand.Red, owner: Cand.Reviewer);
        var yellow = Put();

        var items = (await ListAsync())!.Items.ToDictionary(i => i.CandidateId);

        items[unowned.Id].NeedsOwner.Should().BeTrue();
        items[owned.Id].NeedsOwner.Should().BeFalse();
        items[owned.Id].OwnerId.Should().Be(Cand.Reviewer);
        items[yellow.Id].NeedsOwner.Should().BeTrue();
        ReviewCardBuilder.Item(Cand.Candidate() with { State = CandidateState.Dismissed }, Today).NeedsOwner.Should().BeFalse();
        _access.UserChecks.Should().BeEmpty("the list shows the stored reviewer and checks none");
    }

    [Fact(DisplayName = "501 AC1: candidates of a right the caller cannot read are left out; each right is checked once")]
    public async Task UnreadableRights_AreLeftOut()
    {
        var mine = new[] { Put().Id, Put().Id };
        Put(right: Cand.OtherRight);
        Put(right: Cand.OtherRight);
        _access.Walled.Add(Cand.OtherRight);

        var page = await ListAsync();

        page!.Items.Select(i => i.CandidateId).Should().BeEquivalentTo(mine);
        _access.CallerChecks.Select(c => c.RightId).Should().BeEquivalentTo(new[] { Cand.Right, Cand.OtherRight });
    }

    [Fact(DisplayName = "501: a match the caller cannot read answers exactly as no match does")]
    public async Task AHiddenMatch_AnswersAsNoMatch()
    {
        foreach (var day in new[] { 1, 2, 3 })
            Received(day, readable: false, owner: Cand.Reviewer);

        var hidden = await ListAsync(Filter(pageSize: 1, owner: Cand.Reviewer));
        var none = await ListAsync(Filter(pageSize: 1, owner: Guid.NewGuid()));

        JsonSerializer.Serialize(hidden, JsonSerializerOptions.Web).Should().Be(JsonSerializer.Serialize(none, JsonSerializerOptions.Web));
        hidden!.Continuation.Should().BeNull();
    }

    [Fact(DisplayName = "501: the pages lose and repeat no readable candidate, and only the last may be short")]
    public async Task Pages_LoseAndRepeatNothing()
    {
        var readable = new List<Guid>();
        for (var day = 1; day <= 12; day++)
        {
            var candidate = Received(day, readable: day % 3 != 0);
            if (day % 3 != 0)
                readable.Add(candidate.Id);
        }

        var seen = new List<Guid>();
        var sizes = new List<int>();
        string? continuation = null;
        do
        {
            var page = await ListAsync(Filter(pageSize: 3, continuation: continuation));
            seen.AddRange(page!.Items.Select(i => i.CandidateId));
            sizes.Add(page.Items.Count);
            continuation = page.Continuation;
        }
        while (continuation is not null);

        seen.Should().Equal(readable);
        sizes.Should().Equal(3, 3, 2);
    }

    [Fact(DisplayName = "501: a continuation is returned only when a further readable candidate was found")]
    public async Task AContinuation_NeedsAFurtherReadableCandidate()
    {
        Received(1);
        Received(2);
        foreach (var day in new[] { 3, 4, 5 })
            Received(day, readable: false);

        var complete = await ListAsync(Filter(pageSize: 2));
        Received(6);
        var more = await ListAsync(Filter(pageSize: 2));

        complete!.Continuation.Should().BeNull();
        more!.Continuation.Should().NotBeNull();
    }

    [Fact(DisplayName = "501: one request looks at no more than the row budget and continues from there")]
    public async Task TheRowBudget_EndsOneRequest()
    {
        for (var i = 0; i <= ReviewQueueService.ScanBudget; i++)
            Received(1, readable: false);
        var last = Received(2);

        var first = await ListAsync(Filter(pageSize: 5));
        var looked = _store.RowsReturned;
        var second = await ListAsync(Filter(pageSize: 5, continuation: first!.Continuation));

        looked.Should().Be(500);
        _store.Queries.Should().HaveCount(2, "each request asks the store once for its whole budget");
        first.Items.Should().BeEmpty();
        first.Continuation.Should().NotBeNull();
        second!.Items.Should().ContainSingle().Which.CandidateId.Should().Be(last.Id);
        second.Continuation.Should().BeNull();
    }

    [Fact(DisplayName = "501: a budget's worth of rows with nothing after them ends without a continuation")]
    public async Task TheRowBudget_WithNothingAfter_DoesNotContinue()
    {
        for (var i = 0; i < ReviewQueueService.ScanBudget; i++)
            Received(1, readable: false);

        var page = await ListAsync(Filter(pageSize: 5));

        page!.Continuation.Should().BeNull();
    }

    [Fact(DisplayName = "501: a continuation continues only for its own caller, tenant and filters, unaltered and within 15 minutes")]
    public async Task AContinuation_IsBound()
    {
        Received(1);
        var second = Received(2);
        var token = (await ListAsync(Filter(pageSize: 1)))!.Continuation!;
        Task<ReviewQueuePage?> Continue(ReviewQueueFilter filter, ClaimsPrincipal? person = null) =>
            Service().ListAsync(filter with { Continuation = filter.Continuation ?? token }, person ?? Person(), CancellationToken.None);

        (await Continue(Filter(pageSize: 1)))!.Items.Single().CandidateId.Should().Be(second.Id);
        (await Continue(Filter(pageSize: 1), Person("oid-b"))).Should().BeNull("another caller");
        (await Continue(Filter(pageSize: 1), Person(tenant: "tenant-b"))).Should().BeNull("another tenant");
        (await Continue(Filter(owner: Cand.Reviewer))).Should().BeNull("another owner filter");
        (await Continue(Filter(band: ConfidenceBand.Red))).Should().BeNull("another band filter");
        (await Continue(Filter(office: "US"))).Should().BeNull("another office filter");
        (await Continue(Filter(age: 0))).Should().BeNull("another age filter");
        (await Continue(Filter(continuation: token[..10] + (token[10] == 'A' ? 'B' : 'A') + token[11..]))).Should().BeNull("altered");
        (await Continue(Filter(continuation: "someone-elses"))).Should().BeNull("not a token");
        _time.Advance(TimeSpan.FromMinutes(14));
        (await Continue(Filter())).Should().NotBeNull();
        _time.Advance(TimeSpan.FromMinutes(2));
        (await Continue(Filter())).Should().BeNull("expired");
    }

    [Fact(DisplayName = "501: the export's continuation is its own: the list's is refused there and the other way round")]
    public async Task TheExportContinuation_HasItsOwnScope()
    {
        _release = await CommittedReleaseAsync();
        for (var day = 1; day <= 2; day++)
        {
            var original = Received(day);
            _store.Put(original with { State = CandidateState.Corrected, Original = original });
        }

        var list = (await ListAsync(Filter(pageSize: 1)))!.Continuation!;
        var export = (await Service().LabelledExamplesAsync(1, null, Person(), CancellationToken.None))!.Continuation!;

        (await ListAsync(Filter(pageSize: 1, continuation: export))).Should().BeNull();
        (await Service().LabelledExamplesAsync(1, list, Person(), CancellationToken.None)).Should().BeNull();
        (await Service().LabelledExamplesAsync(1, export, Person("oid-b"), CancellationToken.None)).Should().BeNull();
        var next = await Service().LabelledExamplesAsync(1, export, Person(), CancellationToken.None);
        next!.Examples.Should().ContainSingle();
        next.Continuation.Should().BeNull();
    }

    [Fact(DisplayName = "501: the owner, band, office and age filters are the store query's; age counts back from today")]
    public async Task Filters_BecomeTheQuery()
    {
        await ListAsync(Filter(pageSize: 10, owner: Cand.Reviewer, band: ConfidenceBand.Red, office: "US", age: 7));

        _store.Queries.Should().ContainSingle().Which.Should().Be(new CandidateQuery(
            CandidateQueryScope.Open, ReviewQueueService.ScanBudget, null, Cand.Reviewer, ConfidenceBand.Red, "US", Today.AddDays(-7)));
    }

    [Fact(DisplayName = "501: the reader checks state, owner, band and age again, whatever the store returns")]
    public async Task TheReader_ChecksTheFiltersAgain()
    {
        var match = Cand.Candidate(Cand.Signal(channel: CandidateChannel.Email)) with { Band = ConfidenceBand.Red, OwnerId = Cand.Reviewer };
        var others = new[]
        {
            match with { Id = Guid.NewGuid(), Band = ConfidenceBand.Yellow },
            match with { Id = Guid.NewGuid(), OwnerId = Cand.Person },
            match with { Id = Guid.NewGuid(), Sources = [new CandidateSource(CandidateChannel.Email, "feed-1", Today)] },
            match with { Id = Guid.NewGuid(), State = CandidateState.Dismissed },
        };

        var page = await ListAsync(Filter(owner: Cand.Reviewer, band: ConfidenceBand.Red, age: 7), Superset([.. others, match]));

        page!.Items.Should().ContainSingle().Which.CandidateId.Should().Be(match.Id);
    }

    [Fact(DisplayName = "500b must-fire: the reader takes a candidate from an office feed as red and never as yellow, whatever the store returns")]
    public async Task TheReader_TakesAFeedCandidateAsRed()
    {
        var feed = Cand.Candidate();
        var both = feed with { Id = Guid.NewGuid(), Sources = [new CandidateSource(CandidateChannel.Email, "mail-1", new DateOnly(2026, 12, 1)), .. feed.Sources] };
        var mail = Cand.Candidate(Cand.Signal(channel: CandidateChannel.Email));
        new[] { feed, both, mail }.Should().OnlyContain(c => c.Band == ConfidenceBand.Yellow);

        async Task<IEnumerable<Guid>> FoundAsync(ConfidenceBand band) =>
            (await ListAsync(Filter(band: band), Superset([feed, both, mail])))!.Items.Select(i => i.CandidateId);

        (await FoundAsync(ConfidenceBand.Red)).Should().BeEquivalentTo([feed.Id, both.Id]);
        (await FoundAsync(ConfidenceBand.Yellow)).Should().Equal(mail.Id);
    }

    [Fact(DisplayName = "501: a right whose read check faults is left out, the rest are listed and the page is incomplete")]
    public async Task AFaultedRight_DoesNotCloseTheList()
    {
        var mine = Put();
        Put(right: Cand.OtherRight);
        _access.FaultedRights.Add(Cand.OtherRight);

        var page = await ListAsync();

        page!.Items.Should().ContainSingle().Which.CandidateId.Should().Be(mine.Id);
        page.Incomplete.Should().BeTrue();
        _log.Lines.Should().ContainSingle()
            .Which.Should().StartWith("Warning ").And.Contain(Cand.OtherRight.ToString());
    }

    [Theory(DisplayName = "500b: the rights of the next rows are asked together: 500 candidates of 500 rights take 5 questions, of one right 1")]
    [InlineData(500, 5)]
    [InlineData(1, 1)]
    public async Task ManyRights_AreAskedTogether(int rights, int questions)
    {
        var ids = Enumerable.Range(0, rights).Select(_ => Guid.NewGuid()).ToArray();
        for (var i = 0; i < 500; i++)
            Put(right: ids[i % rights]);
        foreach (var id in ids)
            _access.Walled.Add(id); // nothing to show: the whole scan budget is read

        var page = await ListAsync();

        page!.Items.Should().BeEmpty();
        _access.ManyAsked.Should().HaveCount(questions).And.OnlyContain(n => n <= ReviewQueueService.RightsPerAsk);
        _access.CallerChecks.Select(c => c.RightId).Should().OnlyHaveUniqueItems().And.BeEquivalentTo(ids);
    }

    [Fact(DisplayName = "500b must-fire: a right the answer leaves out is not readable, and the page is incomplete")]
    public async Task ARightWithoutAnAnswer_IsNotReadable()
    {
        var mine = Put();
        for (var i = 0; i < 3; i++)
            Put(right: Cand.OtherRight);
        _access.FaultedRights.Add(Cand.OtherRight);

        var page = await ListAsync();

        page!.Items.Select(i => i.CandidateId).Should().Equal(mine.Id);
        page.Incomplete.Should().BeTrue();
        _access.ManyAsked.Should().Equal(2);
    }

    [Theory(DisplayName = "500b must-fire: a store that left rows out makes the page incomplete for every caller, whatever they may read; the answer says no more than that")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RowsTheStoreLeftOut_MakeThePageIncomplete(bool readable)
    {
        Put();
        if (!readable)
            _access.Walled.Add(Cand.Right);
        _store.LeftOut = true;

        var page = await ListAsync();

        page.Should().BeEquivalentTo(new { Incomplete = true, Continuation = (string?)null });
        page!.Items.Should().HaveCount(readable ? 1 : 0);
        typeof(ReviewQueuePage).GetProperties().Select(p => p.Name).Should().BeEquivalentTo("Items", "Continuation", "Incomplete");
    }

    [Fact(DisplayName = "501: a page with every check answered is not incomplete")]
    public async Task AnsweredChecks_AreNotIncomplete()
    {
        Put();

        (await ListAsync())!.Incomplete.Should().BeFalse();
    }

    [Fact(DisplayName = "501: an item's age is the days since its earliest source")]
    public async Task Age_IsFromTheEarliestSource()
    {
        Put();

        var item = (await ListAsync())!.Items.Single();

        item.ReceivedOn.Should().Be(new DateOnly(2026, 12, 2));
        item.AgeDays.Should().Be(10);
    }

    [Fact(DisplayName = "501: when no read check answers and one faults the read fails; nothing is returned")]
    public async Task AFaultedCheck_FailsTheRead()
    {
        Put();
        _access.Faults = true;

        var read = () => ListAsync();

        await read.Should().ThrowAsync<CandidateUnavailableException>();
    }

    [Fact(DisplayName = "501: the stand-in store's query is unavailable, never an empty page")]
    public async Task TheStandInStore_IsUnavailable()
    {
        var service = Service(new UnavailableCandidateStore());

        var list = () => service.ListAsync(Filter(), Person(), CancellationToken.None);
        var export = () => service.LabelledExamplesAsync(25, null, Person(), CancellationToken.None);

        await list.Should().ThrowAsync<CandidateUnavailableException>();
        await export.Should().ThrowAsync<CandidateUnavailableException>();
    }

    [Fact(DisplayName = "500b must-fire: the shown reasons hold one code for a weak right match, an untrusted code or both, in one order; the other reasons and the stored ones stay")]
    public void TheShownReasons_HoldOneCodeForBothCauses()
    {
        static DocketCandidate Of(RightMatch match, SignalMapTrust trust) =>
            Cand.Candidate(Cand.Signal(channel: CandidateChannel.Email, match: match, trust: trust, failedChecks: ["check"]));
        var candidates = new[] { Of(RightMatch.Weak, SignalMapTrust.Green), Of(RightMatch.Exact, SignalMapTrust.Red), Of(RightMatch.Weak, SignalMapTrust.Red) };

        foreach (var candidate in candidates)
        {
            string[] expected = [GateCodes.PostCheckFailed, ReviewQueueCodes.CheckRightAndType];
            ReviewCardBuilder.Item(candidate, Today).BandReasons.Should().Equal(expected);
            ReviewCardBuilder.Card(candidate, Today, Visible(candidate), ReviewReviewer.None).Candidate.BandReasons.Should().Equal(expected);
        }

        candidates[2].BandReasons.Should().Contain([GateCodes.RightMatchWeak, GateCodes.SignalTrustRed]);
        ReviewCardBuilder.Item(Cand.Candidate(Cand.Signal(channel: CandidateChannel.Email)), Today).BandReasons.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: of the stored reasons a candidate from an office feed is shown with a closed list, and always with the one for right and type; must-not-fire: one from mail keeps every reason, its band, method and confidence")]
    public void AFeedCandidate_IsShownWithAClosedListOfReasons()
    {
        string[] stored =
        [
            GateCodes.RightMatchWeak, GateCodes.SignalTrustRed, GateCodes.AiBelowThreshold, GateCodes.AiConfidenceUnusable, GateCodes.PostCheckFailed, GateCodes.FactsConflict,
            .. DualPathCodes.All, "rules.gate.a_later_code",
        ];
        static DocketCandidate Of(CandidateChannel channel, params string[] reasons) =>
            Cand.Candidate(Cand.Signal(channel: channel, method: ResolutionMethod.Ai, confidence: 0.95, threshold: 0.9)) with { BandReasons = reasons };
        static ReviewCard Shown(DocketCandidate candidate) => ReviewCardBuilder.Card(candidate, Today, Visible(candidate), ReviewReviewer.None);

        var feed = Shown(Of(CandidateChannel.OfficeFeed, stored));
        var mail = Shown(Of(CandidateChannel.Email, stored));

        feed.Candidate.BandReasons.Should().Equal(
            "rules.dualpath.date_differs", "rules.dualpath.facts_differ", "rules.dualpath.plan_differs", "rules.gate.facts_conflict", "rules.gate.post_check_failed",
            "rules.review.check_right_and_type");
        (feed.Candidate.Band, feed.Method, feed.Confidence).Should().Be(("red", null, null));
        Shown(Of(CandidateChannel.OfficeFeed)).Candidate.BandReasons.Should().Equal("rules.review.check_right_and_type");
        mail.Candidate.BandReasons.Should().BeEquivalentTo(stored.Skip(2).Append("rules.review.check_right_and_type"));
        (mail.Candidate.Band, mail.Method, mail.Confidence).Should().Be(("yellow", "Ai", 0.95));
    }

    [Fact(DisplayName = "500b must-fire: a corrected feed candidate is the same labelled example whatever its stored band, cause, method and confidence; must-not-fire: one from mail keeps them")]
    public void ALabelledExample_IsTheSameForEveryFeedCandidate()
    {
        static LabelledExample Of(
            RightMatch match, SignalMapTrust trust, ResolutionMethod method = ResolutionMethod.Code, double? confidence = null, CandidateChannel channel = CandidateChannel.OfficeFeed)
        {
            var original = Cand.Candidate(Cand.Signal(channel: channel, match: match, trust: trust, method: method, confidence: confidence, threshold: confidence is null ? null : 0.9));
            return LabelledExampleExporter.From(original with
            {
                State = CandidateState.Corrected,
                ActionEventId = Action,
                Original = original,
                Correction = new CandidateCorrection(Cand.Person, DateTimeOffset.UnixEpoch, null, new DateOnly(2026, 12, 3), null),
            }, Words())!;
        }

        var feed = new[]
        {
            Of(RightMatch.Exact, SignalMapTrust.Green), Of(RightMatch.Weak, SignalMapTrust.Green), Of(RightMatch.Exact, SignalMapTrust.Red),
            Of(RightMatch.Exact, SignalMapTrust.Green, ResolutionMethod.Title), Of(RightMatch.Exact, SignalMapTrust.Green, ResolutionMethod.Ai, 0.95),
        }.Select(e => JsonSerializer.Serialize(e, JsonSerializerOptions.Web)).Distinct().ToList();
        feed.Should().ContainSingle().Which.Should()
            .Contain("\"band\":\"red\"").And.Contain("\"method\":null").And.Contain("\"confidence\":null").And.NotContain("rules.gate");

        var mail = Of(RightMatch.Exact, SignalMapTrust.Green, ResolutionMethod.Ai, 0.95, CandidateChannel.Email);
        (mail.Band, mail.Method, mail.Confidence).Should().Be(("yellow", "Ai", 0.95));
    }

    [Fact(DisplayName = "501 AC2, AC7: the card carries sources, spans, facts with grounding and the plan as a preview; evidence text is withheld")]
    public void TheCard_CarriesSpansFactsAndPlanPreview()
    {
        var candidate = Cand.Candidate(Cand.Signal(
            facts: [Cand.Fact("assetNumber", "7654321", start: 14), new ExtractedFact("kindCode", "B2")],
            plan: new ProposedPlan("{\"tasks\":[{\"code\":\"X\"}]}", "sha256:abc", "release-1")));

        var card = ReviewCardBuilder.Card(candidate, Today, Visible(candidate), ReviewReviewer.None);

        card.Sources.Should().Equal(new ReviewCardSource("OfficeFeed", "feed-1", new DateOnly(2026, 12, 2)));
        card.Facts.Should().Equal(
            new ReviewCardFact("assetNumber", "7654321", "shown", new ReviewCardSpan("doc-1", 14, 7)),
            new ReviewCardFact("kindCode", "B2", "shown", null));
        card.Evidence.Should().Equal(new ReviewCardEvidence("assetNumber", "doc-1", 14, 7, null, "withheld"));
        card.Plan!.Label.Should().Be("preview");
        card.Plan.PlanHash.Should().Be("sha256:abc");
        card.Plan.ReleaseId.Should().Be("release-1");
        card.Plan.Plan!.Value.GetProperty("tasks")[0].GetProperty("code").GetString().Should().Be("X");
    }

    [Fact(DisplayName = "501: a card with no plan has none; a stored plan that is not JSON keeps its hash and shows no body")]
    public void TheCard_WithoutAReadablePlan()
    {
        ReviewCardBuilder.Card(Cand.Candidate(), Today, Visible(Cand.Candidate()), ReviewReviewer.None).Plan.Should().BeNull();

        var candidate = Cand.Candidate(Cand.Signal(plan: new ProposedPlan("not json", "sha256:abc", "release-1")));
        var card = ReviewCardBuilder.Card(candidate, Today, Visible(candidate), ReviewReviewer.None);

        card.Plan!.Plan.Should().BeNull();
        card.Plan.PlanHash.Should().Be("sha256:abc");
    }

    [Fact(DisplayName = "501 uac-r2: a withheld value takes its span, evidence, plan body and plan hash off the card")]
    public void AWithheldValue_LeavesTheCard()
    {
        var candidate = Cand.Candidate(Cand.Signal(
            facts: [Cand.Fact("assetNumber", "7654321"), Cand.Fact("kindCode", "B2-SECRET", start: 987654321)],
            plan: new ProposedPlan("{\"note\":\"B2-SECRET\"}", "sha256:abc", "release-1")));

        var card = ReviewCardBuilder.Card(candidate, Today, new ReviewCardVisibility([true, false], true, true, [true]), ReviewReviewer.None);

        card.Facts.Should().Equal(
            new ReviewCardFact("assetNumber", "7654321", "shown", new ReviewCardSpan("doc-1", 0, 7)),
            new ReviewCardFact("kindCode", null, "withheld", null));
        card.Evidence.Should().ContainSingle().Which.FactName.Should().Be("assetNumber");
        card.Plan.Should().Be(new ReviewCardPlan("preview", null, "release-1", "withheld", null));
        JsonSerializer.Serialize(card, JsonSerializerOptions.Web).Should().NotContain("B2-SECRET").And.NotContain("sha256:abc").And.NotContain("987654321");
    }

    [Fact(DisplayName = "501 uac-r2: the plan body needs the original's values too")]
    public void AWithheldOriginalValue_TakesThePlanOff()
    {
        var candidate = Cand.Candidate(Cand.Signal(plan: new ProposedPlan("{}", "sha256:abc", "release-1")));

        var card = ReviewCardBuilder.Card(candidate, Today, new ReviewCardVisibility([], OriginalFacts: false, true, [true]), ReviewReviewer.None);

        card.Plan!.PlanState.Should().Be("withheld");
        card.Plan.Plan.Should().BeNull();
        card.Plan.PlanHash.Should().BeNull();
    }

    [Fact(DisplayName = "501 uac-r2: the source document and a source reference are returned only when the caller can read them")]
    public async Task TheCard_NamesOnlyReadableSources()
    {
        var world = new CandidateSourceWorld();
        var hidden = Guid.NewGuid();
        var candidate = Cand.Candidate() with
        {
            SourceDocumentId = hidden,
            Sources =
            [
                new CandidateSource(CandidateChannel.Email, CandidateSourcePart.Email(CandidateSourceWorld.Email).ToRef(), Today),
                new CandidateSource(CandidateChannel.Email, CandidateSourcePart.Email(hidden).ToRef(), Today),
                new CandidateSource(CandidateChannel.OfficeFeed, "feed-1", Today),
            ],
        };

        var card = await CardAsync(world, candidate);
        var readable = await CardAsync(world, candidate with { SourceDocumentId = CandidateSourceWorld.Attachment });

        card.SourceDocumentId.Should().BeNull();
        card.Sources.Select(s => s.SignalRef).Should().Equal(CandidateSourcePart.Email(CandidateSourceWorld.Email).ToRef(), null, null);
        card.Sources.Should().OnlyContain(s => s.ReceivedOn == Today);
        card.Sources.Select(s => s.Channel).Should().Equal("Email", "Email", "OfficeFeed");
        readable.SourceDocumentId.Should().Be(CandidateSourceWorld.Attachment);
    }

    [Fact(DisplayName = "501 uac-r2: a value typed in a correction, with no span, is shown to the person who typed it and to nobody else")]
    public async Task ATypedValue_IsForItsTypistOnly()
    {
        var typed = new ExtractedFact("baseDate", "2026-12-01");
        var candidate = Cand.Candidate(Cand.Signal(plan: new ProposedPlan("{}", "sha256:abc", "release-1"))) with
        {
            // The second fact has no span and no correction set it.
            Facts = [typed, new ExtractedFact("assetNumber", "7654321")],
            Correction = new CandidateCorrection(Cand.Person, DateTimeOffset.UnixEpoch, null, null, [typed]),
        };
        var world = new CandidateSourceWorld();

        var typist = await CardAsync(world, candidate, Cand.Person);
        var other = await CardAsync(world, candidate, Cand.Reviewer);
        var nobody = await CardAsync(world, candidate);

        typist.Facts.Select(f => f.Value).Should().Equal("2026-12-01", null);
        other.Facts.Select(f => f.Value).Should().Equal(null, null);
        nobody.Facts.Select(f => f.Value).Should().Equal(null, null);
    }

    [Theory(DisplayName = "501 uac-r2: only email:{id} and document:{id} name a part whose read can be checked")]
    [InlineData("email:50000000-0000-4000-8000-0000000000e1", true)]
    [InlineData("document:50000000-0000-4000-8000-0000000000d1", true)]
    [InlineData("doc-1", false)]
    [InlineData("document:not-an-id", false)]
    [InlineData("document:00000000-0000-0000-0000-000000000000", false)]
    [InlineData("attachment:50000000-0000-4000-8000-0000000000d1", false)]
    [InlineData(null, false)]
    public void SourceParts_AreRead(string? sourceRef, bool parses)
    {
        CandidateSourcePart.TryParse(sourceRef, out var part).Should().Be(parses);
        if (parses)
            part.ToRef().Should().Be(sourceRef);
    }

    [Fact(DisplayName = "501 uac-r2: each source part is asked once; a fact with no part is withheld without a question")]
    public async Task Visibility_AsksEachPartOnce()
    {
        var world = new CandidateSourceWorld();
        var facts = new[]
        {
            CandidateSourceWorld.EmailFact("a", "1"), CandidateSourceWorld.EmailFact("b", "2"),
            CandidateSourceWorld.AttachmentFact("c", "3"), CandidateSourceWorld.AttachmentFact("d", "4"),
            new ExtractedFact("e", "5"), Cand.Fact("f", "6"),
        };

        var readable = await VisibilityAsync(world, facts);

        readable.Should().Equal(true, true, true, true, false, false);
        world.EmailChecks.Should().Equal(CandidateSourceWorld.Email);
        world.DocumentChecks.Should().Equal(CandidateSourceWorld.Attachment);
    }

    [Fact(DisplayName = "501 uac-r2: a source reader that faults or is not registered withholds, never shows")]
    public async Task Visibility_FailsClosed()
    {
        var facts = new[] { CandidateSourceWorld.EmailFact("a", "1"), CandidateSourceWorld.AttachmentFact("c", "3") };

        var faulted = await VisibilityAsync(new CandidateSourceWorld { Faults = true }, facts);
        var unregistered = await VisibilityAsync(null, facts);

        faulted.Should().Equal(false, false);
        unregistered.Should().Equal(false, false);
    }

    [Fact(DisplayName = "501 uac-r2: the list takes a candidate's state from its payload, whatever the store's page holds")]
    public async Task TheList_TakesStateFromThePayload()
    {
        var open = Cand.Candidate();
        var done = Cand.Candidate() with { State = CandidateState.Confirmed, ActionEventId = Action };
        var dismissed = Cand.Candidate() with { State = CandidateState.Dismissed };
        var page = await ListAsync(store: Superset(done, open, dismissed));

        page!.Items.Should().ContainSingle().Which.CandidateId.Should().Be(open.Id);
    }

    /// <summary>A store that answers these rows to any query.</summary>
    private static ICandidateStore Superset(params DocketCandidate[] rows)
    {
        var store = new Mock<ICandidateStore>(MockBehavior.Strict);
        store.Setup(s => s.QueryAsync(It.IsAny<CandidateQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(new CandidatePage(rows, false, false));
        return store.Object;
    }

    private static Task<IReadOnlyList<bool>> VisibilityAsync(CandidateSourceWorld? world, IReadOnlyList<ExtractedFact> facts) =>
        WithVisibilityAsync(world, (visibility, http) => visibility.ReadableAsync(facts, http, CancellationToken.None));

    private static async Task<ReviewCard> CardAsync(CandidateSourceWorld world, DocketCandidate candidate, Guid? reviewer = null) =>
        ReviewCardBuilder.Card(candidate, Today,
            await WithVisibilityAsync(world, (visibility, http) => visibility.CardAsync(candidate, reviewer, http, CancellationToken.None)), ReviewReviewer.None);

    private static ReviewCardVisibility Visible(DocketCandidate candidate) =>
        new(candidate.Facts.Select(_ => true).ToList(), true, true, candidate.Sources.Select(_ => true).ToList());

    private static async Task<T> WithVisibilityAsync<T>(CandidateSourceWorld? world, Func<CandidateFactVisibility, HttpContext, Task<T>> ask)
    {
        var services = new ServiceCollection();
        if (world is not null)
        {
            var person = Guid.NewGuid();
            var callers = new Mock<ICallerSystemUserResolver>();
            callers.Setup(c => c.ResolveAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(CallerSystemUserResolution.Resolved(person.ToString("D")));
            var identities = new Mock<ISystemUserIdentityResolver>();
            identities.Setup(i => i.IsExternalAsync(person, It.IsAny<CancellationToken>())).ReturnsAsync(false);
            services.AddSingleton(callers.Object);
            services.AddSingleton(identities.Object);
            world.AddTo(services);
        }

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var visibility = new CandidateFactVisibility(scope.ServiceProvider, NullLogger<CandidateFactVisibility>.Instance);
        var http = new DefaultHttpContext { User = Cand.User(), RequestServices = scope.ServiceProvider };
        return await ask(visibility, http);
    }

    [Fact(DisplayName = "501 AC4: a labelled example is codes, channel, method, band, confidence, fact names and what changed, and nothing else")]
    public void ALabelledExample_HoldsNoIdentifierOrValue()
    {
        var original = Cand.Candidate(Cand.Signal(
            channel: CandidateChannel.Email, method: ResolutionMethod.Ai, confidence: 0.75, threshold: 0.9,
            facts: [Cand.Fact("assetNumber", "7654321"), Cand.Fact("kindCode", "B2"), Cand.Fact("dropped", "secret-1")]));
        var corrected = original with
        {
            State = CandidateState.Corrected,
            ActionEventId = Action,
            OwnerId = Cand.Reviewer,
            DispositionedBy = Cand.Person,
            Resolution = original.Resolution with { ActionTypeCode = "US.PAT.OA.FINAL.MAILED" },
            Facts = [Cand.Fact("assetNumber", "7654322", start: 3), Cand.Fact("kindCode", "B2", start: 9), Cand.Fact("added", "secret-2")],
            Original = original,
            Correction = new CandidateCorrection(Cand.Person, DateTimeOffset.UnixEpoch, "US.PAT.OA.FINAL.MAILED", null, null),
        };

        var example = LabelledExampleExporter.From(corrected, Words("kindCode"))!;

        example.ActionTypeCode.Should().Be(Cand.Code);
        example.CorrectedActionTypeCode.Should().Be("US.PAT.OA.FINAL.MAILED");
        example.Channels.Should().Equal("Email");
        example.Method.Should().Be("Ai");
        example.Confidence.Should().Be(0.75);
        example.Band.Should().Be(original.Band.ToString().ToLowerInvariant());
        example.FactNames.Should().Equal("assetNumber", "kindCode", "unknown");
        example.CorrectedFactNames.Should().Equal("assetNumber", "kindCode", "unknown");
        example.ChangedFields.Should().Equal("actionTypeCode", "facts");
        example.ChangedFactNames.Should().Equal("assetNumber", "unknown");

        var json = JsonSerializer.Serialize(example, JsonSerializerOptions.Web);
        json.Should().NotContainAny("7654321", "7654322", "secret-", "doc-1", "feed-1", "2026", "50000000-", original.Id.ToString("D"));
        JsonDocument.Parse(json).RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "actionTypeCode", "correctedActionTypeCode", "channels", "method", "band", "confidence", "factNames", "correctedFactNames",
            "changedFields", "changedFactNames");
    }

    [Fact(DisplayName = "501: a code or a fact name that neither the release nor the extraction declares is exported as unknown")]
    public void AnUndeclaredWord_IsUnknown()
    {
        var original = Cand.Candidate(Cand.Signal(
            code: "JaneRoe.12HighStreet", facts: [Cand.Fact("janeRoe", "x"), Cand.Fact("baseDate", "2026-12-01"), Cand.Fact("Jane Roe", "y")]));

        var example = LabelledExampleExporter.From(original with { State = CandidateState.Corrected, Original = original, Facts = [] }, Words())!;

        example.ActionTypeCode.Should().Be("unknown");
        example.CorrectedActionTypeCode.Should().Be("unknown");
        example.FactNames.Should().Equal("baseDate", "unknown");
        example.ChangedFactNames.Should().Equal("baseDate", "unknown");
        example.ChangedFields.Should().Equal("facts");
    }

    [Fact(DisplayName = "501: the examples are the corrected candidates that keep an original; the query asks for corrected ones")]
    public async Task Examples_AreTheCorrectedCandidates()
    {
        _release = await CommittedReleaseAsync();
        var original = Cand.Candidate(Cand.Signal(facts: [Cand.Fact("notDeclared", "x")]));
        _store.Put(original with { State = CandidateState.Corrected, Original = original, OfficeDate = original.OfficeDate.AddDays(2) });
        Put(state: CandidateState.Confirmed, action: Action);
        Put();

        var page = await Service().LabelledExamplesAsync(25, null, Person(), CancellationToken.None);

        var example = page!.Examples.Should().ContainSingle().Subject;
        example.ChangedFields.Should().Equal("officeDate");
        example.ActionTypeCode.Should().Be(Cand.Code, "the committed release declares it");
        example.FactNames.Should().Equal("unknown");
        _store.Queries.Single().Scope.Should().Be(CandidateQueryScope.Corrected);
    }

    [Theory(DisplayName = "501: without a readable release there is no export")]
    [InlineData(ReleaseContentState.NotFound)]
    [InlineData(ReleaseContentState.Pending)]
    [InlineData(ReleaseContentState.Broken)]
    public async Task NoReadableRelease_FailsTheExport(ReleaseContentState state)
    {
        _release = _ => Task.FromResult(new ReleaseContentRead(state));

        var export = () => Service().LabelledExamplesAsync(25, null, Person(), CancellationToken.None);

        await export.Should().ThrowAsync<CandidateUnavailableException>();
    }

    /// <summary>A release that declares the two codes and the given facts.</summary>
    private static LabelledExampleWords Words(params string[] facts)
    {
        var declared = facts.Select(name => new CatalogDeclaredFact(name, CatalogFactType.Code, false)).ToList();
        var actions = new[] { Cand.Code, "US.PAT.OA.FINAL.MAILED" }
            .Select(code => new CatalogActionType(code, code, CatalogActionKind.Office, new ContentScope([], [], []), null, declared, []))
            .ToList();
        var catalog = CatalogSet.Create(
            [new KeyValuePair<string, CatalogDocument>("test.json", new CatalogDocument("TEST", null, default, [], actions, [], null))]).Value!;
        return LabelledExampleWords.Of(catalog);
    }

    [Fact(DisplayName = "501: the module registers the queue service over the intake's store and access registrations")]
    public void TheModule_RegistersTheService()
    {
        var services = new ServiceCollection();
        services.AddRulesModule();

        services.Should().ContainSingle(d => d.ServiceType == typeof(ReviewQueueService) && d.Lifetime == ServiceLifetime.Scoped);
    }
}
