using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Infrastructure.DI;

/// <summary>
/// The host's one <see cref="LandingColumnProbe"/> (<c>GraphModule</c>), asked by the record family reader and the stored file reads: it
/// answers from the entity service's column metadata, a fault answers "present". Built from the REAL host
/// composition with only the entity service doubled.
/// </summary>
public sealed class LandingColumnProbeRegistrationTests : IClassFixture<LandingColumnProbeRegistrationTests.Host>
{
    private readonly Host _host;

    public LandingColumnProbeRegistrationTests(Host host) => _host = host;

    [Fact(DisplayName = "The registered probe reads the entity service's column metadata; a faulting metadata read answers present")]
    public async Task TheHostsProbe_AnswersFromColumnMetadata()
    {
        var probe = _host.Services.GetRequiredService<LandingColumnProbe>();

        (await probe.ExistsAsync("sprk_storedfile", "sprk_invoice")).Should().BeTrue();
        (await probe.ExistsAsync("sprk_storedfile", "sprk_importbatch")).Should().BeFalse();
        (await probe.ExistsAsync("sprk_decisionrecord", "sprk_regardingimportbatch")).Should().BeTrue("a probe that faults never answers absent");
    }

    /// <summary>The real host with the entity service doubled; one per class.</summary>
    public sealed class Host : CustomWebAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                var entities = new Mock<IGenericEntityService>();
                entities.Setup(e => e.GetColumnMetadataAsync("sprk_storedfile", It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new Dictionary<string, ColumnMetadata>
                    {
                        ["sprk_invoice"] = new("sprk_invoice", "Lookup", IsValidForUpdate: true, IsSecured: false, MaxLength: null),
                    });
                entities.Setup(e => e.GetColumnMetadataAsync("sprk_decisionrecord", It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException("metadata read timed out"));
                services.RemoveAll<IGenericEntityService>();
                services.AddSingleton(entities.Object);
            });
        }
    }
}
