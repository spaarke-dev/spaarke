using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 051 (FR-12; design §5.5.6): the class row and design item write rules. Domain-logic tests (ADR-038): the
/// shared core and its BFF forwarder run over an in-memory reader and an in-memory sibling list, so nothing does I/O. The refusal
/// cases also follow <c>tests/fixtures/ip-module/negative-cases.json</c> (<c>neg-second-class-single-class-office</c>,
/// <c>neg-second-design-single-design-office</c>) and <c>single-class-office.json</c>, whose test offices XT (one class) and XU (one
/// design) are the offices used here.
/// </summary>
public class IpClassDesignRulesTests
{
    private static readonly Guid TrademarkRight = Guid.Parse("a0510000-0000-4000-8000-0000000000a1");
    private static readonly Guid DesignRight = Guid.Parse("a0510000-0000-4000-8000-0000000000a2");
    private static readonly Guid UsRight = Guid.Parse("a0510000-0000-4000-8000-0000000000a3");
    private static readonly Guid PatentRight = Guid.Parse("a0510000-0000-4000-8000-0000000000a4");
    private static readonly Guid OneClassOffice = Guid.Parse("a0510000-0000-4000-8000-0000000000b1");
    private static readonly Guid OneDesignOffice = Guid.Parse("a0510000-0000-4000-8000-0000000000b2");
    private static readonly Guid UsOffice = Guid.Parse("a0510000-0000-4000-8000-0000000000b3");
    private static readonly Guid FreeOffice = Guid.Parse("a0510000-0000-4000-8000-0000000000b4");
    private static readonly Guid StoredRow = Guid.Parse("a0510000-0000-4000-8000-0000000000c1");

    private const long Patent = 659490000;

    private static readonly Dictionary<Guid, (string Table, Entity Row)> World = Build();

    private static Dictionary<Guid, (string, Entity)> Build()
    {
        var rows = new Dictionary<Guid, (string, Entity)>();
        void Right(Guid id, long ipType, Guid? office)
        {
            var row = new Entity("sprk_ipright", id) { ["sprk_iptype"] = ipType };
            if (office is { } o)
                row["_sprk_officeid_value"] = o.ToString();
            rows[id] = ("sprk_ipright", row);
        }

        void Office(Guid id, string code, bool oneClass = false, bool oneDesign = false) =>
            rows[id] = ("sprk_countryregion_ref", new Entity("sprk_countryregion_ref", id)
            {
                ["sprk_st3code"] = code,
                ["sprk_officekind"] = 1L,
                ["sprk_oneclassperapplication"] = oneClass,
                ["sprk_onedesignperapplication"] = oneDesign,
            });

        Right(TrademarkRight, IpClassDesign.TrademarkIpType, OneClassOffice);
        Right(DesignRight, IpClassDesign.DesignIpType, OneDesignOffice);
        Right(UsRight, IpClassDesign.TrademarkIpType, UsOffice);
        Right(PatentRight, Patent, FreeOffice);
        Office(OneClassOffice, "XT", oneClass: true);
        Office(OneDesignOffice, "XU", oneDesign: true);
        Office(UsOffice, "US");
        Office(FreeOffice, "XF");
        return rows;
    }

    private static InvoiceFamilyCoreRecordGuard.RecordLookup Reader(Func<Guid, bool>? unreadable = null) => (table, id, _, _) =>
        Task.FromResult<Entity?>(unreadable?.Invoke(id) == true
            ? new Entity(table, id) // a row with no readable columns
            : World.TryGetValue(id, out var found) && found.Table == table ? Clone(found.Row) : null);

    private static Entity Clone(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var (key, value) in row.Attributes)
            copy[key] = value;
        return copy;
    }

    private static IpClassDesignRules.Siblings Siblings(params Guid[] existing) => (_, _, _) => Task.FromResult<IReadOnlyList<Guid>?>(existing);

    private static IpRuleRow Class(Guid right, long? basis = null, IpClassDesignRules.Siblings? siblings = null, Guid? self = null)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["sprk_rightid"] = right, ["sprk_niceclass"] = 9L };
        if (basis is not null)
            values["sprk_filingbasis"] = basis;
        return new IpRuleRow("sprk_iptrademarkclass", values) { ClassDesignSiblings = siblings, SelfId = self };
    }

    private static IpRuleRow Design(Guid right, IpClassDesignRules.Siblings? siblings = null, Guid? self = null) =>
        new("sprk_ipdesignitem", new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["sprk_rightid"] = right, ["sprk_itemnumber"] = 1L })
        {
            ClassDesignSiblings = siblings,
            SelfId = self,
        };

    private static Task<PreWriteResult> Check(IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read = null) =>
        IpClassDesignRules.CheckAsync(row, read ?? Reader(), CancellationToken.None);

    // =====================================================================================
    // Accepted shapes
    // =====================================================================================

    [Fact]
    public async Task USTrademarkRight_AcceptsTwoClassRows_WithDifferentFilingBases()
    {
        // 1(a) and 44(e) on the same right: the basis is per class, and the US office is not a single-class office.
        var first = await Check(Class(UsRight, basis: 100000000, siblings: Siblings()));
        var second = await Check(Class(UsRight, basis: 100000003, siblings: Siblings(StoredRow)));

        first.Refusal.Should().BeNull();
        second.Refusal.Should().BeNull("the US office has no one-class limit, and a filing basis is valid there");
    }

    [Fact]
    public async Task FirstClassRow_AtASingleClassOffice_IsAdmitted_AndTheFirstDesignItem_AtASingleDesignOffice()
    {
        (await Check(Class(TrademarkRight, siblings: Siblings()))).Refusal.Should().BeNull();
        (await Check(Design(DesignRight, siblings: Siblings()))).Refusal.Should().BeNull();
    }

    [Fact]
    public async Task AClassRowWithNoBasis_AtAnyOffice_IsAdmitted()
    {
        (await Check(Class(UsRight))).Refusal.Should().BeNull("an office with no one-class limit never asks for the rows already there");
    }

    [Fact]
    public async Task ARowOfAnotherTable_IsAdmitted_WithNoRead()
    {
        var reads = 0;
        InvoiceFamilyCoreRecordGuard.RecordLookup counting = (_, _, _, _) =>
        {
            reads++;
            return Task.FromResult<Entity?>(null);
        };

        var result = await Check(new IpRuleRow("sprk_ipright", new Dictionary<string, object?>()), counting);

        result.Refusal.Should().BeNull();
        reads.Should().Be(0);
    }

    // =====================================================================================
    // FR-12: one class or one design per application
    // =====================================================================================

    [Fact]
    public async Task SecondClassRow_AtAOneClassOffice_IsRefused_SingleClassExceeded()
    {
        var result = await Check(Class(TrademarkRight, siblings: Siblings(StoredRow)));

        result.Refusal.Should().NotBeNull();
        result.Refusal!.Code.Should().Be(IpErrorCodes.SingleClassExceeded);
        result.Refusal.IsUndecided.Should().BeFalse();
    }

    [Fact]
    public async Task SecondDesignItem_AtAOneDesignOffice_IsRefused_SingleDesignExceeded()
    {
        var result = await Check(Design(DesignRight, siblings: Siblings(StoredRow)));

        result.Refusal!.Code.Should().Be(IpErrorCodes.SingleDesignExceeded);
    }

    [Fact]
    public async Task TheOneClassRow_IsNotCountedAgainstItself()
    {
        // A changed form of the stored row (SelfId) sees only its own id: nothing else is on the right.
        (await Check(Class(TrademarkRight, siblings: Siblings(StoredRow), self: StoredRow))).Refusal.Should().BeNull();
        (await Check(Design(DesignRight, siblings: Siblings(StoredRow), self: StoredRow))).Refusal.Should().BeNull();
    }

    [Fact]
    public async Task APeerRow_OnAnotherRight_DoesNotCount()
    {
        // The sibling reader is asked for this right only; a one-design right with no row of its own is admitted.
        string? askedTable = null;
        Guid? askedRight = null;
        IpClassDesignRules.Siblings siblings = (table, right, _) =>
        {
            (askedTable, askedRight) = (table, right);
            return Task.FromResult<IReadOnlyList<Guid>?>([]);
        };

        (await Check(Design(DesignRight, siblings))).Refusal.Should().BeNull();
        askedTable.Should().Be("sprk_ipdesignitem");
        askedRight.Should().Be(DesignRight);
    }

    // =====================================================================================
    // Right type and filing basis
    // =====================================================================================

    [Fact]
    public async Task ClassRow_OnAPatentRight_IsRefused_AndADesignItemOnATrademarkRight()
    {
        var onPatent = await Check(Class(PatentRight, siblings: Siblings()));
        var designOnTrademark = await Check(Design(TrademarkRight, siblings: Siblings()));
        var classOnDesign = await Check(Class(DesignRight, siblings: Siblings()));

        onPatent.Refusal!.Code.Should().Be(IpErrorCodes.IpTypeMismatch);
        designOnTrademark.Refusal!.Code.Should().Be(IpErrorCodes.IpTypeMismatch);
        classOnDesign.Refusal!.Code.Should().Be(IpErrorCodes.IpTypeMismatch);
    }

    [Theory]
    [InlineData(100000000L)]
    [InlineData(100000001L)]
    [InlineData(100000002L)]
    [InlineData(100000003L)]
    [InlineData(100000004L)]
    public async Task AUSFilingBasis_OnANonUSRight_IsRefused(long basis)
    {
        var result = await Check(Class(TrademarkRight, basis, Siblings()));

        result.Refusal!.Code.Should().Be(IpRefusalCodes.FilingBasisInvalidAtOffice);
        result.Refusal.IsUndecided.Should().BeFalse();
    }

    [Fact]
    public async Task AFilingBasisInAnUnexpectedForm_IsStillABasis_SoItIsRefusedOnANonUSRight()
    {
        var row = Class(TrademarkRight, siblings: Siblings());
        var odd = row with { Values = new Dictionary<string, object?>(row.Values, StringComparer.OrdinalIgnoreCase) { ["sprk_filingbasis"] = "100000000" } };

        (await Check(odd)).Refusal!.Code.Should().Be(IpRefusalCodes.FilingBasisInvalidAtOffice);
    }
    // =====================================================================================
    // Fail closed (ADR-002)
    // =====================================================================================

    [Fact]
    public async Task WhenTheRightCannotBeRead_TheWriteIsRefused_Undecided()
    {
        var result = await Check(Class(TrademarkRight, siblings: Siblings()), Reader(id => id == TrademarkRight));

        result.Refusal!.IsUndecided.Should().BeTrue();
        result.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);
    }

    [Fact]
    public async Task WhenTheOfficeRowCannotBeRead_TheWriteIsRefused_Undecided_NotAdmitted()
    {
        var result = await Check(Class(TrademarkRight, siblings: Siblings()), Reader(id => id == OneClassOffice));

        result.Refusal!.IsUndecided.Should().BeTrue();
        result.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);
    }

    [Fact]
    public async Task WhenNoReaderIsGiven_TheWriteIsRefused_Undecided()
    {
        var result = await IpClassDesignRules.CheckAsync(Class(TrademarkRight, siblings: Siblings()), read: null, CancellationToken.None);

        result.Refusal!.IsUndecided.Should().BeTrue();
    }

    [Fact]
    public async Task WhenTheRightDoesNotExist_TheAnswerIsTheUniformNotFound()
    {
        var result = await Check(Class(Guid.NewGuid(), siblings: Siblings()));

        result.Refusal.Should().NotBeNull();
        result.Refusal!.ParentUnavailable.Should().BeTrue();
    }

    [Fact]
    public async Task WhenTheRowNamesNoRight_TheAnswerIsTheUniformNotFound()
    {
        var row = new IpRuleRow("sprk_iptrademarkclass", new Dictionary<string, object?>()) { ClassDesignSiblings = Siblings() };

        (await Check(row)).Refusal!.ParentUnavailable.Should().BeTrue();
    }

    [Fact]
    public async Task WhenTheRightNamesNoOffice_ItIsKnown_NotUndecided_AFilingBasisHasNoUSOfficeToStandOn()
    {
        var noOffice = Guid.NewGuid();
        var rows = new Dictionary<Guid, Entity> { [noOffice] = new Entity("sprk_ipright", noOffice) { ["sprk_iptype"] = IpClassDesign.TrademarkIpType } };
        InvoiceFamilyCoreRecordGuard.RecordLookup read = (_, id, _, _) => Task.FromResult<Entity?>(rows.GetValueOrDefault(id));

        (await Check(Class(noOffice, siblings: Siblings()), read)).Refusal.Should().BeNull("no office means no one-class flag, and no basis was named");
        (await Check(Class(noOffice, basis: 100000000, siblings: Siblings()), read)).Refusal!.Code
            .Should().Be(IpRefusalCodes.FilingBasisInvalidAtOffice);
    }
    [Fact]
    public async Task AtAFlaggedOffice_WithNoSiblingReader_OrAListThatCouldNotBeRead_TheWriteIsRefused_Undecided()
    {
        var none = await Check(Class(TrademarkRight, siblings: null));
        var failed = await Check(Class(TrademarkRight, siblings: (_, _, _) => Task.FromResult<IReadOnlyList<Guid>?>(null)));

        none.Refusal!.IsUndecided.Should().BeTrue("no way to list the rows is not 'no rows'");
        failed.Refusal!.IsUndecided.Should().BeTrue();
        failed.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);
    }

    // =====================================================================================
    // The sibling reader, as the caller (CallerSiblings)
    // =====================================================================================

    private static Mock<IDataverseUserClient> Client(DataverseUserResponse response, List<string>? paths = null)
    {
        var client = new Mock<IDataverseUserClient>();
        client.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((path, _) => paths?.Add(path))
            .ReturnsAsync(response);
        return client;
    }

    private static DataverseUserResponse Ok(string json) =>
        new() { StatusCode = 200, IsSuccess = true, Body = JsonDocument.Parse(json).RootElement.Clone() };

    [Fact]
    public async Task CallerSiblings_ListsTheIdsOfTheTable_ForTheRight_AsTheCaller()
    {
        var paths = new List<string>();
        var client = Client(Ok($$"""{"value":[{"sprk_iptrademarkclassid":"{{StoredRow}}"}]}"""), paths);

        var ids = await IpClassDesignRules.CallerSiblings(client.Object)("sprk_iptrademarkclass", TrademarkRight, CancellationToken.None);

        ids.Should().Equal(StoredRow);
        paths.Should().ContainSingle().Which.Should().Be($"sprk_iptrademarkclasses?$select=sprk_iptrademarkclassid&$filter=_sprk_rightid_value eq {TrademarkRight:D}");
    }

    [Fact]
    public async Task CallerSiblings_ForADesignItem_UsesTheDesignItemSetAndIdColumn()
    {
        var paths = new List<string>();
        var client = Client(Ok($$"""{"value":[{"sprk_ipdesignitemid":"{{StoredRow}}"}]}"""), paths);

        var ids = await IpClassDesignRules.CallerSiblings(client.Object)("sprk_ipdesignitem", DesignRight, CancellationToken.None);

        ids.Should().Equal(StoredRow);
        paths.Single().Should().StartWith("sprk_ipdesignitems?$select=sprk_ipdesignitemid");
    }

    [Theory]
    [InlineData("""{"value":[],"@odata.nextLink":"https://x/next"}""")]
    [InlineData("""{"value":"not an array"}""")]
    [InlineData("""{"value":[{"other":"x"}]}""")]
    [InlineData("""{"other":[]}""")]
    public async Task CallerSiblings_AMalformedOrPagedAnswer_IsNull_SoTheRuleFailsClosed(string body)
    {
        var client = Client(Ok(body));

        (await IpClassDesignRules.CallerSiblings(client.Object)("sprk_iptrademarkclass", TrademarkRight, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task CallerSiblings_AFailedRead_AndAnUnknownTable_AreNull()
    {
        var failed = Client(new DataverseUserResponse { StatusCode = 403, IsSuccess = false });

        (await IpClassDesignRules.CallerSiblings(failed.Object)("sprk_iptrademarkclass", TrademarkRight, CancellationToken.None)).Should().BeNull();
        (await IpClassDesignRules.CallerSiblings(Client(Ok("""{"value":[]}""")).Object)("sprk_other", TrademarkRight, CancellationToken.None))
            .Should().BeNull();
    }

    [Fact]
    public async Task ThroughTheCallerSiblings_ASecondClassRow_AtAOneClassOffice_IsRefused()
    {
        var client = Client(Ok($$"""{"value":[{"sprk_iptrademarkclassid":"{{StoredRow}}"}]}"""));

        var result = await Check(Class(TrademarkRight, siblings: IpClassDesignRules.CallerSiblings(client.Object)));

        result.Refusal!.Code.Should().Be(IpErrorCodes.SingleClassExceeded);
    }

    // =====================================================================================
    // The negative-cases fixture runs through the same rule
    // =====================================================================================

    public static IEnumerable<object[]> ClassDesignFixtureCases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindFixtureDirectory(), "negative-cases.json")));
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            if (c.GetProperty("rule").GetString() is "singleClassOffice" or "singleDesignOffice")
                yield return [c.GetProperty("key").GetString()!];
        }
    }

    /// <summary>
    /// The fixture's two cases (a second class row at a one-class office; a second design item at a one-design office) in the
    /// fixture's own words: the right sits at the fixture's test office XT (one class) or XU (one design), its first row is stored and
    /// the case's second row is the write.
    /// </summary>
    [Theory]
    [MemberData(nameof(ClassDesignFixtureCases))]
    public async Task FixtureCase_GivesItsExpectedRefusalCode(string key)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindFixtureDirectory(), "negative-cases.json")));
        var c = doc.RootElement.GetProperty("cases").EnumerateArray().Single(x => x.GetProperty("key").GetString() == key);
        var input = c.GetProperty("input");
        var isClass = input.TryGetProperty("classes", out var classes);
        var rows = (isClass ? classes : input.GetProperty("designItems")).EnumerateArray().ToList();
        rows.Should().HaveCountGreaterThan(1, "the case is a second row at a single-row office");

        var office = input.GetProperty("rights")[0].GetProperty("office").GetString();
        var (right, expectedOffice) = office == "XT" ? (TrademarkRight, OneClassOffice) : (DesignRight, OneDesignOffice);
        World[right].Row["_sprk_officeid_value"].Should().Be(expectedOffice.ToString(), "the test offices are the fixture's XT and XU");

        var second = isClass ? Class(right, siblings: Siblings(StoredRow)) : Design(right, siblings: Siblings(StoredRow));
        var result = await Check(second);

        c.GetProperty("expect").GetString().Should().Be("refused");
        result.Refusal!.Code.Should().Be(c.GetProperty("expectedErrorCode").GetString());
    }

    private static string FindFixtureDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures", "ip-module");
            if (Directory.Exists(candidate))
                return candidate;
        }

        throw new DirectoryNotFoundException("tests/fixtures/ip-module not found above " + AppContext.BaseDirectory);
    }
    // =====================================================================================
    // Registration of the create rule
    // =====================================================================================

    [Fact]
    public void BothTables_CarryTheRule_AndFixTheColumnsItDecidesOn()
    {
        foreach (var table in new[] { "sprk_iptrademarkclass", "sprk_ipdesignitem" })
        {
            var rule = RecordTableRules.Get(table);
            rule.PreWriteRules.Should().Contain(IpClassDesignRules.Rule);
            rule.FixedAfterCreateColumns.Should().Contain("sprk_rightid", "a stored row is never moved to another right");
            rule.FixedAfterCreateColumns.Should().Contain("sprk_regardingipfamily", "the family stamp is the server's");
            rule.TableServerOwnedColumns.Should().Contain("sprk_regardingipfamily");
        }

        RecordTableRules.Get("sprk_iptrademarkclass").FixedAfterCreateColumns.Should().Contain("sprk_filingbasis");
    }

    [Fact]
    public void BothTables_AnswerADuplicateNumberKeyAs409Codes_AndTheNormalisedDesignNumberIsTheBffsAlone()
    {
        RecordTableRules.Get("sprk_iptrademarkclass").AlternateKeyDuplicate!.Code.Should().Be(IpRefusalCodes.ClassNumberDuplicate);
        RecordTableRules.Get("sprk_ipdesignitem").AlternateKeyDuplicate!.Code.Should().Be(IpRefusalCodes.DesignItemNumberDuplicate);
        IpRefusalCodes.ClassNumberDuplicate.Should().NotBe(IpRefusalCodes.DesignItemNumberDuplicate);

        // sprk_designnumbernorm: no caller's create or generic update sets it, and a mapping profile cannot fill it.
        RecordTableRules.RefuseWriterOnlyColumns("sprk_ipdesignitem", ["sprk_designnumbernorm"]).Should().NotBeNull();
        RecordTableRules.RefuseWriterOnlyColumns("sprk_ipdesignitem", ["sprk_itemnumber"]).Should().BeNull("only the derived column is the BFF's");
        RecordTableRules.Get("sprk_ipdesignitem").MappingProtectedColumns.Should().Contain("sprk_designnumbernorm");
    }

    // =====================================================================================
    // The shared core (what onboarding's import runs)
    // =====================================================================================

    [Fact]
    public void TheCore_StagedRows_CountAgainstAOneClassOffice_WithoutTheRowItself()
    {
        var office = new IpOffice(OneClassOffice, "XT", 1, false, false, false, false, false, OneClassPerApplication: true);
        var right = new IpRightClassFacts(IpClassDesign.TrademarkIpType, IpCallerRead<IpOffice>.Of(office));
        var staged = Guid.NewGuid();
        var self = Guid.NewGuid();
        var key = IpClassDesign.KeyOf("sprk_iptrademarkclass", TrademarkRight);

        IpRuleStep Plan(params Guid[] stagedIds)
        {
            var builder = new ReferenceSnapshot.Builder();
            builder.AddLoaded(IpRuleFacts.RightClassContext, [TrademarkRight],
                new Dictionary<Guid, IpCallerRead<IpRightClassFacts>> { [TrademarkRight] = IpCallerRead<IpRightClassFacts>.Of(right) });
            builder.AddLoaded(IpRuleFacts.ClassDesignRows, [key],
                new Dictionary<IpClassDesignKey, IpCallerRead<IpClassDesignRows>> { [key] = IpCallerRead<IpClassDesignRows>.Of(new IpClassDesignRows([])) });
            builder.AddLoaded(IpRuleFacts.StagedClassDesignRows, [key],
                new Dictionary<IpClassDesignKey, IpClassDesignRows> { [key] = new IpClassDesignRows(stagedIds) });
            return IpClassDesign.Plan(
                new IpClassDesignRow("sprk_iptrademarkclass", TrademarkRight, null, self, IpClassDesignScope.StoredAndStaged), builder.Build());
        }

        ((IpRuleStep.Decided)Plan(self)).Finding.Should().BeNull("the row itself is staged and is not its own sibling");
        ((IpRuleStep.Decided)Plan(self, staged)).Finding!.Code.Should().Be(IpRefusalCodes.SingleClassExceeded);
    }
}
