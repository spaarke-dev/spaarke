using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ip.Engine;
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

    [Fact(DisplayName = "405b part 2: the real registration builds the completion intake (scoped, one concrete class) and by default it answers Unavailable, switched off; with the setting on it goes past the switch (control)")]
    public async Task TheCompletionIntake_IsRegistered_AndOffByDefault()
    {
        var invalid = new IpRenewalCompletion(
            "1.6.0", Guid.Empty, Guid.Empty, null, 1, IpRenewalOutcomeKind.Completed, "PAID", default, "SYSTEM", null, default);
        foreach (var (configuration, code) in new[]
                 {
                     (new Dictionary<string, string?>(), IpRenewalCompletionCodes.SwitchedOff), (Configured("true"), IpRenewalCompletionCodes.InvalidRequest),
                 })
        {
            using var services = Services(configuration);
            using var scope = services.CreateScope();
            var intake = scope.ServiceProvider.GetRequiredService<IpRenewalCompletionIntake>();

            (await intake.RaiseAsync(invalid, "corr", CancellationToken.None)).Code.Should().Be(code);
            scope.ServiceProvider.GetRequiredService<IpRenewalCompletionIntake>().Should().BeSameAs(intake);
            using var other = services.CreateScope();
            other.ServiceProvider.GetRequiredService<IpRenewalCompletionIntake>().Should().NotBeSameAs(intake);
        }
    }

    [Theory(DisplayName = "405ad: the real registration builds the correction intake (scoped, one concrete class), and it does not ask the switch: in both positions an invalid raise is refused as invalid")]
    [InlineData("true")]
    [InlineData("false")]
    public async Task TheCorrectionIntake_IsRegistered_AndDoesNotAskTheSwitch(string value)
    {
        using var services = Services(Configured(value));
        using var scope = services.CreateScope();
        var intake = scope.ServiceProvider.GetRequiredService<IpRenewalCorrectionIntake>();

        var result = await intake.RaiseAsync(
            new IpClosedByMistakeRaise("1.9.0", Guid.Empty, Guid.Empty, null, 1, Guid.Empty, null, null, default, default, default), "corr", CancellationToken.None);

        result.Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.InvalidRequest));
        scope.ServiceProvider.GetRequiredService<IpRenewalCorrectionIntake>().Should().BeSameAs(intake);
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
