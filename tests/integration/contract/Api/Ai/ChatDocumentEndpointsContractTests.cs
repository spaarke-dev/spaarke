using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.Mocks;
using Xunit;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestSupport;

namespace Sprk.Bff.Api.Tests.Api.Ai;

/// <summary>
/// Unit tests for R5 task 032 — <c>ChatDocumentEndpoints.UploadDocumentAsync</c> wiring
/// into the session-files RAG indexing pipeline + <see cref="ChatSession.UploadedFiles"/>
/// manifest persistence.
/// </summary>
/// <remarks>
/// <para>
/// <b>Hosting approach</b>: builds a minimal in-process <see cref="WebApplication"/> that
/// maps ONLY <c>MapChatDocumentEndpoints()</c> with test-double dependencies. Mirrors the
/// pattern in <see cref="SummarizeSessionEndpointTests"/>.
/// </para>
/// <para>
/// <b>Coverage</b>:
/// <list type="number">
///   <item>Successful upload → <see cref="RagIndexingPipeline.IndexSessionFileAsync"/>
///         is invoked with the expected (tenantId, sessionId, documentId, fileName)
///         arguments (observed via the SearchIndexClient mock surfaces).</item>
///   <item>Successful upload → <see cref="ChatSessionManager.UpdateSessionCacheAsync"/>
///         is invoked with a session whose <see cref="ChatSession.UploadedFiles"/> has
///         one additional entry.</item>
///   <item>21st upload to a session already at the 20-file cap → 400 ProblemDetails
///         with stable <c>summarize.too-many-files</c> errorCode and NO mutation
///         (defense-in-depth per NFR-02; cap-check happens BEFORE indexing).</item>
///   <item>Pre-existing Redis writes (<c>doc-upload:</c>, <c>doc-binary:</c>,
///         <c>doc-upload-meta:</c>) still happen on successful upload — back-compat
///         for any consumer that still reads those keys directly.</item>
/// </list>
/// </para>
/// <para>
/// <b>Live-patched tid-claim fix preservation</b> (operator-applied 2026-06-04, lines
/// 151-153 + 443-445 of <c>ChatDocumentEndpoints.cs</c>): the auth handler in this
/// fixture emits the short <c>tid</c> claim form, which matches the canonical path. The
/// schema-URL fallback at lines 152 + 444 is exercised only when the JWT pipeline strips
/// the short form — out of scope here (covered separately when the follow-up PR adds a
/// fixture variant for that scenario).
/// </para>
/// </remarks>
public class ChatDocumentEndpointsContractTests : IClassFixture<ChatDocumentEndpointsTestFixture>
{
    private readonly ChatDocumentEndpointsTestFixture _fx;

    private const string TestTenantId = "00000000-0000-0000-0000-000000000abc";
    private const string TestSessionId = "11111111-2222-3333-4444-555555555555";

    public ChatDocumentEndpointsContractTests(ChatDocumentEndpointsTestFixture fx)
    {
        _fx = fx;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Test 1 — Successful upload invokes IndexSessionFileAsync with expected args
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Upload_Success_CallsIndexSessionFileAsync_WithExpectedArgs()
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);

        var client = _fx.CreateAuthenticatedClient();
        using var form = BuildMultipartForm(filename: "contract.pdf",
            content: "This is a contract document for summarization testing.");

        var response = await client.PostAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents", form);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);

        // The session-files SearchClient mock receives an Upload call (via the
        // RagIndexingPipeline pipeline). The IndexSessionFileAsync call is
        // surfaced via SearchIndexClient.GetSearchClient(SessionFilesIndexName)
        // → MergeOrUploadDocumentsAsync(KnowledgeDocument[]).
        _fx.SessionFilesSearchClientMock.Verify(
            c => c.MergeOrUploadDocumentsAsync(
                It.Is<IEnumerable<KnowledgeDocument>>(docs =>
                    docs.Any(d => d.TenantId == TestTenantId
                               && d.SessionId == TestSessionId
                               && d.FileName == "contract.pdf")),
                It.IsAny<IndexDocumentsOptions>(),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce,
            "IndexSessionFileAsync must propagate tenantId + sessionId + fileName to AI Search (ADR-014 + R5 FR-09)");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Test 2 — Successful upload invokes UpdateSessionCacheAsync with updated manifest
    // ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upload_IntoASessionThatIsDeletedMeanwhile_Is404_AndNothingOfTheFileIsKept(bool durableStoreFails)
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.Sessions.DeletedMeanwhile = true;
        _fx.DurableBlobs.FailNextList = durableStoreFails;
        using var form = BuildMultipartForm(filename: "contract.pdf", content: "Contract body text for indexing.");

        var response = await _fx.CreateAuthenticatedClient().PostAsync($"/api/ai/chat/sessions/{TestSessionId}/documents", form);

        await ShouldHaveKeptNothingAsync(response, durableCopies: durableStoreFails ? 1 : 0);
    }

    [Theory]
    [InlineData("indexing")]
    [InlineData("indexing is off")]
    [InlineData("durable store")]
    [InlineData("session write")]
    public async Task Upload_ThatFails_AfterItsSessionWasDeleted_Is404_AndNothingOfTheFileIsKept(string failure)
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.DurableBlobs.FailNextWrite = failure == "durable store";
        _fx.Sessions.WriteFault = failure == "session write" ? new TimeoutException() : null;
        if (failure.StartsWith("indexing", StringComparison.Ordinal))
        {
            _fx.ChunkingServiceMock
                .Setup(c => c.ChunkTextAsync(It.IsAny<string>(), It.IsAny<ChunkingOptions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(failure == "indexing" ? new TimeoutException() : new FeatureDisabledException("ai.rag.disabled", "off"));
        }

        using var form = BuildMultipartForm(filename: "contract.pdf", content: "Contract body text for indexing.");

        await using var deleted = await _fx.MarkDeletedAsync(TestTenantId, TestSessionId);
        var response = await _fx.CreateAuthenticatedClient().PostAsync($"/api/ai/chat/sessions/{TestSessionId}/documents", form);

        await ShouldHaveKeptNothingAsync(response);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatIsSavedToTheSessionWhileAFileIsRead_StaysWhenTheFileIsAdded(bool archive)
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);

        var response = await AddFileAsync(archive, whileItIsRead: () => _fx.Sessions.Session = _fx.Sessions.Session! with
        {
            Title = "Acme lease",
            HostContext = new ChatHostContext("sprk_matter", "matter-1"),
            Messages = [new ChatMessage("m1", TestSessionId, ChatMessageRole.User, "And the deposit?", 1, DateTimeOffset.UnixEpoch, 1)],
            UploadedFiles = [new ChatSessionFile("file-1", "other.pdf", "application/pdf", 1, "", DateTimeOffset.UnixEpoch)],
            Outputs = [new SessionOutput { Key = "sum@t1", BindingId = "sum", UcId = "summarize", Turn = 1, Disposition = "informational", Payload = default, CreatedAt = DateTimeOffset.UnixEpoch }],
        });

        response.IsSuccessStatusCode.Should().BeTrue();
        var saved = _fx.Sessions.PersistedSession!;
        saved.Title.Should().Be("Acme lease");
        saved.HostContext!.EntityId.Should().Be("matter-1");
        saved.Messages.Should().ContainSingle();
        saved.Outputs.Should().ContainSingle();
        saved.UploadedFiles!.Select(file => file.FileName).Should().Equal("other.pdf", archive ? "Re Acme.eml" : "contract.pdf");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASessionThatIsMarkedDeletedAndGoneWhenItsFileIsRead_Is404_AndNothingIsSaved(bool archive)
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        await using var deleted = await _fx.MarkDeletedAsync(TestTenantId, TestSessionId);

        var response = await AddFileAsync(archive, whileItIsRead: () => _fx.Sessions.Session = null);

        await ShouldHaveKeptNothingAsync(response);
        _fx.Sessions.PersistedSession.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASessionThatIsNotFoundWhenItsFileIsRead_AndNotMarkedDeleted_Is503_AndOnlyTheRefusedFileIsRemoved(bool archive)
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        await _fx.DurableFileStore.WriteAsync(TestTenantId, TestSessionId, "file-1", BinaryData.FromString("The lease."), "text/plain");

        var response = await AddFileAsync(archive, whileItIsRead: () => _fx.Sessions.Session = null);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be("session.store-unavailable");
        _fx.Sessions.PersistedSession.Should().BeNull();
        (await _fx.DurableFileStore.ReadAsync(TestTenantId, TestSessionId, "file-1")).Should().NotBeNull();
        await ShouldHoldNoCopyOfTheRefusedFileAsync(otherDurableCopies: 1);
        _fx.CleanupSignal.Verify(s => s.SignalSessionEnded(It.IsAny<string>(), It.IsAny<string>()), Times.Never());
    }

    [Theory]
    [InlineData("nothing", true)]
    [InlineData("a document is opened", false)]
    [InlineData("an upload that started earlier ends", true)]
    public async Task AnUploadedFile_BecomesTheActiveDocument_UnlessAnotherOneBecameActiveAfterItsStart(string meanwhile, bool becomesActive)
    {
        var earlierUpload = new ActiveDocumentIdentity(
            ActiveDocumentIdentity.SourceSessionUpload, SessionFileId: "file-earlier", RegisteredAt: DateTimeOffset.UtcNow);
        ActiveDocumentIdentity? other = null;
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null) with
        {
            ActiveDocument = new ActiveDocumentIdentity(ActiveDocumentIdentity.SourceStored, SprkDocumentId: "doc-start"),
        };

        var response = await AddFileAsync(archive: false, whileItIsRead: () =>
        {
            if (meanwhile != "nothing")
            {
                other = meanwhile == "a document is opened"
                    ? new ActiveDocumentIdentity(ActiveDocumentIdentity.SourceStored, SprkDocumentId: "doc-later", RegisteredAt: DateTimeOffset.UtcNow)
                    : earlierUpload;
                _fx.Sessions.Session = _fx.Sessions.Session! with { ActiveDocument = other };
            }
        });

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var saved = _fx.Sessions.PersistedSession!;
        var file = saved.UploadedFiles.Should().ContainSingle().Subject;
        if (becomesActive)
        {
            saved.ActiveDocument!.SessionFileId.Should().Be(file.FileId);
        }
        else
        {
            saved.ActiveDocument.Should().Be(other);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFileThatWouldExceedTheLimit_WhenOthersWereAddedWhileItWasRead_Is400_AndIsNotAdded(bool archive)
    {
        ChatSessionFile[] Files(int count) =>
            [.. Enumerable.Range(1, count).Select(i => new ChatSessionFile($"file-{i}", $"{i}.pdf", "application/pdf", 1, "", DateTimeOffset.UtcNow))];
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, Files(ChatSession.MaxUploadedFiles - 1));

        var response = await AddFileAsync(archive, whileItIsRead: () =>
            _fx.Sessions.Session = _fx.Sessions.Session! with { UploadedFiles = Files(ChatSession.MaxUploadedFiles) });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be("summarize.too-many-files");
        _fx.Sessions.PersistedSession.Should().BeNull();
        await ShouldHoldNoCopyOfTheRefusedFileAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFileWhoseDurableCopyFails_Is500_AndLeavesNoCopy(bool archive)
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.DurableBlobs.FailNextWrite = true;

        var response = await AddFileAsync(archive, whileItIsRead: () => { });

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be("session.durable-store-failed");
        await ShouldHoldNoCopyOfTheRefusedFileAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFileWhoseSaveFails_Is500_AndKeepsItsCopies_SinceTheSessionMayListIt(bool archive)
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.Sessions.WriteFault = new TimeoutException();

        var response = await AddFileAsync(archive, whileItIsRead: () => { });

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("errorCode").GetString().Should().Be("session.file-not-added");
        body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        _fx.DurableBlobs.Count.Should().Be(1);
        _fx.CacheWrites.Should().Contain(write => write.Resource == "doc-upload-binary");
        foreach (var (resource, id) in _fx.CacheWrites)
        {
            (await _fx.Cache.GetAsync<JsonElement?>(TestTenantId, resource, id, 1)).Should().NotBeNull($"{resource} stays");
        }
    }

    [Theory]
    [InlineData(false, HttpStatusCode.InternalServerError, "session.file-not-added")]
    [InlineData(true, HttpStatusCode.ServiceUnavailable, "ai.rag.disabled")]
    public async Task AFileThatCannotBeIndexed_IsNotReportedAsAdded_AndLeavesNoCopy(bool indexingIsOff, HttpStatusCode status, string errorCode)
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.ChunkingServiceMock
            .Setup(c => c.ChunkTextAsync(It.IsAny<string>(), It.IsAny<ChunkingOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(indexingIsOff ? new FeatureDisabledException("ai.rag.disabled", "off") : new TimeoutException());

        var response = await AddFileAsync(archive: false, whileItIsRead: () => { });

        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be(errorCode);
        _fx.Sessions.PersistedSession.Should().BeNull();
        await ShouldHoldNoCopyOfTheRefusedFileAsync();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ASessionThatCannotBeReadWhenItsFileIsRead_Is503_UnlessItIsMarkedDeleted(bool archive, bool markedDeleted)
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.Sessions.ReadFault = new TimeoutException();
        await using var deleted = markedDeleted ? await _fx.MarkDeletedAsync(TestTenantId, TestSessionId) : null;

        var response = await AddFileAsync(archive, whileItIsRead: () => { });

        _fx.Sessions.PersistedSession.Should().BeNull();
        if (markedDeleted)
        {
            await ShouldHaveKeptNothingAsync(response);
            return;
        }

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be("session.store-unavailable");
    }

    /// <summary>Uploads a file, or ingests an archived email, with <paramref name="whileItIsRead"/> during the read of its content.</summary>
    private async Task<HttpResponseMessage> AddFileAsync(bool archive, Action whileItIsRead)
    {
        var client = _fx.CreateAuthenticatedClient();
        if (!archive)
        {
            _fx.TextExtractorMock
                .Setup(t => t.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback(whileItIsRead)
                .ReturnsAsync(TextExtractionResult.Succeeded("The rent is due monthly.", TextExtractionMethod.DocumentIntelligence));
            using var form = BuildMultipartForm(filename: "contract.pdf", content: "Contract body text for indexing.");
            return await client.PostAsync($"/api/ai/chat/sessions/{TestSessionId}/documents", form);
        }

        _fx.DataverseMock
            .Setup(d => d.GetDocumentAsync(ArchiveDocumentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = ArchiveDocumentId,
                Name = "Re Acme",
                GraphDriveId = "drive-1",
                GraphItemId = "item-1",
                FileName = "Re Acme.eml",
                IsEmailArchive = true,
                HasFile = true
            });
        _fx.SpeMock
            .Setup(s => s.DownloadFileAsync("drive-1", "item-1", It.IsAny<CancellationToken>()))
            .Callback(whileItIsRead)
            .ReturnsAsync(new MemoryStream(Encoding.UTF8.GetBytes("From: a@x.com\r\n\r\nbody")));
        return await client.PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document", new { documentId = ArchiveDocumentId });
    }

    /// <summary>Every cache entry the request wrote is gone, and the durable store holds only the other files.</summary>
    private async Task ShouldHoldNoCopyOfTheRefusedFileAsync(int otherDurableCopies = 0)
    {
        _fx.DurableBlobs.Count.Should().Be(otherDurableCopies);
        _fx.CacheWrites.Should().Contain(write => write.Resource == "doc-upload-binary");
        foreach (var (resource, id) in _fx.CacheWrites)
        {
            (await _fx.Cache.GetAsync<JsonElement?>(TestTenantId, resource, id, 1)).Should().BeNull($"{resource} is removed");
        }
    }

    /// <summary>The answer of a write to a deleted session, after which nothing the request stored is left.</summary>
    private async Task ShouldHaveKeptNothingAsync(HttpResponseMessage response, int durableCopies = 0)
    {
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be("session.deleted");
        _fx.DurableBlobs.Count.Should().Be(durableCopies);
        _fx.CacheWrites.Should().Contain(write => write.Resource == "doc-upload-binary");
        foreach (var (resource, id) in _fx.CacheWrites.Where(write => write.Resource != DeletedSessionMarker.CacheResource))
        {
            (await _fx.Cache.GetAsync<JsonElement?>(TestTenantId, resource, id, 1)).Should().BeNull($"{resource} is removed");
        }

        _fx.CleanupSignal.Verify(s => s.SignalSessionEnded(TestTenantId, TestSessionId), Times.Once());
    }

    [Fact]
    public async Task Upload_Success_PersistsUpdatedSession_WithNewUploadedFileEntry()
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);

        var client = _fx.CreateAuthenticatedClient();
        using var form = BuildMultipartForm(filename: "contract.pdf",
            content: "Contract body text for indexing.");

        var response = await client.PostAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents", form);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);

        _fx.Sessions.PersistedSession.Should().NotBeNull(
            "endpoint must call UpdateSessionCacheAsync after a successful upload (decision D-06)");
        _fx.Sessions.PersistedSession!.UploadedFiles.Should().NotBeNull();
        _fx.Sessions.PersistedSession.UploadedFiles!.Should().HaveCount(1,
            "the new ChatSessionFile must be appended to the session's UploadedFiles");

        var newEntry = _fx.Sessions.PersistedSession.UploadedFiles![0];
        newEntry.FileName.Should().Be("contract.pdf");
        newEntry.ContentType.Should().Be("application/pdf");
        newEntry.SizeBytes.Should().BeGreaterThan(0);
        newEntry.SearchDocumentIdsCsv.Should().NotBeNullOrEmpty(
            "SearchDocumentIdsCsv carries the chunk IDs needed by the cleanup job (task 007)");
        newEntry.FileId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Upload_Success_AppendsToExistingUploadedFiles()
    {
        _fx.Reset();
        // Session already has 2 files — new upload should produce a manifest of 3.
        var existing = new List<ChatSessionFile>
        {
            new("file-existing-1", "first.pdf", "application/pdf", 1024, "doc-1_s_0", DateTimeOffset.UtcNow),
            new("file-existing-2", "second.pdf", "application/pdf", 2048, "doc-2_s_0", DateTimeOffset.UtcNow)
        };
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: existing);

        var client = _fx.CreateAuthenticatedClient();
        using var form = BuildMultipartForm(filename: "third.pdf",
            content: "Third document content.");

        var response = await client.PostAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents", form);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _fx.Sessions.PersistedSession!.UploadedFiles!.Should().HaveCount(3,
            "endpoint must APPEND the new file (not replace existing UploadedFiles)");
        _fx.Sessions.PersistedSession.UploadedFiles![2].FileName.Should().Be("third.pdf");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Test 2b — Wave 2 (UAT-R3 Test #2 fix): successful upload sets session.ActiveDocument
    //           to a session-upload pointer carrying the new file's id (through the wire).
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Upload_Success_SetsActiveDocument_ToSessionUploadWithNewFileId()
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);

        var client = _fx.CreateAuthenticatedClient();
        using var form = BuildMultipartForm(filename: "contract.pdf",
            content: "Contract body text — this upload becomes the session's active document.");

        var response = await client.PostAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents", form);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);

        // The persisted session must now carry an ActiveDocument the chat→Compose bridge
        // (SendWorkspaceArtifactHandler.ResolveActiveDocumentAsync) reads so "open this file"
        // mounts the just-uploaded file (source-upload → compose.upload seed), not a blank tab.
        var persisted = _fx.Sessions.PersistedSession;
        persisted.Should().NotBeNull(
            "the upload endpoint persists the session via UpdateSessionCacheAsync");
        persisted!.ActiveDocument.Should().NotBeNull(
            "Wave 2: a chat upload also becomes the session's ACTIVE document (most-recent-upload-wins)");

        persisted.ActiveDocument!.Source.Should().Be(ActiveDocumentIdentity.SourceSessionUpload,
            "the active document originates from a chat-session upload");
        persisted.ActiveDocument.FileName.Should().Be("contract.pdf");
        persisted.ActiveDocument.RegisteredAt.Should().NotBeNull();
        persisted.ActiveDocument.DocumentSessionId.Should().BeNull(
            "fail-soft: a later compose active-document registration sets DocumentSessionId, not the chat upload");

        // The active document's SessionFileId is the SAME id as the appended ChatSessionFile —
        // this is the pointer SendWorkspaceArtifactHandler resolves into a compose.upload mount.
        persisted.UploadedFiles.Should().NotBeNull();
        var appended = persisted.UploadedFiles!.Last();
        persisted.ActiveDocument.SessionFileId.Should().Be(appended.FileId,
            "the active document points at the just-uploaded ChatSessionFile by its FileId");
        persisted.ActiveDocument.SprkDocumentId.Should().BeNull(
            "a session upload has no stored sprk_document pointer");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Test 3 — 21st upload (cap reached) → 400 with `summarize.too-many-files`, no mutation
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Upload_AtCap_Returns400_TooManyFiles_NoMutation()
    {
        _fx.Reset();
        // Session already has 20 files — at the NFR-02 hard cap.
        var atCap = Enumerable.Range(0, ChatSession.MaxUploadedFiles)
            .Select(i => new ChatSessionFile(
                FileId: $"file-{i:000}",
                FileName: $"file-{i:000}.pdf",
                ContentType: "application/pdf",
                SizeBytes: 1024,
                SearchDocumentIdsCsv: $"file-{i:000}_s_0",
                UploadedAt: DateTimeOffset.UtcNow))
            .ToList();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: atCap);

        var client = _fx.CreateAuthenticatedClient();
        using var form = BuildMultipartForm(filename: "twenty-first.pdf",
            content: "This 21st upload must be rejected.");

        var response = await client.PostAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents", form);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "21st upload must be rejected with 400 ProblemDetails (NFR-02 defense-in-depth)");
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().Contain("summarize.too-many-files",
            "ADR-019: stable errorCode contract must match SummarizeSessionEndpoint's constant");

        // Defense-in-depth: cap-check happens BEFORE any indexing or cache writes.
        _fx.SessionFilesSearchClientMock.Verify(
            c => c.MergeOrUploadDocumentsAsync(
                It.IsAny<IEnumerable<KnowledgeDocument>>(),
                It.IsAny<IndexDocumentsOptions>(),
                It.IsAny<CancellationToken>()),
            Times.Never,
            "cap-check must reject BEFORE invoking IndexSessionFileAsync (no AI Search writes)");
        _fx.Sessions.PersistedSession.Should().BeNull(
            "cap-check must reject BEFORE calling UpdateSessionCacheAsync (no manifest mutation)");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Test 4 — Pre-existing Redis writes still happen on success (back-compat)
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Upload_Success_StillWritesLegacyRedisKeys_ForBackCompat()
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);

        var client = _fx.CreateAuthenticatedClient();
        using var form = BuildMultipartForm(filename: "contract.pdf",
            content: "Document content for Redis back-compat verification.");

        var response = await client.PostAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents", form);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);

        // R3 legacy paths still populated (no consumer left behind).
        // Post-FR-05 (redis-cache-remediation-r1 Wave 6 task 013): ITenantCache resource names
        // replaced the raw legacy key prefixes. Final on-wire keys remain
        // `spaarke:tenant:{tenantId}:{resource}:{id}:v1`, which is the same Redis storage —
        // only the wrapper has migrated.
        var docTextSets = _fx.CacheCalls.Where(k => k == "doc-upload-text").ToList();
        var docBinarySets = _fx.CacheCalls.Where(k => k == "doc-upload-binary").ToList();
        var docMetaSets = _fx.CacheCalls.Where(k => k == "doc-upload-meta").ToList();

        docTextSets.Should().NotBeEmpty(
            "back-compat: extracted text cache write (resource=doc-upload-text) must still happen");
        docBinarySets.Should().NotBeEmpty(
            "back-compat: original binary cache write (resource=doc-upload-binary) must still happen");
        docMetaSets.Should().NotBeEmpty(
            "back-compat: metadata cache write (resource=doc-upload-meta) must still happen");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // FR-P1-03 (task 022) — Event-path route contracts
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task FireDocumentUploadedEvent_WhenAiFeatureDisabled_Returns503WithStableErrorCode()
    {
        // The fixture registers the PRODUCTION NullEventRulesService (the compound-OFF DI
        // branch) — this is the endpoint's kill-switch contract: pre-stream probe catches
        // FeatureDisabledException and emits the canonical 503 (ADR-018/ADR-019), never a
        // dead SSE stream.
        _fx.Reset();

        // Issue #863: the kill-switch contract is asserted on a session the caller OWNS -- the
        // filter runs first, so without a seeded session this never reaches the 503 branch.
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);

        var client = _fx.CreateAuthenticatedClient();

        var response = await client.PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/events/document-uploaded",
            new { fileIds = new[] { "file-1" }, typedCommand = (string?)null });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("ai.event-rules.disabled",
            "clients switch on the stable errorCode to render feature-disabled UX");
    }

    [Fact]
    public async Task FireDocumentUploadedEvent_WhenTheSessionStoreCannotBeRead_Returns503WithItsErrorCode()
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        var rules = new Mock<Sprk.Bff.Api.Services.Ai.EventRules.IEventRulesService>();
        rules
            .Setup(r => r.FireAsync(It.IsAny<Sprk.Bff.Api.Services.Ai.EventRules.SurfaceEventRequest>(), It.IsAny<CancellationToken>()))
            .Throws(new SdapProblemException(SessionPersistenceService.StoreUnavailableCode, "Service Unavailable", null, 503));
        _fx.EventRules = rules.Object;

        var response = await _fx.CreateAuthenticatedClient().PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/events/document-uploaded", new { fileIds = new[] { "file-1" } });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be("session.store-unavailable");
    }

    [Fact]
    public async Task FireDocumentUploadedEvent_InvalidSessionIdFormat_Returns404NotFoundOrNotOwned()
    {
        _fx.Reset();
        var client = _fx.CreateAuthenticatedClient();

        var response = await client.PostAsJsonAsync(
            "/api/ai/chat/sessions/not-a-guid/events/document-uploaded",
            new { fileIds = new[] { "file-1" } });

        // Issue #863: SessionOwnershipFilter runs before the handler's GUID-format check, so a
        // malformed id is answered "not found" rather than "invalid" -- truthful (an id that cannot
        // be a GUID cannot name a session) and it keeps ONE answer for every id the caller does not
        // own, which is what stops the route being an existence oracle.
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync())
            .Should().Contain(SessionOwnershipFilterExtensions.NotFoundOrNotOwnedErrorCode);
    }

    [Fact]
    public async Task EventRulesOptOut_GetPutGet_RoundTripsPerUserPreference()
    {
        _fx.Reset();
        var client = _fx.CreateAuthenticatedClient();

        var initial = await client.GetAsync("/api/ai/chat/event-rules/opt-out");
        initial.StatusCode.Should().Be(HttpStatusCode.OK);
        (await initial.Content.ReadAsStringAsync()).Should().Contain("\"optedOut\":false",
            "auto-run is the product default");

        var put = await client.PutAsJsonAsync("/api/ai/chat/event-rules/opt-out", new { optedOut = true });
        put.StatusCode.Should().Be(HttpStatusCode.OK);

        var after = await client.GetAsync("/api/ai/chat/event-rules/opt-out");
        (await after.Content.ReadAsStringAsync()).Should().Contain("\"optedOut\":true",
            "the FR-P1-03 opt-out bound persists per user (real EventPathUserState over the fixture cache)");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Task 064 (E1c) — from-document ingest: an archived .eml sprk_document becomes
    // a session document the wizard's AI-prepopulate file leg can fetch.
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task IngestFromDocument_WhenArchive_Returns200AndCachesBinaryAndManifest()
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        var emlBytes = Encoding.UTF8.GetBytes("From: a@x.com\r\nSubject: Re Acme\r\n\r\nbody");
        _fx.DataverseMock
            .Setup(d => d.GetDocumentAsync(ArchiveDocumentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = ArchiveDocumentId,
                Name = "Re Acme",
                GraphDriveId = "drive-1",
                GraphItemId = "item-1",
                FileName = "Re Acme.eml",
                IsEmailArchive = true,
                HasFile = true
            });
        _fx.SpeMock
            .Setup(s => s.DownloadFileAsync("drive-1", "item-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream)new MemoryStream(emlBytes));

        var client = _fx.CreateAuthenticatedClient();
        var response = await client.PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document",
            new { documentId = ArchiveDocumentId });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<IngestArchiveResponse>();
        body!.SessionId.Should().Be(TestSessionId);
        body.FileId.Should().NotBeNullOrEmpty();
        body.FileName.Should().Be("Re Acme.eml");

        // The .eml bytes were written to the session document store (the /content GET reads this key).
        _fx.CacheCalls.Should().Contain(c => c.Contains("doc-upload-binary"),
            "the ingested .eml binary must be cached so the wizard's file leg can fetch it");
        // The session manifest gained the ingested file, content-typed as the real email MIME.
        _fx.Sessions.PersistedSession.Should().NotBeNull();
        _fx.Sessions.PersistedSession!.UploadedFiles.Should().ContainSingle();
        _fx.Sessions.PersistedSession.UploadedFiles![0].ContentType.Should().Be("message/rfc822");
    }

    [Fact]
    public async Task IngestFromDocument_WhenArchivePointerNamesAContainerTheDocumentMayNotUse_Returns409AndNeverDownloads()
    {
        // unified-access-control-r2 task 166 r1 (owner round 21 item 1b): a caller who may read the archive row still
        // must not get bytes the row's pointer names in a container this environment does not own.
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.DataverseMock
            .Setup(d => d.GetDocumentAsync(ArchiveDocumentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = ArchiveDocumentId,
                Name = "Re Acme",
                GraphDriveId = "b!another-customers-container",
                GraphItemId = "item-1",
                FileName = "Re Acme.eml",
                IsEmailArchive = true,
                HasFile = true
            });

        var client = _fx.CreateAuthenticatedClient();
        var response = await client.PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document",
            new { documentId = ArchiveDocumentId });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().Should().Be("document_storage_unverified");
        _fx.SpeMock.Verify(
            s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "an unverified pointer must never be followed app-only");
    }

    [Fact]
    public async Task IngestFromDocument_WhenTheRowsItemWasUploadedBySomeoneElse_Returns409AndNeverDownloads()
    {
        // unified-access-control-r2 task 166 r2 (owner round 23 item 1): the r1 check looked at the DRIVE only, so a
        // Write holder could re-point sprk_graphitemid at any item in an accepted container. The item the route is
        // about to download must be one the row's creator uploaded — asked about the exact (drive, item) it follows.
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.DataverseMock
            .Setup(d => d.GetDocumentAsync(ArchiveDocumentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = ArchiveDocumentId,
                Name = "Re Acme",
                GraphDriveId = ChatDocumentEndpointsTestFixture.ArchiveBusinessUnitContainer,
                GraphItemId = "item-someone-elses",
                FileName = "Re Acme.eml",
                IsEmailArchive = true,
                HasFile = true
            });
        _fx.PointerWorld.Items[(ChatDocumentEndpointsTestFixture.ArchiveBusinessUnitContainer, "item-someone-elses")] =
            new Sprk.Bff.Api.Models.SpeItemCreator("payroll.xlsx", Guid.NewGuid().ToString("D"), null);

        var client = _fx.CreateAuthenticatedClient();
        var response = await client.PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document",
            new { documentId = ArchiveDocumentId });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().Should().Be("document_storage_unverified");
        _fx.SpeMock.Verify(
            s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "an item the row's creator did not upload must never be followed app-only");
    }

    /// <summary>A real sprk_document id: the ingest verifies the pointer of the row it names (task 166 r1).</summary>
    private static readonly string ArchiveDocumentId = "0e0e0e0e-0000-4000-8000-000000000166";

    [Fact]
    public async Task IngestFromDocument_WhenDocumentMissing_ReturnsNotFound()
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.DataverseMock
            .Setup(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DocumentEntity?)null);

        var client = _fx.CreateAuthenticatedClient();
        var response = await client.PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document",
            new { documentId = "missing" });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task IngestFromDocument_WhenNotEmailArchive_Returns422()
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.DataverseMock
            .Setup(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = "not-archive",
                Name = "contract",
                GraphDriveId = "d",
                GraphItemId = "i",
                FileName = "contract.pdf",
                IsEmailArchive = false,
                HasFile = true
            });

        var client = _fx.CreateAuthenticatedClient();
        var response = await client.PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document",
            new { documentId = "not-archive" });

        response.StatusCode.Should().Be((HttpStatusCode)422);
    }

    [Theory]
    [InlineData(false, null, HttpStatusCode.OK)]
    [InlineData(true, null, HttpStatusCode.NotFound)]
    [InlineData(true, "session write", HttpStatusCode.NotFound)]
    [InlineData(true, "durable store", HttpStatusCode.NotFound)]
    public async Task IngestFromDocument_WhenCommunicationId_ResolvesArchive_AndIsKeptUnlessTheSessionIsDeletedMeanwhile(
        bool deletedMeanwhile, string? failure, HttpStatusCode expected)
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.Sessions.DeletedMeanwhile = deletedMeanwhile && failure is null;
        _fx.Sessions.WriteFault = failure == "session write" ? new TimeoutException() : null;
        _fx.DurableBlobs.FailNextWrite = failure == "durable store";
        await using var deleted = failure is null ? null : await _fx.MarkDeletedAsync(TestTenantId, TestSessionId);
        var commId = Guid.NewGuid();
        var emlBytes = Encoding.UTF8.GetBytes("From: a@x.com\r\nSubject: Re Acme\r\n\r\nbody");
        _fx.DataverseMock
            .Setup(d => d.GetEmailArchiveByCommunicationAsync(commId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = ArchiveDocumentId,
                Name = "Re Acme",
                GraphDriveId = "drive-1",
                GraphItemId = "item-1",
                FileName = "Re Acme.eml",
                IsEmailArchive = true,
                HasFile = true
            });
        _fx.SpeMock
            .Setup(s => s.DownloadFileAsync("drive-1", "item-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream)new MemoryStream(emlBytes));

        var client = _fx.CreateAuthenticatedClient();
        var response = await client.PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document",
            new { communicationId = commId.ToString() });

        response.StatusCode.Should().Be(expected);
        if (deletedMeanwhile)
        {
            await ShouldHaveKeptNothingAsync(response);
            return;
        }

        var body = await response.Content.ReadFromJsonAsync<IngestArchiveResponse>();
        body!.FileName.Should().Be("Re Acme.eml");
        _fx.Sessions.PersistedSession!.UploadedFiles.Should().ContainSingle();
    }

    [Fact]
    public async Task IngestFromDocument_WhenCommunicationHasNoArchive_ReturnsNotFound()
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.DataverseMock
            .Setup(d => d.GetEmailArchiveByCommunicationAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DocumentEntity?)null);

        var client = _fx.CreateAuthenticatedClient();
        var response = await client.PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document",
            new { communicationId = Guid.NewGuid().ToString() });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task IngestFromDocument_WhenCallerLacksReadAccess_ReturnsForbidden()
    {
        _fx.Reset();
        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.DataverseMock
            .Setup(d => d.GetDocumentAsync(ArchiveDocumentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = ArchiveDocumentId,
                Name = "Re Acme",
                GraphDriveId = "drive-1",
                GraphItemId = "item-1",
                FileName = "Re Acme.eml",
                IsEmailArchive = true,
                HasFile = true
            });
        // Caller is NOT authorized to read this archive document → 403, and the .eml is NEVER downloaded.
        _fx.AuthzMock
            .Setup(a => a.AuthorizeAsync(It.IsAny<AuthorizationContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Spaarke.Core.Auth.AuthorizationResult { IsAllowed = false, ReasonCode = "sdap.access.denied", RuleName = "Test" });

        var client = _fx.CreateAuthenticatedClient();
        var response = await client.PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document",
            new { documentId = ArchiveDocumentId });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fx.SpeMock.Verify(
            s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "an unauthorized caller must never trigger the app-only SPE download of the .eml");
    }

    // ─── Task 188 round 4a: THE external document narrowing on the archive ingest ──────────────────────────

    /// <summary>Arranges an ingestable archive the caller may Read, and returns its id after seeding <paramref name="case"/>.</summary>
    private Guid ArrangeArchive(string @case)
    {
        var world = _fx.World;
        var id = Guid.NewGuid();
        switch (@case)
        {
            case "own-restricted":
                world.Document(id, permission: 100000002);
                break;
            case "internal-only-communication":
                var communication = Guid.NewGuid();
                var thread = Guid.NewGuid();
                world.Thread(thread, 100000000);
                world.Communication(communication, internalOnly: true, thread);
                world.Document(id, communication: communication);
                break;
            case "restricted-parent":
                world.Document(id, parent: world.Document(Guid.NewGuid(), permission: 100000002));
                break;
            case "narrowing-fault":
                world.Document(id);
                world.Faults["sprk_documents"] = HttpStatusCode.ServiceUnavailable;
                break;
            case "lookup-fault":
                _fx.CallerMode = Sprk.Bff.Api.Tests.AccessControl.NarrowingCallerMode.LookupFault;
                world.Document(id, permission: 100000002);
                break;
            case "visible":
                world.Document(id);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(@case), @case, null);
        }

        _fx.Sessions.Session = BuildSession(TestSessionId, uploadedFiles: null);
        _fx.DataverseMock
            .Setup(d => d.GetDocumentAsync(id.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = id.ToString(),
                Name = "Re Acme",
                GraphDriveId = "drive-1",
                GraphItemId = "item-1",
                FileName = "Re Acme.eml",
                IsEmailArchive = true,
                HasFile = true
            });
        _fx.SpeMock
            .Setup(s => s.DownloadFileAsync("drive-1", "item-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes("From: a@x.com\r\n\r\nbody")));
        return id;
    }

    [Theory(DisplayName = "Task 188 r4a: an external caller is refused the ingest of an archive the narrowing hides (403, never downloaded)")]
    [InlineData("own-restricted")]
    [InlineData("internal-only-communication")]
    [InlineData("restricted-parent")]
    [InlineData("narrowing-fault")]
    [InlineData("lookup-fault")]
    public async Task IngestFromDocument_ExternalCaller_HiddenArchive_IsRefusedAndNeverDownloaded(string @case)
    {
        _fx.Reset();
        _fx.CallerMode = Sprk.Bff.Api.Tests.AccessControl.NarrowingCallerMode.External;
        var id = ArrangeArchive(@case);

        var response = await _fx.CreateAuthenticatedClient().PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document", new { documentId = id });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain("sdap.access.deny.insufficient_rights",
            "a hidden archive is refused with the same deny shape as no Read");
        _fx.SpeMock.Verify(
            s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName = "Task 188 r4a: must not fire — an internal user ingests a Restricted archive; an external caller a visible one")]
    [InlineData(Sprk.Bff.Api.Tests.AccessControl.NarrowingCallerMode.Internal, "own-restricted", 0)]
    [InlineData(Sprk.Bff.Api.Tests.AccessControl.NarrowingCallerMode.External, "visible", 1)]
    public async Task IngestFromDocument_MustNotFire(Sprk.Bff.Api.Tests.AccessControl.NarrowingCallerMode mode, string @case, int narrowingCalls)
    {
        _fx.Reset();
        _fx.CallerMode = mode;
        var id = ArrangeArchive(@case);

        var response = await _fx.CreateAuthenticatedClient().PostAsJsonAsync(
            $"/api/ai/chat/sessions/{TestSessionId}/documents/from-document", new { documentId = id });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _fx.World.Calls.Should().Be(narrowingCalls);
    }

    // ─── Helpers ───────────────────────────────────────────────────────────────

    private static ChatSession BuildSession(string sessionId, IReadOnlyList<ChatSessionFile>? uploadedFiles)
        => new(
            SessionId: sessionId,
            TenantId: TestTenantId,
            DocumentId: null,
            PlaybookId: null,
            CreatedAt: DateTimeOffset.UtcNow,
            LastActivity: DateTimeOffset.UtcNow,
            Messages: Array.Empty<ChatMessage>(),
            HostContext: null,
            AdditionalDocumentIds: null,
            UploadedFiles: uploadedFiles)
        { OwnerOid = TestSessionOwner.Oid };

    private static MultipartFormDataContent BuildMultipartForm(string filename, string content)
    {
        // Build a multipart payload with a single "file" field. ContentType: application/pdf
        // so the existing extension/MIME validators in the endpoint accept it.
        var form = new MultipartFormDataContent();
        var bytes = Encoding.UTF8.GetBytes(content);
        var byteContent = new ByteArrayContent(bytes);
        byteContent.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        form.Add(byteContent, "file", filename);
        return form;
    }
}

/// <summary>
/// Test fixture for <see cref="ChatDocumentEndpointsContractTests"/>. Hosts a minimal
/// <see cref="WebApplication"/> mapping only <c>MapChatDocumentEndpoints()</c> with
/// test-double dependencies — no production-config matrix wired in.
/// </summary>
public sealed class ChatDocumentEndpointsTestFixture : IAsyncLifetime, IDisposable
{
    public TestableChatSessionManagerForUpload Sessions { get; }

    /// <summary>The signal that has the search chunks of a session removed.</summary>
    public Mock<ISessionFilesCleanupSignal> CleanupSignal { get; } = new();

    /// <summary>The prompt check of a file's text; switched off when null.</summary>
    public FakeFileCheck? FileCheck { get; set; }

    /// <summary>The telemetry events of the upload pipeline.</summary>
    public Mock<Sprk.Bff.Api.Services.Ai.Telemetry.IContextEventEmitter> ContextEvents { get; } = new();

    /// <summary>Takes the place of the production Null-Object event rules when set.</summary>
    public Sprk.Bff.Api.Services.Ai.EventRules.IEventRulesService? EventRules { get; set; }

    /// <summary>The resource and id of every cache entry written.</summary>
    public IReadOnlyList<(string Resource, string Id)> CacheWrites => _recordingCache.Written;
    public Mock<ITextExtractor> TextExtractorMock { get; } = new();
    public Mock<IAiAuthorizationService> AuthMock { get; } = new();
    public Mock<SearchIndexClient> SearchIndexClientMock { get; } = new();
    public Mock<SearchClient> SessionFilesSearchClientMock { get; } = new();
    public Mock<IRagService> RagServiceMock { get; } = new();
    public Mock<ITextChunkingService> ChunkingServiceMock { get; } = new();
    public Mock<IOpenAiClient> OpenAiClientMock { get; } = new();
    // task 064 (E1c): the from-document ingest endpoint resolves a sprk_document → SPE pointers
    // (IDocumentDataverseService) and downloads the .eml (SpeFileStore). Both mockable so the
    // contract tests exercise the happy / not-found / not-archive branches deterministically.
    /// <summary>The business-unit container the ingest tests' archive pointers name (task 166 r1 pointer check).</summary>
    public const string ArchiveBusinessUnitContainer = "drive-1";

    /// <summary>
    /// The document-pointer world behind the REAL resolver (task 166 r2): "drive-1" is the root business unit's
    /// container, and every item was uploaded by the document's creator unless a test records otherwise in
    /// <see cref="TestRecordContainerResolver.DocumentPointerWorld.Items"/> (read live, so a per-test entry applies).
    /// </summary>
    internal TestRecordContainerResolver.DocumentPointerWorld PointerWorld { get; } =
        new() { RootClaims = c => c == ArchiveBusinessUnitContainer };

    public Mock<IDocumentDataverseService> DataverseMock { get; } = new();
    public Mock<SpeFileStore> SpeMock { get; } = BuildSpeMock();
    // task 064 (E1c): the from-document ingest endpoint applies per-document authorization
    // (mirrors eml-render's DocumentAuthorizationFilter). Default: allow; the 403 test flips it.
    public Mock<IAuthorizationService> AuthzMock { get; } = new();

    /// <summary>Task 188 round 4a: who the caller is for THE external document narrowing (reset to internal).</summary>
    internal Sprk.Bff.Api.Tests.AccessControl.NarrowingCallerMode CallerMode { get; set; } = Sprk.Bff.Api.Tests.AccessControl.NarrowingCallerMode.Internal;

    /// <summary>Task 188 round 4a: the app-only world THE external document narrowing reads (replaced on reset).</summary>
    internal Sprk.Bff.Api.Tests.Services.Ai.Handlers.AppOnlyDocumentWorld World { get; private set; } = new();
    public List<string> CacheCalls { get; } = new();

    /// <summary>
    /// spaarkeai-compose-r8 FR-B01 (task 060) — the blob boundary behind
    /// <see cref="SessionFileBlobStore"/>. Keyed by the exact blob name the PRODUCTION store computes,
    /// so the seam tests in <c>tests/integration/seam/Ai/SessionDurableFileStoreSeamTests.cs</c> observe
    /// real reachability rather than an assertion about a path string.
    /// </summary>
    internal InMemorySessionFileBlobGateway DurableBlobs { get; } = new();

    /// <summary>
    /// The store under test, built over <see cref="DurableBlobs"/>. Registered unconditionally, exactly
    /// as <c>AiPersistenceModule</c> registers it in production (ADR-032 P1) — this fixture would fail
    /// to start if the endpoint's new parameter were ever left unresolvable.
    /// </summary>
    public SessionFileBlobStore DurableFileStore { get; }

    /// <summary>Per-test control over the authenticated caller's tenant (see <see cref="UploadFakeAuthOptions"/>).</summary>
    public UploadFakeAuthOptions Auth { get; } = new(includeTid: true);

    /// <summary>
    /// The very <see cref="ITenantCache"/> the upload endpoint writes its four <c>doc-upload-*</c>
    /// entries into (a real in-memory store behind <see cref="RecordingTenantCache"/>).
    /// </summary>
    /// <remarks>
    /// Exposed by spaarkeai-compose-r8 task 063 so the erasure seam can run against the entries a REAL
    /// upload produced. That is the only way to pin the property that matters: the eraser composes the
    /// same cache key the writer did. Two independently-written key expressions that differ by one
    /// character produce an erasure that removes nothing and reports success — with no exception, no
    /// count and no log line to contradict it.
    /// </remarks>
    public ITenantCache Cache => _recordingCache;

    public ChatDocumentEndpointsTestFixture()
    {
        DurableFileStore = new SessionFileBlobStore(
            DurableBlobs, Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionFileBlobStore>.Instance);
        _recordingCache = new RecordingTenantCache(CacheCalls);
        Sessions = new TestableChatSessionManagerForUpload(_recordingCache, CleanupSignal.Object, DurableFileStore);
    }

    /// <summary>
    /// Build a loose <see cref="SpeFileStore"/> mock (concrete facade with a null-checking ctor —
    /// the established idiom, cf. <c>CommunicationServiceArchiveEmbedTests.BuildSpeMock</c>).
    /// <c>DownloadFileAsync</c> is virtual; per-test setup supplies the .eml bytes.
    /// </summary>
    private static Mock<SpeFileStore> BuildSpeMock()
    {
        var gcf = Mock.Of<IGraphClientFactory>();
        var containerOps = new ContainerOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<ContainerOperations>>());
        var driveItemOps = new DriveItemOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<DriveItemOperations>>());
        var uploadMgr = new UploadSessionManager(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>());
        var userOps = new UserOperations(gcf, Mock.Of<ILogger<UserOperations>>());
        return new Mock<SpeFileStore>(MockBehavior.Loose, containerOps, driveItemOps, uploadMgr, userOps, null!);
    }

    private WebApplication? _app;
    private readonly RecordingTenantCache _recordingCache;

    public async Task InitializeAsync()
    {
        ConfigureDefaults();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing"
        });

        builder.Logging.ClearProviders();

        // Auth — single scheme that succeeds on Authorization: Bearer ... with tid claim.
        builder.Services
            .AddSingleton(Auth)
            .AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = UploadFakeAuthHandler.SchemeName;
                o.DefaultChallengeScheme = UploadFakeAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, UploadFakeAuthHandler>(
                UploadFakeAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();

        // Rate-limit policy used by AddAiAuthorizationFilter consumers — register no-op.
        builder.Services.AddRateLimiter(opt =>
        {
            opt.AddPolicy("ai-upload", _ =>
                System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("ai-upload-test"));
            opt.AddPolicy("ai-persist", _ =>
                System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("ai-persist-test"));
            // FR-P1-03 (task 022) — the document_uploaded event route shares the ai-context policy.
            opt.AddPolicy("ai-context", _ =>
                System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("ai-context-test"));
        });

        builder.Services.AddProblemDetails();

        // Test-double dependencies for the endpoint handler.
        // Wave 6 task 013 migrated ChatDocumentEndpoints from IDistributedCache to ITenantCache;
        // the fixture now records resource names via RecordingTenantCache for back-compat
        // assertions (see Upload_Success_StillWritesLegacyRedisKeys_ForBackCompat).
        builder.Services.AddSingleton<ITenantCache>(_recordingCache);
        builder.Services.AddSingleton<ChatSessionManager>(Sessions);
        builder.Services.AddSingleton<ITextExtractor>(TextExtractorMock.Object);
        builder.Services.AddSingleton(AuthMock.Object);

        // spaarkeai-compose-r8 FR-B01 (task 060) — the durable byte store is a REQUIRED handler
        // parameter on both upload paths. Registered unconditionally here for the same reason
        // AiPersistenceModule registers it unconditionally in production (ADR-032 P1): the endpoints
        // map unconditionally, so a missing registration aborts endpoint metadata generation.
        builder.Services.AddSingleton(DurableFileStore);

        // RagIndexingPipeline — sealed concrete; build a real instance with mocked
        // dependencies. The pipeline writes through SearchIndexClient.GetSearchClient(...)
        // and the configured options below.
        SearchIndexClientMock
            .Setup(x => x.GetSearchClient(It.IsAny<string>()))
            .Returns(SessionFilesSearchClientMock.Object);
        builder.Services.AddSingleton(SearchIndexClientMock.Object);
        builder.Services.AddSingleton(RagServiceMock.Object);
        builder.Services.AddSingleton(ChunkingServiceMock.Object);
        builder.Services.AddSingleton(OpenAiClientMock.Object);
        builder.Services.AddSingleton<IOptions<AiSearchOptions>>(
            Options.Create(new AiSearchOptions
            {
                DiscoveryIndexName = "test-discovery",
                KnowledgeIndexName = "test-knowledge",
                SessionFilesIndexName = "test-session-files"
            }));
        builder.Services.AddSingleton<RagIndexingPipeline>();
        builder.Services.AddScoped(sp => FakeFileCheck.Build(
            FileCheck, Sessions, rehydration: null, sp.GetRequiredService<RagIndexingPipeline>(), _recordingCache, on: FileCheck is not null));

        // SpeFileStore is needed by PersistDocumentAsync + the task-064 from-document ingest;
        // register the mockable facade (DownloadFileAsync setup per-test). Not exercised by upload tests.
        builder.Services.AddSingleton<Sprk.Bff.Api.Infrastructure.Graph.SpeFileStore>(SpeMock.Object);

        // unified-access-control-r2 task 166 r1 (owner round 21 item 1b): the ingest follows the archive row's pointer
        // as the application, so it verifies the pointer's container first. "drive-1" is a business-unit container of
        // this test environment; any other container is not.
        builder.Services.AddSingleton(PointerWorld.Build());

        // task 064 (E1c): the from-document ingest endpoint resolves the sprk_document via
        // IDocumentDataverseService — register the mock so the ingest contract tests drive it.
        builder.Services.AddSingleton<IDocumentDataverseService>(DataverseMock.Object);

        // task 064 (E1c): per-document authorization mock (endpoint injects IAuthorizationService).
        builder.Services.AddSingleton<IAuthorizationService>(AuthzMock.Object);

        // unified-access-control-r2 task 188 round 4a: THE external document narrowing on the archive ingest. The caller is
        // a resolved internal systemuser unless a test states otherwise (IngestFromDocument_ExternalCaller_*).
        Sprk.Bff.Api.Tests.TestInfrastructure.StatedNarrowingCaller.AddStatedNarrowingCaller(builder.Services, () => CallerMode, () => World);

        // IPostUploadIndexingEnqueuer is needed by PersistDocumentAsync (Phase 3a — sync OBO
        // post-upload indexing). Same registration pattern as SpeFileStore above — endpoint
        // parameter binding requires the type to resolve at startup; not exercised by upload tests.
        builder.Services.AddSingleton<Sprk.Bff.Api.Services.Ai.IPostUploadIndexingEnqueuer>(_ =>
            Moq.Mock.Of<Sprk.Bff.Api.Services.Ai.IPostUploadIndexingEnqueuer>());

        // chat-routing-redesign-r1 task 074 — IContextEventEmitter is now a required
        // parameter of UploadDocumentAsync (emits context.upload_started / _indexed / _completed).
        // Register a Loose Moq stub for the fixture. Per-emission assertions live in
        // UploadPipelineTelemetryTests.cs.
        builder.Services.AddSingleton(ContextEvents.Object);

        // FR-P1-03 (ai-architecture-redesign-r1 task 022) — the Event-path routes added to
        // MapChatDocumentEndpoints inject two new services:
        //  - IEventRulesService: register the PRODUCTION Null-Object peer (the compound-OFF
        //    registration) so the fixture exercises the endpoint's real 503 feature-disabled
        //    contract without wiring the full AI graph.
        //  - IEventPathUserState: the REAL implementation over the fixture's recording
        //    ITenantCache — the opt-out roundtrip contract tests exercise it end-to-end.
        builder.Services.AddScoped<Sprk.Bff.Api.Services.Ai.EventRules.NullEventRulesService>();
        builder.Services.AddScoped<Sprk.Bff.Api.Services.Ai.EventRules.IEventRulesService>(sp =>
            EventRules ?? sp.GetRequiredService<Sprk.Bff.Api.Services.Ai.EventRules.NullEventRulesService>());
        builder.Services.AddSingleton<IOptions<Sprk.Bff.Api.Services.Ai.EventRules.EventRulesOptions>>(
            Options.Create(new Sprk.Bff.Api.Services.Ai.EventRules.EventRulesOptions()));
        builder.Services.AddScoped<Sprk.Bff.Api.Services.Ai.EventRules.IEventPathUserState,
            Sprk.Bff.Api.Services.Ai.EventRules.EventPathUserState>();

        builder.WebHost.UseTestServer();
        _app = builder.Build();

        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.UseRateLimiter();

        _app.MapChatDocumentEndpoints();

        await _app.StartAsync();
    }

    public Task DisposeAsync() => _app?.StopAsync() ?? Task.CompletedTask;

    public void Dispose()
    {
        _app?.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public void Reset()
    {
        Sessions.Session = null;
        Sessions.PersistedSession = null;
        Sessions.DeletedMeanwhile = false;
        Sessions.WriteFault = null;
        Sessions.ReadFault = null;
        Sessions.OnWrite = null;
        ContextEvents.Reset();
        EventRules = null;
        FileCheck = null;
        TextExtractorMock.Reset();
        AuthMock.Reset();
        SessionFilesSearchClientMock.Reset();
        RagServiceMock.Reset();
        ChunkingServiceMock.Reset();
        OpenAiClientMock.Reset();
        DataverseMock.Reset();
        SpeMock.Reset();
        AuthzMock.Reset();
        CallerMode = Sprk.Bff.Api.Tests.AccessControl.NarrowingCallerMode.Internal;
        World = new Sprk.Bff.Api.Tests.Services.Ai.Handlers.AppOnlyDocumentWorld();
        CacheCalls.Clear();
        _recordingCache.Written.Clear();
        CleanupSignal.Reset();
        DurableBlobs.Clear();
        PointerWorld.Items.Clear();
        Auth.IncludeTid = true;
        Auth.TenantId = UploadFakeAuthOptions.DefaultTenantId;
        ConfigureDefaults();
    }

    private void ConfigureDefaults()
    {
        // Default text extraction — returns a small valid string for any input.
        TextExtractorMock
            .Setup(t => t.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TextExtractionResult.Succeeded(
                "Stub extracted text content for testing.",
                TextExtractionMethod.DocumentIntelligence));

        // Default per-document authorization — ALLOW (the 403 test overrides to denied).
        AuthzMock
            .Setup(a => a.AuthorizeAsync(It.IsAny<AuthorizationContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Spaarke.Core.Auth.AuthorizationResult { IsAllowed = true, ReasonCode = "sdap.access.granted", RuleName = "Test" });

        // Default auth filter — the filter passes through when no document IDs are
        // present in the request args (the upload endpoint takes sessionId + IFormFile,
        // neither is a Guid). Default mock still returns Authorized for completeness.
        AuthMock
            .Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(),
                It.IsAny<IReadOnlyList<Guid>>(),
                It.IsAny<HttpContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Sprk.Bff.Api.Services.Ai.AuthorizationResult.Authorized(Array.Empty<Guid>()));

        // Default chunking — one small chunk so embedding/upload paths succeed.
        ChunkingServiceMock
            .Setup(c => c.ChunkTextAsync(It.IsAny<string>(),
                It.IsAny<ChunkingOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TextChunk>
            {
                new() { Content = "chunk-content-0", Index = 0, StartPosition = 0, EndPosition = 100 }
            });

        // Default embedding — small 3072-dim vector.
        var embedding = new float[3072];
        OpenAiClientMock
            .Setup(o => o.GenerateEmbeddingAsync(It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReadOnlyMemory<float>(embedding));

        // Default session-files search (delete-stale step) — empty result.
        var emptyResults = SearchModelFactory.SearchResults<KnowledgeDocument>(
            values: new List<SearchResult<KnowledgeDocument>>(),
            totalCount: 0,
            facets: null,
            coverage: null,
            rawResponse: null!);
        SessionFilesSearchClientMock
            .Setup(x => x.SearchAsync<KnowledgeDocument>(
                It.IsAny<string>(), It.IsAny<SearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(emptyResults, null!));

        // Default upload — returns a successful single-document IndexDocumentsResult.
        var successResult = SearchModelFactory.IndexingResult("doc-0_s_0", null, true, 201);
        var indexResults = SearchModelFactory.IndexDocumentsResult(new[] { successResult });
        SessionFilesSearchClientMock
            .Setup(x => x.MergeOrUploadDocumentsAsync(
                It.IsAny<IEnumerable<KnowledgeDocument>>(),
                It.IsAny<IndexDocumentsOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(indexResults, null!));
    }

    /// <summary>Marks the session as deleted until the returned value is disposed.</summary>
    public async Task<IAsyncDisposable> MarkDeletedAsync(string tenantId, string sessionId)
    {
        await DeletedSessionMarker.SetAsync(Cache, tenantId, sessionId, DeletedSessionMarker.RunningDeleteTtl);
        return new Marked(() => DeletedSessionMarker.WithdrawAsync(
            Cache, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, tenantId, sessionId));
    }

    private sealed class Marked(Func<Task> withdraw) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await withdraw();
    }

    public HttpClient CreateAuthenticatedClient()
    {
        var client = _app!.GetTestClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "fake-upload-token");
        return client;
    }
}

/// <summary>
/// Subclass of <see cref="ChatSessionManager"/> that overrides
/// <see cref="ChatSessionManager.GetSessionAsync(string, string, CancellationToken)"/> and
/// <see cref="ChatSessionManager.UpdateSessionCacheAsync(ChatSession, CancellationToken)"/>
/// for in-process testing.
/// </summary>
public sealed class TestableChatSessionManagerForUpload : ChatSessionManager
{
    public TestableChatSessionManagerForUpload(
        ITenantCache cache, ISessionFilesCleanupSignal cleanupSignal, SessionFileBlobStore durableFileStore) : base(
        cache: cache,
        dataverseRepository: Mock.Of<IChatDataverseRepository>(),
        logger: Mock.Of<ILogger<ChatSessionManager>>(),
        persistence: null,
        cleanupSignal: cleanupSignal,
        durableFileStore: durableFileStore)
    {
    }

    public ChatSession? Session { get; set; }
    public ChatSession? PersistedSession { get; set; }

    /// <summary>The session is deleted between the read and the write.</summary>
    public bool DeletedMeanwhile { get; set; }

    /// <summary>What a read of the session that reports faults fails with.</summary>
    public Exception? ReadFault { get; set; }

    /// <summary>What the session write fails with.</summary>
    public Exception? WriteFault { get; set; }

    /// <summary>Runs as the session is written, before the write is taken.</summary>
    public Action<ChatSession>? OnWrite { get; set; }

    public override Task<ChatSession?> GetSessionAsync(
        string tenantId, string sessionId, CancellationToken ct = default)
        => Task.FromResult(Session);

    internal override Task<ChatSession?> GetSessionReportingFaultsAsync(
        string tenantId, string sessionId, CancellationToken ct = default)
        => ReadFault is null ? Task.FromResult(Session) : Task.FromException<ChatSession?>(ReadFault);

    internal override Task UpdateSessionCacheAsync(
        ChatSession session, CancellationToken ct = default, bool awaitCosmosWrite = false)
    {
        if (DeletedMeanwhile)
        {
            return Task.FromException(DeletedSessionMarker.SessionDeleted());
        }

        if (WriteFault is not null)
        {
            return Task.FromException(WriteFault);
        }

        OnWrite?.Invoke(session);
        PersistedSession = session;
        return Task.CompletedTask;
    }
}

/// <summary>
/// Records every cache resource SET so back-compat tests can assert the legacy Redis writes
/// still happen. Wave 6 task 013 migrated <see cref="ChatDocumentEndpoints"/> from
/// <see cref="IDistributedCache"/> to <see cref="ITenantCache"/>; this decorator preserves the
/// existing fixture API by recording the <c>resource</c> argument of each Set call (the
/// post-migration analogue of the legacy raw key prefix).
/// </summary>
public sealed class RecordingTenantCache : ITenantCache
{
    private readonly List<string> _calls;
    private readonly InMemoryTenantCache _inner = new();

    public RecordingTenantCache(List<string> calls) => _calls = calls;

    public List<(string Resource, string Id)> Written { get; } = [];

    public Task<T?> GetAsync<T>(
        string tenantId, string resource, string id, int version,
        string cacheInstance = "default", CancellationToken ct = default)
        => _inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);

    public Task SetAsync<T>(
        string tenantId, string resource, string id, int version,
        T value, TimeSpan? ttl = null,
        string cacheInstance = "default", CancellationToken ct = default)
    {
        _calls.Add(resource);
        Written.Add((resource, id));
        return _inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
    }

    public Task RemoveAsync(
        string tenantId, string resource, string id, int version,
        string cacheInstance = "default", CancellationToken ct = default)
        => _inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);

    public Task<T> GetOrCreateAsync<T>(
        string tenantId, string resource, string id, int version,
        Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null,
        string cacheInstance = "default", CancellationToken ct = default)
        => _inner.GetOrCreateAsync(tenantId, resource, id, version, factory, ttl, cacheInstance, ct);

    public Task<string?> GetStringAsync(
        string tenantId, string resource, string id, int version,
        string cacheInstance = "default", CancellationToken ct = default)
        => _inner.GetStringAsync(tenantId, resource, id, version, cacheInstance, ct);

    public Task SetStringAsync(
        string tenantId, string resource, string id, int version,
        string value, TimeSpan? ttl = null, TimeSpan? slidingExpiration = null,
        string cacheInstance = "default", CancellationToken ct = default)
    {
        _calls.Add(resource);
        Written.Add((resource, id));
        return _inner.SetStringAsync(tenantId, resource, id, version, value, ttl, slidingExpiration, cacheInstance, ct);
    }

    public Task RefreshAsync(
        string tenantId, string resource, string id, int version,
        string cacheInstance = "default", CancellationToken ct = default)
        => _inner.RefreshAsync(tenantId, resource, id, version, cacheInstance, ct);

    public Task SetSlidingAsync<T>(
        string tenantId, string resource, string id, int version,
        T value, TimeSpan slidingExpiration,
        string cacheInstance = "default", CancellationToken ct = default)
    {
        _calls.Add(resource);
        Written.Add((resource, id));
        return _inner.SetSlidingAsync(tenantId, resource, id, version, value, slidingExpiration, cacheInstance, ct);
    }
}

/// <summary>Singleton holder for "include tid claim?" — mutated per-test via fixture.</summary>
public sealed class UploadFakeAuthOptions
{
    /// <summary>
    /// The tenant every existing contract test has always authenticated as. Kept as the default so
    /// adding <see cref="TenantId"/> (task 060, for the two-tenant seam tests) changes no existing behaviour.
    /// </summary>
    public const string DefaultTenantId = "00000000-0000-0000-0000-000000000abc";

    public bool IncludeTid { get; set; }

    /// <summary>
    /// Tenant emitted in the <c>tid</c> claim. Overridable per test so a suite can drive the SAME
    /// endpoint as two different tenants — required to prove tenant isolation through the wire rather
    /// than only at the store's own API.
    /// </summary>
    public string TenantId { get; set; } = DefaultTenantId;

    public UploadFakeAuthOptions(bool includeTid) => IncludeTid = includeTid;
}

/// <summary>Bearer-presence auth handler for the in-process WebApplication test fixture.</summary>
public sealed class UploadFakeAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "UploadFakeAuth";
    private readonly UploadFakeAuthOptions _opts;

    public UploadFakeAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        UploadFakeAuthOptions opts)
        : base(options, logger, encoder)
    {
        _opts = opts;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.ContainsKey("Authorization"))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var authHeader = Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(authHeader))
        {
            return Task.FromResult(AuthenticateResult.Fail("Empty Authorization header"));
        }

        var claims = new List<Claim>
        {
            new("oid", "00000000-0000-0000-0000-000000000aaa"),
            new(System.Security.Claims.ClaimTypes.NameIdentifier, "00000000-0000-0000-0000-000000000aaa"),
            new(System.Security.Claims.ClaimTypes.Name, "Upload Endpoint Test User"),
        };

        if (_opts.IncludeTid)
        {
            claims.Add(new Claim("tid", _opts.TenantId));
        }

        var identity = new ClaimsIdentity(claims, SchemeName);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, SchemeName);

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
