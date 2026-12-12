using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Vocabulary;

namespace Spaarke.Rules.Migration.Assemble;

/// <summary>
/// Assembles one CycleSchedule draft from a first-period rule and its recurrence rule (spike plan step 5,
/// review gap G10). The first rule gives the first period, the recurrence rule the period; the gap between
/// due and final due date gives the grace, which must be the same in both rules or the run stops (a legacy
/// contradiction is recorded, never resolved by picking one).
/// </summary>
public static class CycleAssembler
{
    /// <summary>The largest count schema v1 allows: a perpetual series (MS-09).</summary>
    public const int PerpetualCount = 100;

    private const string Procedure = "IPRight.Procedure";

    public static AssembledDraft Assemble(CycleSpec spec, IReadOnlyDictionary<long, NormalisedRule> rules, LegacyLookups lookups)
    {
        var findings = new List<GapFinding>(spec.KnownFindings);
        var first = LegacyRead.RuleOf(rules, spec.FirstRuleId);
        var recurrence = LegacyRead.RuleOf(rules, spec.RecurrenceRuleId);
        LegacyRead.CheckOffice(first, spec.Office, lookups);
        LegacyRead.CheckOffice(recurrence, spec.Office, lookups);

        var label = LegacyRead.CreatedLabelKey(first);
        if (LegacyRead.CreatedLabelKey(recurrence) != label || !LegacyRead.TestsSubject(recurrence, label))
        {
            throw new AssemblyException($"Rule {recurrence.Id} does not recur the Task created by rule {first.Id}.");
        }

        var statuses = LegacyRead.Tested(recurrence, VocabularyExtractor.TaskStatus, LegacyRead.EqualTo);
        if (!statuses.Contains(LegacyRead.StatusCompleted, StringComparer.Ordinal))
        {
            throw new AssemblyException($"Rule {recurrence.Id} does not recur on completion.");
        }

        var firstDue = Months(first.Due, first.Id);
        var firstFinal = Months(first.Final, first.Id);
        var period = Months(recurrence.Due, recurrence.Id);
        var recurrenceFinal = Months(recurrence.Final, recurrence.Id);
        if (recurrence.Due!.BaseField != LegacyRead.TaskDueDate)
        {
            throw new AssemblyException($"Rule {recurrence.Id} does not date the next period from the previous due date.");
        }

        if (firstFinal - firstDue != recurrenceFinal - period)
        {
            throw new AssemblyException($"Rules {first.Id} and {recurrence.Id} give different grace periods: the legacy rules contradict each other.");
        }

        if (firstFinal < firstDue)
        {
            throw new AssemblyException($"Rules {first.Id} and {recurrence.Id} put the final due date before the due date; a grace period cannot be negative.");
        }

        var baseField = first.Due!.BaseField ?? string.Empty;
        var baseKind = spec.Base["kind"]?.GetValue<string>();
        if (baseField.StartsWith("IPRight.", StringComparison.Ordinal))
        {
            if (baseKind != "assetDate")
            {
                throw new AssemblyException($"Rule {first.Id} dates its first period from an asset date; the plan must use an assetDate base.");
            }

            findings.Add(new GapFinding(SpikeGaps.AssetDateTrigger, [first.Id], "asset-date-trigger-becomes-milestone-action"));
        }
        else if (baseField != LegacyRead.ActionDate || baseKind != "actionBaseDate")
        {
            throw new AssemblyException($"Rule {first.Id} dates its first period from a base the plan does not cover.");
        }

        CheckTrigger(first, spec, hasAuthoredTests: spec.Tests().Count > 0, findings);

        if (!ProcedureTests(first).SetEquals(ProcedureTests(recurrence)))
        {
            findings.Add(new GapFinding(SpikeGaps.MergedScopeMismatch, [first.Id, recurrence.Id], "first-and-recurrence-differ-in-procedure"));
        }

        findings.Add(new GapFinding(SpikeGaps.PerpetualSeries, [first.Id, recurrence.Id], "until-count-placeholder"));

        var cycle = new JsonObject
        {
            ["periodKind"] = spec.PeriodKind,
            ["granularity"] = "right",
            ["base"] = spec.Base.DeepClone(),
            ["firstTermNumber"] = 1,
            ["firstPeriod"] = DraftJson.Period('M', firstDue),
            ["period"] = DraftJson.Period('M', period),
            ["until"] = new JsonObject { ["kind"] = "count", ["count"] = PerpetualCount },
        };

        if (DraftJson.Period('M', firstFinal - firstDue) is { } grace)
        {
            cycle["grace"] = new JsonObject { ["period"] = grace, ["asTier"] = false };
        }

        cycle["endOfMonth"] = false;
        cycle["roll"] = new JsonObject { ["mode"] = "forward", ["calendar"] = spec.Calendar };
        cycle["dueTaskType"] = spec.DueTaskType;
        cycle["class"] = "Mandatory";
        cycle["gate"] = "Auto";
        cycle["closeMode"] = "confirm";

        var ipTypes = LegacyRead.SharedIpTypes([first, recurrence], lookups, findings, "first-and-recurrence-differ-in-ip-type");
        var migratedFrom = new[] { first.Id, recurrence.Id }.Order().ToArray();
        var ordered = BlockAssembler.Order(findings);
        var document = DraftJson.RuleHeader(
            spec.RuleKey,
            spec.Title,
            "CycleSchedule",
            migratedFrom,
            spec.Confidence,
            spec.SchemaGaps.Concat(ordered.Where(f => !f.Informational).Select(f => f.GapId)).Append(SpikeGaps.NoEffectiveDates),
            "cycleDate",
            spec.Office,
            ipTypes,
            spec.Trigger,
            spec.Tests(),
            spec.RuleKey);
        document["cycle"] = cycle;
        document["sources"] = new JsonArray();
        return new AssembledDraft(spec.File, "CycleSchedule", spec.RuleKey, migratedFrom, ordered, document);
    }

    /// <summary>
    /// The first rule must be triggered by the Action the plan maps to (or by the asset date the plan anchors on, already reported as
    /// MS-07), and every other condition it tests is reported (MS-24) unless the draft states it as one of the authored tests: the
    /// legacy rule fired only when it held. Mirrors <c>BlockAssembler.CheckTrigger</c>.
    /// </summary>
    private static void CheckTrigger(NormalisedRule first, CycleSpec spec, bool hasAuthoredTests, List<GapFinding> findings)
    {
        var actions = LegacyRead.Tested(first, VocabularyExtractor.ActionType, LegacyRead.EqualTo);
        var assetDateTrigger = actions.Count == 0 && first.ConditionFields.Any(f => f.StartsWith("IPRight.", StringComparison.Ordinal));
        if (!assetDateTrigger && (actions.Count != 1 || LegacyRead.ActionCodeOf(actions[0]) != spec.Trigger))
        {
            throw new AssemblyException($"Rule {first.Id} is not triggered by the Action the plan maps to {spec.Trigger}.");
        }

        // The authored tests replace the legacy procedure test, so that one is carried; a plan without tests carries nothing.
        BlockAssembler.ReportUncarriedConditions(first, assetDateTrigger, c => hasAuthoredTests && c.Field == Procedure, findings);
    }

    private static long Months(Offset? offset, long ruleId) =>
        offset is { Unit: 'M', Amount: > 0 } o
            ? o.Amount
            : throw new AssemblyException($"Rule {ruleId} has no positive month offset for a cycle.");

    private static HashSet<string> ProcedureTests(NormalisedRule rule) =>
        rule.Conditions.Where(c => c.Field == Procedure).Select(c => c.Operator + ":" + Text.Key(c.Value)).ToHashSet(StringComparer.Ordinal);
}
