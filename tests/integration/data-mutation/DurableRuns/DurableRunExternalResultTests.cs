using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;
using Runs = Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.DurableRuns;

/// <summary>
/// The result of a step that ran outside the run (spaarke-ai-platform-consolidation-r1 task 063h): what
/// <see cref="DurableRunStore.RecordExternalResultAsync"/> stores, and every way it stores nothing. What is real and what is not:
/// <see cref="DurableRunWorld"/>.
/// </summary>
public sealed class DurableRunExternalResultTests : IDisposable
{
    private const int InProgress = (int)ProcessingJobStatus.InProgress;
    private const int Completed = (int)ProcessingJobStatus.Completed;
    private const int Failed = (int)ProcessingJobStatus.Failed;
    private const int Cancelled = (int)ProcessingJobStatus.Cancelled;

    private readonly DurableRunWorld _world = new([new("read"), new("engine", DurableStepKind.ExternalJob), new("report")]);

    public void Dispose() => _world.Dispose();

    [Fact(DisplayName = "063h result: allowed and accepted, it is stored and the wait ends; every document was asked about, after the run was read and before the write")]
    public async Task Allowed_IsStored()
    {
        var runId = await WaitingAsync();
        var asked = _world.Asked.Count;
        var writes = Writes;
        _world.OnAsk = _ => Writes.Should().Be(writes, "nothing is written before the question is answered");
        var result = new StepResultReference("record", Guid.NewGuid().ToString("D"));

        (await _world.RecordExternalResult(runId, "engine", result)).Should().Be(DurableExternalResultOutcome.Stored);

        var state = _world.State(runId);
        state.Results["engine"].Should().Be(result);
        state.Completed.Should().Equal("read", "engine");
        state.Awaiting.Should().BeNull();
        _world.Asked.Skip(asked).Should().Equal(
            (DurableRunWorld.Starter, DurableRunWorld.DocumentA), (DurableRunWorld.Starter, DurableRunWorld.DocumentB));
        Writes.Should().Be(writes + 1);
    }

    [Fact(DisplayName = "063h result: brought again after it was stored, it is answered as stored; the first value stays, nothing is asked and nothing is written")]
    public async Task Again_KeepsTheFirst()
    {
        var runId = await WaitingAsync();
        var first = new StepResultReference("record", Guid.NewGuid().ToString("D"));
        await _world.RecordExternalResult(runId, "engine", first);
        var (asked, writes) = (_world.Asked.Count, Writes);

        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.Stored);

        _world.State(runId).Results["engine"].Should().Be(first);
        _world.Asked.Should().HaveCount(asked);
        Writes.Should().Be(writes);
    }

    [Theory(DisplayName = "063h result: a right that ended during the wait (a document, the No Access list, the person): nothing is stored, the wait ends and the run is Failed, on its record too; a later delivery runs nothing")]
    [InlineData("document")]
    [InlineData("list")]
    [InlineData("person")]
    public async Task Refused_EndsTheRun(string kind)
    {
        var runId = await WaitingAsync();
        Refuse(kind);

        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.Refused);

        AssertEndedRefused(runId);
        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Completed);
        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.NotApplicable);
        _world.Workflow.Ran.Should().Equal("read", "engine");
        AssertEndedRefused(runId);
    }

    [Fact(DisplayName = "063h result: refused, with the run's last write missing, the run is held; the same result brought again ends it, with no second question")]
    public async Task Refused_LastWriteMissing_IsFinishedByTheNextCall()
    {
        var runId = await WaitingAsync();
        Refuse("document");
        var left = 1;
        _world.Rows.BeforeConditionalUpdate = (_, _) =>
        {
            if (left-- == 0)
            {
                throw new InvalidOperationException("the second write");
            }
        };

        await FluentActions.Awaiting(() => _world.RecordExternalResult(runId, "engine")).Should().ThrowAsync<InvalidOperationException>();
        _world.State(runId).Held!.Code.Should().Be("durable.access_refused");
        _world.State(runId).Results.Keys.Should().Equal("read");
        _world.Status(runId).Should().Be(InProgress);

        _world.Rows.BeforeConditionalUpdate = null;
        var asked = _world.Asked.Count;
        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.Refused);

        AssertEndedRefused(runId);
        _world.Asked.Should().HaveCount(asked);
    }

    [Fact(DisplayName = "063h result: not told, nothing is written and the run goes on waiting; told later, the same result is stored")]
    public async Task NotTold_IsTriedAgain()
    {
        var runId = await WaitingAsync();
        var (row, writes) = (Stored(runId), Writes);
        _world.Unanswered.Add(DurableRunWorld.DocumentB);

        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.TryAgain);

        Writes.Should().Be(writes);
        Stored(runId).Should().Be(row);

        _world.Unanswered.Clear();
        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.Stored);
        _world.State(runId).Results.Keys.Should().Equal("read", "engine");
    }

    [Theory(DisplayName = "063h result: a reference or kind a run may not store holds the run; the value is neither stored nor logged")]
    [InlineData("file", "durable-runs/{run}/../SECRET-NAME")]
    [InlineData("file", "durable-runs/0000000000004000800000000000beef/engine.json")]
    [InlineData("file", "durable-runs/{run}/SECRET-NAME.docx")]
    [InlineData("file", "durable-runs/{run}/{document}.json")]
    [InlineData("note", "SECRET-NAME")]
    [InlineData("note", "0a5e063f-0000-4000-8000-000000000009")]
    [InlineData("record", null)]
    public async Task OutsideTheContract_Holds(string kind, string? reference)
    {
        var runId = await WaitingAsync();
        var value = reference?.Replace("{run}", runId.ToString("N"), StringComparison.Ordinal)
            .Replace("{document}", DurableRunWorld.DocumentA.ToString("D"), StringComparison.Ordinal);
        var writes = Writes;

        (await _world.RecordExternalResult(runId, "engine", new StepResultReference(kind, value!))).Should().Be(DurableExternalResultOutcome.Held);

        AssertHeld(runId, "durable.result_not_accepted");
        if (value is not null)
        {
            string.Join("\n", _world.Rows.ConditionalUpdates.Skip(writes).SelectMany(u => u.Fields.Values)).Should().NotContain(value);
            _world.Logs.AllText().Should().NotContain(value).And.NotContain("SECRET-NAME");
        }
    }

    [Fact(DisplayName = "063h result: a stored state the run cannot go on from holds the run, and no document is asked about")]
    public async Task StateNotSound_Holds()
    {
        var runId = await WaitingAsync();
        var stored = _world.Run(runId).GetAttributeValue<string>("sprk_stagestatus");
        _world.Rows.ChangeBehindTheBack(DurableRunWorld.RunTable, runId, new()
        {
            ["sprk_stagestatus"] = stored.Replace($",\"{DurableRunWorld.DocumentB:D}\"", $",\"{DurableRunWorld.DocumentA:D}\"", StringComparison.Ordinal),
        });
        var asked = _world.Asked.Count;

        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.Held);

        AssertHeld(runId, "durable.state_not_sound");
        _world.Asked.Should().HaveCount(asked);
    }

    [Theory(DisplayName = "063h result: a run that is gone, ended, asked to cancel, another kind of row, or that waits for another dispatch or step takes no result: nothing is asked and nothing is written")]
    [InlineData("gone")]
    [InlineData("completed")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("cancel-asked")]
    [InlineData("another-dispatch")]
    [InlineData("another-step")]
    [InlineData("no-wait")]
    [InlineData("request")]
    [InlineData("job-type")]
    public async Task NotWaiting_TakesNone(string kind)
    {
        var runId = await WaitingAsync();
        Entity? changed = null;
        switch (kind)
        {
            case "completed" or "failed" or "cancelled":
                SetStatus(runId, kind switch { "completed" => Completed, "failed" => Failed, _ => Cancelled });
                break;
            case "cancel-asked":
                _world.RequestCancel(runId);
                break;
            case "no-wait":
                _world.Change(runId, s =>
                {
                    s.EndWait();
                    return s;
                });
                break;
            case "request":
                changed = new Entity { ["sprk_servicerequest"] = new EntityReference("sprk_servicerequest", Guid.NewGuid()) };
                break;
            case "job-type":
                changed = new Entity { ["sprk_jobtype"] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation) };
                break;
        }

        if (changed is not null)
        {
            _world.Rows.ChangeBehindTheBack(DurableRunWorld.RunTable, runId, changed.Attributes.ToDictionary(a => a.Key, a => a.Value));
        }

        var (row, asked, writes) = (Stored(runId), _world.Asked.Count, Writes);

        (await _world.RecordExternalResult(
                kind == "gone" ? Guid.NewGuid() : runId,
                kind == "another-step" ? "report" : "engine",
                executionId: kind == "another-dispatch" ? "engine-engine-2" : "engine-engine"))
            .Should().Be(DurableExternalResultOutcome.NotApplicable);

        Stored(runId).Should().Be(row);
        _world.Asked.Should().HaveCount(asked);
        Writes.Should().Be(writes);
    }

    [Theory(DisplayName = "063h result: a run that is ended, asked to cancel, sent out again or given another document list while the question is asked takes no result, whatever the answer")]
    [InlineData("ended", false)]
    [InlineData("ended", true)]
    [InlineData("cancel-asked", false)]
    [InlineData("cancel-asked", true)]
    [InlineData("another-dispatch", false)]
    [InlineData("another-dispatch", true)]
    [InlineData("documents", false)]
    [InlineData("documents", true)]
    public async Task ChangedDuringTheQuestion_TakesNone(string kind, bool refused)
    {
        var runId = await WaitingAsync();
        if (refused)
        {
            Refuse("document");
        }

        var row = string.Empty;
        _world.OnAsk = _ =>
        {
            _world.OnAsk = null;
            ChangeRun(runId, kind);
            row = Stored(runId);
        };
        var writes = Writes;

        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.NotApplicable);

        row.Should().NotBeEmpty();
        Stored(runId).Should().Be(row);
        Writes.Should().Be(writes);
        _world.State(runId).Results.Keys.Should().Equal("read");
    }

    [Theory(DisplayName = "063h result: a cancel asked for between the last read and the write is seen by the write's second try, which stores nothing")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedDuringTheWrite_TakesNone(bool refused)
    {
        var runId = await WaitingAsync();
        if (refused)
        {
            Refuse("document");
        }

        _world.Rows.BeforeConditionalUpdate = (_, _) =>
        {
            _world.Rows.BeforeConditionalUpdate = null;
            _world.RequestCancel(runId);
        };

        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.NotApplicable);

        _world.State(runId).Results.Keys.Should().Equal("read");
        await _world.Deliver(runId);
        _world.Status(runId).Should().Be(Cancelled);
    }

    [Fact(DisplayName = "063h result: a row that is written before every try takes nothing and is tried again")]
    public async Task AlwaysChanged_IsTriedAgain()
    {
        var runId = await WaitingAsync();
        _world.Rows.BeforeConditionalUpdate = (table, id) => _world.Rows.ChangeBehindTheBack(table, id, new() { ["sprk_name"] = "x" });

        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.TryAgain);

        _world.State(runId).Results.Keys.Should().Equal("read");
        _world.State(runId).Awaiting!.Dispatched.Should().BeTrue();
    }

    [Fact(DisplayName = "063h result: while a delivery holds the run, an accepted result is stored and the claim stays; a refused one changes nothing and is tried again, until the run is free")]
    public async Task DeliveryHoldsTheRun()
    {
        var runId = await WaitingAsync();
        _world.SetClaim(runId, "a delivery");
        var row = Stored(runId);
        Refuse("document");

        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.TryAgain);
        Stored(runId).Should().Be(row);

        _world.Unreadable.Clear();
        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.Stored);
        ((IDurableRunState)_world.State(runId)).Claim!.Owner.Should().Be("a delivery");

        var other = await WaitingAsync("another-key");
        _world.SetClaim(other, "a delivery");
        Refuse("document");
        await _world.RecordExternalResult(other, "engine");
        _world.SetClaim(other, null);
        (await _world.RecordExternalResult(other, "engine")).Should().Be(DurableExternalResultOutcome.Refused);
    }

    [Fact(DisplayName = "063h result: a run that waits and is held for an administrator keeps its hold when a result is refused or not accepted, and is tried again")]
    public async Task HeldWhileWaiting_KeepsItsHold()
    {
        var runId = await WaitingAsync();
        _world.Change(runId, s =>
        {
            s.Hold(new DurableRunHold("engine", "durable.processing_failed", _world.Time.GetUtcNow()));
            return s;
        });
        var row = Stored(runId);

        (await _world.RecordExternalResult(runId, "engine", new("note", "x"))).Should().Be(DurableExternalResultOutcome.TryAgain);
        Refuse("document");
        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.TryAgain);

        Stored(runId).Should().Be(row);
    }

    [Fact(DisplayName = "063h result: brought before the step's wait is stored, it is tried again")]
    public async Task BeforeTheWaitIsStored_IsTriedAgain()
    {
        var runId = await _world.StartAsync();
        var outcome = DurableExternalResultOutcome.Stored;
        _world.Workflow.Steps["engine"] = _ =>
        {
            outcome = _world.RecordExternalResult(runId, "engine").GetAwaiter().GetResult();
            return DurableStepOutcome.Waiting(DurableWaitKind.ExternalJob, "engine-engine");
        };

        await _world.Deliver(runId);

        outcome.Should().Be(DurableExternalResultOutcome.TryAgain);
        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.Stored);
    }

    [Fact(DisplayName = "063h result: the row store's own method for external results answers no caller of a workflow run's store, also through its base type")]
    public async Task InheritedMethod_IsNotUsable()
    {
        var runId = await WaitingAsync();
        var (row, writes) = (Stored(runId), Writes);
        DurableRunRowStore<DurableRunState> store = _world.Store;

        await FluentActions.Awaiting(() => store.RecordExternalStepResultAsync(
                runId, "engine", s => s.RecordResult("engine", null), DurableRunDispatchRules<DurableRunState>.Any, CancellationToken.None, "engine-engine"))
            .Should().ThrowAsync<NotSupportedException>();

        Stored(runId).Should().Be(row);
        Writes.Should().Be(writes);
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------------------------

    private int Writes => _world.Rows.ConditionalUpdates.Count;

    /// <summary>A run with a record, which waits for its step "engine".</summary>
    private async Task<Guid> WaitingAsync(string key = "caller-key")
    {
        var start = DurableRunWorld.Start(key: key);
        (await _world.Create(start)).Outcome.Should().Be(DurableRunCreateOutcome.Created);
        var runId = DurableRunStore.RunIdFor(start);
        _world.SeedRecord(runId, RunInputContext.Serialize(start.DocumentIds, null));
        await _world.Deliver(runId);
        _world.State(runId).Awaiting.Should().BeEquivalentTo(new { Step = "engine", Dispatched = true });
        return runId;
    }

    private void Refuse(string kind)
    {
        switch (kind)
        {
            case "document":
                _world.Unreadable.Add(DurableRunWorld.DocumentB);
                break;
            case "list":
                _world.Wall = SecureShareWallOutcome.Walled;
                break;
            default:
                _world.SeedPerson(disabled: true);
                break;
        }
    }

    private void SetStatus(Guid runId, int status) =>
        _world.Rows.ChangeBehindTheBack(DurableRunWorld.RunTable, runId, new() { ["sprk_status"] = new OptionSetValue(status) });

    private void ChangeRun(Guid runId, string kind)
    {
        switch (kind)
        {
            case "ended":
                SetStatus(runId, Cancelled);
                break;
            case "cancel-asked":
                _world.RequestCancel(runId);
                break;
            case "another-dispatch":
                _world.Rows.ChangeBehindTheBack(DurableRunWorld.RunTable, runId, new() { ["sprk_engineexecutionid"] = "engine-engine-2" });
                break;
            default:
                _world.Rows.ChangeBehindTheBack(DurableRunWorld.RunTable, runId, new()
                {
                    ["sprk_stagestatus"] = _world.Run(runId).GetAttributeValue<string>("sprk_stagestatus")
                        .Replace($",\"{DurableRunWorld.DocumentB:D}\"", string.Empty, StringComparison.Ordinal),
                });
                break;
        }
    }

    /// <summary>Everything the row holds, as text.</summary>
    private string Stored(Guid runId) => string.Join("\n", _world.Run(runId).Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a =>
        $"{a.Key}={a.Value switch { OptionSetValue o => o.Value, EntityReference r => r.Id, _ => a.Value }}"));

    private void AssertEndedRefused(Guid runId)
    {
        _world.Status(runId).Should().Be(Failed);
        _world.ErrorCode(runId).Should().Be("durable.access_refused");
        _world.Run(runId).GetAttributeValue<string>("sprk_currentstage").Should().Be("engine");
        _world.Run(runId).GetAttributeValue<DateTime>("sprk_completeddate").Should().Be(_world.Time.GetUtcNow().UtcDateTime);
        var state = _world.State(runId);
        state.Results.Keys.Should().Equal("read");
        state.Completed.Should().Equal("read");
        state.Awaiting.Should().BeNull();
        state.Held.Should().BeNull();
        ((IDurableRunState)state).Claim.Should().BeNull();
        _world.Rows.Row(Runs.RunEntity, runId)!.GetAttributeValue<OptionSetValue>(Runs.StatusColumn).Value
            .Should().Be(Runs.ToRunOption(PlaybookRunState.Failed));
    }

    private void AssertHeld(Guid runId, string code)
    {
        var state = _world.State(runId);
        state.Held!.Code.Should().Be(code);
        state.Held.Stage.Should().Be("engine");
        state.Results.Keys.Should().Equal("read");
        state.Awaiting.Should().BeNull();
        _world.ErrorCode(runId).Should().Be(code);
        _world.Run(runId).GetAttributeValue<string>("sprk_errormessage").Should().Be($"Workflow run {runId:D} stopped at engine ({code}).");
        _world.Status(runId).Should().Be(InProgress, "a held run is not ended");
    }
}
