// Regression anchor for GitHub issue #3677. Document search results never filled createdBy or modifiedBy: the search service copied
// both from the Dataverse document read, and no read selected or mapped them, so the Semantic Search code page's person grouping put
// every document under "Unknown". The system columns createdby / modifiedby are not the fix: the BFF writes documents app-only, so
// they hold its application user on most rows (96% / 70% of the newest 400 documents on DEV).
//
// Now: createdBy is the person in sprk_createdbyperson (empty when that is empty, never the application user), and a caller who is
// not an internal systemuser gets no creator name. modifiedBy (a person's modifiedby, else sprk_modifiedbyperson) is pinned in
// Issue3677_ModifiedByPersonTests; here a row whose modifiedby is the application user with no modifier person stays empty.
//
// The route, the authorization filter and the search service are real. Faked at their boundaries: the index's HTTP wire, the
// Dataverse access data and the caller's lookup, the readable-document trim, and Dataverse's answer to the batched details read. That
// answer is a real Entity run through the real DataverseServiceClientImpl.MapToDocumentEntity, so the column mapping is the
// production one; BuildDocumentSearchDetailsQuery pins which columns the read asks for.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using Azure.Core.Pipeline;
using Azure.Search.Documents;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.Ai;
using Sprk.Bff.Api.Tests.Integration.Auth.Ai;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Ai.PlaybookRouteAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3677_SearchCreatedByPersonTests
{
    // The oid StubTrim expects of the caller on the request.
    private const string CallerOid = "6f0c1a52-0000-4000-8000-000000000027";
    private const string AppUserName = "Spaarke BFF Application";
    private const string PersonName = "Pat Person";

    // The name the person reference itself carries, different from the formatted value: the mapper prefers the formatted value, so a
    // test that reads PersonName proves the formatted value won and one that reads ReferenceName proves the fallback.
    private const string ReferenceName = "Reference Name Pat";

    private static readonly Guid PersonId = Guid.Parse("3677aaaa-0000-4000-8000-0000000000a1");
    private static readonly Guid AppUserId = Guid.Parse("3677aaaa-0000-4000-8000-0000000000b2");

    // The row of a document the BFF created for a person: createdby / modifiedby / modifiedonbehalfby are the app user (or a
    // person on the one the user's own write set), and the person is in sprk_createdbyperson. modifiedby's linked user is an
    // application user (it has an applicationid), as the query's left-outer link returns it for these rows.
    internal static Entity DocumentRow(Guid id, string? person)
    {
        var row = new Entity("sprk_document", id)
        {
            ["sprk_documentname"] = "Master Services Agreement",
            ["createdon"] = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            ["modifiedon"] = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc),
            ["createdby"] = new EntityReference("systemuser", AppUserId) { Name = AppUserName },
            ["modifiedby"] = new EntityReference("systemuser", AppUserId) { Name = AppUserName },
            ["modifiedonbehalfby"] = new EntityReference("systemuser", PersonId) { Name = "Someone Else" },
        };
        row.FormattedValues["createdby"] = AppUserName;
        row.FormattedValues["modifiedby"] = AppUserName;
        row.FormattedValues["modifiedonbehalfby"] = "Someone Else";
        row[$"{DataverseServiceClientImpl.ModifierLinkAlias}.systemuserid"] = new AliasedValue("systemuser", "systemuserid", AppUserId);
        row[$"{DataverseServiceClientImpl.ModifierLinkAlias}.applicationid"] = new AliasedValue("systemuser", "applicationid", Guid.NewGuid());
        if (person is not null)
        {
            row[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", PersonId) { Name = ReferenceName };
            row.FormattedValues[RecordCreatorPersonColumn.LogicalName] = person;
        }

        return row;
    }

    [Fact]
    public async Task Search_ADocumentWithACreatorPerson_ShowsThePersonAsCreatedBy_NotTheAppUser()
    {
        await using var host = await SearchHost.StartAsync(NarrowingCallerMode.Internal);
        var id = host.Add(person: PersonName);

        var row = await host.SearchOnlyRowAsync(id);

        // Not `?.GetValue<string>()`: that asserts nothing when the field is missing, which is the very failure under test.
        row["createdBy"].Should().NotBeNull("the search service copies the creator person onto the row");
        row["createdBy"]!.GetValue<string>().Should().Be(PersonName, "the formatted value of the lookup wins over the reference's own name");
        row["createdBy"]!.GetValue<string>().Should().NotBe(AppUserName);
    }

    [Fact]
    public async Task Search_ADocumentWithNoCreatorPerson_HasAnEmptyCreatedBy_NeverTheAppUser()
    {
        await using var host = await SearchHost.StartAsync(NarrowingCallerMode.Internal);
        var id = host.Add(person: null);

        var row = await host.SearchOnlyRowAsync(id);

        row["createdBy"]?.GetValue<string>().Should().BeNullOrEmpty("an older document has no person, and createdby is the app user");
    }

    [Fact]
    public async Task Search_ModifiedBy_IsEmpty_WhenModifiedByIsTheAppUserAndNoModifierPersonIsStamped()
    {
        await using var host = await SearchHost.StartAsync(NarrowingCallerMode.Internal);
        var id = host.Add(person: PersonName);

        var row = await host.SearchOnlyRowAsync(id);

        row["modifiedBy"]?.GetValue<string>().Should().BeNullOrEmpty(
            "modifiedby is the app user and modifiedonbehalfby is set only when the BFF writes as a user: neither names who changed it");
    }

    [Theory]
    [InlineData(NarrowingCallerMode.External)]
    [InlineData(NarrowingCallerMode.LookupFault)]
    [InlineData(NarrowingCallerMode.ExternalFlagFault)]
    public async Task Search_ACallerWhoIsNotAnInternalUser_GetsNoCreatorName(NarrowingCallerMode mode)
    {
        await using var host = await SearchHost.StartAsync(mode);
        var id = host.Add(person: PersonName);

        var row = await host.SearchOnlyRowAsync(id);

        row["createdBy"]?.GetValue<string>().Should().BeNullOrEmpty(
            "a caller flagged external, or one whose flag cannot be read, is not shown who created the document");
        row["name"]?.GetValue<string>().Should().NotBeNullOrEmpty("the row itself is still returned");
    }

    [Fact]
    public void BuildDocumentSearchDetailsQuery_AsksForTheCreatorPerson_AndNotForTheSystemUserColumns()
    {
        var query = DataverseServiceClientImpl.BuildDocumentSearchDetailsQuery([Guid.NewGuid(), Guid.NewGuid()]);

        query.ColumnSet.Columns.Should().Contain(RecordCreatorPersonColumn.LogicalName);
        query.ColumnSet.Columns.Should().NotContain(["createdby", "createdonbehalfby", "modifiedonbehalfby"]);
        query.TopCount.Should().Be(2);
    }

    [Fact]
    public void BuildDocumentsByLookupQuery_AsksForTheCreatorPerson_AndNotForTheSystemUserColumns()
    {
        var query = DataverseServiceClientImpl.BuildDocumentsByLookupQuery("sprk_matter", Guid.NewGuid(), excludeDocumentId: null, limit: 50);

        query.ColumnSet.Columns.Should().Contain(RecordCreatorPersonColumn.LogicalName);
        query.ColumnSet.Columns.Should().NotContain(["createdby", "createdonbehalfby", "modifiedonbehalfby"]);
    }

    [Fact]
    public void MapToDocumentEntity_APersonWithoutAFormattedValue_UsesTheReferencesName()
    {
        var row = DocumentRow(Guid.NewGuid(), PersonName);
        row.FormattedValues.Remove(RecordCreatorPersonColumn.LogicalName);

        var document = DataverseServiceClientImpl.MapToDocumentEntity(row);

        document.CreatedBy.Should().Be(ReferenceName);
        document.ModifiedBy.Should().BeNull();
    }

    /// <summary>
    /// The document search route over the real filter and service. The index answers with the documents added to the host, Dataverse's
    /// batched details read with their rows, and the caller is the stated one.
    /// </summary>
    internal sealed class SearchHost : IAsyncDisposable
    {
        private readonly NarrowingCallerMode _mode;
        private readonly Dictionary<Guid, Entity> _rows = [];
        private readonly AppOnlyDocumentWorld _world = new();
        private readonly RecordingAccessDataSource _access = new();
        private WebApplication? _app;
        private HttpClient? _client;

        private SearchHost(NarrowingCallerMode mode) => _mode = mode;

        /// <summary>The exceptions the host logged: shown when the route does not answer 200.</summary>
        private List<string> Faults { get; } = [];

        public static async Task<SearchHost> StartAsync(NarrowingCallerMode mode)
        {
            var host = new SearchHost(mode);
            await host.InitializeAsync();
            return host;
        }

        /// <summary>A document the caller may read, indexed and present in Dataverse, created for <paramref name="person"/>.</summary>
        public Guid Add(string? person) => Add(DocumentRow(Guid.NewGuid(), person));

        /// <summary>A document the caller may read, indexed and present in Dataverse as <paramref name="row"/>.</summary>
        public Guid Add(Entity row)
        {
            var id = row.Id;
            _rows[id] = row;
            _access.Grant("sprk_documents", id, AccessRights.Read);
            _world.Document(id);
            return id;
        }

        public async Task<JsonObject> SearchOnlyRowAsync(Guid documentId)
        {
            var request = new SemanticSearchRequest
            {
                Query = "*",
                Scope = SearchScope.DocumentIds,
                DocumentIds = [documentId.ToString()],
            };
            var message = new HttpRequestMessage(HttpMethod.Post, "/api/ai/search") { Content = JsonContent.Create(request) };
            message.Headers.Add(PlaybookAuthzTestAuthHandler.CallerHeader, CallerOid);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");

            var response = await _client!.SendAsync(message);

            response.StatusCode.Should().Be(
                HttpStatusCode.OK, await response.Content.ReadAsStringAsync() + string.Join("\n", Faults));
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            return body["results"]!.AsArray().Should().ContainSingle().Subject!.AsObject();
        }

        private async Task InitializeAsync()
        {
            var dataverse = new Mock<IDataverseService>();
            dataverse
                .Setup(d => d.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) => ids
                    .Where(_rows.ContainsKey)
                    .Select(id => DataverseServiceClientImpl.MapToDocumentEntity(_rows[id]))
                    .ToList());

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new FaultLog(Faults));
            builder.Services
                .AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = PlaybookAuthzTestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = PlaybookAuthzTestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, PlaybookAuthzTestAuthHandler>(PlaybookAuthzTestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddDataProtection();
            builder.Services.AddRateLimiter(opt =>
                opt.AddPolicy("ai-batch", _ => RateLimitPartition.GetNoLimiter("ai-batch-test")));

            builder.Services.AddSingleton<IAccessDataSource>(_access);
            builder.Services.AddScoped<IAuthorizationRule, OperationAccessRule>();
            builder.Services.AddScoped<AuthorizationService>();
            builder.Services.AddStatedNarrowingCaller(() => _mode, () => _world);
            builder.Services.AddSingleton<ISemanticSearchService>(CreateSearchService(dataverse.Object));
            builder.Services.AddSingleton<IRetrievalAccessTrim>(new SearchAuthorizationSharedMethodTests.StubTrim());

            builder.WebHost.UseTestServer();
            _app = builder.Build();
            _app.UseRouting();
            _app.UseAuthentication();
            _app.UseAuthorization();
            _app.UseRateLimiter();
            _app.MapSemanticSearchEndpoints();

            await _app.StartAsync();
            _client = _app.GetTestClient();
        }

        private SemanticSearchService CreateSearchService(IDataverseService dataverse)
        {
            var tenant = PlaybookAuthzTestAuthHandler.TenantId;
            var searchClient = new SearchClient(
                new Uri("https://test-search.search.windows.net"),
                "spaarke-files-index",
                new Azure.AzureKeyCredential(Guid.NewGuid().ToString("N")),
                new SearchClientOptions
                {
                    Transport = new HttpClientTransport(new HttpClient(new IndexWire(() => _rows.Keys.ToArray(), tenant))),
                    Retry = { MaxRetries = 0 },
                });
            var deployment = new Mock<IKnowledgeDeploymentService>();
            deployment.Setup(d => d.GetSearchClientAsync(tenant, It.IsAny<CancellationToken>())).ReturnsAsync(searchClient);

            var preprocessor = new Mock<IQueryPreprocessor>();
            preprocessor
                .Setup(p => p.ProcessAsync(It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((SemanticSearchRequest request, string _, CancellationToken _) => new QueryPreprocessorResult(request, request.Query, WasModified: false));
            var postprocessor = new Mock<IResultPostprocessor>();
            postprocessor
                .Setup(p => p.ProcessAsync(It.IsAny<SemanticSearchResponse>(), It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((SemanticSearchResponse response, SemanticSearchRequest _, string _, CancellationToken _) => new ResultPostprocessorResult(response, WasModified: false));

            return new SemanticSearchService(
                deployment.Object,
                Mock.Of<IOpenAiClient>(),
                Mock.Of<IEmbeddingCache>(),
                preprocessor.Object,
                postprocessor.Object,
                dataverse,
                NullLogger<SemanticSearchService>.Instance);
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

    private sealed class FaultLog(List<string> faults) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Sink(faults);

        public void Dispose()
        {
        }

        private sealed class Sink(List<string> faults) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (exception is not null)
                {
                    lock (faults)
                    {
                        faults.Add(exception.ToString());
                    }
                }
            }
        }
    }

    /// <summary>The index's wire: answers every search with one chunk per document.</summary>
    private sealed class IndexWire(Func<Guid[]> documents, string tenant) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var entries = documents().Select((id, n) =>
                "{\"@search.score\":0.9,\"id\":\"chunk-" + n + "\",\"tenantId\":\"" + tenant + "\",\"documentId\":\"" + id + "\"," +
                "\"speFileId\":\"f-" + n + "\",\"fileName\":\"doc-" + n + ".pdf\",\"chunkIndex\":0,\"chunkCount\":1,\"content\":\"text\"," +
                "\"createdAt\":\"2026-11-01T00:00:00Z\",\"updatedAt\":\"2026-11-01T00:00:00Z\"}").ToArray();
            var body = $"{{\"@odata.count\":{entries.Length},\"value\":[{string.Join(",", entries)}]}}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
