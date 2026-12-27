using System.Text.Json.Nodes;

namespace Spaarke.Rules.Migration.Taxonomy;

/// <summary>A milestone Action type: the Action the write path records when an asset date is set (R5, FR-04).</summary>
/// <param name="Code">The Action type code.</param>
/// <param name="Label">Display label.</param>
/// <param name="Fact">The asset date fact it records.</param>
public sealed record Milestone(string Code, string Label, string Fact);

/// <summary>
/// Legacy IPRight date fields to asset date facts and their milestone Action types (task 203). The fact names follow the IP fact
/// contract where the repository already uses them (<c>asset.dates.filing</c>, <c>grant</c>, <c>registration</c>,
/// <c>earliestPriority</c>, and since contract 1.4.0 <c>publication</c>, <c>allowance</c>, <c>nationalPhaseEntry</c>; the legacy local
/// filing date is one of filing or nationalPhaseEntry by the rule's routes, see <see cref="LocalFilingFact"/>). A legacy date
/// field with no fact here (maximum term, expiry, annuity base, renewal year, search report, and the divisional filing, regulatory
/// approval and order dates, which the IP owner dropped from the contract) is not translated.
/// </summary>
public static class FactTaxonomy
{
    public const string Filing = "asset.dates.filing";
    public const string Publication = "asset.dates.publication";
    public const string Grant = "asset.dates.grant";
    public const string Registration = "asset.dates.registration";
    public const string EarliestPriority = "asset.dates.earliestPriority";
    public const string Allowance = "asset.dates.allowance";
    public const string NationalPhaseEntry = "asset.dates.nationalPhaseEntry";
    public const string Expiry = "asset.dates.expiry";

    /// <summary>The not-converted reason of a rule dated from the legacy local filing date that no single asset fact expresses (R4a-1).</summary>
    public const string LocalFilingUndecided = "local filing date with no single asset fact";

    /// <summary>The "priority, else filing" legacy field: a firstNonEmpty reference.</summary>
    public const string PriorityElseFiling = "IPRight.Priority Else Filing Date";

    /// <summary>Facts in the IP contract (1.4.0); every other fact is a proposal (MG-04).</summary>
    public static IReadOnlySet<string> ContractFacts { get; } = new HashSet<string>(StringComparer.Ordinal) { Filing, Grant, Registration, EarliestPriority, Publication, Allowance, NationalPhaseEntry };

    /// <summary>The milestone Action type of each fact.</summary>
    public static IReadOnlyDictionary<string, Milestone> Milestones { get; } = new Dictionary<string, Milestone>(StringComparer.Ordinal)
    {
        [Filing] = new("ASSET.FILING.RECORDED", "Filing date recorded", Filing),
        [Publication] = new("ASSET.PUBLICATION.RECORDED", "Publication date recorded", Publication),
        [Grant] = new("ASSET.GRANT.RECORDED", "Grant date recorded", Grant),
        [Registration] = new("ASSET.REGISTRATION.RECORDED", "Registration date recorded", Registration),
        [EarliestPriority] = new("ASSET.PRIORITY.RECORDED", "Priority date recorded", EarliestPriority),
        [Allowance] = new("ASSET.ALLOWANCE.RECORDED", "Allowance date recorded", Allowance),
        [NationalPhaseEntry] = new("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", "National or regional phase entry date recorded", NationalPhaseEntry),
    };

    /// <summary>The legacy "local" (national) filing date fields: their fact depends on the routes the rule is limited to (R4a-1).</summary>
    public static IReadOnlySet<string> LocalFilingFields { get; } = new HashSet<string>(StringComparer.Ordinal) { "IPRight.Local Filing Date", "IPRight.National Filing Date" };

    /// <summary>
    /// The legacy "Filing Date" field (R4a-8): the right's own filing date, or the deemed date on a right with a parent. On a right in the
    /// national or regional phase of a PCT application it was the international filing date, and so is <c>asset.dates.filing</c> (owner,
    /// 2026-12-26; task 203b).
    /// </summary>
    public const string LegacyFilingDate = "IPRight.Filing Date";

    /// <summary>
    /// True for a legacy field that reads the legacy "Filing Date": that field, and "Priority Else Filing Date", whose fallback is the
    /// filing date when no priority date is set (R4a-8).
    /// </summary>
    public static bool ReadsLegacyFilingDate(string? field) => field is LegacyFilingDate or PriorityElseFiling;

    /// <summary>
    /// True when a right the rule can apply to may have a parent or source right (R4a-8), so that the legacy "Filing Date" may be its
    /// deemed date. The filing types of the rule's offices and IP types (<see cref="FilingTypeTaxonomy.CodesAt"/>) are narrowed by the
    /// rule's "in" tests on the filing-type code, route and kind (as for <see cref="LocalFilingFact"/>); the answer is yes when any
    /// remaining type is in <see cref="FilingTypeTaxonomy.CodesWithParent"/>. Fail safe: also yes for a test on the parent's office
    /// (the right has a parent), and when no filing type remains (nothing known to rule a parent out).
    /// </summary>
    public static bool CanHaveParent(IEnumerable<JsonObject> tests, IReadOnlyList<string> offices, IReadOnlyList<string> ipTypes)
    {
        var all = tests.ToArray();
        if (all.Any(t => t["test"]?.GetValue<string>() == "in" && t["attr"]?.GetValue<string>() == ConditionTranslator.ParentOffice))
        {
            return true;
        }

        var admitted = Narrow(FilingTypeTaxonomy.CodesAt(offices, ipTypes), all, out _);
        return admitted.Count == 0 || admitted.Any(p => FilingTypeTaxonomy.CodesWithParent.Contains(p.Key));
    }

    /// <summary>The filing types a right this rule matches can have; <paramref name="limited"/> is true when a test on them exists.</summary>
    public static IReadOnlyList<string> Admitted(IEnumerable<JsonObject> tests, IReadOnlyList<string> offices, IReadOnlyList<string> ipTypes, out bool limited) =>
        Narrow(FilingTypeTaxonomy.CodesAt(offices, ipTypes), tests, out limited).Select(p => p.Key).ToArray();

    /// <summary>True when a "not in" test on the filing-type code, its route or its kind shuts the filing type out.</summary>
    public static bool ShutsOut(IEnumerable<JsonObject> tests, string filingTypeCode)
    {
        var type = FilingTypeTaxonomy.Codes[filingTypeCode];
        return tests.Where(t => t["test"]?.GetValue<string>() == "notIn").Any(t => (t["attr"]?.GetValue<string>() switch
        {
            ConditionTranslator.FilingTypeCode => filingTypeCode,
            ConditionTranslator.RouteCode => type.Route,
            ConditionTranslator.FilingKindCode => type.Kind,
            _ => null,
        }) is { } value && (t["values"] as JsonArray ?? []).Any(v => v!.GetValue<string>() == value));
    }

    /// <summary>True when a test asks for a parent at the International Bureau (<c>WO</c>) only: a PCT application.</summary>
    public static bool AsksForPctParent(IEnumerable<JsonObject> tests) => tests.Any(t =>
        t["attr"]?.GetValue<string>() == ConditionTranslator.ParentOffice
        && t["test"]?.GetValue<string>() == "in"
        && (t["values"] as JsonArray ?? []).All(v => v!.GetValue<string>() == "WO"));

    /// <summary>The filing types left by the "in" tests on code, route and kind; <paramref name="limited"/> is true when any such test exists.</summary>
    private static IReadOnlyList<KeyValuePair<string, FilingTypeRef>> Narrow(IReadOnlyList<KeyValuePair<string, FilingTypeRef>> admitted, IEnumerable<JsonObject> tests, out bool limited)
    {
        limited = false;
        foreach (var test in tests.Where(t => t["test"]?.GetValue<string>() == "in"))
        {
            var values = (test["values"] as JsonArray ?? []).Select(v => v!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            Func<KeyValuePair<string, FilingTypeRef>, bool>? keep = test["attr"]?.GetValue<string>() switch
            {
                ConditionTranslator.FilingTypeCode => p => values.Contains(p.Key),
                ConditionTranslator.RouteCode => p => values.Contains(p.Value.Route),
                ConditionTranslator.FilingKindCode => p => values.Contains(p.Value.Kind),
                _ => null,
            };
            if (keep is null)
            {
                continue;
            }

            limited = true;
            admitted = admitted.Where(keep).ToArray();
        }

        return admitted;
    }

    public static bool IsLocalFiling(string? field) => field is not null && LocalFilingFields.Contains(field);

    /// <summary>
    /// The asset date fact of a legacy IPRight date field, or null. "Issue Date" is the grant for patents, designs, utility models
    /// and SPCs and the registration for trademarks; a rule over both has no single fact (null). The local filing date is
    /// <paramref name="localFiling"/>, the rule's reading from <see cref="LocalFilingFact"/> (null: no single fact).
    /// </summary>
    public static string? FactOf(string field, IReadOnlyList<string> ipTypes, string? localFiling) => field switch
    {
        "IPRight.Filing Date" => Filing,
        "IPRight.Publication Date" or "IPRight.TM Publication Date" => Publication,
        "IPRight.Issue Date" => ipTypes.All(t => t == "TRADEMARK") ? Registration : ipTypes.Contains("TRADEMARK") ? null : Grant,
        "IPRight.Local Registration Date" => Registration,
        "IPRight.Priority Date" => EarliestPriority,
        "IPRight.Allowance Date" or "IPRight.Notice of Allowance Date" => Allowance,
        "IPRight.Local Filing Date" or "IPRight.National Filing Date" => localFiling,
        PriorityElseFiling => Filing,
        _ => null,
    };

    /// <summary>
    /// The anchor step for a legacy base field: the Action base date, an asset date, or "priority, else filing". Null when the field
    /// is not a date this migration can anchor on (including a local filing date with no single fact).
    /// </summary>
    public static JsonObject? Anchor(string? baseField, IReadOnlyList<string> ipTypes, string? localFiling)
    {
        switch (baseField)
        {
            case "Action.Action Date" or "Action.Base Date" or "Task/Action.Base Date":
                return new JsonObject { ["op"] = "anchor", ["kind"] = "actionBaseDate" };
            case PriorityElseFiling:
                return new JsonObject { ["op"] = "anchor", ["kind"] = "firstNonEmpty", ["fact"] = EarliestPriority, ["orElse"] = Filing };
        }

        return baseField is not null && FactOf(baseField, ipTypes, localFiling) is { } fact
            ? new JsonObject { ["op"] = "anchor", ["kind"] = "assetDate", ["fact"] = fact }
            : null;
    }

    /// <summary>
    /// The asset fact the legacy local filing date means for a rule with these match tests (R4a-1). Legacy "Local Filing Date" is the
    /// date the right was filed at the office: for a PCT national or regional phase right that is the phase entry date, for a right
    /// filed directly at the office (national or regional route, or EU-wide) its own filing date. The filing types the rule's "in"
    /// tests on the filing-type code, route or kind admit (IP reference list) decide it: only PCT phase routes →
    /// <see cref="NationalPhaseEntry"/>; only direct-filing routes → <see cref="Filing"/>. No such test, or a mix, or a route of
    /// neither group (international registrations, designations, validations): null, and the rule is not converted.
    /// </summary>
    public static string? LocalFilingFact(IEnumerable<JsonObject> tests)
    {
        var admitted = Narrow(FilingTypeTaxonomy.Codes.ToArray(), tests, out var limited);
        var routes = admitted.Select(p => p.Value.Route).ToHashSet(StringComparer.Ordinal);
        if (!limited || routes.Count == 0)
        {
            return null;
        }

        return routes.All(FilingTypeTaxonomy.PctPhaseRoutes.Contains) ? NationalPhaseEntry
            : routes.All(FilingTypeTaxonomy.DirectFilingRoutes.Contains) ? Filing
            : null;
    }
}
