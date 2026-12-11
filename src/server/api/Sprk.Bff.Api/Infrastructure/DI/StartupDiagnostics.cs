using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// Startup diagnostics for verifying critical service dependencies at application start.
/// </summary>
public static class StartupDiagnostics
{
    /// <summary>
    /// The running .NET runtime and ASP.NET Core shared framework, e.g. <c>.NET 10.0.16; Microsoft.AspNetCore.App 10.0.16</c>.
    /// </summary>
    public static string DescribeRuntime()
    {
        var aspNet = typeof(WebApplication).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? "unknown";
        var plus = aspNet.IndexOf('+');
        return $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; Microsoft.AspNetCore.App {(plus > 0 ? aspNet[..plus] : aspNet)}";
    }

    /// <summary>
    /// Logs registered job handlers and tests critical service dependencies for troubleshooting.
    /// </summary>
    public static void RunStartupDiagnostics(this WebApplication app)
    {
        using var startupScope = app.Services.CreateScope();
        var startupLogger = startupScope.ServiceProvider.GetRequiredService<ILogger<Program>>();

        startupLogger.LogInformation("\ud83d\udd0d Testing critical service dependencies...");

        // multi-container-multi-index-r1 (FR-BFF-06, task 012): emit the AiSearch allow-list
        // at INFO level so operators can verify the deployed per-environment config without
        // inspecting source. Empty allow-list is logged as "(none)" to make misconfiguration
        // visible. The resolver consumes this list to reject unknown indexName values with
        // INDEX_NOT_ALLOWED (ADR-019 + NFR-08).
        try
        {
            var aiSearchOptions = startupScope.ServiceProvider.GetRequiredService<IOptions<AiSearchOptions>>().Value;
            var allowed = aiSearchOptions.AllowedIndexes;
            startupLogger.LogInformation(
                "AiSearch allow-list: {Count} indexes \u2014 {Indexes}",
                allowed?.Length ?? 0,
                allowed is { Length: > 0 } a ? string.Join(", ", a) : "(none)");
        }
        catch (Exception ex)
        {
            startupLogger.LogError(ex,
                "Failed to resolve AiSearchOptions for allow-list startup log: {Error}",
                ex.Message);
        }

        // #2158: the effective trace-sampling settings. Logged on ApplicationStarted, not while the TracerProvider is
        // built, because the Azure Monitor exporter attaches its log exporter at host start; earlier lines stay on the console.
        try
        {
            app.Lifetime.ApplicationStarted.Register(() =>
            {
                try
                {
                    // The host's .NET runtime: a framework-dependent deploy runs on the platform's shared runtime, not one the
                    // build chose, so a deploy check reads the patch level from App Insights instead of an SSH session.
                    app.Services.GetRequiredService<ILoggerFactory>()
                        .CreateLogger(typeof(StartupDiagnostics))
                        .LogInformation("Runtime: {Runtime}", DescribeRuntime());

                    var sampling = app.Services.GetRequiredService<IOptions<TraceSamplingOptions>>().Value;
                    app.Services.GetRequiredService<ILoggerFactory>()
                        .CreateLogger(typeof(Sprk.Bff.Api.Telemetry.RequestFirstSampler))
                        .LogInformation(
                            "Trace sampling: mode={Mode} requestRatio={RequestRatio} backgroundRatio={BackgroundRatio}",
                            sampling.Mode, sampling.RequestRatio, sampling.BackgroundRatio);
                }
                catch (Exception ex)
                {
                    startupLogger.LogError(ex, "Failed to log trace sampling settings: {Error}", ex.Message);
                }
            });
        }
        catch (Exception ex)
        {
            startupLogger.LogError(ex, "Failed to register trace sampling startup log: {Error}", ex.Message);
        }

        // spaarke-rules-engine-r1 (DEV slice before IP 061): the rules engine's synthetic IP portfolio. A Warning whenever it is switched on,
        // served or refused, naming the mode with counts only (never a URL or a right). Logged on ApplicationStarted, as above.
        try
        {
            app.Lifetime.ApplicationStarted.Register(() =>
            {
                try
                {
                    var portfolio = app.Services.GetRequiredService<Sprk.Bff.Api.Services.Rules.Facts.SyntheticPortfolio>();
                    var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Sprk.Bff.Api.Services.Rules.Facts.SyntheticPortfolio));
                    if (portfolio.IsServed)
                    {
                        logger.LogWarning(
                            "Rules facts: SYNTHETIC PORTFOLIO mode - {RightCount} synthetic rights, {AllowedUrlCount} allowed Dataverse environment(s); every rules run reads fake facts and carries {DiagnosticCode}. Development only.",
                            portfolio.Reader.RightCount, portfolio.AllowedUrlCount, Sprk.Bff.Api.Services.Rules.Facts.SyntheticPortfolio.DiagnosticCode);
                    }
                    else if (portfolio.Decision != Sprk.Bff.Api.Services.Rules.Facts.SyntheticPortfolioDecision.Disabled)
                    {
                        logger.LogWarning(
                            "Rules facts: synthetic portfolio switched on but REFUSED ({Decision}; {AllowedUrlCount} allowed Dataverse environment(s)); the fact source is unchanged.",
                            portfolio.Decision, portfolio.AllowedUrlCount);
                    }
                }
                catch (Exception ex)
                {
                    startupLogger.LogError(ex, "Failed to log the rules synthetic portfolio mode: {Error}", ex.Message);
                }
            });
        }
        catch (Exception ex)
        {
            startupLogger.LogError(ex, "Failed to register the rules synthetic portfolio startup log: {Error}", ex.Message);
        }

        // Test IToolHandlerRegistry
        try
        {
            var toolRegistry = startupScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Ai.IToolHandlerRegistry>();
            startupLogger.LogInformation("  \u2705 IToolHandlerRegistry: {Status}", toolRegistry != null ? "Available" : "NULL");
        }
        catch (Exception ex)
        {
            startupLogger.LogError(ex, "  \u274c IToolHandlerRegistry resolution failed: {Error}", ex.Message);
        }

        // Test IAppOnlyAnalysisService
        try
        {
            var analysisService = startupScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Ai.IAppOnlyAnalysisService>();
            startupLogger.LogInformation("  \u2705 IAppOnlyAnalysisService: {Status}", analysisService != null ? "Available" : "NULL");
        }
        catch (Exception ex)
        {
            startupLogger.LogError(ex, "  \u274c IAppOnlyAnalysisService resolution failed: {Error}", ex.Message);
        }

        // Test AppOnlyDocumentAnalysisJobHandler
        try
        {
            var handler = startupScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Ai.Jobs.AppOnlyDocumentAnalysisJobHandler>();
            startupLogger.LogInformation("  \u2705 AppOnlyDocumentAnalysisJobHandler: {Status}", handler != null ? "Available" : "NULL");
        }
        catch (Exception ex)
        {
            startupLogger.LogError(ex, "  \u274c AppOnlyDocumentAnalysisJobHandler resolution failed: {Error}", ex.Message);
        }

        // Enumerate all handlers
        try
        {
            var handlers = startupScope.ServiceProvider.GetServices<Sprk.Bff.Api.Services.Jobs.IJobHandler>().ToList();
            var handlerTypes = string.Join(", ", handlers.Select(h => h.JobType));
            startupLogger.LogInformation(
                "\ud83d\udccb Job handlers registered: {Count} handlers available: [{HandlerTypes}]",
                handlers.Count, handlerTypes);

            // Expected = the handlers the BFF must always register, plus the RAG handlers that
            // JobProcessingModule registers only when DocumentIntelligence:Enabled=true. Every entry is a
            // JobType a handler actually declares (a name with no handler would warn on every start).
            var expectedHandlers = new List<string> { Sprk.Bff.Api.Services.Ai.Jobs.AppOnlyDocumentAnalysisJobHandler.JobTypeName };
            if (app.Configuration.GetValue<bool>("DocumentIntelligence:Enabled"))
            {
                expectedHandlers.Add(Sprk.Bff.Api.Services.Jobs.Handlers.RagIndexingJobHandler.JobTypeName);
                expectedHandlers.Add(Sprk.Bff.Api.Services.Ai.Jobs.BulkRagIndexingJobHandler.JobTypeName);
            }
            var missingHandlers = expectedHandlers.Where(e => !handlers.Any(h => h.JobType == e)).ToList();
            if (missingHandlers.Any())
            {
                startupLogger.LogWarning(
                    "\u26a0\ufe0f Missing expected job handlers: [{MissingHandlers}]. Check DI registration and dependency chain.",
                    string.Join(", ", missingHandlers));
            }
        }
        catch (Exception ex)
        {
            startupLogger.LogError(ex,
                "\u274c Failed to enumerate job handlers at startup. This may cause 'NoHandler' dead-letter errors. Error: {Error}",
                ex.Message);

            var inner = ex.InnerException;
            while (inner != null)
            {
                startupLogger.LogError("  \u2192 Inner: {InnerError}", inner.Message);
                inner = inner.InnerException;
            }
        }
    }
}
