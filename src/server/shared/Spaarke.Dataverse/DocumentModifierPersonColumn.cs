using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse;

/// <summary>
/// The server-stamped "Modified By (Person)" lookup on <c>sprk_document</c> — <c>sprk_modifiedbyperson</c>, to
/// <c>systemuser</c> — as the document update seams write it (GitHub #3677, owner decision 2026-12-07).
/// </summary>
/// <remarks>
/// <para><b>Why it exists.</b> Document search shows "Modified by". <c>modifiedby</c> on a document is usually the BFF's
/// application user, because the BFF writes the row app-only; the person who asked for the change is nowhere on the row.
/// This column is that person, recorded by the BFF on the changes a person made. It mirrors
/// <see cref="RecordCreatorPersonColumn"/> (<c>sprk_createdbyperson</c>) for the last change instead of the first.</para>
/// <para><b>Not field-secured.</b> Unlike the creator column, this one is informational: it is not part of the access
/// model (nothing reads it to decide who may see or move a row), so a forged value grants nothing and the column carries no
/// field-level security (<c>scripts/Set-DocumentModifiedByPersonSchema.ps1</c>).</para>
/// <para><b>Who stamps it, and who does not.</b> Only a caller that writes a change a person made — a document create on a
/// person's behalf, the document PUT route, a file attach (<c>POST /documents/{id}/file</c>), a Compose save, an Office save or
/// version save, check-in — through <c>UpdateDocumentRequest.ModifiedByPersonId</c> / <see cref="StampIfKnown"/> (SDK) or
/// <see cref="BindIfKnown"/> (Web API). System writes (indexing stamps, AI profile and analysis writes, upload finalization,
/// relocation) never do, so the column keeps the last PERSON's stamp. One spelling: the BFF's reader and writers take the
/// names from here so they cannot drift.</para>
/// </remarks>
public static class DocumentModifierPersonColumn
{
    /// <summary>The lookup's logical name (SDK writes, query column sets).</summary>
    public const string LogicalName = "sprk_modifiedbyperson";

    /// <summary>The lookup's single-valued navigation property (Web API binds).</summary>
    public const string NavigationProperty = "sprk_ModifiedByPerson";

    /// <summary>The table the lookup points at.</summary>
    public const string TargetEntity = "systemuser";

    /// <summary>
    /// Stamps <paramref name="systemUserId"/> on an SDK update payload. Nothing when there is no person — a writer that cannot
    /// name the person records nobody, never the application user.
    /// </summary>
    public static void StampIfKnown(Entity entity, Guid? systemUserId)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (systemUserId is { } person && person != Guid.Empty)
            entity[LogicalName] = new EntityReference(TargetEntity, person);
    }

    /// <summary>Binds <paramref name="systemUserId"/> on a Web API update payload. Nothing when there is no person.</summary>
    public static void BindIfKnown(IDictionary<string, object?> payload, Guid? systemUserId)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (systemUserId is { } person && person != Guid.Empty)
            payload[NavigationProperty + "@odata.bind"] = $"/systemusers({person:D})";
    }
}
