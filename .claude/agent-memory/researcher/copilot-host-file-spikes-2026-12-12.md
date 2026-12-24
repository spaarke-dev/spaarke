---
name: copilot-host-file-spikes-2026-12-12
description: Copilot Chat vs Cowork base64 file params, file picker in MCP App widgets, and the MCP request-size chain (Cowork 150 MiB, App Service Linux, Kestrel, route limit, 413 UX)
metadata:
  type: reference
---

## 2026-12-12: Host file spikes (mcp-r3 task 001: a, b, d)

**Question**: Does Chat pass `contentEncoding: base64` files to MCP tools? Does a file picker work in an MCP App widget? Which limit binds a ~42 MB MCP request, and what does the user see on a 413?

**Findings**:
- **Cowork base64 files (documented; re-read 2026-12-12):**
  - The model sees `direct_attachment_file_paths`. Cowork swaps paths for base64 before the call.
  - Nested file params are rewritten in place (depth ≤ 4, no `$ref`); 1 array file param per tool.
  - Limits: 8 files, 150 MiB per file and per call. Over the cap is a tool error that never reaches the server.
  - Requests carry User-Agent `copilot-cowork/1.0`.
- **Chat:** no documented file channel (`uploadFile` ❌, `openai/fileParams` ❌).
- **Widgets:** no file API in either host. The iframe gets no credentials; only `tools/call` and `resources/read` reach the server (60/min in Cowork). The picker itself is undocumented (live DevTools probe designed).
- **Size chain:**
  - The BFF is on Linux, so IIS 30,000,000 is N/A.
  - Kestrel's global 30,000,000 default is overridden by endpoint `IRequestSizeLimitMetadata`.
  - The App Service front end documents no body limit.
  - The binding limit = `McpEndpoints.MaxRequestBodyBytes`.
- **Sizing:** 30 MiB decoded = 41,943,040 base64 bytes. JSON escaping of `+` could add about 3–4 MB, so I recommended ≥ 48 MiB.
- **413 presentation:** undocumented in both hosts.

**Sources**:
- https://learn.microsoft.com/en-us/copilot/cowork/cowork-plugin-development#accept-files-from-the-cowork-workspace
- https://learn.microsoft.com/en-us/copilot/cowork/mcp-apps-support
- knowledge/mcp-apps/docs/plugin-mcp-apps.md (bridge table)
- https://learn.microsoft.com/aspnet/core/fundamentals/middleware/request-decompression#request-size-limits (precedence)
- https://learn.microsoft.com/aspnet/core/mvc/models/file-uploads#server-and-app-configuration
- Output: projects/spaarkeai-mcp-bff-api-r3/notes/spikes/host-file-spikes.md

**Open questions**:
- The App Service Linux front-end body cap, if any.
- The Cowork JSON escaping of base64 (the real Content-Length).
- What Cowork shows on a 413.
- Whether `<input type=file>` opens in the widget sandbox.
- The host proxy cap for widget `tools/call`.

All are live checks in mcp-r3 019/039.
