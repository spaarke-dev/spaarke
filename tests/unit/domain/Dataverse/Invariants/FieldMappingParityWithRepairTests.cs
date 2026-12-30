using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Xunit;
using static Spaarke.Dataverse.FieldMapping.CreateTimeFieldMapping;
using static Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants.FieldMappingFixture;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The same row and parent through Repair (<see cref="RecordCreationService"/>, over a doubled Dataverse) and through a load's registry
/// (data-onboarding task 015 slice 4d-4) get the same columns and values, but for the differences each case names.
/// </summary>
public class FieldMappingParityWithRepairTests
{
    /// <param name="Values">The parent's columns.</param>
    /// <param name="Rules">The rules.</param>
    /// <param name="Expected">What both fill.</param>
    /// <param name="OnlyTheLoad">What the load fills and Repair does not: the assigned people and firms. That a create fills the same is
    /// <c>RecordCreationServiceMappingSeamTests.LoadParity_AnAssignedColumn_IsFilledAlikeByACreateAndALoad</c>.</param>
    public sealed record Case(
        string Name,
        (string Column, object Value)[] Values,
        FieldMappingRuleEntity[] Rules,
        (string Column, object Value)[] Expected,
        (string Column, object Value)[]? OnlyTheLoad = null,
        (string Column, ColumnMetadata Metadata)[]? Source = null,
        (string Column, ColumnMetadata Metadata)[]? Target = null,
        (string Column, string Label)[]? Labels = null)
    {
        public override string ToString() => Name;
    }

    private static ColumnMetadata Typed(string column, string type, int? maxLength = null) =>
        RepairWorld.Typed(column, type, maxLength) with { IsValidForCreate = true };

    public static TheoryData<Case> Cases() => new()
    {
        new Case("Copy", [("sprk_a", "A")], [Copy("sprk_a", "sprk_x")], [("sprk_x", "A")]),
        new Case("Default", [], [Default("sprk_x", "Normal")], [("sprk_x", "Normal")]),
        new Case("Concat and Template", [("sprk_a", "A"), ("sprk_b", "B")],
            [Expression(MappingTypeConcat, "{sprk_a}-{sprk_b}", "sprk_x"), Expression(MappingTypeTemplate, "For {sprk_a}", "sprk_y")],
            [("sprk_x", "A-B"), ("sprk_y", "For A")]),
        new Case("a choice's label into text", [("sprk_choice", new OptionSetValue(3))], [Copy("sprk_choice", "sprk_x")],
            [("sprk_x", "Three")], Labels: [("sprk_choice", "Three")]),
        new Case("a choice", [("sprk_choice", new OptionSetValue(3))], [Copy("sprk_choice", "sprk_x", FieldTypeOptionSet)],
            [("sprk_x", new OptionSetValue(3))], Target: [("sprk_x", Typed("sprk_x", "Picklist") with { OptionValues = [3] })]),
        new Case("an option the column does not have", [("sprk_choice", new OptionSetValue(3))], [Copy("sprk_choice", "sprk_x", FieldTypeOptionSet)],
            [], Target: [("sprk_x", Typed("sprk_x", "Picklist") with { OptionValues = [4] })]),
        new Case("Money, copied and as a Default", [("sprk_amount", new Money(12.5m))],
            [Copy("sprk_amount", "sprk_x", FieldTypeNumber), Default("sprk_y", "7", FieldTypeNumber)],
            [("sprk_x", new Money(12.5m)), ("sprk_y", new Money(7m))],
            Target: [("sprk_x", Typed("sprk_x", "Money")), ("sprk_y", Typed("sprk_y", "Money"))]),
        new Case("a lookup", [("sprk_firm", Ref("sprk_organization", FirmId))], [Copy("sprk_firm", "sprk_x", FieldTypeLookup)],
            [("sprk_x", Ref("sprk_organization", FirmId))]),
        new Case("a field-secured source column", [("sprk_secret", "S")], [Copy("sprk_secret", "sprk_x")], [("sprk_x", "S")],
            Source: [("sprk_secret", Typed("sprk_secret", "String") with { IsSecured = true })]),
        new Case("an access-model source column", [("sprk_graphitemid", "b!x")],
            [Copy("sprk_graphitemid", "sprk_x"), Expression(MappingTypeTemplate, "In {sprk_graphitemid}", "sprk_y")], [("sprk_y", "In ")]),
        new Case("a blank and a missing value", [("sprk_a", "  ")], [Copy("sprk_a", "sprk_x"), Copy("sprk_none", "sprk_y")], []),
        new Case("a text too long", [("sprk_a", "too long")], [Copy("sprk_a", "sprk_x")], [], Target: [("sprk_x", Typed("sprk_x", "String", 3))]),
        new Case("a column the table does not take", [("sprk_a", "A")], [Copy("sprk_a", "sprk_x")], [],
            Target: [("sprk_x", Typed("sprk_x", "String") with { IsValidForUpdate = false, IsValidForCreate = false })]),
        new Case("the columns others own", [("sprk_a", "A"), ("sprk_project", Ref("sprk_project", ProjectId))],
            [Copy("sprk_a", "ownerid"), Copy("sprk_a", "sprk_containerid"), Copy("sprk_a", "sprk_accesspermission"),
             Copy("sprk_a", "sprk_regardingrecordid"), Copy("sprk_a", "sprk_eventnumber"),
             Copy("sprk_project", "sprk_regardingproject", FieldTypeLookup)], []),
        new Case("the assigned people and firms", [(Attorney, Ref("contact", PersonId)), ("sprk_assignedlawfirm1", Ref("sprk_organization", FirmId))],
            [Lookup(Attorney), Lookup("sprk_assignedlawfirm1")], [],
            OnlyTheLoad: [(Attorney, Ref("contact", PersonId)), ("sprk_assignedlawfirm1", Ref("sprk_organization", FirmId))]),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task RepairAndALoad_FillTheSame(Case the)
    {
        (await Loaded(the)).Should().BeEquivalentTo((the.OnlyTheLoad ?? []).Concat(the.Expected).ToDictionary(c => c.Column, c => c.Value));
        (await Repaired(the)).Should().BeEquivalentTo(the.Expected.ToDictionary(c => c.Column, c => c.Value));
    }

    [Theory]
    [InlineData(AccessPermissionLevels.Standard, false)]
    [InlineData(AccessPermissionLevels.Restricted, true)]
    public async Task ARestrictedParent_IsJudgedAlikeByBoth(int row, bool filled)
    {
        var the = new Case("restricted", [("sprk_a", "A")], [Copy("sprk_a", "sprk_x")], []);

        (await Repaired(the, AccessPermissionLevels.Restricted, row)).ContainsKey("sprk_x").Should().Be(filled);
        (await Loaded(the, AccessPermissionLevels.Restricted, row)).ContainsKey("sprk_x").Should().Be(filled);
    }

    // ── Which record the values come from ─────────────────────────────────────────────────────────────────────────────

    /// <summary>The difference of a row that names its matter by the pair only: a load's stamp files it under the matter before it is
    /// mapped, and Repair maps such a row once it is filed there, because its owner is decided over the typed lookups.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APair_IsMappedFromItsMatter_ByRepairOnceTheRowIsFiledThere_AsALoadFilesIt(bool filed)
    {
        var rule = Copy("sprk_clientname", "sprk_x");
        var repair = new RepairWorld();
        repair.SeedMatterType();
        repair.Map(Matter, Event, rule);
        var row = new Dictionary<string, object>
        {
            ["ownerid"] = Ref("systemuser", RepairWorld.PersonInChild),
            [RecordColumnSets.RegardingPairTypeColumn] = Ref("sprk_recordtype_ref", RepairWorld.MatterType),
            [RecordColumnSets.RegardingPairIdColumn] = RepairWorld.Matter.ToString("D"),
        };
        if (filed)
            row["sprk_regardingmatter"] = Ref(Matter, RepairWorld.Matter);
        var id = repair.RowOf(Event, Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.ChildBu, row);
        await repair.RepairAsync(Event, id);

        var load = new FieldMappingFixture { Rules = [rule] };
        load.Parent["sprk_clientname"] = RepairWorld.MatterClient;
        var decision = await load.Decide(New(Event,
            (RecordColumnSets.RegardingPairTypeColumn, Ref("sprk_recordtype_ref", FieldMappingFixture.MatterType)),
            (RecordColumnSets.RegardingPairIdColumn, MatterId.ToString("D"))));

        Mapped(repair, "sprk_x").Should().Be(filed ? RepairWorld.MatterClient : null);
        decision.DerivedValues["sprk_regardingmatter"].Should().Be(Ref(Matter, MatterId));
        decision.DerivedValues["sprk_x"].Should().Be(RepairWorld.MatterClient);
    }

    [Fact]
    public async Task ARowUnderACommunication_WithItsMatterStampSupplied_IsMappedFromTheCommunicationByBoth()
    {
        var rule = Copy("sprk_subject", "sprk_x");
        var repair = new RepairWorld();
        repair.Map(Message, Event, rule);
        await repair.RepairAsync(Event, repair.EventUnderTheCommunication(RepairWorld.Matter));

        var load = new FieldMappingFixture
        {
            Parent = new Entity(Message, InvoiceId)
            {
                ["ownerid"] = OwnerFixture.Team(OwnerFixture.OwnerTeam),
                ["sprk_subject"] = RepairWorld.CommunicationSubject,
            },
            Rules = [rule],
        };
        load.Rows[new(Message, InvoiceId)] = new(
            CoreAncestorRowKind.Derived, [new CoreAncestorStamp(Matter, "sprk_regardingmatter", MatterId)])
        { RowVersion = OwnerFixture.ParentVersion };
        var decision = await load.Decide(NewUnderTheMatter(Event, ("sprk_regardingcommunication", Ref(Message, InvoiceId))));

        Mapped(repair, "sprk_x").Should().Be(RepairWorld.CommunicationSubject);
        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues["sprk_x"].Should().Be(RepairWorld.CommunicationSubject);
    }

    [Fact]
    public async Task ARowUnderSeveralRecords_IsMappedByNeither()
    {
        var rule = Copy("sprk_clientname", "sprk_x");
        var repair = new RepairWorld();
        repair.Map(Matter, Event, rule);
        var id = repair.EventUnderTheMatter(null, null, null);
        repair.MatterUnderAnOrdinaryProject(); // the world's ordinary project
        repair.Directory.Row(Event, id)["sprk_regardingproject"] = Ref("sprk_project", RepairWorld.OrdinaryProject);
        await repair.RepairAsync(Event, id);

        var load = new FieldMappingFixture { Rules = [rule] };
        load.Parent["sprk_clientname"] = RepairWorld.MatterClient;
        var decision = await load.Decide(NewUnderTheMatter(Event, ("sprk_regardingproject", Ref("sprk_project", ProjectId))));

        Mapped(repair, "sprk_x").Should().BeNull();
        decision.Code.Should().BeNull();
        decision.DerivedValues.Should().NotContainKey("sprk_x");
    }

    [Fact]
    public async Task ACommunicationUnderAMatter_IsMappedAlikeByBoth()
    {
        FieldMappingRuleEntity[] rules =
        [
            Copy("sprk_clientname", "sprk_x"), Expression(MappingTypeTemplate, "For {sprk_clientname}", "sprk_y"),
            Copy("sprk_person", "sprk_assignedtoexternal", FieldTypeLookup), Copy("sprk_clientname", "sprk_accesspermission"),
        ];
        var repair = new RepairWorld();
        repair.Map(Matter, Message, rules);
        repair.Directory.Row(Matter, RepairWorld.Matter)["sprk_person"] = Ref("contact", PersonId);
        await repair.RepairAsync(Message, repair.UnderTheMatter(Message));

        var load = new FieldMappingFixture { Rules = [.. rules] };
        load.Parent["sprk_clientname"] = RepairWorld.MatterClient;
        load.Parent["sprk_person"] = Ref("contact", PersonId);
        var decision = await load.Decide(NewUnderTheMatter(Message));

        decision.Code.Should().BeNull(decision.Reason);
        Mapped(repair, "sprk_x").Should().Be(RepairWorld.MatterClient);
        foreach (var column in new[] { "sprk_x", "sprk_y", "sprk_assignedtoexternal" })
            Mapped(repair, column).Should().NotBeNull(column).And.Be(decision.DerivedValues[column]);
        Mapped(repair, "sprk_accesspermission").Should().BeNull();
        load.Target("sprk_accesspermission").State.Should().NotBe(MappedTargetState.Filled);
    }

    /// <summary>A pair that names a party: nothing is mapped from it by either. Repair maps from a record the owner was decided over, and
    /// a party is no ownership parent.</summary>
    [Theory]
    [InlineData("contact", "sprk_regardingcontact")]
    [InlineData("sprk_organization", "sprk_regardingorganization")]
    [InlineData("account", "sprk_regardingaccount")]
    public async Task ARowWhosePairNamesAParty_IsMappedByNeither(string party, string column)
    {
        CoreAncestorTaxonomy.PartyRegardingColumns[Event].Should().Contain((column, party), "premise");
        var type = Guid.Parse("f6300000-0000-0000-0000-00000000000f");
        var rule = Copy("sprk_name", "sprk_x");
        var repair = new RepairWorld();
        repair.Map(party, Event, rule);
        repair.Directory.WithRecord("sprk_recordtype_ref", type, null,
            extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = party });
        repair.Directory.WithRecord(party, PersonId, Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.ChildBu,
            extra: new Dictionary<string, object> { ["sprk_name"] = "A party" });
        var outcome = await repair.RepairAsync(Event, repair.RowOf(
            Event, Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.ChildBu, new Dictionary<string, object>
            {
                ["ownerid"] = Ref("systemuser", RepairWorld.PersonInChild),
                [RecordColumnSets.RegardingPairTypeColumn] = Ref("sprk_recordtype_ref", type),
                [RecordColumnSets.RegardingPairIdColumn] = PersonId.ToString("D"),
                [column] = Ref(party, PersonId),
            }));

        var load = new FieldMappingFixture { Parent = new Entity(party, PersonId) { ["sprk_name"] = "A party" }, Rules = [rule] };
        load.Types[type] = party;
        var decision = await load.Decide(New(Event,
            (RecordColumnSets.RegardingPairTypeColumn, Ref("sprk_recordtype_ref", type)),
            (RecordColumnSets.RegardingPairIdColumn, PersonId.ToString("D")), (column, Ref(party, PersonId))));

        Mapped(repair, "sprk_x").Should().BeNull();
        outcome.Fields.Should().ContainSingle(f => f.Part == RecordRepairPart.Mapping).Which.State.Should().Be(RecordRepairFieldState.Skipped);
        decision.Code.Should().BeNull(decision.Reason);
        decision.DerivedValues.Should().NotContainKey("sprk_x");
        load.Outcome!.Reason.Should().Be(LoadedMappingReason.PairNamesAParty);
    }

    /// <summary>The differences on a document: a load never fills a link of the document's, nor marks an ordinary document as an
    /// email. The assigned people are filled by both: no list names a document's columns.</summary>
    [Fact]
    public async Task OnADocument_ALoadLeavesOutItsLinksAndAnEmailsMark_AndTheRestIsTheSame()
    {
        FieldMappingRuleEntity[] rules =
        [
            Copy("sprk_a", "sprk_x"), Copy("sprk_a", "sprk_emailsubject"), Copy("sprk_person", "sprk_relatedcontact", FieldTypeLookup),
            Copy("sprk_person", "sprk_assignedtoexternal", FieldTypeLookup),
        ];
        var repair = new RepairWorld();
        repair.Map(Matter, Document, rules);
        repair.Directory.Row(Matter, RepairWorld.Matter)["sprk_a"] = "A";
        repair.Directory.Row(Matter, RepairWorld.Matter)["sprk_person"] = Ref("contact", PersonId);
        await repair.RepairAsync(Document, repair.DocumentUnderTheMatter(null, null));

        var load = new FieldMappingFixture { Rules = [.. rules] };
        load.Parent["sprk_a"] = "A";
        load.Parent["sprk_person"] = Ref("contact", PersonId);
        var decision = await load.Decide(NewUnderTheMatter(Document));

        decision.Code.Should().BeNull(decision.Reason);
        foreach (var column in new[] { "sprk_x", "sprk_assignedtoexternal" })
            Mapped(repair, column).Should().NotBeNull(column).And.Be(decision.DerivedValues[column]);
        foreach (var (column, reason) in new[]
                 {
                     ("sprk_emailsubject", LoadedMappingReason.EmailMark), ("sprk_relatedcontact", LoadedMappingReason.SuppliedElsewhere),
                 })
        {
            Mapped(repair, column).Should().NotBeNull($"{column}: Repair fills it");
            decision.DerivedValues.Should().NotContainKey(column);
            load.Target(column).Reason.Should().Be(reason);
        }
    }

    private static object? Mapped(RepairWorld world, string column) =>
        world.Writes.SelectMany(w => w.Fields).Where(f => f.Key == column).Select(f => f.Value).SingleOrDefault();

    /// <summary>The columns of <paramref name="the"/>'s rules a load of a new event fills.</summary>
    private static async Task<Dictionary<string, object>> Loaded(
        Case the, int source = AccessPermissionLevels.Standard, int row = AccessPermissionLevels.Standard)
    {
        var world = new FieldMappingFixture { Rules = [.. the.Rules], Level = row };
        foreach (var (column, value) in the.Values)
            world.Parent[column] = value;
        world.Parent["sprk_accesspermission"] = new OptionSetValue(source);
        foreach (var (column, label) in the.Labels ?? [])
            world.Parent.FormattedValues[column] = label;
        foreach (var (column, metadata) in the.Source ?? [])
            world.SourceOverrides[column] = metadata;
        foreach (var (column, metadata) in the.Target ?? [])
            world.TargetOverrides[column] = metadata;

        var decision = await world.Decide(NewUnderTheMatter(Event));

        decision.Code.Should().BeNull(decision.Reason);
        return Targets(the, decision.DerivedValues.Where(v => v.Key != "sprk_accesspermission").Select(v => (v.Key, v.Value)));
    }

    /// <summary>The columns of <paramref name="the"/>'s rules Repair fills on the same event.</summary>
    private static async Task<Dictionary<string, object>> Repaired(
        Case the, int source = AccessPermissionLevels.Standard, int row = AccessPermissionLevels.Standard)
    {
        var world = new RepairWorld();
        var matter = world.Directory.Row(Matter, RepairWorld.Matter);
        foreach (var (column, value) in the.Values)
            matter[column] = value;
        matter["sprk_accesspermission"] = new OptionSetValue(source);
        foreach (var (column, label) in the.Labels ?? [])
            matter.FormattedValues[column] = label;
        foreach (var (column, metadata) in the.Source ?? [])
            world.ColumnOverrides[(Matter, column)] = metadata;
        foreach (var (column, metadata) in the.Target ?? [])
            world.ColumnOverrides[(Event, column)] = metadata;
        world.Map(Matter, Event, the.Rules);
        var id = world.EventUnderTheMatter(null, null, null);
        world.Directory.Row(Event, id)["sprk_accesspermission"] = new OptionSetValue(row);

        var outcome = await world.RepairAsync(Event, id);

        var repaired = outcome.Fields.Where(f => f.Part == RecordRepairPart.Mapping && f.State == RecordRepairFieldState.Repaired).Select(f => f.Column);
        return Targets(the, world.Writes.SelectMany(w => w.Fields).Where(f => repaired.Contains(f.Key)).Select(f => (f.Key, (object?)f.Value)));
    }

    private static Dictionary<string, object> Targets(Case the, IEnumerable<(string Column, object? Value)> written) =>
        written.Where(w => the.Rules.Any(r => r.TargetField == w.Column)).ToDictionary(w => w.Column, w => w.Value!);
}
