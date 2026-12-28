using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Extraction;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Extraction.DocketExtractionTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Extraction;

/// <summary>
/// Task 506 (ADR-018, ADR-032, NFR-09): the Extraction area's registration. Flag off (the default) resolves the Null-Object and never
/// constructs <see cref="DocketExtractionAi"/> or the AI primitives it needs; flag on resolves the real facade.
/// </summary>
public class RulesModuleExtractionRegistrationTests
{
    private sealed class PrimitiveProbe
    {
        public int Built;
    }

    private static ServiceProvider Build(Dictionary<string, string?> settings, PrimitiveProbe probe)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration).AddRulesModule();
        services.AddScoped(_ =>
        {
            probe.Built++;
            return Mock.Of<IActionResolver>();
        });
        services.AddScoped(_ =>
        {
            probe.Built++;
            return Mock.Of<IActionRunner>();
        });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public static TheoryData<string?> FlagOffSettings => new() { null, "false", "False" };

    [Theory]
    [MemberData(nameof(FlagOffSettings))]
    public async Task FlagOff_ResolvesTheNullObject_AndNeverBuildsOrCallsTheRealFacade(string? enabled)
    {
        var probe = new PrimitiveProbe();
        var settings = new Dictionary<string, string?>();
        if (enabled is not null)
        {
            settings["Rules:Extraction:Enabled"] = enabled;
        }

        await using var provider = Build(settings, probe);
        await using var scope = provider.CreateAsyncScope();

        var extraction = scope.ServiceProvider.GetRequiredService<IDocketExtractionAi>();
        var result = await extraction.ExtractAsync(Request());
        var viaExtractor = await scope.ServiceProvider.GetRequiredService<DocketFieldExtractor>()
            .ExtractAsync(Catalog.NonFinal(), new DocketExtractionSource { SourceId = Guid.NewGuid(), SourceKind = DocketSourceKind.Document, Parts = Parts() });

        extraction.Should().BeOfType<NullDocketExtractionAi>();
        result.Outcome.Should().Be(DocketExtractionOutcome.Disabled);
        viaExtractor.Outcome.Should().Be(DocketExtractionOutcome.Disabled);
        probe.Built.Should().Be(0, "with the flag off, DocketExtractionAi and the AI primitives it needs are never constructed");
    }

    [Fact]
    public async Task FlagOn_ResolvesTheRealFacade()
    {
        var probe = new PrimitiveProbe();
        await using var provider = Build(new() { ["Rules:Extraction:Enabled"] = "true" }, probe);
        await using var scope = provider.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<IDocketExtractionAi>().Should().BeOfType<DocketExtractionAi>();
        probe.Built.Should().Be(2);
    }

    [Fact]
    public async Task TheOptions_DefaultToOff_FastTier_And60000Characters()
    {
        await using var provider = Build(new(), new PrimitiveProbe());

        var options = provider.GetRequiredService<IOptions<DocketExtractionOptions>>().Value;

        options.Enabled.Should().BeFalse();
        options.PinnedModelTier.Should().Be(AiModelTier.Fast);
        options.MaxSourceCharacters.Should().Be(60_000);
    }

    [Theory]
    [InlineData("999")]
    [InlineData("400001")]
    public async Task AnOutOfRangeSourceCap_FailsValidation(string cap)
    {
        await using var provider = Build(new() { ["Rules:Extraction:MaxSourceCharacters"] = cap }, new PrimitiveProbe());

        var act = () => provider.GetRequiredService<IOptions<DocketExtractionOptions>>().Value;

        act.Should().Throw<OptionsValidationException>();
    }
}
