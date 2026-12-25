// -----------------------------------------------------------------------------
// ArmTemplateInspectorTests.cs
//
// Task 245b — ArmTemplateInspector checks the ARM template H2a deploys:
//   R2 (ADR-020) every OpenAI model deployment is pinned — not `latest`, blank,
//      absent, or an ARM expression;
//   R3 (HANDLER-10 / F16) no `keyVaultReferenceIdentity: 'SystemAssigned'`.
// The real compiled infrastructure/bicep/customer.json passes; each rule has a
// negative case built from the shapes `az bicep build` emits.
// -----------------------------------------------------------------------------

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;
using Sprk.Provisioning.ControlPlane.Handlers.BicepInfraDeploy;
using Sprk.Provisioning.ControlPlane.Handlers.RuntimeReferences;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class ArmTemplateInspectorTests
{
    private static BicepTemplateInspectionResult Inspect(string json) =>
        new ArmTemplateInspector(NullLogger<ArmTemplateInspector>.Instance).Inspect(new BicepDeployRequest(
            CustomerId: "acme",
            TenantId: "00000000-1111-2222-3333-444444444444",
            SubscriptionId: "22222222-3333-4444-5555-666666666666",
            TenancyModel: "Model2",
            Template: new ResolvedArmTemplate("customer", "customer-arm-1.json", json, "v"),
            EnvironmentName: "prod",
            Location: "westus2",
            SignalREnabled: false));

    // The shape openai.bicep's `deployments` module parameter compiles to (nested template default value).
    private static string Descriptor(string versionMember) =>
        "{\"resources\":[{\"properties\":{\"template\":{\"parameters\":{\"deployments\":{\"defaultValue\":" +
        "[{\"name\":\"gpt-4o\",\"model\":\"gpt-4o\"" + versionMember + ",\"capacity\":10}]}}}}}]}";

    [Fact]
    public void Inspect_TheCompiledCustomerTemplate_IsClean()
    {
        var json = File.ReadAllText(Path.Combine(RepoRoot(), "infrastructure", "bicep", "customer.json"));

        var result = Inspect(json);

        result.HasUnpinnedModelDeployment.Should().BeFalse(result.UnpinnedModelReference);
        result.HasInvalidKvRefIdentity.Should().BeFalse(result.KvRefIdentityReference);
        result.MissingRequiredOutputs.Should().BeEmpty("customer.json must declare every output H2a requires (R4)");
    }

    [Fact]
    public void Inspect_TemplateMissingRequiredOutputs_FailsR4_NamingThem()
    {
        var declared = ArmDeploymentRunner.RequiredOutputNames.Where(n => n is not ("contentSafetyEndpoint" or "redisEndpoint" or "storagePrimaryEndpoint"))
            .Select(n => $"\"{n}\":{{\"type\":\"string\",\"value\":\"x\"}}");
        var json = "{\"resources\":[],\"outputs\":{" + string.Join(",", declared) + "}}";

        Inspect(json).MissingRequiredOutputs.Should().Equal("redisEndpoint", "contentSafetyEndpoint", "storagePrimaryEndpoint");
        Inspect("""{"resources":[]}""").MissingRequiredOutputs.Should().Equal(ArmDeploymentRunner.RequiredOutputNames,
            "a template with no outputs object declares none of them");
    }

    /// <summary>
    /// R4's list must match what the runner maps: every output <c>ArmDeploymentRunner</c> reads with <c>ReadString</c>
    /// is required by H2a, except <c>resourceGroupName</c> (it has a fallback). A new output added to MapOutputs and to
    /// H2a's check but not to <see cref="ArmDeploymentRunner.RequiredOutputNames"/> fails here.
    /// </summary>
    [Fact]
    public void RequiredOutputNames_AreExactlyTheStringOutputsTheRunnerMaps()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "server", "services", "Sprk.Provisioning.ControlPlane.Core",
            "Handlers", "BicepInfraDeploy", "ArmDeploymentRunner.cs"));
        var mapped = System.Text.RegularExpressions.Regex.Matches(source, @"ReadString\(root, ""([A-Za-z]+)""\)")
            .Select(m => m.Groups[1].Value)
            .Where(n => n != "resourceGroupName")
            .Where(n => n != "signalrHostName")   // ISS-022: optional - customer.bicep emits '' unless signalrEnabled; H2a requires it only when SignalR deployed
                                                  // eBilling (#2232 / #1915): the one required BOOL output - a template without it would deploy no eBilling while
                                                  // the run asked for it. (signalrEnabled predates the rule and stays optional.)
            .Concat(System.Text.RegularExpressions.Regex.Matches(source, @"ReadBool\(root, ""([A-Za-z]+)""\)")
                .Select(m => m.Groups[1].Value)
                .Where(n => n != "signalrEnabled"))
            .Distinct();

        mapped.Should().BeEquivalentTo(ArmDeploymentRunner.RequiredOutputNames);
    }

    [Theory]
    [InlineData(",\"version\":\"latest\"")]
    [InlineData(",\"version\":\"  \"")]
    [InlineData(",\"version\":\"[parameters('gpt4oVersion')]\"")]
    [InlineData("")]   // no version member at all
    public void Inspect_UnpinnedModelDescriptor_FailsR2(string versionMember)
    {
        var result = Inspect(Descriptor(versionMember));

        result.HasUnpinnedModelDeployment.Should().BeTrue();
        result.UnpinnedModelReference.Should().Contain("gpt-4o");
    }

    [Fact]
    public void Inspect_PinnedModelDescriptor_PassesR2()
        => Inspect(Descriptor(",\"version\":\"2024-11-20\"")).HasUnpinnedModelDeployment.Should().BeFalse();

    [Fact]
    public void Inspect_DeploymentResourceWithoutModelVersion_FailsR2()
    {
        const string json = """
            {"resources":[{"type":"Microsoft.CognitiveServices/accounts/deployments","name":"acct/gpt-4o",
              "properties":{"model":{"format":"OpenAI","name":"gpt-4o"}}}]}
            """;

        var result = Inspect(json);

        result.HasUnpinnedModelDeployment.Should().BeTrue();
        result.UnpinnedModelReference.Should().Contain("no properties.model.version");
    }

    [Fact]
    public void Inspect_SystemAssignedKeyVaultReferenceIdentity_FailsR3()
    {
        const string json = """{"resources":[{"type":"Microsoft.Web/sites","properties":{"keyVaultReferenceIdentity":"SystemAssigned"}}]}""";

        var result = Inspect(json);

        result.HasInvalidKvRefIdentity.Should().BeTrue();
        result.KvRefIdentityReference.Should().Contain("SystemAssigned");
    }

    [Fact]
    public void Inspect_MalformedTemplate_Throws()
    {
        var act = () => Inspect("{ not json");

        act.Should().Throw<JsonException>();
    }

    /// <summary>
    /// Task 225b: ARM rejects a deployment parameter the template does not declare. Every key
    /// <see cref="ArmDeploymentRunner.BuildParametersPayload"/> can send (optional ones populated) must be a
    /// parameter of the real compiled <c>customer.json</c> — the check that would have caught a runner still
    /// sending a parameter the template dropped (e.g. the retired <c>requireSecretFreeIdentity</c>).
    /// </summary>
    [Fact]
    public void RealCustomerTemplate_DeclaresEveryParameterTheRunnerSends()
    {
        using var template = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infrastructure", "bicep", "customer.json")));
        var declared = template.RootElement.GetProperty("parameters").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

        var request = new BicepDeployRequest(
            CustomerId: "acme",
            TenantId: "00000000-1111-2222-3333-444444444444",
            SubscriptionId: "22222222-3333-4444-5555-666666666666",
            TenancyModel: "Model1",   // task 249: the superset — Model 1 also carries controlPlaneUamiPrincipalId
            Template: new ResolvedArmTemplate("customer", "customer-arm.json", "{}", "v1"),
            EnvironmentName: "prod",
            Location: "westus2",
            SignalREnabled: true,
            OpenAiLocation: "westus3",
            ExistingAppSettings: new Dictionary<string, string> { ["Some__Setting"] = "x" });
        using var payload = JsonDocument.Parse(ArmDeploymentRunner.BuildParametersPayload(request, "7d1f0c3e-2b6a-4c55-9e1d-3a8b5c6d7e8f").ToString());
        var sent = payload.RootElement.EnumerateObject().Select(p => p.Name).ToList();

        sent.Should().NotBeEmpty();
        sent.Should().OnlyContain(name => declared.Contains(name),
            "every parameter the runner sends must be declared by customer.json, or ARM rejects the deployment");
    }

    /// <summary>
    /// #4645: an upgrade keeps the existing app settings. Their values reach the site through a secure parameter in every
    /// template on the way, and nothing else refers to it: no output, no other resource, no tag.
    /// </summary>
    [Fact]
    public void RealCustomerTemplate_ExistingAppSettings_AreSecureAllTheWay_AndReachOnlyTheSitesOwnSettings()
    {
        using var template = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infrastructure", "bicep", "customer.json")));
        const string name = ArmDeploymentRunner.ExistingAppSettingsParameter;
        var root = template.RootElement;
        var module = BffAppModule(root);
        var inner = module.GetProperty("properties").GetProperty("template");

        root.GetProperty("parameters").GetProperty(name).GetProperty("type").GetString().Should().Be("secureObject");
        inner.GetProperty("parameters").GetProperty(name).GetProperty("type").GetString().Should().Be("secureObject");
        module.GetProperty("properties").GetProperty("expressionEvaluationOptions").GetProperty("scope").GetString()
            .Should().Be("inner", "an outer scope would write the values into the deployment history");
        module.GetProperty("properties").GetProperty("parameters").GetProperty(name).GetProperty("value").GetString()
            .Should().Be($"[parameters('{name}')]");

        var references = Strings(root, "$").Where(s => s.Value.Contains($"parameters('{name}')", StringComparison.Ordinal)).ToList();
        references.Should().HaveCount(4, "the module's parameter, and the count, name and value of the site's app settings");
        references.Should().NotContain(r => r.Path.Contains(".outputs", StringComparison.Ordinal));
        references.Where(r => !r.Path.EndsWith($".parameters.{name}.value", StringComparison.Ordinal))
            .Should().HaveCount(3).And.OnlyContain(r => r.Path.Contains(".siteConfig.", StringComparison.Ordinal)
                && r.Value.Contains($"union(parameters('{name}'), parameters('appSettings'))", StringComparison.Ordinal),
                "the later argument of union wins, so the template's own names do");
    }

    /// <summary>
    /// #4645: where both have a name, the template's value wins, which is right for infrastructure and wrong for a feature
    /// switch (an upgrade never turns one on or off). Redis__Enabled is infrastructure: every stamp has its own cache, and the
    /// BFF needs it. Another on/off name must be decided here first.
    /// </summary>
    [Fact]
    public void RealCustomerTemplate_SetsNoFeatureSwitch_AndLeavesTheSlotStickyNamesAlone()
    {
        var json = File.ReadAllText(Path.Combine(RepoRoot(), "infrastructure", "bicep", "customer.json"));
        using var template = JsonDocument.Parse(json);

        BffAppModule(template.RootElement).GetProperty("properties").GetProperty("parameters").GetProperty("appSettings").GetProperty("value")
            .EnumerateObject()
            .Where(p => p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
                || (p.Value.ValueKind == JsonValueKind.String && bool.TryParse(p.Value.GetString(), out _)))
            .Select(p => p.Name).Should().Equal("Redis__Enabled");
        json.Should().NotContain("slotConfigNames", "a template that set the sticky names would replace the site's own list");
        json.Should().NotContain("sites/config", "a separate app-settings resource would replace the set the site was deployed with");
    }

    [Theory]
    [InlineData("""{"resources":[]}""")]
    [InlineData("""{"parameters":{"existingAppSettings":{"type":"object"}},"resources":[]}""")]
    public void Inspect_ATemplateWithoutTheSecureParameter_IsNamed_OnlyWhenTheRequestSendsSettings(string json)
    {
        var request = new BicepDeployRequest("acme", "t", "s", "Model2", new ResolvedArmTemplate("customer", "customer-arm.json", json, "v1"),
            "prod", "westus2", SignalREnabled: false);
        var inspector = new ArmTemplateInspector(NullLogger<ArmTemplateInspector>.Instance);

        inspector.Inspect(request).MissingParameters.Should().BeNullOrEmpty();
        inspector.Inspect(request with { ExistingAppSettings = new Dictionary<string, string> { ["A"] = "x" } })
            .MissingParameters.Should().Equal("existingAppSettings");
    }

    /// <summary>The nested deployment that creates the BFF App Service: the one given <c>appSettings</c>.</summary>
    private static JsonElement BffAppModule(JsonElement root) => root.GetProperty("resources").EnumerateArray().Single(r =>
        r.TryGetProperty("properties", out var p) && p.TryGetProperty("parameters", out var ps) && ps.TryGetProperty("appSettings", out _));

    private static IEnumerable<(string Path, string Value)> Strings(JsonElement element, string path) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Strings(p.Value, $"{path}.{p.Name}")),
        JsonValueKind.Array => element.EnumerateArray().SelectMany((e, i) => Strings(e, $"{path}[{i}]")),
        JsonValueKind.String => [(path, element.GetString()!)],
        _ => [],
    };

    /// <summary>
    /// Task 247: H0 checks quota and model availability against <see cref="PinnedModelCatalog"/>, and H12c writes its
    /// rows from it — so it must be exactly what customer.json deploys. Compares every deployment (name, model,
    /// version, SKU, capacity) in both directions, and the OpenAI region default. customer.bicep passes no
    /// <c>deployments</c> to the openai module, so the module's compiled default is what ARM creates.
    /// </summary>
    [Fact]
    public void PinnedModelCatalog_MatchesTheCompiledCustomerTemplate()
    {
        using var template = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infrastructure", "bicep", "customer.json")));
        var root = template.RootElement;

        var openAiModule = root.GetProperty("resources").EnumerateArray().Single(r =>
            r.TryGetProperty("properties", out var p) && p.TryGetProperty("template", out var t)
            && t.TryGetProperty("parameters", out var ps) && ps.TryGetProperty("deployments", out _)
            && ps.TryGetProperty("openAiName", out _));
        openAiModule.GetProperty("properties").GetProperty("parameters").TryGetProperty("deployments", out _)
            .Should().BeFalse("customer.bicep must not override the module's deployment set — PinnedModelCatalog mirrors the default");

        var templateDeployments = openAiModule.GetProperty("properties").GetProperty("template").GetProperty("parameters")
            .GetProperty("deployments").GetProperty("defaultValue").EnumerateArray()
            .Select(d => (
                Name: d.GetProperty("name").GetString(),
                Model: d.GetProperty("model").GetString(),
                Version: d.GetProperty("version").GetString(),
                Sku: d.GetProperty("sku").GetString(),
                Capacity: d.GetProperty("capacity").GetInt32()))
            .ToList();
        var catalogDeployments = PinnedModelCatalog.Deployments
            .Select(d => (Name: (string?)d.Name, Model: (string?)d.ModelId, Version: (string?)d.Version, Sku: (string?)d.Sku, d.Capacity))
            .ToList();

        catalogDeployments.Should().BeEquivalentTo(templateDeployments,
            "PinnedModelCatalog.Deployments and openai.bicep's `deployments` default must list the same deployments");
        PinnedModelCatalog.Deployments.Should().OnlyContain(d => d.QuotaName.StartsWith($"OpenAI.{d.Sku}.", StringComparison.Ordinal),
            "H0 checks quota by QuotaName — a SKU change must change the quota name with it");
        root.GetProperty("parameters").GetProperty("openAiLocation").GetProperty("defaultValue").GetString()
            .Should().Be(PinnedModelCatalog.DefaultOpenAiLocation);
    }

    /// <summary>
    /// eBilling lockstep: H0 checks DataZoneStandard quota for PinnedModelCatalog.ContentUnderstandingDeployments in
    /// DefaultContentUnderstandingLocation, so both must be exactly what customer.json deploys (content-understanding
    /// module's <c>deployments</c> default; customer.bicep's <c>contentUnderstandingLocation</c> default). H12a's
    /// defaults PATCH maps the analyzers' model names to those same deployment names.
    /// </summary>
    [Fact]
    public void ContentUnderstandingDeployments_MatchTheCompiledCustomerTemplate()
    {
        using var template = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infrastructure", "bicep", "customer.json")));
        var root = template.RootElement;

        var cuModule = root.GetProperty("resources").EnumerateArray().Single(r =>
            r.TryGetProperty("properties", out var p) && p.TryGetProperty("template", out var t)
            && t.TryGetProperty("parameters", out var ps) && ps.TryGetProperty("deployments", out _)
            && ps.TryGetProperty("contentUnderstandingName", out _));
        cuModule.GetProperty("properties").GetProperty("parameters").TryGetProperty("deployments", out _)
            .Should().BeFalse("customer.bicep must not override the module's deployment set — PinnedModelCatalog mirrors the default");

        var templateDeployments = cuModule.GetProperty("properties").GetProperty("template").GetProperty("parameters")
            .GetProperty("deployments").GetProperty("defaultValue").EnumerateArray()
            .Select(d => (
                Name: d.GetProperty("name").GetString(),
                Model: d.GetProperty("model").GetString(),
                Version: d.GetProperty("version").GetString(),
                Sku: d.GetProperty("sku").GetString(),
                Capacity: d.GetProperty("capacity").GetInt32()))
            .ToList();
        var catalogDeployments = PinnedModelCatalog.ContentUnderstandingDeployments
            .Select(d => (Name: (string?)d.Name, Model: (string?)d.ModelId, Version: (string?)d.Version, Sku: (string?)d.Sku, d.Capacity))
            .ToList();

        catalogDeployments.Should().BeEquivalentTo(templateDeployments,
            "PinnedModelCatalog.ContentUnderstandingDeployments and content-understanding.bicep's `deployments` default must list the same deployments");
        PinnedModelCatalog.ContentUnderstandingDeployments.Should().OnlyContain(
            d => d.QuotaName == $"OpenAI.{d.Sku}.{d.ModelId}",
            "H0 checks quota by QuotaName — a SKU or model change must change the quota name with it");
        root.GetProperty("parameters").GetProperty("contentUnderstandingLocation").GetProperty("defaultValue").GetString()
            .Should().Be(PinnedModelCatalog.DefaultContentUnderstandingLocation);

        using var defaults = JsonDocument.Parse(RestApiContentUnderstandingAnalyzerDeployer.DefaultsBody);
        defaults.RootElement.GetProperty("modelDeployments").EnumerateObject().Select(p => p.Value.GetString()).Distinct()
            .Should().BeEquivalentTo(PinnedModelCatalog.ContentUnderstandingDeployments.Select(d => d.Name),
                "H12a's defaults PATCH must point at the deployments the template creates");

        // Every embedded analyzer resolves its models through the defaults: each name it states must be a key there.
        var defaultKeys = defaults.RootElement.GetProperty("modelDeployments").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        ContentUnderstandingAnalyzerSet.Embedded.Should().NotBeEmpty();
        foreach (var analyzer in ContentUnderstandingAnalyzerSet.Embedded)
        {
            using var analyzerJson = JsonDocument.Parse(analyzer.Json);
            var models = analyzerJson.RootElement.GetProperty("models");
            foreach (var role in new[] { "completion", "embedding" })
            {
                models.TryGetProperty(role, out var model).Should().BeTrue($"analyzer '{analyzer.AnalyzerId}' states models.{role}");
                defaultKeys.Should().Contain(model.GetString()!,
                    $"analyzer '{analyzer.AnalyzerId}' models.{role} must be a key of the defaults' modelDeployments");
            }
        }
    }

    /// <summary>
    /// Owner rule (2026-12-01): prompts are processed inside the US data zone, so the eBilling Content Understanding
    /// model deployments use the SAME SKU as the stamp's OpenAI deployments (<c>DataZoneStandard</c>), not
    /// <c>GlobalStandard</c>. Asserted on the compiled customer.json (both modules' <c>deployments</c> defaults) and on
    /// PinnedModelCatalog (both lists), so neither side can drift to another SKU without this failing.
    /// </summary>
    [Fact]
    public void ContentUnderstandingDeployments_UseTheSameDataZoneSkuAsTheStampOpenAiDeployments()
    {
        using var template = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infrastructure", "bicep", "customer.json")));
        var modules = template.RootElement.GetProperty("resources").EnumerateArray().ToList();

        List<string?> DefaultSkus(string moduleNameParameter) => modules.Single(r =>
                r.TryGetProperty("properties", out var p) && p.TryGetProperty("template", out var t)
                && t.TryGetProperty("parameters", out var ps) && ps.TryGetProperty("deployments", out _)
                && ps.TryGetProperty(moduleNameParameter, out _))
            .GetProperty("properties").GetProperty("template").GetProperty("parameters")
            .GetProperty("deployments").GetProperty("defaultValue").EnumerateArray()
            .Select(d => d.GetProperty("sku").GetString()).ToList();

        var openAiSkus = DefaultSkus("openAiName").Distinct().ToList();
        var cuSkus = DefaultSkus("contentUnderstandingName");

        openAiSkus.Should().ContainSingle("the stamp's OpenAI deployments share one SKU").Which.Should().Be("DataZoneStandard");
        cuSkus.Should().NotBeEmpty();
        cuSkus.Should().OnlyContain(s => s == openAiSkus[0],
            "content-understanding.bicep deployments must use the stamp OpenAI data-zone SKU (US data zone), not GlobalStandard");

        PinnedModelCatalog.ContentUnderstandingDeployments.Should().NotBeEmpty();
        PinnedModelCatalog.ContentUnderstandingDeployments.Should().OnlyContain(
            d => d.Sku == PinnedModelCatalog.Deployments[0].Sku,
            "H0's Content Understanding quota check must use the same SKU as the OpenAI deployments");
        PinnedModelCatalog.Deployments.Should().OnlyContain(d => d.Sku == openAiSkus[0]);
        PinnedModelCatalog.ContentUnderstandingRequestedTpmByQuotaName.Keys.Should().BeEquivalentTo(
            new[] { "OpenAI.DataZoneStandard.gpt-5.2", "OpenAI.DataZoneStandard.text-embedding-3-large" });
    }

    /// <summary>
    /// T186 L21: H2a verifies T1 (keyVaultReferenceIdentity == the stamp UAMI on both slots) right after the deploy, before
    /// H4 runs — so the template itself must set it. R3 only rejects an explicit 'SystemAssigned'; an ABSENT property also
    /// leaves App Service on 'SystemAssigned', which quarantined the first live run. Every site and slot the compiled
    /// customer.json creates (module templates included) must bind it to the UAMI parameter.
    /// </summary>
    [Fact]
    public void RealCustomerTemplate_EverySiteAndSlot_SetsKeyVaultReferenceIdentityToTheUami()
    {
        using var template = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infrastructure", "bicep", "customer.json")));
        var sites = new List<JsonElement>();
        CollectResources(template.RootElement, sites, "Microsoft.Web/sites", "Microsoft.Web/sites/slots");

        sites.Should().HaveCountGreaterThanOrEqualTo(2, "customer.json creates the BFF site and its staging slot");
        foreach (var site in sites)
        {
            var properties = site.GetProperty("properties");
            properties.TryGetProperty("keyVaultReferenceIdentity", out var kvRefIdentity).Should().BeTrue(
                $"{site.GetProperty("type").GetString()} must set keyVaultReferenceIdentity at creation (T1; T186 L21)");
            kvRefIdentity.GetString().Should().Be("[parameters('userAssignedIdentityResourceId')]");
        }
    }

    private static void CollectResources(JsonElement element, List<JsonElement> found, params string[] types)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                && types.Contains(type.GetString(), StringComparer.OrdinalIgnoreCase)
                && element.TryGetProperty("properties", out _))
            {
                found.Add(element);
            }
            foreach (var property in element.EnumerateObject()) CollectResources(property.Value, found, types);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray()) CollectResources(item, found, types);
        }
    }

    private static string RepoRoot()
    {
        // A worktree's .git is a FILE; a regular checkout's is a directory (parity with RunContextContractTests).
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var gitMarker = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(gitMarker) || File.Exists(gitMarker)) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException($"Could not locate the repo root walking up from '{AppContext.BaseDirectory}'.");
    }
}
