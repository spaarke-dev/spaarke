namespace Sprk.Bff.Api.Api.FieldMappings.Dtos;

/// <summary>
/// Response DTO for the push field mappings operation.
/// Returned by POST /api/v1/field-mappings/push endpoint.
/// </summary>
/// <remarks>
/// Provides detailed results of the push operation including counts of successfully updated,
/// failed, and skipped records. The operation continues on partial failures, allowing
/// callers to see which records succeeded and which failed.
/// </remarks>
public record PushFieldMappingsResponse
{
    /// <summary>
    /// Overall success indicator. True if at least one record was updated successfully
    /// and no critical errors occurred.
    /// </summary>
    public bool Success { get; init; }

    /// <summary>
    /// Logical name of the target entity that records were pushed to.
    /// </summary>
    public string TargetEntity { get; init; } = string.Empty;

    /// <summary>
    /// Total number of child records found to update.
    /// </summary>
    public int TotalRecords { get; init; }

    /// <summary>
    /// Number of records successfully updated.
    /// </summary>
    public int UpdatedCount { get; init; }

    /// <summary>
    /// Number of records that failed to update.
    /// </summary>
    public int FailedCount { get; init; }

    /// <summary>
    /// Number of records skipped (e.g., no changes needed).
    /// </summary>
    public int SkippedCount { get; init; }

    /// <summary>
    /// List of errors encountered during the operation.
    /// Each entry includes the record ID and error message.
    /// </summary>
    /// <remarks>Task 022 fix round 4: on a preview, the children the apply would not write under the mapping-source rule, each
    /// with its <see cref="PushFieldMappingsError.ReasonCode"/>; their values are not listed in <see cref="Changes"/>.</remarks>
    public PushFieldMappingsError[] Errors { get; init; } = [];

    /// <summary>
    /// Warning messages for non-fatal issues during processing.
    /// </summary>
    /// <remarks>spaarke-ip-module-r1: a push into IP rights that confirmed a field whose new value the caller can't see says once, with a fixed
    /// text that names no column, that it may not have changed; always, whatever became of it.</remarks>
    public string[] Warnings { get; init; } = [];

    /// <summary>
    /// Detailed results for each field mapping rule applied.
    /// Only populated when detailed results are requested.
    /// </summary>
    /// <remarks>Task 022c (unified-access-control-r2, 2026-11-12): a rule whose target is an access column (<c>sprk_issecure</c>,
    /// <c>sprk_accesspermission</c>, <c>sprk_accessinheritance</c>, <c>sprk_securitybu</c>, <c>sprk_containerid</c>) is never
    /// applied, on any table: its entry is <see cref="FieldMappingStatus.Skipped"/> and its
    /// <see cref="FieldMappingResultDto.ErrorMessage"/> carries the code <c>field_mapping.push.access_column_not_mapped</c>. A
    /// preview does not list the column in <see cref="Changes"/>.
    /// <para>Task 080: a rule onto a record lookup of an email document is skipped for that child only, with
    /// <see cref="FieldMappingResultDto.RecordId"/> set and the code <c>field_mapping.email_document_link_not_mapped</c>; a
    /// preview lists these entries here (and not the change), and the column is named once in <see cref="Warnings"/>.</para></remarks>
    public FieldMappingResultDto[] FieldResults { get; init; } = [];

    /// <summary>
    /// Task 040 (FR-34): true when the request asked for a preview and nothing was written. Absent from an ordinary push.
    /// </summary>
    public bool? Preview { get; init; }

    /// <summary>
    /// Task 040 (FR-34), preview only: one entry per child and column whose value would change. A child whose value is
    /// already the source's is not listed.
    /// </summary>
    public PushPreviewChange[]? Changes { get; init; }

    /// <summary>
    /// Task 040 (FR-34), preview only: how many candidate children were left out because the caller lacks Write on them.
    /// </summary>
    public int? SkippedNoWriteCount { get; init; }

    /// <summary>
    /// Task 040 (FR-34), preview only: true when more children exist than one push handles, so the list is partial.
    /// </summary>
    public bool? Truncated { get; init; }

    /// <summary>
    /// Task 040 (FR-23): how many of the profile's rules a push did not apply (Default, Concat, Template, or not set to
    /// Manual Refresh). Skipped and counted, never an error.
    /// </summary>
    /// <remarks>DI-051 (#3258): a rule whose source column is field-secured (or whose security cannot be told) is not applied
    /// either, unless the pushed rows are filed under the source by a listed Filing edge (task 065); it is counted here and the
    /// column it would have filled is named in <see cref="Warnings"/>.</remarks>
    public int? SkippedRuleCount { get; init; }

    /// <summary>
    /// #2181: the target columns of the Copy rules this push skipped because their Sync Mode is not Manual Refresh (One-time, the
    /// default of a new rule). Each is counted in <see cref="SkippedRuleCount"/> and named in <see cref="Warnings"/>; this is the
    /// structured list a client renders with its own text. Empty when no such rule was skipped; a column is listed once.
    /// </summary>
    public string[] OneTimeRuleColumns { get; init; } = [];

    /// <summary>
    /// Task 040 (FR-34), preview only: the confirmed ids (<c>childIds</c>) the server did not derive as children of the source
    /// for the caller. They are not previewed, and an apply refuses them per id; the client says they will not be updated.
    /// </summary>
    public Guid[]? RefusedChildIds { get; init; }

    /// <summary>
    /// DI-045 (#2098), apply only: the children the push stopped before, because of the request time budget. None of them was
    /// written, and none had a per-child step run. A family-mode push (one whose request sent <c>childIds</c>) continues by sending
    /// these ids again as <c>childIds</c>; an ordinary-mode push (no <c>childIds</c>) finds its children by its own query, so its
    /// caller re-runs the push instead of sending these ids (sending <c>childIds</c> would switch the server to family mode and its
    /// different child discovery). Null when every child was attempted. <see cref="TotalRecords"/>, <see cref="UpdatedCount"/>, <see cref="FailedCount"/> and <see cref="SkippedCount"/>
    /// count only the attempted children, and <see cref="Success"/> keeps its meaning over them.
    /// </summary>
    public Guid[]? NotAttemptedChildIds { get; init; }

    /// <summary>
    /// Task 035 (FR-13, FR-20): the local fields a push left alone — fields edited on the right itself — each with the value it holds
    /// and the value the family would give it. Listed by a preview and by an apply; never written without a confirmation
    /// (<see cref="PushFieldMappingsRequest.ConfirmedOverwrites"/>). Absent for every table that tracks no local fields.
    /// </summary>
    public PushConfirmItem[]? ConfirmItems { get; init; }
}

/// <summary>One local field a push kept (task 035): the record, the column, what it holds and what the family would write.</summary>
public record PushConfirmItem
{
    /// <summary>The child record.</summary>
    public Guid RecordId { get; init; }

    /// <summary>The child's display name, or null when the caller cannot read it.</summary>
    public string? Name { get; init; }

    /// <summary>The column's logical name.</summary>
    public string Column { get; init; } = string.Empty;

    /// <summary>What the field holds now, as text; null when empty. A field the caller can't see has one fixed text, whatever it holds.</summary>
    public string? Old { get; init; }

    /// <summary>What the family would write, as text; null when it would be cleared. A family's column the caller can't see has one fixed
    /// text, whatever it holds, also nothing: nothing is written then.</summary>
    public string? New { get; init; }

    /// <summary>
    /// Opaque. Echo it back with the confirmation: it binds the confirmation to the source record, the record, the column and the old
    /// and new value the caller was shown (a value they can't see counts as such, whatever it is). A stale-confirm
    /// guard only (an unkeyed hash): it is not a credential and grants nothing, since the
    /// overwrite is written as the caller and Dataverse checks their Write.
    /// </summary>
    public string Token { get; init; } = string.Empty;
}

/// <summary>
/// One value a push would change (task 040, FR-34 preview): the child, the column and what it holds now and would hold.
/// </summary>
public record PushPreviewChange
{
    /// <summary>The child record.</summary>
    public Guid RecordId { get; init; }

    /// <summary>The child's display name, or null when the caller cannot read it.</summary>
    public string? Name { get; init; }

    /// <summary>The target column's logical name.</summary>
    public string Column { get; init; } = string.Empty;

    /// <summary>What the column holds now, as text; null when empty.</summary>
    public string? From { get; init; }

    /// <summary>What the column would hold, as text; null when it would be cleared. Never a value the caller can't see: on a right that is a
    /// <see cref="PushConfirmItem"/>; on every other table, when a later rule reads a field the person may not see, a fixed text follows the
    /// value.</summary>
    public string? To { get; init; }

    /// <summary>
    /// The Assigned-To policies the change meets (UAC-r2 4a): "secure" (a suggestion, no access written), "restricted" (no
    /// contact grant) and "limited" (no organization grant). Empty for an ordinary column.
    /// </summary>
    public string[] Flags { get; init; } = [];
}

/// <summary>
/// Error details for a failed record update during push operation.
/// </summary>
public record PushFieldMappingsError
{
    /// <summary>
    /// GUID of the record that failed to update.
    /// </summary>
    public Guid RecordId { get; init; }

    /// <summary>
    /// Human-readable error message describing the failure.
    /// </summary>
    public string Error { get; init; } = string.Empty;

    /// <summary>
    /// Task 022 fix round 4: the stable code of a child the push does not write because of the mapping-source rule
    /// (<c>FieldMappingPushSourceGate</c>), one of <c>field_mapping.push.secure_source_not_isolated</c>,
    /// <c>field_mapping.push.secure_source_undetermined</c> and <c>field_mapping.push.secure_source_refile_not_allowed</c>
    /// (a secure source's push would change what the child is filed under, UAC-r2 (a)), and, task 022c,
    /// <c>field_mapping.push.restricted_source_not_restricted</c> (the source is Restricted and the child is not); null for every
    /// other entry. Carried on the apply and on the preview.
    /// </summary>
    public string? ReasonCode { get; init; }
}

/// <summary>
/// Result of applying a single field mapping rule to a record.
/// </summary>
public record FieldMappingResultDto
{
    /// <summary>
    /// Logical name of the source field that was read.
    /// </summary>
    public string SourceField { get; init; } = string.Empty;

    /// <summary>
    /// Logical name of the target field that was written.
    /// </summary>
    public string TargetField { get; init; } = string.Empty;

    /// <summary>
    /// Status of the mapping operation: "Mapped", "Skipped", or "Error".
    /// </summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>
    /// Error message if the mapping failed, null otherwise. On a skipped rule, why it was skipped; a stable code, where the skip
    /// has one, is in parentheses (task 022c: <c>field_mapping.push.access_column_not_mapped</c>).
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Task 080: the child an entry is about, when the skip is decided per child — a rule onto a record lookup of an email
    /// document is skipped for that child only (code <c>field_mapping.email_document_link_not_mapped</c>), on the apply and in a
    /// preview's <see cref="PushFieldMappingsResponse.FieldResults"/>. Null for every other entry. Additive.
    /// </summary>
    public Guid? RecordId { get; init; }
}

/// <summary>
/// Status values for field mapping results.
/// </summary>
public static class FieldMappingStatus
{
    /// <summary>
    /// Field was successfully mapped from source to target.
    /// </summary>
    public const string Mapped = "Mapped";

    /// <summary>
    /// Field was skipped (e.g., source value was null and not required).
    /// </summary>
    public const string Skipped = "Skipped";

    /// <summary>
    /// Field mapping failed due to an error.
    /// </summary>
    public const string Error = "Error";
}
