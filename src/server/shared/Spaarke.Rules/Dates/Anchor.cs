using NodaTime;

namespace Spaarke.Rules.Dates;

/// <summary>
/// The date a formula starts from, resolved from named date facts (spec FR-01, FR-03; design 6.2): one fact, or the first
/// non-empty of an ordered list (priority date, else the international filing date). A fact that is absent or null is
/// <b>missing</b>: the anchor names it and the computation "cannot evaluate"; it is never defaulted.
/// </summary>
public sealed class Anchor
{
    private Anchor(IReadOnlyList<string> requested, string? source, LocalDate? date)
    {
        Requested = requested;
        Source = source;
        Date = date;
    }

    /// <summary>The fact names asked for, in order.</summary>
    public IReadOnlyList<string> Requested { get; }

    /// <summary>The fact that supplied <see cref="Date"/>; null when the anchor is missing.</summary>
    public string? Source { get; }

    /// <summary>The anchor date; null when every requested fact is absent or null.</summary>
    public LocalDate? Date { get; }

    /// <summary>True when no requested fact has a date.</summary>
    public bool IsMissing => Date is null;

    /// <summary>An anchor on a known date (<paramref name="source"/> names where it came from).</summary>
    public static Anchor Of(string source, LocalDate date)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        return new Anchor([source], source, date);
    }

    /// <summary>The date fact <paramref name="fact"/> of <paramref name="dates"/>; missing when absent or null.</summary>
    public static Anchor From(string fact, IReadOnlyDictionary<string, LocalDate?> dates)
    {
        ArgumentException.ThrowIfNullOrEmpty(fact);
        return FirstNonEmpty([fact], dates);
    }

    /// <summary>The first of <paramref name="facts"/>, in order, that has a date in <paramref name="dates"/>; missing when none has.</summary>
    public static Anchor FirstNonEmpty(IReadOnlyList<string> facts, IReadOnlyDictionary<string, LocalDate?> dates)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(dates);
        if (facts.Count == 0)
        {
            throw new ArgumentException("An anchor names at least one fact.", nameof(facts));
        }

        var requested = facts.ToArray();
        foreach (var fact in requested)
        {
            if (dates.TryGetValue(fact, out var value) && value is { } date)
            {
                return new Anchor(requested, fact, date);
            }
        }

        return new Anchor(requested, null, null);
    }

    /// <summary>
    /// The office-local date of <paramref name="instant"/> in <paramref name="officeZone"/> (a deadline is a local date at the
    /// office; design 6.4). Take the zone from <see cref="PinnedTimeZoneData.Zones"/>.
    /// </summary>
    public static Anchor FromInstant(string source, Instant instant, DateTimeZone officeZone)
    {
        ArgumentNullException.ThrowIfNull(officeZone);
        return Of(source, instant.InZone(officeZone).Date);
    }

    /// <summary>Reserved in schema v1 (R6 f, the anchor kind <c>actionFactDate</c>): always throws <see cref="ReservedOperatorException"/>.</summary>
    public static Anchor ActionFactDate(string fact) => throw new ReservedOperatorException("actionFactDate");
}
