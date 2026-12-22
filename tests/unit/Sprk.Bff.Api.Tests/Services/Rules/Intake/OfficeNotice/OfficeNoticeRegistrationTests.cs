using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Communication.Engine.Detectors;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice.OfficeNoticeTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

/// <summary>spaarke-rules-engine-r1 task 505 (ADR-010, ADR-018, ADR-032): the registration of the OfficeNotice area and its one line in the Communication module.</summary>
public sealed class OfficeNoticeRegistrationTests
{
    private static ServiceProvider Build(Dictionary<string, string?>? settings = null, Action<IServiceCollection>? after = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration).AddRulesModule();
        after?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Fact(DisplayName = "FR-31 (ADR-018): the flag is off unless Rules:OfficeNotice:Enabled is set")]
    public void TheFlagIsOffByDefault()
    {
        using var off = Build();
        using var on = Build(new() { ["Rules:OfficeNotice:Enabled"] = "true" });

        off.GetRequiredService<IOptions<OfficeNoticeOptions>>().Value.Enabled.Should().BeFalse();
        on.GetRequiredService<IOptions<OfficeNoticeOptions>>().Value.Enabled.Should().BeTrue();
    }

    [Fact(DisplayName = "FR-31 (ADR-032): the seams default to the fail-closed Null Objects, and an adapter registered later wins")]
    public async Task TheSeamsDefaultToNullObjectsAndALaterAdapterWins()
    {
        await using var defaults = Build();
        await using var scope = defaults.CreateAsyncScope();
        var matcher = scope.ServiceProvider.GetRequiredService<IOfficeNumberMatcher>();
        var suggester = scope.ServiceProvider.GetRequiredService<IOfficeAssetSuggester>();

        matcher.Should().BeOfType<UnavailableOfficeNumberMatcher>();
        (await matcher.MatchAsync("US", "18/402,684", OfficeNumberKind.Application, default)).Outcome.Should().Be(OfficeNumberMatchOutcome.None);
        suggester.Should().BeOfType<NullOfficeAssetSuggester>();
        (await suggester.SuggestAsync(new AssetSuggestionRequest("comm-1", "US"), default)).Should().BeEmpty();

        await using var adapted = Build(after: services => services.AddScoped<IOfficeNumberMatcher>(_ => new FakeNumberMatcher((_, _, _) => NoMatch())));
        await using var adaptedScope = adapted.CreateAsyncScope();
        adaptedScope.ServiceProvider.GetRequiredService<IOfficeNumberMatcher>().Should().BeOfType<FakeNumberMatcher>();
    }

    [Fact(DisplayName = "FR-31: the detector and its signal-map holder are singletons, one instance for the engine and the processor")]
    public void TheDetectorIsASingleton()
    {
        using var provider = Build();

        provider.GetRequiredService<OfficeNoticeDetector>().Should().BeSameAs(provider.GetRequiredService<OfficeNoticeDetector>());
        provider.GetRequiredService<OfficeSignalMapSource>().Should().BeSameAs(provider.GetRequiredService<OfficeSignalMapSource>());
    }

    [Fact(DisplayName = "FR-31: the Communication module puts the same detector instance into rung 3's detector set, after the four existing ones")]
    public void TheCommunicationModuleRegistersTheSameDetector()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration);
        services.AddRulesModule();
        services.AddCommunicationModule(configuration);

        var descriptors = services.Where(d => d.ServiceType == typeof(IStructuralDetector)).ToList();

        descriptors.Should().HaveCount(5, "the four existing detectors and the office-notice detector");
        descriptors.Last().ImplementationFactory.Should().NotBeNull("the office-notice line resolves the one registered detector");
        descriptors.Last().Lifetime.Should().Be(ServiceLifetime.Singleton);
        descriptors.Take(4).Should().OnlyContain(d => d.ImplementationType != null && d.ImplementationType != typeof(OfficeNoticeDetector));
    }
}
