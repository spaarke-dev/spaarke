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
    private static readonly Guid OtherOffice = Guid.Parse("a0210000-0000-4000-8000-0000000000d6");
    private static readonly Guid Stage = Guid.Parse("a0210000-0000-4000-8000-0000000000d7");
    private const long Version = 4711;
    private const long Patent = 100000000;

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
        // Task 022: the classification rules read the filing type (here valid at the listed office only), the offices and the right's links.
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        _caller.Rows[$"sprk_countryregion_refs({Office:D})"] = OfficeRow("TT");
        _caller.Rows[$"sprk_countryregion_refs({OtherOffice:D})"] = OfficeRow("TX");
        _caller.Rows[$"sprk_ipstage_refs({Stage:D})"] = new Dictionary<string, object?> { ["sprk_lifecycle"] = 659490001 };
        _caller.Rows["sprk_iprightlinks"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipfilingtype_ref", MissingFilingType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Entity>(null!));
    }

    /// <summary>A filing type valid at the office TT only (a code list), for a patent, with no parent rule.</summary>
    private static Dictionary<string, object?> FilingTypeRow(string code, string? requiredFacts, string? requiredLinks = null, long ipType = Patent) => new()
    {
        ["sprk_code"] = code,
        ["sprk_iptype"] = ipType,
        ["sprk_officecodes"] = "TT",
        ["sprk_treatygroup"] = 659490005,
        ["sprk_parentrule"] = 659490000,
        ["sprk_allowedparentcodes"] = null,
        ["sprk_parentsameoffice"] = false,
        ["sprk_requiredlinktypes"] = requiredLinks,
        ["sprk_requiredfacts"] = requiredFacts,
        ["sprk_identitydiscriminator"] = "UP",
    };

    private static Dictionary<string, object?> OfficeRow(string code) => new()
    {
        ["sprk_st3code"] = code,
        ["sprk_officekind"] = 100000000,
        ["sprk_treatypct"] = true,
    };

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

    // =====================================================================================
    // Task 022 (FR-08): the classification rules run on the row as it will be
    // =====================================================================================

    [Fact]
    public async Task ApplyAsync_MovingARightToAnOfficeWhereItsFilingTypeIsInvalid_Is400_AndWritesNothing()
    {
        Problem(await Change(new { sprk_officeid = OtherOffice.ToString("D") }), StatusCodes.Status400BadRequest,
            IpErrorCodes.FilingTypeInvalidAtOffice);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_ChangingTheIpTypeToOneThatTheFilingTypeIsNotFor_Is400_AndWritesNothing()
    {
        Problem(await Change(new { sprk_iptype = 100000003 }), StatusCodes.Status400BadRequest, IpErrorCodes.IpTypeMismatch);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_ReadsTheColumnsTheClassificationNeeds_WithTheRight()
    {
        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();

        var select = _caller.Reads.Should().Contain(r => r.StartsWith($"sprk_iprights({RightId:D})?$select=", StringComparison.Ordinal)).Subject;
        select.Should().Contain("_sprk_stageid_value").And.Contain("_sprk_parentrightid_value").And.Contain("sprk_entitysize");
        using var written = JsonDocument.Parse(_caller.Patches.Single().Json);
        written.RootElement.TryGetProperty("sprk_entitysize", out _).Should().BeFalse("context columns are read, never written");
    }

    [Fact]
    public async Task ApplyAsync_ARequiredFactMissingOnAPendingRight_Is400_AndTheStoredFactLetsTheChangeThrough()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = FilingTypeRow("TEST-PAT-UP", requiredFacts: "entitySize");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = Stage.ToString("D");

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status400BadRequest, IpErrorCodes.RequiredFactMissing);
        _caller.Patches.Should().BeEmpty();

        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_entitysize"] = 100000001;
        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task ApplyAsync_ARequiredFactMissingOnAPlannedRight_IsAdmitted()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = FilingTypeRow("TEST-PAT-UP", requiredFacts: "entitySize");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = Stage.ToString("D");
        _caller.Rows[$"sprk_ipstage_refs({Stage:D})"]["sprk_lifecycle"] = 659490000;

        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task ApplyAsync_ARequiredLinkIsReadFromTheStoredLinks_AMissingOneRefusesTheChange()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = FilingTypeRow("TEST-PAT-UP", requiredFacts: null, requiredLinks: "MADRID-BASIC");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = Stage.ToString("D");

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status400BadRequest, IpErrorCodes.RequiredLinkMissing);
        _caller.Patches.Should().BeEmpty();
        _caller.Reads.Should().Contain(r => r.StartsWith("sprk_iprightlinks?", StringComparison.Ordinal) && r.Contains($"_sprk_fromrightid_value eq {RightId:D}"));

        _caller.Rows["sprk_iprightlinks"]["value"] = new[]
        {
            new Dictionary<string, object?> { ["sprk_LinkTypeId"] = new Dictionary<string, object?> { ["sprk_code"] = "MADRID-BASIC" } },
        };
        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task ApplyAsync_WhenTheLinksCannotBeRead_Is503_AndWritesNothing()
    {
        _caller.Faulted.Add("sprk_iprightlinks");

        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<ProblemHttpResult>().Which.StatusCode
            .Should().Be(StatusCodes.Status503ServiceUnavailable, "a failed read of the links is never taken as no links");
        _caller.Patches.Should().BeEmpty();
    }

    // =====================================================================================
    // Coordinator 2026-12-08: a generic filing type where the office has its own
    // =====================================================================================

    private static readonly Guid GenericFilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000d8");
    private static readonly Guid OwnFilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000d9");

    /// <summary>A filing type with the route, kind and subtype the generic-shadow comparison reads (valid at any national office).</summary>
    private static Dictionary<string, object?> GenericRow(string code, string? officeCodes) => new()
    {
        ["sprk_ipfilingtype_refid"] = (code.StartsWith("XX-", StringComparison.Ordinal) ? GenericFilingType : OwnFilingType).ToString("D"),
        ["sprk_code"] = code,
        ["sprk_iptype"] = Patent,
        ["sprk_officecodes"] = officeCodes,
        ["sprk_treatygroup"] = 659490005,
        ["sprk_parentrule"] = 659490000,
        ["sprk_parentsameoffice"] = false,
        ["sprk_route"] = 659490000,
        ["sprk_filingkind"] = 659490000,
        ["sprk_subtype"] = 659490000,
        ["sprk_ishidden"] = false,
        ["statecode"] = 0,
    };

    private void ScriptGenericAndOwn(Action<Dictionary<string, object?>>? change = null)
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({GenericFilingType:D})"] = GenericRow("XX-PAT-APP", null);
        var own = GenericRow("TT-PAT-APP", "TT");
        change?.Invoke(own);
        _caller.Rows["sprk_ipfilingtype_refs"] = new Dictionary<string, object?> { ["value"] = new[] { own } };
    }

    [Fact]
    public async Task ApplyAsync_MovingARightToAGenericFilingTypeWhereTheOfficeHasItsOwn_Is400GenericShadowed_AndWritesNothing()
    {
        ScriptGenericAndOwn();

        var problem = Problem(await Change(new { sprk_filingtypeid = GenericFilingType.ToString("D") }), StatusCodes.Status400BadRequest,
            IpErrorCodes.FilingTypeGenericShadowed);
        problem.ProblemDetails.Detail.Should().Contain("TT-PAT-APP", "the refusal names the code to use instead");
        _caller.Patches.Should().BeEmpty();
        _caller.Reads.Should().Contain(r => r.StartsWith("sprk_ipfilingtype_refs?", StringComparison.Ordinal)
                                            && r.Contains("sprk_iptype eq 100000000") && r.Contains("not startswith(sprk_code,'XX-')"));
    }

    [Theory]
    [InlineData("sprk_ishidden", true)]
    [InlineData("statecode", 1)]
    public async Task ApplyAsync_AGenericFilingTypeWhoseOwnReplacementIsHiddenOrInactive_IsAdmitted(string column, object value)
    {
        ScriptGenericAndOwn(own => own[column] = value);

        (await Change(new { sprk_filingtypeid = GenericFilingType.ToString("D") })).Should().BeOfType<NoContent>();
        _caller.Patches.Should().ContainSingle();
    }

    [Fact]
    public async Task ApplyAsync_AGenericFilingTypeWithNoOwnReplacement_IsAdmitted()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({GenericFilingType:D})"] = GenericRow("XX-PAT-APP", null);
        _caller.Rows["sprk_ipfilingtype_refs"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };

        (await Change(new { sprk_filingtypeid = GenericFilingType.ToString("D") })).Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task ApplyAsync_WhenTheListOfTheOfficesOwnFilingTypesCannotBeRead_Is500CheckFailed_AndWritesNothing()
    {
        // No answer is scripted for the list (the caller's Dataverse answers 404): never taken as "no replacement".
        _caller.Rows[$"sprk_ipfilingtype_refs({GenericFilingType:D})"] = GenericRow("XX-PAT-APP", null);

        Problem(await Change(new { sprk_filingtypeid = GenericFilingType.ToString("D") }), StatusCodes.Status500InternalServerError,
            IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty();
    }

    /// <summary>The caller's Dataverse: rows by path, entity sets for the IP tables, and every conditional write.</summary>
    private sealed class ScriptedCaller : IDataverseUserClient
    {
        private static readonly Dictionary<string, string> EntitySets = new()
        {
            ["sprk_ipright"] = "sprk_iprights",
            ["sprk_ipfamily"] = "sprk_ipfamilies",
            ["sprk_ipfilingtype_ref"] = "sprk_ipfilingtype_refs",
            ["sprk_countryregion_ref"] = "sprk_countryregion_refs",
            ["sprk_ipstage_ref"] = "sprk_ipstage_refs",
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
