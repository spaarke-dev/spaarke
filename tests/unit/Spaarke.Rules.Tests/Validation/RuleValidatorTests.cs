using System.Text.Json.Nodes;
using System.Reflection;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Canonical;
using Spaarke.Rules.Tests.Model;
using Spaarke.Rules.Validation;
using Xunit;

namespace Spaarke.Rules.Tests.Validation;

/// <summary>
/// The validator's contract (task 105, FR-01): every diagnostic code has a must-fire and a must-not-fire case, valid 001 examples
/// are clean, invalid ones give their code, and the findings are stable.
/// </summary>
public class RuleValidatorTests
{
    // ── Every code, both directions ──────────────────────────────────────────────────────────────────────────────────────

    public static IEnumerable<object[]> FireRows() => ValidatorCases.FireRows();

    public static IEnumerable<object[]> QuietRows() => ValidatorCases.QuietRows();

    [Theory(DisplayName = "Must fire: the case breaks one rule and the validator reports that code at that pointer")]
    [MemberData(nameof(FireRows))]
    public void MustFire(string id)
    {
        var testCase = ValidatorCases.ById[id];

        var report = testCase.Run();

        var found = report.Of(testCase.Code).ToList();
        Assert.True(found.Count > 0, "expected " + testCase.Code + " but got:" + Environment.NewLine + ValidatorTestSupport.Describe(report));
        if (testCase.Pointer != "*")
        {
            Assert.True(
                found.Any(d => d.Pointer == testCase.Pointer),
                "expected " + testCase.Code + " at " + testCase.Pointer + " but got at: " + string.Join(", ", found.Select(d => d.Pointer)));
        }
    }

    [Fact(DisplayName = "405ad: each code a trigger list may not name is refused once, by name, with the codes the list may name")]
    public void ARefusedCodeOfAList_IsNamed()
    {
        var one = ValidatorCases.ById["RV029 fires: a next-fee rule whose list also names the Action of an abandoned fee"].Run().Of(DiagnosticCodes.TriggerListNotAllowed).ToList();
        var two = ValidatorCases.ById["RV029 fires: a CycleSchedule whose due Task type records no paid or filed Action"].Run().Of(DiagnosticCodes.TriggerListNotAllowed).ToList();
        var noMember = ValidatorCases.ById["RV029 fires: a list where the due Task type has no notPayableAction"].Run().Of(DiagnosticCodes.TriggerListNotAllowed).ToList();

        var refused = Assert.Single(one);
        foreach (var part in new[] { "'US.PAT.FEE.DECLINED'", "'PAT.MAINT.FEE'", "US.PAT.FEE.PAID", "US.PAT.FEE.NOT_PAYABLE" })
        {
            Assert.Contains(part, refused.Message, StringComparison.Ordinal);
        }

        Assert.Equal(["/match/trigger/0", "/match/trigger/1"], two.Select(d => d.Pointer));
        Assert.Contains("notPayableAction", Assert.Single(noMember).Message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Must not fire: the neighbouring valid case does not report the code")]
    [MemberData(nameof(QuietRows))]
    public void MustNotFire(string id)
    {
        var testCase = ValidatorCases.ById[id];

        var report = testCase.Run();

        Assert.False(report.Has(testCase.Code), "did not expect " + testCase.Code + " but got:" + Environment.NewLine + ValidatorTestSupport.Describe(report));
    }

    [Fact(DisplayName = "Every constant of DiagnosticCodes is in the catalog All, once, with a unique RVnnn code")]
    public void EveryCodeIsListed()
    {
        var constants = typeof(DiagnosticCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);

        Assert.Equal(constants.Values.Order(StringComparer.Ordinal), DiagnosticCodes.All.Select(c => c.Code).Order(StringComparer.Ordinal));
        Assert.Equal(DiagnosticCodes.All.Count, DiagnosticCodes.All.Select(c => c.Code).Distinct(StringComparer.Ordinal).Count());
        Assert.All(DiagnosticCodes.All, c =>
        {
            Assert.Matches("^RV[0-9]{3}$", c.Code);
            Assert.Equal(constants[c.Name], c.Code);
            Assert.False(string.IsNullOrWhiteSpace(c.Summary));
        });
        Assert.Equal(DiagnosticCodes.All.Select(c => c.Code).Order(StringComparer.Ordinal), DiagnosticCodes.All.Select(c => c.Code));
    }

    [Fact(DisplayName = "Every diagnostic code has at least one must-fire and one must-not-fire case")]
    public void EveryCodeHasBothKindsOfCase()
    {
        foreach (var info in DiagnosticCodes.All)
        {
            Assert.True(ValidatorCases.All.Any(c => c.Code == info.Code && c.Fires), info.Code + " has no must-fire case");
            Assert.True(ValidatorCases.All.Any(c => c.Code == info.Code && !c.Fires), info.Code + " has no must-not-fire case");
        }

        Assert.All(ValidatorCases.All, c => Assert.NotNull(DiagnosticCodes.Find(c.Code)));
        Assert.Equal(ValidatorCases.All.Count, ValidatorCases.ById.Count);
    }

    // ── The 001 examples ─────────────────────────────────────────────────────────────────────────────────────────────────

    public static IEnumerable<object[]> ValidExamples() => RuleTestContent.ValidRuleExampleRows();

    [Theory(DisplayName = "A valid 001 example gives no errors with no reference data")]
    [MemberData(nameof(ValidExamples))]
    public void ValidExampleHasNoErrors(string file)
    {
        var report = RuleValidator.Validate(RuleTestContent.ReadExample(file));

        Assert.True(report.Errors.All(d => IsRefusedFlag(file, d)), ValidatorTestSupport.Describe(report));
    }

    /// <summary>
    /// The Helios example shows every cycle parameter, so it sets the service-start flag: schema-valid, and refused with RV069 (task 405i). That
    /// is the only error a valid example may have, and only this one.
    /// </summary>
    private static bool IsRefusedFlag(string file, RuleDiagnostic finding) =>
        file == "rule.valid.cycle-schedule-helios.json" && finding.Code == DiagnosticCodes.CycleServiceStartRefused;

    [Fact(DisplayName = "405i: RV069 is an error at both stages, names the rule and the flag, and is the only finding the flag adds; the typed flag set to false is not refused")]
    public void ServiceStartFlagIsRefused()
    {
        var rule = ValidatorTestSupport.Example("rule.valid.cycle-schedule.json");
        var refs = ReferenceFixtures.For(rule, []);
        foreach (var stage in new[] { RuleValidationStage.Load, RuleValidationStage.Publish })
        {
            Assert.Empty(ValidatorTestSupport.Validate(rule, refs.Context(stage)).Diagnostics);

            var flagged = rule.DeepClone().AsObject();
            flagged["cycle"]!["paidOtherChannelBeforeServiceStart"] = true;
            var finding = Assert.Single(ValidatorTestSupport.Validate(flagged, refs.Context(stage)).Diagnostics);
            Assert.Equal("RV069", finding.Code);
            Assert.Equal(ContentSeverity.Error, finding.Severity);
            Assert.Equal("/cycle/paidOtherChannelBeforeServiceStart", finding.Pointer);
            Assert.Equal(rule["ruleKey"]!.GetValue<string>(), finding.RuleKey);
        }

        var cycle = RuleJson.Parse(rule.ToJsonString()).Cycle!;
        Assert.False(cycle.PaidOtherChannelBeforeServiceStart);
        Assert.Null(RuleValidator.ServiceStartRefusal(cycle));
        Assert.Null(RuleValidator.ServiceStartRefusal(null));
        Assert.NotNull(RuleValidator.ServiceStartRefusal(cycle with { PaidOtherChannelBeforeServiceStart = true }));
    }

    [Fact(DisplayName = "405al: every date field a derivation may write is refused as the bound of a cycle, whatever the list of such fields holds")]
    public void ACycleBoundOnTheAllowListIsRefused()
    {
        var rule = ValidatorTestSupport.Example("rule.valid.cycle-schedule.json");
        rule["cycle"]!["until"] = JsonEdit.Parse("""{ "kind": "assetDate", "fact": "asset.dates.publication", "period": "P20Y" }""");
        rule["cycle"]!["firstTermOnOrAfter"] = "asset.dates.publication";

        Assert.Empty(ValidatorTestSupport.Validate(rule, new RuleValidationContext { UpdatableFields = ["asset.dates.expiry"] }).Diagnostics);
        var refused = ValidatorTestSupport.Validate(rule, new RuleValidationContext { UpdatableFields = ["asset.dates.publication"] });
        Assert.Equal([("RV081", "/cycle/firstTermOnOrAfter"), ("RV081", "/cycle/until/fact")], refused.Errors.Select(e => (e.Code, e.Pointer)));
    }

    [Theory(DisplayName = "A valid 001 example gives no findings at all against reference data built to fit it, at the publish stage")]
    [MemberData(nameof(ValidExamples))]
    public void ValidExampleIsCleanAtPublish(string file)
    {
        var rule = ValidatorTestSupport.Example(file);
        var context = ReferenceFixtures.For(rule, []).Context(RuleValidationStage.Publish);

        var report = ValidatorTestSupport.Validate(rule, context);

        // A migrated or helios draft with no sources would warn; every 001 example cites its authority.
        // The Helios draft example cites no authority yet, which publish refuses: that finding is right, and the only one allowed.
        Assert.True(report.Diagnostics.All(d => d.Code == DiagnosticCodes.SourcesMissing || IsRefusedFlag(file, d)), ValidatorTestSupport.Describe(report));
    }

    /// <summary>The code each invalid 001 rule example must produce. A new invalid example has to be added here.</summary>
    private static readonly Dictionary<string, string> InvalidExampleCodes = new(StringComparer.Ordinal)
    {
        ["rule.invalid.reserved-plus-business-days.json"] = DiagnosticCodes.ReservedOperator,
        ["rule.invalid.unknown-property.json"] = DiagnosticCodes.SchemaViolation,
        ["rule.invalid.unknown-stage.json"] = DiagnosticCodes.SchemaViolation,
        ["rule.invalid.inferred-group-auto-close.json"] = DiagnosticCodes.ClosureGroupInvalid,
        ["rule.invalid.two-offsets.json"] = DiagnosticCodes.StepRepeated,
        ["rule.invalid.label-in-test-value.json"] = DiagnosticCodes.PatternViolation,
        ["rule.invalid.verified-assurance.json"] = DiagnosticCodes.SchemaViolation,
        ["rule.invalid.reserved-action-fact-date.json"] = DiagnosticCodes.ReservedAnchorKind,
        ["rule.invalid.external-email-auto.json"] = DiagnosticCodes.OutcomeGateInvalid,
        ["rule.invalid.non-canonical-period.json"] = DiagnosticCodes.PatternViolation,
        ["rule.invalid.missing-roll.json"] = DiagnosticCodes.FormulaRollCount,
        ["rule.invalid.cycle-without-until.json"] = DiagnosticCodes.SchemaViolation,
        ["rule.invalid.priority-without-priority.json"] = DiagnosticCodes.PriorityMismatch,
        ["rule.invalid.field-derivation-wrong-outcome.json"] = DiagnosticCodes.OutcomeTypeNotAllowed,
        ["rule.invalid.assignee-law-firm-role.json"] = DiagnosticCodes.SchemaViolation,
        ["rule.invalid.assignees-empty.json"] = DiagnosticCodes.LimitViolation,
    };

    public static IEnumerable<object[]> InvalidExamples() => RuleTestContent.RuleExamples("invalid").Select(f => new object[] { f });

    [Fact(DisplayName = "Every invalid 001 rule example has an expected diagnostic code in this suite")]
    public void EveryInvalidExampleIsMapped()
    {
        var invalid = RuleTestContent.RuleExamples("invalid");

        Assert.NotEmpty(invalid);
        Assert.Equal(invalid.Order(StringComparer.Ordinal), InvalidExampleCodes.Keys.Order(StringComparer.Ordinal));
    }

    [Theory(DisplayName = "An invalid 001 example gives its expected diagnostic code and is not valid")]
    [MemberData(nameof(InvalidExamples))]
    public void InvalidExampleGivesItsCode(string file)
    {
        var report = RuleValidator.Validate(RuleTestContent.ReadExample(file));

        Assert.False(report.IsValid);
        Assert.True(report.Has(InvalidExampleCodes[file]), "expected " + InvalidExampleCodes[file] + " but got:" + Environment.NewLine + ValidatorTestSupport.Describe(report));
    }

    // ── Acceptance: the negative cases ───────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "An unknown catalog code gives the unknown-code diagnostic with its JSON pointer and the rule key")]
    public void UnknownCatalogCodeGivesItsPointer()
    {
        var rule = ValidatorTestSupport.Example("rule.valid.deadline-family.json");
        var context = ReferenceFixtures.For(rule, []).Context();
        JsonEdit.Set(rule, "/members/2/taskType", "PAT.NOT.IN.CATALOG");

        var report = ValidatorTestSupport.Validate(rule, context);

        var finding = Assert.Single(report.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnknownTaskType, finding.Code);
        Assert.Equal(ContentSeverity.Error, finding.Severity);
        Assert.Equal("/members/2/taskType", finding.Pointer);
        Assert.Equal("US-PAT-OA-NONFINAL", finding.RuleKey);
        Assert.Equal("PAT.NOT.IN.CATALOG", finding.Value);
    }

    [Fact(DisplayName = "Task 421: a member or watch assignee map is valid by role code; an empty map is RV004 at its pointer")]
    public void AssigneeMapsAreChecked()
    {
        var member = ValidatorTestSupport.Example("rule.valid.deadline-family.json");
        JsonEdit.Set(member, "/members/1/assignees", JsonNode.Parse("{\"assignedTo\":\"assignedParalegal2\"}"));
        Assert.True(RuleValidator.Validate(member.ToJsonString()).IsValid);

        JsonEdit.Set(member, "/members/1/assignees", new JsonObject());
        var finding = Assert.Single(RuleValidator.Validate(member.ToJsonString()).Diagnostics);
        Assert.Equal(DiagnosticCodes.LimitViolation, finding.Code);
        Assert.Equal("/members/1/assignees", finding.Pointer);

        var watch = ValidatorTestSupport.Example("rule.valid.watch.json");
        JsonEdit.Set(watch, "/watch/assignees", new JsonObject());
        var watchFinding = Assert.Single(RuleValidator.Validate(watch.ToJsonString()).Diagnostics);
        Assert.Equal(DiagnosticCodes.LimitViolation, watchFinding.Code);
        Assert.Equal("/watch/assignees", watchFinding.Pointer);
    }

    [Theory(DisplayName = "Task 421 negative: an assignee role outside the closed set does not load (RV001): a law firm, a column name, a contact id, a fourth slot")]
    [InlineData("{\"assignedTo\":\"assignedLawFirm2\"}")]
    [InlineData("{\"assignedTo\":\"sprk_assignedattorney1\"}")]
    [InlineData("{\"assignedTo2\":\"0b0c2f53-8d2e-4f8b-9a43-3e0d6b0f6c11\"}")]
    [InlineData("{\"assignedTo3\":\"assignedAttorney1\"}")]
    [InlineData("{\"assignedTo\":\"AssignedAttorney1\"}")]
    public void AssigneeRolesAreClosed(string map)
    {
        var member = ValidatorTestSupport.Example("rule.valid.deadline-family.json");
        JsonEdit.Set(member, "/members/0/assignees", JsonNode.Parse(map));

        var report = RuleValidator.Validate(member.ToJsonString());

        Assert.False(report.IsValid);
        Assert.True(report.Has(DiagnosticCodes.SchemaViolation), ValidatorTestSupport.Describe(report));
    }

    [Fact(DisplayName = "A reserved operator is rejected with its diagnostic, its pointer and the rule key")]
    public void ReservedOperatorIsRejected()
    {
        var report = RuleValidator.Validate(RuleTestContent.ReadExample("rule.invalid.reserved-plus-business-days.json"));

        var finding = Assert.Single(report.Of(DiagnosticCodes.ReservedOperator));
        Assert.Equal(ContentSeverity.Error, finding.Severity);
        Assert.Equal("/members/0/formula/1", finding.Pointer);
        Assert.Equal("plusBusinessDays", finding.Value);
        Assert.False(report.IsValid);
    }

    [Fact(DisplayName = "An unknown domain gives RV013 and no other finding")]
    public void UnknownDomainStopsEverythingElse()
    {
        var rule = ValidatorTestSupport.Example("rule.valid.deadline-family.json");
        JsonEdit.Set(rule, "/domain", "Todo");
        JsonEdit.Set(rule, "/ruleKey", "not a key");

        var report = ValidatorTestSupport.Validate(rule);

        var finding = Assert.Single(report.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnknownDomain, finding.Code);
    }

    [Fact(DisplayName = "Text that is not JSON gives one RV001 with no pointer and no rule key")]
    public void MalformedJsonGivesOneSchemaViolation()
    {
        var report = RuleValidator.Validate("{ not json");

        var finding = Assert.Single(report.Diagnostics);
        Assert.Equal(DiagnosticCodes.SchemaViolation, finding.Code);
        Assert.Equal(string.Empty, finding.RuleKey);
    }

    [Fact(DisplayName = "A schema violation still names the rule key when the text has one")]
    public void SchemaViolationNamesTheRuleKey()
    {
        var rule = ValidatorTestSupport.Example("rule.valid.watch.json");
        rule["bogus"] = 1;

        var report = ValidatorTestSupport.Validate(rule);

        Assert.Equal("US-DES-HAGUE-REFUSAL-WINDOW", Assert.Single(report.Diagnostics).RuleKey);
    }

    [Fact(DisplayName = "Missing sources: a warning for a migrated draft at load, an error at publish; an error for an authored draft at load")]
    public void SourcesSeverityFollowsTheStage()
    {
        var migrated = ValidatorTestSupport.Example("rule.valid.deadline-family.json");
        JsonEdit.Set(migrated, "/sources", new System.Text.Json.Nodes.JsonArray());
        var authored = ValidatorTestSupport.Example("rule.valid.watch.json");
        JsonEdit.Set(authored, "/sources", new System.Text.Json.Nodes.JsonArray());

        var atLoad = ValidatorTestSupport.Validate(migrated);
        var atPublish = ValidatorTestSupport.Validate(migrated, new RuleValidationContext { Stage = RuleValidationStage.Publish, Catalog = null });
        var authoredAtLoad = ValidatorTestSupport.Validate(authored);

        Assert.Equal(ContentSeverity.Warning, Assert.Single(atLoad.Of(DiagnosticCodes.SourcesMissing)).Severity);
        Assert.True(atLoad.IsValid);
        Assert.Equal(ContentSeverity.Error, Assert.Single(atPublish.Of(DiagnosticCodes.SourcesMissing)).Severity);
        Assert.Equal(ContentSeverity.Error, Assert.Single(authoredAtLoad.Of(DiagnosticCodes.SourcesMissing)).Severity);
    }

    [Fact(DisplayName = "At publish the missing reference data is reported once per kind, not once per reference")]
    public void MissingReferenceDataIsReportedOncePerKind()
    {
        var rule = ValidatorTestSupport.Example("rule.valid.deadline-family.json");

        var report = ValidatorTestSupport.Validate(rule, new RuleValidationContext { Stage = RuleValidationStage.Publish });

        Assert.Equal(3, report.Of(DiagnosticCodes.ReferenceDataMissing).Count());
    }

    [Fact(DisplayName = "Task 104: calendar ids come from the calendar set; ids alone cannot check a fiction, which at publish is missing data")]
    public void NotificationFiction_NeedsTheCalendarSetAtPublish()
    {
        var rule = ValidatorTestSupport.Example("rule.valid.synthetic-operator-coverage.json");
        var refs = ReferenceFixtures.For(rule, []);
        var idsOnly = new RuleValidationContext
        {
            Stage = RuleValidationStage.Publish,
            Catalog = refs.Catalog,
            Parameters = refs.Parameters,
            CalendarIds = refs.Calendars.CalendarIds,
            UpdatableFields = refs.Fields,
        };

        var withSet = ValidatorTestSupport.Validate(rule, refs.Context(RuleValidationStage.Publish));
        var withIds = ValidatorTestSupport.Validate(rule, idsOnly);

        Assert.Equal(refs.Calendars.CalendarIds, refs.Context().CalendarIds);
        Assert.Empty(withSet.Of(DiagnosticCodes.ReferenceDataMissing));
        var missing = Assert.Single(withIds.Of(DiagnosticCodes.ReferenceDataMissing));
        Assert.Equal("/members/0/formula/1/fiction", missing.Pointer);
        Assert.Empty(withIds.Of(DiagnosticCodes.UnknownCalendar));
    }

    [Fact(DisplayName = "The source name goes onto every finding")]
    public void SourceNameIsCarried()
    {
        var report = RuleValidator.Validate(RuleTestContent.ReadExample("rule.invalid.two-offsets.json"), new RuleValidationContext { Source = "rules/US/PAT/x.json" });

        Assert.All(report.Diagnostics, d => Assert.Equal("rules/US/PAT/x.json", d.Source));
        Assert.StartsWith("rules/US/PAT/x.json#", report.Diagnostics[0].Location, StringComparison.Ordinal);
    }

    // ── Determinism ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "The same input gives the same findings in the same order, whatever the thread culture")]
    [InlineData("rule.invalid.two-offsets.json")]
    [InlineData("rule.invalid.missing-roll.json")]
    [InlineData("rule.invalid.reserved-plus-business-days.json")]
    [InlineData("rule.valid.deadline-family.json")]
    public void FindingsAreStableAcrossRunsAndCultures(string file)
    {
        var json = RuleTestContent.ReadExample(file);

        var first = string.Join("\n", RuleValidator.Validate(json).Diagnostics.Select(d => d.ToString()));
        var second = string.Join("\n", RuleValidator.Validate(json).Diagnostics.Select(d => d.ToString()));
        var turkish = CultureScope.Run("tr-TR", () => string.Join("\n", RuleValidator.Validate(json).Diagnostics.Select(d => d.ToString())));
        var german = CultureScope.Run("de-DE", () => string.Join("\n", RuleValidator.Validate(json).Diagnostics.Select(d => d.ToString())));

        Assert.Equal(first, second);
        Assert.Equal(first, turkish);
        Assert.Equal(first, german);
    }
}
