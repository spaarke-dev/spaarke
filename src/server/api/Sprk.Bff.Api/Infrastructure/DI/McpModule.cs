using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.CardTest;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Briefing;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Email;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Playbooks;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Search;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI module for the MCP host (ADR-010 feature module; spaarkeai-mcp-bff-api-r1 FR-01, design §8 B-6). Registers the stateless
/// ModelContextProtocol.AspNetCore transport, the attribute-discovered tool catalog and the <c>Mcp:Enabled</c> kill switch. The
/// route is mapped by <see cref="McpEndpoints.MapMcpEndpoints"/> from <c>EndpointMappingExtensions</c>.
/// </summary>
/// <remarks>
/// <para><b>Stateless, no affinity.</b> No session store, no <c>Mcp-Session-Id</c>, no GET/DELETE/SSE routes (ADR-001, ADR-052): every
/// request builds its own server context, and the SDK runs <c>ConfigureSessionOptions</c> on every request in that mode, which is
/// where the route's tool set is chosen. Stateless is what keeps <c>IHttpContextAccessor.HttpContext</c> populated: each request's tools
/// run on that request's own execution context (task 010 pins it, with two callers in flight at once). <c>PerSessionExecutionContext</c>
/// is left at its default (<c>false</c>; setting it is obsolete in stateless mode) and is inert here, because SDK 2.3.1 reads it only in
/// its stateful branch; task 010 pins it only so that a future switch to a stateful transport cannot silently turn it on.</para>
/// <para><b>Kill switch (ADR-032, P3).</b> The SDK services and the route are registered and mapped in both states, so toggling the
/// flag cannot leave a dependency missing. <c>Mcp:Enabled</c> false (the default) swaps the real <see cref="McpToolCatalog"/> for
/// <see cref="NullMcpToolCatalog"/>, which makes the route's <see cref="McpEnabledFilter"/> answer 503 before any tool runs and
/// validates nothing. With the flag true, <see cref="McpEndpoints.MapMcpEndpoints"/> builds the real catalog at startup, so a tool
/// that breaks the per-tool rule (<see cref="McpToolAuthorization.ValidateTool"/>) stops the app from starting, by design.</para>
/// </remarks>
public static class McpModule
{
    // Deferred: the BFF assembly's types are enumerated only when the real catalog is built (Mcp:Enabled true).
    public static IServiceCollection AddMcpModule(this IServiceCollection services, IConfiguration configuration) =>
        services.AddMcpModule(configuration, new[] { typeof(McpModule).Assembly }.SelectMany(a => a.GetTypes()));

    /// <summary>
    /// The scan set is a parameter so a test host can serve probe tools (and leave out the tools it uses to prove a startup
    /// refusal); production passes every type of the BFF assembly.
    /// </summary>
    internal static IServiceCollection AddMcpModule(this IServiceCollection services, IConfiguration configuration, IEnumerable<Type> toolTypes)
    {
        services.Configure<McpOptions>(configuration.GetSection(McpOptions.SectionName));

        var options = configuration.GetSection(McpOptions.SectionName).Get<McpOptions>() ?? new McpOptions();
        if (options.Enabled)
        {
            // Built at startup by MapMcpEndpoints, so a tool that breaks the per-tool rule stops the app from starting.
            services.AddSingleton(sp => new McpToolCatalog(toolTypes, sp));
        }
        else
        {
            // ADR-032 P3 Null-Object, registered under the SAME concrete type the route's filter and the transport resolve.
            services.AddSingleton<McpToolCatalog>(_ => new NullMcpToolCatalog());
        }

        // One per process: it caps the memory this process spends on large request bodies (McpLargeBodyFilter, #4242).
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<McpLargeBodyGate>();

        // AddAuthorizationFilters: the SDK checks each tool's [Authorize] metadata on tools/list (hides it) and tools/call
        // (refuses it) with the request's user (B-7; McpToolAuthorization.ValidateTool makes [Authorize] mandatory and equal to
        // the tool class's own). It evaluates the policy on the caller the A10 filter admitted; it does not re-run a policy's schemes.
        services.AddMcpServer().AddAuthorizationFilters().WithHttpTransport(transport =>
        {
            transport.SessionMode = HttpServerSessionMode.Stateless;
            transport.ConfigureSessionOptions = async (httpContext, serverOptions, cancellationToken) =>
            {
                // Runs on EVERY request in stateless mode: the route's tool set, by the area the route was mapped for. No area
                // metadata (cannot happen on a mapped route) means no tools, never another area's.
                var area = httpContext.GetEndpoint()?.Metadata.GetMetadata<McpAreaMetadata>()?.Area;
                var tools = new McpServerPrimitiveCollection<McpServerTool>();
                if (area is not null)
                {
                    var catalog = httpContext.RequestServices.GetRequiredService<McpToolCatalog>();

                    // The per-caller pre-filter (specialist-legal-agents-contracts-r2 task 011, FR-16): tools marked [McpProfileGoverned] are
                    // listed (and callable) only for a caller whose compiled agent profile names them; every other tool is exactly as before.
                    // It only removes tools from the catalogue's list, never adds one (ADR-039).
                    foreach (var tool in await McpProfileNarrowing.NarrowAsync(catalog.ToolsFor(area), catalog, httpContext, cancellationToken))
                    {
                        tools.Add(tool);
                    }
                }

                serverOptions.ToolCollection = tools;

                // The widgets the legal-operations tools render in (FR-12; r2 FR-16: the Daily Briefing, the search results, a playbook run (task 037c) and, task 040, an email compose). A further area that has a widget
                // adds its own branch; a further legal-operations widget adds its resource here, the only sanctioned place.
                if (string.Equals(area, McpEndpoints.LegalOperationsArea, StringComparison.OrdinalIgnoreCase))
                {
                    serverOptions.ResourceCollection = new McpServerResourceCollection
                    {
                        DecisionsWidgetResource.Instance,
                        BriefingWidgetResource.Instance,
                        SearchResultsWidgetResource.Instance,
                        PlaybookRunWidgetResource.Instance,
                        EmailComposeWidgetResource.Instance,
                        RecordCardWidgetResource.Instance,
                        RecordCreateWidgetResource.Instance,
                        SubmitRequestWidgetResource.Instance,
                        CardTestWidgetResource.Instance,
                    };
                }
            };
        });

        return services;
    }
}
