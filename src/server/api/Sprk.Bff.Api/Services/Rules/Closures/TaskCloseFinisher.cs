using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>One close whose completion Action is not submitted yet, as a source stored it.</summary>
/// <param name="Id">The source's own id of it, for its writes and the log.</param>
/// <param name="Close">The close: the Task, the outcome, the day, the person and the close id, from what was stored with it.</param>
/// <param name="SourceActionId">The source Action the Task had then.</param>
/// <param name="RightId">The right the Task was about then.</param>
/// <param name="Tries">How often it was tried before.</param>
internal sealed record UnfinishedClose(Guid Id, TaskCloseRecord Close, Guid SourceActionId, Guid RightId, int Tries);

/// <summary>What a source has to finish. <paramref name="LeftOut"/>: there is more, or something it cannot answer with.</summary>
internal sealed record UnfinishedCloses(IReadOnlyList<UnfinishedClose> Closes, bool LeftOut)
{
    /// <summary>Task 405as: a part could not be read, which the closes here do not need. They are worked on, and the run throws at its end as for a source that could not be read.</summary>
    internal bool PartNotRead { get; init; }
}

/// <summary>
/// Where <see cref="TaskCloseFinisher"/> gets closes to finish (spaarke-rules-engine-r1 task 408b-2). A source only says which closes there are and keeps the tries and the end of each; it never
/// records or submits anything. One without records of its own (task 405as) also decides which closed Tasks are such closes, and has to verify each of them for that.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>ICandidateStore</c>, whose work is a candidate and not a Task. (2) Extension: a close has no candidate; both only share the
/// pattern (a try counted by a conditional write before it is made). (3) Cost of doing nothing: the finisher is bound to one table layout, and closes kept in another way need a second job.
/// </remarks>
internal interface ITaskCloseSource
{
    /// <summary>A stable word for the log and the run's result.</summary>
    string Name { get; }

    /// <summary>
    /// The closes to finish that nobody wrote since <paramref name="before"/>, longest ago first, at most <paramref name="most"/>. Every one from a record or a Task the source has verified. A fault, and an answer
    /// that is not whole, are thrown: never "none".
    /// </summary>
    Task<UnfinishedCloses> ReadAsync(DateTimeOffset before, int most, CancellationToken ct);

    /// <summary>
    /// Counts one more try, by a write that applies only while the close still waits with <see cref="UnfinishedClose.Tries"/> tries. False: somebody else has it, or it does not wait any more. It also
    /// renews the time <see cref="ReadAsync"/> compares, so no other run gets it during the pause.
    /// </summary>
    Task<bool> ClaimTryAsync(UnfinishedClose close, CancellationToken ct);

    /// <summary>
    /// The completion Action <paramref name="actionId"/> is recorded: the close is not tried again. <paramref name="submitted"/>: this try submitted its evaluation. False: the Action was there and was
    /// not resumed, and only the source can say whether it was evaluated or a person has to look. A source whose record the recorder itself writes has nothing to do.
    /// </summary>
    Task FinishedAsync(UnfinishedClose close, Guid actionId, bool submitted, CancellationToken ct);

    /// <summary>Ends it for good with <paramref name="code"/>, on the administrators' list when <paramref name="listed"/>. Changes nothing when it does not wait any more; false then.</summary>
    Task<bool> StopAsync(UnfinishedClose close, string code, bool listed, CancellationToken ct);
}

/// <summary>What one run did, in counts. <paramref name="Failed"/>: tried without an end, the next run tries again.</summary>
internal sealed record TaskCloseFinishRun(int Met, int Finished, int Stopped, int Listed, int Failed, bool LeftOut);

/// <summary>
/// Finishes closes whose completion Action is not submitted yet (spaarke-rules-engine-r1 task 408b-2): the process ended, or a part was not available, between the close and the submit. The schedule
/// is <see cref="TaskCloseFinishJob"/>; where the work comes from is <see cref="ITaskCloseSource"/>; how one close is finished is <see cref="ClosureService.FinishCloseAsync"/> alone.
/// </summary>
/// <remarks>
/// <para><b>Limits.</b> The first try is made <see cref="Pause"/> after the close was stored, so not beside the request that closes, and there is that pause between two tries. At most
/// <see cref="MaxTries"/>, each counted by the source before it is made; then the close is on the list. A run takes at most <see cref="PerSource"/> closes of each source.</para>
/// <para><b>Faults.</b> A fault of one close is a try that failed. A source that cannot be read does not keep the others from being worked on, and the run throws at its end.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>CandidateResumer</c>. (2) Extension: it finishes confirmations of candidates through their recorder and tells people;
/// a close has neither, and one class with both would serve two flags. (3) Cost of doing nothing: a source of closes would have nothing that finishes their last step on a schedule.</para>
/// </remarks>
internal sealed class TaskCloseFinisher
{
    /// <summary>The most tries for one close.</summary>
    internal const int MaxTries = 5;

    /// <summary>The most closes of one source in one run.</summary>
    internal const int PerSource = 50;

    /// <summary>How long nobody may have written a close before it is tried.</summary>
    internal static readonly TimeSpan Pause = TimeSpan.FromMinutes(5);

    private readonly IReadOnlyList<ITaskCloseSource> _sources;
    private readonly ClosureService _closures;
    private readonly TimeProvider _time;
    private readonly ILogger<TaskCloseFinisher> _logger;

    public TaskCloseFinisher(IEnumerable<ITaskCloseSource> sources, ClosureService closures, TimeProvider time, ILogger<TaskCloseFinisher> logger)
    {
        _sources = [.. sources ?? throw new ArgumentNullException(nameof(sources))];
        _closures = closures ?? throw new ArgumentNullException(nameof(closures));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>One run. Throws when a source could not be read whole, after everything else was worked on.</summary>
    internal async Task<TaskCloseFinishRun> RunAsync(string correlationId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        var run = new TaskCloseFinishRun(0, 0, 0, 0, 0, false);
        var unread = new List<string>();
        foreach (var source in _sources)
        {
            UnfinishedCloses work;
            try
            {
                work = await source.ReadAsync(_time.GetUtcNow() - Pause, PerSource, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError("[RULES-CLOSE] finish run: the closes of {Source} could not be read ({ExceptionType}).", source.Name, ex.GetType().Name);
                unread.Add(source.Name);
                continue;
            }

            run = run with { LeftOut = run.LeftOut || work.LeftOut };
            if (work.PartNotRead)
                unread.Add(source.Name);
            foreach (var close in work.Closes.Take(PerSource))
                run = await TryAsync(source, close, run, correlationId, ct).ConfigureAwait(false);
        }

        _logger.LogInformation("[RULES-CLOSE] finish run: {Met} met, {Finished} finished, {Stopped} stopped ({Listed} for an administrator), {Failed} to try again, more or unusable: {LeftOut}, sources not read: {Unread}.",
            run.Met, run.Finished, run.Stopped, run.Listed, run.Failed, run.LeftOut, unread.Count);
        return unread.Count == 0 ? run : throw new InvalidOperationException($"The closes of {string.Join(", ", unread)} could not be read whole.");
    }

    private async Task<TaskCloseFinishRun> TryAsync(ITaskCloseSource source, UnfinishedClose close, TaskCloseFinishRun run, string correlationId, CancellationToken ct)
    {
        run = run with { Met = run.Met + 1 };
        try
        {
            if (close.Tries >= MaxTries)
                return await StopAsync(CloseFinishCodes.TriesSpent, listed: true).ConfigureAwait(false);
            if (!await source.ClaimTryAsync(close, ct).ConfigureAwait(false))
                return run;

            var result = await _closures.FinishCloseAsync(close.Close, close.SourceActionId, close.RightId, correlationId, ct).ConfigureAwait(false);
            switch (result.State)
            {
                case CloseFinishState.Finished:
                    await source.FinishedAsync(close, result.ActionId!.Value, result.Submitted, ct).ConfigureAwait(false);
                    return run with { Finished = run.Finished + 1 };
                case CloseFinishState.Stopped:
                    return await StopAsync(result.Code!, result.Listed).ConfigureAwait(false);
                default:
                    _logger.LogWarning("[RULES-CLOSE] {Source} {Id}, Task {TaskId}: try {Try} of {MaxTries} did not finish its close ({Code}).",
                        source.Name, close.Id, close.Close.TaskId, close.Tries + 1, MaxTries, result.Code);
                    return run with { Failed = run.Failed + 1 };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CLOSE] {Source} {Id}, Task {TaskId}: a try to finish its close faulted ({ExceptionType}).", source.Name, close.Id, close.Close.TaskId, ex.GetType().Name);
            return run with { Failed = run.Failed + 1 };
        }

        async Task<TaskCloseFinishRun> StopAsync(string code, bool listed)
        {
            if (!await source.StopAsync(close, code, listed, ct).ConfigureAwait(false))
                return run;
            _logger.Log(listed ? LogLevel.Error : LogLevel.Information,
                "[RULES-CLOSE] {Source} {Id}, Task {TaskId} of right {RightId}: its close is not finished and not tried again ({Code}); for an administrator: {Listed}.",
                source.Name, close.Id, close.Close.TaskId, close.RightId, code, listed);
            return run with { Stopped = run.Stopped + 1, Listed = run.Listed + (listed ? 1 : 0) };
        }
    }
}
