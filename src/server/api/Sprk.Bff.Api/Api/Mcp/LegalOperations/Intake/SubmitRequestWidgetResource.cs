using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;

// =====================================================================================================================
// spaarke-intake-pipeline-r1 task 044, submit half (spec FR-21 a; ADR-032). The widget is src/client/widgets/spaarke-submit-request.
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). One more static, state-free MCP resource on the
// existing /mcp/legal-operations host, registered in McpModule's resource collection: no package, no DI registration, no background work,
// no AI-internal type.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: RecordCardWidgetResource and its siblings (the ui:// resources), and McpModule's resource collection.
//   Extension: one more instance of that same shape: each MCP App widget is its own single-file ui:// resource with its own URI and page.
//     One shared factory for all of them is #3227, #3228.
//   Cost of doing nothing: spaarke_submit_request opens ui://spaarke/submit-request.html and nothing renders, so a Copilot user cannot
//     submit a document (FR-21).
// =====================================================================================================================

/// <summary>
/// The MCP App widget resource <c>ui://spaarke/submit-request.html</c> (FR-21): the single-file build of
/// <c>src/client/widgets/spaarke-submit-request/</c>, opened by the <c>_meta.ui.resourceUri</c> of <c>spaarke_submit_request</c>.
/// </summary>
/// <remarks>
/// <para><b>Declares no network origins.</b> <c>_meta.ui.csp</c> is empty: the card holds no token and reaches the server only through the
/// app-only <c>spaarke_commit_request_submit</c>.</para>
/// <para><b>Embedded, never stale.</b> The page is an <c>EmbeddedResource</c> with <c>Condition=Exists</c>. A build without it answers a
/// JSON-RPC error, never a placeholder page. The page carries no data.</para>
/// <para><b>Access and kill switch.</b> As the tools of this host: the route's authorization and connector-token filter run first, and
/// <c>Mcp:Enabled=false</c> answers 503 (ADR-032).</para>
/// </remarks>
public static class SubmitRequestWidgetResource
{
    /// <summary>The resource URI <c>spaarke_submit_request</c>'s descriptor points at (<c>_meta.ui.resourceUri</c>) and the host asks for.</summary>
    public const string Uri = "ui://spaarke/submit-request.html";

    /// <summary>MCP Apps' <c>RESOURCE_MIME_TYPE</c>.</summary>
    public const string MimeType = "text/html;profile=mcp-app";

    /// <summary>The manifest name <c>Sprk.Bff.Api.csproj</c> gives the built <c>dist/index.html</c>.</summary>
    public const string EmbeddedResourceName = "Sprk.Bff.Api.Widgets.submit-request.html";

    private static readonly Lazy<string?> Html = new(LoadEmbeddedHtml);

    /// <summary>The resource the <c>legal-operations</c> route serves (built once: it holds no state between calls).</summary>
    public static McpServerResource Instance { get; } = McpServerResource.Create(
        Read,
        new McpServerResourceCreateOptions
        {
            UriTemplate = Uri,
            Name = "spaarke_submit_request_widget",
            Title = "Spaarke submit a request",
            Description = "The Spaarke card on which a person submits one stored document as an intake request, rendered inline by hosts that support MCP Apps.",
            MimeType = MimeType,
            Meta = UiMeta(),
        });

    /// <summary>True when the build embedded the widget (false for a local build without <c>npm run build</c> in the widget folder).</summary>
    public static bool IsEmbedded => Html.Value != null;

    private static ReadResourceResult Read()
    {
        var html = Html.Value
            ?? throw new McpProtocolException(
                "The Spaarke submit card is not part of this build. Build src/client/widgets/spaarke-submit-request (npm run build) before building the BFF.",
                McpErrorCode.InternalError);

        return new ReadResourceResult
        {
            Contents =
            [
                new TextResourceContents
                {
                    Uri = Uri,
                    MimeType = MimeType,
                    Text = html,
                    Meta = UiMeta(),
                },
            ],
        };
    }

    // { "ui": { "csp": {} } }: an empty CSP object means no connect, resource, frame or base-URI origins. A new instance each call:
    // a JsonNode can have one parent.
    private static JsonObject UiMeta() => new() { ["ui"] = new JsonObject { ["csp"] = new JsonObject() } };

    private static string? LoadEmbeddedHtml()
    {
        using var stream = typeof(SubmitRequestWidgetResource).Assembly.GetManifestResourceStream(EmbeddedResourceName);
        if (stream == null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
