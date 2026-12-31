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
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;
using Send = Sprk.Bff.Api.Tests.Integration.DataMutation.Communication.CommunicationServiceEmailAttachmentReadCharacterizationTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 043 (FR-20): the email door's Return (<see cref="EmailReturn"/>) over an in-memory Dataverse with the
/// REAL release, requester, thread, filing and No Access rules. The run is a reply's: <see cref="OriginEmail"/> started the request and
/// <see cref="ReplyEmail"/> the run, unless a test says otherwise. The test answers for SPE (<see cref="IntakeOutputFiles"/>), the
/// BFF-identity provenance check and the send; one test runs the send through the REAL <see cref="CommunicationService"/>.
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

    private const string Matter = "sprk_matter";
    private static readonly Guid OrdinaryMatter = Guid.Parse("04300000-0000-4000-8000-0000000000f1");
    private static readonly Guid SecureMatter = Guid.Parse("04300000-0000-4000-8000-0000000000f2");
    private static readonly Guid RestrictedMatter = Guid.Parse("04300000-0000-4000-8000-0000000000f3");
    private static readonly Guid UnreadableMatter = Guid.Parse("04300000-0000-4000-8000-0000000000f4");
    private static readonly Guid Organization = Guid.Parse("04300000-0000-4000-8000-0000000000f5");

    /// <summary>The test bed's request and correlation id, so a run of the bed and the runs of this world have the same ids.</summary>
    private static readonly Guid RequestId = IntakeRunTestBed.RequestId;
    private static readonly Guid ReplyEmail = Guid.Parse(IntakeRunTestBed.CorrelationId);
    private static readonly Guid RunId = IntakeRunStore.RunIdFor(RequestId, IntakeMailboxStep.PassFor(ReplyEmail).PassKey);
    private static readonly Guid RequesterContact = Guid.Parse("04300000-0000-4000-8000-0000000000c1");
    private static readonly Guid AttorneyContact = Guid.Parse("04300000-0000-4000-8000-0000000000c2");
    private static readonly Guid OtherAttorneyContact = Guid.Parse("04300000-0000-4000-8000-0000000000c3");
    private static readonly Guid OriginEmail = Guid.Parse("04300000-0000-4000-8000-0000000000e1");

    private static readonly Guid External = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.ExternalRole);
    private static readonly Guid Clean = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.CleanRole);
    private static readonly Guid Redline = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.RedlineRole);
    private static readonly Guid External1 = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.ExternalRole, 1);
    private static readonly Guid Clean1 = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.CleanRole, 1);
    private static readonly Guid Redline1 = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.RedlineRole, 1);

    /// <summary>The document the run reviewed.</summary>
    private static readonly Guid Source = Guid.Parse("04300000-0000-4000-8000-0000000000d1");

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly Dictionary<string, string> _markers = new(StringComparer.Ordinal);
    private readonly TestOptionsMonitor _options = new(new IntakePipelineOptions());

    /// <summary>What happened, in order: <c>transaction</c>, <c>marker:{name}={key|null}</c>, <c>send</c>.</summary>
    private readonly List<string> _events = new();

    private readonly List<SendCommunicationRequest> _sent = new();
    private readonly GrantPolicyTestDoubles.FlagStubParticipationService _participations = new(RootRecordFlags.None);
    private readonly GrantPolicyTestDoubles.SeamNoAccessListReader _noAccess = new();

    /// <summary>The fault of a marker write, chosen by the value written (null: the removal).</summary>
    private Func<string?, Exception?>? _markerFault;

    /// <summary>One call of the door as the run's job makes it: the marker a hold carries is stored with the hold.</summary>
    private async Task<IntakeDoorReturnOutcome> DeliverAsync(TestDoor door, IntakeReturnContext? context = null)
    {
        var outcome = await door.ReturnAsync(context ?? Context(), default);
        if (outcome.Marker is { } marker)
            _markers[marker.Name] = marker.Value;
        return outcome;
    }

    /// <summary>The run's re-drive count, as an administrator's re-drive leaves it.</summary>
    private void Redrive(int count) => _world.Set(IntakeRunStore.RunEntity, RunId, IntakeRunStore.RunRedriveCount, count);

    public EmailReturnTests()
    {
        _options.CurrentValue.Doors[IntakeMailboxStep.Door] = true;
        _world.Add(IntakeRunStore.RunEntity, RunId,
            (IntakeRunStore.RunJobType, new OptionSetValue((int)ProcessingJobType.IntakeRun)),
            (IntakeRunStore.RunCorrelation, ReplyEmail.ToString("D")));
        _world.Add("contact", RequesterContact, ("emailaddress1", Requester));
        _world.Add("contact", AttorneyContact, ("emailaddress1", Attorney), ("fullname", AttorneyName));
        _world.Add(IntakeRunStore.RequestEntity, RequestId,
            (IntakeRunStore.RequestIntakeStage, new OptionSetValue(IntakeRequestStages.AwaitingApproval)),
            (IntakeRunStore.RequestChannel, new OptionSetValue(IntakeChannels.Email)),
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
            ("sprk_direction", new OptionSetValue(100000000)),
            ("sprk_associationprovenance", FilingTrail()),
            ("createdon", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
        // The reply that started the run, filed on the request it answers.
        _world.Add(Communication, ReplyEmail,
            ("sprk_communicationid", ReplyEmail),
            ("sprk_direction", new OptionSetValue(100000000)),
            ("sprk_associationprovenance", FilingTrail()),
            (IntakeMailboxStep.CommunicationRequest, new EntityReference(IntakeRunStore.RequestEntity, RequestId)),
            ("createdon", new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc)));
        _world.OrdinaryRoot(Matter, OrdinaryMatter);
        _world.SecureRoot(Matter, SecureMatter);
        _world.Set(Matter, SecureMatter, "sprk_containerid", "container-of-the-secure-matter");
        _world.OrdinaryRoot(Matter, RestrictedMatter);
        _world.Set(Matter, RestrictedMatter, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted));
        _world.OrdinaryRoot(Matter, UnreadableMatter).FailingRowReadsOf(Matter, UnreadableMatter).FailingIdListReadsOf(Matter, UnreadableMatter);
        _world.OrdinaryChild(Document, Source);
        _world.OrdinaryChild(Document, IntakeRunTestBed.DocumentId); // the document a run through the job reviewed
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

        var outcome = await door.ReturnAsync(context with
        {
            DocumentIdsByRole = byRole,
            ApprovedVersions = approved,
            SubjectCount = 2,
            ApprovedFiles = IntakeOutputFiles.Approved([.. approved.Keys])
        }, default);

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

        var held = await DeliverAsync(door);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        held.Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);
        held.Marker.Should().Be((EmailReturn.EmailMarker, EmailReturn.UnknownKey(RunId, 0)));
        _events.Should().NotContain(e => e.Contains(":unknown:"), "the hold's own write stores it, not the door");
        _markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.UnknownKey(RunId, 0));

        door.SendFault = null;
        for (var retry = 0; retry < 2; retry++)
        {
            var again = await DeliverAsync(door);
            again.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed, "a retry or a redelivery is no administrator's answer");
            again.Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);
            again.Marker.Should().BeNull("the count the first hold stored stays");
        }

        Redrive(1);
        (await DeliverAsync(door)).Should().Be(IntakeDoorReturnOutcome.Returned);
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

        var redelivered = await DeliverAsync(Door());

        redelivered.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        redelivered.Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);
        _markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.UnknownKey(RunId, 0));

        Redrive(1);
        (await DeliverAsync(Door())).Should().Be(IntakeDoorReturnOutcome.Returned);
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

    [Theory]
    [InlineData(false)] // the send's outcome is unknown
    [InlineData(true)] // the marker is found as started
    public async Task AnUnknownOutcome_WhenTheReDriveCountCannotBeRead_IsHeld_AndTheMarkerStaysAsStarted(bool foundStarted)
    {
        var door = Door();
        door.SendFault = new TimeoutException("Test: the send timed out.");
        // The admin read answers no run from here on.
        door.OnSend = () => _world.Set(IntakeRunStore.RunEntity, RunId, IntakeRunStore.RunJobType, null);
        var held = await DeliverAsync(door);
        if (foundStarted)
            held = await DeliverAsync(door);

        held.Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);
        held.Marker.Should().BeNull();
        _markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.EmailKey(RunId));

        // The count can be read again: a re-drive made before is not the answer, the hold comes first.
        _world.Set(IntakeRunStore.RunEntity, RunId, IntakeRunStore.RunJobType, new OptionSetValue((int)ProcessingJobType.IntakeRun));
        Redrive(4);
        (await DeliverAsync(door)).Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);
        Redrive(5);
        (await DeliverAsync(door)).Should().Be(IntakeDoorReturnOutcome.Returned);
        door.SendAttempts.Should().Be(1);
    }

    [Fact]
    public async Task AReDriveBeforeTheUnknownOutcome_DoesNotCountAsItsAnswer()
    {
        Redrive(2);
        var door = Door();
        door.SendFault = new TimeoutException("Test: the send timed out.");
        await DeliverAsync(door);
        _markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.UnknownKey(RunId, 2));

        (await DeliverAsync(door)).Detail.Should().Be(EmailReturn.Holds.OutcomeUnknown);

        Redrive(3);
        (await DeliverAsync(door)).Should().Be(IntakeDoorReturnOutcome.Returned);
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
    [InlineData("an inactive requester", EmailReturn.Holds.NoRequester)]
    [InlineData("no stored approver", EmailReturn.Holds.NoAttorney)]
    [InlineData("an inactive attorney", EmailReturn.Holds.NoAttorney)]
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
            case "an inactive requester":
                _world.Set("contact", RequesterContact, "statecode", new OptionSetValue(1));
                break;
            case "an inactive attorney":
                _world.Set("contact", AttorneyContact, "statecode", new OptionSetValue(1));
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

        // An older run: approved, with a claimer on the request, but the approval stored no approver.
        var context = shape == "no stored approver" ? Context() with { ApprovedByContactId = null } : Context();
        var outcome = await door.ReturnAsync(context, default);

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

    // ── The approval is for these files and this recipient ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("another item", false)]
    [InlineData("another item", true)]
    [InlineData("another drive", false)]
    [InlineData("another drive", true)]
    public async Task AnApprovedDocumentPointedAtAnotherFile_WithTheSameVersion_HoldsTheReDrive(string shape, bool theRedline)
    {
        var door = Door();
        door.SendFault = Problem("DAILY_SEND_LIMIT_REACHED", null);
        (await DeliverAsync(door)).Detail.Should().Be(EmailReturn.Holds.NotSent, "the files were the approved ones at the first attempt");
        door.SendFault = null;
        _events.Clear();
        var (document, other) = (theRedline ? Redline : Clean, Guid.NewGuid());
        door.Versions[other] = Approved;
        IntakeOutputFiles.Point(_world, document,
            shape == "another item" ? IntakeOutputFiles.Item(other) : null, shape == "another drive" ? "drive-other" : IntakeOutputFiles.Drive);
        Redrive(1);

        var held = await DeliverAsync(door);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        held.Detail.Should().Be("output_location_changed");
        _events.Should().BeEmpty("no transaction, no marker and no send");

        IntakeOutputFiles.Point(_world, document);
        (await DeliverAsync(door)).Should().Be(IntakeDoorReturnOutcome.Returned, "it names the approved file again");
        _sent.Should().ContainSingle();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ARunApprovedBeforeTheFilesWereStored_Holds(string? files)
    {
        var outcome = await Door().ReturnAsync(Context() with { ApprovedFiles = files }, default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        outcome.Detail.Should().Be(EmailReturn.Holds.ApprovedFilesUnknown);
        NothingReleasedOrSent();
    }

    [Fact]
    public async Task ThePinsAndTheSizes_AreOfTheVeryFilesThatWereCompared_ThoughTheRowsChangeMeanwhile()
    {
        var door = Door();
        door.Files.OnVersionRead = document => IntakeOutputFiles.Point(_world, document, "item-of-a-later-change", "drive-other");

        (await door.ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _sent.Should().ContainSingle().Which.PinnedAttachments!.Select(p => p.DriveItemId)
            .Should().Equal(IntakeOutputFiles.Item(External), IntakeOutputFiles.Item(Clean));
        door.Files.SizesReadAt.Should().Equal(
            (IntakeOutputFiles.Drive, IntakeOutputFiles.Item(External)), (IntakeOutputFiles.Drive, IntakeOutputFiles.Item(Clean)));
    }

    private const string NewAddress = "new-address@example.com";

    /// <summary>Points the request at another requester, or edits the requester's address.</summary>
    private Guid ChangeTheRequester(bool rePointed)
    {
        if (!rePointed)
        {
            _world.Set("contact", RequesterContact, "emailaddress1", NewAddress);
            return RequesterContact;
        }

        var other = Guid.NewGuid();
        _world.Add("contact", other, ("emailaddress1", NewAddress));
        _world.Set(IntakeRunStore.RequestEntity, RequestId, "sprk_requestedby", new EntityReference("contact", other));
        return other;
    }

    /// <summary>An email on the request from the mailbox to <paramref name="to"/>, older than every email that was received.</summary>
    private void AddMailboxEmail(string to, CommunicationDirection direction = CommunicationDirection.Outgoing) =>
        _world.Add(Communication, Guid.NewGuid(),
            ("sprk_communicationtype", new OptionSetValue((int)CommunicationType.Email)),
            ("sprk_isinternalonly", false),
            ("sprk_internetmessageid", "<from-the-mailbox@mail.example.com>"),
            ("sprk_from", Mailbox),
            ("sprk_to", to),
            ("sprk_direction", new OptionSetValue((int)direction)),
            (IntakeMailboxStep.CommunicationRequest, new EntityReference(IntakeRunStore.RequestEntity, RequestId)),
            ("createdon", new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)));

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ARequesterChangedAfterTheApproval_Holds_ThoughAStatusEmailWentToTheNewAddress(bool rePointed, bool onTheReDrive)
    {
        var door = Door();
        if (onTheReDrive)
        {
            door.SendFault = Problem("DAILY_SEND_LIMIT_REACHED", null);
            await DeliverAsync(door);
            door.SendFault = null;
            _events.Clear();
            Redrive(1);
        }

        ChangeTheRequester(rePointed);
        AddMailboxEmail(NewAddress);

        var held = await DeliverAsync(door);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        held.Detail.Should().Be(EmailReturn.Holds.RequesterChanged);
        _events.Should().BeEmpty("no transaction, no marker and no send");
        _sent.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARequesterChangedBeforeTheApproval_WhoNeverWroteToTheMailbox_Holds_ThoughAStatusEmailWentToTheNewAddress(bool rePointed)
    {
        var requester = ChangeTheRequester(rePointed);
        AddMailboxEmail(NewAddress);

        var held = await Door().ReturnAsync(Context() with { ApprovedRecipient = IntakeApprovalFingerprint.OfRecipient(requester, NewAddress) }, default);

        held.Detail.Should().Be(EmailReturn.Holds.NoThreadParent, "only a received email is answered");
        NothingReleasedOrSent();
    }

    [Fact]
    public async Task ARequesterChangedBeforeTheApproval_WhoIsOnTheReceivedEmail_IsReturnedTo()
    {
        var requester = ChangeTheRequester(rePointed: true);
        _world.Set(Communication, OriginEmail, "sprk_cc", NewAddress);

        (await Door().ReturnAsync(Context() with { ApprovedRecipient = IntakeApprovalFingerprint.OfRecipient(requester, NewAddress) }, default))
            .Should().Be(IntakeDoorReturnOutcome.Returned);

        _sent.Should().ContainSingle().Which.To.Should().Equal(NewAddress);
    }

    [Fact]
    public async Task ARunWhoseApprovalStoredNoRecipient_Holds()
    {
        (await Door().ReturnAsync(Context() with { ApprovedRecipient = null }, default)).Detail.Should().Be(EmailReturn.Holds.RequesterChanged);

        NothingReleasedOrSent();
    }

    [Fact]
    public async Task AnAddressThatDiffersOnlyInCaseOrSpaces_IsTheApprovedOne()
    {
        _world.Set("contact", RequesterContact, "emailaddress1", " Requester@Example.com ");

        (await Door().ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _sent.Should().ContainSingle().Which.To.Should().Equal("Requester@Example.com");
    }

    [Theory]
    [InlineData(CommunicationDirection.Outgoing)]
    [InlineData(CommunicationDirection.Incoming)] // the mailbox's own copy of its email
    public async Task TheReply_IsToTheReceivedEmail_NotToAnOlderOneOfTheMailbox(CommunicationDirection direction)
    {
        _world.Set(Communication, OriginEmail, IntakeMailboxStep.CommunicationRequest, new EntityReference(IntakeRunStore.RequestEntity, RequestId));
        AddMailboxEmail(Requester, direction);

        (await Door().ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _sent.Should().ContainSingle().Which.InReplyToMessageId.Should().Be(ParentMessageId);
    }

    // ── A request that has ended ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(IntakeRequestStages.Closed, 0, false)]
    [InlineData(IntakeRequestStages.Closed, 0, true)]
    [InlineData(IntakeRequestStages.Returned, 0, false)]
    [InlineData(IntakeRequestStages.AwaitingApproval, 1, false)]
    [InlineData(IntakeRequestStages.AwaitingApproval, 1, true)]
    public async Task ARequestThatHasEnded_Holds(int stage, int state, bool onTheReDrive)
    {
        var door = Door();
        if (onTheReDrive)
        {
            door.SendFault = Problem("DAILY_SEND_LIMIT_REACHED", null);
            (await DeliverAsync(door)).Detail.Should().Be(EmailReturn.Holds.NotSent);
            door.SendFault = null;
            _events.Clear();
            Redrive(1);
        }

        _world.Set(IntakeRunStore.RequestEntity, RequestId, IntakeRunStore.RequestIntakeStage, new OptionSetValue(stage));
        _world.Set(IntakeRunStore.RequestEntity, RequestId, "statecode", new OptionSetValue(state));

        var held = await DeliverAsync(door);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        held.Detail.Should().Be(EmailReturn.Holds.RequestEnded);
        _events.Should().BeEmpty("no transaction, no marker and no send");
        _sent.Should().BeEmpty();
    }

    /// <summary>Task 041: a person who accepted an email answers the sender themselves. The run's correlation is an email there too.</summary>
    [Theory]
    [InlineData(IntakeChannels.Console, false)]
    [InlineData(IntakeChannels.Console, true)]
    [InlineData(null, false)]
    public async Task ARequestThatIsNotOfTheEmailChannel_IsNeverAnsweredByEmail(int? channel, bool isTheFirstEmail)
    {
        var (door, context) = isTheFirstEmail ? FirstEmailsRun() : (Door(), Context());
        _world.Set(IntakeRunStore.RequestEntity, context.RequestId, IntakeRunStore.RequestChannel, channel is { } value ? new OptionSetValue(value) : null);

        var held = await DeliverAsync(door, context);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        held.Detail.Should().Be(EmailReturn.Holds.NotAnEmailRequest);
        _events.Should().BeEmpty("no transaction, no marker and no send");
        _sent.Should().BeEmpty();
    }

    // ── The filing is checked again before the return ───────────────────────────────────────────────────────────

    /// <summary>The records whose filing is asked: the run's email, the email that started the request, and the request.</summary>
    public enum Asked
    {
        TheRunsEmail,
        TheFirstEmail,
        TheRequest,
    }

    private static (string Table, Guid Id) RowOf(Asked asked) => asked switch
    {
        Asked.TheRunsEmail => (Communication, ReplyEmail),
        Asked.TheFirstEmail => (Communication, OriginEmail),
        _ => (IntakeRunStore.RequestEntity, RequestId),
    };

    private void File(Asked asked, string column, string table, Guid? parent) =>
        _world.Set(RowOf(asked).Table, RowOf(asked).Id, column, parent is { } id ? new EntityReference(table, id) : null);

    /// <summary>Files the record as <paramref name="shape"/> says.</summary>
    private void Refile(Asked asked, string shape)
    {
        var (table, id) = RowOf(asked);
        switch (shape)
        {
            case "under a secure matter":
                File(asked, "sprk_regardingmatter", Matter, SecureMatter);
                break;
            case "under a restricted matter":
                File(asked, "sprk_regardingmatter", Matter, RestrictedMatter);
                break;
            case "restricted itself":
                _world.Set(table, id, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted));
                break;
            case "a level that is not known":
                _world.Set(table, id, InheritedAccessPermission.Column, new OptionSetValue(100000099));
                break;
            case "under a matter that cannot be read":
                File(asked, "sprk_regardingmatter", Matter, UnreadableMatter);
                break;
            case "under a matter that does not exist":
                File(asked, "sprk_regardingmatter", Matter, Guid.NewGuid());
                break;
            case "under a restricted work assignment of an ordinary matter":
                var assignment = Guid.NewGuid();
                _world.OrdinaryRoot("sprk_workassignment", assignment);
                _world.Set("sprk_workassignment", assignment, "sprk_regardingmatter", new EntityReference(Matter, OrdinaryMatter));
                _world.Set("sprk_workassignment", assignment, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted));
                File(asked, "sprk_regardingworkassignment", "sprk_workassignment", assignment);
                break;
            case "filing trail missing":
                _world.Set(table, id, "sprk_associationprovenance", null);
                break;
            case "may belong to a secure matter":
                _world.Set(table, id, "sprk_associationprovenance", FilingTrail(("sprk_regardingmatter", Matter, SecureMatter)));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape), shape, null);
        }
    }

    public static TheoryData<Asked, string, string> NotReturnedFilings()
    {
        var data = new TheoryData<Asked, string, string>();
        foreach (var asked in Enum.GetValues<Asked>())
        {
            data.Add(asked, "under a secure matter", EmailReturn.Holds.FilingNotOrdinary);
            data.Add(asked, "under a restricted matter", EmailReturn.Holds.FilingNotOrdinary);
            data.Add(asked, "under a restricted work assignment of an ordinary matter", EmailReturn.Holds.FilingNotOrdinary);
            data.Add(asked, "restricted itself", EmailReturn.Holds.FilingNotOrdinary);
            data.Add(asked, "a level that is not known", EmailReturn.Holds.FilingNotOrdinary);
            data.Add(asked, "under a matter that cannot be read", EmailReturn.Holds.FilingUnknown);
            data.Add(asked, "under a matter that does not exist", EmailReturn.Holds.FilingUnknown);
        }

        foreach (var email in new[] { Asked.TheRunsEmail, Asked.TheFirstEmail })
        {
            data.Add(email, "may belong to a secure matter", EmailReturn.Holds.FilingNotOrdinary);
            data.Add(email, "filing trail missing", EmailReturn.Holds.FilingUnknown);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(NotReturnedFilings))]
    public async Task AFilingThatIsNotOrdinaryOrCannotBeTold_Holds_AndReleasesAndSendsNothing(Asked asked, string shape, string detail)
    {
        _world.Set(Document, Source, IntakeRunStore.DocumentRequest, new EntityReference(IntakeRunStore.RequestEntity, RequestId));
        Refile(asked, shape);

        var outcome = await Door().ReturnAsync(Context(), default);

        // The request and its first email are above the subject document too, so what cannot be told there stops the release before the email.
        var stopsTheRelease = asked != Asked.TheRunsEmail && shape.StartsWith("under a matter that", StringComparison.Ordinal);
        outcome.HoldCode.Should().Be(stopsTheRelease ? IntakeRunCodes.ReturnReleaseFailed : IntakeRunCodes.ReturnMessageFailed);
        outcome.Detail.Should().Be(stopsTheRelease ? CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectLevelUnknown : detail);
        NothingReleasedOrSent();
    }

    [Theory]
    [InlineData(Asked.TheRequest, null, EmailReturn.Holds.FilingUnknown)]
    [InlineData(Asked.TheRunsEmail, null, EmailReturn.Holds.FilingUnknown)]
    [InlineData(Asked.TheFirstEmail, null, EmailReturn.Holds.FilingUnknown)]
    [InlineData(Asked.TheRunsEmail, Asked.TheFirstEmail, EmailReturn.Holds.FilingNotOrdinary)]
    [InlineData(Asked.TheFirstEmail, Asked.TheRunsEmail, EmailReturn.Holds.FilingNotOrdinary)]
    [InlineData(Asked.TheRunsEmail, Asked.TheRequest, EmailReturn.Holds.FilingNotOrdinary)]
    [InlineData(Asked.TheRequest, Asked.TheRunsEmail, EmailReturn.Holds.FilingNotOrdinary)]
    [InlineData(Asked.TheFirstEmail, Asked.TheRequest, EmailReturn.Holds.FilingNotOrdinary)]
    public async Task ARegardingTypeWithoutARecord_Holds_AndARestrictedRecordComesFirst(Asked broken, Asked? restricted, string detail)
    {
        // The emails do not name the request, so each record is reached only by being asked itself.
        File(Asked.TheRunsEmail, "sprk_regardingservicerequest", IntakeRunStore.RequestEntity, null);
        File(Asked.TheFirstEmail, "sprk_regardingservicerequest", IntakeRunStore.RequestEntity, null);
        _world.Set(RowOf(broken).Table, RowOf(broken).Id, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", Guid.NewGuid()));
        if (restricted is { } asked)
            Refile(asked, "restricted itself");

        // The outputs are filed on the request, so with them the release can stop first. Without them only the filing is asked.
        (await Door().ReturnAsync(Context(), default)).HoldCode.Should().NotBeNull();
        var outcome = await Door().ReturnAsync(Context() with { WithoutDocuments = true }, default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        outcome.Detail.Should().Be(detail);
        NothingReleasedOrSent();

        _world.Set(RowOf(broken).Table, RowOf(broken).Id, "sprk_regardingrecordtype", null);
        if (restricted is null)
            (await Door().ReturnAsync(Context() with { WithoutDocuments = true }, default)).Should().Be(IntakeDoorReturnOutcome.Returned, "the pair was cleared");
    }

    [Theory]
    [InlineData(Asked.TheRunsEmail)]
    [InlineData(Asked.TheFirstEmail)]
    [InlineData(Asked.TheRequest)]
    public async Task AFilingChangedBetweenAnUnsentEmailAndTheReDrive_HoldsTheReDrive(Asked asked)
    {
        var door = Door();
        door.SendFault = Problem("DAILY_SEND_LIMIT_REACHED", null);
        (await door.ReturnAsync(Context(), default)).Detail.Should().Be(EmailReturn.Holds.NotSent, "the filing was ordinary at the first attempt");
        door.SendFault = null;
        _events.Clear();
        Refile(asked, "under a secure matter");
        Redrive(1);

        (await door.ReturnAsync(Context(), default)).Detail.Should().Be(EmailReturn.Holds.FilingNotOrdinary);

        _events.Should().BeEmpty("no transaction, no marker and no send");
        _sent.Should().BeEmpty();

        File(asked, "sprk_regardingmatter", Matter, OrdinaryMatter);
        (await door.ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned, "every attempt asks again");
        _sent.Should().ContainSingle();
    }

    [Theory]
    [InlineData(Asked.TheRunsEmail)]
    [InlineData(Asked.TheFirstEmail)]
    [InlineData(Asked.TheRequest)]
    public async Task AFilingUnderAnOrdinaryMatter_IsReturnedWithOneEmail(Asked asked)
    {
        File(asked, "sprk_regardingmatter", Matter, OrdinaryMatter);

        (await Door().ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _sent.Should().ContainSingle();
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("under a secure matter", EmailReturn.Holds.FilingNotOrdinary)]
    public async Task TheRunOfTheFirstEmail_AsksThatEmail(string? shape, string? detail)
    {
        var (door, context) = FirstEmailsRun();
        if (shape is not null)
            Refile(Asked.TheFirstEmail, shape);

        var outcome = await door.ReturnAsync(context, default);

        outcome.Detail.Should().Be(detail);
        _sent.Should().HaveCount(detail is null ? 1 : 0);
        _events.Should().HaveCount(detail is null ? 4 : 0);
    }

    [Theory]
    [InlineData("no correlation id")]
    [InlineData("another email's id")]
    public async Task ARunWhoseEmailCannotBeTold_Holds(string shape)
    {
        _world.Set(IntakeRunStore.RunEntity, RunId, IntakeRunStore.RunCorrelation, shape == "no correlation id" ? null : OriginEmail.ToString("D"));

        (await Door().ReturnAsync(Context(), default)).Detail.Should().Be(EmailReturn.Holds.FilingUnknown);

        NothingReleasedOrSent();
    }

    [Fact]
    public async Task ASettledMarker_AsksNoFilingAgain_BecauseItNeverSends()
    {
        await Door().ReturnAsync(Context(), default);
        Refile(Asked.TheRequest, "under a secure matter");

        (await Door().ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _sent.Should().ContainSingle();
    }

    [Theory]
    [InlineData(false, InheritedAccessPermission.Restricted)]
    [InlineData(true, InheritedAccessPermission.Restricted)]
    [InlineData(false, InheritedAccessPermission.Limited)]
    [InlineData(true, InheritedAccessPermission.Limited)]
    public async Task AnOutputAParentNarrows_Holds_WhetherItsReleaseIsPlannedOrDone(bool alreadyReleased, int level)
    {
        _world.Set(Matter, OrdinaryMatter, InheritedAccessPermission.Column, new OptionSetValue(level));
        _world.Set(Document, Clean, Matter, new EntityReference(Matter, OrdinaryMatter));
        if (alreadyReleased)
        {
            _world.Set(Document, Clean, InheritedAccessPermission.Column, new OptionSetValue(level));
            _world.Set(Document, Clean, AccessInheritance.Column, new AccessInheritance([], false, level, false, null).Serialize());
        }

        var door = Door();
        var plan = await door.Release.PlanReturnReleaseAsync([Clean], [Source], default);
        plan.Rows.Should().ContainSingle().Which.Kind.Should().Be(alreadyReleased
            ? CoreAncestorResolver.ReturnReleaseKind.AlreadyReleased
            : CoreAncestorResolver.ReturnReleaseKind.Release);

        var outcome = await door.ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        outcome.Detail.Should().Be(EmailReturn.Holds.OutputKeptRestricted);
        _events.Should().BeEmpty("no transaction, no marker and no send");
        StoredLevel(External).Should().Be(InheritedAccessPermission.Restricted);
    }

    // ── The outputs take over the Access Permission of the reviewed documents ───────────────────────────────────

    private void NarrowSource(int level)
    {
        _world.Set(Document, Source, InheritedAccessPermission.Column, new OptionSetValue(level));
        _world.Set(Document, Source, AccessInheritance.Column,
            level == InheritedAccessPermission.Standard ? null : AccessInheritance.OwnNarrowing(level).Serialize());
    }

    [Theory]
    [InlineData(InheritedAccessPermission.Limited, IntakeRunCodes.ReturnMessageFailed, EmailReturn.Holds.OutputKeptRestricted)]
    [InlineData(InheritedAccessPermission.Restricted, IntakeRunCodes.ReturnReleaseFailed, CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted)]
    public async Task ANarrowedSubject_Holds_AndTheReDriveSendsOnceItIsStandard(int level, string code, string detail)
    {
        NarrowSource(level);
        var door = Door();

        var outcome = await DeliverAsync(door);

        outcome.HoldCode.Should().Be(code);
        outcome.Detail.Should().Be(detail);
        NothingReleasedOrSent();

        NarrowSource(InheritedAccessPermission.Standard);
        (await DeliverAsync(door)).Should().Be(IntakeDoorReturnOutcome.Returned);
        _sent.Should().ContainSingle();
    }

    [Theory]
    [InlineData(InheritedAccessPermission.Limited, false)]
    [InlineData(InheritedAccessPermission.Restricted, true)]
    public async Task ASubjectLinkedToAStricterMatterThanTheRequest_Holds_AndEndsEitherWay(int level, bool withoutDocuments)
    {
        var matter = Guid.NewGuid();
        _world.OrdinaryRoot(Matter, matter);
        _world.Set(Matter, matter, InheritedAccessPermission.Column, new OptionSetValue(level));
        _world.Set(Document, Source, "sprk_matter", new EntityReference(Matter, matter));
        var door = Door();

        var outcome = await DeliverAsync(door);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.LooserWhereFiled);
        NothingReleasedOrSent();

        if (!withoutDocuments)
            _world.Set(Matter, matter, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Standard));
        (await DeliverAsync(door, Context() with { WithoutDocuments = withoutDocuments })).Should().Be(IntakeDoorReturnOutcome.Returned);

        (_sent.Should().ContainSingle().Subject.AttachmentDocumentIds is null).Should().Be(withoutDocuments);
        StoredLevel(External).Should().Be(withoutDocuments ? InheritedAccessPermission.Restricted : InheritedAccessPermission.Standard);
    }

    [Fact]
    public async Task NothingToReturn_SendsNoReply_BecauseNobodyApprovedTheRun()
    {
        (await DeliverAsync(Door(), Context() with { NothingToReturn = true })).Should().Be(IntakeDoorReturnOutcome.Returned);

        NothingReleasedOrSent();
    }

    [Theory]
    [InlineData(InheritedAccessPermission.Limited)]
    [InlineData(InheritedAccessPermission.Restricted)]
    public async Task WithoutDocuments_SendsOneReplyWithoutAttachments_AndReleasesNothing(int level)
    {
        NarrowSource(level);
        var door = Door();

        (await DeliverAsync(door, Context() with { WithoutDocuments = true })).Should().Be(IntakeDoorReturnOutcome.Returned);
        (await DeliverAsync(door, Context() with { WithoutDocuments = true })).Should().Be(IntakeDoorReturnOutcome.Returned);

        var email = _sent.Should().ContainSingle().Subject;
        email.To.Should().Equal(Requester);
        email.Cc.Should().Equal(Attorney);
        email.InReplyToMessageId.Should().Be(ParentMessageId);
        email.Subject.Should().Be($"Request {RequestNumber}: reviewed");
        email.Body.Should().Be("<p>Your request has been reviewed. No documents are returned with it.</p>"
            + $"<p>Request: {RequestNumber}</p><p>Reviewed by {System.Text.Encodings.Web.HtmlEncoder.Default.Encode(AttorneyName)}</p>");
        email.AttachmentDocumentIds.Should().BeNull();
        email.PinnedAttachments.Should().BeNull();
        _events.Take(2).Should().Equal($"marker:{EmailReturn.EmailMarker}={EmailReturn.EmailKey(RunId)}", "send");
        _events.Should().NotContain("transaction");
        foreach (var output in new[] { External, Clean, Redline })
            StoredLevel(output).Should().Be(InheritedAccessPermission.Restricted);
    }

    [Fact]
    public async Task WithoutDocuments_IsNotSentWhereTheRequestMayNotBeAnsweredNow()
    {
        NarrowSource(InheritedAccessPermission.Restricted);
        Refile(Asked.TheRequest, "under a secure matter");

        var outcome = await DeliverAsync(Door(), Context() with { WithoutDocuments = true });

        outcome.Detail.Should().Be(EmailReturn.Holds.FilingNotOrdinary);
        NothingReleasedOrSent();
    }

    [Fact]
    public async Task ASubjectWhoseLevelCannotBeTold_Holds_AndReleasesAndSendsNothing()
    {
        _world.Set(Document, Source, InheritedAccessPermission.Column, new OptionSetValue(42));

        var outcome = await DeliverAsync(Door());

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectLevelUnknown);
        NothingReleasedOrSent();
    }

    [Fact]
    public async Task ASubjectNarrowedAfterTheRelease_KeepsTheReDriveFromSending()
    {
        var door = Door();
        door.SendFault = Problem("DAILY_SEND_LIMIT_REACHED", null);
        (await DeliverAsync(door)).Detail.Should().Be(EmailReturn.Holds.NotSent);
        StoredLevel(External).Should().Be(InheritedAccessPermission.Standard);
        door.SendFault = null;
        NarrowSource(InheritedAccessPermission.Limited);

        var outcome = await DeliverAsync(door);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.LooserThanSubject);
        _sent.Should().BeEmpty();
    }

    // ── The requester's No Access entries ───────────────────────────────────────────────────────────────────────

    /// <summary>Files the request as <paramref name="at"/> says and names the record the entry is on.</summary>
    private Guid RecordAbove(string at)
    {
        var (project, assignment, invoice) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        switch (at)
        {
            case "the request":
                return RequestId;
            case "its matter":
                File(Asked.TheRequest, "sprk_regardingmatter", Matter, OrdinaryMatter);
                return OrdinaryMatter;
            case "the matter only its pair names":
                // A pair beside a link that names something else is refused, so the request then names no email; the email names the request.
                File(Asked.TheRequest, IntakeRequestSubmitService.RequestCommunication, Communication, null);
                File(Asked.TheFirstEmail, IntakeMailboxStep.CommunicationRequest, IntakeRunStore.RequestEntity, RequestId);
                Pair(IntakeRunStore.RequestEntity, RequestId, Matter, OrdinaryMatter);
                return OrdinaryMatter;
            case "the matter above its work assignment":
                _world.OrdinaryRoot("sprk_workassignment", assignment);
                _world.Set("sprk_workassignment", assignment, "sprk_regardingmatter", new EntityReference(Matter, OrdinaryMatter));
                File(Asked.TheRequest, "sprk_regardingworkassignment", "sprk_workassignment", assignment);
                return OrdinaryMatter;
            case "the matter above its project":
                _world.OrdinaryRoot("sprk_project", project);
                Pair("sprk_project", project, Matter, OrdinaryMatter);
                File(Asked.TheRequest, "sprk_regardingproject", "sprk_project", project);
                return OrdinaryMatter;
            case "its invoice":
                _world.OrdinaryChild("sprk_invoice", invoice, ("sprk_regardingmatter", Matter, OrdinaryMatter));
                File(Asked.TheRequest, "sprk_regardinginvoice", "sprk_invoice", invoice);
                return invoice;
            case "the email it came in by":
                return OriginEmail;
            case "the matter of that email":
                File(Asked.TheFirstEmail, "sprk_regardingmatter", Matter, OrdinaryMatter);
                return OrdinaryMatter;
            default:
                throw new ArgumentOutOfRangeException(nameof(at), at, null);
        }
    }

    private void Pair(string table, Guid id, string parentTable, Guid parent)
    {
        var type = Guid.NewGuid();
        _world.Add("sprk_recordtype_ref", type, ("sprk_recordlogicalname", parentTable));
        _world.Set(table, id, "sprk_regardingrecordid", parent.ToString("D"));
        _world.Set(table, id, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", type));
    }

    [Theory]
    [InlineData("the request", false)]
    [InlineData("the request", true)]
    [InlineData("its matter", false)]
    [InlineData("its matter", true)]
    [InlineData("the matter only its pair names", false)]
    [InlineData("the matter above its work assignment", false)]
    [InlineData("the matter above its project", true)]
    [InlineData("its invoice", false)]
    [InlineData("the email it came in by", false)]
    [InlineData("the matter of that email", true)]
    public async Task ANoAccessEntryOfTheRequester_OnTheRequestOrARecordAboveIt_Holds(string at, bool throughAnOrganization)
    {
        var record = RecordAbove(at);
        _participations.ContactOrganizations[RequesterContact] = [Organization];
        if (throughAnOrganization)
            _noAccess.DenyOrganizationOnRecord(Organization, record);
        else
            _noAccess.DenyContactOnRecord(RequesterContact, record);

        var outcome = await Door().ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        outcome.Detail.Should().Be(EmailReturn.Holds.RequesterNoAccess);
        NothingReleasedOrSent();
    }

    [Theory]
    [InlineData("its matter")]
    [InlineData("the matter only its pair names")]
    [InlineData("the matter above its work assignment")]
    [InlineData("the matter above its project")]
    [InlineData("its invoice")]
    [InlineData("the matter of that email")]
    public async Task AnEntryOfSomeoneElse_DoesNotHoldTheReturn(string at)
    {
        _noAccess.DenyContactOnRecord(AttorneyContact, RecordAbove(at));

        (await Door().ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _sent.Should().ContainSingle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoAccessEntriesThatCannotBeRead_Hold(bool membershipsUnreadable)
    {
        _participations.MembershipsUnreadable = membershipsUnreadable;
        _noAccess.Faults = !membershipsUnreadable;

        var outcome = await Door().ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        outcome.Detail.Should().Be(EmailReturn.Holds.RequesterAccessUnknown);
        NothingReleasedOrSent();
    }

    // ── The approver ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAssignmentChangedAfterTheApproval_LeavesTheApproverNamedAndCopied(bool reassigned)
    {
        _world.Add("contact", OtherAttorneyContact, ("emailaddress1", "other@example.com"), ("fullname", "Another Attorney"));
        _world.Set(IntakeRunStore.RequestEntity, RequestId, IntakeRunStore.RequestClaimedBy,
            reassigned ? new EntityReference("contact", OtherAttorneyContact) : null);

        (await Door().ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        var email = _sent.Should().ContainSingle().Subject;
        email.Cc.Should().Equal(Attorney);
        email.Body.Should().Contain("Reviewed by Alex").And.NotContain("Another");
    }

    // ── Through the run's job ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>A run of the bed, approved with this world's outputs, on a request of the email door.</summary>
    private static async Task<IntakeRunTestBed> ApprovedBedAsync()
    {
        var bed = new IntakeRunTestBed();
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, RequestId);
        request[IntakeRunStore.RequestChannel] = new OptionSetValue(IntakeChannels.Email);
        bed.Dataverse.Seed(request);
        (await bed.CreateRunAsync(IntakeMailboxStep.PassFor(ReplyEmail).PassKey)).Should().Be(RunId);
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(RunId), CancellationToken.None);
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.Outputs = state.Outputs! with
        {
            DocumentIdsByRole = new Dictionary<string, Guid>
            {
                [NdaIntakeHarness.RedlineRole] = Redline,
                [NdaIntakeHarness.ExternalRole] = External,
                [NdaIntakeHarness.CleanRole] = Clean,
            },
            ReturnDocumentRoles = NdaIntakeHarness.ReturnRoles,
        };
        state.ApprovedOn = bed.Time.GetUtcNow();
        state.ApprovedVersions = new Dictionary<Guid, string> { [Redline] = Approved, [External] = Approved, [Clean] = Approved };
        state.ApprovedByContactId = AttorneyContact;
        state.ApprovedFiles = IntakeOutputFiles.Approved(Redline, External, Clean);
        state.ApprovedRecipient = IntakeApprovalFingerprint.OfRecipient(RequesterContact, Requester);
        row[IntakeRunStore.RunState] = state.Serialize();
        bed.Dataverse.Seed(row);
        return bed;
    }

    private static Task<JobOutcome> DeliverAsync(IntakeRunTestBed bed, TestDoor door, int deliveryCount = 1, CancellationToken ct = default) =>
        bed.CreateHandler(door).ProcessAsync(IntakeRunTestBed.Job(RunId, deliveryCount: deliveryCount), ct);

    private static void HeldForTheUnknownOutcome(IntakeRunTestBed bed)
    {
        bed.Run(RunId).State.Held!.Code.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId).GetAttributeValue<string>(IntakeRunStore.RunErrorMessage)
            .Should().Contain(EmailReturn.Holds.OutcomeUnknown).And.Contain("check the mailbox's Sent Items first").And.Contain("without sending an email");
    }

    [Fact]
    public async Task ThroughTheJob_AnApprovedRun_IsReturnedWithOneEmail_NamingItsStoredApprover()
    {
        var bed = await ApprovedBedAsync();

        (await DeliverAsync(bed, Door(store: bed.Store))).Status.Should().Be(JobStatus.Completed);

        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        _sent.Should().ContainSingle().Which.Cc.Should().Equal(Attorney);
    }

    [Fact]
    public async Task ThroughTheJob_TheFilingChangedAfterTheApproval_HoldsTheRun()
    {
        var bed = await ApprovedBedAsync();
        Refile(Asked.TheRequest, "under a secure matter");

        (await DeliverAsync(bed, Door(store: bed.Store))).Status.Should().Be(JobStatus.Poisoned);

        bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId).GetAttributeValue<string>(IntakeRunStore.RunErrorMessage).Should().Be(
            $"Intake run {RunId:D} stopped at Return ({IntakeRunCodes.ReturnMessageFailed}: {EmailReturn.Holds.FilingNotOrdinary}). "
            + "Fix the cause, then re-drive the run; it resumes from its stored state.");
        bed.Run(RunId).State.Markers.Should().NotContainKey(EmailReturn.EmailMarker);
        NothingReleasedOrSent();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the dead-letter re-drive
    public async Task ThroughTheJob_AnUnknownOutcome_IsHeldUntilAReDrive_AndNeverSentAgain(bool requireHeld)
    {
        var bed = await ApprovedBedAsync();
        var door = Door(store: bed.Store);
        door.SendFault = new TimeoutException("Test: the send timed out.");

        // The hold cannot be written, so the message is delivered again.
        var refused = 0;
        bed.Dataverse.RunWriteHook = (state, _) =>
            state.Held is not null && refused++ == 0 ? new TimeoutException("Test: the hold write timed out.") : null;
        (await DeliverAsync(bed, door)).Status.Should().NotBe(JobStatus.Completed);
        refused.Should().Be(1);
        bed.Run(RunId).State.Held.Should().BeNull();

        door.SendFault = null;
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);
        HeldForTheUnknownOutcome(bed);

        // Held, and delivered again without a re-drive.
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);
        HeldForTheUnknownOutcome(bed);

        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld)).Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Completed);

        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        door.SendAttempts.Should().Be(1, "only the first delivery tried to send");
        _sent.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThroughTheJob_AFinalDeliveryWhoseUnknownHoldIsNotStored_IsHeldAsUnknownFirst_AndReturnedOnlyAfterThat(bool requireHeld)
    {
        var bed = await ApprovedBedAsync();
        var door = Door(store: bed.Store);
        door.SendFault = new TimeoutException("Test: the send timed out.");
        var refused = 0;
        bed.Dataverse.RunWriteHook = (state, _) =>
            state.Held is { Code: IntakeRunCodes.ReturnMessageFailed } && refused++ == 0 ? new TimeoutException("Test: the hold write timed out.") : null;

        (await DeliverAsync(bed, door, deliveryCount: 100)).Status.Should().Be(JobStatus.Poisoned);

        var exhausted = bed.Run(RunId).State;
        exhausted.Held!.Code.Should().Be(IntakeRunCodes.Exhausted);
        exhausted.Markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.EmailKey(RunId), "the marker is stored only with its hold");

        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld)).Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);
        HeldForTheUnknownOutcome(bed);
        bed.Run(RunId).State.Markers[EmailReturn.EmailMarker].Should().Be(EmailReturn.UnknownKey(RunId, 1));
        bed.RequestStage().Should().NotBe(IntakeRequestStages.Returned);

        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld)).Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Completed);

        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        door.SendAttempts.Should().Be(1);
        _sent.Should().BeEmpty();
    }

    [Fact]
    public async Task ThroughTheJob_ADeadLetterReDriveAfterAStopBetweenSendAndHold_IsHeldAsUnknownFirst()
    {
        var bed = await ApprovedBedAsync();
        using var stop = new CancellationTokenSource();
        var door = Door(store: bed.Store);
        door.OnSend = () =>
        {
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        };
        var stopped = () => DeliverAsync(bed, door, ct: stop.Token);
        await stopped.Should().ThrowAsync<OperationCanceledException>();
        bed.Run(RunId).State.Held.Should().BeNull();
        door.OnSend = null;

        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None)).Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);
        HeldForTheUnknownOutcome(bed);

        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None)).Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Completed);
        door.SendAttempts.Should().Be(1);
        _sent.Should().BeEmpty();
    }

    [Theory]
    [InlineData(IntakeRequestStages.Closed, 0)]
    [InlineData(IntakeRequestStages.AwaitingApproval, 1)]
    public async Task ThroughTheJob_ARequestEndedBeforeTheReDrive_IsHeld_AndKeepsItsStage(int stage, int state)
    {
        var bed = await ApprovedBedAsync();
        var door = Door(store: bed.Store);
        door.SendFault = Problem("DAILY_SEND_LIMIT_REACHED", null);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);
        door.SendFault = null;
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, RequestId);
        request[IntakeRunStore.RequestIntakeStage] = new OptionSetValue(stage);
        request["statecode"] = new OptionSetValue(state);
        bed.Dataverse.Seed(request);

        await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);

        bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId).GetAttributeValue<string>(IntakeRunStore.RunErrorMessage)
            .Should().Contain(EmailReturn.Holds.RequestEnded);
        bed.RequestStage().Should().Be(stage);
        _sent.Should().BeEmpty();
    }

    [Fact]
    public async Task ThroughTheJob_AReDriveOfAnUnsentEmail_OnAnOpenRequest_IsReturned()
    {
        var bed = await ApprovedBedAsync();
        var door = Door(store: bed.Store);
        door.SendFault = Problem("DAILY_SEND_LIMIT_REACHED", null);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);
        door.SendFault = null;

        await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Completed);

        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        _sent.Should().ContainSingle();
    }

    // ── An administrator's decision ─────────────────────────────────────────────────────────────────────────────

    /// <summary>The run held because the document it reviewed is Restricted.</summary>
    private async Task<(IntakeRunTestBed Bed, TestDoor Door)> HeldForADecisionAsync()
    {
        var bed = await ApprovedBedAsync();
        _world.Set(Document, IntakeRunTestBed.DocumentId, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted));
        var door = Door(store: bed.Store);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);
        bed.Run(RunId).State.Held!.AwaitsDecision.Should().BeTrue();
        NothingReleasedOrSent();
        return (bed, door);
    }

    [Fact]
    public async Task ThroughTheJob_FinishedWithoutDocuments_CompletesOnce_OverARefusedSend_AndKeepsWhoDecided()
    {
        var (bed, door) = await HeldForADecisionAsync();
        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true, "admin-1", withoutDocuments: true))
            .Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
        var decidedAt = bed.Time.GetUtcNow();
        door.SendFault = Problem("DAILY_SEND_LIMIT_REACHED", null);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);
        door.SendFault = null;

        // The next re-drive says nothing about documents: the decision is the run's.
        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true, "admin-2")).Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Completed);
        await DeliverAsync(bed, door);

        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        _sent.Should().ContainSingle().Which.AttachmentDocumentIds.Should().BeNull();
        _events.Should().NotContain("transaction");
        bed.Run(RunId).State.WithoutDocuments.Should().Be(new IntakeWithoutDocuments("admin-1", decidedAt));
    }

    [Fact]
    public async Task ThroughTheJob_ReturnedAgain_HoldsWhileNothingChanged_AndReturnsOnceTheLevelIsStandard()
    {
        var (bed, door) = await HeldForADecisionAsync();
        await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true, "admin-1");
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);
        bed.Run(RunId).State.Held.Should().Match<IntakeRunHold>(h => h.AwaitsDecision && h.DecidedAt == null, "the next decision is open");
        NothingReleasedOrSent();

        _world.Set(Document, IntakeRunTestBed.DocumentId, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Standard));
        await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true, "admin-1");
        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Completed);
        await DeliverAsync(bed, door);

        _sent.Should().ContainSingle().Which.AttachmentDocumentIds.Should().BeEquivalentTo(new[] { External, Clean }.Select(id => id.ToString()));
        StoredLevel(External).Should().Be(InheritedAccessPermission.Standard);
        bed.Run(RunId).State.WithoutDocuments.Should().BeNull();
    }

    [Fact]
    public async Task ThroughTheJob_FinishedWithoutDocuments_WithAnOutputAlreadyOpen_Holds_AndTheDecisionEnds()
    {
        var (bed, door) = await HeldForADecisionAsync();
        _world.Set(Document, External, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Standard));
        await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true, "admin-1", withoutDocuments: true);

        (await DeliverAsync(bed, door)).Status.Should().Be(JobStatus.Poisoned);

        var state = bed.Run(RunId).State;
        state.WithoutDocuments.Should().BeNull();
        state.Held!.AwaitsDecision.Should().BeFalse();
        _sent.Should().BeEmpty();
    }

    // ── The hold text ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheHoldText_OfAnUnknownOutcome_SaysToCheckTheSentItems_AndThatAReDriveDoesNotSend()
    {
        IntakeRunJobHandler.AttentionText(RunId, IntakeRunStage.Return, IntakeRunCodes.ReturnMessageFailed, EmailReturn.Holds.OutcomeUnknown)
            .Should().Be($"Intake run {RunId:D} stopped at Return ({IntakeRunCodes.ReturnMessageFailed}: email_outcome_unknown). "
                + "The email may have been sent: check the mailbox's Sent Items first. A re-drive closes the run without sending an email.");
    }

    [Theory]
    [InlineData("message_outcome_unknown", ": message_outcome_unknown")] // the Front Door's
    [InlineData(EmailReturn.Holds.NotSent, ": message_not_sent")]
    [InlineData(EmailReturn.Holds.FilingNotOrdinary, ": filing_not_ordinary")]
    [InlineData(null, "")]
    public void TheHoldText_OfAnyOtherCode_IsUnchanged(string? detail, string shown)
    {
        IntakeRunJobHandler.AttentionText(RunId, IntakeRunStage.Return, IntakeRunCodes.ReturnMessageFailed, detail)
            .Should().Be($"Intake run {RunId:D} stopped at Return ({IntakeRunCodes.ReturnMessageFailed}{shown}). "
                + "Fix the cause, then re-drive the run; it resumes from its stored state.");
    }

    [Theory]
    [InlineData(CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted, true)]
    [InlineData(CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectLevelUnknown, true)]
    [InlineData(CoreAncestorResolver.ReturnReleaseHoldCodes.KeptByHand, true)]
    [InlineData(CoreAncestorResolver.ReturnReleaseHoldCodes.LooserWhereFiled, true)]
    [InlineData(EmailReturn.Holds.OutputKeptRestricted, true)]
    [InlineData(CoreAncestorResolver.ReturnReleaseHoldCodes.LooserThanSubject, false)]
    [InlineData(CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned, false)]
    public void TheHoldText_NamesTheAccessPermission_AndTheDecisionOnlyWhereThereIsOne(string detail, bool decision)
    {
        IntakeRunJobHandler.AttentionText(RunId, IntakeRunStage.Return, IntakeRunCodes.ReturnReleaseFailed, detail)
            .Should().Be($"Intake run {RunId:D} stopped at Return ({IntakeRunCodes.ReturnReleaseFailed}: {detail}). " + (decision
                ? "The run waits for an administrator's decision: the Access Permission of the documents keeps the result from being returned. "
                    + "Re-drive the run after an Access Permission was changed, or re-drive it with withoutDocuments=true to finish it without documents."
                : "The Access Permission of the documents is the reason: a result is already open on the request. "
                    + "Set the right Access Permission, then re-drive the run."));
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

    /// <summary>What the matching wrote about an incoming email's filing: complete, with these records considered.</summary>
    private static string FilingTrail(params (string Field, string Table, Guid Id)[] candidates) => JsonSerializer.Serialize(new AssociationProvenance
    {
        Direction = "Incoming",
        Incomplete = false,
        Decision = new AssociationDecisionTrace
        {
            Status = "Pending",
            AutoFiled = false,
            KillSwitchEnabled = true,
            AutoFileThreshold = 0.9,
            TopDeterministicConfidence = 0,
            TopConfidence = 0,
            AiInvolved = false,
            Reason = "test",
        },
        RungsFired = [],
        Candidates = [.. candidates.Select(c => new CandidateTrace
        {
            Field = c.Field, TargetEntity = c.Table, TargetId = c.Id.ToString("D"), ReinforcedConfidence = 0.6, DeterministicConfidence = 0.6,
            Written = false, Conflict = false, Contributors = [],
        })],
        Signals = [],
    });

    /// <summary>The columns of the live tables: the world's, a request's links and the regarding pair of a request and a project.</summary>
    private static async Task<IReadOnlySet<string>> ColumnsAsync(string table, CancellationToken ct)
    {
        var columns = new HashSet<string>(await SecureChildShareWorld.ColumnProbe()(table, ct), StringComparer.OrdinalIgnoreCase);
        if (table == IntakeRunStore.RequestEntity)
            columns.UnionWith(RecordContainerResolver.ChildAncestorLinks.For(table)!.AllColumns);
        if (table is IntakeRunStore.RequestEntity or "sprk_project")
            columns.UnionWith(["sprk_regardingrecordid", "sprk_regardingrecordtype"]);
        return columns;
    }

    /// <summary>The REAL step over this world: its filing questions run the container rules and the lineage walk.</summary>
    private IntakeMailboxStep Step(IGenericEntityService entities)
    {
        var submit = new IntakeSubmitTestWorld();
        IReadOnlySet<string> roots = new HashSet<string>(StringComparer.Ordinal) { "sprk_project", Matter, "sprk_workassignment" };
        submit.Registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
        submit.Registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(roots);
        submit.Registry.Setup(r => r.ClassifyEntityAsync(It.IsIn<string>(roots), It.IsAny<CancellationToken>())).ReturnsAsync(EntitySecurability.Securable);
        var records = new RecordContainerResolver(submit.Registry.Object, entities, _logs.CreateLogger<RecordContainerResolver>());
        return new IntakeMailboxStep(
            submit.Service(), entities, new CommunicationContainerResolver(records, submit.Registry.Object, _logs.CreateLogger<CommunicationContainerResolver>()),
            records, ColumnsAsync, _options, TimeProvider.System, _logs.CreateLogger<IntakeMailboxStep>());
    }

    /// <summary>The run of the email that started its request: the request's id is that email's, and so are the run's outputs.</summary>
    private (TestDoor Door, IntakeReturnContext Context) FirstEmailsRun()
    {
        var requestId = IntakeRequestSubmitService.MailRequestIdFor(OriginEmail);
        var runId = IntakeRunStore.RunIdFor(requestId, IntakeMailboxStep.PassFor(OriginEmail).PassKey);
        _world.Add(IntakeRunStore.RunEntity, runId,
            (IntakeRunStore.RunJobType, new OptionSetValue((int)ProcessingJobType.IntakeRun)), (IntakeRunStore.RunCorrelation, OriginEmail.ToString("D")));
        _world.Add(IntakeRunStore.RequestEntity, requestId,
            (IntakeRunStore.RequestChannel, new OptionSetValue(IntakeChannels.Email)),
            ("sprk_requestedby", new EntityReference("contact", RequesterContact)),
            (IntakeRequestSubmitService.RequestCommunication, new EntityReference(Communication, OriginEmail)));
        var byRole = new[] { NdaIntakeHarness.RedlineRole, NdaIntakeHarness.ExternalRole, NdaIntakeHarness.CleanRole }
            .ToDictionary(role => role, role => NdaIntakeHarness.OutputDocumentIdFor(runId, role));
        var door = Door();
        foreach (var output in byRole.Values)
        {
            PlantOutput(output, requestId);
            door.Versions[output] = Approved;
        }

        return (door, Context() with
        {
            RequestId = requestId,
            RunId = runId,
            DocumentIdsByRole = byRole,
            ApprovedVersions = byRole.Values.ToDictionary(id => id, _ => Approved),
            ApprovedFiles = IntakeOutputFiles.Approved([.. byRole.Values]),
        });
    }

    private TestDoor Door(ApprovedSenderValidator? senders = null, IntakeRunStore? store = null)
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
        return new TestDoor(this, release, senders ?? Senders(Mailbox), entities.Object, store, new IntakeOutputFiles(Approved, External, Clean, Redline));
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
        SubjectDocumentIds = [Source],
        ApprovedVersions = new Dictionary<Guid, string> { [Redline] = Approved, [External] = Approved, [Clean] = Approved },
        ApprovedByContactId = AttorneyContact,
        ApprovedFiles = IntakeOutputFiles.Approved(Redline, External, Clean),
        ApprovedRecipient = IntakeApprovalFingerprint.OfRecipient(RequesterContact, Requester),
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
    private void PlantOutput(Guid id, Guid? requestId = null)
    {
        var create = new CreateDocumentRequest { Name = "output", ContainerId = "container" };
        NdaIntakeHarness.RestrictUntilReturn(create);
        _world.OrdinaryChild(Document, id);
        if (create.AccessPermission is { } level)
            _world.Set(Document, id, InheritedAccessPermission.Column, new OptionSetValue(level));
        _world.Set(Document, id, AccessInheritance.Column, create.AccessInheritanceRecord);
        _world.Set(Document, id, IntakeRunStore.DocumentRequest, new EntityReference(IntakeRunStore.RequestEntity, requestId ?? RequestId));
        IntakeOutputFiles.Point(_world, id);
    }

    private int? StoredLevel(Guid document) => _world.ValueOf<OptionSetValue>(Document, document, InheritedAccessPermission.Column)?.Value;

    private void NothingReleasedOrSent()
    {
        foreach (var output in new[] { External, Clean, Redline })
            StoredLevel(output).Should().Be(InheritedAccessPermission.Restricted);
        _events.Should().BeEmpty("no transaction, no marker and no send");
        _sent.Should().BeEmpty();
    }

    private sealed class TestDoor(
        EmailReturnTests test, CoreAncestorResolver release, ApprovedSenderValidator senders, IGenericEntityService entities, IntakeRunStore? store,
        IntakeOutputFiles files)
        : EmailReturn(store is null ? Store(entities) : new SplitStore(entities, store), files.Object, release, null!, null!, senders, entities, test.Step(entities),
            GrantPolicyTestDoubles.RealDenyList(test._participations, test._noAccess), test._options, test._logs.CreateLogger<EmailReturn>())
    {
        public CoreAncestorResolver Release { get; } = release;

        public int SendAttempts { get; private set; }

        /// <summary>The REAL run store over the test's Dataverse; what it needs only for creating runs and status emails is the test bed's.</summary>
        private static IntakeRunStore Store(IGenericEntityService entities)
        {
            var bed = new IntakeRunTestBed();
            return new IntakeRunStore(entities, bed.Ownership.Object, bed.Signals.Object, bed.Status.Notifier, TimeProvider.System, NullLogger<IntakeRunStore>.Instance);
        }

        /// <summary>The bed's run and request, and this world's documents.</summary>
        private sealed class SplitStore(IGenericEntityService entities, IntakeRunStore bed) : IntakeRunStore(
            entities, new IntakeRunTestBed().Ownership.Object, new IntakeRunTestBed().Signals.Object, new IntakeRunTestBed().Status.Notifier,
            TimeProvider.System, NullLogger<IntakeRunStore>.Instance)
        {
            public override Task<IntakeRunAdminView?> ReadRunAdminAsync(Guid runId, CancellationToken ct) => bed.ReadRunAdminAsync(runId, ct);

            public override Task<IntakeRequestSnapshot?> ReadRequestAsync(Guid requestId, CancellationToken ct) => bed.ReadRequestAsync(requestId, ct);
        }

        public IntakeOutputFiles Files { get; } = files;

        public Dictionary<Guid, string?> Versions => Files.Versions;

        public Dictionary<Guid, long?> Sizes => Files.Sizes;

        public Exception? SendFault { get; set; }

        /// <summary>Runs as the send starts (a delivery stopped while it is under way).</summary>
        public Action? OnSend { get; set; }

        /// <summary>When set, the door's send runs through it instead of being recorded.</summary>
        public CommunicationService? RealSend { get; set; }

        internal override Task<bool> IsCreatedByTheBffIdentityAsync(Entity row, CancellationToken ct) => Task.FromResult(true);

        internal override Task SendEmailAsync(SendCommunicationRequest email, CancellationToken ct)
        {
            SendAttempts++;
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
