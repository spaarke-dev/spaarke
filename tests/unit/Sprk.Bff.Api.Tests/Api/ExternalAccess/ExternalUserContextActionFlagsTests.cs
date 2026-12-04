using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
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
        [WorkforceRoleCeilingGate.InvoiceSubmissionTable] = AccessRights.Create | AccessRights.Read,
        [WorkforceRoleCeilingGate.InvoiceTable] = AccessRights.Read,
        [WorkforceRoleCeilingGate.DocumentTable] = AccessRights.Create | AccessRights.AppendTo,
    };

    /// <summary>
    /// The Workforce role the fixture's checker answers. <see cref="Role.ReadFailed"/> is what <c>UserPrivilegeChecker</c> answers when
    /// its read faults (it does not throw); <see cref="Role.Throws"/> stands for an unexpected fault (a checker that throws, e.g. DI).
    /// </summary>
    public enum Role
    {
        AdmitsAll, RefusesGrant, RefusesList, RefusesSubmit, NoReadOnWorkAssignment, RefusesStatusRead,
        NoAppendToMatter, NoAppendToWorkAssignment, Unavailable, ReadFailed, Throws,
    }

    private static WorkforceRoleCeiling CeilingOf(Role role)
    {
        var privileges = AllPrivileges();
        switch (role)
        {
            case Role.RefusesGrant:
                // No Create/Write on the grant row: the grant and revoke sets fail, the list set (Read) holds.
                privileges[WorkforceRoleCeilingGate.GrantTable] = AccessRights.Read;
                break;
            case Role.RefusesList:
                privileges.Remove(WorkforceRoleCeilingGate.GrantTable); // no grant-row privilege at all: every grant set fails
                break;
            case Role.RefusesSubmit:
                privileges.Remove(WorkforceRoleCeilingGate.InvoiceSubmissionTable); // SubmitInvoiceTo(table) fails
                break;
            case Role.NoReadOnWorkAssignment:
                // #3632: the firm-records picker offers a kind only when the role admits SubmitInvoiceFlowTo(its table), which needs
                // Read on that table. Without Read on sprk_workassignment, work assignments are left out; projects and matters are not.
                privileges[WorkforceRoleCeilingGate.WorkAssignmentTable] = AccessRights.AppendTo;
                break;
            case Role.RefusesStatusRead:
                privileges.Remove(WorkforceRoleCeilingGate.InvoiceTable); // ReadInvoiceSubmissionsWithInvoice fails; the submit set holds
                break;
            case Role.NoAppendToMatter:
                privileges[WorkforceRoleCeilingGate.MatterTable] = AccessRights.Read; // GrantAsContact("matter"), SubmitInvoiceTo(sprk_matter)
                break;
            case Role.NoAppendToWorkAssignment:
                privileges[WorkforceRoleCeilingGate.WorkAssignmentTable] = AccessRights.Read;
                break;
            case Role.Unavailable:
                return WorkforceRoleCeiling.Unavailable("role_missing");
            case Role.ReadFailed:
                return WorkforceRoleCeiling.Unavailable("read_failed");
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
            Harness.Links[("sprk_matter", MatterId)] = new[] { FirmA, FirmB };
            Harness.Links[("sprk_workassignment", WorkAssignmentId)] = new[] { FirmA, FirmB };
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

        public async Task<ExternalUserContextResponse> MeAsync(CallerPrincipal caller, ILogger<Program>? logger = null)
        {
            Harness.Options.Enabled = Enabled;
            var http = new DefaultHttpContext { RequestServices = Services() };
            http.Items[CallerPrincipal.HttpContextItemsKey] = caller;
            var result = await ExternalUserContextEndpoint.HandleAsync(
                http, logger ?? NullLogger<Program>.Instance, Harness.Monitor, CancellationToken.None);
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

    // ── root type → invoice core-record kind (ebilling-r1 review nit) ────────────────────────────────────────────────

    [Fact]
    public void Every_grant_root_type_maps_to_its_own_invoice_kind()
    {
        // Must-fire: a new ExternalGrantRootType value fails here until InvoiceKindOf gives it an explicit arm (it would otherwise
        // get no submit flag). Must-not-fire: the three roots map to their own kind, none to another's.
        var map = Enum.GetValues<ExternalGrantRootType>().ToDictionary(t => t, ExternalUserContextEndpoint.InvoiceKindOf);

        map.Should().NotContainValue(null, "every grant root type needs an explicit InvoiceKindOf arm");
        map[ExternalGrantRootType.Matter].Should().Be(InvoiceCoreRecordKind.Matter);
        map[ExternalGrantRootType.Project].Should().Be(InvoiceCoreRecordKind.Project);
        map[ExternalGrantRootType.WorkAssignment].Should().Be(InvoiceCoreRecordKind.WorkAssignment);
    }

    [Theory]
    [InlineData(WorkforceRoleCeilingGate.MatterTable)]
    [InlineData(WorkforceRoleCeilingGate.ProjectTable)]
    [InlineData(WorkforceRoleCeilingGate.WorkAssignmentTable)]
    public void The_submit_flow_ceiling_names_Read_on_its_own_core_table(string coreTable)
    {
        // ebilling-r1 #3632 narrows ListInvoiceFirmRecords to Create on the submission table; the picker then needs Read on the kind's
        // own table (SubmitInvoiceFlowTo). Must-fire: without the explicit Read the flag could say yes for a kind the picker leaves out.
        var ceiling = ExternalUserContextEndpoint.SubmitFlowCeiling(coreTable);

        ceiling.Should().Contain(r => r.Table == coreTable && r.Rights.HasFlag(AccessRights.Read));
        // Must-not-fire: the rest of the flow is still required: the picker's set, the firm-records route's own ceiling, and the
        // status read after the submit.
        ceiling.Should().Contain(WorkforceRoleCeilingGate.SubmitInvoiceFlowTo(coreTable));
        ceiling.Should().Contain(WorkforceRoleCeilingGate.ListInvoiceFirmRecords);
        ceiling.Should().Contain(WorkforceRoleCeilingGate.ReadInvoiceSubmissionsWithInvoice);
    }

    [Fact]
    public void A_value_outside_the_enum_has_no_invoice_kind()
    {
        ExternalUserContextEndpoint.InvoiceKindOf((ExternalGrantRootType)999).Should().BeNull();
    }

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

    /// <summary>Captures each log line's level and rendered text (uac-r2 review: a thrown membership read is logged, without names).</summary>
    private sealed class CapturingLogger : ILogger<Program>
    {
        public readonly List<(LogLevel Level, string Text, Exception? Exception)> Lines = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add((logLevel, formatter(state, exception), exception));
    }

    [Fact]
    public async Task A_thrown_membership_read_is_logged_once_by_type_and_code_without_the_contact_or_message()
    {
        // Must-fire: the fault is logged as an error, with its type and the membership error code, once for the request.
        var logger = new CapturingLogger();
        await new Fixture(new TimeoutException("contact ann@firm.example throttled")).MeAsync(Caller(Kind.Ciam, Collaborate), logger);

        var errors = logger.Lines.Where(l => l.Level == LogLevel.Error).ToList();
        errors.Should().ContainSingle();
        errors[0].Text.Should().Contain(nameof(TimeoutException)).And.Contain(ContactGrantorAuthorizationFilter.MembershipUnreadableReasonCode);
        // No names or bodies (#3313): not the contact id, not the exception's message, no exception object attached.
        errors[0].Text.Should().NotContain(ContactId.ToString()).And.NotContain("ann@firm.example");
        errors[0].Exception.Should().BeNull();
    }

    [Fact]
    public async Task A_readable_membership_logs_no_membership_error()
    {
        // Must-not-fire: an answered membership read logs nothing at error level.
        var logger = new CapturingLogger();
        await new Fixture(Member(FirmA)).MeAsync(Caller(Kind.Ciam, Collaborate), logger);

        logger.Lines.Should().NotContain(l => l.Level >= LogLevel.Warning);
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
    public async Task A_workforce_contact_is_held_to_the_role_for_invite()
    {
        var admitted = new Fixture(Member(FirmA));
        Project(await admitted.MeAsync(Caller(Kind.WorkforceContact, Collaborate))).CanInvite.Should().BeTrue();

        var refused = new Fixture(Member(FirmA)) { Role = Role.RefusesGrant };
        var me = await refused.MeAsync(Caller(Kind.WorkforceContact, Collaborate));
        Project(me).CanInvite.Should().BeFalse();
        Project(me).CanListIssuedGrants.Should().BeTrue("the list set needs only Read on the grant row and the contact");
        Project(me).CanRevokeIssuedGrants.Should().BeFalse("the revoke set needs Write on the grant row");

        // The checker answers a failed role read as unavailable (it does not throw): every ceiling-held flag is false, as the routes' 403.
        var failed = new Fixture(Member(FirmA)) { Role = Role.ReadFailed };
        me = await failed.MeAsync(Caller(Kind.WorkforceContact, Collaborate));
        Project(me).CanInvite.Should().BeFalse();
        Project(me).CanListIssuedGrants.Should().BeFalse();
        Project(me).CanRevokeIssuedGrants.Should().BeFalse();
        Project(me).CanSubmitInvoice.Should().BeFalse();
    }

    [Fact]
    public async Task Revoke_is_offered_only_where_the_revoke_ceiling_and_the_revoke_decision_admit()
    {
        Project(await new Fixture(Member(FirmA)).MeAsync(Caller(Kind.WorkforceContact, Collaborate))).CanRevokeIssuedGrants.Should().BeTrue();
        Project(await new Fixture(Member(FirmA)).MeAsync(Caller(Kind.Ciam, Collaborate))).CanRevokeIssuedGrants.Should().BeTrue();
        Project(await new Fixture(Member(FirmA)).MeAsync(Caller(Kind.Ciam, ViewOnly))).CanRevokeIssuedGrants.Should().BeFalse();
        Project(await new Fixture(Member(FirmA)).MeAsync(Caller(Kind.SystemUser, Collaborate))).CanRevokeIssuedGrants.Should().BeFalse();
        Project(await new Fixture(ActiveOrgMemberships.None).MeAsync(Caller(Kind.Ciam, Collaborate))).CanRevokeIssuedGrants
            .Should().BeTrue("revoking asks no organization, as listing does");
    }

    [Fact]
    public async Task A_role_without_Read_on_a_kinds_table_may_not_submit_on_that_kind_but_may_on_the_others()
    {
        // #3632 (owner 2026-12-03): the firm-records picker offers a kind only when the role admits SubmitInvoiceFlowTo(its table).
        var f = new Fixture(Member(FirmA)) { Role = Role.NoReadOnWorkAssignment };

        var me = await f.MeAsync(Caller(
            Kind.WorkforceContact, Collaborate,
            workAssignments: new Dictionary<Guid, AccessRights> { [WorkAssignmentId] = Collaborate }));

        // Must-fire: the work assignment's flag is false, as the picker leaves work assignments out.
        me.Records!.Single(r => r.RecordId == WorkAssignmentId).CanSubmitInvoice.Should().BeFalse();
        // Must-not-fire: the project is still offered (before #3632 one missing table refused every kind).
        Project(me).CanSubmitInvoice.Should().BeTrue();
        Project(me).CanInvite.Should().BeTrue();
    }

    [Fact]
    public async Task A_workforce_contact_whose_role_cannot_read_the_submission_status_may_not_submit()
    {
        var f = new Fixture(Member(FirmA)) { Role = Role.RefusesStatusRead };

        Project(await f.MeAsync(Caller(Kind.WorkforceContact, Collaborate))).CanSubmitInvoice
            .Should().BeFalse("the wizard shows GET /invoice-submissions/{id} after the submit");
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
    public async Task A_workforce_me_reads_the_role_once_however_many_sets_and_records()
    {
        var f = new Fixture(Member(FirmA));
        var caller = Caller(Kind.WorkforceContact, Collaborate,
            matters: new Dictionary<Guid, AccessRights> { [MatterId] = Collaborate, [Guid.NewGuid()] = Collaborate },
            workAssignments: new Dictionary<Guid, AccessRights> { [WorkAssignmentId] = Collaborate });

        var me = await f.MeAsync(caller);

        // grant × 3 tables, list, revoke, submit flow × 3 tables: 8 requirement sets over 4 records, ONE role read.
        f.RoleReads.Should().Be(1);
        f.MembershipReads.Should().Be(1);
        Project(me).CanSubmitInvoice.Should().BeTrue();
        me.Records.Should().OnlyContain(r => r.CanInvite == true && r.CanRevokeIssuedGrants == true && r.CanSubmitInvoice == true);
    }

    [Fact]
    public async Task A_thrown_role_read_is_made_once_too()
    {
        var f = new Fixture(Member(FirmA)) { Role = Role.Throws };

        await f.MeAsync(Caller(Kind.WorkforceContact, Collaborate,
            matters: new Dictionary<Guid, AccessRights> { [MatterId] = Collaborate }));

        f.RoleReads.Should().Be(1);
    }

    [Theory]
    [InlineData(Kind.Ciam)]
    [InlineData(Kind.SystemUser)]
    public async Task Ciam_partners_and_systemusers_make_no_role_read(Kind kind)
    {
        var f = new Fixture(Member(FirmA));

        await f.MeAsync(Caller(kind, Collaborate, matters: new Dictionary<Guid, AccessRights> { [MatterId] = Collaborate }));

        f.RoleReads.Should().Be(0);
    }

    [Fact]
    public async Task The_flags_are_omitted_from_the_json_when_unknown_and_written_when_known()
    {
        var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var unknown = new ProjectAccessEntry(ProjectId, "Collaborate");
        var known = unknown with { CanInvite = false, CanListIssuedGrants = true, CanSubmitInvoice = false, CanRevokeIssuedGrants = true };

        System.Text.Json.JsonSerializer.Serialize(unknown, web).Should().NotContain("canInvite").And.NotContain("canListIssuedGrants")
            .And.NotContain("canSubmitInvoice").And.NotContain("canRevokeIssuedGrants");
        System.Text.Json.JsonSerializer.Serialize(known, web).Should().Contain("\"canInvite\":false")
            .And.Contain("\"canListIssuedGrants\":true").And.Contain("\"canSubmitInvoice\":false")
            .And.Contain("\"canRevokeIssuedGrants\":true");
        System.Text.Json.JsonSerializer.Serialize(new RecordAccessEntry("matter", MatterId, "ViewOnly"), web).Should().NotContain("can");
    }

    // ── Parity: /me's flag is the route's own answer on the same inputs ──────────────────────────────────────────────

    public enum Members { OneFirm, TwoFirms, None, Fault }

    public enum Contact { Active, Inactive, Unreadable }

    public enum Root { Project, Matter, WorkAssignment }

    public sealed record ParityCase(
        string Name, Kind Kind, AccessRights Rights, Members Members, Role Role,
        bool? Invite, bool? List, bool? Revoke, bool? Submit, Contact ContactState = Contact.Active, Root Root = Root.Project)
    {
        public override string ToString() => Name;
    }

    public static TheoryData<ParityCase> ParityCases => new()
    {
        // must-allow
        new("ciam collaborate one firm", Kind.Ciam, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, true, true),
        new("ciam collaborate two firms", Kind.Ciam, Collaborate, Members.TwoFirms, Role.AdmitsAll, true, true, true, true),
        new("workforce contact, role admits (#3159)", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, true, true),
        new("matter: ciam collaborate", Kind.Ciam, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, true, true, Root: Root.Matter),
        new("matter: workforce, role admits", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, true, true, Root: Root.Matter),
        new("work assignment: ciam collaborate", Kind.Ciam, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, true, true, Root: Root.WorkAssignment),
        new("work assignment: workforce, role admits", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, true, true,
            Root: Root.WorkAssignment),
        new("project: role lacks AppendTo on matter only", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.NoAppendToMatter,
            true, true, true, true),
        // must-deny: the principal kind
        new("systemuser with a linked contact", Kind.SystemUser, Collaborate, Members.TwoFirms, Role.AdmitsAll, false, false, false, false),
        // must-deny: the record rights
        new("view only", Kind.Ciam, ViewOnly, Members.OneFirm, Role.AdmitsAll, false, false, false, false),
        new("read+write, no create", Kind.Ciam, ReadWriteNoCreate, Members.OneFirm, Role.AdmitsAll, true, true, true, false),
        new("matter: view only", Kind.Ciam, ViewOnly, Members.OneFirm, Role.AdmitsAll, false, false, false, false, Root: Root.Matter),
        new("work assignment: view only", Kind.Ciam, ViewOnly, Members.OneFirm, Role.AdmitsAll, false, false, false, false, Root: Root.WorkAssignment),
        // must-deny: the organization / firm
        new("no organization", Kind.Ciam, Collaborate, Members.None, Role.AdmitsAll, false, true, true, false),
        new("matter: no organization", Kind.Ciam, Collaborate, Members.None, Role.AdmitsAll, false, true, true, false, Root: Root.Matter),
        new("inactive contact", Kind.Ciam, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, true, false, Contact.Inactive),
        // must-deny: the Workforce role
        new("role refuses grant and revoke", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.RefusesGrant, false, true, false, true),
        new("role refuses list", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.RefusesList, false, false, false, true),
        new("role refuses submit", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.RefusesSubmit, true, true, true, false),
        new("project: role lacks Read on work assignment (other kinds unaffected, #3632)", Kind.WorkforceContact, Collaborate,
            Members.OneFirm, Role.NoReadOnWorkAssignment, true, true, true, true),
        new("work assignment: role lacks Read on it, so the picker leaves it out (#3632)", Kind.WorkforceContact, Collaborate,
            Members.OneFirm, Role.NoReadOnWorkAssignment, true, true, true, false, Root: Root.WorkAssignment),
        new("role admits the submit but not the status read", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.RefusesStatusRead,
            true, true, true, false),
        new("matter: role lacks AppendTo on matter", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.NoAppendToMatter,
            false, true, true, false, Root: Root.Matter),
        new("work assignment: role lacks AppendTo on work assignment", Kind.WorkforceContact, Collaborate, Members.OneFirm,
            Role.NoAppendToWorkAssignment, false, true, true, false, Root: Root.WorkAssignment),
        new("role unavailable", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.Unavailable, false, false, false, false),
        new("role read failed (the checker answers it unavailable)", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.ReadFailed,
            false, false, false, false),
        // unknown: omitted, and the route does not admit
        new("unexpected checker fault (thrown, e.g. DI)", Kind.WorkforceContact, Collaborate, Members.OneFirm, Role.Throws, null, null, null, null),
        new("membership read faults", Kind.Ciam, Collaborate, Members.Fault, Role.AdmitsAll, null, true, true, null),
        new("membership read faults, view only", Kind.Ciam, ViewOnly, Members.Fault, Role.AdmitsAll, null, false, false, null),
        new("contact state unreadable", Kind.Ciam, Collaborate, Members.OneFirm, Role.AdmitsAll, true, true, true, null, Contact.Unreadable),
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
        // The record under test carries the case's rights; for a matter or work assignment the project is View Only (not asked).
        var (wire, recordId, kind, table) = c.Root switch
        {
            Root.Matter => ("matter", MatterId, InvoiceCoreRecordKind.Matter, WorkforceRoleCeilingGate.MatterTable),
            Root.WorkAssignment => ("workassignment", WorkAssignmentId, InvoiceCoreRecordKind.WorkAssignment, WorkforceRoleCeilingGate.WorkAssignmentTable),
            _ => ("project", ProjectId, InvoiceCoreRecordKind.Project, WorkforceRoleCeilingGate.ProjectTable),
        };
        var caller = c.Root switch
        {
            Root.Matter => Caller(c.Kind, ViewOnly, matters: new Dictionary<Guid, AccessRights> { [MatterId] = c.Rights }),
            Root.WorkAssignment => Caller(c.Kind, ViewOnly, workAssignments: new Dictionary<Guid, AccessRights> { [WorkAssignmentId] = c.Rights }),
            _ => Caller(c.Kind, c.Rights),
        };

        var me = await f.MeAsync(caller);
        var record = c.Root == Root.Project ? null : me.Records!.Single(r => r.RecordId == recordId);
        var (invite, list, revoke, submit) = record is null
            ? (Project(me).CanInvite, Project(me).CanListIssuedGrants, Project(me).CanRevokeIssuedGrants, Project(me).CanSubmitInvoice)
            : (record.CanInvite, record.CanListIssuedGrants, record.CanRevokeIssuedGrants, record.CanSubmitInvoice);

        invite.Should().Be(c.Invite, "the expected invite flag");
        list.Should().Be(c.List, "the expected list flag");
        revoke.Should().Be(c.Revoke, "the expected revoke flag");
        submit.Should().Be(c.Submit, "the expected submit flag");

        AssertParity(invite, await GrantRouteAsync(f, caller, wire, recordId, requireOrganization: true), "POST /contact-grants");
        AssertParity(list, await GrantRouteAsync(f, caller, wire, recordId, requireOrganization: false), "GET /contact-grants");
        AssertParity(revoke, await RevokeRouteAsync(f, caller, wire, recordId), "POST /contact-grants/revoke");
        AssertParity(submit, await SubmitFlowAsync(f, caller, kind, table, recordId, c.Members == Members.TwoFirms ? FirmB : null),
            "the submission flow (firm-records, submit, status)");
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

    /// <summary>The group's ceiling filter for one route: admitted (null), its 403, or a thrown checker (a fault).</summary>
    private static async Task<RouteAnswer?> CeilingAsync(Fixture f, CallerPrincipal caller, IReadOnlyList<WorkforceCeilingRequirement> required)
    {
        try
        {
            return await WorkforceRoleCeilingGate.DenyAsync(caller, f.Privileges.Object, required, NullLogger.Instance, CancellationToken.None)
                is { } ceilingDenial
                ? RouteAnswer.From(ceilingDenial)
                : null;
        }
        catch (TimeoutException)
        {
            return RouteAnswer.Faulted;
        }
    }

    private static async Task<RouteAnswer> GrantRouteAsync(Fixture f, CallerPrincipal caller, string wire, Guid recordId, bool requireOrganization)
    {
        var required = requireOrganization
            ? WorkforceRoleCeilingGate.GrantAsContact(wire)!
            : WorkforceRoleCeilingGate.ListIssuedGrants;
        if (await CeilingAsync(f, caller, required) is { } refused)
        {
            return refused;
        }

        return await GrantorAsync(f, caller, wire, recordId, requireOrganization);
    }

    /// <summary>
    /// <c>POST /contact-grants/revoke</c> for a row the caller issued on the record: its ceiling (<c>RevokeIssuedGrant</c>), then the
    /// route's own <c>EvaluateRevokerAsync</c> over a stubbed row read that returns that row (uac-r2 review: the parity must run the
    /// revoke route's decision, not the list's). An absent or foreign row is the route's per-request 404, never a flag question.
    /// </summary>
    private static async Task<RouteAnswer> RevokeRouteAsync(Fixture f, CallerPrincipal caller, string wire, Guid recordId)
    {
        if (await CeilingAsync(f, caller, WorkforceRoleCeilingGate.RevokeIssuedGrant) is { } refused)
        {
            return refused;
        }

        var accessRecordId = Guid.NewGuid();
        var row = new ExternalGrantRow
        {
            Id = accessRecordId,
            ContactId = Guid.NewGuid(), // the grantee: a colleague of the caller
            OrganizationId = null,
            ProjectId = wire == "project" ? recordId : null,
            MatterId = wire == "matter" ? recordId : null,
            WorkAssignmentId = wire == "workassignment" ? recordId : null,
            GrantedByContactId = caller.ContactId, // issued by the caller
        };
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://dv.example" })
            .Build();
        var dataverse = new Mock<DataverseWebApiClient>(config, NullLogger<DataverseWebApiClient>.Instance, Mock.Of<TokenCredential>(), null!);
        dataverse.Setup(d => d.RetrieveAsync<ExternalGrantRow>(It.IsAny<string>(), accessRecordId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(row);

        var http = new DefaultHttpContext { RequestServices = f.Services() };
        http.Items[CallerPrincipal.HttpContextItemsKey] = caller;
        var (_, _, denial) = await ContactGrantorAuthorizationFilter.EvaluateRevokerAsync(
            http, accessRecordId, dataverse.Object, NullLogger.Instance, CancellationToken.None);
        return denial is null ? RouteAnswer.Admitted : RouteAnswer.From(denial);
    }

    private static async Task<RouteAnswer> GrantorAsync(Fixture f, CallerPrincipal caller, string wire, Guid recordId, bool requireOrganization)
    {
        var http = new DefaultHttpContext { RequestServices = f.Services() };
        http.Items[CallerPrincipal.HttpContextItemsKey] = caller;
        var (_, denial) = await ContactGrantorAuthorizationFilter.EvaluateGrantorAsync(
            http, wire, recordId, requireOrganization, f.Participations.Object, NullLogger.Instance, CancellationToken.None);
        return denial is null ? RouteAnswer.Admitted : RouteAnswer.From(denial);
    }

    /// <summary>
    /// The SPA's submission flow, in its order, answered by its first refusal: <c>GET /invoice-submissions/firm-records?firmId=</c>
    /// (ceiling, then the filter, with the caller's first firm — FirmA, also for a caller who has none: the SPA would not get there),
    /// <c>POST /{core}/{id}/invoice-submissions</c> (ceiling, then the filter) and <c>GET /invoice-submissions/{id}</c>'s ceiling.
    /// </summary>
    private static async Task<RouteAnswer> SubmitFlowAsync(
        Fixture f, CallerPrincipal caller, InvoiceCoreRecordKind kind, string table, Guid recordId, Guid? firmId)
    {
        if (await CeilingAsync(f, caller, WorkforceRoleCeilingGate.ListInvoiceFirmRecords) is { } firmRecordsCeiling)
        {
            return firmRecordsCeiling;
        }

        var firmRecords = await SubmissionFilterAsync(f, caller, ExternalInvoiceSubmissionAccess.FirmRecords, kind, null, firmId ?? FirmA);
        if (!firmRecords.Allowed)
        {
            return firmRecords;
        }

        // #3632: the firm-records handler lists a kind only when the role admits SubmitInvoiceFlowTo(its table). A kind it leaves
        // out never reaches the picker, so the SPA cannot submit on it: a definite refusal, like a 403.
        if (await CeilingAsync(f, caller, WorkforceRoleCeilingGate.SubmitInvoiceFlowTo(table)) is { } kindCeiling)
        {
            return kindCeiling;
        }

        if (await CeilingAsync(f, caller, WorkforceRoleCeilingGate.SubmitInvoiceTo(table)) is { } submitCeiling)
        {
            return submitCeiling;
        }

        var submit = await SubmissionFilterAsync(f, caller, ExternalInvoiceSubmissionAccess.Submit, kind, recordId, firmId);
        if (!submit.Allowed)
        {
            return submit;
        }

        return await CeilingAsync(f, caller, WorkforceRoleCeilingGate.ReadInvoiceSubmissionsWithInvoice) ?? RouteAnswer.Admitted;
    }

    private static async Task<RouteAnswer> SubmissionFilterAsync(
        Fixture f, CallerPrincipal caller, ExternalInvoiceSubmissionAccess access, InvoiceCoreRecordKind kind, Guid? recordId, Guid? firmId)
    {
        var services = f.Services();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Items[CallerPrincipal.HttpContextItemsKey] = caller;
        if (recordId is { } id)
        {
            http.Request.RouteValues["id"] = id.ToString();
        }

        if (firmId is { } firm)
        {
            http.Request.QueryString = new QueryString($"?firmId={firm}");
        }

        var filter = new ExternalInvoiceSubmissionAuthorizationFilter(
            access, kind, f.Participations.Object,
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
