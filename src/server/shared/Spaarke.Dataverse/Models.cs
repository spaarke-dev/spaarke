using System.Text.Json.Serialization;

namespace Spaarke.Dataverse;

/// <summary>
/// Request model for creating a new document
/// </summary>
public class CreateDocumentRequest
{
    public required string Name { get; set; }
    public required string ContainerId { get; set; }
    public string? Description { get; set; }

    /// <summary>
    /// The team that will own the new <c>sprk_document</c> — the acting user's business-unit DEFAULT OWNER
    /// TEAM (owner decision, spaarkeai-word-add-in-r1 task 080). When set, <c>ownerid</c> is assigned to this
    /// team and <c>owningbusinessunit</c> DERIVES from it.
    /// </summary>
    /// <remarks>
    /// <para><b>Why the caller supplies it rather than this library resolving it.</b> Resolving "business unit
    /// → default owner team" needs a BFF service (<c>IRecordOwnershipResolver</c>), and
    /// <c>Spaarke.Dataverse</c> must not depend on BFF services. Passing an already-resolved id mirrors the
    /// shipped precedent, <c>RecordCreationRequest.OwnerSystemUserId</c>.</para>
    /// <para><b>Required in practice, nullable in shape.</b> Since unified-access-control-r2 task 146 (#1034)
    /// <c>DataverseServiceClientImpl.CreateDocumentAsync</c> REFUSES (throws, before any write) when this is null:
    /// every caller resolves it, and "null keeps the calling identity" made the BFF application user the owner, in
    /// the ROOT business unit (measured 2026-09-22, ALL 512 existing rows sat there, unreachable by any child-BU user
    /// at Deep depth, and readable by every root-BU user — which is how a secure record's documents were never
    /// isolated). It stays a nullable property so the JSON shape of this shared contract does not change.</para>
    /// <para>🔒 <b>Never bound from a request body</b> (<see cref="JsonIgnoreAttribute"/>). <c>POST /api/v1/documents</c>
    /// binds this class directly with <c>[FromBody]</c>, so without the attribute any caller could choose the team —
    /// and so the business unit — that owns the document it creates, including a secure business unit it has no
    /// access to. The owner is a server-side decision (write-path invariant I-6), never a client input.</para>
    /// </remarks>
    [JsonIgnore]
    public Guid? OwningTeamId { get; set; }

    /// <summary>
    /// OPTIONAL caller-supplied primary key for the new <c>sprk_document</c>. When null (every caller except
    /// the Office document-create save path and the invoice submission intake) Dataverse mints the id exactly as before.
    /// </summary>
    /// <remarks>
    /// <para><b>Why a shared contract gained this</b> (FR-02, spaarkeai-word-add-in-r1 task 014). The Office
    /// save stamps the <c>sprk_document</c> GUID INTO the bytes it uploads, and on a CREATE the upload
    /// necessarily precedes the row — so the id has to be known before Dataverse would otherwise mint it. The
    /// BFF pre-assigns it, stamps it, uploads, and then creates the row WITH that key. The alternatives were
    /// worse: reordering the save to create-row-before-upload changes when content dedup runs (an explicit
    /// escalation trigger on that task), and uploading unstamped then writing a second stamped version doubles
    /// the SPE writes and leaves a window where the stored bytes carry no stamp.</para>
    /// <para><b>Additive and opt-in.</b> Existing callers are unchanged; this is stated explicitly in the PR
    /// per root CLAUDE.md §10 because <c>Spaarke.Dataverse</c> is consumed beyond the BFF.</para>
    /// <para><b>Honest cost.</b> Microsoft's guidance prefers platform-generated sequential GUIDs for
    /// clustered-index locality. A caller-supplied random GUID is supported but gives that up for these rows —
    /// a performance note, not a correctness one.</para>
    /// <para>🔒 <b>Never bound from a request body</b> (<see cref="JsonIgnoreAttribute"/>), for the same reason as
    /// <see cref="OwningTeamId"/>: <c>POST /api/v1/documents</c> binds this class directly, and a client-chosen primary
    /// key lets a caller probe for, or collide with, the id of a row it cannot see. Only server code sets
    /// it: the Office save path, and the invoice submission intake (ebilling-r1 task 044, so a create whose reply is lost is
    /// still deleted by its id) (task 080 found both properties bindable; neither was intended as a wire field).</para>
    /// </remarks>
    [JsonIgnore]
    public Guid? Id { get; set; }

    /// <summary>
    /// The PERSON who asked for the document (unified-access-control-r2 task 146 c1-r1, owner round 13 item 9), written as
    /// <see cref="RecordCreatorPersonColumn.LogicalName"/>: this create is app-only, so <c>createdby</c> is the BFF
    /// application user. Resolved by the BFF from the request's own caller; <c>null</c> for a writer that acts for nobody
    /// (inbound mail). 🔒 Never bound from a request body, for the same reason as <see cref="OwningTeamId"/>.
    /// </summary>
    [JsonIgnore]
    public Guid? CreatedByPersonId { get; set; }

    /// <summary>
    /// The <c>sprk_communication</c> the new document belongs to, written as <c>sprk_relatedcommunication</c> IN the
    /// create (spaarkeai-word-add-in-r1 task 130, #2126). The Office save sets it for every document it creates from an
    /// email — the <c>.eml</c>, each attachment of it, and a single attachment saved on its own — so the document's
    /// visibility follows its email's communication from its first write. Null for every other caller.
    /// </summary>
    /// <remarks>
    /// 🔒 <b>Never bound from a request body</b> (<see cref="JsonIgnoreAttribute"/>), for the same reason as
    /// <see cref="OwningTeamId"/>: <c>POST /api/v1/documents</c> binds this class directly, and a client-chosen link would let
    /// a caller attach a document to a communication it cannot see, or detach one from an internal-only email.
    /// </remarks>
    [JsonIgnore]
    public Guid? RelatedCommunicationId { get; set; }

    /// <summary>
    /// The document's own <c>sprk_accesspermission</c> option value, written IN the create when set (task 130). The Office
    /// save sets Restricted only for a document saved from an email that cannot be identified (no communication to link);
    /// null leaves the column at its default (Standard). 🔒 Never bound from a request body, as <see cref="OwningTeamId"/>.
    /// </summary>
    [JsonIgnore]
    public int? AccessPermission { get; set; }

    /// <summary>
    /// The document's own-narrowing record (<c>sprk_accessinheritance</c>, the task 175 / 189 JSON), written IN the same create
    /// as <see cref="AccessPermission"/> (unified-access-control-r2 task 189, D7 T7a). Without it, a Restricted that equals the
    /// parents' value reads as inherited and is widened when they widen. Set together with <see cref="AccessPermission"/>,
    /// never alone; the create refuses a value without its record. 🔒 Never bound from a request body, as
    /// <see cref="OwningTeamId"/>.
    /// </summary>
    [JsonIgnore]
    public string? AccessInheritanceRecord { get; set; }

    /// <summary>
    /// ebilling-r1 task 095 (procedure-and-file-model.md 9.1): the invoice-submission marker
    /// (<c>sprk_restrictedbysubmission</c>, task 088), written IN the create of an <c>.eml</c> Document the Outlook add-in's
    /// Submit Invoice (<c>POST /api/finance/invoice-submissions/from-email</c>) saves. Set only together with an own
    /// <see cref="AccessPermission"/> and its <see cref="AccessInheritanceRecord"/> (the submission's own Restricted narrowing);
    /// the create refuses a marker without them. Written in no update payload (<c>SubmissionMarkerWriterGuardTests</c>).
    /// 🔒 Never bound from a request body, as <see cref="OwningTeamId"/>.
    /// </summary>
    [JsonIgnore]
    public bool RestrictedBySubmission { get; set; }

    /// <summary>
    /// The record the new document is filed to (its association lookup), written IN the create
    /// (field-mapping-server-write-path-r1 task 030b, FR-18, word gaps G1/G2). Set only through
    /// <see cref="DocumentAssociationMap.TryApply(CreateDocumentRequest, string?, Guid?)"/>; null files the document nowhere.
    /// </summary>
    /// <remarks>
    /// <para><b>Why in the create.</b> A document has no stamp column of its own: its root (write-path invariant I-1) is read
    /// from this lookup, and its owner (I-6) is decided over it. Written in a follow-up update, a document existed, however
    /// briefly, filed nowhere, and stayed so when that update failed.</para>
    /// <para>🔒 <b>Never bound from a request body</b> (<see cref="JsonIgnoreAttribute"/>), for the same reason as
    /// <see cref="OwningTeamId"/>: <c>POST /api/v1/documents</c> binds this class directly, and a client-chosen association would
    /// file a document to a record whose AppendTo nobody checked.</para>
    /// <para>The setter is internal: outside this assembly the association is set only through
    /// <see cref="DocumentAssociationMap.TryApply(CreateDocumentRequest, string?, Guid?)"/>, and the create's stager refuses a
    /// column that is not one of the map's.</para>
    /// </remarks>
    [JsonIgnore]
    public DocumentAssociationBind? Association { get; internal set; }

    /// <summary>
    /// The records of an email's filing that go in the <c>sprk_related{type}</c> columns, written IN the create beside
    /// <see cref="Association"/> (spaarkeai-word-add-in-r1 task 155a): an email document created after its communication C exists
    /// takes C's WHOLE filing in one write, the governing record in <see cref="Association"/> and every other record here. Null
    /// writes nothing.
    /// </summary>
    /// <remarks>
    /// <para>Set only through <see cref="EmailDocumentFilingMap.TryApply(CreateDocumentRequest, IReadOnlyDictionary{string, Microsoft.Xrm.Sdk.EntityReference?})"/>
    /// over the plan <c>EmailDocumentFilingMirror.CreateFiling</c> decided: the column choice is the mapping's, never a second table.
    /// The create's stager refuses a column that is not one of <see cref="EmailDocumentFilingMap.RelatedFields"/> with its verified
    /// target, an empty id, a column twice, and a column <see cref="Association"/> already holds.</para>
    /// <para>🔒 <b>Never bound from a request body</b> (<see cref="JsonIgnoreAttribute"/>), for the same reason as
    /// <see cref="Association"/>: <c>POST /api/v1/documents</c> binds this class directly, and a client-chosen filing would file a
    /// document to records whose AppendTo nobody checked. The setter is internal.</para>
    /// </remarks>
    [JsonIgnore]
    public IReadOnlyList<DocumentAssociationBind>? RelatedFiling { get; internal set; }

    /// <summary>
    /// The document this one belongs to (an email attachment's email document), written as <c>sprk_parentdocument</c> IN the
    /// create (field-mapping-server-write-path-r1 task 034). An attachment carries its parent link in the create; null for
    /// every caller that has no parent document.
    /// </summary>
    /// <remarks>
    /// 🔒 <b>Never bound from a request body</b> (<see cref="JsonIgnoreAttribute"/>), for the same reason as
    /// <see cref="OwningTeamId"/>: <c>POST /api/v1/documents</c> binds this class directly, and a client-chosen parent would
    /// attach a document to one the caller cannot see.
    /// </remarks>
    [JsonIgnore]
    public Guid? ParentDocumentLookup { get; set; }

    /// <summary>
    /// The SharePoint Embedded file the new document points at, written IN the create (field-mapping-server-write-path-r1
    /// task 030b): <c>sprk_graphdriveid</c>, <c>sprk_graphitemid</c> with its field-secured copy
    /// (<see cref="DocumentPointerBinding.BoundItemIdColumn"/>, same write, same value), and <c>sprk_filepath</c> when known.
    /// The Office creates set it: their upload runs before the create, so the pointer is final when the row is written.
    /// Null for every other caller.
    /// </summary>
    /// <remarks>
    /// 🔒 <b>Never bound from a request body</b> (<see cref="JsonIgnoreAttribute"/>), for the same reason as
    /// <see cref="OwningTeamId"/>: <c>POST /api/v1/documents</c> binds this class directly, and only the server places a file.
    /// </remarks>
    [JsonIgnore]
    public DocumentFilePointer? FilePointer { get; set; }

    /// <summary>
    /// The <c>sprk_servicerequest</c> the new document is filed on, written as <c>sprk_relatedservicerequest</c> IN the create
    /// (spaarke-intake-pipeline-r1 task 015: the NDA harness files its outputs on the request they answer). Null for every other
    /// caller.
    /// </summary>
    /// <remarks>
    /// <para>A dedicated property rather than an entry of <see cref="DocumentAssociationMap"/>: the map is the closed set of
    /// association types a CALLER may name (it is kept in lockstep with the access filter), and no caller names a service request.
    /// The intake harness sets this from the run it is persisting, never from input.</para>
    /// <para>🔒 <b>Never bound from a request body</b> (<see cref="JsonIgnoreAttribute"/>), for the same reason as
    /// <see cref="OwningTeamId"/>: <c>POST /api/v1/documents</c> binds this class directly, and a client-chosen link would file a
    /// document on a request the caller cannot see.</para>
    /// </remarks>
    [JsonIgnore]
    public Guid? RelatedServiceRequestId { get; set; }

    /// <summary>
    /// The standard the document was produced against, for example "Spaarke NDA – Mutual v1.3", written as
    /// <c>sprk_sourcestandard</c> IN the create (spaarke-intake-pipeline-r1 task 015, NFR-09: every output records the pinned
    /// standard version). Null writes nothing. 🔒 Never bound from a request body, as <see cref="OwningTeamId"/>.
    /// </summary>
    [JsonIgnore]
    public string? SourceStandard { get; set; }

    /// <summary>
    /// The document's <c>sprk_sourcetype</c> option value, written IN the create (spaarkeai-word-add-in-r1 task 155g). The Office
    /// save sets Email Attachment (659490004) for an attachment saved on its own, so the document is an email document of its
    /// communication from its first write (<c>EmailDocumentClassifier</c>) and follows a later re-file of it. Null writes nothing.
    /// </summary>
    /// <remarks>
    /// <para><b>Why in the create.</b> Written in a follow-up update, a failed update left the document hand-linked
    /// (<c>LinkedOnly</c>): it stayed on its record when its communication was later re-filed to a secure one.</para>
    /// <para>🔒 <b>Never bound from a request body</b> (<see cref="JsonIgnoreAttribute"/>), for the same reason as
    /// <see cref="OwningTeamId"/>: <c>POST /api/v1/documents</c> binds this class directly, and a client-chosen email
    /// classification would decide whether a document moves with a communication.</para>
    /// </remarks>
    [JsonIgnore]
    public int? SourceType { get; set; }

    /// <summary>
    /// The document's <c>sprk_isemailarchive</c> flag, written IN the create (spaarkeai-word-add-in-r1 task 155g). The Office save
    /// sets it for an email's <c>.eml</c>, so the document is its communication's archive from its first write. Null writes nothing.
    /// </summary>
    /// <remarks>
    /// <para><b>Why in the create.</b> Written in a follow-up update, a failed update left the <c>.eml</c> hand-linked
    /// (<c>LinkedOnly</c>): it stayed on its record when its communication was later re-filed to a secure one.</para>
    /// <para>🔒 <b>Never bound from a request body</b> (<see cref="JsonIgnoreAttribute"/>), for the same reason as
    /// <see cref="OwningTeamId"/>: <c>POST /api/v1/documents</c> binds this class directly, and the archive flag is a BFF-owned
    /// column (the archive link sweep turns it into a communication link).</para>
    /// </remarks>
    [JsonIgnore]
    public bool? IsEmailArchive { get; set; }

    /// <summary>
    /// What an email attachment's document says about its file and its email, written IN the create (#4857). Written in a follow-up
    /// update, a failed update left the document without file name, size and type, and nothing completed it. Null writes nothing.
    /// 🔒 Never bound from a request body, as <see cref="OwningTeamId"/>.
    /// </summary>
    [JsonIgnore]
    public EmailAttachmentDetails? AttachmentDetails { get; set; }
}

/// <summary>The file and parent-email columns of an email attachment's document (<see cref="CreateDocumentRequest.AttachmentDetails"/>, #4857).</summary>
public sealed record EmailAttachmentDetails
{
    public required string FileName { get; init; }
    public required long FileSize { get; init; }
    public string? MimeType { get; init; }

    /// <summary>The file's extension, without the dot.</summary>
    public string? FileType { get; init; }
    public required int DocumentType { get; init; }
    public required int RelationshipType { get; init; }
    public string? ParentFileName { get; init; }
    public string? ParentGraphItemId { get; init; }
    public string? ConversationIndex { get; init; }

    /// <summary>The parent email's internet message id (<c>sprk_emailparentid</c>).</summary>
    public string? ParentMessageId { get; init; }
}

/// <summary>
/// The SharePoint Embedded file a <see cref="CreateDocumentRequest"/> points its new document at (task 030b).
/// </summary>
/// <param name="DriveId">The container's drive id (<c>sprk_graphdriveid</c>).</param>
/// <param name="ItemId">The drive item id (<c>sprk_graphitemid</c> and its bound copy).</param>
/// <param name="WebUrl">The item's web URL (<c>sprk_filepath</c>); null writes nothing.</param>
public sealed record DocumentFilePointer(string DriveId, string ItemId, string? WebUrl);

/// <summary>
/// One <c>sprk_document</c> association lookup and the record it points at, as a create writes it (task 030b):
/// <c>document[Field.LogicalName] = EntityReference(Field.TargetEntityLogicalName, RecordId)</c>.
/// </summary>
/// <param name="Field">The lookup, always an entry of <see cref="DocumentLinkFields.All"/>.</param>
/// <param name="RecordId">The record the document is filed to.</param>
public sealed record DocumentAssociationBind(DocumentLinkField Field, Guid RecordId);

/// <summary>
/// The ONE place that maps a caller-supplied association type onto a document's lookup field: an
/// <see cref="UpdateDocumentRequest"/>'s, or (task 030b) the association a <see cref="CreateDocumentRequest"/> is created with.
/// </summary>
/// <remarks>
/// <para>Created 2026-09-03 (unified-access-control-r2 item 7). It replaces <b>four</b> hand-written
/// copies of the same switch that had already drifted apart:</para>
/// <list type="bullet">
///   <item><c>UploadFinalizationWorker.ApplyAssociationLookup</c> — accepted <b>only friendly</b>
///     names ("matter"), warn-and-continue on a miss</item>
///   <item><c>OfficeDocumentPersistence</c> — accepted friendly <b>and</b> logical, warn-and-continue</item>
///   <item><c>EmailAttachmentProcessor</c> — accepted <b>only logical</b> names ("sprk_matter"),
///     warn-and-continue</item>
///   <item><c>RecordMatchEndpoints</c> — only logical, and the <b>only</b> one that failed closed</item>
/// </list>
/// <para>The drift was the defect: the same association token silently dropped in one path and
/// applied in another purely because of which spelling that copy happened to list. This map accepts
/// <b>both</b> spellings for every supported type, so a caller cannot lose an association by picking
/// the "wrong" form.</para>
///
/// <para><b>Supported types are exactly those with a real lookup column on <c>sprk_document</c></b>,
/// verified against live Dataverse metadata 2026-09-03: <c>sprk_matter</c>, <c>sprk_project</c>,
/// <c>sprk_invoice</c>, <c>sprk_workassignment</c>, <c>sprk_event</c>. Do not add a case here without
/// confirming the column exists — a case that sets a property no column backs produces a Dataverse
/// write error, and one that is missing produces a silently unassociated document.</para>
///
/// <para>⚠️ <b>One known gap — deliberately NOT mapped, because no column exists: <c>account</c></b> (removed
/// from the Office endpoint's allow-list 2026-09-04; see the alias table's remarks). CORRECTED 2026-09-30: this
/// paragraph used to list <c>contact</c> and <c>sprk_todo</c> as unmapped too — both ARE mapped, to
/// <c>sprk_relatedcontact</c> / <c>sprk_relatedtodo</c> (added 2026-09-04), as the alias table below shows.</para>
/// </remarks>
public static class DocumentAssociationMap
{
    /// <summary>
    /// Every association spelling a caller may send, mapped to the entity's logical name. The ONE alias table:
    /// <see cref="TryApply(UpdateDocumentRequest, string?, Guid?)"/> resolves through it, and so does record ownership (task 080), which needs the
    /// target's logical name to read its business unit. Two tables would drift exactly the way the four
    /// switches this class replaced did.
    /// </summary>
    /// <remarks>
    /// ⚠️ <c>account</c> is deliberately ABSENT and must stay absent (owner decision, 2026-09-04).
    /// <c>sprk_document</c> has NO account lookup in EITHER family, so a save filed to an account could only
    /// ever land unassociated — the user believes it filed and it did not. The type was removed from the
    /// Office endpoint's allow-list and from AssociationType rather than being accepted-and-dropped.
    /// Spaarke's organization analogue is <c>sprk_organization</c> (<c>sprk_relatedorganization</c> /
    /// <c>sprk_relatedvendororg</c> both exist on sprk_document); if "file to an organization" is wanted, add
    /// THAT — do not re-add <c>account</c>.
    /// </remarks>
    private static readonly IReadOnlyDictionary<string, string> LogicalNameByAlias =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["matter"] = "sprk_matter",
            ["sprk_matter"] = "sprk_matter",
            ["project"] = "sprk_project",
            ["sprk_project"] = "sprk_project",
            ["invoice"] = "sprk_invoice",
            ["sprk_invoice"] = "sprk_invoice",
            ["workassignment"] = "sprk_workassignment",
            ["sprk_workassignment"] = "sprk_workassignment",
            ["event"] = "sprk_event",
            ["sprk_event"] = "sprk_event",
            // Added 2026-09-04 (unified-access-control-r2). Both columns EXIST and always did; the
            // 2026-09-03 metadata check missed them because it enumerated only the bare `sprk_{type}`
            // family and never looked at `sprk_related*`. See UpdateDocumentRequest.TodoLookup /
            // ContactLookup for the queries that prove it.
            ["todo"] = "sprk_todo",
            ["sprk_todo"] = "sprk_todo",
            ["contact"] = "contact",
        };

    /// <summary>
    /// The logical name for an association type in either spelling (<c>matter</c> or <c>sprk_matter</c>), or
    /// <see langword="null"/> when it is not a type a document can be associated to.
    /// </summary>
    public static string? ToLogicalName(string? entityTypeOrAlias) =>
        !string.IsNullOrWhiteSpace(entityTypeOrAlias)
        && LogicalNameByAlias.TryGetValue(entityTypeOrAlias.Trim(), out var logicalName)
            ? logicalName
            : null;

    /// <summary>
    /// Every association spelling this table accepts — for the LOCKSTEP guard only
    /// (<c>AssociationTypeLockstepTests</c> in <c>Sprk.Bff.Api.Tests</c>, unified-access-control-r2 task 151
    /// review), which enumerates both this table and <c>EntityAccessFilter.EntitySetByType</c> to prove they
    /// accept the same spellings and name the same entity. Internal (<c>InternalsVisibleTo</c>); production code
    /// asks <see cref="ToLogicalName"/>.
    /// </summary>
    internal static IEnumerable<string> SupportedSpellings => LogicalNameByAlias.Keys;

    /// <summary>
    /// Apply <paramref name="recordId"/> to the lookup matching <paramref name="entityTypeOrAlias"/>.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the association was applied; <see langword="false"/> when the type
    /// is not one this codebase can associate a document to. A <see langword="false"/> return is the
    /// caller's decision to make — a background worker logs and continues, a request handler should
    /// reject — but it must never be ignored, or the document is created unassociated.
    /// </returns>
    public static bool TryApply(UpdateDocumentRequest request, string? entityTypeOrAlias, Guid? recordId)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!recordId.HasValue || recordId.Value == Guid.Empty)
            return false;

        switch (ToLogicalName(entityTypeOrAlias))
        {
            case "sprk_matter":
                request.MatterLookup = recordId;
                return true;
            case "sprk_project":
                request.ProjectLookup = recordId;
                return true;
            case "sprk_invoice":
                request.InvoiceLookup = recordId;
                return true;
            case "sprk_workassignment":
                request.WorkAssignmentLookup = recordId;
                return true;
            case "sprk_event":
                request.EventLookup = recordId;
                return true;
            case "sprk_todo":
                request.TodoLookup = recordId;
                return true;
            case "contact":
                request.ContactLookup = recordId;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// The association column a create writes for each logical name, the same column
    /// <see cref="TryApply(UpdateDocumentRequest, string?, Guid?)"/>'s property is written to
    /// (<c>DataverseServiceClientImpl.UpdateDocumentAsync</c>). Event, To Do and contact are in the <c>sprk_related*</c> family.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> AssociationColumnByLogicalName =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_matter"] = "sprk_matter",
            ["sprk_project"] = "sprk_project",
            ["sprk_invoice"] = "sprk_invoice",
            ["sprk_workassignment"] = "sprk_workassignment",
            ["sprk_event"] = "sprk_relatedevent",
            ["sprk_todo"] = "sprk_relatedtodo",
            ["contact"] = "sprk_relatedcontact",
        };

    /// <summary>
    /// Field-mapping-server-write-path-r1 task 030b (FR-18): put the association on the CREATE, so the document is filed
    /// from its first write. Same spellings and same columns as the update overload; the column is the
    /// <see cref="DocumentLinkFields.All"/> entry, so its target table is the verified one.
    /// </summary>
    /// <returns>As the update overload: <see langword="false"/> when the type has no <c>sprk_document</c> column or the id
    /// is empty, and nothing is set.</returns>
    public static bool TryApply(CreateDocumentRequest request, string? entityTypeOrAlias, Guid? recordId)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryResolveAssociationField(entityTypeOrAlias, recordId, out var field))
            return false;

        request.Association = new DocumentAssociationBind(field, recordId!.Value);
        return true;
    }

    /// <summary>
    /// Ontology task 177 A3 (D-218, uac-r2 Option A): the raw-row form of the create's association — the same choice of column
    /// and verified target as <see cref="TryApply(CreateDocumentRequest, string?, Guid?)"/>, staged onto a <c>sprk_document</c>
    /// <see cref="Microsoft.Xrm.Sdk.Entity"/> as <c>[column] = EntityReference(target table, id)</c>, exactly as
    /// <c>DataverseServiceClientImpl.StageDocumentAssociation</c> writes it. For a create that builds its row itself because
    /// its columns are not on <see cref="CreateDocumentRequest"/> (the archived outgoing <c>.eml</c>). It sets the link and
    /// touches nothing else; this map stays the only thing that chooses the field and its target.
    /// </summary>
    /// <returns>As the request overloads: <see langword="false"/> when the type has no <c>sprk_document</c> column or the id is
    /// empty, and nothing is set.</returns>
    /// <exception cref="ArgumentException"><paramref name="document"/> is not a <c>sprk_document</c> row.</exception>
    public static bool TryApply(Microsoft.Xrm.Sdk.Entity document, string? entityTypeOrAlias, Guid? recordId)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!string.Equals(document.LogicalName, "sprk_document", StringComparison.Ordinal))
            throw new ArgumentException("A document association is staged only onto a sprk_document row.", nameof(document));

        if (!TryResolveAssociationField(entityTypeOrAlias, recordId, out var field))
            return false;

        document[field.LogicalName] = new Microsoft.Xrm.Sdk.EntityReference(field.TargetEntityLogicalName, recordId!.Value);
        return true;
    }

    /// <summary>The one choice both create forms make: the <see cref="DocumentLinkFields.All"/> entry of the association column
    /// for <paramref name="entityTypeOrAlias"/>, or <see langword="false"/> when the type has none or the id is empty.</summary>
    private static bool TryResolveAssociationField(string? entityTypeOrAlias, Guid? recordId, out DocumentLinkField field)
    {
        field = null!;
        if (!recordId.HasValue || recordId.Value == Guid.Empty)
            return false;

        if (AssociationFieldFor(entityTypeOrAlias) is not { } resolved)
            return false;

        field = resolved;
        return true;
    }

    /// <summary>
    /// The association column a create writes for <paramref name="entityTypeOrAlias"/> (its <see cref="DocumentLinkFields.All"/>
    /// entry), or <see langword="null"/> when the type has none: THE choice <see cref="TryApply(Microsoft.Xrm.Sdk.Entity, string?, Guid?)"/>
    /// makes, asked without writing. <c>EmailDocumentFilingMap.GoverningOf</c> asks it so the email documents' direct
    /// slot follows D-218's archive link without a second table list (spaarkeai-word-add-in-r1 task 154).
    /// </summary>
    public static DocumentLinkField? AssociationFieldFor(string? entityTypeOrAlias) =>
        ToLogicalName(entityTypeOrAlias) is { } logicalName
        && AssociationColumnByLogicalName.TryGetValue(logicalName, out var column)
            ? DocumentLinkFields.All.Single(f => string.Equals(f.LogicalName, column, StringComparison.Ordinal))
            : null;

    /// <summary>
    /// Whether <paramref name="field"/> is one of the association columns a create may write, with its verified target: an
    /// <see cref="AssociationColumnByLogicalName"/> column, as its <see cref="DocumentLinkFields.All"/> entry names it. The
    /// create's stager (<c>DataverseServiceClientImpl.StageDocumentAssociation</c>) refuses any other.
    /// </summary>
    internal static bool IsAssociationField(DocumentLinkField field) =>
        field is not null
        && AssociationColumnByLogicalName.Values.Contains(field.LogicalName, StringComparer.Ordinal)
        && DocumentLinkFields.All.Contains(field);
}

/// <summary>
/// THE mapping from an email communication's filing to its email documents' record lookups (spaarkeai-word-add-in-r1 task 154,
/// invariant E-1: every email document of a communication that FOLLOWS it carries the communication's filing — uac-r2 gate F1:
/// a document follows when every record it is filed to, through any of its filing links (not only the <see cref="OwnedColumns"/>),
/// is one the communication was filed to before the move; one filed on its own elsewhere is never written by the mirror).
/// Option A (owner 2026-12-05; supersedes the 2026-12-04 related-only rule): the communication's GOVERNING record (<c>GoverningOf</c>: the record
/// D-218's archive link links — the first of its records, primary first and then in <c>RegardingFieldMap.All</c> order, that
/// <see cref="DocumentAssociationMap"/> maps) goes to the column that map gives it. That is the DIRECT lookup of its table
/// (<c>sprk_matter</c>, <c>sprk_project</c>, <c>sprk_invoice</c>, <c>sprk_workassignment</c>) for those four tables; for an
/// event or a contact it is a related column, and then nothing goes direct. Every other record goes to its table's
/// <c>sprk_related{type}</c> column. That is the shape every create path already writes, so the readers that follow only the
/// direct lookup (form subgrids, the external record lists, Matter search, the graph) keep showing the document. One mapping,
/// read by the email documents' create-time filing (<c>EmailDocumentFilingMirror.CreateFiling</c>, which keeps D-218's direct
/// link), the re-file mirror (<c>EmailDocumentFilingMirror</c>), the no-caller re-file's K1 check (<c>DocumentRefileCore</c>) and
/// task 158's alignment pass; never a copy, so none of them can disagree about which record is direct.
/// </summary>
/// <remarks>
/// <para><b>Owned columns.</b> The four <see cref="DirectFields"/> and the eight <see cref="RelatedFields"/>: each is set to the
/// record the communication's filing puts there, or cleared when it puts none (a stale direct or related value the mirror owns).
/// Every other document column is never touched: <c>sprk_relatedcommunication</c> and <c>sprk_parentdocument</c> (what makes the
/// row an email document), <c>sprk_email</c>, <c>sprk_relatedagreement</c>, <c>sprk_relatedtodo</c> and
/// <c>sprk_relatedvendororg</c> (no regarding column of a communication derives them).</para>
/// <para><b>Not derivable.</b> A communication filed to a budget, report card, analysis or account has no document column for that
/// record (<c>sprk_document</c> has none), so that record is not mirrored.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="DocumentAssociationMap"/> chooses ONE column per type
/// for a caller's association, the direct family first; <see cref="DocumentLinkFields"/> lists the columns with no choice.
/// (2) Extension — this is the communication-side view over the same verified <see cref="DocumentLinkFields.All"/> entries
/// (no column is named twice): it places a whole filing (a governing record and its other records), which a single association does not
/// have. (3) Cost of doing nothing — the mirror, the archive create and task 158 would each pick columns of their own, and an
/// email document could carry a filing that differs between them.</para>
/// </remarks>
public static class EmailDocumentFilingMap
{
    /// <summary>Target table → the <c>sprk_related{type}</c> column a record of that table is written to when it is not the
    /// governing record.</summary>
    private static readonly IReadOnlyDictionary<string, string> RelatedColumnByTable =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_matter"] = "sprk_relatedmatter",
            ["sprk_project"] = "sprk_relatedproject",
            ["sprk_invoice"] = "sprk_relatedinvoice",
            ["sprk_servicerequest"] = "sprk_relatedservicerequest",
            ["sprk_workassignment"] = "sprk_relatedworkassignment",
            ["sprk_event"] = "sprk_relatedevent",
            ["sprk_organization"] = "sprk_relatedorganization",
            ["contact"] = "sprk_relatedcontact",
        };

    /// <summary>Target table → the direct column the communication's GOVERNING record of that table is written to.</summary>
    private static readonly IReadOnlyDictionary<string, string> DirectColumnByTable =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_matter"] = "sprk_matter",
            ["sprk_project"] = "sprk_project",
            ["sprk_invoice"] = "sprk_invoice",
            ["sprk_workassignment"] = "sprk_workassignment",
        };

    /// <summary>The eight related columns the mapping sets or clears, as their <see cref="DocumentLinkFields.All"/> entries.</summary>
    public static readonly IReadOnlyList<DocumentLinkField> RelatedFields = RelatedColumnByTable.Values
        .Select(column => DocumentLinkFields.All.Single(f => string.Equals(f.LogicalName, column, StringComparison.Ordinal)))
        .ToArray();

    /// <summary>The four direct columns the mapping sets (the governing record only) or clears, as their
    /// <see cref="DocumentLinkFields.All"/> entries.</summary>
    public static readonly IReadOnlyList<DocumentLinkField> DirectFields = DirectColumnByTable.Values
        .Select(column => DocumentLinkFields.All.Single(f => string.Equals(f.LogicalName, column, StringComparison.Ordinal)))
        .ToArray();

    /// <summary>Every column the mapping writes (<see cref="RelatedFields"/> then <see cref="DirectFields"/>), logical names.</summary>
    public static readonly IReadOnlyList<string> OwnedColumns =
        RelatedFields.Concat(DirectFields).Select(f => f.LogicalName).ToArray();

    /// <summary>The related column a record of <paramref name="targetTable"/> is written to; <see langword="null"/> when the
    /// table has no document column (not derivable).</summary>
    public static DocumentLinkField? RelatedFieldFor(string? targetTable) =>
        !string.IsNullOrWhiteSpace(targetTable) && RelatedColumnByTable.TryGetValue(targetTable.Trim(), out var column)
            ? RelatedFields.Single(f => string.Equals(f.LogicalName, column, StringComparison.Ordinal))
            : null;

    /// <summary>The direct column of <paramref name="targetTable"/>, which only the GOVERNING record takes; <see langword="null"/>
    /// when the table has none (a record of it never goes direct).</summary>
    public static DocumentLinkField? DirectFieldFor(string? targetTable) =>
        !string.IsNullOrWhiteSpace(targetTable) && DirectColumnByTable.TryGetValue(targetTable.Trim(), out var column)
            ? DirectFields.Single(f => string.Equals(f.LogicalName, column, StringComparison.Ordinal))
            : null;

    /// <summary>Whether <paramref name="field"/> is one of the eight <see cref="RelatedFields"/>, with its verified target (the
    /// create's stager of <see cref="CreateDocumentRequest.RelatedFiling"/> refuses any other).</summary>
    internal static bool IsRelatedField(DocumentLinkField field) =>
        field is not null && RelatedFields.Contains(field);

    /// <summary>
    /// Spaarkeai-word-add-in-r1 task 155a: puts an email's filing, as <see cref="TargetsFor(IReadOnlyList{Microsoft.Xrm.Sdk.EntityReference}, string?)"/>
    /// (or the create helper's plan columns) place it, onto <paramref name="request"/> so the create writes it in ONE write: a
    /// DIRECT column's record becomes <see cref="CreateDocumentRequest.Association"/> (replacing any the caller set), every
    /// <c>sprk_related{type}</c> column's record goes to <see cref="CreateDocumentRequest.RelatedFiling"/>. Entries that are
    /// <see langword="null"/> are skipped (the mapping clears those columns on an update; a create writes only what the filing names).
    /// The caller passes the plan's record lookups only (the plan also carries the Access Permission, which is staged by
    /// <see cref="CreateDocumentRequest.AccessPermission"/>).
    /// </summary>
    /// <returns><see langword="false"/> and nothing set when a record is named for a column the mapping does not own, with the
    /// wrong target table or an empty id, or the targets name two direct columns; <see langword="true"/> otherwise (also when
    /// there is nothing to set).</returns>
    public static bool TryApply(
        CreateDocumentRequest request, IReadOnlyDictionary<string, Microsoft.Xrm.Sdk.EntityReference?> targets)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(targets);

        DocumentAssociationBind? direct = null;
        var related = new List<DocumentAssociationBind>();
        foreach (var (column, target) in targets)
        {
            if (target is null)
                continue;

            if (!OwnedColumns.Contains(column, StringComparer.OrdinalIgnoreCase))
                return false;

            var field = DocumentLinkFields.All.Single(f => string.Equals(f.LogicalName, column, StringComparison.OrdinalIgnoreCase));
            if (target.Id == Guid.Empty
                || !string.Equals(target.LogicalName, field.TargetEntityLogicalName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var bind = new DocumentAssociationBind(field, target.Id);
            if (IsDirectColumn(column))
            {
                if (direct is not null)
                    return false;
                direct = bind;
            }
            else
            {
                related.Add(bind);
            }
        }

        if (direct is not null)
            request.Association = direct;
        if (related.Count > 0)
            request.RelatedFiling = related;
        return true;
    }

    /// <summary>Whether <paramref name="column"/> is one of the four direct columns (set only to the governing record).</summary>
    public static bool IsDirectColumn(string? column) =>
        column is not null && DirectColumnByTable.Values.Contains(column.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The communication column that names its primary record: the regarding pair's id, stored as text.</summary>
    public const string RegardingRecordIdColumn = "sprk_regardingrecordid";

    /// <summary>
    /// THE one reading of a communication's filing, shared by every consumer (the archive create, the re-file mirror and the
    /// no-caller re-file core's own read): the record each of its OWN typed regarding lookups names, in the order of
    /// <paramref name="regardingFields"/> (<c>RegardingFieldMap.All</c>), each as a reference to the table that map names. A lookup
    /// that is empty is left out. Never the thread's filing (R6).
    /// </summary>
    /// <param name="communication">The <c>sprk_communication</c> row as read, with its regarding lookups.</param>
    /// <param name="regardingFields">Table → regarding lookup, in priority order: <c>RegardingFieldMap.All</c>.</param>
    public static IReadOnlyList<Microsoft.Xrm.Sdk.EntityReference> FilingOf(
        Microsoft.Xrm.Sdk.Entity communication, IReadOnlyList<(string EntityLogicalName, string RegardingField)> regardingFields)
    {
        ArgumentNullException.ThrowIfNull(communication);
        ArgumentNullException.ThrowIfNull(regardingFields);
        return regardingFields
            .Select(m => (m.EntityLogicalName, Id: communication.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(m.RegardingField)?.Id ?? Guid.Empty))
            .Where(r => r.Id != Guid.Empty)
            .Select(r => new Microsoft.Xrm.Sdk.EntityReference(r.EntityLogicalName, r.Id))
            .ToArray();
    }

    /// <summary>
    /// <paramref name="communication"/>'s governing record as its row stores it: <see cref="GoverningOf(IReadOnlyList{Microsoft.Xrm.Sdk.EntityReference}, string?)"/>
    /// over <see cref="FilingOf"/> and its <see cref="RegardingRecordIdColumn"/>. Read from the row as the server read it, never
    /// from a request (uac-r2 condition 1).
    /// </summary>
    public static Microsoft.Xrm.Sdk.EntityReference? GoverningOf(
        Microsoft.Xrm.Sdk.Entity communication, IReadOnlyList<(string EntityLogicalName, string RegardingField)> regardingFields) =>
        GoverningOf(FilingOf(communication, regardingFields), communication.GetAttributeValue<string>(RegardingRecordIdColumn));

    /// <summary>
    /// <paramref name="communication"/>'s targets as its row stores them: <see cref="TargetsFor(IReadOnlyList{Microsoft.Xrm.Sdk.EntityReference}, string?)"/>
    /// over <see cref="FilingOf"/> and its <see cref="RegardingRecordIdColumn"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, Microsoft.Xrm.Sdk.EntityReference?> TargetsFor(
        Microsoft.Xrm.Sdk.Entity communication, IReadOnlyList<(string EntityLogicalName, string RegardingField)> regardingFields) =>
        TargetsFor(FilingOf(communication, regardingFields), communication.GetAttributeValue<string>(RegardingRecordIdColumn));

    /// <summary>
    /// THE choice of the communication's GOVERNING record, made as D-218's archive link (ontology task 177 A3,
    /// <c>CommunicationService.StageArchiveRecordLink</c>, now <c>EmailDocumentFilingMirror.CreateFiling</c>) made it: walk the records primary first (the one of
    /// <paramref name="filing"/> whose id is <paramref name="pairId"/>, its <c>sprk_regardingrecordid</c>), then in
    /// <c>RegardingFieldMap.All</c> order, and stop at the first one <see cref="DocumentAssociationMap"/> maps
    /// (<see cref="DocumentAssociationMap.AssociationFieldFor"/>). A primary that map does not cover (a service request, a budget,
    /// an organization) falls through to the next mapped record. The governing record goes to the column that map gives it
    /// (<see cref="TargetsFor(IReadOnlyList{Microsoft.Xrm.Sdk.EntityReference}, string?)"/>): its table's DIRECT column for a
    /// matter, project, invoice or work assignment; for an event or a contact a related column, and then NOTHING goes direct.
    /// <see langword="null"/> when no record is mapped. The archive create, the re-file mirror and the no-caller re-file's K1
    /// check all ask this one function, so they cannot disagree.
    /// </summary>
    /// <param name="filing">The communication's records IN <c>RegardingFieldMap.All</c> ORDER (<see cref="FilingOf"/>), each an
    /// <see cref="Microsoft.Xrm.Sdk.EntityReference"/> whose <see cref="Microsoft.Xrm.Sdk.EntityReference.LogicalName"/> is the
    /// record's table.</param>
    /// <param name="pairId">The communication's <c>sprk_regardingrecordid</c> as stored (text); a value naming no record of the
    /// filing names no primary.</param>
    public static Microsoft.Xrm.Sdk.EntityReference? GoverningOf(
        IReadOnlyList<Microsoft.Xrm.Sdk.EntityReference> filing, string? pairId)
    {
        ArgumentNullException.ThrowIfNull(filing);
        var records = filing.Where(r => r is not null && r.Id != Guid.Empty).ToArray();
        var primaryFirst = Guid.TryParse(pairId?.Trim(), out var pair) && pair != Guid.Empty
            ? records.Where(r => r.Id == pair).Concat(records)
            : records;

        return primaryFirst.FirstOrDefault(r => DocumentAssociationMap.AssociationFieldFor(r.LogicalName) is not null);
    }

    /// <summary>The direct column <paramref name="governing"/> goes to: the column <see cref="DocumentAssociationMap"/> gives its
    /// table when that column is a direct one (a matter, project, invoice or work assignment); <see langword="null"/> otherwise
    /// (no governing record, or an event or a contact, whose mapped column is related: nothing goes direct).</summary>
    public static DocumentLinkField? DirectFieldOfGoverning(Microsoft.Xrm.Sdk.EntityReference? governing) =>
        governing is not null
        && DocumentAssociationMap.AssociationFieldFor(governing.LogicalName) is { } mapped
        && IsDirectColumn(mapped.LogicalName)
            ? DirectFieldFor(governing.LogicalName)
            : null;

    /// <summary>
    /// What every email document of a communication filed to <paramref name="filing"/> holds in each owned column: its governing
    /// record (<see cref="GoverningOf(IReadOnlyList{Microsoft.Xrm.Sdk.EntityReference}, string?)"/>) in the direct column of its
    /// table when <see cref="DocumentAssociationMap"/> maps it to one (<see cref="DirectFieldOfGoverning"/>), every other record —
    /// and a governing event or contact — in its table's related column, and <see langword="null"/> in every owned column the
    /// filing puts nothing in (cleared). Records of a table with no document column are left out. The filing names at most one
    /// record per table (one regarding column each); should it name two, the first wins.
    /// </summary>
    /// <param name="filing">The communication's records IN <c>RegardingFieldMap.All</c> ORDER (<see cref="FilingOf"/>).</param>
    /// <param name="pairId">The communication's <c>sprk_regardingrecordid</c> as stored (text).</param>
    public static IReadOnlyDictionary<string, Microsoft.Xrm.Sdk.EntityReference?> TargetsFor(
        IReadOnlyList<Microsoft.Xrm.Sdk.EntityReference> filing, string? pairId)
    {
        ArgumentNullException.ThrowIfNull(filing);
        var governing = GoverningOf(filing, pairId);
        var direct = DirectFieldOfGoverning(governing);
        var targets = new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in OwnedColumns)
            targets[column] = null;

        foreach (var record in filing)
        {
            if (record is null || record.Id == Guid.Empty)
                continue;

            var isGoverning = governing is not null && governing.Id == record.Id
                && string.Equals(governing.LogicalName, record.LogicalName, StringComparison.OrdinalIgnoreCase);
            if (((isGoverning ? direct : null) ?? RelatedFieldFor(record.LogicalName)) is not { } field)
                continue;

            if (targets[field.LogicalName] is null)
                targets[field.LogicalName] = new Microsoft.Xrm.Sdk.EntityReference(field.TargetEntityLogicalName, record.Id);
        }

        return targets;
    }
}

/// <summary>
/// One <c>sprk_document</c> record-link lookup. See <see cref="DocumentLinkFields.All"/>.
/// </summary>
/// <param name="LogicalName">
/// Always lowercase. Safe for SDK-based access — <c>ColumnSet</c>, <c>QueryExpression</c>, and the
/// <c>Microsoft.Xrm.Sdk.Entity</c> indexer are all logical-name-keyed, which is the ONLY access pattern
/// either current consumer uses (both go through the SDK-based <see cref="IGenericEntityService"/>).
/// </param>
/// <param name="SchemaName">
/// Case-SENSITIVE. Required ONLY for a Web API <c>@odata.bind</c> navigation property — NOT used by
/// either current consumer, carried here so a FUTURE Web-API-based consumer has a pinned, verified value
/// instead of deriving one by convention. See <see cref="DocumentLinkFields"/> remarks for why that
/// convention is unsafe.
/// </param>
/// <param name="TargetEntityLogicalName">The entity this lookup points at.</param>
public sealed record DocumentLinkField(string LogicalName, string SchemaName, string TargetEntityLogicalName);

/// <summary>
/// The ONE enumeration of every <c>sprk_document</c> record-link lookup — the READ-side counterpart to
/// <see cref="DocumentAssociationMap"/> immediately above, hoisted here so the two cannot drift apart
/// (unified-access-control-r2, 2026-09-05).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> Two independent copies of this exact list lived in <c>Sprk.Bff.Api</c> —
/// <c>AttachmentDocumentAssociationRung.DocumentLinkFields</c> (surfaces a document's OWN record links as
/// association-candidate suggestions for an incoming communication) and
/// <c>ComposeService.DocumentAssociationLookupAttributes</c> (a PDF-sourced Compose create-on-save copies
/// these onto the new Word document so the two file alongside each other) — and the latter's own comment
/// conceded it was "the SAME closed set". Root <c>CLAUDE.md</c> §11 forbids a third copy; this is the one
/// home both now consume.
/// </para>
/// <para>
/// <b>Both prior copies were INCOMPLETE</b> — neither listed <c>sprk_relatedinvoice</c> or
/// <c>sprk_relatedworkassignment</c>, nor the further six columns enumerated below
/// (<c>sprk_relatedagreement</c>, <c>sprk_relatedcommunication</c>, <c>sprk_relatedcontact</c>,
/// <c>sprk_relatedorganization</c>, <c>sprk_relatedservicerequest</c>, <c>sprk_relatedtodo</c>,
/// <c>sprk_relatedvendororg</c>). A document linked ONLY through an omitted column was invisible to every
/// consumer of the old lists.
/// </para>
/// <para>
/// <b>Every entry below is verified against LIVE Dataverse metadata</b> (<c>spaarkedev1</c>, 2026-09-05:
/// <c>GET .../api/data/v9.2/EntityDefinitions(LogicalName='sprk_document')/Attributes</c>, filtered to
/// <c>AttributeType eq 'Lookup'</c>) — not carried forward from any prior written list. Three separate
/// prior records in this repo were wrong about exactly these columns; see
/// <c>projects/unified-access-control-r2/notes/document-link-vocabulary-hoist.md</c> for the query and the
/// raw response.
/// </para>
/// <para>
/// 🔴 <b>THE <c>sprk_related*</c> SCHEMA NAMES ARE NOT UNIFORMLY CASED</b>, and neither are the 4
/// "primary" (non-<c>related</c>) columns'. <see cref="DocumentLinkField.SchemaName"/> is case-SENSITIVE
/// (required for a Web API <c>@odata.bind</c> navigation property) and is UNRELATED to
/// <see cref="DocumentLinkField.LogicalName"/> (always lowercase). <b>Never derive a schema name by
/// convention</b> — <c>$"sprk_Related{type}"</c> silently produces the WRONG value for 3 of the 12
/// <c>related</c> columns:
/// </para>
/// <list type="bullet">
///   <item><description>PascalCase (9): <c>sprk_RelatedAgreement</c>, <c>sprk_RelatedCommunication</c>,
///     <c>sprk_RelatedContact</c>, <c>sprk_RelatedInvoice</c>, <c>sprk_RelatedOrganization</c>,
///     <c>sprk_RelatedServiceRequest</c>, <c>sprk_RelatedToDo</c>, <c>sprk_RelatedWorkAssignment</c>,
///     <c>sprk_RelatedEvent</c>.</description></item>
///   <item><description>lowercase — the trap, since a convention-based builder gets these WRONG:
///     <c>sprk_relatedmatter</c>, <c>sprk_relatedproject</c>, <c>sprk_relatedvendororg</c>.</description></item>
///   <item><description>The 4 primary columns are PascalCase despite their plain lowercase logical
///     names: <c>sprk_Matter</c>, <c>sprk_Project</c>, <c>sprk_Invoice</c>,
///     <c>sprk_WorkAssignment</c>.</description></item>
/// </list>
/// <para>
/// <b>"Related" targets the SAME entity as its primary counterpart</b> — "a related matter is still a
/// matter" (061 UAT round-2, the type-agnostic design principle this list follows).
/// <c>sprk_relatedcontact</c> targets the OOB <c>contact</c> table; <c>sprk_relatedorganization</c> AND
/// <c>sprk_relatedvendororg</c> BOTH target <c>sprk_organization</c> — there is no separate "vendor org"
/// entity in Spaarke's model.
/// </para>
/// <para>
/// <b>Scope note.</b> Not every target entity here has a <c>sprk_communication</c> regarding field in the
/// BFF-layer <c>RegardingFieldMap</c> (<c>Sprk.Bff.Api.Services.Communication.Engine</c>) —
/// <c>sprk_agreement</c>, <c>sprk_communication</c>, and <c>sprk_todo</c> are absent from that map today.
/// This is harmless for <c>AttachmentDocumentAssociationRung</c> (it already soft-skips a link whose
/// target has no regarding field) but means those three targets are not yet surfaced as association
/// candidates by that rung even though they now appear here. <c>ComposeCreateOnSavePromoter</c>'s
/// link-inheritance copy does not go through <c>RegardingFieldMap</c> at all, so it is unaffected.
/// Widening <c>RegardingFieldMap</c> is a separate decision, out of scope for this hoist.
/// </para>
/// </remarks>
public static class DocumentLinkFields
{
    public static readonly IReadOnlyList<DocumentLinkField> All =
    [
        new("sprk_matter", "sprk_Matter", "sprk_matter"),
        new("sprk_relatedmatter", "sprk_relatedmatter", "sprk_matter"),
        new("sprk_project", "sprk_Project", "sprk_project"),
        new("sprk_relatedproject", "sprk_relatedproject", "sprk_project"),
        new("sprk_invoice", "sprk_Invoice", "sprk_invoice"),
        new("sprk_relatedinvoice", "sprk_RelatedInvoice", "sprk_invoice"),
        new("sprk_workassignment", "sprk_WorkAssignment", "sprk_workassignment"),
        new("sprk_relatedworkassignment", "sprk_RelatedWorkAssignment", "sprk_workassignment"),
        new("sprk_relatedagreement", "sprk_RelatedAgreement", "sprk_agreement"),
        new("sprk_relatedcommunication", "sprk_RelatedCommunication", "sprk_communication"),
        new("sprk_relatedcontact", "sprk_RelatedContact", "contact"),
        new("sprk_relatedevent", "sprk_RelatedEvent", "sprk_event"),
        new("sprk_relatedorganization", "sprk_RelatedOrganization", "sprk_organization"),
        new("sprk_relatedservicerequest", "sprk_RelatedServiceRequest", "sprk_servicerequest"),
        new("sprk_relatedtodo", "sprk_RelatedToDo", "sprk_todo"),
        new("sprk_relatedvendororg", "sprk_relatedvendororg", "sprk_organization"),
        // 🔴 ADDED 2026-09-29 (spaarkeai-compose-r8). The 2026-09-05 hoist enumerated SIXTEEN columns;
        // the table carries SEVENTEEN. `sprk_email` (→ the OOB `email` activity) was missed, so a
        // document linked ONLY to its source email was invisible to every consumer of this list — the
        // exact failure mode the hoist's own remarks describe, one column short of being fixed.
        // Re-verified today against live metadata (EntityDefinitions(sprk_document)/Attributes filtered
        // to AttributeType eq 'Lookup' — 33 lookups total, 17 of them record links); the other sixteen
        // casings above were all confirmed correct in the same sweep, including the three lowercase traps.
        // SchemaName is `sprk_Email` — FETCHED, never derived, per this type's own warning.
        new("sprk_email", "sprk_Email", "email"),
        // spaarke-ip-module-r1 task 030, uac-r2 condition C1 (2026-12-09): the two IP links (owner decision 2026-12-08, DEF-2:
        // documents follow their own sprk_related{target} vocabulary). Created on dev by scripts/Set-IpRegardingSchema.ps1, whose
        // -Verify checks them (task 015); relationships sprk_document_RelatedIPFamily_sprk_ipfamily and
        // sprk_document_RelatedIPRight_sprk_ipright (docs/data-model/sprk_ipright.md). The BFF writes neither column, but a
        // family or right form's Related > Documents grid ("Add Existing") sets them, so every reader must see them: a
        // document filed under a family, directly or through a right, is never external (the family is a non-grant root) and
        // its container is the family's business unit's, like a matter's (task 032c, option 1a). Appended LAST so no existing order (the
        // document's primary order, the derivation's primary container) changes. SchemaName as the script created it.
        new("sprk_relatedipfamily", "sprk_RelatedIPFamily", "sprk_ipfamily"),
        new("sprk_relatedipright", "sprk_RelatedIPRight", "sprk_ipright"),
    ];

    /// <summary>Logical names only, in the same order as <see cref="All"/> — the shape a <c>ColumnSet</c>
    /// or an <see cref="IGenericEntityService.RetrieveAsync"/> <c>columns</c> argument needs.</summary>
    public static readonly IReadOnlyList<string> LogicalNames = All.Select(f => f.LogicalName).ToArray();
}

/// <summary>
/// Request model for updating an existing document
/// </summary>
public class UpdateDocumentRequest
{
    // ═══════════════════════════════════════════════════════════════════════════
    // Basic Document Properties
    // ═══════════════════════════════════════════════════════════════════════════
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? FileName { get; set; }
    public long? FileSize { get; set; }
    public string? MimeType { get; set; }
    public string? GraphItemId { get; set; }
    public string? GraphDriveId { get; set; }

    /// <summary>SharePoint file URL (enables "Open in SharePoint" links). Maps to sprk_filepath.</summary>
    public string? FilePath { get; set; }

    /// <summary>File extension without dot, lowercase (e.g. "pdf", "docx", "xlsx"). Maps to sprk_filetype.</summary>
    public string? FileType { get; set; }

    public bool? HasFile { get; set; }
    public DocumentStatus? Status { get; set; }

    /// <summary>
    /// SPE <c>quickXorHash</c> content-identity fingerprint (FR-C3 Tier-1 exact-dedup key). Maps to the
    /// indexed <c>sprk_canonicalhash</c> column (task 023). Written on document create so a later byte-identical
    /// upload (any path) can be detected as a duplicate. Null when the hash was unavailable at persist time.
    /// </summary>
    public string? CanonicalHash { get; set; }

    // ═══════════════════════════════════════════════════════════════════════════
    // AI Analysis Fields
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>AI-generated summary of the document.</summary>
    public string? Summary { get; set; }

    /// <summary>AI-generated TL;DR bullet points (newline-separated).</summary>
    public string? TlDr { get; set; }

    /// <summary>AI-extracted keywords for search (comma-separated).</summary>
    public string? Keywords { get; set; }

    /// <summary>AI analysis status OptionSet values (Dataverse 100000000+ range):
    /// None=100000000, Pending=100000001, Completed=100000002, OptedOut=100000003,
    /// Failed=100000004, NotSupported=100000005, Skipped=100000006.</summary>
    public int? SummaryStatus { get; set; }

    // ═══════════════════════════════════════════════════════════════════════════
    // Extracted Entities Fields
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>AI-extracted organization names (newline-separated).</summary>
    public string? ExtractOrganization { get; set; }

    /// <summary>AI-extracted person names (newline-separated).</summary>
    public string? ExtractPeople { get; set; }

    /// <summary>AI-extracted monetary amounts (newline-separated).</summary>
    public string? ExtractFees { get; set; }

    /// <summary>AI-extracted dates (newline-separated).</summary>
    public string? ExtractDates { get; set; }

    /// <summary>AI-extracted reference numbers (newline-separated).</summary>
    public string? ExtractReference { get; set; }

    /// <summary>AI-classified document type (raw text value).</summary>
    public string? ExtractDocumentType { get; set; }

    /// <summary>Document type choice field value (mapped from AI classification).</summary>
    public int? DocumentType { get; set; }

    // ═══════════════════════════════════════════════════════════════════════════
    // Email Metadata Fields (for .eml and .msg files)
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>Email subject line. Maps to sprk_EmailSubject.</summary>
    public string? EmailSubject { get; set; }

    /// <summary>Email sender address(es). Maps to sprk_EmailFrom.</summary>
    public string? EmailFrom { get; set; }

    /// <summary>Email recipient address(es). Maps to sprk_EmailTo.</summary>
    public string? EmailTo { get; set; }

    /// <summary>Email sent date/time. Maps to sprk_EmailDate.</summary>
    public DateTime? EmailDate { get; set; }

    /// <summary>Email body content (truncated to 10K chars). Maps to sprk_EmailBody.</summary>
    public string? EmailBody { get; set; }

    /// <summary>Email CC recipients. Maps to sprk_EmailCc (if field exists).</summary>
    public string? EmailCc { get; set; }

    /// <summary>Email Message-ID header (RFC 5322). Maps to sprk_EmailMessageId.</summary>
    public string? EmailMessageId { get; set; }

    /// <summary>Email direction choice value: Received=100000000, Sent=100000001. Maps to sprk_EmailDirection.</summary>
    public int? EmailDirection { get; set; }

    /// <summary>Email tracking token. Maps to sprk_EmailTrackingToken.</summary>
    public string? EmailTrackingToken { get; set; }

    /// <summary>Email conversation index. Maps to sprk_EmailConversationIndex.</summary>
    public string? EmailConversationIndex { get; set; }

    /// <summary>Email activity lookup. Maps to sprk_Email@odata.bind.</summary>
    public Guid? EmailLookup { get; set; }

    /// <summary>Is this document an email archive (.eml). Maps to sprk_IsEmailArchive.</summary>
    public bool? IsEmailArchive { get; set; }

    /// <summary>Relationship type choice value: Email Attachment=100000000. Maps to sprk_RelationshipType.</summary>
    public int? RelationshipType { get; set; }

    /// <summary>JSON array of attachment metadata. Maps to sprk_Attachments.</summary>
    public string? Attachments { get; set; }

    /// <summary>
    /// DEPRECATED: This field does not exist in Dataverse schema.
    /// Use ParentDocumentLookup instead (sets sprk_ParentDocument lookup via @odata.bind).
    /// </summary>
    [Obsolete("Use ParentDocumentLookup instead - sprk_parentdocumentid does not exist in Dataverse")]
    public string? ParentDocumentId { get; set; }

    /// <summary>Parent document lookup. Maps to sprk_ParentDocument@odata.bind.</summary>
    public Guid? ParentDocumentLookup { get; set; }

    /// <summary>Parent file name (for attachments). Maps to sprk_ParentFileName.</summary>
    public string? ParentFileName { get; set; }

    /// <summary>Parent Graph item ID (for attachments). Maps to sprk_ParentGraphItemId.</summary>
    public string? ParentGraphItemId { get; set; }

    /// <summary>Parent email's internetMessageId (for attachments from emails). Maps to sprk_emailparentid.</summary>
    public string? EmailParentId { get; set; }

    // ═══════════════════════════════════════════════════════════════════════════
    // Record Association Lookups (Phase 2 - Record Matching)
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>Matter lookup (sprk_matter). Maps to sprk_Matter@odata.bind.</summary>
    public Guid? MatterLookup { get; set; }

    /// <summary>Project lookup (sprk_project). Maps to sprk_Project@odata.bind.</summary>
    public Guid? ProjectLookup { get; set; }

    /// <summary>Invoice lookup (sprk_invoice). Maps to sprk_Invoice@odata.bind.</summary>
    public Guid? InvoiceLookup { get; set; }

    /// <summary>
    /// Work assignment lookup (<c>sprk_workassignment</c>). Added 2026-09-03 (unified-access-control-r2
    /// item 7 / Q4 widening) — the column already existed on <c>sprk_document</c>; only this request
    /// model and the association mappers were missing it, so a save filed to a work assignment was
    /// created UNASSOCIATED.
    /// </summary>
    public Guid? WorkAssignmentLookup { get; set; }

    /// <summary>
    /// Event lookup. Added 2026-09-03, same reason as <see cref="WorkAssignmentLookup"/> — but the
    /// column is <c>sprk_relatedevent</c>, NOT <c>sprk_event</c>, which does not exist on
    /// <c>sprk_document</c> at all (corrected 2026-09-04; the original write failed every event-filed
    /// save outright rather than dropping silently).
    /// </summary>
    public Guid? EventLookup { get; set; }

    /// <summary>
    /// To-do lookup (<c>sprk_relatedtodo</c>). Added 2026-09-04 (unified-access-control-r2).
    /// <para>
    /// ⚠️ This column ALWAYS existed. It was previously recorded across three places — the Q4 note,
    /// <c>EntityAccessFilter</c>, and the inbound email-r2 coordination doc — as proof that a document
    /// is <b>unmappable</b> to a to-do and that a SCHEMA change was required first. That was wrong in
    /// exactly one way: the check looked for a bare <c>sprk_todo</c> column and never looked at the
    /// <c>sprk_related*</c> family. <c>SELECT sprk_relatedtodo FROM sprk_document</c> succeeds.
    /// </para>
    /// </summary>
    public Guid? TodoLookup { get; set; }

    /// <summary>
    /// Contact lookup (<c>sprk_relatedcontact</c>). Added 2026-09-04 per the owner decision that closed
    /// the "account/contact saves are filed nowhere" gap: <c>contact</c> becomes real (the column
    /// exists), and <c>account</c> is REJECTED up front rather than accepted and silently dropped —
    /// <c>sprk_document</c> has no account lookup in either family.
    /// </summary>
    public Guid? ContactLookup { get; set; }

    // ═══════════════════════════════════════════════════════════════════════════
    // Document Source Tracking
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Document source type choice value. Maps to sprk_SourceType.
    /// Values: UserUpload=659490000, EmailReceived=659490001, EmailSent=659490002,
    /// EmailArchive=659490003, EmailAttachment=659490004, Import=659490005, SystemGenerated=659490006.
    /// </summary>
    public int? SourceType { get; set; }

    // ═══════════════════════════════════════════════════════════════════════════
    // Search Index Tracking Fields
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// LEGACY (preserved for dual-write transition per R3 FR-3H3.2 / spec assumption line 366):
    /// Whether the document has been indexed for semantic search. Maps to sprk_searchindexed.
    /// Set to true at completion alongside <see cref="SearchIndexCompletedOn"/>.
    /// Slated for removal after consumer migration confirmed in prod (post-R3).
    /// </summary>
    public bool? SearchIndexed { get; set; }

    /// <summary>
    /// Name of the search index where document is stored. Maps to sprk_searchindexname.
    /// </summary>
    public string? SearchIndexName { get; set; }

    /// <summary>
    /// LEGACY (preserved for dual-write transition per R3 FR-3H3.2 / spec assumption line 366):
    /// Timestamp when document was last indexed. Maps to sprk_searchindexedon.
    /// Mirrors <see cref="SearchIndexCompletedOn"/> while dual-write is in force.
    /// </summary>
    public DateTime? SearchIndexedOn { get; set; }

    /// <summary>
    /// Timestamp when the document was ENQUEUED for indexing (Service Bus publish or direct invocation).
    /// Maps to sprk_searchindexqueuedon. Set to UtcNow at enqueue. R3 FR-3H3.2 / AC-H3.2.
    /// Distinct from <see cref="SearchIndexCompletedOn"/> — fixes the long-standing "indexed = true means enqueued, not completed" misleading-status pitfall.
    /// </summary>
    public DateTime? SearchIndexQueuedOn { get; set; }

    /// <summary>
    /// Timestamp when the document was CONFIRMED indexed by AI Search.
    /// Maps to sprk_searchindexcompletedon. Set to UtcNow at successful index callback. R3 FR-3H3.2 / AC-H3.2.
    /// During dual-write transition, set alongside the legacy <see cref="SearchIndexed"/> = true.
    /// </summary>
    public DateTime? SearchIndexCompletedOn { get; set; }

    /// <summary>
    /// The PERSON whose change this update records, written as <see cref="DocumentModifierPersonColumn.LogicalName"/>
    /// (<c>sprk_modifiedbyperson</c>): the BFF writes documents app-only, so <c>modifiedby</c> is usually its application user.
    /// Set only by a caller that writes a change a person made (the document PUT route, an Office version save, check-in);
    /// <c>null</c> — the default, and what every system write (indexing stamps, AI profile writes, finalization) leaves —
    /// writes nothing, so the column keeps the last PERSON's stamp. 🔒 Never bound from a request body
    /// (<see cref="JsonIgnoreAttribute"/>): <c>PUT /api/v1/documents/{id}</c> binds this class directly, and a client must not
    /// name who modified a document.
    /// </summary>
    [JsonIgnore]
    public Guid? ModifiedByPersonId { get; set; }
}

/// <summary>
/// Document entity model
/// </summary>
public class DocumentEntity
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public string? ContainerId { get; set; }
    public bool HasFile { get; set; }
    public string? FileName { get; set; }
    public long? FileSize { get; set; }
    public string? MimeType { get; set; }
    public string? GraphItemId { get; set; }
    public string? GraphDriveId { get; set; }
    public DocumentStatus Status { get; set; }
    public DateTime CreatedOn { get; set; }
    public DateTime ModifiedOn { get; set; }

    /// <summary>
    /// The display name of the person who created the document, from <c>sprk_createdbyperson</c> (GitHub #3677). Not
    /// <c>createdby</c>: the BFF creates documents app-only, so that column holds its application user. Null when the column is
    /// empty or was not read.
    /// </summary>
    public string? CreatedBy { get; set; }

    /// <summary>
    /// The display name of the person who last changed the document (GitHub #3677): the <c>modifiedby</c> user when that user is a
    /// person (a form edit or a client write is then the latest change), otherwise the person in
    /// <see cref="DocumentModifierPersonColumn.LogicalName"/> (<c>sprk_modifiedbyperson</c>, stamped by the BFF on changes a person
    /// made). Never the application user; null when neither names a person or the columns were not read. Known limit: a person's
    /// form edit followed by a system write shows the earlier BFF-stamped person (or none) — no plugin runs on form edits (ADR-002).
    /// </summary>
    public string? ModifiedBy { get; set; }

    // Document Profile fields (populated by AI)
    /// <summary>TL;DR summary (1-2 sentences). Maps to sprk_filetldr.</summary>
    public string? Tldr { get; set; }

    /// <summary>Full summary (2-4 paragraphs). Maps to sprk_filesummary.</summary>
    public string? Summary { get; set; }

    /// <summary>
    /// Comma-separated keywords. Maps to <c>sprk_filekeywords</c> (corrected
    /// spaarkeai-word-add-in-r1 task 021 — this comment previously said "sprk_keywords", which is
    /// not a column on <c>sprk_document</c>; the real column is the one
    /// <c>DataverseServiceClientImpl</c>'s writer and <c>DocumentProfileFieldMapper</c> both already use).
    /// </summary>
    public string? Keywords { get; set; }

    /// <summary>
    /// Document type classification (e.g., Contract, NDA, Invoice). Maps to <c>sprk_documenttype</c>,
    /// a Choice (Picklist) column — verified live 2026-09-12. This is the Choice's DISPLAY LABEL
    /// (from Dataverse's <c>FormattedValues</c>), not free text and not the raw option integer;
    /// <see cref="DataverseServiceClientImpl.MapToDocumentEntity"/> is the one place that reads it —
    /// see its remarks for the OptionSetValue-cast regression this comment exists to prevent
    /// recurring.
    /// </summary>
    public string? DocumentType { get; set; }

    /// <summary>
    /// AI profiling status for this document (task 021 / FR-07). Maps to the <c>sprk_filesummarystatus</c>
    /// Choice column — exactly SEVEN values, verified live: None=100000000, Pending=100000001,
    /// Completed=100000002, OptedOut=100000003, Failed=100000004, NotSupported=100000005,
    /// Skipped=100000006. <c>null</c> means the column has never been set on this row (Dataverse
    /// applies no implicit default), which callers should treat identically to None — profiling has
    /// not been attempted.
    /// </summary>
    public int? SummaryStatus { get; set; }

    /// <summary>Extracted entities in JSON format (parties, dates, amounts). Maps to sprk_entities.</summary>
    public string? Entities { get; set; }

    // Email metadata fields (for .eml documents)
    /// <summary>Email subject. Maps to sprk_emailsubject.</summary>
    public string? EmailSubject { get; set; }

    /// <summary>Email sender. Maps to sprk_emailfrom.</summary>
    public string? EmailFrom { get; set; }

    /// <summary>Email recipients. Maps to sprk_emailto.</summary>
    public string? EmailTo { get; set; }

    /// <summary>Email CC recipients. Maps to sprk_emailcc.</summary>
    public string? EmailCc { get; set; }

    /// <summary>Email sent date. Maps to sprk_emaildate.</summary>
    public DateTime? EmailDate { get; set; }

    /// <summary>Email body text (truncated). Maps to sprk_emailbody.</summary>
    public string? EmailBody { get; set; }

    /// <summary>Is this document an email archive (.eml). Maps to sprk_isemailarchive.</summary>
    public bool? IsEmailArchive { get; set; }

    /// <summary>Parent document ID for attachments. Maps to _sprk_parentdocument_value.</summary>
    public string? ParentDocumentId { get; set; }

    /// <summary>Email conversation index for thread correlation. Maps to sprk_emailconversationindex.</summary>
    public string? EmailConversationIndex { get; set; }

    // Record association lookups (for relationship queries)
    /// <summary>Matter ID lookup. Maps to _sprk_matter_value.</summary>
    public string? MatterId { get; set; }

    /// <summary>Matter display name. Maps to _sprk_matter_value@OData.Community.Display.V1.FormattedValue.</summary>
    public string? MatterName { get; set; }

    /// <summary>Project ID lookup. Maps to _sprk_project_value.</summary>
    public string? ProjectId { get; set; }

    /// <summary>Project display name. Maps to _sprk_project_value@OData.Community.Display.V1.FormattedValue.</summary>
    public string? ProjectName { get; set; }

    /// <summary>Invoice ID lookup. Maps to _sprk_invoice_value.</summary>
    public string? InvoiceId { get; set; }

    /// <summary>Invoice display name. Maps to _sprk_invoice_value@OData.Community.Display.V1.FormattedValue.</summary>
    public string? InvoiceName { get; set; }

    // ═══════════════════════════════════════════════════════════════════════════
    // Search Index Tracking (multi-container-multi-index-r1)
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// LEGACY (preserved for dual-write transition per R3 FR-3H3.2 / spec assumption line 366):
    /// Whether the document has been indexed for semantic search. Maps to sprk_searchindexed.
    /// Set to true by `RagEndpoints.IndexFile` after successful AI Search write.
    /// During R3 transition, this is set alongside <see cref="SearchIndexCompletedOn"/>.
    /// Slated for removal after consumer migration confirmed in prod (post-R3).
    /// </summary>
    public bool? SearchIndexed { get; set; }

    /// <summary>
    /// Name of the AI Search index where the document is stored. Maps to sprk_searchindexname.
    /// Required for multi-index aware consumers (e.g., `VisualizationService` / Find Similar)
    /// to bind the right SearchClient. Cascaded from the BU on wizard create.
    /// </summary>
    public string? SearchIndexName { get; set; }

    /// <summary>
    /// LEGACY (preserved for dual-write transition per R3 FR-3H3.2 / spec assumption line 366):
    /// Timestamp when document was last indexed. Maps to sprk_searchindexedon.
    /// Mirrors <see cref="SearchIndexCompletedOn"/> while dual-write is in force.
    /// </summary>
    public DateTime? SearchIndexedOn { get; set; }

    /// <summary>
    /// Timestamp when the document was ENQUEUED for indexing (Service Bus publish or direct invocation).
    /// Maps to sprk_searchindexqueuedon. R3 FR-3H3.2 / AC-H3.2.
    /// Distinct from <see cref="SearchIndexCompletedOn"/> — fixes the "indexed = true means enqueued, not completed" pitfall.
    /// </summary>
    public DateTime? SearchIndexQueuedOn { get; set; }

    /// <summary>
    /// Timestamp when the document was CONFIRMED indexed by AI Search.
    /// Maps to sprk_searchindexcompletedon. R3 FR-3H3.2 / AC-H3.2.
    /// During dual-write transition, set alongside the legacy <see cref="SearchIndexed"/> = true.
    /// </summary>
    public DateTime? SearchIndexCompletedOn { get; set; }

    /// <summary>
    /// The landing batch lookup (sprk_importbatch): the onboarding batch that last wrote the row; null for a native row
    /// (data onboarding task 016, FR-19; read by <c>GetDocumentAsync</c> for <c>MigrationGuard</c>).
    /// </summary>
    public Guid? ImportBatchId { get; set; }

    /// <summary>
    /// sprk_contentnotmigrated: true when the record was migrated without its file, so no job profiles, indexes or opens it
    /// (data onboarding task 012/016, design §9.3).
    /// </summary>
    public bool ContentNotMigrated { get; set; }
}

/// <summary>
/// Document status enumeration (matches Dataverse statuscode values)
/// </summary>
public enum DocumentStatus
{
    Draft = 1,
    Error = 2,
    Active = 421500001,
    Processing = 421500002
}

/// <summary>
/// Access level enumeration for documents
/// </summary>
public enum DocumentAccessLevel
{
    None = 0,
    Read = 1,
    Write = 2,
    FullControl = 3
}

/// <summary>
/// Metadata for a lookup navigation property on a child entity.
/// Used for discovering case-sensitive navigation properties for @odata.bind operations.
/// </summary>
public record LookupNavigationMetadata
{
    /// <summary>
    /// Logical name of the lookup attribute (e.g., "sprk_matter")
    /// </summary>
    public required string LogicalName { get; init; }

    /// <summary>
    /// Schema name of the lookup attribute (may differ in case, e.g., "sprk_Matter")
    /// </summary>
    public required string SchemaName { get; init; }

    /// <summary>
    /// Navigation property name for @odata.bind (CASE-SENSITIVE!)
    /// Example: "sprk_Matter" (capital M)
    /// This is ReferencingEntityNavigationPropertyName from metadata
    /// </summary>
    public required string NavigationPropertyName { get; init; }

    /// <summary>
    /// Target entity logical name (e.g., "sprk_matter")
    /// </summary>
    public required string TargetEntityLogicalName { get; init; }
}

/// <summary>
/// One column of a table as its metadata declares it (<see cref="IGenericEntityService.GetColumnMetadataAsync"/>). A
/// <c>null</c> flag is one the metadata did not state; a reader treats it as unknown and fails closed.
/// </summary>
/// <param name="LogicalName">The column's logical name.</param>
/// <param name="AttributeType">The SDK <c>AttributeTypeCode</c> name (<c>String</c>, <c>Money</c>, <c>Lookup</c>, ...), the same
/// names as the Web API's <c>AttributeType</c>; <c>null</c> when the metadata gives none.</param>
/// <param name="IsValidForUpdate">Whether an update may set the column.</param>
/// <param name="IsSecured">Whether the column is field-secured (column security).</param>
/// <param name="MaxLength">A text or memo column's maximum length in characters; <c>null</c> for any other column.</param>
/// <param name="MinValue">A number or Money column's smallest value; <c>null</c> for any other column, or when not stated.</param>
/// <param name="MaxValue">A number or Money column's largest value; <c>null</c> for any other column, or when not stated.</param>
/// <param name="Targets">A lookup column's target tables (logical names); <c>null</c> for any other column, or when not stated.</param>
/// <param name="OptionValues">A choice column's option values (choice, multi-select choice, state, status); <c>null</c> for any
/// other column, or when not stated.</param>
/// <param name="ColumnNumber">The column's number in the table (<c>AttributeMetadata.ColumnNumber</c>), the number an update
/// audit's <c>attributemask</c> lists for a changed column; <c>null</c> when not stated (field-mapping-server-write-path-r1
/// task 052d: the repair pass's core-pair report decides from it whether an update changed a pair column).</param>
/// <param name="IsAuditEnabled">Whether the column's changes are audited (<c>AttributeMetadata.IsAuditEnabled</c>); <c>null</c> when
/// not stated, which a reader treats as "not audited" (fail closed): the core-pair report reads no change history of a column
/// that is not audited and would otherwise report "no change".</param>
/// <param name="IsValidForCreate">Whether a create may set the column; <c>null</c> when not stated, which counts as not.</param>
/// <param name="DateTimeBehavior">How a date column stores a date (<c>DateOnly</c>, <c>UserLocal</c>, <c>TimeZoneIndependent</c>);
/// <c>null</c> for any other column, or when not stated.</param>
/// <param name="SourceType">Where the value comes from: 0 it is written, <see cref="Calculated"/>, <see cref="Rollup"/>, 3 a formula;
/// <c>null</c> when not stated.</param>
public sealed record ColumnMetadata(
    string LogicalName, string? AttributeType, bool? IsValidForUpdate, bool? IsSecured, int? MaxLength,
    decimal? MinValue = null, decimal? MaxValue = null, IReadOnlyList<string>? Targets = null,
    IReadOnlyList<int>? OptionValues = null, int? ColumnNumber = null, bool? IsAuditEnabled = null,
    bool? IsValidForCreate = null, string? DateTimeBehavior = null, int? SourceType = null)
{
    /// <summary>The <see cref="SourceType"/> of a calculated column.</summary>
    public const int Calculated = 1;

    /// <summary>The <see cref="SourceType"/> of a rollup column.</summary>
    public const int Rollup = 2;
}

/// <summary>
/// A table's audit facts as its metadata declares them (<see cref="IGenericEntityService.GetTableAuditMetadataAsync"/>). A
/// <c>null</c> is a fact the metadata did not state; a reader treats it as unknown and fails closed.
/// </summary>
/// <param name="ObjectTypeCode">The table's numeric object type code, the value an <c>audit</c> row's <c>objecttypecode</c> is
/// filtered by (a custom table's code differs per environment, so it is read, never written into code).</param>
/// <param name="IsAuditEnabled">Whether auditing is on for the table itself.</param>
public sealed record TableAuditMetadata(int? ObjectTypeCode, bool? IsAuditEnabled);

/// <summary>One privilege of a table, as the table's metadata names it (<see cref="IGenericEntityService.GetTablePrivilegesAsync"/>).</summary>
/// <param name="Id">The privilege's id.</param>
/// <param name="Name">The privilege's name, in the case the platform asks for it.</param>
/// <param name="Right">What it allows: <c>Create</c>, <c>Read</c>, <c>Write</c>, <c>Delete</c>, <c>Assign</c>, <c>Share</c>,
/// <c>Append</c> or <c>AppendTo</c>.</param>
public sealed record TablePrivilege(Guid Id, string Name, string Right);

/// <summary>A privilege that a role or a user holds.</summary>
/// <param name="Id">The privilege's id.</param>
/// <param name="Depth">How far it reaches.</param>
/// <param name="IsFiltered">True when it reaches the records of a filter only, so its depth does not say what it reaches.</param>
/// <param name="Unit">For a user, the business unit from which the depth counts; empty when Dataverse names none.</param>
public sealed record HeldPrivilege(Guid Id, Microsoft.Crm.Sdk.Messages.PrivilegeDepth Depth, bool IsFiltered, Guid Unit)
{
    /// <summary>Whether it reaches every row of its table: the whole organisation, without a filter. A depth the platform does not name does not.</summary>
    public bool ReachesEveryRow => !IsFiltered && Depth == Microsoft.Crm.Sdk.Messages.PrivilegeDepth.Global;
}

/// <summary>
/// A one-to-many relationship of a table along which an Assign (an <c>ownerid</c> write) cascades to the child rows
/// (<see cref="IGenericEntityService.GetAssignCascadesAsync"/>).
/// </summary>
/// <param name="SchemaName">The relationship's schema name.</param>
/// <param name="ReferencingEntity">The child table (logical name).</param>
/// <param name="Assign">The relationship's Assign cascade as its metadata states it (<c>Cascade</c>, <c>Active</c>,
/// <c>UserOwned</c>, ...); <c>null</c> when the metadata does not state it.</param>
/// <param name="ReferencingAttribute">The child table's lookup column that holds the parent (logical name), from the same
/// metadata read; <c>null</c> when the metadata does not state it. Field-mapping-server-write-path-r1 task 052f: Repair reads a
/// row's children along this column, and a relationship without it is read as unknown, never as "no children".</param>
public sealed record AssignCascadeRelationship(
    string SchemaName, string ReferencingEntity, string? Assign, string? ReferencingAttribute = null);

/// <summary>
/// Analysis entity model (sprk_analysis)
/// </summary>
public class AnalysisEntity
{
    public Guid Id { get; set; }
    public string? Name { get; set; }
    public Guid DocumentId { get; set; }
    public string? WorkingDocument { get; set; }
    // task 064 (ADR-040 Path A, spec §13.5 / FR-22): ChatHistory (sprk_chathistory) property
    // removed — the last reader (AnalysisDocumentLoader.GetOrReloadFromDataverseAsync) no longer
    // consumes it; Dataverse is anchor + outputs, Cosmos is the transcript store-of-record.
    public int StatusCode { get; set; }
    public DateTime CreatedOn { get; set; }
    public DateTime ModifiedOn { get; set; }
}

/// <summary>
/// Target of an ADR-024 <c>regarding</c> association for a newly-created <c>sprk_analysis</c>
/// (spaarkeai-assistant-enhancements-r2 FR-D9 — "Set related record"). Carries the polymorphic
/// parent's logical name + id + (optional) picker-provided display name. When supplied to
/// <see cref="IAnalysisDataverseService.CreateAnalysisAsync"/>, the entity-specific regarding
/// lookup PLUS the ADR-024 denormalized resolver fields are written on the created analysis so it
/// surfaces on the parent's Analyses tab (subgrid relationship <c>sprk_analysis_RegardingMatter_*</c>).
///
/// Supported entity types: <c>sprk_matter</c>, <c>sprk_project</c> — the parents whose forms carry an
/// Analyses tab. A DOCUMENT association is NOT expressed here: an analysis anchors a document via its
/// own required <c>sprk_documentid</c> lookup (the <c>documentId</c> parameter), which is the
/// "regarding = document" path in FR-D9.
/// </summary>
public sealed record AnalysisRegardingTarget(string EntityLogicalName, Guid RecordId, string? RecordName);

/// <summary>
/// The full set of a <c>sprk_analysis</c> create (<see cref="IAnalysisDataverseService.CreateAnalysisAsync(AnalysisCreateRequest, System.Threading.CancellationToken)"/>):
/// the positional overload's fields, plus the members a server-side writer with a deterministic id needs (spaarke-intake-pipeline-r1
/// task 015). The positional overload is this request with only its own fields set, so its callers' behaviour is unchanged.
/// </summary>
public sealed record AnalysisCreateRequest
{
    /// <summary>
    /// The primary key to create the row with; null lets Dataverse mint it (every positional caller). A writer that must create
    /// each record once across redeliveries passes a deterministic id and looks the row up before it creates.
    /// </summary>
    public Guid? Id { get; init; }

    /// <summary>The source document (<c>sprk_documentid</c>), as the positional overload's <c>documentId</c>.</summary>
    public Guid? DocumentId { get; init; }

    public string? Name { get; init; }

    public Guid? PlaybookId { get; init; }

    /// <summary>A matter / project regarding target, as the positional overload's <c>regarding</c>.</summary>
    public AnalysisRegardingTarget? Regarding { get; init; }

    /// <summary>
    /// The service request the analysis is regarding (task 015): the ADR-024 regarding field set written on
    /// <c>sprk_regardingservicerequest</c> (the entity-specific lookup plus the denormalized record id, name, number and record
    /// type), as <see cref="Regarding"/> writes it for a matter or project. Not set together with <see cref="Regarding"/>.
    /// </summary>
    public Guid? RegardingServiceRequestId { get; init; }

    /// <summary>The owning team, resolved by the BFF's <c>IRecordOwnershipResolver</c>. Required (task 146).</summary>
    public Guid? OwningTeamId { get; init; }

    public Guid? CreatedByPersonId { get; init; }

    /// <summary>The standard the analysis was produced against (<c>sprk_sourcestandard</c>, task 015); null writes nothing.</summary>
    public string? SourceStandard { get; init; }
}

/// <summary>
/// Analysis Action entity model (sprk_analysisaction)
/// </summary>
public class AnalysisActionEntity
{
    public Guid Id { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? SystemPrompt { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>
/// Analysis Output entity model (sprk_analysisoutput).
/// Stores individual output values from analysis execution.
/// </summary>
public class AnalysisOutputEntity
{
    /// <summary>Analysis Output ID (sprk_analysisoutputid)</summary>
    public Guid Id { get; set; }

    /// <summary>Output name for display</summary>
    public string? Name { get; set; }

    /// <summary>The actual output value/content</summary>
    public string? Value { get; set; }

    /// <summary>Parent analysis ID (lookup to sprk_analysis)</summary>
    public Guid AnalysisId { get; set; }

    /// <summary>Output type ID (lookup to sprk_aioutputtype)</summary>
    public Guid? OutputTypeId { get; set; }

    /// <summary>Sequence order for display</summary>
    public int? SortOrder { get; set; }

    /// <summary>Created date/time</summary>
    public DateTime CreatedOn { get; set; }

    /// <summary>
    /// The team that owns a NEW output (unified-access-control-r2 task 146) — the same team as its analysis, resolved by
    /// the BFF's <c>IRecordOwnershipResolver</c>. Required by <c>CreateAnalysisOutputAsync</c>; never bound from a body.
    /// </summary>
    [JsonIgnore]
    public Guid? OwningTeamId { get; set; }

    /// <summary>
    /// The PERSON who asked for the output (task 146 c1-r1, owner round 13 item 9), written as
    /// <see cref="RecordCreatorPersonColumn.LogicalName"/>; <c>null</c> for a writer that acts for nobody. Never bound from
    /// a body.
    /// </summary>
    [JsonIgnore]
    public Guid? CreatedByPersonId { get; set; }

    /// <summary>
    /// The primary key a NEW output is created with (spaarke-intake-pipeline-r1 task 015: a deterministic id, so a redelivered
    /// writer creates it once); null lets Dataverse mint it, as before. Separate from <see cref="Id"/>, which is the read model's
    /// key and never decides a create. Never bound from a body.
    /// </summary>
    [JsonIgnore]
    public Guid? FixedId { get; set; }
}

// ═══════════════════════════════════════════════════════════════════════════════════════
// Event Management Entities (Events and Workflow Automation R1)
// ═══════════════════════════════════════════════════════════════════════════════════════

/// <summary>
/// Event entity model (sprk_event)
/// </summary>
public class EventEntity
{
    /// <summary>Event ID (sprk_eventid)</summary>
    public Guid Id { get; set; }

    /// <summary>Event name (sprk_eventname) - Primary field</summary>
    public required string Name { get; set; }

    /// <summary>Description (sprk_description)</summary>
    public string? Description { get; set; }

    /// <summary>Event Type lookup ID (_sprk_eventtype_ref_value)</summary>
    public Guid? EventTypeId { get; set; }

    /// <summary>Event Type name (from expanded lookup)</summary>
    public string? EventTypeName { get; set; }

    /// <summary>State code: Active (0), Inactive (1)</summary>
    public int StateCode { get; set; }

    /// <summary>Status reason (statuscode) — live values in <see cref="EventStatusCode"/>.</summary>
    public int StatusCode { get; set; }

    // Task 098: the six sprk_event date columns are calendar dates (Behavior DateOnly) — read with DataverseDateOnly,
    // never converted to a local time. docs/data-model/sprk_event-date-columns.md.

    /// <summary>Base date (sprk_basedate) — a calendar date.</summary>
    public DateOnly? BaseDate { get; set; }

    /// <summary>Due date (sprk_duedate) — a calendar date.</summary>
    public DateOnly? DueDate { get; set; }

    /// <summary>Final due date (sprk_finalduedate) — a calendar date.</summary>
    public DateOnly? FinalDueDate { get; set; }

    /// <summary>Completed date (sprk_completeddate) — the completing user's local calendar date.</summary>
    public DateOnly? CompletedDate { get; set; }

    /// <summary>Approved date (sprk_approveddate) — a calendar date.</summary>
    public DateOnly? ApprovedDate { get; set; }

    /// <summary>Meeting date (sprk_meetingdate) — a calendar date.</summary>
    public DateOnly? MeetingDate { get; set; }

    /// <summary>Priority (sprk_priority) — live <see cref="EventPriority"/> value: Low 100000000 … Urgent 100000003.</summary>
    public int? Priority { get; set; }

    /// <summary>Source: User (0), System (1), Workflow (2), External (3), Migration (4, data onboarding task 012)</summary>
    public int? Source { get; set; }

    /// <summary>The landing batch lookup (sprk_importbatch): the onboarding batch that last wrote the row; null for a native row.</summary>
    public Guid? ImportBatchId { get; set; }

    /// <summary>Remind at (sprk_remindat)</summary>
    public DateTime? RemindAt { get; set; }

    /// <summary>Not populated: sprk_event has no sprk_relatedevent column (verified live 2026-10-05, task 097).</summary>
    public Guid? RelatedEventId { get; set; }

    /// <summary>Related Event Type: Reminder (0), Notification (1), Extension (2)</summary>
    public int? RelatedEventType { get; set; }

    /// <summary>Related Event Offset Type: HoursBefore (0), HoursAfter (1), DaysBefore (2), DaysAfter (3), Fixed (4)</summary>
    public int? RelatedEventOffsetType { get; set; }

    // Regarding lookup fields (entity-specific lookups)
    /// <summary>Regarding Account lookup (_sprk_regardingaccount_value)</summary>
    public Guid? RegardingAccountId { get; set; }
    /// <summary>Regarding Analysis lookup (_sprk_regardinganalysis_value)</summary>
    public Guid? RegardingAnalysisId { get; set; }
    /// <summary>Regarding Contact lookup (_sprk_regardingcontact_value)</summary>
    public Guid? RegardingContactId { get; set; }
    /// <summary>Regarding Invoice lookup (_sprk_regardinginvoice_value)</summary>
    public Guid? RegardingInvoiceId { get; set; }
    /// <summary>Regarding Matter lookup (_sprk_regardingmatter_value)</summary>
    public Guid? RegardingMatterId { get; set; }
    /// <summary>Regarding Project lookup (_sprk_regardingproject_value)</summary>
    public Guid? RegardingProjectId { get; set; }
    /// <summary>Regarding Budget lookup (_sprk_regardingbudget_value)</summary>
    public Guid? RegardingBudgetId { get; set; }
    /// <summary>Regarding Work Assignment lookup (_sprk_regardingworkassignment_value)</summary>
    public Guid? RegardingWorkAssignmentId { get; set; }

    // Denormalized regarding fields (for unified views)
    /// <summary>Regarding record ID as string (sprk_regardingrecordid)</summary>
    public string? RegardingRecordId { get; set; }
    /// <summary>Regarding record display name (sprk_regardingrecordname)</summary>
    public string? RegardingRecordName { get; set; }
    /// <summary>Regarding record type: Project (0), Matter (1), Invoice (2), Analysis (3), Account (4), Contact (5), WorkAssignment (6), Budget (7) — derived from which entity-specific regarding lookup is populated (sprk_regardingrecordtype itself is a lookup to sprk_recordtype_ref).</summary>
    public int? RegardingRecordType { get; set; }

    /// <summary>Created date/time</summary>
    public DateTime CreatedOn { get; set; }

    /// <summary>Modified date/time</summary>
    public DateTime ModifiedOn { get; set; }
}

/// <summary>
/// Event Log action constants
/// </summary>
public static class EventLogAction
{
    public const int Created = 0;
    public const int Updated = 1;
    public const int Completed = 2;
    public const int Cancelled = 3;
    public const int Deleted = 4;

    public static string GetDisplayName(int action) => action switch
    {
        Created => "Created",
        Updated => "Updated",
        Completed => "Completed",
        Cancelled => "Cancelled",
        Deleted => "Deleted",
        _ => "Unknown"
    };
}

/// <summary>
/// <c>sprk_event.statuscode</c> (Status Reason) values and the <c>statecode</c> each one belongs to — the single
/// source of truth for every BFF read and write of an event's status.
/// </summary>
/// <remarks>
/// <para>Verified against the LIVE option set (spaarkedev1, 2026-10-05, <c>StatusAttributeMetadata</c> with
/// <c>State</c> per option) and pinned by <c>EventStatusWritePathTests</c> against
/// <c>docs/data-model/sprk_event-related-tables.md</c>.</para>
/// <para>Two traps this class exists to close (task 097): (1) the BFF used to carry a fictional 1..7 set
/// (Open = 3, Completed = 5, Cancelled = 6, Deleted = 7) that Dataverse rejects with <c>0x80048408</c>, so complete,
/// cancel, soft-delete and create could never succeed; (2) <b>Completed and Closed are ACTIVE (statecode 0)</b> —
/// pairing them with statecode 1 is rejected too ("not a valid status code for state code Inactive").</para>
/// </remarks>
public static class EventStatusCode
{
    /// <summary>Draft — statecode 0 (Active). The platform default for a new row.</summary>
    public const int Draft = 1;

    /// <summary>No Further Action — statecode 1 (Inactive). Used by the archive commands.</summary>
    public const int NoFurtherAction = 2;

    /// <summary>Open — statecode 0 (Active). What the Daily Briefing reads as open work.</summary>
    public const int Open = 659490001;

    /// <summary>Completed — statecode 0 (<b>Active</b>, not Inactive).</summary>
    public const int Completed = 659490002;

    /// <summary>Closed — statecode 0 (<b>Active</b>, not Inactive).</summary>
    public const int Closed = 659490003;

    /// <summary>Cancelled — statecode 1 (Inactive).</summary>
    public const int Cancelled = 659490004;

    /// <summary>Transferred — statecode 1 (Inactive).</summary>
    public const int Transferred = 659490005;

    /// <summary>On Hold — statecode 0 (Active).</summary>
    public const int OnHold = 659490006;

    /// <summary>Reassigned — statecode 0 (Active).</summary>
    public const int Reassigned = 659490007;

    /// <summary>statecode Active.</summary>
    public const int StateActive = 0;

    /// <summary>statecode Inactive.</summary>
    public const int StateInactive = 1;

    /// <summary>Every live value with its label and statecode, in option-set order.</summary>
    public static IReadOnlyList<(int Value, string Label, int State)> All { get; } = new[]
    {
        (Draft, "Draft", StateActive),
        (Open, "Open", StateActive),
        (Completed, "Completed", StateActive),
        (Closed, "Closed", StateActive),
        (OnHold, "On Hold", StateActive),
        (Reassigned, "Reassigned", StateActive),
        (NoFurtherAction, "No Further Action", StateInactive),
        (Cancelled, "Cancelled", StateInactive),
        (Transferred, "Transferred", StateInactive),
    };

    /// <summary>True when <paramref name="statusCode"/> exists in the live option set.</summary>
    public static bool IsDefined(int statusCode) => All.Any(s => s.Value == statusCode);

    /// <summary>
    /// The statecode Dataverse requires alongside <paramref name="statusCode"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not in the live option set.</exception>
    public static int GetStateCode(int statusCode)
    {
        foreach (var s in All)
        {
            if (s.Value == statusCode)
                return s.State;
        }

        throw new ArgumentOutOfRangeException(nameof(statusCode), statusCode,
            "Not a sprk_event statuscode in the live option set.");
    }

    /// <summary>
    /// THE definition of "open work" for events — ONE predicate for the complete gate AND the To Do generation rules
    /// (task 097 review L2; OWNER DECISION A, 2026-10-06: Draft, Open, On Hold, Reassigned — Reassigned is completable).
    /// <list type="bullet">
    ///   <item>Open, On Hold, Reassigned: Active statuses whose label says the work is not finished.</item>
    ///   <item>Draft: included because it is where the client CreateEventWizard and every Dataverse-form create LAND
    ///   (the platform default; live 2026-10-05: most events are Draft), and the LegalWorkspace / SmartTodo Overdue
    ///   filters already treat Draft as live work. Excluding it would make most user-created events un-completable.</item>
    ///   <item>Not open: Completed and Closed (Active, but finished), Cancelled, Transferred, No Further Action.</item>
    /// </list>
    /// Used by the complete gate (EventEndpoints.CanCompleteEvent) and the To Do generation rules (<see cref="NotOpenWork"/>).
    /// </summary>
    public static bool IsOpenWork(int statusCode) =>
        statusCode is Draft or Open or OnHold or Reassigned;

    /// <summary>Every live status that is NOT open work (<see cref="IsOpenWork"/>), for server-side exclusion.</summary>
    public static IReadOnlyCollection<int> NotOpenWork { get; } =
        All.Select(s => s.Value).Where(v => !IsOpenWork(v)).ToArray();

    /// <summary>The live label for <paramref name="statusCode"/>, or "Unknown".</summary>
    public static string GetDisplayName(int statusCode)
    {
        foreach (var s in All)
        {
            if (s.Value == statusCode)
                return s.Label;
        }

        return "Unknown";
    }
}

/// <summary>
/// The <c>sprk_eventtype_ref</c> rows the BFF writes or compares by id: reference data shared across environments.
/// </summary>
/// <remarks>
/// <para>ONE definition for Signals' <c>assign-task</c> (ontology task 159, D-178) and the external event create and lists
/// (spaarke-SPA-external-access-platform-r4 task 008; uac-r2 review 2026-11-13, condition B), so the two cannot name
/// different rows. Verified on spaarkedev1 2026-10-22.</para>
/// <para>The AI task node, the Daily Briefing collector and the workspace portfolio service read it from here too (#2809);
/// none keeps its own copy of the id.</para>
/// </remarks>
public static class EventTypeRef
{
    /// <summary>The entity SET name of <c>sprk_eventtype_ref</c> (live metadata "Collection Name").</summary>
    public const string EntitySet = "sprk_eventtype_refs";

    /// <summary>The Task row of <c>sprk_eventtype_ref</c>.</summary>
    public const string TaskId = "124f5fc9-98ff-f011-8406-7c1e525abd8b";

    /// <summary>The Task row id as a <see cref="Guid"/>.</summary>
    public static readonly Guid Task = new(TaskId);
}

/// <summary>
/// The "my events" narrowing of the caller-scoped event list (task 097 round 8; owner decision B, 2026-10-06): an event is
/// the caller's when it is OWNED by them, OR ASSIGNED to their linked contact (<c>sprk_assignedto</c>, task 152 S1), OR
/// CREATED by them (<c>sprk_createdbyperson</c>, a SYSTEMUSER lookup — <see cref="RecordCreatorPersonColumn"/>, task 146
/// c1-r1). The three are OR-ed; the query still runs AS the caller, so this narrows — it never widens — what Dataverse
/// lets them read. An event the BFF creates is owned by a business-unit TEAM (I-6), so ownership alone would hide it
/// from the person who created it.
/// </summary>
public sealed record EventOwnershipScope(Guid? OwnerUserId, Guid? AssignedToContactId, Guid? CreatedByPersonId)
{
    /// <summary>The <c>$filter</c> clause, or null when no part is set (no narrowing).</summary>
    public string? ToFilter(IFormatProvider inv)
    {
        var parts = new List<string>();
        if (OwnerUserId is { } owner && owner != Guid.Empty)
            parts.Add(string.Format(inv, "_ownerid_value eq {0:D}", owner));
        if (AssignedToContactId is { } contact && contact != Guid.Empty)
            parts.Add(string.Format(inv, "_sprk_assignedto_value eq {0:D}", contact));
        if (CreatedByPersonId is { } person && person != Guid.Empty)
            parts.Add(string.Format(inv, "_{0}_value eq {1:D}", RecordCreatorPersonColumn.LogicalName, person));
        return parts.Count switch
        {
            0 => null,
            1 => parts[0],
            _ => "(" + string.Join(" or ", parts) + ")",
        };
    }
}
/// <summary>
/// <c>sprk_event.sprk_priority</c> values — the single source of truth for every BFF read and write of an event's
/// priority. Verified against the LIVE option set (spaarkedev1, 2026-10-05) and pinned by
/// <c>EventReadPathTests</c> against <c>docs/data-model/sprk_event-related-tables.md</c>.
/// </summary>
/// <remarks>
/// Task 097: the BFF used to accept and write 0..3, which Dataverse rejects ("The value 2 of 'sprk_priority' ... is
/// outside the valid range"). NOTE: <c>sprk_todo.sprk_priority</c> is a DIFFERENT option set (Urgent = 100000000 …
/// Low = 100000003) — never reuse these constants for a To Do.
/// </remarks>
public static class EventPriority
{
    public const int Low = 100000000;
    public const int Normal = 100000001;
    public const int High = 100000002;
    public const int Urgent = 100000003;

    /// <summary>Every live value with its label, in option-set order.</summary>
    public static IReadOnlyList<(int Value, string Label)> All { get; } = new[]
    {
        (Low, "Low"),
        (Normal, "Normal"),
        (High, "High"),
        (Urgent, "Urgent"),
    };

    /// <summary>True when <paramref name="priority"/> exists in the live option set.</summary>
    public static bool IsDefined(int priority) => All.Any(p => p.Value == priority);

    /// <summary>The live label for <paramref name="priority"/>, or "Unknown".</summary>
    public static string GetDisplayName(int priority)
    {
        foreach (var p in All)
        {
            if (p.Value == priority)
                return p.Label;
        }

        return "Unknown";
    }
}

// ═══════════════════════════════════════════════════════════════════════════════════════
// Field Mapping Framework Entities (Events and Workflow Automation R1)
// ═══════════════════════════════════════════════════════════════════════════════════════

/// <summary>
/// Field Mapping Profile entity model (sprk_fieldmappingprofile)
/// </summary>
public class FieldMappingProfileEntity
{
    /// <summary>Profile ID (sprk_fieldmappingprofileid)</summary>
    public Guid Id { get; set; }

    /// <summary>Name (sprk_name) - Primary field</summary>
    public required string Name { get; set; }

    /// <summary>Source entity logical name (sprk_sourceentity)</summary>
    public required string SourceEntity { get; set; }

    /// <summary>Target entity logical name (sprk_targetentity)</summary>
    public required string TargetEntity { get; set; }

    /// <summary>Mapping direction: ParentToChild (0), ChildToParent (1), Bidirectional (2)</summary>
    public int MappingDirection { get; set; }

    /// <summary>Sync mode: OneTime (0), ManualRefresh (1)</summary>
    public int SyncMode { get; set; }

    /// <summary>Is active</summary>
    public bool IsActive { get; set; }

    /// <summary>Description (sprk_description)</summary>
    public string? Description { get; set; }

    /// <summary>
    /// Purpose key (sprk_purposekey; spaarke-ip-module-r1 task 034). Blank: the general profile for the pair. A value: a profile
    /// used only when the creating flow names that purpose. Read only by
    /// <see cref="IFieldMappingDataverseService.GetFieldMappingProfilesForPurposeWithRulesAsync"/>; null on every other read.
    /// </summary>
    public string? PurposeKey { get; set; }

    /// <summary>Child mapping rules (populated via expand or separate query)</summary>
    public List<FieldMappingRuleEntity>? Rules { get; set; }
}

/// <summary>
/// Field Mapping Rule entity model (sprk_fieldmappingrule)
/// </summary>
public class FieldMappingRuleEntity
{
    /// <summary>Rule ID (sprk_fieldmappingruleid)</summary>
    public Guid Id { get; set; }

    /// <summary>Name (sprk_name) - Primary field</summary>
    public required string Name { get; set; }

    /// <summary>Mapping Profile lookup ID (_sprk_fieldmappingprofile_value)</summary>
    public Guid ProfileId { get; set; }

    /// <summary>Source field schema name (sprk_sourcefield)</summary>
    public required string SourceField { get; set; }

    /// <summary>Source field type: Text (0), Lookup (1), OptionSet (2), Number (3), DateTime (4), Boolean (5), Memo (6)</summary>
    public int SourceFieldType { get; set; }

    /// <summary>Target field schema name (sprk_targetfield)</summary>
    public required string TargetField { get; set; }

    /// <summary>Target field type</summary>
    public int TargetFieldType { get; set; }

    /// <summary>Mapping type: Copy (0), Default (1), Concat (2), Template (3) — sprk_mapping_type</summary>
    public int MappingType { get; set; }

    /// <summary>Compatibility mode: Strict (0), Resolve (1)</summary>
    public int CompatibilityMode { get; set; }

    /// <summary>Is required (fail if source is empty)</summary>
    public bool IsRequired { get; set; }

    /// <summary>Default value when source is empty (Default/Constant literal) — sprk_defaultvalue</summary>
    public string? DefaultValue { get; set; }

    /// <summary>Concat/Template format string (nullable; unused for Copy/Default) — sprk_expression</summary>
    public string? Expression { get; set; }

    /// <summary>Is cascading source (triggers secondary mappings)</summary>
    public bool IsCascadingSource { get; set; }

    /// <summary>Execution order for dependent mappings</summary>
    public int ExecutionOrder { get; set; }

    /// <summary>Is active</summary>
    public bool IsActive { get; set; }

    /// <summary>
    /// Sync mode of this rule (sprk_syncmode): OneTime (0) or ManualRefresh (1). An empty column reads as OneTime.
    /// /push re-applies only Copy rules at ManualRefresh (field-mapping-server-write-path-r1 FR-05d).
    /// </summary>
    public int SyncMode { get; set; }
}

/// <summary>
/// Field mapping direction constants
/// </summary>
public static class MappingDirection
{
    public const int ParentToChild = 0;
    public const int ChildToParent = 1;
    public const int Bidirectional = 2;
}

/// <summary>
/// Field mapping sync mode constants
/// </summary>
public static class SyncMode
{
    public const int OneTime = 0;
    public const int ManualRefresh = 1;
}

/// <summary>
/// Field type constants for mapping rules
/// </summary>
public static class FieldMappingFieldType
{
    public const int Text = 0;
    public const int Lookup = 1;
    public const int OptionSet = 2;
    public const int Number = 3;
    public const int DateTime = 4;
    public const int Boolean = 5;
    public const int Memo = 6;
}

/// <summary>
/// Regarding record type constants
/// </summary>
public static class RegardingRecordType
{
    public const int Project = 0;
    public const int Matter = 1;
    public const int Invoice = 2;
    public const int Analysis = 3;
    public const int Account = 4;
    public const int Contact = 5;
    public const int WorkAssignment = 6;
    public const int Budget = 7;

    /// <summary>
    /// Gets the entity logical name for a regarding record type
    /// </summary>
    public static string? GetEntityLogicalName(int recordType) => recordType switch
    {
        Project => "sprk_project",
        Matter => "sprk_matter",
        Invoice => "sprk_invoice",
        Analysis => "sprk_analysis",
        Account => "account",
        Contact => "contact",
        WorkAssignment => "sprk_workassignment",
        Budget => "sprk_budget",
        _ => null
    };

    /// <summary>
    /// Gets the regarding lookup field name for a regarding record type
    /// </summary>
    public static string? GetLookupFieldName(int recordType) => recordType switch
    {
        Project => "sprk_regardingproject",
        Matter => "sprk_regardingmatter",
        Invoice => "sprk_regardinginvoice",
        Analysis => "sprk_regardinganalysis",
        Account => "sprk_regardingaccount",
        Contact => "sprk_regardingcontact",
        WorkAssignment => "sprk_regardingworkassignment",
        Budget => "sprk_regardingbudget",
        _ => null
    };

    // ── sprk_event's Web API write names (unified-access-control-r2 task 159, #1098) ──
    // Read from live metadata (spaarkedev1 EntityDefinitions(LogicalName='sprk_event')/ManyToOneRelationships,
    // 2026-10-03; projects/unified-access-control-r2/notes/task-159-events-authorization.md §0.2) and pinned by
    // EventRegardingPayloadTests. A lookup is WRITTEN only as "{navigationProperty}@odata.bind" — never as the
    // logical name (the Web API rejects it) and never as a "_x_value" key. Every navigation property here is
    // PascalCase; none equals its logical name.

    /// <summary>The navigation property of <c>sprk_event.sprk_regardingrecordtype</c> (lookup → <c>sprk_recordtype_ref</c>).</summary>
    public const string EventRecordTypeNavigationProperty = "sprk_RegardingRecordType";

    /// <summary><c>sprk_recordtype_ref</c>'s entity SET (live metadata), the target of <see cref="EventRecordTypeNavigationProperty"/>.</summary>
    public const string RecordTypeRefEntitySet = "sprk_recordtype_refs";

    /// <summary>
    /// The <c>sprk_event</c> navigation property for a typed regarding lookup attribute, or null when unknown. Covers
    /// the full live typed-lookup family (14) plus <c>sprk_regardingrecordtype</c>.
    /// </summary>
    public static string? GetEventNavigationProperty(string lookupAttribute) => lookupAttribute switch
    {
        "sprk_regardingaccount" => "sprk_RegardingAccount",
        "sprk_regardingagreement" => "sprk_RegardingAgreement",
        "sprk_regardinganalysis" => "sprk_RegardingAnalysis",
        "sprk_regardingbudget" => "sprk_RegardingBudget",
        "sprk_regardingcommunication" => "sprk_RegardingCommunication",
        "sprk_regardingcontact" => "sprk_RegardingContact",
        "sprk_regardingevent" => "sprk_RegardingEvent",
        "sprk_regardinginvoice" => "sprk_RegardingInvoice",
        "sprk_regardingmatter" => "sprk_RegardingMatter",
        "sprk_regardingorganization" => "sprk_RegardingOrganization",
        "sprk_regardingproject" => "sprk_RegardingProject",
        "sprk_regardingreportcard" => "sprk_RegardingReportCard",
        "sprk_regardingservicerequest" => "sprk_RegardingServiceRequest",
        "sprk_regardingworkassignment" => "sprk_RegardingWorkAssignment",
        "sprk_regardingrecordtype" => EventRecordTypeNavigationProperty,
        _ => null,
    };

    /// <summary>
    /// The ADR-024 <c>sprk_regardingrecordurl</c> value — a RELATIVE model-driven-app URL (the host origin is resolved
    /// at click time; no org URL or tenant id is hard-coded). The single server-side owner of this format;
    /// <c>TodoRegardingBuilder.BuildRecordUrl</c> delegates here.
    /// </summary>
    public static string BuildRecordUrl(string entityLogicalName, string recordId) =>
        $"/main.aspx?pagetype=entityrecord&etn={entityLogicalName}&id={recordId}";
    // ── String-keyed helpers (FR-D9 "Set related record" — sprk_analysis regarding write) ──
    // These map a target entity's LOGICAL NAME (as chosen in the client picker / AnalysisRegardingTarget)
    // to the ADR-024 fields the resolver writes on sprk_analysis. The canonical field-name maps live
    // here in the shared Spaarke.Dataverse library because the equivalent maps in the BFF-layer
    // IncomingAssociationResolver (Services/Communication) cannot be referenced from here (Spaarke.Dataverse
    // must not depend on Sprk.Bff.Api). Restricted to matter + project — the parents whose forms carry an
    // Analyses tab; a document association uses the analysis's own sprk_documentid anchor instead.

    /// <summary>Entity-specific regarding lookup attribute for a target entity logical name (matter/project).</summary>
    public static string? GetRegardingLookupFieldByEntity(string entityLogicalName) => entityLogicalName switch
    {
        "sprk_matter" => "sprk_regardingmatter",
        "sprk_project" => "sprk_regardingproject",
        _ => null,
    };

    // ── The display-name map: ONE source (task 097 round 9) ─────────────────────────────────────────────────
    // The primary display-name attribute of every regarding target any writer names. It lives HERE, in the shared
    // library, because the Spaarke.Dataverse analysis stager needs it and cannot reference the BFF; the BFF's
    // RegardingNameFields.PrimaryNameField DELEGATES here (its own copy had drifted from this one). Every value is
    // live-verified (spaarkedev1 EntityDefinitions; unified-access-control-r2 task 161 note §2) and pinned by
    // RegardingNameFieldsTests: sprk_organization's name is sprk_organizationname (sprk_name does not exist there).
    // sprk_communication is a NAME-ONLY entry — RegardingNameFields.EntitySetName deliberately has no set for it.

    /// <summary>Primary display-name attribute for a regarding target (ADR-024 sprk_regardingrecordname source), or null.</summary>
    public static string? GetPrimaryNameField(string entityLogicalName) => entityLogicalName switch
    {
        "sprk_matter" => "sprk_mattername",
        "sprk_project" => "sprk_projectname",
        "sprk_invoice" => "sprk_name",
        "sprk_event" => "sprk_eventname",
        // Verified live 2026-10-02 (spaarkedev1 describe, read-only): sprk_name NVARCHAR(850), e.g. "Email: <subject>".
        "sprk_communication" => "sprk_name",
        "sprk_workassignment" => "sprk_name",
        "sprk_servicerequest" => "sprk_name",
        "sprk_budget" => "sprk_name",
        "sprk_reportcard" => "sprk_name",
        "sprk_analysis" => "sprk_name",
        "sprk_organization" => "sprk_organizationname",
        "contact" => "fullname",
        "account" => "name",
        // spaarke-ip-module-r1 task 032 (FR-17): NAME-ONLY entries, like sprk_communication. A To Do, task, memo or analysis
        // filed under an IP family or right takes its sprk_regardingrecordname from here (TaskActionCore, the generic create's
        // pair derivation in OwnedChildWrite). RegardingNameFields.EntitySetName does not list them yet, so the communication
        // routes that use it as their allow-list keep refusing an IP regarding until the association-engine vocabulary
        // (RegardingFieldMap) admits them. Primary name sprk_name on both (docs/data-model/sprk_ipfamily.md, sprk_ipright.md).
        "sprk_ipfamily" => "sprk_name",
        "sprk_ipright" => "sprk_name",
        _ => null,
    };

    // ── The reference NUMBER column: read from the catalog, never hard-coded (task 097 round 9) ──────────────
    // Each sprk_recordtype_ref row names its type's number column in sprk_regardingrecordnumberfield (live spaarkedev1
    // 2026-10-06: sprk_matternumber, sprk_projectnumber, sprk_invoicenumber, sprk_analysis_number, accountnumber,
    // sprk_workassignmentnumber, sprk_budgetnumber, …; contact has none). The former hard-coded map covered matter and
    // project only, so an event or analysis filed under an invoice, analysis, account, work assignment or budget was
    // written with no number. Every writer that already reads the catalog row takes the column from it.

    /// <summary>The <c>sprk_recordtype_ref</c> column naming a type's reference-number attribute.</summary>
    public const string RecordNumberFieldColumn = "sprk_regardingrecordnumberfield";

    /// <summary>
    /// The reference-number attribute a <c>sprk_recordtype_ref</c> row names, or null when the row is absent or names
    /// none (the number is then left unset — never guessed).
    /// </summary>
    public static string? RecordNumberFieldOf(Microsoft.Xrm.Sdk.Entity? recordTypeRef) =>
        recordTypeRef?.GetAttributeValue<string>(RecordNumberFieldColumn) is { } field && !string.IsNullOrWhiteSpace(field)
            ? field.Trim()
            : null;
}

/// <summary>
/// Lightweight record returned by KPI assessment queries.
/// Contains only the fields needed for scorecard calculations.
/// </summary>
public class KpiAssessmentRecord
{
    /// <summary>Assessment record ID.</summary>
    public Guid Id { get; set; }

    /// <summary>Grade choice value from sprk_kpigradescore (e.g. 100000000=A+, 100000001=A, 100000003=B, 100000005=C, 100000008=F, 100000009=No Grade).</summary>
    public int Grade { get; set; }

    /// <summary>Record creation timestamp (used for ordering).</summary>
    public DateTime CreatedOn { get; set; }
}
