using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Infrastructure.DI;

/// <summary>
/// The host's one <see cref="LandingColumnProbe"/> (<c>GraphModule</c>), asked by the record family reader and the stored file reads: it
/// answers from the entity service's column metadata, a fault answers "present", and both readers resolve with it. Built from the REAL host
/// composition with only the entity service doubled.
/// </summary>
public sealed class LandingColumnProbeRegistrationTests : IClassFixture<CustomWebAppFactory>
{
    private readonly CustomWebAppFactory _factory;

    public LandingColumnProbeRegistrationTests(CustomWebAppFactory factory) => _factory = factory;

    [Fact(DisplayName = "The registered probe reads the entity service's column metadata; a faulting metadata read answers present; its readers resolve")]
    public async Task TheHostsProbe_AnswersFromColumnMetadata()
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.GetColumnMetadataAsync("sprk_storedfile", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, ColumnMetadata>
            {
                ["sprk_invoice"] = new("sprk_invoice", "Lookup", IsValidForUpdate: true, IsSecured: false, MaxLength: null),
            });
        entities.Setup(e => e.GetColumnMetadataAsync("sprk_decisionrecord", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("metadata read timed out"));
        using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGenericEntityService>();
            services.AddSingleton(entities.Object);
        }));

        var probe = host.Services.GetRequiredService<LandingColumnProbe>();

        (await probe.ExistsAsync("sprk_storedfile", "sprk_invoice")).Should().BeTrue();
        (await probe.ExistsAsync("sprk_storedfile", "sprk_importbatch")).Should().BeFalse();
        (await probe.ExistsAsync("sprk_decisionrecord", "sprk_regardingimportbatch")).Should().BeTrue("a probe that faults never answers absent");
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<LandingColumnProbe>().Should().BeSameAs(probe, "one remembered answer per process");
        scope.ServiceProvider.GetRequiredService<RecordFamilyReader>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<StoredFileService>().Should().NotBeNull();
    }
}
