using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Api;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-ip-module-r1 task 035, uac-r2 review F1 and F3: an ordinary edit of a right, an inventor link or an ownership row goes
/// through the REAL child-records update (<see cref="ChildRecordEndpoints.UpdateAsync"/>: the route's checks, the mapper, the edit
/// hook, the re-file core and the caller's own PATCH over the scripted Dataverse) and is answered 204 with the server's marks in
/// the SAME PATCH (the list of local fields on a right; the inherited flag cleared on a party row). The marks are columns the
/// server owns (writer-only, fixed after create), so the re-file core must not run its column refusals on them: it did, and every
/// ordinary edit of these three tables was answered 400. The caller's own values for those columns are still refused.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly Guid IpEditRight = Guid.Parse("a0350000-0000-4000-8000-0000000000b1");
    private static readonly Guid IpEditLink = Guid.Parse("a0350000-0000-4000-8000-0000000000b2");
    private static readonly Guid IpEditOwnership = Guid.Parse("a0350000-0000-4000-8000-0000000000b3");

    private Task<IResult> IpEdit(string table, Guid id, Dictionary<string, object?> body) =>
        ChildRecordEndpoints.UpdateAsync(
            table, id, Payload(body), _user, _world.Resolver(), Restamper(), Children(), HttpContextOfCaller(),
            NullLogger<Program>.Instance, CancellationToken.None);

    /// <summary>The body of the one PATCH the caller's client received.</summary>
    private JsonElement TheOnePatch()
    {
        var (_, body) = _user.Patches.Should().ContainSingle("the edit and its marks are ONE write").Subject;
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string[] KeysOf(JsonElement body) => body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    // ── A right ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "035 F3: an ordinary edit of a right is 204, and the list of local fields is written in the same PATCH")]
    public async Task IpRightEdit_AnOrdinaryField_Is204_AndTheListRidesTheSamePatch()
    {
        var result = await IpEdit("sprk_ipright", IpEditRight, new() { ["sprk_name"] = "Renamed" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        var patch = TheOnePatch();
        patch.GetProperty("sprk_name").GetString().Should().Be("Renamed", "the caller's edit is written as sent");
        patch.GetProperty("sprk_localfields").GetString().Should().Be("sprk_name", "the edited field is now local");
        _user.Posts.Should().BeEmpty();
    }

    [Fact(DisplayName = "035 F3: an edit of a right whose list already names a field adds the edited one to it, in the same PATCH")]
    public async Task IpRightEdit_WithAListAlready_KeepsItAndAddsTheEditedField()
    {
        _user.RowValues[IpEditRight] = new() { ["sprk_localfields"] = "sprk_claimscount" };

        var result = await IpEdit("sprk_ipright", IpEditRight, new() { ["sprk_name"] = "Renamed" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        TheOnePatch().GetProperty("sprk_localfields").GetString().Should().Be("sprk_claimscount,sprk_name");
    }

    [Fact(DisplayName = "035 F3 (must not fire): an edit of a field already local writes the caller's columns and no list")]
    public async Task IpRightEdit_OfAFieldAlreadyLocal_AddsNoList()
    {
        _user.RowValues[IpEditRight] = new() { ["sprk_localfields"] = "sprk_name" };

        var result = await IpEdit("sprk_ipright", IpEditRight, new() { ["sprk_name"] = "Again" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        KeysOf(TheOnePatch()).Should().Equal("sprk_name");
    }

    // ── A party row ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "035 F3: an ordinary edit of an inventor link or ownership row is 204, and the inherited flag is cleared in the same PATCH")]
    [InlineData("sprk_ipinventorlink", "sprk_asfiledname", "A. Inventor")]
    [InlineData("sprk_ipinventorlink", "sprk_remunerationnotes", "Agreed in the 2019 letter")]
    [InlineData("sprk_ipownership", "sprk_recordedatofficedate", "2026-01-15")]
    public async Task IpPartyEdit_AnOrdinaryField_Is204_AndTheFlagIsClearedInTheSamePatch(string table, string column, string value)
    {
        var id = table == "sprk_ipinventorlink" ? IpEditLink : IpEditOwnership;
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };

        var result = await IpEdit(table, id, new() { [column] = value });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        var patch = TheOnePatch();
        patch.GetProperty(column).GetString().Should().Be(value);
        patch.GetProperty("sprk_inheritedfromfamily").GetBoolean().Should().BeFalse("the row is the right's own now");
        KeysOf(patch).Should().BeEquivalentTo(new[] { column, "sprk_inheritedfromfamily" });
        reads.Should().NotContain(r => r.Contains("sprk_localfields", StringComparison.Ordinal), "a party row has no list to read");
    }

    [Theory(DisplayName = "035 F3 (must not fire): an edit of a party row's own name, which no family copy sets, is 204 and clears nothing")]
    [InlineData("sprk_ipinventorlink")]
    [InlineData("sprk_ipownership")]
    public async Task IpPartyEdit_OfAColumnTheFamilyDoesNotSet_LeavesTheFlagAlone(string table)
    {
        var id = table == "sprk_ipinventorlink" ? IpEditLink : IpEditOwnership;

        var result = await IpEdit(table, id, new() { ["sprk_name"] = "Renamed" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        KeysOf(TheOnePatch()).Should().Equal("sprk_name");
    }

    // ── What a caller sends is still refused (the exemption is the server's marks, never a caller's value) ─────────────

    [Theory(DisplayName = "035 F1 (must fire): a caller who sends the list of local fields is refused, alone or beside an ordinary edit; nothing is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IpRightEdit_ACallerWhoSendsTheList_IsRefused_AndNothingIsWritten(bool withAnOrdinaryEdit)
    {
        var body = new Dictionary<string, object?> { ["sprk_localfields"] = "" };
        if (withAnOrdinaryEdit)
            body["sprk_name"] = "Renamed";

        var result = await IpEdit("sprk_ipright", IpEditRight, body);

        Status(result).Should().Be(StatusCodes.Status403Forbidden, Detail(result));
        ReasonCode(result).Should().Be(Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        _user.Patches.Should().BeEmpty();
    }

    [Theory(DisplayName = "035 review item 6 (must fire): an ACTUAL party rule column sent through the generic update is refused beside an ordinary edit; nothing is written")]
    [InlineData("sprk_ipinventorlink", "sprk_sortorder", 2)]
    [InlineData("sprk_ipinventorlink", "sprk_sharepercent", 50)]
    [InlineData("sprk_ipownership", "sprk_fromdate", "2026-01-01")]
    [InlineData("sprk_ipownership", "sprk_sharepercent", 50)]
    public async Task IpPartyEdit_AnActualRuleColumn_IsRefusedByTheGenericUpdate_AndNothingIsWritten(string table, string column, object value)
    {
        var id = table == "sprk_ipinventorlink" ? IpEditLink : IpEditOwnership;

        var result = await IpEdit(table, id, new() { [column] = value, ["sprk_remunerationnotes"] = "x" });

        Status(result).Should().Be(StatusCodes.Status403Forbidden, Detail(result));
        Detail(result).Should().Contain(column, "the refusal names the locked column");
        _user.Patches.Should().BeEmpty("the typed party change is the only writer of these columns");
    }

    [Theory(DisplayName = "035 F1 (must fire): a caller who sends the inherited flag, cleared or set, is refused, alone or beside an ordinary edit; nothing is written")]
    [InlineData("sprk_ipinventorlink", false, false)]
    [InlineData("sprk_ipinventorlink", true, true)]
    [InlineData("sprk_ipownership", true, false)]
    [InlineData("sprk_ipownership", false, true)]
    public async Task IpPartyEdit_ACallerWhoSendsTheInheritedFlag_IsRefused_AndNothingIsWritten(string table, bool flag, bool withAnOrdinaryEdit)
    {
        var id = table == "sprk_ipinventorlink" ? IpEditLink : IpEditOwnership;
        var body = new Dictionary<string, object?> { ["sprk_inheritedfromfamily"] = flag };
        if (withAnOrdinaryEdit)
            body["sprk_remunerationnotes"] = "x";

        var result = await IpEdit(table, id, body);

        Status(result).Should().Be(StatusCodes.Status403Forbidden, Detail(result));
        _user.Patches.Should().BeEmpty();
    }
}
