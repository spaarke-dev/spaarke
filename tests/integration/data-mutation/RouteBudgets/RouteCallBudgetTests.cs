using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.RateLimiting;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Membership.Events;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Api.Communication;
using Sprk.Bff.Api.Tests.Api.Documents;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using Relocation = Sprk.Bff.Api.Tests.DataMutation.DocumentContainer.DocumentContainerRelocatorTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RouteBudgets;

/// <summary>
/// bff-performance-r1 task 003 (spec FR-08, P8): call-count budgets for the two hot routes that run on a real HTTP host, the attach
/// <c>POST /api/v1/documents/{id}/file</c> and the send <c>POST /api/communications/send</c> (the two record creates, matter and
/// document, are <c>SecureChildOwnershipAiToolTests.RouteCallBudget</c>), and the ratchet's own must-fire and must-not-fire controls.
/// Each budget test drives the REAL route (its filters and handler) on a host whose Dataverse, Graph and Service Bus boundaries are the
/// fakes the route's contract tests already use, counted by <see cref="RouteCallProfile"/>, then holds the request to its entry in
/// <c>route-call-budgets.json</c>.
/// </summary>
/// <remarks>
/// <para>A budget is the calls ONE request makes on a host that has served nothing before it (no warm cache), counted at the module
/// boundaries these hosts fake. It is not a live call count: it is the guard that a change cannot add a call, or read one table's metadata
/// twice, without the reviewer seeing a baseline edit.</para>
/// <para><c>index-file</c> is not budgeted: after tasks 030 and 031 the wizards no longer call it.</para>
/// </remarks>
public sealed class RouteCallBudgetTests : IClassFixture<CommunicationRecordAuthorizationHost>
{
    private const string MatterSet = "sprk_matters";
    private static readonly Guid Matter = Guid.Parse("0b0d0b0d-0b0d-4b0d-8b0d-000000000003");

    private readonly CommunicationRecordAuthorizationHost _host;

    public RouteCallBudgetTests(CommunicationRecordAuthorizationHost host)
    {
        _host = host;
        _host.Reset();
    }

    // ── The routes ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DocumentAttach_OfTheUploadersOwnFile_StaysWithinItsCallBudget()
    {
        var profile = new RouteCallProfile();
        await using var host = await AttachHost.StartAsync(profile);

        var response = await host.PostAsync($"/api/v1/documents/{Relocation.DocumentId}/file",
            new { driveId = Relocation.CustomerA1Container, itemId = Relocation.Item });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        host.CountSharePointFacadeCalls();
        RouteCallBudgets.AssertWithinBaseline("document-attach", profile);
    }

    [Fact]
    public async Task CommunicationSend_AnEmailFiledToAMatter_StaysWithinItsCallBudget()
    {
        _host.Probe.Grant(MatterSet, Matter, AccessRights.Read | AccessRights.AppendTo);
        var profile = new RouteCallProfile();
        // A derived host of its own: a budget is the calls ONE request makes on a host that has served nothing before it (no warm cache), counted
        // by wrappers registered at build time, so the send route's host is built for this test alone and is the only BFF host of the class.
        using var factory = _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => CountSendBoundaries(services, profile)));
        using var client = factory.CreateClient();

        var response = await client.SendAsync(CommunicationRecordAuthorizationHost.Request(HttpMethod.Post, "/api/communications/send", new
        {
            to = new[] { "recipient@outside.com" },
            subject = "Re: the matter",
            body = "<p>Please see the update.</p>",
            communicationType = "Email",
            sendMode = "SharedMailbox",
            associations = new object[] { new { entityType = "sprk_matter", entityId = Matter } },
        }));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _host.EmailSender.Sent.Should().ContainSingle("the email went out once");
        // bff-performance-r1 task 021 (FR-01): the route queues the post-send tail instead of running it in the request, and threads the
        // message first (a message with no thread is not on its record's timeline).
        var queued = profile.Calls.Should().ContainSingle(c => c.Boundary == CallBoundary.ServiceBus && c.Target == CommunicationPostSendJobHandler.JobTypeName,
            "an interactive email's archive, enrichment and participant index run in the CommunicationPostSend job").Subject;
        profile.Calls.Should().Contain(c => c.Seq < queued.Seq && c.IsWrite && c.Target == "sprk_communicationthread",
            "the route creates the message's thread in the request, before it queues the rest:" + Environment.NewLine + profile.WriteTranscript());
        RouteCallBudgets.AssertWithinBaseline("communication-send", profile);
    }

    /// <summary>The send host's Dataverse, Graph and Service Bus boundaries, each replaced by a counting wrapper of the double the host already uses.</summary>
    private void CountSendBoundaries(IServiceCollection services, RouteCallProfile profile)
    {
        // The app-only Dataverse service the host registered, read from its registration in place (RegisteredDefault): the fixture's
        // own host is never built, so the class starts one BFF host, not two.
        var dataverseService = RegisteredDefault.Of<IDataverseService>(services);

        var entities = profile.Wrap(_host.Entities.Object, "app-only entities (IGenericEntityService)");
        services.RemoveAll<IGenericEntityService>();
        services.AddSingleton(entities);
        // The core-ancestor derivation of a row this request created reads through the same service, so it is counted too (#4948).
        services.RemoveAll<CoreAncestorResolver>();
        services.AddSingleton(_host.CoreAncestors(entities));
        services.RemoveAll<IDataverseService>();
        services.AddSingleton(sp => profile.Wrap(dataverseService(sp), "app-only Dataverse (IDataverseService)"));
        services.RemoveAll<IDocumentDataverseService>();
        services.AddSingleton(profile.Wrap(_host.Documents.Object, "documents (IDocumentDataverseService)"));
        services.RemoveAll<ICommunicationDataverseService>();
        services.AddSingleton(profile.Wrap(_host.CommunicationData.Object, "communications (ICommunicationDataverseService)"));
        services.RemoveAll<IFieldMappingDataverseService>();
        services.AddSingleton(profile.Wrap(_host.FieldMapping.Object, "record writes (IFieldMappingDataverseService)"));
        services.RemoveAll<IDataverseUserClient>();
        services.AddSingleton(profile.Wrap(_host.UserClient.Object, "caller (IDataverseUserClient)"));
        services.RemoveAll<IImpersonatedCommunicationQuery>();
        services.AddSingleton(profile.Wrap<IImpersonatedCommunicationQuery>(_host.Query, "caller reads (IImpersonatedCommunicationQuery)"));
        services.RemoveAll<IAccessDataSource>();
        services.AddSingleton(profile.Wrap<IAccessDataSource>(_host.Access, "document access (IAccessDataSource)"));
        services.RemoveAll<ICallerSystemUserResolver>();
        services.AddScoped(_ => profile.Wrap(_host.Callers.Object, "caller systemuser (ICallerSystemUserResolver)"));
        services.RemoveAll<CallerRecordAccessProbe>();
        services.AddSingleton<CallerRecordAccessProbe>(new CountingProbe(profile, _host.Probe));

        // The send itself is Graph's sendMail; the channel senders are the host's recording doubles.
        services.RemoveAll<ICommunicationChannelSender>();
        services.AddSingleton(profile.Wrap<ICommunicationChannelSender>(_host.EmailSender, "email channel (Graph sendMail)", CallBoundary.Graph));
        services.AddSingleton(profile.Wrap<ICommunicationChannelSender>(_host.MessageSender, "message channel (Graph)", CallBoundary.Graph));

        services.RemoveAll<JobSubmissionService>();
        services.AddSingleton(profile.JobQueue().Object);
    }

    // ── The ratchet's own controls ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The baseline names every budgeted route, with all five numbers: a route with no entry would be a free pass.</summary>
    [Theory]
    [InlineData("matter-create")]
    [InlineData("document-create")]
    [InlineData("document-attach")]
    [InlineData("communication-send")]
    public void Baseline_NamesTheRoute_WithItsNumbers(string route)
    {
        var budget = RouteCallBudgets.Baseline(route);

        budget.Dataverse.Should().BeGreaterThan(0, "every budgeted route reaches Dataverse");
        budget.MetadataReads.Should().BeGreaterThanOrEqualTo(budget.DuplicateMetadataReads);
    }

    /// <summary>Must-not-fire: a request at its baseline, or below it, passes.</summary>
    [Fact]
    public async Task ARequestAtOrBelowItsBaseline_ReportsNoViolation()
    {
        var profile = new RouteCallProfile();
        await Call(profile, CallBoundary.Dataverse, "sprk_matter");
        await Call(profile, CallBoundary.Graph, "drive");
        await Call(profile, CallBoundary.ServiceBus, "RagIndexing");
        await Call(profile, CallBoundary.Dataverse, MetadataPath("account"));
        var budget = new RouteBudget(Dataverse: 2, Graph: 1, ServiceBus: 1, MetadataReads: 1, DuplicateMetadataReads: 0);

        RouteCallBudgets.Violations("route", RouteCallBudgets.Observed(profile), budget).Should().BeEmpty("the request is exactly at the baseline");
        RouteCallBudgets.Violations("route", RouteCallBudgets.Observed(profile), budget with { Dataverse = 9, Graph = 9, ServiceBus = 9, MetadataReads = 9 })
            .Should().BeEmpty("a route that makes fewer calls than its baseline passes: lowering is allowed");
    }

    /// <summary>Must-fire: one extra call at any boundary fails against a baseline recorded without it.</summary>
    [Theory]
    [InlineData("Dataverse")]
    [InlineData("Graph")]
    [InlineData("ServiceBus")]
    public async Task OneCallAboveTheBaseline_ReportsAViolation(string boundary)
    {
        var extraAt = Enum.Parse<CallBoundary>(boundary);
        var profile = new RouteCallProfile();
        await Call(profile, CallBoundary.Dataverse, "sprk_matter");
        await Call(profile, CallBoundary.Graph, "drive");
        await Call(profile, CallBoundary.ServiceBus, "RagIndexing");
        var baseline = RouteCallBudgets.Observed(profile);

        await Call(profile, extraAt, "one more");

        var violations = RouteCallBudgets.Violations("route", RouteCallBudgets.Observed(profile), baseline);
        violations.Should().ContainSingle().Which.Should().Contain("the baseline allows");
    }

    /// <summary>Must-fire: one extra metadata read of a table already read fails, as a total and as a duplicate.</summary>
    [Fact]
    public async Task OneExtraMetadataRead_OfATableAlreadyRead_ReportsAViolation()
    {
        var profile = new RouteCallProfile();
        await Call(profile, CallBoundary.Dataverse, MetadataPath("account"));
        await Call(profile, CallBoundary.Dataverse, MetadataPath("contact"));
        var baseline = RouteCallBudgets.Observed(profile);
        baseline.DuplicateMetadataReads.Should().Be(0);

        await Call(profile, CallBoundary.Dataverse, MetadataPath("account")); // the extra read

        var violations = RouteCallBudgets.Violations("route", RouteCallBudgets.Observed(profile), baseline);
        violations.Should().Contain(v => v.Contains("duplicate table-metadata reads", StringComparison.Ordinal));
        violations.Should().Contain(v => v.Contains("table-metadata reads", StringComparison.Ordinal));
        profile.DuplicateMetadataReads.Should().ContainSingle().Which.Key.Should().Be(MetadataPath("account"));
    }

    private static string MetadataPath(string table) => $"EntityDefinitions(LogicalName='{table}')?$select=LogicalName";

    private static Task Call(RouteCallProfile profile, CallBoundary boundary, string target) =>
        profile.RecordCallAsync(boundary, "control", "Call", target, target);

    // ── Hosts and doubles ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The caller-access probe's questions, counted at its four virtual seams and answered by the host's own <see cref="RecordingProbe"/>.
    /// One call is one question that reaches Dataverse (a batch of records is one round trip).
    /// </summary>
    private sealed class CountingProbe(RouteCallProfile profile, RecordingProbe inner)
        : CallerRecordAccessProbe(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        private const string Seam = "caller access probe (CallerRecordAccessProbe)";

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            _ = profile.RecordCallAsync(CallBoundary.Dataverse, Seam, nameof(GetCallerRightsAsync), entitySet, $"{entitySet}(id)");
            return inner.GetCallerRightsAsync(callerBearerToken, entitySet, recordId, ct);
        }

        public override Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            _ = profile.RecordCallAsync(
                CallBoundary.Dataverse, Seam, nameof(GetCallerRightsForAuthorizationGateOrUnknownAsync), entitySet, $"{entitySet}(id)");
            return inner.GetCallerRightsForAuthorizationGateOrUnknownAsync(callerBearerToken, entitySet, recordId, ct);
        }

        public override Task<IReadOnlyList<AccessRights>> GetCallerRightsForRecordsAsync(
            string? callerBearerToken, IReadOnlyList<(string EntitySet, Guid RecordId)> targets, CancellationToken ct = default)
        {
            _ = profile.RecordCallAsync(CallBoundary.Dataverse, Seam, nameof(GetCallerRightsForRecordsAsync), "records", "records");
            return inner.GetCallerRightsForRecordsAsync(callerBearerToken, targets, ct);
        }

        public override Task<bool> CallerHoldsPrivilegeAsync(string? callerBearerToken, string privilegeName, CancellationToken ct = default)
        {
            _ = profile.RecordCallAsync(CallBoundary.Dataverse, Seam, nameof(CallerHoldsPrivilegeAsync), privilegeName, privilegeName);
            return inner.CallerHoldsPrivilegeAsync(callerBearerToken, privilegeName, ct);
        }
    }

    /// <summary>
    /// The attach route on a host over the REAL documents mapper (the host of <c>DocumentFileAttachContractTests</c>), with the caller holding
    /// Read and Write on the document, and the document-pointer world's Dataverse and SharePoint Embedded reads counted.
    /// </summary>
    private sealed class AttachHost : IAsyncDisposable
    {
        private readonly RouteCallProfile _profile;
        private WebApplication? _app;
        private HttpClient? _client;
        private int _speCallsCounted;

        private AttachHost(RouteCallProfile profile)
        {
            _profile = profile;
            World = Relocation.Environment(
                entitySeam: e => profile.Wrap(e, "document pointer world (IGenericEntityService)"),
                itemReaderSeam: r => profile.Wrap(r, "SPE item reader (ISpeFileOperations)", CallBoundary.Graph));
            World.Rows[("sprk_document", Relocation.DocumentId)] = Relocation.Doc();
            Rig = new Relocation.Rig(World);
        }

        public TestRecordContainerResolver.DocumentPointerWorld World { get; }

        public Relocation.Rig Rig { get; }

        public static async Task<AttachHost> StartAsync(RouteCallProfile profile)
        {
            var host = new AttachHost(profile);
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
                    o.DefaultAuthenticateScheme = AttachTestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = AttachTestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, AttachTestAuthHandler>(AttachTestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddRateLimiter(opt =>
                opt.AddPolicy("dataverse-query", _ => RateLimitPartition.GetNoLimiter("dataverse-query-test")));

            // The REAL authorization stack over the caller's rights on the document; the rights read is the Dataverse call it makes.
            var access = new Mock<IAccessDataSource>(MockBehavior.Strict);
            access.Setup(a => a.GetUserAccessAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string userId, string resourceId, string? _, CancellationToken _) =>
                    new AccessSnapshot { UserId = userId, ResourceId = resourceId, AccessRights = AccessRights.Read | AccessRights.Write });
            builder.Services.AddSingleton(_profile.Wrap(access.Object, "caller rights on the document (IAccessDataSource)"));
            builder.Services.AddScoped<IAuthorizationRule, OperationAccessRule>();
            builder.Services.AddScoped<AuthorizationService>();
            Sprk.Bff.Api.Tests.TestInfrastructure.AllVisibleDocumentNarrowing.UseAllVisibleDocumentNarrowing(builder.Services);

            builder.Services.AddSingleton(Rig.Relocator);
            builder.Services.AddSingleton(Rig.Resolver);

            // Parameters of the mapped siblings: never reached by an attach request. A stray call throws.
            builder.Services.AddSingleton<SpeFileStore>(_ => throw new NotSupportedException("not reached by the attach route"));
            builder.Services.AddSingleton<DocumentTelemetry>(_ => throw new NotSupportedException("not reached by the attach route"));
            builder.Services.AddSingleton(Mock.Of<IDocumentDataverseService>(MockBehavior.Strict));
            builder.Services.AddSingleton(Mock.Of<IMembershipEventPublisher>(MockBehavior.Strict));
            builder.Services.AddSingleton(Mock.Of<IRecordOwnershipResolver>(MockBehavior.Strict));
            builder.Services.AddSingleton(Mock.Of<IGenericEntityService>(MockBehavior.Strict));

            // Task 030: a first attach queues the file's app-only index job — the REAL indexing facade over the REAL enqueuer, whose
            // job queue is counted at Service Bus. The marker store and the bell are reached only when the job cannot be queued.
            var enqueuer = new Sprk.Bff.Api.Services.Ai.PostUploadIndexingEnqueuer(
                Mock.Of<Sprk.Bff.Api.Services.Ai.IFileIndexingService>(MockBehavior.Strict), _profile.JobQueue().Object,
                Mock.Of<IDocumentDataverseService>(MockBehavior.Strict), TestDocumentIndexParentResolver.Over(),
                Mock.Of<Sprk.Bff.Api.Services.Ai.ISearchIndexNameResolver>(MockBehavior.Strict),
                Microsoft.Extensions.Options.Options.Create(new Sprk.Bff.Api.Configuration.PostUploadIndexingOptions()),
                NullLogger<Sprk.Bff.Api.Services.Ai.PostUploadIndexingEnqueuer>.Instance);
            builder.Services.AddSingleton<Sprk.Bff.Api.Services.Ai.PublicContracts.IRelocatedFileIndexing>(
                new Sprk.Bff.Api.Services.Ai.PublicContracts.RelocatedFileIndexing(
                    enqueuer, Mock.Of<Sprk.Bff.Api.Services.Ai.IRagService>(MockBehavior.Strict),
                    new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["AzureAd:TenantId"] = "03000000-0000-4000-8000-0000000000a1", // the caller principal here carries no tenant claim
                    }).Build(), NullLogger<Sprk.Bff.Api.Services.Ai.PublicContracts.RelocatedFileIndexing>.Instance));
            builder.Services.AddSingleton(Mock.Of<IIdempotencyService>(MockBehavior.Strict));
            builder.Services.AddSingleton<Sprk.Bff.Api.Services.NotificationService>();

            builder.WebHost.UseTestServer();
            _app = builder.Build();
            _app.UseRouting();
            _app.UseAuthentication();
            _app.UseAuthorization();
            _app.UseRateLimiter();
            _app.MapDataverseDocumentsEndpoints();

            await _app.StartAsync();
            _client = _app.GetTestClient();
        }

        public Task<HttpResponseMessage> PostAsync(string url, object body)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
            request.Headers.Add(AttachTestAuthHandler.CallerHeader, "present");
            return _client!.SendAsync(request);
        }

        /// <summary>
        /// The relocator's SharePoint Embedded facade is a class (<see cref="SpeFileStore"/>), not an interface a counting proxy can wrap:
        /// each call the route made on it is counted at Graph from the facade double's own record of its calls.
        /// </summary>
        public void CountSharePointFacadeCalls()
        {
            foreach (var invocation in Rig.Spe.Invocations.Skip(_speCallsCounted))
                _ = _profile.RecordCallAsync(CallBoundary.Graph, "SPE facade (SpeFileStore)", invocation.Method.Name, invocation.Method.Name, invocation.Method.Name);
            _speCallsCounted = Rig.Spe.Invocations.Count;
        }

        public async ValueTask DisposeAsync()
        {
            _client?.Dispose();
            if (_app is not null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
        }
    }
}
