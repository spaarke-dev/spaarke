using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
namespace Sprk.Bff.Api.Services.Dataverse.FieldMapping;

/// <summary>
/// field-mapping-server-write-path-r1 task 067 (UAC-r2 condition C3): the closed list of ACCESS-MODEL source columns. Field
/// mapping never reads one of these past the caller's column view, whatever a rule says. On create and at email send a rule
/// that reads one keeps the masked read (<see cref="MappingSourceCallerMask.ApplyAsync"/>); on push it keeps the as-caller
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
/// <para><b>One source of truth.</b> No field-security profile in the repo names these sets, so this constant is the
/// authority. <c>tests/Spaarke.ArchTests/AccessModelSourceColumnsGuardTests.cs</c> fails when
/// a column the repo's solution XML marks field-secured on contact, systemuser, sprk_document, sprk_communication or any table
/// that carries <c>sprk_issecure</c> (in any solution file) is neither on this list nor in that guard's pinned list of business
/// columns. Consulted by <see cref="MappingSourceCallerMask"/> (create and send), the
/// field-mapping push and Repair.</para>
/// <para>ADR-010: static, no DI registration.</para>
/// </remarks>
internal static class AccessModelSourceColumns
{
    /// <summary>Every column starting with this is an access-model column (contact identity-collision state).</summary>
    internal const string IdentityCollisionPrefix = "sprk_identitycollision";

    /// <summary>The columns denied by exact name. A contact's access columns come from the shared
    /// <see cref="RecordColumnSets.ContactAccessColumns"/>, and a user's from <c>InheritedAccessPermission.AccessColumns["systemuser"]</c>
    /// (#4409), so an identity or access column added to either is denied here too.</summary>
    internal static readonly IReadOnlySet<string> Exact = new HashSet<string>(
        RecordColumnSets.ContactAccessColumns.Concat(
            InheritedAccessPermission.AccessColumns[Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.SystemUserEntity]),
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
    };

    /// <summary>Whether <paramref name="column"/> is an access-model column (by exact name or by the identity-collision prefix).</summary>
    internal static bool Contains(string? column)
    {
        if (string.IsNullOrWhiteSpace(column))
            return false;

        var name = column.Trim();
        return Exact.Contains(name) || name.StartsWith(IdentityCollisionPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether any of <paramref name="columns"/> is an access-model column.</summary>
    internal static bool AnyIn(IEnumerable<string> columns) => columns.Any(Contains);

    /// <summary>The target columns of the <paramref name="rules"/> that read an access-model column (by the engine's own source
    /// columns, so a Concat or Template placeholder counts), trimmed, distinct and in ordinal order.</summary>
    internal static IReadOnlyList<string> TargetsOfRulesReadingOne(IEnumerable<Spaarke.Dataverse.FieldMappingRuleEntity> rules) =>
        rules
            .Where(r => AnyIn(CreateTimeFieldMapping.CollectSourceColumns([r])))
            .Select(r => r.TargetField?.Trim())
            .Where(t => !string.IsNullOrEmpty(t))
            .Select(t => t!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>The warning text for a rule whose source is an access-model column, naming the column it targets; the same
    /// words whatever the source holds (it names no value and says nothing about whether one exists).</summary>
    internal static string ReadAsTheCallerWarning(string targetColumn) =>
        $"Field-mapping rule targeting \"{targetColumn}\" reads an access-model column, so it copies only what you can read.";

    /// <summary>The Repair warning for a rule whose source is an access-model column, field-secured or not (#4409), naming its
    /// target.</summary>
    internal static string NotCopiedByRepairWarning(string targetColumn) =>
        $"Field-mapping rule targeting \"{targetColumn}\" was not applied: it reads an access-model column.";
}
