using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse.Privileges;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Tests.Services.Finance.Submission;
using Xunit;
using AccessRights = Spaarke.Dataverse.AccessRights;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// GET /api/v1/external/me, the per-record action flags (spaarke-SPA-external-access-platform-r4, #3576 / #3159): <c>canInvite</c>,
/// <c>canListIssuedGrants</c> and <c>canSubmitInvoice</c> on every <c>projects</c> and <c>records</c> entry. Drives the real
/// <see cref="ExternalUserContextEndpoint.HandleAsync"/> (the <see cref="ExternalUserContextFirmsTests"/> harness), and — in the parity
/// table — the real route gates on the same inputs: <see cref="WorkforceRoleCeilingGate.DenyAsync"/> (the group's ceiling filter),
/// <see cref="ContactGrantorAuthorizationFilter.EvaluateGrantorAsync"/> and <see cref="ExternalInvoiceSubmissionAuthorizationFilter"/>.
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): FR-06/FR-07 ("no action the UI offers may answer 403"). The SPA offers Invite user, Access you granted and
/// Submit invoice only on an explicit <c>true</c>, so a flag that says <c>true</c> where the route refuses re-opens #3576, and one that
/// says <c>false</c> where it admits hides a capability the owner granted (#3159: a workforce contact may submit).
/// </remarks>
public sealed class ExternalUserContextActionFlagsTests
{
    private static readonly Guid ContactId = Guid.NewGuid();
    private static readonly Guid ProjectId = Guid.NewGuid();
    private static readonly Guid MatterId = Guid.NewGuid();
    private static readonly Guid WorkAssignmentId = Guid.NewGuid();
    private static readonly Guid FirmA = Guid.NewGuid();
    private static readonly Guid FirmB = Guid.NewGuid();

    private const AccessRights Collaborate = AccessRights.Read | AccessRights.Write | AccessRights.Create | AccessRights.AppendTo;
    private const AccessRights ViewOnly = AccessRights.Read;
    private const AccessRights ReadWriteNoCreate = AccessRights.Read | AccessRights.Write;

    // ── The Workforce role the ceiling reads ─────────────────────────────────────────────────────────────────────────

    private static Dictionary<string, AccessRights> AllPrivileges() => new()
    {
        [WorkforceRoleCeilingGate.GrantTable] = AccessRights.Read | AccessRights.Create | AccessRights.Write,
        [WorkforceRoleCeilingGate.ContactTable] = AccessRights.Read,
        [WorkforceRoleCeilingGate.ProjectTable] = AccessRights.Read | AccessRights.AppendTo,
        [WorkforceRoleCeilingGate.MatterTable] = AccessRights.Read | AccessRights.AppendTo,
        [WorkforceRoleCeilingGate.WorkAssignmentTable] = AccessRights.Read | AccessRights.AppendTo,
        [WorkforceRoleCeilingGate.InvoiceSubmissionTable] = AccessRights.Create,
        [WorkforceRoleCeilingGate.DocumentTable] = AccessRights.Create | AccessRights.AppendTo,
    };

    public enum Role { AdmitsAll, RefusesGrant, RefusesList, RefusesSubmit, Unavailable, Throws }

    private static WorkforceRoleCeiling CeilingOf(Role role)
    {
        var privileges = AllPrivileges();
        switch (role)
        {
            case Role.RefusesGrant:
                privileges[WorkforceRoleCeilingGate.GrantTable] = AccessRights.Read; // no Create/Write: the grant set fails, the list set holds
                break;
            case Role.RefusesList:
                privileges.Remove(WorkforceRoleCeilingGate.GrantTable); // no grant-row privilege at all: both grant sets fail
                break;
            case Role.RefusesSubmit:
                privileges.Remove(WorkforceRoleCeilingGate.InvoiceSubmissionTable); // SubmitInvoiceTo(table) fails
                break;
            case Role.Unavailable:
                return WorkforceRoleCeiling.Unavailable("role_missing");
        }

        return WorkforceRoleCeiling.Available(privileges);
    }

    // ── Harness (copied from ExternalUserContextFirmsTests) ──────────────────────────────────────────────────────────

    private sealed class Fixture
    {
        public readonly InvoiceSubmissionServiceTests.Harness Harness = new();
        public readonly Mock<ExternalParticipationService> Participations;
        public readonly Mock<IDataversePrivilegeChecker> Privileges = new();
        public bool Enabled = true;
        public ContactRecordState ContactState = ContactRecordState.Active;
        public Role Role = Role.AdmitsAll;

        public Fixture(ActiveOrgMemberships memberships)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
            Participations = new Mock<ExternalParticipationService>(
                new HttpClient(), Mock.Of<ITenantCache>(), config, Mock.Of<TokenCredential>(),
                Mock.Of<IHttpContextAccessor>(), NullLogger<ExternalParticipationService>.Instance, null!);
            Participations.Setup(p => p.ReadOrganizationMembershipsAsync(ContactId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(memberships);
            Participations.Setup(p => p.QueryContactStateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => ContactState);
            Privileges.Setup(p => p.GetWorkforceRoleCeilingAsync(It.IsAny<CancellationToken>()))
                .Returns(() => Role == Role.Throws
                    ? Task.FromException<WorkforceRoleCeiling>(new TimeoutException("role read throttled"))
                    : Task.FromResult(CeilingOf(Role)));
            // The firm link (D-106) is decided per request — the SPA's firm-records read, not a /me flag — so the parity table links
            // the project to the caller's firms and isolates the caller-and-record part the flag answers.
            Harness.Links[("sprk_project", ProjectId)] = new[] { FirmA, FirmB };
            Harness.Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression query, CancellationToken _) => new EntityCollection(query.Criteria.Conditions
                    .Where(c => c.AttributeName == "sprk_organizationid")
                    .SelectMany(c => c.Values).Cast<Guid>()
                    .Select(id => new Entity("sprk_organization", id)
                    {
                        ["statecode"] = new OptionSetValue(0),
                        ["sprk_organizationname"] = "Firm " + id,
                    })
                    .ToList()));
        }

        public Fixture(Exception membershipFault) : this(ActiveOrgMemberships.None)
        {
            Participations.Setup(p => p.ReadOrganizationMembershipsAsync(ContactId, It.IsAny<CancellationToken>()))
                .ThrowsAsync(membershipFault);
        }

        public IServiceProvider Services()
        {
            var services = new ServiceCollection();
            services.AddSingleton(Participations.Object);
            services.AddSingleton(Harness.Build());
            services.AddSingleton(Privileges.Object);
            return services.BuildServiceProvider();
        }

        public async Task<ExternalUserContextResponse> MeAsync(CallerPrincipal caller)
        {
            Harness.Options.Enabled = Enabled;
            var http = new DefaultHttpContext { RequestServices = Services() };
            http.Items[CallerPrincipal.HttpContextItemsKey] = caller;
            var result = await ExternalUserContextEndpoint.HandleAsync(http, NullLogger<Program>.Instance, Harness.Monitor, CancellationToken.None);
            return result.Should().BeOfType<Ok<ExternalUserContextResponse>>().Subject.Value!;
        }

        public int MembershipReads => Participations.Invocations.Count(i => i.Method.Name == nameof(ExternalParticipationService.ReadOrganizationMembershipsAsync));

        public int RoleReads => Privileges.Invocations.Count(i => i.Method.Name == nameof(IDataversePrivilegeChecker.GetWorkforceRoleCeilingAsync));
    }

    public enum Kind { Ciam, WorkforceContact, SystemUser }

    private static CallerPrincipal Caller(
        Kind kind, AccessRights projectRights, IReadOnlyDictionary<Guid, AccessRights>? matters = null,
        IReadOnlyDictionary<Guid, AccessRights>? workAssignments = null) => new()
        {
            Plane = kind == Kind.Ciam ? CallerPrincipalPlane.CiamContact : CallerPrincipalPlane.Workforce,
            ContactId = ContactId, // for a systemuser, its LINKED contact (task 141), which carries the memberships above
            SystemUserId = kind == Kind.SystemUser ? Guid.NewGuid() : null,
            Email = "ann@firm.example",
            ProjectAccess = new[] { new CallerProjectAccess { ProjectId = ProjectId, Rights = projectRights } },
            MatterAccess = matters ?? new Dictionary<Guid, AccessRights>(),
            WorkAssignmentAccess = workAssignments ?? new Dictionary<Guid, AccessRights>(),
        };

    private static ActiveOrgMemberships Member(params Guid[] firms) => new(firms, firms, false);

    private static ProjectAccessEntry Project(ExternalUserContextResponse me) => me.Projects.Should().ContainSingle().Subject;

    // ── canInvite ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_ciam_contact_with_collaborate_and_an_organization_may_invite()
    {
        var me = await new Fixture(Member(FirmA)).MeAsync(Caller(Kind.Ciam, Collaborate));

        Project(me).CanInvite.Should().BeTrue();
        Project(me).CanListIssuedGrants.Should().BeTrue();
    }

    [Fact]
    public async Task View_only_may_not_invite_nor_list()
    {
        var me = await new Fixture(Member(FirmA)).MeAsync(Caller(Kind.Ciam, ViewOnly));

        Project(me).CanInvite.Should().BeFalse();
        Project(me).CanListIssuedGrants.Should().BeFalse();
    }

    [Fact]
    public async Task No_organization_may_not_invite_but_may_list_what_it_issued()
    {
        var me = await new Fixture(ActiveOrgMemberships.None).MeAsync(Caller(Kind.Ciam, Collaborate));

        Project(me).CanInvite.Should().BeFalse("the grant route answers 403 no_organization");
        Project(me).CanListIssuedGrants.Should().BeTrue("the list route asks no organization");
    }

    [Fact]
    public async Task A_thrown_membership_read_omits_invite_and_submit_and_me_still_succeeds()
    {
        var f = new Fixture(new TimeoutException("throttled"));

        var me = await f.MeAsync(Caller(Kind.Ciam, Collaborate));

        Project(me).CanInvite.Should().BeNull();
        Project(me).CanSubmitInvoice.Should().BeNull();
        Project(me).CanListIssuedGrants.Should().BeTrue();
        me.Firms.Should().BeNull();
    }

    [Fact]
    public async Task A_reported_membership_fault_omits_invite_and_submit_on_every_entry()
    {
        var f = new Fixture(ActiveOrgMemberships.Failed);
        var caller = Caller(Kind.Ciam, Collaborate, matters: new Dictionary<Guid, AccessRights> { [MatterId] = ViewOnly });

        var me = await f.MeAsync(caller);

        Project(me).CanInvite.Should().BeNull();
        Project(me).CanSubmitInvoice.Should().BeNull();
        var matter = me.Records.Should().ContainSingle().Subject;
        matter.CanInvite.Should().BeNull("a membership fault omits the invite on every entry (UAC rule 3)");
        matter.CanSubmitInvoice.Should().BeNull();
        matter.CanListIssuedGrants.Should().BeFalse("View Only is a definite refusal of the list, decided before any membership read");
    }

    [Fact]
    public async Task A_systemuser_with_a_linked_contact_that_has_firms_may_do_none_of_the_three_and_reads_nothing()
    {
        var f = new Fixture(Member(FirmA, FirmB));

        var me = await f.MeAsync(Caller(Kind.SystemUser, Collaborate));

        Project(me).CanInvite.Should().BeFalse();
        Project(me).CanListIssuedGrants.Should().BeFalse();
        Project(me).CanSubmitInvoice.Should().BeFalse();
        f.MembershipReads.Should().Be(0);
        f.RoleReads.Should().Be(0, "a systemuser is not held to the Workforce role");
    }

    [Fact]
    public async Task A_contact_the_principal_could_not_read_is_unknown_not_false()
    {
        var f = new Fixture(Member(FirmA));
        var caller = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = Guid.Empty,
            ContactUnreadable = true,
            Email = "w@firm.example",
            ProjectAccess = new[] { new CallerProjectAccess { ProjectId = ProjectId, Rights = Collaborate } },
        };

        var me = await f.MeAsync(caller);

        Project(me).CanInvite.Should().BeNull();
        Project(me).CanListIssuedGrants.Should().BeNull();
        Project(me).CanSubmitInvoice.Should().BeNull("the caller's firms are unknown");
    }

    [Fact]
    public async Task A_workforce_contact_is_held_to_the_role_for_invite()
    {
        var admitted = new Fixture(Member(FirmA));
        Project(await admitted.MeAsync(Caller(Kind.WorkforceContact, Collaborate))).CanInvite.Should().BeTrue();

        var refused = new Fixture(Member(FirmA)) { Role = Role.RefusesGrant };
        var me = await refused.MeAsync(Caller(Kind.WorkforceContact, Collaborate));
        Project(me).CanInvite.Should().BeFalse();
        Project(me).CanListIssuedGrants.Should().BeTrue("the list set needs only Read on the grant row and the contact");

        var unknown = new Fixture(Member(FirmA)) { Role = Role.Throws };
        me = await unknown.MeAsync(Caller(Kind.WorkforceContact, Collaborate));
        Project(me).CanInvite.Should().BeNull();
        Project(me).CanListIssuedGrants.Should().BeNull();
        Project(me).CanSubmitInvoice.Should().BeNull();
    }

    [Fact]
    public async Task A_ciam_partner_makes_no_role_read()
    {
        var f = new Fixture(Member(FirmA)) { Role = Role.Throws }; // a role read would omit every flag

        var me = await f.MeAsync(Caller(Kind.Ciam, Collaborate));

        Project(me).CanInvite.Should().BeTrue();
        Project(me).CanSubmitInvoice.Should().BeTrue();
        f.RoleReads.Should().Be(0);
    }

    // ── canSubmitInvoice ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Ebilling_off_omits_submit_and_still_answers_invite()
    {
        var f = new Fixture(Member(FirmA)) { Enabled = false };

        var me = await f.MeAsync(Caller(Kind.Ciam, Collaborate));

        Project(me).CanSubmitInvoice.Should().BeNull();
        Project(me).CanInvite.Should().BeTrue();
        me.Firms.Should().BeNull();
    }

    [Fact]
    public async Task A_workforce_contact_may_submit_when_its_role_admits_it_3159()
    {
        var f = new Fixture(Member(FirmA));

        Project(await f.MeAsync(Caller(Kind.WorkforceContact, Collaborate))).CanSubmitInvoice.Should().BeTrue();
    }

    [Fact]
    public async Task A_workforce_contact_whose_role_lacks_the_submit_set_may_not_submit()
    {
        var f = new Fixture(Member(FirmA)) { Role = Role.RefusesSubmit };

        var me = await f.MeAsync(Caller(Kind.WorkforceContact, Collaborate));

        Project(me).CanSubmitInvoice.Should().BeFalse();
        Project(me).CanInvite.Should().BeTrue("the grant set is unaffected");
    }

    [Fact]
    public async Task Without_create_on_the_record_a_caller_may_not_submit()
    {
        var me = await new Fixture(Member(FirmA)).MeAsync(Caller(Kind.Ciam, ReadWriteNoCreate));

        Project(me).CanSubmitInvoice.Should().BeFalse();
        Project(me).CanInvite.Should().BeTrue("Read and Write are Collaborate for granting; submitting needs Create");
    }

    [Fact]
    public async Task No_firm_may_not_submit_and_two_firms_may()
    {
        Project(await new Fixture(ActiveOrgMemberships.None).MeAsync(Caller(Kind.Ciam, Collaborate))).CanSubmitInvoice.Should().BeFalse();
        Project(await new Fixture(Member(FirmA, FirmB)).MeAsync(Caller(Kind.Ciam, Collaborate))).CanSubmitInvoice
            .Should().BeTrue("several firms is the firm picker's step, not a refusal");
    }

    [Fact]
    public async Task Unreadable_firms_omit_submit_and_leave_invite_to_the_membership_read()
    {
        var f = new Fixture(Member(FirmA)) { ContactState = ContactRecordState.Unreadable };

        var me = await f.MeAsync(Caller(Kind.Ciam, Collaborate));

        Project(me).CanSubmitInvoice.Should().BeNull();
        me.Firms.Should().BeNull();
        Project(me).CanInvite.Should().BeTrue("the grant route does not read the contact's state");
    }

    // ── Reads ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task One_membership_read_serves_the_firm_list_and_every_invite_decision()
    {
        var f = new Fixture(Member(FirmA));
        var caller = Caller(Kind.Ciam, Collaborate,
            matters: new Dictionary<Guid, AccessRights> { [MatterId] = Collaborate },
            workAssignments: new Dictionary<Guid, AccessRights> { [WorkAssignmentId] = Collaborate });

        var me = await f.MeAsync(caller);

        f.MembershipReads.Should().Be(1);
        me.Firms.Should().ContainSingle();
        Project(me).CanInvite.Should().BeTrue();
        me.Records.Should().HaveCount(2).And.OnlyContain(r => r.CanInvite == true && r.CanSubmitInvoice == true && r.CanListIssuedGrants == true);
        me.Records!.Select(r => r.RecordType).Should().BeEquivalentTo("matter", "workassignment");
    }

    [Fact]
    public async Task The_ceiling_is_asked_once_per_requirement_set_not_per_record()
    {
        var f = new Fixture(Member(FirmA));
        var caller = Caller(Kind.WorkforceContact, Collaborate,
            matters: new Dictionary<Guid, AccessRights> { [MatterId] = Collaborate, [Guid.NewGuid()] = Collaborate },
            workAssignments: new Dictionary<Guid, AccessRights> { [WorkAssignmentId] = Collaborate });

        await f.MeAsync(caller);

        // grant × {project, matter, workassignment}, list × 1, submit × {sprk_project, sprk_matter, sprk_workassignment}: 7 sets for 4 records.
        f.RoleReads.Should().Be(7);
        f.MembershipReads.Should().Be(1);
    }

    [Fact]
    public async Task The_flags_are_omitted_from_the_json_when_unknown_and_written_when_known()
    {
        var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var unknown = new ProjectAccessEntry(ProjectId, "Collaborate");
        var known = unknown with { CanInvite = false, CanListIssuedGrants = true, CanSubmitInvoice = false };

        System.Text.Json.JsonSerializer.Serialize(unknown, web).Should().NotContain("canInvite").And.NotContain("canListIssuedGrants")
            .And.NotContain("canSubmitInvoice");
        System.Text.Json.JsonSerializer.Serialize(known, web).Should().Contain("\"canInvite\":false")
            .And.Contain("\"canListIssuedGrants\":true").And.Contain("\"canSubmitInvoice\":false");
        System.Text.Json.JsonSerializer.Serialize(new RecordAccessEntry("matter", MatterId, "ViewOnly"), web).Should().NotContain("can");
    }

    // ── Parity: /me's flag is the route's own answer on the same inputs ──────────────────────────────────────────────

    public enum Members { OneFirm, TwoFirms, None, Fault }

    public enum Contact { Active, Inactive, Unreadable }

    public sealed record ParityCase(
        string Name, Kind Kind, AccessRights Rights, Members Members, Role Role,
        bool? Invite, bool? List, bool? Submit, Contact ContactState = Contact.Active)
    {
        public override string ToString() => Name;
    }

    public static TheoryData<ParityCase> ParityCases => new()
    {
        // must-allow
        new("ciam collaborate one firm", Kind.Ciam, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, true),
        new("ciam collaborate two firms", Kind.Ciam, Collaborate, Members.TwoFirms, Role.AdmitsAll, true, true, true),
        new("workforce contact, role admits (#3159)", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, true),
        // must-deny: the principal kind
        new("systemuser with a linked contact", Kind.SystemUser, Collaborate, Members.TwoFirms, Role.AdmitsAll, false, false, false),
        // must-deny: the record rights
        new("view only", Kind.Ciam, ViewOnly, Members.OneFirm, Role.AdmitsAll, false, false, false),
        new("read+write, no create", Kind.Ciam, ReadWriteNoCreate, Members.OneFirm, Role.AdmitsAll, true, true, false),
        // must-deny: the organization / firm
        new("no organization", Kind.Ciam, Collaborate, Members.None, Role.AdmitsAll, false, true, false),
        new("inactive contact", Kind.Ciam, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, false, Contact.Inactive),
        // must-deny: the Workforce role
        new("role refuses grant", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.RefusesGrant, false, true, true),
        new("role refuses list", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.RefusesList, false, false, true),
        new("role refuses submit", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.RefusesSubmit, true, true, false),
        new("role unavailable", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.Unavailable, false, false, false),
        // unknown: omitted, and the route does not admit
        new("role read faults", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.Throws, null, null, null),
        new("membership read faults", Kind.Ciam, Collaborate, Members.Fault, Role.AdmitsAll, null, true, null),
        new("membership read faults, view only", Kind.Ciam, ViewOnly, Members.Fault, Role.AdmitsAll, null, false, null),
        new("contact state unreadable", Kind.Ciam, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, null, Contact.Unreadable),
    };

    [Theory]
    [MemberData(nameof(ParityCases))]
    public async Task Each_flag_is_the_routes_own_answer(ParityCase c)
    {
        var f = c.Members switch
        {
            Members.Fault => new Fixture(new TimeoutException("throttled")),
            Members.None => new Fixture(ActiveOrgMemberships.None),
            Members.TwoFirms => new Fixture(Member(FirmA, FirmB)),
            _ => new Fixture(Member(FirmA)),
        };
        f.Role = c.Role;
        f.ContactState = c.ContactState switch
        {
            Contact.Inactive => ContactRecordState.Inactive,
            Contact.Unreadable => ContactRecordState.Unreadable,
            _ => ContactRecordState.Active,
        };
        var caller = Caller(c.Kind, c.Rights);

        var entry = Project(await f.MeAsync(caller));

        entry.CanInvite.Should().Be(c.Invite, "the expected invite flag");
        entry.CanListIssuedGrants.Should().Be(c.List, "the expected list flag");
        entry.CanSubmitInvoice.Should().Be(c.Submit, "the expected submit flag");

        AssertParity(entry.CanInvite, await GrantRouteAsync(f, caller, requireOrganization: true), "POST /contact-grants");
        AssertParity(entry.CanListIssuedGrants, await GrantRouteAsync(f, caller, requireOrganization: false), "GET /contact-grants");
        AssertParity(entry.CanSubmitInvoice, await SubmitRouteAsync(f, caller, c.Members == Members.TwoFirms ? FirmB : null),
            "POST /projects/{id}/invoice-submissions");
    }

    /// <summary>What a route answered: admitted (the handler would run), a definite refusal (403), or a fault (503 / thrown).</summary>
    private sealed record RouteAnswer(bool Allowed, int? Status)
    {
        public static readonly RouteAnswer Admitted = new(true, null);
        public static readonly RouteAnswer Faulted = new(false, null);

        public static RouteAnswer From(object? result) =>
            new(false, (result as Microsoft.AspNetCore.Http.IStatusCodeHttpResult)?.StatusCode);
    }

    private static void AssertParity(bool? flag, RouteAnswer route, string what)
    {
        // true <=> the route admits. false => a definite refusal (403), never a fault. null => the route does not admit.
        route.Allowed.Should().Be(flag == true, $"{what}: the flag says {flag?.ToString() ?? "unknown"}");
        if (flag == false)
        {
            route.Status.Should().Be(StatusCodes.Status403Forbidden, $"{what}: a false flag is a definite refusal");
        }
    }

    private static async Task<RouteAnswer> GrantRouteAsync(Fixture f, CallerPrincipal caller, bool requireOrganization)
    {
        var required = requireOrganization
            ? WorkforceRoleCeilingGate.GrantAsContact("project")!
            : WorkforceRoleCeilingGate.ListIssuedGrants;
        try
        {
            if (await WorkforceRoleCeilingGate.DenyAsync(caller, f.Privileges.Object, required, NullLogger.Instance, CancellationToken.None)
                is { } ceilingDenial)
            {
                return RouteAnswer.From(ceilingDenial);
            }
        }
        catch (TimeoutException)
        {
            return RouteAnswer.Faulted;
        }

        var http = new DefaultHttpContext { RequestServices = f.Services() };
        http.Items[CallerPrincipal.HttpContextItemsKey] = caller;
        var (_, denial) = await ContactGrantorAuthorizationFilter.EvaluateGrantorAsync(
            http, "project", ProjectId, requireOrganization, f.Participations.Object, NullLogger.Instance, CancellationToken.None);
        return denial is null ? RouteAnswer.Admitted : RouteAnswer.From(denial);
    }

    private static async Task<RouteAnswer> SubmitRouteAsync(Fixture f, CallerPrincipal caller, Guid? firmId)
    {
        try
        {
            if (await WorkforceRoleCeilingGate.DenyAsync(
                    caller, f.Privileges.Object, WorkforceRoleCeilingGate.SubmitInvoiceToProject, NullLogger.Instance, CancellationToken.None)
                is { } ceilingDenial)
            {
                return RouteAnswer.From(ceilingDenial);
            }
        }
        catch (TimeoutException)
        {
            return RouteAnswer.Faulted;
        }

        var services = f.Services();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Items[CallerPrincipal.HttpContextItemsKey] = caller;
        http.Request.RouteValues["id"] = ProjectId.ToString();
        if (firmId is { } firm)
        {
            http.Request.QueryString = new QueryString($"?firmId={firm}");
        }

        var filter = new ExternalInvoiceSubmissionAuthorizationFilter(
            ExternalInvoiceSubmissionAccess.Submit, InvoiceCoreRecordKind.Project, f.Participations.Object,
            services.GetRequiredService<InvoiceSubmissionService>(), NullLogger<ExternalInvoiceSubmissionAuthorizationFilter>.Instance);

        var admitted = false;
        var result = await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(http), _ =>
        {
            admitted = true;
            return ValueTask.FromResult<object?>(Results.Ok());
        });
        return admitted ? RouteAnswer.Admitted : RouteAnswer.From(result);
    }
}
