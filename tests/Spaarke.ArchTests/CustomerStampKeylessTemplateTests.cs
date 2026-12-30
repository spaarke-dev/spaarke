using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Owner decision D13 (customer-provisioning-orchestration-r1 task 244, plan G16) and ADR-028 (app-only outbound on the
/// managed identity): a customer stamp is keyless. The stamp resources listed in <see cref="LocalAuthTypes"/> refuse
/// keys, Storage refuses shared keys, nothing in the template mints or emits a key, and the identities that need
/// data-plane access hold roles instead.
/// </summary>
/// <remarks>
/// <para>Reads the checked-in compile of <c>customer.bicep</c> (<c>infrastructure/bicep/customer.json</c>). CI publishes its
/// own compile of the same <c>customer.bicep</c> for H2a, so the checked-in JSON is only as current as the last
/// recompile — recompile it with every module change (procedure below). A module edit that re-enables local auth, or a
/// new module that never disabled it, then fails here rather than on a live stamp. Keys
/// came back before because nothing stopped them (plan D13, "no forcing function"); this is that forcing function on
/// the template side, and T230's one-real-MI-call-per-service is the runtime side.</para>
/// <para><b>MAINTENANCE PROCEDURE</b>: a failure names the resource or expression. Fix the module — do not add an
/// exemption. A new resource of a type already listed (e.g. the Content Safety account T246 added is a
/// <c>Microsoft.CognitiveServices/accounts</c>) is checked automatically — raise its minimum count. A NEW resource TYPE that
/// supports <c>disableLocalAuth</c> belongs in <see cref="LocalAuthTypes"/>, or in the documented exclusions below with a
/// reason. Regenerate <c>customer.json</c> with <c>az bicep build --file customer.bicep --outfile customer.json</c> after
/// any module change.</para>
/// <para><b>Exclusions</b> (key-capable types in the stamp that are deliberately not in <see cref="LocalAuthTypes"/>):
/// <c>Microsoft.Insights/components</c> — telemetry ingestion uses the connection string's instrumentation key, and
/// Entra-only ingestion needs agent configuration on the App Service (not a data-access key; out of D13's scope).</para>
/// <para>Per <c>tests/CLAUDE.md</c> "Structural fitness functions" this file is MAINTAIN-class.</para>
/// </remarks>
public class CustomerStampKeylessTemplateTests
{
    /// <summary>Resource types whose key/SAS auth a stamp disables with <c>properties.disableLocalAuth</c>, with the minimum count the stamp deploys.</summary>
    private static readonly IReadOnlyDictionary<string, int> LocalAuthTypes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.Search/searchServices"] = 1,
        ["Microsoft.CognitiveServices/accounts"] = 4, // OpenAI + Document Intelligence + Content Safety (T246) + Content Understanding (eBilling, deployEbilling)
        ["Microsoft.ServiceBus/namespaces"] = 1,
        ["Microsoft.DocumentDB/databaseAccounts"] = 1, // Cosmos — added by the owner 2026-10-06
        ["Microsoft.SignalRService/signalR"] = 0, // optional (signalrEnabled); checked whenever present
    };

    private const string SearchServiceContributorRoleId = "7ca78c08-252a-4471-8644-bb5ff32d4ba0";
    private const string SearchIndexDataReaderRoleId = "1407120a-92aa-4202-b7e9-c0e197c71c8f";
    private const string L2PrincipalExpression = "[parameters('controlPlaneUamiPrincipalId')]";

    private const string StorageBlobDataContributorRoleId = "ba92f5b4-2d11-453d-a403-e96b0029c9fe";
    private const string StorageBlobDataReaderRoleId = "2a2b9908-6ea1-4ae2-8e65-a410df84e7d1";

    /// <summary>Built-in Storage Blob Data Contributor, Owner and Reader.</summary>
    private static readonly string[] BlobDataRoleIds =
    [
        StorageBlobDataContributorRoleId,
        "b7e6dc6d-f1e8-4753-8033-0f276bb0955b",
        "2a2b9908-6ea1-4ae2-8e65-a410df84e7d1",
    ];

    private const string BlobDataActionPrefix = "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/";
    private const string BlobTagsReadDataAction = "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/tags/read";

    /// <summary>Built-in Storage Blob Data Contributor's <c>actions</c>, verbatim (<c>az role definition list --name
    /// "Storage Blob Data Contributor"</c>, 2026-10-21, recorded in ebilling-r1 notes/091-storage-provisioning.md §3).</summary>
    private static readonly string[] ContributorActions =
    [
        "Microsoft.Storage/storageAccounts/blobServices/containers/delete",
        "Microsoft.Storage/storageAccounts/blobServices/containers/read",
        "Microsoft.Storage/storageAccounts/blobServices/containers/write",
        "Microsoft.Storage/storageAccounts/blobServices/generateUserDelegationKey/action",
    ];

    /// <summary>Built-in Storage Blob Data Contributor's <c>dataActions</c>, verbatim (same read).</summary>
    private static readonly string[] ContributorDataActions =
    [
        "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/delete",
        "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/read",
        "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/write",
        "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/move/action",
        "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/add/action",
    ];

    /// <summary>The onboarding job start role's whole action list (spaarke-data-onboarding-r1 task 047; names from
    /// https://learn.microsoft.com/azure/role-based-access-control/permissions/compute#microsoftapp, 2026-12-25).</summary>
    private static readonly string[] JobStartActions =
    [
        "Microsoft.App/jobs/start/action",
        "Microsoft.App/jobs/read",
        "Microsoft.App/jobs/executions/read",
    ];

    private const string JobStartRoleName = "guid(resourceGroup().id, 'spaarke-onboarding-job-start-role')";
    private const string JobStartScope = "[resourceId('Microsoft.App/jobs', parameters('jobName'))]";
    private const string JobDeployedCondition = "[variables('deployJob')]";

    /// <summary>Azure Service Bus Data Sender and AcrPull: the onboarding job module's only built-in grants.</summary>
    private static readonly string[] OnboardingJobBuiltInRoleIds =
    [
        "69a216fc-b8fb-44d8-bc22-1f3c2cd27a39",
        "7f951dda-4ed3-4680-a7ca-43fe172d538d",
    ];

    /// <summary>Built-in roles that manage or run every Container Apps job in their scope
    /// (https://learn.microsoft.com/azure/role-based-access-control/built-in-roles, 2026-12-25).</summary>
    private static readonly IReadOnlyDictionary<string, string> JobManagementRoles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["8e3af657-a8ff-443c-a75c-2fe8c4bcb635"] = "Owner",
        ["b24988ac-6180-42a0-ab88-20f7382dd24c"] = "Contributor",
        ["358470bc-b998-42bd-ab17-a7e34c199c0f"] = "Container Apps Contributor",
        ["4e3d2b60-56ae-4dc6-a233-09c8e5a82e68"] = "Container Apps Jobs Contributor",
        ["b9a307c4-5aa3-4b52-ba60-2b17c136cd7b"] = "Container Apps Jobs Operator",
        ["57cc5028-e6a7-4284-868d-0611c5923f8d"] = "Container Apps ManagedEnvironments Contributor",
    };

    /// <summary>Any ARM <c>list*()</c> call (listKeys, listSecrets, listCredentials, listAccountSas, …), a key-bearing
    /// connection string, or a SAS authorization rule. Scanned over the template with descriptions removed.</summary>
    private static readonly Regex KeyMaterial = new(
        @"\blist[A-Z]\w*\s*\(|AccountKey=|SharedAccessKey|/AuthorizationRules",
        RegexOptions.Compiled);

    [Fact(DisplayName = "D13/T244: local auth is disabled on AI Search, OpenAI, Document Intelligence, Service Bus, Cosmos and SignalR")]
    public void KeyedStampResources_HaveLocalAuthDisabled()
    {
        var template = CustomerTemplate();

        foreach (var (type, minimum) in LocalAuthTypes)
        {
            var count = Resources(template).Count(r => IsType(r.Resource, type));
            Assert.True(count >= minimum, $"customer.json deploys {count} '{type}' resource(s), expected at least {minimum} — the scan is no longer seeing the stamp.");
        }

        var violations = LocalAuthViolations(template);
        Assert.True(violations.Count == 0, "These stamp resources accept keys (owner D13 — set disableLocalAuth: true): " + string.Join("; ", violations));
    }

    [Fact(DisplayName = "D13/T244: the stamp Storage account is deployed with shared-key access disabled")]
    public void StampStorage_HasSharedKeyAccessDisabled()
    {
        var violations = SharedKeyViolations(CustomerTemplate(), out var storageDeployments);

        Assert.True(storageDeployments >= 1, "customer.json has no storage-account deployment — the scan is no longer seeing the stamp.");
        Assert.True(violations.Count == 0, "The stamp Storage account still accepts shared keys (owner D13): " + string.Join("; ", violations));
    }

    [Fact(DisplayName = "D13/T244: nothing in the stamp template lists, builds or emits a key or SAS")]
    public void StampTemplate_ContainsNoKeyMaterial()
    {
        var hits = KeyMaterialHits(WithoutDescriptions(CustomerTemplate()));

        Assert.True(hits.Count == 0, "customer.json still produces key material (owner D13 — remove the output / rule, use the identity): " + string.Join("; ", hits));
    }

    [Fact(DisplayName = "G16/T244: the L2 identity holds Search Service Contributor + Search Index Data Reader on the stamp search service")]
    public void L2Identity_HoldsBothSearchRoles_OnlyWhenPrincipalIsSupplied()
    {
        var grants = L2SearchRoleGrants(CustomerTemplate());

        Assert.Equal(
            new[] { SearchIndexDataReaderRoleId, SearchServiceContributorRoleId }.OrderBy(x => x, StringComparer.Ordinal),
            grants.Select(g => g.RoleId).OrderBy(x => x, StringComparer.Ordinal));
        Assert.All(grants, g => Assert.Equal("[not(empty(parameters('controlPlaneUamiPrincipalId')))]", g.Condition));
    }

    [Fact(DisplayName = "D13/T230b: H13's ARM keyless check reads every keyed type this test pins on the template")]
    public void RuntimeArmCheck_CoversEveryKeyedTemplateType()
    {
        // The template test proves the stamp is DEPLOYED keyless by intent; H13's ArmStampKeylessVerifier proves the
        // deployed stamp still IS. A type added here and not there would be checked in CI and never on a live stamp.
        var verifier = File.ReadAllText(Path.Combine(SourceScan.RepoRoot,
            "src", "server", "services", "Sprk.Provisioning.ControlPlane.Core", "Handlers", "E2EAcceptance", "ArmStampKeylessVerifier.cs"));
        var types = LocalAuthTypes.Keys.Concat(new[] { "Microsoft.Storage/storageAccounts", "Microsoft.Cache/redisEnterprise" });

        var missing = types.Where(t => !verifier.Contains($"[\"{t}\"]", StringComparison.Ordinal)).ToList();

        Assert.True(missing.Count == 0, "ArmStampKeylessVerifier.KeyedTypes does not read: " + string.Join(", ", missing));
    }

    // ---- negative controls: each rule flags the shape it exists to stop ----------------------------------------

    [Fact(DisplayName = "D13/T244: negative control — an account without disableLocalAuth, and one with it false, are flagged")]
    public void LocalAuth_NegativeControl()
    {
        var template = JsonNode.Parse("""
            { "resources": [
              { "type": "Microsoft.CognitiveServices/accounts", "name": "missing", "properties": { } },
              { "type": "Microsoft.CognitiveServices/accounts", "name": "off", "properties": { "disableLocalAuth": false } },
              { "type": "Microsoft.Search/searchServices", "name": "withAuthOptions", "properties": { "disableLocalAuth": true, "authOptions": { "apiKeyOnly": {} } } },
              { "type": "Microsoft.ServiceBus/namespaces", "name": "ok", "properties": { "disableLocalAuth": true } }
            ] }
            """)!;

        var violations = LocalAuthViolations(template);

        Assert.Equal(3, violations.Count);
        Assert.DoesNotContain(violations, v => v.Contains("'ok'", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "D13/T244: negative control — list*() calls, key-bearing connection strings and a SAS rule are flagged; descriptions are not")]
    public void KeyMaterial_NegativeControl()
    {
        var template = JsonNode.Parse("""
            { "metadata": { "description": "Never emit AccountKey= or a SharedAccessKey here." },
              "parameters": { "p": { "type": "string", "metadata": { "description": "listKeys( is banned" } } },
              "outputs": {
                "a": { "value": "[listKeys(resourceId('Microsoft.CognitiveServices/accounts', 'x'), '2024-10-01').key1]" },
                "b": { "value": "[listSecrets(resourceId('Microsoft.Web/sites/functions', 'x', 'y'), '2022-03-01').key]" },
                "c": { "value": "DefaultEndpointsProtocol=https;AccountName=x;AccountKey=abc" },
                "d": { "value": "Endpoint=sb://x/;SharedAccessKeyName=r;SharedAccessKey=abc" },
                "e": { "value": "[reference('x').endpoint]" } },
              "resources": [ { "type": "Microsoft.ServiceBus/namespaces/AuthorizationRules", "name": "r",
                               "properties": { "description": "AccountKey= mentioned in prose" } } ] }
            """)!;

        var hits = KeyMaterialHits(WithoutDescriptions(template));

        Assert.Equal(6, hits.Count); // a, b, c, d (twice: SharedAccessKeyName + SharedAccessKey), the rule type — not the descriptions, not e
    }

    [Fact(DisplayName = "D13/T244: positive control — an existing (referenced, not deployed) resource is not judged")]
    public void ExistingResource_IsNotJudged()
    {
        var template = JsonNode.Parse("""
            { "resources": [
              { "type": "Microsoft.Search/searchServices", "name": "referenced", "existing": true },
              { "type": "Microsoft.Search/searchServices", "name": "deployed", "properties": { "disableLocalAuth": true } }
            ] }
            """)!;

        Assert.Empty(LocalAuthViolations(template));
        Assert.Single(Resources(template));
    }

    [Fact(DisplayName = "D13/T244: negative control — a storage deployment passing disableSharedKeyAccess=false is flagged, true is not")]
    public void SharedKey_NegativeControl()
    {
        static string Deployment(string name, string passed) => $$"""
            { "type": "Microsoft.Resources/deployments", "name": "{{name}}", "properties": {
                "parameters": { "disableSharedKeyAccess": { "value": {{passed}} } },
                "template": { "resources": [ { "type": "Microsoft.Storage/storageAccounts",
                  "properties": { "allowSharedKeyAccess": "[not(parameters('disableSharedKeyAccess'))]" } } ] } } }
            """;
        var template = JsonNode.Parse($$"""{ "resources": [ {{Deployment("keyed", "false")}}, {{Deployment("keyless", "true")}} ] }""")!;

        var violations = SharedKeyViolations(template, out var storageDeployments);

        Assert.Equal(2, storageDeployments);
        Assert.Single(violations);
        Assert.Contains("keyed", violations[0], StringComparison.Ordinal);
    }

    [Fact(DisplayName = "G16/T244: negative control — a Search role for another principal is not counted, and an unconditional L2 grant is visible")]
    public void L2SearchRoles_NegativeControl()
    {
        var template = JsonNode.Parse($$"""
            { "variables": { "svc": "{{SearchServiceContributorRoleId}}" },
              "resources": [
                { "type": "Microsoft.Authorization/roleAssignments", "scope": "[resourceId('Microsoft.Search/searchServices', 'x')]",
                  "properties": { "principalId": "[parameters('bffUamiPrincipalId')]",
                    "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', variables('svc'))]" } },
                { "type": "Microsoft.Authorization/roleAssignments", "scope": "[resourceId('Microsoft.Search/searchServices', 'x')]",
                  "properties": { "principalId": "{{L2PrincipalExpression}}",
                    "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', variables('svc'))]" } }
              ] }
            """)!;

        var grants = L2SearchRoleGrants(template);

        var grant = Assert.Single(grants);
        Assert.Equal(SearchServiceContributorRoleId, grant.RoleId);
        Assert.Null(grant.Condition); // the real-template test requires the non-empty-principal condition
    }

    [Fact(DisplayName = "Q5 (ebilling-r1 091): every Storage Blob Data role in the stamp is assigned at container scope, never on the account")]
    public void StampBlobDataRoles_AreContainerScoped()
    {
        var violations = BlobDataRoleScopeViolations(CustomerTemplate(), out var containerGrants);

        Assert.True(containerGrants >= 1, "customer.json has no container-scoped Storage Blob Data grant — the scan is no longer seeing the stamp UAMI's grant.");
        Assert.True(violations.Count == 0, "Storage Blob Data roles must be granted per container (owner 2026-10-21, ebilling-r1 re-plan Q5): " + string.Join("; ", violations));
    }

    [Fact(DisplayName = "Q5 (ebilling-r1 091): the stamp UAMI is granted the session-file store's default container")]
    public void StampUami_IsGrantedSessionFileContainer()
    {
        var granted = CustomerTemplate()["variables"]?["bffBlobContainerNames"] as JsonArray;

        Assert.NotNull(granted);
        Assert.Contains(
            Sprk.Bff.Api.Services.Ai.Sessions.SessionFileBlobStore.DefaultContainerName,
            granted!.Select(n => n?.GetValue<string>()));
    }

    [Fact(DisplayName = "Q5 (ebilling-r1 091): negative control — an account-scope and an unscoped blob grant are flagged; a container grant and a non-storage role are not")]
    public void StampBlobDataRoles_NegativeControl()
    {
        var template = JsonNode.Parse($$"""
            { "variables": { "blob": "{{StorageBlobDataContributorRoleId}}", "kv": "4633458b-17de-408a-b874-0445c86b69e6" },
              "resources": [
                { "type": "Microsoft.Authorization/roleAssignments", "name": "account",
                  "scope": "[resourceId('Microsoft.Storage/storageAccounts', 'sa')]",
                  "properties": { "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', variables('blob'))]" } },
                { "type": "Microsoft.Authorization/roleAssignments", "name": "unscoped",
                  "properties": { "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '{{StorageBlobDataContributorRoleId}}')]" } },
                { "type": "Microsoft.Authorization/roleAssignments", "name": "container",
                  "scope": "[resourceId('Microsoft.Storage/storageAccounts/blobServices/containers', 'sa', 'default', 'c')]",
                  "properties": { "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', variables('blob'))]" } },
                { "type": "Microsoft.Authorization/roleAssignments", "name": "keyvault",
                  "scope": "[resourceId('Microsoft.KeyVault/vaults', 'kv')]",
                  "properties": { "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', variables('kv'))]" } }
              ] }
            """)!;

        var violations = BlobDataRoleScopeViolations(template, out var containerGrants);

        Assert.Equal(1, containerGrants);
        Assert.Equal(2, violations.Count);
        Assert.Contains(violations, v => v.Contains("'account'", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("'unscoped'", StringComparison.Ordinal));
    }

    // ---- Onboarding staging container (spaarke-data-onboarding-r1 task 018 follow-up; unified-access-control-r2 accepted 2026-12-08) --

    [Fact(DisplayName = "onboarding-staging: the BFF read grant is built-in Storage Blob Data Reader, container scope, for the stamp UAMI only; the job keeps its one Contributor grant")]
    public void OnboardingStaging_BffGrant_IsReaderAtContainerScope()
    {
        var violations = OnboardingStagingGrantViolations(CustomerTemplate(), out var deployments);

        Assert.True(deployments == 1, $"customer.json has {deployments} onboarding-staging deployments (expected exactly 1) — the scan is no longer seeing the module.");
        Assert.True(violations.Count == 0, "onboarding-staging grants differ from the accepted shape (uac-r2 2026-12-08, condition a): " + string.Join("; ", violations));
    }

    [Fact(DisplayName = "onboarding-staging: negative control — account-scope Reader, an unconditional Reader, a Contributor for the BFF, a stray third grant and the job identity as BFF principal are flagged; the accepted shape is not")]
    public void OnboardingStaging_BffGrant_NegativeControl()
    {
        const string container = "[resourceId('Microsoft.Storage/storageAccounts/blobServices/containers', 'sa', 'default', 'c')]";
        const string account = "[resourceId('Microsoft.Storage/storageAccounts', 'sa')]";
        const string condition = "\"condition\": \"[not(empty(parameters('bffPrincipalId')))]\",";
        const string stamp = "[reference(extensionResourceId('x', 'Microsoft.Resources/deployments', format('uami-{0}', variables('baseName'))), '2025-04-01').outputs.principalId.value]";
        const string job = "[reference(extensionResourceId('x', 'Microsoft.Resources/deployments', format('uami-onboarding-job-{0}', variables('baseName'))), '2025-04-01').outputs.principalId.value]";
        const string stray = ", { \"type\": \"Microsoft.Authorization/roleAssignments\", \"name\": \"third\", \"scope\": \"" + container + "\", \"properties\": { \"principalId\": \"[parameters('other')]\", \"roleDefinitionId\": \"[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', variables('storageBlobDataReaderRoleId'))]\" } }";

        static JsonNode Deployment(string passed, string readerScope, string readerCondition, string bffRoleVariable, string extra) => JsonNode.Parse($$"""
            { "resources": [ { "type": "Microsoft.Resources/deployments", "name": "onboarding-staging",
              "properties": {
                "parameters": { "bffPrincipalId": { "value": "{{passed}}" } },
                "template": {
                  "parameters": { "containerName": { "type": "string", "defaultValue": "onboarding-staging" } },
                  "variables": { "storageBlobDataContributorRoleId": "{{StorageBlobDataContributorRoleId}}", "storageBlobDataReaderRoleId": "{{StorageBlobDataReaderRoleId}}" },
                  "resources": [
                    { "type": "Microsoft.Authorization/roleAssignments", "name": "job",
                      "scope": "[resourceId('Microsoft.Storage/storageAccounts/blobServices/containers', 'sa', 'default', 'c')]",
                      "properties": { "principalId": "[parameters('jobPrincipalId')]", "principalType": "ServicePrincipal",
                        "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', variables('storageBlobDataContributorRoleId'))]" } },
                    { "type": "Microsoft.Authorization/roleAssignments", "name": "bff", {{readerCondition}}
                      "scope": "{{readerScope}}",
                      "properties": { "principalId": "[parameters('bffPrincipalId')]", "principalType": "ServicePrincipal",
                        "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', variables('{{bffRoleVariable}}'))]" } }{{extra}}
                  ] } } } ] }
            """)!;

        Assert.Empty(OnboardingStagingGrantViolations(Deployment(stamp, container, condition, "storageBlobDataReaderRoleId", string.Empty), out var accepted));
        Assert.Equal(1, accepted);
        Assert.Contains(OnboardingStagingGrantViolations(Deployment(stamp, account, condition, "storageBlobDataReaderRoleId", string.Empty), out _), v => v.Contains("scope", StringComparison.Ordinal));
        Assert.Contains(OnboardingStagingGrantViolations(Deployment(stamp, container, string.Empty, "storageBlobDataReaderRoleId", string.Empty), out _), v => v.Contains("no condition", StringComparison.Ordinal));
        Assert.Contains(OnboardingStagingGrantViolations(Deployment(stamp, container, condition, "storageBlobDataContributorRoleId", string.Empty), out _), v => v.Contains("Contributor assignment", StringComparison.Ordinal));
        Assert.Contains(OnboardingStagingGrantViolations(Deployment(stamp, container, condition, "storageBlobDataReaderRoleId", stray), out _), v => v.Contains("3 role assignments", StringComparison.Ordinal));
        Assert.Contains(OnboardingStagingGrantViolations(Deployment(job, container, condition, "storageBlobDataReaderRoleId", string.Empty), out _), v => v.Contains("stamp UAMI", StringComparison.Ordinal));
    }

    // ---- Onboarding job start role (spaarke-data-onboarding-r1 task 047; unified-access-control-r2 conditions 2026-12-08) --

    [Fact(DisplayName = "onboarding-job-start: one custom role with exactly three actions, assigned once, to the stamp UAMI, at the one onboarding job")]
    public void OnboardingJobStart_IsThreeActionsForTheBffOnTheOneJob()
    {
        var violations = OnboardingJobStartViolations(CustomerTemplate(), out var deployments);

        Assert.True(deployments == 1, $"customer.json has {deployments} onboarding-job deployments (expected exactly 1) — the scan is no longer seeing the module.");
        Assert.True(violations.Count == 0, "The onboarding job start role differs from the accepted shape (uac-r2 2026-12-08): " + string.Join("; ", violations));
    }

    [Theory(DisplayName = "onboarding-job-start: must-fire — each widening of the role, its scope, its principal or its switch in the real template is flagged for that reason")]
    [InlineData("wildcard-action", "wildcard 'Microsoft.App/jobs/*/action'")]
    [InlineData("star", "wildcard '*'")]
    [InlineData("stop-action", "actions has unexpected 'Microsoft.App/jobs/stop/action'")]
    [InlineData("write-action", "actions has unexpected 'Microsoft.App/jobs/write'")]
    [InlineData("missing-action", "actions lacks 'Microsoft.App/jobs/read'")]
    [InlineData("data-action", "dataActions has unexpected")]
    [InlineData("not-action", "notActions is not empty")]
    [InlineData("subscription-assignable", "assignableScopes is [[subscription().id]]")]
    [InlineData("role-name", "0 job start role definitions")]
    [InlineData("second-role", "another custom role holds Microsoft.App actions")]
    [InlineData("resource-group-scope", "has scope '[resourceGroup().id]'")]
    [InlineData("deployment-scope", "has scope '(deployment scope)'")]
    [InlineData("environment-scope", "has scope '[resourceId('Microsoft.App/managedEnvironments', parameters('environmentName'))]'")]
    [InlineData("other-job-scope", "has scope '[resourceId('Microsoft.App/jobs', 'other')]'")]
    [InlineData("job-identity-principal", "is for '[parameters('identityPrincipalId')]'")]
    [InlineData("user-principal-type", "principalType 'User'")]
    [InlineData("second-principal", "2 assignments of the job start role")]
    [InlineData("second-principal-in-another-module", "2 assignments of the job start role")]
    [InlineData("no-assignment", "0 assignments of the job start role")]
    [InlineData("bff-principal-is-the-job", "bffPrincipalId is passed from")]
    [InlineData("jobs-contributor-on-the-job", "grants built-in Container Apps Jobs Contributor")]
    [InlineData("jobs-operator-on-the-job", "grants built-in Container Apps Jobs Operator")]
    [InlineData("contributor-on-the-group-in-another-module", "grants built-in Contributor at")]
    [InlineData("unlisted-role-on-the-job", "has an unexpected role")]
    [InlineData("unconditional-role", "job start role definition has condition 'none'")]
    [InlineData("unconditional-assignment", "job start assignment has condition 'none'")]
    [InlineData("module-not-switched", "onboarding-job deployment has condition 'none'")]
    [InlineData("switch-on-by-default", "deployOnboardingJob does not default to false")]
    public void OnboardingJobStart_Deviation_IsFlagged(string deviation, string reason)
    {
        var template = CustomerTemplate();
        var deployment = OnboardingJobDeployments(template).Single();
        var module = deployment["properties"]!["template"]!["resources"]!.AsArray();
        var role = module.OfType<JsonObject>().Single(r => IsType(r, "Microsoft.Authorization/roleDefinitions"));
        var assignment = module.OfType<JsonObject>().Single(r => r["scope"]?.GetValue<string>() == JobStartScope);
        var permissions = role["properties"]!["permissions"]![0]!;
        var otherModule = Resources(template).Select(r => r.Resource)
            .First(r => IsType(r, "Microsoft.Resources/deployments") && r != deployment)["properties"]!["template"]!["resources"]!.AsArray();

        static string BuiltIn(string id) => $"[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '{id}')]";
        JsonObject Copy(string property, string value)
        {
            var copy = assignment.DeepClone().AsObject();
            copy["properties"]![property] = value;
            return copy;
        }

        switch (deviation)
        {
            case "wildcard-action": permissions["actions"]!.AsArray()[0] = "Microsoft.App/jobs/*/action"; break;
            case "star": permissions["actions"] = new JsonArray("*"); break;
            case "stop-action": permissions["actions"]!.AsArray().Add("Microsoft.App/jobs/stop/action"); break;
            case "write-action": permissions["actions"]!.AsArray().Add("Microsoft.App/jobs/write"); break;
            case "missing-action": permissions["actions"]!.AsArray().RemoveAt(1); break;
            case "data-action": permissions["dataActions"]!.AsArray().Add("Microsoft.App/jobs/anything/action"); break;
            case "not-action": permissions["notActions"]!.AsArray().Add("Microsoft.App/jobs/stop/action"); break;
            case "subscription-assignable": role["properties"]!["assignableScopes"] = new JsonArray("[subscription().id]"); break;
            case "role-name": role["name"] = "[guid(subscription().id, 'other')]"; break;
            case "second-role":
                var secondRole = role.DeepClone();
                secondRole["name"] = "[guid(resourceGroup().id, 'other')]";
                otherModule.Add(secondRole);
                break;
            case "resource-group-scope": assignment["scope"] = "[resourceGroup().id]"; break;
            case "deployment-scope": assignment.Remove("scope"); break;
            case "environment-scope": assignment["scope"] = "[resourceId('Microsoft.App/managedEnvironments', parameters('environmentName'))]"; break;
            case "other-job-scope": assignment["scope"] = "[resourceId('Microsoft.App/jobs', 'other')]"; break;
            case "job-identity-principal": assignment["properties"]!["principalId"] = "[parameters('identityPrincipalId')]"; break;
            case "user-principal-type": assignment["properties"]!["principalType"] = "User"; break;
            case "second-principal": module.Add(Copy("principalId", "[parameters('identityPrincipalId')]")); break;
            case "second-principal-in-another-module": otherModule.Add(Copy("principalId", "[parameters('other')]")); break;
            case "no-assignment": module.Remove(assignment); break;
            case "bff-principal-is-the-job":
                deployment["properties"]!["parameters"]!["bffPrincipalId"] = deployment["properties"]!["parameters"]!["identityPrincipalId"]!.DeepClone();
                break;
            case "jobs-contributor-on-the-job": module.Add(Copy("roleDefinitionId", BuiltIn("4e3d2b60-56ae-4dc6-a233-09c8e5a82e68"))); break;
            case "jobs-operator-on-the-job": module.Add(Copy("roleDefinitionId", BuiltIn("b9a307c4-5aa3-4b52-ba60-2b17c136cd7b"))); break;
            case "contributor-on-the-group-in-another-module":
                var contributor = Copy("roleDefinitionId", BuiltIn("b24988ac-6180-42a0-ab88-20f7382dd24c"));
                contributor.Remove("scope");
                otherModule.Add(contributor);
                break;
            case "unlisted-role-on-the-job": module.Add(Copy("roleDefinitionId", "[parameters('roleId')]")); break;
            case "unconditional-role": role.Remove("condition"); break;
            case "unconditional-assignment": assignment.Remove("condition"); break;
            case "module-not-switched": deployment.Remove("condition"); break;
            case "switch-on-by-default": template["parameters"]!["deployOnboardingJob"]!["defaultValue"] = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(deviation));
        }

        Assert.Contains(OnboardingJobStartViolations(template, out _), v => v.Contains(reason, StringComparison.Ordinal));
    }

    // ---- eBilling file store (ebilling-r1 091, option A; unified-access-control-r2 conditions 1 and 4) -----------

    [Fact(DisplayName = "091/uac-r2 c1: the file-store custom role is exactly Storage Blob Data Contributor plus blobs/tags/read")]
    public void FileStoreRole_IsExactlyContributorPlusTagRead()
    {
        var definitions = Resources(FileStoreTemplate()).Select(r => r.Resource)
            .Where(r => IsType(r, "Microsoft.Authorization/roleDefinitions")).ToList();

        var definition = Assert.Single(definitions);
        var violations = FileStoreRoleViolations(definition);
        Assert.True(violations.Count == 0, "ebilling-file-store role differs from Storage Blob Data Contributor + tags/read (uac-r2 condition 1): " + string.Join("; ", violations));
    }

    [Fact(DisplayName = "091/uac-r2 c4: the file-store role is assigned per container only, never on the account or resource group")]
    public void FileStoreRole_IsAssignedPerContainerOnly()
    {
        var violations = BlobDataRoleScopeViolations(FileStoreTemplate(), out var containerGrants);

        Assert.True(containerGrants >= 1, "ebilling-file-store.json has no container-scoped grant of its role — the scan is no longer seeing the module's assignments.");
        Assert.True(violations.Count == 0, "The file-store role must be assigned per container (uac-r2 condition 4): " + string.Join("; ", violations));
    }

    [Fact(DisplayName = "091/uac-r2 c1: must-not-fire — the exact set, in any order, is accepted")]
    public void FileStoreRole_ExactSet_IsAccepted()
    {
        var definition = RoleDefinition(
            ContributorActions.Reverse(),
            ContributorDataActions.Append(BlobTagsReadDataAction).Reverse());

        Assert.Empty(FileStoreRoleViolations(definition));
    }

    [Theory(DisplayName = "091/uac-r2 c1: must-fire — any widening, narrowing or wildcard of the file-store role is flagged")]
    [InlineData("tags-write")]
    [InlineData("tags-wildcard")]
    [InlineData("blobs-wildcard")]
    [InlineData("action-wildcard")]
    [InlineData("star")]
    [InlineData("missing-tags-read")]
    [InlineData("missing-action")]
    [InlineData("extra-action")]
    [InlineData("not-data-actions")]
    [InlineData("not-actions")]
    [InlineData("second-permission-block")]
    [InlineData("condition")]
    [InlineData("subscription-assignable")]
    [InlineData("account-assignable")]
    public void FileStoreRole_Deviation_IsFlagged(string deviation)
    {
        var dataActions = ContributorDataActions.Append(BlobTagsReadDataAction);
        var definition = deviation switch
        {
            "tags-write" => RoleDefinition(ContributorActions, dataActions.Append("Microsoft.Storage/storageAccounts/blobServices/containers/blobs/tags/write")),
            "tags-wildcard" => RoleDefinition(ContributorActions, ContributorDataActions.Append("Microsoft.Storage/storageAccounts/blobServices/containers/blobs/tags/*")),
            "blobs-wildcard" => RoleDefinition(ContributorActions, ["Microsoft.Storage/storageAccounts/blobServices/containers/blobs/*"]),
            "action-wildcard" => RoleDefinition(ContributorActions.Append("Microsoft.Storage/storageAccounts/blobServices/*"), dataActions),
            "star" => RoleDefinition(ContributorActions, dataActions.Append("*")),
            "missing-tags-read" => RoleDefinition(ContributorActions, ContributorDataActions),
            "missing-action" => RoleDefinition(ContributorActions.Skip(1), dataActions),
            "extra-action" => RoleDefinition(ContributorActions.Append("Microsoft.Storage/storageAccounts/listKeys/action"), dataActions),
            "not-data-actions" => RoleDefinition(ContributorActions, dataActions, notDataActions: [BlobTagsReadDataAction]),
            "not-actions" => RoleDefinition(ContributorActions, dataActions, notActions: ["Microsoft.Storage/storageAccounts/blobServices/containers/delete"]),
            "second-permission-block" => RoleDefinition(ContributorActions, dataActions, extraBlock: true),
            "condition" => RoleDefinition(ContributorActions, dataActions, condition: "@Resource[x] StringEquals 'y'"),
            "subscription-assignable" => RoleDefinition(ContributorActions, dataActions, assignableScope: "[subscription().id]"),
            "account-assignable" => RoleDefinition(ContributorActions, dataActions, assignableScope: "[resourceId('Microsoft.Storage/storageAccounts', 'sa')]"),
            _ => throw new ArgumentOutOfRangeException(nameof(deviation)),
        };

        Assert.NotEmpty(FileStoreRoleViolations(definition));
    }

    [Fact(DisplayName = "091/uac-r2 c4: negative control — account-, resource-group- and deployment-scope grants of a custom blob role are flagged; a container grant and a non-blob custom role are not")]
    public void CustomBlobRoleScope_NegativeControl()
    {
        var template = JsonNode.Parse("""
            { "resources": [
                { "type": "Microsoft.Authorization/roleDefinitions", "name": "[guid(resourceGroup().id, 'file-store')]",
                  "properties": { "permissions": [ { "actions": [], "dataActions": [ "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/tags/read" ] } ] } },
                { "type": "Microsoft.Authorization/roleDefinitions", "name": "[guid(resourceGroup().id, 'other')]",
                  "properties": { "permissions": [ { "actions": [ "Microsoft.Web/sites/read" ], "dataActions": [] } ] } },
                { "type": "Microsoft.Authorization/roleAssignments", "name": "account",
                  "scope": "[resourceId('Microsoft.Storage/storageAccounts', 'sa')]",
                  "properties": { "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', guid(resourceGroup().id, 'file-store'))]" } },
                { "type": "Microsoft.Authorization/roleAssignments", "name": "resourceGroup",
                  "scope": "[resourceGroup().id]",
                  "properties": { "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', guid(resourceGroup().id, 'file-store'))]" } },
                { "type": "Microsoft.Authorization/roleAssignments", "name": "deployment",
                  "properties": { "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', guid(resourceGroup().id, 'file-store'))]" } },
                { "type": "Microsoft.Authorization/roleAssignments", "name": "container",
                  "scope": "[resourceId('Microsoft.Storage/storageAccounts/blobServices/containers', 'sa', 'default', 'c')]",
                  "properties": { "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', guid(resourceGroup().id, 'file-store'))]" } },
                { "type": "Microsoft.Authorization/roleAssignments", "name": "web",
                  "scope": "[resourceGroup().id]",
                  "properties": { "roleDefinitionId": "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', guid(resourceGroup().id, 'other'))]" } }
              ] }
            """)!;

        var violations = BlobDataRoleScopeViolations(template, out var containerGrants);

        Assert.Equal(1, containerGrants);
        Assert.Equal(3, violations.Count);
        Assert.Contains(violations, v => v.Contains("'account'", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("'resourceGroup'", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("'deployment'", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "091: the file-store module emits no key material")]
    public void FileStoreTemplate_ContainsNoKeyMaterial()
    {
        var hits = KeyMaterialHits(WithoutDescriptions(FileStoreTemplate()));

        Assert.True(hits.Count == 0, "ebilling-file-store.json produces key material: " + string.Join("; ", hits));
    }

    // ---- eBilling file store: blob soft delete (ebilling-r1 DEF-038, owner decision 2026-10-22) -----------------

    [Fact(DisplayName = "DEF-038: the file-store blob service enables blob soft delete with days = the parameter (default 30, range 1..365)")]
    public void FileStoreBlobService_EnablesSoftDeleteWithParameterDays()
    {
        var template = FileStoreTemplate();
        var blobService = Assert.Single(
            Resources(template).Select(r => r.Resource).Where(r => IsType(r, "Microsoft.Storage/storageAccounts/blobServices")));

        var violations = BlobServiceViolations(blobService);
        Assert.True(violations.Count == 0, "ebilling-file-store blob service (DEF-038): " + string.Join("; ", violations));

        var parameter = template["parameters"]?["blobSoftDeleteRetentionDays"];
        Assert.NotNull(parameter);
        Assert.Equal(30, parameter!["defaultValue"]?.GetValue<int>());
        Assert.Equal(1, parameter["minValue"]?.GetValue<int>());
        Assert.Equal(365, parameter["maxValue"]?.GetValue<int>());
    }

    [Fact(DisplayName = "DEF-038: the file-store containers deploy after the blob service (soft delete is on before the first blob)")]
    public void FileStoreContainers_DependOnBlobService()
    {
        var containers = Resources(FileStoreTemplate()).Select(r => r.Resource)
            .Where(r => IsType(r, "Microsoft.Storage/storageAccounts/blobServices/containers")).ToList();

        var container = Assert.Single(containers);
        var dependsOn = container["dependsOn"] as JsonArray ?? new JsonArray();
        Assert.Contains(dependsOn, d => d?.GetValue<string>().Contains("'Microsoft.Storage/storageAccounts/blobServices'", StringComparison.Ordinal) == true);
    }

    [Fact(DisplayName = "DEF-038: must-not-fire — the exact soft-delete-only blob service is accepted")]
    public void FileStoreBlobService_ExactShape_IsAccepted()
    {
        Assert.Empty(BlobServiceViolations(BlobService()));
    }

    [Theory(DisplayName = "DEF-038: must-fire — a disabled, literal-days, or wider blob service is flagged")]
    [InlineData("disabled")]
    [InlineData("literal-days")]
    [InlineData("missing-policy")]
    [InlineData("versioning")]
    [InlineData("change-feed")]
    [InlineData("container-soft-delete")]
    [InlineData("cors")]
    [InlineData("restore-policy")]
    [InlineData("permanent-delete")]
    public void FileStoreBlobService_Deviation_IsFlagged(string deviation)
    {
        var blobService = BlobService();
        var properties = blobService["properties"]!.AsObject();
        var policy = properties["deleteRetentionPolicy"]!.AsObject();
        switch (deviation)
        {
            case "disabled": policy["enabled"] = false; break;
            case "literal-days": policy["days"] = 30; break;
            case "missing-policy": properties.Remove("deleteRetentionPolicy"); break;
            case "versioning": properties["isVersioningEnabled"] = true; break;
            case "change-feed": properties["changeFeed"] = new JsonObject { ["enabled"] = true }; break;
            case "container-soft-delete": properties["containerDeleteRetentionPolicy"] = new JsonObject { ["enabled"] = true, ["days"] = 7 }; break;
            case "cors": properties["cors"] = new JsonObject(); break;
            case "restore-policy": properties["restorePolicy"] = new JsonObject { ["enabled"] = true, ["days"] = 7 }; break;
            case "permanent-delete": policy["allowPermanentDelete"] = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(deviation));
        }

        Assert.NotEmpty(BlobServiceViolations(blobService));
    }

    // ---- rules ------------------------------------------------------------------------------------------------

    private static List<string> LocalAuthViolations(JsonNode template)
    {
        var violations = new List<string>();
        foreach (var (resource, _) in Resources(template))
        {
            var type = LocalAuthTypes.Keys.FirstOrDefault(t => IsType(resource, t));
            if (type is null)
            {
                continue;
            }

            var properties = resource["properties"] as JsonObject;
            if (properties?["disableLocalAuth"]?.GetValueKind() != System.Text.Json.JsonValueKind.True)
            {
                violations.Add($"{type} '{Name(resource)}' — disableLocalAuth is not true");
            }

            if (IsType(resource, "Microsoft.Search/searchServices") && properties?["authOptions"] is not null)
            {
                violations.Add($"{type} '{Name(resource)}' — authOptions must be absent when local auth is disabled");
            }
        }

        return violations;
    }

    private static List<string> SharedKeyViolations(JsonNode template, out int storageDeployments)
    {
        var violations = new List<string>();
        storageDeployments = 0;
        foreach (var (deployment, _) in Resources(template).Where(r => IsType(r.Resource, "Microsoft.Resources/deployments")))
        {
            var inner = deployment["properties"]?["template"];
            var storage = inner is null ? null : Resources(inner).Select(r => r.Resource).FirstOrDefault(r => IsType(r, "Microsoft.Storage/storageAccounts"));
            if (storage is null)
            {
                continue;
            }

            storageDeployments++;
            var allow = storage["properties"]?["allowSharedKeyAccess"];
            var passed = deployment["properties"]?["parameters"]?["disableSharedKeyAccess"]?["value"];
            var literalFalse = allow?.GetValueKind() == System.Text.Json.JsonValueKind.False;
            var drivenByParameter = allow?.GetValueKind() == System.Text.Json.JsonValueKind.String
                && allow.GetValue<string>() == "[not(parameters('disableSharedKeyAccess'))]"
                && passed?.GetValueKind() == System.Text.Json.JsonValueKind.True;
            if (!literalFalse && !drivenByParameter)
            {
                violations.Add($"storage account in deployment '{Name(deployment)}' — allowSharedKeyAccess={allow?.ToString() ?? "unset"}, disableSharedKeyAccess passed={passed?.ToString() ?? "unset"}");
            }
        }

        return violations;
    }

    /// <summary>The template as text with every <c>description</c> property removed, so prose about keys is not flagged.</summary>
    private static string WithoutDescriptions(JsonNode template)
    {
        var copy = template.DeepClone();
        Strip(copy);
        return copy.ToJsonString();

        static void Strip(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    obj.Remove("description");
                    foreach (var child in obj.Select(p => p.Value).ToList())
                    {
                        Strip(child);
                    }

                    break;
                case JsonArray array:
                    foreach (var child in array)
                    {
                        Strip(child);
                    }

                    break;
            }
        }
    }

    private static List<string> KeyMaterialHits(string templateText) =>
        KeyMaterial.Matches(templateText)
            .Select(m => templateText.Substring(Math.Max(0, m.Index - 40), Math.Min(100, templateText.Length - Math.Max(0, m.Index - 40))).Trim())
            .ToList();

    private static List<(string RoleId, string? Condition)> L2SearchRoleGrants(JsonNode template)
    {
        var grants = new List<(string, string?)>();
        foreach (var (resource, variables) in Resources(template))
        {
            if (!IsType(resource, "Microsoft.Authorization/roleAssignments")
                || resource["properties"]?["principalId"]?.GetValue<string>() != L2PrincipalExpression
                || resource["scope"]?.GetValue<string>()?.Contains("Microsoft.Search/searchServices", StringComparison.Ordinal) != true)
            {
                continue;
            }

            var roleExpression = resource["properties"]?["roleDefinitionId"]?.GetValue<string>() ?? string.Empty;
            var variable = Regex.Match(roleExpression, @"variables\('([^']+)'\)").Groups[1].Value;
            var roleId = variables?[variable]?.GetValue<string>() ?? roleExpression;
            grants.Add((roleId, resource["condition"]?.GetValue<string>()));
        }

        return grants;
    }

    /// <summary>Role assignments of Storage Blob Data Contributor / Owner / Reader, or of a custom role defined in the same
    /// template with any blob data action (the eBilling file-store role), whose scope is not a single blob container
    /// (account, resource group or no scope at all).</summary>
    private static List<string> BlobDataRoleScopeViolations(JsonNode template, out int containerGrants)
    {
        var violations = new List<string>();
        containerGrants = 0;

        // A custom role is referenced by its name expression (a guid(...) call, or a literal), so match on that text.
        var customBlobRoleNames = Resources(template).Select(r => r.Resource)
            .Where(r => IsType(r, "Microsoft.Authorization/roleDefinitions")
                && (r["properties"]?["permissions"] as JsonArray ?? new JsonArray())
                    .SelectMany(p => p?["dataActions"] as JsonArray ?? new JsonArray())
                    .Any(a => a?.GetValue<string>().StartsWith(BlobDataActionPrefix, StringComparison.OrdinalIgnoreCase) == true))
            .Select(r => r["name"]?.GetValue<string>().Trim().TrimStart('[').TrimEnd(']') ?? string.Empty)
            .Where(n => n.Length > 0)
            .ToList();

        foreach (var (resource, variables) in Resources(template).Where(r => IsType(r.Resource, "Microsoft.Authorization/roleAssignments")))
        {
            var roleExpression = resource["properties"]?["roleDefinitionId"]?.GetValue<string>() ?? string.Empty;
            var variable = Regex.Match(roleExpression, @"variables\('([^']+)'\)").Groups[1].Value;
            var roleText = variable.Length > 0 ? variables?[variable]?.GetValue<string>() ?? roleExpression : roleExpression;
            if (!BlobDataRoleIds.Any(id => roleText.Contains(id, StringComparison.OrdinalIgnoreCase))
                && !customBlobRoleNames.Any(n => roleText.Contains(n, StringComparison.Ordinal)))
            {
                continue;
            }

            var scope = resource["scope"]?.GetValue<string>() ?? string.Empty;
            if (scope.Contains("Microsoft.Storage/storageAccounts/blobServices/containers", StringComparison.Ordinal))
            {
                containerGrants++;
            }
            else
            {
                violations.Add($"role assignment '{Name(resource)}' grants a Storage Blob Data role at scope '{(scope.Length == 0 ? "(deployment scope)" : scope)}'");
            }
        }

        return violations;
    }

    /// <summary>Shape of the <c>onboarding-staging</c> module's role assignments (the deployment whose <c>containerName</c>
    /// default is <c>onboarding-staging</c>): exactly two, both at container scope. One is the job's built-in Storage Blob
    /// Data Contributor grant (unconditional, <c>jobPrincipalId</c>). The other is the BFF's built-in Storage Blob Data
    /// Reader grant for <c>bffPrincipalId</c>, emitted only when that parameter is non-empty. The outer deployment must pass
    /// <c>bffPrincipalId</c> from the stamp UAMI deployment (<c>uami-{baseName}</c>), never from the job identity.</summary>
    private static List<string> OnboardingStagingGrantViolations(JsonNode template, out int deployments)
    {
        var violations = new List<string>();
        deployments = 0;
        foreach (var (deployment, _) in Resources(template).Where(r => IsType(r.Resource, "Microsoft.Resources/deployments")))
        {
            var inner = deployment["properties"]?["template"];
            if (inner?["parameters"]?["containerName"]?["defaultValue"]?.GetValue<string>() != "onboarding-staging")
            {
                continue;
            }

            deployments++;
            var variables = inner["variables"] as JsonObject;
            var assignments = Resources(inner).Select(r => r.Resource)
                .Where(r => IsType(r, "Microsoft.Authorization/roleAssignments")).ToList();
            if (assignments.Count != 2)
            {
                violations.Add($"{assignments.Count} role assignments (expected exactly 2: job Contributor, BFF Reader)");
            }

            var contributors = 0;
            var readers = 0;
            foreach (var assignment in assignments)
            {
                var roleExpression = assignment["properties"]?["roleDefinitionId"]?.GetValue<string>() ?? string.Empty;
                var variable = Regex.Match(roleExpression, @"variables\('([^']+)'\)").Groups[1].Value;
                var role = variable.Length > 0 ? variables?[variable]?.GetValue<string>() ?? roleExpression : roleExpression;
                var scope = assignment["scope"]?.GetValue<string>() ?? string.Empty;
                var principal = assignment["properties"]?["principalId"]?.GetValue<string>() ?? string.Empty;
                var condition = assignment["condition"]?.GetValue<string>();
                if (!scope.Contains("Microsoft.Storage/storageAccounts/blobServices/containers", StringComparison.Ordinal))
                {
                    violations.Add($"assignment '{Name(assignment)}' has scope '{(scope.Length == 0 ? "(deployment scope)" : scope)}' (expected the container)");
                }

                if (role.Contains(StorageBlobDataReaderRoleId, StringComparison.OrdinalIgnoreCase))
                {
                    readers++;
                    if (principal != "[parameters('bffPrincipalId')]")
                    {
                        violations.Add($"Reader assignment '{Name(assignment)}' is for '{principal}' (expected the bffPrincipalId parameter)");
                    }

                    if (condition is null || !condition.Contains("empty(parameters('bffPrincipalId'))", StringComparison.Ordinal))
                    {
                        violations.Add($"Reader assignment '{Name(assignment)}' has no condition on a non-empty bffPrincipalId (an empty principal must emit no grant)");
                    }
                }
                else if (role.Contains(StorageBlobDataContributorRoleId, StringComparison.OrdinalIgnoreCase))
                {
                    contributors++;
                    if (principal != "[parameters('jobPrincipalId')]" || condition is not null)
                    {
                        violations.Add($"Contributor assignment '{Name(assignment)}' must be the unconditional jobPrincipalId grant (principal '{principal}', condition '{condition ?? "none"}')");
                    }
                }
                else
                {
                    violations.Add($"assignment '{Name(assignment)}' has an unexpected role '{role}'");
                }
            }

            if (assignments.Count == 2 && (contributors != 1 || readers != 1))
            {
                violations.Add($"{contributors} Contributor and {readers} Reader assignments (expected 1 and 1)");
            }

            var passed = deployment["properties"]?["parameters"]?["bffPrincipalId"]?["value"]?.GetValue<string>() ?? string.Empty;
            if (!passed.Contains("format('uami-{0}'", StringComparison.Ordinal))
            {
                violations.Add($"bffPrincipalId is passed from '{(passed.Length == 0 ? "(nothing)" : passed)}' (expected the stamp UAMI deployment)");
            }
        }

        return violations;
    }

    /// <summary>The deployments of <c>modules/onboarding-job.bicep</c>, known by the default of <c>signalQueueName</c>.</summary>
    private static List<JsonObject> OnboardingJobDeployments(JsonNode template) =>
        Resources(template).Select(r => r.Resource)
            .Where(r => IsType(r, "Microsoft.Resources/deployments")
                && r["properties"]?["template"]?["parameters"]?["signalQueueName"]?["defaultValue"]?.GetValue<string>() == "onboarding-batch-signals")
            .ToList();

    /// <summary>Every way the template differs from the job start access uac-r2 accepted (task 047). One custom role holds
    /// exactly <see cref="JobStartActions"/>, and no other custom role holds a <c>Microsoft.App</c> action. It is assigned
    /// once in the whole template, at the onboarding job, to <c>bffPrincipalId</c>, which the stamp passes from its own UAMI.
    /// The module makes no other grant than its signal-queue and registry ones, and nothing in the template grants one of
    /// <see cref="JobManagementRoles"/> on a Container Apps resource or the resource group. Role and assignment
    /// deploy only with the job, and the module only with <c>deployOnboardingJob</c>, which defaults to false.</summary>
    private static List<string> OnboardingJobStartViolations(JsonNode template, out int deployments)
    {
        var violations = new List<string>();
        var modules = OnboardingJobDeployments(template);
        deployments = modules.Count;

        static string Text(JsonNode? node) => node?.GetValue<string>() ?? "none";

        if (template["parameters"]?["deployOnboardingJob"]?["defaultValue"]?.GetValueKind() != System.Text.Json.JsonValueKind.False)
        {
            violations.Add("deployOnboardingJob does not default to false");
        }

        var inModule = new HashSet<JsonObject>();
        foreach (var module in modules)
        {
            inModule.UnionWith(Resources(module["properties"]!["template"]!).Select(r => r.Resource));
            if (Text(module["condition"]) != "[parameters('deployOnboardingJob')]")
            {
                violations.Add($"onboarding-job deployment has condition '{Text(module["condition"])}' (expected deployOnboardingJob)");
            }

            var passed = Text(module["properties"]?["parameters"]?["bffPrincipalId"]?["value"]);
            if (!passed.Contains("format('uami-{0}', variables('baseName'))", StringComparison.Ordinal)
                || !passed.EndsWith(".outputs.principalId.value]", StringComparison.Ordinal))
            {
                violations.Add($"bffPrincipalId is passed from '{passed}' (expected the stamp UAMI deployment)");
            }
        }

        var roles = 0;
        foreach (var definition in Resources(template).Select(r => r.Resource).Where(r => IsType(r, "Microsoft.Authorization/roleDefinitions")))
        {
            if (inModule.Contains(definition) && Name(definition) == $"[{JobStartRoleName}]")
            {
                roles++;
                violations.AddRange(CustomRoleViolations(definition, JobStartActions, []));
                if (Text(definition["condition"]) != JobDeployedCondition)
                {
                    violations.Add($"job start role definition has condition '{Text(definition["condition"])}' (expected {JobDeployedCondition})");
                }
            }
            else if ((definition["properties"]?["permissions"] as JsonArray ?? new JsonArray())
                .SelectMany(p => p?["actions"] as JsonArray ?? new JsonArray())
                .Any(a => Text(a) == "*" || Text(a).StartsWith("Microsoft.App/", StringComparison.OrdinalIgnoreCase)))
            {
                violations.Add($"another custom role holds Microsoft.App actions: '{Name(definition)}'");
            }
        }

        if (roles != 1)
        {
            violations.Add($"{roles} job start role definitions named [{JobStartRoleName}] in the module (expected exactly 1)");
        }

        var grants = 0;
        foreach (var (assignment, variables) in Resources(template).Where(r => IsType(r.Resource, "Microsoft.Authorization/roleAssignments")))
        {
            var roleExpression = Text(assignment["properties"]?["roleDefinitionId"]);
            var variable = Regex.Match(roleExpression, @"variables\('([^']+)'\)").Groups[1].Value;
            var role = variable.Length > 0 ? variables?[variable]?.GetValue<string>() ?? roleExpression : roleExpression;
            var scope = assignment["scope"]?.GetValue<string>() ?? "(deployment scope)";

            if (role.Contains(JobStartRoleName, StringComparison.Ordinal))
            {
                grants++;
                var principal = Text(assignment["properties"]?["principalId"]);
                var principalType = Text(assignment["properties"]?["principalType"]);
                if (scope != JobStartScope)
                {
                    violations.Add($"job start assignment has scope '{scope}' (expected {JobStartScope})");
                }

                if (principal != "[parameters('bffPrincipalId')]" || principalType != "ServicePrincipal")
                {
                    violations.Add($"job start assignment is for '{principal}', principalType '{principalType}' (expected the bffPrincipalId service principal)");
                }

                if (Text(assignment["condition"]) != JobDeployedCondition)
                {
                    violations.Add($"job start assignment has condition '{Text(assignment["condition"])}' (expected {JobDeployedCondition})");
                }

                continue;
            }

            var management = JobManagementRoles.FirstOrDefault(r => role.Contains(r.Key, StringComparison.OrdinalIgnoreCase)).Value;
            var coversJobs = scope is "(deployment scope)" or "[resourceGroup().id]" || scope.Contains("Microsoft.App/", StringComparison.OrdinalIgnoreCase);
            if (management is not null && (coversJobs || inModule.Contains(assignment)))
            {
                violations.Add($"assignment '{Name(assignment)}' grants built-in {management} at '{scope}'");
            }
            else if (inModule.Contains(assignment) && !OnboardingJobBuiltInRoleIds.Any(id => role.Contains(id, StringComparison.OrdinalIgnoreCase)))
            {
                violations.Add($"assignment '{Name(assignment)}' has an unexpected role '{role}' at '{scope}'");
            }
        }

        if (grants != 1)
        {
            violations.Add($"{grants} assignments of the job start role in the template (expected exactly 1)");
        }

        return violations;
    }

    /// <summary>Every way <paramref name="definition"/> differs from the file-store role uac-r2 accepted: one permission
    /// block whose actions are exactly <see cref="ContributorActions"/> and whose dataActions are exactly
    /// <see cref="ContributorDataActions"/> plus <see cref="BlobTagsReadDataAction"/>; no wildcard; empty notActions and
    /// notDataActions; no condition; assignable only at the deployment's resource group.</summary>
    private static List<string> FileStoreRoleViolations(JsonObject definition)
    {
        var violations = CustomRoleViolations(definition, ContributorActions, ContributorDataActions.Append(BlobTagsReadDataAction));
        violations.AddRange((definition["properties"]?["permissions"] as JsonArray ?? new JsonArray())
            .SelectMany(p => p?["dataActions"] as JsonArray ?? new JsonArray())
            .Select(a => a?.GetValue<string>() ?? string.Empty)
            .Where(a => a.Contains("/tags/write", StringComparison.OrdinalIgnoreCase))
            .Select(a => $"tag write '{a}'"));
        return violations;
    }

    /// <summary>Every way <paramref name="definition"/> differs from a custom role with one permission block of exactly
    /// <paramref name="expectedActions"/> and <paramref name="expectedDataActions"/>: no wildcard; empty notActions and
    /// notDataActions; no condition; assignable only at the deployment's resource group.</summary>
    private static List<string> CustomRoleViolations(JsonObject definition, IEnumerable<string> expectedActions, IEnumerable<string> expectedDataActions)
    {
        var violations = new List<string>();
        var properties = definition["properties"];
        var permissions = properties?["permissions"] as JsonArray ?? new JsonArray();
        if (permissions.Count != 1)
        {
            violations.Add($"{permissions.Count} permission blocks (expected exactly 1)");
        }

        static string[] Values(JsonNode? node, string key) =>
            (node?[key] as JsonArray ?? new JsonArray()).Select(v => v?.GetValue<string>() ?? string.Empty).ToArray();

        void CompareSet(string key, IEnumerable<string> actual, IEnumerable<string> expected)
        {
            var actualSet = actual.ToHashSet(StringComparer.Ordinal);
            var expectedSet = expected.ToHashSet(StringComparer.Ordinal);
            violations.AddRange(actualSet.Except(expectedSet).Select(a => $"{key} has unexpected '{a}'"));
            violations.AddRange(expectedSet.Except(actualSet).Select(e => $"{key} lacks '{e}'"));
        }

        var block = permissions.FirstOrDefault();
        var actions = permissions.SelectMany(p => Values(p, "actions")).ToList();
        var dataActions = permissions.SelectMany(p => Values(p, "dataActions")).ToList();
        CompareSet("actions", actions, expectedActions);
        CompareSet("dataActions", dataActions, expectedDataActions);
        violations.AddRange(actions.Concat(dataActions).Where(a => a.Contains('*', StringComparison.Ordinal)).Select(a => $"wildcard '{a}'"));
        foreach (var key in new[] { "notActions", "notDataActions" })
        {
            var values = permissions.SelectMany(p => Values(p, key)).ToList();
            if (values.Count > 0)
            {
                violations.Add($"{key} is not empty: {string.Join(", ", values)}");
            }
        }

        if (block?["condition"] is not null || properties?["condition"] is not null)
        {
            violations.Add("has a condition");
        }

        var scopes = Values(properties, "assignableScopes");
        if (scopes.Length != 1 || scopes[0] != "[resourceGroup().id]")
        {
            violations.Add($"assignableScopes is [{string.Join(", ", scopes)}] (expected only [resourceGroup().id])");
        }

        return violations;
    }

    /// <summary>Every way the file store's blob service differs from "blob soft delete on, days = the retention parameter,
    /// and nothing else": the PUT must not write versioning, change feed, container soft delete, CORS, restore policy or
    /// permanent-delete, because an ARM PUT of a property the template does not state may reset it on the live account.</summary>
    private static List<string> BlobServiceViolations(JsonObject blobService)
    {
        var violations = new List<string>();
        var properties = blobService["properties"] as JsonObject;
        var policy = properties?["deleteRetentionPolicy"] as JsonObject;
        if (policy is null)
        {
            violations.Add("no properties.deleteRetentionPolicy");
            return violations;
        }

        if (policy["enabled"]?.GetValueKind() != System.Text.Json.JsonValueKind.True)
        {
            violations.Add("deleteRetentionPolicy.enabled is not true");
        }

        if (policy["days"]?.ToString() != "[parameters('blobSoftDeleteRetentionDays')]")
        {
            violations.Add($"deleteRetentionPolicy.days is '{policy["days"]}', not the blobSoftDeleteRetentionDays parameter");
        }

        foreach (var extra in policy.Select(p => p.Key).Where(k => k is not ("enabled" or "days")))
        {
            violations.Add($"deleteRetentionPolicy sets '{extra}'");
        }

        foreach (var extra in properties!.Select(p => p.Key).Where(k => k != "deleteRetentionPolicy"))
        {
            violations.Add($"blob service sets '{extra}' (only deleteRetentionPolicy is in scope)");
        }

        return violations;
    }

    private static JsonObject BlobService() => JsonNode.Parse("""
        { "type": "Microsoft.Storage/storageAccounts/blobServices", "name": "[format('{0}/{1}', parameters('storageAccountName'), 'default')]",
          "properties": { "deleteRetentionPolicy": { "enabled": true, "days": "[parameters('blobSoftDeleteRetentionDays')]" } } }
        """)!.AsObject();

    private static JsonObject RoleDefinition(
        IEnumerable<string> actions,
        IEnumerable<string> dataActions,
        string[]? notActions = null,
        string[]? notDataActions = null,
        bool extraBlock = false,
        string? condition = null,
        string assignableScope = "[resourceGroup().id]")
    {
        static JsonArray Array(IEnumerable<string> values) => new(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());

        var block = new JsonObject
        {
            ["actions"] = Array(actions),
            ["notActions"] = Array(notActions ?? []),
            ["dataActions"] = Array(dataActions),
            ["notDataActions"] = Array(notDataActions ?? []),
        };
        if (condition is not null)
        {
            block["condition"] = condition;
        }

        var permissions = new JsonArray(block);
        if (extraBlock)
        {
            permissions.Add(new JsonObject { ["actions"] = new JsonArray(), ["dataActions"] = new JsonArray() });
        }

        return new JsonObject
        {
            ["type"] = "Microsoft.Authorization/roleDefinitions",
            ["name"] = "[guid(resourceGroup().id, 'file-store')]",
            ["properties"] = new JsonObject
            {
                ["type"] = "customRole",
                ["permissions"] = permissions,
                ["assignableScopes"] = Array([assignableScope]),
            },
        };
    }

    // ---- template walking -------------------------------------------------------------------------------------

    /// <summary>Every resource in the template and its nested deployment templates, with the variables in scope.</summary>
    internal static IEnumerable<(JsonObject Resource, JsonObject? Variables)> Resources(JsonNode template)
    {
        var variables = template["variables"] as JsonObject;
        var resources = template["resources"] switch
        {
            JsonArray array => array.OfType<JsonObject>(),
            JsonObject map => map.Select(p => p.Value).OfType<JsonObject>(), // languageVersion 2.0 symbolic names
            _ => Enumerable.Empty<JsonObject>(),
        };

        foreach (var resource in resources)
        {
            if (resource["existing"]?.GetValueKind() == System.Text.Json.JsonValueKind.True)
            {
                continue; // a reference to a resource deployed elsewhere, not one this template deploys
            }

            yield return (resource, variables);
            if (resource["properties"]?["template"] is JsonObject inner)
            {
                foreach (var nested in Resources(inner))
                {
                    yield return nested;
                }
            }
        }
    }

    private static bool IsType(JsonObject resource, string type) =>
        string.Equals(resource["type"]?.GetValue<string>(), type, StringComparison.OrdinalIgnoreCase);

    private static string Name(JsonObject resource) => resource["name"]?.ToString() ?? "?";

    private static string CustomerTemplatePath() =>
        Path.Combine(SourceScan.RepoRoot, "infrastructure", "bicep", "customer.json");

    internal static JsonNode CustomerTemplate() =>
        JsonNode.Parse(File.ReadAllText(CustomerTemplatePath()))
        ?? throw new InvalidOperationException("customer.json did not parse.");

    /// <summary>The checked-in compile of <c>modules/ebilling-file-store.bicep</c> (not yet wired into customer.bicep —
    /// that is customer-provisioning-orchestration-r1's hand-off). Recompile with
    /// <c>az bicep build --file ebilling-file-store.bicep --outfile ebilling-file-store.json</c> after any edit.</summary>
    private static JsonNode FileStoreTemplate() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "infrastructure", "bicep", "modules", "ebilling-file-store.json")))
        ?? throw new InvalidOperationException("ebilling-file-store.json did not parse.");
}
