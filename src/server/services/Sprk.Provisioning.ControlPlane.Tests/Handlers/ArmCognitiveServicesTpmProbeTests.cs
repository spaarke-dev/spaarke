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
        handler.RequestedUris.Should().ContainSingle();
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

        handler.RequestedUris.Should().ContainSingle()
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

    private static string CuUsage(double gpt52Current) => $$"""
        { "value": [ { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.gpt-5.2", "localizedValue": "gpt-5.2" }, "currentValue": {{gpt52Current}}, "limit": 1000.0 },
                      { "unit": "Count", "name": { "value": "OpenAI.DataZoneStandard.text-embedding-3-large", "localizedValue": "e3l" }, "currentValue": 0.0, "limit": 1000.0 } ] }
        """;

    private static (ArmCognitiveServicesTpmProbe Probe, FakeArmHttpMessageHandler Handler) EbillingProbe(double gpt52Current)
    {
        var handler = ArmSdkTestFakes.NewHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith($"/locations/{Region}/usages", StringComparison.Ordinal))
                return ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, OpenAiUsageFits);
            if (path.EndsWith($"/locations/{PinnedModelCatalog.DefaultContentUnderstandingLocation}/usages", StringComparison.Ordinal))
                return ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, CuUsage(gpt52Current));
            throw new InvalidOperationException("unexpected request: " + path);
        });
        return (new ArmCognitiveServicesTpmProbe(ArmSdkTestFakes.NewArmClient(handler), NullLogger<ArmCognitiveServicesTpmProbe>.Instance), handler);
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
        handler.RequestedUris.Should().ContainSingle();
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
