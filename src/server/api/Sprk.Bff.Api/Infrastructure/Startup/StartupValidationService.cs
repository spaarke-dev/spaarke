using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;

namespace Sprk.Bff.Api.Infrastructure.Startup;

/// <summary>
/// Validates configuration and dependencies at startup.
/// Fails fast if critical configuration is missing.
/// </summary>
public class StartupValidationService : IHostedService
{
    private readonly ILogger<StartupValidationService> _logger;
    private readonly IOptions<GraphOptions> _graphOptions;
    private readonly IOptions<DataverseOptions> _dataverseOptions;
    private readonly IOptions<ServiceBusOptions> _serviceBusOptions;
    private readonly IOptions<RedisOptions> _redisOptions;
    private readonly IOptions<CommunicationOptions> _communicationOptions;

    private readonly IConfiguration? _configuration;

    /// <param name="configuration">uac-r2 task 197b: the raw settings, read only to report a retired key that still carries a
    /// value (<c>ExternalTeamShareSynchronizer.ReportRetiredSettings</c>) and a key whose value has no effect
    /// (<c>PromptShieldService.ReportIgnoredSetting</c>). Optional; the container always supplies it.</param>
    public StartupValidationService(
        ILogger<StartupValidationService> logger,
        IOptions<GraphOptions> graphOptions,
        IOptions<DataverseOptions> dataverseOptions,
        IOptions<ServiceBusOptions> serviceBusOptions,
        IOptions<RedisOptions> redisOptions,
        IOptions<CommunicationOptions> communicationOptions,
        IConfiguration? configuration = null)
    {
        _configuration = configuration;
        _communicationOptions = communicationOptions;
        _logger = logger;
        _graphOptions = graphOptions;
        _dataverseOptions = dataverseOptions;
        _serviceBusOptions = serviceBusOptions;
        _redisOptions = redisOptions;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting configuration validation...");

        try
        {
            // Access .Value to trigger validation
            _ = _graphOptions.Value;
            _ = _dataverseOptions.Value;
            _ = _serviceBusOptions.Value;
            _ = _redisOptions.Value;
            // Runs CommunicationOptionsValidator: the system sender mailbox (outside Development/Testing). The rest of
            // CommunicationOptions stays unvalidated at start (webhook members exist only where that feature is provisioned).
            _ = _communicationOptions.Value;

            _logger.LogInformation("✅ Configuration validation successful");
            LogConfigurationSummary();

            // word-add-in-r1 task 172: a start date that is not a UTC time counts as unset, and is said once.
            if (!string.IsNullOrWhiteSpace(_communicationOptions.Value.FiledEmailContainerSince)
                && _communicationOptions.Value.FiledEmailContainerSinceUtc() is null)
            {
                _logger.LogError(
                    "Communication:FiledEmailContainerSince is not a UTC time (yyyy-MM-ddTHH:mm:ssZ), so it is off: filed emails are stored in the email archive.");
            }

            // uac-r2 task 197b: a retired setting that still has a value is reported (key only), never silently ignored.
            if (_configuration is not null)
            {
                Sprk.Bff.Api.Services.Access.ExternalTeamShareSynchronizer.ReportRetiredSettings(_configuration, _logger);
                Sprk.Bff.Api.Services.Ai.Safety.PromptShieldService.ReportIgnoredSetting(_configuration, _logger);
            }

            return Task.CompletedTask;
        }
        catch (OptionsValidationException ex)
        {
            _logger.LogCritical(ex, "❌ Configuration validation failed. Application cannot start.");
            _logger.LogCritical("Validation errors:");
            foreach (var failure in ex.Failures)
            {
                _logger.LogCritical("  - {Error}", failure);
            }

            _logger.LogCritical("");
            _logger.LogCritical("Please check your appsettings.json, environment variables, and user secrets.");
            _logger.LogCritical("See README-Secrets.md for local development setup.");

            // Fail fast - stop application startup
            throw;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    private void LogConfigurationSummary()
    {
        var graph = _graphOptions.Value;
        var dataverse = _dataverseOptions.Value;
        var serviceBus = _serviceBusOptions.Value;
        var redis = _redisOptions.Value;

        _logger.LogInformation("Configuration Summary:");
        _logger.LogInformation("  Graph API:");
        _logger.LogInformation("    - TenantId: {TenantId}", graph.TenantId);
        _logger.LogInformation("    - ClientId: {ClientId}", MaskSensitive(graph.ClientId));
        _logger.LogInformation("    - ManagedIdentity: {Enabled}", graph.ManagedIdentity.Enabled);
        if (graph.ManagedIdentity.Enabled)
        {
            _logger.LogInformation("    - UAMI ClientId: {ClientId}", MaskSensitive(graph.ManagedIdentity.ClientId ?? ""));
        }

        _logger.LogInformation("  Dataverse:");
        _logger.LogInformation("    - Environment: {Url}", dataverse.EnvironmentUrl);
        _logger.LogInformation("    - ClientId: {ClientId}", MaskSensitive(dataverse.ClientId));

        _logger.LogInformation("  Service Bus:");
        _logger.LogInformation("    - Queue: {QueueName}", serviceBus.QueueName);
        _logger.LogInformation("    - MaxConcurrency: {MaxConcurrency}", serviceBus.MaxConcurrentCalls);

        _logger.LogInformation("  Redis:");
        _logger.LogInformation("    - Enabled: {Enabled}", redis.Enabled);
        _logger.LogInformation("    - InstanceName: {InstanceName}", redis.InstanceName);
        // Which authentication path is configured (task 242) — the mode only, never a value.
        _logger.LogInformation("    - Authentication: {AuthMode}",
            !string.IsNullOrWhiteSpace(redis.Endpoint) ? "managed identity (Redis:Endpoint)" : "connection string (Development/Testing only)");
    }

    /// <summary>
    /// Masks sensitive values for logging (shows first 4 and last 4 characters).
    /// </summary>
    private string MaskSensitive(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 8)
        {
            return "****";
        }

        return $"{value[..4]}...{value[^4..]}";
    }
}
