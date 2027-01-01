using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// The authored drafts (<c>content/docketing/drafts/authored/</c>): rules written new, not yet in <c>rules/</c>. They are assembled in a temp folder
/// with the curated content and the draft catalogs, as a later release cut would, so that the validator, the static analysis and the golden suite
/// judge them; the content CLI itself does not read the folder.
/// </summary>
public sealed partial class AuthoredDraftTests
{
    private const string PassedFees = "EP-PAT-ANNUITY-DIV-PASSED";
    private const string FilingRecorded = "ASSET.FILING.RECORDED";
    private const string StageField = "asset.status.stageCode";
    private const string GraceStage = "IN_GRACE_PERIOD";
    private const string ScopeField = "asset.renewalScope.code";
    private const string PendingDivisional = "EP-PAT-ANNUITY-PENDING-DIV";
    private const string EntryRecorded = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";
    private const string YearlyFeePaid = "COMPLETION.PAY_ANNUAL_MAINTENANCE_FEE";
    private const string PriorityClaim = "asset.priorityClaim.code";
    private const string PctYearThree = "EP-PAT-ANNUITY-PCT-YEAR3";
    private const string PendingPct = "EP-PAT-ANNUITY-PENDING-PCT";

    private static readonly string Authored = Path.Combine(RepoContent.Root, "drafts", "authored");

    [Fact(DisplayName = "Authored drafts: every rule is included by assemble without a finding, and every golden case passes")]
    public void EveryRule_AssemblesAndPassesItsGoldenCases()
    {
        using var output = TempContent.Empty();
        var tree = Assemble(output);

        var coverage = JsonNode.Parse(File.ReadAllText(Path.Combine(tree, "coverage.json")))!;
        var rules = coverage["rules"]!.AsArray();
        rules.Should().HaveCount(RuleFiles().Count).And.NotBeEmpty();
        rules.Where(rule => !rule!["included"]!.GetValue<bool>()).Select(rule => rule!.ToJsonString()).Should().BeEmpty();

        var run = Cli.Run("golden", tree);

        run.Exit.Should().Be(ExitCodes.Ok, string.Join('\n', run.Lines.Where(line => line.StartsWith("error", StringComparison.Ordinal))));
    }

    [Fact(DisplayName = "Authored drafts (negative): a golden date moved by one day fails the run and names the case")]
    public void WrongGoldenDate_Fails()
    {
        using var output = TempContent.Empty();
        var tree = Assemble(output);
        output.Edit("tree/golden/GB/PAT-ANNUITY/GB-PAT-ANNUITY.json", file => file["cases"]![0]!["expect"]!["renewals"]![0]!["graceEnd"] = "2024-10-01");

        var run = Cli.Run("golden", tree);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("GB-PAT-ANNUITY.json").And.Contain("year-five-easter");
    }

    [Fact(DisplayName = "Authored drafts: a golden case that plans nothing says why: the missing facts, not started, the scope, or the kind of the rule's own answer")]
    public void EveryNegativeCase_SaysWhy()
    {
        var silent = Directory.EnumerateFiles(Path.Combine(Authored, "golden"), "*.json", SearchOption.AllDirectories)
            .SelectMany(file => Read(file)["cases"]!.AsArray().Select(item => (Name: Path.GetFileNameWithoutExtension(file) + "/" + item!["key"], Expect: item["expect"]!.AsObject())))
            .Where(c => c.Expect["tasks"]!.AsArray().Count == 0 && c.Expect["renewals"] is not JsonArray { Count: > 0 })
            .Where(c => new[] { "missingFacts", "notStarted", "scopeOff", "reason" }.All(name => c.Expect[name] is null))
            .Select(c => c.Name);

        silent.Should().BeEmpty();
    }

    [Fact(DisplayName = "Authored drafts: in a golden case a right, a parent and a first application that came from a PCT application hold the international filing date")]
    public void PctEntryCases_HoldTheInternationalFilingDate()
    {
        var files = Directory.EnumerateFiles(Path.Combine(Authored, "golden"), "*-PAT-ANNUITY*-PCT*.json", SearchOption.AllDirectories).ToList();
        files.Select(Path.GetFileNameWithoutExtension).Should().BeEquivalentTo(
            RuleFiles().Select(Path.GetFileNameWithoutExtension).Where(key => key!.EndsWith("-PCT", StringComparison.Ordinal) || key.EndsWith("-PCT-NEXT", StringComparison.Ordinal) || key.EndsWith("-PCT-YEAR3", StringComparison.Ordinal))).And.NotBeEmpty();
        foreach (var file in files)
        {
            var dated = Read(file)["cases"]!.AsArray()
                .Select(item => (Key: item!["key"]!.GetValue<string>(), Own: Fact(item, "asset.dates.filing"), Parent: Fact(item, "asset.parent.dates.filing")))
                .Where(item => item.Own is not null && item.Parent is not null)
                .ToList();
            dated.Should().NotBeEmpty(file);
            dated.Where(item => item.Own != item.Parent).Select(item => item.Key).Should().BeEmpty(file);
        }

        // Above the right: a parent or a first application of a type that entered the national or regional phase holds the filing date of its
        // PCT application (fact contract 1.11.0 section 1.12): the one of the case's own chain, or, where the chain does not record it, one the
        // cases of the same file record.
        const int nationalPhase = 659490002;
        const int regionalPhase = 659490004;
        var entryTypes = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoContent.Root, "..", "..", "scripts", "seed-data", "reference", "sprk_ipfilingtype_ref.json")))!["rows"]!.AsArray()
            .Where(row => row!["sprk_route"]!.GetValue<int>() is nationalPhase or regionalPhase)
            .Select(row => row!["sprk_code"]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);
        entryTypes.Should().Contain("EP-PAT-EPCT").And.Contain("XX-PAT-NP");

        var above = new List<(string Name, string Date, bool Held)>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Authored, "golden"), "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var cases = Read(file)["cases"]!.AsArray().Select(item => item!).ToList();
            var recorded = cases.SelectMany(Above).Where(a => a.Type == "WO-PAT-PCT" && a.Date is not null).Select(a => a.Date!).ToHashSet(StringComparer.Ordinal);
            foreach (var item in cases)
            {
                var own = Above(item).Where(a => a.Type == "WO-PAT-PCT").Select(a => a.Date).FirstOrDefault(date => date is not null);
                above.AddRange(Above(item)
                    .Where(a => a.Type is not null && entryTypes.Contains(a.Type) && a.Date is not null)
                    .Select(a => (Path.GetFileNameWithoutExtension(file) + "/" + item["key"] + " " + a.Level, a.Date!, own is null ? recorded.Contains(a.Date!) : a.Date == own)));
            }
        }

        above.Should().NotBeEmpty();
        above.Where(a => !a.Held).Select(a => a.Name + " " + a.Date).Should().BeEmpty();

        static string? Fact(JsonNode item, string name) => item["facts"]![name]?.GetValue<string>();

        static (string Level, string? Type, string? Date)[] Above(JsonNode item) =>
        [
            ("parent", Fact(item, "asset.parent.filingTypeCode"), Fact(item, "asset.parent.dates.filing")),
            ("first application", Fact(item, "asset.parentChain.firstApplication.filingTypeCode"), Fact(item, "asset.parentChain.firstApplication.filingDate")),
        ];
    }

    [Theory(DisplayName = "Authored drafts (negative): a golden case with another reason, or without a passed-over period, fails and names the case")]
    [InlineData("neg-pct-application-not-recorded", "reason", "FirstApplicationTypeNotCounted expected")]
    [InlineData("year-six-passed-over", "passedOver", "period:6 payable until 2023-09-30")]
    public void WrongReason_Fails(string key, string member, string said)
    {
        using var output = TempContent.Empty();
        var tree = Assemble(output);
        output.Edit("tree/golden/DE/PAT-ANNUITY/DE-PAT-ANNUITY-VALIDATION.json", file =>
        {
            var item = file["cases"]!.AsArray().Single(c => c!["key"]!.GetValue<string>() == key)!;
            if (member == "reason")
            {
                item["facts"]!["asset.parentChain.firstApplication.filingTypeCode"] = null; // the plan now says that the type is missing
            }
            else
            {
                item["expect"]!.AsObject().Remove(member);
            }
        });

        var run = Cli.Run("golden", tree);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain(key).And.Contain(said);
    }

    [Fact(DisplayName = "Authored drafts: every rule is an authored draft that cites its sources and says it is not verified, and every gap it names is explained")]
    public void EveryRule_SaysWhatItIs()
    {
        var explained = GapRow().Matches(File.ReadAllText(Path.Combine(Authored, "README.md"))).Select(row => row.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        explained.Add("MG-01"); // defined in task-203-migration-full.md, as the README says
        foreach (var file in RuleFiles())
        {
            var rule = Read(file);
            rule["assurance"]!.GetValue<string>().Should().Be("authored-draft", file);
            rule["description"]!.GetValue<string>().Should().StartWith("Draft - not counsel-verified.", file);
            rule["sources"]!.AsArray().Should().NotBeEmpty(file);
            rule["gaps"]!.AsArray().Select(gap => gap!.GetValue<string>()).Should().NotBeEmpty(file).And.BeSubsetOf(explained, file);
        }
    }

    [Fact(DisplayName = "Authored drafts: a -NEXT rule has the cycle, scope, tests and slot of its start rule, so a payment never changes the series")]
    public void NextRule_IsTheSameSeries()
    {
        var rules = RuleFiles().Select(Read).Where(rule => rule["ruleType"]!.GetValue<string>() == "CycleSchedule")
            .ToDictionary(rule => rule["ruleKey"]!.GetValue<string>(), StringComparer.Ordinal);
        var starts = rules.Keys.Where(key => !key.EndsWith("-NEXT", StringComparison.Ordinal)).ToList();
        rules.Should().HaveCount(starts.Count * 2);
        foreach (var key in starts)
        {
            var (start, next) = (rules[key], rules[key + "-NEXT"]);
            foreach (var part in new[] { "cycle", "scope", "slot", "effective", "gaps" })
            {
                JsonNode.DeepEquals(start[part], next[part]).Should().BeTrue(key + " and its -NEXT rule must have the same " + part);
            }

            JsonNode.DeepEquals(start["match"]!["tests"], next["match"]!["tests"]).Should().BeTrue(key + " and its -NEXT rule must take the same rights");
        }
    }

    [Fact(DisplayName = "Authored drafts: a pending European divisional has the rule for its later years and the rule for the fees already due when it was filed")]
    public void PendingEuropeanDivisional_HasBothRules()
    {
        var rules = RuleFiles().Select(Read).ToList();

        MissingForEuropeanDivisionals(rules).Should().BeEmpty();

        // Must fire: the content without one of the two.
        MissingForEuropeanDivisionals(rules.Where(rule => rule["ruleKey"]!.GetValue<string>() != PendingDivisional)).Should().Equal("later years");
        MissingForEuropeanDivisionals(rules.Where(rule => rule["ruleKey"]!.GetValue<string>() != PassedFees)).Should().Equal("fees already due");
    }

    [Fact(DisplayName = "Authored drafts: the fees already due when a European divisional is filed are Tasks with no completion Action and no renewal period; a direct application has none, and nor has a right whose renewal scope is off")]
    public void PassedFees_StartNoSeries()
    {
        using var output = TempContent.Empty();
        var tree = ContentTree.Load(Assemble(output));

        var plan = PendingEuropean(tree, "EP-PAT-DIV", FilingRecorded);

        var tasks = plan.Intents.Where(intent => intent.Rule.RuleKey == PassedFees).ToList();
        tasks.Should().HaveCount(2).And.AllBeOfType<CreateTaskIntent>();
        tasks.Cast<CreateTaskIntent>().Select(task => task.TypeCode).Should().AllBe("TASK.PAY_ACCRUED_ANNUITIES");
        tree.Catalog!.FindTaskType("TASK.PAY_ACCRUED_ANNUITIES")!.RecordedActionCodes.Should().BeEmpty();

        // The controls: the yearly fee has the completion Action that starts the -NEXT rules, and only the rule for later years raises a period.
        tree.Catalog.FindTaskType("TASK.PAY_ANNUAL_MAINTENANCE_FEE")!.RecordedActionCodes.Should().Equal("COMPLETION.PAY_ANNUAL_MAINTENANCE_FEE");
        plan.Intents.OfType<RaiseRenewalIntent>().Select(raise => raise.Rule.RuleKey).Should().Equal(PendingDivisional);

        PendingEuropean(tree, "EP-PAT-APP", FilingRecorded).Intents.Select(intent => intent.Rule.RuleKey).Distinct()
            .Should().Equal("EP-PAT-ANNUITY-PENDING");

        // The right's renewal scope (fact contract section 1.12): off and unknown plan nothing, a provider that decides keeps the dated Tasks,
        // and a scope with no value is read as the contract's default, engine managed.
        foreach (var (scope, made) in new[] { ("MONITOR_ONLY", 2), ((string?)null, 2), ("OFF", 0), ("UNKNOWN", 0) })
        {
            var scoped = PendingEuropean(tree, "EP-PAT-DIV", FilingRecorded, facts => facts[ScopeField] = scope is null ? FactValue.Null : FactValue.OfText(scope));
            scoped.Intents.Where(intent => intent.Rule.RuleKey == PassedFees).Should().HaveCount(made, scope ?? "no value");
            if (scope == "UNKNOWN")
            {
                // The yearly series tells a person about a scope nobody knows.
                scoped.Diagnostics.Should().Contain(said => said.RuleKey == PendingDivisional && said.Kind == PlanDiagnosticKind.ScopeOff);
            }
        }

        // A fact document without the scope is a missing fact, named, as for the yearly series.
        var unstated = PendingEuropean(tree, "EP-PAT-DIV", FilingRecorded, facts => facts.Remove(ScopeField));
        unstated.Intents.Where(intent => intent.Rule.RuleKey is PassedFees or PendingDivisional).Should().BeEmpty();
        foreach (var key in new[] { PassedFees, PendingDivisional })
        {
            unstated.Diagnostics.Should().ContainSingle(said => said.RuleKey == key && said.Kind == PlanDiagnosticKind.MissingFact, key)
                .Which.MissingFacts.Should().Equal(ScopeField);
        }
    }

    [Fact(DisplayName = "Authored drafts: a PCT entry that claims no priority has the rule for year 3 and the yearly series, or neither; the yearly series of both offices ask whether priority is claimed")]
    public void PctEntryWithoutPriority_HasBothRulesOrNeither()
    {
        var rules = RuleFiles().Select(Read).ToList();

        NoPriorityKinds(rules, "EP").Should().Equal("DeadlineFamily", "CycleSchedule", "CycleSchedule");
        NoPriorityKinds(rules, "DE").Should().BeEmpty();
        MissingForNoPriority(rules, "EP").Should().BeEmpty();
        MissingForNoPriority(rules, "DE").Should().BeEmpty();

        // Must fire: one of the two without the other, at either office.
        MissingForNoPriority(rules.Where(rule => rule["ruleKey"]!.GetValue<string>() != PctYearThree), "EP").Should().Equal("year 3");
        MissingForNoPriority(rules.Where(rule => !rule["ruleKey"]!.GetValue<string>().StartsWith(PendingPct, StringComparison.Ordinal)), "EP").Should().Equal("yearly fees");
        var german = Read(RuleFiles().Single(file => Path.GetFileName(file) == "DE-PAT-ANNUITY-PCT.json"));
        german["match"]!["tests"]!.AsArray().Single(test => test!["attr"]!.GetValue<string>() == PriorityClaim)!["values"]!.AsArray().Add("NONE");
        MissingForNoPriority(rules.Append(german), "DE").Should().Equal("year 3");

        foreach (var key in new[] { PendingPct, PendingPct + "-NEXT", "DE-PAT-ANNUITY-PCT", "DE-PAT-ANNUITY-PCT-NEXT" })
        {
            var tests = rules.Single(rule => rule["ruleKey"]!.GetValue<string>() == key)["match"]!["tests"]!.AsArray();
            tests.Select(test => test!["attr"]!.GetValue<string>()).Should().Contain(PriorityClaim, key).And.NotContain("asset.dates.earliestPriority", key);
            Claims(tests).Should().Contain("CLAIMED", key);
        }

        // Of the two kinds an entry from the PCT with no priority claim needs, the one that is not there; none when the office has both or neither.
        static List<string> MissingForNoPriority(IEnumerable<JsonObject> rules, string office)
        {
            var kinds = NoPriorityKinds(rules, office).ToHashSet(StringComparer.Ordinal);
            return kinds.Count == 0
                ? []
                : new[] { (Type: "CycleSchedule", Name: "yearly fees"), (Type: "DeadlineFamily", Name: "year 3") }.Where(kind => !kinds.Contains(kind.Type)).Select(kind => kind.Name).ToList();
        }

        // The kinds of the rules that take an entry from the PCT with no priority claim, in file order.
        static IEnumerable<string> NoPriorityKinds(IEnumerable<JsonObject> rules, string office) => rules
            .Where(rule => rule["scope"]!["offices"]!.AsArray().Any(o => o!.GetValue<string>() == office) && Claims(rule["match"]!["tests"]!.AsArray()).Contains("NONE"))
            .Select(rule => rule["ruleType"]!.GetValue<string>());

        static List<string> Claims(JsonArray tests) => tests.Where(test => test!["attr"]!.GetValue<string>() == PriorityClaim)
            .SelectMany(test => test!["values"]!.AsArray()).Select(value => value!.GetValue<string>()).ToList();
    }

    [Fact(DisplayName = "Authored drafts: year 3 of a European entry that claims no priority is two Tasks with no completion Action and no renewal period, beside the yearly series that goes on with year 4; with priority claimed there are none")]
    public void PctYearThree_IsBesideTheSeries()
    {
        using var output = TempContent.Empty();
        var tree = ContentTree.Load(Assemble(output));

        var plan = PctEntry(tree, "NONE");

        var tasks = plan.Intents.Where(intent => intent.Rule.RuleKey == PctYearThree).ToList();
        tasks.Should().HaveCount(2).And.AllBeOfType<CreateTaskIntent>();
        tasks.Cast<CreateTaskIntent>().Select(task => task.TypeCode).Should().AllBe("TASK.PAY_ACCRUED_ANNUITIES");
        tasks.Cast<CreateTaskIntent>().Select(task => (task.MemberKey, task.DueDate)).Should().Equal(("due", new LocalDate(2022, 10, 12)), ("late", new LocalDate(2023, 4, 12)));
        tree.Catalog!.FindTaskType("TASK.PAY_ACCRUED_ANNUITIES")!.RecordedActionCodes.Should().BeEmpty();
        plan.Intents.OfType<RaiseRenewalIntent>().Select(raise => (raise.Rule.RuleKey, raise.PeriodNumber)).Should().Equal((PendingPct, 4));

        // The series has year 3 itself for an entry on or before the normal end of its late period, 2022-09-30, and year 4 from the day after.
        foreach (var (entered, first) in new[] { (new LocalDate(2022, 9, 30), 3), (new LocalDate(2022, 10, 1), 4) })
        {
            PctEntry(tree, "NONE", entered: entered).Intents.OfType<RaiseRenewalIntent>().Select(raise => (raise.Rule.RuleKey, raise.PeriodNumber)).Should().Equal([(PendingPct, first)], entered.ToString());
        }

        // With priority claimed nothing of it is planned, and a priority date nobody recorded does not stop the series.
        var claimed = PctEntry(tree, "CLAIMED", facts => facts["asset.dates.earliestPriority"] = FactValue.Null);
        claimed.Intents.Should().NotBeEmpty().And.OnlyContain(intent => intent.Rule.RuleKey == PendingPct);
        claimed.Intents.OfType<RaiseRenewalIntent>().Should().ContainSingle();

        // The renewal scope, as for the divisional's fees.
        foreach (var (scope, made) in new[] { ("MONITOR_ONLY", 2), ("OFF", 0), ("UNKNOWN", 0) })
        {
            PctEntry(tree, "NONE", facts => facts[ScopeField] = FactValue.OfText(scope)).Intents.Where(intent => intent.Rule.RuleKey == PctYearThree).Should().HaveCount(made, scope);
        }
    }

    [Fact(DisplayName = "Authored drafts: the two days shown for year 3 of an entry from the PCT that claims no priority are never after the legal ones, for every PCT filing day of four years and entries around the 31 months")]
    public void PctYearThree_IsNeverAfterTheLegalDays()
    {
        using var output = TempContent.Empty();
        var tree = ContentTree.Load(Assemble(output));
        var rule = CompiledRule.Compile(tree.Rules.Single(r => r.Document!.RuleKey == PctYearThree).Document!);

        var wrong = new List<string>();
        for (var filed = new LocalDate(2018, 7, 1); filed < new LocalDate(2022, 7, 1); filed = filed.PlusDays(1)) // every entry is on or after 2020-01-01, where the rule starts
        {
            // Rules 159(1)(g) and 51(2) EPC: the last day of the 31 months, and six months after that day.
            var (due, late) = (filed.PlusMonths(31), filed.PlusMonths(31).PlusMonths(6));

            // Rule 51(1) and (2) EPC, for an entry on or before the normal due day: the end of the month of the second anniversary, and of the sixth month after it.
            var (normalDue, normalLate) = (filed.PlusMonths(24).With(DateAdjusters.EndOfMonth), filed.PlusMonths(30).With(DateAdjusters.EndOfMonth));
            foreach (var entered in new[]
            {
                filed.PlusMonths(18), filed.PlusMonths(24), normalDue, normalDue.PlusDays(1), filed.PlusMonths(29), due.PlusDays(-3), due.PlusDays(-1), due, due.PlusDays(1), due.PlusDays(4), due.PlusMonths(5),
            })
            {
                var shown = YearThreeDays(tree, rule, filed, entered);
                var (lastDue, lastLate) = entered <= normalDue ? (normalDue, normalLate) : (due, late);
                if (shown.Due > lastDue || shown.Late > lastLate || shown.Due > shown.Late || (entered >= due && shown != (due, late)))
                    wrong.Add($"PCT {filed:uuuu-MM-dd}, entry {entered:uuuu-MM-dd}: {shown.Due:uuuu-MM-dd} and {shown.Late:uuuu-MM-dd}, by the rules at the latest {lastDue:uuuu-MM-dd} and {lastLate:uuuu-MM-dd}");
            }
        }

        wrong.Should().BeEmpty();
    }

    [Theory(DisplayName = "Authored drafts: while it is not known whether priority is claimed nothing is planned for a European or German entry from the PCT, and the plan names the fact: null, null and named unavailable, or left out; also when a yearly fee is recorded")]
    [InlineData("EP", EntryRecorded)]
    [InlineData("EP", YearlyFeePaid)]
    [InlineData("DE", EntryRecorded)]
    [InlineData("DE", YearlyFeePaid)]
    public void PctEntry_PriorityClaimNotKnown_NothingPlanned(string office, string action)
    {
        using var output = TempContent.Empty();
        var tree = ContentTree.Load(Assemble(output));

        // The control: known, the same right is planned.
        PctEntry(tree, "CLAIMED", office: office, action: action).Intents.Should().NotBeEmpty();

        var unknown = new (string Name, Action<Dictionary<string, FactValue>> Change)[]
        {
            ("null", facts => facts[PriorityClaim] = FactValue.Null),
            ("null and named", facts =>
            {
                facts[PriorityClaim] = FactValue.Null;
                facts["asset.unavailableFacts"] = FactValue.OfCodes(["priorityClaim"]);
            }),
            ("left out", facts => facts.Remove(PriorityClaim)),
        };
        foreach (var (name, change) in unknown)
        {
            // A priority date does not stand in for the fact.
            var plan = PctEntry(tree, "CLAIMED", facts =>
            {
                change(facts);
                facts["asset.dates.earliestPriority"] = FactValue.OfDate(new LocalDate(2019, 3, 20));
            }, office, action);
            plan.Intents.Should().BeEmpty(name);
            plan.Diagnostics.Where(said => said.Kind == PlanDiagnosticKind.MissingFact).SelectMany(said => said.MissingFacts).Distinct().Should().Equal([PriorityClaim], name);
        }
    }

    [Fact(DisplayName = "Authored drafts: a German entry from a PCT application that claims no priority gets no date, and the plan says that the yearly rule does not apply")]
    public void GermanPctEntry_WithoutPriority_IsNotPlanned()
    {
        using var output = TempContent.Empty();
        var tree = ContentTree.Load(Assemble(output));

        var plan = PctEntry(tree, "NONE", office: "DE");

        plan.Intents.Should().BeEmpty();
        plan.Diagnostics.Should().Contain(said => said.RuleKey == "DE-PAT-ANNUITY-PCT" && said.Kind == PlanDiagnosticKind.RuleNotMatched);
    }

    [Theory(DisplayName = "Authored drafts: no plan for a pending European application asks for another stage, when it is filed or enters from the PCT, when a yearly fee is recorded and when a Task's date passes")]
    [InlineData("EP-PAT-APP")]
    [InlineData("EP-PAT-DIV")]
    [InlineData("EP-PAT-EPCT")]
    public void PendingEuropeanPlan_AsksForNoStage(string filingType)
    {
        using var output = TempContent.Empty();
        var root = Assemble(output);
        var tree = ContentTree.Load(root);

        var start = filingType == "EP-PAT-EPCT" ? EntryRecorded : FilingRecorded;
        PendingEuropean(tree, filingType, start).Intents.Should().NotBeEmpty();
        PendingEuropean(tree, filingType, YearlyFeePaid).Intents.Should().NotBeEmpty();
        foreach (var action in new[] { start, YearlyFeePaid, "SYS.TASK.MISSED" })
        {
            StagesAskedFor(PendingEuropean(tree, filingType, action)).Should().BeEmpty(action);
        }

        // Must fire: a rule that moves a right to the grace stage when a Task's date passes, with no test on the lifecycle.
        output.Write("tree/rules/EP/PAT-ANNUITY/EP-PAT-STAGE.json", StageRule);
        StagesAskedFor(PendingEuropean(ContentTree.Load(root), filingType, "SYS.TASK.MISSED")).Should().Equal(GraceStage);
    }

    [Fact(DisplayName = "Authored drafts: the rules for a pending European application start at no stage of a right in force; the grace stage is one")]
    public void PendingEuropeanRules_StartAtNoStageInForce()
    {
        const int inForce = 659490002;
        var stages = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoContent.Root, "..", "..", "scripts", "seed-data", "reference", "sprk_ipstage_ref.json")))!["rows"]!.AsArray()
            .Where(row => row!["sprk_iptype"]!.GetValue<int>() == 659490000)
            .ToLookup(row => row!["sprk_lifecycle"]!.GetValue<int>(), row => row!["sprk_code"]!.GetValue<string>());
        stages[inForce].Should().Contain(GraceStage).And.Contain("GRANTED");

        var pending = RuleFiles().Select(Read).Where(rule => rule["ruleKey"]!.GetValue<string>().StartsWith("EP-PAT-ANNUITY-PENDING", StringComparison.Ordinal))
            .ToDictionary(rule => rule["ruleKey"]!.GetValue<string>(), rule => rule["cycle"]!["startStageCodes"]!.AsArray().Select(stage => stage!.GetValue<string>()).ToList(), StringComparer.Ordinal);

        pending.Keys.Should().HaveCount(6);
        foreach (var (key, starts) in pending)
        {
            starts.Should().NotBeEmpty(key).And.NotIntersectWith(stages[inForce], key);
        }
    }

    private const string StageRule = """
        {
          "schemaVersion": "1.0", "domain": "Docketing", "ruleKey": "EP-PAT-STAGE", "version": 1, "title": "Test rule", "ruleType": "FieldDerivation", "assurance": "authored-draft",
          "effective": { "from": "2020-01-01" }, "governingDate": { "kind": "actionBaseDate" }, "scope": { "offices": ["EP"], "ipTypes": ["PATENT"] },
          "match": { "trigger": "SYS.TASK.MISSED", "tests": [] }, "hitPolicy": "Collect", "slot": "EP-PAT-STAGE",
          "outcomes": [{ "type": "UpdateField", "gate": "Confirm", "field": "asset.status.stageCode", "valueKind": "code", "value": "IN_GRACE_PERIOD" }],
          "sources": [{ "authorityCode": "EPC-R51", "part": "general", "locator": "Rule 51(2) EPC" }]
        }
        """;

    /// <summary>The rules that start when a European divisional is filed: which of the two kinds is not there.</summary>
    private static List<string> MissingForEuropeanDivisionals(IEnumerable<JsonObject> rules)
    {
        var types = rules
            .Where(rule => rule["scope"]!["offices"]!.AsArray().Any(office => office!.GetValue<string>() == "EP") && rule["match"]!["trigger"]!.ToJsonString() == "\"" + FilingRecorded + "\"")
            .Where(rule => rule["match"]!["tests"]!.AsArray().Any(test => test!["attr"]!.GetValue<string>() == "asset.filingType.code"
                && test["test"]!.GetValue<string>() == "in" && test["values"]!.AsArray().Any(value => value!.GetValue<string>() == "EP-PAT-DIV")))
            .Select(rule => rule["ruleType"]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);
        return new[] { (Type: "CycleSchedule", Name: "later years"), (Type: "DeadlineFamily", Name: "fees already due") }.Where(kind => !types.Contains(kind.Type)).Select(kind => kind.Name).ToList();
    }

    private static IEnumerable<string?> StagesAskedFor(OutcomePlan plan) =>
        plan.Intents.OfType<UpdateFieldIntent>().Where(update => update.Field == StageField).Select(update => update.Value?.Text);

    /// <summary>
    /// The whole release evaluated for a pending application that entered on 2022-10-12, after the late period of year 3, from a PCT application filed 2020-03-15:
    /// <see cref="PendingEuropean"/> for a European entry, and the same right at the German office.
    /// </summary>
    private static OutcomePlan PctEntry(
        ContentTree tree, string claim, Action<Dictionary<string, FactValue>>? change = null, string office = "EP", string action = EntryRecorded, LocalDate? entered = null) =>
        PendingEuropean(tree, "EP-PAT-EPCT", action, facts =>
        {
            facts[PriorityClaim] = FactValue.OfText(claim);
            if (office == "DE")
            {
                facts["asset.office.st3Code"] = FactValue.OfText("DE");
                facts["asset.filingType.code"] = FactValue.OfText("XX-PAT-NP");
            }

            change?.Invoke(facts);
        }, entered);

    /// <summary>The two days of <see cref="PctYearThree"/> alone, for a PCT application filed on <paramref name="filed"/> with no priority claim and an entry on <paramref name="entered"/>.</summary>
    private static (LocalDate Due, LocalDate Late) YearThreeDays(ContentTree tree, CompiledRule rule, LocalDate filed, LocalDate entered)
    {
        var tasks = Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = "entry", TypeCode = EntryRecorded, BaseDate = entered },
            Facts = FactSnapshot.Create(new Dictionary<string, FactValue>(StringComparer.Ordinal)
            {
                ["asset.ipType"] = FactValue.OfText("PATENT"),
                ["asset.office.st3Code"] = FactValue.OfText("EP"),
                ["asset.filingType.code"] = FactValue.OfText("EP-PAT-EPCT"),
                ["asset.parent.filingTypeCode"] = FactValue.OfText("WO-PAT-PCT"),
                ["asset.parent.dates.filing"] = FactValue.OfDate(filed),
                [PriorityClaim] = FactValue.OfText("NONE"),
                [ScopeField] = FactValue.OfText("ENGINE_MANAGED"),
            }),
            Rules = [rule],
            Calendars = tree.Calendars,
            Parameters = tree.Parameters,
            Catalog = tree.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "authored" },
            AsOf = entered,
            CalendarKnownAt = Instant.FromUtc(2026, 12, 9, 0, 0),
            OpenBlocks = [],
        }).Intents.Cast<CreateTaskIntent>().ToDictionary(task => task.MemberKey!, task => task.DueDate!.Value, StringComparer.Ordinal);
        return (tasks["due"], tasks["late"]);
    }

    /// <summary>
    /// The whole release evaluated for a pending European application whose first application was filed 2020-03-15: at its filing, or its entry from the PCT, nothing is
    /// recorded yet, and at every other Action years 3 and 4 are. An entry from the PCT claims no priority, so both of its rules take it.
    /// </summary>
    private static OutcomePlan PendingEuropean(ContentTree tree, string filingType, string action, Action<Dictionary<string, FactValue>>? change = null, LocalDate? entry = null)
    {
        var first = new LocalDate(2020, 3, 15);
        var filed = filingType == "EP-PAT-DIV" ? new LocalDate(2023, 2, 1) : first;
        var entered = entry ?? new LocalDate(2022, 10, 12);
        var on = action == FilingRecorded ? filed : action == EntryRecorded ? entered : new LocalDate(2023, 4, 3);
        var recorded = action is FilingRecorded or EntryRecorded ? FactValue.Null : FactValue.OfInteger(4);
        var facts = new Dictionary<string, FactValue>(StringComparer.Ordinal)
        {
            ["asset.ipType"] = FactValue.OfText("PATENT"),
            ["asset.office.st3Code"] = FactValue.OfText("EP"),
            ["asset.filingType.code"] = FactValue.OfText(filingType),
            [StageField] = FactValue.OfText("EXAMINATION"),
            ["asset.status.lifecycle"] = FactValue.OfText("PENDING"),
            ["asset.parentChain.firstApplication.filingTypeCode"] = FactValue.OfText("EP-PAT-APP"),
            ["asset.parentChain.firstApplication.filingDate"] = FactValue.OfDate(first),
            ["asset.dates.filing"] = FactValue.OfDate(filed),
            ["asset.renewal.lastRecordedPeriod"] = recorded,
            ["asset.renewal.lastPaidPeriod"] = recorded,
            ["asset.renewal.openPeriodNumber"] = FactValue.Null,
            [ScopeField] = FactValue.OfText("ENGINE_MANAGED"),
            ["asset.renewalInstruction.code"] = FactValue.OfText("ASK"),
            ["asset.renewalInstruction.fromPeriod"] = FactValue.Null,
            ["asset.renewalInstruction.source"] = FactValue.OfText("DEFAULT"),
        };
        if (filingType == "EP-PAT-EPCT")
        {
            facts["asset.parent.filingTypeCode"] = facts["asset.parentChain.firstApplication.filingTypeCode"] = FactValue.OfText("WO-PAT-PCT");
            facts["asset.parent.dates.filing"] = FactValue.OfDate(first);
            facts["asset.dates.nationalPhaseEntry"] = FactValue.OfDate(entered);
            facts["asset.dates.earliestPriority"] = FactValue.Null;
            facts[PriorityClaim] = FactValue.OfText("NONE");
        }

        change?.Invoke(facts);
        return Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = "pending", TypeCode = action, BaseDate = on },
            Facts = FactSnapshot.Create(facts),
            Rules = tree.Rules.Select(rule => CompiledRule.Compile(rule.Document!)).ToList(),
            Calendars = tree.Calendars,
            Parameters = tree.Parameters,
            Catalog = tree.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "authored" },
            AsOf = on,
            CalendarKnownAt = Instant.FromUtc(2026, 12, 9, 0, 0),
            OpenBlocks = [],
        });
    }

    private static List<string> RuleFiles() =>
        Directory.EnumerateFiles(Path.Combine(Authored, "rules"), "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();

    private static JsonObject Read(string file) => JsonNode.Parse(File.ReadAllText(file))!.AsObject();

    /// <summary>Assembles into <c>tree/</c> of <paramref name="output"/> and adds the golden cases of the curated and the authored rules.</summary>
    private static string Assemble(TempContent output)
    {
        // Their catalog holds only stage codes, which assemble takes from a curated catalog, not from a draft one.
        var content = Path.Combine(output.Root, "content");
        foreach (var folder in new[] { "calendars", "catalog", "parameters", "signal-map", "rules" })
        {
            TempContent.CopyFolder(Path.Combine(RepoContent.Root, folder), Path.Combine(content, folder));
        }

        TempContent.CopyFolder(Path.Combine(Authored, "catalog"), Path.Combine(content, "catalog"));
        var drafts = Path.Combine(output.Root, "drafts");
        TempContent.CopyFolder(Path.Combine(RepoContent.Root, "drafts", "catalog"), Path.Combine(drafts, "catalog"));
        TempContent.CopyFolder(Path.Combine(Authored, "rules"), Path.Combine(drafts, "rules"));
        var tree = Path.Combine(output.Root, "tree");

        var run = Cli.Run("assemble", content, "--drafts", drafts, "--out", tree, "--updatable-field", "asset.dates.expiry");

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        TempContent.CopyFolder(Path.Combine(RepoContent.Root, "golden"), Path.Combine(tree, "golden"));
        TempContent.CopyFolder(Path.Combine(Authored, "golden"), Path.Combine(tree, "golden"));
        return tree;
    }

    [GeneratedRegex(@"^\| (AN-\d{2}) \|", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex GapRow();
}
