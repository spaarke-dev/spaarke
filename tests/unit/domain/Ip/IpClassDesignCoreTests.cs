using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 051 (FR-12): the class and design item core as onboarding's registry runs it (pure over a fixed snapshot,
/// staged rows supplied as facts, an undecidable row never accepted), and the registration's two set loaders (a failed or paged query is
/// unreadable, never "no rows"). The BFF's use of the same core is <see cref="IpClassDesignRulesTests"/>.
/// </summary>
public class IpClassDesignCoreTests
{
    private static readonly Guid RightId = Guid.Parse("a0510000-0000-4000-8000-0000000000f1");
    private static readonly Guid OtherRight = Guid.Parse("a0510000-0000-4000-8000-0000000000f2");
    private static readonly Guid OfficeId = Guid.Parse("a0510000-0000-4000-8000-0000000000f3");
    private static readonly Guid ThisRow = Guid.Parse("a0510000-0000-4000-8000-0000000000f4");
    private static readonly Guid StoredRow = Guid.Parse("a0510000-0000-4000-8000-0000000000f5");
    private static readonly Guid StagedRow = Guid.Parse("a0510000-0000-4000-8000-0000000000f6");

    private static readonly InvariantWriteContext Migration = new(
        new InvariantPrincipal.Migration("ip-import", Guid.Parse("a0510000-0000-4000-8000-0000000000b1"),
            Guid.Parse("a0510000-0000-4000-8000-0000000000a1"), "v1"), "corr-051");

    private static InvariantRow ClassRow(long? basis = null)
    {
        var entity = new Entity(IpClassDesign.ClassTable, ThisRow) { [IpClassDesign.RightColumn] = new EntityReference(IpNumbering.RightTable, RightId) };
        if (basis is not null)
            entity[IpClassDesign.FilingBasisColumn] = new OptionSetValue((int)basis.Value);
        return new InvariantRow(entity, InvariantOperation.Create);
    }

    private static IpCallerRead<IpRightClassFacts> TrademarkRight(string officeCode, bool oneClass) => IpCallerRead<IpRightClassFacts>.Of(
        new IpRightClassFacts(IpClassDesign.TrademarkIpType,
            IpCallerRead<IpOffice>.Of(new IpOffice(OfficeId, officeCode, 1, false, false, false, false, false, OneClassPerApplication: oneClass))));

    private static ReferenceSnapshot Snapshot(IpCallerRead<IpRightClassFacts> right, IpCallerRead<IpClassDesignRows>? stored, IpClassDesignRows? staged)
    {
        var key = IpClassDesign.KeyOf(IpClassDesign.ClassTable, RightId);
        var builder = new ReferenceSnapshot.Builder();
        builder.AddLoaded(IpRuleFacts.RightClassContext, [RightId], new Dictionary<Guid, IpCallerRead<IpRightClassFacts>> { [RightId] = right });
        builder.AddLoaded(IpRuleFacts.ClassDesignRows, [key], stored is null
            ? new Dictionary<IpClassDesignKey, IpCallerRead<IpClassDesignRows>>()
            : new Dictionary<IpClassDesignKey, IpCallerRead<IpClassDesignRows>> { [key] = stored });
        builder.AddLoaded(IpRuleFacts.StagedClassDesignRows, [key], staged is null
            ? new Dictionary<IpClassDesignKey, IpClassDesignRows>()
            : new Dictionary<IpClassDesignKey, IpClassDesignRows> { [key] = staged });
        return builder.Build();
    }

    private static IpCallerRead<IpClassDesignRows> Stored(params Guid[] ids) => IpCallerRead<IpClassDesignRows>.Of(new IpClassDesignRows(ids));

    // ── The registry check ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Check_AskedForNothingLoaded_IsNeverAccepted()
    {
        var result = IpClassDesignCheck.Instance.Check(ClassRow(), Migration, ReferenceSnapshot.Empty);

        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be(IpRefusalCodes.ClassDesignUndecided);
    }

    [Fact]
    public void FactsNeeded_AreTheRightAndTheStoredAndStagedRows_OfThisRight()
    {
        var kinds = IpClassDesignCheck.Instance.FactsNeeded(ClassRow(), Migration).Select(f => f.Kind).ToList();

        kinds.Should().BeEquivalentTo<ReferenceFactKind>([IpRuleFacts.RightClassContext, IpRuleFacts.ClassDesignRows, IpRuleFacts.StagedClassDesignRows]);
    }

    [Fact]
    public void Check_AStagedSibling_CountsAgainstAOneClassOffice()
    {
        var right = TrademarkRight("XT", oneClass: true);

        IpClassDesignCheck.Instance.Check(ClassRow(), Migration, Snapshot(right, Stored(), new IpClassDesignRows([ThisRow]))).IsAccepted
            .Should().BeTrue("the row itself is staged and is not its own sibling");
        IpClassDesignCheck.Instance.Check(ClassRow(), Migration, Snapshot(right, Stored(), new IpClassDesignRows([ThisRow, StagedRow]))).Code
            .Should().Be(IpRefusalCodes.SingleClassExceeded);
        IpClassDesignCheck.Instance.Check(ClassRow(), Migration, Snapshot(right, Stored(StoredRow), new IpClassDesignRows([ThisRow]))).Code
            .Should().Be(IpRefusalCodes.SingleClassExceeded, "a stored row counts too");
    }

    [Fact]
    public void Check_AStoredListThatCouldNotBeRead_IsNeverAccepted_AtAFlaggedOffice()
    {
        var right = TrademarkRight("XT", oneClass: true);

        var result = IpClassDesignCheck.Instance.Check(ClassRow(), Migration,
            Snapshot(right, IpCallerRead<IpClassDesignRows>.Unreadable, new IpClassDesignRows([])));

        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be(IpRefusalCodes.CheckFailed);
    }

    [Fact]
    public void Check_AtAnUnflaggedOffice_NeverAsksForTheRows_AndAFilingBasisNeedsTheUSOffice()
    {
        var right = TrademarkRight("US", oneClass: false);
        var snapshot = new ReferenceSnapshot.Builder()
            .AddLoaded(IpRuleFacts.RightClassContext, [RightId], new Dictionary<Guid, IpCallerRead<IpRightClassFacts>> { [RightId] = right })
            .Build();

        IpClassDesignCheck.Instance.Check(ClassRow(100000003), Migration, snapshot).IsAccepted.Should().BeTrue();
        IpClassDesignCheck.Instance.Check(ClassRow(100000003), Migration,
            new ReferenceSnapshot.Builder().AddLoaded(IpRuleFacts.RightClassContext, [RightId],
                new Dictionary<Guid, IpCallerRead<IpRightClassFacts>> { [RightId] = TrademarkRight("XT", oneClass: false) }).Build())
            .Code.Should().Be(IpRefusalCodes.FilingBasisInvalidAtOffice);
    }

    [Fact]
    public void Check_ARightWithNoOffice_IsKnown_NotUndecided()
    {
        var noOffice = IpCallerRead<IpRightClassFacts>.Of(new IpRightClassFacts(IpClassDesign.TrademarkIpType, null));
        ReferenceSnapshot WithRight() => new ReferenceSnapshot.Builder()
            .AddLoaded(IpRuleFacts.RightClassContext, [RightId], new Dictionary<Guid, IpCallerRead<IpRightClassFacts>> { [RightId] = noOffice }).Build();

        IpClassDesignCheck.Instance.Check(ClassRow(), Migration, WithRight()).IsAccepted.Should().BeTrue("no office: no flag, no basis to refuse");
        IpClassDesignCheck.Instance.Check(ClassRow(100000000), Migration, WithRight()).Code.Should().Be(IpRefusalCodes.FilingBasisInvalidAtOffice);
    }

    [Fact]
    public void CheckRightChange_IsAPureFunctionOfTheRowsOnTheRight()
    {
        var oneClass = new IpOffice(OfficeId, "XT", 1, false, false, false, false, false, OneClassPerApplication: true);
        var us = new IpOffice(OfficeId, "US", 1, false, false, false, false, false);

        IpClassDesign.CheckRightChange(IpClassDesign.TrademarkIpType, oneClass, [null], 0).Should().BeNull();
        IpClassDesign.CheckRightChange(IpClassDesign.TrademarkIpType, oneClass, [null, null], 0)!.Code.Should().Be(IpRefusalCodes.SingleClassExceeded);
        IpClassDesign.CheckRightChange(IpClassDesign.TrademarkIpType, us, [100000000, 100000003], 0).Should().BeNull();
        IpClassDesign.CheckRightChange(IpClassDesign.TrademarkIpType, oneClass, [100000000], 0)!.Code.Should().Be(IpRefusalCodes.FilingBasisInvalidAtOffice);
        IpClassDesign.CheckRightChange(659490000, us, [null], 0)!.Code.Should().Be(IpRefusalCodes.IpTypeMismatch);
        IpClassDesign.CheckRightChange(IpClassDesign.DesignIpType, us, [], 1).Should().BeNull();
        IpClassDesign.CheckRightChange(null, null, [], 0).Should().BeNull("nothing on the right, nothing to keep");
    }

    // ── The registration's set loaders ───────────────────────────────────────────────────────────────────────────────

    private static IpInvariantReads Reads(Func<QueryExpression, CancellationToken, Task<EntityCollection>> query) => new(
        (_, _, _, _) => throw new InvalidOperationException("no record read expected"),
        (_, _, _, _) => throw new InvalidOperationException("no siblings read expected"),
        new IpNumberReads((_, _, _, _) => throw new InvalidOperationException(), query),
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

    [Fact]
    public async Task TheClassRowsLoader_ListsTheStoredRowsPerRight_InOneQueryPerTable()
    {
        var queries = new List<QueryExpression>();
        var reads = Reads((q, _) =>
        {
            queries.Add(q);
            return Task.FromResult(new EntityCollection([
                new Entity(IpClassDesign.ClassTable, StoredRow) { [IpClassDesign.RightColumn] = new EntityReference(IpNumbering.RightTable, RightId) }]));
        });
        var one = IpClassDesign.KeyOf(IpClassDesign.ClassTable, RightId);
        var none = IpClassDesign.KeyOf(IpClassDesign.ClassTable, OtherRight);

        var refs = await LoadAsync(reads, IpRuleFacts.ClassDesignRows, one, none);

        queries.Should().ContainSingle("one set query per table and batch");
        Value(refs, IpRuleFacts.ClassDesignRows, one).Value!.Ids.Should().Equal(StoredRow);
        Value(refs, IpRuleFacts.ClassDesignRows, none).Value!.Ids.Should().BeEmpty("a right with no stored rows has none");
    }

    [Fact]
    public async Task TheClassRowsLoader_AFailedOrPagedQuery_IsUnreadable_NeverNone()
    {
        var key = IpClassDesign.KeyOf(IpClassDesign.DesignItemTable, RightId);

        var paged = Reads((_, _) => Task.FromResult(new EntityCollection { MoreRecords = true }));
        Value(await LoadAsync(paged, IpRuleFacts.ClassDesignRows, key), IpRuleFacts.ClassDesignRows, key)
            .State.Should().Be(IpReadState.Unreadable, "a paged answer is not all the rows");
        var failed = Reads((_, _) => throw new InvalidOperationException("down"));
        Value(await LoadAsync(failed, IpRuleFacts.ClassDesignRows, key), IpRuleFacts.ClassDesignRows, key)
            .State.Should().Be(IpReadState.Unreadable);
    }

    [Fact]
    public async Task TheRightContextLoader_ReadsTheRightThenItsOffice_WithTheFlags_AndEachFailureIsUnreadable()
    {
        var queries = new List<string>();
        var reads = Reads((q, _) =>
        {
            queries.Add(q.EntityName);
            if (q.EntityName == IpNumbering.RightTable)
            {
                return Task.FromResult(new EntityCollection([
                    new Entity(IpNumbering.RightTable, RightId)
                    {
                        [IpNumbering.IpTypeColumn] = new OptionSetValue((int)IpClassDesign.TrademarkIpType),
                        [IpNumbering.OfficeColumn] = new EntityReference(IpFilingTypeReader.OfficeTable, OfficeId),
                    }]));
            }

            return Task.FromResult(new EntityCollection([
                new Entity(IpFilingTypeReader.OfficeTable, OfficeId)
                {
                    ["sprk_st3code"] = "XT",
                    ["sprk_officekind"] = new OptionSetValue(1),
                    [IpFilingTypeReader.OneClassColumn] = true,
                }]));
        });

        var refs = await LoadAsync(reads, IpRuleFacts.RightClassContext, RightId, OtherRight);

        queries.Should().Equal(IpNumbering.RightTable, IpFilingTypeReader.OfficeTable);
        var right = Value(refs, IpRuleFacts.RightClassContext, RightId).Value!;
        right.IpType.Should().Be(IpClassDesign.TrademarkIpType);
        right.Office!.Value!.OneClassPerApplication.Should().BeTrue();
        right.Office.Value.OneDesignPerApplication.Should().BeFalse();
        refs.Lookup(IpRuleFacts.RightClassContext, OtherRight).TryGetValue(out _).Should().BeFalse("a right the query did not return does not exist");

        var officesDown = Reads((q, _) => q.EntityName == IpNumbering.RightTable
            ? Task.FromResult(new EntityCollection([new Entity(IpNumbering.RightTable, RightId)
            {
                [IpNumbering.IpTypeColumn] = new OptionSetValue((int)IpClassDesign.TrademarkIpType),
                [IpNumbering.OfficeColumn] = new EntityReference(IpFilingTypeReader.OfficeTable, OfficeId),
            }]))
            : throw new InvalidOperationException("down"));
        Value(await LoadAsync(officesDown, IpRuleFacts.RightClassContext, RightId), IpRuleFacts.RightClassContext, RightId)
            .Value!.Office!.State.Should().Be(IpReadState.Unreadable, "an office that could not be listed is not a missing office");

        var rightsDown = Reads((_, _) => throw new InvalidOperationException("down"));
        Value(await LoadAsync(rightsDown, IpRuleFacts.RightClassContext, RightId), IpRuleFacts.RightClassContext, RightId)
            .State.Should().Be(IpReadState.Unreadable);
    }
}
