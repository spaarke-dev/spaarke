using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Calendars;

/// <summary>
/// All calendar files of one release (or of the golden fixtures), loaded together and cross-checked: ids are unique, and every union
/// member exists and is an office calendar (unions do not nest). Lookups go through <see cref="AsOf"/>, which always takes an
/// explicit as-of instant (NFR-05).
/// </summary>
public sealed class CalendarSet
{
    private readonly Dictionary<string, OfficeCalendar> _byId = new(StringComparer.Ordinal);
    private IReadOnlyList<string>? _calendarIds;

    private CalendarSet(IReadOnlyList<OfficeCalendar> calendars)
    {
        Calendars = calendars;
    }

    /// <summary>The calendars, in the order given.</summary>
    public IReadOnlyList<OfficeCalendar> Calendars { get; }

    /// <summary>Every calendar id, ordinal order. The validator's <c>RuleValidationContext.CalendarIds</c>.</summary>
    public IReadOnlyList<string> CalendarIds => _calendarIds ??= _byId.Keys.Order(StringComparer.Ordinal).ToList();

    /// <summary>The calendar with exactly this id (ordinal), or null.</summary>
    public OfficeCalendar? Find(string? calendarId) => calendarId is not null && _byId.TryGetValue(calendarId, out var found) ? found : null;

    /// <summary>
    /// The calendar <paramref name="calendarId"/> as it was on record at <paramref name="asOf"/>: a closed day recorded after
    /// <paramref name="asOf"/>, or withdrawn by then, does not count (design 6.4, NFR-05). A union is resolved to its members.
    /// </summary>
    /// <exception cref="ArgumentException">No calendar of the set has this id.</exception>
    public CalendarView AsOf(string calendarId, Instant asOf)
    {
        var calendar = Find(calendarId) ?? throw new ArgumentException("No calendar of the set has the id '" + calendarId + "'.", nameof(calendarId));
        var members = calendar.Members.Select(member => _byId[member]).ToList();
        return new CalendarView(calendar, members, asOf);
    }

    /// <summary>Loads every calendar file and cross-checks them. Any error in any file means no set.</summary>
    /// <param name="sources">Each file's name (for diagnostics) and JSON text, as the caller read them.</param>
    public static ContentLoadResult<CalendarSet> Load(IEnumerable<CatalogSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var diagnostics = new List<ContentDiagnostic>();
        var calendars = new List<KeyValuePair<string, OfficeCalendar>>();
        var failed = false;
        foreach (var source in sources)
        {
            var result = CalendarLoader.Load(source.Json, source.Name);
            diagnostics.AddRange(result.Diagnostics);
            if (result.Value is { } calendar)
            {
                calendars.Add(new KeyValuePair<string, OfficeCalendar>(source.Name, calendar));
            }
            else
            {
                failed = true;
            }
        }

        if (failed)
        {
            // A file that did not load may be the member another file names; cross-checking now would only add noise.
            return new ContentLoadResult<CalendarSet>(null, diagnostics);
        }

        var combined = Create(calendars);
        diagnostics.AddRange(combined.Diagnostics);
        return new ContentLoadResult<CalendarSet>(combined.Value, diagnostics);
    }

    /// <summary>Cross-checks calendars that are already loaded. The key of each pair names the file in diagnostics.</summary>
    public static ContentLoadResult<CalendarSet> Create(IReadOnlyList<KeyValuePair<string, OfficeCalendar>> calendars)
    {
        ArgumentNullException.ThrowIfNull(calendars);
        var set = new CalendarSet(calendars.Select(c => c.Value).ToList());
        var diagnostics = new List<ContentDiagnostic>();
        var origin = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (source, calendar) in calendars)
        {
            if (origin.TryGetValue(calendar.CalendarId, out var first))
            {
                diagnostics.Add(Error("CALENDAR-DUPLICATE-ID", source, "/calendarId", "calendar id '" + calendar.CalendarId + "' is already used by " + Where(first), calendar.CalendarId));
            }
            else
            {
                origin.Add(calendar.CalendarId, source);
                set._byId.Add(calendar.CalendarId, calendar);
            }
        }

        foreach (var (source, calendar) in calendars)
        {
            for (var index = 0; index < calendar.Members.Count; index++)
            {
                var member = calendar.Members[index];
                var pointer = "/members/" + ContentReader.Number(index);
                if (set.Find(member) is not { } found)
                {
                    diagnostics.Add(Error("CALENDAR-UNKNOWN-MEMBER", source, pointer, "union member '" + member + "' is not a calendar of the set", member));
                }
                else if (found.Kind != CalendarKind.Office)
                {
                    diagnostics.Add(Error("CALENDAR-MEMBER-NOT-OFFICE", source, pointer, "union member '" + member + "' is itself a union; members are office calendars", member));
                }
            }
        }

        var failed = diagnostics.Any(d => d.Severity == ContentSeverity.Error);
        return new ContentLoadResult<CalendarSet>(failed ? null : set, diagnostics);
    }

    private static string Where(string location) => location.Length == 0 ? "another file" : location;

    private static ContentDiagnostic Error(string id, string source, string pointer, string message, string code) =>
        new(ContentSeverity.Error, id, message, source, pointer, code);
}
