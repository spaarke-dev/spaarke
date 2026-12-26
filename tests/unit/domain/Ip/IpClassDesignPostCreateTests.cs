using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 051 (FR-12; coordinator review of 2026-12-11): the post-create rule that closes the race between two
/// concurrent creates at a one-class (one-design) office. Each create passes the pre-write count before the other's row lands; after
/// the create the right's rows are listed again as the app, and a row that is not alone at a flagged office is refused (the create
/// path then removes it). The store is in memory and each test interleaves the two creates step by step.
/// </summary>
public class IpClassDesignPostCreateTests
{
    private static readonly Guid RightId = Guid.Parse("a0510000-0000-4000-8000-0000000000e1");
    private static readonly Guid OneClassOffice = Guid.Parse("a0510000-0000-4000-8000-0000000000e2");
    private static readonly Guid FreeOffice = Guid.Parse("a0510000-0000-4000-8000-0000000000e3");
    private static readonly Guid OneDesignOffice = Guid.Parse("a0510000-0000-4000-8000-0000000000e4");
    private static readonly Guid RowA = Guid.Parse("a0510000-0000-4000-8000-0000000000a1");
    private static readonly Guid RowB = Guid.Parse("a0510000-0000-4000-8000-0000000000b1");

    /// <summary>One Dataverse: the rows of the class and design tables, with the right and its office.</summary>
    private sealed class Store
    {
        public Guid Office { get; init; } = OneClassOffice;
        public long IpType { get; init; } = IpClassDesign.TrademarkIpType;
        public Dictionary<string, List<Guid>> Rows { get; } = new() { [IpClassDesign.ClassTable] = [], [IpClassDesign.DesignItemTable] = [] };
        public bool Paged { get; set; }
        public bool RightUnreadable { get; set; }

        public IGenericEntityService Entities()
        {
            var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
            mock.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string[] _, CancellationToken _) =>
                {
                    if (RightUnreadable)
                        throw new InvalidOperationException("scripted read fault");
                    if (table == "sprk_ipright" && id == RightId)
                        return Task.FromResult(new Entity(table, id) { ["sprk_iptype"] = IpType, ["_sprk_officeid_value"] = Office.ToString() });
                    if (table == "sprk_countryregion_ref")
                    {
                        return Task.FromResult(new Entity(table, id)
                        {
                            ["sprk_st3code"] = id == FreeOffice ? "XF" : "XT",
                            ["sprk_officekind"] = 1L,
                            ["sprk_oneclassperapplication"] = id == OneClassOffice,
                            ["sprk_onedesignperapplication"] = id == OneDesignOffice,
                        });
                    }

                    return Task.FromResult<Entity>(null!);
                });
            mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(new EntityCollection(
                    Rows[query.EntityName].Select(id => new Entity(query.EntityName, id)).ToList())
                { MoreRecords = Paged }));
            return mock.Object;
        }
    }

    private static DataverseWriteItemMapper.MappedItem Item() => new("""{"sprk_niceclass":9}""", [])
    {
        Lookups = [new DataverseWriteItemMapper.MappedLookup("sprk_rightid", "sprk_ipright", "sprk_iprights", RightId)],
    };

    private static Task<PreWriteResult> PostCreate(Store store, string table, Guid id) =>
        IpClassDesignRules.PostCreateRule.Check(new PostCreateRow(table, id, Item(), store.Entities()), CancellationToken.None);

    /// <summary>The create path's whole step: the rule, and the removal of a refused row.</summary>
    private static async Task<PreWriteResult> PostCreateAndRemove(Store store, string table, Guid id)
    {
        var result = await PostCreate(store, table, id);
        if (result.Refusal is not null)
            store.Rows[table].Remove(id);
        return result;
    }

    [Fact]
    public async Task ARowAloneAtAOneClassOffice_Stays()
    {
        var store = new Store();
        store.Rows[IpClassDesign.ClassTable].Add(RowA);

        (await PostCreate(store, IpClassDesign.ClassTable, RowA)).Refusal.Should().BeNull();
    }

    [Fact]
    public async Task TheRaceWhereBothRowsLandBeforeEitherChecks_RefusesBoth_SoNeitherSurvivesAlongsideTheOther()
    {
        // Both creates passed the pre-write count (an empty list) and wrote; now each lists the right's rows again.
        var store = new Store();
        store.Rows[IpClassDesign.ClassTable].AddRange([RowA, RowB]);

        // Both list before either removes its row (the interleaving), then each removes its own.
        var a = await PostCreate(store, IpClassDesign.ClassTable, RowA);
        var b = await PostCreate(store, IpClassDesign.ClassTable, RowB);
        store.Rows[IpClassDesign.ClassTable].RemoveAll(id => (id == RowA && a.Refusal is not null) || (id == RowB && b.Refusal is not null));

        a.Refusal!.Code.Should().Be(IpRefusalCodes.SingleClassExceeded);
        b.Refusal!.Code.Should().Be(IpRefusalCodes.SingleClassExceeded);
        store.Rows[IpClassDesign.ClassTable].Should().BeEmpty("the safe outcome: nothing past the limit stays, and one create repeated then succeeds");
    }

    [Fact]
    public async Task TheRaceWhereTheFirstChecksBeforeTheSecondLands_KeepsTheFirst_AndRemovesTheSecond()
    {
        var store = new Store();
        store.Rows[IpClassDesign.ClassTable].Add(RowA);
        var a = await PostCreateAndRemove(store, IpClassDesign.ClassTable, RowA); // A lists before B has landed: alone
        store.Rows[IpClassDesign.ClassTable].Add(RowB);                           // B lands, and lists
        var b = await PostCreateAndRemove(store, IpClassDesign.ClassTable, RowB);

        a.Refusal.Should().BeNull();
        b.Refusal!.Code.Should().Be(IpRefusalCodes.SingleClassExceeded);
        store.Rows[IpClassDesign.ClassTable].Should().Equal(RowA);
    }

    [Fact]
    public async Task APreWriteCheckThatSawNoRow_AdmitsBothRacers_AndOnlyThePostCreateStepStopsTheSecond()
    {
        // The pre-write count of both racers: an empty list. Both are admitted (the gap this step closes).
        var store = new Store();
        IpClassDesignRules.Siblings noneYet = (_, _, _) => Task.FromResult<IReadOnlyList<Guid>?>([]);
        var row = IpRuleRow.FromMapped(IpClassDesign.ClassTable, Item()) with { ClassDesignSiblings = noneYet };
        Task<PreWriteResult> PreWrite() => IpClassDesignRules.CheckAsync(row, (t, id, c, ct) =>
            store.Entities().RetrieveAsync(t, id, c, ct)!, CancellationToken.None);
        (await PreWrite()).Refusal.Should().BeNull("racer A sees nothing yet");
        (await PreWrite()).Refusal.Should().BeNull("racer B sees nothing yet either: the race");

        store.Rows[IpClassDesign.ClassTable].AddRange([RowA, RowB]);
        (await PostCreate(store, IpClassDesign.ClassTable, RowB)).Refusal!.Code.Should().Be(IpRefusalCodes.SingleClassExceeded);
    }

    [Fact]
    public async Task ADesignItemBesideAnother_AtAOneDesignOffice_IsRefused_ButAClassRowBesideAnotherAtThatOfficeIsNot()
    {
        var store = new Store { Office = OneDesignOffice, IpType = IpClassDesign.DesignIpType };
        store.Rows[IpClassDesign.DesignItemTable].AddRange([RowA, RowB]);

        (await PostCreate(store, IpClassDesign.DesignItemTable, RowA)).Refusal!.Code.Should().Be(IpRefusalCodes.SingleDesignExceeded);

        var tm = new Store { Office = OneDesignOffice };
        tm.Rows[IpClassDesign.ClassTable].AddRange([RowA, RowB]);
        (await PostCreate(tm, IpClassDesign.ClassTable, RowA)).Refusal.Should().BeNull("the one-design flag says nothing about class rows");
    }

    [Fact]
    public async Task AtAnOfficeWithNoFlag_ManyRowsStay_AndTheRowsAreNeverListed()
    {
        var store = new Store { Office = FreeOffice };
        store.Rows[IpClassDesign.ClassTable].AddRange([RowA, RowB]);

        (await PostCreate(store, IpClassDesign.ClassTable, RowA)).Refusal.Should().BeNull();
    }

    [Fact]
    public async Task AListThatIsPaged_OrARightThatCannotBeRead_IsARefusal_NeverAdmitted()
    {
        var paged = new Store { Paged = true };
        paged.Rows[IpClassDesign.ClassTable].Add(RowA);
        (await PostCreate(paged, IpClassDesign.ClassTable, RowA)).Refusal.Should().NotBeNull("a page of the rows is not all of them");

        var unreadable = new Store { RightUnreadable = true };
        unreadable.Rows[IpClassDesign.ClassTable].Add(RowA);
        await FluentActions.Awaiting(() => PostCreate(unreadable, IpClassDesign.ClassTable, RowA))
            .Should().ThrowAsync<InvalidOperationException>("a read that faults propagates, and the create path removes the row on a faulted check");
    }

    [Theory]
    [InlineData("sprk_iptrademarkclass")]
    [InlineData("sprk_ipdesignitem")]
    public void BothTablesRegisterThePostCreateRule(string table) =>
        RecordTableRules.Get(table).PostCreateRules.Should().ContainSingle().Which.Should().BeSameAs(IpClassDesignRules.PostCreateRule);
}
