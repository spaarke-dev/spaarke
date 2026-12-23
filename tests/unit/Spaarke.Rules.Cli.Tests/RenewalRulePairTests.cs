using System.Globalization;
using System.Text.Json.Nodes;
using FluentAssertions;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// Task 405k: a renewal series has two rules in the content, the first (started by the grant or the registration) and its <c>-NEXT</c> (started
/// by a recorded payment). The renewal check plans every period with the first rule, so for every period both cover the two give the same dates,
/// stages and grace. A difference in the content is the content owner's to settle, not this test's.
/// </summary>
public sealed class RenewalRulePairTests
{
    private const string Grace = "P5M";
    private static readonly Lazy<ContentTree> Content = new(() => ContentTree.Load(RepoContent.Root));
    private static readonly LocalDate AsOf = new(2026, 12, 8);

    public static TheoryData<string> Pairs() => new()
    {
        "US-PAT-MAINT-FEE",
        "US-PAT-MAINT-FEE-DISCOUNTED",
        "US-PAT-MAINT-FEE-REISSUE",
        "US-PAT-MAINT-FEE-REISSUE-DISCOUNTED",
        "US-TM-RENEWAL",
        "US-TM-S71-TEN-YEAR",
    };

    [Fact(DisplayName = "renewal pairs: every -NEXT renewal rule of the content is compared with its first rule")]
    public void EveryPairIsCompared() =>
        Content.Value.Rules.Where(r => r.Document is { RuleType: RuleType.CycleSchedule } rule && rule.RuleKey.EndsWith("-NEXT", StringComparison.Ordinal))
            .Select(r => r.Document!.RuleKey[..^"-NEXT".Length])
            .Should().BeEquivalentTo(Pairs().Select(row => (string)row[0]));

    [Theory(DisplayName = "renewal pairs: a first rule and its -NEXT rule give the same dates, stages and grace for every period both cover")]
    [MemberData(nameof(Pairs))]
    public void Pair_GivesTheSamePeriods(string ruleKey)
    {
        var differences = Differences(Json(ruleKey), Json(ruleKey + "-NEXT"), out var periods);

        differences.Should().BeEmpty();

        // Not vacuous: every fee after the first, and the ten-year periods whose dates the calendar covers.
        periods.Should().BeEquivalentTo(ruleKey.StartsWith("US-PAT", StringComparison.Ordinal) ? [2, 3] : Enumerable.Range(2, 7));
    }

    [Theory(DisplayName = "renewal pairs, must fire: a -NEXT rule changed in one place differs from its first rule")]
    [InlineData("US-PAT-MAINT-FEE", "grace")]
    [InlineData("US-PAT-MAINT-FEE", "instalment")]
    [InlineData("US-PAT-MAINT-FEE-REISSUE", "base")]
    [InlineData("US-PAT-MAINT-FEE-DISCOUNTED", "stage")]
    [InlineData("US-TM-RENEWAL", "grace")]
    [InlineData("US-TM-RENEWAL", "origin")]
    [InlineData("US-TM-RENEWAL", "window")]
    [InlineData("US-TM-S71-TEN-YEAR", "slot")]
    public void ChangedPair_Differs(string ruleKey, string change)
    {
        var next = Json(ruleKey + "-NEXT");
        var cycle = next["cycle"]!;
        switch (change)
        {
            case "grace":
                cycle["grace"]!["period"] = Grace;
                break;
            case "instalment":
                cycle["instalments"]![1]!["offset"] = "P11Y";
                break;
            case "base":
                cycle["base"]!["fact"] = "asset.dates.grant";
                break;
            case "stage":
                cycle["startStageCodes"]!.AsArray().RemoveAt(cycle["startStageCodes"]!.AsArray().Count - 1);
                break;
            case "origin":
                cycle["graceAndWindowFrom"] = "anchor";
                break;
            case "window":
                cycle["windowOpenBefore"] = "P6M";
                break;
            case "slot":
                next["slot"] = "US-TM-OTHER";
                break;
        }

        Differences(Json(ruleKey), next, out _).Should().NotBeEmpty();
    }

    private static JsonObject Json(string ruleKey) =>
        JsonNode.Parse(Content.Value.Rules.Single(r => r.Document?.RuleKey == ruleKey).Json)!.AsObject();

    /// <summary>
    /// Where the two rules answer differently: over start dates that include month ends and 29 February, every last recorded period, and every
    /// stage either rule starts at with two that neither does. <paramref name="periods"/> are the periods both planned.
    /// </summary>
    private static List<string> Differences(JsonObject firstJson, JsonObject nextJson, out SortedSet<int> periods)
    {
        var first = CompiledRule.Compile(RuleJson.Parse(firstJson.ToJsonString()));
        var next = CompiledRule.Compile(RuleJson.Parse(nextJson.ToJsonString()));
        var differences = new List<string>();
        periods = [];
        if (first.Document.Slot != next.Document.Slot)
        {
            differences.Add("slot: " + first.Document.Slot + " / " + next.Document.Slot);
        }

        var stages = first.Document.Cycle!.StartStageCodes;
        void Compare(LocalDate start, int recorded, string stage, SortedSet<int>? planned)
        {
            var (one, two) = (Answer(first, start, recorded, stage), Answer(next, start, recorded, stage));
            if (one.Text != two.Text)
            {
                differences.Add(LocalDatePattern.Iso.Format(start) + ", " + recorded.ToString(CultureInfo.InvariantCulture) + " recorded, " + stage + ": " + one.Text + " / " + two.Text);
            }
            else if (one.Period is { } period)
            {
                planned?.Add(period);
            }
        }

        for (var year = 1948; year <= 2024; year += 4)
        {
            foreach (var start in new[] { new LocalDate(year, 2, 29), new LocalDate(year, 8, 31), new LocalDate(year + 1, 5, 14) })
            {
                for (var recorded = 1; recorded <= 8; recorded++)
                {
                    Compare(start, recorded, stages[0], periods);
                }
            }
        }

        foreach (var stage in stages.Union(next.Document.Cycle!.StartStageCodes, StringComparer.Ordinal).Append("FILED").Append("LAPSED"))
        {
            Compare(new LocalDate(2017, 5, 15), 1, stage, null);
        }

        return differences;
    }

    private static (string Text, int? Period) Answer(CompiledRule rule, LocalDate start, int recorded, string stage)
    {
        var plan = Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = "pair", TypeCode = ((ActionTypeTrigger)rule.Document.Match.Trigger).Code, BaseDate = start },
            Facts = Facts(rule.Document, start, recorded, stage),
            Rules = [rule],
            Calendars = Content.Value.Calendars,
            Parameters = Content.Value.Parameters,
            Settings = new EvaluationSettings { EngineVersion = "pair" },
            AsOf = AsOf,
            CalendarKnownAt = Instant.FromUtc(2026, 12, 8, 0, 0),
            OpenBlocks = [],
        });

        var lines = new List<string>();
        int? period = null;
        foreach (var intent in plan.Intents)
        {
            switch (intent)
            {
                case RaiseRenewalIntent raise:
                    period = raise.PeriodNumber;
                    lines.Add(string.Join(' ', raise.MemberKey, raise.ThroughPeriodNumber, raise.PeriodKind, Iso(raise.BasisDate), raise.BasisDateKind, Iso(raise.DueDate),
                        Iso(raise.GraceEnd), Iso(raise.InstructionDeadline), raise.PaidOtherChannel, raise.Trace.Facts.SingleOrDefault(f => f.Name == "cycle.windowOpen")?.Value));
                    break;
                case CreateTaskIntent task:
                    lines.Add(string.Join(' ', task.MemberKey, task.TypeCode, task.TaskClass, Iso(task.ComputedDate), Iso(task.DueDate), Iso(task.FinalDueDate), task.CloseMode));
                    break;
                default:
                    lines.Add(intent.Kind.ToString());
                    break;
            }
        }

        lines.AddRange(plan.Diagnostics.Select(d => d.Kind + " " + string.Join(',', d.MissingFacts)));
        return (string.Join("; ", lines), period);
    }

    /// <summary>The facts of a right the rule's own tests match, with its series started on <paramref name="start"/>.</summary>
    private static FactSnapshot Facts(RuleDocument rule, LocalDate start, int recorded, string stage)
    {
        var facts = new Dictionary<string, FactValue>(StringComparer.Ordinal)
        {
            ["asset.office.st3Code"] = FactValue.OfText(rule.Scope.Offices[0]),
            ["asset.ipType"] = FactValue.OfText(ContentEnumNames.ToSchemaName(rule.Scope.IpTypes[0])),
            ["asset.status.stageCode"] = FactValue.OfText(stage),

            // A reissue counts from its original patent: its own grant is another date, so a rule that reads the wrong one differs.
            ["asset.dates.grant"] = FactValue.OfDate(rule.Slot.EndsWith("-REISSUE", StringComparison.Ordinal) ? start.PlusDays(400) : start),
            ["asset.parent.dates.grant"] = FactValue.OfDate(start),
            ["asset.parent.lastPaidPeriod"] = FactValue.Null,
            ["asset.dates.registration"] = FactValue.OfDate(start),
            ["asset.renewal.lastRecordedPeriod"] = FactValue.OfInteger(recorded),
            ["asset.renewal.lastPaidPeriod"] = FactValue.OfInteger(recorded),
            ["asset.renewal.openPeriodNumber"] = FactValue.Null,
            ["asset.renewalScope.code"] = FactValue.OfText("ENGINE_MANAGED"),
            ["asset.renewalInstruction.code"] = FactValue.OfText("ASK"),
            ["asset.renewalInstruction.fromPeriod"] = FactValue.Null,
        };
        foreach (var test in rule.Match.Tests)
        {
            facts[test.Attr] = test switch
            {
                InTest any => FactValue.OfText(any.Values[0].Text!),
                NotInTest { MatchesNull: true } => FactValue.Null,
                _ => throw new InvalidOperationException(rule.RuleKey + ": this test does not know how to meet '" + test.Test + "' on " + test.Attr + "."),
            };
        }

        return FactSnapshot.Create(facts);
    }

    private static string Iso(LocalDate? date) => date is { } value ? LocalDatePattern.Iso.Format(value) : "-";
}
