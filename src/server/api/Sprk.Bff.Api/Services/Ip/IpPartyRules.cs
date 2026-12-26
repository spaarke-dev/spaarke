using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 026 (FR-13, design §5.6): the ONE owner of the party-row rules (ADR-002). An inventor link or
/// ownership row sits on a right or a family (exactly one), an ownership row names an organisation or a contact (exactly one),
/// a share is within 0 to 100, and an ownership row's to-date is not before its from-date. Also the pure functions that say
/// which inventors and current owners a right has once the family's rows are inherited and the right's own rows override them
/// (<see cref="EffectiveInventors"/>, <see cref="CurrentOwners"/>), and the set rule that an inventor's order is unique per
/// right or family (<see cref="CheckInventorOrders"/>). Codes: <see cref="IpErrorCodes.PartyRowTargetInvalid"/>,
/// <see cref="IpErrorCodes.InventorOrderDuplicate"/>, <see cref="IpErrorCodes.ShareOutOfRange"/>,
/// <see cref="IpErrorCodes.DateRangeInvalid"/>.
/// </summary>
/// <remarks>
/// <para><b>Caller-independent cores</b> (<see cref="IpRuleRow"/>; owner 2026-12-08). <see cref="CheckAsync"/> decides on the
/// row alone and reads nothing, so the create path (through <see cref="Rule"/>), a typed change and onboarding's bulk path run
/// the same code. A column the row does not name is "not set", so the check is for the row as it will be written.</para>
/// <para><b>Order is a set rule.</b> A row cannot know its siblings: the seam's reader reads one record by id, not a query.
/// <see cref="CheckInventorOrders"/> therefore takes every link of one list (the rows a wizard step, a propagation or an
/// import is about to write, with the stored ones), and the single-row create does not decide it (notes/defer-issues.md).</para>
/// <para><b>Inheritance.</b> A right with any row of its own uses only its own rows; otherwise it uses the family's. For
/// ownership the same holds per role. The rows a family wizard copies onto a right (<c>sprk_inheritedfromfamily</c>) are the
/// right's own rows; the flag only tells the reader which of them still follow the family.</para>
/// <para><b>Privacy (NFR-04, ADR-015).</b> Nothing here logs and no detail carries a name, address, nationality or HR id: a
/// refusal names a column and a code only.</para>
/// <para>ADR-010: a static class; no DI registration.</para>
/// </remarks>
internal static class IpPartyRules
{
    /// <summary>The inventor (person) table. Its rows have no target and no share, so the party rule admits them.</summary>
    internal const string InventorTable = "sprk_ipinventor";

    /// <summary>The inventor link table.</summary>
    internal const string InventorLinkTable = IpParties.InventorLinkTable;

    /// <summary>The ownership table.</summary>
    internal const string OwnershipTable = IpParties.OwnershipTable;

    /// <summary>The family a party row sits on.</summary>
    internal const string FamilyColumn = IpParties.FamilyColumn;

    /// <summary>The right a party row sits on.</summary>
    internal const string RightColumn = IpParties.RightColumn;

    /// <summary>The organisation an ownership row names.</summary>
    internal const string OrganizationColumn = IpParties.OrganizationColumn;

    /// <summary>The contact an ownership row names.</summary>
    internal const string ContactColumn = IpParties.ContactColumn;

    /// <summary>The share (percent) of an inventor link or an ownership row.</summary>
    internal const string ShareColumn = IpParties.ShareColumn;

    /// <summary>The ownership period's first day.</summary>
    internal const string FromDateColumn = IpParties.FromDateColumn;

    /// <summary>The ownership period's last day; empty while current.</summary>
    internal const string ToDateColumn = IpParties.ToDateColumn;

    /// <summary>The inventor's order on a link (<c>sprk_sortorder</c>).</summary>
    internal const string OrderColumn = IpParties.OrderColumn;

    /// <summary>The inventor a link names.</summary>
    internal const string InventorColumn = IpParties.InventorColumn;

    /// <summary>
    /// Task 035 (DEF-6): the columns of an inventor link the party rules decide on. Fixed after create on the generic update paths;
    /// <see cref="IpPartyChange"/> changes the ones it takes (not the target: a row is never moved).
    /// </summary>
    internal static readonly IReadOnlyList<string> InventorLinkRuleColumns = [FamilyColumn, RightColumn, OrderColumn, ShareColumn];

    /// <summary>Task 035 (DEF-6): the columns of an ownership row the party rules decide on (see <see cref="InventorLinkRuleColumns"/>).</summary>
    internal static readonly IReadOnlyList<string> OwnershipRuleColumns =
        [FamilyColumn, RightColumn, OrganizationColumn, ContactColumn, ShareColumn, FromDateColumn, ToDateColumn];

    /// <summary>
    /// Task 035 (DEF-6): the links already on one right or family, as the caller's reader returns them (<see cref="IpPartyChange.CallerSiblings"/>);
    /// <c>null</c> when the read failed or was not complete, so the rule that asked fails closed. Exactly one of the two ids is given.
    /// </summary>
    internal delegate Task<IReadOnlyList<InventorLink>?> PartySiblings(Guid? familyId, Guid? rightId, CancellationToken ct);

    /// <summary>The create path's pre-write rule over <see cref="CheckAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpParty", "spaarke-ip-module-r1 task 026: an inventor link or ownership row sits on exactly one right or family, an ownership row names exactly one organisation or contact, a share is within 0 to 100 and an ownership to-date is not before its from-date (FR-13). Inventor order is unique per right or family (a set rule: IpPartyRules.CheckInventorOrders)."),
        CheckAsync);

    // ── The row rules ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The row check: an inventor link or ownership row that names both a right and a family, or neither, is refused
    /// <see cref="IpErrorCodes.PartyRowTargetInvalid"/>, and so is an ownership row that names both an organisation and a
    /// contact, or neither; a share outside 0 to 100 (or not a number) is <see cref="IpErrorCodes.ShareOutOfRange"/>; an
    /// ownership to-date before its from-date (or a date that is not one) is <see cref="IpErrorCodes.DateRangeInvalid"/>. The
    /// first refusal wins, in that order. Any other table (the inventor person, which has no target) is admitted. Caller-
    /// independent: reads nothing, so <paramref name="read"/> is unused.
    /// </summary>
    internal static Task<PreWriteResult> CheckAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        return CheckCoreAsync(row, ct);
    }

    private static async Task<PreWriteResult> CheckCoreAsync(IpRuleRow row, CancellationToken ct)
    {
        if (Refusal(row) is { } refusal)
            return PreWriteResult.Refuse(refusal);

        // Task 035 (DEF-6): the set rule on a single create or change, over the links the right or family already has. A row with no
        // reader (onboarding's bulk path, a unit test) leaves the set rule to its caller, as before; a reader that cannot answer
        // fails closed (never read as "no siblings").
        if (row.PartySiblings is { } siblings
            && string.Equals(row.Table, InventorLinkTable, StringComparison.OrdinalIgnoreCase)
            && row.Number(OrderColumn) is not null)
        {
            var family = row.Lookup(FamilyColumn);
            var right = row.Lookup(RightColumn);
            var stored = await siblings(family, right, ct).ConfigureAwait(false);
            if (stored is null)
            {
                return PreWriteResult.Refuse(PreWriteRefusal.Undecided(IpErrorCodes.CheckFailed,
                    "the inventor links already on this right or family could not be read, so the order could not be checked"));
            }

            var order = row.Number(OrderColumn)!.Value;
            var asWritten = new InventorLink(
                row.SelfId ?? Guid.Empty, row.Lookup(InventorColumn) ?? Guid.Empty, family, right,
                order is >= int.MinValue and <= int.MaxValue ? (int)order : null);
            return CheckInventorOrders(stored.Where(l => row.SelfId is null || l.Id != row.SelfId).Append(asWritten));
        }

        return PreWriteResult.Admit;
    }

    /// <summary>
    /// The row rules (task 029c: the shared core's, <see cref="IpParties.Refusal"/>): one right or family, one owner on an ownership row, a
    /// share from 0 to 100, an ownership to-date not before its from-date.
    /// </summary>
    private static PreWriteRefusal? Refusal(IpRuleRow row) =>
        IpParties.Refusal(new IpPartyRow(row.Table, row.Lookup(FamilyColumn), row.Lookup(RightColumn), row.Lookup(OrganizationColumn),
                row.Lookup(ContactColumn), ValueOf(row, ShareColumn), ValueOf(row, FromDateColumn), ValueOf(row, ToDateColumn))) is { } finding
            ? PreWriteRefusal.Refused(finding.Code, finding.Detail)
            : null;

    private static object? ValueOf(IpRuleRow row, string column) => row.Values.TryGetValue(column, out var value) ? value : null;

    // ── The set rule: inventor order ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// An inventor link as the pure functions read it: the columns FR-13's rules need, by value (no record, no caller).
    /// <see cref="Order"/> is <c>sprk_sortorder</c> and <see cref="InheritedFromFamily"/> is <c>sprk_inheritedfromfamily</c>.
    /// </summary>
    internal sealed record InventorLink(Guid Id, Guid InventorId, Guid? FamilyId, Guid? RightId, int? Order, bool InheritedFromFamily = false);

    /// <summary>
    /// An ownership row as the pure functions read it: <see cref="Role"/> is the <c>sprk_ownershiprole</c> choice value;
    /// the dates are the period (an empty <see cref="ToDate"/> is current).
    /// </summary>
    internal sealed record OwnershipRow(
        Guid Id, Guid? OrganizationId, Guid? ContactId, long? Role, decimal? Share, DateOnly? FromDate, DateOnly? ToDate,
        DateOnly? RecordedAtOfficeDate, Guid? FamilyId, Guid? RightId, bool InheritedFromFamily = false);

    /// <summary>A row in an effective list, with whether it is inherited (from the family's list, or a right's copy that still follows it).</summary>
    internal sealed record Effective<T>(T Row, bool Inherited);

    /// <summary>
    /// Two inventors of one right (or one family) holding the same order is refused <see cref="IpErrorCodes.InventorOrderDuplicate"/>.
    /// <paramref name="links"/> is every link of the list being checked as it will be (a row counts once; a change replaces
    /// the stored row it changes). A link with no order never collides; links of different rights or families never collide.
    /// Pure.
    /// </summary>
    internal static PreWriteResult CheckInventorOrders(IEnumerable<InventorLink> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        // Task 029c: the shared core's set rule (IpParties.DuplicateOrder), which onboarding's import runs over staged links too.
        return IpRuleFactAdapters.ToResult(IpParties.DuplicateOrder(links.Select(l => new IpInventorOrder(l.Id, l.FamilyId, l.RightId, l.Order))));
    }

    // ── Effective parties (inheritance) ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The inventors a right has, in order: its own links when it has any (a divisional with two keeps those two when the
    /// family later gets a third), otherwise the family's. Order is the link order; links with no order follow, by id, so the
    /// answer is stable. Pure: <paramref name="familyLinks"/> are the links on the right's family, <paramref name="rightLinks"/>
    /// the links on the right.
    /// </summary>
    internal static IReadOnlyList<Effective<InventorLink>> EffectiveInventors(
        IEnumerable<InventorLink> familyLinks, IEnumerable<InventorLink> rightLinks)
    {
        ArgumentNullException.ThrowIfNull(familyLinks);
        ArgumentNullException.ThrowIfNull(rightLinks);

        var own = rightLinks.ToList();
        var fromFamily = own.Count == 0;
        return (fromFamily ? familyLinks.ToList() : own)
            .OrderBy(l => l.Order ?? int.MaxValue)
            .ThenBy(l => l.Id)
            .Select(l => new Effective<InventorLink>(l, fromFamily || l.InheritedFromFamily))
            .ToList();
    }

    /// <summary>
    /// The owners a right has on <paramref name="asOf"/>: per ownership role, the right's own rows when it has any of that
    /// role, otherwise the family's of that role; then only the current ones (no to-date, or a to-date on or after
    /// <paramref name="asOf"/>, as in the fact contract). Ordered by role, from-date, id. Pure.
    /// </summary>
    internal static IReadOnlyList<Effective<OwnershipRow>> CurrentOwners(
        IEnumerable<OwnershipRow> familyRows, IEnumerable<OwnershipRow> rightRows, DateOnly asOf)
    {
        ArgumentNullException.ThrowIfNull(familyRows);
        ArgumentNullException.ThrowIfNull(rightRows);

        var own = rightRows.ToList();
        var ownRoles = own.Select(r => r.Role).ToHashSet();

        return own.Select(r => new Effective<OwnershipRow>(r, r.InheritedFromFamily))
            .Concat(familyRows.Where(r => !ownRoles.Contains(r.Role)).Select(r => new Effective<OwnershipRow>(r, true)))
            .Where(e => e.Row.ToDate is null || e.Row.ToDate >= asOf)
            .OrderBy(e => e.Row.Role ?? long.MaxValue)
            .ThenBy(e => e.Row.FromDate ?? DateOnly.MinValue)
            .ThenBy(e => e.Row.Id)
            .ToList();
    }
}
