using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-ip-module-r1 (owner 2026-12-25): the repair of an event filed under an IP right or a family. It gets the mapped values, the
/// field-secured ones included; the two columns of <see cref="AccessModelSourceColumns.NeverCopied"/> are copied from no right.
/// </summary>
public sealed partial class RecordRepairModeTests
{
    /// <summary>An event filed under a right or a family that holds the same values, with <paramref name="rules"/> between the two tables.</summary>
    private Guid AnEventUnder(string source, params FieldMappingRuleEntity[] rules)
    {
        var sourceId = Guid.NewGuid();
        _world.Directory.WithIpOwnerTeams().WithRecord(
            source, sourceId, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.IpOwnerTeam,
            extra: new Dictionary<string, object>
            {
                ["sprk_title"] = "Widget",
                ["sprk_stageid"] = new EntityReference("sprk_ipstage_ref", Guid.NewGuid()) { Name = "Pending" },
                ["sprk_accesspermission"] = new OptionSetValue(InheritedAccessPermission.Standard),
            });
        _world.Directory.WithRecord(
            "sprk_ipfamily", RightsFamily, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.IpOwnerTeam);
        _world.StampOfAnIpRecord(source, sourceId, RightsFamily);
        _world.Map(source, "sprk_event", rules);
        var id = Guid.NewGuid();
        _world.Directory.WithRecord("sprk_event", id, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.IpOwnerTeam,
            extra: new Dictionary<string, object> { [source.Replace("sprk_", "sprk_regarding")] = new EntityReference(source, sourceId) });
        return id;
    }

    public static TheoryData<string, FieldMappingRuleEntity> RulesThatReadAColumnNeverCopiedFromARight() => new()
    {
        { "copy", RepairWorld.CopyBoolean("sprk_issecure", "sprk_flagged", 1) },
        { "concat", RepairWorld.Expression(CreateTimeFieldMapping.MappingTypeConcat, "{sprk_title} {sprk_issecure}", "sprk_note", 1) },
        { "template", RepairWorld.Expression(CreateTimeFieldMapping.MappingTypeTemplate, "{sprk_title}, {sprk_accesspermission}", "sprk_note", 1) },
    };

    [Theory]
    [MemberData(nameof(RulesThatReadAColumnNeverCopiedFromARight))]
    public async Task ARowUnderARight_GetsNothingFromAColumnNeverCopiedFromIt_AndTheOtherRulesStillFill(string what, FieldMappingRuleEntity rule)
    {
        var id = AnEventUnder("sprk_ipright", rule, RepairWorld.Copy("sprk_title", "sprk_subject", 2));

        var outcome = await _world.RepairAsync("sprk_event", id);

        var written = _world.Writes.SelectMany(w => w.Fields).ToDictionary(f => f.Key, f => f.Value);
        written.Should().NotContainKey(rule.TargetField, what).And.Contain("sprk_subject", "Widget");
        Field(outcome, RecordRepairPart.Mapping, rule.TargetField).ReasonCode.Should().Be(RecordRepairReason.MappingNoValue);
        outcome.Warnings.Should().Equal(AccessModelSourceColumns.NotCopiedWarning(rule.TargetField));
    }

    [Theory]
    [InlineData("sprk_ipright")]
    [InlineData("sprk_ipfamily")]
    public async Task ARowUnderARightOrAFamily_GetsTheMappedValueOfAFieldSecuredColumn(string source)
    {
        _world.ColumnOverrides[(source, "sprk_stageid")] = RepairWorld.Typed("sprk_stageid", "Lookup") with { IsSecured = true };
        var id = AnEventUnder(source, RepairWorld.Expression(CreateTimeFieldMapping.MappingTypeTemplate, "{sprk_stageid}", "sprk_note", 1));

        var outcome = await _world.RepairAsync("sprk_event", id);

        _world.Writes.SelectMany(w => w.Fields).Should().Contain(f => f.Key == "sprk_note" && Equals(f.Value, "Pending"));
        outcome.Warnings.Should().BeEmpty();
    }

    /// <summary>A family's columns of the same names: the column is not copied, and the rule still writes the rest of its text.</summary>
    [Fact]
    public async Task ARowUnderAFamily_StillGetsTheRestOfARulesText()
    {
        var id = AnEventUnder(
            "sprk_ipfamily", RepairWorld.Expression(CreateTimeFieldMapping.MappingTypeTemplate, "{sprk_title}, {sprk_issecure}", "sprk_note", 1));

        await _world.RepairAsync("sprk_event", id);

        _world.Writes.SelectMany(w => w.Fields).Single(f => f.Key == "sprk_note").Value.Should().BeOfType<string>()
            .Which.Should().StartWith("Widget,").And.NotContainEquivalentOf("false");
    }
}
