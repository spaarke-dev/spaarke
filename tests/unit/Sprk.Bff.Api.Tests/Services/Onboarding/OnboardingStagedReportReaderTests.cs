using System.Security.Cryptography;
using System.Text;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>spaarke-data-onboarding-r1 task 036c: the staged-report reader (path from the batch id, size cap before the read, hash before
/// return) and the onboarding admin options' start-up validation.</summary>
public sealed class OnboardingStagedReportReaderTests
{
    private static readonly Guid Batch = Guid.Parse("0036c000-0000-4000-8000-0000000000b1");
    private const string Container = "onboarding-staging";
    private static readonly byte[] Report = Encoding.UTF8.GetBytes("{\"triggerPolicyHash\":\"x\"}");
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Report));

    private static (OnboardingStagedReportReader Reader, InMemoryBlobGateway Gateway) Reader(int cap = 1024, bool seed = true)
    {
        var gateway = new InMemoryBlobGateway();
        if (seed)
        {
            gateway.Seed(Container, $"{Batch:D}/reports/validation.json", Report);
        }

        return (new OnboardingStagedReportReader(gateway, Container, cap, NullLogger.Instance), gateway);
    }

    [Fact(DisplayName = "036c: the report's path is built from the batch id only")]
    public void ThePath_IsBuiltFromTheBatchId()
    {
        OnboardingStagedReportReader.PathOf(Batch).Should().Be($"{Batch:D}/reports/validation.json");
        FluentActions.Invoking(() => OnboardingStagedReportReader.PathOf(Guid.Empty)).Should().Throw<ArgumentException>();
    }

    [Fact(DisplayName = "036c must-not-fire: a report whose SHA-256 equals the batch's hash is returned (hash case ignored)")]
    public async Task AMatchingReport_IsVerified()
    {
        var (reader, _) = Reader();

        var result = await reader.ReadVerifiedAsync(Batch, Hash.ToUpperInvariant(), CancellationToken.None);

        result.Status.Should().Be(OnboardingStagedReportStatus.Verified);
        result.Content.Should().Equal(Report);
    }

    [Fact(DisplayName = "036c must-fire: a report whose SHA-256 differs is refused and its bytes are not returned")]
    public async Task ADifferentReport_IsRefused_AndNotReturned()
    {
        var (reader, _) = Reader();

        var result = await reader.ReadVerifiedAsync(Batch, new string('0', 64), CancellationToken.None);

        result.Status.Should().Be(OnboardingStagedReportStatus.HashMismatch);
        result.Content.Should().BeNull();
    }

    [Fact(DisplayName = "036c must-fire: a report over the cap is refused without being opened")]
    public async Task AReportOverTheCap_IsNotOpened()
    {
        var (reader, gateway) = Reader(cap: Report.Length - 1);

        var result = await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None);

        result.Status.Should().Be(OnboardingStagedReportStatus.TooLarge);
        gateway.Calls.Should().NotContain(c => c.StartsWith("open ", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "036c must-not-fire: a report exactly at the cap is read")]
    public async Task AReportAtTheCap_IsRead()
    {
        var (reader, _) = Reader(cap: Report.Length);

        (await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None)).Status.Should().Be(OnboardingStagedReportStatus.Verified);
    }

    [Fact(DisplayName = "036c: a report that changed after the size check is not read")]
    public async Task AReportChangedAfterTheSizeCheck_IsNotRead()
    {
        var (reader, gateway) = Reader();
        gateway.BeforeOp = (op, name) =>
        {
            if (op == "open")
            {
                gateway.BeforeOp = null;
                gateway.Overwrite(Container, $"{Batch:D}/reports/validation.json", Encoding.UTF8.GetBytes("{}"), DateTimeOffset.UtcNow);
            }
        };

        var result = await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None);

        result.Status.Should().NotBe(OnboardingStagedReportStatus.Verified);
        result.Content.Should().BeNull();
    }

    [Fact(DisplayName = "036c: no report blob is Missing; no staging store is NotConfigured")]
    public async Task MissingAndNotConfigured()
    {
        var (reader, _) = Reader(seed: false);
        (await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None)).Status.Should().Be(OnboardingStagedReportStatus.Missing);

        var unconfigured = new OnboardingStagedReportReader(null, Container, 1024, NullLogger.Instance);
        (await unconfigured.ReadVerifiedAsync(Batch, Hash, CancellationToken.None)).Status.Should().Be(OnboardingStagedReportStatus.NotConfigured);
    }

    [Fact(DisplayName = "036c: the production constructor builds no gateway when no staging endpoint is set")]
    public async Task TheProductionConstructor_WithNoEndpoint_IsNotConfigured()
    {
        var reader = new OnboardingStagedReportReader(Options.Create(new OnboardingAdminOptions()), new StubCredential(),
            NullLogger<OnboardingStagedReportReader>.Instance);

        (await reader.ReadVerifiedAsync(Batch, Hash, CancellationToken.None)).Status.Should().Be(OnboardingStagedReportStatus.NotConfigured);
    }

    // ── Options ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c must-not-fire: unset options validate (an unset team or staging is a runtime refusal, not a start failure)")]
    public void UnsetOptions_Validate() =>
        new OnboardingAdminOptionsValidator().Validate(null, new OnboardingAdminOptions()).Succeeded.Should().BeTrue();

    [Fact(DisplayName = "036c must-not-fire: a team by id, or by name and unit, with a managed-identity endpoint validates")]
    public void WellFormedOptions_Validate()
    {
        var validator = new OnboardingAdminOptionsValidator();
        validator.Validate(null, new OnboardingAdminOptions
        {
            BatchApproverTeamId = Guid.NewGuid().ToString(),
            StagingBlobEndpoint = "https://staging.blob.core.windows.net",
        }).Succeeded.Should().BeTrue();
        validator.Validate(null, new OnboardingAdminOptions
        {
            BatchApproverTeamName = "Onboarding Batch Approvers",
            BatchApproverBusinessUnitId = Guid.NewGuid().ToString(),
        }).Succeeded.Should().BeTrue();
    }

    public static TheoryData<string> BadOptions() => new()
    {
        "team-id-not-a-guid", "team-id-empty-guid", "name-without-unit", "unit-without-name", "endpoint-with-key", "endpoint-http",
        "container-invalid", "cap-zero", "cap-too-large",
    };

    [Theory(DisplayName = "036c must-fire: a malformed option fails at start")]
    [MemberData(nameof(BadOptions))]
    public void MalformedOptions_Fail(string shape)
    {
        var options = shape switch
        {
            "team-id-not-a-guid" => new OnboardingAdminOptions { BatchApproverTeamId = "approvers" },
            "team-id-empty-guid" => new OnboardingAdminOptions { BatchApproverTeamId = Guid.Empty.ToString() },
            "name-without-unit" => new OnboardingAdminOptions { BatchApproverTeamName = "Approvers" },
            "unit-without-name" => new OnboardingAdminOptions { BatchApproverBusinessUnitId = Guid.NewGuid().ToString() },
            "endpoint-with-key" => new OnboardingAdminOptions { StagingBlobEndpoint = "DefaultEndpointsProtocol=https;AccountName=a;AccountKey=b" },
            "endpoint-http" => new OnboardingAdminOptions { StagingBlobEndpoint = "http://staging.blob.core.windows.net" },
            "container-invalid" => new OnboardingAdminOptions { StagingContainer = "Bad_Name" },
            "cap-zero" => new OnboardingAdminOptions { MaxReportBytes = 0 },
            _ => new OnboardingAdminOptions { MaxReportBytes = OnboardingAdminOptions.MaxMaxReportBytes + 1 },
        };

        new OnboardingAdminOptionsValidator().Validate(null, options).Failed.Should().BeTrue();
    }

    private sealed class StubCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no token in tests");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no token in tests");
    }
}
