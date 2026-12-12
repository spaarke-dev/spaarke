using System.Text;
using NodaTime;
using NodaTime.Text;

namespace Spaarke.Rules.Model;

// The small header objects of a rule document that other models also use (the catalog, signal-map and parameters schemas
// $ref the same $defs). Dates are NodaTime LocalDate: an office-local calendar date, no time, no zone (design 6.4).

/// <summary>
/// ISO text (yyyy-MM-dd, invariant) for the dates a model record prints. A record's generated ToString would format a LocalDate
/// with the thread culture; every record that holds a date writes its own PrintMembers with this instead (NFR-01).
/// </summary>
internal static class RuleDateText
{
    internal static string Iso(LocalDate? date) => date is { } value ? LocalDatePattern.Iso.Format(value) : "null";
}

/// <summary>The effective window of a rule version, matched against its governing date (design 7.1).</summary>
public sealed record RuleEffective
{
    public required LocalDate From { get; init; }

    /// <summary>The inclusive last day. Absent means open-ended.</summary>
    public LocalDate? To { get; init; }

    // Written by hand so the dates print in ISO form whatever the thread culture is.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("From = ").Append(RuleDateText.Iso(From)).Append(", To = ").Append(RuleDateText.Iso(To));
        return true;
    }
}

/// <summary>The date that selects the rule version (legacy review R11, FR-03).</summary>
public sealed record RuleGoverningDate
{
    public required RuleGoverningDateKind Kind { get; init; }

    /// <summary>The asset date fact. Present iff <see cref="Kind"/> is assetDate (validator rule).</summary>
    public string? Fact { get; init; }
}

/// <summary>The index keys of a rule (FR-13): offices (WIPO ST.3 codes, or ANY) and IP types.</summary>
public sealed record RuleScope
{
    public required IReadOnlyList<string> Offices { get; init; }

    public required IReadOnlyList<ContentIpType> IpTypes { get; init; }
}

/// <summary>One authority citation (design 7.2). Shared with the parameters schema.</summary>
public sealed record RuleSourceCitation
{
    /// <summary>Authority document code (35USC133, MPEP-710.02E, EPC-R126).</summary>
    public required string AuthorityCode { get; init; }

    public string? Edition { get; init; }

    public required ContentCitationPart Part { get; init; }

    /// <summary>The member key the passage supports, when it supports one member.</summary>
    public string? Member { get; init; }

    /// <summary>Passage locator, for example "35 U.S.C. 133".</summary>
    public required string Locator { get; init; }

    /// <summary>The verbatim passage. Publish checks it occurs literally in the stored source (design 7.2).</summary>
    public string? Quote { get; init; }

    public string? Url { get; init; }
}
