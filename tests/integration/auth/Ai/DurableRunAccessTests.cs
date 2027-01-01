using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.DurableRuns;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

/// <summary>
/// Whether the person who started a workflow run may read its documents (spaarke-ai-platform-consolidation-r1 task 063h): the check itself, and
/// where the runner asks it. The check, the evaluator it asks and the service scopes are real (<see cref="DurableRunWorld"/>).
/// </summary>
public sealed class DurableRunAccessTests : IDisposable
{
    private const int Failed = (int)ProcessingJobStatus.Failed;
    private const int InProgress = (int)ProcessingJobStatus.InProgress;

    private static readonly Guid[] Both = [DurableRunWorld.DocumentA, DurableRunWorld.DocumentB];

    private DurableRunWorld _world = new();

    public void Dispose() => _world.Dispose();

    // ---- The check --------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063h check: allowed when every document is readable, each asked as the starter; the next check asks all again")]
    public async Task Check_AllReadable_AllowedAndAskedAnew()
    {
        (await Check()).Should().Be(DurableRunAccess.Allowed);
        (await Check()).Should().Be(DurableRunAccess.Allowed);

        _world.Asked.Should().Equal(Both.Concat(Both).Select(d => (DurableRunWorld.Starter, d)));
    }

    [Theory(DisplayName = "063h check: one document that may not be read, or is gone, refuses, also when another one is not answered; an unanswered one alone is not told")]
    [InlineData(false, true, DurableRunAccess.Refused)]
    [InlineData(true, true, DurableRunAccess.Refused)]
    [InlineData(true, false, DurableRunAccess.NotTold)]
    public async Task Check_RefusedWinsOverNotTold(bool firstUnanswered, bool secondUnreadable, DurableRunAccess expected)
    {
        if (firstUnanswered)
        {
            _world.Unanswered.Add(DurableRunWorld.DocumentA);
        }

        if (secondUnreadable)
        {
            _world.Unreadable.Add(DurableRunWorld.DocumentB);
        }

        (await Check()).Should().Be(expected);
    }

    [Theory(DisplayName = "063h check: the No Access list of the record the documents are filed under refuses; when it cannot be read, it is not told")]
    [InlineData(SecureShareWallOutcome.Walled, DurableRunAccess.Refused)]
    [InlineData(SecureShareWallOutcome.Unverifiable, DurableRunAccess.NotTold)]
    public async Task Check_NoAccessList(SecureShareWallOutcome wall, DurableRunAccess expected)
    {
        _world.Wall = wall;

        (await Check()).Should().Be(expected);
    }

    [Theory(DisplayName = "063h check: a person who is disabled, whose row has no flag, who is not interactive, is an application or is not there is refused, and no document is asked about")]
    [InlineData("disabled")]
    [InlineData("no-flag")]
    [InlineData("non-interactive")]
    [InlineData("application")]
    [InlineData("gone")]
    public async Task Check_PersonNotEligible_Refused(string kind)
    {
        var person = new Entity("systemuser", kind == "gone" ? Guid.NewGuid() : DurableRunWorld.Starter)
        {
            ["accessmode"] = new OptionSetValue(kind == "non-interactive" ? 4 : 0),
        };
        if (kind != "no-flag")
        {
            person["isdisabled"] = kind == "disabled";
        }

        if (kind == "application")
        {
            person["applicationid"] = Guid.NewGuid();
        }

        _world.Query = q => q.EntityName == "systemuser" ? Task.FromResult(new EntityCollection(kind == "gone" ? [] : [person])) : null;

        (await Check()).Should().Be(DurableRunAccess.Refused);
        _world.Asked.Should().BeEmpty();
    }

    [Fact(DisplayName = "063h check: a person who cannot be read is not told")]
    public async Task Check_PersonFault_NotTold()
    {
        _world.Query = _ => throw new InvalidOperationException("SECRET-TEXT");

        (await Check()).Should().Be(DurableRunAccess.NotTold);
        _world.Logs.AllText().Should().Contain("exception:InvalidOperationException").And.NotContain("SECRET-TEXT");
    }

    [Theory(DisplayName = "063h check: a person read that gives no answer is not told; one that answers no row is refused")]
    [InlineData(true, DurableRunAccess.NotTold)]
    [InlineData(false, DurableRunAccess.Refused)]
    public async Task Check_PersonReadWithoutAnAnswer_NotTold(bool noAnswer, DurableRunAccess expected)
    {
        _world.Query = _ => Task.FromResult(noAnswer ? null! : new EntityCollection());

        (await Check()).Should().Be(expected);
        _world.Asked.Should().BeEmpty();
    }

    [Theory(DisplayName = "063h check: a call that never answers ends at the limit of the whole check, not before, and is not told")]
    [InlineData("person")]
    [InlineData("document")]
    public async Task Check_Hangs_EndsAtTheLimit(string where)
    {
        _world.Hangs = where == "document";
        if (where == "person")
        {
            _world.Query = _ => new TaskCompletionSource<EntityCollection>().Task;
        }

        var check = Check();
        _world.Time.Advance(DurableRunAccessCheck.Budget - TimeSpan.FromMilliseconds(1));
        check.IsCompleted.Should().BeFalse();
        _world.Time.Advance(TimeSpan.FromMilliseconds(1));

        (await check.WaitAsync(TimeSpan.FromSeconds(15))).Should().Be(DurableRunAccess.NotTold);
        _world.Logs.AllText().Should().Contain("budget_passed");
    }

    [Theory(DisplayName = "063h check: a list a run cannot have is not checked in part: not told, and nothing is asked")]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(-1)]
    public async Task Check_ListNotAccepted_NotTold(int count)
    {
        Guid[] documents = count < 0 ? [DurableRunWorld.DocumentA, DurableRunWorld.DocumentA] : Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();

        (await _world.Access.CheckAsync(Guid.NewGuid(), DurableRunWorld.Starter, documents, default)).Should().Be(DurableRunAccess.NotTold);
        (await _world.Access.CheckAsync(Guid.NewGuid(), Guid.Empty, Both, default)).Should().Be(DurableRunAccess.NotTold);
        _world.Asked.Should().BeEmpty();
    }

    [Fact(DisplayName = "063h check: ten documents are checked, each of them")]
    public async Task Check_TenDocuments_AllAsked()
    {
        var documents = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid()).ToArray();

        (await _world.Access.CheckAsync(Guid.NewGuid(), DurableRunWorld.Starter, documents, default)).Should().Be(DurableRunAccess.Allowed);

        _world.Asked.Select(a => a.Id).Should().Equal(documents);
    }

    [Fact(DisplayName = "063h check: the log has the run, the outcome and a reason code, and neither the person nor a document")]
    public async Task Check_Log_NamesNobody()
    {
        _world.Unreadable.Add(DurableRunWorld.DocumentB);
        var runId = Guid.NewGuid();

        await _world.Access.CheckAsync(runId, DurableRunWorld.Starter, Both, default);

        var log = _world.Logs.AllText();
        log.Should().Contain(runId.ToString("D")).And.Contain("Refused").And.Contain("recipient_cannot_read");
        foreach (var id in Both.Append(DurableRunWorld.Starter))
        {
            log.Should().NotContain(id.ToString("D")).And.NotContain(id.ToString("N"));
        }
    }

    [Fact(DisplayName = "063h check: the caller's own cancellation is the caller's")]
    public async Task Check_CallerCancels_Throws()
    {
        _world.Hangs = true;
        using var cancel = new CancellationTokenSource();
        var check = _world.Access.CheckAsync(Guid.NewGuid(), DurableRunWorld.Starter, Both, cancel.Token);
        await cancel.CancelAsync();

        await FluentActions.Awaiting(() => check).Should().ThrowAsync<OperationCanceledException>();
    }

    // ---- Before a step ------------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "063h run: refused before its first step, a run ends Failed and runs nothing: a document it may not read (one of two), a No Access list, a person who is disabled")]
    [InlineData("document")]
    [InlineData("list")]
    [InlineData("person")]
    public async Task Run_RefusedBeforeAStep_Fails(string kind)
    {
        var runId = await _world.StartAsync();
        Refuse(kind);

        (await _world.Deliver(runId)).Should().Match<JobOutcome>(o => o.Status == JobStatus.Poisoned && o.ErrorMessage == "durable.access_refused");

        AssertRefused(runId);
        _world.Workflow.Ran.Should().BeEmpty();
    }

    [Fact(DisplayName = "063h run: a right that ends between two steps of one delivery ends the run before the second step")]
    public async Task Run_RightEndsBetweenSteps_Fails()
    {
        var runId = await _world.StartAsync();
        _world.Workflow.Steps["read"] = context => DurableStepOutcome.Completed(ScriptedWorkflow.FileOf(context.RunId, "read"));
        // Two documents a check: before "read" 0-1, before its result is stored 2-3, before "compare" from 4.
        _world.OnAsk = before =>
        {
            if (before == 4)
            {
                _world.Unreadable.Add(DurableRunWorld.DocumentA);
            }
        };

        await _world.Deliver(runId);

        AssertRefused(runId);
        _world.Workflow.Ran.Should().Equal("read");
        _world.State(runId).Results.Keys.Should().Equal("read");
    }

    // ---- Before a result is stored --------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "063h run: a right that ends while a step runs drops that step's result and ends the run")]
    [InlineData("document")]
    [InlineData("list")]
    [InlineData("person")]
    public async Task Run_RightEndsDuringAStep_ResultIsDropped(string kind)
    {
        var runId = await _world.StartAsync();
        _world.Workflow.Steps["read"] = context =>
        {
            Refuse(kind);
            return DurableStepOutcome.Completed(ScriptedWorkflow.FileOf(context.RunId, "read"));
        };

        await _world.Deliver(runId);

        AssertRefused(runId);
        _world.State(runId).Results.Should().BeEmpty();
        _world.State(runId).Completed.Should().BeEmpty();
        _world.Workflow.Ran.Should().Equal("read");
    }

    [Fact(DisplayName = "063h run: not told before a result is stored, the result is dropped and the run is tried again; told again, the step runs again and the run completes")]
    public async Task Run_NotToldBeforeStoring_TriedAgain()
    {
        var runId = await _world.StartAsync();
        _world.Workflow.Steps["read"] = context =>
        {
            _world.Unanswered.Add(DurableRunWorld.DocumentA);
            return DurableStepOutcome.Completed(ScriptedWorkflow.FileOf(context.RunId, "read"));
        };

        (await _world.Deliver(runId)).Should().Match<JobOutcome>(o => o.Status == JobStatus.Failed && o.ErrorMessage == "durable.access_not_checked");
        _world.State(runId).Completed.Should().BeEmpty();
        _world.Status(runId).Should().Be(InProgress);
        ((IDurableRunState)_world.State(runId)).Claim.Should().BeNull();

        _world.Unanswered.Clear();
        _world.Workflow.Steps.Clear();
        await _world.Deliver(runId);
        _world.Status(runId).Should().Be((int)ProcessingJobStatus.Completed);
        _world.Workflow.Ran.Should().Equal("read", "read", "compare", "report");
    }

    [Fact(DisplayName = "063h run: not told before a result is stored, the final delivery drops the result and holds the run, not ended")]
    public async Task Run_NotToldBeforeStoring_FinalDeliveryHolds()
    {
        var runId = await _world.StartAsync();
        _world.Workflow.Steps["read"] = context =>
        {
            _world.Unanswered.Add(DurableRunWorld.DocumentA);
            return DurableStepOutcome.Completed(ScriptedWorkflow.FileOf(context.RunId, "read"));
        };

        (await _world.Deliver(runId, final: true)).Should()
            .Match<JobOutcome>(o => o.Status == JobStatus.Poisoned && o.ErrorMessage == "durable.access_not_checked");

        var state = _world.State(runId);
        state.Held!.Code.Should().Be("durable.access_not_checked");
        state.Completed.Should().BeEmpty();
        state.Results.Should().BeEmpty();
        ((IDurableRunState)state).Claim.Should().BeNull();
        _world.Status(runId).Should().Be(InProgress);
        _world.Workflow.Ran.Should().Equal("read");
    }

    // ---- Not told before a step -----------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063h run: not told before a step, the run is tried again and runs nothing; the final delivery holds it, not ended, and a later delivery goes on")]
    public async Task Run_NotTold_TriedAgainThenHeld()
    {
        var runId = await _world.StartAsync();
        _world.Unanswered.Add(DurableRunWorld.DocumentB);

        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Failed);
        _world.State(runId).Held.Should().BeNull();

        (await _world.Deliver(runId, final: true)).Status.Should().Be(JobStatus.Poisoned);
        _world.State(runId).Held!.Code.Should().Be("durable.access_not_checked");
        _world.ErrorCode(runId).Should().Be("durable.access_not_checked");
        _world.Status(runId).Should().NotBe(Failed);
        _world.Workflow.Ran.Should().BeEmpty();

        _world.Unanswered.Clear();
        await _world.Deliver(runId);
        _world.Status(runId).Should().Be((int)ProcessingJobStatus.Completed);
    }

    // ---- After a wait ---------------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "063h run: a right that ends after an external result was stored (a document, the No Access list, the person) ends the run at its next delivery, before the next step")]
    [InlineData("document")]
    [InlineData("list")]
    [InlineData("person")]
    public async Task Run_RightEndsAfterAnExternalResult_Fails(string kind)
    {
        Use([new("engine", DurableStepKind.ExternalJob), new("report")]);
        var runId = await _world.StartAsync();
        await _world.Deliver(runId);
        (await _world.RecordExternalResult(runId, "engine")).Should().Be(DurableExternalResultOutcome.Stored);
        Refuse(kind);

        await _world.Deliver(runId);

        AssertRefused(runId);
        _world.State(runId).Results.Keys.Should().Equal("engine");
        _world.Workflow.Ran.Should().Equal("engine");
    }

    [Theory(DisplayName = "063h run: a run whose last step ended outside is checked once more before it completes")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_LastStepEndedOutside_IsCheckedBeforeItCompletes(bool refused)
    {
        Use([new("engine", DurableStepKind.ExternalJob)]);
        var runId = await _world.StartAsync();
        await _world.Deliver(runId);
        await _world.RecordExternalResult(runId, "engine");
        if (refused)
        {
            Refuse("document");
        }

        await _world.Deliver(runId);

        _world.Status(runId).Should().Be(refused ? Failed : (int)ProcessingJobStatus.Completed);
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------------------------------

    private Task<DurableRunAccess> Check() => _world.Access.CheckAsync(Guid.NewGuid(), DurableRunWorld.Starter, Both, CancellationToken.None);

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

    private void Use(DurableStepDefinition[] steps)
    {
        _world.Dispose();
        _world = new DurableRunWorld(steps);
    }

    private void AssertRefused(Guid runId)
    {
        _world.Status(runId).Should().Be(Failed);
        _world.ErrorCode(runId).Should().Be("durable.access_refused");
        ((IDurableRunState)_world.State(runId)).Claim.Should().BeNull();
    }
}
