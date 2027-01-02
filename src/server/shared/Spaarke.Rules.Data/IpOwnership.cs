namespace Spaarke.Rules.Data;

/// <summary>Who owns a right on a date, from its own ownership rows and its family's. Pure.</summary>
internal static class IpOwnership
{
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
