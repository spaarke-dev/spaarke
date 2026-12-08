using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021 (owner 2026-12-08, E1): the typed key-field change (<see cref="IpKeyFieldChange.ApplyAsync"/>,
/// the handler of <c>PATCH /api/ip/{table}/{id}/key-fields</c>) over the caller's Dataverse. It reads the row as the caller, runs
/// the IP cores on the row as it will be, derives the identity again and writes ONCE, conditional on the version it read; every
/// refusal writes nothing.
/// </summary>
/// <remarks>The caller's client is the module boundary: a scripted <see cref="IDataverseUserClient"/> that answers by path and
/// records each write. The app-only reader is asked only to tell a missing record from a hidden one.</remarks>
public class IpKeyFieldChangeTests
{
    private static readonly Guid RightId = Guid.Parse("a0210000-0000-4000-8000-0000000000d1");
    private static readonly Guid Office = Guid.Parse("a0210000-0000-4000-8000-0000000000d2");
    private static readonly Guid FilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000d3");
    private static readonly Guid Family = Guid.Parse("a0210000-0000-4000-8000-0000000000d4");
    private static readonly Guid MissingFilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000d5");
    private const long Version = 4711;

    private readonly ScriptedCaller _caller = new();
    private readonly Mock<IGenericEntityService> _appOnly = new(MockBehavior.Strict);

    public IpKeyFieldChangeTests()
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_officeid_value"] = Office.ToString("D"),
            ["sprk_iptype"] = 100000000,
            ["_sprk_filingtypeid_value"] = FilingType.ToString("D"),
            ["sprk_applicationnumber"] = null,
            ["sprk_internationalnumber"] = null,
            ["_sprk_familyid_value"] = Family.ToString("D"),
            ["versionnumber"] = Version,
        };
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = new Dictionary<string, object?> { ["sprk_identitydiscriminator"] = "UP" };
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipfilingtype_ref", MissingFilingType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Entity>(null!));
    }

    private Task<IResult> Change(object body, string table = "sprk_ipright") =>
        IpKeyFieldChange.ApplyAsync(table, RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object,
            NullLogger.Instance, "trace-021", CancellationToken.None);

    private static ProblemHttpResult Problem(IResult result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        return problem;
    }

    [Fact]
    public async Task ApplyAsync_APlannedRightReceivesItsApplicationNumber_WritesItOnce_WithTheIdentityDerived_ConditionalOnTheVersionRead()
    {
        var result = await Change(new { sprk_applicationnumber = "EP 23 123 456.7" });

        result.Should().BeOfType<NoContent>();
        var (path, json, version) = _caller.Patches.Should().ContainSingle().Subject;
        path.Should().Be($"sprk_iprights({RightId:D})");
        version.Should().Be(Version, "a write in between must answer 412, never be overwritten");
        using var written = JsonDocument.Parse(json);
        written.RootElement.GetProperty("sprk_applicationnumber").GetString().Should().Be("EP 23 123 456.7");
        written.RootElement.GetProperty(IpIdentity.IdentityNumberColumn).GetString().Should().Be("EP231234567");
        written.RootElement.GetProperty(IpIdentity.DiscriminatorColumn).GetString().Should().Be("UP", "the stored filing type's part");
        written.RootElement.TryGetProperty("sprk_OfficeId@odata.bind", out _).Should().BeFalse("only the fields the change names, and the derived ones");
    }

    [Fact]
    public async Task ApplyAsync_MovingARightToAnotherFamily_BindsTheFamily()
    {
        var other = Guid.Parse("a0210000-0000-4000-8000-0000000000d9");

        (await Change(new { sprk_familyid = other.ToString("D") })).Should().BeOfType<NoContent>();

        using var written = JsonDocument.Parse(_caller.Patches.Single().Json);
        written.RootElement.GetProperty("sprk_FamilyId@odata.bind").GetString().Should().Be($"/sprk_ipfamilies({other:D})");
    }

    [Fact]
    public async Task ApplyAsync_ClearingARightsFamily_Is400FamilyMissing_AndWritesNothing()
    {
        // FR-09 criterion 2: no right exists without a family after a refused write (a generic update is refused earlier, as
        // fixed after create; this typed change is where ip_family_missing is the answer).
        Problem(await Change(new Dictionary<string, object?> { ["sprk_familyid"] = null }), StatusCodes.Status400BadRequest,
            IpErrorCodes.FamilyMissing);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_WhenTheWriteAnswers412AndTheRowIsUnchanged_Is409IdentityDuplicate()
    {
        _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status409Conflict, IpErrorCodes.IdentityDuplicate);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheWriteAnswers412AndTheRowChanged_Is409ChangeConflict()
    {
        _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;
        _caller.OnPatch = () => _caller.Rows[$"sprk_iprights({RightId:D})"]["versionnumber"] = Version + 1;

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
    }

    [Fact]
    public async Task ApplyAsync_ARowTheCallerCannotRead_Is404_AndWritesNothing()
    {
        _caller.Denied.Add($"sprk_iprights({RightId:D})");

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AFilingTypeThatDoesNotExist_Is404_AndWritesNothing()
    {
        _caller.Missing.Add($"sprk_ipfilingtype_refs({MissingFilingType:D})");

        Problem(await Change(new { sprk_filingtypeid = MissingFilingType.ToString("D") }), StatusCodes.Status404NotFound,
            IpErrorCodes.RecordNotFound);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_TheLifecycle_Is400_AndNothingIsReadOrWritten()
    {
        Problem(await Change(new { sprk_lifecycle = 100000001 }), StatusCodes.Status400BadRequest, IpErrorCodes.LifecycleWrittenDirectly);
        _caller.Reads.Should().BeEmpty();
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_WhenTheFilingTypeReadFaults_Is500CheckFailed_AndWritesNothing()
    {
        _caller.Faulted.Add("sprk_ipfilingtype_refs(");

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_WhenDataverseRefusesTheCallersWrite_Is403_WithNoDataverseText()
    {
        _caller.PatchStatus = StatusCodes.Status403Forbidden;

        var result = await Change(new { sprk_applicationnumber = "17/123,456" });

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden, "the caller's own Write privilege decides");
        problem.ProblemDetails.Detail.Should().NotContain("Precondition failed", "Dataverse's text never reaches the caller");
    }

    [Fact]
    public async Task ApplyAsync_AFamilysIpType_IsWrittenOnce_ConditionalOnTheVersionRead_WithNoRightIdentityDerived()
    {
        _caller.Rows[$"sprk_ipfamilies({RightId:D})"] = new Dictionary<string, object?> { ["sprk_iptype"] = 100000000, ["versionnumber"] = Version };

        (await Change(new { sprk_iptype = 100000001 }, "sprk_ipfamily")).Should().BeOfType<NoContent>();

        var (path, json, version) = _caller.Patches.Should().ContainSingle().Subject;
        path.Should().Be($"sprk_ipfamilies({RightId:D})");
        version.Should().Be(Version);
        using var written = JsonDocument.Parse(json);
        written.RootElement.GetProperty("sprk_iptype").GetInt64().Should().Be(100000001);
        written.RootElement.TryGetProperty(IpIdentity.IdentityNumberColumn, out _).Should().BeFalse("a family carries no right identity");
    }

    /// <summary>The caller's Dataverse: rows by path, entity sets for the IP tables, and every conditional write.</summary>
    private sealed class ScriptedCaller : IDataverseUserClient
    {
        private static readonly Dictionary<string, string> EntitySets = new()
        {
            ["sprk_ipright"] = "sprk_iprights",
            ["sprk_ipfamily"] = "sprk_ipfamilies",
            ["sprk_ipfilingtype_ref"] = "sprk_ipfilingtype_refs",
        };

        public Dictionary<string, Dictionary<string, object?>> Rows { get; } = new();
        public HashSet<string> Denied { get; } = new();
        public HashSet<string> Missing { get; } = new();
        public List<string> Faulted { get; } = new();
        public List<string> Reads { get; } = new();
        public List<(string Path, string Json, long Version)> Patches { get; } = new();
        public int PatchStatus { get; set; } = StatusCodes.Status204NoContent;
        public Action? OnPatch { get; set; }

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Reads.Add(relativePath);
            if (relativePath.StartsWith("EntityDefinitions(LogicalName='", StringComparison.Ordinal))
            {
                var table = relativePath["EntityDefinitions(LogicalName='".Length..relativePath.IndexOf('\'', "EntityDefinitions(LogicalName='".Length)];
                return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { EntitySetName = EntitySets[table] })));
            }

            var row = relativePath.Split('?')[0];
            if (Faulted.Any(f => row.StartsWith(f, StringComparison.Ordinal)))
                return Task.FromResult(DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.BadRequest, "Scripted fault."));
            if (Denied.Contains(row))
                return Task.FromResult(DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "No read."));
            if (Missing.Contains(row) || !Rows.TryGetValue(row, out var values))
                return Task.FromResult(DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "Does not exist."));
            return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(values)));
        }

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken)
        {
            OnPatch?.Invoke();
            if (PatchStatus >= 400)
                return Task.FromResult(DataverseUserResponse.Fail(PatchStatus, DataverseUserClientErrorCodes.BadRequest, "Precondition failed."));
            Patches.Add((relativePath, jsonBody, expectedVersion));
            return Task.FromResult(DataverseUserResponse.Ok(204, null));
        }

        public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("the key-field change never creates");

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new NotSupportedException("the key-field change never creates");

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("the key-field change writes only conditionally on the version it read");

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
