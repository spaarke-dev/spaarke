using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (c) (uac-r2, 2026-12-22): the stage, key-field and base-date changes decide on a right's stored stage, lifecycle and closed
/// reason as the caller read them, so before any rule or write the ONE comparison (<see cref="IpKeyFieldChange.StoredStatusRefusalAsync"/>) requires the
/// application's read of the same version to hold the same values. Every case here runs on all three routes.
/// </summary>
/// <remarks>The boundaries are the caller's client (<see cref="IpKeyFieldChangeTests.ScriptedCaller"/>, whose <c>Masked</c> columns come back empty with no
/// error, as Dataverse returns a column-secured value) and the application's entity service (which reads the row as stored).</remarks>
public partial class IpStoredStatusCheckTests
{
    private const string StageRoute = "stage", KeyFieldRoute = "key-field", BaseDateRoute = "base-date";
    private const string StageValue = "_sprk_stageid_value", ReasonValue = "_sprk_closedreasonid_value", LifecycleValue = "sprk_lifecycle";
    private const string Token = "caller-token";
    private const long Patent = 100000000, Pending = 659490001, InForce = 659490002, Closed = 659490003;

    private static readonly Guid RightId = Guid.Parse("0d400000-0000-4000-8000-0000000000d1");
    private static readonly Guid Office = Guid.Parse("0d400000-0000-4000-8000-0000000000d2");
    private static readonly Guid FilingType = Guid.Parse("0d400000-0000-4000-8000-0000000000d3");
    private static readonly Guid OtherOffice = Guid.Parse("0d400000-0000-4000-8000-0000000000d5");
    private static readonly Guid Filed = Guid.Parse("0d400000-0000-4000-8000-0000000000e2");
    private static readonly Guid ClosedStage = Guid.Parse("0d400000-0000-4000-8000-0000000000e4");
    private static readonly Guid Granted = Guid.Parse("0d400000-0000-4000-8000-0000000000e5");
    private static readonly Guid NotFiled = Guid.Parse("0d400000-0000-4000-8000-0000000000f1");
    private static readonly Guid Me = Guid.Parse("0d400000-0000-4000-8000-0000000000b1");

    private readonly IpKeyFieldChangeTests.ScriptedCaller _caller = new();
    private readonly Mock<IGenericEntityService> _application = new(MockBehavior.Strict);
    private readonly Mock<CallerRecordAccessProbe> _probe = new(
        MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
    private readonly IpCreatingActionRaiseTests.ListLogger<object> _log = new();
    private readonly List<Dictionary<string, object>> _applicationWrites = [];
    private AccessRights _rights = AccessRights.Read | AccessRights.Write | AccessRights.Append;

    /// <summary>The stored right: Closed with a reason, so each of the three columns holds a value.</summary>
    public IpStoredStatusCheckTests()
    {
        _caller.Rows[RightPath] = new Dictionary<string, object?>
        {
            ["_sprk_officeid_value"] = Office.ToString("D"),
            ["sprk_iptype"] = Patent,
            ["_sprk_filingtypeid_value"] = FilingType.ToString("D"),
            [StageValue] = ClosedStage.ToString("D"),
            [LifecycleValue] = Closed,
            [ReasonValue] = NotFiled.ToString("D"),
            ["_sprk_familyid_value"] = Guid.NewGuid().ToString("D"),
            ["versionnumber"] = 7L,
            ["sprk_filingdate"] = "2026-03-14",
        };
        _caller.Rows["WhoAmI()"] = new() { ["UserId"] = Me.ToString("D") };
        _caller.Rows["sprk_iprightlinks"] = new() { ["value"] = Array.Empty<object>() };
        _caller.Rows["sprk_iprights"] = new() { ["value"] = Array.Empty<object>() };
        _caller.Rows["sprk_iptrademarkclasses"] = new() { ["value"] = Array.Empty<object>() };
        _caller.Rows["sprk_ipdesignitems"] = new() { ["value"] = Array.Empty<object>() };
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_officecodes"] = "TT,TX";
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_creatingactioncode"] = "ASSET.FILING.RECORDED";
        _caller.Rows[$"sprk_countryregion_refs({Office:D})"] = IpKeyFieldChangeTests.OfficeRow("TT");
        _caller.Rows[$"sprk_countryregion_refs({OtherOffice:D})"] = IpKeyFieldChangeTests.OfficeRow("TX");
        foreach (var (id, code, lifecycle) in new[] { (Filed, "FILED", Pending), (Granted, "GRANTED", InForce), (ClosedStage, "CLOSED", Closed) })
            _caller.Rows[$"sprk_ipstage_refs({id:D})"] = new() { ["sprk_code"] = code, ["sprk_iptype"] = Patent, ["sprk_lifecycle"] = lifecycle };
        _caller.Rows[$"sprk_ipclosedreason_refs({NotFiled:D})"] = new() { ["sprk_code"] = "NOT_FILED", ["sprk_nonroutine"] = false, ["sprk_st27state"] = 659490003L };

        _probe.Setup(p => p.GetCallerRightsForRecordsOrUnknownAsync(Token, It.IsAny<IReadOnlyList<(string, Guid)>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => [_rights]);
        _probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(Token, "sprk_iprights", RightId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _rights);
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(_application, _caller, RightId);
        // No creating Action and no child right: the application's list reads answer nothing.
        _application.Setup(a => a.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        _application.Setup(a => a.UpdateIfRowVersionMatchesAsync("sprk_ipright", RightId, "7", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string _, Dictionary<string, object> fields, CancellationToken _) =>
            {
                _applicationWrites.Add(fields);
                return Task.CompletedTask;
            });
        _application.Setup(a => a.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                _applicationWrites.Add([]);
                return Task.CompletedTask;
            });
        _ = new IpJobRows(_application, Me);
    }

    private const string TypeValue = "_sprk_filingtypeid_value", ParentValue = "_sprk_parentrightid_value", FamilyValue = "_sprk_familyid_value";

    private static readonly Guid Parent = Guid.Parse("0d400000-0000-4000-8000-0000000000da");

    private static string RightPath => $"sprk_iprights({RightId:D})";

    private Dictionary<string, object?> Stored => _caller.Rows[RightPath];

    private int Writes => _applicationWrites.Count + _caller.Patches.Count;

    private bool ApplicationWasAsked => _caller.Reads.Contains(IpKeyFieldChangeTests.ApplicationRead);

    /// <summary>One permitted change on each route, over the same right.</summary>
    private Task<IResult> Change(string route) => route switch
    {
        StageRoute => IpStageChange.ApplyAsync(RightId, Json(new { sprk_stageid = Granted }), _caller, _application.Object,
            new IpBaseDateChange.WriteAccess(_probe.Object, Token), _log, "trace", CancellationToken.None),
        KeyFieldRoute => KeyField(new { sprk_applicationnumber = "17/123,456" }),
        BaseDateRoute => IpBaseDateChange.ApplyAsync(RightId, Json(new { sprk_filingdate = (string?)null }), _caller, _application.Object, IpJobRows.Configuration,
            new IpBaseDateChange.WriteAccess(_probe.Object, Token), _log, "trace", CancellationToken.None),
        _ => throw new ArgumentOutOfRangeException(nameof(route)),
    };

    private Task<IResult> KeyField(object body, string table = "sprk_ipright") =>
        IpKeyFieldChange.ApplyAsync(table, RightId, Json(body), _caller, _application.Object, IpJobRows.Configuration, _log, "trace", CancellationToken.None);

    private static JsonElement Json(object body) => JsonSerializer.SerializeToElement(body);

    /// <summary>The refusal, with nothing written, no rule read, and no stored value in the answer or the log.</summary>
    private string Refused(IResult result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        Writes.Should().Be(0, "a refused change writes nothing");
        _caller.Reads.Should().NotContain(r => r.StartsWith("sprk_ipfilingtype_refs", StringComparison.Ordinal)
                                               || r.StartsWith("sprk_ipstage_refs", StringComparison.Ordinal), "no rule ran");

        var said = string.Join("\n", _log.Messages.Append(JsonSerializer.Serialize(problem.ProblemDetails)));
        foreach (var value in new[]
                 {
                     ClosedStage.ToString("D"), Filed.ToString("D"), NotFiled.ToString("D"), Closed.ToString(), Pending.ToString(), FilingType.ToString("D"), Parent.ToString("D"), (string)Stored[FamilyValue]!,
                 })
            said.Should().NotContain(value, "neither the answer nor the log carries a stored value");
        return problem.ProblemDetails.Detail!;
    }

    public static TheoryData<string> Routes => new() { StageRoute, KeyFieldRoute, BaseDateRoute };

    // =====================================================================================
    // A difference in any of the six
    // =====================================================================================

    public static TheoryData<string, string[], string> RoutesAndHiddenColumns
    {
        get
        {
            var data = new TheoryData<string, string[], string>();
            foreach (var route in new[] { StageRoute, KeyFieldRoute, BaseDateRoute })
            {
                data.Add(route, [ReasonValue], "sprk_closedreasonid");
                data.Add(route, [StageValue, LifecycleValue], "sprk_stageid,sprk_lifecycle");
                data.Add(route, [TypeValue], "sprk_filingtypeid");
                data.Add(route, [ParentValue], "sprk_parentrightid");
                data.Add(route, [FamilyValue], "sprk_familyid");
                data.Add(route, [TypeValue, ParentValue], "sprk_filingtypeid,sprk_parentrightid");
                data.Add(route, [StageValue, LifecycleValue, ReasonValue], "sprk_stageid,sprk_closedreasonid,sprk_lifecycle");
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(RoutesAndHiddenColumns))]
    public async Task AStoredValueTheCallersReadDoesNotHold_IsCheckFailed_TheAnswerIsNeutral_AndTheLogNamesTheColumns(string route, string[] hidden, string columns)
    {
        Stored[ParentValue] = Parent.ToString("D");
        _caller.Masked.UnionWith(hidden);

        Refused(await Change(route), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .Should().Be("The record could not be checked, so nothing was changed. Ask your administrator to check the record.");

        _log.Messages.Should().ContainSingle(m => m.Contains("Columns: ", StringComparison.Ordinal))
            .Which.Should().Contain($"Columns: {columns} ").And.Contain(RightId.ToString("D"));
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AnActiveRight_WhoseStageAndLifecycleTheCallersReadDoesNotHold_IsCheckFailed(string route)
    {
        (Stored[StageValue], Stored[LifecycleValue], Stored[ReasonValue]) = (Filed.ToString("D"), Pending, null);
        _caller.Masked.UnionWith([StageValue, LifecycleValue, ReasonValue]);

        Refused(await Change(route), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        // The closed reason of an active right is empty for everyone, so it does not differ.
        _log.Messages.Should().ContainSingle(m => m.Contains("Columns: sprk_stageid,sprk_lifecycle ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(StageRoute, StageValue)]
    [InlineData(StageRoute, LifecycleValue)]
    [InlineData(KeyFieldRoute, StageValue)]
    [InlineData(KeyFieldRoute, LifecycleValue)]
    [InlineData(BaseDateRoute, StageValue)]
    [InlineData(BaseDateRoute, LifecycleValue)]
    public async Task AStageWithoutALifecycle_OrTheReverse_IsCheckFailed_AtTheCallersReadItself(string route, string hidden)
    {
        _caller.Masked.Add(hidden);

        Refused(await Change(route), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        ApplicationWasAsked.Should().BeFalse("the caller's read alone cannot be decided on");

        // One Error line for the administrator who is asked to check it: the right and the column that was not read, never a value (Refused).
        var missing = hidden == StageValue ? "sprk_stageid" : "sprk_lifecycle";
        var line = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Subject.Message;
        line.Should().Contain($"Missing: {missing} ").And.Contain(RightId.ToString("D"))
            .And.StartWith(route switch { StageRoute => "[IP-STAGE-CHANGE]", KeyFieldRoute => "[IP-KEY-CHANGE]", _ => "[IP-BASE-DATE-CHANGE]" });
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AnotherValueOfTheSameVersion_IsCheckFailed(string route)
    {
        // Not empty but different: the two reads hold two stages.
        _application.Setup(a => a.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                var row = IpKeyFieldChangeTests.StoredAsApplication(_caller, table, id, columns);
                row["sprk_stageid"] = new EntityReference("sprk_ipstage_ref", Filed);
                return Task.FromResult(row);
            });

        Refused(await Change(route), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _log.Messages.Should().ContainSingle(m => m.Contains("Columns: sprk_stageid ", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AColumnTypeTheComparisonDoesNotKnow_CountsAsDifferent(string route)
    {
        // The same lifecycle as text: not a type the application's read is known to return, so it equals nothing.
        _application.Setup(a => a.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                var row = IpKeyFieldChangeTests.StoredAsApplication(_caller, table, id, columns);
                row["sprk_lifecycle"] = Closed.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Task.FromResult(row);
            });

        Refused(await Change(route), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _log.Messages.Should().ContainSingle(m => m.Contains("Columns: sprk_lifecycle ", StringComparison.Ordinal));
    }

    /// <summary>Not empty but different: the two reads hold two filing types, or two parents.</summary>
    [Theory]
    [InlineData(StageRoute, "sprk_filingtypeid")]
    [InlineData(KeyFieldRoute, "sprk_filingtypeid")]
    [InlineData(BaseDateRoute, "sprk_filingtypeid")]
    [InlineData(StageRoute, "sprk_parentrightid")]
    [InlineData(KeyFieldRoute, "sprk_parentrightid")]
    [InlineData(BaseDateRoute, "sprk_parentrightid")]
    public async Task AnotherFilingTypeOrParentOfTheSameVersion_IsCheckFailed(string route, string column)
    {
        Stored[ParentValue] = Parent.ToString("D");
        _application.Setup(a => a.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                var row = IpKeyFieldChangeTests.StoredAsApplication(_caller, table, id, columns);
                row[column] = new EntityReference(row.GetAttributeValue<EntityReference>(column).LogicalName, Guid.NewGuid());
                return Task.FromResult(row);
            });

        Refused(await Change(route), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _log.Messages.Should().ContainSingle(m => m.Contains($"Columns: {column} ", StringComparison.Ordinal));
    }

    // =====================================================================================
    // Nothing differs: allowed as before
    // =====================================================================================

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task ACallerWhoReadsAllThree_MakesTheChange_WithOneWrite_AfterOneApplicationRead(string route)
    {
        (await Change(route)).Should().BeOfType<NoContent>();

        Writes.Should().Be(1);
        _caller.Reads.Count(r => r == IpKeyFieldChangeTests.ApplicationRead).Should().Be(1);
        _caller.Reads.FindIndex(r => r == IpKeyFieldChangeTests.ApplicationRead).Should()
            .BeGreaterThan(_caller.Reads.FindIndex(r => r.StartsWith(RightPath, StringComparison.Ordinal)), "the caller's version is the one compared and written against");
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task ARightThatReallyHasNoStage_IsChangedAsBefore(string route)
    {
        (Stored[StageValue], Stored[LifecycleValue], Stored[ReasonValue]) = (null, null, null);

        (await Change(route)).Should().BeOfType<NoContent>();

        Writes.Should().Be(1);
    }

    // =====================================================================================
    // The version, and an application read that does not answer
    // =====================================================================================

    [Theory]
    [InlineData(StageRoute, false)]
    [InlineData(KeyFieldRoute, false)]
    [InlineData(BaseDateRoute, false)]
    [InlineData(StageRoute, true)]
    [InlineData(KeyFieldRoute, true)]
    [InlineData(BaseDateRoute, true)]
    public async Task AVersionThatMovedBetweenTheTwoReads_IsTheOrdinary409_WhetherOrNotAValueDiffers(string route, bool masked)
    {
        if (masked)
            _caller.Masked.UnionWith([StageValue, LifecycleValue]);
        // The caller's read of the links follows their read of the right.
        _caller.OnGet = path =>
        {
            if (path.StartsWith("sprk_iprightlinks", StringComparison.Ordinal))
                Stored["versionnumber"] = 8L;
            return null;
        };

        Refused(await Change(route), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict)
            .Should().Be("The record changed while this change was being checked, so nothing was changed. Reload it and try again.");
    }

    [Theory]
    [InlineData(StageRoute, "fault")]
    [InlineData(KeyFieldRoute, "fault")]
    [InlineData(BaseDateRoute, "fault")]
    [InlineData(StageRoute, "no row")]
    [InlineData(KeyFieldRoute, "no row")]
    [InlineData(BaseDateRoute, "no row")]
    [InlineData(StageRoute, "no version")]
    [InlineData(KeyFieldRoute, "no version")]
    [InlineData(BaseDateRoute, "no version")]
    public async Task AnApplicationReadThatDoesNotAnswer_IsCheckFailed_NeverTakenAsEqual(string route, string shape)
    {
        // The row without its version still holds the caller's own values: only the version is missing.
        _application.Setup(a => a.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                if (shape == "fault")
                    throw new InvalidOperationException("transport detail");
                if (shape == "no row")
                    return Task.FromResult<Entity>(null!);
                var row = IpKeyFieldChangeTests.StoredAsApplication(_caller, table, id, columns);
                row.Attributes.Remove("versionnumber");
                return Task.FromResult(row);
            });

        Refused(await Change(route), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .Should().Be("A check could not be completed, so nothing was changed.");

        _log.Messages.Should().NotContain(m => m.Contains("transport detail"), "the exception's type only");
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task ARowVersionInsteadOfTheVersionColumn_IsReadToo(string route)
    {
        _application.Setup(a => a.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                var row = IpKeyFieldChangeTests.StoredAsApplication(_caller, table, id, columns);
                row.Attributes.Remove("versionnumber");
                row.RowVersion = "7";
                return Task.FromResult(row);
            });

        (await Change(route)).Should().BeOfType<NoContent>();
    }

    // =====================================================================================
    // A caller who could not make the change learns nothing from it
    // =====================================================================================

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task ACallerWithoutWrite_GetsTheSame403_WhetherOrNotAValueDiffers_AndTheApplicationIsNotAsked(string route)
    {
        _rights = AccessRights.Read;
        _caller.NoAppendTo.Add(RightId); // the key-field route's question: the caller holds Read only

        var alike = Refused(await Change(route), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);
        _caller.Masked.UnionWith([StageValue, LifecycleValue, ReasonValue]);
        var different = Refused(await Change(route), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);

        different.Should().Be(alike);
        ApplicationWasAsked.Should().BeFalse();
    }

    // =====================================================================================
    // The key-field change's own question: Write, and Append when a lookup is pointed at another record
    // =====================================================================================

    private void HoldsOnTheRight(string rights) =>
        _caller.OnGet = path => path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)
            ? DataverseUserResponse.Ok(200, Json(new { AccessRights = rights }))
            : null;

    [Theory]
    [InlineData("ReadAccess, WriteAccess", false, true)] // a number: Write is enough
    [InlineData("ReadAccess, WriteAccess", true, false)] // another office: Append too
    [InlineData("ReadAccess, WriteAccess, AppendAccess", true, true)]
    [InlineData("ReadAccess, AppendAccess", false, false)]
    public async Task KeyField_AsksWrite_AndAppendOnlyForALookupPointedElsewhere(string held, bool office, bool allowed)
    {
        HoldsOnTheRight(held);

        var result = office
            ? await KeyField(new { sprk_officeid = OtherOffice, sprk_applicationnumber = "17/123,456" })
            : await KeyField(new { sprk_officeid = Office, sprk_applicationnumber = "17/123,456" });

        if (allowed)
            result.Should().BeOfType<NoContent>();
        else
            Refused(result, StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);
    }

    [Theory]
    [InlineData("WhoAmI()", 0)]
    [InlineData("WhoAmI()", 503)]
    [InlineData("WhoAmI()", null)]
    [InlineData("RetrievePrincipalAccess", 0)]
    [InlineData("RetrievePrincipalAccess", 408)]
    [InlineData("RetrievePrincipalAccess", 429)]
    [InlineData("RetrievePrincipalAccess", 503)]
    [InlineData("RetrievePrincipalAccess", null)]
    public async Task KeyField_AQuestionAboutTheRightsWithoutAnAnswer_Is503_NeverADenial(string question, int? status)
    {
        _caller.OnGet = path => !path.Contains(question, StringComparison.Ordinal) ? null
            : status is not { } answered ? throw new HttpRequestException("transport detail")
            : DataverseUserResponse.Fail(answered, DataverseUserClientErrorCodes.ServiceError, "Scripted fault.");

        Refused(await KeyField(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode)
            .Should().Be("Dataverse could not be reached, so nothing was changed. Try again in a few minutes.");
        ApplicationWasAsked.Should().BeFalse();
        _log.Messages.Should().NotContain(m => m.Contains("transport detail"));
    }

    [Theory]
    [InlineData("WhoAmI()")]
    [InlineData("RetrievePrincipalAccess")]
    public async Task KeyField_AQuestionAboutTheRightsThatIsRefused_IsThe403(string question)
    {
        _caller.OnGet = path => path.Contains(question, StringComparison.Ordinal)
            ? DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "No.")
            : null;

        Refused(await KeyField(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode)
            .Should().Be("Your permission to make this change could not be confirmed, so nothing was changed.");
    }

    [Fact]
    public async Task KeyField_AFamilysChange_HasNoStatusToConfirm_AndAsksNothingMore()
    {
        _caller.Rows[$"sprk_ipfamilies({RightId:D})"] = new() { ["sprk_iptype"] = Patent, ["versionnumber"] = 7L };

        (await KeyField(new { sprk_iptype = 100000001 }, "sprk_ipfamily")).Should().BeOfType<NoContent>();

        ApplicationWasAsked.Should().BeFalse();
        _caller.Reads.Should().NotContain("WhoAmI()");
    }
}
