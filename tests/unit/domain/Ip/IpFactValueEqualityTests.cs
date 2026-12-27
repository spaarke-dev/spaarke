using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029e (deferred item 2): the list-valued IP fact records compare by their elements, so a host that loads one
/// key twice gets the same value, not "two loads disagree"; a different list still disagrees.
/// </summary>
public class IpFactValueEqualityTests
{
    private static readonly Guid Id = Guid.Parse("a0290000-0000-4000-8000-0000000000e1");

    private static IpFilingType FilingType(params string[] offices) => new(
        Id, "US-PAT-APP", 659490000, [.. offices], IpTreatyGroup.Pct, IpParentRule.None, ["XX-PAT-APP"], false, ["PRIORITY"], ["FILED"]);

    public static TheoryData<object, object, object> Pairs() => new()
    {
        { new IpLinkCodes(["PRIORITY", "PARENT"]), new IpLinkCodes(["PRIORITY", "PARENT"]), new IpLinkCodes(["PARENT", "PRIORITY"]) },
        { new IpLinkTypeFacts("PRIORITY", [1L, 2L]), new IpLinkTypeFacts("PRIORITY", [1L, 2L]), new IpLinkTypeFacts("PRIORITY", [1L]) },
        {
            new IpInventorOrders([new IpInventorOrder(Id, Id, null, 1)]), new IpInventorOrders([new IpInventorOrder(Id, Id, null, 1)]),
            new IpInventorOrders([new IpInventorOrder(Id, Id, null, 2)])
        },
        { FilingType("US"), FilingType("US"), FilingType("US", "CA") },
        {
            IpCallerRead<IReadOnlyList<IpFilingType>>.Of([FilingType("US")]), IpCallerRead<IReadOnlyList<IpFilingType>>.Of([FilingType("US")]),
            IpCallerRead<IReadOnlyList<IpFilingType>>.Of([FilingType("CA")])
        },
        { IpCallerRead<IpLinkCodes>.Of(new IpLinkCodes(["A"])), IpCallerRead<IpLinkCodes>.Of(new IpLinkCodes(["A"])), IpCallerRead<IpLinkCodes>.Unreadable },
    };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void TwoSeparatelyBuiltEqualValues_AreEqual_WithTheSameHash_AndADifferentOneIsNot(object first, object same, object different)
    {
        first.Should().Be(same);
        first.GetHashCode().Should().Be(same.GetHashCode());
        first.Should().NotBe(different);
    }

    [Fact]
    public void AHostLoadingOneKeyTwice_GetsTheSameValue_AndADifferentAnswerStillDisagrees()
    {
        var builder = new ReferenceSnapshot.Builder()
            .AddLoaded(IpRuleFacts.ExistingLinkTypes, [Id], new Dictionary<Guid, IpCallerRead<IpLinkCodes>>
            {
                [Id] = IpCallerRead<IpLinkCodes>.Of(new IpLinkCodes(["PRIORITY"])),
            });

        var again = () => builder.AddLoaded(IpRuleFacts.ExistingLinkTypes, [Id], new Dictionary<Guid, IpCallerRead<IpLinkCodes>>
        {
            [Id] = IpCallerRead<IpLinkCodes>.Of(new IpLinkCodes(["PRIORITY"])),
        });
        again.Should().NotThrow("the same links read twice are the same fact");

        var other = () => builder.AddLoaded(IpRuleFacts.ExistingLinkTypes, [Id], new Dictionary<Guid, IpCallerRead<IpLinkCodes>>
        {
            [Id] = IpCallerRead<IpLinkCodes>.Of(new IpLinkCodes(["PARENT"])),
        });
        other.Should().Throw<InvalidOperationException>("two loads that really disagree still fail the chunk closed");
    }
}
