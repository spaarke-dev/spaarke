namespace Spaarke.ArchTests;

/// <summary>
/// The MCP tool ledger, RecordsView area (spaarkeai-mcp-bff-api-r3 task 012): the rows of <c>McpTools</c> for the matter and project view
/// tools. r3 splits the spec's single ledger file into four partials (RecordsView task 012, RecordsLookup 025, RecordsCreate 024/026,
/// RecordsUpdate 042/043), so parallel tasks never edit one list. The task that adds a tool adds its row here, in the same diff. The rules,
/// the guard and the concatenation of every area's rows live in <c>RouteAuthorizationGuardTests.Mcp.cs</c>.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    // Task 012 (FR-07, FR-08): spaarke_show_record (model-visible, opens the card) and spaarke_get_record_card (app-only, the card's data).
    private static readonly IReadOnlyList<McpTool> McpToolsRecordsView = new[]
    {
        new McpTool("ShowRecordTool", "", "IDataverseUserClient",
            "FR-07, read-only, model-visible: opens the record card. The words resolve AS THE CALLER in RecordToolSupport.ResolveAsync: an "
            + "id by RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync (Read on the record), a number or title by "
            + "RecordSearchAuthorizationFilter.SearchRecordsAsCallerAsync (every row checked as the caller) and, when the search has no exact match or one by title only, by the "
            + "caller's own Dataverse read (IDataverseUserClient; each match then gets the id's Read decision); an unreadable or absent record "
            + "is the one record.not_found. The header fields (number, title, type, practice area) are then read through the caller's own "
            + "IDataverseUserClient, never an app-only client. No write. Bare [Authorize]."),
        new McpTool("GetRecordCardTool", "", "IDataverseUserClient",
            "FR-08, read-only, app-only (visibility [\"app\"]): the card's RecordFieldSets values, row version and open link. The record's "
            + "Read is decided AS THE CALLER (RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync) and its values are read through the "
            + "caller's own IDataverseUserClient (row and field-level security as the caller; a field the caller cannot read is omitted, "
            + "its IsSecured catalog read as the caller too). It copies no check and has no app-only fallback. Bare [Authorize]."),
    };
}
