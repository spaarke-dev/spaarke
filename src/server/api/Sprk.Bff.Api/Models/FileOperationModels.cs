namespace Sprk.Bff.Api.Models;

/// <summary>
/// Response for /api/documents/{documentId}/open-links endpoint.
/// Contains URLs for opening documents in desktop Office applications and web.
/// </summary>
public record OpenLinksResponse(
    /// <summary>Desktop protocol URL (e.g., "ms-word:ofe|u|...") for opening in Office desktop app.</summary>
    string? DesktopUrl,
    /// <summary>SharePoint Embedded web URL for the file.</summary>
    string WebUrl,
    /// <summary>MIME type of the document.</summary>
    string MimeType,
    /// <summary>File name of the document.</summary>
    string FileName
);

/// <summary>
/// Request body for POST /api/documents/resolve-identity (spaarkeai-word-add-in-r1 task 012, FR-01).
/// </summary>
/// <remarks>
/// A body, not a query string, on purpose: the URL's path carries the file name, and request URLs are what
/// telemetry records.
/// </remarks>
public record ResolveDocumentIdentityRequest(
    /// <summary>The open document's absolute URL — <c>Office.context.document.url</c>, sent exactly as returned.</summary>
    string? DocumentUrl
);

/// <summary>
/// Request body for POST /api/documents/resolve-email-identity (spaarkeai-word-add-in-r1 task 120, UAT round 12 O6):
/// the open Outlook email's keys. A body, not a route segment: both keys identify a message in the caller's mailbox,
/// and request URLs are what telemetry records.
/// </summary>
public record ResolveEmailIdentityRequest(
    /// <summary>The RFC 5322 Message-ID — <c>Office.context.mailbox.item.internetMessageId</c>. Required.</summary>
    string? InternetMessageId,
    /// <summary>
    /// Optional: the Exchange item id of the same message — <c>Office.context.mailbox.item.itemId</c>. A task-pane save
    /// made before task 121 stored this value in <c>sprk_emailmessageid</c>, so without it such an email is never found.
    /// </summary>
    string? ExchangeItemId = null
);

/// <summary>
/// Response for POST /api/documents/resolve-identity. <see cref="Resolved"/> = <c>false</c> is a SUCCESSFUL
/// answer, not an error. For every <see cref="Reason"/> except <c>identity_conflict</c> the open document is not a
/// Spaarke document and the pane treats it as new. A 503 means "could not determine" — never treat it as new.
/// </summary>
public record DocumentIdentityResponse(
    /// <summary><c>true</c> when the URL resolved to a <c>sprk_document</c> the caller may read.</summary>
    bool Resolved,
    /// <summary>The <c>sprk_documentid</c>, bare lowercase (ADR-044). Null when not resolved.</summary>
    string? DocumentId,
    /// <summary><c>sprk_documentname</c>.</summary>
    string? DocumentName,
    /// <summary><c>sprk_filename</c>.</summary>
    string? FileName,
    /// <summary>The record the document belongs to, from its direct association slot. Null when unassociated.</summary>
    RelatedRecordIdentity? RelatedRecord,
    /// <summary>
    /// Why there is no identity, when <see cref="Resolved"/> is false: <c>not_cloud_document</c> (a local file),
    /// <c>not_resolvable</c> (Graph will not resolve the URL for this caller — no such item, or not visible to them;
    /// SharePoint does not distinguish the two), <c>not_spaarke_document</c> (the file exists but no
    /// <c>sprk_document</c> tracks it), or <c>identity_conflict</c> (a row holds this file's item id under a different
    /// drive — NOT a new document; do not offer save-as-new). Null when resolved. Task 120: the email route
    /// (<c>resolve-email-identity</c>, same response) answers <c>not_saved</c> when no saved <c>.eml</c> carries
    /// the email's keys.
    /// </summary>
    string? Reason,
    /// <summary>
    /// Task 132 (review F1): <c>true</c> only when the document is filed to a record THROUGH its communication but this
    /// caller may not see it (not readable, or the check could not be made), so <see cref="RelatedRecord"/> is null
    /// although the document is not unfiled. The pane then treats the record as unknown — never "not filed", never a
    /// filing offer. Null (not <c>false</c>) in every other case; older clients ignore it.
    /// </summary>
    bool? RelatedRecordWithheld = null,
    /// <summary>
    /// spaarkeai-word-add-in-r1 task 141: on <c>resolve-email-identity</c> only, the names of the saved <c>.eml</c>'s child
    /// documents the caller may read (each child's <c>sprk_documentname</c> and <c>sprk_filename</c> — the name rule of
    /// <c>EmailAttachmentAddPlanner.IsAlreadySaved</c>), so the pane can mark which attachments are saved: an attachment is saved
    /// when its file name is one of these, case-insensitive. Omitted when nothing can be said (the other identity routes, or the
    /// child read failed): an older pane, and a failed read, behave as before. Empty = no saved child.
    /// </summary>
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? SavedAttachmentNames = null,
    /// <summary>
    /// spaarkeai-word-add-in-r1 task 145: on <c>resolve-email-identity</c> only, exactly when <see cref="SavedAttachmentNames"/> is
    /// present: per attachment name (<c>sprk_documentname</c>; case-insensitive keys, one per name, the first spelling seen), the
    /// number of the saved attachment documents that list already covers. The pane marks an attachment name the email has N times
    /// saved when the count is at least N, unsaved at 0, and partly saved in between. Omitted when the names are (an older pane,
    /// and a read or check that faulted, behave as before).
    /// </summary>
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, int>? SavedAttachmentCounts = null,
    /// <summary>
    /// spaarkeai-word-add-in-r1 task 157a (uac-r2 review S16): on <c>resolve-email-identity</c> only, the id (bare lowercase, ADR-044) of
    /// the email's <c>sprk_communication</c>, present only when the caller may read it (the communication routes' visibility check and,
    /// for a caller who is not internal, the Restricted veto), so the pane can call <c>PATCH /api/communications/{id}/filing</c>. On a
    /// resolved answer it is the <c>.eml</c>'s own communication; on a <c>not_saved</c> answer it comes with
    /// <see cref="CommunicationRecord"/> (both or neither). Omitted otherwise: an unreadable, unfiled or absent communication answers
    /// byte for byte as before.
    /// </summary>
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? CommunicationId = null,
    /// <summary>
    /// Task 157a (R11): on a <c>not_saved</c> answer of <c>resolve-email-identity</c> only, the record the email's communication is filed
    /// to, when only the communication exists (no <c>.eml</c> the caller may read) and the caller may read both the communication and
    /// that record. The pane shows "This email is in Spaarke, filed to {record}" and still offers Save. Task 157 fix round 1 (D-R1): also
    /// on a resolved answer, next to <see cref="CommunicationId"/>, when the communication is filed and the caller may read that record:
    /// the communication's OWN filing (which may differ from <see cref="RelatedRecord"/>), the record Change and Clear act on. Omitted in
    /// every other case.
    /// </summary>
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    RelatedRecordIdentity? CommunicationRecord = null,
    /// <summary>
    /// Task 157a (uac-r2 review S17): on <c>resolve-email-identity</c> only, exactly when <see cref="SavedAttachmentNames"/> is present:
    /// one entry per saved attachment document that list already covers (the same documents, after the same <c>read</c> check), with its
    /// attachment name and its file size, so the pane skips an attachment only when a readable saved one has the same name AND size.
    /// </summary>
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<SavedAttachmentFile>? SavedAttachmentFiles = null,
    /// <summary>
    /// Task 157 fix round 2b: the raw <c>sprk_associationstatus</c> option value of the email's communication, given ONLY with
    /// <see cref="CommunicationRecord"/> (the same answers, after the same checks), so the refile dialog can put C's status back when a
    /// Clear fails after its confirm was saved. Omitted when C has no status, and everywhere <see cref="CommunicationRecord"/> is omitted:
    /// every <c>not_saved</c> refusal stays byte for byte as before.
    /// </summary>
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? CommunicationStatus = null
)
{
    public static DocumentIdentityResponse NoIdentity(string reason) => new(false, null, null, null, null, reason);
}

/// <summary>
/// spaarkeai-word-add-in-r1 task 157a: one saved attachment document of an email that the caller may read
/// (<see cref="DocumentIdentityResponse.SavedAttachmentFiles"/>).
/// </summary>
public record SavedAttachmentFile(
    /// <summary>The attachment's own name (<c>EmailAttachmentAddPlanner.AttachmentNameOf</c>, the key of <c>savedAttachmentCounts</c>).</summary>
    string Name,
    /// <summary>The document's <c>sprk_filesize</c> in bytes; omitted when the document records none.</summary>
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    long? Size = null
);

/// <summary>The record a resolved document is associated with (spaarkeai-word-add-in-r1 task 012).</summary>
public record RelatedRecordIdentity(
    /// <summary>Dataverse logical name, e.g. <c>sprk_matter</c>.</summary>
    string EntityType,
    /// <summary>Record id, bare lowercase (ADR-044).</summary>
    string Id,
    /// <summary>
    /// The record's PRIMARY NAME attribute value, unchanged since task 012 (existing consumers — e.g. the
    /// Create-To-Do "regarding" fields — read this). NOT reliable as a display name on its own: for
    /// <c>sprk_matter</c>/<c>sprk_project</c> the primary name attribute IS the record's NUMBER, so this is a
    /// number for those two types and a descriptive name for Invoice/WorkAssignment. New callers that need
    /// BOTH a descriptive name and a number (task 026's related-record card) should use
    /// <see cref="DisplayName"/> and <see cref="Number"/> instead, which are correctly labeled regardless of
    /// entity type.
    /// </summary>
    string? Name,
    /// <summary>
    /// The record's DESCRIPTIVE name (task 026 / FR-09) — always the human-readable name, never a number,
    /// regardless of which attribute happens to be the entity's Dataverse primary name. Null when the related
    /// record could not supply one.
    /// </summary>
    string? DisplayName = null,
    /// <summary>
    /// The record's NUMBER (task 026 / FR-09) — e.g. <c>sprk_matternumber</c>, <c>sprk_invoicenumber</c>.
    /// Null when the entity type has no number field, or the record has none set (a pane-created Matter has no
    /// number until the separate numbering project ships — <c>notes/030-numbering-handoff.md</c>). The card
    /// MUST render this blank gracefully, never as an error.
    /// </summary>
    string? Number = null
);

public record UpdateFileRequest(
    string? Name = null,
    string? ParentReferenceId = null
);

public record RangeHeader(
    long Start,
    long End
)
{
    public static RangeHeader? Parse(string? rangeHeader)
    {
        if (string.IsNullOrWhiteSpace(rangeHeader))
            return null;

        // Expected format: "bytes=0-1023" or "bytes=0-"
        if (!rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return null;

        var rangeValue = rangeHeader["bytes=".Length..];
        var parts = rangeValue.Split('-');

        if (parts.Length != 2)
            return null;

        if (!long.TryParse(parts[0], out var start) || start < 0)
            return null;

        // Handle "bytes=0-" (open-ended range)
        if (string.IsNullOrEmpty(parts[1]))
            return new RangeHeader(start, long.MaxValue);

        if (!long.TryParse(parts[1], out var end) || end < start)
            return null;

        return new RangeHeader(start, end);
    }

    public bool IsValid => Start >= 0 && End >= Start;

    public long RequestedLength => End == long.MaxValue ? long.MaxValue : End - Start + 1;
}

public record FileContentResponse(
    Stream Content,
    long ContentLength,
    string ContentType,
    string? ETag,
    long? RangeStart = null,
    long? RangeEnd = null,
    long? TotalSize = null
)
{
    public bool IsRangeRequest => RangeStart.HasValue && RangeEnd.HasValue;

    public string? ContentRangeHeader => IsRangeRequest
        ? $"bytes {RangeStart}-{RangeEnd}/{(TotalSize?.ToString() ?? "*")}"
        : null;
}

public static class FileOperationExtensions
{
    public static bool IsValidFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        // Check for invalid characters
        var invalidChars = new[] { '<', '>', ':', '"', '|', '?', '*', '/', '\\' };
        if (name.Any(c => invalidChars.Contains(c) || char.IsControl(c)))
            return false;

        // Check reserved names
        var reservedNames = new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
        var nameWithoutExtension = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
        if (reservedNames.Contains(nameWithoutExtension))
            return false;

        // Check length
        if (name.Length > 255)
            return false;

        // Cannot end with space or period
        if (name.EndsWith(' ') || name.EndsWith('.'))
            return false;

        return true;
    }

    public static bool IsValidItemId(string? itemId)
    {
        return !string.IsNullOrWhiteSpace(itemId) && itemId.Length <= 128;
    }
}
