using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Infrastructure.DI;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The Console door's idempotency header must be one the browser is allowed to send (spaarke-intake-pipeline-r1 task 029, E2E-6).
/// </summary>
/// <remarks>
/// <para><b>Why.</b> The Console (<c>sprk_spaarkeai</c>, served from the Dataverse origin) calls <c>POST /api/intake/requests</c> on the BFF
/// cross-origin, with a custom header that names one click. A custom header the CORS policy does not list is refused at the browser's
/// preflight, so the request never reaches the BFF. The first dev end-to-end submit (2026-12-09) failed exactly so: the endpoint read
/// <c>Idempotency-Key</c>, which <see cref="CorsModule"/> does not allow, while the contract tests (server-side, no preflight) were green.
/// The header is now the repository's <c>X-Idempotency-Key</c>, already in the policy.</para>
/// <para><b>What is checked.</b> The REAL default policy that <see cref="CorsModule.AddCorsModule"/> registers allows
/// <see cref="IntakeSubmitEndpoints.IdempotencyHeader"/>, and the Console's client constant (<c>intakeSubmitService.ts</c>
/// <c>IDEMPOTENCY_HEADER</c>) names the same header, so neither side can drift alone.</para>
/// <para><b>Controls.</b> Must-not-fire: the header in use is allowed. Must-fire: a header the policy does not list (the old
/// <c>Idempotency-Key</c>) is reported as not allowed by the same check.</para>
/// </remarks>
public class IntakeSubmitHeaderCorsGuardTests
{
    private const string ConsoleClientFile = "src/solutions/SpaarkeAi/src/services/intakeSubmitService.ts";

    private static CorsPolicy DefaultPolicy()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Services.AddCorsModule(builder.Configuration, builder.Environment);
        using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<CorsOptions>>().Value;
        return options.GetPolicy(options.DefaultPolicyName)
            ?? throw new InvalidOperationException("CorsModule registered no default policy.");
    }

    // The browser compares request header names case-insensitively (as does the CORS middleware).
    private static bool Allows(CorsPolicy policy, string header) =>
        policy.AllowAnyHeader || policy.Headers.Any(h => string.Equals(h, header, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void TheIntakeSubmitIdempotencyHeader_IsAllowedByTheCorsPolicy()
    {
        Assert.True(Allows(DefaultPolicy(), IntakeSubmitEndpoints.IdempotencyHeader),
            $"The Console sends '{IntakeSubmitEndpoints.IdempotencyHeader}' cross-origin; a header CorsModule does not list is refused at the preflight.");
    }

    [Fact]
    public void TheCheck_ReportsAHeaderThePolicyDoesNotList()
    {
        // Must-fire control: the header the first dev submit used, which the policy never listed.
        Assert.False(Allows(DefaultPolicy(), "Idempotency-Key"), "The check must fail for a header CorsModule does not allow.");
    }

    [Fact]
    public void TheConsoleClient_SendsTheHeaderTheEndpointReads()
    {
        var source = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, ConsoleClientFile.Replace('/', Path.DirectorySeparatorChar)));
        var match = Regex.Match(source, @"export\s+const\s+IDEMPOTENCY_HEADER\s*=\s*['""]([^'""]+)['""]");

        Assert.True(match.Success, $"{ConsoleClientFile} must declare IDEMPOTENCY_HEADER.");
        // The Console and the endpoint must name the same header, or every submit is refused with INTAKE_IDEMPOTENCY_KEY_REQUIRED.
        Assert.Equal(IntakeSubmitEndpoints.IdempotencyHeader, match.Groups[1].Value);
    }
}
