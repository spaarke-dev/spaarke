using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>The real BFF host for the routes that show a batch's reports, with the capability decision and the service doubled.</summary>
public sealed class OnboardingReportHostFixture : AdminJobsTestFixture
{
    public OnboardingCapabilityDecision Decision { get; set; } = new(null, OnboardingCapabilityReason.NotAMember);

    public OnboardingReportOutcome Outcome { get; set; }

    public bool Blocks { get; set; }

    public List<string> Calls { get; } = [];

    public List<(Guid Batch, OnboardingCapability Capability)> Asked { get; } = [];

    public void Reset(OnboardingCapabilityDecision decision, OnboardingReportOutcome outcome = OnboardingReportOutcome.Ok)
    {
        (Decision, Outcome) = (decision, outcome);
        Calls.Clear();
        Asked.Clear();
    }

    private sealed class Reports(OnboardingReportHostFixture fixture)
        : OnboardingReportService(null!, null!, null!, null!, null!, null!, NullLogger<OnboardingReportService>.Instance)
    {
        public override Task<(OnboardingReportOutcome Outcome, OnboardingExtractRefusal? Refusal)> ReadExtractRefusalAsync(
            Guid batchId, Guid person, ClaimsPrincipal? principal, string? bearerToken, CancellationToken ct)
        {
            fixture.Calls.Add($"refusal {batchId} {person} {principal?.Identity?.IsAuthenticated} {bearerToken is not null}");
            return Task.FromResult((fixture.Outcome, fixture.Outcome != OnboardingReportOutcome.Ok ? null
                : new OnboardingExtractRefusal(batchId, person, "header-repeated", ["people.csv"], ["people"], ["sprk_name"], [2, 5], ["delimiter"], true)));
        }

        public override Task<(OnboardingReportOutcome Outcome, OnboardingValidationReport? Report)> ReadValidationReportAsync(
            Guid batchId, Guid person, ClaimsPrincipal? principal, string? bearerToken, CancellationToken ct)
        {
            fixture.Calls.Add($"report {batchId} {person} {principal?.Identity?.IsAuthenticated} {bearerToken is not null}");
            return Task.FromResult((fixture.Outcome, fixture.Outcome != OnboardingReportOutcome.Ok ? null
                : new OnboardingValidationReport(batchId, "aa", 3, fixture.Blocks ? null : "bb", fixture.Blocks ? false : null, ["x"], 1, "n",
                    new System.Text.Json.Nodes.JsonObject { ["sections"] = null })));
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<OnboardingCapabilityAuthority>();
            services.AddScoped(_ =>
            {
                var authority = new Mock<OnboardingCapabilityAuthority>(MockBehavior.Strict, new RecordingRightsProbe(),
                    Mock.Of<IGenericEntityService>(), new ConfigurationBuilder().Build(), NullLogger<OnboardingCapabilityAuthority>.Instance);
                authority.Setup(a => a.DecideForBatchAsync(It.IsAny<string?>(), It.IsAny<OnboardingCapability>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string? _, OnboardingCapability capability, Guid batch, CancellationToken _) =>
                    {
                        Asked.Add((batch, capability));
                        return Decision;
                    });
                return authority.Object;
            });
            services.RemoveAll<OnboardingReportService>();
            services.AddScoped<OnboardingReportService>(_ => new Reports(this));
        });
    }
}

/// <summary>The wire contract of <c>GET …/batches/{batchId}/extract-refusal</c> and <c>…/validation-report</c> (spaarke-data-onboarding-r1 task 042,
/// slice 4).</summary>
public sealed class OnboardingReportRoutesContractTests(OnboardingReportHostFixture fixture) : IClassFixture<OnboardingReportHostFixture>
{
    private static readonly Guid Batch = Guid.Parse("00420000-0000-4000-8000-0000000000b1");
    private static readonly Guid Caller = Guid.Parse("00420000-0000-4000-8000-0000000000a1");
    private static readonly OnboardingCapabilityDecision Granted = new(Caller, OnboardingCapabilityReason.Granted);

    private static async Task<(HttpResponseMessage Response, JsonElement Body)> GetAsync(HttpClient client, string report)
    {
        var response = await client.GetAsync($"/api/admin/onboarding/batches/{Batch}/{report}");
        var text = await response.Content.ReadAsStringAsync();
        return (response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    [Theory]
    [InlineData("extract-refusal")]
    [InlineData("validation-report")]
    public async Task NoToken_Is401_AndNothingRuns(string report)
    {
        fixture.Reset(Granted);
        using var client = fixture.CreateUnauthenticatedClient();

        (await GetAsync(client, report)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        fixture.Asked.Should().BeEmpty();
        fixture.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("extract-refusal", OnboardingCapabilityReason.NotAMember, HttpStatusCode.NotFound)]
    [InlineData("validation-report", OnboardingCapabilityReason.NotAMember, HttpStatusCode.NotFound)]
    [InlineData("extract-refusal", OnboardingCapabilityReason.BatchUnknownOrNotOwned, HttpStatusCode.NotFound)]
    [InlineData("validation-report", OnboardingCapabilityReason.BatchUnknownOrNotOwned, HttpStatusCode.NotFound)]
    [InlineData("extract-refusal", OnboardingCapabilityReason.ReadFault, HttpStatusCode.Forbidden)]
    [InlineData("validation-report", OnboardingCapabilityReason.ReadFault, HttpStatusCode.Forbidden)]
    public async Task WhoeverMayNotApproveTheBatch_IsRefused_AndNothingRuns(string report, OnboardingCapabilityReason reason, HttpStatusCode expected)
    {
        fixture.Reset(new OnboardingCapabilityDecision(Caller, reason));
        using var client = fixture.CreateNonAdminClient();

        (await GetAsync(client, report)).Response.StatusCode.Should().Be(expected);

        fixture.Asked.Should().Equal((Batch, OnboardingCapability.ApproveBatch));
        fixture.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task TheRefusal_IsAskedForAsTheResolvedCaller_AndNeverCached()
    {
        fixture.Reset(Granted);
        using var client = fixture.CreateNonAdminClient();

        var (response, body) = await GetAsync(client, "extract-refusal");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        fixture.Calls.Should().Equal($"refusal {Batch} {Caller} True True");
        body.GetRawText().Should().Be($$"""{"batchId":"{{Batch}}","runId":"{{Caller}}","code":"header-repeated","files":["people.csv"],"sets":["people"],"columns":["sprk_name"],"columnPositions":[2,5],"options":["delimiter"],"cut":true}""");
    }

    [Theory]
    [InlineData(false, "\"triggerPolicyHash\":\"bb\",")]
    [InlineData(true, "\"triggerPolicyHash\":null,\"canBeApproved\":false,")]
    public async Task TheValidationReport_NamesWhatAnApprovalNames_AndSaysOnlyThatABlockedOneCannotBeApproved(bool blocks, string stated)
    {
        fixture.Reset(Granted);
        fixture.Blocks = blocks;
        using var client = fixture.CreateNonAdminClient();

        var (response, body) = await GetAsync(client, "validation-report");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        fixture.Calls.Should().Equal($"report {Batch} {Caller} True True");
        body.GetRawText().Should().Be(
            $"{{\"batchId\":\"{Batch}\",\"reportHash\":\"aa\",\"mappingVersion\":3,{stated}\"leftOut\":[\"x\"],\"matchedNotShown\":1,\"note\":\"n\",\"report\":{{\"sections\":null}}}}");
    }

    [Theory]
    [InlineData(OnboardingReportOutcome.NotFound, HttpStatusCode.NotFound, "ONBOARDING_BATCH_NOT_FOUND")]
    [InlineData(OnboardingReportOutcome.NoReport, HttpStatusCode.NotFound, "ONBOARDING_REPORT_NOT_STORED")]
    [InlineData(OnboardingReportOutcome.Unavailable, HttpStatusCode.ServiceUnavailable, "ONBOARDING_REPORT_UNAVAILABLE")]
    [InlineData(OnboardingReportOutcome.Changed, HttpStatusCode.Conflict, "ONBOARDING_BATCH_CHANGED")]
    [InlineData(OnboardingReportOutcome.LastRunFailed, HttpStatusCode.Conflict, "ONBOARDING_LAST_STAGE_RUN_FAILED")]
    [InlineData(OnboardingReportOutcome.RunOpen, HttpStatusCode.Conflict, "ONBOARDING_STAGE_ALREADY_RUNNING")]
    [InlineData(OnboardingReportOutcome.RunsUnclear, HttpStatusCode.Conflict, "ONBOARDING_STAGE_RUNS_UNCLEAR")]
    public async Task EveryOtherOutcome_HasItsOwnCode(OnboardingReportOutcome outcome, HttpStatusCode expected, string code)
    {
        fixture.Reset(Granted, outcome);
        using var client = fixture.CreateNonAdminClient();

        foreach (var report in new[] { "extract-refusal", "validation-report" })
        {
            var (response, body) = await GetAsync(client, report);

            response.StatusCode.Should().Be(expected);
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            body.GetProperty("errorCode").GetString().Should().Be(code);
            body.TryGetProperty("correlationId", out _).Should().BeTrue();
        }
    }
}
