using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Mocks;
using Sprk.Bff.Api.Tests.Services.Compose;
using Sprk.Bff.Api.Tests.Shared.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
// Services.Jobs also declares a JobStatus, which collides with Models.Office.JobStatus this file uses throughout.
using JobSubmissionService = Sprk.Bff.Api.Services.Jobs.JobSubmissionService;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// Integration tests for Office endpoints using WebApplicationFactory.
/// Tests the full HTTP request/response cycle including routing, filters, and serialization.
/// </summary>
[Trait("status", "repaired")]
public class OfficeEndpointsContractTests
    : SharedHostTest<OfficeJobOwnershipSharedHost>, IClassFixture<OfficeJobOwnershipSharedHost>
{
    private readonly OfficeJobOwnershipSharedHost _factory;
    private readonly HttpClient _client;

    public OfficeEndpointsContractTests(OfficeJobOwnershipSharedHost factory)
        : base(factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    #region Save Endpoint Tests

    // Un-skipped by task 016. Root cause per notes/016-fixture-diagnosis.md §1: the fixture had NO
    // working stand-in for the save pipeline's Dataverse/SPE/Service-Bus collaborators
    // (RecordContainerResolver → ISecurableEntityRegistry, SpeFileStore upload, OfficeJobQueue's
    // ServiceBusClient, and IDataverseService's CreateDocumentAsync/CreateProcessingJobAsync), all
    // now doubled in OfficeTestWebAppFactory.ConfigureTestServices. A SEPARATE, previously-unrecorded
    // defect was also found empirically (§F.3): "sprk_matter" fails ValidateSaveRequest's association
    // check, which accepts only the FRIENDLY entity names ("matter", "project", ...) — see the type
    // comment on OfficeEndpoints.ValidateSaveRequest. "matter" below is the corrected arrangement, not
    // a weakened assertion; the response-shape assertions are unchanged.
    [Fact]
    public async Task Post_OfficeSave_WithValidRequest_Returns202Accepted()
    {
        // Arrange
        var request = new SaveRequest
        {
            ContentType = SaveContentType.Email,
            Email = new EmailMetadata
            {
                Subject = "Test Email Subject",
                SenderEmail = "sender@test.com",
                SenderName = "Test Sender"
            },
            TargetEntity = new SaveEntityReference
            {
                EntityType = "matter",
                EntityId = Guid.NewGuid()
            }
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/office/save", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var result = await response.Content.ReadFromJsonAsync<SaveResponse>();
        result.Should().NotBeNull();
        result!.Success.Should().BeTrue();
        result.JobId.Should().NotBe(Guid.Empty);
        result.StatusUrl.Should().Contain("/api/office/jobs/");
        result.StreamUrl.Should().Contain("/stream");
    }

    // Un-skipped by task 016. The recorded skip reason ("test auth handler always authenticates") was
    // STALE (§F.3): TestAuthHandler below has authenticated unconditionally UNLESS the caller sends
    // "X-Test-Unauthenticated" ever since task 073 added that branch — Post_OfficeCreateTodo_WhenUnauthenticated_Returns401
    // already exercises it successfully in this same file. The original arrangement removed the
    // "Authorization" header, which TestAuthHandler never reads, so it authenticated anyway. Switching
    // to the header the handler DOES check is the fix; the 401 assertion is unchanged and now exercises
    // the real RequireAuthorization() pipeline rather than bypassing it.
    [Fact]
    public async Task Post_OfficeSave_WithoutAuth_Returns401()
    {
        // Arrange
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-Test-Unauthenticated", "true");

        var request = new SaveRequest
        {
            ContentType = SaveContentType.Email,
            Email = new EmailMetadata
            {
                Subject = "Test Email",
                SenderEmail = "sender@test.com"
            }
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/office/save", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    #endregion

    #region Job Status Endpoint Tests

    /// <summary>
    /// A job that exists and is OWNED by the caller returns 200. Two projects independently removed this
    /// test's dependence on the hard-coded ownerless job and the <c>JobOwnershipFilter</c> fail-open it
    /// relied on (unified-access-control-r2 task 120, spaarkeai-word-add-in-r1 task 067); the 2026-09-30
    /// merge kept 067's version — see the inline comment.
    /// </summary>
    [Fact]
    public async Task Get_OfficeJobStatus_WhenCallerOwnsTheJob_Returns200()
    {
        // spaarkeai-word-add-in-r1 task 067: this test used to fetch the hard-coded job
        // 00000000-0000-0000-0000-000000000001 and assert 200 Running — i.e. it pinned the production
        // test-job BACKDOOR as the contract, which is exactly what that task deleted. A route that
        // fabricates job data for any caller is not a "known job"; it is invented state.
        //
        // The coverage intent is preserved and made honest: a job that genuinely exists AND is owned by
        // the caller returns 200 with its real status. The owner is the point — without it this asserts
        // nothing about authorization.
        var jobId = Guid.NewGuid();
        var officeService = _factory.UseOfficeServiceMock();

        var ownedJob = new JobStatusResponse
        {
            JobId = jobId,
            Status = JobStatus.Running,
            JobType = JobType.EmailSave,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = "test-user-oid"
        };

        // The filter reads the job through the no-caller overload; the handler through the caller one.
        officeService
            .Setup(s => s.GetJobStatusAsync(jobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ownedJob);
        officeService
            .Setup(s => s.GetJobStatusAsync(jobId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ownedJob);

        var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync($"/api/office/jobs/{jobId}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<JobStatusResponse>();
        result.Should().NotBeNull();
        result!.JobId.Should().Be(jobId);
        result.Status.Should().Be(JobStatus.Running);
    }

    [Fact]
    public async Task Get_OfficeJobStatus_WithUnknownJob_Returns404()
    {
        // Arrange
        var unknownJobId = Guid.NewGuid();

        // Act
        var response = await _client.GetAsync($"/api/office/jobs/{unknownJobId}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    #endregion

    #region Entity Search Endpoint Tests

    [Fact(Skip = "Requires fully mocked Dataverse search services")]
    public async Task Get_OfficeSearchEntities_ReturnsResults()
    {
        // Act
        var response = await _client.GetAsync("/api/office/search/entities?query=Acme");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<EntitySearchResponse>();
        result.Should().NotBeNull();
        result!.Results.Should().NotBeEmpty();
    }

    [Fact(Skip = "Requires fully mocked Dataverse search services")]
    public async Task Get_OfficeSearchEntities_WithEntityTypeFilter_FiltersResults()
    {
        // Act
        var response = await _client.GetAsync("/api/office/search/entities?query=Acme&entityTypes=Account");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<EntitySearchResponse>();
        result.Should().NotBeNull();
        result!.Results.Should().OnlyContain(r => r.EntityType == AssociationEntityType.Account);
    }

    [Fact(Skip = "Requires fully mocked Dataverse search services")]
    public async Task Get_OfficeSearchEntities_WithPagination_RespectsSkipTop()
    {
        // Act
        var response = await _client.GetAsync("/api/office/search/entities?query=Smith&skip=0&top=2");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<EntitySearchResponse>();
        result.Should().NotBeNull();
        result!.Results.Count.Should().BeLessOrEqualTo(2);
    }

    #endregion

    #region Quick Create Endpoint Tests

    [Fact(Skip = "Requires fully mocked Dataverse services for quick create")]
    public async Task Post_OfficeQuickCreate_Matter_Returns201Created()
    {
        // Arrange
        var request = new QuickCreateRequest
        {
            Name = "New Test Matter",
            Description = "Created from Office add-in test"
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/office/quickcreate/matter", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var result = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        result.Should().NotBeNull();
        result!.EntityType.Should().Be(QuickCreateEntityType.Matter);
        result.Name.Should().Be("New Test Matter");
        result.Id.Should().NotBe(Guid.Empty);
    }

    [Fact(Skip = "Requires fully mocked Dataverse services for quick create")]
    public async Task Post_OfficeQuickCreate_Contact_Returns201Created()
    {
        // Arrange
        var request = new QuickCreateRequest
        {
            FirstName = "Jane",
            LastName = "Doe"
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/office/quickcreate/contact", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var result = await response.Content.ReadFromJsonAsync<QuickCreateResponse>();
        result.Should().NotBeNull();
        result!.EntityType.Should().Be(QuickCreateEntityType.Contact);
        result.Name.Should().Be("Jane Doe");
    }

    [Fact(Skip = "Requires fully mocked Dataverse services for quick create")]
    public async Task Post_OfficeQuickCreate_InvalidEntityType_Returns400()
    {
        // Arrange
        var request = new QuickCreateRequest
        {
            Name = "Test"
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/office/quickcreate/invalid", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    #endregion

    #region Create To Do Endpoint Tests

    // email-communication-intelligence-r2 #3 — POST /api/office/todo creates a first-class sprk_todo
    // regarding the filed record. The name-validation + auth paths are exercised here without a real
    // Dataverse write (both return before the create); the happy path is Skip'd like the sibling
    // QuickCreate tests (needs a fully-mocked IGenericEntityService).

    [Fact]
    public async Task Post_OfficeCreateTodo_WithMissingName_Returns400()
    {
        // Arrange — a To Do with no name fails validation (OFFICE_007) BEFORE any create is attempted.
        //
        // NO caller-supplied record ids, deliberately. The route carries TodoSourceAccessFilter
        // (spaarkeai-word-add-in-r1 task 064), which read-gates every supplied id BEFORE the handler
        // runs; with none supplied there is nothing to probe, so the request reaches validation and this
        // test exercises name validation in isolation, which is what it is for. A to-do with no regarding
        // record is a legitimate personal to-do.
        var request = new CreateTodoRequest
        {
            PriorityScore = 50,
            EffortScore = 50
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/office/todo", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Post_OfficeCreateTodo_WhenUnauthenticated_Returns401()
    {
        // Arrange — X-Test-Unauthenticated makes the test auth handler fail the caller, so the group's
        // RequireAuthorization returns 401 before the handler runs.
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Unauthenticated", "true");
        var request = new CreateTodoRequest { Name = "Test To Do" };

        // Act
        var response = await client.PostAsJsonAsync("/api/office/todo", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Skip = "Requires a fully mocked IGenericEntityService for the sprk_todo create")]
    public async Task Post_OfficeCreateTodo_WithValidRequest_Returns201Created()
    {
        // Arrange
        var request = new CreateTodoRequest
        {
            Name = "Review NDA red-lines",
            Description = "From the Acme email",
            RegardingEntityType = "Matter",
            RegardingRecordId = Guid.NewGuid(),
            RegardingRecordName = "Acme Corp — NDA",
            PriorityScore = 75,
            EffortScore = 50
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/office/todo", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var result = await response.Content.ReadFromJsonAsync<CreateTodoResponse>();
        result.Should().NotBeNull();
        result!.Name.Should().Be("Review NDA red-lines");
        result.TodoId.Should().NotBe(Guid.Empty);
    }

    #endregion

    #region Health Endpoint Tests

    [Fact]
    public async Task Get_OfficeHealth_Returns200()
    {
        // Act
        var response = await _client.GetAsync("/api/office/health");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<OfficeHealthResponse>();
        result.Should().NotBeNull();
        result!.Status.Should().Be("healthy");
    }

    #endregion

    #region SSE Stream Endpoint Tests

    /// <summary>
    /// Streams a job that exists and is OWNED by the caller. Two projects independently removed this
    /// test's dependence on the hard-coded ownerless job (unified-access-control-r2 task 120 and
    /// spaarkeai-word-add-in-r1 task 067); the merge kept 067's version — see the inline comment.
    /// </summary>
    [Fact]
    public async Task Get_OfficeJobStream_ReturnsSSEContentType()
    {
        // spaarkeai-word-add-in-r1 task 067: like the sibling status test, this used to stream the
        // hard-coded test job — so it passed on fabricated data and would have kept passing if the SSE
        // route had broken for every real job. It now streams a job that exists and is OWNED by the
        // caller, which is the shipped save-progress surface the pane actually consumes.
        var jobId = Guid.NewGuid();
        var officeService = _factory.UseOfficeServiceMock();

        var ownedJob = new JobStatusResponse
        {
            JobId = jobId,
            Status = JobStatus.Running,
            JobType = JobType.EmailSave,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = "test-user-oid"
        };

        officeService
            .Setup(s => s.GetJobStatusAsync(jobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ownedJob);
        officeService
            .Setup(s => s.GetJobStatusAsync(jobId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ownedJob);

        // The handler enumerates the stream after writing the SSE headers. A loose mock yields null for
        // an IAsyncEnumerable, and `await foreach` over null throws — which surfaced as a 500 and would
        // have been easy to misread as an authorization failure. An empty stream closes cleanly, which is
        // all this test needs: it asserts the response SHAPE (200 + text/event-stream), not the frames.
        officeService
            .Setup(s => s.StreamJobStatusAsync(jobId, It.IsAny<string?>(), It.IsAny<Func<JobStatusResponse, CancellationToken, Task<JobStatusResponse>>>(), It.IsAny<CancellationToken>()))
            .Returns(EmptyEventStream());

        var client = _factory.CreateClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // Act
        var response = await client.GetAsync(
            $"/api/office/jobs/{jobId}/stream",
            HttpCompletionOption.ResponseHeadersRead,
            cts.Token);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/event-stream");
    }

    /// <summary>An SSE stream that completes immediately — see the call site for why it is needed.</summary>
    private static async IAsyncEnumerable<byte[]> EmptyEventStream()
    {
        await Task.CompletedTask;
        yield break;
    }

    #endregion
}

/// <summary>
/// Custom WebApplicationFactory for Office endpoint tests.
/// Configures test authentication and mocked services.
/// </summary>
public class OfficeTestWebAppFactory : WebApplicationFactory<Program>
{
    /// <summary>
    /// Task 080: the owner-team resolver every Office create consults. Registered in place of the real one (which
    /// would read the doubled <see cref="IDataverseService"/>, get nothing back, and correctly refuse every create).
    /// Tests about ownership set <see cref="RecordOwnershipResolverDouble.TeamId"/> and read its requests.
    /// In shared-host mode (<see cref="EnableSharedHost"/>) every test gets a fresh one; <see cref="UseOwnership"/> swaps in a test's own.
    /// </summary>
    public RecordOwnershipResolverDouble Ownership { get; private set; } = new();

    // ── Shared-host mode (bff-test-host-sharing-r1 task 010) ──────────────────────────────────────────────────────────────
    // Off unless a derived factory's shared-mode constructor calls EnableSharedHost; then the host is built once for a test
    // class and the state below is reset before every test. Without it, nothing here changes what the host registers.

    private SharedHostFixture? _sharedHost;
    private ResettableDistributedCache? _distributedCache;
    private IServiceProvider? _hostServices;

    // The registered IRecordOwnershipResolver in shared mode: forwards to the current Ownership. Never unset (not created
    // through SharedHostFixture.CreateSlot), because the owner-team question is asked by every create, in every test.
    private readonly Slot<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver> _ownershipForwarder = new();

    /// <summary>
    /// Shared-host mode for a derived factory used as a class (or collection) fixture: registers with <paramref name="sharedHost"/>
    /// the resets of the per-test state this base factory owns, so one host serves every test of the class.
    /// </summary>
    /// <remarks>
    /// <para>Reset before every test (<see cref="SharedHostFixture.BeginTest"/>):</para>
    /// <list type="bullet">
    /// <item><see cref="Ownership"/> — a fresh double: tests set its answer and read the questions it was asked.</item>
    /// <item><c>IDistributedCache</c> — emptied: it holds what one test writes and a later one must not read: the
    /// <c>IdempotencyFilter</c>'s replayable responses (tests reuse header keys such as <c>same-key</c>) and, under
    /// <c>ITenantCache</c>, the finalization worker's "processed" marks (<c>MarkFinalizationProcessedAsync</c>).</item>
    /// <item><c>IMemoryCache</c> — cleared: in-process caches (endpoint responses, access snapshots) keyed by ids a test chose.</item>
    /// <item><see cref="EmailFiling"/> — a fresh set of facts: a test seeds what the email save's create-time filing decision reads (a communication's
    /// status, parent access, the caller's rights) and a later test must see the defaults. A derived factory that overrides the property (the
    /// version-save factory answers from the test's world, which is replaced per test) is not affected: the reset is of this factory's own facts.</item>
    /// </list>
    /// <para>Per-test identity needs no reset: <see cref="TestAuthHandler"/> reads it from each request (<c>X-Test-Oid</c>,
    /// <c>X-Test-Unauthenticated</c>), so a test sets it on its own client.</para>
    /// <para>Call it from the derived constructor, before the host is built (the first <c>CreateClient()</c>).</para>
    /// </remarks>
    protected void EnableSharedHost(SharedHostFixture sharedHost)
    {
        _sharedHost = sharedHost;
        _ownershipForwarder.Set(Ownership);
        sharedHost.Register(() => UseOwnership(new RecordOwnershipResolverDouble()));
        sharedHost.Register(() => _emailFiling = new OfficeEmailFilingFacts());
        sharedHost.Register(() => _distributedCache?.Reset());
        sharedHost.Register(() => (_hostServices?.GetService<IMemoryCache>()
            as MemoryCache)?.Clear());
    }

    /// <summary>
    /// Shared-host mode: makes <paramref name="ownership"/> the owner-team resolver for the rest of the current test (the next
    /// test starts with a fresh one). The per-test host registers <see cref="Ownership"/> as built, so this is shared mode only.
    /// </summary>
    public void UseOwnership(RecordOwnershipResolverDouble ownership)
    {
        if (_sharedHost is null)
        {
            throw new InvalidOperationException(
                "UseOwnership is for the shared-host mode; a per-test host is configured through its Ownership property.");
        }

        Ownership = ownership;
        _ownershipForwarder.Set(ownership);
    }

    /// <summary>
    /// Task 155b-1: what this host answers to the reads of an email's create-time filing decision (C as an app-only read sees it,
    /// the access walk's parents, the caller's rights per record). The defaults are today's world; a test seeds through it before its
    /// first request. A host built over an <see cref="OfficeVersionSaveWorld"/> holds that world's instance
    /// (<see cref="OfficeVersionSaveWorld.EmailFiling"/>), so one seed reaches every read.
    /// </summary>
    public virtual OfficeEmailFilingFacts EmailFiling { get => _emailFiling; protected set => _emailFiling = value; }

    // The base host's own facts. A shared host resets this field, not the property: a derived factory that overrides EmailFiling
    // (OfficeVersionSaveTestWebAppFactory answers from its world) keeps its override, and the override keeps its own state.
    private OfficeEmailFilingFacts _emailFiling = new();

    /// <summary>
    /// Task 151: the registry double's answer to "is this a real entity?" — true for the LOGICAL name of an
    /// association type, false for its friendly alias or anything else. That is the shape of the real registry's
    /// answer (built from metadata logical names), restricted to the entities an Office save can name. Reuses the
    /// production alias table rather than restating it.
    /// </summary>
    internal static bool IsAssociationLogicalName(string name)
        => !string.IsNullOrWhiteSpace(name)
           && string.Equals(
               DocumentAssociationMap.ToLogicalName(name), name.Trim().ToLowerInvariant(), StringComparison.Ordinal);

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
                // spaarke-redis-cache-remediation-r1 task 003 (FR-02 fail-fast): CacheModule now
                // throws unless either Redis is enabled OR AllowInMemoryFallback is set AND env
                // is Development. Opt the test host into the in-memory fallback branch so the
                // host can build. See bff-extensions.md §F.2 (Fixture-Config-FIRST).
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

                // SpeAdmin options (required by SpeAdminModule — added to Program.cs)
                ["SpeAdmin:KeyVaultUri"] = "https://test.vault.azure.net/",

                // ManagedIdentity options (required by DataverseWebApiClient in SpeAdminModule)
                ["ManagedIdentity:ClientId"] = "test-managed-identity-client-id",

                // CosmosPersistence options (required by AiPersistenceModule — raw config read,
                // not bound to Options class). Mirrors CustomWebAppFactory.cs keys (task 018, Wave 1.3).
                // Repair for task 071 (Api.Office.* cluster, 10 failures, root cause same as Workspace).
                ["CosmosPersistence:Endpoint"] = "https://test.documents.azure.com:443/",
                ["CosmosPersistence:DatabaseName"] = "spaarke-ai-test",

                // AgentService options (required by AgentServiceOptions ValidateDataAnnotations + ValidateOnStart)
                ["AgentService:Enabled"] = "false",
                ["AgentService:Endpoint"] = "https://test.services.ai.azure.com/api/projects/test-project",
                ["AgentService:AgentId"] = "test-agent-id",
                ["AgentService:MaxConcurrency"] = "4",
                ["AgentService:ThreadCacheExpiryMinutes"] = "60",

                // task 016 (§F.2 Fixture-Config-FIRST): the original skip reason on the save-happy-path
                // test named this key by name — "ContainerId not configured in test". OfficeService.
                // ResolveContainerAsync falls back to this when the target record is not securable (see
                // ISecurableEntityRegistry override below) and the caller supplied no explicit container.
                // "b!"-prefixed so SpeFileStore.ResolveDriveIdAsync's non-virtual short-circuit applies —
                // it returns a "b!" id unchanged without calling Graph (see the NOTE beside the SpeFileStore
                // mock below).
                ["EmailProcessing:DefaultContainerId"] = "b!test-office-save-drive",
            };
            config.AddInMemoryCollection(dict!);
        });

        // A shared host is built once. WithWebHostBuilder on it would run CreateHost/ConfigureWebHost again on this instance
        // and repoint the caches the reset clears; vary the configuration with a fixture of its own instead.
        if (_sharedHost is not null && _hostServices is not null)
        {
            throw new InvalidOperationException(
                $"{GetType().Name} is a shared host and is built once; use a separate fixture instead of WithWebHostBuilder.");
        }

        var host = base.CreateHost(builder);
        _hostServices = host.Services; // shared-host mode clears its IMemoryCache between tests
        return host;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // spaarke-redis-cache-remediation-r1 task 003 (FR-02): CacheModule's in-memory fallback
        // branch requires IHostEnvironment.IsDevelopment(). "Testing" environment trips Branch (c)
        // and throws at startup. Switch to "Development" so the fallback path runs.
        builder.UseEnvironment("Development");

        // Development environment defaults to ValidateScopes=true, which catches pre-existing
        // singleton→scoped DI lifetime issues in the production codebase (not introduced by this
        // PR). Original "Testing" environment defaulted ValidateScopes=false. Restore that
        // behavior explicitly so the existing tests pass unchanged.
        builder.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = false;
            options.ValidateOnBuild = false;
        });

        builder.ConfigureTestServices(services =>
        {
            // Task 188 r3 slice B: the internal document routes' narrowing is not under test here (see DocumentRouteExternalNarrowingTests).
            Sprk.Bff.Api.Tests.TestInfrastructure.AllVisibleDocumentNarrowing.UseAllVisibleDocumentNarrowing(services);

            // Test hosts must not authenticate for real — see TestTokenCredential.
            services.UseStubTokenCredential();

            // Nor may they exchange a token for real. The REAL IGraphClientFactory does an MSAL on-behalf-of exchange of the
            // caller's bearer token ("test-caller-token" is not a JWT) through the ordered-credential provider: it probes
            // IMDS for the managed-identity assertion (169.254.169.254 — a network timeout, not a refusal, off Azure), then
            // calls login.microsoftonline.com, which answers AADSTS50027. Both escape TestOutboundNetworkGuard (MSAL owns
            // its transport, not IHttpClientFactory). Every EMAIL save hits it, because OfficeEmailEnricher reads the
            // message's sent time from the caller's mailbox whenever the request names an Exchange item id (task 132) —
            // ~22 s per save request measured, and the 33-test OfficeEmailDocumentCommunicationLinkTests class runs its
            // tests one after another, so it alone outlasted the office-scope CI leg's 20-minute cap. CustomWebAppFactory
            // swaps in the same fake for the same reason. A test that is ABOUT the Graph read builds its own
            // OfficeEmailEnricher over its own Graph double and is unaffected.
            services.RemoveAll<IGraphClientFactory>();
            services.AddSingleton<IGraphClientFactory, FakeGraphClientFactory>();

            services.RemoveAll<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>();
            services.AddSingleton<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>(
                _sharedHost is null ? Ownership : _ownershipForwarder.Proxy);

            // Add test authentication
            services.AddAuthentication("Test")
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", options => { });

            // Use in-memory cache for testing
            services.AddDistributedMemoryCache();

            // Shared-host mode: the same in-memory distributed cache (behind the same metrics decorator CacheModule adds), but
            // one the fixture can empty between tests (EnableSharedHost).
            if (_sharedHost is not null)
            {
                _distributedCache = new ResettableDistributedCache();
                services.RemoveAll<IDistributedCache>();
                services.AddSingleton<IDistributedCache>(
                    new Sprk.Bff.Api.Infrastructure.Cache.MetricsDistributedCache(_distributedCache));
            }

            // Configure rate limiting for tests
            services.Configure<OfficeRateLimitOptions>(options =>
            {
                options.Enabled = false;
            });

            // Override Microsoft Identity Web's PostConfigure for auth scheme
            services.PostConfigure<AuthenticationOptions>(options =>
            {
                options.DefaultAuthenticateScheme = "Test";
                options.DefaultChallengeScheme = "Test";
            });

            // Remove hosted services to prevent SemaphoreSlim dispose race in Release mode
            services.RemoveAll<IHostedService>();

            // Register Office rate limit service
            services.AddSingleton<IOfficeRateLimitService, OfficeRateLimitService>();

            // Mock IDataverseService to avoid real Dataverse connection. IDataverseService is the ONE
            // composite implementation DI hands out for IDocumentDataverseService, IGenericEntityService
            // AND IProcessingJobService too (GraphModule.cs registers all three as
            // sp.GetRequiredService<IDataverseService>()), so the two Setups below satisfy
            // OfficeDocumentPersistence's document create AND OfficeService's job create with one mock —
            // no separate IProcessingJobService/IDocumentDataverseService override needed (task 016 §F.2).
            var dataverseServiceMock = new Mock<IDataverseService>();
            dataverseServiceMock.Setup(d => d.TestConnectionAsync()).ReturnsAsync(true);
            dataverseServiceMock
                .Setup(d => d.CreateDocumentAsync(It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Guid.NewGuid().ToString());
            dataverseServiceMock
                .Setup(d => d.CreateProcessingJobAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Guid.NewGuid());
            // unified-access-control-r2 task 155 (§F.2 Fixture-Config-FIRST): RecordContainerResolver's two-argument
            // overload now READS a non-securable target's row for its owningbusinessunit (its documented contract;
            // before 155 it returned Unresolved without the read). This world's targets carry no owning business
            // unit, so the read answers an empty row and the save still falls through to
            // EmailProcessing:DefaultContainerId exactly as before. Scoped to the NON-securable read (owningbusinessunit
            // without sprk_issecure) so no other read in this
            // world changes its (null) answer.
            dataverseServiceMock
                .Setup(d => d.RetrieveAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(),
                    It.Is<string[]>(c => c.Contains("owningbusinessunit") && !c.Contains("sprk_issecure")),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((string entity, Guid id, string[] _, CancellationToken _) =>
                    new Microsoft.Xrm.Sdk.Entity(entity, id));
            // Task 155b-1: the app-only read of C the email save's create-time filing decision makes
            // (EmailDocumentFilingMirror.CurrentColumns): the default unfiled email, or the one a test seeded.
            dataverseServiceMock
                .Setup(d => d.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) =>
                    id == Guid.Empty ? null! : EmailFiling.CommunicationRow(id));
            // Task 155b-1: the access walk's parent reads (id IN (…) per table, Standard unless seeded). Any other query keeps
            // the loose mock's answer.
            dataverseServiceMock
                .Setup(d => d.RetrieveMultipleAsync(
                    It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => OfficeEmailFilingFacts.IsParentQuery(q)),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((Microsoft.Xrm.Sdk.Query.QueryExpression q, CancellationToken _) =>
                    EmailFiling.AnswerParentQuery(q, EmailFiling.CommunicationRow)!);
            services.RemoveAll<IDataverseService>();
            services.AddSingleton(dataverseServiceMock.Object);

            // Task 155b-1: the column probe CoreAncestorResolver uses, in memory. The production registration opens a real
            // MetadataService scope, which this host cannot answer, so every read the create-time filing decision makes through the
            // resolver (the new document's Access Permission) failed closed. The probe is the one the secure-child and
            // email-document-filing tests already use (a table's lineage lookups, its core roots, the Access Permission column, and
            // the document's own-narrowing record), so the host answers as a deployed environment does. A host that is about
            // stamping (the To Do hosts) replaces this registration with its own, after this one.
            services.RemoveAll<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>();
            services.AddSingleton(sp => new Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver(
                sp.GetRequiredService<IGenericEntityService>(),
                Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.ColumnProbe(),
                sp.GetRequiredService<ILogger<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>>()));

            // task 016 (§F.2): RecordContainerResolver.ResolveForRecordAsync consults this FIRST — an entity
            // absent from the securable set resolves "non-secure, no own container" (since task 155 after reading
            // only its owningbusinessunit / root links, answered just above), which is what lets the save fall through to the
            // EmailProcessing:DefaultContainerId configured above. An empty set here means every
            // TargetEntity in this test class is treated as non-secure (this file tests the SAVE
            // endpoint's HTTP contract, not record-security semantics — those have their own coverage
            // under RecordContainerResolver's and SecureContainerDecision's own unit tests).
            var securableEntitiesMock = new Mock<ISecurableEntityRegistry>();
            securableEntitiesMock
                .Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HashSet<string>(StringComparer.Ordinal));
            securableEntitiesMock
                .Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HashSet<string>(StringComparer.Ordinal));
            // task 151: the resolver asks ONE question — "is this an entity, and can it be secure?" — and
            // REFUSES a name that is not an entity. Answered as the real registry would for the association
            // types: nothing is securable here, and their LOGICAL names exist (OfficeService maps the wire's
            // friendly name to one first); an alias does not.
            securableEntitiesMock
                .Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string name, CancellationToken _) =>
                    TestEntityCatalog.Classify(name, isSecurable: _ => false, isKnown: IsAssociationLogicalName));
            services.RemoveAll<ISecurableEntityRegistry>();
            services.AddSingleton(securableEntitiesMock.Object);

            // task 016 (§F.2): module-boundary double of the SpeFileStore facade (ADR-007, ADR-038 §4) —
            // the established idiom, matching tests/integration/data-mutation/SpeUploadPaths/
            // SpeFlatUploadPathTests.cs BuildSpeMock. Only UploadSmallAsync (virtual) is exercised by the
            // save path here.
            //
            // NOTE: ResolveDriveIdAsync is deliberately NOT set up — it is non-virtual, so Moq cannot
            // intercept it. It does not need to be: the real implementation returns its argument unchanged
            // when it already starts with "b!" (SharePoint drive ids do), short-circuiting before any
            // Graph call — see EmailProcessing:DefaultContainerId above and SpeFileStore.cs
            // ResolveDriveIdAsync.
            var graphClientFactory = Mock.Of<IGraphClientFactory>();
            var containerOps = new ContainerOperations(graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<ILogger<ContainerOperations>>());
            var driveItemOps = new DriveItemOperations(graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<ILogger<DriveItemOperations>>());
            var uploadMgr = new UploadSessionManager(
                graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>());
            var userOps = new UserOperations(graphClientFactory, Mock.Of<ILogger<UserOperations>>());
            var speFileStoreMock = new Mock<SpeFileStore>(
                MockBehavior.Loose, containerOps, driveItemOps, uploadMgr, userOps, null!);
            speFileStoreMock
                .Setup(s => s.UploadSmallAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string path, Stream _, CancellationToken _) =>
                    (FileHandleDto?)new FileHandleDto(
                        Id: $"item-{Guid.NewGuid():N}",
                        Name: path,
                        ParentId: null,
                        Size: 3,
                        CreatedDateTime: DateTimeOffset.UtcNow,
                        LastModifiedDateTime: DateTimeOffset.UtcNow,
                        ETag: null,
                        IsFolder: false,
                        WebUrl: "https://contoso.sharepoint.com/sites/test/Shared%20Documents/test.eml"));
            // Task 025: OfficeStorageUploader now always calls the EXPLICIT-conflictBehavior overload
            // (Fail by default). This fixture models no collisions at all — it exists to test the SAVE
            // endpoint's HTTP contract, not filename-collision semantics (that is OfficeVersionSaveWorld's
            // job, via OfficeVersionSaveTestWebAppFactory below) — so every conflictBehavior still succeeds.
            speFileStoreMock
                .Setup(s => s.UploadSmallAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                    It.IsAny<ConflictBehavior>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string path, Stream _, ConflictBehavior _, CancellationToken _) =>
                    (FileHandleDto?)new FileHandleDto(
                        Id: $"item-{Guid.NewGuid():N}",
                        Name: path,
                        ParentId: null,
                        Size: 3,
                        CreatedDateTime: DateTimeOffset.UtcNow,
                        LastModifiedDateTime: DateTimeOffset.UtcNow,
                        ETag: null,
                        IsFolder: false,
                        WebUrl: "https://contoso.sharepoint.com/sites/test/Shared%20Documents/test.eml"));
            services.RemoveAll<SpeFileStore>();
            services.AddScoped(_ => speFileStoreMock.Object);

            // task 016 (§F.2): OfficeJobQueue ALWAYS queues a finalization job on a successful save (it is
            // not best-effort — an unhandled exception here was falling through to OfficeService.SaveAsync's
            // outer catch and turning the response into Success=false). ServiceBusClient/ServiceBusSender are
            // Azure-SDK client types designed to be mocked (virtual members, protected parameterless ctor) —
            // same idiom already used by MembershipEventPublisherTests. OfficeJobQueue itself has no virtual
            // members, so it is constructed for real with this fake Service Bus client rather than mocked.
            var serviceBusSenderMock = new Mock<ServiceBusSender>();
            serviceBusSenderMock
                .Setup(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            var serviceBusClientMock = new Mock<ServiceBusClient>();
            serviceBusClientMock.Setup(c => c.CreateSender(It.IsAny<string>())).Returns(serviceBusSenderMock.Object);
            services.RemoveAll<OfficeJobQueue>();
            services.AddScoped(sp => new OfficeJobQueue(
                serviceBusClientMock.Object,
                Options.Create(new ServiceBusOptions()),
                sp.GetRequiredService<ILogger<OfficeJobQueue>>()));

            // The main-queue submitter is a SECOND Service Bus path the Office save reaches: an email save's association gate
            // enqueues one GateDecisionRecord job (CommunicationRuleGate → GateDecisionRecordEnqueuer, task 149), and the
            // registered JobSubmissionService opens a REAL ServiceBusClient to test.servicebus.windows.net. Off Azure that
            // never connects, so the enqueue sits in the SDK's retry back-off until the enqueuer's own EnqueueTimeout (5 s)
            // abandons it — 5 s of every email save, in every test class that saves one (and these run serially within a
            // class). The double records nothing and returns at once, as the Service Bus client above does for OfficeJobQueue;
            // a fixture that is ABOUT queued jobs registers its own (OfficeGenerateProfileTestWebAppFactory).
            services.RemoveAll<JobSubmissionService>();
            services.AddSingleton(new Mock<JobSubmissionService>(
                MockBehavior.Loose,
                Options.Create(new ServiceBusOptions { QueueName = "sdap-jobs" }),
                Mock.Of<ILogger<JobSubmissionService>>(),
                serviceBusClientMock.Object).Object);

            // task 016 (§F.2 / §F.3 — discovered empirically, not from the recorded skip reason): the save
            // route ALSO carries EntityAccessFilter ("entity.associate_document"), which is a SEPARATE
            // authorization decision from the ones the recorded skip reason named — it asks whether the
            // caller may APPEND a document to the TargetEntity (the matter), via CallerRecordAccessProbe,
            // which runs an OBO delegation check against Dataverse. TestAuthHandler's claims carry no real
            // bearer token, so the real probe fails closed (AccessRights.None) and the save 403s before
            // ever reaching OfficeService — this was NOT in the original skip comment and was found only by
            // running the test and reading the 403 (§F.3 empirical-reproduction-first). Reused verbatim:
            // ComposeServiceCollaborators.Probe() is CallerRecordAccessProbe's own designated test seam
            // (its type doc: "public virtual precisely so tests can substitute the authorization answer
            // without mocking its HttpClient transport" — ADR-038 §4), already built for exactly this.
            //
            // uac-r2 task 166 (owner G5 / amendment (c) + S-69): the To Do and quick-create routes now ALSO ask the
            // caller's table Create privilege through the same probe (CallerHoldsPrivilegeAsync — its virtual
            // seam). This shared host models a caller who holds it, so every pre-existing Office test keeps its
            // meaning; the "not held" cases live in OfficeTodoSourceAuthorizationContractTests and
            // OfficeQuickCreateContractTests.
            services.RemoveAll<CallerRecordAccessProbe>();
            services.AddScoped(_ =>
            {
                var probe = ComposeServiceCollaborators.Probe();
                probe.Setup(p => p.CallerHoldsPrivilegeAsync(
                        It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(true);
                // Task 155b-1: the caller's rights per record, through OfficeEmailFilingFacts.SetCallerRights. Nothing set: the
                // same read/write/append-to the probe above answered for every record, so no existing test changes. A record set
                // to null is "unknown" (the batch answers null for it; the single read answers None, as the real probe does).
                probe.Setup(p => p.GetCallerRightsAsync(
                        It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string? _, string _, Guid recordId, CancellationToken _) =>
                        EmailFiling.CallerRightsOf(recordId) ?? AccessRights.None);
                probe.Setup(p => p.GetCallerRightsForRecordsOrUnknownAsync(
                        It.IsAny<string?>(), It.IsAny<IReadOnlyList<(string EntitySet, Guid RecordId)>>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string? _, IReadOnlyList<(string EntitySet, Guid RecordId)> targets, CancellationToken ct) =>
                    {
                        // Task 162 fix round 1 (C-2): a test may act as a record is asked about (the caller disconnecting); a
                        // cancelled request is then rethrown, as the real probe does per record.
                        foreach (var target in targets)
                            EmailFiling.OnCallerRightsRead?.Invoke(target.RecordId);
                        ct.ThrowIfCancellationRequested();
                        return (IReadOnlyList<AccessRights?>)targets.Select(t => EmailFiling.CallerRightsOf(t.RecordId)).ToArray();
                    });
                // Task 162 fix round 1 (item 11): the probe's own token exchange (OBO + WhoAmI). Succeeds unless a test says otherwise
                // (OfficeEmailFilingFacts.CallerTokenExchangeFails).
                probe.Setup(p => p.GetCallerSystemUserIdAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(() => EmailFiling.CallerTokenExchangeFails ? (Guid?)null : OfficeEmailFilingFacts.CallerSystemUserId);
                return probe.Object;
            });
        });
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 010: the in-memory <see cref="IDistributedCache"/> a shared Office host registers — the same
/// <see cref="MemoryDistributedCache"/> the per-test host uses, behind a forwarder whose <see cref="Reset"/> replaces it with an
/// empty one (<see cref="MemoryDistributedCache"/> has no clear). Process-local: one field of this object.
/// </summary>
internal sealed class ResettableDistributedCache : IDistributedCache
{
    private MemoryDistributedCache _current = New();

    /// <summary>Empties the cache: every later call goes to a new, empty one.</summary>
    public void Reset() => Volatile.Write(ref _current, New());

    private static MemoryDistributedCache New() => new(Options.Create(new MemoryDistributedCacheOptions()));

    private MemoryDistributedCache Current => Volatile.Read(ref _current);

    public byte[]? Get(string key) => Current.Get(key);

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Current.GetAsync(key, token);

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => Current.Set(key, value, options);

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
        Current.SetAsync(key, value, options, token);

    public void Refresh(string key) => Current.Refresh(key);

    public Task RefreshAsync(string key, CancellationToken token = default) => Current.RefreshAsync(key, token);

    public void Remove(string key) => Current.Remove(key);

    public Task RemoveAsync(string key, CancellationToken token = default) => Current.RemoveAsync(key, token);
}

/// <summary>
/// Test authentication handler that always authenticates requests.
/// </summary>
public class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // Task 073 - lets tests exercise the unauthenticated path (RequireAuthorization /
        // OfficeAuthFilter). Requests that do NOT send this header authenticate as usual,
        // so existing tests are unaffected.
        if (Request.Headers.ContainsKey("X-Test-Unauthenticated"))
        {
            return Task.FromResult(AuthenticateResult.Fail("Test: unauthenticated caller"));
        }

        // Task 146 c1-r1: a test may sign in with a real (GUID) object id — the shape production oids have — to see the
        // caller recorded as a row's creator person. Requests without the header keep the fixed text oid, as before.
        var oid = Request.Headers.TryGetValue("X-Test-Oid", out var suppliedOid) && !string.IsNullOrEmpty(suppliedOid)
            ? suppliedOid.ToString()
            : "test-user-oid";
        var claims = new[]
        {
            new Claim("oid", oid),
            new Claim(ClaimTypes.NameIdentifier, "test-user-id"),
            new Claim(ClaimTypes.Email, "test@example.com"),
            new Claim("tid", "test-tenant-id")
        };

        var identity = new ClaimsIdentity(claims, "Test");
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, "Test");

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

// =====================================================================================================
// FR-11 VERSION SAVE — spaarkeai-word-add-in-r1 task 023
// =====================================================================================================

/// <summary>
/// HTTP contract of the FR-11 version save on <c>POST /api/office/save</c>: a <c>ContentType=Document</c>
/// save carrying <c>document.existingDocumentId</c> writes a new SPE version of that document's own item and
/// creates no row; every refusal returns a distinct ProblemDetails code and writes nothing; a save without the
/// field, and every Email/Attachment save, behaves as before.
/// </summary>
/// <remarks>
/// <para><b>Fixture.</b> <see cref="OfficeVersionSaveTestWebAppFactory"/> layers ONE stateful in-memory world
/// (<see cref="OfficeVersionSaveWorld"/>) over task 016's <see cref="OfficeTestWebAppFactory"/>, at the same
/// module boundaries that fixture already doubles — <see cref="IDataverseService"/>, the <see cref="SpeFileStore"/>
/// facade (ADR-007), the <see cref="OfficeJobQueue"/>'s <see cref="ServiceBusClient"/> — plus
/// <see cref="IAccessDataSource"/>, the authorization decision's data seam (the same seam
/// <c>DocumentIdentityContractTests</c> uses). No <c>Mock&lt;HttpMessageHandler&gt;</c> (ADR-038 B1). One
/// shared host for the class (<see cref="OfficeVersionSaveSharedHost"/>); each test takes its own world, because each test seeds its own.</para>
/// <para><b>"Wrote nothing"</b> is asserted against the world, not inferred from a status code: a 4xx alone
/// would pass even if the bytes had been written first.</para>
/// </remarks>
[Trait("status", "repaired")]
public class OfficeVersionSaveContractTests
    : SharedHostTest<OfficeVersionSaveSharedHost>, IClassFixture<OfficeVersionSaveSharedHost>
{
    // bff-test-host-sharing-r1 task 023: one host for the class; each test takes a fresh world (Fixture.UseNewWorld()), and the
    // fixture empties the distributed cache and the ownership double between tests (copy of OfficeVersionSaveRevertTests).
    public OfficeVersionSaveContractTests(OfficeVersionSaveSharedHost fixture)
        : base(fixture)
    {
    }

    // FR-02 (task 014): REAL minimal .docx bytes. A bare PK signature classifies CORRUPT once the save path
    // stamps document identity into the uploaded bytes, so every Document save here would be refused with
    // OFFICE_021. Dropping the PK prefix would also turn these green — by making the stamper pass the bytes
    // through as a non-OOXML payload — and that is the false green the migration exists to avoid.
    private static readonly byte[] InitialBytes = MinimalDocx.Create("initial");
    private static readonly byte[] RevisedBytes = MinimalDocx.Create("revised");

    // ── AC3: no existingDocumentId → a new document, exactly as today ─────────────────────────────

    [Fact]
    public async Task Post_OfficeSave_DocumentWithoutExistingDocumentId_CreatesANewDocumentAsBefore()
    {
        var world = Fixture.UseNewWorld();

        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save", OfficeVersionSaveWorld.NewDocumentSave("New brief.docx", InitialBytes));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.DocumentCreates.Should().Be(1, "a save without existingDocumentId still creates its own sprk_document");
        world.UploadSmallCalls.Should().Be(1, "it still uploads through the path-keyed container upload");
        world.ReplaceCalls.Should().Be(0, "no version of any existing item is written");
        world.AccessChecks.Should().BeEmpty("the version-save gate is not engaged for a non-version save");
        world.DocumentReads.Should().BeEmpty();
        world.Jobs.Should().ContainSingle().Which.Name.Should().StartWith("Document Save - ");
    }

    // ── Task 020 (FR-06): document.title -> sprk_documentname, independent of the SPE filename ─────

    [Fact]
    public async Task Post_OfficeSave_DocumentWithDifferentTitleAndFileName_WritesTitleToDocumentNameAndSanitizedFileNameToSpe()
    {
        var world = Fixture.UseNewWorld();

        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save",
            OfficeVersionSaveWorld.NewDocumentSave(
                "Acme Merger Agreement.docx", InitialBytes, title: "Acme Merger Agreement - Execution Copy"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        // sprk_documentname is the user-facing title the pane sent...
        world.CreatedDocumentNames.Should().ContainSingle()
            .Which.Should().Be("Acme Merger Agreement - Execution Copy");
        // ...never carried into sprk_documentdescription (the other half of the inverted-mapping defect)...
        world.CreatedDocumentDescriptions.Should().ContainSingle().Which.Should().BeNull();
        // ...and the SPE blob keeps the sanitized, unedited .docx filename, independently of the title above.
        world.SpeItems.Values.Should().ContainSingle().Which.Name.Should().Be("Acme Merger Agreement.docx");
    }

    [Fact]
    public async Task Post_OfficeSave_DocumentWithNoTitle_FallsBackToTheSanitizedFileNameForDocumentName()
    {
        var world = Fixture.UseNewWorld();

        // NewDocumentSave leaves Title unset — the negative case: sprk_documentname must still never be empty.
        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save", OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", InitialBytes));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.CreatedDocumentNames.Should().ContainSingle().Which.Should().Be("Brief.docx");
    }

    [Fact]
    public async Task Post_OfficeSave_DocumentWithTitleOver850Characters_IsBoundedTo850AndSaveSucceeds()
    {
        var world = Fixture.UseNewWorld();
        var longTitle = new string('A', 900);

        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save",
            OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", InitialBytes, title: longTitle));

        response.StatusCode.Should().Be(
            HttpStatusCode.Accepted, "sprk_documentname is bounded at the write boundary, never an unhandled Dataverse length error");
        world.CreatedDocumentNames.Should().ContainSingle().Which.Should().HaveLength(850)
            .And.Be(new string('A', 850));
    }

    // ── The version path, HTTP shape ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_OfficeSave_VersionSave_Returns202_AuthorizesWriteOnTheTarget_AndWritesAVersionOfItsItem()
    {
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);

        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save", OfficeVersionSaveWorld.VersionSave(documentId, RevisedBytes));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var result = await response.Content.ReadFromJsonAsync<SaveResponse>();
        result!.Success.Should().BeTrue();
        result.Duplicate.Should().BeFalse();

        // ADR-044: the id reaches the access data source bare-lowercase.
        world.AccessChecks.Should().ContainSingle().Which.Should().Be(documentId.ToString("D"));
        world.ReplaceCalls.Should().Be(1);
        world.SpeItems[itemId].Versions.Should().HaveCount(2);
        world.UploadSmallCalls.Should().Be(0, "a version is never a path-keyed upload into the derived container");
        world.DocumentCreates.Should().Be(0);
        world.Jobs.Should().ContainSingle().Which.Name.Should().StartWith("Document Version Save - ");
    }

    // ── AC5: an existingDocumentId that resolves to no row ───────────────────────────────────────

    [Fact]
    public async Task Post_OfficeSave_VersionSave_WhenTheDocumentDoesNotResolve_Returns404Office016_AndWritesNothing()
    {
        // Authorization answered "allowed" (e.g. the row was deleted between the gate and the read), so the
        // refusal is the SERVICE's own. With a real access data source an unknown id is refused one step
        // earlier, by the filter — see the 403 theory below.
        var world = Fixture.UseNewWorld();
        var unknownId = Guid.NewGuid();
        world.AccessByDocumentId[unknownId] = AccessRights.Read | AccessRights.Write;

        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save", OfficeVersionSaveWorld.VersionSave(unknownId, RevisedBytes));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await ErrorCodeOf(response)).Should().Be("OFFICE_016");
        world.ShouldHaveWrittenNothing();
    }

    // ── AC6: a caller without write on the target ────────────────────────────────────────────────

    [Theory]
    [InlineData(AccessRights.Read)] // can open the document, may not version it
    [InlineData(AccessRights.None)] // also what a real, fail-closed access source answers for an UNKNOWN id
    public async Task Post_OfficeSave_VersionSave_WhenTheCallerLacksWrite_IsRefusedByTheFilter_AndWritesNothing(
        AccessRights rights)
    {
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes, rights);

        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save", OfficeVersionSaveWorld.VersionSave(documentId, RevisedBytes));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        world.AccessChecks.Should().ContainSingle("the endpoint filter decided");
        world.DocumentReads.Should().BeEmpty("the handler never ran — the refusal is the filter's (ADR-008)");
        world.SpeItems[itemId].Versions.Should().HaveCount(1, "no bytes reached SPE");
        world.ShouldHaveWrittenNothing();
    }

    // ── AC7: the target row carries no SPE pointers ──────────────────────────────────────────────

    [Fact]
    public async Task Post_OfficeSave_VersionSave_WhenTheDocumentHasNoSpePointers_Returns409Office017_AndNeverFallsBackToANewItem()
    {
        var world = Fixture.UseNewWorld();
        var (documentId, _) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes, withPointers: false);

        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save", OfficeVersionSaveWorld.VersionSave(documentId, RevisedBytes));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeOf(response)).Should().Be("OFFICE_017");
        world.ShouldHaveWrittenNothing();
    }

    // ── IsNewVersion is part of the contract, not decoration ─────────────────────────────────────

    [Fact]
    public async Task Post_OfficeSave_ExistingDocumentIdWithIsNewVersionFalse_Returns400Office018_AndWritesNothing()
    {
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);

        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save", OfficeVersionSaveWorld.VersionSave(documentId, RevisedBytes, isNewVersion: false));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOf(response)).Should().Be("OFFICE_018");
        world.SpeItems[itemId].Versions.Should().HaveCount(1);
        world.ShouldHaveWrittenNothing();
    }

    // ── SPE refuses the write: the item is locked ────────────────────────────────────────────────

    [Fact]
    public async Task Post_OfficeSave_VersionSave_WhenTheItemIsLocked_Returns423Office019_AndCreatesNoRow()
    {
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);
        world.LockedItemIds.Add(itemId);

        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save", OfficeVersionSaveWorld.VersionSave(documentId, RevisedBytes));

        response.StatusCode.Should().Be((HttpStatusCode)423);
        (await ErrorCodeOf(response)).Should().Be("OFFICE_019");
        world.SpeItems[itemId].Versions.Should().HaveCount(1);
        world.DocumentCreates.Should().Be(0);
        world.UploadSmallCalls.Should().Be(0, "a refused version write never falls back to a fresh upload");
        world.DocumentUpdates.Should().BeEmpty();
    }

    // ── AC8: Email and Attachment never act on the field ─────────────────────────────────────────

    [Theory]
    [InlineData(SaveContentType.Email)]
    [InlineData(SaveContentType.Attachment)]
    public async Task Post_OfficeSave_EmailOrAttachmentCarryingExistingDocumentId_IgnoresIt_AndBehavesAsBefore(
        SaveContentType contentType)
    {
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);

        var request = new SaveRequest
        {
            ContentType = contentType,
            TargetEntity = new SaveEntityReference { EntityType = "matter", EntityId = Guid.NewGuid() },
            Email = contentType == SaveContentType.Email
                ? new EmailMetadata { Subject = "Filing", SenderEmail = "sender@test.com" }
                : null,
            Attachment = contentType == SaveContentType.Attachment
                ? new AttachmentMetadata
                {
                    AttachmentId = "att-1",
                    FileName = "Exhibit A.pdf",
                    ContentBase64 = Convert.ToBase64String(RevisedBytes),
                }
                : null,
            // The field the Email/Attachment branches must never act on.
            Document = new DocumentMetadata
            {
                FileName = "Brief.docx",
                IsNewVersion = true,
                ExistingDocumentId = documentId,
            },
        };

        var response = await Fixture.CreateClient().PostAsJsonAsync("/api/office/save", request);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.DocumentCreates.Should().Be(1, "the Email/Attachment save creates its own document, as before");
        world.UploadSmallCalls.Should().Be(1);
        world.ReplaceCalls.Should().Be(0);
        world.AccessChecks.Should().BeEmpty("the version-save gate never engages for Email/Attachment");
        world.DocumentReads.Should().BeEmpty("the existing document is never resolved");
        world.SpeItems[itemId].Versions.Should().HaveCount(1, "the named document's item is untouched");
        world.DocumentUpdates.Should().NotContain(u => u.DocumentId == documentId.ToString("D"));
        world.Jobs.Should().ContainSingle().Which.Name.Should().StartWith($"{contentType} Save - ");
    }

    private static async Task<string?> ErrorCodeOf(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("errorCode", out var code) ? code.GetString() : null;
    }
}

/// <summary>
/// One in-memory world behind the version-save fixture: <c>sprk_document</c> rows, ProcessingJob rows, an
/// SPE drive whose items keep a VERSION HISTORY, per-document caller rights, and the finalization messages sent.
/// </summary>
/// <remarks>
/// SPE semantics reproduced, because they are what the tests are about: <c>UploadSmallAsync</c> is PATH-keyed
/// (same name → a new version of that item; new name → a NEW item), and <c>ReplaceFileContentAsUserAsync</c>
/// is ITEM-keyed (a new version of that item; unknown item → <c>null</c>, the facade's 404 shape). The live
/// hash stands in for SPE's <c>quickXorHash</c>: equal bytes, equal hash.
/// </remarks>
public sealed class OfficeVersionSaveWorld
{
    public sealed class DocumentRow
    {
        public required Guid Id { get; init; }
        public string? DriveId { get; set; }
        public string? ItemId { get; set; }
        public string? FileName { get; set; }
        public long? FileSize { get; set; }
        public string? FilePath { get; set; }
        public string? CanonicalHash { get; set; }
        public Guid? CanonicalDocumentId { get; set; }

        /// <summary>
        /// Task 055: the row's user-facing <c>sprk_documentname</c>, which is NOT the same value as
        /// <see cref="FileName"/> (<c>sprk_filename</c>) — task 020 split them deliberately. The collision
        /// refusal names the document by THIS, so a fixture that conflated the two could not tell a correct
        /// implementation from one that echoed the filename back.
        /// </summary>
        public string? DocumentName { get; set; }

        /// <summary>
        /// Task 055: the row's <c>sprk_matter</c> association. Only the Matter slot is modelled here — the
        /// production resolver reads all four direct slots in precedence order (see
        /// <c>notes/026-slot-scope-decision.md</c> §1), but every scenario these tests exercise files to a
        /// Matter, and modelling the other three would be fixture surface no test reads.
        /// </summary>
        public Guid? MatterId { get; set; }

        /// <summary>Task 138: the row's <c>sprk_relatedmatter</c> (the second family a document's filing may sit in).</summary>
        public Guid? RelatedMatterId { get; set; }

        /// <summary>Task 138: the row's <c>sprk_parentdocument</c> (an email attachment's <c>.eml</c>), written in the create.</summary>
        public Guid? ParentDocumentId { get; set; }

        /// <summary>Task 141 review: the row's <c>sprk_emailmessageid</c>, written by the email save's update.</summary>
        public string? EmailMessageId { get; set; }

        /// <summary>Task 141 review: the row's <c>sprk_relatedcommunication</c>, written in the create.</summary>
        public Guid? RelatedCommunicationId { get; set; }

        /// <summary>Task 141 review (F3): the row's <c>sprk_isemailarchive</c>, written in the create since task 155g.</summary>
        public bool? IsEmailArchive { get; set; }

        /// <summary>Task 155g: the row's <c>sprk_sourcetype</c> option value, written in the create.</summary>
        public int? SourceType { get; set; }

        /// <summary>Task 141 review (F4): the row's <c>sprk_emailconversationindex</c>, written by the email save's update.</summary>
        public string? EmailConversationIndex { get; set; }

        /// <summary>Task 141 review (F5): the row's invoice-submission marker (<c>sprk_restrictedbysubmission</c>), written in the create.</summary>
        public bool RestrictedBySubmission { get; set; }

        /// <summary>
        /// Task 155e (F3): the row's other filing lookups, written in the create — a direct column other than
        /// <c>sprk_matter</c> and every related column other than <c>sprk_relatedmatter</c> — by logical name.
        /// </summary>
        public Dictionary<string, Microsoft.Xrm.Sdk.EntityReference> OtherFilingLinks { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Task 155e (F3): the row's <c>ownerid</c> team, written in the create.</summary>
        public Guid? OwningTeamId { get; set; }

        /// <summary>Task 155e (F3): the row's <c>sprk_accesspermission</c>, written in the create.</summary>
        public int? AccessPermission { get; set; }

        /// <summary>Task 155e (F3): the row's <c>sprk_accessinheritance</c> record, written in the create.</summary>
        public string? AccessInheritanceRecord { get; set; }

        /// <summary>
        /// Task 162 gate F1: the row was written by a save's <c>CreateDocumentAsync</c>, not seeded by a test. The test-world switch
        /// <see cref="OfficeVersionSaveWorld.SecureContainerRowsBelongToTheirRecord"/> applies to SEEDED rows only, so a row the save
        /// creates is read with exactly the links its create wrote.
        /// </summary>
        public bool CreatedBySave { get; set; }

        /// <summary>
        /// Task 162 gate F1: the row's field-secured copy of its item id (<c>sprk_graphitemidbound</c>), written by the create with the
        /// SPE pointer (<c>DocumentPointerBinding</c>). Null on seeded rows (read with no copy, as a row not yet backfilled).
        /// </summary>
        public string? BoundItemId { get; set; }
    }

    public sealed class SpeItem
    {
        public required string DriveId { get; init; }
        public required string Id { get; init; }
        public required string Name { get; init; }
        public List<byte[]> Versions { get; } = new();

        /// <summary>
        /// Task 162 gate pass 1 (K3): changes to the item that are not content (a rename, a property write). Each moves the item's
        /// eTag, as SharePoint's does, but not its content hash.
        /// </summary>
        public int MetadataRevisions { get; set; }

        /// <summary>The item's CURRENT eTag: moves with every version and every metadata revision.</summary>
        public string ETag => $"\"{{{Id}}},{Versions.Count + MetadataRevisions}\"";

        public string WebUrl => $"https://contoso.sharepoint.com/contentstorage/{DriveId}/{Uri.EscapeDataString(Name)}";
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Guid> _jobIdsByKey = new(StringComparer.Ordinal);

    public Dictionary<Guid, DocumentRow> Documents { get; } = new();
    public Dictionary<string, SpeItem> SpeItems { get; } = new(StringComparer.Ordinal);
    public Dictionary<Guid, AccessRights> AccessByDocumentId { get; } = new();
    public HashSet<string> LockedItemIds { get; } = new(StringComparer.Ordinal);

    /// <summary>Task 143 (owner A1): documents whose caller access check THROWS (the access data source faults).</summary>
    public HashSet<Guid> FaultingAccessChecks { get; } = new();
    public List<string> AccessChecks { get; } = new();
    public List<string> DocumentReads { get; } = new();
    public List<(string DocumentId, UpdateDocumentRequest Update)> DocumentUpdates { get; } = new();
    public List<(Guid Id, Dictionary<string, object> Fields)> GenericUpdates { get; } = new();
    public List<string> DeletedItemIds { get; } = new();
    public List<(string Name, string IdempotencyKey)> Jobs { get; } = new();
    public List<JsonElement> FinalizationPayloads { get; } = new();
    public int DocumentCreates { get; private set; }
    public int UploadSmallCalls { get; private set; }
    public int ReplaceCalls { get; private set; }

    /// <summary>Stand-in for SPE's quickXorHash: equal bytes → equal hash.</summary>
    public static string Hash(byte[] bytes) => Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(bytes));

    /// <summary>
    /// Task 162 (#4105): when set, the items' live hash (and a seeded row's) is SPE's REAL <c>quickXorHash</c>
    /// (<see cref="Sprk.Bff.Api.Services.Documents.SpeQuickXorHash"/>), the value the save computes before its upload, so the
    /// lookups before and after the upload find the same canonical. Off by default: every other test keeps <see cref="Hash"/>.
    /// </summary>
    public bool UsesSpeQuickXorHash { get; set; }

    /// <summary>The content hash this world stores and serves: <see cref="Hash"/>, or the real one under <see cref="UsesSpeQuickXorHash"/>.</summary>
    public string ContentHash(byte[] bytes) =>
        UsesSpeQuickXorHash ? Sprk.Bff.Api.Services.Documents.SpeQuickXorHash.Compute(bytes) : Hash(bytes);

    /// <summary>
    /// Task 162: when set, <c>RecordContainerResolver.ResolveOwningRecordAsync</c>'s claimant probes are answered from
    /// <see cref="SecureRecords"/> (each a secure record claiming its container; no non-secure claimant). Off by default: those
    /// probes answer empty, as before.
    /// </summary>
    public bool AnswersSecureContainerClaimants { get; set; }

    /// <summary>
    /// Task 162 fix round 1 (item 1): under <see cref="AnswersSecureContainerClaimants"/>, a document row stored in a
    /// <see cref="SecureRecords"/> container reads with that record's link column set (it belongs to the record), so the
    /// document-pointer check's container half holds. On by default; a test turns it off for a row that does not belong.
    /// </summary>
    public bool SecureContainerRowsBelongToTheirRecord { get; set; } = true;

    /// <summary>
    /// Task 162 gate F1: a document row is read with its field-secured item-id copy (<see cref="DocumentRow.BoundItemId"/>) when it
    /// has one. On by default; a seeding proof turns it off to show which test depends on the copy.
    /// </summary>
    public bool ReturnsBoundItemIds { get; set; } = true;

    /// <summary>Task 162: every canonical lookup by content hash (the content dedup's query), in order, by the hash asked.</summary>
    public List<string> CanonicalHashQueries { get; } = new();

    /// <summary>Task 162 fix round 1 (item 4): every canonical lookup by content hash throws, as a Dataverse fault does. Off by default.</summary>
    public bool FailCanonicalHashLookups { get; set; }

    /// <summary>Seeds an existing Spaarke document: an SPE item with ONE version, and its row.</summary>
    public (Guid DocumentId, string ItemId) SeedDocument(
        string driveId,
        string fileName,
        byte[] bytes,
        AccessRights rights = AccessRights.Read | AccessRights.Write,
        bool withPointers = true,
        Guid? linkedToCanonical = null,
        string? linkedHash = null,
        // Task 055: the display name and association a collision refusal reports. Both default to null so
        // every existing caller is byte-for-byte unaffected — a seeded row without them behaves exactly as
        // it did before this task.
        string? documentName = null,
        Guid? matterId = null)
    {
        var itemId = $"item-{Guid.NewGuid():N}";
        var item = new SpeItem { DriveId = driveId, Id = itemId, Name = fileName };
        item.Versions.Add(bytes);
        SpeItems[itemId] = item;

        var id = Guid.NewGuid();
        Documents[id] = new DocumentRow
        {
            Id = id,
            DriveId = withPointers ? driveId : null,
            ItemId = withPointers ? itemId : null,
            FileName = fileName,
            FileSize = bytes.Length,
            FilePath = item.WebUrl,
            CanonicalHash = linkedHash ?? ContentHash(bytes),
            CanonicalDocumentId = linkedToCanonical,
            DocumentName = documentName,
            MatterId = matterId,
        };
        AccessByDocumentId[id] = rights;
        return (id, itemId);
    }

    public static SaveRequest NewDocumentSave(string fileName, byte[] bytes, string? title = null) => new()
    {
        ContentType = SaveContentType.Document,
        TargetEntity = new SaveEntityReference { EntityType = "matter", EntityId = Guid.NewGuid() },
        Document = new DocumentMetadata { FileName = fileName, Title = title, ContentBase64 = Convert.ToBase64String(bytes) },
    };

    public static SaveRequest VersionSave(
        Guid existingDocumentId, byte[] bytes, bool isNewVersion = true, string fileName = "Brief.docx",
        string? comment = "Second draft") => new()
        {
            ContentType = SaveContentType.Document,
            TargetEntity = new SaveEntityReference { EntityType = "matter", EntityId = Guid.NewGuid() },
            Document = new DocumentMetadata
            {
                FileName = fileName,
                ContentBase64 = Convert.ToBase64String(bytes),
                IsNewVersion = isNewVersion,
                ExistingDocumentId = existingDocumentId,
                VersionComment = comment,
            },
        };

    /// <summary>The refusal invariant: no row, no SPE item, no SPE version, no job, no finalization.</summary>
    public void ShouldHaveWrittenNothing()
    {
        DocumentCreates.Should().Be(0, "a refused version save creates no sprk_document");
        UploadSmallCalls.Should().Be(0, "a refused version save uploads no SPE item");
        ReplaceCalls.Should().Be(0, "a refused version save writes no SPE version");
        DocumentUpdates.Should().BeEmpty();
        Jobs.Should().BeEmpty("the refusal precedes the ProcessingJob");
        FinalizationPayloads.Should().BeEmpty();
    }

    // ── Dataverse ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The <c>sprk_documentname</c> each <c>CreateDocumentAsync</c> wrote, in order (task 046 (b)). The row's
    /// <see cref="DocumentRow.FileName"/> is later overwritten by the pointer update's <c>sprk_filename</c>, so it
    /// cannot tell the two names apart.
    /// </summary>
    public List<string> CreatedDocumentNames { get; } = new();

    /// <summary>
    /// The <c>sprk_documentdescription</c> each <c>CreateDocumentAsync</c> wrote, in order (task 020). <c>null</c>
    /// entries are real — a Document save sends no description as of task 020 (FR-06/FR-07).
    /// </summary>
    public List<string?> CreatedDocumentDescriptions { get; } = new();

    /// <summary>
    /// The <c>ownerid</c> team each <c>CreateDocumentAsync</c> was given, in order (task 080). <c>null</c> would mean an
    /// app-owned row in the ROOT business unit — the defect task 080 removes — so no Office create should record one.
    /// </summary>
    public List<Guid?> CreatedDocumentOwningTeams { get; } = new();

    /// <summary>The creator person each <c>CreateDocumentAsync</c> was given, in order (task 146 c1-r1).</summary>
    public List<Guid?> CreatedDocumentPersons { get; } = new();

    /// <summary>
    /// Every <c>CreateDocumentAsync</c> request, in order (spaarkeai-word-add-in-r1 task 130): the communication link and
    /// the Access Permission an email-derived document is created with are fields of the create itself.
    /// </summary>
    public List<CreateDocumentRequest> CreatedDocumentRequests { get; } = new();

    /// <summary>
    /// The communications the Message-ID lookup (<c>GetCommunicationByInternetMessageIdAsync</c>) finds, by RFC Message-ID (ebilling-r1
    /// task 095). Empty by default, so the lookup answers null as the loose mock always did.
    /// </summary>
    public Dictionary<string, Guid> CommunicationsByMessageId { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Task 143 (fix B): the record a registered communication is filed to — its <c>sprk_regarding*</c> column and the record —
    /// by communication id. Empty by default: every communication is filed to none, as before.
    /// </summary>
    public Dictionary<Guid, (string Column, Microsoft.Xrm.Sdk.EntityReference Record)> CommunicationFiling { get; } = new();

    /// <summary>Task 143 (fix B): communications whose read throws. Empty by default.</summary>
    public HashSet<Guid> FaultingCommunicationReads { get; } = new();

    /// <summary>Task 155e (F2): records whose app-only read faults, as an unreachable Dataverse does. Empty by default.</summary>
    public HashSet<(string Entity, Guid Id)> FaultingRecordReads { get; } = new();

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 161 (A): whether this world has a Secure Record business unit, as the Secure team's lookup
    /// reads it (a <c>businessunit</c> read by <c>name</c>). <see langword="false"/> by default: "no Secure Record business unit"
    /// (the lookup answers no team and no refusal). A test that needs one opts in, with or without
    /// <see cref="SecureRecordOwnerTeamId"/> (none: the unit holds no Secure team, which the lookup refuses).
    /// </summary>
    public bool HasSecureRecordBusinessUnit { get; set; }

    /// <summary>Task 161 (A): the Secure Record owner team in <see cref="HasSecureRecordBusinessUnit"/>'s unit; none by default.</summary>
    public Guid? SecureRecordOwnerTeamId { get; set; }

    /// <summary>Task 161 (A): the Secure Record business unit's id, when <see cref="HasSecureRecordBusinessUnit"/>.</summary>
    public static readonly Guid SecureRecordBusinessUnit = Guid.Parse("16100000-0000-4000-8000-0000000000b5");

    /// <summary>
    /// Task 155b-1: what this world answers to the reads of an email's create-time filing decision — C as an app-only read sees it
    /// (<c>EmailDocumentFilingMirror.CurrentColumns</c>), the access walk's parent reads and the caller's rights per record. A
    /// host built over this world answers through it (<see cref="OfficeVersionSaveTestWebAppFactory"/>). Nothing seeded: C is an unfiled
    /// email with no association status, every parent is Standard, the caller holds every right.
    /// </summary>
    public OfficeEmailFilingFacts EmailFiling { get; } = new();

    /// <summary>
    /// SECURE records by LOGICAL name + id → the record's own SPE container (task 080 review, F1). Empty by default,
    /// which keeps every other test's registry answer "nothing is securable", exactly as before. When populated, the
    /// factory's <see cref="ISecurableEntityRegistry"/> double reports those LOGICAL names securable — and only the
    /// logical names, as the production registry does — so a writer that passes a friendly name ("project") is seen
    /// to miss the secure branch.
    /// </summary>
    public Dictionary<(string Entity, Guid Id), string> SecureRecords { get; } = new();

    // ── The document-pointer facts (unified-access-control-r2 task 171) ─────────────────────────────────────────────
    // A version save now writes APP-ONLY, so OfficeService verifies the target row's SPE pointer first
    // (RecordContainerResolver.IsDocumentPointerContainerAllowedAsync, task 166 r2's interim rule). This world models the
    // facts that rule reads, uniformly: ONE person created every row and uploaded every item, every row is owned by the
    // ROOT business unit, and the root unit stamps every drive this world holds. The rule's own refusals have their own
    // suite; here the point is that a legitimate version save still lands.

    /// <summary>The one person who created every row and uploaded every item in this world.</summary>
    public static readonly Guid PointerCreator = Guid.Parse("17140000-0000-4000-8000-0000000000c1");

    /// <summary><see cref="PointerCreator"/>'s Entra object id.</summary>
    public static readonly Guid PointerCreatorObjectId = Guid.Parse("17140000-0000-4000-8000-0000000000c2");

    /// <summary>The root business unit: it owns every row and stamps every drive in this world.</summary>
    public static readonly Guid PointerRootBusinessUnit = Guid.Parse("17140000-0000-4000-8000-0000000000b0");

    /// <summary>
    /// Task 145: items another person uploaded, so the pointer check's ITEM half does not verify a row naming them. Empty by
    /// default (every pointer verifies, as before).
    /// </summary>
    public HashSet<string> UnverifiedPointerItems { get; } = new(StringComparer.Ordinal);

    /// <summary>Who created an item (Graph <c>createdBy</c>) — the pointer check's ITEM half.</summary>
    internal SpeItemCreator? ItemCreator(string driveId, string itemId)
    {
        lock (_gate)
        {
            if (!SpeItems.TryGetValue(itemId, out var item) || !string.Equals(item.DriveId, driveId, StringComparison.Ordinal))
                return null;

            return UnverifiedPointerItems.Contains(itemId)
                ? new SpeItemCreator(item.Name, "17140000-0000-4000-8000-0000000000ff", ApplicationId: null)
                : new SpeItemCreator(item.Name, PointerCreatorObjectId.ToString(), ApplicationId: null);
        }
    }

    private Microsoft.Xrm.Sdk.EntityCollection BusinessUnits(Microsoft.Xrm.Sdk.Query.QueryExpression query)
    {
        var result = new Microsoft.Xrm.Sdk.EntityCollection();
        if (query.Criteria.Conditions.Any(c => c.AttributeName == "name" && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal))
        {
            // Task 161 (A): the Secure Record business unit, read by name: none unless the test opts in.
            if (HasSecureRecordBusinessUnit)
                result.Entities.Add(new Microsoft.Xrm.Sdk.Entity("businessunit", SecureRecordBusinessUnit));
            return result;
        }

        var like = query.Criteria.Conditions.FirstOrDefault(c =>
            c.AttributeName == "sprk_containerid" && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Like);
        if (like is null)
        {
            // The hierarchy read: the root alone (no parent).
            result.Entities.Add(new Microsoft.Xrm.Sdk.Entity("businessunit", PointerRootBusinessUnit));
            return result;
        }

        lock (_gate)
        {
            foreach (var drive in SpeItems.Values.Select(i => i.DriveId).Distinct(StringComparer.Ordinal))
            {
                if (like.Values.Count == 1 && like.Values[0] is string pattern && pattern.Contains(drive, StringComparison.Ordinal))
                {
                    result.Entities.Add(new Microsoft.Xrm.Sdk.Entity("businessunit", PointerRootBusinessUnit)
                    {
                        ["sprk_containerid"] = drive,
                    });
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Task 155b-2: record display names by LOGICAL name + id, read app-only under the table's primary name column
    /// (<c>RegardingRecordType.GetPrimaryNameField</c>) — the name the email save reports in <c>SaveResponse.EmailFiledTo</c>.
    /// Empty by default: every record reads with no name, as before.
    /// </summary>
    public Dictionary<(string Entity, Guid Id), string> RecordNames { get; } = new();

    internal Microsoft.Xrm.Sdk.Entity? RetrieveRecord(string entity, Guid id)
    {
        if (FaultingRecordReads.Contains((entity, id)))
            throw new HttpRequestException("Test: Dataverse could not be reached.");

        var named = RecordNames.TryGetValue((entity, id), out var recordName)
                    && Spaarke.Dataverse.RegardingRecordType.GetPrimaryNameField(entity) is { } nameField
            ? (Field: nameField, Name: recordName)
            : ((string Field, string Name)?)null;

        if (SecureRecords.TryGetValue((entity, id), out var container))
        {
            var secure = new Microsoft.Xrm.Sdk.Entity(entity, id) { ["sprk_issecure"] = true, ["sprk_containerid"] = container };
            if (named is { } secureName)
                secure[secureName.Field] = secureName.Name;
            return secure;
        }

        if (named is { } plainName)
            return new Microsoft.Xrm.Sdk.Entity(entity, id) { [plainName.Field] = plainName.Name };

        if (entity == "systemuser" && id == PointerCreator)
            return new Microsoft.Xrm.Sdk.Entity("systemuser", id) { ["azureactivedirectoryobjectid"] = PointerCreatorObjectId };

        if (entity == DocumentEntityName)
        {
            lock (_gate)
            {
                if (Documents.TryGetValue(id, out var row))
                {
                    var document = new Microsoft.Xrm.Sdk.Entity(DocumentEntityName, id)
                    {
                        ["createdby"] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", PointerCreator),
                        ["owningbusinessunit"] = new Microsoft.Xrm.Sdk.EntityReference("businessunit", PointerRootBusinessUnit),
                    };
                    // Task 138: the row's CURRENT filing — the planner reads it to see the .eml is still filed to the request's record.
                    if (row.MatterId is { } matterId)
                        document["sprk_matter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", matterId);
                    if (row.RelatedMatterId is { } relatedMatterId)
                        document["sprk_relatedmatter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", relatedMatterId);
                    // Task 141 review: the named add compares the row's own message id and takes its communication.
                    if (row.EmailMessageId is { } emailMessageId)
                        document["sprk_emailmessageid"] = emailMessageId;
                    if (row.RelatedCommunicationId is { } communicationId)
                        document["sprk_relatedcommunication"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_communication", communicationId);
                    // Task 141 review (F4, F5): the named add takes the row's conversation index and refuses a submission's .eml.
                    if (row.EmailConversationIndex is { } conversationIndex)
                        document["sprk_emailconversationindex"] = conversationIndex;
                    if (row.RestrictedBySubmission)
                        document["sprk_restrictedbysubmission"] = true;
                    // Task 155e (F3): the rest of the row's filing as its create wrote it: an attachments add copies it.
                    foreach (var (column, record) in row.OtherFilingLinks)
                        document[column] = record;
                    // Task 162 fix round 1 (item 1): a row stored in a secure record's claimed container belongs to that record
                    // (its own link column), as a row the BFF placed there does, so the pointer check's container half holds.
                    // Task 162 gate F1 (uac-r2 condition 3): SEEDED rows only. A row the save created reads with the links its create
                    // wrote, so a test sees the real link.
                    if (AnswersSecureContainerClaimants && SecureContainerRowsBelongToTheirRecord && !row.CreatedBySave
                        && row.DriveId is { } rowDrive)
                    {
                        foreach (var ((secureEntity, secureId), secureContainer) in SecureRecords)
                        {
                            if (string.Equals(secureContainer, rowDrive, StringComparison.Ordinal) && !document.Contains(secureEntity))
                                document[secureEntity] = new Microsoft.Xrm.Sdk.EntityReference(secureEntity, secureId);
                        }
                    }
                    // Task 162 gate F1: the field-secured copy of the item id, when the row has one (the pointer check compares it).
                    if (row.BoundItemId is { } boundItemId && ReturnsBoundItemIds)
                        document[Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn] = boundItemId;
                    if (row.OwningTeamId is { } owningTeamId)
                        document["ownerid"] = new Microsoft.Xrm.Sdk.EntityReference("team", owningTeamId);
                    if (row.AccessPermission is { } accessPermission)
                        document["sprk_accesspermission"] = new Microsoft.Xrm.Sdk.OptionSetValue(accessPermission);
                    if (row.AccessInheritanceRecord is { } accessRecord)
                        document["sprk_accessinheritance"] = accessRecord;
                    // Task 143 (owner A1): the name a content-duplicate save's answer reports. Unset rows omit it, as Dataverse does.
                    if (row.DocumentName is { } documentName)
                        document["sprk_documentname"] = documentName;
                    return document;
                }
            }
        }

        if (entity == "sprk_communication")
            return CommunicationRow(id);

        return null;
    }

    /// <summary>
    /// A communication as an app-only read answers it. Task 143 (fix B): a communication whose read faults throws. Task 141 review:
    /// one registered by Message-ID is read back with that Message-ID, and task 143 (fix B) with the record it is filed to when a test
    /// files it (<see cref="CommunicationFiling"/>). Task 155b-1: the row itself is <see cref="EmailFiling"/>'s — the seeded C, else
    /// the default (an unfiled email with no association status), so the create-time filing decision can read any C the save names.
    /// </summary>
    internal Microsoft.Xrm.Sdk.Entity? CommunicationRow(Guid id)
    {
        if (FaultingCommunicationReads.Contains(id))
            throw new InvalidOperationException("Test: Dataverse could not read the sprk_communication.");

        if (id == Guid.Empty)
            return null;

        var communication = EmailFiling.CommunicationRow(id);
        if (CommunicationsByMessageId.FirstOrDefault(c => c.Value == id) is { Key: { } internetMessageId })
        {
            communication["sprk_internetmessageid"] = internetMessageId;
            if (CommunicationFiling.TryGetValue(id, out var filed))
                communication[filed.Column] = filed.Record;
        }

        return communication;
    }

    internal string CreateDocument(CreateDocumentRequest request)
    {
        lock (_gate)
        {
            if (FailNextDocumentCreate)
            {
                FailNextDocumentCreate = false;
                throw new InvalidOperationException("Test: Dataverse refused the sprk_document create.");
            }

            DocumentCreates++;
            CreatedDocumentNames.Add(request.Name);
            CreatedDocumentDescriptions.Add(request.Description);
            CreatedDocumentOwningTeams.Add(request.OwningTeamId);
            CreatedDocumentPersons.Add(request.CreatedByPersonId);
            CreatedDocumentRequests.Add(request);
            // FR-02 (task 014): Dataverse accepts a caller-supplied primary key on Create, and the Office
            // document-create path now supplies one so the row's id matches the id stamped into the bytes it
            // uploaded. Honouring it here is what lets a test read the stamp out of the stored item and compare
            // it against the created row — a world that always minted its own id could not observe the link.
            var id = request.Id ?? Guid.NewGuid();
            // Task 055: the create's Name is the user-facing sprk_documentname, which task 020 split from
            // sprk_filename. The fixture previously recorded it ONLY as FileName, so a save-created row had
            // no display name at all — invisible until the collision refusal began reporting one.
            Documents[id] = new DocumentRow
            {
                Id = id,
                FileName = request.Name,
                DocumentName = request.Name,
                ParentDocumentId = request.ParentDocumentLookup,
                RelatedCommunicationId = request.RelatedCommunicationId,
                RestrictedBySubmission = request.RestrictedBySubmission,
                // Task 155g: the email classification moved from the follow-up update into the CREATE, so the world stores
                // it here, as Dataverse does.
                IsEmailArchive = request.IsEmailArchive,
                SourceType = request.SourceType,
            };
            // Field-mapping task 030b: the save's association moved from the follow-up update into the CREATE
            // (CreateDocumentRequest.Association), so the world files the row to its matter here, as Dataverse does.
            if (request.Association is { Field.LogicalName: "sprk_matter" } association)
                Documents[id].MatterId = association.RecordId;
            // Task 155e (F3): the rest of the filing the create writes, its owner and its Access Permission, as Dataverse
            // stores them.
            else if (request.Association is { } otherAssociation)
                Documents[id].OtherFilingLinks[otherAssociation.Field.LogicalName] =
                    new Microsoft.Xrm.Sdk.EntityReference(otherAssociation.Field.TargetEntityLogicalName, otherAssociation.RecordId);
            foreach (var related in request.RelatedFiling ?? Array.Empty<DocumentAssociationBind>())
            {
                if (related.Field.LogicalName == "sprk_relatedmatter")
                    Documents[id].RelatedMatterId = related.RecordId;
                else
                    Documents[id].OtherFilingLinks[related.Field.LogicalName] =
                        new Microsoft.Xrm.Sdk.EntityReference(related.Field.TargetEntityLogicalName, related.RecordId);
            }

            Documents[id].OwningTeamId = request.OwningTeamId;
            Documents[id].AccessPermission = request.AccessPermission;
            Documents[id].AccessInheritanceRecord = request.AccessInheritanceRecord;
            // Task 030b: the SPE pointer moved into the CREATE too (CreateDocumentRequest.FilePointer).
            if (request.FilePointer is { } pointer)
            {
                Documents[id].DriveId = pointer.DriveId;
                Documents[id].ItemId = pointer.ItemId;
                Documents[id].FilePath = pointer.WebUrl;
                // Task 162 gate F1: the create writes the field-secured copy of the item id with the pointer, as Dataverse stores it.
                Documents[id].BoundItemId = pointer.ItemId;
            }

            Documents[id].CreatedBySave = true;
            // Task 055: the SAVER holds rights on the document they just created. In real Dataverse that is
            // simply true — the row is created in their business unit and their role grants Read/Write on
            // sprk_document. This world granted rights ONLY through SeedDocument, so every save-created
            // document was unreadable by the very caller who saved it.
            //
            // Invisible until something asked. OfficeVersionSaveAuthorizationFilter already hit it and the
            // affected test worked around it with an explicit grant at its call site
            // (OfficeCreateCollisionTests, "a right the create path itself never records in this fixture").
            // Task 055's endpoint gate asks on EVERY collision refusal, so the workaround no longer scales
            // and the gap belongs fixed here — at the fake's model of reality, not in three assertions.
            //
            // Does NOT weaken the authorization negative test: that one seeds its document explicitly with
            // AccessRights.None, and SeedDocument's own assignment still wins for seeded rows.
            AccessByDocumentId[id] = AccessRights.Read | AccessRights.Write;
            return id.ToString("D");
        }
    }

    internal void ApplyUpdate(string id, UpdateDocumentRequest update)
    {
        lock (_gate)
        {
            DocumentUpdates.Add((id, update));
            if (!Documents.TryGetValue(Guid.Parse(id), out var row))
                return;
            row.DriveId = update.GraphDriveId ?? row.DriveId;
            row.ItemId = update.GraphItemId ?? row.ItemId;
            row.FileName = update.FileName ?? row.FileName;
            row.FileSize = update.FileSize ?? row.FileSize;
            row.FilePath = update.FilePath ?? row.FilePath;
            row.CanonicalHash = update.CanonicalHash ?? row.CanonicalHash;
            row.EmailMessageId = update.EmailMessageId ?? row.EmailMessageId;
            // Task 141 review (F3, F4): the email save's update stores its conversation index (task 155g: the archive flag is
            // written in the create; this line stays for any update that still carries one).
            row.IsEmailArchive = update.IsEmailArchive ?? row.IsEmailArchive;
            row.EmailConversationIndex = update.EmailConversationIndex ?? row.EmailConversationIndex;
            // Task 055: the ASSOCIATION the save writes. (Since field-mapping task 030b the save puts it on the CREATE,
            // read above; this line stays for any update that still carries one.) DocumentAssociationMap.TryApply put it on the
            // UPDATE (Spaarke.Dataverse/Models.cs:78-110) and DataverseServiceClientImpl:922-931 writes it to
            // sprk_matter — so a document saved to a matter genuinely IS filed to that matter. This world
            // discarded the lookups, so every save-created row was filed nowhere.
            //
            // That gap was invisible until task 055's refusal started READING the association: three
            // pre-existing collision tests went red at once, all asserting existingDocumentId for a document
            // their own save had filed to the target matter. They were correct and the fake was wrong — the
            // fix belongs here, not in their assertions. Relaxing them would have deleted the guarantee the
            // version retry depends on (that the target is filed where the caller is filing) while leaving
            // the tests green, which is the worst of both outcomes.
            row.MatterId = update.MatterLookup ?? row.MatterId;
        }
    }

    internal DocumentEntity? ReadDocument(string id)
    {
        lock (_gate)
        {
            DocumentReads.Add(id);
            return Documents.TryGetValue(Guid.Parse(id), out var row)
                ? new DocumentEntity
                {
                    Id = row.Id.ToString("D"),
                    Name = row.FileName ?? "document",
                    FileName = row.FileName,
                    GraphDriveId = row.DriveId,
                    GraphItemId = row.ItemId,
                    IsEmailArchive = row.IsEmailArchive,
                }
                : null;
        }
    }

    /// <summary>
    /// Task 138: the child documents of <paramref name="parentId"/> (<c>GetDocumentsByParentAsync</c>), as Dataverse returns
    /// them: <c>sprk_documentname</c> and <c>sprk_filename</c>.
    /// </summary>
    internal IEnumerable<DocumentEntity> ChildrenOf(Guid parentId)
    {
        lock (_gate)
        {
            return Documents.Values
                .Where(r => r.ParentDocumentId == parentId)
                .Select(r => new DocumentEntity
                {
                    Id = r.Id.ToString("D"),
                    Name = r.DocumentName ?? r.FileName ?? "document",
                    FileName = r.FileName,
                    GraphDriveId = r.DriveId,
                    GraphItemId = r.ItemId,
                })
                .ToList();
        }
    }

    /// <summary>
    /// Task 138: seeds the attachment child the upload-finalization worker creates for an email save — named by the
    /// attachment, a child of <paramref name="emlDocumentId"/>.
    /// </summary>
    public Guid SeedAttachmentChild(Guid emlDocumentId, string attachmentName)
    {
        lock (_gate)
        {
            var id = Guid.NewGuid();
            Documents[id] = new DocumentRow
            {
                Id = id,
                FileName = attachmentName,
                DocumentName = attachmentName,
                ParentDocumentId = emlDocumentId,
                ItemId = $"item-{Guid.NewGuid():N}",
            };
            return id;
        }
    }

    /// <summary>
    /// Every <c>sprk_processingjob</c> column a create or update wrote, keyed by the request property name
    /// (<c>Status</c>, <c>Result</c>, <c>CurrentStage</c>, …), exactly as <c>DataverseServiceClientImpl</c> maps
    /// them to <c>sprk_{name}</c> (task 060). The row is what a job read returns, so it must hold what was written.
    /// </summary>
    public Dictionary<Guid, Dictionary<string, object?>> JobRows { get; } = new();

    /// <summary><c>createdon</c> per job row; the effective-state rule's abandoned-save check reads it (task 060).</summary>
    public Dictionary<Guid, DateTime> JobCreatedOn { get; } = new();

    /// <summary>When set, the NEXT job-row create fails, as it does when Dataverse is unavailable (task 060).</summary>
    public bool FailNextJobCreate { get; set; }

    /// <summary>
    /// <c>sprk_payload</c>'s maximum length in Dataverse. A longer value makes the CREATE fail, the production
    /// failure task 060 found: 27 of 40 saves in 60 days, because the payload carried the document's bytes.
    /// </summary>
    public const int PayloadMaxLength = 50_000;

    internal Guid RecordJob(object job)
    {
        lock (_gate)
        {
            var type = job.GetType();
            var name = (string?)type.GetProperty("Name")?.GetValue(job) ?? string.Empty;
            var key = (string?)type.GetProperty("IdempotencyKey")?.GetValue(job) ?? string.Empty;
            var status = type.GetProperty("Status")?.GetValue(job) as int? ?? 0;
            if (FailNextJobCreate)
            {
                FailNextJobCreate = false;
                throw new InvalidOperationException("Dataverse unavailable (test)");
            }

            var payload = type.GetProperty("Payload")?.GetValue(job) as string;
            if (payload is { Length: > PayloadMaxLength })
            {
                // Dataverse's own validation message (App Insights, 2026-09-30), so the save path sees what it sees live.
                throw new InvalidOperationException(
                    "A validation error occurred.  The length of the 'sprk_payload' attribute of the 'sprk_processingjob' "
                    + $"entity exceeded the maximum allowed length of '{PayloadMaxLength}'.");
            }

            var id = Guid.NewGuid();
            Jobs.Add((name, key));
            JobStatuses[id] = status;
            JobRows[id] = type.GetProperties().ToDictionary(p => p.Name, p => p.GetValue(job));
            JobCreatedOn[id] = DateTime.UtcNow;
            // Last write wins, so a key maps to its NEWEST job — the row the real query returns first
            // (DataverseServiceClientImpl.GetProcessingJobByIdempotencyKeyAsync orders by createdon desc, task 039).
            _jobIdsByKey[key] = id;
            return id;
        }
    }

    /// <summary>
    /// Copies a job row to a NEW id that this process never created (task 060). A process that restarts, or a second
    /// instance, holds no in-memory copy of a job it did not create itself, and reading that id is exactly that
    /// situation, with the row byte-identical to the one the real save wrote.
    /// </summary>
    public Guid CloneJobRowAsAnotherProcessWouldSeeIt(Guid jobId)
    {
        lock (_gate)
        {
            var clone = Guid.NewGuid();
            JobRows[clone] = new Dictionary<string, object?>(JobRows[jobId]);
            JobStatuses[clone] = JobStatuses[jobId];
            JobCreatedOn[clone] = JobCreatedOn[jobId];
            return clone;
        }
    }

    /// <summary>
    /// The job read, as <c>DataverseServiceClientImpl.GetProcessingJobAsync</c> returns it: a typed
    /// <see cref="ProcessingJobRecord"/> built from what the save wrote (task 060).
    /// </summary>
    /// <remarks>
    /// Before task 060 production returned an ANONYMOUS type that the BFF read through <c>dynamic</c>, and this double
    /// returned the same shape, so the reproduce-first tests went red exactly as production failed: a 404 on the status
    /// poll, and an undetected duplicate (notes/060 §6). With no creator systemuser resolved here,
    /// <c>InitiatedByOid</c> is null, as it is for any caller the resolver cannot map.
    /// </remarks>
    internal ProcessingJobRecord? ReadJob(Guid id)
    {
        lock (_gate)
        {
            return JobRows.ContainsKey(id) ? ToRecord(id) : null;
        }
    }

    /// <summary>A stored row as the production reads return it. Callers hold <c>_gate</c>.</summary>
    private ProcessingJobRecord ToRecord(Guid id)
    {
        var row = JobRows[id];
        return new ProcessingJobRecord
        {
            Id = id,
            Name = row.GetValueOrDefault("Name") as string,
            JobType = row.GetValueOrDefault("JobType") as int?,
            Status = JobStatuses.TryGetValue(id, out var status) ? status : 0,
            Progress = row.GetValueOrDefault("Progress") as int?,
            CurrentStage = row.GetValueOrDefault("CurrentStage") as string,
            IdempotencyKey = row.GetValueOrDefault("IdempotencyKey") as string,
            CorrelationId = row.GetValueOrDefault("CorrelationId") as string,
            InitiatedBy = row.GetValueOrDefault("InitiatedBy") as Guid?,
            InitiatedByOid = null,
            Result = row.GetValueOrDefault("Result") as string,
            ErrorCode = row.GetValueOrDefault("ErrorCode") as string,
            ErrorMessage = row.GetValueOrDefault("ErrorMessage") as string,
            CreatedOn = JobCreatedOn.TryGetValue(id, out var createdOn) ? createdOn : null,
            CompletedDate = row.GetValueOrDefault("CompletedDate") as DateTime?,
        };
    }

    /// <summary>
    /// The Dataverse <c>sprk_status</c> each ProcessingJob row holds (0 Queued, 1 Running, 2 Completed, 3 Failed,
    /// 4 Cancelled), as written by <c>CreateProcessingJobAsync</c> and every <c>UpdateProcessingJobAsync</c> since.
    /// </summary>
    public Dictionary<Guid, int> JobStatuses { get; } = new();

    internal void UpdateJob(Guid id, object update)
    {
        lock (_gate)
        {
            if (update.GetType().GetProperty("Status")?.GetValue(update) is int status)
                JobStatuses[id] = status;
            // Task 060: every non-null column the update wrote (the real mapper skips nulls, so they leave the column
            // unchanged). An update to a row that was never created is what Dataverse refuses: "Does Not Exist".
            if (JobRows.TryGetValue(id, out var row))
            {
                foreach (var property in update.GetType().GetProperties())
                {
                    if (property.GetValue(update) is { } value)
                        row[property.Name] = value;
                }
            }
        }
    }

    internal ProcessingJobRecord? FindJobByIdempotencyKey(string key)
    {
        lock (_gate)
        {
            if (!_jobIdsByKey.TryGetValue(key, out var id))
                return null;
            // Task 060: the production shape. This used to return an ExpandoObject, which is public and fully dynamic, so
            // the `dynamic` read succeeded here and failed in production (RuntimeBinderException, 2026-08-25). The row's
            // REAL status (task 039, finding 2) and everything else the save wrote.
            return JobRows.ContainsKey(id)
                ? ToRecord(id)
                : new ProcessingJobRecord
                {
                    Id = id,
                    IdempotencyKey = key,
                    Status = JobStatuses.TryGetValue(id, out var status) ? status : 0,
                };
        }
    }

    /// <summary>
    /// Task 121: <c>GetCallersProcessingJobByIdempotencyKeyAsync</c> — the NEWEST row under <paramref name="key"/> that
    /// <paramref name="callerObjectId"/> started. Production joins <c>sprk_initiatedby</c>'s systemuser on its Entra object
    /// id; this world reads the creator the save's own view records (the same identity, the OID the save authenticated).
    /// </summary>
    internal ProcessingJobRecord? FindCallersJobByIdempotencyKey(string key, string callerObjectId)
    {
        lock (_gate)
        {
            // JobRows keeps insertion order (nothing is removed), so the LAST match is the newest row.
            var id = JobRows
                .Where(r => r.Value.GetValueOrDefault("IdempotencyKey") as string == key
                            && CreatorOf(r.Value.GetValueOrDefault("Result") as string) == callerObjectId)
                .Select(r => (Guid?)r.Key)
                .LastOrDefault();
            return id is { } found ? ToRecord(found) : null;
        }
    }

    private static string? CreatorOf(string? view)
    {
        if (string.IsNullOrEmpty(view))
            return null;
        using var document = JsonDocument.Parse(view);
        return document.RootElement.TryGetProperty("createdBy", out var createdBy) ? createdBy.GetString() : null;
    }

    /// <summary>
    /// When set, the NEXT <c>CreateDocumentAsync</c> throws — a save that fails AFTER its ProcessingJob row and
    /// SPE upload exist, i.e. one that leaves its job neither Completed nor explicitly Failed unless the save
    /// path marks it (task 039, finding 2).
    /// </summary>
    public bool FailNextDocumentCreate { get; set; }

    internal Microsoft.Xrm.Sdk.Entity RetrieveDocumentByItemId(string itemId)
    {
        lock (_gate)
        {
            var row = Documents.Values.FirstOrDefault(r => string.Equals(r.ItemId, itemId, StringComparison.Ordinal))
                // The real client signals "no row for this alternate key" by THROWING.
                ?? throw new InvalidOperationException("sprk_document not found with provided alternate key values.");

            var entity = new Microsoft.Xrm.Sdk.Entity("sprk_document", row.Id);
            entity["sprk_canonicalhash"] = row.CanonicalHash;
            if (row.CanonicalDocumentId is { } canonical)
                entity["sprk_canonicaldocument"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_document", canonical);
            return entity;
        }
    }

    internal void ApplyGenericUpdate(Guid id, Dictionary<string, object> fields)
    {
        lock (_gate)
        {
            GenericUpdates.Add((id, fields));
            if (!Documents.TryGetValue(id, out var row))
                return;
            if (fields.TryGetValue("sprk_canonicaldocument", out var link))
            {
                // DBNull = the graduation sever; an EntityReference = the editable-copy LINK (task 028), which
                // task 024's override test reads back from the row.
                if (link is DBNull)
                    row.CanonicalDocumentId = null;
                else if (link is Microsoft.Xrm.Sdk.EntityReference reference)
                    row.CanonicalDocumentId = reference.Id;
            }
            if (fields.TryGetValue("sprk_canonicalhash", out var hash) && hash is string h)
                row.CanonicalHash = h;
        }
    }

    /// <summary>
    /// When set, the task-046 file-reference lookup (the <c>sprk_graphitemid</c> query answered by
    /// <see cref="RetrieveMultiple"/>) throws — a Dataverse read that fails.
    /// </summary>
    public bool FailDocumentReferenceLookup { get; set; }

    /// <summary>
    /// Task 162 fix round 1 (item 7): <c>sprk_document</c> columns in which a row names EVERY item (a row that references the item
    /// through that column only). Answered by the item-reference read (see <see cref="RetrieveMultiple"/>).
    /// </summary>
    public HashSet<string> DocumentRowsReferenceEveryItemBy { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The three query shapes the save path issues; every other query answers empty, exactly as this fixture
    /// always did. Seeded rows are active.
    /// <list type="bullet">
    /// <item>Task 024 — <c>ContentDedupDetector</c>'s canonical lookup: an ACTIVE <c>sprk_document</c> whose
    /// <c>sprk_canonicalhash</c> equals the hash and whose <c>sprk_canonicaldocument</c> is null (a true canonical,
    /// never a hash-linked copy), top 1.</item>
    /// <item>Task 046 — the file-reference lookup: every <c>sprk_document</c> whose <c>sprk_graphitemid</c> equals the
    /// item id, matched case-insensitively as Dataverse string equality is.</item>
    /// <item>Task 025 — the collision-target lookup (<c>FindDocumentIdByLocationAsync</c>): the <c>sprk_document</c>
    /// whose <c>sprk_graphdriveid</c> AND <c>sprk_filename</c> both equal the collision's, top 1.</item>
    /// </list>
    /// </summary>
    internal Microsoft.Xrm.Sdk.EntityCollection RetrieveMultiple(
        Microsoft.Xrm.Sdk.Query.QueryExpression query, CancellationToken cancellationToken = default)
    {
        var result = new Microsoft.Xrm.Sdk.EntityCollection();
        if (string.Equals(query.EntityName, "businessunit", StringComparison.Ordinal))
            return BusinessUnits(query);
        if (string.Equals(query.EntityName, "team", StringComparison.Ordinal)
            && query.Criteria.Conditions.Any(c => c.AttributeName == "businessunitid" && c.Values.Contains(SecureRecordBusinessUnit)))
        {
            // Task 161 (A): the Secure Record owner team in the opted-in Secure unit, if the test set one.
            if (SecureRecordOwnerTeamId is { } secureTeam)
                result.Entities.Add(new Microsoft.Xrm.Sdk.Entity("team", secureTeam));
            return result;
        }
        if (AnswersSecureContainerClaimants
            && query.Criteria.Conditions.Any(c =>
                c.AttributeName == "sprk_containerid" && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Like))
        {
            // Task 162: the resolver's claimant probes. Pass 1 (sprk_issecure = true) finds the secure records of this table with
            // their containers (the resolver compares the container itself); pass 2 (co-mingling) finds no non-secure claimant.
            if (query.Criteria.Conditions.Any(c =>
                    c.AttributeName == "sprk_issecure" && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal))
            {
                foreach (var ((entity, id), container) in SecureRecords)
                {
                    if (string.Equals(entity, query.EntityName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(container))
                        result.Entities.Add(new Microsoft.Xrm.Sdk.Entity(entity, id) { ["sprk_containerid"] = container });
                }
            }

            return result;
        }
        if (string.Equals(query.EntityName, "sprk_communicationattachment", StringComparison.Ordinal)
            && query.Criteria.Conditions.FirstOrDefault(c =>
                c.AttributeName == "sprk_graphitemid" && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal)
                is { Values: [string referencedItemId] })
        {
            // Task 162: the upload-removal reference check on attachment rows.
            lock (_gate)
                AttachmentReferenceQueries.Add(referencedItemId);
            cancellationToken.ThrowIfCancellationRequested();
            if (FailAttachmentReferenceLookup)
                throw new InvalidOperationException("Test: the sprk_communicationattachment item-reference lookup failed.");
            if (AttachmentRowsReferenceEveryItem)
                result.Entities.Add(new Microsoft.Xrm.Sdk.Entity("sprk_communicationattachment", Guid.NewGuid()));
            return result;
        }
        if (!string.Equals(query.EntityName, DocumentEntityName, StringComparison.Ordinal))
        {
            // Task 155b-1: the access walk's parent read answers (Standard unless seeded); any other query answers empty, as before.
            return EmailFiling.AnswerParentQuery(query, communicationId => CommunicationRow(communicationId)!) ?? result;
        }

        var conditions = query.Criteria.Conditions;

        var driveCondition = conditions.FirstOrDefault(c =>
            c.AttributeName == "sprk_graphdriveid" && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal);
        var fileNameCondition = conditions.FirstOrDefault(c =>
            c.AttributeName == "sprk_filename" && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal);
        if (driveCondition is not null && fileNameCondition is not null)
        {
            if (driveCondition.Values.Count == 1 && driveCondition.Values[0] is string wantedDrive
                && fileNameCondition.Values.Count == 1 && fileNameCondition.Values[0] is string wantedFileName)
            {
                lock (_gate)
                {
                    var match = Documents.Values.FirstOrDefault(r =>
                        string.Equals(r.DriveId, wantedDrive, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(r.FileName, wantedFileName, StringComparison.OrdinalIgnoreCase));
                    if (match is not null)
                        result.Entities.Add(ProjectDocument(match, query.ColumnSet));
                }
            }

            return result;
        }

        var itemCondition = conditions.FirstOrDefault(c =>
            c.AttributeName == "sprk_graphitemid" && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal);
        if (itemCondition is not null && conditions.All(c => c.AttributeName != "sprk_canonicalhash"))
        {
            // Task 162 fix round 1: the test's hook (the request aborted, the item reclaimed), then the token, as Dataverse honours it.
            if (itemCondition.Values is [string recheckedItemId])
                OnUploadReferenceRecheck?.Invoke(recheckedItemId);
            cancellationToken.ThrowIfCancellationRequested();
            if (FailDocumentReferenceLookup)
                throw new InvalidOperationException("Test: the sprk_document file-reference lookup failed.");

            if (itemCondition.Values.Count == 1 && itemCondition.Values[0] is string itemId)
            {
                lock (_gate)
                {
                    foreach (var row in Documents.Values.Where(r =>
                                 string.Equals(r.ItemId, itemId, StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Entities.Add(new Microsoft.Xrm.Sdk.Entity(DocumentEntityName, row.Id));
                    }

                    // Task 162 fix round 1 (item 7): a row that names every item in ONE other column only. It matches an OR read
                    // with a condition on that column, and an AND read only when every condition is on that column.
                    foreach (var column in DocumentRowsReferenceEveryItemBy)
                    {
                        bool OnThisColumn(Microsoft.Xrm.Sdk.Query.ConditionExpression c) =>
                            c.AttributeName == column && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal
                            && c.Values is [string value] && string.Equals(value, itemId, StringComparison.OrdinalIgnoreCase);
                        var matches = query.Criteria.FilterOperator == Microsoft.Xrm.Sdk.Query.LogicalOperator.Or
                            ? conditions.Any(OnThisColumn)
                            : conditions.All(OnThisColumn);
                        if (matches)
                            result.Entities.Add(new Microsoft.Xrm.Sdk.Entity(DocumentEntityName, Guid.NewGuid()));
                    }
                }
            }

            return result;
        }

        var hashCondition = conditions.FirstOrDefault(c =>
            c.AttributeName == "sprk_canonicalhash" && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal);
        var excludesLinkedCopies = conditions.Any(c =>
            c.AttributeName == "sprk_canonicaldocument" && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Null);
        if (hashCondition is null || hashCondition.Values.Count != 1 || hashCondition.Values[0] is not string hash
            || !excludesLinkedCopies)
        {
            return result;
        }

        lock (_gate)
        {
            CanonicalHashQueries.Add(hash);
            if (FailCanonicalHashLookups)
                throw new InvalidOperationException("Test: the canonical lookup by content hash failed.");
            var canonical = Documents.Values.FirstOrDefault(r =>
                string.Equals(r.CanonicalHash, hash, StringComparison.Ordinal) && r.CanonicalDocumentId is null);
            if (canonical is not null)
                result.Entities.Add(new Microsoft.Xrm.Sdk.Entity(DocumentEntityName, canonical.Id));
        }

        return result;
    }

    /// <summary>
    /// Task 055: builds the returned <c>sprk_document</c> entity carrying the attributes the query actually
    /// ASKED for.
    /// </summary>
    /// <remarks>
    /// <para><b>Why this exists.</b> Until task 055 the collision branch returned
    /// <c>new Entity(DocumentEntityName, match.Id)</c> — an id and nothing else — and ignored
    /// <see cref="Microsoft.Xrm.Sdk.Query.ColumnSet"/> entirely. That is invisible while the production
    /// projection asks for the id alone, and becomes a trap the moment it asks for more: a reproduce-first
    /// test for a WIDENED projection would have gone red because the FIXTURE models no columns, not because
    /// production code omitted them — a failure for the wrong reason, which is exactly what reproduce-first
    /// exists to rule out.</para>
    /// <para><b>Additive by construction.</b> The entity still carries its id, so every existing caller that
    /// reads only <c>.Id</c> is unchanged. An attribute the row has no value for is left ABSENT rather than
    /// set to null — Dataverse omits unset attributes, and a fixture that materialised nulls would let a
    /// consumer that mishandles "absent" pass here and fail live.</para>
    /// </remarks>
    private static Microsoft.Xrm.Sdk.Entity ProjectDocument(DocumentRow row, Microsoft.Xrm.Sdk.Query.ColumnSet? columns)
    {
        var entity = new Microsoft.Xrm.Sdk.Entity(DocumentEntityName, row.Id);
        if (columns is null)
            return entity;

        foreach (var column in columns.Columns)
        {
            switch (column)
            {
                case "sprk_documentname" when row.DocumentName is not null:
                    entity[column] = row.DocumentName;
                    break;
                case "sprk_filename" when row.FileName is not null:
                    entity[column] = row.FileName;
                    break;
                case "sprk_matter" when row.MatterId is { } matterId:
                    entity[column] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", matterId);
                    break;
            }
        }

        return entity;
    }

    private const string DocumentEntityName = "sprk_document";

    // ── SPE ───────────────────────────────────────────────────────────────────────────────────────

    internal FileHandleDto PutByPath(string driveId, string path, byte[] bytes)
    {
        lock (_gate)
        {
            UploadSmallCalls++;
            var item = SpeItems.Values.FirstOrDefault(i =>
                i.DriveId == driveId && string.Equals(i.Name, path, StringComparison.OrdinalIgnoreCase));
            if (item is null)
            {
                item = new SpeItem { DriveId = driveId, Id = $"item-{Guid.NewGuid():N}", Name = path };
                SpeItems[item.Id] = item;
            }
            item.Versions.Add(bytes);
            return Handle(item, bytes.Length);
        }
    }

    /// <summary>Task 025: how many times an upload was refused with a name collision (ConflictBehavior.Fail
    /// against an existing item) — the refusal writes nothing, so it is counted separately from
    /// <see cref="UploadSmallCalls"/>.</summary>
    public int CollisionRefusals { get; private set; }

    /// <summary>
    /// Task 025: path-keyed upload with an EXPLICIT conflict behaviour, mirroring the real Fail/Rename/Replace
    /// semantics <c>UploadSessionManager.PutContentWithConflictBehaviorAsync</c> implements against Graph.
    /// <c>Fail</c> on an existing name THROWS the same typed exception the facade does (no bytes written, no
    /// version added, no new item created) — the collision this method exists to reproduce. <c>Rename</c> on an
    /// existing name mints a NEW item under a non-colliding name (mirroring Graph's own auto-rename), leaving the
    /// existing item completely untouched. Both behave exactly like <see cref="PutByPath"/> when there is no
    /// collision, or under <c>Replace</c>.
    /// </summary>
    internal FileHandleDto PutByPathWithConflictBehavior(
        string driveId, string path, byte[] bytes, ConflictBehavior conflictBehavior)
    {
        lock (_gate)
        {
            var existing = SpeItems.Values.FirstOrDefault(i =>
                i.DriveId == driveId && string.Equals(i.Name, path, StringComparison.OrdinalIgnoreCase));

            if (existing is not null && conflictBehavior == ConflictBehavior.Fail)
            {
                CollisionRefusals++;
                throw new SpaarkeStorageException(
                    $"A file named '{path}' already exists in this location.",
                    statusCode: 409,
                    errorCode: "nameAlreadyExists");
            }

            if (existing is not null && conflictBehavior == ConflictBehavior.Rename)
            {
                UploadSmallCalls++;
                var renamed = NextAvailableName(driveId, path);
                var newItem = new SpeItem { DriveId = driveId, Id = $"item-{Guid.NewGuid():N}", Name = renamed };
                newItem.Versions.Add(bytes);
                SpeItems[newItem.Id] = newItem;
                UploadedItems.Add((driveId, newItem.Id));
                UploadedETags.Add(newItem.ETag);
                return Handle(newItem, bytes.Length);
            }

            UploadSmallCalls++;
            var item = existing ?? new SpeItem { DriveId = driveId, Id = $"item-{Guid.NewGuid():N}", Name = path };
            if (existing is null)
                SpeItems[item.Id] = item;
            item.Versions.Add(bytes);
            UploadedItems.Add((driveId, item.Id));
            UploadedETags.Add(item.ETag);
            return Handle(item, bytes.Length);
        }
    }

    /// <summary>Mirrors Graph's own conflictBehavior=rename: the first "name (n).ext" that does not collide.</summary>
    private string NextAvailableName(string driveId, string path)
    {
        var dot = path.LastIndexOf('.');
        var stem = dot >= 0 ? path[..dot] : path;
        var ext = dot >= 0 ? path[dot..] : string.Empty;
        for (var n = 1; ; n++)
        {
            var candidate = $"{stem} ({n}){ext}";
            if (!SpeItems.Values.Any(i => i.DriveId == driveId && string.Equals(i.Name, candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }
    }

    internal FileHandleDto? PutByItemId(string driveId, string itemId, byte[] bytes)
    {
        lock (_gate)
        {
            ReplaceCalls++;
            if (LockedItemIds.Contains(itemId))
                throw new DocumentLockedByWordException(itemId);
            if (!SpeItems.TryGetValue(itemId, out var item) || item.DriveId != driveId)
                return null; // the facade's 404 shape
            item.Versions.Add(bytes);
            return Handle(item, bytes.Length);
        }
    }

    /// <summary>
    /// Task 162 gate pass 2 (F3): an item's CURRENT metadata, with its LIVE eTag (the eTag moves with content and metadata
    /// changes), or <see langword="null"/> for an unknown item. The save no longer reads it (K4 dropped), but the world keeps it
    /// so a K4-style "re-read the eTag and retry" that came back would get a real eTag, retry, and fail the F2 theory instead of
    /// reading a null and passing.
    /// </summary>
    internal FileHandleDto? CurrentMetadata(string driveId, string itemId)
    {
        lock (_gate)
        {
            return SpeItems.TryGetValue(itemId, out var item) && string.Equals(item.DriveId, driveId, StringComparison.Ordinal)
                ? Handle(item, item.Versions[^1].Length)
                : null;
        }
    }

    internal string? LiveHash(string itemId)
    {
        lock (_gate)
        {
            return SpeItems.TryGetValue(itemId, out var item) ? ContentHash(item.Versions[^1]) : null;
        }
    }

    /// <summary>Task 047: how many times the save path READ an item's current content (the app-only download).</summary>
    public int DownloadCalls { get; private set; }

    /// <summary>Task 047: when set, every content read fails the way the facade does on a Graph error — it throws.</summary>
    public bool FailDownloads { get; set; }

    /// <summary>Task 047: the item's CURRENT content (its newest version); <c>null</c> for an unknown item (the facade's 404 shape).</summary>
    /// <summary>Task 145: every item whose content was read, in order (one entry per <see cref="Download"/> call).</summary>
    public List<string> DownloadedItemIds { get; } = new();

    internal Stream? Download(string itemId)
    {
        lock (_gate)
        {
            DownloadCalls++;
            DownloadedItemIds.Add(itemId);
            if (FailDownloads)
                throw new InvalidOperationException("Test: Failed to download file: Graph refused the read.");
            return SpeItems.TryGetValue(itemId, out var item) ? new MemoryStream(item.Versions[^1].ToArray()) : null;
        }
    }

    internal bool Delete(string itemId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (FailRecycleDeletes)
                throw new InvalidOperationException("Test: Failed to delete file: Graph refused the delete (status 403).");
            DeletedItemIds.Add(itemId);
            RecycledItemIds.Add(itemId);
            return SpeItems.Remove(itemId);
        }
    }

    /// <summary>Task 162: items removed by the recycle-bin delete (<c>SpeFileStore.DeleteFileAsync</c>); also in <see cref="DeletedItemIds"/>.</summary>
    public List<string> RecycledItemIds { get; } = new();

    /// <summary>Task 162 fix round 1 (item 2): when set, the recycle-bin delete throws (Graph refused it).</summary>
    public bool FailRecycleDeletes { get; set; }

    /// <summary>
    /// Task 162 fix round 1 (items 2, 6): called with the item id when the <c>sprk_document</c> item-reference read is asked
    /// (the first step of the own-upload removal), before it answers: a test aborts the request here, or reclaims the item.
    /// </summary>
    public Action<string>? OnUploadReferenceRecheck { get; set; }

    /// <summary>
    /// Task 162: items removed by the permanent delete (<c>SpeFileStore.PermanentDeleteAsync</c>), as the (drive, item) the call
    /// named; also in <see cref="DeletedItemIds"/>, which holds every removal of either kind.
    /// </summary>
    public List<(string DriveId, string ItemId)> PermanentlyDeletedItems { get; } = new();

    /// <summary>Task 162: when set, the permanent delete throws (Graph refused it, or the action is not supported).</summary>
    public bool FailPermanentDeletes { get; set; }

    /// <summary>Task 162: every (drive, item) a create upload returned, in order.</summary>
    public List<(string DriveId, string ItemId)> UploadedItems { get; } = new();

    /// <summary>Task 162 gate pass 1 (K3): the eTag each create upload returned, in the order of <see cref="UploadedItems"/>.</summary>
    public List<string> UploadedETags { get; } = new();

    /// <summary>Task 162 gate pass 1 (K3): the <c>If-Match</c> each permanent delete was sent with, in order.</summary>
    public List<string> PermanentDeleteIfMatches { get; } = new();

    /// <summary>
    /// Task 162 (K3 in gate pass 1): the permanent delete, conditional on <paramref name="ifMatch"/> as Graph's is: an item whose
    /// eTag moved since answers 412 (the facade's <see cref="EtagPreconditionFailedException"/>) and is not deleted.
    /// </summary>
    internal bool PermanentDelete(string driveId, string itemId, string ifMatch, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            PermanentDeleteIfMatches.Add(ifMatch);
            if (FailPermanentDeletes)
                throw new InvalidOperationException("Test: Failed to permanently delete the item (status 403).");
            if (SpeItems.TryGetValue(itemId, out var current) && !string.Equals(current.ETag, ifMatch, StringComparison.Ordinal))
                throw new EtagPreconditionFailedException(itemId, ifMatch);
            PermanentlyDeletedItems.Add((driveId, itemId));
            DeletedItemIds.Add(itemId);
            return SpeItems.Remove(itemId);
        }
    }

    /// <summary>Task 162: when set, every <c>sprk_communicationattachment</c> item-reference read finds a row (the item is referenced).</summary>
    public bool AttachmentRowsReferenceEveryItem { get; set; }

    /// <summary>Task 162: when set, the <c>sprk_communicationattachment</c> item-reference read throws.</summary>
    public bool FailAttachmentReferenceLookup { get; set; }

    /// <summary>Task 162: the item ids the <c>sprk_communicationattachment</c> item-reference read was asked about.</summary>
    public List<string> AttachmentReferenceQueries { get; } = new();

    private static FileHandleDto Handle(SpeItem item, long size) => new(
        Id: item.Id,
        Name: item.Name,
        ParentId: null,
        Size: size,
        CreatedDateTime: DateTimeOffset.UtcNow,
        LastModifiedDateTime: DateTimeOffset.UtcNow,
        ETag: item.ETag,
        IsFolder: false,
        WebUrl: item.WebUrl);

    // ── Authorization + Service Bus ───────────────────────────────────────────────────────────────

    internal AccessSnapshot Access(string userId, string resourceId)
    {
        lock (_gate)
        {
            AccessChecks.Add(resourceId);
            if (Guid.TryParse(resourceId, out var faulting) && FaultingAccessChecks.Contains(faulting))
                throw new InvalidOperationException("The access data source failed (test fault).");
            var rights = Guid.TryParse(resourceId, out var id) && AccessByDocumentId.TryGetValue(id, out var granted)
                ? granted
                : AccessRights.None;
            return new AccessSnapshot { UserId = userId, ResourceId = resourceId, AccessRights = rights };
        }
    }

    /// <summary>
    /// Task 138 (H2): whether the finalization workers this world does not run are taken to FINISH as soon as their message is
    /// queued, i.e. their "processed" mark is set (the default: every test that is not about a worker still running sees the
    /// workers done, as it did before the re-save waited on the mark). A test of "the first save's worker has not finished"
    /// sets it false and sets the marks itself (<see cref="OfficeVersionSaveTestWebAppFactory.MarkFinalizationProcessedAsync"/>).
    /// </summary>
    public bool WorkersFinishInstantly { get; set; } = true;

    /// <summary>
    /// Runs inside the Service Bus send, BEFORE the message is recorded, with the message's JSON. A test uses it to look at the
    /// job row at the moment the save queues (what the worker would find) or to record a worker's outcome on that row (a worker
    /// that finishes before the save's own request returns); a throw is a queue that failed.
    /// </summary>
    public Action<string>? OnFinalizationSend { get; set; }

    /// <summary>
    /// Task 138 (H2): makes the saved job look <paramref name="age"/> old to the code that reads it back. The effective view
    /// takes its age from the save's own view (<c>sprk_result</c>, <c>createdAt</c>), not from the row's <c>createdon</c>, so
    /// it is the view that is rewritten.
    /// </summary>
    public void AgeJob(Guid jobId, TimeSpan age)
    {
        lock (_gate)
        {
            var row = JobRows[jobId];
            var view = System.Text.Json.Nodes.JsonNode.Parse((string)row["Result"]!)!.AsObject();
            view["createdAt"] = DateTimeOffset.UtcNow.Subtract(age).ToString("O");
            row["Result"] = view.ToJsonString();
        }
    }

    /// <summary>Task 138: the message key (<c>IdempotencyKey</c>) of every finalization message queued, in order.</summary>
    public List<string> FinalizationMessageKeys { get; } = new();

    internal string? RecordFinalization(string messageJson)
    {
        string? messageKey = null;
        using var document = JsonDocument.Parse(messageJson);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (string.Equals(property.Name, "Payload", StringComparison.OrdinalIgnoreCase))
            {
                lock (_gate)
                {
                    FinalizationPayloads.Add(property.Value.Clone());
                }
            }
            else if (string.Equals(property.Name, "IdempotencyKey", StringComparison.OrdinalIgnoreCase)
                     && property.Value.ValueKind == JsonValueKind.String)
            {
                messageKey = property.Value.GetString();
                lock (_gate)
                {
                    FinalizationMessageKeys.Add(messageKey!);
                }
            }
        }

        return messageKey;
    }

    internal static byte[] ReadAll(Stream content)
    {
        using var buffer = new MemoryStream();
        if (content.CanSeek)
            content.Position = 0;
        content.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>Case-insensitive property read on a finalization payload.</summary>
    public static string? PayloadValue(JsonElement payload, string name)
    {
        foreach (var property in payload.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.ToString();
        }

        return null;
    }
}

/// <summary>
/// <see cref="OfficeTestWebAppFactory"/> with its Dataverse, SPE, Service Bus and access-data doubles bound to
/// one <see cref="OfficeVersionSaveWorld"/>. Everything else (auth handler, config, the
/// <see cref="CallerRecordAccessProbe"/> grant, the non-securable registry) is task 016's fixture, unchanged.
/// </summary>
/// <remarks>
/// <para><b>Two modes.</b> <c>new OfficeVersionSaveTestWebAppFactory(world)</c> is one host bound to one world, built per test
/// (unchanged). The protected parameterless constructor is the <b>shared-host mode</b> (bff-test-host-sharing-r1 task 010): one
/// host per test class, as its <c>IClassFixture</c>, with every test on its own world — see <see cref="OfficeVersionSaveTestWebAppFactory()"/>.
/// xUnit builds a class fixture through its only public constructor, so a class fixture is <see cref="OfficeVersionSaveSharedHost"/>
/// or a class-specific fixture derived from this factory.
/// The doubles are the same in both modes; they read <see cref="World"/> when they are called, not when the host is built.</para>
/// </remarks>
public class OfficeVersionSaveTestWebAppFactory : OfficeTestWebAppFactory, ISharedHostFixture
{
    private readonly OfficeVersionSaveWorld? _world;        // per-test mode: the one world the host serves
    private readonly Slot<OfficeVersionSaveWorld>? _worlds; // shared-host mode: the current test's world

    public OfficeVersionSaveTestWebAppFactory(OfficeVersionSaveWorld world)
    {
        _world = world;
        SharedHost = new SharedHostFixture(GetType());
    }

    /// <summary>
    /// Shared-host mode: one host for every test of the class that takes the fixture (<see cref="OfficeVersionSaveSharedHost"/>, or
    /// a class-specific fixture derived from this factory) as its <c>IClassFixture</c> and derives from
    /// <c>SharedHostTest&lt;TFixture&gt;</c> (copy <c>OfficeVersionSaveRevertTests</c>).
    /// </summary>
    /// <remarks>
    /// <para><b>Per test.</b> The test calls <see cref="UseNewWorld"/> (or <see cref="UseWorld"/>) before its first request and
    /// then works exactly as with a per-test host: seed the world, <c>CreateClient()</c>, assert on the world.</para>
    /// <para><b>Reset before every test</b> (<see cref="SharedHostFixture.BeginTest"/>, called by <c>SharedHostTest</c>):</para>
    /// <list type="bullet">
    /// <item>The world is unset — a request made before the test sets its own fails with <see cref="SlotNotSetException"/>
    /// instead of reading the previous test's rows, jobs and SPE items.</item>
    /// <item>Through the base factory (<see cref="OfficeTestWebAppFactory.EnableSharedHost"/>): the ownership double, the
    /// distributed cache (idempotency replays, finalization "processed" marks) and the memory cache.</item>
    /// </list>
    /// <para>The Dataverse, SPE, access and Service Bus doubles need no reset: they hold nothing, and forward every call to the
    /// current <see cref="World"/>. A class that needs more services than this host registers derives a fixture of its own
    /// from this one (an override of <c>ConfigureWebHost</c> that calls the base first) and registers its own resets with
    /// <see cref="SharedHost"/> — for example <c>OfficeVersionSaveNarrowingHost</c>.</para>
    /// <para>A test whose assertion is about the host's start-up keeps a host of its own (<c>// Keeps its own host: …</c>).</para>
    /// </remarks>
    protected OfficeVersionSaveTestWebAppFactory()
    {
        SharedHost = new SharedHostFixture(GetType());
        _worlds = SharedHost.CreateSlot<OfficeVersionSaveWorld>();
        EnableSharedHost(SharedHost);
    }

    /// <summary>The reset registry and overlap guard; used only in the shared-host mode.</summary>
    public SharedHostFixture SharedHost { get; }

    /// <summary>The world the host's doubles read: the constructor's in per-test mode, the current test's in shared-host mode.</summary>
    public OfficeVersionSaveWorld World => _world ?? _worlds!.Current;

    /// <summary>Task 155b-1: the current world's facts answer the filing decision's reads and the caller-rights probe (the base
    /// host's own are unused), in both modes.</summary>
    public override OfficeEmailFilingFacts EmailFiling => World.EmailFiling;

    /// <summary>Shared-host mode: gives the current test a fresh world and returns it.</summary>
    public OfficeVersionSaveWorld UseNewWorld() => UseWorld(new OfficeVersionSaveWorld());

    /// <summary>Shared-host mode: makes <paramref name="world"/> the current test's world and returns it.</summary>
    public OfficeVersionSaveWorld UseWorld(OfficeVersionSaveWorld world)
    {
        if (_worlds is null)
        {
            throw new InvalidOperationException("This factory was built for one world; UseWorld is for the shared-host mode.");
        }

        _worlds.Set(world);
        return world;
    }

    /// <summary>
    /// Every client this factory creates carries a caller bearer token.
    /// </summary>
    /// <remarks>
    /// §F.2 (fixture-config-first), found by running the suite: <c>AuthorizationService</c> FAILS CLOSED with
    /// <c>sdap.access.deny.no_caller_token</c> when a caller-scoped check has no bearer token — correct
    /// production behaviour (it refuses to degrade to app-only evaluation). The base fixture's
    /// <see cref="TestAuthHandler"/> authenticates WITHOUT an Authorization header, so without this every
    /// version save 403'd before the access data source was even consulted. Same arrangement as
    /// <c>DocumentIdentityContractTests</c>. The token's value is never validated by the test host.
    /// </remarks>
    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-caller-token");
    }

    /// <summary>
    /// Task 138: sets the "processed" mark the upload-finalization worker sets when it has finished a message, under that
    /// message's key — through the same cache resource, version and tenant id the worker uses, so the re-save's read sees it.
    /// Call it on the factory the test saves through: a factory made from this one with <c>WithWebHostBuilder</c> runs a
    /// host of its own.
    /// </summary>
    public Task MarkFinalizationProcessedAsync(string messageKey) => MarkProcessedAsync(
        Services.GetRequiredService<Sprk.Bff.Api.Infrastructure.Cache.ITenantCache>(),
        Services.GetRequiredService<IConfiguration>(),
        messageKey);

    private static async Task MarkProcessedAsync(
        Sprk.Bff.Api.Infrastructure.Cache.ITenantCache cache, IConfiguration configuration, string messageKey)
    {
        await cache.SetAsync<string>(
            Sprk.Bff.Api.Workers.Office.UploadFinalizationWorker.TenantIdForCache(configuration),
            Sprk.Bff.Api.Workers.Office.UploadFinalizationWorker.ProcessedMarkResource,
            messageKey,
            Sprk.Bff.Api.Workers.Office.UploadFinalizationWorker.ProcessedMarkVersion,
            Guid.NewGuid().ToString(),
            TimeSpan.FromDays(7));
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            // Every double reads World when it is CALLED (the current test's world in shared-host mode).

            var dataverse = new Mock<IDataverseService>();
            dataverse.Setup(d => d.TestConnectionAsync()).ReturnsAsync(true);
            dataverse
                .Setup(d => d.CreateDocumentAsync(It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((CreateDocumentRequest r, CancellationToken _) => World.CreateDocument(r));
            dataverse
                .Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
                .Callback((string id, UpdateDocumentRequest u, CancellationToken _) => World.ApplyUpdate(id, u))
                .Returns(Task.CompletedTask);
            dataverse
                .Setup(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string id, CancellationToken _) => World.ReadDocument(id));
            // Task 138: an email's attachment children (the loose mock answered an empty list before, so nothing else changes).
            dataverse
                .Setup(d => d.GetDocumentsByParentAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid parentId, CancellationToken _) => World.ChildrenOf(parentId));
            dataverse
                .Setup(d => d.CreateProcessingJobAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((object job, CancellationToken _) => World.RecordJob(job));
            dataverse
                .Setup(d => d.GetProcessingJobByIdempotencyKeyAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, CancellationToken _) => World.FindJobByIdempotencyKey(key));
            // Task 121: the save's duplicate lookup is the CALLER's newest job under the key.
            dataverse
                .Setup(d => d.GetCallersProcessingJobByIdempotencyKeyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, string oid, CancellationToken _) => World.FindCallersJobByIdempotencyKey(key, oid));
            // Task 060: the job read the status endpoint makes when it has no copy of its own. Unset before, so the loose
            // mock answered null and the read was never exercised against a row the save had written.
            dataverse
                .Setup(d => d.GetProcessingJobAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid id, CancellationToken _) => World.ReadJob(id));
            // Task 039: the job's status is state the save path WRITES (Failed / Completed) and later READS back
            // through the idempotency lookup, so the world records it rather than letting the loose mock drop it.
            dataverse
                .Setup(d => d.UpdateProcessingJobAsync(It.IsAny<Guid>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
                .Callback((Guid id, object update, CancellationToken _) => World.UpdateJob(id, update))
                .Returns(Task.CompletedTask);
            dataverse
                .Setup(d => d.RetrieveByAlternateKeyAsync(
                    "sprk_document", It.IsAny<Microsoft.Xrm.Sdk.KeyAttributeCollection>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, Microsoft.Xrm.Sdk.KeyAttributeCollection keys, string[] _, CancellationToken _) =>
                    World.RetrieveDocumentByItemId((string)keys["sprk_graphitemid"]));
            // ebilling-r1 task 095: the communication found by Message-ID (none unless a test registers one, as before).
            dataverse
                .Setup(d => d.GetCommunicationByInternetMessageIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string messageId, CancellationToken _) => World.CommunicationsByMessageId.TryGetValue(messageId, out var id)
                    ? new Microsoft.Xrm.Sdk.Entity("sprk_communication", id)
                    : null);
            dataverse
                .Setup(d => d.UpdateAsync("sprk_document", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Callback((string _, Guid id, Dictionary<string, object> fields, CancellationToken _) => World.ApplyGenericUpdate(id, fields))
                .Returns(Task.CompletedTask);
            // Task 024: answers the content-dedup canonical lookup from the world (empty for every other query,
            // as before), so the editable LINK a byte-identical "Save as new document" writes is observable.
            dataverse
                .Setup(d => d.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Microsoft.Xrm.Sdk.Query.QueryExpression query, CancellationToken ct) => World.RetrieveMultiple(query, ct));
            // Task 080 review (F1): the secure-record read RecordContainerResolver makes. Null for anything the world
            // has not registered as secure — the loose mock's previous answer, so no other test changes.
            dataverse
                .Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string entity, Guid id, string[] columns, CancellationToken _) =>
                    World.RetrieveRecord(entity, id)
                    // Task 155: the resolver's owningbusinessunit read for a non-securable target. An empty row (no
                    // owning business unit) keeps the save on the configured default, as before.
                    ?? (columns.Contains("owningbusinessunit") && !columns.Contains("sprk_issecure")
                        ? new Microsoft.Xrm.Sdk.Entity(entity, id)
                        : null)!);
            services.RemoveAll<IDataverseService>();
            services.AddSingleton(dataverse.Object);

            var securable = new Mock<ISecurableEntityRegistry>();
            securable
                .Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => World.SecureRecords.Keys.Select(k => k.Entity).ToHashSet(StringComparer.OrdinalIgnoreCase));
            securable
                .Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => World.SecureRecords.Keys.Select(k => k.Entity).ToHashSet(StringComparer.OrdinalIgnoreCase));
            // task 151: ONE question — securable if the world holds a secure record of that entity; otherwise a
            // real entity only by LOGICAL name, as the real registry answers.
            securable
                .Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string name, CancellationToken _) => TestEntityCatalog.Classify(
                    name,
                    isSecurable: n => World.SecureRecords.Keys.Any(k => k.Entity == n),
                    isKnown: OfficeTestWebAppFactory.IsAssociationLogicalName));
            services.RemoveAll<ISecurableEntityRegistry>();
            services.AddSingleton(securable.Object);

            // Task 025: the collision-target lookup (OfficeDocumentPersistence.FindDocumentIdByLocationAsync)
            // reads through IGenericEntityService, not IDataverseService — but per GraphModule.cs,
            // IGenericEntityService (along with IDocumentDataverseService and IProcessingJobService) is
            // registered as `sp.GetRequiredService<IDataverseService>()`, and IDataverseService itself
            // INHERITS IGenericEntityService (the composite-interface pattern this factory's base class
            // already documents above, "IDataverseService is the ONE composite implementation..."). The
            // `dataverse` mock just above therefore ALREADY answers IGenericEntityService.RetrieveMultipleAsync
            // via its RetrieveMultipleAsync setup — no separate registration needed (an explicit one was
            // tried and found to be an unnecessary, behavior-preserving-in-theory-but-NOT-in-Moq-practice
            // duplicate: it is NOT wired here, deliberately).

            var graphClientFactory = Mock.Of<IGraphClientFactory>();
            var spe = new Mock<SpeFileStore>(
                MockBehavior.Loose,
                new ContainerOperations(graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<ILogger<ContainerOperations>>()),
                new DriveItemOperations(graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<ILogger<DriveItemOperations>>()),
                new UploadSessionManager(graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
                new UserOperations(graphClientFactory, Mock.Of<ILogger<UserOperations>>()),
                null!);
            spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string driveId, string path, Stream content, CancellationToken _) =>
                    (FileHandleDto?)World.PutByPath(driveId, path, OfficeVersionSaveWorld.ReadAll(content)));
            // Task 025: OfficeStorageUploader now always calls THIS explicit-conflictBehavior overload (the
            // create path passes Fail by default, Rename for "Keep both") — the 4-arg mock above is kept for
            // any other caller, but is no longer reachable from the Office save path.
            spe.Setup(s => s.UploadSmallAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                    It.IsAny<ConflictBehavior>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string driveId, string path, Stream content, ConflictBehavior conflictBehavior, CancellationToken _) =>
                    (FileHandleDto?)World.PutByPathWithConflictBehavior(driveId, path, OfficeVersionSaveWorld.ReadAll(content), conflictBehavior));
            // Task 171: the version is written APP-ONLY (the route's write gate decided; the pointer is verified first).
            spe.Setup(s => s.ReplaceFileContentAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string driveId, string itemId, Stream content, string? _, CancellationToken _) =>
                    World.PutByItemId(driveId, itemId, OfficeVersionSaveWorld.ReadAll(content)));
            spe.Setup(s => s.GetItemCreatorAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string driveId, string itemId, CancellationToken _) => World.ItemCreator(driveId, itemId));
            spe.Setup(s => s.GetQuickXorHashAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string itemId, CancellationToken _) => World.LiveHash(itemId));
            // Task 047: a version save's duplicate check reads the item's CURRENT content to confirm the document still
            // holds what the completed job wrote.
            spe.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string itemId, CancellationToken _) => World.Download(itemId));
            spe.Setup(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string itemId, CancellationToken ct) => World.Delete(itemId, ct));
            // Task 162: the permanent delete of the save's own upload (World.FailPermanentDeletes makes it throw; gate pass 1 K3: a
            // moved eTag answers 412).
            spe.Setup(s => s.PermanentDeleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string driveId, string itemId, string ifMatch, CancellationToken ct) =>
                    Task.FromResult(World.PermanentDelete(driveId, itemId, ifMatch, ct)));
            // Task 162 gate pass 2 (F3): the item's CURRENT metadata with its LIVE eTag, app-only and uncached, so a returning
            // K4 retry would read a real eTag and fire (failing the F2 theory) rather than read a loose mock's null and skip.
            spe.Setup(s => s.GetFileMetadataUncachedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string driveId, string itemId, CancellationToken _) => World.CurrentMetadata(driveId, itemId));
            services.RemoveAll<SpeFileStore>();
            services.AddScoped(_ => spe.Object);

            var access = new Mock<IAccessDataSource>();
            access
                .Setup(a => a.GetUserAccessAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string userId, string resourceId, string? _, CancellationToken _) => World.Access(userId, resourceId));
            services.RemoveAll<IAccessDataSource>();
            services.AddSingleton(access.Object);

            services.RemoveAll<OfficeJobQueue>();
            services.AddScoped(sp => new OfficeJobQueue(
                FinalizationBus(() => World, sp.GetRequiredService<Sprk.Bff.Api.Infrastructure.Cache.ITenantCache>(), sp.GetRequiredService<IConfiguration>()),
                Options.Create(new ServiceBusOptions()),
                sp.GetRequiredService<ILogger<OfficeJobQueue>>()));
        });
    }

    /// <summary>
    /// The Service Bus double for one host: it records each finalization message in the world and, while
    /// <see cref="OfficeVersionSaveWorld.WorkersFinishInstantly"/>, sets the message's "processed" mark in
    /// <paramref name="cache"/>, the cache of the host that sent it.
    /// </summary>
    /// <remarks>
    /// The mark must not go through this factory's own <see cref="WebApplicationFactory{TEntryPoint}.Services"/>. For a factory
    /// made with <c>WithWebHostBuilder</c>, the host that saves is the derived one, and reading <c>Services</c> here started
    /// this factory's own host instead: the mark landed in a cache the save never reads, and that second host was never
    /// disposed, so it and the derived host stayed in memory for the rest of the test run.
    /// </remarks>
    private static ServiceBusClient FinalizationBus(
        Func<OfficeVersionSaveWorld> world, Sprk.Bff.Api.Infrastructure.Cache.ITenantCache cache, IConfiguration configuration)
    {
        var sender = new Mock<ServiceBusSender>();
        sender
            .Setup(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
            // Awaited, never blocked on: a sync-over-async wait here held a thread-pool thread inside every save request
            // and added about 1.8 s to each test that queues a finalization.
            .Returns(async (ServiceBusMessage message, CancellationToken _) =>
            {
                var current = world();
                current.OnFinalizationSend?.Invoke(message.Body.ToString());
                var messageKey = current.RecordFinalization(message.Body.ToString());
                if (current.WorkersFinishInstantly && messageKey is not null)
                    await MarkProcessedAsync(cache, configuration, messageKey);
            });
        var serviceBus = new Mock<ServiceBusClient>();
        serviceBus.Setup(c => c.CreateSender(It.IsAny<string>())).Returns(sender.Object);
        return serviceBus.Object;
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 010: <see cref="OfficeVersionSaveTestWebAppFactory"/> in its shared-host mode, as a class fixture
/// (xUnit needs a fixture type with one public constructor). A test class that needs nothing beyond the version-save world takes
/// this one; a class that registers more derives its own fixture from <see cref="OfficeVersionSaveTestWebAppFactory"/>.
/// </summary>
public sealed class OfficeVersionSaveSharedHost : OfficeVersionSaveTestWebAppFactory
{
}

// =====================================================================================================
// FR-11 — THE WORD PANE'S WIRE SHAPE (spaarkeai-word-add-in-r1 task 024)
// =====================================================================================================

/// <summary>
/// The contract between the Word pane's <c>useSaveFlow</c> and <c>POST /api/office/save</c> for FR-11, posted as
/// the RAW JSON the pane builds — camelCase, with the members it sends that the server model does not name
/// (<c>documentMetadata</c>, <c>aiOptions</c>, <c>document.contentType</c>) — rather than as a server-side
/// <see cref="SaveRequest"/>, so a drift in either side's field names fails here.
/// </summary>
/// <remarks>
/// <para><b>The default (an identified document)</b> sends <c>document.existingDocumentId</c> (bare-lowercase,
/// ADR-044) with <c>document.isNewVersion: true</c>, no <c>targetEntity</c>, and its idempotency key in BOTH the body
/// and the <c>X-Idempotency-Key</c> header. The body key matters: the server's persistent job dedupe reads
/// <c>SaveRequest.IdempotencyKey</c>, while the header only reaches the <c>IdempotencyFilter</c> response cache.</para>
/// <para><b>The override</b> ("A new document") sends neither version field and a header key only — the create path,
/// byte-for-byte as before task 024.</para>
/// </remarks>
[Trait("status", "repaired")]
public class OfficeSaveAddInWireContractTests
    : SharedHostTest<OfficeVersionSaveSharedHost>, IClassFixture<OfficeVersionSaveSharedHost>
{
    // bff-test-host-sharing-r1 task 023: one host for the class; each test takes a fresh world (Fixture.UseNewWorld()), and the
    // fixture empties the distributed cache and the ownership double between tests (copy of OfficeVersionSaveRevertTests).
    public OfficeSaveAddInWireContractTests(OfficeVersionSaveSharedHost fixture)
        : base(fixture)
    {
    }

    // FR-02 (task 014): REAL minimal .docx bytes — see the note on OfficeVersionSaveContractTests' fixtures.
    private static readonly byte[] InitialBytes = MinimalDocx.Create("wire initial");
    private static readonly byte[] Revision2 = MinimalDocx.Create("wire revision 2");
    private static readonly byte[] Revision3 = MinimalDocx.Create("wire revision 3");

    /// <summary>The body useSaveFlow builds for a Word Document save.</summary>
    private static string PaneBody(byte[] bytes, string? existingDocumentId, string? bodyKey, bool withTarget = false)
    {
        var document = new Dictionary<string, object?>
        {
            ["fileName"] = "Brief.docx",
            ["title"] = "Brief",
            ["contentType"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ["contentBase64"] = Convert.ToBase64String(bytes),
        };
        if (existingDocumentId is not null)
        {
            document["existingDocumentId"] = existingDocumentId;
            document["isNewVersion"] = true;
        }

        var body = new Dictionary<string, object?>
        {
            ["contentType"] = "Document",
            ["triggerAiProcessing"] = true,
            ["aiOptions"] = new { profileSummary = true, ragIndex = true, deepAnalysis = false },
            ["documentMetadata"] = new { name = "Brief" },
            ["document"] = document,
        };
        if (withTarget)
        {
            body["targetEntity"] = new { entityType = "Matter", entityId = Guid.NewGuid(), displayName = "Acme v. Beta" };
        }
        if (bodyKey is not null)
        {
            body["idempotencyKey"] = bodyKey;
        }

        return JsonSerializer.Serialize(body);
    }

    private static HttpRequestMessage PanePost(string json, string headerKey)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        };
        message.Headers.Add("X-Idempotency-Key", headerKey);
        return message;
    }

    private static string Key(string label) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(label))).ToLowerInvariant();

    [Fact]
    public async Task Post_OfficeSave_PaneVersionSaveBody_Returns202_WritesAVersion_AndLeavesExactlyOneRow()
    {
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);
        var key = Key("revision-2");

        var response = await Fixture.CreateClient().SendAsync(
            PanePost(PaneBody(Revision2, documentId.ToString("D"), key), key));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.Documents.Should().ContainSingle("an identified document's save produces no second row")
            .Which.Key.Should().Be(documentId);
        world.DocumentCreates.Should().Be(0);
        world.SpeItems[itemId].Versions.Should().HaveCount(2);
        world.AccessChecks.Should().ContainSingle().Which.Should().Be(documentId.ToString("D"));
        var job = world.Jobs.Should().ContainSingle().Subject;
        job.Name.Should().StartWith("Document Version Save - ");
        job.IdempotencyKey.Should().Be(key, "the body key the pane sends is the server's persistent dedupe key");
    }

    [Fact]
    public async Task Post_OfficeSave_PaneVersionSave_WithAnUppercaseId_IsCanonicalizedAtTheServerBoundary()
    {
        // ADR-044: the pane canonicalizes before sending, and the server does again — a typed Guid formatted "D".
        var world = Fixture.UseNewWorld();
        var (documentId, _) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);
        var key = Key("uppercase");

        var response = await Fixture.CreateClient().SendAsync(
            PanePost(PaneBody(Revision2, documentId.ToString("D").ToUpperInvariant(), key), key));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.AccessChecks.Should().ContainSingle().Which.Should().Be(documentId.ToString("D"));
        world.DocumentCreates.Should().Be(0);
    }

    [Fact]
    public async Task SuccessivePaneRevisions_EachWithItsOwnKey_AreEachWritten_AndAnIdenticalResendIsNot()
    {
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);
        var client = Fixture.CreateClient();
        var id = documentId.ToString("D");

        (await client.SendAsync(PanePost(PaneBody(Revision2, id, Key("r2")), Key("r2"))))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await client.SendAsync(PanePost(PaneBody(Revision3, id, Key("r3")), Key("r3"))))
            .StatusCode.Should().Be(HttpStatusCode.Accepted, "a different revision is a different operation");
        world.SpeItems[itemId].Versions.Should().HaveCount(3);

        // The pane re-sending the same revision sends the same key — it is de-duplicated, never re-written.
        var resend = await client.SendAsync(PanePost(PaneBody(Revision3, id, Key("r3")), Key("r3")));
        resend.IsSuccessStatusCode.Should().BeTrue();
        world.SpeItems[itemId].Versions.Should().HaveCount(3, "an identical re-send writes nothing new");
        world.Documents.Should().HaveCount(1);
        world.DocumentCreates.Should().Be(0);
    }

    [Fact]
    public async Task PaneRetryAfterALockedRefusal_WithTheNextAttemptKey_WritesTheVersion()
    {
        // The pane counts the failed attempt into its next key, so the retry is not answered with the FAILED job
        // that the refused attempt left behind under the first key.
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);
        world.LockedItemIds.Add(itemId);
        var client = Fixture.CreateClient();
        var id = documentId.ToString("D");

        var refused = await client.SendAsync(PanePost(PaneBody(Revision2, id, Key("attempt-0")), Key("attempt-0")));
        refused.StatusCode.Should().Be((HttpStatusCode)423);
        world.SpeItems[itemId].Versions.Should().HaveCount(1);

        world.LockedItemIds.Remove(itemId); // the user closed the other editor
        var retried = await client.SendAsync(PanePost(PaneBody(Revision2, id, Key("attempt-1")), Key("attempt-1")));

        retried.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.SpeItems[itemId].Versions.Should().HaveCount(2);
        world.Documents.Should().HaveCount(1);
        world.DocumentCreates.Should().Be(0);
    }

    [Fact]
    public async Task Post_OfficeSave_PaneOverrideBody_CreatesANewRow_AndNeverEngagesTheVersionGate()
    {
        var world = Fixture.UseNewWorld();
        var (_, seededItemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);

        var response = await Fixture.CreateClient().SendAsync(
            PanePost(PaneBody(Revision2, existingDocumentId: null, bodyKey: null, withTarget: true), Key("override")));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.DocumentCreates.Should().Be(1, "the override creates a new sprk_document");
        world.AccessChecks.Should().BeEmpty("no existingDocumentId → the version-save gate does not engage");
        world.ReplaceCalls.Should().Be(0);
        world.SpeItems[seededItemId].Versions.Should().HaveCount(1, "the identified document's file is untouched");
        world.Jobs.Should().ContainSingle().Which.Name.Should().StartWith("Document Save - ");
    }
}

// =====================================================================================================
// SAVE-SPINE DEFECTS — spaarkeai-word-add-in-r1 task 039 (findings 1 and 3, plus the key-shape pins)
// =====================================================================================================

/// <summary>
/// The idempotency-key contract and the job-status result of <c>POST /api/office/save</c>, after task 039:
/// <list type="bullet">
/// <item><b>Finding 1 — one authoritative source.</b> Whether a save runs is decided by the key in the request
/// BODY (<c>idempotencyKey</c>), else by the server's own key, which is content-aware for every Document save.
/// The <c>X-Idempotency-Key</c> header is never that key: it only names the 24-hour response-replay cache
/// (<c>IdempotencyFilter</c>), and for a Document save that cache entry is bound to the exact request body, so a
/// reused header can never replay a response for a different document. Email and Attachment keep today's
/// header-keyed replay (their header already names the immutable message/attachment the server key names).</item>
/// <item><b>Finding 3 — a completed job names its document.</b> Every save that completes carries
/// <c>result.artifact.id</c>: the created document, the existing document a version was written to, or the
/// canonical an immutable duplicate resolved to.</item>
/// </list>
/// </summary>
/// <remarks>Same world and fixture as task 023/024 (<see cref="OfficeVersionSaveWorld"/>): module-boundary doubles
/// only, and the REAL route — filters, <c>IdempotencyFilter</c> over the in-memory distributed cache, handler,
/// <c>OfficeService</c>. No <c>Mock&lt;HttpMessageHandler&gt;</c> (ADR-038 B1).</remarks>
[Trait("status", "repaired")]
public class OfficeSaveSpineIdempotencyContractTests
    : SharedHostTest<OfficeVersionSaveSharedHost>, IClassFixture<OfficeVersionSaveSharedHost>
{
    // bff-test-host-sharing-r1 task 023: one host for the class; each test takes a fresh world (Fixture.UseNewWorld()), and the
    // fixture empties the distributed cache and the ownership double between tests (copy of OfficeVersionSaveRevertTests).
    public OfficeSaveSpineIdempotencyContractTests(OfficeVersionSaveSharedHost fixture)
        : base(fixture)
    {
    }

    // FR-02 (task 014): REAL minimal .docx bytes — see the note on OfficeVersionSaveContractTests' fixtures.
    // The ContentHash assertions below are unaffected: they hash the REQUEST's base64, which the stamper
    // never touches (it works on a decoded copy and never writes back to the request).
    private static readonly byte[] InitialBytes = MinimalDocx.Create("spine initial");
    private static readonly byte[] Revision2 = MinimalDocx.Create("spine revision 2");
    private static readonly byte[] Revision3 = MinimalDocx.Create("spine revision 3");

    private static HttpRequestMessage Post(SaveRequest body, string? headerKey)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save") { Content = JsonContent.Create(body) };
        if (headerKey is not null)
            message.Headers.Add("X-Idempotency-Key", headerKey);
        return message;
    }

    /// <summary>The server's key for a canonical string — <c>OfficeService.GenerateIdempotencyKey</c>'s final step.</summary>
    internal static string ServerKey(string canonical) =>
        Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

    /// <summary>The content component — SHA-256 (upper hex) of the base64 the request carries (task 023's hashing).</summary>
    internal static string ContentHash(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Convert.ToBase64String(bytes))));

    private static async Task<JobStatusResponse> PollAsync(HttpClient client, SaveResponse saved)
    {
        var response = await client.GetAsync($"/api/office/jobs/{saved.JobId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JobStatusResponse>())!;
    }

    // ── Finding 1: which key decides ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task VersionSaves_WhoseHeaderAndBodyKeysDisagree_AreDecidedByTheBodyKey_NotReplayedUnderTheReusedHeader()
    {
        // A client that keeps ONE header across revisions but sends a fresh body key per revision. Before task
        // 039 the header answered the second revision from the response cache — its body key, the key the save
        // spine treats as authoritative, was never consulted, and the new bytes were never written.
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);
        var client = Fixture.CreateClient();
        var target = new SaveEntityReference { EntityType = "matter", EntityId = Guid.NewGuid() };

        var second = OfficeVersionSaveWorld.VersionSave(documentId, Revision2) with { TargetEntity = target, IdempotencyKey = "body-r2" };
        var third = OfficeVersionSaveWorld.VersionSave(documentId, Revision3) with { TargetEntity = target, IdempotencyKey = "body-r3" };

        (await client.SendAsync(Post(second, "one-header"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var response = await client.SendAsync(Post(third, "one-header"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        response.Headers.GetValues("X-Idempotency-Status").Should().Equal(new[] { "new" },
            "a reused header never replays a response for a different Document body");
        world.SpeItems[itemId].Versions.Should().HaveCount(3, "the third revision is written");
        // FR-02 (task 014): the stored version carries this document's identity stamp, so the content claim is
        // made against body text rather than raw bytes.
        MinimalDocx.ReadBodyText(world.SpeItems[itemId].Versions[^1]).Should().Be("spine revision 3");
        world.Jobs.Select(j => j.IdempotencyKey).Should().Equal(new[] { "body-r2", "body-r3" },
            "the BODY key is the persistent key; the header never becomes it");
    }

    [Fact]
    public async Task DocumentSave_WithAHeaderKeyOnly_IsKeyedByTheServer_NeverByTheHeader()
    {
        var world = Fixture.UseNewWorld();

        var response = await Fixture.CreateClient().SendAsync(
            Post(OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", InitialBytes), "pane-header-key"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.Jobs.Should().ContainSingle().Which.IdempotencyKey.Should().NotBe("pane-header-key");
    }

    [Fact]
    public async Task EmailSave_UnderAReusedHeader_WithADifferentBody_IsStillReplayedFromTheResponseCache_AsBefore()
    {
        // Email/Attachment replay is deliberately UNCHANGED by task 039: the pane's Outlook header already names
        // the immutable message (and record) the server key names, so a header hit is a request the persistent
        // key would also have de-duplicated. The subject is the only thing that differs here.
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var target = new SaveEntityReference { EntityType = "matter", EntityId = Guid.NewGuid() };
        SaveRequest Email(string subject) => new()
        {
            ContentType = SaveContentType.Email,
            TargetEntity = target,
            Email = new EmailMetadata { Subject = subject, SenderEmail = "sender@test.com", InternetMessageId = "<m1@test>" },
        };

        (await client.SendAsync(Post(Email("Filing"), "outlook-header"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var replay = await client.SendAsync(Post(Email("Filing (renamed)"), "outlook-header"));

        replay.StatusCode.Should().Be(HttpStatusCode.Accepted);
        replay.Headers.GetValues("X-Idempotency-Status").Should().Equal(new[] { "cached" });
        world.DocumentCreates.Should().Be(1);
        world.Jobs.Should().ContainSingle();
    }

    // ── The server key: create gains content, everything else is byte-for-byte unchanged ────────────

    [Fact]
    public async Task DocumentCreateKey_CarriesTheContentHash()
    {
        var world = Fixture.UseNewWorld();
        var request = OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", InitialBytes);

        (await Fixture.CreateClient().PostAsJsonAsync("/api/office/save", request))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);

        var canonical = $"Document|matter|{request.TargetEntity!.EntityId}|||Brief.docx||create-content:{ContentHash(InitialBytes)}";
        world.Jobs.Should().ContainSingle().Which.IdempotencyKey.Should().Be(ServerKey(canonical));
    }

    [Fact]
    public async Task VersionSaveKey_IsUnchangedByTask039()
    {
        // Task 023's shape, pinned: the create-key change must not move it.
        var world = Fixture.UseNewWorld();
        var (documentId, _) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);
        var request = OfficeVersionSaveWorld.VersionSave(documentId, Revision2);

        (await Fixture.CreateClient().PostAsJsonAsync("/api/office/save", request))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);

        var canonical = $"Document|matter|{request.TargetEntity!.EntityId}|||Brief.docx|{documentId}|version-content:{ContentHash(Revision2)}";
        world.Jobs.Should().ContainSingle().Which.IdempotencyKey.Should().Be(ServerKey(canonical));
    }

    [Theory]
    [InlineData(SaveContentType.Email)]
    [InlineData(SaveContentType.Attachment)]
    public async Task EmailAndAttachmentKeys_AreUnchangedByTask039(SaveContentType contentType)
    {
        var world = Fixture.UseNewWorld();
        var target = new SaveEntityReference { EntityType = "matter", EntityId = Guid.NewGuid() };
        var request = new SaveRequest
        {
            ContentType = contentType,
            TargetEntity = target,
            Email = contentType == SaveContentType.Email
                ? new EmailMetadata { Subject = "Filing", SenderEmail = "sender@test.com" }
                : null,
            Attachment = contentType == SaveContentType.Attachment
                ? new AttachmentMetadata { AttachmentId = "att-1", FileName = "Exhibit A.pdf", ContentBase64 = Convert.ToBase64String(Revision2) }
                : null,
        };

        (await Fixture.CreateClient().PostAsJsonAsync("/api/office/save", request))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);

        var canonical = contentType == SaveContentType.Email
            ? $"Email|matter|{target.EntityId}|Filing|||"
            : $"Attachment|matter|{target.EntityId}||att-1||";
        world.Jobs.Should().ContainSingle().Which.IdempotencyKey.Should().Be(ServerKey(canonical),
            "the Email/Attachment canonical string carries no content component, before or after task 039");
    }

    // ── Finding 3: a completed job names its document ─────────────────────────────────────────────

    [Fact]
    public async Task CompletedCreateSave_JobStatusCarriesTheCreatedDocumentId()
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", InitialBytes));
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var created = world.Documents.Values.Should().ContainSingle().Subject;

        var job = await PollAsync(client, (await response.Content.ReadFromJsonAsync<SaveResponse>())!);

        job.Status.Should().Be(JobStatus.Completed);
        job.Result.Should().NotBeNull("the pane can only reach its success state when the completed job names the document");
        job.Result!.Artifact!.Id.Should().Be(created.Id);
        job.Result.Artifact.Type.Should().Be(ArtifactType.Document);
        job.Result.Artifact.SpeFileId.Should().Be(created.ItemId);
        job.Result.Artifact.WebUrl.Should().Be(created.FilePath);
    }

    [Fact]
    public async Task CompletedVersionSave_JobStatusCarriesTheExistingDocumentId()
    {
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument("b!doc-drive", "Brief.docx", InitialBytes);
        var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", OfficeVersionSaveWorld.VersionSave(documentId, Revision2));
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var job = await PollAsync(client, (await response.Content.ReadFromJsonAsync<SaveResponse>())!);

        job.Status.Should().Be(JobStatus.Completed);
        job.Result!.Artifact!.Id.Should().Be(documentId, "a version is written to the EXISTING document");
        job.Result.Artifact.Type.Should().Be(ArtifactType.Document);
        job.Result.Artifact.SpeFileId.Should().Be(itemId);
    }

    [Fact]
    public async Task CompletedEmailSave_JobStatusCarriesItsDocumentId()
    {
        // Finding 3 is equally a defect for Outlook: the same pane hook needs the id to reach its success state.
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var request = new SaveRequest
        {
            ContentType = SaveContentType.Email,
            TargetEntity = new SaveEntityReference { EntityType = "matter", EntityId = Guid.NewGuid() },
            Email = new EmailMetadata { Subject = "Filing", SenderEmail = "sender@test.com" },
        };

        var response = await client.PostAsJsonAsync("/api/office/save", request);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var created = world.Documents.Values.Should().ContainSingle().Subject;

        var job = await PollAsync(client, (await response.Content.ReadFromJsonAsync<SaveResponse>())!);

        job.Result.Should().NotBeNull("the Outlook pane completes on result.artifact.id too");
        job.Result!.Artifact!.Id.Should().Be(created.Id);
    }

    [Fact]
    public async Task AttachmentDeduplicatedToAnExistingCanonical_JobStatusCarriesTheCanonicalId()
    {
        // The IMMUTABLE suppress branch (Email/Attachment only since task 028): no row is created, the transient
        // upload is deleted, and the job completes "DeduplicatedToExisting". It now names the canonical it
        // resolved to, so the pane can open that document instead of stalling on the job card.
        var world = Fixture.UseNewWorld();
        var (canonicalId, _) = world.SeedDocument("b!doc-drive", "Exhibit A.pdf", Revision2);
        var client = Fixture.CreateClient();
        var request = new SaveRequest
        {
            ContentType = SaveContentType.Attachment,
            TargetEntity = new SaveEntityReference { EntityType = "matter", EntityId = Guid.NewGuid() },
            Attachment = new AttachmentMetadata { AttachmentId = "att-1", FileName = "Exhibit A.pdf", ContentBase64 = Convert.ToBase64String(Revision2) },
        };

        var response = await client.PostAsJsonAsync("/api/office/save", request);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.DocumentCreates.Should().Be(0, "precondition: the immutable duplicate branch ran");
        world.DeletedItemIds.Should().ContainSingle();

        var job = await PollAsync(client, (await response.Content.ReadFromJsonAsync<SaveResponse>())!);

        job.CurrentPhase.Should().Be("DeduplicatedToExisting");
        job.Result.Should().NotBeNull("the pane completes on result.artifact.id");
        job.Result!.Artifact!.Id.Should().Be(canonicalId);
        job.Result.Artifact.SpeFileId.Should().BeNull("the transient upload was deleted; the canonical's own file is not re-read");
    }
}
