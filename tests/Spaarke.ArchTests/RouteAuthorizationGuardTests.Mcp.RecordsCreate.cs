namespace Spaarke.ArchTests;

/// <summary>
/// The MCP tool ledger, RecordsCreate area (spaarkeai-mcp-bff-api-r3 task 024; task 026 adds the commit tool): the rows of <c>McpTools</c>
/// for the matter and project create tools. The task that adds a tool adds its row here, in the same diff. The rules, the guard and the
/// concatenation of every area's rows live in <c>RouteAuthorizationGuardTests.Mcp.cs</c>.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    // Task 024 (FR-01, FR-02): spaarke_create_record (model-visible, stages a draft and opens the create widget) and spaarke_get_record_draft
    // (app-only, the widget's view of the draft).
    private static readonly IReadOnlyList<McpTool> McpToolsRecordsCreate = new[]
    {
        new McpTool("CreateRecordTool", "", "RecordCreationService",
            "FR-01/FR-02, reversible write that stages only (no Dataverse or SPE write, NFR-04): whether the caller may create the matter or "
            + "project is RecordCreationService.DecideOnlyAsync with the child-records route's own request for the table (Web API payload whose "
            + "only column is the primary name set to null, owner decision 2026-12-13; the inferred mapping source read as the caller; the caller "
            + "principal: WhoAmI, Create privilege, owner), nothing written; a refusal is "
            + "the route's reasonCode (ChildRecordEndpoints.RefusalResult) and nothing is staged. The draft is stored under the verified token's "
            + "tid + oid (RecordDraftStore) and the pre-fill job is queued with the draft id, tid and oid only (RecordPrefillQueue). No "
            + "authorization decision is kept. Its idempotencyKey is per caller (McpIdempotency). Bare [Authorize]."),
        new McpTool("GetRecordDraftTool", "", "RecordDraftStore",
            "FR-01/FR-03, read-only, app-only (visibility [\"app\"]): one create draft or update proposal read by RecordDraftStore.GetAsync under the "
            + "verified token's tid + oid + draft id; another caller's, another tenant's, an expired or an unknown draft is the one "
            + "record.draft_not_found. An update proposal is shown only after Read on its record is decided again as the caller "
            + "(RecordToolSupport.ResolveAsync, the record card's decision; no Read is the same not-found), and its file-proposed lookups are "
            + "searched as the caller. No authorization decision is kept in the draft (commit and save decide again). Bare [Authorize]."),
        // Task 026 (FR-06, FR-15 b): the widget's Create and Cancel.
        new McpTool("CommitRecordCreateTool", "", "RecordCreationService",
            "FR-06/FR-15b, app-only write (visibility [\"app\"]): the caller's draft is read again by RecordDraftStore.GetAsync under the "
            + "verified token's tid + oid + draft id (another caller's, another tenant's or an expired draft is record.draft_not_found, nothing "
            + "written); the create is ChildRecordEndpoints.CreateAsCallerAsync, the child-records route's own request build for the draft's table "
            + "and the widget's Web API payload (accept-list, inferred mapping source read as the caller, the create's access window, the "
            + "request's metadata and owner memos, RecordCreationPrincipal.ForCaller), so RecordCreationService.CreateAsync decides privilege, "
            + "AppendTo, lookups and columns again; a refusal is the route's reasonCode and the draft is kept. Then each staged file is saved "
            + "as the caller by StagedDocumentPersistService (task 022; a failure is a warning) and the draft is deleted. Discard deletes only "
            + "the caller's draft. Retry key per caller, fail closed (McpIdempotency). Bare [Authorize]."),
    };
}
