using System.Globalization;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// The outcome of <see cref="EngineLeftOutTaskReader.ReadAsync"/>: the blocks with left-out Tasks, or a refusal with none, so a caller can never read a refusal as "nothing was
/// left out". The outcomes and codes are those of the open blocks (<see cref="EngineOpenBlocksOutcome"/>): a host ends its evaluation the same way for both.
/// </summary>
internal sealed record EngineLeftOutTasksResult(EngineOpenBlocksOutcome Outcome, IReadOnlyList<LeftOutBlock> Blocks)
{
    /// <summary>The stable code of a refusal; null when the read answered.</summary>
    public string? RefusalCode => Outcome switch
    {
        EngineOpenBlocksOutcome.Ok => null,
        EngineOpenBlocksOutcome.TooLarge => EngineOpenBlockCodes.TooLarge,
        _ => EngineOpenBlockCodes.Unavailable,
    };
}

/// <summary>
/// The Tasks people left out when recording earlier Actions of a right, for the rules engine's own decisions (spaarke-rules-engine-r1 task 408b-2): the evaluate job and
/// recalculation's evaluation list them in <see cref="EvaluationContext.LeftOut"/>, beside the open blocks and for exactly the same rights.
/// </summary>
/// <remarks>
/// <para><b>App-only, for decisions.</b> As <see cref="EngineOpenBlockReader"/>, and under the same guard (<c>EngineOpenBlockReaderGuardTests</c>): what it reads is never put in a
/// response.</para>
/// <para><b>Which choices.</b> The trusted choice rows of the rights' Actions (<see cref="RunRecorder.FindTaskChoicesAsync"/>). A row that is not trusted says nothing: its Tasks count
/// as not left out. Not used: the choice of the evaluated Action (that is <see cref="TaskChoices.Apply"/>'s), a choice stored at or after <c>createdBefore</c>, and a choice
/// whose Action is gone.</para>
/// <para><b>Which entries.</b> By the right the entry itself names. Not used: an entry marked as not counted, one of a block the evaluated Action created, and one of a rule version
/// that the release does not have or that has no later member (<see cref="LeftOutTasks.HasLaterTasks"/>): no later Task can need it.</para>
/// <para><b>A member</b> is filled as <see cref="OpenBlockGrouping"/> fills one of the docket: its key and its last due date, nothing else.</para>
/// <para><b>A read that cannot answer</b> is refused whole, never a partial list: a caller takes its refusing branch.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineOpenBlockReader"/> reads the engine's Tasks of a right. (2) Extension: a left-out Task has no
/// row there, its source is the run table, and the timeline's reader must not get it; the base dates are read by that reader's own method. (3) Cost of doing nothing: a later Action
/// calculates from a Task that was left out as if its date were not known, or says nothing about a block that is not open.</para>
/// </remarks>
internal sealed class EngineLeftOutTaskReader
{
    private readonly RunRecorder _runs;
    private readonly EngineOpenBlockReader _openBlocks;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<EngineLeftOutTaskReader> _logger;

    public EngineLeftOutTaskReader(RunRecorder runs, EngineOpenBlockReader openBlocks, IGenericEntityService entities, ILogger<EngineLeftOutTaskReader> logger)
    {
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _openBlocks = openBlocks ?? throw new ArgumentNullException(nameof(openBlocks));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The left-out Tasks of <paramref name="rightIds"/> that an evaluation of <paramref name="evaluatedActionId"/> can need (see the remarks). Reads app-only; writes nothing.
    /// Caller cancellation propagates; any other fault is <see cref="EngineOpenBlocksOutcome.Unavailable"/>.
    /// </summary>
    /// <param name="rightIds">The rights, distinct and not empty: those the open blocks are read for.</param>
    /// <param name="evaluatedActionId">The Action that is evaluated.</param>
    /// <param name="createdBefore">When given: the instant of the run that is evaluated again; a choice stored at or after it did not exist then.</param>
    /// <param name="rules">Every rule version of the release.</param>
    /// <param name="ct">The cancellation token.</param>
    public async Task<EngineLeftOutTasksResult> ReadAsync(
        IReadOnlyCollection<Guid> rightIds, Guid evaluatedActionId, Instant? createdBefore, IReadOnlyList<CompiledRule> rules, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        ArgumentNullException.ThrowIfNull(rules);
        var rights = rightIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (rights.Length == 0 || rights.Length != rightIds.Count)
            throw new ArgumentException("One or more distinct, non-empty right ids are required.", nameof(rightIds));

        try
        {
            if (await _runs.FindTaskChoicesAsync(rights, ct).ConfigureAwait(false) is not { } found)
            {
                _logger.LogWarning("[RULES-LEFTOUT] Action {ActionId}: more than {MaxRows} choices of the right(s) ({Code}); nothing returned.",
                    evaluatedActionId, RunRecorder.MaxTaskChoices, EngineOpenBlockCodes.TooLarge);
                return new EngineLeftOutTasksResult(EngineOpenBlocksOutcome.TooLarge, []);
            }

            var evaluated = evaluatedActionId.ToString("D", CultureInfo.InvariantCulture);
            var entries = found.Choices
                .Where(choice => choice.ActionId != evaluatedActionId && (createdBefore is not { } before || choice.ChosenAt < before))
                .SelectMany(choice => choice.Choice.Tasks.Select(task => (Choice: choice, Task: task)))
                .Where(e => !e.Task.NotCounted && rights.Contains(e.Task.RightId)
                            && !string.Equals(e.Task.BlockId, BlockKeys.BlockId(evaluated, e.Task.RuleKey, e.Task.RuleVersion), StringComparison.Ordinal))
                .GroupBy(e => (e.Task.BlockId, e.Task.RuleKey, e.Task.RuleVersion))
                .Where(block => HasLaterTasks(rules, block.Key.RuleKey, block.Key.RuleVersion))
                .SelectMany(block => block)
                .ToList();
            if (entries.Count == 0)
                return new EngineLeftOutTasksResult(EngineOpenBlocksOutcome.Ok, []);

            var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var excluded = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var actions = await _openBlocks.BaseDatesAsync(entries.Select(e => e.Choice.ActionId), rights, app, excluded, ct).ConfigureAwait(false);
            var blocks = entries
                .Where(e => actions.ContainsKey(e.Choice.ActionId))
                .GroupBy(e => (e.Task.BlockId, e.Task.RuleKey, e.Task.RuleVersion))
                .OrderBy(block => block.Key.BlockId, StringComparer.Ordinal)
                .ThenBy(block => block.Key.RuleKey, StringComparer.Ordinal)
                .ThenBy(block => block.Key.RuleVersion)
                .Select(block => new LeftOutBlock
                {
                    BlockId = block.Key.BlockId,
                    RuleKey = block.Key.RuleKey,
                    RuleVersion = block.Key.RuleVersion,
                    // The Action whose own Task was left out created the block; an Action that would only have added a Task to it did not.
                    BaseDate = block.Where(e => IsBlockOf(e.Choice.ActionId, e.Task)).Select(e => actions[e.Choice.ActionId]).FirstOrDefault(),
                    Members = block
                        .GroupBy(e => e.Task.MemberKey, StringComparer.Ordinal)
                        .OrderBy(member => member.Key, StringComparer.Ordinal)
                        // Two Actions can each have left out the same later Task: the last one's date counts.
                        .Select(member => new LeftOutMember { MemberKey = member.Key, DueDate = member.OrderBy(e => e.Choice.ChosenAt).ThenBy(e => e.Choice.ActionId).Last().Task.DueDate })
                        .ToList(),
                })
                .ToList();
            _logger.LogInformation("[RULES-LEFTOUT] Action {ActionId}: {Members} left-out Task(s) in {Blocks} block(s); {NotTrusted} choice(s) not trusted.",
                evaluatedActionId, blocks.Sum(b => b.Members.Count), blocks.Count, found.NotTrusted);
            return new EngineLeftOutTasksResult(EngineOpenBlocksOutcome.Ok, blocks);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-LEFTOUT] Action {ActionId}: the left-out Tasks could not be read ({ExceptionType}, {Code}); nothing returned.",
                evaluatedActionId, ex.GetType().Name, EngineOpenBlockCodes.Unavailable);
            return new EngineLeftOutTasksResult(EngineOpenBlocksOutcome.Unavailable, []);
        }
    }

    private static bool HasLaterTasks(IReadOnlyList<CompiledRule> rules, string ruleKey, int version) =>
        rules.FirstOrDefault(rule => rule.Document.Version == version && string.Equals(rule.Document.RuleKey, ruleKey, StringComparison.Ordinal)) is { } rule
        && LeftOutTasks.HasLaterTasks(rule.Document);

    private static bool IsBlockOf(Guid actionId, RunLeftOutTask task) =>
        string.Equals(task.BlockId, BlockKeys.BlockId(actionId.ToString("D", CultureInfo.InvariantCulture), task.RuleKey, task.RuleVersion), StringComparison.Ordinal);
}
