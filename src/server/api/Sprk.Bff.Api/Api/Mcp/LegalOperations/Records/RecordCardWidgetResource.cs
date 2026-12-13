using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 012 (spec FR-07, FR-09, NFR-06; ADR-032). The widget itself is task 013's.
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). One more
// static, state-free MCP resource on the existing /mcp/legal-operations host, registered in McpModule's resource collection: no package,
// no DI registration, no background work, no AI-internal type.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: EmailComposeWidgetResource and its four siblings (the ui:// resources), and McpModule's resource collection.
//   Extension: a sixth instance of that same shape, not an extension of it: each MCP App widget is its own single-file ui:// resource
//     with its own URI, embedded page and metadata, and the existing resources are static classes with their constants baked in. One
//     shared factory for all of them is the refactor to make in one place (spaarkeai-mcp-bff-api-r2 #3227, #3228); this class copies
//     EmailComposeWidgetResource's shape.
//   Cost of doing nothing: spaarke_show_record has no widget to open, so a Copilot user cannot see the record card (FR-07).
// =====================================================================================================================

/// <summary>
/// The MCP App widget resource <c>ui://spaarke/record-card.html</c> (spaarkeai-mcp-bff-api-r3 task 012, FR-07, FR-09): the single-file
/// build of <c>src/client/widgets/spaarke-record-card/</c> (task 013), served through <c>resources/read</c> on
/// <c>/mcp/legal-operations</c> and opened by the <c>_meta.ui.resourceUri</c> of <c>spaarke_show_record</c>.
/// </summary>
/// <remarks>
/// <para><b>Declares no network origins.</b> <c>_meta.ui.csp</c> is an empty object on both the <c>resources/list</c> entry and the
/// <c>resources/read</c> content item, so the host frame lets the widget talk to nothing but the host (it holds no token and calls only
/// the widget transport's <c>callServerTool</c> and <c>openLink</c>).</para>
/// <para><b>Embedded, never stale.</b> The build output is an <c>EmbeddedResource</c> with <c>Condition=Exists</c>
/// (<c>Sprk.Bff.Api.csproj</c>, added by task 013), so a local <c>dotnet build</c> without the widget built still succeeds, and until
/// task 013 lands no build embeds it. <c>resources/read</c> then answers a JSON-RPC error saying the widget is not part of the build; it
/// never serves a leftover or placeholder page.</para>
/// <para><b>Access.</b> The route's <c>.RequireAuthorization()</c> and the A10 connector-token filter run before the transport
/// (<see cref="McpEndpoints"/>), so an unauthenticated caller never reaches this read. The page carries no data: the record's values
/// reach it through the app-only <c>spaarke_get_record_card</c>, as the caller.</para>
/// <para><b>Kill switch (ADR-032).</b> <c>Mcp:Enabled=false</c> answers 503 before the transport runs, so the resource is neither listed
/// nor readable, the same as the tools.</para>
/// </remarks>
public static class RecordCardWidgetResource
{
    /// <summary>The resource URI <c>spaarke_show_record</c>'s descriptor points at (<c>_meta.ui.resourceUri</c>) and the host asks for.</summary>
    public const string Uri = "ui://spaarke/record-card.html";

    /// <summary>MCP Apps' <c>RESOURCE_MIME_TYPE</c>.</summary>
    public const string MimeType = "text/html;profile=mcp-app";

    /// <summary>The manifest name <c>Sprk.Bff.Api.csproj</c> gives the built <c>dist/index.html</c> (task 013).</summary>
    public const string EmbeddedResourceName = "Sprk.Bff.Api.Widgets.record-card.html";

    private static readonly Lazy<string?> Html = new(LoadEmbeddedHtml);

    /// <summary>The resource the <c>legal-operations</c> route serves (built once: it holds no state between calls).</summary>
    public static McpServerResource Instance { get; } = McpServerResource.Create(
        Read,
        new McpServerResourceCreateOptions
        {
            UriTemplate = Uri,
            Name = "spaarke_record_card_widget",
            Title = "Spaarke record card",
            Description = "A Spaarke matter or project card to read, rendered inline by hosts that support MCP Apps.",
            MimeType = MimeType,
            Meta = UiMeta(),
        });

    /// <summary>True when the build embedded the widget (false until task 013's build output exists, and for a local build without <c>npm run build</c>).</summary>
    public static bool IsEmbedded => Html.Value != null;

    private static ReadResourceResult Read()
    {
        var html = Html.Value
            ?? throw new McpProtocolException(
                "The Spaarke record card widget is not part of this build. Build src/client/widgets/spaarke-record-card (npm run build) before building the BFF.",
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
        using var stream = typeof(RecordCardWidgetResource).Assembly.GetManifestResourceStream(EmbeddedResourceName);
        if (stream == null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
