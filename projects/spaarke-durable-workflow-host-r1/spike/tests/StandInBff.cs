using System.Collections.Concurrent;

namespace Spaarke.DurableHost.Trial.Tests;

/// <summary>What the stand-in sends back for a step, and when. A null signal is an answer that never comes.</summary>
public sealed record Reply(int DelayMs, Signal? Signal);

/// <summary>
/// Stands in for the BFF: takes step messages, "does" each step once (a repeat of a stored step answers from the store, as the contract
/// asks), and delivers each answer until the host accepts it, as a queue would.
/// </summary>
public sealed class StandInBff(Func<StepMessage, IEnumerable<Reply>> work) : IBffQueue
{
    private readonly ConcurrentDictionary<string, bool> _seen = new();
    private int _open;
    private int _maxOpen;

    public Func<Guid, Signal, Task<bool>> Deliver { get; set; } = (_, _) => Task.FromResult(true);
    public Action<StepMessage>? BeforeAccept { get; set; }
    public ConcurrentQueue<StepMessage> Steps { get; } = new();
    public ConcurrentQueue<RunNotice> Notices { get; } = new();
    public ConcurrentQueue<Signal> Delivered { get; } = new();
    public int Repeats;
    public int Refused;
    public int MaxOpen => Volatile.Read(ref _maxOpen);

    public Task SendStepAsync(StepMessage m)
    {
        BeforeAccept?.Invoke(m);
        if (!_seen.TryAdd(m.MessageId, true))
        {
            Interlocked.Increment(ref Repeats);   // the queue's duplicate detection
            return Task.CompletedTask;
        }

        Steps.Enqueue(m);
        var now = Interlocked.Increment(ref _open);
        for (var max = _maxOpen; now > max && Interlocked.CompareExchange(ref _maxOpen, now, max) != max; max = _maxOpen) { }
        _ = Task.Run(async () =>
        {
            var first = true;
            foreach (var reply in work(m))
            {
                await Task.Delay(reply.DelayMs);
                if (first)
                {
                    Interlocked.Decrement(ref _open);
                    first = false;
                }

                if (reply.Signal is { } s)
                {
                    await DeliverAsync(m.RunId, s);
                }
            }
        });
        return Task.CompletedTask;
    }

    public Task SendNoticeAsync(RunNotice notice)
    {
        Notices.Enqueue(notice);
        return Task.CompletedTask;
    }

    public async Task DeliverAsync(Guid run, Signal s)
    {
        for (var i = 0; i < 300; i++)
        {
            try
            {
                if (!await Deliver(run, s))
                {
                    Interlocked.Increment(ref Refused);
                }

                Delivered.Enqueue(s);
                return;
            }
            catch (Exception)
            {
                await Task.Delay(200);   // the host is down: the queue delivers again
            }
        }
    }

    public static Signal Ended(StepMessage m, OutcomeKind outcome = OutcomeKind.Completed, string? code = null) =>
        new(SignalKind.StepEnded, m.Step, m.Branch, m.Attempt, outcome, code);
}
