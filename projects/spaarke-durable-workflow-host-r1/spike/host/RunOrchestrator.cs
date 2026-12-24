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
        /// <summary>When a message the queue refused is sent again (same attempt, same message id). The unit keeps its place under the cap.</summary>
        public DateTime? SendAgainAt { get; set; }
        public int SendsFailed { get; set; }
        public string? WaitingOn { get; set; }
        public (OutcomeKind Kind, string? Code, IReadOnlyList<string>? Branches)? End { get; set; }
        public DateTime? Due => SendAgainAt ?? RunAgainAt ?? Deadline;
    }

    private sealed class Run(TaskOrchestrationContext context, StartRun input)
    {
        private readonly List<Unit> _active = [];
        private readonly Dictionary<Task<string?>, Unit> _sends = [];
        /// <summary>The last end of each wait, kept: it can arrive before the step says it waits, or while the run is held.</summary>
        private readonly Dictionary<(string? Step, string? Branch, string? ExternalId), Signal> _waitEnds = [];
        private readonly List<NotCompleted> _notCompleted = [];
        private static readonly TimeSpan LateTimer = TimeSpan.FromSeconds(5);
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

                    // Input order, not arrival order: the join and the run record read the same however the branches finished. Counted before
                    // the cancel check: a cancelled run also reports what it had done. A branch still open or never started is in neither count.
                    forJoin = units.Where(u => u.End is { } end && end.Kind != OutcomeKind.Completed)
                        .Select(u => new NotCompleted(u.Branch!, u.End!.Value.Code ?? "unknown")).ToArray();
                    _notCompleted.AddRange(forJoin);
                    _branchesCompleted += units.Count(u => u.End is { Kind: OutcomeKind.Completed });
                    if (_cancelled)
                    {
                        return await EndAsync(RunStatus.Cancelled, step.Name, null);
                    }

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
                        if (++sent.SendsFailed >= input.MaxSends)
                        {
                            End(sent, OutcomeKind.Held, failure);
                        }
                        else
                        {
                            // 1, 2, 4 ... 256, then every 300 seconds: the default 20 sends outlast an hour's queue outage.
                            sent.SendAgainAt = context.CurrentUtcDateTime.AddSeconds(Math.Min(300, Math.Pow(2, sent.SendsFailed - 1)));
                        }
                    }
                }
                else if (ReferenceEquals(any, _timer))
                {
                    _timer = null;
                    if (context.CurrentUtcDateTime - _timerDue > LateTimer)
                    {
                        // The host was down when the timer came due, so answers may be queued behind it. Give them one more time-out.
                        foreach (var unit in _active.Where(u => u.Deadline <= context.CurrentUtcDateTime))
                        {
                            unit.Deadline = context.CurrentUtcDateTime.AddSeconds(input.StepTimeoutSeconds);
                        }
                    }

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
            unit.SendAgainAt = null;
            unit.Deadline = context.CurrentUtcDateTime.AddSeconds(input.StepTimeoutSeconds);
            var message = new StepMessage(input.RunId, input.Workflow, unit.Step, unit.Branch, unit.Attempt, forJoin);
            _sends.Add(context.CallActivityAsync<string?>(nameof(SendStepActivity), message), unit);
        }

        private void Expire(Unit unit, IReadOnlyList<NotCompleted>? forJoin)
        {
            if (unit.SendAgainAt is not null)
            {
                Send(unit, forJoin);
                return;
            }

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
                _waitEnds[(s.Step, s.Branch, s.ExternalId)] = s;
                if (_active.FirstOrDefault(u => u.WaitingOn is not null && u.Step == s.Step && u.Branch == s.Branch) is { } waiting)
                {
                    TryEndWait(waiting);
                }

                return;
            }

            // A second copy, a late result or a result for another step finds no running unit and is dropped. An earlier attempt's success is
            // accepted (the work is done); its hold, or its request to wait, says nothing about the current attempt.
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
                case OutcomeKind.Held when s.Attempt != unit.Attempt:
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
                    TryEndWait(unit);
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

        private void TryEndWait(Unit unit)
        {
            if (!_waitEnds.TryGetValue((unit.Step, unit.Branch, unit.WaitingOn), out var s))
            {
                return;
            }

            if (s.Outcome is OutcomeKind.Completed or OutcomeKind.Declined)
            {
                End(unit, s.Outcome, s.Code);
            }
            else if (s.Attempt == unit.Attempt)
            {
                End(unit, OutcomeKind.Held, s.Code ?? "unknown");
            }
        }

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
                var signal = await TakeSignalAsync();
                switch (signal.Kind)
                {
                    case SignalKind.Redrive: return true;
                    case SignalKind.Cancel: return false;
                    case SignalKind.WaitEnded: Apply(signal); break;   // kept: the re-driven step may wait on the same job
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
            nameof(SendNoticeActivity), notice, TaskOptions.FromRetryPolicy(new RetryPolicy(300, TimeSpan.FromSeconds(1), 2, TimeSpan.FromMinutes(5))));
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
