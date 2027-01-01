using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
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

    /// <summary>The run's error column: a status email's failure must NOT be written here (the terminal write clears it; a hold owns it).</summary>
    private static string? RunErrorCode(IntakeRunTestBed bed, Guid runId) =>
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorCode);

    private static IntakeRunState StateOf(IntakeRunTestBed bed, Guid runId) =>
        IntakeRunState.Parse(bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunState));

    /// <summary>The run's recorded status email failures: <c>status-email-failed:{stage}</c> to the closed code.</summary>
    private static Dictionary<string, string> Failures(IntakeRunTestBed bed, Guid runId) =>
        StateOf(bed, runId).StatusEmailFailures ?? new Dictionary<string, string>();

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
    public async Task ARequestWithOnlyACreatingUser_IsNotEmailed_TheRequesterIsTheRequestedByContactAlone()
    {
        // F1-1: sprk_servicerequest has no creator-person column, so there is no second source of an address. A user's address is never used.
        var bed = OptedIn();
        bed.Dataverse.Seed(new Entity("systemuser", Guid.Parse("02000000-0000-4000-8000-0000000000a1")) { ["internalemailaddress"] = "creator@example.test" });
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request.Attributes.Remove(IntakeStatusNotifier.RequestRequestedBy);
        request["sprk_createdbyperson"] = new EntityReference("systemuser", Guid.Parse("02000000-0000-4000-8000-0000000000a1"));
        bed.Dataverse.Seed(request);

        var runId = await RunAsync(bed);

        Sent(bed).Should().BeEmpty("no requested-by contact, so no address and no send");
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval, "the stage still updates");
        Failures(bed, runId).Values.Should().OnlyContain(c => c == IntakeStatusNotifier.Codes.NoRecipient);
    }

    [Fact]
    public async Task Control_TheColumnGuard_RefusesAColumnTheTableLacks_AndTheNotifiersColumnsAreAllKnown()
    {
        // Must fire: a read of sprk_createdbyperson on the request (the F1-1 defect) faults like Dataverse does.
        var dataverse = new InMemoryDataverse();
        dataverse.ColumnAllowList[IntakeRunStore.RequestEntity] = IntakeStatusTestRig.RequestColumns;
        dataverse.Seed(new Entity(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId));
        var read = () => dataverse.Object.RetrieveAsync(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, ["sprk_createdbyperson"], CancellationToken.None);
        await read.Should().ThrowAsync<System.ServiceModel.FaultException<OrganizationServiceFault>>();

        // Must not fire: every column the notifier reads is on the list.
        string[] notifierReads =
        [
            IntakeStatusNotifier.RequestSendEmailUpdates, IntakeRunStore.RequestChannel, IntakeStatusNotifier.RequestRequestedBy,
            IntakeStatusNotifier.RequestNumber, IntakeStatusNotifier.RequestCorrelation,
        ];
        (await dataverse.Object.RetrieveAsync(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, notifierReads, CancellationToken.None)).Should().NotBeNull();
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
    public async Task WhenTheRequestHasAUsableOriginatingMessage_EveryEmailRepliesToIt()
    {
        var bed = OptedIn();
        SeedParent(bed, _ => { }); // an Email the shared mailbox received, explicitly not internal-only, with its Internet-Message-Id

        await RunAsync(bed);

        Sent(bed).Should().HaveCount(2).And.OnlyContain(s =>
            s.Communication.InReplyToMessageId == "<origin@example.test>" && s.Communication.ReplyParentSetByServer);
    }

    /// <summary>Task 040: an email that started its request is not filed on it; the request names it (sprk_regardingcommunication).</summary>
    [Theory]
    [InlineData(false, "<origin@example.test>")]
    [InlineData(true, null)] // the same rules decide whether it may be the parent
    public async Task TheEmailTheRequestCameInBy_IsTheParent_WhenItIsUsable(bool internalOnly, string? parent)
    {
        var bed = OptedIn();
        var email = Guid.Parse("04000000-0000-4000-8000-0000000000c9");
        SeedParent(bed, row =>
        {
            row.Id = email;
            row.Attributes.Remove("sprk_regardingservicerequest");
            row["sprk_isinternalonly"] = internalOnly;
        });
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request["sprk_regardingcommunication"] = new EntityReference("sprk_communication", email);
        bed.Dataverse.Seed(request);

        await RunAsync(bed);

        Sent(bed)[0].Communication.InReplyToMessageId.Should().Be(parent);
    }

    [Fact]
    public async Task WhenTheEmailTheRequestCameInByIsDeleted_TheStatusEmailIsStillSent()
    {
        var bed = OptedIn();
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request["sprk_regardingcommunication"] = new EntityReference("sprk_communication", Guid.Parse("04000000-0000-4000-8000-0000000000ca"));
        bed.Dataverse.Seed(request);

        await RunAsync(bed);

        Sent(bed)[0].Communication.InReplyToMessageId.Should().BeNull();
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

    /// <summary>
    /// Dev, 2026-12-29: Graph failed <c>createReply</c> and the requester was never told that the request was returned. A reply that provably
    /// did not go out is sent once more, unthreaded, with the same content. MUTATION: without the second send no approval email is sent.
    /// </summary>
    [Theory]
    [InlineData("GRAPH_SEND_FAILED", EmailChannelSender.SendOutcomeNotSent)]
    [InlineData(EmailChannelSender.ReplyParentNotFoundCode, null)]
    public async Task AReplyThatProvablyDidNotGoOut_IsSentOnceUnthreaded_AndIsNoFailure(string code, string? outcome)
    {
        var bed = OptedIn();
        var replies = FailReplies(bed, code, outcome);

        var runId = await RunAsync(bed);

        replies.Should().ContainSingle("the approval email replies to the first one");
        Texts(bed).Should().Equal(InReviewText, AwaitingApprovalText);
        var resent = Sent(bed)[1].Communication;
        resent.InReplyToMessageId.Should().BeNull();
        resent.ReplyParentSetByServer.Should().BeFalse();
        resent.Should().BeEquivalentTo(replies[0], o => o.Excluding(c => c.InReplyToMessageId).Excluding(c => c.ReplyParentSetByServer));
        Failures(bed, runId).Should().BeEmpty();
    }

    /// <summary>
    /// The address and the opt-in are read again before the resend: a change made while the reply was failing means no second email.
    /// MUTATION: without that read, the old address gets an email in both cases.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChangeWhileTheReplyFails_MeansNoResend(bool addressChanged)
    {
        var bed = OptedIn();
        FailReplies(bed, "GRAPH_SEND_FAILED", EmailChannelSender.SendOutcomeNotSent);
        var fail = bed.Status.Channel.ReplyFault!;
        bed.Status.Channel.ReplyFault = request =>
        {
            var row = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
            if (addressChanged)
            {
                row = bed.Dataverse.Get("contact", row.GetAttributeValue<EntityReference>("sprk_requestedby").Id);
                row["emailaddress1"] = "someone-new@example.test";
            }
            else
            {
                row["sprk_sendemailupdates"] = false;
            }

            bed.Dataverse.Seed(row);
            return fail(request);
        };

        var runId = await RunAsync(bed);

        Texts(bed).Should().Equal([InReviewText], "only the first email, sent before the change");
        if (addressChanged)
        {
            Failures(bed, runId).Should().Contain(
                IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.AwaitingApproval), IntakeStatusNotifier.Codes.SendFailed);
        }
        else
        {
            Failures(bed, runId).Should().BeEmpty();
        }
    }

    /// <summary>
    /// The resent email is stored in the parent's thread and follows that thread's rules, as the reply would have been.
    /// MUTATION: without the thread on the resend, the row of a Private thread is not internal-only.
    /// </summary>
    [Theory]
    [InlineData(100000000, false)] // Open
    [InlineData(100000001, true)] // Private
    public async Task TheResentEmail_KeepsTheParentsThread_AndItsPrivacy(int privacyState, bool internalOnly)
    {
        var bed = OptedIn();
        var thread = Guid.Parse("02000000-0000-4000-8000-0000000000d1");
        bed.Dataverse.Seed(new Entity("sprk_communicationthread", thread) { ["sprk_privacystate"] = new OptionSetValue(privacyState) });
        SeedParent(bed, row => row["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", thread));
        FailReplies(bed, "GRAPH_SEND_FAILED", EmailChannelSender.SendOutcomeNotSent);

        await RunAsync(bed);

        Sent(bed).Should().HaveCount(2).And.OnlyContain(s => s.Communication.ThreadId == thread && s.Communication.InReplyToMessageId == null);
        var rows = bed.Dataverse.All("sprk_communication")
            .Where(r => r.GetAttributeValue<string>("sprk_internetmessageid") != "<origin@example.test>").ToList();
        rows.Should().NotBeEmpty().And.OnlyContain(r => r.GetAttributeValue<bool>("sprk_isinternalonly") == internalOnly);
    }

    /// <summary>A reply that may have gone out is never followed by another email. MUTATION: resending on any failure sends a second one.</summary>
    [Theory]
    [InlineData(EmailChannelSender.SendOutcomeUnknown)]
    [InlineData(null)] // no outcome is not "not sent"
    public async Task AReplyWhoseOutcomeIsUnknown_IsNotSentAgain_AndIsRecorded(string? outcome)
    {
        var bed = OptedIn();
        FailReplies(bed, "GRAPH_SEND_FAILED", outcome);

        var runId = await RunAsync(bed);

        Texts(bed).Should().Equal(InReviewText);
        Failures(bed, runId).Should().Contain(
            IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.AwaitingApproval), IntakeStatusNotifier.Codes.SendFailed);
    }

    /// <summary>Makes the mail channel fail every threaded reply with this problem; returns the replies it was asked for.</summary>
    private static List<SendCommunicationRequest> FailReplies(IntakeRunTestBed bed, string code, string? outcome)
    {
        var replies = new List<SendCommunicationRequest>();
        bed.Status.Channel.ReplyFault = request =>
        {
            replies.Add(request.Communication);
            return new SdapProblemException(code, "Email Send Failed", "test", 500,
                outcome is null ? null : new Dictionary<string, object> { [EmailChannelSender.SendOutcomeExtension] = outcome });
        };
        return replies;
    }

    // ── FR-12 (d): the channel default ────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(IntakeChannels.Email, true)]
    [InlineData(IntakeChannels.FrontDoor, false)]
    [InlineData(IntakeChannels.Console, false)]
    [InlineData(IntakeChannels.Copilot, false)]
    [InlineData(null, false)]
    public void NewRequests_AreOptedInForTheEmailChannelOnly(int? channel, bool expected) =>
        IntakeChannels.DefaultSendEmailUpdates(channel).Should().Be(expected);

    // ── Negative cases ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ASendThatFails_DoesNotThrowOutOfTheStageWrite_RecordsAdminAttention_AndIsNeverSentAgain()
    {
        var bed = OptedIn();
        bed.Status.Channel.Fault = () => new InvalidOperationException("graph is down");

        var runId = await RunAsync(bed);

        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval, "the stage write stands");
        Failures(bed, runId).Should().Contain(IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.AwaitingApproval), IntakeStatusNotifier.Codes.SendFailed);
        Failures(bed, runId).Values.Should().OnlyContain(c => c == IntakeStatusNotifier.Codes.SendFailed, "codes only: no address, no exception text");
        RunErrorCode(bed, runId).Should().BeNull("the failure is a run-state entry, not the error columns");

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
        Failures(bed, runId).Values.Should().NotBeEmpty().And.OnlyContain(c => c == IntakeStatusNotifier.Codes.Unavailable);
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
        Failures(bed, runId).Should().Contain(IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.InReview), IntakeStatusNotifier.Codes.NoRecipient);

        IntakeStatusTestRig.OptIn(bed.Dataverse, IntakeRunTestBed.RequestId); // an address is added; the same transition is delivered again
        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None);

        Texts(bed).Should().Equal(InReviewText);
    }

    // ── A run that enters a stage again is a new transition ───────────────────────────────────────────────

    [Fact]
    public async Task Reject_ThenAnotherRun_SendsASecondApprovalEmail_ButNoSecondInReview_AndTheRejectionItsOwn()
    {
        var bed = new IntakeApprovalTestBed();
        Arrange(bed.Run);
        await bed.AwaitingApprovalAsync();
        bed.SetClaimer(Alice.ContactId);

        (await bed.Service().RejectAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None)).Outcome.Should().Be(IntakeApprovalOutcome.Done);
        (await bed.Service().RejectAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None)).Outcome.Should().Be(IntakeApprovalOutcome.Done, "a repeat");
        Texts(bed.Run).Should().Equal(InReviewText, AwaitingApprovalText, InReviewText); // Receive, Approve, then the rejection back to In review

        await RunAsync(bed.Run, "second-pass");

        // The second run's Receive wrote In review over the In review the rejection already told the requester about: no second email (F1-3).
        Texts(bed.Run).Should().Equal(InReviewText, AwaitingApprovalText, InReviewText, AwaitingApprovalText);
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

    // ── Task 041: a run finished without documents ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ARunFinishedWithoutDocuments_TellsTheRequesterThatOnce_OverAFailedLastWriteAndARedelivery()
    {
        var bed = OptedIn();
        var runId = await bed.HeldAtReturnAsync(IntakeRunCodes.ReturnReleaseFailed, CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted);
        (bed.Door.HoldWith, bed.Door.HoldDetail) = (null, null);
        await bed.Store.RecordRedriveAsync(runId, CancellationToken.None, requireHeld: true, "admin-1", withoutDocuments: true);
        var failures = 0;
        bed.Dataverse.RunWriteHook = (_, fields) =>
            fields.TryGetValue(IntakeRunStore.RunStatus, out var status) && status is OptionSetValue { Value: (int)ProcessingJobStatus.Completed } && failures++ == 0
                ? new TimeoutException("Test: the last run write timed out.")
                : null;

        for (var delivery = 0; delivery < 3; delivery++)
        {
            try
            {
                await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
            }
            catch (TimeoutException)
            {
                // The delivery that ended after the email: the next one does the step again.
            }
        }

        failures.Should().BeGreaterThan(1, "the last write failed once and was done again");
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        Texts(bed).Should().Equal(InReviewText, AwaitingApprovalText, "Your request has been reviewed. No documents are returned with it.");
    }

    [Theory]
    [InlineData(true, IntakeStatusCycles.ReturnWithoutDocuments)]
    [InlineData(false, IntakeStatusCycles.Return)]
    public async Task TheHandler_NamesTheReturnByTheRunsDecision(bool withoutDocuments, string cycleKey)
    {
        var bed = OptedIn();
        var runId = await bed.HeldAtReturnAsync(IntakeRunCodes.ReturnReleaseFailed, CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted);
        (bed.Door.HoldWith, bed.Door.HoldDetail) = (null, null);
        await bed.Store.RecordRedriveAsync(runId, CancellationToken.None, requireHeld: true, "admin-1", withoutDocuments);

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        bed.Status.Markers.Claimed.Keys.Where(k => k.StartsWith($"intake-status:{runId:N}:{IntakeRequestStages.Returned}:", StringComparison.Ordinal))
            .Should().Equal(IntakeStatusNotifier.MarkerKey(new IntakeStageChange(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.Returned, cycleKey)));
    }

    [Theory]
    [InlineData(IntakeStatusCycles.Return, ReturnedText)]
    [InlineData(IntakeStatusCycles.ReturnWithoutDocuments, IntakeDoorReturnBase.WithoutDocumentsText)]
    public async Task TheReturnedEmail_SaysWhatTheCycleNames_Once(string cycleKey, string text)
    {
        var bed = OptedIn();
        var runId = await bed.CreateRunAsync("return-pass");

        for (var write = 0; write < 2; write++)
        {
            await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.Returned, makeCurrentRun: true, cycleKey, CancellationToken.None);
        }

        Texts(bed).Should().Equal(text);
    }

    // ── Task 043: the email door's return email is the requester's notice of the return ────────────────────────

    [Theory]
    [InlineData(IntakeChannels.Email, false)]
    [InlineData(IntakeChannels.FrontDoor, true)]
    [InlineData(IntakeChannels.Console, true)]
    [InlineData(IntakeChannels.Copilot, true)]
    public async Task ReturnedIsEmailedOnEveryChannelButEmail_AndTheOtherStagesOnEveryChannel(int channel, bool returnedIsEmailed)
    {
        var bed = OptedIn();
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request[IntakeRunStore.RequestChannel] = new OptionSetValue(channel);
        bed.Dataverse.Seed(request);
        var runId = await bed.CreateRunAsync("return-pass");

        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None);
        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.Returned, makeCurrentRun: false, IntakeStatusCycles.Return, CancellationToken.None);

        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        Texts(bed).Should().Equal(returnedIsEmailed ? [InReviewText, ReturnedText] : [InReviewText]);
        bed.Status.Markers.Claimed.ContainsKey(IntakeStatusNotifier.MarkerKey(
                new IntakeStageChange(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.Returned, IntakeStatusCycles.Return)))
            .Should().Be(returnedIsEmailed, "a status email that is not sent uses no marker");
        Failures(bed, runId).Should().BeEmpty();
    }

    [Fact]
    public async Task TheHandler_NamesTheReturnOfARunWithNothingToReturn_AndEmailsItOnce_OverAFailedLastWrite()
    {
        var bed = OptedIn();
        bed.Harness.ResultOf = (_, _) => new() { ApprovalRequired = false, NothingToReturn = true };
        var runId = await bed.CreateRunAsync();
        var failures = 0;
        bed.Dataverse.RunWriteHook = (_, fields) =>
            fields.TryGetValue(IntakeRunStore.RunStatus, out var status) && status is OptionSetValue { Value: (int)ProcessingJobStatus.Completed } && failures++ == 0
                ? new TimeoutException("Test: the last run write timed out.")
                : null;

        (await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        (await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        Texts(bed).Should().Equal(InReviewText, IntakeDoorReturnBase.NothingToReturnText);
        bed.Door.Keys.Should().ContainSingle("the Return stage was stored before the last write failed");
    }

    [Theory]
    [InlineData(IntakeChannels.Email)]
    [InlineData(IntakeChannels.FrontDoor)]
    [InlineData(IntakeChannels.Console)]
    [InlineData(IntakeChannels.Copilot)]
    public async Task ARunWithNothingToReturn_IsEmailedOnceOnEveryChannel_InItsOwnWords(int channel)
    {
        var bed = OptedIn();
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request[IntakeRunStore.RequestChannel] = new OptionSetValue(channel);
        bed.Dataverse.Seed(request);
        var runId = await bed.CreateRunAsync("return-pass");

        for (var write = 0; write < 2; write++)
        {
            await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.Returned, makeCurrentRun: true, IntakeStatusCycles.ReturnNothing, CancellationToken.None);
        }

        Texts(bed).Should().Equal("Your report was received and sent to docketing for review. Nothing is docketed until a person confirms it.");
    }

    /// <summary>
    /// Owner 2026-12-31: a Front Door or email requester is always told that their report went to docketing; the other doors need the opt-in.
    /// MUTATION: asking the opt-in alone sends nothing in the first four cases; leaving out the channel emails the last three.
    /// </summary>
    [Theory]
    [InlineData(IntakeChannels.FrontDoor, false, 1)]
    [InlineData(IntakeChannels.FrontDoor, null, 1)]
    [InlineData(IntakeChannels.Email, false, 1)]
    [InlineData(IntakeChannels.Email, null, 1)]
    [InlineData(IntakeChannels.Console, false, 0)]
    [InlineData(IntakeChannels.Copilot, false, 0)]
    [InlineData(null, false, 0)]
    public async Task ARunWithNothingToReturn_WithoutTheOptIn_IsEmailedOnceForFrontDoorAndEmailOnly(int? channel, bool? optIn, int emails)
    {
        var bed = OnChannel(channel, optIn);
        var runId = await bed.CreateRunAsync("return-pass");

        for (var write = 0; write < 2; write++)
        {
            await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.Returned, makeCurrentRun: true, IntakeStatusCycles.ReturnNothing, CancellationToken.None);
        }

        Texts(bed).Should().Equal(Enumerable.Repeat(IntakeDoorReturnBase.NothingToReturnText, emails));
        Sent(bed).Should().NotContain(s => s.Communication.To!.Single() != IntakeStatusTestRig.RequesterAddress);
        Failures(bed, runId).Should().BeEmpty();
    }

    /// <summary>Every other change still needs the opt-in, on the same two doors. MUTATION: leaving out the cycle emails all of these.</summary>
    [Theory]
    [InlineData(IntakeRequestStages.InReview, IntakeStatusCycles.Receive)]
    [InlineData(IntakeRequestStages.NeedsTriage, IntakeStatusCycles.Triage)]
    [InlineData(IntakeRequestStages.AwaitingApproval, IntakeStatusCycles.Approve)]
    [InlineData(IntakeRequestStages.Returned, IntakeStatusCycles.Return)]
    [InlineData(IntakeRequestStages.Returned, IntakeStatusCycles.ReturnWithoutDocuments)]
    public async Task EveryOtherChange_WithoutTheOptIn_IsNotEmailed(int stage, string cycleKey)
    {
        foreach (var channel in new[] { IntakeChannels.FrontDoor, IntakeChannels.Email })
        {
            var bed = OnChannel(channel, optIn: false);
            var runId = await bed.CreateRunAsync("return-pass");

            await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, stage, makeCurrentRun: true, cycleKey, CancellationToken.None);

            Sent(bed).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task ARunWithNothingToReturn_IsNotEmailed_WhenStatusEmailsAreOff()
    {
        var bed = OnChannel(IntakeChannels.FrontDoor, optIn: false, enabled: false);
        var runId = await bed.CreateRunAsync("return-pass");

        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.Returned, makeCurrentRun: true, IntakeStatusCycles.ReturnNothing, CancellationToken.None);

        Sent(bed).Should().BeEmpty();
    }

    /// <summary>
    /// The second read before a resend asks the same question as the first. MUTATION: asking the opt-in alone there, or not reading the
    /// channel, loses the email.
    /// </summary>
    [Fact]
    public async Task ARunWithNothingToReturn_WithoutTheOptIn_IsSentAsANewMessage_WhenItsReplyWasNotSent()
    {
        var bed = OnChannel(IntakeChannels.Email, optIn: false);
        SeedParent(bed, _ => { });
        var replies = FailReplies(bed, "GRAPH_SEND_FAILED", EmailChannelSender.SendOutcomeNotSent);
        var runId = await bed.CreateRunAsync("return-pass");

        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.Returned, makeCurrentRun: true, IntakeStatusCycles.ReturnNothing, CancellationToken.None);

        replies.Should().ContainSingle();
        Texts(bed).Should().Equal(IntakeDoorReturnBase.NothingToReturnText);
        // The double returns the whole row whatever was asked, so the columns of both reads are checked here.
        bed.Dataverse.Mock.Invocations
            .Where(i => i.Method.Name == nameof(Spaarke.Dataverse.IGenericEntityService.RetrieveAsync) && (string)i.Arguments[0] == IntakeRunStore.RequestEntity)
            .Select(i => (string[])i.Arguments[2]).Where(c => c.Contains(IntakeStatusNotifier.RequestSendEmailUpdates))
            .Should().HaveCount(2).And.OnlyContain(c => c.Contains(IntakeRunStore.RequestChannel));
        Failures(bed, runId).Should().BeEmpty();
    }

    private static IntakeRunTestBed OnChannel(int? channel, bool? optIn, bool enabled = true)
    {
        var bed = OptedIn(enabled);
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request[IntakeRunStore.RequestChannel] = channel is { } value ? new OptionSetValue(value) : null;
        request[IntakeStatusNotifier.RequestSendEmailUpdates] = optIn;
        bed.Dataverse.Seed(request);
        return bed;
    }

    // ── Review F1-3: a write that leaves the stage as it was does not email, and neither does its redelivery ──

    [Fact]
    public async Task AWriteThatLeavesTheStageAsItWas_ClaimsTheMarkerWithoutSending_AndItsRedeliveryDoesNotEmail()
    {
        var bed = new IntakeApprovalTestBed();
        Arrange(bed.Run);
        await bed.AwaitingApprovalAsync();
        bed.SetClaimer(Alice.ContactId);
        (await bed.Service().RejectAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None)).Outcome.Should().Be(IntakeApprovalOutcome.Done);
        var sentBefore = Texts(bed.Run).Count;
        var secondRun = await bed.Run.CreateRunAsync("second-pass");

        // The request shows In review (the rejection) and the old run is terminal: the second run becomes current and writes In review over it.
        await bed.Run.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, secondRun, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None);
        await bed.Run.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, secondRun, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None); // redelivery

        Texts(bed.Run).Should().HaveCount(sentBefore, "the requester was told In review by the rejection; neither the write nor its redelivery emails");
        bed.Run.Status.Markers.Claimed.Keys.Should().Contain(
            IntakeStatusNotifier.MarkerKey(new IntakeStageChange(IntakeRunTestBed.RequestId, secondRun, IntakeRequestStages.InReview, IntakeStatusCycles.Receive)));
    }

    // ── Review F1-2: the thread parent is a usable Internet-Message-Id or there is none ────────────────────

    private static void SeedParent(IntakeRunTestBed bed, Action<Entity> change)
    {
        var parent = new Entity("sprk_communication", Guid.NewGuid())
        {
            ["sprk_regardingservicerequest"] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email),
            ["sprk_direction"] = new OptionSetValue((int)CommunicationDirection.Incoming),
            ["sprk_isinternalonly"] = false,
            ["sprk_to"] = IntakeStatusTestRig.Mailbox,
            ["sprk_from"] = IntakeStatusTestRig.RequesterAddress,
            ["sprk_internetmessageid"] = "<origin@example.test>",
            ["createdon"] = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc),
        };
        change(parent);
        bed.Dataverse.Seed(parent);
    }

    // ── uac-r2 access read of #3518: the parent must be a message the requester sent or received ──────────

    [Fact]
    public async Task AThreadBetweenTheMailboxAndAThirdPartyOnly_IsNeverAParent_TheFirstEmailGoesOutUnthreaded()
    {
        var bed = OptedIn();
        SeedParent(bed, parent =>
        {
            parent["sprk_direction"] = new OptionSetValue((int)CommunicationDirection.Outgoing);
            parent["sprk_from"] = IntakeStatusTestRig.Mailbox;
            parent["sprk_to"] = "counsel@thirdparty.example.test";
            parent["sprk_cc"] = "someone-else@thirdparty.example.test";
        });

        await RunAsync(bed);

        var sent = Sent(bed);
        sent.Should().HaveCount(2);
        sent[0].Communication.InReplyToMessageId.Should().BeNull("the requester is on no line of that email");
        sent[0].Communication.ReplyParentSetByServer.Should().BeFalse();
        sent[1].Communication.InReplyToMessageId.Should().Be("<status-1@example.test>", "the first status email went To the requester");
    }

    [Fact]
    public async Task AnEarlierThirdPartyEmail_IsSkipped_TheRequestersOwnLaterEmailIsTheParent()
    {
        var bed = OptedIn();
        SeedParent(bed, parent =>
        {
            parent["sprk_from"] = "counsel@thirdparty.example.test";
            parent["sprk_internetmessageid"] = "<third-party@example.test>";
            parent["createdon"] = new DateTime(2026, 10, 30, 8, 0, 0, DateTimeKind.Utc);
        });
        SeedParent(bed, _ => { }); // the requester's own email, later

        await RunAsync(bed);

        Sent(bed).Should().HaveCount(2).And.OnlyContain(s => s.Communication.InReplyToMessageId == "<origin@example.test>");
    }

    [Fact]
    public async Task ARequesterOnCcOnly_StillMakesTheEmailAParent()
    {
        var bed = OptedIn();
        SeedParent(bed, parent =>
        {
            parent["sprk_from"] = "colleague@example.test";
            parent["sprk_cc"] = "Requester@Example.Test"; // address case does not matter
        });

        await RunAsync(bed);

        Sent(bed).Should().HaveCount(2).And.OnlyContain(s => s.Communication.InReplyToMessageId == "<origin@example.test>");
    }

    [Theory]
    [InlineData("graphOnly")]       // BFF sends keep their correlation id in sprk_graphmessageid: never a message id
    [InlineData("internalOnly")]    // a reply quotes its parent to the requester
    [InlineData("flagUnknown")]     // an unknown flag is not "open"
    [InlineData("notEmail")]
    [InlineData("otherMailbox")]    // not a message the sending mailbox holds
    public async Task AParentThatIsNotUsable_IsNeverRepliedTo_TheFirstEmailGoesOutUnthreaded(string flaw)
    {
        var bed = OptedIn();
        SeedParent(bed, parent =>
        {
            switch (flaw)
            {
                case "graphOnly":
                    parent.Attributes.Remove("sprk_internetmessageid");
                    parent["sprk_graphmessageid"] = "cccccccc-0000-4000-8000-000000000001";
                    break;
                case "internalOnly":
                    parent["sprk_isinternalonly"] = true;
                    break;
                case "flagUnknown":
                    parent.Attributes.Remove("sprk_isinternalonly");
                    break;
                case "notEmail":
                    parent["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Message);
                    break;
                case "otherMailbox":
                    parent["sprk_to"] = "elsewhere@example.test";
                    break;
            }
        });

        await RunAsync(bed);

        var sent = Sent(bed);
        sent.Should().HaveCount(2, "no usable parent never stops a status email");
        sent[0].Communication.InReplyToMessageId.Should().BeNull();
        sent[0].Communication.ReplyParentSetByServer.Should().BeFalse();
    }

    [Fact]
    public async Task ASendWithNoMessageId_LeavesTheNextEmailUnthreaded_AndItStillSends()
    {
        var bed = OptedIn();
        bed.Status.Channel.WithoutMessageIds = true; // the Sent Items read-back found no Internet-Message-Id

        await RunAsync(bed);

        var sent = Sent(bed);
        Texts(bed).Should().Equal(InReviewText, AwaitingApprovalText);
        sent[1].Communication.InReplyToMessageId.Should().BeNull("the first status email has no message id to reply to; its Graph id is a correlation id, not a message id");
    }

    // ── Review F4: a failed status email is a run-state entry that outlives the run and a hold ────────────

    [Fact]
    public async Task AFailureAtNeedsTriage_SurvivesTheRunCompleting_AndTheAdminReadShowsIt()
    {
        var bed = new IntakeApprovalTestBed();
        Arrange(bed.Run);
        bed.Run.Status.Channel.Fault = () => new InvalidOperationException("graph is down");

        await bed.NeedsTriageAsync(); // the triage step writes Needs triage, then the run completes (its terminal write clears the error columns)

        var run = bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, bed.RunId);
        run.GetAttributeValue<OptionSetValue>(IntakeRunStore.RunStatus).Value.Should().Be((int)Sprk.Bff.Api.Models.ProcessingJobStatus.Completed);
        run.GetAttributeValue<string>(IntakeRunStore.RunErrorCode).Should().BeNull("the terminal write cleared the error columns");
        Failures(bed.Run, bed.RunId).Should().Contain(IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.NeedsTriage), IntakeStatusNotifier.Codes.SendFailed);

        var admin = await bed.Run.Store.ReadRunAdminAsync(bed.RunId, CancellationToken.None);
        admin!.State!.StatusEmailFailures.Should().ContainKey(IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.NeedsTriage));
    }

    /// <summary>#5147: a mailbox that is not enabled for sending sends nothing, and the run says so.</summary>
    [Fact]
    public async Task AMailboxNotEnabledForSending_SendsNoStatusEmail_AndTheFailureIsRecorded()
    {
        var bed = OptedIn();
        bed.Status.MailboxNotEnabledForSending = true;

        var runId = await RunAsync(bed);

        Sent(bed).Should().BeEmpty();
        Failures(bed, runId).Should().Contain(IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.InReview), IntakeStatusNotifier.Codes.SendFailed);
        Failures(bed, runId).Should().Contain(IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.AwaitingApproval), IntakeStatusNotifier.Codes.SendFailed);
    }

    [Fact]
    public async Task AFailureOnAHeldRun_IsRecordedInItsState_AndTheHoldsOwnErrorTextIsKept()
    {
        var bed = OptedIn();
        var runId = await bed.CreateRunAsync();
        var held = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(held.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.Held = new IntakeRunHold("Analyse", IntakeRunCodes.HarnessDisabled, DateTimeOffset.UtcNow);
        held[IntakeRunStore.RunState] = state.Serialize();
        held[IntakeRunStore.RunErrorCode] = IntakeRunCodes.HarnessDisabled;
        held[IntakeRunStore.RunErrorMessage] = "held for an administrator";
        bed.Dataverse.Seed(held);
        bed.Status.Channel.Fault = () => new InvalidOperationException("graph is down");

        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None);

        var after = StateOf(bed, runId);
        after.Held.Should().NotBeNull("the hold stands");
        after.StatusEmailFailures.Should().ContainKey(IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.InReview));
        RunErrorCode(bed, runId).Should().Be(IntakeRunCodes.HarnessDisabled, "the hold's own text is the more urgent");
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorMessage).Should().Be("held for an administrator");
    }
}
