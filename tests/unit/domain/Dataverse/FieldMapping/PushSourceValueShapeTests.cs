using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Models.FieldMapping;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;

/// <summary>
/// DI-189 (#3432): the push's source read (<see cref="FieldMappingEndpoints.ToClrValue"/> through
/// <see cref="FieldMappingPushLookups.MapSourceRow"/>) over real Dataverse JSON. Its <c>TryGetInt64 ? l : GetDouble()</c>
/// conditional was typed <see cref="double"/>, so a choice arrived as <c>100000002.0</c>, never matched MapSourceRow's
/// <see cref="long"/> test, lost its label, and a Copy into a Text target wrote the number instead of the label.
/// </summary>
public class PushSourceValueShapeTests
{
    private const string Row =
        "{\"sprk_status\":100000002,\"sprk_status@OData.Community.Display.V1.FormattedValue\":\"Active\","
        + "\"sprk_count\":42,\"sprk_amount\":1500,\"sprk_rate\":1500.25,\"sprk_flag\":true,\"sprk_name\":\"n\",\"sprk_empty\":null}";

    private static readonly IReadOnlyDictionary<string, string> Attributes = new Dictionary<string, string>
    {
        ["sprk_status"] = "Picklist",
        ["sprk_count"] = "Integer",
        ["sprk_amount"] = "Money",
        ["sprk_rate"] = "Decimal",
        ["sprk_flag"] = "Boolean",
        ["sprk_name"] = "String",
        ["sprk_empty"] = "Integer",
    };

    private static Dictionary<string, object?> SourceValues() => SourceValuesOf(Row);

    private static Dictionary<string, object?> SourceValuesOf(string row) =>
        FieldMappingPushLookups.MapSourceRow(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(row)!,
            Attributes.Keys,
            Attributes,
            new Dictionary<string, string>(),
            FieldMappingEndpoints.ToClrValue);

    [Fact]
    public void A_choice_carries_its_number_and_label_and_other_values_keep_their_shapes()
    {
        var values = SourceValues();

        values["sprk_status"].Should().Be(new SourceChoiceValue(100000002, "Active"));
        values["sprk_count"].Should().BeOfType<long>().Which.Should().Be(42L);
        values["sprk_amount"].Should().BeOfType<long>().Which.Should().Be(1500L);
        values["sprk_rate"].Should().BeOfType<double>().Which.Should().Be(1500.25);
        values["sprk_flag"].Should().Be(true);
        values["sprk_name"].Should().Be("n");
        values["sprk_empty"].Should().BeNull();
    }

    [Fact]
    public void A_choice_copied_into_a_text_column_writes_its_label()
    {
        var payload = new Dictionary<string, object?>();

        var result = FieldMappingEndpoints.ApplyMappingRule(
            Rule("sprk_status", "OptionSet", "sprk_statustext", "Text"), SourceValues(), payload);

        result.Status.Should().Be(FieldMappingStatus.Mapped, result.ErrorMessage);
        payload["sprk_statustext"].Should().Be("Active");
    }

    [Fact]
    public void A_choice_with_no_formatted_label_carries_its_number_and_no_label()
    {
        var values = SourceValuesOf("{\"sprk_status\":100000002}");

        values["sprk_status"].Should().Be(new SourceChoiceValue(100000002, null));
    }

    [Fact]
    public void A_choice_with_no_formatted_label_copied_into_a_text_column_writes_the_number_as_text()
    {
        var payload = new Dictionary<string, object?>();

        var result = FieldMappingEndpoints.ApplyMappingRule(
            Rule("sprk_status", "OptionSet", "sprk_statustext", "Text"), SourceValuesOf("{\"sprk_status\":100000002}"), payload);

        result.Status.Should().Be(FieldMappingStatus.Mapped, result.ErrorMessage);
        payload["sprk_statustext"].Should().Be("100000002");
    }

    [Fact]
    public void A_choice_copied_into_a_choice_column_writes_its_number()
    {
        var payload = new Dictionary<string, object?>();

        var result = FieldMappingEndpoints.ApplyMappingRule(
            Rule("sprk_status", "OptionSet", "sprk_otherstatus", "OptionSet"), SourceValues(), payload);

        result.Status.Should().Be(FieldMappingStatus.Mapped, result.ErrorMessage);
        payload["sprk_otherstatus"].Should().Be(100000002);
    }

    [Theory]
    [InlineData("sprk_amount", 1500L)]
    [InlineData("sprk_count", 42L)]
    public void A_whole_number_is_copied_as_a_whole_number(string source, long expected)
    {
        var payload = new Dictionary<string, object?>();

        var result = FieldMappingEndpoints.ApplyMappingRule(Rule(source, "Number", "sprk_target", "Number"), SourceValues(), payload);

        result.Status.Should().Be(FieldMappingStatus.Mapped, result.ErrorMessage);
        payload["sprk_target"].Should().Be(expected);
    }

    [Fact]
    public void A_fractional_number_is_copied_unchanged()
    {
        var payload = new Dictionary<string, object?>();

        var result = FieldMappingEndpoints.ApplyMappingRule(Rule("sprk_rate", "Number", "sprk_target", "Number"), SourceValues(), payload);

        result.Status.Should().Be(FieldMappingStatus.Mapped, result.ErrorMessage);
        payload["sprk_target"].Should().Be(1500.25);
    }

    private static FieldMappingRuleDto Rule(string source, string sourceType, string target, string targetType) => new()
    {
        Id = Guid.NewGuid(),
        SourceField = source,
        SourceFieldType = sourceType,
        TargetField = target,
        TargetFieldType = targetType,
        MappingType = "Copy",
    };
}
