using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Emit;

/// <summary>What happened to one legacy rule in the full migration. Ids, codes and reasons only; never legacy free text.</summary>
/// <param name="RuleId">The legacy rule id.</param>
/// <param name="Kind">The classifier's rule kind.</param>
/// <param name="Disposition">One of <see cref="Dispositions"/>.</param>
/// <param name="Detail">The draft path, or the reason it was not converted.</param>
/// <param name="Offices">The rule's ST.3 offices.</param>
/// <param name="U14">True when the rule falls under scope decision U-14.</param>
public sealed record LedgerEntry(long RuleId, string Kind, string Disposition, string Detail, IReadOnlyList<string> Offices, bool U14);

/// <summary>The dispositions of <see cref="LedgerEntry"/>.</summary>
public static class Dispositions
{
    public const string Inactive = "inactive";
    public const string Spike = "spike";
    public const string Rule = "rule";
    public const string Tier = "tier";
    public const string Closing = "closing";
    public const string Recurrence = "recurrence";
    public const string Signal = "signal";
    public const string ActionType = "action-type";
    public const string Deferred = "deferred";
    public const string U14Listed = "u14-listed";
    public const string NotConverted = "not-converted";

    /// <summary>The dispositions that mean the rule's content is in a draft (release tree or spike).</summary>
    public static IReadOnlySet<string> Converted { get; } = new HashSet<string>(StringComparer.Ordinal) { Spike, Rule, Tier, Closing, Recurrence, Signal, ActionType };
}

/// <summary>One member of a migrated block before rendering.</summary>
internal sealed class FamilyMember
{
    public required string Key { get; init; }

    public required string TaskCode { get; init; }

    public required string LabelKey { get; init; }

    public required string Class { get; init; }

    public required JsonObject Activation { get; init; }

    public required JsonObject Anchor { get; init; }

    public required Offset Offset { get; init; }

    /// <summary>A step between the period and the roll that bounds the date (task 203b), or null.</summary>
    public JsonObject? Bound { get; init; }

    public bool Terminal { get; set; }

    public string? FinalDue { get; set; }

    /// <summary>The formula as text, for spotting a tier that repeats a member.</summary>
    public string FormulaKey => Anchor.ToJsonString() + "|" + Offset.Unit + Offset.Amount + Bound?.ToJsonString();
}

/// <summary>One migrated DeadlineFamily before rendering: a head rule, its members, its closings and every rule merged into it.</summary>
internal sealed class Family
{
    public required string RuleKey { get; init; }

    public required string Folder { get; init; }

    public required string Area { get; init; }

    public required bool Deferred { get; init; }

    public required NormalisedRule Head { get; init; }

    public required IReadOnlyList<string> Offices { get; init; }

    public required IReadOnlyList<string> IpTypes { get; init; }

    public required string Trigger { get; init; }

    public required JsonObject GoverningDate { get; init; }

    public required IReadOnlyList<JsonObject> Tests { get; init; }

    public string? EffectiveFrom { get; init; }

    public string? EffectiveTo { get; init; }

    public string? Calendar { get; init; }

    public required string Title { get; init; }

    public List<FamilyMember> Members { get; } = [];

    public List<(string Code, string Outcome)> Closings { get; } = [];

    public SortedSet<long> From { get; } = [];

    public SortedSet<string> Gaps { get; } = new(StringComparer.Ordinal);

    public bool LowConfidence { get; set; }

    /// <summary>The terminal bar member that is not the head, or null.</summary>
    public string? BarKey { get; set; }

    public string Path => (Deferred ? "_deferred/" : "rules/") + Folder + "/" + Area + "/" + RuleKey + ".json";

    public FamilyMember? MemberWithLabel(string labelKey) => Members.FirstOrDefault(m => m.LabelKey == labelKey);
}

/// <summary>One signal-map entry before merging and rendering.</summary>
internal sealed record SignalDraft(
    string Office,
    string Area,
    string Source,
    bool Title,
    string MatchMode,
    string Value,
    string ActionCode,
    IReadOnlyList<string> IpTypes,
    long RuleId,
    bool Deferred);
