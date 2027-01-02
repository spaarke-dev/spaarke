// -----------------------------------------------------------------------------
// MonitoringFlagProfilesSetup.cs
//
// H7b S32 (spaarke-data-onboarding-r1 task 041) — the memberships of the three field-security profiles on
// sprk_dontmonitor. SpaarkeMaster ships the column, the profiles and their permissions; memberships are data, so no
// import brings them.
//
//   profile                                      rights (read/create/update)      members
//   Spaarke Monitoring Flag Reader               4/0/0 on the ten tables          BFF application users + ontology writer
//   Spaarke Monitoring Flag Writer               4/4/4 on the ten tables          BFF application users
//   Spaarke Onboarding Monitoring Flag Stamp     4/4/0 on four of them            nobody
//
// ReadAsync runs in phase 1, before H7b's first write, and refuses:
//   * a profile that is missing or found twice, a table without the secured column, a missing right (Resumable: import the
//     SpaarkeMaster release that ships them, by hand where the run is already past H6);
//   * a right a profile holds beyond the table above, on this column or any other, and another profile that may create or
//     update the column (QuarantineRequired);
//   * an expected application user that is not found by its APPLICATION ID, is found twice, or is not the user H10 recorded;
//   * any member that is not expected, team or user. There is no list of accepted extra members;
//   * any member of the Stamp profile (Resumable: the import's own closing step ends that membership).
// A member list that cannot be read, or only in part, is a fault of the port and stops H7b before anything is written.
//
// WriteAsync adds what is missing. Nothing is ever removed. The same read runs again after the writes.
// S24 allows the ontology writer in the Reader profile through ReaderProfileId below, and in no other profile of these.
//
// SpaarkeMaster must hold the profiles first: on an older stamp every run stops here (Resumable, nothing written).
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

/// <summary>Why S32 refuses.</summary>
internal sealed record MonitoringFlagRefusal(FailureClass Class, string Code, string Diagnostic);

/// <summary>A membership S32 adds.</summary>
internal sealed record MonitoringFlagMembership(Guid ProfileId, string ProfileName, Guid UserId);

/// <summary>What S32 read: a refusal, or the Reader profile's id and the memberships that are missing.</summary>
internal sealed record MonitoringFlagRead(MonitoringFlagRefusal? Refusal, Guid ReaderProfileId, IReadOnlyList<MonitoringFlagMembership> Missing);

/// <summary>H7b S32: the memberships of the monitoring-flag profiles.</summary>
internal static class MonitoringFlagProfilesSetup
{
    /// <summary>The field-secured column.</summary>
    public const string Column = "sprk_dontmonitor";

    /// <summary>Read on the ten tables; the BFF's application users and the ontology writer.</summary>
    public const string ReaderProfileName = "Spaarke Monitoring Flag Reader";

    /// <summary>Read, create and update on the ten tables; the BFF's application users.</summary>
    public const string WriterProfileName = "Spaarke Monitoring Flag Writer";

    /// <summary>Read and create on four tables; nobody, except during an import window.</summary>
    public const string StampProfileName = "Spaarke Onboarding Monitoring Flag Stamp";

    /// <summary>The tables that carry <see cref="Column"/>.</summary>
    public static readonly IReadOnlyList<string> Tables =
    [
        "sprk_budget", "sprk_budgetrevision", "sprk_servicerequest", "sprk_todo", "sprk_workassignment",
        "sprk_project", "sprk_matter", "sprk_event", "sprk_communication", "sprk_invoice",
    ];

    /// <summary>The tables the Stamp profile covers.</summary>
    public static readonly IReadOnlyList<string> StampTables = ["sprk_matter", "sprk_project", "sprk_communication", "sprk_event"];

    private const int Allowed = SecureRecordSetupProcedure.FieldPermissionAllowed;

    private sealed record ProfileRule(string Name, IReadOnlyList<string> Tables, int Create, int Update);

    private static readonly ProfileRule ReaderRule = new(ReaderProfileName, Tables, 0, 0);
    private static readonly ProfileRule WriterRule = new(WriterProfileName, Tables, Allowed, Allowed);
    private static readonly ProfileRule StampRule = new(StampProfileName, StampTables, Allowed, 0);

    private const string PackageRemedy =
        "The column, the three profiles and their rights ship in the first SpaarkeMaster release after 1.6.0.0: a new run imports " +
        "it at H6 once it is published; in an environment already past H6 (a resume does not re-run a completed H6), import it by " +
        "hand with " + SecureRecordSetupProcedure.SpaarkeMasterImportScript + " -EnvironmentUrl <org> -PackageType managed, then resume.";

    /// <summary>Reads everything S32 needs. No write.</summary>
    public static async Task<MonitoringFlagRead> ReadAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, IReadOnlyCollection<Guid> bffUsers, Guid writerUser,
        IReadOnlyDictionary<Guid, Guid> applicationIds, CancellationToken ct)
    {
        // The expected users, each by its application id: exactly one user, and the one H10 recorded.
        foreach (var user in bffUsers.Append(writerUser).Distinct())
        {
            if (!applicationIds.TryGetValue(user, out var applicationId) || applicationId == Guid.Empty)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.MonitoringFlagUserUnresolved,
                    $"The application id of application user {user} is not known from this run.");
            }
            var found = await dv.FindApplicationUsersAsync(t, applicationId, ct).ConfigureAwait(false);
            if (found.Count != 1 || found[0] != user)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.MonitoringFlagUserUnresolved,
                    $"Application id {applicationId}: found users [{Ids(found)}], expected exactly the application user {user} H10 recorded.");
            }
        }

        var profileIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var rule in new[] { ReaderRule, WriterRule, StampRule })
        {
            var found = await dv.FindFieldSecurityProfilesAsync(t, rule.Name, ct).ConfigureAwait(false);
            if (found.Count != 1)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.MonitoringFlagProfilesIncomplete,
                    $"Field-security profile '{rule.Name}': found {found.Count} (expected exactly one). {PackageRemedy}");
            }
            profileIds[rule.Name] = found[0];
        }

        foreach (var table in Tables)
        {
            var secured = await dv.IsAttributeSecuredAsync(t, table, Column, ct).ConfigureAwait(false);
            if (secured != true)
            {
                return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.MonitoringFlagProfilesIncomplete,
                    $"{table}.{Column}: IsSecured={secured?.ToString() ?? "(no such column)"} (expected secured). {PackageRemedy}");
            }
        }

        foreach (var rule in new[] { ReaderRule, WriterRule, StampRule })
        {
            if (await CheckRightsAsync(dv, t, rule, profileIds[rule.Name], ct).ConfigureAwait(false) is { } rights)
            {
                return new MonitoringFlagRead(rights, Guid.Empty, []);
            }
        }
        var otherWriters = (await dv.ListFieldPermissionsAsync(t, Column, ct).ConfigureAwait(false))
            .Where(p => !profileIds.ContainsValue(p.ProfileId)
                        && p.ProfileId != SecureRecordSetupProcedure.SystemAdministratorFieldSecurityProfileId
                        && (p.CanCreate != 0 || p.CanUpdate != 0))
            .Select(p => p.ProfileId).Distinct().ToArray();
        if (otherWriters.Length > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.MonitoringFlagProfileGrantsMore,
                $"Profiles other than '{WriterProfileName}' and '{StampProfileName}' may create or update {Column}: " +
                $"[{Ids(otherWriters)}]. Nothing is removed here.");
        }

        var missing = new List<MonitoringFlagMembership>();
        foreach (var (rule, expected) in new[]
                 {
                     (StampRule, Array.Empty<Guid>()),
                     (ReaderRule, bffUsers.Append(writerUser).Distinct().ToArray()),
                     (WriterRule, bffUsers.Distinct().ToArray()),
                 })
        {
            var profileId = profileIds[rule.Name];
            var users = await dv.ListProfileUsersAsync(t, profileId, ct).ConfigureAwait(false);
            var teams = await dv.ListProfileTeamsAsync(t, profileId, ct).ConfigureAwait(false);
            if (ReferenceEquals(rule, StampRule))
            {
                if (users.Count > 0 || teams.Count > 0)
                {
                    return Refuse(FailureClass.Resumable, SecureRecordSetupRejectionCodes.MonitoringFlagStampHasMember,
                        $"'{rule.Name}' has members (users [{Ids(users.Select(u => u.UserId))}], teams [{Ids(teams)}]): an import " +
                        "window seems to be open. The import's own closing step ends the membership; run that step, then resume. " +
                        "H7b never removes a member.");
                }
                continue;
            }
            // Matched by application id; the user id must be that application user's too.
            var expectedApplications = expected.ToDictionary(u => applicationIds[u]);
            var stray = users
                .Where(u => u.ApplicationId is not { } id || !expectedApplications.TryGetValue(id, out var user) || user != u.UserId)
                .Select(u => u.UserId).ToArray();
            if (stray.Length > 0 || teams.Count > 0)
            {
                return Refuse(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.MonitoringFlagProfileHasOtherMember,
                    $"'{rule.Name}' has members that are not expected: users [{Ids(stray)}], teams [{Ids(teams)}]. Expected are only " +
                    $"the application users [{Ids(expected)}]. Who belongs there is an operator decision; nothing is removed here.");
            }
            missing.AddRange(expected.Where(e => users.All(u => u.UserId != e))
                .Select(e => new MonitoringFlagMembership(profileId, rule.Name, e)));
        }
        return new MonitoringFlagRead(null, profileIds[ReaderProfileName], missing);
    }

    /// <summary>Adds the missing memberships through the procedure's write gate (a dry run only records them).</summary>
    public static async Task WriteAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, MonitoringFlagRead read, Func<string, Func<Task>, Task> write,
        CancellationToken ct)
    {
        foreach (var membership in read.Missing)
        {
            await write($"add application user {membership.UserId} to '{membership.ProfileName}'",
                () => dv.AssociateProfileUserAsync(t, membership.ProfileId, membership.UserId, ct)).ConfigureAwait(false);
        }
    }

    /// <summary>The profile's whole set of field permissions is exactly the rule's: nothing missing, nothing more.</summary>
    private static async Task<MonitoringFlagRefusal?> CheckRightsAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, ProfileRule rule, Guid profileId, CancellationToken ct)
    {
        var held = await dv.ListProfileFieldPermissionsAsync(t, profileId, ct).ConfigureAwait(false);
        var more = held.Where(p => (p.CanRead | p.CanCreate | p.CanUpdate | p.CanReadUnmasked) != 0)   // a row of zeros grants nothing
            .Where(p => !Same(p.AttributeName, Column) || !rule.Tables.Any(table => Same(table, p.EntityName))
                || p.CanReadUnmasked != 0
                || (p.CanCreate != 0 && rule.Create == 0) || (p.CanUpdate != 0 && rule.Update == 0))
            .Select(p => $"{p.EntityName}.{p.AttributeName} read/create/update/unmasked={p.CanRead}/{p.CanCreate}/{p.CanUpdate}/{p.CanReadUnmasked}")
            .ToArray();
        if (more.Length > 0)
        {
            return new MonitoringFlagRefusal(FailureClass.QuarantineRequired, SecureRecordSetupRejectionCodes.MonitoringFlagProfileGrantsMore,
                $"'{rule.Name}' grants more than read/create/update={Allowed}/{rule.Create}/{rule.Update} on {Column} of " +
                $"[{string.Join(", ", rule.Tables)}]: {string.Join(", ", more.Take(SecureRecordSetupProcedure.NamedPrincipalLimit))}" +
                (more.Length > SecureRecordSetupProcedure.NamedPrincipalLimit ? $", +{more.Length - SecureRecordSetupProcedure.NamedPrincipalLimit} more" : string.Empty) +
                ". Nothing is removed here.");
        }
        var incomplete = rule.Tables.Where(table => !held.Any(p => Same(p.EntityName, table)
                && p.CanRead == Allowed && p.CanCreate == rule.Create && p.CanUpdate == rule.Update))
            .ToArray();
        return incomplete.Length == 0
            ? null
            : new MonitoringFlagRefusal(FailureClass.Resumable, SecureRecordSetupRejectionCodes.MonitoringFlagProfilesIncomplete,
                $"'{rule.Name}' does not grant read/create/update={Allowed}/{rule.Create}/{rule.Update} on {Column} of " +
                $"[{string.Join(", ", incomplete)}]. {PackageRemedy}");
    }

    private static MonitoringFlagRead Refuse(FailureClass failureClass, string code, string diagnostic)
        => new(new MonitoringFlagRefusal(failureClass, code, diagnostic), Guid.Empty, []);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Ids(IEnumerable<Guid> ids) => SecureRecordSetupProcedure.Ids(ids);
}
