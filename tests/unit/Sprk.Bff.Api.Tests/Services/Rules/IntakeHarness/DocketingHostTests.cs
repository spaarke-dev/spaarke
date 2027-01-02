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
/// So the docketing harness has to be buildable in the real host with docket candidates on. With them off, the tests that make every handler on
/// <see cref="CustomWebAppFactory"/> cover it.</summary>
public sealed class DocketingHostTests(DocketingHostTests.CandidatesOnHost host) : IClassFixture<DocketingHostTests.CandidatesOnHost>
{
    /// <summary>The application with docket candidates on and its scopes checked.</summary>
    public sealed class CandidatesOnHost : CustomWebAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Rules:DocketCandidates:Enabled", "true");
            builder.UseDefaultServiceProvider(options => options.ValidateScopes = true);
        }
    }

    [Fact]
    public void TheRealContainer_MakesEveryJobHandler_WithTheDocketingHarness()
    {
        using var scope = host.Services.CreateScope();

        scope.ServiceProvider.GetServices<IJobHandler>().OfType<IntakeRunJobHandler>().Should().ContainSingle();

        scope.ServiceProvider.GetServices<IIntakeHarness>().OfType<DocketingIntakeHarness>().Should().ContainSingle();
        scope.ServiceProvider.GetRequiredService<ICandidateStore>().Should().BeOfType<DataverseCandidateStore>("the setting reached the host");
    }
}
