using FluentAssertions;
using Moq;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Extraction;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Extraction.DocketExtractionTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Extraction;

/// <summary>Catalog Action types for the extraction tests.</summary>
internal static class Catalog
{
    public static CatalogActionType NonFinal() => new(
        Code,
        "Non-final Office action mailed",
        CatalogActionKind.Office,
        new ContentScope(["US"], [], []),
        RecordsFact: null,
        Facts:
        [
            new CatalogDeclaredFact("responsePeriod", CatalogFactType.Period, Required: true),
            new CatalogDeclaredFact("entitySize", CatalogFactType.Code, Required: false),
            new CatalogDeclaredFact("claimsCount", CatalogFactType.Integer, Required: false),
        ],
        MigratedFrom: []);
}

/// <summary>Task 506: the rules-side entry asks for exactly the catalog Action type's declared facts.</summary>
public class DocketFieldExtractorTests
{
    [Fact]
    public void Describe_CarriesTheCatalogCode_Label_Kind_AndDeclaredFactsInOrder()
    {
        var descriptor = DocketFieldExtractor.Describe(Catalog.NonFinal());

        descriptor.Code.Should().Be(Code);
        descriptor.Label.Should().Be("Non-final Office action mailed");
        descriptor.Kind.Should().Be("office");
        descriptor.Facts.Should().Equal(
            new DocketFactDeclaration("responsePeriod", DocketFactType.Period, true),
            new DocketFactDeclaration("entitySize", DocketFactType.Code, false),
            new DocketFactDeclaration("claimsCount", DocketFactType.Integer, false));
    }

    [Theory]
    [InlineData(CatalogFactType.Date, DocketFactType.Date)]
    [InlineData(CatalogFactType.Period, DocketFactType.Period)]
    [InlineData(CatalogFactType.Code, DocketFactType.Code)]
    [InlineData(CatalogFactType.CodeList, DocketFactType.CodeList)]
    [InlineData(CatalogFactType.Integer, DocketFactType.Integer)]
    [InlineData(CatalogFactType.Boolean, DocketFactType.Boolean)]
    public void Describe_MapsEveryCatalogFactType(CatalogFactType catalog, DocketFactType expected)
    {
        var type = Catalog.NonFinal() with { Facts = [new CatalogDeclaredFact("f", catalog, false)] };

        DocketFieldExtractor.Describe(type).Facts.Single().Type.Should().Be(expected);
    }

    [Fact]
    public void EveryCatalogFactType_IsMapped()
    {
        foreach (var value in Enum.GetValues<CatalogFactType>())
        {
            var type = Catalog.NonFinal() with { Facts = [new CatalogDeclaredFact("f", value, false)] };

            var act = () => DocketFieldExtractor.Describe(type);

            act.Should().NotThrow($"catalog fact type {value} needs an extraction type");
        }
    }

    [Fact]
    public async Task ExtractAsync_PassesTheSourceThrough_WithTheCatalogDescriptor()
    {
        var extraction = new Mock<IDocketExtractionAi>();
        DocketExtractionRequest? sent = null;
        extraction.Setup(e => e.ExtractAsync(It.IsAny<DocketExtractionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<DocketExtractionRequest, CancellationToken>((r, _) => sent = r)
            .ReturnsAsync(DocketExtractionResult.NoExtraction(DocketExtractionOutcome.Disabled));
        var source = new DocketExtractionSource
        {
            SourceId = Guid.Parse("11111111-2222-4333-8444-555555555555"),
            SourceKind = DocketSourceKind.Attachment,
            Parts = Parts(),
            NumberKinds = ["applicationNumber"],
            SentAt = DateTimeOffset.UnixEpoch,
            TenantId = "t",
            CorrelationId = "c",
        };

        await new DocketFieldExtractor(extraction.Object).ExtractAsync(Catalog.NonFinal(), source);

        sent!.SourceId.Should().Be(source.SourceId);
        sent.SourceKind.Should().Be(DocketSourceKind.Attachment);
        sent.Parts.Should().BeSameAs(source.Parts);
        sent.ActionType.Should().BeEquivalentTo(DocketFieldExtractor.Describe(Catalog.NonFinal()));
        sent.NumberKinds.Should().Equal("applicationNumber");
        sent.SentAt.Should().Be(DateTimeOffset.UnixEpoch);
        sent.TenantId.Should().Be("t");
        sent.CorrelationId.Should().Be("c");
    }
}
