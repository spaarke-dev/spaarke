using System.Globalization;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>What the party row rules read of an inventor link or ownership row; the value columns are the raw values (<c>null</c> = none).</summary>
public sealed record IpPartyRow(
    string Table, Guid? FamilyId, Guid? RightId, Guid? OrganizationId, Guid? ContactId, object? Share, object? FromDate, object? ToDate);

/// <summary>An inventor link as the order rule reads it: its id, the right or family it sits on, and its order.</summary>
public sealed record IpInventorOrder(Guid Id, Guid? FamilyId, Guid? RightId, int? Order);

/// <summary>
/// spaarke-ip-module-r1 task 026 (FR-13), the write-path rules moved from the BFF's <c>IpPartyRules</c> in task 029c: an inventor link
/// or ownership row sits on exactly one right or family, an ownership row names exactly one organisation or contact, a share is within
/// 0 to 100, an ownership to-date is not before its from-date, and inventor order is unique per right or family (a set rule over the
/// stored links plus the links a batch stages). Pure. The read-side projections (effective inventors, current owners) are not
/// write-path rules and stay with the BFF.
/// </summary>
public static class IpParties
{
    /// <summary>The inventor link table.</summary>
    public const string InventorLinkTable = "sprk_ipinventorlink";

    /// <summary>The ownership table.</summary>
    public const string OwnershipTable = "sprk_ipownership";

    /// <summary>The family a row sits on.</summary>
    public const string FamilyColumn = "sprk_familyid";

    /// <summary>The right a row sits on.</summary>
    public const string RightColumn = "sprk_rightid";

    /// <summary>An ownership row's organisation owner.</summary>
    public const string OrganizationColumn = "sprk_organizationid";

    /// <summary>An ownership row's contact owner.</summary>
    public const string ContactColumn = "sprk_contactid";

    /// <summary>The share, 0 to 100.</summary>
    public const string ShareColumn = "sprk_sharepercent";

    /// <summary>An ownership row's from-date.</summary>
    public const string FromDateColumn = "sprk_fromdate";

    /// <summary>An ownership row's to-date.</summary>
    public const string ToDateColumn = "sprk_todate";

    /// <summary>An inventor link's order.</summary>
    public const string OrderColumn = "sprk_sortorder";

    /// <summary>An inventor link's inventor.</summary>
    public const string InventorColumn = "sprk_inventorid";

    /// <summary>The row rules: <c>null</c> when <paramref name="row"/> breaks none (or is not a party row).</summary>
    public static IpFinding? Refusal(IpPartyRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var isLink = string.Equals(row.Table, InventorLinkTable, StringComparison.OrdinalIgnoreCase);
        var isOwnership = string.Equals(row.Table, OwnershipTable, StringComparison.OrdinalIgnoreCase);
        if (!isLink && !isOwnership)
            return null;

        var onFamily = row.FamilyId is not null;
        var onRight = row.RightId is not null;
        if (onFamily == onRight)
        {
            return IpFinding.Refused(IpRefusalCodes.PartyRowTargetInvalid, onFamily
                ? $"the row names both a right ({RightColumn}) and a family ({FamilyColumn}); it sits on exactly one"
                : $"the row names neither a right ({RightColumn}) nor a family ({FamilyColumn}); it sits on exactly one");
        }

        if (isOwnership && (row.OrganizationId is not null) == (row.ContactId is not null))
        {
            return IpFinding.Refused(IpRefusalCodes.PartyRowTargetInvalid,
                $"an ownership row names exactly one owner: an organisation ({OrganizationColumn}) or a contact ({ContactColumn})");
        }

        if (ShareRefusal(row.Share) is { } share)
            return share;

        return isOwnership ? DateRefusal(row.FromDate, row.ToDate) : null;
    }

    private static IpFinding? ShareRefusal(object? value)
    {
        if (value is null)
            return null;

        // A value that is not a finite number in 0 to 100 is refused: fail closed, never read as zero.
        return TryDecimal(value, out var share) && share >= 0m && share <= 100m
            ? null
            : IpFinding.Refused(IpRefusalCodes.ShareOutOfRange, $"{ShareColumn} must be a number from 0 to 100");
    }

    private static IpFinding? DateRefusal(object? fromValue, object? toValue)
    {
        var from = ReadDate(fromValue, out var fromBad);
        var to = ReadDate(toValue, out var toBad);
        if (fromBad || toBad)
            return IpFinding.Refused(IpRefusalCodes.DateRangeInvalid, $"{(fromBad ? FromDateColumn : ToDateColumn)} is not a date");

        return from is { } start && to is { } end && end < start
            ? IpFinding.Refused(IpRefusalCodes.DateRangeInvalid, $"{ToDateColumn} is before {FromDateColumn}")
            : null;
    }

    private static DateOnly? ReadDate(object? value, out bool unreadable)
    {
        unreadable = false;
        switch (value)
        {
            case null:
                return null;
            case DateOnly d:
                return d;
            case DateTime dt:
                return DateOnly.FromDateTime(dt);
            case DateTimeOffset dto:
                return DateOnly.FromDateTime(dto.DateTime);
            case string s when DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date):
                return date;
            case string s when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var stamp):
                // The date as written, not shifted to another zone.
                return DateOnly.FromDateTime(stamp.DateTime);
            default:
                unreadable = true;
                return null;
        }
    }

    private static bool TryDecimal(object value, out decimal number)
    {
        number = 0m;
        switch (value)
        {
            case long l: number = l; return true;
            case int i: number = i; return true;
            case decimal m: number = m; return true;
            case double d when double.IsFinite(d) && Math.Abs(d) < 1e15: number = (decimal)d; return true;
            case float f when float.IsFinite(f): number = (decimal)f; return true;
            default: return false;
        }
    }

    /// <summary>The set rule: two links of one right or family that hold the same order. Links with no order are not compared.</summary>
    public static IpFinding? DuplicateOrder(IEnumerable<IpInventorOrder> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        var duplicate = links
            .Where(l => l.Order is not null)
            .GroupBy(l => (l.FamilyId, l.RightId, l.Order))
            .Any(g => g.Count() > 1);
        return duplicate
            ? IpFinding.Refused(IpRefusalCodes.InventorOrderDuplicate,
                "two inventors of one right or family hold the same order (sprk_sortorder); each order is used once")
            : null;
    }

    /// <summary>The facts <see cref="PlanOrder"/> reads for a link on <paramref name="target"/>: the stored and the staged links.</summary>
    public static IReadOnlyList<ReferenceFactRequest> OrderFactsFor(IpPartyTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return [IpRuleFacts.InventorOrders.For(target), IpRuleFacts.StagedInventorOrders.For(target)];
    }

    /// <summary>
    /// The order rule for <paramref name="link"/> (as it will be written) over the stored links of its right or family plus the links
    /// the batch stages there, without the link itself. A link with no order is not compared. Pending when a fact was not loaded;
    /// undecided <see cref="IpRefusalCodes.CheckFailed"/> when the stored links could not be read (never "no siblings").
    /// </summary>
    public static IpRuleStep PlanOrder(IpInventorOrder link, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(refs);
        if (link.Order is null)
            return IpRuleStep.Admit;

        var target = new IpPartyTarget(link.FamilyId, link.RightId);
        var stored = refs.Lookup(IpRuleFacts.InventorOrders, target);
        var staged = refs.Lookup(IpRuleFacts.StagedInventorOrders, target);
        var pending = new List<ReferenceFactRequest>(2);
        if (!stored.IsLoaded)
            pending.Add(IpRuleFacts.InventorOrders.For(target));
        if (!staged.IsLoaded)
            pending.Add(IpRuleFacts.StagedInventorOrders.For(target));
        if (pending.Count > 0)
            return new IpRuleStep.Pending(pending);

        var others = new List<IpInventorOrder>();
        if (stored.TryGetValue(out var read) && read is not null)
        {
            if (read.State != IpReadState.Read)
            {
                return new IpRuleStep.Decided(IpFinding.Undecided(IpRefusalCodes.CheckFailed,
                    "the inventor links already on this right or family could not be read, so the order could not be checked"));
            }

            others.AddRange(read.Value?.Links ?? []);
        }

        if (staged.TryGetValue(out var batch) && batch is not null)
            others.AddRange(batch.Links);
        return new IpRuleStep.Decided(DuplicateOrder(others.Where(l => link.Id == Guid.Empty || l.Id != link.Id).Append(link)));
    }
}
