using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Models.Ai.SemanticSearch;

/// <summary>
/// Individual search result from semantic search.
/// </summary>
public sealed record SearchResult
{
    /// <summary>
    /// Spaarke document ID (GUID).
    /// </summary>
    [JsonPropertyName("documentId")]
    public string? DocumentId { get; init; }

    /// <summary>
    /// SharePoint Embedded file ID (driveItem ID).
    /// </summary>
    [JsonPropertyName("speFileId")]
    public string? SpeFileId { get; init; }

    /// <summary>
    /// SharePoint Embedded drive ID. Needed (alongside speFileId) to invoke
    /// AI analysis endpoints like Document Profile / Summarize.
    /// </summary>
    [JsonPropertyName("driveId")]
    public string? DriveId { get; init; }

    /// <summary>
    /// Document display name.
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>
    /// Document type classification (e.g., "Contract", "Invoice").
    /// </summary>
    [JsonPropertyName("documentType")]
    public string? DocumentType { get; init; }

    /// <summary>
    /// File extension/type (e.g., "pdf", "docx").
    /// </summary>
    [JsonPropertyName("fileType")]
    public string? FileType { get; init; }

    /// <summary>
    /// Combined relevance score from RRF fusion (0.0-1.0).
    /// </summary>
    [JsonPropertyName("combinedScore")]
    public double CombinedScore { get; init; }

    /// <summary>
    /// Vector similarity score. Null in R1 (always populated by combinedScore).
    /// </summary>
    [JsonPropertyName("similarity")]
    public double? Similarity { get; init; }

    /// <summary>
    /// Keyword/BM25 score. Null in R1 (always populated by combinedScore).
    /// </summary>
    [JsonPropertyName("keywordScore")]
    public double? KeywordScore { get; init; }

    /// <summary>
    /// Highlighted text snippets containing matching content.
    /// </summary>
    [JsonPropertyName("highlights")]
    public IReadOnlyList<string>? Highlights { get; init; }

    /// <summary>
    /// Parent entity type (matter, project, invoice, account, contact).
    /// </summary>
    [JsonPropertyName("parentEntityType")]
    public string? ParentEntityType { get; init; }

    /// <summary>
    /// Parent entity ID (GUID).
    /// </summary>
    [JsonPropertyName("parentEntityId")]
    public string? ParentEntityId { get; init; }

    /// <summary>
    /// Parent entity display name.
    /// </summary>
    [JsonPropertyName("parentEntityName")]
    public string? ParentEntityName { get; init; }

    /// <summary>
    /// URL to access the file content.
    /// </summary>
    [JsonPropertyName("fileUrl")]
    public string? FileUrl { get; init; }

    /// <summary>
    /// URL to the Dataverse record.
    /// </summary>
    [JsonPropertyName("recordUrl")]
    public string? RecordUrl { get; init; }

    /// <summary>
    /// File size in bytes (from Dataverse <c>sprk_filesize</c> via post-search enrichment;
    /// also populated on the associated-only direct-Dataverse path). Used by the Documents
    /// PCF email wizard to enforce the 25 MB attachment-cap warning.
    /// </summary>
    [JsonPropertyName("fileSize")]
    public long? FileSize { get; init; }

    /// <summary>
    /// Document creation timestamp.
    /// </summary>
    [JsonPropertyName("createdAt")]
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>
    /// Document last update timestamp.
    /// </summary>
    [JsonPropertyName("updatedAt")]
    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>
    /// Name of the person who created the document (Dataverse <c>sprk_createdbyperson</c>, read after the search). Empty when that
    /// is empty, and never the BFF's application user from <c>createdby</c>. Withheld from a caller who is not an internal
    /// systemuser (GitHub #3677).
    /// </summary>
    [JsonPropertyName("createdBy")]
    public string? CreatedBy { get; init; }

    /// <summary>
    /// Document last-modified timestamp (from Dataverse <c>modifiedon</c> system field via post-search lookup; falls back to AI Search <c>updatedAt</c>).
    /// Mirrors <see cref="CreatedAt"/> for the modify lifecycle. Consumed by the Documents PCF list view for default sort (<c>modifiedAt DESC</c>) per FR-BFF-01.
    /// </summary>
    [JsonPropertyName("modifiedAt")]
    public DateTimeOffset? ModifiedAt { get; init; }

    /// <summary>
    /// Name of the person who last changed the document, read after the search (GitHub #3677): the <c>modifiedby</c> user when
    /// that user is a person (a form edit or a client write), otherwise the person in <c>sprk_modifiedbyperson</c> (stamped by the
    /// BFF on changes a person made), otherwise empty. Never the BFF's application user. Known limit: a person's form edit followed
    /// by a system write shows the earlier stamped person (or none) — no plugin runs on form edits. Withheld, like
    /// <see cref="CreatedBy"/>, from a caller who is not an internal systemuser. Consumed by the Documents PCF list view
    /// "Modified by" column (FR-BFF-01).
    /// </summary>
    [JsonPropertyName("modifiedBy")]
    public string? ModifiedBy { get; init; }

    /// <summary>
    /// AI-generated full summary (from Dataverse post-search lookup).
    /// </summary>
    [JsonPropertyName("summary")]
    public string? Summary { get; init; }

    /// <summary>
    /// AI-generated TL;DR (from Dataverse post-search lookup).
    /// </summary>
    [JsonPropertyName("tldr")]
    public string? Tldr { get; init; }

    /// <summary>
    /// The index row (counted from the start of the result set, so it already includes the request's offset) where this
    /// document first appeared. Server-only: the cross-record path uses it to say where the next page starts when it
    /// stops part-way through a fetch (GitHub #3422). Never serialized.
    /// </summary>
    [JsonIgnore]
    internal int? IndexPosition { get; init; }
}
