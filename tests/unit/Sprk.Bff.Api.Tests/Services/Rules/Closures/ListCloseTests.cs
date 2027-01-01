using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.ClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 408b-2: a close with a list, its repeats and what is left when the process ends in between. The finisher is in <see cref="TaskCloseFinisherTests"/>.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ListCloseTests
{
    // ── The close ──

    [Fact(DisplayName = "408b-2: a close with a list closes the Task, keeps the choice as the Action's own row and submits once; the close's id is in the record, in the provenance and is the run")]
    public async Task Close_WithAList_KeepsTheChoiceBeforeTheSubmit()
    {
        var rig = await ListCloseRig.CreateAsync();
        TaskChoiceRowAtSubmit(rig, out var rowWasThere);

        var result = await rig.CloseAsync(rig.TheFirst);

        result.Refusal.Should().BeNull();
        result.Value!.Completion.Should().Be("Enqueued");
        var record = rig.Records.Should().ContainSingle().Subject;
        record.Should().Match<RunCloseChoice>(r => r.Started && r.Tries == 0 && r.Ended == null && !r.Listed && r.TaskId == TaskA && r.ClosedBy == Person && r.PlannedActionId == rig.Planned);
        rig.CloseIdOnTheTask.Should().Be(record.CloseId);
        rig.Task_[EngineEventColumns.RunId].Should().Be(record.CloseId.ToString("D"));
        await rig.ShouldLeaveOutTheFirstAsync();
        var choice = (await rig.ChoiceRowAsync())!;
        choice.ChosenBy.Should().Be(Person, "the person is the caller the server resolved");
        choice.ChosenAt.Should().Be(record.ChosenAt);
        rig.Rows.Submitted.Should().ContainSingle();
        rowWasThere().Should().BeTrue("the choice row is written before the submit");
        rig.Rows.Transactions.Should().Be(1, "the Task and its record are one write");
        rig.Log.Text.Should().NotContain(CompletionCodes.CloseRecordGone);
    }

    [Theory(DisplayName = "408b-2: a close without a list, or with an empty one, writes what it wrote before: no record, no close id, no question for the right")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Close_WithoutAList_IsAsBefore(bool empty)
    {
        var rig = await ListCloseRig.CreateAsync();

        var result = await rig.CloseAsync(empty ? [] : null);

        result.Value!.Completion.Should().Be("Enqueued");
        rig.Rows.ConfirmRuns.Should().BeEmpty();
        rig.CloseIdOnTheTask.Should().BeNull();
        ((string)rig.Task_[EngineEventColumns.FieldProvenance]).Should().NotContain("closeId");
        rig.Task_[EngineEventColumns.RunId].Should().Be(ClosureRunId.For(TaskA, CompletionOutcomeChoice.Of(Spaarke.Rules.Model.ContentCompletionOutcome.Completed)).ToString("D"));
        rig.Asked.Should().BeEmpty();
        rig.Door.FactReads.Should().BeEmpty("no plan is made");
    }

    [Theory(DisplayName = "408b-2: while the closings' own switch is off a list is refused whatever it names, before any read; the candidates' switch does not open it")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Close_WhileTheClosingSwitchIsOff_RefusesAList(bool candidatesOpen)
    {
        TaskChoiceDoor.ClosingAcceptsAList.Should().BeFalse();
        var rig = await ListCloseRig.CreateAsync();
        rig.Closing = candidatesOpen ? rig.Door.Door : rig.Door.Shut;
        rig.Rows.FaultingReads.Add(TaskA);

        foreach (var list in new IReadOnlyList<LeaveOutRequest>[] { rig.TheFirst, [null!] })
            Refused(await rig.CloseAsync(list), 422, ClosureCodes.LeaveOutNotAvailable);
        rig.Rows.WriteChecks.Should().BeEmpty();
        rig.Rows.Writes.Should().BeEmpty();
        (await rig.Door.Closing.CheckAsync(rig.TheFirst, new Spaarke.Rules.Evaluation.EvaluationAction { ActionId = rig.Planned.ToString("D"), TypeCode = Cand.Code, BaseDate = new(2027, 1, 20) },
            Right, Cand.User(), Person, CancellationToken.None)).Outcome.Should().Be(TaskChoiceDoorOutcome.NotAvailable, "and the closings' switch does not open the candidates' door");
    }

    [Fact(DisplayName = "408b-2: a list needs the caller's Write on the right, asked after the Action and before anything is written")]
    public async Task Close_WithoutWriteOnTheRight_IsRefused()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.MayWriteRight = false;

        Refused(await rig.CloseAsync(rig.TheFirst), 403, ClosureCodes.RightNotWritable);
        rig.Asked.Should().Equal(Right);
        rig.Rows.WriteChecks.Should().Equal(SourceAction);
        NothingWritten(rig);

        rig.Rows.NotWritable.Add(SourceAction);
        Refused(await rig.CloseAsync(rig.TheFirst), 403, ClosureCodes.SourceActionNotWritable);
        rig.Asked.Should().HaveCount(1, "the Action comes first");
    }

    [Fact(DisplayName = "408b-2: a bulk close refuses a list after the caller's rights on the Action")]
    public async Task Bulk_RefusesAList_AfterTheRights()
    {
        var rig = await ListCloseRig.CreateAsync();
        Refused(await rig.CloseAsync(rig.TheFirst, bulk: true), 400, ClosureCodes.LeaveOutNotAccepted);
        rig.Rows.NotWritable.Add(SourceAction);
        Refused(await rig.CloseAsync(rig.TheFirst, bulk: true), 403, ClosureCodes.SourceActionNotWritable);
        NothingWritten(rig);
    }

    [Fact(DisplayName = "408b-2: a confirmation refuses a list after the caller's rights on the Action")]
    public async Task Confirm_RefusesAList_AfterTheRights()
    {
        var rig = new ClosureTestRig();
        rig.Rows[HeldItem] = HeldRow(HeldItem, HeldMember);
        var request = ConfirmRequest() with { LeaveOut = [new LeaveOutRequest("t", "2027-01-01")] };
        (await rig.Service().ConfirmAsync(HeldItem, request, rig.Caller(), default)).Refusal!.ErrorCode.Should().Be(ClosureCodes.LeaveOutNotAccepted);
        rig.NotWritable.Add(SourceAction);
        (await rig.Service().ConfirmAsync(HeldItem, request, rig.Caller(), default)).Refusal!.ErrorCode.Should().Be(ClosureCodes.SourceActionNotWritable);
        rig.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "408b-2: a list for a Task with a renewal period is refused whatever the outcome, and also when the Task is closed already")]
    [InlineData("Completed")]
    [InlineData("NotApplicable")]
    public async Task Close_OfARenewalTask_RefusesAList(string outcome)
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Rows[TaskA] = RenewalTask(TaskA);

        var result = await rig.Rows.Service().CloseAsync(TaskA, new TaskCloseRequest(outcome, Right, Today, rig.TheFirst), rig.Caller(), bulk: false, "corr", default);

        Refused(result, 400, ClosureCodes.LeaveOutNotAccepted);
        NothingWritten(rig);
    }

    [Theory(DisplayName = "408b-2: a list the plan does not take is refused before the Task is closed")]
    [InlineData("unknown", 409, ClosureCodes.LeaveOutNotAsPlanned)]
    [InlineData("twice", 400, ClosureCodes.LeaveOutDuplicate)]
    [InlineData("malformed", 400, ClosureCodes.LeaveOutInvalid)]
    [InlineData("no facts", 503, ClosureCodes.LeaveOutUnavailable)]
    [InlineData("reason column", 422, ClosureCodes.LeaveOutNotAvailable)]
    public async Task Close_AListThatIsNotTaken_ClosesNothing(string what, int status, string code)
    {
        var rig = await ListCloseRig.CreateAsync();
        var list = what switch
        {
            "unknown" => [rig.TheFirst[0] with { TaskId = "sha256:other" }],
            "twice" => [rig.TheFirst[0], rig.TheFirst[0]],
            "malformed" => [null!],
            _ => rig.TheFirst,
        };
        if (what == "no facts")
            rig.Door.Fault = new TimeoutException();
        if (what == "reason column")
            rig.Door.ReasonColumn = () => new Dictionary<string, Spaarke.Dataverse.ColumnMetadata>();

        Refused(await rig.CloseAsync(list), status, code);
        NothingWritten(rig);
    }

    [Theory(DisplayName = "408b-2: a record that cannot be kept closes nothing: the reasons' column is missing, its create fails")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Close_WhoseRecordIsNotKept_ClosesNothing(bool createFails)
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.ReasonColumnSecured = createFails;
        rig.Rows.FailRunCreate = _ => createFails;

        Refused(await rig.CloseAsync(rig.TheFirst), 503, ClosureCodes.LeaveOutUnavailable);
        NothingWritten(rig);
    }

    [Theory(DisplayName = "408b-2: when the completion Action is recorded, its key is another row's, or a person deleted it, a list is refused with one text and nothing is written")]
    [InlineData("recorded")]
    [InlineData("held by another row")]
    [InlineData("deleted")]
    public async Task Close_WithAList_WhenTheActionIsRecorded_IsRefused(string how)
    {
        var rig = await ListCloseRig.CreateAsync();
        if (how == "deleted")
            rig.DeletedByAPerson();
        else
            rig.Rows.Claims.Rows[rig.Key] = (Guid.NewGuid(), Guid.NewGuid(), null!);
        if (how == "held by another row")
            rig.Rows.Claims.HoldersUnverified = true;

        var result = await rig.CloseAsync(rig.TheFirst);

        Refused(result, 409, ClosureCodes.LeaveOutTooLate);
        result.Refusal!.Detail.Should().Be("The next steps of this Task are already recorded. The Task was not closed.");
        NothingWritten(rig);
    }

    // ── The same Task closed twice on one day ──

    [Fact(DisplayName = "408b-2: the same person closes the Task twice on one day, each with a list, the first interrupted before its Action: two records, and only the second's choice is used")]
    public async Task TwoCloses_WithLists_EachHasItsOwnRecord()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.CloseAsync(rig.TheFirst);
        rig.Reopen();
        rig.Rows.Claims.FailCreates = false;

        (await rig.CloseAsync([OpenChoiceDoor.Ask(rig.Tasks[1])])).Value.Should().NotBeNull();

        rig.Records.Select(r => r.CloseId).Should().HaveCount(2).And.OnlyHaveUniqueItems();
        rig.Records.Single(r => r.Started).CloseId.Should().Be(rig.CloseIdOnTheTask!.Value);
        (await rig.ChoiceRowAsync())!.Tasks.Should().ContainSingle().Which.MemberKey.Should().Be(rig.Tasks[1].MemberKey);
        rig.Rows.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "408b-2: closed with a list, opened again and closed without one on the same day: the second close has no close id, and the first one's record is not used or changed")]
    public async Task TwoCloses_TheSecondWithoutAList_LeavesNothingOut()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.CloseAsync(rig.TheFirst);
        var first = rig.Records.Single();
        rig.Reopen();
        rig.Rows.Claims.FailCreates = false;

        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");

        rig.CloseIdOnTheTask.Should().BeNull();
        (await rig.ChoiceRowAsync()).Should().BeNull("all Tasks are created");
        rig.Records.Single().Should().BeEquivalentTo(first);
    }

    [Fact(DisplayName = "408b-2: once the Action is recorded and evaluated, the Task opened again can be closed without a list and not with another one")]
    public async Task TwoCloses_AfterTheActionIsRecorded()
    {
        var rig = await ListCloseRig.CreateAsync();
        await rig.CloseAsync(rig.TheFirst);
        TaskCloseFinisherTests.StartRun(rig);
        rig.Reopen();

        Refused(await rig.CloseAsync([OpenChoiceDoor.Ask(rig.Tasks[1])]), 409, ClosureCodes.LeaveOutTooLate);
        rig.Records.Should().ContainSingle();
        (await rig.CloseAsync(null)).Value.Should().NotBeNull();
        await rig.ShouldLeaveOutTheFirstAsync();
    }

    // ── The Task's marks, edited ──

    [Theory(DisplayName = "408b-2: an edit of the Task's provenance can only make the choice not count, never one count")]
    [InlineData("removed")]
    [InlineData("changed")]
    [InlineData("malformed")]
    public async Task EditedMark_TheChoiceDoesNotCount(string edit)
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.CloseAsync(rig.TheFirst);
        rig.Rows.Claims.FailCreates = false;
        var id = rig.CloseIdOnTheTask!.Value.ToString("D");
        rig.Provenance(text => edit switch
        {
            "removed" => text.Replace($",\"closeId\":\"{id}\"", string.Empty, StringComparison.Ordinal),
            "changed" => text.Replace(id, Guid.NewGuid().ToString("D"), StringComparison.Ordinal),
            _ => text.Replace(id, "x", StringComparison.Ordinal),
        });

        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");

        (await rig.ChoiceRowAsync()).Should().BeNull("every Task is created");
        rig.Records.Single().Started.Should().BeFalse();
        (await rig.FinishAsync()).Should().Match<TaskCloseFinishRun>(r => r.Stopped == 1 && r.Listed == 1);
        rig.Records.Single().Should().Match<RunCloseChoice>(r => r.Listed && r.Ended == CloseFinishCodes.MarksApart);
    }

    [Fact(DisplayName = "408b-2: the close id stays and somebody makes the close another person's: the choice does not count, every Task is created, and the record is on the list")]
    public async Task TheCloserIsAnother_TheChoiceDoesNotCount()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.CloseAsync(rig.TheFirst);
        rig.Rows.Claims.FailCreates = false;
        rig.Provenance(text => text.Replace(ClosureTestRig.Person.ToString("D"), ListCloseRig.Other.ToString("D"), StringComparison.Ordinal));
        rig.CloseIdOnTheTask.Should().Be(rig.Records.Single().CloseId);

        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");

        (await rig.ChoiceRowAsync()).Should().BeNull();
        rig.Records.Single().Should().Match<RunCloseChoice>(r => r.Started && r.Listed && r.Ended == TaskChoiceNotUsed.NotTrusted);
    }

    [Fact(DisplayName = "408b-2: the id of another close, written into the provenance of a close without a list, makes nothing count")]
    public async Task ForgedMark_MakesNoChoiceCount()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.CloseAsync(rig.TheFirst);
        var id = rig.CloseIdOnTheTask!.Value;
        rig.Reopen();
        await rig.CloseAsync(null);
        rig.Provenance(text => text.Replace("\"closedBy\"", $"\"closeId\":\"{id:D}\",\"closedBy\"", StringComparison.Ordinal));
        rig.CloseIdOnTheTask.Should().Be(id);
        rig.Rows.Claims.FailCreates = false;

        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");

        (await rig.ChoiceRowAsync()).Should().BeNull();
    }

    [Theory(DisplayName = "408b-2: a record that a person changed is not used: every Task is created, and it is not written")]
    [InlineData("modifiedby")]
    [InlineData("createdby")]
    public async Task ARecordThatIsNotTrusted_IsNotUsed(string column)
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.CloseAsync(rig.TheFirst);
        rig.Rows.Claims.FailCreates = false;
        rig.RowOf(rig.Records.Single())[column] = new EntityReference("systemuser", Person);

        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");

        (await rig.ChoiceRowAsync()).Should().BeNull();
        rig.Records.Single().Started.Should().BeFalse();
        rig.Log.Text.Should().Contain("is not used");
        if (column == "modifiedby")
            (await rig.Rows.Runs().CloseChoiceCasesAsync(default)).LeftOut.Should().BeTrue("the list says that something is missing in it");
        rig.Log.Text.Should().NotContain(CompletionCodes.CloseRecordGone, "the record is there");
    }

    [Fact(DisplayName = "408b-2: the record of the close is deleted before the submit: a repeat creates every Task and says so in the log, once, with a code of its own and ids only")]
    public async Task TheRecordIsDeleted_ARepeatCreatesEveryTask()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.CloseAsync(rig.TheFirst);
        rig.Rows.Claims.FailCreates = false;
        rig.Rows.ConfirmRuns.Clear();
        var closeId = rig.CloseIdOnTheTask!.Value;

        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");

        (await rig.ChoiceRowAsync()).Should().BeNull();
        rig.Rows.Submitted.Should().ContainSingle();
        var lines = rig.Log.Text.Split('\n').Where(l => l.Contains(CompletionCodes.CloseRecordGone, StringComparison.Ordinal)).ToList();
        lines.Should().ContainSingle().Which.Should().Contain(TaskA.ToString()).And.Contain(closeId.ToString()).And.Contain(rig.ActionId!.Value.ToString())
            .And.NotContain(Person.ToString()).And.NotContain(Right.ToString());
    }

    [Fact(DisplayName = "408b-2: a read of the close's record that is refused is no record that is gone: nothing is recorded or submitted, and the log does not say it")]
    public async Task TheRecordIsNotRead_IsNotGone()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.CloseAsync(rig.TheFirst);
        rig.Rows.Claims.FailCreates = false;
        rig.RecordReadsFault = true;
        rig.Rows.RunReadFault = new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220) }, "no privilege");

        Refused(await rig.CloseAsync(null), 503, ClosureCodes.CompletionNotEnqueued);

        rig.ActionId.Should().BeNull();
        rig.Rows.Submitted.Should().BeEmpty();
        rig.Log.Text.Should().NotContain(CompletionCodes.CloseRecordGone);
    }

    // ── The process ends after each step ──

    /// <summary>Lets the close end after the step <paramref name="after"/>, by a fault of the next one.</summary>
    internal static void EndAfter(ListCloseRig rig, string after)
    {
        rig.Rows.Claims.FailCreates = after == "the close";
        rig.Rows.FailRunCreate = row => after == "the claim" && !row.GetAttributeValue<string>(RunRecorder.NameColumn).StartsWith(RunRecorder.CloseChoiceNamePrefix, StringComparison.Ordinal);
        rig.Rows.FailJobs = after == "the choice row";
        rig.Rows.RunUpdateFault = after == "the submit" ? new TimeoutException() : null;
    }

    [Theory(DisplayName = "408b-2: wherever the process ends after the close, a repeat by the same or another person, in bulk or not, finishes it with the first close's choice: one Action, one run")]
    [InlineData("the close", "same")]
    [InlineData("the claim", "same")]
    [InlineData("the claim", "other")]
    [InlineData("the claim", "bulk")]
    [InlineData("the choice row", "same")]
    [InlineData("the choice row", "other")]
    [InlineData("the submit", "same")]
    [InlineData("the submit", "bulk")]
    public async Task AfterAnEnd_ARepeatFinishes(string after, string who)
    {
        var rig = await ListCloseRig.CreateAsync();
        EndAfter(rig, after);
        var first = await rig.CloseAsync(rig.TheFirst);
        if (after == "the submit")
            first.Value!.Completion.Should().Be("Enqueued");
        else
            Refused(first, 503, ClosureCodes.CompletionNotEnqueued);
        rig.Records.Single().Started.Should().BeFalse("it is only written after the submit");
        rig.Rows.Submitted.Should().HaveCount(after == "the submit" ? 1 : 0);
        EndAfter(rig, "nothing");

        var again = await rig.CloseAsync(null, who == "other" ? ListCloseRig.Other : null, bulk: who == "bulk");

        again.Value!.Repeated.Should().BeTrue();
        again.Value.Completion.Should().Be("Enqueued");
        await rig.ShouldLeaveOutTheFirstAsync();
        (await rig.ChoiceRowAsync())!.ChosenBy.Should().Be(Person);
        rig.Records.Single().Started.Should().BeTrue();
        rig.Rows.Claims.Rows.Should().ContainSingle();
        rig.Rows.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    [Fact(DisplayName = "408b-2 must-fire: a close that was submitted and not evaluated yet is repeated without a list: what was left out still counts")]
    public async Task ASubmittedClose_Repeated_KeepsItsChoice()
    {
        var rig = await ListCloseRig.CreateAsync();
        await rig.CloseAsync(rig.TheFirst);
        rig.Records.Single().Started.Should().BeTrue();

        (await rig.CloseAsync(null)).Value!.Repeated.Should().BeTrue();

        await rig.ShouldLeaveOutTheFirstAsync();
    }

    [Theory(DisplayName = "408b-2: while the record cannot be read, or the choice row is not kept, nothing is submitted, whoever asks, and nobody is told why")]
    [InlineData("record", null)]
    [InlineData("row", null)]
    [InlineData("record", "other")]
    [InlineData("row", "other")]
    public async Task WhileTheChoiceIsNotKept_NothingIsSubmitted(string fault, string? who)
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.CloseAsync(rig.TheFirst);
        rig.Rows.Claims.FailCreates = false;
        rig.RecordReadsFault = fault == "record";
        rig.Rows.FailRunCreate = _ => fault == "row";

        var again = await rig.CloseAsync(null, who is null ? null : ListCloseRig.Other);

        Refused(again, 503, ClosureCodes.CompletionNotEnqueued);
        again.Refusal!.ReasonCode.Should().BeNull();
        rig.Rows.Submitted.Should().BeEmpty();
        rig.ActionId.HasValue.Should().Be(fault == "row", "an unreadable record is known before the claim");
    }

    [Theory(DisplayName = "408b-2: a list for a Task that is closed already with the same outcome has one answer, whoever closed it and however, and whatever the list says; nothing is recorded or changed")]
    [InlineData("with a list")]
    [InlineData("with a list, by another person")]
    [InlineData("with a list, interrupted")]
    [InlineData("without a list")]
    [InlineData("without a list, by another person")]
    [InlineData("by a change of the row alone")]
    public async Task ARepeatWithAList_HasOneAnswer(string how)
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = how.EndsWith("interrupted", StringComparison.Ordinal);
        if (how == "by a change of the row alone")
        {
            rig.Task_[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
            rig.Task_[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(EventStatusCode.Completed));
            rig.Task_[EngineEventColumns.CompletionOutcome] = new OptionSetValue(CompletionOutcomeChoice.Of(Spaarke.Rules.Model.ContentCompletionOutcome.Completed));
        }
        else
        {
            await rig.CloseAsync(how.StartsWith("with a list", StringComparison.Ordinal) ? rig.TheFirst : null, how.EndsWith("another person", StringComparison.Ordinal) ? ListCloseRig.Other : null);
        }

        rig.Rows.Claims.FailCreates = false;
        rig.Asked.Clear();
        var (submitted, writes, runs, claims) = (rig.Rows.Submitted.Count, rig.Rows.Writes.Count, rig.Rows.ConfirmRuns.Count, rig.Rows.Claims.Rows.Count);

        foreach (var (list, on) in new (IReadOnlyList<LeaveOutRequest>, DateOnly?)[] { (rig.TheFirst, null), ([OpenChoiceDoor.Ask(rig.Tasks[1])], Today.AddDays(-1)), ([null!], null) })
        {
            var again = await rig.CloseAsync(list, on: on);

            again.Value.Should().BeNull();
            again.Refusal.Should().Be(new ClosureRefusal(409, "rules.closure.leave_out_already_closed", "This Task was already closed, so this selection changed nothing."));
        }

        rig.Asked.Should().Equal([Right, Right, Right], "the rights of a first close with a list come first");
        (rig.Rows.Submitted.Count, rig.Rows.Writes.Count, rig.Rows.ConfirmRuns.Count, rig.Rows.Claims.Rows.Count).Should().Be((submitted, writes, runs, claims));
    }

    [Fact(DisplayName = "408b-2: a list for a closed Task: without Write on the right, or on the Action, the refusal is that of an open Task; with another outcome it is the one of a close without a list; while the switch is off nothing is read")]
    public async Task ARepeatWithAList_NeedsTheSameRights()
    {
        var open = await ListCloseRig.CreateAsync();
        var closed = await ListCloseRig.CreateAsync();
        await closed.CloseAsync(closed.TheFirst);
        var other = new TaskCloseRequest("NotApplicable", Right, null);

        var withAList = await closed.Rows.Service().CloseAsync(TaskA, other with { LeaveOut = closed.TheFirst }, closed.Caller(), false, "corr", default);
        withAList.Refusal.Should().BeEquivalentTo((await closed.Rows.Service().CloseAsync(TaskA, other, closed.Caller(), false, "corr", default)).Refusal);
        withAList.Refusal!.ErrorCode.Should().Be(ClosureCodes.AlreadyClosed);

        (open.MayWriteRight, closed.MayWriteRight) = (false, false);
        var noRight = await closed.CloseAsync(closed.TheFirst);
        Refused(noRight, 403, ClosureCodes.RightNotWritable);
        noRight.Refusal.Should().BeEquivalentTo((await open.CloseAsync(open.TheFirst)).Refusal);

        open.Rows.NotWritable.Add(SourceAction);
        closed.Rows.NotWritable.Add(SourceAction);
        var noAction = await closed.CloseAsync(closed.TheFirst);
        Refused(noAction, 403, ClosureCodes.SourceActionNotWritable);
        noAction.Refusal.Should().BeEquivalentTo((await open.CloseAsync(open.TheFirst)).Refusal);

        closed.Closing = closed.Door.Shut;
        closed.Rows.FaultingReads.Add(TaskA);
        Refused(await closed.CloseAsync(closed.TheFirst), 422, ClosureCodes.LeaveOutNotAvailable);
    }

    [Fact(DisplayName = "408b-2: the answer of a repeat is word for word the one of a close without a list")]
    public async Task ARepeat_SaysNothingOfTheChoice()
    {
        var answers = new List<object?>();
        foreach (var withList in new[] { true, false })
        {
            var rig = await ListCloseRig.CreateAsync();
            await rig.CloseAsync(withList ? rig.TheFirst : null);
            var again = await rig.CloseAsync(null, ListCloseRig.Other);
            answers.Add(again.Value! with { CompletionActionId = null });
        }

        answers[0].Should().Be(answers[1]);
    }

    [Fact(DisplayName = "408b-2: somebody changed the recorded Action before its evaluation was submitted: nothing is submitted, the record is not 'started' and is on the list")]
    public async Task AnActionThatIsNotResumed_IsListed()
    {
        var rig = await ListCloseRig.CreateAsync();
        EndAfter(rig, "the claim");
        await rig.CloseAsync(rig.TheFirst);
        EndAfter(rig, "nothing");
        rig.Rows.Claims.NotResumable = true;

        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("AlreadyRecorded");

        rig.Rows.Submitted.Should().BeEmpty();
        rig.Records.Single().Should().Match<RunCloseChoice>(r => !r.Started && r.Listed && r.Ended == TaskChoiceNotUsed.AlreadyRecorded);
        var listed = await rig.Rows.Runs().CloseChoiceCasesAsync(default);
        listed.Closes.Should().ContainSingle();
        listed.LeftOut.Should().BeFalse();
    }

    [Theory(DisplayName = "405o: a listed record that somebody else gave another name is not shown, and the list says that something is missing in it; another run that somebody else changed is not missed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AListedRecord_UnderAnotherName(bool isTheRecord)
    {
        var rig = await ListCloseRig.CreateAsync();
        EndAfter(rig, "the claim");
        await rig.CloseAsync(rig.TheFirst);
        EndAfter(rig, "nothing");
        rig.Rows.Claims.NotResumable = true;
        await rig.CloseAsync(null);
        rig.Records.Single().Listed.Should().BeTrue("the test's premise");
        var row = rig.RowOf(rig.Records.Single());
        if (!isTheRecord)
        {
            var run = new Entity(row.LogicalName, Guid.NewGuid());
            foreach (var (column, value) in row.Attributes)
                run[column] = value;
            run[RunRecorder.CorrelationColumn] = Guid.NewGuid().ToString("N");
            run[RunRecorder.ResultColumn] = "{}";
            rig.Rows.ConfirmRuns[run.Id] = row = run;
        }

        (row[RunRecorder.NameColumn], row["modifiedby"]) = ("another name", new EntityReference("systemuser", Person));

        var listed = await rig.Rows.Runs().CloseChoiceCasesAsync(default);

        (listed.Closes.Count, listed.LeftOut).Should().Be(isTheRecord ? (0, true) : (1, false));
    }

    [Fact(DisplayName = "408b-2 must-fire: every listed close is read, a page after the other")]
    public async Task ListedCloses_AreReadPageByPage()
    {
        var rig = await ListCloseRig.CreateAsync();
        EndAfter(rig, "the claim");
        await rig.CloseAsync(rig.TheFirst);
        EndAfter(rig, "nothing");
        rig.Rows.Claims.NotResumable = true;
        await rig.CloseAsync(null);
        var first = rig.Records.Single().CloseId;
        var row = rig.Rows.ConfirmRuns[RunRecorder.CloseChoiceRunIdFor(first)];
        for (var i = 1; i <= RunRecorder.MaxCloseFinishRows; i++)
        {
            var close = new Guid(i, 0, 0, new byte[8]);
            var id = RunRecorder.CloseChoiceRunIdFor(close);
            var copy = new Entity(row.LogicalName, id) { RowVersion = row.RowVersion };
            foreach (var (column, value) in row.Attributes)
                copy[column] = value is string text ? WithId(WithId(text, first, close), row.Id, id) : value;
            rig.Rows.ConfirmRuns[id] = copy;
        }

        var listed = await rig.Rows.Runs().CloseChoiceCasesAsync(default);

        listed.Closes.Select(c => c.Choice.CloseId).Distinct().Should().HaveCount(RunRecorder.MaxCloseFinishRows + 1);
        listed.LeftOut.Should().BeFalse();

        static string WithId(string text, Guid from, Guid to) => text.Replace(from.ToString("D"), to.ToString("D")).Replace(from.ToString("N"), to.ToString("N"));
    }

    [Fact(DisplayName = "408b-2: the Action has another choice row than the close's: it stands, the evaluation is submitted and the record is on the list")]
    public async Task AnotherChoiceRow_Stands_AndIsListed()
    {
        var rig = await ListCloseRig.CreateAsync();
        EndAfter(rig, "the claim");
        await rig.CloseAsync(rig.TheFirst);
        EndAfter(rig, "nothing");
        var second = TaskChoiceEntryOf(rig, 1);
        (await rig.Rows.Runs().RecordTaskChoiceOfActionAsync(rig.ActionId!.Value, Right, Cand.Code, Person, [second], default)).Should().Be(TaskChoiceWriteOutcome.Stored);

        await rig.CloseAsync(null);

        rig.Rows.Submitted.Should().ContainSingle();
        rig.Records.Single().Should().Match<RunCloseChoice>(r => r.Started && r.Listed && r.Ended == TaskChoiceNotUsed.OtherChoice);
    }

    [Fact(DisplayName = "408b-2: the reason goes into the secured column only, and is copied with the choice row's create; no log and no answer has it")]
    public async Task TheReason_IsInTheSecuredColumnOnly()
    {
        var rig = await ListCloseRig.CreateAsync();
        var result = await rig.CloseAsync(rig.TheFirst);

        foreach (var row in rig.Rows.ConfirmRuns.Values)
        {
            row.GetAttributeValue<string>(TaskChoiceReasons.Column).Should().Contain(ListCloseRig.Reason);
            row.GetAttributeValue<string>("sprk_result").Should().NotContain(ListCloseRig.Reason);
        }

        rig.Rows.ConfirmRuns.Should().HaveCount(2);
        rig.Log.Text.Should().NotContain(ListCloseRig.Reason);
        System.Text.Json.JsonSerializer.Serialize(result.Value).Should().NotContain(ListCloseRig.Reason);
    }

    private static Spaarke.Rules.Evaluation.TaskChoiceEntry TaskChoiceEntryOf(ListCloseRig rig, int index) => new()
    {
        RuleKey = rig.Tasks[index].Rule.RuleKey,
        RuleVersion = rig.Tasks[index].Rule.Version,
        BlockId = rig.BlockOf(rig.ActionId!.Value, index),
        MemberKey = rig.Tasks[index].MemberKey,
        RightId = Right.ToString("D"),
        SeenDueDate = rig.Tasks[index].DueDate!.Value,
    };

    private static void TaskChoiceRowAtSubmit(ListCloseRig rig, out Func<bool> wasThere)
    {
        var there = false;
        rig.Rows.OnSubmit = () => there = rig.Rows.ConfirmRuns.Values.Any(r => RulesRunState.TryParse(r.GetAttributeValue<string>("sprk_result"))?.TaskChoice is not null);
        wasThere = () => there;
    }

    internal static void Refused(ClosureResult result, int status, string code)
    {
        result.Value.Should().BeNull();
        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((status, code));
    }

    private static void NothingWritten(ListCloseRig rig)
    {
        rig.Rows.Writes.Should().BeEmpty();
        rig.Rows.Transactions.Should().Be(0);
        rig.Records.Should().BeEmpty();
        rig.Rows.Submitted.Should().BeEmpty();
    }
}
