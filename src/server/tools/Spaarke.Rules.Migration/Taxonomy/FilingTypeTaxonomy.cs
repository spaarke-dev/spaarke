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

/// <summary>
/// Legacy subtypes and relationships to IP filing-type codes (task 203; IP task 016). The codes are the IP reference list
/// <c>scripts/seed-data/reference/sprk_ipfilingtype_ref.json</c> at IP commit ce84261759 (47 codes, hyphen style). An <c>XX-</c> code
/// with an office list applies at those offices only; one with no list applies at any office that has no own code. XX-TM-REREG and
/// XX-DES-REREG are never mapped (valid nowhere until IP seeds HK and SG). Trademark and design filing types have no subtype (IP owner
/// decision 2026-12-08), so a mapping never invents one: a subtype with no code is a gap.
/// </summary>
public static class FilingTypeTaxonomy
{
    /// <summary>The IP reference release the codes were read from.</summary>
    public const string ReferenceCommit = "ce84261759";

    /// <summary>The 47 filing-type codes with the offices each is restricted to (empty: any office).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Codes { get; } = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        ["BX-TM-APP"] = ["BX"],
        ["DE-UM-BRANCH"] = ["DE"],
        ["EM-DES-RCD"] = ["EM"],
        ["EM-TM-EUTM"] = ["EM"],
        ["EP-PAT-APP"] = ["EP"],
        ["EP-PAT-DIV"] = ["EP"],
        ["EP-PAT-EPCT"] = ["EP"],
        ["EP-PAT-UP"] = ["EP"],
        ["GB-DES-REREG"] = ["GB"],
        ["GB-TM-COMP"] = ["GB"],
        ["US-DES-APP"] = ["US"],
        ["US-DES-CON"] = ["US"],
        ["US-DES-DIV"] = ["US"],
        ["US-PAT-BYP"] = ["US"],
        ["US-PAT-CIP"] = ["US"],
        ["US-PAT-CON"] = ["US"],
        ["US-PAT-DIV"] = ["US"],
        ["US-PAT-NS"] = ["US"],
        ["US-PAT-PLANT"] = ["US"],
        ["US-PAT-PROV"] = ["US"],
        ["US-PAT-RE"] = ["US"],
        ["US-PAT-UTIL"] = ["US"],
        ["US-TM-APP"] = ["US"],
        ["US-TM-DIV"] = ["US"],
        ["WO-DES-IR"] = ["WO"],
        ["WO-PAT-PCT"] = ["WO"],
        ["WO-TM-IR"] = ["WO"],
        ["XX-DES-APP"] = [],
        ["XX-DES-DIV"] = ["AU", "CA", "CN", "DE", "FR", "GB", "KR"],
        ["XX-DES-HD"] = ["BX", "EM", "OA"],
        ["XX-DES-REREG"] = ["HK", "SG"],
        ["XX-PAT-APP"] = [],
        ["XX-PAT-DIV"] = ["AU", "CA", "CN", "DE", "FR", "GB", "IN", "JP", "KR"],
        ["XX-PAT-NP"] = [],
        ["XX-PAT-REG"] = ["AP", "EA", "OA"],
        ["XX-PAT-REGPCT"] = ["AP", "EA", "OA"],
        ["XX-PAT-VAL"] = ["BA", "GE", "KH", "MA", "MD", "TN"],
        ["XX-SPC"] = ["IS", "LI", "NO"],
        ["XX-TM-APP"] = [],
        ["XX-TM-CONV"] = [],
        ["XX-TM-DIV"] = ["AU", "CA", "CN", "DE", "FR", "GB", "IN", "JP", "KR"],
        ["XX-TM-MD"] = ["BX", "EM", "OA"],
        ["XX-TM-REREG"] = ["HK", "SG"],
        ["XX-TM-SERIES"] = ["AU", "GB"],
        ["XX-TM-TRANS"] = [],
        ["XX-UM-APP"] = ["CN", "DE", "FR", "JP", "KR"],
        ["XX-UM-NP"] = ["CN", "DE", "FR", "JP", "KR"],
    };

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
            "provisional" => ipType == "PATENT" && office == "US" ? "US-PAT-PROV" : null,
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
        && Codes.TryGetValue(code, out var offices)
        && (offices.Count == 0 || offices.Contains(office, StringComparer.Ordinal));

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
        "UTILITY_MODEL" => Applicable("XX-UM-APP", office),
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
        "UTILITY_MODEL" => Applicable("XX-UM-NP", office),
        _ => null,
    };

    private static string? InternationalDesign(string office) => office == "WO" ? "WO-DES-IR" : Applicable("XX-DES-HD", office);

    private static string? Applicable(string code, string office) => AppliesAt(code, office) ? code : null;

    private static IReadOnlyList<string> Single(string? code) => code is null ? [] : [code];
}
