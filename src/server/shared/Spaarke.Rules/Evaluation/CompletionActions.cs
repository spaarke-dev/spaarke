using System.Buffers;
using System.Text;
using System.Text.Json;
using NodaTime;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Evaluation.RuleTypes;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation;

/// <summary>How a Task came to be closed (design 8.8, FR-07). Only a person's close records a completion Action.</summary>
public enum CompletionCause
{
    /// <summary>A person closed it: quick, bulk quick, confirm or decision (design 8.7). Records the outcome's completion Action.</summary>
    Person,

    /// <summary>Its closure group closed it because a sibling completed (design 6.2 <c>firstCompletes</c>). Records nothing.</summary>
    ClosureGroup,

    /// <summary>A recalculation cancelled or closed it (design 8.2, FR-17). Records nothing.</summary>
    Recalculation,

    /// <summary>
    /// An Action closed it (<c>closedByAction</c>, a block-closing Action, a watch's confirming Action or lapse). That Action is already
    /// recorded and is what later rules trigger on, so the close records nothing more.
    /// </summary>
    Action,
}

/// <summary>A Task outcome as the host recorded it: the input of <see cref="CompletionActions.Decide"/>.</summary>
public sealed class TaskCompletion
{
    /// <summary>The Task's id as the host knows it (opaque; hashed into the completion Action's id).</summary>
    public required string TaskId { get; init; }

    /// <summary>The Task type code (<c>TM.RENEWAL</c>). The catalog's entry for it says which Action each outcome records.</summary>
    public required string TaskTypeCode { get; init; }

    /// <summary>The outcome recorded.</summary>
    public required ContentCompletionOutcome Outcome { get; init; }

    /// <summary>The completion date (the completion Action's base date, design 6.2).</summary>
    public required LocalDate CompletionDate { get; init; }

    /// <summary>How the Task was closed.</summary>
    public required CompletionCause Cause { get; init; }

    /// <summary>The block id stamped on the Task, when it is a block member. Given with <see cref="MemberKey"/> or not at all.</summary>
    public string? BlockId { get; init; }

    /// <summary>The member key stamped on the Task, when it is a block member.</summary>
    public string? MemberKey { get; init; }

    /// <summary>The facts a confirm or decision close collected, named <c>action.*</c> (design 8.7). Empty for a quick close.</summary>
    public FactSnapshot Facts { get; init; } = FactSnapshot.Empty;
}

/// <summary>What a recorded Task outcome starts: the completion Action to evaluate, or nothing and why.</summary>
public sealed class CompletionActionDecision
{
    private CompletionActionDecision(EvaluationAction? action, string reason)
    {
        Action = action;
        Reason = reason;
    }

    /// <summary>The completion Action that re-enters evaluation; null when the outcome starts nothing.</summary>
    public EvaluationAction? Action { get; }

    /// <summary>Why, in one sentence (shown in the run record and the "what will completing this start" view).</summary>
    public string Reason { get; }

    internal static CompletionActionDecision Records(EvaluationAction action, string reason) => new(action, reason);

    internal static CompletionActionDecision Nothing(string reason) => new(null, reason);
}

/// <summary>
/// Completion Actions and the re-entry of recorded facts (design 8.8, FR-04, FR-07): a recorded Task outcome becomes the Action its
/// Task type declares, and an Action's recorded dates are visible to the rules it triggers. Pure, like the evaluator.
/// </summary>
/// <remarks>
/// <para><b><see cref="Decide"/></b> maps a recorded outcome to its completion Action (FR-07). A rule never fires on a Task status: the
/// outcome records an Action type code and rules trigger on that code. Only a person's close records one; a close by the closure group,
/// by recalculation or by an Action, an outcome the Task type declares no Action for, NotApplicable and Missed (the miss sweep's own
/// TaskMissed Action) record nothing. The Action's id is a hash of the Task id, the outcome and the Action type code, so a re-delivered
/// completion has the same id and the executor's claim (task 403) dedupes it.</para>
/// <para><b><see cref="Reenter"/></b> evaluates one Action the way a host evaluates every Action, in three steps over
/// <see cref="Evaluator.Evaluate"/>:</para>
/// <list type="number">
/// <item>Milestone anchors: when the Action type is a milestone (catalog <c>recordsFact</c>), the fact it records is the Action's base
/// date for this evaluation, even if the right's snapshot does not have it yet (late-arriving asset dates, FR-04).</item>
/// <item>The FieldDerivation rules the Action triggers are evaluated first. The asset fields they write are then read with their new
/// values by the other rules of the same Action: <c>TM.RENEWAL.FILED</c> advances <c>asset.dates.expiry</c> and the next-renewal rule
/// anchors on the advanced date, not the old one and not the completion date (design 8.8). Two derivations that write different values
/// to one field make it null, so a rule anchored on it reports the missing fact rather than guess.</item>
/// <item>The other rules and the open blocks are evaluated with those facts; open watch items (blocks created by a Watch rule) are
/// resolved by the Watch evaluator (confirmed or lapsed, design 6.3).</item>
/// </list>
/// <para>The plan lists the field writes, then the watch closes and lapse Actions, then the rest in the evaluator's order. It is one
/// evaluation: nothing here chains a planned system Action into a further evaluation (loop control is the executor's, design 8.2).</para>
/// </remarks>
public static class CompletionActions
{
    /// <summary>The hashing scheme of a completion Action id, part of the hashed text.</summary>
    public const string Scheme = "spaarke.rules.completion-action/1";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The completion Action a recorded Task outcome records (FR-07), or nothing and why.</summary>
    /// <exception cref="ArgumentException">An id or code is blank, or only one of block id and member key is given.</exception>
    public static CompletionActionDecision Decide(TaskCompletion completion, CatalogSet catalog)
    {
        ArgumentNullException.ThrowIfNull(completion);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrWhiteSpace(completion.TaskId);
        ArgumentException.ThrowIfNullOrWhiteSpace(completion.TaskTypeCode);
        ArgumentNullException.ThrowIfNull(completion.Facts);
        if ((completion.BlockId is null) != (completion.MemberKey is null))
        {
            throw new ArgumentException("A block member is named by its block id and its member key together.", nameof(completion));
        }

        switch (completion.Cause)
        {
            case CompletionCause.ClosureGroup:
                return CompletionActionDecision.Nothing("Closed by its closure group: a sibling's completion records the Action, this close records none.");
            case CompletionCause.Recalculation:
                return CompletionActionDecision.Nothing("Closed by a recalculation, which records no completion Action.");
            case CompletionCause.Action:
                return CompletionActionDecision.Nothing("Closed by an Action, which is already recorded; the close records nothing more.");
        }

        switch (completion.Outcome)
        {
            case ContentCompletionOutcome.NotApplicable:
                return CompletionActionDecision.Nothing("Closed as not applicable, which starts nothing.");
            case ContentCompletionOutcome.Missed:
                return CompletionActionDecision.Nothing("A miss is the miss sweep's TaskMissed Action, not a completion Action.");
        }

        if (catalog.FindTaskType(completion.TaskTypeCode) is not { } taskType)
        {
            return CompletionActionDecision.Nothing("The Task type " + completion.TaskTypeCode + " is not in the catalog release, so no completion Action is known.");
        }

        if (taskType.FindOutcome(completion.Outcome) is not { } declared)
        {
            return CompletionActionDecision.Nothing("The Task type " + taskType.Code + " declares no outcome " + completion.Outcome + ".");
        }

        if (declared.CompletionActionCode is not { } code)
        {
            return CompletionActionDecision.Nothing("The Task type " + taskType.Code + " records no Action for the outcome " + completion.Outcome + ".");
        }

        var action = new EvaluationAction
        {
            ActionId = ActionId(completion.TaskId, completion.Outcome, code),
            TypeCode = code,
            BaseDate = completion.CompletionDate,
            Facts = completion.Facts,
            Regarding = completion.BlockId is { } blockId
                ? new ActionRegarding { BlockId = blockId, MemberKey = completion.MemberKey!, Outcome = completion.Outcome }
                : null,
        };
        return CompletionActionDecision.Records(action, "The outcome " + completion.Outcome + " of " + taskType.Code + " records " + code + ".");
    }

    /// <summary>
    /// The id of the completion Action that Task <paramref name="taskId"/> records with an outcome: <c>sha256:</c> and 64 lowercase
    /// hex digits over the canonical JSON of the scheme, the Task id, the outcome and the Action type code.
    /// </summary>
    /// <exception cref="ArgumentException">A text is blank or holds a lone surrogate.</exception>
    public static string ActionId(string taskId, ContentCompletionOutcome outcome, string actionTypeCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionTypeCode);
        RequireWellFormed(taskId, nameof(taskId));
        RequireWellFormed(actionTypeCode, nameof(actionTypeCode));

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("actionTypeCode", actionTypeCode);
            writer.WriteString("outcome", ContentEnumNames.ToSchemaName(outcome));
            writer.WriteString("scheme", Scheme);
            writer.WriteString("task", taskId);
            writer.WriteEndObject();
        }

        return ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(buffer.WrittenMemory));
    }

    /// <summary>
    /// Evaluates one Action with the dates it records visible to the rules it triggers, and resolves the open watch items (see the
    /// remarks). The same inputs give a byte-identical plan.
    /// </summary>
    public static OutcomePlan Reenter(EvaluationContext context, CatalogSet catalog)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(context.Action);
        ArgumentNullException.ThrowIfNull(catalog);

        var diagnostics = new List<PlanDiagnostic>();
        var facts = context.Facts;

        // 1. Milestone anchors: the Action records its asset date.
        if (catalog.FindActionType(context.Action.TypeCode) is { Kind: CatalogActionKind.Milestone, RecordsFact: { } recorded })
        {
            facts = Overlay(facts, [new KeyValuePair<string, FactValue>(recorded, FactValue.OfDate(context.Action.BaseDate))]);
        }

        // 2. Field derivations first; their writes are the facts the other rules read.
        var derivations = Evaluator.Evaluate(With(context, facts, context.Rules.Where(IsDerivation).ToList(), []));
        var (written, conflicts) = Written(derivations);
        diagnostics.AddRange(conflicts);
        facts = Overlay(facts, written);

        // 3. The rest, and the open watch items.
        var watchRules = new Dictionary<OpenBlock, CompiledRule>();
        var blocks = new List<OpenBlock>();
        foreach (var block in context.OpenBlocks)
        {
            var rule = context.Rules.FirstOrDefault(r => string.Equals(r.Document.RuleKey, block.RuleKey, StringComparison.Ordinal) && r.Document.Version == block.RuleVersion);
            if (rule?.Document.RuleType == RuleType.Watch)
            {
                watchRules[block] = rule;
            }
            else
            {
                blocks.Add(block);
            }
        }

        var rest = With(context, facts, context.Rules.Where(r => !IsDerivation(r)).ToList(), blocks);
        var watches = new PlanBuilder();
        foreach (var (block, rule) in watchRules.OrderBy(w => w.Key.BlockId, StringComparer.Ordinal).ThenBy(w => w.Key.RuleKey, StringComparer.Ordinal).ThenBy(w => w.Key.RuleVersion))
        {
            WatchEvaluator.Resolve(rest, block, rule, watches);
        }

        var main = Evaluator.Evaluate(rest);

        var plan = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = context.Action.ActionId, ActionTypeCode = context.Action.TypeCode },
            AsOf = context.AsOf,
            Release = context.Settings.Release,
            EngineVersion = context.Settings.EngineVersion,
            CalendarVersions = derivations.CalendarVersions.Concat(watches.CalendarVersions).Concat(main.CalendarVersions)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
            Intents = [.. derivations.Intents, .. watches.Intents, .. main.Intents],
            Diagnostics = [.. diagnostics, .. derivations.Diagnostics, .. watches.Diagnostics, .. main.Diagnostics],
        };
        plan.Validate();
        return plan;
    }

    private static bool IsDerivation(CompiledRule rule) => rule.Document.RuleType == RuleType.FieldDerivation;

    private static EvaluationContext With(EvaluationContext context, FactSnapshot facts, IReadOnlyList<CompiledRule> rules, IReadOnlyList<OpenBlock> blocks) => new()
    {
        Action = context.Action,
        Facts = facts,
        Rules = rules,
        Calendars = context.Calendars,
        Parameters = context.Parameters,
        Settings = context.Settings,
        AsOf = context.AsOf,
        CalendarKnownAt = context.CalendarKnownAt,
        OpenBlocks = blocks,
    };

    /// <summary>The values the planned field writes give, field order (ordinal); a field written with two different values is null.</summary>
    private static (List<KeyValuePair<string, FactValue>> Written, List<PlanDiagnostic> Conflicts) Written(OutcomePlan derivations)
    {
        var written = new List<KeyValuePair<string, FactValue>>();
        var conflicts = new List<PlanDiagnostic>();
        foreach (var field in derivations.Intents.OfType<UpdateFieldIntent>().GroupBy(w => w.Field, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var values = field.Select(Value).ToList();
            var texts = values.Select(v => v.Kind + ":" + v.ToTraceText()).Distinct(StringComparer.Ordinal).ToList();
            if (texts.Count == 1)
            {
                written.Add(new KeyValuePair<string, FactValue>(field.Key, values[0]));
                continue;
            }

            written.Add(new KeyValuePair<string, FactValue>(field.Key, FactValue.Null));
            conflicts.Add(Diagnostics.Defect(
                "The rules " + string.Join(", ", field.Select(w => w.Rule.RuleKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                + " derive different values for " + field.Key + "; rules of this Action that read it see no value.",
                field.First().Rule.RuleKey,
                field.First().MemberKey));
        }

        return (written, conflicts);
    }

    private static FactValue Value(UpdateFieldIntent write) => write.ValueKind switch
    {
        RuleValueKind.Date => FactValue.OfDate(write.DateValue),
        RuleValueKind.Code when write.Value?.Text is { } text => FactValue.OfText(text),
        RuleValueKind.Boolean when write.Value?.Boolean is { } flag => FactValue.OfBoolean(flag),
        RuleValueKind.Integer when write.Value?.Integer is { } number => FactValue.OfInteger(number),
        _ => FactValue.Null,
    };

    private static FactSnapshot Overlay(FactSnapshot facts, IReadOnlyList<KeyValuePair<string, FactValue>> values)
    {
        if (values.Count == 0)
        {
            return facts;
        }

        var map = new SortedDictionary<string, FactValue>(StringComparer.Ordinal);
        foreach (var name in facts.Names)
        {
            facts.TryGet(name, out var value);
            map[name] = value;
        }

        foreach (var (name, value) in values)
        {
            map[name] = value;
        }

        return FactSnapshot.Create(map, facts.Links);
    }

    private static void RequireWellFormed(string text, string name)
    {
        try
        {
            StrictUtf8.GetByteCount(text);
        }
        catch (EncoderFallbackException ex)
        {
            throw new ArgumentException("The text holds a lone surrogate, which has no UTF-8 form, so no stable id.", name, ex);
        }
    }
}
