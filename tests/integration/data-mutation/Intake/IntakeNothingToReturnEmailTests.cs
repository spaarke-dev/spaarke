using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// Issue 5139: the email of a run with nothing to return is the only answer its requester gets, so a fault before the send is tried again and
/// then holds the run. One email at most, and the request's stage is never written back. The real handler, store and notifier.
/// </summary>
public class IntakeNothingToReturnEmailTests
{
    private const int LastDelivery = 5;

    private static readonly string FailureKey = IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.Returned);

    /// <summary>A Front Door request without the opt-in: the only email its run sends is the one under test.</summary>
    private static async Task<(IntakeRunTestBed Bed, Guid RunId)> ArrangeAsync(bool nothingToReturn = true, bool optIn = false)
    {
        var bed = new IntakeRunTestBed();
        IntakeStatusTestRig.Enable(bed.Options);
        IntakeStatusTestRig.OptIn(bed.Dataverse, IntakeRunTestBed.RequestId, optIn);
        ChangeRequest(bed, IntakeRunStore.RequestChannel, new OptionSetValue(IntakeChannels.FrontDoor));
        bed.Harness.ResultOf = (_, result) => nothingToReturn
            ? new IntakeHarnessPersistResult { ApprovalRequired = false, NothingToReturn = true }
            : result with { ApprovalRequired = false };
        return (bed, await bed.CreateRunAsync());
    }

    private static void ChangeRequest(IntakeRunTestBed bed, string column, object? value)
    {
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request[column] = value;
        bed.Dataverse.Seed(request);
    }

    private static async Task<JobStatus> DeliverAsync(IntakeRunTestBed bed, Guid runId, int delivery = 1) =>
        (await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, deliveryCount: delivery), CancellationToken.None)).Status;

    private static async Task<JobStatus> RedriveAsync(IntakeRunTestBed bed, Guid runId)
    {
        (await bed.Store.RecordRedriveAsync(runId, CancellationToken.None, requireHeld: true, "admin-1")).Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
        return await DeliverAsync(bed, runId);
    }

    private static List<string> SentTo(IntakeRunTestBed bed) =>
        bed.Status.Channel.Sent.Select(s => s.Communication.To!.Single()).ToList();

    private static string? Failure(IntakeRunTestBed bed, Guid runId) => bed.Run(runId).State.StatusEmailFailures?.GetValueOrDefault(FailureKey);

    private static void ShouldBeCompleted(IntakeRunTestBed bed, Guid runId)
    {
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.Run(runId).State.Held.Should().BeNull();
        bed.Door.Keys.Should().ContainSingle("nothing is returned twice");
    }

    [Fact]
    public async Task AShortOutage_IsTriedAgain_AndTheRequesterGetsOneEmail()
    {
        var (bed, runId) = await ArrangeAsync();
        bed.Status.Markers.Unavailable = true;

        (await DeliverAsync(bed, runId)).Should().Be(JobStatus.Failed);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress);
        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        Failure(bed, runId).Should().Be(IntakeRunCodes.StatusEmailUnavailable);

        bed.Status.Markers.Unavailable = false;
        (await DeliverAsync(bed, runId, 2)).Should().Be(JobStatus.Completed);
        (await DeliverAsync(bed, runId, 3)).Should().Be(JobStatus.Completed);

        ShouldBeCompleted(bed, runId);
        SentTo(bed).Should().Equal(IntakeStatusTestRig.RequesterAddress);
        Failure(bed, runId).Should().BeNull("the email that went out settles the earlier failure");
    }

    /// <summary>MUTATION: giving the two failed reads the ordinary failure completes the run without its email.</summary>
    [Theory]
    [InlineData(IntakeRunStore.RequestEntity)]
    [InlineData("contact")]
    public async Task AFailedReadBeforeTheSend_IsTriedAgain(string table)
    {
        var (bed, runId) = await ArrangeAsync();
        var down = true;
        var id = table == "contact" ? IntakeStatusTestRig.ContactId : IntakeRunTestBed.RequestId;
        var column = table == "contact" ? "emailaddress1" : IntakeStatusNotifier.RequestSendEmailUpdates;
        bed.Dataverse.Mock
            .Setup(e => e.RetrieveAsync(table, id, It.Is<string[]>(c => c.Contains(column)), It.IsAny<CancellationToken>()))
            .Returns(() => down ? Task.FromException<Entity>(new TimeoutException("Test: the read timed out.")) : Task.FromResult(bed.Dataverse.Get(table, id)));

        // The Receive stage's own status email reads the same row; it is never tried again.
        (await DeliverAsync(bed, runId)).Should().Be(JobStatus.Failed);
        down = false;
        (await DeliverAsync(bed, runId, 2)).Should().Be(JobStatus.Completed);

        ShouldBeCompleted(bed, runId);
        SentTo(bed).Should().Equal(IntakeStatusTestRig.RequesterAddress);
    }

    [Fact]
    public async Task AnOutageOverEveryDelivery_HoldsTheRunAtRecord_AndARedriveSendsTheEmail()
    {
        var (bed, runId) = await ArrangeAsync();
        bed.Status.Markers.Unavailable = true;
        for (var delivery = 1; delivery < LastDelivery; delivery++)
        {
            (await DeliverAsync(bed, runId, delivery)).Should().Be(JobStatus.Failed);
        }

        (await DeliverAsync(bed, runId, LastDelivery)).Should().Be(JobStatus.Poisoned);

        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress);
        bed.Run(runId).State.Held.Should().BeEquivalentTo(new { Stage = nameof(IntakeRunStage.Record), Code = IntakeRunCodes.Exhausted, AwaitsDecision = false });
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorMessage).Should().Be(
            $"Intake run {runId:D} stopped at Record (intake.retries_exhausted: intake.status_email_unavailable). "
            + "The request is returned; only the requester's email is missing. Re-drive the run to send it.");
        SentTo(bed).Should().BeEmpty();

        // Re-drive is all a person can do with it: it has no documents to leave out.
        (await bed.Store.RecordRedriveAsync(runId, CancellationToken.None, requireHeld: true, "admin-1", withoutDocuments: true))
            .Outcome.Should().Be(IntakeRedriveMarkOutcome.NotAwaitingDecision);

        bed.Status.Markers.Unavailable = false;
        (await RedriveAsync(bed, runId)).Should().Be(JobStatus.Completed);
        ShouldBeCompleted(bed, runId);
        SentTo(bed).Should().Equal(IntakeStatusTestRig.RequesterAddress);
        Failure(bed, runId).Should().BeNull();
    }

    /// <summary>MUTATION: writing Returned on every try sets it again over the first two; leaving out the current run emails the third.</summary>
    [Theory]
    [InlineData(IntakeRequestStages.Closed, false, false)]
    [InlineData(IntakeRequestStages.InReview, false, false)]
    [InlineData(IntakeRequestStages.InReview, true, false)]
    [InlineData(IntakeRequestStages.Returned, true, false)]
    [InlineData(IntakeRequestStages.Returned, false, true)]
    public async Task ARequestThatMovedOnSince_IsLeftAsItIs_WithoutAnEmail_AndTheRunCompletes(int stage, bool newerRun, bool inactive)
    {
        var (bed, runId) = await ArrangeAsync();
        bed.Status.Markers.Unavailable = true;
        await DeliverAsync(bed, runId, LastDelivery);
        bed.Status.Markers.Unavailable = false;
        ChangeRequest(bed, IntakeRunStore.RequestIntakeStage, new OptionSetValue(stage));
        ChangeRequest(bed, "statecode", new OptionSetValue(inactive ? 1 : 0));
        if (newerRun)
        {
            var newer = await bed.CreateRunAsync("a-newer-pass");
            ChangeRequest(bed, IntakeRunStore.RequestCurrentRun, new EntityReference(IntakeRunStore.RunEntity, newer));
        }

        (await RedriveAsync(bed, runId)).Should().Be(JobStatus.Completed);

        ShouldBeCompleted(bed, runId);
        bed.RequestStage().Should().Be(stage);
        SentTo(bed).Should().BeEmpty();
        Failure(bed, runId).Should().Be(IntakeRunCodes.StatusEmailUnavailable, "the email was never sent");
    }

    /// <summary>The first try stopped after the stage write and before its own marker: a request closed since stays closed.</summary>
    [Fact]
    public async Task ARequestClosedBeforeTheRunRemembersItsReturn_StaysClosed()
    {
        var (bed, runId) = await ArrangeAsync();
        var faults = 0;
        bed.Dataverse.RunWriteHook = (state, _) =>
            state.Markers.ContainsKey(IntakeRunJobHandler.ReturnedOnMarker) && faults++ == 0 ? new TimeoutException("Test: the write timed out.") : null;

        (await DeliverAsync(bed, runId)).Should().Be(JobStatus.Failed);
        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        SentTo(bed).Should().BeEmpty("the run remembers its return before the email");
        ChangeRequest(bed, IntakeRunStore.RequestIntakeStage, new OptionSetValue(IntakeRequestStages.Closed));

        (await DeliverAsync(bed, runId, 2)).Should().Be(JobStatus.Completed);

        ShouldBeCompleted(bed, runId);
        bed.RequestStage().Should().Be(IntakeRequestStages.Closed);
        SentTo(bed).Should().BeEmpty();
    }

    [Fact]
    public async Task EveryTry_ReadsTheSwitchAndTheAddressAnew()
    {
        var (off, offRun) = await ArrangeAsync();
        off.Status.Markers.Unavailable = true;
        await DeliverAsync(off, offRun);
        off.Status.Markers.Unavailable = false;
        off.Options.CurrentValue.StatusEmails.Enabled = false;
        (await DeliverAsync(off, offRun, LastDelivery)).Should().Be(JobStatus.Completed);
        ShouldBeCompleted(off, offRun);
        SentTo(off).Should().BeEmpty();

        var (moved, movedRun) = await ArrangeAsync();
        moved.Status.Markers.Unavailable = true;
        await DeliverAsync(moved, movedRun);
        moved.Status.Markers.Unavailable = false;
        moved.Dataverse.Seed(new Entity("contact", IntakeStatusTestRig.ContactId) { ["emailaddress1"] = "new@example.test" });
        await DeliverAsync(moved, movedRun, 2);
        SentTo(moved).Should().Equal("new@example.test");
    }

    [Fact]
    public async Task AClaimWhoseAnswerWasLost_IsNotSentAgain_AndTheRunSaysTheEmailIsUnconfirmed()
    {
        var (bed, runId) = await ArrangeAsync();
        bed.Status.Markers.LosesItsAnswer = true;
        (await DeliverAsync(bed, runId)).Should().Be(JobStatus.Failed);
        bed.Status.Markers.LosesItsAnswer = false;

        (await DeliverAsync(bed, runId, 2)).Should().Be(JobStatus.Completed);

        ShouldBeCompleted(bed, runId);
        SentTo(bed).Should().BeEmpty();
        Failure(bed, runId).Should().Be(IntakeRunCodes.StatusEmailUnconfirmed);
    }

    /// <summary>The email's marker is kept for 30 days, and a held run can have one. MUTATION: without the age question the second case sends.</summary>
    [Theory]
    [InlineData(29, 1, null)]
    [InlineData(30, 0, IntakeRunCodes.StatusEmailUnconfirmed)]
    public async Task ARedriveAfterTheMarkerMayHaveExpired_SendsNothing(int days, int emails, string? failure)
    {
        var (bed, runId) = await ArrangeAsync();
        bed.Status.Markers.Unavailable = true;
        await DeliverAsync(bed, runId, LastDelivery);
        bed.Status.Markers.Unavailable = false;
        bed.Time.Advance(TimeSpan.FromDays(days));

        (await RedriveAsync(bed, runId)).Should().Be(JobStatus.Completed);

        ShouldBeCompleted(bed, runId);
        SentTo(bed).Should().HaveCount(emails);
        Failure(bed, runId).Should().Be(failure);
    }

    /// <summary>A failure another try cannot repair, or that may have sent: the run completes at once, and a later try keeps what was recorded.</summary>
    [Theory]
    [InlineData("send", IntakeStatusNotifier.Codes.SendFailed)]
    [InlineData("recipient", IntakeStatusNotifier.Codes.NoRecipient)]
    [InlineData("mailbox", IntakeStatusNotifier.Codes.Unavailable)]
    [InlineData("unexpected", IntakeRunCodes.StatusEmailUnconfirmed)]
    public async Task AFailureThatMayNotBeTriedAgain_CompletesTheRun(string cause, string code)
    {
        var (bed, runId) = await ArrangeAsync();
        if (cause == "send")
        {
            bed.Status.Channel.Fault = () => new InvalidOperationException("graph is down");
            var faults = 0;
            bed.Dataverse.RunWriteHook = (_, fields) =>
                fields.TryGetValue(IntakeRunStore.RunStatus, out var status) && status is OptionSetValue { Value: (int)ProcessingJobStatus.Completed } && faults++ == 0
                    ? new TimeoutException("Test: the last run write timed out.")
                    : null;
            (await DeliverAsync(bed, runId)).Should().Be(JobStatus.Failed);
            bed.Status.Channel.Fault = null;
        }
        else if (cause == "recipient")
        {
            ChangeRequest(bed, IntakeStatusNotifier.RequestRequestedBy, null);
        }
        else if (cause == "mailbox")
        {
            (bed.Status.Communication.ApprovedSenders, bed.Status.Communication.DefaultMailbox) = ([], null);
        }
        else
        {
            ChangeRequest(bed, IntakeStatusNotifier.RequestCorrelation, 7); // a value of the wrong type: a throw outside the notifier's own handling
        }

        (await DeliverAsync(bed, runId, 2)).Should().Be(JobStatus.Completed);

        ShouldBeCompleted(bed, runId);
        SentTo(bed).Should().BeEmpty();
        Failure(bed, runId).Should().Be(code);
    }

    /// <summary>MUTATION: completing without the code loses it, because the separate write that records it failed.</summary>
    [Fact]
    public async Task AFailedSend_IsStoredWithTheLastWrite_WhenItsOwnRecordFails()
    {
        var (bed, runId) = await ArrangeAsync();
        bed.Status.Channel.Fault = () => new InvalidOperationException("graph is down");
        var faults = 0;
        bed.Dataverse.RunWriteHook = (state, fields) =>
            state.StatusEmailFailures is { Count: > 0 } && !fields.ContainsKey(IntakeRunStore.RunStatus) && faults++ == 0
                ? new TimeoutException("Test: the failure's own write timed out.")
                : null;

        (await DeliverAsync(bed, runId)).Should().Be(JobStatus.Completed);

        faults.Should().Be(1);
        Failure(bed, runId).Should().Be(IntakeStatusNotifier.Codes.SendFailed);
    }

    /// <summary>Every other run records the failure and completes, as before. MUTATION: asking the outcome for every run fails this delivery.</summary>
    [Fact]
    public async Task ARunThatReturnsDocuments_CompletesOverTheSameOutage()
    {
        var (bed, runId) = await ArrangeAsync(nothingToReturn: false, optIn: true);
        bed.Status.Markers.Unavailable = true;

        (await DeliverAsync(bed, runId)).Should().Be(JobStatus.Completed);

        ShouldBeCompleted(bed, runId);
        Failure(bed, runId).Should().Be(IntakeRunCodes.StatusEmailUnavailable);
        bed.Run(runId).State.Markers.Should().NotContainKey(IntakeRunJobHandler.ReturnedOnMarker);
    }
}
