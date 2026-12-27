namespace Spaarke.Rules.Migration.Taxonomy;

/// <summary>
/// The offices a PCT application can enter, with the time limit for the entry (task 203b). Sources, read on 26 December 2026: WIPO, PCT
/// contracting states (https://www.wipo.int/en/web/pct-system/pct-contracting-states) and time limits for entering the national or
/// regional phase (https://www.wipo.int/en/web/pct-system/texts/time_limits). An office that is not here has no national phase.
/// </summary>
public static class PctOffices
{
    /// <summary>
    /// The time limit for the entry under Article 22 PCT, in months from the priority date, without the extensions some offices give for a
    /// fee. TZ, UG and a few others give 31 months after a demand (Article 39): the shorter limit is used. No office has a limit over 34 months.
    /// </summary>
    public static IReadOnlyDictionary<string, int> EntryLimitMonths { get; } = new[]
    {
        (Months: 20, Offices: "LU"),
        (Months: 21, Offices: "TZ"),
        (Months: 30, Offices: "AE AG AO AT AZ BB BH BN BR BZ CA CH CL CN CU CV DJ DM DO EG ES GD GH GM GT HN IL IR IT JM JO JP KE KH KN KP KW LA LC LK LR LS LY " +
            "MG MU MW MX MY NG NI OA OM PA PE PH PL PT QA RO RS RW SA SD SG ST SV TH TJ TN TR TT UG US UY ZM ZW"),
        (Months: 31, Offices: "AL AM AP AU BG BW BY CO CR CZ DE DK DZ EA EC EE EP FI GB GE HR HU ID IN IQ IS KG KR KZ MA MD MK MN MZ NA NO NZ PG RU SC SE SK SL SY TM UA UZ VC VN WS ZA"),
        (Months: 34, Offices: "BA"),

        // Contracting states that have closed their national route, are reached through another office, or are in a treaty through another
        // state (LI, AW). A right recorded there keeps its drafts, held to the usual 30 months: no date would be worse.
        (Months: 30, Offices: "AW BE BF BJ CF CG CI CM CY FR GA GN GQ GR GW IE KM LI LT LV MC ME ML MR MT NE NL SI SM SN SZ TD TG"),

        // The Bahamas are bound since 19 August 2026 and not in the table of time limits yet: the 30 months of Article 22, the shortest a new member may have.
        (Months: 30, Offices: "BS"),
    }.SelectMany(g => g.Offices.Split(' ').Select(o => KeyValuePair.Create(o, g.Months))).ToDictionary(StringComparer.Ordinal);

    /// <summary>
    /// True when a right in the national or regional phase of a PCT application can exist at the office. Not at AR, BT, GC, LB, MO, NR, PY and
    /// TW (no contracting states), nor at HK: a Hong Kong patent rests on the Chinese, European or United Kingdom one.
    /// </summary>
    public static bool HasPhase(string office) => EntryLimitMonths.ContainsKey(office);
}
