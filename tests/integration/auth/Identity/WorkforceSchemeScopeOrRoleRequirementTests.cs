// #4028 / #4006 (2026-12-09) — guard requested by unified-access-control-r2 for the Microsoft.Identity.Web 4.16.1 upgrade.
//
// The invariant: the DEFAULT (workforce) JwtBearer scheme refuses, at AUTHENTICATION, a validly signed access token that
// carries neither a delegated scope (`scp`) nor an application role (`roles`). Microsoft.Identity.Web's web-API
// OnTokenValidated enforces it (IDW10201) unless `AllowWebApiToBeAuthorizedByACL` is set, which this BFF never sets.
// The BFF's own app-only rules (KeylessProofAuthorizationFilter, CallerIdentity.IsApplication, McpToolAuthorization)
// all assume it: no caller reaches them with neither claim. A future Identity.Web bump, or a configuration change, that
// lets such a token authenticate fails here.
//
// Host: the REAL schemes from AuthorizationModule.AddAuthorizationModule behind a TestServer, the pattern of
// AuthorizationModuleCiamTests. Two things are replaced, both outside the behaviour under test: the signing metadata (a
// local RSA key in a StaticConfigurationManager, so no request reaches login.microsoftonline.com) and the issuer
// validator (an exact match on this test's issuer, because the library's own one needs Entra's network metadata).
// Audience, lifetime, signature and the library's OnTokenValidated events run unchanged.
//
// Controls: the same token plus `roles` (the app-only shape the L2 Worker presents) authenticates, and so does the same
// token plus `scp` (the delegated shape). So the 401 comes from the missing claims, not from the token being invalid.
// The refusal's log line names IDW10201, so the reason is the library's check and not an earlier failure.
// MAINTENANCE: if this fails after a package bump, read the Identity.Web release notes for a change to the web-API
// scp/roles requirement before touching the test; a change here is an access-control decision for unified-access-control.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Sprk.Bff.Api.Infrastructure.Authorization;
using Sprk.Bff.Api.Infrastructure.DI;
using Xunit;

namespace Sprk.Bff.Api.Tests.Infrastructure.DI;

public sealed class WorkforceSchemeScopeOrRoleRequirementTests
{
    // Unique to this class, so no other test's cached validator or metadata is reused.
    private const string WorkforceTenantId = "a4028a40-28a4-428a-8402-8a4028a40281";
    private const string WorkforceBffClientId = "a4028a40-28a4-428a-8402-8a4028a40282";
    private const string WorkforceIssuerV2 = $"https://login.microsoftonline.com/{WorkforceTenantId}/v2.0";
    private const string Route = "/workforce"; // default policy: an authenticated user on the default scheme

    private static readonly RsaSecurityKey SigningKey = new(RSA.Create(2048)) { KeyId = "issue4028-test-key" };

    [Fact]
    public async Task DefaultScheme_AppTokenWithNeitherScpNorRoles_Returns401WithIdw10201()
    {
        var logs = new CapturingLoggerProvider();
        using var host = await StartHostAsync(logs);

        var status = await GetAsync(host, AccessToken());

        status.Should().Be(HttpStatusCode.Unauthorized);
        logs.Messages.Should().Contain(m => m.Contains("IDW10201", StringComparison.Ordinal),
            "the refusal must come from Microsoft.Identity.Web's scp/roles requirement, not from an invalid token");
    }

    [Fact]
    public async Task DefaultScheme_SameAppTokenWithRoles_Authenticates()
    {
        using var host = await StartHostAsync();

        var status = await GetAsync(host, AccessToken(claims => claims["roles"] = new[] { "Provisioning.KeylessProof" }));

        status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DefaultScheme_SameTokenWithDelegatedScope_Authenticates()
    {
        using var host = await StartHostAsync();

        var status = await GetAsync(host, AccessToken(claims => claims["scp"] = "user_impersonation"));

        status.Should().Be(HttpStatusCode.OK);
    }

    // A v2 workforce ACCESS token for this BFF from an application (azpacr = 1, a certificate or assertion client):
    // no scp and no roles unless the caller adds them. Lifetime is the token handler's default (issued now, 60 minutes).
    private static string AccessToken(Action<Dictionary<string, object>>? edit = null)
    {
        var appId = Guid.NewGuid().ToString();
        var claims = new Dictionary<string, object>
        {
            ["ver"] = "2.0",
            ["tid"] = WorkforceTenantId,
            ["oid"] = appId,
            ["sub"] = appId,
            ["azp"] = Guid.NewGuid().ToString(),
            // Every Entra access token carries azpacr (v2); without it AuthorizationModule refuses the token as an ID token.
            ["azpacr"] = "1",
        };
        edit?.Invoke(claims);

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = WorkforceIssuerV2,
            Audience = WorkforceBffClientId,
            Claims = claims,
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256),
        });
    }

    private static async Task<IHost> StartHostAsync(ILoggerProvider? loggerProvider = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureAd:Instance"] = "https://login.microsoftonline.com/",
            ["AzureAd:TenantId"] = WorkforceTenantId,
            ["AzureAd:ClientId"] = WorkforceBffClientId,
            ["AzureAd:Audience"] = "api://" + WorkforceBffClientId,
        }).Build();

        var host = new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IConfiguration>(configuration);
                    services.AddLogging(logging =>
                    {
                        if (loggerProvider is not null) logging.AddProvider(loggerProvider);
                    });
                    services.AddRouting();
                    services.AddAuthorizationModule(configuration);
                    // ResourceAccessHandler serves per-record policies this route does not use and needs the Dataverse
                    // authorization stack; authentication is what is under test.
                    foreach (var descriptor in services
                                 .Where(d => d.ServiceType == typeof(IAuthorizationHandler) &&
                                             d.ImplementationType == typeof(ResourceAccessHandler))
                                 .ToList())
                    {
                        services.Remove(descriptor);
                    }

                    services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                    {
                        var metadata = new OpenIdConnectConfiguration { Issuer = WorkforceIssuerV2 };
                        metadata.SigningKeys.Add(SigningKey);
                        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
                        // Identity.Web's issuer validator reads Entra's instance metadata over the network, which a test
                        // cannot reach (it fails as IDX40001). Replace it with an exact match on this test's issuer:
                        // strict, not accept-any, and issuer validation is not what this class tests.
                        options.TokenValidationParameters.IssuerValidator = (issuer, _, _) =>
                            string.Equals(issuer, WorkforceIssuerV2, StringComparison.Ordinal)
                                ? issuer
                                : throw new SecurityTokenInvalidIssuerException($"Unexpected issuer {issuer}.");
                    });
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapGet(Route, () => Results.Ok()).RequireAuthorization());
                }))
            .Build();

        await host.StartAsync();
        return host;
    }

    private static async Task<HttpStatusCode> GetAsync(IHost host, string token)
    {
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, Route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IReadOnlyCollection<string> Messages => _messages.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(_messages);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
                => messages.Enqueue(formatter(state, exception) + (exception is null ? string.Empty : " " + exception.Message));
        }
    }
}
