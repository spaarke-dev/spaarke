using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.ReviewQueue;

/// <summary>spaarke-rules-engine-r1 task 501: the review queue's reads, card and labelled examples over the intake's in-memory fakes.</summary>
public sealed class ReviewQueueTests
{
    private static readonly DateOnly Today = new(2026, 12, 12);
    private static readonly Guid Action = Guid.Parse("50000000-0000-4000-8000-0000000000ac");

    private readonly InMemoryCandidateStore _store = new();
    private readonly FakeCandidateAccess _access = new();

    private ReviewQueueService Service() => new(_store, _access, new FixedTime());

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

    private Task<ReviewQueuePage?> ListAsync(ReviewQueueFilter? filter = null) =>
        Service().ListAsync(filter ?? new ReviewQueueFilter(25, null, null, null, null, null), Cand.User(), CancellationToken.None);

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

    [Fact(DisplayName = "501 AC5: a red item shows its owner; an unowned red item is flagged as needing one; a yellow one is not")]
    public async Task AnUnownedRedItem_NeedsAnOwner()
    {
        var unowned = Put(ConfidenceBand.Red);
        var owned = Put(ConfidenceBand.Red, owner: Cand.Reviewer);
        var yellow = Put();

        var items = (await ListAsync())!.Items.ToDictionary(i => i.CandidateId);

        items[unowned.Id].NeedsOwner.Should().BeTrue();
        items[owned.Id].NeedsOwner.Should().BeFalse();
        items[owned.Id].OwnerId.Should().Be(Cand.Reviewer);
        items[yellow.Id].NeedsOwner.Should().BeFalse();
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

    [Fact(DisplayName = "501: a page whose candidates are all unreadable is empty and still continues")]
    public async Task AFullyWithheldPage_Continues()
    {
        Put(right: Cand.OtherRight);
        Put(right: Cand.OtherRight);
        _access.Walled.Add(Cand.OtherRight);

        var page = await ListAsync(new ReviewQueueFilter(1, null, null, null, null, null));

        page!.Items.Should().BeEmpty();
        page.Continuation.Should().NotBeNull();
    }

    [Fact(DisplayName = "501: the next page starts from the store's continuation; a token the store did not issue gives no page")]
    public async Task Paging_UsesTheStoresToken()
    {
        var all = new[] { Put().Id, Put().Id, Put().Id };

        var first = await ListAsync(new ReviewQueueFilter(2, null, null, null, null, null));
        var second = await ListAsync(new ReviewQueueFilter(2, first!.Continuation, null, null, null, null));
        var foreign = await ListAsync(new ReviewQueueFilter(2, "someone-elses", null, null, null, null));

        first.Items.Concat(second!.Items).Select(i => i.CandidateId).Should().BeEquivalentTo(all);
        second.Continuation.Should().BeNull();
        foreign.Should().BeNull();
    }

    [Fact(DisplayName = "501: the owner, band, office and age filters are the store query's; age counts back from today")]
    public async Task Filters_BecomeTheQuery()
    {
        await ListAsync(new ReviewQueueFilter(10, null, Cand.Reviewer, ConfidenceBand.Red, "US", 7));

        _store.Queries.Should().ContainSingle().Which.Should().Be(new CandidateQuery(
            CandidateQueryScope.Open, 10, null, Cand.Reviewer, ConfidenceBand.Red, "US", Today.AddDays(-7)));
    }

    [Fact(DisplayName = "501: an item's age is the days since its earliest source")]
    public async Task Age_IsFromTheEarliestSource()
    {
        Put();

        var item = (await ListAsync())!.Items.Single();

        item.ReceivedOn.Should().Be(new DateOnly(2026, 12, 2));
        item.AgeDays.Should().Be(10);
    }

    [Fact(DisplayName = "501: a read check that faults fails the read; nothing is returned")]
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
        var service = new ReviewQueueService(new UnavailableCandidateStore(), _access, new FixedTime());

        var list = () => service.ListAsync(new ReviewQueueFilter(25, null, null, null, null, null), Cand.User(), CancellationToken.None);
        var export = () => service.LabelledExamplesAsync(25, null, CancellationToken.None);

        await list.Should().ThrowAsync<CandidateUnavailableException>();
        await export.Should().ThrowAsync<CandidateUnavailableException>();
    }

    [Fact(DisplayName = "501 AC2, AC7: the card carries sources, spans, facts with grounding and the plan as a preview; evidence text is withheld")]
    public void TheCard_CarriesSpansFactsAndPlanPreview()
    {
        var candidate = Cand.Candidate(Cand.Signal(
            facts: [Cand.Fact("assetNumber", "7654321", start: 14), new ExtractedFact("kindCode", "B2")],
            plan: new ProposedPlan("{\"tasks\":[{\"code\":\"X\"}]}", "sha256:abc", "release-1")));

        var card = ReviewCardBuilder.Card(candidate, Today, [true, true]);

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
        ReviewCardBuilder.Card(Cand.Candidate(), Today, []).Plan.Should().BeNull();

        var card = ReviewCardBuilder.Card(Cand.Candidate(Cand.Signal(plan: new ProposedPlan("not json", "sha256:abc", "release-1"))), Today, []);

        card.Plan!.Plan.Should().BeNull();
        card.Plan.PlanHash.Should().Be("sha256:abc");
    }

    [Fact(DisplayName = "501 uac-r2: a withheld value leaves the card, and the plan body computed from the facts with it")]
    public void AWithheldValue_LeavesTheCard()
    {
        var candidate = Cand.Candidate(Cand.Signal(
            facts: [Cand.Fact("assetNumber", "7654321"), Cand.Fact("kindCode", "B2-SECRET")],
            plan: new ProposedPlan("{\"note\":\"B2-SECRET\"}", "sha256:abc", "release-1")));

        var card = ReviewCardBuilder.Card(candidate, Today, [true, false]);

        card.Facts.Select(f => (f.Value, f.ValueState)).Should().Equal(("7654321", "shown"), ((string?)null, "withheld"));
        card.Plan!.PlanState.Should().Be("withheld");
        card.Plan.Plan.Should().BeNull();
        JsonSerializer.Serialize(card, JsonSerializerOptions.Web).Should().NotContain("B2-SECRET");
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
        var store = new Mock<ICandidateStore>(MockBehavior.Strict);
        store.Setup(s => s.QueryAsync(It.IsAny<CandidateQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CandidatePage([done, open, dismissed], null));

        var page = await new ReviewQueueService(store.Object, _access, new FixedTime())
            .ListAsync(new ReviewQueueFilter(25, null, null, null, null, null), Cand.User(), CancellationToken.None);

        page!.Items.Should().ContainSingle().Which.CandidateId.Should().Be(open.Id);
    }

    private static async Task<IReadOnlyList<bool>> VisibilityAsync(CandidateSourceWorld? world, IReadOnlyList<ExtractedFact> facts)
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
        return await visibility.ReadableAsync(facts, http, CancellationToken.None);
    }

    [Fact(DisplayName = "501 AC4: a labelled example is codes, channel, method, band, confidence, fact names and what changed, and nothing else")]
    public void ALabelledExample_HoldsNoIdentifierOrValue()
    {
        var original = Cand.Candidate(Cand.Signal(
            method: ResolutionMethod.Ai, confidence: 0.75, threshold: 0.9,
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

        var example = LabelledExampleExporter.From(corrected)!;

        example.ActionTypeCode.Should().Be(Cand.Code);
        example.CorrectedActionTypeCode.Should().Be("US.PAT.OA.FINAL.MAILED");
        example.Channels.Should().Equal("OfficeFeed");
        example.Method.Should().Be("Ai");
        example.Confidence.Should().Be(0.75);
        example.Band.Should().Be(original.Band.ToString().ToLowerInvariant());
        example.FactNames.Should().Equal("assetNumber", "dropped", "kindCode");
        example.CorrectedFactNames.Should().Equal("added", "assetNumber", "kindCode");
        example.ChangedFields.Should().Equal("actionTypeCode", "facts");
        example.ChangedFactNames.Should().Equal("added", "assetNumber", "dropped");

        var json = JsonSerializer.Serialize(example, JsonSerializerOptions.Web);
        json.Should().NotContainAny("7654321", "7654322", "secret-", "doc-1", "feed-1", "2026", "50000000-", original.Id.ToString("D"));
        JsonDocument.Parse(json).RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "actionTypeCode", "correctedActionTypeCode", "channels", "method", "band", "confidence", "factNames", "correctedFactNames",
            "changedFields", "changedFactNames");
    }

    [Fact(DisplayName = "501: a fact name that is not a name is left out of the example")]
    public void ATextThatIsNotAName_IsNotExported()
    {
        var original = Cand.Candidate(Cand.Signal(facts: [Cand.Fact("Jane Roe, 12 High Street", "x")]));

        var example = LabelledExampleExporter.From(original with { State = CandidateState.Corrected, Original = original, Facts = [] })!;

        example.FactNames.Should().BeEmpty();
        example.ChangedFactNames.Should().BeEmpty();
        example.ChangedFields.Should().Equal("facts");
    }

    [Fact(DisplayName = "501: the examples are the corrected candidates that keep an original; the query asks for corrected ones")]
    public async Task Examples_AreTheCorrectedCandidates()
    {
        var original = Cand.Candidate();
        _store.Put(original with { State = CandidateState.Corrected, Original = original, OfficeDate = original.OfficeDate.AddDays(2) });
        Put(state: CandidateState.Confirmed, action: Action);
        Put();

        var page = await Service().LabelledExamplesAsync(25, null, CancellationToken.None);

        page!.Examples.Should().ContainSingle().Which.ChangedFields.Should().Equal("officeDate");
        _store.Queries.Single().Scope.Should().Be(CandidateQueryScope.Corrected);
    }

    [Fact(DisplayName = "501: the module registers the queue service over the intake's store and access registrations")]
    public void TheModule_RegistersTheService()
    {
        var services = new ServiceCollection();
        services.AddRulesModule();

        services.Should().ContainSingle(d => d.ServiceType == typeof(ReviewQueueService) && d.Lifetime == ServiceLifetime.Scoped);
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Today.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero);
    }
}
