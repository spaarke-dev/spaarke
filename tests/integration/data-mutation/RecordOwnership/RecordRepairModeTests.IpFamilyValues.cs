using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-ip-module-r1 DEF-31: Repair and the value record of an IP right (<see cref="IpFamilyValues"/>). A column the family gave a value and
/// that is empty now was emptied on the right, so it is not filled again; every other empty column is filled as before, with its entry in the
/// same write.
/// </summary>
public sealed partial class RecordRepairModeTests
{
    private static readonly Guid RightsFamily = Guid.Parse("a0310000-0000-4000-8000-000000000001");
    private static readonly Guid AnotherColumnsFamilyValue = Guid.Parse("a0310000-0000-4000-8000-000000000002");

    /// <summary>A right under its family, owned by the IP team, with a rule for its title and its goods; <paramref name="entries"/> by the right's id.</summary>
    private Guid RightUnderItsFamily(
        Func<Guid, string?>? entries = null, Dictionary<string, object>? values = null, string? familysTitle = "The family's")
    {
        var family = new Dictionary<string, object> { ["sprk_goods"] = "Bolts" };
        if (familysTitle is not null)
            family["sprk_title"] = familysTitle;
        _world.Directory.WithIpOwnerTeams()
            .WithRecord("sprk_ipfamily", RightsFamily, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.IpOwnerTeam, extra: family);
        _world.Map("sprk_ipfamily", "sprk_ipright",
            RepairWorld.Copy("sprk_title", "sprk_title", 1),
            RepairWorld.Copy("sprk_goods", "sprk_goodsnotes", 2));
        var id = Guid.NewGuid();
        var extra = new Dictionary<string, object> { ["sprk_familyid"] = new EntityReference("sprk_ipfamily", RightsFamily) };
        if (entries?.Invoke(id) is { } stored)
            extra[IpFamilyValues.Column] = stored;
        foreach (var (column, value) in values ?? [])
            extra[column] = value;
        _world.Directory.WithRecord("sprk_ipright", id, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.IpOwnerTeam, extra: extra);
        return id;
    }

    private static string Entry(Guid right, string column, object? given) =>
        $"{column}:{IpFamilyValues.Fingerprint(right, column, IpFamilyValues.Canonical(given)!)}";

    private IReadOnlyDictionary<string, object> OnlyWrite() => _world.Writes.Should().ContainSingle().Subject.Fields;

    [Fact]
    public async Task ARightsColumn_TheFamilyGaveAValue_AndThatIsEmptyNow_IsNotFilled_WithItsOwnReason()
    {
        var id = RightUnderItsFamily(
            right => $"1;{Entry(right, "sprk_title", "What it was then")}", new() { ["sprk_goodsnotes"] = "Mine" });

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        _world.Writes.Should().BeEmpty();
        outcome.Status.Should().Be(RecordRepairStatus.NothingToRepair);
        var field = Field(outcome, RecordRepairPart.Mapping, "sprk_title");
        field.State.Should().Be(RecordRepairFieldState.Skipped);
        field.ReasonCode.Should().Be(RecordRepairReason.MappedValueEmptiedOnTheRight);
        Field(outcome, RecordRepairPart.Mapping, "sprk_goodsnotes").State.Should().Be(RecordRepairFieldState.Present);
        RecordRepairOutcome.TransientReasons.Should().NotContain(RecordRepairReason.MappedValueEmptiedOnTheRight);
    }

    [Fact]
    public async Task ARightsColumn_ThatAPersonTypedOver_AndThatIsEmptyNow_IsNotFilled()
    {
        var id = RightUnderItsFamily(_ => $"1;sprk_title:{IpFamilyValues.ChangedSince}", new() { ["sprk_goodsnotes"] = "Mine" });

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        _world.Writes.Should().BeEmpty();
        Field(outcome, RecordRepairPart.Mapping, "sprk_title").ReasonCode.Should().Be(RecordRepairReason.MappedValueEmptiedOnTheRight);
    }

    [Fact]
    public async Task ARightsColumn_TheFamilyHadNothingFor_IsFilledWhenItHasAValue_AndItsEntryIsReplacedInTheSameWrite()
    {
        var id = RightUnderItsFamily(
            right => $"1;{Entry(right, "sprk_goodsnotes", "Nuts")};{Entry(right, "sprk_title", null)}");

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        var write = OnlyWrite();
        write.Keys.Should().BeEquivalentTo("sprk_title", IpFamilyValues.Column);
        write["sprk_title"].Should().Be("The family's");
        write[IpFamilyValues.Column].Should().Be($"1;{Entry(id, "sprk_goodsnotes", "Nuts")};{Entry(id, "sprk_title", "The family's")}",
            "the emptied column's own entry stays");
        Field(outcome, RecordRepairPart.Mapping, "sprk_goodsnotes").ReasonCode.Should().Be(RecordRepairReason.MappedValueEmptiedOnTheRight);
        outcome.Fields.Should().NotContain(f => f.Column == IpFamilyValues.Column);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2;sprk_title:0123456789abcdef")] // another format version
    [InlineData("1;sprk_title:0123456789abcdef;x")] // damaged
    public async Task ARightWithoutAReadableRecord_IsFilledAsBefore_WithTheEntriesInTheSameWrite_AndASecondRunWritesNothing(string? stored)
    {
        var id = RightUnderItsFamily(_ => stored);

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        outcome.Status.Should().Be(RecordRepairStatus.Repaired);
        var write = OnlyWrite();
        write["sprk_title"].Should().Be("The family's");
        write["sprk_goodsnotes"].Should().Be("Bolts");
        write[IpFamilyValues.Column].Should().Be($"1;{Entry(id, "sprk_goodsnotes", "Bolts")};{Entry(id, "sprk_title", "The family's")}");

        var second = await _world.RepairAsync("sprk_ipright", id);

        second.Status.Should().Be(RecordRepairStatus.NothingToRepair);
        _world.Writes.Should().ContainSingle();
    }

    [Theory]
    [InlineData("sprk_issecure", RecordRepairReason.MappingFilingUndecided)]
    [InlineData("sprk_accesspermission", RecordRepairReason.MappingSourceRestricted)]
    public async Task ARightThatIsNotSecureOrRestricted_GetsNothingFromAFamilyThatIs_AndTheReasonIsNamed(string column, string reason)
    {
        var id = RightUnderItsFamily();
        _world.Directory.Row("sprk_ipfamily", RightsFamily)[column] =
            column == "sprk_issecure" ? true : new OptionSetValue(InheritedAccessPermission.Restricted);

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        _world.Writes.Should().NotContain(w => w.Fields.ContainsKey("sprk_title") || w.Fields.ContainsKey(IpFamilyValues.Column));
        outcome.Fields.Should().Contain(f => f.Part == RecordRepairPart.Mapping && f.ReasonCode == reason);
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("concat")]
    [InlineData("template")]
    [InlineData("target")]
    public async Task ARuleThatNamesTheValueRecord_IsNotApplied_AndIsNamed_AndTheOtherRuleIs(string shape)
    {
        var id = RightUnderItsFamily();
        _world.Directory.Row("sprk_ipfamily", RightsFamily)[IpFamilyValues.Column] = "1;x:0123456789abcdef";
        _world.Map("sprk_ipfamily", "sprk_ipright",
            RepairWorld.Copy("sprk_title", "sprk_title", 1),
            shape switch
            {
                "copy" => RepairWorld.Copy(" SPRK_FamilyValues ", "sprk_goodsnotes", 2),
                "concat" => RepairWorld.Expression(CreateTimeFieldMapping.MappingTypeConcat, "{sprk_title}{ sprk_familyvalues }", "sprk_goodsnotes", 2),
                "template" => RepairWorld.Expression(CreateTimeFieldMapping.MappingTypeTemplate, "Holds {sprk_familyvalues}", "sprk_goodsnotes", 2),
                _ => RepairWorld.Copy("sprk_goods", IpFamilyValues.Column, 2),
            });

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        var write = OnlyWrite();
        write.Keys.Should().BeEquivalentTo("sprk_title", IpFamilyValues.Column);
        write[IpFamilyValues.Column].Should().Be($"1;{Entry(id, "sprk_title", "The family's")}");
        if (shape == "target")
            Field(outcome, RecordRepairPart.Mapping, IpFamilyValues.Column).State.Should().Be(RecordRepairFieldState.Skipped);
        else
            outcome.Warnings.Should().ContainSingle(w => w.Contains("\"sprk_goodsnotes\"")).Which.Should().Be(IpFamilyValues.RuleSkippedWarning("sprk_goodsnotes"));
    }

    [Fact]
    public async Task ARightsRestrictedParentRight_IsNoSourceOfRepair()
    {
        var parent = Guid.NewGuid();
        var id = RightUnderItsFamily(values: new() { ["sprk_parentrightid"] = new EntityReference("sprk_ipright", parent) });
        _world.Directory.WithRecord("sprk_ipright", parent, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.IpOwnerTeam, extra: new()
        {
            ["sprk_title"] = "The parent right's",
            ["sprk_accesspermission"] = new OptionSetValue(InheritedAccessPermission.Restricted),
        });
        _world.Map("sprk_ipright", "sprk_ipright", RepairWorld.Copy("sprk_title", "sprk_title", 1));

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        outcome.Status.Should().Be(RecordRepairStatus.Repaired);
        OnlyWrite()["sprk_title"].Should().Be("The family's", "a right is filed under its family, not under its parent right");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AValueMappedFromAnotherRight_GetsNoEntry_AndARestrictedRightGivesNone(bool restricted)
    {
        var (typeOfRights, source) = (Guid.NewGuid(), Guid.NewGuid());
        var id = RightUnderItsFamily(values: new()
        {
            ["sprk_parentrightid"] = new EntityReference("sprk_ipright", source),
            ["sprk_regardingrecordid"] = source.ToString("D"),
            ["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", typeOfRights),
        });
        var values = new Dictionary<string, object> { ["sprk_title"] = "The other right's" };
        if (restricted)
            values["sprk_accesspermission"] = new OptionSetValue(InheritedAccessPermission.Restricted);
        _world.Directory
            .WithRecord("sprk_recordtype_ref", typeOfRights, null, extra: new() { ["sprk_recordlogicalname"] = "sprk_ipright" })
            .WithRecord("sprk_ipright", source, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.IpOwnerTeam, extra: values);
        _world.Map("sprk_ipright", "sprk_ipright", RepairWorld.Copy("sprk_title", "sprk_title", 1));

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        if (restricted)
        {
            _world.Writes.Should().BeEmpty();
            outcome.Fields.Should().ContainSingle(f => f.Part == RecordRepairPart.Mapping)
                .Which.ReasonCode.Should().Be(RecordRepairReason.MappingSourceRestricted);
            return;
        }

        var write = OnlyWrite();
        write["sprk_title"].Should().Be("The other right's");
        write.Should().NotContainKey(IpFamilyValues.Column, "the record is of the family's values");
    }

    [Fact]
    public async Task AColumnTheCreateLeftOut_HasNoEntry_AndIsFilled()
    {
        var id = RightUnderItsFamily(
            right => $"1;{Entry(right, "sprk_goodsnotes", "Bolts")}", new() { ["sprk_goodsnotes"] = "Bolts" });

        await _world.RepairAsync("sprk_ipright", id);

        var write = OnlyWrite();
        write["sprk_title"].Should().Be("The family's");
        write.Should().NotContainKey("sprk_goodsnotes");
        write[IpFamilyValues.Column].Should().Be($"1;{Entry(id, "sprk_goodsnotes", "Bolts")};{Entry(id, "sprk_title", "The family's")}");
    }

    [Fact]
    public async Task ARightWithEveryValue_AndNoEntries_GetsNoWriteOfEntriesAlone()
    {
        var id = RightUnderItsFamily(values: new() { ["sprk_title"] = "The family's", ["sprk_goodsnotes"] = "Bolts" });

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        outcome.Status.Should().Be(RecordRepairStatus.NothingToRepair);
        _world.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARepairThatFillsNoMappedColumn_LeavesTheRecordOutOfItsWrite()
    {
        var id = RightUnderItsFamily(
            right => $"1;{Entry(right, "sprk_title", "The family's")}", new() { ["sprk_title"] = "The family's", ["sprk_goodsnotes"] = "Bolts" });
        _world.Directory.Row("sprk_ipright", id)["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());

        await _world.RepairAsync("sprk_ipright", id);

        OnlyWrite().Should().ContainKey("ownerid").And.NotContainKey(IpFamilyValues.Column);
    }

    [Fact]
    public async Task ARightThatChangedAfterItWasRead_GetsNeitherTheValueNorItsEntry()
    {
        var id = RightUnderItsFamily();
        _world.BeforeWrite = () => _world.Directory.Write("sprk_ipright", id, new Dictionary<string, object?> { ["sprk_name"] = "Renamed" });

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        outcome.Status.Should().Be(RecordRepairStatus.RowChanged);
        _world.Directory.Row("sprk_ipright", id).Attributes.Should().NotContainKeys("sprk_title", IpFamilyValues.Column);
    }

    // The parent right counts for the Secure decision only (RecordOwnershipContext.FilingParentsOf), so the right's own family is the source.
    [Fact]
    public async Task ARightWithAParentRightOfAnotherFamily_IsFilledFromItsOwnFamily_WithTheEntriesInTheSameWrite()
    {
        var (otherFamily, parentRight) = (Guid.NewGuid(), Guid.NewGuid());
        var id = RightUnderItsFamily(values: new() { ["sprk_parentrightid"] = new EntityReference("sprk_ipright", parentRight) });
        _world.Directory
            .WithRecord("sprk_ipfamily", otherFamily, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.IpOwnerTeam,
                extra: new() { ["sprk_title"] = "Another family's", ["sprk_goods"] = "Nails" })
            .WithRecord("sprk_ipright", parentRight, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.IpOwnerTeam,
                extra: new() { ["sprk_familyid"] = new EntityReference("sprk_ipfamily", otherFamily) });

        var outcome = await _world.RepairAsync("sprk_ipright", id);

        outcome.Status.Should().Be(RecordRepairStatus.Repaired);
        var write = OnlyWrite();
        write["sprk_title"].Should().Be("The family's");
        write["sprk_goodsnotes"].Should().Be("Bolts");
        write[IpFamilyValues.Column].Should().Be($"1;{Entry(id, "sprk_goodsnotes", "Bolts")};{Entry(id, "sprk_title", "The family's")}");
    }

    [Fact]
    public void AColumnThatIsNeverFilled_KeepsItsOwnReason_AlsoWhenItWasEmptied()
    {
        var id = AnotherColumnsFamilyValue;
        var row = new Entity("sprk_ipright", id)
        {
            [IpFamilyValues.Column] = $"1;{Entry(id, "sprk_applicationnumber", "X")};{Entry(id, "sprk_issecure", true)};{Entry(id, "sprk_title", "X")}",
        };

        var columns = _world.ColumnsRepairNeverMaps("sprk_ipright", row);

        columns["sprk_applicationnumber"].Should().Be(RecordRepairReason.MappedValueFixedAfterCreate);
        columns["sprk_issecure"].Should().Be(RecordRepairReason.MappedValueConfersAccess);
        columns["sprk_title"].Should().Be(RecordRepairReason.MappedValueEmptiedOnTheRight);
        _world.ColumnsRepairNeverMaps("sprk_matter", new Entity("sprk_matter", id) { [IpFamilyValues.Column] = row[IpFamilyValues.Column] })
            .Should().NotContainKey("sprk_title", "only a right has the record");
    }

    [Fact]
    public async Task ARowOfAnotherTable_WithTheSameData_IsFilledAsBefore_AndGetsNoEntries()
    {
        var id = _world.EventUnderTheMatter(clientName: null, practiceArea: null, priority: null, indexed: true);
        var stored = $"1;{Entry(id, "sprk_clientname", "What it was then")}";
        _world.Directory.Row("sprk_event", id)[IpFamilyValues.Column] = stored;

        await _world.RepairAsync("sprk_event", id);

        var write = OnlyWrite();
        write["sprk_clientname"].Should().Be(RepairWorld.MatterClient);
        write.Should().NotContainKey(IpFamilyValues.Column);
    }

    [Fact]
    public async Task ADefaultAndATemplate_GetEntriesToo()
    {
        var id = RightUnderItsFamily();
        _world.Map("sprk_ipfamily", "sprk_ipright",
            RepairWorld.DefaultText("sprk_title", "Untitled", 1),
            RepairWorld.Expression(CreateTimeFieldMapping.MappingTypeTemplate, "Goods: {sprk_goods}", "sprk_goodsnotes", 2));

        await _world.RepairAsync("sprk_ipright", id);

        OnlyWrite()[IpFamilyValues.Column].Should().Be($"1;{Entry(id, "sprk_goodsnotes", "Goods: Bolts")};{Entry(id, "sprk_title", "Untitled")}");
    }
}

internal sealed partial class RepairWorld
{
    /// <summary>DEF-31 seam: Repair's never-map list for a row as read.</summary>
    public IReadOnlyDictionary<string, string> ColumnsRepairNeverMaps(string table, Entity row) => Service().ColumnsRepairNeverMaps(table, row);
}
