// -----------------------------------------------------------------------------
// HandlerIds.cs
//
// L2 CONTROL-PLANE canonical HandlerId string-constant catalog (task 103,
// Phase C'' Wave G-1 -- closes DS-2 §3.2 gap C1.2).
//
// PURPOSE:
//   Single source of truth for every HandlerId literal used across the L2
//   control plane: DagAdvancer's dependency-DAG map, each of the 24 handler
//   classes' own HandlerId-backing const, the keyed-DI registration surface
//   (HandlerDispatchRegistrationModule), and (task 102) the dispatcher's
//   envelope-driven GetKeyedService<IProvisioningHandler> resolution.
//
//   An enum was rejected (DS-2 §3.2): "H0.5" and "H2a" are not valid enum
//   identifiers without attribute mapping, the wire format (HandlerEnvelope
//   JSON + Cosmos ProvisioningRun.CurrentPhase) is already string, and
//   DagAdvancer's dependency map is string-keyed.
//
// DISPATCHABLE VS SUB-STEP:
//   24 of the 26 handler ids are independently enqueued via
//   HandlerEnvelope.HandlerId and therefore need a keyed DI registration --
//   these are <see cref="Dispatchable"/>. The remaining two (H14a, and H14m since
//   task 263) are orchestrated IN-PROCESS by H14IntegrationWiringHandler (ONE
//   ReplaceRunAsync call) and are
//   NEVER independently enqueued -- they are deliberately EXCLUDED from
//   Dispatchable and MUST NOT be keyed-registered
//   (HandlerRegistrationCompletenessTests asserts their absence).
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers;

/// <summary>
/// Canonical HandlerId catalog. Values match design.md §4.1's handler-catalog
/// column verbatim. DagAdvancer's <c>HandlerH*</c> consts and each handler's
/// own <c>HandlerIdentifier</c> (or <c>HandlerIdConstant</c> for H0.5) const
/// re-point here (mechanical refactor, no behavior change).
/// </summary>
public static class HandlerIds
{
    /// <summary>H0 -- preflight quota/readiness gate. Entry point (POST /api/runs); never reconciler-dispatched.</summary>
    public const string H0 = "H0";

    /// <summary>H0.5 -- Model 2 consent-capture. Entry point (BFF consent-callback); never reconciler-dispatched.</summary>
    public const string H05 = "H0.5";

    /// <summary>H1 -- subscription readiness (ARM reachability + Lighthouse delegation).</summary>
    public const string H1 = "H1";

    /// <summary>H2a -- Bicep infrastructure deploy.</summary>
    public const string H2a = "H2a";

    /// <summary>H2b -- AI Search index provisioning.</summary>
    public const string H2b = "H2b";

    /// <summary>H3 -- Entra app-reg (14 grants, admin consent, KV writes).</summary>
    public const string H3 = "H3";

    /// <summary>H4 -- KV secrets population + T1 keyVaultReferenceIdentity PATCH.</summary>
    public const string H4 = "H4";

    /// <summary>
    /// H4b (task 201) -- BulkAppSettings handler. Applies ALL required BFF
    /// app settings from the canonical secret-catalog manifest (KV refs +
    /// per_env_settings) in ONE write per slot (ARM SDK since task 253) →
    /// ONE App Service restart cycle, then polls /healthz + parses container
    /// docker logs on failure. Kills the F20/F20a progressive-fail-fast chain.
    /// Runs AFTER H4, BEFORE H9.
    /// </summary>
    public const string H4b = "H4b";

    /// <summary>H5 -- adopt the customer's Dataverse environment (the operator creates it; T228).</summary>
    public const string H5 = "H5";

    /// <summary>H6 -- Dataverse package import (one solution, SpaarkeMaster; managed by default — T218b).</summary>
    public const string H6 = "H6";

    /// <summary>H7 -- Dataverse environment-variable values.</summary>
    public const string H7 = "H7";

    /// <summary>
    /// H7b (T256 — unified-access-control-r2 INCOMING-145) -- the per-environment Secure Record setup: the Secure Record
    /// business unit, its named memberless owner team, the "Secure Record Owner" role created IN that unit with exactly the
    /// Read-at-Basic set of config/secure-record-owner-role.json, the BFF-managed field-security memberships, and the
    /// sprk_noaccessentry prerequisite. Runs after H6; H9 (BFF deploy) and H13 wait for it.
    /// </summary>
    public const string H7b = "H7b";

    /// <summary>
    /// H7c (#2429 — unified-access-control-r2 task 194b; field-mapping FR-39) -- the customer owner teams: in the customer's
    /// top business unit (H10), the memberless Owner teams "Spaarke Restricted Content Owners" and "Spaarke Customer
    /// Configuration Owners", each holding that unit's copy of its root-unit role with exactly the Read-at-Basic set of
    /// config/restricted-content-owner-role.json / config/customer-configuration-owner-role.json (a port of
    /// scripts/Set-CustomerOwnerTeams.ps1). Runs after H7b; H9 waits for it; H13 re-verifies it.
    /// </summary>
    public const string H7c = "H7c";

    /// <summary>H8 -- SPE container CREATION (H8-B semantics per task 214, 2026-08-30). Container-TYPE is a pre-existing per-model operator prereq (docs/guides/SPAARKE-SPE-TOPOLOGY-SETUP-RUNBOOK.md). Wire format literal "H8" is unchanged.</summary>
    public const string H8 = "H8";

    /// <summary>H9 -- BFF artifact-based deploy (CI-published blob).</summary>
    public const string H9 = "H9";

    /// <summary>
    /// H9b -- the document-pointer settings (#4203). Checks every document that has an item id and turns on the stamp BFF's
    /// two DocumentPointer settings only when their checks hold; reports what is still owed. Never writes a document, never
    /// turns a setting off. Runs after H9; H13 waits for it. Both models.
    /// </summary>
    public const string H9b = "H9b";

    /// <summary>H10 -- Dataverse App User + Graph app-role parity.</summary>
    public const string H10 = "H10";

    /// <summary>H11 -- end-user provisioning (Graph B2B invite + consent).</summary>
    public const string H11 = "H11";

    /// <summary>
    /// H11b -- the Model 1 guest external flag (a port of the Model 1 mode of scripts/Set-ExternalFlagForB2BGuests.ps1):
    /// each B2B guest systemuser whose home directory resolves to a directory NOT in the stamp's customer directories
    /// (intake customerWorkforceTenantIds = the BFF's WorkforceIdentity:CustomerTenantIds) gets sprk_isexternal = true,
    /// read back. A customer guest is never written, a stored true is never cleared, and an unresolved guest or an H11
    /// guest with no systemuser stops the run at a named manual gate. Records InterStepState.ExternalFlagCleanPass.
    /// P2-C: after a clean pass, turns on the three external-access switches on a proven-fresh stamp whose access markers
    /// are field-secured (ExternalAccessSwitchStep); otherwise stops at a named manual gate and writes none.
    /// Runs after H11; H13 waits for it. Model 2: skipped with a logged reason.
    /// </summary>
    public const string H11b = "H11b";

    /// <summary>
    /// H11c -- the "Spaarke Billing Administrator" role step (P3; a port of scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1
    /// as its -Verify equivalent with the script's own planned writes): the placement pre-check (the External Collaborators
    /// default team, Entra group teams, the flagged-user walk), placement automation on (the deployed BFF contains #3786 and
    /// its placement writes are on — else a named manual gate), then the role's privileges, the D-185 sprk_ruleset Read
    /// strip and Core User's O-6 Reads, each read back. Never creates the role. Runs only when eBilling is deployed
    /// (InterStepState.EbillingDeployed); Model 2: skipped. Runs after H9, H7b and H11b; H13 waits for it.
    /// </summary>
    public const string H11c = "H11c";

    /// <summary>H12a -- AI seed chain.</summary>
    public const string H12a = "H12a";

    /// <summary>H12b -- App Configuration seed.</summary>
    public const string H12b = "H12b";

    /// <summary>H12c -- runtime model-deployment references (3-way join: H12a + H12b + H2a).</summary>
    public const string H12c = "H12c";

    /// <summary>H13 -- E2E acceptance gate (final handler).</summary>
    public const string H13 = "H13";

    /// <summary>H14 -- post-deploy integration wiring (parent of the H14a and H14m in-process sub-steps).</summary>
    public const string H14 = "H14";

    /// <summary>
    /// H14a -- Exchange RBAC for Applications sub-step (group-scoped "Application Mail.*" role
    /// assignments for the stamp's managed identity; replaced ApplicationAccessPolicy, owner D26). In-process only
    /// (see class remarks) -- NOT in <see cref="Dispatchable"/>.
    /// </summary>
    public const string H14a = "H14a";

    /// <summary>
    /// H14m -- the customer's Spaarke-tenant shared mailbox (task 263, owner decision 2026-10-10 #1562): created in
    /// Exchange, joined to the customer's scope group, authorization-tested, and recorded as the stamp's verified
    /// sprk_communicationaccount row. In-process only, after H14a -- NOT in <see cref="Dispatchable"/>.
    /// </summary>
    public const string H14m = "H14m";

    /// <summary>
    /// The envelope-dispatchable ids (design.md §4.1 handler catalog).
    /// H14a is deliberately EXCLUDED -- orchestrated in-process
    /// by the H14 parent handler, never independently enqueued (DS-2 §3.2).
    /// This is the completeness surface task 102's dispatcher + this
    /// project's HandlerRegistrationCompletenessTests both consume. Count
    /// is asserted by HandlerRegistrationCompletenessTests.Dispatchable_
    /// ContainsExactly*Ids — bump the assertion whenever this list grows.
    /// </summary>
    public static readonly IReadOnlyList<string> Dispatchable =
    [
        H0, H05, H1, H2a, H2b, H3, H4, H4b, H5, H6, H7, H7b, H7c, H8, H9, H9b, H10, H11, H11b, H11c, H12a, H12b, H12c, H13, H14,
    ];
}
