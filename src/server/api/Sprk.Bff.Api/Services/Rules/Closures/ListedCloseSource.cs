using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>
/// The closes at which a person left out Tasks and whose completion Action is not submitted yet (task 408b-2), from their records (<see cref="RunCloseChoice"/>). That the Action was submitted is
/// written by <see cref="CompletionActionEnqueuer"/>, right after the submit.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RunRecorder"/>, which reads and writes the records. (2) Extension: it belongs to the evaluation and knows no Task
/// close; this only translates. (3) Cost of doing nothing: <see cref="TaskCloseFinisher"/> has no work.
/// </remarks>
internal sealed class ListedCloseSource : ITaskCloseSource
{
    private readonly RunRecorder _runs;

    public ListedCloseSource(RunRecorder runs) => _runs = runs ?? throw new ArgumentNullException(nameof(runs));

    /// <inheritdoc />
    public string Name => "listed-close";

    /// <inheritdoc />
    public async Task<UnfinishedCloses> ReadAsync(DateTimeOffset before, int most, CancellationToken ct)
    {
        var page = await _runs.CloseChoicesToFinishAsync(before, most, ct).ConfigureAwait(false);
        return new UnfinishedCloses(
            [.. page.Closes.Where(IsWaiting).Select(c => new UnfinishedClose(c.Choice.CloseId, CompletionActionEnqueuer.CloseOf(c), c.Choice.SourceActionId, c.RightId, c.Choice.Tries))], page.LeftOut);
    }

    /// <inheritdoc />
    public async Task<bool> ClaimTryAsync(UnfinishedClose close, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(close);
        return await WaitingAsync(close.Id, ct).ConfigureAwait(false) is { } waiting && waiting.Choice.Tries == close.Tries
               && await _runs.WriteCloseChoiceAsync(waiting, choice => choice with { Tries = choice.Tries + 1 }, ct).ConfigureAwait(false) is not null;
    }

    /// <inheritdoc />
    public Task FinishedAsync(UnfinishedClose close, Guid actionId, bool submitted, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public async Task<bool> StopAsync(UnfinishedClose close, string code, bool listed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(close);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return await WaitingAsync(close.Id, ct).ConfigureAwait(false) is { } waiting
               && await _runs.WriteCloseChoiceAsync(waiting, choice => choice with { Ended = code, Listed = listed }, ct).ConfigureAwait(false) is not null;
    }

    private async Task<StoredCloseChoice?> WaitingAsync(Guid closeId, CancellationToken ct)
    {
        var answer = await _runs.ReadCloseChoiceAsync(closeId, ct).ConfigureAwait(false);
        return answer.Outcome == TaskChoiceReadOutcome.Unavailable
            ? throw new InvalidOperationException("The record of the close could not be read.")
            : answer.Found is { } found && IsWaiting(found) ? found : null;
    }

    private static bool IsWaiting(StoredCloseChoice close) => close is { IsClosed: true, Choice: { Started: false, Ended: null } };
}
