using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Intake;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// The requester's status email (spaarke-intake-pipeline-r1 task 020, FR-12), end to end over the REAL orchestrator, store, approval
/// service, notifier and <c>CommunicationService</c>: only the mail channel, the marker store and Dataverse are doubles
/// (<see cref="IntakeStatusTestRig"/>). Each case asserts what the shared-mailbox send handed to the mail channel.
/// </summary>
public class IntakeStatusNotifierTests
{
    private const string SecretName = "SECRET-REQUEST-NAME-the-counterparty";
    private const string InReviewText = "Your request is now in review.";
    private const string NeedsTriageText = "Your request is waiting for the legal team to look at it.";
    private const string AwaitingApprovalText = "Your request is waiting for attorney approval.";
    private const string ReturnedText = "Your request has been completed and returned to you.";

    /// <summary>A run bed with the kill switch on and the request opted in to updates, unless told otherwise.</summary>
    private static IntakeRunTestBed OptedIn(bool enabled = true, bool optIn = true)
    {
        var bed = new IntakeRunTestBed();
        Arrange(bed, enabled, optIn);
        return bed;
    }

    private static void Arrange(IntakeRunTestBed bed, bool enabled = true, bool optIn = true)
    {
        if (enabled)
        {
            IntakeStatusTestRig.Enable(bed.Options);
        }

        IntakeStatusTestRig.OptIn(bed.Dataverse, IntakeRunTestBed.RequestId, optIn);
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request["sprk_name"] = SecretName;
        bed.Dataverse.Seed(request);
    }

    private static async Task<Guid> RunAsync(IntakeRunTestBed bed, string passKey = "front-door-submit")
    {
        var runId = await bed.CreateRunAsync(passKey);
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        return runId;
    }

    private static List<ChannelSendRequest> Sent(IntakeRunTestBed bed)
    {
        lock (bed.Status.Channel.Sent)
        {
            return bed.Status.Channel.Sent.ToList();
        }
    }

    /// <summary>The fixed status sentence each email carries, in send order.</summary>
    private static List<string> Texts(IntakeRunTestBed bed) =>
        Sent(bed).Select(s => Regex.Match(s.Communication.Body, "^<p>(.*?)</p>").Groups[1].Value).ToList();

    private static string? RunErrorCode(IntakeRunTestBed bed, Guid runId) =>
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorCode);

    // ── FR-12: the stage always updates; the email only when opted in and enabled ─────────────────────────

    [Theory]
    [InlineData(true, true, 2)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(false, false, 0)]
    public async Task EveryTransition_UpdatesTheStage_AndEmailsOnlyWhenEnabledAndOptedIn(bool enabled, bool optIn, int emails)
    {
        var bed = OptedIn(enabled, optIn);

        await RunAsync(bed);

        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval, "the stage is written whatever the email does");
        Sent(bed).Should().HaveCount(emails);
    }

    [Fact]
    public async Task ARequestWithNoSendEmailUpdatesValue_ReadsAsNo_AndSendsNothing()
    {
        var bed = new IntakeRunTestBed();
        IntakeStatusTestRig.Enable(bed.Options); // an outbound or older row: the column is null

        await RunAsync(bed);

        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        Sent(bed).Should().BeEmpty();
    }

    [Fact]
    public async Task OptedIn_OneTransitionIsOneEmail_SharedMailboxAppOnly_ToTheRequesterAlone()
    {
        var bed = OptedIn();

        await RunAsync(bed);

        Texts(bed).Should().Equal(InReviewText, AwaitingApprovalText);
        foreach (var send in Sent(bed))
        {
            send.Communication.SendMode.Should().Be(SendMode.SharedMailbox);
            send.UserMode.Should().BeFalse("never a send as a person");
            send.HttpContext.Should().BeNull("a job has no request context");
            send.FromAddress.Should().Be(IntakeStatusTestRig.Mailbox);
            send.Communication.To.Should().Equal(IntakeStatusTestRig.RequesterAddress);
            send.Communication.Cc.Should().BeNullOrEmpty();
            send.Communication.Bcc.Should().BeNullOrEmpty();
            send.Communication.Subject.Should().Be("Request SVCR-0001: status update");
        }
    }

    [Fact]
    public async Task ARequesterWhoIsAUser_IsToldAtTheirInternalAddress_WhenThereIsNoRequestedByContact()
    {
        var bed = OptedIn();
        var userId = IntakeStatusTestRig.CreatorUserId;
        bed.Dataverse.Seed(new Entity("systemuser", userId) { ["internalemailaddress"] = "creator@example.test" });
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request.Attributes.Remove(IntakeStatusNotifier.RequestRequestedBy);
        request["sprk_createdbyperson"] = new EntityReference("systemuser", userId);
        bed.Dataverse.Seed(request);

        await RunAsync(bed);

        Sent(bed).Should().OnlyContain(s => s.Communication.To.Length == 1 && s.Communication.To[0] == "creator@example.test");
    }

    // ── FR-12 (a): a redelivered transition sends nothing ─────────────────────────────────────────────────

    [Fact]
    public async Task ARedeliveredRun_SendsNoSecondEmail()
    {
        var bed = OptedIn();
        var runId = await RunAsync(bed);

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None); // the waiting run delivered again

        Texts(bed).Should().Equal(InReviewText, AwaitingApprovalText);
    }

    [Fact]
    public async Task ARepeatedStageWrite_OfTheSameTransition_SendsOneEmail_EvenWhenTheFirstDeliveryNeverReachedTheEmail()
    {
        var bed = OptedIn();
        var runId = await bed.CreateRunAsync();
        bed.Status.Markers.Unavailable = true; // the first delivery wrote the stage, then could not claim its marker (as a crash before the email)
        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None);
        Sent(bed).Should().BeEmpty();
        bed.Status.Markers.Unavailable = false;

        // The same transition delivered again finds the stage already written and still tells the requester, once.
        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None);
        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None);

        Texts(bed).Should().Equal(InReviewText);
    }

    [Fact]
    public async Task TwoDeliveriesOfOneTransitionAtOnce_SendOneEmail()
    {
        var bed = OptedIn();
        var runId = await bed.CreateRunAsync();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None))));

        Sent(bed).Should().ContainSingle("the marker is claimed atomically before the send");
    }

    // ── FR-12 (c): status only ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheEmail_CarriesOnlyTheFixedStageText_TheRequestNumber_AndALink()
    {
        var bed = OptedIn();

        await RunAsync(bed);

        var link = $"https://portal.example.test/requests/{IntakeRunTestBed.RequestId:D}";
        Sent(bed).Select(s => s.Communication.Body).Should().Equal(
            $"<p>{InReviewText}</p><p>Request: SVCR-0001</p><p><a href=\"{link}\">View your request</a></p>",
            $"<p>{AwaitingApprovalText}</p><p>Request: SVCR-0001</p><p><a href=\"{link}\">View your request</a></p>");
        foreach (var send in Sent(bed))
        {
            // The document text the AI read, the classifier's reasoning and the request's own name never reach the email.
            var all = send.Communication.Subject + send.Communication.Body;
            all.Should().NotContain(IntakeRunTestBed.SecretDocumentText).And.NotContain(IntakeRunTestBed.SecretReasoning).And.NotContain(SecretName);
        }
    }

    [Fact]
    public void TheBody_EncodesTheRequestNumber_AndOmitsTheLinkWhenThereIsNone()
    {
        var body = IntakeStatusNotifier.BuildBody("Your request is now in review.", "<script>alert(1)</script>", link: null);

        body.Should().NotContain("<script>").And.NotContain("<a ");
        body.Should().Contain("&lt;script&gt;");
    }

    [Fact]
    public async Task ALinkTemplateThatIsNotHttps_IsNotUsed()
    {
        var bed = OptedIn();
        bed.Options.CurrentValue.StatusEmails.FrontDoorRequestUrlTemplate = "javascript:alert('{requestId}')";

        await RunAsync(bed);

        Sent(bed).Should().NotBeEmpty().And.OnlyContain(s => !s.Communication.Body.Contains("<a ") && !s.Communication.Body.Contains("javascript"));
    }

    // ── Threading ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WhenTheRequestHasAnOriginatingMessage_EveryEmailRepliesToIt()
    {
        var bed = OptedIn();
        bed.Dataverse.Seed(new Entity("sprk_communication", Guid.NewGuid())
        {
            ["sprk_regardingservicerequest"] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            ["sprk_direction"] = new OptionSetValue(100000000),
            ["sprk_internetmessageid"] = "<origin@example.test>",
            ["createdon"] = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc),
        });

        await RunAsync(bed);

        Sent(bed).Should().HaveCount(2).And.OnlyContain(s =>
            s.Communication.InReplyToMessageId == "<origin@example.test>" && s.Communication.ReplyParentSetByServer);
    }

    [Fact]
    public async Task WithNoOriginatingMessage_TheFirstEmailStartsAThread_AndTheNextRepliesToIt()
    {
        var bed = OptedIn();

        await RunAsync(bed);

        var sent = Sent(bed);
        sent[0].Communication.InReplyToMessageId.Should().BeNull();
        sent[0].Communication.ReplyParentSetByServer.Should().BeFalse();
        sent[1].Communication.InReplyToMessageId.Should().Be("<status-1@example.test>", "the first status email's message id");
        sent[1].Communication.ReplyParentSetByServer.Should().BeTrue();
    }

    // ── FR-12 (d): the channel default ────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(IntakeChannels.Email, true)]
    [InlineData(IntakeChannels.FrontDoor, false)]
    [InlineData(IntakeChannels.Console, false)]
    [InlineData(IntakeChannels.Copilot, false)]
    [InlineData(null, false)]
    public void NewRequests_AreOptedInForTheEmailChannelOnly(int? channel, bool expected) =>
        IntakeStatusNotifier.DefaultSendEmailUpdates(channel).Should().Be(expected);

    // ── Negative cases ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ASendThatFails_DoesNotThrowOutOfTheStageWrite_RecordsAdminAttention_AndIsNeverSentAgain()
    {
        var bed = OptedIn();
        bed.Status.Channel.Fault = () => new InvalidOperationException("graph is down");

        var runId = await RunAsync(bed);

        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval, "the stage write stands");
        RunErrorCode(bed, runId).Should().Be(IntakeStatusNotifier.Codes.SendFailed);
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorMessage)
            .Should().NotContain("graph is down", "ids and codes only");

        bed.Status.Channel.Fault = null; // the mailbox recovers; the run is delivered again
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        Sent(bed).Should().BeEmpty("a transition whose marker was claimed is never sent again");
    }

    [Fact]
    public async Task AMarkerStoreThatCannotBeReached_SendsNothing_AndTheStageStillUpdates()
    {
        var bed = OptedIn();
        bed.Status.Markers.Unavailable = true;

        var runId = await RunAsync(bed);

        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        Sent(bed).Should().BeEmpty("it fails closed");
        RunErrorCode(bed, runId).Should().Be(IntakeStatusNotifier.Codes.Unavailable);
    }

    [Fact]
    public async Task ARequestWithNoRequesterAddress_SendsNothing_RecordsAttention_AndDoesNotSpendTheMarker()
    {
        var bed = OptedIn();
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request.Attributes.Remove(IntakeStatusNotifier.RequestRequestedBy);
        bed.Dataverse.Seed(request);
        var runId = await bed.CreateRunAsync();

        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None);
        Sent(bed).Should().BeEmpty();
        RunErrorCode(bed, runId).Should().Be(IntakeStatusNotifier.Codes.NoRecipient);

        IntakeStatusTestRig.OptIn(bed.Dataverse, IntakeRunTestBed.RequestId); // an address is added; the same transition is delivered again
        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None);

        Texts(bed).Should().Equal(InReviewText);
    }

    // ── A run that enters a stage again is a new transition ───────────────────────────────────────────────

    [Fact]
    public async Task Reject_ThenAnotherRunToAwaitingApprovalAgain_SendsASecondApprovalEmail_AndTheRejectionItsOwn()
    {
        var bed = new IntakeApprovalTestBed();
        Arrange(bed.Run);
        await bed.AwaitingApprovalAsync();
        bed.SetClaimer(Alice.ContactId);

        (await bed.Service().RejectAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None)).Outcome.Should().Be(IntakeApprovalOutcome.Done);
        (await bed.Service().RejectAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None)).Outcome.Should().Be(IntakeApprovalOutcome.Done, "a repeat");
        Texts(bed.Run).Should().Equal(InReviewText, AwaitingApprovalText, InReviewText); // Receive, Approve, then the rejection back to In review

        await RunAsync(bed.Run, "second-pass");

        Texts(bed.Run).Should().Equal(InReviewText, AwaitingApprovalText, InReviewText, InReviewText, AwaitingApprovalText);
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    [Fact]
    public async Task TriageRoundTrip_InReview_NeedsTriage_InReview_EmailsTheSecondInReview_AndARepeatedCompletionSendsNothing()
    {
        var bed = new IntakeApprovalTestBed();
        Arrange(bed.Run);
        await bed.NeedsTriageAsync();
        Texts(bed.Run).Should().Equal(InReviewText, NeedsTriageText);

        (await bed.Service().ClaimAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None)).Outcome.Should().Be(IntakeApprovalOutcome.Done);
        var reviewId = Guid.NewGuid();
        (await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, reviewId, CancellationToken.None)).Outcome.Should().Be(IntakeApprovalOutcome.Done);
        Texts(bed.Run).Should().Equal(InReviewText, NeedsTriageText, InReviewText);

        (await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, reviewId, CancellationToken.None)).Outcome.Should().Be(IntakeApprovalOutcome.Done);
        Texts(bed.Run).Should().HaveCount(3, "the same review completes once");
    }

    [Fact]
    public async Task ADoorReturn_MovesTheRequestToReturned_AndEmailsIt()
    {
        var bed = new IntakeApprovalTestBed();
        Arrange(bed.Run);
        await bed.AwaitingApprovalAsync();
        bed.Run.Approve(bed.RunId);

        await bed.Run.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(bed.RunId), CancellationToken.None);

        bed.Run.RequestStage().Should().Be(IntakeRequestStages.Returned);
        Texts(bed.Run).Should().Equal(InReviewText, AwaitingApprovalText, ReturnedText);
    }
}
