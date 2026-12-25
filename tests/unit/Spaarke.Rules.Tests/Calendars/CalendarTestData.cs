using System.Text.Json.Nodes;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Tests.Calendars;

/// <summary>
/// Small synthetic calendars in the task 001 format, built in memory for the calendar tests. Dates are 2027: 2027-06-12 is a
/// Saturday, 2027-06-14 a Monday. The core never reads files (NFR-01); tests hand it JSON text.
/// </summary>
internal static class CalendarTestData
{
    internal const string SourceId = "TEST-SOURCE";

    internal static readonly Instant DefaultRecordedAt = Instant.FromUtc(2026, 12, 1, 0, 0);

    /// <summary>An office calendar with weekends Saturday and Sunday, coverage 2027, and the given closed days.</summary>
    internal static JsonObject Office(string calendarId, params JsonObject[] closedDays)
    {
        var days = new JsonArray();
        foreach (var day in closedDays)
        {
            days.Add(day);
        }

        return new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["calendarId"] = calendarId,
            ["office"] = "EP",
            ["kind"] = "office",
            ["timeZone"] = "Europe/Berlin",
            ["calendarVersion"] = "2027.1",
            ["assurance"] = "authored-draft",
            ["coverage"] = new JsonObject { ["from"] = "2027-01-01", ["to"] = "2027-12-31" },
            ["weekendDays"] = new JsonArray("SATURDAY", "SUNDAY"),
            ["sources"] = new JsonArray(new JsonObject { ["id"] = SourceId, ["title"] = "Test notice", ["url"] = "https://example.org/notice" }),
            ["closedDays"] = days,
        };
    }

    /// <summary>A union of <paramref name="members"/> with weekends Saturday and Sunday and coverage 2027.</summary>
    internal static JsonObject Union(string calendarId, params string[] members)
    {
        var list = new JsonArray();
        foreach (var member in members)
        {
            list.Add(member);
        }

        return new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["calendarId"] = calendarId,
            ["office"] = "EP",
            ["kind"] = "union",
            ["timeZone"] = "Europe/Berlin",
            ["calendarVersion"] = "2027.1",
            ["assurance"] = "authored-draft",
            ["coverage"] = new JsonObject { ["from"] = "2027-01-01", ["to"] = "2027-12-31" },
            ["weekendDays"] = new JsonArray("SATURDAY", "SUNDAY"),
            ["members"] = list,
        };
    }

    /// <summary>A closed day recorded at <paramref name="recordedAt"/> (default <see cref="DefaultRecordedAt"/>).</summary>
    internal static JsonObject Closed(string date, Instant? recordedAt = null, string? label = null, Instant? withdrawnAt = null)
    {
        var day = new JsonObject
        {
            ["date"] = date,
            ["sourceRef"] = SourceId,
            ["recordedAt"] = InstantPattern.General.Format(recordedAt ?? DefaultRecordedAt),
        };
        if (label is not null)
        {
            day["label"] = label;
        }

        if (withdrawnAt is { } withdrawn)
        {
            day["withdrawnAt"] = InstantPattern.General.Format(withdrawn);
        }

        return day;
    }

    /// <summary>The EPO.R126 fictions of the task 001 example: ten days up to 2023-10-31, the seven-day excess from 2023-11-01.</summary>
    internal static JsonObject WithEpoFictions(JsonObject calendar)
    {
        var sources = calendar["sources"] as JsonArray ?? [];
        sources.Add(new JsonObject { ["id"] = "EPC-R126", ["title"] = "EPC Rule 126", ["url"] = "https://www.epo.org/en/legal/epc/2020/r126.html" });
        sources.Add(new JsonObject { ["id"] = "EPO-OJ-2022-A101", ["title"] = "OJ EPO 2022 A101", ["url"] = "https://www.epo.org/en/legal/official-journal/2022/12/a101.html" });
        calendar["sources"] = sources;
        calendar["notificationFictions"] = new JsonArray(
            new JsonObject
            {
                ["code"] = "EPO.R126",
                ["kind"] = "documentDatePlusDays",
                ["days"] = 10,
                ["effectiveFrom"] = "2008-01-01",
                ["effectiveTo"] = "2023-10-31",
                ["sourceRef"] = "EPC-R126",
            },
            new JsonObject
            {
                ["code"] = "EPO.R126",
                ["kind"] = "documentDateWithExcessExtension",
                ["thresholdDays"] = 7,
                ["effectiveFrom"] = "2023-11-01",
                ["sourceRef"] = "EPO-OJ-2022-A101",
            });
        return calendar;
    }

    /// <summary>Loads one calendar and fails the test with the diagnostics when it does not load.</summary>
    internal static OfficeCalendar LoadOne(JsonObject calendar)
    {
        var result = CalendarLoader.Load(calendar.ToJsonString(), "test.json");
        return result.Value ?? throw new InvalidOperationException("Did not load: " + string.Join("; ", result.Errors));
    }

    /// <summary>Loads a set and fails the test with the diagnostics when it does not load.</summary>
    internal static CalendarSet Set(params JsonObject[] calendars)
    {
        var result = CalendarSet.Load(calendars.Select(c => new CatalogSource(c["calendarId"]!.GetValue<string>() + ".json", c.ToJsonString())));
        return result.Value ?? throw new InvalidOperationException("Did not load: " + string.Join("; ", result.Errors));
    }

    internal static LocalDate Date(string iso) => LocalDatePattern.Iso.Parse(iso).GetValueOrThrow();

    internal static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);

    internal static string Iso(LocalDate? date) => date is { } value ? LocalDatePattern.Iso.Format(value) : "null";
}
