using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 025 (FR-05, FR-11; coordinator 2026-12-09): the typed delete of an IP link
/// (<see cref="IpLinkChange.DeleteAsync"/>, the handler of <c>DELETE /api/ip/iprightlinks/{id}</c>) over the caller's Dataverse. It reads
/// the link, its right and the right's links as the caller, refuses the removal of a link the right's filing type requires while the
/// right is not Planned, and otherwise deletes as the caller. A refusal leaves the link in place.
/// </summary>
/// <remarks>The caller's client is the module boundary: a scripted <see cref="IDataverseUserClient"/> that holds the links as state, so
/// "the link is still there" is read from the Dataverse the test holds, not inferred from a missing call.</remarks>
public class IpLinkChangeTests
{
    private const string Required = "MADRID_BASIC";
    private const string Other = "CLAIMS_PRIORITY";
    private const long Pending = 659490001;
    private const long Planned = 659490000;

    private static readonly Guid RightId = Guid.Parse("a0250000-0000-4000-8000-0000000000a1");
    private static readonly Guid FilingType = Guid.Parse("a0250000-0000-4000-8000-0000000000a2");
    private static readonly Guid Stage = Guid.Parse("a0250000-0000-4000-8000-0000000000a3");
    private static readonly Guid RequiredLink = Guid.Parse("a0250000-0000-4000-8000-0000000000b1");
    private static readonly Guid SecondRequiredLink = Guid.Parse("a0250000-0000-4000-8000-0000000000b2");
    private static readonly Guid OtherLink = Guid.Parse("a0250000-0000-4000-8000-0000000000b3");

    private readonly ScriptedCaller _caller = new();
    private readonly Mock<IGenericEntityService> _appOnly = new(MockBehavior.Strict);

    public IpLinkChangeTests()
    {
        _caller.Right = new Dictionary<string, object?>
        {
            ["_sprk_filingtypeid_value"] = FilingType.ToString("D"),
            ["_sprk_stageid_value"] = Stage.ToString("D"),
        };
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "TEST-PAT-UP",
            ["sprk_iptype"] = 100000000,
            ["sprk_officecodes"] = "TT",
            ["sprk_treatygroup"] = 659490005,
            ["sprk_parentrule"] = 659490000,
            ["sprk_requiredlinktypes"] = Required,
            ["sprk_identitydiscriminator"] = "UP",
        };
        _caller.Rows[$"sprk_ipstage_refs({Stage:D})"] = new Dictionary<string, object?> { ["sprk_lifecycle"] = Pending };
        _caller.Links[RequiredLink] = Required;
        _caller.Links[OtherLink] = Other;
        // The application's read of the right: the filing type as it is stored.
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", RightId, new[] { "sprk_filingtypeid" }, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var right = new Microsoft.Xrm.Sdk.Entity("sprk_ipright", RightId);
                if (_storedType is { } type)
                    right["sprk_filingtypeid"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_ipfilingtype_ref", type);
                return right;
            });
    }

    private Guid? _storedType = FilingType;

    private Task<IResult> Delete(Guid id) =>
        IpLinkChange.DeleteAsync(id, _caller, _appOnly.Object, NullLogger.Instance, "trace-025", CancellationToken.None);

    private static void IsProblem(IResult result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
    }

    [Fact]
    public async Task DeleteAsync_TheOnlyLinkOfARequiredTypeOnAPendingRight_Is400RequiredLinkMissing_AndTheLinkStaysInPlace()
    {
        IsProblem(await Delete(RequiredLink), StatusCodes.Status400BadRequest, IpErrorCodes.RequiredLinkMissing);

        _caller.Deletes.Should().BeEmpty();
        _caller.Links.Should().ContainKey(RequiredLink, "a refused delete removes nothing");
    }

    [Fact]
    public async Task DeleteAsync_TheSameLinkOnAPlannedRight_IsDeleted_As204()
    {
        _caller.Rows[$"sprk_ipstage_refs({Stage:D})"]["sprk_lifecycle"] = Planned;

        (await Delete(RequiredLink)).Should().BeOfType<NoContent>();

        _caller.Deletes.Should().ContainSingle().Which.Should().Be($"sprk_iprightlinks({RequiredLink:D})");
        _caller.Links.Should().NotContainKey(RequiredLink);
        _caller.Links.Should().ContainKey(OtherLink, "only the named link is removed");
    }

    /// <summary>DEF-40 (c): a stage the caller may not read is null in their read. The rule takes a right with no readable stage as not Planned, so
    /// the required link stays, whether the stored stage is Planned or not; a link nothing requires is still deleted.</summary>
    [Theory]
    [InlineData(Pending)]
    [InlineData(Planned)]
    public async Task DeleteAsync_WithAStageTheCallerCannotRead_KeepsTheRequiredLink_WhateverIsStored(long lifecycle)
    {
        _caller.Rows[$"sprk_ipstage_refs({Stage:D})"]["sprk_lifecycle"] = lifecycle;
        _caller.Right!["_sprk_stageid_value"] = null;

        IsProblem(await Delete(RequiredLink), StatusCodes.Status400BadRequest, IpErrorCodes.RequiredLinkMissing);
        _caller.Deletes.Should().BeEmpty();

        (await Delete(OtherLink)).Should().BeOfType<NoContent>();
    }

    /// <summary>The rule goes by the filing type that is stored: one the caller's read does not hold, and one the application can't read, delete nothing.</summary>
    [Theory]
    [InlineData("not in the caller's read")]
    [InlineData("another one")]
    [InlineData("a fault")]
    [InlineData("no row")]
    public async Task DeleteAsync_WithAFilingTypeThatIsNotTheStoredOne_IsCheckFailed_AndEveryLinkStays(string what)
    {
        var read = _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()));
        switch (what)
        {
            case "a fault": read.ThrowsAsync(new TimeoutException("down")); break;
            case "no row": read.Returns(Task.FromResult<Microsoft.Xrm.Sdk.Entity>(null!)); break;
            default:
                read.ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("sprk_ipright", RightId)
                {
                    ["sprk_filingtypeid"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_ipfilingtype_ref", what == "another one" ? Guid.NewGuid() : FilingType),
                });
                break;
        }

        if (what == "not in the caller's read")
            _caller.Right!["_sprk_filingtypeid_value"] = null;

        foreach (var link in new[] { RequiredLink, OtherLink })
            IsProblem(await Delete(link), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _caller.Deletes.Should().BeEmpty();
        _caller.Links.Keys.Should().BeEquivalentTo([RequiredLink, OtherLink]);
    }

    [Fact]
    public async Task DeleteAsync_ASecondLinkOfTheRequiredType_KeepsTheRightValid_SoTheDeleteIsAllowed()
    {
        _caller.Links[SecondRequiredLink] = Required;

        (await Delete(RequiredLink)).Should().BeOfType<NoContent>();

        _caller.Links.Keys.Should().BeEquivalentTo([SecondRequiredLink, OtherLink]);
    }

    [Fact]
    public async Task DeleteAsync_ALinkNoFilingTypeRequires_IsDeletedFromAPendingRight()
    {
        (await Delete(OtherLink)).Should().BeOfType<NoContent>();

        _caller.Links.Should().NotContainKey(OtherLink);
        _caller.Links.Should().ContainKey(RequiredLink);
    }

    [Fact]
    public async Task DeleteAsync_ARightWithNoFilingType_IsDeleted()
    {
        _storedType = null;
        _caller.Right!["_sprk_filingtypeid_value"] = null;

        (await Delete(RequiredLink)).Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task DeleteAsync_ALinkThatDoesNotExist_Is404_AndNothingIsRead_Or_Deleted()
    {
        IsProblem(await Delete(Guid.NewGuid()), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        _caller.Deletes.Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteAsync_ALinkTheCallerCannotRead_IsTheSame404()
    {
        _caller.Denied.Add($"sprk_iprightlinks({RequiredLink:D})");

        IsProblem(await Delete(RequiredLink), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        _caller.Links.Should().ContainKey(RequiredLink);
    }

    [Fact]
    public async Task DeleteAsync_ARightTheCallerCannotRead_Is404_AndTheLinkStays()
    {
        _caller.Denied.Add($"sprk_iprights({RightId:D})");

        IsProblem(await Delete(RequiredLink), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        _caller.Links.Should().ContainKey(RequiredLink);
    }

    [Fact]
    public async Task DeleteAsync_WhenTheRightsLinksCannotBeRead_IsNotTakenAsNoLinks_AndNothingIsDeleted()
    {
        _caller.FaultLinkList = true;

        (await Delete(RequiredLink)).Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        _caller.Links.Should().ContainKey(RequiredLink);
    }

    [Fact]
    public async Task DeleteAsync_WhenTheFilingTypeCannotBeRead_FailsClosed_AndNothingIsDeleted()
    {
        _caller.Rows.Remove($"sprk_ipfilingtype_refs({FilingType:D})");

        (await Delete(RequiredLink)).Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().BeGreaterThanOrEqualTo(400);
        _caller.Links.Should().ContainKey(RequiredLink);
    }

    [Fact]
    public async Task DeleteAsync_WhenDataverseRefusesTheCallersDelete_Is403_AndTheLinkStays()
    {
        _caller.DeleteStatus = StatusCodes.Status403Forbidden;

        IsProblem(await Delete(OtherLink), StatusCodes.Status403Forbidden, DataverseUserClientErrorCodes.AccessDenied);
        _caller.Links.Should().ContainKey(OtherLink);
    }

    [Fact]
    public async Task DeleteAsync_ReadsTheLinkAndTheRightAsTheCaller_AndSendsTheDeleteThroughTheCallersClient()
    {
        await Delete(OtherLink);

        _caller.Reads.Should().Contain(r => r.StartsWith($"sprk_iprightlinks({OtherLink:D})?", StringComparison.Ordinal));
        _caller.Reads.Should().Contain(r => r.StartsWith($"sprk_iprights({RightId:D})?", StringComparison.Ordinal));
        _caller.Reads.Should().Contain(r => r.StartsWith("sprk_iprightlinks?", StringComparison.Ordinal)
                                            && r.Contains($"_sprk_fromrightid_value eq {RightId:D}"));
        _caller.Deletes.Should().ContainSingle().Which.Should().Be($"sprk_iprightlinks({OtherLink:D})");
    }

    /// <summary>The caller's Dataverse: one right, its links as state, reference rows by path; every delete is recorded and applied.</summary>
    private sealed class ScriptedCaller : IDataverseUserClient
    {
        public Dictionary<string, Dictionary<string, object?>> Rows { get; } = new();
        public Dictionary<Guid, string> Links { get; } = new();
        public Dictionary<string, object?>? Right { get; set; }
        public HashSet<string> Denied { get; } = new();
        public bool FaultLinkList { get; set; }
        public int DeleteStatus { get; set; } = StatusCodes.Status204NoContent;
        public List<string> Reads { get; } = new();
        public List<string> Deletes { get; } = new();

        private static Dictionary<string, object?> LinkRow(Guid id, string code) => new()
        {
            ["_sprk_fromrightid_value"] = RightId.ToString("D"),
            ["_sprk_linktypeid_value"] = Guid.NewGuid().ToString("D"),
            ["sprk_LinkTypeId"] = new Dictionary<string, object?> { ["sprk_code"] = code },
        };

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Reads.Add(relativePath);
            if (relativePath.StartsWith("EntityDefinitions(LogicalName='", StringComparison.Ordinal))
            {
                var table = relativePath["EntityDefinitions(LogicalName='".Length..relativePath.IndexOf('\'', "EntityDefinitions(LogicalName='".Length)];
                var sets = new Dictionary<string, string>
                {
                    ["sprk_ipfilingtype_ref"] = "sprk_ipfilingtype_refs",
                    ["sprk_countryregion_ref"] = "sprk_countryregion_refs",
                    ["sprk_ipstage_ref"] = "sprk_ipstage_refs",
                    ["sprk_ipright"] = "sprk_iprights",
                    ["sprk_iprightlink"] = "sprk_iprightlinks",
                };
                return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { EntitySetName = sets[table] })));
            }

            var path = relativePath.Split('?')[0];
            if (Denied.Contains(path))
                return Task.FromResult(DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "No read."));

            if (path == "sprk_iprightlinks")
            {
                if (FaultLinkList)
                    return Task.FromResult(DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.BadRequest, "Scripted fault."));
                var value = Links.Select(l => LinkRow(l.Key, l.Value)).ToArray();
                return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { value })));
            }

            if (path.StartsWith("sprk_iprightlinks(", StringComparison.Ordinal))
            {
                var id = Guid.Parse(path["sprk_iprightlinks(".Length..^1]);
                return Task.FromResult(Links.TryGetValue(id, out var code)
                    ? DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(LinkRow(id, code)))
                    : DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "Does not exist."));
            }

            if (path == $"sprk_iprights({RightId:D})" && Right is not null)
                return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(Right)));

            return Task.FromResult(Rows.TryGetValue(path, out var row)
                ? DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(row))
                : DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "Does not exist."));
        }

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken)
        {
            if (DeleteStatus >= 400)
                return Task.FromResult(DataverseUserResponse.Fail(DeleteStatus, DataverseUserClientErrorCodes.AccessDenied, "No delete."));
            Deletes.Add(relativePath);
            Links.Remove(Guid.Parse(relativePath["sprk_iprightlinks(".Length..^1]));
            return Task.FromResult(DataverseUserResponse.Ok(204, null));
        }

        public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("a link delete never creates");

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new NotSupportedException("a link delete never creates");

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("a link delete never updates");

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken) =>
            throw new NotSupportedException("a link delete never updates");
    }
}
