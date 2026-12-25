using System.Text.Json;
using FluentAssertions;
using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Reports;
using Spaarke.Rules.Migration.Tests.Support;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Reports;

/// <summary>
/// Spike plan step 10 (task 005). Invented legacy rows for rule 176 in the current tables and in the 2020-10-02 snapshot tables, run
/// against the real golden case-051 (expected values are read from the case file, never restated here).
/// </summary>
public class RegressionReportTests
{
    private const int ActionDateField = 10;

    private static string GoldenFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "content", "docketing", "golden", "date-edge-cases");
            if (File.Exists(Path.Combine(candidate, RegressionReport.CaseFile)))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("content/docketing/golden/date-edge-cases was not found above the test output folder.");
    }

    /// <summary>Rule 176 with a 2-month due date and the given final due months, in the current tables and in the snapshot tables.</summary>
    private static LegacyFixture Fixture(int currentFinal, int snapshotFinal, string snapshotActionName = "Notice Received", int snapshotDue = 2)
    {
        var fixture = new LegacyFixture();
        fixture.Write(AllowedTables.FieldMapping, new object[]
        {
            new { ID = 1, IPFolioObjectName = "IPRight", IPFolioFieldName = "Filing Date" },
            new { ID = 2, IPFolioObjectName = "Task/Action", IPFolioFieldName = "Base Date" },
            new { ID = 3, IPFolioObjectName = "Task/Action", IPFolioFieldName = "Due Date" },
            new { ID = 4, IPFolioObjectName = "Task/Action", IPFolioFieldName = "Final Due Date" },
            new { ID = 5, IPFolioObjectName = "Action", IPFolioFieldName = "Action Type" },
            new { ID = 6, IPFolioObjectName = "Document", IPFolioFieldName = "Document Code" },
            new { ID = ActionDateField, IPFolioObjectName = "Action", IPFolioFieldName = "Action Date" },
        });

        // Rule 177 is a second rule whose tested Action name changed since the snapshot: the fixture's one condition change. Rule 178
        // is the same in both snapshots.
        object[] Rules() =>
        [
            LegacyFixture.Rule(176, "Respond to notice", ruleType: 2, trigger: "5"),
            LegacyFixture.Rule(177, "Answer the summons", ruleType: 2, trigger: "5"),
            LegacyFixture.Rule(178, "File the appeal brief", ruleType: 2, trigger: "5"),
        ];
        object[] Conditions(string actionName, string otherName) =>
            [LegacyFixture.Condition(1, 176, 5, actionName), LegacyFixture.Condition(2, 177, 5, otherName), LegacyFixture.Condition(3, 178, 5, "Appeal Filed")];
        object[] Outcomes(int due, int final) =>
        [
            LegacyFixture.Outcome(1, 176, 2, "Respond to Notice"),
            LegacyFixture.Outcome(2, 176, 2, "Respond to Notice", field: 3, value: due.ToString(System.Globalization.CultureInfo.InvariantCulture), valueType: 1, baseField: ActionDateField, baseFieldValueType: 8),
            LegacyFixture.Outcome(3, 176, 2, "Respond to Notice", field: 4, value: final.ToString(System.Globalization.CultureInfo.InvariantCulture), valueType: 1, baseField: ActionDateField, baseFieldValueType: 8),
            LegacyFixture.Outcome(4, 177, 2, "Answer Summons"),
            LegacyFixture.Outcome(5, 178, 2, "File Appeal Brief"),
        ];

        fixture.SetRules(Rules(), Conditions("Notice Received", "Summons Served"), Outcomes(2, currentFinal));
        fixture.Write(RuleTables.Snapshot20201002.Rules, Rules());
        fixture.Write(RuleTables.Snapshot20201002.Conditions, Conditions(snapshotActionName, "Summons Received"));
        fixture.Write(RuleTables.Snapshot20201002.Outcomes, Outcomes(snapshotDue, snapshotFinal));
        return fixture;
    }

    /// <summary>The fixture's true change counts: rule 177's condition; rule 176's final-due outcome row and its offset.</summary>
    private static readonly RegressionReport.ChangeCounts FixtureCounts = new(1, 1, 1);

    private const string FixtureCountsArgument = "1,1,1";

    private static RegressionReport Create(
        LegacyFixture fixture,
        RegressionReport.ChangeCounts? expected = null,
        Func<LegacyDataSet, LegacyDataSet>? defect = null,
        Func<LegacyDataSet, LegacyDataSet>? snapshotDefect = null)
    {
        var reader = new LegacyTableReader(fixture.Folder);
        var tables = AllowedTables.All.ToDictionary(
            t => t.FileName,
            t => reader.Read(t.FileName, t.Role is TableRole.Rules or TableRole.Lookup || RuleTables.Snapshot20201002.Contains(t.FileName)),
            StringComparer.Ordinal);
        var current = LegacyDataSetLoader.Load(tables);
        var snapshot = LegacyDataSetLoader.Load(tables, RuleTables.Snapshot20201002);
        defect ??= d => d;
        var onSnapshot = snapshotDefect ?? defect;
        return RegressionReport.Create(
            current,
            RuleNormaliser.Normalise(defect(current)),
            snapshot,
            GoldenFolder(),
            expected ?? FixtureCounts,
            data => RuleNormaliser.Normalise(onSnapshot(data)));
    }

    /// <summary>A normaliser defect: every condition dropped (applied to both snapshots alike).</summary>
    private static LegacyDataSet DropConditions(LegacyDataSet data) =>
        new() { Lookups = data.Lookups, Rules = data.Rules, Conditions = [], Outcomes = data.Outcomes, RowCounts = data.RowCounts };

    [Fact]
    public void Create_WhenTheNormaliserDropsConditionsFromBothSnapshots_FailsOnTheConditionCount()
    {
        using var fixture = Fixture(currentFinal: 4, snapshotFinal: 6);

        var healthy = Create(fixture);
        var broken = Create(fixture, defect: DropConditions);

        healthy.Passed.Should().BeTrue();
        broken.CountsWithin.Should().BeFalse();
        broken.Passed.Should().BeFalse();
        broken.Messages.Should().Contain(m => m.StartsWith("FAILED regression", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_WhenTheMeasuredCountsAreFarFromTheReview_Fails()
    {
        // The fixture changes 1/1/1 rules, nowhere near review Q8.2's 448/563/280: the default expectation must not pass.
        using var fixture = Fixture(currentFinal: 4, snapshotFinal: 6);

        var report = Create(fixture, RegressionReport.ChangeCounts.Review);

        report.Checks.Should().OnlyContain(c => c.Pass);
        report.Passed.Should().BeFalse();
    }

    [Theory]
    [InlineData(448, 448, true)]
    [InlineData(448, 470, true)]
    [InlineData(448, 471, false)]
    [InlineData(448, 425, false)]
    [InlineData(0, 0, true)]
    [InlineData(0, 1, false)]
    public void Within_AllowsFivePercentOfTheExpectedCount(int expected, int measured, bool within)
    {
        RegressionReport.Within(expected, measured).Should().Be(within);
    }

    [Fact]
    public void Render_StatesTheSharedLookupLimitAndTheExplanationSource()
    {
        using var fixture = Fixture(currentFinal: 4, snapshotFinal: 6);

        using var json = JsonDocument.Parse(Create(fixture).Render());

        var diff = json.RootElement.GetProperty("diff");
        diff.GetProperty("limit").GetString().Should().Be(RegressionReport.SharedLookupLimit);
        diff.GetProperty("conditionsChanged").GetProperty("within").GetBoolean().Should().BeTrue();
        diff.GetProperty("explainedBy").GetString().Should().Contain("raw");
    }

    [Fact]
    public void Create_WhenOnlyTheNormalisedSnapshotChanges_TheGeneratedChangeIsUnexplained()
    {
        // Rule 178's raw rows are identical in both snapshots. A defect that drops the snapshot's conditions changes what is generated
        // for it; the explanation reads the raw rows, so that change must stay unexplained (it may not explain itself).
        using var fixture = Fixture(currentFinal: 4, snapshotFinal: 6);

        var report = Create(fixture, snapshotDefect: DropConditions);

        using var json = JsonDocument.Parse(report.Render());
        json.RootElement.GetProperty("diff").GetProperty("generatedChangedUnexplained").EnumerateArray().Select(e => e.GetInt64()).Should().Contain(178);
        report.Passed.Should().BeFalse();
    }

    [Fact]
    public void Create_WhenTheFinalDueMovesFromSixToFourMonths_PassesEveryCase051Check()
    {
        using var fixture = Fixture(currentFinal: 4, snapshotFinal: 6);

        var report = Create(fixture);

        report.Passed.Should().BeTrue();
        report.Checks.Should().HaveCount(4).And.OnlyContain(c => c.Pass);
        report.Checks.Select(c => c.ActualPeriod).Should().Equal("P4M", "P6M", "P2M", "P2M");
        report.Checks.Should().OnlyContain(c => c.ActualRolled == c.ExpectedRolled && c.ActualComputed == c.ExpectedComputed);
    }

    [Fact]
    public void Create_WhenTheMigratedFinalDueDisagreesWithTheCase_Fails()
    {
        using var fixture = Fixture(currentFinal: 5, snapshotFinal: 6);

        var report = Create(fixture);

        report.Passed.Should().BeFalse();
        report.Checks.Single(c => c.RuleVersion == "legacy-current" && c.ExpectedPeriod == "P4M").Pass.Should().BeFalse();
        report.Messages.Should().Contain(m => m.StartsWith("FAILED regression", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_WhenRule176AlsoDiffersInSomethingElse_Fails()
    {
        // The offsets still match the case, but the snapshot tests another Action name: the drafts would differ by more than the offset.
        using var fixture = Fixture(currentFinal: 4, snapshotFinal: 6, snapshotActionName: "Other Notice Received");

        var report = Create(fixture);

        report.Checks.Should().OnlyContain(c => c.Pass);
        report.Passed.Should().BeFalse();
        JsonDocument.Parse(report.Render()).RootElement.GetProperty("case051").GetProperty("ruleDifferencesActual")
            .EnumerateArray().Select(e => e.GetString()).Should().Equal("conditions", "finalDueOffset");
    }

    [Fact]
    public void Render_RecordsExpectedActualAndResult_AsMigratedDraft()
    {
        using var fixture = Fixture(currentFinal: 4, snapshotFinal: 6);

        using var json = JsonDocument.Parse(Create(fixture).Render());

        var root = json.RootElement;
        root.GetProperty("assurance").GetString().Should().Be("migrated-draft");
        root.GetProperty("result").GetString().Should().Be("pass");
        var diff = root.GetProperty("diff");
        diff.GetProperty("rulesInBoth").GetInt32().Should().Be(3);
        diff.GetProperty("offsetsChanged").GetProperty("measured").GetInt32().Should().Be(1);
        diff.GetProperty("generatedChangedUnexplained").GetArrayLength().Should().Be(0);
        var check = root.GetProperty("case051").GetProperty("checks")[0];
        check.GetProperty("expectedRolled").GetString().Should().NotBeNullOrEmpty();
        check.GetProperty("actualRolled").GetString().Should().Be(check.GetProperty("expectedRolled").GetString());
        check.GetProperty("pass").GetBoolean().Should().BeTrue();
    }

    [Theory]
    [InlineData(4, "P4M")]
    [InlineData(12, "P1Y")]
    [InlineData(18, "P1Y6M")]
    [InlineData(120, "P10Y")]
    public void Period_WritesCanonicalSchemaV1Periods(long months, string expected)
    {
        RegressionReport.Period(months).Should().Be(expected);
    }

    [Fact]
    public void Program_RegressionCommand_WritesTheReportAndExitsOk()
    {
        using var fixture = Fixture(currentFinal: 4, snapshotFinal: 6);
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = Program.Run(["regression", "--legacy", fixture.Folder, "--out", fixture.Output, "--golden", GoldenFolder(), "--expect-rules", "3", "--expect-changes", FixtureCountsArgument], stdout, stderr);

        exit.Should().Be(ExitCodes.Ok, stderr.ToString());
        fixture.OutputFiles().Should().Contain(RegressionReport.File);
    }

    [Fact]
    public void Program_RegressionCommand_WhenTheCaseFails_ExitsRegressionFailedAndStillWritesTheReport()
    {
        using var fixture = Fixture(currentFinal: 5, snapshotFinal: 6);
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = Program.Run(["regression", "--legacy", fixture.Folder, "--out", fixture.Output, "--golden", GoldenFolder(), "--expect-rules", "3", "--expect-changes", FixtureCountsArgument], stdout, stderr);

        exit.Should().Be(ExitCodes.RegressionFailed);
        fixture.OutputFiles().Should().Contain(RegressionReport.File);
        stderr.ToString().Should().Contain("FAILED regression");
    }

    [Fact]
    public void Program_RegressionCommand_WhenTheGoldenFolderLacksTheCase_ExitsMissingInput()
    {
        using var fixture = Fixture(currentFinal: 4, snapshotFinal: 6);
        var empty = Path.Combine(fixture.Output, "no-golden");
        Directory.CreateDirectory(empty);

        var exit = Program.Run(["regression", "--legacy", fixture.Folder, "--out", fixture.Output, "--golden", empty, "--expect-rules", "3", "--expect-changes", FixtureCountsArgument], new StringWriter(), new StringWriter());

        exit.Should().Be(ExitCodes.MissingInput);
    }
}
