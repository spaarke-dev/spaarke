using Azure.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Registration;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI registration for external access (Secure Project Workspace) services.
/// Registers participation data and project data services used by the external SPA.
///
/// ADR-010: Concrete type registrations — no unnecessary interfaces.
/// ADR-009: ExternalParticipationService uses Redis via ITenantCache (60s TTL).
/// </summary>
public static class ExternalAccessModule
{
    /// <summary>
    /// Static allow-list of the outside-counsel widget <c>sprk_gridconfiguration</c> record ids
    /// authored by task 016 (2026-08-06). See the "grid-configuration" module registration below.
    /// </summary>
    /// <summary>
    /// Shared empty-set singleton for always-fail-closed predicates (e.g. the "matters" module,
    /// D-016-1) — avoids allocating a new empty <see cref="HashSet{T}"/> on every predicate call
    /// (code-review Step 4 perf nit).
    /// </summary>
    private static readonly IReadOnlySet<Guid> EmptyRecordIds = new HashSet<Guid>();

    /// <summary>
    /// The registered views of a module whose grid has an INLINE source (or, for grid-configuration, no grid): none.
    /// Every outside-counsel grid is inline (read live 2026-10-02, task 157 F1), so the external savedquery routes
    /// return 404 for every view of these modules.
    /// </summary>
    private static readonly IReadOnlySet<Guid> NoSavedQueries = new HashSet<Guid>();

    /// <summary>
    /// The related twin of each core-root link on <c>sprk_document</c> (project, matter, work assignment), from the one
    /// canonical declaration (<see cref="DocumentLinkFields"/>), as the documents module's extra multi-root lookups.
    /// </summary>
    /// <remarks>spaarke-ip-module-r1 task 030, uac-r2 C1: <c>sprk_relatedipfamily</c> and <c>sprk_relatedipright</c> are no
    /// grant roots, so they map to nothing here on purpose. They reach the rule as live parents instead
    /// (<see cref="ExternalMultiRootRule.LiveParentLookupsOf"/> keeps the family, a non-grant root, and the right, a non-root), and
    /// a parent under a family is held undetermined, so the document is withheld (fail closed).</remarks>
    private static RootLookup[] DocumentRelatedRootTwins() => DocumentLinkFields.All
        .Where(f => f.LogicalName.StartsWith("sprk_related", StringComparison.Ordinal))
        .Select(f => f.TargetEntityLogicalName switch
        {
            "sprk_project" => (RootLookup?)new RootLookup(f.LogicalName, ExternalGrantRootType.Project),
            "sprk_matter" => new RootLookup(f.LogicalName, ExternalGrantRootType.Matter),
            "sprk_workassignment" => new RootLookup(f.LogicalName, ExternalGrantRootType.WorkAssignment),
            _ => null,
        })
        .OfType<RootLookup>()
        .ToArray();

    private static readonly IReadOnlySet<Guid> OutsideCounselGridConfigurationIds = new HashSet<Guid>
    {
        Guid.Parse("61711823-1092-f111-b8dc-7ced8ddc4a05"), // Projects
        Guid.Parse("3af4102c-1092-f111-b8dc-7ced8ddc4a05"), // Documents
        Guid.Parse("3ff4102c-1092-f111-b8dc-7ced8ddc4a05"), // Invoices
        Guid.Parse("42f4102c-1092-f111-b8dc-7ced8ddc4a05"), // Work Assignments
        Guid.Parse("583a2a33-1092-f111-b8dc-7ced8ddc4a05"), // Matters
        Guid.Parse("403e5d37-cb94-f111-b8db-00224835447a"), // Service Requests (workforce; CIAM only when the partner switch is on - task 028 / r3 task 011)
        // spaarke-SPA-external-access-platform-r4 task 023b (owner 2026-11-22): the record template's Documents list, a NEW grid
        // configuration row (not 3af4102c, which also backs the workspace widget). Defined in
        // config/external-record-documents.gridconfiguration.json, created by scripts/Apply-ExternalRecordDocumentsGridConfiguration.ps1.
        // Its rows come from the record route, not this module's fetch, so no scope, column or route change goes with it.
        Guid.Parse("286be8b4-f96f-4d5a-b1d5-82fd83ca9693"), // External record documents
        // spaarke-SPA-external-access-platform-r4 D-25 (#2960): the record template's Invoices list (Project and Matter), a NEW grid
        // configuration row (not 3ff4102c, which also backs the workspace Invoices widget). Defined in
        // config/external-record-invoices.gridconfiguration.json, created by scripts/Apply-ExternalRecordInvoicesGridConfiguration.ps1.
        // Its rows come from the same module read the list always used (POST /fetch on sprk_invoice, filtered by the record's
        // lookup), not from this configuration's FetchXML, so no scope, column or route change goes with it.
        Guid.Parse("5697ed77-9be7-431d-b786-ee03d2040e7d"), // External record invoices
        // spaarke-SPA-external-access-platform-r4 D-25 (#2960): the record template's Events list (Project, Matter, Work Assignment),
        // a NEW grid configuration row. Defined in config/external-record-events.gridconfiguration.json, created by
        // scripts/Apply-ExternalRecordEventsGridConfiguration.ps1. Its rows come from the events route (ExternalEventDto) and its
        // column metadata from the SPA, not from this module system, so no scope, column or route change goes with it.
        Guid.Parse("2783b41c-d54c-43e2-82f4-52d2d18ca5fa"), // External record events
        // spaarke-SPA-external-access-platform-r4 D-25 (#2960): the Invoice record's Files list, a NEW grid configuration row.
        // Defined in config/external-invoice-files.gridconfiguration.json, created by
        // scripts/Apply-ExternalInvoiceFilesGridConfiguration.ps1. Its rows come from the invoice files route
        // (ExternalInvoiceFileItem) and its column metadata from the SPA, so no scope, column or route change goes with it.
        Guid.Parse("885658af-2ab9-4bd2-be7b-df002ca214b8"), // External invoice files
    };

    /// <summary>
    /// Adds external access services: participation data loading and project data queries.
    /// </summary>
    public static IServiceCollection AddExternalAccess(this IServiceCollection services)
    {
        // Clock for grant expiry (spec FR-33, task 097): /grant and /invite-and-grant reject a past expiry and
        // default an absent one from "today". TryAdd, matching the idempotent convention in DocumentsModule /
        // MembershipModule / CommunicationModule — whichever module loads first wins, the rest no-op.
        // Registered HERE so the grant routes do not depend on an unrelated module having been added.
        services.TryAddSingleton(TimeProvider.System);

        // #2845 F1: the ONE process-wide gate on the access evaluator's concurrent app-only Dataverse reads (Dataverse limits
        // concurrent requests per identity; a 429 reads as "unknown" and fails a record closed). Shared by the two reader
        // clients below (through DataverseThrottlingHandler, which also retries a throttled read briefly) and the filing
        // walk's reads (through the request memo). Sized by the optional Dataverse:MaxConcurrentRequests (default 24).
        services.TryAddSingleton(sp => DataverseConcurrencyGate.FromConfiguration(sp.GetService<IConfiguration>()));
        services.TryAddTransient<DataverseThrottlingHandler>();

        // Participation service — queries sprk_externalrecordaccess with Redis caching (60s TTL): the
        // grant-DATA reader. (Contact resolution moved to ContactIdentityBinder below — task 141.)
        services.AddHttpClient<ExternalParticipationService>((sp, client) =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var dataverseUrl = config["Dataverse:ServiceUrl"];
            if (!string.IsNullOrEmpty(dataverseUrl))
            {
                client.BaseAddress = new Uri($"{dataverseUrl.TrimEnd('/')}/api/data/v9.2/");
                client.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
                client.DefaultRequestHeaders.Add("OData-Version", "4.0");
            }
            client.Timeout = TimeSpan.FromSeconds(15);
        }).AddHttpMessageHandler<DataverseThrottlingHandler>(); // #2845 F1: the process-wide read gate + throttle retry

        // Data service — queries project data (projects, documents, events, contacts, organizations)
        // for external SPA users using managed identity app-only access.
        services.AddHttpClient<ExternalDataService>((sp, client) =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var dataverseUrl = config["Dataverse:ServiceUrl"];
            if (!string.IsNullOrEmpty(dataverseUrl))
            {
                client.BaseAddress = new Uri($"{dataverseUrl.TrimEnd('/')}/api/data/v9.2/");
                client.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
                client.DefaultRequestHeaders.Add("OData-Version", "4.0");
            }
            client.Timeout = TimeSpan.FromSeconds(15);
        }).AddHttpMessageHandler<DataverseThrottlingHandler>(); // #2845 F1 (round 2 follow-up, r4 014b): the same process-wide gate;
                                                                // a throttled GET is retried, a write is sent once and its 429/503 returned

        // unified-access-control-r2 task 188 (main-session decision 2026-10-20): the assistant's dataverse.* tools decide a
        // document with THE external document narrowing APP-ONLY, through the reader above, so a link field security masks
        // for the user never reads as "no link". A delegate, so the tools reach nothing else of the app-only reader (the
        // narrow-by-construction shape of owner rounds 7/8). Registered here, unconditionally with the reader it binds
        // (AddExternalAccess is unconditional in Program.cs); the tool handlers (AddToolFramework's assembly scan) resolve it.
        // The reader is resolved on the first call, so a tool call that never narrows (an internal caller) builds no client.
        services.AddScoped<AppOnlyDocumentNarrowing>(sp =>
            (documentIds, ct) => sp.GetRequiredService<ExternalDataService>().ReadAndNarrowDocumentsAsync(documentIds, ct));

        // unified-access-control-r2 task 188 round 3 slice B: the same app-only narrowing for the internal plane's document
        // routes (document filter, bulk download, container lists), logged as plane=internal-routes. Resolved lazily, as above.
        services.AddScoped<InternalRouteDocumentNarrowing>(sp =>
            (documentIds, ct) => sp.GetRequiredService<ExternalDataService>()
                .ReadAndNarrowDocumentsAsync(documentIds, ct, ExternalDataService.InternalRoutesPlane));

        // ebilling-r1 task 098 (procedure-and-file-model 9.1, (a′)): THE invoice predicate, read app-only through the reader
        // above with the effective root flags. ExternalInvoiceHiding is the external plane's caller-aware seam (an internal
        // systemuser hides nothing; a fault hides every asked invoice); AppOnlyInvoiceFamilyHiding is the assistant tools'
        // hide-only seam for invoice-family rows (the tool has decided the caller is external; a fault throws). Both resolve
        // their readers lazily, on the first call.
        // Task 130-0 (design.md:414): with the caller's firms, read once per call through the one definition the submission routes
        // and /me use (ExternalInvoiceSubmissionAuthorizationFilter.ReadCallerFirmsAsync), so a partner sees only its own firms' invoices.
        services.AddScoped<ExternalInvoiceHiding>(sp =>
            (caller, invoiceIds, ct) => sp.GetRequiredService<ExternalDataService>().HideInvoicesForAsync(
                caller, invoiceIds, sp.GetRequiredService<ExternalParticipationService>().GetEffectiveRootRecordFlagsAsync,
                async (principal, token) =>
                {
                    var (firms, unreadable) = await Sprk.Bff.Api.Api.ExternalAccess.ExternalInvoiceSubmissionAuthorizationFilter.ReadCallerFirmsAsync(
                        principal, sp.GetRequiredService<ExternalParticipationService>(),
                        sp.GetRequiredService<ILogger<ExternalDataService>>(), token).ConfigureAwait(false);
                    return CallerFirms.From(firms, unreadable);
                }, ct));
        // Review round 4b: the external submission routes' seam (list and single read): with an invoice, the predicate above;
        // without one, the submission's own source. Same caller rule and fault rule as ExternalInvoiceHiding.
        services.AddScoped<ExternalInvoiceSubmissionHiding>(sp =>
            (caller, submissions, ct) => sp.GetRequiredService<ExternalDataService>().HideSubmissionsForAsync(
                caller, submissions, sp.GetRequiredService<ExternalParticipationService>().GetEffectiveRootRecordFlagsAsync, ct));
        // Task 130-0b (design.md:414): with the firms of the tool call's systemuser, through the same contact-keyed core
        // (ExternalInvoiceSubmissionAuthorizationFilter.ReadSystemUserFirmsAsync), read at most once per tool call (InvoiceFamilyCaller).
        // Step 2: the same seam also decides rows of a child table with an invoice link (InvoiceLinks), by the invoices they link to.
        services.AddScoped<AppOnlyInvoiceFamilyHiding>(sp =>
            (caller, table, rowIds, ct) => sp.GetRequiredService<ExternalDataService>().HideInvoiceFamilyRowsAsync(
                caller, table, rowIds, sp.GetRequiredService<ExternalParticipationService>().GetEffectiveRootRecordFlagsAsync,
                async (systemUserId, token) =>
                {
                    var (firms, unreadable) = await Sprk.Bff.Api.Api.ExternalAccess.ExternalInvoiceSubmissionAuthorizationFilter.ReadSystemUserFirmsAsync(
                        systemUserId, sp.GetRequiredService<Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService>(),
                        sp.GetRequiredService<ExternalParticipationService>(),
                        sp.GetRequiredService<ILogger<ExternalDataService>>(), token).ConfigureAwait(false);
                    return CallerFirms.From(firms, unreadable);
                }, ct));

        // Per-customer external-access switches (external-access-platform-r3 task 011, spec FR-06 / FR-19, ADR-028
        // A8). PartnerServiceRequestsEnabled (default false) lets CIAM partners use the Service Requests module for
        // their own requests and adds legal-front-door to their default modules. Read by the entitlement resolver
        // below and by the "service-requests" descriptor. ValidateOnStart so an invalid value fails startup rather
        // than the first external module read: ANY non-boolean value, INCLUDING EMPTY (""), fails startup - remove
        // the setting to turn it off. The validator registered below (ExternalAccessOptionsValidator) never fails startup: it
        // only logs a warning when CustomerBusinessUnitId is unset; a bound bool has no other invalid value.
        services.AddOptions<ExternalAccessOptions>()
            .BindConfiguration(ExternalAccessOptions.SectionName)
            .ValidateOnStart();
        // ISS-005 (#1673 review K3): warns at startup, once, when CustomerBusinessUnitId is unset (never fails startup).
        services.AddSingleton<IValidateOptions<ExternalAccessOptions>, ExternalAccessOptionsValidator>();

        // Module entitlement resolver (task 072; defaults by principal kind, r3 task 011 / A8) — resolves the
        // Tier-1 module-code set the external-spa widget registry gates tabs on (/api/v1/external/me/entitlements):
        // workforce → legal-front-door + policy-library + sprk_approlemodulemap extras (App-Role → module); CIAM →
        // assigned-work (+ legal-front-door when ExternalAccess:PartnerServiceRequestsEnabled is on). Typed
        // HttpClient (app-only Dataverse read, broker-only NFR-02) with a 60s Redis map cache (ADR-009 —
        // caches the small GLOBAL config map as DATA, never an authorization decision). Concrete
        // registration (ADR-010) — single implementation, mirroring ExternalParticipationService.
        services.AddHttpClient<ModuleEntitlementResolver>((sp, client) =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var dataverseUrl = config["Dataverse:ServiceUrl"];
            if (!string.IsNullOrEmpty(dataverseUrl))
            {
                client.BaseAddress = new Uri($"{dataverseUrl.TrimEnd('/')}/api/data/v9.2/");
                client.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
                client.DefaultRequestHeaders.Add("OData-Version", "4.0");
            }
            client.Timeout = TimeSpan.FromSeconds(15);
        });

        // SPE container membership — manages Graph API permissions for external users.
        services.AddScoped<SpeContainerMembershipService>();

        // Caller-scoped record-rights probe (unified-access-control-r2 task 008, FR-07, finding A-6) —
        // the OBO evaluation behind DelegationRuleFilter's Write-on-target rule.
        //
        // UNCONDITIONAL, and it must stay that way: every route on /api/v1/external-access carries the
        // delegation filter, and those routes map unconditionally. A conditional registration here would
        // be the asymmetric-registration anti-pattern (CLAUDE.md §10 F.1 / ADR-032) with the worst
        // possible blast radius — the six mutation endpoints would throw at request time instead of
        // authorizing. Note this is fail-CLOSED rather than fail-open when misconfigured: the probe
        // denies (returns AccessRights.None) when OBO configuration is absent, it does not fall back to
        // app-only. A Null-Object peer is therefore neither needed nor desirable.
        //
        // Typed HttpClient (transient) matching the ExternalParticipationService / ModuleEntitlementResolver
        // precedent above; the MSAL confidential client is static-cached inside the type so the transient
        // lifetime does not discard MSAL's per-user OBO token cache. No BaseAddress is configured — the
        // probe issues absolute URLs so its two calls (WhoAmI, RetrievePrincipalAccess) are readable at
        // the call site.
        services.AddHttpClient<CallerRecordAccessProbe>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        });

        // ── Identity binding (unified-access-control-r2 task 141, defect C7) ──────────────────────────
        // Placement: in the BFF (bff-extensions.md §A) — it runs inside the authorization path of every
        // Teams/SPA request (B4, latency-coupled), over BFF-owned identity data, under the BFF identity.
        //
        // The customer-workforce-tenant list (owner decision I1 = (b)): EMPTY = DENY every email bind and
        // creation; never defaults to AzureAd:TenantId. Malformed entries fail startup (ADR-010 ValidateOnStart).
        services.AddOptions<WorkforceIdentityOptions>()
            .BindConfiguration(WorkforceIdentityOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<WorkforceIdentityOptions>, WorkforceIdentityOptionsValidator>();

        // The one binding store for THIS environment (Dataverse:ServiceUrl), app-only under the BFF's managed
        // identity. Named client from IHttpClientFactory (pooled; safe in a singleton). The interface is the
        // testing seam (ADR-010): HTTP doubles are banned (ADR-038 B1), so tests run the binder over an
        // in-memory store.
        services.AddHttpClient(DataverseContactIdentityStore.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.AddSingleton<IContactIdentityStore>(sp => DataverseContactIdentityStore.ForDefaultEnvironment(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<TokenCredential>(),
            sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<ILogger<DataverseContactIdentityStore>>()));

        // The one binding writer, shared by the workforce resolver, the CIAM strategy, the invite endpoints and
        // the reconciliation job. Concrete (ADR-010). Its factory builds a binder over ANOTHER environment for
        // RegistrationDataverseService (a new systemuser's link goes to the environment it was created in).
        // ISS-005 (#1673): this is the binder over THIS BFF's own environment, so its contacts are owned by the default
        // owner team of ExternalAccess:CustomerBusinessUnitId (or not created). The owner policy is a required constructor
        // argument, hence the explicit factory: the container cannot build a ContactCreateOwner on its own, and nothing but
        // ContactIdentityBinderFactory may choose "no owner" (ContactCreateOwnerPolicyGuardTests).
        services.AddSingleton(sp => new ContactIdentityBinder(
            sp.GetRequiredService<IContactIdentityStore>(),
            sp.GetRequiredService<IOptionsMonitor<WorkforceIdentityOptions>>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<ContactIdentityBinder>>(),
            ContactCreateOwner.FromCustomerBusinessUnit(
                sp.GetRequiredService<IOptionsMonitor<ExternalAccessOptions>>(),
                sp.GetRequiredService<IConfiguration>())));
        services.AddSingleton<ContactIdentityBinderFactory>();

        // Slice B2: the invite's organisation lookup (a work-account invite for a configured customer tenant, else a portal
        // account). Its named client calls one public, unauthenticated host: no auth handler, no default headers, no cookies,
        // no redirects followed, 5-second timeout. Singleton: its dependencies are singletons (IHttpClientFactory,
        // ITenantCache, the options monitor, configuration).
        services.AddHttpClient(InviteOrganizationResolver.HttpClientName, client =>
            {
                client.Timeout = InviteOrganizationResolver.DefaultLookupTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                Credentials = null,
                PreAuthenticate = false,
            });
        services.AddSingleton<InviteOrganizationResolver>();

        // Workforce-token → principal resolver (ADR-028 Amendment A2 · teams-app-r1 FR-04, task 020).
        // Composes the existing AAD-oid→systemuser conversion (MembershipEndpoints.ResolveSystemUserIdAsync)
        // with the oid BINDING (ContactIdentityBinder, task 141) into one principal (systemuser / contact-only
        // / deny). Singleton is safe: all deps (IIdentityNormalizationService, IDataverseService, ITenantCache,
        // ContactIdentityBinder) are singletons. The interface is the testing seam (ADR-010). No Graph SDK /
        // AI-internal types are injected (broker-only, NFR-02).
        services.AddSingleton<IWorkforcePrincipalResolver, WorkforcePrincipalResolver>();

        // ADR-028 A9 link proof (r3 task 048): validates the link route's body (guest) token with the DEFAULT scheme's own
        // TokenValidationParameters and signing metadata, read through IOptionsMonitor<JwtBearerOptions> and never changed.
        // Concrete (ADR-010); singleton (stateless; the options monitor and configuration are singletons).
        services.AddSingleton<SpaarkeGuestTokenValidator>();

        // Standing-grant flag reader (teams-app-r1 task 022 — the task-051 composition seam). Reads the
        // FLS-secured contact.sprk_standinggrant boolean app-only via the already-registered
        // IDataverseService; gates a contact principal's standing-grant runtime membership term.
        // Interface is the ADR-010 testing seam. Singleton is safe (IDataverseService is a singleton).
        services.AddSingleton<ISubjectStandingGrantReader, SubjectStandingGrantReader>();

        // Deny-list reader (unified-access-control-r2 task 038, FR-23) — the fail-closed reader
        // over sprk_noaccessentry (the ethical-wall / per-child-revocation VETO store; store +
        // reader only, task 039 wires the veto into AccessibleRecordSetService.ApplyVetoPipeline).
        // Typed HttpClient with its own app-only token management, matching the established
        // QUERY-shaped-reader style of this module (ExternalParticipationService,
        // ModuleEntitlementResolver) rather than SubjectStandingGrantReader's single
        // retrieve-by-id via the shared IDataverseService broker (no batched/filtered query
        // capability). Interface is the ADR-010 testing seam for task 039's future consumer; the
        // concrete type additionally exposes an internal-virtual query seam
        // (InternalsVisibleTo("Sprk.Bff.Api.Tests"), matching ExternalParticipationService's own
        // convention) for THIS task's unit tests to exercise the real chunking/matching/
        // fail-closed orchestration without mocking HttpMessageHandler (banned, testing.md B1).
        // Transient (AddHttpClient default) — safe to inject into the Scoped
        // AccessibleRecordSetService; no shared mutable state crosses requests.
        services.AddHttpClient<NoAccessListReader>((sp, client) =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var dataverseUrl = config["Dataverse:ServiceUrl"];
            if (!string.IsNullOrEmpty(dataverseUrl))
            {
                client.BaseAddress = new Uri($"{dataverseUrl.TrimEnd('/')}/api/data/v9.2/");
                client.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
                client.DefaultRequestHeaders.Add("OData-Version", "4.0");
            }
            client.Timeout = TimeSpan.FromSeconds(15);
        }).AddHttpMessageHandler<DataverseThrottlingHandler>(); // #2845 F1: the process-wide read gate + throttle retry
        services.AddTransient<INoAccessListReader>(sp => sp.GetRequiredService<NoAccessListReader>());

        // unified-access-control-r2 task 143 (owner Q4) — the No Access list for INTERNAL users on secure records.
        // Three components, all UNCONDITIONAL (ADR-032 — every dependency is unconditional, so no Null-Object):
        //   • SecureShareNoAccessGuard — the ONE write-time "is this systemuser walled off this secure record?" check,
        //     asked by /share-user and secure provisioning before any share write. Scoped: it composes the scoped
        //     typed-HttpClient readers above.
        //   • NoAccessEnforcementStore — the app-only Dataverse reads the enforcer needs that no reader answers (the
        //     entry, systemusers by oid, team membership, RetrievePrincipalAccess for ANOTHER principal). Its own
        //     typed HttpClient, the NoAccessListReader shape; the internal-virtual reads are the test seam.
        //   • NoAccessShareEnforcer — removes the direct shares an entry walls off (never a team or role share; never
        //     the last person; only where the entry's author holds Write). Used by the enforce route and the job.
        services.AddScoped<SecureShareNoAccessGuard>();

        // unified-access-control-r2 task 181 (owner round 89 item 3) — the in-app "you were given access" notification that
        // /grant and /share-user send after a write gives an internal user access. Task 100's channel (NotificationService),
        // the Web API client and the No Access guard, all unconditional (ADR-032: no Null-Object). Scoped for the guard.
        services.AddScoped<Sprk.Bff.Api.Api.ExternalAccess.GrantAccessNotifier>();

        // unified-access-control-r2 task 185 slice E (§12 I-5) — the ONE CIAM invite core, moved out of /invite: /invite and
        // /invite-and-grant call it, and /grant calls it to invite an unbound grantee automatically (owner round 98, option (c)).
        // Every dependency (Web API client, CIAM provisioner, registration email, binder, CustomerIdentity, TimeProvider) is
        // unconditional (ADR-032: no Null-Object). Scoped, beside the notifier the same grant flows use.
        services.AddScoped<Sprk.Bff.Api.Api.ExternalAccess.ExternalInviteService>();
        services.AddHttpClient<NoAccessEnforcementStore>((sp, client) =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.AddScoped<NoAccessShareEnforcer>();

        // unified-access-control-r2 task 114 (owner round 67 amendments 3 + 4(b)) — a Restricted record keeps no direct
        // share held by a user flagged sprk_isexternal = true. Called by the Assigned-To sync route (the record's save —
        // where it becomes Restricted) and by AssignedAccessReconciliationJob (the backstop for an out-of-band OOB share).
        // UNCONDITIONAL (ADR-032): every dependency (participations, the share seam, the Web API client, the tenant cache,
        // the secure-child synchronizer) is registered unconditionally.
        services.AddScoped<RestrictedExternalShareRemover>();

        // unified-access-control-r2 task 142 (owner round 2 item 5 + Q5; round 3 A1/A2/R3) — the Assigned-To auto-grants.
        //   • AssignedAccessStore — the provenance ledger (sprk_assignedaccess) and the reads no existing reader answers
        //     (a root's registry columns, the systemusers a contact represents, an organization's state, the job's scans),
        //     over the singleton DataverseWebApiClient. Its internal-virtual methods are the test seam.
        //   • AssignedAccessMaterializer — the ONE invariant owner, called inline by the BFF writers (L1), by the sync
        //     route (form post-save, client wizards, "Update Access") and by the job below (L4). Grants go through the
        //     grant core (CreateGrantAsync), shares through the POA share seam, the wall through task 143's guard.
        // Both UNCONDITIONAL (ADR-032): every dependency is registered unconditionally (Membership options, the identity
        // store, the guard, the share seam, the tenant cache), so no Null-Object is needed.
        services.AddScoped<AssignedAccessStore>();
        services.AddScoped<AssignedAccessMaterializer>();
        // Task 193 G2b (#2338): the ONE grant revoke, resolvable so every path that removes a share because the person must no
        // longer see the record (/unshare-user, the No Access enforcer, the Restricted remover, the secure-root inheritance,
        // the materializer) ends the grant PAIRED with that share through the same call (RevokePairedWithAsync).
        // §11 — Existing: ExternalGrantRevocationService, built by hand by each caller. Extension: this registers that class
        // as it is; no new type. Cost of doing nothing: each share-removal path would build its own copy from eight
        // dependencies, or leave the paired grant (workforce-app access) active with nothing to end it: the reconciliation job's
        // R5 deactivates one only with ExternalAccess:Reconciliation:WritesEnabled on (report-only by default), never retrying
        // file access.
        // Every dependency is registered unconditionally (ADR-032); the logger is the class's own (its constructor takes ILogger).
        services.AddScoped(sp => new Sprk.Bff.Api.Api.ExternalAccess.ExternalGrantRevocationService(
            sp.GetRequiredService<DataverseWebApiClient>(),
            sp.GetRequiredService<SpeContainerMembershipService>(),
            sp.GetRequiredService<ExternalParticipationService>(),
            sp.GetRequiredService<AssignedAccessMaterializer>(),
            sp.GetRequiredService<Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IContactIdentityStore>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger<Sprk.Bff.Api.Api.ExternalAccess.ExternalGrantRevocationService>()));
        // Task 193 (#2338): the ONE contact -> user rule (who a contact represents), over the identity store, the store above
        // and the participation service — all unconditional, so this is too (ADR-032). The personal To Do assignee's callers
        // and Manage Access's /grant resolve it; the materializer and the grant notifier build it from the same stores.
        services.AddScoped<ContactUserRepresentation>();
        // Task 193 (#2338) step 3: the share-or-grant decision for a contact grantee (/grant and /invite-and-grant) — the
        // resolver above plus the /share-user write core. Every dependency is registered unconditionally (ADR-032).
        services.AddScoped<Sprk.Bff.Api.Api.ExternalAccess.ContactInternalUserShare>();

        // Principal-agnostic caller resolution (teams-app-r1 task 025 · R2 FR-22 · Option A). The
        // reusable abstraction that lets the /api/v1/external collaboration endpoints serve BOTH the
        // CIAM external contact AND the workforce (Teams-host) user through ONE endpoint set. The two
        // strategies are registered as ICallerPrincipalStrategy; the resolver selects by token issuer.
        // A THIRD plane plugs in by adding one more ICallerPrincipalStrategy registration (R2 lifts
        // this into its module framework unchanged). Scoped: CiamContactPrincipalStrategy depends on
        // the scoped typed-HttpClient ExternalParticipationService; WorkforcePrincipalStrategy depends
        // on the scoped IAccessibleRecordSetService — so the strategies + resolver are scoped too.
        // Broker-only (NFR-02): app-only reads, no OBO, no Graph SDK / AI-internal types.
        services.AddScoped<ICallerPrincipalStrategy, CiamContactPrincipalStrategy>();
        services.AddScoped<ICallerPrincipalStrategy, WorkforcePrincipalStrategy>();
        services.AddScoped<ICallerPrincipalResolver, CallerPrincipalResolver>();

        // FR-20 / task 035 — the impersonated root-set source. Asks Dataverse which root records a
        // systemuser can actually read (one impersonated id-only query per root type) instead of
        // pattern-matching its rules in C#, which gets it wrong in BOTH directions: a business-unit
        // column match over-grants past the user's role depth, and it misses records reachable only
        // through a POA share.
        //
        // ADR-010: ONE interface, and it is a genuine seam — task 036 swaps this source into the
        // evaluator behind a flag, so the swap point must be substitutable. It deliberately does NOT
        // introduce a second impersonated-query interface: IImpersonatedCommunicationQuery
        // (CommunicationModule, registered UNCONDITIONALLY per ADR-032) already wraps
        // RetrieveMultipleImpersonatedAsync with a fully generic (entitySet, odataQuery, callerId)
        // contract — communication-specific in NAME only. Declaring an identical second interface is
        // the duplication CLAUDE.md §11 exists to prevent.
        //
        // Consumed by AccessibleRecordSetService (task 036) only while ExternalAccess:ImpersonatedRootSets:Enabled
        // is true (default false; enabling it is gated on the NFR-04 negative canary, task 034). Flag off, it is
        // registered but never asked.
        // Scoped: it reads the caller's tenant claim off IHttpContextAccessor for the cache key.
        services.AddScoped<IImpersonatedRootSetSource, ImpersonatedRootSetSource>();

        // Module-host registration framework (spaarke-SPA-external-access-platform-r2 task 015 · FR-22 ·
        // ADR-028 A3). Generalizes the resolver seam into a per-module registry: each module registers a
        // Tier-2 record predicate (over the plane-agnostic CallerPrincipal) that the BffDataverseClient
        // read-data group applies. Registering a module is purely additive (call AddExternalModule) — no
        // route/filter/handler change. The registry is a singleton built from every registered
        // ExternalModuleDescriptor; it holds no per-request state (the predicate delegates run on the
        // request's CallerPrincipal), so it is read-only + thread-safe after startup. ADR-010: concrete
        // registration — the pluggable seam is the per-module descriptor delegates, not an interface.
        services.AddSingleton<ExternalModuleRegistry>(sp =>
        {
            var registry = new ExternalModuleRegistry();
            foreach (var descriptor in sp.GetServices<ExternalModuleDescriptor>())
            {
                registry.Register(descriptor);
            }
            return registry;
        });

        // FIRST module — the collaboration / Secure-Project surface delivered by teams-app-r1, now
        // registered OVER the framework (design.md §3 reuse-as-is + generalize). Its Tier-2 predicate IS
        // the project scope both plane strategies already composed onto CallerPrincipal.ProjectAccess
        // (CIAM → sprk_externalrecordaccess participations; workforce → accessible-record-set). Task 016
        // registers the remaining outside-counsel modules (matter/document/invoice/work-assignment) the
        // same way — AddExternalModule with one descriptor each, no framework change.
        //
        // COLUMN allow-lists (unified-access-control-r2 task 134, defect C6). Every descriptor declares the
        // exact columns an external caller may read; the read seam refuses anything else before execution
        // and strips it from the result afterwards (ExternalModuleDataEndpoints). Each list was DERIVED
        // FROM LIVE DATA on 2026-09-30, never written from memory — a guessed list either leaks or blanks a
        // grid. Derivation rule (task 157, re-derived from live data 2026-10-01): (a) every attribute the
        // module's sprk_gridconfiguration record references (FetchXML attribute / condition / order, the
        // layoutXml cells and the configjson columns map); (c) the scope-dimension attributes; (d) the
        // /record default projection (primary id + primary name, from EntityDefinitions — each descriptor
        // DECLARES its PrimaryNameAttribute and Register refuses a list missing either). NOTHING ELSE.
        // EXCEPTION to rule (a) (spaarke-SPA-external-access-platform-r4 task 023b, 2026-11-22): grid 286be8b4 ("External
        // record documents") has a layout-only cell `sprk_summary`. That grid's rows come from the record route
        // (/{root}/{id}/documents, which projects the summary itself), never from this module's fetch, so `sprk_summary` is
        // deliberately NOT readable here. A re-derivation must not add it from that grid; widening the documents module to AI
        // summaries needs its own UAC review.
        // Task 134's rule (b) — the columns of the internal MDA sibling views the grid's ViewSelector offered
        // — is GONE: inside the external SPA the shared DataGrid itself shows no view picker and never lists
        // the saved queries, whatever props reach it (DataGridExternalHost.tsx: the provider at the SPA root
        // and the constant its Vite build defines), so no external grid can switch to an internal view. The
        // arch test ExternalSpaGridViewSelectorGuardTests asserts both switches and pins the rule (its residuals
        // are listed in its remarks). Whatever the client does, this list still refuses the internal views'
        // columns with a 400. No live grid references a pointer column, an FLS-secured column, an alias or an
        // aggregate. Full tables: projects/unified-access-control-r2/
        // notes/task-134-external-module-column-allow-list.md (original) and
        // notes/task-157-external-grid-columns.md (shrink + drop sets).
        // ⚠️ Changing a grid configuration to show a new column now REQUIRES adding the column here —
        // otherwise that grid gets a 400. ⚠️ Re-enabling the view selector on an external grid REQUIRES
        // re-deriving these lists with rule (b) first — otherwise every sibling view gets a 400.
        //
        // VIEW allow-lists (task 157, finding F1). SavedQueryIds is the set of saved queries a module's grid is
        // registered to use; the external /savedquery/{id} and /savedqueries/{entity} routes return those and
        // 404 every other view. Derived from the same sprk_gridconfiguration records, read live and read-only on
        // 2026-10-02: all six grids have source.type = "inline" and name no savedQueryId, so every module
        // registers NONE (NoSavedQueries) and both routes answer 404 for every view. ⚠️ Switching a grid to a
        // savedquery source REQUIRES registering that view here, or its grid errors.
        //
        // sprk_project: grid 61711823. Primary name = sprk_projectnumber. Task 157 dropped (rule (b) only):
        // statecode, createdon, ownerid, sprk_practicearea, sprk_projecttype_ref. r3 task 002 re-admitted
        // sprk_projecttype_ref as a grid column (referenced by the grid configuration once the r3 task 002 grid update follows
        // this deploy, rule (a)).
        services.AddExternalModule(new ExternalModuleDescriptor
        {
            Name = "collaboration",
            RecordEntity = "sprk_project",
            RecordIdAttribute = "sprk_projectid",
            AccessibleRecordIds = principal => principal.GetAccessibleProjectIds().ToHashSet(),
            StatedRootTypes = ExternalRootTypes.Of(ExternalGrantRootType.Project), // #4817
            SavedQueryIds = NoSavedQueries, // grid source inline (live 2026-10-02): no registered view
            PrimaryNameAttribute = "sprk_projectnumber",
            ReadableColumns = new HashSet<string>
            {
                "sprk_projectid", "sprk_projectname", "sprk_projectnumber", "statuscode", "modifiedon",
                // spaarke-SPA-external-access-platform-r3 task 002 (owner 2026-10-29): grid column on grid 61711823.
                "sprk_projecttype_ref",
                // spaarke-SPA-external-access-platform-r4 task 031 (FR-18; columns verified live in task 030, owner 2026-11-23): NOT
                // grid-derived: Information section. The description (Memo), the practice area (lookup to the reference table
                // sprk_practicearea_ref, which has no module), and the assigned attorney and paralegal (lookups to contact, which has
                // no module: the lookup is returned as FetchService projects it, { id, logicalName, name }: the internal person's name
                // and the contact's id (the id grants nothing), not a contact read; owner 2026-11-08/11-23).
                // UAC review: APPROVED by uac-r2 2026-11-23 (R4 notes/task-031-notes.md).
                "sprk_projectdescription", "sprk_practicearea", "sprk_assignedattorney1", "sprk_assignedparalegal1",
            },
        });

        // Task 028 (2026-08-10) — POLYMORPHIC Tier-2 scoping. Supersedes task 016's single-parent
        // (project-only) wiring. Access is held at ROOT records (Project / Matter / Work Assignment);
        // a child (Document / Invoice) rolls up to ANY accessible root, so each child module declares a
        // LIST of OR'd scope dimensions — one per typed parent lookup (all verified live: sprk_document
        // has sprk_project/sprk_matter/sprk_workassignment; sprk_invoice has sprk_matter/sprk_project).
        // The accessible-root id sets (P/M/W) are already composed onto CallerPrincipal by both plane
        // strategies (CIAM → grants-only; workforce → membership ∪ grants), so every predicate stays a
        // pure synchronous read of the principal (no extra Dataverse round-trip). Each widget's inline
        // FetchXML projects the parent-lookup attributes (hidden columns) so ScopeRows can evaluate
        // them; the server-side injector emits <filter type='or'> across the non-empty dimensions.

        // Documents — visible when attached to an accessible project OR matter OR work assignment.
        services.AddExternalModule(new ExternalModuleDescriptor
        {
            Name = "documents",
            RecordEntity = "sprk_document",
            // Fix round for r3 task 039 (ExternalMultiRootRule, owner decision 2026-10-12, option B): a document also filed
            // to a SECURE root the caller cannot read is not listed by the grid, as on the record-detail document routes.
            RequireReadOnSecureRoots = true,
            // ... including a root reached only through the related twin of a typed link (K3): the fetch endpoint projects
            // these three server-side, after the column guard; they are not readable columns and never reach the caller.
            AdditionalRootLookups = DocumentRelatedRootTwins(),
            ScopeDimensions = new[]
            {
                new ScopeDimension { Attribute = "sprk_project", AccessibleIds = p => p.GetAccessibleProjectIds().ToHashSet() },
                new ScopeDimension { Attribute = "sprk_matter", AccessibleIds = p => p.GetAccessibleMatterIds() },
                new ScopeDimension { Attribute = "sprk_workassignment", AccessibleIds = p => p.GetAccessibleWorkAssignmentIds() },
                // D-57 #3734 (owner 2026-12-05; uac-r2 ruling 2026-12-05): also the documents of the caller's OWN service
                // requests, exactly as GET /servicerequests/{id}/documents lists them. A request is not a grant root (not in
                // RootLinks, not in ExternalGrantRootType): its ids are resolved once per module fetch
                // (ExternalModuleDataEndpoints.ResolveCallerServiceRequestIdsAsync), and every synchronous reader sees none.
                new ScopeDimension
                {
                    Attribute = "sprk_relatedservicerequest",
                    AccessibleIds = _ => EmptyRecordIds,
                    Source = ScopeDimensionSource.CallerServiceRequests,
                },
            },
            // Grid 3af4102c. Primary name = sprk_documentname. Unchanged by task 157 (task 134 already
            // admitted no sibling-view column here). No pointer column (sprk_graphdriveid / sprk_graphitemid /
            // sprk_filepath …).
            SavedQueryIds = NoSavedQueries, // grid source inline (live 2026-10-02): no registered view
            PrimaryNameAttribute = "sprk_documentname",
            // spaarke-SPA-external-access-platform-r3 task 032 (FR-26, review 031 K2): plus the two creator stamps, so a
            // documents grid can offer Delete only on the caller's own rows. Not grid-derived; the server re-checks every
            // delete (ExternalProjectDataEndpoints.AuthorizeDeleteOwnAsync).
            ReadableColumns = new HashSet<string>
            {
                "sprk_documentid", "sprk_documentname", "sprk_documenttype", "createdon",
                "sprk_project", "sprk_matter", "sprk_workassignment",
                "sprk_createdbyperson", "sprk_createdbycontact",
                // spaarke-SPA-external-access-platform-r3 task 002 (owner 2026-10-29): grid column on grid 3af4102c.
                "sprk_filetype", "modifiedon",
                // D-57 #3734, uac-r2 ruling 2026-12-05: lets the SPA open a request-admitted row through the request's own routes.
                // Not grid-derived: the fetch returns it only when it names one of the caller's admitted requests
                // (ExternalModuleDataEndpoints.RedactPerRequestLinks), and it cannot be filtered or sorted on.
                "sprk_relatedservicerequest",
            },
        });

        // Invoices — visible when attached to an accessible matter OR project (invoices carry both
        // sprk_matter and sprk_project lookups; R1's project-only scope silently hid matter-parented
        // invoices — the concrete over-hide task 028 fixes).
        // unified-access-control-r2 task 187, fix round 1, owner decision D2 (round 100): still reached through ANY accessible
        // parent (option A), but an invoice whose LIVE roots include a SECURE root the caller cannot read (its own matter or
        // project, or the root its agreement is filed under) is withheld, the secure-family rule every child list applies.
        services.AddExternalModule(new ExternalModuleDescriptor
        {
            Name = "invoices",
            RecordEntity = "sprk_invoice",
            RequireReadOnSecureRoots = true,
            // ebilling-r1 task 130-0 fix round 2 (K3, D-28): an invoice's core record is exactly one of matter, project or work
            // assignment, so it is also reached through its work assignment, and that work assignment joins the secure-roots rule
            // through the scope dimension below (RootLinks types sprk_regardingworkassignment as a work assignment root; the registry
            // refuses a module whose root dimension RootLinks does not type). Projected server-side with the other rule attributes.
            ScopeDimensions = new[]
            {
                new ScopeDimension { Attribute = "sprk_matter", AccessibleIds = p => p.GetAccessibleMatterIds() },
                new ScopeDimension { Attribute = "sprk_project", AccessibleIds = p => p.GetAccessibleProjectIds().ToHashSet() },
                new ScopeDimension { Attribute = "sprk_regardingworkassignment", AccessibleIds = p => p.GetAccessibleWorkAssignmentIds() },
            },
            // Grid 3ff4102c. Primary name = sprk_name (on the grid since r3 task 002; also the /record default
            // projection). Task 157 dropped (rule (b) only): sprk_visibilitystate, modifiedon, statecode.
            // ebilling-r1 task 015 (D-41): the invoice status is statuscode, and grid 3ff4102c's status column is moved to
            // it. The retired status column was removed from this list on master in #2450 (r3 task 002); its dev column
            // delete (015 -Delete, owner D-97) waits for the next dev BFF deploy. spaarke-SPA-external-access-platform-r3
            // (owner Partner UAT 2026-10-17): the SPA record detail reads statuscode too.
            SavedQueryIds = NoSavedQueries, // grid source inline (live 2026-10-02): no registered view
            PrimaryNameAttribute = "sprk_name",
            ReadableColumns = new HashSet<string>
            {
                "sprk_invoiceid", "sprk_name", "sprk_invoicenumber", "sprk_invoicedate",
                "sprk_totalamount", "sprk_project", "sprk_matter",
                // ebilling-r1 task 130-0 fix round 2 (K3): a scope dimension must be readable (ExternalModuleRegistry.ValidateReadableColumns),
                // like its matter and project siblings. Not on the grid; projected server-side for the scope and the secure-roots rule.
                "sprk_regardingworkassignment",
                // spaarke-SPA-external-access-platform-r3 (owner Partner UAT 2026-10-17, ebilling-r1 task 015 / D-41): NOT
                // grid-derived. The invoice status is statuscode; the SPA record detail reads it. The retired invoice-status
                // column was removed from this list by r3 task 002 (#2450) with ebilling's OK on 2026-10-29 (grid 3ff4102c moved
                // to statuscode on 2026-10-18, so nothing external reads it any more).
                "statuscode",
                // spaarke-SPA-external-access-platform-r3 task 002 (owner 2026-10-29): grid column on grid 3ff4102c.
                "sprk_totalamount_base",
                // ebilling-r1 082c-2 (owner 2026-11-04 "In Review with a description"; uac-r2 APPROVED with conditions 2026-11-04): NOT
                // grid-derived. The review detail: a local choice naming which kind of review a held invoice is in (blank = normal review).
                // Partner-safe closed labels, derived server-side from the holds; never an access-deciding column. It IS listed in ParentLineage
                // AccessColumns["sprk_invoice"] (fix round 1, F4), but only so that app-only generic writes refuse it: it decides no access and only
                // its typed writers derive it. External Access R4 renders it only while statuscode is In Review.
                "sprk_reviewdetail",
            },
        });

        // Work Assignments — a FIRST-CLASS ROOT (task 028): a standalone WA (no project/matter) can be
        // granted to outside counsel and carry its own documents. Scoped by the WA's OWN id ∈ the
        // caller's accessible work-assignment set (was: scoped by sprk_regardingproject, which hid any
        // WA not tied to an accessible project — including grant-only standalone WAs).
        services.AddExternalModule(new ExternalModuleDescriptor
        {
            Name = "work-assignments",
            RecordEntity = "sprk_workassignment",
            RecordIdAttribute = "sprk_workassignmentid",
            AccessibleRecordIds = p => p.GetAccessibleWorkAssignmentIds(),
            StatedRootTypes = ExternalRootTypes.Of(ExternalGrantRootType.WorkAssignment), // #4817
            // Grid 42f4102c. Primary name = sprk_name (on the grid since r3 task 002; also the /record default
            // projection). Task 157 dropped (rule (b) only): statecode, createdon, ownerid, sprk_assignedto.
            SavedQueryIds = NoSavedQueries, // grid source inline (live 2026-10-02): no registered view
            PrimaryNameAttribute = "sprk_name",
            ReadableColumns = new HashSet<string>
            {
                "sprk_workassignmentid", "sprk_name", "sprk_workassignmentnumber", "sprk_priority",
                "sprk_responseduedate", "statuscode", "sprk_regardingproject",
                // spaarke-SPA-external-access-platform-r3 task 002 (owner 2026-10-29): grid column on grid 42f4102c.
                "sprk_mattertype", "modifiedon",
                // spaarke-SPA-external-access-platform-r4 task 031 (FR-18; columns verified live in task 030, owner 2026-11-23): NOT
                // grid-derived: Information section. The description (Memo), the assignee (lookup to contact, which has no module:
                // the lookup is returned as FetchService projects it, { id, logicalName, name }: the internal person's name and the
                // contact's id, which grants nothing, not a contact read), and the regarding matter (lookup
                // to sprk_matter: its id and name only, never a matter read; like sprk_regardingproject above, the name shows
                // whether or not the caller holds a grant on that matter - the disclosure question put to UAC).
                // UAC review: sprk_description, sprk_assignedto APPROVED by uac-r2 2026-11-23; sprk_regardingmatter held by uac-r2, ACCEPTED by the owner 2026-11-23 (uac-r2 notes/decisions.md).
                "sprk_description", "sprk_assignedto", "sprk_regardingmatter",
            },
        });

        // Matters — a first-class ROOT (task 028; supersedes the D-016-1 always-empty stub). Scoped by
        // the matter's own id ∈ the caller's accessible matter set (CIAM → matter grants; workforce →
        // membership ∪ matter grants). No Contact→Organization resolution needed: matter access is an
        // explicit sprk_externalrecordaccess grant of recordtype=Matter, exactly like project access.
        services.AddExternalModule(new ExternalModuleDescriptor
        {
            Name = "matters",
            RecordEntity = "sprk_matter",
            RecordIdAttribute = "sprk_matterid",
            AccessibleRecordIds = p => p.GetAccessibleMatterIds(),
            StatedRootTypes = ExternalRootTypes.Of(ExternalGrantRootType.Matter), // #4817
            // Grid 583a2a33. Primary name = sprk_matternumber. Task 157 dropped (rule (b) only): statecode,
            // createdon, sprk_mattertype, sprk_practicearea. r3 task 002 re-admitted sprk_mattertype as a grid
            // column (referenced by the grid configuration once the r3 task 002 grid update follows this deploy, rule (a)).
            SavedQueryIds = NoSavedQueries, // grid source inline (live 2026-10-02): no registered view
            PrimaryNameAttribute = "sprk_matternumber",
            ReadableColumns = new HashSet<string>
            {
                "sprk_matterid", "sprk_mattername", "sprk_matternumber", "statuscode",
                // spaarke-SPA-external-access-platform-r3 task 002 (owner 2026-10-29): grid column on grid 583a2a33.
                "sprk_mattertype", "modifiedon",
                // spaarke-SPA-external-access-platform-r4 task 031 (FR-18; columns verified live in task 030, owner 2026-11-23): NOT
                // grid-derived: Information section. The description (Memo), the practice area (lookup to the reference table
                // sprk_practicearea_ref, which has no module), the assigned attorney and paralegal (lookups to contact, which has no
                // module: the lookup is returned as FetchService projects it, { id, logicalName, name }: the internal person's name and
                // the contact's id, which grants nothing, not a contact read; owner 2026-11-08/11-23), and
                // createdon, shown as the matter's open date (sprk_opendate does not exist; owner 2026-11-23).
                // UAC review: APPROVED by uac-r2 2026-11-23 (R4 notes/task-031-notes.md).
                "sprk_matterdescription", "sprk_practicearea", "sprk_assignedattorney1", "sprk_assignedparalegal1", "createdon",
            },
        });

        // Service Requests (task 028; partner switch r3 task 011). Shows the caller's OWN submitted requests
        // (sprk_requestedby == caller contact). The descriptor is built from ExternalAccessOptions at registry
        // construction, so it is registered through a factory rather than AddExternalModule (which takes a built
        // instance); the registry enumerates it like every other descriptor. See ServiceRequestsModule below.
        services.AddSingleton(sp => ServiceRequestsModule(
            sp.GetRequiredService<IOptions<ExternalAccessOptions>>().Value.PartnerServiceRequestsEnabled));

        // grid-configuration (D-016-2): every <DataGrid configId=…/> widget fetches its own
        // sprk_gridconfiguration record via BffDataverseClient.retrieveRecord BEFORE it can resolve
        // an entity/fetchXml at all (DataGrid.tsx fetchConfigRecord) — that read goes through this
        // SAME Tier-2-gated seam (GET /api/dataverse/record/{entity}/{id}), so sprk_gridconfiguration
        // must ALSO be a registered module or every widget's config load is denied and no grid ever
        // renders. A grid-configuration record carries only column/layout metadata (no tenant PII, no
        // Graph pointer) — safe to expose by a small static allow-list of the exact config record ids
        // task 016 authored (NOT "all gridconfiguration records"), fail-closed to any other id.
        services.AddExternalModule(new ExternalModuleDescriptor
        {
            Name = "grid-configuration",
            RecordEntity = "sprk_gridconfiguration",
            RecordIdAttribute = "sprk_gridconfigurationid",
            AccessibleRecordIds = _ => OutsideCounselGridConfigurationIds,
            StatedRootTypes = ExternalRootTypes.None, // #4817: a fixed list of ids
            // The only external read of this entity is the shared DataGrid's config load,
            // `retrieveRecord('sprk_gridconfiguration', configId, ['sprk_configjson'])`
            // (Spaarke.UI.Components DataGrid.tsx fetchConfigRecord) + the /record default projection.
            // No external grid lists grid configurations. Primary name = sprk_name.
            SavedQueryIds = NoSavedQueries, // no grid shows this entity: no registered view
            PrimaryNameAttribute = "sprk_name",
            ReadableColumns = new HashSet<string>
            {
                "sprk_gridconfigurationid", "sprk_name", "sprk_configjson",
            },
        });

        // Accessible-record-set composition + enforcement gate (teams-app-r1 task 022, spec FR-06 /
        // design §5). Composes accessible(principal) = systemuser→ADR-034 membership (auto) ∪
        // contact→sprk_externalrecordaccess grants ∪ contact→standing-grant runtime membership, and is
        // the single record∈set enforcement point (consumed by the ADR-008 endpoint filter + task 030's
        // authz-before-stream broker gate). Interface is the ADR-010 testing seam. No Graph SDK /
        // AI-internal types (broker-only, NFR-02). Scoped: ExternalParticipationService is a typed
        // HttpClient (scoped), so this composer is scoped too.
        services.AddScoped<IAccessibleRecordSetService, AccessibleRecordSetService>();

        // spaarke-SPA-external-access-platform-r4 task 014a (uac-r2 review of task 014, Q2.8: one owner, beside the evaluator)
        // — the contacts with EFFECTIVE external access to one root record, over the evaluator's own readers (grant rows,
        // effective flags, organization members and memberships, contact state, removed marker, the No Access check). The
        // assignable-people route (014b) consumes it. Concrete (ADR-010): its tests run it over the readers' existing seams.
        // Scoped, like the evaluator it calls; every dependency is registered unconditionally (ADR-032).
        services.AddScoped<RecordContactAccessService>();

        // Cross-tenant CIAM Graph client (app-only) for admin-initiated external-user provisioning
        // (task 022; consumed by the provisioner in task 025). Singleton: caches a per-authority MSAL
        // confidential client (one Key Vault certificate fetch); stateless otherwise.
        // Depends on the shared SecretClient (registered in SpeAdminModule) to load the provisioner
        // certificate from Key Vault, and the resilient "GraphApiClient" HttpClient (GraphModule).
        // ADR-028 A1: app-only client-credentials against the CIAM authority — never OBO (broker-only).
        services.AddSingleton<CiamGraphClientFactory>();

        // Admin-initiated CIAM user provisioner (task 025). Creates CIAM local accounts via the
        // cross-tenant client above; reuses PasswordGenerator (RegistrationModule). Singleton per ADR-010.
        services.AddSingleton<CiamUserProvisioningService>();

        // FR-33 (d), task 100 — reminders 30/14/7/3/1 days before an external grant expires, to the granter
        // (else the record's owner, else its creator), never the grantee. A job on the in-process
        // Spaarke.Scheduling host, registered through AddScheduledJob (ADR-036 A1 rule 6). UNCONDITIONAL: its
        // dependencies (NotificationService, IIdempotencyService, IGenericEntityService, TimeProvider) are all
        // unconditional, so ADR-032 needs no Null-Object here. There is no durable pause: the admin disable applies
        // to the one instance that served it and a restart re-enables the job (ADR-036 A1 §2).
        services.AddScheduledJob<GrantExpiryReminderJob>(GrantExpiryReminderJob.DefaultCronSchedule);

        // Owner decision D-1 option B + D-2 part 3, task 117 — the reconciliation pass that makes a row's own
        // statecode / sprk_expiresdate the truth (stamp an undated grant, deactivate a grant whose organization
        // is inactive, deactivate a membership whose end date has passed, and — R4, owner round 71 — deactivate a grant
        // whose record was deleted). Same host, same registration seam as
        // the reminder job above (ADR-036 A1 rule 6); ADR-052 places it in the BFF.
        //
        // POSTURE — owner decision, task 137 / owner round 7 item 1 (2026-10-02): "Enable the schedule in
        // report-only mode now. Enable writes only after the owner has reviewed one report. Inactive contacts and
        // inactive roots stay READ guards only, so reactivating one restores access with no data repair."
        // So the SCHEDULE is ENABLED (the daily DefaultCronSchedule) and every tick is REPORT-ONLY: rules R2 and
        // R3 REMOVE access that exists today, and R1 turns a row that (since task 107) confers nothing into one
        // that confers access for 90 more days, so writes stay gated on
        // ExternalAccessReconciliationJob.WritesEnabledConfigKey — absent, empty or unparseable = report-only.
        // Turning writes on is the owner's next action, after one report is reviewed (DEPLOY-CHECKLIST §4.1). No
        // writer rule exists, or is to be added, for an inactive contact or an inactive root.
        //
        // UNCONDITIONAL registration (ADR-032): every dependency — IServiceScopeFactory, TimeProvider,
        // IConfiguration, IGenericEntityService, IIdempotencyService — is itself registered unconditionally, so
        // there is no feature flag around this line and no Null-Object is needed. The job's write switch is
        // carried by configuration read per run, not by an `if` around the registration, which is exactly what
        // § F.1's asymmetric-registration anti-pattern asks for.
        services.AddScheduledJob<ExternalAccessReconciliationJob>(ExternalAccessReconciliationJob.DefaultCronSchedule);

        // Task 141 — the identity-link reconciliation (every licensed systemuser linked to its contact, or
        // flagged). Systemusers are created outside the product (Entra / PPAC sync), so this is the safety net
        // behind the inline link (WP-5). Same host and seam as the two jobs above (ADR-036 A1 rule 6; ADR-052
        // places it in the BFF). ENABLED but REPORT-ONLY: writes need IdentityLink:Reconciliation:WritesEnabled
        // = true — absent, empty or unparseable writes nothing. The switch is a rollout guard, not a deferral:
        // the dev live gate runs report-only, the report is reviewed, then writes are enabled.
        // It reconciles this BFF's own environment AND every environment it provisions users into (DATAVERSE_URL
        // and the active sprk_dataverseenvironment rows, through RegistrationDataverseService's per-environment
        // token path), so a registration link that did not land in a target is retried (task 141, third fix round).
        // UNCONDITIONAL (ADR-032): every dependency is registered unconditionally above; the registration services
        // (RegistrationModule) are resolved per run and only when DATAVERSE_URL is configured.
        services.AddScheduledJob<IdentityLinkReconciliationJob>(IdentityLinkReconciliationJob.DefaultCronSchedule);

        // unified-access-control-r2 task 144 (C10 part 1, #967; owner decision F2 = a) — the read-only Secure Record
        // isolation census: no role reaches the Secure Record BU by depth, the BU holds no users, its named owner team
        // resolves with no members and alone holds the owner role. Logs CRITICAL per finding; writes nothing. Provisioning
        // checks the same invariants only when something is provisioned; a Change-BU between provisioning calls cannot
        // be blocked from the BFF (no plugins, ADR-002), so this bounds how long it goes unseen. ADR-052 places it in
        // the BFF on the in-process scheduler (ADR-036 A1 rule 6). ENABLED: it has no side effect to gate.
        // UNCONDITIONAL registration (ADR-032): IServiceScopeFactory, IConfiguration and TimeProvider are all
        // unconditional (and IGenericEntityService, resolved per run from a scope, is too), so no Null-Object is needed.
        services.AddScheduledJob<SecureRecordIsolationCensusJob>(SecureRecordIsolationCensusJob.DefaultCronSchedule);

        // unified-access-control-r2 task 191e (#2179 design 3.13; owner rounds 114-115 Q5, Q7 = a) — every 2 minutes, moves
        // each systemuser whose stored sprk_isexternal reads true into the External Collaborators unit and assigns it the
        // Spaarke External Collaborator role from that unit, then reads both back; one-way, never application users,
        // disabled users or administrators; alerts (Critical) only on a failed placement. ENABLED but REPORT-ONLY: writes
        // need FlaggedUserPlacementJob.WritesEnabledConfigKey = true (absent, empty or unparseable = report-only); turning
        // it on is an owner go per environment (task 191i). ADR-052 places it in the BFF on the in-process scheduler
        // (ADR-036 A1 rule 6). UNCONDITIONAL (ADR-032): IServiceScopeFactory, IConfiguration and TimeProvider are
        // unconditional, and IGenericEntityService, resolved per run from a scope, is too.
        services.AddScheduledJob<FlaggedUserPlacementJob>(FlaggedUserPlacementJob.DefaultCronSchedule);

        // unified-access-control-r2 task 149 (C10 part 2, sharees; ships with task 146) — the ONE synchronizer that keeps
        // every child of a secure record shared with exactly its root's internal sharees (never wider; Share and Assign
        // never mirrored). Called by /share-user and /unshare-user (fan-out in the request), by secure provisioning, and by
        // the reconcile job below, and by NoAccessShareEnforcer after it removes a root share (task 143 merge, r3). Concrete
        // class (ADR-010: no second implementation, no interface). SCOPED since r3: it consults task 143's scoped
        // SecureShareNoAccessGuard before every child grant or widening; every consumer resolves it from a request or job
        // scope (the endpoints' handler parameters, the reconcile job's per-run scope, the scoped enforcer). Every
        // dependency — IGenericEntityService, the one POA seam IDataverseRecordShareService, the guard — is registered
        // unconditionally. Placement + §11 justification: notes/task-149-secure-child-sharee-access.md §6 and §13.
        services.AddScoped<Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer>();

        // unified-access-control-r2 task 191c (#2179 design §3.4): THE predicate (task 191b) over the BFF's app-only readers —
        // the external plane's OData reader (the 065 rule, thread privacy), task 188's app-only document narrowing, the effective
        // root flags and ebilling's caller-less (a′) decision — and the External-team mode of the
        // share synchronizer that asks it. The readers are built on the first decision, so a request that never decides builds no
        // client. SCOPED, like the synchronizer, the reconciler and the Restricted remover that take the engine as an optional
        // collaborator (default null in test compositions). Its writes are OFF unless ExternalAccess:ExternalTeamShare:WritesEnabled
        // (and, for the re-own, ReownWritesEnabled) is true. §10/§11: notes/task-191c-external-team-share-job.md.
        services.AddScoped<Sprk.Bff.Api.Services.Access.ExternalVisibilityDecider>(sp =>
        {
            ExternalVisibility.Readers? readers = null;
            return (rows, ct) =>
            {
                if (readers is null)
                {
                    var data = sp.GetRequiredService<ExternalDataService>();
                    EffectiveRootFlagReader rootFlags = sp.GetRequiredService<ExternalParticipationService>().GetEffectiveRootRecordFlagsAsync;
                    readers = new ExternalVisibility.Readers(
                        sp.GetRequiredService<IGenericEntityService>(),
                        data.QueryVisibilityRowsAsync,
                        sp.GetRequiredService<AppOnlyDocumentNarrowing>(),
                        rootFlags,
                        (invoiceIds, token) => data.DecideInvoicesWithoutCallerAsync(invoiceIds, rootFlags, token),
                        sp.GetRequiredService<ILogger<Sprk.Bff.Api.Services.Access.ExternalTeamShareSynchronizer>>());
                }

                return ExternalVisibility.DecideAsync(rows, readers, ct);
            };
        });
        // unified-access-control-r2 task 191h (#2179 design §3.3 "Callers", §3.10; #2189; #2369 part 2): the same decider as a
        // public HIDE decision for the external SPA's to-do and event lists (ExternalDataService), the assistant's dataverse.* read
        // tools and the AI retrieval trim. A binding of the decider above, not a second predicate: the tools and the trim are
        // public classes and cannot take the internal decider. Resolved per call, so a request that never decides builds nothing.
        // Its consumers are an allow-list (ExternalDocumentNarrowingGuardTests, K7). §10/§11: notes/task-191h-spa-and-ai-parity.md.
        services.AddScoped<AppOnlyExternalVisibility>(sp => async (rows, ct) =>
            new ExternalRowVisibility(await sp.GetRequiredService<Sprk.Bff.Api.Services.Access.ExternalVisibilityDecider>()(rows, ct)
                .ConfigureAwait(false)));
        services.AddScoped(sp => new Sprk.Bff.Api.Services.Access.ExternalTeamShareSynchronizer(
            sp.GetRequiredService<IGenericEntityService>(),
            sp.GetRequiredService<Sprk.Bff.Api.Services.Access.IDataverseRecordShareService>(),
            sp.GetRequiredService<Sprk.Bff.Api.Services.Access.ExternalVisibilityDecider>(),
            sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<ILogger<Sprk.Bff.Api.Services.Access.ExternalTeamShareSynchronizer>>(),
            sp.GetService<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>(),
            sp.GetService<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>(),
            sp.GetService<Sprk.Bff.Api.Infrastructure.Dataverse.DirectMessageOwnerTeam>()));

        // Task 149 — the scheduled safety net and the mechanism for every writer that does not pass through the share
        // endpoints: children created or re-filed under a secure record, and model-driven-app Share/Unshare of a secure root
        // (no relationship cascades either, live metadata 2026-10-02). Every two minutes. ENABLED WITH WRITES: it IS the
        // mechanism (report-only would leave new children invisible to the root's sharees), and every write is bounded by
        // the root's own shares. ADR-052 places it in the BFF on the in-process scheduler (ADR-036 A1 rule 6).
        // UNCONDITIONAL registration (ADR-032): IServiceScopeFactory, TimeProvider and the synchronizer are unconditional.
        services.AddScheduledJob<Sprk.Bff.Api.Services.Access.SecureChildShareReconciliationJob>(
            Sprk.Bff.Api.Services.Access.SecureChildShareReconciliationJob.DefaultCronSchedule);

        // unified-access-control-r2 task 148 (C10 part 2, transitions + backfill) — the ONE engine that brings every EXISTING
        // child of a root into the state task 146's rule gives it (re-owned through IRecordOwnershipResolver, sharees mirrored
        // through the synchronizer above, the platform-cascade rows placed through AssignCascadeChildOwners). Called by
        // /provision-project, /unsecure-project and the sweep below. Concrete (ADR-010: one implementation); SCOPED because
        // the synchronizer it composes is. Every dependency — IGenericEntityService, IRecordOwnershipResolver, the
        // synchronizer, DataverseWebApiClient — is registered unconditionally. §10/§11: notes/task-148-secure-child-backfill.md.
        services.AddScoped<Sprk.Bff.Api.Services.Access.SecureChildReconciler>();

        // Task 148 — the sweep over every sprk_issecure = true root (the one-time backfill, scripts/Invoke-SecureChildBackfill.ps1)
        // — and task 147's recent-changes pass, the L4 net for children written OUTSIDE the product (imports, flows, direct
        // API). ENABLED every 2 minutes (task 147, round 28 item 2, 2026-10-04: "every 2 minutes with writes ON in every
        // environment where 148 is deployed, with a standing report of each correction"). The recent-changes pass writes
        // unless SecureChild:Reconciliation:RecentChangesWritesEnabled is false (an emergency stop); its writes only move a
        // child INTO isolation (Sweep trigger). The SWEEP keeps the ExternalAccessReconciliationJob posture — it MOVES
        // ownership of every existing row, so its writes stay an owner action, gated on SecureChild:Reconciliation:WritesEnabled
        // (absent = report-only), and a scheduled tick skips the sweep window while it is report-only. ADR-052 places it in the
        // BFF on the in-process scheduler (ADR-036 A1 rule 6). UNCONDITIONAL (ADR-032): IServiceScopeFactory, TimeProvider and
        // IConfiguration are unconditional, and the reconciler and synchronizer it resolves per run are registered above.
        services.AddScheduledJob<Sprk.Bff.Api.Services.Access.SecureChildReconciliationJob>(
            Sprk.Bff.Api.Services.Access.SecureChildReconciliationJob.DefaultCronSchedule);

        // unified-access-control-r2 task 158 (owner round 6) — a work assignment or project FILED UNDER a secure matter or
        // project is itself secure: secured through /provision-project's own steps (ProvisionInheritedAsync, for its
        // creator) and given its parents' sharees through the synchronizer above. Called by provisioning's Step 8 (a parent
        // becoming secure), by the unsecure endpoint (the still-secure-parent rule, the related-records list), by the BFF
        // create / re-file writers (through SecureRootFilingGate) and by the job below. Concrete (ADR-010); SCOPED because
        // the reconciler and synchronizer it composes are. Every dependency — IGenericEntityService, DataverseWebApiClient,
        // SpeFileStore, the POA seam, the reconciler, the synchronizer, the guard — is registered unconditionally.
        // §10/§11: notes/task-158-secure-inherit-filed-records.md.
        services.AddScoped<Sprk.Bff.Api.Services.Access.SecureRootInheritance>();

        // Task 158 — the safety net for filed records written outside the BFF (wizards, forms, imports, flows) and for a
        // parent's later share changes. Every five minutes (owner R3/R4), ENABLED WITH WRITES: owner round 6 says such a
        // record IS secure, every write is provisioning's own or the synchronizer's add-only mirror. Task 175 (owner round 84,
        // replacing round 6 item 4): it also takes a filed record OUT of isolation when its secure parents no longer are —
        // through the unsecure endpoint's own steps — and keeps its Access Permission equal to its parents'. ADR-052 places it in the BFF on the in-process scheduler (ADR-036 A1 rule 6).
        // UNCONDITIONAL (ADR-032): IServiceScopeFactory and TimeProvider are unconditional.
        services.AddScheduledJob<Sprk.Bff.Api.Services.Access.SecureRootInheritanceJob>(
            Sprk.Bff.Api.Services.Access.SecureRootInheritanceJob.DefaultCronSchedule);

        // unified-access-control-r2 task 143 (owner Q4; round 3 R3/R4) — the No Access safety net: every 5 minutes,
        // every active entry is enforced through NoAccessShareEnforcer (out-of-band MDA shares after an entry, records
        // that became secure, links that appeared). ENABLED with writes ON, per the owner's R4 answer — it only ever
        // REMOVES, inside the enforcer's rules. ADR-052 places it in the BFF on the in-process scheduler (ADR-036 A1
        // rule 6). UNCONDITIONAL (ADR-032): IServiceScopeFactory, TimeProvider and IConfiguration are unconditional,
        // and the store/enforcer it resolves per run are registered unconditionally above.
        services.AddScheduledJob<NoAccessShareReconciliationJob>(NoAccessShareReconciliationJob.DefaultCronSchedule);

        // unified-access-control-r2 task 142 (owner round 3 R3/R4: "a safety net at an interval of 5 minutes or less") —
        // the Assigned-To reconciliation: every root with an Assigned column or a live ledger row is materialized through
        // AssignedAccessMaterializer (grid edits, imports, flows, a failed form/wizard sync call, 141 link changes,
        // Secure/Restricted/No Access transitions, renewal). ENABLED with writes on for create/convert/renew; its
        // REMOVAL direction (revoke-on-change) is gated on AssignedAccessReconciliationJob.RevokeOnChangeConfigKey, which
        // defaults to report-only in code and is turned on in dev once the live gate passes (owner answer R3 / (g)). The
        // sync route and the L1 writers always apply revoke-on-change. ADR-052 places it in the BFF on the in-process
        // scheduler (ADR-036 A1 rule 6). UNCONDITIONAL (ADR-032): IServiceScopeFactory, TimeProvider and IConfiguration
        // are unconditional, and the store/materializer it resolves per run are registered unconditionally above.
        services.AddScheduledJob<AssignedAccessReconciliationJob>(AssignedAccessReconciliationJob.DefaultCronSchedule);

        // unified-access-control-r2 task 171 (owner rounds 69 + 70) — SPE container ROLES kept in line with Dataverse:
        // standing writers (enabled internal person users) on every business-unit container, and removal of just-in-time
        // Office-edit grants on secure containers once Write is gone. ENABLED with writes: round 70 makes it the mechanism
        // that replaces hand-adding users. Every removal is limited to roles this code recorded (marked grants). ADR-052
        // places it in the BFF on the in-process scheduler (ADR-036 A1 rule 6). UNCONDITIONAL (ADR-032): the engine's
        // dependencies (IGenericEntityService, SpeContainerMembershipService, ISecurableEntityRegistry,
        // IDataverseRecordShareService) are registered unconditionally; task 191g adds AppOnlyExternalVisibility (191h, above) and
        // IConfiguration (ExternalAccess:FlaggedOfficeEdit:Enabled).
        services.AddScoped<Sprk.Bff.Api.Services.Access.SpeContainerMembershipSync>();
        services.AddScheduledJob<Sprk.Bff.Api.Services.Access.SpeContainerMembershipSyncJob>(
            Sprk.Bff.Api.Services.Access.SpeContainerMembershipSyncJob.DefaultCronSchedule);

        return services;
    }

    /// <summary>
    /// Registers one external module (widget) on the module-host platform (FR-22 · ADR-028 A3). Purely
    /// additive: the <see cref="ExternalModuleRegistry"/> singleton aggregates every registered
    /// <see cref="ExternalModuleDescriptor"/> at startup. This is the "add a module = register" seam —
    /// no route, filter, resolver, or handler changes. Task 016 uses it to register the outside-counsel
    /// modules. Registration order does not matter — the registry factory enumerates every registered
    /// descriptor at resolution time — but keep module registration in <c>AddExternalAccess</c>'s
    /// composition path so the registry singleton is also registered.
    /// </summary>
    public static IServiceCollection AddExternalModule(
        this IServiceCollection services, ExternalModuleDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        services.AddSingleton(descriptor);
        return services;
    }

    /// <summary>
    /// The Service Requests module (task 028; FR-06 partner switch, external-access-platform-r3 task 011). A caller sees
    /// only its OWN requests: the single scope dimension is <c>sprk_requestedby</c> and the accessible set is exactly the
    /// caller's contact id. Workforce callers with a contact always qualify. A CIAM partner contact qualifies ONLY when
    /// <paramref name="partnerServiceRequestsEnabled"/> is on (<c>ExternalAccess:PartnerServiceRequestsEnabled</c>,
    /// default off); with it off the CIAM set is empty, so a partner sees 0 rows even if the tab were requested —
    /// server-side enforcement that does not rely on the client hiding the tab. A principal with no contact
    /// (<see cref="Guid.Empty"/>) is always empty. Internal for the switch-off/switch-on tests.
    /// </summary>
    internal static ExternalModuleDescriptor ServiceRequestsModule(bool partnerServiceRequestsEnabled) => new()
    {
        Name = "service-requests",
        RecordEntity = "sprk_servicerequest",
        RecordIdAttribute = "sprk_requestedby",
        AccessibleRecordIds = p =>
            p.ContactId != Guid.Empty
            && (p.Plane == CallerPrincipalPlane.Workforce
                || (partnerServiceRequestsEnabled && p.Plane == CallerPrincipalPlane.CiamContact))
                ? new HashSet<Guid> { p.ContactId }
                : EmptyRecordIds,
        StatedRootTypes = ExternalRootTypes.None, // #4817: scoped by the caller's contact, no record root
        // Grid 403e5d37. Primary name = sprk_name. Task 157 dropped nothing here (task 134 admitted no sibling-view
        // column); r3 task 002 added modifiedon as a grid column.
        SavedQueryIds = NoSavedQueries, // grid source inline (live 2026-10-02): no registered view
        PrimaryNameAttribute = "sprk_name",
        ReadableColumns = new HashSet<string>
        {
            "sprk_servicerequestid", "sprk_servicerequestnumber", "sprk_name", "statuscode", "createdon",
            "sprk_requestedby",
            // Owner decision 2026-10-12: the SPA hides Delete on a closed request. statecode is the platform's own
            // open (0) / closed (1) flag; the delete route enforces it again server-side.
            "statecode",
            // spaarke-SPA-external-access-platform-r3 task 002 (owner 2026-10-29): grid column on grid 403e5d37 ("Last Activity").
            "modifiedon",
        },
    };
}
