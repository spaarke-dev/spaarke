using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029e (DEF-24, #4043): what the IP module hands a registry host: every entry, a loader for every fact kind
/// the BFF can read, and the kinds only the host supplies; and the two set-rule loaders (stored links, stored inventor links).
/// </summary>
public class IpInvariantRegistrationTests
{
    private static readonly Guid RightId = Guid.Parse("a0290000-0000-4000-8000-0000000000f1");
    private static readonly Guid Family = Guid.Parse("a0290000-0000-4000-8000-0000000000f2");
    private static readonly Guid Link = Guid.Parse("a0290000-0000-4000-8000-0000000000f3");

    private static IpInvariantReads Reads(
        IpRuleFactLoaders.LinkCodesReader? links = null, IpPartyRules.PartySiblings? parties = null) => new(
        (_, _, _, _) => throw new InvalidOperationException("no record read expected"),
        (_, _, _, _) => throw new InvalidOperationException("no siblings read expected"),
        links ?? ((_, _) => Task.FromResult<IReadOnlyList<string>?>(null)),
        parties ?? ((_, _, _) => Task.FromResult<IReadOnlyList<IpPartyRules.InventorLink>?>(null)),
        new IpNumberReads((_, _, _, _) => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException()),
        DateTimeOffset.UnixEpoch);

    /// <summary>Every IP fact kind declared in the shared library (the static kind fields of <see cref="IpRuleFacts"/> and <see cref="IpFacts"/>).</summary>
    private static IReadOnlyList<ReferenceFactKind> AllKinds() =>
        new[] { typeof(IpRuleFacts), typeof(IpFacts) }
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(f => typeof(ReferenceFactKind).IsAssignableFrom(f.FieldType))
            .Select(f => (ReferenceFactKind)f.GetValue(null)!)
            .ToList();

    [Fact]
    public void TheLoadersAndTheHostSuppliedKinds_CoverEveryIpFactKind_ExactlyOnce()
    {
        var loaded = IpInvariantRegistration.Loaders(Reads()).Select(l => l.Kind).ToList();

        loaded.Should().OnlyHaveUniqueItems("one loader per kind per host (contract)");
        loaded.Should().NotIntersectWith(IpInvariantRegistration.HostSuppliedKinds);
        loaded.Concat(IpInvariantRegistration.HostSuppliedKinds).Should().BeEquivalentTo(AllKinds(),
            "a kind with no loader would leave every row that asks it undecided");
    }

    [Fact]
    public void TheEntries_AreEveryIpInvariant_InPipelineOrder()
    {
        IpInvariantRegistration.Entries.Select(e => (e.TableLogicalName, e.Order, e.Invariant.Name)).Should().Equal(
            ("sprk_ipfamily", 100, IpReferenceNumberDerivation.Instance.Name),
            ("sprk_ipfamily", 100, IpNumberCollisionCheck.Instance.Name),
            ("sprk_ipright", 100, IpReferenceNumberDerivation.Instance.Name),
            ("sprk_ipright", 200, IpIdentityDerivation.RegistrationName),
            ("sprk_ipright", 300, IpStatusDerivation.RegistrationName),
            ("sprk_ipright", 100, IpNumberCollisionCheck.Instance.Name),
            ("sprk_ipright", 200, IpFamilyRequiredCheck.Instance.Name),
            ("sprk_ipright", 300, IpClassificationCheck.Instance.Name),
            ("sprk_iprightlink", 100, IpLinkDerivation.RegistrationName),
            ("sprk_iprightlink", 100, IpLinkCheck.RegistrationName),
            ("sprk_ipinventorlink", 100, IpPartyRowCheck.RegistrationName),
            ("sprk_ipinventorlink", 200, IpInventorOrderCheck.RegistrationName),
            ("sprk_ipownership", 100, IpPartyRowCheck.RegistrationName));
    }

    [Fact]
    public async Task TheStoredLinksLoader_ReadsThroughTheHostsReader_AndAMissingAnswerIsUnreadable_NeverNone()
    {
        var reads = Reads(links: (id, _) => Task.FromResult<IReadOnlyList<string>?>(id == RightId ? ["PRIORITY"] : null));
        var loaders = new IpRuleFactLoaders(reads.Records, reads.Siblings, reads.Links, reads.Parties);

        var snapshot = await loaders.LoadAsync([IpRuleFacts.ExistingLinkTypes.For(RightId)], CancellationToken.None);
        snapshot.Lookup(IpRuleFacts.ExistingLinkTypes, RightId).TryGetValue(out var read).Should().BeTrue();
        read!.Value!.Codes.Should().Equal("PRIORITY");

        var other = Guid.NewGuid();
        var unanswered = await loaders.LoadAsync([IpRuleFacts.ExistingLinkTypes.For(other)], CancellationToken.None);
        unanswered.Lookup(IpRuleFacts.ExistingLinkTypes, other).TryGetValue(out var none).Should().BeTrue();
        none!.State.Should().Be(IpReadState.Unreadable);

        var withoutReader = new IpRuleFactLoaders(null, null);
        (await withoutReader.LoadAsync([IpRuleFacts.ExistingLinkTypes.For(RightId)], CancellationToken.None))
            .Lookup(IpRuleFacts.ExistingLinkTypes, RightId).TryGetValue(out var noReader).Should().BeTrue();
        noReader!.State.Should().Be(IpReadState.Unreadable, "the BFF write paths never ask it; a host that gives no reader fails closed");
    }

    [Fact]
    public async Task TheStoredInventorOrdersLoader_ReadsThroughTheHostsReader_AndAMissingAnswerIsUnreadable()
    {
        var target = new IpPartyTarget(Family, null);
        var reads = Reads(parties: (family, right, _) => Task.FromResult<IReadOnlyList<IpPartyRules.InventorLink>?>(
            family == Family && right is null ? [new IpPartyRules.InventorLink(Link, Guid.NewGuid(), Family, null, 2)] : null));
        var loaders = new IpRuleFactLoaders(reads.Records, reads.Siblings, reads.Links, reads.Parties);

        var snapshot = await loaders.LoadAsync([IpRuleFacts.InventorOrders.For(target)], CancellationToken.None);
        snapshot.Lookup(IpRuleFacts.InventorOrders, target).TryGetValue(out var read).Should().BeTrue();
        read!.Value!.Links.Should().Equal(new IpInventorOrder(Link, Family, null, 2));

        var both = new IpPartyTarget(Family, RightId);
        (await loaders.LoadAsync([IpRuleFacts.InventorOrders.For(both)], CancellationToken.None))
            .Lookup(IpRuleFacts.InventorOrders, both).TryGetValue(out var unreadable).Should().BeTrue();
        unreadable!.State.Should().Be(IpReadState.Unreadable);
    }

    [Fact]
    public async Task TheCallerLinkCodesReader_ReadsTheRightsLinks_AndFailsClosedOnAPagedOrFailedAnswer()
    {
        static DataverseUserResponse Ok(object body) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body));
        var user = new Mock<IDataverseUserClient>();
        string? asked = null;
        user.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((path, _) => asked = path)
            .ReturnsAsync(Ok(new { value = new object[] { new { sprk_LinkTypeId = new { sprk_code = "PRIORITY" } }, new { } } }));

        (await IpInvariantRegistration.LinkCodes(user.Object)(RightId, CancellationToken.None)).Should().Equal("PRIORITY");
        asked.Should().Contain($"_sprk_fromrightid_value eq {RightId:D}");

        user.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new Dictionary<string, object> { ["value"] = Array.Empty<object>(), ["@odata.nextLink"] = "next" }));
        (await IpInvariantRegistration.LinkCodes(user.Object)(RightId, CancellationToken.None)).Should().BeNull("a paged answer is not all the links");

        user.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseUserResponse { StatusCode = 500, IsSuccess = false });
        (await IpInvariantRegistration.LinkCodes(user.Object)(RightId, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task AHost_LoadingTheEntriesFacts_WithTheseLoaders_DecidesARequiredLinkFromTheStoredLinks()
    {
        // The required-link core end to end over the registration: the stored link the host's reader returns satisfies it.
        var reads = Reads(links: (_, _) => Task.FromResult<IReadOnlyList<string>?>(["PRIORITY"]));
        var byKind = IpInvariantRegistration.Loaders(reads).ToDictionary(l => l.Kind);
        byKind.Should().ContainKey(IpRuleFacts.ExistingLinkTypes);
        IpInvariantRegistration.HostSuppliedKinds.Should().Contain(IpRuleFacts.StagedLinkTypes);

        var loaders = new IpRuleFactLoaders(reads.Records, reads.Siblings, reads.Links, reads.Parties);
        var stored = await loaders.LoadAsync([IpRuleFacts.ExistingLinkTypes.For(RightId)], CancellationToken.None);
        var snapshot = new ReferenceSnapshot.Builder()
            .AddLoaded(IpRuleFacts.ExistingLinkTypes, [RightId], new Dictionary<Guid, IpCallerRead<IpLinkCodes>>
            {
                [RightId] = stored.Lookup(IpRuleFacts.ExistingLinkTypes, RightId).TryGetValue(out var v) ? v! : IpCallerRead<IpLinkCodes>.Unreadable,
            })
            .AddLoaded(IpRuleFacts.StagedLinkTypes, [RightId], new Dictionary<Guid, IpLinkCodes>())
            .Build();

        IpLinks.LinkCodes(snapshot, RightId, "its classification", out var codes).Should().BeNull();
        codes.Should().Equal("PRIORITY");
    }
}
