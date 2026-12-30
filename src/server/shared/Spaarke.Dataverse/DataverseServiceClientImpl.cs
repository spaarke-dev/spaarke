using System.ServiceModel;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Onboarding;

namespace Spaarke.Dataverse;

/// <summary>
/// Dataverse service implementation using the Power Platform <c>ServiceClient</c> SDK.
/// </summary>
/// <remarks>
/// Auth (ADR-028 §24 / #3b): prefers <b>Managed Identity</b> via a ServiceClient token-provider function when
/// <c>Graph:ManagedIdentity:Enabled=true</c> (resolving the UAMI from <c>ManagedIdentity:ClientId</c>);
/// otherwise falls back to the <b>ordered credential provider</b> (<see cref="IConfidentialClientProvider"/>),
/// which resolves whatever credential that environment has configured.
/// <para><b>Corrected 2026-08-24 (auth-v4 task 033).</b> This paragraph used to read: <i>"falls back to
/// ClientSecret (connection-string method) requiring TENANT_ID / API_APP_ID / API_CLIENT_SECRET. The secret
/// path is retained as a local-dev fallback and MUST NOT be removed until MI attribution is proven live per
/// env."</i> That was true until task 022, which replaced the <c>AuthType=ClientSecret</c> connection string
/// with the ordered provider — after which this class read no secret at all. The comment was never refreshed,
/// so it kept asserting a dependency that no longer existed and instructing readers not to remove it. MI
/// attribution IS proven live (task 031/032), and the BFF-identity secret was removed at task 033.</para>
/// Ref: https://learn.microsoft.com/power-apps/developer/data-platform/authenticate-dot-net-framework
/// </remarks>
public class DataverseServiceClientImpl : IDataverseService, IDisposable
{
    private readonly Lazy<ServiceClient> _lazyServiceClient;
    private readonly ILogger<DataverseServiceClientImpl> _logger;
    private bool _disposed = false;

    /// <summary>
    /// The underlying <see cref="ServiceClient"/>, resolved LAZILY — the Dataverse connection is established on
    /// FIRST USE, never in the constructor. #3b/task-011: an eager connect in the ctor runs on the DI
    /// <c>ValidateOnBuild</c> startup thread, where the Managed-Identity token bridge aborted the process
    /// (SIGABRT). Deferring the connect keeps startup off the network; the token is acquired synchronously.
    /// </summary>
    private ServiceClient _serviceClient => _lazyServiceClient.Value;

    /// <summary>
    /// Whether <c>sprk_modifiedbyperson</c> exists in this environment, learned from the faults that say it does not (GitHub #3677):
    /// the BFF can be deployed before <c>scripts/Set-DocumentModifiedByPersonSchema.ps1</c> runs. Process-wide by default; a test
    /// hands its own (with a fake clock).
    /// </summary>
    internal DocumentModifierPersonAvailability ModifierColumn { get; init; } = DocumentModifierPersonAvailability.Shared;

    /// <summary>
    /// A test seam for the document reads and writes that name <c>sprk_modifiedbyperson</c>: the organization service they call
    /// instead of the lazy <see cref="ServiceClient"/> (which needs a live connection). Null in production. The association look-ups
    /// of <see cref="OneOfAsync"/> and <see cref="QueryContactMembershipsAsync"/> use it too.
    /// </summary>
    internal IOrganizationServiceAsync2? OrganizationServiceOverride { get; init; }

    private IOrganizationServiceAsync2 DocumentCalls => OrganizationServiceOverride ?? _serviceClient;

    private LandingColumnProbe? _landingProbe;

    /// <summary>
    /// Whether task 012's landing columns exist in this environment, asked of metadata once (data onboarding task 016):
    /// a read that selects one leaves it out where it is absent, so this BFF can deploy before task 012 is applied.
    /// </summary>
    internal LandingColumnProbe LandingProbe =>
        LazyInitializer.EnsureInitialized(ref _landingProbe, () => new LandingColumnProbe(LandingColumnExistsAsync, _logger))!;

    /// <summary>The metadata read behind <see cref="LandingProbe"/>: one <c>RetrieveEntityRequest</c> for the table's attributes
    /// (the <see cref="GetColumnMetadataAsync"/> read). A fault propagates; the probe treats it as "present" (fail closed).
    /// The seam a test answers from memory and counts.</summary>
    protected virtual async Task<bool> LandingColumnExistsAsync(string table, string column, CancellationToken ct)
    {
        var columns = await GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
        return columns.ContainsKey(column);
    }

    /// <summary>
    /// Exposes the underlying ServiceClient for direct SDK operations (QueryExpression, UpsertRequest, etc.)
    /// Used by domain services (e.g., FetchService) that need generic entity operations
    /// beyond what IDataverseService provides. Triggers the lazy connect on first access.
    /// </summary>
    public ServiceClient OrganizationService => _lazyServiceClient.Value;

    /// <summary>The configuration key for <see cref="EnableAffinityCookie"/>.</summary>
    public const string EnableAffinityCookieConfigKey = "Dataverse:EnableAffinityCookie";

    /// <summary>
    /// Whether THIS instance's <see cref="ServiceClient"/> keeps the affinity cookie (spaarke-data-onboarding-r1 task 014, FR-14).
    /// Read from <see cref="EnableAffinityCookieConfigKey"/>; absent means true, the SDK default, so the BFF's interactive client is
    /// unchanged. A bulk caller builds its own instance with <c>false</c>, so each request may route to any web server (higher
    /// throughput; each service-protection limit is per server, research §2). It is applied to this instance's own client only.
    /// </summary>
    internal bool EnableAffinityCookie { get; }

    /// <summary>
    /// Pure: <see cref="EnableAffinityCookieConfigKey"/> as a flag. Absent or blank is true; <c>true</c>/<c>false</c> in any case
    /// are read as such; any other value throws, so a typo cannot silently leave the bulk client on one server.
    /// </summary>
    internal static bool ReadEnableAffinityCookie(IConfiguration configuration)
    {
        var raw = configuration[EnableAffinityCookieConfigKey];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        return bool.TryParse(raw.Trim(), out var enabled)
            ? enabled
            : throw new InvalidOperationException($"{EnableAffinityCookieConfigKey} must be true or false.");
    }

    /// <summary>The configuration key for <see cref="MaxRetryCount"/>.</summary>
    public const string MaxRetryCountConfigKey = "Dataverse:MaxRetryCount";

    /// <summary>
    /// The SDK retry count for THIS instance's <see cref="ServiceClient"/> (task 014). Null (the key absent) leaves the SDK default,
    /// so the BFF's interactive client is unchanged. A bulk caller sets 0: the SDK would otherwise absorb each 429 itself, so the
    /// writer could not count it, honour its <c>Retry-After</c> under its own pacing, or report it (FR-14).
    /// </summary>
    internal int? MaxRetryCount { get; }

    /// <summary>
    /// Pure: <see cref="MaxRetryCountConfigKey"/> as a count. Absent or blank is null; a whole number of 0 or more is read as such;
    /// anything else throws.
    /// </summary>
    internal static int? ReadMaxRetryCount(IConfiguration configuration)
    {
        var raw = configuration[MaxRetryCountConfigKey];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return int.TryParse(raw.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count)
            ? count
            : throw new InvalidOperationException($"{MaxRetryCountConfigKey} must be a whole number of 0 or more.");
    }

    /// <summary>
    /// Pure: applies this instance's client settings through the given setters, changing only what was configured away from the SDK
    /// default (the affinity cookie only when off; the retry count only when set).
    /// </summary>
    internal static void ApplyClientSettings(bool enableAffinityCookie, int? maxRetryCount, Action<bool> setAffinityCookie, Action<int> setMaxRetryCount)
    {
        if (!enableAffinityCookie)
        {
            setAffinityCookie(false);
        }

        if (maxRetryCount is { } count)
        {
            setMaxRetryCount(count);
        }
    }

    /// <param name="confidentialClients">
    /// Ordered credential provider (auth-v4 task 021/022), supplied by the BFF. Used ONLY in the
    /// managed-identity-disabled branch, where it replaces the <c>AuthType=ClientSecret</c> connection
    /// string. Nullable with a null default (NFR-04).
    /// </param>
    /// <param name="managedIdentityCredential">
    /// The app-only managed-identity credential, supplied by the BFF from its single shared factory
    /// (<c>ManagedIdentityCredentialFactory.Create</c>). Used ONLY in the managed-identity-ENABLED
    /// branch — the symmetric counterpart to <paramref name="confidentialClients"/>.
    ///
    /// <para><b>Why injected rather than built here.</b> ADR-028 A4 requires the app-only credential to
    /// come from the single shared provider rather than being constructed per call site — "seven call
    /// sites each rolling their own credential handling is what made the previous state unfixable in one
    /// place". This class used to build its own <c>DefaultAzureCredential</c>, and it had drifted from
    /// the shared factory in three ways that are invisible until they are not (see the fallback below).
    /// The factory itself lives in the BFF and cannot be referenced from here — <c>Spaarke.Dataverse</c>
    /// is the base layer and references no other Spaarke project (FR-14, enforced by
    /// <c>LayerDependencyTests</c>) — so the credential is passed IN rather than reached for.</para>
    ///
    /// <para>Null default keeps every existing direct-construction call site compiling; when null, the
    /// fallback below is used.</para>
    /// </param>
    public DataverseServiceClientImpl(
        IConfiguration configuration,
        ILogger<DataverseServiceClientImpl> logger,
        IConfidentialClientProvider? confidentialClients = null,
        TokenCredential? managedIdentityCredential = null)
    {
        _logger = logger;
        EnableAffinityCookie = ReadEnableAffinityCookie(configuration);
        MaxRetryCount = ReadMaxRetryCount(configuration);
        var enableAffinityCookie = EnableAffinityCookie;
        var maxRetryCount = MaxRetryCount;

        var dataverseUrl = configuration["Dataverse:ServiceUrl"];
        if (string.IsNullOrEmpty(dataverseUrl))
            throw new InvalidOperationException("Dataverse:ServiceUrl configuration is required");

        // ADR-028 §24 (#3b): prefer Managed Identity when enabled; otherwise use the ordered credential
        // provider. This line used to read "The secret path is retained (do NOT remove API_CLIENT_SECRET)
        // until MI attribution is proven live" — stale since task 022 moved this class off the secret and
        // onto IConfidentialClientProvider. Corrected at task 033; API_CLIENT_SECRET is gone and this class
        // never read it directly in the first place.
        var useManagedIdentity = string.Equals(
            configuration["Graph:ManagedIdentity:Enabled"], "true", StringComparison.OrdinalIgnoreCase);

        // Build the ServiceClient FACTORY here (validating config, failing fast on missing values) but DEFER
        // the actual Dataverse CONNECT to first use via the Lazy below. Rationale (#3b/task-011): net10
        // ValidateOnBuild constructs singletons on the startup thread; an eager connect there aborted the
        // process (SIGABRT) because the MI token was acquired sync-over-async. Deferring keeps startup off the
        // network, and the MI token is acquired SYNCHRONOUSLY (credential.GetToken → completed Task) so there is
        // no async bridge on any connect/refresh.
        Func<ServiceClient> connectFactory;
        if (useManagedIdentity)
        {
            // ADR-028 A4: prefer the BFF's single shared credential. The fallback exists only for
            // direct-construction call sites that pass no credential.
            var credential = managedIdentityCredential ?? BuildFallbackManagedIdentityCredential(configuration, _logger);
            var instanceUri = new Uri(dataverseUrl);
            // Token scope = the Dataverse ENVIRONMENT ROOT authority (e.g. https://spaarkedev1.crm.dynamics.com/.default).
            // #3b root cause: the ServiceClient token-provider is invoked with the full SOAP endpoint URL
            // (".../XRMServices/2011/Organization.svc/web?SDKClientVersion=…") as its resourceUri — that is NOT a valid
            // AAD resource, and deriving the scope from it returned HTTP 400 (managed_identity_request_failed). Always
            // request the token for the environment authority, ignoring the path/query the provider is handed.
            var dataverseScope = instanceUri.GetLeftPart(UriPartial.Authority).TrimEnd('/') + "/.default";

            connectFactory = () =>
            {
                // The clientId is no longer resolved here — it is a property of the credential, which is
                // now supplied by the caller. Report the credential's SOURCE instead: which of the two
                // is in play is the fact worth having in a log when Dataverse auth misbehaves, and the
                // fallback logs the identity it resolved at construction time.
                _logger.LogInformation(
                    "Connecting Dataverse ServiceClient via Managed Identity ({CredentialSource}, scope {Scope})",
                    managedIdentityCredential is not null ? "injected shared credential" : "locally-built fallback",
                    dataverseScope);
                return new ServiceClient(
                    instanceUrl: instanceUri,
                    tokenProviderFunction: (string resourceUri) =>
                    {
                        // Ignore resourceUri (SOAP endpoint URL); request the env-authority scope. Synchronous
                        // GetToken (no async bridge); the credential caches tokens so refreshes are infrequent.
                        var token = credential.GetToken(
                            new TokenRequestContext(new[] { dataverseScope }), CancellationToken.None);
                        return Task.FromResult(token.Token);
                    },
                    useUniqueInstance: true);
            };
        }
        else
        {
            // auth-v4 task 022 (FR-B3): ordered credential selection replaces the
            // AuthType=ClientSecret connection string. Same app registration, same client-credentials
            // grant against the same environment-authority scope — only the credential that proves the
            // identity changes (MI-FIC → certificate → transitional secret).
            var tenantId = configuration["TENANT_ID"];
            var clientId = configuration["API_APP_ID"];

            if (string.IsNullOrEmpty(tenantId) || string.IsNullOrEmpty(clientId))
            {
                throw new InvalidOperationException(
                    "Dataverse authentication requires TENANT_ID and API_APP_ID configuration " +
                    "when Managed Identity is disabled (Graph:ManagedIdentity:Enabled=false).");
            }

            if (confidentialClients is null)
            {
                throw new InvalidOperationException(
                    "An IConfidentialClientProvider is required when Managed Identity is disabled " +
                    "(Graph:ManagedIdentity:Enabled=false). Inside the BFF it is registered by " +
                    "AuthorizationModule.AddCredentialSelection.");
            }

            var secretFreeCredential = new ConfidentialClientTokenCredential(confidentialClients, tenantId, clientId);
            var instanceUri = new Uri(dataverseUrl);
            // Same env-authority scope derivation as the MI branch, and for the same #3b reason: the
            // ServiceClient token provider is handed the full SOAP endpoint URL as its resourceUri,
            // which is not a valid AAD resource.
            var secretFreeScope = instanceUri.GetLeftPart(UriPartial.Authority).TrimEnd('/') + "/.default";

            connectFactory = () =>
            {
                _logger.LogInformation(
                    "Connecting Dataverse ServiceClient via the ordered credential provider (scope {Scope})",
                    secretFreeScope);
                return new ServiceClient(
                    instanceUrl: instanceUri,
                    tokenProviderFunction: (string resourceUri) =>
                    {
                        // Synchronous acquisition, exactly like the MI branch above — the #3b SIGABRT
                        // came from acquiring sync-over-async on the STARTUP thread under
                        // ValidateOnBuild, and that mitigation is untouched: the connect is still
                        // deferred behind the Lazy below, so this runs at first use on a request thread
                        // and at most once per token lifetime.
                        var token = secretFreeCredential.GetToken(
                            new TokenRequestContext(new[] { secretFreeScope }), CancellationToken.None);
                        return Task.FromResult(token.Token);
                    },
                    useUniqueInstance: true);
            };
        }

        _logger.LogInformation(
            "DataverseServiceClientImpl configured for {DataverseUrl} using {AuthMode} (connection deferred to first use)",
            dataverseUrl, useManagedIdentity ? "Managed Identity (ADR-028)" : "ClientSecret (local-dev fallback)");

        _lazyServiceClient = new Lazy<ServiceClient>(() =>
        {
            try
            {
                var client = connectFactory();
                if (!client.IsReady)
                {
                    var error = client.LastError ?? "Unknown error";
                    _logger.LogError("Failed to connect Dataverse ServiceClient: {Error}", error);
                    throw new InvalidOperationException($"Failed to connect to Dataverse: {error}");
                }

                // Task 014: only an instance configured with Dataverse:EnableAffinityCookie / Dataverse:MaxRetryCount changes the
                // SDK defaults.
                ApplyClientSettings(
                    enableAffinityCookie, maxRetryCount, on => client.EnableAffinityCookie = on, count => client.MaxRetryCount = count);
                _logger.LogInformation("Dataverse ServiceClient connected successfully to {OrgName} ({OrgId})",
                    client.ConnectedOrgFriendlyName, client.ConnectedOrgId);
                return client;
            }
            catch (Exception ex)
            {
                _logger.LogError(exception: ex, message: "Exception connecting Dataverse ServiceClient");
                throw;
            }
        }, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Builds the app-only managed-identity credential for call sites that inject none. Mirrors the
    /// contract of the BFF's <c>ManagedIdentityCredentialFactory</c>, which cannot be referenced from
    /// this base-layer library (FR-14).
    /// </summary>
    /// <remarks>
    /// This replaces an inline <c>new DefaultAzureCredential(...)</c> that had drifted from the shared
    /// factory in three ways. None of them fails loudly, which is why they survived:
    ///
    /// <list type="number">
    /// <item><b>Inverted precedence.</b> It read <c>ManagedIdentity:ClientId</c> BEFORE
    ///   <c>Graph:ManagedIdentity:ClientId</c>; the factory reads the canonical Spaarke-Auth-v2 key first
    ///   and treats the bare one as the legacy fallback. In an environment where both are set and differ,
    ///   Dataverse would authenticate as a DIFFERENT identity than Graph — the identity-conflation hazard
    ///   ADR-028 A4 exists to prevent, presenting as unexplained Dataverse-only authorization failures.</item>
    /// <item><b>Blank not normalised.</b> A bare <c>??</c> lets a present-but-EMPTY key (an App Service
    ///   setting cleared to blank, or <c>"ClientId": ""</c>) shadow a correctly-set canonical key and then
    ///   silently fall through to an unpinned credential — which on a host with several attached
    ///   identities fails with "Unable to load the proper Managed Identity".</item>
    /// <item><b>No tenant pinning.</b> The factory pins <c>TenantId</c> from
    ///   <c>AZURE_TENANT_ID</c>/<c>TENANT_ID</c> (tenant-isolation invariant I5 / FR-32) so the credential
    ///   cannot silently resolve to the MI host's default tenant. Today that is the same Spaarke tenant,
    ///   so this is a forcing function rather than a live bug — which is exactly why it needs to be in
    ///   place BEFORE a multi-tenant switch, not after.</item>
    /// </list>
    /// </remarks>
    private static TokenCredential BuildFallbackManagedIdentityCredential(
        IConfiguration configuration,
        ILogger logger)
    {
        // Canonical key first, legacy second, blank normalised to null at each step.
        var miClientId = configuration["Graph:ManagedIdentity:ClientId"];
        if (string.IsNullOrWhiteSpace(miClientId))
        {
            var legacy = configuration["ManagedIdentity:ClientId"];
            miClientId = string.IsNullOrWhiteSpace(legacy) ? null : legacy;
        }

        var tenantId = configuration["AZURE_TENANT_ID"] ?? configuration["TENANT_ID"];

        var options = new DefaultAzureCredentialOptions();
        if (!string.IsNullOrWhiteSpace(miClientId))
        {
            options.ManagedIdentityClientId = miClientId;
        }
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            options.TenantId = tenantId;
        }

        logger.LogInformation(
            "DataverseServiceClientImpl: no managed-identity credential was injected — built one locally " +
            "(UAMI clientId {ClientId}, tenant {TenantId}). Inside the BFF the shared " +
            "ManagedIdentityCredentialFactory credential is injected instead (ADR-028 A4).",
            miClientId ?? "(system-assigned)", tenantId ?? "(host default)");

        return new DefaultAzureCredential(options);
    }

    public async Task<string> CreateDocumentAsync(CreateDocumentRequest request, CancellationToken ct = default)
    {
        var document = new Entity("sprk_document");
        document["sprk_documentname"] = request.Name;

        // FR-02 (spaarkeai-word-add-in-r1 task 014): honour a caller-supplied primary key. The Office document
        // CREATE path pre-assigns the id so it can be stamped into the bytes it uploads before this row exists;
        // see CreateDocumentRequest.Id. Every other caller leaves Id null and Dataverse mints the key as before.
        if (request.Id is { } suppliedId && suppliedId != Guid.Empty)
        {
            document.Id = suppliedId;
        }

        if (!string.IsNullOrEmpty(request.Description))
            document["sprk_documentdescription"] = request.Description;

        // Ownership (spaarkeai-word-add-in-r1 task 080, owner decision 2026-09-22): assign the row to the
        // acting user's business-unit DEFAULT OWNER TEAM. owningbusinessunit then DERIVES from the team and
        // is never set directly.
        //
        // Until this, nothing set an owner here at all, so Dataverse defaulted it to the calling identity —
        // an application user, which lives in the ROOT business unit. Measured 2026-09-22: ALL 512 existing
        // sprk_document rows sit in root, with owningteam null on every one. Users sit in CHILD business
        // units and Dataverse Deep depth traverses DOWNWARD (own BU plus descendants), so a child-BU user
        // reaches none of them at any depth below Global — and Global re-opens findings F1 and F9.
        //
        // unified-access-control-r2 task 146 (#1034): every caller now resolves the team through the BFF's
        // IRecordOwnershipResolver (Office save + worker, POST /api/v1/documents), so a
        // missing owner is a programming error and REFUSES here, before any write — never the old "null keeps the
        // calling identity", which made the BFF application user own the document in the root business unit.
        if (request.OwningTeamId is not { } owningTeamId || owningTeamId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "CreateDocumentAsync requires CreateDocumentRequest.OwningTeamId (resolved by IRecordOwnershipResolver); "
                + "refusing to create an app-owned sprk_document (task 146).");
        }

        document["ownerid"] = new EntityReference("team", owningTeamId);

        // Task 146 c1-r1 (owner round 13 item 9): the person who asked — createdby is the application user here.
        RecordCreatorPersonColumn.StampIfKnown(document, request.CreatedByPersonId);

        // spaarkeai-word-add-in-r1 task 130 (#2126): the email link and the Restricted fallback, in this one write.
        StageDocumentCommunicationFields(document, request);

        // field-mapping-server-write-path-r1 task 030b (FR-18): the association, in this one write, never a follow-up update.
        StageDocumentAssociation(document, request);

        // spaarkeai-word-add-in-r1 task 155a: the rest of an email's filing (its sprk_related{type} records), in this same write.
        StageDocumentRelatedFiling(document, request);

        // field-mapping-server-write-path-r1 task 034: an attachment's parent link, in this same write.
        StageDocumentParent(document, request);

        // Task 030b: the SPE file pointer, in this same write.
        StageDocumentFilePointer(document, request);

        // spaarke-intake-pipeline-r1 task 015: the request an intake output is filed on and its standard stamp, in this same write.
        StageDocumentIntakeFields(document, request);

        // spaarkeai-word-add-in-r1 task 155g: an email document's classification (its archive flag or its source type), in this
        // same write.
        StageDocumentEmailClassification(document, request);

        // #4857: an email attachment's file and parent-email details, in this same write.
        StageDocumentAttachmentDetails(document, request);

        document["statuscode"] = new OptionSetValue(1); // Draft
        document["statecode"] = new OptionSetValue(0);  // Active

        // GitHub #3677: a document created on a person's behalf is also last changed by that person ("Modified by" is not empty on a
        // row that was only ever created). Same person as sprk_createdbyperson; a writer that acts for nobody stamps neither. Retried
        // once without the column when the environment does not have it yet (DocumentModifierPersonAvailability).
        var documentId = await ModifierColumn.RunAsync(
            includeModifierPerson =>
            {
                if (includeModifierPerson)
                    DocumentModifierPersonColumn.StampIfKnown(document, request.CreatedByPersonId);
                else
                    document.Attributes.Remove(DocumentModifierPersonColumn.LogicalName);
                return DocumentCalls.CreateAsync(document, ct);
            },
            _logger,
            usesColumn: request.CreatedByPersonId is { } creator && creator != Guid.Empty);
        _logger.LogInformation("Document created with ID: {DocumentId}", documentId);
        return documentId.ToString();
    }

    /// <summary>
    /// Stages <see cref="CreateDocumentRequest.RelatedCommunicationId"/> (the <c>sprk_relatedcommunication</c> lookup to
    /// <c>sprk_communication</c>) and <see cref="CreateDocumentRequest.AccessPermission"/> (the <c>sprk_accesspermission</c>
    /// choice) onto the document <see cref="CreateDocumentAsync"/> creates, so both are part of the ONE create write
    /// (spaarkeai-word-add-in-r1 task 130). An Access Permission goes with its <see cref="CreateDocumentRequest.AccessInheritanceRecord"/>
    /// (<c>sprk_accessinheritance</c>) in the same write (UAC-r2 task 189), and a value without one is refused. An unset value
    /// writes nothing. Pure (no I/O) so the mapping is assertable, as <see cref="StageAnalysisRegardingFields"/> is.
    /// </summary>
    /// <exception cref="InvalidOperationException">An Access Permission without its own-narrowing record.</exception>
    internal static void StageDocumentCommunicationFields(Entity document, CreateDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);

        if (request.RelatedCommunicationId is { } communicationId && communicationId != Guid.Empty)
            document[DocumentRelatedCommunicationColumn] = new EntityReference(CommunicationEntityName, communicationId);

        if (request.AccessPermission is { } accessPermission)
        {
            // Task 189: a value alone reads as inherited when it equals the parents' value, and is widened when they widen.
            if (string.IsNullOrWhiteSpace(request.AccessInheritanceRecord))
                throw new InvalidOperationException(
                    "A document's own Access Permission is created with its sprk_accessinheritance record in the same write (task 189).");

            document[AccessPermissionColumn] = new OptionSetValue(accessPermission);
            document[DocumentAccessInheritanceColumn] = request.AccessInheritanceRecord;
        }

        // ebilling-r1 task 095: the invoice-submission marker goes only with the own narrowing it records, in this one create.
        if (request.RestrictedBySubmission)
        {
            if (request.AccessPermission != RestrictedAccessPermission || string.IsNullOrWhiteSpace(request.AccessInheritanceRecord))
                throw new InvalidOperationException(
                    "The invoice-submission marker is created only with the document's own Restricted Access Permission and its record (task 095).");

            document[DocumentSubmissionMarkerColumn] = true;
        }
    }

    /// <summary>
    /// Stages <see cref="CreateDocumentRequest.Association"/> onto the document <see cref="CreateDocumentAsync"/> creates, as
    /// <c>[column] = EntityReference(target table, id)</c>, so the document is filed in its ONE create write
    /// (field-mapping-server-write-path-r1 task 030b). No association writes nothing. Pure (no I/O), as
    /// <see cref="StageDocumentCommunicationFields"/> is.
    /// </summary>
    /// <exception cref="InvalidOperationException">An association with an empty record id, or on a column that is not one of
    /// <see cref="DocumentAssociationMap"/>'s association columns with its verified target (refused before any write).</exception>
    internal static void StageDocumentAssociation(Entity document, CreateDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);

        if (request.Association is not { } association)
            return;

        if (association.RecordId == Guid.Empty)
            throw new InvalidOperationException("A document's association is created with the id of the record it is filed to (task 030b).");

        if (!DocumentAssociationMap.IsAssociationField(association.Field))
        {
            throw new InvalidOperationException(
                $"'{association.Field.LogicalName}' -> '{association.Field.TargetEntityLogicalName}' is not a document association column; "
                + "a create's association is set through DocumentAssociationMap.TryApply (task 030b).");
        }

        document[association.Field.LogicalName] =
            new EntityReference(association.Field.TargetEntityLogicalName, association.RecordId);
    }

    /// <summary>
    /// Stages <see cref="CreateDocumentRequest.RelatedFiling"/> onto the document <see cref="CreateDocumentAsync"/> creates, each as
    /// <c>[column] = EntityReference(target table, id)</c>, so an email document takes its communication's whole filing in the ONE
    /// create write (spaarkeai-word-add-in-r1 task 155a). No related filing writes nothing. Pure (no I/O), as
    /// <see cref="StageDocumentAssociation"/> is.
    /// </summary>
    /// <exception cref="InvalidOperationException">A bind with an empty record id, on a column that is not one of
    /// <see cref="EmailDocumentFilingMap.RelatedFields"/> with its verified target, named twice, or already held by
    /// <see cref="CreateDocumentRequest.Association"/> (refused before any write).</exception>
    internal static void StageDocumentRelatedFiling(Entity document, CreateDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);

        if (request.RelatedFiling is not { Count: > 0 } binds)
            return;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (request.Association is { } association)
            seen.Add(association.Field.LogicalName);

        foreach (var bind in binds)
        {
            if (bind.RecordId == Guid.Empty)
                throw new InvalidOperationException("A document's related filing is created with the id of each record it is filed to (task 155a).");

            if (!EmailDocumentFilingMap.IsRelatedField(bind.Field))
            {
                throw new InvalidOperationException(
                    $"'{bind.Field.LogicalName}' -> '{bind.Field.TargetEntityLogicalName}' is not a related filing column; "
                    + "a create's related filing is set through EmailDocumentFilingMap.TryApply (task 155a).");
            }

            if (!seen.Add(bind.Field.LogicalName))
            {
                throw new InvalidOperationException(
                    $"'{bind.Field.LogicalName}' is named twice in a document's create (its association or its related filing; task 155a).");
            }

            document[bind.Field.LogicalName] = new EntityReference(bind.Field.TargetEntityLogicalName, bind.RecordId);
        }
    }

    /// <summary>
    /// Stages <see cref="CreateDocumentRequest.ParentDocumentLookup"/> onto the document <see cref="CreateDocumentAsync"/> creates,
    /// as <c>sprk_parentdocument = EntityReference(sprk_document, id)</c> (field-mapping-server-write-path-r1 task 034). No parent
    /// writes nothing. Pure (no I/O), as <see cref="StageDocumentAssociation"/> is.
    /// </summary>
    /// <exception cref="InvalidOperationException">A parent link with an empty id (refused before any write).</exception>
    internal static void StageDocumentParent(Entity document, CreateDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);

        if (request.ParentDocumentLookup is not { } parentId)
            return;

        if (parentId == Guid.Empty)
            throw new InvalidOperationException("A document's parent link is created with the id of its parent document (task 034).");

        document["sprk_parentdocument"] = new EntityReference("sprk_document", parentId);
    }

    /// <summary>
    /// Stages <see cref="CreateDocumentRequest.FilePointer"/> onto the document <see cref="CreateDocumentAsync"/> creates:
    /// <c>sprk_graphdriveid</c>, <c>sprk_graphitemid</c> with its bound copy, and <c>sprk_filepath</c> when a URL is known, so the
    /// pointer is part of the ONE create write (task 030b). No pointer writes nothing. Pure (no I/O), as
    /// <see cref="StageDocumentAssociation"/> is.
    /// </summary>
    /// <exception cref="InvalidOperationException">A pointer without its drive or item id (refused before any write).</exception>
    internal static void StageDocumentFilePointer(Entity document, CreateDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);

        if (request.FilePointer is not { } pointer)
            return;

        if (string.IsNullOrWhiteSpace(pointer.DriveId) || string.IsNullOrWhiteSpace(pointer.ItemId))
            throw new InvalidOperationException("A document's file pointer is created with both its drive id and its item id (task 030b).");

        document["sprk_graphdriveid"] = pointer.DriveId;
        document["sprk_graphitemid"] = pointer.ItemId;
        // Task 171 round 72 (F4): the field-secured copy the pointer check compares — same write, same value.
        document[DocumentPointerBinding.BoundItemIdColumn] = pointer.ItemId;
        if (!string.IsNullOrEmpty(pointer.WebUrl))
            document["sprk_filepath"] = pointer.WebUrl;
    }

    /// <summary>
    /// Stages <see cref="CreateDocumentRequest.RelatedServiceRequestId"/> (<c>sprk_relatedservicerequest</c>, the lookup to
    /// <c>sprk_servicerequest</c>) and <see cref="CreateDocumentRequest.SourceStandard"/> (<c>sprk_sourcestandard</c>) onto the
    /// document <see cref="CreateDocumentAsync"/> creates, so an intake output is filed on its request and stamped in the ONE
    /// create write (spaarke-intake-pipeline-r1 task 015). Unset values write nothing. Pure (no I/O), as
    /// <see cref="StageDocumentFilePointer"/> is.
    /// </summary>
    /// <exception cref="InvalidOperationException">An empty request id (refused before any write).</exception>
    internal static void StageDocumentIntakeFields(Entity document, CreateDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);

        if (request.RelatedServiceRequestId is { } requestId)
        {
            if (requestId == Guid.Empty)
                throw new InvalidOperationException("A document is filed on a service request by that request's id (task 015).");

            document[DocumentRelatedServiceRequestColumn] = new EntityReference(ServiceRequestEntityName, requestId);
        }

        if (!string.IsNullOrWhiteSpace(request.SourceStandard))
            document[SourceStandardColumn] = request.SourceStandard;
    }

    /// <summary>
    /// Stages <see cref="CreateDocumentRequest.IsEmailArchive"/> (<c>sprk_isemailarchive</c>) and
    /// <see cref="CreateDocumentRequest.SourceType"/> (<c>sprk_sourcetype</c>, a choice) onto the document
    /// <see cref="CreateDocumentAsync"/> creates, so an email document is classified in the ONE create write
    /// (spaarkeai-word-add-in-r1 task 155g). Unset values write nothing. Pure (no I/O), as
    /// <see cref="StageDocumentIntakeFields"/> is.
    /// </summary>
    internal static void StageDocumentEmailClassification(Entity document, CreateDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);

        if (request.IsEmailArchive is { } isEmailArchive)
            document[DocumentIsEmailArchiveColumn] = isEmailArchive;

        if (request.SourceType is { } sourceType)
            document[DocumentSourceTypeColumn] = new OptionSetValue(sourceType);
    }

    /// <summary>
    /// Stages <see cref="CreateDocumentRequest.AttachmentDetails"/> onto the document <see cref="CreateDocumentAsync"/> creates, so an
    /// email attachment's document is complete from its ONE create write (#4857). None writes nothing. Pure (no I/O).
    /// </summary>
    internal static void StageDocumentAttachmentDetails(Entity document, CreateDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);

        if (request.AttachmentDetails is not { } details)
            return;

        document["sprk_hasfile"] = true;
        document["sprk_filename"] = details.FileName;
        document["sprk_filesize"] = (int)details.FileSize; // Whole Number (int)
        document["sprk_documenttype"] = new OptionSetValue(details.DocumentType);
        document["sprk_relationshiptype"] = new OptionSetValue(details.RelationshipType);

        // A received email may declare any type and any extension: one the column cannot hold is left out, never a reason to lose the
        // attachment.
        if (details.MimeType is { Length: <= MimeTypeColumnLength } mimeType)
            document["sprk_mimetype"] = mimeType;
        if (details.FileType is { Length: <= FileTypeColumnLength } fileType)
            document["sprk_filetype"] = fileType;
        if (details.ParentFileName is not null)
            document["sprk_parentfilename"] = details.ParentFileName;
        if (details.ParentGraphItemId is not null)
            document["sprk_parentgraphitemid"] = details.ParentGraphItemId;
        if (details.ConversationIndex is not null)
            document["sprk_emailconversationindex"] = details.ConversationIndex;
        if (details.ParentMessageId is not null)
            document["sprk_emailparentid"] = details.ParentMessageId;
    }

    private const int MimeTypeColumnLength = 100;
    private const int FileTypeColumnLength = 10;

    // Task 155g (spaarkeai-word-add-in-r1): an email document's classification columns. The SDK writes by LOGICAL name.
    private const string DocumentIsEmailArchiveColumn = "sprk_isemailarchive";
    private const string DocumentSourceTypeColumn = "sprk_sourcetype";

    // Task 015 (spaarke-intake-pipeline-r1): sprk_document.sprk_relatedservicerequest → sprk_servicerequest (DocumentLinkFields) and
    // the standard stamp (scripts/Add-IntakeSourceStandardColumns.ps1). The SDK writes by LOGICAL name.
    private const string DocumentRelatedServiceRequestColumn = "sprk_relatedservicerequest";
    private const string ServiceRequestEntityName = "sprk_servicerequest";
    private const string SourceStandardColumn = "sprk_sourcestandard";

    // Task 130: sprk_document.sprk_relatedcommunication → sprk_communication (DocumentLinkFields), and the document's own
    // Access Permission (docs/data-model/child-access-permission.md). The SDK writes by LOGICAL name.
    private const string DocumentRelatedCommunicationColumn = "sprk_relatedcommunication";
    private const string CommunicationEntityName = "sprk_communication";
    private const string AccessPermissionColumn = "sprk_accesspermission";
    private const string DocumentAccessInheritanceColumn = "sprk_accessinheritance";

    // ebilling-r1 task 095: the submission marker (task 088, InheritedAccessPermission.SubmissionMarkerColumn in the BFF).
    private const string DocumentSubmissionMarkerColumn = "sprk_restrictedbysubmission";

    // sprk_accesspermission "Restricted" (InheritedAccessPermission.Restricted in the BFF; docs/data-model/child-access-permission.md).
    private const int RestrictedAccessPermission = 100000002;

    /// <summary>
    /// The columns <see cref="GetDocumentAsync"/> selects: the document fields below, then <paramref name="guardColumns"/> (the
    /// MigrationGuard columns this environment has: <see cref="LandingColumnProbe"/>). Internal so a test pins the set.
    /// </summary>
    internal static string[] DocumentReadColumns(IEnumerable<string> guardColumns) =>
    [
        // Base document fields (MapToDocumentEntity)
        "sprk_documentname", "sprk_documentdescription", "sprk_containerid",
        "sprk_hasfile", "sprk_filename", "sprk_filesize", "sprk_mimetype",
        "sprk_graphitemid", "sprk_graphdriveid", "statuscode", "createdon", "modifiedon",
        // Document Profile fields (task 021 / FR-07) — populated by AI via
        // DocumentProfileFieldMapper + written by CreateDocumentAsync below. Previously
        // selected nowhere: DocumentEntity already modeled Summary/Tldr/Keywords/
        // DocumentType as properties, but no caller of GetDocumentAsync ever selected or
        // mapped the underlying columns, so the pane-facing GET this task extends
        // (/api/v1/documents/{id}) always returned them null. sprk_filesummarystatus is
        // new (DocumentEntity.SummaryStatus, added task 021).
        "sprk_filesummary", "sprk_filetldr", "sprk_filekeywords", "sprk_filesummarystatus",
        "sprk_documenttype",
        // Email fields (MapToDocumentEntityWithEmailFields)
        "sprk_emailsubject", "sprk_emailfrom", "sprk_emailto", "sprk_emailcc",
        "sprk_emaildate", "sprk_emailbody", "sprk_isemailarchive", "sprk_parentdocument",
        // Lookup fields (MapToDocumentEntityWithLookups)
        "sprk_matter", "sprk_project", "sprk_invoice", "sprk_emailconversationindex",
        // Search index tracking (multi-container-multi-index-r1 + R3 FR-3H3.2 dual-write) — required by
        // VisualizationService to bind the correct SearchClient for Find Similar.
        // Legacy sprk_searchindexed + sprk_searchindexedon preserved per spec line 366; new
        // sprk_searchindex{queued,completed}on are the canonical lifecycle markers post-R3.
        "sprk_searchindexed", "sprk_searchindexname", "sprk_searchindexedon",
        "sprk_searchindexqueuedon", "sprk_searchindexcompletedon",
        .. guardColumns,
    ];

    public async Task<DocumentEntity?> GetDocumentAsync(string id, CancellationToken ct = default)
    {
        _logger.LogDebug("GetDocumentAsync called for ID: {Id}", id);

        try
        {
            // Explicit column selection: only retrieve fields used by MapToDocumentEntityWithLookups
            // This reduces payload by 60-80% compared to ColumnSet(true) which returns 30-60+ columns
            // Data onboarding task 016 (FR-19): the landing batch and "content not migrated" (task 012's columns), so the
            // document profile and index pipeline asks MigrationGuard from the row it already reads. Selected only where the
            // environment has them (a one-time metadata probe): where task 012 is not applied the read still works and the
            // guard sees "no batch".
            var guardColumns = await LandingProbe.PresentAsync(
                MigrationGuard.DocumentTable, MigrationGuard.ColumnsFor(MigrationGuard.DocumentTable), ct);
            var entity = await DocumentCalls.RetrieveAsync(
                "sprk_document",
                Guid.Parse(id),
                new ColumnSet(DocumentReadColumns(guardColumns)),
                ct);

            if (entity == null)
            {
                _logger.LogWarning("GetDocumentAsync: Entity not found for ID: {Id}", id);
                return null;
            }

            _logger.LogDebug("GetDocumentAsync: Found entity with {AttrCount} attributes", entity.Attributes.Count);

            // Use the full mapping method that includes email and lookup fields (safely handles missing fields)
            return MapToDocumentEntityWithLookups(entity);
        }
        catch (Exception ex) when (IsRecordNotFound(ex))
        {
            // A document that no longer exists is an answer (null), not a fault: search results can still name a deleted document.
            _logger.LogDebug("GetDocumentAsync: Document {Id} does not exist in Dataverse.", id);
            return null;
        }
        catch (Exception ex)
        {
            // Log the full error details to help diagnose attribute/field issues
            _logger.LogError(ex, "GetDocumentAsync: Error retrieving document {Id}. Message: {Message}", id, ex.Message);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DocumentEntity>> GetDocumentSearchDetailsAsync(
        IReadOnlyCollection<Guid> documentIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        var ids = documentIds.Where(id => id != Guid.Empty).Distinct().Select(id => (object)id).ToArray();
        if (ids.Length == 0)
        {
            return Array.Empty<DocumentEntity>();
        }

        // A fault that says sprk_modifiedbyperson does not exist (BFF deployed before the schema script) is retried once without the
        // column, so the page still gets its names, sizes and summaries; any other fault propagates.
        var results = await ModifierColumn.RunAsync(
            includeModifierPerson => DocumentCalls.RetrieveMultipleAsync(BuildDocumentSearchDetailsQuery(ids, includeModifierPerson), ct),
            _logger);
        return results.Entities.Select(MapToDocumentEntity).ToList();
    }

    /// <summary>
    /// The query of <see cref="GetDocumentSearchDetailsAsync"/>: one query for the page instead of one Retrieve per result
    /// (#3500). Only the columns a search result shows; no statecode filter, so an inactive document reads the same as through
    /// <see cref="GetDocumentAsync"/>. Internal and pure (InternalsVisibleTo the BFF tests): the column set is pinned without a
    /// Dataverse connection.
    /// </summary>
    internal static QueryExpression BuildDocumentSearchDetailsQuery(IReadOnlyCollection<object> ids, bool includeModifierPerson = true)
    {
        var query = new QueryExpression("sprk_document")
        {
            // "Created by" is sprk_createdbyperson, never createdby: the BFF writes documents app-only, so createdby holds its
            // application user, not a person (GitHub #3677). "Modified by" is modifiedby when that user is a person, else
            // sprk_modifiedbyperson (see AddModifierLink / ModifierName); never modifiedonbehalfby / createdonbehalfby.
            ColumnSet = new ColumnSet(
                "sprk_documentname", "createdon", "modifiedon", RecordCreatorPersonColumn.LogicalName,
                "modifiedby",
                "sprk_filesize", "sprk_filesummary", "sprk_filetldr", "sprk_graphdriveid", "sprk_graphitemid"),
            TopCount = ids.Count,
        };
        // Left out while the column does not exist in the environment (DocumentModifierPersonAvailability).
        if (includeModifierPerson)
            query.ColumnSet.AddColumn(DocumentModifierPersonColumn.LogicalName);
        AddModifierLink(query);
        query.Criteria.Conditions.Add(new ConditionExpression("sprk_documentid", ConditionOperator.In, ids.ToArray()));
        return query;
    }

    /// <summary>The alias of the <c>modifiedby</c> user link of <see cref="AddModifierLink"/>.</summary>
    internal const string ModifierLinkAlias = "modifier";

    /// <summary>
    /// Joins the <c>modifiedby</c> user (left outer) so the SAME round trip says whether that user is a person: an application
    /// user has an <c>applicationid</c>, a person has none (GitHub #3677). Dataverse omits a null column from the row, so
    /// <c>systemuserid</c> is selected too — it is how <see cref="ModifierName"/> tells "joined, applicationid empty" (a person)
    /// from "no link row".
    /// </summary>
    internal static void AddModifierLink(QueryExpression query)
    {
        var link = query.AddLink("systemuser", "modifiedby", "systemuserid", JoinOperator.LeftOuter);
        link.EntityAlias = ModifierLinkAlias;
        // accessmode: SYSTEM and the other non-interactive accounts have no applicationid either (SystemUserPerson).
        link.Columns = new ColumnSet("systemuserid", "applicationid", "accessmode", "fullname");
    }

    public async Task<AnalysisEntity?> GetAnalysisAsync(string id, CancellationToken ct = default)
    {
        // task 064 (ADR-040 Path A, spec §13.5 / FR-22): sprk_chathistory is no longer selected —
        // AnalysisDocumentLoader.GetOrReloadFromDataverseAsync (the last reader) was repointed to
        // rely on Cosmos as the transcript store-of-record. sprk_analysis is anchor + outputs only.
        var entity = await _serviceClient.RetrieveAsync(
            "sprk_analysis",
            Guid.Parse(id),
            new ColumnSet("sprk_name", "sprk_workingdocument",
                         "statuscode", "createdon", "modifiedon", "sprk_documentid"),
            ct);

        if (entity == null)
            return null;

        return new AnalysisEntity
        {
            Id = entity.Id,
            Name = entity.GetAttributeValue<string>("sprk_name"),
            DocumentId = entity.GetAttributeValue<EntityReference>("sprk_documentid")?.Id ?? Guid.Empty,
            WorkingDocument = entity.GetAttributeValue<string>("sprk_workingdocument"),
            StatusCode = entity.GetAttributeValue<OptionSetValue>("statuscode")?.Value ?? 0,
            CreatedOn = entity.GetAttributeValue<DateTime>("createdon"),
            ModifiedOn = entity.GetAttributeValue<DateTime>("modifiedon")
        };
    }

    public async Task<AnalysisActionEntity?> GetAnalysisActionAsync(string id, CancellationToken ct = default)
    {
        var entity = await _serviceClient.RetrieveAsync(
            "sprk_analysisaction",
            Guid.Parse(id),
            new ColumnSet("sprk_name", "sprk_description", "sprk_systemprompt", "sprk_sortorder"),
            ct);

        if (entity == null)
            return null;

        return new AnalysisActionEntity
        {
            Id = entity.Id,
            Name = entity.GetAttributeValue<string>("sprk_name"),
            Description = entity.GetAttributeValue<string>("sprk_description"),
            SystemPrompt = entity.GetAttributeValue<string>("sprk_systemprompt"),
            SortOrder = entity.GetAttributeValue<int?>("sprk_sortorder") ?? 0
        };
    }

    public Task<Guid> CreateAnalysisAsync(Guid? documentId, string? name = null, Guid? playbookId = null, AnalysisRegardingTarget? regarding = null, Guid? owningTeamId = null, Guid? createdByPersonId = null, CancellationToken ct = default) =>
        CreateAnalysisAsync(new AnalysisCreateRequest
        {
            DocumentId = documentId,
            Name = name,
            PlaybookId = playbookId,
            Regarding = regarding,
            OwningTeamId = owningTeamId,
            CreatedByPersonId = createdByPersonId,
        }, ct);

    public async Task<Guid> CreateAnalysisAsync(AnalysisCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var analysis = await BuildAnalysisForCreateAsync(
            request,
            QueryRecordTypeRefAsync,
            (entity, id, columns, token) => _serviceClient.RetrieveAsync(entity, id, new ColumnSet(columns), token),
            _logger,
            ct);

        var analysisId = await _serviceClient.CreateAsync(analysis, ct);
        _logger.LogInformation(
            "[DATAVERSE] Created analysis {AnalysisId} (document={DocumentId}, playbook={PlaybookId}, regarding={Regarding})",
            analysisId, request.DocumentId, request.PlaybookId,
            request.Regarding is { } regarding ? $"{regarding.EntityLogicalName}:{regarding.RecordId}"
                : request.RegardingServiceRequestId is { } serviceRequest ? $"{ServiceRequestEntityName}:{serviceRequest}" : "(none)");
        return analysisId;
    }

    /// <summary>
    /// The <c>sprk_analysis</c> row <see cref="CreateAnalysisAsync(AnalysisCreateRequest, CancellationToken)"/> creates, with its
    /// two display reads passed in (as <see cref="PopulateAnalysisRegardingAsync(Entity, AnalysisRegardingTarget, Func{string, CancellationToken, Task{Entity?}}, Func{string, Guid, string[], CancellationToken, Task{Entity}}, ILogger, CancellationToken)"/>),
    /// so the whole create is testable without a live <see cref="ServiceClient"/> (spaarke-intake-pipeline-r1 task 015). Every
    /// refusal is thrown before any read.
    /// </summary>
    internal static async Task<Entity> BuildAnalysisForCreateAsync(
        AnalysisCreateRequest request,
        Func<string, CancellationToken, Task<Entity?>> readRecordTypeRef,
        Func<string, Guid, string[], CancellationToken, Task<Entity>> retrieve,
        ILogger logger,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var documentId = request.DocumentId;
        var regarding = request.Regarding;

        // FR-D9: at least one anchor is required — a source document OR a regarding (matter/project)
        // target. A document-less analysis is valid ONLY when a regarding target makes it discoverable.
        // Task 015: a regarding service request is such a target too.
        if ((documentId is null || documentId.Value == Guid.Empty) && regarding is null && request.RegardingServiceRequestId is null)
        {
            throw new ArgumentException(
                "CreateAnalysisAsync requires either a documentId or a regarding target (FR-D9).", nameof(documentId));
        }

        // unified-access-control-r2 task 146: the owner is resolved upstream and its absence REFUSES — before any
        // write — rather than leaving the BFF application user owning an analysis of a secure document in root.
        if (request.OwningTeamId is not { } teamId || teamId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "CreateAnalysisAsync requires the owning team resolved by IRecordOwnershipResolver; refusing to create "
                + "an app-owned sprk_analysis (task 146).");
        }

        // Task 015: one regarding set per row (the denormalized fields name one record).
        if (request.RegardingServiceRequestId is { } serviceRequestId && (regarding is not null || serviceRequestId == Guid.Empty))
        {
            throw new ArgumentException(
                "A regarding service request is a non-empty id, and is not combined with another regarding target (task 015).",
                nameof(request));
        }

        var analysis = new Entity("sprk_analysis")
        {
            ["sprk_name"] = request.Name ?? $"Analysis {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}",
            ["statuscode"] = new OptionSetValue(1), // Active
            ["ownerid"] = new EntityReference("team", teamId),
        };

        // Task 015: a caller-fixed primary key (a deterministic id); every positional caller leaves it null.
        if (request.Id is { } fixedId && fixedId != Guid.Empty)
        {
            analysis.Id = fixedId;
        }

        // Task 146 c1-r1 (owner round 13 item 9): the person who asked — createdby is the application user here.
        RecordCreatorPersonColumn.StampIfKnown(analysis, request.CreatedByPersonId);

        // Document anchor is now optional (FR-D9). Only bind when supplied.
        if (documentId is { } docId && docId != Guid.Empty)
        {
            analysis["sprk_documentid"] = new EntityReference("sprk_document", docId);
        }

        // Set playbook lookup if provided
        if (request.PlaybookId.HasValue)
        {
            analysis["sprk_playbook"] = new EntityReference("sprk_analysisplaybook", request.PlaybookId.Value);
        }

        // Task 015: the standard the analysis was produced against (scripts/Add-IntakeSourceStandardColumns.ps1).
        if (!string.IsNullOrWhiteSpace(request.SourceStandard))
        {
            analysis[SourceStandardColumn] = request.SourceStandard;
        }

        // FR-D9 (ADR-024): write the polymorphic regarding field-set when a target was supplied. Uses the
        // SDK EntityReference path (the SDK resolves nav-props by attribute name — no @odata.bind casing
        // risk) and mirrors IncomingAssociationResolver's denormalized-field write exactly.
        if (regarding is not null)
        {
            await PopulateAnalysisRegardingAsync(analysis, regarding, readRecordTypeRef, retrieve, logger, ct);
        }
        else if (request.RegardingServiceRequestId is { } requestId)
        {
            // Task 015: the same field set on the service-request lookup (sprk_analysis.sprk_regardingservicerequest).
            await PopulateAnalysisRegardingAsync(
                analysis, new AnalysisRegardingTarget(ServiceRequestEntityName, requestId, null), AnalysisRegardingServiceRequestColumn,
                readRecordTypeRef, retrieve, logger, ct);
        }

        return analysis;
    }

    // Task 015: sprk_analysis.sprk_regardingservicerequest → sprk_servicerequest (the solution's sprk_analysis Entity.xml).
    private const string AnalysisRegardingServiceRequestColumn = "sprk_regardingservicerequest";

    /// <summary>
    /// Resolves the denormalized regarding values (true name + reference number from the target record,
    /// and the <c>sprk_recordtype_ref</c> id) via Dataverse I/O, then stages the ADR-024 regarding
    /// field-set on a not-yet-created <c>sprk_analysis</c> payload (FR-D9) by delegating to the pure
    /// <see cref="StageAnalysisRegardingFields"/>. Reading the true name/number is deliberate — for a
    /// matter the picker's primary-name column is the NUMBER (SRFR-052), so the denormalized name must
    /// come from the target record. Resolver-lookup failures are non-fatal (they are for display); the
    /// entity-specific lookup that drives the Analyses subgrid is always staged.
    /// </summary>
    /// <remarks>Its two Dataverse reads are passed in (task 097 round 10), so the I/O path is testable without a live
    /// <see cref="ServiceClient"/>; <see cref="CreateAnalysisAsync(AnalysisCreateRequest, CancellationToken)"/> passes the
    /// service client's.</remarks>
    internal static Task PopulateAnalysisRegardingAsync(
        Entity analysis,
        AnalysisRegardingTarget target,
        Func<string, CancellationToken, Task<Entity?>> readRecordTypeRef,
        Func<string, Guid, string[], CancellationToken, Task<Entity>> retrieve,
        ILogger logger,
        CancellationToken ct) =>
        PopulateAnalysisRegardingAsync(
            analysis, target, RegardingRecordType.GetRegardingLookupFieldByEntity(target.EntityLogicalName),
            readRecordTypeRef, retrieve, logger, ct);

    /// <summary>
    /// <see cref="PopulateAnalysisRegardingAsync(Entity, AnalysisRegardingTarget, Func{string, CancellationToken, Task{Entity?}}, Func{string, Guid, string[], CancellationToken, Task{Entity}}, ILogger, CancellationToken)"/>
    /// on a named lookup column: the matter / project map's column, or (task 015) the service-request column. A null column is an
    /// unsupported target and throws before any I/O.
    /// </summary>
    private static async Task PopulateAnalysisRegardingAsync(
        Entity analysis,
        AnalysisRegardingTarget target,
        string? lookupField,
        Func<string, CancellationToken, Task<Entity?>> readRecordTypeRef,
        Func<string, Guid, string[], CancellationToken, Task<Entity>> retrieve,
        ILogger logger,
        CancellationToken ct)
    {
        var entityLogicalName = target.EntityLogicalName;

        // Fail fast on an unsupported target BEFORE any I/O (the stager validates again as defense-in-depth).
        if (lookupField is null)
        {
            throw new ArgumentException(
                $"Unsupported regarding entity type '{entityLogicalName}' for sprk_analysis (expected sprk_matter or sprk_project).",
                nameof(target));
        }

        var (resolvedName, resolvedNumber, recordTypeRefId, recordTypeRefName) = await ResolveAnalysisRegardingValuesAsync(
            entityLogicalName, target.RecordId, readRecordTypeRef, retrieve, logger, ct);

        StageAnalysisRegardingFields(analysis, lookupField, target, resolvedName, resolvedNumber, recordTypeRefId, recordTypeRefName);
    }

    /// <summary>
    /// The denormalized regarding values for an analysis target: the record's true name + reference number and the
    /// <c>sprk_recordtype_ref</c> row. Every read is display-only and non-fatal, and each is guarded on its OWN
    /// (task 097 round 10): a catalog fault costs the number and the record-type lookup, never the name; a catalog
    /// that names a column the record lacks faults the combined read, so the name is read again on its own. The two
    /// reads are passed in by the caller.
    /// </summary>
    private static async Task<(string? Name, string? Number, Guid? RecordTypeRefId, string? RecordTypeRefName)>
        ResolveAnalysisRegardingValuesAsync(
            string entityLogicalName,
            Guid recordId,
            Func<string, CancellationToken, Task<Entity?>> readRecordTypeRef,
            Func<string, Guid, string[], CancellationToken, Task<Entity>> retrieve,
            ILogger logger,
            CancellationToken ct)
    {
        // The catalog row names the reference-number column (task 097 round 9 — never a hard-coded map).
        Entity? recordTypeRef = null;
        try
        {
            recordTypeRef = await readRecordTypeRef(entityLogicalName, ct);
            if (recordTypeRef is null)
                logger.LogWarning("No sprk_recordtype_ref found for {Entity}; sprk_regardingrecordtype left unset.", entityLogicalName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "sprk_recordtype_ref read failed for {Entity}; the regarding number and record type are left unset.",
                entityLogicalName);
        }

        var nameField = RegardingRecordType.GetPrimaryNameField(entityLogicalName);
        var numberField = RegardingRecordType.RecordNumberFieldOf(recordTypeRef);
        string? name = null;
        string? number = null;
        if (nameField is not null || numberField is not null)
        {
            try
            {
                var record = await retrieve(
                    entityLogicalName, recordId, new[] { nameField, numberField }.OfType<string>().ToArray(), ct);
                if (nameField is not null) name = record.GetAttributeValue<string>(nameField);
                if (numberField is not null) number = record.GetAttributeValue<string>(numberField);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (nameField is not null && numberField is not null)
                {
                    logger.LogWarning(ex,
                        "Name+number read failed for {Entity} {Id} (number column '{NumberField}'); retrying the name alone.",
                        entityLogicalName, recordId, numberField);
                    try
                    {
                        name = (await retrieve(entityLogicalName, recordId, new[] { nameField }, ct))
                            .GetAttributeValue<string>(nameField);
                    }
                    catch (Exception retry) when (retry is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        logger.LogDebug(retry, "Regarding name retrieve failed for {Entity} {Id}", entityLogicalName, recordId);
                    }
                }
                else
                {
                    logger.LogDebug(ex, "Regarding name/number retrieve failed for {Entity} {Id}", entityLogicalName, recordId);
                }
            }
        }

        return (name, number, recordTypeRef?.Id, recordTypeRef?.GetAttributeValue<string>("sprk_recorddisplayname"));
    }

    /// <summary>
    /// Pure (no-I/O) stager for the ADR-024 polymorphic <c>regarding</c> field-set on an
    /// <c>sprk_analysis</c> payload (FR-D9). Given a matter/project target plus the already-resolved
    /// display name / reference number / <c>sprk_recordtype_ref</c> id, writes the entity-specific
    /// lookup (the load-bearing field for the Analyses-tab subgrid) plus the denormalized resolver
    /// fields.
    ///
    /// <para><b>Reduced field-set — no <c>sprk_regardingrecordurl</c>.</b> Unlike <c>sprk_event</c> /
    /// <c>sprk_todo</c> / <c>sprk_communication</c>, the <c>sprk_analysis</c> entity does NOT carry a
    /// <c>sprk_regardingrecordurl</c> attribute (confirmed against the MCP-verified projection in
    /// <c>sprkAnalysis.ts</c> <c>ISprkAnalysisRecord</c> / <c>SPRK_ANALYSIS_SELECT</c>, which include the
    /// other 4 resolver fields but omit url). Staging url would make <c>ServiceClient.CreateAsync</c>
    /// throw and 500 every regarding promotion — so it is intentionally NOT written. <c>sprk_analysis</c>
    /// carries a REDUCED ADR-024 resolver set: recordtype + id + name + number + the entity-specific
    /// lookup.</para>
    ///
    /// <para>Exposed <c>public static</c> for direct testability (no ServiceClient needed) per the
    /// <c>TodoRegardingBuilder.ApplyResolverFieldsAsync</c> precedent — avoids the tests/CLAUDE.md B8
    /// ban on internal/reflection tests.</para>
    /// </summary>
    public static void StageAnalysisRegardingFields(
        Entity analysis,
        AnalysisRegardingTarget target,
        string? resolvedName,
        string? resolvedNumber,
        Guid? recordTypeRefId,
        string? recordTypeRefName)
    {
        var lookupField = RegardingRecordType.GetRegardingLookupFieldByEntity(target.EntityLogicalName)
            ?? throw new ArgumentException(
                $"Unsupported regarding entity type '{target.EntityLogicalName}' for sprk_analysis (expected sprk_matter or sprk_project).",
                nameof(target));

        StageAnalysisRegardingFields(analysis, lookupField, target, resolvedName, resolvedNumber, recordTypeRefId, recordTypeRefName);
    }

    /// <summary>The field set on a named lookup column (the matter / project map's, or task 015's service-request column).</summary>
    private static void StageAnalysisRegardingFields(
        Entity analysis,
        string lookupField,
        AnalysisRegardingTarget target,
        string? resolvedName,
        string? resolvedNumber,
        Guid? recordTypeRefId,
        string? recordTypeRefName)
    {
        // Entity-specific lookup — the load-bearing field for the Analyses-tab subgrid relationship.
        analysis[lookupField] = new EntityReference(target.EntityLogicalName, target.RecordId);

        var cleanId = target.RecordId.ToString("D").ToLowerInvariant();
        analysis["sprk_regardingrecordid"] = cleanId;

        // True name from the target record wins; fall back to the picker-provided name (SRFR-052).
        analysis["sprk_regardingrecordname"] =
            !string.IsNullOrWhiteSpace(resolvedName) ? resolvedName! : (target.RecordName ?? string.Empty);

        // Reference number only when the entity has one and it is populated (graceful-blank otherwise).
        if (!string.IsNullOrWhiteSpace(resolvedNumber))
            analysis["sprk_regardingrecordnumber"] = resolvedNumber!;

        // sprk_regardingrecordtype (Lookup → sprk_recordtype_ref).
        if (recordTypeRefId is { } rtId)
            analysis["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", rtId) { Name = recordTypeRefName };

        // sprk_regardingrecordurl intentionally NOT written — see remarks (not a deployed attribute on sprk_analysis).
    }

    public async Task<Guid> CreateAnalysisOutputAsync(AnalysisOutputEntity output, CancellationToken ct = default)
    {
        var entity = BuildAnalysisOutputForCreate(output);
        var outputId = await _serviceClient.CreateAsync(entity, ct);
        _logger.LogDebug("[DATAVERSE] Created analysis output {OutputId} for analysis {AnalysisId}", outputId, output.AnalysisId);
        return outputId;
    }

    /// <summary>
    /// The <c>sprk_analysisoutput</c> row <see cref="CreateAnalysisOutputAsync"/> creates (pure, so the create is testable without a
    /// live <see cref="ServiceClient"/>; spaarke-intake-pipeline-r1 task 015). The owner refusal is thrown here, before any write.
    /// </summary>
    internal static Entity BuildAnalysisOutputForCreate(AnalysisOutputEntity output)
    {
        ArgumentNullException.ThrowIfNull(output);

        // unified-access-control-r2 task 146: an output carries its analysis's content, so it is owned like the
        // analysis; the owner is resolved upstream and its absence refuses before any write.
        if (output.OwningTeamId is not { } teamId || teamId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "CreateAnalysisOutputAsync requires AnalysisOutputEntity.OwningTeamId resolved by IRecordOwnershipResolver; "
                + "refusing to create an app-owned sprk_analysisoutput (task 146).");
        }

        var entity = new Entity("sprk_analysisoutput")
        {
            ["sprk_name"] = output.Name ?? "Output",
            ["sprk_value"] = output.Value,
            ["sprk_analysisid"] = new EntityReference("sprk_analysis", output.AnalysisId),
            ["ownerid"] = new EntityReference("team", teamId),
        };

        // Task 146 c1-r1 (owner round 13 item 9): the person who asked.
        RecordCreatorPersonColumn.StampIfKnown(entity, output.CreatedByPersonId);

        if (output.OutputTypeId.HasValue)
        {
            entity["sprk_outputtypeid"] = new EntityReference("sprk_aioutputtype", output.OutputTypeId.Value);
        }

        if (output.SortOrder.HasValue)
        {
            entity["sprk_sortorder"] = output.SortOrder.Value;
        }

        // Task 015: a caller-fixed primary key (a deterministic id); every other caller leaves it null.
        if (output.FixedId is { } fixedId && fixedId != Guid.Empty)
        {
            entity.Id = fixedId;
        }

        return entity;
    }

    /// <summary>FR-14 (task 051) — the Review Summary Memo READ path. Most-recent-first so a
    /// re-generated memo (a future re-run) always reads back as the latest row.</summary>
    public async Task<AnalysisOutputEntity?> GetLatestAnalysisOutputByNameAsync(Guid analysisId, string name, CancellationToken ct = default)
    {
        var query = new QueryExpression("sprk_analysisoutput")
        {
            ColumnSet = new ColumnSet("sprk_name", "sprk_value", "sprk_analysisid", "sprk_outputtypeid"),
            TopCount = 1,
            Criteria = new FilterExpression
            {
                Conditions =
                {
                    new ConditionExpression("sprk_analysisid", ConditionOperator.Equal, analysisId),
                    new ConditionExpression("sprk_name", ConditionOperator.Equal, name),
                }
            },
            Orders = { new OrderExpression("createdon", OrderType.Descending) }
        };

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        var entity = results.Entities.FirstOrDefault();
        if (entity is null)
        {
            return null;
        }

        return new AnalysisOutputEntity
        {
            Id = entity.Id,
            Name = entity.GetAttributeValue<string>("sprk_name"),
            Value = entity.GetAttributeValue<string>("sprk_value"),
            AnalysisId = entity.GetAttributeValue<EntityReference>("sprk_analysisid")?.Id ?? analysisId,
            OutputTypeId = entity.GetAttributeValue<EntityReference>("sprk_outputtypeid")?.Id,
        };
    }

    public async Task AssociateScopesAsync(
        Guid analysisId,
        IEnumerable<Guid> skillIds,
        IEnumerable<Guid> knowledgeIds,
        IEnumerable<Guid> toolIds,
        CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();

        async Task AssociateOneAsync(string relatedEntityType, Guid relatedId, string relationship)
        {
            await _serviceClient.AssociateAsync(
                "sprk_analysis",
                analysisId,
                new Microsoft.Xrm.Sdk.Relationship(relationship),
                new EntityReferenceCollection { new EntityReference(relatedEntityType, relatedId) },
                cancellationToken);
        }

        foreach (var skillId in skillIds)
        {
            try { await AssociateOneAsync("sprk_analysisskill", skillId, "sprk_analysis_skill"); }
            catch (Exception ex) { errors.Add($"skill {skillId}: {ex.Message}"); }
        }

        foreach (var knowledgeId in knowledgeIds)
        {
            try { await AssociateOneAsync("sprk_analysisknowledge", knowledgeId, "sprk_analysis_knowledge"); }
            catch (Exception ex) { errors.Add($"knowledge {knowledgeId}: {ex.Message}"); }
        }

        foreach (var toolId in toolIds)
        {
            try { await AssociateOneAsync("sprk_analysistool", toolId, "sprk_analysis_tool"); }
            catch (Exception ex) { errors.Add($"tool {toolId}: {ex.Message}"); }
        }

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Failed to associate {errors.Count} scope item(s) for analysis {analysisId}:\n{string.Join('\n', errors)}");
        }

        _logger.LogInformation(
            "[DATAVERSE] Associated scopes for analysis {AnalysisId}: skills/knowledge/tools",
            analysisId);
    }

    public async Task UpdateDocumentFieldsAsync(string documentId, Dictionary<string, object?> fields, CancellationToken ct = default)
    {
        var document = new Entity("sprk_document", Guid.Parse(documentId));

        foreach (var field in fields)
        {
            if (field.Value != null)
            {
                document[field.Key] = field.Value;
            }
        }

        await _serviceClient.UpdateAsync(document, ct);
        _logger.LogInformation("[DATAVERSE] Updated document {DocumentId} with {FieldCount} fields", documentId, fields.Count);
    }

    public async Task<Entity> RetrieveAsync(string entityLogicalName, Guid id, string[] columns, CancellationToken ct = default)
    {
        var columnSet = new ColumnSet(columns);
        var entity = await _serviceClient.RetrieveAsync(entityLogicalName, id, columnSet, ct);
        _logger.LogDebug("[DATAVERSE] Retrieved {EntityType} {RecordId} with {ColumnCount} columns",
            entityLogicalName, id, columns.Length);
        return entity;
    }

    /// <inheritdoc />
    public async Task<EntityCollection> RetrieveMultipleAsync(QueryExpression query, CancellationToken ct = default)
    {
        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        _logger.LogDebug("[DATAVERSE] RetrieveMultiple on {EntityName} returned {Count} records",
            query.EntityName, results.Entities.Count);
        return results;
    }

    /// <inheritdoc />
    public async Task<EntityCollection> RetrieveMultipleAsync(FetchExpression fetch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        var results = await _serviceClient.RetrieveMultipleAsync(fetch, ct);
        _logger.LogDebug("[DATAVERSE] RetrieveMultiple(FetchXml) returned {Count} records", results.Entities.Count);
        return results;
    }

    /// <summary>
    /// Retrieves all pages of results for a QueryExpression using paging cookies.
    /// Dataverse silently truncates results at 5,000 records per page. This method
    /// iterates through all pages to ensure no data is lost.
    /// </summary>
    /// <param name="query">The QueryExpression to execute (must not set TopCount)</param>
    /// <param name="ct">Cancellation token</param>
    /// <returns>All entities across all pages</returns>
    private async Task<List<Entity>> RetrieveAllPagesAsync(QueryExpression query, CancellationToken ct = default)
    {
        var allEntities = new List<Entity>();
        query.PageInfo = new PagingInfo
        {
            PageNumber = 1,
            Count = 5000,
            ReturnTotalRecordCount = false
        };

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
            allEntities.AddRange(results.Entities);

            if (!results.MoreRecords)
                break;

            // Use the paging cookie for the next page
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = results.PagingCookie;

            _logger.LogDebug(
                "[DATAVERSE] Paging: fetched page {PageNumber} ({PageCount} records, {TotalCount} total so far) for {EntityName}",
                query.PageInfo.PageNumber - 1, results.Entities.Count, allEntities.Count, query.EntityName);
        }

        if (allEntities.Count >= 5000)
        {
            _logger.LogInformation(
                "[DATAVERSE] Paginated query returned {TotalCount} records across multiple pages for {EntityName}",
                allEntities.Count, query.EntityName);
        }

        return allEntities;
    }

    public async Task UpdateDocumentAsync(string id, UpdateDocumentRequest request, CancellationToken ct = default)
    {
        var document = new Entity("sprk_document", Guid.Parse(id));

        // ═══════════════════════════════════════════════════════════════════════════
        // Basic Document Properties
        // ═══════════════════════════════════════════════════════════════════════════
        if (request.Name != null)
            document["sprk_documentname"] = request.Name;

        if (request.Description != null)
            document["sprk_documentdescription"] = request.Description;

        if (request.HasFile.HasValue)
            document["sprk_hasfile"] = request.HasFile.Value;

        if (request.FileName != null)
            document["sprk_filename"] = request.FileName;

        if (request.FileSize.HasValue)
            document["sprk_filesize"] = (int)request.FileSize.Value; // Dataverse field is Whole Number (int)

        if (request.MimeType != null)
            document["sprk_mimetype"] = request.MimeType;

        if (request.GraphItemId != null)
        {
            document["sprk_graphitemid"] = request.GraphItemId;
            // Task 171 round 72 (F4): the field-secured copy the pointer check compares — same write, same value.
            document[DocumentPointerBinding.BoundItemIdColumn] = request.GraphItemId;
        }

        if (request.GraphDriveId != null)
            document["sprk_graphdriveid"] = request.GraphDriveId;

        if (request.FilePath != null)
            document["sprk_filepath"] = request.FilePath;

        if (request.FileType != null)
            document["sprk_filetype"] = request.FileType;

        if (request.CanonicalHash != null)
            document["sprk_canonicalhash"] = request.CanonicalHash; // FR-C3 content-dedup identity (task 023 column)

        if (request.Status.HasValue)
            document["statuscode"] = new OptionSetValue((int)request.Status.Value);

        // ═══════════════════════════════════════════════════════════════════════════
        // AI Analysis Fields
        // ═══════════════════════════════════════════════════════════════════════════
        if (request.Summary != null)
            document["sprk_filesummary"] = request.Summary;

        if (request.TlDr != null)
            document["sprk_filetldr"] = request.TlDr;

        if (request.Keywords != null)
            document["sprk_filekeywords"] = request.Keywords;

        if (request.SummaryStatus.HasValue)
            document["sprk_filesummarystatus"] = new OptionSetValue(request.SummaryStatus.Value);

        // ═══════════════════════════════════════════════════════════════════════════
        // Extracted Entities Fields
        // ═══════════════════════════════════════════════════════════════════════════
        if (request.ExtractOrganization != null)
            document["sprk_extractorganization"] = request.ExtractOrganization;

        if (request.ExtractPeople != null)
            document["sprk_extractpeople"] = request.ExtractPeople;

        if (request.ExtractFees != null)
            document["sprk_extractfees"] = request.ExtractFees;

        if (request.ExtractDates != null)
            document["sprk_extractdates"] = request.ExtractDates;

        if (request.ExtractReference != null)
            document["sprk_extractreference"] = request.ExtractReference;

        if (request.ExtractDocumentType != null)
            document["sprk_extractdocumenttype"] = request.ExtractDocumentType;

        if (request.DocumentType.HasValue)
            document["sprk_documenttype"] = new OptionSetValue(request.DocumentType.Value);

        // ═══════════════════════════════════════════════════════════════════════════
        // Email Metadata Fields (for .eml and .msg files)
        // ═══════════════════════════════════════════════════════════════════════════
        if (request.EmailSubject != null)
            document["sprk_emailsubject"] = request.EmailSubject;

        if (request.EmailFrom != null)
            document["sprk_emailfrom"] = request.EmailFrom;

        if (request.EmailTo != null)
            document["sprk_emailto"] = request.EmailTo;

        if (request.EmailDate.HasValue)
            document["sprk_emaildate"] = request.EmailDate.Value;

        if (request.EmailBody != null)
            document["sprk_emailbody"] = request.EmailBody;

        if (request.EmailCc != null)
            document["sprk_emailcc"] = request.EmailCc;

        if (request.EmailMessageId != null)
            document["sprk_emailmessageid"] = request.EmailMessageId;

        if (request.EmailDirection.HasValue)
            document["sprk_emaildirection"] = new OptionSetValue(request.EmailDirection.Value);

        if (request.EmailTrackingToken != null)
            document["sprk_emailtrackingtoken"] = request.EmailTrackingToken;

        if (request.EmailConversationIndex != null)
            document["sprk_emailconversationindex"] = request.EmailConversationIndex;

        if (request.IsEmailArchive.HasValue)
            document["sprk_isemailarchive"] = request.IsEmailArchive.Value;

        if (request.RelationshipType.HasValue)
            document["sprk_relationshiptype"] = new OptionSetValue(request.RelationshipType.Value);

        if (request.Attachments != null)
            document["sprk_attachments"] = request.Attachments;

        // Email activity lookup - links document to original email activity
        if (request.EmailLookup.HasValue)
            document["sprk_email"] = new EntityReference("email", request.EmailLookup.Value);

        // ═══════════════════════════════════════════════════════════════════════════
        // Parent Document Fields (for email attachments)
        // Note: sprk_parentdocumentid was removed from schema - use ParentDocumentLookup instead
        // ═══════════════════════════════════════════════════════════════════════════
        if (request.ParentFileName != null)
            document["sprk_parentfilename"] = request.ParentFileName;

        if (request.ParentGraphItemId != null)
            document["sprk_parentgraphitemid"] = request.ParentGraphItemId;

        if (request.ParentDocumentLookup.HasValue)
            document["sprk_parentdocument"] = new EntityReference("sprk_document", request.ParentDocumentLookup.Value);

        // ═══════════════════════════════════════════════════════════════════════════
        // Record Association Lookups (Phase 2 - Record Matching)
        // ═══════════════════════════════════════════════════════════════════════════
        if (request.MatterLookup.HasValue)
            document["sprk_matter"] = new EntityReference("sprk_matter", request.MatterLookup.Value);
        if (request.ProjectLookup.HasValue)
            document["sprk_project"] = new EntityReference("sprk_project", request.ProjectLookup.Value);
        if (request.InvoiceLookup.HasValue)
            document["sprk_invoice"] = new EntityReference("sprk_invoice", request.InvoiceLookup.Value);
        // ⚠️ The ATTRIBUTE name and the TARGET entity name are not the same thing, and sprk_document
        // does not name them alike. The dictionary KEY is the lookup column; the EntityReference's
        // first argument is the table it points AT. For events those differ.
        //
        // Corrected 2026-09-04 (unified-access-control-r2): this block previously read
        // `document["sprk_event"]`. There is NO `sprk_event` column on sprk_document — the query
        //     SELECT sprk_event FROM sprk_document
        // fails with "'sprk_Document' entity doesn't contain attribute with Name = 'sprk_event'".
        // Setting an unknown attribute does not drop silently on this path; it fails the whole save,
        // so every document filed to an event was breaking. The only event lookup is
        // `sprk_relatedevent`, verified by a query that SUCCEEDS.
        //
        // The comment this replaces asserted "columns verified present ... against live Dataverse
        // metadata 2026-09-03" — true for sprk_workassignment, false for the event beside it. It read
        // as settled verification, which is what stopped anyone re-checking (FAILURE-MODES AP-12).
        // The verification missed the `sprk_related*` family and so read `sprk_relatedevent` as
        // evidence that "event" existed in the bare-name family. Re-verify per column, not per family.
        if (request.WorkAssignmentLookup.HasValue)
            document["sprk_workassignment"] = new EntityReference("sprk_workassignment", request.WorkAssignmentLookup.Value);
        if (request.EventLookup.HasValue)
            document["sprk_relatedevent"] = new EntityReference("sprk_event", request.EventLookup.Value);
        // Added 2026-09-04. Both columns are in the sprk_related* family — the one the 2026-09-03
        // check never looked at. Verified by queries that SUCCEED (contrast sprk_event above, whose
        // query errors). sprk_relatedcontact targets the OOB `contact` table, not a Spaarke one.
        if (request.TodoLookup.HasValue)
            document["sprk_relatedtodo"] = new EntityReference("sprk_todo", request.TodoLookup.Value);
        if (request.ContactLookup.HasValue)
            document["sprk_relatedcontact"] = new EntityReference("contact", request.ContactLookup.Value);

        // ═══════════════════════════════════════════════════════════════════════════
        // Search Index Tracking Fields (RAG/Semantic Search)
        // R3 FR-3H3.2 dual-write: legacy bool sprk_searchindexed + sprk_searchindexedon are PRESERVED
        // alongside sprk_searchindexqueuedon + sprk_searchindexcompletedon for the duration of R3 +
        // one sprint per spec assumption (line 366). Removal is deferred to R4.
        // ═══════════════════════════════════════════════════════════════════════════
        if (request.SearchIndexed.HasValue)
            document["sprk_searchindexed"] = request.SearchIndexed.Value;

        if (request.SearchIndexName != null)
            document["sprk_searchindexname"] = request.SearchIndexName;

        if (request.SearchIndexedOn.HasValue)
            document["sprk_searchindexedon"] = request.SearchIndexedOn.Value;

        if (request.SearchIndexQueuedOn.HasValue)
            document["sprk_searchindexqueuedon"] = request.SearchIndexQueuedOn.Value;

        if (request.SearchIndexCompletedOn.HasValue)
            document["sprk_searchindexcompletedon"] = request.SearchIndexCompletedOn.Value;

        // GitHub #3677: the person whose change this is (modifiedby is the BFF application user for these app-only writes).
        // Only a caller that writes a change a person made sets it; a system write leaves it null and the column untouched.
        // Retried once without the column when the environment does not have it yet (DocumentModifierPersonAvailability), so the
        // rest of the update still lands.
        await ModifierColumn.RunAsync(
            async includeModifierPerson =>
            {
                if (includeModifierPerson)
                    DocumentModifierPersonColumn.StampIfKnown(document, request.ModifiedByPersonId);
                else
                    document.Attributes.Remove(DocumentModifierPersonColumn.LogicalName);
                await DocumentCalls.UpdateAsync(document, ct);
                return true;
            },
            _logger,
            usesColumn: request.ModifiedByPersonId is { } modifier && modifier != Guid.Empty);
        _logger.LogInformation("Document updated: {DocumentId} ({FieldCount} fields)", id, document.Attributes.Count);
    }

    public async Task DeleteDocumentAsync(string id, CancellationToken ct = default)
    {
        await _serviceClient.DeleteAsync("sprk_document", Guid.Parse(id), ct);
    }

    public async Task<IEnumerable<DocumentEntity>> GetDocumentsByContainerAsync(string containerId, CancellationToken ct = default)
    {
        var query = new QueryExpression("sprk_document")
        {
            ColumnSet = new ColumnSet("sprk_documentname", "sprk_containerid", "sprk_hasfile",
                                     "sprk_filename", "sprk_graphitemid", "sprk_graphdriveid",
                                     "createdon", "modifiedon"),
            Criteria = new FilterExpression
            {
                Conditions =
                {
                    new ConditionExpression("sprk_containerid", ConditionOperator.Equal, Guid.Parse(containerId))
                }
            }
        };

        var allEntities = await RetrieveAllPagesAsync(query, ct);
        return allEntities.Select(MapToDocumentEntity).ToList();
    }

    // ========================================
    // Email-to-Document Operations (Phase 4)
    // ========================================

    public async Task<DocumentEntity?> GetDocumentByEmailLookupAsync(Guid emailId, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying document by email lookup: {EmailId}", emailId);

        var query = new QueryExpression("sprk_document")
        {
            ColumnSet = new ColumnSet(
                "sprk_documentname", "sprk_documentdescription", "sprk_containerid",
                "sprk_hasfile", "sprk_filename", "sprk_filesize", "sprk_mimetype",
                "sprk_graphitemid", "sprk_graphdriveid", "sprk_filepath",
                "sprk_emailsubject", "sprk_emailfrom", "sprk_emailto", "sprk_emailcc",
                "sprk_emaildate", "sprk_emailbody", "sprk_isemailarchive",
                "statuscode", "statecode", "createdon", "modifiedon"),
            Criteria = new FilterExpression
            {
                Conditions =
                {
                    new ConditionExpression("sprk_email", ConditionOperator.Equal, emailId),
                    new ConditionExpression("sprk_isemailarchive", ConditionOperator.Equal, true)
                }
            },
            TopCount = 1
        };

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);

        if (results.Entities.Count == 0)
        {
            _logger.LogDebug("No document found for email {EmailId}", emailId);
            return null;
        }

        return MapToDocumentEntityWithEmailFields(results.Entities[0]);
    }

    public async Task<DocumentEntity?> GetEmailArchiveByCommunicationAsync(Guid communicationId, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying email-archive document by communication: {CommunicationId}", communicationId);

        // The Spaarke communication model archives the .eml against the sprk_relatedcommunication lookup
        // on sprk_document (NOT a sprk_communication lookup — that column does not exist; NOT the OOB
        // email activity — cf. GetDocumentByEmailLookupAsync). Filter that lookup + IsEmailArchive=true.
        var query = new QueryExpression("sprk_document")
        {
            ColumnSet = new ColumnSet(
                "sprk_documentname", "sprk_documentdescription", "sprk_containerid",
                "sprk_hasfile", "sprk_filename", "sprk_filesize", "sprk_mimetype",
                "sprk_graphitemid", "sprk_graphdriveid", "sprk_filepath",
                "sprk_emailsubject", "sprk_emailfrom", "sprk_emailto", "sprk_emailcc",
                "sprk_emaildate", "sprk_emailbody", "sprk_isemailarchive",
                "statuscode", "statecode", "createdon", "modifiedon"),
            Criteria = new FilterExpression
            {
                Conditions =
                {
                    new ConditionExpression("sprk_relatedcommunication", ConditionOperator.Equal, communicationId),
                    new ConditionExpression("sprk_isemailarchive", ConditionOperator.Equal, true)
                }
            },
            TopCount = 1
        };

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);

        if (results.Entities.Count == 0)
        {
            _logger.LogDebug("No email-archive document found for communication {CommunicationId}", communicationId);
            return null;
        }

        return MapToDocumentEntityWithEmailFields(results.Entities[0]);
    }

    public async Task<IEnumerable<DocumentEntity>> GetDocumentsByParentAsync(Guid parentDocumentId, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying child documents for parent: {ParentDocumentId}", parentDocumentId);

        var query = new QueryExpression("sprk_document")
        {
            ColumnSet = new ColumnSet(
                "sprk_documentname", "sprk_documentdescription", "sprk_containerid",
                "sprk_hasfile", "sprk_filename", "sprk_filesize", "sprk_mimetype",
                "sprk_graphitemid", "sprk_graphdriveid", "sprk_filepath",
                "sprk_parentdocument",
                "statuscode", "statecode", "createdon", "modifiedon"),
            Criteria = new FilterExpression
            {
                Conditions =
                {
                    new ConditionExpression("sprk_parentdocument", ConditionOperator.Equal, parentDocumentId)
                }
            }
        };

        var allEntities = await RetrieveAllPagesAsync(query, ct);

        _logger.LogDebug("Found {Count} child documents for parent {ParentDocumentId}",
            allEntities.Count, parentDocumentId);

        return allEntities.Select(MapToDocumentEntity).ToList();
    }

    // ========================================
    // Relationship Query Operations (Visualization)
    // ========================================

    public async Task<IEnumerable<DocumentEntity>> GetDocumentsByMatterAsync(
        Guid matterId, Guid? excludeDocumentId = null, int limit = IDocumentDataverseService.DocumentsByRecordDefaultLimit, CancellationToken ct = default)
    {
        return await GetDocumentsByLookupAsync("sprk_matter", matterId, excludeDocumentId, limit, "Matter", ct);
    }

    public async Task<IEnumerable<DocumentEntity>> GetDocumentsByProjectAsync(Guid projectId, Guid? excludeDocumentId = null, CancellationToken ct = default)
    {
        return await GetDocumentsByLookupAsync(
            "sprk_project", projectId, excludeDocumentId, IDocumentDataverseService.DocumentsByRecordDefaultLimit, "Project", ct);
    }

    public async Task<IEnumerable<DocumentEntity>> GetDocumentsByInvoiceAsync(Guid invoiceId, Guid? excludeDocumentId = null, CancellationToken ct = default)
    {
        return await GetDocumentsByLookupAsync(
            "sprk_invoice", invoiceId, excludeDocumentId, IDocumentDataverseService.DocumentsByRecordDefaultLimit, "Invoice", ct);
    }

    public async Task<IEnumerable<DocumentEntity>> GetDocumentsByWorkAssignmentAsync(Guid workAssignmentId, Guid? excludeDocumentId = null, CancellationToken ct = default)
    {
        return await GetDocumentsByLookupAsync(
            "sprk_workassignment", workAssignmentId, excludeDocumentId, IDocumentDataverseService.DocumentsByRecordDefaultLimit, "WorkAssignment", ct);
    }

    private async Task<IEnumerable<DocumentEntity>> GetDocumentsByLookupAsync(
        string lookupField,
        Guid lookupValue,
        Guid? excludeDocumentId,
        int limit,
        string entityDisplayName,
        CancellationToken ct)
    {
        _logger.LogDebug("Querying documents by {EntityDisplayName}: {LookupValue}", entityDisplayName, lookupValue);

        // Retried once without sprk_modifiedbyperson when the environment does not have it yet (DocumentModifierPersonAvailability).
        var results = await ModifierColumn.RunAsync(
            includeModifierPerson => DocumentCalls.RetrieveMultipleAsync(
                BuildDocumentsByLookupQuery(lookupField, lookupValue, excludeDocumentId, limit, includeModifierPerson), ct),
            _logger);

        _logger.LogDebug("Found {Count} documents for {EntityDisplayName} {LookupValue}",
            results.Entities.Count, entityDisplayName, lookupValue);

        return results.Entities.Select(MapToDocumentEntityWithLookups).ToList();
    }

    /// <summary>
    /// The query of the documents-by-record reads: the documents whose <paramref name="lookupField"/> is <paramref name="lookupValue"/>,
    /// newest first (<c>modifiedon</c> descending, then <c>sprk_documentid</c> ascending, so ties never reorder between calls and a cut
    /// keeps the same rows every time; GitHub #3206), at most <paramref name="limit"/> rows. Internal and pure (InternalsVisibleTo the BFF
    /// tests): the order and the cut are pinned without a Dataverse connection.
    /// </summary>
    internal static QueryExpression BuildDocumentsByLookupQuery(
        string lookupField, Guid lookupValue, Guid? excludeDocumentId, int limit, bool includeModifierPerson = true)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IDocumentDataverseService.DocumentsByRecordMaxLimit);

        var query = new QueryExpression("sprk_document")
        {
            ColumnSet = new ColumnSet(
                "sprk_documentname", "sprk_documentdescription", "sprk_containerid",
                "sprk_hasfile", "sprk_filename", "sprk_filesize", "sprk_mimetype",
                "sprk_graphitemid", "sprk_graphdriveid", "sprk_filepath",
                "sprk_matter", "sprk_project", "sprk_invoice",
                "sprk_emailconversationindex", "sprk_isemailarchive", "sprk_parentdocument",
                // "Created by" and "Modified by" of an associated-only search row (GitHub #3677).
                RecordCreatorPersonColumn.LogicalName, "modifiedby",
                "statuscode", "statecode", "createdon", "modifiedon"),
            TopCount = limit,
            Criteria = new FilterExpression
            {
                Conditions =
                {
                    new ConditionExpression(lookupField, ConditionOperator.Equal, lookupValue)
                }
            }
        };
        // Left out while the column does not exist in the environment (DocumentModifierPersonAvailability).
        if (includeModifierPerson)
            query.ColumnSet.AddColumn(DocumentModifierPersonColumn.LogicalName);
        AddModifierLink(query);

        if (excludeDocumentId.HasValue)
        {
            query.Criteria.Conditions.Add(
                new ConditionExpression("sprk_documentid", ConditionOperator.NotEqual, excludeDocumentId.Value));
        }

        query.AddOrder("modifiedon", OrderType.Descending);
        query.AddOrder("sprk_documentid", OrderType.Ascending);

        return query;
    }

    public async Task<IEnumerable<DocumentEntity>> GetDocumentsByConversationIndexAsync(string conversationIndexPrefix, Guid? excludeDocumentId = null, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying documents by ConversationIndex prefix: {Prefix}", conversationIndexPrefix);

        var query = new QueryExpression("sprk_document")
        {
            ColumnSet = new ColumnSet(
                "sprk_documentname", "sprk_documentdescription", "sprk_containerid",
                "sprk_hasfile", "sprk_filename", "sprk_filesize", "sprk_mimetype",
                "sprk_graphitemid", "sprk_graphdriveid", "sprk_filepath",
                "sprk_matter", "sprk_project", "sprk_invoice",
                "sprk_emailconversationindex", "sprk_isemailarchive", "sprk_parentdocument",
                "statuscode", "statecode", "createdon", "modifiedon"),
            TopCount = 50,
            Criteria = new FilterExpression
            {
                Conditions =
                {
                    new ConditionExpression("sprk_emailconversationindex", ConditionOperator.BeginsWith, conversationIndexPrefix)
                }
            }
        };

        if (excludeDocumentId.HasValue)
        {
            query.Criteria.Conditions.Add(
                new ConditionExpression("sprk_documentid", ConditionOperator.NotEqual, excludeDocumentId.Value));
        }

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);

        _logger.LogDebug("Found {Count} documents for ConversationIndex prefix {Prefix}",
            results.Entities.Count, conversationIndexPrefix);

        return results.Entities.Select(MapToDocumentEntityWithLookups).ToList();
    }

    private DocumentEntity MapToDocumentEntityWithLookups(Entity entity)
    {
        var doc = MapToDocumentEntityWithEmailFields(entity);

        // Add lookup references
        var matterRef = entity.GetAttributeValue<EntityReference>("sprk_matter");
        if (matterRef != null)
        {
            doc.MatterId = matterRef.Id.ToString();
        }

        var projectRef = entity.GetAttributeValue<EntityReference>("sprk_project");
        if (projectRef != null)
        {
            doc.ProjectId = projectRef.Id.ToString();
        }

        var invoiceRef = entity.GetAttributeValue<EntityReference>("sprk_invoice");
        if (invoiceRef != null)
        {
            doc.InvoiceId = invoiceRef.Id.ToString();
        }

        doc.EmailConversationIndex = entity.GetAttributeValue<string>("sprk_emailconversationindex");

        // Data onboarding task 016: the guard's facts (absent columns read as a native row).
        doc.ImportBatchId = entity.GetAttributeValue<EntityReference>("sprk_importbatch")?.Id;
        doc.ContentNotMigrated = entity.GetAttributeValue<bool?>("sprk_contentnotmigrated") ?? false;

        return doc;
    }

    private DocumentEntity MapToDocumentEntityWithEmailFields(Entity entity)
    {
        var doc = MapToDocumentEntity(entity);

        // Add email-specific fields
        doc.EmailSubject = entity.GetAttributeValue<string>("sprk_emailsubject");
        doc.EmailFrom = entity.GetAttributeValue<string>("sprk_emailfrom");
        doc.EmailTo = entity.GetAttributeValue<string>("sprk_emailto");
        doc.EmailCc = entity.GetAttributeValue<string>("sprk_emailcc");
        doc.EmailDate = entity.GetAttributeValue<DateTime?>("sprk_emaildate");
        doc.EmailBody = entity.GetAttributeValue<string>("sprk_emailbody");
        doc.IsEmailArchive = entity.GetAttributeValue<bool?>("sprk_isemailarchive");

        // Handle parent document lookup
        var parentRef = entity.GetAttributeValue<EntityReference>("sprk_parentdocument");
        if (parentRef != null)
        {
            doc.ParentDocumentId = parentRef.Id.ToString();
        }

        return doc;
    }

    public async Task<bool> TestConnectionAsync()
    {
        await Task.CompletedTask;
        return _serviceClient?.IsReady == true;
    }

    public async Task<bool> TestDocumentOperationsAsync()
    {
        try
        {
            var query = new QueryExpression("sprk_document")
            {
                ColumnSet = new ColumnSet("sprk_documentid"),
                TopCount = 1
            };

            await _serviceClient.RetrieveMultipleAsync(query);
            _logger.LogInformation("Dataverse document operations test successful");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(exception: ex, message: "Dataverse document operations test failed");
            return false;
        }
    }

    public Task<DocumentAccessLevel> GetDocumentAccessAsync(string documentId, string userId, CancellationToken ct = default)
    {
        // Simplified - assume full access for application user
        // Reference parameters to avoid IDE0060 (interface implementation requires these signatures)
        _ = documentId;
        _ = userId;
        _ = ct;
        return Task.FromResult(DocumentAccessLevel.FullControl);
    }

    public Task<DocumentAccessLevel> GetUserAccessAsync(string resourceId, string userId, CancellationToken ct = default)
    {
        // Simplified - assume full access for application user
        return Task.FromResult(DocumentAccessLevel.FullControl);
    }

    // ========================================
    // Metadata Operations (Phase 7)
    // ========================================

    /// <summary>
    /// Entity set names already resolved by this instance, each for at most <see cref="EntitySetNameLifetime"/> (ontology
    /// task 170, D-196). Asked once per table per lifetime, not on every call (one decision commit asked for
    /// <c>sprk_matter</c>'s six times, 0.08-0.8 s each). The same answer <c>DataverseWebApiService</c> keeps.
    /// <para><b>ADR-009 exception.</b> This is an L1 in-process cache, permitted by ADR-009 "Allowed L1 Exceptions":
    /// "Metadata (entity definitions) | TTL &lt;= 15 min | Document in code". It holds entity-definition metadata only (a table's
    /// logical name to its entity set name), never data or an access decision, and it is caller-independent. An entry older than
    /// the lifetime is asked again, so a renamed entity set is picked up within 15 minutes.</para>
    /// Only a resolved name is kept: a failure, or an empty name, is asked again next time.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Name, DateTimeOffset ExpiresAt)> _entitySetNameCache = new(StringComparer.Ordinal);

    /// <summary>Longest an entity set name is kept: the ADR-009 metadata ceiling (15 minutes).</summary>
    internal static readonly TimeSpan EntitySetNameLifetime = TimeSpan.FromMinutes(15);

    /// <summary>The clock the entity-set-name lifetime is measured on. Settable by tests (InternalsVisibleTo); the constructor is
    /// unchanged because this class is a DI singleton that test doubles construct.</summary>
    internal TimeProvider EntitySetNameClock { get; set; } = TimeProvider.System;

    public async Task<string> GetEntitySetNameAsync(string entityLogicalName, CancellationToken ct = default)
    {
        if (entityLogicalName is not null
            && _entitySetNameCache.TryGetValue(entityLogicalName, out var cached)
            && EntitySetNameClock.GetUtcNow() < cached.ExpiresAt)
        {
            return cached.Name;
        }

        var entitySetName = await RetrieveEntitySetNameAsync(entityLogicalName!, ct).ConfigureAwait(false);
        if (entityLogicalName is not null && !string.IsNullOrEmpty(entitySetName))
            _entitySetNameCache[entityLogicalName] = (entitySetName, EntitySetNameClock.GetUtcNow() + EntitySetNameLifetime);

        return entitySetName;
    }

    /// <summary>The metadata read behind <see cref="GetEntitySetNameAsync"/> (<c>RetrieveEntityRequest</c>), uncached; the seam a
    /// test answers from memory and counts.</summary>
    protected virtual async Task<string> RetrieveEntitySetNameAsync(string entityLogicalName, CancellationToken ct)
    {
        _logger.LogDebug("Querying entity set name for {EntityLogicalName}", entityLogicalName);

        try
        {
            var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
            {
                LogicalName = entityLogicalName,
                EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity
            };

            var response = (Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse)await Task.Run(() =>
                _serviceClient.Execute(request), ct);

            var entitySetName = response.EntityMetadata.EntitySetName;

            _logger.LogInformation(
                "Retrieved entity set name for {EntityLogicalName}: {EntitySetName}",
                entityLogicalName,
                entitySetName);

            return entitySetName;
        }
        catch (Exception ex) when (ex.Message.Contains("Could not find") || ex.Message.Contains("does not exist"))
        {
            _logger.LogError(exception: ex, message: "Entity '{EntityLogicalName}' not found in Dataverse metadata", entityLogicalName);
            throw new InvalidOperationException(
                $"Entity '{entityLogicalName}' not found in Dataverse metadata.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogError(exception: ex, message: "Insufficient permissions to query EntityDefinitions metadata");
            throw new UnauthorizedAccessException(
                "Insufficient permissions to query EntityDefinitions metadata. " +
                "Ensure the application user has 'Read' permission on Entity Definitions.", ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(exception: ex, message: "Failed to retrieve entity set name for {EntityLogicalName}", entityLogicalName);
            throw new InvalidOperationException(
                $"Failed to query metadata for entity '{entityLogicalName}': {ex.Message}", ex);
        }
    }

    public async Task<LookupNavigationMetadata> GetLookupNavigationAsync(
        string childEntityLogicalName,
        string relationshipSchemaName,
        CancellationToken ct = default)
    {
        _logger.LogDebug(
            "Querying lookup navigation metadata: Child={ChildEntity}, Relationship={Relationship}",
            childEntityLogicalName,
            relationshipSchemaName);

        try
        {
            var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
            {
                LogicalName = childEntityLogicalName,
                EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Relationships | Microsoft.Xrm.Sdk.Metadata.EntityFilters.Attributes
            };

            var response = (Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse)await Task.Run(() =>
                _serviceClient.Execute(request), ct);

            // Find the relationship
            var relationship = response.EntityMetadata.ManyToOneRelationships
                .FirstOrDefault(r => r.SchemaName == relationshipSchemaName);

            if (relationship == null)
            {
                var availableRelationships = response.EntityMetadata.ManyToOneRelationships
                    .Select(r => r.SchemaName)
                    .ToList();

                _logger.LogWarning(
                    "Relationship {RelationshipSchemaName} not found on {EntityLogicalName}. " +
                    "Available relationships: {AvailableRelationships}",
                    relationshipSchemaName,
                    childEntityLogicalName,
                    string.Join(", ", availableRelationships));

                throw new InvalidOperationException(
                    $"Relationship '{relationshipSchemaName}' not found on entity '{childEntityLogicalName}'. " +
                    $"Verify the relationship exists and the schema name is correct. " +
                    $"Available relationships: {string.Join(", ", availableRelationships)}");
            }

            // Find the lookup attribute
            var attribute = response.EntityMetadata.Attributes
                .OfType<Microsoft.Xrm.Sdk.Metadata.LookupAttributeMetadata>()
                .FirstOrDefault(a => a.LogicalName == relationship.ReferencingAttribute);

            if (attribute == null)
            {
                _logger.LogError(
                    "Lookup attribute '{ReferencingAttribute}' not found on entity '{EntityLogicalName}'",
                    relationship.ReferencingAttribute,
                    childEntityLogicalName);

                throw new InvalidOperationException(
                    $"Lookup attribute '{relationship.ReferencingAttribute}' not found on entity '{childEntityLogicalName}'");
            }

            var metadata = new LookupNavigationMetadata
            {
                LogicalName = attribute.LogicalName,
                SchemaName = attribute.SchemaName,
                NavigationPropertyName = relationship.ReferencingEntityNavigationPropertyName,
                TargetEntityLogicalName = relationship.ReferencedEntity
            };

            _logger.LogInformation(
                "Retrieved lookup navigation metadata for {ChildEntity}.{Relationship}: NavProperty={NavProperty} (LogicalName={LogicalName}, SchemaName={SchemaName})",
                childEntityLogicalName,
                relationshipSchemaName,
                metadata.NavigationPropertyName,
                metadata.LogicalName,
                metadata.SchemaName);

            return metadata;
        }
        catch (Exception ex) when (ex.Message.Contains("Could not find") || ex.Message.Contains("does not exist"))
        {
            _logger.LogError(exception: ex, message: "Entity '{EntityLogicalName}' not found in Dataverse metadata", childEntityLogicalName);
            throw new InvalidOperationException(
                $"Entity '{childEntityLogicalName}' not found in Dataverse metadata.", ex);
        }
        catch (InvalidOperationException)
        {
            throw; // Re-throw relationship/attribute not found exceptions
        }
        catch (Exception ex)
        {
            _logger.LogError(
                exception: ex,
                message: "Failed to retrieve lookup navigation metadata for {ChildEntity}.{Relationship}",
                childEntityLogicalName,
                relationshipSchemaName);
            throw new InvalidOperationException(
                $"Failed to query lookup navigation metadata for '{childEntityLogicalName}.{relationshipSchemaName}': {ex.Message}", ex);
        }
    }

    public async Task<string> GetCollectionNavigationAsync(
        string parentEntityLogicalName,
        string relationshipSchemaName,
        CancellationToken ct = default)
    {
        _logger.LogDebug(
            "Querying collection navigation property: Parent={ParentEntity}, Relationship={Relationship}",
            parentEntityLogicalName,
            relationshipSchemaName);

        try
        {
            var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
            {
                LogicalName = parentEntityLogicalName,
                EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Relationships
            };

            var response = (Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse)await Task.Run(() =>
                _serviceClient.Execute(request), ct);

            // Find the relationship
            var relationship = response.EntityMetadata.OneToManyRelationships
                .FirstOrDefault(r => r.SchemaName == relationshipSchemaName);

            if (relationship == null)
            {
                var availableRelationships = response.EntityMetadata.OneToManyRelationships
                    .Select(r => r.SchemaName)
                    .ToList();

                _logger.LogWarning(
                    "Relationship {RelationshipSchemaName} not found on {EntityLogicalName}. " +
                    "Available relationships: {AvailableRelationships}",
                    relationshipSchemaName,
                    parentEntityLogicalName,
                    string.Join(", ", availableRelationships));

                throw new InvalidOperationException(
                    $"Relationship '{relationshipSchemaName}' not found on entity '{parentEntityLogicalName}'. " +
                    $"Verify the relationship exists and the schema name is correct. " +
                    $"Available relationships: {string.Join(", ", availableRelationships)}");
            }

            var collectionPropertyName = relationship.ReferencedEntityNavigationPropertyName;

            _logger.LogInformation(
                "Retrieved collection navigation property for {ParentEntity}.{Relationship}: {CollectionProperty}",
                parentEntityLogicalName,
                relationshipSchemaName,
                collectionPropertyName);

            return collectionPropertyName;
        }
        catch (Exception ex) when (ex.Message.Contains("Could not find") || ex.Message.Contains("does not exist"))
        {
            _logger.LogError(exception: ex, message: "Entity '{EntityLogicalName}' not found in Dataverse metadata", parentEntityLogicalName);
            throw new InvalidOperationException(
                $"Entity '{parentEntityLogicalName}' not found in Dataverse metadata.", ex);
        }
        catch (InvalidOperationException)
        {
            throw; // Re-throw relationship not found exceptions
        }
        catch (Exception ex)
        {
            _logger.LogError(
                exception: ex,
                message: "Failed to retrieve collection navigation property for {ParentEntity}.{Relationship}",
                parentEntityLogicalName,
                relationshipSchemaName);
            throw new InvalidOperationException(
                $"Failed to query collection navigation property for '{parentEntityLogicalName}.{relationshipSchemaName}': {ex.Message}", ex);
        }
    }

    /// <inheritdoc />
    /// <remarks>One <c>RetrieveEntityRequest</c> (attributes, published metadata), projected by <see cref="ColumnMetadataOf"/>.
    /// A fault propagates: the caller fails closed.</remarks>
    public async Task<IReadOnlyDictionary<string, ColumnMetadata>> GetColumnMetadataAsync(
        string entityLogicalName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityLogicalName);
        var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
        {
            LogicalName = entityLogicalName.Trim().ToLowerInvariant(),
            EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Attributes,
        };

        var response = (Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse)await Task.Run(() =>
            _serviceClient.Execute(request), ct).ConfigureAwait(false);
        return ColumnMetadataOf(response.EntityMetadata);
    }

    /// <inheritdoc />
    /// <remarks>One <c>RetrieveEntityRequest</c> (the entity's own properties, published metadata), projected by
    /// <see cref="TableAuditMetadataOf"/>. A fault propagates: the caller fails closed.</remarks>
    public async Task<TableAuditMetadata> GetTableAuditMetadataAsync(string entityLogicalName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityLogicalName);
        var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
        {
            LogicalName = entityLogicalName.Trim().ToLowerInvariant(),
            EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity,
        };

        var response = (Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse)await Task.Run(() =>
            _serviceClient.Execute(request), ct).ConfigureAwait(false);
        return TableAuditMetadataOf(response.EntityMetadata);
    }

    /// <summary>
    /// The audit facts of <paramref name="entity"/>: its object type code and whether auditing is on for the table; a fact the
    /// metadata does not state is <c>null</c>. Pure, and <c>public static</c> for direct testability (the
    /// <see cref="ColumnMetadataOf"/> precedent).
    /// </summary>
    public static TableAuditMetadata TableAuditMetadataOf(Microsoft.Xrm.Sdk.Metadata.EntityMetadata? entity) =>
        new(entity?.ObjectTypeCode, entity?.IsAuditEnabled?.Value);

    /// <inheritdoc />
    public async Task<IReadOnlyList<TablePrivilege>> GetTablePrivilegesAsync(string entityLogicalName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityLogicalName);
        var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
        {
            LogicalName = entityLogicalName.Trim().ToLowerInvariant(),
            EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Privileges,
        };

        var response = (Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse)await _serviceClient.ExecuteAsync(request, ct).ConfigureAwait(false);
        return TablePrivilegesOf(response.EntityMetadata?.Privileges);
    }

    /// <summary>The privileges a table's metadata states. Metadata without them is a fault, never "none". Pure, and <c>public static</c> for
    /// direct testability (the <see cref="ColumnMetadataOf"/> precedent).</summary>
    public static IReadOnlyList<TablePrivilege> TablePrivilegesOf(Microsoft.Xrm.Sdk.Metadata.SecurityPrivilegeMetadata[]? privileges) =>
        privileges is null
            ? throw new InvalidOperationException("The table's metadata came back without its privileges.")
            : [.. privileges.Select(privilege => new TablePrivilege(privilege.PrivilegeId, privilege.Name, privilege.PrivilegeType.ToString()))];

    /// <inheritdoc />
    public async Task<IReadOnlyList<HeldPrivilege>> GetRolePrivilegesAsync(Guid roleId, CancellationToken ct = default)
    {
        var response = (Microsoft.Crm.Sdk.Messages.RetrieveRolePrivilegesRoleResponse)await _serviceClient.ExecuteAsync(
            new Microsoft.Crm.Sdk.Messages.RetrieveRolePrivilegesRoleRequest { RoleId = roleId }, ct).ConfigureAwait(false);
        return HeldPrivilegesOf(response.RolePrivileges);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HeldPrivilege>> GetHeldPrivilegesAsync(Guid userId, IReadOnlyCollection<string> names, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var response = (Microsoft.Crm.Sdk.Messages.RetrieveUserSetOfPrivilegesByNamesResponse)await _serviceClient.ExecuteAsync(
            new Microsoft.Crm.Sdk.Messages.RetrieveUserSetOfPrivilegesByNamesRequest { UserId = userId, PrivilegeNames = [.. names] }, ct).ConfigureAwait(false);
        return HeldPrivilegesOf(response.RolePrivileges);
    }

    /// <summary>The privileges of an answer. No answer is a fault, never "none". Pure (the <see cref="TablePrivilegesOf"/> reason).</summary>
    public static IReadOnlyList<HeldPrivilege> HeldPrivilegesOf(Microsoft.Crm.Sdk.Messages.RolePrivilege[]? privileges) =>
        privileges is null
            ? throw new InvalidOperationException("The question for privileges got no answer.")
            : [.. privileges.Select(privilege => new HeldPrivilege(
                privilege.PrivilegeId,
                privilege.Depth,
                privilege.RecordFilterId != Guid.Empty
                    || privilege.Depth is < Microsoft.Crm.Sdk.Messages.PrivilegeDepth.Basic or > Microsoft.Crm.Sdk.Messages.PrivilegeDepth.Global,
                privilege.BusinessUnitId))];

    /// <inheritdoc />
    /// <remarks>One <c>RetrieveEntityRequest</c> (relationships, published metadata), projected by <see cref="AssignCascadesOf"/>.
    /// A fault propagates, and so does a response without the entity's relationships: the caller fails closed.</remarks>
    public async Task<IReadOnlyList<AssignCascadeRelationship>> GetAssignCascadesAsync(
        string entityLogicalName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityLogicalName);
        var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
        {
            LogicalName = entityLogicalName.Trim().ToLowerInvariant(),
            EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Relationships,
        };

        var response = (Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse)await Task.Run(() =>
            _serviceClient.Execute(request), ct).ConfigureAwait(false);
        return AssignCascadesOf(response.EntityMetadata);
    }

    /// <summary>
    /// The one-to-many relationships of <paramref name="entity"/> whose Assign cascade is not <c>NoCascade</c> — one whose
    /// cascade configuration or Assign value the metadata does not state is included (fail closed) — each with its child table's
    /// referencing column (task 052f; <c>null</c> when the metadata does not state it). Pure, and
    /// <c>public static</c> for direct testability (the <see cref="ColumnMetadataOf"/> precedent).
    /// </summary>
    /// <exception cref="InvalidOperationException">The metadata, or its one-to-many relationships, did not come back: that is a
    /// fault, never "nothing cascades" (an empty list is the answer "nothing cascades").</exception>
    public static IReadOnlyList<AssignCascadeRelationship> AssignCascadesOf(Microsoft.Xrm.Sdk.Metadata.EntityMetadata? entity) =>
        (entity?.OneToManyRelationships
         ?? throw new InvalidOperationException(
             $"The one-to-many relationships of '{entity?.LogicalName ?? "(no entity)"}' did not come back, so whether an Assign "
             + "cascades cannot be told."))
            .Where(r => r is not null
                        && r.CascadeConfiguration?.Assign != Microsoft.Xrm.Sdk.Metadata.CascadeType.NoCascade)
            .Select(r => new AssignCascadeRelationship(
                r.SchemaName ?? string.Empty, r.ReferencingEntity ?? string.Empty, r.CascadeConfiguration?.Assign?.ToString(),
                string.IsNullOrWhiteSpace(r.ReferencingAttribute) ? null : r.ReferencingAttribute))
            .ToArray();

    /// <summary>
    /// The columns of <paramref name="entity"/> as <see cref="ColumnMetadata"/>, keyed by logical name (case-insensitive): the
    /// type's name, the update and field-security flags as stated, a text or memo column's maximum length, a number or Money
    /// column's range, a lookup's target tables and a choice column's option values. Pure, and
    /// <c>public static</c> for direct testability (the <see cref="MapToDocumentEntity"/> precedent).
    /// </summary>
    public static IReadOnlyDictionary<string, ColumnMetadata> ColumnMetadataOf(Microsoft.Xrm.Sdk.Metadata.EntityMetadata? entity)
    {
        var columns = new Dictionary<string, ColumnMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in entity?.Attributes ?? [])
        {
            if (attribute is null || string.IsNullOrWhiteSpace(attribute.LogicalName))
                continue;

            var maxLength = attribute switch
            {
                Microsoft.Xrm.Sdk.Metadata.StringAttributeMetadata text => text.MaxLength,
                Microsoft.Xrm.Sdk.Metadata.MemoAttributeMetadata memo => memo.MaxLength,
                _ => null,
            };
            (decimal? Min, decimal? Max) range = attribute switch
            {
                Microsoft.Xrm.Sdk.Metadata.IntegerAttributeMetadata whole => (whole.MinValue, whole.MaxValue),
                Microsoft.Xrm.Sdk.Metadata.BigIntAttributeMetadata big => (big.MinValue, big.MaxValue),
                Microsoft.Xrm.Sdk.Metadata.DecimalAttributeMetadata number => (number.MinValue, number.MaxValue),
                Microsoft.Xrm.Sdk.Metadata.DoubleAttributeMetadata real => (DecimalOf(real.MinValue), DecimalOf(real.MaxValue)),
                Microsoft.Xrm.Sdk.Metadata.MoneyAttributeMetadata money => (DecimalOf(money.MinValue), DecimalOf(money.MaxValue)),
                _ => (null, null),
            };
            var targets = (attribute as Microsoft.Xrm.Sdk.Metadata.LookupAttributeMetadata)?.Targets?
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToArray();
            var options = (attribute as Microsoft.Xrm.Sdk.Metadata.EnumAttributeMetadata)?.OptionSet?.Options?
                .Where(o => o?.Value is not null)
                .Select(o => o.Value!.Value)
                .ToArray();
            columns[attribute.LogicalName] = new ColumnMetadata(
                attribute.LogicalName, attribute.AttributeType?.ToString(), attribute.IsValidForUpdate, attribute.IsSecured, maxLength,
                range.Min, range.Max, targets, options, attribute.ColumnNumber, attribute.IsAuditEnabled?.Value,
                attribute.IsValidForCreate,
                (attribute as Microsoft.Xrm.Sdk.Metadata.DateTimeAttributeMetadata)?.DateTimeBehavior?.Value,
                attribute.SourceType);
        }

        return columns;

        // A double bound as a decimal; null when no decimal holds it (the reader then treats the bound as not stated).
        static decimal? DecimalOf(double? value) =>
            value is { } real && double.IsFinite(real) && Math.Abs(real) < 7.9e28 ? (decimal)real : null;
    }

    /// <summary>
    /// Maps a raw Dataverse <c>sprk_document</c> <see cref="Entity"/> to the read-model
    /// <see cref="DocumentEntity"/>. Pure (no ServiceClient / no I/O) and uses no instance state,
    /// so it is <c>public static</c> for direct testability — the SAME precedent as
    /// <see cref="StageAnalysisRegardingFields"/> (this file) and <c>TodoRegardingBuilder
    /// .ApplyResolverFieldsAsync</c>: a test constructs a real <see cref="Entity"/> with real
    /// Dataverse-typed attribute values (<see cref="OptionSetValue"/> for Choice columns, etc.) and
    /// calls this method directly, avoiding the tests/CLAUDE.md B8 ban on internal/reflection tests.
    /// </summary>
    /// <remarks>
    /// Task 021 fail-then-pass regression (spaarkeai-word-add-in-r1): <c>sprk_documenttype</c> is a
    /// Choice (Picklist) column — verified live 2026-09-12 — not free text. Reading it via
    /// <c>entity.GetAttributeValue&lt;string&gt;("sprk_documenttype")</c> throws
    /// <see cref="InvalidCastException"/> for any entity where the attribute is present, because the
    /// underlying stored value is an <see cref="OptionSetValue"/>, not a <see cref="string"/>. Fixed
    /// by preferring <c>entity.FormattedValues</c> (the SDK populates this on <c>Retrieve</c> with the
    /// Choice's display label) and falling back to the raw numeric value only when no formatted value
    /// is present. See <c>tests/unit/domain/Dataverse/DocumentEntityMappingTests.cs</c> for the
    /// regression test, which fails on the pre-fix line and passes on this one.
    /// </remarks>
    public static DocumentEntity MapToDocumentEntity(Entity entity)
    {
        // Handle ContainerId which could be either a lookup (EntityReference) or text field (string)
        string? containerId = null;
        if (entity.Contains("sprk_containerid"))
        {
            var containerValue = entity["sprk_containerid"];
            if (containerValue is EntityReference entityRef)
            {
                containerId = entityRef.Id.ToString();
            }
            else if (containerValue is string strValue)
            {
                containerId = strValue;
            }
        }

        return new DocumentEntity
        {
            Id = entity.Id.ToString(),
            Name = entity.GetAttributeValue<string>("sprk_documentname") ?? "Untitled",
            Description = entity.GetAttributeValue<string>("sprk_documentdescription"),
            ContainerId = containerId,
            HasFile = entity.GetAttributeValue<bool>("sprk_hasfile"),
            FileName = entity.GetAttributeValue<string>("sprk_filename"),
            FileSize = entity.Contains("sprk_filesize") ? (long?)entity.GetAttributeValue<int>("sprk_filesize") : null,
            MimeType = entity.GetAttributeValue<string>("sprk_mimetype"),
            GraphItemId = entity.GetAttributeValue<string>("sprk_graphitemid"),
            GraphDriveId = entity.GetAttributeValue<string>("sprk_graphdriveid"),
            Status = (DocumentStatus)(entity.GetAttributeValue<OptionSetValue>("statuscode")?.Value ?? 1),
            CreatedOn = entity.GetAttributeValue<DateTime>("createdon"),
            ModifiedOn = entity.GetAttributeValue<DateTime>("modifiedon"),

            // GitHub #3677: the person who created the document, never createdby (the BFF's application user on most rows).
            // Null when the column is empty or was not selected.
            CreatedBy = CreatorPersonName(entity),

            // GitHub #3677: the modifiedby user when that user is a person, else the stamped modifier person, else null — never
            // the application user. Null when the columns were not selected.
            ModifiedBy = ModifierName(entity),

            // Document Profile fields (task 021 / FR-07). GetAttributeValue<T> returns default(T) for
            // any column not in the caller's ColumnSet, so this is safe to populate unconditionally
            // across every caller of MapToDocumentEntity (list paths included) — callers that didn't
            // select these columns simply get null back, exactly as before this change.
            //
            // sprk_filesummary / sprk_filetldr / sprk_filekeywords are Memo columns (verified live
            // 2026-09-12) — stored as plain strings, so GetAttributeValue<string> is correct as-is.
            Summary = entity.GetAttributeValue<string>("sprk_filesummary"),
            Tldr = entity.GetAttributeValue<string>("sprk_filetldr"),
            Keywords = entity.GetAttributeValue<string>("sprk_filekeywords"),
            // sprk_documenttype is a Choice (Picklist) column — verified live 2026-09-12, corroborated
            // by the writer at line ~850 (`new OptionSetValue(request.DocumentType.Value)`). The
            // originally-shipped `entity.GetAttributeValue<string>("sprk_documenttype")` cast an
            // OptionSetValue directly to string and threw InvalidCastException for any entity where
            // the attribute was present — reachable from GET /api/v1/documents/{id} AND from
            // VisualizationService's Find Similar entry point (GetDocumentAsync is its unconditional
            // Step 1). Fixed: prefer the SDK-populated FormattedValues label (what the pane displays);
            // fall back to the raw numeric value, stringified, only when no label is available. Never
            // read as <string> or <OptionSetValue> without going through FormattedValues first — see
            // tests/unit/domain/Dataverse/DocumentEntityMappingTests.cs for the fail-then-pass proof.
            DocumentType = entity.FormattedValues.TryGetValue("sprk_documenttype", out var documentTypeLabel)
                ? documentTypeLabel
                : entity.GetAttributeValue<OptionSetValue>("sprk_documenttype")?.Value.ToString(),
            SummaryStatus = entity.Contains("sprk_filesummarystatus")
                ? entity.GetAttributeValue<OptionSetValue>("sprk_filesummarystatus")?.Value
                : null,

            // Search index tracking (multi-container-multi-index-r1 + R3 FR-3H3.2 dual-write) — used
            // by VisualizationService to bind the correct SearchClient for Find Similar against
            // multi-index environments. Legacy SearchIndexed + SearchIndexedOn preserved per
            // spec line 366; new SearchIndexQueuedOn + SearchIndexCompletedOn are the canonical
            // lifecycle markers post-R3.
            SearchIndexed = entity.Contains("sprk_searchindexed") ? entity.GetAttributeValue<bool>("sprk_searchindexed") : null,
            SearchIndexName = entity.GetAttributeValue<string>("sprk_searchindexname"),
            SearchIndexedOn = entity.Contains("sprk_searchindexedon") ? entity.GetAttributeValue<DateTime>("sprk_searchindexedon") : null,
            SearchIndexQueuedOn = entity.Contains("sprk_searchindexqueuedon") ? entity.GetAttributeValue<DateTime>("sprk_searchindexqueuedon") : null,
            SearchIndexCompletedOn = entity.Contains("sprk_searchindexcompletedon") ? entity.GetAttributeValue<DateTime>("sprk_searchindexcompletedon") : null
        };
    }

    /// <summary>
    /// The display name of the person in <see cref="RecordCreatorPersonColumn.LogicalName"/>: the SDK's formatted value for the
    /// lookup, else the reference's own name. Null when the column is empty, was not selected, or the reference carries no name;
    /// never falls back to <c>createdby</c> (GitHub #3677).
    /// </summary>
    private static string? CreatorPersonName(Entity entity) => LookupName(entity, RecordCreatorPersonColumn.LogicalName);

    /// <summary>
    /// The display name of a lookup: the SDK's formatted value, else the reference's own name. Null when the column is empty, was
    /// not selected, or the reference carries no name.
    /// </summary>
    private static string? LookupName(Entity entity, string column)
    {
        var name = entity.FormattedValues.TryGetValue(column, out var formatted)
            ? formatted
            : entity.GetAttributeValue<EntityReference>(column)?.Name;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>
    /// "Modified by" of a document row (GitHub #3677, owner decision 2026-12-07): (a) the <c>modifiedby</c> user's name when that
    /// user is a PERSON — the link of <see cref="AddModifierLink"/> matched a user with no <c>applicationid</c> — because a person's
    /// direct edit (a form, a client write) is then the latest change; (b) otherwise the stamped
    /// <see cref="DocumentModifierPersonColumn.LogicalName"/> person's name; (c) otherwise null. Never the application user: a
    /// <c>modifiedby</c> that is an application user, or a row read without the link, falls through to (b).
    /// </summary>
    private static string? ModifierName(Entity entity)
    {
        var linked = entity.Contains(ModifierLinkAlias + ".systemuserid");
        var hasApplicationId = entity.Contains(ModifierLinkAlias + ".applicationid");
        var accessMode = entity.GetAttributeValue<AliasedValue>(ModifierLinkAlias + ".accessmode")?.Value switch
        {
            OptionSetValue option => option.Value,
            int number => number,
            _ => (int?)null,
        };
        // A person is a user with no applicationid AND an interactive access mode: SYSTEM / INTEGRATION and the other non-interactive
        // service accounts have no applicationid either (SystemUserPerson, owner rule 2026-10-13). A disabled person still shows.
        if (linked && SystemUserPerson.IsPerson(hasApplicationId, accessMode))
        {
            var person = LookupName(entity, "modifiedby")
                         ?? (entity.GetAttributeValue<AliasedValue>(ModifierLinkAlias + ".fullname")?.Value as string);
            if (!string.IsNullOrWhiteSpace(person))
                return person;
        }

        return LookupName(entity, DocumentModifierPersonColumn.LogicalName);
    }

    // ========================================
    // Office Add-in Operations (SDAP Project)
    // ========================================

    public async Task<Guid> CreateProcessingJobAsync(object request, CancellationToken ct = default)
    {
        var entity = new Entity("sprk_processingjob");

        // Use dynamic/reflection to get properties from request object
        var props = request.GetType().GetProperties();
        foreach (var prop in props)
        {
            var value = prop.GetValue(request);
            if (value == null) continue;

            var fieldName = $"sprk_{prop.Name.ToLower()}";

            try
            {
                if (value is Guid guidValue)
                {
                    // Lookup fields require an EntityReference, not a bare Guid — the same shape of
                    // special case the OptionSet fields below already need. sprk_initiatedby is the
                    // creator lookup (spaarkeai-word-add-in-r1 task 067): it records WHICH Dataverse
                    // user asked for this job, so job status can be authorized after the in-memory
                    // entry is gone. Assigning a raw Guid to a lookup attribute throws, and the caller
                    // catches and silently falls back to an in-memory-only job — so getting this wrong
                    // would disable job durability rather than fail loudly.
                    entity[fieldName] = ProcessingJobGuidValue(fieldName, guidValue, onCreate: true);
                }
                else if (value is decimal decimalValue)
                {
                    entity[fieldName] = decimalValue;
                }
                else if (value is double doubleValue)
                {
                    entity[fieldName] = doubleValue;
                }
                else if (value is long longValue)
                {
                    entity[fieldName] = (int)longValue; // Cast long to int for Dataverse
                }
                else if (value is int intValue)
                {
                    // Choice (OptionSet) fields require OptionSetValue wrapper
                    if (fieldName == "sprk_status")
                    {
                        entity[fieldName] = new OptionSetValue(intValue);
                        _logger.LogDebug("Set {FieldName} = OptionSetValue({Value})", fieldName, intValue);
                    }
                    else if (fieldName == "sprk_jobtype")
                    {
                        // Log the JobType value being set for debugging
                        _logger.LogInformation("Setting sprk_jobtype = {Value} (as OptionSetValue)", intValue);
                        entity[fieldName] = new OptionSetValue(intValue);
                    }
                    else
                    {
                        entity[fieldName] = intValue;
                    }
                }
                else if (value is bool boolValue)
                {
                    entity[fieldName] = boolValue;
                }
                else if (value is DateTime dateValue)
                {
                    entity[fieldName] = dateValue;
                }
                else if (value is string strValue)
                {
                    entity[fieldName] = strValue;
                }
                else
                {
                    _logger.LogWarning("Unhandled property type for {PropName}: {Type}", prop.Name, value.GetType().FullName);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error setting field {FieldName} with value {Value} of type {Type}",
                    fieldName, value, value?.GetType().FullName);
                throw;
            }
        }

        entity["statecode"] = new OptionSetValue(0); // Active

        var jobId = await _serviceClient.CreateAsync(entity, ct);
        _logger.LogInformation("ProcessingJob created with ID: {JobId}", jobId);
        return jobId;
    }

    /// <summary>
    /// The value <see cref="CreateProcessingJobAsync"/> / <see cref="UpdateProcessingJobAsync"/> write for a <see cref="Guid"/>
    /// property: a lookup column needs an <see cref="EntityReference"/> (Dataverse refuses a bare Guid there), any other column
    /// takes the Guid as is.
    /// </summary>
    /// <remarks>
    /// <c>sprk_initiatedby</c> → <c>systemuser</c> on create only, as before (spaarkeai-word-add-in-r1 task 067; the Office update
    /// path never sends it, and its behaviour is unchanged). <c>sprk_servicerequest</c> → <c>sprk_servicerequest</c> and
    /// <c>sprk_outputdocument</c> → <c>sprk_document</c> on create and update: the intake-run lookups added by
    /// spaarke-intake-pipeline-r1 task 011, which these mappers sent as bare Guids (task 011 finding 1, fixed in task 013).
    /// </remarks>
    internal static object ProcessingJobGuidValue(string fieldName, Guid value, bool onCreate) => fieldName switch
    {
        "sprk_initiatedby" when onCreate => new EntityReference("systemuser", value),
        "sprk_servicerequest" => new EntityReference("sprk_servicerequest", value),
        "sprk_outputdocument" => new EntityReference("sprk_document", value),
        _ => value,
    };

    public async Task UpdateProcessingJobAsync(Guid id, object request, CancellationToken ct = default)
    {
        var entity = new Entity("sprk_processingjob", id);

        var props = request.GetType().GetProperties();
        foreach (var prop in props)
        {
            var value = prop.GetValue(request);
            if (value == null) continue;

            var fieldName = $"sprk_{prop.Name.ToLower()}";

            try
            {
                if (value is Guid guidValue)
                {
                    entity[fieldName] = ProcessingJobGuidValue(fieldName, guidValue, onCreate: false);
                }
                else if (value is decimal decimalValue)
                {
                    entity[fieldName] = decimalValue;
                }
                else if (value is double doubleValue)
                {
                    entity[fieldName] = doubleValue;
                }
                else if (value is long longValue)
                {
                    entity[fieldName] = (int)longValue; // Cast long to int for Dataverse
                }
                else if (value is int intValue)
                {
                    // Choice (OptionSet) fields require OptionSetValue wrapper
                    if (fieldName == "sprk_status")
                    {
                        entity[fieldName] = new OptionSetValue(intValue);
                    }
                    else if (fieldName == "sprk_jobtype")
                    {
                        _logger.LogDebug("Updating sprk_jobtype = {Value} (as OptionSetValue)", intValue);
                        entity[fieldName] = new OptionSetValue(intValue);
                    }
                    else
                    {
                        entity[fieldName] = intValue;
                    }
                }
                else if (value is bool boolValue)
                {
                    entity[fieldName] = boolValue;
                }
                else if (value is DateTime dateValue)
                {
                    entity[fieldName] = dateValue;
                }
                else if (value is string strValue)
                {
                    entity[fieldName] = strValue;
                }
                else
                {
                    _logger.LogWarning("Unhandled property type for {PropName}: {Type}", prop.Name, value.GetType().FullName);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating field {FieldName} with value {Value} of type {Type}",
                    fieldName, value, value?.GetType().FullName);
                throw;
            }
        }

        await _serviceClient.UpdateAsync(entity, ct);
        _logger.LogInformation("ProcessingJob {JobId} updated", id);
    }

    /// <summary>
    /// Reads a ProcessingJob, resolving the job's CREATOR to an Entra object id in the same round trip.
    /// </summary>
    /// <remarks>
    /// spaarkeai-word-add-in-r1 task 067 (finding F5). This used a plain <c>RetrieveAsync</c> and returned
    /// no creator at all, which is why the job-status authorization checks had nothing to compare a caller
    /// against and (until this task) waved everyone through. It is now a <c>QueryExpression</c> with a
    /// LEFT OUTER join onto <c>systemuser</c>, so the creator's <c>azureactivedirectoryobjectid</c> comes
    /// back with the row rather than costing a second round trip on a polled path.
    /// <para>
    /// <b>Why the OID and not the systemuserid.</b> <c>sprk_initiatedby</c> necessarily stores a
    /// systemuser reference, but every ownership comparison upstream is against the Entra OID that
    /// <c>OfficeAuthFilter</c> extracts from the token. Resolving the join here means the two sides of that
    /// comparison are the same identity currency by construction, instead of two namespaces that happen to
    /// line up. Canonicalized bare-lowercase per ADR-044.
    /// </para>
    /// <para>
    /// The join is LEFT OUTER on purpose: rows created before the creator was persisted still return, with
    /// a null <c>InitiatedByOid</c>. The caller refuses those (the legacy-row rule) — that decision belongs
    /// upstream, not in this reader, which reports honestly rather than filtering.
    /// </para>
    /// </remarks>
    public async Task<ProcessingJobRecord?> GetProcessingJobAsync(Guid id, CancellationToken ct = default)
    {
        const string initiatorAlias = "initiator";

        var query = new QueryExpression("sprk_processingjob")
        {
            ColumnSet = new ColumnSet(ProcessingJobColumns),
            TopCount = 1,
            NoLock = true
        };
        query.Criteria.AddCondition("sprk_processingjobid", ConditionOperator.Equal, id);

        var initiator = query.AddLink("systemuser", "sprk_initiatedby", "systemuserid", JoinOperator.LeftOuter);
        initiator.EntityAlias = initiatorAlias;
        initiator.Columns = new ColumnSet("azureactivedirectoryobjectid");

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        var entity = results.Entities.FirstOrDefault();

        return entity == null
            ? null
            : ToProcessingJobRecord(entity) with
            {
                InitiatedByOid = ExtractAliasedGuid(entity, $"{initiatorAlias}.azureactivedirectoryobjectid")
            };
    }

    /// <summary>
    /// The <c>sprk_processingjob</c> columns both job reads return. Task 060 added <c>sprk_currentstage</c>,
    /// <c>sprk_result</c> (the Office save's own view of its job), the error columns and the two timestamps; the
    /// Office job's effective state is read from them.
    /// </summary>
    private static readonly string[] ProcessingJobColumns =
    {
        "sprk_name", "sprk_jobtype", "sprk_status", "sprk_progress", "sprk_currentstage", "sprk_idempotencykey",
        "sprk_correlationid", "sprk_initiatedby", "sprk_result", "sprk_errorcode", "sprk_errormessage", "createdon",
        "sprk_completeddate"
    };

    private static ProcessingJobRecord ToProcessingJobRecord(Entity entity) => new()
    {
        Id = entity.Id,
        Name = entity.GetAttributeValue<string>("sprk_name"),
        JobType = entity.GetAttributeValue<OptionSetValue>("sprk_jobtype")?.Value,
        Status = entity.GetAttributeValue<OptionSetValue>("sprk_status")?.Value,
        Progress = entity.GetAttributeValue<int?>("sprk_progress"),
        CurrentStage = entity.GetAttributeValue<string>("sprk_currentstage"),
        IdempotencyKey = entity.GetAttributeValue<string>("sprk_idempotencykey"),
        CorrelationId = entity.GetAttributeValue<string>("sprk_correlationid"),
        InitiatedBy = entity.GetAttributeValue<EntityReference>("sprk_initiatedby")?.Id,
        Result = entity.GetAttributeValue<string>("sprk_result"),
        ErrorCode = entity.GetAttributeValue<string>("sprk_errorcode"),
        ErrorMessage = entity.GetAttributeValue<string>("sprk_errormessage"),
        CreatedOn = entity.GetAttributeValue<DateTime?>("createdon"),
        CompletedDate = entity.GetAttributeValue<DateTime?>("sprk_completeddate"),
    };

    /// <summary>
    /// Reads an aliased join column as a canonical bare-lowercase GUID string (ADR-044), or null when the
    /// join produced no row. Kept explicit because an aliased value arrives wrapped in
    /// <see cref="AliasedValue"/> and silently reads as null if unwrapped.
    /// </summary>
    private static string? ExtractAliasedGuid(Entity entity, string aliasedAttributeName)
    {
        if (!entity.Contains(aliasedAttributeName))
        {
            return null;
        }

        var aliased = entity[aliasedAttributeName] as AliasedValue;
        return aliased?.Value switch
        {
            Guid g when g != Guid.Empty => g.ToString("D"),
            string s when Guid.TryParse(s, out var parsed) && parsed != Guid.Empty => parsed.ToString("D"),
            _ => null
        };
    }

    public async Task<ProcessingJobRecord?> GetProcessingJobByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default)
    {
        var query = new QueryExpression("sprk_processingjob")
        {
            ColumnSet = new ColumnSet(ProcessingJobColumns),
            Criteria = new FilterExpression
            {
                Conditions =
                {
                    new ConditionExpression("sprk_idempotencykey", ConditionOperator.Equal, idempotencyKey)
                }
            },
            TopCount = 1
        };
        // The NEWEST row with this key decides (spaarkeai-word-add-in-r1 task 039). A key can carry several rows
        // once a failed attempt is retried, and the caller treats a Failed/Cancelled row as "not performed" — so
        // an unordered TOP 1 could return the old failed row and re-run a save whose retry already completed.
        query.AddOrder("createdon", OrderType.Descending);

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        var entity = results.Entities.FirstOrDefault();

        return entity == null ? null : ToProcessingJobRecord(entity);
    }

    /// <inheritdoc />
    public async Task<ProcessingJobRecord?> GetCallersProcessingJobByIdempotencyKeyAsync(
        string idempotencyKey, string initiatorObjectId, CancellationToken ct = default)
    {
        const string initiatorAlias = "initiator";
        if (!Guid.TryParse(initiatorObjectId, out var initiatorOid))
            return null; // not an Entra object id: no row can name it as its initiator

        var query = new QueryExpression("sprk_processingjob")
        {
            ColumnSet = new ColumnSet(ProcessingJobColumns),
            TopCount = 1,
        };
        query.Criteria.AddCondition("sprk_idempotencykey", ConditionOperator.Equal, idempotencyKey);
        // The caller's rows only (task 121): an INNER join to the initiating systemuser, matched on the caller's Entra object
        // id. A row that records no initiator is nobody's duplicate.
        var initiator = query.AddLink("systemuser", "sprk_initiatedby", "systemuserid", JoinOperator.Inner);
        initiator.EntityAlias = initiatorAlias;
        initiator.Columns = new ColumnSet("azureactivedirectoryobjectid");
        // includes disabled: this join only narrows the answer to job rows the caller themself initiated (an ownership
        // match on the row's sprk_initiatedby), so it returns the caller's own job status and nothing else; it resolves
        // no identity and grants no access to anyone else's rows.
        initiator.LinkCriteria.AddCondition("azureactivedirectoryobjectid", ConditionOperator.Equal, initiatorOid);
        // The caller's NEWEST row with this key decides (task 039).
        query.AddOrder("createdon", OrderType.Descending);

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        var entity = results.Entities.FirstOrDefault();

        return entity == null
            ? null
            : ToProcessingJobRecord(entity) with
            {
                InitiatedByOid = ExtractAliasedGuid(entity, $"{initiatorAlias}.azureactivedirectoryobjectid")
            };
    }

    /// <summary>
    /// The request property an artifact create maps to <c>ownerid</c> (a team) — task 146. A create without it is
    /// REFUSED: an app-only create would be owned by the application user in the root business unit, readable only
    /// through root depth, and outside its document's team.
    /// </summary>
    public const string ArtifactOwningTeamProperty = "OwningTeamId";

    /// <summary>
    /// The request property an artifact create maps to <c>sprk_createdbyperson</c> (a <c>systemuser</c>) — task 146 c1-r1,
    /// owner round 13 item 9: the person who asked, since the create is app-only. Optional (a writer acting for nobody).
    /// </summary>
    public const string ArtifactCreatedByPersonProperty = "CreatedByPersonId";

    public async Task<Guid> CreateEmailArtifactAsync(object request, CancellationToken ct = default)
    {
        var entity = new Entity("sprk_emailartifact");

        var props = request.GetType().GetProperties();
        foreach (var prop in props)
        {
            var value = prop.GetValue(request);
            if (value == null) continue;

            // Special handling for DocumentId lookup field
            // TEMPORARILY SKIP - debugging "Entity does not exist" error
            // TRACKED: GitHub #233 - Re-enable once Document lookup issue resolved
            if (prop.Name == "DocumentId")
            {
                // Skip setting the Document lookup for now to test if other fields work
                continue;
            }

            // unified-access-control-r2 task 146: the artifact is owned like its document — an owner TEAM the caller
            // resolved (never a generic "sprk_owningteamid" column, which does not exist).
            if (prop.Name == ArtifactOwningTeamProperty)
            {
                if (value is Guid owningTeamId && owningTeamId != Guid.Empty)
                    entity["ownerid"] = new EntityReference("team", owningTeamId);
                continue;
            }

            // Task 146 c1-r1: the person who asked (a systemuser), never a generic "sprk_createdbypersonid" column.
            if (prop.Name == ArtifactCreatedByPersonProperty)
            {
                RecordCreatorPersonColumn.StampIfKnown(entity, value as Guid?);
                continue;
            }

            // Special handling for Priority option set field
            // Option set fields require OptionSetValue, not plain int
            if (prop.Name == "Priority")
            {
                if (value is int priorityInt)
                {
                    entity["sprk_priority"] = new OptionSetValue(priorityInt);
                }
                continue;
            }

            var fieldName = $"sprk_{prop.Name.ToLower()}";

            if (value is Guid gv)
            {
                entity[fieldName] = gv;
            }
            else if (value is int intValue)
            {
                // Generic int fields (not option sets)
                entity[fieldName] = intValue;
            }
            else if (value is bool boolValue)
            {
                entity[fieldName] = boolValue;
            }
            else if (value is DateTime dateValue)
            {
                entity[fieldName] = dateValue;
            }
            else if (value is string strValue)
            {
                entity[fieldName] = strValue;
            }
        }

        entity["statecode"] = new OptionSetValue(0); // Active
        RequireArtifactOwner(entity);

        var artifactId = await _serviceClient.CreateAsync(entity, ct);
        _logger.LogInformation("EmailArtifact created with ID: {ArtifactId}", artifactId);
        return artifactId;
    }

    private static void RequireArtifactOwner(Entity entity)
    {
        if (!entity.Contains("ownerid"))
        {
            throw new InvalidOperationException(
                $"A {entity.LogicalName} create must carry an owner team ({ArtifactOwningTeamProperty}) resolved from its "
                + "document; refusing to create it app-owned (task 146).");
        }
    }

    public async Task<object?> GetEmailArtifactAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _serviceClient.RetrieveAsync(
            "sprk_emailartifact",
            id,
            new ColumnSet("sprk_name", "sprk_subject", "sprk_sender", "sprk_document"),
            ct);

        if (entity == null) return null;

        return new
        {
            Id = entity.Id,
            Name = entity.GetAttributeValue<string>("sprk_name"),
            Subject = entity.GetAttributeValue<string>("sprk_subject"),
            Sender = entity.GetAttributeValue<string>("sprk_sender"),
            DocumentId = entity.GetAttributeValue<EntityReference>("sprk_document")?.Id
        };
    }

    public async Task<Guid> CreateAttachmentArtifactAsync(object request, CancellationToken ct = default)
    {
        var entity = new Entity("sprk_attachmentartifact");

        var props = request.GetType().GetProperties();
        foreach (var prop in props)
        {
            var value = prop.GetValue(request);
            if (value == null) continue;

            // Special handling for DocumentId lookup field
            // TEMPORARILY SKIP - debugging "Entity does not exist" error
            // TRACKED: GitHub #233 - Re-enable once Document lookup issue resolved
            if (prop.Name == "DocumentId")
            {
                // Skip setting the Document lookup for now to test if other fields work
                continue;
            }

            // unified-access-control-r2 task 146: the artifact is owned like its document — an owner TEAM the caller
            // resolved (never a generic "sprk_owningteamid" column, which does not exist).
            if (prop.Name == ArtifactOwningTeamProperty)
            {
                if (value is Guid owningTeamId && owningTeamId != Guid.Empty)
                    entity["ownerid"] = new EntityReference("team", owningTeamId);
                continue;
            }

            // Task 146 c1-r1: the person who asked (a systemuser), never a generic "sprk_createdbypersonid" column.
            if (prop.Name == ArtifactCreatedByPersonProperty)
            {
                RecordCreatorPersonColumn.StampIfKnown(entity, value as Guid?);
                continue;
            }

            var fieldName = $"sprk_{prop.Name.ToLower()}";

            if (value is Guid gv)
            {
                entity[fieldName] = gv;
            }
            else if (value is int intValue)
            {
                // Choice (OptionSet) fields require OptionSetValue wrapper
                if (fieldName == "sprk_status" || fieldName == "sprk_jobtype")
                {
                    entity[fieldName] = new OptionSetValue(intValue);
                }
                else
                {
                    entity[fieldName] = intValue;
                }
            }
            else if (value is bool boolValue)
            {
                entity[fieldName] = boolValue;
            }
            else if (value is DateTime dateValue)
            {
                entity[fieldName] = dateValue;
            }
            else if (value is string strValue)
            {
                entity[fieldName] = strValue;
            }
        }

        entity["statecode"] = new OptionSetValue(0); // Active
        RequireArtifactOwner(entity);

        var artifactId = await _serviceClient.CreateAsync(entity, ct);
        _logger.LogInformation("AttachmentArtifact created with ID: {ArtifactId}", artifactId);
        return artifactId;
    }

    public async Task<object?> GetAttachmentArtifactAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _serviceClient.RetrieveAsync(
            "sprk_attachmentartifact",
            id,
            new ColumnSet("sprk_name", "sprk_originalfilename", "sprk_contenttype",
                           "sprk_document", "sprk_emailartifact"),
            ct);

        if (entity == null) return null;

        return new
        {
            Id = entity.Id,
            Name = entity.GetAttributeValue<string>("sprk_name"),
            OriginalFilename = entity.GetAttributeValue<string>("sprk_originalfilename"),
            ContentType = entity.GetAttributeValue<string>("sprk_contenttype"),
            DocumentId = entity.GetAttributeValue<EntityReference>("sprk_document")?.Id,
            EmailArtifactId = entity.GetAttributeValue<EntityReference>("sprk_emailartifact")?.Id
        };
    }

    // ========================================
    // Event Management Operations (Events and Workflow Automation R1)
    // NOTE: Events route to DataverseWebApiService (GraphModule DI); this SDK impl is NEVER a legitimate
    // binding for them. Every method here THROWS NotImplementedException so a mis-route (a consumer injecting
    // the composite IDataverseService instead of IEventDataverseService) fails LOUD. Previously the query
    // methods returned silent-empty (LogWarning + empty) — that masked exactly such a mis-route as "no data"
    // and shipped the DEF-1 latent bug (TodoGenerationService silently generated zero To Dos). RED-4 B
    // (2026-08-16) converted the silent-empty stubs to throw, after DEF-1 was rerouted in smart-todo-r5.
    // ========================================

    public Task<(EventEntity[] Items, int TotalCount)> QueryEventsAsync(
        int? regardingRecordType = null,
        Guid? regardingRecordId = null,
        Guid? eventTypeId = null,
        int? statusCode = null,
        int? priority = null,
        DateTime? dueDateFrom = null,
        DateTime? dueDateTo = null,
        int skip = 0,
        int top = 50,
        Guid? ownerUserId = null,
        IReadOnlyCollection<int>? excludeStatusCodes = null,
        CancellationToken ct = default)
    {
        // RED-4 B: fail LOUD on mis-route (see section banner). Inject IEventDataverseService, not the composite.
        throw new NotImplementedException("QueryEventsAsync is implemented in DataverseWebApiService. Inject IEventDataverseService (not the composite IDataverseService).");
    }

    public Task<(EventEntity[] Items, int TotalCount)> QueryEventsAsCallerAsync(
        Guid callerSystemUserId,
        int? regardingRecordType = null,
        Guid? regardingRecordId = null,
        Guid? regardingRecordTypeRefId = null,
        Guid? eventTypeId = null,
        int? statusCode = null,
        int? priority = null,
        DateTime? dueDateFrom = null,
        DateTime? dueDateTo = null,
        int skip = 0,
        int top = 50,
        EventOwnershipScope? mine = null,
        CancellationToken ct = default)
    {
        // RED-4 B: fail LOUD on mis-route (see section banner). Inject IEventDataverseService, not the composite.
        // unified-access-control-r2 task 159: a silent-empty stub here would read as "the caller may see nothing".
        throw new NotImplementedException("QueryEventsAsCallerAsync is implemented in DataverseWebApiService. Inject IEventDataverseService (not the composite IDataverseService).");
    }

    public Task<EventEntity?> GetEventAsync(Guid id, CancellationToken ct = default)
    {
        // RED-4 B: fail LOUD on mis-route (see section banner). Inject IEventDataverseService, not the composite.
        throw new NotImplementedException("GetEventAsync is implemented in DataverseWebApiService. Inject IEventDataverseService (not the composite IDataverseService).");
    }

    public Task UpdateEventStatusAsync(Guid id, int statusCode, DateOnly? completedDate = null, CancellationToken ct = default)
    {
        // Stub: Not implemented in ServiceClient version - use DataverseWebApiService
        throw new NotImplementedException("UpdateEventStatusAsync is implemented in DataverseWebApiService. Configure DI to use Web API implementation.");
    }

    public Task<Guid> CreateEventLogAsync(Guid eventId, int action, string? description, Guid? owningTeamId, Guid? createdByPersonId = null, CancellationToken ct = default)
    {
        // Stub: Not implemented in ServiceClient version - use DataverseWebApiService
        throw new NotImplementedException("CreateEventLogAsync is implemented in DataverseWebApiService. Configure DI to use Web API implementation.");
    }

    // ========================================
    // Field Mapping Operations (Events and Workflow Automation R1)
    // NOTE: Field-mapping routes to DataverseWebApiService (GraphModule DI); like the event methods above,
    // every method here THROWS on a mis-route (inject IFieldMappingDataverseService, not the composite).
    // RED-4 B (2026-08-16) converted the former silent-empty query stubs to throw.
    // ========================================

    public Task<FieldMappingProfileEntity[]> QueryFieldMappingProfilesAsync(CancellationToken ct = default)
    {
        // RED-4 B: fail LOUD on mis-route. Inject IFieldMappingDataverseService, not the composite.
        throw new NotImplementedException("QueryFieldMappingProfilesAsync is implemented in DataverseWebApiService. Inject IFieldMappingDataverseService (not the composite IDataverseService).");
    }

    public Task<FieldMappingProfileEntity?> GetFieldMappingProfileAsync(
        string sourceEntity,
        string targetEntity,
        CancellationToken ct = default)
    {
        // RED-4 B: fail LOUD on mis-route. Inject IFieldMappingDataverseService, not the composite.
        throw new NotImplementedException("GetFieldMappingProfileAsync is implemented in DataverseWebApiService. Inject IFieldMappingDataverseService (not the composite IDataverseService).");
    }

    public Task<FieldMappingRuleEntity[]> GetFieldMappingRulesAsync(
        Guid profileId,
        bool activeOnly = true,
        CancellationToken ct = default)
    {
        // RED-4 B: fail LOUD on mis-route. Inject IFieldMappingDataverseService, not the composite.
        throw new NotImplementedException("GetFieldMappingRulesAsync is implemented in DataverseWebApiService. Inject IFieldMappingDataverseService (not the composite IDataverseService).");
    }

    public Task<Dictionary<string, object?>> RetrieveRecordFieldsAsync(
        string entityLogicalName,
        Guid recordId,
        string[] fields,
        CancellationToken ct = default)
    {
        // Stub: Not implemented in ServiceClient version - use DataverseWebApiService
        throw new NotImplementedException("RetrieveRecordFieldsAsync is implemented in DataverseWebApiService. Configure DI to use Web API implementation.");
    }

    public Task<Guid[]> QueryChildRecordIdsAsync(
        string childEntityLogicalName,
        string parentLookupField,
        Guid parentRecordId,
        CancellationToken ct = default)
    {
        // Stub: Not implemented in ServiceClient version - use DataverseWebApiService
        throw new NotImplementedException("QueryChildRecordIdsAsync is implemented in DataverseWebApiService. Configure DI to use Web API implementation.");
    }

    /// <summary>
    /// Not implemented here by design — <see cref="DataverseWebApiService"/> is the SINGLE live
    /// implementation of this method. Inject <see cref="IFieldMappingDataverseService"/>, not the
    /// composite <see cref="IDataverseService"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Completes interim-hardening item <b>B3</b> ("ONE live impl; route through the narrow interface"),
    /// which RED-4 B left unfinished: this method was the last <see cref="IFieldMappingDataverseService"/>
    /// member live in BOTH impls, so the same operation ran on a different implementation depending on
    /// which alias the consumer injected — the drift class that produced the DEF-2 landmine. The composite
    /// route had exactly one caller (<c>FinanceRollupService</c>), now on the narrow interface.
    /// </para>
    /// <para>
    /// The deleted body was an OData PATCH via <c>ExecuteWebRequest</c>, including a <c>Clone()</c>+
    /// <c>CallerId</c> impersonation branch added for email-intelligence task 031 (FR-10). That branch was
    /// never reached: the live impersonated write goes <c>UpdateRecordActionCore</c> →
    /// <see cref="IFieldMappingDataverseService"/> → <see cref="DataverseWebApiService"/>, which stamps
    /// <c>MSCRMCallerID</c> on the PATCH. Impersonation capability is therefore unchanged. Recover the
    /// implementation from git (<c>4aca6d65a</c>) if the SDK path is ever made primary — see
    /// <c>projects/dataverse-access-unification-r1/</c> (PAUSED).
    /// </para>
    /// </remarks>
    public Task UpdateRecordFieldsAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        CancellationToken ct = default,
        Guid? impersonateSystemUserId = null)
    {
        // RED-4 B: fail LOUD on mis-route. Inject IFieldMappingDataverseService, not the composite.
        throw new NotImplementedException("UpdateRecordFieldsAsync is implemented in DataverseWebApiService. Inject IFieldMappingDataverseService (not the composite IDataverseService).");
    }

    /// <summary>
    /// Not implemented here by design — same single-live-implementation rule as
    /// <see cref="UpdateRecordFieldsAsync"/>. <see cref="DataverseWebApiService"/> owns it.
    /// </summary>
    public Task UpdateExistingRecordFieldsAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        CancellationToken ct = default)
    {
        // RED-4 B: fail LOUD on mis-route. Inject IFieldMappingDataverseService, not the composite.
        throw new NotImplementedException("UpdateExistingRecordFieldsAsync is implemented in DataverseWebApiService. Inject IFieldMappingDataverseService (not the composite IDataverseService).");
    }

    /// <summary>Not implemented here by design — see the overload without the impersonation parameter.</summary>
    public Task UpdateExistingRecordFieldsAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        Guid? impersonateSystemUserId,
        CancellationToken ct = default)
    {
        // RED-4 B: fail LOUD on mis-route. Inject IFieldMappingDataverseService, not the composite.
        throw new NotImplementedException("UpdateExistingRecordFieldsAsync is implemented in DataverseWebApiService. Inject IFieldMappingDataverseService (not the composite IDataverseService).");
    }

    /// <summary>
    /// Not implemented here by design — same single-live-implementation rule as
    /// <see cref="UpdateExistingRecordFieldsAsync"/>. <see cref="DataverseWebApiService"/> owns it.
    /// </summary>
    public Task UpdateRecordFieldsIfUnchangedAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        long expectedVersion,
        CancellationToken ct = default)
    {
        throw new NotImplementedException("UpdateRecordFieldsIfUnchangedAsync is implemented in DataverseWebApiService. Inject IFieldMappingDataverseService (not the composite IDataverseService).");
    }

    // ========================================
    // Generic Entity Operations (Finance Intelligence Module R1)
    // ========================================

    public async Task<Guid> CreateAsync(Entity entity, CancellationToken ct = default)
    {
        if (entity == null)
            throw new ArgumentNullException(nameof(entity));

        if (string.IsNullOrEmpty(entity.LogicalName))
            throw new ArgumentException("Entity logical name must be set", nameof(entity));

        try
        {
            var entityId = await _serviceClient.CreateAsync(entity, ct);

            _logger.LogInformation(
                "[DATAVERSE] Created {EntityLogicalName} record with ID: {EntityId}",
                entity.LogicalName,
                entityId);

            return entityId;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                exception: ex,
                message: "[DATAVERSE] Error creating {EntityLogicalName} record. Attributes: {AttributeCount}",
                entity.LogicalName,
                entity.Attributes.Count);

            throw new InvalidOperationException(
                $"Failed to create {entity.LogicalName} record: {ex.Message}", ex);
        }
    }

    /// <inheritdoc />
    public async Task<(Guid Id, bool Created)> UpsertAsync(Entity entity, CancellationToken ct = default)
    {
        if (entity == null)
            throw new ArgumentNullException(nameof(entity));

        if (string.IsNullOrEmpty(entity.LogicalName))
            throw new ArgumentException("Entity logical name must be set", nameof(entity));

        // The upsert MUST be resolvable by a key — either an alternate key (KeyAttributes) or the
        // primary id. Without one, Dataverse cannot match a target and the request is meaningless.
        if (entity.KeyAttributes.Count == 0 && entity.Id == Guid.Empty)
            throw new ArgumentException(
                "Upsert requires KeyAttributes (an alternate key) or a primary Id on the entity.", nameof(entity));

        try
        {
            var request = new Microsoft.Xrm.Sdk.Messages.UpsertRequest { Target = entity };
            var response = (Microsoft.Xrm.Sdk.Messages.UpsertResponse)await _serviceClient.ExecuteAsync(request, ct);

            var id = response.Target.Id;
            _logger.LogInformation(
                "[DATAVERSE] Upserted {EntityLogicalName} record {EntityId} (created={RecordCreated})",
                entity.LogicalName,
                id,
                response.RecordCreated);

            return (id, response.RecordCreated);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                exception: ex,
                message: "[DATAVERSE] Error upserting {EntityLogicalName} record. KeyAttributes: {KeyCount}, Attributes: {AttributeCount}",
                entity.LogicalName,
                entity.KeyAttributes.Count,
                entity.Attributes.Count);

            throw new InvalidOperationException(
                $"Failed to upsert {entity.LogicalName} record: {ex.Message}", ex);
        }
    }

    public async Task UpdateAsync(string entityLogicalName, Guid id, Dictionary<string, object> fields, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(entityLogicalName))
            throw new ArgumentNullException(nameof(entityLogicalName));

        if (id == Guid.Empty)
            throw new ArgumentException("Entity ID cannot be empty", nameof(id));

        if (fields == null || fields.Count == 0)
            throw new ArgumentException("Fields dictionary cannot be null or empty", nameof(fields));

        try
        {
            var entity = new Entity(entityLogicalName, id);

            foreach (var field in fields)
            {
                // C# null → SKIP (preserve "only update the fields I provided" semantics — every existing
                // caller relies on this). DBNull.Value → explicit CLEAR (set the attribute to null so the SDK
                // clears the column / severs a lookup) — the only way to null a field through this generic
                // seam. Added for FR-C3 graduate-on-divergence (clearing sprk_canonicaldocument); no existing
                // caller passes DBNull, so behavior is unchanged for them.
                if (field.Value is null)
                    continue;
                entity[field.Key] = field.Value is DBNull ? null : field.Value;
            }

            await _serviceClient.UpdateAsync(entity, ct);

            _logger.LogInformation(
                "[DATAVERSE] Updated {EntityLogicalName} record {EntityId} with {FieldCount} fields",
                entityLogicalName,
                id,
                fields.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                exception: ex,
                message: "[DATAVERSE] Error updating {EntityLogicalName} record {EntityId}. Fields: {FieldCount}",
                entityLogicalName,
                id,
                fields.Count);

            throw new InvalidOperationException(
                $"Failed to update {entityLogicalName} record {id}: {ex.Message}", ex);
        }
    }

    private System.Runtime.CompilerServices.StrongBox<Guid>? _currentIdentityId;

    /// <summary>
    /// <see cref="IGenericEntityService.GetCurrentIdentityIdAsync"/>: <c>WhoAmI</c> on this ServiceClient, cached after the first answer
    /// (an identity does not change for a connection's life). A fault or an empty id is thrown and never cached.
    /// </summary>
    public async Task<Guid> GetCurrentIdentityIdAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _currentIdentityId) is { } cached)
        {
            return cached.Value;
        }

        var response = (Microsoft.Crm.Sdk.Messages.WhoAmIResponse)await _serviceClient.ExecuteAsync(new Microsoft.Crm.Sdk.Messages.WhoAmIRequest(), ct);
        if (response.UserId == Guid.Empty)
        {
            throw new InvalidOperationException("WhoAmI named no user, so the identity of this Dataverse connection is unknown.");
        }

        Volatile.Write(ref _currentIdentityId, new System.Runtime.CompilerServices.StrongBox<Guid>(response.UserId));
        return response.UserId;
    }

    /// <inheritdoc />
    /// <remarks>The request is built by <see cref="BuildConditionalUpdate"/> and a failure is mapped by
    /// <see cref="MapConditionalUpdateFailure"/> — pure functions, tested directly (the <c>ServiceClient</c> is built from
    /// configuration inside this class and cannot be faked; precedent <see cref="BuildBulkUpdateTransaction"/>).</remarks>
    public async Task UpdateIfRowVersionMatchesAsync(
        string entityLogicalName, Guid id, string rowVersion, Dictionary<string, object> fields, CancellationToken ct = default)
    {
        var request = BuildConditionalUpdate(entityLogicalName, id, rowVersion, fields);

        try
        {
            await _serviceClient.ExecuteAsync(request, ct);

            _logger.LogInformation(
                "[DATAVERSE] Updated {EntityLogicalName} record {EntityId} at version {RowVersion} with {FieldCount} fields",
                entityLogicalName,
                id,
                rowVersion,
                fields.Count);
        }
        catch (Exception ex)
        {
            var mapped = MapConditionalUpdateFailure(entityLogicalName, id, rowVersion, ex);
            if (mapped is System.Data.DBConcurrencyException)
            {
                _logger.LogInformation(
                    "[DATAVERSE] {EntityLogicalName} record {EntityId} changed since version {RowVersion}; the conditional "
                    + "update was not applied",
                    entityLogicalName,
                    id,
                    rowVersion);
            }
            else
            {
                _logger.LogError(
                    exception: ex,
                    message: "[DATAVERSE] Error updating {EntityLogicalName} record {EntityId} at version {RowVersion}. Fields: {FieldCount}",
                    entityLogicalName,
                    id,
                    rowVersion,
                    fields.Count);
            }

            throw mapped;
        }
    }

    /// <summary>
    /// The <see cref="Microsoft.Xrm.Sdk.Messages.UpdateRequest"/> <see cref="UpdateIfRowVersionMatchesAsync"/> sends: the row with
    /// <see cref="Entity.RowVersion"/> set and <see cref="ConcurrencyBehavior.IfRowVersionMatches"/>, carrying
    /// <see cref="UpdateAsync"/>'s field rules — a C# <c>null</c> value is SKIPPED, <see cref="DBNull.Value"/> becomes a
    /// null attribute (the SDK's "clear the column / sever the lookup"), anything else (an <see cref="EntityReference"/>
    /// lookup included) is written as given. Argument errors throw here, before any I/O.
    /// </summary>
    public static Microsoft.Xrm.Sdk.Messages.UpdateRequest BuildConditionalUpdate(
        string entityLogicalName, Guid id, string rowVersion, Dictionary<string, object> fields)
    {
        if (string.IsNullOrEmpty(entityLogicalName))
            throw new ArgumentNullException(nameof(entityLogicalName));

        if (id == Guid.Empty)
            throw new ArgumentException("Entity ID cannot be empty", nameof(id));

        if (string.IsNullOrWhiteSpace(rowVersion))
            throw new ArgumentException("A conditional update needs the row version it was read at", nameof(rowVersion));

        if (fields == null || fields.Count == 0)
            throw new ArgumentException("Fields dictionary cannot be null or empty", nameof(fields));

        var entity = new Entity(entityLogicalName, id) { RowVersion = rowVersion };
        foreach (var field in fields)
        {
            if (field.Value is null)
                continue;
            entity[field.Key] = field.Value is DBNull ? null : field.Value;
        }

        return new Microsoft.Xrm.Sdk.Messages.UpdateRequest { Target = entity, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>Dataverse <c>ConcurrencyVersionMismatch</c> as a signed 32-bit integer
    /// (<see cref="OrganizationServiceFault.ErrorCode"/>): the row's version is not the one the update was conditioned on.
    /// The code the Signals writers already type on (<c>SignalWriter.ConcurrencyVersionMismatch</c>).</summary>
    private const int ConcurrencyVersionMismatchErrorCode = unchecked((int)0x80060882);

    /// <summary><see cref="ConcurrencyVersionMismatchErrorCode"/> as the hex text a fault message carries.</summary>
    private const string ConcurrencyVersionMismatchErrorText = "0x80060882";

    /// <summary>
    /// What <see cref="UpdateIfRowVersionMatchesAsync"/> throws for <paramref name="failure"/>: a
    /// <see cref="System.Data.DBConcurrencyException"/> when Dataverse's <c>ConcurrencyVersionMismatch</c> fault (0x80060882)
    /// is anywhere in the exception chain — nothing was written, the row changed since <paramref name="rowVersion"/> — and
    /// otherwise the <see cref="InvalidOperationException"/> <see cref="UpdateAsync"/> throws for any failure. Typed on the
    /// fault code; K1 (#2143): a link in the chain whose message carries the code's hex text (<c>0x80060882</c>) counts too,
    /// for a fault the <see cref="ServiceClient"/> surfaces without its typed detail — the precedent
    /// <c>DecisionCommitService.IsVersionMismatch</c> keeps. The hex code is not localized; the message around it is never
    /// read.
    /// </summary>
    public static Exception MapConditionalUpdateFailure(string entityLogicalName, Guid id, string rowVersion, Exception failure)
    {
        for (var current = failure; current is not null; current = current.InnerException)
        {
            if ((current is FaultException<OrganizationServiceFault> fault
                    && fault.Detail?.ErrorCode == ConcurrencyVersionMismatchErrorCode)
                || current.Message?.Contains(ConcurrencyVersionMismatchErrorText, StringComparison.OrdinalIgnoreCase) == true)
            {
                return new System.Data.DBConcurrencyException(
                    $"{entityLogicalName} {id:D} changed since version {rowVersion} was read; the update was not applied.",
                    failure);
            }
        }

        return new InvalidOperationException($"Failed to update {entityLogicalName} record {id}: {failure.Message}", failure);
    }

    public async Task DeleteAsync(string entityLogicalName, Guid id, CancellationToken ct = default)
    {
        try
        {
            await _serviceClient.DeleteAsync(entityLogicalName, id, ct);
            _logger.LogInformation("[DATAVERSE] Deleted {EntityLogicalName} record {EntityId}", entityLogicalName, id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[DATAVERSE] Error deleting {EntityLogicalName} record {EntityId}", entityLogicalName, id);
            throw new InvalidOperationException($"Failed to delete {entityLogicalName} record {id}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Generic N:N associate — used by Insights Engine task 012 (D-P3 admin endpoint)
    /// to attach supporting matters to a new Precedent. Mirrors the SDK
    /// <c>ServiceClient.AssociateAsync</c> shape so callers don't need to construct
    /// SDK message envelopes themselves. Already-existing associations are tolerated.
    /// </summary>
    public async Task AssociateAsync(
        string entityLogicalName,
        Guid entityId,
        string relationshipName,
        IEnumerable<EntityReference> relatedEntities,
        CancellationToken ct = default)
    {
        var references = relatedEntities as ICollection<EntityReference> ?? relatedEntities.ToList();
        if (references.Count == 0)
        {
            _logger.LogDebug(
                "[DATAVERSE] AssociateAsync({EntityLogicalName}/{EntityId}, {RelationshipName}) called with empty related set — no-op",
                entityLogicalName, entityId, relationshipName);
            return;
        }

        try
        {
            var collection = new EntityReferenceCollection();
            foreach (var reference in references)
            {
                collection.Add(reference);
            }

            await _serviceClient.AssociateAsync(
                entityLogicalName,
                entityId,
                new Relationship(relationshipName),
                collection,
                ct);

            _logger.LogInformation(
                "[DATAVERSE] Associated {RelatedCount} record(s) with {EntityLogicalName}/{EntityId} via {RelationshipName}",
                references.Count, entityLogicalName, entityId, relationshipName);
        }
        catch (Exception ex) when (
            // Dataverse surfaces "duplicate association" as a FaultException with
            // message containing "Cannot insert duplicate key" or
            // "An association already exists". Treat as idempotent success.
            ex.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogDebug(
                "[DATAVERSE] One or more associations already existed on {EntityLogicalName}/{EntityId} via {RelationshipName} — treated as idempotent success",
                entityLogicalName, entityId, relationshipName);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "[DATAVERSE] Error associating records with {EntityLogicalName}/{EntityId} via {RelationshipName}",
                entityLogicalName, entityId, relationshipName);
            throw new InvalidOperationException(
                $"Failed to associate {references.Count} record(s) with {entityLogicalName}/{entityId} via {relationshipName}: {ex.Message}",
                ex);
        }
    }

    /// <summary>
    /// Updates N records of ONE table in one request, <b>all-or-nothing</b> — see
    /// <see cref="IGenericEntityService.BulkUpdateAsync"/> for the full contract.
    /// </summary>
    /// <remarks>
    /// <para><b>Mechanism.</b> Sends the single <c>ExecuteTransactionRequest</c> built by
    /// <see cref="BuildBulkUpdateTransaction"/> — one <c>UpdateRequest</c> per row, in input order. Dataverse
    /// rolls the whole transaction back if any update faults. The SDK may retry the request on throttling.</para>
    /// <para><b>Limits.</b> Keep each call to at most 1,000 updates (<c>ExecuteMultiple</c>'s documented batch
    /// size; the transaction documentation states no figure of its own). An <c>ExecuteTransactionRequest</c>
    /// cannot CONTAIN an <c>ExecuteMultiple</c> or another <c>ExecuteTransaction</c>.</para>
    /// <para><b>Failure.</b> Worded by <see cref="DescribeBulkUpdateFailure"/>. Cancellation propagates as
    /// <see cref="OperationCanceledException"/> rather than being wrapped.</para>
    /// <para>Until 2026-09-10 this sent an <c>ExecuteMultipleRequest</c>, which is NOT transactional
    /// (task 096, ISS-005 / #970).</para>
    /// </remarks>
    public async Task BulkUpdateAsync(
        string entityLogicalName,
        List<(Guid id, Dictionary<string, object> fields)> updates,
        CancellationToken ct = default)
    {
        // Argument validation lives in the builder and throws before any I/O, unwrapped — as it did before.
        var transaction = BuildBulkUpdateTransaction(entityLogicalName, updates);

        try
        {
            await _serviceClient.ExecuteAsync(transaction, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failure = DescribeBulkUpdateFailure(entityLogicalName, updates, ex);
            _logger.LogError(
                ex,
                "[DATAVERSE] Bulk update of {RecordCount} {EntityLogicalName} records failed: {BulkUpdateFailure}",
                updates.Count,
                entityLogicalName,
                failure);
            throw new InvalidOperationException(failure, ex);
        }

        _logger.LogInformation(
            "[DATAVERSE] Bulk updated {RecordCount} {EntityLogicalName} records in one transaction",
            updates.Count,
            entityLogicalName);
    }

    /// <summary>
    /// <see cref="BulkUpdateAsync"/> with every update conditional on its row version — see
    /// <see cref="IGenericEntityService.BulkUpdateIfRowVersionsMatchAsync"/> for the contract.
    /// </summary>
    /// <remarks>
    /// Sends the transaction <see cref="BuildBulkUpdateTransaction"/> builds with a row version per update. A mismatch is
    /// recognised by <see cref="IsRowVersionMismatch"/> and thrown as <see cref="System.Data.DBConcurrencyException"/> (the
    /// transaction rolled back: nothing applied), the precedent of <c>DataverseWebApiService.UpdateRecordFieldsIfUnchangedAsync</c>.
    /// </remarks>
    public async Task BulkUpdateIfRowVersionsMatchAsync(
        string entityLogicalName,
        List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updates);
        var plain = updates.Select(u => (u.id, u.fields)).ToList();
        var transaction = BuildBulkUpdateTransaction(entityLogicalName, plain, updates.Select(u => (long?)u.rowVersion).ToList());

        try
        {
            await _serviceClient.ExecuteAsync(transaction, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var mapped = MapConditionalBulkFailure(entityLogicalName, plain, ex);
            if (mapped is System.Data.DBConcurrencyException)
            {
                _logger.LogWarning(
                    "[DATAVERSE] Conditional bulk update of {RecordCount} {EntityLogicalName} records refused: a row changed since it was read; nothing was applied",
                    updates.Count,
                    entityLogicalName);
            }
            else
            {
                _logger.LogError(
                    ex,
                    "[DATAVERSE] Conditional bulk update of {RecordCount} {EntityLogicalName} records failed: {BulkUpdateFailure}",
                    updates.Count,
                    entityLogicalName,
                    mapped.Message);
            }

            throw mapped;
        }

        _logger.LogInformation(
            "[DATAVERSE] Bulk updated {RecordCount} {EntityLogicalName} records in one transaction, each at its expected row version",
            updates.Count,
            entityLogicalName);
    }

    /// <summary>
    /// Sends the requests as one <c>ExecuteTransactionRequest</c> — see <see cref="IGenericEntityService.ExecuteTransactionAsync"/>
    /// for the contract. <see cref="BuildTransaction"/> builds it and <see cref="MapTransactionFailure"/> words a failure.
    /// </summary>
    public async Task ExecuteTransactionAsync(IReadOnlyList<OrganizationRequest> requests, CancellationToken ct = default)
    {
        // Argument validation lives in the builder and throws before any I/O, unwrapped.
        var transaction = BuildTransaction(requests);

        try
        {
            await _serviceClient.ExecuteAsync(transaction, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var mapped = MapTransactionFailure(requests, ex);
            _logger.LogError(
                ex,
                "[DATAVERSE] Transaction of {RequestCount} requests failed (failed index {FailedRequestIndex}, outcome unknown {OutcomeUnknown}): {TransactionFailure}",
                requests.Count,
                mapped.FailedRequestIndex,
                mapped.OutcomeUnknown,
                mapped.Message);
            throw mapped;
        }

        _logger.LogInformation("[DATAVERSE] Executed {RequestCount} requests in one transaction", requests.Count);
    }

    /// <summary>
    /// Pure (no-I/O) builder for <see cref="ExecuteTransactionAsync"/>: ONE <c>ExecuteTransactionRequest</c> holding the
    /// requests in input order, with no responses requested. Same shape as <see cref="BuildBulkUpdateTransaction"/>, which builds
    /// one table's updates. Throws <see cref="ArgumentException"/> for a null or empty list, a null entry, or an
    /// <c>ExecuteMultipleRequest</c> / <c>ExecuteTransactionRequest</c> entry (Dataverse cannot nest them). Public static for the
    /// same testability reason as <see cref="BuildBulkUpdateTransaction"/> (ADR-038 B8 / B1).
    /// </summary>
    public static Microsoft.Xrm.Sdk.Messages.ExecuteTransactionRequest BuildTransaction(IReadOnlyList<OrganizationRequest> requests)
    {
        if (requests is null || requests.Count == 0)
            throw new ArgumentException("Requests list cannot be null or empty", nameof(requests));

        var transaction = new Microsoft.Xrm.Sdk.Messages.ExecuteTransactionRequest
        {
            Requests = new OrganizationRequestCollection(),
            ReturnResponses = false // no caller reads per-request responses
        };

        for (var index = 0; index < requests.Count; index++)
        {
            var request = requests[index]
                ?? throw new ArgumentException($"The request at index {index} is null.", nameof(requests));

            if (request is Microsoft.Xrm.Sdk.Messages.ExecuteMultipleRequest or Microsoft.Xrm.Sdk.Messages.ExecuteTransactionRequest)
                throw new ArgumentException(
                    $"The request at index {index} is a {request.GetType().Name}; a transaction cannot contain ExecuteMultiple or ExecuteTransaction.",
                    nameof(requests));

            transaction.Requests.Add(request);
        }

        return transaction;
    }

    /// <summary>
    /// Pure: the exception <see cref="ExecuteTransactionAsync"/> throws for a failed transaction.
    /// <list type="bullet">
    /// <item>An <see cref="ExecuteTransactionFault"/> naming an in-range request (found through the exception chain, since the SDK may
    /// wrap it) can only come from a transaction that rolled back: the message names that request's index, kind, table and id and states
    /// that NO request was applied.</item>
    /// <item>Any other Dataverse fault carries the atomicity guarantee alone (the client-wide last error can surface a concurrent
    /// request's fault, GitHub #971), with no index.</item>
    /// <item>No Dataverse fault anywhere in the chain (a timeout can land after the commit): the outcome is unknown — all or none, never
    /// partial — and <see cref="DataverseTransactionException.OutcomeUnknown"/> is true.</item>
    /// </list>
    /// The message adds no field value of its own (ADR-015); the appended fault text is Dataverse's.
    /// </summary>
    public static DataverseTransactionException MapTransactionFailure(IReadOnlyList<OrganizationRequest> requests, Exception failure)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(failure);

        OrganizationServiceFault? fault = null;
        for (var current = failure; current is not null && fault is null; current = current.InnerException)
        {
            if (current is FaultException<OrganizationServiceFault> faultException)
            {
                fault = faultException.Detail;
            }
        }

        if (fault is null)
        {
            return new DataverseTransactionException(
                $"Transaction of {requests.Count} request(s) did not complete: {failure.Message}. " +
                "Dataverse returned no fault, so the outcome is unknown — the requests were sent (if at all) as ONE transaction, " +
                "so either all of them were applied or none were, never a partial set.",
                failedRequestIndex: null,
                outcomeUnknown: true,
                failure);
        }

        if (fault is ExecuteTransactionFault transactionFault
            && transactionFault.FaultedRequestIndex >= 0
            && transactionFault.FaultedRequestIndex < requests.Count)
        {
            var index = transactionFault.FaultedRequestIndex;
            return new DataverseTransactionException(
                $"Transaction of {requests.Count} request(s) failed at request index {index} ({DescribeRequest(requests[index])}): {fault.Message}. " +
                "The transaction was rolled back — NO requests were applied.",
                failedRequestIndex: index,
                outcomeUnknown: false,
                failure);
        }

        return new DataverseTransactionException(
            $"Transaction of {requests.Count} request(s) failed: {fault.Message}. " +
            "Dataverse did not identify which request faulted. The requests were sent as ONE transaction, so " +
            "either all of them were applied or none were, never a partial set.",
            failedRequestIndex: null,
            outcomeUnknown: false,
            failure);
    }

    /// <summary>Pure: a request's kind, table and id for a failure message (never a field value).</summary>
    private static string DescribeRequest(OrganizationRequest request)
    {
        var kind = request.GetType().Name;
        return request switch
        {
            Microsoft.Xrm.Sdk.Messages.CreateRequest create => $"{kind} {create.Target?.LogicalName} {create.Target?.Id}",
            Microsoft.Xrm.Sdk.Messages.UpdateRequest update => $"{kind} {update.Target?.LogicalName} {update.Target?.Id}",
            Microsoft.Xrm.Sdk.Messages.DeleteRequest delete => $"{kind} {delete.Target?.LogicalName} {delete.Target?.Id}",
            _ => kind,
        };
    }

    /// <summary>
    /// Pure: the exception <see cref="BulkUpdateIfRowVersionsMatchAsync"/> throws for a failed transaction. A row version mismatch
    /// (<see cref="IsRowVersionMismatch"/>) is a <see cref="System.Data.DBConcurrencyException"/> — the transaction rolled back, nothing
    /// was applied. Any other failure, a Dataverse fault or an exception with no fault at all (a timeout, whose outcome is unknown), is the
    /// <see cref="InvalidOperationException"/> that <see cref="BulkUpdateAsync"/> throws, worded by <see cref="DescribeBulkUpdateFailure"/>;
    /// the original is its inner exception in every case.
    /// </summary>
    public static Exception MapConditionalBulkFailure(
        string entityLogicalName,
        IReadOnlyList<(Guid id, Dictionary<string, object> fields)> updates,
        Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        return IsRowVersionMismatch(failure)
            ? new System.Data.DBConcurrencyException(
                $"A {entityLogicalName} record changed since it was read; the transaction was rolled back and no update was applied.", failure)
            : new InvalidOperationException(DescribeBulkUpdateFailure(entityLogicalName, updates, failure), failure);
    }

    /// <summary>Dataverse's <c>ConcurrencyVersionMismatch</c> error code (a conditional write found the row at another version).</summary>
    public const int ConcurrencyVersionMismatch = unchecked((int)0x80060882);

    /// <summary>
    /// Pure: whether <paramref name="failure"/> is a row version mismatch — an <see cref="OrganizationServiceFault"/> anywhere in
    /// the exception chain (or its inner faults) carrying <see cref="ConcurrencyVersionMismatch"/>, or, where the SDK surfaces only
    /// text, a message naming it (the same text test as <c>DataverseUpdateHandler</c>).
    /// </summary>
    public static bool IsRowVersionMismatch(Exception failure)
    {
        for (var current = failure; current is not null; current = current.InnerException)
        {
            if (current is FaultException<OrganizationServiceFault> faultException)
            {
                for (var fault = faultException.Detail; fault is not null; fault = fault.InnerFault)
                {
                    if (fault.ErrorCode == ConcurrencyVersionMismatch)
                    {
                        return true;
                    }
                }
            }

            if (current.Message is { } message
                && (message.Contains("0x80060882", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("ConcurrencyVersionMismatch", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Pure (no-I/O) builder for <see cref="BulkUpdateAsync"/>: ONE <c>ExecuteTransactionRequest</c> holding
    /// one <c>UpdateRequest</c> per row, in input order. A C# <c>null</c> field value is skipped, so only
    /// the fields supplied are written; <see cref="DBNull.Value"/> CLEARS the column (the attribute is set to null),
    /// exactly as <c>UpdateAsync</c> treats it (task 140, 2026-10-04 — it used to be rejected).
    ///
    /// <para><paramref name="rowVersions"/> (optional, one entry per update, in the same order): a non-null entry makes that
    /// update conditional on the row's <c>versionnumber</c> (<c>Entity.RowVersion</c> plus
    /// <c>ConcurrencyBehavior.IfRowVersionMatches</c>); a null entry, or no list, leaves it unconditional
    /// (<see cref="BulkUpdateIfRowVersionsMatchAsync"/>, ebilling-r1 task 076).</para>
    ///
    /// <para>Exposed <c>public static</c> for direct testability — the <c>ServiceClient</c> is built from
    /// configuration inside this class and <c>ServiceClient.Execute</c> cannot be overridden, so the request
    /// cannot be captured at a seam without reflection or transport mocking (ADR-038 B8 / B1). Same precedent
    /// as <see cref="StageAnalysisRegardingFields"/>; the owner chose this approach at task 096.</para>
    /// </summary>
    public static Microsoft.Xrm.Sdk.Messages.ExecuteTransactionRequest BuildBulkUpdateTransaction(
        string entityLogicalName,
        IReadOnlyList<(Guid id, Dictionary<string, object> fields)> updates,
        IReadOnlyList<long?>? rowVersions = null)
    {
        if (string.IsNullOrEmpty(entityLogicalName))
            throw new ArgumentNullException(nameof(entityLogicalName));

        if (updates is null || updates.Count == 0)
            throw new ArgumentException("Updates list cannot be null or empty", nameof(updates));

        if (rowVersions is not null && rowVersions.Count != updates.Count)
            throw new ArgumentException("rowVersions must hold exactly one entry per update.", nameof(rowVersions));

        var transaction = new Microsoft.Xrm.Sdk.Messages.ExecuteTransactionRequest
        {
            Requests = new OrganizationRequestCollection(),
            ReturnResponses = false // no caller reads per-update responses
        };

        for (var index = 0; index < updates.Count; index++)
        {
            var (id, fields) = updates[index];
            if (fields is null)
                throw new ArgumentException($"The update at index {index} has no fields dictionary.", nameof(updates));

            var entity = new Entity(entityLogicalName, id);

            foreach (var field in fields)
            {
                // UpdateAsync's convention exactly: C# null → SKIP; DBNull.Value → explicit CLEAR (the attribute is
                // set to null, which the SDK serializes as "clear the column / sever the lookup"). The DBNull itself
                // is never put into the entity — that was the unserializable shape this builder used to reject.
                if (field.Value is null)
                    continue;

                entity[field.Key] = field.Value is DBNull ? null : field.Value;
            }

            var request = new Microsoft.Xrm.Sdk.Messages.UpdateRequest { Target = entity };
            if (rowVersions?[index] is { } rowVersion)
            {
                entity.RowVersion = rowVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
                request.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
            }

            transaction.Requests.Add(request);
        }

        return transaction;
    }

    /// <summary>
    /// Pure wording of a <see cref="BulkUpdateAsync"/> failure. It states only what is actually known:
    /// <list type="bullet">
    /// <item>An <see cref="ExecuteTransactionFault"/> naming an in-range request can only come from a
    /// transaction that rolled back, so the message names that request's index and record and states that
    /// NO update was applied.</item>
    /// <item>Any other Dataverse fault is reported with the atomicity guarantee alone — all or none, never
    /// partial. The SDK throws the client-wide last error, and with the singleton <c>ServiceClient</c> a
    /// concurrent request's fault can surface here (GitHub #971), so claiming more would be unsafe.</item>
    /// <item>No Dataverse fault anywhere in the exception chain (e.g. a timeout, which can land after the
    /// commit): the outcome is unknown — all or none, never partial.</item>
    /// </list>
    /// Residual (#971): if two bulk updates fail concurrently, one could be handed the other's transaction
    /// fault. The fault is looked for through <see cref="Exception.InnerException"/> because the SDK may
    /// surface it wrapped.
    /// </summary>
    public static string DescribeBulkUpdateFailure(
        string entityLogicalName,
        IReadOnlyList<(Guid id, Dictionary<string, object> fields)> updates,
        Exception failure)
    {
        OrganizationServiceFault? fault = null;
        for (var current = failure; current is not null && fault is null; current = current.InnerException)
        {
            if (current is FaultException<OrganizationServiceFault> faultException)
            {
                fault = faultException.Detail;
            }
        }

        if (fault is null)
        {
            return $"Bulk update of {updates.Count} {entityLogicalName} record(s) did not complete: {failure.Message}. " +
                   "Dataverse returned no fault, so the outcome is unknown — the updates were sent (if at all) as ONE " +
                   "transaction, so either all of them were applied or none were, never a partial set.";
        }

        if (fault is ExecuteTransactionFault transactionFault
            && transactionFault.FaultedRequestIndex >= 0
            && transactionFault.FaultedRequestIndex < updates.Count)
        {
            var index = transactionFault.FaultedRequestIndex;
            return $"Bulk update of {updates.Count} {entityLogicalName} record(s) failed at request index {index} " +
                   $"({entityLogicalName} {updates[index].id}): {fault.Message}. " +
                   "The transaction was rolled back — NO updates were applied.";
        }

        return $"Bulk update of {updates.Count} {entityLogicalName} record(s) failed: {fault.Message}. " +
               "Dataverse did not identify which request faulted. The updates were sent as ONE transaction, so " +
               "either all of them were applied or none were, never a partial set.";
    }

    // ========================================
    // Bulk message primitives (spaarke-data-onboarding-r1 task 013, FR-14 / NFR-09)
    // CreateMultiple, UpsertMultiple, ExecuteMultiple continue-on-error. One request per call; chunking, the
    // parallel pool, split-and-retry and the affinity cookie belong to the bulk writer (task 014).
    // Pure builders and mappers (internal static, InternalsVisibleTo the BFF unit tests) plus one thin I/O wrapper.
    // ========================================

    /// <summary>Most rows (or requests) one bulk primitive call takes: <c>ExecuteMultiple</c>'s documented batch size and the top of
    /// Microsoft's 100–1,000 guidance for <c>CreateMultiple</c> / <c>UpsertMultiple</c>.</summary>
    public const int MaxBulkMessageRows = 1000;

    /// <summary>Dataverse service protection fault codes: number of requests, execution time, concurrent requests.</summary>
    internal static readonly IReadOnlySet<int> ServiceProtectionErrorCodes = new HashSet<int> { -2147015902, -2147015903, -2147015898 };

    /// <summary>Sends one <c>CreateMultipleRequest</c> — see <see cref="IGenericEntityService.CreateMultipleAsync"/>.</summary>
    public Task<BulkMessageResult> CreateMultipleAsync(IReadOnlyList<Entity> targets, bool suppressFlows, CancellationToken ct = default)
    {
        // Validation lives in the builder and throws before any I/O, unwrapped.
        var request = BuildCreateMultipleRequest(targets, suppressFlows);
        return SendBulkMessageAsync(
            request, request.Targets.EntityName, targets.Count, transactional: true,
            response => MapCreateMultipleResponse(request.Targets.EntityName, targets.Count, response), ct);
    }

    /// <summary>Sends one <c>UpsertMultipleRequest</c> — see <see cref="IGenericEntityService.UpsertMultipleAsync"/>.</summary>
    public Task<BulkMessageResult> UpsertMultipleAsync(IReadOnlyList<Entity> targets, CancellationToken ct = default)
    {
        var request = BuildUpsertMultipleRequest(targets);
        return SendBulkMessageAsync(
            request, request.Targets.EntityName, targets.Count, transactional: true,
            response => MapUpsertMultipleResponse(request.Targets.EntityName, targets.Count, response), ct);
    }

    /// <summary>Sends one continue-on-error <c>ExecuteMultipleRequest</c> — see
    /// <see cref="IGenericEntityService.ExecuteMultipleContinueOnErrorAsync"/>.</summary>
    public Task<BulkMessageResult> ExecuteMultipleContinueOnErrorAsync(IReadOnlyList<OrganizationRequest> requests, CancellationToken ct = default)
    {
        var request = BuildExecuteMultipleContinueOnErrorRequest(requests, out var entityLogicalName);
        return SendBulkMessageAsync(
            request, entityLogicalName, requests.Count, transactional: false,
            response => MapExecuteMultipleResponse(entityLogicalName, requests, response), ct);
    }

    /// <summary>
    /// The I/O wrapper shared by the three primitives: sends the request once (the SDK's built-in throttle retry is the only retry),
    /// maps the response or the failure, then stamps the measured round trip and the server's DOP hint. Caller cancellation
    /// propagates; any other exception becomes a result. Logs ids-free counts, codes and durations only — never a fault message, which
    /// can quote row values (NFR-07).
    /// </summary>
    private async Task<BulkMessageResult> SendBulkMessageAsync(
        OrganizationRequest request,
        string entityLogicalName,
        int rowCount,
        bool transactional,
        Func<OrganizationResponse?, BulkMessageResult> mapSuccess,
        CancellationToken ct)
    {
        var started = TimeProvider.System.GetTimestamp();
        BulkMessageResult result;

        try
        {
            var response = await _serviceClient.ExecuteAsync(request, ct);
            result = mapSuccess(response);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            result = MapBulkMessageFailure(request.RequestName, entityLogicalName, rowCount, transactional, ex);
        }

        result = result with
        {
            Elapsed = TimeProvider.System.GetElapsedTime(started),
            RecommendedDegreesOfParallelism = ReadDegreesOfParallelism(),
        };

        LogBulkMessageResult(_logger, result);
        return result;
    }

    /// <summary>
    /// The server's DOP hint, or null. Never throws: when the lazy connect itself failed, touching the client again would rethrow
    /// the connect error past the result the primitive promises to return (the failure is already mapped as the result).
    /// </summary>
    private int? ReadDegreesOfParallelism()
    {
        try
        {
            return _lazyServiceClient.IsValueCreated ? NormaliseDegreesOfParallelism(_serviceClient.RecommendedDegreesOfParallelism) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Pure apart from the logger: the one log line a bulk primitive writes — table, counts, codes, durations and the DOP hint. Never a
    /// fault message, row value or exception (a Dataverse fault text can quote row values; NFR-07).
    /// </summary>
    internal static void LogBulkMessageResult(ILogger logger, BulkMessageResult result)
    {
        var level = result.RequestFaultCode is null && result.FailedCount == 0 && result.NotSentCount == 0
            ? LogLevel.Information
            : LogLevel.Warning;
        var errorCode = result.RequestFaultCode is null ? null : result.Rows.FirstOrDefault()?.ErrorCode;
        var rowCount = result.Rows.Count;
        var entityLogicalName = result.EntityLogicalName;
        logger.Log(
            level,
            "[DATAVERSE] {MessageName} on {EntityLogicalName}: {RowCount} rows, {CreatedCount} created, {UpdatedCount} updated, " +
            "{FailedCount} failed, {NotSentCount} not sent in {ElapsedMs} ms (request fault {RequestFaultCode}, error code {ErrorCode}, " +
            "rolled back {RequestRolledBack}, outcome unknown {OutcomeUnknown}, retry-after {RetryAfterMs} ms, DOP {RecommendedDop})",
            result.MessageName,
            entityLogicalName,
            rowCount,
            result.CreatedCount,
            result.UpdatedCount,
            result.FailedCount,
            result.NotSentCount,
            (long)result.Elapsed.TotalMilliseconds,
            result.RequestFaultCode,
            errorCode,
            result.RequestRolledBack,
            result.OutcomeUnknown,
            (long)result.RetryAfterTotal.TotalMilliseconds,
            result.RecommendedDegreesOfParallelism);
    }

    /// <summary>Pure: the DOP hint as a positive count, or null when the client has none.</summary>
    internal static int? NormaliseDegreesOfParallelism(int hint) => hint > 0 ? hint : null;

    /// <summary>
    /// Pure (no-I/O) builder for <see cref="CreateMultipleAsync"/>: one <c>CreateMultipleRequest</c> whose <c>Targets</c> are the
    /// rows in input order. Validated by <see cref="ValidateBulkTargets"/>; its only optional parameter is the flow suppression,
    /// when <paramref name="suppressFlows"/> asks for it (ADR-002: no bypass of plug-ins).
    /// </summary>
    internal static Microsoft.Xrm.Sdk.Messages.CreateMultipleRequest BuildCreateMultipleRequest(IReadOnlyList<Entity> targets, bool suppressFlows)
    {
        var entityLogicalName = ValidateBulkTargets(targets, nameof(targets));
        var request = new Microsoft.Xrm.Sdk.Messages.CreateMultipleRequest
        {
            Targets = new EntityCollection(targets.ToList()) { EntityName = entityLogicalName },
        };
        if (suppressFlows)
        {
            request.Parameters[WriteRequestParameters.SuppressFlows] = true;
        }

        return request;
    }

    /// <summary>
    /// Pure (no-I/O) builder for <see cref="UpsertMultipleAsync"/>: one <c>UpsertMultipleRequest</c> whose <c>Targets</c> are the
    /// rows in input order. Beyond <see cref="ValidateBulkTargets"/>, every row must carry key attributes and no two rows may share a
    /// key (Dataverse faults the whole payload when they do); the exception names row indexes only, never key values.
    /// </summary>
    internal static Microsoft.Xrm.Sdk.Messages.UpsertMultipleRequest BuildUpsertMultipleRequest(IReadOnlyList<Entity> targets)
    {
        var entityLogicalName = ValidateBulkTargets(targets, nameof(targets));

        var firstIndexByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < targets.Count; index++)
        {
            var keys = targets[index].KeyAttributes;
            if (keys is null || keys.Count == 0)
                throw new ArgumentException(
                    $"The row at index {index} has no key attributes; UpsertMultiple rows are keyed by an alternate key.", nameof(targets));

            var signature = KeySignature(keys);
            if (firstIndexByKey.TryGetValue(signature, out var first))
                throw new ArgumentException(
                    $"The rows at index {first} and {index} share an alternate key; Dataverse refuses the whole UpsertMultiple payload " +
                    "when two targets share a key. Deduplicate before sending.",
                    nameof(targets));

            firstIndexByKey[signature] = index;
        }

        return new Microsoft.Xrm.Sdk.Messages.UpsertMultipleRequest
        {
            Targets = new EntityCollection(targets.ToList()) { EntityName = entityLogicalName },
        };
    }

    /// <summary>Request parameters that skip Dataverse server-side logic; a bulk message never carries one (ADR-002). Compared case-insensitively.</summary>
    private static readonly string[] BypassParameterNames =
        ["BypassBusinessLogicExecution", "BypassBusinessLogicExecutionStepIds", "BypassCustomPluginExecution", "SuppressDuplicateDetection"];

    /// <summary>
    /// Pure (no-I/O) builder for <see cref="ExecuteMultipleContinueOnErrorAsync"/>: one <c>ExecuteMultipleRequest</c> holding the
    /// requests in input order, <c>ContinueOnError = true</c> and <c>ReturnResponses = true</c> (each row's outcome is read from its
    /// response). Throws <see cref="ArgumentException"/> before any I/O for a null or empty list, more than
    /// <see cref="MaxBulkMessageRows"/> requests, a null entry, a request that is not a <c>CreateRequest</c> / <c>UpsertRequest</c> /
    /// <c>UpdateRequest</c> with a target, a request carrying a bypass parameter (<c>BypassBusinessLogicExecution</c>,
    /// <c>BypassBusinessLogicExecutionStepIds</c>, <c>BypassCustomPluginExecution</c>, <c>SuppressDuplicateDetection</c>;
    /// any letter case), or requests for two tables.
    /// </summary>
    internal static Microsoft.Xrm.Sdk.Messages.ExecuteMultipleRequest BuildExecuteMultipleContinueOnErrorRequest(
        IReadOnlyList<OrganizationRequest> requests, out string entityLogicalName)
    {
        if (requests is null || requests.Count == 0)
            throw new ArgumentException("Requests list cannot be null or empty.", nameof(requests));

        if (requests.Count > MaxBulkMessageRows)
            throw new ArgumentException(
                $"{requests.Count} requests exceed the {MaxBulkMessageRows}-request limit of one ExecuteMultiple; chunk before sending.",
                nameof(requests));

        string? table = null;
        var batch = new Microsoft.Xrm.Sdk.Messages.ExecuteMultipleRequest
        {
            Requests = new OrganizationRequestCollection(),
            Settings = new Microsoft.Xrm.Sdk.ExecuteMultipleSettings { ContinueOnError = true, ReturnResponses = true },
        };

        for (var index = 0; index < requests.Count; index++)
        {
            var request = requests[index]
                ?? throw new ArgumentException($"The request at index {index} is null.", nameof(requests));

            var target = request switch
            {
                Microsoft.Xrm.Sdk.Messages.CreateRequest create => create.Target,
                Microsoft.Xrm.Sdk.Messages.UpsertRequest upsert => upsert.Target,
                Microsoft.Xrm.Sdk.Messages.UpdateRequest update => update.Target,
                _ => throw new ArgumentException(
                    $"The request at index {index} is a {request.GetType().Name}; only CreateRequest, UpsertRequest and UpdateRequest are sent.",
                    nameof(requests)),
            };

            if (target is null || string.IsNullOrEmpty(target.LogicalName))
                throw new ArgumentException($"The request at index {index} has no target table.", nameof(requests));

            // The "no bypass" contract (ADR-002): a caller cannot smuggle a plugin / business-logic / duplicate-detection bypass in
            // through an inner request's parameters. Parameter names only are reported, never values.
            foreach (var bypass in BypassParameterNames)
            {
                if (request.Parameters.Keys.Any(k => string.Equals(k, bypass, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException(
                        $"The request at index {index} carries the parameter '{bypass}'; bulk messages never bypass business logic, plugins or duplicate detection.",
                        nameof(requests));
            }

            table ??= target.LogicalName;
            if (!string.Equals(table, target.LogicalName, StringComparison.Ordinal))
                throw new ArgumentException(
                    $"The request at index {index} targets {target.LogicalName}, not {table}; one call sends rows of one table.",
                    nameof(requests));

            batch.Requests.Add(request);
        }

        entityLogicalName = table!;
        return batch;
    }

    /// <summary>
    /// Pure: the shared row checks of <see cref="BuildCreateMultipleRequest"/> and <see cref="BuildUpsertMultipleRequest"/> — 1 to
    /// <see cref="MaxBulkMessageRows"/> non-null rows, all of one named table. Returns that table.
    /// </summary>
    private static string ValidateBulkTargets(IReadOnlyList<Entity> targets, string paramName)
    {
        if (targets is null || targets.Count == 0)
            throw new ArgumentException("Targets list cannot be null or empty.", paramName);

        if (targets.Count > MaxBulkMessageRows)
            throw new ArgumentException(
                $"{targets.Count} rows exceed the {MaxBulkMessageRows}-row limit of one bulk request; chunk before sending.", paramName);

        string? table = null;
        for (var index = 0; index < targets.Count; index++)
        {
            var row = targets[index] ?? throw new ArgumentException($"The row at index {index} is null.", paramName);
            if (string.IsNullOrEmpty(row.LogicalName))
                throw new ArgumentException($"The row at index {index} has no table (logical name).", paramName);

            table ??= row.LogicalName;
            if (!string.Equals(table, row.LogicalName, StringComparison.Ordinal))
                throw new ArgumentException(
                    $"The row at index {index} is a {row.LogicalName} row, not {table}; one bulk request holds rows of one table.", paramName);
        }

        return table!;
    }

    /// <summary>Pure: a comparable text of an alternate key — key names and values, order-independent. Compared case-insensitively
    /// by the caller, as Dataverse's default collation compares text keys.</summary>
    private static string KeySignature(KeyAttributeCollection keys) =>
        string.Join(
            "\u001F",
            keys.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                .Select(k => k.Key + "\u001E" + k.Value switch
                {
                    null => "\u0000",
                    EntityReference reference => reference.LogicalName + ":" + reference.Id.ToString("D"),
                    OptionSetValue option => option.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                    var other => other.ToString(),
                }));

    /// <summary>
    /// Pure: a <c>CreateMultiple</c> success as outcomes — row <c>i</c> Created with <c>Ids[i]</c>. A response that is not a
    /// <c>CreateMultipleResponse</c>, or whose id count differs from the row count, cannot be matched to the rows: every row is then
    /// <see cref="BulkFaultCodes.OutcomeUnknown"/> (the request succeeded, so the rows may exist; nothing is inferred).
    /// </summary>
    internal static BulkMessageResult MapCreateMultipleResponse(string entityLogicalName, int rowCount, OrganizationResponse? response)
    {
        const string message = "CreateMultiple";
        if (response is not Microsoft.Xrm.Sdk.Messages.CreateMultipleResponse created || created.Ids is null || created.Ids.Length != rowCount)
            return UnmatchedSuccess(message, entityLogicalName, rowCount);

        var rows = new BulkRowOutcome[rowCount];
        for (var index = 0; index < rowCount; index++)
            rows[index] = new BulkRowOutcome(index, BulkRowOutcomeKind.Created, created.Ids[index]);

        return new BulkMessageResult { MessageName = message, EntityLogicalName = entityLogicalName, Rows = rows };
    }

    /// <summary>
    /// Pure: an <c>UpsertMultiple</c> success as outcomes — row <c>i</c> Created or Updated from <c>Results[i].RecordCreated</c>, with
    /// <c>Results[i].Target.Id</c>. A response that cannot be matched to the rows is <see cref="BulkFaultCodes.OutcomeUnknown"/>, as in
    /// <see cref="MapCreateMultipleResponse"/>.
    /// </summary>
    internal static BulkMessageResult MapUpsertMultipleResponse(string entityLogicalName, int rowCount, OrganizationResponse? response)
    {
        const string message = "UpsertMultiple";
        if (response is not Microsoft.Xrm.Sdk.Messages.UpsertMultipleResponse upserted || upserted.Results is null
            || upserted.Results.Length != rowCount || upserted.Results.Any(r => r is null))
            return UnmatchedSuccess(message, entityLogicalName, rowCount);

        var rows = new BulkRowOutcome[rowCount];
        for (var index = 0; index < rowCount; index++)
        {
            var result = upserted.Results[index];
            rows[index] = new BulkRowOutcome(
                index,
                result.RecordCreated ? BulkRowOutcomeKind.Created : BulkRowOutcomeKind.Updated,
                NonEmpty(result.Target?.Id));
        }

        return new BulkMessageResult { MessageName = message, EntityLogicalName = entityLogicalName, Rows = rows };
    }

    /// <summary>
    /// Pure: a continue-on-error <c>ExecuteMultiple</c> response as outcomes, by each item's <c>RequestIndex</c>. A faulted item is
    /// Failed (<see cref="BulkFaultCodes.RowFaulted"/>, code and message of the fault <see cref="FindDecidingRowFault"/> picks from the
    /// fault and its inner faults). A <c>CreateResponse</c> is Created with its id; an
    /// <c>UpsertResponse</c> Created or Updated from <c>RecordCreated</c>; an <c>UpdateResponse</c> Updated with the request target's id.
    /// A row with no item is NotSent (<see cref="BulkFaultCodes.NoResponse"/>). An item with neither fault nor a response of the
    /// request's kind is <see cref="BulkFaultCodes.OutcomeUnknown"/>.
    /// </summary>
    internal static BulkMessageResult MapExecuteMultipleResponse(
        string entityLogicalName, IReadOnlyList<OrganizationRequest> requests, OrganizationResponse? response)
    {
        const string message = "ExecuteMultiple";
        if (response is not Microsoft.Xrm.Sdk.Messages.ExecuteMultipleResponse batch || batch.Responses is null)
            return UnmatchedSuccess(message, entityLogicalName, requests.Count);

        var items = new Dictionary<int, ExecuteMultipleResponseItem>();
        foreach (var item in batch.Responses)
        {
            if (item is not null && item.RequestIndex >= 0 && item.RequestIndex < requests.Count)
                items.TryAdd(item.RequestIndex, item);
        }

        var rows = new BulkRowOutcome[requests.Count];
        for (var index = 0; index < requests.Count; index++)
        {
            if (!items.TryGetValue(index, out var item))
            {
                rows[index] = new BulkRowOutcome(index, BulkRowOutcomeKind.NotSent, FaultCode: BulkFaultCodes.NoResponse,
                    Message: "Dataverse returned no response for this request, so it did not run.");
                continue;
            }

            if (item.Fault is { } itemFault)
            {
                var fault = FindDecidingRowFault(itemFault);
                rows[index] = new BulkRowOutcome(index, BulkRowOutcomeKind.Failed, FaultCode: BulkFaultCodes.RowFaulted,
                    ErrorCode: fault.ErrorCode, Message: fault.Message);
                continue;
            }

            rows[index] = (requests[index], item.Response) switch
            {
                (Microsoft.Xrm.Sdk.Messages.CreateRequest, Microsoft.Xrm.Sdk.Messages.CreateResponse created) =>
                    new BulkRowOutcome(index, BulkRowOutcomeKind.Created, NonEmpty(created.id)),
                (Microsoft.Xrm.Sdk.Messages.UpsertRequest, Microsoft.Xrm.Sdk.Messages.UpsertResponse upserted) =>
                    new BulkRowOutcome(index, upserted.RecordCreated ? BulkRowOutcomeKind.Created : BulkRowOutcomeKind.Updated,
                        NonEmpty(upserted.Target?.Id)),
                (Microsoft.Xrm.Sdk.Messages.UpdateRequest update, Microsoft.Xrm.Sdk.Messages.UpdateResponse) =>
                    new BulkRowOutcome(index, BulkRowOutcomeKind.Updated, NonEmpty(update.Target?.Id)),
                _ => new BulkRowOutcome(index, BulkRowOutcomeKind.Failed, FaultCode: BulkFaultCodes.OutcomeUnknown,
                    Message: "Dataverse returned neither a fault nor a response of this request's kind; whether it was applied is unknown."),
            };
        }

        return new BulkMessageResult { MessageName = message, EntityLogicalName = entityLogicalName, Rows = rows };
    }

    /// <summary>
    /// Pure: a failed bulk request as outcomes. The <see cref="OrganizationServiceFault"/> is looked for through the exception chain
    /// (the SDK may wrap it).
    /// <list type="bullet">
    /// <item>No fault (a timeout, a dropped connection): every row Failed, <see cref="BulkFaultCodes.OutcomeUnknown"/>.</item>
    /// <item>A service protection fault (in the fault or an inner fault): Dataverse refused the request before it ran — every row
    /// NotSent, <see cref="BulkFaultCodes.Throttled"/>, with the fault's <c>Retry-After</c> recorded.</item>
    /// <item>A duplicate-key fault of a <paramref name="transactional"/> request: every row Failed,
    /// <see cref="BulkFaultCodes.OutcomeUnknown"/>, not rolled back — the colliding row may be one an earlier attempt of the same
    /// create wrote (task 014 review F2), so the caller reads the rows by key before deciding anything.</item>
    /// <item><paramref name="transactional"/> (<c>CreateMultiple</c> / <c>UpsertMultiple</c> on a standard table): Dataverse rolled the
    /// whole request back — every row Failed and <see cref="BulkMessageResult.RequestRolledBack"/> true, with
    /// <see cref="BulkFaultCodes.MessageNotSupported"/> when the table lacks the message, otherwise
    /// <see cref="BulkFaultCodes.BulkRequestFaulted"/>. A fault carrying elastic-table per-row details
    /// (<c>Plugin.BulkApiErrorDetails</c>) means a partial success these primitives do not model: outcome unknown.</item>
    /// <item>Not transactional (<c>ExecuteMultiple</c>): a fault of the whole batch may follow applied rows — outcome unknown.</item>
    /// </list>
    /// </summary>
    internal static BulkMessageResult MapBulkMessageFailure(
        string messageName, string entityLogicalName, int rowCount, bool transactional, Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        OrganizationServiceFault? fault = null;
        for (var current = failure; current is not null && fault is null; current = current.InnerException)
        {
            if (current is FaultException<OrganizationServiceFault> faultException)
                fault = faultException.Detail;
        }

        if (fault is null)
        {
            return AllRows(messageName, entityLogicalName, rowCount, BulkRowOutcomeKind.Failed, BulkFaultCodes.OutcomeUnknown,
                errorCode: null,
                $"The {messageName} request did not complete ({failure.GetType().Name}: {failure.Message}) and Dataverse returned no fault; " +
                "whether rows were applied is unknown.",
                rolledBack: false, outcomeUnknown: true);
        }

        if (FindServiceProtectionFault(fault) is { } throttle)
        {
            var retryAfter = ReadRetryAfter(throttle);
            return AllRows(messageName, entityLogicalName, rowCount, BulkRowOutcomeKind.NotSent, BulkFaultCodes.Throttled,
                throttle.ErrorCode, throttle.Message, rolledBack: false, outcomeUnknown: false) with
            {
                RetryAfterWaits = retryAfter is { } wait ? [wait] : [],
            };
        }

        // A duplicate key does NOT mean "nothing of these rows exists": this request was refused, but the key it collided with may
        // be the row an earlier attempt of the same create wrote before its reply was lost (task 014 review F2). The rows' state is
        // unknown until the caller reads them by key; never report it as a clean rollback the caller may resend as a create.
        if (transactional && FindDuplicateKeyFault(fault) is { } duplicate)
        {
            return AllRows(messageName, entityLogicalName, rowCount, BulkRowOutcomeKind.Failed, BulkFaultCodes.OutcomeUnknown,
                duplicate.ErrorCode,
                $"The {messageName} request was refused on a duplicate key ({duplicate.Message}); a row holding that key exists and may be " +
                "one an earlier attempt created, so whether each row is stored is unknown until it is read by key.",
                rolledBack: false, outcomeUnknown: true);
        }

        if (!transactional || fault.ErrorDetails?.ContainsKey("Plugin.BulkApiErrorDetails") == true)
        {
            return AllRows(messageName, entityLogicalName, rowCount, BulkRowOutcomeKind.Failed, BulkFaultCodes.OutcomeUnknown,
                fault.ErrorCode,
                $"The {messageName} request faulted as a whole ({fault.Message}); it is not all-or-nothing here, so whether rows were applied is unknown.",
                rolledBack: false, outcomeUnknown: true);
        }

        var code = IsBulkMessageNotSupported(fault) ? BulkFaultCodes.MessageNotSupported : BulkFaultCodes.BulkRequestFaulted;
        return AllRows(messageName, entityLogicalName, rowCount, BulkRowOutcomeKind.Failed, code, fault.ErrorCode, fault.Message,
            rolledBack: true, outcomeUnknown: false);
    }

    /// <summary>
    /// Pure: whether a fault says the table does not support the bulk message. Dataverse answers such a request with "The
    /// '&lt;message&gt;' method does not support entities of type '&lt;table&gt;'. MessageProcessorCache returned
    /// MessageProcessor.Empty."; Microsoft documents no dedicated error code, so the text is tested (the fault and its inner faults).
    /// </summary>
    internal static bool IsBulkMessageNotSupported(OrganizationServiceFault fault)
    {
        for (var current = fault; current is not null; current = current.InnerFault)
        {
            if (current.Message is { } text
                && (text.Contains("does not support entities of type", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("MessageProcessor.Empty", StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }

    /// <summary>Dataverse duplicate-key fault codes: <c>DuplicateRecord</c> (0x80040237, "SQL integrity violation"),
    /// <c>DuplicateRecordEntityKey</c> (0x80060892, an alternate key violated) and <c>CrmSQLUniqueIndexOrConstraintViolation</c>
    /// (0x80073002). Microsoft Learn, "Web service error codes".</summary>
    internal static readonly IReadOnlySet<int> DuplicateKeyErrorCodes = new HashSet<int> { -2147220937, -2147088238, -2147012606 };

    /// <summary>
    /// The CLOSED list of fault codes that lie in the row's own data: a value the row carries, or lacks, breaks its column's
    /// definition. Only such a fault is final for a bulk load (<see cref="Bulk.BulkRecordWriter"/> records it and replays it on a
    /// rerun). Several of them also depend on the column's settings (required, length, range): after an administrator widens a column, only a
    /// deliberate "judge again" of the batch sends the row again (task 037). A code whose cause can lie wholly outside the row (privilege, missing table or column, plug-in,
    /// throttle, SQL, missing lookup target, duplicate key, state, or an option value
    /// not deployed yet, <c>PicklistValueOutOfRange</c> 0x8004431A) is not listed, and an unknown code is not either: the row is then
    /// sent again, which costs a request, while a wrongly listed code would replay the failure on every rerun. Names, values and
    /// messages: Microsoft Learn, "Web service error codes (Microsoft Dataverse)".
    /// <list type="bullet">
    /// <item><c>RequiredFieldMissing</c> (0x80040200): "Required field missing."</item>
    /// <item><c>InvalidDateTime</c> (0x80040239): "The date-time format is invalid, or value is outside the supported range."</item>
    /// <item><c>InvalidCharactersInField</c> (0x80040278): "The field '{0}' contains one or more invalid characters."</item>
    /// <item><c>MoneySizeExceeded</c> (0x80040317): "Supplied value exceeded the MIN/MAX value of Money Type field."</item>
    /// <item><c>IntegerValueOutOfRange</c> (0x8004432F): "An integer provided is outside of the allowed values for this attribute."</item>
    /// <item><c>DecimalValueOutOfRange</c> (0x80044330): "A decimal value provided is outside of the allowed values for this attribute."</item>
    /// <item><c>StringLengthTooLong</c> (0x80044331): "A string value provided is too long."</item>
    /// <item><c>CrmSQLCharLengthTooLong</c> (0x80073001): "A string value provided is too long."</item>
    /// </list>
    /// </summary>
    internal static readonly IReadOnlySet<int> RowDataErrorCodes = new HashSet<int>
    {
        unchecked((int)0x80040200),
        unchecked((int)0x80040239),
        unchecked((int)0x80040278),
        unchecked((int)0x80040317),
        unchecked((int)0x8004432F),
        unchecked((int)0x80044330),
        unchecked((int)0x80044331),
        unchecked((int)0x80073001),
    };

    /// <summary>Codes that say nothing about the cause, so an inner fault may name it: none (0) and <c>UnExpected</c> (0x80040216,
    /// "An unexpected error occurred."; Microsoft Learn, "Web service error codes").</summary>
    private static readonly IReadOnlySet<int> UninformativeErrorCodes = new HashSet<int> { 0, unchecked((int)0x80040216) };

    /// <summary>
    /// Pure: the fault that decides what became of one faulted row, from the row's fault and its inner faults. A fault that is not
    /// about the row's own data always wins over one that is, wherever it stands, so a row is never taken for final while any fault of
    /// the chain has another cause. In this order:
    /// <list type="number">
    /// <item>a service protection fault;</item>
    /// <item>a duplicate-key fault (the writer resolves it by a keyed read);</item>
    /// <item>the outermost fault with any other code that is neither in <see cref="RowDataErrorCodes"/> nor uninformative (a privilege,
    /// a plug-in, a version mismatch, a code not known here);</item>
    /// <item>the outermost fault in <see cref="RowDataErrorCodes"/>: every other fault of the chain is then a data fault too, or
    /// says nothing (<see cref="UninformativeErrorCodes"/>);</item>
    /// <item>the row's fault itself.</item>
    /// </list>
    /// </summary>
    internal static OrganizationServiceFault FindDecidingRowFault(OrganizationServiceFault fault) =>
        FindServiceProtectionFault(fault)
        ?? FindDuplicateKeyFault(fault)
        ?? FindFault(fault, code => !RowDataErrorCodes.Contains(code) && !UninformativeErrorCodes.Contains(code))
        ?? FindFault(fault, RowDataErrorCodes.Contains)
        ?? fault;

    /// <summary>Pure: the fault (or inner fault) carrying a duplicate-key error code, or null.</summary>
    internal static OrganizationServiceFault? FindDuplicateKeyFault(OrganizationServiceFault fault) =>
        FindFault(fault, DuplicateKeyErrorCodes.Contains);

    /// <summary>Pure: the fault (or inner fault) carrying a service protection error code, or null.</summary>
    internal static OrganizationServiceFault? FindServiceProtectionFault(OrganizationServiceFault fault) =>
        FindFault(fault, ServiceProtectionErrorCodes.Contains);

    /// <summary>Pure: the outermost of the fault and its inner faults whose error code matches, or null.</summary>
    private static OrganizationServiceFault? FindFault(OrganizationServiceFault fault, Func<int, bool> matches)
    {
        for (var current = fault; current is not null; current = current.InnerFault)
        {
            if (matches(current.ErrorCode))
                return current;
        }

        return null;
    }

    /// <summary>Pure: the <c>Retry-After</c> a service protection fault carries in its <c>ErrorDetails</c> (a <see cref="TimeSpan"/>,
    /// or a number of seconds), or null when it carries none.</summary>
    internal static TimeSpan? ReadRetryAfter(OrganizationServiceFault fault)
    {
        if (fault.ErrorDetails is null || !fault.ErrorDetails.TryGetValue("Retry-After", out var value))
            return null;

        return value switch
        {
            TimeSpan wait when wait >= TimeSpan.Zero => wait,
            int seconds when seconds >= 0 => TimeSpan.FromSeconds(seconds),
            double seconds when seconds >= 0 => TimeSpan.FromSeconds(seconds),
            _ => null,
        };
    }

    private static Guid? NonEmpty(Guid? id) => id is { } value && value != Guid.Empty ? value : null;

    private static BulkMessageResult UnmatchedSuccess(string messageName, string entityLogicalName, int rowCount) =>
        AllRows(messageName, entityLogicalName, rowCount, BulkRowOutcomeKind.Failed, BulkFaultCodes.OutcomeUnknown, errorCode: null,
            $"Dataverse answered the {messageName} request without a fault, but the response could not be matched to the rows; " +
            "whether each row was applied is unknown.",
            rolledBack: false, outcomeUnknown: true);

    private static BulkMessageResult AllRows(
        string messageName, string entityLogicalName, int rowCount, BulkRowOutcomeKind kind, string faultCode, int? errorCode,
        string message, bool rolledBack, bool outcomeUnknown)
    {
        var rows = new BulkRowOutcome[rowCount];
        for (var index = 0; index < rowCount; index++)
            rows[index] = new BulkRowOutcome(index, kind, null, faultCode, errorCode, message);

        return new BulkMessageResult
        {
            MessageName = messageName,
            EntityLogicalName = entityLogicalName,
            Rows = rows,
            RequestRolledBack = rolledBack,
            OutcomeUnknown = outcomeUnknown,
            RequestFaultCode = faultCode,
        };
    }

    public async Task<Entity> RetrieveByAlternateKeyAsync(
        string entityLogicalName,
        KeyAttributeCollection alternateKeyValues,
        string[]? columns = null,
        CancellationToken ct = default)
    {
        try
        {
            _logger.LogDebug(
                "[DATAVERSE] Retrieving {EntityType} by alternate key with {KeyCount} keys",
                entityLogicalName,
                alternateKeyValues.Count);

            // Build column set - callers SHOULD always provide explicit columns for performance
            ColumnSet columnSet;
            if (columns != null && columns.Length > 0)
            {
                columnSet = new ColumnSet(columns);
            }
            else
            {
                _logger.LogWarning(
                    "[DATAVERSE-PERF] RetrieveByAlternateKeyAsync called without explicit columns for {EntityType}. " +
                    "This returns all columns and should be avoided for performance. Pass explicit column list.",
                    entityLogicalName);
                columnSet = new ColumnSet(false); // Return no columns (ID only) rather than all columns
            }

            // Use RetrieveRequest with KeyAttributes for alternate key lookup
            var retrieveRequest = new Microsoft.Xrm.Sdk.Messages.RetrieveRequest
            {
                Target = new EntityReference(entityLogicalName, alternateKeyValues),
                ColumnSet = columnSet
            };

            var response = await Task.Run(() =>
                (Microsoft.Xrm.Sdk.Messages.RetrieveResponse)_serviceClient.Execute(retrieveRequest),
                ct);

            if (response?.Entity == null)
            {
                throw new InvalidOperationException(
                    $"Entity {entityLogicalName} not found with provided alternate key values");
            }

            _logger.LogDebug(
                "[DATAVERSE] Retrieved {EntityType} by alternate key. Record ID: {RecordId}",
                entityLogicalName,
                response.Entity.Id);

            return response.Entity;
        }
        catch (Exception ex)
        {
            // Key VALUES are never logged: several alternate keys carry person ids (#2292). Names and count only.
            if (IsAlternateKeyNoMatch(ex))
            {
                // An absent row is an ordinary answer for probe-then-create callers, not an error (#2292).
                _logger.LogDebug(
                    "[DATAVERSE] {EntityType} alternate-key retrieve matched no row ({KeyCount} keys)",
                    entityLogicalName,
                    alternateKeyValues.Count);
            }
            else
            {
                _logger.LogError(
                    exception: ex,
                    message: "[DATAVERSE] Error retrieving {EntityType} by alternate key. Key names: {AlternateKeyNames}",
                    entityLogicalName,
                    string.Join(", ", alternateKeyValues.Select(k => k.Key)));
            }

            // Same wrapper for every failure, miss included — callers classify the inner chain.
            throw new InvalidOperationException(
                $"Failed to retrieve {entityLogicalName} by alternate key: {ex.Message}", ex);
        }
    }

    // ========================================
    // KPI Assessment Operations (Matter Performance KPI R1)
    // ========================================

    public async Task<KpiAssessmentRecord[]> QueryKpiAssessmentsAsync(
        Guid parentId,
        string parentLookupField = "sprk_matter",
        int? performanceArea = null,
        int top = 0,
        CancellationToken ct = default)
    {
        _logger.LogDebug(
            "Querying KPI assessments for {ParentField}={ParentId}, area={Area}, top={Top}",
            parentLookupField, parentId, performanceArea, top);

        var query = new QueryExpression("sprk_kpiassessment")
        {
            ColumnSet = new ColumnSet("sprk_kpigradescore", "createdon"),
            Criteria = new FilterExpression
            {
                Conditions =
                {
                    new ConditionExpression(parentLookupField, ConditionOperator.Equal, parentId)
                }
            },
            Orders = { new OrderExpression("createdon", OrderType.Descending) }
        };

        if (performanceArea.HasValue)
        {
            query.Criteria.Conditions.Add(
                new ConditionExpression("sprk_performancearea", ConditionOperator.Equal, performanceArea.Value));
        }

        if (top > 0)
        {
            query.TopCount = top;
        }

        // When top > 0, TopCount limits results so single-page retrieval is safe.
        // When top == 0 (all records), use paging to avoid silent truncation at 5,000 records.
        List<Entity> entities;
        if (top > 0)
        {
            var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
            entities = results.Entities.ToList();
        }
        else
        {
            entities = await RetrieveAllPagesAsync(query, ct);
        }

        return entities
            .Select(e => new KpiAssessmentRecord
            {
                Id = e.Id,
                Grade = e.GetAttributeValue<OptionSetValue>("sprk_kpigradescore")?.Value ?? 0,
                CreatedOn = e.GetAttributeValue<DateTime>("createdon")
            })
            .ToArray();
    }

    /// <summary>
    /// Batch-query KPI assessments for multiple performance areas in a single ExecuteMultipleRequest.
    /// Reduces 3 sequential Dataverse round-trips to 1 for scorecard calculation.
    /// Falls back to Task.WhenAll if ExecuteMultiple fails.
    /// </summary>
    public async Task<Dictionary<int, KpiAssessmentRecord[]>> BatchQueryKpiAssessmentsAsync(
        Guid parentId,
        string parentLookupField,
        int[] performanceAreas,
        int top = 0,
        CancellationToken ct = default)
    {
        if (performanceAreas.Length == 0)
            return new Dictionary<int, KpiAssessmentRecord[]>();

        _logger.LogDebug(
            "Batch querying KPI assessments for {ParentField}={ParentId}, areas=[{Areas}]",
            parentLookupField, parentId, string.Join(",", performanceAreas));

        try
        {
            var executeMultipleRequest = new Microsoft.Xrm.Sdk.Messages.ExecuteMultipleRequest
            {
                Settings = new Microsoft.Xrm.Sdk.ExecuteMultipleSettings
                {
                    ContinueOnError = true,
                    ReturnResponses = true
                },
                Requests = new Microsoft.Xrm.Sdk.OrganizationRequestCollection()
            };

            // Build one RetrieveMultipleRequest per performance area
            foreach (var area in performanceAreas)
            {
                var query = new QueryExpression("sprk_kpiassessment")
                {
                    ColumnSet = new ColumnSet("sprk_kpigradescore", "createdon"),
                    Criteria = new FilterExpression
                    {
                        Conditions =
                        {
                            new ConditionExpression(parentLookupField, ConditionOperator.Equal, parentId),
                            new ConditionExpression("sprk_performancearea", ConditionOperator.Equal, area)
                        }
                    },
                    Orders = { new OrderExpression("createdon", OrderType.Descending) }
                };

                if (top > 0)
                    query.TopCount = top;

                executeMultipleRequest.Requests.Add(
                    new Microsoft.Xrm.Sdk.Messages.RetrieveMultipleRequest { Query = query });
            }

            var multipleResponse = (Microsoft.Xrm.Sdk.Messages.ExecuteMultipleResponse)
                await _serviceClient.ExecuteAsync(executeMultipleRequest, ct);

            var result = new Dictionary<int, KpiAssessmentRecord[]>();

            for (var i = 0; i < performanceAreas.Length; i++)
            {
                var area = performanceAreas[i];

                if (multipleResponse.Responses[i].Fault != null)
                {
                    _logger.LogWarning(
                        "Batch KPI query faulted for area {Area}: {FaultMessage}",
                        area, multipleResponse.Responses[i].Fault.Message);
                    result[area] = Array.Empty<KpiAssessmentRecord>();
                    continue;
                }

                var retrieveResponse = (Microsoft.Xrm.Sdk.Messages.RetrieveMultipleResponse)
                    multipleResponse.Responses[i].Response;

                result[area] = retrieveResponse.EntityCollection.Entities
                    .Select(e => new KpiAssessmentRecord
                    {
                        Id = e.Id,
                        Grade = e.GetAttributeValue<OptionSetValue>("sprk_kpigradescore")?.Value ?? 0,
                        CreatedOn = e.GetAttributeValue<DateTime>("createdon")
                    })
                    .ToArray();
            }

            _logger.LogDebug(
                "Batch KPI query complete: {AreaCount} areas, {TotalRecords} total records",
                performanceAreas.Length,
                result.Values.Sum(a => a.Length));

            return result;
        }
        catch (Exception ex)
        {
            // Fall back to Task.WhenAll if batch fails (per task constraint)
            _logger.LogWarning(ex,
                "ExecuteMultiple batch failed for KPI assessments, falling back to parallel queries");

            var tasks = performanceAreas.Select(area =>
                QueryKpiAssessmentsAsync(parentId, parentLookupField, area, top, ct));

            var results = await Task.WhenAll(tasks);

            var fallbackResult = new Dictionary<int, KpiAssessmentRecord[]>();
            for (var i = 0; i < performanceAreas.Length; i++)
            {
                fallbackResult[performanceAreas[i]] = results[i];
            }
            return fallbackResult;
        }
    }

    /// <summary>
    /// Get a field mapping profile with its rules in a single operation.
    /// For the ServiceClient implementation, delegates to sequential calls since
    /// field mapping entities are only fully implemented in DataverseWebApiService.
    /// </summary>
    public async Task<FieldMappingProfileEntity?> GetFieldMappingProfileWithRulesAsync(
        string sourceEntity,
        string targetEntity,
        bool activeRulesOnly = true,
        CancellationToken ct = default)
    {
        // ServiceClient impl stubs return null/empty for field mapping operations.
        // Delegate to the existing sequential pattern.
        var profile = await GetFieldMappingProfileAsync(sourceEntity, targetEntity, ct);
        if (profile == null)
            return null;

        profile.Rules = (await GetFieldMappingRulesAsync(profile.Id, activeRulesOnly, ct)).ToList();
        return profile;
    }

    // ========================================
    // Communication Account Operations (Email Communication R1 — Phase 6)
    // ========================================

    public async Task<Entity[]> QueryCommunicationAccountsAsync(string filter, string select, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying communication accounts from Dataverse with filter: {Filter}", filter);

        var columns = select.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var query = new QueryExpression("sprk_communicationaccount")
        {
            ColumnSet = new ColumnSet(columns)
        };

        // Parse basic OData filter: "field eq value and field eq value"
        var parts = filter.Split(" and ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            var tokens = part.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length != 3 || !string.Equals(tokens[1], "eq", StringComparison.OrdinalIgnoreCase))
                continue;

            var field = tokens[0];
            var rawValue = tokens[2];

            if (bool.TryParse(rawValue, out var boolVal))
                query.Criteria.Conditions.Add(new ConditionExpression(field, ConditionOperator.Equal, boolVal));
            else if (int.TryParse(rawValue, out var intVal))
                query.Criteria.Conditions.Add(new ConditionExpression(field, ConditionOperator.Equal, intVal));
            else
                query.Criteria.Conditions.Add(new ConditionExpression(field, ConditionOperator.Equal, rawValue));
        }

        var allEntities = await RetrieveAllPagesAsync(query, ct);

        _logger.LogDebug("Found {Count} communication accounts", allEntities.Count);

        return allEntities.ToArray();
    }

    public async Task<bool> ExistsCommunicationByGraphMessageIdAsync(string graphMessageId, CancellationToken ct = default)
    {
        _logger.LogDebug("Checking if sprk_communication exists for GraphMessageId: {GraphMessageId}", graphMessageId);

        var query = new QueryExpression("sprk_communication")
        {
            ColumnSet = new ColumnSet("sprk_communicationid"),
            TopCount = 1
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression("sprk_graphmessageid", ConditionOperator.Equal, graphMessageId));

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);

        var exists = results.Entities.Count > 0;
        _logger.LogDebug(
            "Dedup check for GraphMessageId {GraphMessageId}: exists={Exists}",
            graphMessageId, exists);

        return exists;
    }

    /// <inheritdoc />
    public async Task<(Guid Id, bool WasDuplicate)> CreateCommunicationRaceProofAsync(
        Entity communication, string? internetMessageId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(communication);

        // No canonical key → the task-020 alternate key does not apply (multiple null-keyed rows are
        // permitted). Create unguarded via the raw client; the caller keeps its NFR-04 non-fatal wrapper.
        if (string.IsNullOrWhiteSpace(internetMessageId))
        {
            var plainId = await _serviceClient.CreateAsync(communication, ct);
            return (plainId, false);
        }

        try
        {
            var id = await _serviceClient.CreateAsync(communication, ct);
            _logger.LogInformation(
                "[DATAVERSE] Created sprk_communication {Id} (first writer for internetMessageId)", id);
            return (id, false);
        }
        catch (Exception ex) when (IsAlternateKeyDuplicate(ex))
        {
            // Another writer won the race for this internet-message-id — the task-020 UNIQUE alternate key
            // rejected our insert (0x80060892). Reconcile to the canonical row instead of throwing (NFR-02:
            // structural dedup closes the check-then-insert race window app-level pre-checks cannot).
            _logger.LogInformation(
                "[DATAVERSE] sprk_communication create lost the race for internetMessageId {InternetMessageId} " +
                "(alternate-key duplicate) — reconciling to the canonical row", internetMessageId);

            var existing = await GetCommunicationByInternetMessageIdAsync(internetMessageId, ct);
            if (existing is not null)
                return (existing.Id, true);

            // Very rare: the key reported a duplicate but the canonical row can't be re-read (e.g. deleted
            // between the fault and the reconcile query). Surface a wrapped failure so the caller's NFR-04
            // non-fatal wrapper logs + degrades rather than silently dropping the message.
            throw new InvalidOperationException(
                $"sprk_communication alternate-key duplicate for internetMessageId '{internetMessageId}', " +
                "but the canonical row could not be reconciled.");
        }
    }

    /// <summary>
    /// True when <paramref name="ex"/> (or any inner exception) is the Dataverse alternate-key duplicate
    /// fault raised by a UNIQUE key (e.g. the task-020 key on <c>sprk_internetmessageid</c>). Walks the
    /// exception chain because <c>ServiceClient.CreateAsync</c> may surface the fault directly OR wrapped
    /// (<c>DataverseOperationException</c> / a re-thrown <c>InvalidOperationException</c>). Matches the typed
    /// <c>OrganizationServiceFault.ErrorCode</c> <c>0x80060892</c> first (deterministic), with a message
    /// fallback mirroring the existing duplicate-association idiom in <see cref="AssociateAsync"/>.
    /// <para>
    /// Pure classification (Exception → bool) — the correctness core of the race-proof create (FR-C1 /
    /// NFR-02). Exposed <c>public static</c> so it is (a) unit-testable through the public surface without a
    /// live ServiceClient (ADR-038: test pure logic, not the un-fakeable SDK boundary) and (b) reusable by
    /// the upload→communication dedup path (task 043), which must classify the SAME duplicate-key fault.
    /// </para>
    /// </summary>
    public static bool IsAlternateKeyDuplicate(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is FaultException<OrganizationServiceFault> fault
                && fault.Detail?.ErrorCode == unchecked((int)0x80060892))
                return true;

            var m = e.Message;
            if (!string.IsNullOrEmpty(m) && (
                m.Contains("0x80060892", StringComparison.OrdinalIgnoreCase) ||
                m.Contains("Entity Key", StringComparison.OrdinalIgnoreCase) ||
                (m.Contains("duplicate", StringComparison.OrdinalIgnoreCase)
                 && m.Contains("already exists", StringComparison.OrdinalIgnoreCase))))
                return true;
        }
        return false;
    }

    /// <summary>
    /// True when <paramref name="ex"/> (or any inner exception) is the Dataverse fault an <b>alternate-key</b>
    /// retrieve raises when no row matches: <see cref="OrganizationServiceFault.ErrorCode"/> <c>0x80060891</c>
    /// ("A record with the specified key values does not exist in … entity"). Walks the chain because
    /// <see cref="RetrieveByAlternateKeyAsync"/> wraps every failure in one <see cref="InvalidOperationException"/>.
    /// <para>
    /// <b>Exact code, typed only.</b> <c>0x80060892</c> is one integer away and means duplicate / not-Active key
    /// (<see cref="IsAlternateKeyDuplicate"/>), so no range or prefix match. No message fallback: Dataverse fault
    /// messages are localized. The by-id "does not exist" code (<c>0x80040217</c>) is a different answer and is
    /// not matched. This method does NOT match <see cref="RetrieveByAlternateKeyAsync"/>'s own
    /// "not found with provided alternate key values" throw (a null response); callers that need it check it
    /// separately.
    /// </para>
    /// <para>
    /// Lets probe-then-create callers read a miss as "create" while any other fault still propagates
    /// (#2292: <c>MembershipJunctionUpdater</c> dead-lettered every first-time membership event because it
    /// string-matched the outer wrapper). Also used by <c>DocumentUrlIdentityResolution</c>.
    /// </para>
    /// </summary>
    public static bool IsAlternateKeyNoMatch(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is FaultException<OrganizationServiceFault> fault
                && fault.Detail?.ErrorCode == unchecked((int)0x80060891))
                return true;
        }
        return false;
    }

    /// <summary>
    /// True when <paramref name="ex"/> (or any inner exception) is the Dataverse answer for a by-id retrieve of a row that
    /// does not exist: <see cref="FaultException{TDetail}"/> of <see cref="OrganizationServiceFault"/> with
    /// <see cref="OrganizationServiceFault.ErrorCode"/> <c>0x80040217</c> ("Entity '…' With Id = … Does Not Exist").
    /// <para>
    /// The typed fault is matched anywhere in the chain, so a wrapper exception does not hide it. When no typed fault is present
    /// (a wrapper that kept only the text), a case-insensitive text fallback matches <c>0x80040217</c> or "does not exist", except
    /// a message that names an attribute (a missing column is a schema fault, not a missing row).
    /// </para>
    /// <para>
    /// This is the by-id answer; the alternate-key answer (<c>0x80060891</c>) is <see cref="IsAlternateKeyNoMatch"/>.
    /// </para>
    /// </summary>
    public static bool IsRecordNotFound(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is FaultException<OrganizationServiceFault> fault
                && fault.Detail?.ErrorCode == unchecked((int)0x80040217))
                return true;
        }

        // A typed fault anywhere in the chain has said what it is (a key that matches no row, say), so its code decides: a wrapper whose
        // text repeats the inner fault's message must not override it.
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is FaultException<OrganizationServiceFault> { Detail.ErrorCode: not 0 })
                return false;
        }

        for (var e = ex; e is not null; e = e.InnerException)
        {
            var m = e.Message;
            if (m.Contains("0x80040217", StringComparison.OrdinalIgnoreCase)
                || (m.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
                    && !m.Contains("attribute", StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }

    // ========================================
    // Communication Association Queries (Email Communication R2 — Task 024)
    // ========================================

    public async Task<Entity?> GetCommunicationByGraphMessageIdAsync(string graphMessageId, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying sprk_communication by GraphMessageId for association: {GraphMessageId}", graphMessageId);

        var query = new QueryExpression("sprk_communication")
        {
            ColumnSet = new ColumnSet(
                "sprk_communicationid", "sprk_regardingmatter",
                "sprk_regardingorganization", "sprk_regardingperson",
                "sprk_associationstatus"),
            TopCount = 1
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression("sprk_graphmessageid", ConditionOperator.Equal, graphMessageId));

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        return results.Entities.Count > 0 ? results.Entities[0] : null;
    }

    public async Task<Entity?> GetCommunicationByInternetMessageIdAsync(string internetMessageId, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying sprk_communication by InternetMessageId for thread matching: {InternetMessageId}", internetMessageId);

        var query = new QueryExpression("sprk_communication")
        {
            ColumnSet = new ColumnSet(
                "sprk_communicationid", "sprk_regardingmatter",
                "sprk_regardingorganization", "sprk_regardingperson",
                "sprk_associationstatus"),
            TopCount = 1
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression("sprk_internetmessageid", ConditionOperator.Equal, internetMessageId));

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        return results.Entities.Count > 0 ? results.Entities[0] : null;
    }

    public async Task<Entity?> QueryContactByEmailAsync(string emailAddress, CancellationToken ct = default, Action? reportFailedLookup = null)
    {
        _logger.LogDebug("Querying contact by email: {Email}", emailAddress);

        var query = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet("contactid", "fullname", "parentcustomerid"),
            TopCount = 2 // one more than is used, to see that there is a second
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression("emailaddress1", ConditionOperator.Equal, emailAddress));
        query.Criteria.Conditions.Add(
            new ConditionExpression("statecode", ConditionOperator.Equal, 0)); // Active only

        return await OneOfAsync(query, reportFailedLookup, ct);
    }

    public async Task<IReadOnlyList<Entity>> QueryContactsByFullNameAsync(string fullName, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying contacts by full name: {FullName}", fullName);

        if (string.IsNullOrWhiteSpace(fullName))
            return Array.Empty<Entity>();

        var query = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet("contactid", "fullname"),
            TopCount = 10 // duplicate-named contacts are legitimate; the reviewer picks. Bounded for safety.
        };
        // Exact full-name match (Dataverse Equal is case-insensitive) — the precision guard for the
        // contact-name rung. Active only. firstname/lastname are composed into fullname, so matching fullname
        // covers the "first + last" case without a second condition.
        query.Criteria.Conditions.Add(
            new ConditionExpression("fullname", ConditionOperator.Equal, fullName.Trim()));
        query.Criteria.Conditions.Add(
            new ConditionExpression("statecode", ConditionOperator.Equal, 0)); // Active only

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        return results.Entities.ToList();
    }

    public async Task<IReadOnlyList<Entity>> QueryContactMembershipsAsync(Guid contactId, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying contact memberships for {ContactId}", contactId);

        var query = new QueryExpression("sprk_userentityassociation")
        {
            ColumnSet = new ColumnSet("sprk_entitylogicalname", "sprk_entityrecordid", "sprk_role")
        };
        // Person side = Contact (personidtype 2); personid is stored as a canonical 36-char lowercase GUID.
        query.Criteria.Conditions.Add(
            new ConditionExpression("sprk_personid", ConditionOperator.Equal, contactId.ToString("D").ToLowerInvariant()));
        query.Criteria.Conditions.Add(
            new ConditionExpression("sprk_personidtype", ConditionOperator.Equal, 2));
        query.Criteria.Conditions.Add(
            new ConditionExpression("statecode", ConditionOperator.Equal, 0)); // Active only

        var results = await DocumentCalls.RetrieveMultipleAsync(query, ct);
        return results.Entities.ToList();
    }

    public async Task<Entity?> QueryAccountByDomainAsync(string domain, CancellationToken ct = default, Action? reportFailedLookup = null)
    {
        _logger.LogDebug("Querying account by domain: {Domain}", domain);

        var query = new QueryExpression("account")
        {
            ColumnSet = new ColumnSet("accountid", "name"),
            TopCount = 2 // one more than is used, to see that there is a second
        };
        // Match on the sprk_domain field (exact). account + sprk_organization both carry sprk_domain
        // (owner-added 2026-07-14); replaces the prior loose emailaddress1 substring match.
        query.Criteria.Conditions.Add(
            new ConditionExpression("sprk_domain", ConditionOperator.Equal, domain));
        query.Criteria.Conditions.Add(
            new ConditionExpression("statecode", ConditionOperator.Equal, 0)); // Active only

        return await OneOfAsync(query, reportFailedLookup, ct);
    }

    public async Task<Entity?> QueryOrganizationByDomainAsync(string domain, CancellationToken ct = default, Action? reportFailedLookup = null)
    {
        _logger.LogDebug("Querying sprk_organization by domain: {Domain}", domain);

        var query = new QueryExpression("sprk_organization")
        {
            ColumnSet = new ColumnSet("sprk_organizationid", "sprk_organizationname"),
            TopCount = 2 // one more than is used, to see that there is a second
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression("sprk_domain", ConditionOperator.Equal, domain));
        query.Criteria.Conditions.Add(
            new ConditionExpression("statecode", ConditionOperator.Equal, 0)); // Active only

        return await OneOfAsync(query, reportFailedLookup, ct);
    }

    public async Task<Entity?> QueryMatterByReferenceNumberAsync(string referenceNumber, CancellationToken ct = default, Action? reportFailedLookup = null)
    {
        _logger.LogDebug("Querying sprk_matter by reference number: {ReferenceNumber}", referenceNumber);

        var query = new QueryExpression("sprk_matter")
        {
            ColumnSet = new ColumnSet("sprk_matterid", "sprk_name"),
            TopCount = 2 // one more than is used, to see that there is a second
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression("sprk_referencenumber", ConditionOperator.Equal, referenceNumber));
        query.Criteria.Conditions.Add(
            new ConditionExpression("statecode", ConditionOperator.Equal, 0)); // Active only

        return await OneOfAsync(query, reportFailedLookup, ct);
    }

    /// <summary>The first row of <paramref name="query"/>, which asks for two; a second row is reported.</summary>
    private async Task<Entity?> OneOfAsync(QueryExpression query, Action? reportFailedLookup, CancellationToken ct)
    {
        var rows = (await DocumentCalls.RetrieveMultipleAsync(query, ct)).Entities;
        if (rows.Count > 1)
            reportFailedLookup?.Invoke();

        return rows.Count > 0 ? rows[0] : null;
    }

    public async Task<Entity?> QueryRecordTypeRefAsync(string entityLogicalName, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying sprk_recordtype_ref by logical name: {EntityLogicalName}", entityLogicalName);

        var query = new QueryExpression("sprk_recordtype_ref")
        {
            // The number column too (task 097 round 9): every writer that resolves the row takes its reference-number
            // attribute from it (RegardingRecordType.RecordNumberFieldOf) instead of a hard-coded map.
            ColumnSet = new ColumnSet("sprk_recordtype_refid", "sprk_recorddisplayname", RegardingRecordType.RecordNumberFieldColumn),
            TopCount = 1
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression("sprk_recordlogicalname", ConditionOperator.Equal, entityLogicalName));
        query.Criteria.Conditions.Add(
            new ConditionExpression("statecode", ConditionOperator.Equal, 0));

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        return results.Entities.Count > 0 ? results.Entities[0] : null;
    }

    public async Task<IReadOnlyList<Entity>> QueryAllRecordTypeRefsAsync(CancellationToken ct = default)
    {
        _logger.LogDebug("Querying full sprk_recordtype_ref catalog (identifier-rung roster)");

        var query = new QueryExpression("sprk_recordtype_ref")
        {
            ColumnSet = new ColumnSet(
                "sprk_recordtype_refid",
                "sprk_recordlogicalname",
                "sprk_regardingfield",
                "sprk_regardingrecordnumberfield"),
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression("statecode", ConditionOperator.Equal, 0)); // Active only

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        return results.Entities;
    }

    public async Task<IReadOnlyList<Entity>> QueryRecordsByNumberFieldAsync(
        string entityLogicalName, string numberFieldLogicalName, string value, CancellationToken ct = default)
    {
        // Defensive: a dirty/typo'd catalog row (null/blank field) or an empty value degrades to no-match,
        // never a wrong-field query (NFR-04). The identifier rung already guards, but guard here too.
        if (string.IsNullOrWhiteSpace(entityLogicalName)
            || string.IsNullOrWhiteSpace(numberFieldLogicalName)
            || string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<Entity>();
        }

        _logger.LogDebug(
            "Reverse-lookup {Entity}.{Field} == {Value}", entityLogicalName, numberFieldLogicalName, value);

        var query = new QueryExpression(entityLogicalName)
        {
            // Return the number field (the id is always populated on the returned Entity). A small TopCount
            // still detects same-field duplicates (2+ rows → the caller surfaces Ambiguous) while capping cost.
            ColumnSet = new ColumnSet(numberFieldLogicalName),
            TopCount = 5,
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression(numberFieldLogicalName, ConditionOperator.Equal, value));
        query.Criteria.Conditions.Add(
            new ConditionExpression("statecode", ConditionOperator.Equal, 0)); // Active only

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        return results.Entities;
    }

    public async Task<IReadOnlyList<Entity>> QueryRecordsByNumberFieldValuesAsync(
        string entityLogicalName, string numberFieldLogicalName, IReadOnlyCollection<string> values, CancellationToken ct = default)
    {
        // Defensive (NFR-04): a dirty/typo'd catalog row (null/blank field) or an empty value set degrades to
        // no-match, never a wrong-field query. Filter out blank values; if none remain, do zero Dataverse work.
        if (string.IsNullOrWhiteSpace(entityLogicalName)
            || string.IsNullOrWhiteSpace(numberFieldLogicalName)
            || values is null)
        {
            return Array.Empty<Entity>();
        }

        var distinctValues = values
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (distinctValues.Length == 0)
        {
            return Array.Empty<Entity>();
        }

        _logger.LogDebug(
            "Reverse-lookup (batched) {Entity}.{Field} In [{ValueCount} values]",
            entityLogicalName, numberFieldLogicalName, distinctValues.Length);

        var query = new QueryExpression(entityLogicalName)
        {
            // Return the number field so the caller re-associates each match to the value it matched. Headroom
            // of 5 per value preserves the single-value path's same-field-duplicate detection (2+ → Ambiguous)
            // while capping cost; unique-by-design record numbers never approach it.
            ColumnSet = new ColumnSet(numberFieldLogicalName),
            TopCount = Math.Min(distinctValues.Length * 5, 250),
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression(numberFieldLogicalName, ConditionOperator.In, distinctValues));
        query.Criteria.Conditions.Add(
            new ConditionExpression("statecode", ConditionOperator.Equal, 0)); // Active only

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        return results.Entities;
    }

    public async Task<Guid?> QuerySystemUserByAzureAdOidAsync(string azureAdObjectId, CancellationToken ct = default)
    {
        _logger.LogDebug("Querying systemuser by Azure AD OID: {AzureAdOid}", azureAdObjectId);

        var query = new QueryExpression("systemuser")
        {
            ColumnSet = new ColumnSet("systemuserid"),
            TopCount = 1
        };
        query.Criteria.Conditions.Add(
            new ConditionExpression("azureactivedirectoryobjectid", ConditionOperator.Equal, azureAdObjectId));
        // Issue #1576: a disabled systemuser keeps its oid; it must not resolve as a sender or caller.
        query.Criteria.Conditions.Add(
            new ConditionExpression("isdisabled", ConditionOperator.Equal, false));

        var results = await _serviceClient.RetrieveMultipleAsync(query, ct);
        if (results.Entities.Count == 0)
        {
            _logger.LogWarning("No active Dataverse systemuser found for Azure AD OID {AzureAdOid}", azureAdObjectId);
            return null;
        }

        var systemUserId = results.Entities[0].Id;
        _logger.LogDebug("Mapped Azure AD OID {AzureAdOid} to Dataverse systemuserid {SystemUserId}",
            azureAdObjectId, systemUserId);
        return systemUserId;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            // Only dispose if the connection was actually established — never trigger the lazy connect
            // just to dispose it.
            if (_lazyServiceClient.IsValueCreated)
                _lazyServiceClient.Value.Dispose();
            _disposed = true;
        }
    }
}
