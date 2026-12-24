using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Api;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-ip-module-r1 task 035, uac-r2 review F1 and F3: an ordinary edit of a right, an inventor link or an ownership row goes
/// through the REAL child-records update (<see cref="ChildRecordEndpoints.UpdateAsync"/>: the route's checks, the mapper, the edit
/// hook, the re-file core and the caller's own PATCH over the scripted Dataverse) and is answered 204. On a right the application writes
/// the list of local fields BEFORE the caller's PATCH, which never holds it; on a party row the inherited flag is cleared in the caller's
/// PATCH. The marks are columns the server owns (writer-only, fixed after create), so the re-file core does not run its column refusals on
/// them; the caller's own values for those columns are refused.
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

    /// <summary>
    /// The body of the one PATCH the caller's client received. A party row's inherited flag travels in it; a right's list of local fields
    /// does not: the application writes that separately, before it.
    /// </summary>
    private JsonElement TheOnePatch()
    {
        var (_, body) = _user.Patches.Should().ContainSingle("the caller is sent one PATCH for the edit").Subject;
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string[] KeysOf(JsonElement body) => body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    // ── A right ────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The right's list, as the application reads and writes it.</summary>
    private string? _localFields;

    /// <summary>Every write of the right in order: the application's list, and (once a test asks) the caller's PATCH.</summary>
    private readonly List<string> _ipWrites = new();

    /// <summary>The application's reads and conditional writes of a right's list (IpLocalFieldMarks).</summary>
    private void ScriptTheListOfLocalFields()
    {
        _appOnly
            .Setup(a => a.RetrieveRecordFieldsAsync("sprk_ipright", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid _, string[] asked, CancellationToken _) =>
                asked.ToDictionary(c => c, c => c switch { "sprk_localfields" => _localFields, "versionnumber" => (object?)41L, _ => null }));
        _appOnly
            .Setup(a => a.UpdateRecordFieldsIfUnchangedAsync(
                "sprk_ipright", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), 41L, It.IsAny<CancellationToken>()))
            .Callback((string _, Guid _, Dictionary<string, object?> fields, long _, CancellationToken _) =>
            {
                fields.Keys.Should().Equal("sprk_localfields");
                _localFields = (string?)fields["sprk_localfields"];
                _ipWrites.Add($"list={_localFields}");
            })
            .Returns(Task.CompletedTask);
    }

    private void RecordTheCallersPatch()
    {
        var land = _user.OnPatch;
        _user.OnPatch = (path, body) =>
        {
            _ipWrites.Add("patch");
            land?.Invoke(path, body);
        };
    }

    [Fact(DisplayName = "035 F3: an ordinary edit of a right is 204; the application writes the list before the caller's PATCH, which never holds it")]
    public async Task IpRightEdit_AnOrdinaryField_Is204_AndTheApplicationWritesTheListFirst()
    {
        RecordTheCallersPatch();

        var result = await IpEdit("sprk_ipright", IpEditRight, new() { ["sprk_name"] = "Renamed" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        TheOnePatch().GetProperty("sprk_name").GetString().Should().Be("Renamed", "the caller's edit is written as sent");
        KeysOf(TheOnePatch()).Should().Equal("sprk_name");
        _ipWrites.Should().Equal("list=sprk_name", "patch");
        _user.Posts.Should().BeEmpty();
    }

    [Fact(DisplayName = "035 F3: an edit of a right that is a re-file is 204 too, with the same order and no list in the caller's PATCH")]
    public async Task IpRightEdit_ThatIsAReFile_Is204_WithTheSameOrder()
    {
        RecordTheCallersPatch();
        _world.WithRecord("sprk_ipright", IpEditRight, Directory.ChildBu, isSecure: false);

        var result = await IpEdit("sprk_ipright", IpEditRight, new() { ["sprk_remarks"] = null, ["sprk_name"] = "Renamed" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        KeysOf(TheOnePatch()).Should().Equal("sprk_name", "sprk_remarks");
        _ipWrites.Should().Equal("list=sprk_name,sprk_remarks", "patch");
    }

    [Fact(DisplayName = "035 F3: an edit of a right whose list already names a field adds the edited one to it")]
    public async Task IpRightEdit_WithAListAlready_KeepsItAndAddsTheEditedField()
    {
        _localFields = "sprk_claimscount";

        var result = await IpEdit("sprk_ipright", IpEditRight, new() { ["sprk_name"] = "Renamed" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _localFields.Should().Be("sprk_claimscount,sprk_name");
    }

    [Fact(DisplayName = "035 F3 (must not fire): an edit of a field already local writes the caller's columns and no list")]
    public async Task IpRightEdit_OfAFieldAlreadyLocal_AddsNoList()
    {
        _localFields = "sprk_name";

        var result = await IpEdit("sprk_ipright", IpEditRight, new() { ["sprk_name"] = "Again" });

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        KeysOf(TheOnePatch()).Should().Equal("sprk_name");
        _ipWrites.Should().BeEmpty();
    }

    [Theory(DisplayName = "035 (must fire): a person who may not write the right, or whose check has no answer, changes nothing; the answer keeps the route's shape")]
    [InlineData("no write", 403, ChildRecordEndpoints.DeniedCode)]
    [InlineData("disabled", 403, ChildRecordEndpoints.DeniedCode)]
    [InlineData("no answer", 503, Sprk.Bff.Api.Services.Ip.IpErrorCodes.CheckFailed)]
    public async Task IpRightEdit_ByAPersonWhoMayNot_OrWithoutAnAnswer_WritesNothing(string what, int status, string code)
    {
        switch (what)
        {
            case "no write":
                _user.NoWrite.Add(IpEditRight);
                break;
            case "disabled":
                _callerState = () => Task.FromResult(new Dictionary<string, object?> { ["isdisabled"] = true, ["accessmode"] = 0L });
                break;
            case "no answer":
                _callerState = () => Task.FromException<Dictionary<string, object?>>(new HttpRequestException("x"));
                break;
        }

        var result = await IpEdit("sprk_ipright", IpEditRight, new() { ["sprk_name"] = "Renamed" });

        (Status(result), ReasonCode(result)).Should().Be((status, code), Detail(result));
        _ipWrites.Should().BeEmpty();
        _user.Patches.Should().BeEmpty();
    }

    [Fact(DisplayName = "035: a name that is no column of the right never enters the list")]
    public async Task IpRightEdit_ANameThatIsNoColumn_NeverEntersTheList()
    {
        _user.NotColumns.Add("sprk_nosuchcolumn");
        _user.PatchStatus = 400;

        var result = await IpEdit("sprk_ipright", IpEditRight, new() { ["sprk_nosuchcolumn"] = "x" });

        Status(result).Should().BeGreaterThanOrEqualTo(400);
        _ipWrites.Should().BeEmpty();
    }

    [Fact(DisplayName = "035: a refused PATCH of a right is the caller's own answer, and the field stays marked local")]
    public async Task IpRightEdit_ARefusedPatch_LeavesTheMark()
    {
        _user.PatchStatus = 403;

        var result = await IpEdit("sprk_ipright", IpEditRight, new() { ["sprk_name"] = "Renamed" });

        Status(result).Should().Be(403, Detail(result));
        _localFields.Should().Be("sprk_name");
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
