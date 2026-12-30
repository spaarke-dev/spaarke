using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.SystemAlerts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// <c>SystemAlerts:Enabled</c> as the running API reads it (admin-monitoring-list-r1 FR-02 to FR-07, FR-20). One class per setting, because
/// a different configuration is a different host and a class has one host (docs/standards/TEST-ARCHITECTURE.md, #4046). This class: not set.
/// </summary>
public sealed class SystemAlertsDefaultHostTests(CustomWebAppFactory host) : IClassFixture<CustomWebAppFactory>
{
    [Fact]
    public async Task Host_WithoutTheSetting_StartsAndWritesNoAlert() =>
        (await SystemAlertHost.RaiseAsync(host)).Should().BeEmpty("the setting is off by default");
}

/// <summary>The same API with the alerts turned on.</summary>
public sealed class SystemAlertsEnabledHostTests(SystemAlertsEnabledHostTests.AlertsOnHost host)
    : IClassFixture<SystemAlertsEnabledHostTests.AlertsOnHost>
{
    public sealed class AlertsOnHost : CustomWebAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("SystemAlerts:Enabled", "true");
            builder.UseSetting("SystemAlerts:AdministratorTeamId", ""); // as in the settings template: no group
        }
    }

    [Fact]
    public async Task Host_WithTheSettingOn_StartsAndWritesTheAlert() =>
        (await SystemAlertHost.RaiseAsync(host)).Should().Equal(nameof(IGenericEntityService.RetrieveAsync), nameof(IGenericEntityService.CreateAsync));
}

internal static class SystemAlertHost
{
    private const string Table = "sprk_systemalert";

    /// <summary>Starts the host, raises through its own service, and returns the Dataverse calls that named the alert table.</summary>
    internal static async Task<IReadOnlyList<string>> RaiseAsync(CustomWebAppFactory host)
    {
        using var client = host.CreateClient();
        (await client.GetAsync("/healthz")).StatusCode.Should().Be(HttpStatusCode.OK);

        var job = AlertSubject.Job(new BackgroundJobDefinition("rules-miss-sweep", "Docketing Date-Passed Sweep", "Test", true, "0 6 * * *", null))!;
        await host.Services.GetRequiredService<SystemAlertService>()
            .RaiseAsync(SystemAlertCode.JobsFailed, job, reason: SystemAlertReason.RunFailed, correlationId: "run-1");

        return Mock.Get(host.Services.GetRequiredService<IDataverseService>()).Invocations
            .Where(call => call.Arguments[0] is Table or Entity { LogicalName: Table })
            .Select(call => call.Method.Name)
            .ToList();
    }
}
