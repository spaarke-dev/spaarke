using Microsoft.DurableTask;

namespace Spaarke.DurableHost.Trial;

/// <summary>
/// Runs any workflow: steps in order, one step once per branch with a cap, a join, waits, cancel. It holds the order only; the BFF does
/// every step. All input arrives as one event stream (<see cref="Event"/>), so nothing depends on which of two events is seen first.
/// </summary>
public sealed class RunOrchestrator : TaskOrchestrator<StartRun, RunNotice>
{
    public const string Event = "signal";

    public static string InstanceId(Guid runId) => $"run-{runId:N}";

    public override Task<RunNotice> RunAsync(TaskOrchestrationContext context, StartRun input) => new Run(context, input).ExecuteAsync();

    private sealed class Unit
    {
        public required string Step { get; init; }
        public string? Branch { get; init; }
        public int Attempt { get; set; } = 1;
        public int TimeoutsUsed { get; set; }
        /// <summary>When the host stops waiting for the BFF. Null while the unit waits on a job or a person (waits have no limit here).</summary>
        public DateTime? Deadline { get; set; }
        /// <summary>When a unit that answered WaitUntil runs again.</summary>
        public DateTime? RunAgainAt { get; set; }
        public string? WaitingOn { get; set; }
        public (OutcomeKind Kind, string? Code, IReadOnlyList<string>? Branches)? End { get; set; }
        public DateTime? Due => RunAgainAt ?? Deadline;
    }

    private sealed class Run(TaskOrchestrationContext context, StartRun input)
    {
        private readonly List<Unit> _active = [];
        private readonly Dictionary<Task<string?>, Unit> _sends = [];
        private readonly HashSet<string> _endedWaits = new(StringComparer.Ordinal);   // a wait's end can arrive before the step says it waits
        private readonly Dictionary<string, Signal> _earlyEnds = new(StringComparer.Ordinal);
        private readonly List<NotCompleted> _notCompleted = [];
        private Task<Signal>? _signal;
        private Task? _timer;
        private CancellationTokenSource? _timerCancel;
        private DateTime _timerDue;
        private bool _cancelled;
        private int _branchesCompleted;

        public async Task<RunNotice> ExecuteAsync()
        {
            IReadOnlyList<string>? branches = null;
            IReadOnlyList<NotCompleted>? forJoin = null;
            foreach (var step in input.Steps)
            {
                if (step.PerBranch)
                {
                    if (branches is null)
                    {
                        return await EndAsync(RunStatus.Held, step.Name, "no_fan_out_before_branch_step");
                    }

                    var units = branches.Select(b => new Unit { Step = step.Name, Branch = b }).ToList();
                    await RunUnitsAsync(units, input.MaxParallel, null);
                    if (_cancelled)
                    {
                        return await EndAsync(RunStatus.Cancelled, step.Name, null);
                    }

                    // Input order, not arrival order: the join and the run record read the same however the branches finished.
                    _notCompleted.AddRange(units.Where(u => u.End!.Value.Kind != OutcomeKind.Completed)
                        .Select(u => new NotCompleted(u.Branch!, u.End!.Value.Code ?? "unknown")));
                    _branchesCompleted += units.Count(u => u.End!.Value.Kind == OutcomeKind.Completed);
                    forJoin = _notCompleted.ToArray();
                    branches = null;
                    continue;
                }

                if (branches is not null)
                {
                    return await EndAsync(RunStatus.Held, step.Name, "fan_out_without_branch_step");
                }

                var unit = new Unit { Step = step.Name };
                while (true)
                {
                    await RunUnitsAsync([unit], 1, forJoin);
                    if (_cancelled)
                    {
                        return await EndAsync(RunStatus.Cancelled, step.Name, null);
                    }

                    var (kind, code, fanOut) = unit.End!.Value;
                    if (kind == OutcomeKind.Declined)
                    {
                        return await EndAsync(RunStatus.Declined, step.Name, code);
                    }

                    if (kind != OutcomeKind.Held)
                    {
                        branches = fanOut;
                        break;
                    }

                    await NoticeAsync(new RunNotice(input.RunId, RunStatus.Held, step.Name, code, _branchesCompleted, _notCompleted));
                    if (!await WaitForRedriveAsync())
                    {
                        return await EndAsync(RunStatus.Cancelled, step.Name, null);
                    }

                    unit = new Unit { Step = step.Name, Attempt = unit.Attempt + 1 };
                }

                forJoin = null;
            }

            return await EndAsync(branches is null ? RunStatus.Completed : RunStatus.Held, null, branches is null ? null : "fan_out_without_branch_step");
        }

        private async Task RunUnitsAsync(IReadOnlyList<Unit> units, int cap, IReadOnlyList<NotCompleted>? forJoin)
        {
            _active.Clear();
            _sends.Clear();
            var next = 0;
            while (!_cancelled && (next < units.Count || _active.Count > 0))
            {
                while (next < units.Count && _active.Count < cap)
                {
                    var unit = units[next++];
                    _active.Add(unit);
                    Send(unit, forJoin);
                }

                var any = await NextAsync();
                if (any is Task<string?> send && _sends.Remove(send, out var sent))
                {
                    if (await send is { } failure && sent.End is null)
                    {
                        End(sent, OutcomeKind.Held, failure);
                    }
                }
                else if (ReferenceEquals(any, _timer))
                {
                    _timer = null;
                    foreach (var unit in _active.Where(u => u.Due <= context.CurrentUtcDateTime).ToList())
                    {
                        Expire(unit, forJoin);
                    }
                }
                else
                {
                    Apply(await TakeSignalAsync());
                }
            }

            StopTimer();
        }

        private async Task<Task> NextAsync()
        {
            _signal ??= context.WaitForExternalEvent<Signal>(Event);
            var due = _active.Select(u => u.Due).Min();
            if (due is { } at && (_timer is null || at < _timerDue))
            {
                // One timer for the earliest due unit, not one per unit: a timer is a charged action.
                StopTimer();
                _timerCancel = new CancellationTokenSource();
                _timerDue = at;
                _timer = context.CreateTimer(at, _timerCancel.Token);
            }

            var tasks = new List<Task> { _signal };
            tasks.AddRange(_sends.Keys);
            if (_timer is not null)
            {
                tasks.Add(_timer);
            }

            return await Task.WhenAny(tasks);
        }

        private void StopTimer()
        {
            _timerCancel?.Cancel();
            _timer = null;
        }

        private async Task<Signal> TakeSignalAsync()
        {
            var signal = await _signal!;
            _signal = null;
            return signal;
        }

        private void Send(Unit unit, IReadOnlyList<NotCompleted>? forJoin)
        {
            unit.RunAgainAt = null;
            unit.Deadline = context.CurrentUtcDateTime.AddSeconds(input.StepTimeoutSeconds);
            var message = new StepMessage(input.RunId, input.Workflow, unit.Step, unit.Branch, unit.Attempt, forJoin);
            _sends.Add(context.CallActivityAsync<string?>(nameof(SendStepActivity), message), unit);
        }

        private void Expire(Unit unit, IReadOnlyList<NotCompleted>? forJoin)
        {
            var isTimeout = unit.RunAgainAt is null;
            if (isTimeout && ++unit.TimeoutsUsed >= input.MaxAttempts)
            {
                End(unit, OutcomeKind.Held, "timed_out");
                return;
            }

            unit.Attempt++;
            Send(unit, forJoin);
        }

        private void Apply(Signal s)
        {
            if (s.Kind == SignalKind.Cancel)
            {
                _cancelled = true;
                return;
            }

            if (s.Kind == SignalKind.WaitEnded)
            {
                if (s.ExternalId is null || !_endedWaits.Add(s.ExternalId))
                {
                    return;
                }

                if (_active.FirstOrDefault(u => u.WaitingOn == s.ExternalId) is { } waiting)
                {
                    EndWait(waiting, s);
                }
                else
                {
                    _earlyEnds[s.ExternalId] = s;
                }

                return;
            }

            // A second copy, a late result or a result for another step finds no running unit and is dropped. A final answer from an earlier
            // attempt is accepted (the work is done); an earlier attempt's request to wait is not.
            var unit = _active.FirstOrDefault(u => u.Step == s.Step && u.Branch == s.Branch);
            if (s.Kind != SignalKind.StepEnded || unit is null || unit.WaitingOn is not null || unit.RunAgainAt is not null)
            {
                return;
            }

            switch (s.Outcome)
            {
                case OutcomeKind.Completed:
                    End(unit, OutcomeKind.Completed, null);
                    break;
                case OutcomeKind.Held:
                    End(unit, OutcomeKind.Held, s.Code ?? "unknown");
                    break;
                case OutcomeKind.FanOut when unit.Branch is null && s.Branches is not null:
                    End(unit, OutcomeKind.FanOut, null, s.Branches);
                    break;
                case OutcomeKind.Waiting when s.Attempt != unit.Attempt:
                case OutcomeKind.WaitUntil when s.Attempt != unit.Attempt:
                    break;
                case OutcomeKind.Waiting when s.ExternalId is not null:
                    unit.WaitingOn = s.ExternalId;
                    unit.Deadline = null;
                    if (_earlyEnds.Remove(s.ExternalId, out var early))
                    {
                        EndWait(unit, early);
                    }

                    break;
                case OutcomeKind.WaitUntil when s.Until is { } until:
                    unit.Deadline = null;
                    unit.RunAgainAt = until.UtcDateTime;
                    break;
                default:
                    End(unit, OutcomeKind.Held, "invalid_outcome");
                    break;
            }
        }

        private void EndWait(Unit unit, Signal s) =>
            End(unit, s.Outcome is OutcomeKind.Completed or OutcomeKind.Declined ? s.Outcome : OutcomeKind.Held, s.Outcome == OutcomeKind.Completed ? null : s.Code ?? "unknown");

        private void End(Unit unit, OutcomeKind kind, string? code, IReadOnlyList<string>? branches = null)
        {
            unit.End = (kind, code, branches);
            _active.Remove(unit);
        }

        private async Task<bool> WaitForRedriveAsync()
        {
            while (true)
            {
                _signal ??= context.WaitForExternalEvent<Signal>(Event);
                switch ((await TakeSignalAsync()).Kind)
                {
                    case SignalKind.Redrive: return true;
                    case SignalKind.Cancel: return false;
                }
            }
        }

        private async Task<RunNotice> EndAsync(RunStatus status, string? step, string? code)
        {
            var notice = new RunNotice(input.RunId, status, step, code, _branchesCompleted, _notCompleted);
            await NoticeAsync(notice);
            return notice;
        }

        private Task NoticeAsync(RunNotice notice) => context.CallActivityAsync(
            nameof(SendNoticeActivity), notice, TaskOptions.FromRetryPolicy(new RetryPolicy(10, TimeSpan.FromSeconds(1), 2, TimeSpan.FromMinutes(5))));
    }
}

/// <summary>Puts one step on the BFF queue. Answers null, or a code: an exception's text would be stored in the run's history.</summary>
public sealed class SendStepActivity(IBffQueue queue, ILogger<SendStepActivity> logger) : TaskActivity<StepMessage, string?>
{
    public override async Task<string?> RunAsync(TaskActivityContext context, StepMessage input)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await queue.SendStepAsync(input);
                logger.LogInformation("Sent {MessageId}", input.MessageId);
                return null;
            }
            catch (Exception e)
            {
                logger.LogWarning("Send {MessageId} failed, try {Try}: {ErrorType}", input.MessageId, attempt, e.GetType().Name);
                if (attempt == 3)
                {
                    return "send_failed";
                }

                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt));
            }
        }
    }
}

/// <summary>Tells the BFF how the run stands. Retried by the orchestrator, with a code in place of the exception's text.</summary>
public sealed class SendNoticeActivity(IBffQueue queue, ILogger<SendNoticeActivity> logger) : TaskActivity<RunNotice, object?>
{
    public override async Task<object?> RunAsync(TaskActivityContext context, RunNotice input)
    {
        try
        {
            await queue.SendNoticeAsync(input);
            return null;
        }
        catch (Exception e)
        {
            logger.LogWarning("Notice for {RunId} failed: {ErrorType}", input.RunId, e.GetType().Name);
            throw new InvalidOperationException("notice_failed");
        }
    }
}
