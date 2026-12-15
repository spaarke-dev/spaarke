using System.Globalization;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.DualPath;

/// <summary>
/// Compares two dry-run plans by what they compute (spaarke-rules-engine-r1 task 510; FR-34), not by their bytes: each plan names its own Action id,
/// which the evaluator hashes into every intent id and block id (<c>IntentId</c>, <c>BlockKeys</c>), so two correct plans for one office action
/// never share a plan hash. What is compared is, per intent (kind, rule key, member key without its block prefix), the intent's present-or-absent and
/// its dates.
/// </summary>
/// <remarks>
/// <para><b>Dates compared.</b> Create Task: computed, due, final due and base date. Update Field: the date value. Raise Renewal: basis, due, grace
/// end, instruction deadline and next renewal date. Other kinds carry no date and are compared only by whether both plans have them.</para>
/// <para><b>Fail closed.</b> A plan that does not parse is a difference ("unreadable"), never skipped. The release and the engine version are not
/// compared: a plan from a newer release that computes the same dates agrees, and one that computes different dates differs, which is what a
/// reviewer needs to see.</para>
/// </remarks>
internal static class DualPathPlanComparer
{
    internal const string Unreadable = "unreadable";
    internal const string Readable = "readable";
    internal const string Present = "present";
    internal const string Absent = "absent";
    internal const string None = "(none)";

    private const string BlockPrefix = "sha256:";

    /// <summary>The differences between the two plans (empty when they compute the same intents and dates).</summary>
    internal static IReadOnlyList<DualPathDifference> Compare(ProposedPlan authoritative, ProposedPlan other)
    {
        ArgumentNullException.ThrowIfNull(authoritative);
        ArgumentNullException.ThrowIfNull(other);

        var left = Read(authoritative);
        var right = Read(other);
        if (left is null || right is null)
            return [new DualPathDifference("plan", left is null ? Unreadable : Readable, right is null ? Unreadable : Readable)];

        var differences = new List<DualPathDifference>();
        foreach (var (key, dates) in left)
        {
            if (!right.TryGetValue(key, out var otherDates))
            {
                differences.Add(new DualPathDifference("plan:" + key, Present, Absent));
                continue;
            }

            foreach (var field in dates.Keys.Concat(otherDates.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var a = dates.GetValueOrDefault(field, None);
                var b = otherDates.GetValueOrDefault(field, None);
                if (!string.Equals(a, b, StringComparison.Ordinal))
                    differences.Add(new DualPathDifference("plan:" + key + ":" + field, a, b));
            }
        }

        foreach (var key in right.Keys.Where(k => !left.ContainsKey(k)))
            differences.Add(new DualPathDifference("plan:" + key, Absent, Present));

        return differences;
    }

    /// <summary>The plan as intent key to dates, in plan order, or null when it does not parse.</summary>
    private static Dictionary<string, SortedDictionary<string, string>>? Read(ProposedPlan proposed)
    {
        // A plan with no text is unreadable, not an error: the verdict is red and says so.
        if (string.IsNullOrWhiteSpace(proposed.PlanJson)
            || !PlanJson.TryParse(proposed.PlanJson, out var plan, out _) || plan is null)
            return null;

        var intents = new Dictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var intent in plan.Intents)
        {
            var member = LocalMember(intent.MemberKey, plan.Source.ActionId, intent.Rule);
            var key = intent.Kind + ":" + intent.Rule.RuleKey + ":" + member;
            for (var n = 2; intents.ContainsKey(key); n++)
                key = intent.Kind + ":" + intent.Rule.RuleKey + ":" + member + "#" + n.ToString(CultureInfo.InvariantCulture);

            intents[key] = DatesOf(intent);
        }

        return intents;
    }

    /// <summary>
    /// A close's member key (and a remedy's, for a block this Action opened) starts with the id of the block this plan's own Action opens, which
    /// depends on the Action id: drop exactly that prefix. A remedy added to an open block of an earlier Action starts with that block's id, which
    /// is the same in both plans and says which block the remedy goes to: it stays, so two plans aimed at different open blocks differ.
    /// </summary>
    private static string LocalMember(string memberKey, string actionId, PlanRuleReference rule)
    {
        if (!memberKey.StartsWith(BlockPrefix, StringComparison.Ordinal))
            return memberKey;

        string ownBlock;
        try
        {
            ownBlock = BlockKeys.BlockId(actionId, rule.RuleKey, rule.Version);
        }
        catch (ArgumentException)
        {
            return memberKey; // No own block id can be built: keep the whole key (a difference, the safe direction).
        }

        return memberKey.Length > ownBlock.Length + 1
               && memberKey.StartsWith(ownBlock, StringComparison.Ordinal)
               && memberKey[ownBlock.Length] == '/'
            ? memberKey[(ownBlock.Length + 1)..]
            : memberKey;
    }

    private static SortedDictionary<string, string> DatesOf(PlanIntent intent)
    {
        var dates = new SortedDictionary<string, string>(StringComparer.Ordinal);
        switch (intent)
        {
            case CreateTaskIntent task:
                Add(dates, "computedDate", task.ComputedDate);
                Add(dates, "dueDate", task.DueDate);
                Add(dates, "finalDueDate", task.FinalDueDate);
                Add(dates, "baseDate", task.BaseDate);
                break;
            case UpdateFieldIntent update:
                Add(dates, "dateValue", update.DateValue);
                break;
            case RaiseRenewalIntent renewal:
                Add(dates, "basisDate", renewal.BasisDate);
                Add(dates, "dueDate", renewal.DueDate);
                Add(dates, "graceEnd", renewal.GraceEnd);
                Add(dates, "instructionDeadline", renewal.InstructionDeadline);
                Add(dates, "nextRenewalDate", renewal.NextRenewalDate);
                break;
        }

        return dates;
    }

    private static void Add(SortedDictionary<string, string> dates, string field, LocalDate? value)
    {
        if (value is { } date)
            dates[field] = Format(date);
    }

    /// <summary>An ISO date, culture-independent.</summary>
    internal static string Format(LocalDate date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Year:D4}-{date.Month:D2}-{date.Day:D2}");
}
