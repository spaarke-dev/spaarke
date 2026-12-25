// -----------------------------------------------------------------------------
// IntakeSchemaProfileParityTests.cs
//
// COMP-03 (customer-provisioning-orchestration-r1 SESSION 17 pre-dispatch
// remediation, 2026-08-27): contract-parity test that catches drift between
// L2 CODE and scripts/provisioning-prereqs/intake.schema.json enum values.
//
// WHY THIS TEST EXISTS:
//   `RunsEndpoints.KnownProfiles` + `RunsEndpoints.KnownTenancyModels` are the
//   authoritative L2-side enums the CreateRun endpoint validates against
//   (see `TryValidateTenancyProfilePair` — ISH-11). The intake schema declares
//   the SAME enums for batch-mode operators. If either surface drifts (a new
//   profile is added to the schema without a matching L2 constant, or vice
//   versa), the failure mode is silent — batch mode passes ajv validation,
//   dispatches, and either the endpoint 400s (schema strictness > code) OR
//   the endpoint accepts a value the schema said was legal but which no
//   handler knows how to route.
//
//   This test reads the schema JSON at test-time and asserts the two surfaces
//   are equal sets. FAILS THE BUILD the moment either drifts.
//
// ADR-038 alignment:
//   - KEEP category #4 (docs/standards/TEST-ARCHITECTURE.md §5) —
//     "contract parity between two authoritative sources".
//   - No Moq, no HTTP, no external service — pure file read + assertions.
//   - Sibling of Spaarke.ArchTests/CorsOriginRegistryTests + CredentialCensusTests
//     (parity tests that read a manifest and compare against code constants).
// -----------------------------------------------------------------------------

using System.Text.Json;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Api;
using Sprk.Provisioning.ControlPlane.Core.Models;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;
using Sprk.Provisioning.ControlPlane.Models;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Api;

public sealed class IntakeSchemaProfileParityTests
{
    /// <summary>
    /// Repository-root-relative path to the intake schema. Kept as a constant
    /// so a rename of the file breaks THIS test (which then points at the
    /// authoritative operator batch-mode contract).
    /// </summary>
    private const string IntakeSchemaRelativePath = "scripts/provisioning-prereqs/intake.schema.json";

    [Fact]
    public void KnownProfiles_MatchesIntakeSchemaEnum_Exactly()
    {
        var enumValues = ReadEnumFromSchema("properties.profile.enum");

        enumValues.Should().BeEquivalentTo(
            RunsEndpoints.KnownProfiles.All,
            "L2 `RunsEndpoints.KnownProfiles.All` and intake.schema.json profile enum MUST stay in sync — " +
            "drift causes silent batch-vs-endpoint validation asymmetry. Update BOTH surfaces together.");
    }

    [Fact]
    public void KnownTenancyModels_MatchesIntakeSchemaEnum_Exactly()
    {
        var enumValues = ReadEnumFromSchema("properties.tenancyModel.enum");

        enumValues.Should().BeEquivalentTo(
            RunsEndpoints.KnownTenancyModels.All,
            "L2 `RunsEndpoints.KnownTenancyModels.All` and intake.schema.json tenancyModel enum MUST stay in sync — " +
            "drift causes silent batch-vs-endpoint validation asymmetry. Update BOTH surfaces together.");
    }

    /// <summary>
    /// Bucket A HIGH#2 (SESSION 18): confirmationAcknowledgment carries the BAT-03 batch-mode
    /// operator attestation phrase (the batch equivalent of the interactive Step 3 confirmation
    /// gate — Wave 0 Decision 3 / NFR-11 auditability). It has a schema `const` of "proceed with
    /// provisioning" AND is enforced by SKILL.md Step 1.0 line 515-517. Prior to this fix the
    /// field was in `properties` but NOT in the top-level `required[]` array — so ajv batch
    /// validation silently passed intakes that were missing the phrase, and the operator only
    /// discovered the gap when the skill hard-stopped mid-dispatch. This test asserts the
    /// field stays required at ajv-validation time, so a future well-meaning removal fails
    /// the build here instead of failing silently in prod.
    /// </summary>
    /// <summary>
    /// Task 225b (G6): the schema's tenancyModel × profile <c>allOf</c> rules and the endpoint's
    /// <c>TryValidateTenancyProfilePair</c> accept exactly the same pairs — over every known model × profile.
    /// The enum tests above compare only the value lists, not the pairing.
    /// </summary>
    [Fact]
    public void TenancyProfilePairs_SchemaAllOfAndEndpoint_AcceptTheSamePairs()
    {
        var schemaPath = ResolveRepoRelativePath(IntakeSchemaRelativePath);
        using var doc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var requiredProfileByModel = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rule in doc.RootElement.GetProperty("allOf").EnumerateArray())
        {
            if (rule.TryGetProperty("if", out var cond)
                && cond.TryGetProperty("properties", out var condProps)
                && condProps.TryGetProperty("tenancyModel", out var tm) && tm.TryGetProperty("const", out var model)
                && rule.TryGetProperty("then", out var then)
                && then.TryGetProperty("properties", out var thenProps)
                && thenProps.TryGetProperty("profile", out var prof) && prof.TryGetProperty("const", out var profile))
            {
                requiredProfileByModel[model.GetString()!] = profile.GetString()!;
            }
        }

        requiredProfileByModel.Keys.Should().BeEquivalentTo(RunsEndpoints.KnownTenancyModels.All,
            "every tenancy model needs exactly one schema pairing rule");
        foreach (var model in RunsEndpoints.KnownTenancyModels.All)
        {
            foreach (var profile in RunsEndpoints.KnownProfiles.All)
            {
                var schemaAccepts = requiredProfileByModel[model] == profile;
                RunsEndpoints.TryValidateTenancyProfilePair(model, profile, out _).Should().Be(schemaAccepts,
                    $"schema and POST /api/runs must agree on {model} + {profile}");
            }
        }
    }

    [Fact]
    public void ConfirmationAcknowledgment_IsRequired_InIntakeSchema()
    {
        var required = ReadStringArrayFromSchema("required");

        required.Should().Contain(
            "confirmationAcknowledgment",
            "intake.schema.json top-level `required[]` MUST include `confirmationAcknowledgment` — " +
            "the field carries the BAT-03 batch-mode operator attestation (const 'proceed with " +
            "provisioning'). Without it in `required[]`, ajv validation silently passes intakes " +
            "that would then hard-stop at SKILL.md Step 1.0 line 515. See Bucket A HIGH#2 SESSION 18.");
    }

    /// <summary>
    /// T237: batch-mode intake (ajv against the schema) and the CreateRun edge
    /// (<see cref="CustomerIdStandard"/>) must apply the SAME customerId rule — otherwise a batch
    /// file passes ajv and is then refused by the API, or the reverse.
    /// </summary>
    [Fact]
    public void CustomerIdPattern_MatchesCustomerIdStandard_Exactly()
    {
        var schemaPath = ResolveRepoRelativePath(IntakeSchemaRelativePath);
        using var doc = JsonDocument.Parse(File.ReadAllText(schemaPath));

        var pattern = doc.RootElement.GetProperty("properties").GetProperty("customerId").GetProperty("pattern").GetString();

        pattern.Should().Be(CustomerIdStandard.Pattern,
            "intake.schema.json customerId.pattern and CustomerIdStandard.Pattern (enforced at POST /api/runs) " +
            "MUST be the same rule — see AZURE-RESOURCE-NAMING-CONVENTION.md § \"The customerId standard\".");
    }

    // -------------------------------------------------------------------------
    // Task 245c (G25): batch intake (ajv) and POST /api/runs apply the same
    // operator-intake rules — H11's (UserProvisioningIntake), H14's and H4's.
    // -------------------------------------------------------------------------

    [Fact]
    public void IdentityPresetEnum_MatchesUserProvisioningIntake_Exactly()
    {
        ReadEnumFromSchema("properties.identityPreset.enum").Should().BeEquivalentTo(
            UserProvisioningIntake.IdentityPresets,
            "intake.schema.json identityPreset.enum and the presets H11 / POST /api/runs accept MUST be the same set");
    }

    [Fact]
    public void CommunicationDefaultMailboxPattern_MatchesIntakeParameterCatalog_Exactly()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));

        doc.RootElement.GetProperty("properties").GetProperty("communicationDefaultMailbox").GetProperty("pattern").GetString()
            .Should().Be(IntakeParameterCatalog.MailboxAddressPattern,
                "the schema pattern and IntakeParameterCatalog.MailboxAddressPattern (POST /api/runs) MUST be the same rule");
    }

    /// <summary>
    /// The schema states each POST /api/runs operator-intake rule. It may be STRICTER than the API (e.g. it refuses a
    /// blank optional value the API ignores), never looser — a value ajv accepts must not be refused by
    /// POST /api/runs. (Known residue: ECMA and .NET disagree on a few exotic whitespace code points, e.g. U+0085,
    /// for the `\S` non-blank pattern.)
    /// </summary>
    [Fact]
    public void OperatorIntakeRules_AreStatedByTheSchema()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var root = doc.RootElement;
        var properties = root.GetProperty("properties");

        ReadStringArrayFromSchema("required").Should().Contain(
            ["identityPreset", "users", "exchangePolicyScopeGroupId", "communicationDefaultMailbox"],
            "POST /api/runs refuses a run without any of these");

        var users = properties.GetProperty("users");
        users.GetProperty("minItems").GetInt32().Should().Be(1, "H11 requires at least one user");
        users.GetProperty("maxItems").GetInt32().Should().Be(UserProvisioningIntake.MaxUsers);
        var userFields = users.GetProperty("items").GetProperty("properties");
        foreach (var field in new[] { "firstName", "lastName", "email" })
        {
            userFields.GetProperty(field).GetProperty("pattern").GetString().Should().Be(@"\S",
                $"a blank users[].{field} is refused by POST /api/runs (IsNullOrWhiteSpace), so ajv must refuse it too");
        }
        foreach (var key in new[] { "exchangePolicyScopeGroupId" })
        {
            properties.GetProperty(key).GetProperty("pattern").GetString().Should().Be(@"\S", $"{key} must be non-blank");
        }
        properties.GetProperty("communicationDefaultMailbox").GetProperty("maxLength").GetInt32()
            .Should().Be(IntakeParameterCatalog.MaxMailboxAddressLength);

        var allOf = root.GetProperty("allOf").EnumerateArray().ToList();
        allOf.Any(r => IsPresetUsersRule(r, UserProvisioningIntake.NativeAccount, ["firstName", "lastName"]))
            .Should().BeTrue("NativeAccount users need both names — H11's rule");
        allOf.Any(r => IsPresetUsersRule(r, UserProvisioningIntake.B2BGuest, ["email"]))
            .Should().BeTrue("B2BGuest users need an email — H11's rule");

        // T232: Model1 → B2BGuest only (owner D2); B2BGuest → the environment security group, a GUID.
        allOf.Any(r => r.TryGetProperty("if", out var c)
                && c.GetProperty("properties").TryGetProperty("tenancyModel", out var tm)
                && tm.GetProperty("const").GetString() == UserProvisioningIntake.Model1TenancyModel
                && r.GetProperty("then").GetProperty("properties").TryGetProperty("identityPreset", out var p)
                && p.GetProperty("const").GetString() == UserProvisioningIntake.B2BGuest)
            .Should().BeTrue("a Model1 run takes only B2BGuest — H11's rule (userprov-model1-requires-b2b-guest)");
        allOf.Any(r => r.TryGetProperty("if", out var c)
                && c.GetProperty("properties").TryGetProperty("identityPreset", out var p)
                && p.GetProperty("const").GetString() == UserProvisioningIntake.B2BGuest
                && r.GetProperty("then").TryGetProperty("required", out var req)
                && Strings(req).Contains("environmentSecurityGroupId"))
            .Should().BeTrue("a B2BGuest run needs the environment security group — H11's rule");
        properties.GetProperty("environmentSecurityGroupId").GetProperty("format").GetString().Should().Be("uuid",
            "POST /api/runs refuses a group id that is not a GUID (userprov-invalid-security-group-id)");

        static IEnumerable<string> Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!);

        static bool IsPresetUsersRule(JsonElement rule, string preset, string[] requiredFields)
            => rule.TryGetProperty("if", out var condition)
                && condition.GetProperty("properties").TryGetProperty("identityPreset", out var presetRule)
                && presetRule.GetProperty("const").GetString() == preset
                && Strings(rule.GetProperty("then").GetProperty("properties").GetProperty("users")
                    .GetProperty("items").GetProperty("required")).SequenceEqual(requiredFields);
    }

    /// <summary>
    /// The other direction: each schema example passes POST /api/runs' operator-intake rules, and dropping any
    /// operator value the schema requires is refused by POST /api/runs too — so the schema cannot require something
    /// the API silently lets through.
    /// </summary>
    [Fact]
    public void SchemaExamples_PassTheEndpointRules_AndEachSchemaRequiredOperatorValueIsEnforcedThere()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var examples = doc.RootElement.GetProperty("examples").EnumerateArray().ToList();
        examples.Should().NotBeEmpty();
        var schemaRequired = ReadStringArrayFromSchema("required").ToHashSet(StringComparer.Ordinal);

        foreach (var example in examples)
        {
            var nonSecret = ToOperatorNonSecret(example);
            var tenancyModel = example.GetProperty("tenancyModel").GetString();
            RunsEndpoints.ValidateOperatorIntake(tenancyModel, nonSecret).Should().BeNull(
                "a schema example ({0}) is a complete intake", example.GetProperty("customerId").GetString());

            foreach (var (schemaKey, apiKey) in OperatorKeys.Where(k => schemaRequired.Contains(k.SchemaKey)))
            {
                var without = new Dictionary<string, string>(nonSecret, StringComparer.Ordinal);
                without.Remove(apiKey);
                RunsEndpoints.ValidateOperatorIntake(tenancyModel, without).Should().NotBeNull(
                    "the schema requires '{0}', so POST /api/runs must refuse a run without '{1}'", schemaKey, apiKey);
            }

            // T232: the schema requires the group for B2BGuest — so must POST /api/runs.
            if (nonSecret.GetValueOrDefault("identityPreset") == UserProvisioningIntake.B2BGuest)
            {
                var noGroup = new Dictionary<string, string>(nonSecret, StringComparer.Ordinal);
                noGroup.Remove("environmentSecurityGroupId");
                RunsEndpoints.ValidateOperatorIntake(tenancyModel, noGroup).Should().NotBeNull(
                    "the schema requires environmentSecurityGroupId for B2BGuest, so POST /api/runs must too");
            }
        }
    }

    /// <summary>
    /// T228: the schema requires the customer's subscription and Dataverse environment for every model, as POST /api/runs
    /// does, and each example's environment passes the endpoint's rule (DataverseEnvironmentUrlRule) for that example's
    /// customer — so a batch intake ajv accepts is not refused at the edge.
    /// </summary>
    [Fact]
    public void T228_SubscriptionAndEnvironment_AreRequiredByBoth_AndTheExamplesPassTheEndpointRule()
    {
        var schemaRequired = ReadStringArrayFromSchema("required");
        schemaRequired.Should().Contain(new[] { "subscriptionId", "dataverseEnvUrl" });

        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        foreach (var example in doc.RootElement.GetProperty("examples").EnumerateArray())
        {
            var customerId = example.GetProperty("customerId").GetString()!;
            Guid.TryParse(example.GetProperty("subscriptionId").GetString(), out _).Should().BeTrue();
            Sprk.Provisioning.ControlPlane.Core.Models.DataverseEnvironmentUrlRule.TryNormalize(
                    example.GetProperty("dataverseEnvUrl").GetString(), customerId,
                    Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.DefaultEnvironmentName, out _, out var error)
                .Should().BeTrue("example '{0}': {1}", customerId, error);
        }
    }

    /// <summary>
    /// T229: the schema's tier enum is exactly the tiers H0 has ceilings for (CostEnvelopeIntake.Tiers — the keys of
    /// H0Options.DefaultCeilingsUsd), both cost inputs are required, and the retired waiver is not in the schema.
    /// </summary>
    [Fact]
    public void T229_TierEnumIsH0sCeilingTable_BothCostInputsAreRequired_AndNoWaiverExists()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var properties = doc.RootElement.GetProperty("properties");
        properties.GetProperty("tier").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo(Sprk.Provisioning.ControlPlane.Handlers.Preflight.CostEnvelopeIntake.Tiers,
                "a tier the schema accepts but H0 has no ceiling for would be refused at POST /api/runs");
        ReadStringArrayFromSchema("required").Should().Contain(new[] { "tier", "estimatedMonthlyUsd" });
        properties.TryGetProperty("costEnvelopePolicy", out _).Should().BeFalse(
            "warnAndProceed was the shared-trial waiver; a dedicated stamp's overrun has none (T229)");
    }

    /// <summary>
    /// T254 (G37): the OpenAI spend limit is OPTIONAL in the schema (no limit is the default) and its bounds are the ones
    /// POST /api/runs applies (OpenAiMonthlyLimitRule).
    /// </summary>
    [Fact]
    public void T254_OpenAiMonthlyLimit_IsOptional_WithTheIntakeBounds()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var limit = doc.RootElement.GetProperty("properties").GetProperty(Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.OpenAiMonthlyLimitUsd);

        ReadStringArrayFromSchema("required").Should().NotContain("openAiMonthlyLimitUsd", "no limit is the default (G37)");
        limit.GetProperty("exclusiveMinimum").GetDecimal().Should().Be(0m);
        limit.GetProperty("maximum").GetDecimal()
            .Should().Be(Sprk.Provisioning.ControlPlane.Core.Models.OpenAiMonthlyLimitRule.MaxLimitUsd);
    }

    /// <summary>
    /// eBilling (#2232 / #1915): ebillingEnabled is an OPTIONAL boolean, false by default, and a Model 2 intake may not set it
    /// true — the rule POST /api/runs and H2a apply (EbillingIntakeRule, intake-ebilling-model2-unsupported).
    /// </summary>
    [Fact]
    public void Ebilling_IsAnOptionalBoolean_FalseByDefault_AndFalseOnModel2()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var property = doc.RootElement.GetProperty("properties")
            .GetProperty(Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.EbillingEnabled);

        ReadStringArrayFromSchema("required").Should().NotContain("ebillingEnabled");
        property.GetProperty("type").GetString().Should().Be("boolean");
        property.GetProperty("default").GetBoolean().Should().BeFalse();
        var model2Rules = doc.RootElement.GetProperty("allOf").EnumerateArray()
            .Where(rule => rule.TryGetProperty("if", out var condition)
                && condition.GetProperty("properties").TryGetProperty("tenancyModel", out var tm)
                && tm.GetProperty("const").GetString() == "Model2")
            .ToList();
        model2Rules.Select(rule => rule.GetProperty("then").TryGetProperty("properties", out var then)
                && then.TryGetProperty("ebillingEnabled", out var ebilling)
                && ebilling.GetProperty("const").ValueKind == JsonValueKind.False)
            .Should().Contain(true, "a Model 2 intake may not set ebillingEnabled true");
    }

    /// <summary>
    /// T218b: solutionPackageType is OPTIONAL (managed is the default) and the schema's enum is exactly the set
    /// POST /api/runs accepts (IntakeParameterCatalog.AllowedSolutionPackageTypes).
    /// </summary>
    [Fact]
    public void T218b_SolutionPackageType_IsOptional_WithTheIntakeValues()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var property = doc.RootElement.GetProperty("properties")
            .GetProperty(Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.SolutionPackageType);

        ReadStringArrayFromSchema("required").Should().NotContain("solutionPackageType", "managed is the default (D8)");
        property.GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo(Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.AllowedSolutionPackageTypes);
    }

    /// <summary>
    /// Data-setup plan D4: referenceDataPack is OPTIONAL (legal-standard is the default, owner decision B) and the schema's enum is
    /// exactly the set POST /api/runs and H12b accept (IntakeParameterCatalog.AllowedReferenceDataPacks).
    /// </summary>
    [Fact]
    public void D4_ReferenceDataPack_IsOptional_WithTheIntakeValues_AndTheDefaultIsLegalStandard()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var property = doc.RootElement.GetProperty("properties")
            .GetProperty(Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.ReferenceDataPack);

        ReadStringArrayFromSchema("required").Should().NotContain("referenceDataPack", "legal-standard is the default");
        property.GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo(Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.AllowedReferenceDataPacks);
        property.GetProperty("default").GetString()
            .Should().Be(Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.LegalStandardReferenceDataPack);
    }

    // -------------------------------------------------------------------------
    // ISS-036 (#2987): every IntakeParameterCatalog key an operator may set must be in the schema.
    // The catalog accepted `buildId` (H9 pin) but intake.schema.json (additionalProperties:false) did not list it,
    // so the only guard on a Dataverse-only upgrade run could not be written into a schema-valid intake.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Catalog keys the intake FILE names differently. The skill (Step 1.0 / Step 4.0) renames them at the boundary; the
    /// value is the schema property that carries each. Each target must exist in the schema (asserted below).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> RenamedInTheIntakeFile =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["openAiLocation"] = "openAiRegion",   // Bicep param name vs intake field (SKILL.md Step 4.0)
            ["usersJson"] = "users",               // the skill serialises the users array to a JSON string
        };

    /// <summary>
    /// Catalog keys that are deliberately NOT intake-file properties, each with the reason. A key is here only if no
    /// operator writes it in a batch intake file; anything an operator supplies belongs in the schema, not here.
    /// The test fails when an entry is no longer a catalog key or has since been added to the schema, so this list
    /// can only shrink.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> NotInTheIntakeFile =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Produced by the /provision-environment skill, not typed by the operator.
            ["containerTypeId"] = "skill reads it from spaarke-constants.yaml per_env_constants (Step 0.5b)",
            ["intakeFileSha256"] = "skill computes it from the intake file (audit hash)",
            ["operatorUpn"] = "skill reads it from `az ad signed-in-user` (an intake value would spoof NFR-11 audit)",
            // Not sent by the skill: L2 stores the default or the handler owns the default; direct POST /api/runs only.
            ["environmentName"] = "L2 stores 'prod' (owner D6: customer staging/dev stamps are out of scope; the intake has no override)",
            ["location"] = "H2a default (westus2); the intake's `region` is the operator-facing region",
            ["signalrEnabled"] = "H2a default (false); no operator-facing intake field",
            ["requestedIndexes"] = "H2b default (all indexes); no operator-facing intake field",
            ["speContainerDisplayName"] = "H8 default; no operator-facing intake field",
            ["healthCheckPath"] = "H9 default (/healthz); no operator-facing intake field",
            ["openaiPinFreshnessMinDays"] = "H0 probe-tuning default; no operator-facing intake field",
            ["rotate"] = "H4 secret rotation switch for a direct POST; the skill never sets it",
            ["ficOmitSecretNames"] = "H4 secret-free-stamp switch for a direct POST; the skill never sets it",
            ["msalClientId"] = "H7 env-var override for a direct POST; H7 resolves it itself",
            ["shareLinkBaseUrl"] = "H7 env-var override for a direct POST; H7 resolves it itself",
            // Upgrade-mode compatibility inputs: the skill does not send them (it has an `acknowledgeUpgradeMode` flag only).
            ["provisionedOn"] = "handler upgrade-mode input (H0, H2a, H4, H4b); the skill never sends it until upgrade mode works (ISS-038)",
            ["upgradeOfProvisionedOn"] = "existing-stamp acknowledgement; never an intake-file value — on an upgrade the skill copies it from the registry row (ISS-031)",
            ["currentBffVersion"] = "upgrade-mode H0 input; the skill does not send it",
            ["currentSolutionVersion"] = "upgrade-mode H0 input; the skill does not send it",
            ["targetBffVersion"] = "upgrade-mode H0 input; the skill does not send it",
            ["targetSolutionVersion"] = "upgrade-mode H0 input; the skill does not send it",
        };

    /// <summary>
    /// The catalog keys that no schema property carries (directly, or through <paramref name="renamed"/>) and that are not
    /// on the <paramref name="notInTheIntakeFile"/> list. Pure, so the controls below can feed it a synthetic catalog.
    /// </summary>
    private static IReadOnlyList<string> CatalogKeysMissingFromSchema(
        IEnumerable<string> catalogKeys,
        ISet<string> schemaProperties,
        IReadOnlyDictionary<string, string> renamed,
        IReadOnlyDictionary<string, string> notInTheIntakeFile)
        => catalogKeys
            .Where(key => !schemaProperties.Contains(renamed.TryGetValue(key, out var schemaName) ? schemaName : key)
                          && !notInTheIntakeFile.ContainsKey(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

    private static HashSet<string> ReadSchemaPropertyNames()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        return doc.RootElement.GetProperty("properties").EnumerateObject()
            .Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public void EveryCatalogKeyAnOperatorMaySet_IsAPropertyOfTheIntakeSchema()
    {
        var missing = CatalogKeysMissingFromSchema(
            IntakeParameterCatalog.All.Keys, ReadSchemaPropertyNames(), RenamedInTheIntakeFile, NotInTheIntakeFile);

        missing.Should().BeEmpty(
            "POST /api/runs accepts these IntakeParameterCatalog keys but intake.schema.json (additionalProperties:false) " +
            "does not list them, so a schema-valid batch intake cannot carry them (ISS-036 — buildId). Add each to the " +
            "schema (operator-supplied) or to NotInTheIntakeFile with a reason (skill/server-produced).");
    }

    [Fact]
    public void ParityLists_HaveNoStaleEntries()
    {
        var schemaProperties = ReadSchemaPropertyNames();
        var catalogKeys = IntakeParameterCatalog.All.Keys.ToHashSet(StringComparer.Ordinal);

        catalogKeys.Should().Contain(RenamedInTheIntakeFile.Keys, "a renamed key must still be a catalog key");
        schemaProperties.Should().Contain(RenamedInTheIntakeFile.Values, "a rename target must be a schema property");
        catalogKeys.Should().Contain(NotInTheIntakeFile.Keys, "an allow-listed key must still be a catalog key");
        schemaProperties.Intersect(NotInTheIntakeFile.Keys).Should().BeEmpty(
            "a key the schema now carries must come off the NotInTheIntakeFile list — the list only shrinks");
    }

    /// <summary>Must-fire control: a catalog key absent from the schema and from both lists is reported.</summary>
    [Fact]
    public void ParityCheck_ReportsACatalogKeyTheSchemaLacks()
    {
        var missing = CatalogKeysMissingFromSchema(
            ["tenantId", "syntheticOperatorKey"],
            new HashSet<string>(StringComparer.Ordinal) { "tenantId" },
            RenamedInTheIntakeFile, NotInTheIntakeFile);

        missing.Should().Equal("syntheticOperatorKey");
    }

    /// <summary>Must-not-fire control: a direct match, a renamed key and an allow-listed key are all accepted.</summary>
    [Fact]
    public void ParityCheck_AcceptsDirectRenamedAndAllowListedKeys()
    {
        var missing = CatalogKeysMissingFromSchema(
            ["tenantId", "usersJson", "operatorUpn"],
            new HashSet<string>(StringComparer.Ordinal) { "tenantId", "users" },
            RenamedInTheIntakeFile, NotInTheIntakeFile);

        missing.Should().BeEmpty();
    }

    /// <summary>
    /// ISS-036: buildId is an OPTIONAL string whose pattern accepts the CI buildId format (publish-bff-artifact.yml:
    /// `yyyy.MM.dd-{run_number}`) and nothing that could not equal a manifest buildId.
    /// </summary>
    [Theory]
    [InlineData("2026.10.16-2", true)]
    [InlineData("2026.10.16-123", true)]
    [InlineData("latest", false)]
    [InlineData("2026.10.16", false)]
    [InlineData("2026.10.16-", false)]
    [InlineData("2026.10.16-2\n", false)]
    [InlineData("v2026.10.16-2", false)]
    [InlineData("", false)]
    public void ISS036_BuildId_IsAnOptionalString_WithTheCiBuildIdPattern(string value, bool accepted)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var property = doc.RootElement.GetProperty("properties").GetProperty("buildId");

        ReadStringArrayFromSchema("required").Should().NotContain("buildId", "an omitted buildId means latest.json");
        property.GetProperty("type").GetString().Should().Be("string");

        // JSON Schema `pattern` is an unanchored ECMAScript match with `$` at the end of input only; .NET's `$` also
        // matches before a final newline, so test with the same `\z` semantics ajv applies.
        var pattern = property.GetProperty("pattern").GetString()!.Replace("$", "\\z");
        System.Text.RegularExpressions.Regex.IsMatch(value, pattern).Should().Be(accepted);
    }

    /// <summary>
    /// T256: secureRecordSetupDryRun is OPTIONAL (apply is the default), a boolean in the intake file — sent as the
    /// exact lower-case 'true' / 'false' strings SecureRecordSetupIntake accepts, under the same key.
    /// </summary>
    [Fact]
    public void T256_SecureRecordSetupDryRun_IsAnOptionalBoolean_UnderTheIntakeKey()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var property = doc.RootElement.GetProperty("properties")
            .GetProperty(Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.SecureRecordSetupDryRun);

        ReadStringArrayFromSchema("required").Should().NotContain("secureRecordSetupDryRun", "apply is the default");
        property.GetProperty("type").GetString().Should().Be("boolean");
        property.GetProperty("default").GetBoolean().Should().BeFalse();

        foreach (var literal in new[] { "true", "false" })
        {
            Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup.SecureRecordSetupIntake.TryReadDryRun(
                new Dictionary<string, string> { ["secureRecordSetupDryRun"] = literal }, out var dryRun).Should().BeTrue();
            dryRun.Should().Be(literal == "true");
        }
    }

    /// <summary>
    /// T255 (INCOMING-141): customerWorkforceTenantIds is REQUIRED for every model, an array of 1..MaxTenants distinct
    /// non-zero GUIDs — the bounds POST /api/runs applies (CustomerWorkforceTenantsRule) — and every schema example's
    /// value, sent as the skill sends it (the JSON array as a string), passes that rule.
    /// </summary>
    [Fact]
    public void T255_CustomerWorkforceTenantIds_IsRequired_WithTheIntakeBounds_AndTheExamplesPassTheRule()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var key = Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.CustomerWorkforceTenantIds;
        var property = doc.RootElement.GetProperty("properties").GetProperty(key);

        ReadStringArrayFromSchema("required").Should().Contain(key, "POST /api/runs refuses a run without it (every model)");
        property.GetProperty("type").GetString().Should().Be("array");
        property.GetProperty("minItems").GetInt32().Should().Be(1);
        property.GetProperty("maxItems").GetInt32()
            .Should().Be(Sprk.Provisioning.ControlPlane.Core.Models.CustomerWorkforceTenantsRule.MaxTenants);
        property.GetProperty("uniqueItems").GetBoolean().Should().BeTrue();
        var items = property.GetProperty("items");
        items.GetProperty("format").GetString().Should().Be("uuid");
        items.GetProperty("not").GetProperty("const").GetString().Should().Be("00000000-0000-0000-0000-000000000000");

        var reserved = new Sprk.Provisioning.ControlPlane.Core.Models.ReservedTenants(
            Guid.Parse("5a5a5a5a-0000-4000-8000-000000000001"), new HashSet<Guid> { Guid.Parse("c1a0c1a0-0000-4000-8000-000000000002") });
        foreach (var example in doc.RootElement.GetProperty("examples").EnumerateArray())
        {
            var outcome = Sprk.Provisioning.ControlPlane.Core.Models.CustomerWorkforceTenantsRule.Validate(
                example.GetProperty("tenancyModel").GetString(),
                example.GetProperty("tenantId").GetString(),
                example.GetProperty(key).GetRawText(),
                reserved);
            outcome.Should().BeOfType<Sprk.Provisioning.ControlPlane.Core.Models.CustomerWorkforceTenantsOutcome.Valid>(
                $"the {example.GetProperty("customerId").GetString()} example must pass POST /api/runs");
        }
    }

    /// <summary>
    /// P2 B (H11b): customerStaffSystemUserIds is OPTIONAL, an array of 1..MaxUsers distinct non-zero GUIDs — the bounds
    /// POST /api/runs and H11b apply (CustomerStaffSystemUsersRule) — and a value shaped as the schema allows, sent as the
    /// skill sends it (the JSON array as a string), passes that rule while one the schema refuses is refused there too.
    /// </summary>
    [Fact]
    public void P2B_CustomerStaffSystemUserIds_IsOptional_WithTheIntakeBounds_AndTheRuleAgrees()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var key = Sprk.Provisioning.ControlPlane.Models.IntakeParameterCatalog.CustomerStaffSystemUserIds;
        var property = doc.RootElement.GetProperty("properties").GetProperty(key);

        ReadStringArrayFromSchema("required").Should().NotContain(key, "no listed staff is the default");
        property.GetProperty("type").GetString().Should().Be("array");
        property.GetProperty("minItems").GetInt32().Should().Be(1);
        property.GetProperty("maxItems").GetInt32()
            .Should().Be(Sprk.Provisioning.ControlPlane.Core.Models.CustomerStaffSystemUsersRule.MaxUsers);
        property.GetProperty("uniqueItems").GetBoolean().Should().BeTrue();
        var items = property.GetProperty("items");
        items.GetProperty("format").GetString().Should().Be("uuid");
        items.GetProperty("not").GetProperty("const").GetString().Should().Be("00000000-0000-0000-0000-000000000000");

        Sprk.Provisioning.ControlPlane.Core.Models.CustomerStaffSystemUsersRule
            .Validate("[\"0b0b0b0b-0000-4000-8000-000000000001\",\"0b0b0b0b-0000-4000-8000-000000000002\"]")
            .Should().BeOfType<Sprk.Provisioning.ControlPlane.Core.Models.CustomerStaffSystemUsersOutcome.Valid>();
        Sprk.Provisioning.ControlPlane.Core.Models.CustomerStaffSystemUsersRule.Validate(null)
            .Should().BeOfType<Sprk.Provisioning.ControlPlane.Core.Models.CustomerStaffSystemUsersOutcome.Absent>();
        foreach (var refused in new[]
                 {
                     "[]",
                     "[\"00000000-0000-0000-0000-000000000000\"]",
                     "[\"0b0b0b0b-0000-4000-8000-000000000001\",\"0b0b0b0b-0000-4000-8000-000000000001\"]",
                     "[\"not-a-guid\"]",
                     "\"0b0b0b0b-0000-4000-8000-000000000001\"",
                 })
        {
            Sprk.Provisioning.ControlPlane.Core.Models.CustomerStaffSystemUsersRule.Validate(refused)
                .Should().BeOfType<Sprk.Provisioning.ControlPlane.Core.Models.CustomerStaffSystemUsersOutcome.Invalid>(refused);
        }
    }

    /// <summary>
    /// T259 (ISS-010): displayName — the customer business unit's name H10 creates — is sent to POST /api/runs under the
    /// same key and refused there by CustomerBusinessUnitIntake. The schema keeps it optional (the skill defaults it to the
    /// customerId, which always passes), with the same length limit, no leading/trailing whitespace or control character, and
    /// never a reserved unit's name (Secure Record, the ontology writer's unit) in any ASCII case. One known gap, stated in the
    /// schema's description: the schema's reserved-name pattern ignores ASCII case only, while the endpoint also folds accents,
    /// so an accented spelling ("Sécure Record") passes the schema and is refused by POST /api/runs. The schema is therefore
    /// looser than the endpoint on accents only; the endpoint stays the authority.
    /// </summary>
    [Fact]
    public void T259_DisplayName_SchemaBoundsAreTheEndpointRule()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(ResolveRepoRelativePath(IntakeSchemaRelativePath)));
        var property = doc.RootElement.GetProperty("properties").GetProperty(IntakeParameterCatalog.DisplayName);

        property.GetProperty("maxLength").GetInt32()
            .Should().Be(Sprk.Provisioning.ControlPlane.Handlers.DataverseAppUserGraphParity.CustomerBusinessUnitIntake.MaxLength);
        var pattern = new System.Text.RegularExpressions.Regex(property.GetProperty("pattern").GetString()!);
        var secureName = new System.Text.RegularExpressions.Regex(property.GetProperty("not").GetProperty("pattern").GetString()!);
        var secureUnit = Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup.SecureRecordOwnerRoleSet.Embedded.BusinessUnitName;

        foreach (var refused in new[] { " Acme", "Acme ", "Acme\tCorp", "Acme\u0007" })
        {
            pattern.IsMatch(System.Text.RegularExpressions.Regex.Unescape(refused)).Should().BeFalse(refused);
        }
        pattern.IsMatch("Acme Corporation").Should().BeTrue();
        pattern.IsMatch("a").Should().BeTrue();
        secureName.IsMatch(secureUnit).Should().BeTrue();
        secureName.IsMatch(secureUnit.ToUpperInvariant()).Should().BeTrue();
        secureName.IsMatch("Secure Records Ltd").Should().BeFalse();
        // Task 267: the ontology writer's own unit is reserved too, at intake as at the endpoint.
        var writerUnit = Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup.SecureRecordSetupProcedure.OntologyWriterBusinessUnitName;
        secureName.IsMatch(writerUnit).Should().BeTrue();
        secureName.IsMatch(writerUnit.ToLowerInvariant()).Should().BeTrue();
        secureName.IsMatch(writerUnit + "s").Should().BeFalse();

        foreach (var example in doc.RootElement.GetProperty("examples").EnumerateArray())
        {
            Sprk.Provisioning.ControlPlane.Handlers.DataverseAppUserGraphParity.CustomerBusinessUnitIntake.Validate(
                    new Dictionary<string, string> { ["displayName"] = example.GetProperty("displayName").GetString()! },
                    Sprk.Provisioning.ControlPlane.Handlers.DataverseAppUserGraphParity.CustomerBusinessUnitIntake.ReservedBusinessUnitNames)
                .Should().BeOfType<Sprk.Provisioning.ControlPlane.Handlers.DataverseAppUserGraphParity.CustomerBusinessUnitIntakeOutcome.Valid>();
        }
    }

    /// <summary>Schema property → POST /api/runs nonSecretParameters key (the skill sends <c>users</c> as <c>usersJson</c>).</summary>
    private static readonly (string SchemaKey, string ApiKey)[] OperatorKeys =
    [
        ("identityPreset", "identityPreset"),
        ("users", "usersJson"),
        ("environmentSecurityGroupId", "environmentSecurityGroupId"),   // T232
        ("exchangePolicyScopeGroupId", "exchangePolicyScopeGroupId"),
        ("communicationDefaultMailbox", "communicationDefaultMailbox"),
        ("tier", "tier"),                                   // T229
        ("estimatedMonthlyUsd", "estimatedMonthlyUsd"),
        ("displayName", "displayName"),                     // T259 (the skill defaults it to customerId when absent)
    ];

    private static Dictionary<string, string> ToOperatorNonSecret(JsonElement example)
    {
        var nonSecret = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (schemaKey, apiKey) in OperatorKeys)
        {
            if (example.TryGetProperty(schemaKey, out var value))
            {
                nonSecret[apiKey] = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
            }
        }
        return nonSecret;
    }

    // -------------------------------------------------------------------------
    // Helpers (additional)
    // -------------------------------------------------------------------------

    private static IReadOnlyList<string> ReadStringArrayFromSchema(string dotPath)
    {
        var schemaPath = ResolveRepoRelativePath(IntakeSchemaRelativePath);
        Assert.True(File.Exists(schemaPath),
            $"Expected intake schema at '{schemaPath}'. If moved, update IntakeSchemaRelativePath.");

        using var doc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var current = doc.RootElement;
        foreach (var segment in dotPath.Split('.'))
        {
            Assert.True(current.TryGetProperty(segment, out var next),
                $"intake.schema.json missing property path segment '{segment}' (full path '{dotPath}').");
            current = next;
        }

        Assert.True(current.ValueKind == JsonValueKind.Array,
            $"Expected '{dotPath}' to be a JSON array; got {current.ValueKind}.");

        var results = new List<string>(current.GetArrayLength());
        foreach (var element in current.EnumerateArray())
        {
            Assert.True(element.ValueKind == JsonValueKind.String,
                $"Expected string elements in '{dotPath}'; got {element.ValueKind}.");
            results.Add(element.GetString()!);
        }
        return results;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static IReadOnlyList<string> ReadEnumFromSchema(string dotPath)
    {
        var schemaPath = ResolveRepoRelativePath(IntakeSchemaRelativePath);
        Assert.True(File.Exists(schemaPath),
            $"Expected intake schema at '{schemaPath}' (repo-root-relative '{IntakeSchemaRelativePath}'). " +
            "If the schema was moved/renamed, update IntakeSchemaRelativePath in this test AND the SKILL.md " +
            "Step 1.0 batch-mode reference.");

        using var doc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var current = doc.RootElement;
        foreach (var segment in dotPath.Split('.'))
        {
            Assert.True(current.TryGetProperty(segment, out var next),
                $"intake.schema.json missing property path segment '{segment}' (full path '{dotPath}'). " +
                "Schema structure changed — update this parity test.");
            current = next;
        }

        Assert.True(current.ValueKind == JsonValueKind.Array,
            $"Expected '{dotPath}' to be an array in intake.schema.json; got {current.ValueKind}.");

        var results = new List<string>(current.GetArrayLength());
        foreach (var element in current.EnumerateArray())
        {
            Assert.True(element.ValueKind == JsonValueKind.String,
                $"Expected string elements in '{dotPath}' array; got {element.ValueKind}.");
            results.Add(element.GetString()!);
        }
        return results;
    }

    /// <summary>
    /// Walks up from the test binary's working directory until it finds a
    /// `.git` marker (directory in a regular repo checkout, OR file in a git
    /// worktree — a worktree's `.git` is a plain text file containing
    /// `gitdir: /path/to/main/.git/worktrees/&lt;name&gt;`). Returns the repo-root-
    /// relative path joined onto that root. Fails hard if walk-up exhausts.
    /// </summary>
    private static string ResolveRepoRelativePath(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var gitMarker = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(gitMarker) || File.Exists(gitMarker))
            {
                return Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            $"Could not locate repo root walking up from '{AppContext.BaseDirectory}'. " +
            "This test requires a git working tree — CI runs in one by default.");
    }
}
