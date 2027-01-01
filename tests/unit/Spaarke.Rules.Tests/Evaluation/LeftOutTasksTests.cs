using System.Text;
using System.Text.Json.Nodes;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Evaluation.Fixtures;
using Spaarke.Rules.Tests.Explanation;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>Task 408b-2: which later Tasks depend on what a person leaves out, and which Tasks need a reason (<see cref="LeftOutTasks"/>).</summary>
public sealed class LeftOutTasksTests
{
    // ── later Tasks ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Later Tasks of content rules: those that start on a miss or an outcome of a left-out Task, and those that need another Task to be open")]
    [InlineData("drafts/spike/EP-PCT/EP-PAT-ART94-3-P2M.json", "ssp", "ext2,ext3,bar", "ext1")]
    [InlineData("drafts/rules/CN/PAT/CN-PAT-L1400.json", "due", "t4", "t2,t3")]
    [InlineData("drafts/rules/CN/PAT/CN-PAT-L1400.json", "bar", "t2,t3,t4", "")]
    [InlineData("drafts/rules/US/TM/US-TM-L595.json", "due", "t3", "t2")]
    [InlineData("drafts/rules/US/TM/US-TM-L595.json", "due,t2", "", "t3")]
    [InlineData("schema/examples/rule.valid.deadline-family-closed-by-action.json", "issueFee", "", "revivalReview")]
    [InlineData("drafts/rules/US/TM/US-TM-L595.json", "", "", "")]
    [InlineData("drafts/rules/US/TM/US-TM-L595.json", "no-such-member", "", "")]
    public void LaterTasks_OfContentRules(string file, string leftOut, string onlyWhileOpen, string onMissOrOutcome)
    {
        var later = LeftOutTasks.LaterTasks(RuleOf(file), Keys(leftOut));

        Assert.Equal(Keys(onlyWhileOpen), later.OnlyWhileAnotherIsOpen);
        Assert.Equal(Keys(onMissOrOutcome), later.OnMissOrOutcome);
        Assert.Empty(later.OnCompletionDate);
    }

    [Theory(DisplayName = "A rule has later Tasks when one starts on an Action, a miss or an outcome; a rule whose Tasks all start on the trigger, or that has none, has not")]
    [InlineData("drafts/rules/US/TM/US-TM-L595.json", true)]
    [InlineData("schema/examples/rule.valid.deadline-family-closed-by-action.json", true)]
    [InlineData("rules/US/PAT/US-PAT-OA-NONFINAL.json", false)]
    [InlineData("rules/US/TM/US-TM-RENEWAL.json", false)]
    public void HasLaterTasks_OfContentRules(string file, bool expected) => Assert.Equal(expected, LeftOutTasks.HasLaterTasks(RuleOf(file)));

    [Theory(DisplayName = "Later Tasks whose formula reads the completion date of a left-out Task, as its anchor or as a bound, are named; one that reads its due date is not")]
    [InlineData("""{ "op": "anchor", "kind": "memberDate", "member": "ssp", "date": "completion" }""", null, true)]
    [InlineData("""{ "op": "anchor", "kind": "actionBaseDate" }""", """{ "op": "latestOf", "kind": "memberDate", "member": "ssp", "date": "completion", "whenNull": "ignore" }""", true)]
    [InlineData("""{ "op": "anchor", "kind": "memberDate", "member": "ssp", "date": "due", "basis": "rolled" }""", null, false)]
    [InlineData("""{ "op": "anchor", "kind": "memberDate", "member": "bar", "date": "completion" }""", null, false)]
    public void LaterTasks_ThatReadACompletionDate(string anchor, string? bound, bool named)
    {
        var rule = RuleJson.Parse(Variant(NonFinal(), "US-PAT-OA-NONFINAL", r =>
        {
            var later = r["members"]![1]!;
            later["activation"] = JsonNode.Parse("""{ "on": "action", "actionTypeCode": "US.PAT.INTERVIEW.HELD" }""");
            var formula = later["formula"]!.AsArray();
            formula[0] = JsonNode.Parse(anchor);
            if (bound is not null)
            {
                formula.Insert(2, JsonNode.Parse(bound));
            }
        }).ToJsonString());

        var answer = LeftOutTasks.LaterTasks(rule, ["ssp"]);

        Assert.Equal(named ? ["ext1"] : [], answer.OnCompletionDate);
        Assert.Equal(named ? [] : ["ext1"], answer.OnlyWhileAnotherIsOpen);
        Assert.Empty(answer.OnMissOrOutcome);
    }

    [Fact(DisplayName = "Finished US rules: for each member left out, every later Task of the rule is named once, by what the rule's own JSON says; today no finished US rule has a later Task")]
    public void LaterTasks_OfTheFinishedUsRules()
    {
        var checkedMembers = 0;
        foreach (var json in FinishedUsRules())
        {
            var members = json["members"]?.AsArray().Select(m => m!).ToList() ?? [];
            foreach (var key in members.Select(m => m["key"]!.GetValue<string>()))
            {
                var later = members.Where(m => m["activation"]!["on"]!.GetValue<string>() != "trigger" && m["key"]!.GetValue<string>() != key).Select(m => m["key"]!.GetValue<string>());
                var answer = LeftOutTasks.LaterTasks(RuleJson.Parse(json.ToJsonString()), [key]);
                Assert.Equal(later.Order(StringComparer.Ordinal), answer.OnlyWhileAnotherIsOpen.Union(answer.OnMissOrOutcome).Union(answer.OnCompletionDate).Order(StringComparer.Ordinal));
                checkedMembers++;
            }
        }

        Assert.Equal(85, checkedMembers);
    }

    // ── later Tasks of a plan ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The non-final rejection with ssp, ext1 and bar on the trigger and seven later members: two that need only that a Task is open, one on a miss of ssp, two more that each start on the one before, one
    /// that reads bar's completion date, and one that reads the completion date of the one on ssp's miss.
    /// </summary>
    private static CompiledRule WithLaterTasks() => Compile(Variant(NonFinal(), "US-PAT-OA-NONFINAL", rule =>
    {
        var members = rule["members"]!.AsArray();
        members.RemoveAt(2);
        void Add(string key, string activation, string? anchor = null)
        {
            var member = members[0]!.DeepClone();
            member["key"] = key;
            member["activation"] = JsonNode.Parse(activation);
            if (anchor is not null)
            {
                member["formula"]![0] = JsonNode.Parse($$"""{ "op": "anchor", "kind": "memberDate", "member": "{{anchor}}", "date": "completion" }""");
            }

            members.Add(member);
        }

        const string Interview = """{ "on": "action", "actionTypeCode": "US.PAT.INTERVIEW.HELD" }""";
        Add("interview", Interview);
        Add("onMiss", """{ "on": "missed", "member": "ssp" }""");
        Add("afterMiss", """{ "on": "outcome", "member": "onMiss", "outcome": "Extended" }""");
        Add("afterBar", Interview, "bar");
        Add("afterOnMiss", Interview, "onMiss");
        Add("interview2", Interview);
        Add("last", """{ "on": "outcome", "member": "afterMiss", "outcome": "Extended" }""");
    }));

    private static OutcomePlan PlanOf(params CompiledRule[] rules) => Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), UsPatent(), rules, []));

    private static string IdOf(OutcomePlan plan, string member) => plan.Intents.OfType<CreateTaskIntent>().Single(task => task.MemberKey == member).IntentId;

    [Theory(DisplayName = "Later Tasks of a plan: a Task that needs one that never comes itself never comes either; with nothing of the block left it never opens")]
    [InlineData("ssp", false, "interview,afterBar,interview2", "onMiss,afterMiss,last", "afterOnMiss")]
    [InlineData("bar", false, "interview,onMiss,afterMiss,afterOnMiss,interview2,last", "", "afterBar")]
    [InlineData("ext1", false, "interview,onMiss,afterMiss,afterBar,afterOnMiss,interview2,last", "", "")]
    [InlineData("ssp,ext1,bar", true, "interview,interview2", "onMiss,afterMiss,last", "afterBar,afterOnMiss")]
    public void LaterTasksOfPlan_FollowsTheRule(string leftOut, bool neverOpens, string onlyWhileOpen, string onMissOrOutcome, string onCompletionDate)
    {
        var rule = WithLaterTasks();
        var plan = PlanOf(rule);

        var block = Assert.Single(LeftOutTasks.LaterTasksOfPlan(plan, [rule], Keys(leftOut).Select(key => IdOf(plan, key)).ToList()));

        Assert.Equal(neverOpens, block.NeverOpens);
        Assert.Equal(Keys(onlyWhileOpen), block.Later.OnlyWhileAnotherIsOpen);
        Assert.Equal(Keys(onMissOrOutcome), block.Later.OnMissOrOutcome);
        Assert.Equal(Keys(onCompletionDate), block.Later.OnCompletionDate);
    }

    [Fact(DisplayName = "The relations of a plan, put together for every set of left-out Tasks as a reader does it, say what the function says of that set")]
    public void Relations_PutTogether_AreTheFunction()
    {
        CompiledRule[] rules = [WithLaterTasks(), Compile(Variant(NonFinal(), "US-PAT-NO-LATER", rule => rule["slot"] = "OTHER"))];
        var plan = PlanOf(rules);
        var relations = LeftOutTasks.RelationsOfPlan(plan, rules);
        var tasks = plan.Intents.OfType<CreateTaskIntent>().Select(task => task.IntentId).ToList();
        Assert.Equal(7, tasks.Count);
        Assert.Equal(3, Assert.Single(relations).TaskIds.Count); // the rule without later Tasks has none

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var set = 0; set < 1 << tasks.Count; set++)
        {
            var leftOut = tasks.Where((_, i) => (set & (1 << i)) != 0).ToHashSet(StringComparer.Ordinal);

            // What a reader of the relations does.
            var read = relations.Where(block => block.TaskIds.Any(leftOut.Contains)).SelectMany(block => block.Later.Select(later => (later.Member.Key,
                Never: block.TaskIds.All(leftOut.Contains) || later.OnMissOrOutcomeOf.Any(leftOut.Contains) || later.OnCompletionDateOf.Any(leftOut.Contains)))).ToList();

            var said = LeftOutTasks.LaterTasksOfPlan(plan, rules, leftOut).SelectMany(block => WithLaterTasks().Document.Members!.Where(m => m.Activation is not TriggerActivation)
                .Select(member => (member.Key, Never: block.NeverOpens || !block.Later.OnlyWhileAnotherIsOpen.Contains(member.Key)))).ToList();
            Assert.Equal(said, read);
            seen.UnionWith(read.Select(r => r.ToString()));
        }

        Assert.Equal(14, seen.Count); // each of the seven was seen both ways
    }

    [Fact(DisplayName = "Nothing left out, an id the plan does not have, and a rule without later Tasks: no later Task is named")]
    public void LaterTasksOfPlan_OfNothing_IsEmpty()
    {
        var rule = WithLaterTasks();
        var plan = PlanOf(rule);
        var none = Compile(NonFinal());

        Assert.Empty(LeftOutTasks.LaterTasksOfPlan(plan, [rule], []));
        Assert.Empty(LeftOutTasks.LaterTasksOfPlan(plan, [rule], ["no-such-task"]));
        Assert.Empty(LeftOutTasks.LaterTasksOfPlan(PlanOf(none), [none], [IdOf(PlanOf(none), "ssp")]));
        Assert.Empty(LeftOutTasks.RelationsOfPlan(PlanOf(none), [none]));
    }

    // ── needs a reason ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A reason is needed for a Mandatory Task, a Recommended response, filing or fee, and whatever is not known; not for an Optional Task or a Recommended review, report, watch, decision or other")]
    public void NeedsReason_ByClassAndCategory()
    {
        var categories = Enum.GetValues<CatalogTaskCategory>();
        CatalogTaskCategory[] free = [CatalogTaskCategory.Report, CatalogTaskCategory.Review, CatalogTaskCategory.Watch, CatalogTaskCategory.Decision, CatalogTaskCategory.Other];

        Assert.All(categories, category => Assert.True(LeftOutTasks.NeedsReason(ContentTaskClass.Mandatory, category)));
        Assert.All(categories, category => Assert.False(LeftOutTasks.NeedsReason(ContentTaskClass.Optional, category)));
        Assert.Equal(free, categories.Where(category => !LeftOutTasks.NeedsReason(ContentTaskClass.Recommended, category)));

        // Not known: the class, the category, or a value outside the closed set.
        Assert.All(categories, category => Assert.True(LeftOutTasks.NeedsReason(null, category)));
        Assert.All(Enum.GetValues<ContentTaskClass>(), taskClass => Assert.True(LeftOutTasks.NeedsReason(taskClass, null)));
        Assert.True(LeftOutTasks.NeedsReason(null, null));
        Assert.True(LeftOutTasks.NeedsReason((ContentTaskClass)99, CatalogTaskCategory.Other));
        Assert.All(Enum.GetValues<ContentTaskClass>(), taskClass => Assert.True(LeftOutTasks.NeedsReason(taskClass, (CatalogTaskCategory)99)));
    }

    [Fact(DisplayName = "Finished US rules: which Tasks need a reason to be left out (a snapshot, so that a change of the content shows here)")]
    public void NeedsReason_OfTheFinishedUsRules()
    {
        var table = new StringBuilder("rule | member | class | category | reason\n");
        foreach (var json in FinishedUsRules())
        {
            var rule = RuleJson.Parse(json.ToJsonString());
            var tasks = (rule.Members ?? []).Select(m => (m.Key, m.TaskType, m.Class));
            foreach (var (key, taskType, taskClass) in rule.Watch is { } watch ? tasks.Append(("watch", watch.TaskType, watch.Class)) : tasks)
            {
                var category = RenewalFixtures.Catalog.FindTaskType(taskType)?.Category;
                table.Append(rule.RuleKey).Append(" | ").Append(key).Append(" | ").Append(ContentEnumNames.ToSchemaName(taskClass)).Append(" | ")
                    .Append(category is { } known ? ContentEnumNames.ToSchemaName(known) : "not known").Append(" | ")
                    .Append(LeftOutTasks.NeedsReason(taskClass, category) ? "required" : "optional").Append('\n');
            }
        }

        Snapshot.Assert("left-out-reason.finished-us-rules", table.ToString());
    }

    private static string[] Keys(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static RuleDocument RuleOf(string file) => RuleJson.Parse(File.ReadAllText(RepoPath(["content", "docketing", .. file.Split('/')])));

    /// <summary>The rules of content/docketing/rules/US, by rule key.</summary>
    private static List<JsonObject> FinishedUsRules() =>
        Directory.EnumerateFiles(RepoPath("content", "docketing", "rules", "US"), "*.json", SearchOption.AllDirectories)
            .Select(path => JsonNode.Parse(File.ReadAllText(path))!.AsObject())
            .OrderBy(rule => rule["ruleKey"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
}
