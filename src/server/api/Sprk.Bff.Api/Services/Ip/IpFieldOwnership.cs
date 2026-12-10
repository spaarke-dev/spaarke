namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 035 (FR-13, FR-20; design §5.6, §8 "Copied fields declare ownership"): the ONE owner of which copied
/// fields of a right are INHERITED (they follow the family or parent) and which are LOCAL (a user edited them on the right), and
/// of the rule that a family push never overwrites a local value without a Confirm that shows the old and new values (ADR-002:
/// server-side, one owner, never silent). Also the pure planner that says what a change to the family's inventor links or
/// ownership rows does to a right's inherited copies.
/// </summary>
/// <remarks>
/// <para><b>Storage (decided in this task, the smaller of the two options the task named).</b> ONE optional text column on the
/// right, <see cref="LocalFieldsColumn"/> (<c>sprk_localfields</c>), holds the comma-separated logical names of the fields that are
/// local. A field not on the list is inherited, so a right created by the wizard (which copies every field) starts with an empty
/// list and nothing needs writing at create. Per-field flags would have added one column per copied field (the right has about
/// sixty) and a schema change for each new copied field. The list is the server's: writer-only (a caller cannot set or clear it),
/// refused to mapping, written only by <see cref="WithLocal"/> on a user's edit and cleared by <see cref="WithoutLocal"/> when a
/// Confirm overwrites a field. A party row (inventor link, ownership) has its own flag, <c>sprk_inheritedfromfamily</c>
/// (docs/data-model/sprk_ipownership.md), cleared when a user changes the row (the typed change, <see cref="IpPartyChange"/>).</para>
/// <para><b>Pure.</b> Every decision here is a function of its arguments: no caller, no reader, no I/O, so onboarding's bulk path
/// (#4043) and the rules engine's <c>UpdateRecordFamily</c> can call the same code (invariant-registry contract: one implementation
/// per invariant). The push (<c>FieldMappingPushFamily</c>) does the reads and the writes and asks this class what they mean.</para>
/// <para><b>Privacy (ADR-015, NFR-04).</b> Nothing here logs. The values carried by <see cref="Candidate"/> and
/// <see cref="PartyConfirm"/> exist to be shown to the person who confirms; they are never written to a log.</para>
/// <para>ADR-010: a static class; no DI registration.</para>
/// </remarks>
internal static class IpFieldOwnership
{
    /// <summary>The right's list of local fields: logical names, comma-separated, lower case, sorted.</summary>
    internal const string LocalFieldsColumn = "sprk_localfields";

    /// <summary>The length of <see cref="LocalFieldsColumn"/> in Dataverse (single-line text maximum).</summary>
    internal const int LocalFieldsLength = 4000;

    /// <summary>The right table: the only table that carries a local-fields list.</summary>
    internal const string RightTable = "sprk_ipright";

    /// <summary>Whether <paramref name="table"/> carries a local-fields list (<see cref="RightTable"/> only).</summary>
    internal static bool TracksLocalFields(string? table) =>
        string.Equals(table?.Trim(), RightTable, StringComparison.OrdinalIgnoreCase);

    // ── The list ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The local fields a stored list names: trimmed, lower-cased, de-duplicated. Commas, semicolons and white space separate names.
    /// An empty or missing list is the empty set (every field inherited).
    /// </summary>
    internal static IReadOnlySet<string> Parse(string? stored)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(stored))
            return names;

        foreach (var name in stored.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            names.Add(name.ToLowerInvariant());
        return names;
    }

    /// <summary>The stored form of <paramref name="columns"/>: sorted, comma-separated, <c>null</c> when empty (a cleared column).</summary>
    internal static string? Format(IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var sorted = columns
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        return sorted.Count == 0 ? null : string.Join(',', sorted);
    }

    /// <summary>
    /// The list after a user edited <paramref name="edited"/>: the stored names plus these. The list itself and a column no user may
    /// edit are never added (<see cref="LocalFieldsColumn"/>). When the result would not fit the column the whole edit is refused by
    /// <see cref="TryWithLocal"/>; this form returns the longer text for callers that have already checked.
    /// </summary>
    internal static string? WithLocal(string? stored, IEnumerable<string> edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        var names = new HashSet<string>(Parse(stored), StringComparer.Ordinal);
        foreach (var column in edited)
        {
            var name = column?.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(name) && name != LocalFieldsColumn)
                names.Add(name);
        }

        return Format(names);
    }

    /// <summary>
    /// <see cref="WithLocal"/>, or <c>false</c> when the list would not fit <see cref="LocalFieldsLength"/> (the edit is then refused
    /// rather than the list truncated: a name dropped from the list would be overwritten silently, so this fails closed).
    /// </summary>
    internal static bool TryWithLocal(string? stored, IEnumerable<string> edited, out string? list)
    {
        list = WithLocal(stored, edited);
        return list is null || list.Length <= LocalFieldsLength;
    }

    /// <summary>The list after a Confirm overwrote <paramref name="confirmed"/>: those names are inherited again.</summary>
    internal static string? WithoutLocal(string? stored, IEnumerable<string> confirmed)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        var names = new HashSet<string>(Parse(stored), StringComparer.Ordinal);
        foreach (var column in confirmed)
            names.Remove(column?.Trim().ToLowerInvariant() ?? string.Empty);
        return Format(names);
    }

    /// <summary>Whether <paramref name="column"/> is local on a right whose stored list is <paramref name="stored"/>.</summary>
    internal static bool IsLocal(string? stored, string column) =>
        Parse(stored).Contains(column.Trim().ToLowerInvariant());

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

    /// <summary>Whether a user's edit of <paramref name="table"/> must be marked (a right, an inventor link, an ownership row).</summary>
    internal static bool TracksEdits(string? table) => TracksLocalFields(table) || PartyValueColumnsOf(table) is not null;

    /// <summary>
    /// What a user's edit of <paramref name="edited"/> on <paramref name="table"/> adds to the same write so the row says it is local
    /// (FR-13, FR-20): on a right the list <see cref="LocalFieldsColumn"/> with the edited names added; on a party row the flag
    /// <see cref="InheritedFromFamilyColumn"/> cleared when an edited column is one that follows the family. Empty when the edit
    /// changes nothing the family could overwrite. <c>null</c> when the list would not fit its column (fail closed: the edit is
    /// refused rather than the list truncated). Pure.
    /// </summary>
    /// <param name="storedList">The right's stored list (ignored for a party row).</param>
    internal static IReadOnlyDictionary<string, object?>? LocalMarksFor(string table, string? storedList, IEnumerable<string> edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        var columns = edited.Select(c => c.Trim().ToLowerInvariant()).Where(c => c.Length > 0).ToList();
        var marks = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        if (TracksLocalFields(table))
        {
            var before = Format(Parse(storedList));
            if (!TryWithLocal(storedList, columns, out var list))
                return null;
            if (!string.Equals(before, list, StringComparison.Ordinal))
                marks[LocalFieldsColumn] = list;
        }
        else if (PartyValueColumnsOf(table) is { } valueColumns && columns.Any(c => valueColumns.Contains(c, StringComparer.Ordinal)))
        {
            marks[InheritedFromFamilyColumn] = false;
        }

        return marks;
    }

    /// <summary>
    /// uac-r2 review F1: whether (<paramref name="column"/>, <paramref name="value"/>) on <paramref name="table"/> is one of the marks
    /// <see cref="LocalMarksFor"/> computes — and so one the re-file core adds to a user's update AFTER it has refused every column the
    /// caller named (<c>OwnedChildWrite.WithServerMarks</c>). The CLOSED list of what the server may add that a caller may not set:
    /// a right's <see cref="LocalFieldsColumn"/> as a non-empty list in the form <see cref="Format"/> writes that fits its column,
    /// and a party row's <see cref="InheritedFromFamilyColumn"/> set to <c>false</c> (never <c>true</c>: a row that is local does not
    /// become inherited again by an edit; only a confirmed push does that). Nothing else, on any table. Pure.
    /// </summary>
    internal static bool IsServerMark(string? table, string? column, object? value)
    {
        var name = column?.Trim().ToLowerInvariant();
        if (TracksLocalFields(table))
        {
            return name == LocalFieldsColumn
                   && value is string { Length: > 0 and <= LocalFieldsLength } list
                   && string.Equals(Format(Parse(list)), list, StringComparison.Ordinal);
        }

        return PartyValueColumnsOf(table) is not null && name == InheritedFromFamilyColumn && value is false;
    }

    // ── The push decision (fields) ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One value a push would write to one right, as the push read it: the column, what it holds now (<see cref="Old"/>, as text for
    /// the person who confirms), what the family would give it (<see cref="New"/>), and whether they are already the same.
    /// </summary>
    internal sealed record Candidate(string Column, string? Old, string? New, bool Same);

    /// <summary>
    /// What a push does to one right: the columns to write (inherited ones, and local ones the person confirmed), the local ones it
    /// leaves alone because their value differs (the Confirm items), and the list the right will hold afterwards.
    /// </summary>
    /// <param name="Write">Columns to write, in the candidates' order.</param>
    /// <param name="Confirm">Local columns left unchanged whose value differs from the family's: each is a Confirm item.</param>
    /// <param name="Flipped">Local columns a confirmed item overwrites: they become inherited.</param>
    /// <param name="ListChanged">Whether <see cref="NewList"/> differs from the stored list (a confirmed overwrite was written).</param>
    /// <param name="NewList">The list to store (<c>null</c> clears it); meaningful only when <see cref="ListChanged"/>.</param>
    internal sealed record PushDecision(
        IReadOnlyList<string> Write,
        IReadOnlyList<Candidate> Confirm,
        IReadOnlyList<string> Flipped,
        bool ListChanged,
        string? NewList);

    /// <summary>
    /// The decision for one right (pure). An inherited column is written. A local column is NEVER written unless
    /// <paramref name="confirmed"/> names it, and then it is written and becomes inherited; an unconfirmed local column whose value
    /// already equals the family's is left alone without a Confirm item (nothing to overwrite). A column named twice is decided once.
    /// </summary>
    /// <param name="stored">The right's stored list (<see cref="LocalFieldsColumn"/>).</param>
    /// <param name="confirmed">The columns the person confirmed for THIS right.</param>
    /// <param name="candidates">What the push would write to this right.</param>
    internal static PushDecision DecidePush(
        string? stored, IReadOnlyCollection<string>? confirmed, IEnumerable<Candidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var local = Parse(stored);
        var confirmedSet = new HashSet<string>(
            (confirmed ?? []).Select(c => c.Trim().ToLowerInvariant()), StringComparer.Ordinal);

        var write = new List<string>();
        var confirm = new List<Candidate>();
        var flipped = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            var column = candidate.Column.Trim().ToLowerInvariant();
            if (!seen.Add(column))
                continue;

            if (!local.Contains(column))
            {
                write.Add(candidate.Column);
            }
            else if (confirmedSet.Contains(column))
            {
                write.Add(candidate.Column);
                flipped.Add(column);
            }
            else if (!candidate.Same)
            {
                confirm.Add(candidate);
            }
        }

        return new PushDecision(write, confirm, flipped, flipped.Count > 0, flipped.Count > 0 ? WithoutLocal(stored, flipped) : stored);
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
