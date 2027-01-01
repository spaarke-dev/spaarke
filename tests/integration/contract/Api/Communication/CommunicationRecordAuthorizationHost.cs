using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Delivery;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Jobs;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Api.Communication;

/// <summary>
/// In-process host over the REAL <c>MapCommunicationEndpoints</c> / <c>MapCommunicationTemplateEndpoints</c> (task 161).
/// Substitutes only the module boundaries the communication contract tests already use (ADR-038): the caller
/// resolver, the app-only entity service, the impersonated query, the identity resolver, the delegated user client,
/// the access data source behind the REAL AuthorizationService, the virtual seams of CallerRecordAccessProbe, the
/// channel senders, the document metadata service, the association rung set, the impersonated record-write
/// boundary (<c>IFieldMappingDataverseService</c>) and the SPE download. No HTTP mocks.
/// </summary>
public sealed class CommunicationRecordAuthorizationHost : WebApplicationFactory<Program>
{
    public static readonly Guid CallerSystemUserId = Guid.Parse("16116116-1611-6116-1161-161161161161");
    public const string CallerToken = "caller-token-161";

    public Mock<IGenericEntityService> Entities { get; } = new();
    public Mock<ICallerSystemUserResolver> Callers { get; } = new();
    public FakeImpersonatedQuery Query { get; } = new();
    public Mock<ISystemUserIdentityResolver> Identity { get; } = new();
    public RecordingProbe Probe { get; } = new();
    public ScriptedCoreRecords CoreRecords { get; } = new();
    public RecordingAccessDataSource Access { get; } = new();
    public Mock<IDataverseUserClient> UserClient { get; } = new();
    public RecordingChannelSender EmailSender { get; } = new(CommunicationType.Email);
    public RecordingChannelSender MessageSender { get; } = new(CommunicationType.Message);
    public Mock<IDocumentDataverseService> Documents { get; } = new();
    public Mock<ICommunicationDataverseService> CommunicationData { get; } = new();
    public ScriptedRung Rung { get; } = new();
    public Mock<IEmailTemplateService> Templates { get; } = new();
    public Mock<IGraphClientFactory> Graph { get; } = new();

    /// <summary>#5096: the clock the time limit of the after-create step runs on. The system clock, unless a test drives that limit itself.</summary>
    public TimeProvider AfterCreateStepTime { get; set; } = TimeProvider.System;

    /// <summary>
    /// #4211: the record share seam. The real one calls a Dataverse this host does not have, so every call faulted; the Message
    /// send's sender-read check (an unfiled reply into a thread not anchored to a record) would read that fault as "could not be
    /// checked" and fail the send. Answers Read by default: who can read the message is not this suite's subject.
    /// </summary>
    public Mock<Sprk.Bff.Api.Services.Access.IDataverseRecordShareService> Shares { get; } = new();

    /// <summary>
    /// The host's <see cref="Sprk.Bff.Api.Infrastructure.Cache.ITenantCache"/>: the email tool's idempotency entries and in-flight lock live here, so one test's send under a
    /// key would otherwise make the next test's send under the same key a replay ("Email already sent with this key"). A process-local
    /// stand-in (the real TenantCache over the in-memory distributed cache has no clear), emptied by <see cref="Reset"/>.
    /// </summary>
    public Sprk.Bff.Api.Tests.Infrastructure.Cache.InMemoryTenantCache TenantCache { get; } = new();

    /// <summary>The impersonated record-write boundary behind <c>IActionSeam.UpdateRecordAsync</c> (the Job B/C writes).</summary>
    public Mock<IFieldMappingDataverseService> FieldMapping { get; } = new();

    /// <summary>
    /// Task 146's ONE owner resolver at its module boundary (sweep integration): the app-only rows these routes write
    /// (messages, review/audit rows, tasks, threads) are owned by the team it names. Ownership is not this suite's subject —
    /// 146's own tests drive the real resolver — so a fixed team answers, and every authorized path completes as it did
    /// before 146 landed.
    /// </summary>
    public Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble Ownership { get; } = new();

    public List<(string DriveId, string ItemId)> Downloads { get; } = new();

    /// <summary>The bytes every download returns; <see cref="Reset"/> puts back the start of a PDF.</summary>
    public byte[] DownloadContent { get; set; } = PdfStart;

    private static readonly byte[] PdfStart = { 0x25, 0x50, 0x44, 0x46 };

    /// <summary>
    /// bff-performance-r1 task 021 (owner decision #d021): the job queue, a recording double that accepts every submit, as
    /// production's queue does. An interactive email queues its post-send work (<c>CommunicationPostSend</c>); without this double the
    /// REAL submission service on a fake namespace never answered, so every send waited the 2 s enqueue bound and ran the work inline.
    /// </summary>
    public System.Collections.Concurrent.ConcurrentQueue<JobContract> SubmittedJobs { get; } = new();

    /// <summary>
    /// Task 188 round 4b: what the BFF's app-only identity reads for THE external document narrowing (the REAL predicate
    /// behind the real seam). The caller is internal by default (<see cref="Identity"/>), so nothing is read.
    /// </summary>
    internal AppOnlyDocumentWorld World { get; private set; } = new();

    /// <summary>
    /// #4948: the rows the app-only identity created in the current test, by table and id. A read of one answers the row as it was written, as
    /// Dataverse does, so what a route reads after its own create is read (and counted) here too.
    /// </summary>
    public System.Collections.Concurrent.ConcurrentDictionary<(string Table, Guid Id), DataverseEntity> CreatedRows { get; } = new();

    /// <summary>
    /// The core-ancestor resolver of this host: <see cref="CoreRecords"/> says what a seeded record belongs to, and a row created in the
    /// current test answers from <see cref="Entities"/>, as in production, where the resolver reads through the same service.
    /// </summary>
    /// <param name="entities">The service a created row is read through (a counting wrapper); <see cref="Entities"/> by default.</param>
    internal Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver CoreAncestors(IGenericEntityService? entities = null) =>
        CoreRecords.Resolver(CreatedRows.ContainsKey, entities ?? Entities.Object);

    private Guid StoreCreated(DataverseEntity sent)
    {
        var row = new DataverseEntity(sent.LogicalName, sent.Id == Guid.Empty ? Guid.NewGuid() : sent.Id);
        foreach (var (column, value) in sent.Attributes) row[column] = value;
        CreatedRows[(row.LogicalName, row.Id)] = row;
        return row.Id;
    }

    /// <summary>The columns asked for of a created row, with its version; an empty row of the asked-for record for any other id.</summary>
    private DataverseEntity Read(string table, Guid id, string[]? columns)
    {
        var read = new DataverseEntity(table, id);
        if (!CreatedRows.TryGetValue((table, id), out var row)) return read;
        foreach (var column in (columns ?? []).Where(row.Contains)) read[column] = row[column];
        if (columns?.Contains("versionnumber") == true) read["versionnumber"] = 1L;
        return read;
    }

    private Task Write(string table, Guid id, Dictionary<string, object> fields)
    {
        if (CreatedRows.TryGetValue((table, id), out var row))
        {
            foreach (var (column, value) in fields) row[column] = value is DBNull ? null : value;
        }

        return Task.CompletedTask;
    }

    /// <summary>Restores every substitute to its defaults: a resolved internal caller, nothing granted, nothing visible.</summary>
    public void Reset()
    {
        Entities.Reset();
        AfterCreateStepTime = TimeProvider.System;
        CreatedRows.Clear();
        Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        Entities.Setup(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DataverseEntity row, CancellationToken _) => StoreCreated(row));
        Entities.Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) => Write(table, id, fields));
        Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string _, Dictionary<string, object> fields, CancellationToken _) => Write(table, id, fields));
        // A created row answers as written; any other app-only read an empty row of the asked-for record (tests override the ones they assert on).
        Entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string logicalName, Guid id, string[] columns, CancellationToken _) => Read(logicalName, id, columns));

        Callers.Reset();
        Callers.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(CallerSystemUserId.ToString("D")));

        Identity.Reset();
        Identity.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        Query.Reset();
        Probe.Reset();
        CoreRecords.Reset();
        Access.Reset();
        UserClient.Reset();
        EmailSender.Reset();
        MessageSender.Reset();
        Documents.Reset();
        CommunicationData.Reset();
        CommunicationData.Setup(c => c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserId);
        Rung.Reset();
        Templates.Reset();
        Graph.Reset();
        FieldMapping.Reset();
        Shares.Reset();
        Shares.Setup(s => s.GetPrincipalRightsOrUnknownAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AccessRights?)AccessRights.Read);
        TenantCache.Clear();
        Downloads.Clear();
        DownloadContent = PdfStart;
        SubmittedJobs.Clear();
        World = new AppOnlyDocumentWorld();
    }

    // ── Request helpers ───────────────────────────────────────────────────────────────────────

    public static HttpRequestMessage Request(HttpMethod method, string url, object? body = null, bool withToken = true, bool withOid = true, bool appShaped = false, bool anonymous = false)
    {
        var request = new HttpRequestMessage(method, url);
        if (withToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CallerToken);
        }

        if (!withOid)
        {
            request.Headers.Add(RecordAuthTestAuthHandler.NoOidHeader, "1");
        }

        if (appShaped)
        {
            request.Headers.Add(RecordAuthTestAuthHandler.AppShapedHeader, "1");
        }

        if (anonymous)
        {
            request.Headers.Add(RecordAuthTestAuthHandler.AnonymousHeader, "1");
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        using var client = CreateClient();
        return await client.SendAsync(request);
    }

    /// <summary>A problem body with its correlation/trace identifiers removed — the only fields allowed to differ.</summary>
    public static async Task<string> NormalizedBodyAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        var node = JsonNode.Parse(text);
        if (node is JsonObject obj)
        {
            obj.Remove("correlationId");
            obj.Remove("traceId");
            if (obj["extensions"] is JsonObject ext)
            {
                ext.Remove("correlationId");
                ext.Remove("traceId");
            }
        }

        return node?.ToJsonString() ?? text;
    }

    /// <summary>Seeds the Graph metadata cache so the attachment download's metadata read is a cache hit (no Graph).</summary>
    public async Task SeedAttachmentAsync(Guid documentId, string driveId, string itemId)
    {
        Documents.Setup(d => d.GetDocumentAsync(documentId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = documentId.ToString(),
                Name = "brief.pdf",
                FileName = "brief.pdf",
                MimeType = "application/pdf",
                GraphDriveId = driveId,
                GraphItemId = itemId,
            });

        var cache = Services.GetRequiredService<GraphMetadataCache>();
        var now = DateTimeOffset.UtcNow;
        await cache.SetFileMetadataAsync(driveId, itemId,
            new FileHandleDto(itemId, "brief.pdf", null, 1024, now, now, null, false, null));
    }

    // ── Host ──────────────────────────────────────────────────────────────────────────────────

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(config =>
        {
            var dict = new Dictionary<string, string?>
            {
                ["ConnectionStrings:ServiceBus"] = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=test;SharedAccessKey=test",
                ["Cors:AllowedOrigins:0"] = "https://localhost:5173",
                ["UAMI_CLIENT_ID"] = "test-client-id",
                ["TENANT_ID"] = "test-tenant-id",
                ["API_APP_ID"] = "test-app-id",
                ["API_CLIENT_SECRET"] = "test-secret",
                ["AzureAd:Instance"] = "https://login.microsoftonline.com/",
                ["AzureAd:TenantId"] = "test-tenant-id",
                ["AzureAd:ClientId"] = "test-app-id",
                ["AzureAd:Audience"] = "api://test-app-id",
                ["Graph:TenantId"] = "test-tenant-id",
                ["Graph:ClientId"] = "test-client-id",
                ["Graph:ClientSecret"] = "test-client-secret",
                ["Graph:ManagedIdentity:Enabled"] = "false",
                ["Graph:Scopes:0"] = "https://graph.microsoft.com/.default",
                ["Dataverse:EnvironmentUrl"] = "https://test.crm.dynamics.com",
                ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
                ["Dataverse:ClientId"] = "test-client-id",
                ["Dataverse:ClientSecret"] = "test-client-secret",
                ["Dataverse:TenantId"] = "test-tenant-id",
                ["ServiceBus:ConnectionString"] = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=test;SharedAccessKey=test",
                ["ServiceBus:QueueName"] = "sdap-jobs",
                ["DocumentIntelligence:Enabled"] = "true",
                ["DocumentIntelligence:OpenAiEndpoint"] = "https://test.openai.azure.com/",
                ["DocumentIntelligence:OpenAiKey"] = "test-key",
                ["DocumentIntelligence:OpenAiDeployment"] = "gpt-4o",
                ["Analysis:Enabled"] = "true",
                ["DocumentIntelligence:AiSearchEndpoint"] = "https://test.search.windows.net",
                ["DocumentIntelligence:AiSearchKey"] = "test-search-key",
                ["OfficeRateLimit:Enabled"] = "false",
                ["Redis:Enabled"] = "false",
                ["Redis:AllowInMemoryFallback"] = "true",
                ["ModelSelector:DefaultModel"] = "gpt-4o",
                ["AzureOpenAI:Endpoint"] = "https://test.openai.azure.com/",
                ["AzureOpenAI:ChatModelName"] = "gpt-4o",
                ["DocumentIntelligence:RecordMatchingEnabled"] = "true",
                ["AiSearchResilience:MaxRetryAttempts"] = "3",
                ["AiSearchResilience:CircuitBreakerFailureThreshold"] = "5",
                ["AiSearchResilience:CircuitBreakerDuration"] = "00:00:30",
                ["GraphResilience:MaxRetryAttempts"] = "3",
                ["GraphResilience:RetryDelay"] = "00:00:01",
                ["GraphResilience:CircuitBreakerFailureThreshold"] = "5",
                ["GraphResilience:CircuitBreakerDuration"] = "00:00:30",
                ["SpeAdmin:KeyVaultUri"] = "https://test.vault.azure.net/",
                ["ManagedIdentity:ClientId"] = "test-managed-identity-client-id",
                ["CosmosPersistence:Endpoint"] = "https://test.documents.azure.com:443/",
                ["CosmosPersistence:DatabaseName"] = "spaarke-ai-test",
                ["AgentService:Enabled"] = "false",
                ["AgentService:Endpoint"] = "https://test.services.ai.azure.com/api/projects/test-project",
                ["AgentService:AgentId"] = "test-agent-id",
                ["AgentService:MaxConcurrency"] = "4",
                ["AgentService:ThreadCacheExpiryMinutes"] = "60",
                // The shared-mailbox send resolves its sender from this list (ApprovedSenderValidator).
                ["Communication:ApprovedSenders:0:Email"] = "noreply@contoso.com",
                ["Communication:ApprovedSenders:0:DisplayName"] = "Contoso Notifications",
                ["Communication:ApprovedSenders:0:IsDefault"] = "true",
                ["Communication:DefaultMailbox"] = "noreply@contoso.com",
            };
            config.AddInMemoryCollection(dict!);
        });

        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = false;
            options.ValidateOnBuild = false;
        });

        builder.ConfigureTestServices(services =>
        {
            services.UseStubTokenCredential();

            services.AddAuthentication("Test")
                .AddScheme<AuthenticationSchemeOptions, RecordAuthTestAuthHandler>("Test", _ => { });
            services.AddDistributedMemoryCache();
            services.RemoveAll<Sprk.Bff.Api.Infrastructure.Cache.ITenantCache>();
            services.AddSingleton<Sprk.Bff.Api.Infrastructure.Cache.ITenantCache>(TenantCache);
            services.PostConfigure<AuthenticationOptions>(o =>
            {
                o.DefaultAuthenticateScheme = "Test";
                o.DefaultChallengeScheme = "Test";
            });

            services.RemoveAll<IHostedService>();

            services.RemoveAll<IGenericEntityService>();
            services.AddSingleton(Entities.Object);
            services.RemoveAll<ICallerSystemUserResolver>();
            services.AddScoped(_ => Callers.Object);
            services.RemoveAll<IImpersonatedCommunicationQuery>();
            services.AddSingleton<IImpersonatedCommunicationQuery>(Query);
            services.RemoveAll<ISystemUserIdentityResolver>();
            services.AddSingleton(Identity.Object);
            services.RemoveAll<CallerRecordAccessProbe>();
            services.AddSingleton<CallerRecordAccessProbe>(Probe);
            services.RemoveAll<Sprk.Bff.Api.Services.Access.IDataverseRecordShareService>();
            services.AddSingleton(Shares.Object);
            // The message row this host answers names no owner and no pair, so the real grant cannot learn who reads it: as with the
            // sender's rights above, the join's readers read back by default (the caller).
            services.RemoveAll<IDirectThreadAccessService>();
            services.AddSingleton<IDirectThreadAccessService>(sp =>
                new KnownJoinReaders(ActivatorUtilities.CreateInstance<DirectThreadAccessService>(sp)));
            services.RemoveAll<IAccessDataSource>();
            services.AddSingleton<IAccessDataSource>(Access);
            services.RemoveAll<InternalRouteDocumentNarrowing>();
            services.AddScoped<InternalRouteDocumentNarrowing>(_ => (ids, ct) => World.Narrowing(ids, ct));
            services.RemoveAll<IDataverseUserClient>();
            services.AddSingleton(UserClient.Object);
            services.RemoveAll<ICommunicationChannelSender>();
            services.AddSingleton<ICommunicationChannelSender>(EmailSender);
            services.AddSingleton<ICommunicationChannelSender>(MessageSender);
            services.RemoveAll<IDocumentDataverseService>();
            services.AddSingleton(Documents.Object);
            // T227d: app-only SPE reads pass the ownership guard; these tests are about record authorization, so the guard
            // admits every container (tests/integration/tenant covers its refusals).
            services.RemoveAll<SpeContainerOwnershipGuard>();
            services.AddSingleton(sp => TestSpeOwnership.AllowAll(sp.GetRequiredService<IGraphClientFactory>()));
            services.RemoveAll<ICommunicationDataverseService>();
            services.AddSingleton(CommunicationData.Object);
            services.RemoveAll<IAssociationRung>();
            services.AddSingleton<IAssociationRung>(Rung);
            services.RemoveAll<IEmailTemplateService>();
            services.AddSingleton(Templates.Object);
            services.RemoveAll<IGraphClientFactory>();
            services.AddSingleton(Graph.Object);
            services.RemoveAll<IFieldMappingDataverseService>();
            services.AddSingleton(FieldMapping.Object);
            services.RemoveAll<SpeFileStore>();
            services.AddScoped<SpeFileStore>(sp => new StubSpeFileStore(
                sp.GetRequiredService<ContainerOperations>(),
                sp.GetRequiredService<DriveItemOperations>(),
                sp.GetRequiredService<UploadSessionManager>(),
                sp.GetRequiredService<UserOperations>(),
                Downloads,
                () => DownloadContent));

            // The FR-26 core-ancestor stamp probes live metadata; the in-memory resolver derives only what CoreRecords says (nothing).
            services.RemoveAll<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>();
            services.AddSingleton(CoreAncestors());
            services.RemoveAll<Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp>();
            services.AddSingleton(sp => new Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp(
                sp.GetRequiredService<Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper>(), new StepTime(this)));

            services.RemoveAll<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>();
            services.AddSingleton<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>(Ownership);
            // Batch-4 integration (task 166): every app-only attachment download first verifies the document's pointer.
            // The seeded attachments live in "b!drive-161", which this world's business unit stamps; the pointer check is
            // not this host's subject (DocumentPointerContainerCheckTests is).
            services.RemoveAll<Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver>();
            services.AddSingleton(TestRecordContainerResolver.ForBusinessUnitContainers("b!drive-161"));

            // Task 021 (#d021): the job queue answers, as production's does (see SubmittedJobs).
            var jobs = new Mock<JobSubmissionService>(MockBehavior.Loose,
                Options.Create(new Sprk.Bff.Api.Configuration.ServiceBusOptions { QueueName = "sdap-jobs" }),
                NullLogger<JobSubmissionService>.Instance,
                new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
            jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
                .Callback((JobContract job, CancellationToken _) => SubmittedJobs.Enqueue(job))
                .Returns(Task.CompletedTask);
            services.RemoveAll<JobSubmissionService>();
            services.AddSingleton(jobs.Object);

            var dataverseServiceMock = new Mock<IDataverseService>();
            dataverseServiceMock.Setup(d => d.TestConnectionAsync()).ReturnsAsync(true);
            services.RemoveAll<IDataverseService>();
            services.AddSingleton(dataverseServiceMock.Object);
        });
    }
}

/// <summary>The after-create step is a singleton and the host is shared, so its timers come from whichever clock the test has set.</summary>
internal sealed class StepTime(CommunicationRecordAuthorizationHost host) : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        host.AfterCreateStepTime.CreateTimer(callback, state, dueTime, period);
}

/// <summary>Authenticates every request as one internal caller; a header strips the oid to exercise the identity filter.</summary>
internal sealed class RecordAuthTestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string NoOidHeader = "X-Test-No-Oid";

    /// <summary>An app-only token's shape: sub == oid and an app role, no scp, no idtyp (the shape this tenant issues).</summary>
    public const string AppShapedHeader = "X-Test-App-Shaped";

    /// <summary>
    /// No authenticated caller at all (owner decision 2026-12-12, bff-test-host-sharing-r1 task 036): the handler answers
    /// <see cref="AuthenticateResult.NoResult"/>, so the route's own challenge answers 401. Keyed on this header only, never on a missing
    /// Authorization header: a request with no token is still authenticated here (the no-bearer-token contract case relies on it).
    /// </summary>
    public const string AnonymousHeader = "X-Test-Anonymous";

    public RecordAuthTestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : base(options, logger, encoder) { }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers.ContainsKey(AnonymousHeader))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim>
        {
            new("tid", "test-tenant-id"),
            new("preferred_username", "caller@contoso.com"),
        };
        if (!Request.Headers.ContainsKey(NoOidHeader))
        {
            claims.Add(new Claim("oid", "0a1b2c3d-0000-4000-8000-000000000161"));
        }

        if (Request.Headers.ContainsKey(AppShapedHeader))
        {
            claims.Add(new Claim("sub", "0a1b2c3d-0000-4000-8000-000000000161"));
            claims.Add(new Claim("roles", "Mail.Send"));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "Test")));
    }
}

/// <summary>
/// <see cref="IImpersonatedCommunicationQuery"/> answering from a table of rows the CALLER can see, keyed by
/// (entity set, the id in the query's <c>$filter</c>). An absent key is an empty result — exactly how Dataverse
/// answers an impersonated read of a row the caller cannot see, or one that does not exist.
/// </summary>
public sealed class FakeImpersonatedQuery : IImpersonatedCommunicationQuery
{
    private static readonly System.Text.RegularExpressions.Regex IdInFilter = new(
        @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b");

    private readonly Dictionary<(string Set, Guid Id), Dictionary<string, JsonElement>> _rows = new();

    public List<(string Set, string? OData, Guid Caller)> Calls { get; } = new();

    /// <summary>When set, a query on this entity set throws (a read fault).</summary>
    public string? ThrowOnSet { get; set; }

    /// <summary>When true, every query throws.</summary>
    public bool ThrowOnEverySet { get; set; }

    /// <summary>When set, a query whose OData text contains this fragment throws (a fault on ONE read of a set, not all).</summary>
    public string? ThrowWhenQueryContains { get; set; }

    public void Reset()
    {
        _rows.Clear();
        Calls.Clear();
        ThrowOnSet = null;
        ThrowOnEverySet = false;
        ThrowWhenQueryContains = null;
    }

    /// <summary>Makes a row visible to the caller. <paramref name="columns"/> is JSON for the row's other columns.</summary>
    public void Visible(string set, Guid id, string? columns = null)
    {
        var row = string.IsNullOrWhiteSpace(columns)
            ? new Dictionary<string, JsonElement>()
            : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(columns)!;
        _rows[(set, id)] = row;
    }

    public Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(
        string entitySetName, string? odataQuery, Guid callerSystemUserId, CancellationToken ct)
    {
        Calls.Add((entitySetName, odataQuery, callerSystemUserId));
        if (ThrowOnEverySet || ThrowOnSet == entitySetName
            || (ThrowWhenQueryContains is not null && (odataQuery ?? string.Empty).Contains(ThrowWhenQueryContains, StringComparison.Ordinal)))
        {
            throw new HttpRequestException($"impersonated read of {entitySetName} faulted");
        }

        var match = IdInFilter.Match(odataQuery ?? string.Empty);
        if (match.Success && _rows.TryGetValue((entitySetName, Guid.Parse(match.Value)), out var row))
        {
            return Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>(new[] { row });
        }

        return Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>(Array.Empty<Dictionary<string, JsonElement>>());
    }
}

/// <summary>
/// <see cref="CallerRecordAccessProbe"/> at its virtual seams: answers from a rights table and a held-privilege set and
/// records every question. Like the real probe, a missing caller token answers None / "not held".
/// </summary>
public sealed class RecordingProbe : CallerRecordAccessProbe
{
    private readonly Dictionary<(string Set, Guid Id), AccessRights> _rights = new();
    private readonly HashSet<string> _privileges = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> _unanswered = new();

    public RecordingProbe()
        : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
    }

    public List<string> Calls { get; } = new();

    public Exception? ThrowOnEveryCall { get; set; }

    /// <summary>The question on several records at once comes back one answer short.</summary>
    public bool LeaveOutTheLastAnswer { get; set; }

    public void Reset()
    {
        _rights.Clear();
        _privileges.Clear();
        _unanswered.Clear();
        LeaveOutTheLastAnswer = false;
        HangsFromQuestion = null;
        StopsWithItsToken = false;
        Calls.Clear();
        ThrowOnEveryCall = null;
    }

    public void Grant(string set, Guid id, AccessRights rights) => _rights[(set, id)] = rights;

    public void Hold(string privilege) => _privileges.Add(privilege);

    /// <summary>Dataverse does not answer the rights question on this record (a throttle, a time-out).</summary>
    public void DoNotAnswer(Guid id) => _unanswered.Add(id);

    /// <summary>#4953: from this question on, a rights question does not end; it stops with its token only when <see cref="StopsWithItsToken"/>.</summary>
    public int? HangsFromQuestion { get; set; }

    public bool StopsWithItsToken { get; set; }

    public override Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
        string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
    {
        Calls.Add($"rights {entitySet}({recordId})");
        if (HangsFromQuestion is { } from && Calls.Count >= from)
            return new TaskCompletionSource<AccessRights?>().Task.WaitAsync(StopsWithItsToken ? ct : CancellationToken.None);
        return ThrowOnEveryCall is not null
            ? Task.FromException<AccessRights?>(ThrowOnEveryCall)
            : Task.FromResult(string.IsNullOrEmpty(callerBearerToken) || _unanswered.Contains(recordId)
                ? (AccessRights?)null
                : Answer(callerBearerToken, entitySet, recordId));
    }

    public override Task<AccessRights> GetCallerRightsAsync(
        string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
    {
        Calls.Add($"rights {entitySet}({recordId})");
        return ThrowOnEveryCall is not null
            ? Task.FromException<AccessRights>(ThrowOnEveryCall)
            : Task.FromResult(Answer(callerBearerToken, entitySet, recordId));
    }

    public override Task<IReadOnlyList<AccessRights>> GetCallerRightsForRecordsAsync(
        string? callerBearerToken, IReadOnlyList<(string EntitySet, Guid RecordId)> targets, CancellationToken ct = default)
    {
        foreach (var t in targets)
        {
            Calls.Add($"rights {t.EntitySet}({t.RecordId})");
        }

        return ThrowOnEveryCall is not null
            ? Task.FromException<IReadOnlyList<AccessRights>>(ThrowOnEveryCall)
            : Task.FromResult<IReadOnlyList<AccessRights>>(
                targets.SkipLast(LeaveOutTheLastAnswer ? 1 : 0).Select(t => Answer(callerBearerToken, t.EntitySet, t.RecordId)).ToArray());
    }

    public override Task<bool> CallerHoldsPrivilegeAsync(
        string? callerBearerToken, string privilegeName, CancellationToken ct = default)
    {
        Calls.Add($"privilege {privilegeName}");
        return ThrowOnEveryCall is not null
            ? Task.FromException<bool>(ThrowOnEveryCall)
            : Task.FromResult(!string.IsNullOrEmpty(callerBearerToken) && _privileges.Contains(privilegeName));
    }

    private AccessRights Answer(string? token, string set, Guid id) =>
        string.IsNullOrEmpty(token) ? AccessRights.None : _rights.GetValueOrDefault((set, id), AccessRights.None);
}

/// <summary>The core record (matter) a child record belongs to, as the REAL core-ancestor resolver reads it.</summary>
public sealed class ScriptedCoreRecords
{
    /// <summary>Record id → the matter it belongs to. A record that is not here belongs to none.</summary>
    public Dictionary<Guid, Guid> MatterOf { get; } = new();

    /// <summary>Record id → the work assignment it belongs to.</summary>
    public Dictionary<Guid, Guid> WorkAssignmentOf { get; } = new();

    /// <summary>Record id → the IP family it belongs to.</summary>
    public Dictionary<Guid, Guid> IpFamilyOf { get; } = new();

    /// <summary>Record id → the IP right it is filed under; its family is the right's (<see cref="IpFamilyOf"/>).</summary>
    public Dictionary<Guid, Guid> IpRightOf { get; } = new();

    /// <summary>Thrown by every read when set.</summary>
    public Exception? Fault { get; set; }

    public List<Guid> Reads { get; } = new();

    public void Reset()
    {
        MatterOf.Clear();
        WorkAssignmentOf.Clear();
        IpFamilyOf.Clear();
        IpRightOf.Clear();
        Reads.Clear();
        Fault = null;
    }

    /// <param name="isCreated">Whether a row was created in this test: it is read through <paramref name="entities"/>, not from here.</param>
    /// <param name="entities">The app-only Dataverse service.</param>
    internal Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver Resolver(
        Func<(string Table, Guid Id), bool>? isCreated = null, IGenericEntityService? entities = null)
    {
        var rows = new Mock<IGenericEntityService>();
        rows.Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(async (string table, Guid id, string[] columns, CancellationToken ct) =>
            {
                if (entities is not null && isCreated?.Invoke((table, id)) == true)
                    return await entities.RetrieveAsync(table, id, columns, ct);

                Reads.Add(id);
                if (Fault is not null) throw Fault;
                var row = new DataverseEntity(table, id);
                if (IpRightOf.TryGetValue(id, out var rightId))
                    row["sprk_regardingipright"] = new EntityReference("sprk_ipright", rightId);
                foreach (var (root, rootOf) in new[]
                         {
                             ("sprk_matter", MatterOf), ("sprk_workassignment", WorkAssignmentOf), ("sprk_ipfamily", IpFamilyOf),
                         })
                {
                    if (!rootOf.TryGetValue(id, out var rootId))
                        continue;
                    var column = Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.IntermediateRootColumns[table]
                        .First(c => c.RootEntity == root).Column;
                    row[column] = new EntityReference(root, rootId);
                }

                return row;
            });
        return new Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver(
            rows.Object,
            // Every root column, and the columns that say what a row of this table is filed under.
            (table, _) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(
                CoreAncestorResolverFixtures.AllRootColumns.Concat(
                    Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.StampSourceColumns.GetValueOrDefault(table)?.Select(c => c.Column) ?? []),
                StringComparer.OrdinalIgnoreCase)),
            NullLogger<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>.Instance);
    }
}

/// <summary>
/// Hand-written <see cref="IAccessDataSource"/> behind the REAL AuthorizationService + OperationAccessRule: answers
/// the document path (operation "read") from a rights table and records every question.
/// </summary>
public sealed class RecordingAccessDataSource : IAccessDataSource
{
    private readonly Dictionary<Guid, AccessRights> _documents = new();

    public List<Guid> DocumentCalls { get; } = new();

    public Exception? ThrowOnEveryCall { get; set; }

    public void Reset()
    {
        _documents.Clear();
        DocumentCalls.Clear();
        ThrowOnEveryCall = null;
    }

    public void GrantDocument(Guid id, AccessRights rights) => _documents[id] = rights;

    public Task<AccessSnapshot> GetUserAccessAsync(
        string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default)
    {
        var id = Guid.Parse(resourceId);
        DocumentCalls.Add(id);
        if (ThrowOnEveryCall is not null)
        {
            return Task.FromException<AccessSnapshot>(ThrowOnEveryCall);
        }

        return Task.FromResult(new AccessSnapshot
        {
            UserId = userId,
            ResourceId = resourceId,
            AccessRights = string.IsNullOrEmpty(userAccessToken) ? AccessRights.None : _documents.GetValueOrDefault(id, AccessRights.None),
        });
    }

    public Task<AccessSnapshot> GetRecordAccessAsync(
        string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default) =>
        Task.FromResult(new AccessSnapshot { UserId = userId, ResourceId = recordId.ToString(), AccessRights = AccessRights.None });
}

/// <summary>A channel sender that records what it was asked to send — no Graph, no ACS.</summary>
public sealed class RecordingChannelSender : ICommunicationChannelSender
{
    public RecordingChannelSender(CommunicationType type) => SupportedType = type;

    public CommunicationType SupportedType { get; }

    public List<ChannelSendRequest> Sent { get; } = new();

    public void Reset() => Sent.Clear();

    public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
    {
        Sent.Add(request);
        return Task.FromResult(new ChannelSendResult
        {
            FromAddress = request.FromAddress,
            ProviderMessageId = "<sent-161@contoso.com>",
        });
    }
}

/// <summary>A deterministic association rung (the engine's DI plugin point) emitting scripted matches.</summary>
public sealed class ScriptedRung : IAssociationRung
{
    public RungKind Kind => RungKind.ExplicitReference;

    public int Order => 0;

    public List<RungMatch> Matches { get; } = new();

    public int Evaluations { get; private set; }

    public void Reset()
    {
        Matches.Clear();
        Evaluations = 0;
    }

    public Task<IReadOnlyList<RungMatch>> EvaluateAsync(NormalizedMessage message, AssociationContext context, CancellationToken ct)
    {
        Evaluations++;
        return Task.FromResult<IReadOnlyList<RungMatch>>(Matches.ToArray());
    }
}

/// <summary>The REAL Direct thread access service, whose grant at a join also answers that the message's readers were read.</summary>
internal sealed class KnownJoinReaders(IDirectThreadAccessService inner) : IDirectThreadAccessService
{
    public Task<Guid> FindOrCreateDirectThreadAsync(Guid callerSystemUserId, Guid otherSystemUserId, CancellationToken ct = default) =>
        inner.FindOrCreateDirectThreadAsync(callerSystemUserId, otherSystemUserId, ct);

    public Task<IReadOnlyList<Guid>> GetParticipantSystemUserIdsAsync(Guid threadId, CancellationToken ct = default) =>
        inner.GetParticipantSystemUserIdsAsync(threadId, ct);

    public Task GrantMessageAccessAsync(Guid communicationId, ThreadAssignment assignment, CancellationToken ct = default)
    {
        assignment.JoinReaders?.Decide([CommunicationRecordAuthorizationHost.CallerSystemUserId]);
        return inner.GrantMessageAccessAsync(communicationId, assignment, ct);
    }

    public Task GrantMessageAttachmentAccessAsync(Guid communicationId, ThreadAssignment assignment, CancellationToken ct = default) =>
        inner.GrantMessageAttachmentAccessAsync(communicationId, assignment, ct);
}

/// <summary>SPE facade with the download replaced (the metadata read is served from the seeded Graph metadata cache).</summary>
internal sealed class StubSpeFileStore : SpeFileStore
{
    private readonly List<(string DriveId, string ItemId)> _downloads;
    private readonly Func<byte[]> _content;

    public StubSpeFileStore(
        ContainerOperations containerOps,
        DriveItemOperations driveItemOps,
        UploadSessionManager uploadManager,
        UserOperations userOps,
        List<(string DriveId, string ItemId)> downloads,
        Func<byte[]> content)
        : base(containerOps, driveItemOps, uploadManager, userOps)
    {
        _downloads = downloads;
        _content = content;
    }

    public override Task<Stream?> DownloadFileAsync(string driveId, string itemId, CancellationToken ct = default)
    {
        _downloads.Add((driveId, itemId));
        return Task.FromResult<Stream?>(new MemoryStream(_content()));
    }
}
