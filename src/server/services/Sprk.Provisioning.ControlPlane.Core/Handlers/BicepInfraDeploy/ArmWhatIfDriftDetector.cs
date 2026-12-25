// -----------------------------------------------------------------------------
// ArmWhatIfDriftDetector.cs
//
// Production <see cref="IUpgradeDriftDetector"/> — task 123 (Wave G-2) SDK
// port of the retired <c>AzCliUpgradeDriftDetector</c> (shelled out to
// `az deployment sub what-if`). Calls
// <see cref="ArmDeploymentResource.WhatIfAsync(WaitUntil, Azure.ResourceManager.Resources.Models.ArmDeploymentWhatIfContent, CancellationToken)"/>
// against a not-yet-materialized subscription-scope deployment resource
// reference — the ARM SDK's public what-if surface is an INSTANCE method on
// <see cref="ArmDeploymentResource"/> (there is no standalone
// "WhatIfAtSubscriptionScopeAsync" public method in Azure.ResourceManager.Resources
// 1.11.2 — that REST operation name only exists as an INTERNAL
// DeploymentsRestOperations method the public SDK surface wraps; ground-
// truthed via reflection against the installed package per task 123 POML's
// effort directive, not guessed from the POML's title text).
//
// Returns typed <c>WhatIfOperationResult.Changes</c>
// (<c>IReadOnlyList&lt;WhatIfChange&gt;</c>) — a strict upgrade over the
// retired detector's stdout-parsed JSON, matching the POML's stated goal.
// -----------------------------------------------------------------------------

using System.Text.Json;
using Azure;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.Resources;
using Azure.ResourceManager.Resources.Models;
using Microsoft.Extensions.Options;

namespace Sprk.Provisioning.ControlPlane.Handlers.BicepInfraDeploy;

/// <summary>
/// Runs an ARM what-if preview at subscription scope via
/// <see cref="ArmDeploymentResource.WhatIfAsync(WaitUntil, ArmDeploymentWhatIfContent, CancellationToken)"/>
/// and classifies the typed <see cref="WhatIfChange"/> results. Previews the
/// template on <see cref="BicepDeployRequest.Template"/> — the same bytes H2a
/// versions and would deploy (task 245b). Constructed with an
/// <see cref="ArmClient"/> so tests can inject it against a fake HTTP
/// transport (parity with <see cref="ArmDeploymentRunner"/>).
/// </summary>
public sealed class ArmWhatIfDriftDetector : IUpgradeDriftDetector
{
    private readonly ArmClient _armClient;
    private readonly ControlPlaneIdentityOptions _identity;
    private readonly ILogger<ArmWhatIfDriftDetector> _logger;

    /// <summary>
    /// Constructs the detector. Production DI reuses the shared UAMI-pinned ArmClient. Task 249: takes
    /// the same <see cref="ControlPlaneIdentityOptions"/> <see cref="ArmDeploymentRunner"/> does, so the
    /// what-if parameters payload it builds via <see cref="ArmDeploymentRunner.BuildParametersPayload"/>
    /// is IDENTICAL to the real deploy's — including the L2 principal on Model 1 stamps.
    /// </summary>
    public ArmWhatIfDriftDetector(
        ArmClient armClient,
        IOptions<ControlPlaneIdentityOptions> identity,
        ILogger<ArmWhatIfDriftDetector> logger)
    {
        ArgumentNullException.ThrowIfNull(armClient);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(logger);

        _armClient = armClient;
        _identity = identity.Value;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<UpgradeDriftDetectionResult> DetectDriftAsync(
        BicepDeployRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Template);

        // Task 245b: preview exactly the template H2a resolved (and versioned) for this run — the
        // tenancy model already selected it, so there is no second resolution here.
        var templateJson = request.Template.Json;
        var parameters = ArmDeploymentRunner.BuildParametersPayload(request, _identity.PrincipalObjectId);

        var whatIfProperties = new ArmDeploymentWhatIfProperties(ArmDeploymentMode.Incremental)
        {
            Template = BinaryData.FromString(templateJson),
            Parameters = parameters,
            WhatIfResultFormat = WhatIfResultFormat.FullResourcePayloads,
        };
        // Subscription scope requires a location, as for the deploy itself (T186 L20 — ARM 400 InvalidDeployment).
        var whatIfContent = new ArmDeploymentWhatIfContent(whatIfProperties) { Location = new AzureLocation(request.Location) };

        // Subscription-scope deployment resource reference. Does not need to
        // pre-exist — the ARM what-if REST operation previews the deployment
        // as if it were applied, whether or not a deployment by this name has
        // run before (parity with `az deployment sub what-if`, which likewise
        // does not require a prior deployment).
        var deploymentName = $"customer-{request.CustomerId}-whatif";
        var deploymentResourceId = ArmDeploymentResource.CreateResourceIdentifier(
            $"/subscriptions/{request.SubscriptionId}", deploymentName);
        var deploymentResource = _armClient.GetArmDeploymentResource(deploymentResourceId);

        // RequestFailedException is intentionally NOT caught here — it is a
        // genuine infra fault (per IUpgradeDriftDetector's contract: "infra
        // faults... throw so the handler can classify per §4C") and
        // H2aBicepInfraDeployHandler's own catch around this detector call
        // already logs with fuller context (runId + customerId); a
        // catch-log-rethrow here would just duplicate that log entry at a
        // lower information level (parity with ArmKeyVaultRefProbe, task 123).
        WhatIfOperationResult result;
        try
        {
            result = (await deploymentResource
                .WhatIfAsync(WaitUntil.Completed, whatIfContent, cancellationToken)
                .ConfigureAwait(false)).Value;
        }
        catch (RequestFailedException ex) when (!ReferenceEquals(request.WithoutSettingValues(ex), ex))
        {
            throw request.WithoutSettingValues(ex); // The caller logs it: no app-setting value goes there.
        }

        var driftChanges = (result.Changes ?? Array.Empty<WhatIfChange>())
            .Where(IsNonBenignChange)
            .ToList();

        _logger.LogInformation(
            "ArmWhatIfDriftDetector: customerId={CustomerId} hasDrift={HasDrift} changeCount={ChangeCount}",
            request.CustomerId, driftChanges.Count > 0, result.Changes?.Count ?? 0);

        if (driftChanges.Count == 0)
        {
            return new UpgradeDriftDetectionResult.NoDrift();
        }

        var report = BuildDriftReport(request.CustomerId, result, driftChanges);
        return new UpgradeDriftDetectionResult.DriftDetected(report);
    }

    /// <summary>
    /// NoChange / Ignore / Create are benign (parity with the retired
    /// az-CLI detector's classification — Create on a "fresh" upgrade run
    /// means a legitimately-added template resource, not drift). Modify /
    /// Delete / Deploy / Unsupported all count as drift.
    /// </summary>
    private static bool IsNonBenignChange(WhatIfChange change)
        => change.ChangeType is WhatIfChangeType.Modify
            or WhatIfChangeType.Delete
            or WhatIfChangeType.Deploy
            or WhatIfChangeType.Unsupported;

    private static string BuildDriftReport(
        string customerId, WhatIfOperationResult result, IReadOnlyList<WhatIfChange> driftChanges)
    {
        var summary = driftChanges.Select(c => new
        {
            resourceId = c.ResourceId,
            changeType = c.ChangeType.ToString(),
            unsupportedReason = c.UnsupportedReason,
        });
        var payload = new
        {
            customerId,
            status = result.Status,
            driftChangeCount = driftChanges.Count,
            totalChangeCount = result.Changes?.Count ?? 0,
            driftChanges = summary,
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }
}
