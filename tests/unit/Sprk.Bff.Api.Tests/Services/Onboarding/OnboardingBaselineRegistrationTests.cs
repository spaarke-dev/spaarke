using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>spaarke-data-onboarding-r1 task 045: the two job handlers of the baseline pass resolve in the real host. One that does not would stop
/// every job, because the processor resolves them all.</summary>
public sealed class OnboardingBaselineRegistrationTests(CustomWebAppFactory factory) : IClassFixture<CustomWebAppFactory>
{
    [Fact]
    public void TheRealContainer_GivesOneHandlerForEachJobTypeOfThePass()
    {
        using var scope = factory.Services.CreateScope();

        var handlers = scope.ServiceProvider.GetServices<IJobHandler>().ToList();

        handlers.Should().ContainSingle(h => h.JobType == OnboardingBaselinePassJobHandler.JobTypeName).Which.Should().BeOfType<OnboardingBaselinePassJobHandler>();
        handlers.Should().ContainSingle(h => h.JobType == OnboardingBaselineCatchUp.JobTypeName).Which.Should().BeOfType<OnboardingBaselineCatchUp>();
    }
}
