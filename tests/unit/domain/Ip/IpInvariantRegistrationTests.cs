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
            ("sprk_ipright", 400, IpInternationalFilingDateDerivation.RegistrationName),
            ("sprk_ipright", 100, IpNumberCollisionCheck.Instance.Name),
            ("sprk_ipright", 200, IpFamilyRequiredCheck.Instance.Name),
            ("sprk_ipright", 300, IpClassificationCheck.Instance.Name),
            ("sprk_ipright", 350, IpInternationalFilingDateCheck.RegistrationName),
            // DEF-40 (data-onboarding D-ON-25): the BFF's "active right needs its base date" rule in registry form, so an import refuses
            // the rows the BFF refuses. It is a check, so it follows every derivation (the status derivation proposes the lifecycle).
            ("sprk_ipright", 400, IpBaseDateRequiredCheck.RegistrationName),
            ("sprk_ipright", 900, IpLookupIdCheck.RegistrationName),
            ("sprk_iprightlink", 100, IpLinkDerivation.RegistrationName),
            ("sprk_iprightlink", 100, IpLinkCheck.RegistrationName),
            ("sprk_iprightlink", 900, IpLookupIdCheck.RegistrationName),
            ("sprk_ipinventorlink", 100, IpPartyRowCheck.RegistrationName),
            ("sprk_ipinventorlink", 200, IpInventorOrderCheck.RegistrationName),
            ("sprk_ipinventorlink", 900, IpLookupIdCheck.RegistrationName),
            ("sprk_ipownership", 100, IpPartyRowCheck.RegistrationName),
            ("sprk_ipownership", 900, IpLookupIdCheck.RegistrationName),
            ("sprk_iptrademarkclass", 100, IpClassDesignCheck.RegistrationName),
            ("sprk_ipdesignitem", 100, IpClassDesignCheck.RegistrationName),
            ("sprk_iprenewal", 100, IpRenewalRowIdCheck.RegistrationName));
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

    /// <summary>
    /// A query function that answers a by-id read with the SDK's own typed values (what a real app-only read returns: a bool for a
    /// Yes/No column, an <see cref="OptionSetValue"/> for a choice, an <see cref="EntityReference"/> for a lookup, the primary id as a
    /// <see cref="Guid"/> column), not the Web API's text. Task 029f review F2/F3.
    /// </summary>
    private static Func<QueryExpression, CancellationToken, Task<EntityCollection>> TypedRows(params Entity[] rows) => (q, _) =>
    {
        var id = q.Criteria.Conditions.Single(c => c.AttributeName == q.EntityName + "id").Values[0];
        return Task.FromResult(new EntityCollection([.. rows.Where(r => r.LogicalName == q.EntityName && r.Id.Equals(id))]));
    };

    private static Entity Typed(string table, Guid id, params (string Column, object Value)[] columns)
    {
        var row = new Entity(table, id) { [table + "id"] = id };
        foreach (var (column, value) in columns)
            row[column] = value;
        return row;
    }

    private static readonly Guid ClosedReasonId = Guid.Parse("a0290000-0000-4000-8000-0000000000f5");
    private static readonly Guid StageId = Guid.Parse("a0290000-0000-4000-8000-0000000000f6");
    private static readonly Guid OfficeId = Guid.Parse("a0290000-0000-4000-8000-0000000000f7");
    private static readonly Guid LinkTypeId = Guid.Parse("a0290000-0000-4000-8000-0000000000f8");
    private static readonly Guid ParentId = Guid.Parse("a0290000-0000-4000-8000-0000000000f9");

    [Fact]
    public async Task FromQuery_ReadsTheClosedReasonStageOfficeLinkTypeAndParentRight_FromTypedSdkValues()
    {
        var reads = IpInvariantReads.FromQuery(TypedRows(
            Typed(IpStatus.ClosedReasonTable, ClosedReasonId,
                ("sprk_code", "ABANDONED"), ("sprk_nonroutine", true), (IpStatus.St27StateColumn, new OptionSetValue(3)),
                ("sprk_continuedinlaterfilings", true)),
            Typed(IpFilingTypeReader.StageTable, StageId,
                ("sprk_code", "FILED"), ("sprk_iptype", new OptionSetValue(659490000)), ("sprk_lifecycle", new OptionSetValue(659490001)),
                (IpStatus.St27StateColumn, new OptionSetValue(1)), (IpStatus.St27StageColumn, new OptionSetValue(2))),
            Typed(IpFilingTypeReader.OfficeTable, OfficeId,
                ("sprk_st3code", "US"), ("sprk_officekind", new OptionSetValue(659490000)), ("sprk_treatypct", true),
                ("sprk_treatyhague", false)),
            Typed(IpLinks.LinkTypeTable, LinkTypeId,
                (IpLinks.LinkTypeCodeColumn, "PRIORITY"),
                (IpLinks.ApplicableTypesColumn, new OptionSetValueCollection([new OptionSetValue(659490000), new OptionSetValue(659490001)]))),
            Typed(IpNumbering.RightTable, ParentId,
                (IpNumbering.FilingTypeColumn, new EntityReference(IpNumbering.FilingTypeTable, FilingTypeId)),
                (IpNumbering.OfficeColumn, new EntityReference(IpFilingTypeReader.OfficeTable, OfficeId))),
            Typed(IpNumbering.FilingTypeTable, FilingTypeId, ("sprk_code", "US-PAT-APP"))), DateTimeOffset.UnixEpoch);

        var closed = Value(await LoadAsync(reads, IpRuleFacts.ClosedReason, ClosedReasonId), IpRuleFacts.ClosedReason, ClosedReasonId);
        closed.State.Should().Be(IpReadState.Read, "a Yes/No column is a bool through the SDK, not the Web API's text");
        closed.Value.Should().Be(new IpClosedReasonFacts(ClosedReasonId, "ABANDONED", true, 3, true));

        var stage = Value(await LoadAsync(reads, IpRuleFacts.StageStatus, StageId), IpRuleFacts.StageStatus, StageId);
        stage.Value.Should().Be(new IpStageFacts(StageId, "FILED", 659490000, 659490001, 1, 2));

        var office = Value(await LoadAsync(reads, IpRuleFacts.Office, OfficeId), IpRuleFacts.Office, OfficeId);
        office.Value.Should().Be(new IpOffice(OfficeId, "US", 659490000, true, false, false, false, false));

        var linkType = Value(await LoadAsync(reads, IpRuleFacts.LinkType, LinkTypeId), IpRuleFacts.LinkType, LinkTypeId);
        linkType.Value!.Code.Should().Be("PRIORITY");
        linkType.Value.Applicable.Should().Equal(659490000, 659490001);

        var parent = Value(await LoadAsync(reads, IpRuleFacts.ParentRight, ParentId), IpRuleFacts.ParentRight, ParentId);
        parent.State.Should().Be(IpReadState.Read);
        parent.Value!.FilingTypeId.Should().Be(FilingTypeId);
        parent.Value.OfficeId.Should().Be(OfficeId);
        parent.Value.FilingTypeCode.Value.Should().Be("US-PAT-APP");
    }

    [Fact]
    public async Task AClosedReason_ThatDoesNotSayWhetherItIsNonRoutine_IsUnreadable_NeverRoutine()
    {
        var reads = IpInvariantReads.FromQuery(TypedRows(
            Typed(IpStatus.ClosedReasonTable, ClosedReasonId, ("sprk_code", "ABANDONED"))), DateTimeOffset.UnixEpoch);

        Value(await LoadAsync(reads, IpRuleFacts.ClosedReason, ClosedReasonId), IpRuleFacts.ClosedReason, ClosedReasonId)
            .State.Should().Be(IpReadState.Unreadable);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task AClosedReason_FromTheWebApisText_StillReads(string text, bool nonRoutine)
    {
        var reads = IpInvariantReads.FromQuery(TypedRows(
            Typed(IpStatus.ClosedReasonTable, ClosedReasonId, ("sprk_code", "ABANDONED"), ("sprk_nonroutine", text))), DateTimeOffset.UnixEpoch);

        var closed = Value(await LoadAsync(reads, IpRuleFacts.ClosedReason, ClosedReasonId), IpRuleFacts.ClosedReason, ClosedReasonId);
        closed.State.Should().Be(IpReadState.Read);
        closed.Value!.NonRoutine.Should().Be(nonRoutine);
    }

    [Fact]
    public async Task AClosedReason_WhoseNonRoutineColumnIsPresentButNull_IsUnreadable_NeverRoutine()
    {
        var reads = IpInvariantReads.FromQuery(TypedRows(
            Typed(IpStatus.ClosedReasonTable, ClosedReasonId, ("sprk_code", "ABANDONED"), ("sprk_nonroutine", null!))), DateTimeOffset.UnixEpoch);

        Value(await LoadAsync(reads, IpRuleFacts.ClosedReason, ClosedReasonId), IpRuleFacts.ClosedReason, ClosedReasonId)
            .State.Should().Be(IpReadState.Unreadable);
    }

    [Fact]
    public async Task AClosedReason_WithATextThatIsNotAYesNo_IsUnreadable()
    {
        var reads = IpInvariantReads.FromQuery(TypedRows(
            Typed(IpStatus.ClosedReasonTable, ClosedReasonId, ("sprk_code", "ABANDONED"), ("sprk_nonroutine", "maybe"))), DateTimeOffset.UnixEpoch);

        Value(await LoadAsync(reads, IpRuleFacts.ClosedReason, ClosedReasonId), IpRuleFacts.ClosedReason, ClosedReasonId)
            .State.Should().Be(IpReadState.Unreadable);
    }

    [Fact]
    public void AFilingTypeRow_WithOnlyThePrimaryIdColumn_KeepsItsId()
    {
        var row = new Entity(IpNumbering.FilingTypeTable)
        {
            [IpNumbering.FilingTypeTable + "id"] = FilingTypeId,
            ["sprk_code"] = "US-PAT-APP",
            ["sprk_iptype"] = new OptionSetValue(659490000),
            ["sprk_treatygroup"] = new OptionSetValue((int)IpTreatyGroup.Pct),
            ["sprk_parentrule"] = new OptionSetValue((int)IpParentRule.None),
        };

        IpFilingTypeReader.ParseFilingType(row)!.Id.Should().Be(FilingTypeId, "the typed primary id column is the id when the row's own id is unset");
    }

    [Fact]
    public void AnOfficeRow_WithOnlyThePrimaryIdColumn_KeepsItsId_ForTheParentSameOfficeCheck()
    {
        // The row's own id is unset; the id is only the typed {table}id column (an app-only query function that does not set Entity.Id).
        var row = new Entity(IpFilingTypeReader.OfficeTable)
        {
            [IpFilingTypeReader.OfficeTable + "id"] = OfficeId,
            ["sprk_st3code"] = "US",
            ["sprk_officekind"] = new OptionSetValue(659490000),
        };

        row.Id.Should().Be(Guid.Empty);
        IpFilingTypeReader.ParseOffice(row).Id.Should().Be(OfficeId, "the parent-same-office check compares office ids");
    }

    [Fact]
    public async Task FromQuery_ANullAnswerToAByIdRead_IsAFailure_NeverNothingFound()
    {
        var reads = IpInvariantReads.FromQuery((_, _) => Task.FromResult<EntityCollection>(null!), DateTimeOffset.UnixEpoch);

        await FluentActions.Awaiting(() => reads.Records(IpNumbering.FilingTypeTable, FilingTypeId, ["sprk_code"], CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();

        // The numbering text loader would otherwise drop the office code or suffix from the number, silently.
        var key = new IpRecordColumn(IpNumbering.FilingTypeTable, FilingTypeId, IpNumbering.FilingTypeNumberSuffixColumn);
        await FluentActions.Awaiting(() => LoadAsync(reads, IpFacts.RecordText, key))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task TheBffRunPath_WithoutAContext_IsRefused_BecauseNothingInTheLibraryBuildsAPrincipal()
    {
        var loaders = new IpRuleFactLoaders(null, null);

        await FluentActions.Awaiting(() => loaders.LoadAsync([IpRuleFacts.Office.For(Guid.NewGuid())], CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();
    }
}
