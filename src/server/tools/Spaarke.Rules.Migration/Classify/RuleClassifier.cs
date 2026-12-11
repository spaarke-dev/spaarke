using System.Text.RegularExpressions;
using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Classify;

/// <summary>
/// The verdict of review section Q1.2: A = expressible in schema v1 once names become codes,
/// B = expressible after a structural transformation in migration, C = needs a schema or design change.
/// </summary>
public static class Verdicts
{
    public const string A = "A";
    public const string B = "B";
    public const string C = "C";
}

/// <summary>Everything the classifier decides about one legacy rule.</summary>
public sealed record RuleAnalysis(
    long RuleId,
    RuleKind Kind,
    string Artifact,
    IReadOnlyList<string> Flags,
    IReadOnlyList<string> Gaps,
    IReadOnlyList<string> Transforms,
    string Verdict);

/// <summary>
/// Spike plan step 2: assigns each legacy rule one rule kind (review Q1.1), the structural flags,
/// the schema gaps G0 to G9 of review Q1.3 and the migration transforms of Q1.4, and from those the
/// A / B / C verdict. This is an independent re-implementation of the review's reference classifier;
/// the counts it produces are compared with the review's in <c>counts.md</c>.
/// </summary>
public static partial class RuleClassifier
{
    private const string Subject = "Task/Action.Subject";
    private const string Status = "Task/Action.Status";
    private const string DueDate = "Task/Action.Due Date";
    private const string BaseDate = "Task/Action.Base Date";
    private const string CompletionDate = "Task/Action.Completion Date";
    private const string ActionType = "Action.Action Type";
    private const string DocumentCode = "Document.Document Code";
    private const string DocumentDescription = "Document.Description";
    private const string ActionCode = "Action.Action Code";

    [GeneratedRegex(@"renew|annuit|maintenance fee", RegexOptions.IgnoreCase)]
    private static partial Regex CycleName();

    [GeneratedRegex(@"-\s*1 day|day preceding|day before")]
    private static partial Regex DayBefore();

    [GeneratedRegex(@"working day|business day")]
    private static partial Regex BusinessDays();

    [GeneratedRegex(@"calendar year|each year by|first three months of each")]
    private static partial Regex CalendarDates();

    [GeneratedRegex(@"whichever|later of|earlier of")]
    private static partial Regex Whichever();

    public static IReadOnlyList<RuleAnalysis> ClassifyAll(IReadOnlyList<NormalisedRule> rules, LegacyLookups lookups) =>
        rules.OrderBy(r => r.Id).Select(r => Classify(r, lookups)).ToArray();

    public static RuleAnalysis Classify(NormalisedRule rule, LegacyLookups lookups)
    {
        var kind = KindOf(rule, lookups);
        var flags = FlagsOf(rule, kind, lookups);
        var (gaps, transforms) = GapsAndTransforms(rule, kind, flags);
        var verdict = gaps.Count > 0 ? Verdicts.C : transforms.Count > 0 ? Verdicts.B : Verdicts.A;

        return new RuleAnalysis(
            rule.Id,
            kind,
            RuleKinds.ArtifactOf(kind, rule.Due is not null),
            flags,
            gaps,
            transforms,
            verdict);
    }

    private static RuleKind KindOf(NormalisedRule rule, LegacyLookups lookups)
    {
        var conditions = rule.Conditions;
        var fields = conditions.Select(c => c.Field).ToHashSet(StringComparer.Ordinal);
        var triggers = rule.Triggers;
        var statuses = conditions.Where(c => c.Field == Status);
        var statusValues = statuses.Where(c => c.Operator == "EqualTo" && c.Value is not null).Select(c => c.Value!).ToHashSet(StringComparer.Ordinal);
        var overdue = conditions.Any(c => c.Field is DueDate or BaseDate && c.ValueType == "Today");
        var createsTask = rule.NewTasks.Count > 0;
        var createsAction = rule.NewActions.Count > 0;

        if (triggers.Contains(4) || fields.Contains(Subject))
        {
            if (overdue)
            {
                return RuleKinds.TMiss;
            }

            if (statusValues.Contains("Extension Filed"))
            {
                return RuleKinds.TExt;
            }

            if (statusValues.Contains("Historical") && createsTask)
            {
                return RuleKinds.TRecur;
            }

            if (statusValues.Contains("Completed"))
            {
                return createsTask ? RuleKinds.TDoneTask
                    : createsAction ? RuleKinds.TDoneAction
                    : RuleKinds.TDoneClose;
            }

            return !statuses.Any() && createsTask ? RuleKinds.TCreated : RuleKinds.TOther;
        }

        if (rule.IpUpdates.Count > 0 && !createsTask && !createsAction)
        {
            return RuleKinds.IpDerive;
        }

        if (createsAction && !createsTask)
        {
            if (triggers.Contains(2) || fields.Contains(DocumentCode))
            {
                return RuleKinds.DocAction;
            }

            if (conditions.Any(c => c.Field == ActionType && c.IsNullLiteralStrict))
            {
                return RuleKinds.ManualAction;
            }

            return triggers.Contains(5) ? RuleKinds.ActAction : RuleKinds.IpAction;
        }

        if (createsTask)
        {
            if (triggers.Contains(2) || fields.Contains(DocumentCode))
            {
                return RuleKinds.DocTask;
            }

            if ((triggers.Contains(5) && fields.Contains(ActionType)) || fields.Contains(ActionCode))
            {
                return RuleKinds.ActTask;
            }

            if (lookups.StageName(rule.Rule.StageId) == "Maintenance" || CycleName().IsMatch(rule.Rule.Activity))
            {
                return RuleKinds.IpCycle1;
            }

            return RuleKinds.IpTask;
        }

        return rule.Updates.Count > 0 ? RuleKinds.Close : RuleKinds.Empty;
    }

    private static IReadOnlyList<string> FlagsOf(NormalisedRule rule, RuleKind kind, LegacyLookups lookups)
    {
        var flags = new SortedSet<string>(StringComparer.Ordinal);
        var conditions = rule.Conditions;
        var createsTask = rule.NewTasks.Count > 0;

        foreach (var c in conditions)
        {
            if (c.Operator is "Contains" or "DoesNotContains" or "StartsWith" or "EndsWith")
            {
                flags.Add("text-op:" + c.Field);
            }

            if (c.ValueType == "Today")
            {
                flags.Add("today:" + c.Field);
            }

            if (c.ValueType is "LAST_N_Months" or "LAST_N_Days" or "NEXT_N_Months" or "NEXT_N_Days")
            {
                flags.Add("relative-window:" + c.Field);
            }

            if (c.Field == Subject)
            {
                flags.Add("label-test:subject");
            }

            if (c.Field == DocumentDescription)
            {
                flags.Add("label-test:doc-description");
            }

            if (c.Field == Status)
            {
                flags.Add("status-test");
            }

            if (c.Field == ActionType && !c.IsNullLiteralStrict)
            {
                flags.Add("label-test:action-type-name");
            }

            if (c.Operator is "LessThan" or "GreaterThan" or "LessThanOrEqualTo" or "GreaterThanOrEqualTo"
                && c.ValueType is "Exact Value" or "Exact Date")
            {
                flags.Add("regime-date:" + c.Field);
            }
        }

        var format = rule.Format;
        if (format.Groups is null)
        {
            flags.Add("fmt:" + FormatNote(format.Note));
        }
        else
        {
            if (format.Note == ConditionFormatNote.CountMismatch)
            {
                flags.Add("fmt:count-mismatch");
            }

            foreach (var group in format.Groups.Where(g => g.Count > 1))
            {
                var fieldsInGroup = group.Where(i => i - 1 < conditions.Count && i - 1 >= 0).Select(i => conditions[i - 1].Field).ToHashSet(StringComparer.Ordinal);
                if (fieldsInGroup.Count > 1)
                {
                    flags.Add("or-across-fields");
                }
                else
                {
                    var operators = group.Where(i => i - 1 < conditions.Count && i - 1 >= 0).Select(i => conditions[i - 1].Operator).ToHashSet(StringComparer.Ordinal);
                    if (!operators.IsSubsetOf(["EqualTo", "Contains"]))
                    {
                        flags.Add("or-non-equality");
                    }
                }
            }
        }

        var offsets = new[] { rule.Base, rule.Due, rule.Final }.Where(o => o is not null).Select(o => o!).ToArray();
        if (createsTask)
        {
            if (rule.Due is null)
            {
                flags.Add("no-due");
            }

            if (rule.Final is null)
            {
                flags.Add("no-final");
            }

            if (offsets.Where(o => o.Amount != 0).Select(o => o.Unit).Distinct().Count() > 1)
            {
                flags.Add("mixed-units");
            }

            if (offsets.Any(o => o.Amount < 0))
            {
                flags.Add("negative-offset");
            }

            if (offsets.Select(o => o.BaseField).Distinct().Count() > 1)
            {
                flags.Add("multi-base");
            }

            if (rule.Due is { } due && rule.Final is { } final && due.Unit == final.Unit && final.Amount < due.Amount)
            {
                flags.Add("final-before-due");
            }

            if (rule.Due is { Amount: 0 } && (rule.Final is null || rule.Final.Amount == 0))
            {
                flags.Add("zero-offset");
            }

            if (rule.Base is { } baseOffset && baseOffset.Amount != 0)
            {
                flags.Add("base-offset-nonzero");
            }

            switch ((rule.Due ?? rule.Base)?.BaseField)
            {
                case DueDate:
                    flags.Add("anchor:prev-task-due");
                    break;
                case CompletionDate:
                    flags.Add("anchor:task-completion");
                    break;
                case BaseDate:
                    flags.Add("anchor:prev-task-base");
                    break;
            }

            if (rule.CreatedLabels.Count > 1)
            {
                flags.Add("multi-task");
            }

            var updatedLabels = rule.Updates
                .Where(o => o.FieldId is not null and not 0
                    && lookups.FieldName(o.FieldId).Split('.')[^1] is "Due Date" or "Final Due Date")
                .Select(o => Text.Clean(o.Label))
                .ToHashSet(StringComparer.Ordinal);
            if (updatedLabels.Count > 0 && !updatedLabels.IsSubsetOf(rule.CreatedLabels))
            {
                flags.Add("label-mismatch-in-outcomes");
            }
        }

        if (rule.Outcomes.Any(o => o.FieldId is not null and not 0
            && o.ValueTypeId == RuleNormaliser.ValueTypeExactValue
            && lookups.FieldName(o.FieldId).EndsWith("Date", StringComparison.Ordinal)))
        {
            flags.Add("literal-date-outcome");
        }

        var otherStatuses = rule.OtherUpdates
            .Where(o => lookups.FieldName(o.FieldId) == Status)
            .Select(o => Text.Clean(o.Value))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
        if (otherStatuses.Length > 0)
        {
            flags.Add("sets-other-task-status:" + string.Join('/', otherStatuses));
        }

        if (rule.Outcomes.Any(o => o.ValueTypeId == RuleNormaliser.ValueTypeToday))
        {
            flags.Add("today-in-outcome");
        }

        return flags.ToArray();
    }

    private static string FormatNote(ConditionFormatNote note) => note switch
    {
        ConditionFormatNote.Nested => "nested",
        ConditionFormatNote.Unparsable => "unparsable",
        ConditionFormatNote.CountMismatch => "count-mismatch",
        ConditionFormatNote.Implicit => "implicit",
        _ => "ok",
    };

    private static (IReadOnlyList<string> Gaps, IReadOnlyList<string> Transforms) GapsAndTransforms(
        NormalisedRule rule,
        RuleKind kind,
        IReadOnlyList<string> flags)
    {
        var gaps = new List<string>();
        var transforms = new List<string>();
        var text = rule.FreeText;
        bool Has(string flag) => flags.Contains(flag, StringComparer.Ordinal);

        if (Has("negative-offset"))
        {
            gaps.Add(Gaps.G1);
        }

        if (DayBefore().IsMatch(text))
        {
            gaps.Add(Gaps.G2);
        }

        if (BusinessDays().IsMatch(text))
        {
            gaps.Add(Gaps.G3);
        }

        if (Has("literal-date-outcome") || CalendarDates().IsMatch(text))
        {
            gaps.Add(Gaps.G4);
        }

        if (flags.Any(f => f.StartsWith("today:IPRight", StringComparison.Ordinal) && !f.Contains("Maximum Term", StringComparison.Ordinal)))
        {
            gaps.Add(Gaps.G5);
        }

        if (Has("today:IPRight.Maximum Term"))
        {
            gaps.Add(Gaps.G6);
        }

        if (kind == RuleKinds.TCreated)
        {
            gaps.Add(Gaps.G7);
        }

        if (kind == RuleKinds.TRecur && (Has("regime-date:" + DueDate) || Has("regime-date:" + CompletionDate)))
        {
            gaps.Add(Gaps.G8);
        }

        if (rule.IpUpdateOffsets.Any(o => o is not null))
        {
            gaps.Add(Gaps.G9);
        }

        if (Whichever().IsMatch(text) && gaps.Count == 0)
        {
            transforms.Add(Transforms.WhicheverInText);
        }

        if (kind == RuleKinds.TMiss || kind == RuleKinds.TExt)
        {
            transforms.Add(Transforms.MergeTiers);
        }

        if (kind == RuleKinds.TRecur)
        {
            transforms.Add(Transforms.MergeIntoCycle);
        }

        if (kind.Code.StartsWith("T-DONE", StringComparison.Ordinal))
        {
            transforms.Add(Transforms.CompletionAction);
        }

        if (kind == RuleKinds.Close || flags.Any(f => f.StartsWith("sets-other-task-status:C", StringComparison.Ordinal)))
        {
            transforms.Add(Transforms.ClosureGroup);
        }

        if (kind == RuleKinds.DocTask)
        {
            transforms.Add(Transforms.DocumentToActionType);
        }

        if (flags.Any(f => f.StartsWith("text-op", StringComparison.Ordinal)))
        {
            transforms.Add(Transforms.TextMatchToCodes);
        }

        if (Has("or-across-fields"))
        {
            transforms.Add(Transforms.SplitOr);
        }

        if (flags.Any(f => f.StartsWith("relative-window", StringComparison.Ordinal)))
        {
            transforms.Add(Transforms.LatestOfEarliestOf);
        }

        if ((kind == RuleKinds.IpTask || kind == RuleKinds.IpCycle1 || kind == RuleKinds.IpDerive)
            && rule.ConditionFields.Any(MilestoneFields.Contains))
        {
            transforms.Add(Transforms.MilestoneAction);
        }

        if (kind == RuleKinds.IpCycle1)
        {
            transforms.Add(Transforms.PairWithRecurrence);
        }

        if (rule.Conditions.Any(c => c.Operator == "NotEqualTo"
            && !c.IsNullLiteralStrict
            && c.Field is "IPRight.Relationship to Parent" or "IPRight.Parent Country Code" or "IPRight.Procedure"))
        {
            transforms.Add(Transforms.NullTolerantNotIn);
        }

        if (kind == RuleKinds.Empty || kind == RuleKinds.TOther)
        {
            gaps.Add(Gaps.G0);
        }

        return (gaps, transforms);
    }

    private static readonly HashSet<string> MilestoneFields = new(StringComparer.Ordinal)
    {
        "IPRight.Issue Date",
        "IPRight.Allowance Date",
        "IPRight.Publication Date",
        "IPRight.Local Filing Date",
        "IPRight.Regulatory Approval Date",
        "IPRight.Order Date",
        "IPRight.Divisional Filing Date",
    };
}

/// <summary>The schema gaps of review Q1.3 that the legacy data can show directly. G10 to G13 need pairing or text analysis done in later tasks.</summary>
public static class Gaps
{
    public const string G0 = "G0 broken rule";
    public const string G1 = "G1 before-date offset";
    public const string G2 = "G2 day-before adjustment";
    public const string G3 = "G3 business days";
    public const string G4 = "G4 fixed calendar date";
    public const string G5 = "G5 asset-date-reached trigger";
    public const string G6 = "G6 cycle end bound";
    public const string G7 = "G7 anchor on Action fact date";
    public const string G8 = "G8 per-cycle regime test";
    public const string G9 = "G9 computed date written to right";
}

/// <summary>The migration transforms of review Q1.4 (verdict B).</summary>
public static class Transforms
{
    public const string WhicheverInText = "whichever in text only";
    public const string MergeTiers = "merge tier rules into one family";
    public const string MergeIntoCycle = "merge into CycleSchedule";
    public const string CompletionAction = "completion Action";
    public const string ClosureGroup = "closure group / closedByAction";
    public const string DocumentToActionType = "document -> Action type, then rule";
    public const string TextMatchToCodes = "enumerate text match as codes";
    public const string SplitOr = "split OR across fields";
    public const string LatestOfEarliestOf = "rewrite as latestOf/earliestOf";
    public const string MilestoneAction = "needs milestone Action as trigger";
    public const string PairWithRecurrence = "pair with recurrence rule";
    public const string NullTolerantNotIn = "null-tolerant not-in test";
}
