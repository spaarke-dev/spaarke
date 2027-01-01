using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.IntakeHarness;

/// <summary>spaarke-rules-engine-r1 task 511: the job processor makes every handler for each message, and the intake run handler makes every harness.
/// So the docketing harness has to be buildable in the real host (<see cref="CustomWebAppFactory"/>), with docket candidates on as well as off.</summary>
public sealed class DocketingHostTests(CustomWebAppFactory factory) : IClassFixture<CustomWebAppFactory>
{
    [Theory]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void TheRealContainer_MakesEveryJobHandler_WithTheDocketingHarness(string setting, bool isStored)
    {
        using var host = factory.WithWebHostBuilder(builder => builder
            .UseSetting("Rules:DocketCandidates:Enabled", setting)
            .UseDefaultServiceProvider(options => options.ValidateScopes = true));
        using var scope = host.Services.CreateScope();

        scope.ServiceProvider.GetServices<IJobHandler>().OfType<IntakeRunJobHandler>().Should().ContainSingle();

        scope.ServiceProvider.GetServices<IIntakeHarness>().OfType<DocketingIntakeHarness>().Should().ContainSingle();
        (scope.ServiceProvider.GetRequiredService<ICandidateStore>() is DataverseCandidateStore).Should().Be(isStored, "the setting reached the host");
    }
}
