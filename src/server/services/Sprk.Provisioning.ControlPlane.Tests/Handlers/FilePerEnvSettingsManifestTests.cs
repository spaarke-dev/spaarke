// -----------------------------------------------------------------------------
// FilePerEnvSettingsManifestTests.cs
//
// Task 205c / punch row A39 — unit tests for FilePerEnvSettingsManifest
// exercising the REAL embedded scripts/canonical-secret-catalog/manifest.yaml
// content (same pattern as FileKvSecretManifestTests for the sibling
// `secrets:` section) — not a hand-rolled fixture — so drift between the
// shipped manifest.yaml and the auth-v4 §10.2 live-contract 8-entry set is
// caught here, not silently at BFF boot time.
//
// COVERAGE (POML acceptance-criteria mapping):
//   T1  ReadAsync against the real embedded manifest.yaml succeeds.
//   T2  All 8 §10.2 entries are present with the expected sourcing shape.
//   T3  Zero required=false among the 8 §10.2 entries (SF-18 sweep).
//   T4  Exactly ONE Credentials__Order__* entry (Order__0) — no Order__1+.
//   T5  Graph__Credentials__Order__0 literal value is EXACTLY
//       "ManagedIdentityFederated".
//   T6  Graph__Credentials__RequireSecretFreeIdentity literal value is
//       EXACTLY "true".
//   T7  ManagedIdentity__ClientId sources uami_client_id (NOT an object-id-
//       shaped key) — SF-2 identifier-swap guard at the manifest level.
//   T8  The 3 ServiceBus FQNS entries (4/5/6) all source the SAME parameter
//       key (source-dedup convention) and are FromHandlerOutput, never a
//       literal (a literal would hardcode a namespace name across every
//       customer stamp).
// -----------------------------------------------------------------------------

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Models;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class FilePerEnvSettingsManifestTests
{
    private static FilePerEnvSettingsManifest NewManifest()
        => new(NullLogger<FilePerEnvSettingsManifest>.Instance);

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_ReturnsPopulatedSuccess()
    {
        var manifest = NewManifest();

        var result = await manifest.ReadAsync(CancellationToken.None);

        var success = result.Should().BeOfType<PerEnvSettingsManifestReadResult.Success>().Subject;
        success.Entries.Should().NotBeEmpty();
        success.Entries.Count.Should().BeGreaterThanOrEqualTo(15,
            "task 201 shipped 8 per_env_settings entries; task 205c / A39 added 7 more " +
            "(entry 3 already existed) — a smaller count would indicate a parse regression");
    }

    [Theory]
    [InlineData("AzureAd__Instance")]                // IDW10106 on every request, /healthz included
    [InlineData("CosmosPersistence__DatabaseName")]  // four AI/workspace services throw on first resolve
    public async Task T186_L50_TemplateDefaultTheBffCannotRunWithout_IsWrittenByH4bWithTheTemplateValue(string key)
    {
        // T186 L50 — the BFF artifact ships no appsettings.json (appsettings.template.json is
        // CopyToPublishDirectory=Never), so a template literal reaches a stamp only if H4b writes it.
        // On ACME the staging BFF answered HTTP 500 to all 120 H9 probes for want of these two.
        var success = (PerEnvSettingsManifestReadResult.Success)await NewManifest().ReadAsync(CancellationToken.None);
        var entry = success.Entries.SingleOrDefault(e => e.Key == key);

        entry.Should().NotBeNull($"H4b must write {key}: the BFF cannot run without it and no appsettings.json ships");
        entry!.PerEnvSource.Should().Be(PerEnvSettingSource.Literal);
        entry.LiteralValue.Should().Be(ReadTemplateValue(key), "the stamp value stays the BFF template's default");
    }

    private static string ReadTemplateValue(string key)
    {
        var path = Path.Combine("src", "server", "api", "Sprk.Bff.Api", "appsettings.template.json");
        string? file = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && file is null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, path);
            file = File.Exists(candidate) ? candidate : null;
        }
        file.Should().NotBeNull($"{path} is found by walking up from the test output");

        // The template carries unquoted #{TOKEN}# placeholders; quote them so it parses.
        var text = System.Text.RegularExpressions.Regex.Replace(
            File.ReadAllText(file!), @":\s*#\{[A-Za-z0-9_]+\}#", ": \"#{TOKEN}#\"");
        using var doc = System.Text.Json.JsonDocument.Parse(text, new System.Text.Json.JsonDocumentOptions
        {
            CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        var node = doc.RootElement;
        foreach (var part in key.Split("__"))
        {
            node.TryGetProperty(part, out node).Should().BeTrue($"the template defines {key}");
        }
        return node.GetString()!;
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_EveryNonLiteralSourceResolvesThroughTheCatalog()
    {
        // Task 245a: each non-literal per_env_source must name a source H4b can resolve
        // (a typed InterStepState output or an intake value) — not a run-parameter key nothing writes.
        var success = (PerEnvSettingsManifestReadResult.Success)await NewManifest().ReadAsync(CancellationToken.None);

        success.Entries.Where(e => e.PerEnvSource != PerEnvSettingSource.Literal)
            .Should().OnlyContain(e => PerEnvSourceCatalog.BySourceKey.ContainsKey(e.ParameterKey!));
    }

    [Theory]
    [InlineData("from-h2a-output:not_a_source")]          // unknown source key
    [InlineData("from-h0-parameter:tenant_id")]           // known key, wrong origin (H0 produces nothing)
    [InlineData("from-h8-output:container_type_id")]      // known key, wrong origin (an intake value)
    public void Parse_PerEnvSourceNotInCatalog_FailsTheRead(string perEnvSource)
    {
        var yaml = $$"""
            per_env_settings:
              - key: 'Some__Setting'
                per_env_source: '{{perEnvSource}}'
                iOptionsModule: 'SomeModule'
                required: true
            """;

        var result = NewManifest().Parse(yaml);

        result.Should().BeOfType<PerEnvSettingsManifestReadResult.Failure>()
            .Which.Diagnostic.Should().Contain(perEnvSource);
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_ContainsAllEightSection102Entries()
    {
        var manifest = NewManifest();
        var result = await manifest.ReadAsync(CancellationToken.None);
        var entries = ((PerEnvSettingsManifestReadResult.Success)result).Entries;

        var expectedKeys = new[]
        {
            "Graph__Credentials__Order__0",
            "Graph__Credentials__RequireSecretFreeIdentity",
            "ManagedIdentity__ClientId",
            "ServiceBus__FullyQualifiedNamespace",
            "Membership__EventPublisher__ServiceBusNamespace",
            "Membership__JunctionUpdater__ServiceBusNamespace",
            "AiSearch__ManagedIdentity__Enabled",
            "AiSafety__ContentSafety__ManagedIdentity__Enabled",
        };

        foreach (var key in expectedKeys)
        {
            entries.Should().Contain(e => e.Key == key, $"auth-v4 §10.2 entry '{key}' must be present");
        }
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_AllEightSection102Entries_RequiredTrue()
    {
        var manifest = NewManifest();
        var result = await manifest.ReadAsync(CancellationToken.None);
        var entries = ((PerEnvSettingsManifestReadResult.Success)result).Entries;

        var section102Keys = new HashSet<string>(StringComparer.Ordinal)
        {
            "Graph__Credentials__Order__0",
            "Graph__Credentials__RequireSecretFreeIdentity",
            "ManagedIdentity__ClientId",
            "ServiceBus__FullyQualifiedNamespace",
            "Membership__EventPublisher__ServiceBusNamespace",
            "Membership__JunctionUpdater__ServiceBusNamespace",
            "AiSearch__ManagedIdentity__Enabled",
            "AiSafety__ContentSafety__ManagedIdentity__Enabled",
        };

        var section102Entries = entries.Where(e => section102Keys.Contains(e.Key)).ToList();
        section102Entries.Should().HaveCount(8, "all 8 auth-v4 §10.2 entries must be present exactly once");
        section102Entries.Should().OnlyContain(e => e.Required,
            "H4b:286 silently skips missing optional entries -- SF-18 forbids required=false " +
            "on any of the 8 §10.2 live-contract entries");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_ExactlyOneCredentialsOrderEntry()
    {
        var manifest = NewManifest();
        var result = await manifest.ReadAsync(CancellationToken.None);
        var entries = ((PerEnvSettingsManifestReadResult.Success)result).Entries;

        var orderEntries = entries.Where(e => e.Key.StartsWith("Graph__Credentials__Order__", StringComparison.Ordinal)).ToList();

        orderEntries.Should().ContainSingle(
            "the ordered credential selector fails opaquely if any non-MI-FIC provider is " +
            "listed alongside RequireSecretFreeIdentity=true -- Order__0 must be the ONLY entry");
        orderEntries[0].Key.Should().Be("Graph__Credentials__Order__0");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_CredentialOrderZero_IsManagedIdentityFederatedLiteral()
    {
        var manifest = NewManifest();
        var result = await manifest.ReadAsync(CancellationToken.None);
        var entries = ((PerEnvSettingsManifestReadResult.Success)result).Entries;

        var order0 = entries.Single(e => e.Key == "Graph__Credentials__Order__0");

        order0.PerEnvSource.Should().Be(PerEnvSettingSource.Literal);
        order0.LiteralValue.Should().Be("ManagedIdentityFederated");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_RequireSecretFreeIdentity_IsTrueLiteral()
    {
        var manifest = NewManifest();
        var result = await manifest.ReadAsync(CancellationToken.None);
        var entries = ((PerEnvSettingsManifestReadResult.Success)result).Entries;

        var flag = entries.Single(e => e.Key == "Graph__Credentials__RequireSecretFreeIdentity");

        flag.PerEnvSource.Should().Be(PerEnvSettingSource.Literal);
        flag.LiteralValue.Should().Be("true");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_ManagedIdentityClientId_SourcesUamiClientId_Sf2Guard()
    {
        var manifest = NewManifest();
        var result = await manifest.ReadAsync(CancellationToken.None);
        var entries = ((PerEnvSettingsManifestReadResult.Success)result).Entries;

        var entry = entries.Single(e => e.Key == "ManagedIdentity__ClientId");

        entry.PerEnvSource.Should().Be(PerEnvSettingSource.FromHandlerOutput);
        // SF-2 identifier-swap trap: MUST be the clientId source (uami_client_id,
        // backed by InterStepState.MiClientId), NEVER an object-id-shaped source
        // (which would be InterStepState.MiObjectId -- the RBAC principalId).
        entry.ParameterKey.Should().Be("uami_client_id");
        entry.ParameterKey.Should().NotContain("object",
            "MiObjectId (principalId) is for RBAC assignments only -- sourcing it here " +
            "creates successfully and fails only at token exchange with AADSTS700213");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_CustomerId_IsRequiredAndSourcedFromTheRunCustomerId()
    {
        // T238 (D-14, INCOMING-CUSTOMER-RUNTIME-IDENTITY §1.1–§1.2): H4b writes Customer__Id on both slots,
        // and a stamp without it is a provisioning failure — so the entry must be required.
        var manifest = NewManifest();
        var result = await manifest.ReadAsync(CancellationToken.None);
        var entries = ((PerEnvSettingsManifestReadResult.Success)result).Entries;

        var entry = entries.Single(e => e.Key == "Customer__Id");

        entry.Required.Should().BeTrue();
        entry.ParameterKey.Should().Be("customer_id");
        PerEnvSourceCatalog.BySourceKey["customer_id"].Resolve(
            new ProvisioningRun { RunId = "r", CustomerId = "acme", EnvironmentId = "e", TenancyModel = "Model2", Profile = "p" })
            .Should().Be("acme", "the value is the run's customerId");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_CustomerBusinessUnitId_IsRequiredAndSourcedFromH10()
    {
        // R3 073 / ADR-028 A9: the BFF's registration route answers 500 registration_owner_unconfigured without
        // ExternalAccess__CustomerBusinessUnitId, so every stamp needs it and H10 (which creates the unit) is its producer.
        var entries = ((PerEnvSettingsManifestReadResult.Success)await NewManifest().ReadAsync(CancellationToken.None)).Entries;

        var entry = entries.Single(e => e.Key == "ExternalAccess__CustomerBusinessUnitId");

        entry.Required.Should().BeTrue();
        entry.Indexed.Should().BeFalse();
        entry.PerEnvSource.Should().Be(PerEnvSettingSource.FromHandlerOutput);
        entry.ParameterKey.Should().Be("customer_business_unit_id");
        PerEnvSourceCatalog.BySourceKey["customer_business_unit_id"].ProducerHandlerId.Should().Be("H10");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_SessionFileStoreBlobEndpoint_IsRequiredAndSourcedFromH2a()
    {
        // T186 follow-up: without SessionFileStore__BlobEndpoint the stamp BFF's chat session-file store is
        // StoreDisabled (uploads refused); the value is H2a's storagePrimaryEndpoint output.
        var entries = ((PerEnvSettingsManifestReadResult.Success)await NewManifest().ReadAsync(CancellationToken.None)).Entries;

        var entry = entries.Single(e => e.Key == "SessionFileStore__BlobEndpoint");

        entry.Required.Should().BeTrue();
        entry.Indexed.Should().BeFalse();
        entry.PerEnvSource.Should().Be(PerEnvSettingSource.FromHandlerOutput);
        entry.ParameterKey.Should().Be("storage_blob_endpoint");
        PerEnvSourceCatalog.BySourceKey["storage_blob_endpoint"].ProducerHandlerId.Should().Be("H2a");
        entries.Should().NotContain(e => e.Key == "SessionFileStore__ContainerName",
            "the container is not written: the BFF default (ai-chunks) is the container every stamp creates");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_WorkforceTenants_IsARequiredIndexedListFromIntake()
    {
        // T255 (INCOMING-141): H4b writes WorkforceIdentity__CustomerTenantIds__N on both slots from intake
        // customerWorkforceTenantIds; an empty list denies every customer employee, so the entry is required.
        var entries = ((PerEnvSettingsManifestReadResult.Success)await NewManifest().ReadAsync(CancellationToken.None)).Entries;

        var entry = entries.Single(e => e.Key == "WorkforceIdentity__CustomerTenantIds");

        entry.Indexed.Should().BeTrue();
        entry.Required.Should().BeTrue();
        entry.ParameterKey.Should().Be("customer_workforce_tenant_ids");
        PerEnvSourceCatalog.BySourceKey["customer_workforce_tenant_ids"].IsList.Should().BeTrue();
        entries.Where(e => e.Key.StartsWith("WorkforceIdentity", StringComparison.OrdinalIgnoreCase))
            .Should().ContainSingle("no scalar WorkforceIdentity__CustomerTenantIds__N entry may sit beside the list");
        entries.Where(e => e.Indexed).Should().OnlyContain(e => PerEnvSourceCatalog.BySourceKey[e.ParameterKey!].IsList);
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_AiSearchAllowedIndexes_IsARequiredIndexedListFromH2b()
    {
        // T186 follow-up (AiSearch allow-list): H4b writes AiSearch__AllowedIndexes__N on both slots from the indexes
        // H2b verified. A customer environment has no sprk_aisearchindex rows, so without it the BFF allow-list is
        // empty and every index-naming call answers 400 INDEX_NOT_ALLOWED — the entry is required.
        var entries = ((PerEnvSettingsManifestReadResult.Success)await NewManifest().ReadAsync(CancellationToken.None)).Entries;

        var entry = entries.Single(e => e.Key == "AiSearch__AllowedIndexes");

        entry.Indexed.Should().BeTrue();
        entry.Required.Should().BeTrue();
        entry.PerEnvSource.Should().Be(PerEnvSettingSource.FromHandlerOutput);
        entry.ParameterKey.Should().Be("ai_search_index_names");
        entry.IOptionsModuleName.Should().Be("AiSearchOptions");
        var source = PerEnvSourceCatalog.BySourceKey["ai_search_index_names"];
        source.IsList.Should().BeTrue();
        source.ProducerHandlerId.Should().Be("H2b");
        entries.Where(e => e.Key.StartsWith("AiSearch__AllowedIndexes", StringComparison.Ordinal))
            .Should().ContainSingle("no scalar AiSearch__AllowedIndexes__N entry may sit beside the list");
    }

    [Theory]
    [InlineData("from-intake-parameter:tenant_id", "true", "true", "is not a list source")]                       // scalar source, indexed
    [InlineData("from-intake-parameter:customer_workforce_tenant_ids", "false", "true", "is not `indexed: true`")]   // list source, not indexed
    [InlineData("from-intake-parameter:customer_workforce_tenant_ids", "true", "false", "must be required")]        // indexed but optional
    public void Parse_IndexedEntryMismatch_FailsTheRead(string perEnvSource, string indexed, string required, string expected)
    {
        var yaml = $$"""
            per_env_settings:
              - key: 'Some__List'
                per_env_source: '{{perEnvSource}}'
                indexed: {{indexed}}
                iOptionsModule: 'SomeModule'
                required: {{required}}
            """;

        var result = NewManifest().Parse(yaml);

        result.Should().BeOfType<PerEnvSettingsManifestReadResult.Failure>()
            .Which.Diagnostic.Should().Contain(expected);
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_ServiceBusFqnsEntries_ShareOneFromHandlerOutputSource()
    {
        var manifest = NewManifest();
        var result = await manifest.ReadAsync(CancellationToken.None);
        var entries = ((PerEnvSettingsManifestReadResult.Success)result).Entries;

        var fqnsKeys = new[]
        {
            "ServiceBus__FullyQualifiedNamespace",
            "Membership__EventPublisher__ServiceBusNamespace",
            "Membership__JunctionUpdater__ServiceBusNamespace",
        };
        var fqnsEntries = entries.Where(e => fqnsKeys.Contains(e.Key)).ToList();

        fqnsEntries.Should().HaveCount(3);
        fqnsEntries.Should().OnlyContain(e => e.PerEnvSource == PerEnvSettingSource.FromHandlerOutput,
            "a literal here would hardcode one namespace name across every customer stamp");
        fqnsEntries.Select(e => e.ParameterKey).Distinct().Should().ContainSingle(
            "all 3 settings share ONE source per the manifest's existing dedup convention " +
            "(mirrors ManagedIdentity__ClientId / Graph__ManagedIdentity__ClientId sharing uami_client_id)");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_AiFlags_AreTrueLiterals()
    {
        var manifest = NewManifest();
        var result = await manifest.ReadAsync(CancellationToken.None);
        var entries = ((PerEnvSettingsManifestReadResult.Success)result).Entries;

        var aiSearch = entries.Single(e => e.Key == "AiSearch__ManagedIdentity__Enabled");
        var aiSafety = entries.Single(e => e.Key == "AiSafety__ContentSafety__ManagedIdentity__Enabled");
        // T243: the BFF's AI master switch — absent, a stamp registers NullTextExtractor and runs with AI off.
        var aiPlatform = entries.Single(e => e.Key == "DocumentIntelligence__Enabled");
        aiPlatform.PerEnvSource.Should().Be(PerEnvSettingSource.Literal);
        aiPlatform.LiteralValue.Should().Be("true");

        aiSearch.PerEnvSource.Should().Be(PerEnvSettingSource.Literal);
        aiSearch.LiteralValue.Should().Be("true");
        aiSafety.PerEnvSource.Should().Be(PerEnvSettingSource.Literal);
        aiSafety.LiteralValue.Should().Be("true");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_EmailDocumentFilingAlignmentWrites_IsAFalseLiteral_NeverOn()
    {
        // word-add-in-r1 task 158 (#3907; provisioning-r1 P2 build decision 8): every stamp starts report-only. The BFF
        // reads EmailDocumentFilingAlignment:WritesEnabled; turning it on is a separate owner go per environment, so the
        // catalog never carries it on.
        var entries = ((PerEnvSettingsManifestReadResult.Success)await NewManifest().ReadAsync(CancellationToken.None)).Entries;

        var alignment = entries.Should().ContainSingle(e => e.Key == "EmailDocumentFilingAlignment__WritesEnabled").Subject;
        alignment.PerEnvSource.Should().Be(PerEnvSettingSource.Literal);
        alignment.LiteralValue.Should().Be("false");
        alignment.Required.Should().BeTrue();
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_CorsAllowedOrigins_AreTheSharedClientSites_AsExactHttpsOrigins()
    {
        // T240a: CorsModule throws at startup outside Development when Cors:AllowedOrigins is empty, so every stamp
        // needs these. They must be exact origins (https, no path, no trailing slash) — CorsModule matches origins
        // exactly and refuses a non-https one at startup, so a malformed literal here would stop every stamp BFF.
        var entries = ((PerEnvSettingsManifestReadResult.Success)await NewManifest().ReadAsync(CancellationToken.None)).Entries;

        var cors = entries.Where(e => e.Key.StartsWith("Cors__AllowedOrigins__", StringComparison.Ordinal)).ToList();

        cors.Select(e => e.Key).Should().Equal("Cors__AllowedOrigins__0", "Cors__AllowedOrigins__1");
        cors.Select(e => e.LiteralValue).Should().Equal("https://addins.spaarke.com", "https://external.spaarke.com");
        foreach (var entry in cors)
        {
            entry.PerEnvSource.Should().Be(PerEnvSettingSource.Literal);
            entry.Required.Should().BeTrue();
            Uri.TryCreate(entry.LiteralValue, UriKind.Absolute, out var uri).Should().BeTrue();
            uri!.Scheme.Should().Be(Uri.UriSchemeHttps);
            uri.GetLeftPart(UriPartial.Authority).Should().Be(entry.LiteralValue, "an origin has no path or trailing slash");
        }
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_TwoConsecutiveCalls_ReturnSameEntryCount()
    {
        var manifest = NewManifest();

        var first = ((PerEnvSettingsManifestReadResult.Success)await manifest.ReadAsync(CancellationToken.None)).Entries;
        var second = ((PerEnvSettingsManifestReadResult.Success)await manifest.ReadAsync(CancellationToken.None)).Entries;

        second.Count.Should().Be(first.Count, "Lazy-cached -- Singleton lifetime contract");
    }

    // ---------- task 253: the Key Vault references (secrets[].app_settings) H4b writes ----------

    [Fact]
    public void Parse_SecretsWithAppSettings_ServesEachAsAKeyVaultReference_SecretsInCanonicalOrder()
    {
        var yaml = """
            secrets:
              - canonical_name: 'TenantId'
                app_settings:
                  - 'AzureAd__TenantId'
                  - 'TENANT_ID'
              - canonical_name: 'BFF-API-ClientSecret'
                app_settings: []
              - canonical_name: 'AzureOpenAI-Endpoint'
                app_settings:
                  - 'AzureOpenAI__Endpoint'
            per_env_settings:
              - key: 'Customer__Id'
                per_env_source: 'from-intake-parameter:customer_id'
                iOptionsModule: 'CustomerModule'
                required: true
            """;

        var result = NewManifest().Parse(yaml);

        result.Should().BeOfType<PerEnvSettingsManifestReadResult.Success>()
            .Which.KeyVaultReferences.Should().Equal(
                new KeyVaultReferenceSetting("AzureOpenAI__Endpoint", "AzureOpenAI-Endpoint"),
                new KeyVaultReferenceSetting("AzureAd__TenantId", "TenantId"),
                new KeyVaultReferenceSetting("TENANT_ID", "TenantId"));
    }

    [Fact]
    public void Parse_OneAppSettingUnderTwoSecrets_FailsTheRead()
    {
        var yaml = """
            secrets:
              - canonical_name: 'BFF-API-ClientId'
                app_settings: ['AzureAd__ClientId']
              - canonical_name: 'Other-ClientId'
                app_settings: ['AzureAd__ClientId']
            """;

        var result = NewManifest().Parse(yaml);

        result.Should().BeOfType<PerEnvSettingsManifestReadResult.Failure>()
            .Which.Diagnostic.Should().Contain("AzureAd__ClientId").And.Contain("BFF-API-ClientId").And.Contain("Other-ClientId");
    }

    [Fact]
    public async Task ReadAsync_RealEmbeddedManifest_CredentialSecretsHaveNoKeyVaultReference()
    {
        // E-3 closure: the two BFF-identity credential secrets are rollback slots only — an app setting referencing
        // either would point the BFF at a soft-deleted (or never-created) secret (provisioning.md "KV credential lifecycle").
        var success = (PerEnvSettingsManifestReadResult.Success)await NewManifest().ReadAsync(CancellationToken.None);

        success.KeyVaultReferences.Should().NotBeEmpty();
        success.KeyVaultReferences.Select(r => r.SecretName)
            .Should().NotContain(new[] { "BFF-API-ClientSecret", "Dataverse-ClientSecret" });
    }
}
