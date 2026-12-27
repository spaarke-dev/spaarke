// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Intake/**`
//   - Justification: spaarke-intake-pipeline-r1 task 043 (FR-20). The one external email of a request with its documents: who gets it,
//     which file versions it carries, at most once.

using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;
using Send = Sprk.Bff.Api.Tests.Integration.DataMutation.Communication.CommunicationServiceEmailAttachmentReadCharacterizationTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 043 (FR-20): the email door's Return (<see cref="EmailReturn"/>) over an in-memory Dataverse with the
/// REAL release, requester and thread rules. The door's seams are the test's: the SPE version read, the BFF-identity provenance check, the
/// output's file (item id, size) and the send; one test runs the send through the REAL <see cref="CommunicationService"/>.
/// </summary>
public class EmailReturnTests
{
    private const string Document = "sprk_document";
    private const string Communication = "sprk_communication";
    private const string Mailbox = "legal@example.com";
    private const string Requester = "requester@example.com";
    private const string Attorney = "attorney@example.com";
    private const string AttorneyName = "Alex O'Attorney <Legal>";
    private const string ParentMessageId = "<origin-1@mail.example.com>";
    private const string RequestNumber = "SR-0043";
    private const string Approved = "v1";

    private static readonly Guid RunId = Guid.Parse("04300000-0000-4000-8000-0000000000a1");
    private static readonly Guid RequestId = Guid.Parse("04300000-0000-4000-8000-0000000000a2");
    private static readonly Guid RequesterContact = Guid.Parse("04300000-0000-4000-8000-0000000000c1");
    private static readonly Guid AttorneyContact = Guid.Parse("04300000-0000-4000-8000-0000000000c2");
    private static readonly Guid OriginEmail = Guid.Parse("04300000-0000-4000-8000-0000000000e1");

    private static readonly Guid External = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.ExternalRole);
    private static readonly Guid Clean = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.CleanRole);
    private static readonly Guid Redline = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.RedlineRole);
    private static readonly Guid External1 = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.ExternalRole, 1);
    private static readonly Guid Clean1 = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.CleanRole, 1);
    private static readonly Guid Redline1 = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.RedlineRole, 1);

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly Dictionary<string, string> _markers = new(StringComparer.Ordinal);
    private readonly TestOptionsMonitor _options = new(new IntakePipelineOptions());

    /// <summary>What happened, in order: <c>transaction</c>, <c>marker:{name}={key|null}</c>, <c>send</c>.</summary>
    private readonly List<string> _events = new();

    private readonly List<SendCommunicationRequest> _sent = new();
    /// <summary>The fault of a marker write, chosen by the value written (null: the removal).</summary>
    private Func<string?, Exception?>? _markerFault;

    /// <summary>The run's re-drive count, as an administrator's re-drive leaves it.</summary>
    private void Redrive(int count) => _world.Set(IntakeRunStore.RunEntity, RunId, IntakeRunStore.RunRedriveCount, count);

    public EmailReturnTests()
    {
        _options.CurrentValue.Doors[IntakeMailboxStep.Door] = true;
        _world.Add(IntakeRunStore.RunEntity, RunId,
            (IntakeRunStore.RunJobType, new OptionSetValue((int)ProcessingJobType.IntakeRun)));
        _world.Add("contact", RequesterContact, ("emailaddress1", Requester));
        _world.Add("contact", AttorneyContact, ("emailaddress1", Attorney), ("fullname", AttorneyName));
        _world.Add(IntakeRunStore.RequestEntity, RequestId,
            ("sprk_servicerequestnumber", RequestNumber),
            ("sprk_requestedby", new EntityReference("contact", RequesterContact)),
            (IntakeRunStore.RequestClaimedBy, new EntityReference("contact", AttorneyContact)),
            (IntakeRequestSubmitService.RequestCommunication, new EntityReference(Communication, OriginEmail)));
        // The requester's original mail. Its From is another address of theirs: the recipient is the contact's, never this.
        _world.Add(Communication, OriginEmail,
            ("sprk_communicationid", OriginEmail),
            ("sprk_communicationtype", new OptionSetValue((int)CommunicationType.Email)),
            ("sprk_isinternalonly", false),
            ("sprk_internetmessageid", ParentMessageId),
            ("sprk_from", "raw-from@example.com"),
            ("sprk_to", Mailbox),
            ("sprk_cc", Requester),
            ("createdon", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
        foreach (var output in new[] { External, Clean, Redline })
            PlantOutput(output);
    }

    // ── FR-20 (a), (b): one reply, the approved versions ────────────────────────────────────────────────────────

    [Fact]
    public async Task ApprovedRun_ReleasesThenSendsOneReply_ToTheRequester_CcTheAttorney_WithTheApprovedVersions()
    {
        var door = Door();

        var outcome = await door.ReturnAsync(Context(), default);

        door.Channel.Should().Be(IntakeChannels.Email);
        outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
        var email = _sent.Should().ContainSingle().Subject;
        email.SendMode.Should().Be(SendMode.SharedMailbox, "never a send as a person");
        email.CommunicationType.Should().Be(CommunicationType.Email);
        email.FromMailbox.Should().Be(Mailbox);
        email.To.Should().Equal(Requester);
        email.Cc.Should().Equal(Attorney);
        email.Bcc.Should().BeNull();
        email.InReplyToMessageId.Should().Be(ParentMessageId);
        email.ReplyParentSetByServer.Should().BeTrue();
        email.Associations.Should().ContainSingle().Which.EntityId.Should().Be(RequestId);
        email.AttachmentDocumentIds.Should().Equal(External.ToString("D"), Clean.ToString("D"));
        email.PinnedAttachments.Should().Equal(
            new CommunicationPostSendAttachment(External.ToString("D"), Approved, $"item-{External:N}"),
            new CommunicationPostSendAttachment(Clean.ToString("D"), Approved, $"item-{Clean:N}"));
        _events.Should().Equal(
            "transaction", $"marker:{EmailReturn.EmailMarker}=intake-return-email:{RunId:N}", "send",
            $"marker:{EmailReturn.EmailMarker}=intake-return-email:{RunId:N}:sent");
        StoredLevel(Redline).Should().Be(InheritedAccessPermission.Restricted);
    }

    [Fact]
    public async Task TwoSubjects_AttachBothSubjectsExternalAndClean_AndNeverEitherRedline()
    {
        var door = Door();
        foreach (var output in new[] { External1, Clean1, Redline1 })
        {
            PlantOutput(output);
            door.Versions[output] = Approved;
        }

        var context = Context();
        var byRole = new Dictionary<string, Guid>(context.DocumentIdsByRole)
        {
            [IntakeSubjectKeys.Scope(NdaIntakeHarness.RedlineRole, 1)] = Redline1,
            [IntakeSubjectKeys.Scope(NdaIntakeHarness.ExternalRole, 1)] = External1,
            [IntakeSubjectKeys.Scope(NdaIntakeHarness.CleanRole, 1)] = Clean1,
        };
        var approved = new Dictionary<Guid, string>(context.ApprovedVersions) { [External1] = Approved, [Clean1] = Approved, [Redline1] = Approved };

        var outcome = await door.ReturnAsync(context with { DocumentIdsByRole = byRole, ApprovedVersions = approved, SubjectCount = 2 }, default);

        outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
        _sent.Should().ContainSingle().Which.AttachmentDocumentIds.Should()
            .Equal(new[] { External, Clean, External1, Clean1 }.Select(id => id.ToString("D")));
    }

    [Fact]
    public async Task TheBody_NamesTheAttorneyEncoded_AndCarriesNoContent_AndTheLogsCarryNoAddressOrName()
    {
        foreach (var id in new[] { External, Clean, Redline })
            _world.Set(Document, id, "sprk_documentname", "Planted confidential clause text");
        _world.Set(IntakeRunStore.RequestEntity, RequestId, "sprk_name", "Planted request title");
        _world.Set(Communication, OriginEmail, "sprk_subject", "Planted subject");
        var door = Door();
        door.SendFault = new SdapProblemException("DAILY_SEND_LIMIT_REACHED", "Planted problem title", statusCode: 429);

        await door.ReturnAsync(Context(), default);
        door.SendFault = null;
        await door.ReturnAsync(Context(), default);

        var email = _sent.Should().ContainSingle().Subject;
        email.Body.Should().Be(
            "<p>Your request has been reviewed. The reviewed documents are attached.</p>"
            + $"<p>Request: {RequestNumber}</p><p>Reviewed by Alex O&#x27;Attorney &lt;Legal&gt;</p>");
        email.Subject.Should().Be($"Request {RequestNumber}: reviewed documents");
        _logs.AllText().Should().NotContainAny("Planted", "@example.com", "O'Attorney", "Alex");
    }

    // ── FR-20 (c): over the size limit ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OutputsOver35Mb_HoldWithTheAdminText_AndReleaseAndSendNothing()
    {
        var door = Door();
        door.Sizes[External] = CommunicationService.MaxTotalAttachmentSizeBytes;
        door.Sizes[Clean] = 1;

        var outcome = await door.ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        IntakeRunJobHandler.AttentionText(RunId, IntakeRunStage.Return, outcome.HoldCode!, outcome.Detail)
            .Should().Contain("outputs exceed the 35 MB email limit");
        NothingReleasedOrSent();
    }

    [Fact]
    public async Task AnOutputOverTheThreadedReplyFileLimit_HoldsBeforeTheRelease()
    {
        var door = Door();
        door.Sizes[Clean] = EmailChannelSender.MaxReplyAttachmentBytes + 1;

        var outcome = await door.ReturnAsync(Context(), default);

        outcome.Detail.Should().Be(EmailReturn.Holds.FileTooLargeForReply);
        NothingReleasedOrSent();
    }

    // ── FR-20 (d): at most one email ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARedeliveredReturn_SendsNoSecondEmail_AndWritesNothing()
    {
        await Door().ReturnAsync(Context(), default);
        _events.Clear();

        var again = await Door().ReturnAsync(Context(), default);

        again.Should().Be(IntakeDoorReturnOutcome.Returned);
        _sent.Should().ContainSingle();
        _events.Should().BeEmpty();
    }

    [Theory]
    [InlineData("DAILY_SEND_LIMIT_REACHED", null)]
    [InlineData("GRAPH_SEND_FAILED", "NotSent")]
    // The door's own pre-send refusals, one per family: attachments, storage check, record owner, reply parent, reply file size.
    [InlineData("ATTACHMENT_DOWNLOAD_FAILED", null)]
    [InlineData("document_storage_unverified", null)]
    [InlineData("record_owner_parent_unresolved", null)]
    [InlineData("sdap.communication.reply_parent_not_found", null)]
    [InlineData("sdap.communication.reply_attachment_too_large", null)]
    public async Task AProvableRefusal_TakesTheMarkerBackAndHolds_ThenTheReDriveSendsOnce(string code, string? sendOutcome)
    {
        var door = Door();
        door.SendFault = Problem(code, sendOutcome);

        var held = await door.ReturnAsync(Context(), default);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        held.Detail.Should().Be(EmailReturn.Holds.NotSent);
        _markers.Should().NotContainKey(EmailReturn.EmailMarker);

        door.SendFault = null;
        _events.Clear();
        (await door.ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        _sent.Should().ContainSingle();
        _events.Should().NotContain("transaction", "the released outputs read as already released");
    }

    [Theory]
    [InlineData("GRAPH_SEND_FAILED", "Unknown")]
    [InlineData(null, null)]
    public async Task AnUnknownOutcome_KeepsTheMarkerAndHolds_AndNeverSendsAgain(string? code, string? sendOutcome)
    {
        var door = Door();
        door.SendFault = code is null ? new TimeoutException("Test: the send timed out.") : Problem(code, sendOutcome);

        var held = await door.ReturnAsync(Context(), default);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        held.Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);
        _markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.UnknownKey(RunId, 0));

        door.SendFault = null;
        for (var retry = 0; retry < 2; retry++)
        {
            var again = await door.ReturnAsync(Context(), default);
            again.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed, "a retry or a redelivery is no administrator's answer");
            again.Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);
        }

        Redrive(1);
        (await door.ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        _sent.Should().BeEmpty("never a second attempt: the first may have gone out");
    }

    [Fact]
    public async Task AMarkerThatCannotBeTakenBack_HoldsWithItsOwnSubCode()
    {
        var door = Door();
        door.SendFault = Problem("DAILY_SEND_LIMIT_REACHED", null);
        _markerFault = value => value is null ? new TimeoutException("Test: the run write timed out.") : null;

        var held = await door.ReturnAsync(Context(), default);

        held.Detail.Should().Be(EmailReturn.Holds.MarkerNotReleased);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the send reports the stop as its own failure with an unknown outcome
    public async Task ADeliveryStoppedDuringTheSend_IsHeldOnRedelivery_AndReturnedOnlyOnTheReDrive(bool reportedAsSendFailure)
    {
        using var stop = new CancellationTokenSource();
        var door = Door();
        door.OnSend = () =>
        {
            stop.Cancel();
            throw reportedAsSendFailure ? Problem("GRAPH_SEND_FAILED", "Unknown") : new OperationCanceledException(stop.Token);
        };

        var interrupted = () => door.ReturnAsync(Context(), stop.Token);

        await interrupted.Should().ThrowAsync<OperationCanceledException>();
        _markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.EmailKey(RunId), "the marker stays as started");

        var redelivered = await Door().ReturnAsync(Context(), default);

        redelivered.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        redelivered.Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);
        _markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.UnknownKey(RunId, 0));

        Redrive(1);
        (await Door().ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        _sent.Should().BeEmpty("neither the redelivery nor the re-drive sends");
    }

    [Fact]
    public async Task ASentEmailThatCannotBeRecorded_IsStillReturned()
    {
        _markerFault = value => value == EmailReturn.SentKey(RunId) ? new TimeoutException("Test: the run write timed out.") : null;

        var outcome = await Door().ReturnAsync(Context(), default);

        outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
        _sent.Should().ContainSingle();
        _markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.EmailKey(RunId));
    }

    [Fact]
    public async Task AnUnknownOutcomeThatCannotBeRecorded_IsHeldAllTheSame()
    {
        _markerFault = value => value == EmailReturn.UnknownKey(RunId, 0) ? new TimeoutException("Test: the run write timed out.") : null;
        var door = Door();
        door.SendFault = new TimeoutException("Test: the send timed out.");

        var held = await door.ReturnAsync(Context(), default);

        held.Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);
        var redelivered = await Door().ReturnAsync(Context(), default);
        redelivered.Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown, "a marker still read as started holds the run");
        _sent.Should().BeEmpty();
    }

    [Fact]
    public async Task AReDriveBeforeTheUnknownOutcome_DoesNotCountAsItsAnswer()
    {
        Redrive(2);
        var door = Door();
        door.SendFault = new TimeoutException("Test: the send timed out.");
        await door.ReturnAsync(Context(), default);
        _markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.UnknownKey(RunId, 2));

        (await door.ReturnAsync(Context(), default)).Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);

        Redrive(3);
        (await door.ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        _sent.Should().BeEmpty();
    }

    [Fact]
    public async Task ARunWhoseReDriveCountCannotBeRead_IsHeldAgain()
    {
        _markers[EmailReturn.EmailMarker] = EmailReturn.UnknownKey(RunId, 0);
        _world.Set(IntakeRunStore.RunEntity, RunId, IntakeRunStore.RunJobType, null); // the admin read answers no run

        (await Door().ReturnAsync(Context(), default)).Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);

        _sent.Should().BeEmpty();
    }

    // ── Holds that release and send nothing ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheEmailDoorOff_Holds_AndReleasesAndSendsNothing()
    {
        _options.CurrentValue.Doors.Clear(); // absent: off

        var outcome = await Door().ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnUnavailable);
        outcome.Detail.Should().Be(EmailReturn.Holds.DoorOff);
        NothingReleasedOrSent();
    }

    [Theory]
    [InlineData("no requester", EmailReturn.Holds.NoRequester)]
    [InlineData("a requester with no address", EmailReturn.Holds.NoRequester)]
    [InlineData("no claimer", EmailReturn.Holds.NoAttorney)]
    [InlineData("an attorney with no address", EmailReturn.Holds.NoAttorney)]
    [InlineData("an attorney with no name", EmailReturn.Holds.NoAttorney)]
    [InlineData("no mailbox", EmailReturn.Holds.NoMailbox)]
    [InlineData("no message to reply to", EmailReturn.Holds.NoThreadParent)]
    [InlineData("only an internal-only message", EmailReturn.Holds.NoThreadParent)]
    [InlineData("a contact that cannot be read", EmailReturn.Holds.InputUnreadable)]
    [InlineData("a file whose size is unknown", EmailReturn.Holds.SizeUnreadable)]
    [InlineData("an output a person kept restricted", EmailReturn.Holds.OutputKeptRestricted)]
    public async Task AMissingInput_HoldsWithItsSubCode_AndReleasesAndSendsNothing(string shape, string detail)
    {
        var senders = Senders(Mailbox);
        switch (shape)
        {
            case "no requester":
                _world.Set(IntakeRunStore.RequestEntity, RequestId, "sprk_requestedby", null);
                break;
            case "a requester with no address":
                _world.Set("contact", RequesterContact, "emailaddress1", null);
                break;
            case "no claimer":
                _world.Set(IntakeRunStore.RequestEntity, RequestId, IntakeRunStore.RequestClaimedBy, null);
                break;
            case "an attorney with no address":
                _world.Set("contact", AttorneyContact, "emailaddress1", null);
                break;
            case "an attorney with no name":
                _world.Set("contact", AttorneyContact, "fullname", "  ");
                break;
            case "no mailbox":
                senders = Senders(null);
                break;
            case "no message to reply to":
                _world.Remove(Communication, OriginEmail);
                break;
            case "only an internal-only message":
                _world.Set(Communication, OriginEmail, "sprk_isinternalonly", true);
                break;
            case "a contact that cannot be read":
                _world.FailingRowReadsOf("contact", AttorneyContact);
                break;
        }

        var door = Door(senders);
        if (shape == "a file whose size is unknown")
            door.Sizes[Clean] = null;
        if (shape == "an output a person kept restricted")
            _world.Set(Document, Clean, AccessInheritance.Column, null); // Restricted with no until-return hold: a person's value

        var outcome = await door.ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        outcome.Detail.Should().Be(detail);
        _events.Should().BeEmpty("no transaction, no marker and no send");
        _sent.Should().BeEmpty();
        StoredLevel(External).Should().Be(InheritedAccessPermission.Restricted);
    }

    [Fact]
    public async Task AFileChangedSinceApproval_HoldsAndSendsNothing()
    {
        var door = Door();
        door.Versions[Clean] = "v2";

        var outcome = await door.ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be("output_version_changed");
        NothingReleasedOrSent();
    }

    // ── Through the real send ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ThroughTheRealSend_TheChannelGetsAnAppOnlyReply_WithTheApprovedVersionsBytes()
    {
        var external = new Send.SourceDoc(External, "drive-bu-north", $"item-{External:N}", "external.docx", Encoding.UTF8.GetBytes("external v1"));
        var clean = new Send.SourceDoc(Clean, "drive-bu-north", $"item-{Clean:N}", "clean.docx", Encoding.UTF8.GetBytes("clean v1"));
        var rig = await Send.BuildAsync([external, clean], mailbox: Mailbox);
        Send.Serve(rig.Documents, rig.Spe, external, clean);
        foreach (var doc in new[] { external, clean })
        {
            rig.Spe.Setup(s => s.GetCurrentVersionIdAsync(doc.DriveId, doc.ItemId, It.IsAny<CancellationToken>())).ReturnsAsync(Approved);
        }

        var door = Door();
        door.RealSend = rig.Sut;

        var outcome = await door.ReturnAsync(Context(), default);

        outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
        var sent = rig.Sender.LastRequest!;
        sent.UserMode.Should().BeFalse();
        sent.HttpContext.Should().BeNull();
        sent.FromAddress.Should().Be(Mailbox);
        sent.Communication.To.Should().Equal(Requester);
        sent.Communication.Cc.Should().Equal(Attorney);
        sent.Communication.InReplyToMessageId.Should().Be(ParentMessageId);
        sent.ReplyParentAuthorized.Should().BeTrue();
        sent.Attachments!.Select(a => Encoding.UTF8.GetString(a.Content)).Should().Equal("external v1", "clean v1");
    }

    // ── Pinned attachments on the send itself ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PinnedSend_ReadsThePinnedVersion_NotTheCurrentFile()
    {
        var (rig, doc) = await PinnedRigAsync("current v2");
        rig.Spe.Setup(s => s.GetCurrentVersionIdAsync(doc.DriveId, doc.ItemId, It.IsAny<CancellationToken>())).ReturnsAsync("v2");
        rig.Spe.Setup(s => s.DownloadFileVersionAsync(doc.DriveId, doc.ItemId, Approved, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes("approved v1")));

        await rig.Sut.SendAsync(PinnedRequest(doc));

        Encoding.UTF8.GetString(rig.Sender.LastRequest!.Attachments!.Single().Content).Should().Be("approved v1");
    }

    [Fact]
    public async Task PinnedSend_WhoseBytesPassTheCap_IsRefused_ThoughTheReportedSizeIsSmall()
    {
        var (rig, doc) = await PinnedRigAsync("small", reportedSize: 5);
        rig.Spe.Setup(s => s.GetCurrentVersionIdAsync(doc.DriveId, doc.ItemId, It.IsAny<CancellationToken>())).ReturnsAsync("v2");
        rig.Spe.Setup(s => s.DownloadFileVersionAsync(doc.DriveId, doc.ItemId, Approved, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(new byte[CommunicationService.MaxTotalAttachmentSizeBytes + 1]));

        var act = () => rig.Sut.SendAsync(PinnedRequest(doc));

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be("ATTACHMENT_LIMIT_EXCEEDED");
        rig.Sender.Sends.Should().Be(0);
    }

    [Fact]
    public async Task PinnedSend_WhoseReportedSizePassesTheCap_IsRefused()
    {
        var (rig, doc) = await PinnedRigAsync("small", reportedSize: CommunicationService.MaxTotalAttachmentSizeBytes + 1);
        rig.Spe.Setup(s => s.GetCurrentVersionIdAsync(doc.DriveId, doc.ItemId, It.IsAny<CancellationToken>())).ReturnsAsync(Approved);

        var act = () => rig.Sut.SendAsync(PinnedRequest(doc));

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be("ATTACHMENT_LIMIT_EXCEEDED");
        rig.Sender.Sends.Should().Be(0);
    }

    [Fact]
    public async Task PinnedSend_WhoseRowPointsAtAnotherItem_IsRefused()
    {
        var (rig, doc) = await PinnedRigAsync("small");
        var request = PinnedRequest(doc) with { PinnedAttachments = [new(doc.Id.ToString("D"), Approved, "another-item")] };

        var act = () => rig.Sut.SendAsync(request);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be("ATTACHMENT_VERSION_UNAVAILABLE");
        rig.Sender.Sends.Should().Be(0);
    }

    [Theory]
    [InlineData("fewer pins than documents")]
    [InlineData("out of order")]
    [InlineData("no version")]
    [InlineData("no drive item")]
    [InlineData("no documents")]
    [InlineData("send as user")]
    [InlineData("not an email")]
    public async Task PinnedSend_ThatIsMisalignedOrIncomplete_IsRefusedBeforeAnythingIsReadOrSent(string shape)
    {
        var rig = await Send.BuildAsync([]);
        var (first, second) = (Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"));
        CommunicationPostSendAttachment one = new(first, Approved, "item-1"), two = new(second, Approved, "item-2");
        var request = PlainRequest([first, second]) with { PinnedAttachments = [one, two] };
        request = shape switch
        {
            "fewer pins than documents" => request with { PinnedAttachments = [one] },
            "out of order" => request with { PinnedAttachments = [two, one] },
            "no version" => request with { PinnedAttachments = [one, two with { VersionId = " " }] },
            "no drive item" => request with { PinnedAttachments = [one, two with { DriveItemId = null }] },
            "no documents" => request with { AttachmentDocumentIds = null },
            "send as user" => request with { SendMode = SendMode.User },
            _ => request with { CommunicationType = CommunicationType.Message },
        };

        var act = () => rig.Sut.SendAsync(request);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Pinned attachments*");
        rig.Documents.Invocations.Should().BeEmpty();
        rig.Entities.Invocations.Should().BeEmpty();
        rig.Sender.Sends.Should().Be(0);
    }

    [Fact]
    public void ARequestBody_CannotSetThePins()
    {
        const string body = """
            {"to":["a@example.com"],"subject":"s","body":"b","attachmentDocumentIds":["d"],
             "pinnedAttachments":[{"documentId":"d","versionId":"1.0","driveItemId":"i"}],
             "PinnedAttachments":[{"documentId":"d","versionId":"1.0","driveItemId":"i"}]}
            """;

        var request = JsonSerializer.Deserialize<SendCommunicationRequest>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        request.AttachmentDocumentIds.Should().Equal("d");
        request.PinnedAttachments.Should().BeNull();
    }

    // ── seams and harness ───────────────────────────────────────────────────────────────────────────────────────

    private static SendCommunicationRequest PlainRequest(string[] documentIds) => new()
    {
        To = ["recipient@example.com"],
        Subject = "Reviewed documents",
        Body = "<p>Attached.</p>",
        AttachmentDocumentIds = documentIds,
    };

    private static SendCommunicationRequest PinnedRequest(Send.SourceDoc doc) => PlainRequest([doc.Id.ToString("D")]) with
    {
        PinnedAttachments = [new(doc.Id.ToString("D"), Approved, doc.ItemId)],
    };

    private static async Task<(Send.Rig Rig, Send.SourceDoc Doc)> PinnedRigAsync(string content, long? reportedSize = null)
    {
        var doc = Send.Doc("reviewed.docx", Encoding.UTF8.GetBytes(content), reportedSize: reportedSize);
        doc = doc with { Id = Guid.NewGuid() };
        var rig = await Send.BuildAsync([doc]);
        Send.Serve(rig.Documents, rig.Spe, doc);
        return (rig, doc);
    }

    private static SdapProblemException Problem(string code, string? sendOutcome) => new(
        code, "Test refusal", statusCode: 502,
        extensions: sendOutcome is null ? null : new Dictionary<string, object> { ["sendOutcome"] = sendOutcome });

    private static ApprovedSenderValidator Senders(string? mailbox)
    {
        var options = new CommunicationOptions
        {
            ApprovedSenders = mailbox is null ? [] : [new ApprovedSenderConfig { Email = mailbox, DisplayName = "Legal", IsDefault = true }],
            DefaultMailbox = mailbox,
        };
        return new ApprovedSenderValidator(
            Microsoft.Extensions.Options.Options.Create(options),
            new CommunicationAccountService(
                Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
                NullLogger<CommunicationAccountService>.Instance),
            Mock.Of<IDistributedCache>(),
            NullLogger<ApprovedSenderValidator>.Instance);
    }

    private TestDoor Door(ApprovedSenderValidator? senders = null)
    {
        var entities = SecureChildShareWorld.EntitiesOver(() => _world);
        entities
            .Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                _events.Add("transaction");
                foreach (var update in requests.Cast<Microsoft.Xrm.Sdk.Messages.UpdateRequest>())
                {
                    _world.UpdateIfVersion(update.Target.LogicalName, update.Target.Id, update.Target.RowVersion,
                        update.Target.Attributes.ToDictionary(a => a.Key, a => a.Value));
                }

                return Task.CompletedTask;
            });
        var release = new CoreAncestorResolver(entities.Object, SecureChildShareWorld.ColumnProbe(), _logs.CreateLogger<CoreAncestorResolver>());
        return new TestDoor(this, release, senders ?? Senders(Mailbox), entities.Object);
    }

    private IntakeReturnContext Context() => new()
    {
        RequestId = RequestId,
        RunId = RunId,
        IdempotencyKey = $"intake-return:{RunId:N}",
        DocumentIdsByRole = new Dictionary<string, Guid>
        {
            [NdaIntakeHarness.RedlineRole] = Redline,
            [NdaIntakeHarness.ExternalRole] = External,
            [NdaIntakeHarness.CleanRole] = Clean,
        },
        ReturnDocumentRoles = NdaIntakeHarness.ReturnRoles,
        ApprovedVersions = new Dictionary<Guid, string> { [Redline] = Approved, [External] = Approved, [Clean] = Approved },
        Markers = new Dictionary<string, string>(_markers, StringComparer.Ordinal),
        WriteMarkerAsync = (name, key, _) =>
        {
            if (_markerFault?.Invoke(key) is { } fault)
                throw fault;
            _events.Add($"marker:{name}={key ?? "null"}");
            if (key is null)
                _markers.Remove(name);
            else
                _markers[name] = key;
            return Task.CompletedTask;
        },
    };

    /// <summary>An output as the NDA harness creates it: Restricted, with the until-return hold, filed on the request.</summary>
    private void PlantOutput(Guid id)
    {
        var create = new CreateDocumentRequest { Name = "output", ContainerId = "container" };
        NdaIntakeHarness.RestrictUntilReturn(create);
        _world.OrdinaryChild(Document, id);
        if (create.AccessPermission is { } level)
            _world.Set(Document, id, InheritedAccessPermission.Column, new OptionSetValue(level));
        _world.Set(Document, id, AccessInheritance.Column, create.AccessInheritanceRecord);
        _world.Set(Document, id, IntakeRunStore.DocumentRequest, new EntityReference(IntakeRunStore.RequestEntity, RequestId));
    }

    private int? StoredLevel(Guid document) => _world.ValueOf<OptionSetValue>(Document, document, InheritedAccessPermission.Column)?.Value;

    private void NothingReleasedOrSent()
    {
        foreach (var output in new[] { External, Clean, Redline })
            StoredLevel(output).Should().Be(InheritedAccessPermission.Restricted);
        _events.Should().BeEmpty("no transaction, no marker and no send");
        _sent.Should().BeEmpty();
    }

    private sealed class TestDoor(EmailReturnTests test, CoreAncestorResolver release, ApprovedSenderValidator senders, IGenericEntityService entities)
        : EmailReturn(Store(entities), null!, release, null!, null!, senders, entities, test._options, test._logs.CreateLogger<EmailReturn>())
    {
        /// <summary>The REAL run store over the test's Dataverse; what it needs only for creating runs and status emails is the test bed's.</summary>
        private static IntakeRunStore Store(IGenericEntityService entities)
        {
            var bed = new IntakeRunTestBed();
            return new IntakeRunStore(entities, bed.Ownership.Object, bed.Signals.Object, bed.Status.Notifier, TimeProvider.System, NullLogger<IntakeRunStore>.Instance);
        }

        public Dictionary<Guid, string?> Versions { get; } = new() { [External] = Approved, [Clean] = Approved, [Redline] = Approved };

        /// <summary>An output's reported size where the test sets one (null: unknown); otherwise a small file.</summary>
        public Dictionary<Guid, long?> Sizes { get; } = new();

        public Exception? SendFault { get; set; }

        /// <summary>Runs as the send starts (a delivery stopped while it is under way).</summary>
        public Action? OnSend { get; set; }

        /// <summary>When set, the door's send runs through it instead of being recorded.</summary>
        public CommunicationService? RealSend { get; set; }

        internal override Task<string?> ReadCurrentVersionAsync(Guid documentId, CancellationToken ct) =>
            Task.FromResult(Versions.TryGetValue(documentId, out var version) ? version : null);

        internal override Task<bool> IsCreatedByTheBffIdentityAsync(Entity row, CancellationToken ct) => Task.FromResult(true);

        internal override Task<(string ItemId, long Size)?> ReadOutputFileAsync(Guid documentId, CancellationToken ct)
        {
            var size = Sizes.TryGetValue(documentId, out var set) ? set : 1024;
            return Task.FromResult(size is { } known ? ($"item-{documentId:N}", known) : ((string, long)?)null);
        }

        internal override Task SendEmailAsync(SendCommunicationRequest email, CancellationToken ct)
        {
            OnSend?.Invoke();
            if (SendFault is { } fault)
                throw fault;
            test._events.Add("send");
            test._sent.Add(email);
            return RealSend is { } real ? real.SendAsync(email, httpContext: null, ct) : Task.CompletedTask;
        }
    }
}

/// <summary>Task 043: the real container builds the email door beside the other two.</summary>
public sealed class EmailReturnRegistrationTests(CustomWebAppFactory factory) : IClassFixture<CustomWebAppFactory>
{
    [Fact]
    public void TheRealContainer_RegistersOneReturnPerDoorChannel_IncludingEmail()
    {
        using var scope = factory.Services.CreateScope();

        var doors = scope.ServiceProvider.GetServices<IIntakeDoorReturn>().ToList();

        doors.Select(d => d.Channel).Should().OnlyHaveUniqueItems();
        doors.Should().ContainSingle(d => d.Channel == IntakeChannels.Email).Which.Should().BeOfType<EmailReturn>();
    }
}
