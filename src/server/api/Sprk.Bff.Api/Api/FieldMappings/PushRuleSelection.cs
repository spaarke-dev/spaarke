using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Api.FieldMappings;

/// <summary>
/// Which of a profile's rules a push applies (field-mapping-server-write-path-r1 task 040, FR-23, FR-34).
/// </summary>
/// <remarks>
/// <para>A push applies <b>Copy</b> rules whose <c>sprk_syncmode</c> is <b>Manual Refresh</b>, and nothing else: a Default, a
/// Concat or a Template rule is a create-time rule, and a One Time rule is not meant to be re-applied. The skipped rules are
/// counted, never an error.</para>
/// <para><b>Assigned-To columns</b> (the columns the access registry reads: <c>MembershipOptions.AccessConferringRoles</c>) are
/// set apart because writing one confers or removes access (UAC-r2 4a). They are left out of an ordinary push whatever their
/// sync mode, and added to it — as Copy rules, whatever their sync mode — when the request says <c>includeAssignedTo</c>. The
/// class of a column is decided by <see cref="AssignedToColumnsOf"/> over the BOUND registry, for any table — the one classifier.
/// The sync-mode script's Assigned-To table and the provisioning seeder's seeded sync modes are pinned to the same answer by
/// tests (<c>SyncModeMigrationClassDataTests</c>, <c>FieldMappingSeederSyncModeClassTests</c>).</para>
/// <para><b>Display copies</b> (task 032b-1; <see cref="MembershipOptionsDefaults.DisplayCopyColumns"/>: the invoice's four
/// attorney and paralegal columns, which confer no access) are never pushed, whatever their sync mode and whatever
/// <c>includeAssignedTo</c> says; they are counted with the skipped rules. Only the create maps them (no re-map). This is enforced
/// here, so it does not depend on the rules' stored sync mode.</para>
/// <para><b>Typed-writer columns</b> (DI-053, #3326): a column only its typed writers may write is never a field-mapping target,
/// on any surface. A rule whose target is one for the target table is never pushed, whatever its type, its sync mode and
/// <c>includeAssignedTo</c>, for an ordinary push and for family mode, a preview and an apply. It is decided here, before
/// anything is read or written, by the predicate the create's mapping and Repair ask
/// (<see cref="Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.RefuseAppOnlyWrite"/> as
/// <see cref="Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.WriteIdentity.AppOnly"/>): the push writes as its caller, but the
/// rule is configuration, not the caller's own edit. Each such rule is counted with the skipped rules and named, by its target
/// column, in a warning with fixed text (<see cref="TypedWriterTargetWarning"/>); the rest of the push proceeds.</para>
/// <para><b>A right's value record</b> (spaarke-ip-module-r1; <see cref="IpFamilyValues"/>): a rule that reads it is never pushed, whatever
/// its type and sync mode. It is counted with the skipped rules and named, by its target column, in a warning. So is a rule that reads a
/// column that is never copied from the source table (<see cref="AccessModelSourceColumns.NeverCopied"/>).</para>
/// <para><b>One-time Copy rules</b> (#2181): a plain-data Copy rule (not an Assigned-To column, not a display copy, not a
/// typed-writer target, not a filing column (<see cref="IsFilingColumn"/>)) whose Sync Mode is not Manual Refresh is skipped and counted, and also named, by its target column, in a
/// warning with fixed text (<see cref="OneTimeRuleWarning"/>) and in <see cref="Selected.OneTimeRuleColumns"/>, so an
/// administrator can see which rule did nothing and why. No other skipped rule is named as One-time.</para>
/// </remarks>
internal static class PushRuleSelection
{
    /// <summary>The rules to apply, in the order given, and how many of the profile's rules were not applied.</summary>
    internal sealed record Selected(IReadOnlyList<FieldMappingRuleEntity> Rules, int SkippedCount)
    {
        /// <summary>One warning per rule named as not applied, in rule order: a rule whose target is a typed-writer column
        /// (DI-053, <see cref="TypedWriterTargetWarning"/>), one that reads a right's value record
        /// (<see cref="IpFamilyValues.RuleSkippedWarning"/>), one that reads a column that is never copied from the source table
        /// (<see cref="AccessModelSourceColumns.NotCopiedWarning"/>), and a plain-data Copy rule whose Sync Mode is not Manual Refresh
        /// (<see cref="OneTimeRuleWarning"/>). Each is counted in <see cref="SkippedCount"/>.</summary>
        public IReadOnlyList<string> Warnings { get; init; } = [];

        /// <summary>The target columns, as stored on the rule, of the plain-data Copy rules not applied because their Sync Mode
        /// is not Manual Refresh (each also named in <see cref="Warnings"/>): in rule order, distinct case-insensitively.</summary>
        public IReadOnlyList<string> OneTimeRuleColumns { get; init; } = [];
    }

    /// <summary>
    /// Selects the rules a push applies.
    /// </summary>
    /// <param name="rules">The profile's active rules.</param>
    /// <param name="sourceEntity">The table the push reads from.</param>
    /// <param name="targetEntity">The table the push writes to.</param>
    /// <param name="includeAssignedTo">True when the request asked for the Assigned-To rules too.</param>
    /// <param name="isAssignedToColumn">Whether (table, column) is an Assigned-To column: <see cref="AssignedToColumnsOf"/>.</param>
    internal static Selected Select(
        IEnumerable<FieldMappingRuleEntity> rules,
        string sourceEntity,
        string targetEntity,
        bool includeAssignedTo,
        Func<string, string, bool> isAssignedToColumn)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(isAssignedToColumn);
        var selected = new List<FieldMappingRuleEntity>();
        var warnings = new List<string>();
        var oneTimeColumns = new List<string>();
        var skipped = 0;
        foreach (var rule in rules)
        {
            if (TypedWriterTargetRefusal(targetEntity, rule.TargetField) is { } refusalCode)
            {
                // DI-053: a typed-writer column is never a mapping target (asked first, so every such rule is named).
                skipped++;
                warnings.Add(TypedWriterTargetWarning(rule.TargetField!, refusalCode));
                continue;
            }

            if (IpFamilyValues.IsReadBy(rule))
            {
                skipped++;
                warnings.Add(IpFamilyValues.RuleSkippedWarning(rule.TargetField));
                continue;
            }

            if (AccessModelSourceColumns.SplitNeverCopied(sourceEntity, [rule]).NotApplied.Count > 0)
            {
                skipped++;
                warnings.AddRange(AccessModelSourceColumns.TargetsOf([rule]).Select(AccessModelSourceColumns.NotCopiedWarning));
                continue;
            }

            if (rule.MappingType != CreateTimeFieldMapping.MappingTypeCopy)
            {
                skipped++;
                continue;
            }

            if (IsDisplayCopy(targetEntity, rule.TargetField))
            {
                // Task 032b-1: a display copy is written by the create only; a push never re-maps it, whatever its sync mode
                // and whether or not the request asked for the Assigned-To rules.
                skipped++;
                continue;
            }

            var assignedTo = isAssignedToColumn(targetEntity, rule.TargetField ?? string.Empty);
            var applies = assignedTo ? includeAssignedTo : rule.SyncMode == SyncMode.ManualRefresh;
            if (applies)
            {
                selected.Add(rule);
                continue;
            }

            skipped++;
            if (!assignedTo && !string.IsNullOrWhiteSpace(rule.TargetField) && !IsFilingColumn(targetEntity, rule.TargetField))
            {
                // A plain-data Copy rule whose Sync Mode is not Manual Refresh (One-time, the column default, or not set) is
                // copied at create only. Named, by its target column, so the administrator can see which rule did nothing
                // and why. Assigned-To, display-copy, non-Copy, typed-writer and filing rules are never named here: a filing
                // column stays One-time by its class (re-filing is not a push's job), so "set Manual Refresh" would be wrong.
                warnings.Add(OneTimeRuleWarning(rule.TargetField));
                if (!oneTimeColumns.Contains(rule.TargetField, StringComparer.OrdinalIgnoreCase))
                    oneTimeColumns.Add(rule.TargetField);
            }
        }

        return new Selected(selected, skipped) { Warnings = warnings, OneTimeRuleColumns = oneTimeColumns };
    }

    /// <summary>
    /// DI-053: the refusal code when <paramref name="targetField"/> of <paramref name="targetEntity"/> is a column only its typed
    /// writers may write, else <c>null</c> (no target named: nothing to refuse). The predicate the create's mapping and Repair
    /// ask for a mapping target (<see cref="Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.RefuseAppOnlyWrite"/>, app-only), so the
    /// three surfaces cannot drift apart.
    /// </summary>
    internal static string? TypedWriterTargetRefusal(string targetEntity, string? targetField) =>
        !string.IsNullOrWhiteSpace(targetField)
        && Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.RefuseAppOnlyWrite(
            targetEntity, [targetField], Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.WriteIdentity.AppOnly) is { } refused
            ? refused.RefusalCode ?? Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.AppOnlyDocumentWriteReasonCode
            : null;

    /// <summary>DI-053: the warning naming a rule skipped for its typed-writer target: the target column and the refusal code,
    /// never a value. The create's wording for the same skip.</summary>
    /// <remarks>Task 015 slice 4b commit 3: a target refused as malformed is not "managed by the server"; it gets its own words
    /// (<see cref="Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.MalformedMappingTargetSkipped"/>).</remarks>
    internal static string TypedWriterTargetWarning(string targetField, string refusalCode) =>
        refusalCode == Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.ColumnKeyMalformedReasonCode
            ? Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.MalformedMappingTargetSkipped(targetField)
            : $"Field-mapping rule targeting \"{targetField}\" was skipped: that field is managed by the server and cannot be " +
              $"set by a field-mapping rule ({refusalCode}).";

    /// <summary>The warning naming a Copy rule skipped because its Sync Mode is not Manual Refresh: the target column only,
    /// never a value, with fixed text.</summary>
    internal static string OneTimeRuleWarning(string targetField) =>
        $"Field-mapping rule targeting \"{targetField}\" was not pushed: its Sync Mode is One-time, so it is copied only when a " +
        "record is created. Set the rule's Sync Mode to Manual Refresh to push it.";

    /// <summary>
    /// The one Assigned-To classifier: whether (table, column) is listed for that table in <paramref name="registry"/>
    /// (<c>MembershipOptions.AccessConferringRoles</c>, the registry the access system reads), for ANY table — a root, an event,
    /// an invoice. Names are compared trimmed and case-insensitively, and a bind key (<c>sprk_x@odata.bind</c>) reads as its
    /// column. Every entry with a column name counts, whatever identity type it declares: a column is never treated as plain
    /// data because its entry is malformed.
    /// </summary>
    /// <param name="registry">The bound registry. An empty one (a host that never bound it, so the defaults'
    /// <c>PostConfigure</c> did not run) reads as the canonical registry, the seed every host starts from — never as "none".</param>
    internal static Func<string, string, bool> AssignedToColumnsOf(AccessConferringRegistry? registry)
    {
        IEnumerable<(string Table, IEnumerable<string?> Columns)> entries = registry?.Entities is { Count: > 0 } bound
            ? bound.Select(kv => (kv.Key, kv.Value?.Select(c => c?.Field) ?? []))
            : MembershipOptionsDefaults.CanonicalAccessConferringRegistry.Select(kv => (kv.Key, kv.Value.Select(c => (string?)c.Field)));

        var columns = new HashSet<(string, string)>();
        foreach (var (table, fields) in entries)
        {
            foreach (var field in fields)
            {
                if (!string.IsNullOrWhiteSpace(table) && !string.IsNullOrWhiteSpace(field))
                    columns.Add((Normalize(table), Normalize(field)));
            }
        }

        return (table, column) => columns.Contains((Normalize(table), Normalize(column)));
    }

    /// <summary>
    /// Whether (table, column) is a display copy (<see cref="MembershipOptionsDefaults.DisplayCopyColumns"/>, task 032b-1): an
    /// <c>sprk_assigned*</c> value copied at create that confers no access and is never pushed. Names are compared as
    /// <see cref="AssignedToColumnsOf"/> compares them.
    /// </summary>
    internal static bool IsDisplayCopy(string? table, string? column) =>
        MembershipOptionsDefaults.DisplayCopyColumns.TryGetValue(Normalize(table), out var columns)
        && columns.Contains(Normalize(column));

    /// <summary>Whether (table, column) is a filing column of the table: the lookup column of a Filing edge whose child is the
    /// table, or the regarding pair's type column when the table has a pair edge (<see cref="RecordFamilyEdges.All"/>). The same
    /// source as the Filing class of <c>scripts/Set-FieldMappingRuleSyncMode.ps1</c> (held to it by
    /// <c>SyncModeMigrationClassDataTests</c>), which keeps such a rule at One-time. Such a rule is not named as a One-time skip.</summary>
    internal static bool IsFilingColumn(string? table, string? column)
    {
        var t = Normalize(table);
        var c = Normalize(column);
        if (t.Length == 0 || c.Length == 0)
            return false;

        var edges = RecordFamilyEdges.All.Where(e =>
            e.FamilyKind == RecordFamilyEdges.FamilyKind.Filing && Normalize(e.ChildTable) == t).ToList();
        return edges.Any(e => Normalize(e.LookupColumn) == c)
            || (edges.Any(e => e.EdgeKind == RecordFamilyEdges.EdgeKind.Pair) && Normalize(RecordFamilyEdges.PairTypeColumn) == c);
    }

    private static string Normalize(string? name) => (name ?? string.Empty).Split('@')[0].Trim().ToLowerInvariant();
}
