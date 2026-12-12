using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Visualization;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.Ai;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

/// <summary>
/// spaarke-ai-platform-consolidation-r1 task 040 (spec FR-18): the access decision of <c>GET /api/ai/visualization/related/{documentId}</c>
/// as a shared method, <see cref="VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(HttpContext?, Guid, VisualizationQueryParameters?, CancellationToken)"/>,
/// which server code (NDA review, intake precedent search) calls instead of copying the check. Each case calls the method directly,
/// as a server capability will, then sends the same input to the REAL route over the SAME substitutes: an allowed answer must carry
/// the graph the route returns, a refusal the route's status and detail, and both must ask Dataverse the same questions in the same
/// order.
/// </summary>
/// <remarks>
/// Real: the filter, the handler, <see cref="AiAuthorizationService"/> and its <c>AccessRights.Read</c> comparison, the external
/// document narrowing (internal caller: no call). Substituted only at module boundaries (ADR-038): the access-data source (what
/// Dataverse answers for the caller, deny by default) and <see cref="IVisualizationService"/> (the similarity index). The route's
/// bytes themselves are pinned by <c>VisualizationRowAuthorizationContractTests</c>, which this task leaves unchanged.
/// </remarks>
[Trait("category", "authorization")]
public sealed class VisualizationAuthorizationSharedMethodTests
{
    private const string CallerOid = "6f0c1a52-0000-4000-8000-000000000040";

    private static readonly Guid SourceDocument = Guid.Parse("11111111-0000-0000-0000-000000000040");
    private static readonly Guid PermittedDocument = Guid.Parse("33333333-0000-0000-0000-000000000040");
    private static readonly Guid DeniedDocumentA = Guid.Parse("22222222-0000-0000-0000-00000000040a");
    private static readonly Guid DeniedDocumentB = Guid.Parse("22222222-0000-0000-0000-00000000040b");
    private static readonly Guid MatterId = Guid.Parse("44444444-0000-0000-0000-000000000040");

    // ══ Allowed ══════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact(DisplayName = "Readable source: the method returns the route's graph, every neighbour the caller cannot read removed, with the same Dataverse questions")]
    public async Task ReadableSource_ReturnsOnlyReadableNeighbours_AndMatchesTheRoute()
    {
        await using var host = await VisualizationAuthHost.StartAsync();
        host.Access.Grant(SourceDocument, AccessRights.Read);
        host.Access.Grant(PermittedDocument, AccessRights.Read);
        host.Access.Grant(DeniedDocumentB, AccessRights.Write | AccessRights.Delete); // Rights, but not Read.
        host.Search.Returns(GraphWithMatterHub());

        var (direct, rest) = await host.DirectThenRestAsync(SourceDocument);

        direct.Outcome.Should().Be(VisualizationAccessOutcome.Allowed);
        direct.Detail.Should().BeNull();
        var ids = direct.Response!.Nodes.Select(n => n.Id).ToList();
        ids.Should().Contain(PermittedDocument.ToString(), "a neighbour the caller can read is served");
        ids.Should().NotContain(
            [DeniedDocumentA.ToString(), DeniedDocumentB.ToString()],
            "a neighbour the caller cannot read is never served, Write without Read included");
        ids.Should().NotContain("01ORPHANFILEID", "an orphan file has no record to check, so it is never served");
        direct.Response.Nodes.Should().NotContain(n => n.Type == NodeTypes.Matter,
            "the matter hub connected only withheld documents, so it goes with them");
        direct.Response.Edges.Should().OnlyContain(e =>
            ids.Contains(e.Source) && ids.Contains(e.Target), "no edge points at a withheld node");
        direct.Response.Metadata.TotalResults.Should().Be(1, "the count describes the rows served, not the rows found");

        rest.StatusCode.Should().Be(HttpStatusCode.OK);
        await host.AssertSameBodyAsync(rest, direct.Response);
        host.Search.DocumentCalls.Should().HaveCount(2, "the method and the route each search once");
        // Minimal-API binding turns an absent array query parameter into an empty array; the direct call passes null. Both mean
        // "no filter", so the two filter lists are compared as empty and every other option must match exactly.
        var (methodOptions, routeOptions) = (host.Search.DocumentCalls[0].Options, host.Search.DocumentCalls[1].Options);
        methodOptions.Should().BeEquivalentTo(routeOptions,
            o => o.Excluding(x => x.DocumentTypes).Excluding(x => x.RelationshipTypeFilter),
            "the method and the route search with the same options");
        (methodOptions.DocumentTypes ?? []).Concat(routeOptions.DocumentTypes ?? []).Should().BeEmpty();
        (methodOptions.RelationshipTypeFilter ?? []).Concat(routeOptions.RelationshipTypeFilter ?? []).Should().BeEmpty();
        host.Search.DocumentCalls[0].Options.TenantId.Should().Be(PlaybookAuthzTestAuthHandler.TenantId,
            "the tenant comes from the caller's token");
    }

    [Fact(DisplayName = "countOnly: the method and the route report the PERMITTED count, never the pre-trim total, and never take the service's count shortcut")]
    public async Task CountOnly_ReportsThePermittedCount_AndMatchesTheRoute()
    {
        await using var host = await VisualizationAuthHost.StartAsync();
        host.Access.Grant(SourceDocument, AccessRights.Read);
        host.Access.Grant(PermittedDocument, AccessRights.Read);
        host.Search.Returns(GraphWithMatterHub());

        var (direct, rest) = await host.DirectThenRestAsync(SourceDocument, new VisualizationQueryParameters { CountOnly = true });

        direct.Outcome.Should().Be(VisualizationAccessOutcome.Allowed);
        direct.Response!.Nodes.Should().BeEmpty();
        direct.Response.Metadata.TotalResults.Should().Be(1);
        rest.StatusCode.Should().Be(HttpStatusCode.OK);
        await host.AssertSameBodyAsync(rest, direct.Response);
        host.Search.DocumentCalls.Should().OnlyContain(c => !c.Options.CountOnly);
    }

    // ══ Refused: the source document ═════════════════════════════════════════════════════════════════════════════════

    [Fact(DisplayName = "Unreadable source: the method is DocumentAccessDenied with the route's 403 detail, the search delegate is never called, and the neighbours are never asked about")]
    public async Task UnreadableSource_IsDenied_AndTheSearchNeverRuns()
    {
        await using var host = await VisualizationAuthHost.StartAsync();
        host.Access.Grant(PermittedDocument, AccessRights.Read); // A readable neighbour does not make the source readable.
        host.Search.Returns(GraphWithMatterHub());
        var delegateCalls = 0;

        var direct = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            host.DirectContext(),
            SourceDocument,
            new VisualizationQueryParameters(),
            (id, options, ct) =>
            {
                delegateCalls++;
                return host.Search.GetRelatedDocumentsAsync(id, options, ct);
            },
            CancellationToken.None);
        var directCalls = host.Access.Calls.ToList();

        direct.Outcome.Should().Be(VisualizationAccessOutcome.DocumentAccessDenied);
        direct.IsAllowed.Should().BeFalse();
        direct.Response.Should().BeNull();
        delegateCalls.Should().Be(0, "the search runs only after the source document is authorized");
        directCalls.Should().Equal(new[] { SourceDocument.ToString() }, "only the source is asked about; no neighbour exists yet");

        var rest = await host.RestAsync(SourceDocument);
        rest.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await BodyAsync(rest))["detail"]!.GetValue<string>().Should().Be(direct.Detail);
        host.Access.Calls.Skip(directCalls.Count).Should().Equal(directCalls,
            "the method and the route ask Dataverse the same questions in the same order");
        host.Search.DocumentCalls.Should().BeEmpty("a refused request never reaches the index");
    }

    [Fact(DisplayName = "An id the caller UPLOADED is route-only: the method checks it as a stored document, refuses it, and never compares against the upload")]
    public async Task CallersOwnUploadId_IsRefusedByTheMethod_AndNeverSearched()
    {
        await using var host = await VisualizationAuthHost.StartAsync();
        var uploadId = Guid.Parse("55555555-0000-0000-0000-000000000040");
        host.Search.HeldUploads.Add(uploadId);
        host.Search.Returns(GraphWithMatterHub());

        var direct = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            host.DirectContext(), uploadId, new VisualizationQueryParameters(), CancellationToken.None);

        direct.Outcome.Should().Be(VisualizationAccessOutcome.DocumentAccessDenied,
            "the shared method recognises no uploads (GitHub #3405 stays route-only), so the id is not a readable document");
        host.Search.UploadLookups.Should().Be(0, "the method never asks the upload cache");
        host.Search.UploadCalls.Should().Be(0);
        host.Search.DocumentCalls.Should().BeEmpty();
    }

    // ══ Fail closed: no caller ═══════════════════════════════════════════════════════════════════════════════════════

    [Fact(DisplayName = "No bearer token: the method is MissingCallerToken, as the route's 401, before any Dataverse or search call (never app-only)")]
    public async Task NoBearerToken_IsMissingCallerToken_AndNothingRuns()
    {
        await using var host = await VisualizationAuthHost.StartAsync();
        host.Access.Grant(SourceDocument, AccessRights.Read);
        host.Access.Grant(PermittedDocument, AccessRights.Read);
        host.Search.Returns(GraphWithMatterHub());

        var (direct, rest) = await host.DirectThenRestAsync(SourceDocument, withToken: false);

        direct.Outcome.Should().Be(VisualizationAccessOutcome.MissingCallerToken);
        direct.Response.Should().BeNull();
        rest.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await BodyAsync(rest))["detail"]!.GetValue<string>().Should().Be(direct.Detail);
        host.Access.Calls.Should().BeEmpty("without the caller's token access could only be evaluated app-only, which is refused");
        host.Search.DocumentCalls.Should().BeEmpty();
    }

    public enum NoCaller
    {
        /// <summary>No request context at all.</summary>
        NullContext,

        /// <summary>A principal whose identity carries claims but no authentication type.</summary>
        Unauthenticated,

        /// <summary>A signed-in principal on a context with no request services.</summary>
        NoRequestServices,
    }

    [Theory(DisplayName = "A null HttpContext, an unauthenticated principal or no request services is UserContextRequired, with no Dataverse call and no search")]
    [InlineData(NoCaller.NullContext)]
    [InlineData(NoCaller.Unauthenticated)]
    [InlineData(NoCaller.NoRequestServices)]
    public async Task NoSignedInCaller_IsUserContextRequired_AndNothingRuns(NoCaller @case)
    {
        await using var host = await VisualizationAuthHost.StartAsync();
        host.Access.Grant(SourceDocument, AccessRights.Read);
        host.Search.Returns(GraphWithMatterHub());
        var delegateCalls = 0;
        var context = @case switch
        {
            NoCaller.NullContext => null,
            NoCaller.Unauthenticated => host.DirectContext(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("oid", CallerOid), new Claim("tid", PlaybookAuthzTestAuthHandler.TenantId)]))),
            _ => WithoutServices(host.DirectContext()),
        };

        var direct = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            context,
            SourceDocument,
            new VisualizationQueryParameters(),
            (id, options, ct) =>
            {
                delegateCalls++;
                return host.Search.GetRelatedDocumentsAsync(id, options, ct);
            },
            CancellationToken.None);

        direct.Should().BeSameAs(VisualizationAccess.UserContextRequired);
        direct.IsAllowed.Should().BeFalse();
        host.Access.Calls.Should().BeEmpty("no rights question runs without a signed-in caller");
        delegateCalls.Should().Be(0);
        host.Search.DocumentCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "A signed-in principal with no oid is MissingCallerIdentity before any Dataverse or search call")]
    public async Task NoCallerObjectId_IsMissingCallerIdentity_AndNothingRuns()
    {
        await using var host = await VisualizationAuthHost.StartAsync();
        host.Access.Grant(SourceDocument, AccessRights.Read);
        host.Search.Returns(GraphWithMatterHub());

        var direct = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            host.DirectContext(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("tid", PlaybookAuthzTestAuthHandler.TenantId)], "Test"))),
            SourceDocument,
            new VisualizationQueryParameters(),
            CancellationToken.None);

        direct.Outcome.Should().Be(VisualizationAccessOutcome.MissingCallerIdentity);
        direct.Detail.Should().Be("User identity not found", "the route's 401 detail");
        host.Access.Calls.Should().BeEmpty();
        host.Search.DocumentCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "A signed-in caller with no tenant claim is MissingTenantIdentity, as the route's handler 401, and the search never runs")]
    public async Task NoTenantClaim_IsMissingTenantIdentity_AndTheSearchNeverRuns()
    {
        await using var host = await VisualizationAuthHost.StartAsync();
        host.Access.Grant(SourceDocument, AccessRights.Read);
        host.Search.Returns(GraphWithMatterHub());

        var direct = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
            host.DirectContext(new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", CallerOid)], "Test"))),
            SourceDocument,
            new VisualizationQueryParameters(),
            CancellationToken.None);

        direct.Outcome.Should().Be(VisualizationAccessOutcome.MissingTenantIdentity);
        direct.Detail.Should().Be("Tenant identity ('tid' claim) not found in authentication token.");
        direct.Response.Should().BeNull();
        host.Search.DocumentCalls.Should().BeEmpty("the tenant is decided before the search, never taken from the request");
    }

    // ══ Helpers ══════════════════════════════════════════════════════════════════════════════════════════════════════

    private static HttpContext WithoutServices(HttpContext context)
    {
        var bare = new DefaultHttpContext { User = context.User };
        bare.Request.Headers.Authorization = context.Request.Headers.Authorization;
        return bare;
    }

    /// <summary>
    /// The shape <c>BuildGraphResponseWithHubTopology</c> produces: the source, a matter hub with two documents the caller cannot read
    /// hanging off it, a readable neighbour wired to the source, and an orphan file.
    /// </summary>
    private static DocumentGraphResponse GraphWithMatterHub()
    {
        var hubId = $"matter-{MatterId}";
        return new DocumentGraphResponse
        {
            Nodes =
            [
                Node(SourceDocument.ToString(), NodeTypes.Source, 0),
                Node(hubId, NodeTypes.Matter, 1),
                Node(DeniedDocumentA.ToString(), NodeTypes.Related, 2),
                Node(DeniedDocumentB.ToString(), NodeTypes.Related, 2),
                Node(PermittedDocument.ToString(), NodeTypes.Related, 1),
                Node("01ORPHANFILEID", NodeTypes.Orphan, 1),
            ],
            Edges =
            [
                Edge(SourceDocument.ToString(), hubId),
                Edge(DeniedDocumentA.ToString(), hubId),
                Edge(DeniedDocumentB.ToString(), hubId),
                Edge(SourceDocument.ToString(), PermittedDocument.ToString()),
                Edge(SourceDocument.ToString(), "01ORPHANFILEID"),
            ],
            Metadata = new GraphMetadata
            {
                SourceDocumentId = SourceDocument.ToString(),
                TenantId = PlaybookAuthzTestAuthHandler.TenantId,
                TotalResults = 4,
                NodesPerLevel = [1, 1, 4],
                MaxDepthReached = 2,
            },
        };
    }

    private static DocumentNode Node(string id, string type, int depth) => new()
    {
        Id = id,
        Type = type,
        Depth = depth,
        Data = new DocumentNodeData { Label = id, DocumentType = "Contract" },
    };

    private static DocumentEdge Edge(string source, string target) => new()
    {
        Id = $"{source}-{target}",
        Source = source,
        Target = target,
        Data = new DocumentEdgeData { RelationshipType = RelationshipTypes.SameMatter },
    };

    private static async Task<JsonObject> BodyAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();

    /// <summary>
    /// The visualization routes over the real filter, handler and authorization stack, substituted only at the access-data source and
    /// the similarity index. The direct calls use the SAME container, so a grant applies to both.
    /// </summary>
    private sealed class VisualizationAuthHost : IAsyncDisposable
    {
        private WebApplication? _app;
        private HttpClient? _client;

        public ProgrammableAccessDataSource Access { get; } = new();

        public StubVisualizationService Search { get; } = new();

        private AppOnlyDocumentWorld World { get; } = new();

        public static async Task<VisualizationAuthHost> StartAsync()
        {
            var host = new VisualizationAuthHost();
            await host.InitializeAsync();
            return host;
        }

        private async Task InitializeAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Services
                .AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = PlaybookAuthzTestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = PlaybookAuthzTestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, PlaybookAuthzTestAuthHandler>(PlaybookAuthzTestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddRateLimiter(opt =>
            {
                opt.AddPolicy("ai-batch", _ => RateLimitPartition.GetNoLimiter("ai-batch-test"));
                opt.AddPolicy("ai-upload", _ => RateLimitPartition.GetNoLimiter("ai-upload-test"));
            });

            builder.Services.AddSingleton<IAccessDataSource>(Access);
            builder.Services.AddScoped<IAiAuthorizationService, AiAuthorizationService>();
            builder.Services.AddStatedNarrowingCaller(() => NarrowingCallerMode.Internal, () => World);
            builder.Services.AddSingleton<IVisualizationService>(Search);

            builder.WebHost.UseTestServer();
            _app = builder.Build();
            _app.UseRouting();
            _app.UseAuthentication();
            _app.UseAuthorization();
            _app.UseRateLimiter();
            _app.MapVisualizationEndpoints();

            await _app.StartAsync();
            _client = _app.GetTestClient();
        }

        /// <summary>A request context as a server capability holds it: principal, bearer token, request services.</summary>
        public HttpContext DirectContext(ClaimsPrincipal? principal = null, bool withToken = true)
        {
            var http = new DefaultHttpContext
            {
                RequestServices = _app!.Services.CreateScope().ServiceProvider,
                User = principal ?? new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("oid", CallerOid), new Claim("tid", PlaybookAuthzTestAuthHandler.TenantId)], "Test")),
            };
            if (withToken)
            {
                http.Request.Headers.Authorization = "Bearer caller-token";
            }

            return http;
        }

        /// <summary>Calls the method (over the registered service), then the route, and asserts both asked Dataverse the same questions in the same order.</summary>
        public async Task<(VisualizationAccess Direct, HttpResponseMessage Route)> DirectThenRestAsync(
            Guid documentId, VisualizationQueryParameters? query = null, bool withToken = true)
        {
            var before = Access.Calls.Count;
            var direct = await VisualizationAuthorizationFilter.GetRelatedDocumentsAsCallerAsync(
                DirectContext(withToken: withToken), documentId, query, CancellationToken.None);
            var directCalls = Access.Calls.Skip(before).ToList();

            var middle = Access.Calls.Count;
            var rest = await RestAsync(documentId, query, withToken);
            Access.Calls.Skip(middle).Should().Equal(directCalls,
                "the method and the route ask Dataverse the same questions in the same order");
            return (direct, rest);
        }

        public Task<HttpResponseMessage> RestAsync(Guid documentId, VisualizationQueryParameters? query = null, bool withToken = true)
        {
            var path = $"/api/ai/visualization/related/{documentId}";
            if (query?.CountOnly is { } countOnly)
            {
                path += $"?countOnly={countOnly.ToString().ToLowerInvariant()}";
            }

            var message = new HttpRequestMessage(HttpMethod.Get, path);
            message.Headers.Add(PlaybookAuthzTestAuthHandler.CallerHeader, CallerOid);
            if (withToken)
            {
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
            }

            return _client!.SendAsync(message);
        }

        /// <summary>The route's body equals the method's response, serialized with the host's own JSON options.</summary>
        public async Task AssertSameBodyAsync(HttpResponseMessage rest, DocumentGraphResponse directResponse)
        {
            var options = _app!.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
            var expected = JsonSerializer.SerializeToNode(directResponse, options);
            var actual = JsonNode.Parse(await rest.Content.ReadAsStringAsync());
            JsonNode.DeepEquals(actual, expected).Should().BeTrue(
                $"the route returns exactly the method's nodes, edges and counts.\nroute:  {actual?.ToJsonString()}\nmethod: {expected?.ToJsonString()}");
        }

        public async ValueTask DisposeAsync()
        {
            _client?.Dispose();
            if (_app is not null)
            {
                await _app.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// What Dataverse answers for the caller: anything not granted is <see cref="AccessRights.None"/>. Deny by default, so a negative
    /// test cannot pass because the stub allowed an unstated case.
    /// </summary>
    private sealed class ProgrammableAccessDataSource : IAccessDataSource
    {
        private readonly Dictionary<string, AccessRights> _documents = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new();

        /// <summary>Every document id asked about, in order.</summary>
        public List<string> Calls { get; } = [];

        public void Grant(Guid documentId, AccessRights rights) => _documents[documentId.ToString()] = rights;

        public Task<AccessSnapshot> GetUserAccessAsync(
            string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default)
        {
            lock (_gate)
            {
                Calls.Add(resourceId);
            }

            userId.Should().Be(CallerOid, "access is evaluated as the caller");
            userAccessToken.Should().Be("caller-token", "with the caller's own token, never app-only");
            return Task.FromResult(new AccessSnapshot
            {
                UserId = userId,
                ResourceId = resourceId,
                AccessRights = _documents.TryGetValue(resourceId, out var rights) ? rights : AccessRights.None,
            });
        }

        public Task<AccessSnapshot> GetRecordAccessAsync(
            string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default) =>
            throw new NotSupportedException("Visualization rows are sprk_document rows and are authorized as documents.");
    }

    /// <summary>The similarity index at its module boundary: returns the seeded graph and records every request.</summary>
    private sealed class StubVisualizationService : IVisualizationService
    {
        private DocumentGraphResponse _graph = new();

        public List<(Guid DocumentId, VisualizationOptions Options)> DocumentCalls { get; } = [];

        public HashSet<Guid> HeldUploads { get; } = [];

        public int UploadLookups { get; private set; }

        public int UploadCalls { get; private set; }

        public void Returns(DocumentGraphResponse graph) => _graph = graph;

        public Task<DocumentGraphResponse> GetRelatedDocumentsAsync(
            Guid documentId, VisualizationOptions options, CancellationToken cancellationToken = default)
        {
            DocumentCalls.Add((documentId, options));
            return Task.FromResult(_graph);
        }

        public Task<ContentUploadResult> PrepareUploadedContentAsync(
            Stream fileStream, string fileName, string tenantId, string ownerUserId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Uploads are not part of the shared method.");

        public Task<bool> IsUploadHeldForAsync(
            Guid uploadId, string tenantId, string ownerUserId, CancellationToken cancellationToken = default)
        {
            UploadLookups++;
            return Task.FromResult(HeldUploads.Contains(uploadId));
        }

        public Task<DocumentGraphResponse> GetRelatedToUploadAsync(
            Guid uploadId, string ownerUserId, VisualizationOptions options, CancellationToken cancellationToken = default)
        {
            UploadCalls++;
            return Task.FromResult(_graph);
        }
    }
}
