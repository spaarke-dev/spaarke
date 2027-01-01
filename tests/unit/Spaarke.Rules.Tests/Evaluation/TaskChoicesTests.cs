using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Evaluation.Fixtures;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// Task 408b-2: the one function that takes the Tasks a person left out when recording an Action out of that Action's plan (<see cref="TaskChoices.Apply"/>), and the check of
/// what a person asks to leave out (<see cref="TaskChoices.Check"/>).
/// </summary>
public sealed class TaskChoicesTests
{
    private const string Key = "US-PAT-OA-NONFINAL";
    private const string Right = "right-1";
    private const string ActionId = "action-0001";

    // ── apply ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "A Task that was left out is not in the result, on the first run and on a later one; every other intent stays, in plan order")]
    [InlineData(true)]
    [InlineData(false)]
    public void LeftOut_IsTakenOut(bool firstRun)
    {
        var plan = Plan();
        var bar = Task(plan, "bar");
        var entry = Entry(bar);

        var result = TaskChoices.Apply(plan, Choice(entry), Right, firstRun);

        Assert.Equal(plan.Intents.Where(i => i.IntentId != bar.IntentId), result.Intents);
        var leftOut = Assert.Single(result.LeftOut);
        Assert.Same(bar, leftOut.Task);
        Assert.Same(entry, leftOut.Entry);
        Assert.Empty(result.NotCounted);
        Assert.Contains(plan.Intents, i => i.IntentId == bar.IntentId); // the plan itself is not changed
    }

    [Fact(DisplayName = "The same Action applied twice gives the same result")]
    public void SameActionTwice_SameResult()
    {
        var choice = Choice(Entry(Task(Plan(), "ssp")), Entry(Task(Plan(), "bar")));

        var first = TaskChoices.Apply(Plan(), choice, Right, firstRun: true);
        var second = TaskChoices.Apply(Plan(), choice, Right, firstRun: true);

        Assert.Equal(["bar", "ssp"], first.LeftOut.Select(t => t.Task.MemberKey).Order(StringComparer.Ordinal));
        Assert.Equal(first.LeftOut.Select(t => t.Task.IntentId), second.LeftOut.Select(t => t.Task.IntentId));
        Assert.Equal(first.Intents.Select(i => i.IntentId), second.Intents.Select(i => i.IntentId));
    }

    [Fact(DisplayName = "A second Action of the same type, on the same date, is not affected by the choice of the first")]
    public void SecondActionOfTheType_IsNotAffected()
    {
        var choice = Choice(Entry(Task(Plan(), "bar")));
        var second = Plan("action-0002");

        var result = TaskChoices.Apply(second, choice, Right, firstRun: true);

        Assert.Equal(second.Intents, result.Intents);
        Assert.Empty(result.LeftOut);
        Assert.Empty(result.NotCounted);
        Assert.Single(TaskChoices.Apply(second, choice with { ActionId = "action-0002" }, Right, firstRun: true).LeftOut); // the control: only the Action differs
    }

    [Fact(DisplayName = "No choice, a choice with no entry, and an entry of another right, another rule or another member change nothing")]
    public void NothingThatNamesATask_ChangesNothing()
    {
        var plan = Plan();
        var bar = Entry(Task(plan, "bar"));
        TaskChoice?[] choices =
        [
            null, Choice(), Choice(bar with { RightId = "right-2" }), Choice(bar with { RuleKey = "US-PAT-OTHER" }), Choice(bar with { MemberKey = "BAR" }),
            Choice(bar with { MemberKey = "no-such-member" }), Choice(bar with { NotCounted = true }),
        ];

        Assert.All(choices, choice => Assert.All(new[] { true, false }, firstRun =>
        {
            var result = TaskChoices.Apply(plan, choice, Right, firstRun);
            Assert.Equal(plan.Intents, result.Intents);
            Assert.Empty(result.LeftOut);
            Assert.Empty(result.NotCounted);
        }));
    }

    [Fact(DisplayName = "The rule version is no part of what a Task is recognised by")]
    public void AnotherRuleVersion_IsStillLeftOut()
    {
        var plan = Plan();
        var bar = Entry(Task(plan, "bar")) with { RuleVersion = 7, BlockId = BlockKeys.BlockId(ActionId, Key, 7) };

        Assert.Equal("bar", Assert.Single(TaskChoices.Apply(plan, Choice(bar), Right, firstRun: true).LeftOut).Task.MemberKey);
    }

    [Fact(DisplayName = "First run with another date than the person saw: the Task is created and its entry is named as not counted; on a later run the date does not matter")]
    public void AnotherDate_FirstRunCreates_LaterRunDoesNot()
    {
        var plan = Plan();
        var ssp = Entry(Task(plan, "ssp"));
        var moved = Entry(Task(plan, "bar")) with { SeenDueDate = Task(plan, "bar").DueDate!.Value.PlusDays(1) };

        var first = TaskChoices.Apply(plan, Choice(ssp, moved), Right, firstRun: true);
        var later = TaskChoices.Apply(plan, Choice(ssp, moved), Right, firstRun: false);

        Assert.Equal("ssp", Assert.Single(first.LeftOut).Task.MemberKey);
        Assert.Contains(first.Intents, i => i.MemberKey == "bar");
        Assert.Same(moved, Assert.Single(first.NotCounted));
        Assert.Equal(["bar", "ssp"], later.LeftOut.Select(t => t.Task.MemberKey).Order(StringComparer.Ordinal));
        Assert.Empty(later.NotCounted);

        // Once marked it never counts again, whatever the date is.
        var marked = Choice(ssp, moved with { NotCounted = true });
        Assert.Contains(TaskChoices.Apply(plan, marked, Right, firstRun: false).Intents, i => i.MemberKey == "bar");
        Assert.Empty(TaskChoices.Apply(plan, marked, Right, firstRun: true).NotCounted);
    }

    [Fact(DisplayName = "A Task a later Action adds to a block is not left out because the Task it is about was; it can be left out itself, in its own block only")]
    public void RemedyOfALeftOutMember_IsNotLeftOut()
    {
        var plan = Plan();
        var block = Task(plan, "bar").BlockId!;
        var remedy = Task(plan, "bar") with { IntentId = "remedy", MemberKey = BlockKeys.Remedy(block, "bar") };
        var withRemedy = plan with { Intents = [.. plan.Intents, remedy] };

        var ofTheMember = TaskChoices.Apply(withRemedy, Choice(Entry(Task(plan, "bar"))), Right, firstRun: true);
        var ofItself = TaskChoices.Apply(withRemedy, Choice(Entry(remedy)), Right, firstRun: true);
        var ofAnotherBlock = TaskChoices.Apply(withRemedy, Choice(Entry(remedy) with { MemberKey = BlockKeys.Remedy(BlockKeys.BlockId("action-0009", Key, 1), "bar") }), Right, firstRun: true);

        Assert.Equal("bar", Assert.Single(ofTheMember.LeftOut).Task.MemberKey);
        Assert.Contains(remedy, ofTheMember.Intents);
        Assert.Same(remedy, Assert.Single(ofItself.LeftOut).Task);
        Assert.Contains(ofItself.Intents, i => i.MemberKey == "bar");
        Assert.Empty(ofAnotherBlock.LeftOut);
    }

    public static TheoryData<string> NeverLeftOut() => new(Kinds(Task(Plan(), "bar")).Keys);

    [Theory(DisplayName = "Never left out, whatever the entry says: any other kind of intent, a system Action, a Task of a renewal period, a Task on an alternative side, a Task created closed")]
    [MemberData(nameof(NeverLeftOut))]
    public void OtherKinds_AreNeverLeftOut(string kind)
    {
        var plan = Plan();
        var bar = Task(plan, "bar");
        var intent = Kinds(bar)[kind];
        var only = plan with { Intents = [intent] };
        var entry = Entry(bar) with { MemberKey = intent.MemberKey };

        Assert.False(TaskChoices.CanBeLeftOut(intent));
        Assert.All(new[] { true, false }, firstRun =>
        {
            var result = TaskChoices.Apply(only, Choice(entry), Right, firstRun);
            Assert.Same(intent, Assert.Single(result.Intents));
            Assert.Empty(result.LeftOut);
            Assert.Empty(result.NotCounted);
        });
        Assert.Equal(TaskChoiceVerdict.NotAsPlanned, Check(only, new TaskChoiceRequest(intent.IntentId, bar.DueDate!.Value, "reason")).Verdict);

        // The control: the Task all of them are made from is left out by the same entry.
        Assert.True(TaskChoices.CanBeLeftOut(bar));
        Assert.Single(TaskChoices.Apply(plan with { Intents = [bar] }, Choice(Entry(bar)), Right, firstRun: true).LeftOut);
    }

    [Fact(DisplayName = "No Task that the renewal rules of the content plan can be left out")]
    public void RenewalPlansOfTheContent_NothingCanBeLeftOut()
    {
        var rules = RenewalFixtures.RenewalRules().Select(Compile).ToList();
        var actionType = rules.Select(r => r.Document.Match.Trigger).OfType<ActionTypeTrigger>().SelectMany(t => t.Codes).Distinct(StringComparer.Ordinal);
        var tasks = actionType.SelectMany(code => Evaluator.Evaluate(new EvaluationContext
        {
            Action = Action(code, Date("2024-01-09")),
            Facts = RenewalFixtures.Snapshot(RenewalFixtures.Patent("2024-01-09")),
            Rules = rules,
            Calendars = RenewalFixtures.Right([]).Calendars,
            Parameters = RenewalFixtures.Right([]).Parameters,
            Settings = new EvaluationSettings { EngineVersion = "test", Release = "test" },
            AsOf = RenewalFixtures.Today,
            CalendarKnownAt = KnownAt,
            OpenBlocks = [],
            Catalog = RenewalFixtures.Catalog,
        }).Intents.OfType<CreateTaskIntent>()).ToList();

        Assert.NotEmpty(tasks);
        Assert.All(tasks, task => Assert.False(TaskChoices.CanBeLeftOut(task)));
    }

    // ── check ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A choice that fits the plan is accepted: the entries name rule, version, block, member, right, seen date and reason; a blank reason is none")]
    public void Check_Accepted()
    {
        var plan = Plan();
        var bar = Task(plan, "bar");
        var optional = Task(plan, "ssp") with { IntentId = "optional", MemberKey = "optional", TaskClass = ContentTaskClass.Optional };
        plan = plan with { Intents = [.. plan.Intents, optional] };

        var check = Check(plan, Ask(bar, "agreed with the client"), Ask(optional, "  "));

        Assert.Equal(TaskChoiceVerdict.Accepted, check.Verdict);
        Assert.Equal([Entry(bar) with { Reason = "agreed with the client" }, Entry(optional)], check.Entries);
        Assert.Equal(["bar", "optional"], TaskChoices.Apply(plan, new TaskChoice(ActionId, check.Entries), Right, firstRun: true).LeftOut.Select(t => t.Task.MemberKey).Order(StringComparer.Ordinal));
        Assert.Equal((TaskChoiceVerdict.Accepted, 0), (Check(plan).Verdict, Check(plan).Entries.Count));
    }

    [Fact(DisplayName = "A Task that is not in the plan, one that cannot be left out and one with another date get one identical refusal, also beside a Task that lacks a reason")]
    public void Check_NotAsPlanned_IsOneAnswer()
    {
        var plan = Plan();
        var bar = Task(plan, "bar");
        var closed = bar with { IntentId = "closed", ClosedOutcome = ContentCompletionOutcome.Abandoned, Reminders = null };
        plan = plan with { Intents = [.. plan.Intents, closed] };

        TaskChoiceCheck[] refusals =
        [
            Check(plan, new TaskChoiceRequest("no-such-task", bar.DueDate!.Value, "reason")),
            Check(plan, Ask(closed, "reason")),
            Check(plan, new TaskChoiceRequest(bar.IntentId, bar.DueDate!.Value.PlusDays(1), "reason")),
            Check(plan, Ask(bar, null), new TaskChoiceRequest("no-such-task", bar.DueDate!.Value, "reason")),
        ];

        Assert.All(refusals, refusal =>
        {
            Assert.Equal(TaskChoiceVerdict.NotAsPlanned, refusal.Verdict);
            Assert.Empty(refusal.Entries);
            Assert.Equal(refusals[0].ToString(), refusal.ToString());
        });
    }

    [Theory(DisplayName = "A Task that needs a reason and has none, or a blank one, is a refusal of its own; a Task type the catalog does not have needs one")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t")]
    public void Check_ReasonNeeded(string? reason)
    {
        var plan = Plan();
        var mandatory = Task(plan, "bar") with { IntentId = "mandatory", TaskClass = ContentTaskClass.Mandatory };
        var notInCatalog = Task(plan, "bar") with { IntentId = "unknown-type", TaskClass = ContentTaskClass.Optional, TypeCode = "NO.SUCH.TYPE" };
        plan = plan with { Intents = [mandatory, notInCatalog] };

        Assert.All(new[] { mandatory, notInCatalog }, task =>
        {
            Assert.Equal((TaskChoiceVerdict.ReasonNeeded, 0), (Check(plan, Ask(task, reason)).Verdict, Check(plan, Ask(task, reason)).Entries.Count));
            Assert.Equal(TaskChoiceVerdict.Accepted, Check(plan, Ask(task, "reason")).Verdict);
        });
    }

    [Fact(DisplayName = "A Task named twice is refused, also when the two agree")]
    public void Check_Duplicate()
    {
        var bar = Task(Plan(), "bar");

        var check = Check(Plan(), Ask(bar, "reason"), Ask(bar, "reason"));

        Assert.Equal((TaskChoiceVerdict.Duplicate, 0), (check.Verdict, check.Entries.Count));
    }

    [Fact(DisplayName = "A person's reason is never in the text of an entry or a request")]
    public void Reason_IsNotPrinted()
    {
        var bar = Task(Plan(), "bar");

        Assert.DoesNotContain("private words", (Entry(bar) with { Reason = "private words" }).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("private words", Ask(bar, "private words").ToString(), StringComparison.Ordinal);
    }

    private static Dictionary<string, PlanIntent> Kinds(CreateTaskIntent task) => new(StringComparer.Ordinal)
    {
        ["system Action"] = task with { EventKind = PlanEventKind.SystemAction },
        ["renewal Task"] = task with { MemberKey = CycleMemberKeys.Of(2, CycleMemberKeys.DuePart) },
        ["renewal Task with a mark"] = task with { MemberKey = CycleMemberKeys.Of(2, CycleMemberKeys.DuePart, new string('a', CycleMemberKeys.MarkLength)) },
        ["renewal Task with a mark that is not one"] = task with { MemberKey = CycleMemberKeys.PeriodPrefix + "2~x/" + CycleMemberKeys.DuePart },
        ["alternative side"] = task with { Alternative = PlanAlternative.OpenTasks },
        ["created closed"] = task with { ClosedOutcome = ContentCompletionOutcome.Abandoned, Reminders = null },
        ["close"] = new CloseTaskIntent
        {
            IntentId = task.IntentId,
            MemberKey = task.MemberKey,
            Gate = task.Gate,
            Trace = task.Trace,
            Disposition = CloseDisposition.Supersede,
            TaskTypes = [task.TypeCode],
        },
        ["field"] = new UpdateFieldIntent
        {
            IntentId = task.IntentId,
            MemberKey = task.MemberKey,
            Gate = task.Gate,
            Trace = task.Trace,
            Field = "asset.dates.expiry",
            ValueKind = RuleValueKind.Date,
            DateValue = task.DueDate,
        },
    };

    private static OutcomePlan Plan(string actionId = ActionId) =>
        Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed, actionId), UsPatent(), [Compile(NonFinal())], []));

    private static CreateTaskIntent Task(OutcomePlan plan, string member) => plan.Intents.OfType<CreateTaskIntent>().Single(t => t.MemberKey == member);

    private static TaskChoice Choice(params TaskChoiceEntry[] entries) => new(ActionId, entries);

    private static TaskChoiceEntry Entry(CreateTaskIntent task) => new()
    {
        RuleKey = task.Rule.RuleKey,
        RuleVersion = task.Rule.Version,
        BlockId = task.BlockId!,
        MemberKey = task.MemberKey,
        RightId = Right,
        SeenDueDate = task.DueDate!.Value,
    };

    private static TaskChoiceRequest Ask(CreateTaskIntent task, string? reason) => new(task.IntentId, task.DueDate!.Value, reason);

    private static TaskChoiceCheck Check(OutcomePlan plan, params TaskChoiceRequest[] asked) => TaskChoices.Check(plan, Right, RenewalFixtures.Catalog, asked);
}
