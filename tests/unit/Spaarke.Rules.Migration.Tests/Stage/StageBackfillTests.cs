using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Migration.Stage;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Stage;

/// <summary>
/// Task 606b: the stage backfill sets a rule's <c>stage</c> from the legacy classification only when every legacy id it came from agrees; a conflict,
/// a rule with no <c>migratedFrom</c> and an unclassified id stay unset and are reported; a second run changes nothing.
/// </summary>
public sealed class StageBackfillTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rules-stage-backfill-" + Guid.NewGuid().ToString("N"));

    public StageBackfillTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "migration", "reports"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly IReadOnlyDictionary<long, string> Classes = new Dictionary<long, string>
    {
        [1] = "FILING",
        [2] = "FILING",
        [3] = "PROSECUTION",
        [4] = "PROSECUTION",
        [5] = "GRANT",
    };

    /// <summary>A rule file in the draft layout (two-space indent, one top-level property per line).</summary>
    private static string Rule(string key, string? migratedFrom, string eol = "\n", string? stage = null)
    {
        var lines = new List<string>
        {
            "{",
            "  \"schemaVersion\": \"1.0\",",
            $"  \"ruleKey\": \"{key}\",",
            "  \"version\": 1,",
            "  \"title\": \"A rule\",",
            "  \"ruleType\": \"Watch\",",
        };
        if (stage is not null)
        {
            lines.Add($"  \"stage\": \"{stage}\",");
        }

        lines.Add("  \"assurance\": \"migrated-draft\",");
        if (migratedFrom is not null)
        {
            lines.Add($"  \"migratedFrom\": {migratedFrom},");
        }

        lines.Add("  \"hitPolicy\": \"Unique\"");
        lines.Add("}");
        return string.Join(eol, lines) + eol;
    }

    private string Write(string root, string key, string? migratedFrom, string eol = "\n", string? stage = null)
    {
        var folder = Path.Combine(_root, root, "US", "PAT");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, key + ".json");
        File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(Rule(key, migratedFrom, eol, stage)));
        return path;
    }

    private string WriteClassification()
    {
        var path = Path.Combine(_root, "migration", "reports", "classification.json");
        File.WriteAllText(path, new JsonObject
        {
            ["rules"] = new JsonArray(Classes.Select(c => (JsonNode)new JsonObject { ["id"] = c.Key, ["stage"] = c.Value }).ToArray()),
        }.ToJsonString());
        return path;
    }

    // --- the decision ---------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Decide: every legacy id classified and agreeing gives the stage (one id, or several)")]
    [InlineData(new long[] { 1 }, "FILING")]
    [InlineData(new long[] { 1, 2 }, "FILING")]
    [InlineData(new long[] { 4, 3, 3 }, "PROSECUTION")]
    public void Decide_Agreement_SetsTheStage(long[] ids, string expected)
    {
        var decision = StageBackfill.Decide(ids, Classes);

        decision.Kind.Should().Be(StageDecisionKind.Set);
        decision.Stage.Should().Be(expected);
        decision.Reason.Should().Be("agree");
    }

    [Theory(DisplayName = "Decide (must-fire): legacy ids that disagree leave the stage unset, as a conflict that names the ids by stage")]
    [InlineData(new long[] { 1, 3 })]
    [InlineData(new long[] { 1, 2, 5 })]
    public void Decide_Disagreement_IsAConflict(long[] ids)
    {
        var decision = StageBackfill.Decide(ids, Classes);

        decision.Kind.Should().Be(StageDecisionKind.Conflict);
        decision.Stage.Should().BeNull();
        decision.LegacyIdsByStage.Keys.Should().HaveCountGreaterThan(1);
        decision.LegacyIdsByStage.Values.SelectMany(v => v).Should().BeEquivalentTo(ids.Distinct());
    }

    [Fact(DisplayName = "Decide (must-fire): a rule with no migratedFrom, an empty one, or an id the classification does not hold is unset and says why")]
    public void Decide_NoProvenance_IsNone()
    {
        StageBackfill.Decide(null, Classes).Should().Match<StageDecision>(d => d.Kind == StageDecisionKind.None && d.Stage == null && d.Reason == "no-migratedFrom");
        StageBackfill.Decide([], Classes).Reason.Should().Be("no-migratedFrom");
        var unclassified = StageBackfill.Decide([1, 99], Classes);
        unclassified.Kind.Should().Be(StageDecisionKind.None);
        unclassified.Stage.Should().BeNull("an unclassified id cannot agree, even when the others do");
        unclassified.Reason.Should().Be("unclassified-id");
    }

    // --- the classification ---------------------------------------------------------------------------------------------

    [Fact(DisplayName = "ReadClassification: id to stage; a line with no stage is skipped; a stage outside the schema's six, a repeated id and a missing list are refused")]
    public void ReadClassification_ReadsAndRefuses()
    {
        var map = StageBackfill.ReadClassification("""{"rules":[{"id":1,"stage":"FILING"},{"id":2},{"id":3,"stage":"APPEALS"}]}""");

        map.Should().Equal(new Dictionary<long, string> { [1] = "FILING", [3] = "APPEALS" });
        FluentActions.Invoking(() => StageBackfill.ReadClassification("""{"rules":[{"id":1,"stage":"PENDING"}]}""")).Should().Throw<InvalidDataException>().WithMessage("*PENDING*");
        FluentActions.Invoking(() => StageBackfill.ReadClassification("""{"rules":[{"id":1,"stage":"FILING"},{"id":1,"stage":"FILING"}]}""")).Should().Throw<InvalidDataException>();
        FluentActions.Invoking(() => StageBackfill.ReadClassification("{}")).Should().Throw<InvalidDataException>();
    }

    // --- the text edit --------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Apply: one line after ruleType, every other byte kept, with the file's own line ending")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Apply_InsertsOneLine(string eol)
    {
        var text = Rule("A", "[1]", eol);

        var updated = StageBackfill.Apply(text, "GRANT");

        updated.Should().Be(Rule("A", "[1]", eol, stage: "GRANT"));
        updated.Length.Should().Be(text.Length + "  \"stage\": \"GRANT\",".Length + eol.Length);
    }

    [Fact(DisplayName = "Apply (idempotent): applying the same stage again changes nothing; a different stage replaces it; null removes it")]
    public void Apply_IsIdempotent_Replaces_AndRemoves()
    {
        var once = StageBackfill.Apply(Rule("A", "[1]"), "GRANT");

        StageBackfill.Apply(once, "GRANT").Should().Be(once);
        StageBackfill.Apply(once, "APPEALS").Should().Be(Rule("A", "[1]", stage: "APPEALS"));
        StageBackfill.Apply(once, null).Should().Be(Rule("A", "[1]"));
        StageBackfill.Apply(Rule("A", "[1]"), null).Should().Be(Rule("A", "[1]"));
    }

    [Fact(DisplayName = "Apply: a file that is not in the draft layout (no ruleType line) is refused, never silently skipped")]
    public void Apply_RefusesAnUnexpectedLayout()
    {
        FluentActions.Invoking(() => StageBackfill.Apply("""{"ruleKey":"A","ruleType":"Watch"}""", "GRANT")).Should().Throw<InvalidDataException>();
    }

    // --- over files -----------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "Run: agreeing rules get the stage; a conflict, a rule with no migratedFrom and an unclassified id are left alone; a second run changes nothing")]
    public void Run_SetsOnlyAgreement_AndIsIdempotent()
    {
        var agree = Write("drafts/rules", "US-PAT-AGREE", "[1, 2]");
        var conflict = Write("drafts/rules", "US-PAT-CONFLICT", "[1, 3]");
        var none = Write("rules", "US-PAT-NONE", null);
        var unclassified = Write("rules", "US-PAT-UNCLASSIFIED", "[4, 99]");
        var before = new[] { conflict, none, unclassified }.ToDictionary(p => p, File.ReadAllText);

        var first = StageBackfill.Run(_root, ["drafts/rules", "rules"], Classes, write: true);
        var second = StageBackfill.Run(_root, ["drafts/rules", "rules"], Classes, write: true);

        (first.Set, first.Conflict, first.None, first.Changed).Should().Be((1, 1, 2, 1));
        File.ReadAllText(agree).Should().Contain("\"stage\": \"FILING\"");
        foreach (var (path, text) in before)
        {
            File.ReadAllText(path).Should().Be(text, "a rule that does not agree is not touched");
        }

        (second.Set, second.Conflict, second.None, second.Changed).Should().Be((1, 1, 2, 0));
    }

    [Fact(DisplayName = "Run: with write off nothing is written, and Changed says what would change")]
    public void Run_Check_WritesNothing()
    {
        var path = Write("drafts/rules", "US-PAT-AGREE", "[3]");
        var before = File.ReadAllText(path);

        var result = StageBackfill.Run(_root, ["drafts/rules"], Classes, write: false);

        result.Changed.Should().Be(1);
        File.ReadAllText(path).Should().Be(before);
    }

    [Fact(DisplayName = "Run: a changed classification reaches a rule that already has a stage (replace), and a rule whose ids now disagree loses it")]
    public void Run_FollowsTheClassification()
    {
        var moved = Write("drafts/rules", "US-PAT-MOVED", "[1]", stage: "GRANT");
        var split = Write("drafts/rules", "US-PAT-SPLIT", "[1, 3]", stage: "FILING");

        StageBackfill.Run(_root, ["drafts/rules"], Classes, write: true);

        File.ReadAllText(moved).Should().Contain("\"stage\": \"FILING\"").And.NotContain("GRANT");
        File.ReadAllText(split).Should().NotContain("\"stage\"");
    }

    // --- the command and the report -------------------------------------------------------------------------------------

    private (int Exit, string Out, string Err) Command(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = Program.Run(["backfill-stage", "--content", _root, .. args], stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    [Fact(DisplayName = "Command: writes the report (counts, and each rule left unset with its reason and legacy ids by stage, keys and ids only) and is idempotent; --check passes after a run and fails before")]
    public void Command_WritesTheReport_AndCheckGuardsStaleness()
    {
        WriteClassification();
        Write("drafts/rules", "US-PAT-AGREE", "[1, 2]");
        Write("drafts/rules", "US-PAT-CONFLICT", "[1, 3]");
        Write("rules", "US-PAT-NONE", null);

        Command("--check").Exit.Should().Be(ExitCodes.SelfCheckFailed, "nothing has been backfilled yet");
        var run = Command();
        var reportPath = Path.Combine(_root, "migration", "reports", StageBackfill.ReportFile);
        var report = File.ReadAllText(reportPath);
        var again = Command();

        run.Exit.Should().Be(ExitCodes.Ok, run.Err);
        run.Out.Should().Contain("Stage set: 1").And.Contain("Conflict (left unset): 1").And.Contain("None (left unset): 1");
        var json = JsonNode.Parse(report)!;
        json["counts"]!.ToJsonString().Should().Be("""{"rules":3,"set":1,"conflict":1,"none":1}""");
        json["setByStage"]!["FILING"]!.GetValue<int>().Should().Be(1);
        var unset = json["unset"]!.AsArray().Select(n => (n!["ruleKey"]!.GetValue<string>(), n["outcome"]!.GetValue<string>(), n["reason"]!.GetValue<string>())).ToList();
        unset.Should().BeEquivalentTo([("US-PAT-CONFLICT", "conflict", "disagree"), ("US-PAT-NONE", "none", "no-migratedFrom")]);
        json["unset"]!.AsArray().First(n => n!["ruleKey"]!.GetValue<string>() == "US-PAT-CONFLICT")!["legacyIdsByStage"]!.ToJsonString()
            .Should().Be("""{"FILING":[1],"PROSECUTION":[3]}""");
        report.Should().NotContain("A rule", "the report carries ids and codes, never rule text");
        again.Exit.Should().Be(ExitCodes.Ok);
        File.ReadAllText(reportPath).Should().Be(report, "a second run writes the same bytes");
        Command("--check").Exit.Should().Be(ExitCodes.Ok, "the files and the report are current");
    }

    [Fact(DisplayName = "Command (must-fire): a stage outside the schema's six in the classification, or a missing classification, is an input problem; nothing is written")]
    public void Command_RefusesBadInput()
    {
        var path = Write("drafts/rules", "US-PAT-AGREE", "[1]");
        var before = File.ReadAllText(path);

        Command().Exit.Should().Be(ExitCodes.MissingInput, "no classification.json");
        File.WriteAllText(Path.Combine(_root, "migration", "reports", "classification.json"), """{"rules":[{"id":1,"stage":"PENDING"}]}""");
        Command().Exit.Should().Be(ExitCodes.MissingInput);
        Command("--bogus").Exit.Should().Be(ExitCodes.Usage);

        File.ReadAllText(path).Should().Be(before);
        File.Exists(Path.Combine(_root, "migration", "reports", StageBackfill.ReportFile)).Should().BeFalse();
    }
}
