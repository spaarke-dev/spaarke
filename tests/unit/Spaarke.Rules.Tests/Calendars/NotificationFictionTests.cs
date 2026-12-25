using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Xunit;
using static Spaarke.Rules.Tests.Calendars.CalendarTestData;

namespace Spaarke.Rules.Tests.Calendars;

/// <summary>
/// Notification fictions as calendar data (FR-02, design 6.4): EPO.R126 is the ten-day rule for documents dated up to 2023-10-31
/// and the seven-day excess extension from 2023-11-01. The document date selects the entry.
/// </summary>
public sealed class NotificationFictionTests
{
    private static readonly OfficeCalendar Epo = LoadOne(WithEpoFictions(Union("EPO", "EPO-MUNICH", "EPO-BERLIN")));

    [Fact(DisplayName = "FR-02: a document dated before 2023-11-01 is deemed notified ten days later (golden case-019 trace)")]
    public void TenDayRule_AddsTenDays()
    {
        var result = DateChain.Empty
            .Anchor(Anchor.Of("documentDate", Date("2023-10-27")))
            .NotificationFiction(Epo, "EPO.R126", Anchor.Of("documentDate", Date("2023-10-27")), null)
            .Plus(DatePeriod.Parse("P4M"))
            .ToResult();

        Assert.Equal("2024-03-06", Iso(result.Computed));
        Assert.Equal(["anchor 2023-10-27", "10-day fiction -> deemed 2023-11-06", "plus P4M -> 2024-03-06"], result.RenderTrace());
        var fiction = result.Trace[1].Fiction!;
        Assert.Equal(NotificationFictionKind.DocumentDatePlusDays, fiction.Kind);
        Assert.Equal(10, fiction.AddedDays);
        Assert.Equal("EPC-R126", fiction.SourceRef);
        Assert.Equal("EPO", fiction.CalendarId);
    }

    [Theory(DisplayName = "FR-02: from 2023-11-01 the period is extended by the days receipt exceeded seven (golden case-020)")]
    [InlineData("2027-02-19", 9, 2, "2027-06-12")]
    [InlineData("2027-02-18", 8, 1, "2027-06-11")]
    [InlineData("2027-02-17", 7, 0, "2027-06-10")]
    [InlineData("2027-02-09", -1, 0, "2027-06-10")]
    public void ExcessExtension_AddsTheExcessOverSevenDays(string received, int daysAfter, int excess, string expected)
    {
        var result = DateChain.Empty
            .Anchor(Anchor.Of("documentDate", Date("2027-02-10")))
            .Plus(DatePeriod.Parse("P4M"))
            .NotificationFiction(Epo, "EPO.R126", Anchor.Of("documentDate", Date("2027-02-10")), Anchor.Of("receivedDate", Date(received)))
            .ToResult();

        Assert.Equal(expected, Iso(result.Computed));
        var fiction = result.Trace[^1].Fiction!;
        Assert.Equal(NotificationFictionKind.DocumentDateWithExcessExtension, fiction.Kind);
        Assert.Equal(daysAfter, fiction.DaysAfterDocument);
        Assert.Equal(excess, fiction.AddedDays);
        Assert.Equal(7, fiction.ThresholdDays);
    }

    [Fact(DisplayName = "FR-02: the excess trace line reads like the golden corpus")]
    public void ExcessExtension_TraceLine_MatchesGolden()
    {
        var result = DateChain.Empty
            .Anchor(Anchor.Of("documentDate", Date("2027-02-10")))
            .Plus(DatePeriod.Parse("P4M"))
            .NotificationFiction(Epo, "EPO.R126", Anchor.Of("documentDate", Date("2027-02-10")), Anchor.Of("receivedDate", Date("2027-02-19")))
            .ToResult();

        Assert.Equal("received 9 days after the date: excess 2 days -> 2027-06-12", result.RenderTrace()[^1]);
    }

    [Fact(DisplayName = "FR-02: the document date selects the entry at the 2023-10-31 / 2023-11-01 boundary")]
    public void Selection_ByDocumentDate()
    {
        Assert.Equal(NotificationFictionKind.DocumentDatePlusDays, Epo.FindNotificationFiction("EPO.R126", Date("2023-10-31"))!.Kind);
        Assert.Equal(NotificationFictionKind.DocumentDateWithExcessExtension, Epo.FindNotificationFiction("EPO.R126", Date("2023-11-01"))!.Kind);
        Assert.Null(Epo.FindNotificationFiction("EPO.R126", Date("2007-12-31")));
        Assert.Null(Epo.FindNotificationFiction("EPO.OTHER", Date("2027-01-01")));
    }

    [Fact(DisplayName = "FR-03: a missing receipt date for the excess kind makes the chain cannot-evaluate, naming the fact")]
    public void ExcessExtension_MissingReceivedDate_CannotEvaluate()
    {
        var dates = new Dictionary<string, LocalDate?>(StringComparer.Ordinal) { ["documentDate"] = Date("2027-02-10"), ["receivedDate"] = null };

        var result = DateChain.Empty
            .Anchor(Anchor.From("documentDate", dates))
            .Plus(DatePeriod.Parse("P4M"))
            .NotificationFiction(Epo, "EPO.R126", Anchor.From("documentDate", dates), Anchor.From("receivedDate", dates))
            .ToResult();

        Assert.Equal(DateOutcome.CannotEvaluate, result.Outcome);
        Assert.Equal(["receivedDate"], result.MissingAttributes);
        Assert.Equal("notificationFiction EPO.R126 receivedDate -> missing", result.RenderTrace()[^1]);
    }

    [Fact(DisplayName = "FR-03: a missing document date makes the chain cannot-evaluate, naming the fact")]
    public void MissingDocumentDate_CannotEvaluate()
    {
        var dates = new Dictionary<string, LocalDate?>(StringComparer.Ordinal) { ["documentDate"] = null };

        var result = DateChain.Empty
            .Anchor(Anchor.Of("communicationDate", Date("2027-02-10")))
            .NotificationFiction(Epo, "EPO.R126", Anchor.From("documentDate", dates), null)
            .ToResult();

        Assert.Equal(DateOutcome.CannotEvaluate, result.Outcome);
        Assert.Equal(["documentDate"], result.MissingAttributes);
    }

    [Fact(DisplayName = "FR-02 negative: a fiction the calendar does not define for the document date is a content defect and throws")]
    public void UndefinedFiction_Throws()
    {
        var chain = DateChain.Empty.Anchor(Anchor.Of("documentDate", Date("2007-06-01")));

        Assert.Throws<InvalidOperationException>(() => chain.NotificationFiction(Epo, "EPO.R126", Anchor.Of("documentDate", Date("2007-06-01")), null));
        Assert.Throws<InvalidOperationException>(() => chain.NotificationFiction(Epo, "EPO.NOPE", Anchor.Of("documentDate", Date("2027-06-01")), null));
        Assert.Throws<ArgumentNullException>(() => chain.NotificationFiction(Epo, "EPO.R126", Anchor.Of("documentDate", Date("2027-06-01")), null));
    }
}
