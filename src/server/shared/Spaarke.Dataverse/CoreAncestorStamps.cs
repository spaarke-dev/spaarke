using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse;

/// <summary>One resolved core-ancestor stamp to write onto the child being saved.</summary>
/// <remarks>Moved from the BFF's <c>CoreAncestorResolver.cs</c> in spaarke-data-onboarding-r1 task 015 step 3, unchanged, so
/// the onboarding bulk path and the BFF single path build and apply the same stamp.</remarks>
public sealed record CoreAncestorStamp(string EntityType, string LookupAttribute, Guid RecordId);

/// <summary>
/// The pure core of applying derived core-ancestor stamps to a row being written: which stamps are written, which are
/// skipped, and which the host cannot store. No I/O and no logging (spaarke-data-onboarding-r1 task 015 step 3).
/// </summary>
/// <remarks>
/// <para><b>Who calls it.</b> <c>CoreAncestorResolver.ApplyStamps</c> (both overloads) and <c>DeriveForHostAsync</c> in the BFF, which derive the stamps,
/// probes the host's columns and logs each stamp returned here as unstampable; and, from task 015 step 4, the onboarding
/// bulk invariants. The reads, the column probe and every refusal stay with <c>CoreAncestorResolver</c>; the pure half of the
/// derivation is <see cref="CoreAncestorTaxonomy.DeriveStampsFromRow"/>.</para>
/// <para><b>Unstampable is a finding, not a drop.</b> A derived ancestor the host has no column for is a hole in child
/// inheritance (FR-26). It is returned to the caller, which must surface it; it is never silently skipped.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the same loop, three times, inside
/// <c>CoreAncestorResolver.ApplyStamps</c> (two overloads) and <c>DeriveForHostAsync</c>. Extension: <c>Spaarke.Dataverse</c> cannot reference the BFF, so the bulk path
/// cannot call the resolver; moving the loop (and only the loop) is the extension, and all three BFF copies now call it.
/// Cost of doing nothing: the bulk path would need its own copy of the stamp rule, and the two would drift.</para>
/// </remarks>
public static class CoreAncestorStamps
{
    /// <summary>
    /// Write each stamp through <paramref name="write"/>, skipping the directly-bound target and any stamp whose lookup
    /// column the host lacks.
    /// </summary>
    /// <param name="stamps">The derived stamps, in derivation order.</param>
    /// <param name="hostColumns">Columns that exist on the host entity.</param>
    /// <param name="skipEntityType">The directly-bound target, whose lookup the caller already wrote (compared ignoring case).</param>
    /// <param name="write">Writes one lookup column on the row: the column name and its reference.</param>
    /// <returns>The stamps the host cannot store, in derivation order. Empty when every stamp was written or skipped.</returns>
    public static IReadOnlyList<CoreAncestorStamp> Apply(
        IEnumerable<CoreAncestorStamp> stamps,
        IReadOnlySet<string> hostColumns,
        string? skipEntityType,
        Action<string, EntityReference> write)
    {
        ArgumentNullException.ThrowIfNull(stamps);
        ArgumentNullException.ThrowIfNull(hostColumns);
        ArgumentNullException.ThrowIfNull(write);

        var unstampable = new List<CoreAncestorStamp>();
        foreach (var stamp in stamps)
        {
            if (skipEntityType is not null &&
                string.Equals(stamp.EntityType, skipEntityType, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!hostColumns.Contains(stamp.LookupAttribute))
            {
                unstampable.Add(stamp);
                continue;
            }

            write(stamp.LookupAttribute, new EntityReference(stamp.EntityType, stamp.RecordId));
        }

        return unstampable;
    }
}
