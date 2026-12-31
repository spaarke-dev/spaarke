// -----------------------------------------------------------------------------
// FakeSecureRecordSetupDataverse.cs
//
// T256 (H7b) — the test implementation of ISecureRecordSetupDataverse (ADR-010: production + fake): a small in-memory
// Dataverse environment that behaves the way unified-access-control-r2 recorded the real one behaving
// (SECURE-PROJECT-ENVIRONMENT-SETUP.md §5.4–§5.5):
//   - creating a business unit creates its default team, which may arrive holding System Administrator;
//   - creating a role silently adds platform privileges at Global (SDK/plugin reads + the SharePoint four);
//   - AddPrivilegesRole adds what was asked at Basic AND re-injects the SharePoint four.
//   - (#2429, H7c) creating a role copies it into every unit below the one it is created in (Dataverse's role copies,
//     each with the new role as its parent root role), and creating an owner team may add the caller as a member;
//   - (#2429) a role's isinherited defaults to 1 (Dataverse's default) unless it was created or set with another value,
//     and setting it on the root role sets it on every copy; the organization row's orgdborgsettings can be rewritten by
//     the platform on a write (ISS-053: Dataverse adds companion elements) or by another actor between two reads.
// Every write is counted, so "a second run writes nothing" and "a dry run writes nothing" are assertions, not hopes.
// No HTTP, no Moq (ADR-038).
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;

public sealed class FakeSecureRecordSetupDataverse : ISecureRecordSetupDataverse
{
    internal const string SystemAdministrator = "System Administrator";

    // ---- platform privileges the real environment injects (guide §5.4) ----
    internal static readonly (Guid Id, string Name)[] InjectedOnCreate =
    [
        (G("0001"), "prvReadSdkMessage"), (G("0002"), "prvReadSdkMessageProcessingStep"),
        (G("0003"), "prvReadSdkMessageProcessingStepImage"), (G("0004"), "prvReadPluginAssembly"),
        (G("0005"), "prvReadPluginType"), (G("0006"), "prvReadSharePointData"), (G("0007"), "prvWriteSharePointData"),
        (G("0008"), "prvCreateSharePointData"), (G("0009"), "prvReadSharePointDocument"),
    ];

    internal static readonly (Guid Id, string Name)[] SharePointFour = InjectedOnCreate[5..];

    private static Guid G(string suffix) => Guid.Parse($"99999999-0000-0000-0000-00000000{suffix}");

    // ---- state ----
    internal bool ShareToPreviousOwnerOnAssign { get; set; }
    internal bool NoAccessEntryPresent { get; set; } = true;
    internal bool NewUnitDefaultTeamGetsSystemAdministrator { get; set; } = true;
    internal bool AddPrivilegesIsIgnored { get; set; }
    internal bool SetColumnFalseIsIgnored { get; set; }

    /// <summary>Team-role disassociations are accepted but do not stick (verify-phase tests).</summary>
    internal bool TeamRoleDisassociationsIgnored { get; set; }

    /// <summary>Team-role associations are accepted but do not stick (S25 verify-phase test).</summary>
    internal bool TeamRoleAssociationsIgnored { get; set; }

    /// <summary>User-role associations are accepted but do not stick (S23 verify-phase test).</summary>
    internal bool UserRoleAssociationsIgnored { get; set; }

    /// <summary>User-role associations of these users are accepted but do not stick (S23/S24 verify-phase tests).</summary>
    internal HashSet<Guid> UserRoleAssociationsIgnoredFor { get; } = [];

    /// <summary>Profiles whose user/team associations are accepted but do not stick (verify-phase tests).</summary>
    internal HashSet<Guid> ProfileAssociationsIgnored { get; } = [];

    internal List<SecureSetupBusinessUnit> Units { get; } = [];
    internal Dictionary<Guid, Guid> UserUnit { get; } = [];
    internal List<SecureSetupTeam> Teams { get; } = [];

    /// <summary>#2429 (H7c): a team's <c>teamtype</c>; absent = 0 (Owner).</summary>
    internal Dictionary<Guid, int> TeamTypes { get; } = [];

    /// <summary>#2429 (H7c): creating a role copies it into every unit below (false: the copies never appear).</summary>
    internal bool RoleCopiesOnCreate { get; set; } = true;

    /// <summary>#2429 (H7c): a member the platform adds to every owner team it creates (the script removes it), or none.</summary>
    internal Guid? CreateOwnerTeamAddsMember { get; set; }

    /// <summary>#2429 (H7c): a role's isinherited where it is not Dataverse's default 1 (null = the row carries none).</summary>
    internal Dictionary<Guid, int?> RoleIsInherited { get; } = [];

    /// <summary>#2429 (H7c): SetRoleIsInherited is accepted but does not stick (verify-phase tests).</summary>
    internal bool SetRoleIsInheritedIgnored { get; set; }

    /// <summary>#2429 (H7c): privileges a user holds besides those of its roles and its teams' roles (e.g. the billing-admin marker).</summary>
    internal Dictionary<Guid, List<string>> UserExtraPrivileges { get; } = [];

    /// <summary>#2429 (H7c): the organization row.</summary>
    internal Guid OrganizationId { get; } = Guid.Parse("0a000000-0000-0000-0000-0000000000a1");
    internal string? OrgDbOrgSettings { get; set; } = "<OrgSettings><IsAuditEnabled>true</IsAuditEnabled></OrgSettings>";

    /// <summary>#2429 (H7c): runs before the Nth (1-based) organization read returns — another actor's write between two reads.</summary>
    internal Action<int>? OnOrganizationRead { get; set; }
    internal int OrganizationReads { get; private set; }

    /// <summary>#2429 (H7c): what the platform stores for a written orgdborgsettings (default: the value as written).</summary>
    internal Func<string, string>? OrgWriteEffect { get; set; }

    /// <summary>H7c: a name Dataverse's own match answers with another unit (a renamed or misnamed one).</summary>
    internal Dictionary<string, Guid> UnitsFoundByName { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>#2429 (H7c): RemoveMembersTeam is accepted but does not stick (verify-phase tests).</summary>
    internal bool RemoveTeamMembersIgnored { get; set; }

    /// <summary>S31: RemovePrivilegeRole of these privileges is accepted but does not stick (strip-incomplete tests).</summary>
    internal HashSet<Guid> RemovePrivilegeIgnoredFor { get; } = [];
    internal Dictionary<Guid, HashSet<Guid>> TeamMembers { get; } = [];
    internal List<SecureSetupRole> Roles { get; } = [];
    internal Dictionary<Guid, Dictionary<Guid, (string Name, string Depth)>> RolePrivileges { get; } = [];
    internal Dictionary<Guid, HashSet<Guid>> TeamRoles { get; } = [];
    internal Dictionary<Guid, HashSet<Guid>> UserRoles { get; } = [];
    internal Dictionary<string, List<SecureSetupPrivilege>> TableReadPrivileges { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, List<Guid>> Profiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<Guid, HashSet<Guid>> ProfileTeams { get; } = [];
    internal Dictionary<Guid, HashSet<Guid>> ProfileUsers { get; } = [];
    internal Dictionary<Guid, Guid?> UserApplicationId { get; } = [];
    /// <summary>Field permissions per column logical name (as Dataverse filters <c>fieldpermissions</c> by attributelogicalname).</summary>
    internal Dictionary<string, List<SecureSetupFieldPermission>> FieldPermissionsByColumn { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The <c>sprk_issecure</c> permissions (S14).</summary>
    internal List<SecureSetupFieldPermission> FieldPermissions => ColumnPermissions(SecureRecordSetupProcedure.SecureFlagColumn);

    /// <summary><c>IsSecured</c> per <c>"table.column"</c> (see <see cref="ColumnKey"/>); absent = no such column.</summary>
    internal Dictionary<string, bool?> SecuredColumns { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>S22: a column's audit / Advanced Find settings per <c>"table.column"</c> where a test sets them; a column the environment has defaults to both off.</summary>
    internal Dictionary<string, SecureSetupAttributeExposure?> ColumnExposure { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, HashSet<Guid>> NullFlagRows { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal int Reads { get; private set; }
    internal List<string> Writes { get; } = [];

    /// <summary>Optional fault: thrown by every member whose name the predicate accepts.</summary>
    internal Func<string, Exception?>? Fault { get; set; }

    /// <summary>Optional fault for ONE profile's member list: ("users" or "teams", profile id).</summary>
    internal Func<string, Guid, Exception?>? ProfileMembersFault { get; set; }

    /// <summary>Optional: runs after each recorded write - a change another actor makes between the read and the re-read.</summary>
    internal Action<string>? OnWrite { get; set; }

    /// <summary>Optional fault thrown by <c>IsAttributeSecuredAsync</c> for the <c>"table.column"</c> keys the predicate accepts.</summary>
    internal Func<string, Exception?>? ColumnReadFault { get; set; }

    internal Guid RootUnitId { get; private set; }
    internal Guid RootDefaultTeamId { get; private set; }

    /// <summary>T259: the customer's own unit (H10) — a direct child of the root, holding both BFF application users.</summary>
    internal Guid CustomerUnitId { get; private set; }
    internal Guid CustomerDefaultTeamId { get; private set; }
    internal const string CustomerUnitName = "Acme Corporation";
    internal Guid ReaderProfileId { get; private set; }
    internal Guid WriterProfileId { get; private set; }
    internal Guid SystemAdministratorProfileId { get; private set; }
    internal Guid LinkReaderProfileId { get; private set; }
    internal Guid LinkWriterProfileId { get; private set; }
    internal Guid StandingGrantProfileId { get; private set; }
    internal Guid AccessAdministratorRoleId { get; private set; }
    internal Guid CoreUserRoleId { get; private set; }
    internal Guid NoAccessEntryReadPrivilegeId { get; private set; }
    /// <summary>S23: the SpaarkeMaster role as the import leaves it - the root copy and the customer unit's copy (a replica of it).</summary>
    internal Guid RootOntologyRoleId { get; private set; }
    internal Guid OntologyRoleId { get; private set; }
    internal Guid BffAppUser { get; } = Guid.Parse("b0000000-0000-0000-0000-0000000000f1");
    internal Guid MiAppUser { get; } = Guid.Parse("b0000000-0000-0000-0000-0000000000f2");

    /// <summary>T266 S24 (#2605): H10's ontology writer application user, holding no role — since task 267 ALONE in its own unit.</summary>
    internal Guid WriterAppUser { get; } = Guid.Parse("b0000000-0000-0000-0000-0000000000f3");

    /// <summary>Task 267 (#2618): the writer's own unit "Spaarke Ontology Writer" (H10) — a direct child of the root.</summary>
    internal Guid WriterUnitId { get; private set; }
    internal Guid WriterDefaultTeamId { get; private set; }

    /// <summary>Task 267: the writer unit's copy of "Spaarke Ontology Service" (Dataverse copies root roles into every unit).</summary>
    internal Guid WriterOntologyRoleId { get; private set; }

    /// <summary>Task 267 S25: "Spaarke Basic User" as SpaarkeMaster ships it — the root copy and the customer unit's copy.</summary>
    internal Guid RootBasicUserRoleId { get; private set; }
    internal Guid BasicUserRoleId { get; private set; }

    /// <summary>DEF-059 S29: "Spaarke Decision Record Reader" - the root copy, the customer unit's copy and the writer unit's copy.</summary>
    internal Guid RootDecisionReaderRoleId { get; private set; }
    internal Guid DecisionReaderRoleId { get; private set; }
    internal Guid WriterDecisionReaderRoleId { get; private set; }
    internal Guid OntologyWriterFieldWritersProfileId { get; private set; }
    internal Guid OntologyWriterFirmReasonProfileId { get; private set; }
    internal Guid OntologyWriterIpRightProfileId { get; private set; }
    internal static readonly string[] LockedTables = ["sprk_invoice", "sprk_matter", "sprk_project", "sprk_workassignment"];

    /// <summary>
    /// A freshly provisioned environment after H6: one root unit and its default team (holding no role), the package's
    /// metadata for every table of <paramref name="roleSet"/>, the two BFF-managed profiles with their sprk_issecure
    /// permissions on four tables (secured), the two identity-link profiles with their permissions on
    /// contact.sprk_externalobjectid and systemuser.sprk_primarycontact (secured) exactly as SpaarkeMaster ships them, the
    /// platform System Administrator profile (read/create/update on every secured column, as the platform grants it),
    /// and H10's two BFF application users IN the customer's own unit (T259 — a direct child of the root, with its default
    /// team), the ontology writer's application user (T266, holding no role) alone in ITS own unit "Spaarke Ontology Writer"
    /// (task 267 — a direct child of the root, with its default team and its copy of "Spaarke Ontology Service"), the two
    /// ontology-writer profiles with no members, and "Spaarke Basic User" (Deep Read on every codified table, as
    /// SpaarkeMaster ships it) in the root and the customer unit, held by no team.
    /// </summary>
    internal static FakeSecureRecordSetupDataverse NewEnvironment(SecureRecordOwnerRoleSet roleSet)
    {
        var dv = new FakeSecureRecordSetupDataverse();
        dv.RootUnitId = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(dv.RootUnitId, "spaarke-acme", null));
        dv.RootDefaultTeamId = dv.AddTeam(dv.RootUnitId, "spaarke-acme", isDefault: true);

        foreach (var table in roleSet.Tables)
        {
            dv.TableReadPrivileges[table.LogicalName] = [new SecureSetupPrivilege(Guid.NewGuid(), table.PrivilegeName)];
        }

        dv.ReaderProfileId = dv.AddProfile(SecureRecordSetupProcedure.ReaderProfileName);
        dv.WriterProfileId = dv.AddProfile(SecureRecordSetupProcedure.WriterProfileName);
        dv.SystemAdministratorProfileId = dv.AddProfile(SecureRecordSetupProcedure.SystemAdministratorProfileName,
            SecureRecordSetupProcedure.SystemAdministratorFieldSecurityProfileId);
        foreach (var table in LockedTables)
        {
            dv.FieldPermissions.Add(new SecureSetupFieldPermission(dv.ReaderProfileId, table, 4, 0, 0));
            dv.FieldPermissions.Add(new SecureSetupFieldPermission(dv.WriterProfileId, table, 4, 4, 4));
            dv.FieldPermissions.Add(new SecureSetupFieldPermission(dv.SystemAdministratorProfileId, table, 4, 4, 4));
            dv.SecuredColumns[ColumnKey(table, SecureRecordSetupProcedure.SecureFlagColumn)] = true;
            dv.NullFlagRows[table] = [];
        }

        dv.LinkReaderProfileId = dv.AddProfile(SecureRecordSetupProcedure.IdentityLinkReaderProfileName);
        dv.LinkWriterProfileId = dv.AddProfile(SecureRecordSetupProcedure.IdentityLinkWriterProfileName);
        foreach (var (table, column) in SecureRecordSetupProcedure.IdentityLinkColumns)
        {
            var permissions = dv.ColumnPermissions(column);
            permissions.Add(new SecureSetupFieldPermission(dv.LinkReaderProfileId, table, 4, 0, 0));
            permissions.Add(new SecureSetupFieldPermission(dv.LinkWriterProfileId, table, 4, 4, 4));
            permissions.Add(new SecureSetupFieldPermission(dv.SystemAdministratorProfileId, table, 4, 4, 4));
            dv.SecuredColumns[ColumnKey(table, column)] = true;
        }

        // Task 268 (ebilling task 166, EB-D-200): the invoice amounts and firm as SpaarkeMaster ships them (secured; Readers
        // 4/0/0, Writers 4/4/4, plus the platform's System Administrator profile).
        foreach (var column in SecureRecordSetupProcedure.InvoiceMoneyColumns)
        {
            var permissions = dv.ColumnPermissions(column);
            permissions.Add(new SecureSetupFieldPermission(dv.ReaderProfileId, SecureRecordSetupProcedure.InvoiceMoneyTable, 4, 0, 0));
            permissions.Add(new SecureSetupFieldPermission(dv.WriterProfileId, SecureRecordSetupProcedure.InvoiceMoneyTable, 4, 4, 4));
            permissions.Add(new SecureSetupFieldPermission(dv.SystemAdministratorProfileId, SecureRecordSetupProcedure.InvoiceMoneyTable, 4, 4, 4));
            dv.SecuredColumns[ColumnKey(SecureRecordSetupProcedure.InvoiceMoneyTable, column)] = true;
        }

        // Task 270: the invoice-family links (#2799) and the nine message-access columns (field-mapping 054b, 056b; word-add-in-r1 154) as a
        // release carrying all the locks ships them (SpaarkeMaster 1.3.7.0 on; 1.3.6.0 lacks the retry marker). RemoveColumn shapes an older release.
        foreach (var (table, column) in SecureRecordSetupProcedure.InvoiceFamilyLinkColumns.Concat(SecureRecordSetupProcedure.MessageAccessColumns))
        {
            dv.SeedBffManagedLock(table, column);
        }

        // ISS-020: the standing-grant profile as SpaarkeMaster ships it (Read/Create/Update on contact.sprk_standinggrant,
        // the column secured, no members) ...
        dv.StandingGrantProfileId = dv.AddProfile(SecureRecordSetupProcedure.StandingGrantProfileName);
        dv.ColumnPermissions(SecureRecordSetupProcedure.StandingGrantColumn).Add(
            new SecureSetupFieldPermission(dv.StandingGrantProfileId, SecureRecordSetupProcedure.StandingGrantTable, 4, 4, 4));
        dv.SecuredColumns[ColumnKey(SecureRecordSetupProcedure.StandingGrantTable, SecureRecordSetupProcedure.StandingGrantColumn)] = true;

        // #2317: the access level as SpaarkeMaster ships it with the standing-grant lock (secured; Standing Grant Administrators
        // 4/4/4, Readers 4/0/0, Writers 4/0/4, plus the platform's System Administrator profile).
        var levelPermissions = dv.ColumnPermissions(SecureRecordSetupProcedure.AccessLevelColumn);
        levelPermissions.Add(new SecureSetupFieldPermission(dv.StandingGrantProfileId, SecureRecordSetupProcedure.StandingGrantTable, 4, 4, 4));
        levelPermissions.Add(new SecureSetupFieldPermission(dv.ReaderProfileId, SecureRecordSetupProcedure.StandingGrantTable, 4, 0, 0));
        levelPermissions.Add(new SecureSetupFieldPermission(dv.WriterProfileId, SecureRecordSetupProcedure.StandingGrantTable, 4, 0, 4));
        levelPermissions.Add(new SecureSetupFieldPermission(dv.SystemAdministratorProfileId, SecureRecordSetupProcedure.StandingGrantTable, 4, 4, 4));
        dv.SecuredColumns[ColumnKey(SecureRecordSetupProcedure.StandingGrantTable, SecureRecordSetupProcedure.AccessLevelColumn)] = true;

        // ISS-025: contact.sprk_externalinvitedon as SpaarkeMaster 1.2.2.0 ships it (secured; Readers 4/0/0, Writers 4/4/4, plus
        // the platform's System Administrator profile). sprk_externalinvitecodehash is NOT there yet (UAC task 185 ships later):
        // see AddInviteCodeHash.
        var markerPermissions = dv.ColumnPermissions(SecureRecordSetupProcedure.InviteMarkerColumn);
        markerPermissions.Add(new SecureSetupFieldPermission(dv.ReaderProfileId, SecureRecordSetupProcedure.InviteTable, 4, 0, 0));
        markerPermissions.Add(new SecureSetupFieldPermission(dv.WriterProfileId, SecureRecordSetupProcedure.InviteTable, 4, 4, 4));
        markerPermissions.Add(new SecureSetupFieldPermission(dv.SystemAdministratorProfileId, SecureRecordSetupProcedure.InviteTable, 4, 4, 4));
        dv.SecuredColumns[ColumnKey(SecureRecordSetupProcedure.InviteTable, SecureRecordSetupProcedure.InviteMarkerColumn)] = true;

        // ... and task 154's role split as it ships: the Access Administrator holds Read on No Access entries at Global
        // (root unit), Spaarke Core User holds none.
        var entryRead = new SecureSetupPrivilege(Guid.NewGuid(), "prvReadsprk_noaccessentry");
        dv.NoAccessEntryReadPrivilegeId = entryRead.Id;
        dv.TableReadPrivileges[SecureRecordSetupProcedure.NoAccessEntryTable] = [entryRead];
        dv.AccessAdministratorRoleId = dv.AddRole(dv.RootUnitId, SecureRecordSetupProcedure.AccessAdministratorRoleName);
        dv.RolePrivileges[dv.AccessAdministratorRoleId][entryRead.Id] = (entryRead.Name, "Global");
        dv.CoreUserRoleId = dv.AddRole(dv.RootUnitId, SecureRecordSetupProcedure.CoreUserRoleName);

        dv.RootOntologyRoleId = dv.AddRole(dv.RootUnitId, SecureRecordSetupProcedure.OntologyServiceRoleName);
        dv.UserApplicationId[dv.BffAppUser] = Guid.NewGuid();
        dv.UserApplicationId[dv.MiAppUser] = Guid.NewGuid();
        dv.UserApplicationId[dv.WriterAppUser] = Guid.NewGuid();
        dv.CustomerUnitId = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(dv.CustomerUnitId, CustomerUnitName, dv.RootUnitId));
        dv.CustomerDefaultTeamId = dv.AddTeam(dv.CustomerUnitId, CustomerUnitName, isDefault: true);
        dv.UserUnit[dv.BffAppUser] = dv.CustomerUnitId;
        dv.UserUnit[dv.MiAppUser] = dv.CustomerUnitId;
        dv.WriterUnitId = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(dv.WriterUnitId, SecureRecordSetupProcedure.OntologyWriterBusinessUnitName, dv.RootUnitId));
        dv.WriterDefaultTeamId = dv.AddTeam(dv.WriterUnitId, SecureRecordSetupProcedure.OntologyWriterBusinessUnitName, isDefault: true);
        dv.UserUnit[dv.WriterAppUser] = dv.WriterUnitId;
        dv.OntologyWriterFieldWritersProfileId = dv.AddProfile(SecureRecordSetupProcedure.OntologyWriterFieldWritersProfileName);
        dv.OntologyWriterFirmReasonProfileId = dv.AddProfile(SecureRecordSetupProcedure.OntologyWriterFirmReasonProfileName);
        dv.OntologyWriterIpRightProfileId = dv.AddProfile(SecureRecordSetupProcedure.OntologyWriterIpRightProfileName);
        dv.SeedMonitoringFlagProfiles();
        dv.OntologyRoleId = dv.AddRole(dv.CustomerUnitId, SecureRecordSetupProcedure.OntologyServiceRoleName, parentRootRoleId: dv.RootOntologyRoleId);
        dv.WriterOntologyRoleId = dv.AddRole(dv.WriterUnitId, SecureRecordSetupProcedure.OntologyServiceRoleName, parentRootRoleId: dv.RootOntologyRoleId);

        // By the name SpaarkeMaster ships (not the constant), so S25's tests fail if the procedure ever names another role.
        dv.RootBasicUserRoleId = dv.AddRole(dv.RootUnitId, "Spaarke Basic User");
        dv.BasicUserRoleId = dv.AddRole(dv.CustomerUnitId, "Spaarke Basic User", parentRootRoleId: dv.RootBasicUserRoleId);
        foreach (var basicUser in new[] { dv.RootBasicUserRoleId, dv.BasicUserRoleId })
        {
            foreach (var privilege in roleSet.Tables.SelectMany(table => dv.TableReadPrivileges[table.LogicalName]))
            {
                dv.RolePrivileges[basicUser][privilege.Id] = (privilege.Name, "Deep");
            }
        }

        // DEF-059 S29: "Spaarke Decision Record Reader" as SpaarkeMaster 1.3.1.0 ships it - exactly Read on sprk_decisionrecord
        // at Global in the root unit, copied into the customer and writer units, held by nobody. By the shipped name and
        // privilege (not the constants), so the S29 tests fail if the procedure ever names another role or privilege.
        dv.RootDecisionReaderRoleId = dv.AddRole(dv.RootUnitId, "Spaarke Decision Record Reader");
        dv.DecisionReaderRoleId = dv.AddRole(dv.CustomerUnitId, "Spaarke Decision Record Reader", parentRootRoleId: dv.RootDecisionReaderRoleId);
        dv.WriterDecisionReaderRoleId = dv.AddRole(dv.WriterUnitId, "Spaarke Decision Record Reader", parentRootRoleId: dv.RootDecisionReaderRoleId);
        dv.RolePrivileges[dv.RootDecisionReaderRoleId][Guid.NewGuid()] = ("prvReadsprk_DecisionRecord", "Global");
        dv.SeedExternalCollaboratorMetadata(ExternalCollaboratorRoleDefinition.Embedded);
        return dv;
    }

    // ---- S32: the monitoring-flag profiles, by the names, tables and rights SpaarkeMaster ships (literals, not the constants) ----

    internal const string MonitoringFlagColumn = "sprk_dontmonitor";

    internal static readonly string[] MonitoringFlagTables =
    [
        "sprk_budget", "sprk_budgetrevision", "sprk_servicerequest", "sprk_todo", "sprk_workassignment",
        "sprk_project", "sprk_matter", "sprk_event", "sprk_communication", "sprk_invoice",
    ];

    internal Guid MonitoringReaderProfileId { get; private set; }
    internal Guid MonitoringWriterProfileId { get; private set; }
    internal Guid MonitoringStampProfileId { get; private set; }

    /// <summary>S32: permissions on other columns, and "read unmasked" grants, by profile (added to the ones on the column).</summary>
    internal List<(Guid ProfileId, SecureSetupProfileFieldPermission Permission)> ExtraProfilePermissions { get; } = [];

    /// <summary>S32: a second systemuser with the application id of the key.</summary>
    internal Dictionary<Guid, Guid> SecondUserWithApplicationId { get; } = [];

    /// <summary>S32: what H7b hands the procedure (user id to application id).</summary>
    internal Dictionary<Guid, Guid> ApplicationIds => new[] { BffAppUser, MiAppUser, WriterAppUser }.ToDictionary(u => u, u => UserApplicationId[u]!.Value);

    private void SeedMonitoringFlagProfiles()
    {
        MonitoringReaderProfileId = AddProfile("Spaarke Monitoring Flag Reader");
        MonitoringWriterProfileId = AddProfile("Spaarke Monitoring Flag Writer");
        MonitoringStampProfileId = AddProfile("Spaarke Onboarding Monitoring Flag Stamp");
        var permissions = ColumnPermissions(MonitoringFlagColumn);
        foreach (var table in MonitoringFlagTables)
        {
            SecuredColumns[ColumnKey(table, MonitoringFlagColumn)] = true;
            permissions.Add(new SecureSetupFieldPermission(MonitoringReaderProfileId, table, 4, 0, 0));
            permissions.Add(new SecureSetupFieldPermission(MonitoringWriterProfileId, table, 4, 4, 4));
            permissions.Add(new SecureSetupFieldPermission(SystemAdministratorProfileId, table, 4, 4, 4));
        }
        foreach (var table in new[] { "sprk_matter", "sprk_project", "sprk_communication", "sprk_event" })
        {
            permissions.Add(new SecureSetupFieldPermission(MonitoringStampProfileId, table, 4, 4, 0));
        }
    }

    public Task<IReadOnlyList<SecureSetupProfileFieldPermission>> ListProfileFieldPermissionsAsync(SecureRecordSetupTarget target, Guid profileId, CancellationToken cancellationToken)
    {
        Read(nameof(ListProfileFieldPermissionsAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupProfileFieldPermission>>(FieldPermissionsByColumn
            .SelectMany(column => column.Value.Where(p => p.ProfileId == profileId)
                .Select(p => new SecureSetupProfileFieldPermission(p.EntityName, column.Key, p.CanRead, p.CanCreate, p.CanUpdate, 0)))
            .Concat(ExtraProfilePermissions.Where(p => p.ProfileId == profileId).Select(p => p.Permission))
            .ToArray());
    }

    public Task<IReadOnlyList<Guid>> FindApplicationUsersAsync(SecureRecordSetupTarget target, Guid applicationId, CancellationToken cancellationToken)
    {
        Read(nameof(FindApplicationUsersAsync));
        var users = UserApplicationId.Where(kv => kv.Value == applicationId).Select(kv => kv.Key);
        return Task.FromResult<IReadOnlyList<Guid>>(
            (SecondUserWithApplicationId.TryGetValue(applicationId, out var second) ? users.Append(second) : users).Take(2).ToArray());
    }

    // ---- S30: the External Collaborators metadata (every table of config/external-collaborator-role.json) ----

    /// <summary>S30: table metadata by logical name; absent = no such table.</summary>
    internal Dictionary<string, SecureSetupTableMetadata> TableMetadata { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>S30: <c>privilege</c> rows by name (platform privileges and prvWriteUser).</summary>
    internal List<SecureSetupPrivilegeDefinition> NamedPrivileges { get; } = [];

    private static readonly string[] PrivilegeTypes = ["Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share"];

    /// <summary>
    /// S30: what a package import leaves in metadata for every table the definition names — the lineage and never tables
    /// user-owned (every depth grantable), the catalogs organization-owned (Global only) — and every platform privilege with
    /// the lowest depth the file declares for it (a privilege the platform injects on role create keeps the injected id),
    /// plus prvWriteUser (Local and up).
    /// </summary>
    internal void SeedExternalCollaboratorMetadata(ExternalCollaboratorRoleDefinition definition)
    {
        foreach (var table in definition.Lineage.Select(g => g.LogicalName).Concat(definition.Never))
        {
            AddTableMetadata(table, "UserOwned");
        }
        foreach (var table in definition.Catalogs.Select(g => g.LogicalName))
        {
            AddTableMetadata(table, "OrganizationOwned");
        }
        foreach (var grant in definition.Platform)
        {
            var injected = InjectedOnCreate.Where(i => i.Name == grant.PrivilegeName).Select(i => i.Id).FirstOrDefault();
            NamedPrivileges.Add(new SecureSetupPrivilegeDefinition(injected == Guid.Empty ? Guid.NewGuid() : injected, grant.PrivilegeName,
                string.Empty, grant.Depth == "Basic", grant.Depth is "Basic" or "Local", grant.Depth != "Global", true));
        }
        NamedPrivileges.Add(new SecureSetupPrivilegeDefinition(Guid.NewGuid(), "prvWriteUser", string.Empty, false, true, true, true));
    }

    /// <summary>S30: a table in metadata with the eight privilege types (the Read privilege reuses S5's where it has one).</summary>
    internal void AddTableMetadata(string table, string ownership)
    {
        var org = ownership == "OrganizationOwned";
        var privileges = PrivilegeTypes.Select(type =>
        {
            var existing = type == "Read" && TableReadPrivileges.TryGetValue(table, out var reads) && reads.Count == 1 ? reads[0] : null;
            return new SecureSetupPrivilegeDefinition(existing?.Id ?? Guid.NewGuid(), existing?.Name ?? $"prv{type}{table}", type,
                !org, !org, !org, true);
        }).ToArray();
        TableMetadata[table] = new SecureSetupTableMetadata(table, ownership, privileges);
    }

    /// <summary>S30: a privilege by name, from table metadata or the named rows.</summary>
    internal SecureSetupPrivilegeDefinition Privilege(string name)
        => TableMetadata.Values.SelectMany(m => m.Privileges).Concat(NamedPrivileges).First(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// S30: the External Collaborators unit, default team and role exactly as config/external-collaborator-role.json defines
    /// them (scripts/Set-ExternalCollaboratorRole.ps1 -Apply's end state): the role in the unit, isinherited 1, every declared
    /// privilege at its depth and nothing else.
    /// </summary>
    internal (Guid UnitId, Guid DefaultTeamId, Guid RoleId) AddExternalCollaboratorsSetup()
    {
        var definition = ExternalCollaboratorRoleDefinition.Embedded;
        var (unitId, teamId) = AddExternalCollaboratorsUnit();
        var roleId = AddRole(unitId, "Spaarke External Collaborator");
        RoleIsInherited[roleId] = 1;
        foreach (var grant in definition.Lineage)
        {
            foreach (var access in grant.Access)
            {
                var p = TableMetadata[grant.LogicalName].Privileges.Single(x => x.PrivilegeType == access);
                RolePrivileges[roleId][p.Id] = (p.Name, "Basic");
            }
        }
        foreach (var grant in definition.Catalogs)
        {
            foreach (var access in grant.Access)
            {
                var p = TableMetadata[grant.LogicalName].Privileges.Single(x => x.PrivilegeType == access);
                RolePrivileges[roleId][p.Id] = (p.Name, "Global");
            }
        }
        foreach (var grant in definition.Platform)
        {
            var p = NamedPrivileges.Single(x => x.Name == grant.PrivilegeName);
            RolePrivileges[roleId][p.Id] = (p.Name, grant.Depth);
        }
        return (unitId, teamId, roleId);
    }

    // ---- S31: the product content owner team (config/product-content-owner-role.json) ----

    internal const string ProductContentTeamName = "Spaarke Product Content Owners";
    internal const string ProductContentRoleName = "Product Content Owner";

    /// <summary>S31: the Read privilege on sprk_ruleset in metadata (seeded by <see cref="NewEnvironment"/>: the table is in the Secure Record Owners set too).</summary>
    internal Guid RulesetReadPrivilegeId => TableReadPrivileges["sprk_ruleset"].Single().Id;

    /// <summary>S31: the Read privilege on sprk_storedfile in metadata (likewise).</summary>
    internal Guid StoredFileReadPrivilegeId => TableReadPrivileges["sprk_storedfile"].Single().Id;

    /// <summary>
    /// S31: the end state of scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 -Apply: the memberless Owner team in the root,
    /// the role in the root with a copy in every other unit (held by nobody), Read at Basic on both tables and nothing else, and
    /// the root role on the team.
    /// </summary>
    internal (Guid TeamId, Guid RoleId) AddProductContentOwnerSetup()
    {
        var teamId = AddTeam(RootUnitId, ProductContentTeamName, isDefault: false);
        var roleId = AddRole(RootUnitId, ProductContentRoleName);
        foreach (var unit in Units.Where(u => u.Id != RootUnitId).ToArray())
        {
            AddRole(unit.Id, ProductContentRoleName, parentRootRoleId: roleId);
        }
        RolePrivileges[roleId][RulesetReadPrivilegeId] = ("prvReadsprk_ruleset", "Basic");
        RolePrivileges[roleId][StoredFileReadPrivilegeId] = ("prvReadsprk_StoredFile", "Basic");
        TeamRoles[teamId].Add(roleId);
        return (teamId, roleId);
    }

    /// <summary>A systemuser in <paramref name="unitId"/>;<paramref name="isApplicationUser"/> false = an interactive user (no application id).</summary>
    internal Guid AddUser(Guid unitId, bool isApplicationUser)
    {
        var id = Guid.NewGuid();
        UserUnit[id] = unitId;
        UserApplicationId[id] = isApplicationUser ? Guid.NewGuid() : null;
        return id;
    }

    /// <summary>
    /// A later SpaarkeMaster release has landed <c>contact.sprk_externalinvitecodehash</c> as UAC task 185's script leaves it:
    /// secured, Writers 4/4/4, the platform's System Administrator profile with full access, and NO Readers row.
    /// </summary>
    internal void AddInviteCodeHash()
    {
        var permissions = ColumnPermissions(SecureRecordSetupProcedure.InviteCodeHashColumn);
        permissions.Add(new SecureSetupFieldPermission(WriterProfileId, SecureRecordSetupProcedure.InviteTable, 4, 4, 4));
        permissions.Add(new SecureSetupFieldPermission(SystemAdministratorProfileId, SecureRecordSetupProcedure.InviteTable, 4, 4, 4));
        SecuredColumns[ColumnKey(SecureRecordSetupProcedure.InviteTable, SecureRecordSetupProcedure.InviteCodeHashColumn)] = true;
    }

    /// <summary>
    /// #2317: a later SpaarkeMaster release has landed the BFF-only columns and the removed-on marker as
    /// scripts/Set-ExternalAccessContactSecuritySchema.ps1 leaves them: secured; the BFF-only columns Writers 4/4/4 and NO
    /// Readers row; the removed-on marker Readers 4/0/0 and Writers 4/4/4; the platform's System Administrator profile on each.
    /// </summary>
    internal void AddBffOnlyColumns()
    {
        foreach (var column in SecureRecordSetupProcedure.BffOnlyColumns)
        {
            var permissions = ColumnPermissions(column);
            permissions.Add(new SecureSetupFieldPermission(WriterProfileId, SecureRecordSetupProcedure.InviteTable, 4, 4, 4));
            permissions.Add(new SecureSetupFieldPermission(SystemAdministratorProfileId, SecureRecordSetupProcedure.InviteTable, 4, 4, 4));
            SecuredColumns[ColumnKey(SecureRecordSetupProcedure.InviteTable, column)] = true;
        }

        var removed = ColumnPermissions(SecureRecordSetupProcedure.AccessRemovedOnColumn);
        removed.Add(new SecureSetupFieldPermission(ReaderProfileId, SecureRecordSetupProcedure.InviteTable, 4, 0, 0));
        removed.Add(new SecureSetupFieldPermission(WriterProfileId, SecureRecordSetupProcedure.InviteTable, 4, 4, 4));
        removed.Add(new SecureSetupFieldPermission(SystemAdministratorProfileId, SecureRecordSetupProcedure.InviteTable, 4, 4, 4));
        SecuredColumns[ColumnKey(SecureRecordSetupProcedure.InviteTable, SecureRecordSetupProcedure.AccessRemovedOnColumn)] = true;
    }

    /// <summary>
    /// #3780: the "External Collaborators" unit as unified-access-control-r2's scripts/Set-ExternalCollaboratorRole.ps1 leaves
    /// it — a direct child of the root with its default team, in no field-security profile. By the name
    /// config/external-collaborator-role.json defines (not the constant), so the tests fail if the procedure names another.
    /// </summary>
    internal (Guid UnitId, Guid DefaultTeamId) AddExternalCollaboratorsUnit(Guid? parentId = null)
    {
        var unitId = Guid.NewGuid();
        Units.Add(new SecureSetupBusinessUnit(unitId, "External Collaborators", parentId ?? RootUnitId));
        return (unitId, AddTeam(unitId, "External Collaborators", isDefault: true));
    }

    /// <summary>S30: whether <paramref name="team"/> is the default team of a unit named "External Collaborators" (in no profile).</summary>
    internal bool IsExternalCollaboratorsTeam(SecureSetupTeam team) =>
        team.IsDefault && Units.Any(u => u.Id == team.BusinessUnitId && u.Name == "External Collaborators");

    /// <summary>#3780: renames an existing unit (e.g. the customer's or the root) — Dataverse keeps its id.</summary>
    internal void RenameUnit(Guid unitId, string name)
    {
        var index = Units.FindIndex(u => u.Id == unitId);
        Units[index] = Units[index] with { Name = name };
    }

    internal Guid AddTeam(Guid unitId, string name, bool isDefault)
    {
        var id = Guid.NewGuid();
        Teams.Add(new SecureSetupTeam(id, name, unitId, isDefault));
        TeamMembers[id] = [];
        TeamRoles[id] = [];
        return id;
    }

    internal static string ColumnKey(string table, string column) => $"{table}.{column}";

    /// <summary>
    /// Task 270: a BFF-managed column lock as SpaarkeMaster ships it on <paramref name="table"/>.<paramref name="column"/> —
    /// secured; Readers 4/0/0, Writers 4/4/4, plus the platform's System Administrator profile.
    /// </summary>
    internal void SeedBffManagedLock(string table, string column)
    {
        var permissions = ColumnPermissions(column);
        permissions.Add(new SecureSetupFieldPermission(ReaderProfileId, table, 4, 0, 0));
        permissions.Add(new SecureSetupFieldPermission(WriterProfileId, table, 4, 4, 4));
        permissions.Add(new SecureSetupFieldPermission(SystemAdministratorProfileId, table, 4, 4, 4));
        SecuredColumns[ColumnKey(table, column)] = true;
    }

    /// <summary>
    /// <paramref name="table"/>.<paramref name="column"/> does not exist in the environment: no IsSecured flag and no
    /// permission row on it (e.g. a message-access column on a release before SpaarkeMaster 1.3.6.0, #3729).
    /// </summary>
    internal void RemoveColumn(string table, string column)
    {
        SecuredColumns.Remove(ColumnKey(table, column));
        ColumnPermissions(column).RemoveAll(p => string.Equals(p.EntityName, table, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every permission row on <paramref name="table"/>.<paramref name="column"/> for <paramref name="profileId"/> removed.</summary>
    internal void RemoveGrant(string table, string column, Guid profileId)
        => ColumnPermissions(column).RemoveAll(p => p.ProfileId == profileId && string.Equals(p.EntityName, table, StringComparison.OrdinalIgnoreCase));

    /// <summary><paramref name="profileId"/>'s grant on <paramref name="table"/>.<paramref name="column"/> replaced by read/create/update.</summary>
    internal void SetGrant(string table, string column, Guid profileId, int read, int create, int update)
    {
        RemoveGrant(table, column, profileId);
        ColumnPermissions(column).Add(new SecureSetupFieldPermission(profileId, table, read, create, update));
    }

    internal List<SecureSetupFieldPermission> ColumnPermissions(string column)
    {
        if (!FieldPermissionsByColumn.TryGetValue(column, out var permissions))
        {
            FieldPermissionsByColumn[column] = permissions = [];
        }
        return permissions;
    }

    internal Guid AddProfile(string name, Guid? fixedId = null)
    {
        var id = fixedId ?? Guid.NewGuid();
        if (!Profiles.TryGetValue(name, out var ids))
        {
            Profiles[name] = ids = [];
        }
        ids.Add(id);
        ProfileTeams[id] = [];
        ProfileUsers[id] = [];
        return id;
    }

    internal Guid AddRole(Guid unitId, string name, Guid? parentRootRoleId = null, Guid? roleTemplateId = null)
    {
        var id = Guid.NewGuid();
        Roles.Add(new SecureSetupRole(id, name, unitId, parentRootRoleId ?? id, roleTemplateId));
        RolePrivileges[id] = [];
        return id;
    }

    internal Guid SystemAdministratorRoleIn(Guid unitId)
    {
        var existing = Roles.FirstOrDefault(r => r.BusinessUnitId == unitId
                                                 && r.RoleTemplateId == SecureRecordSetupProcedure.SystemAdministratorRoleTemplateId);
        return existing?.Id ?? AddRole(unitId, SystemAdministrator,
            roleTemplateId: SecureRecordSetupProcedure.SystemAdministratorRoleTemplateId);
    }

    internal SecureSetupBusinessUnit? Unit(string name) => Units.SingleOrDefault(u => u.Name == name);

    internal SecureSetupTeam? Team(Guid unitId, string name, bool isDefault)
        => Teams.SingleOrDefault(t => t.BusinessUnitId == unitId && t.Name == name && t.IsDefault == isDefault);

    internal SecureSetupTeam DefaultTeamOf(Guid unitId) => Teams.Single(t => t.BusinessUnitId == unitId && t.IsDefault);

    internal SecureSetupRole? Role(Guid unitId, string name) => Roles.SingleOrDefault(r => r.BusinessUnitId == unitId && r.Name == name);

    private void Read(string member)
    {
        Reads++;
        if (Fault?.Invoke(member) is { } ex)
        {
            throw ex;
        }
    }

    private void Write(string description)
    {
        if (Fault?.Invoke(description.Split(' ')[0]) is { } ex)
        {
            throw ex;
        }
        Writes.Add(description);
        OnWrite?.Invoke(description);
    }

    // ---------------- reads ----------------

    public Task<SecureSetupNoAccessEntryProbe> ProbeNoAccessEntryAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken)
    {
        Read(nameof(ProbeNoAccessEntryAsync));
        return Task.FromResult(NoAccessEntryPresent
            ? new SecureSetupNoAccessEntryProbe(true, "present")
            : new SecureSetupNoAccessEntryProbe(false, "404 NotFound: Resource not found for the segment 'sprk_noaccessentries'."));
    }

    public Task<bool> ReadShareToPreviousOwnerOnAssignAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken)
    {
        Read(nameof(ReadShareToPreviousOwnerOnAssignAsync));
        return Task.FromResult(ShareToPreviousOwnerOnAssign);
    }

    public Task<IReadOnlyList<SecureSetupBusinessUnit>> FindRootBusinessUnitsAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken)
    {
        Read(nameof(FindRootBusinessUnitsAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupBusinessUnit>>(Units.Where(u => u.ParentId is null).Take(2).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupBusinessUnit>> FindBusinessUnitsByNameAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken)
    {
        Read(nameof(FindBusinessUnitsByNameAsync));
        // Dataverse's `name eq` ignores case AND accents (CI_AI collation) — so does this fake.
        return Task.FromResult<IReadOnlyList<SecureSetupBusinessUnit>>(
            Units.Where(u => string.Equals(FoldAccents(u.Name), FoldAccents(name), StringComparison.OrdinalIgnoreCase)).Take(2).ToArray());
    }

    /// <summary>Strips combining marks after canonical decomposition ("Sécure" → "Secure"), as Dataverse's name match does.</summary>
    internal static string FoldAccents(string value)
        => new string(value.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray()).Normalize(System.Text.NormalizationForm.FormC);

    public Task<SecureSetupBusinessUnit?> GetBusinessUnitAsync(SecureRecordSetupTarget target, Guid businessUnitId, CancellationToken cancellationToken)
    {
        Read(nameof(GetBusinessUnitAsync));
        return Task.FromResult(Units.SingleOrDefault(u => u.Id == businessUnitId));
    }

    public Task<Guid?> GetUserBusinessUnitAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken)
    {
        Read(nameof(GetUserBusinessUnitAsync));
        return Task.FromResult(UserUnit.TryGetValue(systemUserId, out var unit) ? unit : (Guid?)null);
    }

    public Task<IReadOnlyList<Guid>> ListBusinessUnitUsersAsync(SecureRecordSetupTarget target, Guid businessUnitId, int top, CancellationToken cancellationToken)
    {
        Read(nameof(ListBusinessUnitUsersAsync));
        return Task.FromResult<IReadOnlyList<Guid>>(UserUnit.Where(kv => kv.Value == businessUnitId).Select(kv => kv.Key).Take(top).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupTeam>> FindNamedOwnerTeamsAsync(SecureRecordSetupTarget target, Guid businessUnitId, string name, CancellationToken cancellationToken)
    {
        Read(nameof(FindNamedOwnerTeamsAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupTeam>>(Teams
            .Where(t => t.BusinessUnitId == businessUnitId && !t.IsDefault && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupTeam>> FindDefaultTeamsAsync(SecureRecordSetupTarget target, Guid? businessUnitId, CancellationToken cancellationToken)
    {
        Read(nameof(FindDefaultTeamsAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupTeam>>(Teams
            .Where(t => t.IsDefault && (businessUnitId is null || t.BusinessUnitId == businessUnitId)).ToArray());
    }

    public Task<IReadOnlyList<Guid>> ListTeamMembersAsync(SecureRecordSetupTarget target, Guid teamId, int top, CancellationToken cancellationToken)
    {
        Read(nameof(ListTeamMembersAsync));
        return Task.FromResult<IReadOnlyList<Guid>>(TeamMembers[teamId].Take(top).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupRole>> FindRolesAsync(SecureRecordSetupTarget target, string name, Guid businessUnitId, CancellationToken cancellationToken)
    {
        Read(nameof(FindRolesAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupRole>>(Roles
            .Where(r => r.BusinessUnitId == businessUnitId && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupRole>> FindRoleCopiesAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken)
    {
        Read(nameof(FindRoleCopiesAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupRole>>(
            Roles.Where(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupRoleUser>> ListRoleUsersAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken)
    {
        Read(nameof(ListRoleUsersAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupRoleUser>>(UserRoles.Where(kv => kv.Value.Contains(roleId))
            .Select(kv => new SecureSetupRoleUser(kv.Key, UserApplicationId.GetValueOrDefault(kv.Key))).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupRole>> ListUserRolesAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken)
    {
        Read(nameof(ListUserRolesAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupRole>>(UserRoles.TryGetValue(systemUserId, out var ids)
            ? ids.Select(id => Roles.Single(r => r.Id == id)).ToArray()
            : []);
    }

    /// <summary>As Dataverse: the explicit memberships plus the default team of the user's own unit.</summary>
    public Task<IReadOnlyList<SecureSetupTeam>> ListUserTeamsAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken)
    {
        Read(nameof(ListUserTeamsAsync));
        var unit = UserUnit.TryGetValue(systemUserId, out var u) ? u : (Guid?)null;
        return Task.FromResult<IReadOnlyList<SecureSetupTeam>>(Teams
            .Where(team => TeamMembers[team.Id].Contains(systemUserId) || (team.IsDefault && team.BusinessUnitId == unit))
            .ToArray());
    }

    public Task<IReadOnlyList<Guid>> ListUserProfilesAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken)
    {
        Read(nameof(ListUserProfilesAsync));
        return Task.FromResult<IReadOnlyList<Guid>>(ProfileUsers.Where(p => p.Value.Contains(systemUserId)).Select(p => p.Key).ToArray());
    }

    public Task<IReadOnlyList<Guid>> ListTeamProfilesAsync(SecureRecordSetupTarget target, Guid teamId, CancellationToken cancellationToken)
    {
        Read(nameof(ListTeamProfilesAsync));
        return Task.FromResult<IReadOnlyList<Guid>>(ProfileTeams.Where(p => p.Value.Contains(teamId)).Select(p => p.Key).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupRole>> ListTeamRolesAsync(SecureRecordSetupTarget target, Guid teamId, CancellationToken cancellationToken)
    {
        Read(nameof(ListTeamRolesAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupRole>>(TeamRoles[teamId].Select(id => Roles.Single(r => r.Id == id)).ToArray());
    }

    public Task<IReadOnlyList<Guid>> ListRoleTeamHoldersAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken)
    {
        Read(nameof(ListRoleTeamHoldersAsync));
        return Task.FromResult<IReadOnlyList<Guid>>(TeamRoles.Where(kv => kv.Value.Contains(roleId)).Select(kv => kv.Key).ToArray());
    }

    public Task<IReadOnlyList<Guid>> ListRoleUserHoldersAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken)
    {
        Read(nameof(ListRoleUserHoldersAsync));
        return Task.FromResult<IReadOnlyList<Guid>>(UserRoles.Where(kv => kv.Value.Contains(roleId)).Select(kv => kv.Key).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupPrivilege>> GetReadPrivilegesAsync(SecureRecordSetupTarget target, string logicalName, CancellationToken cancellationToken)
    {
        Read(nameof(GetReadPrivilegesAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupPrivilege>>(
            TableReadPrivileges.TryGetValue(logicalName, out var privileges) ? privileges.ToArray() : []);
    }

    public Task<IReadOnlyList<SecureSetupHeldPrivilege>> GetRolePrivilegesAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken)
    {
        Read(nameof(GetRolePrivilegesAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupHeldPrivilege>>(RolePrivileges[roleId]
            .Select(kv => new SecureSetupHeldPrivilege(kv.Key, kv.Value.Name, kv.Value.Depth)).ToArray());
    }

    public Task<IReadOnlyList<Guid>> FindFieldSecurityProfilesAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken)
    {
        Read(nameof(FindFieldSecurityProfilesAsync));
        return Task.FromResult<IReadOnlyList<Guid>>(Profiles.TryGetValue(name, out var ids) ? ids.Take(2).ToArray() : []);
    }

    public Task<IReadOnlyList<Guid>> ListProfileTeamsAsync(SecureRecordSetupTarget target, Guid profileId, CancellationToken cancellationToken)
    {
        Read(nameof(ListProfileTeamsAsync));
        if (ProfileMembersFault?.Invoke("teams", profileId) is { } ex)
        {
            throw ex;
        }
        return Task.FromResult<IReadOnlyList<Guid>>(ProfileTeams[profileId].ToArray());
    }

    public Task<IReadOnlyList<SecureSetupProfileUser>> ListProfileUsersAsync(SecureRecordSetupTarget target, Guid profileId, CancellationToken cancellationToken)
    {
        Read(nameof(ListProfileUsersAsync));
        if (ProfileMembersFault?.Invoke("users", profileId) is { } ex)
        {
            throw ex;
        }
        return Task.FromResult<IReadOnlyList<SecureSetupProfileUser>>(ProfileUsers[profileId]
            .Select(u => new SecureSetupProfileUser(u, UserApplicationId.GetValueOrDefault(u))).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupFieldPermission>> ListFieldPermissionsAsync(SecureRecordSetupTarget target, string attributeLogicalName, CancellationToken cancellationToken)
    {
        Read(nameof(ListFieldPermissionsAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupFieldPermission>>(
            FieldPermissionsByColumn.TryGetValue(attributeLogicalName, out var permissions) ? permissions.ToArray() : []);
    }

    public Task<bool?> IsAttributeSecuredAsync(SecureRecordSetupTarget target, string tableLogicalName, string attributeLogicalName, CancellationToken cancellationToken)
    {
        Read(nameof(IsAttributeSecuredAsync));
        var key = ColumnKey(tableLogicalName, attributeLogicalName);
        if (ColumnReadFault?.Invoke(key) is { } ex)
        {
            throw ex;
        }
        return Task.FromResult(SecuredColumns.GetValueOrDefault(key));
    }

    public Task<SecureSetupAttributeExposure?> GetAttributeExposureAsync(SecureRecordSetupTarget target, string tableLogicalName, string attributeLogicalName, CancellationToken cancellationToken)
    {
        Read(nameof(GetAttributeExposureAsync));
        var key = ColumnKey(tableLogicalName, attributeLogicalName);
        if (ColumnReadFault?.Invoke(key) is { } ex)
        {
            throw ex;
        }
        // A column the environment has (it has an IsSecured answer) is, as the package ships it, audit off and Advanced Find off.
        return Task.FromResult(ColumnExposure.TryGetValue(key, out var set)
            ? set
            : SecuredColumns.GetValueOrDefault(key) is null ? null : new SecureSetupAttributeExposure(false, false));
    }

    public Task<SecureSetupTableIdentity> GetTableIdentityAsync(SecureRecordSetupTarget target, string tableLogicalName, CancellationToken cancellationToken)
    {
        Read(nameof(GetTableIdentityAsync));
        return Task.FromResult(new SecureSetupTableIdentity(tableLogicalName, tableLogicalName + "s", tableLogicalName + "id"));
    }

    public Task<IReadOnlyList<Guid>> ListRowsWithNullColumnAsync(SecureRecordSetupTarget target, SecureSetupTableIdentity table, string attributeLogicalName, int top, CancellationToken cancellationToken)
    {
        Read(nameof(ListRowsWithNullColumnAsync));
        return Task.FromResult<IReadOnlyList<Guid>>(NullFlagRows.TryGetValue(table.LogicalName, out var rows) ? rows.Take(top).ToArray() : []);
    }

    public Task<IReadOnlyList<SecureSetupTypedTeam>> FindTeamsByNameAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken)
    {
        Read(nameof(FindTeamsByNameAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupTypedTeam>>(Teams
            .Where(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
            .Select(t => new SecureSetupTypedTeam(t.Id, t.Name, t.BusinessUnitId, t.IsDefault, TeamTypes.GetValueOrDefault(t.Id)))
            .ToArray());
    }

    public Task<IReadOnlyList<SecureSetupBusinessUnit>> ListBusinessUnitsAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken)
    {
        Read(nameof(ListBusinessUnitsAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupBusinessUnit>>(Units.ToArray());
    }

    public Task<IReadOnlyList<SecureSetupBusinessUnit>> FindAllBusinessUnitsByNameAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken)
    {
        Read(nameof(FindAllBusinessUnitsByNameAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupBusinessUnit>>(
            Units.Where(u => UnitsFoundByName.TryGetValue(name, out var other)
                ? u.Id == other
                : string.Equals(FoldAccents(u.Name), FoldAccents(name), StringComparison.OrdinalIgnoreCase)).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupTeam>> ListRoleTeamsAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken)
    {
        Read(nameof(ListRoleTeamsAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupTeam>>(Teams.Where(team => TeamRoles[team.Id].Contains(roleId)).ToArray());
    }

    public Task<IReadOnlyList<SecureSetupRoleInheritance>> ListRoleInheritanceAsync(SecureRecordSetupTarget target, Guid rootRoleId, CancellationToken cancellationToken)
    {
        Read(nameof(ListRoleInheritanceAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupRoleInheritance>>(Roles
            .Where(r => r.Id == rootRoleId || r.ParentRootRoleId == rootRoleId)
            .Select(r => new SecureSetupRoleInheritance(r.Id, r.BusinessUnitId, RoleIsInherited.TryGetValue(r.Id, out var value) ? value : 1))
            .ToArray());
    }

    public Task<IReadOnlyList<SecureSetupRoleHolder>> ListRoleUserHomesAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken)
    {
        Read(nameof(ListRoleUserHomesAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupRoleHolder>>(UserRoles.Where(kv => kv.Value.Contains(roleId))
            .Select(kv => new SecureSetupRoleHolder(kv.Key, UserUnit.TryGetValue(kv.Key, out var unit) ? unit : null)).ToArray());
    }

    /// <summary>As RetrieveUserPrivileges: the user's roles, its teams' roles (its unit's default team included), and any extra.</summary>
    public Task<IReadOnlyList<string>> GetUserPrivilegeNamesAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken)
    {
        Read(nameof(GetUserPrivilegeNamesAsync));
        var unit = UserUnit.TryGetValue(systemUserId, out var u) ? u : (Guid?)null;
        var roles = (UserRoles.TryGetValue(systemUserId, out var own) ? own : [])
            .Concat(Teams.Where(team => TeamMembers[team.Id].Contains(systemUserId) || (team.IsDefault && team.BusinessUnitId == unit))
                .SelectMany(team => TeamRoles[team.Id]));
        return Task.FromResult<IReadOnlyList<string>>(roles.SelectMany(id => RolePrivileges[id].Values.Select(v => v.Name))
            .Concat(UserExtraPrivileges.TryGetValue(systemUserId, out var extra) ? extra : [])
            .Distinct().ToArray());
    }

    public Task<SecureSetupOrganizationSettings> ReadOrganizationSettingsAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken)
    {
        Read(nameof(ReadOrganizationSettingsAsync));
        OrganizationReads++;
        OnOrganizationRead?.Invoke(OrganizationReads);
        return Task.FromResult(new SecureSetupOrganizationSettings(OrganizationId, "spaarke-acme", OrgDbOrgSettings));
    }

    public Task<IReadOnlyList<SecureSetupRole>> ListRoleCopiesAsync(SecureRecordSetupTarget target, Guid rootRoleId, CancellationToken cancellationToken)
    {
        Read(nameof(ListRoleCopiesAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupRole>>(Roles.Where(r => r.ParentRootRoleId == rootRoleId).ToArray());
    }

    public Task<SecureSetupTableMetadata?> GetTableMetadataAsync(SecureRecordSetupTarget target, string logicalName, CancellationToken cancellationToken)
    {
        Read(nameof(GetTableMetadataAsync));
        return Task.FromResult(TableMetadata.TryGetValue(logicalName, out var metadata) ? metadata : null);
    }

    public Task<IReadOnlyList<SecureSetupPrivilegeDefinition>> FindPrivilegesByNameAsync(SecureRecordSetupTarget target, IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        Read(nameof(FindPrivilegesByNameAsync));
        return Task.FromResult<IReadOnlyList<SecureSetupPrivilegeDefinition>>(NamedPrivileges.Where(p => names.Contains(p.Name)).ToArray());
    }

    // ---------------- writes ----------------

    public Task<Guid> CreateBusinessUnitAsync(SecureRecordSetupTarget target, string name, Guid parentId, CancellationToken cancellationToken)
    {
        Write($"CreateBusinessUnit {name}");
        var id = Guid.NewGuid();
        Units.Add(new SecureSetupBusinessUnit(id, name, parentId, IsDisabled: false));
        var defaultTeam = AddTeam(id, name, isDefault: true);
        if (NewUnitDefaultTeamGetsSystemAdministrator)
        {
            TeamRoles[defaultTeam].Add(SystemAdministratorRoleIn(id));
        }
        return Task.FromResult(id);
    }

    public Task<Guid> CreateOwnerTeamAsync(SecureRecordSetupTarget target, Guid businessUnitId, string name, string description, CancellationToken cancellationToken)
    {
        Write($"CreateOwnerTeam {name}");
        var id = AddTeam(businessUnitId, name, isDefault: false);
        if (CreateOwnerTeamAddsMember is { } member)
        {
            TeamMembers[id].Add(member);
        }
        return Task.FromResult(id);
    }

    public Task<Guid> CreateRoleAsync(SecureRecordSetupTarget target, Guid businessUnitId, string name, string description, CancellationToken cancellationToken)
    {
        Write($"CreateRole {name}");
        return Task.FromResult(CreateRoleCore(businessUnitId, name, isInherited: null));
    }

    public Task<Guid> CreateRoleWithIsInheritedAsync(SecureRecordSetupTarget target, Guid businessUnitId, string name, string description, int isInherited, CancellationToken cancellationToken)
    {
        Write($"CreateRoleWithIsInherited {name} {isInherited}");
        return Task.FromResult(CreateRoleCore(businessUnitId, name, isInherited));
    }

    public Task SetRoleIsInheritedAsync(SecureRecordSetupTarget target, Guid roleId, int isInherited, CancellationToken cancellationToken)
    {
        Write($"SetRoleIsInherited {roleId} {isInherited}");
        if (!SetRoleIsInheritedIgnored)
        {
            // Copies follow the root role.
            foreach (var role in Roles.Where(r => r.Id == roleId || r.ParentRootRoleId == roleId))
            {
                RoleIsInherited[role.Id] = isInherited;
            }
        }
        return Task.CompletedTask;
    }

    public Task AddPrivilegesAsync(SecureRecordSetupTarget target, Guid roleId, Guid businessUnitId, IReadOnlyList<SecureSetupPrivilege> privileges, string depth, CancellationToken cancellationToken)
    {
        Write($"AddPrivileges {depth} {privileges.Count}");
        if (!AddPrivilegesIsIgnored)
        {
            foreach (var privilege in privileges)
            {
                RolePrivileges[roleId][privilege.Id] = (privilege.Name, depth);
            }
        }
        foreach (var (privilegeId, privilegeName) in SharePointFour)
        {
            RolePrivileges[roleId][privilegeId] = (privilegeName, "Global");   // re-injected every time (guide §5.4)
        }
        return Task.CompletedTask;
    }

    public Task WriteOrgDbOrgSettingsAsync(SecureRecordSetupTarget target, Guid organizationId, string orgDbOrgSettings, CancellationToken cancellationToken)
    {
        Write($"WriteOrgDbOrgSettings {organizationId}");
        OrgDbOrgSettings = OrgWriteEffect is null ? orgDbOrgSettings : OrgWriteEffect(orgDbOrgSettings);
        return Task.CompletedTask;
    }

    private Guid CreateRoleCore(Guid businessUnitId, string name, int? isInherited)
    {
        var id = AddRole(businessUnitId, name);
        if (isInherited is { } value)
        {
            RoleIsInherited[id] = value;
        }
        foreach (var (privilegeId, privilegeName) in InjectedOnCreate)
        {
            RolePrivileges[id][privilegeId] = (privilegeName, "Global");
        }
        if (RoleCopiesOnCreate)
        {
            // Dataverse copies a role into every unit below the one it was created in; the copies share its privileges.
            var below = new Queue<Guid>(Units.Where(u => u.ParentId == businessUnitId).Select(u => u.Id));
            while (below.TryDequeue(out var unit))
            {
                var copy = AddRole(unit, name, parentRootRoleId: id);
                if (isInherited is { } copyValue)
                {
                    RoleIsInherited[copy] = copyValue;
                }
                foreach (var child in Units.Where(u => u.ParentId == unit))
                {
                    below.Enqueue(child.Id);
                }
            }
        }
        return id;
    }

    public Task AddBasicPrivilegesAsync(SecureRecordSetupTarget target, Guid roleId, Guid businessUnitId, IReadOnlyList<SecureSetupPrivilege> privileges, CancellationToken cancellationToken)
    {
        Write($"AddBasicPrivileges {privileges.Count}");
        if (!AddPrivilegesIsIgnored)
        {
            foreach (var privilege in privileges)
            {
                RolePrivileges[roleId][privilege.Id] = (privilege.Name, "Basic");
            }
        }
        foreach (var (privilegeId, privilegeName) in SharePointFour)
        {
            RolePrivileges[roleId][privilegeId] = (privilegeName, "Global");   // re-injected every time (guide §5.4)
        }
        return Task.CompletedTask;
    }

    public Task RemovePrivilegeAsync(SecureRecordSetupTarget target, Guid roleId, Guid privilegeId, CancellationToken cancellationToken)
    {
        Write($"RemovePrivilege {privilegeId}");
        if (!RemovePrivilegeIgnoredFor.Contains(privilegeId))
        {
            RolePrivileges[roleId].Remove(privilegeId);
        }
        return Task.CompletedTask;
    }

    public Task AssociateTeamRoleAsync(SecureRecordSetupTarget target, Guid teamId, Guid roleId, CancellationToken cancellationToken)
    {
        Write($"AssociateTeamRole {teamId} {roleId}");
        if (!TeamRoleAssociationsIgnored)
        {
            TeamRoles[teamId].Add(roleId);
        }
        return Task.CompletedTask;
    }

    public Task AssociateUserRoleAsync(SecureRecordSetupTarget target, Guid systemUserId, Guid roleId, CancellationToken cancellationToken)
    {
        Write($"AssociateUserRole {systemUserId} {roleId}");
        if (!UserRoleAssociationsIgnored && !UserRoleAssociationsIgnoredFor.Contains(systemUserId))
        {
            if (!UserRoles.TryGetValue(systemUserId, out var ids))
            {
                UserRoles[systemUserId] = ids = [];
            }
            ids.Add(roleId);
        }
        return Task.CompletedTask;
    }

    public Task DisassociateTeamRoleAsync(SecureRecordSetupTarget target, Guid teamId, Guid roleId, CancellationToken cancellationToken)
    {
        Write($"DisassociateTeamRole {teamId} {roleId}");
        if (!TeamRoleDisassociationsIgnored)
        {
            TeamRoles[teamId].Remove(roleId);
        }
        return Task.CompletedTask;
    }

    public Task AssociateProfileTeamAsync(SecureRecordSetupTarget target, Guid profileId, Guid teamId, CancellationToken cancellationToken)
    {
        Write($"AssociateProfileTeam {profileId} {teamId}");
        if (!ProfileAssociationsIgnored.Contains(profileId))
        {
            ProfileTeams[profileId].Add(teamId);
        }
        return Task.CompletedTask;
    }

    public Task AssociateProfileUserAsync(SecureRecordSetupTarget target, Guid profileId, Guid userId, CancellationToken cancellationToken)
    {
        Write($"AssociateProfileUser {profileId} {userId}");
        if (!ProfileAssociationsIgnored.Contains(profileId))
        {
            ProfileUsers[profileId].Add(userId);
        }
        return Task.CompletedTask;
    }

    public Task RemoveTeamMembersAsync(SecureRecordSetupTarget target, Guid teamId, IReadOnlyList<Guid> userIds, CancellationToken cancellationToken)
    {
        Write($"RemoveTeamMembers {teamId} {userIds.Count}");
        if (!RemoveTeamMembersIgnored)
        {
            foreach (var user in userIds)
            {
                TeamMembers[teamId].Remove(user);
            }
        }
        return Task.CompletedTask;
    }

    public Task SetColumnFalseAsync(SecureRecordSetupTarget target, SecureSetupTableIdentity table, Guid rowId, string attributeLogicalName, CancellationToken cancellationToken)
    {
        Write($"SetColumnFalse {table.LogicalName} {rowId}");
        if (!SetColumnFalseIsIgnored)
        {
            NullFlagRows[table.LogicalName].Remove(rowId);
        }
        return Task.CompletedTask;
    }
}
