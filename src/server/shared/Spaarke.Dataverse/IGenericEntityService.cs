using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Dataverse;

/// <summary>
/// Generic entity CRUD, metadata, and query operations.
/// Part of the IDataverseService composite (ISP segregation).
/// </summary>
public interface IGenericEntityService
{
    Task<Entity> RetrieveAsync(string entityLogicalName, Guid id, string[] columns, CancellationToken ct = default);
    Task<Guid> CreateAsync(Entity entity, CancellationToken ct = default);

    /// <summary>
    /// Atomically creates-or-updates a record keyed by its ALTERNATE KEY (Dataverse
    /// <c>UpsertRequest</c>) in a single server-side round-trip. The <paramref name="entity"/> MUST
    /// carry a <see cref="Entity.KeyAttributes"/> alternate key (or a primary <see cref="Entity.Id"/>);
    /// Dataverse resolves the target atomically, so two concurrent first-writes for the same key yield
    /// exactly ONE row (the second UPDATES the first's row) — there is no read-then-create TOCTOU window.
    /// </summary>
    /// <remarks>
    /// Added 2026-08-16 (spaarkeai-compose-r7 task 013, FR-07d) to close the compose promote
    /// duplicate-<c>sprk_document</c> race: <c>ComposeService.PromoteIfEphemeralAsync</c> replaces its
    /// read-then-<see cref="CreateAsync"/>-then-catch sequence with this atomic upsert on the
    /// <c>sprk_graphitemid_uk</c> alternate key. Implemented by <c>DataverseServiceClientImpl</c> via
    /// <c>Microsoft.Xrm.Sdk.Messages.UpsertRequest</c>; the Web-API impl throws
    /// <see cref="NotImplementedException"/> (existing pattern — the BFF runtime always resolves the
    /// ServiceClient impl).
    /// </remarks>
    /// <returns>The resolved record id and whether Dataverse CREATED it (<c>false</c> = the row already
    /// existed and was updated).</returns>
    Task<(Guid Id, bool Created)> UpsertAsync(Entity entity, CancellationToken ct = default);
    /// <summary>
    /// Updates the provided fields on an existing record. A <c>fields</c> value of C# <c>null</c> SKIPS that key
    /// (only the fields you supply are written — the default convenience). A value of <see cref="DBNull.Value"/>
    /// explicitly CLEARS that column to null (e.g. severing a lookup) — the only way to null a field through this
    /// generic seam (added for FR-C3 graduate-on-divergence clearing <c>sprk_canonicaldocument</c>).
    /// </summary>
    Task UpdateAsync(string entityLogicalName, Guid id, Dictionary<string, object> fields, CancellationToken ct = default);

    /// <summary>
    /// <see cref="UpdateAsync"/>, applied only while the row's version is still <paramref name="rowVersion"/> (Dataverse
    /// optimistic concurrency: <c>UpdateRequest.ConcurrencyBehavior = IfRowVersionMatches</c>). The field rules are
    /// <see cref="UpdateAsync"/>'s exactly: a C# <c>null</c> value SKIPS that key, <see cref="DBNull.Value"/> CLEARS the
    /// column, and an <see cref="EntityReference"/> sets a lookup — so a write built for <see cref="UpdateAsync"/> can be made
    /// conditional unchanged.
    /// </summary>
    /// <remarks>
    /// #2143 (unified-access-control-r2): the re-file's owner assignment and its compensating put-back
    /// (<c>RecordOwnershipResolver.ReparentAsync</c>) must not overwrite a concurrent re-file. Component Justification
    /// (CLAUDE.md §11): (1) Existing — <see cref="IFieldMappingDataverseService.UpdateRecordFieldsIfUnchangedAsync"/> is the
    /// Web API conditional update; <c>OntologyWriterDataverseClient.UpdateIfRowVersionMatchesAsync</c> (Sprk.Bff.Api,
    /// Services/Signals) is an SDK conditional update. (2) Extension — the first takes Web API payloads, so it cannot express
    /// the SDK lookup sets and <see cref="DBNull"/> clears the resolver writes without each table's navigation-property names,
    /// which the resolver does not have. The second authenticates as a DIFFERENT identity — the Signal writer's own managed
    /// identity, deliberately unable to route through this service's credential — which holds no Write on the child tables a
    /// re-file re-owns; re-owning through it would fail, and granting that identity Write there would break its isolation. (3) Cost of doing nothing — an unconditional owner write after a re-file can leave a row filed under a
    /// secure record but owned in an ordinary business unit (fail-open, #2143), and the put-back can overwrite a newer filing.
    /// </remarks>
    /// <param name="rowVersion">The row's <c>versionnumber</c> (or <see cref="Entity.RowVersion"/>) as read.</param>
    /// <exception cref="System.Data.DBConcurrencyException">The row changed since <paramref name="rowVersion"/> was read
    /// (Dataverse <c>ConcurrencyVersionMismatch</c>, <c>0x80060882</c>); nothing was written. The same exception
    /// <see cref="IFieldMappingDataverseService.UpdateRecordFieldsIfUnchangedAsync"/> throws for HTTP 412, so callers handle
    /// one type.</exception>
    Task UpdateIfRowVersionMatchesAsync(
        string entityLogicalName, Guid id, string rowVersion, Dictionary<string, object> fields, CancellationToken ct = default);

    /// <summary>
    /// Updates N records of ONE table in one request, <b>all-or-nothing</b>: every update is applied, or
    /// none is. Never a partial set.
    /// </summary>
    /// <remarks>
    /// <para><b>Limits.</b> Keep each call to at most <b>1,000</b> updates — <c>ExecuteMultiple</c>'s
    /// documented batch size and the same ceiling this method always had; the transaction documentation
    /// states no figure of its own. Splitting a larger set into several calls gives per-call atomicity only —
    /// decide whether that is acceptable before doing it.</para>
    /// <para><b>Fields.</b> Exactly <see cref="UpdateAsync"/>'s convention: a C# <c>null</c> value SKIPS that key,
    /// and <see cref="DBNull.Value"/> explicitly CLEARS that column to null, inside the same transaction (e.g.
    /// severing a lookup as part of the all-or-nothing change — unified-access-control-r2 task 140, round 34 item 3:
    /// <c>set-record-share-expiry</c> takes a contact-issued grant over in the same write). It was rejected before
    /// 2026-10-04 because the builder put the <see cref="DBNull"/> itself into the entity, which cannot be
    /// serialized; it is now mapped to null, as <see cref="UpdateAsync"/> maps it.</para>
    /// <para><b>Failure.</b> Throws <see cref="InvalidOperationException"/> whose message states only what
    /// is known: when Dataverse identifies the request that faulted, the message names its index and record
    /// and states that NO update was applied; otherwise it states that the updates were applied all together
    /// or not at all. Cancellation surfaces as <see cref="OperationCanceledException"/>; argument errors throw
    /// before any I/O.</para>
    /// <para><b>Corrected 2026-09-10</b> (unified-access-control-r2 task 096, ISS-005 / #970). This method
    /// used to send an <c>ExecuteMultipleRequest</c> with <c>ContinueOnError = false</c> under the comment
    /// "Stop on first error for transactional behavior". <c>ExecuteMultiple</c> is not transactional: it
    /// stopped at the first fault with every earlier update already committed, and its error message
    /// implied nothing had happened.</para>
    /// </remarks>
    Task BulkUpdateAsync(string entityLogicalName, List<(Guid id, Dictionary<string, object> fields)> updates, CancellationToken ct = default);

    /// <summary>
    /// <see cref="BulkUpdateAsync"/> where every update is applied only while its row is still at <c>rowVersion</c> (the row's
    /// <c>versionnumber</c> as the caller read it; Dataverse optimistic concurrency, <c>ConcurrencyBehavior.IfRowVersionMatches</c>).
    /// All-or-nothing, as <see cref="BulkUpdateAsync"/>: one row changed since it was read rolls the whole transaction back.
    /// </summary>
    /// <remarks>
    /// <para><b>Failure.</b> A row version mismatch (<c>ConcurrencyVersionMismatch</c>, 0x80060882) throws
    /// <see cref="System.Data.DBConcurrencyException"/>: NO update was applied. Any other failure throws as
    /// <see cref="BulkUpdateAsync"/> does. Cancellation surfaces as <see cref="OperationCanceledException"/>.</para>
    /// <para>Added for ebilling-r1 task 076 (review pass 2): the rule set publish writes as the application identity and must not
    /// overwrite a version or policy row another admin changed after the publish read it. Same seam and identity as
    /// <see cref="BulkUpdateAsync"/>; the existing conditional writes are single-row and run on other identities
    /// (<c>IFieldMappingDataverseService.UpdateRecordFieldsIfUnchangedAsync</c>, the Ontology writer's own connection).</para>
    /// <para>The default body throws: only the ServiceClient implementation (<c>DataverseServiceClientImpl</c>) sends it, so a
    /// substitute that does not model row versions fails loudly instead of writing unconditionally.</para>
    /// </remarks>
    Task BulkUpdateIfRowVersionsMatchAsync(
        string entityLogicalName, List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "BulkUpdateIfRowVersionsMatchAsync is implemented by DataverseServiceClientImpl only; a substitute must model row versions.");

    /// <summary>
    /// Sends <paramref name="requests"/> (creates, updates, deletes, in any mix of tables) as ONE <c>ExecuteTransactionRequest</c>,
    /// <b>all-or-nothing</b>: Dataverse rolls the whole transaction back when any request faults. Requests run in list order.
    /// </summary>
    /// <remarks>
    /// <para><b>Failure.</b> Throws <see cref="DataverseTransactionException"/> (an <see cref="InvalidOperationException"/>) whose
    /// <see cref="DataverseTransactionException.FailedRequestIndex"/> is the zero-based index of the request Dataverse says faulted,
    /// and whose <see cref="DataverseTransactionException.OutcomeUnknown"/> is true when Dataverse returned no fault (a timeout can
    /// land after the commit). Cancellation surfaces as <see cref="OperationCanceledException"/>. A null, empty or nested
    /// (<c>ExecuteMultiple</c> / <c>ExecuteTransaction</c>) list throws <see cref="ArgumentException"/> before any I/O.</para>
    /// <para><b>Limits.</b> No responses are returned. Dataverse documents no request count for a transaction; keep a call to the same
    /// 1,000-request bound <see cref="BulkUpdateAsync"/> uses.</para>
    /// <para>Added for ebilling-r1 task 049 (G1): the submission pipeline persists an invoice, its lines, its approval portion and the
    /// document link across several tables in one unit, and <see cref="BulkUpdateAsync"/> covers single-table updates only.</para>
    /// <para>The default body throws, as <see cref="BulkUpdateIfRowVersionsMatchAsync"/>'s does: only the ServiceClient
    /// implementation (<c>DataverseServiceClientImpl</c>) sends it, so a substitute that does not model transactions fails loudly
    /// instead of writing the rows one by one.</para>
    /// </remarks>
    Task ExecuteTransactionAsync(IReadOnlyList<OrganizationRequest> requests, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "ExecuteTransactionAsync is implemented by DataverseServiceClientImpl only; a substitute must model the transaction.");

    /// <summary>
    /// Creates <paramref name="targets"/> (rows of ONE table) in ONE <c>CreateMultipleRequest</c> and returns one outcome per row,
    /// in input order. On a standard table the request is all-or-nothing. <paramref name="suppressFlows"/> says whether the rows start no
    /// cloud flow (<see cref="WriteRequestParameters.SuppressFlows"/>); it has no default, so each caller decides.
    /// </summary>
    /// <remarks>
    /// <para><b>Limits.</b> 1 to 1,000 rows, all of one table. An empty payload, a null row, more than 1,000 rows or rows of two
    /// tables throws <see cref="ArgumentException"/> before any I/O. One request per call: no chunking, no retry of its own beyond
    /// the SDK's built-in throttle retry, no parallelism. No bypass parameter (<c>BypassBusinessLogicExecution</c>,
    /// <c>BypassCustomPluginExecution</c>, <c>SuppressDuplicateDetection</c>) is sent (ADR-002).</para>
    /// <para><b>Outcome.</b> Success: every row <see cref="BulkRowOutcomeKind.Created"/> with the id Dataverse returned. A Dataverse
    /// fault: every row <see cref="BulkRowOutcomeKind.Failed"/> and <see cref="BulkMessageResult.RequestRolledBack"/> true — code
    /// <see cref="BulkFaultCodes.MessageNotSupported"/> when the table lacks the message (fall back to
    /// <see cref="ExecuteMultipleContinueOnErrorAsync"/>), otherwise <see cref="BulkFaultCodes.BulkRequestFaulted"/>. A service
    /// protection refusal: every row <see cref="BulkRowOutcomeKind.NotSent"/> with <see cref="BulkFaultCodes.Throttled"/> and the
    /// <c>Retry-After</c> in <see cref="BulkMessageResult.RetryAfterWaits"/>. No fault at all (a timeout):
    /// <see cref="BulkMessageResult.OutcomeUnknown"/>. The outcome is returned, not thrown; cancellation surfaces as
    /// <see cref="OperationCanceledException"/>.</para>
    /// <para>Added for spaarke-data-onboarding-r1 task 013 (FR-14, NFR-09). The default body throws, as
    /// <see cref="ExecuteTransactionAsync"/>'s does: only <c>DataverseServiceClientImpl</c> sends it, so a substitute that does not
    /// model bulk messages fails loudly instead of writing row by row.</para>
    /// </remarks>
    Task<BulkMessageResult> CreateMultipleAsync(IReadOnlyList<Entity> targets, bool suppressFlows, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "CreateMultipleAsync is implemented by DataverseServiceClientImpl only; a substitute must model bulk messages.");

    /// <summary>
    /// Creates or updates <paramref name="targets"/> (rows of ONE table, each keyed by an alternate key:
    /// <c>new Entity(logicalName, KeyAttributeCollection)</c>) in ONE <c>UpsertMultipleRequest</c> and returns one outcome per row,
    /// in input order: <see cref="BulkRowOutcomeKind.Created"/> or <see cref="BulkRowOutcomeKind.Updated"/> as Dataverse reports it.
    /// </summary>
    /// <remarks>
    /// <para><b>Limits.</b> <see cref="CreateMultipleAsync"/>'s, plus: every row carries at least one key attribute, and no two rows
    /// share a key (Dataverse faults the whole payload when they do); a row without keys or a duplicate key throws
    /// <see cref="ArgumentException"/> naming the row indexes, before any I/O. String key values are compared case-insensitively.</para>
    /// <para><b>Outcome.</b> As <see cref="CreateMultipleAsync"/>; a success maps each row from Dataverse's per-row
    /// <c>UpsertResponse.RecordCreated</c>.</para>
    /// <para>The default body throws, as <see cref="CreateMultipleAsync"/>'s does.</para>
    /// </remarks>
    Task<BulkMessageResult> UpsertMultipleAsync(IReadOnlyList<Entity> targets, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "UpsertMultipleAsync is implemented by DataverseServiceClientImpl only; a substitute must model bulk messages.");

    /// <summary>
    /// Sends <paramref name="requests"/> (<c>CreateRequest</c>, <c>UpsertRequest</c> or <c>UpdateRequest</c>, all for ONE table) as
    /// ONE <c>ExecuteMultipleRequest</c> with <c>ContinueOnError = true</c>, and returns one outcome per request in input order: a
    /// faulted request does not stop the others, and is reported <see cref="BulkRowOutcomeKind.Failed"/> with
    /// <see cref="BulkFaultCodes.RowFaulted"/> and Dataverse's error code and message.
    /// </summary>
    /// <remarks>
    /// <para><b>Limits.</b> 1 to 1,000 requests of one table; any other request type, a null entry or a request without a target throws
    /// <see cref="ArgumentException"/> before any I/O. NOT transactional: rows that succeeded stay applied. Microsoft positions it as
    /// the fallback when a table lacks the bulk messages, and for naming the bad rows of a failed bulk chunk.</para>
    /// <para><b>Outcome.</b> Per row from Dataverse's responses (a created row carries its new id, an updated row its target id); a
    /// row Dataverse returned no response for is <see cref="BulkRowOutcomeKind.NotSent"/> with <see cref="BulkFaultCodes.NoResponse"/>.
    /// A service protection refusal of the whole request: every row <see cref="BulkRowOutcomeKind.NotSent"/> with
    /// <see cref="BulkFaultCodes.Throttled"/>. Any other failure of the whole request: <see cref="BulkMessageResult.OutcomeUnknown"/>,
    /// because a non-transactional batch may have applied some rows.</para>
    /// <para>The default body throws, as <see cref="CreateMultipleAsync"/>'s does.</para>
    /// </remarks>
    Task<BulkMessageResult> ExecuteMultipleContinueOnErrorAsync(IReadOnlyList<OrganizationRequest> requests, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "ExecuteMultipleContinueOnErrorAsync is implemented by DataverseServiceClientImpl only; a substitute must model bulk messages.");

    Task<Entity> RetrieveByAlternateKeyAsync(string entityLogicalName, KeyAttributeCollection alternateKeyValues, string[]? columns = null, CancellationToken ct = default);
    Task<string> GetEntitySetNameAsync(string entityLogicalName, CancellationToken ct = default);
    Task<LookupNavigationMetadata> GetLookupNavigationAsync(string childEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default);

    /// <summary>
    /// Every column of <paramref name="entityLogicalName"/> as the table declares it (published metadata, read under this
    /// connection's identity — app-only in the BFF): its type, whether an update may set it, whether it is field-secured and,
    /// for a text column, its maximum length. Keyed by logical name, case-insensitively. Uncached: each call is one metadata read.
    /// </summary>
    /// <remarks>
    /// <para>Added for field-mapping-server-write-path-r1 task 052 (Repair mode, the system principal): Repair has no caller
    /// whose Web API metadata reads it could reuse, and needs field security on the mapping SOURCE (owner decision 2026-10-21,
    /// option 1) and update-validity, length and Money on the TARGET (#2124).</para>
    /// <para>A fault, or a table Dataverse does not know, is thrown; the caller fails closed. The default body throws, as
    /// <see cref="ExecuteTransactionAsync"/>'s does: only the ServiceClient implementation (<c>DataverseServiceClientImpl</c>)
    /// answers, so a substitute that does not model metadata fails loudly instead of reading as "no column is secured".</para>
    /// </remarks>
    Task<IReadOnlyDictionary<string, ColumnMetadata>> GetColumnMetadataAsync(string entityLogicalName, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "GetColumnMetadataAsync is implemented by DataverseServiceClientImpl only; a substitute must model column metadata.");

    /// <summary>
    /// The audit facts of the table <paramref name="entityLogicalName"/>: its numeric object type code and whether auditing is on
    /// for the table (published metadata, read under this connection's identity — app-only in the BFF). Uncached: each call is one
    /// metadata read.
    /// </summary>
    /// <remarks>
    /// <para>Added for field-mapping-server-write-path-r1 task 052d (review fix round 1): an <c>audit</c> row is read by the
    /// table's NUMERIC object type code (Dataverse refuses the logical name), and a table whose auditing is off has no history to
    /// read, which the core-pair report must not take as "no change". The same <c>RetrieveEntityRequest</c> as
    /// <see cref="GetColumnMetadataAsync"/>, asked for the entity's own properties.</para>
    /// <para>A fault, or a table Dataverse does not know, is thrown; the caller fails closed. The default body throws, as
    /// <see cref="GetColumnMetadataAsync"/>'s does.</para>
    /// </remarks>
    Task<TableAuditMetadata> GetTableAuditMetadataAsync(string entityLogicalName, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "GetTableAuditMetadataAsync is implemented by DataverseServiceClientImpl only; a substitute must model table metadata.");

    /// <summary>The privileges of <paramref name="entityLogicalName"/> as its metadata names them. A fault, or a table Dataverse does not
    /// know, is thrown.</summary>
    /// <remarks>This and the two reads below: spaarke-data-onboarding-r1 task 034, a load proves its own rights before it writes. A name is
    /// taken from the metadata, never built: the platform compares names by case and refuses a whole question for one unknown name.</remarks>
    Task<IReadOnlyList<TablePrivilege>> GetTablePrivilegesAsync(string entityLogicalName, CancellationToken ct = default) =>
        throw new NotSupportedException("GetTablePrivilegesAsync is implemented by DataverseServiceClientImpl only; a substitute must model privileges.");

    /// <summary>The privileges of one role: of this copy, not of its root role.</summary>
    Task<IReadOnlyList<HeldPrivilege>> GetRolePrivilegesAsync(Guid roleId, CancellationToken ct = default) =>
        throw new NotSupportedException("GetRolePrivilegesAsync is implemented by DataverseServiceClientImpl only; a substitute must model privileges.");

    /// <summary>
    /// Which of the privileges <paramref name="names"/> the user holds, by its own roles and by those of its teams. One line for each role
    /// that gives it, so one privilege may stand there more than once. A name that is not in the answer is not held; the platform does not
    /// say so itself, so the caller asks in the same question for one it knows to be held.
    /// </summary>
    Task<IReadOnlyList<HeldPrivilege>> GetHeldPrivilegesAsync(Guid userId, IReadOnlyCollection<string> names, CancellationToken ct = default) =>
        throw new NotSupportedException("GetHeldPrivilegesAsync is implemented by DataverseServiceClientImpl only; a substitute must model privileges.");

    /// <summary>
    /// The one-to-many relationships of <paramref name="entityLogicalName"/> along which an Assign cascades to the child rows:
    /// every relationship whose Assign cascade is not <c>NoCascade</c>, one whose metadata states none included (published
    /// metadata, read under this connection's identity — app-only in the BFF). Uncached: each call is one metadata read.
    /// </summary>
    /// <remarks>
    /// <para>Added for field-mapping-server-write-path-r1 task 052b (review F1-a): Repair's owner write is an Assign, and Dataverse
    /// re-owns the child rows of every relationship that cascades on Assign. Task 052f: Repair re-owns a row only when it has no
    /// child along a relationship its allow-list does not accept, read per row along each relationship's referencing column.</para>
    /// <para>A fault, or a table Dataverse does not know, is thrown; the caller fails closed. The default body throws, as
    /// <see cref="GetColumnMetadataAsync"/>'s does: a substitute that does not model relationships fails loudly instead of reading
    /// as "nothing cascades".</para>
    /// </remarks>
    Task<IReadOnlyList<AssignCascadeRelationship>> GetAssignCascadesAsync(string entityLogicalName, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "GetAssignCascadesAsync is implemented by DataverseServiceClientImpl only; a substitute must model relationship metadata.");
    Task<string> GetCollectionNavigationAsync(string parentEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default);
    Task<EntityCollection> RetrieveMultipleAsync(QueryExpression query, CancellationToken ct = default);

    /// <summary>
    /// Executes a FetchXML query and returns the matching <see cref="EntityCollection"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Added 2026-06-10 for multi-container-multi-index-r1 Phase G (task 102) to support the
    /// lookup-first <see cref="Sprk.Bff.Api.Services.Ai.SearchIndexNameResolver"/> chain and the
    /// new <see cref="Sprk.Bff.Api.Services.Ai.DataverseAllowedIndexesProvider"/> allow-list lookup.
    /// Both consumers need FetchXml <c>link-entity</c> support (outer-join cascade across the
    /// doc → parent → BU chain projecting <c>idx.sprk_searchindexname</c>), which
    /// <see cref="QueryExpression"/> cannot express ergonomically.
    /// </para>
    /// <para>
    /// Implementations delegate to the SDK <c>ServiceClient.RetrieveMultipleAsync(FetchExpression, ct)</c>
    /// overload. The Web API implementation throws <c>NotImplementedException</c> (existing pattern —
    /// the BFF runtime always resolves <see cref="DataverseServiceClientImpl"/>).
    /// </para>
    /// </remarks>
    /// <param name="fetch">A SDK <see cref="FetchExpression"/> wrapping a FetchXml payload.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<EntityCollection> RetrieveMultipleAsync(FetchExpression fetch, CancellationToken ct = default);

    Task DeleteAsync(string entityLogicalName, Guid id, CancellationToken ct = default);

    /// <summary>
    /// The <c>systemuserid</c> of the identity this connection authenticates as (Dataverse <c>WhoAmI</c>): the id Dataverse stamps in the
    /// <c>createdby</c> of every row this service creates without impersonation. A caller that later has to recognise its own rows (the
    /// rule drafting job's retry compensation, ebilling-r1 task 075) matches <c>createdby</c> against it.
    /// </summary>
    /// <remarks>
    /// A fault, or an empty id, is thrown and never cached, so the caller fails closed. The default body throws: only the ServiceClient
    /// implementation (<c>DataverseServiceClientImpl</c>) can answer, so a substitute that does not model identities fails loudly instead
    /// of letting a caller treat every row as foreign (or as its own).
    /// </remarks>
    Task<Guid> GetCurrentIdentityIdAsync(CancellationToken ct = default) =>
        throw new NotSupportedException("GetCurrentIdentityIdAsync is implemented by DataverseServiceClientImpl only; a substitute must model identities.");

    /// <summary>
    /// Associates a primary entity with one or more related entities via a many-to-many
    /// relationship. Each <paramref name="relatedEntities"/> entry must reference an
    /// existing row of the related entity type used in the relationship.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Generic N:N pattern — used by the Insights Engine D-P3 admin endpoint (task 012)
    /// to attach supporting <c>sprk_matter</c> rows to a new <c>sprk_precedent</c> via
    /// the <c>sprk_precedent_matter</c> relationship. Existing analysis scope wiring uses
    /// the domain-specific <see cref="IAnalysisDataverseService.AssociateScopesAsync"/>;
    /// this method exposes the same primitive without baking the entity types into the
    /// interface.
    /// </para>
    /// <para>
    /// Already-existing associations should be tolerated by implementations (Dataverse
    /// surfaces these as <c>HTTP 400</c> / <c>InvalidOperationException</c>; callers
    /// generally want idempotent semantics).
    /// </para>
    /// </remarks>
    /// <param name="entityLogicalName">Logical name of the primary entity (e.g. <c>sprk_precedent</c>).</param>
    /// <param name="entityId">Row id of the primary entity.</param>
    /// <param name="relationshipName">Schema name of the relationship (e.g. <c>sprk_precedent_matter</c>).</param>
    /// <param name="relatedEntities">References to the related rows to attach.</param>
    /// <param name="ct">Cancellation token.</param>
    Task AssociateAsync(
        string entityLogicalName,
        Guid entityId,
        string relationshipName,
        IEnumerable<EntityReference> relatedEntities,
        CancellationToken ct = default);
}
