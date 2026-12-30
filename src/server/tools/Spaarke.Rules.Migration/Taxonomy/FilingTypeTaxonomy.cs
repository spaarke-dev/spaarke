using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Taxonomy;

/// <summary>How a legacy subtype (or relationship) reads for one office and IP type.</summary>
public enum FilingTypeStatus
{
    /// <summary>Mapped to an IP filing-type code.</summary>
    Mapped,

    /// <summary>A contentious proceeding or a domain-name subtype: scope decision U-14, not a filing type.</summary>
    U14,

    /// <summary>No filing-type code fits (the IP reference list has none for this office, or the subtype has no equivalent).</summary>
    Gap,
}

/// <summary>One reading of a legacy subtype for one office and IP type.</summary>
public sealed record FilingTypeReading(FilingTypeStatus Status, string? Code);

/// <summary>One row of the IP filing-type reference list: the offices it is restricted to (empty: any office), its route and kind code.</summary>
public sealed record FilingTypeRef(IReadOnlyList<string> Offices, string Route, string Kind);

/// <summary>
/// Legacy subtypes and relationships to IP filing-type codes (task 203; IP tasks 016 and 017). The codes, offices, routes and kinds are
/// the IP reference list <c>scripts/seed-data/reference/sprk_ipfilingtype_ref.json</c> at IP commit 6d782a301d (task 017: 50 codes,
/// hyphen style; adds XX-PAT-PROV for AU and IN, XX-UM-REG and XX-UM-REGPCT for AP and OA). An <c>XX-</c> code
/// with an office list applies at those offices only; one with no list applies at any office that has no own code. XX-TM-REREG and
/// XX-DES-REREG are never mapped (valid nowhere until IP seeds HK and SG). Trademark and design filing types have no subtype (IP owner
/// decision 2026-12-08), so a mapping never invents one: a subtype with no code is a gap.
/// </summary>
public static class FilingTypeTaxonomy
{
    /// <summary>The IP reference release the codes were read from.</summary>
    public const string ReferenceCommit = "6d782a301d";

    /// <summary>The filing-type codes with the offices each is restricted to (empty: any office), route and filing kind.</summary>
    public static IReadOnlyDictionary<string, FilingTypeRef> Codes { get; } = new SortedDictionary<string, FilingTypeRef>(StringComparer.Ordinal)
    {
        ["BX-TM-APP"] = new(["BX"], "REGIONAL", "ORIGINAL"),
        ["DE-UM-BRANCH"] = new(["DE"], "NATIONAL", "BRANCH_OFF"),
        ["EM-DES-RCD"] = new(["EM"], "EU_WIDE", "ORIGINAL"),
        ["EM-TM-EUTM"] = new(["EM"], "EU_WIDE", "ORIGINAL"),
        ["EP-PAT-APP"] = new(["EP"], "REGIONAL", "ORIGINAL"),
        ["EP-PAT-DIV"] = new(["EP"], "REGIONAL", "DIVISIONAL"),
        ["EP-PAT-EPCT"] = new(["EP"], "REGIONAL_PCT_PHASE", "ORIGINAL"),
        ["EP-PAT-UP"] = new(["EP"], "UNITARY", "ORIGINAL"),
        ["GB-DES-REREG"] = new(["GB"], "NATIONAL", "RE_REGISTRATION"),
        ["GB-TM-COMP"] = new(["GB"], "NATIONAL", "RE_REGISTRATION"),
        ["US-DES-APP"] = new(["US"], "NATIONAL", "ORIGINAL"),
        ["US-DES-CON"] = new(["US"], "NATIONAL", "CONTINUATION"),
        ["US-DES-DIV"] = new(["US"], "NATIONAL", "DIVISIONAL"),
        ["US-PAT-BYP"] = new(["US"], "NATIONAL", "CONTINUATION"),
        ["US-PAT-CIP"] = new(["US"], "NATIONAL", "CIP"),
        ["US-PAT-CON"] = new(["US"], "NATIONAL", "CONTINUATION"),
        ["US-PAT-DIV"] = new(["US"], "NATIONAL", "DIVISIONAL"),
        ["US-PAT-NS"] = new(["US"], "PCT_NATIONAL_PHASE", "ORIGINAL"),
        ["US-PAT-PLANT"] = new(["US"], "NATIONAL", "ORIGINAL"),
        ["US-PAT-PROV"] = new(["US"], "NATIONAL", "PROVISIONAL"),
        ["US-PAT-RE"] = new(["US"], "NATIONAL", "REISSUE"),
        ["US-PAT-UTIL"] = new(["US"], "NATIONAL", "ORIGINAL"),
        ["US-TM-APP"] = new(["US"], "NATIONAL", "ORIGINAL"),
        ["US-TM-DIV"] = new(["US"], "NATIONAL", "DIVISIONAL"),
        ["WO-DES-IR"] = new(["WO"], "HAGUE_IR", "ORIGINAL"),
        ["WO-PAT-PCT"] = new(["WO"], "PCT_INTL", "ORIGINAL"),
        ["WO-TM-IR"] = new(["WO"], "MADRID_IR", "ORIGINAL"),
        ["XX-DES-APP"] = new([], "NATIONAL", "ORIGINAL"),
        ["XX-DES-DIV"] = new(["AU", "CA", "CN", "DE", "FR", "GB", "KR"], "NATIONAL", "DIVISIONAL"),
        ["XX-DES-HD"] = new(["BX", "EM", "OA"], "HAGUE_DESIGNATION", "ORIGINAL"),
        ["XX-DES-REREG"] = new(["HK", "SG"], "NATIONAL", "RE_REGISTRATION"),
        ["XX-PAT-APP"] = new([], "NATIONAL", "ORIGINAL"),
        ["XX-PAT-DIV"] = new(["AU", "CA", "CN", "DE", "FR", "GB", "IN", "JP", "KR"], "NATIONAL", "DIVISIONAL"),
        ["XX-PAT-NP"] = new([], "PCT_NATIONAL_PHASE", "ORIGINAL"),
        ["XX-PAT-PROV"] = new(["AU", "IN"], "NATIONAL", "PROVISIONAL"),
        ["XX-PAT-REG"] = new(["AP", "EA", "OA"], "REGIONAL", "ORIGINAL"),
        ["XX-PAT-REGPCT"] = new(["AP", "EA", "OA"], "REGIONAL_PCT_PHASE", "ORIGINAL"),
        ["XX-PAT-VAL"] = new(["BA", "GE", "KH", "MA", "MD", "TN"], "VALIDATION", "ORIGINAL"),
        ["XX-SPC"] = new(["IS", "LI", "NO"], "NATIONAL", "ORIGINAL"),
        ["XX-TM-APP"] = new([], "NATIONAL", "ORIGINAL"),
        ["XX-TM-CONV"] = new([], "NATIONAL", "CONVERSION"),
        ["XX-TM-DIV"] = new(["AU", "CA", "CN", "DE", "FR", "GB", "IN", "JP", "KR"], "NATIONAL", "DIVISIONAL"),
        ["XX-TM-MD"] = new(["BX", "EM", "OA"], "MADRID_DESIGNATION", "ORIGINAL"),
        ["XX-TM-REREG"] = new(["HK", "SG"], "NATIONAL", "RE_REGISTRATION"),
        ["XX-TM-SERIES"] = new(["AU", "GB"], "NATIONAL", "ORIGINAL"),
        ["XX-TM-TRANS"] = new([], "NATIONAL", "TRANSFORMATION"),
        ["XX-UM-APP"] = new(["CN", "DE", "FR", "JP", "KR"], "NATIONAL", "ORIGINAL"),
        ["XX-UM-NP"] = new(["CN", "DE", "FR", "JP", "KR"], "PCT_NATIONAL_PHASE", "ORIGINAL"),
        ["XX-UM-REG"] = new(["AP", "OA"], "REGIONAL", "ORIGINAL"),
        ["XX-UM-REGPCT"] = new(["AP", "OA"], "REGIONAL_PCT_PHASE", "ORIGINAL"),
    };

    /// <summary>
    /// The codes whose right can have a parent or a source right (R4a-8): the IP reference rows (commit <see cref="ReferenceCommit"/>)
    /// with <c>sprk_parentrule</c> = required parent (24: divisionals, continuations, CIP, reissue, branch-off, unitary patent, national
    /// and regional phase, validation, Hague and Madrid designations, SPC) or a non-empty <c>sprk_requiredlinktypes</c> (7: Madrid basic
    /// mark, re-registration, conversion, transformation). On such a right the legacy "Filing Date" may hold the deemed date.
    /// </summary>
    public static IReadOnlySet<string> CodesWithParent { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "DE-UM-BRANCH", "EP-PAT-DIV", "EP-PAT-EPCT", "EP-PAT-UP", "US-DES-CON", "US-DES-DIV", "US-PAT-BYP", "US-PAT-CIP", "US-PAT-CON",
        "US-PAT-DIV", "US-PAT-NS", "US-PAT-RE", "US-TM-DIV", "XX-DES-DIV", "XX-DES-HD", "XX-PAT-DIV", "XX-PAT-NP", "XX-PAT-REGPCT",
        "XX-PAT-VAL", "XX-SPC", "XX-TM-DIV", "XX-TM-MD", "XX-UM-NP", "XX-UM-REGPCT",
        "GB-DES-REREG", "GB-TM-COMP", "WO-TM-IR", "XX-DES-REREG", "XX-TM-CONV", "XX-TM-REREG", "XX-TM-TRANS",
    };

    /// <summary>The IP-type segment of a filing-type code (<c>XX-PAT-DIV</c> is "PAT") for each legacy IP type.</summary>
    private static readonly Dictionary<string, string> TypeSegments = new(StringComparer.Ordinal)
    {
        ["PATENT"] = "PAT",
        ["UTILITY_MODEL"] = "UM",
        ["DESIGN"] = "DES",
        ["TRADEMARK"] = "TM",
        ["SPC"] = "SPC",
    };

    /// <summary>
    /// The filing types a right of these offices and IP types can have: the codes of the IP type listed for the office, plus the
    /// generic <c>XX-</c> codes (no office list), which apply at every national or regional office but not at WIPO (WO has its own
    /// codes only). Codes valid nowhere are left out. Empty when the reference list has none (an IP type it does not cover).
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, FilingTypeRef>> CodesAt(IEnumerable<string> offices, IEnumerable<string> ipTypes)
    {
        var officeList = offices.ToArray();
        var segments = ipTypes.Select(t => TypeSegments.GetValueOrDefault(t)).Where(s => s is not null).ToHashSet(StringComparer.Ordinal);
        return Codes
            .Where(p => !ValidNowhere.Contains(p.Key) && segments.Contains(p.Key.Split('-')[1]))
            .Where(p => officeList.Any(o => p.Value.Offices.Contains(o, StringComparer.Ordinal) || (p.Value.Offices.Count == 0 && o != "WO")))
            .ToArray();
    }

    /// <summary>The route codes of the PCT national and regional phase (contract 1.4.0: the only routes with a phase entry date).</summary>
    public static IReadOnlySet<string> PctPhaseRoutes { get; } = new HashSet<string>(StringComparer.Ordinal) { "PCT_NATIONAL_PHASE", "REGIONAL_PCT_PHASE" };

    /// <summary>
    /// The route codes on which a right is filed at the office itself (directly, regionally at a regional office, or EU-wide at
    /// EUIPO): its own filing date is the date it was filed there.
    /// </summary>
    public static IReadOnlySet<string> DirectFilingRoutes { get; } = new HashSet<string>(StringComparer.Ordinal) { "NATIONAL", "REGIONAL", "EU_WIDE" };

    /// <summary>
    /// True when a direct filing at one of the offices has the regional route (a trademark at BX, <c>BX-TM-APP</c>). The legacy procedure
    /// "national" meant such a filing too: it had no value of its own for a regional office.
    /// </summary>
    public static bool FilesOnRegionalRoute(IEnumerable<string> offices, IReadOnlyList<string> ipTypes) =>
        offices.SelectMany(o => ipTypes.Select(t => Original(o, t))).Any(c => c is not null && Codes[c].Route == "REGIONAL");

    /// <summary>Codes never mapped by migration: valid nowhere until IP seeds their offices (IP task 016 hand-off).</summary>
    public static IReadOnlySet<string> ValidNowhere { get; } = new HashSet<string>(StringComparer.Ordinal) { "XX-TM-REREG", "XX-DES-REREG" };

    /// <summary>Legacy subtype names (comparison keys) that are contentious proceedings or domain-name types: U-14.</summary>
    public static IReadOnlySet<string> U14Subtypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "reexam", "inter partes review", "interference", "opposition", "gtld", "cctld",
        "patent appeal", "patent opposition", "trademark appeal", "trademark opposition", "design appeal", "design opposition",
        "utility model appeal", "utility model opposition",
    };

    /// <summary>The reading of a legacy subtype name for one office and IP type.</summary>
    public static FilingTypeReading Subtype(string subtypeName, string office, string ipType)
    {
        var key = Text.Key(subtypeName);
        if (U14Subtypes.Contains(key))
        {
            return new FilingTypeReading(FilingTypeStatus.U14, null);
        }

        var code = key switch
        {
            "original" or "ordinary filing" => Original(office, ipType),
            "provisional" => Provisional(office, ipType),
            "national/regional phase" => NationalPhase(office, ipType),
            "divisional" => Divisional(office, ipType),
            "continuation" => office == "US" ? ipType switch { "PATENT" => "US-PAT-CON", "DESIGN" => "US-DES-CON", _ => null } : null,
            "continuation-in-part" => office == "US" && ipType == "PATENT" ? "US-PAT-CIP" : null,
            "reissue" => office == "US" && ipType == "PATENT" ? "US-PAT-RE" : null,
            "international design" => ipType == "DESIGN" ? InternationalDesign(office) : null,
            "madrid protocol" or "madrid agreement" => ipType == "TRADEMARK" ? Madrid(office) : null,
            "european community trademark" => ipType == "TRADEMARK" && office == "EM" ? "EM-TM-EUTM" : null,
            "spc/pte" => ipType == "SPC" ? Applicable("XX-SPC", office) : null,
            "unitary patent" => ipType == "PATENT" && office == "EP" ? "EP-PAT-UP" : null,
            _ => null,
        };

        return code is null ? new FilingTypeReading(FilingTypeStatus.Gap, null) : new FilingTypeReading(FilingTypeStatus.Mapped, code);
    }

    /// <summary>The filing types of a legacy "relationship to parent" value, for one office and IP type (empty when none fits).</summary>
    public static IReadOnlyList<string> Relationship(string relationshipKey, string office, string ipType) => relationshipKey switch
    {
        "national/regional phase" => Single(NationalPhase(office, ipType)),
        "divisional" => Single(Divisional(office, ipType)),
        "continuation-in-part" => Single(office == "US" && ipType == "PATENT" ? "US-PAT-CIP" : null),
        "continuation" => Single(office == "US" ? ipType switch { "PATENT" => "US-PAT-CON", "DESIGN" => "US-DES-CON", _ => null } : null),
        "international design" => Single(ipType == "DESIGN" ? InternationalDesign(office) : null),
        _ => [],
    };

    /// <summary>The Madrid filing types of an office (legacy "Procedure contains Madrid").</summary>
    public static string? Madrid(string office) => office == "WO" ? "WO-TM-IR" : Applicable("XX-TM-MD", office);

    /// <summary>The provisional filing type of an office and IP type (US; AU and IN since IP task 017), or null.</summary>
    public static string? Provisional(string office, string ipType) =>
        ipType != "PATENT" ? null : office == "US" ? "US-PAT-PROV" : Applicable("XX-PAT-PROV", office);

    /// <summary>The divisional filing type of an office and IP type, or null.</summary>
    public static string? Divisional(string office, string ipType) => ipType switch
    {
        "PATENT" => office switch { "US" => "US-PAT-DIV", "EP" => "EP-PAT-DIV", _ => Applicable("XX-PAT-DIV", office) },
        "DESIGN" => office == "US" ? "US-DES-DIV" : Applicable("XX-DES-DIV", office),
        "TRADEMARK" => office == "US" ? "US-TM-DIV" : Applicable("XX-TM-DIV", office),
        _ => null,
    };

    /// <summary>True when the code applies at the office: listed there, or a generic code no own code of the office displaces.</summary>
    public static bool AppliesAt(string code, string office) =>
        !ValidNowhere.Contains(code)
        && Codes.TryGetValue(code, out var row)
        && (row.Offices.Count == 0 || row.Offices.Contains(office, StringComparer.Ordinal));

    private static string? Original(string office, string ipType) => ipType switch
    {
        "PATENT" => office switch
        {
            "US" => "US-PAT-UTIL",
            "EP" => "EP-PAT-APP",
            "WO" => "WO-PAT-PCT",
            "AP" or "EA" or "OA" => "XX-PAT-REG",
            _ => "XX-PAT-APP",
        },
        "UTILITY_MODEL" => office is "AP" or "OA" ? Applicable("XX-UM-REG", office) : Applicable("XX-UM-APP", office),
        "DESIGN" => office switch
        {
            "US" => "US-DES-APP",
            "EM" => "EM-DES-RCD",
            "WO" => "WO-DES-IR",
            _ => "XX-DES-APP",
        },
        "TRADEMARK" => office switch
        {
            "US" => "US-TM-APP",
            "EM" => "EM-TM-EUTM",
            "BX" => "BX-TM-APP",
            "WO" => "WO-TM-IR",
            _ => "XX-TM-APP",
        },
        "SPC" => Applicable("XX-SPC", office),
        _ => null,
    };

    private static string? NationalPhase(string office, string ipType) => ipType switch
    {
        "PATENT" => office switch
        {
            "US" => "US-PAT-NS",
            "EP" => "EP-PAT-EPCT",
            "WO" => null,
            "AP" or "EA" or "OA" => "XX-PAT-REGPCT",
            _ => "XX-PAT-NP",
        },
        "UTILITY_MODEL" => office is "AP" or "OA" ? Applicable("XX-UM-REGPCT", office) : Applicable("XX-UM-NP", office),
        _ => null,
    };

    private static string? InternationalDesign(string office) => office == "WO" ? "WO-DES-IR" : Applicable("XX-DES-HD", office);

    private static string? Applicable(string code, string office) => AppliesAt(code, office) ? code : null;

    private static IReadOnlyList<string> Single(string? code) => code is null ? [] : [code];
}
