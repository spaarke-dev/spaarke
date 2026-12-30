using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// data-onboarding task 015 slice 4d-4: the same rules and parent through a create (the real <see cref="RecordCreationService"/> with
/// field mapping asked for) and through a load's registry. The assigned people and firms a load fills are those a create fills.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    private static readonly Guid AssignedFirm = Guid.Parse("a0140000-0000-4000-8000-0000000000f1");

    private static string MatterBind(string table) => table == "sprk_document" ? "sprk_Matter@odata.bind" : "sprk_RegardingMatter@odata.bind";

    /// <summary>One create of a <paramref name="table"/> under the ordinary matter, mapped by <paramref name="rules"/>.</summary>
    private async Task<IReadOnlyDictionary<string, object?>> CreatedWith(string table, params FieldMappingRuleEntity[] rules)
    {
        if (table != "sprk_event")
            _stamps.WithColumn(table, AccessInheritanceColumn);
        var columns = _user.Columns.GetValueOrDefault(table) ?? new();
        foreach (var rule in rules)
            columns[rule.TargetField] = (RepairWorld.AttributeTypeOf(rule.TargetFieldType), true);
        _user.Columns[table] = columns;
        Profile("sprk_matter", table, rules);
        var body = new Dictionary<string, object?> { [MatterBind(table)] = $"/sprk_matters({OrdinaryMatter:D})" };

        var outcome = await Service().CreateAsync(Request(table, body), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        return _creates.Should().ContainSingle().Subject.Fields;
    }

    private const string AccessInheritanceColumn = RecordColumnSets.DocumentAccessRecordColumn;

    [Theory]
    [InlineData("sprk_event", "sprk_assignedattorney1", "contact")]
    [InlineData("sprk_event", "sprk_assignedlawfirm1", "sprk_organization")]
    [InlineData("sprk_event", "sprk_assignedto", "contact")]
    [InlineData("sprk_communication", "sprk_assignedtoexternal", "contact")]
    [InlineData("sprk_document", "sprk_assignedtoexternal", "contact")]
    public async Task LoadParity_AnAssignedColumn_IsFilledAlikeByACreateAndALoad(string table, string column, string kind)
    {
        var rule = Rule("sprk_assignedsource", column, Lookup);
        var assignee = new EntityReference(kind, kind == "contact" ? Assignee : AssignedFirm);
        _sources[("sprk_matter", OrdinaryMatter)]["sprk_assignedsource"] = assignee;
        var load = new FieldMappingFixture { Rules = [rule] };
        load.Parent["sprk_assignedsource"] = assignee;

        var created = await CreatedWith(table, rule);
        var loaded = await load.Decide(FieldMappingFixture.NewUnderTheMatter(table));

        loaded.Code.Should().BeNull(loaded.Reason);
        var value = loaded.DerivedValues[column].Should().BeOfType<EntityReference>().Subject;
        LookupsOf(created).Should().ContainKey(column, "a create fills it").WhoseValue
            .Should().Be($"/{value.LogicalName}s({value.Id:D})", "a load fills the same record");
    }

    /// <summary>The named difference: on a table whose rows record their own narrowing a create may fill the Access Permission from a
    /// rule. A load gives the row what its parents give it, and Repair never maps the column.</summary>
    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("sprk_document")]
    public async Task LoadParity_TheAccessPermission_MayBeFilledFromARuleByACreate_AndByNeitherRepairNorALoad(string table)
    {
        const string column = RecordColumnSets.AccessPermissionColumn;
        var rule = Rule(null, column, OptionSet, Default, AccessPermissionLevels.Limited.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var load = new FieldMappingFixture { Rules = [rule] };
        var repair = new RepairWorld();
        repair.Map("sprk_matter", table, rule);

        var created = await CreatedWith(table, rule);
        var loaded = await load.Decide(FieldMappingFixture.NewUnderTheMatter(table));
        var repaired = await repair.RepairAsync(table, repair.UnderTheMatter(table));

        ((JsonElement)created[column]!).GetInt32().Should().Be(AccessPermissionLevels.Limited, "the create takes the rule's level");
        loaded.Code.Should().BeNull(loaded.Reason);
        loaded.DerivedValues[column].Should().BeEquivalentTo(new OptionSetValue(AccessPermissionLevels.Standard), "the level the matter gives");
        load.Target(column).State.Should().NotBe(MappedTargetState.Filled);
        repair.Writes.SelectMany(w => w.Fields.Keys).Should().NotContain(column);
        repaired.Fields.Should().ContainSingle(f => f.Part == RecordRepairPart.Mapping && f.Column == column)
            .Which.State.Should().Be(RecordRepairFieldState.Skipped);
    }

    /// <summary>The lookups a create binds, by column.</summary>
    private static Dictionary<string, string?> LookupsOf(IReadOnlyDictionary<string, object?> fields) =>
        fields.Where(f => f.Key.EndsWith("@odata.bind", StringComparison.Ordinal))
            .ToDictionary(f => f.Key[..^"@odata.bind".Length].ToLowerInvariant(), f => (f.Value as JsonElement?)?.GetString() ?? f.Value as string);
}
