using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// unified-access-control-r2 task 144 (owner decision F2 = a) — the read-only scheduled census of the Secure Record
/// business unit. Between provisioning calls an administrator can Change-BU a user into the Secure Record BU, add a
/// member to its owner team, or widen a role's depth, and no BFF code can block it (no plugins). This job is what
/// notices: one CRITICAL line per finding, naming the principal.
/// </summary>
/// <remarks>
/// <para><b>What is pinned.</b> A clean directory reports isolated at Information; each way a secure record becomes
/// readable — a user in the BU, a member of the named team, a human reaching the BU by depth — is a CRITICAL line and an
/// unsuccessful run; a principal on a SECOND page is still found; a directory without the BU is inert (Warning, never a
/// pass); and an unreadable census THROWS after its heartbeat, so the scheduler retries rather than recording "clean".</para>
///
/// <para><b>The one seam</b> is <see cref="IGenericEntityService"/>, mocked strict: a small directory answers each
/// query by entity name, the way the live SDK does, with the same attribute TYPES (EntityReference lookups, Guid
/// intersect columns, OptionSetValue choices) — a reader that misread a type would fail here, not in production.</para>
/// </remarks>
public class SecureRecordIsolationCensusJobTests
{
    private static readonly Guid RootBu = Guid.Parse("00000000-0000-0000-0000-0000000001a0");
    private static readonly Guid SecureBu = Guid.Parse("00000000-0000-0000-0000-0000000001b0");
    private static readonly Guid SiblingBu = Guid.Parse("00000000-0000-0000-0000-0000000001c0");

    private static readonly Guid PrivProject = Guid.Parse("00000000-0000-0000-0000-0000000002a1");
    private static readonly Guid PrivMatter = Guid.Parse("00000000-0000-0000-0000-0000000002a2");
    private static readonly Guid PrivWorkAssignment = Guid.Parse("00000000-0000-0000-0000-0000000002a3");

    private static readonly Guid BasicUserRootRole = Guid.Parse("00000000-0000-0000-0000-0000000003a1");
    private static readonly Guid BasicUserRootCopy = BasicUserRootRole;
    private static readonly Guid BasicUserSiblingCopy = Guid.Parse("00000000-0000-0000-0000-0000000003a2");
    private static readonly Guid SysAdminRole = Guid.Parse("00000000-0000-0000-0000-0000000003b1");
    private static readonly Guid OwnerRole = Guid.Parse("00000000-0000-0000-0000-0000000003c1");

    private static readonly Guid Admin = Guid.Parse("00000000-0000-0000-0000-0000000004a1");
    private static readonly Guid TestUser = Guid.Parse("00000000-0000-0000-0000-0000000004a2");
    private static readonly Guid AppUser = Guid.Parse("00000000-0000-0000-0000-0000000004a3");

    private static readonly Guid SecureDefaultTeam = Guid.Parse("00000000-0000-0000-0000-0000000005a1");
    private static readonly Guid NamedTeam = Guid.Parse("00000000-0000-0000-0000-0000000005a2");
    private static readonly Guid SiblingDefaultTeam = Guid.Parse("00000000-0000-0000-0000-0000000005a3");

    private readonly Directory _directory = new();
    private readonly CapturingLogger _log = new();
    private readonly Dictionary<string, Guid> _codifiedChildPrivileges = new(StringComparer.Ordinal);

    public SecureRecordIsolationCensusJobTests()
    {
        // The dev shape, isolated: the secure BU and an ordinary BU are siblings under root; the ordinary user holds
        // Deep from the SIBLING (reaches nothing secure); the administrator holds System Administrator directly (the
        // allow-listed exception); the owner role sits on the named team alone; nobody is in the secure BU.
        _directory.BusinessUnit(RootBu, "Spaarke", null);
        _directory.BusinessUnit(SecureBu, SecureRecordOwnerTeam.DefaultBusinessUnitName, RootBu);
        _directory.BusinessUnit(SiblingBu, "Spaarke Business Unit 1", RootBu);

        _directory.Privilege(PrivProject, "prvReadsprk_Project");
        _directory.Privilege(PrivMatter, "prvReadsprk_Matter");
        _directory.Privilege(PrivWorkAssignment, "prvReadsprk_WorkAssignment");

        _directory.Role(BasicUserRootCopy, "Spaarke Basic User", RootBu, BasicUserRootRole);
        _directory.Role(BasicUserSiblingCopy, "Spaarke Basic User", SiblingBu, BasicUserRootRole);
        _directory.Role(SysAdminRole, "System Administrator", RootBu, SysAdminRole);
        _directory.Role(OwnerRole, SecureBuRoleDepthAssertion.SecureOwnerRoleName, SecureBu, OwnerRole);

        _directory.Depth(BasicUserRootRole, PrivProject, PrivilegeDepth.Deep);
        _directory.Depth(BasicUserRootRole, PrivMatter, PrivilegeDepth.Deep);
        _directory.Depth(BasicUserRootRole, PrivWorkAssignment, PrivilegeDepth.Deep);
        _directory.Depth(SysAdminRole, PrivProject, PrivilegeDepth.Global);

        // Task 145 (clause 5): the owner role holds Read at Basic on every table of the codified set — iterated FROM
        // the embedded set, so this fixture never carries a second copy of the list.
        var rootPrivileges = new Dictionary<string, Guid>(StringComparer.Ordinal)
        {
            ["prvReadsprk_Project"] = PrivProject,
            ["prvReadsprk_Matter"] = PrivMatter,
            ["prvReadsprk_WorkAssignment"] = PrivWorkAssignment
        };
        foreach (var table in SecureRecordOwnerRoleSet.Embedded.Tables)
        {
            if (!rootPrivileges.TryGetValue(table.PrivilegeName, out var privilegeId))
            {
                privilegeId = Guid.NewGuid();
                _directory.Privilege(privilegeId, table.PrivilegeName);
                _codifiedChildPrivileges[table.LogicalName] = privilegeId;
            }

            _directory.Depth(OwnerRole, privilegeId, PrivilegeDepth.Basic);
        }

        // ebilling-r1 (NFR-05 depth list): the environment also has the hard-deny tables' Reads the codified set does not list
        // (none since task 086 codified sprk_storedfile) — iterated FROM the list, held by no role here.
        foreach (var (logicalName, privilegeName) in SecureBuRoleDepthAssertion.RestrictedContentPrivileges
                     .Where(e => SecureRecordOwnerRoleSet.Embedded.Tables.All(t => !string.Equals(t.PrivilegeName, e.PrivilegeName, StringComparison.OrdinalIgnoreCase))))
        {
            var privilegeId = Guid.NewGuid();
            _directory.Privilege(privilegeId, privilegeName);
            _codifiedChildPrivileges[logicalName] = privilegeId;
        }

        _directory.User(Admin, "Ralph Admin", RootBu, accessMode: 0, isDisabled: false, isApplication: false, SysAdminRole);
        _directory.User(TestUser, "Test User 1", SiblingBu, accessMode: 0, isDisabled: false, isApplication: false, BasicUserSiblingCopy);
        _directory.User(AppUser, "# mi-bff-api-dev", RootBu, accessMode: 4, isDisabled: false, isApplication: true);

        _directory.Team(SecureDefaultTeam, SecureRecordOwnerTeam.DefaultBusinessUnitName, SecureBu, isDefault: true, teamType: 0);
        _directory.Team(NamedTeam, SecureRecordOwnerTeam.DefaultOwnerTeamName, SecureBu, isDefault: false, teamType: 0, roles: new[] { OwnerRole });
        _directory.Team(SiblingDefaultTeam, "Spaarke Business Unit 1", SiblingBu, isDefault: true, teamType: 0, members: new[] { TestUser });
    }

    [Fact]
    public async Task Run_OnAnIsolatedDirectory_ReportsIsolated_AndLogsNoCriticalLine()
    {
        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Critical);
        _log.Entries.Should().ContainSingle(e => e.Message.Contains("heartbeat status=isolated"))
            .Which.Level.Should().Be(LogLevel.Information);
    }

    [Fact]
    public async Task Run_WhenAUserHasBeenMovedIntoTheSecureBusinessUnit_LogsCriticalNamingThem()
    {
        var moved = Guid.NewGuid();
        _directory.User(moved, "Moved Attorney", SecureBu, accessMode: 0, isDisabled: false, isApplication: false);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain(nameof(SecureBuVerdict.SecureBusinessUnitHasUsers));
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Critical
                                           && e.Message.Contains(nameof(SecureBuVerdict.SecureBusinessUnitHasUsers))
                                           && e.Message.Contains(moved.ToString()));
        _log.Entries.Should().NotContain(e => e.Message.Contains("@example.test") || e.Message.Contains("Moved Attorney"),
            "#2130: a user is named by systemuser id; the Critical line carries no UPN or display name");
    }

    [Fact]
    public async Task Run_WhenTheNamedOwnerTeamHasAnApplicationUserMember_LogsCritical()
    {
        _directory.AddMember(NamedTeam, AppUser);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Critical
                                           && e.Message.Contains(nameof(SecureBuVerdict.OwnerTeamHasMembers))
                                           && e.Message.Contains(AppUser.ToString()));
    }

    [Fact]
    public async Task Run_WhenAHumanReachesTheSecureBusinessUnitByDepth_LogsCritical()
    {
        // Spaarke Basic User's ROOT copy, held directly by a user in root: Deep from an ancestor of the secure BU.
        var paralegal = Guid.NewGuid();
        _directory.User(paralegal, "Root Paralegal", RootBu, accessMode: 0, isDisabled: false, isApplication: false,
            BasicUserRootCopy);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Critical
                                           && e.Message.Contains(nameof(SecureBuVerdict.HumanPrincipalReachesSecureBusinessUnit))
                                           && e.Message.Contains(paralegal.ToString()));
        _log.Entries.Should().NotContain(e => e.Message.Contains("@example.test") || e.Message.Contains("Root Paralegal"),
            "#2130: the Critical line is logged every 15 minutes and names the principal by systemuser id only");
        result.ResultJson.Should().NotContain("@example.test", "#2130: the same messages are returned in ResultJson");
    }

    /// <summary>
    /// UAC 2026-10-26: an owner-accepted role exception (UAC owner round 127) is logged at Information under a fixed prefix, by
    /// systemuser id only, and leaves the run isolated — never a Critical line.
    /// </summary>
    [Fact]
    public async Task Run_WhenAHumanDirectlyHoldsAnAcceptedRoleException_LogsItAtInformation_AndStaysIsolated()
    {
        var analysisRole = Guid.NewGuid();
        var analysisAdmin = Guid.NewGuid();
        _directory.Role(analysisRole, "Spaarke AI Analysis Admin", RootBu, analysisRole);
        _directory.Depth(analysisRole, _codifiedChildPrivileges["sprk_analysis"], PrivilegeDepth.Global);
        _directory.Depth(analysisRole, _codifiedChildPrivileges["sprk_analysisoutput"], PrivilegeDepth.Global);
        _directory.User(analysisAdmin, "Billing Person", RootBu, accessMode: 0, isDisabled: false, isApplication: false, analysisRole);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Critical);
        _log.Entries.Should().ContainSingle(e => e.Message.StartsWith("[SECURE-CENSUS] AcceptedException "))
            .Which.Should().Match<(LogLevel Level, string Message)>(e =>
                e.Level == LogLevel.Information
                && e.Message.Contains($"systemuserId={analysisAdmin}")
                && e.Message.Contains("privileges=prvReadsprk_analysis, prvReadsprk_analysisoutput")
                && e.Message.Contains("UAC owner round 127"));
        _log.Entries.Should().NotContain(e => e.Message.Contains("@example.test") || e.Message.Contains("Billing Person"),
            "#2130: the line names the principal by systemuser id only");
        _log.Entries.Should().ContainSingle(e => e.Message.Contains("heartbeat status=isolated"));
    }

    /// <summary>
    /// #2131 round 1 must-fire, through the production reader: an interactive (access mode 0), enabled, non-application
    /// user whose full name starts with <c>#</c> is human. The old reader also required <c>!name.StartsWith('#')</c> and
    /// so skipped exactly this user.
    /// </summary>
    [Fact]
    public async Task Run_WhenAnInteractiveUserNamedWithAHashReachesByDepth_LogsCritical()
    {
        var guest = Guid.NewGuid();
        _directory.User(guest, "# Guest", RootBu, accessMode: 0, isDisabled: false, isApplication: false, BasicUserRootCopy);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Critical
                                           && e.Message.Contains(nameof(SecureBuVerdict.HumanPrincipalReachesSecureBusinessUnit))
                                           && e.Message.Contains(guest.ToString()));
    }

    [Fact]
    public async Task Run_WhenTheOffendingUserIsOnTheSecondPage_StillFindsThem()
    {
        var secondPage = Guid.NewGuid();
        _directory.User(secondPage, "Second Page User", SecureBu, accessMode: 0, isDisabled: true, isApplication: false);
        _directory.SplitIntoTwoPages("systemuser");

        var result = await RunAsync();

        result.Success.Should().BeFalse("a census that stopped at page one would omit this user and report isolation");
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Critical && e.Message.Contains(secondPage.ToString()));
        _directory.PagesRequested("systemuser").Should().Be(2);
    }

    [Fact]
    public async Task Run_WhenTheSecureBusinessUnitDoesNotExist_IsInert_WarnsAndDoesNotPass()
    {
        _directory.RemoveBusinessUnit(SecureBu);

        var result = await RunAsync();

        result.Success.Should().BeFalse("inert is not a pass");
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Critical, "there is no secure BU whose records could be exposed");
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("heartbeat status=inert"));
    }

    /// <summary>
    /// A second business unit carrying the secure name, listed AFTER the real one, holding a user. A job that graded the
    /// first match would report this directory isolated; it must log CRITICAL and not pass (task 144, verifier round 2).
    /// </summary>
    [Fact]
    public async Task Run_WhenTwoBusinessUnitsCarryTheSecureName_LogsCriticalAndNeverReportsIsolated()
    {
        var secondSecureNamed = Guid.NewGuid();
        _directory.BusinessUnit(secondSecureNamed, SecureRecordOwnerTeam.DefaultBusinessUnitName, SiblingBu);
        _directory.User(Guid.NewGuid(), "Second Unit User", secondSecureNamed, accessMode: 0, isDisabled: false, isApplication: false);

        var result = await RunAsync();

        result.Success.Should().BeFalse("which business unit holds the secure records cannot be decided");
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Critical
                                           && e.Message.Contains(nameof(SecureBuVerdict.SecureBusinessUnitAmbiguous))
                                           && e.Message.Contains(secondSecureNamed.ToString()));
        _log.Entries.Should().NotContain(e => e.Message.Contains("heartbeat status=isolated"));
    }

    /// <summary>
    /// Task 145 (clause 5): the owner role has lost Read on a codified child table (the guide's old strip did exactly
    /// this to sprk_document). The run fails and names the table — at ERROR, not CRITICAL: the gap makes secure-child
    /// writes fail closed, it exposes nothing, and the CRITICAL lines stay the ones that mean a disclosure.
    /// </summary>
    [Fact]
    public async Task Run_WhenTheOwnerRoleLacksACodifiedTable_FailsAndLogsAnErrorNamingIt_NotCritical()
    {
        _directory.RemoveDepth(OwnerRole, _codifiedChildPrivileges["sprk_todo"]);

        var result = await RunAsync();

        result.Success.Should().BeFalse("secure To Dos cannot be owned by the team");
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Error
                                           && e.Message.Contains(nameof(SecureBuVerdict.SecureOwnerRoleLacksCodifiedPrivilege))
                                           && e.Message.Contains("prvReadsprk_Todo"));
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Critical, "a coverage gap is not an exposure");
    }

    /// <summary>
    /// A codified table the environment does not have (not installed there, or renamed) is a clause-5 finding — and
    /// the exposure clauses are STILL graded in the same run: a user moved into the secure BU is still a CRITICAL line.
    /// Throwing instead would blind clauses 1-4 on every run in such an environment.
    /// </summary>
    [Fact]
    public async Task Run_WhenACodifiedPrivilegeDoesNotExistInTheEnvironment_ReportsIt_AndStillGradesTheExposureClauses()
    {
        _directory.RemovePrivilege(_codifiedChildPrivileges["sprk_memo"]);
        var moved = Guid.NewGuid();
        _directory.User(moved, "Moved Attorney", SecureBu, accessMode: 0, isDisabled: false, isApplication: false);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("prvReadsprk_Memo"));
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Critical && e.Message.Contains(moved.ToString()));
    }

    /// <summary>
    /// ebilling-r1 (089a review F3): an NFR-05 depth-list privilege the environment lacks (<c>sprk_storedfile</c>) leaves that
    /// table ungraded. Since task 086 every depth-list entry is codified, so the verdict reaches the job only where clause 5
    /// cannot grade (089a review K6): a second owner role here. It is ONE Error line naming it beside clause 5's role-count
    /// Error, never Critical (neither is an exposure), and the run reports <c>findings</c>, not <c>isolated</c>.
    /// </summary>
    [Fact]
    public async Task Run_WhenADepthListPrivilegeDoesNotExistInTheEnvironment_LogsOneErrorNamingIt_NotCritical()
    {
        _directory.RemovePrivilege(_codifiedChildPrivileges["sprk_storedfile"]);
        var secondOwnerRole = Guid.Parse("00000000-0000-0000-0000-0000000003c2");
        _directory.Role(secondOwnerRole, SecureBuRoleDepthAssertion.SecureOwnerRoleName, SecureBu, secondOwnerRole);

        var result = await RunAsync();

        result.Success.Should().BeFalse("a table whose isolation is unknown is not reported as isolated");
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error
                                                 && e.Message.Contains(nameof(SecureBuVerdict.RestrictedContentPrivilegeNotResolved))
                                                 && e.Message.Contains("prvReadsprk_StoredFile"));
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error
                                                 && e.Message.Contains(nameof(SecureBuVerdict.SecureOwnerRoleLacksCodifiedPrivilege))
                                                 && e.Message.Contains("2 role(s)"));
        _log.Entries.Where(e => e.Level == LogLevel.Error).Should().HaveCount(2);
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Critical, "an ungraded table is not an exposure");
        _log.Entries.Should().ContainSingle(e => e.Message.Contains("heartbeat status=findings"));
    }

    /// <summary>A missing GUARDED privilege still stops the run: clause 1 cannot be graded without it.</summary>
    [Fact]
    public async Task Run_WhenAGuardedPrivilegeDoesNotExistInTheEnvironment_ThrowsRatherThanGrading()
    {
        _directory.RemovePrivilege(PrivMatter);

        var act = () => RunAsync();

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*isolation is unknown*");
        _log.Entries.Should().NotContain(e => e.Message.Contains("heartbeat status=isolated"));
    }

    [Fact]
    public async Task Run_WhenTheCensusCannotBeRead_ThrowsAfterItsHeartbeat_SoTheSchedulerRetries()
    {
        _directory.FailReadsOf("teammembership");

        var act = () => RunAsync();

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*isolation is unknown*");
        _log.Entries.Should().Contain(e => e.Message.Contains("heartbeat status=error"),
            "an attempt that fails still leaves its heartbeat (ADR-036 A1 rule 5)");
        _log.Entries.Should().NotContain(e => e.Message.Contains("heartbeat status=isolated"));
    }

    /// <summary>
    /// Task 260 (ISS-014): the provisioning acceptance route runs <see cref="SecureRecordIsolationCensus"/> directly; the
    /// job runs it through its schedule. Same directory, same status and findings — one census, two runners.
    /// </summary>
    [Theory]
    [InlineData("isolated")]
    [InlineData("findings")]
    [InlineData("inert")]
    public async Task TheJobAndTheAcceptanceRoutesCensus_AgreeOnStatusAndFindings(string shape)
    {
        if (shape == "findings")
            _directory.User(Guid.NewGuid(), "Moved Attorney", SecureBu, accessMode: 0, isDisabled: false, isApplication: false);
        if (shape == "inert")
            _directory.RemoveBusinessUnit(SecureBu);

        var jobResult = await RunAsync();
        var direct = SecureRecordIsolationCensus.ToResult(
            await SecureRecordIsolationCensus.EvaluateAsync(Entities(), new ConfigurationBuilder().Build(), CancellationToken.None));

        using var json = System.Text.Json.JsonDocument.Parse(jobResult.ResultJson!);
        direct.Status.Should().Be(shape);
        json.RootElement.GetProperty("status").GetString().Should().Be(direct.Status);
        json.RootElement.GetProperty("verdict").GetString().Should().Be(direct.Verdict);
        json.RootElement.GetProperty("findings").EnumerateArray()
            .Select(f => (f.GetProperty("verdict").GetString(), f.GetProperty("message").GetString()))
            .Should().Equal(direct.Findings.Select(f => ((string?)f.Verdict, (string?)f.Message)));
    }

    // =====================================================================================================
    // Task 191e (#2179 design 3.8 / 3.15): placement of flagged-external users
    // =====================================================================================================

    private static readonly Guid ExternalBu = Guid.Parse("00000000-0000-0000-0000-0000000001e0");
    private static readonly Guid ExternalDefaultTeam = Guid.Parse("00000000-0000-0000-0000-0000000005e1");
    private static readonly Guid ExternalRole = Guid.Parse("00000000-0000-0000-0000-0000000003e1");
    private static readonly Guid PrivWriteUser = Guid.Parse("00000000-0000-0000-0000-0000000002e1");
    private static readonly Guid Organization = Guid.Parse("00000000-0000-0000-0000-0000000006e1");

    /// <summary>
    /// The unit as task 191d's script makes it, its default team, THE role (Basic Read on matter), the organization row
    /// (hierarchy security off), and one placed flagged user: in the unit, holding only THE role, a member of the default
    /// team only. Returns that user.
    /// </summary>
    private Guid ProvisionExternalUnitWithAPlacedUser()
    {
        _directory.BusinessUnit(ExternalBu, ExternalCollaboratorPlacement.BusinessUnitName, RootBu);
        _directory.Team(ExternalDefaultTeam, ExternalCollaboratorPlacement.BusinessUnitName, ExternalBu, isDefault: true, teamType: 0);
        _directory.Role(ExternalRole, ExternalCollaboratorPlacement.RoleName, ExternalBu, ExternalRole);
        _directory.Depth(ExternalRole, PrivMatter, PrivilegeDepth.Basic);
        _directory.Privilege(PrivWriteUser, ExternalCollaboratorPlacement.WriteUserPrivilege);
        _directory.Set("role", SysAdminRole, "roletemplateid",
            new EntityReference("roletemplate", Sprk.Bff.Api.Infrastructure.ExternalAccess.SecuredColumnReadProof.SystemAdministratorRoleTemplateId));
        _directory.Add(new Entity("organization", Organization)
        {
            ["organizationid"] = Organization,
            ["ishierarchicalsecuritymodelenabled"] = false,
            ["usepositionhierarchy"] = false,
        });

        return PlacedFlaggedUser();
    }

    private Guid PlacedFlaggedUser()
    {
        var user = Guid.NewGuid();
        _directory.User(user, "Outside Counsel", ExternalBu, accessMode: 0, isDisabled: false, isApplication: false, ExternalRole);
        _directory.Flag(user, true);
        _directory.AddMember(ExternalDefaultTeam, user);
        return user;
    }

    private IEnumerable<(LogLevel Level, string Message)> Placement(PlacementDriftKind kind) =>
        _log.Entries.Where(e => e.Message.StartsWith($"[SECURE-CENSUS] Placement {kind}:", StringComparison.Ordinal));

    [Fact]
    public async Task Placement_OnACleanDirectory_HasNoFinding_AndTheRunStaysIsolated()
    {
        ProvisionExternalUnitWithAPlacedUser();

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Critical);
        _log.Entries.Should().ContainSingle(e => e.Message.Contains("heartbeat status=isolated")
                                                 && e.Message.Contains("placementStatus=clean")
                                                 && e.Message.Contains("flaggedUsers=1"))
            .Which.Level.Should().Be(LogLevel.Information);
        using var json = System.Text.Json.JsonDocument.Parse(result.ResultJson!);
        json.RootElement.GetProperty("placement").GetProperty("status").GetString().Should().Be("clean");
    }

    [Fact]
    public async Task Placement_AFlaggedUserOutsideTheUnit_IsCritical()
    {
        ProvisionExternalUnitWithAPlacedUser();
        var outside = Guid.NewGuid();
        _directory.User(outside, "Flagged Partner", SiblingBu, accessMode: 0, isDisabled: false, isApplication: false);
        _directory.Flag(outside, true);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Flagged-user placement");
        Placement(PlacementDriftKind.FlaggedUserOutsideExternalUnit).Should().ContainSingle()
            .Which.Should().Match<(LogLevel Level, string Message)>(e => e.Level == LogLevel.Critical && e.Message.Contains(outside.ToString()));
        _log.Entries.Should().NotContain(e => e.Message.Contains("Flagged Partner") || e.Message.Contains("@example.test"),
            "a finding names the user by systemuser id only");

        // Must-not-fire (second review F2): an ordinary flagged user keeps the "writes on moves it" text.
        Placement(PlacementDriftKind.FlaggedUserOutsideExternalUnit).Single().Message
            .Should().Contain($"{FlaggedUserPlacementJob.WritesEnabledConfigKey} on lets the placement job move it")
            .And.NotContain("never moves this user");
    }

    /// <summary>
    /// Second review F2 (must fire): a flagged user the job never moves (System Administrator directly or through a team,
    /// the Administrative or a non-interactive access mode, an unreadable access mode) is still CRITICAL outside the unit,
    /// but the finding says the job will not move it instead of promising that writes on will.
    /// </summary>
    [Theory]
    [InlineData("admin-direct", "administrator")]
    [InlineData("admin-team", "administrator")]
    [InlineData("mode-1", "administrator")]
    [InlineData("mode-5", "non-interactive")]
    [InlineData("mode-unreadable", "unreadable")]
    public async Task Placement_AFlaggedUserTheJobNeverMoves_IsCritical_AndSaysTheJobWillNotMoveIt(string shape, string why)
    {
        ProvisionExternalUnitWithAPlacedUser();
        var user = Guid.NewGuid();
        _directory.User(user, "Flagged Admin", SiblingBu, accessMode: 0, isDisabled: false, isApplication: false,
            shape == "admin-direct" ? new[] { SysAdminRole } : Array.Empty<Guid>());
        _directory.Flag(user, true);
        if (shape == "admin-team")
        {
            var adminTeam = Guid.NewGuid();
            _directory.Team(adminTeam, "Administrators", SiblingBu, isDefault: false, teamType: 0);
            _directory.AddTeamRole(adminTeam, SysAdminRole);
            _directory.AddMember(adminTeam, user);
        }

        if (shape == "mode-1")
            _directory.Set("systemuser", user, "accessmode", new OptionSetValue(1));
        if (shape == "mode-5")
            _directory.Set("systemuser", user, "accessmode", new OptionSetValue(5));
        if (shape == "mode-unreadable")
            _directory.Set("systemuser", user, "accessmode", null!);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.FlaggedUserOutsideExternalUnit).Should().ContainSingle()
            .Which.Should().Match<(LogLevel Level, string Message)>(e =>
                e.Level == LogLevel.Critical
                && e.Message.Contains(user.ToString())
                && e.Message.Contains($"never moves this user ({why})")
                && e.Message.Contains("clear the sprk_isexternal flag or the role")
                && !e.Message.Contains("lets the placement job move it"));
    }

    /// <summary>
    /// Model 1 must-not-fire (project CLAUDE.md §3): a <c>#EXT#</c> guest whose flag is blank or false is a customer's
    /// licensed core user. Wherever it sits and whatever it holds, it is not graded.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task Placement_AnExtGuestWhoseFlagIsBlankOrFalse_IsNeverAFinding(bool? flag)
    {
        ProvisionExternalUnitWithAPlacedUser();
        var guest = Guid.NewGuid();
        _directory.User(guest, "core#EXT#", SiblingBu, accessMode: 0, isDisabled: false, isApplication: false, BasicUserSiblingCopy);
        _directory.Flag(guest, flag);
        _directory.AddMember(SiblingDefaultTeam, guest);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        _log.Entries.Should().NotContain(e => e.Message.Contains(guest.ToString()));
    }

    [Fact]
    public async Task Placement_ADisabledOrApplicationFlaggedUserOutsideTheUnit_IsNotGraded()
    {
        ProvisionExternalUnitWithAPlacedUser();
        var disabled = Guid.NewGuid();
        var app = Guid.NewGuid();
        _directory.User(disabled, "Former Partner", SiblingBu, accessMode: 0, isDisabled: true, isApplication: false);
        _directory.User(app, "# app", SiblingBu, accessMode: 4, isDisabled: false, isApplication: true);
        _directory.Flag(disabled, true);
        _directory.Flag(app, true);

        var result = await RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task Placement_ARoleAssignedFromAnotherUnit_IsCritical_AndSoIsItsDeepDepth()
    {
        var user = ProvisionExternalUnitWithAPlacedUser();
        _directory.AssignRole(user, BasicUserSiblingCopy);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.RoleFromAnotherUnit).Should().ContainSingle()
            .Which.Message.Should().Contain(user.ToString()).And.Contain(BasicUserSiblingCopy.ToString()).And.Contain(SiblingBu.ToString());
        Placement(PlacementDriftKind.LineageDepthAboveBasic).Should().ContainSingle()
            .Which.Message.Should().Contain("prvReadsprk_Matter=Deep");
    }

    [Fact]
    public async Task Placement_AnotherRoleFromTheUnit_IsCritical()
    {
        var user = ProvisionExternalUnitWithAPlacedUser();
        var basicUserExternalCopy = Guid.NewGuid();
        _directory.Role(basicUserExternalCopy, "Spaarke Basic User", ExternalBu, BasicUserRootRole);
        _directory.AssignRole(user, basicUserExternalCopy);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.UnexpectedRole).Should().ContainSingle()
            .Which.Message.Should().Contain(user.ToString()).And.Contain(basicUserExternalCopy.ToString());
        Placement(PlacementDriftKind.LineageDepthAboveBasic).Should().ContainSingle(
            "the copy carries its root role's Deep depth, read through parentrootroleid");
    }

    [Fact]
    public async Task Placement_TheExternalRoleWidenedAboveBasic_IsCritical()
    {
        var user = ProvisionExternalUnitWithAPlacedUser();
        _directory.RemoveDepth(ExternalRole, PrivMatter);
        _directory.Depth(ExternalRole, PrivMatter, PrivilegeDepth.Global);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.LineageDepthAboveBasic).Should().ContainSingle()
            .Which.Message.Should().Contain(user.ToString()).And.Contain("prvReadsprk_Matter=Global");
    }

    [Fact]
    public async Task Placement_WriteUser_IsCritical_AtAnyDepth()
    {
        var user = ProvisionExternalUnitWithAPlacedUser();
        _directory.Depth(ExternalRole, PrivWriteUser, PrivilegeDepth.Basic);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.WriteUserPrivilege).Should().ContainSingle().Which.Message.Should().Contain(user.ToString());
    }

    [Fact]
    public async Task Placement_ARoleOnTheUnitsDefaultTeam_IsCritical()
    {
        // 191e (defence in depth; fail closed): the unit lookup answers a unit whose default team holds a role as ambiguous;
        // the census reports that once, and still grades every other drift against the one candidate unit.
        ProvisionExternalUnitWithAPlacedUser();
        _directory.AddTeamRole(ExternalDefaultTeam, ExternalRole);
        var outside = OutsideFlaggedUser();

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.UnitAmbiguous).Should().ContainSingle()
            .Which.Message.Should().Contain(ExternalDefaultTeam.ToString()).And.Contain(ExternalRole.ToString());
        Placement(PlacementDriftKind.UnexpectedRole).Should().ContainSingle()
            .Which.Message.Should().Contain(ExternalDefaultTeam.ToString());
        Placement(PlacementDriftKind.FlaggedUserOutsideExternalUnit).Should().ContainSingle()
            .Which.Message.Should().Contain(outside.ToString()).And.Contain("moves nobody");
    }

    [Fact]
    public async Task Placement_TheUnitIsTheConfiguredCustomerUnit_IsOneUnitAmbiguousFinding_AndNothingElseIsGraded()
    {
        // 191e: the customer's own unit is not graded as the isolation unit (defence in depth; fail closed).
        ProvisionExternalUnitWithAPlacedUser();
        OutsideFlaggedUser();

        var result = await RunAsync(customerBusinessUnit: ExternalBu);

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.UnitAmbiguous).Should().ContainSingle()
            .Which.Message.Should().Contain("ExternalAccess:CustomerBusinessUnitId");
        Placement(PlacementDriftKind.FlaggedUserOutsideExternalUnit).Should().BeEmpty();
    }

    private Guid OutsideFlaggedUser()
    {
        var user = Guid.NewGuid();
        _directory.User(user, "Flagged Partner", SiblingBu, accessMode: 0, isDisabled: false, isApplication: false);
        _directory.Flag(user, true);
        return user;
    }

    [Fact]
    public async Task Placement_MembershipOfAnotherOwnerTeam_IsCritical_ButAnAccessTeamIsNot()
    {
        var user = ProvisionExternalUnitWithAPlacedUser();
        var accessTeam = Guid.NewGuid();
        _directory.Team(accessTeam, "Matter access team", SiblingBu, isDefault: false, teamType: 1);
        _directory.AddMember(accessTeam, user);
        _directory.AddMember(SiblingDefaultTeam, user);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.OtherOwnerTeamMembership).Should().ContainSingle()
            .Which.Message.Should().Contain(user.ToString()).And.Contain(SiblingDefaultTeam.ToString());
    }

    [Fact]
    public async Task Placement_ALineageRowOwnedByAFlaggedUserOrTheUnitsTeam_IsCritical()
    {
        var user = ProvisionExternalUnitWithAPlacedUser();
        _directory.Add(new Entity("sprk_document", Guid.NewGuid()) { ["ownerid"] = new EntityReference("systemuser", user) });
        _directory.Add(new Entity("sprk_matter", Guid.NewGuid()) { ["ownerid"] = new EntityReference("team", ExternalDefaultTeam) });
        _directory.Add(new Entity("sprk_matter", Guid.NewGuid()) { ["ownerid"] = new EntityReference("team", SiblingDefaultTeam) });

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        var owned = Placement(PlacementDriftKind.LineageRowOwnedByFlaggedPrincipal).ToList();
        owned.Should().HaveCount(2);
        owned.Should().Contain(e => e.Message.Contains(user.ToString()) && e.Message.Contains("1 sprk_document row(s)"));
        owned.Should().Contain(e => e.Message.Contains(ExternalDefaultTeam.ToString()) && e.Message.Contains("sprk_matter"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Placement_AFlaggedManager_IsCriticalOnlyWhenHierarchySecurityIsOn(bool hierarchyOn)
    {
        var manager = ProvisionExternalUnitWithAPlacedUser();
        _directory.Set("organization", Organization, "ishierarchicalsecuritymodelenabled", hierarchyOn);
        _directory.Set("systemuser", TestUser, "parentsystemuserid", new EntityReference("systemuser", manager));

        var result = await RunAsync();

        if (hierarchyOn)
        {
            result.Success.Should().BeFalse();
            Placement(PlacementDriftKind.FlaggedManagerUnderHierarchySecurity).Should().ContainSingle()
                .Which.Message.Should().Contain(manager.ToString()).And.Contain("manages 1 user(s)");
        }
        else
        {
            result.Success.Should().BeTrue(result.ErrorMessage);
        }
    }

    [Fact]
    public async Task Placement_AFlaggedUserHoldingAPosition_IsCritical_UnderThePositionModel()
    {
        var holder = ProvisionExternalUnitWithAPlacedUser();
        var other = PlacedFlaggedUser();
        _directory.Set("organization", Organization, "ishierarchicalsecuritymodelenabled", true);
        _directory.Set("organization", Organization, "usepositionhierarchy", true);
        var position = Guid.NewGuid();
        _directory.Set("systemuser", holder, "positionid", new EntityReference("position", position));

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.FlaggedManagerUnderHierarchySecurity).Should().ContainSingle()
            .Which.Message.Should().Contain(holder.ToString()).And.Contain(position.ToString()).And.Contain("position model");
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Critical && e.Message.Contains(other.ToString()),
            "a flagged user without a position is not reported");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("ambiguous")]
    public async Task Placement_WithoutExactlyOneExternalRoleInTheUnit_IsOneRoleUnresolvedFinding(string shape)
    {
        ProvisionExternalUnitWithAPlacedUser();
        if (shape == "missing")
            _directory.Set("role", ExternalRole, "name", "Renamed Role");
        else
            _directory.Role(Guid.NewGuid(), ExternalCollaboratorPlacement.RoleName, ExternalBu, ExternalRole);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.RoleUnresolved).Should().ContainSingle()
            .Which.Message.Should().Contain(shape == "missing" ? "has no role" : "more than one role");
    }

    /// <summary>
    /// Review finding 1: a lineage table the environment does not have (no privilege of it returned; querying it throws, as
    /// Dataverse does for an unknown entity) is listed as ungraded at Error, and placement is still graded. Throwing instead
    /// would fail the whole census on every run in such an environment, the secure half included.
    /// </summary>
    [Fact]
    public async Task Placement_ALineageTableTheEnvironmentLacks_IsListedAsUngraded_AndTheRestIsStillGraded()
    {
        var user = ProvisionExternalUnitWithAPlacedUser();
        _directory.RemovePrivilege(_codifiedChildPrivileges["sprk_memo"]);
        _directory.FailReadsOf("sprk_memo");
        _directory.Add(new Entity("sprk_document", Guid.NewGuid()) { ["ownerid"] = new EntityReference("systemuser", user) });

        var result = await RunAsync();

        _log.Entries.Should().NotContain(e => e.Message.Contains("placement census could not be read"));
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains("PlacementTablesNotInEnvironment"))
            .Which.Message.Should().Contain("sprk_memo");
        Placement(PlacementDriftKind.LineageRowOwnedByFlaggedPrincipal).Should().ContainSingle()
            .Which.Message.Should().Contain(user.ToString()).And.Contain("sprk_document");
        using var json = System.Text.Json.JsonDocument.Parse(result.ResultJson!);
        json.RootElement.GetProperty("placement").GetProperty("ungradedTables").EnumerateArray().Select(e => e.GetString())
            .Should().Contain("sprk_memo");
    }

    [Fact]
    public async Task Placement_TwoUnitsOfTheName_IsCritical()
    {
        ProvisionExternalUnitWithAPlacedUser();
        var second = Guid.NewGuid();
        _directory.BusinessUnit(second, ExternalCollaboratorPlacement.BusinessUnitName, SiblingBu);

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        Placement(PlacementDriftKind.UnitAmbiguous).Should().ContainSingle().Which.Message.Should().Contain(second.ToString());
    }

    [Fact]
    public async Task Placement_BeforeTheUnitExists_IsInert_AWarningWithTheCount_NotAFinding()
    {
        var flagged = Guid.NewGuid();
        _directory.User(flagged, "Flagged Partner", SiblingBu, accessMode: 0, isDisabled: false, isApplication: false);
        _directory.Flag(flagged, true);

        var result = await RunAsync();

        result.Success.Should().BeTrue("inert placement is the documented pre-migration state, not drift");
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Critical);
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("PlacementInert")
                                                 && e.Message.Contains("1 flagged-external user(s)"));
    }

    [Fact]
    public async Task Placement_WhenItCannotBeRead_TheRunThrowsAfterItsHeartbeat_AndTheSecureFindingsAreStillLogged()
    {
        ProvisionExternalUnitWithAPlacedUser();
        var moved = Guid.NewGuid();
        _directory.User(moved, "Moved Attorney", SecureBu, accessMode: 0, isDisabled: false, isApplication: false);
        _directory.FailReadsOf("organization");

        var act = () => RunAsync();

        await act.Should().ThrowAsync<InvalidOperationException>();
        _log.Entries.Should().Contain(e => e.Message.Contains("heartbeat status=findings") && e.Message.Contains("placementStatus=error"));
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Critical && e.Message.Contains(moved.ToString()),
            "a placement read failure never blinds the secure census");
    }

    // =====================================================================================================
    // Harness
    // =====================================================================================================

    private IGenericEntityService Entities()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => _directory.Answer(query));
        return entities.Object;
    }

    private Task<JobRunResult> RunAsync(Guid? customerBusinessUnit = null)
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => _directory.Answer(query));

        // The job resolves its Dataverse seam per run from a scope, as the sibling jobs do.
        var services = new ServiceCollection();
        services.AddSingleton(entities.Object);

        var job = new SecureRecordIsolationCensusJob(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                // 191e: ExternalAccess:CustomerBusinessUnitId, unset unless a test names it.
                ["ExternalAccess:CustomerBusinessUnitId"] = customerBusinessUnit?.ToString(),
            }).Build(), // otherwise the compiled default names
            new FakeTimeProvider(),
            _log);

        return job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), "corr-144", JobRunTrigger.ManualAdmin, new Dictionary<string, object>()),
            CancellationToken.None);
    }

    /// <summary>
    /// The directory, answering each query by entity name with the SDK's attribute types. It evaluates the one kind of
    /// condition the reader uses to narrow (<c>In</c> on privilege names and privilege ids) and serves paging.
    /// </summary>
    private sealed class Directory
    {
        private readonly Dictionary<string, List<Entity>> _rows = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _twoPages = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _failing = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _pagesRequested = new(StringComparer.OrdinalIgnoreCase);

        private List<Entity> Rows(string entity) =>
            _rows.TryGetValue(entity, out var rows) ? rows : _rows[entity] = new List<Entity>();

        public void BusinessUnit(Guid id, string name, Guid? parent)
        {
            var row = new Entity("businessunit", id) { ["businessunitid"] = id, ["name"] = name };
            if (parent is { } p) row["parentbusinessunitid"] = new EntityReference("businessunit", p);
            Rows("businessunit").Add(row);
        }

        public void RemoveBusinessUnit(Guid id) => Rows("businessunit").RemoveAll(r => r.Id == id);

        public void Privilege(Guid id, string name) =>
            Rows("privilege").Add(new Entity("privilege", id) { ["privilegeid"] = id, ["name"] = name });

        public void RemovePrivilege(Guid id) => Rows("privilege").RemoveAll(r => r.Id == id);

        public void RemoveDepth(Guid rootRole, Guid privilege) =>
            Rows("roleprivileges").RemoveAll(r => (Guid)r["roleid"] == rootRole && (Guid)r["privilegeid"] == privilege);

        public void Role(Guid id, string name, Guid businessUnit, Guid rootRole) =>
            Rows("role").Add(new Entity("role", id)
            {
                ["roleid"] = id,
                ["name"] = name,
                ["businessunitid"] = new EntityReference("businessunit", businessUnit),
                ["parentrootroleid"] = new EntityReference("role", rootRole)
            });

        public void Depth(Guid rootRole, Guid privilege, PrivilegeDepth depth) =>
            Rows("roleprivileges").Add(new Entity("roleprivileges", Guid.NewGuid())
            {
                ["roleid"] = rootRole,
                ["privilegeid"] = privilege,
                ["privilegedepthmask"] = (int)depth
            });

        public void User(Guid id, string name, Guid businessUnit, int accessMode, bool isDisabled, bool isApplication,
            params Guid[] roles)
        {
            var row = new Entity("systemuser", id)
            {
                ["systemuserid"] = id,
                ["fullname"] = name,
                ["domainname"] = name.Replace(" ", ".", StringComparison.Ordinal) + "@example.test",
                ["accessmode"] = new OptionSetValue(accessMode),
                ["isdisabled"] = isDisabled,
                ["businessunitid"] = new EntityReference("businessunit", businessUnit)
            };
            if (isApplication) row["applicationid"] = Guid.NewGuid();
            Rows("systemuser").Add(row);

            foreach (var role in roles)
            {
                Rows("systemuserroles").Add(new Entity("systemuserroles", Guid.NewGuid())
                {
                    ["systemuserid"] = id,
                    ["roleid"] = role
                });
            }
        }

        public void Team(Guid id, string name, Guid businessUnit, bool isDefault, int teamType,
            Guid[]? roles = null, Guid[]? members = null)
        {
            Rows("team").Add(new Entity("team", id)
            {
                ["teamid"] = id,
                ["name"] = name,
                ["isdefault"] = isDefault,
                ["teamtype"] = new OptionSetValue(teamType),
                ["businessunitid"] = new EntityReference("businessunit", businessUnit)
            });

            foreach (var role in roles ?? Array.Empty<Guid>())
            {
                Rows("teamroles").Add(new Entity("teamroles", Guid.NewGuid()) { ["teamid"] = id, ["roleid"] = role });
            }

            foreach (var member in members ?? Array.Empty<Guid>())
            {
                AddMember(id, member);
            }
        }

        /// <summary>Task 191e: sets (or, with null, removes) a user's stored <c>sprk_isexternal</c>.</summary>
        public void Flag(Guid user, bool? value)
        {
            var row = Rows("systemuser").Single(r => r.Id == user);
            if (value is null) row.Attributes.Remove(ExternalCollaboratorPlacement.IsExternalColumn);
            else row[ExternalCollaboratorPlacement.IsExternalColumn] = value.Value;
        }

        /// <summary>Task 191e: sets one column of an existing row.</summary>
        public void Set(string entity, Guid id, string column, object value) => Rows(entity).Single(r => r.Id == id)[column] = value;

        /// <summary>Task 191e: assigns a role copy to a user directly.</summary>
        public void AssignRole(Guid user, Guid role) =>
            Rows("systemuserroles").Add(new Entity("systemuserroles", Guid.NewGuid()) { ["systemuserid"] = user, ["roleid"] = role });

        /// <summary>Task 191e: gives a team a role copy.</summary>
        public void AddTeamRole(Guid team, Guid role) =>
            Rows("teamroles").Add(new Entity("teamroles", Guid.NewGuid()) { ["teamid"] = team, ["roleid"] = role });

        /// <summary>Task 191e: adds any row (lineage rows, the organization).</summary>
        public void Add(Entity row) => Rows(row.LogicalName).Add(row);

        public void AddMember(Guid team, Guid user) =>
            Rows("teammembership").Add(new Entity("teammembership", Guid.NewGuid())
            {
                ["teamid"] = team,
                ["systemuserid"] = user
            });

        public void SplitIntoTwoPages(string entity) => _twoPages.Add(entity);

        public void FailReadsOf(string entity) => _failing.Add(entity);

        public int PagesRequested(string entity) => _pagesRequested.TryGetValue(entity, out var n) ? n : 0;

        public EntityCollection Answer(QueryExpression query)
        {
            var entity = query.EntityName;
            if (_failing.Contains(entity))
            {
                throw new InvalidOperationException($"Test: {entity} is not readable.");
            }

            // Pages of the UNFILTERED read only (the secure census's directory reads): task 191e's placement census also
            // reads systemuser, filtered on the flag, and must not change what the paging test counts.
            if (query.Criteria.Conditions.Count == 0)
                _pagesRequested[entity] = PagesRequested(entity) + 1;

            // Every condition, evaluated as Dataverse does (task 191e: the placement reads use Equal, Null and In on lookups).
            IEnumerable<Entity> rows = Rows(entity)
                .Where(r => query.Criteria.Conditions.All(c => FakeConditions.Matches(r, c)));

            var all = rows.ToList();
            if (!_twoPages.Contains(entity) || all.Count < 2)
            {
                return new EntityCollection(all) { MoreRecords = false };
            }

            // Two pages: the LAST row arrives only on page 2.
            var firstPage = query.PageInfo?.PageNumber is null or 1;
            return firstPage
                ? new EntityCollection(all.Take(all.Count - 1).ToList()) { MoreRecords = true, PagingCookie = "page-1" }
                : new EntityCollection(all.Skip(all.Count - 1).ToList()) { MoreRecords = false };
        }
    }

    /// <summary>Captures every log line the job writes.</summary>
    private sealed class CapturingLogger : ILogger<SecureRecordIsolationCensusJob>
    {
        private readonly List<(LogLevel Level, string Message)> _entries = new();

        public IReadOnlyList<(LogLevel Level, string Message)> Entries => _entries;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => _entries.Add((logLevel, formatter(state, exception)));
    }
}
