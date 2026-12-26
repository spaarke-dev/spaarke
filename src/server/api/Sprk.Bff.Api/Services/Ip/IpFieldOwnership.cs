namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 035 (FR-13, FR-20; design §5.6, §8 "Copied fields declare ownership"): the ONE owner of which party rows of a
/// right (inventor links, ownership) are INHERITED copies that follow the family and which are the right's own, and the pure planner that says
/// what a change to the family's rows does to a right's copies. A local row is never overwritten without a Confirm that shows the old and new
/// values (ADR-002: server-side, one owner, never silent). Which FIELDS of a right follow its family is <see cref="IpFamilyValues"/>.
/// </summary>
/// <remarks>
/// <para><b>Storage.</b> A party row has its own flag, <c>sprk_inheritedfromfamily</c> (docs/data-model/sprk_ipownership.md), cleared when a
/// user changes the row (the typed change, <see cref="IpPartyChange"/>).</para>
/// <para><b>Pure.</b> Every decision here is a function of its arguments: no caller, no reader, no I/O, so onboarding's bulk path
/// (#4043) and the rules engine's <c>UpdateRecordFamily</c> can call the same code (invariant-registry contract: one implementation
/// per invariant). The push (<c>FieldMappingPushFamily</c>) does the reads and the writes and asks this class what they mean.</para>
/// <para><b>Privacy (ADR-015, NFR-04).</b> Nothing here logs. The values carried by
/// <see cref="PartyConfirm"/> exist to be shown to the person who confirms; they are never written to a log.</para>
/// <para>ADR-010: a static class; no DI registration.</para>
/// </remarks>
internal static class IpFieldOwnership
{
    /// <summary>The right table.</summary>
    internal const string RightTable = "sprk_ipright";

    // ── A user's edit marks local ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The party rows' flag: <c>true</c> while the row is a copy that still follows the family (docs/data-model/sprk_ipownership.md).</summary>
    internal const string InheritedFromFamilyColumn = "sprk_inheritedfromfamily";

    /// <summary>The columns of a party table whose values follow the family on an inherited copy; <c>null</c> for any other table.</summary>
    internal static IReadOnlyList<string>? PartyValueColumnsOf(string? table) => table?.Trim().ToLowerInvariant() switch
    {
        IpPartyRules.InventorLinkTable => InventorLinkValueColumns,
        IpPartyRules.OwnershipTable => OwnershipValueColumns,
        _ => null,
    };

    /// <summary>
    /// What a user's edit of <paramref name="edited"/> on <paramref name="table"/> adds to the same write so the row says it is local
    /// (FR-13, FR-20): on a party row the flag <see cref="InheritedFromFamilyColumn"/> cleared when an edited column is one that follows
    /// the family. Empty when the edit changes nothing the family could overwrite, and always on a right: an edit of a field needs no mark
    /// (<see cref="IpFamilyValues"/>). Pure.
    /// </summary>
    internal static IReadOnlyDictionary<string, object?> LocalMarksFor(string table, IEnumerable<string> edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        var marks = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (PartyValueColumnsOf(table) is { } valueColumns
            && edited.Any(c => valueColumns.Contains(c.Trim().ToLowerInvariant(), StringComparer.Ordinal)))
        {
            marks[InheritedFromFamilyColumn] = false;
        }

        return marks;
    }

    /// <summary>
    /// uac-r2 review F1: whether (<paramref name="column"/>, <paramref name="value"/>) on <paramref name="table"/> is one of the marks
    /// <see cref="LocalMarksFor"/> computes — and so one the re-file core adds to a user's update AFTER it has refused every column the
    /// caller named (<c>OwnedChildWrite.WithServerMarks</c>). The CLOSED list of what the server may add that a caller may not set:
    /// a party row's <see cref="InheritedFromFamilyColumn"/> set to <c>false</c> (never <c>true</c>: a row that is local does not
    /// become inherited again by an edit; only a confirmed push does that). Nothing else, on any table. Pure.
    /// </summary>
    internal static bool IsServerMark(string? table, string? column, object? value)
    {
        return PartyValueColumnsOf(table) is not null && column?.Trim().ToLowerInvariant() == InheritedFromFamilyColumn && value is false;
    }

    // ── The party rows (inventor links, ownership) ────────────────────────────────────────────────────────────────────

    /// <summary>The inventor-link columns whose values follow the family on an inherited copy (the inventor is the row's identity).</summary>
    internal static readonly IReadOnlyList<string> InventorLinkValueColumns =
    [
        "sprk_sortorder", "sprk_asfiledname", "sprk_asfiledaddress", "sprk_asfilednationality", "sprk_sharepercent",
        "sprk_employeeinvention", "sprk_inventionreportedon", "sprk_inventionclaimedon", "sprk_remunerationagreedon",
        "sprk_remunerationnotes",
    ];

    /// <summary>The ownership columns whose values follow the family on an inherited copy (role and owner are the row's identity).</summary>
    internal static readonly IReadOnlyList<string> OwnershipValueColumns =
    [
        "sprk_sharepercent", "sprk_fromdate", "sprk_todate", "sprk_recordedatofficedate",
    ];

    /// <summary>
    /// A party row as the planner reads it: its id, its identity <see cref="Key"/> (the same for the family's row and a right's copy
    /// of it: <see cref="InventorKey"/>, <see cref="OwnershipKey"/>), whether it is an inherited copy
    /// (<c>sprk_inheritedfromfamily</c>) and its value columns as text (<c>null</c> = empty). Values are compared as the text given.
    /// </summary>
    internal sealed record PartyRow(Guid Id, string Key, bool Inherited, IReadOnlyDictionary<string, string?> Values);

    /// <summary>One column of an inherited copy the family's row now differs on: the copy is updated (as the caller).</summary>
    internal sealed record PartyUpdate(Guid CopyId, string Key, string Column, string? Old, string? New);

    /// <summary>
    /// A local row (the right's own, <c>sprk_inheritedfromfamily</c> false) whose family row changed: left as it is, shown with both
    /// values so the person can confirm the overwrite (a confirmed one is then written and the row becomes inherited again).
    /// </summary>
    internal sealed record PartyConfirm(Guid RowId, string Key, string Column, string? Old, string? New);

    /// <summary>What a change to the family's rows does to one right's rows of one list (all inventors, or one ownership role).</summary>
    /// <param name="Updates">Inherited copies whose family row changed.</param>
    /// <param name="Adds">Family rows the right has no row for, to copy onto it. Only a right with NO local row of the list follows
    /// the family, so a divisional with its own (fewer) inventors gets none (FR-13 acceptance).</param>
    /// <param name="Confirms">Local rows that differ from their family row.</param>
    /// <param name="Orphans">Inherited copies whose family row is gone. Reported, never deleted here.</param>
    internal sealed record PartyPlan(
        IReadOnlyList<PartyUpdate> Updates,
        IReadOnlyList<PartyRow> Adds,
        IReadOnlyList<PartyConfirm> Confirms,
        IReadOnlyList<PartyRow> Orphans)
    {
        /// <summary>Nothing changes and nothing needs confirming.</summary>
        internal bool IsEmpty => Updates.Count == 0 && Adds.Count == 0 && Confirms.Count == 0 && Orphans.Count == 0;
    }

    /// <summary>The identity of an inventor link across the family and a right: the inventor.</summary>
    internal static string InventorKey(Guid inventorId) => $"inventor:{inventorId:D}";

    /// <summary>The identity of an ownership row across the family and a right: the role and the one owner (organisation or contact).</summary>
    internal static string OwnershipKey(long? role, Guid? organizationId, Guid? contactId) =>
        $"owner:{role?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}:{(organizationId is { } o ? $"org:{o:D}" : contactId is { } c ? $"contact:{c:D}" : "-")}";

    /// <summary>
    /// What a change to the family's <paramref name="familyRows"/> does to a right's <paramref name="rightRows"/> of the SAME list
    /// (every inventor link of the right, or every ownership row of one role) — pure, FR-13 and FR-20:
    /// <list type="bullet">
    /// <item>an inherited copy takes the family row's values (<see cref="PartyPlan.Updates"/>);</item>
    /// <item>a local row is never overwritten silently: where it differs from its family row it is a
    /// <see cref="PartyConfirm"/> with both values;</item>
    /// <item>a family row the right has no row for is copied onto it ONLY when the right has no local row in this list (a right
    /// with its own list keeps it, FR-13 acceptance: a divisional with fewer local inventors keeps its list);</item>
    /// <item>an inherited copy whose family row is gone is listed as an orphan, never deleted by this operation.</item>
    /// </list>
    /// A key held twice on one side counts once (the first row by id).
    /// </summary>
    /// <param name="valueColumns">The columns compared (<see cref="InventorLinkValueColumns"/> or <see cref="OwnershipValueColumns"/>).</param>
    internal static PartyPlan PlanParties(
        IEnumerable<PartyRow> familyRows, IEnumerable<PartyRow> rightRows, IReadOnlyList<string> valueColumns)
    {
        ArgumentNullException.ThrowIfNull(familyRows);
        ArgumentNullException.ThrowIfNull(rightRows);
        ArgumentNullException.ThrowIfNull(valueColumns);

        var family = familyRows.OrderBy(r => r.Id).GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var right = rightRows.OrderBy(r => r.Id).GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var followsFamily = right.Values.All(r => r.Inherited);

        var updates = new List<PartyUpdate>();
        var confirms = new List<PartyConfirm>();
        var adds = new List<PartyRow>();
        foreach (var source in family.Values.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            if (!right.TryGetValue(source.Key, out var copy))
            {
                if (followsFamily)
                    adds.Add(source);
                continue;
            }

            foreach (var column in valueColumns)
            {
                var old = copy.Values.GetValueOrDefault(column);
                var now = source.Values.GetValueOrDefault(column);
                if (string.Equals(old, now, StringComparison.Ordinal))
                    continue;

                if (copy.Inherited)
                    updates.Add(new PartyUpdate(copy.Id, source.Key, column, old, now));
                else
                    confirms.Add(new PartyConfirm(copy.Id, source.Key, column, old, now));
            }
        }

        var orphans = right.Values
            .Where(r => r.Inherited && !family.ContainsKey(r.Key))
            .OrderBy(r => r.Key, StringComparer.Ordinal)
            .ToList();
        return new PartyPlan(updates, adds, confirms, orphans);
    }
}
