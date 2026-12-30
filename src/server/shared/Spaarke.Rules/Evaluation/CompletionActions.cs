using System.Buffers;
using System.Text;
using System.Text.Json;
using NodaTime;
using Spaarke.Rules.Canonical;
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
/// Completion Actions (design 8.8, FR-07): a recorded Task outcome becomes the Action its Task type declares. Pure, like the evaluator.
/// </summary>
/// <remarks>
/// <para><b><see cref="Decide"/></b> maps a recorded outcome to its completion Action (FR-07). A rule never fires on a Task status: the
/// outcome records an Action type code and rules trigger on that code. Only a person's close records one; a close by the closure group,
/// by recalculation or by an Action, an outcome the Task type declares no Action for, NotApplicable and Missed (the miss sweep's own
/// TaskMissed Action) record nothing. The Action's id is a hash of the Task id, the outcome and the Action type code, so a re-delivered
/// completion has the same id and the executor's claim (task 403) dedupes it.</para>
/// <para><b>Re-entry</b> is the evaluator's: the completion Action is evaluated through <see cref="Evaluator.Evaluate"/>, the one entry
/// point, which makes its milestone date and its field derivations visible to the rules it triggers and resolves open watch items (review
/// R3b-6; the former <c>Reenter</c> is folded into it).</para>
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
