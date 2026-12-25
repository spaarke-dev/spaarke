using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Calendars;

/// <summary>
/// Loads one calendar file (<c>content/docketing/schema/calendar.schema.json</c>, task 001) into an <see cref="OfficeCalendar"/>
/// and reports every problem found. Pure: JSON text in, calendar and diagnostics out (the caller reads the file, NFR-01).
/// </summary>
/// <remarks>
/// <para>It is the one calendar reader: the golden fixtures (<c>golden/date-edge-cases/calendars/</c>) use this format too.</para>
/// <para>Beyond the schema's structure it checks: the time zone is present and is a zone of the pinned TZDB
/// (<c>CALENDAR-UNKNOWN-TIME-ZONE</c>; a calendar with no time zone does not load, FR-02); coverage runs forwards
/// (<c>CALENDAR-COVERAGE-RANGE</c>); one closed day per date (<c>CALENDAR-DUPLICATE-DAY</c>); every <c>sourceRef</c> names an
/// entry of <c>sources</c> (<c>CALENDAR-UNKNOWN-SOURCE</c>) and source ids are unique (<c>CALENDAR-DUPLICATE-SOURCE</c>); a
/// withdrawal comes after the record (<c>CALENDAR-WITHDRAWN-BEFORE-RECORDED</c>); a fiction has the field its kind needs and not the
/// other (<c>CALENDAR-FICTION-SHAPE</c>), its window runs forwards (<c>CALENDAR-FICTION-RANGE</c>) and two entries of one code do not overlap
/// (<c>CALENDAR-FICTION-OVERLAP</c>); a union lists members and no closed days, an office calendar the reverse
/// (<c>CALENDAR-KIND-MISMATCH</c>), and a union does not list itself. Whether members exist and are office calendars is a
/// cross-file check of <see cref="CalendarSet"/>.</para>
/// </remarks>
public static class CalendarLoader
{
    private static readonly ContentPattern Office = new("ST.3 office code", @"^[A-Z]{2}\z");
    private static readonly ContentPattern TimeZoneId = new("IANA time zone", @"^(UTC|[A-Z][A-Za-z_]+(/[A-Z][A-Za-z0-9_+-]+){1,2})\z");
    private static readonly ContentPattern CalendarVersion = new("calendar version (yyyy.n)", @"^[0-9]{4}\.[0-9]+\z");
    private static readonly ContentPattern SourceId = new("source id", @"^[A-Z][A-Z0-9]*(-[A-Z0-9]+)*\z", 64);
    private static readonly ContentPattern Timestamp = new(
        "UTC timestamp (yyyy-MM-ddTHH:mm:ssZ)", @"^[0-9]{4}-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])T([01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9]Z\z");

    private static readonly IReadOnlyDictionary<string, IsoDayOfWeek> DayNames = new Dictionary<string, IsoDayOfWeek>(StringComparer.Ordinal)
    {
        ["MONDAY"] = IsoDayOfWeek.Monday,
        ["TUESDAY"] = IsoDayOfWeek.Tuesday,
        ["WEDNESDAY"] = IsoDayOfWeek.Wednesday,
        ["THURSDAY"] = IsoDayOfWeek.Thursday,
        ["FRIDAY"] = IsoDayOfWeek.Friday,
        ["SATURDAY"] = IsoDayOfWeek.Saturday,
        ["SUNDAY"] = IsoDayOfWeek.Sunday,
    };

    /// <summary>Loads a calendar from JSON text. <paramref name="source"/> names the file in diagnostics (may be empty).</summary>
    public static ContentLoadResult<OfficeCalendar> Load(string json, string source = "")
    {
        var reader = new ContentReader(source);
        using var document = reader.Parse(json);
        OfficeCalendar? calendar = null;
        if (document is not null && reader.IsObject(document.RootElement, string.Empty))
        {
            calendar = Read(reader, document.RootElement);
        }

        return new ContentLoadResult<OfficeCalendar>(reader.ErrorCount == 0 ? calendar : null, reader.Diagnostics);
    }

    private static OfficeCalendar? Read(ContentReader reader, JsonElement root)
    {
        reader.Closed(
            root, string.Empty, "schemaVersion", "calendarId", "office", "kind", "timeZone", "calendarVersion", "description", "assurance", "gaps",
            "coverage", "weekendDays", "members", "sources", "closedDays", "notificationFictions");
        reader.SchemaVersion(root);

        var calendarId = reader.String(root, string.Empty, "calendarId", ContentPatterns.CalendarId, 2, 32);
        var office = reader.String(root, string.Empty, "office", Office, 1, 16);
        var kind = reader.Enum<CalendarKind>(root, string.Empty, "kind");
        var zone = ReadTimeZone(reader, root);
        var version = reader.String(root, string.Empty, "calendarVersion", CalendarVersion, 6, 16);
        var description = reader.OptionalString(root, string.Empty, "description", null, 1, 2000);
        var assurance = reader.Assurance(root);
        var gaps = reader.Gaps(root, string.Empty);
        var coverage = ReadCoverage(reader, root);
        var weekend = ReadWeekend(reader, root);
        var members = reader.StringList(root, string.Empty, "members", ContentPatterns.CalendarId, 2, 10, unique: true, required: false, maxLength: 32);

        var isUnion = kind == CalendarKind.Union && ContentReader.Has(root, "kind");
        if (isUnion)
        {
            if (!ContentReader.Has(root, "members"))
            {
                reader.Error("CALENDAR-KIND-MISMATCH", "/members", "a union calendar lists its 'members'", calendarId);
            }

            if (ContentReader.Has(root, "closedDays"))
            {
                reader.Error("CALENDAR-KIND-MISMATCH", "/closedDays", "a union calendar has no closed days of its own; they come from its members", calendarId);
            }

            if (members.Contains(calendarId, StringComparer.Ordinal))
            {
                reader.Error("CALENDAR-KIND-MISMATCH", "/members", "a union calendar does not list itself as a member", calendarId);
            }
        }
        else if (ContentReader.Has(root, "kind"))
        {
            if (ContentReader.Has(root, "members"))
            {
                reader.Error("CALENDAR-KIND-MISMATCH", "/members", "only a union calendar lists 'members'", calendarId);
            }

            foreach (var required in new[] { "sources", "closedDays" })
            {
                if (!ContentReader.Has(root, required))
                {
                    reader.Error("REQUIRED-PROPERTY", "/" + required, "an office calendar requires '" + required + "'", calendarId);
                }
            }
        }

        var sources = ReadSources(reader, root);
        var sourceIds = new HashSet<string>(sources.Select(s => s.Id), StringComparer.Ordinal);
        var closedDays = ReadClosedDays(reader, root, sourceIds);
        var fictions = ReadFictions(reader, root, sourceIds);

        if (zone is null || coverage is null)
        {
            return null;
        }

        return new OfficeCalendar(
            calendarId, office, kind, zone, version, description, assurance, gaps, coverage, weekend, members, sources, closedDays, fictions);
    }

    private static DateTimeZone? ReadTimeZone(ContentReader reader, JsonElement root)
    {
        // The time zone always comes from the calendar data, never from the server (FR-02): a missing one is an error, not UTC.
        var id = reader.String(root, string.Empty, "timeZone", TimeZoneId, 1, 64);
        if (id.Length == 0 || !TimeZoneId.IsMatch(id))
        {
            return null;
        }

        var zone = PinnedTimeZoneData.Zones.GetZoneOrNull(id);
        if (zone is null)
        {
            reader.Error("CALENDAR-UNKNOWN-TIME-ZONE", "/timeZone", "'" + id + "' is not a time zone of the pinned TZDB " + PinnedTimeZoneData.PinnedTzdbVersion, id);
        }

        return zone;
    }

    private static DateInterval? ReadCoverage(ContentReader reader, JsonElement root)
    {
        if (!root.TryGetProperty("coverage", out var element))
        {
            reader.Error("REQUIRED-PROPERTY", "/coverage", "required property 'coverage' is missing");
            return null;
        }

        if (!reader.IsObject(element, "/coverage"))
        {
            return null;
        }

        reader.Closed(element, "/coverage", "from", "to");
        var from = reader.OptionalDate(element, "/coverage", "from");
        var to = reader.OptionalDate(element, "/coverage", "to");
        if (!ContentReader.Has(element, "from") || !ContentReader.Has(element, "to"))
        {
            reader.Error("REQUIRED-PROPERTY", "/coverage", "coverage needs 'from' and 'to'");
            return null;
        }

        if (from is not { } start || to is not { } end)
        {
            return null;
        }

        if (end < start)
        {
            reader.Error("CALENDAR-COVERAGE-RANGE", "/coverage", "coverage ends before it starts");
            return null;
        }

        return new DateInterval(start, end);
    }

    private static IReadOnlyList<IsoDayOfWeek> ReadWeekend(ContentReader reader, JsonElement root)
    {
        var result = new List<IsoDayOfWeek>();
        var names = reader.StringList(root, string.Empty, "weekendDays", null, 0, 3, unique: true, required: true, maxLength: 9);
        for (var index = 0; index < names.Count; index++)
        {
            if (DayNames.TryGetValue(names[index], out var day))
            {
                result.Add(day);
            }
            else
            {
                reader.Error(
                    "UNKNOWN-VALUE",
                    ContentReader.Child(ContentReader.Child(string.Empty, "weekendDays"), index),
                    "'" + ContentReader.Truncate(names[index]) + "' is not one of: " + string.Join(", ", DayNames.Keys.Order(StringComparer.Ordinal)));
            }
        }

        return result;
    }

    private static IReadOnlyList<CalendarSource> ReadSources(ContentReader reader, JsonElement root)
    {
        var result = new List<CalendarSource>();
        if (!reader.TryArray(root, string.Empty, "sources", required: false, 1, 200, out var array))
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var pointer = ContentReader.Child("/sources", index++);
            if (!reader.IsObject(item, pointer))
            {
                continue;
            }

            reader.Closed(item, pointer, "id", "title", "url", "publishedOn");
            var id = reader.String(item, pointer, "id", SourceId, 1, 64);
            var title = reader.String(item, pointer, "title", null, 1, 200);
            var url = reader.String(item, pointer, "url", ContentPatterns.HttpsUrl, 1, 500);
            var publishedOn = reader.OptionalDate(item, pointer, "publishedOn");
            if (id.Length > 0 && !seen.Add(id))
            {
                reader.Error("CALENDAR-DUPLICATE-SOURCE", ContentReader.Child(pointer, "id"), "source id '" + id + "' is listed more than once", id);
            }

            result.Add(new CalendarSource(id, title, url, publishedOn is { } date ? LocalDatePattern.Iso.Format(date) : null));
        }

        return result;
    }

    private static IReadOnlyList<CalendarClosedDay> ReadClosedDays(ContentReader reader, JsonElement root, HashSet<string> sourceIds)
    {
        var result = new List<CalendarClosedDay>();
        if (!reader.TryArray(root, string.Empty, "closedDays", required: false, 0, 2000, out var array))
        {
            return result;
        }

        var firstByDate = new Dictionary<LocalDate, int>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var pointer = ContentReader.Child("/closedDays", index);
            if (reader.IsObject(item, pointer))
            {
                reader.Closed(item, pointer, "date", "label", "sourceRef", "recordedAt", "withdrawnAt", "provisional");
                var date = reader.OptionalDate(item, pointer, "date");
                if (!ContentReader.Has(item, "date"))
                {
                    reader.Error("REQUIRED-PROPERTY", ContentReader.Child(pointer, "date"), "required property 'date' is missing");
                }

                var label = reader.OptionalString(item, pointer, "label", null, 1, 200);
                var sourceRef = SourceRef(reader, item, pointer, sourceIds);
                var recordedAt = ReadInstant(reader, item, pointer, "recordedAt", required: true);
                var withdrawnAt = ReadInstant(reader, item, pointer, "withdrawnAt", required: false);
                var provisional = reader.ConstTrueFlag(item, pointer, "provisional");

                if (recordedAt is { } recorded && withdrawnAt is { } withdrawn && withdrawn <= recorded)
                {
                    reader.Error("CALENDAR-WITHDRAWN-BEFORE-RECORDED", ContentReader.Child(pointer, "withdrawnAt"), "a closure is withdrawn after it was recorded");
                }
                else if (date is { } day && recordedAt is { } at && sourceRef.Length > 0)
                {
                    if (firstByDate.TryGetValue(day, out var first))
                    {
                        reader.Error(
                            "CALENDAR-DUPLICATE-DAY",
                            ContentReader.Child(pointer, "date"),
                            LocalDatePattern.Iso.Format(day) + " is already listed at " + ContentReader.Child("/closedDays", first) + "; one entry per date",
                            LocalDatePattern.Iso.Format(day));
                    }
                    else
                    {
                        firstByDate.Add(day, index);
                        result.Add(new CalendarClosedDay(day, label, sourceRef, at, withdrawnAt, provisional));
                    }
                }
            }

            index++;
        }

        return result;
    }

    private static IReadOnlyList<NotificationFiction> ReadFictions(ContentReader reader, JsonElement root, HashSet<string> sourceIds)
    {
        var result = new List<NotificationFiction>();
        if (!reader.TryArray(root, string.Empty, "notificationFictions", required: false, 1, 20, out var array))
        {
            return result;
        }

        var pointers = new List<string>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var pointer = ContentReader.Child("/notificationFictions", index++);
            if (!reader.IsObject(item, pointer))
            {
                continue;
            }

            reader.Closed(item, pointer, "code", "kind", "days", "thresholdDays", "effectiveFrom", "effectiveTo", "sourceRef");
            var code = reader.String(item, pointer, "code", ContentPatterns.DottedCode, 1, 100);
            var kind = reader.OptionalEnum<NotificationFictionKind>(item, pointer, "kind");
            if (!ContentReader.Has(item, "kind"))
            {
                reader.Error("REQUIRED-PROPERTY", ContentReader.Child(pointer, "kind"), "required property 'kind' is missing");
            }

            var days = reader.OptionalInteger(item, pointer, "days", 1, 60);
            var threshold = reader.OptionalInteger(item, pointer, "thresholdDays", 1, 60);
            var from = reader.Date(item, pointer, "effectiveFrom");
            var to = reader.OptionalDate(item, pointer, "effectiveTo");
            var sourceRef = SourceRef(reader, item, pointer, sourceIds);

            var shapeOk = kind switch
            {
                NotificationFictionKind.DocumentDatePlusDays => ContentReader.Has(item, "days") && !ContentReader.Has(item, "thresholdDays"),
                NotificationFictionKind.DocumentDateWithExcessExtension => ContentReader.Has(item, "thresholdDays") && !ContentReader.Has(item, "days"),
                _ => true,
            };
            if (!shapeOk)
            {
                reader.Error(
                    "CALENDAR-FICTION-SHAPE",
                    pointer,
                    "a documentDatePlusDays fiction has 'days' and no 'thresholdDays'; a documentDateWithExcessExtension fiction the reverse",
                    code);
                continue;
            }

            if (to is { } end && end < from)
            {
                reader.Error("CALENDAR-FICTION-RANGE", ContentReader.Child(pointer, "effectiveTo"), "effectiveTo is before effectiveFrom", code);
                continue;
            }

            // An invalid value was reported where it was read; the entry is then not built.
            var valueRead = kind == NotificationFictionKind.DocumentDatePlusDays ? days is not null : threshold is not null;
            if (kind is not { } fictionKind || !valueRead || code.Length == 0 || sourceRef.Length == 0 || !ContentReader.Has(item, "effectiveFrom"))
            {
                continue;
            }

            var fiction = new NotificationFiction(code, fictionKind, (int?)days, (int?)threshold, from, to, sourceRef);
            for (var other = 0; other < result.Count; other++)
            {
                if (string.Equals(result[other].Code, code, StringComparison.Ordinal) && Overlaps(result[other], fiction))
                {
                    reader.Error(
                        "CALENDAR-FICTION-OVERLAP",
                        ContentReader.Child(pointer, "effectiveFrom"),
                        "fiction '" + code + "' already has an entry effective in this window at " + pointers[other] + "; windows of one code are disjoint",
                        code);
                }
            }

            result.Add(fiction);
            pointers.Add(pointer);
        }

        return result;
    }

    private static bool Overlaps(NotificationFiction a, NotificationFiction b) =>
        (a.EffectiveTo is not { } aEnd || b.EffectiveFrom <= aEnd) && (b.EffectiveTo is not { } bEnd || a.EffectiveFrom <= bEnd);

    private static string SourceRef(ContentReader reader, JsonElement item, string pointer, HashSet<string> sourceIds)
    {
        var sourceRef = reader.String(item, pointer, "sourceRef", SourceId, 1, 64);
        if (sourceRef.Length > 0 && !sourceIds.Contains(sourceRef))
        {
            reader.Error("CALENDAR-UNKNOWN-SOURCE", ContentReader.Child(pointer, "sourceRef"), "sourceRef '" + sourceRef + "' is not an id in 'sources'", sourceRef);
            return string.Empty;
        }

        return sourceRef;
    }

    private static Instant? ReadInstant(ContentReader reader, JsonElement item, string pointer, string name, bool required)
    {
        if (!item.TryGetProperty(name, out var element))
        {
            if (required)
            {
                reader.Error("REQUIRED-PROPERTY", ContentReader.Child(pointer, name), "required property '" + name + "' is missing");
            }

            return null;
        }

        var path = ContentReader.Child(pointer, name);
        var text = reader.StringValue(element, path, Timestamp, 1, 40);
        if (text is null || !Timestamp.IsMatch(text))
        {
            return null;
        }

        var parsed = InstantPattern.General.Parse(text);
        if (parsed.Success)
        {
            return parsed.Value;
        }

        reader.Error("INVALID-DATE", path, "'" + text + "' is not an instant that exists");
        return null;
    }
}
