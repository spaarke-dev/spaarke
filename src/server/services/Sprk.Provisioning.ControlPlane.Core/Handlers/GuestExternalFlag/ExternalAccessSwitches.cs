// -----------------------------------------------------------------------------
// ExternalAccessSwitches.cs
//
// P2-C (H11b) — the names, the fixed lists and the pure rules of the external-access switch write:
//   - the three BFF switches H11b turns on (and ONLY these: WrittenByL2);
//   - the Office-edit switch L2 never writes (held until #3861) and reads only to see whether a person turned it on;
//   - the tables whose rows make a stamp "not fresh" (BusinessRecordTables);
//   - the access-marker columns that must be field-secured before any switch is written (uac-r2 condition, ported from
//     scripts/Set-AccessMarkerFieldSecurity.ps1 -Verify, a READ-ONLY check; L2 writes no field-security metadata —
//     ISS-079 / #3940);
//   - the two gate remedies, which cite deployment guide §7.7 "Flagged-external users inside Dataverse: the
//     per-environment checklist".
//
// This file is the ONLY L2 production source that names the Office-edit switch (FlaggedOfficeEditNeverWrittenGuardTests).
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <summary>The external-access BFF switches and the fixed lists H11b's switch write checks.</summary>
public static class ExternalAccessSwitches
{
    /// <summary>§7.7 step 4: the External-team share writes.</summary>
    public const string ExternalTeamShareWrites = "ExternalAccess__ExternalTeamShare__WritesEnabled";

    /// <summary>§7.7 step 7: the re-own writes.</summary>
    public const string ExternalTeamShareReownWrites = "ExternalAccess__ExternalTeamShare__ReownWritesEnabled";

    /// <summary>§7.7 step 6: the flagged-user placement writes.</summary>
    public const string FlaggedUserPlacementWrites = "ExternalAccess__FlaggedUserPlacement__WritesEnabled";

    /// <summary>
    /// §7.7 step 8. NEVER written by L2 (held until #3861; it also drives the flagged users' container-role sweep until
    /// #3943). H11b only READS it, at the re-run gate, to see whether a person has turned it on.
    /// </summary>
    public const string FlaggedOfficeEditNeverWritten = "ExternalAccess__FlaggedOfficeEdit__Enabled";

    /// <summary>The value H11b writes, and the value its read-back requires (ordinal).</summary>
    public const string OnValue = "true";

    /// <summary>Exactly the settings H11b writes — the three switches, nothing else.</summary>
    public static readonly IReadOnlyList<string> WrittenByL2 =
        [ExternalTeamShareWrites, ExternalTeamShareReownWrites, FlaggedUserPlacementWrites];

    /// <summary>What a person turns on for a stamp that is not proven fresh (§7.7 steps 4 and 6–8): the three switches and step 8.</summary>
    public static readonly IReadOnlyList<string> OwnerGoSettings = [.. WrittenByL2, FlaggedOfficeEditNeverWritten];

    /// <summary>
    /// The §7.7 step 8 setting, for the re-run gate's read (never written; see <see cref="FlaggedOfficeEditNeverWritten"/>).
    /// On a stamp that is not proven fresh it is required ON whenever any guest holds the external flag — flagged in this
    /// run, by an earlier run or by a person (#3943); §7.7 step 8 lets a stamp with no flagged user leave it off until #3861.
    /// </summary>
    public static string Step8Setting => FlaggedOfficeEditNeverWritten;

    /// <summary>
    /// The must-include sanity set of the freshness probe: every table known to carry <c>sprk_accesspermission</c>
    /// (scripts/Set-DocumentPointerFieldSecurity.ps1 -Target AccessMarkerColumns), as entity set and primary key. The probe
    /// reads every table the environment's metadata finds carrying <c>sprk_accesspermission</c> (entity set and primary key
    /// from the same metadata call); a table of this set missing from that discovery, or a discovery that finds none, means
    /// the stamp is not proven fresh (fail closed).
    /// WHY these rows: they are the rows the three switches act on — the External-team share and the re-own sweep their
    /// rows, and a secure container belongs to a matter or project among them. No row in any of them means there is
    /// nothing to share, re-own or place and no secure container (so no Office-edit grant): the switches write nothing on
    /// day one. Taxonomy and configuration rows (H12b's seeds) are not in the set. Each is read with <c>$top=1</c>.
    /// </summary>
    public static readonly IReadOnlyList<(string EntitySet, string PrimaryKey)> BusinessRecordTables =
    [
        ("sprk_matters", "sprk_matterid"),
        ("sprk_projects", "sprk_projectid"),
        ("sprk_workassignments", "sprk_workassignmentid"),
        ("sprk_documents", "sprk_documentid"),
        ("sprk_communications", "sprk_communicationid"),
        ("sprk_events", "sprk_eventid"),
        ("sprk_todos", "sprk_todoid"),
        ("sprk_agreements", "sprk_agreementid"),
    ];

    /// <summary>The three access-marker columns; each must be field-secured on EVERY table that carries it.</summary>
    public static readonly IReadOnlyList<string> AccessMarkerColumns =
        ["sprk_accesspermission", "sprk_isinternalonly", "sprk_privacystate"];

    /// <summary>
    /// The script's fixed table.column list (Set-DocumentPointerFieldSecurity.ps1, target AccessMarkerColumns). Each must
    /// exist in the environment; a missing one makes the check unverifiable (the script's (p7)).
    /// </summary>
    public static readonly IReadOnlyList<(string Table, string Column)> ScriptAccessMarkerPairs =
    [
        ("sprk_matter", "sprk_accesspermission"),
        ("sprk_project", "sprk_accesspermission"),
        ("sprk_workassignment", "sprk_accesspermission"),
        ("sprk_document", "sprk_accesspermission"),
        ("sprk_communication", "sprk_accesspermission"),
        ("sprk_event", "sprk_accesspermission"),
        ("sprk_todo", "sprk_accesspermission"),
        ("sprk_agreement", "sprk_accesspermission"),
        ("sprk_ipright", "sprk_accesspermission"),
        ("sprk_ipfamily", "sprk_accesspermission"),
        ("sprk_communication", "sprk_isinternalonly"),
        ("sprk_communicationthread", "sprk_privacystate"),
    ];

    /// <summary>
    /// On as the BFF reads it: <c>bool.TryParse(value.Trim())</c> is true. Absent, empty or unparsable is off.
    /// </summary>
    public static bool IsOn(string? value) => bool.TryParse(value?.Trim(), out var on) && on;

    /// <summary>The remedy of the re-run gate (<see cref="GuestExternalFlagGates.SwitchesOwnerGo"/>).</summary>
    public const string OwnerGoRemedy =
        "This stamp is not proven fresh, so H11b turns on no external-access switch. Follow the customer deployment guide " +
        "§7.7 \"Flagged-external users inside Dataverse: the per-environment checklist\": read the report-only heartbeats " +
        "first (the [EXTERNAL-TEAM-SHARE] heartbeat and the placement heartbeat across one full sweep, §7.7 steps 0 and 3), " +
        "then §7.7 steps 5–8 (and step 4 for the share): step 5 is the access-marker field security " +
        "(scripts/Set-AccessMarkerFieldSecurity.ps1 -Apply, then -Verify), which H11b also checks read-only before this gate. " +
        "Each switch is turned on by a person with the " +
        "owner's go for this stamp: " + ExternalTeamShareWrites + " (step 4), " + FlaggedUserPlacementWrites + " (step 6), " +
        ExternalTeamShareReownWrites + " (step 7) and " + FlaggedOfficeEditNeverWritten + " (step 8). Step 8 is needed ON " +
        "for an environment that existed before the checklist; a person turns it on, L2 never writes it. Any flag run on a " +
        "stamp that already has secure records (a later H11b run that flags a new guest, or a later " +
        "Set-ExternalFlagForB2BGuests.ps1 -Apply) counts as an existing environment: a newly flagged user may keep a " +
        "secure-container role from before while " + FlaggedOfficeEditNeverWritten + " is off, so step 8 must be turned on " +
        "by a person with the owner's go. Known limit until #3943 separates the flagged users' container-role sweep from " +
        "that setting. Then advance this gate: H11b re-reads the settings on both slots, writes nothing, and completes " +
        "once the three switches are on, and step 8 too whenever any guest holds the external flag (flagged by this run, " +
        "an earlier run or a person; with no flagged user, §7.7 step 8 lets the stamp leave it off until #3861; the " +
        "evidence records whether it is on).";

    /// <summary>The remedy of the field-security gate (<see cref="GuestExternalFlagGates.AccessMarkerFieldSecurity"/>).</summary>
    public const string FieldSecurityRemedy =
        "uac-r2 condition: the access markers must be field-secured before any external-access switch is written, and " +
        "H11b could not verify that. Run scripts/Set-AccessMarkerFieldSecurity.ps1 -Apply, then -Verify (customer " +
        "deployment guide §7.7 \"Flagged-external users inside Dataverse: the per-environment checklist\", step 5; an " +
        "owner go), then advance this gate. L2 writes no field-security metadata (ISS-079, #3940); no switch was written.";
}

/// <summary>One access-marker column of one table, as read from the environment's metadata.</summary>
/// <param name="Table">The table's logical name.</param>
/// <param name="Column">The column's logical name.</param>
/// <param name="IsSecured">The column's <c>IsSecured</c> (strongly consistent read).</param>
public sealed record AccessMarkerColumnState(string Table, string Column, bool IsSecured);

/// <summary>The verdict of the access-marker field-security check.</summary>
public abstract record AccessMarkerFieldSecurityVerdict
{
    private AccessMarkerFieldSecurityVerdict()
    {
    }

    /// <summary>Every access-marker column on every table that carries it is field-secured.</summary>
    public sealed record Verified(int Columns) : AccessMarkerFieldSecurityVerdict;

    /// <summary>One or more columns are not field-secured (<c>table.column</c> names).</summary>
    public sealed record Unsecured(IReadOnlyList<string> Columns) : AccessMarkerFieldSecurityVerdict;

    /// <summary>The state could not be established (a read failed, or the metadata does not hold what the script expects).</summary>
    public sealed record Unverifiable(string Reason) : AccessMarkerFieldSecurityVerdict;
}

/// <summary>Pure evaluation of the field-security read (the script's -Verify rules for the three columns).</summary>
public static class AccessMarkerFieldSecurityRules
{
    /// <summary>
    /// Verified only when: at least one table carries <c>sprk_accesspermission</c> (none = the query is wrong, the script's
    /// (p9)); every pair of <see cref="ExternalAccessSwitches.ScriptAccessMarkerPairs"/> is among the columns read (the
    /// script's (p7)); and every column read is secured. Fails closed.
    /// </summary>
    public static AccessMarkerFieldSecurityVerdict Evaluate(IReadOnlyList<AccessMarkerColumnState> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (!columns.Any(c => string.Equals(c.Column, "sprk_accesspermission", StringComparison.Ordinal)))
        {
            return new AccessMarkerFieldSecurityVerdict.Unverifiable(
                "no table carrying sprk_accesspermission was read (the metadata query returned none)");
        }
        var read = columns.Select(c => (c.Table, c.Column)).ToHashSet();
        var absent = ExternalAccessSwitches.ScriptAccessMarkerPairs.Where(p => !read.Contains(p))
            .Select(p => $"{p.Table}.{p.Column}").ToList();
        if (absent.Count > 0)
        {
            return new AccessMarkerFieldSecurityVerdict.Unverifiable(
                $"{absent.Count} access-marker column(s) the script locks were not found: {string.Join(", ", absent)}");
        }
        var unsecured = columns.Where(c => !c.IsSecured).Select(c => $"{c.Table}.{c.Column}")
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
        return unsecured.Count > 0
            ? new AccessMarkerFieldSecurityVerdict.Unsecured(unsecured)
            : new AccessMarkerFieldSecurityVerdict.Verified(columns.Count);
    }
}
