using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-ip-module-r1 DEF-58 (#4661): the chat tool's update of an inventor link or ownership row
/// (<see cref="Sprk.Bff.Api.Services.Records.RecordUpdateService"/>) marks the row local as the browser's update does
/// (<c>SecureChildOwnershipAiToolTests.IpEditMarks</c>): the inherited flag is cleared in the caller's own PATCH when an edited column
/// follows the family, and in no other case. A caller who names the flag is refused. That a local row is only ever confirmed by a later
/// push, never overwritten, is <c>IpFieldOwnershipTests.PlanParties_ALocalRowThatDiffers_IsAConfirmWithBothValues_NeverAnUpdate</c>.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static Guid PartyRowOf(string table) => table == "sprk_ipinventorlink" ? IpEditLink : IpEditOwnership;

    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_asfiledname", "A. Inventor")]
    [InlineData("sprk_ipinventorlink", "sprk_remunerationnotes", "Agreed in the 2019 letter")]
    [InlineData("sprk_ipownership", "sprk_recordedatofficedate", "2026-01-15")]
    public async Task ChatUpdate_OfAPartyRowsValue_ClearsTheInheritedFlag_InTheSamePatch(string table, string column, string value)
    {
        var result = await ChatUpdateOf(table, PartyRowOf(table), (column, Text(value)));

        result.Success.Should().BeTrue(result.ErrorMessage);
        var patch = TheOnePatch();
        patch.GetProperty(column).GetString().Should().Be(value);
        patch.GetProperty("sprk_inheritedfromfamily").GetBoolean().Should().BeFalse("the row is the right's own now");
        KeysOf(patch).Should().BeEquivalentTo(new[] { column, "sprk_inheritedfromfamily" });
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_asfiledname")]
    [InlineData("sprk_ipownership", "sprk_recordedatofficedate")]
    public async Task ChatUpdate_ThatEmptiesAPartyRowsValue_ClearsTheInheritedFlagToo(string table, string column)
    {
        var result = await ChatUpdateOf(table, PartyRowOf(table), (column, JsonSerializer.SerializeToElement<string?>(null)));

        result.Success.Should().BeTrue(result.ErrorMessage);
        var patch = TheOnePatch();
        patch.GetProperty(column).ValueKind.Should().Be(JsonValueKind.Null);
        patch.GetProperty("sprk_inheritedfromfamily").GetBoolean().Should().BeFalse("an emptied value is an edit as well");
    }

    [Theory]
    [InlineData("sprk_ipinventorlink")]
    [InlineData("sprk_ipownership")]
    [InlineData("sprk_ipright")]
    public async Task ChatUpdate_OfAColumnTheFamilyDoesNotSet_LeavesTheInheritedFlagAlone(string table)
    {
        var result = await ChatUpdateOf(table, table == "sprk_ipright" ? IpEditRight : PartyRowOf(table), ("sprk_name", Text("Renamed")));

        result.Success.Should().BeTrue(result.ErrorMessage);
        KeysOf(TheOnePatch()).Should().Equal("sprk_name");
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", false, false)]
    [InlineData("sprk_ipinventorlink", true, true)]
    [InlineData("sprk_ipownership", true, false)]
    [InlineData("sprk_ipownership", false, true)]
    public async Task ChatUpdate_ThatNamesTheInheritedFlag_IsRefused_AndNothingIsWritten(string table, bool flag, bool withAnOrdinaryEdit)
    {
        (string, JsonElement) named = ("sprk_inheritedfromfamily", JsonSerializer.SerializeToElement(flag));

        var result = withAnOrdinaryEdit
            ? await ChatUpdateOf(table, PartyRowOf(table), named, ("sprk_remunerationnotes", Text("x")))
            : await ChatUpdateOf(table, PartyRowOf(table), named);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(RecordTableRules.FixedAfterCreateReasonCode, result.ErrorMessage);
        _user.Patches.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_ipinventorlink")]
    [InlineData("sprk_ipownership")]
    public async Task ChatUpdate_OfAPartyRow_WithNothingInIt_IsRefused_AndNothingIsWritten(string table)
    {
        var result = await ChatUpdateOf(table, PartyRowOf(table));

        result.Success.Should().BeFalse("a mark is never written on its own");
        _user.Patches.Should().BeEmpty();
    }
}
