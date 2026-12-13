using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Vocabulary;

namespace Spaarke.Rules.Migration.Assemble;

/// <summary>
/// Assembles one DeadlineFamily draft from its legacy rules (spike plan step 4). The plan
/// (<see cref="BlockSpec"/>) names the rules and supplies what the legacy data has no source for; the legacy
/// rows supply the offsets and are checked against the plan: the subject chain of every tier, the trigger
/// Action, the closing signals and the labels they close. A plan the data does not support stops the run.
/// </summary>
/// <remarks>
/// Transformations (design 8.8, review Q10): a T-MISS tier (created when the previous tier is missed)
/// becomes a member created with the block, so its activation is <c>trigger</c>; the legacy write of
/// Missed on the previous tier is the system TaskMissed Action and is dropped. A T-EXT tier (created when
/// the previous tier is set to Extension Filed) becomes <c>outcome(previous, Extended)</c>. A tier dated from
/// its own base date, which every tier copies from the first Task, is anchored on the Action base date.
/// </remarks>
public static class BlockAssembler
{
    private sealed record Built(MemberSpec Spec, NormalisedRule Rule, string LabelKey, JsonObject Anchor, Offset Due);

    public static AssembledDraft Assemble(BlockSpec spec, IReadOnlyDictionary<long, NormalisedRule> rules, LegacyLookups lookups)
    {
        var findings = new List<GapFinding>(spec.KnownFindings);
        var built = new Dictionary<string, Built>(StringComparer.Ordinal);
        var activations = new Dictionary<string, JsonObject>(StringComparer.Ordinal);

        foreach (var member in spec.Members)
        {
            var rule = LegacyRead.RuleOf(rules, member.RuleId);
            LegacyRead.CheckOffice(rule, spec.Office, lookups);
            var label = LegacyRead.CreatedLabelKey(rule);
            var due = rule.Due ?? throw new AssemblyException($"Rule {rule.Id} has no due offset.");
            if (rule.Base is { Amount: not 0 })
            {
                throw new AssemblyException($"Rule {rule.Id} moves its base date; only a zero base offset is expected.");
            }

            JsonObject anchor;
            JsonObject activation;
            if (member.After is null)
            {
                CheckTrigger(rule, spec, findings);
                activation = new JsonObject { ["on"] = "trigger" };
                anchor = due.BaseField switch
                {
                    LegacyRead.ActionDate => ActionBaseDate(),
                    { } field when field.StartsWith("IPRight.", StringComparison.Ordinal) => ActionBaseDate(),
                    _ => throw new AssemblyException($"Rule {rule.Id} dates its Task from an unsupported base."),
                };
            }
            else
            {
                var previous = built.TryGetValue(member.After, out var found)
                    ? found
                    : throw new AssemblyException($"Member {member.Key} follows {member.After}, which is not assembled before it.");
                if (!LegacyRead.TestsSubject(rule, previous.LabelKey))
                {
                    throw new AssemblyException($"Rule {rule.Id} does not test the Task created by rule {previous.Rule.Id}: the subject chain is broken.");
                }

                activation = TierActivation(rule, member, previous);
                anchor = TierAnchor(rule, member, previous, due);
            }

            built[member.Key] = new Built(member, rule, label, anchor, due);
            activations[member.Key] = activation;
        }

        var members = new JsonArray();
        foreach (var member in spec.Members)
        {
            members.Add(MemberJson(built[member.Key], activations[member.Key], spec, built.Values, findings));
        }

        var extra = new List<long>();
        extra.AddRange(Duplicates(spec, rules, built, findings));
        extra.AddRange(MissedRules(spec, rules, lookups, built, findings));
        var closing = Closings(spec, rules, lookups, built, findings, extra);

        var groups = new JsonArray();
        foreach (var group in spec.Groups)
        {
            groups.Add(GroupJson(group, closing.GetValueOrDefault(group.Code), spec, built.Values, findings));
        }

        var memberRules = spec.Members.Select(m => built[m.Key].Rule).ToArray();
        var ipTypes = LegacyRead.SharedIpTypes(memberRules, lookups, findings, "member-rules-differ-in-ip-type");
        var migratedFrom = memberRules.Select(r => r.Id).Concat(extra).Distinct().Order().ToArray();
        var ordered = Order(findings);

        var document = DraftJson.RuleHeader(
            spec.RuleKey,
            spec.Title,
            "DeadlineFamily",
            migratedFrom,
            spec.Confidence,
            spec.SchemaGaps.Concat(ordered.Where(f => !f.Informational).Select(f => f.GapId)).Append(SpikeGaps.NoEffectiveDates),
            "actionBaseDate",
            spec.Office,
            ipTypes,
            spec.Trigger,
            [],
            spec.Slot);
        document["members"] = members;
        document["closureGroups"] = groups;
        document["sources"] = new JsonArray();
        return new AssembledDraft(spec.File, "DeadlineFamily", spec.RuleKey, migratedFrom, ordered, document);
    }

    internal static IReadOnlyList<GapFinding> Order(IEnumerable<GapFinding> findings) =>
        findings
            .GroupBy(f => (f.GapId, f.What, f.Informational))
            .Select(g => new GapFinding(g.Key.GapId, g.SelectMany(f => f.RuleIds).Distinct().Order().ToArray(), g.Key.What, g.Key.Informational))
            .OrderBy(f => f.GapId, StringComparer.Ordinal)
            .ThenBy(f => f.What, StringComparer.Ordinal)
            .ToArray();

    private static JsonObject ActionBaseDate() => new() { ["op"] = "anchor", ["kind"] = "actionBaseDate" };

    /// <summary>The trigger rule must test the Action the plan triggers on; an asset-date trigger becomes a milestone Action (MS-07).</summary>
    private static void CheckTrigger(NormalisedRule rule, BlockSpec spec, List<GapFinding> findings)
    {
        var actions = LegacyRead.Tested(rule, VocabularyExtractor.ActionType, LegacyRead.EqualTo);
        if (actions.Count == 0 && rule.ConditionFields.Any(f => f.StartsWith("IPRight.", StringComparison.Ordinal)))
        {
            findings.Add(new GapFinding(SpikeGaps.AssetDateTrigger, [rule.Id], "asset-date-trigger-becomes-milestone-action"));
            ReportUncarriedConditions(rule, assetDateTrigger: true, carried: _ => false, findings);
            return;
        }

        if (actions.Count != 1 || LegacyRead.ActionCodeOf(actions[0]) != spec.Trigger)
        {
            throw new AssemblyException($"Rule {rule.Id} is not triggered by the Action the plan maps to {spec.Trigger}.");
        }

        ReportUncarriedConditions(rule, assetDateTrigger: false, carried: _ => false, findings);
    }

    /// <summary>
    /// A finding (MS-24) for every condition of a trigger rule that the draft neither consumes as its trigger nor carries as a test:
    /// the legacy rule fired only when it held, the draft fires without it. The one benign shape, "Action Date is set", which any
    /// recorded Action satisfies, is informational: reported, not listed in the draft's gaps. Ids only, never the legacy value.
    /// </summary>
    /// <param name="rule">The rule that starts the block or cycle.</param>
    /// <param name="assetDateTrigger">True when the trigger is an asset date being set (the "is set" tests on asset fields are then the trigger).</param>
    /// <param name="carried">True for a condition the draft states elsewhere (a cycle's authored tests).</param>
    /// <param name="findings">Receives the findings.</param>
    internal static void ReportUncarriedConditions(NormalisedRule rule, bool assetDateTrigger, Func<NormalisedCondition, bool> carried, List<GapFinding> findings)
    {
        foreach (var condition in rule.Conditions)
        {
            var isActionTrigger = condition.Field == VocabularyExtractor.ActionType && condition.Operator == LegacyRead.EqualTo;
            var isAssetTrigger = assetDateTrigger
                && condition.Field.StartsWith("IPRight.", StringComparison.Ordinal)
                && condition.Operator == LegacyRead.NotEqualTo
                && condition.IsNullLiteral;
            if (isActionTrigger || isAssetTrigger || carried(condition))
            {
                continue;
            }

            var implied = condition.Field == LegacyRead.ActionDate && condition.Operator == LegacyRead.NotEqualTo && condition.IsNullLiteral;
            findings.Add(new GapFinding(
                SpikeGaps.TriggerConditionNotCarried,
                [rule.Id],
                implied ? "trigger-condition-implied-action-date-set" : "trigger-condition-not-carried",
                implied));
        }
    }

    private static JsonObject TierActivation(NormalisedRule rule, MemberSpec member, Built previous)
    {
        if (LegacyRead.Tested(rule, VocabularyExtractor.TaskStatus, LegacyRead.EqualTo).Contains(LegacyRead.StatusExtensionFiled, StringComparer.Ordinal))
        {
            return new JsonObject { ["on"] = "outcome", ["member"] = previous.Spec.Key, ["outcome"] = "Extended" };
        }

        var missedTier = rule.Conditions.Any(c => c.Field == LegacyRead.TaskDueDate && c.Operator == LegacyRead.LessThan);
        if (missedTier || member.AnchorOnAfter)
        {
            // T-MISS: every response tier is created up front (design 8.8). T-CREATED: created with the Task it dates from.
            return new JsonObject { ["on"] = "trigger" };
        }

        throw new AssemblyException($"Rule {rule.Id} follows rule {previous.Rule.Id} in a way the plan does not cover.");
    }

    private static JsonObject TierAnchor(NormalisedRule rule, MemberSpec member, Built previous, Offset due)
    {
        if (member.AnchorOnAfter)
        {
            return due.BaseField == LegacyRead.TaskDueDate
                ? new JsonObject { ["op"] = "anchor", ["kind"] = "memberDate", ["member"] = previous.Spec.Key, ["date"] = "due", ["basis"] = "computed" }
                : throw new AssemblyException($"Rule {rule.Id} is not dated from the due date of the Task it follows.");
        }

        if (due.BaseField != LegacyRead.TaskBaseDate || previous.Anchor["kind"]?.GetValue<string>() != "actionBaseDate")
        {
            throw new AssemblyException($"Rule {rule.Id} is not dated from the base date its chain copies from the trigger Action.");
        }

        return ActionBaseDate();
    }

    private static JsonObject MemberJson(Built member, JsonObject activation, BlockSpec spec, IEnumerable<Built> all, List<GapFinding> findings)
    {
        var formula = new JsonArray { member.Anchor.DeepClone() };
        if (DraftJson.Period(member.Due) is { } period)
        {
            formula.Add(new JsonObject { ["op"] = member.Due.Amount < 0 ? "minus" : "plus", ["period"] = period });
        }

        formula.Add(member.Spec.Roll == "none"
            ? new JsonObject { ["op"] = "roll", ["mode"] = "none" }
            : new JsonObject { ["op"] = "roll", ["mode"] = member.Spec.Roll, ["calendar"] = spec.Calendar });

        var json = new JsonObject
        {
            ["key"] = member.Spec.Key,
            ["taskType"] = member.Spec.TaskType,
            ["class"] = member.Spec.Class,
            ["closureGroup"] = member.Spec.Group,
            ["closeMode"] = member.Spec.CloseMode,
            ["activation"] = activation,
            ["gate"] = "Auto",
            ["formula"] = formula,
        };

        if (member.Spec.Terminal)
        {
            json["terminal"] = true;
        }

        if (FinalDueMember(member, all, findings) is { } finalDue)
        {
            json["finalDueMember"] = finalDue;
        }

        return json;
    }

    /// <summary>
    /// The terminal member of the same group whose due date is this member's legacy final due date, or null
    /// when the final due date is the member's own due date. A final due date no terminal member carries is
    /// a finding (MS-12) and is not drafted.
    /// </summary>
    private static string? FinalDueMember(Built member, IEnumerable<Built> all, List<GapFinding> findings)
    {
        if (member.Rule.Final is not { } final || (final.Unit == member.Due.Unit && final.Amount == member.Due.Amount))
        {
            return null;
        }

        if (final.BaseField != member.Due.BaseField)
        {
            throw new AssemblyException($"Rule {member.Rule.Id} dates its final due date from another base than its due date.");
        }

        var target = all.FirstOrDefault(b =>
            b.Spec.Terminal
            && b.Spec.Key != member.Spec.Key
            && b.Spec.Group == member.Spec.Group
            && JsonNode.DeepEquals(b.Anchor, member.Anchor)
            && b.Due.Unit == final.Unit
            && b.Due.Amount == final.Amount);
        if (target is null)
        {
            findings.Add(new GapFinding(SpikeGaps.FinalDueWithoutMember, [member.Rule.Id], "final-due-date-not-drafted"));
            return null;
        }

        return target.Spec.Key;
    }

    /// <summary>A duplicate must repeat its member exactly (same Task followed, same offsets); otherwise the legacy data contradicts itself and the run stops.</summary>
    private static IEnumerable<long> Duplicates(BlockSpec spec, IReadOnlyDictionary<long, NormalisedRule> rules, Dictionary<string, Built> built, List<GapFinding> findings)
    {
        foreach (var duplicate in spec.Duplicates)
        {
            var rule = LegacyRead.RuleOf(rules, duplicate.RuleId);
            var member = built[duplicate.Member];
            var previous = member.Spec.After is { } after ? built[after] : null;
            if (previous is null || !LegacyRead.TestsSubject(rule, previous.LabelKey) || rule.Due != member.Rule.Due || rule.Final != member.Rule.Final)
            {
                throw new AssemblyException($"Rule {rule.Id} does not repeat rule {member.Rule.Id}: the legacy rules contradict each other.");
            }

            findings.Add(new GapFinding(SpikeGaps.DuplicateTierRule, [member.Rule.Id, rule.Id], "duplicate-tier-merged"));
            yield return rule.Id;
        }
    }

    /// <summary>Miss rules mark a member Missed: the TaskMissed system Action does that. A completion date of today is dropped (MS-01).</summary>
    private static IEnumerable<long> MissedRules(BlockSpec spec, IReadOnlyDictionary<long, NormalisedRule> rules, LegacyLookups lookups, Dictionary<string, Built> built, List<GapFinding> findings)
    {
        foreach (var id in spec.MissedRules)
        {
            var rule = LegacyRead.RuleOf(rules, id);
            var member = built.Values.FirstOrDefault(b => LegacyRead.TestsSubject(rule, b.LabelKey))
                ?? throw new AssemblyException($"Miss rule {id} tests no member of the block.");
            if (!LegacyRead.StatusWrites(rule, lookups).Contains((member.LabelKey, LegacyRead.StatusMissed)))
            {
                throw new AssemblyException($"Miss rule {id} does not mark the member it tests as Missed.");
            }

            if (LegacyRead.WritesCompletionToday(rule, lookups))
            {
                findings.Add(new GapFinding(SpikeGaps.MissedWritesCompletionDate, [id], "missed-completion-date-dropped"));
            }

            yield return id;
        }
    }

    /// <summary>
    /// Group code to its closing Actions. Each closing rule must test only the signals the plan maps, and
    /// must set members of one group to Completed. A close of a Task outside the block is MS-02; a close
    /// of fewer members than the group has is MS-03 (group closing Actions close every open member).
    /// </summary>
    private static Dictionary<string, SortedSet<string>> Closings(
        BlockSpec spec,
        IReadOnlyDictionary<long, NormalisedRule> rules,
        LegacyLookups lookups,
        Dictionary<string, Built> built,
        List<GapFinding> findings,
        List<long> migratedFrom)
    {
        // Two members creating one Task label cannot be told apart by the legacy rules that close them by label. The message names
        // members and rules only: a label is legacy text and never goes into a message.
        var byLabel = new Dictionary<string, Built>(StringComparer.Ordinal);
        foreach (var member in built.Values)
        {
            if (!byLabel.TryAdd(member.LabelKey, member))
            {
                throw new AssemblyException(
                    $"Members {byLabel[member.LabelKey].Spec.Key} (rule {byLabel[member.LabelKey].Rule.Id}) and {member.Spec.Key} (rule {member.Rule.Id}) of {spec.RuleKey} create the same Task label; closing rules cannot tell them apart.");
            }
        }

        var result = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var closing in spec.Closings)
        {
            var rule = LegacyRead.RuleOf(rules, closing.RuleId);
            var tested = new HashSet<string>(StringComparer.Ordinal);
            foreach (var condition in rule.Conditions)
            {
                var signal = condition.Field is VocabularyExtractor.DocumentCode or VocabularyExtractor.ActionType && condition.Operator == LegacyRead.EqualTo;
                var value = Text.Clean(condition.Value);
                if (!signal || !closing.Signals.ContainsKey(value))
                {
                    throw new AssemblyException($"Closing rule {rule.Id} tests a condition the plan does not map.");
                }

                tested.Add(value);
            }

            if (closing.Signals.Keys.Any(k => !tested.Contains(k)))
            {
                throw new AssemblyException($"Closing rule {rule.Id} does not test every signal the plan maps.");
            }

            var covered = new List<Built>();
            var foreign = false;
            foreach (var (label, status) in LegacyRead.StatusWrites(rule, lookups))
            {
                if (!byLabel.TryGetValue(label, out var member))
                {
                    foreign = true;
                    continue;
                }

                if (status != LegacyRead.StatusCompleted)
                {
                    throw new AssemblyException($"Closing rule {rule.Id} sets a member to a status other than Completed.");
                }

                covered.Add(member);
            }

            var groups = covered.Select(m => m.Spec.Group).Distinct(StringComparer.Ordinal).ToArray();
            if (groups.Length != 1)
            {
                throw new AssemblyException($"Closing rule {rule.Id} closes members of {groups.Length} groups; exactly one was expected.");
            }

            if (foreign)
            {
                findings.Add(new GapFinding(SpikeGaps.CrossBlockClosure, [rule.Id], "closes-a-task-of-another-block"));
            }

            var groupSize = spec.Members.Count(m => m.Group == groups[0]);
            if (covered.Select(m => m.Spec.Key).Distinct(StringComparer.Ordinal).Count() < groupSize)
            {
                findings.Add(new GapFinding(SpikeGaps.ClosingNarrowerThanGroup, [rule.Id], "closing-widened-to-whole-group"));
            }

            if (!result.TryGetValue(groups[0], out var codes))
            {
                result[groups[0]] = codes = new SortedSet<string>(StringComparer.Ordinal);
            }

            codes.UnionWith(closing.Signals.Values);
            migratedFrom.Add(rule.Id);
        }

        return result;
    }

    private static JsonObject GroupJson(GroupSpec group, SortedSet<string>? closingCodes, BlockSpec spec, IEnumerable<Built> all, List<GapFinding> findings)
    {
        var json = new JsonObject
        {
            ["code"] = group.Code,
            ["policy"] = group.Policy,
            // Task 004 acceptance 6: no draft closes a group automatically.
            ["closeGate"] = "Confirm",
        };

        if (closingCodes is { Count: > 0 })
        {
            json["closingActions"] = new JsonArray(closingCodes
                .Select(code => (JsonNode?)new JsonObject { ["actionTypeCode"] = code, ["closeOutcome"] = "Completed", ["target"] = "allOpen" })
                .ToArray());
        }
        else if (group.Policy == "closedByAction")
        {
            throw new AssemblyException($"Group {group.Code} of {spec.RuleKey} closes only by Action but no closing rule maps to it.");
        }
        else if (group.Policy == "firstCompletes")
        {
            var first = all.First(b => b.Spec.Group == group.Code);
            findings.Add(new GapFinding(SpikeGaps.NoClosingRule, [first.Rule.Id], "no-closing-rule"));
        }

        if (group.Inferred)
        {
            json["inferred"] = true;
        }

        return json;
    }
}
