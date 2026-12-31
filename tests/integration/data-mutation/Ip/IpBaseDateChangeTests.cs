using System.Data;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 B4 (owner rule 2026-12-17; uac-r2 option (b)): the typed base-date change (<see cref="IpBaseDateChange.ApplyAsync"/>, the
/// handler of <c>PATCH /api/ip/rights/{id}/base-date</c>). The right and its filing type's code are read as the caller, Write on the right is asked
/// as the caller, and the dates are written by the application, conditional on the version read. Setting or correcting a date is allowed; clearing
/// the date an ACTIVE right's code needs is 400 <c>ip_base_date_required</c>; clearing the other date, or any date of a Planned, Closed or stageless
/// right, is allowed; a missing filing type is 400, a null or unknown code 500. Nothing is written on any refusal.
/// </summary>
/// <remarks>The module boundaries: the caller's client (the scripted <see cref="IpKeyFieldChangeTests.ScriptedCaller"/>), the caller-access probe
/// and the application's update (<see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>), which here enforces the row version as
/// Dataverse does.</remarks>
public sealed partial class IpBaseDateChangeTests
{
    private const long Planned = 659490000, Pending = 659490001, InForce = 659490002, Closed = 659490003;
    private const long Version = 7;
    private const string FilingCode = "ASSET.FILING.RECORDED", NpeCode = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";

    private static readonly Guid RightId = Guid.Parse("0b400000-0000-4000-8000-0000000000d1");
    private static readonly Guid FilingType = Guid.Parse("0b400000-0000-4000-8000-0000000000d3");
    private static readonly Guid Stage = Guid.Parse("0b400000-0000-4000-8000-0000000000e2");

    private static readonly Guid ActingUser = Guid.Parse("0b400000-0000-4000-8000-0000000000b1");

    private readonly IpKeyFieldChangeTests.ScriptedCaller _caller = new();
    private readonly Mock<IGenericEntityService> _app = new(MockBehavior.Strict);
    private readonly Mock<CallerRecordAccessProbe> _probe = new(
        MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
    private readonly List<(string Version, Dictionary<string, object> Fields)> _writes = [];
    private readonly List<IReadOnlyList<(string EntitySet, Guid RecordId)>> _asked = [];

    public IpBaseDateChangeTests()
    {
        _caller.Rows[RightPath] = new Dictionary<string, object?>
        {
            ["_sprk_filingtypeid_value"] = FilingType.ToString("D"),
            ["_sprk_stageid_value"] = Stage.ToString("D"),
            ["sprk_lifecycle"] = Pending,
            ["_owningteam_value"] = Guid.NewGuid().ToString("D"),
            ["versionnumber"] = Version,
            ["sprk_filingdate"] = "2026-03-14",
            ["sprk_nationalphaseentrydate"] = "2026-05-01",
        };
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = new Dictionary<string, object?>
        {
            ["sprk_creatingactioncode"] = FilingCode,
            ["sprk_route"] = 659490000,
        };
        _caller.Rows["WhoAmI()"] = new Dictionary<string, object?> { ["UserId"] = ActingUser.ToString("D") };
        _caller.Rows["sprk_iprightlinks"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        Rights(AccessRights.Read | AccessRights.Write);

        // The application's update, conditional on the row's version as Dataverse checks it (the version stored NOW).
        _app.Setup(a => a.UpdateIfRowVersionMatchesAsync("sprk_ipright", RightId, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (version != Convert.ToString(StoredRight["versionnumber"], System.Globalization.CultureInfo.InvariantCulture))
                    throw new DBConcurrencyException("ConcurrencyVersionMismatch");
                _writes.Add((version, fields));
                return Task.CompletedTask;
            });

        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(_app, _caller, RightId);

        // B4 engine base-date sync: the creating Action is read by its id (none by default), the application's identity, and the one transaction.
        _app.Setup(a => a.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryExpression query, CancellationToken _) => Task.FromResult(ActionsAt(query)));
        _app.Setup(a => a.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(AppIdentity);
        _app.Setup(a => a.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<Microsoft.Xrm.Sdk.OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<Microsoft.Xrm.Sdk.OrganizationRequest> requests, CancellationToken _) => Transaction(requests));
        _jobs = new IpJobRows(_app, AppIdentity);
    }

    /// <summary>Whether a log line holds a year, and with it a date. An id is no date, but its digits can look like a year, so ids are left out.</summary>
    private static bool NamesYear(string message, string year) =>
        System.Text.RegularExpressions.Regex.Replace(message, "[0-9a-fA-F]{8}(-?[0-9a-fA-F]{4}){3}-?[0-9a-fA-F]{12}", string.Empty).Contains(year, StringComparison.Ordinal);

    private static string RightPath => $"sprk_iprights({RightId:D})";

    private Dictionary<string, object?> StoredRight => _caller.Rows[RightPath];

    private bool CodeWasRead => _caller.Reads.Any(r => r.StartsWith($"sprk_ipfilingtype_refs({FilingType:D})?$select=sprk_creatingactioncode", StringComparison.Ordinal));

    private void Rights(AccessRights? right) =>
        _probe.Setup(p => p.GetCallerRightsForRecordsOrUnknownAsync("caller-token", It.IsAny<IReadOnlyList<(string, Guid)>>(), It.IsAny<CancellationToken>()))
            .Callback<string?, IReadOnlyList<(string, Guid)>, CancellationToken>((_, targets, _) => _asked.Add(targets))
            .ReturnsAsync(new AccessRights?[] { right });

    private void Code(string? code) => _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_creatingactioncode"] = code;

    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = new();

    private Task<IResult> Change(string json, bool wired = true) =>
        IpBaseDateChange.ApplyAsync(RightId, JsonDocument.Parse(json).RootElement.Clone(), _caller, _app.Object, IpJobRows.Configuration,
            wired ? new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token") : null, NullLogger.Instance, "trace-b4", CancellationToken.None, _clock);

    private static ProblemHttpResult Problem(IResult result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        return problem;
    }

    private Dictionary<string, object> Written()
    {
        var (version, fields) = _writes.Should().ContainSingle().Subject;
        version.Should().Be("7", "the write is conditional on the version this request read");
        return fields;
    }

    // ── Shape ────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"sprk_name":"X"}""")]
    [InlineData("""{"sprk_filingdate":"2026-03-14","sprk_stageid":null}""")]
    [InlineData("""{"sprk_filingdate":"14/03/2026"}""")]
    [InlineData("""{"sprk_filingdate":20260314}""")]
    [InlineData("""{"sprk_filingdate":null,"SPRK_FILINGDATE":null}""")]
    [InlineData("""["sprk_filingdate"]""")]
    public async Task AnyOtherShape_Is400KeyChangeInvalid_BeforeAnyRead(string json)
    {
        Problem(await Change(json), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid)
            .ProblemDetails.Detail.Should().StartWith("Nothing was changed:");
        _caller.Reads.Should().BeEmpty();
        _writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_filingdate")]
    [InlineData("sprk_nationalphaseentrydate")]
    public async Task ADateBefore1753_Is400KeyChangeInvalid_BeforeAnyRead(string column)
    {
        Problem(await Change($$"""{"{{column}}":"1752-12-31"}"""), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid)
            .ProblemDetails.Detail.Should().Be($"Nothing was changed: '{column}' must be on or after 1753-01-01.");
        _caller.Reads.Should().BeEmpty();
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task TheFirstDateDataverseStores_1753_01_01_IsAccepted()
    {
        StoredRight["sprk_filingdate"] = null;

        (await Change("""{"sprk_filingdate":"1753-01-01"}""")).Should().BeOfType<NoContent>();

        Written().Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_filingdate"] = new DateTime(1753, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
            [IpKeyChangePerson.Column] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", ActingUser),
        });
    }

    // ── Set and correct: always allowed ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SettingAFilingDate_OnAnActiveRight_IsWritten_AsTheApplication_ConditionalOnTheVersionRead()
    {
        StoredRight["sprk_filingdate"] = null;

        (await Change("""{"sprk_filingdate":"2026-04-01"}""")).Should().BeOfType<NoContent>();

        Written().Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_filingdate"] = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Unspecified),
            [IpKeyChangePerson.Column] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", ActingUser),
        });
        _asked.Should().ContainSingle().Which.Should().Equal(("sprk_iprights", RightId));
        _caller.Patches.Should().BeEmpty("the caller's client never writes");
        CodeWasRead.Should().BeFalse("a set needs no rule");
    }

    [Fact]
    public async Task CorrectingADate_ToAnotherDate_IsAllowed_WithNoRead_OfTheCode()
    {
        (await Change("""{"sprk_filingdate":"2026-03-15","sprk_nationalphaseentrydate":"2026-06-01"}""")).Should().BeOfType<NoContent>();

        Written().Keys.Should().BeEquivalentTo(["sprk_filingdate", "sprk_nationalphaseentrydate", IpKeyChangePerson.Column]);
        CodeWasRead.Should().BeFalse();
    }

    // ── Clear ────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Pending)]
    [InlineData(InForce)]
    public async Task ClearingTheFilingDate_OfAnActiveFilingCodeRight_Is400BaseDateRequired_AndNothingIsWritten(long lifecycle)
    {
        StoredRight["sprk_lifecycle"] = lifecycle;

        var problem = Problem(await Change("""{"sprk_filingdate":null}"""), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);

        problem.ProblemDetails.Detail.Should().Be("The filing date is required while the right is in an active stage, so it cannot be cleared. Nothing was changed.");
        _writes.Should().BeEmpty();
        CodeWasRead.Should().BeTrue("the code is read as the caller");
    }

    [Fact]
    public async Task ClearingTheEntryDate_OfAnActiveNationalPhaseRight_Is400_NamingTheEntryDate()
    {
        Code(NpeCode);

        Problem(await Change("""{"sprk_nationalphaseentrydate":null}"""), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired)
            .ProblemDetails.Detail.Should().StartWith("The national-phase entry date is required");
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ClearingTheRequiredDate_WhileSettingTheOther_IsStillRefused()
    {
        Problem(await Change("""{"sprk_filingdate":null,"sprk_nationalphaseentrydate":"2026-06-01"}"""),
            StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);
        _writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(FilingCode, "sprk_nationalphaseentrydate")]
    [InlineData(NpeCode, "sprk_filingdate")]
    public async Task ClearingTheOtherDate_OfAnActiveRight_IsAllowed(string code, string other)
    {
        Code(code);

        (await Change($$"""{"{{other}}":null}""")).Should().BeOfType<NoContent>();

        Written().Should().BeEquivalentTo(new Dictionary<string, object>
        {
            [other] = DBNull.Value,
            [IpKeyChangePerson.Column] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", ActingUser),
        });
    }

    [Fact]
    public async Task ClearingTheOtherDate_OfAnActiveRightThatAlreadyLacksItsDate_IsAllowed()
    {
        StoredRight["sprk_filingdate"] = null;

        (await Change("""{"sprk_nationalphaseentrydate":null}""")).Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle();
    }

    [Theory]
    [InlineData("planned")]
    [InlineData("closed")]
    [InlineData("no_stage")]
    public async Task ClearingAnyDate_OfAPlannedClosedOrStagelessRight_IsAllowed_WithNoReadOfTheCode(string state)
    {
        switch (state)
        {
            case "planned":
                StoredRight["sprk_lifecycle"] = Planned;
                break;
            case "closed":
                StoredRight["sprk_lifecycle"] = Closed;
                break;
            default:
                StoredRight["_sprk_stageid_value"] = null;
                StoredRight["sprk_lifecycle"] = null;
                break;
        }

        (await Change("""{"sprk_filingdate":null,"sprk_nationalphaseentrydate":null}""")).Should().BeOfType<NoContent>();

        Written().Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_filingdate"] = DBNull.Value,
            ["sprk_nationalphaseentrydate"] = DBNull.Value,
            [IpKeyChangePerson.Column] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", ActingUser),
        });
        CodeWasRead.Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"sprk_filingdate":null}""")]
    [InlineData("""{"sprk_filingdate":"2026-04-01"}""")]
    public async Task ARightWithAStageButNoReadableLifecycle_IsCheckFailed_ForAClearAndForASet_AndNothingIsWritten(string body)
    {
        // DEF-40 (c): refused at the shared read (IpKeyFieldChange.ReadStoredAsync), before the rule.
        StoredRight["sprk_lifecycle"] = null;

        Problem(await Change(body), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().StartWith("The record has a stage but its lifecycle could not be read");
        CodeWasRead.Should().BeFalse("no rule ran");
        _writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"sprk_filingdate":null}""")]
    [InlineData("""{"sprk_filingdate":"2026-04-01"}""")]
    public async Task ARightWithALifecycleButNoReadableStage_IsCheckFailed_ForAClearAndForASet_AndNothingIsWritten(string body)
    {
        StoredRight["_sprk_stageid_value"] = null;

        Problem(await Change(body), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().StartWith("The record has a lifecycle but its stage could not be read");
        CodeWasRead.Should().BeFalse("no rule ran");
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ClearingTheFilingDate_OfAnActiveRightWithTheNoneCode_IsAllowed()
    {
        Code("NONE");

        (await Change("""{"sprk_filingdate":null}""")).Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("SOMETHING.ELSE")]
    public async Task AClearOnAnActiveRight_WhoseCodeIsNullEmptyOrUnknown_Is500CheckFailed_AndNothingIsWritten(string? code)
    {
        Code(code);

        Problem(await Change("""{"sprk_nationalphaseentrydate":null}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AClearOnAnActiveRight_WhoseCodeCannotBeRead_Is500CheckFailed()
    {
        _caller.Faulted.Add($"sprk_ipfilingtype_refs({FilingType:D})");

        Problem(await Change("""{"sprk_filingdate":null}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AClearOnAnActiveRight_WithNoFilingType_Is400FilingTypeRequired()
    {
        StoredRight["_sprk_filingtypeid_value"] = null;

        Problem(await Change("""{"sprk_nationalphaseentrydate":null}"""), StatusCodes.Status400BadRequest, IpErrorCodes.FilingTypeRequired)
            .ProblemDetails.Detail.Should().Be("Set the filing type before clearing a base date of a right in an active stage. Nothing was changed.");
        _writes.Should().BeEmpty();
    }

    // ── Checked as the caller ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ACallerWithoutWrite_Is403_AndNothingIsWritten_OrDecided()
    {
        Rights(AccessRights.Read);

        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status403Forbidden, "record_creation.denied");
        _writes.Should().BeEmpty();
        CodeWasRead.Should().BeFalse();
    }

    [Fact]
    public async Task ACallerWhoseWriteCannotBeVerified_Is500CheckFailed_AndNothingIsWritten()
    {
        Rights(null);
        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}""", wired: false), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARightTheCallerCannotRead_Is404_BeforeTheAccessCheck()
    {
        _caller.Denied.Add(RightPath);

        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        _asked.Should().BeEmpty();
        _writes.Should().BeEmpty();
    }

    // ── Serialised with a stage change: both are conditional on the right's version ──────────────────────────────────────────

    [Fact]
    public async Task AStageChangeCommittedBetweenTheReadAndTheWrite_Is409ChangeConflict_AndNothingIsWritten()
    {
        // The stage change (itself a version-conditional write) commits after the stored status was compared: the write's own condition refuses it.
        // (One that commits before the comparison is refused there: IpStoredStatusCheckTests.)
        _app.Setup(a => a.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .Callback(() => StoredRight["versionnumber"] = Version + 1)
            .ReturnsAsync(new Microsoft.Xrm.Sdk.EntityCollection());

        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
        _writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"sprk_filingdate":"2026-04-01"}""")]
    [InlineData("""{"sprk_nationalphaseentrydate":"2026-06-01"}""")]
    public async Task AFaultedWrite_Is500_AndSaysToReload(string json)
    {
        _rightTransactionFault = new InvalidOperationException("transport");
        _app.Setup(a => a.UpdateIfRowVersionMatchesAsync("sprk_ipright", RightId, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("transport"));

        Problem(await Change(json), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Contain("Reload the record");
    }

    // ── Who the caller is ────────────────────────────────────────────────────────────────────────────────────────────────────────

    private const string NotVerifiedDetail = "Your permission to change this record could not be verified, so nothing was changed. Try again in a few minutes.";

    /// <summary>A question without an answer, a refused one too: 500, that the permission could not be verified, and nothing written.</summary>
    [Theory]
    [InlineData(503, null)]
    [InlineData(429, null)]
    [InlineData(401, null)]
    [InlineData(null, null)]
    [InlineData(200, "{}")]
    [InlineData(200, """{"UserId":"x"}""")]
    [InlineData(403, null)]
    [InlineData(404, null)]
    public async Task WhoTheCallerIs_NotEstablished_IsNotVerified_AndNothingIsWritten(int? status, string? body)
    {
        _caller.OnGet = path => path != "WhoAmI()" ? null
            : body is not null ? Sprk.Bff.Api.Infrastructure.Dataverse.DataverseUserResponse.Ok(200, JsonDocument.Parse(body).RootElement.Clone())
            : status is { } answered ? Sprk.Bff.Api.Infrastructure.Dataverse.DataverseUserResponse.Fail(answered, "scripted", "Scripted.")
            : throw new TimeoutException("scripted");

        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be(NotVerifiedDetail);
        _writes.Should().BeEmpty();
    }
}
