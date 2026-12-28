namespace Spaarke.ArchTests;

/// <summary>
/// The MCP tool ledger, RecordsLookup area (spaarkeai-mcp-bff-api-r3 task 025): the row of <c>McpTools</c> for the record lookup search.
/// r3 splits the spec's single ledger file into four partials (RecordsView task 012, RecordsLookup 025, RecordsCreate 024/026,
/// RecordsUpdate 042/043), so parallel tasks never edit one list. The task that adds a tool adds its row here, in the same diff. The rules,
/// the guard and the concatenation of every area's rows live in <c>RouteAuthorizationGuardTests.Mcp.cs</c>.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    // Task 025 (FR-05): spaarke_search_record_lookup (app-only, read-only): candidates for a matter / project lookup field.
    private static readonly IReadOnlyList<McpTool> McpToolsRecordsLookup = new[]
    {
        new McpTool("SearchRecordLookupTool", "", "IDataverseUserClient",
            "FR-05, read-only, app-only (visibility [\"app\"]): the candidates (id, name, email of a contact) of one lookup field of the matter or "
            + "project field set. The only Dataverse client the tool holds is the caller's own IDataverseUserClient (row and field-level security "
            + "as the caller; a row the caller cannot read never appears), reading only the target table and columns RecordFieldSets names for the "
            + "field, active rows, capped. A field that is not a lookup is record.field_not_lookup with no query. It copies no check and has no "
            + "app-only fallback. Bare [Authorize]."),
    };
}
