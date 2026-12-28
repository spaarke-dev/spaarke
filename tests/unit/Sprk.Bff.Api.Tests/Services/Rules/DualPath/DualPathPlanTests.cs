using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Intake.DualPath;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.DualPath;

/// <summary>spaarke-rules-engine-r1 task 510 (FR-34): the computed plans of the two paths are compared by what they compute, not by their bytes.</summary>
public sealed class DualPathPlanTests
{
    private static readonly Guid FeedAction = Guid.Parse("51000000-0000-4000-8000-0000000000f1");
    private static readonly Guid MailAction = Guid.Parse("51000000-0000-4000-8000-0000000000e1");

    private readonly DualPathVerifier _verifier = new();

    [Fact(DisplayName = "510: plans for two different Action ids that compute the same dates agree, though their hashes, intent ids and block ids differ")]
    public void SamePlans_ForDifferentActionIds_Agree()
    {
        var feedPlan = Dp.Plan(FeedAction, new LocalDate(2027, 3, 1), new LocalDate(2027, 6, 1), remedy: true);
        var mailPlan = Dp.Plan(MailAction, new LocalDate(2027, 3, 1), new LocalDate(2027, 6, 1), remedy: true);
        feedPlan.PlanHash.Should().NotBe(mailPlan.PlanHash, "the Action id is hashed into every intent id");

        var verdict = _verifier.Verify(Dp.Feed(plan: feedPlan), Dp.Email(plan: mailPlan));

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.PlanCompared.Should().BeTrue();
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Yellow);
    }

    [Fact(DisplayName = "510: plans that compute due dates a day apart are red with both dates")]
    public void OneDayPlanDifference_IsRed_WithBothDates()
    {
        var verdict = _verifier.Verify(
            Dp.Feed(plan: Dp.Plan(FeedAction, new LocalDate(2027, 3, 1))),
            Dp.Email(plan: Dp.Plan(MailAction, new LocalDate(2027, 3, 2))));

        verdict.Outcome.Should().Be(DualPathOutcome.PlanDiffers);
        verdict.Differences.Should().BeEquivalentTo(
        [
            new DualPathDifference("plan:CreateTask:US-PAT-OA-NONFINAL:ssp:computedDate", "2027-03-01", "2027-03-02"),
            new DualPathDifference("plan:CreateTask:US-PAT-OA-NONFINAL:ssp:dueDate", "2027-03-01", "2027-03-02"),
        ]);
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
        verdict.Candidate.BandReasons.Should().Contain([DualPathCodes.PlanDiffers, GateCodes.FactsConflict]);
        verdict.Candidate.Facts.Where(f => f.Name == "dualPath.plan:CreateTask:US-PAT-OA-NONFINAL:ssp:dueDate").Select(f => f.Value)
            .Should().BeEquivalentTo(["2027-03-01", "2027-03-02"]);
    }

    [Theory(DisplayName = "510: a plan that a later build stored (tests/fixtures/rules-plans) is read and compared, not reported unreadable")]
    [MemberData(nameof(StoredPlanFixtures.OfTheSharedAction), MemberType = typeof(StoredPlanFixtures))]
    public void AStoredPlanOfALaterBuild_IsCompared(string fixture)
    {
        var stored = new ProposedPlan(StoredPlanFixtures.Json(fixture), StoredPlanFixtures.Hash(fixture), "test-release.1");
        var other = new ProposedPlan(StoredPlanFixtures.Json("405c-scope-off"), StoredPlanFixtures.Hash("405c-scope-off"), "test-release.1");

        DualPathPlanComparer.Compare(stored, stored).Should().BeEmpty();
        DualPathPlanComparer.Compare(stored, other).Should().BeEquivalentTo(
            RenewalIntents(fixture).Select(i => new DualPathDifference("plan:" + i, DualPathPlanComparer.Present, DualPathPlanComparer.Absent)).ToArray(),
            "only the renewal's own intents differ; a diagnostic is no computed date");
    }

    /// <summary>The intents of the renewal period a stored plan holds; none where the fixture plans no renewal.</summary>
    private static IEnumerable<string> RenewalIntents(string fixture)
    {
        string[] tasks = fixture switch
        {
            "405c-do-not-renew" or "405k-do-not-renew" or "405f-do-not-renew" => ["do-not-pay", "due", "grace"],
            "405f-pay-auto" => ["due", "grace"],
            "405f-none" or "405f-paid-other-channel" => ["instruction", "due", "grace"],
            _ => [],
        };

        return tasks.Length == 0
            ? []
            : tasks.Select(t => "CreateTask:US-PAT-MAINTENANCE:period:1/" + t).Prepend("RaiseRenewal:US-PAT-MAINTENANCE:period:1");
    }

    [Theory(DisplayName = "510: a plan with an unknown kind or member is still unreadable")]
    [MemberData(nameof(StoredPlanFixtures.Unknown), MemberType = typeof(StoredPlanFixtures))]
    public void AStoredPlanWithUnknownContent_IsUnreadable(string fixture, string known, string unknown)
    {
        var (json, hash) = StoredPlanFixtures.WithUnknown(fixture, known, unknown);
        var good = new ProposedPlan(StoredPlanFixtures.Json(fixture), StoredPlanFixtures.Hash(fixture), "test-release.1");

        DualPathPlanComparer.Compare(good, new ProposedPlan(json, hash, "test-release.1")).Should().ContainSingle()
            .Which.Should().Be(new DualPathDifference("plan", DualPathPlanComparer.Readable, DualPathPlanComparer.Unreadable));
    }

    [Fact(DisplayName = "510: a statutory bar one plan has and the other lacks is a difference, with '(none)' for the missing date")]
    public void AFinalDueDate_OnlyOnePlanHas_IsADifference()
    {
        var verdict = _verifier.Verify(
            Dp.Feed(plan: Dp.Plan(FeedAction, new LocalDate(2027, 3, 1), new LocalDate(2027, 6, 1))),
            Dp.Email(plan: Dp.Plan(MailAction, new LocalDate(2027, 3, 1))));

        verdict.Outcome.Should().Be(DualPathOutcome.PlanDiffers);
        verdict.Differences.Should().ContainSingle().Which.Should().Be(
            new DualPathDifference("plan:CreateTask:US-PAT-OA-NONFINAL:ssp:finalDueDate", "2027-06-01", DualPathPlanComparer.None));
    }

    [Fact(DisplayName = "510: an intent only one plan has (a remedy in an open block) is a difference, whichever plan has it")]
    public void AnIntent_OnlyOnePlanHas_IsADifference()
    {
        var with = Dp.Plan(FeedAction, new LocalDate(2027, 3, 1), remedy: true);
        var without = Dp.Plan(MailAction, new LocalDate(2027, 3, 1));

        var forward = _verifier.Verify(Dp.Feed(plan: with), Dp.Email(plan: without));
        var backward = _verifier.Verify(Dp.Feed(plan: without), Dp.Email(plan: with));

        var field = "plan:CreateTask:US-PAT-OA-NONFINAL:" + Dp.OpenBlockB1 + "/ext1";
        forward.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference(field, "present", "absent"));
        backward.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference(field, "absent", "present"));
        forward.Candidate.Band.Should().Be(ConfidenceBand.Red);
        backward.Candidate.Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact(DisplayName = "510: two plans whose remedies go to different open blocks (B1 and B2) disagree, though the remedy and its dates are the same")]
    public void Remedies_InDifferentOpenBlocks_Disagree()
    {
        var verdict = _verifier.Verify(
            Dp.Feed(plan: Dp.Plan(FeedAction, new LocalDate(2027, 3, 1), remedy: true, openBlock: Dp.OpenBlockB1)),
            Dp.Email(plan: Dp.Plan(MailAction, new LocalDate(2027, 3, 1), remedy: true, openBlock: Dp.OpenBlockB2)));

        verdict.Outcome.Should().Be(DualPathOutcome.PlanDiffers);
        verdict.Differences.Should().BeEquivalentTo(
        [
            new DualPathDifference("plan:CreateTask:US-PAT-OA-NONFINAL:" + Dp.OpenBlockB1 + "/ext1", "present", "absent"),
            new DualPathDifference("plan:CreateTask:US-PAT-OA-NONFINAL:" + Dp.OpenBlockB2 + "/ext1", "absent", "present"),
        ]);
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact(DisplayName = "510: remedies to the same open block agree, and a member prefixed with each plan's own block id is compared without that prefix")]
    public void SameOpenBlock_AndOwnBlockMembers_Agree()
    {
        var verdict = _verifier.Verify(
            Dp.Feed(plan: Dp.Plan(FeedAction, new LocalDate(2027, 3, 1), remedy: true, openBlock: Dp.OpenBlockB2, ownBlockMember: true)),
            Dp.Email(plan: Dp.Plan(MailAction, new LocalDate(2027, 3, 1), remedy: true, openBlock: Dp.OpenBlockB2, ownBlockMember: true)));

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.PlanCompared.Should().BeTrue();
    }

    [Theory(DisplayName = "510: a plan with no text is unreadable (red), not an exception")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankPlan_IsUnreadable_NotAnException(string? text)
    {
        var good = Dp.Plan(FeedAction, new LocalDate(2027, 3, 1));
        var blank = new ProposedPlan(text!, "sha256:" + new string('a', 64), "2027.Q1");

        var verdict = _verifier.Verify(Dp.Feed(plan: good), Dp.Email(plan: blank));

        verdict.Outcome.Should().Be(DualPathOutcome.PlanDiffers);
        verdict.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference("plan", DualPathPlanComparer.Readable, DualPathPlanComparer.Unreadable));
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact(DisplayName = "510: a plan that cannot be read is red, never skipped")]
    public void AnUnreadablePlan_IsRed()
    {
        var good = Dp.Plan(FeedAction, new LocalDate(2027, 3, 1));
        var junk = new ProposedPlan("{ not a plan", "sha256:" + new string('a', 64), "2027.Q1");

        var verdict = _verifier.Verify(Dp.Feed(plan: good), Dp.Email(plan: junk));

        verdict.Outcome.Should().Be(DualPathOutcome.PlanDiffers);
        verdict.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference("plan", DualPathPlanComparer.Readable, DualPathPlanComparer.Unreadable));
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact(DisplayName = "510: when only one path has a plan there is nothing to compare, and the rest decides")]
    public void OnlyOnePlan_IsNotCompared()
    {
        var verdict = _verifier.Verify(Dp.Feed(plan: Dp.Plan(FeedAction, new LocalDate(2027, 3, 1))), Dp.Email());

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.PlanCompared.Should().BeFalse();
        verdict.Candidate.Plan.Should().NotBeNull();
    }

    [Fact(DisplayName = "510: when the date differs the plans are not compared (they differ because of it) and the date difference is the outcome")]
    public void ADateDifference_Short_CircuitsThePlans()
    {
        var verdict = _verifier.Verify(
            Dp.Feed(Dp.Dec1, plan: Dp.Plan(FeedAction, new LocalDate(2027, 3, 1))),
            Dp.Email(Dp.Dec2, plan: Dp.Plan(MailAction, new LocalDate(2027, 3, 2))));

        verdict.Outcome.Should().Be(DualPathOutcome.DateDiffers);
        verdict.PlanCompared.Should().BeFalse();
        verdict.Differences.Should().ContainSingle(d => d.Field == "officeDate");
    }

    [Fact(DisplayName = "510: the release a plan was computed under is not itself a difference")]
    public void TheRelease_IsNotCompared()
    {
        var verdict = _verifier.Verify(
            Dp.Feed(plan: Dp.Plan(FeedAction, new LocalDate(2027, 3, 1), release: "2027.Q1")),
            Dp.Email(plan: Dp.Plan(MailAction, new LocalDate(2027, 3, 1), release: "2027.Q2")));

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
    }
}
