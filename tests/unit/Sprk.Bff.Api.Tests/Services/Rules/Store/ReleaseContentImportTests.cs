using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Model;
using Spaarke.Rules.Tests.Validation;
using Spaarke.Rules.Validation;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Store;

/// <summary>
/// spaarke-rules-engine-r1 task 405t: a release import judges every rule with the validator of save and publish. The cases are the validator's own
/// table (<see cref="ValidatorCases"/>, linked from Spaarke.Rules.Tests), each posted as a release, so a new code is covered by the case its
/// author must add there.
/// </summary>
public sealed class ReleaseContentImportTests
{
    /// <summary>The must-fire cases whose finding is an error of the validator.</summary>
    private static bool IsErrorCase(ValidatorCase c) => c.Fires && c.Run().Of(c.Code).Any(d => d.Severity == ContentSeverity.Error);

    public static IEnumerable<object[]> ErrorCases() => ValidatorCases.All.Where(IsErrorCase).Select(c => new object[] { c.Id });

    public static IEnumerable<object[]> ReportedCases() => ValidatorCases.All.Where(c => c.Fires && !IsErrorCase(c)).Select(c => new object[] { c.Id });

    public static IEnumerable<object[]> ValidExamples() => RuleTestContent.ValidRuleExampleRows();

    [Theory(DisplayName = "405t (must-fire): a release with content the validator refuses is refused 422 content_invalid with that code, the rule key and the version; nothing is written")]
    [MemberData(nameof(ErrorCases))]
    public async Task AnErrorOfTheValidator_RefusesTheRelease(string id)
    {
        var testCase = ValidatorCases.ById[id];
        var files = testCase.Files();
        var (bundle, manifest) = RulesReleaseFiles.Of(files);
        var rig = new RulesStoreRig();

        var result = await rig.ImportAsync(bundle, manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.Refused);
        AssertNothingWritten(rig);
        if (files.Any(f => !ReleaseAssuranceTiers.IsKnown(JsonNode.Parse(f.Json)!["assurance"]!.GetValue<string>())))
        {
            // The manifest lists every file's tier and its own check accepts the three tiers only, so this content never reaches the validator.
            result.ErrorCode.Should().Be(ReleaseImportErrors.ManifestInvalid);
            return;
        }

        result.ErrorCode.Should().Be("rules.release.content_invalid", result.Detail);
        Sprk.Bff.Api.Api.Rules.RulesEndpoints.StatusOf(result.ErrorCode).Should().Be(422);
        result.Detail!.Split(" | ")[0].Should().MatchRegex("(^| )[1-9][0-9]* validator error\\(s\\): .*\\b" + testCase.Code + "\\b", "the detail starts with the count and the codes");
        AssertNoMessageIsShown(testCase, rig, result);
        var refusals = result.Detail!.Split(" | ").Where(line => line.StartsWith(testCase.Code + " ", StringComparison.Ordinal)).ToList();
        refusals.Should().NotBeEmpty(result.Detail);
        if (files.SingleOrDefault(f => f.Kind == ReleaseArtifactKinds.Rule) is { } rule)
        {
            var written = JsonNode.Parse(rule.Json)!;
            var named = " rule " + written["ruleKey"]!.GetValue<string>() + " v" + written["version"]!.ToJsonString() + " ";
            refusals.Should().OnlyContain(line => line.Contains(named, StringComparison.Ordinal));
        }
    }

    [Fact(DisplayName = "405t: every code the catalog lists as an error has a case that refuses a release")]
    public void EveryErrorCode_IsPosted()
    {
        var posted = ErrorCases().Select(row => ValidatorCases.ById[(string)row[0]].Code).ToHashSet(StringComparer.Ordinal);

        DiagnosticCodes.All.Where(c => c.DefaultSeverity == ContentSeverity.Error).Select(c => c.Code).Should().NotBeEmpty().And.BeSubsetOf(posted);
        posted.Should().Contain(DiagnosticCodes.SourcesMissing, "an authored draft with no citation is an error at every stage");
    }

    [Theory(DisplayName = "405t (must-not-fire): a release whose only finding is a warning or a draft's missing citation imports; the result and the log name the code and the rule")]
    [MemberData(nameof(ReportedCases))]
    public async Task AFindingThatDoesNotRefuse_ImportsAndIsNamed(string id)
    {
        var testCase = ValidatorCases.ById[id];
        var files = testCase.Files();
        var (bundle, manifest) = RulesReleaseFiles.Of(files);
        var rig = new RulesStoreRig();

        var result = await rig.ImportAsync(bundle, manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied, result.Detail);
        var finding = result.Findings.Should().ContainSingle().Subject;
        finding.Code.Should().Be(testCase.Code);
        finding.Severity.Should().Be("warning");
        finding.Count.Should().Be(1);
        finding.Summary.Should().Be(DiagnosticCodes.Find(testCase.Code)!.Summary);
        var keys = files.Where(f => f.Kind == ReleaseArtifactKinds.Rule).Select(f => JsonNode.Parse(f.Json)!["ruleKey"]!.GetValue<string>()).ToList();
        finding.RuleKeys.Should().Equal(keys);
        rig.ImportLog.Lines.Should().ContainSingle(line => line.Contains(testCase.Code + " (1) " + string.Join(", ", keys), StringComparison.Ordinal));
        AssertNoMessageIsShown(testCase, rig, result);
    }

    [Theory(DisplayName = "405t (must-not-fire): every valid schema example imports with the reference data that fits it, and reports nothing (the one that sets the service-start flag is refused, RV069)")]
    [MemberData(nameof(ValidExamples))]
    public async Task AValidExample_Imports(string file)
    {
        var rule = ValidatorTestSupport.Example(file);
        var (bundle, manifest) = RulesReleaseFiles.Of([new ReleaseFile(ReleaseArtifactKinds.Rule, rule.ToJsonString()), .. ReferenceFixtures.For(rule, []).Files]);

        var result = await new RulesStoreRig().ImportAsync(bundle, manifest);

        if (rule["cycle"]?["paidOtherChannelBeforeServiceStart"] is not null)
        {
            RulesReleaseFiles.OnlyRefusalOf(result).Should().StartWith("RV069 ");
            return;
        }

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied, result.Detail);
        result.Findings.Should().BeEmpty();
    }

    [Theory(DisplayName = "405t: each committed release under content/docketing/releases imports; the two full drafts report the missing citation of 1,445 migrated drafts, the other two report nothing")]
    [InlineData("2027.Q1-draft", 0)]
    [InlineData("2027.Q1-draft2", 0)]
    [InlineData("2027.Q1-full-draft", 1445)]
    [InlineData("2027.Q1-full-draft2", 1445)]
    public async Task ACommittedRelease_Imports(string versionLabel, int uncitedDrafts)
    {
        var (bundle, manifest) = RulesReleaseFiles.Committed(versionLabel);
        var rig = new RulesStoreRig();

        var result = await rig.ImportAsync(bundle, manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied, result.Detail);
        result.VersionLabel.Should().Be(versionLabel);
        if (uncitedDrafts == 0)
        {
            result.Findings.Should().BeEmpty();
            rig.ImportLog.Lines.Should().NotContain(line => line.StartsWith("Warning", StringComparison.Ordinal));
            return;
        }

        var finding = result.Findings.Should().ContainSingle().Subject;
        finding.Code.Should().Be("RV026");
        finding.Count.Should().Be(uncitedDrafts);
        finding.RuleKeys.Should().HaveCount(ReleaseBundleReader.MaxProblems).And.OnlyHaveUniqueItems();
        rig.ImportLog.Lines.Should().ContainSingle(line => line.StartsWith("Warning", StringComparison.Ordinal))
            .Which.Should().Contain("RV026 (" + uncitedDrafts + ") ").And.EndWith(string.Join(", ", finding.RuleKeys), "the log carries codes and rule keys only");
    }

    [Fact(DisplayName = "405t: the committed releases tested are all the committed releases")]
    public void EveryCommittedRelease_HasAResult()
    {
        var tested = typeof(ReleaseContentImportTests).GetMethod(nameof(ACommittedRelease_Imports))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false).Cast<InlineDataAttribute>().Select(a => (string)a.GetData(null!).Single()[0]);

        RulesReleaseFiles.CommittedVersionLabels().Should().BeEquivalentTo(tested);
    }

    public static IEnumerable<object[]> AssetFieldsOnTheList() =>
        FieldAllowList.Fields.Where(f => f.Target == FieldTarget.IpRight).Select(f => new object[] { f.Key });

    [Theory(DisplayName = "405t (must-not-fire): an UpdateField on an asset field of the server's list imports (a field of the engine event is held_change_unsafe, K3)")]
    [MemberData(nameof(AssetFieldsOnTheList))]
    public async Task AFieldOnTheServersList_Imports(string field)
    {
        var (bundle, manifest) = RulesReleaseFiles.Of(OneUpdateFieldOf(field));

        var result = await new RulesStoreRig().ImportAsync(bundle, manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied, result.Detail);
        result.Findings.Should().BeEmpty();
    }

    [Theory(DisplayName = "405t (must-fire): an UpdateField on a field outside the server's list is refused, whatever the build was told to allow; nothing is written (a rule names a fact path, so a column name is RV003)")]
    [InlineData("asset.dates.grant", "RV056")]
    [InlineData("asset.dates.expiryx", "RV056")]
    [InlineData("sprk_duedate", "RV003")]
    public async Task AFieldOutsideTheServersList_IsRefused(string field, string code)
    {
        var files = OneUpdateFieldOf(field);
        var rig = new RulesStoreRig();
        var (bundle, manifest) = RulesReleaseFiles.Of(files);

        var result = await rig.ImportAsync(bundle, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.ContentInvalid);
        RulesReleaseFiles.OnlyRefusalOf(result).Should().StartWith(code + " rule US-PAT-GRANT-FIELDS v1 ");
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "405t: one refused rule among a release's good ones refuses the whole release, and only that rule is named")]
    public async Task OneRefusedRule_RefusesTheWholeRelease()
    {
        var rig = new RulesStoreRig();
        var (bundle, manifest) = RulesReleaseFiles.WithRule("US-TM-RENEWAL", rule => rule["cycle"]!["dueTaskType"] = "TM.NO.SUCH.TASK");

        var result = await rig.ImportAsync(bundle, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.ContentInvalid);
        RulesReleaseFiles.OnlyRefusalOf(result).Should().StartWith("RV051 rule US-TM-RENEWAL v1 ").And.NotContain("TM.NO.SUCH.TASK", "a finding's message can quote content");
        rig.ImportLog.Lines.Should().ContainSingle().Which.Should().Contain("RV051").And.NotContain("TM.NO.SUCH.TASK");
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "405t: a release with more refusals than one answer names is refused with their count, every code, and the first 20")]
    public async Task ManyRefusals_AreLimited()
    {
        var (bundle, manifest) = RulesReleaseFiles.Of(
        [
            .. Watches(25, (rule, i) =>
            {
                rule["sources"] = new JsonArray();
                if (i == 25)
                {
                    rule["slot"] = "NOT A SLOT";
                }
            }),
            .. ReferenceFixtures.For(ValidatorTestSupport.Example("rule.valid.watch.json"), []).Files,
        ]);

        var result = await new RulesStoreRig().ImportAsync(bundle, manifest);

        var lines = result.Detail!.Split(" | ");
        lines[0].Should().Be("26 validator error(s): RV026, RV003");
        lines.Skip(1).Should().HaveCount(ReleaseBundleReader.MaxProblems).And.OnlyContain(line => line.StartsWith("RV026 ", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "405t: in a bundle that does not load, what the reader could not load is named before the validator's lines, so a broken catalog is named beside more than 20 of them")]
    public async Task ABrokenCatalog_IsNamedBesideManyRefusals()
    {
        var reference = ReferenceFixtures.For(ValidatorTestSupport.Example("rule.valid.watch.json"), []).Files.ToList();
        var catalog = reference.FindIndex(f => f.Kind == ReleaseArtifactKinds.Catalog);
        var broken = JsonNode.Parse(reference[catalog].Json)!;
        broken["actionTypes"] = "none";
        reference[catalog] = reference[catalog] with { Json = broken.ToJsonString() };
        var (bundle, manifest) = RulesReleaseFiles.Of([.. Watches(25, (rule, _) => rule["slot"] = "NOT A SLOT"), .. reference]);
        var rig = new RulesStoreRig();

        var result = await rig.ImportAsync(bundle, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.ContentInvalid);
        var lines = result.Detail!.Split(" | ");
        lines[0].Should().Be("The bundle does not load; 1 problem(s), 25 validator error(s): RV003");
        lines[1].Should().StartWith("catalog/").And.Contain("actionTypes");
        lines.Skip(2).Should().HaveCount(ReleaseBundleReader.MaxProblems - 1).And.OnlyContain(line => line.StartsWith("RV003 ", StringComparison.Ordinal));
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "405t: a rule key is shown without control characters and at most 64 characters long, in the refusal, in a repair's findings and in the log")]
    public async Task ARuleKey_IsShownCleanAndCapped()
    {
        var written = "US-TM-\r\nWarning forged\u001b\u202e\u2028" + new string('X', 500);
        var shown = ("US-TM-Warning forged" + new string('X', 500))[..64] + "...";
        var release = RulesReleaseFiles.WithRule("US-TM-RENEWAL", rule => rule["ruleKey"] = written);

        var refused = await new RulesStoreRig().ImportAsync(release.Bundle, release.Manifest);

        refused.ErrorCode.Should().Be(ReleaseImportErrors.ContentInvalid);
        refused.Detail!.Split(" | ").Skip(1).Should().NotBeEmpty().And.OnlyContain(line => line.StartsWith("RV003 rule " + shown + " v1 ", StringComparison.Ordinal));
        AssertNoControlCharacter(refused.Detail);

        var rig = new RulesStoreRig();
        await StoreAsAppliedAsync(rig, release);
        rig.ImportLog.Lines.Clear();
        var repaired = await rig.ImportAsync(release.Bundle, release.Manifest);

        repaired.Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied, repaired.Detail);
        repaired.Findings.Should().NotBeEmpty().And.OnlyContain(f => f.RuleKeys.SequenceEqual(new[] { shown }));
        rig.ImportLog.Lines.Should().Contain(line => line.Contains(shown, StringComparison.Ordinal));
        rig.ImportLog.Lines.ToList().ForEach(AssertNoControlCharacter);
    }

    [Fact(DisplayName = "405t: the held-change refusal shows a rule key without control characters and capped too")]
    public async Task ARuleKey_InTheHeldChangeRefusal_IsShownCleanAndCapped()
    {
        var files = OneUpdateFieldOf("sprk_finalduedate").ToList();
        var rule = JsonNode.Parse(files[0].Json)!;
        rule["ruleKey"] = "US-\n" + new string('X', 500);
        files[0] = files[0] with { Json = rule.ToJsonString() };
        var (bundle, manifest) = RulesReleaseFiles.Of(files);

        var result = await new RulesStoreRig().ImportAsync(bundle, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.HeldChangeUnsafe);
        result.Detail.Should().Contain("(rule US-" + new string('X', 61) + "... v1)");
        AssertNoControlCharacter(result.Detail!);
    }

    [Theory(DisplayName = "405t: a retired release, and a row whose content hash cannot be read, answer with their own code before the content is judged; nothing is written")]
    [InlineData(true, "rules.release.retired")]
    [InlineData(false, "rules.release.store_unavailable")]
    public async Task TheStoredRowAnswersBeforeTheContent(bool retired, string code)
    {
        var release = RefusedRelease("RV051");
        var rig = new RulesStoreRig();
        rig.RuleSets.Add(retired
            ? RulesStoreRig.ReleaseRow(RulesReleaseFiles.ReleaseId, Spaarke.Rules.Canonical.ContentHash.OfCanonicalBytes(release.Bundle), RulesStoreRig.Now.UtcDateTime, status: 2, state: 1)
            : RulesStoreRig.ReleaseRow(RulesReleaseFiles.ReleaseId, contentHash: null, appliedOn: RulesStoreRig.Now.UtcDateTime));

        var result = await rig.ImportAsync(release.Bundle, release.Manifest);

        result.ErrorCode.Should().Be(code, result.Detail);
        rig.RuleSets.Writes.Should().Be(0);
        rig.StoredFileRows().Should().BeEmpty();
    }

    [Theory(DisplayName = "405t (repair, must-not-fire): the applied release posted again is not refused for a rule the validator now refuses: lost files are put back, the after-apply step runs, and the error is returned with its severity and logged")]
    [InlineData("RV051")]
    [InlineData("RV069")]
    public async Task TheAppliedReleaseAgain_IsRepairedAndReportsTheError(string code)
    {
        var handler = new RecordingReleaseHandler();
        var rig = new RulesStoreRig(handlers: handler);
        var release = RefusedRelease(code);
        await StoreAsAppliedAsync(rig, release);
        var ruleSetWrites = rig.RuleSets.Writes;
        rig.ImportLog.Lines.Clear();

        var result = await rig.ImportAsync(release.Bundle, release.Manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied, result.Detail);
        var finding = result.Findings.Should().ContainSingle().Subject;
        (finding.Code, finding.Severity, finding.Count).Should().Be((code, "error", 1));
        finding.RuleKeys.Should().Equal("US-TM-RENEWAL");
        finding.Summary.Should().Be(DiagnosticCodes.Find(code)!.Summary, "a finding's message can quote content");
        rig.ImportLog.Lines.Should().ContainSingle(line => line.StartsWith("Warning", StringComparison.Ordinal) && line.EndsWith(code + " (1) US-TM-RENEWAL", StringComparison.Ordinal));
        rig.StoredFileRows().Should().HaveCount(2, "the bundle and the manifest are back");
        rig.RuleSets.Writes.Should().Be(ruleSetWrites, "a repair never writes the release row");
        handler.Calls.Should().HaveCount(2, "once for the apply, once for the repair");
    }

    [Fact(DisplayName = "405t (repair, must-not-fire): the applied release posted again in another format is the same content: it is repaired, not refused")]
    public async Task TheAppliedReleaseReformatted_IsRepaired()
    {
        var rig = new RulesStoreRig();
        var release = RefusedRelease("RV051");
        await StoreAsAppliedAsync(rig, release);
        var reformatted = System.Text.Encoding.UTF8.GetBytes(JsonNode.Parse(release.Bundle)!.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        reformatted.Should().NotEqual(release.Bundle, "the control: other bytes");

        var result = await rig.ImportAsync(reformatted, release.Manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied, result.Detail);
        result.Findings.Should().ContainSingle().Which.Severity.Should().Be("error");
        rig.StoredFileRows().Should().HaveCount(2, "the bundle and the manifest are back");
    }

    [Fact(DisplayName = "405t (repair, must-fire): the applied release's id with any other content is judged in full: refused, and nothing is written")]
    public async Task TheAppliedReleaseWithOtherContent_IsRefused()
    {
        var rig = new RulesStoreRig();
        await StoreAsAppliedAsync(rig, RefusedRelease("RV051"));
        var ruleSetWrites = rig.RuleSets.Writes;
        var (bundle, manifest) = RulesReleaseFiles.WithRule("US-TM-RENEWAL", rule => rule["cycle"]!["dueTaskType"] = "TM.NO.SUCH.TASL");

        var result = await rig.ImportAsync(bundle, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.ContentInvalid);
        RulesReleaseFiles.OnlyRefusalOf(result).Should().StartWith("RV051 rule US-TM-RENEWAL v1 ");
        rig.RuleSets.Writes.Should().Be(ruleSetWrites);
        rig.StoredFileRows().Should().BeEmpty();
    }

    [Fact(DisplayName = "405t (repair, must-fire): a staged release was never applied, so the same content again is judged as an import")]
    public async Task AStagedReleaseAgain_IsRefused()
    {
        var rig = new RulesStoreRig();
        var release = RefusedRelease("RV051");
        await StoreAsAppliedAsync(rig, release);
        rig.RuleSets.Only()["statuscode"] = new OptionSetValue(RuleSetService.RuleSetDraft);
        var ruleSetWrites = rig.RuleSets.Writes;

        var result = await rig.ImportAsync(release.Bundle, release.Manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.ContentInvalid);
        rig.RuleSets.Writes.Should().Be(ruleSetWrites);
        rig.StoredFileRows().Should().BeEmpty();
    }

    [Fact(DisplayName = "405i (must-fire): a release with two versions of one cycle rule is refused 422 cycle_rule_versions, by key, and nothing is written")]
    public async Task TwoVersionsOfACycleRule_AreRefused()
    {
        var (bundle, manifest) = RulesReleaseFiles.Of(TwoVersionsOf("rule.valid.cycle-schedule.json"));
        var rig = new RulesStoreRig();

        var result = await rig.ImportAsync(bundle, manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.CycleRuleVersions, result.Detail);
        result.Detail.Should().Contain("(rule US-PAT-MAINTENANCE)");
        RulesEndpoints.StatusOf(result.ErrorCode).Should().Be(422);
        AssertNothingWritten(rig);
    }

    [Fact(DisplayName = "405i (must-not-fire): two versions of a rule without a cycle import")]
    public async Task TwoVersionsOfAnotherRule_Import()
    {
        var (bundle, manifest) = RulesReleaseFiles.Of(TwoVersionsOf("rule.valid.watch.json"));

        var result = await new RulesStoreRig().ImportAsync(bundle, manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.Applied, result.Detail);
    }

    [Fact(DisplayName = "405i (must-not-fire): the applied release is repaired with the two versions of a cycle rule it was applied with")]
    public async Task ARepairWithTwoVersionsOfACycleRule_GoesOn()
    {
        var release = RulesReleaseFiles.Of(TwoVersionsOf("rule.valid.cycle-schedule.json"));
        var rig = new RulesStoreRig();
        await StoreAsAppliedAsync(rig, release);

        var result = await rig.ImportAsync(release.Bundle, release.Manifest);

        result.Outcome.Should().Be(ReleaseImportOutcome.AlreadyApplied, result.Detail);
        rig.StoredFileRows().Should().NotBeEmpty();
    }

    [Theory(DisplayName = "405i (must-fire): the applied release's id posted with a second version of a cycle rule that it was not applied with is no repair: refused, nothing is written")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARepair_DoesNotBringInASecondVersion(bool storedFilesLost)
    {
        var files = TwoVersionsOf("rule.valid.cycle-schedule.json");
        var applied = RulesReleaseFiles.Of(files.Where((_, i) => i != 1));
        var withSecond = RulesReleaseFiles.Of(files);
        var rig = new RulesStoreRig();
        if (storedFilesLost)
        {
            await StoreAsAppliedAsync(rig, applied);
        }
        else
        {
            (await rig.ImportAsync(applied.Bundle, applied.Manifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        }

        var hash = rig.RuleSets.Only()[ReleaseManifestRow.ContentHashColumn];
        var (writes, stored) = (rig.RuleSets.Writes, rig.StoredFileRows().Count());

        var result = await rig.ImportAsync(withSecond.Bundle, withSecond.Manifest);

        result.ErrorCode.Should().Be(ReleaseImportErrors.CycleRuleVersions, result.Detail);
        rig.RuleSets.Writes.Should().Be(writes);
        rig.StoredFileRows().Count().Should().Be(stored);
        rig.RuleSets.Only()[ReleaseManifestRow.ContentHashColumn].Should().Be(hash);
    }

    /// <summary>The example as versions 1 and 2, in force one after the other, and reference data that fits it.</summary>
    private static List<ReleaseFile> TwoVersionsOf(string example)
    {
        var first = ValidatorTestSupport.Example(example);
        var second = ValidatorTestSupport.Example(example);
        first["effective"]!["to"] = "2026-12-31";
        second["version"] = 2;
        second["effective"] = new JsonObject { ["from"] = "2027-01-01" };
        return
        [
            new ReleaseFile(ReleaseArtifactKinds.Rule, first.ToJsonString()), new ReleaseFile(ReleaseArtifactKinds.Rule, second.ToJsonString()),
            .. ReferenceFixtures.For(first, []).Files,
        ];
    }

    /// <summary>The committed release with one rule that a new import refuses with <paramref name="code"/>.</summary>
    private static (byte[] Bundle, byte[] Manifest) RefusedRelease(string code) => code == DiagnosticCodes.CycleServiceStartRefused
        ? RulesReleaseFiles.WithServiceStartFlag("US-TM-RENEWAL")
        : RulesReleaseFiles.WithRule("US-TM-RENEWAL", rule => rule["cycle"]!["dueTaskType"] = "TM.NO.SUCH.TASK");

    /// <summary>
    /// The rig as after <paramref name="release"/> was applied and its files were lost: the committed release is applied, its row gets the content
    /// hash of <paramref name="release"/>, and its stored files are removed.
    /// </summary>
    private static async Task StoreAsAppliedAsync(RulesStoreRig rig, (byte[] Bundle, byte[] Manifest) release)
    {
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        rig.RuleSets.Only()[ReleaseManifestRow.ContentHashColumn] = Spaarke.Rules.Canonical.ContentHash.OfCanonicalBytes(release.Bundle);
        var parent = new StoredFileParent(StoredFileParentKind.RuleSet, RulesStoreRig.RuleSetId);
        foreach (var id in new[] { RulesStoreRig.BundleFileId, RulesStoreRig.ManifestFileId })
        {
            rig.Files.Gateway.Remove(StoredFileSchema.RulesContainer, StoredFileBlobName.Build(rig.Files.TenantId, parent, id)).Should().BeTrue();
            rig.Files.Dataverse.Rows.TryRemove(id, out _).Should().BeTrue();
        }
    }

    /// <summary>The field-derivation example with one outcome, on <paramref name="field"/>, and reference data that fits it.</summary>
    private static IReadOnlyList<ReleaseFile> OneUpdateFieldOf(string field)
    {
        var rule = ValidatorTestSupport.Example("rule.valid.field-derivation.json");
        var kind = FieldAllowList.Find(field)?.ValueKind ?? RuleValueKind.Date;
        var outcome = rule["outcomes"]!.AsArray().Single(o => o!["valueKind"]!.GetValue<string>() == (kind == RuleValueKind.Code ? "code" : "date"))!.DeepClone();
        outcome["field"] = field;
        rule["outcomes"] = new JsonArray(outcome);
        return [new ReleaseFile(ReleaseArtifactKinds.Rule, rule.ToJsonString()), .. ReferenceFixtures.For(rule, []).Files];
    }

    /// <summary>The watch example as versions 1 to <paramref name="count"/>, each with <paramref name="edit"/> applied (given its version).</summary>
    private static IEnumerable<ReleaseFile> Watches(int count, Action<JsonObject, int> edit) => Enumerable.Range(1, count).Select(i =>
    {
        var rule = ValidatorTestSupport.Example("rule.valid.watch.json");
        rule["version"] = i;
        edit(rule, i);
        return new ReleaseFile(ReleaseArtifactKinds.Rule, rule.ToJsonString());
    });

    private static void AssertNoControlCharacter(string text) => text.Any(c => char.IsControl(c) || c is '\u202e' or '\u2028').Should().BeFalse(text);

    /// <summary>A finding's message can quote content: neither the answer nor the log carries one, only the code's summary.</summary>
    private static void AssertNoMessageIsShown(ValidatorCase testCase, RulesStoreRig rig, ReleaseImportResult result)
    {
        var shown = string.Join('\n', rig.ImportLog.Lines.Append(result.Detail ?? string.Empty).Concat(result.Findings.Select(f => f.Summary)));
        foreach (var message in testCase.Run().Of(testCase.Code).Select(d => d.Message))
        {
            message.Should().NotBeEmpty();
            shown.Should().NotContain(message);
        }
    }

    private static void AssertNothingWritten(RulesStoreRig rig)
    {
        rig.RuleSets.Rows.Should().BeEmpty();
        rig.RuleSets.Writes.Should().Be(0);
        rig.Files.Dataverse.Rows.Should().BeEmpty();
        rig.Files.Gateway.Names.Should().BeEmpty();
    }
}
