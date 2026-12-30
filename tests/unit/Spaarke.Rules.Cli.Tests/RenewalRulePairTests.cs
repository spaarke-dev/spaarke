using System.Globalization;
using System.Text.Json.Nodes;
using FluentAssertions;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// Task 405k: a renewal series has two rules in the content, the first (started by the grant or the registration) and its <c>-NEXT</c> (started
/// by a recorded payment, or by a fee that is not payable). The renewal check plans every period with the first rule, so for every period both cover
/// the two give the same dates, stages and grace. A difference in the content is the content owner's to settle, not this test's.
/// Task 405ad: under each of its Actions a <c>-NEXT</c> rule gives the same next period.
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

    [Theory(DisplayName = "405ad: each -NEXT rule answers the paid or filed and the Not payable Action of its due Task type, and gives the same period and dates after both")]
    [MemberData(nameof(Pairs))]
    public void EachNextFeeRule_AnswersBothActions_WithTheSameDates(string ruleKey)
    {
        var differences = AfterEachAction(Json(ruleKey + "-NEXT"), out var periods);

        differences.Should().BeEmpty();
        periods.Should().BeEquivalentTo(ruleKey.StartsWith("US-PAT", StringComparison.Ordinal) ? [2, 3] : Enumerable.Range(2, 7));
    }

    [Theory(DisplayName = "405ad, must fire: a -NEXT rule that counts from the date of the Action gives other dates after a payment than after a fee that is not payable")]
    [MemberData(nameof(Pairs))]
    public void NextFeeRule_FromTheActionsDate_GivesOtherDates(string ruleKey)
    {
        var next = Json(ruleKey + "-NEXT");
        next["cycle"]!["base"] = JsonNode.Parse("""{ "kind": "actionBaseDate" }""");

        AfterEachAction(next, out _).Should().NotBeEmpty();
    }

    [Theory(DisplayName = "405ad: each -NEXT rule is a new version; every committed release keeps version 1 with its one trigger, and its bundle keeps its hash")]
    [InlineData("2027.Q1-draft", "sha256:de3fe6e3f8be714a83ec6f78dce9686c02430d68bbeb88e999e374ed61b4ac97")]
    [InlineData("2027.Q1-draft2", "sha256:25505910e31e993feab26361cf70c5bd85aac9e0814fb22d927654ca434dfaad")]
    [InlineData("2027.Q1-full-draft", "sha256:ac96b139f1794c74ea2ac0d22219b3d12f2a5542e1823ce079aec7041b0b6383")]
    [InlineData("2027.Q1-full-draft2", "sha256:a64fd6b30513bbf596eaf523ce8003f728a7607b6a12217931034be6f48f5a5b")]
    public void ANewRuleVersion_LeavesTheOldReleaseAsItWas(string release, string bundleHash)
    {
        var bytes = File.ReadAllBytes(Path.Combine(RepoContent.Root, "releases", release, "bundle.json"));
        ContentHash.OfCanonicalBytes(bytes).Should().Be(bundleHash);

        var released = JsonNode.Parse(bytes)!["artifacts"]!.AsArray().Where(a => a!["kind"]!.GetValue<string>() == "rule")
            .Select(a => a!["content"]!).ToDictionary(r => r["ruleKey"]!.GetValue<string>(), StringComparer.Ordinal);
        foreach (var ruleKey in Pairs().Select(row => (string)row[0] + "-NEXT"))
        {
            var (before, now) = (RuleJson.Parse(released[ruleKey].ToJsonString()), RuleJson.Parse(Json(ruleKey).ToJsonString()));

            before.Version.Should().Be(1, ruleKey);
            now.Version.Should().Be(2, ruleKey);
            ((ActionTypeTrigger)before.Match.Trigger).Codes.Should().Equal(((ActionTypeTrigger)now.Match.Trigger).Codes.Take(1), ruleKey);
        }
    }

    private static FactValue Settled(int period) => period > 0 ? FactValue.OfInteger(period) : FactValue.Null;

    private static JsonObject Json(string ruleKey) =>
        JsonNode.Parse(Content.Value.Rules.Single(r => r.Document?.RuleKey == ruleKey).Json)!.AsObject();

    /// <summary>
    /// Where the two rules answer differently, the <c>-NEXT</c> rule after its paid or filed Action: over <see cref="Rights"/>, and every
    /// stage either rule starts at with two that neither does. <paramref name="periods"/> are the periods both planned.
    /// </summary>
    private static List<string> Differences(JsonObject firstJson, JsonObject nextJson, out SortedSet<int> periods)
    {
        var first = CompiledRule.Compile(RuleJson.Parse(firstJson.ToJsonString()));
        var next = CompiledRule.Compile(RuleJson.Parse(nextJson.ToJsonString()));
        var differences = new List<string>();
        periods = [];
        var paid = Triggers(next)[0];
        if (first.Document.Slot != next.Document.Slot)
        {
            differences.Add("slot: " + first.Document.Slot + " / " + next.Document.Slot);
        }

        var stages = first.Document.Cycle!.StartStageCodes;
        void Compare(LocalDate start, int recorded, string stage, SortedSet<int>? planned)
        {
            var (one, two) = (Answer(first, Triggers(first).Single(), start, start, recorded, stage), Answer(next, paid, start, start, recorded, stage));
            if (one.Text != two.Text)
            {
                differences.Add(LocalDatePattern.Iso.Format(start) + ", " + recorded.ToString(CultureInfo.InvariantCulture) + " recorded, " + stage + ": " + one.Text + " / " + two.Text);
            }
            else if (one.Period is { } period)
            {
                planned?.Add(period);
            }
        }

        foreach (var (start, recorded) in Rights())
        {
            Compare(start, recorded, stages[0], periods);
        }

        foreach (var stage in stages.Union(next.Document.Cycle!.StartStageCodes, StringComparer.Ordinal).Append("FILED").Append("LAPSED"))
        {
            Compare(new LocalDate(2017, 5, 15), 1, stage, null);
        }

        return differences;
    }

    /// <summary>
    /// Where the rule gives another answer after its other Action than after its paid or filed one, for the same right with the same period
    /// settled. The two Actions are a day apart, both inside the rule's effective dates, which are judged on the Action's date.
    /// <paramref name="periods"/> are the periods planned after both.
    /// </summary>
    private static List<string> AfterEachAction(JsonObject json, out SortedSet<int> periods)
    {
        var rule = CompiledRule.Compile(RuleJson.Parse(json.ToJsonString()));
        var taskType = Content.Value.Catalog!.FindTaskType(rule.Document.Cycle!.DueTaskType)!;
        taskType.NotPayableActionCode.Should().NotBeNull();
        Triggers(rule).Should().Equal(taskType.FindOutcome(ContentCompletionOutcome.Completed)!.CompletionActionCode, taskType.NotPayableActionCode);

        var stage = rule.Document.Cycle.StartStageCodes[0];
        var differences = new List<string>();
        periods = [];
        foreach (var (start, recorded) in Rights())
        {
            var paid = Answer(rule, Triggers(rule)[0], start.PlusDays(100), start, recorded, stage);
            var notPayable = Answer(rule, Triggers(rule)[1], start.PlusDays(101), start, recorded, stage, notPayable: true);
            if (paid.Text != notPayable.Text)
            {
                differences.Add(LocalDatePattern.Iso.Format(start) + ", " + recorded.ToString(CultureInfo.InvariantCulture) + " settled: " + paid.Text + " / " + notPayable.Text);
            }
            else if (paid.Period is { } period)
            {
                periods.Add(period);
            }
        }

        return differences;
    }

    private static IReadOnlyList<string> Triggers(CompiledRule rule) => ((ActionTypeTrigger)rule.Document.Match.Trigger).Codes;

    /// <summary>Start dates that include month ends and 29 February, each with every last recorded period.</summary>
    private static IEnumerable<(LocalDate Start, int Recorded)> Rights() =>
        from year in Enumerable.Range(0, 20).Select(i => 1948 + (4 * i))
        from start in new[] { new LocalDate(year, 2, 29), new LocalDate(year, 8, 31), new LocalDate(year + 1, 5, 14) }
        from recorded in Enumerable.Range(1, 8)
        select (start, recorded);

    private static (string Text, int? Period) Answer(CompiledRule rule, string trigger, LocalDate on, LocalDate start, int recorded, string stage, bool notPayable = false)
    {
        var plan = Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = "pair", TypeCode = trigger, BaseDate = on },
            Facts = Facts(rule.Document, start, recorded, stage, notPayable),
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
    private static FactSnapshot Facts(RuleDocument rule, LocalDate start, int recorded, string stage, bool notPayable = false)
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
            ["asset.renewal.lastRecordedPeriod"] = Settled(notPayable ? recorded - 1 : recorded),
            ["asset.renewal.lastPaidPeriod"] = Settled(notPayable ? recorded - 1 : recorded),
            ["asset.renewal.lastNotPayablePeriod"] = notPayable ? FactValue.OfInteger(recorded) : FactValue.Null,
            ["asset.renewal.openPeriodNumber"] = FactValue.Null,
            ["asset.renewalScope.code"] = FactValue.OfText("ENGINE_MANAGED"),
            ["asset.renewalInstruction.code"] = FactValue.OfText("ASK"),
            ["asset.renewalInstruction.fromPeriod"] = FactValue.Null,
            ["asset.renewalInstruction.source"] = FactValue.OfText("DEFAULT"),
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
