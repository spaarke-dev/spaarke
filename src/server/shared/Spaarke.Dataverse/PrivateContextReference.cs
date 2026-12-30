using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse;

/// <summary>
/// The reference columns that make a <c>sprk_communication</c> a PRIVATE message, and the test for one (fm task 056; design:
/// <c>projects/field-mapping-server-write-path-r1/notes/task-056-private-message-design.md</c>). Pure: no I/O.
/// </summary>
/// <remarks>
/// <para><b>Moved from</b> the BFF's <c>PrivateContextColumns</c> (data-onboarding task 015 slice 4d-2), which keeps its members
/// and calls this. <b>Who calls it.</b> <c>PrivateContextColumns</c>, <see cref="CoreAncestorTaxonomy.IsPrivateMessage"/> and the
/// bulk path's <c>PrivateMessageNeverFiledCheck</c> and <c>CoreAncestorStampJudgment</c>.</para>
/// <para>A reference is never a filing lookup: it decides where a private message is shown, never who reads it.
/// <c>PrivateContextColumnGuardTests</c> lists the only files that may name these columns, this class included.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the same constants and predicate in the BFF's
/// <c>PrivateContextColumns</c>. Extension: <c>Spaarke.Dataverse</c> cannot reference the BFF, and the derivation's pure half
/// (<see cref="CoreAncestorTaxonomy.DeriveStampsFromRow"/>) must answer "is this a private message". Cost of doing nothing: the
/// bulk-import derivation would stamp a core record onto a record filed under a private message.</para>
/// </remarks>
public static class PrivateContextReference
{
    /// <summary>The reference to a matter.</summary>
    public const string Matter = "sprk_privatecontextmatter";

    /// <summary>The reference to a project.</summary>
    public const string Project = "sprk_privatecontextproject";

    /// <summary>The reference to a work assignment.</summary>
    public const string WorkAssignment = "sprk_privatecontextworkassignment";

    /// <summary>All three reference columns.</summary>
    public static readonly IReadOnlyList<string> All = new[] { Matter, Project, WorkAssignment };

    /// <summary>
    /// The refusal of a write that would file a private message. The BFF's <c>PrivateMessageWriteGuard</c> and the bulk path's
    /// <c>PrivateMessageNeverFiledCheck</c> answer with it; a test pins <c>RecordOwnerRefusal.PrivateMessageNotFileable</c> equal.
    /// </summary>
    public const string NotFileableCode = "sdap.communication.private.not_fileable";

    /// <summary>
    /// Whether <paramref name="row"/> (a <c>sprk_communication</c> read with the reference columns) is a PRIVATE message: any
    /// reference column holds a record. A private message holds no filing anywhere, so every reader of a filing that meets one
    /// treats it as filed under nothing. A <c>null</c>, or an <see cref="EntityReference"/> to <see cref="Guid.Empty"/> that carries
    /// no alternate key, is no reference; any other value cannot be read as "no reference", so it counts as one (fail closed). A
    /// reference with key attributes names a record whatever its id; only a row being written holds one. A column the row was not
    /// read with is no reference: the caller reads the columns that exist.
    /// </summary>
    public static bool IsPrivate(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        foreach (var column in All)
        {
            if (!row.Attributes.TryGetValue(column, out var value) || value is null)
                continue;
            if (value is not EntityReference reference || reference.Id != Guid.Empty || reference.KeyAttributes is { Count: > 0 })
                return true;
        }

        return false;
    }
}
