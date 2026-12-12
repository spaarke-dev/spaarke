using System.Text;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Calendars.CalendarTestData;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>
/// A date-library trace step goes into a plan without loss (task 106 contract, Wave 3a review finding 1): the plan step renders the
/// same line as the date library, a notification fiction keeps its detail and a roll keeps its calendar, its version and whether it
/// left the calendar's coverage. Then the same through the plan JSON.
/// </summary>
public sealed class TraceStepFidelityTests
{
    private static readonly Instant After = Instant.FromUtc(2027, 6, 1, 0, 0);

    private static readonly OfficeCalendar Epo = LoadOne(WithEpoFictions(Union("EPO", "EPO-MUNICH", "EPO-BERLIN")));

    private static DateResult TenDayFiction() => DateChain.Empty
        .Anchor(Anchor.Of("documentDate", Date("2023-10-27")))
        .NotificationFiction(Epo, "EPO.R126", Anchor.Of("documentDate", Date("2023-10-27")), null)
        .Plus(DatePeriod.Parse("P4M"))
        .ToResult();

    private static DateResult ExcessFiction() => DateChain.Empty
        .Anchor(Anchor.Of("documentDate", Date("2027-02-10")))
        .Plus(DatePeriod.Parse("P4M"))
        .NotificationFiction(Epo, "EPO.R126", Anchor.Of("documentDate", Date("2027-02-10")), Anchor.Of("receivedDate", Date("2027-02-19")))
        .ToResult();

    private static DateResult LeavesCoverage() => DateChain.Empty
        .Anchor(Anchor.Of("due", Date("2027-12-31")))
        .ShiftDays(1)
        .Roll(RuleRollMode.Forward, Set(Office("OA")).AsOf("OA", After))
        .ToResult();

    private static DateResult RollsOverAWeekend() => DateChain.Empty
        .Anchor(Anchor.Of("due", Date("2027-06-12")))
        .Roll(RuleRollMode.Forward, Set(Office("OA")).AsOf("OA", After))
        .ToResult();

    public static TheoryData<string> Chains() => new() { "ten-day fiction", "excess fiction", "leaves coverage", "rolls over a weekend" };

    private static DateResult Chain(string name) => name switch
    {
        "ten-day fiction" => TenDayFiction(),
        "excess fiction" => ExcessFiction(),
        "leaves coverage" => LeavesCoverage(),
        "rolls over a weekend" => RollsOverAWeekend(),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory(DisplayName = "FR-09: every step of a fiction or roll chain renders the same line before and after TraceStep.From")]
    [MemberData(nameof(Chains))]
    public void From_ThenRender_IsTheDateLibraryLine(string chain)
    {
        var result = Chain(chain);

        var before = result.Trace.Select(step => step.Render()).ToList();
        var after = result.Trace.Select(step => TraceStep.From(step).Render()).ToList();

        Assert.Equal(before, after);
    }

    [Fact(DisplayName = "FR-09: a ten-day fiction keeps its line and its detail in the plan")]
    public void TenDayFiction_KeepsLineAndDetail()
    {
        var step = TraceStep.From(TenDayFiction().Trace[1]);

        Assert.Equal("10-day fiction -> deemed 2023-11-06", step.Render());
        var fiction = Assert.IsType<PlanNotificationFiction>(step.Fiction);
        Assert.Equal("EPO", fiction.CalendarId);
        Assert.Equal("EPO.R126", fiction.Code);
        Assert.Equal(NotificationFictionKind.DocumentDatePlusDays, fiction.Kind);
        Assert.Equal(10, fiction.AddedDays);
        Assert.Equal("EPC-R126", fiction.SourceRef);
        Assert.Equal(Date("2023-10-27"), fiction.DocumentDate);
    }

    [Fact(DisplayName = "FR-09: a roll that left the calendar's coverage renders as outside coverage, not as missing")]
    public void OutsideCoverageRoll_RendersOutsideCoverage()
    {
        var step = TraceStep.From(LeavesCoverage().Trace[^1]);

        Assert.Equal("roll forward -> outside calendar coverage", step.Render());
        Assert.Equal("forward", step.Argument);
        Assert.Equal(Date("2028-01-01"), step.Roll!.OutsideCoverageOn);
    }

    [Fact(DisplayName = "FR-09: a roll keeps its calendar and version; the explanation names them")]
    public void Roll_KeepsCalendarAndVersion()
    {
        var step = TraceStep.From(RollsOverAWeekend().Trace[^1]);

        Assert.Equal("OA", step.Roll!.CalendarId);
        Assert.Equal("2027.1", step.Roll.CalendarVersion);
        Assert.Equal("Roll forward to the next open day of the OA 2027.1 calendar: Monday 14 Jun 2027", RuleExplainer.ExplainTraceStep(step));
    }

    [Fact(DisplayName = "FR-09: the explanation of a roll outside coverage says so")]
    public void OutsideCoverageRoll_ExplanationSaysSo()
    {
        var step = TraceStep.From(LeavesCoverage().Trace[^1]);

        Assert.Equal(
            "Roll forward to the next open day of the OA 2027.1 calendar: no date (outside calendar coverage)",
            RuleExplainer.ExplainTraceStep(step));
        Assert.Equal(
            "the OA 2027.1 calendar (office EP, as known at 2027-06-01T00:00:00Z) does not cover Saturday 1 Jan 2028, so there is no rolled date",
            RuleExplainer.ExplainRollReason(step.Roll!));
    }

    [Fact(DisplayName = "FR-09: the explanation of a fiction names its calendar, source and the days it added")]
    public void Fiction_ExplanationNamesTheDetail()
    {
        var tenDay = TraceStep.From(TenDayFiction().Trace[1]);
        var excess = TraceStep.From(ExcessFiction().Trace[^1]);

        Assert.Equal(
            "Apply the notification fiction EPO.R126 of the EPO calendar (EPC-R126), the document dated 27 Oct 2023 is deemed notified 10 days later: 6 Nov 2023",
            RuleExplainer.ExplainTraceStep(tenDay));
        Assert.Equal(
            "Apply the notification fiction EPO.R126 of the EPO calendar (EPO-OJ-2022-A101), the document dated 10 Feb 2027 was received 19 Feb 2027, 9 days after its date; 2 days beyond the 7 days allowed are added to the period: 12 Jun 2027",
            RuleExplainer.ExplainTraceStep(excess));
    }

    [Fact(DisplayName = "FR-03: a trace step with a fiction and a roll survives the plan JSON, and still renders the same line")]
    public void FictionAndRoll_RoundTripThroughThePlanJson()
    {
        var steps = ExcessFiction().Trace.Concat(LeavesCoverage().Trace).Concat(RollsOverAWeekend().Trace).ToList();
        var intent = PlanSamples.Intent(IntentKind.Notify);
        intent = intent with { Trace = intent.Trace with { Steps = steps.Select(TraceStep.From).ToList() } };
        var plan = PlanSamples.Plan([intent]);

        var parsed = PlanJson.Parse(Encoding.UTF8.GetString(PlanJson.Serialize(plan)));

        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(parsed));
        Assert.Equal(steps.Select(step => step.Render()), parsed.Intents[0].Trace.Steps.Select(step => step.Render()));
        var rolled = parsed.Intents[0].Trace.Steps[^1].Roll!;
        Assert.Equal(2, rolled.SkippedDays.Count);
        Assert.Equal(CalendarClosureKind.Weekend, rolled.SkippedDays[0].Closures[0].Kind);
    }
}
