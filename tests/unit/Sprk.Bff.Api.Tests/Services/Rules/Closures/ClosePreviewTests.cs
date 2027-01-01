using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.ClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>spaarke-rules-engine-r1 task 408b-2: what closing a Task would bring, shown before the close, from the checks of the close with a list.</summary>
[Trait("Category", "Unit")]
public sealed class ClosePreviewTests
{
    private const string TwoRecordAnAction = """{ "outcome": "Waived", "completionAction": "US.PAT.OA.NONFINAL.MAILED" }""";

    [Fact(DisplayName = "408b-2: the preview has the Tasks of the completion Action's plan, and a close takes the list made from it")]
    public async Task ThePreview_IsWhatTheCloseTakes()
    {
        var rig = await ListCloseRig.CreateAsync();

        var (refusal, preview) = await rig.PreviewAsync();

        refusal.Should().BeNull();
        preview!.CanLeaveOut.Should().BeTrue();
        preview.Tasks.Where(t => t.CanBeLeftOut).Select(t => t.TaskId).Should().Equal(rig.Tasks.Select(t => t.IntentId));
        var first = preview.Tasks.First(t => t.CanBeLeftOut);
        (await rig.CloseAsync([new LeaveOutRequest(first.TaskId, first.DueDate, ListCloseRig.Reason)])).Value!.Completion.Should().Be("Enqueued");
        await rig.ShouldLeaveOutTheFirstAsync();
    }

    [Fact(DisplayName = "408b-2: the preview writes nothing: with a store that refuses every write it answers as before, and only reads reach Dataverse")]
    public async Task ThePreview_WritesNothing()
    {
        var expected = (await (await ListCloseRig.CreateAsync()).PreviewAsync()).Preview;
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        rig.Rows.FailRunCreate = _ => true;
        rig.Rows.FailJobs = true;
        rig.Rows.RunUpdateFault = new InvalidOperationException("a write");
        rig.Rows.OnWriting = () => throw new InvalidOperationException("a write");
        rig.Rows.Dataverse.Invocations.Clear();

        var (refusal, preview) = await rig.PreviewAsync();

        refusal.Should().BeNull();
        preview.Should().BeEquivalentTo(expected);
        rig.Rows.Dataverse.Invocations.Select(i => i.Method.Name).Should().NotBeEmpty().And.OnlyContain(name => name.StartsWith("Retrieve") || name.StartsWith("Get"));
        rig.Door.Writes.Should().BeEmpty();
        rig.Door.Docket.User.Writes.Should().BeEmpty();
        (rig.Rows.Transactions, rig.Rows.Submitted.Count, rig.Rows.Claims.Rows.Count, rig.Rows.ConfirmRuns.Count, rig.Rows.Writes.Count).Should().Be((0, 0, 0, 0, 0));
        rig.CloseIdOnTheTask.Should().BeNull();
    }

    // ── The checks are the close's ──

    public static TheoryData<string, int, string> Refusals() => new()
    {
        { "no outcome", 400, ClosureCodes.InvalidRequest },
        { "no right", 400, ClosureCodes.InvalidRequest },
        { "unknown outcome", 400, ClosureCodes.InvalidOutcome },
        { "tomorrow", 400, ClosureCodes.FutureCompletion },
        { "1899", 400, ClosureCodes.CompletionBeforeTask },
        { "before the Task", 400, ClosureCodes.CompletionBeforeTask },
        { "Task gone", 404, ClosureCodes.NotFound },
        { "not the engine's", 422, ClosureCodes.NotEngineTask },
        { "Action not writable", 403, ClosureCodes.SourceActionNotWritable },
        { "Action check faults", 403, ClosureCodes.SourceActionNotWritable },
        { "Action deleted", 422, ClosureCodes.SourceActionDeleted },
        { "another right", 404, ClosureCodes.NotFound },
        { "Action moved", 422, ClosureCodes.RightLinkMismatch },
        { "right not writable", 403, ClosureCodes.RightNotWritable },
        { "outcome the type does not have", 400, CloseCodes.OutcomeNotInCatalog },
        { "renewal task", 400, ClosureCodes.LeaveOutNotAccepted },
        { "closed renewal task", 400, ClosureCodes.LeaveOutNotAccepted },
        { "sibling not writable", 403, ClosureCodes.SiblingNotWritable },
    };

    [Theory(DisplayName = "408b-2: every check of a close with a list is the preview's too, with the same status, code and words")]
    [MemberData(nameof(Refusals))]
    public async Task ThePreview_IsRefusedAsTheClose(string what, int status, string code)
    {
        var rig = await ListCloseRig.CreateAsync();
        var request = new TaskClosePreviewRequest("Completed", Right, null);
        switch (what)
        {
            case "no outcome": request = request with { Outcome = " " }; break;
            case "no right": request = request with { RightId = null }; break;
            case "unknown outcome": request = request with { Outcome = "Done" }; break;
            case "tomorrow": request = request with { CompletedDate = Today.AddDays(1) }; break;
            case "1899": request = request with { CompletedDate = new DateOnly(1899, 12, 31) }; break;
            case "before the Task": request = request with { CompletedDate = DateOnly.FromDateTime(CreatedOn).AddDays(-2) }; break;
            case "Task gone": rig.Rows.Rows.Remove(TaskA, out _); break;
            case "not the engine's": rig.Task_.Attributes.Remove(EngineEventColumns.Source); break;
            case "Action not writable": rig.Rows.NotWritable.Add(SourceAction); break;
            case "Action check faults": rig.Rows.FaultingWriteChecks.Add(SourceAction); break;
            case "Action deleted": rig.Rows.Rows.Remove(SourceAction, out _); break;
            case "another right": request = request with { RightId = Guid.NewGuid() }; break;
            case "Action moved": rig.Rows.PersonsAction(Guid.NewGuid()); break;
            case "right not writable": rig.MayWriteRight = false; break;
            case "outcome the type does not have": request = request with { Outcome = "Extended" }; break;
            case "renewal task": rig.Rows.Rows[TaskA] = RenewalTask(TaskA); break;
            case "closed renewal task":
                rig.Rows.Rows[TaskA] = RenewalTask(TaskA);
                rig.Task_[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
                break;
            case "sibling not writable":
                rig.Rows.Rows[SiblingB] = TaskRow(SiblingB, MemberB);
                rig.Rows.NotWritable.Add(SiblingB);
                break;
        }

        var (refusal, preview) = await rig.Rows.Service().PreviewAsync(TaskA, request, rig.Caller(), default);

        var closed = await rig.Rows.Service().CloseAsync(TaskA, new TaskCloseRequest(request.Outcome, request.RightId, request.CompletedDate, rig.TheFirst), rig.Caller(), false, "corr", default);
        preview.Should().BeNull();
        refusal.Should().BeEquivalentTo(closed.Refusal);
        if (refusal!.UniformNotFound)
            status.Should().Be(404);
        else
            (refusal.Status, refusal.ErrorCode).Should().Be((status, code));
        rig.Rows.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "408b-2: the order is the close's too: the Action before the right, the right before the renewal Task, that before 'already closed', and that before the next steps")]
    [InlineData("Action", ClosureCodes.SourceActionNotWritable)]
    [InlineData("right", ClosureCodes.RightNotWritable)]
    [InlineData("renewal", ClosureCodes.LeaveOutNotAccepted)]
    [InlineData("closed", ClosureCodes.AlreadyClosed)]
    [InlineData("recorded", ClosureCodes.LeaveOutTooLate)]
    public async Task TheFirstThatApplies_IsTheAnswer(string from, string code)
    {
        string[] all = ["Action", "right", "renewal", "closed", "recorded"];
        var rig = await ListCloseRig.CreateAsync();
        foreach (var one in all.SkipWhile(a => a != from))
        {
            switch (one)
            {
                case "Action": rig.Rows.NotWritable.Add(SourceAction); break;
                case "right": rig.MayWriteRight = false; break;
                case "renewal": rig.Rows.Rows[TaskA] = RenewalTask(TaskA); break;
                case "closed": rig.Task_[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed); break;
                case "recorded": rig.Rows.Claims.Rows[rig.Key] = (Guid.NewGuid(), Guid.NewGuid(), null!); break;
            }
        }

        (await rig.PreviewAsync()).Refusal!.ErrorCode.Should().Be(code);
    }

    [Theory(DisplayName = "408b-2: a closed Task has one answer, however it was closed")]
    [InlineData("with a list", "Completed")]
    [InlineData("without a list", "Completed")]
    [InlineData("without a list", "NotApplicable")]
    [InlineData("by a change of the row alone", "Completed")]
    public async Task AClosedTask_HasOneAnswer(string how, string outcome)
    {
        var rig = await ListCloseRig.CreateAsync();
        if (how == "by a change of the row alone")
            rig.Task_[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        else
            await rig.CloseAsync(how == "with a list" ? rig.TheFirst : null);

        (await rig.PreviewAsync(outcome)).Refusal.Should().Be(new ClosureRefusal(409, ClosureCodes.AlreadyClosed, "This Task is already closed."));
    }

    [Theory(DisplayName = "408b-2: the next steps are recorded, their key is another row's, or a person deleted them: one answer")]
    [InlineData("recorded")]
    [InlineData("held by another row")]
    [InlineData("deleted")]
    public async Task RecordedNextSteps_HaveOneAnswer(string how)
    {
        var rig = await ListCloseRig.CreateAsync();
        if (how == "deleted")
            rig.DeletedByAPerson();
        else
            rig.Rows.Claims.Rows[rig.Key] = (Guid.NewGuid(), Guid.NewGuid(), null!);
        rig.Rows.Claims.HoldersUnverified = how == "held by another row";

        (await rig.PreviewAsync()).Refusal.Should().Be(new ClosureRefusal(409, ClosureCodes.LeaveOutTooLate, "The next steps of this Task are already recorded."));
    }

    // ── What cannot be told ──

    [Theory(DisplayName = "408b-2: what cannot be told is a 503 with one text, never a refusal of the person and never an empty plan")]
    [InlineData("the Task's read")]
    [InlineData("the facts")]
    [InlineData("the open blocks")]
    [InlineData("the reasons' column")]
    [InlineData("the owner")]
    [InlineData("no signed-in user")]
    public async Task WhatCannotBeTold_IsUnavailable(string what)
    {
        var rig = await ListCloseRig.CreateAsync();
        var caller = rig.Caller();
        switch (what)
        {
            case "the Task's read": rig.Rows.FaultingReads.Add(TaskA); break;
            case "the facts": rig.Door.Fault = new TimeoutException(); break;
            case "the open blocks": rig.Door.Docket.User.OnGet = _ => throw new TimeoutException(); break;
            case "the reasons' column": rig.Door.ReasonColumn = () => throw new TimeoutException(); break;
            case "the owner": rig.Rows.RunOwner = () => throw new TimeoutException(); break;
            case "no signed-in user": caller = caller with { User = null }; break;
        }

        var (refusal, preview) = await rig.PreviewAsync(caller: caller);

        preview.Should().BeNull();
        refusal.Should().Be(new ClosureRefusal(503, ClosureCodes.LeaveOutUnavailable, "What closing this Task would bring cannot be shown now. Nothing was changed. Try again."));
    }

    // ── Whether Tasks can be left out ──

    [Theory(DisplayName = "408b-2: 'canLeaveOut' is false while the closings' switch is off, whatever the candidates' switch says, while the reasons cannot be kept and while no owner is decided; the plan is the same")]
    [InlineData("off")]
    [InlineData("the candidates' switch only")]
    [InlineData("no reasons' column")]
    [InlineData("no owner")]
    public async Task TasksCannotBeLeftOut_IsSaid(string why)
    {
        var rig = await ListCloseRig.CreateAsync();
        var open = (await rig.PreviewAsync()).Preview!;
        switch (why)
        {
            case "off": rig.Closing = rig.Door.Shut; break;
            case "the candidates' switch only": rig.Closing = rig.Door.Door; break;
            case "no reasons' column": rig.Door.ReasonColumn = () => new Dictionary<string, ColumnMetadata>(); break;
            case "no owner": rig.Rows.RunOwner = () => new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, "x", null); break;
        }

        var preview = (await rig.PreviewAsync()).Preview!;

        preview.CanLeaveOut.Should().BeFalse();
        preview.Should().BeEquivalentTo(open with { CanLeaveOut = false });
    }

    [Fact(DisplayName = "408b-2: an outcome that records no Action brings nothing, and says so: no Task, and none can be left out")]
    public async Task AnOutcomeWithoutAnAction_BringsNothing()
    {
        var rig = await ListCloseRig.CreateAsync();

        var (refusal, preview) = await rig.PreviewAsync("NotApplicable");

        refusal.Should().BeNull();
        preview.Should().BeEquivalentTo(new TaskChoicePreview(false, [], [], [], []));
        rig.Door.FactReads.Should().BeEmpty();
    }

    // ── A list belongs to the Task, the outcome and the date it was shown for ──

    [Theory(DisplayName = "408b-2: a list from the preview of another date, another outcome or another Task is refused, and nothing is closed")]
    [InlineData("date")]
    [InlineData("outcome")]
    [InlineData("Task")]
    public async Task AListOfAnotherPreview_IsRefused(string another)
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Catalog = EventOutcomeTestData.Catalog(TwoRecordAnAction, Cand.Code);
        var otherTask = Guid.Parse("40900000-0000-4000-8000-0000000000a2");
        rig.Rows.Rows[otherTask] = TaskRow(otherTask, MemberA);
        var shown = another switch
        {
            "date" => await rig.PreviewAsync(on: Today.AddDays(-3)),
            "outcome" => await rig.PreviewAsync("Waived"),
            _ => await rig.Rows.Service().PreviewAsync(otherTask, new TaskClosePreviewRequest("Completed", Right, null), rig.Caller(), default),
        };
        shown.Refusal.Should().BeNull();
        var lists = shown.Preview!.Tasks.Where(t => t.CanBeLeftOut).Select(t => new LeaveOutRequest(t.TaskId, t.DueDate, ListCloseRig.Reason)).ToList();
        lists.Should().NotBeEmpty();

        foreach (var one in lists)
            ListCloseTests.Refused(await rig.CloseAsync([one]), 409, ClosureCodes.LeaveOutNotAsPlanned);

        rig.Rows.Writes.Should().BeEmpty();
        rig.Records.Should().BeEmpty();
    }

    // ── The route ──

    [Fact(DisplayName = "408b-2: the route hands the request to the service, which this host does not have")]
    public async Task TheRoute_GoesToTheService()
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        http.Items[RulesEndpoints.CloserItemKey] = Guid.NewGuid();

        var problem = (await RulesEndpoints.PreviewClose(TaskA, new TaskClosePreviewRequest("Completed", Right, null), http, default)).Should().BeOfType<ProblemHttpResult>().Subject;

        (problem.StatusCode, problem.ProblemDetails.Extensions["errorCode"]).Should().Be((503, ClosureCodes.NotConfigured));
    }

    [Fact(DisplayName = "408b-2: a preview that faults is logged by the Task's id and the kind of the fault only")]
    public async Task AFault_IsLoggedByIdsAndCodes()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.FaultingReads.Add(TaskA);

        await rig.PreviewAsync();

        rig.Log.Text.Should().Contain(TaskA.ToString()).And.NotContain(Right.ToString()).And.NotContain(Person.ToString());
    }
}
