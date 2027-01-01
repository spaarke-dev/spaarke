// -----------------------------------------------------------------------------
// DataverseWebApiSecureRecordSetupTests.cs
//
// T256 (H7b) — the Web API shapes of SecureRecordSetupWebApi, the HTTP half of the production seam, against a
// hand-written HttpMessageHandler (never Mock<HttpMessageHandler>, ADR-038). Pinned here because they are the easy
// ones to get wrong and were verified live by unified-access-control-r2 (SECURE-PROJECT-ENVIRONMENT-SETUP.md §5.3–§5.5):
//   W1 RemovePrivilegeRole takes an ENTITY REFERENCE named Privilege (a GUID named PrivilegeId is an OData error).
//   W2 AddPrivilegesRole sends RolePrivilege entries at Depth Basic with the unit.
//   W3 RetrieveRolePrivilegesRole: depth by name, or by enum value.
//   W4 the sprk_noaccessentry probe selects exactly the BFF reader's columns; 400/404 = missing; 401/429 = faults.
//   W5 a create returns the id from OData-EntityId; none is a fault.
//   W6 an OData string literal doubles its quotes and is URL-escaped.
//   W7 list reads follow @odata.nextLink.
//   W8 a table's Read privileges: 404 = none; only PrivilegeType Read.
//   W9 a transport fault or a timeout is the seam's exception; the caller's cancellation propagates.
//   W10 a role read selects and carries its role template id (S8/S9 match System Administrator by it).
//   W36/W37 (S30) a table's ownership and privileges (absent table = null; only JSON true is a grantable depth), and
//   privileges by name through the In filter. Shaped after scripts/Set-ExternalCollaboratorRole.ps1, not verified live here.
//   W39 (S32) a profile's field permissions: every page, every column; a row without a grant value is a fault.
//   W40 (S32) the systemusers of an application id, disabled ones included, two at most.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;

public sealed class DataverseWebApiSecureRecordSetupTests
{
    private static readonly Uri EnvUri = new("https://spaarke-acme.crm.dynamics.com/");
    private static readonly Guid Role = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid Unit = Guid.Parse("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Privilege = Guid.Parse("33333333-0000-0000-0000-000000000003");

    [Fact]
    public async Task W1_RemovePrivilegeRole_SendsThePrivilegeEntityReference()
    {
        var http = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        await Api(http).RemovePrivilegeAsync(Role, Privilege, CancellationToken.None);

        var request = http.Requests.Single();
        request.Method.Should().Be(HttpMethod.Post);
        request.Uri.Should().EndWith($"/api/data/v9.2/roles({Role})/Microsoft.Dynamics.CRM.RemovePrivilegeRole");
        var body = JsonDocument.Parse(request.Body!).RootElement;
        body.TryGetProperty("PrivilegeId", out _).Should().BeFalse();
        var reference = body.GetProperty("Privilege");
        reference.GetProperty("@odata.type").GetString().Should().Be("Microsoft.Dynamics.CRM.privilege");
        reference.GetProperty("privilegeid").GetGuid().Should().Be(Privilege);
    }

    [Fact]
    public async Task W2_AddPrivilegesRole_SendsBasicRolePrivilegesWithTheUnit()
    {
        var http = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        await Api(http).AddBasicPrivilegesAsync(Role, Unit, [new SecureSetupPrivilege(Privilege, "prvReadsprk_Project")], CancellationToken.None);

        var request = http.Requests.Single();
        request.Uri.Should().EndWith($"/roles({Role})/Microsoft.Dynamics.CRM.AddPrivilegesRole");
        var entry = JsonDocument.Parse(request.Body!).RootElement.GetProperty("Privileges")[0];
        entry.GetProperty("@odata.type").GetString().Should().Be("Microsoft.Dynamics.CRM.RolePrivilege");
        entry.GetProperty("Depth").GetString().Should().Be("Basic");
        entry.GetProperty("PrivilegeId").GetGuid().Should().Be(Privilege);
        entry.GetProperty("PrivilegeName").GetString().Should().Be("prvReadsprk_Project");
        entry.GetProperty("BusinessUnitId").GetGuid().Should().Be(Unit);
        http.Requests.Should().NotContain(r => r.Uri.Contains("ReplacePrivilegesRole", StringComparison.Ordinal),
            "ReplacePrivilegesRole leaves the SharePoint four (guide §5.4)");
    }

    [Fact]
    public async Task W3_RetrieveRolePrivilegesRole_ReadsDepthByNameOrEnumValue()
    {
        var other = Guid.NewGuid();
        var http = new Recorder().Respond(_ => Json(new
        {
            RolePrivileges = new object[]
            {
                new { Depth = "Basic", PrivilegeId = Privilege, BusinessUnitId = Unit, PrivilegeName = "prvReadsprk_Project" },
                new { Depth = 3, PrivilegeId = other, BusinessUnitId = Unit, PrivilegeName = "prvReadSharePointData" },
            },
        }));

        var held = await Api(http).GetRolePrivilegesAsync(Role, CancellationToken.None);

        http.Requests.Single().Uri.Should().EndWith($"/RetrieveRolePrivilegesRole(RoleId=@p)?@p={Role}");
        held.Should().BeEquivalentTo(new[]
        {
            new SecureSetupHeldPrivilege(Privilege, "prvReadsprk_Project", "Basic"),
            new SecureSetupHeldPrivilege(other, "prvReadSharePointData", "Global"),
        });
    }

    [Fact]
    public async Task W4_NoAccessEntryProbe_SelectsTheBffReadersColumns_AndClassifiesTheAnswer()
    {
        var ok = new Recorder().Respond(_ => Json(new { value = Array.Empty<object>() }));
        (await Api(ok).ProbeNoAccessEntryAsync(CancellationToken.None)).Present.Should().BeTrue();
        Uri.UnescapeDataString(ok.Requests.Single().Uri).Should()
            .Contain($"/sprk_noaccessentries?$select={SecureRecordSetupWebApi.NoAccessEntryRowSelect}&$top=1");

        var missingColumn = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{\"error\":{\"message\":\"Could not find a property named 'sprk_subjectsystemuser'\"}}"),
        });
        var probe = await Api(missingColumn).ProbeNoAccessEntryAsync(CancellationToken.None);
        probe.Present.Should().BeFalse();
        probe.Detail.Should().Contain("sprk_subjectsystemuser");

        var missingTable = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") });
        (await Api(missingTable).ProbeNoAccessEntryAsync(CancellationToken.None)).Present.Should().BeFalse();

        var unauthorized = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        (await FluentActions.Awaiting(() => Api(unauthorized).ProbeNoAccessEntryAsync(CancellationToken.None))
            .Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Kind.Should().Be(SecureRecordSetupFaultKind.Auth);

        var throttled = new Recorder().Respond(_ => new HttpResponseMessage((HttpStatusCode)429));
        (await FluentActions.Awaiting(() => Api(throttled).ProbeNoAccessEntryAsync(CancellationToken.None))
            .Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Kind.Should().Be(SecureRecordSetupFaultKind.RateLimited);
    }

    [Fact]
    public async Task W5_Create_ReturnsTheIdFromODataEntityId_AndCreatesTheRoleInTheUnit()
    {
        var created = Guid.NewGuid();
        var http = new Recorder().Respond(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.NoContent);
            response.Headers.Add("OData-EntityId", $"{EnvUri}api/data/v9.2/roles({created})");
            return response;
        });

        var id = await Api(http).CreateRoleAsync(Unit, "Secure Record Owner", "d", CancellationToken.None);

        id.Should().Be(created);
        var body = JsonDocument.Parse(http.Requests.Single().Body!).RootElement;
        body.GetProperty("businessunitid@odata.bind").GetString().Should().Be($"/businessunits({Unit})",
            "the role is created IN the Secure Record unit (guide §5.2)");

        var noHeader = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        await FluentActions.Awaiting(() => Api(noHeader).CreateOwnerTeamAsync(Unit, "Secure Record Owners", "d", CancellationToken.None))
            .Should().ThrowAsync<SecureRecordSetupDataverseException>();
    }

    [Fact]
    public async Task W5b_CreateOwnerTeam_IsAnOwnerTeamInTheUnit()
    {
        var http = new Recorder().Respond(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.NoContent);
            response.Headers.Add("OData-EntityId", $"{EnvUri}api/data/v9.2/teams({Guid.NewGuid()})");
            return response;
        });

        await Api(http).CreateOwnerTeamAsync(Unit, "Secure Record Owners", "d", CancellationToken.None);

        var body = JsonDocument.Parse(http.Requests.Single().Body!).RootElement;
        body.GetProperty("teamtype").GetInt32().Should().Be(0);
        body.GetProperty("businessunitid@odata.bind").GetString().Should().Be($"/businessunits({Unit})");
    }

    [Fact]
    public async Task W6_NameFilters_DoubleQuotes_AndEscape()
    {
        var http = new Recorder().Respond(_ => Json(new { value = Array.Empty<object>() }));

        await Api(http).FindBusinessUnitsByNameAsync("O'Brien & Co", CancellationToken.None);

        var uri = http.Requests.Single().Uri;
        uri.Should().Contain("%26", "a literal '&' must not split the query string").And.Contain("$top=2");
        Uri.UnescapeDataString(uri).Should().Contain("name eq 'O''Brien & Co'", "an OData literal doubles its quotes");
    }

    [Fact]
    public async Task W7_ListReads_FollowNextLink()
    {
        var second = $"{EnvUri}api/data/v9.2/teams?$skiptoken=2";
        var http = new Recorder().Respond(request => request.RequestUri!.ToString().Contains("skiptoken", StringComparison.Ordinal)
            ? Json(new { value = new[] { new { teamid = Guid.NewGuid(), name = "b", _businessunitid_value = Unit, isdefault = true } } })
            : Json(new Dictionary<string, object>
            {
                ["value"] = new[] { new { teamid = Guid.NewGuid(), name = "a", _businessunitid_value = Unit, isdefault = true } },
                ["@odata.nextLink"] = second,
            }));

        var teams = await Api(http).FindDefaultTeamsAsync(null, CancellationToken.None);

        teams.Select(t => t.Name).Should().Equal("a", "b");
        http.Requests.Should().HaveCount(2);
        Uri.UnescapeDataString(http.Requests[0].Uri).Should().Contain("$filter=isdefault eq true");
    }

    [Fact]
    public async Task W39_AProfilesFieldPermissions_AreReadToTheLastPage_OnEveryColumn()
    {
        var second = $"{EnvUri}api/data/v9.2/fieldpermissions?$skiptoken=2";
        static object Row(string column) => new { entityname = "sprk_matter", attributelogicalname = column, canread = 4, cancreate = 0, canupdate = 0, canreadunmasked = 3 };
        var http = new Recorder().Respond(request => request.RequestUri!.ToString().Contains("skiptoken", StringComparison.Ordinal)
            ? Json(new { value = new[] { Row("b") } })
            : Json(new Dictionary<string, object> { ["value"] = new[] { Row("a") }, ["@odata.nextLink"] = second }));

        var permissions = await Api(http).ListProfileFieldPermissionsAsync(Role, CancellationToken.None);

        permissions.Should().Equal(
            new SecureSetupProfileFieldPermission("sprk_matter", "a", 4, 0, 0, 3),
            new SecureSetupProfileFieldPermission("sprk_matter", "b", 4, 0, 0, 3));
        Uri.UnescapeDataString(http.Requests[0].Uri).Should().Contain($"$filter=_fieldsecurityprofileid_value eq {Role}")
            .And.Contain("canreadunmasked").And.NotContain("attributelogicalname eq");
    }

    [Theory]
    [InlineData("canread")]
    [InlineData("cancreate")]
    [InlineData("canupdate")]
    [InlineData("canreadunmasked")]
    public async Task W39b_AFieldPermissionWithoutAGrantValue_IsAFault_NeverNotAllowed(string missing)
    {
        var row = new Dictionary<string, object?>
        {
            ["entityname"] = "sprk_matter",
            ["attributelogicalname"] = "a",
            ["canread"] = 4,
            ["cancreate"] = 0,
            ["canupdate"] = 0,
            ["canreadunmasked"] = 0,
        };
        row[missing] = null;
        var http = new Recorder().Respond(_ => Json(new { value = new[] { row } }));

        var read = () => Api(http).ListProfileFieldPermissionsAsync(Role, CancellationToken.None);

        (await read.Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Message.Should().Contain(missing);
    }

    [Theory]
    [InlineData("canread")]
    [InlineData("cancreate")]
    [InlineData("canupdate")]
    public async Task W39c_AColumnsFieldPermissionWithoutAGrantValue_IsAFault_NeverNotAllowed(string missing)
    {
        var row = new Dictionary<string, object?>
        {
            ["_fieldsecurityprofileid_value"] = Role,
            ["entityname"] = "sprk_matter",
            ["canread"] = 4,
            ["cancreate"] = 0,
            ["canupdate"] = 0,
        };
        (await Api(new Recorder().Respond(_ => Json(new { value = new[] { row } }))).ListFieldPermissionsAsync("sprk_a", CancellationToken.None))
            .Should().Equal(new SecureSetupFieldPermission(Role, "sprk_matter", 4, 0, 0));
        row[missing] = null;

        var read = () => Api(new Recorder().Respond(_ => Json(new { value = new[] { row } }))).ListFieldPermissionsAsync("sprk_a", CancellationToken.None);

        (await read.Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Message.Should().Contain(missing);
    }

    [Fact]
    public async Task W40_ApplicationUsers_AreFoundByApplicationId_AndTwoAreReturned()
    {
        var applicationId = Guid.NewGuid();
        var users = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var http = new Recorder().Respond(_ => Json(new { value = users.Select(u => new { systemuserid = u }).ToArray() }));

        (await Api(http).FindApplicationUsersAsync(applicationId, CancellationToken.None)).Should().Equal(users);

        Uri.UnescapeDataString(http.Requests.Single().Uri).Should().Contain($"systemusers?$filter=applicationid eq {applicationId}")
            .And.Contain("$top=2").And.NotContain("isdisabled");
    }

    [Theory]
    [InlineData("https://attacker.example.com/api/data/v9.2/teams?$skiptoken=2")]
    [InlineData("http://spaarke-acme.crm.dynamics.com/api/data/v9.2/teams?$skiptoken=2")]
    [InlineData("https://spaarke-acme.crm.dynamics.com:8443/api/data/v9.2/teams?$skiptoken=2")]
    [InlineData("/api/data/v9.2/teams?$skiptoken=2")]
    public async Task W7b_ANextLinkOffTheEnvironmentsHost_IsNotFollowed_AndTheReadFails(string link)
    {
        // S31 (condition 8): following it would carry the bearer token to another host; a partial answer is never returned.
        var http = new Recorder().Respond(_ => Json(new Dictionary<string, object>
        {
            ["value"] = new[] { new { teamid = Guid.NewGuid(), name = "a", _businessunitid_value = Unit, isdefault = false, teamtype = 0 } },
            ["@odata.nextLink"] = link,
        }));

        var read = () => Api(http).FindTeamsByNameAsync("a", CancellationToken.None);

        (await read.Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Message.Should().Contain("not on the environment's host");
        http.Requests.Should().ContainSingle("the link is never requested");
    }

    [Fact]
    public async Task W7c_AFailedSecondPage_FailsTheRead_NeverAPartialAnswer()
    {
        var second = $"{EnvUri}api/data/v9.2/teams?$skiptoken=2";
        var http = new Recorder().Respond(request => request.RequestUri!.ToString().Contains("skiptoken", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Json(new Dictionary<string, object>
            {
                ["value"] = new[] { new { teamid = Guid.NewGuid(), name = "a", _businessunitid_value = Unit, isdefault = false, teamtype = 0 } },
                ["@odata.nextLink"] = second,
            }));

        var read = () => Api(http).FindTeamsByNameAsync("a", CancellationToken.None);

        await read.Should().ThrowAsync<SecureRecordSetupDataverseException>();
        http.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task W10_TeamRoles_SelectAndCarryTheRoleTemplateId()
    {
        var team = Guid.NewGuid();
        var template = SecureRecordSetupProcedure.SystemAdministratorRoleTemplateId;
        var http = new Recorder().Respond(_ => Json(new
        {
            value = new object[]
            {
                new { roleid = Role, name = "Platform Administrator", _businessunitid_value = Unit, _parentrootroleid_value = Role, _roletemplateid_value = template },
                new { roleid = Guid.NewGuid(), name = "System Administrator", _businessunitid_value = Unit },
            },
        }));

        var roles = await Api(http).ListTeamRolesAsync(team, CancellationToken.None);

        Uri.UnescapeDataString(http.Requests.Single().Uri).Should().Contain($"teams({team})/teamroles_association")
            .And.Contain("_roletemplateid_value");
        roles.Select(r => r.RoleTemplateId).Should().Equal(template, null);
    }

    [Fact]
    public async Task W10b_TeamProfiles_ReadTheTeamsFieldSecurityProfiles()
    {
        // Task 267 S24: the ontology writer unit's default team must be in no field-security profile.
        var team = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var http = new Recorder().Respond(_ => Json(new { value = new object[] { new { fieldsecurityprofileid = profile } } }));

        var profiles = await Api(http).ListTeamProfilesAsync(team, CancellationToken.None);

        Uri.UnescapeDataString(http.Requests.Single().Uri).Should()
            .Contain($"teams({team})/teamprofiles_association?$select=fieldsecurityprofileid");
        http.Requests.Single().Method.Should().Be(HttpMethod.Get);
        profiles.Should().Equal(profile);
    }

    [Fact]
    public async Task W11_OntologyServiceRole_ReadsEveryCopy_ItsUsersWithApplicationId_AndTheUsersRoles()
    {
        var user = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var http = new Recorder().Respond(request =>
        {
            var uri = Uri.UnescapeDataString(request.RequestUri!.ToString());
            return uri.Contains("systemuserroles_association", StringComparison.Ordinal) && uri.Contains("roles(", StringComparison.Ordinal)
                    && uri.Contains("/systemuserroles_association?$select=systemuserid", StringComparison.Ordinal)
                ? Json(new { value = new object[] { new { systemuserid = user, applicationid = appId }, new { systemuserid = Guid.NewGuid(), applicationid = (Guid?)null } } })
                : Json(new { value = new object[] { new { roleid = Role, name = "Spaarke Ontology Service", _businessunitid_value = Unit, _parentrootroleid_value = Role } } });
        });
        var api = Api(http);

        var copies = await api.FindRoleCopiesAsync("Spaarke Ontology Service", CancellationToken.None);
        var holders = await api.ListRoleUsersAsync(Role, CancellationToken.None);
        var userRoles = await api.ListUserRolesAsync(user, CancellationToken.None);

        copies.Should().ContainSingle().Which.Id.Should().Be(Role);
        Uri.UnescapeDataString(http.Requests[0].Uri).Should().Contain("roles?$filter=name eq 'Spaarke Ontology Service'")
            .And.NotContain("_businessunitid_value eq", "every copy, in every unit");
        holders.Select(h => h.ApplicationId).Should().Equal(appId, null);
        Uri.UnescapeDataString(http.Requests[1].Uri).Should().Contain($"roles({Role})/systemuserroles_association?$select=systemuserid,applicationid");
        Uri.UnescapeDataString(http.Requests[2].Uri).Should().Contain($"systemusers({user})/systemuserroles_association");
        userRoles.Should().ContainSingle().Which.Id.Should().Be(Role);
    }

    [Fact]
    public async Task W12_AssociateUserRole_PostsTheRoleReferenceToTheUsersRoleAssociation()
    {
        var user = Guid.NewGuid();
        var http = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        await Api(http).AssociateUserRoleAsync(user, Role, CancellationToken.None);

        var request = http.Requests.Single();
        request.Method.Should().Be(HttpMethod.Post);
        request.Uri.Should().EndWith($"/api/data/v9.2/systemusers({user})/systemuserroles_association/$ref");
        JsonDocument.Parse(request.Body!).RootElement.GetProperty("@odata.id").GetString()
            .Should().EndWith($"/api/data/v9.2/roles({Role})");
    }

    [Fact]
    public async Task W8_ReadPrivileges_AbsentTableIsEmpty_AndOnlyReadIsReturned()
    {
        var absent = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        (await Api(absent).GetReadPrivilegesAsync("sprk_nope", CancellationToken.None)).Should().BeEmpty();

        var http = new Recorder().Respond(_ => Json(new
        {
            value = new object[]
            {
                new { PrivilegeId = Privilege, Name = "prvReadsprk_Project", PrivilegeType = "Read" },
                new { PrivilegeId = Guid.NewGuid(), Name = "prvWritesprk_Project", PrivilegeType = "Write" },
            },
        }));
        (await Api(http).GetReadPrivilegesAsync("sprk_project", CancellationToken.None))
            .Should().Equal(new SecureSetupPrivilege(Privilege, "prvReadsprk_Project"));
        http.Requests.Single().Uri.Should().EndWith("/EntityDefinitions(LogicalName='sprk_project')/Privileges");
    }

    [Fact]
    public async Task W9_TransportFaultAndTimeout_AreSeamFaults_CancellationPropagates()
    {
        var broken = new Recorder().Respond(_ => throw new HttpRequestException("reset"));
        (await FluentActions.Awaiting(() => Api(broken).ReadShareToPreviousOwnerOnAssignAsync(CancellationToken.None))
            .Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Kind.Should().Be(SecureRecordSetupFaultKind.Other);

        var timeout = new Recorder().Respond(_ => throw new TaskCanceledException("timeout"));
        await FluentActions.Awaiting(() => Api(timeout).ReadShareToPreviousOwnerOnAssignAsync(CancellationToken.None))
            .Should().ThrowAsync<SecureRecordSetupDataverseException>();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = new Recorder().Respond(_ => throw new TaskCanceledException("cancelled"));
        await FluentActions.Awaiting(() => Api(cancelled).ReadShareToPreviousOwnerOnAssignAsync(cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task SetColumnFalse_PatchesWithIfMatchAny()
    {
        var http = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var row = Guid.NewGuid();

        await Api(http).SetColumnFalseAsync(new SecureSetupTableIdentity("sprk_project", "sprk_projects", "sprk_projectid"), row,
            "sprk_issecure", CancellationToken.None);

        var request = http.Requests.Single();
        request.Method.Should().Be(HttpMethod.Patch);
        request.Uri.Should().EndWith($"/sprk_projects({row})");
        request.IfMatch.Should().Be("*", "never an upsert");
        JsonDocument.Parse(request.Body!).RootElement.GetProperty("sprk_issecure").GetBoolean().Should().BeFalse();
    }

    // ------------------------------------------------------------ T259: §6 T1/T3 reads

    [Fact]
    public async Task W10_GetBusinessUnit_ReadsItsParent_And404IsNone()
    {
        var parent = Guid.NewGuid();
        var http = new Recorder().Respond(_ => Json(new Dictionary<string, object>
        {
            ["businessunitid"] = Unit.ToString(),
            ["name"] = "Acme Corporation",
            ["_parentbusinessunitid_value"] = parent.ToString(),
        }));

        var unit = await Api(http).GetBusinessUnitAsync(Unit, CancellationToken.None);

        unit.Should().Be(new SecureSetupBusinessUnit(Unit, "Acme Corporation", parent));
        http.Requests.Single().Uri.Should().EndWith(
            $"/api/data/v9.2/businessunits({Unit})?$select=businessunitid,name,_parentbusinessunitid_value");

        var missing = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        (await Api(missing).GetBusinessUnitAsync(Unit, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task W11_GetUserBusinessUnit_ReadsTheLookup_404IsNone_AndAFaultIsTheSeamException()
    {
        var user = Guid.NewGuid();
        var http = new Recorder().Respond(_ => Json(new Dictionary<string, object> { ["_businessunitid_value"] = Unit.ToString() }));

        (await Api(http).GetUserBusinessUnitAsync(user, CancellationToken.None)).Should().Be(Unit);
        http.Requests.Single().Uri.Should().EndWith($"/api/data/v9.2/systemusers({user})?$select=_businessunitid_value");

        var missing = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        (await Api(missing).GetUserBusinessUnitAsync(user, CancellationToken.None)).Should().BeNull();

        var denied = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        var act = () => Api(denied).GetUserBusinessUnitAsync(user, CancellationToken.None);
        (await act.Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Kind.Should().Be(SecureRecordSetupFaultKind.Auth);
    }

    [Fact]
    public async Task W12_IsAttributeSecured_404IsAbsent_AndEveryOtherFaultThrows()
    {
        var absent = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        (await Api(absent).IsAttributeSecuredAsync("contact", "sprk_externalinvitecodehash", CancellationToken.None)).Should().BeNull();
        absent.Requests.Single().Uri.Should().EndWith(
            "/EntityDefinitions(LogicalName='contact')/Attributes(LogicalName='sprk_externalinvitecodehash')?$select=IsSecured");

        var secured = new Recorder().Respond(_ => Json(new Dictionary<string, object> { ["IsSecured"] = true }));
        (await Api(secured).IsAttributeSecuredAsync("contact", "sprk_externalinvitecodehash", CancellationToken.None)).Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, SecureRecordSetupFaultKind.Auth)]
    [InlineData(HttpStatusCode.InternalServerError, SecureRecordSetupFaultKind.Other)]
    [InlineData(HttpStatusCode.ServiceUnavailable, SecureRecordSetupFaultKind.Other)]
    public async Task W12b_IsAttributeSecured_NonSuccessOtherThan404_Throws_NeverAbsent(HttpStatusCode status, SecureRecordSetupFaultKind kind)
    {
        var http = new Recorder().Respond(_ => new HttpResponseMessage(status));

        var act = () => Api(http).IsAttributeSecuredAsync("contact", "sprk_externalinvitecodehash", CancellationToken.None);

        (await act.Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Kind.Should().Be(kind);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task W13_GetAttributeExposure_ReadsTheManagedPropertyValues(bool audit, bool find)
    {
        var http = new Recorder().Respond(_ => Json(new Dictionary<string, object>
        {
            ["IsAuditEnabled"] = new Dictionary<string, object> { ["Value"] = audit, ["CanBeChanged"] = true, ["ManagedPropertyLogicalName"] = "canmodifyauditsettings" },
            ["IsValidForAdvancedFind"] = new Dictionary<string, object> { ["Value"] = find, ["CanBeChanged"] = true, ["ManagedPropertyLogicalName"] = "canmodifysearchsettings" },
        }));

        var exposure = await Api(http).GetAttributeExposureAsync("contact", "sprk_externalinvitecodehash", CancellationToken.None);

        exposure.Should().Be(new SecureSetupAttributeExposure(audit, find));
        http.Requests.Single().Uri.Should().EndWith(
            "/EntityDefinitions(LogicalName='contact')/Attributes(LogicalName='sprk_externalinvitecodehash')?$select=IsAuditEnabled,IsValidForAdvancedFind");
        http.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task W13b_GetAttributeExposure_404IsAbsent()
    {
        var absent = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        (await Api(absent).GetAttributeExposureAsync("contact", "sprk_externalinvitecodehash", CancellationToken.None)).Should().BeNull();
    }

    [Theory]
    [InlineData("{}")]                                                                                                  // neither property
    [InlineData("""{"IsAuditEnabled":{"Value":false},"IsValidForAdvancedFind":null}""")]                               // one null
    [InlineData("""{"IsAuditEnabled":false,"IsValidForAdvancedFind":false}""")]                                        // not managed properties
    [InlineData("""{"IsAuditEnabled":{"Value":"false"},"IsValidForAdvancedFind":{"Value":false}}""")]                  // not a boolean
    public async Task W13c_GetAttributeExposure_AnUnreadableValue_Throws_NeverReadAsOff(string body)
    {
        var http = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        });

        var act = () => Api(http).GetAttributeExposureAsync("contact", "sprk_externalinvitecodehash", CancellationToken.None);

        (await act.Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Message.Should().Contain("no readable");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, SecureRecordSetupFaultKind.Auth)]
    [InlineData(HttpStatusCode.ServiceUnavailable, SecureRecordSetupFaultKind.Other)]
    public async Task W13d_GetAttributeExposure_NonSuccessOtherThan404_Throws_NeverAbsent(HttpStatusCode status, SecureRecordSetupFaultKind kind)
    {
        var http = new Recorder().Respond(_ => new HttpResponseMessage(status));

        var act = () => Api(http).GetAttributeExposureAsync("contact", "sprk_externalinvitecodehash", CancellationToken.None);

        (await act.Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Kind.Should().Be(kind);
    }

    // ------------------------------------------------------------ #2429 (H7c) — the customer owner teams' reads and writes

    [Fact]
    public async Task W30_FindTeamsByName_FiltersOnTheEscapedName_AndAMissingTeamTypeIsNeverAnOwnerTeam()
    {
        var owner = Guid.NewGuid();
        var untyped = Guid.NewGuid();
        var http = new Recorder().Respond(_ => Json(new
        {
            value = new object[]
            {
                new { teamid = owner, name = "O'Brien Owners", teamtype = 0, isdefault = false, _businessunitid_value = Unit },
                new { teamid = untyped, name = "O'Brien Owners", isdefault = false, _businessunitid_value = Unit },
            },
        }));

        var teams = await Api(http).FindTeamsByNameAsync("O'Brien Owners", CancellationToken.None);

        var uri = Uri.UnescapeDataString(http.Requests.Single().Uri);
        uri.Should().Contain("/teams?$filter=name eq 'O''Brien Owners'").And.Contain("teamtype").And.Contain("_businessunitid_value");
        teams.Should().Equal(
            new SecureSetupTypedTeam(owner, "O'Brien Owners", Unit, false, 0),
            new SecureSetupTypedTeam(untyped, "O'Brien Owners", Unit, false, -1));
    }

    [Fact]
    public async Task W30b_EveryUnit_AndRoleCopies_FilterOnTheirParent()
    {
        var units = new Recorder().Respond(_ => Json(new
        {
            value = new object[]
            {
                new { businessunitid = Unit, name = "Acme", _parentbusinessunitid_value = (Guid?)Role },
                new { businessunitid = Role, name = "root", _parentbusinessunitid_value = (Guid?)null },
            },
        }));
        (await Api(units).ListBusinessUnitsAsync(CancellationToken.None))
            .Should().Equal(new SecureSetupBusinessUnit(Unit, "Acme", Role), new SecureSetupBusinessUnit(Role, "root", null));
        Uri.UnescapeDataString(units.Requests.Single().Uri)
            .Should().Contain("/businessunits?$select=businessunitid,name,_parentbusinessunitid_value").And.NotContain("$filter");

        var copy = Guid.NewGuid();
        var roles = new Recorder().Respond(_ => Json(new
        {
            value = new object[] { new { roleid = copy, name = "Restricted Content Owner", _businessunitid_value = Unit, _parentrootroleid_value = Role } },
        }));
        (await Api(roles).ListRoleCopiesAsync(Role, CancellationToken.None)).Single().Id.Should().Be(copy);
        Uri.UnescapeDataString(roles.Requests.Single().Uri).Should().Contain($"/roles?$filter=_parentrootroleid_value eq {Role}");
    }

    [Fact]
    public async Task W30c_RemoveMembersTeam_SendsSystemUserReferences()
    {
        var team = Guid.NewGuid();
        var user = Guid.NewGuid();
        var http = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        await Api(http).RemoveTeamMembersAsync(team, [user], CancellationToken.None);

        var request = http.Requests.Single();
        request.Method.Should().Be(HttpMethod.Post);
        request.Uri.Should().EndWith($"/teams({team})/Microsoft.Dynamics.CRM.RemoveMembersTeam");
        var member = JsonDocument.Parse(request.Body!).RootElement.GetProperty("Members").EnumerateArray().Single();
        member.GetProperty("@odata.type").GetString().Should().Be("Microsoft.Dynamics.CRM.systemuser");
        member.GetProperty("systemuserid").GetGuid().Should().Be(user);
    }

    [Fact]
    public async Task W31_FindAllBusinessUnitsByName_FiltersOnTheEscapedName_AndReturnsEveryMatch()
    {
        var other = Guid.NewGuid();
        var http = new Recorder().Respond(_ => Json(new
        {
            value = new object[]
            {
                new { businessunitid = Unit, name = "O'Brien", _parentbusinessunitid_value = Role, isdisabled = false },
                new { businessunitid = other, name = "O'BRIEN", _parentbusinessunitid_value = Role, isdisabled = true },
            },
        }));

        var units = await Api(http).FindAllBusinessUnitsByNameAsync("O'Brien", CancellationToken.None);

        Uri.UnescapeDataString(http.Requests.Single().Uri).Should().Contain("/businessunits?$filter=name eq 'O''Brien'").And.Contain("isdisabled");
        units.Select(u => (u.Id, u.IsDisabled)).Should().Equal((Unit, false), (other, true));
    }

    [Fact]
    public async Task W32_RoleTeamsInheritanceAndUserHomes_ReadTheRolesAssociations()
    {
        var team = Guid.NewGuid();
        var teams = new Recorder().Respond(_ => Json(new
        {
            value = new object[] { new { teamid = team, name = "Billing Admins", _businessunitid_value = Unit, isdefault = false } },
        }));
        (await Api(teams).ListRoleTeamsAsync(Role, CancellationToken.None)).Should().Equal(new SecureSetupTeam(team, "Billing Admins", Unit, false));
        Uri.UnescapeDataString(teams.Requests.Single().Uri).Should().Contain($"/roles({Role})/teamroles_association?$select=teamid,name,_businessunitid_value,isdefault");

        var copy = Guid.NewGuid();
        var inheritance = new Recorder().Respond(_ => Json(new
        {
            value = new object[]
            {
                new Dictionary<string, object?> { ["roleid"] = Role, ["isinherited"] = 0, ["_businessunitid_value"] = Unit },
                new Dictionary<string, object?> { ["roleid"] = copy, ["_businessunitid_value"] = Unit },
            },
        }));
        (await Api(inheritance).ListRoleInheritanceAsync(Role, CancellationToken.None)).Should().Equal(
            new SecureSetupRoleInheritance(Role, Unit, 0), new SecureSetupRoleInheritance(copy, Unit, null));
        Uri.UnescapeDataString(inheritance.Requests.Single().Uri)
            .Should().Contain($"/roles?$filter=roleid eq {Role} or _parentrootroleid_value eq {Role}&$select=roleid,isinherited,_businessunitid_value");

        var user = Guid.NewGuid();
        var homes = new Recorder().Respond(_ => Json(new
        {
            value = new object[] { new { systemuserid = user, _businessunitid_value = Unit } },
        }));
        (await Api(homes).ListRoleUserHomesAsync(Role, CancellationToken.None)).Should().Equal(new SecureSetupRoleHolder(user, Unit));
        Uri.UnescapeDataString(homes.Requests.Single().Uri).Should().Contain($"/roles({Role})/systemuserroles_association?$select=systemuserid,_businessunitid_value");
    }

    [Fact]
    public async Task W33_RetrieveUserPrivileges_ReturnsThePrivilegeNames_AndAResponseWithoutTheArrayIsAFault()
    {
        var user = Guid.NewGuid();
        var http = new Recorder().Respond(_ => Json(new
        {
            RolePrivileges = new object[]
            {
                new { PrivilegeName = "prvWritesprk_ruleset", Depth = "Deep" },
                new { PrivilegeName = "prvReadsprk_Policy", Depth = "Basic" },
            },
        }));

        (await Api(http).GetUserPrivilegeNamesAsync(user, CancellationToken.None)).Should().Equal("prvWritesprk_ruleset", "prvReadsprk_Policy");
        http.Requests.Single().Uri.Should().EndWith($"/systemusers({user})/Microsoft.Dynamics.CRM.RetrieveUserPrivileges()");

        var empty = new Recorder().Respond(_ => Json(new { other = 1 }));
        var act = () => Api(empty).GetUserPrivilegeNamesAsync(user, CancellationToken.None);
        await act.Should().ThrowAsync<SecureRecordSetupDataverseException>("no privileges read is never 'holds nothing'");
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(2, false)]
    public async Task W34_ReadOrganizationSettings_RequiresExactlyOneRow(int rows, bool ok)
    {
        var org = Guid.NewGuid();
        var http = new Recorder().Respond(_ => Json(new
        {
            value = Enumerable.Range(0, rows).Select(_ => new { organizationid = org, name = "acme", orgdborgsettings = "<OrgSettings />" }).ToArray(),
        }));

        var act = () => Api(http).ReadOrganizationSettingsAsync(CancellationToken.None);

        if (ok)
        {
            (await act()).Should().Be(new SecureSetupOrganizationSettings(org, "acme", "<OrgSettings />"));
            Uri.UnescapeDataString(http.Requests.Single().Uri).Should().Contain("/organizations?$select=organizationid,name,orgdborgsettings");
        }
        else
        {
            await act.Should().ThrowAsync<SecureRecordSetupDataverseException>();
        }
    }

    [Fact]
    public async Task W35_TheRoleAndOrgWrites_CreateWithIsInherited_PatchWithIfMatchAny_AndAddPrivilegesAtTheGivenDepth()
    {
        var created = Guid.NewGuid();
        var http = new Recorder().Respond(request =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.NoContent);
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/roles", StringComparison.Ordinal))
            {
                response.Headers.Add("OData-EntityId", $"{EnvUri}api/data/v9.2/roles({created})");
            }
            return response;
        });
        var org = Guid.NewGuid();
        var api = Api(http);

        (await api.CreateRoleWithIsInheritedAsync(Unit, "Billing Rule Reader", "d", 0, CancellationToken.None)).Should().Be(created);
        await api.SetRoleIsInheritedAsync(Role, 0, CancellationToken.None);
        await api.WriteOrgDbOrgSettingsAsync(org, "<OrgSettings><EnableOwnershipAcrossBusinessUnits>true</EnableOwnershipAcrossBusinessUnits></OrgSettings>", CancellationToken.None);
        await api.AddPrivilegesAsync(Role, Unit, [new SecureSetupPrivilege(Privilege, "prvReadsprk_Policy")], "Deep", CancellationToken.None);

        var create = JsonDocument.Parse(http.Requests[0].Body!).RootElement;
        create.GetProperty("isinherited").GetInt32().Should().Be(0);
        create.GetProperty("businessunitid@odata.bind").GetString().Should().Be($"/businessunits({Unit})");
        http.Requests[1].Method.Should().Be(HttpMethod.Patch);
        http.Requests[1].Uri.Should().EndWith($"/roles({Role})");
        http.Requests[1].IfMatch.Should().Be("*", "never an upsert");
        JsonDocument.Parse(http.Requests[1].Body!).RootElement.GetProperty("isinherited").GetInt32().Should().Be(0);
        http.Requests[2].Method.Should().Be(HttpMethod.Patch);
        http.Requests[2].Uri.Should().EndWith($"/organizations({org})");
        http.Requests[2].IfMatch.Should().Be("*", "never an upsert");
        var orgBody = JsonDocument.Parse(http.Requests[2].Body!).RootElement;
        orgBody.EnumerateObject().Select(p => p.Name).Should().Equal("orgdborgsettings");
        JsonDocument.Parse(http.Requests[3].Body!).RootElement.GetProperty("Privileges")[0].GetProperty("Depth").GetString().Should().Be("Deep");
    }

    [Fact]
    public async Task W36_TableMetadata_AbsentTableIsNull_ElseOwnershipAndEveryPrivilegeWithItsDepths()
    {
        var absent = new Recorder().Respond(_ => Json(new { value = Array.Empty<object>() }));
        (await Api(absent).GetTableMetadataAsync("sprk_procedure", CancellationToken.None)).Should().BeNull();
        absent.Requests.Should().ContainSingle("an absent table reads no privileges");
        Uri.UnescapeDataString(absent.Requests[0].Uri).Should()
            .Contain("EntityDefinitions?$select=LogicalName,OwnershipType&$filter=LogicalName eq 'sprk_procedure'");

        var http = new Recorder().Respond(request => request.RequestUri!.AbsoluteUri.Contains("/Privileges", StringComparison.Ordinal)
            ? Json(new
            {
                value = new object[]
                {
                    new { PrivilegeId = Privilege, Name = "prvReadsprk_Matter", PrivilegeType = "Read", CanBeBasic = true, CanBeLocal = true, CanBeDeep = true, CanBeGlobal = true },
                    new { PrivilegeId = Role, Name = "prvSharesprk_Matter", PrivilegeType = "Share", CanBeBasic = "true", CanBeLocal = false },
                },
            })
            : Json(new { value = new object[] { new { LogicalName = "sprk_matter", OwnershipType = "UserOwned" } } }));

        var metadata = (await Api(http).GetTableMetadataAsync("sprk_matter", CancellationToken.None))!;

        metadata.OwnershipType.Should().Be("UserOwned");
        metadata.Privileges.Should().Equal(
            new SecureSetupPrivilegeDefinition(Privilege, "prvReadsprk_Matter", "Read", true, true, true, true),
            new SecureSetupPrivilegeDefinition(Role, "prvSharesprk_Matter", "Share", false, false, false, false));
        http.Requests[1].Uri.Should().EndWith("/EntityDefinitions(LogicalName='sprk_matter')/Privileges");
        http.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task W37_PrivilegesByName_UseTheInFilter_WithEscapedNames()
    {
        var http = new Recorder().Respond(_ => Json(new
        {
            value = new object[] { new { privilegeid = Privilege, name = "prvReadUser", canbebasic = false, canbelocal = true, canbedeep = true, canbeglobal = true } },
        }));

        var found = await Api(http).FindPrivilegesByNameAsync(["prvReadUser", "prvO'Brien"], CancellationToken.None);

        found.Should().Equal(new SecureSetupPrivilegeDefinition(Privilege, "prvReadUser", string.Empty, false, true, true, true));
        Uri.UnescapeDataString(http.Requests.Single().Uri).Should().Contain(
            "privileges?$select=privilegeid,name,canbebasic,canbelocal,canbedeep,canbeglobal" +
            "&$filter=Microsoft.Dynamics.CRM.In(PropertyName='name',PropertyValues=['prvReadUser','prvO''Brien'])");

        var none = new Recorder();
        (await Api(none).FindPrivilegesByNameAsync([], CancellationToken.None)).Should().BeEmpty();
        none.Requests.Should().BeEmpty("no names, no request");
    }

    [Fact]
    public async Task W38_ErrorAndFaultText_CopiedIntoDiagnostics_NamesNoId()
    {
        // H1: Dataverse error text and a transport fault's path are copied into the run's diagnostics and logs; a GUID in
        // them (e.g. "systemuser With Id = … Does Not Exist", or /systemusers(…)/) becomes {id}.
        var user = Guid.Parse("44444444-0000-0000-0000-000000000004");
        var upper = user.ToString().ToUpperInvariant();

        var dataverseError = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent($"{{\"error\":{{\"message\":\"systemuser With Id = {upper} Does Not Exist\"}}}}"),
        });
        var detail = (await Api(dataverseError).ProbeNoAccessEntryAsync(CancellationToken.None)).Detail;
        detail.Should().Contain("systemuser With Id = {id} Does Not Exist").And.NotContainEquivalentOf(upper);

        var transport = new Recorder().Respond(_ => throw new HttpRequestException($"reset while sending for {user}"));
        var fault = (await FluentActions.Awaiting(() => Api(transport).AssociateUserRoleAsync(user, Role, CancellationToken.None))
            .Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which;
        fault.Message.Should().Contain("/systemusers({id})/").And.Contain("reset while sending for {id}").And.NotContain(user.ToString());

        // A GUID straddling the 300-character cut: redacted before the text is cut, so no fragment of it survives.
        var straddling = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent($"{{\"error\":{{\"message\":\"{new string('x', 280)} {upper} tail\"}}}}"),
        });
        (await Api(straddling).ProbeNoAccessEntryAsync(CancellationToken.None)).Detail.Should().Contain("{id}").And.NotContain("44444444");
        var straddlingBody = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent($"{new string('x', 280)} {upper} tail"),
        });
        (await Api(straddlingBody).ProbeNoAccessEntryAsync(CancellationToken.None)).Detail.Should().Contain("{id}").And.NotContain("44444444");

        var notJson = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html/>") });
        (await FluentActions.Awaiting(() => Api(notJson).GetUserBusinessUnitAsync(user, CancellationToken.None))
            .Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Message.Should().NotContain(user.ToString());
    }

    // ------------------------------------------------------------ P3 (H11c) reads

    [Fact]
    public async Task P3_GetRole_ReadsTheRoleById_AndANotFoundIsNull()
    {
        var http = new Recorder().Respond(_ => Json(new
        {
            roleid = Role,
            name = "Spaarke Billing Administrator",
            _businessunitid_value = Unit,
            _parentrootroleid_value = Role,
        }));

        var role = await Api(http).GetRoleAsync(Role, CancellationToken.None);

        role.Should().Be(new SecureSetupRole(Role, "Spaarke Billing Administrator", Unit, Role, null));
        var request = http.Requests.Single();
        request.Method.Should().Be(HttpMethod.Get);
        Uri.UnescapeDataString(request.Uri).Should().EndWith(
            $"/roles({Role})?$select=roleid,name,_businessunitid_value,_parentrootroleid_value,_roletemplateid_value");

        (await Api(new Recorder()).GetRoleAsync(Role, CancellationToken.None)).Should().BeNull("404 = no such role");
    }

    [Fact]
    public async Task P3_ListGroupTeams_FiltersOnTypes2And3_AndReadsTheType()
    {
        var team = Guid.NewGuid();
        var http = new Recorder().Respond(_ => Json(new
        {
            value = new[] { new { teamid = team, name = "Finance", teamtype = 2, isdefault = false, _businessunitid_value = Unit } },
        }));

        var teams = await Api(http).ListGroupTeamsAsync(CancellationToken.None);

        teams.Should().Equal(new SecureSetupTypedTeam(team, "Finance", Unit, false, 2));
        Uri.UnescapeDataString(http.Requests.Single().Uri).Should().Contain("teams?$filter=teamtype eq 2 or teamtype eq 3");
    }

    [Fact]
    public async Task P3_ListPrivilegeRoleHolders_ReadsTheRoleIds_Distinct()
    {
        var other = Guid.NewGuid();
        var http = new Recorder().Respond(_ => Json(new { value = new[] { new { roleid = Role }, new { roleid = other }, new { roleid = Role } } }));

        var holders = await Api(http).ListPrivilegeRoleHoldersAsync(Privilege, CancellationToken.None);

        holders.Should().Equal(Role, other);
        Uri.UnescapeDataString(http.Requests.Single().Uri).Should().Contain($"roleprivilegescollection?$filter=privilegeid eq {Privilege}&$select=roleid");
    }

    [Fact]
    public async Task P3_AFailedRead_Throws_NeverAnEmptyList()
    {
        var http = new Recorder().Respond(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var read = () => Api(http).ListGroupTeamsAsync(CancellationToken.None);

        await read.Should().ThrowAsync<SecureRecordSetupDataverseException>();
    }

    [Fact]
    public async Task P3_ATransportFault_NamesNoIdFromThePathOrTheMessage()
    {
        var user = Guid.Parse("44444444-0000-0000-0000-000000000004");
        var broken = new Recorder().Respond(r => throw new HttpRequestException($"reset while reading {r.RequestUri}"));

        var fault = (await FluentActions.Awaiting(() => Api(broken).ListUserRolesAsync(user, CancellationToken.None))
            .Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which;

        fault.Kind.Should().Be(SecureRecordSetupFaultKind.Other);
        fault.Message.Should().NotContain(user.ToString("D")).And.Contain("systemusers({id})");
    }

    [Theory]
    [InlineData("https://elsewhere.example.com/api/data/v9.2/teams?$skiptoken=2")]
    [InlineData("http://spaarke-acme.crm.dynamics.com/api/data/v9.2/teams?$skiptoken=2")]
    public async Task P3_ANextLinkOnAnotherSchemeOrHost_Throws_AndIsNeverRequested(string nextLink)
    {
        var http = new Recorder().Respond(_ => Json(new Dictionary<string, object>
        {
            ["value"] = new[] { new { teamid = Guid.NewGuid(), name = "Finance", teamtype = 2, isdefault = false, _businessunitid_value = Unit } },
            ["@odata.nextLink"] = nextLink,
        }));

        var read = () => Api(http).ListGroupTeamsAsync(CancellationToken.None);

        await read.Should().ThrowAsync<SecureRecordSetupDataverseException>();
        http.Requests.Should().ContainSingle("the token is never sent to the other host");
    }

    [Fact]
    public async Task P3_ANextLinkOnTheSameHost_IsFollowed()
    {
        var calls = 0;
        var http = new Recorder().Respond(_ => ++calls == 1
            ? Json(new Dictionary<string, object>
            {
                ["value"] = new[] { new { teamid = Guid.NewGuid(), name = "A", teamtype = 2, isdefault = false, _businessunitid_value = Unit } },
                ["@odata.nextLink"] = "https://SPAARKE-ACME.crm.dynamics.com/api/data/v9.2/teams?$skiptoken=2",
            })
            : Json(new { value = new[] { new { teamid = Guid.NewGuid(), name = "B", teamtype = 3, isdefault = false, _businessunitid_value = Unit } } }));

        var teams = await Api(http).ListGroupTeamsAsync(CancellationToken.None);

        teams.Select(t => t.Name).Should().Equal("A", "B");
        http.Requests.Should().HaveCount(2);
    }

    // ------------------------------------------------------------ helpers

    private static SecureRecordSetupWebApi Api(Recorder http)
        => new(new HttpClient(http), EnvUri, _ => ValueTask.FromResult("token"));

    private static HttpResponseMessage Json(object payload)
        => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json") };

    private sealed record Recorded(HttpMethod Method, string Uri, string? Body, string? IfMatch);

    private sealed class Recorder : HttpMessageHandler
    {
        private Func<HttpRequestMessage, HttpResponseMessage> _respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        public List<Recorded> Requests { get; } = [];

        public Recorder Respond(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Recorded(request.Method, request.RequestUri!.AbsoluteUri, body,
                request.Headers.TryGetValues("If-Match", out var values) ? values.Single() : null));
            request.Headers.Authorization!.Parameter.Should().Be("token");
            return _respond(request);
        }
    }
}
