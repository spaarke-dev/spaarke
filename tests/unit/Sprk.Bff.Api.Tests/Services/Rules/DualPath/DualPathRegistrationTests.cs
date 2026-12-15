using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Intake.DualPath;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.DualPath;

/// <summary>spaarke-rules-engine-r1 task 510 (ADR-010): the DualPath area registers its verifier in <c>RulesModule.DualPath.cs</c> only, as a concrete with no dependencies.</summary>
public sealed class DualPathRegistrationTests
{
    [Fact(DisplayName = "510: the module registers the verifier once, as a concrete singleton that resolves with no other registration")]
    public void AddRulesModule_RegistersTheVerifier()
    {
        var services = new ServiceCollection();

        services.AddRulesModule();

        var descriptor = services.Where(d => d.ServiceType == typeof(DualPathVerifier)).Should().ContainSingle().Subject;
        descriptor.ImplementationType.Should().Be<DualPathVerifier>();
        descriptor.Lifetime.Should().Be(ServiceLifetime.Singleton);

        // It needs nothing else: a bare container resolves it (no store, no clock, no AI client).
        var bare = new ServiceCollection();
        bare.AddSingleton<DualPathVerifier>();
        using var provider = bare.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredService<DualPathVerifier>().Should().NotBeNull();
    }

    [Fact(DisplayName = "510: the verifier takes no dependencies (it cannot reach a store, a clock or an AI model)")]
    public void TheVerifier_HasOnlyTheDefaultConstructor()
    {
        typeof(DualPathVerifier).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Should().ContainSingle().Which.GetParameters().Should().BeEmpty();
    }
}
