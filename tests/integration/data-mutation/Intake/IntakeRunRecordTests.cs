using System.Data;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Xunit;
using RunRecords = Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-ai-platform-consolidation-r1 task 063g: what an intake run writes to the run record (<c>sprk_playbookrun</c>) and when, and that
/// the run itself is the same with and without it. Real handler, store, approval service and recorder (<see cref="IntakeRunRecordTestBed"/>).
/// </summary>
/// <remarks>Maintain-class (ADR-038, write path): the record decides what a person is later told about a run.</remarks>
public sealed class IntakeRunRecordTests
{
    private static readonly Guid Person = IntakeRunRecordTestBed.Person;
    private static readonly Guid SecondDocument = Guid.Parse("063f0000-0000-4000-8000-0000000000d2");
    private static readonly Guid ThirdDocument = Guid.Parse("063f0000-0000-4000-8000-0000000000d3");

    // ---- Whole runs ---------------------------------------------------------------------------------------------------------------------

    /// <summary>Every way a run goes through the places that record: the start, and each end.</summary>
    public enum Scenario
    {
        Approved,
        Triage,
        NothingToReturn,
        Rejected,
        EngineFailed,
        EngineFailFinishedLater,
        RequestGone,
        NotAnIntakeRequest,
        Held,
        HoldStands,
        StoppedAfterReceive,
    }

    public static TheoryData<Scenario> Scenarios() => new(Enum.GetValues<Scenario>());

    public static TheoryData<Scenario, Recording> ScenariosWithABrokenRecord()
    {
        var data = new TheoryData<Scenario, Recording>();
        foreach (var scenario in Enum.GetValues<Scenario>())
        {
            data.Add(scenario, Recording.Throwing);
            data.Add(scenario, Recording.Hanging);
        }

        return data;
    }

    private static async Task<IntakeRunRecordTestBed> PlayAsync(Scenario scenario, Recording recording, Action<IntakeRunRecordTestBed>? arrange = null)
    {
        var bed = new IntakeRunRecordTestBed(recording, Person);
        switch (scenario)
        {
            case Scenario.Triage:
                bed.Approval.SetRequestColumn(IntakeRunStore.RequestType, new OptionSetValue(100000002)); // no harness handles it
                break;
            case Scenario.NothingToReturn:
                bed.Bed.Harness.ResultOf = (_, _) => new IntakeHarnessPersistResult { ApprovalRequired = false, NothingToReturn = true };
                break;
            case Scenario.EngineFailed or Scenario.EngineFailFinishedLater or Scenario.RequestGone or Scenario.HoldStands:
                bed.UseEngineSteps();
                break;
            case Scenario.NotAnIntakeRequest:
                bed.Approval.SetRequestColumn(IntakeRunStore.RequestIntakeStage, null);
                break;
            case Scenario.Held:
                bed.Bed.Door.HoldWith = "intake.return_held";
                break;
        }

        await bed.CreateRunAsync();
        arrange?.Invoke(bed);
        using var stop = new CancellationTokenSource();
        if (scenario == Scenario.StoppedAfterReceive)
        {
            bed.Bed.Dataverse.RunWriteHook = (state, _) =>
            {
                if (state.IsCompleted(IntakeRunStage.Receive))
                {
                    stop.Cancel();
                }

                return null;
            };
            bed.Bed.TextReader
                .Setup(r => r.ReadTextAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid _, CancellationToken ct) => ct.IsCancellationRequested ? Task.FromCanceled<string?>(ct) : Task.FromResult<string?>("text"));
        }

        await bed.DeliverAsync(ct: stop.Token);
        bed.Bed.Time.Advance(TimeSpan.FromMinutes(10));
        switch (scenario)
        {
            case Scenario.Approved or Scenario.Held:
                await bed.DecideAsync(approve: true);
                await bed.DeliverAsync();
                break;
            case Scenario.Rejected:
                await bed.DecideAsync(approve: false);
                break;
            case Scenario.EngineFailed:
                await bed.StopAsync();
                break;
            case Scenario.EngineFailFinishedLater:
                AnswerTriageTriggers(bed, () => false);
                await bed.StopAsync();
                AnswerTriageTriggers(bed, () => true);
                await bed.FinishFailAsync();
                break;
            case Scenario.RequestGone:
                bed.Approval.SetRequestColumn(IntakeRunStore.RequestIntakeStage, null);
                await bed.DeliverAsync();
                break;
            case Scenario.HoldStands:
                TouchTheHoldWhenTheTriageTriggerIsSent(bed);
                await bed.StopAsync();
                break;
        }

        return bed;
    }

    private static void AnswerTriageTriggers(IntakeRunRecordTestBed bed, Func<bool> queued) =>
        bed.Bed.Signals
            .Setup(s => s.EnqueueAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(queued);

    /// <summary>Someone else holds the run for another reason between the two halves of a fail: after its fence, before its terminal write.</summary>
    private static void TouchTheHoldWhenTheTriageTriggerIsSent(IntakeRunRecordTestBed bed) =>
        AnswerTriageTriggers(bed, () =>
        {
            bed.ChangeRun(s => s.Held = s.Held! with { Code = "intake.another_hold" });
            return true;
        });

    [Theory(DisplayName = "063g off: with records of intake runs switched off, every Dataverse call and everything people and the queue see is, in order, what it is without a recorder")]
    [MemberData(nameof(Scenarios))]
    public async Task WholeRun_RecordsSwitchedOff_IsTheRunWithoutARecorder(Scenario scenario)
    {
        var without = await PlayAsync(scenario, Recording.NoRecorder);
        var off = await PlayAsync(scenario, Recording.Off);

        off.Trace(withoutRecord: false).Should().Equal(without.Trace(withoutRecord: false));
        off.RecorderCalls.Should().BeEmpty();
        off.Asked.Should().BeEmpty();
        off.Record().Should().BeNull();
    }

    [Theory(DisplayName = "063g on: recording adds its own reads and writes and changes no other call, its order, a mail, a job, a trigger or an answer")]
    [MemberData(nameof(Scenarios))]
    public async Task WholeRun_Recorded_IsOtherwiseTheRunWithoutARecorder(Scenario scenario)
    {
        var without = await PlayAsync(scenario, Recording.NoRecorder);
        var on = await PlayAsync(scenario, Recording.On);

        on.Trace(withoutRecord: true).Should().Equal(without.Trace(withoutRecord: true));
        on.RecorderLogs.Entries.Should().BeEmpty();
    }

    [Theory(DisplayName = "063g broken: when every call made for the record throws, or never answers, the run is the run without a recorder")]
    [MemberData(nameof(ScenariosWithABrokenRecord))]
    public async Task WholeRun_TheRecordThrowsOrHangs_IsTheRunWithoutARecorder(Scenario scenario, Recording recording)
    {
        var without = await PlayAsync(scenario, Recording.NoRecorder);
        var broken = await PlayAsync(scenario, recording);

        broken.Trace(withoutRecord: true).Should().Equal(without.Trace(withoutRecord: true));
        broken.Record().Should().BeNull();
        broken.RecorderCalls.Should().NotBeEmpty("each of these runs reaches at least one place that records");
        broken.RecorderLogs.Entries.Concat(broken.Bed.Logs.Entries).Should().NotContain(e => e.Message.Contains("SECRET", StringComparison.Ordinal));
    }

    // ---- The ends -----------------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "063g ends: each way a run ends is recorded once, on the record its start made, with the row's own time and a failure's code")]
    [InlineData(Scenario.Approved, PlaybookRunState.Completed, null)]
    [InlineData(Scenario.NothingToReturn, PlaybookRunState.Completed, null)]
    [InlineData(Scenario.Triage, PlaybookRunState.Completed, null)]
    [InlineData(Scenario.Rejected, PlaybookRunState.Cancelled, null)]
    [InlineData(Scenario.EngineFailed, PlaybookRunState.Failed, IntakeRunRecordTestBed.StopCode)]
    [InlineData(Scenario.EngineFailFinishedLater, PlaybookRunState.Failed, IntakeRunRecordTestBed.StopCode)]
    [InlineData(Scenario.RequestGone, PlaybookRunState.Failed, IntakeRunCodes.NotAnIntakeRequest)]
    public async Task Ended_IsRecordedOnce(Scenario scenario, PlaybookRunState state, string? code)
    {
        // Each write of the run row takes a second, so a second reading of the clock shows.
        var bed = await PlayAsync(scenario, Recording.On, b => b.Bed.Dataverse.RunWriteHook = (_, _) =>
        {
            b.Bed.Time.Advance(TimeSpan.FromSeconds(1));
            return null;
        });

        bed.RecordWrites().Should().HaveCount(2, "one start and one end");
        bed.RecordState().Should().Be(state);
        var record = bed.Record()!;
        var run = bed.Bed.Dataverse.Get(IntakeRunStore.RunEntity, bed.RunId);
        record.GetAttributeValue<string>(RunRecords.ErrorCodeColumn).Should().Be(code);
        record.GetAttributeValue<DateTime>(RunRecords.StartedOnColumn).Should().Be(run.GetAttributeValue<DateTime>(IntakeRunStore.RunStarted));
        record.GetAttributeValue<DateTime>(RunRecords.CompletedOnColumn).Should().Be(run.GetAttributeValue<DateTime>(IntakeRunStore.RunCompleted));
        bed.RecordInput().OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Full, "every subject is a recorded document");
        record.Attributes.Values.OfType<string>().Should().NotContain(
            text => text.Contains("SECRET", StringComparison.Ordinal) || text.Contains(IntakeRunTestBed.SecretDocumentText, StringComparison.Ordinal)
                || text.Contains(IntakeRunTestBed.SecretReasoning, StringComparison.Ordinal),
            "the record holds codes and ids");
    }

    [Theory(DisplayName = "063g ends: with no record of the start, an end makes one that names nobody and lists nothing; its start time is the run row's")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ended_TheStartWasNotRecorded_MakesARecordThatNamesNobody(bool startUnreadable)
    {
        var bed = new IntakeRunRecordTestBed(Recording.On, Person);
        bed.BeforeRecorderCall = call => throw new InvalidOperationException(call);
        await bed.CreateRunAsync();
        await bed.DeliverAsync();
        bed.Record().Should().BeNull();
        bed.BeforeRecorderCall = null;
        bed.Bed.Time.Advance(TimeSpan.FromMinutes(10));
        if (startUnreadable)
        {
            bed.ChangeRun(_ => { }, (IntakeRunStore.RunStarted, null));
        }

        await bed.DecideAsync(approve: false);

        bed.RecordState().Should().Be(PlaybookRunState.Cancelled);
        var record = bed.Record()!;
        record.Contains(RunRecords.OnBehalfOfColumn).Should().BeFalse();
        record.GetAttributeValue<string>(RunRecords.RegardingRecordIdColumn).Should().Be(IntakeRunTestBed.RequestId.ToString("D"));
        bed.RecordInput().DocumentIds.Should().BeEmpty();
        bed.RecordInput().OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Status);
        var end = record.GetAttributeValue<DateTime>(RunRecords.CompletedOnColumn);
        record.GetAttributeValue<DateTime>(RunRecords.StartedOnColumn).Should().Be(startUnreadable ? end : end.AddMinutes(-10));
    }

    [Theory(DisplayName = "063g ends: a fault of the end's write leaves the record Running and the run as it ended")]
    [InlineData(Scenario.Approved, ProcessingJobStatus.Completed)]
    [InlineData(Scenario.Rejected, ProcessingJobStatus.Cancelled)]
    [InlineData(Scenario.EngineFailed, ProcessingJobStatus.Failed)]
    [InlineData(Scenario.RequestGone, ProcessingJobStatus.Failed)]
    public async Task Ended_TheEndCannotBeWritten_TheRunEndedAllTheSame(Scenario scenario, ProcessingJobStatus status)
    {
        var bed = await PlayAsync(scenario, Recording.On, b => b.BeforeRecorderCall = call =>
        {
            if (call == "update")
            {
                throw new TimeoutException();
            }
        });

        bed.Bed.RunStatus(bed.RunId).Should().Be((int)status);
        bed.RecordState().Should().Be(PlaybookRunState.Running);
        bed.RecorderLogs.Entries.Should().ContainSingle().Which.Message.Should().Contain("end").And.Contain(bed.RunId.ToString("D"));
    }

    // ---- No end without a terminal write ------------------------------------------------------------------------------------------------

    /// <summary>MUTATION: recording the end whatever the row store answered fails this.</summary>
    [Fact(DisplayName = "063g hold stands: a fail that finds the run held for another reason answers Written and records no end")]
    public async Task HoldStands_RecordsNoEnd()
    {
        var bed = await PlayAsync(Scenario.HoldStands, Recording.On);

        bed.Results.Should().EndWith("stop Written");
        bed.Bed.RunStatus(bed.RunId).Should().NotBe((int)ProcessingJobStatus.Failed);
        bed.RecordWrites().Should().ContainSingle("only the start");
        bed.RecordState().Should().Be(PlaybookRunState.Running);
    }

    [Theory(DisplayName = "063g hold: a hold is not an end, and no code of it is in the record")]
    [InlineData(Scenario.Held)]
    [InlineData(Scenario.EngineFailed)]
    public async Task Held_RecordsNoEnd(Scenario scenario)
    {
        IntakeRunRecordTestBed bed;
        if (scenario == Scenario.Held)
        {
            bed = await PlayAsync(Scenario.Held, Recording.On);
        }
        else
        {
            bed = new IntakeRunRecordTestBed(Recording.On, Person);
            bed.UseEngineSteps();
            await bed.CreateRunAsync();
            await bed.DeliverAsync();
            await bed.StopAsync(IntakeExternalStopKind.Hold);
        }

        bed.Bed.Run(bed.RunId).State.Held.Should().NotBeNull();
        bed.RecordWrites().Should().ContainSingle("only the start");
        bed.RecordState().Should().Be(PlaybookRunState.Running);
        bed.Record()!.Contains(RunRecords.ErrorCodeColumn).Should().BeFalse();
    }

    /// <summary>MUTATION: recording the end before the write fails this.</summary>
    [Theory(DisplayName = "063g refused: a terminal write that faults, or that another delivery's claim refuses, records no end; the write that lands does, once")]
    [InlineData(Scenario.Approved, false)]
    [InlineData(Scenario.Approved, true)]
    [InlineData(Scenario.RequestGone, false)]
    [InlineData(Scenario.RequestGone, true)]
    public async Task TerminalWriteRefused_RecordsNoEnd(Scenario scenario, bool claimedByAnother)
    {
        var refusals = 0;
        var bed = await PlayAsync(scenario, Recording.On, b => b.Bed.Dataverse.RunWriteHook = (_, fields) =>
        {
            if (!fields.ContainsKey(IntakeRunStore.RunCompleted) || refusals > 0)
            {
                return null;
            }

            refusals++;
            if (!claimedByAnother)
            {
                return new TimeoutException("Test: the write timed out.");
            }

            b.ChangeRun(s => s.Claim = s.Claim! with { Owner = "another-delivery" });
            return new DBConcurrencyException("Test: changed since it was read.");
        });

        refusals.Should().Be(1);
        bed.Bed.RunStatus(bed.RunId).Should().Be((int)ProcessingJobStatus.InProgress);
        bed.RecordWrites().Should().ContainSingle("only the start");
        bed.RecordState().Should().Be(PlaybookRunState.Running);

        bed.ChangeRun(s => s.Claim = null);
        await bed.DeliverAsync(2);

        bed.RecordWrites().Should().HaveCount(2);
        bed.RecordState().Should().Be(scenario == Scenario.Approved ? PlaybookRunState.Completed : PlaybookRunState.Failed);
    }

    [Fact(DisplayName = "063g refused: a fail whose terminal write faults records no end; finishing it does")]
    public async Task FailHeldRun_TheWriteFaults_RecordsNoEnd()
    {
        var bed = new IntakeRunRecordTestBed(Recording.On, Person);
        bed.UseEngineSteps();
        await bed.CreateRunAsync();
        await bed.DeliverAsync();
        bed.Bed.Dataverse.RunWriteHook = (_, fields) => fields.ContainsKey(IntakeRunStore.RunCompleted) ? new TimeoutException("Test") : null;

        await FluentActions.Awaiting(() => bed.StopAsync()).Should().ThrowAsync<TimeoutException>();

        bed.RecordState().Should().Be(PlaybookRunState.Running);
        bed.Bed.Dataverse.RunWriteHook = null;
        (await bed.FinishFailAsync()).Should().Be(IntakeExternalWriteResult.Written);
        bed.RecordState().Should().Be(PlaybookRunState.Failed);
        (await bed.FinishFailAsync()).Should().Be(IntakeExternalWriteResult.NotApplicable);
        bed.RecordWrites().Should().HaveCount(2, "a repeat is not an end");
    }

    [Fact(DisplayName = "063g refused: a rejection whose transaction faults records no end; the one that lands does, and a repeat adds nothing")]
    public async Task Rejection_TheTransactionFaults_RecordsNoEnd()
    {
        var bed = new IntakeRunRecordTestBed(Recording.On, Person);
        await bed.CreateRunAsync();
        await bed.DeliverAsync();
        bed.Bed.Dataverse.TransactionFault = () => new TimeoutException("Test");

        (await bed.DecideAsync(approve: false)).Should().Be(IntakeApprovalOutcome.Unavailable);
        bed.RecordWrites().Should().ContainSingle("only the start");

        bed.Bed.Dataverse.TransactionFault = null;
        (await bed.DecideAsync(approve: false)).Should().Be(IntakeApprovalOutcome.Done);
        (await bed.DecideAsync(approve: false)).Should().Be(IntakeApprovalOutcome.Done);

        bed.RecordWrites().Should().HaveCount(2);
        bed.RecordState().Should().Be(PlaybookRunState.Cancelled);
    }

    [Fact(DisplayName = "063g rejection: a caller who goes away during the status email has rejected the run, and the record says so")]
    public async Task Rejection_TheCallerGoesAwayDuringTheEmail_IsRecorded()
    {
        var bed = new IntakeRunRecordTestBed(Recording.On, Person);
        await bed.CreateRunAsync();
        await bed.DeliverAsync();
        using var request = new CancellationTokenSource();
        bed.Bed.Dataverse.Mock
            .Setup(e => e.RetrieveAsync(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId,
                It.Is<string[]>(c => c.Contains(IntakeStatusNotifier.RequestSendEmailUpdates)), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                request.Cancel();
                return Task.FromCanceled<Entity>(request.Token);
            });

        await FluentActions.Awaiting(() => bed.DecideAsync(approve: false, request.Token)).Should().ThrowAsync<OperationCanceledException>();

        bed.Bed.RunStatus(bed.RunId).Should().Be((int)ProcessingJobStatus.Cancelled);
        bed.RecordState().Should().Be(PlaybookRunState.Cancelled);
    }

    // ---- Before Receive -----------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063g before Receive: a run that fails first has no record; one log line names the run, its end and the code")]
    public async Task FailedBeforeReceive_WritesNoRecord_AndOneLogLine()
    {
        var bed = await PlayAsync(Scenario.NotAnIntakeRequest, Recording.On);

        bed.Bed.RunStatus(bed.RunId).Should().Be((int)ProcessingJobStatus.Failed);
        bed.Record().Should().BeNull();
        bed.RecorderCalls.Should().Equal("query");
        bed.Asked.Should().BeEmpty();
        bed.RecorderLogs.Entries.Should().BeEmpty();
        bed.Bed.Logs.Entries.Where(e => e.Message.Contains(IntakeRunCodes.NotAnIntakeRequest, StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Message.Should().Be($"Intake run {bed.RunId} failed at Receive ({IntakeRunCodes.NotAnIntakeRequest})");
    }

    // ---- The start ----------------------------------------------------------------------------------------------------------------------

    /// <summary>MUTATION: reading the person from any other column of the run row fails this.</summary>
    [Fact(DisplayName = "063g start: the record is about the request, names the run row's sprk_initiatedby and nobody else, lists the documents and holds the request type only")]
    public async Task Started_IsTheRequestsRecord_ForTheInitiatorOnly()
    {
        var other = Guid.Parse("063f0000-0000-4000-8000-0000000000b9");
        var bed = new IntakeRunRecordTestBed(Recording.On, Person);
        bed.Bed.SeedDocument(SecondDocument);
        FillOtherPeople(bed, other);
        await bed.CreateRunAsync([IntakeRunTestBed.DocumentId, SecondDocument]);
        FillOtherPeopleOnTheRun(bed, other);

        await bed.DeliverAsync();

        var write = bed.RecordWrites().Should().ContainSingle().Subject.Fields;
        ((EntityReference)write[RunRecords.OnBehalfOfColumn]!).Id.Should().Be(Person);
        write.Values.OfType<EntityReference>().Should().ContainSingle("no other person, playbook or record is referenced");
        write[RunRecords.RegardingEntityTypeColumn].Should().Be(IntakeRunStore.RequestEntity);
        write[RunRecords.RegardingRecordIdColumn].Should().Be(IntakeRunTestBed.RequestId.ToString("D"));
        ((OptionSetValue)write[RunRecords.TriggerSourceColumn]!).Value.Should().Be((int)PlaybookRunTriggerSource.Intake);
        bed.RecordState().Should().Be(PlaybookRunState.Running);
        bed.RecordInput().DocumentIds.Should().Equal(IntakeRunTestBed.DocumentId, SecondDocument);
        bed.RecordInput().OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Full);
        bed.RecordInput().Arguments.Keys.Should().Equal("requestType");
        ((string)write[RunRecords.InputContextColumn]!).Should().Contain("{\"requestType\":{\"type\":\"integer\",\"value\":100000000}}").And.NotContain("SECRET");
        bed.Asked.Should().Equal(
            (Person, IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            (Person, "sprk_document", IntakeRunTestBed.DocumentId),
            (Person, "sprk_document", SecondDocument));
    }

    [Fact(DisplayName = "063g start: a run nobody signed in for names nobody at status scope, whoever else the request and the run name")]
    public async Task Started_NoInitiator_NamesNobody()
    {
        var bed = new IntakeRunRecordTestBed(Recording.On);
        FillOtherPeople(bed, Person);
        await bed.CreateRunAsync();
        FillOtherPeopleOnTheRun(bed, Person);

        await bed.DeliverAsync();

        bed.Record()!.Attributes.Values.OfType<EntityReference>().Should().BeEmpty();
        bed.RecordInput().OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Status);
        bed.Asked.Should().BeEmpty();
    }

    private static void FillOtherPeople(IntakeRunRecordTestBed bed, Guid other)
    {
        bed.Bed.Dataverse.Seed(new Entity("systemuser", other) { ["isdisabled"] = false, ["accessmode"] = new OptionSetValue(0) });
        foreach (var column in new[] { "createdby", "modifiedby", "ownerid", "sprk_assignedtointernal" })
        {
            bed.Approval.SetRequestColumn(column, new EntityReference("systemuser", other));
        }

        bed.Approval.SetRequestColumn("sprk_name", "SECRET the requester's own words");
    }

    private static void FillOtherPeopleOnTheRun(IntakeRunRecordTestBed bed, Guid other) => bed.ChangeRun(
        _ => { },
        ("createdby", new EntityReference("systemuser", other)),
        ("modifiedby", new EntityReference("systemuser", other)),
        ("ownerid", new EntityReference("systemuser", other)));

    [Fact(DisplayName = "063g start: a request without a type is recorded without arguments")]
    public async Task Started_NoRequestType_HasNoArguments()
    {
        var bed = new IntakeRunRecordTestBed(Recording.On, Person);
        bed.Approval.SetRequestColumn(IntakeRunStore.RequestType, null);
        await bed.CreateRunAsync();

        await bed.DeliverAsync();

        bed.RecordInput().Arguments.Should().BeEmpty();
        bed.RecordInput().DocumentIds.Should().Equal(IntakeRunTestBed.DocumentId);
    }

    [Fact(DisplayName = "063g start: an initiator that cannot be read leaves the record without a person")]
    public async Task Started_TheInitiatorCannotBeRead_NamesNobody()
    {
        var bed = new IntakeRunRecordTestBed(Recording.On, Person);
        bed.Bed.Dataverse.Mock
            .Setup(e => e.RetrieveAsync(IntakeRunStore.RunEntity, It.IsAny<Guid>(),
                It.Is<string[]>(c => c.SequenceEqual(new[] { IntakeRunStore.RunInitiatedBy })), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("SECRET"));
        await bed.CreateRunAsync();

        await bed.DeliverAsync();

        bed.RecordState().Should().Be(PlaybookRunState.Running);
        bed.Record()!.Contains(RunRecords.OnBehalfOfColumn).Should().BeFalse();
        bed.Bed.Logs.Entries.Should().ContainSingle(e => e.Message.Contains("run record", StringComparison.Ordinal))
            .Which.Message.Should().Contain(nameof(TimeoutException)).And.NotContain("SECRET");
    }

    [Theory(DisplayName = "063g documents: content and fixed subjects, each once, and the same list after Classify chose the subjects")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Documents_AreTheSameBeforeAndAfterClassify(bool doorFixedASubject)
    {
        var bed = new IntakeRunRecordTestBed(Recording.On, Person);
        bed.Bed.SeedDocument(SecondDocument);
        bed.Bed.ClassifyAs(IntakeRunTestBed.DocumentId, "nda", 0.95);
        bed.Bed.ClassifyAs(SecondDocument, "nda", 0.40);
        await bed.CreateRunAsync(
            [IntakeRunTestBed.DocumentId, SecondDocument], doorFixedASubject ? new IntakeRunSeed([SecondDocument]) : null);

        await bed.DeliverAsync();

        bed.Bed.Run(bed.RunId).State.IsCompleted(IntakeRunStage.Classify).Should().BeTrue();
        bed.Bed.Run(bed.RunId).State.SubjectDocumentIds.Should().Equal(doorFixedASubject ? SecondDocument : IntakeRunTestBed.DocumentId);
        bed.RecordWrites().Should().ContainSingle();
        bed.RecordInput().DocumentIds.Should().Equal(IntakeRunTestBed.DocumentId, SecondDocument);
    }

    [Theory(DisplayName = "063g scope: an end whose stored subjects are not all recorded documents lowers the scope to status; else the stored context stays byte for byte")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ended_ASubjectOutsideTheRecordedList_LowersTheScope(bool outside)
    {
        var bed = new IntakeRunRecordTestBed(Recording.On, Person);
        await bed.CreateRunAsync();
        await bed.DeliverAsync();
        var before = bed.Record()!.GetAttributeValue<string>(RunRecords.InputContextColumn);
        if (outside)
        {
            bed.ChangeRun(s => s.SubjectDocumentIds = [IntakeRunTestBed.DocumentId, ThirdDocument]);
        }

        await bed.DecideAsync(approve: false);

        bed.RecordState().Should().Be(PlaybookRunState.Cancelled);
        bed.RecordInput().OnBehalfOfScope.Should().Be(outside ? RunOnBehalfOfScope.Status : RunOnBehalfOfScope.Full);
        bed.RecordInput().DocumentIds.Should().Equal(IntakeRunTestBed.DocumentId);
        if (!outside)
        {
            bed.Record()!.GetAttributeValue<string>(RunRecords.InputContextColumn).Should().Be(before);
        }
    }

    // ---- Redeliveries and re-drives -----------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063g redelivery: a delivery repeated before Receive is complete, while the run waits and after it ended records one start and one end")]
    public async Task Redelivered_RecordsOnce()
    {
        var bed = new IntakeRunRecordTestBed(Recording.On, Person);
        await bed.CreateRunAsync();
        var faults = 1;
        bed.Bed.Dataverse.RunWriteHook = (state, _) => state.IsCompleted(IntakeRunStage.Receive) && faults-- > 0 ? new TimeoutException("Test") : null;

        await bed.DeliverAsync();
        bed.Record().Should().BeNull("Receive is not complete");
        await bed.DeliverAsync(2);
        await bed.DeliverAsync(3);
        bed.RecordWrites().Should().ContainSingle();
        await bed.DecideAsync(approve: true);
        await bed.DeliverAsync();
        await bed.DeliverAsync(2);

        bed.Bed.RunStatus(bed.RunId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.RecordWrites().Should().HaveCount(2);
        bed.RecordState().Should().Be(PlaybookRunState.Completed);
    }

    [Theory(DisplayName = "063g re-drive of an ended run: refused, and a message sent again finds the run ended, so the record keeps its end")]
    [InlineData(Scenario.EngineFailed, PlaybookRunState.Failed)]
    [InlineData(Scenario.RequestGone, PlaybookRunState.Failed)]
    [InlineData(Scenario.Rejected, PlaybookRunState.Cancelled)]
    [InlineData(Scenario.Approved, PlaybookRunState.Completed)]
    public async Task Redriven_AnEndedRun_TheRecordStands(Scenario scenario, PlaybookRunState state)
    {
        var bed = await PlayAsync(scenario, Recording.On);
        var version = bed.Record()!["versionnumber"];

        (await bed.Store.RecordRedriveAsync(bed.RunId, CancellationToken.None, requireHeld: true, "admin-1")).Outcome.Should().Be(IntakeRedriveMarkOutcome.Terminal);
        (await bed.DeliverAsync()).Should().Be(JobStatus.Completed, "there is nothing to do");

        bed.RecordState().Should().Be(state);
        bed.Record()!["versionnumber"].Should().Be(version, "the record was not written");
    }

    [Fact(DisplayName = "063g re-drive of a held run: the record stays Running until the run ends")]
    public async Task Redriven_AHeldRun_EndsInTheSameRecord()
    {
        var bed = await PlayAsync(Scenario.Held, Recording.On);
        bed.Bed.Door.HoldWith = null;

        (await bed.Store.RecordRedriveAsync(bed.RunId, CancellationToken.None, requireHeld: true, "admin-1")).Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
        bed.RecordState().Should().Be(PlaybookRunState.Running);
        await bed.DeliverAsync();

        bed.RecordWrites().Should().HaveCount(2);
        bed.RecordState().Should().Be(PlaybookRunState.Completed);
    }
}
