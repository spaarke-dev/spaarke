using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Tests.Support;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Assemble;

/// <summary>The cycle and signal-map assemblers and the <c>assemble</c> step of the runner, on invented rows.</summary>
public class CycleAndSignalMapTests
{
    private const string Renew = "Renew registration";

    private static CycleSpec Cycle() => new(
        File: "US/TEST-CYCLE.json",
        RuleKey: "US-TM-TEST",
        Title: "Invented cycle",
        Office: "US",
        Trigger: "US.TM.REGISTERED",
        FirstRuleId: 20,
        RecurrenceRuleId: 21,
        PeriodKind: "RENEWAL_TERM",
        Base: new JsonObject { ["kind"] = "assetDate", ["fact"] = "asset.dates.filing" },
        DueTaskType: "TM.RENEWAL",
        Calendar: "USPTO",
        Tests: () => [],
        Confidence: "medium",
        KnownFindings: [],
        SchemaGaps: []);

    private static LegacyRows CycleRows(int recurrenceFinal) => new LegacyRows()
        .Rule(20, "1").When(20, LegacyRows.FilingDate, "Null", LegacyRows.NotEqualTo).Task(20, Renew, LegacyRows.FilingDate, 120, 126)
        .Rule(21, "1,3").When(21, LegacyRows.Subject, Renew).When(21, LegacyRows.Status, "Completed").Task(21, Renew, LegacyRows.DueDate, 120, recurrenceFinal);

    private static AssembledDraft AssembleCycle(LegacyRows rows, CycleSpec? spec = null)
    {
        using var fixture = new LegacyFixture();
        rows.ApplyTo(fixture);
        var (data, rules) = fixture.Load();
        return CycleAssembler.Assemble(spec ?? Cycle(), rules.ToDictionary(r => r.Id), data.Lookups);
    }

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    [Fact]
    public void Cycle_TakesFirstPeriodPeriodAndGraceFromTheTwoRules()
    {
        var draft = AssembleCycle(CycleRows(recurrenceFinal: 126));

        var cycle = draft.Document["cycle"]!;
        Text(cycle["firstPeriod"]).Should().Be("P10Y");
        Text(cycle["period"]).Should().Be("P10Y");
        Text(cycle["grace"]!["period"]).Should().Be("P6M");
        cycle["until"]!["count"]!.GetValue<int>().Should().Be(CycleAssembler.PerpetualCount);
        Text(draft.Document["assurance"]).Should().Be("migrated-draft");
        draft.MigratedFrom.Should().Equal(20, 21);
        draft.Findings.Select(f => f.GapId).Should().Equal(SpikeGaps.AssetDateTrigger, SpikeGaps.PerpetualSeries);
    }

    [Fact]
    public void Cycle_StopsWhenTheTwoRulesGiveDifferentGracePeriods()
    {
        var act = () => AssembleCycle(CycleRows(recurrenceFinal: 132));

        act.Should().Throw<AssemblyException>().WithMessage("*different grace periods*");
    }

    [Fact]
    public void Cycle_StopsWithIdsOnlyWhenTheFinalDueDateIsBeforeTheDueDate()
    {
        var rows = new LegacyRows()
            .Rule(20, "1").When(20, LegacyRows.FilingDate, "Null", LegacyRows.NotEqualTo).Task(20, Renew, LegacyRows.FilingDate, 120, 118)
            .Rule(21, "1,3").When(21, LegacyRows.Subject, Renew).When(21, LegacyRows.Status, "Completed").Task(21, Renew, LegacyRows.DueDate, 120, 118);

        var act = () => AssembleCycle(rows);

        var message = act.Should().Throw<AssemblyException>().Which.Message;
        message.Should().Contain("20").And.Contain("21").And.Contain("grace");
        message.Should().NotContainEquivalentOf(Renew);
    }

    [Fact]
    public void Cycle_StopsWhenTheFirstRuleIsTriggeredByAnotherActionThanThePlan()
    {
        var rows = new LegacyRows()
            .Rule(20, "1").When(20, LegacyRows.ActionType, "Non-Final Rejection Received").Task(20, Renew, LegacyRows.ActionDate, 120, 126)
            .Rule(21, "1,3").When(21, LegacyRows.Subject, Renew).When(21, LegacyRows.Status, "Completed").Task(21, Renew, LegacyRows.DueDate, 120, 126);
        var spec = Cycle() with { Base = new JsonObject { ["kind"] = "actionBaseDate" }, Trigger = "US.TM.REGISTERED" };

        var act = () => AssembleCycle(rows, spec);

        act.Should().Throw<AssemblyException>().WithMessage("*not triggered by the Action*");
    }

    [Fact]
    public void Cycle_ReportsAConditionOfTheFirstRuleTheDraftDoesNotCarry()
    {
        var rows = new LegacyRows()
            .Rule(20, "1").When(20, LegacyRows.ActionType, "Non-Final Rejection Received").When(20, LegacyRows.DocumentCode, "ZZZ").When(20, LegacyRows.ActionDate, "Null", LegacyRows.NotEqualTo)
            .Task(20, Renew, LegacyRows.ActionDate, 120, 126)
            .Rule(21, "1,3").When(21, LegacyRows.Subject, Renew).When(21, LegacyRows.Status, "Completed").Task(21, Renew, LegacyRows.DueDate, 120, 126);
        var spec = Cycle() with { Base = new JsonObject { ["kind"] = "actionBaseDate" }, Trigger = "US.PAT.OA.NONFINAL.MAILED" };

        var draft = AssembleCycle(rows, spec);

        draft.Findings.Where(f => f.GapId == SpikeGaps.TriggerConditionNotCarried).Select(f => f.Informational).Should().BeEquivalentTo(new[] { false, true });
        draft.Document["gaps"]!.AsArray().Select(Text).Should().Contain(SpikeGaps.TriggerConditionNotCarried);
    }

    [Fact]
    public void SignalMap_DoesNotTurnADoesNotContainTestIntoAPositiveSignal()
    {
        using var fixture = new LegacyFixture();
        new LegacyRows()
            .Rule(30, "2", ruleType: 1).When(30, LegacyRows.DocumentCode, "PET.", LegacyRows.DoesNotContains).NewAction(30, "Petition Decision Received")
            .Rule(31, "2", ruleType: 1).When(31, LegacyRows.DocumentCode, "CTNF").NewAction(31, "Non-Final Rejection Received")
            .ApplyTo(fixture);
        var (data, rules) = fixture.Load();

        var result = SignalMapAssembler.Assemble(rules, RuleClassifier.ClassifyAll(rules, data.Lookups), data.Lookups, []);

        var entries = result.Document["entries"]!.AsArray().Select(e => e!.AsObject()).ToArray();
        entries.Select(e => Text(e["value"])).Should().Equal("CTNF");
        result.Findings.Should().ContainSingle(f => f.GapId == SpikeGaps.SignalNotEqualTo).Which.RuleIds.Should().Equal(30);
        result.MigratedFrom.Should().Equal(31);
    }

    [Fact]
    public void SignalMap_ConvertsDocumentRulesAndRecordsWhatDoesNotFit()
    {
        using var fixture = new LegacyFixture();
        new LegacyRows()
            .Rule(30, "2", ruleType: 1).When(30, LegacyRows.DocumentCode, "CTNF").NewAction(30, "Non-Final Rejection Received")
            .Rule(31, "2", ruleType: 1).When(31, LegacyRows.DocumentCode, "XYZ", LegacyRows.NotEqualTo).NewAction(31, "Odd Notice Received")
            .Rule(32, "2", ruleType: 1).When(32, LegacyRows.DocumentCode, "PET.", LegacyRows.Contains).NewAction(32, "Petition Decision Received")
            .Rule(33, "2", ruleType: 1).When(33, LegacyRows.Description, "Notice of Publication").NewAction(33, "Publication Notice Received")
            .Rule(34, "2", ruleType: 1, jurisdiction: "2").When(34, LegacyRows.DocumentCode, "EPCODE").NewAction(34, "Office Letter Received")
            .ApplyTo(fixture);
        var (data, rules) = fixture.Load();
        var analyses = RuleClassifier.ClassifyAll(rules, data.Lookups);

        var result = SignalMapAssembler.Assemble(rules, analyses, data.Lookups, []);

        var entries = result.Document["entries"]!.AsArray().Select(e => e!.AsObject()).ToArray();
        entries.Select(e => Text(e["value"])).Should().Equal("CTNF", "PET.", "Notice of Publication");
        var ctnf = entries[0];
        Text(ctnf["actionTypeCode"]).Should().Be("US.PAT.OA.NONFINAL.MAILED");
        Text(ctnf["precedence"]).Should().Be("structuredCode");
        Text(ctnf["maxTrust"]).Should().Be("yellow");
        ctnf["fixtures"]!.AsArray().Should().HaveCount(4);
        Text(entries[1]["matchMode"]).Should().Be("prefix");
        Text(entries[2]["signalKind"]).Should().Be("titlePhrase");
        Text(entries[2]["matchMode"]).Should().Be("exact");
        entries.Select(e => Text(e["id"])).Should().Equal("US-0001", "US-0002", "US-0003");
        Text(result.Document["assurance"]).Should().Be("migrated-draft");
        result.Findings.Select(f => f.GapId).Should().Equal(SpikeGaps.SignalNotEqualTo, SpikeGaps.SignalContainsOnTitle);
        result.MigratedFrom.Should().Equal(30, 32, 33);
    }

    [Fact]
    public void SignalMap_RecordsOneSignalMappedToSeveralActionTypes()
    {
        using var fixture = new LegacyFixture();
        new LegacyRows()
            .Rule(30, "2", ruleType: 1).When(30, LegacyRows.DocumentCode, "ABC").NewAction(30, "First Thing Received")
            .Rule(31, "2", ruleType: 1).When(31, LegacyRows.DocumentCode, "ABC").NewAction(31, "Second Thing Received")
            .ApplyTo(fixture);
        var (data, rules) = fixture.Load();

        var result = SignalMapAssembler.Assemble(rules, RuleClassifier.ClassifyAll(rules, data.Lookups), data.Lookups, []);

        result.Findings.Should().ContainSingle(f => f.GapId == SpikeGaps.SignalSeveralActionTypes).Which.RuleIds.Should().Equal(30, 31);
        result.Counts["valuesWithSeveralActionTypes"].Should().Be(1);
    }

    [Fact]
    public void Run_WithAssembleStopsAndWritesNothingWhenThePlannedRulesAreMissing()
    {
        using var fixture = new LegacyFixture();

        var result = MigrationRunner.Run(new MigrationRequest(fixture.Folder, ExpectedRules: 2, Freeze: true, Classify: true, Vocabulary: true, Assemble: true));

        result.ExitCode.Should().Be(ExitCodes.AssemblyStopped);
        result.Reports.Should().BeEmpty();
        result.Drafts.Should().BeEmpty();
        result.Messages.Should().ContainSingle().Which.Should().Contain("not in the legacy data");
    }

    [Fact]
    public void Run_WithoutAssembleWritesNoDraftsAndNoAssemblyReport()
    {
        using var fixture = new LegacyFixture();

        var result = MigrationRunner.Run(new MigrationRequest(fixture.Folder, ExpectedRules: 2, Freeze: false, Classify: true, Vocabulary: false));

        result.Drafts.Should().BeEmpty();
        result.Reports.Keys.Should().NotContain(SpikeAssembly.ReportFile);
    }
}
