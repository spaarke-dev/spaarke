using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Content;

/// <summary>
/// The dates of the members of every committed rule are in order: no member falls after the final date of its rule, and no two
/// extensions of different length counted from the same start end on the same date. The legacy tiers that broke this are corrected in
/// the converter (<c>PhaseDateTaxonomy.CorrectedTierMonths</c>). The controls prove that the check fires.
/// </summary>
public sealed partial class MemberDateOrderTests
{
    /// <summary>
    /// A period as an amount of one unit, months or days, so that two members can be compared. Null when the formula has no period or
    /// mixes the two.
    /// </summary>
    private static (char Unit, int Amount)? Period(JsonArray formula)
    {
        int months = 0, days = 0;
        foreach (var step in formula.Select(s => s!.AsObject()))
        {
            var sign = step["op"]!.GetValue<string>() switch { "plus" => 1, "minus" => -1, _ => 0 };
            if (sign == 0 || step["period"] is not { } period)
            {
                continue;
            }

            var parts = IsoPeriod().Match(period.GetValue<string>());
            int Part(int group) => parts.Groups[group].Success ? int.Parse(parts.Groups[group].Value, CultureInfo.InvariantCulture) : 0;
            months += sign * ((12 * Part(1)) + Part(2));
            days += sign * ((7 * Part(3)) + Part(4));
        }

        return (months, days) switch
        {
            (not 0, 0) => ('M', months),
            (0, not 0) => ('D', days),
            _ => null,
        };
    }

    private static List<string> Findings(IEnumerable<KeyValuePair<string, JsonObject>> rules)
    {
        var findings = new List<string>();
        foreach (var (path, rule) in rules)
        {
            var members = (rule["members"] as JsonArray ?? [])
                .Select(m => m!.AsObject())
                .Where(m => m["formula"] is JsonArray)
                .Select(m => (
                    Key: m["key"]!.GetValue<string>(),
                    TaskType: m["taskType"]!.GetValue<string>(),
                    Terminal: m["terminal"]?.GetValue<bool>() == true,
                    Anchor: m["formula"]![0]!.ToJsonString(),
                    Period: Period(m["formula"]!.AsArray())))
                .Where(m => m.Period is not null)
                .ToArray();

            foreach (var member in members.Where(m => !m.Terminal))
            {
                var finals = members.Where(f => f.Terminal && f.Anchor == member.Anchor && f.Period!.Value.Unit == member.Period!.Value.Unit).ToArray();
                if (finals.Length > 0 && member.Period!.Value.Amount > finals.Max(f => f.Period!.Value.Amount))
                {
                    findings.Add($"{path}: member {member.Key} is later than the final date");
                }
            }

            // A second series of extensions (SECOND_1_MO_EXT) starts where the first one ends, so its number does not count from the
            // start: the second one-month extension of a period rightly ends where the two-month extension does.
            var sameDate = members
                .Select(m => (m.Key, m.Anchor, m.Period, Extension: Extension().Match(m.TaskType), Second: m.TaskType.Contains("SECOND_1_MO_EXT", StringComparison.Ordinal)))
                .Where(m => m.Extension.Success && !m.Second)
                .GroupBy(m => (m.Anchor, m.Period))
                .Where(g => g.Select(m => m.Extension.Groups[1].Value).Distinct(StringComparer.Ordinal).Count() > 1);
            findings.AddRange(sameDate.Select(g => $"{path}: extensions of different length on one date: {string.Join(", ", g.Select(m => m.Key))}"));
        }

        return findings;
    }

    [Fact(DisplayName = "Repository: no member of a committed rule is later than its final date, and extensions of different length have different dates")]
    public void EveryCommittedRule_HasItsMembersInOrder()
    {
        PhaseDateClassesTests.Committed.Value.Rules.Should().HaveCountGreaterThan(1400, "the drafts are read");
        Findings(PhaseDateClassesTests.Committed.Value.Rules).Should().BeEmpty();
    }

    [Fact(DisplayName = "Control: an extension with the period of the next one is found")]
    public void AnExtensionWithThePeriodOfTheNextOne_IsFound()
    {
        var wrong = PhaseDateClassesTests.With("US-PAT-L171", rule => rule["members"]![2]!["formula"]![1]!["period"] = "P4M");

        Findings(wrong).Should().ContainSingle().Which.Should().Contain("US-PAT-L171.json: extensions of different length on one date: t2, t3");
    }

    [Fact(DisplayName = "Control: a member later than the final date is found")]
    public void AMemberLaterThanTheFinalDate_IsFound()
    {
        var wrong = PhaseDateClassesTests.With("TW-PAT-L1083", rule => rule["members"]![2]!["formula"]![1]!["period"] = "P5M");

        Findings(wrong).Should().ContainSingle().Which.Should().Contain("TW-PAT-L1083.json: member t2 is later than the final date");
    }

    [GeneratedRegex(@"^P(?:(\d+)Y)?(?:(\d+)M)?(?:(\d+)W)?(?:(\d+)D)?$")]
    private static partial Regex IsoPeriod();

    [GeneratedRegex(@"_(\d+)_MO_EXT")]
    private static partial Regex Extension();
}
