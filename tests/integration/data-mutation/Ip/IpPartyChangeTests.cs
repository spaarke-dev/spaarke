using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 035 (DEF-6, FR-13; owner's E1 pattern 2026-12-08): the typed party change
/// (<see cref="IpPartyChange.ApplyAsync"/>, the handler of <c>PATCH /api/ip/{table}/{id}/party</c>), the lock that sends every generic
/// update of the party rules' columns to it, and the sibling reader that lets a single create refuse a duplicate inventor order. The
/// caller's client is the module boundary: a scripted <see cref="IDataverseUserClient"/> that holds the rows as state, so "nothing was
/// written" is read from the Dataverse the test holds.
/// </summary>
public class IpPartyChangeTests
{
    private static readonly Guid Right = Guid.Parse("a0350000-0000-4000-8000-0000000000c1");
    private static readonly Guid OtherRight = Guid.Parse("a0350000-0000-4000-8000-0000000000c2");
    private static readonly Guid Family = Guid.Parse("a0350000-0000-4000-8000-0000000000c3");
    private static readonly Guid InventorA = Guid.Parse("a0350000-0000-4000-8000-0000000000d1");
    private static readonly Guid InventorB = Guid.Parse("a0350000-0000-4000-8000-0000000000d2");
    private static readonly Guid LinkA = Guid.Parse("a0350000-0000-4000-8000-0000000000e1");
    private static readonly Guid LinkB = Guid.Parse("a0350000-0000-4000-8000-0000000000e2");
    private static readonly Guid LinkOnOtherRight = Guid.Parse("a0350000-0000-4000-8000-0000000000e3");
    private static readonly Guid Owner = Guid.Parse("a0350000-0000-4000-8000-0000000000f1");
    private static readonly Guid OwnerRow = Guid.Parse("a0350000-0000-4000-8000-0000000000f2");
    private static readonly Guid Contact = Guid.Parse("a0350000-0000-4000-8000-0000000000f3");

    private readonly ScriptedCaller _caller = new();

    public IpPartyChangeTests()
    {
        _caller.Links[LinkA] = Link(InventorA, Right, order: 1, inherited: true);
        _caller.Links[LinkB] = Link(InventorB, Right, order: 2, inherited: true);
        _caller.Links[LinkOnOtherRight] = Link(InventorA, OtherRight, order: 1, inherited: false);
        _caller.Owners[OwnerRow] = new Dictionary<string, object?>
        {
            ["versionnumber"] = 7,
            ["_sprk_rightid_value"] = Right.ToString("D"),
            ["_sprk_organizationid_value"] = Owner.ToString("D"),
            ["sprk_sharepercent"] = 100m,
            ["sprk_fromdate"] = "2026-03-01",
        };
    }

    private static Dictionary<string, object?> Link(Guid inventor, Guid right, int order, bool inherited) => new()
    {
        ["versionnumber"] = 5,
        ["_sprk_inventorid_value"] = inventor.ToString("D"),
        ["_sprk_rightid_value"] = right.ToString("D"),
        ["sprk_sortorder"] = order,
        ["sprk_inheritedfromfamily"] = inherited,
    };

    private Task<IResult> Change(string table, Guid id, string json) =>
        IpPartyChange.ApplyAsync(table, id, JsonDocument.Parse(json).RootElement, _caller, NullLogger.Instance, "trace-035", CancellationToken.None);

    private static void IsProblem(IResult result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
    }

    // =====================================================================================
    // The typed change: inventor order (the set rule on the row as it will be)
    // =====================================================================================

    [Fact]
    public async Task Order_ChangedToOneAnotherInventorOfTheRightHolds_Is400InventorOrderDuplicate_AndNothingIsWritten()
    {
        IsProblem(await Change("sprk_ipinventorlink", LinkB, """{"sprk_sortorder":1}"""),
            StatusCodes.Status400BadRequest, IpErrorCodes.InventorOrderDuplicate);

        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task Order_ChangedToAFreeOne_IsWrittenOnce_AsTheCaller_WithTheVersionRead_AndTheRowStopsFollowingTheFamily()
    {
        (await Change("sprk_ipinventorlink", LinkB, """{"sprk_sortorder":3}""")).Should().BeOfType<NoContent>();

        var patch = _caller.Patches.Should().ContainSingle().Subject;
        patch.Path.Should().Be($"sprk_ipinventorlinks({LinkB:D})");
        patch.Version.Should().Be(5, "the write is conditional on the version the check read");
        patch.Body.GetProperty("sprk_sortorder").GetInt32().Should().Be(3);
        patch.Body.GetProperty("sprk_inheritedfromfamily").GetBoolean().Should().BeFalse("a local edit clears the flag");
        _caller.Reads.Should().Contain(r => r.StartsWith($"sprk_ipinventorlinks({LinkB:D})?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Order_TheRowsOwnStoredOrder_IsNotACollisionWithItself()
    {
        // Share changes while the order is re-sent as it is: the stored form of the row is replaced, never counted twice.
        (await Change("sprk_ipinventorlink", LinkA, """{"sprk_sortorder":1,"sprk_sharepercent":40}""")).Should().BeOfType<NoContent>();

        _caller.Patches.Should().ContainSingle().Which.Body.GetProperty("sprk_sharepercent").GetDecimal().Should().Be(40m);
    }

    [Fact]
    public async Task Order_AnotherRightsLinkWithTheSameOrder_IsNotASibling()
    {
        (await Change("sprk_ipinventorlink", LinkB, """{"sprk_sortorder":9}""")).Should().BeOfType<NoContent>();

        _caller.Reads.Should().Contain(r => r.StartsWith("sprk_ipinventorlinks?", StringComparison.Ordinal)
                                            && r.Contains($"_sprk_rightid_value eq {Right:D}"));
    }

    [Fact]
    public async Task Order_WhenTheSiblingsCannotBeRead_FailsClosed_NeverAsNoSiblings()
    {
        _caller.FaultList = true;

        IsProblem(await Change("sprk_ipinventorlink", LinkB, """{"sprk_sortorder":1}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task Order_WhenTheSiblingListIsPaged_FailsClosed()
    {
        _caller.PagedList = true;

        IsProblem(await Change("sprk_ipinventorlink", LinkB, """{"sprk_sortorder":4}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty();
    }

    // =====================================================================================
    // The typed change: the row rules (share, period, owner)
    // =====================================================================================

    [Fact]
    public async Task Share_OutOfRange_Is400ShareOutOfRange_AndNothingIsWritten()
    {
        IsProblem(await Change("sprk_ipinventorlink", LinkA, """{"sprk_sharepercent":150}"""), StatusCodes.Status400BadRequest, IpErrorCodes.ShareOutOfRange);
        IsProblem(await Change("sprk_ipownership", OwnerRow, """{"sprk_sharepercent":-1}"""), StatusCodes.Status400BadRequest, IpErrorCodes.ShareOutOfRange);

        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ToDate_BeforeTheStoredFromDate_IsRefused_BecauseTheRowIsCheckedAsItWillBe()
    {
        IsProblem(await Change("sprk_ipownership", OwnerRow, """{"sprk_todate":"2026-02-01"}"""), StatusCodes.Status400BadRequest, IpErrorCodes.DateRangeInvalid);

        (await Change("sprk_ipownership", OwnerRow, """{"sprk_todate":"2026-09-30"}""")).Should().BeOfType<NoContent>();
        _caller.Patches.Should().ContainSingle().Which.Body.GetProperty("sprk_todate").GetString().Should().Be("2026-09-30");
    }

    [Fact]
    public async Task Owner_NamingAContactWhileTheOrganisationStays_IsRefused_ButASwapIsAdmitted()
    {
        IsProblem(await Change("sprk_ipownership", OwnerRow, $$"""{"sprk_contactid":"{{Contact:D}}"}"""),
            StatusCodes.Status400BadRequest, IpErrorCodes.PartyRowTargetInvalid);
        _caller.Patches.Should().BeEmpty();

        (await Change("sprk_ipownership", OwnerRow, $$"""{"sprk_contactid":"{{Contact:D}}","sprk_organizationid":null}""")).Should().BeOfType<NoContent>();
        var body = _caller.Patches.Should().ContainSingle().Subject.Body;
        body.GetProperty("sprk_ContactId@odata.bind").GetString().Should().Be($"/contacts({Contact:D})");
        body.GetProperty("sprk_OrganizationId@odata.bind").ValueKind.Should().Be(JsonValueKind.Null);
    }

    // =====================================================================================
    // The typed change: shape, access, concurrency
    // =====================================================================================

    [Theory]
    [InlineData("sprk_ipinventorlink", """{"sprk_rightid":"a0350000-0000-4000-8000-0000000000c2"}""")]
    [InlineData("sprk_ipinventorlink", """{"sprk_familyid":null}""")]
    [InlineData("sprk_ipinventorlink", """{"sprk_asfiledname":"x"}""")]
    [InlineData("sprk_ipinventorlink", """{"sprk_inheritedfromfamily":true}""")]
    [InlineData("sprk_ipownership", """{"sprk_rightid":null}""")]
    [InlineData("sprk_ipinventorlink", """{"sprk_sortorder":"one"}""")]
    [InlineData("sprk_ipinventorlink", """{}""")]
    [InlineData("sprk_iprightlink", """{"sprk_sortorder":1}""")]
    public async Task AColumnThisOperationDoesNotChange_OrAValueOfTheWrongKind_Is400KeyChangeInvalid_BeforeAnyRead(string table, string json)
    {
        IsProblem(await Change(table, LinkA, json), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);

        _caller.Reads.Should().BeEmpty();
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ARowThatDoesNotExist_OrOneTheCallerCannotRead_IsTheSame404()
    {
        IsProblem(await Change("sprk_ipinventorlink", Guid.NewGuid(), """{"sprk_sortorder":4}"""), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);

        _caller.Denied.Add($"sprk_ipinventorlinks({LinkA:D})");
        IsProblem(await Change("sprk_ipinventorlink", LinkA, """{"sprk_sortorder":4}"""), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task AStaleVersion_Is409ChangeConflict_AndTheRowIsUnchanged()
    {
        _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;

        IsProblem(await Change("sprk_ipinventorlink", LinkB, """{"sprk_sortorder":3}"""), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
        _caller.Links[LinkB]["sprk_sortorder"].Should().Be(2);
    }

    [Fact]
    public async Task AChangeThatLeavesEveryValueAsItIs_WritesNothing_AndKeepsTheRowInherited()
    {
        (await Change("sprk_ipinventorlink", LinkA, """{"sprk_sortorder":1}""")).Should().BeOfType<NoContent>();

        _caller.Patches.Should().BeEmpty("a no-op is not an edit, so the row keeps following the family");
    }

    // =====================================================================================
    // The lock: every generic update of these columns is refused (the typed change is the only writer)
    // =====================================================================================

    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_sortorder")]
    [InlineData("sprk_ipinventorlink", "sprk_sharepercent")]
    [InlineData("sprk_ipinventorlink", "sprk_familyid")]
    [InlineData("sprk_ipinventorlink", "sprk_rightid")]
    [InlineData("sprk_ipinventorlink", "sprk_inheritedfromfamily")]
    [InlineData("sprk_ipownership", "sprk_organizationid")]
    [InlineData("sprk_ipownership", "sprk_contactid")]
    [InlineData("sprk_ipownership", "sprk_sharepercent")]
    [InlineData("sprk_ipownership", "sprk_fromdate")]
    [InlineData("sprk_ipownership", "sprk_todate")]
    [InlineData("sprk_ipownership", "sprk_familyid")]
    [InlineData("sprk_ipownership", "sprk_rightid")]
    [InlineData("sprk_ipownership", "sprk_inheritedfromfamily")]
    public void TheGenericUpdate_RefusesEveryColumnThePartyRulesDecideOn(string table, string column)
    {
        RecordTableRules.RefuseFixedAfterCreateColumns(table, [column]).Should().NotBeNull();
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_asfiledname")]
    [InlineData("sprk_ipinventorlink", "sprk_remunerationnotes")]
    [InlineData("sprk_ipownership", "sprk_recordedatofficedate")]
    [InlineData("sprk_ipownership", "sprk_ownershiprole")]
    public void TheGenericUpdate_StillTakesTheColumnsNoPartyRuleDecidesOn(string table, string column)
    {
        RecordTableRules.RefuseFixedAfterCreateColumns(table, [column]).Should().BeNull();
    }

    [Fact]
    public void EveryRuleColumnOfTheTwoTables_IsEitherChangedByTheTypedOperation_OrAMoveOfTheTarget()
    {
        // The lock and the operation must agree: a locked rule column that nothing could change would be stuck forever.
        IpPartyChange.ChangeableColumns("sprk_ipinventorlink")
            .Concat([IpPartyRules.FamilyColumn, IpPartyRules.RightColumn])
            .Should().Contain(IpPartyRules.InventorLinkRuleColumns);
        IpPartyChange.ChangeableColumns("sprk_ipownership")
            .Concat([IpPartyRules.FamilyColumn, IpPartyRules.RightColumn])
            .Should().Contain(IpPartyRules.OwnershipRuleColumns);
    }

    // =====================================================================================
    // The create path: a single create sees the siblings
    // =====================================================================================

    private Task<PreWriteResult> CreateLink(string json) =>
        IpPartyRules.Rule.Check(new PreWriteRow(_caller, "sprk_ipinventorlink", MappedItem(json)), CancellationToken.None);

    private static DataverseWriteItemMapper.MappedItem MappedItem(string json) => new(json, [])
    {
        Lookups =
        [
            new DataverseWriteItemMapper.MappedLookup("sprk_rightid", "sprk_ipright", "sprk_iprights", Right),
            new DataverseWriteItemMapper.MappedLookup("sprk_inventorid", "sprk_ipinventor", "sprk_ipinventors", Guid.NewGuid()),
        ],
    };

    [Fact]
    public async Task Create_ALinkWhoseOrderAnotherInventorOfTheRightHolds_IsRefusedInventorOrderDuplicate_OnASingleCreate()
    {
        var result = await CreateLink("""{"sprk_sortorder":2}""");

        result.Refusal.Should().NotBeNull();
        result.Refusal!.Code.Should().Be(IpErrorCodes.InventorOrderDuplicate);
    }

    [Fact]
    public async Task Create_ALinkWithAFreeOrder_OrNone_IsAdmitted()
    {
        (await CreateLink("""{"sprk_sortorder":7}""")).Refusal.Should().BeNull();
        (await CreateLink("""{"sprk_name":"no order"}""")).Refusal.Should().BeNull();
    }

    [Fact]
    public async Task Create_WhenTheRightsLinksCannotBeRead_IsUndecided_NotAdmitted()
    {
        _caller.FaultList = true;

        var result = await CreateLink("""{"sprk_sortorder":7}""");

        result.Refusal.Should().NotBeNull();
        result.Refusal!.IsUndecided.Should().BeTrue();
    }

    [Fact]
    public async Task TheCore_WithNoSiblingReader_StaysPure_AndLeavesTheSetRuleToItsCaller()
    {
        var row = new IpRuleRow("sprk_ipinventorlink", new Dictionary<string, object?> { ["sprk_rightid"] = Right, ["sprk_sortorder"] = 1L });

        (await IpPartyRules.CheckAsync(row, read: null, CancellationToken.None)).Refusal.Should().BeNull();
    }

    /// <summary>The caller's Dataverse: the party rows as state, every read and every patch recorded.</summary>
    private sealed class ScriptedCaller : IDataverseUserClient
    {
        public Dictionary<Guid, Dictionary<string, object?>> Links { get; } = new();
        public Dictionary<Guid, Dictionary<string, object?>> Owners { get; } = new();
        public HashSet<string> Denied { get; } = new();
        public bool FaultList { get; set; }
        public bool PagedList { get; set; }
        public int PatchStatus { get; set; } = StatusCodes.Status204NoContent;
        public List<string> Reads { get; } = new();
        public List<(string Path, long Version, JsonElement Body)> Patches { get; } = new();

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Reads.Add(relativePath);
            var path = relativePath.Split('?')[0];
            if (Denied.Contains(path))
                return Task.FromResult(DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "No read."));

            if (path == "sprk_ipinventorlinks")
            {
                if (FaultList)
                    return Task.FromResult(DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.BadRequest, "Scripted fault."));
                var rows = Links
                    .Where(l => relativePath.Contains($"_sprk_rightid_value eq {l.Value["_sprk_rightid_value"]}", StringComparison.Ordinal))
                    .Select(l => new Dictionary<string, object?>(l.Value) { ["sprk_ipinventorlinkid"] = l.Key.ToString("D") })
                    .ToArray();
                var body = PagedList
                    ? JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["value"] = rows, ["@odata.nextLink"] = "next" })
                    : JsonSerializer.SerializeToElement(new { value = rows });
                return Task.FromResult(DataverseUserResponse.Ok(200, body));
            }

            if (TryRow(path, "sprk_ipinventorlinks(", Links, out var link) || TryRow(path, "sprk_ipownerships(", Owners, out link))
                return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(link)));

            return Task.FromResult(DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "Does not exist."));
        }

        private static bool TryRow(string path, string prefix, Dictionary<Guid, Dictionary<string, object?>> rows, out Dictionary<string, object?>? row)
        {
            row = null;
            return path.StartsWith(prefix, StringComparison.Ordinal)
                   && Guid.TryParse(path[prefix.Length..^1], out var id)
                   && rows.TryGetValue(id, out row);
        }

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken)
        {
            if (PatchStatus >= 400)
                return Task.FromResult(DataverseUserResponse.Fail(PatchStatus, DataverseUserClientErrorCodes.BadRequest, "Scripted refusal."));
            Patches.Add((relativePath, expectedVersion, JsonDocument.Parse(jsonBody).RootElement.Clone()));
            return Task.FromResult(DataverseUserResponse.Ok(204, null));
        }

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("a party change always writes conditionally on the version it read");

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException("a party change never deletes");

        public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("a party change never creates");

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new NotSupportedException("a party change never creates");
    }
}
