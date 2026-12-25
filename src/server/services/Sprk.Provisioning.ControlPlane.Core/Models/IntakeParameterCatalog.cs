// -----------------------------------------------------------------------------
// IntakeParameterCatalog.cs
//
// Task 245a (G25 — run-context contract). The CLOSED set of keys a provisioning
// run may carry in run.Parameters.NonSecret. That dictionary is written once, at
// POST /api/runs, from the request's nonSecretParameters — nothing else writes
// it. So every key in it is an operator/intake value; a value one handler
// produces for another belongs in InterStepState, never here.
//
// CreateRun rejects any key not listed (a typo such as `tenant_id`, or a
// handler output smuggled in as a parameter, fails at the edge instead of
// surfacing as "missing input" deep in the DAG). RunContextContractTests checks
// that every intake key a handler declares is listed here.
//
// Task 245b removed the keys whose real source is L2 itself — artifact versions
// (computed from the artifacts), the SPE owner credential (Worker
// configuration), and the BFF URL / build (H9 outputs) — so POST /api/runs now
// rejects them. Task 245c made the operator-owned H11 / H14 / Communication
// values required intake, validated at POST /api/runs with the rules the
// handlers apply (UserProvisioningIntake for H11; non-blank for
// H14a) — so a payload a handler would refuse is refused before anything is
// created. No known gaps remain (RunContextContractTests).
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.Preflight;

namespace Sprk.Provisioning.ControlPlane.Models;

/// <summary>One accepted intake key.</summary>
/// <param name="Name">The <c>nonSecretParameters</c> key, exactly as handlers read it. (Named <c>Name</c>, not
/// <c>Key</c>: the FR-27 ArchTest treats a string property called <c>Key</c> as secret-shaped.)</param>
/// <param name="Description">What it is and who reads it.</param>
public sealed record IntakeParameter(string Name, string Description);

/// <summary>
/// The closed set of keys accepted in a run's <c>nonSecretParameters</c>.
/// </summary>
public static class IntakeParameterCatalog
{
    /// <summary>Entra tenant id — required at intake (§4D I1); read by every handler.</summary>
    public const string TenantId = "tenantId";

    /// <summary>
    /// The customer's own Azure subscription — required at intake for every model, a GUID (ADR-027: one subscription per
    /// customer; T228: the operator creates it, nothing defaults it).
    /// </summary>
    public const string SubscriptionId = "subscriptionId";

    /// <summary>SPE container-type id for the environment (spaarke-constants.yaml) — required GUID (T228 / G19); H0, H4b, H8, H13.</summary>
    public const string ContainerTypeId = "containerTypeId";

    /// <summary>
    /// T228: URL of the Dataverse environment the operator created for this customer — required, checked by
    /// <see cref="Sprk.Provisioning.ControlPlane.Core.Models.DataverseEnvironmentUrlRule"/> and stored in its canonical
    /// form. H5 adopts it; nothing creates an environment.
    /// </summary>
    public const string DataverseEnvUrl = "dataverseEnvUrl";

    /// <summary>
    /// OPTIONAL monthly Azure OpenAI spend limit of the stamp in USD (task 254, owner G37). Absent = no limit (the default).
    /// Rule: <see cref="Sprk.Provisioning.ControlPlane.Core.Models.OpenAiMonthlyLimitRule"/>. H4b writes
    /// <c>AiSpendLimit__MonthlyLimitUsd</c> from it (PerEnvSourceCatalog <c>openai_monthly_limit_usd</c>).
    /// </summary>
    public const string OpenAiMonthlyLimitUsd = "openAiMonthlyLimitUsd";

    /// <summary>
    /// OPTIONAL eBilling opt-in (closes #2232 / #1915): <c>true</c> makes H2a deploy the stamp's eBilling file store and
    /// Content Understanding account (customer.bicep <c>deployEbilling</c>), H4b set up the analyzers and then write the
    /// eBilling settings. <c>false</c> or absent = no eBilling (the default). Exact lower case; Model 1 only. Rule:
    /// <see cref="Sprk.Provisioning.ControlPlane.Core.Models.EbillingIntakeRule"/>, applied at POST /api/runs and by H2a.
    /// </summary>
    public const string EbillingEnabled = "ebillingEnabled";

    /// <summary>
    /// A run against an existing stamp: the registry row's current <c>sprk_provisionedon</c>, the operator's
    /// acknowledgement that the run re-runs THIS provisioned stamp. POST /api/runs requires it, equal to the row's, whenever
    /// the row records a provisioning (<see cref="Sprk.Provisioning.ControlPlane.Core.Models.RegistryRunAdmissionRule"/>,
    /// ISS-031). Unlike <c>provisionedOn</c> it does NOT switch any handler to upgrade mode; H2a (its eBilling check) and
    /// H11b (never "proven fresh", so no external-access switch is written and other-directory guests are reviewed) read
    /// it only to know the run is against an existing stamp.
    /// </summary>
    public const string UpgradeOfProvisionedOn = "upgradeOfProvisionedOn";

    /// <summary>The customer stamp's environment segment — <c>customer.bicep</c> <c>environmentName</c>.</summary>
    public const string EnvironmentName = "environmentName";

    /// <summary>
    /// Value stored when intake omits <see cref="EnvironmentName"/>. Customer stamps are
    /// production-only for now (owner D6 — customer staging/dev stamps are out of scope).
    /// </summary>
    public const string DefaultEnvironmentName = "prod";

    /// <summary>
    /// T218b — the Dataverse package type H6 imports: <see cref="ManagedSolutionPackage"/> (default) or
    /// <see cref="UnmanagedSolutionPackage"/>. Managed by default; unmanaged only on explicit instruction (ADR-027 §3,
    /// amended 2026-10-07, owner D8). Absent → the default is stored at CreateRun, so the run (and the registry row H13
    /// writes) records the type actually used.
    /// </summary>
    public const string SolutionPackageType = "solutionPackageType";

    /// <summary><see cref="SolutionPackageType"/> value for the managed package (the default).</summary>
    public const string ManagedSolutionPackage = "managed";

    /// <summary><see cref="SolutionPackageType"/> value for the unmanaged package (explicit instruction only).</summary>
    public const string UnmanagedSolutionPackage = "unmanaged";

    /// <summary>Values <see cref="SolutionPackageType"/> may take (exact case).</summary>
    public static readonly IReadOnlySet<string> AllowedSolutionPackageTypes =
        new HashSet<string>(StringComparer.Ordinal) { ManagedSolutionPackage, UnmanagedSolutionPackage };

    /// <summary>
    /// Data-setup plan D4 (owner decision B, 2026-11-25) — the starter taxonomy pack H12b seeds into the customer's reference
    /// tables (matter types, practice areas, document types, …): <see cref="LegalStandardReferenceDataPack"/> (the default) or
    /// <see cref="NoReferenceDataPack"/> for a customer who brings its own taxonomy. Absent → the default is stored at CreateRun,
    /// so the run records the pack actually used. Validated at POST /api/runs and again by H12b with
    /// <see cref="AllowedReferenceDataPacks"/>; every value but <see cref="NoReferenceDataPack"/> names a pack in
    /// <c>scripts/seed-data/reference/packs/</c> (ReferenceDataPackTests).
    /// </summary>
    public const string ReferenceDataPack = "referenceDataPack";

    /// <summary><see cref="ReferenceDataPack"/> value for the standard legal starter taxonomy (the default).</summary>
    public const string LegalStandardReferenceDataPack = "legal-standard";

    /// <summary><see cref="ReferenceDataPack"/> value that seeds no starter taxonomy.</summary>
    public const string NoReferenceDataPack = "none";

    /// <summary>Values <see cref="ReferenceDataPack"/> may take (exact case).</summary>
    public static readonly IReadOnlySet<string> AllowedReferenceDataPacks =
        new HashSet<string>(StringComparer.Ordinal) { LegalStandardReferenceDataPack, NoReferenceDataPack };

    /// <summary>
    /// T256 — H7b dry run: <c>true</c> makes H7b (Secure Record setup) read everything, record its plan in the gate
    /// evidence and write nothing; the run then stops at H7b. <c>false</c> or absent applies. Exact lower case; validated at
    /// POST /api/runs by <c>SecureRecordSetupIntake</c>, the rule H7b applies.
    /// </summary>
    public const string SecureRecordSetupDryRun = "secureRecordSetupDryRun";

    /// <summary>
    /// Task 255 (INCOMING-141, UAC-r2 task 141) — the CUSTOMER's Entra tenant id(s) whose employees use the stamp: a JSON
    /// array of GUID strings, required for every model; stored canonical. Rule:
    /// <see cref="Sprk.Provisioning.ControlPlane.Core.Models.CustomerWorkforceTenantsRule"/> (POST /api/runs, H4b, H13).
    /// H4b writes <c>WorkforceIdentity__CustomerTenantIds__N</c> on both slots; H13 T7 checks them.
    /// </summary>
    public const string CustomerWorkforceTenantIds = "customerWorkforceTenantIds";

    /// <summary>
    /// P2 B (H11b) — OPTIONAL: the Dataverse systemuser ids of guests a person confirmed are customer staff (the script's
    /// -InternalUserIds). A JSON array of GUID strings, stored canonical. Rule:
    /// <see cref="Sprk.Provisioning.ControlPlane.Core.Models.CustomerStaffSystemUsersRule"/> (POST /api/runs, H11b).
    /// H11b never flags a listed user and never reviews one as unresolved.
    /// </summary>
    public const string CustomerStaffSystemUserIds = "customerStaffSystemUserIds";

    /// <summary>
    /// The customer's full name (T237: the intake file's <c>displayName</c>, recorded once on the registry row as
    /// <c>sprk_name</c>; the skill defaults it to the customerId). T259 (ISS-010, owner 2026-10-09) carries it into the run:
    /// REQUIRED at POST /api/runs, rule <c>CustomerBusinessUnitIntake</c> (POST /api/runs and H10). H10 names the customer's
    /// own business unit with it (created directly under the Dataverse root, a sibling of the Secure Record unit) and creates
    /// the BFF's application users in that unit; H11 puts every guest there.
    /// </summary>
    public const string DisplayName = "displayName";

    /// <summary>H11 identity preset — <c>B2BGuest</c> | <c>NativeAccount</c> (design.md D6). Required.</summary>
    public const string IdentityPreset = "identityPreset";

    /// <summary>H11 user list — a JSON array of <c>{firstName, lastName, email?, companyName?}</c>. Required, ≥ 1 entry.</summary>
    public const string UsersJson = "usersJson";

    /// <summary>
    /// H11 (task 232) — object id of the customer environment's security group (<c>sprk-{customerId}-users</c>),
    /// created by the operator and set on the Dataverse environment before the run (prereqs.yaml <c>PRQ-C-10</c>).
    /// Required for identityPreset <c>B2BGuest</c> (every Model 1 run); H11 adds each guest to it.
    /// </summary>
    public const string EnvironmentSecurityGroupId = "environmentSecurityGroupId";

    /// <summary>
    /// H14a — the mail-enabled security group that scopes the Exchange RBAC for Applications role assignments (which
    /// mailboxes the stamp's managed identity may use; owner D26 replaced ApplicationAccessPolicy). Created by the Exchange admin of the stamp's tenant (the customer's for Model 2,
    /// Spaarke's for Model 1) before the run (prereqs.yaml <c>PRQ-C-08</c>; owner decision D14). Required.
    /// </summary>
    public const string ExchangePolicyScopeGroupId = "exchangePolicyScopeGroupId";

    /// <summary>H4 — the Communication module's default mailbox address (KV <c>Communication-DefaultMailbox</c>). Required.</summary>
    public const string CommunicationDefaultMailbox = "communicationDefaultMailbox";

    /// <summary>
    /// Shape of <see cref="CommunicationDefaultMailbox"/>: <c>local@domain.tld</c>, no whitespace. A shape check, not
    /// deliverability — it stops a name or a blank reaching the BFF's <c>Communication:DefaultMailbox</c>.
    /// <c>intake.schema.json</c> carries the same pattern and <see cref="MaxMailboxAddressLength"/>
    /// (IntakeSchemaProfileParityTests).
    /// </summary>
    public const string MailboxAddressPattern = @"^[^@\s]+@[^@\s]+\.[^@\s]+$";

    /// <summary>Longest accepted mailbox address (RFC 5321 path limit) — also bounds the pattern's backtracking.</summary>
    public const int MaxMailboxAddressLength = 254;

    private static readonly System.Text.RegularExpressions.Regex MailboxAddress =
        new(MailboxAddressPattern, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// True when <paramref name="value"/> is at most <see cref="MaxMailboxAddressLength"/> characters and matches
    /// <see cref="MailboxAddressPattern"/> as a whole (.NET's <c>$</c> also matches before a final newline, so the match
    /// must cover the entire value).
    /// </summary>
    public static bool IsMailboxAddress(string? value)
        => value is not null
            && value.Length <= MaxMailboxAddressLength
            && MailboxAddress.Match(value) is { Success: true } m
            && m.Length == value.Length;

    /// <summary>Values <see cref="EnvironmentName"/> may take — <c>customer.bicep</c>'s <c>@allowed</c> list.</summary>
    public static readonly IReadOnlySet<string> AllowedEnvironmentNames =
        new HashSet<string>(StringComparer.Ordinal) { "dev", "staging", "prod" };

    private static readonly IntakeParameter[] Entries =
    [
        // --- Sent by /provision-environment Step 4.0 -------------------------------
        new(TenantId, "Entra tenant id (§4D I1). Required at intake. Every handler."),
        new(SubscriptionId, "The customer's own Azure subscription (GUID), created by the operator. Required at intake for every model (ADR-027, T228). H0 probes, H1, H2a, H4, H4b, H9, H13, H14."),
        new(DataverseEnvUrl, "URL of the Dataverse environment the operator created (https://spaarke-{customerId}[-{environmentName}].crm[N].dynamics.com/). Required (T228); H5 adopts it."),
        new("region", "Primary Azure region (H0 quota probes)."),
        new(CostEnvelopeIntake.TierParameterKey, "Cost tier whose monthly ceiling H0 compares the estimate with: smb | enterprise | dedicated (budget classes for one dedicated stamp; T229). Required; validated at POST /api/runs (CostEnvelopeIntake)."),
        new(CostEnvelopeIntake.EstimatedMonthlyUsdParameterKey, "Projected monthly Azure spend of the stamp in USD (invariant decimal ≥ 0). Required; validated at POST /api/runs (CostEnvelopeIntake); H0 refuses a run whose estimate exceeds its tier ceiling (T229)."),
        new(OpenAiMonthlyLimitUsd, "OPTIONAL monthly Azure OpenAI spend limit of the stamp in USD (task 254, owner G37). Absent = no limit (the default). Validated at POST /api/runs (OpenAiMonthlyLimitRule); H4b writes AiSpendLimit__MonthlyLimitUsd on both slots only when present. Change or remove later with scripts/Set-AiSpendLimit.ps1."),
        new("openAiLocation", "Azure OpenAI region passed to customer.bicep (H2a) and checked by H0's OpenAI quota + pin probes (default westus3)."),
        new(ContainerTypeId, "SPE container-type id for the environment (spaarke-constants.yaml). Required GUID (T228 / G19). H4b (SharePointEmbedded__ContainerTypeId setting), H8, H13; selects the owning-app credential (SpeContainerOptions.ContainerTypeOwners) for H0, H8 and T6."),
        new(CustomerWorkforceTenantIds, "T255 (INCOMING-141): JSON array of the CUSTOMER's Entra tenant id(s) whose employees use the stamp — Model 1: the customer's home tenant, never Spaarke's or the run's tenantId; Model 2: the customer's tenant. Required for every model; 1-10 distinct non-zero GUIDs, never a CIAM tenant (CustomerWorkforceTenantsRule, validated at POST /api/runs and stored canonical). H4b writes WorkforceIdentity__CustomerTenantIds__N on both slots; H13 T7 checks them."),
        new(CustomerStaffSystemUserIds, "P2 B (H11b): OPTIONAL JSON array of Dataverse systemuser ids of guests a person confirmed are customer staff (Set-ExternalFlagForB2BGuests.ps1 -InternalUserIds); 1-500 distinct non-zero GUIDs (CustomerStaffSystemUsersRule, validated at POST /api/runs and stored canonical). H11b never flags a listed user, never reviews one as unresolved, and reports a listed id that is not a guest. Model 1 only (H11b skips Model 2)."),
        new(DisplayName, "The customer's full name (T237 displayName; also the registry row's sprk_name). T259 (ISS-010): required for every run; 1-160 characters, no control characters, no leading or trailing whitespace, never the Secure Record unit's name (CustomerBusinessUnitIntake, validated at POST /api/runs). H10 creates the customer's business unit with this name directly under the Dataverse root and creates the BFF's application users in it; H11 puts every guest in it."),
        new(IdentityPreset, "H11 identity preset: B2BGuest | NativeAccount (design.md D6); a Model1 run takes only B2BGuest (owner D2, T232). Required; validated at POST /api/runs (UserProvisioningIntake)."),
        new(UsersJson, "H11 users to provision: JSON array of {firstName, lastName, email, companyName} — names required for NativeAccount, email for B2BGuest; 1 to 500 entries. Required; validated at POST /api/runs (UserProvisioningIntake). Stored in the run document (owner decision D15)."),
        new(EnvironmentSecurityGroupId, "H11 (T232): object id of the customer environment's security group sprk-{customerId}-users, created by the operator and set on the environment before the run (prereqs.yaml PRQ-C-10). Required for B2BGuest (every Model 1 run); validated at POST /api/runs (UserProvisioningIntake). H11 adds each guest to it."),
        new(ExchangePolicyScopeGroupId, "H14a: mail-enabled security group scoping the Exchange RBAC for Applications role assignments — created by the Exchange admin of the stamp's tenant before the run (prereqs.yaml PRQ-C-08). Required."),
        new(CommunicationDefaultMailbox, "H4: Communication module default mailbox address (KV Communication-DefaultMailbox). Required."),
        new("confirmationAcknowledgment", "Operator confirmation phrase (audit; part of the H0 idempotency hash)."),
        new("intakeFileSha256", "Batch intake file hash (audit; part of the H0 idempotency hash)."),
        new("operatorUpn", "Operator identity (audit; part of the H0 idempotency hash)."),

        // --- Stamp shape (defaults applied at CreateRun or in the handler) ----------
        new(EnvironmentName, "Customer stamp environment segment (dev | staging | prod). Absent → 'prod' stored at CreateRun. H2a, H2b, H4b."),
        new(SolutionPackageType, "Dataverse package type H6 imports: managed | unmanaged. Absent → 'managed' stored at CreateRun (ADR-027 §3 amended 2026-10-07, owner D8: unmanaged only on explicit instruction). H6; H13 records it on the registry row (sprk_solutionversion)."),
        new(ReferenceDataPack, "Starter taxonomy pack H12b seeds into the reference tables (matter, practice-area, project, document, contact and organization types, and the UTBMS billing code sets and codes with the default code set of the matter and practice-area types): legal-standard | none. Absent → 'legal-standard' stored at CreateRun (data-setup plan D4, owner decision B); 'none' for a customer who brings its own taxonomy. Existing rows are never changed. Validated at POST /api/runs; H12b."),
        new("location", "Primary Azure region for customer.bicep (H2a; default westus2)."),
        new("signalrEnabled", "Deploy SignalR (H2a; default false)."),
        new(EbillingEnabled, "OPTIONAL eBilling opt-in: 'true' | 'false' (exact lower case; absent = false). True deploys the eBilling file-store storage account and the Content Understanding account (H2a, customer.bicep deployEbilling), sets up the Content Understanding analyzers and then writes the eBilling BFF settings (H4b). Model 1 only: POST /api/runs refuses true for Model 2 (EbillingIntakeRule)."),
        new("requestedIndexes", "Subset of AI Search indexes to create (H2b; default all)."),
        new("speContainerDisplayName", "SPE root container display name (H8)."),
        new("healthCheckPath", "BFF health probe path (H9; default /healthz)."),
        new("buildId", "BFF build to deploy (H9 optional — defaults to latest.json). H13 reads the deployed build from H9's output."),

        // --- Upgrade mode (an existing stamp) ---------------------------------------
        new(UpgradeOfProvisionedOn, "A run against an existing stamp: the registry row's current sprk_provisionedon. POST /api/runs requires it, equal to the row's, whenever the row records a provisioning (ISS-031). No handler runs in upgrade mode on it; H2a reads it only to mark a run against an existing stamp for its eBilling check (ebillingEnabled must be sent when the stamp has its Content Understanding account), and H11b to treat the stamp as not fresh (no external-access switch written; guests of other directories reviewed before they are flagged)."),
        new("provisionedOn", "Upgrade mode: when the stamp was first provisioned (H0, H2a, H4, H4b). H0 then requires the four version keys below."),
        new("currentBffVersion", "Upgrade run: deployed BFF version (H0 compatibility check)."),
        new("currentSolutionVersion", "Upgrade run: deployed solution version (H0 compatibility check)."),
        new("targetBffVersion", "Upgrade run: target BFF version (H0 compatibility check)."),
        new("targetSolutionVersion", "Upgrade run: target solution version (H0 compatibility check)."),
        new("rotate", "H4: rotate generated secrets on this run."),
        new("ficOmitSecretNames", "H4: secret names to omit when the stamp is secret-free."),

        // --- H0 probe tuning ---------------------------------------------------------
        new("openaiPinFreshnessMinDays", "H0 OpenAI model-pin freshness threshold."),

        // --- Secure Record setup (H7b) -------------------------------------------------
        new(SecureRecordSetupDryRun, "H7b (T256): 'true' = dry run — H7b reads everything, records its plan in gate h7b-secure-setup-plan, writes nothing, and the run stops at H7b (secure_setup.dry_run). 'false' or absent = apply. Validated at POST /api/runs (SecureRecordSetupIntake)."),

        // --- Dataverse environment-variable values (H7) -------------------------------
        new("msalClientId", "H7 env-var value: MSAL client id for code pages."),
        new("shareLinkBaseUrl", "H7 env-var value: share-link base URL."),
    ];

    /// <summary>Every accepted intake key, by key (ordinal — keys are case-sensitive).</summary>
    public static IReadOnlyDictionary<string, IntakeParameter> All { get; } =
        Entries.ToDictionary(e => e.Name, StringComparer.Ordinal);

    /// <summary>
    /// The run's stamp environment: the stored <see cref="EnvironmentName"/> value, or
    /// <see cref="DefaultEnvironmentName"/> when absent (a run created before CreateRun stored the
    /// default). The ONE resolution every handler uses — H2a, H2b and H4b used to disagree (two
    /// silently defaulted, one failed).
    /// </summary>
    public static string ResolveEnvironmentName(IDictionary<string, string> nonSecretParameters)
    {
        ArgumentNullException.ThrowIfNull(nonSecretParameters);
        return nonSecretParameters.TryGetValue(EnvironmentName, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : DefaultEnvironmentName;
    }

    /// <summary>
    /// T218b: the run's package type — the stored <see cref="SolutionPackageType"/> value, or
    /// <see cref="ManagedSolutionPackage"/> when absent (a run created before CreateRun stored the default). The value is
    /// returned as stored; callers check it against <see cref="AllowedSolutionPackageTypes"/>.
    /// </summary>
    public static string ResolveSolutionPackageType(IDictionary<string, string> nonSecretParameters)
    {
        ArgumentNullException.ThrowIfNull(nonSecretParameters);
        return nonSecretParameters.TryGetValue(SolutionPackageType, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : ManagedSolutionPackage;
    }

    /// <summary>
    /// Data-setup plan D4: the run's starter taxonomy pack — the stored <see cref="ReferenceDataPack"/> value, or
    /// <see cref="LegalStandardReferenceDataPack"/> when absent (a run created before CreateRun stored the default). Returned as
    /// stored; callers check it against <see cref="AllowedReferenceDataPacks"/>.
    /// </summary>
    public static string ResolveReferenceDataPack(IDictionary<string, string> nonSecretParameters)
    {
        ArgumentNullException.ThrowIfNull(nonSecretParameters);
        return nonSecretParameters.TryGetValue(ReferenceDataPack, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : LegalStandardReferenceDataPack;
    }

    /// <summary>True when <paramref name="key"/> is an accepted intake key (ordinal).</summary>
    public static bool IsKnown(string key) => All.ContainsKey(key);

    /// <summary>The keys in <paramref name="keys"/> that are not accepted, in input order.</summary>
    public static IReadOnlyList<string> UnknownKeys(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return keys.Where(k => !IsKnown(k)).ToList();
    }
}
