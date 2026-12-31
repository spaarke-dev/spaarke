namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The three levels of <see cref="RecordColumnSets.AccessPermissionColumn"/> and how they rank: Restricted over Limited over
/// Standard. The one definition (spaarke-data-onboarding-r1 task 015 slice 4d-3), moved from the BFF's
/// <c>InheritedAccessPermission</c> and <c>SecureRootInheritance</c>, which call it.
/// </summary>
/// <remarks>
/// <para><b>Never by guess.</b> An empty value is Standard. A value that is no known level has no rank (-1), and
/// <see cref="MostRestrictive"/> answers null for a set that holds one.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's members, which now point here. Extension: they live
/// where the onboarding job cannot reference them. Cost of doing nothing: a second ranking of who may see a record.</para>
/// </remarks>
public static class AccessPermissionLevels
{
    /// <summary>Standard: the level of a row that holds none.</summary>
    public const int Standard = 100000000;

    /// <summary>Limited.</summary>
    public const int Limited = 100000001;

    /// <summary>Restricted: the strictest level.</summary>
    public const int Restricted = 100000002;

    /// <summary>A level's rank (0, 1, 2); null is Standard; a value that is no known level is -1.</summary>
    public static int RankOf(int? value) => value switch
    {
        null or Standard => 0,
        Limited => 1,
        Restricted => 2,
        _ => -1,
    };

    /// <summary>The level of <paramref name="rank"/> (2 Restricted, 1 Limited, anything else Standard).</summary>
    public static int LevelOf(int rank) => rank switch
    {
        2 => Restricted,
        1 => Limited,
        _ => Standard,
    };

    /// <summary>
    /// Whether a reader that decides access treats <paramref name="value"/> as Restricted: Restricted, or a value that is no known level (fail closed). Null
    /// (Standard), Standard and Limited are not. A writer never copies or rewrites a stored value because of it.
    /// </summary>
    public static bool RanksAsRestricted(int? value) => value is { } v && v != Standard && v != Limited;

    /// <summary>The most restrictive of <paramref name="values"/> (null counts as Standard, and so does an empty set), or null
    /// when one of them is no known level.</summary>
    public static int? MostRestrictive(IEnumerable<int?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var highest = 0;
        foreach (var value in values)
        {
            var rank = RankOf(value);
            if (rank < 0)
            {
                return null;
            }

            highest = Math.Max(highest, rank);
        }

        return LevelOf(highest);
    }
}
