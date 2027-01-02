namespace Spaarke.ArchTests;

/// <summary>
/// The MCP tool ledger, Email area (spaarkeai-mcp-bff-api-r2 task 020): the rows of <c>McpTools</c> for this area's tools. The task
/// that adds a tool adds its row here, in the same diff. The rules, the guard and the concatenation of every area's rows live in
/// <c>RouteAuthorizationGuardTests.Mcp.cs</c>, so parallel tool tasks never edit one list.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    // Task 040 (FR-12): spaarke_compose_email (model-visible, read-only draft) and spaarke_send_email (app-only, the one send).
    private static readonly IReadOnlyList<McpTool> McpToolsEmail = new[]
    {
        new McpTool("ComposeEmailTool", "", "IDocumentDataverseService",
            "FR-12, read-only, model-visible: a draft for the email compose widget. The matter and its documents are read AS THE CALLER "
            + "through spaarke_list_documents' source (ListDocumentsTool.ReadMatterDocumentsAsCallerAsync: Read on the matter via "
            + "RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync, then IDocumentDataverseService and the external narrowing); "
            + "an unreadable or absent matter is the documents' one not-found; suggested ids outside the matter are dropped unnamed. "
            + "It sends nothing. Bare [Authorize]."),
        new McpTool("SendEmailTool", "", "CommunicationService",
            "FR-12, NFR-06, app-only write (visibility [\"app\"]): one email through CommunicationService.SendAsync (ADR-045) with exactly "
            + "IHttpContextAccessor.HttpContext. THE send authorization of POST /api/communications/send "
            + "(CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync) decides first; the tool copies no check. It adds only "
            + "the closed argument check, the body's reduction to text formatting before that decision (DraftedEmailHtml.Reduce, so what is authorized is what is sent), the same-matter check of the attachments (each document's own MatterId via IDocumentDataverseService.GetDocumentAsync, after the shared authorization; #3206), and a fail-closed "
            + "retry key per caller (McpIdempotency). Bare [Authorize]."),
    };
}
