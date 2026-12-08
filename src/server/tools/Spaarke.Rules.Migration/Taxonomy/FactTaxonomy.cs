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
/// <c>earliestPriority</c>); the others (<c>publication</c>, <c>allowance</c>, <c>nationalFiling</c>, <c>divisionalFiling</c>,
/// <c>regulatoryApproval</c>, <c>order</c>) are proposals listed for the IP contract owner (gap MG-04). A legacy date field with no
/// fact here (maximum term, expiry, annuity base, renewal year, search report) is not translated.
/// </summary>
public static class FactTaxonomy
{
    public const string Filing = "asset.dates.filing";
    public const string Publication = "asset.dates.publication";
    public const string Grant = "asset.dates.grant";
    public const string Registration = "asset.dates.registration";
    public const string EarliestPriority = "asset.dates.earliestPriority";
    public const string Allowance = "asset.dates.allowance";
    public const string NationalFiling = "asset.dates.nationalFiling";
    public const string DivisionalFiling = "asset.dates.divisionalFiling";
    public const string RegulatoryApproval = "asset.dates.regulatoryApproval";
    public const string Order = "asset.dates.order";

    /// <summary>The "priority, else filing" legacy field: a firstNonEmpty reference.</summary>
    public const string PriorityElseFiling = "IPRight.Priority Else Filing Date";

    /// <summary>Facts the repository already uses (the IP contract names); every other fact is a proposal (MG-04).</summary>
    public static IReadOnlySet<string> ContractFacts { get; } = new HashSet<string>(StringComparer.Ordinal) { Filing, Grant, Registration, EarliestPriority };

    /// <summary>The milestone Action type of each fact.</summary>
    public static IReadOnlyDictionary<string, Milestone> Milestones { get; } = new Dictionary<string, Milestone>(StringComparer.Ordinal)
    {
        [Filing] = new("ASSET.FILING.RECORDED", "Filing date recorded", Filing),
        [Publication] = new("ASSET.PUBLICATION.RECORDED", "Publication date recorded", Publication),
        [Grant] = new("ASSET.GRANT.RECORDED", "Grant date recorded", Grant),
        [Registration] = new("ASSET.REGISTRATION.RECORDED", "Registration date recorded", Registration),
        [EarliestPriority] = new("ASSET.PRIORITY.RECORDED", "Priority date recorded", EarliestPriority),
        [Allowance] = new("ASSET.ALLOWANCE.RECORDED", "Allowance date recorded", Allowance),
        [NationalFiling] = new("ASSET.NATIONAL_FILING.RECORDED", "National or regional filing date recorded", NationalFiling),
        [DivisionalFiling] = new("ASSET.DIVISIONAL_FILING.RECORDED", "Divisional filing date recorded", DivisionalFiling),
        [RegulatoryApproval] = new("ASSET.REGULATORY_APPROVAL.RECORDED", "Regulatory approval date recorded", RegulatoryApproval),
        [Order] = new("ASSET.ORDER.RECORDED", "Order date recorded", Order),
    };

    /// <summary>
    /// The asset date fact of a legacy IPRight date field, or null. "Issue Date" is the grant for patents, designs, utility models
    /// and SPCs and the registration for trademarks; a rule over both has no single fact (null).
    /// </summary>
    public static string? FactOf(string field, IReadOnlyList<string> ipTypes) => field switch
    {
        "IPRight.Filing Date" => Filing,
        "IPRight.Publication Date" or "IPRight.TM Publication Date" => Publication,
        "IPRight.Issue Date" => ipTypes.All(t => t == "TRADEMARK") ? Registration : ipTypes.Contains("TRADEMARK") ? null : Grant,
        "IPRight.Local Registration Date" => Registration,
        "IPRight.Priority Date" => EarliestPriority,
        "IPRight.Allowance Date" or "IPRight.Notice of Allowance Date" => Allowance,
        "IPRight.Local Filing Date" or "IPRight.National Filing Date" => NationalFiling,
        "IPRight.Divisional Filing Date" => DivisionalFiling,
        "IPRight.Regulatory Approval Date" => RegulatoryApproval,
        "IPRight.Order Date" => Order,
        PriorityElseFiling => Filing,
        _ => null,
    };

    /// <summary>
    /// The anchor step for a legacy base field: the Action base date, an asset date, or "priority, else filing". Null when the field
    /// is not a date this migration can anchor on.
    /// </summary>
    public static JsonObject? Anchor(string? baseField, IReadOnlyList<string> ipTypes)
    {
        switch (baseField)
        {
            case "Action.Action Date" or "Action.Base Date" or "Task/Action.Base Date":
                return new JsonObject { ["op"] = "anchor", ["kind"] = "actionBaseDate" };
            case PriorityElseFiling:
                return new JsonObject { ["op"] = "anchor", ["kind"] = "firstNonEmpty", ["fact"] = EarliestPriority, ["orElse"] = Filing };
        }

        return baseField is not null && FactOf(baseField, ipTypes) is { } fact
            ? new JsonObject { ["op"] = "anchor", ["kind"] = "assetDate", ["fact"] = fact }
            : null;
    }
}
