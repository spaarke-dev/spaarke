using System.Text.RegularExpressions;
using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Taxonomy;

/// <summary>The offices of a legacy rule: the ST.3 codes it can be scoped to, and the jurisdiction entries that are not one.</summary>
/// <param name="Offices">Distinct ST.3 codes, in ordinal order.</param>
/// <param name="NonSt3">Abbreviations that are not a two-letter ST.3 code (sub-national, historic), in ordinal order.</param>
public sealed record RuleOffices(IReadOnlyList<string> Offices, IReadOnlyList<string> NonSt3);

/// <summary>
/// Legacy jurisdictions to offices (task 203). A legacy country is an office when its abbreviation is a two-letter upper-case code
/// (WIPO ST.3); anything else (a state, a region of a country, a historic entity) has no office in schema v1 and is reported, not
/// guessed. Identity is by the code, never the country name (design 6.7). Also: the calendar a rule of an office rolls on, the
/// draft folder of an IP type, and the source a document signal of an office comes from.
/// </summary>
public static partial class OfficeTaxonomy
{
    /// <summary>The folder of a rule scoped to two or more offices.</summary>
    public const string Multi = "MULTI";

    [GeneratedRegex("^[A-Z]{2}$")]
    private static partial Regex St3();

    /// <summary>The office calendars in content/docketing/calendars; every other office has none yet.</summary>
    public static IReadOnlyDictionary<string, string> Calendars { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["EP"] = "EPO",
        ["US"] = "USPTO",
        ["WO"] = "WIPO",
    };

    /// <summary>The ST.3 offices of the rule's jurisdictions, and the jurisdiction entries that have none.</summary>
    public static RuleOffices OfficesOf(NormalisedRule rule, LegacyLookups lookups)
    {
        var offices = new SortedSet<string>(StringComparer.Ordinal);
        var other = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var id in rule.Rule.JurisdictionIds)
        {
            if (!lookups.Countries.TryGetValue(id, out var country))
            {
                other.Add("?" + id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                continue;
            }

            var code = Text.Clean(country.Abbreviation).ToUpperInvariant();
            (St3().IsMatch(code) ? offices : other).Add(code);
        }

        return new RuleOffices(offices.ToArray(), other.ToArray());
    }

    /// <summary>The draft folder of a set of offices: the office itself, or <see cref="Multi"/>.</summary>
    public static string Folder(IReadOnlyList<string> offices) => offices.Count == 1 ? offices[0] : Multi;

    /// <summary>The calendar a single-office rule rolls on, or null (no calendar for the office, or several offices).</summary>
    public static string? CalendarOf(IReadOnlyList<string> offices) =>
        offices.Count == 1 && Calendars.TryGetValue(offices[0], out var calendar) ? calendar : null;

    /// <summary>The area segment of an IP type (schema v1 ipType to the catalog's {AREA}).</summary>
    public static string Area(string ipType) => ipType switch
    {
        "PATENT" => "PAT",
        "UTILITY_MODEL" => "UM",
        "DESIGN" => "DES",
        "TRADEMARK" => "TM",
        "SPC" => "SPC",
        _ => throw new ArgumentOutOfRangeException(nameof(ipType), ipType, "Not a schema v1 IP type."),
    };

    /// <summary>
    /// The source of a document signal: the US sources of the spike, EPO, the three WIPO systems by IP type, EUIPO, and
    /// <c>OFFICE_{CC}</c> for an office with no named source yet (a proposal, listed in the coverage report).
    /// </summary>
    public static string SignalSource(string office, string ipType) => office switch
    {
        "US" => ipType == "TRADEMARK" ? "USPTO_TRADEMARKS" : "USPTO_PATENTS",
        "EP" => "EPO",
        "WO" => ipType switch
        {
            "DESIGN" => "WIPO_HAGUE",
            "TRADEMARK" => "WIPO_MADRID",
            _ => "WIPO_PCT",
        },
        "EM" => "EUIPO",
        _ => "OFFICE_" + office,
    };
}
