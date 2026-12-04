// Issue #3557 regression — AI calls outside the six metering seams were recorded with no tenant or entry path.
//
// Defect. OpenAiClient takes the tenant, user and entry path of every executor token count from the ambient
// AiMeteringContext. Only six seams opened one (chat, dispatch, summarize, event rules, daily briefing, the
// Compose profile). On dev on 2026-12-02, 24 of 40 executor token records had no tenant: the proactive Assistant
// suggestions (a signed-in request), the background email classification and the app-only document profile job.
// Per-tenant AI spend under-counted every signed-in route without its own seam, and background records could not
// be told apart from a seam that forgot its scope.
//
// Fix. AuditEnrichmentMiddleware opens a default scope for every authenticated request from the caller's own token
// (entry path "request"; the user only for a delegated caller), and a seam further down still wins. A token count
// with no scope and no explicit identity is labelled entry path "background" and carries no tenant.
//
// KEEP-path classification (ADR-038 §2 + tests/CLAUDE.md): regression — "every bug = one regression file".
// Uses the REAL AuditEnrichmentMiddleware and the REAL AiTelemetry meter; measurements are captured with a
// MeterListener (no mocks).

using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Infrastructure.Logging;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression.Ai;

public sealed class Issue3557_AiMeteringDefaultScopeTests : IDisposable
{
    private const string UserOid = "11111111-3557-4000-8000-000000000001";
    private const string ServicePrincipalOid = "33333333-3557-4000-8000-000000000003";

    private readonly AiTelemetry _telemetry = new();
    private readonly MeterListener _listener = new();
    private readonly ConcurrentBag<(string Instrument, Dictionary<string, object?> Tags)> _measurements = new();

    public Issue3557_AiMeteringDefaultScopeTests()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Sprk.Bff.Api.Ai" && instrument.Name == "ai.metering.tokens")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var tag in tags)
            {
                dict[tag.Key] = tag.Value;
            }
            _measurements.Add((instrument.Name, dict));
        });
        _listener.Start();
    }

    public void Dispose()
    {
        _listener.Dispose();
        _telemetry.Dispose();
    }

    [Fact]
    public async Task SignedInRequestWithNoSeam_TokenCountCarriesTheCallersTenantUserAndRequestPath()
    {
        var tenant = NewTenant();
        var model = NewModel();

        await RunRequestAsync(
            Delegated(tenant),
            () => RecordExecutorTokens(model)); // what OpenAiClient does on a route with no seam of its own

        var emitted = ForModel(model);
        emitted.Should().HaveCount(2, "one input and one output increment");
        emitted.Should().OnlyContain(t => (string?)t["tenant.id"] == tenant,
            "the caller's tenant must reach every token count on a signed-in route");
        emitted.Should().OnlyContain(t => (string?)t["user.id"] == UserOid);
        emitted.Should().OnlyContain(t => (string?)t["entry.path"] == AiMeteringContext.EntryPathRequest);
    }

    [Fact]
    public async Task AppOnlyCaller_TokenCountCarriesTheTenant_ButNoUser()
    {
        var tenant = NewTenant();
        var model = NewModel();

        await RunRequestAsync(AppOnly(tenant), () => RecordExecutorTokens(model));

        var emitted = ForModel(model);
        emitted.Should().OnlyContain(t => (string?)t["tenant.id"] == tenant);
        emitted.Should().OnlyContain(t => !t.ContainsKey("user.id"),
            "an app-only caller's oid is its service principal, not a user");
    }

    [Fact]
    public async Task SeamInsideTheRequest_StillWinsOverTheDefaultScope()
    {
        var tenant = NewTenant();
        var model = NewModel();

        await RunRequestAsync(Delegated(tenant), () =>
        {
            using (AiMeteringContext.Begin(tenant, UserOid, AiMeteringContext.EntryPathClick))
            {
                RecordExecutorTokens(model);
            }
        });

        ForModel(model).Should().OnlyContain(t => (string?)t["entry.path"] == AiMeteringContext.EntryPathClick,
            "the default scope must not mask a seam's sharper entry path");
    }

    [Fact]
    public async Task DefaultScope_IsRestoredWhenTheRequestEnds_AndAnonymousRequestsGetNone()
    {
        AiMeteringScope? seenAnonymous = new("sentinel", null, "sentinel");
        await RunRequestAsync(new ClaimsPrincipal(new ClaimsIdentity()), () => seenAnonymous = AiMeteringContext.Current);

        seenAnonymous.Should().BeNull("an anonymous request has no caller to attribute");

        await RunRequestAsync(Delegated(NewTenant()), () => { });
        AiMeteringContext.Current.Should().BeNull("the request's scope must not leak past the request");
    }

    [Fact]
    public void NoScopeAndNoIdentity_TokenCountIsLabelledBackground_WithNoTenant()
    {
        var model = NewModel();

        RecordExecutorTokens(model); // a queue or scheduled job: no request, no seam

        var emitted = ForModel(model);
        emitted.Should().HaveCount(2);
        emitted.Should().OnlyContain(t => (string?)t["entry.path"] == AiMeteringContext.EntryPathBackground,
            "background work must be told apart from a seam that forgot its scope");
        emitted.Should().OnlyContain(t => !t.ContainsKey("tenant.id") && !t.ContainsKey("user.id"),
            "a job carries no tenant, and none may be guessed");
    }

    [Fact]
    public void ExplicitIdentityWithNoScope_IsNotLabelledBackground()
    {
        var tenant = NewTenant();
        var model = NewModel();

        _telemetry.RecordMeteredTokens(tenant, null, 10, 5, source: "loop", model: model);

        ForModel(model).Should().OnlyContain(t => !t.ContainsKey("entry.path"),
            "a caller that names the tenant is not background work");
    }

    // ---------------------------------------------------------------- helpers

    private void RecordExecutorTokens(string model)
        => _telemetry.RecordMeteredTokens(null, null, 120, 30, source: "executor", model: model);

    private List<Dictionary<string, object?>> ForModel(string model)
        => _measurements.Where(m => m.Tags.TryGetValue("ai.model", out var v) && (string?)v == model)
            .Select(m => m.Tags).ToList();

    private static async Task RunRequestAsync(ClaimsPrincipal user, Action insideRequest)
    {
        var middleware = new AuditEnrichmentMiddleware(
            _ => { insideRequest(); return Task.CompletedTask; },
            NullLogger<AuditEnrichmentMiddleware>.Instance);
        await middleware.InvokeAsync(new DefaultHttpContext { User = user });
    }

    private static ClaimsPrincipal Delegated(string tenant) => Authenticated(
        ("oid", UserOid), ("tid", tenant), ("scp", "user_impersonation"));

    private static ClaimsPrincipal AppOnly(string tenant) => Authenticated(
        ("oid", ServicePrincipalOid), ("sub", ServicePrincipalOid), ("tid", tenant), ("idtyp", "app"));

    private static ClaimsPrincipal Authenticated(params (string Type, string Value)[] claims)
        => new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), authenticationType: "TestJwt"));

    private static string NewTenant() => Guid.NewGuid().ToString();

    private static string NewModel() => "model-" + Guid.NewGuid().ToString("N");
}
