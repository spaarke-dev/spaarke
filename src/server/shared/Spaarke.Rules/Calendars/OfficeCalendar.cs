using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Calendars;

/// <summary>An office calendar with its own closed days, or a union of office calendars (<c>calendar.schema.json</c> <c>kind</c>).</summary>
public enum CalendarKind
{
    /// <summary>One office's calendar: weekend days plus the closed days it lists.</summary>
    [ContentSchemaName("office")]
    Office = 0,

    /// <summary>Closed whenever any member calendar is closed (EPO: EPC R.134(1)). Has no closed days of its own.</summary>
    [ContentSchemaName("union")]
    Union = 1,
}

/// <summary>How a notification fiction derives the date a document counts as notified (<c>calendar.schema.json</c> <c>$defs/notificationFiction</c>).</summary>
public enum NotificationFictionKind
{
    /// <summary>Deemed notified a fixed number of days after the document date (the EPO ten-day rule, documents dated up to 2023-10-31).</summary>
    [ContentSchemaName("documentDatePlusDays")]
    DocumentDatePlusDays = 0,

    /// <summary>
    /// Deemed notified on the document date, and the period is extended by the days receipt exceeded the threshold
    /// (EPO R.126(2) from 2023-11-01: received more than 7 days after the date).
    /// </summary>
    [ContentSchemaName("documentDateWithExcessExtension")]
    DocumentDateWithExcessExtension = 1,
}

/// <summary>An office publication a calendar cites: a holiday notice, a closure notice, an official gazette.</summary>
/// <param name="Id">The id closed days and fictions refer to (<c>sourceRef</c>).</param>
/// <param name="Title">Display title.</param>
/// <param name="Url">The publication's https URL.</param>
/// <param name="PublishedOn">The publication date as ISO <c>uuuu-MM-dd</c>, or null.</param>
public sealed record CalendarSource(string Id, string Title, string Url, string? PublishedOn);

/// <summary>
/// One day an office is closed, with its bitemporal record time: <see cref="RecordedAt"/> is when the closure entered the calendar
/// data, so a lookup as of an earlier instant does not see it (design 6.4, NFR-05). A withdrawn closure is invisible from
/// <see cref="WithdrawnAt"/> on.
/// </summary>
public sealed class CalendarClosedDay
{
    /// <summary>Creates a closed day.</summary>
    public CalendarClosedDay(LocalDate date, string? label, string sourceRef, Instant recordedAt, Instant? withdrawnAt, bool provisional)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourceRef);
        if (withdrawnAt is { } withdrawn && withdrawn <= recordedAt)
        {
            throw new ArgumentException("A closure is withdrawn after it was recorded.", nameof(withdrawnAt));
        }

        Date = date;
        Label = label;
        SourceRef = sourceRef;
        RecordedAt = recordedAt;
        WithdrawnAt = withdrawnAt;
        Provisional = provisional;
    }

    /// <summary>The office-local date that is closed.</summary>
    public LocalDate Date { get; }

    /// <summary>Display only (the holiday's name); never read by evaluation.</summary>
    public string? Label { get; }

    /// <summary>The id of the <see cref="CalendarSource"/> that publishes the closure.</summary>
    public string SourceRef { get; }

    /// <summary>When the closure entered the calendar data (UTC).</summary>
    public Instant RecordedAt { get; }

    /// <summary>When an announced closure was withdrawn (UTC), or null.</summary>
    public Instant? WithdrawnAt { get; }

    /// <summary>True when the office has not yet published the day (expected from the statutory list).</summary>
    public bool Provisional { get; }

    /// <summary>True when the closure is on record at <paramref name="asOf"/>: recorded at or before it, and not withdrawn by then.</summary>
    public bool IsKnownAt(Instant asOf) => RecordedAt <= asOf && (WithdrawnAt is not { } withdrawn || withdrawn > asOf);
}

/// <summary>
/// One entry of a notification fiction (for example <c>EPO.R126</c>). Several entries share a code with disjoint effective windows;
/// the document date selects the entry (<see cref="OfficeCalendar.FindNotificationFiction"/>).
/// </summary>
public sealed class NotificationFiction
{
    /// <summary>Creates an entry. Exactly one of <paramref name="days"/> (plus-days kind) and <paramref name="thresholdDays"/> (excess kind) is set.</summary>
    public NotificationFiction(string code, NotificationFictionKind kind, int? days, int? thresholdDays, LocalDate effectiveFrom, LocalDate? effectiveTo, string sourceRef)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        ArgumentException.ThrowIfNullOrEmpty(sourceRef);
        var valid = kind == NotificationFictionKind.DocumentDatePlusDays
            ? days is > 0 && thresholdDays is null
            : thresholdDays is > 0 && days is null;
        if (!valid)
        {
            throw new ArgumentException("A documentDatePlusDays fiction has 'days' only; a documentDateWithExcessExtension fiction has 'thresholdDays' only.", nameof(kind));
        }

        if (effectiveTo is { } to && to < effectiveFrom)
        {
            throw new ArgumentException("effectiveTo is before effectiveFrom.", nameof(effectiveTo));
        }

        Code = code;
        Kind = kind;
        Days = days;
        ThresholdDays = thresholdDays;
        EffectiveFrom = effectiveFrom;
        EffectiveTo = effectiveTo;
        SourceRef = sourceRef;
    }

    /// <summary>The fiction code a formula's <c>notificationFiction</c> step names (<c>EPO.R126</c>).</summary>
    public string Code { get; }

    /// <summary>How the entry derives the notification date.</summary>
    public NotificationFictionKind Kind { get; }

    /// <summary>The days added to the document date (<see cref="NotificationFictionKind.DocumentDatePlusDays"/>); otherwise null.</summary>
    public int? Days { get; }

    /// <summary>The days of receipt after the document date that cause no extension (<see cref="NotificationFictionKind.DocumentDateWithExcessExtension"/>); otherwise null.</summary>
    public int? ThresholdDays { get; }

    /// <summary>The first document date the entry applies to.</summary>
    public LocalDate EffectiveFrom { get; }

    /// <summary>The last document date the entry applies to, or null (open-ended).</summary>
    public LocalDate? EffectiveTo { get; }

    /// <summary>The id of the <see cref="CalendarSource"/> that sets the rule.</summary>
    public string SourceRef { get; }

    /// <summary>True when a document dated <paramref name="documentDate"/> falls in the entry's effective window.</summary>
    public bool AppliesTo(LocalDate documentDate) => documentDate >= EffectiveFrom && (EffectiveTo is not { } to || documentDate <= to);
}

/// <summary>
/// One calendar file (<c>calendars/{ID}.json</c>, <c>content/docketing/schema/calendar.schema.json</c>), as <see cref="CalendarLoader"/>
/// read it. The time zone always comes from this data, never from the server (FR-02). Look days up through
/// <see cref="CalendarSet.AsOf"/>, which resolves union members and applies the bitemporal as-of instant.
/// </summary>
public sealed class OfficeCalendar
{
    private readonly Dictionary<LocalDate, CalendarClosedDay> _closedDaysByDate = [];

    internal OfficeCalendar(
        string calendarId,
        string office,
        CalendarKind kind,
        DateTimeZone timeZone,
        string calendarVersion,
        string? description,
        ContentAssurance assurance,
        IReadOnlyList<string> gaps,
        DateInterval coverage,
        IReadOnlyList<IsoDayOfWeek> weekendDays,
        IReadOnlyList<string> members,
        IReadOnlyList<CalendarSource> sources,
        IReadOnlyList<CalendarClosedDay> closedDays,
        IReadOnlyList<NotificationFiction> notificationFictions)
    {
        CalendarId = calendarId;
        Office = office;
        Kind = kind;
        TimeZone = timeZone;
        CalendarVersion = calendarVersion;
        Description = description;
        Assurance = assurance;
        Gaps = gaps;
        Coverage = coverage;
        WeekendDays = weekendDays;
        Members = members;
        Sources = sources;
        ClosedDays = closedDays;
        NotificationFictions = notificationFictions;
        foreach (var day in closedDays)
        {
            // The loader allows one entry per date (CALENDAR-DUPLICATE-DAY).
            _closedDaysByDate.Add(day.Date, day);
        }
    }

    /// <summary>The calendar id (<c>USPTO</c>, <c>EPO</c>, <c>EPO-MUNICH</c>).</summary>
    public string CalendarId { get; }

    /// <summary>The WIPO ST.3 code of the office (<c>US</c>, <c>EP</c>, <c>WO</c>).</summary>
    public string Office { get; }

    /// <summary>Office or union.</summary>
    public CalendarKind Kind { get; }

    /// <summary>The office's IANA time zone, from <see cref="PinnedTimeZoneData.Zones"/>. Deadlines are local dates in this zone (NFR-05).</summary>
    public DateTimeZone TimeZone { get; }

    /// <summary>The calendar release label stamped on outcomes (design 6.4), for example <c>2027.1</c>.</summary>
    public string CalendarVersion { get; }

    /// <summary>Display only.</summary>
    public string? Description { get; }

    /// <summary>Every calendar renders as "draft - not counsel-verified" in R1.</summary>
    public ContentAssurance Assurance { get; }

    /// <summary>Open gap ids that affect the calendar; empty when none.</summary>
    public IReadOnlyList<string> Gaps { get; }

    /// <summary>The inclusive range the calendar is maintained for. A roll that leaves it does not guess (<see cref="CalendarView.Roll"/>).</summary>
    public DateInterval Coverage { get; }

    /// <summary>The weekly non-working days, in file order. Explicit: there is no default weekend.</summary>
    public IReadOnlyList<IsoDayOfWeek> WeekendDays { get; }

    /// <summary>A union's member calendar ids, in file order; empty for an office calendar.</summary>
    public IReadOnlyList<string> Members { get; }

    /// <summary>The publications closed days and fictions cite.</summary>
    public IReadOnlyList<CalendarSource> Sources { get; }

    /// <summary>The closed days, in file order (one per date); empty for a union.</summary>
    public IReadOnlyList<CalendarClosedDay> ClosedDays { get; }

    /// <summary>The notification fictions defined in this calendar, in file order.</summary>
    public IReadOnlyList<NotificationFiction> NotificationFictions { get; }

    /// <summary>
    /// The entry of fiction <paramref name="code"/> that applies to a document dated <paramref name="documentDate"/>, or null when
    /// the calendar does not define the code or no entry's window holds the date.
    /// </summary>
    public NotificationFiction? FindNotificationFiction(string code, LocalDate documentDate)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        return NotificationFictions.FirstOrDefault(f => string.Equals(f.Code, code, StringComparison.Ordinal) && f.AppliesTo(documentDate));
    }

    /// <summary>The closed day listed for <paramref name="date"/> that is on record at <paramref name="asOf"/>, or null.</summary>
    public CalendarClosedDay? ClosedDayKnownAt(LocalDate date, Instant asOf) =>
        _closedDaysByDate.TryGetValue(date, out var day) && day.IsKnownAt(asOf) ? day : null;

    /// <summary>True when <paramref name="date"/> falls on one of the calendar's weekend days.</summary>
    public bool IsWeekend(LocalDate date) => WeekendDays.Contains(date.DayOfWeek);

    /// <summary>True when the calendar defines at least one entry of fiction <paramref name="code"/>.</summary>
    public bool DefinesNotificationFiction(string code) =>
        NotificationFictions.Any(f => string.Equals(f.Code, code, StringComparison.Ordinal));
}
