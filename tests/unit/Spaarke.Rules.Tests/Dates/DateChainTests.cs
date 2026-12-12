using System.Globalization;
using NodaTime;
using Spaarke.Rules.Dates;
using Xunit;

namespace Spaarke.Rules.Tests.Dates;

/// <summary>Anchors, the step chain, the computed/rolled pair and its trace (task 103, FR-02, FR-03).</summary>
public sealed class DateChainTests
{
    private static LocalDate D(int year, int month, int day) => new(year, month, day);

    private static Dictionary<string, LocalDate?> Facts(params (string Name, LocalDate? Date)[] facts) =>
        facts.ToDictionary(f => f.Name, f => f.Date, StringComparer.Ordinal);

    [Fact(DisplayName = "Anchor.FirstNonEmpty: the first fact with a date wins, in the listed order (case-042)")]
    public void FirstNonEmpty_PriorityMissing_UsesTheInternationalFilingDate()
    {
        var facts = Facts(("priorityDate", null), ("internationalFilingDate", D(2025, 1, 14)));

        var anchor = Anchor.FirstNonEmpty(["priorityDate", "internationalFilingDate"], facts);

        Assert.Equal(D(2025, 1, 14), anchor.Date);
        Assert.Equal("internationalFilingDate", anchor.Source);
    }

    [Fact(DisplayName = "Anchor.From: an absent or null fact is missing, never defaulted")]
    public void From_AbsentOrNullFact_IsMissing()
    {
        var facts = Facts(("grantDate", null));

        Assert.True(Anchor.From("grantDate", facts).IsMissing);
        Assert.True(Anchor.From("filingDate", facts).IsMissing);
    }

    [Fact(DisplayName = "Anchor.FromInstant: the anchor is the office-local date, not the UTC date")]
    public void FromInstant_LateUtcEvening_IsNextDayInTokyo()
    {
        var instant = Instant.FromUtc(2026, 6, 30, 20, 0);

        Assert.Equal(D(2026, 7, 1), Anchor.FromInstant("receivedAt", instant, PinnedTimeZoneData.Zones["Asia/Tokyo"]).Date);
        Assert.Equal(D(2026, 6, 30), Anchor.FromInstant("receivedAt", instant, PinnedTimeZoneData.Zones["America/New_York"]).Date);
    }

    [Fact(DisplayName = "Trace: the EP renewal chain renders exactly the golden case-027 trace")]
    public void ToResult_RenewalChain_RendersTheGoldenTrace()
    {
        var result = DateChain.Empty
            .Anchor(Anchor.Of("filingDate", D(2018, 9, 5)))
            .Anniversary(8)
            .EndOfMonth(saveAs: "due")
            .Plus(DatePeriod.Parse("P6M"))
            .EndOfMonth()
            .ToResult();

        Assert.Equal(D(2027, 3, 31), result.Computed);
        Assert.Equal(
            new[] { "anchor 2018-09-05", "anniversary 8 -> 2026-09-05", "endOfMonth -> due 2026-09-30", "plus P6M -> 2027-03-30", "endOfMonth -> 2027-03-31" },
            result.RenderTrace());
    }

    [Fact(DisplayName = "Trace: rendering is byte-identical under any thread culture")]
    public void RenderTrace_DifferentCultures_IsIdentical()
    {
        DateChain Build() => DateChain.Empty
            .Anchor(Anchor.Of("actionBaseDate", D(2027, 1, 11)))
            .Plus(DatePeriod.Parse("P6M"), saveAs: "bar")
            .Anchor(Anchor.Of("actionBaseDate", D(2027, 1, 11)))
            .Plus(DatePeriod.Parse("P7M"))
            .Cap("bar");

        var original = Thread.CurrentThread.CurrentCulture;
        var renderings = new List<string>();
        try
        {
            foreach (var culture in new[] { "en-US", "de-DE", "ar-SA", "th-TH", "fa-IR" })
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo(culture);
                renderings.Add(string.Join("\n", Build().ToResult().RenderTrace()));
            }
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }

        Assert.Single(renderings.Distinct(StringComparer.Ordinal));
        Assert.Equal(
            "anchor 2027-01-11\nplus P6M -> bar 2027-07-11\nanchor 2027-01-11\nplus P7M -> 2027-08-11\ncap bar -> 2027-07-11",
            renderings[0]);
    }

    [Fact(DisplayName = "Tiers branch from one anchored chain; each is computed from the anchor, never chained (FR-01)")]
    public void Plus_TiersFromOneAnchor_AreEachComputedFromTheAnchor()
    {
        var anchored = DateChain.Empty.Anchor(Anchor.Of("actionBaseDate", D(2026, 11, 30)));

        Assert.Equal(D(2027, 2, 28), anchored.Plus(DatePeriod.FromMonths(3)).ToResult().Computed);
        Assert.Equal(D(2027, 3, 30), anchored.Plus(DatePeriod.FromMonths(4)).ToResult().Computed);
        Assert.Equal(D(2027, 5, 30), anchored.Plus(DatePeriod.FromMonths(6)).ToResult().Computed);
        Assert.Single(anchored.ToResult().Trace);
    }

    [Fact(DisplayName = "window: the computed date is the close and the result carries the open")]
    public void Window_SavedOpenAndClose_ComputesCloseAndKeepsOpen()
    {
        var result = DateChain.Empty
            .Anchor(Anchor.Of("grantDate", D(2023, 8, 15)))
            .Plus(DatePeriod.FromYears(3), saveAs: "opens")
            .Anchor(Anchor.Of("grantDate", D(2023, 8, 15)))
            .Plus(DatePeriod.Parse("P3Y6M"), saveAs: "due")
            .Window("opens", "due")
            .ToResult();

        Assert.Equal(D(2027, 2, 15), result.Computed);
        Assert.Equal(D(2026, 8, 15), result.WindowOpen);
        Assert.Equal("window opens..due -> 2027-02-15", result.Trace[^1].Render());
    }

    [Fact(DisplayName = "window: a later anchor starts a new tier and the earlier tier's window open does not survive")]
    public void Window_FollowedByAnotherAnchor_DropsTheWindowOpen()
    {
        var windowed = DateChain.Empty
            .Anchor(Anchor.Of("grantDate", D(2023, 8, 15)))
            .Plus(DatePeriod.FromYears(3), saveAs: "opens")
            .Plus(DatePeriod.FromMonths(6), saveAs: "due")
            .Window("opens", "due");
        Assert.Equal(D(2026, 8, 15), windowed.ToResult().WindowOpen);

        var result = windowed.Anchor(Anchor.Of("filingDate", D(2025, 1, 2))).ToResult();

        Assert.Equal(D(2025, 1, 2), result.Computed);
        Assert.Null(result.WindowOpen);
    }

    [Fact(DisplayName = "window: any non-window step after it drops the window open")]
    public void Window_FollowedByAnotherStep_DropsTheWindowOpen()
    {
        var windowed = DateChain.Empty
            .Anchor(Anchor.Of("grantDate", D(2023, 8, 15)))
            .Plus(DatePeriod.FromYears(3), saveAs: "opens")
            .Plus(DatePeriod.FromMonths(6), saveAs: "due")
            .Window("opens", "due");

        Assert.Null(windowed.Plus(DatePeriod.FromDays(1)).ToResult().WindowOpen);
        Assert.Null(windowed.EndOfMonth().ToResult().WindowOpen);
        Assert.Null(windowed.ShiftDays(2).ToResult().WindowOpen);
        Assert.Equal(D(2026, 8, 15), windowed.ToResult().WindowOpen); // the chain is immutable: the windowed chain is unchanged
    }

    [Fact(DisplayName = "latestOf: the latest saved date wins")]
    public void LatestOf_TwoSavedDates_ReturnsTheLater()
    {
        var result = DateChain.Empty
            .Anchor(Anchor.Of("a", D(2027, 1, 1)), saveAs: "a")
            .Anchor(Anchor.Of("b", D(2027, 3, 1)), saveAs: "b")
            .LatestOf(["a", "b"])
            .ToResult();

        Assert.Equal(D(2027, 3, 1), result.Computed);
        Assert.Equal("anchor b 2027-03-01", result.Trace[1].Render());
    }

    [Fact(DisplayName = "A reference to a name no step saved is refused")]
    public void Cap_UnknownSavedName_Throws()
    {
        var anchored = DateChain.Empty.Anchor(Anchor.Of("a", D(2027, 1, 1)));

        Assert.Throws<ArgumentException>(() => anchored.Cap("bar"));
    }

    [Fact(DisplayName = "A step before the first anchor is refused")]
    public void Plus_BeforeAnyAnchor_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => DateChain.Empty.Plus(DatePeriod.FromMonths(1)));
        Assert.Throws<InvalidOperationException>(() => DateChain.Empty.ToResult());
    }

    [Fact(DisplayName = "FR-03: a missing anchor fact gives 'cannot evaluate' naming every missing fact, with a non-empty trace")]
    public void ToResult_MissingAnchorFacts_CannotEvaluateNamingThem()
    {
        var facts = Facts(("filingDate", D(2025, 8, 20)));

        var result = DateChain.Empty
            .Anchor(Anchor.From("priorityDate", facts), saveAs: "priority")
            .Anchor(Anchor.From("filingDate", facts), saveAs: "filing")
            .Anchor(Anchor.FirstNonEmpty(["grantDate", "issueDate"], facts))
            .EarliestOf(["priority", "filing"])
            .Plus(DatePeriod.FromMonths(30))
            .ToResult();

        Assert.Equal(DateOutcome.CannotEvaluate, result.Outcome);
        Assert.Null(result.Computed);
        Assert.Equal(new[] { "priorityDate", "grantDate", "issueDate" }, result.MissingAttributes);
        Assert.Equal(
            new[] { "anchor priority priorityDate missing", "anchor filing 2025-08-20", "anchor grantDate|issueDate missing" },
            result.RenderTrace());
    }

    [Fact(DisplayName = "The pair carries the computed date only until task 104 applies the roll")]
    public void ToResult_BeforeRoll_HasNoRolledDate()
    {
        var result = DateChain.Empty.Anchor(Anchor.Of("a", D(2027, 7, 11))).ToResult();

        Assert.Equal(DateOutcome.Date, result.Outcome);
        Assert.Equal(D(2027, 7, 11), result.Computed);
        Assert.Null(result.Rolled);
        Assert.Null(result.RollReason);
        Assert.Empty(result.MissingAttributes);
    }
}
