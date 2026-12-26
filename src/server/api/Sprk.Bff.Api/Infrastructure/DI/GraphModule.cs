using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Graph;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI registration module for Graph API resilience, client factory, and Dataverse service (ADR-010).
/// </summary>
public static class GraphModule
{
    /// <summary>
    /// App settings naming this stamp's own SharePoint Embedded containers. Written by provisioning (H4b, from
    /// H8's container — task 227c) or an operator; never by the customer. The ownership guard treats them as
    /// owned without reading a marker (task 227d). Only <c>SharePointEmbedded:OwnedContainerIds</c> is a list
    /// (separated by <c>,</c> or <c>;</c>); the others are single ids, taken verbatim.
    /// </summary>
    /// <remarks>
    /// <para><c>SharePointEmbedded:OwnedContainerIds</c> is for environments whose containers predate the ownership
    /// marker (dev, demo): an operator lists them there. Provisioned stamps never need it — the BFF marks every
    /// container it creates, and H4b writes the default and archive keys.</para>
    /// <para>eBilling names no container here. <c>Finance:EbillingOutputContainerId</c> (ebilling-r1 task 092) and
    /// <c>Finance:ProcedureLibraryContainerId</c> (task 124, EB-D-163) were retired: export files and Procedure sources are
    /// Stored Files in the Finance file store, not SPE documents, so no eBilling writer is an app-only SPE writer. A value left
    /// under either key is not read and admits nothing.</para>
    /// </remarks>
    public static readonly IReadOnlyList<string> StampContainerSettingKeys = new[]
    {
        "EmailProcessing:DefaultContainerId",
        "Communication:ArchiveContainerId",
        OwnedContainerIdsKey,
    };

    private const string OwnedContainerIdsKey = "SharePointEmbedded:OwnedContainerIds";

    /// <summary>The stamp's configured container ids (see <see cref="StampContainerSettingKeys"/>).</summary>
    internal static IEnumerable<string> StampContainerIds(IConfiguration configuration)
        => StampContainerSettingKeys.SelectMany(key => key == OwnedContainerIdsKey
                ? (configuration[key] ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : new[] { configuration[key]?.Trim() ?? string.Empty })
            .Where(id => id.Length > 0);

    /// <summary>
    /// Adds Graph API resilience handler, named HttpClient, GraphServiceClient factory,
    /// and Dataverse service.
    /// </summary>
    public static IServiceCollection AddGraphModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Graph API Resilience Configuration
        services
            .AddOptions<GraphResilienceOptions>()
            .Bind(configuration.GetSection(GraphResilienceOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // GraphHttpMessageHandler for centralized resilience (retry, circuit breaker, timeout)
        services.AddTransient<Sprk.Bff.Api.Infrastructure.Http.GraphHttpMessageHandler>();

        // Named HttpClient for Graph API with resilience handler
        services.AddHttpClient("GraphApiClient")
            .AddHttpMessageHandler<Sprk.Bff.Api.Infrastructure.Http.GraphHttpMessageHandler>()
            .ConfigureHttpClient(client =>
            {
                client.BaseAddress = new Uri("https://graph.microsoft.com/v1.0/");
                client.DefaultRequestHeaders.Add("Accept", "application/json");
            });

        // Named HttpClient for Graph upload sessions (pre-authorized URLs, no auth headers needed)
        services.AddHttpClient("GraphUploadSession");

        // Singleton GraphServiceClient factory (uses IHttpClientFactory with resilience handler)
        services.AddSingleton<IGraphClientFactory, GraphClientFactory>();

        // The only source of app-only Graph clients for SharePoint Embedded work: refuses containers this
        // stamp does not own before Graph is called (owner D28/D29, task 227d). Singleton: stateless apart
        // from the shared GraphMetadataCache. The stamp's configured containers are read HERE, not in the
        // guard, so the Graph plumbing layer originates no container id.
        services.AddSingleton(sp => new SpeContainerOwnershipGuard(
            sp.GetRequiredService<IGraphClientFactory>(),
            StampContainerIds(configuration),
            sp.GetRequiredService<CustomerIdentity>(),
            sp.GetRequiredService<ILogger<SpeContainerOwnershipGuard>>(),
            sp.GetService<GraphMetadataCache>()));

        // Dataverse service - Singleton for ServiceClient connection reuse
        services.AddSingleton<IDataverseService>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var logger = sp.GetRequiredService<ILogger<DataverseServiceClientImpl>>();
            // auth-v4 task 022: supplies the credential for the managed-identity-disabled branch.
            // GetService (not GetRequiredService) — the provider is optional by contract, and that
            // branch is the only consumer.
            //
            // ADR-028 A4: the managed-identity-ENABLED branch now gets the SAME shared credential
            // singleton every other outbound consumer injects (registered in Program.cs from
            // ManagedIdentityCredentialFactory). It used to build its own inline inside
            // DataverseServiceClientImpl, which had silently drifted from the factory on UAMI-key
            // precedence, blank-key handling and tenant pinning — see that class's
            // BuildFallbackManagedIdentityCredential remarks for what each drift would have cost.
            // Spaarke.Dataverse is the base layer and cannot reference the factory (FR-14), so the
            // credential is passed IN.
            //
            // Resolved from DI rather than by calling the factory again, for three reasons: it is what
            // the Program.cs registration comment tells every consumer to do; it shares ONE credential
            // (and therefore one token cache) instead of minting a second identical-but-separate one;
            // and it puts this path behind the test host's TokenCredential stub, which previously could
            // not reach it (see the note in Spe.Integration.Tests/IntegrationTestFixture.cs).
            //
            // GetService, not GetRequiredService: the impl has its own fallback, and a host that never
            // registered one should degrade the same way a direct construction does.
            return new DataverseServiceClientImpl(
                config,
                logger,
                sp.GetService<IConfidentialClientProvider>(),
                sp.GetService<Azure.Core.TokenCredential>());
        });

        // DataverseWebApiService - uses REST/HttpClient (no WCF). Handles event operations
        // which require full OData query support not available in DataverseServiceClientImpl stub.
        services.AddHttpClient("DataverseWebApi");
        services.AddSingleton<DataverseWebApiService>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = factory.CreateClient("DataverseWebApi");
            var config = sp.GetRequiredService<IConfiguration>();
            var logger = sp.GetRequiredService<ILogger<DataverseWebApiService>>();
            // unified-access-control-r2 task 132 (round 55): the client notifies this observer after every POA share
            // write — the access-cache invalidator, registered unconditionally by MembershipModule. Required: a missing
            // registration fails resolution loudly rather than leaving share writes that evict nothing.
            var shareWriteObserver = sp.GetRequiredService<IRecordShareWriteObserver>();
            // auth-v4 task 022 — as above, for the managed-identity-disabled branch.
            return new DataverseWebApiService(
                httpClient, config, logger, shareWriteObserver, sp.GetService<IConfidentialClientProvider>());
        });

        // Narrow interface forwarding registrations (ADR-010: forwarding delegates don't count as new types).
        // IDataverseService is a composite interface inheriting all 9 narrow interfaces.
        // These forwarding registrations allow consumers to inject only the narrowest applicable interface.
        services.AddSingleton<IDocumentDataverseService>(sp => sp.GetRequiredService<IDataverseService>());
        services.AddSingleton<IAnalysisDataverseService>(sp => sp.GetRequiredService<IDataverseService>());
        services.AddSingleton<IGenericEntityService>(sp => sp.GetRequiredService<IDataverseService>());
        services.AddSingleton<IProcessingJobService>(sp => sp.GetRequiredService<IDataverseService>());
        // Events use DataverseWebApiService (real implementation) instead of DataverseServiceClientImpl (stub).
        services.AddSingleton<IEventDataverseService>(sp => sp.GetRequiredService<DataverseWebApiService>());
        // Fix: IFieldMappingDataverseService routes to DataverseWebApiService (real impl)
        // because QueryChildRecordIdsAsync is implemented there, not in DataverseServiceClientImpl (stub).
        // Mirrors line 73's IEventDataverseService pattern. Asymmetric-registration anti-pattern fix
        // (CLAUDE.md §10 F.1). Bug came in via daily-update-service-r4 master merge.
        services.AddSingleton<IFieldMappingDataverseService>(sp => sp.GetRequiredService<DataverseWebApiService>());
        services.AddSingleton<IKpiDataverseService>(sp => sp.GetRequiredService<IDataverseService>());
        services.AddSingleton<ICommunicationDataverseService>(sp => sp.GetRequiredService<IDataverseService>());
        services.AddSingleton<IDataverseHealthService>(sp => sp.GetRequiredService<IDataverseService>());

        // FR-19 (data onboarding task 016): the one "is this row suppressed?" answer for every reactive consumer. Singleton: it
        // caches batch statuses (Released for the process lifetime, others for 60 s) and reads them through IGenericEntityService.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<MigrationGuard>();

        // The same column probe the guard uses, for a read of a table the guard does not know (its columns are the landing tables' only):
        // the record family's batch edges and a stored file's batch parent. Singleton: it remembers the answers. The entity service is
        // resolved inside the question, so a client that cannot be built is a probe that faults ("present"), not a reader that cannot be built.
        services.AddSingleton(sp => new LandingColumnProbe(
            async (table, column, ct) =>
                (await sp.GetRequiredService<IGenericEntityService>().GetColumnMetadataAsync(table, ct).ConfigureAwait(false)).ContainsKey(column),
            sp.GetRequiredService<ILogger<LandingColumnProbe>>(),
            sp.GetRequiredService<TimeProvider>()));

        return services;
    }
}
