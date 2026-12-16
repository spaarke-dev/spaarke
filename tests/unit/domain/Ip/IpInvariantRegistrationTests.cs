using System.Reflection;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029e (DEF-24, #4043): what the IP module hands a registry host: every entry, a loader for every fact kind
/// the BFF can read, and the kinds only the host supplies; and the two set-rule loaders (stored links, stored inventor links). Task
/// 029f: at their home in <c>Spaarke.Dataverse.Ip.Registration</c>, with the host's app-only reads built from one query function
/// (<see cref="IpInvariantReads.FromQuery"/>), so a host needs no BFF type.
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

    // ── Task 029f: the reads of a host that reads app-only through one query function ───────────────────────────────

    private static readonly Guid FilingTypeId = Guid.Parse("a0290000-0000-4000-8000-0000000000f4");

    [Fact]
    public async Task FromQuery_ReadsARecordByItsIdColumn_AsOneRowQuery_WithTheLogicalLookupName()
    {
        var queries = new List<QueryExpression>();
        var reads = IpInvariantReads.FromQuery((q, _) =>
        {
            queries.Add(q);
            return Task.FromResult(new EntityCollection(q.Criteria.Conditions[0].Values[0] is Guid id && id == RightId
                ? [new Entity(q.EntityName, RightId) { ["sprk_iprightid"] = RightId, ["sprk_filingtypeid"] = new EntityReference(IpNumbering.FilingTypeTable, FilingTypeId) }]
                : []));
        }, DateTimeOffset.UnixEpoch);

        var found = await reads.Records(IpNumbering.RightTable, RightId, [IpFilingTypeReader.LookupSelect(IpNumbering.FilingTypeColumn)], CancellationToken.None);
        var missing = await reads.Records(IpNumbering.RightTable, Guid.NewGuid(), ["sprk_code"], CancellationToken.None);

        queries[0].EntityName.Should().Be(IpNumbering.RightTable);
        queries[0].TopCount.Should().Be(1);
        queries[0].ColumnSet.Columns.Should().BeEquivalentTo([IpNumbering.FilingTypeColumn], "a Web API lookup name is asked as the column");
        queries[0].Criteria.Conditions.Single().AttributeName.Should().Be("sprk_iprightid");
        IpFilingTypeReader.LookupOf(found!, IpNumbering.FilingTypeColumn).Should().Be(FilingTypeId, "the typed lookup parses as the Web API's text did");
        missing.Should().BeNull("a record the query does not return does not exist");
    }

    [Fact]
    public async Task FromQuery_Siblings_AskTheNonGenericRowsOfOneIpTypeRouteAndKind_AndAFailedOrPagedAnswerIsNull()
    {
        QueryExpression? asked = null;
        var reads = IpInvariantReads.FromQuery((q, _) =>
        {
            asked = q;
            return Task.FromResult(new EntityCollection([new Entity(IpNumbering.FilingTypeTable, FilingTypeId)]));
        }, DateTimeOffset.UnixEpoch);

        var rows = await reads.Siblings(659490000, 3, 4, CancellationToken.None);

        rows.Should().ContainSingle();
        asked!.EntityName.Should().Be(IpNumbering.FilingTypeTable);
        asked.Criteria.Conditions.Select(c => (c.AttributeName, c.Operator)).Should().Equal(
            ("sprk_iptype", ConditionOperator.Equal), ("sprk_route", ConditionOperator.Equal), ("sprk_filingkind", ConditionOperator.Equal),
            ("sprk_code", ConditionOperator.DoesNotBeginWith));
        asked.Criteria.Conditions[3].Values.Single().Should().Be(IpFilingType.GenericPrefix);

        var paged = IpInvariantReads.FromQuery((_, _) => Task.FromResult(new EntityCollection { MoreRecords = true }), DateTimeOffset.UnixEpoch);
        (await paged.Siblings(1, 2, 3, CancellationToken.None)).Should().BeNull("a paged answer is not all the siblings");
        var failed = IpInvariantReads.FromQuery((_, _) => throw new InvalidOperationException("down"), DateTimeOffset.UnixEpoch);
        (await failed.Siblings(1, 2, 3, CancellationToken.None)).Should().BeNull("a failed read is unreadable, never none");
    }

    [Fact]
    public async Task AHostBuiltFromOneQuery_LoadsAFilingTypeThroughTheRegistrationsLoaders_WithNoBffType()
    {
        var reads = IpInvariantReads.FromQuery((q, _) => Task.FromResult(new EntityCollection(q.EntityName == IpNumbering.FilingTypeTable
            ?
            [
                new Entity(q.EntityName, FilingTypeId)
                {
                    ["sprk_code"] = "US-PAT-APP",
                    ["sprk_iptype"] = new OptionSetValue(659490000),
                    ["sprk_treatygroup"] = new OptionSetValue((int)IpTreatyGroup.Pct),
                    ["sprk_parentrule"] = new OptionSetValue((int)IpParentRule.None),
                },
            ]
            : [])), DateTimeOffset.UnixEpoch);

        var refs = await LoadAsync(reads, IpRuleFacts.FilingType, FilingTypeId, Guid.NewGuid());

        var filingType = Value(refs, IpRuleFacts.FilingType, FilingTypeId);
        filingType.State.Should().Be(IpReadState.Read);
        filingType.Value!.Code.Should().Be("US-PAT-APP");
    }

    [Fact]
    public async Task TheBffRunPath_WithoutAContext_IsRefused_BecauseNothingInTheLibraryBuildsAPrincipal()
    {
        var loaders = new IpRuleFactLoaders(null, null);

        await FluentActions.Awaiting(() => loaders.LoadAsync([IpRuleFacts.Office.For(Guid.NewGuid())], CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();
    }
}
