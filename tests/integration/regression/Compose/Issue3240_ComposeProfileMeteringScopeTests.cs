// Issue #3240 (ISS-011) regression — the Compose background profile's AI usage was metered with no tenant,
// and no ILogger scope ever reached Azure Monitor.
//
// Defect 1. OpenAiClient (token counts) and the Prompt Shield telemetry take the tenant and user of every
// meterable fact from the ambient AiMeteringContext. The Compose save / load / refresh-profile paths never
// opened one, and the profile runs detached with ExecutionContext flow suppressed (#2620), so even a scope
// opened by the request could not have reached it. Every profile's AI spend landed with a null tenant:
// per-tenant spend under-counted Compose, and a per-tenant limit reading the context missed it.
// Fix: ComposeProfileDispatcher.RunAsync opens the caller's scope (tid, oid, entry path "event").
//
// Defect 2. OpenTelemetry's IncludeScopes is off by default and the Azure Monitor distro does not turn it
// on, so AuditEnrichmentMiddleware's SIEM fields (oid / tenantId / correlationId …) and every job scope
// were dropped from every exported log record. Fix: TelemetryModule sets IncludeScopes.
//
// KEEP-path classification (ADR-038 §2 + tests/CLAUDE.md): regression — "every bug = one regression file".
// Compiled into Sprk.Bff.Api.Tests via the `..\..\integration\regression\**\*.cs` glob. Uses the REAL
// ComposeProfileDispatcher (InternalsVisibleTo, ADR-038 A2) and the REAL TelemetryModule over the real
// OpenTelemetry logging pipeline; only the AI facade (IDocumentProfileAi, the ADR-013 boundary) is doubled,
// and the exporter is replaced by an in-process processor that records what would be exported.

using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry;
using OpenTelemetry.Logs;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Compose;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression.Compose;

public sealed class Issue3240_ComposeProfileMeteringScopeTests
{
    private const string UserOid = "11111111-3240-4000-8000-000000000001";
    private const string UserTid = "22222222-3240-4000-8000-000000000002";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Dispatch_DetachedProfile_RunsUnderTheCallersMeteringScopeOnTheEventPath()
    {
        var facade = new MeteringRecordingProfileAi();
        var services = new ServiceCollection();
        services.AddHttpContextAccessor();
        services.AddScoped<IDocumentProfileAi>(_ => facade);
        await using var provider = services.BuildServiceProvider();
        var dispatcher = new ComposeProfileDispatcher(
            provider.GetRequiredService<IServiceScopeFactory>(), facade, appLifetime: null, NullLogger.Instance);

        dispatcher.Dispatch(Guid.NewGuid(), NewRequestContext());
        var seen = await facade.Observed.Task.WaitAsync(Wait);

        seen.Should().NotBeNull(
            "OpenAiClient and the Prompt Shield telemetry read the tenant of every token count from this scope; " +
            "without it the profile's AI spend is metered with no tenant");
        seen!.TenantId.Should().Be(UserTid);
        seen.UserId.Should().Be(UserOid);
        seen.EntryPath.Should().Be(AiMeteringContext.EntryPathEvent, "a save-triggered profile is the Event entry path");
        AiMeteringContext.Current.Should().BeNull("the scope belongs to the detached work, never to the dispatching flow");
    }

    [Fact]
    public async Task AddTelemetryModule_LogWrittenInsideAScope_ExportsTheScopeFields()
    {
        var exported = new List<Dictionary<string, object?>>();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddOpenTelemetry(otel => otel.AddProcessor(new ScopeCapturingProcessor(exported))));
        services.AddTelemetryModule(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Issue3240");

        // The shape AuditEnrichmentMiddleware opens around every authenticated request.
        using (logger.BeginScope(new Dictionary<string, object?> { ["oid"] = UserOid, ["tenantId"] = UserTid }))
        {
            logger.LogInformation("inside the audit scope");
        }

        var record = exported.Should().ContainSingle("one record was written").Subject;
        record.Should().Contain("oid", UserOid, "the SIEM audit fields must reach Azure Monitor with the record");
        record.Should().Contain("tenantId", UserTid);
    }

    private static DefaultHttpContext NewRequestContext()
    {
        var context = new DefaultHttpContext { TraceIdentifier = "trace-issue-3240" };
        context.Request.Headers.Authorization = "Bearer user-assertion-3240";
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim("oid", UserOid),
                new Claim("tid", UserTid),
                new Claim("scp", "user_impersonation"),
            },
            authenticationType: "Test"));
        return context;
    }

    /// <summary>The ADR-013 AI facade boundary, doubled: records the metering scope the profile's AI calls
    /// would be attributed to, then signals.</summary>
    private sealed class MeteringRecordingProfileAi : IDocumentProfileAi
    {
        public TaskCompletionSource<AiMeteringScope?> Observed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<DocumentProfileOutcome> ProfileDocumentAsUserAsync(
            Guid documentId, HttpContext httpContext, CancellationToken cancellationToken = default)
        {
            Observed.TrySetResult(AiMeteringContext.Current);
            return Task.FromResult(DocumentProfileOutcome.Succeeded());
        }
    }

    /// <summary>Stands in for the Azure Monitor exporter: records each log record's scope fields as the
    /// exporter would read them (LogRecord.ForEachScope, empty unless IncludeScopes is on).</summary>
    private sealed class ScopeCapturingProcessor(List<Dictionary<string, object?>> exported) : BaseProcessor<LogRecord>
    {
        public override void OnEnd(LogRecord data)
        {
            var fields = new Dictionary<string, object?>();
            data.ForEachScope(static (scope, sink) =>
            {
                foreach (var field in scope)
                {
                    sink[field.Key] = field.Value;
                }
            }, fields);
            exported.Add(fields);
        }
    }
}
