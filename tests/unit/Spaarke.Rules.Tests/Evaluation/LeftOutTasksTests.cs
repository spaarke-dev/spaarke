using System.Text;
using System.Text.Json.Nodes;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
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
