using System.Reflection;
using System.Text.Json.Nodes;
using Spaarke.Rules.Analysis;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Analysis.Structural;
using Spaarke.Rules.Tests.Canonical;
using Spaarke.Rules.Tests.Model;
using Spaarke.Rules.Tests.Validation;
using Spaarke.Rules.Validation;
using Xunit;

namespace Spaarke.Rules.Tests.Analysis.Deep;

/// <summary>
/// Static analysis II (task 111, FR-08, design 13.3): overlap, gaps, cycles, field-write conflicts and unclosable closure groups across
/// rules. The case table (<see cref="DeepCases"/>) carries a must-fire and a must-not-fire case for every <c>SA2xx</c> check; the tests
/// here match the check id, the source, the rule key, the pointer and the value, never the message.
/// </summary>
public sealed class DeepChecksTests
{
    public static IEnumerable<object[]> FireRows() => DeepCases.FireRows();

    public static IEnumerable<object[]> QuietRows() => DeepCases.QuietRows();

    private static string Describe(AnalysisReport report) =>
        report.Findings.Count == 0 ? "(no findings)" : string.Join(Environment.NewLine, report.Findings.Select(f => f + " {" + f.Value + "}"));

    private static IEnumerable<string> CheckIds(AnalysisReport report) => report.Findings.Select(f => f.CheckId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    // ── The case table ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "A must-fire case reports its check at its source, rule key, pointer and value, and no other check")]
    [MemberData(nameof(FireRows))]
    public void MustFireCaseReportsItsCheckAtItsPointer(string id)
    {
        var testCase = DeepCases.ById[id];

        var report = testCase.Run();

        var where = testCase.Where;
        Assert.True(
            report.Of(testCase.CheckId).Any(f => f.Source == where.Source && f.RuleKey == where.RuleKey && f.Pointer == where.Pointer && (testCase.Value is null || f.Value == testCase.Value)),
            "expected " + testCase.CheckId + " at " + where.Source + "#" + where.Pointer + " of rule '" + where.RuleKey + "' with value '" + testCase.Value + "'; got:" + Environment.NewLine + Describe(report));
        var expected = new[] { testCase.CheckId }.Concat(testCase.Also).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Assert.True(expected.SequenceEqual(CheckIds(report)), "expected exactly the checks [" + string.Join(", ", expected) + "]; got:" + Environment.NewLine + Describe(report));
        Assert.All(report.Findings, f => Assert.Equal(AnalysisChecks.Find(f.CheckId)!.DefaultSeverity, f.Severity));
    }

    [Theory(DisplayName = "A must-not-fire case does not report its check, and nothing else beyond the expected neighbours")]
    [MemberData(nameof(QuietRows))]
    public void MustNotFireCaseIsQuiet(string id)
    {
        var testCase = DeepCases.ById[id];

        var report = testCase.Run();

        Assert.False(report.Has(testCase.CheckId), testCase.CheckId + " must not fire here; got:" + Environment.NewLine + Describe(report));
        var expected = testCase.Also.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Assert.True(expected.SequenceEqual(CheckIds(report)), "expected exactly the checks [" + string.Join(", ", expected) + "]; got:" + Environment.NewLine + Describe(report));
    }

    [Fact(DisplayName = "Every deep check has at least one must-fire and one must-not-fire case, and every case names a registered check")]
    public void EveryCheckHasBothKindsOfCase()
    {
        foreach (var info in DeepChecks.Info)
        {
            Assert.True(DeepCases.All.Any(c => c.CheckId == info.Id && c.Fires), info.Id + " has no must-fire case");
            Assert.True(DeepCases.All.Any(c => c.CheckId == info.Id && !c.Fires), info.Id + " has no must-not-fire case");
        }

        Assert.All(DeepCases.All, c => Assert.NotNull(AnalysisChecks.Find(c.CheckId)));
        Assert.All(DeepCases.All.SelectMany(c => c.Also), id => Assert.NotNull(AnalysisChecks.Find(id)));
        Assert.Equal(DeepCases.All.Count, DeepCases.ById.Count);
    }

    // ── The registry ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "The registry is the structural and the deep family together, each id once, and every id has a case table")]
    public void RegistryJoinsBothFamilies()
    {
        var families = StructuralChecks.Info.Concat(DeepChecks.Info).Select(c => c.Id).Order(StringComparer.Ordinal);

        Assert.Equal(families, AnalysisChecks.All.Select(c => c.Id));
        Assert.Empty(StructuralChecks.Info.Select(c => c.Id).Intersect(DeepChecks.Info.Select(c => c.Id), StringComparer.Ordinal));
        Assert.All(DeepChecks.Info, info => Assert.StartsWith("SA2", info.Id, StringComparison.Ordinal));
        Assert.All(AnalysisChecks.All, info => Assert.True(
            StructuralCases.All.Any(c => c.CheckId == info.Id) || DeepCases.All.Any(c => c.CheckId == info.Id),
            info.Id + " is registered but no case table covers it"));
    }

    [Fact(DisplayName = "Every SAnnn constant of DeepChecks is registered, and every deep id has a constant of the same name")]
    public void ConstantsAndRegistryAgree()
    {
        var constants = typeof(DeepChecks)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);

        Assert.Equal(DeepChecks.Info.Select(c => c.Id).Order(StringComparer.Ordinal), constants.Values.Order(StringComparer.Ordinal));
        Assert.All(DeepChecks.Info, info => Assert.Equal(info.Id, constants[info.Name]));
        Assert.Equal(DeepChecks.Info.Select(c => c.Id).Order(StringComparer.Ordinal), DeepChecks.Info.Select(c => c.Id));
    }

    [Fact(DisplayName = "A deep check's severity can be overridden like any other")]
    public void DeepSeverityCanBeOverridden()
    {
        var fixture = new ReleaseFixture();
        DeepCases.AddCompletionLoop(fixture);
        Assert.True(DeepChecks.Run(fixture.Build()).HasErrors);

        var settings = AnalysisSettings.Create([new KeyValuePair<string, ContentSeverity>(DeepChecks.CompletionActionCycle, ContentSeverity.Warning)]).Value!;
        var report = DeepChecks.Run(fixture.Build(), settings);

        Assert.False(report.HasErrors);
        Assert.Equal(DeepChecks.CompletionActionCycle, Assert.Single(report.Warnings).CheckId);
    }

    // ── The clean release ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "The clean release gives no deep finding, at load and at publish")]
    public void CleanReleaseHasNoDeepFinding()
    {
        Assert.True(DeepChecks.Run(new ReleaseFixture().Build()).IsClean);
        Assert.True(DeepChecks.Run(new ReleaseFixture { Stage = RuleValidationStage.Publish }.Build()).IsClean);
        Assert.True(DeepChecks.Run(new AnalysisInput { Rules = [] }).IsClean);
    }

    [Fact(DisplayName = "The valid 001 rule examples together give no deep finding")]
    public void ValidExamplesTogetherHaveNoDeepFinding()
    {
        var rules = RuleTestContent.ValidRuleExampleRows()
            .Select(row => (string)row[0])
            .Select(file => new AnalysisRuleFile(file, RuleJson.Parse(RuleTestContent.ReadExample(file))))
            .ToList();

        var report = DeepChecks.Run(new AnalysisInput { Rules = rules });

        Assert.True(rules.Count >= 4);
        Assert.True(report.IsClean, Describe(report));
    }

    // ── The acceptance criteria named by the task ────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Acceptance: the task 108 completion-Action loop (a Task whose completion Action re-triggers its own rule) is reported as a cycle")]
    public void CompletionActionLoopIsReportedAsACycle()
    {
        var fixture = new ReleaseFixture();
        DeepCases.AddCompletionLoop(fixture);

        var report = DeepChecks.Run(fixture.Build());

        var finding = Assert.Single(report.Findings);
        Assert.Equal(DeepChecks.CompletionActionCycle, finding.CheckId);
        Assert.Equal(ContentSeverity.Error, finding.Severity);
        Assert.Equal(DeepCases.LoopFile, finding.Source);
        Assert.Equal(DeepCases.LoopKey, finding.RuleKey);
        Assert.Equal("/watch/taskType", finding.Pointer);
        Assert.Equal(DeepCases.LoopAction, finding.Value);
    }

    [Fact(DisplayName = "Acceptance, negative: two Unique rules with disjoint jurisdictions are not reported as overlapping")]
    public void DisjointJurisdictionsDoNotOverlap()
    {
        var fixture = new ReleaseFixture();
        JsonEdit.Set(fixture.Catalog, "/actionTypes/0/scope/offices", JsonEdit.Parse("[\"US\",\"EP\"]"));
        var rival = fixture.Deadline.DeepClone().AsObject();
        JsonEdit.Set(rival, "/ruleKey", JsonEdit.Parse("\"" + DeepCases.CopyKey + "\""));
        JsonEdit.Set(rival, "/scope/offices", JsonEdit.Parse("[\"EP\"]"));
        fixture.AddRule(DeepCases.CopyFile, rival);

        var report = DeepChecks.Run(fixture.Build());

        Assert.Equal(RuleHitPolicy.Unique, RuleJson.Parse(rival.ToJsonString()).HitPolicy);
        Assert.False(report.Has(DeepChecks.UniqueOverlap), Describe(report));
        Assert.True(report.IsClean, Describe(report));

        // The same two rules in one jurisdiction do overlap: the check is live on this fixture.
        JsonEdit.Set(rival, "/scope/offices", JsonEdit.Parse("[\"US\"]"));
        Assert.True(DeepChecks.Run(fixture.Build()).Has(DeepChecks.UniqueOverlap));
    }

    [Fact(DisplayName = "Acceptance, negative: two rules writing the same field on different triggers are not a field-write conflict")]
    public void SameFieldOnDifferentTriggersIsNoConflict()
    {
        var fixture = new ReleaseFixture();
        var other = fixture.Derivation.DeepClone().AsObject();
        JsonEdit.Set(other, "/ruleKey", JsonEdit.Parse("\"US-PAT-GRANT-FIELDS-ALT\""));
        JsonEdit.Set(other, "/slot", JsonEdit.Parse("\"US-PAT-GRANT-FIELDS-ALT\""));
        JsonEdit.Set(other, "/outcomes/0/value", JsonEdit.Parse("\"PENDING\""));
        JsonEdit.Set(other, "/match/trigger", JsonEdit.Parse("\"US.PAT.MAINT_FEE.PAID\""));
        fixture.AddRule("US-PAT-GRANT-FIELDS-ALT.json", other);

        var report = DeepChecks.Run(fixture.Build());

        Assert.False(report.Has(DeepChecks.FieldWriteConflict), Describe(report));

        // On the same trigger they do conflict: the check is live on this fixture.
        JsonEdit.Set(other, "/match/trigger", JsonEdit.Parse("\"US.PAT.GRANTED\""));
        Assert.Equal(2, DeepChecks.Run(fixture.Build()).Of(DeepChecks.FieldWriteConflict).Count());
    }

    // ── Exactness of the overlap decision over the closed test language ──────────────────────────────────────────────────

    public static TheoryData<string, string, string, bool> OverlapRows() => new()
    {
        { "in / in sharing a code", """{ "attr": "asset.x", "test": "in", "values": ["A", "B"] }""", """{ "attr": "asset.x", "test": "in", "values": ["B", "C"] }""", true },
        { "in / in disjoint", """{ "attr": "asset.x", "test": "in", "values": ["A"] }""", """{ "attr": "asset.x", "test": "in", "values": ["B"] }""", false },
        { "in / notIn covering it", """{ "attr": "asset.x", "test": "in", "values": ["A"] }""", """{ "attr": "asset.x", "test": "notIn", "values": ["A"], "matchesNull": true }""", false },
        { "notIn / notIn leave another code", """{ "attr": "asset.x", "test": "notIn", "values": ["A"], "matchesNull": false }""", """{ "attr": "asset.x", "test": "notIn", "values": ["B"], "matchesNull": false }""", true },
        { "notIn matching null / isNull", """{ "attr": "asset.x", "test": "notIn", "values": ["A"], "matchesNull": true }""", """{ "attr": "asset.x", "test": "isNull", "value": true }""", true },
        { "in / isNull (in never matches null)", """{ "attr": "asset.x", "test": "in", "values": ["A"] }""", """{ "attr": "asset.x", "test": "isNull", "value": true }""", false },
        { "isNull false / isNull false", """{ "attr": "asset.x", "test": "isNull", "value": false }""", """{ "attr": "asset.x", "test": "isNull", "value": false }""", true },
        { "isNull true / isNull false", """{ "attr": "asset.x", "test": "isNull", "value": true }""", """{ "attr": "asset.x", "test": "isNull", "value": false }""", false },
        { "bool true / bool false", """{ "attr": "derived.b", "test": "bool", "value": true }""", """{ "attr": "derived.b", "test": "bool", "value": false }""", false },
        { "bool true / isNull false", """{ "attr": "derived.b", "test": "bool", "value": true }""", """{ "attr": "derived.b", "test": "isNull", "value": false }""", true },
        { "date ranges touching at an inclusive day", """{ "attr": "asset.dates.filing", "test": "range", "max": "2020-06-30", "maxInclusive": true }""", """{ "attr": "asset.dates.filing", "test": "range", "min": "2020-06-30", "minInclusive": true }""", true },
        { "date ranges touching at an excluded day", """{ "attr": "asset.dates.filing", "test": "range", "max": "2020-06-30", "maxInclusive": false }""", """{ "attr": "asset.dates.filing", "test": "range", "min": "2020-06-30", "minInclusive": true }""", false },
        { "date ranges one day apart, both exclusive", """{ "attr": "asset.dates.filing", "test": "range", "max": "2020-07-01", "maxInclusive": false }""", """{ "attr": "asset.dates.filing", "test": "range", "min": "2020-06-29", "minInclusive": false }""", true },
        { "date ranges with no whole day between exclusive bounds", """{ "attr": "asset.dates.filing", "test": "range", "max": "2020-06-30", "maxInclusive": false }""", """{ "attr": "asset.dates.filing", "test": "range", "min": "2020-06-29", "minInclusive": false }""", false },
        { "integer range / listed integer inside", """{ "attr": "asset.n", "test": "range", "min": 5, "minInclusive": true, "max": 9, "maxInclusive": true }""", """{ "attr": "asset.n", "test": "in", "values": [7] }""", true },
        { "integer range / listed integer outside", """{ "attr": "asset.n", "test": "range", "min": 5, "minInclusive": true, "max": 9, "maxInclusive": true }""", """{ "attr": "asset.n", "test": "in", "values": [10] }""", false },
        { "integer range / notIn every value of it", """{ "attr": "asset.n", "test": "range", "min": 5, "minInclusive": true, "max": 6, "maxInclusive": true }""", """{ "attr": "asset.n", "test": "notIn", "values": [5, 6], "matchesNull": false }""", false },
        { "integer range / notIn all but one value", """{ "attr": "asset.n", "test": "range", "min": 5, "minInclusive": true, "max": 7, "maxInclusive": true }""", """{ "attr": "asset.n", "test": "notIn", "values": [5, 7], "matchesNull": false }""", true },
        { "integer ranges meeting at the largest exact integer", """{ "attr": "asset.n", "test": "range", "min": 9007199254740991, "minInclusive": true }""", """{ "attr": "asset.n", "test": "range", "max": 9007199254740991, "maxInclusive": true }""", true },
        { "a code against a range (no code is in a range)", """{ "attr": "asset.x", "test": "in", "values": ["A"] }""", """{ "attr": "asset.x", "test": "range", "min": 1, "minInclusive": true }""", false },
        { "tests on different facts never exclude each other", """{ "attr": "asset.x", "test": "in", "values": ["A"] }""", """{ "attr": "asset.y", "test": "in", "values": ["B"] }""", true },
    };

    [Theory(DisplayName = "Overlap is decided exactly over the closed test language")]
    [MemberData(nameof(OverlapRows))]
    public void OverlapIsExact(string name, string testA, string testB, bool overlaps)
    {
        var fixture = new ReleaseFixture();
        JsonEdit.Set(fixture.Deadline, "/match/tests", new JsonArray(JsonNode.Parse(testA)));
        var rival = fixture.Deadline.DeepClone().AsObject();
        JsonEdit.Set(rival, "/ruleKey", JsonEdit.Parse("\"" + DeepCases.CopyKey + "\""));
        JsonEdit.Set(rival, "/match/tests", new JsonArray(JsonNode.Parse(testB)));
        fixture.AddRule(DeepCases.CopyFile, rival);

        var report = DeepChecks.Run(fixture.Build());

        Assert.True(overlaps == report.Has(DeepChecks.UniqueOverlap), name + ": expected overlap " + overlaps + "; got:" + Environment.NewLine + Describe(report));
    }

    [Fact(DisplayName = "A gap names its first uncovered combination by the facts that narrow it")]
    public void GapWitnessNamesTheNarrowingFacts()
    {
        var report = DeepCases.ById["SA211 fires: US pending and EP granted leave US granted and EP pending open"].Run();

        var finding = Assert.Single(report.Of(DeepChecks.CoverageGap));
        Assert.Equal("asset.office.st3Code=EP; asset.status.lifecycle=PENDING", finding.Value);
        Assert.Equal(ContentSeverity.Warning, finding.Severity);
    }

    // ── The cycle-date dimension (R3b-13) ────────────────────────────────────────────────────────────────────────────────

    /// <summary>The CycleSchedule rule and a second key in its slot, the second with one cycle member edited.</summary>
    private static ReleaseFixture CycleRivalFixture(string pointer, string json)
    {
        var fixture = new ReleaseFixture();
        var rival = fixture.Cycle.DeepClone().AsObject();
        JsonEdit.Set(rival, "/ruleKey", JsonEdit.Parse("\"" + DeepCases.CycleRivalKey + "\""));
        JsonEdit.Set(rival, pointer, JsonEdit.Parse(json));
        fixture.AddRule(DeepCases.CycleRivalFile, rival);
        return fixture;
    }

    // One row per member of the SA204 comparison list (CycleDateParameters.Members): each moves the cycle date, so each gives the rival
    // its own cycle-date dimension; the pair is then undecided (SA209), never an overlap (SA201).
    [Theory(DisplayName = "Each cycle member that moves the cycle date gives a second rule key its own cycle-date dimension")]
    [InlineData("/cycle/granularity", "\"designItem\"")]
    [InlineData("/cycle/base", """{ "kind": "actionBaseDate" }""")]
    [InlineData("/cycle/firstTermNumber", "2")]
    [InlineData("/cycle/firstTermOnOrAfter", "\"asset.dates.grant\"")]
    [InlineData("/cycle/firstPeriod", "\"P4Y\"")]
    [InlineData("/cycle/period", "\"P5Y\"")]
    [InlineData("/cycle/until", """{ "kind": "count", "count": 4 }""")]
    [InlineData("/cycle/grace", """{ "period": "P3M", "asTier": true }""")]
    [InlineData("/cycle/endOfMonth", "true")]
    [InlineData("/cycle/roll", """{ "mode": "none" }""")]
    [InlineData("/cycle/termsPerBlock", "5")]
    [InlineData("/cycle/inheritPaidTermsFromParent", "true")]
    public void EachDateMemberSeparatesTheCycleDateDimension(string pointer, string json)
    {
        var report = DeepChecks.Run(CycleRivalFixture(pointer, json).Build());

        Assert.True(report.Has(DeepChecks.OverlapAnalysisIncomplete), pointer + ": " + Describe(report));
        Assert.False(report.Has(DeepChecks.UniqueOverlap), pointer + ": " + Describe(report));
    }

    [Fact(DisplayName = "405al: two stops at the same date with another period after it are two cycle-date dimensions")]
    public void TheStopsPeriodSeparatesTheCycleDateDimension()
    {
        static ReleaseFixture Fixture(string rival)
        {
            var fixture = CycleRivalFixture("/cycle/until", rival);
            JsonEdit.Set(fixture.Cycle, "/cycle/until", JsonEdit.Parse("""{ "kind": "assetDate", "fact": "asset.dates.filing", "period": "P20Y" }"""));
            return fixture;
        }

        var other = DeepChecks.Run(Fixture("""{ "kind": "assetDate", "fact": "asset.dates.filing", "period": "P25Y" }""").Build());
        Assert.True(other.Has(DeepChecks.OverlapAnalysisIncomplete) && !other.Has(DeepChecks.UniqueOverlap), Describe(other));
        var same = DeepChecks.Run(Fixture("""{ "kind": "assetDate", "fact": "asset.dates.filing", "period": "P20Y" }""").Build());
        Assert.True(!same.Has(DeepChecks.OverlapAnalysisIncomplete) && same.Has(DeepChecks.UniqueOverlap), Describe(same));
    }

    [Theory(DisplayName = "405am: another set of terms, or a month end, in the payment after the grant is another cycle-date dimension; the stated default is not")]
    [InlineData(""" "through": "dueDay" """, true)]
    [InlineData(""" "endOfMonth": true """, true)]
    [InlineData(""" "through": "dueDay", "endOfMonth": true """, true)]
    [InlineData(""" "through": "grant" """, false)]
    public void ThePaymentAfterTheGrantSeparatesTheCycleDateDimension(string member, bool separates)
    {
        const string Payment = """{ "mode": "toGrantDate", "dueOffset": "P3M" """;
        var fixture = CycleRivalFixture("/cycle/accumulatedAtGrant", Payment + "," + member + "}");
        JsonEdit.Set(fixture.Cycle, "/cycle/accumulatedAtGrant", JsonEdit.Parse(Payment + "}"));

        var report = DeepChecks.Run(fixture.Build());

        Assert.True(report.Has(DeepChecks.OverlapAnalysisIncomplete) == separates && report.Has(DeepChecks.UniqueOverlap) != separates, Describe(report));
    }

    [Theory(DisplayName = "Each cycle member that does not move the cycle date leaves the two keys on one dimension (an overlap, as before)")]
    [InlineData("/cycle/gate", "\"Confirm\"")]
    [InlineData("/cycle/windowOpenBefore", "\"P3M\"")]
    [InlineData("/cycle/grace/asTier", "false")]
    [InlineData("/cycle/dueTaskType", "\"PAT.MAINT.FEE.B\"")]
    public void TaskMembersDoNotSeparateTheCycleDateDimension(string pointer, string json)
    {
        var report = DeepChecks.Run(CycleRivalFixture(pointer, json).Build());

        Assert.False(report.Has(DeepChecks.OverlapAnalysisIncomplete), pointer + ": " + Describe(report));
        Assert.True(report.Has(DeepChecks.UniqueOverlap), pointer + ": " + Describe(report));
    }

    [Theory(DisplayName = "The cycle-date analysis does not depend on the current culture")]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    public void CycleDateAnalysisDoesNotDependOnTheCulture(string culture)
    {
        var fixture = CycleRivalFixture("/cycle/period", "\"P5Y\"");
        var invariant = CultureScope.Run("", () => DeepChecks.Run(fixture.Build()).Findings.Select(Describe1).ToList());

        var other = CultureScope.Run(culture, () => DeepChecks.Run(fixture.Build()).Findings.Select(Describe1).ToList());

        Assert.NotEmpty(invariant);
        Assert.Equal(invariant, other);
    }

    // ── Determinism ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A release with findings of most deep checks in several files.</summary>
    private static ReleaseFixture BrokenFixture()
    {
        var fixture = new ReleaseFixture();
        DeepCases.AddCompletionLoop(fixture);
        JsonEdit.Set(fixture.Catalog, "/actionTypes/0/scope/offices", JsonEdit.Parse("[\"US\",\"EP\"]"));
        var rival = fixture.Deadline.DeepClone().AsObject();
        JsonEdit.Set(rival, "/ruleKey", JsonEdit.Parse("\"" + DeepCases.CopyKey + "\""));
        JsonEdit.Set(rival, "/scope/offices", JsonEdit.Parse("[\"EP\",\"US\"]"));
        JsonEdit.Set(rival, "/match/tests/0", JsonEdit.Parse("""{ "attr": "asset.status.lifecycle", "test": "in", "values": ["GRANTED", "PENDING"] }"""));
        fixture.AddRule(DeepCases.CopyFile, rival);
        var version2 = fixture.Deadline.DeepClone().AsObject();
        JsonEdit.Set(version2, "/version", JsonEdit.Parse("2"));
        fixture.AddRule(DeepCases.Version2File, version2);
        var writer = fixture.Derivation.DeepClone().AsObject();
        JsonEdit.Set(writer, "/ruleKey", JsonEdit.Parse("\"US-PAT-GRANT-FIELDS-ALT\""));
        JsonEdit.Set(writer, "/slot", JsonEdit.Parse("\"US-PAT-GRANT-FIELDS-ALT\""));
        JsonEdit.Set(writer, "/outcomes/0/value", JsonEdit.Parse("\"PENDING\""));
        fixture.AddRule("US-PAT-GRANT-FIELDS-ALT.json", writer);
        JsonEdit.Set(fixture.Watch, "/watch/lapseAction", JsonEdit.Parse("\"WO.DES.IR.PUBLISHED\""));
        return fixture;
    }

    private static string Describe1(AnalysisFinding finding) =>
        finding.CheckId + "|" + finding.Severity + "|" + finding.Source + "|" + finding.RuleKey + "|" + finding.Pointer + "|" + finding.Value + "|" + finding.Message;

    [Fact(DisplayName = "The order of the rule files does not change the deep report")]
    public void RuleOrderDoesNotChangeTheReport()
    {
        var input = BrokenFixture().Build();
        var reversed = new AnalysisInput { Rules = input.Rules.Reverse().ToList(), Catalog = input.Catalog, Stage = input.Stage };
        var rotated = new AnalysisInput { Rules = input.Rules.Skip(3).Concat(input.Rules.Take(3)).ToList(), Catalog = input.Catalog, Stage = input.Stage };

        var forward = DeepChecks.Run(input).Findings.Select(Describe1).ToList();

        Assert.True(forward.Count >= 8, string.Join(Environment.NewLine, forward));
        Assert.Equal(forward, DeepChecks.Run(reversed).Findings.Select(Describe1));
        Assert.Equal(forward, DeepChecks.Run(rotated).Findings.Select(Describe1));
        Assert.Equal(
            new[] { DeepChecks.UniqueOverlap, DeepChecks.VersionWindowsOverlap, DeepChecks.WatchLapseIsTrigger, DeepChecks.CompletionActionCycle, DeepChecks.FieldWriteConflict }.Order(StringComparer.Ordinal),
            DeepChecks.Run(input).Findings.Select(f => f.CheckId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    [Theory(DisplayName = "The deep report does not depend on the current culture")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    [InlineData("ar-SA")]
    public void ReportDoesNotDependOnTheCulture(string culture)
    {
        var fixture = BrokenFixture();
        var invariant = CultureScope.Run("", () => DeepChecks.Run(fixture.Build()).Findings.Select(Describe1).ToList());

        var other = CultureScope.Run(culture, () => DeepChecks.Run(fixture.Build()).Findings.Select(Describe1).ToList());

        Assert.True(invariant.Count >= 8);
        Assert.Equal(invariant, other);
    }
}
