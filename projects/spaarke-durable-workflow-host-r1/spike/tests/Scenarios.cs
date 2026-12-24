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

    internal static string[] Docs(int n) => Enumerable.Range(1, n).Select(i => $"doc-{i:000}").ToArray();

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
        var bff = new StandInBff(Bulk(documents, m => [new(20, Ended(m))]));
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
        var bff = new StandInBff(Bulk(100, m => m.Branch switch
        {
            "doc-010" => [new(5, Ended(m)), new(5, Ended(m)), new(300, Ended(m, OutcomeKind.Held, "second_answer"))],
            "doc-020" => [new(5, null)],
            "doc-030" => [new(5, Ended(m, OutcomeKind.Held, "unreadable"))],
            "doc-040" => [new(3500, Ended(m))],
            "doc-050" => [new(5, Ended(m, OutcomeKind.Held, "too_large")), new(5, Ended(m, OutcomeKind.Held, "too_large"))],
            _ => [new(5, Ended(m))],
        }))
        {
            BeforeAccept = m => { if (m.Branch == "doc-060") { throw new InvalidOperationException(Secret); } },
        };
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 10, timeoutSeconds: 3);
        await host.Ingress.StartAsync(run);

        var end = await EndOfAsync(host, run);

        NotCompleted[] expected =
            [new("doc-020", "timed_out"), new("doc-030", "unreadable"), new("doc-040", "timed_out"), new("doc-050", "too_large"), new("doc-060", "send_failed")];
        Assert.Equal(RunStatus.Completed, end.Status);
        Assert.Equal(95, end.BranchesCompleted);
        Assert.Equal(expected, end.NotCompleted);
        Assert.Equal(expected, bff.Steps.Single(s => s.Step == "join").NotCompleted);
    }

    [Fact]
    public async Task A_lost_answer_is_asked_for_again_when_the_run_allows_a_second_attempt()
    {
        var bff = new StandInBff(Bulk(10, m => [new(5, m is { Branch: "doc-005", Attempt: 1 } ? null : Ended(m))]));
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 5, timeoutSeconds: 2, attempts: 2);
        await host.Ingress.StartAsync(run);

        var end = await EndOfAsync(host, run);

        Assert.Equal(10, end.BranchesCompleted);
        Assert.Equal([1, 2], bff.Steps.Where(s => s.Branch == "doc-005").Select(s => s.Attempt));
    }

    [Fact]
    public async Task Cancel_starts_nothing_more_and_drops_late_answers()
    {
        var bff = new StandInBff(Bulk(300, m => [new(400, Ended(m))]));
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 10);
        await host.Ingress.StartAsync(run);
        await UntilAsync(() => bff.Steps.Count(s => s.Step == "review") >= 30);
        await host.Ingress.SignalAsync(run.RunId, new Signal(SignalKind.Cancel));

        var end = await EndOfAsync(host, run);
        var sentAtEnd = bff.Steps.Count;
        await UntilAsync(() => bff.Delivered.Count >= sentAtEnd);   // the answers of the steps in flight arrive after the end

        Assert.Equal(RunStatus.Cancelled, end.Status);
        Assert.Equal(sentAtEnd, bff.Steps.Count);
        Assert.InRange(sentAtEnd, 30, 60);
        Assert.DoesNotContain(bff.Steps, s => s.Step == "join");
        Assert.Single(bff.Notices);
        Assert.True(end.BranchesCompleted + end.NotCompleted.Count <= sentAtEnd);
        Assert.Equal(end, (await EndOfAsync(host, run)) with { NotCompleted = end.NotCompleted });
    }

    [Fact]
    public async Task Free_text_never_reaches_history_messages_or_logs()
    {
        var bff = new StandInBff(Bulk(20, m => m.Branch switch
        {
            "doc-003" => [new(5, Ended(m, OutcomeKind.Held, Secret))],
            "doc-004" => [new(5, Ended(m, OutcomeKind.Waiting) with { ExternalId = Secret })],
            _ => [new(5, Ended(m))],
        }))
        {
            BeforeAccept = m => { if (m.Branch == "doc-005") { throw new InvalidOperationException(Secret); } },
        };
        await using var host = await StartHostAsync(bff);
        var run = BulkReview(cap: 5);
        Assert.False(await host.Ingress.StartAsync(run with { Workflow = Secret }));
        Assert.False(await host.Ingress.SignalAsync(run.RunId, new Signal(SignalKind.StepEnded, Secret)));
        await host.Ingress.StartAsync(run);
        var end = await EndOfAsync(host, run);

        Assert.Equal([new("doc-003", "refused_not_a_code"), new("doc-004", "refused_not_a_code"), new("doc-005", "send_failed")], end.NotCompleted);
        var history = await host.Client.GetOrchestrationHistoryAsync(RunOrchestrator.InstanceId(run.RunId));
        var stored = string.Join('\n', history.Select(e => JsonSerializer.Serialize(e, e.GetType())));
        var messages = JsonSerializer.Serialize(new { bff.Steps, bff.Notices });
        var logs = string.Join('\n', host.Logs.Lines);
        Assert.Equal(KeepsHistory, history.Count > 0);
        foreach (var (name, text) in new[] { ("history", stored), ("messages", messages), ("logs", logs) }.Where(x => KeepsHistory || x.Item1 != "history"))
        {
            Assert.True(text.Contains("doc-005", StringComparison.Ordinal), $"The scan must see the {name}");   // control: the scan reads real data
            Assert.False(text.Contains("Acme", StringComparison.Ordinal), $"Free text reached the {name}");
        }
    }

    // The NDA workflow's order (NdaIntakeHarness, then the approval and the return): external jobs, inline steps, a person's decision.
    private static readonly string[] NdaSteps = ["target", "segment", "edit-plan", "redline", "verify", "persist", "approve", "return"];

    private static StartRun Nda() => new(Guid.NewGuid(), "nda-shaped", NdaSteps.Select(s => new StepDef(s)).ToArray());

    /// <summary>External jobs end by themselves; "redline" ends before its step says it waits. "approve" waits for the test.</summary>
    private static IEnumerable<Reply> NdaWork(StepMessage m) => m.Step switch
    {
        "segment" => [new(5, Ended(m, OutcomeKind.Waiting) with { ExternalId = "job-segment" }), new(50, WaitEnd("job-segment"))],
        "redline" => [new(5, WaitEnd("job-redline")), new(50, Ended(m, OutcomeKind.Waiting) with { ExternalId = "job-redline" })],
        "approve" => [new(5, Ended(m, OutcomeKind.Waiting) with { ExternalId = "approval-1" })],
        _ => [new(5, Ended(m))],
    };

    private static Signal WaitEnd(string id, OutcomeKind outcome = OutcomeKind.Completed, string? code = null) =>
        new(SignalKind.WaitEnded, ExternalId: id, Outcome: outcome, Code: code);

    [Theory]
    [InlineData(OutcomeKind.Completed, RunStatus.Completed, 8)]
    [InlineData(OutcomeKind.Declined, RunStatus.Declined, 7)]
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
        await host.Ingress.SignalAsync(run.RunId, WaitEnd("someone-elses-approval"));
        await host.Ingress.SignalAsync(run.RunId, WaitEnd("approval-1", decision));

        var end = await EndOfAsync(host, run);

        Assert.Equal(expected, end.Status);
        Assert.Equal(NdaSteps.Take(steps), bff.Steps.Select(s => s.Step));
        await ActionsAsync(host, run, $"{GetType().Name} nda {decision}");
    }

    [Fact]
    public async Task A_held_step_waits_for_an_administrator_and_runs_again_with_a_higher_attempt()
    {
        var bff = new StandInBff(m => m is { Step: "verify", Attempt: 1 } ? [new(5, Ended(m, OutcomeKind.Held, "template_missing"))]
            : m.Step == "approve" ? [new(5, Ended(m))]   // no decision needed for this run
            : NdaWork(m));
        await using var host = await StartHostAsync(bff);
        var run = Nda();
        await host.Ingress.StartAsync(run);
        await UntilAsync(() => bff.Notices.Any());
        var held = bff.Notices.Single();
        Assert.Equal((RunStatus.Held, "verify", "template_missing"), (held.Status, held.Step, held.Code));
        await host.Ingress.SignalAsync(run.RunId, new Signal(SignalKind.Redrive));

        Assert.Equal(RunStatus.Completed, (await EndOfAsync(host, run)).Status);
        Assert.Equal([1, 2], bff.Steps.Where(s => s.Step == "verify").Select(s => s.Attempt));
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
