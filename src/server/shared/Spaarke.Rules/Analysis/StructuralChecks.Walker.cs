using System.Globalization;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// What a rule names: the Action and Task type codes, the IP reference codes and the asset-date facts, each with the JSON pointer
// of the value. One walk per rule feeds the unknown-code, unused-code, reference-code and anchor checks. It mirrors the places the
// validator (task 105) checks one by one (RuleChecker.ActionCode and TaskCode calls), because the analysis needs the whole list.
public static partial class StructuralChecks
{
    private enum CodeRole
    {
        TriggerAction,
        ActivationAction,
        ClosingAction,
        BlockClosingAction,
        WatchConfirmingAction,
        WatchLapseAction,
        CreatedAction,
        MemberTask,
        WatchTask,
        CycleTask,
        ClosedTask,
        SupersededTask,
    }

    private readonly record struct CodeUse(CodeRole Role, string Code, string Pointer)
    {
        internal bool IsAction => Role <= CodeRole.CreatedAction;
    }

    private readonly record struct ReferenceUse(IpReferenceKind Kind, string Code, string Pointer);

    private readonly record struct FactUse(string Fact, string Pointer);

    private readonly record struct StepList(string Pointer, IReadOnlyList<RuleStep> Steps);

    /// <summary>Everything one rule names, in document order.</summary>
    private sealed class RuleUses
    {
        internal List<CodeUse> Codes { get; } = [];

        internal List<ReferenceUse> References { get; } = [];

        internal List<FactUse> Facts { get; } = [];

        /// <summary>Every date formula of the rule: member formulas, the watch formula, UpdateField formulas.</summary>
        internal List<StepList> Formulas { get; } = [];

        internal static RuleUses Collect(RuleDocument rule)
        {
            var uses = new RuleUses();
            if (rule.Match.Trigger is ActionTypeTrigger trigger)
            {
                uses.Codes.AddRange(trigger.Codes.Select((code, i) => new CodeUse(CodeRole.TriggerAction, code, trigger.PointerOf(i))));
            }

            if (rule.GoverningDate is { Kind: RuleGoverningDateKind.AssetDate, Fact: { } governing })
            {
                uses.Facts.Add(new FactUse(governing, "/governingDate/fact"));
            }

            uses.CollectTests(rule.Match.Tests);
            uses.CollectMembers(rule);
            uses.CollectWatch(rule.Watch);
            uses.CollectCycle(rule.Cycle);
            uses.CollectOutcomes(rule.Outcomes);
            foreach (var formula in uses.Formulas)
            {
                uses.CollectSteps(formula);
            }

            return uses;
        }

        private void CollectTests(IReadOnlyList<RuleTest> tests)
        {
            for (var i = 0; i < tests.Count; i++)
            {
                if (ReferenceKindOfFact(tests[i].Attr) is not { } kind)
                {
                    continue;
                }

                var values = tests[i] switch
                {
                    InTest inTest => inTest.Values,
                    NotInTest notIn => notIn.Values,
                    _ => [],
                };
                for (var v = 0; v < values.Count; v++)
                {
                    if (values[v].Text is { } text)
                    {
                        References.Add(new ReferenceUse(kind, text, Item(Item("/match/tests", i) + "/values", v)));
                    }
                }
            }
        }

        private void CollectMembers(RuleDocument rule)
        {
            for (var i = 0; i < (rule.Members?.Count ?? 0); i++)
            {
                var member = rule.Members![i];
                var pointer = Item("/members", i);
                Codes.Add(new CodeUse(CodeRole.MemberTask, member.TaskType, pointer + "/taskType"));
                if (member.Activation is ActionActivation action)
                {
                    Codes.Add(new CodeUse(CodeRole.ActivationAction, action.ActionTypeCode, pointer + "/activation/actionTypeCode"));
                }

                Formulas.Add(new StepList(pointer + "/formula", member.Formula));
            }

            for (var g = 0; g < (rule.ClosureGroups?.Count ?? 0); g++)
            {
                var closing = rule.ClosureGroups![g].ClosingActions;
                for (var c = 0; c < (closing?.Count ?? 0); c++)
                {
                    Codes.Add(new CodeUse(CodeRole.ClosingAction, closing![c].ActionTypeCode, Item(Item("/closureGroups", g) + "/closingActions", c) + "/actionTypeCode"));
                }
            }

            for (var b = 0; b < (rule.BlockClosingActions?.Count ?? 0); b++)
            {
                Codes.Add(new CodeUse(CodeRole.BlockClosingAction, rule.BlockClosingActions![b].ActionTypeCode, Item("/blockClosingActions", b) + "/actionTypeCode"));
            }
        }

        private void CollectWatch(RuleWatch? watch)
        {
            if (watch is null)
            {
                return;
            }

            Codes.Add(new CodeUse(CodeRole.WatchTask, watch.TaskType, "/watch/taskType"));
            for (var i = 0; i < watch.ConfirmingActions.Count; i++)
            {
                Codes.Add(new CodeUse(CodeRole.WatchConfirmingAction, watch.ConfirmingActions[i], Item("/watch/confirmingActions", i)));
            }

            if (watch.LapseAction is { } lapse)
            {
                Codes.Add(new CodeUse(CodeRole.WatchLapseAction, lapse, "/watch/lapseAction"));
            }

            Formulas.Add(new StepList("/watch/formula", watch.Formula));
        }

        private void CollectCycle(ParametersCycleSchedule? cycle)
        {
            if (cycle is null)
            {
                return;
            }

            Codes.Add(new CodeUse(CodeRole.CycleTask, cycle.DueTaskType, "/cycle/dueTaskType"));
            if (cycle.InstructionTaskType is { } instruction)
            {
                Codes.Add(new CodeUse(CodeRole.CycleTask, instruction, "/cycle/instructionTaskType"));
            }

            for (var i = 0; i < cycle.StartStageCodes.Count; i++)
            {
                References.Add(new ReferenceUse(IpReferenceKind.Stage, cycle.StartStageCodes[i], Item("/cycle/startStageCodes", i)));
            }

            if (cycle.Base.Kind is ParametersCycleBaseKind.AssetDate or ParametersCycleBaseKind.FirstNonEmpty)
            {
                AddFact(cycle.Base.Fact, "/cycle/base/fact");
                AddFact(cycle.Base.OrElse, "/cycle/base/orElse");
            }

            AddFact(cycle.FirstTermOnOrAfter, "/cycle/firstTermOnOrAfter");
            if (cycle.Until.Kind == ParametersCycleUntilKind.AssetDate)
            {
                AddFact(cycle.Until.Fact, "/cycle/until/fact");
            }
        }

        private void CollectOutcomes(IReadOnlyList<RuleOutcome>? outcomes)
        {
            for (var i = 0; i < (outcomes?.Count ?? 0); i++)
            {
                var pointer = Item("/outcomes", i);
                switch (outcomes![i])
                {
                    case CreateEventOutcome create:
                        Codes.Add(new CodeUse(CodeRole.CreatedAction, create.ActionTypeCode, pointer + "/actionTypeCode"));
                        break;
                    case CloseEventOutcome close:
                        AddTaskTypes(close.TaskTypes, pointer, CodeRole.ClosedTask);
                        break;
                    case SupersedeEventOutcome supersede:
                        AddTaskTypes(supersede.TaskTypes, pointer, CodeRole.SupersededTask);
                        break;
                    case UpdateFieldOutcome update:
                        if (update.Formula is { } formula)
                        {
                            Formulas.Add(new StepList(pointer + "/formula", formula));
                        }

                        if (update is { ValueKind: RuleValueKind.Code, Value.Text: { } value } && ReferenceKindOfField(update.Field) is { } kind)
                        {
                            References.Add(new ReferenceUse(kind, value, pointer + "/value"));
                        }

                        break;
                    case CreateRecordOutcome record when record.FilingTypeCode is { } recordFilingType:
                        References.Add(new ReferenceUse(IpReferenceKind.FilingType, recordFilingType, pointer + "/filingTypeCode"));
                        break;
                    case CreateFamilyMembersOutcome family:
                        References.Add(new ReferenceUse(IpReferenceKind.FilingType, family.FilingTypeCode, pointer + "/filingTypeCode"));
                        for (var o = 0; o < (family.FilingTypeOverrides?.Count ?? 0); o++)
                        {
                            References.Add(new ReferenceUse(IpReferenceKind.FilingType, family.FilingTypeOverrides![o].FilingTypeCode, Item(pointer + "/filingTypeOverrides", o) + "/filingTypeCode"));
                        }

                        break;
                }
            }
        }

        private void CollectSteps(StepList formula)
        {
            for (var s = 0; s < formula.Steps.Count; s++)
            {
                var pointer = Item(formula.Pointer, s);
                switch (formula.Steps[s])
                {
                    case RuleDateRefStep reference:
                        if (reference.Kind is RuleDateRefKind.AssetDate or RuleDateRefKind.FirstNonEmpty)
                        {
                            AddFact(reference.Fact, pointer + "/fact");
                            if (reference.Kind == RuleDateRefKind.FirstNonEmpty)
                            {
                                AddFact(reference.OrElse, pointer + "/orElse");
                            }
                        }
                        else if (reference.Kind == RuleDateRefKind.LinkDate && reference.LinkTypeCode is { } linkType)
                        {
                            References.Add(new ReferenceUse(IpReferenceKind.LinkType, linkType, pointer + "/linkTypeCode"));
                        }

                        break;
                    case AnniversaryStep anniversary:
                        AddFact(anniversary.Of, pointer + "/of");
                        break;
                }
            }
        }

        private void AddTaskTypes(IReadOnlyList<string> taskTypes, string pointer, CodeRole role)
        {
            for (var t = 0; t < taskTypes.Count; t++)
            {
                Codes.Add(new CodeUse(role, taskTypes[t], Item(pointer + "/taskTypes", t)));
            }
        }

        private void AddFact(string? fact, string pointer)
        {
            if (fact is not null)
            {
                Facts.Add(new FactUse(fact, pointer));
            }
        }
    }

    /// <summary>The kind of IP reference code a match test on <paramref name="fact"/> reads, or null (IP fact contract 1.2.0, facts README).</summary>
    private static IpReferenceKind? ReferenceKindOfFact(string fact) => fact switch
    {
        "asset.status.stageCode" => IpReferenceKind.Stage,
        "asset.status.closedReasonCode" => IpReferenceKind.ClosedReason,
        "asset.filingType.code" => IpReferenceKind.FilingType,
        "asset.filingType.routeCode" => IpReferenceKind.Route,
        "asset.filingType.filingKindCode" => IpReferenceKind.FilingKind,
        "asset.filingType.subtypeCode" => IpReferenceKind.Subtype,
        _ => null,
    };

    /// <summary>The kind of IP reference code an UpdateField on <paramref name="field"/> writes, or null. The engine writes the stage and the closed reason (IP contract W2).</summary>
    private static IpReferenceKind? ReferenceKindOfField(string field) => field switch
    {
        "asset.status.stageCode" => IpReferenceKind.Stage,
        "asset.status.closedReasonCode" => IpReferenceKind.ClosedReason,
        _ => null,
    };

    private static string Item(string pointer, int index) => pointer + "/" + index.ToString(CultureInfo.InvariantCulture);
}
