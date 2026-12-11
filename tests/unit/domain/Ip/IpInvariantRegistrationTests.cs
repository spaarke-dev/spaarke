using System.Reflection;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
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

    private static IpInvariantReads Reads(Func<QueryExpression, CancellationToken, Task<EntityCollection>>? query = null) => new(
        (_, _, _, _) => throw new InvalidOperationException("no record read expected"),
        (_, _, _, _) => throw new InvalidOperationException("no siblings read expected"),
        new IpNumberReads((_, _, _, _) => throw new InvalidOperationException(),
            query ?? ((_, _) => throw new InvalidOperationException("no query expected"))),
        DateTimeOffset.UnixEpoch);

    private static async Task<IReferenceSnapshot> LoadAsync<TKey, TValue>(
        IpInvariantReads reads, ReferenceFactKind<TKey, TValue> kind, params TKey[] keys) where TKey : notnull
    {
        var loader = IpInvariantRegistration.Loaders(reads).Single(l => l.Kind == kind);
        var builder = new ReferenceSnapshot.Builder();
        await loader.LoadIntoAsync([.. keys.Cast<object>()],
            new InvariantWriteContext(new InvariantPrincipal.SystemPrincipal("test"), correlationId: null), builder, CancellationToken.None);
        return builder.Build();
    }

    private static TValue Value<TKey, TValue>(IReferenceSnapshot refs, ReferenceFactKind<TKey, TValue> kind, TKey key) where TKey : notnull
    {
        refs.Lookup(kind, key).TryGetValue(out var value).Should().BeTrue();
        return value!;
    }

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
            ("sprk_ipownership", 100, IpPartyRowCheck.RegistrationName),
            ("sprk_iptrademarkclass", 100, IpClassDesignCheck.RegistrationName),
            ("sprk_ipdesignitem", 100, IpClassDesignCheck.RegistrationName));
    }

    [Fact]
    public async Task TheStoredLinksLoader_ReadsAChunkInOneSetQuery_AndAFailedOrPagedQueryIsUnreadable_NeverNone()
    {
        var other = Guid.NewGuid();
        var queries = new List<QueryExpression>();
        var reads = Reads((q, _) =>
        {
            queries.Add(q);
            var link = new Entity(IpLinks.LinkTable, Link) { [IpLinks.FromRightColumn] = new EntityReference("sprk_ipright", RightId) };
            link["linktype." + IpLinks.LinkTypeCodeColumn] = new AliasedValue(IpLinks.LinkTypeTable, IpLinks.LinkTypeCodeColumn, "PRIORITY");
            return Task.FromResult(new EntityCollection([link]));
        });

        var refs = await LoadAsync(reads, IpRuleFacts.ExistingLinkTypes, RightId, other);
        queries.Should().ContainSingle("one set query per chunk, not one per right");
        queries[0].Criteria.Conditions.Single().Values.Should().BeEquivalentTo(new object[] { RightId, other });
        Value(refs, IpRuleFacts.ExistingLinkTypes, RightId).Value!.Codes.Should().Equal("PRIORITY");
        Value(refs, IpRuleFacts.ExistingLinkTypes, other).Value!.Codes.Should().BeEmpty("a right with no stored links has none");

        var paged = Reads((_, _) => Task.FromResult(new EntityCollection { MoreRecords = true }));
        Value(await LoadAsync(paged, IpRuleFacts.ExistingLinkTypes, RightId), IpRuleFacts.ExistingLinkTypes, RightId)
            .State.Should().Be(IpReadState.Unreadable, "a paged answer is not all the links");
        var failed = Reads((_, _) => throw new InvalidOperationException("down"));
        Value(await LoadAsync(failed, IpRuleFacts.ExistingLinkTypes, RightId), IpRuleFacts.ExistingLinkTypes, RightId)
            .State.Should().Be(IpReadState.Unreadable);
    }

    [Fact]
    public async Task TheStoredInventorOrdersLoader_ReadsByRightOrFamily_InSetQueries_AndAnOddTargetIsUnreadable()
    {
        var target = new IpPartyTarget(Family, null);
        var both = new IpPartyTarget(Family, RightId);
        var queries = new List<QueryExpression>();
        var reads = Reads((q, _) =>
        {
            queries.Add(q);
            var row = new Entity(IpParties.InventorLinkTable, Link)
            {
                [IpParties.FamilyColumn] = new EntityReference("sprk_ipfamily", Family),
                [IpParties.OrderColumn] = 2,
            };
            return Task.FromResult(new EntityCollection([row]));
        });

        var refs = await LoadAsync(reads, IpRuleFacts.InventorOrders, target, both);
        queries.Should().ContainSingle().Which.Criteria.Conditions.Single().AttributeName.Should().Be(IpParties.FamilyColumn);
        Value(refs, IpRuleFacts.InventorOrders, target).Value!.Links.Should().Equal(new IpInventorOrder(Link, Family, null, 2));
        Value(refs, IpRuleFacts.InventorOrders, both).State.Should().Be(IpReadState.Unreadable);
    }

    [Fact]
    public async Task TheRightIpTypeLoader_ReadsAChunkInOneSetQuery_AndAnUnreturnedRightIsNotFound()
    {
        var missing = Guid.NewGuid();
        var queries = 0;
        var reads = Reads((_, _) =>
        {
            queries++;
            return Task.FromResult(new EntityCollection(
                [new Entity("sprk_ipright", RightId) { [IpNumbering.IpTypeColumn] = new OptionSetValue(659490000) }]));
        });

        var refs = await LoadAsync(reads, IpRuleFacts.RightIpType, RightId, missing);
        queries.Should().Be(1);
        Value(refs, IpRuleFacts.RightIpType, RightId).Value!.IpType.Should().Be(659490000);
        refs.Lookup(IpRuleFacts.RightIpType, missing).TryGetValue(out _).Should().BeFalse("a right the query did not return does not exist");
    }

    [Fact]
    public async Task AHost_LoadingTheStoredLinks_WithTheseLoaders_DecidesARequiredLinkFromThem()
    {
        // The required-link core over the registration's loader: the stored link the host's query returns satisfies it.
        var reads = Reads((_, _) =>
        {
            var link = new Entity(IpLinks.LinkTable, Link) { [IpLinks.FromRightColumn] = new EntityReference("sprk_ipright", RightId) };
            link["linktype." + IpLinks.LinkTypeCodeColumn] = new AliasedValue(IpLinks.LinkTypeTable, IpLinks.LinkTypeCodeColumn, "PRIORITY");
            return Task.FromResult(new EntityCollection([link]));
        });
        IpInvariantRegistration.HostSuppliedKinds.Should().Contain(IpRuleFacts.StagedLinkTypes);

        var stored = await LoadAsync(reads, IpRuleFacts.ExistingLinkTypes, RightId);
        var snapshot = new ReferenceSnapshot.Builder()
            .AddLoaded(IpRuleFacts.ExistingLinkTypes, [RightId], new Dictionary<Guid, IpCallerRead<IpLinkCodes>>
            {
                [RightId] = Value(stored, IpRuleFacts.ExistingLinkTypes, RightId),
            })
            .AddLoaded(IpRuleFacts.StagedLinkTypes, [RightId], new Dictionary<Guid, IpLinkCodes>())
            .Build();

        IpLinks.LinkCodes(snapshot, RightId, "its classification", out var codes).Should().BeNull();
        codes.Should().Equal("PRIORITY");
    }
}
