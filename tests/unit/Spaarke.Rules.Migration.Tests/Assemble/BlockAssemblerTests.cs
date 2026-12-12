using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Tests.Support;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Assemble;

/// <summary>
/// The block assembler on invented legacy rows (the real rules are not in the repository; the full plan runs
/// against them through <c>assemble</c> and its drafts are validated against schema v1).
/// </summary>
public class BlockAssemblerTests
{
    private const string Trigger = "Non-Final Rejection Received";
    private const string Ssp = "Respond";
    private const string Ext = "Respond ext";
    private const string Bar = "Respond bar";

    /// <summary>Trigger 10, tiers 11 and 12 (T-MISS), miss rule 13, closing rule 14 (document code A...).</summary>
    private static LegacyRows Chain() => new LegacyRows()
        .Rule(10, "5").When(10, LegacyRows.ActionType, Trigger).Task(10, Ssp, LegacyRows.ActionDate, 3, 6)
        .Rule(11, "3").WhenMissed(11, Ssp).Task(11, Ext, LegacyRows.BaseDate, 4, 6).SetStatus(11, Ssp, "Missed")
        .Rule(12, "3").WhenMissed(12, Ext).Task(12, Bar, LegacyRows.BaseDate, 6, 6).SetStatus(12, Ext, "Missed")
        .Rule(13, "3").WhenMissed(13, Bar).SetStatus(13, Bar, "Missed").CompleteToday(13, Bar)
        .Rule(14, "2").When(14, LegacyRows.DocumentCode, "A...")
        .SetStatus(14, Ssp, "Completed ").SetStatus(14, Ext, "Completed").SetStatus(14, Bar, "Completed");

    private static BlockSpec Spec(
        IReadOnlyList<MemberSpec>? members = null,
        IReadOnlyList<ClosingSpec>? closings = null,
        IReadOnlyList<DuplicateSpec>? duplicates = null,
        IReadOnlyList<long>? missed = null) => new(
        File: "US/TEST.json",
        RuleKey: "US-PAT-TEST",
        Title: "Invented block",
        Office: "US",
        Trigger: "US.PAT.OA.NONFINAL.MAILED",
        Slot: "US-PAT-TEST",
        Calendar: "USPTO",
        Confidence: "medium",
        Members: members ??
        [
            new MemberSpec("ssp", 10, "PAT.RESP.OA", "Mandatory", "RESPONSE", "forward"),
            new MemberSpec("ext1", 11, "PAT.RESP.OA", "Recommended", "RESPONSE", "forward", After: "ssp"),
            new MemberSpec("bar", 12, "PAT.RESP.OA", "Mandatory", "RESPONSE", "forward", After: "ext1", Terminal: true),
        ],
        Groups: [new GroupSpec("RESPONSE", "firstCompletes", Inferred: true)],
        Closings: closings ?? [new ClosingSpec(14, new Dictionary<string, string> { ["A..."] = SpikeSpecs.ResponseFiled })],
        MissedRules: missed ?? [13],
        Duplicates: duplicates ?? [],
        KnownFindings: [],
        SchemaGaps: []);

    private static AssembledDraft Assemble(LegacyRows rows, BlockSpec spec)
    {
        using var fixture = new LegacyFixture();
        rows.ApplyTo(fixture);
        var (data, rules) = fixture.Load();
        return BlockAssembler.Assemble(spec, rules.ToDictionary(r => r.Id), data.Lookups);
    }

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    [Fact]
    public void Assemble_BuildsTiersFromTheLegacyOffsetsAsADraftInConfirmMode()
    {
        var draft = Assemble(Chain(), Spec());
        var document = draft.Document;

        Text(document["assurance"]).Should().Be("migrated-draft");
        draft.MigratedFrom.Should().Equal(10, 11, 12, 13, 14);
        var members = document["members"]!.AsArray();
        members.Select(m => Text(m!["formula"]![1]!["period"])).Should().Equal("P3M", "P4M", "P6M");
        members.Select(m => Text(m!["activation"]!["on"])).Should().AllBe("trigger", "T-MISS tiers are created with the block (design 8.8)");
        members.Select(m => Text(m!["formula"]![0]!["kind"])).Should().AllBe("actionBaseDate");
        Text(members[0]!["finalDueMember"]).Should().Be("bar");
        Text(members[1]!["finalDueMember"]).Should().Be("bar");
        members[2]!["finalDueMember"].Should().BeNull("the bar's final due date is its own due date");
        members[2]!["terminal"]!.GetValue<bool>().Should().BeTrue();

        var group = document["closureGroups"]![0]!;
        Text(group["closeGate"]).Should().Be("Confirm");
        group["inferred"]!.GetValue<bool>().Should().BeTrue();
        Text(group["closingActions"]![0]!["actionTypeCode"]).Should().Be(SpikeSpecs.ResponseFiled);
        Text(group["closingActions"]![0]!["target"]).Should().Be("allOpen");

        draft.Findings.Select(f => f.GapId).Should().Equal(SpikeGaps.MissedWritesCompletionDate);
        document["gaps"]!.AsArray().Select(Text).Should().Contain([SpikeGaps.MissedWritesCompletionDate, SpikeGaps.NoEffectiveDates]);
    }

    [Fact]
    public void Assemble_StopsWhenATierDoesNotFollowThePreviousTask()
    {
        var rows = new LegacyRows()
            .Rule(10, "5").When(10, LegacyRows.ActionType, Trigger).Task(10, Ssp, LegacyRows.ActionDate, 3, 6)
            .Rule(11, "3").WhenMissed(11, "Some other task").Task(11, Ext, LegacyRows.BaseDate, 4, 6)
            .Rule(12, "3").WhenMissed(12, Ext).Task(12, Bar, LegacyRows.BaseDate, 6, 6);

        var act = () => Assemble(rows, Spec(closings: [], missed: []));

        act.Should().Throw<AssemblyException>().WithMessage("*subject chain is broken*");
    }

    [Fact]
    public void Assemble_StopsWhenTheTriggerIsNotTheActionThePlanNames()
    {
        var rows = Chain();
        var spec = Spec() with { Trigger = "US.PAT.OA.FINAL.MAILED" };

        var act = () => Assemble(rows, spec);

        act.Should().Throw<AssemblyException>().WithMessage("*not triggered by the Action*");
    }

    [Fact]
    public void Assemble_StopsWhenADuplicateTierContradictsItsMember()
    {
        var rows = Chain().Rule(15, "3").WhenMissed(15, Ssp).Task(15, "Respond ext copy", LegacyRows.BaseDate, 5, 6);

        var act = () => Assemble(rows, Spec(duplicates: [new DuplicateSpec(15, "ext1")]));

        act.Should().Throw<AssemblyException>().WithMessage("*contradict*");
    }

    [Fact]
    public void Assemble_MergesADuplicateTierThatRepeatsItsMember()
    {
        var rows = Chain().Rule(15, "3").WhenMissed(15, Ssp).Task(15, "Respond ext copy", LegacyRows.BaseDate, 4, 6);

        var draft = Assemble(rows, Spec(duplicates: [new DuplicateSpec(15, "ext1")]));

        draft.MigratedFrom.Should().Contain(15);
        draft.Findings.Should().ContainSingle(f => f.GapId == SpikeGaps.DuplicateTierRule).Which.RuleIds.Should().Equal(11, 15);
    }

    [Fact]
    public void Assemble_RecordsAClosingRuleThatClosesFewerMembersOrAnotherBlocksTask()
    {
        var rows = new LegacyRows()
            .Rule(10, "5").When(10, LegacyRows.ActionType, Trigger).Task(10, Ssp, LegacyRows.ActionDate, 3, 6)
            .Rule(11, "3").WhenMissed(11, Ssp).Task(11, Ext, LegacyRows.BaseDate, 4, 6)
            .Rule(12, "3").WhenMissed(12, Ext).Task(12, Bar, LegacyRows.BaseDate, 6, 6)
            .Rule(14, "2").When(14, LegacyRows.DocumentCode, "A...")
            .SetStatus(14, Ssp, "Completed").SetStatus(14, "File appeal", "Closed - No Action Required");

        var draft = Assemble(rows, Spec(missed: []));

        draft.Findings.Select(f => f.GapId).Should().Equal(SpikeGaps.CrossBlockClosure, SpikeGaps.ClosingNarrowerThanGroup);
    }

    [Fact]
    public void Assemble_StopsWhenAClosingRuleTestsASignalThePlanDoesNotMap()
    {
        var rows = Chain().When(14, LegacyRows.DocumentCode, "XYZ");

        var act = () => Assemble(rows, Spec());

        act.Should().Throw<AssemblyException>().WithMessage("*does not map*");
    }

    [Fact]
    public void Assemble_ReportsATriggerConditionTheDraftDoesNotCarry()
    {
        var rows = Chain().When(10, LegacyRows.DocumentCode, "ZZZ");

        var draft = Assemble(rows, Spec());

        var finding = draft.Findings.Should().ContainSingle(f => f.GapId == SpikeGaps.TriggerConditionNotCarried).Subject;
        finding.RuleIds.Should().Equal(10);
        finding.Informational.Should().BeFalse();
        draft.Document["gaps"]!.AsArray().Select(Text).Should().Contain(SpikeGaps.TriggerConditionNotCarried);
    }

    [Fact]
    public void Assemble_ReportsAnActionDateIsSetConditionAsInformationalOnly()
    {
        var rows = Chain().When(10, LegacyRows.ActionDate, "Null", LegacyRows.NotEqualTo);

        var draft = Assemble(rows, Spec());

        var finding = draft.Findings.Should().ContainSingle(f => f.GapId == SpikeGaps.TriggerConditionNotCarried).Subject;
        finding.Informational.Should().BeTrue();
        draft.Document["gaps"]!.AsArray().Select(Text).Should().NotContain(SpikeGaps.TriggerConditionNotCarried, "an informational finding does not change the draft");
    }

    [Fact]
    public void Assemble_ReportsNothingWhenTheTriggerRuleTestsOnlyTheTriggerAction()
    {
        var draft = Assemble(Chain(), Spec());

        draft.Findings.Should().NotContain(f => f.GapId == SpikeGaps.TriggerConditionNotCarried);
    }

    [Fact]
    public void Assemble_StopsWithIdsOnlyWhenTwoMembersCreateTheSameTaskLabel()
    {
        var rows = new LegacyRows()
            .Rule(10, "5").When(10, LegacyRows.ActionType, Trigger).Task(10, Ssp, LegacyRows.ActionDate, 3, 6)
            .Rule(11, "3").WhenMissed(11, Ssp).Task(11, Ssp, LegacyRows.BaseDate, 4, 6);
        var spec = Spec(
            members:
            [
                new MemberSpec("ssp", 10, "PAT.RESP.OA", "Mandatory", "RESPONSE", "forward"),
                new MemberSpec("ext1", 11, "PAT.RESP.OA", "Mandatory", "RESPONSE", "forward", After: "ssp", Terminal: true),
            ],
            closings: [],
            missed: []);

        var act = () => Assemble(rows, spec);

        var message = act.Should().Throw<AssemblyException>().Which.Message;
        message.Should().Contain("ssp").And.Contain("ext1").And.Contain("10").And.Contain("11");
        message.Should().NotContainEquivalentOf(Ssp, "a Task label is legacy text and stays out of messages");
    }

    [Fact]
    public void Assemble_ActivatesAnExtensionFiledTierOnTheExtendedOutcome()
    {
        var rows = new LegacyRows()
            .Rule(10, "5").When(10, LegacyRows.ActionType, Trigger).Task(10, Ssp, LegacyRows.ActionDate, 2, 6)
            .Rule(11, "3").When(11, LegacyRows.Subject, Ssp).When(11, LegacyRows.Status, "Extension Filed").Task(11, Bar, LegacyRows.BaseDate, 6, 6);
        var spec = Spec(
            members:
            [
                new MemberSpec("ssp", 10, "PAT.RESP.EXAM", "Mandatory", "RESPONSE", "forward"),
                new MemberSpec("bar", 11, "PAT.RESP.EXAM", "Mandatory", "RESPONSE", "forward", After: "ssp", Terminal: true),
            ],
            closings: [],
            missed: []);

        var draft = Assemble(rows, spec);

        var activation = draft.Document["members"]![1]!["activation"]!;
        Text(activation["on"]).Should().Be("outcome");
        Text(activation["member"]).Should().Be("ssp");
        Text(activation["outcome"]).Should().Be("Extended");
        draft.Findings.Select(f => f.GapId).Should().Equal(SpikeGaps.NoClosingRule);
    }

    [Fact]
    public void Assemble_LeavesOutAFinalDueDateThatNoTerminalMemberCarries()
    {
        var rows = new LegacyRows()
            .Rule(10, "5").When(10, LegacyRows.ActionType, Trigger).Task(10, "Hearing", LegacyRows.ActionDate, 0, 0)
            .Rule(11, "3").When(11, LegacyRows.Subject, "Hearing").Task(11, "Submissions", LegacyRows.DueDate, -2, -1);
        var spec = Spec(
            members:
            [
                new MemberSpec("hearing", 10, "PAT.ORAL_PROCEEDINGS.HEARING", "Mandatory", "RESPONSE", "none"),
                new MemberSpec("submissions", 11, "PAT.ORAL_PROCEEDINGS.SUBMISSIONS", "Mandatory", "RESPONSE", "backward", After: "hearing", AnchorOnAfter: true),
            ],
            closings: [],
            missed: []) with
        { Groups = [new GroupSpec("RESPONSE", "each", Inferred: false)] };

        var draft = Assemble(rows, spec);

        var members = draft.Document["members"]!.AsArray();
        members[0]!["formula"]!.AsArray().Should().HaveCount(2, "a zero offset adds no step");
        Text(members[1]!["formula"]![0]!["kind"]).Should().Be("memberDate");
        Text(members[1]!["formula"]![1]!["op"]).Should().Be("minus");
        Text(members[1]!["formula"]![2]!["mode"]).Should().Be("backward");
        members[1]!["finalDueMember"].Should().BeNull();
        draft.Findings.Should().ContainSingle(f => f.GapId == SpikeGaps.FinalDueWithoutMember).Which.RuleIds.Should().Equal(11);
        Text(draft.Document["closureGroups"]![0]!["closeGate"]).Should().Be("Confirm");
    }

    [Theory]
    [InlineData('M', 3, "P3M")]
    [InlineData('M', 12, "P1Y")]
    [InlineData('M', 18, "P1Y6M")]
    [InlineData('M', 120, "P10Y")]
    [InlineData('D', 14, "P14D")]
    public void Period_IsCanonical(char unit, long amount, string expected) =>
        DraftJson.Period(unit, amount).Should().Be(expected);

    [Fact]
    public void Period_OfZeroIsNoneAndANegativeAmountIsRefused()
    {
        DraftJson.Period('M', 0).Should().BeNull();
        DraftJson.Period(new Offset("Task/Action.Due Date", 'M', -2)).Should().Be("P2M", "the sign is the operator");
        var act = () => DraftJson.Period('M', -1);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
