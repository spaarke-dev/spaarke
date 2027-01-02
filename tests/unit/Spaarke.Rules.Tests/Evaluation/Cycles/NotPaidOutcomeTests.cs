using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Timeline;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.RenewalFixtures;
using TimelineFacts = Spaarke.Rules.Tests.Timeline.TimelineFixtures;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// Task 405ah: the renewal outcome "Not paid" (<see cref="RenewalPeriodOutcome.NotPaid"/>). The period is recorded and has no payment, so no later period is
/// planned unless a reinstatement left it behind; the outcome is a value of its own on the period's own row; and a right that has none is what it was.
/// </summary>
public sealed class NotPaidOutcomeTests
{
    private const string Open = "asset.renewal.openPeriodNumber";
    private const string Reinstatement = "asset.renewal.reinstatement.";
    private static readonly string Release = "sha256:" + new string('a', 64);

    /// <summary>The right as the facts state it when its period <paramref name="period"/> was not paid: recorded, with the period before it as the last paid one.</summary>
    private static Dictionary<string, FactValue> NotPaid(int period) => Patent("2020-02-18").Recorded(period, period == 1 ? null : period - 1);

    private static Dictionary<string, FactValue> Reinstated(Dictionary<string, FactValue> facts, int? limit) => facts
        .With(Reinstatement + "skippedThroughPeriod", Whole(limit)).With(Reinstatement + "reinstatedOn", Day("2026-12-01"))
        .With(Reinstatement + "hasDesignItemRows", FactValue.OfBoolean(false));

    private static ExpectedRenewalResult Expected(Dictionary<string, FactValue> facts) => ExpectedRenewal.For(Right(facts)).Single(r => r.Slot == PatentSlot);

    private static string Fingerprint(
        Dictionary<string, FactValue> facts, RenewalPeriodOutcome outcome = RenewalPeriodOutcome.NoOutcome, int period = 2, int planner = RenewalInputsFingerprint.PlannerNumber,
        params RenewalHistoryEntry[] history)
    {
        var fingerprint = RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
        {
            Slot = PatentSlot,
            ReleaseContentHash = Release,
            Facts = Snapshot(facts),
            RecordedDate = null,
            Period = period,
            PeriodOutcome = outcome,
            History = RenewalHistory.Of(history),
            ParentHistoryUnreadable = false,
            PlannerNumber = planner,
        });
        Assert.Null(fingerprint.NotReadable);
        return fingerprint.Value!;
    }

    private static RenewalHistoryEntry Row(int period, RenewalPeriodOutcome outcome) => new(period, period, outcome);

    [Theory(DisplayName = "405ah must-fire: after a period that was not paid nothing is planned, expected or projected, also with a later period open; the reason covers a period that was abandoned or not paid")]
    [InlineData(1)]
    [InlineData(2)]
    public void NotPaid_StopsTheNextPeriod(int period)
    {
        foreach (var facts in new[] { NotPaid(period), NotPaid(period).With(Open, Whole(period + 1)) })
        {
            var right = Right(facts);
            var plan = Evaluator.Evaluate(new EvaluationContext
            {
                Action = Action("US.PAT.GRANTED", Date("2020-02-18")),
                Facts = right.Facts,
                Rules = right.Rules,
                Calendars = right.Calendars,
                Parameters = [],
                Settings = right.Settings,
                AsOf = right.AsOf,
                CalendarKnownAt = right.CalendarKnownAt,
                OpenBlocks = [],
            });
            Assert.Empty(plan.Intents);
            var said = Assert.Single(plan.Diagnostics);
            Assert.Equal(PlanDiagnosticKind.Abandoned, said.Kind);
            Assert.Equal("The latest renewal period of the right was abandoned or not paid, so no later period is planned; information only.", said.Message);

            var expected = Expected(facts);
            Assert.Equal((ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.Abandoned, (int?)null, false), (expected.Status, expected.Code, expected.Period, expected.PaidOtherChannel));
            Assert.Empty(expected.Tasks);
        }

        // The timeline: no period after it, where a paid one has a next one.
        TimelineProjection Project(int paid) => TimelineProjector.Project(
            TimelineFacts.Context(TimelineFacts.InForce("2020-02-18", period, paid), [TimelineFacts.Maintenance()], [TimelineFacts.RecordedGrant("2020-02-18")]),
            TimelineFacts.Settings("P10Y", 20));
        Assert.Empty(Project(period - 1).Items);
        Assert.NotEmpty(Project(period).Items);

        // In the history of another period it is recorded and no payment, as an abandoned one is; not paid, not open, not not payable and not cancelled.
        var facts2 = Patent("2020-02-18");
        string Beside(RenewalPeriodOutcome outcome) => Fingerprint(facts2, period: 3, history: Row(period, outcome));
        Assert.Equal(Beside(RenewalPeriodOutcome.Abandoned), Beside(RenewalPeriodOutcome.NotPaid));
        Assert.DoesNotContain(Beside(RenewalPeriodOutcome.NotPaid),
            new[] { RenewalPeriodOutcome.Paid, RenewalPeriodOutcome.NoOutcome, RenewalPeriodOutcome.OnHold, RenewalPeriodOutcome.NotPayable, RenewalPeriodOutcome.Cancelled }.Select(Beside));
    }

    [Theory(DisplayName = "405ah must-not-fire: a not paid period at or below the limit of a reinstatement does not stop the next one; one above it does")]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, true)]
    [InlineData(2, 2, true)]
    [InlineData(2, 1, false)]
    [InlineData(1, null, false)]
    public void NotPaid_AtOrBelowTheLimit_DoesNotStop(int period, int? limit, bool planned)
    {
        var expected = Expected(Reinstated(NotPaid(period), limit));

        if (planned)
            Assert.Equal((ExpectedRenewalStatus.Planned, (int?)(limit + 1)), (expected.Status, expected.Period));
        else
            Assert.Equal((ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.Abandoned), (expected.Status, expected.Code));
    }

    [Fact(DisplayName = "405ah: the golden right whose latest recorded period is Not paid has nothing planned after it, with the information that it was abandoned or not paid")]
    public void TheSample_PlansNothingAfterIt()
    {
        var golden = GoldenFacts("renewal-not-paid-patent-us");
        var facts = golden.Names.ToDictionary(name => name, name => golden.TryGet(name, out var value) ? value : FactValue.Null, StringComparer.Ordinal);
        Assert.Equal((2L, 1L), (facts["asset.renewal.lastRecordedPeriod"].Integer, facts["asset.renewal.lastPaidPeriod"].Integer));

        OutcomePlan Plan(Dictionary<string, FactValue> of)
        {
            var right = Right(of);
            return Evaluator.Evaluate(new EvaluationContext
            {
                Action = Action("US.PAT.GRANTED", Date("2018-05-15")),
                Facts = right.Facts,
                Rules = right.Rules,
                Calendars = right.Calendars,
                Parameters = [],
                Settings = right.Settings,
                AsOf = right.AsOf,
                CalendarKnownAt = right.CalendarKnownAt,
                OpenBlocks = [],
            });
        }

        var plan = Plan(facts);
        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.Abandoned, Assert.Single(plan.Diagnostics).Kind);
        var expected = Expected(facts);
        Assert.Equal((ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.Abandoned, (int?)null), (expected.Status, expected.Code, expected.Period));

        // The control: the same right with its second period paid has a third one.
        var paid = facts.Recorded(2, 2);
        Assert.Equal(3, Assert.Single(Plan(paid).Intents.OfType<RaiseRenewalIntent>()).PeriodNumber);
    }

    [Fact(DisplayName = "405ah: Not paid on the period's own row is a value of its own in the fingerprint, and never taken as what the run itself wrote")]
    public void NotPaid_HasItsOwnFingerprint()
    {
        var facts = Patent("2020-02-18");
        var notPaid = Fingerprint(facts, RenewalPeriodOutcome.NotPaid);

        Assert.DoesNotContain(notPaid, Enum.GetValues<RenewalPeriodOutcome>().Except([RenewalPeriodOutcome.NotPaid]).Select(outcome => Fingerprint(facts, outcome)));
        Assert.Equal(notPaid, Fingerprint(facts, RenewalPeriodOutcome.NotPaid));
    }

    /// <summary>What the inputs of a right with no Not paid period gave before the value was there (planner 4), and give for every planner before the sources counted (8).</summary>
    [Theory(DisplayName = "405ah: the fingerprint of a right with no Not paid period is the one it had before the value was there, for each other outcome")]
    [InlineData(RenewalPeriodOutcome.NoOutcome, "44e0a2da8b2b18be4456f2be07d9523c", "aa051835199ff3fde0cb02977441d1a0")]
    [InlineData(RenewalPeriodOutcome.Paid, "ebf4dcbda2145ee7b34ee7811ec35df6", "5473536af8493bf3295b4b830b58f508")]
    [InlineData(RenewalPeriodOutcome.PaidOtherChannel, "17f72073287abb723386c30567c5aafc", "5473536af8493bf3295b4b830b58f508")]
    [InlineData(RenewalPeriodOutcome.PaidOtherChannelAtCreation, "44e0a2da8b2b18be4456f2be07d9523c", "5473536af8493bf3295b4b830b58f508")]
    [InlineData(RenewalPeriodOutcome.NotPayable, "723e8e9fb41412f81f5b2849601b846c", "94355b94c39f6bc27efd8d2d225c8f38")]
    [InlineData(RenewalPeriodOutcome.Abandoned, "a4db7fbc5cf7520795d3ec59d0cc9a36", "b06f8d7ac491a4d50c2df010fa672dd7")]
    [InlineData(RenewalPeriodOutcome.StandingAbandoned, "44e0a2da8b2b18be4456f2be07d9523c", "b06f8d7ac491a4d50c2df010fa672dd7")]
    [InlineData(RenewalPeriodOutcome.Lapsed, "4c959ac89f6e90cec5f89ab0b0e5e660", "b06f8d7ac491a4d50c2df010fa672dd7")]
    [InlineData(RenewalPeriodOutcome.Cancelled, "848e0c2dbad3ad729d44be88889c3647", "1e7720923493eb3373bbf50f09a6c8b8")]
    [InlineData(RenewalPeriodOutcome.OnHold, "04ce0ec2daf2b4b38020eea91cab927f", "aa051835199ff3fde0cb02977441d1a0")]
    public void ARightWithoutNotPaid_KeepsItsFingerprintInputs(RenewalPeriodOutcome outcome, string own, string beside)
    {
        var facts = Patent("2020-02-18");
        Assert.Equal((2, own, beside), (RenewalInputsFingerprint.TextFormat, Fingerprint(facts, outcome, planner: 7), Fingerprint(facts, period: 3, planner: 7, history: Row(1, outcome))));
    }

    [Fact(DisplayName = "405ah: every other outcome has its fixed fingerprint above")]
    public void EveryOtherOutcome_HasItsFixedValue() => Assert.Equal(
        Enum.GetValues<RenewalPeriodOutcome>().Except([RenewalPeriodOutcome.NotPaid]),
        typeof(NotPaidOutcomeTests).GetMethod(nameof(ARightWithoutNotPaid_KeepsItsFingerprintInputs))!.GetCustomAttributesData()
            .Where(a => a.AttributeType == typeof(InlineDataAttribute))
            .Select(a => (RenewalPeriodOutcome)((IReadOnlyList<System.Reflection.CustomAttributeTypedArgument>)a.ConstructorArguments[0].Value!)[0].Value!));
}
