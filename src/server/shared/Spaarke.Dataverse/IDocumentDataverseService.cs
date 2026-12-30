namespace Spaarke.Dataverse;

/// <summary>
/// Document CRUD operations and relationship queries.
/// Part of the IDataverseService composite (ISP segregation).
/// </summary>
public interface IDocumentDataverseService
{
    Task<string> CreateDocumentAsync(CreateDocumentRequest request, CancellationToken ct = default);
    Task<DocumentEntity?> GetDocumentAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// Reads the details a document search shows for each result, for many documents in one query (GitHub #3500). Each returned
    /// <see cref="DocumentEntity"/> carries only <c>Id</c>, <c>Name</c>, <c>CreatedOn</c>, <c>ModifiedOn</c>, <c>FileSize</c>,
    /// <c>Summary</c>, <c>Tldr</c>, <c>GraphDriveId</c> and <c>GraphItemId</c>; use <see cref="GetDocumentAsync"/> for a whole
    /// document. A document that no longer exists is absent from the result, not a fault. Reads with the service's own identity,
    /// like <see cref="GetDocumentAsync"/>: the caller decides who may see each row. Absent means deleted only while that identity
    /// has organization-level Read on <c>sprk_document</c>: a document it cannot read is absent too (a single
    /// <see cref="GetDocumentAsync"/> would fault instead).
    /// </summary>
    Task<IReadOnlyList<DocumentEntity>> GetDocumentSearchDetailsAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken ct = default);
    Task UpdateDocumentFieldsAsync(string documentId, Dictionary<string, object?> fields, CancellationToken ct = default);
    Task UpdateDocumentAsync(string id, UpdateDocumentRequest request, CancellationToken ct = default);
    Task DeleteDocumentAsync(string id, CancellationToken ct = default);
    Task<IEnumerable<DocumentEntity>> GetDocumentsByContainerAsync(string containerId, CancellationToken ct = default);
    Task<DocumentAccessLevel> GetUserAccessAsync(string userId, string documentId, CancellationToken ct = default);

    // Email-to-Document operations
    Task<DocumentEntity?> GetDocumentByEmailLookupAsync(Guid emailId, CancellationToken ct = default);

    /// <summary>
    /// Find the archived <c>.eml</c> <c>sprk_document</c> (<c>sprk_isemailarchive=true</c>) linked to a
    /// <c>sprk_communication</c> record via the <c>sprk_communication</c> lookup. Distinct from
    /// <see cref="GetDocumentByEmailLookupAsync"/>, which queries the OOB <c>email</c> activity lookup
    /// (<c>sprk_email</c>) — the Spaarke communication model archives against <c>sprk_communication</c>,
    /// not the OOB email entity. Returns null when the communication has no archived <c>.eml</c>.
    /// (email-communication-intelligence-r2 task 064 E1c — the reconciliation grid shows communications;
    /// this resolves the archive document to ingest into a chat session for wizard pre-seed.)
    /// </summary>
    Task<DocumentEntity?> GetEmailArchiveByCommunicationAsync(Guid communicationId, CancellationToken ct = default);
    Task<IEnumerable<DocumentEntity>> GetDocumentsByParentAsync(Guid parentDocumentId, CancellationToken ct = default);

    // Relationship query operations (visualization)

    /// <summary>
    /// How many rows the documents-by-record queries (<see cref="GetDocumentsByMatterAsync"/> and the project, invoice and work
    /// assignment siblings) return when the caller names no limit: the limit every caller had before the limit was a parameter.
    /// </summary>
    const int DocumentsByRecordDefaultLimit = 50;

    /// <summary>The most rows one Dataverse query returns (<c>QueryExpression.TopCount</c>'s maximum).</summary>
    const int DocumentsByRecordMaxLimit = 5000;

    /// <summary>
    /// A matter's documents by their <c>sprk_matter</c> lookup, newest first: <c>modifiedon</c> descending, then the document id, so the
    /// order, and which rows a cut keeps, are the same on every call (GitHub #3206). At most <paramref name="limit"/> rows (1 to
    /// <see cref="DocumentsByRecordMaxLimit"/>); a caller that must know whether the matter holds more asks for one row more than it shows.
    /// </summary>
    Task<IEnumerable<DocumentEntity>> GetDocumentsByMatterAsync(
        Guid matterId, Guid? excludeDocumentId = null, int limit = DocumentsByRecordDefaultLimit, CancellationToken ct = default);
    Task<IEnumerable<DocumentEntity>> GetDocumentsByProjectAsync(Guid projectId, Guid? excludeDocumentId = null, CancellationToken ct = default);
    Task<IEnumerable<DocumentEntity>> GetDocumentsByInvoiceAsync(Guid invoiceId, Guid? excludeDocumentId = null, CancellationToken ct = default);
    Task<IEnumerable<DocumentEntity>> GetDocumentsByWorkAssignmentAsync(Guid workAssignmentId, Guid? excludeDocumentId = null, CancellationToken ct = default);
    Task<IEnumerable<DocumentEntity>> GetDocumentsByConversationIndexAsync(string conversationIndexPrefix, Guid? excludeDocumentId = null, CancellationToken ct = default);
}
