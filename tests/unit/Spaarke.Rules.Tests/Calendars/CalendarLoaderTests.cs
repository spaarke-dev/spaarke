using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Dates;
using Spaarke.Rules.Tests.Model;
using Xunit;
using static Spaarke.Rules.Tests.Calendars.CalendarTestData;

namespace Spaarke.Rules.Tests.Calendars;

/// <summary>
/// The calendar loader and set (task 104, FR-02): the task 001 format is the one calendar format, the time zone comes from the data,
/// and every cross-reference the schema cannot express is checked.
/// </summary>
public sealed class CalendarLoaderTests
{
    [Fact(DisplayName = "FR-02: the task 001 valid calendar examples load, with the time zone and fictions from the data")]
    public void Load_ValidSchemaExamples_Succeed()
    {
        var uspto = CalendarLoader.Load(CatalogExampleFiles.Read("calendar.valid.uspto-2027.json"), "uspto");
        var epo = CalendarLoader.Load(CatalogExampleFiles.Read("calendar.valid.epo-union.json"), "epo");

        Assert.True(uspto.Succeeded, string.Join("; ", uspto.Diagnostics));
        Assert.True(epo.Succeeded, string.Join("; ", epo.Diagnostics));
        Assert.Equal("America/New_York", uspto.Value!.TimeZone.Id);
        Assert.Equal(CalendarKind.Office, uspto.Value.Kind);
        Assert.Equal(12, uspto.Value.ClosedDays.Count);
        Assert.True(uspto.Value.ClosedDays.All(d => d.Provisional));
        Assert.Equal(CalendarKind.Union, epo.Value!.Kind);
        Assert.Equal(["EPO-MUNICH", "EPO-THE-HAGUE", "EPO-BERLIN"], epo.Value.Members);
        Assert.Equal(2, epo.Value.NotificationFictions.Count);
    }

    [Theory(DisplayName = "FR-02 negative: the task 001 invalid calendar examples fail at the place the manifest names")]
    [InlineData("calendar.invalid.missing-time-zone.json", "REQUIRED-PROPERTY", "/timeZone")]
    [InlineData("calendar.invalid.bad-date.json", "LENGTH", "/closedDays/0/date")] // the shared date reader checks length before pattern
    [InlineData("calendar.invalid.union-with-closed-days.json", "CALENDAR-KIND-MISMATCH", "/closedDays")]
    public void Load_InvalidSchemaExample_Fails(string file, string id, string pointer)
    {
        var result = CalendarLoader.Load(CatalogExampleFiles.Read(file), file);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, d => d.Id == id && d.Pointer == pointer);
    }

    [Fact(DisplayName = "FR-02 negative: a calendar with no time zone fails to load; the server's zone is never assumed")]
    public void Load_NoTimeZone_Fails()
    {
        var calendar = Office("TEST");
        calendar.Remove("timeZone");

        var result = CalendarLoader.Load(calendar.ToJsonString());

        Assert.Null(result.Value);
        Assert.Contains(result.Errors, d => d.Id == "REQUIRED-PROPERTY" && d.Pointer == "/timeZone");
    }

    [Fact(DisplayName = "FR-02 negative: a time zone the pinned TZDB does not know fails to load")]
    public void Load_UnknownTimeZone_Fails()
    {
        var calendar = Office("TEST");
        calendar["timeZone"] = "Europe/Atlantis";

        var result = CalendarLoader.Load(calendar.ToJsonString());

        Assert.Null(result.Value);
        Assert.Contains(result.Errors, d => d.Id == "CALENDAR-UNKNOWN-TIME-ZONE");
    }

    public static TheoryData<string, string, string> InvalidEdits() => new()
    {
        { "unknown-source", "CALENDAR-UNKNOWN-SOURCE", "/closedDays/0/sourceRef" },
        { "duplicate-day", "CALENDAR-DUPLICATE-DAY", "/closedDays/1/date" },
        { "duplicate-source", "CALENDAR-DUPLICATE-SOURCE", "/sources/1/id" },
        { "coverage-reversed", "CALENDAR-COVERAGE-RANGE", "/coverage" },
        { "withdrawn-before-recorded", "CALENDAR-WITHDRAWN-BEFORE-RECORDED", "/closedDays/0/withdrawnAt" },
        { "office-with-members", "CALENDAR-KIND-MISMATCH", "/members" },
        { "union-without-members", "CALENDAR-KIND-MISMATCH", "/members" },
        { "union-lists-itself", "CALENDAR-KIND-MISMATCH", "/members" },
        { "office-without-closed-days", "REQUIRED-PROPERTY", "/closedDays" },
        { "fiction-plus-days-with-threshold", "CALENDAR-FICTION-SHAPE", "/notificationFictions/0" },
        { "fiction-excess-without-threshold", "CALENDAR-FICTION-SHAPE", "/notificationFictions/1" },
        { "fiction-overlap", "CALENDAR-FICTION-OVERLAP", "/notificationFictions/1/effectiveFrom" },
        { "fiction-range-reversed", "CALENDAR-FICTION-RANGE", "/notificationFictions/0/effectiveTo" },
        { "fiction-unknown-source", "CALENDAR-UNKNOWN-SOURCE", "/notificationFictions/0/sourceRef" },
        { "office-not-st3", "PATTERN", "/office" },
        { "weekend-day-lower-case", "UNKNOWN-VALUE", "/weekendDays/0" },
        { "old-fixture-property", "UNKNOWN-PROPERTY", "/weeklyClosedDays" },
        { "bad-timestamp", "PATTERN", "/closedDays/0/recordedAt" },
    };

    [Theory(DisplayName = "FR-02 negative: a calendar with a broken cross-reference or shape fails to load with a precise diagnostic")]
    [MemberData(nameof(InvalidEdits))]
    public void Load_InvalidCalendar_FailsWithDiagnostic(string edit, string id, string pointer)
    {
        var calendar = Edit(edit);

        var result = CalendarLoader.Load(calendar.ToJsonString(), edit);

        Assert.Null(result.Value);
        Assert.Contains(result.Errors, d => d.Id == id && d.Pointer == pointer);
    }

    [Fact(DisplayName = "FR-02: the must-not-fire control of the edits above loads")]
    public void Load_ValidSyntheticCalendars_Succeed()
    {
        Assert.NotNull(LoadOne(WithEpoFictions(Office("TEST", Closed("2027-06-14"), Closed("2027-06-15", withdrawnAt: DefaultRecordedAt + Duration.FromSeconds(1))))));
        Assert.NotNull(LoadOne(WithEpoFictions(Union("TEST-UNION", "OA", "OB"))));
    }

    [Fact(DisplayName = "FR-02: the golden fixture calendars load as one cross-checked set in the task 001 format")]
    public void LoadSet_GoldenFixtures_Succeed()
    {
        var set = GoldenDateCorpus.Calendars;

        Assert.Equal(
            ["FIX-EPO", "FIX-EPO-BERLIN", "FIX-EPO-MUNICH", "FIX-EPO-THEHAGUE", "FIX-EUIPO", "FIX-USPTO", "FIX-WIPO"],
            set.CalendarIds);
        Assert.All(set.Calendars, c => Assert.Matches("^[A-Z]{2}$", c.Office));
        Assert.Equal(CalendarKind.Union, set.Find("FIX-EPO")!.Kind);
        Assert.True(set.Find("FIX-EPO")!.DefinesNotificationFiction("EPO.R126"));
    }

    [Fact(DisplayName = "FR-02 negative: a union member that does not exist, or is itself a union, and a duplicate id fail the set")]
    public void LoadSet_BrokenUnion_Fails()
    {
        var missingMember = CalendarSet.Load([Source(Union("UN", "OA", "OB")), Source(Office("OA"))]);
        var nestedUnion = CalendarSet.Load([Source(Union("UN", "OA", "UV")), Source(Office("OA")), Source(Union("UV", "OA", "OB")), Source(Office("OB"))]);
        var duplicate = CalendarSet.Load([Source(Office("OA")), Source(Office("OA"))]);

        Assert.Contains(missingMember.Errors, d => d.Id == "CALENDAR-UNKNOWN-MEMBER" && d.Code == "OB" && d.Pointer == "/members/1");
        Assert.Contains(nestedUnion.Errors, d => d.Id == "CALENDAR-MEMBER-NOT-OFFICE" && d.Code == "UV");
        Assert.Contains(duplicate.Errors, d => d.Id == "CALENDAR-DUPLICATE-ID" && d.Code == "OA");
        Assert.Null(missingMember.Value);
        Assert.Null(nestedUnion.Value);
        Assert.Null(duplicate.Value);
    }

    [Fact(DisplayName = "FR-02 negative: a lookup of a calendar the set does not have throws")]
    public void AsOf_UnknownCalendar_Throws()
    {
        var set = Set(Office("OA"));

        Assert.Throws<ArgumentException>(() => set.AsOf("NOPE", DefaultRecordedAt));
    }

    private static CatalogSource Source(JsonObject calendar) => new(calendar["calendarId"]!.GetValue<string>() + ".json", calendar.ToJsonString());

    private static JsonObject Edit(string edit)
    {
        var office = Office("TEST", Closed("2027-06-14"), Closed("2027-06-15"));
        var fictions = WithEpoFictions(Office("TEST", Closed("2027-06-14")));
        var union = Union("TEST-UNION", "OA", "OB");
        switch (edit)
        {
            case "unknown-source":
                office["closedDays"]![0]!["sourceRef"] = "NOPE";
                return office;
            case "duplicate-day":
                office["closedDays"]![1]!["date"] = "2027-06-14";
                return office;
            case "duplicate-source":
                office["sources"]!.AsArray().Add(new JsonObject { ["id"] = SourceId, ["title"] = "Again", ["url"] = "https://example.org/again" });
                return office;
            case "coverage-reversed":
                office["coverage"] = new JsonObject { ["from"] = "2027-12-31", ["to"] = "2027-01-01" };
                return office;
            case "withdrawn-before-recorded":
                office["closedDays"]![0]!["withdrawnAt"] = "2026-01-01T00:00:00Z";
                return office;
            case "office-with-members":
                office["members"] = new JsonArray("OA", "OB");
                return office;
            case "union-without-members":
                union.Remove("members");
                return union;
            case "union-lists-itself":
                union["members"] = new JsonArray("OA", "TEST-UNION");
                return union;
            case "office-without-closed-days":
                office.Remove("closedDays");
                return office;
            case "fiction-plus-days-with-threshold":
                fictions["notificationFictions"]![0]!["thresholdDays"] = 7;
                return fictions;
            case "fiction-excess-without-threshold":
                fictions["notificationFictions"]![1]!.AsObject().Remove("thresholdDays");
                return fictions;
            case "fiction-overlap":
                fictions["notificationFictions"]![1]!["effectiveFrom"] = "2023-10-01";
                return fictions;
            case "fiction-range-reversed":
                fictions["notificationFictions"]![0]!["effectiveTo"] = "2007-12-31";
                return fictions;
            case "fiction-unknown-source":
                fictions["notificationFictions"]![0]!["sourceRef"] = "NOPE";
                return fictions;
            case "office-not-st3":
                office["office"] = "USPTO";
                return office;
            case "weekend-day-lower-case":
                office["weekendDays"] = new JsonArray("Saturday", "SUNDAY");
                return office;
            case "old-fixture-property":
                office["weeklyClosedDays"] = new JsonArray("Saturday", "Sunday");
                return office;
            case "bad-timestamp":
                office["closedDays"]![0]!["recordedAt"] = "2026-12-01";
                return office;
            default:
                throw new ArgumentOutOfRangeException(nameof(edit), edit, null);
        }
    }
}
