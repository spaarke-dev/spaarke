using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 027 (FR-04, FR-15, FR-27): the IP administrator routes under <c>/api/ip/admin</c>.
/// Three groups: (1) the role gate (<see cref="IpAdministratorAuthority"/> and its filter: the role name comes from configuration, every
/// failure is the one 403); (2) the three operations through <see cref="IpAdminService"/> over scripted Dataverse doubles (filing-type
/// firm columns only, numbering pattern, audited renumber with alias); (3) the HTTP surface (401 without a token, 403 for a caller who is not an
/// internal user and for one whose role cannot be established, on every route).
/// </summary>
public class IpAdminEndpointsTests : SharedHostTest<IpAdminEndpointsTests.AdminHostFixture>, IClassFixture<IpAdminEndpointsTests.AdminHostFixture>
{
    /// <summary>One BFF host for the class. The access probe (which also answers who the caller is, for the role) is the host's own unless a test sets one;
    /// a call to the caller's or the application's Dataverse throws unless a test sets it.</summary>
    public sealed class AdminHostFixture : CustomWebAppFactory, ISharedHostFixture
    {
        public AdminHostFixture()
        {
            SharedHost = new SharedHostFixture(GetType());
            ProbeSlot = SharedHost.CreateSlot<CallerRecordAccessProbe>();
            UserSlot = SharedHost.CreateSlot<IDataverseUserClient>();
            AppSlot = SharedHost.CreateSlot<IGenericEntityService>();
            SharedHost.Register(() => CallerKind = StepZeroCallerKind.FlagFalse);
        }

        public SharedHostFixture SharedHost { get; }

        public Slot<CallerRecordAccessProbe> ProbeSlot { get; }

        public Slot<IDataverseUserClient> UserSlot { get; }

        public Slot<IGenericEntityService> AppSlot { get; }

        /// <summary>Who the signed-in caller is, for the shared internal-caller filter; internal again before every test.</summary>
        public StepZeroCallerKind CallerKind { get; set; }

        /// <summary>The stated caller, with the lookups the filter made.</summary>
        public StatedCaller Caller { get; private set; } = null!;

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                var defaultProbe = RegisteredDefault.Of<CallerRecordAccessProbe>(services);
                services.RemoveAll<CallerRecordAccessProbe>();
                services.AddTransient(sp => ProbeSlot.IsSet ? ProbeSlot.Current : defaultProbe(sp));
                services.RemoveAll<IDataverseUserClient>();
                services.AddScoped(_ => UserSlot.Proxy);
                services.RemoveAll<IGenericEntityService>();
                services.AddSingleton(AppSlot.Proxy);
                Caller = StatedCaller.Register(services, normaliseOid: true, kindSource: () => CallerKind);
            });
        }
    }

    private static readonly Guid FilingType = Guid.Parse("a0270000-0000-4000-8000-000000000001");
    private static readonly Guid Family = Guid.Parse("a0270000-0000-4000-8000-000000000002");
    private static readonly Guid Right = Guid.Parse("a0270000-0000-4000-8000-000000000003");
    private static readonly Guid Admin = Guid.Parse("a0270000-0000-4000-8000-0000000000a1");
    private static readonly Guid Staff = Guid.Parse("a0270000-0000-4000-8000-0000000000a2");
    private const long Version = 11;

    private readonly AdminHostFixture _factory;
    private readonly IpKeyFieldChangeTests.ScriptedCaller _caller = new();
    private readonly IpNumberStore _store = new();
    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly List<Entity> _created = [];
    private readonly List<(string Table, Guid Id, Dictionary<string, object> Fields)> _updated = [];
    private readonly List<(string Table, Guid Id, string Version, Dictionary<string, object> Fields)> _conditional = [];
    private Exception? _writeFault;
    private readonly CapturingLogger _log = new();

    /// <summary>The application's reads of the filing type's columns after a conflict, and what the row answers: nothing of what was sent, unless a test
    /// says otherwise.</summary>
    private readonly List<string[]> _filingTypeReads = [];
    private Func<Task<Entity>> _filingTypeNow = () => Task.FromResult(new Entity("sprk_ipfilingtype_ref", FilingType));

    public IpAdminEndpointsTests(AdminHostFixture factory) : base(factory)
    {
        _factory = factory;
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryExpression q, CancellationToken ct) => _store.QueryAsync(q, ct));
        _entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] _, CancellationToken ct) => _store.RecordAsync(table, id, [], ct)!);
        _entities.Setup(e => e.RetrieveAsync("sprk_ipfilingtype_ref", FilingType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string[] columns, CancellationToken _) =>
            {
                _filingTypeReads.Add(columns);
                return _filingTypeNow();
            });
        _entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity entity, CancellationToken _) =>
            {
                var id = Guid.NewGuid();
                _created.Add(entity);
                _store.AddRow(entity.LogicalName, id, entity.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray());
                return id;
            });
        _entities.Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
            {
                _updated.Add((table, id, fields));
                return Task.CompletedTask;
            });
        _entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (_writeFault is not null)
                    throw _writeFault;
                _conditional.Add((table, id, version, fields));
                return Task.CompletedTask;
            });

        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = new Dictionary<string, object?> { ["versionnumber"] = Version };
        _caller.Rows[$"sprk_ipfamilies({Family:D})"] = Numbered("ACME-P2026-0007", null);
        _caller.Rows[$"sprk_iprights({Right:D})"] = Numbered("ACME-P2026-0007-US01A", null);
    }

    private static Dictionary<string, object?> Numbered(string number, string? alias) => new()
    {
        ["sprk_referencenumber"] = number,
        ["sprk_referencenumbernorm"] = IpNumberPattern.Normalize(number),
        ["sprk_referencenumberalias"] = alias,
        ["versionnumber"] = Version,
    };

    private static JsonElement Json(object body) => JsonSerializer.SerializeToElement(body);

    private static ProblemHttpResult Problem(IResult result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(code);
        return problem;
    }

    // =====================================================================================================
    // 1. The role gate (FR-27)
    // =====================================================================================================

    private readonly WhoAmIProbe _probe = new();
    private readonly RoleDirectory _roles = new();

    private IpAdministratorAuthority Authority(string? roleName = IpAdminOptions.DefaultAdministratorRoleName) =>
        new(_probe, _roles, new IpAdminOptions { AdministratorRoleName = roleName! }, NullLogger.Instance);

    private async Task<(object? Result, bool HandlerRan, DefaultHttpContext Http)> RunFilter(Guid? whoAmI, string? roleName = IpAdminOptions.DefaultAdministratorRoleName)
    {
        _probe.Answer = whoAmI;
        var http = new DefaultHttpContext { TraceIdentifier = "trace-027" };
        var ran = false;
        var result = await new IpAdministratorAuthorizationFilter(Authority(roleName)).InvokeAsync(
            new DefaultEndpointFilterInvocationContext(http),
            _ => { ran = true; return ValueTask.FromResult<object?>(Results.Ok()); });
        return (result, ran, http);
    }

    [Fact]
    public async Task TheFilter_AdmitsAnAdministrator_AndLeavesTheirIdForTheAuditLine()
    {
        _roles.Holders.Add(Admin);

        var (_, ran, http) = await RunFilter(Admin);

        ran.Should().BeTrue();
        IpAdministratorAuthorizationFilter.DecisionOf(http)!.SystemUserId.Should().Be(Admin);
    }

    [Theory]
    [InlineData("not-in-role")]
    [InlineData("whoami-empty")]
    [InlineData("role-read-fault")]
    [InlineData("blank-role-name")]
    public async Task TheFilter_RefusesEveryNonAdministrator_WithTheSame403_AndDoesNotRunTheHandler(string why)
    {
        _roles.Holders.Add(Admin);
        Guid? caller = Staff;
        string? roleName = IpAdminOptions.DefaultAdministratorRoleName;
        switch (why)
        {
            case "whoami-empty": caller = null; break;
            case "role-read-fault": caller = Admin; _roles.Failure = new HttpRequestException("down"); break;
            case "blank-role-name": caller = Admin; roleName = "  "; break;
        }

        var (result, ran, http) = await RunFilter(caller, roleName);

        ran.Should().BeFalse("a refused caller never reaches a route");
        var problem = Problem((IResult)result!, StatusCodes.Status403Forbidden, IpAdministratorAuthorizationFilter.AdministratorRequiredReasonCode);
        problem.ProblemDetails.Detail.Should().NotContain(why, "the operator-only reason is never sent to the caller");
        IpAdministratorAuthorizationFilter.DecisionOf(http).Should().BeNull();
        if (why is "whoami-empty" or "blank-role-name")
            _roles.Queries.Should().BeEmpty("no role is read for a caller that was not named, or for a role that has no name");
    }

    /// <summary>The authority with a log to read, over a caller who holds the role.</summary>
    private IpAdministratorAuthority LoggedAuthority()
    {
        _probe.Answer = Admin;
        _roles.Holders.Add(Admin);
        return new(_probe, _roles, new IpAdminOptions { AdministratorRoleName = IpAdminOptions.DefaultAdministratorRoleName }, _log);
    }

    [Fact]
    public async Task TheAuthority_LogsAGrant_WithTheAdministratorsId()
    {
        var decision = await LoggedAuthority().DecideAsync("token", CancellationToken.None);

        decision.Reason.Should().Be(IpAdministratorReason.Granted);
        _log.Lines.Should().Equal($"[IP-ADMIN] Systemuser {Admin} holds the IP administrator role.");
    }

    [Fact]
    public async Task TheAuthority_RefusesAFault_AndLogsIt()
    {
        var authority = LoggedAuthority();
        _roles.Failure = new HttpRequestException("down");

        var decision = await authority.DecideAsync("token", CancellationToken.None);

        (decision.SystemUserId, decision.Reason).Should().Be((Admin, IpAdministratorReason.ReadFault));
        _log.Lines.Should().Contain($"[IP-ADMIN] The IP administrator check faulted for systemuser {Admin}; refusing (fail closed).");
    }

    /// <summary>A cancellation the caller did not ask for is the check's own time limit: a refusal, not an exception.</summary>
    [Fact]
    public async Task TheAuthority_RefusesACheckThatTimesOut()
    {
        var authority = LoggedAuthority();
        _roles.Failure = new OperationCanceledException("Test: timed out.");

        var decision = await authority.DecideAsync("token", CancellationToken.None);

        (decision.SystemUserId, decision.Reason).Should().Be((Admin, IpAdministratorReason.Timeout));
    }

    [Fact]
    public async Task TheAuthority_ACallThatWasCancelled_IsNotAnswered()
    {
        var authority = LoggedAuthority();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        _roles.Failure = new OperationCanceledException(cancelled.Token);

        var decide = () => authority.DecideAsync("token", cancelled.Token);

        await decide.Should().ThrowAsync<OperationCanceledException>();
        _log.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task TheRoleName_IsReadFromConfiguration_NotHardCoded()
    {
        _roles.Holders.Add(Admin);

        var defaultName = (await RunFilter(Admin)).HandlerRan;
        var renamed = (await RunFilter(Admin, "Acme IP Administrator")).HandlerRan;

        defaultName.Should().BeTrue();
        renamed.Should().BeTrue();
        _roles.Queries.Should().Contain(q => q.StartsWith("name eq 'Spaarke IP Administrator' and ", StringComparison.Ordinal));
        _roles.Queries.Should().Contain(q => q.StartsWith("name eq 'Acme IP Administrator' and ", StringComparison.Ordinal),
            "the filter asks for the role the configuration names");
        IpAdminOptions.DefaultAdministratorRoleName.Should().Be("Spaarke IP Administrator");
        new IpAdminOptions().AdministratorRoleName.Should().NotBe("IP Administrator", "the owner's names carry the 'Spaarke' prefix");
    }

    [Fact]
    public void TheRoleQuery_AsksForADirectAssignmentToThatCaller_AndEscapesTheName()
    {
        var filter = IpAdministratorAuthority.RoleHeldFilter("O'Neil IP Admin", Admin);

        filter.Should().Be($"name eq 'O''Neil IP Admin' and systemuserroles_association/any(u:u/systemuserid eq {Admin:D})");
    }

    // =====================================================================================================
    // 2a. Filing type: the three firm columns, nothing else (FR-04)
    // =====================================================================================================

    private Task<IResult> ChangeFilingType(object body) =>
        IpAdminService.ChangeFilingTypeAsync(FilingType, Json(body), _caller, _entities.Object, Admin, _log, "trace-027", CancellationToken.None);

    private void NoFilingTypeIsWritten()
    {
        _conditional.Should().BeEmpty();
        _updated.Should().BeEmpty();
        _created.Should().BeEmpty();
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAdministrator_CanSetAFilingTypesName_HiddenFlag_AndSuffix_InOneConditionalWrite()
    {
        var result = await ChangeFilingType(new { sprk_firmnameoverride = "  Our continuation  ", sprk_ishidden = true, sprk_firmsuffixoverride = "K2" });

        result.Should().BeOfType<NoContent>();
        var (table, id, version, fields) = _conditional.Should().ContainSingle("the application writes the row").Subject;
        (table, id).Should().Be(("sprk_ipfilingtype_ref", FilingType));
        version.Should().Be("11", "the version the caller read: a write in between is a conflict, never overwritten");
        fields.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_firmnameoverride"] = "Our continuation",
            ["sprk_ishidden"] = true,
            ["sprk_firmsuffixoverride"] = "K2",
        });
        _caller.Patches.Should().BeEmpty();
        _updated.Should().BeEmpty();
    }

    [Fact]
    public async Task ABlankNameOrSuffix_ClearsTheOverride_AndOnlyTheColumnsNamedAreWritten()
    {
        await ChangeFilingType(new { sprk_firmnameoverride = "   ", sprk_firmsuffixoverride = (string?)null });

        _conditional.Single().Fields.Should().BeEquivalentTo(
            new Dictionary<string, object> { ["sprk_firmnameoverride"] = DBNull.Value, ["sprk_firmsuffixoverride"] = DBNull.Value },
            "a C# null would be left out of the update, and the hidden flag was not named");
    }

    [Theory]
    [InlineData("sprk_code")]
    [InlineData("sprk_name")]
    [InlineData("sprk_iptype")]
    [InlineData("sprk_officecodes")]
    [InlineData("sprk_treatygroup")]
    [InlineData("sprk_route")]
    [InlineData("sprk_filingkind")]
    [InlineData("sprk_subtype")]
    [InlineData("sprk_parentrule")]
    [InlineData("sprk_allowedparentcodes")]
    [InlineData("sprk_requiredlinktypes")]
    [InlineData("sprk_requiredfacts")]
    [InlineData("sprk_numbersuffix")]
    [InlineData("sprk_identitydiscriminator")]
    [InlineData("sprk_ipfilingtype_refid")]
    [InlineData("statecode")]
    public async Task ANonFirmColumn_IsRefused_IpReferenceRowProtected_BeforeAnyRead_AndNothingIsWritten(string column)
    {
        var result = await ChangeFilingType(new Dictionary<string, object?> { [column] = "changed" });

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.ReferenceRowProtected);
        _caller.Reads.Should().BeEmpty("the shape is refused before any I/O");
        NoFilingTypeIsWritten();
    }

    [Fact]
    public async Task AProtectedColumn_BesideAFirmColumn_RefusesTheWholeChange()
    {
        var result = await ChangeFilingType(new Dictionary<string, object?> { ["sprk_firmnameoverride"] = "Mine", ["sprk_code"] = "US-PAT-XXX" });

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.ReferenceRowProtected);
        NoFilingTypeIsWritten();
    }

    [Theory]
    [InlineData("{\"sprk_ishidden\":\"yes\"}")]
    [InlineData("{\"sprk_firmsuffixoverride\":\"A-B\"}")]
    [InlineData("{\"sprk_firmsuffixoverride\":\"ABCDEFGHIJK\"}")]
    [InlineData("{\"sprk_firmnameoverride\":5}")]
    [InlineData("{}")]
    [InlineData("[]")]
    public async Task AFirmColumnWithTheWrongShape_Is400_KeyChangeInvalid_AndNothingIsWritten(string body)
    {
        var result = await IpAdminService.ChangeFilingTypeAsync(FilingType, JsonDocument.Parse(body).RootElement, _caller, _entities.Object, Admin, _log, "t", CancellationToken.None);

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        NoFilingTypeIsWritten();
    }

    /// <summary>Missing, or not one the administrator may read: the one 404, before the application writes.</summary>
    [Fact]
    public async Task AFilingTypeThatDoesNotExist_Is404_AndIsNeverCreated()
    {
        _caller.Missing.Add($"sprk_ipfilingtype_refs({FilingType:D})");

        var result = await ChangeFilingType(new { sprk_ishidden = true });

        Problem(result, StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        NoFilingTypeIsWritten();
    }

    [Fact]
    public async Task ARowChangedBetweenTheReadAndTheWrite_Is409_ChangeConflict()
    {
        _writeFault = new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch");

        var result = await ChangeFilingType(new { sprk_ishidden = true });

        Problem(result, StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
    }

    /// <summary>The write is answered with a version conflict, and the row then holds <paramref name="held"/> (#4980: the client can send a write once
    /// more by itself).</summary>
    private void TheWriteConflictsAndTheRowHolds(params (string Column, object Value)[] held)
    {
        _writeFault = new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch");
        var row = new Entity("sprk_ipfilingtype_ref", FilingType);
        foreach (var (column, value) in held)
            row[column] = value;
        _filingTypeNow = () => Task.FromResult(row);
    }

    [Fact]
    public async Task Conflict_TheRowHoldsTheChange_Is204_AndIsLoggedAsSaved()
    {
        TheWriteConflictsAndTheRowHolds(("sprk_firmnameoverride", "Ours"), ("sprk_ishidden", true));

        var result = await ChangeFilingType(new { sprk_firmnameoverride = "Ours", sprk_ishidden = true });

        result.Should().BeOfType<NoContent>();
        _filingTypeReads.Should().ContainSingle().Which.Should().BeEquivalentTo("sprk_firmnameoverride", "sprk_ishidden");
        _log.Lines.Should().ContainSingle(l => l.Contains("changed sprk_firmnameoverride,sprk_ishidden")).Which.Should().Contain(Admin.ToString());
        _log.Lines.Should().ContainSingle(l => l.Contains(IpProcessingJobStore.LandedAfterFaultCode));
        _log.Lines.Should().NotContain(l => l.Contains("refused at the write") || l.Contains("Ours"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Conflict_AnEmptiedTextHeldAsNoText_Is204(string? stored)
    {
        TheWriteConflictsAndTheRowHolds(stored is null ? [] : [("sprk_firmnameoverride", stored), ("sprk_firmsuffixoverride", stored)]);

        (await ChangeFilingType(new { sprk_firmnameoverride = "   ", sprk_firmsuffixoverride = (string?)null })).Should().BeOfType<NoContent>();

        _filingTypeReads.Should().ContainSingle();
    }

    [Theory]
    [InlineData("another name")]
    [InlineData("the name in another case")]
    [InlineData("another hidden flag")]
    [InlineData("a suffix the change empties")]
    public async Task Conflict_TheRowHoldsSomethingElse_Is409_ChangeConflict(string held)
    {
        (string, object)[] row =
        [
            ("sprk_firmnameoverride", held switch { "another name" => "Theirs", "the name in another case" => "ours", _ => "Ours" }),
            ("sprk_ishidden", held != "another hidden flag"),
            .. held == "a suffix the change empties" ? new[] { ("sprk_firmsuffixoverride", (object)"K2") } : [],
        ];
        TheWriteConflictsAndTheRowHolds(row);

        var result = await ChangeFilingType(new { sprk_firmnameoverride = "Ours", sprk_ishidden = true, sprk_firmsuffixoverride = (string?)null });

        Problem(result, StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
        _filingTypeReads.Should().ContainSingle();
        _log.Lines.Should().NotContain(l => l.Contains(": changed "));
    }

    [Fact]
    public async Task Conflict_TheRowCannotBeRead_Is500NotConfirmed()
    {
        TheWriteConflictsAndTheRowHolds();
        _filingTypeNow = () => Task.FromException<Entity>(new TimeoutException("no answer"));

        var result = await ChangeFilingType(new { sprk_ishidden = true });

        Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed).ProblemDetails.Detail.Should().Be(
            "The change could not be confirmed. Reload the filing type to see whether it was saved before trying again.");
        _log.Lines.Should().ContainSingle(l => l.Contains("was not confirmed")).Which.Should().Contain(Admin.ToString()).And.Contain("sprk_ishidden");
        _log.Lines.Should().NotContain(l => l.Contains(": changed "));
    }

    [Fact]
    public async Task ASaveWithoutAConflict_DoesNotReadTheRowAgain()
    {
        (await ChangeFilingType(new { sprk_ishidden = true })).Should().BeOfType<NoContent>();

        _filingTypeReads.Should().BeEmpty();
    }

    [Fact]
    public async Task AWriteWithoutAnAnswer_IsNotConfirmed_AndIsLoggedWithTheAdministratorAndTheColumns()
    {
        _writeFault = new TimeoutException("no answer");

        var result = await ChangeFilingType(new { sprk_ishidden = true });

        Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed);
        result.Should().BeOfType<ProblemHttpResult>().Subject.ProblemDetails.Detail.Should().NotContain("othing was changed");
        _log.Lines.Should().ContainSingle(l => l.Contains("[IP-ADMIN]")).Which.Should().Contain(Admin.ToString()).And.Contain("sprk_ishidden");
    }

    /// <summary>The handler itself refuses a request on which the administrator filter left no decision, or one that is not an administrator's.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(IpAdministratorReason.NotInRole)]
    [InlineData(IpAdministratorReason.ReadFault)]
    public async Task WithoutTheAdministratorsDecision_TheFilingTypeRoute_Is403_AndNothingIsReadOrWritten(IpAdministratorReason? reason)
    {
        var context = new DefaultHttpContext();
        if (reason is { } refused)
            context.Items["sprk.ip.administratorDecision"] = new IpAdministratorDecision(Admin, refused);

        var result = await Sprk.Bff.Api.Api.Ip.IpAdminEndpoints.ChangeFilingTypeAsync(FilingType, Json(new { sprk_ishidden = true }), _caller, _entities.Object, context,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Program>.Instance, CancellationToken.None);

        Problem(result, StatusCodes.Status403Forbidden, IpAdministratorAuthorizationFilter.AdministratorRequiredReasonCode);
        _caller.Reads.Should().BeEmpty();
        NoFilingTypeIsWritten();

        // The control: the same request with an administrator's decision is written, in their name.
        context.Items["sprk.ip.administratorDecision"] = new IpAdministratorDecision(Admin, IpAdministratorReason.Granted);
        (await Sprk.Bff.Api.Api.Ip.IpAdminEndpoints.ChangeFilingTypeAsync(FilingType, Json(new { sprk_ishidden = true }), _caller, _entities.Object, context,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Program>.Instance, CancellationToken.None)).Should().BeOfType<NoContent>();
        _conditional.Should().ContainSingle();
    }

    [Fact]
    public async Task TheFilingTypeChange_IsLoggedWithTheActingAdministrator_AndNoName()
    {
        await ChangeFilingType(new { sprk_firmnameoverride = "A Secret Firm Label" });

        var line = _log.Lines.Should().ContainSingle(l => l.Contains("[IP-ADMIN]")).Subject;
        line.Should().Contain(Admin.ToString()).And.Contain(FilingType.ToString());
        line.Should().NotContain("A Secret Firm Label");
    }

    // =====================================================================================================
    // 2b. The numbering pattern and scope (FR-15)
    // =====================================================================================================

    [Fact]
    public async Task TheNumberingSetting_IsTheDefault_WhenNoneIsSet()
    {
        var result = await IpAdminService.ReadNumberingAsync(_entities.Object, _log, "t", CancellationToken.None);

        var setting = result.Should().BeOfType<Ok<IpAdminService.NumberingSetting>>().Subject.Value!;
        setting.Pattern.Should().Be("{type}{yyyy}-{seq:4}");
        setting.Scope.Should().Be("firm");
        setting.Problem.Should().BeNull();
    }

    [Fact]
    public async Task AnAdministrator_CanSetThePatternAndScope_AndItReadsBack()
    {
        var set = await IpAdminService.SetNumberingAsync(
            Json(new { pattern = "{client}-{type}{yyyy}-{seq:4}", scope = "client" }), _entities.Object, Admin, _log, "t", CancellationToken.None);

        set.Should().BeOfType<Ok<IpAdminService.NumberingSetting>>();
        _created.Select(c => c.LogicalName).Should().Equal("environmentvariabledefinition", "environmentvariablevalue");
        _created[0]["schemaname"].Should().Be("sprk_IpFamilyNumbering");
        IpNumberSettings.Parse((string)_created[1]["value"]).Pattern!.Text.Should().Be("{client}-{type}{yyyy}-{seq:4}");

        var read = await IpAdminService.ReadNumberingAsync(_entities.Object, _log, "t", CancellationToken.None);
        var setting = read.Should().BeOfType<Ok<IpAdminService.NumberingSetting>>().Subject.Value!;
        setting.Pattern.Should().Be("{client}-{type}{yyyy}-{seq:4}");
        setting.Scope.Should().Be("client");
    }

    [Fact]
    public async Task ASecondSet_UpdatesTheValueRow_AndDoesNotCreateASecondDefinition()
    {
        await IpAdminService.SetNumberingAsync(Json(new { pattern = "{type}{yyyy}-{seq:4}" }), _entities.Object, Admin, _log, "t", CancellationToken.None);
        _created.Clear();

        await IpAdminService.SetNumberingAsync(Json(new { pattern = "{type}-{seq:5}", scope = "type" }), _entities.Object, Admin, _log, "t", CancellationToken.None);

        _created.Should().BeEmpty();
        var (table, _, fields) = _updated.Should().ContainSingle().Subject;
        table.Should().Be("environmentvariablevalue");
        IpNumberSettings.Parse((string)fields["value"]).Pattern!.Scope.Should().Be(IpNumberScope.Type);
    }

    [Theory]
    [InlineData("{client}-{foo}-{seq:4}", "firm")]
    [InlineData("{type}{yyyy}", "firm")]
    [InlineData("{type}-{seq:4}-{seq:4}", "firm")]
    [InlineData("{type}-{seq:0}", "firm")]
    [InlineData("{type}{yyyy}-{seq:4}", "galaxy")]
    [InlineData("{type}{yyyy}-{seq:4}", "client")]
    [InlineData("", "firm")]
    public async Task AnInvalidPattern_UnknownToken_NoSequence_BadScope_Is400_AndNothingIsWritten(string pattern, string scope)
    {
        var result = await IpAdminService.SetNumberingAsync(
            Json(new { pattern, scope }), _entities.Object, Admin, _log, "t", CancellationToken.None);

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _created.Should().BeEmpty();
        _updated.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{\"scope\":\"firm\"}")]
    [InlineData("{\"pattern\":5}")]
    [InlineData("{\"pattern\":\"{type}-{seq:4}\",\"extra\":\"x\"}")]
    [InlineData("[]")]
    public async Task ANumberingBodyOfTheWrongShape_Is400_AndNothingIsWritten(string body)
    {
        var result = await IpAdminService.SetNumberingAsync(
            JsonDocument.Parse(body).RootElement, _entities.Object, Admin, _log, "t", CancellationToken.None);

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _created.Should().BeEmpty();
    }

    [Fact]
    public async Task AStoredValueThatDoesNotParse_IsReported_NotHidden()
    {
        var definition = Guid.NewGuid();
        _store.AddRow("environmentvariabledefinition", definition, ("schemaname", "sprk_IpFamilyNumbering"), ("environmentvariabledefinitionid", definition));
        _store.AddRow("environmentvariablevalue", Guid.NewGuid(), ("value", "not json"),
            ("environmentvariabledefinitionid", new EntityReference("environmentvariabledefinition", definition)));

        var result = await IpAdminService.ReadNumberingAsync(_entities.Object, _log, "t", CancellationToken.None);

        var setting = result.Should().BeOfType<Ok<IpAdminService.NumberingSetting>>().Subject.Value!;
        setting.Pattern.Should().BeNull();
        setting.Problem.Should().NotBeNullOrEmpty();
    }

    // =====================================================================================================
    // 2c. Renumber with alias and audit (FR-15, FR-27)
    // =====================================================================================================

    private Task<IResult> Renumber(string table, Guid id, object body) =>
        IpAdminService.RenumberAsync(table, id, Json(body), _caller, _entities.Object, Admin, _log, "trace-027", CancellationToken.None);

    [Fact]
    public async Task RenumberingARight_WritesTheNewNumber_ItsKeyCopy_AndTheOldNumberAsAnAlias_InOneConditionalWrite()
    {
        var result = await Renumber("sprk_ipright", Right, new { number = "98/12345-US01A" });

        var ok = result.Should().BeOfType<Ok<IpAdminService.RenumberResult>>().Subject;
        var (path, json, version) = _caller.Patches.Should().ContainSingle().Subject;
        path.Should().Be($"sprk_iprights({Right:D})");
        version.Should().Be(Version);
        var patch = JsonDocument.Parse(json).RootElement;
        patch.GetProperty("sprk_referencenumber").GetString().Should().Be("98/12345-US01A");
        patch.GetProperty("sprk_referencenumbernorm").GetString().Should().Be("98-12345-US01A");
        patch.GetProperty("sprk_referencenumberalias").GetString().Should().Be("ACME-P2026-0007-US01A");
        ok.Value.Should().NotBeNull();
    }

    [Fact]
    public async Task RenumberingAFamily_UsesTheFamilyRow_AndAppendsToTheExistingAlias()
    {
        _caller.Rows[$"sprk_ipfamilies({Family:D})"] = Numbered("ACME-P2026-0007", "OLD-1; OLD-2");

        await Renumber("sprk_ipfamily", Family, new { number = "ACME-P2026-0100" });

        var (path, json, _) = _caller.Patches.Should().ContainSingle().Subject;
        path.Should().Be($"sprk_ipfamilies({Family:D})");
        JsonDocument.Parse(json).RootElement.GetProperty("sprk_referencenumberalias").GetString().Should().Be("OLD-1; OLD-2; ACME-P2026-0007");
    }

    [Fact]
    public async Task ARenumberToANumberAnotherRowHolds_Is409_IpNumberCollision_AndNothingIsWritten()
    {
        // The other family is one the administrator cannot read: the check is app-only, so it still counts.
        _store.AddNumbered("sprk_ipfamily", "ACME-P2026-0100");

        var result = await Renumber("sprk_ipfamily", Family, new { number = "acme p2026/0100" });

        Problem(result, StatusCodes.Status409Conflict, IpErrorCodes.NumberCollision);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ACollisionOnlyInAnotherTable_IsNotACollision()
    {
        _store.AddNumbered("sprk_ipright", "ACME-P2026-0100");

        var result = await Renumber("sprk_ipfamily", Family, new { number = "ACME-P2026-0100" });

        result.Should().BeOfType<Ok<IpAdminService.RenumberResult>>();
    }

    [Fact]
    public async Task ARaceLostAtTheWrite_TheKeyRefuses_Is409_IpNumberCollision()
    {
        _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;

        var result = await Renumber("sprk_ipfamily", Family, new { number = "ACME-P2026-0100" });

        Problem(result, StatusCodes.Status409Conflict, IpErrorCodes.NumberCollision);
    }

    [Fact]
    public async Task AConcurrentEditAtTheWrite_VersionMoved_Is409_ChangeConflict_NotACollision()
    {
        _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;
        _caller.OnPatch = () => _caller.Rows[$"sprk_ipfamilies({Family:D})"]["versionnumber"] = Version + 1;

        var result = await Renumber("sprk_ipfamily", Family, new { number = "ACME-P2026-0100" });

        Problem(result, StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
    }

    [Fact]
    public async Task RenumberingToTheNumberTheRowAlreadyHas_IsANoOp_NothingIsWritten_NoAlias()
    {
        var result = await Renumber("sprk_ipfamily", Family, new { number = "ACME-P2026-0007" });

        result.Should().BeOfType<Ok<IpAdminService.RenumberResult>>();
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ANumberThatDiffersOnlyInSeparators_IsTheRowsOwnKey_NotACollision_AndTheOldFormIsKept()
    {
        _store.AddNumbered("sprk_ipfamily", "ACME-P2026-0007");   // the row itself, as the store sees it

        var result = await Renumber("sprk_ipfamily", Family, new { number = "ACME/P2026/0007" });

        result.Should().BeOfType<Ok<IpAdminService.RenumberResult>>();
        var patch = JsonDocument.Parse(_caller.Patches.Single().Json).RootElement;
        patch.GetProperty("sprk_referencenumber").GetString().Should().Be("ACME/P2026/0007");
        patch.GetProperty("sprk_referencenumberalias").GetString().Should().Be("ACME-P2026-0007");
    }

    [Fact]
    public async Task ARowTheCallerCannotRead_AndAMissingRow_AreOne404_AndNothingIsWritten()
    {
        _caller.Denied.Add($"sprk_ipfamilies({Family:D})");
        Problem(await Renumber("sprk_ipfamily", Family, new { number = "ACME-P2026-0100" }), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);

        _caller.Missing.Add($"sprk_iprights({Right:D})");
        Problem(await Renumber("sprk_ipright", Right, new { number = "ACME-P2026-0100-US01A" }), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);

        _caller.Patches.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("///")]
    public async Task ABlankOrLetterlessNumber_Is400_AndNothingIsReadOrWritten(string number)
    {
        var result = await Renumber("sprk_ipfamily", Family, new { number });

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _caller.Reads.Should().BeEmpty();
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ANumberOverTheLimit_AndAnUnknownProperty_AreRefused()
    {
        Problem(await Renumber("sprk_ipfamily", Family, new { number = new string('A', 101) }), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        Problem(await Renumber("sprk_ipfamily", Family, new { number = "X-1", sprk_clientid = Guid.NewGuid() }), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAliasThatWouldPassItsLength_IsRefused_NoEarlierNumberIsDropped()
    {
        _caller.Rows[$"sprk_ipfamilies({Family:D})"] = Numbered("ACME-P2026-0007", new string('A', 495));

        var result = await Renumber("sprk_ipfamily", Family, new { number = "ACME-P2026-0100" });

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task TheRenumber_IsAuditedByTheActingAdministrator_InTheLog_WithNoNumbers()
    {
        await Renumber("sprk_ipfamily", Family, new { number = "ACME-P2026-0100" });

        var line = _log.Lines.Should().ContainSingle(l => l.Contains("renumbered")).Subject;
        line.Should().Contain("[IP-ADMIN]").And.Contain(Admin.ToString()).And.Contain(Family.ToString());
        line.Should().NotContain("ACME-P2026");
    }

    // =====================================================================================================
    // 3. The HTTP surface
    // =====================================================================================================

    private static readonly (string Method, string Path)[] Routes =
    [
        ("PATCH", "filing-types/{0}"),
        ("GET", "numbering"),
        ("PUT", "numbering"),
        ("POST", "families/{0}/renumber"),
        ("POST", "rights/{0}/renumber"),
        ("POST", "renewals/{0}/true-outcome"),
        ("GET", "unfinished"),
    ];

    public static IEnumerable<object[]> AllRoutes() => Routes.Select(r => new object[] { r.Method, r.Path });

    private static HttpRequestMessage Request(string method, string path, bool withToken)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), "/api/ip/admin/" + string.Format(path, Right.ToString("D")))
        {
            Content = JsonContent.Create(new { sprk_ishidden = true, pattern = "{type}-{seq:4}", number = "X-1" }),
        };
        if (withToken)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        return request;
    }

    [Theory]
    [MemberData(nameof(AllRoutes))]
    public async Task EveryAdminRoute_WithoutAuthentication_Is401(string method, string path)
    {
        var response = await _factory.CreateClient().SendAsync(Request(method, path, withToken: false));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(AllRoutes))]
    public async Task EveryAdminRoute_ForAnAuthenticatedCallerWhoseRoleCannotBeEstablished_Is403_AndTheHandlerIsNotReached(string method, string path)
    {
        // The test host cannot reach Dataverse, so the caller's id and role cannot be read: the gate fails closed.
        var response = await _factory.CreateClient().SendAsync(Request(method, path, withToken: true));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errorCode").GetString().Should().Be(IpAdministratorAuthorizationFilter.AdministratorRequiredReasonCode);
    }

    [Theory]
    [MemberData(nameof(AllRoutes))]
    public async Task EveryAdminRoute_ForACallerWhoIsNotAnInternalUser_Is403_BeforeTheRoleIsAsked_AndNothingIsRead(string method, string path)
    {
        var user = new Mock<IDataverseUserClient>(MockBehavior.Strict);
        var application = new Mock<IGenericEntityService>(MockBehavior.Strict);
        _factory.ProbeSlot.Set(_probe);
        _factory.UserSlot.Set(user.Object);
        _factory.AppSlot.Set(application.Object);

        foreach (var kind in StatedCaller.RefusedKinds)
        {
            _factory.CallerKind = kind;
            await _factory.Caller.AssertRefusedAsync(await _factory.CreateClient().SendAsync(Request(method, path, withToken: true)), kind, uniformNotFound: false);
        }

        _probe.Asked.Should().Be(0);
        user.Invocations.Should().BeEmpty();
        application.Invocations.Should().BeEmpty();

        // The control: an internal user's same request comes to the role check, which refuses it with its own code.
        _factory.CallerKind = StepZeroCallerKind.FlagFalse;
        var response = await _factory.CreateClient().SendAsync(Request(method, path, withToken: true));
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString()
            .Should().Be(IpAdministratorAuthorizationFilter.AdministratorRequiredReasonCode);
        _probe.Asked.Should().Be(1);
    }

    [Fact]
    public void TheAdminRoutes_AreExactlyTheSeven_InTheAuthorizedGroup_AndNoneCreatesAFilingType()
    {
        var admin = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/ip/admin", StringComparison.Ordinal))
            .Select(e => (Method: e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(), Pattern: e.RoutePattern.RawText!, Endpoint: e))
            .ToList();

        admin.Select(a => $"{a.Method} {a.Pattern}").Should().BeEquivalentTo(
        [
            "PATCH /api/ip/admin/filing-types/{id:guid}",
            "GET /api/ip/admin/numbering",
            "PUT /api/ip/admin/numbering",
            "POST /api/ip/admin/families/{id:guid}/renumber",
            "POST /api/ip/admin/rights/{id:guid}/renumber",
            "POST /api/ip/admin/renewals/{id:guid}/true-outcome",
            "GET /api/ip/admin/unfinished",
        ]);
        admin.Should().OnlyContain(a => a.Endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any());
        admin.Where(a => a.Pattern.Contains("filing-types")).Select(a => a.Method).Should().ContainSingle().Which.Should().Be("PATCH", "a filing type is never created, replaced or deleted here");
    }

    // =====================================================================================================
    // Doubles
    // =====================================================================================================

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    /// <summary>WhoAmI over the caller's token: answers <see cref="Answer"/>.</summary>
    private sealed class WhoAmIProbe : CallerRecordAccessProbe
    {
        public WhoAmIProbe()
            : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
        {
        }

        public Guid? Answer { get; set; }

        /// <summary>How many times it was asked.</summary>
        public int Asked { get; private set; }

        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default)
        {
            Asked++;
            return Task.FromResult(Answer);
        }
    }

    /// <summary><c>roles</c>, interpreting the production filter: the role name AND the direct-assignment leg against <see cref="Holders"/>.</summary>
    private sealed class RoleDirectory : DataverseWebApiClient
    {
        public RoleDirectory()
            : base(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" })
                    .Build(),
                NullLogger<DataverseWebApiClient>.Instance,
                new NoCredential())
        {
        }

        public HashSet<Guid> Holders { get; } = [];
        public Exception? Failure { get; set; }
        public List<string> Queries { get; } = [];

        public override Task<List<T>> QueryAsync<T>(string entitySetName, string? filter = null, string? select = null,
            int? top = null, int? skip = null, CancellationToken cancellationToken = default)
        {
            entitySetName.Should().Be("roles");
            Queries.Add(filter!);
            if (Failure is { } failure)
                throw failure;

            var leg = Regex.Match(filter!, @"systemuserroles_association/any\(u:u/systemuserid eq ([0-9a-f-]{36})\)");
            var held = leg.Success && Holders.Contains(Guid.Parse(leg.Groups[1].Value));
            var rows = held ? new[] { new Dictionary<string, object?> { ["roleid"] = Guid.NewGuid() } } : [];
            return Task.FromResult(JsonSerializer.Deserialize<List<T>>(JsonSerializer.Serialize(rows))!);
        }
    }

    private sealed class NoCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new NotSupportedException("This double issues no HTTP.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new NotSupportedException("This double issues no HTTP.");
    }
}
