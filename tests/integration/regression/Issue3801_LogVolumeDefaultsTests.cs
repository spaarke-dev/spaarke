using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Infrastructure.DI;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression;

/// <summary>
/// Issue #3801 — App Insights AppTraces ran at about 2.5 M rows/day (about 56 GB/month) because the Azure SDK
/// (<c>Azure.Identity</c>, one line per GetToken), <c>System.Net.Http.HttpClient.*</c> and
/// <c>Microsoft.IdentityModel</c> log at Information in every environment (the BFF ships no appsettings.json).
/// <see cref="TelemetryModule.AddTelemetryLogLevelDefaults{T}"/> sets those categories to Warning as the
/// lowest-precedence configuration source, so app settings and environment variables can still override it.
/// </summary>
public class Issue3801_LogVolumeDefaultsTests
{
    private static ILoggerFactory BuildLoggerFactory(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        // A provider must be registered: with none, every logger reports IsEnabled == false regardless of filters.
        services.AddLogging(b =>
        {
            b.AddConfiguration(configuration.GetSection("Logging"));
            b.AddProvider(new SinkLoggerProvider());
        });
        return services.BuildServiceProvider().GetRequiredService<ILoggerFactory>();
    }

    private static IConfigurationRoot BuildConfig(Action<ConfigurationBuilder>? laterSources = null)
    {
        var builder = new ConfigurationBuilder();
        // Mirrors Program.cs: the app's own sources first (here: the framework-style Default), then the defaults
        // inserted at index 0 so that every other source overrides them.
        builder.AddInMemoryCollection(new Dictionary<string, string?> { ["Logging:LogLevel:Default"] = "Information" });
        builder.AddTelemetryLogLevelDefaults();
        laterSources?.Invoke(builder);
        return builder.Build();
    }

    [Theory]
    [InlineData("Azure.Identity")]
    [InlineData("Azure.Core")]
    [InlineData("System.Net.Http.HttpClient.DataverseWebApi.LogicalHandler")]
    [InlineData("System.Net.Http.HttpClient.DataverseWebApi.ClientHandler")]
    [InlineData("Microsoft.IdentityModel.LoggingExtensions.IdentityLoggerAdapter")]
    public void Defaults_SilenceInformation_ButKeepWarning_ForSdkCategories(string category)
    {
        var logger = BuildLoggerFactory(BuildConfig()).CreateLogger(category);

        logger.IsEnabled(LogLevel.Information).Should().BeFalse($"{category} Information duplicates dependency telemetry (#3801)");
        logger.IsEnabled(LogLevel.Warning).Should().BeTrue($"{category} Warning must still reach App Insights");
    }

    [Fact]
    public void LaterSource_CanTurnACategoryBackOn()
    {
        var config = BuildConfig(b => b.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Logging:LogLevel:Azure.Identity"] = "Information" }));

        var logger = BuildLoggerFactory(config).CreateLogger("Azure.Identity");

        logger.IsEnabled(LogLevel.Information).Should().BeTrue("an app setting must beat the default");
    }

    [Fact]
    public void BffCategories_AreUnaffected()
    {
        var logger = BuildLoggerFactory(BuildConfig()).CreateLogger("Sprk.Bff.Api.Services.Ai.SomeService");

        logger.IsEnabled(LogLevel.Information).Should().BeTrue();
    }

    [Fact]
    public void RealHost_WiresTheDefaults_AzureIdentityInformationIsDisabled()
    {
        using var factory = new CustomWebAppFactory();
        using var client = factory.CreateClient(); // forces host start (Program.cs has run)

        var loggerFactory = factory.Services.GetRequiredService<ILoggerFactory>();

        loggerFactory.CreateLogger("Azure.Identity").IsEnabled(LogLevel.Information).Should().BeFalse();
        loggerFactory.CreateLogger("Azure.Identity").IsEnabled(LogLevel.Warning).Should().BeTrue();
        loggerFactory.CreateLogger("System.Net.Http.HttpClient.X.LogicalHandler").IsEnabled(LogLevel.Information).Should().BeFalse();
    }
}

/// <summary>Minimal provider whose loggers accept every level, so only the configured filters decide IsEnabled.</summary>
internal sealed class SinkLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new SinkLogger();
    public void Dispose() { }

    private sealed class SinkLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
    }
}
