using FluentAssertions;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Dataverse;

/// <summary>
/// DI-189 (#3432): the value types <c>DataverseWebApiService.RetrieveRecordFieldsAsync</c> boxes, pinned over real Dataverse
/// JSON. A whole JSON number is a <see cref="long"/> (a choice, a whole number, a money or decimal value that happens to be
/// whole); any other number is a <see cref="double"/>. Before the fix the converter's <c>TryGetInt64 ? l : GetDouble()</c>
/// conditional was typed <see cref="double"/>, so EVERY number came back as a double and a caller matching <see cref="long"/>
/// read "no value". Every consumer of the read must accept both numeric types (the source-scan guard
/// <c>RecordReadNumericMatchGuardTests</c> keeps it so).
/// </summary>
public class RecordReadValueTypeTests
{
    [Theory]
    [InlineData("100000000", 100000000L)]      // a choice (picklist / status) value
    [InlineData("42", 42L)]                    // a whole number column
    [InlineData("-7", -7L)]
    [InlineData("0", 0L)]
    [InlineData("1500", 1500L)]                // a money value that happens to be whole
    [InlineData("9007199254740993", 9007199254740993L)] // a BigInt (versionnumber) beyond double's exact range
    public async Task A_whole_json_number_is_read_as_a_long(string json, long expected)
    {
        var row = await RealRecordRead.ReadAsync("sprk_invoice", "{\"value\":" + json + "}", "value");

        row["value"].Should().BeOfType<long>().Which.Should().Be(expected);
    }

    [Theory]
    [InlineData("1500.25", 1500.25)]           // a money value with cents
    [InlineData("1500.0000", 1500.0)]          // a money value written with its scale: not a whole JSON literal
    [InlineData("0.125", 0.125)]               // a float / decimal column
    [InlineData("12.5", 12.5)]
    [InlineData("1E+20", 1e20)]                // beyond long
    public async Task Any_other_json_number_is_read_as_a_double(string json, double expected)
    {
        var row = await RealRecordRead.ReadAsync("sprk_invoice", "{\"value\":" + json + "}", "value");

        row["value"].Should().BeOfType<double>().Which.Should().Be(expected);
    }

    [Fact]
    public async Task A_real_row_keeps_its_other_shapes()
    {
        var row = await RealRecordRead.ReadAsync(
            "sprk_spendsnapshot",
            "{\"@odata.etag\":\"W/\\\"9\\\"\",\"sprk_periodtype\":100000001,"
            + "\"sprk_periodtype@OData.Community.Display.V1.FormattedValue\":\"Quarter\",\"sprk_invoicedamount\":1500.25,"
            + "\"sprk_budgetamount\":null,\"sprk_periodkey\":\"2026-Q4\",\"sprk_issecure\":false}",
            "sprk_periodtype", "sprk_invoicedamount", "sprk_budgetamount", "sprk_periodkey", "sprk_issecure", "sprk_absent");

        row["sprk_periodtype"].Should().BeOfType<long>().Which.Should().Be(100000001L);
        row["sprk_invoicedamount"].Should().BeOfType<double>().Which.Should().Be(1500.25);
        row["sprk_budgetamount"].Should().BeNull();
        row["sprk_periodkey"].Should().Be("2026-Q4");
        row["sprk_issecure"].Should().BeOfType<bool>().Which.Should().BeFalse();
        row.Should().ContainKey("sprk_absent").WhoseValue.Should().BeNull("a column the row does not carry reads as null");
    }

    [Fact]
    public async Task A_row_that_does_not_exist_reads_as_no_columns()
    {
        (await RealRecordRead.ReadAsync("sprk_invoice", null, "statuscode")).Should().BeEmpty();
    }
}
