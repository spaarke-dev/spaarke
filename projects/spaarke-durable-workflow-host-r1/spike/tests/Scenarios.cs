using System.Diagnostics;
using System.Text.Json;
using DurableTask.Core.History;
using Microsoft.DurableTask.Client;
using Xunit;
using Xunit.Abstractions;
using static Spaarke.DurableHost.Trial.Tests.StandInBff;

namespace Spaarke.DurableHost.Trial.Tests;

[Trait("Backend", "InProcess")]
public sealed class InProcessScenarios(ITestOutputHelper output) : Scenarios(output)
{
    /// <summary>The preview in-process engine answers every history request with an empty list (0.2.3-preview.1): those checks need the emulator.</summary>
    protected override bool KeepsHistory => false;
    protected override Task<RunningHost> StartHostAsync(StandInBff bff) => Backends.InProcessAsync(bff);
}

[Trait("Backend", "Emulator"), Collection("emulator")]
public sealed class EmulatorScenarios(ITestOutputHelper output) : Scenarios(output)
{
    protected override bool KeepsHistory => true;
    protected override Task<RunningHost> StartHostAsync(StandInBff bff) => Backends.EmulatorAsync(bff);
}

/// <summary>The Step A checks of notes/spike-plan.md §4. Every scenario runs on both backends.</summary>
public abstract class Scenarios(ITestOutputHelper output)
{
    private const string Secret = "Acme Corp NDA, clause 7";   // stands for a document's name or text

    protected abstract bool KeepsHistory { get; }
    protected abstract Task<RunningHost> StartHostAsync(StandInBff bff);

    internal static StartRun BulkReview(int cap, int timeoutSeconds = 60, int attempts = 1) => new(
        Guid.NewGuid(), "bulk-document-review", [new("select"), new("review", PerBranch: true), new("join")], cap, timeoutSeconds, attempts);

    internal static string[] Docs(int n) => Enumerable.Range(1, n).Select(i => Doc(i)).ToArray();

    internal static string Doc(int i) => $"{i:00000000}-0000-4000-8000-000000000000";

    /// <summary>select answers with the documents, join completes; <paramref name="review"/> decides each document.</summary>
    internal static Func<StepMessage, IEnumerable<Reply>> Bulk(int n, Func<StepMessage, IEnumerable<Reply>> review) => m => m.Step switch
    {
        "select" => [new(0, Ended(m, OutcomeKind.FanOut) with { Branches = Docs(n) })],
        "review" => review(m),
        _ => [new(0, Ended(m))],
    };

    private static async Task<RunNotice> EndOfAsync(RunningHost host, StartRun run)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var done = await host.Client.WaitForInstanceCompletionAsync(RunOrchestrator.InstanceId(run.RunId), true, limit.Token);
        Assert.Equal(OrchestrationRuntimeStatus.Completed, done.RuntimeStatus);
        return done.ReadOutputAs<RunNotice>()!;
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 600 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition(), "The expected state was not reached in 30 seconds");
    }

    /// <summary>The scheduler's charged actions, counted from the history by Microsoft's definition (metrics page, "Action metrics").</summary>
    private async Task<int> ActionsAsync(RunningHost host, StartRun run, string label)
    {
        var history = await host.Client.GetOrchestrationHistoryAsync(RunOrchestrator.InstanceId(run.RunId));
        int Of(params EventType[] types) => history.Count(e => types.Contains(e.EventType));
        var orchestration = Of(EventType.ExecutionStarted, EventType.EventRaised, EventType.TaskCompleted, EventType.TaskFailed, EventType.TimerFired);
        var activities = Of(EventType.TaskScheduled);
        var timers = Of(EventType.TimerCreated);
        output.WriteLine($"ACTIONS {label}: total {orchestration + activities + timers} (orchestration {orchestration}, activity {activities}, timer {timers})");
        return orchestration + activities + timers;
    }

    [Theory]
    [InlineData(1, 40)]
    [InlineData(5, 300)]
    [InlineData(20, 300)]
    public async Task All_branches_end_before_one_join_and_the_cap_holds(int cap, int documents)
    {
        var bff = new StandInBff(Bulk(documents, m => [new(50, Ended(m))]));
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap);
        var clock = Stopwatch.StartNew();
        Assert.True(await host.Ingress.StartAsync(run));
        Assert.True(await host.Ingress.StartAsync(run));   // a repeated start message is the same run

        var end = await EndOfAsync(host, run);

        output.WriteLine($"TIME {GetType().Name} cap {cap}, {documents} documents: {clock.ElapsedMilliseconds} ms; most open {bff.MaxOpen}");
        Assert.Equal(RunStatus.Completed, end.Status);
        Assert.Equal(documents, end.BranchesCompleted);
        Assert.Empty(end.NotCompleted);
        var sent = bff.Steps.ToArray();
        Assert.Equal(Docs(documents), sent.Where(s => s.Step == "review").Select(s => s.Branch).Order());
        Assert.Equal("join", sent[^1].Step);
        Assert.Single(sent, s => s.Step == "join");
        Assert.Single(bff.Notices);
        Assert.Equal(cap, bff.MaxOpen);   // reached, so the check could have failed, and never passed
        var actions = await ActionsAsync(host, run, $"{GetType().Name} cap {cap}, {documents} documents");
        Assert.InRange(actions, KeepsHistory ? 3 * documents : 0, KeepsHistory ? 3 * documents + 30 : 0);
    }

    [Fact]
    public async Task Repeated_and_missing_answers_and_failures_are_each_counted_once_and_named()
    {
        // 010 answers twice, 020 never, 030 fails, 040 answers after its time-out, 050's failure repeats, 060's queue never accepts it.
        // The join takes 1.5 seconds, so that 040's late answer comes while the run is open.
        var bff = new StandInBff(m => m.Step == "join" ? [new(1500, Ended(m))] : Bulk(100, m => m.Branch switch
        {
            _ when m.Branch == Doc(10) => [new(5, Ended(m)), new(5, Ended(m)), new(300, Ended(m, OutcomeKind.Held, "second_answer"))],
            _ when m.Branch == Doc(20) => [new(5, null)],
            _ when m.Branch == Doc(30) => [new(5, Ended(m, OutcomeKind.Held, "unreadable"))],
            _ when m.Branch == Doc(40) => [new(3500, Ended(m))],
            _ when m.Branch == Doc(50) => [new(5, Ended(m, OutcomeKind.Held, "too_large")), new(5, Ended(m, OutcomeKind.Held, "too_large"))],
            _ => [new(5, Ended(m))],
        })(m))
        {
            BeforeAccept = m => { if (m.Branch == Doc(60)) { throw new InvalidOperationException(Secret); } },
        };
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 10, timeoutSeconds: 3) with { MaxSends = 2 };
        await host.Ingress.StartAsync(run);

        var end = await EndOfAsync(host, run);

        NotCompleted[] expected =
            [new(Doc(20), "timed_out"), new(Doc(30), "unreadable"), new(Doc(40), "timed_out"), new(Doc(50), "too_large"), new(Doc(60), "send_failed")];
        Assert.Equal(RunStatus.Completed, end.Status);
        Assert.Equal(95, end.BranchesCompleted);
        Assert.Equal(expected, end.NotCompleted);
        Assert.Equal(expected, bff.Steps.Single(s => s.Step == "join").NotCompleted);
        Assert.Contains(bff.Delivered, s => s.Branch == Doc(40));   // the late answer did arrive before the run ended
    }

    [Fact]
    public async Task A_lost_answer_is_asked_for_again_when_the_run_allows_a_second_attempt()
    {
        var bff = new StandInBff(Bulk(10, m => [new(5, m.Branch == Doc(5) && m.Attempt == 1 ? null : Ended(m))]));
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 5, timeoutSeconds: 2, attempts: 2);
        await host.Ingress.StartAsync(run);

        var end = await EndOfAsync(host, run);

        Assert.Equal(10, end.BranchesCompleted);
        Assert.Equal([1, 2], bff.Steps.Where(s => s.Branch == Doc(5)).Select(s => s.Attempt));
    }

    [Fact]
    public async Task Cancel_starts_nothing_more_and_drops_late_answers()
    {
        var bff = new StandInBff(Bulk(300, m => [new(400, Ended(m))]));
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 10);
        await host.Ingress.StartAsync(run);
        await UntilAsync(() => bff.Steps.Count(s => s.Step == "review") >= 30);
        var sentAtCancel = bff.Steps.Count;
        await host.Ingress.SignalAsync(run.RunId, new Signal(SignalKind.Cancel, Code: Secret));   // free text is removed, the cancel is not

        var end = await EndOfAsync(host, run);
        var sentAtEnd = bff.Steps.Count;
        await UntilAsync(() => bff.Delivered.Count >= sentAtEnd);   // the answers of the steps in flight arrive after the end

        Assert.Equal(RunStatus.Cancelled, end.Status);
        Assert.Equal(sentAtEnd, bff.Steps.Count);
        Assert.InRange(sentAtEnd, sentAtCancel, sentAtCancel + 10);   // at most the refill already on its way
        Assert.DoesNotContain(bff.Steps, s => s.Step == "join");
        Assert.Single(bff.Notices);
        Assert.InRange(end.BranchesCompleted, 20, sentAtEnd);   // a cancelled run reports what it had done
        Assert.Empty(end.NotCompleted);
        Assert.Equal(end, (await EndOfAsync(host, run)) with { NotCompleted = end.NotCompleted });
    }

    [Fact]
    public async Task Free_text_never_reaches_history_messages_or_logs()
    {
        var bff = new StandInBff(Bulk(20, m => m.Branch switch
        {
            _ when m.Branch == Doc(3) => [new(5, Ended(m, OutcomeKind.Held, Secret))],
            _ when m.Branch == Doc(4) => [new(5, Ended(m, OutcomeKind.Waiting) with { ExternalId = Secret })],
            _ when m.Branch == Doc(6) => [new(5, Ended(m, OutcomeKind.Held, "acme-nda.docx"))],   // a file name is not a code
            _ => [new(5, Ended(m))],
        }))
        {
            BeforeAccept = m => { if (m.Branch == Doc(5)) { throw new InvalidOperationException(Secret); } },
        };
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 5) with { MaxSends = 1 };
        Assert.False(await host.Ingress.StartAsync(run with { Workflow = Secret }));
        Assert.False(await host.Ingress.SignalAsync(run.RunId, new Signal(SignalKind.StepEnded, Secret)));
        await host.Ingress.StartAsync(run);
        var end = await EndOfAsync(host, run);

        Assert.Equal([new(Doc(3), "refused_not_a_code"), new(Doc(4), "refused_not_a_code"), new(Doc(5), "send_failed"), new(Doc(6), "refused_not_a_code")], end.NotCompleted);
        var history = await host.Client.GetOrchestrationHistoryAsync(RunOrchestrator.InstanceId(run.RunId));
        var stored = string.Join('\n', history.Select(e => JsonSerializer.Serialize(e, e.GetType())));
        var messages = JsonSerializer.Serialize(new { bff.Steps, bff.Notices });
        var logs = string.Join('\n', host.Logs.Lines);
        Assert.Equal(KeepsHistory, history.Count > 0);
        foreach (var (name, text) in new[] { ("history", stored), ("messages", messages), ("logs", logs) }.Where(x => KeepsHistory || x.Item1 != "history"))
        {
            Assert.True(text.Contains(Doc(5), StringComparison.Ordinal), $"The scan must see the {name}");   // control: the scan reads real data
            Assert.False(text.Contains("Acme", StringComparison.OrdinalIgnoreCase), $"Free text reached the {name}");
        }
    }

    [Fact]
    public async Task Every_value_stored_in_history_is_an_id_a_code_a_time_or_a_count()
    {
        var bff = new StandInBff(Bulk(20, m => [new(5, m.Branch == Doc(3) ? Ended(m, OutcomeKind.Held, Secret) : Ended(m))]));
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 5);
        await host.Ingress.StartAsync(run);
        await EndOfAsync(host, run);

        var values = new List<string>();
        foreach (var e in await host.Client.GetOrchestrationHistoryAsync(RunOrchestrator.InstanceId(run.RunId)))
        {
            foreach (var name in new[] { "Input", "Result", "Data", "Reason", "Details" })
            {
                if (e.GetType().GetProperty(name)?.GetValue(e) is string { Length: > 0 } payload)
                {
                    Walk(JsonDocument.Parse(payload).RootElement, values);
                }
            }
        }

        Assert.Equal(KeepsHistory, values.Count > 100);
        var allowed = new[] { "StepEnded", "Completed", "FanOut", "Held" };
        Assert.All(values, v => Assert.True(Tokens.IsStep(v) || allowed.Contains(v) || DateTimeOffset.TryParse(v, out _), $"Not an id, code or time: {v}"));
    }

    private static void Walk(JsonElement e, List<string> strings)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object: foreach (var p in e.EnumerateObject()) { Walk(p.Value, strings); } break;
            case JsonValueKind.Array: foreach (var i in e.EnumerateArray()) { Walk(i, strings); } break;
            case JsonValueKind.String: strings.Add(e.GetString()!); break;
        }
    }

    [Fact]
    public async Task A_hold_from_an_earlier_attempt_does_not_end_the_current_one()
    {
        // Attempt 1 fails only after its time-out; attempt 2 succeeds later still.
        var bff = new StandInBff(Bulk(5, m => m.Branch != Doc(2) ? [new(5, Ended(m))]
            : m.Attempt == 1 ? [new(2500, Ended(m, OutcomeKind.Held, "stale"))] : [new(1500, Ended(m))]));
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 5, timeoutSeconds: 2, attempts: 2);
        await host.Ingress.StartAsync(run);

        var end = await EndOfAsync(host, run);

        Assert.Equal(5, end.BranchesCompleted);
        Assert.Contains(bff.Delivered, s => s.Code == "stale");
    }

    [Fact]
    public async Task A_queue_outage_delays_the_run_and_loses_nothing()
    {
        var clock = Stopwatch.StartNew();
        var bff = new StandInBff(Bulk(50, m => [new(5, Ended(m))]))
        {
            BeforeAccept = m => { if (m.Step == "review" && clock.ElapsedMilliseconds < 4000) { throw new InvalidOperationException("outage"); } },
        };
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 10);
        await host.Ingress.StartAsync(run);

        var end = await EndOfAsync(host, run);

        Assert.Equal(50, end.BranchesCompleted);
        Assert.Equal(Docs(50), bff.Steps.Where(s => s.Step == "review").Select(s => s.Branch).Order());
    }

    [Fact]
    public async Task A_cancel_that_arrives_before_its_start_is_delivered_again()
    {
        var bff = new StandInBff(Bulk(300, m => [new(50, Ended(m))]));
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 5);
        var cancel = bff.DeliverAsync(run.RunId, new Signal(SignalKind.Cancel));
        await Task.Delay(300);
        await host.Ingress.StartAsync(run);
        await cancel;

        Assert.Equal(RunStatus.Cancelled, (await EndOfAsync(host, run)).Status);
        Assert.DoesNotContain(bff.Steps, s => s.Step == "join");
    }

    [Fact]
    public async Task Waits_that_share_an_id_or_end_while_the_run_is_held_are_not_lost()
    {
        var run = new StartRun(Guid.NewGuid(), "two-decisions", [new("first"), new("second"), new("build")], StepTimeoutSeconds: 60);
        var id = run.RunId.ToString("N");   // the contract lets a decision's id be the run's id
        var bff = new StandInBff(m => m switch
        {
            { Step: "first" } => [new(5, Ended(m, OutcomeKind.Waiting) with { ExternalId = id }), new(50, WaitEnd("first", id))],
            { Step: "second", Attempt: 1 } => [new(5, Ended(m, OutcomeKind.Waiting) with { ExternalId = id }), new(50, WaitEnd("second", id, OutcomeKind.Held, Secret))],
            { Step: "second" } => [new(5, Ended(m, OutcomeKind.Waiting) with { ExternalId = id })],
            _ => [new(5, Ended(m))],
        });
        await using var host = await StartHostAsync(bff);
        await host.Ingress.StartAsync(run);
        await UntilAsync(() => bff.Notices.Any());
        Assert.Equal("refused_not_a_code", bff.Notices.Single().Code);   // the wait's end is passed on without its text
        await host.Ingress.SignalAsync(run.RunId, WaitEnd("second", id));   // while held
        await host.Ingress.SignalAsync(run.RunId, new Signal(SignalKind.Redrive));

        Assert.Equal(RunStatus.Completed, (await EndOfAsync(host, run)).Status);
        Assert.Equal(["first", "second", "second", "build"], bff.Steps.Select(s => s.Step));
    }

    // The NDA workflow's order: NdaIntakeHarness.Steps, then the runner's persist, approval and return.
    private static readonly string[] NdaSteps =
        ["target", "segment", "edit-plan", "redline", "repair-plan", "redline.repair", "outputs", "persist", "approve", "return"];

    private static StartRun Nda() => new(Guid.NewGuid(), "nda-shaped", NdaSteps.Select(s => new StepDef(s)).ToArray());

    /// <summary>External jobs end by themselves; "redline" ends before its step says it waits. "approve" waits for the test.</summary>
    private static IEnumerable<Reply> NdaWork(StepMessage m) => m.Step switch
    {
        "segment" => [new(5, Ended(m, OutcomeKind.Waiting) with { ExternalId = "job-segment" }), new(50, WaitEnd("segment", "job-segment"))],
        "redline" => [new(5, WaitEnd("redline", "job-redline")), new(50, Ended(m, OutcomeKind.Waiting) with { ExternalId = "job-redline" })],
        "redline.repair" => [new(5, Ended(m, OutcomeKind.Waiting) with { ExternalId = "job-repair" }), new(50, WaitEnd(m.Step, "job-repair"))],
        "approve" => [new(5, Ended(m, OutcomeKind.Waiting) with { ExternalId = "approval-1" })],
        _ => [new(5, Ended(m))],
    };

    private static Signal WaitEnd(string step, string id, OutcomeKind outcome = OutcomeKind.Completed, string? code = null) =>
        new(SignalKind.WaitEnded, step, ExternalId: id, Outcome: outcome, Code: code);

    [Theory]
    [InlineData(OutcomeKind.Completed, RunStatus.Completed, 10)]
    [InlineData(OutcomeKind.Declined, RunStatus.Declined, 9)]
    public async Task The_nda_shaped_workflow_waits_for_a_person_and_ends_as_decided(OutcomeKind decision, RunStatus expected, int steps)
    {
        var bff = new StandInBff(NdaWork);
        await using var host = await StartHostAsync(bff);
        var run = Nda() with { StepTimeoutSeconds = 2 };
        await host.Ingress.StartAsync(run);
        await UntilAsync(() => bff.Delivered.Any(s => s.ExternalId == "approval-1"));
        await Task.Delay(3000);   // longer than the step time-out: a wait for a person has no limit
        Assert.Empty(bff.Notices);
        Assert.Equal("approve", bff.Steps.Last().Step);
        await host.Ingress.SignalAsync(run.RunId, WaitEnd("approve", "someone-elses-approval"));
        await host.Ingress.SignalAsync(run.RunId, WaitEnd("approve", "approval-1", decision));

        var end = await EndOfAsync(host, run);

        Assert.Equal(expected, end.Status);
        Assert.Equal(NdaSteps.Take(steps), bff.Steps.Select(s => s.Step));
        await ActionsAsync(host, run, $"{GetType().Name} nda {decision}");
    }

    [Fact]
    public async Task A_held_step_waits_for_an_administrator_and_runs_again_with_a_higher_attempt()
    {
        var bff = new StandInBff(m => m is { Step: "repair-plan", Attempt: 1 } ? [new(5, Ended(m, OutcomeKind.Held, "template_missing"))]
            : m.Step == "approve" ? [new(5, Ended(m))]   // no decision needed for this run
            : NdaWork(m));
        await using var host = await StartHostAsync(bff);
        var run = Nda();
        await host.Ingress.StartAsync(run);
        await UntilAsync(() => bff.Notices.Any());
        var held = bff.Notices.Single();
        Assert.Equal((RunStatus.Held, "repair-plan", "template_missing"), (held.Status, held.Step, held.Code));
        await host.Ingress.SignalAsync(run.RunId, new Signal(SignalKind.Redrive));

        Assert.Equal(RunStatus.Completed, (await EndOfAsync(host, run)).Status);
        Assert.Equal([1, 2], bff.Steps.Where(s => s.Step == "repair-plan").Select(s => s.Attempt));
        Assert.Single(bff.Steps, s => s.Step == "persist");
    }

    [Fact]
    public async Task A_step_can_wait_until_a_time_and_is_then_called_again()
    {
        var bff = new StandInBff(m => m is { Step: "target", Attempt: 1 }
            ? [new(0, Ended(m, OutcomeKind.WaitUntil) with { Until = DateTimeOffset.UtcNow.AddSeconds(3) })]
            : [new(0, Ended(m))]);
        await using var host = await StartHostAsync(bff);
        var run = Nda() with { StepTimeoutSeconds = 1 };
        var clock = Stopwatch.StartNew();
        await host.Ingress.StartAsync(run);

        Assert.Equal(RunStatus.Completed, (await EndOfAsync(host, run)).Status);
        Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(2.5));
        Assert.Equal([1, 2], bff.Steps.Where(s => s.Step == "target").Select(s => s.Attempt));
    }
}
