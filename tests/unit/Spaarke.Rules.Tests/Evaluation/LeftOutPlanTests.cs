using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Explanation;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// Task 408b-2: the evaluator knows the Tasks a person left out when recording an Action (<see cref="EvaluationContext.LeftOut"/>). In an open block their
/// due dates still count for the later Tasks; from a block that is not open nothing is planned, and the plan names what is not.
/// </summary>
public sealed class LeftOutPlanTests
{
    private const string Key = "US-PAT-OA-NONFINAL";
    private const string Later = "US.PAT.INTERVIEW.HELD";
    private static readonly string BlockId = BlockKeys.BlockId("action-0001", Key, 1);
    private static readonly LocalDate SspDue = new(2027, 3, 1);
    private static readonly LocalDate BarDue = new(2027, 6, 1);

    private const string FromBar = """[ { "op": "anchor", "kind": "memberDate", "member": "bar", "date": "due", "basis": "rolled" }, { "op": "plus", "period": "P14D" }, { "op": "roll", "mode": "none" } ]""";
    private const string FromComputedBar = """[ { "op": "anchor", "kind": "memberDate", "member": "bar", "date": "due", "basis": "computed" }, { "op": "plus", "period": "P14D" }, { "op": "roll", "mode": "none" } ]""";
    private const string FromCompletedBar = """[ { "op": "anchor", "kind": "memberDate", "member": "bar", "date": "completion" }, { "op": "plus", "period": "P14D" }, { "op": "roll", "mode": "none" } ]""";
    private const string FromTheAction = """[ { "op": "anchor", "kind": "actionBaseDate" }, { "op": "plus", "period": "P14D" }, { "op": "roll", "mode": "none" } ]""";
    private const string OnLater = """{ "on": "action", "actionTypeCode": "US.PAT.INTERVIEW.HELD" }""";

    // ── the block is open through another member ────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A later Task calculated from a left-out one is planned with the same date as if nothing had been left out; its trace names the block and the member")]
    public void OpenBlock_FormulaFromALeftOutMember()
    {
        CompiledRule[] rules = [Rule(("report", OnLater, FromBar, null))];

        var plan = Plan(rules, [Open(Real("ssp", SspDue))], [LeftOut(("bar", BarDue))]);
        var asCreated = Assert.Single(Tasks(Plan(rules, [Open(Real("ssp", SspDue), Real("bar", BarDue))], [])));

        var report = Assert.Single(Tasks(plan));
        Assert.Empty(plan.Diagnostics);
        Assert.Equal("2027-06-15", Iso(report.DueDate));
        Assert.Equal((asCreated.IntentId, asCreated.DueDate, asCreated.ComputedDate, asCreated.BlockId), (report.IntentId, report.DueDate, report.ComputedDate, report.BlockId));
        Assert.Equal([("block.id", BlockId), ("member.bar.due.rolled", "2027-06-01"), ("block.leftOut.bar", BlockId)], Facts(report).Skip(1));
        Assert.Equal(Facts(asCreated), Facts(report).SkipLast(1)); // the control: a Task of the docket is not traced as left out
        Snapshot.Assert("plan.left-out-formula", RuleExplainer.ExplainPlan(plan, _ => null));
    }

    [Fact(DisplayName = "A later Task takes its final due date from a left-out one, and its trace says so")]
    public void OpenBlock_FinalDueFromALeftOutMember()
    {
        CompiledRule[] rules = [Rule(("report", OnLater, FromTheAction, "bar"))];

        var report = Assert.Single(Tasks(Plan(rules, [Open(Real("ssp", SspDue))], [LeftOut(("bar", BarDue))])));
        var asCreated = Assert.Single(Tasks(Plan(rules, [Open(Real("ssp", SspDue), Real("bar", BarDue))], [])));

        Assert.Equal(BarDue, report.FinalDueDate);
        Assert.Equal(asCreated.FinalDueDate, report.FinalDueDate);
        Assert.Contains(("block.leftOut.bar", BlockId), Facts(report));
        Assert.DoesNotContain(Facts(asCreated), fact => fact.Name.StartsWith("block.leftOut", StringComparison.Ordinal));
        Assert.Null(Assert.Single(Tasks(Plan(rules, [Open(Real("ssp", SspDue))], []))).FinalDueDate); // the control: without the input the date is lost
    }

    [Theory(DisplayName = "A formula that reads the computed or the completion date of a left-out Task answers as for a Task of the docket without that date")]
    [InlineData(FromComputedBar, "member.bar.due.computed")]
    [InlineData(FromCompletedBar, "member.bar.completion")]
    public void OpenBlock_OnlyTheDueDateIsKnown(string formula, string missing)
    {
        CompiledRule[] rules = [Rule(("report", OnLater, formula, null))];

        var plan = Plan(rules, [Open(Real("ssp", SspDue))], [LeftOut(("bar", BarDue))]);

        Assert.Empty(plan.Intents);
        Assert.Equal([missing], Assert.Single(plan.Diagnostics).MissingFacts);
        Assert.Equal(PlanJson.Hash(Plan(rules, [Open(Real("ssp", SspDue), Real("bar", BarDue))], [])), PlanJson.Hash(plan));
    }

    [Fact(DisplayName = "A left-out remedy is planned by a new Action of the same type, and not again once the block holds it")]
    public void OpenBlock_LeftOutRemedy_NewActionPlansIt()
    {
        CompiledRule[] rules = [Rule(("report", OnLater, FromTheAction, null))];
        LeftOutBlock[] leftOut = [LeftOut((BlockKeys.Remedy(BlockId, "report"), new LocalDate(2027, 1, 26)))];

        var again = Plan(rules, [Open(Real("ssp", SspDue))], leftOut, Action(Later, new LocalDate(2027, 2, 12), "action-0011"));

        var report = Assert.Single(Tasks(again));
        Assert.Equal(BlockKeys.Remedy(BlockId, "report"), report.MemberKey);
        Assert.Equal("2027-02-26", Iso(report.DueDate));
        Assert.Empty(Plan(rules, [Open(Real("ssp", SspDue), Real(BlockKeys.Remedy(BlockId, "report"), report.DueDate!.Value))], leftOut, Action(Later, new LocalDate(2027, 3, 12), "action-0012")).Intents);
    }

    [Theory(DisplayName = "A miss or an outcome of a left-out Task adds nothing, the block open or not; of a Task that exists it does")]
    [InlineData("""{ "on": "missed", "member": "bar" }""", ContentCompletionOutcome.Missed)]
    [InlineData("""{ "on": "outcome", "member": "bar", "outcome": "Extended" }""", ContentCompletionOutcome.Extended)]
    public void MissOrOutcomeOfALeftOutMember_NeverFires(string activation, ContentCompletionOutcome outcome)
    {
        CompiledRule[] rules = [Rule(("next", activation, FromBar, null))];
        var about = Action("SYS.TASK.OUTCOME", new LocalDate(2027, 6, 2), "action-0009", regarding: new ActionRegarding { BlockId = BlockId, MemberKey = "bar", Outcome = outcome });
        LeftOutBlock[] leftOut = [LeftOut(("bar", BarDue))];

        var open = Plan(rules, [Open(Real("ssp", SspDue))], leftOut, about);
        var notOpen = Plan(rules, [], leftOut, about);

        Assert.Empty(open.Intents);
        Assert.Empty(open.Diagnostics);
        Assert.Empty(notOpen.Intents);
        Assert.Empty(notOpen.Diagnostics);

        // The member exists after all (a later Action created it): the Task counts, not the entry.
        var exists = Assert.Single(Tasks(Plan(rules, [Open(Real("ssp", SspDue), Real("bar", new LocalDate(2027, 7, 1)))], leftOut, about)));
        Assert.Equal("2027-07-15", Iso(exists.DueDate));
        Assert.DoesNotContain(Facts(exists), fact => fact.Name.StartsWith("block.leftOut", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "The closes of an open block are the same whatever was left out of it")]
    public void OpenBlock_ClosesAreUnchanged()
    {
        CompiledRule[] rules = [Rule()];
        var filed = Action(ResponseFiledAction, new LocalDate(2027, 2, 1), "action-0020");

        var plan = Plan(rules, [Open(Real("ssp", SspDue))], [LeftOut(("bar", BarDue))], filed);

        Assert.NotEmpty(plan.Intents.OfType<CloseTaskIntent>());
        Assert.Equal(PlanJson.Hash(Plan(rules, [Open(Real("ssp", SspDue))], [], filed)), PlanJson.Hash(plan));
        Assert.Empty(Plan(rules, [], [LeftOut(("bar", BarDue))], filed).Intents); // a block that is not open is not closed either
    }

    [Fact(DisplayName = "A left-out Task of another block of the same rule changes nothing in this one")]
    public void AnotherBlockOfTheRule_HasNoEffect()
    {
        CompiledRule[] rules = [Rule(("report", OnLater, FromBar, "bar"))];
        var other = BlockKeys.BlockId("action-0005", Key, 1);
        OpenBlock[] blocks = [Open(Real("ssp", SspDue)), new OpenBlock { BlockId = other, RuleKey = Key, RuleVersion = 1, Members = [Real("ssp", SspDue)] }];
        LeftOutBlock[] ofTheOther = [new() { BlockId = other, RuleKey = Key, RuleVersion = 1, Members = [new LeftOutMember { MemberKey = "bar", DueDate = BarDue }] }];

        var plan = Plan(rules, blocks, ofTheOther);

        Assert.Equal(other, Assert.Single(Tasks(plan)).BlockId);
        Assert.Equal(["member.bar.due.rolled"], Assert.Single(plan.Diagnostics).MissingFacts); // this block: the date is as unknown as without the entry
    }

    [Theory(DisplayName = "What was left out earlier takes no Task from a later Action while the block is open, whatever its class: every Task planned without the entry is planned with it")]
    [InlineData("Mandatory")]
    [InlineData("Recommended")]
    [InlineData("Optional")]
    public void OpenBlock_TakesNoTaskAway(string taskClass)
    {
        CompiledRule[] rules = [Rule(taskClass, ("report", OnLater, FromTheAction, null), ("second", OnLater, FromTheAction, "bar"), ("third", OnLater, FromBar, null))];

        var without = Tasks(Plan(rules, [Open(Real("ssp", SspDue))], []));
        var with = Tasks(Plan(rules, [Open(Real("ssp", SspDue))], [LeftOut(("bar", BarDue))]));

        Assert.Equal(["report", "second"], without.Select(MemberOf));
        Assert.Equal(["report", "second", "third"], with.Select(MemberOf)); // the third is only known with the entry, and is planned

        static string MemberOf(CreateTaskIntent task) => task.MemberKey[(task.MemberKey.LastIndexOf('/') + 1)..];
    }

    [Fact(DisplayName = "From a block that is not open a Mandatory Task is not planned with or without the entry; with it the plan names the Task")]
    public void NotOpen_AMandatoryTaskIsNamed()
    {
        CompiledRule[] rules = [Rule("Mandatory", ("report", OnLater, FromTheAction, null))];

        Assert.Empty(Plan(rules, [], []).Intents);
        var named = Plan(rules, [], [LeftOut(("bar", BarDue))]);

        Assert.Empty(named.Intents);
        Assert.Equal((PlanDiagnosticKind.LeftOutByPerson, "report"), (Assert.Single(named.Diagnostics).Kind, named.Diagnostics[0].MemberKey));
    }

    // ── the block is not open ───────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Every base Task was left out: a later Action plans nothing from the block and names each member it would have added, in declared order, with no text and no date")]
    public void NotOpen_AllBaseMembersLeftOut()
    {
        CompiledRule[] rules = [Rule(("report", OnLater, FromTheAction, null), ("next", """{ "on": "missed", "member": "bar" }""", FromBar, null), ("second", OnLater, FromBar, "bar"))];

        var plan = Plan(rules, [], [LeftOut(("ssp", SspDue), ("ext1", null), ("ext2", null), ("bar", BarDue))]);

        Assert.Empty(plan.Intents);
        Assert.Equal(
            [(PlanDiagnosticKind.LeftOutByPerson, Key, "report"), (PlanDiagnosticKind.LeftOutByPerson, Key, "second")],
            plan.Diagnostics.Select(d => (d.Kind, d.RuleKey!, d.MemberKey!)));
        Assert.All(plan.Diagnostics, d =>
        {
            Assert.Empty(d.Message);
            Assert.Empty(d.MissingFacts);
            Assert.False(d.IsAboutTheOutcome());
        });
        Snapshot.Assert("plan.left-out-not-open", RuleExplainer.ExplainPlan(plan, _ => null));
    }

    [Fact(DisplayName = "One Task was completed, so the block is not open, while another was left out: a later Action, or the completion itself, plans nothing and says so")]
    public void NotOpen_KeptMemberCompleted()
    {
        CompiledRule[] rules = [Rule(("report", OnLater, FromTheAction, null), ("next", """{ "on": "outcome", "member": "ssp", "outcome": "Extended" }""", FromTheAction, null))];
        LeftOutBlock[] leftOut = [LeftOut(("bar", BarDue))];

        var later = Plan(rules, [], leftOut);
        var extended = Plan(rules, [], leftOut, Action("SYS.TASK.EXTENDED", SspDue, "action-0009", regarding: new ActionRegarding { BlockId = BlockId, MemberKey = "ssp", Outcome = ContentCompletionOutcome.Extended }));

        Assert.Empty(later.Intents);
        Assert.Equal((PlanDiagnosticKind.LeftOutByPerson, "report"), (Assert.Single(later.Diagnostics).Kind, later.Diagnostics[0].MemberKey));
        Assert.Empty(extended.Intents);
        Assert.Equal((PlanDiagnosticKind.LeftOutByPerson, "next"), (Assert.Single(extended.Diagnostics).Kind, extended.Diagnostics[0].MemberKey));
        Assert.Empty(Plan(rules, [], [LeftOut()]).Diagnostics); // the control: an entry with no member says nothing
    }

    [Fact(DisplayName = "An Action that would have added nothing says nothing about a block that is not open")]
    public void NotOpen_UnrelatedAction_SaysNothing()
    {
        var plan = Plan([Rule(("report", OnLater, FromTheAction, null))], [], [LeftOut(("bar", BarDue))], Action("US.PAT.OTHER.ACTION", SspDue, "action-0030"));

        Assert.Empty(plan.Intents);
        Assert.Empty(plan.Diagnostics);
    }

    [Fact(DisplayName = "A left-out Task of a rule version the release does not have has no effect; an open block of it is reported as before")]
    public void RuleVersionNotInTheRelease()
    {
        CompiledRule[] rules = [Rule(("report", OnLater, FromTheAction, null))];
        LeftOutBlock[] leftOut = [new() { BlockId = "block-of-version-2", RuleKey = Key, RuleVersion = 2, Members = [new LeftOutMember { MemberKey = "bar", DueDate = BarDue }] }];
        OpenBlock[] open = [new() { BlockId = "block-of-version-2", RuleKey = Key, RuleVersion = 2 }];

        Assert.Empty(Plan(rules, [], leftOut).Diagnostics);
        Assert.Equal(PlanJson.Hash(Plan(rules, open, [])), PlanJson.Hash(Plan(rules, open, leftOut)));
        Assert.Equal(PlanDiagnosticKind.ContentDefect, Assert.Single(Plan(rules, open, leftOut).Diagnostics).Kind);
    }

    [Fact(DisplayName = "The order of the entries does not change the plan; two blocks each say what is not planned")]
    public void OrderOfTheEntries_DoesNotMatter()
    {
        CompiledRule[] rules = [Rule(("report", OnLater, FromTheAction, null))];
        LeftOutBlock[] entries = [LeftOut(("bar", BarDue)), new() { BlockId = BlockKeys.BlockId("action-0005", Key, 1), RuleKey = Key, RuleVersion = 1, Members = [new LeftOutMember { MemberKey = "ssp" }] }];

        var plan = Plan(rules, [], entries);

        Assert.Equal(2, plan.Diagnostics.Count); // one for each block
        Assert.Equal(PlanJson.Hash(plan), PlanJson.Hash(Plan(rules, [], [.. entries.Reverse()])));
    }

    private static CompiledRule Rule(params (string Key, string Activation, string Formula, string? FinalDue)[] later) => Rule("Optional", later);

    private static CompiledRule Rule(string taskClass, params (string Key, string Activation, string Formula, string? FinalDue)[] later) => Compile(Variant(NonFinal(), Key, rule =>
    {
        foreach (var (key, activation, formula, finalDue) in later)
        {
            var member = JsonNode.Parse("""{ "taskType": "PAT.REPORT.CLIENT", "class": "Optional", "closureGroup": "RESPONSE", "closeMode": "quick", "gate": "Auto" }""")!.AsObject();
            member["class"] = taskClass;
            member["key"] = key;
            member["activation"] = JsonNode.Parse(activation);
            member["formula"] = JsonNode.Parse(formula);
            if (finalDue is not null)
            {
                member["finalDueMember"] = finalDue;
            }

            rule["members"]!.AsArray().Add(member);
        }
    }));

    private static OutcomePlan Plan(CompiledRule[] rules, OpenBlock[] blocks, LeftOutBlock[] leftOut, EvaluationAction? action = null) =>
        Evaluator.Evaluate(Context(action ?? Action(Later, new LocalDate(2027, 1, 12), "action-0010"), UsPatent(), rules, blocks, leftOut: leftOut));

    private static OpenBlock Open(params OpenBlockMember[] members) => new() { BlockId = BlockId, RuleKey = Key, RuleVersion = 1, BaseDate = Mailed, Members = members };

    /// <summary>A member as the host reads it from the docket: its due date only.</summary>
    private static OpenBlockMember Real(string key, LocalDate due) => new() { MemberKey = key, DueDate = due };

    private static LeftOutBlock LeftOut(params (string Key, LocalDate? Due)[] members) => new()
    {
        BlockId = BlockId,
        RuleKey = Key,
        RuleVersion = 1,
        BaseDate = Mailed,
        Members = members.Select(m => new LeftOutMember { MemberKey = m.Key, DueDate = m.Due }).ToList(),
    };

    private static List<CreateTaskIntent> Tasks(OutcomePlan plan) => plan.Intents.OfType<CreateTaskIntent>().ToList();

    private static List<(string Name, string? Value)> Facts(CreateTaskIntent task) => task.Trace.Facts.Select(f => (f.Name, f.Value)).ToList();
}
