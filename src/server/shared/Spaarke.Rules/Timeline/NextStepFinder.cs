using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.RuleTypes;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Timeline;

/// <summary>
/// The possible next steps of a right's open blocks (design 8.8, category 3): what could close them, extend them or add to them, with
/// what would trigger each and no date. Pure: facts and the release go in, a list comes out; nothing is created.
/// </summary>
/// <remarks>
/// <para><b>Sources.</b> For each open block, in block id order: (1) the outcomes the block's open Tasks can be closed with, from the
/// catalog (a non-final rejection's response Task: Completed records the response Action, Extended the extension Action, Abandoned
/// starts nothing); (2) the Actions the rule declares: the closing Actions of each closure group with an open member, the closing
/// Actions of the whole block, the Actions and misses that add a remedy member; (3) for a watch item, its confirming Actions and its
/// lapse. A rule that declares nothing about a branch the catalog allows still lists the branch: the catalog is the right's full set
/// of paths, the rule says what each does to the block.</para>
/// <para><b>Open members.</b> The host lists a block's members with their dates; a member with a completion date is closed and gives no
/// step. A block with no members listed is read as the rule created it: the members that activate on the trigger.</para>
/// <para>NotApplicable and Missed are not steps: closing a Task as not applicable starts nothing and is not a branch of the right's
/// life (design 8.8), and a miss is the miss sweep's, not a person's choice (the miss itself is listed where a rule adds a remedy
/// for it).</para>
/// </remarks>
internal static class NextStepFinder
{
    /// <summary>The next steps and the reasons some could not be found.</summary>
    internal static (IReadOnlyList<NextStep> Steps, IReadOnlyList<ProjectionDiagnostic> Diagnostics) Find(ProjectionContext context)
    {
        var steps = new List<NextStep>();
        var diagnostics = new List<ProjectionDiagnostic>();
        var blocks = context.OpenBlocks
            .OrderBy(b => b.BlockId, StringComparer.Ordinal)
            .ThenBy(b => b.RuleKey, StringComparer.Ordinal)
            .ThenBy(b => b.RuleVersion)
            .ToList();

        if (blocks.Count > 0 && context.Catalog is null)
        {
            diagnostics.Add(new ProjectionDiagnostic
            {
                Kind = ProjectionDiagnosticKind.CatalogMissing,
                Message = "There is no catalog, so the outcomes the open Tasks can be closed with are not known; only the Actions the rules declare are listed.",
            });
        }

        foreach (var block in blocks)
        {
            var rule = context.Rules.FirstOrDefault(r => string.Equals(r.Document.RuleKey, block.RuleKey, StringComparison.Ordinal) && r.Document.Version == block.RuleVersion);
            if (rule is null)
            {
                diagnostics.Add(new ProjectionDiagnostic
                {
                    Kind = ProjectionDiagnosticKind.UnknownRule,
                    Message = "The open block " + block.BlockId + " names " + block.RuleKey + " version " + Number(block.RuleVersion) + ", which is not in the release; its next steps are not known.",
                    RuleKey = block.RuleKey,
                });
                continue;
            }

            var reference = new PlanRuleReference { RuleKey = rule.Document.RuleKey, Version = rule.Document.Version, ContentHash = rule.ContentHash, Assurance = rule.Document.Assurance };
            switch (rule.Document.RuleType)
            {
                case RuleType.DeadlineFamily:
                    Family(context, block, rule, reference, steps, diagnostics);
                    break;

                case RuleType.Watch:
                    Watch(context, block, rule, reference, steps, diagnostics);
                    break;

                default:
                    diagnostics.Add(new ProjectionDiagnostic
                    {
                        Kind = ProjectionDiagnosticKind.ContentDefect,
                        Message = "The open block " + block.BlockId + " names " + block.RuleKey + ", a " + rule.Document.RuleType + " rule, which creates no block.",
                        RuleKey = block.RuleKey,
                    });
                    break;
            }
        }

        return (steps, diagnostics);
    }

    private static void Family(ProjectionContext context, OpenBlock block, CompiledRule rule, PlanRuleReference reference, List<NextStep> steps, List<ProjectionDiagnostic> diagnostics)
    {
        var document = rule.Document;
        var declared = document.Members ?? [];
        var present = Present(block, declared);
        var open = declared
            .Where(m => present.Contains(m.Key) && !Completed(block, m.Key))
            .OrderBy(m => m.Key, StringComparer.Ordinal)
            .ToList();
        if (open.Count == 0)
        {
            return;
        }

        // 1. What a person can close the open Tasks with.
        CompleteSteps(
            context,
            block,
            reference,
            open.Select(m => new OpenMember(m.Key, m.TaskType)).ToList(),
            (member, outcome) => declared
                .Where(m => m.Activation is OutcomeActivation activation
                    && string.Equals(activation.Member, member, StringComparison.Ordinal)
                    && activation.Outcome == outcome
                    && !present.Contains(m.Key))
                .Select(m => m.Key)
                .Order(StringComparer.Ordinal)
                .ToList(),
            steps,
            diagnostics);

        // 2. The Actions that close a closure group.
        foreach (var group in document.ClosureGroups ?? [])
        {
            foreach (var closing in group.ClosingActions ?? [])
            {
                var members = open.Where(m => string.Equals(m.ClosureGroup, group.Code, StringComparison.Ordinal)).Select(m => m.Key).ToList();
                if (members.Count == 0)
                {
                    continue;
                }

                steps.Add(new NextStep
                {
                    Kind = NextStepKind.ClosesGroup,
                    BlockId = block.BlockId,
                    Rule = reference,
                    MemberKeys = members,
                    Outcome = closing.CloseOutcome,
                    ActionTypeCode = closing.ActionTypeCode,
                    ClosureGroup = group.Code,
                    Target = closing.Target,
                });
            }
        }

        // 3. The Actions that close the whole block.
        foreach (var closing in document.BlockClosingActions ?? [])
        {
            steps.Add(new NextStep
            {
                Kind = NextStepKind.ClosesBlock,
                BlockId = block.BlockId,
                Rule = reference,
                MemberKeys = open.Select(m => m.Key).ToList(),
                Outcome = closing.CloseOutcome,
                ActionTypeCode = closing.ActionTypeCode,
            });
        }

        // 4. The Actions that add a remedy member, and 5. the misses that do.
        var absent = declared.Where(m => !present.Contains(m.Key)).ToList();
        foreach (var byAction in absent
            .Where(m => m.Activation is ActionActivation)
            .GroupBy(m => ((ActionActivation)m.Activation).ActionTypeCode, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            steps.Add(new NextStep
            {
                Kind = NextStepKind.AddsMemberOnAction,
                BlockId = block.BlockId,
                Rule = reference,
                ActionTypeCode = byAction.Key,
                ActivatesMemberKeys = byAction.Select(m => m.Key).Order(StringComparer.Ordinal).ToList(),
            });
        }

        foreach (var bySource in absent
            .Where(m => m.Activation is MissedActivation missed && open.Any(o => string.Equals(o.Key, missed.Member, StringComparison.Ordinal)))
            .GroupBy(m => ((MissedActivation)m.Activation).Member, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            steps.Add(new NextStep
            {
                Kind = NextStepKind.AddsMemberOnMiss,
                BlockId = block.BlockId,
                Rule = reference,
                MemberKeys = [bySource.Key],
                SourceMemberKey = bySource.Key,
                ActivatesMemberKeys = bySource.Select(m => m.Key).Order(StringComparer.Ordinal).ToList(),
            });
        }
    }

    private static void Watch(ProjectionContext context, OpenBlock block, CompiledRule rule, PlanRuleReference reference, List<NextStep> steps, List<ProjectionDiagnostic> diagnostics)
    {
        if (rule.Document.Watch is not { } watch)
        {
            diagnostics.Add(new ProjectionDiagnostic
            {
                Kind = ProjectionDiagnosticKind.ContentDefect,
                Message = "The open block " + block.BlockId + " names " + block.RuleKey + ", a Watch rule with no watch part.",
                RuleKey = block.RuleKey,
            });
            return;
        }

        var key = WatchEvaluator.MemberKey;
        if (Completed(block, key))
        {
            return;
        }

        CompleteSteps(context, block, reference, [new OpenMember(key, watch.TaskType)], (_, _) => [], steps, diagnostics);

        foreach (var confirming in watch.ConfirmingActions.Distinct(StringComparer.Ordinal))
        {
            steps.Add(new NextStep
            {
                Kind = NextStepKind.ConfirmsWatch,
                BlockId = block.BlockId,
                Rule = reference,
                MemberKeys = [key],
                Outcome = ContentCompletionOutcome.Completed,
                ActionTypeCode = confirming,
            });
        }

        steps.Add(new NextStep
        {
            Kind = NextStepKind.LapsesWatch,
            BlockId = block.BlockId,
            Rule = reference,
            MemberKeys = [key],
            Outcome = ContentCompletionOutcome.NotApplicable,
            ActionTypeCode = watch.LapseAction,
        });
    }

    /// <summary>
    /// One step for each outcome a Task type of the open members can be closed with, members that behave alike together (the same
    /// Task type, and the same remedy members added by the outcome).
    /// </summary>
    private static void CompleteSteps(
        ProjectionContext context,
        OpenBlock block,
        PlanRuleReference reference,
        IReadOnlyList<OpenMember> open,
        Func<string, ContentCompletionOutcome, IReadOnlyList<string>> activated,
        List<NextStep> steps,
        List<ProjectionDiagnostic> diagnostics)
    {
        if (context.Catalog is not { } catalog)
        {
            return;
        }

        foreach (var byType in open.GroupBy(m => m.TaskType, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            if (catalog.FindTaskType(byType.Key) is not { } taskType)
            {
                diagnostics.Add(new ProjectionDiagnostic
                {
                    Kind = ProjectionDiagnosticKind.UnknownTaskType,
                    Message = "The Task type " + byType.Key + " of the open block " + block.BlockId + " is not in the catalog; the outcomes it can be closed with are not known.",
                    RuleKey = block.RuleKey,
                });
                continue;
            }

            foreach (var outcome in taskType.CompletionOutcomes.Where(o => o.Outcome is not (ContentCompletionOutcome.Missed or ContentCompletionOutcome.NotApplicable)))
            {
                var groups = byType
                    .Select(m => (Member: m.Key, Activates: activated(m.Key, outcome.Outcome)))
                    .GroupBy(x => string.Join("\u001f", x.Activates), StringComparer.Ordinal)
                    .OrderBy(g => g.Key, StringComparer.Ordinal);
                foreach (var group in groups)
                {
                    steps.Add(new NextStep
                    {
                        Kind = NextStepKind.CompleteTask,
                        BlockId = block.BlockId,
                        Rule = reference,
                        MemberKeys = group.Select(x => x.Member).Order(StringComparer.Ordinal).ToList(),
                        TaskTypeCode = taskType.Code,
                        Outcome = outcome.Outcome,
                        ActionTypeCode = outcome.CompletionActionCode,
                        ActivatesMemberKeys = group.First().Activates,
                    });
                }
            }
        }
    }

    /// <summary>The declared members the block holds: the members the host lists, or, when it lists none, the members the trigger creates.</summary>
    private static HashSet<string> Present(OpenBlock block, IReadOnlyList<RuleTaskMember> declared) =>
        block.Members.Count == 0
            ? declared.Where(m => m.Activation is TriggerActivation).Select(m => m.Key).ToHashSet(StringComparer.Ordinal)
            : declared.Where(m => block.Members.Any(listed => BlockKeys.IsMember(block.BlockId, listed.MemberKey, m.Key))).Select(m => m.Key).ToHashSet(StringComparer.Ordinal);

    private static bool Completed(OpenBlock block, string memberKey) =>
        block.Members.Any(listed => listed.CompletionDate is not null && BlockKeys.IsMember(block.BlockId, listed.MemberKey, memberKey));

    private static string Number(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private sealed class OpenMember(string key, string taskType)
    {
        internal string Key { get; } = key;

        internal string TaskType { get; } = taskType;
    }
}
