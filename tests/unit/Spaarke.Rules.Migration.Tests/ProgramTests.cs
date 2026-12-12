using System.Text.Json;
using FluentAssertions;
using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Tests.Support;
using Xunit;

namespace Spaarke.Rules.Migration.Tests;

public class ProgramTests
{
    private static (int Exit, string Out, string Err) Run(LegacyFixture fixture, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = Program.Run([.. args, "--legacy", fixture.Folder, "--out", fixture.Output], stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static readonly string[] AllReports = ["classification.json", "counts.md", "freeze-manifest.json", "vocabulary.json"];

    // --- exit codes ------------------------------------------------------------------------

    [Theory]
    [InlineData("tblAppToken.json")]
    [InlineData("tblUserInfo_dss_tracking.json")]
    [InlineData("Sessions_dss_tracking.json")]
    public void Run_WhenPointedAtAForbiddenFileName_ExitsWithRefusedAndWritesNothing(string forbidden)
    {
        using var fixture = new LegacyFixture();
        File.WriteAllText(Path.Combine(fixture.Folder, forbidden), "[]");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = Program.Run(["freeze", "--legacy", Path.Combine(fixture.Folder, forbidden), "--out", fixture.Output], stdout, stderr);

        exit.Should().Be(ExitCodes.ForbiddenRefused);
        stderr.ToString().Should().Contain("forbidden").And.Contain("not opened");
        fixture.OutputFiles().Should().BeEmpty();
    }

    [Fact]
    public void Run_WhenAForbiddenNameIsAnyArgument_ExitsWithRefusedBeforeParsingTheRest()
    {
        using var fixture = new LegacyFixture();

        var result = Run(fixture, "freeze", "classify", "Sessions_dss_tracking.json");

        result.Exit.Should().Be(ExitCodes.ForbiddenRefused);
        fixture.OutputFiles().Should().BeEmpty();
    }

    [Fact]
    public void Run_WithoutACommand_ExitsWithUsage()
    {
        using var fixture = new LegacyFixture();

        Run(fixture).Exit.Should().Be(ExitCodes.Usage);
    }

    [Fact]
    public void Run_WhenAnAllowListedTableIsMissing_ExitsWithMissingInput()
    {
        using var fixture = new LegacyFixture();
        fixture.Delete(AllowedTables.Operators);

        var result = Run(fixture, "freeze", "--expect-rules", "2");

        result.Exit.Should().Be(ExitCodes.MissingInput);
        fixture.OutputFiles().Should().BeEmpty();
    }

    [Fact]
    public void Run_WhenTheRuleCountIsNotTheExpectedOne_ExitsWithSelfCheckFailedAndWritesOnlyTheCountsReport()
    {
        using var fixture = new LegacyFixture();

        // The fixture has 2 rules; the default expectation is the 3,415 of the frozen legacy database.
        var result = Run(fixture, "freeze", "classify", "vocabulary");

        result.Exit.Should().Be(ExitCodes.SelfCheckFailed);
        fixture.OutputFiles().Should().Equal("counts.md");
        fixture.ReadOutput("counts.md").Should().Contain("**FAIL**").And.Contain("Overall: **FAIL**");
    }

    [Fact]
    public void Run_WhenTheTypedModelDisagreesWithTheFreezeManifest_IsCaughtByTheSelfCheck()
    {
        // Two country rows share an id: the typed model keeps one, the manifest counts both.
        using var fixture = new LegacyFixture();
        fixture.Write(AllowedTables.CountryMaster, new object[]
        {
            new { Id = 1, Name = "United States", Abbreviation = "US" },
            new { Id = 1, Name = "Duplicate", Abbreviation = "XX" },
        });

        var result = Run(fixture, "freeze", "--expect-rules", "2");

        result.Exit.Should().Be(ExitCodes.SelfCheckFailed);
        result.Err.Should().Contain("tblCountryMaster");
    }

    // --- reports ---------------------------------------------------------------------------

    [Fact]
    public void Run_WithTheExpectedRuleCount_WritesTheFourReportsMarkedAsDraft()
    {
        using var fixture = new LegacyFixture();

        var result = Run(fixture, "freeze", "classify", "vocabulary", "--expect-rules", "2");

        result.Exit.Should().Be(ExitCodes.Ok, result.Err);
        fixture.OutputFiles().Should().Equal(AllReports);
        foreach (var json in AllReports.Where(r => r.EndsWith(".json", StringComparison.Ordinal)))
        {
            using var document = JsonDocument.Parse(fixture.ReadOutput(json));
            document.RootElement.GetProperty("assurance").GetString().Should().Be("migrated-draft", json);
            document.RootElement.GetProperty("statement").GetString().Should().StartWith("Draft - not counsel-verified");
        }

        fixture.ReadOutput("counts.md").Should().Contain("Draft - not counsel-verified").And.Contain("Overall: **PASS**");
    }

    [Fact]
    public void Run_OnlyWritesTheReportsOfTheCommandsNamed()
    {
        using var fixture = new LegacyFixture();

        Run(fixture, "classify", "--expect-rules", "2").Exit.Should().Be(ExitCodes.Ok);

        fixture.OutputFiles().Should().Equal("classification.json", "counts.md");
    }

    [Fact]
    public void Run_TwiceOnTheSameInput_GivesByteIdenticalReports()
    {
        using var first = new LegacyFixture();
        using var second = new LegacyFixture();
        // Same data in two folders: the reports hold no path, timestamp or machine name.
        foreach (var table in AllowedTables.All)
        {
            File.Copy(Path.Combine(first.Folder, table.FileName), Path.Combine(second.Folder, table.FileName), overwrite: true);
        }

        Run(first, "freeze", "classify", "vocabulary", "--expect-rules", "2").Exit.Should().Be(ExitCodes.Ok);
        Run(second, "freeze", "classify", "vocabulary", "--expect-rules", "2").Exit.Should().Be(ExitCodes.Ok);

        foreach (var report in AllReports)
        {
            File.ReadAllBytes(Path.Combine(first.Output, report)).Should().Equal(File.ReadAllBytes(Path.Combine(second.Output, report)), report);
        }
    }

    [Fact]
    public void Run_NeverWritesRuleNotesOrReferencesIntoAReport()
    {
        using var fixture = new LegacyFixture();

        Run(fixture, "freeze", "classify", "vocabulary", "--expect-rules", "2").Exit.Should().Be(ExitCodes.Ok);

        foreach (var report in AllReports)
        {
            var text = fixture.ReadOutput(report);
            text.Should().NotContain("three months", report).And.NotContain("NF-1", report).And.NotContain(fixture.Folder, report);
        }
    }

    [Fact]
    public void Run_ListsTheForbiddenPrefixesAsExcludedAndNeverAsFiles()
    {
        using var fixture = new LegacyFixture();
        File.WriteAllText(Path.Combine(fixture.Folder, "tblAppToken.json"), "[{\"token\":\"secret\"}]");

        Run(fixture, "freeze", "--expect-rules", "2").Exit.Should().Be(ExitCodes.Ok);

        using var manifest = JsonDocument.Parse(fixture.ReadOutput("freeze-manifest.json"));
        var files = manifest.RootElement.GetProperty("tables").EnumerateArray().Select(t => t.GetProperty("file").GetString()).ToArray();
        files.Should().NotContain(f => ForbiddenTables.IsForbidden(f));
        files.Should().HaveCount(AllowedTables.All.Count);
        manifest.RootElement.GetProperty("excluded").GetProperty("opened").GetBoolean().Should().BeFalse();
        fixture.ReadOutput("freeze-manifest.json").Should().NotContain("secret");
    }

    // --- content ---------------------------------------------------------------------------

    [Fact]
    public void Run_ClassifiesTheRulesAndProposesCodesForTheirNames()
    {
        using var fixture = new LegacyFixture();

        Run(fixture, "freeze", "classify", "vocabulary", "--expect-rules", "2").Exit.Should().Be(ExitCodes.Ok);

        using var classification = JsonDocument.Parse(fixture.ReadOutput("classification.json"));
        var kinds = classification.RootElement.GetProperty("rules").EnumerateArray()
            .ToDictionary(r => r.GetProperty("id").GetInt64(), r => r.GetProperty("kind").GetString());
        kinds.Should().Contain(new KeyValuePair<long, string?>(100, "ACT-TASK"));
        kinds.Should().Contain(new KeyValuePair<long, string?>(101, "DOC-ACTION"));

        using var vocabulary = JsonDocument.Parse(fixture.ReadOutput("vocabulary.json"));
        var actionCodes = vocabulary.RootElement.GetProperty("actionNames").EnumerateArray().Select(e => e.GetProperty("code").GetString());
        var taskCodes = vocabulary.RootElement.GetProperty("taskLabels").EnumerateArray().Select(e => e.GetProperty("code").GetString());
        var signalCodes = vocabulary.RootElement.GetProperty("documentCodes").EnumerateArray().Select(e => e.GetProperty("code").GetString());
        actionCodes.Should().Contain("ACTION.NON_FINAL_REJECTION_RECEIVED");
        taskCodes.Should().Contain("TASK.RESPOND_TO_NON_FINAL_REJECTION");
        signalCodes.Should().Contain("US.CTNF");
        vocabulary.RootElement.GetProperty("references").GetProperty("actionType").GetProperty("resolved").GetInt32().Should().Be(1);
    }

    [Fact]
    public void Run_TakesTheOffsetFromTheOutcomeRowsAndReportsACalcCodeThatDisagrees()
    {
        using var fixture = new LegacyFixture();

        Run(fixture, "classify", "--expect-rules", "2").Exit.Should().Be(ExitCodes.Ok);

        // Rule 100 creates a task due 3 months after the filing date (outcome rows); its CalcCode says 6 months.
        var counts = fixture.ReadOutput("counts.md");
        counts.Should().Contain("| Due offset: months after the base | 1,820 | 1 | DIFFERS |");
        using var classification = JsonDocument.Parse(fixture.ReadOutput("classification.json"));
        var conflicts = classification.RootElement.GetProperty("calcCodeCrossCheck").GetProperty("numberConflicts");
        conflicts.GetProperty("rules").GetInt32().Should().Be(1);
        conflicts.GetProperty("ruleIds").EnumerateArray().Select(e => e.GetInt64()).Should().Equal(100L);
    }
}
