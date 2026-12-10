using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// bff-performance-r1 task 022 (issue #4044): the post-send job re-reads the attachment versions the send recorded, and only from the
/// drive item the send read. The pin is a version label ("1.0"), which is not unique across files, so a document row repointed
/// between the send and the job must not make the job archive another file's version. A mismatch, or a pin that recorded no item
/// (a job queued before the member existed), is the same permanent refusal as an unreadable version: nothing is archived and the
/// sender gets the one bell at once. No response detail on this path carries exception text. The container and row checks still run
/// first on every pinned read, and the send's total-size cap stays lifted for it.
/// </summary>
public partial class CommunicationPostSendTests
{
    /// <summary>The document's row now points at <paramref name="driveId"/>/<paramref name="itemId"/> (it was repointed after the send).</summary>
    private static void RepointDocument(Harness h, SourceDocument doc, string driveId, string itemId) =>
        h.Documents.Setup(d => d.GetDocumentAsync(doc.Id.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity { Id = doc.Id.ToString(), Name = doc.Name, GraphDriveId = driveId, GraphItemId = itemId });

    /// <summary>The post-send archive of <paramref name="job"/>'s sent attachments, called directly so the refusal it raises is seen
    /// (the job handler turns it into an outcome and a bell).</summary>
    private static async Task<SdapProblemException> ArchiveSentAndRefusedAsync(
        Harness h, JobContract job, IReadOnlyList<CommunicationPostSendAttachment>? sent = null)
    {
        var payload = PayloadOf(job);
        var archive = () => h.Sut.ArchiveExistingAsync(
            payload.CommunicationId, CancellationToken.None, archiveSentAttachments: payload.ArchiveAttachments,
            sentAttachments: sent ?? payload.SentAttachments);
        return (await archive.Should().ThrowAsync<SdapProblemException>()).Which;
    }

    private void TheSenderGotTheOneBell(Harness h) =>
        h.Bells.Should().ContainSingle().Which.Entity.GetAttributeValue<EntityReference>("ownerid")
            .Should().Be(new EntityReference("systemuser", h.SenderSystemUserId));

    // ── Item 2: the pin is bound to the drive item the send read ──────────────────────────────────────────────────────

    [Fact]
    public async Task Pin_TheRowNowPointsAtAnotherItemWithTheSameVersionLabel_TheJobRefusesAtOnce_ReadsNothing_AndBellsTheSender()
    {
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        var (brief, other) = (SourceDocuments[0], SameNameDocument);
        // Between the send and the job the brief's row is repointed at another file in a container the row may still use.
        RepointDocument(h, brief, SourceDrive, other.ItemId);
        h.Files.Current(other.ItemId).Should().Be(PayloadOf(job).SentAttachments![0].VersionId, "the precondition: the version labels collide");
        var readsBeforeJob = h.Spe.Invocations.Count;

        var outcome = await h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned, "no retry brings the sent file back: the refusal is permanent");
        h.ArchivedEmls.Should().BeEmpty("another file's bytes are never archived");
        h.AttachmentDocuments.Should().BeEmpty();
        h.UploadPaths.Should().BeEmpty();
        h.Spe.Invocations.Skip(readsBeforeJob).Should().BeEmpty("nothing is read from SharePoint Embedded before the refusal");
        TheSenderGotTheOneBell(h);
        h.Warnings.Should().ContainSingle(
            l => l.Contains(brief.Id.ToString()) && l.Contains($"points at item {other.ItemId}, the send read item {brief.ItemId}"),
            "the log names the document and both items; the response does not");
    }

    [Fact]
    public async Task Pin_TheRowNowPointsAtAnotherItem_TheRefusalIsTheUnreadablePinStatus_AndItsDetailNamesNoId()
    {
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        RepointDocument(h, SourceDocuments[0], SourceDrive, SameNameDocument.ItemId);

        var refused = await ArchiveSentAndRefusedAsync(h, job);

        refused.StatusCode.Should().Be(409);
        refused.Code.Should().Be(CommunicationService.AttachmentVersionUnavailableCode, "the same refusal as a version that cannot be read");
        refused.Detail.Should().NotContain(SourceDocuments[0].ItemId).And.NotContain(SameNameDocument.ItemId)
            .And.NotContain(SourceDocuments[0].Id.ToString());
    }

    [Fact]
    public async Task Pin_AQueuedPayloadWithAVersionButNoItemId_IsRefusedLikeAnUnrecordedVersion_NeverMatchedByVersionAlone()
    {
        // A job queued before this change: its pins carry the version label only. The row still points at the file that was sent, and
        // the version is readable, yet the pin cannot be verified, so no copy is archived from it.
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        var oldPayload = JsonNode.Parse(job.Payload!.RootElement.GetRawText())!;
        foreach (var pin in oldPayload["SentAttachments"]!.AsArray())
            pin!.AsObject().Remove("DriveItemId").Should().BeTrue("the precondition: the payload carries the item id the job removes here");
        job.Payload = JsonDocument.Parse(oldPayload.ToJsonString());
        PayloadOf(job).SentAttachments.Should().OnlyContain(a => a.VersionId != null && a.DriveItemId == null);

        var outcome = await h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        h.ArchivedEmls.Should().BeEmpty();
        h.AttachmentDocuments.Should().BeEmpty();
        h.UploadPaths.Should().BeEmpty();
        TheSenderGotTheOneBell(h);
        (await ArchiveSentAndRefusedAsync(h, job)).Code.Should().Be(CommunicationService.AttachmentVersionUnavailableCode);
    }

    // ── Item 3: the pinned path's container refusal and lifted total cap ─────────────────────────────────────────────────

    [Fact]
    public async Task Pin_TheRowNowPointsOutsideAnAllowedContainer_TheJobRefuses_ReadsNoBytes_AndBellsTheSender()
    {
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        var brief = SourceDocuments[0];
        // The same item, in a drive the document's record may not use: the container check refuses before any read.
        RepointDocument(h, brief, "unclaimed-drive", brief.ItemId);
        var readsBeforeJob = h.Spe.Invocations.Count;

        var outcome = await h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        h.ArchivedEmls.Should().BeEmpty();
        h.AttachmentDocuments.Should().BeEmpty();
        h.UploadPaths.Should().BeEmpty();
        h.Spe.Invocations.Skip(readsBeforeJob).Should().BeEmpty("a file whose container is not allowed is never read, pinned or not");
        TheSenderGotTheOneBell(h);
    }

    [Fact]
    public async Task Pin_TheContainerCheckStaysFirst_ARowThatFailsBothChecksIsRefusedAsUnverifiedStorage()
    {
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        RepointDocument(h, SourceDocuments[0], "unclaimed-drive", SameNameDocument.ItemId); // another drive AND another item

        var refused = await ArchiveSentAndRefusedAsync(h, job);

        refused.StatusCode.Should().Be(409);
        refused.Code.Should().Be(RecordContainerResolver.DocumentStorageUnverifiedCode, "the container and row checks run before the item check");
    }

    [Fact]
    public async Task Pin_TheSentFilesTogetherExceedTheSendLimit_TheJobStillArchivesThem_ButANewSendOfThemIsRefused()
    {
        var overHalf = CommunicationService.MaxTotalAttachmentSizeBytes / 2 + 1; // two such files together are over the cap
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        foreach (var doc in SourceDocuments)
            SetFileSize(h.FileMetadata, doc, overHalf); // the send applied the limit to what it read; the files report more now

        var outcome = await h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed, "the job re-reads the versions the send already accepted: the total cap is not applied again");
        h.ArchivedEmls.Should().ContainSingle();
        foreach (var doc in SourceDocuments)
            h.EmlText.Should().Contain(Base64(doc.Content));

        // Must-not-fire control: the same files attached to a new send are over the limit and refused.
        var fresh = Build();
        foreach (var doc in SourceDocuments)
            SetFileSize(fresh.FileMetadata, doc, overHalf);
        var send = () => fresh.Sut.SendAsync(request, UserContext());
        (await send.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be("ATTACHMENT_LIMIT_EXCEEDED");
    }

    // ── Item 1: no exception text in a response detail on the pinned path ───────────────────────────────────────────────

    [Fact]
    public async Task Pin_TheSentVersionCannotBeFetched_TheDetailCarriesNoExceptionText_AndTheLogKeepsIt()
    {
        const string faultText = "The file's versions could not be read.";
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        h.Files.UnreadableVersionOf = SourceDocuments[0].ItemId; // Graph faults with HttpRequestException(faultText) on the version read

        var refused = await ArchiveSentAndRefusedAsync(h, job);

        refused.StatusCode.Should().Be(502);
        refused.Code.Should().Be("ATTACHMENT_DOWNLOAD_FAILED");
        refused.Detail.Should().NotBeNullOrEmpty().And.NotContain("versions could not be read");
        h.Log.Exceptions.Should().Contain(e => e.Message == faultText, "the log keeps the exception");
    }

    [Fact]
    public async Task Pin_TheDocumentRowCannotBeRead_TheDetailCarriesNoExceptionText_AndTheLogKeepsIt()
    {
        const string faultText = "DATAVERSE-FAULT-TEXT";
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        h.Documents.Setup(d => d.GetDocumentAsync(SourceDocuments[0].Id.ToString(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(faultText));

        var refused = await ArchiveSentAndRefusedAsync(h, job);

        refused.StatusCode.Should().Be(502);
        refused.Code.Should().Be("ATTACHMENT_LOOKUP_FAILED");
        refused.Detail.Should().NotBeNullOrEmpty().And.NotContain(faultText);
        h.Log.Exceptions.Should().Contain(e => e.Message == faultText, "the log keeps the exception");
    }

    [Fact]
    public async Task Pin_TheFilesMetadataCannotBeRead_TheDetailCarriesNoExceptionText_AndTheLogKeepsIt()
    {
        // A pin whose item is not in the metadata cache: the read goes to Graph, which the harness does not serve, so it faults.
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        var uncached = new SourceDocument(Guid.NewGuid(), "uncached.pdf", "item-uncached", []);
        RepointDocument(h, uncached, SourceDrive, uncached.ItemId);
        var sent = new[] { new CommunicationPostSendAttachment(uncached.Id.ToString(), "1.0", uncached.ItemId) };
        var loggedBefore = h.Log.Exceptions.Count;

        var refused = await ArchiveSentAndRefusedAsync(h, job, sent);

        refused.StatusCode.Should().Be(502);
        refused.Code.Should().Be("ATTACHMENT_DOWNLOAD_FAILED");
        var fault = h.Log.Exceptions.Skip(loggedBefore).Should().ContainSingle("the log keeps the exception").Subject;
        refused.Detail.Should().NotBeNullOrEmpty().And.NotContain(fault.Message);
    }

    [Fact]
    public async Task SendAsync_TheAttachmentDownloadFaults_TheDetailCarriesNoExceptionText_AndTheLogKeepsIt()
    {
        // Review fix: the send's own (unpinned) download, in the same loop as the pinned read, keeps the fault in the log only.
        const string faultText = "GRAPH-DOWNLOAD-FAULT-TEXT";
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var h = Build();
        h.Spe.Setup(s => s.DownloadFileAsync(SourceDrive, SourceDocuments[0].ItemId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(faultText));

        var send = () => h.Sut.SendAsync(request, UserContext());

        var refused = (await send.Should().ThrowAsync<SdapProblemException>()).Which;
        refused.StatusCode.Should().Be(502);
        refused.Code.Should().Be("ATTACHMENT_DOWNLOAD_FAILED");
        refused.Detail.Should().NotBeNullOrEmpty().And.NotContain(faultText);
        h.Log.Exceptions.Should().Contain(e => e.Message == faultText, "the log keeps the exception");
    }
}
