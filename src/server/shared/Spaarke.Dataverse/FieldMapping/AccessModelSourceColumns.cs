using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>
/// field-mapping-server-write-path-r1 task 067 (UAC-r2 condition C3): the closed list of ACCESS-MODEL source columns. Field
/// mapping never reads one of these past the caller's column view, whatever a rule says. On create and at email send a rule
/// that reads one keeps the masked read (the BFF's <c>MappingSourceCallerMask.ApplyAsync</c>); on push it keeps the as-caller
/// read; on Repair it keeps the rule that a field-secured source column is not copied. In each case a warning names the
/// column the rule targets.
/// </summary>
/// <remarks>
/// <para><b>Why a closed list.</b> Task 067 (owner 2026-11-27) copies a mapped value from the row's own filing parent whatever
/// the caller can read on that parent's columns. These columns hold identity proofs, invitation state, standing grants and the
/// secure flags that decide who sees a record, so they stay behind the caller's view even from the filing parent.</para>
/// <para><b>Matched by name on every table</b> (trimmed, ordinal ignoring case), so a column of the same name on another table
/// is denied too. <see cref="IdentityCollisionPrefix"/> denies every column that starts with it. Nothing else is denied: a
/// mapped business column of the filing parent (an invoice amount, a filing lookup) is copied whatever the caller can read on
/// it (owner 2026-11-27).</para>
/// <para><b>Never copied, from one table</b> (<see cref="NeverCopied"/>; spaarke-ip-module-r1, owner 2026-12-25). Two columns of an IP right,
/// and its record of the values its family gave, are copied to no record, whoever asks and whatever they can read: a rule that reads one is
/// not applied (<see cref="SplitNeverCopied"/>)
/// and its target is named (<see cref="NotCopiedWarning"/>). The right's other field-secured columns are copied to the records filed under it, as
/// a matter's are. <c>IpRightSourceColumnsGuardTests</c> keeps every one of them classified.</para>
/// <para><b>One source of truth.</b> No field-security profile in the repo names these sets, so this constant is the
/// authority. <c>tests/Spaarke.ArchTests/AccessModelSourceColumnsGuardTests.cs</c> fails when
/// a column the repo's solution XML marks field-secured on contact, systemuser, sprk_document, sprk_communication or any table
/// that carries <c>sprk_issecure</c> (in any solution file) is neither on this list nor in that guard's pinned list of business
/// columns. Consulted by <c>MappingSourceCallerMask</c> (create and send), the
/// field-mapping push and <see cref="FilingParentMapping"/> (Repair).</para>
/// <para><b>Moved to <c>Spaarke.Dataverse</c></b> (data-onboarding task 015 slice 4d-4) with the shared mapping member, unchanged; it
/// reads the user's columns from <see cref="RecordColumnSets.SystemUserAccessColumns"/>.</para>
/// <para>ADR-010: static, no DI registration.</para>
/// </remarks>
public static class AccessModelSourceColumns
{
    /// <summary>Every column starting with this is an access-model column (contact identity-collision state).</summary>
    public const string IdentityCollisionPrefix = "sprk_identitycollision";

    /// <summary>The columns denied by exact name. A contact's access columns come from the shared
    /// <see cref="RecordColumnSets.ContactAccessColumns"/>, and a user's from <see cref="RecordColumnSets.SystemUserAccessColumns"/>
    /// (#4409), so an identity or access column added to either is denied here too.</summary>
    public static readonly IReadOnlySet<string> Exact = new HashSet<string>(
        RecordColumnSets.ContactAccessColumns.Concat(RecordColumnSets.SystemUserAccessColumns),
        StringComparer.OrdinalIgnoreCase)
    {
        // contact: the portal identity columns (not in the shared contact set)
        "adx_identity_passwordhash",
        "adx_identity_logonenabled",

        // every table: the secure flag and the access inheritance
        "sprk_issecure",
        "sprk_accessinheritance",

        // every table: the Access Permission, which takes part in deciding who sees a record
        "sprk_accesspermission",

        // sprk_communication: the internal-only flag, which takes part in deciding who sees a message
        "sprk_isinternalonly",

        // sprk_invoice: the firm whose contacts see it, and the hold that hides it from that firm while set
        "sprk_vendororg",
        "sprk_firmhold",

        // sprk_document: the submission marker that narrows who sees it, and its file binding (drive, item, bound item)
        "sprk_restrictedbysubmission",
        "sprk_graphdriveid",
        "sprk_graphitemid",
        "sprk_graphitemidbound",

        // sprk_communication: the email-document filing retry marker (task 154). While it is set the external plane hides that
        // communication's email documents (CommunicationOpenThreadGate), so it gates an external caller's view of them
        "sprk_documentfilingpending",

        // ten tables: the Don't Monitor flag (data-onboarding task 041); no mapping writes it, and none reads it past the caller's view
        RecordColumnSets.MonitoringFlagColumn,
    };

    /// <summary>Whether <paramref name="column"/> is an access-model column (by exact name or by the identity-collision prefix).</summary>
    public static bool Contains(string? column)
    {
        if (string.IsNullOrWhiteSpace(column))
            return false;

        var name = column.Trim();
        return Exact.Contains(name) || name.StartsWith(IdentityCollisionPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether any of <paramref name="columns"/> is an access-model column.</summary>
    public static bool AnyIn(IEnumerable<string> columns) => columns.Any(Contains);

    /// <summary>The target columns of the <paramref name="rules"/> that read an access-model column (by the engine's own source
    /// columns, so a Concat or Template placeholder counts), trimmed, distinct and in ordinal order.</summary>
    public static IReadOnlyList<string> TargetsOfRulesReadingOne(IEnumerable<FieldMappingRuleEntity> rules) =>
        TargetsOf(rules.Where(r => AnyIn(CreateTimeFieldMapping.CollectSourceColumns([r]))));

    /// <summary>The target columns of the <paramref name="rules"/>, trimmed, distinct and in ordinal order.</summary>
    public static IReadOnlyList<string> TargetsOf(IEnumerable<FieldMappingRuleEntity> rules) =>
        rules
            .Select(r => r.TargetField?.Trim())
            .Where(t => !string.IsNullOrEmpty(t))
            .Select(t => t!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>The columns no mapping rule copies when their table is the source, by table.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> NeverCopied =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [IpNumbering.RightTable] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                RecordColumnSets.AccessPermissionColumn,
                RecordColumnSets.SecureFlagColumn,
                "sprk_familyvalues", // the values the family gave: managed by the server (IpFamilyValues.Column)
            },
        };

    /// <summary>Whether no mapping rule copies <paramref name="column"/> from <paramref name="sourceTable"/> (<see cref="NeverCopied"/>).</summary>
    public static bool IsNeverCopied(string? sourceTable, string? column) =>
        sourceTable is not null && column is not null
        && NeverCopied.TryGetValue(sourceTable.Trim(), out var columns) && columns.Contains(column.Trim());

    /// <summary>The <paramref name="rules"/> to apply when <paramref name="sourceTable"/> is the source, and the rules that read a column that is
    /// never copied from it, as their source or in a placeholder: those are not applied, and their columns are not read for mapping.</summary>
    public static (IReadOnlyList<FieldMappingRuleEntity> Applied, IReadOnlyList<FieldMappingRuleEntity> NotApplied) SplitNeverCopied(
        string? sourceTable, IReadOnlyList<FieldMappingRuleEntity> rules)
    {
        var split = rules.ToLookup(r => CreateTimeFieldMapping.CollectSourceColumns([r]).Any(c => IsNeverCopied(sourceTable, c)));
        return ([.. split[false]], [.. split[true]]);
    }

    /// <summary>The warning text for a rule whose source is an access-model column, naming the column it targets; the same
    /// words whatever the source holds (it names no value and says nothing about whether one exists).</summary>
    public static string ReadAsTheCallerWarning(string targetColumn) =>
        $"Field-mapping rule targeting \"{targetColumn}\" reads an access-model column, so it copies only what you can read.";

    /// <summary>The warning for a rule that is not applied because its source is an access-model column, field-secured or not (#4409), naming
    /// its target.</summary>
    public static string NotCopiedWarning(string targetColumn) =>
        $"Field-mapping rule targeting \"{targetColumn}\" was not applied: it reads an access-model column.";
}
