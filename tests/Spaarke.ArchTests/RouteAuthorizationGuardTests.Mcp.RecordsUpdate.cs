namespace Spaarke.ArchTests;

/// <summary>
/// The MCP tool ledger, RecordsUpdate area (spaarkeai-mcp-bff-api-r3 task 042; task 043 adds the save tool): the rows of <c>McpTools</c>
/// for the matter and project update tools. r3 splits the spec's one <c>RouteAuthorizationGuardTests.Mcp.Records.cs</c> into four partials
/// (RecordsView 012, RecordsLookup 025, RecordsCreate 024/026, RecordsUpdate 042/043) so the tasks can run in parallel. The task that adds a
/// tool adds its row here, in the same diff. The rules, the guard and the concatenation of every area's rows live in
/// <c>RouteAuthorizationGuardTests.Mcp.cs</c>.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    // Task 042 (FR-10): spaarke_update_record (model-visible, stages an update proposal and opens the record card in confirm mode).
    private static readonly IReadOnlyList<McpTool> McpToolsRecordsUpdate = new[]
    {
        new McpTool("UpdateRecordTool", "", "RecordUpdateService",
            "FR-10, reversible write that stages only (no Dataverse or SPE write, NFR-04; ADR tension path A, owner D-003: wraps "
            + "RecordUpdateService, no REST route): the record is resolved as the caller (RecordToolSupport.ResolveAsync: the record routes' "
            + "Read decision for an id, the caller record search and then the caller's own Dataverse read for a number or title; unreadable = record.not_found) and its values and row "
            + "version are ONE caller read (ReadCardAsync); lookup values are searched as the caller (SearchRecordLookupTool.SearchAsync). "
            + "Editable fields come only from RecordFieldSets (else record.field_not_editable); the pre-confirm refusals are "
            + "RecordUpdateService.CheckColumns / RefuseBeforeConfirmAsync. The proposal is stored under the verified token's tid + oid "
            + "(RecordDraftStore) and the pre-fill job is queued with the draft id, tid and oid only. No authorization decision is kept; Save "
            + "(task 043) decides again. Its idempotencyKey is per caller (McpIdempotency). Bare [Authorize]."),

        // Task 043 (FR-12, FR-11 c): spaarke_save_record_changes (app-only; the record card's Save and Cancel).
        new McpTool("SaveRecordChangesTool", "", "RecordUpdateService",
            "FR-12/FR-15b, app-only write (visibility [\"app\"], McpToolAuthorization.AppOnlyTools; ADR tension path A, owner D-003: wraps "
            + "RecordUpdateService, no REST route): the caller's proposal is read again by RecordDraftStore.GetAsync under the verified token's "
            + "tid + oid + draft id (another caller's, another tenant's or an expired proposal is record.draft_not_found, nothing written); the "
            + "table and record are the proposal's, the columns only RecordFieldSets' and only the fields the card ticked among the proposed "
            + "ones; every lookup pick is read again as the caller in the field's target table, active (SearchRecordLookupTool.VerifyPickAsync). "
            + "The write is RecordUpdateService.ApplyAsync in CopilotVersioned mode (every update rule decided again; the caller's PATCH with "
            + "If-Match on the staged version; 412 = record.changed, proposal kept). Then each staged file is saved as the caller by "
            + "StagedDocumentPersistService (task 022; a failure is a warning) and the proposal is deleted. Discard deletes only the caller's "
            + "proposal. Retry key per caller and proposal, fail closed (McpIdempotency). Bare [Authorize]."),
    };
}
