using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Cli.Commands;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Cli.Tests.Bundle;

/// <summary>
/// Task 213: <c>assemble</c> (curated content plus every migrated draft into one tree, with a coverage report) and
/// <c>build-bundle --allow-uncited-drafts</c> (a migrated draft with no citation runs with a warning; an authored draft does not).
/// </summary>
public sealed class AssembleCommandTests
{
    private const string Trigger = "US.PAT.OA.NONFINAL.MAILED";

    // ---- build-bundle --allow-uncited-drafts --------------------------------------------------------------------------

    [Fact(DisplayName = "213: a migrated draft with no citation stops build-bundle (RV026), and builds with --allow-uncited-drafts as a warning")]
    public void UncitedMigratedDraft_BuildsOnlyWithTheFlag()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", r => r["sources"] = new JsonArray());
        using var refused = new TempFolder();
        using var built = new TempFolder();

        var without = Build(content.Root, refused.Path);
        var with = Build(content.Root, built.Path, UncitedDraftPolicy.Flag);

        without.Exit.Should().Be(ExitCodes.Errors, without.Out);
        without.Out.Should().Contain("error RV026");
        with.Exit.Should().Be(ExitCodes.Ok, with.Out + with.Err);
        with.Out.Should().Contain("warning RV026").And.Contain(UncitedDraftPolicy.Flag);
        File.Exists(Path.Combine(built.Path, BuildBundleCommand.BundleFileName)).Should().BeTrue();
    }

    [Fact(DisplayName = "213 (negative): an authored draft with no citation still stops build-bundle --allow-uncited-drafts")]
    public void UncitedAuthoredDraft_StillStops()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", r =>
        {
            r["sources"] = new JsonArray();
            r["assurance"] = "authored-draft";
            r.Remove("migratedFrom");
            r.Remove("migrationConfidence");
        });
        using var output = new TempFolder();

        var run = Build(content.Root, output.Path, UncitedDraftPolicy.Flag);

        run.Exit.Should().Be(ExitCodes.Errors, run.Out);
        run.Out.Should().Contain("error RV026");
        File.Exists(Path.Combine(output.Path, BuildBundleCommand.BundleFileName)).Should().BeFalse();
    }

    [Fact(DisplayName = "213 (negative): --allow-uncited-drafts relaxes nothing but RV026; any other error still stops the build")]
    public void OtherErrors_StillStop()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", r => r["match"]!["trigger"] = "US.PAT.NOT.IN.THE.CATALOG");
        using var output = new TempFolder();

        var run = Build(content.Root, output.Path, UncitedDraftPolicy.Flag);

        run.Exit.Should().Be(ExitCodes.Errors, run.Out);
    }

    // ---- assemble -------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "213: assemble includes a draft, leaves out superseded, deferred and failing drafts with their reasons, and the tree builds")]
    public void Assemble_AccountsForEveryDraft()
    {
        using var content = TempContent.WithValidRule();
        using var drafts = Drafts();
        using var output = new TempFolder();
        var tree = Path.Combine(output.Path, "tree");

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", tree, "--label", "test-full");

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        var coverage = JsonNode.Parse(File.ReadAllText(Path.Combine(tree, "coverage.json")))!.AsObject();
        coverage["drafts"]!["total"]!.GetValue<int>().Should().Be(5);
        coverage["drafts"]!["included"]!.GetValue<int>().Should().Be(2);
        var rules = coverage["rules"]!.AsArray().Select(r => r!.AsObject()).ToDictionary(r => r["ruleKey"]!.GetValue<string>());
        rules["US-PAT-DRAFT-A"]["included"]!.GetValue<bool>().Should().BeTrue();
        rules["US-PAT-DRAFT-A"]["releasePath"]!.GetValue<string>().Should().Be("rules/US/PAT/US-PAT-DRAFT-A.json");
        rules["US-PAT-DRAFT-WIDE"]["included"]!.GetValue<bool>().Should().BeTrue();
        rules["US-PAT-DRAFT-OLD"]["reason"]!.GetValue<string>().Should().Be("superseded");
        rules["US-PAT-DRAFT-OLD"]["detail"]!.GetValue<string>().Should().Contain("US-PAT-OA-NONFINAL");
        rules["US-PAT-DRAFT-HELD"]["reason"]!.GetValue<string>().Should().Be("deferred-u14");
        rules["US-PAT-DRAFT-BAD"]["reason"]!.GetValue<string>().Should().Be("error-findings");
        rules["US-PAT-DRAFT-BAD"]["findings"]!.AsArray().Select(f => f!.GetValue<string>()).Should().Contain(f => f.StartsWith("error ", StringComparison.Ordinal));

        // The draft catalog entry the curated catalog defines is dropped; the new one is kept.
        var catalog = coverage["catalogs"]!.AsArray().Single()!;
        catalog["kept"]!.GetValue<int>().Should().Be(1);
        catalog["droppedAsCurated"]!.GetValue<int>().Should().Be(1);

        // The curated Action type is widened to the draft rule's office, so the rule can fire; the rule file is unchanged.
        var widening = coverage["scopeWidenings"]!.AsArray().Single()!;
        widening["code"]!.GetValue<string>().Should().Be(Trigger);
        widening["officesAdded"]!.AsArray().Select(o => o!.GetValue<string>()).Should().Equal("CA");
        File.ReadAllText(Path.Combine(tree, "rules", "US", "PAT", "US-PAT-DRAFT-WIDE.json"))
            .Should().Be(File.ReadAllText(Path.Combine(drafts.Root, "rules", "US", "PAT", "US-PAT-DRAFT-WIDE.json")));
        File.ReadAllText(Path.Combine(tree, "coverage.md")).Should().Contain("| Draft rules included | 2 |");

        using var bundle = new TempFolder();
        var build = Cli.Run("build-bundle", tree, "--release-id", "docketing/test/full.1", "--version-label", "test-full", "--out", bundle.Path, UncitedDraftPolicy.Flag);
        build.Exit.Should().Be(ExitCodes.Ok, build.Out + build.Err);
        ReleaseManifest.Parse(File.ReadAllBytes(Path.Combine(bundle.Path, BuildBundleCommand.ManifestFileName))).Artifacts
            .Count(a => a.Kind == ReleaseArtifactKinds.Rule).Should().Be(3);
    }

    [Fact(DisplayName = "405i: assemble leaves out a draft that sets the service-start flag, naming RV069, and includes the same draft without it")]
    public void Assemble_LeavesOutADraftWithTheServiceStartFlag()
    {
        using var content = TempContent.WithValidRule();
        using var drafts = Drafts();
        foreach (var (key, flag) in new[] { ("US-PAT-DRAFT-CYCLE", false), ("US-PAT-DRAFT-CYCLE-FLAG", true) })
        {
            var rule = JsonNode.Parse(File.ReadAllText(RepoContent.Example("rule.valid.cycle-schedule.json")))!.AsObject();
            rule["ruleKey"] = key;
            rule["slot"] = key;
            if (flag)
            {
                rule["cycle"]!["paidOtherChannelBeforeServiceStart"] = true;
            }

            drafts.Write("rules/US/PAT/" + key + ".json", rule.ToJsonString());
        }

        using var output = new TempFolder();
        var tree = Path.Combine(output.Path, "tree");

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", tree, "--label", "test-full");

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        var rules = JsonNode.Parse(File.ReadAllText(Path.Combine(tree, "coverage.json")))!["rules"]!.AsArray().Select(r => r!.AsObject()).ToDictionary(r => r["ruleKey"]!.GetValue<string>());
        rules["US-PAT-DRAFT-CYCLE"]["included"]!.GetValue<bool>().Should().BeTrue(rules["US-PAT-DRAFT-CYCLE"].ToJsonString());
        rules["US-PAT-DRAFT-CYCLE-FLAG"]["included"]!.GetValue<bool>().Should().BeFalse();
        rules["US-PAT-DRAFT-CYCLE-FLAG"]["findings"]!.AsArray().Select(f => f!.GetValue<string>()).Should().Contain(f => f.StartsWith("error RV069 ", StringComparison.Ordinal));
        File.Exists(Path.Combine(tree, "rules", "US", "PAT", "US-PAT-DRAFT-CYCLE-FLAG.json")).Should().BeFalse();
    }

    [Fact(DisplayName = "405ad: assemble includes a next-fee rule with a list of triggers, and widens the scope of each Action it names")]
    public void Cli_AssemblesARuleWithAList()
    {
        const string paid = "US.PAT.TEST.FEE.PAID";
        const string notPayable = "US.PAT.TEST.FEE.NOT_PAYABLE";
        using var content = TempContent.WithValidRule();
        content.AddActionType(paid);
        content.AddActionType(notPayable);
        content.Edit("catalog/US-PAT.json", catalog => catalog["taskTypes"]!.AsArray().Add(JsonNode.Parse($$"""
            { "code": "PAT.TEST.FEE", "label": "Pay the test fee", "category": "maintenance", "completionOutcomes": [
              { "outcome": "Completed", "completionAction": "{{paid}}" }, { "outcome": "NotApplicable" }], "notPayableAction": "{{notPayable}}" }
            """)));
        using var drafts = Drafts();
        var rule = JsonNode.Parse(File.ReadAllText(RepoContent.Example("rule.valid.cycle-schedule.json")))!.AsObject();
        rule["ruleKey"] = "US-PAT-DRAFT-NEXT-FEE";
        rule["slot"] = "US-PAT-DRAFT-NEXT-FEE";
        rule["scope"]!["offices"] = new JsonArray("US", "CA");
        rule["match"]!["trigger"] = new JsonArray(paid, notPayable);
        rule["cycle"]!["dueTaskType"] = "PAT.TEST.FEE";
        drafts.Write("rules/US/PAT/US-PAT-DRAFT-NEXT-FEE.json", rule.ToJsonString());
        using var output = new TempFolder();
        var tree = Path.Combine(output.Path, "tree");

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", tree, "--label", "test-full");

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        var coverage = JsonNode.Parse(File.ReadAllText(Path.Combine(tree, "coverage.json")))!.AsObject();
        var included = coverage["rules"]!.AsArray().Single(r => r!["ruleKey"]!.GetValue<string>() == "US-PAT-DRAFT-NEXT-FEE")!;
        included["included"]!.GetValue<bool>().Should().BeTrue(included.ToJsonString());
        coverage["scopeWidenings"]!.AsArray().Select(w => w!["code"]!.GetValue<string>()).Should().Contain([paid, notPayable]);

        // The bundle built from the tree holds the list as it was written, and loads.
        using var bundle = new TempFolder();
        var build = Cli.Run("build-bundle", tree, "--release-id", "docketing/test/full.1", "--version-label", "test-full", "--out", bundle.Path, UncitedDraftPolicy.Flag);
        build.Exit.Should().Be(ExitCodes.Ok, build.Out + build.Err);
        var load = Spaarke.Rules.Bundles.ReleaseBundleReader.Read(File.ReadAllBytes(Path.Combine(bundle.Path, BuildBundleCommand.BundleFileName)));
        var loaded = load.Content!.Rules.Single(r => r.Document.RuleKey == "US-PAT-DRAFT-NEXT-FEE").Document;
        ((ActionTypeTrigger)loaded.Match.Trigger).Codes.Should().Equal(paid, notPayable);
        load.Content.Catalog.FindTaskType("PAT.TEST.FEE")!.NotPayableActionCode.Should().Be(notPayable);
    }

    [Fact(DisplayName = "4352: assemble stops when a draft writes a field and --updatable-field was not given (RV057), and includes the draft when it was")]
    public void Assemble_WithoutTheFieldAllowList_StopsInsteadOfLeavingDraftsOut()
    {
        using var content = TempContent.WithValidRule();
        using var drafts = Drafts();
        var field = JsonNode.Parse(File.ReadAllText(RepoContent.Example("rule.valid.field-derivation.json")))!.AsObject();
        field["ruleKey"] = "US-PAT-DRAFT-FIELD";
        field["slot"] = "US-PAT-DRAFT-FIELD";
        field["sources"] = new JsonArray();
        field["assurance"] = "migrated-draft";
        field["migratedFrom"] = new JsonArray(9002);
        drafts.Write("rules/US/PAT/US-PAT-DRAFT-FIELD.json", field.ToJsonString());
        var fields = field["outcomes"]!.AsArray().Select(o => o!["field"]?.GetValue<string>()).Where(f => f is not null).Cast<string>().Distinct(StringComparer.Ordinal).ToList();
        using var output = new TempFolder();

        var without = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", Path.Combine(output.Path, "without"), "--label", "test-full");

        without.Exit.Should().Be(ExitCodes.Errors, without.Out + without.Err);
        without.Out.Should().Contain("RV057").And.Contain("No coverage report was written");
        File.Exists(Path.Combine(output.Path, "without", "coverage.json")).Should().BeFalse();

        var with = Cli.Run(["assemble", content.Root, "--drafts", drafts.Root, "--out", Path.Combine(output.Path, "with"), "--label", "test-full", .. fields.SelectMany(f => new[] { "--updatable-field", f })]);

        with.Exit.Should().Be(ExitCodes.Ok, with.Out + with.Err);
        var coverage = JsonNode.Parse(File.ReadAllText(Path.Combine(output.Path, "with", "coverage.json")))!.AsObject();
        var draft = coverage["rules"]!.AsArray().Select(r => r!.AsObject()).Single(r => r["ruleKey"]!.GetValue<string>() == "US-PAT-DRAFT-FIELD");
        draft["included"]!.GetValue<bool>().Should().BeTrue(draft.ToJsonString());
    }

    [Fact(DisplayName = "213 review F2: every warning left on an included draft is listed per rule in coverage.json and coverage.md, and does not leave it out")]
    public void Assemble_ListsTheWarningsOfEachIncludedDraft()
    {
        using var content = TempContent.WithValidRule();
        using var drafts = Drafts();
        // ext1 starts when reportClient is closed as Extended, but PAT.REPORT.CLIENT cannot be closed so (SA104: it can never start).
        drafts.Edit("rules/US/PAT/US-PAT-DRAFT-A.json", r =>
            r["members"]!.AsArray().Single(m => m!["key"]!.GetValue<string>() == "ext1")!["activation"] =
                new JsonObject { ["on"] = "outcome", ["member"] = "reportClient", ["outcome"] = "Extended" });
        using var output = new TempFolder();
        var tree = Path.Combine(output.Path, "tree");

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", tree, "--label", "test-full");

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        var coverage = JsonNode.Parse(File.ReadAllText(Path.Combine(tree, "coverage.json")))!.AsObject();
        var rules = coverage["rules"]!.AsArray().Select(r => r!.AsObject()).ToDictionary(r => r["ruleKey"]!.GetValue<string>());
        rules["US-PAT-DRAFT-A"]["included"]!.GetValue<bool>().Should().BeTrue();
        var warnings = rules["US-PAT-DRAFT-A"]["warnings"]!.AsArray().Select(w => w!.GetValue<string>()).ToList();
        warnings.Should().Contain(w => w.StartsWith("warning SA104 rules/US/PAT/US-PAT-DRAFT-A.json#", StringComparison.Ordinal));
        warnings.Should().Contain(w => w.StartsWith("warning RV026 rules/US/PAT/US-PAT-DRAFT-A.json#", StringComparison.Ordinal));
        rules["US-PAT-DRAFT-WIDE"]["warnings"]!.AsArray().Select(w => w!.GetValue<string>()).Should().OnlyContain(w => w.StartsWith("warning RV026 ", StringComparison.Ordinal));
        rules["US-PAT-DRAFT-BAD"].ContainsKey("warnings").Should().BeFalse("an excluded draft lists its findings, not warnings");

        // Every warning of the release is accounted for: on a draft rule or in otherWarnings, and the counts agree.
        var perRule = rules.Values.Sum(r => r["warnings"]?.AsArray().Count ?? 0);
        var other = coverage["otherWarnings"]!.AsArray().Count;
        (perRule + other).Should().Be(coverage["warnings"]!.AsObject().Sum(p => p.Value!.GetValue<int>()));

        var markdown = File.ReadAllText(Path.Combine(tree, "coverage.md"));
        markdown.Should().Contain("### Warnings other than the missing citation (1)");
        markdown.Should().Contain("- US-PAT-DRAFT-A (drafts/rules/US/PAT/US-PAT-DRAFT-A.json)");
        markdown.Should().Contain("  - `warning SA104 rules/US/PAT/US-PAT-DRAFT-A.json#");
        markdown.Should().Contain("- US (1): US-PAT-DRAFT-WIDE");
    }

    [Fact(DisplayName = "509: assemble leaves out a draft named in withheld.json, with its reason, and keeps the others")]
    public void Assemble_LeavesOutAWithheldDraft()
    {
        using var content = TempContent.WithValidRule();
        using var drafts = Drafts();
        drafts.Write("withheld.json", """{ "US-PAT-DRAFT-A": "the period runs from another letter" }""");
        using var output = new TempFolder();
        var tree = Path.Combine(output.Path, "tree");

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", tree);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        var rules = JsonNode.Parse(File.ReadAllText(Path.Combine(tree, "coverage.json")))!["rules"]!.AsArray().Select(r => r!.AsObject()).ToDictionary(r => r["ruleKey"]!.GetValue<string>());
        rules["US-PAT-DRAFT-A"]["reason"]!.GetValue<string>().Should().Be("withheld");
        rules["US-PAT-DRAFT-A"]["detail"]!.GetValue<string>().Should().Be("the period runs from another letter");
        rules["US-PAT-DRAFT-WIDE"]["included"]!.GetValue<bool>().Should().BeTrue();
        File.Exists(Path.Combine(tree, "rules", "US", "PAT", "US-PAT-DRAFT-A.json")).Should().BeFalse();
    }

    [Theory(DisplayName = "509 (negative): a withheld.json that names no draft, gives no reason or does not read stops assemble")]
    [InlineData("""{ "US-PAT-DRAFT-TYPO": "a reason" }""", "US-PAT-DRAFT-TYPO")]
    [InlineData("""{ "US-PAT-DRAFT-A": " " }""", "US-PAT-DRAFT-A")]
    [InlineData("""[ "US-PAT-DRAFT-A" ]""", "WITHHELD-FILE")]
    [InlineData("null", "WITHHELD-FILE")]
    public void Assemble_StopsOnAWrongWithheldFile(string json, string named)
    {
        using var content = TempContent.WithValidRule();
        using var drafts = Drafts();
        drafts.Write("withheld.json", json);
        using var output = new TempFolder();

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", Path.Combine(output.Path, "tree"));

        run.Exit.Should().Be(ExitCodes.Errors, run.Out + run.Err);
        (run.Out + run.Err).Should().Contain(named);
    }

    [Fact(DisplayName = "213: assembling twice gives the same tree and the same coverage report, byte for byte")]
    public void Assemble_IsDeterministic()
    {
        using var content = TempContent.WithValidRule();
        using var drafts = Drafts();
        using var output = new TempFolder();
        var one = Path.Combine(output.Path, "one");
        var two = Path.Combine(output.Path, "two");

        Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", one).Exit.Should().Be(ExitCodes.Ok);
        Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", two).Exit.Should().Be(ExitCodes.Ok);

        Files(one).Should().Equal(Files(two));
        foreach (var file in Files(one))
        {
            File.ReadAllBytes(Path.Combine(one, file)).Should().Equal(File.ReadAllBytes(Path.Combine(two, file)), file);
        }
    }

    [Fact(DisplayName = "213 (usage): assemble refuses a missing option, a non-empty output folder and an output folder inside the content")]
    public void Assemble_Usage()
    {
        using var content = TempContent.WithValidRule();
        using var drafts = Drafts();
        using var output = new TempFolder();
        File.WriteAllText(Path.Combine(output.Path, "keep.txt"), "x");

        Cli.Run("assemble", content.Root, "--out", Path.Combine(output.Path, "t")).Exit.Should().Be(ExitCodes.Usage);
        Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", output.Path).Exit.Should().Be(ExitCodes.Usage);
        Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", Path.Combine(content.Root, "assembled")).Exit.Should().Be(ExitCodes.Usage);
        Directory.Exists(Path.Combine(content.Root, "assembled")).Should().BeFalse();
    }

    // ---- open doubts ----------------------------------------------------------------------------------------------------

    private static void WriteDoubts(TempContent content, params string[] keys) => content.Write(OpenDoubts.ListFile, new JsonObject
    {
        ["rules"] = new JsonArray([.. keys.Select(k => new JsonObject { ["ruleKey"] = k, ["doubt"] = "Which date of " + k + " counts?" }), new JsonObject { ["ruleKey"] = "US-PAT-DRAFT-WIDE" }]),
    }.ToJsonString());

    [Fact(DisplayName = "203b: a draft with an open question for a patent attorney stops assemble, which names it and leaves no tree to build from")]
    public void Assemble_StopsOnAnOpenDoubt()
    {
        using var content = TempContent.WithValidRule();
        WriteDoubts(content, "US-PAT-DRAFT-A", "US-PAT-DRAFT-OLD");
        using var drafts = Drafts();
        using var output = new TempFolder();
        var tree = Path.Combine(output.Path, "tree");

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", tree, "--label", "test-full");

        run.Exit.Should().Be(ExitCodes.Errors, run.Out + run.Err);
        run.Out.Should().Contain("1 rule(s) with an open question").And.Contain("US-PAT-DRAFT-A: Which date of US-PAT-DRAFT-A counts?");
        run.Out.Should().NotContain("US-PAT-DRAFT-OLD", "a draft that is left out asks nothing").And.NotContain("US-PAT-DRAFT-WIDE");
        Directory.Exists(tree).Should().BeFalse();
    }

    [Fact(DisplayName = "203b: --accept-doubt takes the draft by its key, and the coverage report names it with its question")]
    public void Assemble_TakesADoubtByName()
    {
        using var content = TempContent.WithValidRule();
        WriteDoubts(content, "US-PAT-DRAFT-A");
        using var drafts = Drafts();
        using var output = new TempFolder();
        var tree = Path.Combine(output.Path, "tree");

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", tree, "--label", "test-full", OpenDoubts.Option, "US-PAT-DRAFT-A");

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        File.ReadAllText(Path.Combine(tree, "coverage.md")).Should()
            .Contain("## Rules with an open question for a patent attorney (1)").And.Contain("- `US-PAT-DRAFT-A`: Which date of US-PAT-DRAFT-A counts?");
        JsonNode.Parse(File.ReadAllText(Path.Combine(tree, "coverage.json")))!["openDoubts"]!["US-PAT-DRAFT-A"]!.GetValue<string>().Should().Contain("counts?");
    }

    [Fact(DisplayName = "203b (negative): --accept-doubt with a key that has no open question stops the run; a list of keys is not a general permission")]
    public void Assemble_RefusesAKeyWithoutADoubt()
    {
        using var content = TempContent.WithValidRule();
        WriteDoubts(content, "US-PAT-DRAFT-A");
        using var drafts = Drafts();
        using var output = new TempFolder();

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", Path.Combine(output.Path, "tree"), OpenDoubts.Option, "US-PAT-DRAFT-A", OpenDoubts.Option, "US-PAT-DRAFT-WIDE");

        run.Exit.Should().Be(ExitCodes.Errors, run.Out + run.Err);
        run.Out.Should().Contain("--accept-doubt US-PAT-DRAFT-WIDE: no rule of this release");
    }

    [Fact(DisplayName = "203b: build-bundle refuses a rule with an open question too, also with --allow-uncited-drafts, and builds it by its key")]
    public void BuildBundle_AsksForTheDoubt()
    {
        using var content = TempContent.WithValidRule();
        WriteDoubts(content, "US-PAT-OA-NONFINAL");
        using var refused = new TempFolder();
        using var built = new TempFolder();

        var without = Build(content.Root, refused.Path, UncitedDraftPolicy.Flag);
        var with = Build(content.Root, built.Path, OpenDoubts.Option, "US-PAT-OA-NONFINAL");

        without.Exit.Should().Be(ExitCodes.Errors, without.Out);
        without.Out.Should().Contain("US-PAT-OA-NONFINAL: Which date");
        File.Exists(Path.Combine(refused.Path, BuildBundleCommand.BundleFileName)).Should().BeFalse();
        with.Exit.Should().Be(ExitCodes.Ok, with.Out + with.Err);
        with.Out.Should().Contain("Taken with an open question, by --accept-doubt: US-PAT-OA-NONFINAL.");
    }

    [Fact(DisplayName = "203b: without the list of open questions, assemble stops when it includes a migrated draft and leaves no tree")]
    public void Assemble_StopsWithoutTheList()
    {
        using var content = TempContent.WithValidRule();
        File.Delete(Path.Combine(content.Root, "migration", "phase-date-classes.json"));
        using var drafts = Drafts();
        using var none = TempContent.Empty();
        using var output = new TempFolder();
        var tree = Path.Combine(output.Path, "tree");

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", tree);
        var without = Cli.Run("assemble", content.Root, "--drafts", none.Root, "--out", Path.Combine(output.Path, "curated"));

        run.Exit.Should().Be(ExitCodes.Errors, run.Out + run.Err);
        run.Out.Should().Contain(OpenDoubts.ListFile + ") is missing");
        Directory.Exists(tree).Should().BeFalse();
        without.Exit.Should().Be(ExitCodes.Ok, "it includes no migrated draft: " + without.Out + without.Err);
    }

    [Theory(DisplayName = "203b: without the list of open questions, one included migrated or Helios draft stops assemble; drafts written new do not")]
    [InlineData("migrated-draft", ExitCodes.Errors)]
    [InlineData("helios-draft", ExitCodes.Errors)]
    [InlineData("authored-draft", ExitCodes.Ok)]
    public void Assemble_WithoutTheList_AsksTheAssurance(string assurance, int exit)
    {
        using var content = TempContent.WithValidRule();
        var rule = JsonNode.Parse(File.ReadAllText(Path.Combine(content.Root, "rules", "US", "PAT", "US-PAT-OA-NONFINAL.json")))!.AsObject();
        File.Delete(Path.Combine(content.Root, "rules", "US", "PAT", "US-PAT-OA-NONFINAL.json"));
        File.Delete(Path.Combine(content.Root, "migration", "phase-date-classes.json"));
        rule["assurance"] = assurance;
        if (assurance != "migrated-draft")
        {
            rule.Remove("migratedFrom");
            rule.Remove("migrationConfidence");
        }

        if (assurance == "helios-draft")
        {
            rule["heliosFrom"] = new JsonArray("rule:test-1");
        }

        using var drafts = TempContent.Empty();
        drafts.Write("rules/US/PAT/US-PAT-OA-NONFINAL.json", rule.ToJsonString());
        using var output = new TempFolder();

        var run = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", Path.Combine(output.Path, "tree"));

        run.Exit.Should().Be(exit, run.Out + run.Err);
        run.Out.Contains(OpenDoubts.ListFile + ") is missing", StringComparison.Ordinal).Should().Be(exit == ExitCodes.Errors);
        run.Out.Contains("1 of 1 draft(s) included", StringComparison.Ordinal).Should().Be(exit == ExitCodes.Ok);
    }

    [Theory(DisplayName = "203b: without the list of open questions, build-bundle stops on a migrated or Helios draft and builds a tree that has none")]
    [InlineData("migrated-draft", ExitCodes.Errors)]
    [InlineData("helios-draft", ExitCodes.Errors)]
    [InlineData("authored-draft", ExitCodes.Ok)]
    public void BuildBundle_WithoutTheList(string assurance, int exit)
    {
        using var content = TempContent.WithValidRule();
        File.Delete(Path.Combine(content.Root, "migration", "phase-date-classes.json"));
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", r =>
        {
            r["assurance"] = assurance;
            if (assurance == "authored-draft")
            {
                r.Remove("migratedFrom");
                r.Remove("migrationConfidence");
            }
        });
        using var output = new TempFolder();

        var run = Build(content.Root, output.Path);

        run.Exit.Should().Be(exit, run.Out + run.Err);
        run.Out.Contains(OpenDoubts.ListFile + ") is missing", StringComparison.Ordinal).Should().Be(exit == ExitCodes.Errors);
        File.Exists(Path.Combine(output.Path, BuildBundleCommand.BundleFileName)).Should().Be(exit == ExitCodes.Ok);
    }

    [Fact(DisplayName = "203b: the assembled tree has the list; a question taken in assemble is not asked again, one of a curated rule still is")]
    public void AssembledTree_KeepsTheList()
    {
        using var content = TempContent.WithValidRule();
        WriteDoubts(content, "US-PAT-DRAFT-A", "US-PAT-OA-NONFINAL");
        using var drafts = Drafts();
        using var output = new TempFolder();
        using var refused = new TempFolder();
        using var built = new TempFolder();
        var tree = Path.Combine(output.Path, "tree");
        var assembled = Cli.Run("assemble", content.Root, "--drafts", drafts.Root, "--out", tree, OpenDoubts.Option, "US-PAT-DRAFT-A");
        assembled.Exit.Should().Be(ExitCodes.Ok, assembled.Out + assembled.Err);

        var without = Build(tree, refused.Path, UncitedDraftPolicy.Flag);
        var with = Build(tree, built.Path, UncitedDraftPolicy.Flag, OpenDoubts.Option, "US-PAT-OA-NONFINAL");

        without.Exit.Should().Be(ExitCodes.Errors, without.Out);
        without.Out.Should().Contain("US-PAT-OA-NONFINAL: Which date").And.NotContain("US-PAT-DRAFT-A: Which date");
        with.Exit.Should().Be(ExitCodes.Ok, with.Out + with.Err);
        JsonNode.Parse(File.ReadAllText(Path.Combine(tree, "migration", "phase-date-classes.json")))!["rules"]![0]!["acceptedDoubt"]!.GetValue<string>().Should().Contain("US-PAT-DRAFT-A");
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private static CliRun Build(string contentRoot, string outFolder, params string[] extra) =>
        Cli.Run(["build-bundle", contentRoot, "--release-id", "docketing/us/test.1", "--version-label", "test-draft", "--out", outFolder, .. extra]);

    private static List<string> Files(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => ContentTree.Relative(root, f)).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// A drafts folder in the task 203 layout, built from the example rule (each with its own key and slot, no citation):
    /// A (new legacy rule, included), WIDE (also at CA, where the curated trigger Action is not allowed: widened, included),
    /// OLD (its legacy rules are all in the curated rule: superseded), HELD (under <c>_deferred/</c>), BAD (triggers on an Action
    /// no catalog defines: excluded with the validator's error); and a draft catalog with one curated and one new Action type.
    /// </summary>
    private static TempContent Drafts()
    {
        var drafts = TempContent.Empty();
        var example = JsonNode.Parse(File.ReadAllText(RepoContent.Example("rule.valid.deadline-family.json")))!.AsObject();
        void Draft(string relative, string key, Action<JsonObject>? edit = null)
        {
            var rule = example.DeepClone().AsObject();
            rule["ruleKey"] = key;
            rule["slot"] = key;
            rule["sources"] = new JsonArray();
            rule["migratedFrom"] = new JsonArray(9001);
            edit?.Invoke(rule);
            drafts.Write(relative, rule.ToJsonString());
        }

        Draft("rules/US/PAT/US-PAT-DRAFT-A.json", "US-PAT-DRAFT-A");
        Draft("rules/US/PAT/US-PAT-DRAFT-WIDE.json", "US-PAT-DRAFT-WIDE", r => r["scope"]!["offices"] = new JsonArray("US", "CA"));
        Draft("rules/US/PAT/US-PAT-DRAFT-OLD.json", "US-PAT-DRAFT-OLD", r => r["migratedFrom"] = new JsonArray(88, 67));
        Draft("_deferred/US/PAT/US-PAT-DRAFT-HELD.json", "US-PAT-DRAFT-HELD");
        Draft("rules/US/PAT/US-PAT-DRAFT-BAD.json", "US-PAT-DRAFT-BAD", r => r["match"]!["trigger"] = "ACTION.NOT_IN_ANY_CATALOG");
        drafts.Write("catalog/MIGRATED-PAT.json", """
            {
              "schemaVersion": "1.0",
              "catalogId": "MIGRATED-PAT",
              "description": "Draft catalog for a test.",
              "assurance": "migrated-draft",
              "taskTypes": [],
              "actionTypes": [
                { "code": "US.PAT.OA.NONFINAL.MAILED", "label": "Draft copy of a curated Action", "kind": "office", "scope": { "offices": ["ANY"], "ipTypes": ["PATENT"] } },
                { "code": "ACTION.TEST.NEW", "label": "A new draft Action", "kind": "office", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] } }
              ]
            }
            """);
        return drafts;
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder() => Directory.CreateDirectory(Path);

        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rules-assemble-tests-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
