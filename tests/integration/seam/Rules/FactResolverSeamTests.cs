using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;
using FactKind = Spaarke.Rules.Evaluation.FactKind;

namespace Sprk.Bff.Api.Tests.Seam.Rules;

/// <summary>
/// The fact resolver seam (spaarke-rules-engine-r1 task 400, FR-03, FR-18): the production selector, resolvers and mapper over the real
/// golden fixtures of <c>content/docketing/golden/facts/</c> (task 011), with a hand-written IP source behind the ADR-018 flag.
/// </summary>
public sealed class FactResolverSeamTests
{
    public static TheoryData<string> Fixtures()
    {
        var data = new TheoryData<string>();
        foreach (var name in RulesFactTestSupport.FixtureNames())
        {
            data.Add(name);
        }

        return data;
    }

    private static FixtureFactResolver FixtureReader(string? directory = null) => RulesFactTestSupport.FixtureReader(directory);

    private static (FactResolverSelector Selector, FakeIpFactSource Ip) Selector(bool ipEnabled)
    {
        var ip = new FakeIpFactSource();
        var selector = new FactResolverSelector(
            RulesFactTestSupport.Options(ipEnabled),
            new IpFactResolver(ip, NullLogger<IpFactResolver>.Instance),
            FixtureReader());
        return (selector, ip);
    }

    [Fact]
    public void FixtureFolder_HoldsTheElevenFixturesOfTask011()
    {
        RulesFactTestSupport.FixtureNames().Should().HaveCount(11);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task Resolve_EachGoldenFixture_ReturnsItAsASnapshot(string fixture)
    {
        var document = RulesFactTestSupport.Document(fixture);
        var rightId = RulesFactTestSupport.RightIdOf(fixture);

        var result = await FixtureReader().ResolveAsync(RulesFactTestSupport.Request(rightId));

        result.Status.Should().Be(FactResolutionStatus.Resolved);
        var snapshot = result.Snapshot!;
        snapshot.Source.Should().Be(FactSource.Fixture);
        snapshot.RightId.Should().Be(rightId);
        snapshot.ContractVersion.Should().Be(document.GetProperty("contractVersion").GetString());
        snapshot.AsOf.Should().Be(RulesFactTestSupport.AsOf, "the snapshot instant is the request's input, not the fixture's own asOf");
        snapshot.Facts.TryGet("asset.ipType", out var ipType).Should().BeTrue();
        ipType.Text.Should().Be(document.GetProperty("ipType").GetString());
        snapshot.Facts.TryGet("asset.filingType.code", out var filingType).Should().BeTrue();
        filingType.Text.Should().Be(document.GetProperty("filingType").GetProperty("code").GetString());
        snapshot.Facts.Names.Should().NotContain(name => name.Contains("_fixture", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task Resolve_EachGoldenFixture_ListsExactlyItsNullFactsAndNeverDefaultsThem(string fixture)
    {
        var rightId = RulesFactTestSupport.RightIdOf(fixture);

        var snapshot = (await FixtureReader().ResolveAsync(RulesFactTestSupport.Request(rightId))).Snapshot!;

        var heldAsNull = snapshot.Facts.Names
            .Where(name => snapshot.Facts.TryGet(name, out var value) && value.Kind == FactKind.Null)
            .Order(StringComparer.Ordinal)
            .ToList();
        snapshot.NullFacts.Select(f => f.Name).Should().Equal(heldAsNull);
        snapshot.NullFacts.Should().OnlyContain(f => f.Name.StartsWith("asset.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Resolve_PlannedRightWithNoFilingDate_ReportsTheFilingDateUnknownAndDoesNotDefaultIt()
    {
        var rightId = RulesFactTestSupport.RightIdOf("patent-planned-null-facts");

        var snapshot = (await FixtureReader().ResolveAsync(RulesFactTestSupport.Request(rightId))).Snapshot!;

        snapshot.Facts.TryGet("asset.dates.filing", out var filing).Should().BeTrue();
        filing.Kind.Should().Be(FactKind.Null);
        snapshot.UnknownFacts.Should().Contain(new[] { "asset.dates.filing", "asset.numbers.identityNumber", "asset.language", "asset.claimsCount" });
        snapshot.NullFacts.Single(f => f.Name == "asset.markForm").Meaning.Should().Be(NullFactMeaning.NotApplicable);
        snapshot.NullFacts.Single(f => f.Name == "asset.status.closedReasonCode").Meaning.Should().Be(NullFactMeaning.NotApplicable);
        snapshot.Facts.TryGet("asset.numbers.identityDiscriminator", out var discriminator).Should().BeTrue();
        discriminator.Text.Should().Be("BASE", "a contract fact that is never null stays as read");
    }

    [Fact]
    public async Task Resolve_UsNationalPhase_PassesOnlyTheClaimedOutgoingLink()
    {
        var rightId = RulesFactTestSupport.RightIdOf("pct-family-us-national-phase");

        var snapshot = (await FixtureReader().ResolveAsync(RulesFactTestSupport.Request(rightId))).Snapshot!;

        snapshot.Facts.Links.Should().ContainSingle();
        snapshot.Facts.Links[0].LinkTypeCode.Should().Be("US_PROVISIONAL_BENEFIT");
        snapshot.Facts.Links[0].Date.Should().Be(new LocalDate(2024, 1, 15));
    }

    [Fact]
    public async Task Resolve_UnknownRightId_IsNotFound()
    {
        var result = await FixtureReader().ResolveAsync(RulesFactTestSupport.Request(Guid.NewGuid()));

        result.Should().BeSameAs(FactResolution.NotFound);
    }

    [Fact]
    public async Task Resolve_NamedFamily_MustBeTheRightsFamily()
    {
        var rightId = RulesFactTestSupport.RightIdOf("pct-family-us-national-phase");
        var familyId = Guid.Parse(RulesFactTestSupport.Document("pct-family-us-national-phase").GetProperty("family").GetProperty("id").GetString()!);

        var inFamily = await FixtureReader().ResolveAsync(RulesFactTestSupport.Request(rightId, familyId: familyId));
        var otherFamily = await FixtureReader().ResolveAsync(RulesFactTestSupport.Request(rightId, familyId: Guid.NewGuid()));

        inFamily.Status.Should().Be(FactResolutionStatus.Resolved);
        otherFamily.Should().BeSameAs(FactResolution.NotFound);
    }

    [Fact]
    public async Task Resolve_FixtureFolderMissing_FailsLoudlyNotWithNotFound()
    {
        var reader = FixtureReader(Path.Combine(RulesFactTestSupport.FixtureDirectory, "does-not-exist"));

        var act = () => reader.ResolveAsync(RulesFactTestSupport.Request(Guid.NewGuid()));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("Rules:Facts:FixtureDirectory");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("")]
    public async Task Resolve_OutsideDevelopmentAndTesting_RefusesRatherThanAnswerNotFound(string environment)
    {
        // R4a-6: a fixture folder in a real environment would make every real right "not found", silently left out.
        var reader = RulesFactTestSupport.FixtureReader(environment: environment);
        var rightId = RulesFactTestSupport.RightIdOf("trademark-us-application");

        var act = () => reader.ResolveAsync(RulesFactTestSupport.Request(rightId));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("Development and Testing");
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task Resolve_InDevelopmentOrTesting_Answers(string environment)
    {
        var rightId = RulesFactTestSupport.RightIdOf("trademark-us-application");

        var result = await RulesFactTestSupport.FixtureReader(environment: environment).ResolveAsync(RulesFactTestSupport.Request(rightId));

        result.Status.Should().Be(FactResolutionStatus.Resolved);
    }

    [Fact]
    public void Selector_FlagOffInProduction_FailsWhereItIsSelected()
    {
        var act = () => new FactResolverSelector(
            RulesFactTestSupport.Options(ipAdapterEnabled: false),
            new IpFactResolver(new FakeIpFactSource(), NullLogger<IpFactResolver>.Instance),
            RulesFactTestSupport.FixtureReader(environment: "Production"));

        act.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("Rules:Facts:IpAdapterEnabled");
    }

    [Fact]
    public async Task Selector_FlagOnInProduction_IsBuiltAndReadsTheIpSource()
    {
        var ip = new FakeIpFactSource();
        var rightId = RulesFactTestSupport.RightIdOf("trademark-us-application");
        ip.Serve(rightId, RulesFactTestSupport.Document("trademark-us-application"));
        var selector = new FactResolverSelector(
            RulesFactTestSupport.Options(ipAdapterEnabled: true),
            new IpFactResolver(ip, NullLogger<IpFactResolver>.Instance),
            RulesFactTestSupport.FixtureReader(environment: "Production"));

        var result = await selector.ResolveAsync(RulesFactTestSupport.Request(rightId));

        result.Snapshot!.Source.Should().Be(FactSource.Ip);
    }

    [Fact]
    public async Task Resolve_FixtureFileThatIsNotJson_FailsNamingTheFile()
    {
        // R4a-7: the error names the file (and never the content).
        var folder = Directory.CreateTempSubdirectory("rules-facts-");
        try
        {
            File.Copy(Path.Combine(RulesFactTestSupport.FixtureDirectory, "trademark-us-application.json"), Path.Combine(folder.FullName, "good.json"));
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "broken.json"), "{ not json");

            var act = () => RulesFactTestSupport.FixtureReader(folder.FullName).ResolveAsync(RulesFactTestSupport.Request(Guid.NewGuid()));

            (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("'broken.json'");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Resolve_FixtureFileWithARepeatedProperty_FailsNamingTheFileAndThePath()
    {
        var folder = Directory.CreateTempSubdirectory("rules-facts-");
        try
        {
            var text = await File.ReadAllTextAsync(Path.Combine(RulesFactTestSupport.FixtureDirectory, "trademark-us-application.json"));
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "repeated.json"), text.Replace("\"ipType\": \"TRADEMARK\",", "\"ipType\": \"TRADEMARK\", \"ipType\": \"PATENT\",", StringComparison.Ordinal));

            var act = () => RulesFactTestSupport.FixtureReader(folder.FullName).ResolveAsync(RulesFactTestSupport.Request(Guid.NewGuid()));

            var thrown = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
            thrown.Message.Should().Contain("'repeated.json'").And.Contain("asset.ipType");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Resolve_RightWithNoParent_ReadsTheParentsFactsAsNullAndNotApplicable()
    {
        // R4a-2: the fixture has "parent": null; a rule's matchesNull test on asset.parent.officeSt3Code must see null, not a missing fact.
        var rightId = RulesFactTestSupport.RightIdOf("trademark-us-application");

        var snapshot = (await FixtureReader().ResolveAsync(RulesFactTestSupport.Request(rightId))).Snapshot!;

        snapshot.Facts.TryGet("asset.parent.officeSt3Code", out var office).Should().BeTrue();
        office.Kind.Should().Be(FactKind.Null);
        snapshot.NullFacts.Single(f => f.Name == "asset.parent.officeSt3Code").Meaning.Should().Be(NullFactMeaning.NotApplicable);
        snapshot.UnknownFacts.Should().NotContain(name => name.StartsWith("asset.parent", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Selector_FlagOffByDefault_NeverCallsTheIpAdapterAndAnswersFromFixtures()
    {
        var ip = new FakeIpFactSource();
        var selector = new FactResolverSelector(
            Microsoft.Extensions.Options.Options.Create(new FactResolverOptions { FixtureDirectory = RulesFactTestSupport.FixtureDirectory }),
            new IpFactResolver(ip, NullLogger<IpFactResolver>.Instance),
            FixtureReader());
        var rightId = RulesFactTestSupport.RightIdOf("trademark-us-application");
        ip.Serve(rightId, RulesFactTestSupport.Document("trademark-us-application"));

        var result = await selector.ResolveAsync(RulesFactTestSupport.Request(rightId));

        ip.Calls.Should().BeEmpty();
        result.Snapshot!.Source.Should().Be(FactSource.Fixture);
    }

    [Fact]
    public async Task Selector_FlagOn_ReadsTheIpSourceOnceWithTheCallersOwnIdentityAndAsOf()
    {
        var (selector, ip) = Selector(ipEnabled: true);
        var rightId = RulesFactTestSupport.RightIdOf("trademark-us-application");
        ip.Serve(rightId, RulesFactTestSupport.Document("trademark-us-application"));
        var caller = RulesFactTestSupport.User("user-b");

        var result = await selector.ResolveAsync(RulesFactTestSupport.Request(rightId, caller));

        result.Snapshot!.Source.Should().Be(FactSource.Ip);
        ip.Calls.Should().ContainSingle();
        ip.Calls[0].Caller.Should().BeSameAs(caller);
        ip.Calls[0].AsOf.Should().Be(RulesFactTestSupport.AsOf);
        ip.Calls[0].RightId.Should().Be(rightId);
    }
}
