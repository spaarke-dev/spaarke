using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Xunit.Abstractions;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// ISS-010 part E (#3184): <see cref="SendCommunicationRequest.DeferPostSend"/> moves a decision email's post-send work (thread, .eml
/// archive, enrichment, participant index, communication-arrived) out of the request into the <see cref="CommunicationPostSendJobHandler"/>
/// job. The send, the <c>sprk_communication</c> create and the response's "sent" stay in the request; a send without the flag is unchanged.
/// </summary>
/// <remarks>
/// Module-boundary doubles only (ADR-038 §4), as <see cref="OutgoingFiledEmailArchiveTests"/>: the channel sender seam, the
/// <see cref="SpeFileStore"/> facade's upload, the Dataverse writer (<see cref="IGenericEntityService"/>, stateful: a created row answers
/// its reads), the thread resolver, the enrichment service, the job queue and the idempotency cache. The participant indexer is the real one.
/// </remarks>
public partial class CommunicationPostSendTests
{
    private const string ArchiveContainerId = "drive-archive";
    private const string SharedMailbox = "noreply@contoso.com";
    private const string UserMailbox = "author@contoso.com";
    private const int EmailArchiveSourceType = 659490003;
    private const int EmailAttachmentSourceType = 659490004;

    /// <summary>Task 020: the drive of the documents a send attaches (a business-unit container the pointer check honours).</summary>
    private const string SourceDrive = "drive-src";

    /// <summary>Task 020: a document a send attaches — its row, its file and the bytes the file holds.</summary>
    private sealed record SourceDocument(Guid Id, string Name, string ItemId, byte[] Content);

    private static readonly SourceDocument[] SourceDocuments =
    [
        new(Guid.Parse("d0c00000-0000-4000-8000-000000000201"), "brief.pdf", "item-brief", Encoding.UTF8.GetBytes("BRIEF-BYTES")),
        new(Guid.Parse("d0c00000-0000-4000-8000-000000000202"), "exhibit.docx", "item-exhibit", Encoding.UTF8.GetBytes("EXHIBIT-BYTES")),
    ];

    /// <summary>Task 020 review fix: a document the send did NOT attach (an attachment row naming it must not reach the archive).</summary>
    private static readonly SourceDocument ExtraDocument =
        new(Guid.Parse("d0c00000-0000-4000-8000-000000000203"), "unsent.txt", "item-unsent", Encoding.UTF8.GetBytes("UNSENT-BYTES"));

    /// <summary>PR #3999 review fix: a second document whose file has the same name as <c>SourceDocuments[0]</c> (brief.pdf).</summary>
    private static readonly SourceDocument SameNameDocument =
        new(Guid.Parse("d0c00000-0000-4000-8000-000000000204"), "brief.pdf", "item-brief-2", Encoding.UTF8.GetBytes("SECOND-BRIEF-BYTES"));

    private static IEnumerable<SourceDocument> AllDocuments => SourceDocuments.Append(ExtraDocument).Append(SameNameDocument);

    /// <summary>
    /// Task 020 review fix (#archive-pin): the attached documents' files in SharePoint Embedded — each file's versions (Graph ids
    /// "1.0", "2.0", …; the last is current). As Graph does, the versions API does not serve the current version (it answers 400),
    /// and a version dropped from the history is not found.
    /// </summary>
    private sealed class SourceFiles
    {
        private readonly Dictionary<string, List<byte[]?>> _versions =
            AllDocuments.ToDictionary(d => d.ItemId, d => new List<byte[]?> { d.Content });

        /// <summary>Task 021 review fix: the file whose current version id cannot be read (Graph faults); null: every file answers.</summary>
        public string? UnreadableVersionOf { get; set; }

        public string Current(string itemId)
        {
            if (itemId == UnreadableVersionOf)
                throw new HttpRequestException("The file's versions could not be read.");
            lock (_versions) return $"{_versions[itemId].Count}.0";
        }

        public byte[] CurrentBytes(string itemId)
        {
            lock (_versions) return _versions[itemId][^1]!;
        }

        /// <summary>Someone saves a new version of the file.</summary>
        public void Edit(string itemId, byte[] content)
        {
            lock (_versions) _versions[itemId].Add(content);
        }

        /// <summary>A prior version leaves the history (version trimming, or deleted by a user).</summary>
        public void DropVersion(string itemId, string versionId)
        {
            lock (_versions) _versions[itemId][int.Parse(versionId.Split('.')[0]) - 1] = null;
        }

        public byte[]? Version(string itemId, string versionId)
        {
            lock (_versions)
            {
                var history = _versions[itemId];
                if (versionId == $"{history.Count}.0")
                    throw new InvalidOperationException("Failed to download file version: You cannot get the content of the current version.");
                return int.TryParse(versionId.Split('.')[0], out var n) && n >= 1 && n < history.Count ? history[n - 1] : null;
            }
        }
    }

    private static readonly Guid MatterId = Guid.Parse("a1a1a1a1-0000-0000-0000-0000000000e1");

    private readonly ITestOutputHelper _output;

    public CommunicationPostSendTests(ITestOutputHelper output) => _output = output;

    // ── The profile: what an Assign Task email costs the commit request ────────────────────────────────────────

    [Fact]
    public async Task AssignTaskEmail_Deferred_TheRequestMakesFewerDataverseCalls_AndNoAiCall_AndQueuesOneJob()
    {
        var before = Build();
        await before.Sut.SendAsync(AssignTaskShape(defer: false), UserContext());
        var after = Build();
        await after.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());

        _output.WriteLine($"in-request Dataverse calls: before {before.DataverseCalls}, after {after.DataverseCalls}");
        _output.WriteLine($"in-request enrichment (AI) calls: before {before.EnrichCalls}, after {after.EnrichCalls}");
        _output.WriteLine($"in-request SPE uploads: before {before.UploadPaths.Count}, after {after.UploadPaths.Count}");
        _output.WriteLine($"in-request thread resolves: before {before.ThreadCalls.Count}, after {after.ThreadCalls.Count}");

        before.EnrichCalls.Should().Be(1, "today the email is enriched (triage and propose: the AI) inside the request");
        after.EnrichCalls.Should().Be(0, "the deferred send leaves enrichment to the job");
        before.UploadPaths.Should().ContainSingle();
        after.UploadPaths.Should().BeEmpty("the .eml archive moved to the job");
        before.ThreadCalls.Should().ContainSingle();
        after.ThreadCalls.Should().BeEmpty("the thread moved to the job");
        after.DataverseCalls.Should().BeLessThan(before.DataverseCalls);
        after.PostSendJobs.Should().ContainSingle();
        before.PostSendJobs.Should().BeEmpty();

        // What stays: the row, filed and carrying its correlation id (AlreadySentAsync's key).
        var row = after.Communications.Should().ContainSingle().Subject.Entity;
        row.GetAttributeValue<string>("sprk_correlationid").Should().Be("assign-task-corr");
        row.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(MatterId);
        row.GetAttributeValue<bool>("sprk_isinternalonly").Should().BeTrue();
    }

    // ── Must not fire: the flag off is today's behaviour ───────────────────────────────────────────────────────

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task FlagOff_EverythingRunsInline_AsBefore_AndNoPostSendJobIsQueued(SendMode mode)
    {
        var h = Build();

        var response = await h.Sut.SendAsync(AssignTaskShape(defer: false) with { SendMode = mode }, mode == SendMode.User ? UserContext() : null);

        h.PostSendJobs.Should().BeEmpty();
        h.ThreadCalls.Should().ContainSingle();
        h.EnrichCalls.Should().Be(1);
        h.ParticipantRows.Should().NotBeEmpty();
        var eml = h.ArchivedEmls.Should().ContainSingle().Subject;
        response.ArchivedDocumentId.Should().Be(eml.Id);
        h.Jobs.Select(j => j.SubjectId).Should().Contain(eml.Id.ToString(), "the archived .eml is profiled, as before");
    }

    // ── The response says "sent", never "archived", before the job runs ────────────────────────────────────────

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task Deferred_TheResponseSaysSent_NeverArchived_AndOneJobCarriesIdsOnly(SendMode mode)
    {
        var h = Build();
        var request = AssignTaskShape(defer: true) with { SendMode = mode, Bcc = ["hidden@example.com"] };

        var response = await h.Sut.SendAsync(request, mode == SendMode.User ? UserContext() : null);

        response.Status.Should().Be(CommunicationStatus.Send);
        response.CommunicationId.Should().Be(h.Communications.Single().Id);
        response.ArchivedDocumentId.Should().BeNull("nothing is archived before the job runs");
        response.ArchivalWarning.Should().BeNull();
        h.ArchivedEmls.Should().BeEmpty();
        h.ParticipantRows.Should().BeEmpty("the participant index moved to the job");

        var job = h.PostSendJobs.Should().ContainSingle().Subject;
        job.IdempotencyKey.Should().Be($"comm-postsend:{response.CommunicationId:N}");
        job.CorrelationId.Should().Be("assign-task-corr");
        job.MaxAttempts.Should().Be(JobContract.MaxDeliveryCount);
        var payload = job.Payload!.RootElement.GetRawText();
        payload.Should().NotContain("recipient@example.com").And.NotContain("hidden@example.com").And.NotContain("Status update");
        var read = job.Payload.Deserialize<CommunicationPostSendPayload>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        read.Archive.Should().BeTrue("the row is filed to a record (D-217)");
        read.Enrich.Should().BeTrue();
        read.SenderSystemUserId.Should().Be(
            h.Communications.Single().Entity.GetAttributeValue<EntityReference>("sprk_sentby")?.Id,
            "ontology-r1 condition (b): the systemuser the send resolved (none for a shared-mailbox send without a caller)");
    }

    // ── A failed send still fails, with nothing queued ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task Deferred_AFailedSend_StillThrowsTheSendError_AndQueuesNothing(SendMode mode)
    {
        var h = Build(sendFault: new SdapProblemException("GRAPH_SEND_FAILED", "Email Send Failed", "graph 500", 502));

        var act = () => h.Sut.SendAsync(AssignTaskShape(defer: true) with { SendMode = mode }, mode == SendMode.User ? UserContext() : null);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be("GRAPH_SEND_FAILED");
        h.Jobs.Should().BeEmpty();
        h.Communications.Should().BeEmpty();
    }

    // ── The guard ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Deferred_WithServerSendOptions_IsRefusedBeforeAnythingIsSent()
    {
        // bff-performance-r1 task 021: a send into a thread, or with attachments, may now be deferred (see the Interactive_ tests);
        // a server send's in-memory attachments have no document version the job could read, so it keeps its tail inline. #4504: a
        // Message may be deferred too (CommunicationServiceMessageSendCharacterizationTests, the PostSend part).
        var h = Build();

        await FluentActions.Invoking(() => h.Sut.SendAsync(AssignTaskShape(defer: true) with { ServerSend = new ServerSendOptions() }, UserContext()))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("A deferred post-send*");

        h.SendCalls.Should().Be(0);
        h.Created.Should().BeEmpty();
    }

    // ── The job: once per communication ────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task TheJob_RunTwice_MakesOneDocument_OneThread_AndEnrichesOnce(SendMode mode)
    {
        var h = Build();
        var response = await h.Sut.SendAsync(AssignTaskShape(defer: true) with { SendMode = mode }, mode == SendMode.User ? UserContext() : null);
        var job = h.PostSendJobs.Single();
        var handler = h.Handler();

        var first = await handler.ProcessAsync(job, CancellationToken.None);
        h.Idempotency.Forget(); // the cache lost every entry (its read fails open): only the durable guards remain
        var second = await handler.ProcessAsync(job, CancellationToken.None);

        first.Status.Should().Be(JobStatus.Completed);
        second.Status.Should().Be(JobStatus.Completed);
        var eml = h.ArchivedEmls.Should().ContainSingle("ArchiveExistingAsync finds the first run's Document").Subject;
        eml.Entity.GetAttributeValue<EntityReference>("sprk_relatedcommunication").Id.Should().Be(response.CommunicationId!.Value);
        h.UploadPaths.Should().ContainSingle();
        h.ThreadCalls.Should().ContainSingle("the second run sees the row's thread");
        h.EnrichCalls.Should().Be(1, "the second run sees the first run's review row");
        h.EnrichArchiveIds.Should().Equal(eml.Id);
        h.Jobs.Count(j => j.SubjectId == eml.Id.ToString()).Should().Be(1, "the .eml is profiled once");
    }

    [Fact]
    public async Task TheJob_RedeliveredWithItsMarkers_DoesNothingAgain_AndEmitsArrivedOnce()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var job = h.PostSendJobs.Single();
        var handler = h.Handler();

        await handler.ProcessAsync(job, CancellationToken.None);
        var participantRows = h.ParticipantRows.Count;
        var calls = h.DataverseCalls;
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        handler.Arrived.Should().Be(1);
        h.ParticipantRows.Count.Should().Be(participantRows).And.BeGreaterThan(0);
        h.DataverseCalls.Should().Be(calls, "a done job reads nothing");
    }

    [Fact]
    public async Task TheJob_CreatesTheThreadPrivate_WhenTheSendAskedForIt()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true) with { CreateThreadPrivate = true }, UserContext());

        await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None);

        h.ThreadCalls.Should().ContainSingle().Which.CreatePrivate.Should().BeTrue();
    }

    [Fact]
    public async Task TheJob_PlainTextWithBcc_ArchivesTheSentFormatAndBcc()
    {
        // Q2: the job's .eml of a PlainText + Bcc inquiry carries both, as the send-time archive did.
        var h = Build();
        await h.Sut.SendAsync(
            AssignTaskShape(defer: true) with { BodyFormat = BodyFormat.PlainText, Body = "Plain body.", Bcc = ["hidden@example.com"] },
            UserContext());

        await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None);

        var eml = Encoding.UTF8.GetString(h.UploadedBytes.Should().ContainSingle().Subject);
        eml.Should().Contain("hidden@example.com");
        eml.Should().Contain("text/plain");
    }

    [Fact]
    public async Task TheJob_ARowThatNoLongerExists_IsDone()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        h.Rows.Clear();

        (await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        h.ArchivedEmls.Should().BeEmpty();
        h.EnrichCalls.Should().Be(0);
    }

    [Fact]
    public async Task TheJob_AnArchiveFaultBeforeTheFinalDelivery_IsRetried_WithoutEnrichment_ThenCompletes()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var job = h.PostSendJobs.Single();
        var handler = h.Handler();

        h.UploadFails = true;
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        h.EnrichCalls.Should().Be(0, "RAG indexing needs the document; enrichment waits for the retry");
        handler.Arrived.Should().Be(1, "arrived does not wait for the archive");

        h.UploadFails = false;
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        h.ArchivedEmls.Should().ContainSingle();
        h.EnrichCalls.Should().Be(1);
        handler.Arrived.Should().Be(1);
    }

    // ── #4652: a host that stops while the job runs loses no step ─────────────────────────────────────────────

    [Fact]
    public async Task TheJob_TheHostStopsDuringTheEnrichment_TheStepsAreNotCancelled_AndArrivedIsEmitted()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        using var host = new CancellationTokenSource();
        h.ReviewQueryAsked = host.Cancel; // the enrichment's first read
        var handler = h.Handler();

        (await handler.ProcessAsync(h.PostSendJobs.Single(), host.Token)).Status.Should().Be(JobStatus.Completed);

        host.IsCancellationRequested.Should().BeTrue();
        Enrichments(h).Should().ContainSingle().Which.Token.CanBeCanceled.Should().BeFalse(
            "the steps swallow a cancellation, so they would be skipped and marked done");
        h.ParticipantRows.Should().NotBeEmpty();
        h.Entities.Verify(e => e.CreateAsync(
            It.Is<Entity>(x => x.LogicalName == "sprk_communicationparticipant"), It.Is<CancellationToken>(t => t.CanBeCanceled)), Times.Never);
        handler.Arrived.Should().Be(1);
        handler.ArrivedToken.CanBeCanceled.Should().BeFalse();
    }

    [Fact]
    public async Task TheJob_TheHostStopsDuringTheArchive_TheRestIsLeftForTheRedelivery()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var job = h.PostSendJobs.Single();
        using var host = new CancellationTokenSource();
        h.UploadGate = () => { host.Cancel(); return Task.CompletedTask; };
        var handler = h.Handler();

        var stopped = () => handler.ProcessAsync(job, host.Token);
        await stopped.Should().ThrowAsync<OperationCanceledException>("an unsettled job is redelivered");
        h.EnrichCalls.Should().Be(0);
        handler.Arrived.Should().Be(0);

        h.UploadGate = null;
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        h.ArchivedEmls.Should().ContainSingle();
        h.EnrichCalls.Should().Be(1);
        handler.Arrived.Should().Be(1);
        h.ThreadCalls.Should().ContainSingle().Which.Should().NotBeNull();
    }

    [Fact]
    public async Task TheJob_TheHostStopsOnTheFinalDelivery_WhoseArchiveFailed_StillBellsTheSender()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        using var host = new CancellationTokenSource();
        h.UploadFails = true;
        h.UploadGate = () => { host.Cancel(); return Task.CompletedTask; };
        var handler = h.Handler();

        (await handler.ProcessAsync(job, host.Token)).Status.Should().Be(JobStatus.Failed);

        host.IsCancellationRequested.Should().BeTrue();
        h.Bells.Should().ContainSingle();
        h.EnrichCalls.Should().Be(1);
        handler.Arrived.Should().Be(1);
    }

    // ── The final archive failure bells the sender, once ──────────────────────────────────────────────────────

    [Fact]
    public async Task TheJob_ArchiveFailsOnItsFinalDelivery_BellsTheSenderOnce_WithALinkToTheEmail()
    {
        var h = Build();
        var response = await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var id = response.CommunicationId!.Value;
        var sentBy = h.Rows[id].GetAttributeValue<EntityReference>("sprk_sentby").Id;
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        var handler = h.Handler();
        h.UploadFails = true;

        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed, "a re-drive of the dead job");

        var bell = h.Bells.Should().ContainSingle("the :archive-bell marker keeps a re-drive from a second bell").Subject.Entity;
        bell.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("systemuser", sentBy), "the sender, never the owning team");
        bell.GetAttributeValue<string>("title").Should().Be("An email you sent was not saved to SharePoint");
        var data = JsonDocument.Parse(bell.GetAttributeValue<string>("data")).RootElement;
        data.GetProperty("actionUrl").GetString().Should().Be($"/main.aspx?etn=sprk_communication&id={id:D}&pagetype=entityrecord");
        data.GetProperty("regardingId").GetString().Should().Be(id.ToString());
        h.Probe.Asked.Should().ContainSingle().Which.Should().Be((sentBy, "sprk_communications", id));
        h.ArchivedEmls.Should().BeEmpty();
    }

    [Fact]
    public async Task TheJob_ArchiveFailsBeforeItsFinalDelivery_DoesNotBell()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount - 1;
        h.UploadFails = true;

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);

        h.Bells.Should().BeEmpty("the archive is retried");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheJob_TheSenderCannotOpenTheEmail_TheBellNamesNoRecord(bool dataverseDidNotAnswer)
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        h.Probe.Rights = dataverseDidNotAnswer ? null : AccessRights.Read; // Read without AppendTo is not enough to save it
        h.UploadFails = true;

        await h.Handler().ProcessAsync(job, CancellationToken.None);

        var bell = h.Bells.Should().ContainSingle().Subject.Entity;
        bell.Contains("data").Should().BeFalse("no link and no regarding record when the recipient cannot open it (D-123)");
        bell.GetAttributeValue<string>("body").Should().Be("Ask your administrator to save it.");
    }

    [Fact]
    public async Task TheJob_AnArchiveThatCanNeverSucceed_BellsAtOnce()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var job = h.PostSendJobs.Single(); // first delivery
        h.UploadFault = new InvalidOperationException("ArchiveContainerId not configured for SPE archival");

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Poisoned);

        h.Bells.Should().ContainSingle();
    }

    [Theory]
    [InlineData("ATTACHMENT_NOT_FOUND", 404)]
    [InlineData("ATTACHMENT_MISSING_SPE_REF", 422)]
    public async Task TheJob_ASentAttachmentIsGoneAfterTheSend_BellsAtOnce_WithoutRetries(string code, int status)
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var job = h.PostSendJobs.Single(); // first delivery: a retry cannot bring the attachment back
        h.UploadFault = new SdapProblemException(code, "Attachment unavailable", "the attachment cannot be read", status);

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Poisoned);

        h.Bells.Should().ContainSingle();
    }

    /// <summary>Task 172: the container refusal that carries a failed read decided nothing; without one it is final.</summary>
    [Theory]
    [InlineData(true, JobStatus.Failed, 0)]
    [InlineData(false, JobStatus.Poisoned, 1)]
    public async Task TheJob_AContainerThatCannotBeVerified_IsRetried_OnlyWhenARecordCouldNotBeRead(bool readFailed, JobStatus status, int bells)
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var job = h.PostSendJobs.Single();
        h.UploadFault = new SdapProblemException("container_ancestor_unverifiable", "Cannot be verified", "its filing", 409,
            innerException: readFailed ? new TimeoutException("Dataverse unavailable") : null);

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(status);

        h.Bells.Should().HaveCount(bells);
    }

    [Fact]
    public async Task TheJob_ASharedMailboxSendWithNoSender_RaisesNoBell()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true) with { SendMode = SendMode.SharedMailbox }, null);
        h.Communications.Single().Entity.Contains("sprk_sentby").Should().BeFalse("the precondition: no sender to bell");
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        h.UploadFails = true;

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);

        h.Bells.Should().BeEmpty("never the owning team");
        // ontology-r1 condition (a): one stable, queryable Error naming the communication and the correlation id.
        var id = h.Communications.Single().Id;
        h.HandlerLog.At(LogLevel.Error).Should().ContainSingle(m => m.StartsWith("[COMM-POSTSEND] Archive bell not raised: no sender for communication"))
            .Which.Should().Contain(id.ToString()).And.Contain("assign-task-corr");
    }

    [Fact]
    public async Task TheJob_ASharedMailboxSendWhoseSenderLookupFailed_BellsTheSenderResolvedFromTheirObjectId()
    {
        // #3261 (ISS-012): an external assignee's email goes from the shared mailbox, and its sender lookup failing there only warns, so
        // the row and the payload name no sender. The payload still carries the sender's object id; the bell resolves it again.
        var h = Build();
        h.SenderLookupFault = new TimeoutException("dataverse");
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true) with { SendMode = SendMode.SharedMailbox }, UserContext()))
            .CommunicationId!.Value;
        h.SenderLookupFault = null;
        h.Rows[id].Contains("sprk_sentby").Should().BeFalse("the precondition: the send resolved no sender");
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        h.UploadFails = true;

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed, "the archive failed");

        h.Bells.Should().ContainSingle("the sender is told the email was not filed").Which.Entity.GetAttributeValue<EntityReference>("ownerid")
            .Should().Be(new EntityReference("systemuser", h.SenderSystemUserId));
        h.Probe.Asked.Should().ContainSingle().Which.Should().Be((h.SenderSystemUserId, "sprk_communications", id), "the same D-123 rights check");
        h.HandlerLog.At(LogLevel.Error).Should().NotContain(m => m.Contains("Archive bell not raised"));
    }

    [Fact]
    public async Task TheJob_TheSenderLookupFaultsAgainAtTheBell_RaisesNoBellNow_AndARedriveBellsOnce()
    {
        // #3261: a lookup that faults at bell time is logged and leaves the bell marker unset, so the re-drive of the dead job retries it.
        var h = Build();
        h.SenderLookupFault = new TimeoutException("dataverse");
        await h.Sut.SendAsync(AssignTaskShape(defer: true) with { SendMode = SendMode.SharedMailbox }, UserContext());
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        h.UploadFails = true;
        var handler = h.Handler();

        await handler.ProcessAsync(job, CancellationToken.None);
        h.Bells.Should().BeEmpty("the sender could not be resolved yet");
        h.HandlerLog.At(LogLevel.Error).Should().Contain(m => m.Contains("archive bell") && m.Contains("was not created (TimeoutException)"));

        h.SenderLookupFault = null;
        await handler.ProcessAsync(job, CancellationToken.None);
        await handler.ProcessAsync(job, CancellationToken.None);

        h.Bells.Should().ContainSingle("the re-drive told the sender, once").Which.Entity.GetAttributeValue<EntityReference>("ownerid")
            .Should().Be(new EntityReference("systemuser", h.SenderSystemUserId));
    }

    [Fact]
    public async Task TheJob_TheRowNamesNoSender_BellsTheSenderTheRequestResolved()
    {
        // ontology-r1 condition (b): the payload carries the systemuser the send resolved; the row's empty sprk_sentby falls back to it.
        var h = Build();
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var sender = h.Rows[id].GetAttributeValue<EntityReference>("sprk_sentby").Id;
        h.Rows[id].Attributes.Remove("sprk_sentby");
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        h.UploadFails = true;
        var handler = h.Handler();

        await handler.ProcessAsync(job, CancellationToken.None);
        await handler.ProcessAsync(job, CancellationToken.None);

        h.Bells.Should().ContainSingle().Which.Entity.GetAttributeValue<EntityReference>("ownerid")
            .Should().Be(new EntityReference("systemuser", sender));
        h.Probe.Asked.Should().ContainSingle().Which.Should().Be((sender, "sprk_communications", id), "the same D-123 rights check on the link");
        h.HandlerLog.At(LogLevel.Error).Should().NotContain(m => m.Contains("Archive bell not raised"));
    }

    // ── Run 3 (review F1): a fault outside the archive on the final delivery keeps the one bell ──────────────

    public static TheoryData<string> FaultsOutsideTheArchive => new() { "review-row query", "arrived emit", "row read" };

    [Theory]
    [MemberData(nameof(FaultsOutsideTheArchive))]
    public async Task TheJob_FinalDelivery_TheArchiveFailed_ThenAnotherStepFaults_StillBellsOnce_AndLogsOneError(string fault)
    {
        var h = Build();
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var sender = h.Rows[id].GetAttributeValue<EntityReference>("sprk_sentby").Id;
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        h.UploadFails = true;
        var handler = h.Handler();
        var boom = new TimeoutException("dataverse");
        switch (fault)
        {
            case "review-row query": h.ReviewQueryFault = boom; break;
            case "arrived emit": handler.ArrivedFault = boom; break;
            default: h.RowReadFault = boom; break; // the row is never read: the bell goes to the payload's sender
        }

        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        var errors = h.HandlerLog.At(LogLevel.Error);
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed, "a re-drive of the dead job");

        h.Bells.Should().ContainSingle("the final delivery's bell is not lost, and a re-drive adds none")
            .Which.Entity.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("systemuser", sender));
        // The review-row and row-read faults: one Error (the archive's, or the final delivery's). The arrived fault: the archive's final
        // Error, then the final delivery's for the step that faulted after it.
        errors.Should().HaveCount(fault == "arrived emit" ? 2 : 1).And.OnlyContain(m => m.Contains(id.ToString()));
        h.HandlerLog.At(LogLevel.Warning).Should().NotContain(m => m.Contains("it will be redelivered") && m.Contains("post-send work"),
            "the final delivery is never redelivered");
    }

    [Fact]
    public async Task TheJob_FinalDelivery_AFaultAfterASuccessfulArchive_LogsAnError_AndDoesNotBell()
    {
        var h = Build();
        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        var handler = h.Handler();
        handler.ArrivedFault = new TimeoutException("outbox");

        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);

        h.ArchivedEmls.Should().ContainSingle();
        h.Bells.Should().BeEmpty("the email was saved");
        h.HandlerLog.At(LogLevel.Error).Should().ContainSingle(m => m.Contains("failed on its final delivery") && m.Contains("assign-task-corr"));
    }

    // ── Run 3 (K2): a 409 archive_in_progress on the final delivery ───────────────────────────────────────────────

    [Fact]
    public async Task TheJob_FinalDelivery_409ArchiveInProgress_ButTheOtherArchiveFinished_IsArchived_AndDoesNotBell()
    {
        var h = Build();
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        var lockKey = CommunicationService.ArchiveLockKeyFor(id);
        h.Idempotency.Hold(lockKey).Should().BeTrue("another archive (the on-demand route) holds the lock");
        var otherDocument = Guid.NewGuid();
        h.Idempotency.OnLockRefused = key =>
        {
            // The other archive creates its Document just after this job's lock is refused.
            if (key == lockKey)
                lock (h.Created)
                    h.Created.Add((new Entity("sprk_document")
                    {
                        ["sprk_isemailarchive"] = true,
                        ["sprk_sourcetype"] = new OptionSetValue(EmailArchiveSourceType),
                        ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", id),
                    }, otherDocument));
        };

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.Bells.Should().BeEmpty("the .eml is saved: no false \"not saved\"");
        h.EnrichArchiveIds.Should().Equal(otherDocument);
        h.ArchivedEmls.Should().ContainSingle();
    }

    [Fact]
    public async Task TheJob_FinalDelivery_409ArchiveInProgress_AndNoDocument_Bells()
    {
        var h = Build();
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        h.Idempotency.Hold(CommunicationService.ArchiveLockKeyFor(id)).Should().BeTrue();

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);

        h.Bells.Should().ContainSingle();
        h.ArchivedEmls.Should().BeEmpty();
    }

    // ── Q3: one .eml archive at a time ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Archive_WhileAnotherArchiveHoldsTheLock_TheRouteAnswers409_TheJobRetries_ThenOneDocument()
    {
        var h = Build();
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var job = h.PostSendJobs.Single();
        var handler = h.Handler();
        var lockKey = CommunicationService.ArchiveLockKeyFor(id);
        h.Idempotency.Hold(lockKey).Should().BeTrue();

        var refused = await FluentActions.Invoking(() => h.Sut.ArchiveExistingAsync(id, CancellationToken.None))
            .Should().ThrowAsync<SdapProblemException>();
        refused.Which.StatusCode.Should().Be(409);
        refused.Which.Code.Should().Be(CommunicationService.ArchiveInProgressCode);
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed, "archive_in_progress is retried, not poisoned");

        await h.Idempotency.ReleaseProcessingLockAsync(lockKey, "the other archive");
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        (await h.Sut.ArchiveExistingAsync(id, CancellationToken.None)).AlreadyArchived.Should().BeTrue();

        h.ArchivedEmls.Should().ContainSingle();
        h.Idempotency.IsLocked(lockKey).Should().BeFalse("each archive releases its lock");
    }

    [Fact]
    public async Task Archive_TheRouteAndTheJobAtOnce_WithTheLocksStoreDown_LeaveOneDocument_AndLogTheDuplicateAtError()
    {
        var h = Build();
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount; // an earlier delivery whose own lock gets no answer is retried and runs nothing
        h.Idempotency.LocksUnavailable = true; // Redis gives no answer: both archives go on without the lock

        // Both archives reach the upload; the first then creates its Document, and the second goes on only once it exists.
        var arrivals = 0;
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.UploadGate = async () =>
        {
            var n = Interlocked.Increment(ref arrivals);
            if (n == 2) both.TrySetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (n == 2) await WaitUntilAsync(() => h.ArchivedEmls.Count > 0);
        };

        var route = Task.Run(() => h.Sut.ArchiveExistingAsync(id, CancellationToken.None));
        var run = Task.Run(() => h.Handler().ProcessAsync(job, CancellationToken.None));
        await Task.WhenAll(route, run);

        var eml = h.ArchivedEmls.Should().ContainSingle().Subject;
        (await route).ArchiveDocumentId.Should().Be(eml.Id);
        (await run).Status.Should().Be(JobStatus.Completed);
        h.Log.At(LogLevel.Error).Should().ContainSingle(m => m.Contains("Duplicate .eml archive detected") && m.Contains(id.ToString()));
    }

    // ── Q4: the queue fails or is slow, so the tail runs inline ───────────────────────────────────────────────

    public static TheoryData<string> QueueFaults => new() { "throws", "hangs" };

    [Theory]
    [MemberData(nameof(QueueFaults))]
    public async Task Deferred_TheQueueFails_TheTailRunsInline_OneWarningNamesTheEmail_AndTheResponseIsUnchanged(string fault)
    {
        Func<CancellationToken, Task> submit = fault == "throws"
            ? _ => throw new ServiceBusException("queue down", ServiceBusFailureReason.ServiceCommunicationProblem)
            : ct => Task.Delay(Timeout.Infinite, ct);
        var inline = Build();
        var expected = await inline.Sut.SendAsync(AssignTaskShape(defer: false), UserContext());
        var h = Build(postSendSubmit: submit);

        var response = await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());

        var id = response.CommunicationId!.Value;
        h.PostSendJobs.Should().BeEmpty();
        h.ThreadCalls.Should().ContainSingle();
        h.EnrichCalls.Should().Be(1);
        h.ParticipantRows.Should().NotBeEmpty();
        var eml = h.ArchivedEmls.Should().ContainSingle().Subject;
        response.ArchivedDocumentId.Should().Be(eml.Id);
        response.ArchivalWarning.Should().Be(expected.ArchivalWarning).And.BeNull();
        response.Status.Should().Be(expected.Status);
        expected.ArchivedDocumentId.Should().NotBeNull();
        h.Warnings.Should().HaveCount(inline.Warnings.Count + 1);
        h.Warnings.Should().ContainSingle(w => w.Contains("could not be queued")).Which.Should().Contain(id.ToString());
    }

    [Fact]
    public async Task Deferred_TheInlineFallbackRan_ThenTheLateJobLanded_ItIsANoOp()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = Build(postSendSubmit: _ => release.Task); // slower than 2 s, then it lands anyway

        await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());
        h.EnrichCalls.Should().Be(1, "the precondition: the fallback ran the tail");
        release.SetResult();
        await WaitUntilAsync(() => h.PostSendJobs.Count == 1);
        var handler = h.Handler();

        (await handler.ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        handler.Arrived.Should().Be(0, "the fallback already emitted arrived");
        h.EnrichCalls.Should().Be(1);
        h.ArchivedEmls.Should().ContainSingle();
        h.ThreadCalls.Should().ContainSingle();
    }

    // ── Run 3 (review F1): the caller's token fires after the send, during the enqueue ────────────────────────────

    public static TheoryData<string, SendMode> CancelDuringEnqueue => new()
    {
        { "queued", SendMode.User }, { "queued", SendMode.SharedMailbox },
        { "slow queue", SendMode.User }, { "slow queue", SendMode.SharedMailbox },
    };

    [Theory]
    [MemberData(nameof(CancelDuringEnqueue))]
    public async Task Deferred_TheCallersTokenFiresDuringTheEnqueue_TheSentEmailIsNotAFailure_AndItsTailRuns(string queue, SendMode mode)
    {
        // AssignTaskNotifier sends under a 10 s linked token and falls back to a second (system-mailbox) email when SendAsync throws.
        // The token firing AFTER Graph sent must not turn the delivered email into GRAPH_SEND_FAILED.
        using var caller = new CancellationTokenSource();
        var h = Build(postSendSubmit: async submitToken =>
        {
            caller.Cancel();
            if (queue == "queued")
                await Task.Delay(50, submitToken); // the queue answers: the submit is not bound to the caller's token
            else
                await Task.Delay(Timeout.Infinite, submitToken); // the queue does not answer within the 2 s bound
        });

        var response = await h.Sut.SendAsync(
            AssignTaskShape(defer: true) with { SendMode = mode }, mode == SendMode.User ? UserContext() : null, caller.Token);

        caller.IsCancellationRequested.Should().BeTrue("the precondition: the caller's token fired during the enqueue");
        response.Status.Should().Be(CommunicationStatus.Send);
        h.SendCalls.Should().Be(1);
        var id = response.CommunicationId!.Value;
        if (queue == "queued")
        {
            h.PostSendJobs.Should().ContainSingle().Which.SubjectId.Should().Be(id.ToString());
        }
        else
        {
            h.PostSendJobs.Should().BeEmpty();
            h.EnrichCalls.Should().Be(1, "the inline fallback ran the tail");
            (await h.Idempotency.IsEventProcessedAsync(CommunicationPostSendJobHandler.KeyFor(id))).Should().BeTrue();
        }
    }

    [Theory]
    [InlineData(SendMode.User)]
    [InlineData(SendMode.SharedMailbox)]
    public async Task Deferred_TheCallersTokenFiresDuringTheSend_AndTheQueueFails_TheInlineTailRunsToCompletion_AndLeavesItsMarkers(SendMode mode)
    {
        // Run 3b (review F1): AssignTaskNotifier's 10 s token fires while Graph sends, and the queue is down. The doubles honour the
        // token (as Graph and Dataverse do): a tail run on the caller's token would archive nothing, thread nothing, emit nothing,
        // yet leave the job's markers, so no job would ever do the work.
        using var caller = new CancellationTokenSource();
        var h = Build(
            postSendSubmit: _ => throw new ServiceBusException("queue down", ServiceBusFailureReason.ServiceCommunicationProblem),
            arrived: true);
        h.OnSent = caller.Cancel;

        var response = await h.Sut.SendAsync(
            AssignTaskShape(defer: true) with { SendMode = mode }, mode == SendMode.User ? UserContext() : null, caller.Token);

        caller.IsCancellationRequested.Should().BeTrue("the precondition: the caller's token fired after Graph sent");
        response.Status.Should().Be(CommunicationStatus.Send);
        h.SendCalls.Should().Be(1);
        h.PostSendJobs.Should().BeEmpty("the precondition: nothing was queued");
        var id = response.CommunicationId!.Value;
        var eml = h.ArchivedEmls.Should().ContainSingle("the inline archive ran to completion").Subject;
        response.ArchivedDocumentId.Should().Be(eml.Id);
        response.ArchivalWarning.Should().BeNull();
        h.ThreadCalls.Should().ContainSingle();
        h.EnrichCalls.Should().Be(1);
        h.Rows[id].Contains("sprk_communicationthread").Should().BeTrue();
        h.ParticipantRows.Should().NotBeEmpty();
        h.ArrivedEmits.Should().Equal(id);

        foreach (var marker in new[]
                 {
                     CommunicationPostSendJobHandler.KeyFor(id), CommunicationPostSendJobHandler.EnrichedKeyFor(id),
                     CommunicationPostSendJobHandler.ArrivedKeyFor(id),
                 })
            (await h.Idempotency.IsEventProcessedAsync(marker)).Should().BeTrue($"{marker}: its step ran");
        h.Idempotency.IsLocked(CommunicationPostSendJobHandler.KeyFor(id)).Should().BeFalse("the fallback released the job's lock");
    }

    [Fact]
    public async Task Deferred_TheQueueFails_AndTheInlineArchiveFails_TheDoneMarkerIsNotSet_SoALateJobRetriesTheArchive()
    {
        // Run 3b: the fallback leaves the markers of the steps that completed, with the job's semantics. A failed inline archive
        // leaves no done marker, so a job whose submit landed late archives the .eml instead of finding the failure hidden.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = Build(postSendSubmit: _ => release.Task); // slower than 2 s, then it lands anyway
        h.UploadFails = true;

        var response = await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext());

        var id = response.CommunicationId!.Value;
        response.ArchivalWarning.Should().Contain("archival failed", "the inline fallback's response is today's");
        (await h.Idempotency.IsEventProcessedAsync(CommunicationPostSendJobHandler.KeyFor(id))).Should().BeFalse("the archive did not complete");
        (await h.Idempotency.IsEventProcessedAsync(CommunicationPostSendJobHandler.EnrichedKeyFor(id))).Should().BeTrue();
        (await h.Idempotency.IsEventProcessedAsync(CommunicationPostSendJobHandler.ArrivedKeyFor(id))).Should().BeTrue();

        h.UploadFails = false;
        release.SetResult();
        await WaitUntilAsync(() => h.PostSendJobs.Count == 1);
        var handler = h.Handler();
        (await handler.ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.ArchivedEmls.Should().ContainSingle("the late job archived the .eml");
        handler.Arrived.Should().Be(0, "the fallback already emitted arrived");
        h.EnrichCalls.Should().Be(1, "the fallback already enriched");
        h.ThreadCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task TheJob_AnOldPayloadWithoutTheSenderSystemUserId_Runs_AndBellsTheRowsSender()
    {
        // K4: a job queued before SenderSystemUserId existed has no such member; it deserializes (null) and the bell uses sprk_sentby.
        var h = Build();
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var sentBy = h.Rows[id].GetAttributeValue<EntityReference>("sprk_sentby").Id;
        var job = h.PostSendJobs.Single();
        var old = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(job.Payload!.RootElement.GetRawText())!;
        old.Remove(nameof(CommunicationPostSendPayload.SenderSystemUserId)).Should().BeTrue("the precondition: today's payload carries it");
        job.Payload = JsonSerializer.SerializeToDocument(old);
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        h.UploadFails = true;

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed, "the archive failed, not the payload");

        h.Bells.Should().ContainSingle().Which.Entity.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("systemuser", sentBy));
        h.ThreadCalls.Should().ContainSingle("the job ran its steps");
    }

    // ── K1: the REAL owner-based lock, with the job running while the inline fallback runs ────────────────────────

    [Fact]
    public async Task RealCache_TheLateJobRunsWhileTheInlineFallbackRuns_IsRefused_ThenANoOp_OneDocument()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = Build(postSendSubmit: _ => release.Task, realCache: true); // slower than 2 s, then it lands anyway
        var uploading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishUpload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.UploadGate = async () =>
        {
            uploading.TrySetResult();
            await finishUpload.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };

        // The fallback claims the job's lock and stops in the .eml upload.
        var send = Task.Run(() => h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext()));
        await uploading.Task.WaitAsync(TimeSpan.FromSeconds(30));
        release.SetResult();
        await WaitUntilAsync(() => h.PostSendJobs.Count == 1);
        var job = h.PostSendJobs.Single();
        var handler = h.Handler();

        var during = await handler.ProcessAsync(job, CancellationToken.None);
        finishUpload.SetResult();
        var response = await send;
        var after = await handler.ProcessAsync(job, CancellationToken.None);

        during.Status.Should().Be(JobStatus.Failed, "the fallback holds the lock (another owner)");
        during.ErrorMessage.Should().Be(CommunicationPostSendJobHandler.LockRefusedError);
        after.Status.Should().Be(JobStatus.Completed, "the fallback left the done marker and released its lock");
        var eml = h.ArchivedEmls.Should().ContainSingle().Subject;
        response.ArchivedDocumentId.Should().Be(eml.Id);
        h.EnrichCalls.Should().Be(1);
        h.ThreadCalls.Should().ContainSingle();
        handler.Arrived.Should().Be(0, "the fallback emitted arrived");
    }

    // ── #4300: the job's own lock when its store gives no answer ──────────────────────────────────────────────────

    [Fact]
    public async Task TheJob_WhoseLockCannotBeAskedFor_BeforeItsFinalDelivery_IsRetried_WithNoStepRun_ThenRunsOnce()
    {
        var h = Build(realCache: true);
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var job = h.PostSendJobs.Single();
        var handler = h.Handler();
        var calls = h.DataverseCalls;
        h.LockRedis.LoseAnswerOf = LockRedis.Take; // the take lands, its answer does not come back

        var refused = await handler.ProcessAsync(job, CancellationToken.None);

        refused.Status.Should().Be(JobStatus.Failed);
        refused.ErrorMessage.Should().Be(ProcessingLockUnavailableException.JobError);
        h.DataverseCalls.Should().Be(calls, "no step ran");
        h.ArchivedEmls.Should().BeEmpty();
        h.EnrichCalls.Should().Be(0);
        handler.Arrived.Should().Be(0);

        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed, "a redelivery within the minute finds the lock free");
        h.ArchivedEmls.Should().ContainSingle();
        h.EnrichCalls.Should().Be(1);
        handler.Arrived.Should().Be(1);
        h.LockRedis.LockOf(CommunicationPostSendJobHandler.KeyFor(id)).Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the take landed after its time-out, and the acquire could not take it back
    public async Task TheJob_WhoseLockCannotBeAskedFor_OnItsFinalDelivery_RunsOnce_AndTakesItsOwnValueBack(bool landed)
    {
        var h = Build(realCache: true);
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        var key = CommunicationPostSendJobHandler.KeyFor(id);
        var heldDuringTheWork = false;
        h.UploadGate = () =>
        {
            heldDuringTheWork = h.LockRedis.LockOf(key) is not null;
            (h.LockRedis.Down, h.LockRedis.Refuse) = (false, null); // Redis is back
            return Task.CompletedTask;
        };
        if (landed)
            (h.LockRedis.LoseAnswerOf, h.LockRedis.Refuse) = (LockRedis.Take, LockRedis.Remove);
        else
            h.LockRedis.Down = true;
        var handler = h.Handler();

        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.ArchivedEmls.Should().ContainSingle();
        h.EnrichCalls.Should().Be(1);
        handler.Arrived.Should().Be(1);
        h.HandlerLog.At(LogLevel.Warning).Should().Contain(m => m.Contains("runs without it") && m.Contains(id.ToString()));
        heldDuringTheWork.Should().Be(landed);
        h.LockRedis.LockOf(key).Should().BeNull("the run without the lock takes back its own value");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the store refuses the take, then cannot say who holds the lock
    public async Task TheJob_WhoseLockAnotherHolds_OnItsFinalDelivery_IsAFailure_AndNeverRunsBesideTheHolder(bool holderUnreadable)
    {
        var h = Build(realCache: true);
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var job = h.PostSendJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        var key = CommunicationPostSendJobHandler.KeyFor(id);
        (await h.Cache.TryAcquireProcessingLockAsync(key, "the inline fallback")).Should().BeTrue();
        h.LockRedis.Refuse = holderUnreadable ? LockRedis.Read : null;
        var handler = h.Handler();

        var outcome = await handler.ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(CommunicationPostSendJobHandler.LockRefusedError);
        h.ArchivedEmls.Should().BeEmpty();
        h.EnrichCalls.Should().Be(0);
        h.LockRedis.LockOf(key).Should().StartWith("the inline fallback|");
    }

    /// <summary>
    /// #4934: a new thread's name follows the sender's own rights on the record. The job creates this send's thread and has no caller to
    /// ask as, so the send asks and the payload carries the one record the thread may be named after (empty: none).
    /// </summary>
    [Theory]
    [InlineData(AccessRights.Read | AccessRights.AppendTo, true)]
    [InlineData(AccessRights.AppendTo, false)]
    [InlineData(null, false)]
    public async Task DeferredSend_TheJobMayNameTheThreadOnlyAfterTheRecordItsSenderMayRead(AccessRights? held, bool named)
    {
        var h = Build();
        var rights = new Sprk.Bff.Api.Tests.Api.Communication.RecordingProbe();
        if (held is { } r) rights.Grant("sprk_matters", MatterId, r); else rights.DoNotAnswer(MatterId);
        var context = UserContext();
        context.Request.Headers.Authorization = "Bearer caller-token";
        context.RequestServices = new ServiceCollection().AddSingleton<CallerRecordAccessProbe>(rights).BuildServiceProvider();

        await h.Sut.SendAsync(AssignTaskShape(defer: true), context);
        h.ThreadCalls.Should().BeEmpty("the precondition: the job creates the thread");
        await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None);

        var mayName = h.ThreadCalls.Should().ContainSingle().Subject.SenderMayNameRecord;
        mayName.Should().NotBeNull("a person sent it");
        (await mayName!("sprk_matter", MatterId, CancellationToken.None)).Should().Be(named);
        (await mayName("sprk_matter", Guid.NewGuid(), CancellationToken.None)).Should().BeFalse("the row was filed elsewhere since");
    }

    /// <summary>#4953: the question for the thread's name (the second one) has a time limit: the send answers, and the job names no record.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeferredSend_WhoseThreadNameQuestionDoesNotEnd_Succeeds_QueuesTheJob_AndNamesNoRecord(bool stopsWithItsToken)
    {
        var h = Build();
        var rights = new Sprk.Bff.Api.Tests.Api.Communication.RecordingProbe { HangsFromQuestion = 2, StopsWithItsToken = stopsWithItsToken };
        rights.Grant("sprk_matters", MatterId, AccessRights.Read | AccessRights.AppendTo);
        var context = UserContext();
        context.Request.Headers.Authorization = "Bearer caller-token";
        context.RequestServices = new ServiceCollection().AddSingleton<CallerRecordAccessProbe>(rights).BuildServiceProvider();

        var response = await h.Sut.SendAsync(AssignTaskShape(defer: true), context).WaitAsync(TimeSpan.FromSeconds(30));

        response.CommunicationId.Should().NotBeNull();
        rights.Calls.Should().HaveCount(2, "the precondition: the question for the thread's name is the one that does not end");
        await h.Handler().ProcessAsync(h.PostSendJobs.Should().ContainSingle().Subject, CancellationToken.None);
        var mayName = h.ThreadCalls.Should().ContainSingle().Subject.SenderMayNameRecord;
        mayName.Should().NotBeNull("a person sent it");
        (await mayName!("sprk_matter", MatterId, CancellationToken.None)).Should().BeFalse("no answer in time gives the neutral name");
    }

    [Fact]
    public async Task DeferredSend_ByTheServerForNoPerson_TheJobNamesTheThreadAsBefore()
    {
        var h = Build();

        await h.Sut.SendAsync(AssignTaskShape(defer: true) with { SendMode = SendMode.SharedMailbox }, null);
        await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None);

        h.ThreadCalls.Should().ContainSingle().Which.SenderMayNameRecord.Should().BeNull();
    }

    // ── bff-performance-r1 task 020: the job produces what the inline tail produces (the sends task 021 will defer) ──────────
    //
    // Each test runs one send twice: inline (the reference), and with the request doing everything but the archive (row,
    // attachment rows, thread: the shape task 021 queues), its tail then run by the job with the payload the send builds.

    private static SendCommunicationRequest WithAttachments(SendCommunicationRequest request, bool archiveToSpe) =>
        request with { AttachmentDocumentIds = SourceDocuments.Select(d => d.Id.ToString()).ToArray(), ArchiveToSpe = archiveToSpe };

    private static async Task<(Harness Inline, Harness Job, JobContract Work, Guid Oid)> InlineAndJobAsync(
        SendCommunicationRequest request, Action<Harness>? arrangeInline = null, Func<SendCommunicationRequest, SendCommunicationRequest>? payloadOf = null)
    {
        var oid = Guid.NewGuid();
        var inline = Build();
        arrangeInline?.Invoke(inline);
        await inline.Sut.SendAsync(request, UserContext(oid));

        var h = Build(archiveOptIn: false);
        var id = (await h.Sut.SendAsync(request, UserContext(oid))).CommunicationId!.Value;
        var row = h.Rows[id];
        // Review fix (#archive-pin): the documents the send attached, in its order, with the version of each it read and (issue #4044)
        // the drive item it read it from.
        var sent = request.AttachmentDocumentIds?
            .Select(d => AllDocuments.Single(x => x.Id.ToString() == d))
            .Select(doc => new CommunicationPostSendAttachment(doc.Id.ToString(), h.Files.Current(doc.ItemId), doc.ItemId))
            .ToArray();
        var job = CommunicationPostSendJobHandler.CreateJob(
            CommunicationService.PostSendPayloadFor(
                id, CommunicationService.ShouldArchiveOutgoing(request, row), payloadOf?.Invoke(request) ?? request, oid.ToString(),
                row.GetAttributeValue<EntityReference>("sprk_sentby")?.Id, sent),
            "job-corr");
        return (inline, h, job, oid);
    }

    /// <summary>The job with its payload changed (a test scripts what the send recorded).</summary>
    private static JobContract WithPayload(JobContract job, Func<CommunicationPostSendPayload, CommunicationPostSendPayload> change)
    {
        var payload = job.Payload!.Deserialize<CommunicationPostSendPayload>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        return CommunicationPostSendJobHandler.CreateJob(change(payload), job.CorrelationId!);
    }

    private static string Base64(byte[] content) => Convert.ToBase64String(content);

    private static List<Sprk.Bff.Api.Services.Dataverse.RecordRequester> Requesters(Harness h, int skip = 0) =>
        h.Ownership.Requests.Skip(skip).Select(r => r.RequestedBy).OfType<Sprk.Bff.Api.Services.Dataverse.RecordRequester>().Distinct().ToList();

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task Parity_AttachmentsWithArchiveToSpe_TheJobArchivesTheEmlWithThem_AndTheirDocuments_OwnedAsInline(SendMode mode)
    {
        var request = WithAttachments(AssignTaskShape(defer: false) with { SendMode = mode }, archiveToSpe: true);
        var (inline, h, job, oid) = await InlineAndJobAsync(request);
        var askedBeforeJob = h.Ownership.Requests.Count;
        h.ArchivedEmls.Should().BeEmpty("the precondition: the request archived nothing");

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        inline.ArchivedEmls.Should().ContainSingle();
        h.ArchivedEmls.Should().ContainSingle();
        foreach (var doc in SourceDocuments)
        {
            var embedded = Convert.ToBase64String(doc.Content);
            inline.EmlText.Should().Contain(doc.Name).And.Contain(embedded, "the reference: the inline .eml embeds the bytes sent");
            h.EmlText.Should().Contain(doc.Name).And.Contain(embedded, "the job's .eml embeds the same attachments");
        }

        var names = SourceDocuments.Select(d => d.Name).ToArray();
        inline.AttachmentDocuments.Select(d => d.Entity.GetAttributeValue<string>("sprk_filename")).Should().BeEquivalentTo(names);
        h.AttachmentDocuments.Select(d => d.Entity.GetAttributeValue<string>("sprk_filename")).Should().BeEquivalentTo(names,
            "ArchiveToSpe: each attachment is saved as its own document, as inline");
        h.AttachmentDocuments.Should().OnlyContain(d => d.Entity.GetAttributeValue<string>("sprk_graphitemid") != SourceDocuments[0].ItemId
            && d.Entity.GetAttributeValue<string>("sprk_graphitemid") != SourceDocuments[1].ItemId, "a copy names its own new file, never the source's");

        // Ownership: every row the archive creates is asked about with the requester the inline path passes (the caller's object id).
        var expected = new Sprk.Bff.Api.Services.Dataverse.RecordRequester(null, oid);
        Requesters(inline).Should().Equal(expected);
        Requesters(h, askedBeforeJob).Should().Equal(expected);
        h.Ownership.Requests.Count.Should().BeGreaterThan(askedBeforeJob);
    }

    [Fact]
    public async Task Parity_AFiledSendWithoutArchiveToSpe_TheJobArchivesTheEmlAlone_NoAttachmentDocuments()
    {
        // D-217: the send is filed to a matter, so it is archived, but ArchiveToSpe was not asked for.
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: false);
        var (inline, h, job, _) = await InlineAndJobAsync(request);
        var payload = job.Payload!.Deserialize<CommunicationPostSendPayload>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        payload.Archive.Should().BeTrue("the precondition: D-217 archives a filed send");
        payload.ArchiveAttachments.Should().BeFalse();

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        inline.ArchivedEmls.Should().ContainSingle();
        h.ArchivedEmls.Should().ContainSingle();
        inline.AttachmentDocuments.Should().BeEmpty("the reference");
        h.AttachmentDocuments.Should().BeEmpty("the D-217 auto-archive creates the .eml alone");
        h.UploadPaths.Should().ContainSingle().Which.Should().EndWith(".eml");
        foreach (var doc in SourceDocuments)
            h.EmlText.Should().Contain(doc.Name, "the .eml itself still carries what was sent, as the inline .eml does");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Parity_TheJobNeverReThreadsARowThatHasAThread_AndStampsTheSendsOwnThreadWhenTheInlineStepLeftNone(bool rowHasThread)
    {
        var explicitThread = Guid.NewGuid();
        var (_, h, job, _) = await InlineAndJobAsync(
            AssignTaskShape(defer: false), payloadOf: rowHasThread ? null : r => r with { ThreadId = explicitThread });
        var id = Guid.Parse(job.SubjectId!);
        var threadBefore = h.Rows[id].GetAttributeValue<EntityReference>("sprk_communicationthread");
        threadBefore.Should().NotBeNull("the precondition: the request threaded the row (the step stays inline)");
        if (!rowHasThread)
            h.Rows[id].Attributes.Remove("sprk_communicationthread"); // the inline stamp did not land

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.ThreadCalls.Should().ContainSingle("only the request's own step: the job never finds or creates a second thread");
        var explicitLines = h.Log.Lines.Where(l => l.Message.Contains("xplicit thread", StringComparison.Ordinal)).ToList();
        if (rowHasThread)
        {
            h.Rows[id].GetAttributeValue<EntityReference>("sprk_communicationthread").Should().Be(threadBefore);
            explicitLines.Should().BeEmpty();
        }
        else
        {
            explicitLines.Should().ContainSingle("the job stamps the thread the send named, as the inline step does")
                .Which.Message.Should().Contain(explicitThread.ToString());
        }
    }

    [Fact]
    public async Task Parity_UserMode_TheArchiveFailsForGood_TheSenderIsTold_TheBellGoesToTheirSystemUser()
    {
        // Inline, the caller (who is the sender) reads the archival warning; deferred, the job's one bell goes to the same person.
        var request = WithAttachments(AssignTaskShape(defer: false) with { SendMode = SendMode.User }, archiveToSpe: true);
        var (inline, h, job, _) = await InlineAndJobAsync(request, arrangeInline: i => i.UploadFails = true);
        var id = Guid.Parse(job.SubjectId!);
        h.Rows[id].GetAttributeValue<EntityReference>("sprk_sentby").Id.Should().Be(h.SenderSystemUserId,
            "the precondition: the row names the caller's systemuser as its sender");
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        h.UploadFails = true;

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);

        inline.AttachmentDocuments.Should().BeEmpty("the reference: no attachment documents without the .eml");
        h.AttachmentDocuments.Should().BeEmpty();
        h.Bells.Should().ContainSingle().Which.Entity.GetAttributeValue<EntityReference>("ownerid")
            .Should().Be(new EntityReference("systemuser", h.SenderSystemUserId));
    }

    [Fact]
    public async Task Parity_Redelivery_WithAttachments_CreatesNoSecondArchive_NoSecondAttachmentDocument_AndNoBell()
    {
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        var handler = h.Handler();

        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        h.Idempotency.Forget(); // the cache lost every entry (its read fails open): only the durable guards remain
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.ArchivedEmls.Should().ContainSingle();
        h.AttachmentDocuments.Should().HaveCount(SourceDocuments.Length);
        h.UploadPaths.Should().HaveCount(1 + SourceDocuments.Length, "one .eml and one copy per attachment, once");
        h.Bells.Should().BeEmpty();
    }

    // ── Task 020 review fixes: the job archives exactly the attachments that were sent (owner decision #archive-pin) ───────────

    [Fact]
    public async Task Pin_TheFileChangedAfterTheSend_TheJobArchivesTheVersionThatWasSent()
    {
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        var brief = SourceDocuments[0];
        var edited = Encoding.UTF8.GetBytes("BRIEF-EDITED-AFTER-THE-SEND");
        h.Files.Edit(brief.ItemId, edited); // saved between the send and the job

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.EmlText.Should().Contain(Base64(brief.Content), "the .eml is the record of what the recipient received")
            .And.NotContain(Base64(edited));
        var copy = h.UploadPaths.FindIndex(p => p.EndsWith("_" + brief.Name, StringComparison.Ordinal));
        copy.Should().BeGreaterThanOrEqualTo(0, "ArchiveToSpe: the attachment is saved as its own document");
        h.UploadedBytes[copy].Should().Equal(brief.Content, "the copy is the version sent, too");
        h.Bells.Should().BeEmpty();
    }

    [Theory]
    [InlineData("the version left the file's history")]
    [InlineData("the send recorded no version")]
    public async Task Pin_TheSentVersionCannotBeRead_TheSenderGetsTheBell_AndNothingIsArchived(string why)
    {
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        var brief = SourceDocuments[0];
        if (why.StartsWith("the version", StringComparison.Ordinal))
        {
            h.Files.Edit(brief.ItemId, Encoding.UTF8.GetBytes("BRIEF-EDITED-AFTER-THE-SEND"));
            h.Files.DropVersion(brief.ItemId, "1.0");
        }
        else
        {
            job = WithPayload(job, p => p with
            {
                SentAttachments = p.SentAttachments!.Select(a => a.DocumentId == brief.Id.ToString() ? a with { VersionId = null } : a).ToArray(),
            });
        }

        var outcome = await h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned, "no retry brings the version sent back");
        h.ArchivedEmls.Should().BeEmpty("different bytes are never archived");
        h.AttachmentDocuments.Should().BeEmpty();
        h.UploadPaths.Should().BeEmpty();
        h.Bells.Should().ContainSingle().Which.Entity.GetAttributeValue<EntityReference>("ownerid")
            .Should().Be(new EntityReference("systemuser", h.SenderSystemUserId));
    }

    [Fact]
    public async Task Pin_TheAttachmentRowsDoNotDecide_AMissingOrExtraRowLeavesTheEmlAsSent_InSendOrder()
    {
        // Sent in the order exhibit, brief. Then one attachment row goes missing and a row naming a document the send did not attach
        // appears: the .eml still holds exactly what was sent, in the order it was sent.
        var (exhibit, brief) = (SourceDocuments[1], SourceDocuments[0]);
        var request = AssignTaskShape(defer: false) with { AttachmentDocumentIds = [exhibit.Id.ToString(), brief.Id.ToString()] };
        var (_, h, job, _) = await InlineAndJobAsync(request);
        var id = Guid.Parse(job.SubjectId!);
        lock (h.Created)
        {
            h.Created.RemoveAll(c => c.Entity.LogicalName == "sprk_communicationattachment"
                && c.Entity.GetAttributeValue<EntityReference>("sprk_document")?.Id == brief.Id).Should().Be(1, "the precondition");
            h.Created.Add((new Entity("sprk_communicationattachment")
            {
                ["sprk_communication"] = new EntityReference("sprk_communication", id),
                ["sprk_document"] = new EntityReference("sprk_document", ExtraDocument.Id),
            }, Guid.NewGuid()));
        }

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        var eml = h.EmlText;
        eml.Should().Contain(Base64(exhibit.Content)).And.Contain(Base64(brief.Content)).And.NotContain(Base64(ExtraDocument.Content));
        eml.IndexOf(Base64(exhibit.Content), StringComparison.Ordinal)
            .Should().BeLessThan(eml.IndexOf(Base64(brief.Content), StringComparison.Ordinal), "the send's order");
    }

    [Fact]
    public async Task Copies_TheHostStopsDuringTheCopies_TheyStillComplete_AndTheRedeliveryMakesNoSecond()
    {
        // Review F4: once the .eml exists the copies run on CancellationToken.None, as inline. Before, the job's token reached the
        // copy uploads, a per-attachment catch swallowed the cancellation, and the redelivery found the .eml and made no copies.
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        using var host = new CancellationTokenSource();
        var uploads = 0;
        h.UploadGate = () =>
        {
            if (Interlocked.Increment(ref uploads) == 2) host.Cancel(); // the host stops during the first copy
            return Task.CompletedTask;
        };
        var handler = h.Handler();

        try
        {
            await handler.ProcessAsync(job, host.Token);
        }
        catch (OperationCanceledException)
        {
            // the host stopped: the message is abandoned and redelivered
        }

        h.UploadGate = null;
        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.ArchivedEmls.Should().ContainSingle();
        h.AttachmentDocuments.Select(d => d.Entity.GetAttributeValue<string>("sprk_filename"))
            .Should().BeEquivalentTo(SourceDocuments.Select(d => d.Name), "each attachment copied once");
        h.UploadPaths.Should().HaveCount(1 + SourceDocuments.Length);
    }

    [Fact]
    public async Task Copies_ARunStoppedAfterTheFirstCopy_TheRedeliveryMakesOnlyTheMissingOne()
    {
        // The run ended after the .eml and the first copy (the second copy's upload never happened, and the run's markers were
        // lost). The redelivery finds the .eml archived and makes the one copy still missing — no second copy of the first.
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        var uploads = 0;
        h.UploadGate = () => Interlocked.Increment(ref uploads) == 3
            ? throw new HttpRequestException("the process stopped")
            : Task.CompletedTask;
        var handler = h.Handler();
        await handler.ProcessAsync(job, CancellationToken.None);
        h.AttachmentDocuments.Should().ContainSingle("the precondition: one copy was made");
        h.UploadGate = null;
        h.Idempotency.Forget();

        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.ArchivedEmls.Should().ContainSingle();
        h.AttachmentDocuments.Select(d => d.Entity.GetAttributeValue<string>("sprk_filename"))
            .Should().BeEquivalentTo(SourceDocuments.Select(d => d.Name), "the missing copy is made; the first is not made again");
        h.UploadPaths.Should().HaveCount(1 + SourceDocuments.Length).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Copies_TheRedelivery_ReadsTheSourcesAccessPermissionThen_AndLeavesTheFirstCopyAlone()
    {
        // Task 172: the first run copies the first attachment; its second copy fails. The second source is Restricted before the
        // redelivery makes the missing copy, which takes that over.
        var request = WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true);
        var (_, h, job, _) = await InlineAndJobAsync(request);
        const int limited = 100000001, restricted = 100000002;
        SetAccessPermission(h, SourceDocuments[0].Id, limited);
        SetAccessPermission(h, SourceDocuments[1].Id, limited);
        var uploads = 0;
        h.UploadGate = () => Interlocked.Increment(ref uploads) == 3
            ? throw new HttpRequestException("the process stopped")
            : Task.CompletedTask;
        var handler = h.Handler();
        await handler.ProcessAsync(job, CancellationToken.None);
        h.AttachmentDocuments.Should().ContainSingle("the precondition: one copy was made");
        h.UploadGate = null;
        h.Idempotency.Forget();
        SetAccessPermission(h, SourceDocuments[1].Id, restricted);

        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        var levels = h.AttachmentDocuments.ToDictionary(
            d => d.Entity.GetAttributeValue<string>("sprk_filename"),
            d => d.Entity.GetAttributeValue<OptionSetValue>("sprk_accesspermission")?.Value);
        levels.Should().BeEquivalentTo(new Dictionary<string, int?>
        {
            [SourceDocuments[0].Name] = limited,
            [SourceDocuments[1].Name] = restricted,
        });
    }

    private static void SetAccessPermission(Harness h, Guid documentId, int level) =>
        h.Rows[documentId] = new Entity("sprk_document", documentId) { ["sprk_accesspermission"] = new OptionSetValue(level) };

    [Fact]
    public async Task Copies_TwoAttachmentsShareAName_TheFirstFailedAndTheSecondWasMade_TheRedeliveryMakesTheFirst_AndNoSecondOfTheSecond()
    {
        // PR #3999 review fix: two sent attachments are both brief.pdf. The first run's copy of the FIRST fails (the loop goes on)
        // and the SECOND is made as "brief (2).pdf". The redelivery must recognise that copy as the second's, make the first's, and
        // not copy the second again. Before, it counted one existing "brief.pdf" copy, took it as the first's, and tried the second.
        var brief = SourceDocuments[0];
        var request = AssignTaskShape(defer: false) with
        {
            AttachmentDocumentIds = [brief.Id.ToString(), SameNameDocument.Id.ToString()],
            ArchiveToSpe = true,
        };
        var (_, h, job, _) = await InlineAndJobAsync(request);
        var uploads = 0;
        h.UploadGate = () => Interlocked.Increment(ref uploads) == 2 // 1: the .eml; 2: the first copy
            ? throw new HttpRequestException("the copy failed")
            : Task.CompletedTask;
        var handler = h.Handler();
        await handler.ProcessAsync(job, CancellationToken.None);
        h.AttachmentDocuments.Should().ContainSingle("the precondition: only the second copy was made")
            .Which.Entity.GetAttributeValue<string>("sprk_documentname").Should().Be("brief (2).pdf");
        h.UploadGate = null;
        h.Idempotency.Forget();

        (await handler.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.ArchivedEmls.Should().ContainSingle();
        h.AttachmentDocuments.Select(d => d.Entity.GetAttributeValue<string>("sprk_documentname"))
            .Should().BeEquivalentTo(["brief.pdf", "brief (2).pdf"], "each attachment has its one copy, by the name its place decides");
        var copies = h.UploadPaths.Select((path, n) => (path, bytes: h.UploadedBytes[n])).Where(u => !u.path.EndsWith(".eml", StringComparison.Ordinal)).ToList();
        copies.Should().HaveCount(2, "the first's copy is made now; the second's is not made again");
        copies.Single(u => u.path.EndsWith("_brief.pdf", StringComparison.Ordinal)).bytes.Should().Equal(brief.Content);
        copies.Single(u => u.path.EndsWith("_brief (2).pdf", StringComparison.Ordinal)).bytes.Should().Equal(SameNameDocument.Content);
    }

    [Fact]
    public async Task TheJob_AnOldFormatPayload_WithoutTheTask020Members_RunsAsBefore()
    {
        // K3: a job queued before task 020 carries none of ArchiveAttachments, ThreadId, SentAttachments. It reads, and runs as the
        // deferred senders' jobs always ran: thread found or created, the .eml alone, enrichment, no attachment documents.
        var h = Build();
        var id = (await h.Sut.SendAsync(AssignTaskShape(defer: true), UserContext())).CommunicationId!.Value;
        var job = h.PostSendJobs.Single();
        job.Payload = JsonDocument.Parse(
            $$"""{"CommunicationId":"{{id}}","RequestedByObjectId":"{{Guid.NewGuid()}}","Archive":true,"Enrich":true,"CreateThreadPrivate":false,"SenderSystemUserId":null}""");

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.ThreadCalls.Should().ContainSingle("the job found or created the thread");
        h.ArchivedEmls.Should().ContainSingle();
        h.UploadPaths.Should().ContainSingle().Which.Should().EndWith(".eml");
        h.AttachmentDocuments.Should().BeEmpty();
        h.EnrichCalls.Should().Be(1);
        h.Bells.Should().BeEmpty();
    }

    // ── bff-performance-r1 task 021 (FR-01): an interactive send (POST /api/communications/send) queues its tail ─────────────────
    //
    // The route sets DeferPostSend and ResolveThreadInline on every email. The request sends, records, threads and creates the
    // attachment rows; then it queues the job (or, when the queue does not answer, runs the tail inline once).

    /// <summary>An email as <c>POST /api/communications/send</c> hands it to the service (task 021).</summary>
    private static SendCommunicationRequest Interactive(SendCommunicationRequest request) =>
        request with { DeferPostSend = true, ResolveThreadInline = true };

    private static CommunicationPostSendPayload PayloadOf(JobContract job) =>
        job.Payload!.Deserialize<CommunicationPostSendPayload>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task Interactive_ReturnsWithItsThread_BeforeTheArchiveAndEnrichment_WhichTheJobRuns(SendMode mode)
    {
        var h = Build();

        var response = await h.Sut.SendAsync(Interactive(AssignTaskShape(defer: false) with { SendMode = mode }), UserContext());

        var id = response.CommunicationId!.Value;
        h.ThreadCalls.Should().ContainSingle("the thread step runs in the request");
        h.Rows[id].GetAttributeValue<EntityReference>("sprk_communicationthread").Should().NotBeNull(
            "a message with no thread is not on its record's timeline");
        h.ArchivedEmls.Should().BeEmpty("the archive is queued");
        h.EnrichCalls.Should().Be(0, "enrichment is queued");
        h.ParticipantRows.Should().BeEmpty("the participant index is queued");
        response.ArchivedDocumentId.Should().BeNull("nothing is archived before the job runs");
        response.ArchivalWarning.Should().BeNull();
        var job = h.PostSendJobs.Should().ContainSingle().Subject;

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.ThreadCalls.Should().ContainSingle("the job finds the row threaded: no second thread");
        h.ArchivedEmls.Should().ContainSingle();
        h.EnrichCalls.Should().Be(1);
        h.ParticipantRows.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Interactive_WithAttachments_IsQueuedAfterTheirRows_CarryingTheVersionsItSent_AndTheJobsEmlHoldsThem()
    {
        // Sent in the order exhibit, brief. The brief is edited after the send: the .eml still holds what the recipient received.
        var (exhibit, brief) = (SourceDocuments[1], SourceDocuments[0]);
        Harness h = null!;
        var rowsWhenQueued = -1;
        h = Build(postSendSubmit: _ =>
        {
            rowsWhenQueued = h.AttachmentRows.Count;
            return Task.CompletedTask;
        });
        var request = Interactive(AssignTaskShape(defer: false) with
        {
            AttachmentDocumentIds = [exhibit.Id.ToString(), brief.Id.ToString()],
            ArchiveToSpe = true,
        });

        var response = await h.Sut.SendAsync(request, UserContext());

        rowsWhenQueued.Should().Be(2, "the job is queued after the attachment rows exist");
        response.AttachmentRecordWarning.Should().BeNull();
        h.ArchivedEmls.Should().BeEmpty("the precondition: the archive is queued");
        var job = h.PostSendJobs.Should().ContainSingle().Subject;
        PayloadOf(job).SentAttachments.Should().Equal(
            [
                new CommunicationPostSendAttachment(exhibit.Id.ToString(), "1.0", exhibit.ItemId),
                new CommunicationPostSendAttachment(brief.Id.ToString(), "1.0", brief.ItemId),
            ],
            "the payload carries the documents in send order, each with the version the send read and the item it read it from (#4044)");
        var edited = Encoding.UTF8.GetBytes("BRIEF-EDITED-AFTER-THE-SEND");
        h.Files.Edit(brief.ItemId, edited);

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        var eml = h.EmlText;
        eml.Should().Contain(Base64(exhibit.Content)).And.Contain(Base64(brief.Content)).And.NotContain(Base64(edited));
        eml.IndexOf(Base64(exhibit.Content), StringComparison.Ordinal)
            .Should().BeLessThan(eml.IndexOf(Base64(brief.Content), StringComparison.Ordinal), "the send's order");
        h.AttachmentDocuments.Should().HaveCount(2, "ArchiveToSpe: each attachment is saved as its own document");
        h.Bells.Should().BeEmpty();
    }

    [Fact]
    public async Task Interactive_IntoAnExistingThread_IsQueued_AndTheRowHasThatThreadOnReturn()
    {
        var h = Build();
        var thread = Guid.NewGuid();

        var response = await h.Sut.SendAsync(Interactive(AssignTaskShape(defer: false) with { ThreadId = thread }), UserContext());

        var id = response.CommunicationId!.Value;
        var job = h.PostSendJobs.Should().ContainSingle("a send into a thread is deferred too").Subject;
        h.Rows[id].GetAttributeValue<EntityReference>("sprk_communicationthread")?.Id.Should().Be(thread, "the thread is stamped in the request");
        h.ThreadCalls.Should().BeEmpty("a named thread is stamped, never found or created");

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.Rows[id].GetAttributeValue<EntityReference>("sprk_communicationthread")!.Id.Should().Be(thread, "the job keeps the thread");
        h.ThreadCalls.Should().BeEmpty();
        h.Log.Lines.Count(l => l.Message.Contains("Stamped explicit thread target", StringComparison.Ordinal)).Should().Be(1,
            "the thread is stamped once, in the request");
        h.ArchivedEmls.Should().ContainSingle();
    }

    [Fact]
    public async Task Interactive_TheQueueFails_TheTailRunsInlineOnce_AndTheResponseIsFilledAsToday()
    {
        var h = Build(
            postSendSubmit: _ => throw new ServiceBusException("queue down", ServiceBusFailureReason.ServiceCommunicationProblem),
            arrived: true);
        var request = Interactive(AssignTaskShape(defer: false) with
        {
            AttachmentDocumentIds = SourceDocuments.Select(d => d.Id.ToString()).ToArray(),
            ArchiveToSpe = true,
        });

        var response = await h.Sut.SendAsync(request, UserContext());

        var id = response.CommunicationId!.Value;
        h.PostSendJobs.Should().BeEmpty("the precondition: nothing was queued");
        var eml = h.ArchivedEmls.Should().ContainSingle("the inline fallback archived the .eml once").Subject;
        response.ArchivedDocumentId.Should().Be(eml.Id);
        response.ArchivalWarning.Should().BeNull();
        h.ThreadCalls.Should().ContainSingle("the thread step ran once, before the enqueue; the fallback does not run it again");
        h.EnrichCalls.Should().Be(1);
        // Review fix (task 021): exact counts, so a stage run twice fails here — From (the sender) and To (one recipient), once each.
        h.ParticipantRows.Should().HaveCount(2, "the participant index ran once: one From row and one To row");
        h.ArrivedEmits.Should().Equal([id], "communication-arrived is emitted exactly once");
        h.AttachmentRows.Should().HaveCount(SourceDocuments.Length, "each attachment row created once");
        h.AttachmentDocuments.Should().HaveCount(SourceDocuments.Length, "each attachment document created once");
        foreach (var doc in SourceDocuments)
            h.EmlText.Should().Contain(Base64(doc.Content));
    }

    [Fact]
    public void Interactive_ARequestBodyCannotSetTheDeferralFlags()
    {
        var read = JsonSerializer.Deserialize<SendCommunicationRequest>(
            """{"to":["a@example.com"],"subject":"s","body":"b","deferPostSend":true,"resolveThreadInline":true,"DeferPostSend":true,"ResolveThreadInline":true}""",
            JsonSerializerOptions.Web)!;

        read.DeferPostSend.Should().BeFalse("server code sets it; a request body never can");
        read.ResolveThreadInline.Should().BeFalse();
    }

    // ── Task 021 review fixes (#d021) ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Interactive_AnAttachmentWhoseVersionCannotBeRead_IsNotQueued_TheEmlIsArchivedInlineWithIt_AndNoBell()
    {
        // The job could only fail this archive ("attachment version unavailable") and bell; the request holds the exact bytes sent.
        var h = Build(arrived: true);
        var brief = SourceDocuments[0];
        h.Files.UnreadableVersionOf = brief.ItemId;
        var request = Interactive(WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true));

        var response = await h.Sut.SendAsync(request, UserContext());

        var id = response.CommunicationId!.Value;
        h.PostSendJobs.Should().BeEmpty("an archive the job could not do is not queued");
        var eml = h.ArchivedEmls.Should().ContainSingle("the .eml is archived inline, from the bytes sent").Subject;
        response.ArchivedDocumentId.Should().Be(eml.Id, "the response is filled as an inline send's");
        response.ArchivalWarning.Should().BeNull();
        foreach (var doc in SourceDocuments)
            h.EmlText.Should().Contain(Base64(doc.Content), $"{doc.Name} was sent, so the .eml holds it");
        h.AttachmentRows.Should().HaveCount(SourceDocuments.Length);
        h.AttachmentDocuments.Should().HaveCount(SourceDocuments.Length, "ArchiveToSpe: each attachment is saved as its own document");
        h.ThreadCalls.Should().ContainSingle();
        h.EnrichCalls.Should().Be(1);
        h.ParticipantRows.Should().HaveCount(2);
        h.ArrivedEmits.Should().Equal(id);
        h.Bells.Should().BeEmpty("nothing failed");
    }

    [Fact]
    public async Task Interactive_TheLateJobFinishedBeforeTheFallbackTookItsLock_TheFallbackDoesNotRunTheTailAgain()
    {
        // The submit reached the queue and the job ran to completion (its markers set, its lock released), but the request saw
        // the submit fail. The fallback takes the free lock, finds the job's done marker, and leaves the work as the job left it.
        Harness h = null!;
        h = Build(
            postSendSubmit: async _ =>
            {
                var sent = h.Communications.Single().Id;
                foreach (var marker in new[]
                         {
                             CommunicationPostSendJobHandler.KeyFor(sent), CommunicationPostSendJobHandler.EnrichedKeyFor(sent),
                             CommunicationPostSendJobHandler.ArrivedKeyFor(sent),
                         })
                    await h.Idempotency.MarkEventAsProcessedAsync(marker);
                throw new ServiceBusException("the answer was lost", ServiceBusFailureReason.ServiceCommunicationProblem);
            },
            arrived: true);

        var response = await h.Sut.SendAsync(Interactive(AssignTaskShape(defer: false)), UserContext());

        var id = response.CommunicationId!.Value;
        h.PostSendJobs.Should().BeEmpty("the precondition: the request saw the submit fail");
        h.ArchivedEmls.Should().BeEmpty("the job archived it; the fallback does not archive a second time");
        h.EnrichCalls.Should().Be(0);
        h.ParticipantRows.Should().BeEmpty();
        h.ArrivedEmits.Should().BeEmpty();
        h.ThreadCalls.Should().ContainSingle("the thread step ran in the request, before the enqueue");
        response.ArchivedDocumentId.Should().BeNull("the job's archive is not this request's to report");
        response.ArchivalWarning.Should().BeNull();
        h.Idempotency.IsLocked(CommunicationPostSendJobHandler.KeyFor(id)).Should().BeFalse("the fallback released the lock it took");
    }

    [Fact]
    public async Task Interactive_TheSendersArchiveIsSwitchedOff_IsQueued_AndTheResponseStillSaysArchivalSkipped()
    {
        // Owner decision #d021 (FR-01 exception): with the account's archive opt-in off, nothing will be archived, so the response
        // keeps saying so on a queued send; null keeps meaning "queued, archive pending".
        var h = Build(archiveOptIn: false);

        var response = await h.Sut.SendAsync(Interactive(AssignTaskShape(defer: false)), UserContext());

        var job = h.PostSendJobs.Should().ContainSingle("the rest of the tail is queued").Subject;
        PayloadOf(job).Archive.Should().BeFalse("no archive is queued");
        response.ArchivedDocumentId.Should().BeNull();
        response.ArchivalWarning.Should().Be("Archival skipped: ArchiveOutgoingOptIn is disabled for this sender account.");
        h.ArchivedEmls.Should().BeEmpty();
    }

    // ── bff-performance-r1 task 010 (FR-06): one owner-configuration cache per send request and one per job run ──────────────────────
    //
    // The route hands an email send RecordOwnerLookupCache.ForRequest(httpContext) (SendCommunicationRequest.OwnerConfigurationReads);
    // the job builds RecordOwnerLookupCache.ForJobRun() for its run. Every owner question of the request carries the request's, every
    // owner question of the run carries the run's. The counts replay each question's cache with a counting read of a business unit's
    // default owner team (R4), exactly as the resolver reads it: one read per distinct cache, one per question without one.

    /// <summary>The R4 reads <paramref name="questions"/> issue through their caches (a question without one reads every time).</summary>
    private static async Task<int> DefaultTeamReadsOf(IEnumerable<Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext> questions)
    {
        var reads = 0;
        var unit = Guid.Parse("d1d1d1d1-0010-4010-8010-000000000010");
        Task<Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution> Read()
        {
            reads++;
            return Task.FromResult(Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId));
        }

        foreach (var question in questions)
        {
            if (question.LookupCache is { } cache)
                await cache.DefaultOwnerTeamAsync(unit, Read);
            else
                await Read();
        }

        return reads;
    }

    private static (SendCommunicationRequest Request, Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache Reads) AsTheRouteSendsIt(
        SendCommunicationRequest request)
    {
        var reads = Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache.ForRequest(new DefaultHttpContext())!;
        return (Interactive(request) with { OwnerConfigurationReads = reads }, reads);
    }

    [Fact]
    public async Task Task010_OneSend_AsksItsOwnerConfigurationOnceInTheRequest_AndOnceInTheJobRun()
    {
        var h = Build();
        var (request, requestReads) = AsTheRouteSendsIt(AssignTaskShape(defer: false) with
        {
            AttachmentDocumentIds = SourceDocuments.Select(d => d.Id.ToString()).ToArray(),
            ArchiveToSpe = true,
        });

        await h.Sut.SendAsync(request, UserContext());

        var inline = h.Ownership.Requests.ToList();
        inline.Should().HaveCountGreaterThan(1, "the precondition: the communication row and each attachment row ask an owner");
        inline.Should().OnlyContain(q => ReferenceEquals(q.LookupCache, requestReads), "every owner question of the request carries its cache");
        h.ThreadCalls.Should().ContainSingle().Which.OwnerLookups.Should().BeSameAs(requestReads, "the thread create asks with it too");
        (await DefaultTeamReadsOf(inline)).Should().Be(1, $"one read in the request, not one per question ({inline.Count} questions)");

        (await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        var run = h.Ownership.Requests.Skip(inline.Count).Concat(h.ParticipantOwnership.Requests).ToList();
        run.Should().HaveCountGreaterThan(1, "the precondition: the .eml, the attachment documents and the participant rows ask an owner");
        var runReads = run[0].LookupCache;
        runReads.Should().NotBeNull().And.NotBeSameAs(requestReads, "the run has its own cache; nothing is kept from the request");
        runReads!.RequestScoped.Should().BeTrue("a run keeps found answers only, as a request does");
        run.Should().OnlyContain(q => ReferenceEquals(q.LookupCache, runReads), "every owner question of the run carries the run's cache");
        h.Enrichment.Invocations.Should().ContainSingle(i => i.Method.Name == nameof(ICommunicationEnrichmentService.EnrichAsync))
            .Which.Arguments[4].Should().BeSameAs(runReads, "the enrichment's review rows ask with it too");
        (await DefaultTeamReadsOf(run)).Should().Be(1, $"at most one read in the job run ({run.Count} questions)");
        _output.WriteLine($"owner questions: request {inline.Count} (+1 thread create), job run {run.Count}; "
            + $"R4 reads without the caches: {await DefaultTeamReadsOf(inline.Select(q => q with { LookupCache = null }))} + "
            + $"{await DefaultTeamReadsOf(run.Select(q => q with { LookupCache = null }))}; with them: 1 + 1");
        h.AttachmentDocuments.Should().HaveCount(SourceDocuments.Length, "the precondition: the archive ran");
    }

    // Review F2: "the owners are the same with and without the caches" is proven through the REAL resolver in
    // RecordOwnerLookupCacheTests.Task010_ThroughTheResolver_TheCachedOwnerIsTheUncachedOwner_…; this harness's resolver double
    // ignores the cache, so a comparison here could not fail.

    /// <summary>Task 010 follow-up: a send whose tail runs in the request (the queue failed, or an attachment's version could not be
    /// read) asks every owner question with the request's cache: the communication and attachment rows, the attachment documents,
    /// the enrichment's review rows and the participant rows.</summary>
    [Theory]
    [InlineData("the queue fails")]
    [InlineData("an attachment version cannot be read")]
    public async Task Task010_AnInlineTail_AsksEveryOwnerQuestionWithTheRequestsCache(string why)
    {
        var h = why == "the queue fails"
            ? Build(postSendSubmit: _ => throw new ServiceBusException("queue down", ServiceBusFailureReason.ServiceCommunicationProblem))
            : Build();
        if (why != "the queue fails")
            h.Files.UnreadableVersionOf = SourceDocuments[0].ItemId;
        var (request, requestReads) = AsTheRouteSendsIt(WithAttachments(AssignTaskShape(defer: false), archiveToSpe: true));

        await h.Sut.SendAsync(request, UserContext());

        h.PostSendJobs.Should().BeEmpty("the precondition: the tail ran in the request");
        h.AttachmentDocuments.Should().HaveCount(SourceDocuments.Length, "the precondition: the attachment documents were archived inline");
        h.ParticipantRows.Should().NotBeEmpty("the precondition: the participant index ran inline");
        var questions = h.Ownership.Requests.Concat(h.ParticipantOwnership.Requests).ToList();
        questions.Should().OnlyContain(q => ReferenceEquals(q.LookupCache, requestReads),
            "every owner question of the inline tail carries the request's cache");
        var enrich = h.Enrichment.Invocations.Should().ContainSingle(i => i.Method.Name == nameof(ICommunicationEnrichmentService.EnrichAsync))
            .Subject;
        enrich.Arguments.Should().HaveCount(6, "the overload that carries the owner lookups");
        enrich.Arguments[4].Should().BeSameAs(requestReads, "the enrichment's review rows ask with it too");
        (await DefaultTeamReadsOf(questions)).Should().Be(1, $"one read in the request, not one per question ({questions.Count} questions)");
    }

    [Fact]
    public async Task Task010_TwoJobRuns_ShareNoCache()
    {
        var h = Build();
        await h.Sut.SendAsync(AsTheRouteSendsIt(AssignTaskShape(defer: false)).Request, UserContext());
        await h.Sut.SendAsync(AsTheRouteSendsIt(AssignTaskShape(defer: false) with { Subject = "Second" }).Request, UserContext());
        var asked = h.ParticipantOwnership.Requests.Count;

        foreach (var job in h.PostSendJobs)
            (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        var caches = h.ParticipantOwnership.Requests.Skip(asked).Select(q => q.LookupCache).Distinct().ToList();
        caches.Should().HaveCount(2, "each run builds its own and drops it at the end").And.NotContainNulls();
    }

    /// <summary>#4448: enrichment reads BodyText only, so a sent HTML email reaches it as text, from the job and from the inline tail.</summary>
    [Theory]
    [InlineData(BodyFormat.HTML, true)]
    [InlineData(BodyFormat.HTML, false)]
    [InlineData(BodyFormat.PlainText, true)]
    [InlineData(BodyFormat.PlainText, false)]
    public async Task SentEmail_EnrichmentGetsTheBodyAsText(BodyFormat format, bool fromTheJob)
    {
        var h = fromTheJob
            ? Build()
            : Build(postSendSubmit: _ => throw new ServiceBusException("queue down", ServiceBusFailureReason.ServiceCommunicationProblem));
        var isHtml = format == BodyFormat.HTML;
        var body = isHtml ? "<p>Please&nbsp;<b>send</b> the report.</p>" : "Costs < 5 & rising <soon>.";

        await h.Sut.SendAsync(AssignTaskShape(defer: true) with { Body = body, BodyFormat = format }, UserContext());
        if (fromTheJob)
            (await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        else
            h.PostSendJobs.Should().BeEmpty("the precondition: the tail ran in the request");

        var run = Enrichments(h).Should().ContainSingle().Subject;
        run.Direction.Should().Be(CommunicationDirection.Outgoing);
        run.Message.BodyText.Should().StartWith(isHtml ? "Please send the report." : body);
        if (isHtml)
            run.Message.BodyHtml.Should().StartWith(body);
        else
            run.Message.BodyHtml.Should().BeNull();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met in 10 s");
            await Task.Delay(10);
        }
    }

    // ── harness ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static SendCommunicationRequest AssignTaskShape(bool defer) => new()
    {
        To = ["recipient@example.com"],
        Subject = "Status update",
        Body = "<p>Hello.</p>",
        BodyFormat = BodyFormat.HTML,
        CommunicationType = CommunicationType.Email,
        SendMode = SendMode.User,
        CorrelationId = "assign-task-corr",
        IsInternalOnly = true,
        Associations = [new CommunicationAssociation { EntityType = "sprk_matter", EntityId = MatterId }],
        DeferPostSend = defer,
    };

    private static HttpContext UserContext(Guid? oid = null) => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("preferred_username", UserMailbox),
            new Claim("oid", (oid ?? Guid.NewGuid()).ToString()),
        }, "Test")),
    };

    private sealed class Harness
    {
        public required CommunicationService Sut { get; init; }
        public required Mock<IGenericEntityService> Entities { get; init; }
        public required Mock<ICommunicationEnrichmentService> Enrichment { get; init; }
        public required List<(Entity Entity, Guid Id)> Created { get; init; }
        public required Dictionary<Guid, Entity> Rows { get; init; }
        public required List<string> UploadPaths { get; init; }
        public required List<byte[]> UploadedBytes { get; init; }
        public required List<JobContract> Jobs { get; init; }
        public required List<ThreadResolutionRequest> ThreadCalls { get; init; }
        public required InMemoryIdempotency Idempotency { get; init; }

        /// <summary>The cache the send path and the job use: <see cref="Idempotency"/>, or the REAL <see cref="IdempotencyService"/>.</summary>
        public required IIdempotencyService Cache { get; init; }

        /// <summary>The Redis that holds the REAL service's locks (<c>realCache</c>).</summary>
        public required LockRedis LockRedis { get; init; }
        public required Func<int> SendCount { get; init; }

        /// <summary>Task 004: the telemetry the send and the job record their step timings on (null: none).</summary>
        public Sprk.Bff.Api.Telemetry.CommunicationTelemetry? Telemetry { get; init; }
        public required ListLogger<CommunicationService> Log { get; init; }
        public required ScriptedProbe Probe { get; init; }

        /// <summary>The owner resolver every content row asks (task 020: the requester the archive passes).</summary>
        public required RecordOwnershipResolverDouble Ownership { get; init; }

        /// <summary>Task 010: the owner resolver the participant index rows ask.</summary>
        public required RecordOwnershipResolverDouble ParticipantOwnership { get; init; }

        /// <summary>Task 020 review fix: the attached documents' files and their versions.</summary>
        public required SourceFiles Files { get; init; }

        /// <summary>Issue #4044: the attached documents' rows (a test repoints one, or makes its read fault).</summary>
        public required Mock<IDocumentDataverseService> Documents { get; init; }

        /// <summary>Issue #4044: the SharePoint Embedded store (a test asserts which reads were never made).</summary>
        public required Mock<SpeFileStore> Spe { get; init; }

        /// <summary>Issue #4044: the file metadata the attachment download reads (a test changes a file's reported size).</summary>
        public required GraphMetadataCache FileMetadata { get; init; }
        public bool UploadFails { get; set; }

        /// <summary>Thrown by every SPE upload when set (and <see cref="UploadFails"/> is false).</summary>
        public Exception? UploadFault { get; set; }

        /// <summary>Awaited at the start of every SPE upload (null: none); the race tests hold uploads here.</summary>
        public Func<Task>? UploadGate { get; set; }

        /// <summary>Thrown by the <c>sprk_emailreviewlog</c> query (enrichment's re-run guard) when set.</summary>
        public Exception? ReviewQueryFault { get; set; }

        /// <summary>Called when the <c>sprk_emailreviewlog</c> query is asked, at the start of a send's enrichment.</summary>
        public Action? ReviewQueryAsked { get; set; }

        /// <summary>Thrown by every <c>sprk_communication</c> read when set.</summary>
        public Exception? RowReadFault { get; set; }

        /// <summary>Thrown by the oid → systemuser lookup when set (#3261).</summary>
        public Exception? SenderLookupFault { get; set; }

        /// <summary>The enabled systemuser the oid lookup answers when it does not fault.</summary>
        public required Guid SenderSystemUserId { get; init; }

        /// <summary>Called once the channel sender accepted the email (after Graph sent it).</summary>
        public Action? OnSent { get; set; }

        /// <summary>The communications the send path's communication-arrived producer emitted for (with <c>arrived: true</c>).</summary>
        public required List<Guid> ArrivedEmits { get; init; }

        /// <summary>Task 167: the AI classifier behind rung 5, for the save and the job (null answer: no labels).</summary>
        public Mock<Sprk.Bff.Api.Services.Ai.PublicContracts.ICommunicationClassificationAi> Classifier { get; } = new();

        public ListLogger<IncomingAssociationResolver> AssociationLog { get; } = new();

        /// <summary>The job handler's log lines.</summary>
        public ListLogger<CommunicationPostSendJobHandler> HandlerLog { get; } = new();

        public int SendCalls => SendCount();
        public List<(Entity Entity, Guid Id)> Bells { get { lock (Created) return Created.Where(c => c.Entity.LogicalName == "appnotification").ToList(); } }
        public int DataverseCalls => Entities.Invocations.Count;
        public int EnrichCalls => Enrichment.Invocations.Count(i => i.Method.Name == nameof(ICommunicationEnrichmentService.EnrichAsync));
        public List<Guid?> EnrichArchiveIds => Enrichment.Invocations
            .Where(i => i.Method.Name == nameof(ICommunicationEnrichmentService.EnrichAsync)).Select(i => (Guid?)i.Arguments[3]).ToList();

        public List<(Entity Entity, Guid Id)> Communications { get { lock (Created) return Created.Where(c => c.Entity.LogicalName == "sprk_communication").ToList(); } }
        /// <summary>Task 021: the <c>sprk_communicationattachment</c> rows the send created.</summary>
        public List<(Entity Entity, Guid Id)> AttachmentRows { get { lock (Created) return Created.Where(c => c.Entity.LogicalName == "sprk_communicationattachment").ToList(); } }
        public List<(Entity Entity, Guid Id)> ParticipantRows { get { lock (Created) return Created.Where(c => c.Entity.LogicalName == "sprk_communicationparticipant").ToList(); } }
        public List<JobContract> PostSendJobs { get { lock (Jobs) return Jobs.Where(j => j.JobType == CommunicationPostSendJobHandler.JobTypeName).ToList(); } }

        public List<(Entity Entity, Guid Id)> ArchivedEmls
        {
            get
            {
                lock (Created)
                    return Created
                        .Where(c => c.Entity.LogicalName == "sprk_document"
                                    && c.Entity.GetAttributeValue<OptionSetValue>("sprk_sourcetype")?.Value == EmailArchiveSourceType)
                        .ToList();
            }
        }

        /// <summary>Task 020: the documents an outbound attachment archive created (Email Attachment source type).</summary>
        public List<(Entity Entity, Guid Id)> AttachmentDocuments
        {
            get
            {
                lock (Created)
                    return Created
                        .Where(c => c.Entity.LogicalName == "sprk_document"
                                    && c.Entity.GetAttributeValue<OptionSetValue>("sprk_sourcetype")?.Value == EmailAttachmentSourceType)
                        .ToList();
            }
        }

        /// <summary>Task 020: the archived .eml's bytes, as text (the one upload whose path ends in .eml).</summary>
        public string EmlText
        {
            get
            {
                lock (UploadPaths)
                    return Encoding.UTF8.GetString(UploadedBytes[UploadPaths.FindIndex(p => p.EndsWith(".eml", StringComparison.Ordinal))]);
            }
        }

        public List<string> Warnings => Log.At(LogLevel.Warning);

        public CountingHandler Handler() => new(
            Sut, Entities.Object, Enrichment.Object, Cache,
            new NotificationService(Entities.Object, NullLogger<NotificationService>.Instance), Probe,
            Associations(Entities.Object, Classifier.Object, AssociationLog), HandlerLog, Telemetry);
    }

    /// <summary>The access probe, answering the rights a test scripts (null: Dataverse did not answer).</summary>
    private sealed class ScriptedProbe() : CallerRecordAccessProbe(
        new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        public AccessRights? Rights { get; set; } = AccessRights.Read | AccessRights.AppendTo;
        public List<(Guid User, string EntitySet, Guid Record)> Asked { get; } = [];

        public override Task<AccessRights?> GetPrincipalRightsAppOnlyOrUnknownAsync(
            Guid principalSystemUserId, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            Asked.Add((principalSystemUserId, entitySet, recordId));
            return Task.FromResult(Rights);
        }
    }

    /// <summary>A logger that keeps every line (level and rendered message).</summary>
    private sealed class ListLogger<T> : ILogger<T>
    {
        private readonly object _gate = new();
        public List<(LogLevel Level, string Message)> Lines { get; } = [];

        /// <summary>Issue #4044: the exception of every line logged with one (the log keeps what a response must not carry).</summary>
        public List<Exception> Exceptions { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_gate)
            {
                Lines.Add((logLevel, formatter(state, exception)));
                if (exception is not null) Exceptions.Add(exception);
            }
        }

        public List<string> At(LogLevel level)
        {
            lock (_gate) return Lines.Where(l => l.Level == level).Select(l => l.Message).ToList();
        }
    }

    /// <summary>The job's association resolver: the REAL one with the REAL rung 5 over <paramref name="classifier"/> (task 167).</summary>
    internal static IncomingAssociationResolver Associations(
        IGenericEntityService entities, Sprk.Bff.Api.Services.Ai.PublicContracts.ICommunicationClassificationAi? classifier = null,
        ILogger<IncomingAssociationResolver>? log = null) => new(
            [new Sprk.Bff.Api.Services.Communication.Engine.Rungs.AiClassificationRung(
                RungTestSupport.ScopeFactoryFor(classifier ?? Mock.Of<Sprk.Bff.Api.Services.Ai.PublicContracts.ICommunicationClassificationAi>()),
                Microsoft.Extensions.Options.Options.Create(new AiClassificationOptions()),
                NullLogger<Sprk.Bff.Api.Services.Communication.Engine.Rungs.AiClassificationRung>.Instance)],
            Mock.Of<ICommunicationDataverseService>(), entities, AssociationTestSupport.Mapper(), CoreAncestorResolverFixtures.Inert(),
            new RecordOwnershipResolverDouble(), log ?? NullLogger<IncomingAssociationResolver>.Instance);

    /// <summary>The handler with its arrived emit counted.</summary>
    private sealed class CountingHandler(
        CommunicationService communication, IGenericEntityService entities, ICommunicationEnrichmentService enrichment, IIdempotencyService idempotency,
        NotificationService notifications, CallerRecordAccessProbe probe, IncomingAssociationResolver associations,
        ILogger<CommunicationPostSendJobHandler> logger,
        Sprk.Bff.Api.Telemetry.CommunicationTelemetry? telemetry = null)
        : CommunicationPostSendJobHandler(communication, entities, enrichment, idempotency, notifications, probe, associations, logger, telemetry: telemetry)
    {
        public int Arrived { get; private set; }

        /// <summary>Thrown by the arrived emit when set (a fault outside the archive).</summary>
        public Exception? ArrivedFault { get; set; }

        /// <summary>The token the last arrived emit ran with.</summary>
        public CancellationToken ArrivedToken { get; private set; }

        internal override Task EmitArrivedAsync(Guid communicationId, CancellationToken ct)
        {
            if (ArrivedFault is { } fault) return Task.FromException(fault);
            ArrivedToken = ct;
            Arrived++;
            return Task.CompletedTask;
        }
    }

    /// <summary>The ADR-004 idempotency cache, in memory; <see cref="Forget"/> empties it (the read of a marker fails open). A
    /// lock is held or not (the real cache's owner checks are not modelled).</summary>
    internal sealed class InMemoryIdempotency : IIdempotencyService
    {
        private readonly HashSet<string> _processed = new(StringComparer.Ordinal);
        private readonly HashSet<string> _locks = new(StringComparer.Ordinal);

        /// <summary>True: the locks' store gives no answer (#4300): every take throws, nothing is held.</summary>
        public bool LocksUnavailable { get; set; }

        /// <summary>Called with the key of every refused lock (a test makes "the other archive" finish here).</summary>
        public Action<string>? OnLockRefused { get; set; }

        public void Forget()
        {
            lock (_processed) _processed.Clear();
        }

        public bool IsLocked(string key)
        {
            lock (_locks) return _locks.Contains(key);
        }

        public bool Hold(string key)
        {
            lock (_locks) return _locks.Add(key);
        }

        public Task<bool> IsEventProcessedAsync(string eventId, CancellationToken cancellationToken = default)
        {
            lock (_processed) return Task.FromResult(_processed.Contains(eventId));
        }

        public Task MarkEventAsProcessedAsync(string eventId, TimeSpan? expiration = null, CancellationToken cancellationToken = default)
        {
            lock (_processed) _processed.Add(eventId);
            return Task.CompletedTask;
        }

        public Task<bool> TryAcquireProcessingLockAsync(string eventId, string ownerId, TimeSpan? lockDuration = null, CancellationToken cancellationToken = default)
        {
            if (LocksUnavailable) return Task.FromException<bool>(new ProcessingLockUnavailableException("Redis is not connected"));
            bool acquired;
            lock (_locks) acquired = _locks.Add(eventId);
            if (!acquired) OnLockRefused?.Invoke(eventId);
            return Task.FromResult(acquired);
        }

        public Task ReleaseProcessingLockAsync(string eventId, string ownerId, CancellationToken cancellationToken = default)
        {
            lock (_locks) _locks.Remove(eventId);
            return Task.CompletedTask;
        }
    }

    /// <summary>The stub scope (SPE store, container resolvers) plus the idempotency cache, as the BFF's scope serves them.</summary>
    private static IServiceScopeFactory ScopeFactory(SpeFileStore spe, IIdempotencyService idempotency)
    {
        // Task 020: the root business unit stamps its own container, so the archive can decide that an attached (unfiled) source
        // is not secure and copy it to the communication's container (as OutboundAttachmentArchiveTests' world does).
        var world = new TestRecordContainerResolver.DocumentPointerWorld { RootClaims = c => c.StartsWith("drive-", StringComparison.Ordinal) };
        world.BusinessUnits[TestRecordContainerResolver.PointerWorldRootBusinessUnit] = (null, "drive-bu-root");
        var inner = SpeScopeFactoryStub.Create(spe, SpeScopeFactoryStub.NonSecureContainerResolver(), world.Build());
        var provider = new Mock<IServiceProvider>();
        provider.Setup(p => p.GetService(It.IsAny<Type>()))
            .Returns((Type t) => t == typeof(IIdempotencyService) ? idempotency : inner.CreateScope().ServiceProvider.GetService(t));
        var scope = new Mock<IServiceScope>();
        scope.Setup(s => s.ServiceProvider).Returns(provider.Object);
        var factory = new Mock<IServiceScopeFactory>();
        factory.Setup(f => f.CreateScope()).Returns(scope.Object);
        return factory.Object;
    }

    /// <param name="postSendSubmit">How the queue answers a <c>CommunicationPostSend</c> submit (null: it accepts); the Q4 tests throw or hang.</param>
    /// <param name="realCache">True: the REAL owner-based <see cref="IdempotencyService"/> over an in-memory distributed cache.</param>
    /// <param name="arrived">True: the send path's communication-arrived producer is composed; its emits land in <see cref="Harness.ArrivedEmits"/>.</param>
    /// <param name="archiveOptIn">The sender accounts' <c>ArchiveOutgoingOptIn</c>. Task 020: false makes the request do everything
    /// but the archive (row, attachment rows, thread), so the job archives the very send the inline path would have.</param>
    private static Harness Build(
        Exception? sendFault = null, Func<CancellationToken, Task>? postSendSubmit = null, bool realCache = false, bool arrived = false,
        bool archiveOptIn = true, Sprk.Bff.Api.Telemetry.CommunicationTelemetry? telemetry = null, bool stampMessageId = false)
    {
        var arrivedEmits = new List<Guid>();
        var options = new CommunicationOptions
        {
            ApprovedSenders = [new ApprovedSenderConfig { Email = SharedMailbox, DisplayName = "Contoso", IsDefault = true }],
            DefaultMailbox = SharedMailbox,
            ArchiveContainerId = ArchiveContainerId,
        };

        // The Dataverse writer, stateful: a created row answers its reads and its updates; an archive Document and a review row answer
        // the queries that look for them.
        Harness? harness = null;
        var created = new List<(Entity Entity, Guid Id)>();
        var rows = new Dictionary<Guid, Entity>();
        var entities = new Mock<IGenericEntityService>();
        entities
            .Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) =>
            {
                if (table == "sprk_communication" && harness?.RowReadFault is { } fault) throw fault;
                lock (created) return rows.TryGetValue(id, out var row) ? row : null!;
            });
        entities
            .Setup(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (rows.TryGetValue(id, out var row))
                    foreach (var (k, v) in fields) row[k] = v;
                return Task.CompletedTask;
            });
        entities
            .Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                if (q.EntityName == "sprk_emailreviewlog") harness?.ReviewQueryAsked?.Invoke();
                if (q.EntityName == "sprk_emailreviewlog" && harness?.ReviewQueryFault is { } fault) throw fault;
                lock (created)
                {
                    var match = q.EntityName switch
                    {
                        "sprk_document" when q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_isemailarchive") =>
                            created.Where(c => c.Entity.LogicalName == "sprk_document"
                                && c.Entity.GetAttributeValue<bool?>("sprk_isemailarchive") == true
                                && c.Entity.GetAttributeValue<EntityReference>("sprk_relatedcommunication")?.Id
                                    == (Guid)q.Criteria.Conditions.First(x => x.AttributeName == "sprk_relatedcommunication").Values[0]),
                        "sprk_emailreviewlog" => created.Where(c => c.Entity.LogicalName == "sprk_emailreviewlog"
                            && c.Entity.GetAttributeValue<EntityReference>("sprk_communication")?.Id
                                == (Guid)q.Criteria.Conditions.First(x => x.AttributeName == "sprk_communication").Values[0]),
                        // Task 020 review fix: the attachment copies a post-send archive already made (by source type and communication).
                        "sprk_document" when q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_sourcetype") =>
                            created.Where(c => c.Entity.LogicalName == "sprk_document"
                                && c.Entity.GetAttributeValue<OptionSetValue>("sprk_sourcetype")?.Value
                                    == (int)q.Criteria.Conditions.First(x => x.AttributeName == "sprk_sourcetype").Values[0]
                                && c.Entity.GetAttributeValue<EntityReference>("sprk_relatedcommunication")?.Id
                                    == (Guid)q.Criteria.Conditions.First(x => x.AttributeName == "sprk_relatedcommunication").Values[0]),
                        _ => [],
                    };
                    return new EntityCollection(match.Select(c =>
                    {
                        var answer = new Entity(c.Entity.LogicalName, c.Id);
                        foreach (var attribute in c.Entity.Attributes) answer[attribute.Key] = attribute.Value;
                        return answer;
                    }).ToList());
                }
            });
        entities
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity e, CancellationToken _) =>
            {
                lock (created)
                {
                    var id = Guid.NewGuid();
                    created.Add((e, id));
                    if (e.LogicalName == "sprk_communication")
                    {
                        var row = new Entity("sprk_communication", id);
                        foreach (var attribute in e.Attributes) row[attribute.Key] = attribute.Value;
                        rows[id] = row;
                    }
                    return id;
                }
            });

        var sendCount = 0;
        var sender = new Mock<ICommunicationChannelSender>();
        sender.SetupGet(s => s.SupportedType).Returns(CommunicationType.Email);
        sender
            .Setup(s => s.SendAsync(It.IsAny<ChannelSendRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChannelSendRequest r, CancellationToken _) =>
            {
                sendCount++;
                if (sendFault is not null) throw sendFault;
                harness?.OnSent?.Invoke(); // Graph accepted the email (a test fires the caller's token here)
                // A channel that captured the provider's message id (the Internet-Message-Id) gets it stamped on the row (stamp-message-id stage).
                return new ChannelSendResult { FromAddress = r.FromAddress, ProviderMessageId = stampMessageId ? "<sent-message@example.com>" : null };
            });
        var dispatcher = new CommunicationChannelDispatcher(
            new[] { sender.Object },
            new ICommunicationArchiver[] { new EmailArchiver(new EmlGenerationService(Mock.Of<ILogger<EmlGenerationService>>())) });

        var accounts = new[] { SharedMailbox, UserMailbox }.Select(address => new CommunicationAccount
        {
            Id = Guid.NewGuid(),
            Name = address,
            EmailAddress = address,
            SendEnabled = true,
            ArchiveOutgoingOptIn = archiveOptIn,
        }).ToArray();
        var accountCache = new Mock<IDistributedCache>();
        accountCache.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(accounts)));
        var accountService = new CommunicationAccountService(
            Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), accountCache.Object, Mock.Of<ILogger<CommunicationAccountService>>());
        var senderValidator = new ApprovedSenderValidator(
            Microsoft.Extensions.Options.Options.Create(options), accountService, Mock.Of<IDistributedCache>(), Mock.Of<ILogger<ApprovedSenderValidator>>());

        var uploadPaths = new List<string>();
        var uploadedBytes = new List<byte[]>();
        var files = new SourceFiles();
        var metadataCache = new GraphMetadataCache(
            new MemoryDistributedCache(Microsoft.Extensions.Options.Options.Create(new MemoryDistributedCacheOptions())),
            Mock.Of<ILogger<GraphMetadataCache>>());
        var spe = BuildSpeFileStore(
            metadataCache, files, uploadPaths, uploadedBytes,
            () => harness is null ? null : harness.UploadFails ? new HttpRequestException("SharePoint Embedded upload failed") : harness.UploadFault,
            () => harness?.UploadGate);
        var idempotency = new InMemoryIdempotency();
        var redis = new LockRedis();
        IIdempotencyService cache = realCache
            ? new IdempotencyService(
                new MemoryDistributedCache(Microsoft.Extensions.Options.Options.Create(new MemoryDistributedCacheOptions())),
                redis.NewStore(),
                NullLogger<IdempotencyService>.Instance)
            : idempotency;
        var log = new ListLogger<CommunicationService>();

        // Task 020: the document read of an attached document (its own drive and item), at send time and in the job.
        var documents = new Mock<IDocumentDataverseService>();
        foreach (var doc in AllDocuments)
            documents.Setup(d => d.GetDocumentAsync(doc.Id.ToString(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DocumentEntity { Id = doc.Id.ToString(), Name = doc.Name, GraphDriveId = SourceDrive, GraphItemId = doc.ItemId });
        var ownership = new RecordOwnershipResolverDouble();

        var jobs = new List<JobContract>();
        var threadCalls = new List<ThreadResolutionRequest>();
        var threads = new Mock<IThreadResolver>();
        threads.Setup(t => t.ResolveAndAssignThreadAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ThreadResolutionRequest r, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested(); // the doubles honour the token, as Dataverse does
                threadCalls.Add(r);
                var threadId = Guid.NewGuid();
                if (rows.TryGetValue(r.CommunicationId, out var row))
                    row["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", threadId);
                return threadId;
            });

        // Enrichment: its propose step writes a review row naming the communication (the durable evidence the job reads).
        // Task 010: the job calls the overload that carries its run's owner lookups; both overloads answer the same way.
        var enrichment = new Mock<ICommunicationEnrichmentService>();
        Task Enrich(Guid id, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled(ct);
            lock (created) created.Add((new Entity("sprk_emailreviewlog") { ["sprk_communication"] = new EntityReference("sprk_communication", id) }, Guid.NewGuid()));
            return Task.CompletedTask;
        }
        enrichment.Setup(e => e.EnrichAsync(It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Returns((Guid id, CommunicationDirection _, NormalizedMessage _, Guid? _, CancellationToken ct) => Enrich(id, ct));
        enrichment.Setup(e => e.EnrichAsync(It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(),
                It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache?>(), It.IsAny<CancellationToken>()))
            .Returns((Guid id, CommunicationDirection _, NormalizedMessage _, Guid? _, Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? _, CancellationToken ct) =>
                Enrich(id, ct));

        // The oid → systemuser lookup: one enabled sender, or the fault a test scripts (#3261).
        var senderSystemUserId = Guid.NewGuid();
        var lookup = new Mock<ICommunicationDataverseService>();
        lookup.Setup(c => c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() => harness?.SenderLookupFault is { } fault ? Task.FromException<Guid?>(fault) : Task.FromResult<Guid?>(senderSystemUserId));
        var communicationLookup = lookup.Object;
        var participantOwnership = new RecordOwnershipResolverDouble();
        var indexer = new CommunicationParticipantIndexer(
            communicationLookup, entities.Object, participantOwnership, NullLogger<CommunicationParticipantIndexer>.Instance);

        var sut = new CommunicationService(
            dispatcher,
            senderValidator,
            communicationLookup,
            entities.Object,
            documents.Object,
            accountService,
            BuildJobQueue(jobs, postSendSubmit),
            enrichment.Object,
            Microsoft.Extensions.Options.Options.Create(options),
            CoreAncestorResolverFixtures.Inert(),
            ownership,
            log,
            threadResolver: threads.Object,
            scopeFactory: ScopeFactory(spe.Object, cache),
            participantIndexer: indexer,
            arrivedProducer: arrived ? ArrivedProducer(arrivedEmits) : null,
            telemetry: telemetry);

        harness = new Harness
        {
            Sut = sut,
            Entities = entities,
            Enrichment = enrichment,
            Created = created,
            Rows = rows,
            UploadPaths = uploadPaths,
            UploadedBytes = uploadedBytes,
            Jobs = jobs,
            ThreadCalls = threadCalls,
            Idempotency = idempotency,
            LockRedis = redis,
            Cache = cache,
            ArrivedEmits = arrivedEmits,
            Log = log,
            Probe = new ScriptedProbe(),
            Ownership = ownership,
            ParticipantOwnership = participantOwnership,
            Files = files,
            Documents = documents,
            Spe = spe,
            FileMetadata = metadataCache,
            SendCount = () => sendCount,
            Telemetry = telemetry,
            SenderSystemUserId = senderSystemUserId,
        };
        return harness;
    }

    /// <summary>
    /// The REAL communication-arrived producer over its own Dataverse double, which honours the token: an emit made with a live
    /// token re-reads the communication and is recorded in <paramref name="emits"/>; the row it answers has no thread, so the
    /// producer stops there (fan-out, outbox and delivery are never reached, so they are bare instances).
    /// </summary>
    private static CommunicationArrivedProducer ArrivedProducer(List<Guid> emits)
    {
        var reads = new Mock<IGenericEntityService>();
        reads.Setup(r => r.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] _, CancellationToken ct) =>
            {
                if (ct.IsCancellationRequested) return Task.FromCanceled<Entity>(ct);
                lock (emits) emits.Add(id);
                return Task.FromResult(new Entity("sprk_communication", id));
            });
        T Unused<T>() => (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T));
        return new CommunicationArrivedProducer(
            reads.Object,
            Unused<CommunicationFanOutTargetingService>(),
            Unused<Sprk.Bff.Api.Services.Notifications.OutboxService>(),
            Unused<Sprk.Bff.Api.Services.Notifications.SignalRDeliveryService>(),
            Mock.Of<Sprk.Bff.Api.Services.Ai.PublicContracts.IActionSeam>(),
            Mock.Of<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(), // never reached: the producer stops at the thread read
            NullLogger<CommunicationArrivedProducer>.Instance);
    }

    /// <summary>Issue #4044: the size the file's metadata reports (the cache-aside read the attachment download makes), whatever the
    /// bytes are.</summary>
    private static void SetFileSize(GraphMetadataCache metadataCache, SourceDocument doc, long size) =>
        metadataCache.SetFileMetadataAsync(SourceDrive, doc.ItemId, new FileHandleDto(
            Id: doc.ItemId, Name: doc.Name, ParentId: null, Size: size,
            CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
            ETag: null, IsFolder: false, WebUrl: null)).GetAwaiter().GetResult();

    private static Mock<SpeFileStore> BuildSpeFileStore(
        GraphMetadataCache metadataCache, SourceFiles files, List<string> uploadPaths, List<byte[]> uploadedBytes,
        Func<Exception?> uploadFault, Func<Func<Task>?> uploadGate)
    {
        // Task 020: the attached documents' files — their metadata through the real cache-aside read, their bytes from the download.
        foreach (var doc in AllDocuments)
            SetFileSize(metadataCache, doc, doc.Content.Length);
        var gcf = Mock.Of<IGraphClientFactory>();
        var speMock = new Mock<SpeFileStore>(
            MockBehavior.Loose,
            new ContainerOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<ContainerOperations>>()),
            new DriveItemOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<DriveItemOperations>>(), metadataCache),
            new UploadSessionManager(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
            new UserOperations(gcf, Mock.Of<ILogger<UserOperations>>()),
            null!);

        // Task 020 review fix: the current bytes, the current version id, and a prior version through the versions API.
        speMock
            .Setup(s => s.DownloadFileAsync(SourceDrive, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string itemId, CancellationToken _) => (Stream)new MemoryStream(files.CurrentBytes(itemId)));
        speMock
            .Setup(s => s.GetCurrentVersionIdAsync(SourceDrive, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string itemId, CancellationToken _) => files.Current(itemId));
        speMock
            .Setup(s => s.DownloadFileVersionAsync(SourceDrive, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string itemId, string versionId, CancellationToken _) =>
                files.Version(itemId, versionId) is { } bytes ? new MemoryStream(bytes) : null);

        var stored = new HashSet<(string Drive, string Path)>();
        async Task<FileHandleDto?> Upload(string driveId, string path, Stream content, ConflictBehavior? behavior, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); // the doubles honour the token, as Graph does
            if (uploadGate() is { } gate)
                await gate();
            if (uploadFault() is { } fault)
                throw fault;
            using var copy = new MemoryStream();
            content.CopyTo(copy);
            int count;
            lock (uploadPaths)
            {
                // Task 020: an upload that must not replace (the attachment copies) is refused when the file exists, as Graph does.
                if (!stored.Add((driveId, path)) && behavior == ConflictBehavior.Fail)
                    throw new HttpRequestException("nameAlreadyExists");
                uploadPaths.Add(path);
                uploadedBytes.Add(copy.ToArray());
                count = uploadPaths.Count;
            }
            return new FileHandleDto(
                Id: $"item-{count}", Name: path, ParentId: null, Size: 1,
                CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
                ETag: null, IsFolder: false, WebUrl: null, DriveId: driveId);
        }

        speMock
            .Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns((string driveId, string path, Stream content, CancellationToken ct) => Upload(driveId, path, content, null, ct));
        speMock
            .Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<ConflictBehavior>(), It.IsAny<CancellationToken>()))
            .Returns((string driveId, string path, Stream content, ConflictBehavior behavior, CancellationToken ct) =>
                Upload(driveId, path, content, behavior, ct));

        return speMock;
    }

    internal static JobSubmissionService BuildJobQueue(List<JobContract> submitted, Func<CancellationToken, Task>? postSendSubmit)
    {
        var sbOptions = new Mock<IOptions<ServiceBusOptions>>();
        sbOptions.Setup(o => o.Value).Returns(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });

        var jobs = new Mock<JobSubmissionService>(
            MockBehavior.Loose, sbOptions.Object, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns(async (JobContract job, CancellationToken ct) =>
            {
                if (postSendSubmit is not null && job.JobType == CommunicationPostSendJobHandler.JobTypeName)
                    await postSendSubmit(ct); // throws or hangs; the job is not on the queue
                lock (submitted) submitted.Add(job);
            });
        return jobs.Object;
    }
}
