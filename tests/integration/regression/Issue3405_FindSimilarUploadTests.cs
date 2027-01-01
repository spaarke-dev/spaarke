// Regression anchor for GitHub issue #3405. Find Similar's "upload a file" path wrote each upload into the tenant's knowledge index
// as a permanent entry (no chunk numbers, no content, no file id) and handed back its id for GET /related/{documentId}. That route
// only understood stored documents, so the id was refused or answered with an empty graph: the entry was never used, and nothing
// ever removed it.
//
// The upload is now held in the tenant cache for an hour, under a key made of the caller's tenant, the caller's object id and a
// server-generated upload id, and nothing is written to the index. GET /related recognises the caller's own upload and compares
// against it; every other id takes the stored-document check and gets the same answer. Result rows are still authorized one by one.
//
// What is real here: VisualizationService, TenantCache, the visualization filter and handler, and the Azure SDK search client.
// Faked: the HTTP transport under the search client, text extraction, embeddings, Dataverse, and the document access answer.

using System.Net;
using System.Security.Claims;
using System.Text;
using Azure.Core.Pipeline;
using Azure.Search.Documents;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Visualization;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3405_FindSimilarUploadTests
{
    private const string Tenant = "a221a95e-6abc-4434-aecc-e48338a1b2f2";
    private const string OtherTenant = "b332b06f-7bcd-4545-bfdd-f59449b2c3a3";
    private const string Uploader = "11111111-aaaa-4bbb-8ccc-000000000001";
    private const string OtherUser = "22222222-aaaa-4bbb-8ccc-000000000002";

    private static readonly Guid ReadableDocument = Guid.Parse("33333333-0000-4000-8000-000000000003");
    private static readonly Guid UnreadableDocument = Guid.Parse("44444444-0000-4000-8000-000000000004");

    private readonly ClockedCache _store = new();
    private readonly IndexWire _wire = new();
    private readonly Mock<IKnowledgeDeploymentService> _deployment = new(MockBehavior.Strict);
    private readonly Mock<IDocumentDataverseService> _dataverse = new();
    private readonly Mock<ITextExtractor> _extractor = new();
    private readonly Mock<IOpenAiClient> _openAi = new();
    private readonly Mock<IAiAuthorizationService> _access = new();

    public Issue3405_FindSimilarUploadTests()
    {
        _extractor
            .Setup(e => e.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TextExtractionResult.Succeeded("an uploaded agreement", default));
        _openAi
            .Setup(o => o.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new float[] { 0.1f, 0.2f, 0.3f });

        // The caller may read one of the two similar documents and not the other.
        _access
            .Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClaimsPrincipal _, IReadOnlyList<Guid> ids, HttpContext _, CancellationToken _) =>
                ids.Contains(ReadableDocument)
                    ? AuthorizationResult.Partial(ids.Where(id => id == ReadableDocument).ToList(), "some withheld")
                    : AuthorizationResult.Denied("Access denied to document"));
    }

    private VisualizationService CreateService() => new(
        _deployment.Object,
        _dataverse.Object,
        _extractor.Object,
        _openAi.Object,
        new TenantCache(_store, NullLogger<TenantCache>.Instance),
        Options.Create(new DataverseOptions { EnvironmentUrl = "https://testorg.crm.dynamics.com" }),
        NullLogger<VisualizationService>.Instance);

    private async Task<Guid> UploadAsync(VisualizationService service, string tenant = Tenant, string owner = Uploader)
    {
        var result = await service.PrepareUploadedContentAsync(new MemoryStream(Encoding.UTF8.GetBytes("text")), "agreement.pdf", tenant, owner);
        result.Success.Should().BeTrue(result.ErrorMessage);
        return Guid.Parse(result.DocumentId);
    }

    // ── the upload writes nothing to the index ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Upload_WritesNothingToTheSearchIndex()
    {
        // The deployment mock is strict with nothing set up: reaching for a search client during an upload fails the upload.
        var uploadId = await UploadAsync(CreateService());

        uploadId.Should().NotBe(Guid.Empty);
        _deployment.Invocations.Should().BeEmpty("an upload is held in the cache, never written to the tenant's index");
        _store.LastTtl.Should().Be(TimeSpan.FromHours(1));
    }

    // ── who can reach an upload ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnUpload_IsHeldForItsUploaderInItsTenantOnly()
    {
        var service = CreateService();
        var uploadId = await UploadAsync(service);

        (await service.IsUploadHeldForAsync(uploadId, Tenant, Uploader)).Should().BeTrue();
        (await service.IsUploadHeldForAsync(uploadId, Tenant, OtherUser)).Should().BeFalse("another user in the same tenant");
        (await service.IsUploadHeldForAsync(uploadId, OtherTenant, Uploader)).Should().BeFalse("the same object id in another tenant");
        (await service.IsUploadHeldForAsync(Guid.NewGuid(), Tenant, Uploader)).Should().BeFalse("an id never issued");

        _store.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        (await service.IsUploadHeldForAsync(uploadId, Tenant, Uploader)).Should().BeFalse("an upload past its hour");
    }

    // ── GET /related/{id}: the uploader gets results, rows still checked one by one ────────────────────────────────────

    [Fact]
    public async Task Related_ForTheUploadersOwnUpload_ReturnsSimilarDocumentsTheyMayRead()
    {
        var service = CreateService();

        // Upload through the real route as the signed-in user, so the identity the upload is held under is the one the route
        // resolves, and the lookup below is the one the related-documents route makes for the same user.
        var beforeUpload = DateTimeOffset.UtcNow;
        var uploadId = await UploadThroughRouteAsync(service, Uploader);
        var afterUpload = DateTimeOffset.UtcNow;
        _deployment.Setup(d => d.GetSearchClientAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(CreateSearchClient());

        var httpContext = CallerContext(Uploader);
        var gate = await RunFilterAsync(service, httpContext, uploadId);
        gate.NextCalled.Should().BeTrue("the uploader may compare against their own upload");

        var result = await VisualizationEndpoints.GetRelatedDocuments(
            uploadId, new VisualizationQueryParameters { Threshold = 0.5f }, httpContext, service, _access.Object,
            NullLogger<Program>.Instance, CancellationToken.None);

        var graph = result.Should().BeOfType<Ok<DocumentGraphResponse>>().Subject.Value!;
        graph.Nodes.Select(n => n.Id).Should().BeEquivalentTo(
            [uploadId.ToString(), ReadableDocument.ToString()],
            "the upload is the source, and the one similar document the caller may read is served; the other is withheld");
        graph.Metadata.TotalResults.Should().Be(1);
        var uploadNode = graph.Nodes.Single(n => n.Id == uploadId.ToString());
        uploadNode.Data.IsOrphanFile.Should().BeTrue(
            "the upload has no Dataverse record, so the viewer must not offer to preview or open one");
        uploadNode.Data.ModifiedOn.Should().BeOnOrAfter(beforeUpload).And.BeOnOrBefore(afterUpload, "the upload's own row shows when it was uploaded, not a blank date");

        _access.Verify(
            a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.Is<IReadOnlyList<Guid>>(ids => ids.Contains(UnreadableDocument)),
                It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Once,
            "every result row still goes through the per-row document check");
        _dataverse.Verify(d => d.GetDocumentAsync(uploadId.ToString(), It.IsAny<CancellationToken>()), Times.Never,
            "an upload has no Dataverse record to read");
        _wire.Paths.Should().OnlyContain(p => p.EndsWith("/docs/search.post.search", StringComparison.Ordinal),
            "comparing against an upload only searches the index; it never writes to it");
    }

    // ── refusals: another user's upload, an expired one and an unknown id look the same ────────────────────────────────

    [Fact]
    public async Task Related_ForAnotherUsersUpload_AnExpiredUpload_OrAnUnknownId_IsRefusedTheSameWay()
    {
        var service = CreateService();
        var someoneElsesUpload = await UploadAsync(service, owner: OtherUser);
        var expiredUpload = await UploadAsync(service);
        _store.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        var freshOtherUpload = await UploadAsync(service, owner: OtherUser);

        var refusals = new List<ProblemHttpResult>();
        foreach (var id in new[] { someoneElsesUpload, freshOtherUpload, expiredUpload, Guid.NewGuid() })
        {
            var gate = await RunFilterAsync(service, CallerContext(Uploader), id);
            gate.NextCalled.Should().BeFalse($"{id} is not the caller's held upload");
            refusals.Add(gate.Result.Should().BeOfType<ProblemHttpResult>().Subject);
        }

        refusals.Select(r => (r.StatusCode, r.ProblemDetails.Title, r.ProblemDetails.Detail)).Distinct().Should().ContainSingle(
            "whether an id is someone else's upload, an expired one or was never issued must not be readable from the answer");
        refusals[0].StatusCode.Should().Be(403);

        // All four took the stored-document check: the same path, so the same timing shape.
        _access.Verify(
            a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1),
                It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Exactly(4));
    }

    // ── a cache fault does not take stored documents down ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Related_WhenTheUploadLookupFaults_StillTakesTheStoredDocumentCheck()
    {
        var service = new Mock<IVisualizationService>();
        service
            .Setup(s => s.IsUploadHeldForAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("cache unavailable"));
        _access
            .Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClaimsPrincipal _, IReadOnlyList<Guid> ids, HttpContext _, CancellationToken _) => AuthorizationResult.Authorized(ids));

        var httpContext = CallerContext(Uploader);
        var gate = await RunFilterAsync(service.Object, httpContext, ReadableDocument);

        gate.NextCalled.Should().BeTrue("a stored document the caller may read is still served when the upload lookup fails");
        (httpContext.Items[VisualizationAuthorization.HttpContextItemsKey] as VisualizationAuthorization)!.UploadId.Should().BeNull();
    }

    [Fact]
    public async Task Related_WhenTheUploadLookupFaults_LogsAWarningWithTheExceptionTypeOnly()
    {
        StoredCheckAllowsOnlyTheReadableDocument();
        var service = new Mock<IVisualizationService>();
        service
            .Setup(s => s.IsUploadHeldForAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("cache unavailable at redis-host-7"));
        var logger = new WarningLog();

        await RunFilterAsync(service.Object, CallerContext(Uploader), ReadableDocument, logger);

        var warning = logger.Warnings.Should().ContainSingle(w => w.Contains("Upload lookup failed"), "a cache fault that changes how an id is checked is not silent").Subject;
        warning.Should().Contain(nameof(TimeoutException));
        warning.Should().NotContain("redis-host-7", "the exception message (which can name infrastructure) is not logged");
    }

    // ── no upload lookup without a tenant or a service ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Related_ForACallerWithNoTenant_LooksUpNoUpload_AndTakesTheStoredDocumentCheck()
    {
        StoredCheckAllowsOnlyTheReadableDocument();
        var service = new Mock<IVisualizationService>(MockBehavior.Strict);
        var httpContext = CallerContext(Uploader, tenant: null);

        var gate = await RunFilterAsync(service.Object, httpContext, ReadableDocument);

        service.Verify(
            s => s.IsUploadHeldForAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never(),
            "an upload is held under the caller's tenant; without one there is nothing to look up");
        gate.NextCalled.Should().BeTrue("a stored document the caller may read is served");
        (httpContext.Items[VisualizationAuthorization.HttpContextItemsKey] as VisualizationAuthorization)!.UploadId
            .Should().BeNull("the id was not recognised as an upload");
        _access.Verify(
            a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.Is<IReadOnlyList<Guid>>(ids => ids.Single() == ReadableDocument),
                It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Once(),
            "the id took the stored-document check");
    }

    [Fact]
    public async Task Related_WithNoVisualizationService_TakesTheStoredDocumentCheck_AndRefusesAnUnreadableId()
    {
        StoredCheckAllowsOnlyTheReadableDocument();
        var readable = CallerContext(Uploader);
        (await RunFilterAsync(null, readable, ReadableDocument)).NextCalled.Should().BeTrue();
        (readable.Items[VisualizationAuthorization.HttpContextItemsKey] as VisualizationAuthorization)!.UploadId.Should().BeNull();

        var unreadable = CallerContext(Uploader);
        (await RunFilterAsync(null, unreadable, UnreadableDocument)).NextCalled
            .Should().BeFalse("without the service no id is treated as the caller's upload, so an id the caller cannot read is refused");
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The stored-document check allows the readable document alone (one id at a time, as the filter asks).</summary>
    private void StoredCheckAllowsOnlyTheReadableDocument() =>
        _access
            .Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClaimsPrincipal _, IReadOnlyList<Guid> ids, HttpContext _, CancellationToken _) =>
                ids.SequenceEqual([ReadableDocument]) ? AuthorizationResult.Authorized(ids) : AuthorizationResult.Denied("Access denied to document"));

    private static async Task<Guid> UploadThroughRouteAsync(IVisualizationService service, string objectId)
    {
        var httpContext = CallerContext(objectId);
        httpContext.Items[VisualizationAuthorization.HttpContextItemsKey] = new VisualizationAuthorization
        {
            RequiresPerRowDocumentAuthorization = true,
            Subject = VisualizationAuthorizationSubject.UploadedContent,
        };
        httpContext.Request.ContentType = "multipart/form-data; boundary=----test";
        httpContext.Request.Form = new FormCollection(
            new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>(),
            new FormFileCollection
            {
                new FormFile(new MemoryStream(Encoding.UTF8.GetBytes("text")), 0, 4, "file", "agreement.pdf") { Headers = new HeaderDictionary() },
            });

        var result = await VisualizationEndpoints.IndexTemporaryContent(httpContext, service, NullLogger<Program>.Instance, CancellationToken.None);
        var upload = result.Should().BeOfType<Ok<ContentUploadResult>>().Subject.Value!;
        upload.Success.Should().BeTrue(upload.ErrorMessage);
        return Guid.Parse(upload.DocumentId);
    }

    private static DefaultHttpContext CallerContext(string objectId, string? tenant = Tenant)
    {
        var claims = new List<Claim> { new("oid", objectId) };
        if (tenant is not null)
        {
            claims.Add(new Claim("tid", tenant));
        }

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")),
        };
        httpContext.Request.Headers.Authorization = "Bearer test-token";
        return httpContext;
    }

    private async Task<(bool NextCalled, object? Result)> RunFilterAsync(
        IVisualizationService? service, HttpContext httpContext, Guid id, ILogger<VisualizationAuthorizationFilter>? logger = null)
    {
        httpContext.Request.RouteValues["documentId"] = id.ToString();
        var filter = new VisualizationAuthorizationFilter(
            _access.Object, logger ?? NullLogger<VisualizationAuthorizationFilter>.Instance, VisualizationAuthorizationSubject.SourceDocument, service);

        var nextCalled = false;
        var result = await filter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(httpContext, id),
            _ =>
            {
                nextCalled = true;
                return ValueTask.FromResult<object?>(Results.Ok());
            });
        return (nextCalled, result);
    }

    private SearchClient CreateSearchClient() => new(
        new Uri("https://test-search.search.windows.net"),
        "spaarke-files-index",
        new Azure.AzureKeyCredential(Guid.NewGuid().ToString("N")),
        new SearchClientOptions { Transport = new HttpClientTransport(new HttpClient(_wire)), Retry = { MaxRetries = 0 } });

    /// <summary>The index's wire: answers every search with two similar documents, and records each request path.</summary>
    private sealed class IndexWire : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            var body =
                "{\"value\":[" +
                $"{{\"@search.score\":0.9,\"id\":\"{ReadableDocument}_0\",\"documentId\":\"{ReadableDocument}\",\"fileName\":\"readable.pdf\",\"tenantId\":\"{Tenant}\"}}," +
                $"{{\"@search.score\":0.8,\"id\":\"{UnreadableDocument}_0\",\"documentId\":\"{UnreadableDocument}\",\"fileName\":\"withheld.pdf\",\"tenantId\":\"{Tenant}\"}}" +
                "]}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>Keeps the formatted text of every warning the filter writes.</summary>
    private sealed class WarningLog : ILogger<VisualizationAuthorizationFilter>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
            }
        }
    }

    /// <summary>An in-memory distributed cache whose clock the test moves, so an entry's absolute expiry can be reached.</summary>
    private sealed class ClockedCache : IDistributedCache
    {
        private readonly Dictionary<string, (byte[] Value, DateTimeOffset? Expires)> _entries = new();
        private DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

        public TimeSpan? LastTtl { get; private set; }

        public void Advance(TimeSpan by) => _now += by;

        public byte[]? Get(string key) =>
            _entries.TryGetValue(key, out var e) && (e.Expires is null || e.Expires > _now) ? e.Value : null;

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(Get(key));

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            LastTtl = options.AbsoluteExpirationRelativeToNow;
            var expires = options.AbsoluteExpiration ?? (options.AbsoluteExpirationRelativeToNow is { } ttl ? _now + ttl : null);
            _entries[key] = (value, expires);
        }

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            Set(key, value, options);
            return Task.CompletedTask;
        }

        public void Refresh(string key) { }

        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Remove(string key) => _entries.Remove(key);

        public Task RemoveAsync(string key, CancellationToken token = default)
        {
            Remove(key);
            return Task.CompletedTask;
        }
    }
}
