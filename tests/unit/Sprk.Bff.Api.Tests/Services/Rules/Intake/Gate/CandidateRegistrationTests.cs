using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>spaarke-rules-engine-r1 task 500 (ADR-010, ADR-032): the Intake area registers its entry points and fail-closed defaults in <c>RulesModule.Intake.cs</c> only.</summary>
public sealed class CandidateRegistrationTests
{
    private static ServiceDescriptor Single(IServiceCollection services, Type serviceType) =>
        services.Where(d => d.ServiceType == serviceType).Should().ContainSingle().Subject;

    [Fact(DisplayName = "500: the module registers the intake and the dispositions, and the seams default to the fail-closed Null Objects")]
    public void AddRulesModule_RegistersTheIntakeArea()
    {
        var services = new ServiceCollection();

        services.AddRulesModule();

        Single(services, typeof(CandidateIntake)).ImplementationType.Should().Be<CandidateIntake>();
        Single(services, typeof(CandidateDispositions)).ImplementationType.Should().Be<CandidateDispositions>();
        Single(services, typeof(ICandidateStore)).ImplementationType.Should().Be<UnavailableCandidateStore>();
        Single(services, typeof(ICandidateActionRecorder)).ImplementationType.Should().Be<UnavailableCandidateActionRecorder>();
        Single(services, typeof(ICandidateAccess)).ImplementationType.Should().Be<FactResolverCandidateAccess>();
    }

    [Fact(DisplayName = "500: an adapter registered after the module replaces the Null Object (the last registration is the one resolved)")]
    public void AnAdapterRegisteredLater_Replaces_TheDefault()
    {
        var services = new ServiceCollection();
        services.AddRulesModule();

        services.AddScoped<ICandidateStore, InMemoryCandidateStore>();

        services.Last(d => d.ServiceType == typeof(ICandidateStore)).ImplementationType.Should().Be<InMemoryCandidateStore>();
    }
}
