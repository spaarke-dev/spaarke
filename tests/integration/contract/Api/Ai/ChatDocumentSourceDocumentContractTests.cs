using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Ai;

/// <summary>
/// <c>POST /api/ai/chat/sessions/{sessionId}/documents</c> with <c>sourceDocumentId</c>: a stored document has one entry
/// in a session however often it is sent.
/// </summary>
public class ChatDocumentSourceDocumentContractTests : IClassFixture<ChatDocumentEndpointsTestFixture>
{
    private const string TenantId = "00000000-0000-0000-0000-000000000abc";
    private const string SessionId = "11111111-2222-3333-4444-555555555555";
    private const string Lease = "The rent is due monthly.";
    private const string AmendedLease = "The rent is due weekly.";
    private const string Item = "drive-item-lease";

    private readonly ChatDocumentEndpointsTestFixture _fx;

    /// <summary>The chunk ids the session-files index holds.</summary>
    private readonly HashSet<string> _chunks = new(StringComparer.Ordinal);

    private bool _failChunkWrite;
    private bool _failChunkDelete;
    private bool _refuseChunks;

    /// <summary>A search does not find what the index was sent a moment ago.</summary>
    private bool _searchLags;

    public ChatDocumentSourceDocumentContractTests(ChatDocumentEndpointsTestFixture fx)
    {
        _fx = fx;
        _fx.Reset();
        _fx.Sessions.Session = new ChatSession(
            SessionId, TenantId, DocumentId: null, PlaybookId: null, CreatedAt: DateTimeOffset.UtcNow,
            LastActivity: DateTimeOffset.UtcNow, Messages: Array.Empty<ChatMessage>())
        { OwnerOid = TestSessionOwner.Oid };
        UseInMemoryIndex();
    }

    [Theory]
    [InlineData("%PDF first copy", "%PDF first copy")]
    [InlineData("%PDF first copy", "%PDF the same text in other bytes")]
    public async Task ADocumentSentAgainWithTheSameText_KeepsOneEntryUnderItsId_AndIsStoredAgain(string first, string second)
    {
        var sent = await SendAsync(Lease, Item, first);
        var fileId = sent.DocumentId;
        sent.AlreadyInSession.Should().BeFalse();
        Change(entry => entry with { ClassifiedDocType = "lease", ClassifiedConfidence = 0.9, SummaryText = "A lease." });
        await _fx.DurableFileStore.DeleteAsync(TenantId, SessionId, fileId);
        _chunks.Clear();
        _fx.CacheCalls.Clear();

        var again = await SendAsync(Lease, Item, second);

        again.DocumentId.Should().Be(fileId);
        again.AlreadyInSession.Should().BeTrue();
        var entry = Files().Should().ContainSingle().Subject;
        entry.FileId.Should().Be(fileId);
        entry.SourceDocumentId.Should().Be(Item);
        entry.ContentHash.Should().Be(Sha256(Lease));
        entry.ClassifiedDocType.Should().Be("lease");
        entry.ClassifiedConfidence.Should().Be(0.9);
        entry.SummaryText.Should().Be("A lease.");
        entry.SizeBytes.Should().Be(Encoding.UTF8.GetByteCount(second));
        entry.ExtractedText.Should().Be(Lease);
        (await DurableTextAsync(fileId)).Should().Be(second);
        _chunks.Should().Equal($"{fileId}_s_0");
        _fx.CacheCalls.Should().Contain(["doc-upload-text", "doc-upload-binary", "doc-upload-meta"]);
        _fx.Sessions.Session!.ActiveDocument!.SessionFileId.Should().Be(fileId);
        _fx.ContextEvents.Verify(e => e.UploadStarted(It.IsAny<Guid?>(), fileId, It.IsAny<string>(), It.IsAny<long>(), TenantId), Times.Exactly(2));
    }

    [Fact]
    public async Task ADocumentSentAgainWithOtherText_TakesThePlaceOfTheOlderFile_WhoseChunksGoAfterTheSave()
    {
        var older = (await SendAsync(Lease, Item)).DocumentId;
        await SendAsync("A side letter.", source: null);
        var olderChunksKeptAtTheSave = false;
        _fx.Sessions.OnWrite = _ => olderChunksKeptAtTheSave = _chunks.Contains($"{older}_s_0");

        var sent = await SendAsync(AmendedLease, Item);

        olderChunksKeptAtTheSave.Should().BeTrue();
        sent.DocumentId.Should().NotBe(older);
        sent.AlreadyInSession.Should().BeFalse();
        Files().Select(f => f.FileId).Should().HaveCount(2).And.StartWith(sent.DocumentId).And.NotContain(older);
        _chunks.Should().NotContain($"{older}_s_0").And.Contain($"{sent.DocumentId}_s_0");
        (await DurableTextAsync(older)).Should().Be(Lease);
        (await CachedAsync(older)).Should().BeTrue();
        (await CachedAsync(sent.DocumentId)).Should().BeTrue();
    }

    [Fact]
    public async Task ARefreshThatOverlapsAReplacement_LeavesTheNewerFileListedWithAllItsCopies()
    {
        var older = (await SendAsync(Lease, Item)).DocumentId;
        var beforeTheReplacement = _fx.Sessions.Session!;
        var newer = (await SendAsync(AmendedLease, Item)).DocumentId;
        var afterTheReplacement = _fx.Sessions.Session!;
        _fx.Sessions.Session = beforeTheReplacement;

        // The refresh reads the session before the replacement is saved, and saves after it.
        var refreshed = await SendAsync(Lease, Item, whileItIsRead: () => _fx.Sessions.Session = afterTheReplacement);

        refreshed.DocumentId.Should().Be(newer);
        refreshed.AlreadyInSession.Should().BeTrue();
        Files().Should().ContainSingle().Which.FileId.Should().Be(newer);
        _fx.Sessions.Session!.ActiveDocument!.SessionFileId.Should().Be(newer);
        (await DurableTextAsync(newer)).Should().Be(AmendedLease);
        (await CachedAsync(newer)).Should().BeTrue();
        _chunks.Should().Equal($"{newer}_s_0").And.NotContain($"{older}_s_0");
    }

    [Fact]
    public async Task TheAnswerSaysClassified_OnlyForAHeldDocumentWhoseEntryHasAType()
    {
        (await SendAsync(Lease, Item)).Body.TryGetProperty("classified", out _).Should().BeFalse();
        var unclassified = await SendAsync(Lease, Item);
        unclassified.AlreadyInSession.Should().BeTrue();
        unclassified.Body.TryGetProperty("classified", out _).Should().BeFalse();
        Change(entry => entry with { ClassifiedDocType = "lease" });

        var classified = await SendAsync(Lease, Item);
        var amended = await SendAsync(AmendedLease, Item);

        classified.Body.GetProperty("classified").GetBoolean().Should().BeTrue();
        amended.Body.TryGetProperty("classified", out _).Should().BeFalse();
    }

    [Fact]
    public async Task ARefreshWhoseChunkWriteFails_LeavesTheEarlierChunks()
    {
        var fileId = (await SendAsync(Lease, Item)).DocumentId;
        _failChunkWrite = true;

        var again = await SendAsync(Lease, Item);

        again.DocumentId.Should().Be(fileId);
        Files().Should().ContainSingle().Which.FileId.Should().Be(fileId);
        _chunks.Should().Equal($"{fileId}_s_0");
    }

    [Fact]
    public async Task ARefreshThatIsRefused_LeavesTheCopiesOfTheEntry()
    {
        var fileId = (await SendAsync(Lease, Item)).DocumentId;
        _fx.Sessions.ReadFault = new TimeoutException();

        using var refused = await PostAsync(Lease, Item);

        refused.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await DurableTextAsync(fileId)).Should().Be(Lease);
        (await CachedAsync(fileId)).Should().BeTrue();
        _chunks.Should().Equal($"{fileId}_s_0");
    }

    [Fact]
    public async Task AFileWhoseChunksTheIndexRefuses_IsNotReportedAsAdded()
    {
        _refuseChunks = true;

        using var refused = await PostAsync(Lease, Item);

        refused.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be("session.file-not-added");
        _fx.Sessions.PersistedSession.Should().BeNull();
    }

    [Fact]
    public async Task ARefreshWhoseChunksTheIndexRefuses_StillMakesTheDocumentTheActiveOne()
    {
        var lease = (await SendAsync(Lease, Item)).DocumentId;
        await SendAsync("A side letter.", source: null);
        _refuseChunks = true;

        (await SendAsync(Lease, Item)).DocumentId.Should().Be(lease);

        _fx.Sessions.Session!.ActiveDocument!.SessionFileId.Should().Be(lease);
        _chunks.Should().Contain($"{lease}_s_0");
    }

    [Fact]
    public async Task ARefreshThatFails_AfterANewerFileTookItsPlace_IsNotReportedAsInTheSession()
    {
        await SendAsync(Lease, Item);
        var beforeTheReplacement = _fx.Sessions.Session!;
        var newer = (await SendAsync(AmendedLease, Item)).DocumentId;
        var afterTheReplacement = _fx.Sessions.Session!;
        _fx.Sessions.Session = beforeTheReplacement;
        _failChunkWrite = true;

        using var refused = await PostAsync(Lease, Item, whileItIsRead: () => _fx.Sessions.Session = afterTheReplacement);

        refused.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        Files().Should().ContainSingle().Which.FileId.Should().Be(newer);
    }

    [Fact]
    public async Task AFileThatIsRefusedAfterItWasIndexed_LeavesNoSearchChunks()
    {
        var other = (await SendAsync(Lease, Item)).DocumentId;
        _searchLags = true;
        _fx.Sessions.ReadFault = new TimeoutException();

        using var refused = await PostAsync("A side letter.", source: null);

        refused.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        _fx.SessionFilesSearchClientMock.Verify(c => c.MergeOrUploadDocumentsAsync(
            It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<IndexDocumentsOptions>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _chunks.Should().Equal($"{other}_s_0");
    }

    [Fact]
    public async Task WhenTheSaveFails_TheOlderFileStaysAsItWas()
    {
        var older = (await SendAsync(Lease, Item)).DocumentId;
        _fx.Sessions.WriteFault = new TimeoutException();

        using var refused = await PostAsync(AmendedLease, Item);

        refused.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        Files().Should().ContainSingle().Which.FileId.Should().Be(older);
        (await DurableTextAsync(older)).Should().NotBeNull();
        _chunks.Should().Contain($"{older}_s_0");
        (await CachedAsync(older)).Should().BeTrue();
    }

    [Fact]
    public async Task ARemovalThatFails_DoesNotFailTheUpload()
    {
        var older = (await SendAsync(Lease, Item)).DocumentId;
        _failChunkDelete = true;

        var sent = await SendAsync(AmendedLease, Item);

        Files().Should().ContainSingle().Which.FileId.Should().Be(sent.DocumentId);
        _chunks.Should().Contain([$"{older}_s_0", $"{sent.DocumentId}_s_0"]);
    }

    [Fact]
    public async Task AtTheLimit_ADocumentThatHasAnEntryIsAccepted_AndOneThatHasNoneIsRefused()
    {
        var fileId = (await SendAsync(Lease, Item)).DocumentId;
        var others = Enumerable.Range(1, ChatSession.MaxUploadedFiles - 1)
            .Select(i => new ChatSessionFile($"file-{i}", $"{i}.pdf", "application/pdf", 1, "", DateTimeOffset.UtcNow)
            {
                ContentHash = i == 1 ? Sha256("Attached by hand.") : null,
            });
        _fx.Sessions.Session = _fx.Sessions.Session! with { UploadedFiles = [.. Files(), .. others] };

        (await SendAsync(Lease, Item)).AlreadyInSession.Should().BeTrue();
        var amended = await SendAsync(AmendedLease, Item);
        Files().Should().HaveCount(ChatSession.MaxUploadedFiles);
        Files().Should().Contain(f => f.FileId == amended.DocumentId).And.NotContain(f => f.FileId == fileId);

        _fx.TextExtractorMock.Invocations.Clear();
        foreach (var (text, source) in new[] { ("New.", (string?)"drive-item-other"), ("Attached by hand.", "drive-item-other"), (AmendedLease, null) })
        {
            using var refused = await PostAsync(text, source);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString()
                .Should().Be("summarize.too-many-files");
        }

        _fx.TextExtractorMock.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutASourceDocument_EverySendAddsAnEntry_AndTheAnswerIsAsBefore()
    {
        await SendAsync(Lease, source: null);
        var second = await SendAsync(Lease, source: null);

        Files().Should().HaveCount(2).And.OnlyContain(f => f.SourceDocumentId == null && f.ContentHash == Sha256(Lease));
        Files().Select(f => f.FileId).Should().OnlyHaveUniqueItems();
        second.Body.TryGetProperty("alreadyInSession", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(" ", false)]
    [InlineData("x", true)]
    public async Task ABlankOrOverLongSourceDocument_IsTreatedAsAbsent(string character, bool overLong)
    {
        await SendAsync(Lease, new string(character[0], overLong ? 257 : 3));

        Files().Should().ContainSingle().Which.SourceDocumentId.Should().BeNull();
    }

    [Fact]
    public async Task ASourceDocumentOfTheLongestLength_IsKept()
    {
        await SendAsync(Lease, new string('x', 256));

        Files().Should().ContainSingle().Which.SourceDocumentId.Should().HaveLength(256);
    }

    [Fact]
    public async Task AFileThePersonAttached_IsUnchangedWhenTheStoredDocumentWithTheSameTextIsSent()
    {
        const string attachedBytes = "%PDF the attached bytes";
        var attached = (await SendAsync(Lease, source: null, attachedBytes, name: "from-my-desktop.pdf")).DocumentId;
        var before = Files().Single();

        var sent = await SendAsync(Lease, Item, "%PDF the stored document, in other and longer bytes");

        sent.DocumentId.Should().NotBe(attached);
        sent.AlreadyInSession.Should().BeFalse();
        Files().Should().HaveCount(2);
        var kept = Files().Single(f => f.FileId == attached);
        kept.Should().BeEquivalentTo(before);
        kept.FileName.Should().Be("from-my-desktop.pdf");
        kept.SizeBytes.Should().Be(Encoding.UTF8.GetByteCount(attachedBytes));
        (await DurableTextAsync(attached)).Should().Be(attachedBytes);
        _chunks.Should().Contain($"{attached}_s_0");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADocumentOpenedWhileAnotherIsSent_StaysActive_UnlessItsFileIsReplaced(bool openedIsReplaced)
    {
        var older = (await SendAsync(Lease, Item)).DocumentId;
        var other = (await SendAsync("A side letter.", source: null)).DocumentId;
        var opened = openedIsReplaced ? older : other;

        var sent = await SendAsync(AmendedLease, Item, whileItIsRead: () => _fx.Sessions.Session = _fx.Sessions.Session! with
        {
            ActiveDocument = new ActiveDocumentIdentity(
                Source: ActiveDocumentIdentity.SourceSessionUpload, SessionFileId: opened, FileName: "lease.pdf",
                RegisteredAt: DateTimeOffset.UtcNow.AddMinutes(1)),
        });

        _fx.Sessions.Session!.ActiveDocument!.SessionFileId.Should().Be(openedIsReplaced ? sent.DocumentId : other);
    }

    [Fact]
    public async Task TwoStoredDocumentsWithTheSameName_HaveTwoEntries()
    {
        await SendAsync(Lease, Item);
        await SendAsync(Lease, "drive-item-copy");

        Files().Select(f => f.SourceDocumentId).Should().Equal(Item, "drive-item-copy");
    }

    [Fact]
    public async Task ASendThatEndsAfterAnotherSendOfTheSameDocument_AddsNoSecondEntry_AndKeepsNoCopyOfItsOwn()
    {
        var empty = _fx.Sessions.Session!;
        var first = (await SendAsync(Lease, Item)).DocumentId;
        var afterTheFirst = _fx.Sessions.Session!;
        _fx.Sessions.Session = empty;

        var second = await SendAsync(Lease, Item, whileItIsRead: () => _fx.Sessions.Session = afterTheFirst);

        second.DocumentId.Should().Be(first);
        second.AlreadyInSession.Should().BeTrue();
        Files().Should().ContainSingle().Which.FileId.Should().Be(first);
        _fx.Sessions.Session!.ActiveDocument!.SessionFileId.Should().Be(first);
        _chunks.Should().Equal($"{first}_s_0");
    }

    [Fact]
    public async Task WhenTheMatchedEntryIsGoneAtTheSave_TheFileIsAddedUnderTheIdAlreadyUsed()
    {
        var empty = _fx.Sessions.Session!;
        var fileId = (await SendAsync(Lease, Item)).DocumentId;

        var again = await SendAsync(Lease, Item, whileItIsRead: () => _fx.Sessions.Session = empty);

        again.DocumentId.Should().Be(fileId);
        again.AlreadyInSession.Should().BeFalse();
        Files().Should().ContainSingle().Which.FileId.Should().Be(fileId);
        (await DurableTextAsync(fileId)).Should().NotBeNull();
        _chunks.Should().Equal($"{fileId}_s_0");
    }

    [Fact]
    public void TheSourceDocumentAndContentHash_SurviveTheStoredSessionRoundTrip()
    {
        var file = new ChatSessionFile("file-1", "lease.docx", "text/plain", 3, "file-1_s_0", DateTimeOffset.UnixEpoch)
        {
            SourceDocumentId = Item,
            ContentHash = Sha256(Lease),
            TextCheck = new SessionFileCheck(Sha256(Lease), SessionFileCheckState.Refused),
        };

        var json = JsonSerializer.Serialize(SessionPersistenceService.MapToStored([file]));
        var restored = SessionPersistenceService.MapFromStored(JsonSerializer.Deserialize<List<StoredUploadedFile>>(json)!);

        restored.Should().ContainSingle().Which.Should().BeEquivalentTo(file);
    }

    [Fact]
    public async Task ARefusedText_GoesToNoStore_AndTheFileStaysInTheSession()
    {
        _fx.FileCheck = new FakeFileCheck();

        var fileId = (await SendAsync(Lease + FakeFileCheck.Marker, source: null)).DocumentId;

        var entry = Files().Should().ContainSingle().Subject;
        entry.IsNotUsable.Should().BeTrue();
        entry.ExtractedText.Should().BeNull();
        _chunks.Should().BeEmpty();
        _fx.CacheWrites.Select(w => w.Resource).Should().NotContain("doc-upload-text").And.Contain("doc-upload-binary");
        (await DurableTextAsync(fileId)).Should().NotBeNull();
    }

    [Fact]
    public async Task ATextThatPassed_IsStoredWithItsResult_AndNotCheckedAgainWhenItIsSentAgain()
    {
        _fx.FileCheck = new FakeFileCheck();

        await SendAsync(Lease, Item);
        await SendAsync(Lease, Item);

        _fx.FileCheck.Checked.Should().Equal(Lease);
        var entry = Files().Should().ContainSingle().Subject;
        entry.TextCheck.Should().Be(new SessionFileCheck(Sha256(Lease), SessionFileCheckState.Passed));
        entry.ExtractedText.Should().Be(Lease);
    }

    [Fact]
    public async Task OtherTextOfTheSameDocument_IsCheckedAnew()
    {
        _fx.FileCheck = new FakeFileCheck();
        await SendAsync(Lease, Item);

        await SendAsync(AmendedLease + FakeFileCheck.Marker, Item);

        Files().Should().ContainSingle().Which.IsNotUsable.Should().BeTrue();
        _chunks.Should().BeEmpty();
    }

    [Fact]
    public async Task ADocumentThatIsRefusedWhenItIsSentAgain_LosesWhatWasMadeFromItsText()
    {
        await SendAsync(Lease + FakeFileCheck.Marker, Item);
        Change(entry => entry with { ClassifiedDocType = "lease", SummaryText = "A lease." });
        _chunks.Should().NotBeEmpty();
        _fx.FileCheck = new FakeFileCheck();

        await SendAsync(Lease + FakeFileCheck.Marker, Item);

        Files().Should().ContainSingle().Which.Should().Match<ChatSessionFile>(f =>
            f.IsNotUsable && f.ExtractedText == null && f.SummaryText == null && f.ClassifiedDocType == null);
        _chunks.Should().BeEmpty();
    }

    [Fact]
    public async Task ATextWithoutAnAnswerOfTheCheck_IsStoredWithoutAResult()
    {
        _fx.FileCheck = new FakeFileCheck { Answer = Sprk.Bff.Api.Services.Ai.Safety.PromptShieldResult.FailOpen(1) };

        await SendAsync(Lease, source: null);

        var entry = Files().Should().ContainSingle().Subject;
        entry.ExtractedText.Should().Be(Lease);
        entry.TextCheck.Should().BeNull();
        entry.IsNotUsable.Should().BeFalse();
    }

    [Fact]
    public async Task ATextThatCouldNotBeCheckedInFull_IsStoredNowhere_AndIsNotCheckedAgain()
    {
        var check = new FakeFileCheck { Answer = Sprk.Bff.Api.Services.Ai.Safety.PromptShieldResult.FailOpenInputNotAccepted(1) };
        _fx.FileCheck = check;

        await SendAsync(Lease, source: "doc-1");
        await SendAsync(Lease, source: "doc-1");

        var entry = Files().Should().ContainSingle().Subject;
        entry.TextCheck!.State.Should().Be(SessionFileCheckState.NotInFull);
        entry.IsNotUsable.Should().BeTrue();
        entry.ExtractedText.Should().BeNull();
        _chunks.Should().BeEmpty();
        check.Checked.Should().ContainSingle();
    }

    private sealed record Sent(string DocumentId, bool AlreadyInSession, JsonElement Body);

    /// <summary>Sends a file whose extracted text is <paramref name="text"/>; the next request reads the saved session.</summary>
    private async Task<Sent> SendAsync(
        string text, string? source, string? bytes = null, Action? whileItIsRead = null, string name = "lease.pdf")
    {
        using var response = await PostAsync(text, source, bytes, whileItIsRead, name);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _fx.Sessions.Session = _fx.Sessions.PersistedSession ?? _fx.Sessions.Session;
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new Sent(
            body.GetProperty("documentId").GetString()!,
            body.TryGetProperty("alreadyInSession", out var held) && held.GetBoolean(),
            body);
    }

    private async Task<HttpResponseMessage> PostAsync(
        string text, string? source, string? bytes = null, Action? whileItIsRead = null, string name = "lease.pdf")
    {
        _fx.TextExtractorMock
            .Setup(t => t.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => whileItIsRead?.Invoke())
            .ReturnsAsync(TextExtractionResult.Succeeded(text, TextExtractionMethod.DocumentIntelligence));

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(bytes ?? text));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", name);
        if (source is not null)
        {
            form.Add(new StringContent(source), "sourceDocumentId");
        }

        return await _fx.CreateAuthenticatedClient().PostAsync($"/api/ai/chat/sessions/{SessionId}/documents", form);
    }

    private IReadOnlyList<ChatSessionFile> Files() => _fx.Sessions.Session!.UploadedFiles ?? [];

    private void Change(Func<ChatSessionFile, ChatSessionFile> change)
        => _fx.Sessions.Session = _fx.Sessions.Session! with { UploadedFiles = [.. Files().Select(change)] };

    private async Task<string?> DurableTextAsync(string fileId)
        => (await _fx.DurableFileStore.ReadAsync(TenantId, SessionId, fileId))?.Content.ToString();

    private async Task<bool> CachedAsync(string fileId)
        => await _fx.Cache.GetAsync<JsonElement?>(
            TenantId, SessionUploadCacheKeys.BinaryResource, SessionUploadCacheKeys.CacheId(SessionId, fileId),
            SessionUploadCacheKeys.Version) is not null;

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>A session-files index that holds what is written to it, so that removal can be observed.</summary>
    private void UseInMemoryIndex()
    {
        _fx.SessionFilesSearchClientMock
            .Setup(c => c.MergeOrUploadDocumentsAsync(
                It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<IndexDocumentsOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<KnowledgeDocument> docs, IndexDocumentsOptions _, CancellationToken _) =>
                _failChunkWrite
                    ? throw new RequestFailedException(503, "unavailable")
                    : _refuseChunks
                    ? Response.FromValue(
                        SearchModelFactory.IndexDocumentsResult(docs.Select(d => SearchModelFactory.IndexingResult(d.Id, "refused", false, 422))),
                        null!)
                    : Indexed(docs.Select(d => d.Id).Where(id => _chunks.Add(id) || _chunks.Contains(id)).ToList()));

        _fx.SessionFilesSearchClientMock
            .Setup(c => c.SearchAsync<KnowledgeDocument>(It.IsAny<string>(), It.IsAny<SearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, SearchOptions options, CancellationToken _) =>
            {
                var fileId = Regex.Match(options.Filter!, "documentId eq '([^']+)'").Groups[1].Value;
                var hits = _chunks
                    .Where(id => !_searchLags && id.StartsWith($"{fileId}_s_", StringComparison.Ordinal))
                    .Select(id => SearchModelFactory.SearchResult(new KnowledgeDocument { Id = id }, 1, null))
                    .ToList();
                return Response.FromValue(
                    SearchModelFactory.SearchResults(hits, hits.Count, null, null, null!), null!);
            });

        _fx.SessionFilesSearchClientMock
            .Setup(c => c.DeleteDocumentsAsync(
                "id", It.IsAny<IEnumerable<string>>(), It.IsAny<IndexDocumentsOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IEnumerable<string> ids, IndexDocumentsOptions _, CancellationToken _) =>
                _failChunkDelete
                    ? throw new RequestFailedException(503, "unavailable")
                    : Indexed(ids.Where(_chunks.Remove).ToList()));
    }

    private static Response<IndexDocumentsResult> Indexed(IReadOnlyList<string> ids)
        => Response.FromValue(
            SearchModelFactory.IndexDocumentsResult(ids.Select(id => SearchModelFactory.IndexingResult(id, null, true, 200))),
            null!);
}
