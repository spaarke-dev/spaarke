namespace Spaarke.Rules.Migration.Taxonomy;

/// <summary>
/// Which date a legacy rule means on a right in the national or regional phase of a PCT application (task 203b). By the owner's rule
/// (2026-12-26) <c>asset.dates.filing</c> of such a right is the international filing date, as the legacy "Filing Date" was, and
/// <c>asset.dates.nationalPhaseEntry</c> is the day of entry, as the legacy "Local Filing Date" was. So the legacy base field decides,
/// except for the rules listed here, where the law of the office (WIPO PCT Applicant's Guide, national chapters) or another legacy rule
/// says otherwise. The class of every rule that matches a phase right is in
/// <c>content/docketing/migration/phase-date-classes.json</c>; a test compares the two with the committed drafts.
/// </summary>
public static class PhaseDateTaxonomy
{
    /// <summary>The rule-key suffix of the draft for PCT phase rights when one legacy rule becomes two drafts.</summary>
    public const string PhaseKeySuffix = "-PCT";

    /// <summary>The start of the rule-key suffix of a draft for the offices with one time limit for the entry (<c>-T30</c>), when one legacy rule becomes a draft per limit.</summary>
    public const string LimitKeySuffix = "-T";

    /// <summary>
    /// Legacy rules dated from "Filing Date" whose period counts from the day of entry on a phase right: the phase part gets its own
    /// draft, dated from <c>asset.dates.nationalPhaseEntry</c>; the part for direct filings, if any, is unchanged. This makes a date later, so
    /// a rule is listed only when the source is clear, or when the earlier date lies before the entry; any other stays on the earlier date
    /// until a patent attorney has confirmed the later one (rule 3384, KG and MD).
    /// </summary>
    public static IReadOnlyDictionary<long, string> CountsFromEntry { get; } = new SortedDictionary<long, string>
    {
        [3644] = "AO: conversion to a utility model is requested within 60 days from the entry into the national phase (PCT Applicant's Guide, AO); see NotAfterDate for the other source.",
    };

    /// <summary>
    /// Legacy rules whose dates on a phase right may lie after the time limit for the entry at the office
    /// (<see cref="PctOffices.EntryLimitMonths"/>), without a source in force that says so. Until a patent attorney has answered, the draft
    /// gives the earlier of the two, whatever the day of entry. <see cref="PeriodInChapter"/> names the offices whose law gives the period.
    /// </summary>
    public static IReadOnlySet<long> NotAfterEntryLimit { get; } = new SortedSet<long>
    {
        1888, 3344, // The inventor is named within the time limit of Article 22 or 39(1) PCT (RO, BR).
        2881, 2883, 2884, 2887, 2888, 2889, 2890, 2954, 3956, 3957, // A translation some months from the entry.
        2506, 2891, 2892, 2893, 2951, 2953, 2956, // A translation some months from the priority date.
        2900, 2902, 2903, 3099, // The entry itself.
        1826, 1829, 3415, // OA: publication fee, translation of the priority document; LA: examination.
    };

    /// <summary>
    /// The offices whose national chapter of the WIPO PCT Applicant's Guide, in force on 26 December 2026, gives the period of a rule in
    /// <see cref="NotAfterEntryLimit"/>: the legacy date stays. A period from the end of the time limit is never shorter than the same
    /// period from the entry, so counting from the entry is on the safe side.
    /// </summary>
    public static IReadOnlyDictionary<(long Rule, string Office), string> PeriodInChapter { get; } = new Dictionary<(long, string), string>
    {
        [(2881, "LU")] = "One month from the end of the time limit (24 April 2026).",
        [(2883, "BY")] = "Two months from the end of the time limit (15 May 2026).",
        [(2883, "EA")] = "Two months from the end of the time limit, or from the request for an early entry (1 November 2026).",
        [(2883, "GE")] = "Two months from the request for the entry (7 May 2026).",
        [(2883, "IT")] = "Two months from the entry (1 January 2026).",
        [(2883, "JP")] = "Two months from the entry papers, when these are filed in the last two months of the time limit (1 November 2026).",
        [(2883, "KZ")] = "Two months from the end of the time limit (1 October 2026).",
        [(2883, "MX")] = "Two months from the end of the time limit, when the fee is paid (17 December 2026).",
        [(2883, "TR")] = "Two months from the entry (10 April 2026).",
        [(2884, "MD")] = "Three months from the end of the time limit (1 June 2026).",
        [(2887, "QA")] = "Six months from the end of the time limit (26 June 2026).",
        [(2890, "LA")] = "90 days from the entry (1 April 2025).",
        [(2892, "DK")] = "Two months from the end of the time limit; national fee within the limit, late fee within the two months (DK.03, 26 March 2026).",
        [(2892, "EE")] = "Two months from the end of the time limit; national fee within the limit, late fee within the two months (EE.01, 1 January 2026).",
        [(2892, "FI")] = "Two months from the end of the time limit; national fee and late fee within the limit (FI.03, 1 December 2026).",
        [(2892, "NO")] = "Two months from the end of the time limit; late fee within 30 days of an invitation (NO.03, 1 August 2026).",
        [(2892, "SE")] = "Two months from the end of the time limit; national fee within the limit, late fee within the two months (SE.03, 1 December 2026).",
        [(2954, "NZ")] = "Three months from the start of the national phase, two more on request (1 January 2026).",
    };

    /// <summary>
    /// The offices whose chapter counts the period of a rule from the priority date where the legacy rule has the filing date, in months: the
    /// chapter's date is the earlier one, so the drafts of that office are held to it, for phase rights and for direct filings.
    /// </summary>
    public static IReadOnlyDictionary<(long Rule, string Office), int> NotAfterPriority { get; } = new Dictionary<(long, string), int>
    {
        [(1812, "AP")] = 36, // Examination within three years from the international filing date or the priority date, whichever is earlier (AP.03, 27 February 2026).
    };

    /// <summary>A second date a phase right's Tasks may not pass: so much after <paramref name="Fact"/> for the due date and the final date.</summary>
    public sealed record SecondReading(string Fact, char Unit, int Due, int Final);

    /// <summary>Legacy rules held to a second date that is not the time limit for the entry.</summary>
    public static IReadOnlyDictionary<long, SecondReading> NotAfterDate { get; } = new SortedDictionary<long, SecondReading>
    {
        // EA, translation: 33 months (35 for a fee) from the priority date, but two (four) months from the request for an early entry.
        [2955] = new(FactTaxonomy.NationalPhaseEntry, 'M', 2, 4),

        // AO, conversion: the chapter counts the 60 days from the entry, the legacy source from the international filing date.
        [3644] = new(FactTaxonomy.Filing, 'D', 60, 60),
    };

    /// <summary>
    /// Legacy rules whose period on a phase right normally ends before the entry, and for which no source in force gives a later date: the
    /// draft keeps the legacy date, but never a day before the entry. The PCT Applicant's Guide, OA, of 3 July 2026 asks for the
    /// assignment of the priority right without a period; the six months from the entry of the version of 20 March 2025 are gone.
    /// </summary>
    public static IReadOnlySet<long> NotBeforeEntry { get; } = new SortedSet<long> { 1824, 2742 };

    /// <summary>
    /// Legacy rules on an application at the International Bureau for offices with a time limit that no office has
    /// (<see cref="PctOffices.EntryLimitMonths"/>): the date is held to the usual limit, in months from the priority date. The other rules of
    /// this kind (157, 159, 160, 4021: 20, 30, 31 and 21 months) have offices.
    /// </summary>
    public static IReadOnlyDictionary<long, int> NoOfficeHasLimit { get; } = new SortedDictionary<long, int>
    {
        [1482] = 30, // 42 months: the longest limit in WIPO's table is 34 (BA).
    };

    /// <summary>
    /// Legacy rules that give a fixed period to a reply whose period the office sets in its notice. Schema v1 has no way to read a period
    /// from an Action (statedPeriod is reserved), so the draft gives no reply date: a check on the day of the notice, with this label.
    /// </summary>
    public static IReadOnlyDictionary<long, string> PeriodInNotice { get; } = new SortedDictionary<long, string>
    {
        // PCT Rule 49ter.1(d) and 49ter.2(e): a reasonable time limit, set by the office. The legacy rule has 32 months from the priority date.
        [3606] = "Check the Notice and Docket the Period It Sets (Observations under Rule 49ter PCT)",
    };

    /// <summary>The months of a tier whose legacy period is wrong, corrected, by the tier's legacy rule id.</summary>
    public static IReadOnlyDictionary<long, long> CorrectedTierMonths { get; } = new SortedDictionary<long, long>
    {
        [172] = 3, // US: the one-month extension of a two-month period ends at three months; the legacy rule had four, the date of the second.
        [1077] = 4, // TW: two months and the two-month extension end at four months, the final date; the legacy rule had five.
    };

    /// <summary>The Task of a final date that is not the head's Task again, by the head's legacy rule id: the label of that Task.</summary>
    public static IReadOnlyDictionary<long, string> FinalDateLabels { get; } = new SortedDictionary<long, string>
    {
        [1464] = "File Response to Examiners Report (Final Due Date)", // AU: the 12-month date is not the 6-month reminder; legacy rule 1471 names it.
    };

    /// <summary>Legacy Task labels that name another period than the rule computes, corrected. The date is the rule's own.</summary>
    public static IReadOnlyDictionary<long, string> CorrectedLabels { get; } = new SortedDictionary<long, string>
    {
        [3044] = "File Office Action Response - 3 Mo. Due Date", // The Action is the three-month one and the period is three months; the label said four.
    };

    /// <summary>A fee due within the time limit for the entry.</summary>
    /// <param name="KeySuffix">The rule-key suffix of its draft.</param>
    /// <param name="Label">The Task label, or null for the legacy rule's own.</param>
    public sealed record EntryFee(string KeySuffix, string? Label);

    /// <summary>
    /// Fees a phase right owes within the time limit for the entry, by the legacy rule that dates them for a direct filing and leaves phase
    /// rights out (<see cref="NotForPhaseRights"/>). Each gets a draft of its own that starts on the entry. PCT Applicant's Guide, EP,
    /// valid from 1 December 2026: filing fee EP.05, designation fee EP.06, claims fees EP.08, search fee (when a supplementary search is made)
    /// within the 31 months. The designation fee is due later when six months from the publication of the international search report end
    /// later; no asset fact has that publication, so the draft keeps the earlier date and the class list has the doubt.
    /// </summary>
    public static IReadOnlyDictionary<long, IReadOnlyList<EntryFee>> DueWithEntry { get; } = new SortedDictionary<long, IReadOnlyList<EntryFee>>
    {
        [1805] = [new(PhaseKeySuffix, null)],
        [1807] = [new(PhaseKeySuffix, null), new(PhaseKeySuffix + "-DES", "Confirm Payment of Designation Fee")],
    };

    /// <summary>Legacy rules that never applied to a phase right, although their subtype list names the phase: the phase filing types are left out.</summary>
    public static IReadOnlyDictionary<long, string> NotForPhaseRights { get; } = new SortedDictionary<long, string>
    {
        [1805] = "EP: the legacy rule excludes a parent PCT application; the Euro-PCT claims fees are due with the entry (Rule 162 EPC), see DueWithEntry.",
        [1807] = "EP: the legacy rule excludes a parent PCT application; the Euro-PCT filing and search fees are due with the entry (Rule 159 EPC), see DueWithEntry.",
        [3345] = "BR: the legacy rule is for filings that claim priority; legacy rule 3344 sets the date of a phase right.",
    };

    /// <summary>True for a filing type in the national or regional phase of a PCT application.</summary>
    public static bool IsPhase(string filingTypeCode) =>
        FilingTypeTaxonomy.Codes.TryGetValue(filingTypeCode, out var type) && FilingTypeTaxonomy.PctPhaseRoutes.Contains(type.Route);
}
