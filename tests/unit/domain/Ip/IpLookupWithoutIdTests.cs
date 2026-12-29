using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1: a lookup a row supplies must carry an id for an IP rule to decide on it. A supplied lookup with no id (bound by
/// alternate key, an empty reference, or an empty GUID) is undecided: the row is refused, never accepted. A lookup that is absent, and a
/// lookup with an id, keep their meaning. Every case runs the SHARED entries and loaders (<see cref="IpInvariantRegistration"/>) in the
/// registry's order (<see cref="IpEntriesRun"/>).
/// </summary>
public class IpLookupWithoutIdTests
{
    private const long Patent = 659490000;
    private const long Design = 659490002;
    private const long Trademark = 659490003;
    private const long Pending = 659490001;

    private const string KeyValue = "KEY-VALUE-7731";
    private const string FilingDate = "sprk_filingdate";

    private static readonly Guid StagePlanned = Id(1);
    private static readonly Guid StageFiled = Id(2);
    private static readonly Guid StageClosed = Id(3);
    private static readonly Guid ClosedReason = Id(4);
    private static readonly Guid FilingType = Id(5);
    private static readonly Guid Office = Id(6);
    private static readonly Guid Family = Id(7);
    private static readonly Guid PatentRight = Id(8);
    private static readonly Guid OtherRight = Id(9);
    private static readonly Guid TrademarkRight = Id(10);
    private static readonly Guid DesignRight = Id(11);
    private static readonly Guid LinkType = Id(12);
    private static readonly Guid Organization = Id(13);
    private static readonly Guid Contact = Id(14);
    private static readonly Guid Batch = Id(15);

    private static Guid Id(int n) => Guid.Parse($"a0410000-0000-4000-8000-{n:d12}");

    private static readonly InvariantWriteContext AsSystem = new(new InvariantPrincipal.SystemPrincipal("test"), "corr-lookup");

    private static readonly InvariantWriteContext AsImport =
        new(new InvariantPrincipal.Migration("ip-import", Batch, Id(16), "v1"), "corr-lookup-import");

    // ── The world the loaders read ──────────────────────────────────────────────────────────────────────────────────────

    private static Entity Row(string table, Guid id, params (string Column, object Value)[] columns)
    {
        var row = new Entity(table, id) { [table + "id"] = id };
        foreach (var (column, value) in columns)
            row[column] = value;
        return row;
    }

    private static Entity Stage(Guid id, string code, long lifecycle) =>
        Row(IpStatus.StageTable, id, ("sprk_code", code), ("sprk_iptype", new OptionSetValue((int)Patent)),
            ("sprk_lifecycle", new OptionSetValue((int)lifecycle)), (IpStatus.St27StateColumn, new OptionSetValue(1)),
            (IpStatus.St27StageColumn, new OptionSetValue(1)));

    private static readonly Entity[] World =
    [
        Stage(StagePlanned, "DRAFT", IpStatus.PlannedLifecycle),
        Stage(StageFiled, "FILED", Pending),
        Stage(StageClosed, "CLOSED", IpStatus.ClosedLifecycle),
        Row(IpStatus.ClosedReasonTable, ClosedReason, ("sprk_code", "EXPIRED"), ("sprk_nonroutine", false),
            (IpStatus.St27StateColumn, new OptionSetValue(2))),
        Row(IpNumbering.FilingTypeTable, FilingType, ("sprk_code", "US-PAT-APP"), ("sprk_iptype", new OptionSetValue((int)Patent)),
            ("sprk_officecodes", "US"), ("sprk_treatygroup", new OptionSetValue((int)IpTreatyGroup.None)), ("sprk_route", new OptionSetValue(659490000)),
            ("sprk_parentrule", new OptionSetValue((int)IpParentRule.None)), (IpBaseDateMap.CreatingActionCodeColumn, IpBaseDateMap.FilingCode)),
        Row(IpFilingTypeReader.OfficeTable, Office, ("sprk_st3code", "US"), ("sprk_officekind", new OptionSetValue(659490000))),
        Row(IpNumbering.RightTable, PatentRight, (IpNumbering.IpTypeColumn, new OptionSetValue((int)Patent))),
        Row(IpNumbering.RightTable, TrademarkRight, (IpNumbering.IpTypeColumn, new OptionSetValue((int)Trademark))),
        Row(IpNumbering.RightTable, DesignRight, (IpNumbering.IpTypeColumn, new OptionSetValue((int)Design))),
        Row(IpLinks.LinkTypeTable, LinkType, (IpLinks.LinkTypeCodeColumn, "PRIORITY"),
            (IpLinks.ApplicableTypesColumn, new OptionSetValueCollection([new OptionSetValue((int)Patent)]))),
    ];

    private static Task<EntityCollection> Query(QueryExpression query, CancellationToken ct) =>
        Task.FromResult(new EntityCollection(
        [
            .. World.Where(r => r.LogicalName == query.EntityName
                                && query.Criteria.Conditions.All(c => r.Attributes.TryGetValue(c.AttributeName, out var v) && c.Values.Contains(v))),
        ]));

    /// <summary>The import host's own fact: the batch is Released.</summary>
    private sealed class ReleasedBatch : ReferenceFactLoader<Guid, IpImportBatchState>
    {
        public override ReferenceFactKind<Guid, IpImportBatchState> Kind => IpRuleFacts.ImportBatch;

        protected override Task<IReadOnlyDictionary<Guid, IpImportBatchState>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IpImportBatchState>>(keys.ToDictionary(k => k, _ => new IpImportBatchState(true)));
    }

    private static IReferenceFactLoader[] Loaders() =>
        [.. IpInvariantRegistration.Loaders(IpInvariantReads.FromQuery(Query, DateTimeOffset.UnixEpoch)), new ReleasedBatch()];

    private static Task<InvariantRowDecision> DecideAsync(
        InvariantRow row, InvariantWriteContext? context = null, Func<InvariantEntry, bool>? only = null) =>
        IpEntriesRun.DecideAsync(IpInvariantRegistration.Entries.Where(only ?? (_ => true)), Loaders(), row, context ?? AsSystem);

    private static string Outcome(InvariantRowDecision decision) => decision.IsAccepted ? "accept" : decision.Code!;

    // ── The three shapes of a supplied lookup with no id ────────────────────────────────────────────────────────────────

    public enum NoIdShape { KeyBound, EmptyReference, EmptyGuid }

    private static object NoId(NoIdShape shape, string table) => shape switch
    {
        NoIdShape.KeyBound => new EntityReference(table, "sprk_code", KeyValue),
        NoIdShape.EmptyReference => new EntityReference(table, Guid.Empty),
        _ => Guid.Empty,
    };

    private static EntityReference Ref(string table, Guid id) => new(table, id);

    // ── Rows that are accepted as they stand ────────────────────────────────────────────────────────────────────────────

    private static Entity New(string table, params (string Column, object Value)[] columns)
    {
        var row = new Entity(table);
        foreach (var (column, value) in columns)
            row[column] = value;
        return row;
    }

    private static Entity Right(Guid? stage, bool filingType = true, bool office = true, bool date = true)
    {
        var right = New(IpNumbering.RightTable,
            (IpNumbering.NumberColumn, "ACME-P2027-0001"),
            (IpNumbering.IpTypeColumn, new OptionSetValue((int)Patent)),
            (IpNumbering.FamilyColumn, Ref(IpNumbering.FamilyTable, Family)));
        if (stage is { } id)
            right[IpClassification.StageColumn] = Ref(IpStatus.StageTable, id);
        if (filingType)
            right[IpNumbering.FilingTypeColumn] = Ref(IpNumbering.FilingTypeTable, FilingType);
        if (office)
            right[IpNumbering.OfficeColumn] = Ref(IpFilingTypeReader.OfficeTable, Office);
        if (date)
            right[FilingDate] = new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        return right;
    }

    private static Entity ClosedRight()
    {
        var right = Right(StageClosed);
        right[IpStatus.ClosedReasonColumn] = Ref(IpStatus.ClosedReasonTable, ClosedReason);
        return right;
    }

    private static Entity ImportedClosedRight()
    {
        var right = ClosedRight();
        right[IpLanding.ImportBatchColumn] = Ref("sprk_importbatch", Batch);
        right[IpLanding.SourceSystemColumn] = "legacy";
        right[IpLanding.SourceIdColumn] = "1";
        return right;
    }

    private static Entity OutsideLink() => New(IpLinks.LinkTable,
        (IpLinks.FromRightColumn, Ref(IpNumbering.RightTable, PatentRight)),
        (IpLinks.LinkTypeColumn, Ref(IpLinks.LinkTypeTable, LinkType)),
        (IpLinks.OutsideOfficeColumn, Ref(IpFilingTypeReader.OfficeTable, Office)),
        (IpLinks.OutsideNumberColumn, "62/123456"),
        (IpLinks.OutsideDateColumn, new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

    private static Entity InternalLink()
    {
        var link = OutsideLink();
        foreach (var column in new[] { IpLinks.OutsideOfficeColumn, IpLinks.OutsideNumberColumn, IpLinks.OutsideDateColumn })
            link.Attributes.Remove(column);
        link[IpLinks.ToRightColumn] = Ref(IpNumbering.RightTable, OtherRight);
        return link;
    }

    private static Entity InventorLink() => New(IpParties.InventorLinkTable, (IpParties.RightColumn, Ref(IpNumbering.RightTable, PatentRight)));

    private static Entity Ownership() => New(IpParties.OwnershipTable,
        (IpParties.RightColumn, Ref(IpNumbering.RightTable, PatentRight)),
        (IpParties.OrganizationColumn, Ref("sprk_organization", Organization)));

    private static Entity Without(Entity row, string column)
    {
        row.Attributes.Remove(column);
        return row;
    }

    // ── Every lookup the IP registry rules read ─────────────────────────────────────────────────────────────────────────

    /// <summary>One lookup of one row shape: its outcome with an id, absent, and supplied with no id.</summary>
    private sealed record Case(
        Func<Entity> Row, string Column, string Table, Guid BoundId, string WithId, string Absent, string NoIdOutcome, bool AsImport = false);

    private const string Accept = "accept";

    private static Case RightCase(Func<Entity> row, string column, string table, Guid id, string withId, string absent, string noId) =>
        new(row, column, table, id, withId, absent, noId);

    private static readonly IReadOnlyDictionary<string, Case> Cases = new Dictionary<string, Case>
    {
        ["right: family"] = RightCase(() => Right(StageFiled), IpNumbering.FamilyColumn, IpNumbering.FamilyTable, Family,
            Accept, IpRefusalCodes.FamilyMissing, IpRefusalCodes.FamilyMissing),
        ["right: filing type, active stage"] = RightCase(() => Right(StageFiled), IpNumbering.FilingTypeColumn, IpNumbering.FilingTypeTable,
            FilingType, Accept, IpRefusalCodes.FilingTypeRequired, IpRefusalCodes.FilingTypeRequired),
        ["right: filing type, planned stage"] = RightCase(() => Right(StagePlanned), IpNumbering.FilingTypeColumn,
            IpNumbering.FilingTypeTable, FilingType, Accept, Accept, IpRefusalCodes.CheckFailed),
        ["right: office, with a filing type"] = RightCase(() => Right(StageFiled), IpNumbering.OfficeColumn, IpFilingTypeReader.OfficeTable,
            Office, Accept, IpRefusalCodes.FilingTypeInvalidAtOffice, IpRefusalCodes.FilingTypeInvalidAtOffice),
        ["right: office, with no filing type"] = RightCase(() => Right(StagePlanned, filingType: false), IpNumbering.OfficeColumn,
            IpFilingTypeReader.OfficeTable, Office, Accept, Accept, IpRefusalCodes.CheckFailed),
        ["right: stage"] = RightCase(() => Right(null), IpClassification.StageColumn, IpStatus.StageTable, StageFiled,
            Accept, Accept, IpRefusalCodes.StatusUndecided),
        ["right: closed reason, closing stage"] = RightCase(() => Right(StageClosed), IpStatus.ClosedReasonColumn, IpStatus.ClosedReasonTable,
            ClosedReason, Accept, IpRefusalCodes.CloseWithoutReason, IpRefusalCodes.CloseWithoutReason),
        ["right: closed reason, open stage"] = RightCase(() => Right(StageFiled), IpStatus.ClosedReasonColumn, IpStatus.ClosedReasonTable,
            ClosedReason, IpRefusalCodes.ClosedReasonWithoutClose, Accept, IpRefusalCodes.CheckFailed),
        ["right: parent"] = RightCase(() => Right(StageFiled), IpClassification.ParentColumn, IpNumbering.RightTable, OtherRight,
            IpRefusalCodes.ParentNotAllowed, Accept, IpRefusalCodes.CheckFailed),
        ["right: import batch of an imported closed right"] = new(() => ImportedClosedRight(), IpLanding.ImportBatchColumn, "sprk_importbatch",
            Batch, Accept, IpRefusalCodes.ImportCloseNotAllowed, IpRefusalCodes.ImportCloseNotAllowed, AsImport: true),

        ["link: from-right"] = new(InternalLink, IpLinks.FromRightColumn, IpNumbering.RightTable, PatentRight,
            Accept, IpRefusalCodes.LinkTargetIncomplete, IpRefusalCodes.LinkTargetIncomplete),
        ["link: type"] = new(InternalLink, IpLinks.LinkTypeColumn, IpLinks.LinkTypeTable, LinkType,
            Accept, IpRefusalCodes.LinkTypeNotApplicable, IpRefusalCodes.LinkTypeNotApplicable),
        ["link: to-right, no outside filing"] = new(() => Without(InternalLink(), IpLinks.ToRightColumn), IpLinks.ToRightColumn,
            IpNumbering.RightTable, OtherRight, Accept, IpRefusalCodes.LinkTargetIncomplete, IpRefusalCodes.LinkTargetIncomplete),
        ["link: to-right, with an outside filing"] = new(OutsideLink, IpLinks.ToRightColumn, IpNumbering.RightTable, PatentRight,
            IpRefusalCodes.SelfLink, Accept, IpRefusalCodes.CheckFailed),
        ["link: outside office"] = new(() => Without(OutsideLink(), IpLinks.OutsideOfficeColumn), IpLinks.OutsideOfficeColumn,
            IpFilingTypeReader.OfficeTable, Office, Accept, IpRefusalCodes.LinkTargetIncomplete, IpRefusalCodes.LinkTargetIncomplete),

        ["inventor link: right, alone"] = new(() => Without(InventorLink(), IpParties.RightColumn), IpParties.RightColumn,
            IpNumbering.RightTable, PatentRight, Accept, IpRefusalCodes.PartyRowTargetInvalid, IpRefusalCodes.PartyRowTargetInvalid),
        ["inventor link: right, beside a family"] = new(
            () =>
            {
                var link = Without(InventorLink(), IpParties.RightColumn);
                link[IpParties.FamilyColumn] = Ref(IpNumbering.FamilyTable, Family);
                return link;
            },
            IpParties.RightColumn, IpNumbering.RightTable, PatentRight,
            IpRefusalCodes.PartyRowTargetInvalid, Accept, IpRefusalCodes.CheckFailed),
        ["inventor link: family, beside a right"] = new(InventorLink, IpParties.FamilyColumn, IpNumbering.FamilyTable, Family,
            IpRefusalCodes.PartyRowTargetInvalid, Accept, IpRefusalCodes.CheckFailed),

        ["ownership: right, beside a family"] = new(
            () =>
            {
                var owner = Without(Ownership(), IpParties.RightColumn);
                owner[IpParties.FamilyColumn] = Ref(IpNumbering.FamilyTable, Family);
                return owner;
            },
            IpParties.RightColumn, IpNumbering.RightTable, PatentRight,
            IpRefusalCodes.PartyRowTargetInvalid, Accept, IpRefusalCodes.CheckFailed),
        ["ownership: family, beside a right"] = new(Ownership, IpParties.FamilyColumn, IpNumbering.FamilyTable, Family,
            IpRefusalCodes.PartyRowTargetInvalid, Accept, IpRefusalCodes.CheckFailed),
        ["ownership: organization, alone"] = new(() => Without(Ownership(), IpParties.OrganizationColumn), IpParties.OrganizationColumn,
            "sprk_organization", Organization, Accept, IpRefusalCodes.PartyRowTargetInvalid, IpRefusalCodes.PartyRowTargetInvalid),
        ["ownership: organization, beside a contact"] = new(
            () =>
            {
                var owner = Without(Ownership(), IpParties.OrganizationColumn);
                owner[IpParties.ContactColumn] = Ref("contact", Contact);
                return owner;
            },
            IpParties.OrganizationColumn, "sprk_organization", Organization,
            IpRefusalCodes.PartyRowTargetInvalid, Accept, IpRefusalCodes.CheckFailed),
        ["ownership: contact, beside an organization"] = new(Ownership, IpParties.ContactColumn, "contact", Contact,
            IpRefusalCodes.PartyRowTargetInvalid, Accept, IpRefusalCodes.CheckFailed),

        ["class row: right"] = new(() => New(IpClassDesign.ClassTable), IpClassDesign.RightColumn, IpNumbering.RightTable, TrademarkRight,
            Accept, IpRefusalCodes.RecordNotFound, IpRefusalCodes.RecordNotFound),
        ["design item: right"] = new(() => New(IpClassDesign.DesignItemTable), IpClassDesign.RightColumn, IpNumbering.RightTable,
            DesignRight, Accept, IpRefusalCodes.RecordNotFound, IpRefusalCodes.RecordNotFound),

        ["family: client, number named"] = new(
            () => New(IpNumbering.FamilyTable, (IpNumbering.NumberColumn, "ACME-P2027-0002")),
            IpNumbering.ClientColumn, IpNumbering.ClientTable, Organization, Accept, Accept, Accept),
    };

    public static IEnumerable<object[]> CaseNames() => Cases.Keys.Select(k => new object[] { k });

    public static IEnumerable<object[]> CaseNamesByShape() =>
        from name in Cases.Keys
        from shape in Enum.GetValues<NoIdShape>()
        select new object[] { name, shape };

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task ALookupWithAnId_OrAbsent_KeepsItsMeaning(string name)
    {
        var @case = Cases[name];
        var context = @case.AsImport ? AsImport : AsSystem;

        var bound = @case.Row();
        bound[@case.Column] = Ref(@case.Table, @case.BoundId);
        Outcome(await DecideAsync(new InvariantRow(bound, InvariantOperation.Create), context)).Should().Be(@case.WithId, "with an id");

        var absent = Without(@case.Row(), @case.Column);
        Outcome(await DecideAsync(new InvariantRow(absent, InvariantOperation.Create), context)).Should().Be(@case.Absent, "absent");
    }

    [Theory]
    [MemberData(nameof(CaseNamesByShape))]
    public async Task ALookupSuppliedWithNoId_HasItsPinnedOutcome(string name, NoIdShape shape)
    {
        var @case = Cases[name];
        var row = @case.Row();
        row[@case.Column] = NoId(shape, @case.Table);

        var decision = await DecideAsync(new InvariantRow(row, InvariantOperation.Create), @case.AsImport ? AsImport : AsSystem);

        Outcome(decision).Should().Be(@case.NoIdOutcome);
        if (decision.IsAccepted)
            return;
        if (decision.Code is IpRefusalCodes.CheckFailed or IpRefusalCodes.StatusUndecided)
            decision.Column.Should().Be(@case.Column, "an undecided lookup is named");
        decision.Reason.Should().NotContain(KeyValue);
        (decision.Details?.Values ?? []).Should().NotContain(v => v.Contains(KeyValue));
    }

    [Fact]
    public async Task AnUpdate_ThatSuppliesALookupWithNoId_IsUndecided_AndOneThatNamesNoLookup_IsNot()
    {
        var stored = Right(StageFiled);
        var rebind = New(IpNumbering.RightTable, (IpClassification.ParentColumn, NoId(NoIdShape.KeyBound, IpNumbering.RightTable)));
        var rename = New(IpNumbering.RightTable, ("sprk_name", "renamed"));

        Outcome(await DecideAsync(new InvariantRow(rebind, InvariantOperation.Update(stored)))).Should().Be(IpRefusalCodes.CheckFailed);
        Outcome(await DecideAsync(new InvariantRow(rename, InvariantOperation.Update(stored)))).Should().Be(Accept);
    }

    // ── The stage: each rule that reads it refuses on its own ───────────────────────────────────────────────────────────

    private static bool BaseDateCheckOnly(InvariantEntry e) => e.Invariant is IpBaseDateRequiredCheck;

    private static bool StatusOnly(InvariantEntry e) => e.Invariant is IpStatusDerivation;

    public static IEnumerable<object[]> StageShapes() =>
        from shape in Enum.GetValues<NoIdShape>()
        from withDate in new[] { true, false }
        from update in new[] { false, true }
        select new object[] { shape, withDate, update };

    /// <summary>A right whose stage is <paramref name="stage"/>: created so, or moved there from a stored Planned right.</summary>
    private static InvariantRow StageRow(object? stage, bool withDate, bool update)
    {
        if (!update)
        {
            var right = Right(null, date: withDate);
            if (stage is not null)
                right[IpClassification.StageColumn] = stage;
            return new InvariantRow(right, InvariantOperation.Create);
        }

        var payload = New(IpNumbering.RightTable);
        if (stage is not null)
            payload[IpClassification.StageColumn] = stage;
        else
            payload[IpNumbering.FilingTypeColumn] = Ref(IpNumbering.FilingTypeTable, FilingType);
        return new InvariantRow(payload, InvariantOperation.Update(Right(stage is null ? null : StagePlanned, date: withDate)));
    }

    [Theory]
    [MemberData(nameof(StageShapes))]
    public async Task AStageWithNoId_IsRefusedUndecided_WithEveryEntry(NoIdShape shape, bool withDate, bool update)
    {
        var decision = await DecideAsync(StageRow(NoId(shape, IpStatus.StageTable), withDate, update));

        Outcome(decision).Should().Be(IpRefusalCodes.StatusUndecided);
        decision.Column.Should().Be(IpClassification.StageColumn);
        decision.Reason.Should().NotContain(KeyValue);
    }

    [Theory]
    [MemberData(nameof(StageShapes))]
    public async Task AStageWithNoId_IsRefusedUndecided_ByTheBaseDateCheck(NoIdShape shape, bool withDate, bool update)
    {
        var decision = await DecideAsync(StageRow(NoId(shape, IpStatus.StageTable), withDate, update), only: BaseDateCheckOnly);

        Outcome(decision).Should().Be(IpRefusalCodes.CheckFailed);
        decision.Details.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [IpBaseDateRequiredCheck.RuleCodeKey] = IpBaseDateRequiredCheck.RuleCode,
        }, "there is no stage id to name");
        decision.Reason.Should().NotContain(KeyValue);
    }

    [Theory]
    [MemberData(nameof(StageShapes))]
    public async Task AStageWithNoId_IsRefusedUndecided_ByTheStatusDerivation(NoIdShape shape, bool withDate, bool update)
    {
        var decision = await DecideAsync(StageRow(NoId(shape, IpStatus.StageTable), withDate, update), only: StatusOnly);

        Outcome(decision).Should().Be(IpRefusalCodes.StatusUndecided);
    }

    [Theory]
    [InlineData(true, false, Accept)]
    [InlineData(false, false, IpRefusalCodes.BaseDateRequired)]
    [InlineData(true, true, Accept)]
    [InlineData(false, true, IpRefusalCodes.BaseDateRequired)]
    public async Task AStageWithAnId_IsJudgedByTheBaseDateRule(bool withDate, bool update, string expected)
    {
        var row = StageRow(Ref(IpStatus.StageTable, StageFiled), withDate, update);

        Outcome(await DecideAsync(row)).Should().Be(expected);
        Outcome(await DecideAsync(row, only: BaseDateCheckOnly)).Should().Be(expected);
        Outcome(await DecideAsync(row, only: StatusOnly)).Should().Be(Accept);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task AnAbsentStage_IsNotJudged(bool withDate, bool update)
    {
        var row = StageRow(null, withDate, update);

        Outcome(await DecideAsync(row)).Should().Be(Accept);
        Outcome(await DecideAsync(row, only: BaseDateCheckOnly)).Should().Be(Accept);
        Outcome(await DecideAsync(row, only: StatusOnly)).Should().Be(Accept);
    }

    /// <summary>The registry judges every column a derivation adds by the table's column rule. The IP tables have none, because no load takes
    /// them, so a right the IP rules accept is still refused by the registry.</summary>
    [Fact]
    public async Task TheRegistry_RefusesARightItWouldDeriveAColumnFor()
    {
        var row = StageRow(Ref(IpStatus.StageTable, StageFiled), withDate: true, update: false);
        var registry = new RecordInvariantRegistry(IpInvariantRegistration.Entries, Loaders());

        (await DecideAsync(row)).IsAccepted.Should().BeTrue();
        var refused = (await registry.EvaluateAsync(row.Row.LogicalName, [row], AsSystem, CancellationToken.None)).Single();

        refused.Code.Should().Be(AppOnlyColumnRule.Codes.Undecided);
        RecordColumnSets.R1TableColumnPolicies.Should().NotContainKey(row.Row.LogicalName);
    }
}
