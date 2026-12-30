using System.Collections.Concurrent;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Dataverse;

/// <summary>
/// Create-latency design 2026-12-07, item 3 (uac-r2 condition, §5): <see cref="CallerWriteAuthorization.CheckCallerMayAppendToAsync"/>
/// uses the target table's ownership type first only when the request's metadata memo already holds it (review F3: no caller makes a
/// call it did not make before). Then an organization- or business-owned target goes straight to the privilege path and does not ask
/// <c>RetrievePrincipalAccess</c> (which Dataverse refuses for those tables). Any other client, a table not yet read, a user- or
/// team-owned target, and a read that failed keep today's order and today's calls. The answer matrix is unchanged.
/// </summary>
public sealed class CallerWriteAuthorizationOwnershipFirstTests
{
    private static readonly Guid Me = Guid.Parse("c0430000-0000-4000-8000-0000000000a1");
    private static readonly Guid Record = Guid.Parse("c0430000-0000-4000-8000-0000000000b1");
    private static readonly Guid BusinessUnit = Guid.Parse("c0430000-0000-4000-8000-0000000000d1");

    /// <summary>The caller's Dataverse, answered by path, every GET recorded.</summary>
    private sealed class Wire : IDataverseUserClient
    {
        public ConcurrentQueue<string> Gets { get; } = new();

        public string? Ownership { get; set; } = "UserOwned";

        public bool MetadataFails { get; set; }

        public bool MetadataThrows { get; set; }

        public string RecordRights { get; set; } = "ReadAccess";

        public bool HoldsAppendToPrivilege { get; set; } = true;

        public bool RowExists { get; set; } = true;

        public int PrincipalAccessAsks => Gets.Count(g => g.Contains("RetrievePrincipalAccess", StringComparison.Ordinal));

        public int MetadataReads => Gets.Count(g => g.StartsWith("EntityDefinitions(", StringComparison.Ordinal));

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Gets.Enqueue(relativePath);
            if (relativePath.StartsWith("EntityDefinitions(", StringComparison.Ordinal))
            {
                if (MetadataThrows)
                    throw new HttpRequestException("transport fault");
                return Task.FromResult(MetadataFails
                    ? DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "unavailable")
                    : Ok(new
                    {
                        LogicalName = "sprk_mattertype_ref",
                        OwnershipType = Ownership,
                        PrimaryIdAttribute = "sprk_mattertype_refid",
                        Privileges = new[] { new { PrivilegeType = "AppendTo", Name = "prvAppendTosprk_mattertype_ref" } },
                    }));
            }

            if (relativePath.Contains("RetrievePrincipalAccess", StringComparison.Ordinal))
            {
                return Task.FromResult(Ownership is "OrganizationOwned" or "BusinessOwned"
                    ? DataverseUserResponse.Fail(400, DataverseUserClientErrorCodes.BadRequest, "not supported for this table")
                    : Ok(new { AccessRights = RecordRights }));
            }

            if (relativePath.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal))
            {
                return Task.FromResult(Ok(new
                {
                    RolePrivileges = HoldsAppendToPrivilege
                        ? new object[] { new { Depth = "Global", PrivilegeName = "prvAppendTosprk_mattertype_ref", BusinessUnitId = BusinessUnit } }
                        : Array.Empty<object>(),
                }));
            }

            return Task.FromResult(RowExists
                ? Ok(new { sprk_mattertype_refid = Record, _businessunitid_value = BusinessUnit })
                : DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "missing"));
        }

        private static DataverseUserResponse Ok(object body) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body));

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no write");

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no write");

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no write");

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no write");

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no write");
    }

    private readonly Wire _wire = new();

    private static DataverseWriteItemMapper.MappedLookup Lookup(string table = "sprk_mattertype_ref", string entitySet = "sprk_mattertype_refs") =>
        new("sprk_mattertype", table, entitySet, Record);

    /// <summary>A check through a client that is NOT the request's metadata memo (the PATCH refile and update paths, project
    /// filing, the chat create tool): exactly today's calls.</summary>
    private Task<OwnedChildWrite.Outcome> AskAsync(DataverseWriteItemMapper.MappedLookup? lookup = null) =>
        CallerWriteAuthorization.CheckCallerMayAppendToAsync(_wire, Me, [lookup ?? Lookup()], default);

    /// <summary>A check through the create's metadata memo over the wire (one memo: a request's checks share it).</summary>
    private Task<OwnedChildWrite.Outcome> AskThroughAsync(IDataverseUserClient memo, DataverseWriteItemMapper.MappedLookup? lookup = null) =>
        CallerWriteAuthorization.CheckCallerMayAppendToAsync(memo, Me, [lookup ?? Lookup()], default);

    private IDataverseUserClient Memo() => CallerMetadataReadMemo.For(_wire, requestReads: null);

    private static bool IsPrincipalAccess(string path) => path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal);

    // ── A client that is not the memo: today's calls, in today's order ───────────────────────────────────────────

    [Fact]
    public async Task UnwrappedClient_UserOwnedTarget_MakesExactlyTodaysCalls_NoMetadataRead()
    {
        _wire.Ownership = "UserOwned";
        _wire.RecordRights = "ReadAccess,AppendToAccess";

        var outcome = await AskAsync(Lookup("sprk_matter", "sprk_matters"));

        outcome.Denied.Should().BeNull();
        _wire.Gets.Should().ContainSingle().Which.Should().Contain("RetrievePrincipalAccess",
            "record rights answer it: no metadata read is made only to decide the order");
    }

    [Fact]
    public async Task UnwrappedClient_OrganizationOwnedTarget_KeepsTodaysOrder()
    {
        _wire.Ownership = "OrganizationOwned";

        var outcome = await AskAsync();

        outcome.Denied.Should().BeNull("the privilege path answers, as before");
        IsPrincipalAccess(_wire.Gets.First()).Should().BeTrue("a client that is not the memo asks record rights first, as today");
        _wire.MetadataReads.Should().Be(1, "the privilege path's own read, once");
    }

    // ── Through the create's metadata memo: ownership first once the table's metadata is already held ─────────────

    [Fact]
    public async Task Memo_OrganizationOwnedTarget_AsksRetrievePrincipalAccessOnlyUntilItsMetadataIsHeld()
    {
        _wire.Ownership = "OrganizationOwned";
        var memo = Memo();

        var first = await AskThroughAsync(memo);
        var asksAfterFirst = _wire.PrincipalAccessAsks;
        var second = await AskThroughAsync(memo);
        var third = await AskThroughAsync(memo);

        first.Denied.Should().BeNull();
        second.Denied.Should().BeNull();
        third.Denied.Should().BeNull();
        asksAfterFirst.Should().Be(1, "the first check has nothing remembered: today's order");
        _wire.PrincipalAccessAsks.Should().Be(1, "later checks read the remembered ownership type and skip RetrievePrincipalAccess");
        _wire.MetadataReads.Should().Be(1, "the metadata is read once and remembered");
    }

    [Fact]
    public async Task Memo_BusinessOwnedTarget_SkipsRetrievePrincipalAccessOnceItsMetadataIsHeld()
    {
        _wire.Ownership = "BusinessOwned";
        var memo = Memo();

        await AskThroughAsync(memo, Lookup("team", "teams"));
        var outcome = await AskThroughAsync(memo, Lookup("team", "teams"));

        outcome.Denied.Should().BeNull();
        _wire.PrincipalAccessAsks.Should().Be(1);
    }

    [Fact]
    public async Task Memo_UserOwnedTarget_MakesExactlyTodaysCalls_NoMetadataRead()
    {
        _wire.Ownership = "UserOwned";
        _wire.RecordRights = "ReadAccess,AppendToAccess";
        var memo = Memo();

        await AskThroughAsync(memo, Lookup("sprk_matter", "sprk_matters"));
        await AskThroughAsync(memo, Lookup("sprk_matter", "sprk_matters"));

        _wire.Gets.Should().HaveCount(2).And.OnlyContain(g => IsPrincipalAccess(g),
            "nothing is read only to decide the order, so a memo miss never adds a sequential call");
    }

    [Fact]
    public async Task Memo_AFailedMetadataReadIsNotHeld_SoTodaysOrderStays_AndItFailsClosed()
    {
        _wire.Ownership = "OrganizationOwned";
        _wire.MetadataFails = true;
        var memo = Memo();

        var first = await AskThroughAsync(memo);
        var second = await AskThroughAsync(memo);

        first.Denied.Should().NotBeNull("the privilege path cannot read the table: fail closed");
        second.Denied.Should().NotBeNull();
        _wire.PrincipalAccessAsks.Should().Be(2, "a failed read is never remembered, so each check keeps today's order");
    }

    [Fact]
    public async Task Memo_AFaultedMetadataRead_StillRefuses_AndIsNotHeld()
    {
        _wire.Ownership = "OrganizationOwned";
        _wire.MetadataThrows = true;
        var memo = Memo();

        await FluentActions.Awaiting(() => AskThroughAsync(memo)).Should().ThrowAsync<HttpRequestException>(
            "today's privilege path reads the metadata and its fault propagates (fail closed)");
        await FluentActions.Awaiting(() => AskThroughAsync(memo)).Should().ThrowAsync<HttpRequestException>();

        _wire.PrincipalAccessAsks.Should().Be(2);
    }

    /// <summary>The answer matrix, unchanged: ownership × what the caller holds → allowed or the uniform refusal, through a plain
    /// client, a memo's first check, and a memo's check once the table's metadata is held.</summary>
    [Theory]
    [InlineData("UserOwned", "ReadAccess,AppendToAccess", true, true, true)]
    [InlineData("UserOwned", "ReadAccess", true, true, false)]
    [InlineData("TeamOwned", "ReadAccess,AppendToAccess", false, true, true)]
    [InlineData("TeamOwned", "ReadAccess", true, true, false)]
    [InlineData("OrganizationOwned", "", true, true, true)]
    [InlineData("OrganizationOwned", "", false, true, false)]
    [InlineData("OrganizationOwned", "", true, false, false)]
    [InlineData("BusinessOwned", "", true, true, true)]
    [InlineData("BusinessOwned", "", false, true, false)]
    [InlineData("BusinessOwned", "", true, false, false)]
    public async Task CheckCallerMayAppendTo_AnswerMatrix_IsUnchanged(
        string ownership, string recordRights, bool holdsPrivilege, bool rowExists, bool allowed)
    {
        _wire.Ownership = ownership;
        _wire.RecordRights = recordRights;
        _wire.HoldsAppendToPrivilege = holdsPrivilege;
        _wire.RowExists = rowExists;
        var lookup = ownership == "BusinessOwned" ? Lookup("team", "teams") : Lookup();
        var memo = Memo();

        var plain = await AskAsync(lookup);
        var memoFirst = await AskThroughAsync(memo, lookup);
        var memoHeld = await AskThroughAsync(memo, lookup);

        (plain.Denied is null).Should().Be(allowed);
        (memoFirst.Denied is null).Should().Be(allowed);
        (memoHeld.Denied is null).Should().Be(allowed);
    }
}
