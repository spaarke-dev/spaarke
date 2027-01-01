using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.CardTest;

/// <summary>THROWAWAY (branch spike/mcp-card-marker): the test card's page. One static file, no network origins, no record data.</summary>
internal static class CardTestWidgetResource
{
    internal const string Uri = "ui://spaarke/card-test.html";
    private const string MimeType = "text/html;profile=mcp-app";

    internal static McpServerResource Instance { get; } = McpServerResource.Create(
        Read,
        new McpServerResourceCreateOptions
        {
            UriTemplate = Uri,
            Name = "spaarke_card_test_widget",
            Title = "Spaarke card test",
            Description = "A dev test card with made-up codes.",
            MimeType = MimeType,
            Meta = UiMeta(),
        });

    private static ReadResourceResult Read() =>
        new() { Contents = [new TextResourceContents { Uri = Uri, MimeType = MimeType, Text = Html, Meta = UiMeta() }] };

    private static JsonObject UiMeta() => new() { ["ui"] = new JsonObject { ["csp"] = new JsonObject() } };

    // The MCP Apps messages (ext-apps protocol 2026-01-26) written out by hand, so the card shows exactly what the host delivered.
    internal const string Html = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8"><title>Spaarke card test</title>
        <style>:root{color-scheme:light dark}body{font:14px "Segoe UI",sans-serif;margin:12px}dt{font-weight:600;margin-top:8px}
        dd{margin:0;font-family:Consolas,monospace;overflow-wrap:anywhere}button{margin-top:12px;padding:6px 12px;font:inherit}</style></head>
        <body><h1 style="font-size:16px">Spaarke card test</h1><dl>
        <dt>Connection</dt><dd id="state">connecting</dd>
        <dt>Results received</dt><dd id="count">0</dd>
        <dt>Open code</dt><dd id="open">none</dd>
        <dt>Card code</dt><dd id="card">none</dd>
        <dt>Extra data received</dt><dd id="meta">none</dd>
        <dt>Code sent by the button</dt><dd id="sent">none</dd>
        <dt>Reply</dt><dd id="reply">none</dd></dl>
        <button id="ask" type="button" disabled>Send a test code</button>
        <script>
        (() => {
          const put = (id, text) => { document.getElementById(id).textContent = text; };
          const ask = document.getElementById('ask');
          const waiting = new Map();
          let next = 1, count = 0;
          const post = message => window.parent.postMessage({ jsonrpc: '2.0', ...message }, '*');
          const request = (method, params) => new Promise((resolve, reject) => {
            const id = next++;
            waiting.set(id, { resolve, reject });
            post({ id, method, params });
            setTimeout(() => { if (waiting.delete(id)) reject(new Error('no answer in 30 seconds')); }, 30000);
          });
          const size = () => post({ method: 'ui/notifications/size-changed', params: { height: document.documentElement.scrollHeight } });
          const show = result => {
            put('count', String(++count));
            put('open', result?.structuredContent?.openCode ?? 'not received');
            put('card', result?._meta?.['spaarke/testMarker'] ?? 'not received');
            put('meta', result?._meta === undefined ? 'not received' : JSON.stringify(result._meta).slice(0, 2000));
            size();
          };
          window.addEventListener('message', event => {
            if (event.source !== window.parent) return;
            const m = event.data;
            if (!m || m.jsonrpc !== '2.0') return;
            if (m.method === 'ui/notifications/tool-result') return show(m.params);
            if (m.method !== undefined) {
              if (m.id !== undefined) post({ id: m.id, result: {} });
              return;
            }
            const entry = waiting.get(m.id);
            if (!entry) return;
            waiting.delete(m.id);
            if (m.error) entry.reject(new Error(String(m.error.message ?? 'error'))); else entry.resolve(m.result);
          });
          ask.addEventListener('click', async () => {
            const bytes = crypto.getRandomValues(new Uint8Array(6));
            const code = 'FIRST-' + Array.from(bytes, b => b.toString(16).padStart(2, '0')).join('').toUpperCase();
            ask.disabled = true;
            put('sent', code);
            put('reply', 'waiting');
            try {
              const result = await request('tools/call', { name: 'spaarke_get_card_test_reply', arguments: { value: code } });
              put('reply', result?.isError ? 'refused' : result?.structuredContent?.replyCode ?? 'empty');
            } catch (error) { put('reply', 'failed: ' + error.message); }
            ask.disabled = false;
            size();
          });
          request('ui/initialize', {
            appInfo: { name: 'spaarke-card-test', version: '1.0.0' }, appCapabilities: {}, protocolVersion: '2026-01-26',
          }).then(result => {
            put('state', 'connected to ' + (result?.hostInfo?.name ?? 'the host'));
            post({ method: 'ui/notifications/initialized', params: {} });
            ask.disabled = false;
            size();
          }, error => put('state', 'failed: ' + error.message));
        })();
        </script></body></html>
        """;
}
