using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Dates;
using Xunit;
using Xunit.Abstractions;

namespace Spaarke.Rules.Tests.Calendars;

/// <summary>
/// The production office calendars of task 204 (<c>content/docketing/calendars/</c>: USPTO, EPO with its three filing offices, WIPO):
/// they load with the task 104 reader, every closed day cites a source that resolves to an office publication (never a placeholder),
/// nothing is labelled verified, years the office has not published are provisional (and only those), and the task 104 golden
/// scenarios that name the fixture calendars pass when run against the real files (FIX-USPTO to USPTO, FIX-EPO to EPO, FIX-WIPO to WIPO).
/// </summary>
public sealed class ProductionCalendarTests
{
    private static readonly string[] ProductionIds = ["USPTO", "EPO", "EPO-MUNICH", "EPO-THEHAGUE", "EPO-BERLIN", "WIPO"];

    /// <summary>Hosts of the official publications the calendars cite (office, statute or government sites). A placeholder host fails.</summary>
    private static readonly string[] OfficialHosts =
    [
        "www.epo.org", "www.uspto.gov", "content.govdelivery.com", "www.opm.gov", "www.law.cornell.edu", "www.wipo.int",
    ];

    private static readonly Instant AuthoredAt = Instant.FromUtc(2026, 12, 8, 0, 0);
    private static readonly string[] FixtureIdsWithProductionCalendar = ["FIX-USPTO", "FIX-EPO", "FIX-EPO-MUNICH", "FIX-EPO-THEHAGUE", "FIX-EPO-BERLIN", "FIX-WIPO"];

    private static readonly Lazy<CalendarSet> Loaded = new(Load);
    private readonly ITestOutputHelper output;

    public ProductionCalendarTests(ITestOutputHelper output) => this.output = output;

    private static CalendarSet Production => Loaded.Value;

    private static string CalendarDirectory { get; } = Path.GetFullPath(Path.Combine(GoldenDateCorpus.CorpusDirectory, "..", "..", "calendars"));

    public static TheoryData<string> CalendarIds()
    {
        var data = new TheoryData<string>();
        foreach (var id in ProductionIds)
        {
            data.Add(id);
        }

        return data;
    }

    /// <summary>The golden scenarios the production calendars can run: active, not phase 3, and naming only calendars that exist in production.</summary>
    public static TheoryData<string> GoldenScenarioIds()
    {
        var data = new TheoryData<string>();
        foreach (var scenario in ProductionScenarios())
        {
            data.Add(scenario.Id);
        }

        return data;
    }

    [Fact(DisplayName = "FR-02 task 204: every production calendar file loads with the task 104 reader and the set cross-checks")]
    public void Load_ProductionCalendarFiles_LoadAsOneSet()
    {
        var set = Production;

        Assert.Equal(ProductionIds.Order(StringComparer.Ordinal), set.CalendarIds);
        Assert.Equal(6, Directory.GetFiles(CalendarDirectory, "*.json", SearchOption.AllDirectories).Length);
    }

    [Theory(DisplayName = "FR-02 task 204: a calendar declares its IANA time zone, its coverage (2015-2028; USPTO 2015-2037) and draft assurance, never verified")]
    [MemberData(nameof(CalendarIds))]
    public void Calendar_Header_IsDeclaredAndDraft(string calendarId)
    {
        var calendar = Production.Find(calendarId)!;

        // USPTO runs to 2037 so that the golden corpus (which rolls USPTO dates up to 2037) can be evaluated; the others to 2028.
        Assert.Equal(new DateInterval(new LocalDate(2015, 1, 1), new LocalDate(calendarId == "USPTO" ? 2037 : 2028, 12, 31)), calendar.Coverage);
        Assert.Equal(ContentAssurance.AuthoredDraft, calendar.Assurance);
        Assert.Contains("not counsel-verified", calendar.Description, StringComparison.Ordinal);
        Assert.Equal("2026.1", calendar.CalendarVersion);
        Assert.Equal(
            calendarId switch
            {
                "USPTO" => "America/New_York",
                "EPO-THEHAGUE" => "Europe/Amsterdam",
                "WIPO" => "Europe/Zurich",
                _ => "Europe/Berlin",
            },
            calendar.TimeZone.Id);
        Assert.Equal(
            calendarId switch
            {
                "USPTO" => "US",
                "WIPO" => "WO",
                _ => "EP",
            },
            calendar.Office);
        Assert.Equal([IsoDayOfWeek.Saturday, IsoDayOfWeek.Sunday], calendar.WeekendDays);
    }

    [Fact(DisplayName = "FR-02 task 204: EPO is the union of its three filing offices and carries the EPO.R126 notification fictions")]
    public void Epo_Union_HasMembersAndFictions()
    {
        var epo = Production.Find("EPO")!;

        Assert.Equal(CalendarKind.Union, epo.Kind);
        Assert.Equal(["EPO-MUNICH", "EPO-THEHAGUE", "EPO-BERLIN"], epo.Members);
        Assert.Empty(epo.ClosedDays);
        Assert.Equal(2, epo.NotificationFictions.Count);
        Assert.Equal(NotificationFictionKind.DocumentDatePlusDays, epo.FindNotificationFiction("EPO.R126", new LocalDate(2023, 10, 31))!.Kind);
        Assert.Equal(NotificationFictionKind.DocumentDateWithExcessExtension, epo.FindNotificationFiction("EPO.R126", new LocalDate(2023, 11, 1))!.Kind);
        Assert.All(epo.NotificationFictions, f => Assert.Contains(epo.Sources, s => s.Id == f.SourceRef));
    }

    [Fact(DisplayName = "FR-02 task 204: every closed day cites a source of the calendar, and every source is an https page of an official publisher, not a placeholder")]
    public void ClosedDays_EverySourceResolvesToAnOfficialPublication()
    {
        foreach (var calendar in Production.Calendars)
        {
            Assert.All(calendar.ClosedDays, day =>
            {
                var source = Assert.Single(calendar.Sources, s => s.Id == day.SourceRef);
                Assert.False(string.IsNullOrWhiteSpace(day.Label), calendar.CalendarId + " " + day.Date);
                Assert.NotEqual(default, day.RecordedAt);
                Assert.StartsWith("https://", source.Url, StringComparison.Ordinal);
            });
            Assert.All(calendar.Sources, source =>
            {
                var uri = new Uri(source.Url);
                Assert.Contains(uri.Host, OfficialHosts);
                Assert.DoesNotContain("example", uri.Host, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("placeholder", source.Url, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("SYNTHETIC", source.Id, StringComparison.Ordinal);
            });
        }
    }

    [Fact(DisplayName = "FR-02 task 204 negative: no closure is recorded in the future, and none is dated outside the calendar's coverage")]
    public void ClosedDays_AreRecordedByNowAndInsideCoverage()
    {
        foreach (var calendar in Production.Calendars.Where(c => c.Kind == CalendarKind.Office))
        {
            Assert.All(calendar.ClosedDays, day =>
            {
                Assert.True(day.RecordedAt <= AuthoredAt, calendar.CalendarId + " " + day.Date + " is recorded after the authoring date");
                Assert.True(calendar.Coverage.Contains(day.Date), calendar.CalendarId + " " + day.Date);
                Assert.False(calendar.IsWeekend(day.Date), calendar.CalendarId + " " + day.Date + " is a weekend day: nothing to add");
            });
        }
    }

    [Theory(DisplayName = "FR-02 task 204 negative: only the years the office has not published are provisional, and all of them are")]
    [MemberData(nameof(CalendarIds))]
    public void ClosedDays_ProvisionalExactlyForUnpublishedYears(string calendarId)
    {
        var calendar = Production.Find(calendarId)!;
        if (calendar.Kind == CalendarKind.Union)
        {
            return;
        }

        Func<LocalDate, bool> unpublished = calendarId switch
        {
            // The USPTO publishes no list for 2027-2028: those days follow the statutory list as OPM shows it.
            "USPTO" => d => d.Year >= 2027,
            // The EPO notice for 2027 is published (OJ EPO 2026, A30); the one for 2028 is not.
            "EPO-MUNICH" or "EPO-THEHAGUE" or "EPO-BERLIN" => d => d.Year >= 2028,
            // WIPO: 1 January 2027 is published (PCT Newsletter 11/2026); the 2027 annual list is not.
            _ => d => d.Year >= 2027 && d != new LocalDate(2027, 1, 1),
        };

        Assert.NotEmpty(calendar.ClosedDays.Where(d => d.Provisional));
        Assert.All(calendar.ClosedDays, day => Assert.Equal(unpublished(day.Date), day.Provisional));
    }

    [Theory(DisplayName = "FR-02 task 204: every year of the coverage has closed days (a year left empty would roll over unknown closures)")]
    [MemberData(nameof(CalendarIds))]
    public void ClosedDays_EveryCoveredYearHasClosures(string calendarId)
    {
        var calendar = Production.Find(calendarId)!;
        if (calendar.Kind == CalendarKind.Union)
        {
            return;
        }

        var years = calendar.ClosedDays.Select(d => d.Date.Year).Distinct().Order().ToList();
        output.WriteLine(calendarId + ": " + calendar.ClosedDays.Count + " closed days, " + calendar.ClosedDays.Count(d => d.Provisional) + " provisional, " + calendar.Sources.Count + " sources");
        Assert.Equal(Enumerable.Range(2015, calendar.Coverage.End.Year - 2014), years);
    }

    [Fact(DisplayName = "FR-02 task 204: the 24 and 26 December 2025 USPTO closures are recorded when the bulletin was sent, so earlier as-of dates do not know them")]
    public void Uspto_Dec2025Closures_AreBitemporal()
    {
        var set = Production;
        var dec24 = new LocalDate(2025, 12, 24);

        Assert.False(set.AsOf("USPTO", Instant.FromUtc(2025, 12, 23, 0, 0)).IsClosed(dec24));
        Assert.True(set.AsOf("USPTO", Instant.FromUtc(2025, 12, 24, 0, 0)).IsClosed(dec24));
        Assert.Equal(new LocalDate(2025, 12, 29), set.AsOf("USPTO", Instant.FromUtc(2025, 12, 30, 0, 0)).Roll(dec24, RuleRollMode.Forward).Rolled);
    }

    [Fact(DisplayName = "FR-02 task 204: the EPO union is closed when any filing office is (Munich-only Epiphany) and its rolled date skips every closed day")]
    public void Epo_Union_RollsOverAnyMemberClosure()
    {
        var view = Production.AsOf("EPO", Instant.FromUtc(2026, 12, 8, 0, 0));

        // 2025-01-06 Epiphany: only Munich is closed; the Hague and Berlin are open, the union is closed.
        Assert.True(view.IsClosed(new LocalDate(2025, 1, 6)));
        Assert.True(Production.AsOf("EPO-MUNICH", AuthoredAt).IsClosed(new LocalDate(2025, 1, 6)));
        Assert.False(Production.AsOf("EPO-THEHAGUE", AuthoredAt).IsClosed(new LocalDate(2025, 1, 6)));
        Assert.Equal(new LocalDate(2025, 1, 7), view.Roll(new LocalDate(2025, 1, 6), RuleRollMode.Forward).Rolled);

        // 2020-05-22 is the additional closing day of OJ EPO 2020, A56; 2021-01-04..08 those of OJ EPO 2020, A139.
        Assert.True(view.IsClosed(new LocalDate(2020, 5, 22)));
        Assert.Equal(new LocalDate(2021, 1, 11), view.Roll(new LocalDate(2021, 1, 4), RuleRollMode.Forward).Rolled);
    }

    [Fact(DisplayName = "FR-02 task 204 negative: a roll that has to judge a day outside the coverage returns no date (OutsideCalendarCoverage)")]
    public void Roll_OutsideCoverage_HasNoDate()
    {
        foreach (var id in new[] { "USPTO", "EPO", "WIPO" })
        {
            var view = Production.AsOf(id, AuthoredAt);
            var coverage = Production.Find(id)!.Coverage;

            var after = view.Roll(coverage.End.PlusDays(1), RuleRollMode.Forward);
            var before = view.Roll(coverage.Start.PlusDays(-1), RuleRollMode.Backward);

            Assert.Null(after.Rolled);
            Assert.NotNull(after.Reason.OutsideCoverageOn);
            Assert.Null(before.Rolled);
            Assert.NotNull(before.Reason.OutsideCoverageOn);
        }
    }

    [Fact(DisplayName = "FR-02 task 204: the golden scenarios that name FIX-USPTO, FIX-EPO or FIX-WIPO are run against the real calendars")]
    public void GoldenScenarios_NamingTheThreeOffices_AreRunAgainstProduction()
    {
        var scenarios = ProductionScenarios().ToList();
        output.WriteLine("Golden scenarios run against the production calendars: " + scenarios.Count);

        Assert.NotEmpty(scenarios);
        Assert.Contains(scenarios, s => s.CalendarRefs.Contains("FIX-USPTO", StringComparer.Ordinal));
        Assert.Contains(scenarios, s => s.CalendarRefs.Contains("FIX-EPO", StringComparer.Ordinal));
        // No active golden scenario names FIX-WIPO yet (case-031 is unconfirmed and skipped); WIPO is exercised by Wipo_RollsOverEasterAndWeekend.
    }

    [Fact(DisplayName = "FR-02 task 204: the WIPO calendar closes Good Friday and Easter Monday 2026 and rolls a Good Friday date forward over the weekend to Tuesday")]
    public void Wipo_RollsOverEasterAndWeekend()
    {
        var view = Production.AsOf("WIPO", AuthoredAt);

        Assert.True(view.IsClosed(new LocalDate(2026, 4, 3)));
        Assert.True(view.IsClosed(new LocalDate(2026, 4, 6)));
        Assert.Equal(new LocalDate(2026, 4, 7), view.Roll(new LocalDate(2026, 4, 3), RuleRollMode.Forward).Rolled);
        Assert.Equal(new LocalDate(2026, 4, 2), view.Roll(new LocalDate(2026, 4, 3), RuleRollMode.Backward).Rolled);
    }

    [Theory(DisplayName = "FR-02 task 204 golden: the computed and rolled date of an active scenario match the corpus when run on the production calendars")]
    [MemberData(nameof(GoldenScenarioIds))]
    public void Golden_Scenario_PassesWithProductionCalendars(string scenarioId)
    {
        var scenario = GoldenDateCorpus.Scenarios.Single(s => s.Id == scenarioId);
        var binding = new CalendarBinding(Production, id => id.StartsWith("FIX-", StringComparison.Ordinal) ? id[4..] : id);

        var result = GoldenDateCorpus.Compute(scenario, binding: binding);

        if (scenario.ExpectedComputed is { } computed)
        {
            Assert.Equal(DateOutcome.Date, result.Outcome);
            Assert.Equal(Iso(computed), Iso(result.Computed!.Value));
            if (scenario.HasRoll)
            {
                Assert.Equal(Iso(scenario.ExpectedRolled!.Value), Iso(result.Rolled!.Value));
            }
            else
            {
                Assert.Null(result.Rolled);
            }
        }
        else
        {
            Assert.Equal(DateOutcome.CannotEvaluate, result.Outcome);
        }
    }

    private static IEnumerable<GoldenScenario> ProductionScenarios() =>
        GoldenDateCorpus.Scenarios.Where(s =>
            s.SkipReason is null
            && s.CalendarRefs.Any(id => FixtureIdsWithProductionCalendar.Contains(id, StringComparer.Ordinal))
            && s.CalendarRefs.All(id => FixtureIdsWithProductionCalendar.Contains(id, StringComparer.Ordinal)));

    private static CalendarSet Load()
    {
        var files = Directory.GetFiles(CalendarDirectory, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        var result = CalendarSet.Load(files.Select(f => new CatalogSource(Path.GetFileName(f), File.ReadAllText(f))));
        return result.Value ?? throw new InvalidOperationException("The production calendars do not load: " + string.Join("; ", result.Errors));
    }

    private static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);
}
