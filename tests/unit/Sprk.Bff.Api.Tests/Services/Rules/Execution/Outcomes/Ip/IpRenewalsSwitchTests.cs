using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Notify;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405b: <c>Rules:IpRenewals:Enabled</c> on the REAL registration (<c>AddRulesModule</c>). With no configuration
/// the registry has no RaiseRenewal handler to give, so a build of master never calls IP's W3 until the setting is turned on. What the executor
/// then does with a plan is in <see cref="RaiseRenewalHandlerTests"/> ("405b switch").
/// </summary>
public sealed class IpRenewalsSwitchTests
{
    [Fact(DisplayName = "405b switch must-fire: the real registration with default configuration is OFF: no RaiseRenewal handler; every other kind's handler is unaffected")]
    public void DefaultConfiguration_IsOff()
    {
        using var off = Services([]);
        using var on = Services(Configured("true"));

        Status(off, IntentKind.RaiseRenewal).Should().Be(OutcomeHandlerStatus.NotAvailable);
        foreach (var kind in Enum.GetValues<IntentKind>().Where(k => k != IntentKind.RaiseRenewal))
            Status(off, kind).Should().Be(Status(on, kind), kind + " does not depend on the switch");
        Status(off, IntentKind.CreateTask).Should().Be(OutcomeHandlerStatus.Available, "the registry is the module's own, not an empty one");
        new IpRenewalsOptions().Enabled.Should().BeFalse("the class defaults to OFF too");
    }

    [Theory(DisplayName = "405b switch must-fire: an empty, unparseable or false value is OFF, never on and never a fault")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("false")]
    [InlineData("1")]
    [InlineData("yes")]
    [InlineData("on")]
    [InlineData("tru")]
    [InlineData("@Microsoft.KeyVault(SecretUri=https://x)")]
    public void AnythingButTrue_IsOff(string value)
    {
        using var services = Services(Configured(value));

        Status(services, IntentKind.RaiseRenewal).Should().Be(OutcomeHandlerStatus.NotAvailable);
    }

    [Theory(DisplayName = "405b switch must-fire: only an explicit true turns it on")]
    [InlineData("true")]
    [InlineData("True")]
    public void ExplicitTrue_IsOn(string value)
    {
        using var services = Services(Configured(value));

        Status(services, IntentKind.RaiseRenewal).Should().Be(OutcomeHandlerStatus.Available);
    }

    private static Dictionary<string, string?> Configured(string value) => new() { ["Rules:IpRenewals:Enabled"] = value };

    private static ServiceProvider Services(Dictionary<string, string?> configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(configuration).Build());
        services.AddRulesModule();
        services.AddNotifyHandlerStandIns();
        return services.BuildServiceProvider();
    }

    private static OutcomeHandlerStatus Status(IServiceProvider services, IntentKind kind)
    {
        using var scope = services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<OutcomeHandlerRegistry>().Resolve(kind).Status;
    }
}
