using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip.Reading;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// Whether an IP right is ordinary as far as its chain tells: the right, every parent right up to the top and every family one of them is filed under
/// (<see cref="IpRightParents"/>). Each of them has a secure flag that reads "No" (an empty one does not), does not rank as Restricted, has an owner that could be
/// read and is not owned by the Secure Record owner team. Each right of the chain names its family. Pure: it judges the rows it is given.
/// </summary>
/// <remarks>
/// <para><b>It answers for the chain only.</b> The BFF's <c>OrdinaryRightCheck</c> is the whole answer there: it asks the secure-root walk as well.</para>
/// <para><b>Never by guess.</b> A parent that did not come back, a right without a family, a loop and more than <see cref="IpRightParents.MaxParentRights"/> parent
/// rights cannot be told, and what cannot be told is not ordinary. Dataverse says nothing about a column it leaves out, so whoever reads the rows has to ask for <see cref="Columns"/> and be
/// allowed to read them. An Access Permission that could not be read looks like an empty one, and a parent lookup or family stamp that could not be read makes
/// the right look topmost, so nothing above it is judged. <see cref="Of"/> cannot notice either.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: the rule of the BFF's <c>OrdinaryRightCheck</c>, moved; that class calls it. Extension: it
/// cannot stay there, because the rules job may not reference the BFF. Cost of doing nothing: a second copy of the rule that says which rights are protected.</para>
/// </remarks>
public sealed class OrdinaryIpRightChain
{
    private readonly IReadOnlySet<Guid> _ownerTeams;

    private OrdinaryIpRightChain(IReadOnlySet<Guid> ownerTeams) => _ownerTeams = ownerTeams;

    /// <summary>The columns a right has to be read with before it is judged.</summary>
    public static IReadOnlyList<string> Columns => IpRightParents.RightColumns;

    /// <summary>Whether the row's secure flag reads "No" and its owner, a team or a user, could be read. Asked of a right before its parents are read.</summary>
    public static bool IsFlaggedOrdinaryWithOwner(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetAttributeValue<bool?>(IpRightParents.SecureColumn) == false
               && (IdOf(row, IpRightParents.OwningTeamColumn) ?? IdOf(row, IpRightParents.OwningUserColumn)) is not null;
    }

    /// <summary>
    /// The chain of <paramref name="right"/> when every record in it is ordinary but for the question who the Secure Record owner team is
    /// (<see cref="IsOrdinary"/>); null when one is not, or cannot be told.
    /// </summary>
    /// <param name="right">The right, read with <see cref="Columns"/>.</param>
    /// <param name="parents">What was read above it (<see cref="IpRightParents.ReadAsync"/>).</param>
    public static OrdinaryIpRightChain? Of(Entity right, IpRightParents parents)
    {
        ArgumentNullException.ThrowIfNull(right);
        ArgumentNullException.ThrowIfNull(parents);
        var teams = new HashSet<Guid>();
        bool Passes(Entity row)
        {
            if (!IsFlaggedOrdinaryWithOwner(row)
                || AccessPermissionLevels.RanksAsRestricted(row.GetAttributeValue<OptionSetValue>(RecordColumnSets.AccessPermissionColumn)?.Value))
                return false;
            if (IdOf(row, IpRightParents.OwningTeamColumn) is { } team)
                teams.Add(team);
            return true;
        }

        for (var walk = parents.From(right); ;)
        {
            if (!Passes(walk.Current) || IdOf(walk.Current, IpNumbering.FamilyColumn) is null)
                return null;
            foreach (var (column, table) in IpRightParents.FilingLookups)
            {
                if (IdOf(walk.Current, column) is { } named && (parents.Find(table, named) is not { } parent || !Passes(parent)))
                    return null;
            }

            if (walk.Up() is not { } moved)
                return null;
            if (!moved)
                return new OrdinaryIpRightChain(teams);
        }
    }

    /// <summary>Whether the chain is ordinary: no record in it is owned by <paramref name="secureOwnerTeam"/>.</summary>
    /// <param name="secureOwnerTeam">The Secure Record owner team; null only for an environment that has none. A team that cannot be told is not null: then
    /// nobody may ask.</param>
    public bool IsOrdinary(Guid? secureOwnerTeam) => secureOwnerTeam is not { } team || !_ownerTeams.Contains(team);

    private static Guid? IdOf(Entity row, string column) =>
        row.GetAttributeValue<EntityReference>(column) is { } named && named.Id != Guid.Empty ? named.Id : null;
}
