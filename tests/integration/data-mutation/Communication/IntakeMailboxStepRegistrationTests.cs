// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: spaarke-intake-pipeline-r1 task 040. While the email door is on, a step the host cannot build stops every inbound email's
//     job; the door's other tests build the step themselves.

using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Services.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public sealed class IntakeMailboxStepRegistrationTests(CustomWebAppFactory factory) : IClassFixture<CustomWebAppFactory>
{
    [Fact]
    public void TheRealContainer_BuildsTheEmailDoor_AndItIsOff()
    {
        using var validating = factory.WithWebHostBuilder(builder =>
            builder.UseDefaultServiceProvider(options => options.ValidateScopes = true));
        using var scope = validating.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<IntakeMailboxStep>().IsOn.Should().BeFalse("it ships off");
    }
}
