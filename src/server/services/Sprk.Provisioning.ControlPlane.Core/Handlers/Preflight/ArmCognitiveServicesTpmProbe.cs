// -----------------------------------------------------------------------------
// ArmCognitiveServicesTpmProbe.cs
//
// Production <see cref="IPreflightQuotaProbe"/> implementation — SDK port of
// scripts/preflight/Test-AzureOpenAiTpmHeadroom.ps1 (task 120, Wave G-2,
// Option D hybrid per DS-1b §1 H0 row). Replaces the `az cognitiveservices
// usage list --location <region>` shell-out with
// Azure.ResourceManager.CognitiveServices's SubscriptionResource.GetUsagesAsync
// (verified via reflection against the installed 1.5.2 package: returns
// AsyncPageable&lt;ServiceAccountUsage&gt; where ServiceAccountUsage exposes
// Name.Value (string), CurrentValue (double?), Limit (double?) — the exact
// same three fields (name.value / currentValue / limit) the PS script itself
// asserts are present per its shape-verification block).
//
// THRESHOLD LOGIC: per-model matching from Test-AzureOpenAiTpmHeadroom.ps1 (see <see cref="Evaluate"/>);
// the projection differs from the script since ISS-061 (below):
//   - name.value matched against "(?:^|[.\-/_ ])modelName$" (case-insensitive)
//     so a request for 'gpt-4o' does not also match 'gpt-4o-mini'.
//   - No match -> observed/limit = "not-reported", fits = false.
//   - Match(es) found -> observed = SUM(currentValue), limit = MAX(limit),
//     projected = max(0, observed - ownExisting) + requested, fits = projected <= limit.
//   - H0 blocks the run if ANY requested model fails (no advisory results).
//
// RE-RUNS COUNT THE STAMP'S OWN DEPLOYMENTS ONCE (ISS-061, #3575): on a run against a stamp that already
// exists, currentValue already contains the stamp's own deployments, which H2a's template PUT replaces rather
// than adds to. Before ISS-061 the probe counted them twice (observed + requested), so the eBilling Content
// Understanding gpt-5.2 deployment (limit 100 in westus, request 100) failed every run after the stamp's first.
// ownExisting is the capacity of exactly the deployments the PUT replaces: in the stamp's resource group
// (rg-spaarke-{customerId}-{env}, H2a's StampResourceGroupName), in the template's account for that set
// (sprk-{id}-{env}-openai, or the CU account), with a catalog deployment NAME, Succeeded, and whose current
// model + SKU is that catalog entry's quota name. H2a deploys Incrementally, so any other deployment (a manual
// test deployment, a rotated old name, another account) keeps its quota and is never credited. A resource group
// that does not exist (fresh stamp) means no credit; any other read failure also means no credit, and the
// headroom ("ownDeployments") and diagnostic say so. Usage from anything else in the subscription always counts.
//
// SHARED REGION: when openAiLocation equals the Content Understanding region, both sets draw on the same
// regional quota (text-embedding-3-large DataZoneStandard). The Content Understanding check then evaluates
// the combined request and credit for the quota names both sets use, so the total is checked once.
//
// REQUESTED TPM + REGION (task 247): PinnedModelCatalog.RequestedTpmByQuotaName — the summed
// capacity of the stamp's deployments per Azure quota name (SKU + model, e.g.
// OpenAI.DataZoneStandard.gpt4.1-mini), so a quota name matches exactly one usage entry. The
// region is the run's OpenAI region (openAiLocation, else customer.bicep's default westus3) — NOT
// the primary `region`, where no OpenAI account is deployed. Before task 247 this probe requested
// a fixed table (incl. text-embedding-3-small, which no stamp deploys) by bare model name across
// every SKU, in the primary region. Test-AzureOpenAiTpmHeadroom.ps1's default mirrors the catalog.
//
// EBILLING (Content Understanding): when the run sets ebillingEnabled=true (exact lower case, as H2a reads it),
// the probe ALSO checks the Content Understanding account's DataZoneStandard deployments
// (PinnedModelCatalog.ContentUnderstandingRequestedTpmByQuotaName: gpt-5.2 100, text-embedding-3-large 50) in
// PinnedModelCatalog.DefaultContentUnderstandingLocation (customer.bicep contentUnderstandingLocation, westus).
// Same Evaluate rule; the check fails when either set falls short, so a fresh eBilling stamp stops at H0 instead
// of failing in H2a's deploy. The Headroom carries the Content Understanding report under "contentUnderstanding".
//
// ADR-038 TEST-BOUNDARY DESIGN: task 121 (Wave G-2, same wave —
// ArmSubscriptionReadinessProbe) established the codebase's precedent for
// testing Azure.ResourceManager SDK calls: construct a REAL <see cref="ArmClient"/>
// against a hand-rolled fake <see cref="HttpMessageHandler"/> wrapped in
// <see cref="Azure.Core.Pipeline.HttpClientTransport"/>, so the SDK's own
// request marshaling / URL building / STJ deserialization all run
// unmodified — only the HTTP socket is faked. This probe follows the SAME
// pattern (CLAUDE.md §11 — reuse, don't reinvent a parallel test
// philosophy in the same wave) rather than introducing a bespoke reader
// interface: <see cref="ArmClient"/> is injected directly, and tests build
// one via the shared fake-transport helper. This is NOT the banned
// Mock&lt;HttpMessageHandler&gt; pattern (a genuine hand-rolled fake, not a
// Moq mock of the transport) and NOT a Mock&lt;IServiceClient&gt;
// wrapper-mock — testing.md's own "fake HttpClient via test-double" guidance
// applied at the transport layer the SDK itself exposes for exactly this
// purpose.
//
// AUTH: reuses the shared <see cref="TokenCredential"/> singleton registered
// by CosmosModule (UAMI-pinned per ADR-028 MI-outbound) to construct the
// shared platform <see cref="ArmClient"/> singleton (HandlersModule.cs) —
// this probe targets the SPAARKE PLATFORM subscription (not a customer
// tenant), so no per-call TenantId override is needed (unlike the
// Graph/Dataverse REST collaborators elsewhere in Handlers/** that scope
// DefaultAzureCredential to the customer tenant via §4D I5).
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.RegularExpressions;
using Azure;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.CognitiveServices;
using Azure.ResourceManager.Resources;
using Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;
using Sprk.Provisioning.ControlPlane.Handlers.BicepInfraDeploy;
using Sprk.Provisioning.ControlPlane.Handlers.RuntimeReferences;
using Sprk.Provisioning.ControlPlane.Models;

namespace Sprk.Provisioning.ControlPlane.Handlers.Preflight;

/// <summary>
/// SDK-backed <see cref="IPreflightQuotaProbe"/> for Azure OpenAI regional
/// TPM headroom. Reads <c>region</c> + <c>subscriptionId</c> from
/// <see cref="PreflightProbeInput.NonSecretParameters"/> (same keys the H0
/// test fixtures + <see cref="PowerShellPreflightProbe"/>'s predecessor
/// contract already establish).
/// </summary>
public sealed class ArmCognitiveServicesTpmProbe : IPreflightQuotaProbe
{
    /// <summary>Run-parameter key for the target Azure subscription id.</summary>
    public const string SubscriptionIdParameterKey = "subscriptionId";

    /// <summary>Run parameter carrying the stamp's OpenAI region — the same key H2a sends to customer.bicep (task 247).</summary>
    public const string OpenAiLocationParameterKey = "openAiLocation";

    /// <summary>
    /// The run's OpenAI region: <c>openAiLocation</c> when set, else customer.bicep's default
    /// (<see cref="PinnedModelCatalog.DefaultOpenAiLocation"/>). Shared by both H0 OpenAI probes (task 247).
    /// </summary>
    internal static string ResolveOpenAiRegion(IReadOnlyDictionary<string, string> nonSecretParameters)
        => nonSecretParameters.TryGetValue(OpenAiLocationParameterKey, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : PinnedModelCatalog.DefaultOpenAiLocation;

    private readonly ArmClient _armClient;
    private readonly ILogger<ArmCognitiveServicesTpmProbe> _logger;

    /// <inheritdoc/>
    public string CheckName => PreflightCheckNames.AzureOpenAiTpmHeadroom;

    /// <summary>
    /// Constructs the probe. In production <paramref name="armClient"/> is the
    /// shared platform <see cref="ArmClient"/> singleton (HandlersModule.cs,
    /// built from the CosmosModule <see cref="TokenCredential"/>); tests inject
    /// one built against a fake transport (see ArmCognitiveServicesTpmProbeTests.cs).
    /// </summary>
    public ArmCognitiveServicesTpmProbe(ArmClient armClient, ILogger<ArmCognitiveServicesTpmProbe> logger)
    {
        ArgumentNullException.ThrowIfNull(armClient);
        ArgumentNullException.ThrowIfNull(logger);
        _armClient = armClient;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<PreflightCheckResult> CheckAsync(PreflightProbeInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        var region = ResolveOpenAiRegion(input.NonSecretParameters);
        if (!input.NonSecretParameters.TryGetValue(SubscriptionIdParameterKey, out var subscriptionId) || string.IsNullOrWhiteSpace(subscriptionId))
        {
            return ConfigError($"Run parameter '{SubscriptionIdParameterKey}' is required by {CheckName} (no 'currently selected az account' fallback under Option D).");
        }

        _logger.LogInformation(
            "{CheckName} querying Azure.ResourceManager.CognitiveServices usage: region={Region} subscriptionId={SubscriptionId}",
            CheckName, region, subscriptionId);

        var subscription = _armClient.GetSubscriptionResource(SubscriptionResource.CreateResourceIdentifier(subscriptionId));
        var usage = await ReadUsageAsync(subscription, region, cancellationToken).ConfigureAwait(false);

        // ISS-061: the stamp's own existing deployments, credited once (see the file header).
        var environmentName = IntakeParameterCatalog.ResolveEnvironmentName(
            new Dictionary<string, string>(input.NonSecretParameters));
        var openAiAccountName = OpenAiAccountName(input.CustomerId, environmentName);
        var cuAccountName = ContentUnderstandingAccount.Name(input.CustomerId, environmentName);
        var own = await ReadOwnDeploymentsAsync(subscriptionId, input.CustomerId, environmentName, cancellationToken)
            .ConfigureAwait(false);

        var openAiCredit = own.CreditByQuotaName(PinnedModelCatalog.Deployments, openAiAccountName, region);
        var openAiResult = Evaluate(region, PinnedModelCatalog.RequestedTpmByQuotaName, usage,
            ownExistingByQuotaName: openAiCredit,
            ownDeploymentsStatus: own.Status);

        if (!input.NonSecretParameters.TryGetValue(IntakeParameterCatalog.EbillingEnabled, out var ebilling)
            || !string.Equals(ebilling, "true", StringComparison.Ordinal))
        {
            return openAiResult;
        }

        // eBilling: the Content Understanding account's DataZoneStandard deployments, in its own region.
        var cuRegion = PinnedModelCatalog.DefaultContentUnderstandingLocation;
        var sharedRegion = string.Equals(cuRegion, region, StringComparison.OrdinalIgnoreCase);
        var cuUsage = sharedRegion
            ? usage
            : await ReadUsageAsync(subscription, cuRegion, cancellationToken).ConfigureAwait(false);
        var cuRequested = PinnedModelCatalog.ContentUnderstandingRequestedTpmByQuotaName;
        var cuCredit = own.CreditByQuotaName(PinnedModelCatalog.ContentUnderstandingDeployments, cuAccountName, cuRegion);
        var cuLabel = "Content Understanding (eBilling)";
        if (sharedRegion)
        {
            // Both sets draw on this region's quota: check the combined request (and credit) once, here.
            cuRequested = AddShared(cuRequested, PinnedModelCatalog.RequestedTpmByQuotaName);
            cuCredit = AddShared(cuCredit, openAiCredit, cuRequested.Keys);
            cuLabel = "Content Understanding (eBilling, combined with the OpenAI deployments in the same region)";
        }
        var cuResult = Evaluate(cuRegion, cuRequested, cuUsage,
            label: cuLabel,
            regionHint: "another Content Understanding region (customer.bicep contentUnderstandingLocation, default westus)",
            ownExistingByQuotaName: cuCredit,
            ownDeploymentsStatus: own.Status);
        return Combine(openAiResult, cuResult);
    }

    /// <summary><c>sprk-{customerId}-{environmentName}-openai</c>, exactly customer.bicep's <c>openAiName</c>.</summary>
    internal static string OpenAiAccountName(string customerId, string environmentName)
        => $"sprk-{customerId}-{environmentName}-openai";

    /// <summary><paramref name="baseline"/> plus <paramref name="other"/>'s values for the quota names baseline has.</summary>
    private static IReadOnlyDictionary<string, int> AddShared(
        IReadOnlyDictionary<string, int> baseline, IReadOnlyDictionary<string, int> other)
        => baseline.ToDictionary(
            kv => kv.Key,
            kv => kv.Value + (other.TryGetValue(kv.Key, out var extra) ? extra : 0),
            StringComparer.OrdinalIgnoreCase);

    /// <summary><paramref name="baseline"/> plus <paramref name="other"/>'s values, for <paramref name="quotaNames"/>.</summary>
    private static IReadOnlyDictionary<string, double> AddShared(
        IReadOnlyDictionary<string, double> baseline, IReadOnlyDictionary<string, double> other, IEnumerable<string> quotaNames)
    {
        var sum = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in quotaNames)
        {
            var value = baseline.GetValueOrDefault(name) + other.GetValueOrDefault(name);
            if (value > 0)
            {
                sum[name] = value;
            }
        }
        return sum;
    }

    /// <summary>
    /// Reads the model deployments in the stamp's own resource group (ISS-061). Only OpenAI and AIServices accounts
    /// carry model deployments. A missing resource group is a fresh stamp (status "none"); any other ARM failure
    /// gives no credit (status "unreadable …"), which keeps the stricter pre-ISS-061 rule.
    /// </summary>
    private async Task<OwnDeployments> ReadOwnDeploymentsAsync(
        string subscriptionId, string customerId, string environmentName, CancellationToken cancellationToken)
    {
        var resourceGroupName = H2aBicepInfraDeployHandler.StampResourceGroupName(customerId, environmentName);
        var resourceGroup = _armClient.GetResourceGroupResource(
            ResourceGroupResource.CreateResourceIdentifier(subscriptionId, resourceGroupName));
        var deployments = new List<OwnDeployment>();
        try
        {
            await foreach (var account in resourceGroup.GetCognitiveServicesAccounts().GetAllAsync(cancellationToken).ConfigureAwait(false))
            {
                var kind = account.Data.Kind ?? string.Empty;
                if (!string.Equals(kind, "OpenAI", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(kind, "AIServices", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                await foreach (var deployment in account.GetCognitiveServicesAccountDeployments().GetAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    deployments.Add(new OwnDeployment(
                        AccountName: account.Data.Name,
                        Location: account.Data.Location.Name,
                        DeploymentName: deployment.Data.Name,
                        ModelName: deployment.Data.Properties?.Model?.Name ?? string.Empty,
                        Sku: deployment.Data.Sku?.Name ?? string.Empty,
                        Capacity: deployment.Data.Sku?.Capacity ?? 0,
                        ProvisioningState: deployment.Data.Properties?.ProvisioningState?.ToString() ?? string.Empty));
                }
            }
        }
        catch (RequestFailedException ex) when (ex.Status == 404 && string.Equals(ex.ErrorCode, "ResourceGroupNotFound", StringComparison.OrdinalIgnoreCase))
        {
            // ResourceGroupNotFound: a fresh stamp has no deployments of its own yet.
            return new OwnDeployments(Array.Empty<OwnDeployment>(), $"none (resource group {resourceGroupName} not found)");
        }
        catch (RequestFailedException ex)
        {
            _logger.LogWarning(
                "{CheckName} could not read the stamp's own deployments in {ResourceGroup} (HTTP {Status} {ErrorCode}); " +
                "evaluating without crediting them (ISS-061 fallback)",
                CheckName, resourceGroupName, ex.Status, ex.ErrorCode);
            return new OwnDeployments(Array.Empty<OwnDeployment>(),
                $"unreadable (HTTP {ex.Status} {ex.ErrorCode} reading {resourceGroupName}); not credited");
        }

        return new OwnDeployments(deployments, $"read from {resourceGroupName} ({deployments.Count} deployment(s))");
    }

    private static async Task<IReadOnlyList<CognitiveServicesUsageEntry>> ReadUsageAsync(
        SubscriptionResource subscription, string region, CancellationToken cancellationToken)
    {
        var usage = new List<CognitiveServicesUsageEntry>();
        await foreach (var u in subscription.GetUsagesAsync(new AzureLocation(region), filter: null, cancellationToken).ConfigureAwait(false))
        {
            usage.Add(new CognitiveServicesUsageEntry(u.Name?.Value ?? string.Empty, u.CurrentValue ?? 0, u.Limit ?? 0));
        }
        return usage;
    }

    /// <summary>
    /// One check result from the OpenAI and the eBilling Content Understanding evaluations: passes only when both do.
    /// The OpenAI headroom keeps its top-level shape; the Content Understanding report sits under "contentUnderstanding".
    /// </summary>
    internal static PreflightCheckResult Combine(PreflightCheckResult openAi, PreflightCheckResult contentUnderstanding)
    {
        var headroom = new Dictionary<string, JsonElement>();
        foreach (var property in openAi.Headroom.EnumerateObject())
        {
            headroom[property.Name] = property.Value.Clone();
        }
        headroom["contentUnderstanding"] = contentUnderstanding.Headroom.Clone();

        return new PreflightCheckResult(
            CheckName: PreflightCheckNames.AzureOpenAiTpmHeadroom,
            Passed: openAi.Passed && contentUnderstanding.Passed,
            Headroom: JsonSerializer.SerializeToElement(headroom),
            Diagnostic: openAi.Diagnostic + "\n" + contentUnderstanding.Diagnostic);
    }

    /// <summary>
    /// Pure threshold-comparison logic — ported from Test-AzureOpenAiTpmHeadroom.ps1's
    /// per-model matching block. Exposed internal so unit tests exercise the exact
    /// evaluation function the production path calls.
    /// </summary>
    internal static PreflightCheckResult Evaluate(
        string region,
        IReadOnlyDictionary<string, int> requestedTpmPerModel,
        IReadOnlyList<CognitiveServicesUsageEntry> usage,
        string label = "OpenAI",
        string regionHint = "another openAiLocation",
        IReadOnlyDictionary<string, double>? ownExistingByQuotaName = null,
        string? ownDeploymentsStatus = null)
    {
        var perModelReport = new Dictionary<string, object?>();
        var failedModels = new List<string>();

        foreach (var (modelName, requested) in requestedTpmPerModel)
        {
            // Separators recognized: `.` `-` `/` `_` ` ` (space). Case-insensitive.
            // Anchored at end so 'gpt-4o' does not also match 'gpt-4o-mini'.
            var pattern = $@"(?:^|[.\-/_ ]){Regex.Escape(modelName)}$";
            var matched = usage.Where(u => Regex.IsMatch(u.NameValue, pattern, RegexOptions.IgnoreCase)).ToList();

            if (matched.Count == 0)
            {
                perModelReport[modelName] = new Dictionary<string, object?>
                {
                    ["observed"] = "not-reported",
                    ["limit"] = "not-reported",
                    ["requested"] = requested,
                    ["projected_after"] = "unknown",
                    ["fits"] = false,
                };
                failedModels.Add(modelName);
                continue;
            }

            var observed = matched.Sum(m => m.CurrentValue);
            var limit = matched.Max(m => m.Limit);
            // ISS-061: the stamp's own existing deployments on this quota are replaced by the run, not added to.
            var ownExisting = ownExistingByQuotaName is not null && ownExistingByQuotaName.TryGetValue(modelName, out var own)
                ? own
                : 0d;
            var projected = Math.Max(0d, observed - ownExisting) + requested;
            var fits = projected <= limit;

            perModelReport[modelName] = new Dictionary<string, object?>
            {
                ["observed"] = observed,
                ["ownExisting"] = ownExisting,
                ["limit"] = limit,
                ["requested"] = requested,
                ["projected_after"] = projected,
                ["fits"] = fits,
            };
            if (!fits)
            {
                failedModels.Add(modelName);
            }
        }

        var headroomReport = new Dictionary<string, object?>
        {
            ["region"] = region,
            ["perModel"] = perModelReport,
        };
        if (ownDeploymentsStatus is not null)
        {
            headroomReport["ownDeployments"] = ownDeploymentsStatus;
        }
        var headroom = JsonSerializer.SerializeToElement(headroomReport);

        if (failedModels.Count == 0)
        {
            return new PreflightCheckResult(
                CheckName: PreflightCheckNames.AzureOpenAiTpmHeadroom,
                Passed: true,
                Headroom: headroom,
                Diagnostic: $"{label} regional TPM headroom OK in '{region}' for all {requestedTpmPerModel.Count} model deployments.");
        }

        var lines = new List<string>
        {
            $"{label} regional TPM headroom INSUFFICIENT in region '{region}' for {failedModels.Count} model(s).",
        };
        foreach (var m in failedModels)
        {
            var p = (Dictionary<string, object?>)perModelReport[m]!;
            if (Equals(p["observed"], "not-reported"))
            {
                lines.Add(
                    $"  - Model '{m}': NOT REPORTED by Azure.ResourceManager.CognitiveServices usage for region '{region}' " +
                    $"(requested {p["requested"]} TPM). The model is not offered with this SKU in this region, or Azure renamed " +
                    $"the quota (compare `az cognitiveservices usage list --location <region>`). Choose {regionHint} or update PinnedModelCatalog.");
            }
            else
            {
                var shortfall = (double)p["projected_after"]! - (double)p["limit"]!;
                var ownPart = (double)p["ownExisting"]! > 0
                    ? $" - this stamp's own existing deployments {p["ownExisting"]} (replaced by the run)"
                    : string.Empty;
                lines.Add(
                    $"  - Model '{m}': observed usage {p["observed"]}{ownPart} + requested {p["requested"]} = projected {p["projected_after"]}, " +
                    $"regional quota = {p["limit"]}. SHORTFALL: {shortfall}. File quota-bump request per External Dependencies (1-3 day lead time).");
            }
        }

        if (ownDeploymentsStatus is not null)
        {
            lines.Add($"  Stamp's own existing deployments: {ownDeploymentsStatus}.");
        }

        return new PreflightCheckResult(
            CheckName: PreflightCheckNames.AzureOpenAiTpmHeadroom,
            Passed: false,
            Headroom: headroom,
            Diagnostic: string.Join("\n", lines));
    }

    private static PreflightCheckResult ConfigError(string diagnostic) => new(
        CheckName: PreflightCheckNames.AzureOpenAiTpmHeadroom,
        Passed: false,
        Headroom: JsonDocument.Parse("{}").RootElement.Clone(),
        Diagnostic: diagnostic);
}

/// <summary>
/// Flattened projection of <c>ServiceAccountUsage</c> (Name.Value /
/// CurrentValue / Limit) — the exact three fields the PS script's own
/// shape-verification block asserts are present. Decouples <see cref="ArmCognitiveServicesTpmProbe.Evaluate"/>
/// from the SDK model type (which has no public constructor) so unit tests
/// can build arbitrary boundary-case inputs directly.
/// </summary>
internal sealed record CognitiveServicesUsageEntry(string NameValue, double CurrentValue, double Limit);

/// <summary>One model deployment found in the stamp's own resource group (ISS-061).</summary>
internal sealed record OwnDeployment(
    string AccountName, string Location, string DeploymentName, string ModelName, string Sku, int Capacity, string ProvisioningState);

/// <summary>The stamp's own deployments and how they were read (ISS-061).</summary>
internal sealed record OwnDeployments(IReadOnlyList<OwnDeployment> Deployments, string Status)
{
    /// <summary>
    /// The capacity H2a's template PUT replaces, per quota name of <paramref name="catalog"/>: deployments in
    /// <paramref name="accountName"/> (in <paramref name="region"/>) whose NAME is a catalog entry's name, that are
    /// Succeeded, and whose current model + SKU is that entry's (case-insensitive) — so the existing capacity draws on
    /// the same quota name the run requests. Every other deployment survives the Incremental deploy and is not credited.
    /// </summary>
    public IReadOnlyDictionary<string, double> CreditByQuotaName(
        IReadOnlyList<PinnedDeployment> catalog, string accountName, string region)
    {
        var entryByName = catalog.ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase);

        var credit = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Deployments)
        {
            if (!string.Equals(d.AccountName, accountName, StringComparison.OrdinalIgnoreCase)
                || !SameRegion(d.Location, region)
                || !string.Equals(d.ProvisioningState, "Succeeded", StringComparison.OrdinalIgnoreCase)
                || !entryByName.TryGetValue(d.DeploymentName, out var entry)
                || !string.Equals(d.ModelName, entry.ModelId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(d.Sku, entry.Sku, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            credit[entry.QuotaName] = credit.GetValueOrDefault(entry.QuotaName) + d.Capacity;
        }
        return credit;
    }

    private static bool SameRegion(string location, string region)
        => string.Equals(
            location.Replace(" ", string.Empty, StringComparison.Ordinal),
            region.Replace(" ", string.Empty, StringComparison.Ordinal),
            StringComparison.OrdinalIgnoreCase);
}
