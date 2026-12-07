using System.Collections.Concurrent;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Dataverse;

/// <summary>
/// Create-latency design 2026-12-07, item 3 (uac-r2 condition, §5): <see cref="CallerWriteAuthorization.CheckCallerMayAppendToAsync"/>
/// reads the target table's ownership type first. An organization- or business-owned target goes straight to the privilege path
/// and never asks <c>RetrievePrincipalAccess</c> (which Dataverse refuses for those tables); a user- or team-owned target, and a
/// target whose ownership type could not be read, keep today's order. The answer matrix is unchanged.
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

    private Task<OwnedChildWrite.Outcome> AskAsync(DataverseWriteItemMapper.MappedLookup? lookup = null) =>
        CallerWriteAuthorization.CheckCallerMayAppendToAsync(_wire, Me, [lookup ?? Lookup()], default);

    [Fact]
    public async Task CheckCallerMayAppendTo_OrganizationOwnedTarget_NeverAsksRetrievePrincipalAccess()
    {
        _wire.Ownership = "OrganizationOwned";

        var outcome = await AskAsync();

        outcome.Denied.Should().BeNull("the privilege path answers, as before");
        _wire.PrincipalAccessAsks.Should().Be(0, "Dataverse refuses RetrievePrincipalAccess for an organization-owned table");
        _wire.MetadataReads.Should().Be(1, "the ownership read is the privilege path's own read, not a second one");
    }

    [Fact]
    public async Task CheckCallerMayAppendTo_BusinessOwnedTarget_NeverAsksRetrievePrincipalAccess()
    {
        _wire.Ownership = "BusinessOwned";

        var outcome = await AskAsync(Lookup("team", "teams"));

        outcome.Denied.Should().BeNull();
        _wire.PrincipalAccessAsks.Should().Be(0);
    }

    [Fact]
    public async Task CheckCallerMayAppendTo_OwnershipTypeReadFails_KeepsTodaysOrder_AndFailsClosed()
    {
        _wire.Ownership = "OrganizationOwned";
        _wire.MetadataFails = true;

        var outcome = await AskAsync();

        _wire.Gets.ElementAt(1).Should().Contain("RetrievePrincipalAccess",
            "a failed ownership read never sends the target to the privilege path first: record rights are asked next, as today");
        outcome.Denied.Should().NotBeNull("the privilege path cannot read the table either: fail closed");
    }

    [Fact]
    public async Task CheckCallerMayAppendTo_OwnershipTypeReadFaults_KeepsTodaysOrder_AndTheFaultStillRefuses()
    {
        _wire.Ownership = "OrganizationOwned";
        _wire.MetadataThrows = true;

        await FluentActions.Awaiting(() => AskAsync()).Should().ThrowAsync<HttpRequestException>(
            "today's privilege path reads the metadata again and its fault propagates (fail closed)");

        _wire.Gets.ElementAt(1).Should().Contain("RetrievePrincipalAccess");
    }

    [Fact]
    public async Task CheckCallerMayAppendTo_UserOwnedTarget_AsksRecordRightsFirst_AsToday()
    {
        _wire.Ownership = "UserOwned";
        _wire.RecordRights = "ReadAccess,AppendToAccess";

        var outcome = await AskAsync(Lookup("sprk_matter", "sprk_matters"));

        outcome.Denied.Should().BeNull();
        _wire.PrincipalAccessAsks.Should().Be(1);
        _wire.Gets.Should().NotContain(g => g.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal));
    }

    /// <summary>The answer matrix, unchanged: ownership × what the caller holds → allowed or the uniform refusal.</summary>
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

        var outcome = await AskAsync(lookup);

        (outcome.Denied is null).Should().Be(allowed);
    }
}
