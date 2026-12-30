// -----------------------------------------------------------------------------
// ArmCognitiveServicesTpmProbeTests.cs
//
// L2 CONTROL-PLANE unit tests for ArmCognitiveServicesTpmProbe (task 120,
// Wave G-2). Two layers:
//   1. Evaluate() boundary-case tests — the pure threshold-comparison logic
//      ported from Test-AzureOpenAiTpmHeadroom.ps1 (under / at / over
//      threshold + not-reported), exercised directly with hand-built
//      CognitiveServicesUsageEntry fixtures.
//   2. CheckAsync() end-to-end test — builds a REAL ArmClient against the
//      fake-transport helper (ArmSdkTestFakes, shared with task 121's
//      ArmSubscriptionReadinessProbeTests.cs per CLAUDE.md §11) so the SDK's
//      own request marshaling + STJ deserialization run unmodified; only the
//      HTTP socket is faked. Proves the probe genuinely calls the ARM usage
//      endpoint, not a hard-coded Passed.
//
// ADR-038 alignment: pure C# unit tests. No live Azure, no
// Mock&lt;HttpMessageHandler&gt;, no SDK-client wrapper mock.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers.Preflight;
using Sprk.Provisioning.ControlPlane.Handlers.RuntimeReferences;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class ArmCognitiveServicesTpmProbeTests
{
    private const string Region = "eastus";
    private const string SubscriptionId = "22222222-3333-4444-5555-666666666666";

    private static readonly IReadOnlyDictionary<string, int> SingleModelRequest =
        new Dictionary<string, int> { ["gpt-4o"] = 150 };

    // ---------- Evaluate() boundary cases ----------

    [Fact]
    public void Evaluate_UnderThreshold_PassesWithFitsTrue()
    {
        var usage = new[] { new CognitiveServicesUsageEntry("Standard.gpt-4o", CurrentValue: 100, Limit: 1000) };

        var result = ArmCognitiveServicesTpmProbe.Evaluate(Region, SingleModelRequest, usage);

        result.Passed.Should().BeTrue("observed 100 + requested 150 = 250 <= limit 1000");
        result.Diagnostic.Should().Contain("headroom OK");
    }

    [Fact]
    public void Evaluate_ExactlyAtThreshold_Passes()
    {
        // observed 850 + requested 150 = 1000 == limit 1000 -> fits (per PS script's <= comparison).
        var usage = new[] { new CognitiveServicesUsageEntry("Standard.gpt-4o", CurrentValue: 850, Limit: 1000) };

        var result = ArmCognitiveServicesTpmProbe.Evaluate(Region, SingleModelRequest, usage);

        result.Passed.Should().BeTrue("projected 1000 == limit 1000 is within threshold (<=)");
    }

    [Fact]
    public void Evaluate_OverThreshold_FailsWithShortfallDiagnostic()
    {
        var usage = new[] { new CognitiveServicesUsageEntry("Standard.gpt-4o", CurrentValue: 900, Limit: 1000) };

        var result = ArmCognitiveServicesTpmProbe.Evaluate(Region, SingleModelRequest, usage);

        result.Passed.Should().BeFalse("observed 900 + requested 150 = 1050 > limit 1000");
        result.Diagnostic.Should().Contain("SHORTFALL: 50");
        result.Diagnostic.Should().Contain("INSUFFICIENT");
    }

    [Fact]
    public void Evaluate_ModelNotReported_FailsAsNotReported()
    {
        var usage = new[] { new CognitiveServicesUsageEntry("Standard.gpt-4o-mini", CurrentValue: 10, Limit: 1000) };

        var result = ArmCognitiveServicesTpmProbe.Evaluate(Region, SingleModelRequest, usage);

        result.Passed.Should().BeFalse("gpt-4o-mini must not satisfy a gpt-4o request (anchored suffix match)");
        result.Diagnostic.Should().Contain("NOT REPORTED");
    }

    [Fact]
    public void Evaluate_ModelNotReported_NamesTheRegionHint_NotALiteralPlaceholder()
    {
        var usage = new[] { new CognitiveServicesUsageEntry("Standard.gpt-4o-mini", CurrentValue: 10, Limit: 1000) };

        var result = ArmCognitiveServicesTpmProbe.Evaluate(Region, SingleModelRequest, usage, regionHint: "another test region");

        result.Diagnostic.Should().Contain("Choose another test region or update PinnedModelCatalog");
        result.Diagnostic.Should().NotContain("{regionHint}");
    }

    [Fact]
    public void Evaluate_SuffixMatch_DoesNotConflateGpt4oWithGpt4oMini()
    {
        // gpt-4o-mini's own usage entry should NOT satisfy a 'gpt-4o' request
        // (regression guard for the PS script's anchored-suffix regex).
        var requested = new Dictionary<string, int> { ["gpt-4o"] = 10 };
        var usage = new[] { new CognitiveServicesUsageEntry("Standard.gpt-4o-mini", CurrentValue: 5, Limit: 1000) };

        var result = ArmCognitiveServicesTpmProbe.Evaluate(Region, requested, usage);

        result.Passed.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_MultipleMatchingEntries_SumsCurrentAndTakesMaxLimit()
    {
        // Standard + Provisioned variants both matching 'gpt-4o' -> sum currentValue, max limit.
        var usage = new[]
        {
            new CognitiveServicesUsageEntry("Standard.gpt-4o", CurrentValue: 100, Limit: 500),
            new CognitiveServicesUsageEntry("Provisioned.gpt-4o", CurrentValue: 50, Limit: 1000),
        };

        var result = ArmCognitiveServicesTpmProbe.Evaluate(Region, SingleModelRequest, usage);

        // observed = 100 + 50 = 150; limit = max(500,1000) = 1000; projected = 150+150=300 <= 1000.
        result.Passed.Should().BeTrue();
    }

    // ---------- CheckAsync() end-to-end via real ArmClient + fake transport ----------

    [Fact]
    public async Task CheckAsync_CallsRealArmUsageEndpoint_AndEvaluatesResponse()
    {
        var handler = ArmSdkTestFakes.NewHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/resourceGroups/", StringComparison.Ordinal))
            {
                return StampResourceGroupNotFound();
            }
            request.RequestUri!.AbsolutePath.Should().Be(
                $"/subscriptions/{SubscriptionId}/providers/Microsoft.CognitiveServices/locations/{Region}/usages",
                "the probe must call the REAL usages endpoint, not a hard-coded stub");
            return ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, """
                { "value": [ { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt-4o", "localizedValue": "gpt-4o" }, "currentValue": 0.0, "limit": 300.0 },
                              { "unit": "Count", "name": { "value": "OpenAI.Standard.gpt-4o", "localizedValue": "gpt-4o" }, "currentValue": 0.0, "limit": 0.0 },
                              { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt4.1-mini", "localizedValue": "gpt-4.1-mini" }, "currentValue": 0.0, "limit": 2000.0 },
                              { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.text-embedding-3-large", "localizedValue": "e3l" }, "currentValue": 0.0, "limit": 1000.0 } ] }
                """);
        });
        var probe = new ArmCognitiveServicesTpmProbe(ArmSdkTestFakes.NewArmClient(handler), NullLogger<ArmCognitiveServicesTpmProbe>.Instance);
        var input = new PreflightProbeInput(
            "acme", "tenant-1",
            new Dictionary<string, string> { ["openAiLocation"] = Region, ["subscriptionId"] = SubscriptionId });

        var result = await probe.CheckAsync(input, CancellationToken.None);

        result.Passed.Should().BeTrue(
            "each stamp deployment's DataZoneStandard quota fits (fresh-subscription auto-grants, read 2026-10-06); " +
            "the Standard gpt-4o entry (limit 0) is a different quota name and must not be consulted");
        result.CheckName.Should().Be(PreflightCheckNames.AzureOpenAiTpmHeadroom);
        UsageRequests(handler).Should().ContainSingle();
    }

    [Fact]
    public async Task CheckAsync_WithoutOpenAiLocation_QueriesTheTemplateDefaultRegion_NotThePrimaryRegion()
    {
        // Task 247: the stamp's OpenAI account is in openAiLocation (customer.bicep default westus3), not in the
        // primary `region` — the probe must ask Azure about the region the deployments are created in.
        var handler = ArmSdkTestFakes.NewHandler(_ =>
            ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, """{ "value": [] }"""));
        var probe = new ArmCognitiveServicesTpmProbe(ArmSdkTestFakes.NewArmClient(handler), NullLogger<ArmCognitiveServicesTpmProbe>.Instance);
        var input = new PreflightProbeInput(
            "acme", "tenant-1",
            new Dictionary<string, string> { ["region"] = "westus2", ["subscriptionId"] = SubscriptionId });

        var result = await probe.CheckAsync(input, CancellationToken.None);

        UsageRequests(handler).Should().ContainSingle()
            .Which.AbsolutePath.Should().Contain($"/locations/{PinnedModelCatalog.DefaultOpenAiLocation}/usages");
        result.Passed.Should().BeFalse("no quota is reported for any stamp deployment");
    }

    [Fact]
    public void RequestedTpm_IsTheSummedCapacityOfTheStampDeployments_PerQuotaName()
    {
        PinnedModelCatalog.RequestedTpmByQuotaName.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["OpenAI.DataZoneStandard.gpt-4o"] = 150,
            ["OpenAI.DataZoneStandard.gpt4.1-mini"] = 200,
            ["OpenAI.DataZoneStandard.text-embedding-3-large"] = 350,
        }, "a model no stamp deploys (e.g. text-embedding-3-small) must not be requested");
    }

    // ---------- eBilling: Content Understanding DataZoneStandard quota (westus) ----------

    private const string OpenAiUsageFits = """
        { "value": [ { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt-4o", "localizedValue": "gpt-4o" }, "currentValue": 0.0, "limit": 300.0 },
                      { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt4.1-mini", "localizedValue": "gpt-4.1-mini" }, "currentValue": 0.0, "limit": 2000.0 },
                      { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.text-embedding-3-large", "localizedValue": "e3l" }, "currentValue": 0.0, "limit": 1000.0 } ] }
        """;

    private static string CuUsage(double gpt52Current, double gpt52Limit = 1000) => $$"""
        { "value": [ { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt-5.2", "localizedValue": "gpt-5.2" }, "currentValue": {{gpt52Current}}, "limit": {{gpt52Limit}} },
                      { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.text-embedding-3-large", "localizedValue": "e3l" }, "currentValue": 0.0, "limit": 1000.0 } ] }
        """;

    private static (ArmCognitiveServicesTpmProbe Probe, FakeArmHttpMessageHandler Handler) EbillingProbe(
        double gpt52Current, double gpt52Limit = 1000, Func<string, HttpResponseMessage?>? stamp = null)
    {
        var handler = ArmSdkTestFakes.NewHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith($"/locations/{Region}/usages", StringComparison.Ordinal))
                return ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, OpenAiUsageFits);
            if (path.EndsWith($"/locations/{PinnedModelCatalog.DefaultContentUnderstandingLocation}/usages", StringComparison.Ordinal))
                return ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, CuUsage(gpt52Current, gpt52Limit));
            if (path.StartsWith(StampResourceGroupPath, StringComparison.Ordinal))
                return (stamp ?? (_ => null))(path) ?? StampResourceGroupNotFound();
            throw new InvalidOperationException("unexpected request: " + path);
        });
        return (new ArmCognitiveServicesTpmProbe(ArmSdkTestFakes.NewArmClient(handler), NullLogger<ArmCognitiveServicesTpmProbe>.Instance), handler);
    }

    // ---------- ISS-061: the stamp's own existing deployments count once ----------

    private const string StampResourceGroup = "rg-spaarke-acme-prod";
    private const string CuAccount = "sprk-acme-prod-cu";
    private const string OpenAiAccount = "sprk-acme-prod-openai";
    private static readonly string StampResourceGroupPath = $"/subscriptions/{SubscriptionId}/resourceGroups/{StampResourceGroup}";
    private static readonly string AccountsPath = $"{StampResourceGroupPath}/providers/Microsoft.CognitiveServices/accounts";

    private static IEnumerable<Uri> UsageRequests(FakeArmHttpMessageHandler handler)
        => handler.RequestedUris.Where(u => u.AbsolutePath.EndsWith("/usages", StringComparison.Ordinal));

    private static HttpResponseMessage StampResourceGroupNotFound() => ArmSdkTestFakes.JsonResponse(
        HttpStatusCode.NotFound,
        ArmSdkTestFakes.ArmErrorBody("ResourceGroupNotFound", $"Resource group '{StampResourceGroup}' could not be found."));

    private static string AccountJson(string name, string kind, string location) => $$"""
        { "id": "{{AccountsPath}}/{{name}}", "name": "{{name}}", "type": "Microsoft.CognitiveServices/accounts",
          "location": "{{location}}", "kind": "{{kind}}", "sku": { "name": "S0" }, "properties": {} }
        """;

    private static string DeploymentJson(string account, string name, string model, string sku, int capacity, string state = "Succeeded") => $$"""
        { "id": "{{AccountsPath}}/{{account}}/deployments/{{name}}", "name": "{{name}}",
          "type": "Microsoft.CognitiveServices/accounts/deployments",
          "sku": { "name": "{{sku}}", "capacity": {{capacity}} },
          "properties": { "model": { "format": "OpenAI", "name": "{{model}}", "version": "1" }, "provisioningState": "{{state}}" } }
        """;

    private static HttpResponseMessage List(params string[] items)
        => ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, $$"""{ "value": [ {{string.Join(",", items)}} ] }""");

    /// <summary>ACME after its first eBilling run: the OpenAI account in the run's OpenAI region and the CU account in westus.</summary>
    private static HttpResponseMessage? ExistingAcmeStamp(string path)
    {
        if (path == AccountsPath)
        {
            return List(
                AccountJson(OpenAiAccount, "OpenAI", Region),
                AccountJson(CuAccount, "AIServices", "westus"),
                AccountJson("sprk-acme-prod-docintel", "FormRecognizer", "westus2"));
        }
        if (path == $"{AccountsPath}/{OpenAiAccount}/deployments")
        {
            return List(
                DeploymentJson(OpenAiAccount, "gpt-4o", "gpt-4o", "DataZoneStandard", 150),
                DeploymentJson(OpenAiAccount, "gpt-4o-mini", "gpt-4.1-mini", "DataZoneStandard", 200),
                DeploymentJson(OpenAiAccount, "text-embedding-3-large", "text-embedding-3-large", "DataZoneStandard", 350));
        }
        if (path == $"{AccountsPath}/{CuAccount}/deployments")
        {
            return List(
                DeploymentJson(CuAccount, "gpt-5.2", "gpt-5.2", "DataZoneStandard", 100),
                DeploymentJson(CuAccount, "text-embedding-3-large", "text-embedding-3-large", "DataZoneStandard", 50));
        }
        throw new InvalidOperationException("unexpected stamp request (a FormRecognizer account has no model deployments): " + path);
    }

    [Fact]
    public async Task CheckAsync_RerunOfAnExistingEbillingStamp_CountsItsOwnDeploymentsOnce()
    {
        // ACME run 4cd0a5f8: gpt-5.2 DataZoneStandard in westus, limit 100, used 100 by ACME's own CU deployment.
        var (probe, handler) = EbillingProbe(gpt52Current: 100, gpt52Limit: 100, stamp: ExistingAcmeStamp);

        var result = await probe.CheckAsync(EbillingInput("true"), CancellationToken.None);

        result.Passed.Should().BeTrue("the run replaces the stamp's own gpt-5.2 deployment: 100 - 100 + 100 = 100 <= 100");
        var gpt52 = result.Headroom.GetProperty("contentUnderstanding").GetProperty("perModel").GetProperty("OpenAI.DataZoneStandard.gpt-5.2");
        gpt52.GetProperty("ownExisting").GetDouble().Should().Be(100);
        gpt52.GetProperty("projected_after").GetDouble().Should().Be(100);
        result.Headroom.GetProperty("contentUnderstanding").GetProperty("ownDeployments").GetString()
            .Should().Contain(StampResourceGroup);
        handler.RequestedUris.Select(u => u.AbsolutePath).Should().NotContain(
            p => p.Contains("sprk-acme-prod-docintel/deployments", StringComparison.Ordinal),
            "only OpenAI and AIServices accounts carry model deployments");
    }

    [Fact]
    public async Task CheckAsync_Rerun_OtherUsageInTheSubscriptionStillCounts()
    {
        // 150 used in westus, of which 100 is the stamp's own: 150 - 100 + 100 = 150 > 100.
        var (probe, _) = EbillingProbe(gpt52Current: 150, gpt52Limit: 100, stamp: ExistingAcmeStamp);

        var result = await probe.CheckAsync(EbillingInput("true"), CancellationToken.None);

        result.Passed.Should().BeFalse("usage that is not the stamp's own deployment is never credited");
        result.Diagnostic.Should().Contain("observed usage 150 - this stamp's own existing deployments 100 (replaced by the run) + requested 100 = projected 150")
            .And.Contain("SHORTFALL: 50");
    }

    [Fact]
    public async Task CheckAsync_FreshStamp_ResourceGroupMissing_IsUnchanged()
    {
        // No stamp yet: 100 used by something else + 100 requested = 200 > 100, exactly as before ISS-061.
        var (probe, _) = EbillingProbe(gpt52Current: 100, gpt52Limit: 100);

        var result = await probe.CheckAsync(EbillingInput("true"), CancellationToken.None);

        result.Passed.Should().BeFalse();
        result.Diagnostic.Should().Contain("observed usage 100 + requested 100 = projected 200").And.Contain("SHORTFALL: 100")
            .And.Contain("not found");
        result.Headroom.GetProperty("contentUnderstanding").GetProperty("perModel")
            .GetProperty("OpenAI.DataZoneStandard.gpt-5.2").GetProperty("ownExisting").GetDouble().Should().Be(0);
    }

    [Fact]
    public async Task CheckAsync_OwnDeploymentsUnreadable_GivesNoCredit_AndSaysSo()
    {
        var (probe, _) = EbillingProbe(gpt52Current: 100, gpt52Limit: 100, stamp: _ =>
            ArmSdkTestFakes.JsonResponse(HttpStatusCode.Forbidden, ArmSdkTestFakes.ArmErrorBody("AuthorizationFailed", "no read")));

        var result = await probe.CheckAsync(EbillingInput("true"), CancellationToken.None);

        result.Passed.Should().BeFalse("an unreadable stamp keeps the stricter pre-ISS-061 rule");
        result.Diagnostic.Should().Contain("unreadable (HTTP 403 AuthorizationFailed");
    }

    [Fact]
    public async Task CheckAsync_Rerun_OpenAiFitsWithoutTheDoubleCount()
    {
        // gpt-4o: 300 limit, 300 used of which 150 is the stamp's own -> 300 - 150 + 150 = 300 fits;
        // before ISS-061 the same usage projected 450.
        var openAiUsage = """
            { "value": [ { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt-4o", "localizedValue": "gpt-4o" }, "currentValue": 300.0, "limit": 300.0 },
                          { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt4.1-mini", "localizedValue": "gpt-4.1-mini" }, "currentValue": 200.0, "limit": 2000.0 },
                          { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.text-embedding-3-large", "localizedValue": "e3l" }, "currentValue": 350.0, "limit": 1000.0 } ] }
            """;
        var handler = ArmSdkTestFakes.NewHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path.EndsWith("/usages", StringComparison.Ordinal)
                ? ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, openAiUsage)
                : ExistingAcmeStamp(path)!;
        });
        var probe = new ArmCognitiveServicesTpmProbe(ArmSdkTestFakes.NewArmClient(handler), NullLogger<ArmCognitiveServicesTpmProbe>.Instance);

        var result = await probe.CheckAsync(EbillingInput(null), CancellationToken.None);

        result.Passed.Should().BeTrue();
        result.Headroom.GetProperty("perModel").GetProperty("OpenAI.DataZoneStandard.gpt-4o")
            .GetProperty("ownExisting").GetDouble().Should().Be(150);
        result.Headroom.GetProperty("perModel").GetProperty("OpenAI.DataZoneStandard.text-embedding-3-large")
            .GetProperty("ownExisting").GetDouble().Should().Be(350, "the CU account's embedding deployment is credited only to the CU check");
    }

    [Fact]
    public void CreditByQuotaName_CountsOnlyWhatTheTemplatePutReplaces()
    {
        static OwnDeployment D(string account, string location, string name, string model, string sku, int capacity, string state = "Succeeded")
            => new(account, location, name, model, sku, capacity, state);

        var own = new OwnDeployments(new[]
        {
            D(CuAccount, "westus", "gpt-5.2", "gpt-5.2", "DataZoneStandard", 100),
            D(CuAccount, "West US", "text-embedding-3-large", "text-embedding-3-large", "datazonestandard", 50),
            D(CuAccount, "westus", "gpt-5.2-test", "gpt-5.2", "DataZoneStandard", 40),       // not a catalog name: survives the deploy
            D(CuAccount, "eastus", "gpt-5.2", "gpt-5.2", "DataZoneStandard", 30),            // other region
            D("sprk-acme-prod-cu2", "westus", "gpt-5.2", "gpt-5.2", "DataZoneStandard", 20), // another account
            D(OpenAiAccount, "westus", "text-embedding-3-large", "text-embedding-3-large", "DataZoneStandard", 350), // the OpenAI set
        }, "test");

        own.CreditByQuotaName(PinnedModelCatalog.ContentUnderstandingDeployments, CuAccount, "westus")
            .Should().BeEquivalentTo(new Dictionary<string, double>
            {
                ["OpenAI.DataZoneStandard.gpt-5.2"] = 100,
                ["OpenAI.DataZoneStandard.text-embedding-3-large"] = 50,
            });
    }

    [Fact]
    public void CreditByQuotaName_ACatalogNameRunningAnotherModelOrSku_OrNotSucceeded_IsNotCredited()
    {
        // The catalog's gpt-4o-mini deployment runs gpt-4.1-mini: an old gpt-4o-mini model under that name draws on
        // another quota (OpenAI.DataZoneStandard.gpt-4o-mini), which the run frees but does not request.
        var own = new OwnDeployments(new[]
        {
            new OwnDeployment(OpenAiAccount, "westus3", "gpt-4o-mini", "gpt-4o-mini", "DataZoneStandard", 200, "Succeeded"),
            new OwnDeployment(OpenAiAccount, "westus3", "gpt-4o", "gpt-4o", "GlobalStandard", 150, "Succeeded"),
            new OwnDeployment(OpenAiAccount, "westus3", "text-embedding-3-large", "text-embedding-3-large", "DataZoneStandard", 350, "Failed"),
        }, "test");

        own.CreditByQuotaName(PinnedModelCatalog.Deployments, OpenAiAccount, "westus3").Should().BeEmpty();
    }

    [Fact]
    public async Task CheckAsync_Rerun_AManualDeploymentOfTheSameModel_IsNotCredited()
    {
        // A hand-made gpt-5.2-test (40) in the CU account survives H2a's Incremental deploy and keeps its quota:
        // usage 140 = own 100 + test 40 -> 140 - 100 + 100 = 140 > 100.
        var (probe, _) = EbillingProbe(gpt52Current: 140, gpt52Limit: 100, stamp: path =>
            path == $"{AccountsPath}/{CuAccount}/deployments"
                ? List(DeploymentJson(CuAccount, "gpt-5.2", "gpt-5.2", "DataZoneStandard", 100),
                       DeploymentJson(CuAccount, "gpt-5.2-test", "gpt-5.2", "DataZoneStandard", 40))
                : ExistingAcmeStamp(path));

        var result = await probe.CheckAsync(EbillingInput("true"), CancellationToken.None);

        result.Passed.Should().BeFalse();
        result.Headroom.GetProperty("contentUnderstanding").GetProperty("perModel")
            .GetProperty("OpenAI.DataZoneStandard.gpt-5.2").GetProperty("ownExisting").GetDouble().Should().Be(100);
    }

    [Fact]
    public async Task CheckAsync_SharedRegion_ChecksTheCombinedEmbeddingRequestOnce()
    {
        // openAiLocation = westus = the CU region: text-embedding-3-large DataZoneStandard is one quota for both sets.
        // Fresh stamp, limit 1000, 620 used elsewhere: OpenAI alone 970 fits, CU alone 670 fits, together 1020 does not.
        var handler = ArmSdkTestFakes.NewHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/locations/westus/usages", StringComparison.Ordinal))
            {
                return ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, """
                    { "value": [ { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt-4o", "localizedValue": "gpt-4o" }, "currentValue": 0.0, "limit": 300.0 },
                                  { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt4.1-mini", "localizedValue": "gpt-4.1-mini" }, "currentValue": 0.0, "limit": 2000.0 },
                                  { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt-5.2", "localizedValue": "gpt-5.2" }, "currentValue": 0.0, "limit": 100.0 },
                                  { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.text-embedding-3-large", "localizedValue": "e3l" }, "currentValue": 620.0, "limit": 1000.0 } ] }
                    """);
            }
            return StampResourceGroupNotFound();
        });
        var probe = new ArmCognitiveServicesTpmProbe(ArmSdkTestFakes.NewArmClient(handler), NullLogger<ArmCognitiveServicesTpmProbe>.Instance);
        var input = new PreflightProbeInput("acme", "tenant-1", new Dictionary<string, string>
        {
            ["openAiLocation"] = "westus",
            ["subscriptionId"] = SubscriptionId,
            ["ebillingEnabled"] = "true",
        });

        var result = await probe.CheckAsync(input, CancellationToken.None);

        result.Passed.Should().BeFalse("350 + 50 requested on top of 620 exceeds 1000");
        result.Diagnostic.Should().Contain("observed usage 620 + requested 400 = projected 1020");
        UsageRequests(handler).Should().ContainSingle("both sets are read from the one westus usage list");
    }

    [Fact]
    public async Task CheckAsync_SharedRegionRerun_CreditsEachAccountToItsOwnSet()
    {
        // Same region, stamp exists: 400 used = OpenAI 350 + CU 50 (own), limit 1000 -> combined 400 - 400 + 400 = 400.
        var handler = ArmSdkTestFakes.NewHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/locations/westus/usages", StringComparison.Ordinal))
            {
                return ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, """
                    { "value": [ { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt-4o", "localizedValue": "gpt-4o" }, "currentValue": 150.0, "limit": 300.0 },
                                  { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt4.1-mini", "localizedValue": "gpt-4.1-mini" }, "currentValue": 200.0, "limit": 2000.0 },
                                  { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt-5.2", "localizedValue": "gpt-5.2" }, "currentValue": 100.0, "limit": 100.0 },
                                  { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.text-embedding-3-large", "localizedValue": "e3l" }, "currentValue": 400.0, "limit": 1000.0 } ] }
                    """);
            }
            if (path == AccountsPath)
            {
                return List(AccountJson(OpenAiAccount, "OpenAI", "westus"), AccountJson(CuAccount, "AIServices", "westus"));
            }
            return ExistingAcmeStamp(path)!;
        });
        var probe = new ArmCognitiveServicesTpmProbe(ArmSdkTestFakes.NewArmClient(handler), NullLogger<ArmCognitiveServicesTpmProbe>.Instance);
        var input = new PreflightProbeInput("acme", "tenant-1", new Dictionary<string, string>
        {
            ["openAiLocation"] = "westus",
            ["subscriptionId"] = SubscriptionId,
            ["ebillingEnabled"] = "true",
        });

        var result = await probe.CheckAsync(input, CancellationToken.None);

        result.Passed.Should().BeTrue();
        result.Headroom.GetProperty("perModel").GetProperty("OpenAI.DataZoneStandard.text-embedding-3-large")
            .GetProperty("ownExisting").GetDouble().Should().Be(350, "the OpenAI check credits only the OpenAI account");
        var cuEmbedding = result.Headroom.GetProperty("contentUnderstanding").GetProperty("perModel")
            .GetProperty("OpenAI.DataZoneStandard.text-embedding-3-large");
        cuEmbedding.GetProperty("ownExisting").GetDouble().Should().Be(400, "the combined check credits both accounts once");
        cuEmbedding.GetProperty("requested").GetInt32().Should().Be(400);
    }

    [Fact]
    public async Task CheckAsync_NonDefaultEnvironmentName_ReadsThatEnvironmentsResourceGroup()
    {
        var handler = ArmSdkTestFakes.NewHandler(_ => ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, """{ "value": [] }"""));
        var probe = new ArmCognitiveServicesTpmProbe(ArmSdkTestFakes.NewArmClient(handler), NullLogger<ArmCognitiveServicesTpmProbe>.Instance);
        var input = new PreflightProbeInput("acme", "tenant-1", new Dictionary<string, string>
        {
            ["openAiLocation"] = Region,
            ["subscriptionId"] = SubscriptionId,
            ["environmentName"] = "dev",
        });

        await probe.CheckAsync(input, CancellationToken.None);

        handler.RequestedUris.Select(u => u.AbsolutePath).Should().Contain(
            $"/subscriptions/{SubscriptionId}/resourceGroups/rg-spaarke-acme-dev/providers/Microsoft.CognitiveServices/accounts");
    }

    [Fact]
    public async Task CheckAsync_A404ThatIsNotResourceGroupNotFound_IsReportedUnreadable()
    {
        var (probe, _) = EbillingProbe(gpt52Current: 100, gpt52Limit: 100, stamp: path =>
            path == AccountsPath
                ? ExistingAcmeStamp(path)
                : ArmSdkTestFakes.JsonResponse(HttpStatusCode.NotFound, ArmSdkTestFakes.ArmErrorBody("ResourceNotFound", "account gone")));

        var result = await probe.CheckAsync(EbillingInput("true"), CancellationToken.None);

        result.Passed.Should().BeFalse();
        result.Diagnostic.Should().Contain("unreadable (HTTP 404 ResourceNotFound").And.NotContain("not found)");
    }

    [Fact]
    public void Evaluate_OwnExistingAboveObserved_FloorsAtZero()
    {
        // Usage can lag a deployment change; never let the credit make projected smaller than the request.
        var usage = new[] { new CognitiveServicesUsageEntry("Standard.gpt-4o", CurrentValue: 50, Limit: 150) };

        var result = ArmCognitiveServicesTpmProbe.Evaluate(Region, SingleModelRequest, usage,
            ownExistingByQuotaName: new Dictionary<string, double> { ["gpt-4o"] = 150 });

        result.Passed.Should().BeTrue();
        result.Headroom.GetProperty("perModel").GetProperty("gpt-4o").GetProperty("projected_after").GetDouble().Should().Be(150);
    }

    private static PreflightProbeInput EbillingInput(string? ebilling) => new(
        "acme", "tenant-1",
        ebilling is null
            ? new Dictionary<string, string> { ["openAiLocation"] = Region, ["subscriptionId"] = SubscriptionId }
            : new Dictionary<string, string> { ["openAiLocation"] = Region, ["subscriptionId"] = SubscriptionId, ["ebillingEnabled"] = ebilling });

    [Fact]
    public async Task CheckAsync_EbillingEnabled_AlsoChecksContentUnderstandingQuota_InWestus()
    {
        var (probe, handler) = EbillingProbe(gpt52Current: 0);

        var result = await probe.CheckAsync(EbillingInput("true"), CancellationToken.None);

        result.Passed.Should().BeTrue("both the OpenAI and the Content Understanding deployments fit");
        handler.RequestedUris.Select(u => u.AbsolutePath).Should().Contain(
            $"/subscriptions/{SubscriptionId}/providers/Microsoft.CognitiveServices/locations/westus/usages");
        result.Headroom.GetProperty("contentUnderstanding").GetProperty("region").GetString().Should().Be("westus");
        result.Headroom.GetProperty("region").GetString().Should().Be(Region, "the OpenAI report keeps its top-level shape");
    }

    [Fact]
    public async Task CheckAsync_EbillingEnabled_ContentUnderstandingShortfall_FailsTheCheck()
    {
        // 950 used + 100 requested = 1050 > 1000.
        var (probe, _) = EbillingProbe(gpt52Current: 950);

        var result = await probe.CheckAsync(EbillingInput("true"), CancellationToken.None);

        result.Passed.Should().BeFalse("gpt-5.2 DataZoneStandard quota in westus cannot take the Content Understanding deployment");
        result.CheckName.Should().Be(PreflightCheckNames.AzureOpenAiTpmHeadroom);
        result.Diagnostic.Should().Contain("Content Understanding (eBilling) regional TPM headroom INSUFFICIENT in region 'westus'")
            .And.Contain("OpenAI.DataZoneStandard.gpt-5.2").And.Contain("SHORTFALL: 50");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task CheckAsync_EbillingOff_DoesNotCheckContentUnderstanding(string? ebilling)
    {
        var (probe, handler) = EbillingProbe(gpt52Current: 1000);

        var result = await probe.CheckAsync(EbillingInput(ebilling), CancellationToken.None);

        result.Passed.Should().BeTrue();
        UsageRequests(handler).Should().ContainSingle();
        result.Headroom.TryGetProperty("contentUnderstanding", out _).Should().BeFalse();
    }

    [Fact]
    public void ContentUnderstandingRequestedTpm_IsDataZoneStandardGpt52AndEmbedding()
    {
        PinnedModelCatalog.ContentUnderstandingRequestedTpmByQuotaName.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["OpenAI.DataZoneStandard.gpt-5.2"] = 100,
            ["OpenAI.DataZoneStandard.text-embedding-3-large"] = 50,
        });
        PinnedModelCatalog.DefaultContentUnderstandingLocation.Should().Be("westus");
    }
}
