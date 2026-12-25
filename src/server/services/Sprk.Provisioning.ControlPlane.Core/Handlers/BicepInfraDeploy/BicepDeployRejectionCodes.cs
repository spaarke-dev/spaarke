// -----------------------------------------------------------------------------
// BicepDeployRejectionCodes.cs
//
// Machine-stable rejection codes emitted by H2aBicepInfraDeployHandler (task 044).
// Every distinct failure mode gets its own code so the reconciler + operator UI
// can branch on the exact reason WITHOUT string-matching the human-readable
// Diagnostic (which may be reworded for clarity).
//
// SPEC / DESIGN references:
//   - projects/customer-provisioning-orchestration-r1/spec.md FR-04 acceptance
//     (H2a): 15 resources per §7.2 deploy to expected names per §7.1 naming
//     convention; drift detection surfaces manual edits BEFORE apply.
//   - projects/customer-provisioning-orchestration-r1/spec.md FR-33 (T1
//     acceptance): App Service keyVaultReferenceIdentity == UAMI resource ID.
//   - projects/customer-provisioning-orchestration-r1/spec.md FR-34 (upgrade
//     mode): defaults to REJECT + escalate on drift with report at
//     runNotes/drift-{customerId}-{timestamp}.md.
//   - (Retired: the Q-E FR-12 "no per-customer Redis" rule — D-12 made Redis
//     per-customer; see ArmTemplateInspector's RETIRED RULE note.)
//   - projects/customer-provisioning-orchestration-r1/design.md §4B T1 —
//     ARM-verify keyVaultReferenceIdentity on both prod + staging slots.
//   - projects/customer-provisioning-orchestration-r1/design.md §4C rollback
//     taxonomy — mapping from rejection code to FailureClass.
//   - ADR-020 model deployment version pinning — no "latest" allowed.
//
// STABILITY:
//   Codes are string constants used by external tools (reconciler queries,
//   operator UI filters, alerting). Do NOT rename; add new codes as needed
//   and mark old ones @[Obsolete] on removal.
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.BicepInfraDeploy;

/// <summary>
/// Machine-stable rejection codes for <see cref="H2aBicepInfraDeployHandler"/>
/// failures. Callers pattern-match on these to route recovery + build operator
/// diagnostics without depending on Diagnostic message wording.
/// </summary>
public static class BicepDeployRejectionCodes
{
    /// <summary>Run parameter <c>tenantId</c> missing (§4D I1 no-hardcoded-tenant).</summary>
    public const string MissingTenantId = "missing-tenant-id";

    /// <summary>Run parameter <c>subscriptionId</c> missing — H2a MUST know the target subscription (ADR-027 D4).</summary>
    public const string MissingSubscriptionId = "missing-subscription-id";

    /// <summary>
    /// Task 245b: the ARM template could not be resolved (manifest or template blob unreadable, the
    /// manifest names no template for the tenancy model, or the downloaded bytes do not match the
    /// manifest's <c>sha256</c>). Its content version is the idempotency key's <c>bicepVer</c>, so H2a
    /// cannot proceed without it. Nothing has been deployed — Resumable.
    /// </summary>
    public const string ArmTemplateUnavailable = "arm-template-unavailable";

    /// <summary>
    /// EXEC-04 (pre-dispatch audit 2026-08-27): the run's
    /// <see cref="Models.ProvisioningRun.TenancyModel"/> is blank / whitespace.
    /// H2a MUST fail fast (spec.md §4D I1 no-silent-default): a blank value
    /// silently deploying a per-customer Model 2 stack for a Model 1 shared
    /// trial would be a ~$400/mo/customer cost blow-up + tenancy invariant
    /// violation only detectable at H13. Wave 2 remediation.
    /// </summary>
    public const string MissingTenancyModel = "missing-tenancy-model";

    /// <summary>Envelope resolved no ProvisioningRun document in the customer partition.</summary>
    public const string RunNotFound = "run-not-found";

    /// <summary>
    /// The active Bicep template contains an Azure OpenAI model deployment
    /// version of <c>latest</c> or an unpinned/blank version literal (violates
    /// ADR-020). Model deployments MUST be pinned to specific versions
    /// (the stamp set in openai.bicep, mirrored by PinnedModelCatalog — task 247).
    /// </summary>
    public const string ModelVersionNotPinned = "model-version-not-pinned";

    /// <summary>
    /// Upgrade-mode drift detected — <c>az deployment group what-if</c>
    /// reported operator-modified resources. Handler REJECTED per §14A.5
    /// default; drift report written to <c>runNotes/drift-{customerId}-{timestamp}.md</c>.
    /// </summary>
    public const string UpgradeModeDrift = "upgrade-mode-drift";

    /// <summary>
    /// T1 silent-fail trap not cleared — App Service <c>keyVaultReferenceIdentity</c>
    /// on prod OR staging slot does NOT equal the deployed UAMI resource ID
    /// (spec.md FR-33). Bicep completed but the T1 post-condition failed;
    /// re-apply expected to fix.
    /// </summary>
    public const string TrapT1KeyVaultReferenceIdentityMismatch = "trap-T1-keyvault-reference-identity-mismatch";

    /// <summary>The invoked Bicep deploy runner reported a hard failure (non-zero exit / ARM error).</summary>
    public const string BicepDeployFailed = "bicep-deploy-failed";

    /// <summary>
    /// The Bicep deploy runner completed but did NOT populate the required
    /// output set (UAMI resource id, AppService prod/staging slot names,
    /// endpoint URIs). Configuration/template drift — operator must resolve.
    /// </summary>
    public const string BicepDeployOutputsIncomplete = "bicep-deploy-outputs-incomplete";

    /// <summary>
    /// Task 246: the resolved ARM template does not DECLARE an output H2a requires
    /// (<see cref="ArmDeploymentRunner.RequiredOutputNames"/>) — typically a template published before the
    /// output was added, resolved by a newer worker. Caught before any ARM call, so nothing was deployed:
    /// Resumable once the current template is published (publish-provisioning-arm-artifacts.yml).
    /// </summary>
    public const string TemplateOutputsMissing = "template-outputs-missing";

    /// <summary>
    /// The resolved ARM template does not declare the secure parameter that keeps the existing app settings: it was published
    /// before that was added. Nothing was deployed: Resumable once the current template is published.
    /// </summary>
    public const string TemplateParametersMissing = "template-parameters-missing";

    /// <summary>
    /// Production's app settings could not be read, before the redeploy (nothing was deployed) or after it (Resumable: H2a runs
    /// again and reads first).
    /// </summary>
    public const string AppSettingsUnreadable = "app-settings-unreadable";

    /// <summary>
    /// App settings that production held at this run's first read are gone. Their values cannot be read any more, so the names
    /// are listed and an administrator sets them again (QuarantineRequired).
    /// </summary>
    public const string AppSettingsMissing = "app-settings-missing";

    /// <summary>
    /// The run is against an existing stamp, but its App Service was not found where the run looks. Nothing was deployed: it is not
    /// taken for a first setup (Resumable once the App Service is there; a wrong run parameter needs a new run).
    /// </summary>
    public const string AppServiceNotFoundOnUpgrade = "app-service-not-found-on-upgrade";

    /// <summary>
    /// Production holds a key setting (<see cref="E2EAcceptance.StampKeySettingCatalog"/>), which H13 refuses. A redeploy keeps the
    /// existing app settings, so it is removed first. Nothing was saved or deployed: Resumable, and the resumed H2a takes the run's
    /// first read without it.
    /// </summary>
    public const string KeySettingsPresent = "app-settings-hold-a-key";

    /// <summary>
    /// Exactly one of the two Direct message settings is set on a slot, the slots hold different pairs, or only staging holds one, before the redeploy.
    /// Nothing was deployed; an owner decision (QuarantineRequired).
    /// </summary>
    public const string DirectMessageSettingsInconsistent = "direct-message-settings-inconsistent";

    /// <summary>
    /// After the redeploy the staging slot could not be given the pair of Direct message settings production holds (Resumable: a
    /// resume runs H2a again, which converges).
    /// </summary>
    public const string DirectMessageSettingsSlotFailed = "direct-message-settings-slot-failed";

    /// <summary>
    /// HANDLER-05 (Wave 2 pre-dispatch remediation 2026-08-27) — F10 verbatim.
    /// One of H2a's globally-namespaced resource names (Storage account /
    /// Service Bus namespace / Key Vault when covered) is already taken by
    /// another tenant / subscription. Deploy would fail 90-180s into
    /// H2a's Bicep run; H2a fails fast (Resumable) with the specific
    /// (kind, name, reason) so the operator can rename before re-running.
    /// </summary>
    public const string ResourceNameTaken = "resource-name-taken";

    /// <summary>
    /// eBilling: an upgrade run of a stamp that has its eBilling Content Understanding account
    /// (<c>sprk-{customerId}-{env}-cu</c>) does not send <c>ebillingEnabled</c>. Deploying would send
    /// <c>deployEbilling = false</c> while the kept app settings leave eBilling on, and later steps would treat the stamp as one
    /// without eBilling. Nothing deployed. Run parameters are fixed: the operator cancels the run and starts a new
    /// one with <c>ebillingEnabled</c> <c>true</c> (keep it) or <c>false</c> (turn it off deliberately).
    /// </summary>
    public const string EbillingFlagRequiredOnUpgrade = "ebilling-flag-required-on-upgrade";

    /// <summary>
    /// eBilling: the upgrade-run check for an existing Content Understanding account could not read ARM. Nothing deployed;
    /// fails closed (deploying without the answer could leave eBilling half on). Resumable — a transient ARM fault clears.
    /// </summary>
    public const string EbillingUpgradeCheckFailed = "ebilling-upgrade-check-failed";

    /// <summary>
    /// HANDLER-06 (Wave 2 pre-dispatch remediation 2026-08-27) — F11 verbatim.
    /// The Cognitive Services scope of the Bicep deploy returned HTTP 409
    /// RequestConflict after the ArmDeploymentRunner exhausted its retry
    /// budget (default: 3 retries with [30s, 90s, 180s] backoffs). SESSION 2
    /// observed this every time a recent CogSvc operation had held the
    /// soft-lock; the retries usually clear it but persistent conflict means
    /// operator escalation.
    /// </summary>
    public const string CogSvcSoftLockPersistent = "cogsvc-soft-lock-persistent";

    /// <summary>
    /// HANDLER-10 (Wave 2 pre-dispatch remediation 2026-08-27) — F16 verbatim.
    /// The active Bicep template contains a literal
    /// <c>keyVaultReferenceIdentity: 'SystemAssigned'</c> assignment.
    /// Spaarke's convention (ADR-028 + spec.md FR-33 T1) is UAMI-scoped
    /// kvRefIdentity; SystemAssigned combined with UAMI-only identity
    /// attached silently breaks every <c>@Microsoft.KeyVault(...)</c>
    /// runtime resolution. Fail QuarantineRequired — deploying would leave
    /// the App Service in a broken-but-Green state.
    /// </summary>
    public const string KvRefIdentityInvalid = "kv-ref-identity-invalid";

    /// <summary>Race with a concurrent Cosmos writer — reconciler will observe winning state.</summary>
    public const string ConcurrentWriteConflict = "concurrent-write-conflict";

    /// <summary>ProvisioningRun row was deleted while H2a was in flight.</summary>
    public const string RunDeletedDuringDeploy = "run-deleted-during-deploy";
}
