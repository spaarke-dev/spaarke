# Host file spikes (a), (b), (d): answers and live checks

> Task 001 · 2026-12-12 · desk research only (no deploy, no upload, no code). Spike (e) is task 002.
> Confidence scale: **confirmed** (observed live) · **documented** (Microsoft or ASP.NET docs say so) · **inferred** (reasoned from documented facts or repo code) · **unknown** (no source either way; a live check answers it).
> Live checks use synthetic files only and log no file names or content (ADR-015). Copilot uploads and admin-portal steps follow `.claude/constraints/copilot-tenant.md` R1–R8.

## Live results, 2026-12-30 (DEV build 112, owner's account, built-in browser)

**(a) Chat passes a file to a tool: NO, as expected.** 05:37Z: attached a 36,993-byte .docx in Copilot Chat and asked for a matter from it. The permission prompt lists the arguments of `spaarke_create_record`: `recordType`, `fields`, `idempotencyKey`, and no `files`. Copilot had read the document itself and put its details in `fields` (title, description, type, practice area). Cancelled at the prompt, so no draft and no record. Consequence for users: in Chat a document can still inform the form, but the file is not saved with the record; the user guide now says so. The Cowork control is the create runs of 2026-12-24 to 2026-12-29, where the files arrived and were saved.

**(b) File picker inside a widget: NOT TESTED; dropped for v1.** The frame settings were read on a rendered record card (MAT-000130):

| Host | `sandbox` on the outer widget iframe | `allow` |
|---|---|---|
| Chat | `allow-forms allow-scripts allow-modals allow-same-origin` | `camera; microphone; geolocation; clipboard-write` |
| Cowork | `allow-scripts allow-same-origin` | none |

Only the outer iframe could be read; frames nested inside it are cross-origin. Whether the chooser opens needs a person with DevTools in that frame, because browser automation can neither add an input there nor see the operating system's file window. Nothing in v1 depends on it: files are attached in the Copilot message box and no Spaarke widget draws a file input. Run the check below first if a later version wants a file button in a widget. Cowork has no `allow-forms`, so a form submit in a widget would be blocked there.

## Summary

| Spike | Answer | Confidence | Live check |
|---|---|---|---|
| (a) Chat passes a `contentEncoding: base64` file to a tool? | **No documented channel.** Only Cowork documents it. Chat's bridge marks `uploadFile` and `_meta["openai/fileParams"]` unsupported. Expect "no"; text-only pre-fill in Chat stands (Q9). | documented (Cowork yes) / unknown (Chat) | **039**. Needs the 039 build: no deployed tool has a file parameter before task 024 |
| (b) Plain file input / picker inside an MCP App widget? | **Not documented in either host.** No file API exists (`uploadFile` unsupported). The iframe never gets user credentials, so bytes could only leave through a widget `tools/call` proxy whose size limit is undocumented. Whether the chooser opens at all is unknown. | documented (no file API) / unknown (picker) | **019**, no code: a DevTools probe in an already-rendered widget |
| (d) Largest request; which limit binds; what the user sees on 413 | Cowork allows 150 MiB per call (documented). The App Service front end documents no body limit. The BFF is on Linux, so IIS/ANCM does not apply. Kestrel's global 30,000,000-byte default is overridden by the route's `RequestSizeLimit` metadata. **Today the binding limit is `McpEndpoints.MaxRequestBodyBytes` (256 KiB). After task 020 it is still the route limit**, and that holds only if 020 sizes it correctly (see the sizing warning). What the user sees on a 413 is undocumented. | documented / inferred / unknown (413 UX, front end) | **039**, after 020 |

**Escalation triggers: none fired.**
- Nothing found limits a request below about 42 MB except our own route constant.
- Cowork's `contentEncoding: base64` contract is current. It was re-read on 2026-12-12, and the page still says "continues to work".

## (a) Does Copilot Chat pass a `contentEncoding: base64` file parameter to an MCP tool?

**Answer.**
- **Cowork: yes, documented.**
  - A string property with `contentEncoding: base64`, or an array of such strings, is a file input.
  - Cowork shows the model a `direct_attachment_file_paths` array.
  - It base64-encodes the workspace file *before* calling the server, so the bytes never enter model context.
  - Limits: 8 files per call; 150 MiB per file and 150 MiB in total per call; 1 array file parameter per tool; nesting depth 4. No `$ref` is followed.
  - A file parameter nested in an object or an array of objects is rewritten in place. This fits the spec's `files[{name, content}]` shape (FR-01).
- **Copilot Chat: nothing documented.**
  - The Chat MCP Apps capability table marks `window.openai.uploadFile` ❌ and `_meta["openai/fileParams"]` ❌.
  - No Learn page describes Chat replacing a file parameter with attachment bytes.
  - A Microsoft Q&A answer about declarative agents says only an opaque file reference reaches the agent, never content (community answer, not product docs).
  - Expected outcome: Chat either omits `files` or has the model paste text or base64 itself. Cowork's page warns that pasting base64 "appears to work on small test files and fails on real ones".

**Confidence.** Cowork: **documented**. Chat: **unknown** (no documentation either way), with "no" expected.

**Sources.**
- https://learn.microsoft.com/en-us/copilot/cowork/cowork-plugin-development#accept-files-from-the-cowork-workspace (re-fetched 2026-12-12: declaration, `direct_attachment_file_paths`, nesting, limits table, the "predates MCP File Uploads WG … continues to work" note, the `copilot-cowork/1.0` User-Agent)
- `knowledge/mcp-apps/docs/plugin-mcp-apps.md:152` (`uploadFile` ❌) and `:185` (`openai/fileParams` ❌). Source page https://learn.microsoft.com/en-us/plugins/plugin-mcp-apps, fetched 2026-12-11, last updated 2026-11-16
- https://learn.microsoft.com/answers/a/2064147 (declarative agent gets a file reference, not content; community answer)
- `projects/spaarkeai-mcp-bff-api-r3/design.md:126-134` (§2.5, accelerator-r1 #3257)

**Design notes for task 024 (from the same Cowork page).**
- Declare `files[].content` inline, with no `$ref` and at depth ≤ 4. Add a contract test that reads `tools/list` and checks `contentEncoding: "base64"` sits inline on that property. A schema generator that emits `$ref` would make Cowork send a *path string* instead of bytes.
- Allow only one array file parameter per tool.
- The model fills `name` itself. It is not supplied by Cowork.

**Live check — task 039 (needs the 039 build: `spaarke_create_record` with `files`, task 024).**
- **Host:** Copilot Chat on the web (`https://m365.cloud.microsoft/chat`), with Spaarke MCP selected as a source and `-developer on` typed first. A licensed non-admin runs it.
- **Synthetic file:** a generated PDF of known exact size, about 200 KB, with neutral text such as "Synthetic test matter, Acme v Example". Record its byte size before the test.
- **Action:** attach the file in the composer, then prompt: "Create a matter in Spaarke from the attached file."
- **Observe:**
  1. The developer-mode debug card, Actions section: was `spaarke_create_record` called, and does the request contain `files`? Note what it carries: a base64 string, a path, extracted text or nothing.
  2. Dev App Insights (`spe-insights-dev-67e2xz`): the tool's log line (tool name, reason code, file count, decoded sizes, correlation id).
- **Pass/fail rule:**
  - **YES (byte-faithful):** file count = 1, decoded size = the known size, and no `record.file_invalid` or type error. Update the Chat user guidance; the owner decides whether Chat gets file pre-fill.
  - **NO (expected):** `files` is absent or empty, and a text-only draft is staged. Q9 stands.
  - **FABRICATED:** `files` is present but gets `record.file_invalid` / `record.file_type_not_allowed`, or the decoded size ≠ the known size. File a defer issue to tell the model in the tool description not to paste content.
- **Control (same session):** repeat in Cowork on the web with the same file and prompt. Cowork must give YES. If Cowork gives NO, the Create-with-file path has no host: STOP and escalate (task 001 trigger 2).

## (b) Does a plain file input / picker work inside an MCP App widget iframe?

**Answer.**
- **No file API in either host (documented).**
  - Chat: `uploadFile` ❌ and `getFileDownloadUrl` ❌.
  - Cowork's MCP Apps guide lists no file capability. It points file input to `contentEncoding: base64` tool parameters instead ("you don't need a widget").
- **Sandbox facts (documented).**
  - Widgets render in a sandboxed, cross-origin iframe on a per-server origin.
  - User credentials are never exposed to the iframe. Cowork brokers widget-to-server traffic.
  - Only `resources/read` and `tools/call` reach the server. Cowork rate-limits widget calls to 60 per minute per conversation.
  - `_meta.ui.permissions` honours only `camera`, `microphone`, `geolocation` and `clipboardWrite`, mapped to `allow=`. These are not sandbox tokens.
  - SEP-1865 requires `allow-scripts` and `allow-same-origin` on the sandbox. It says nothing about file inputs, file pickers or the size of a proxied `tools/call`.
  - Cowork widgets render only in web Cowork, not on mobile.
- **Consequence (inferred).**
  - Even if `<input type="file">` opens a chooser, the widget cannot POST to the BFF: it has no token, and the BFF requires auth on every route.
  - The only path for the bytes is `app.callServerTool` to an app-only tool with a base64 argument, through a host proxy whose payload cap is **undocumented**.
  - Nothing in v1 depends on this. Chat file upload is out of scope (project CLAUDE.md §1).
- **Whether the chooser opens: unknown.**
  - HTML sandboxing has no flag that blocks file selection (`allow-forms` gates form *submission*). So the chooser opening is plausible, but no Microsoft source says so. This is **inferred, not documented**.

**Confidence.** No file API: **documented**. Picker opens: **unknown** (plausible). Bytes reach the server through the proxy: **unknown** (untested; not needed for v1).

**Sources.**
- https://learn.microsoft.com/en-us/copilot/cowork/mcp-apps-support (fetched 2026-12-12: sandbox and security model, widget-to-server methods, 60/min, permissions allow-list, web-only rendering, 64 KiB inline result)
- `knowledge/mcp-apps/docs/plugin-mcp-apps.md:152-153` (Chat `uploadFile` / `getFileDownloadUrl` ❌), `:205` (`_meta.ui.permissions` ❌ in Chat)
- https://github.com/modelcontextprotocol/ext-apps/blob/main/specification/2026-01-26/apps.mdx (sandbox "MUST have `allow-scripts`, `allow-same-origin`"; no file-input text)
- Repo: no existing widget draws a local file input. `src/client/widgets/spaarke-email-compose/src/App.tsx:7` hides "local files", so the probe below uses DevTools rather than widget code.

**Live check — task 019 (no new tool or code).**
- **Hosts:** Copilot Chat on the web and Cowork on the web (Edge or Chrome on desktop), as a licensed non-admin.
- **Widget:** any widget 019 renders. The Phase 0 record card (`spaarke-record-card` via `spaarke_show_record`) is preferred; the decisions widget (`spaarke_show_decisions`) is the fallback.
- **Synthetic file:** a generated file of known size, about 1 MB, with neutral content. Record the size.
- **Action:**
  1. With the widget rendered, open DevTools › Elements. Find the widget iframe chain (origin `*.widget-renderer.usercontent.microsoft.com` in Chat). Record the `sandbox` and `allow` attribute values of each iframe in the chain.
  2. In the Console, set the context drop-down to the widget frame and paste:
     ```js
     const i = Object.assign(document.createElement('input'), { type: 'file' });
     i.style.cssText = 'position:fixed;top:4px;left:4px;z-index:99999';
     i.onchange = async () => console.log('spike-b', i.files.length, i.files[0]?.size, (await i.files[0]?.arrayBuffer())?.byteLength);
     document.body.appendChild(i);
     ```
     The snippet logs counts and sizes only, never the file name.
  3. **Click the input with the mouse.** A file chooser needs a real user gesture, so `i.click()` from the console is not a valid test.
- **Observe:** does the OS file chooser open? After choosing the file, does the console print `spike-b 1 <size> <size>`? Note any console error, for example "Not allowed to show a file chooser" or a sandbox message.
- **Pass/fail rule (per host):**
  - **PASS:** the chooser opens and both sizes equal the known size. The browser side works; only the server channel (proxy cap) stays unknown.
  - **FAIL:** no chooser, or an error.
  - Record the sandbox/allow tokens in either case. Teams desktop and the Copilot desktop app (WebView2) are not covered by this check: record "not tested".
- **Not run in v1:** pushing the bytes through `app.callServerTool`. That needs an app-only tool with a file argument (out of scope). If the owner later wants Chat file upload, measure the proxy cap then.

## (d) Largest MCP request; which limit binds first; what the user sees on 413

### Limits on the path, in order

| # | Layer | Limit | Applies to the BFF? | Confidence | Source |
|---|---|---|---|---|---|
| 1 | Copilot Chat | No file channel to a tool (spike a). The model cannot emit ~40 MB of arguments | n/a for large requests | documented (no channel) / inferred | plugin-mcp-apps (above) |
| 2 | Cowork | 8 files; 150 MiB per file and per call. Over the cap, "fails with a tool error and never reaches your server". Base64 adds about ⅓ and is sent in the JSON-RPC body | Yes; far above 30 MiB | documented | cowork-plugin-development#accept-files-from-the-cowork-workspace |
| 2b | Cowork | Response time < 30 s per tool call (upload + tool) | Yes; FR-01(e) | documented | same page, Requirements table |
| 3 | App Service front end (Linux) | **No documented request-body limit.** No `siteConfig` body-size setting found on Learn. Community Q&A reports of 413 at ~30 MiB involve IIS/nginx stacks and are unverified | Yes | unknown | https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits (no body limit listed); https://learn.microsoft.com/en-us/answers/questions/1662094/azure-app-service-request-size-limit (unresolved) |
| 4 | Azure Front Door / App Gateway WAF | None in front: the connector calls `https://spaarke-bff-dev.azurewebsites.net/mcp/legal-operations` directly. No Front Door or App Gateway exists in `infrastructure/` | No | inferred (repo) | `docs/guides/SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md:37`; grep of `infrastructure/` |
| 5 | IIS `maxAllowedContentLength` / ANCM `IISServerOptions` | 30,000,000 bytes; IIS refuses with 404.13 before the app, and `RequestSizeLimit` cannot bypass it | **No.** Dev is Linux: `spaarke-bff-dev` (Linux, P1v3). The infra default is Linux. *If a customer stamp is ever Windows, this binds first at 28.6 MiB.* | documented (limit) / inferred (N/A) | https://learn.microsoft.com/aspnet/core/mvc/models/file-uploads#server-and-app-configuration; `docs/architecture/auth-azure-resources.md:133`; `infrastructure/bicep/modules/app-service.bicep:107`; `infrastructure/bicep/modules/app-service-plan.bicep:16` |
| 6 | Kestrel global `MaxRequestBodySize` | Default 30,000,000 bytes (~28.6 MiB). The BFF sets no global value (no `ConfigureKestrel` in `src/server/api/Sprk.Bff.Api`). **Endpoint `IRequestSizeLimitMetadata` (our `RequestSizeLimitAttribute`) takes precedence over the server default** | Overridden by #8 | documented | https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/options#maximum-request-body-size; https://learn.microsoft.com/aspnet/core/fundamentals/middleware/request-decompression#request-size-limits (precedence list) |
| 7 | MCP C# SDK 2.3.1 (`ModelContextProtocol.AspNetCore`) | No message-size limit found: no size-limit identifiers in the 2.3.1 assemblies | — | inferred | `~/.nuget/packages/modelcontextprotocol.{aspnetcore,core}/2.3.1` scan |
| 8 | `McpEndpoints.MaxRequestBodyBytes` | **256 KiB today**, applied as `RequestSizeLimitAttribute` metadata. Over the limit → Kestrel 413, and the tool never runs | **Binds first today**, and stays the binding limit after task 020 if sized as below | confirmed in-process (contract test) | `src/server/api/Sprk.Bff.Api/Api/Mcp/McpEndpoints.cs:44`, `:75`; `tests/integration/contract/Api/Mcp/McpHostContractTests.cs:128-146` |

**Which limit binds first.**
- **Today:** #8 at 256 KiB. Any file over about 190 KB decoded is refused with 413.
- **After task 020:** #8 is still the binding limit, by design. Cowork (150 MiB) is far above it. Kestrel's 30,000,000 default is overridden by the endpoint metadata. IIS does not apply.
- **Remaining unknown:** the App Service front end (#3), which only the 039 live check settles.
- **Escalation:** documentation shows no limit below about 42 MB except our own constant, so the trigger does not fire. If the 039 live check finds an upstream refusal at or below the encoded size of 30 MiB, STOP and escalate (task 001 trigger 1).

**Sizing warning for task 020 (inferred; affects FR-17's value).**
- "30 MB" in this project means **30 MiB**: the wizard's per-file cap is `10 * 1024 * 1024` (`src/client/shared/Spaarke.UI.Components/src/components/CreateMatterWizard/FileUploadZone.tsx:35`).
- 30 MiB decoded = 31,457,280 bytes, which is **41,943,040 bytes of base64** before the JSON envelope, field names and padding.
- A limit of exactly 42,000,000 bytes leaves about 57 KB of headroom.
- It is unknown how Cowork's JSON serializer escapes base64. A serializer that escapes `+` as `+`, as System.Text.Json's default encoder does, adds about 3.3 MB. One that also escapes `/` as `\/` adds about 0.7 MB more, so the body is about 46 MB.
- **Recommendation:** set the route limit to **at least 48 MiB (50,331,648 bytes)** until 039 measures the real request size. Requests between 30 MiB decoded and the route limit then get the friendly `record.files_too_large` `isError` (FR-02), and only grossly oversized sets hit the bare 413.
- 020's existing test pins `256 * 1024` (`McpHostContractTests.cs:131`) and must change with the constant.

**What the user sees on a 413: unknown.**
- Kestrel answers 413 before the tool runs, so there is no `isError` result and no reason code (FR-17(b) accepts this).
- Neither Chat nor Cowork documents how it presents an HTTP 413 from an MCP server.
- In Chat, developer mode's debug card shows the action's HTTP status and response (https://learn.microsoft.com/plugins/debugging-agents-copilot-studio#use-developer-mode-in-copilot). Chat cannot send such a request anyway.
- Cowork's own over-cap failure (>150 MiB) is "a tool error". Our 413 presentation is unrecorded; the live check captures it verbatim.

**Live check — task 039 (after task 020 raises the limit; dev BFF; owner's go per SHA through uac-r2).**
- **0. Read-only preconditions:**
  - `az webapp show -g rg-spaarke-dev -n spaarke-bff-dev --query "{kind:kind,reserved:reserved}"` and `az webapp config show -g rg-spaarke-dev -n spaarke-bff-dev --query linuxFxVersion` → Linux, `DOTNETCORE|10.0`, so IIS/ANCM is N/A.
  - The connector URL host is `*.azurewebsites.net`, so there is no Front Door or WAF.
  - Note the deployed `MaxRequestBodyBytes` value.
- **Synthetic files:** generated `.pdf`/`.docx` files padded with incompressible filler to exact sizes, with neutral content. Record each size.
- **Host:** Cowork on the web, a licensed non-admin, Spaarke plugin installed per the runbook. Prompt: "Create a matter in Spaarke from these files."
- **Step 1 — full allowance:** 3 files of 10 MiB − 1 KiB each (just under 30 MiB in total).
  - Observe:
    - Cowork's confirmation and then the widget.
    - App Insights `requests` for POST `/mcp/legal-operations`: `resultCode` and `duration`.
    - The tool log line (file count 3, decoded total = the known sum, reason code none).
    - If App Service HTTP logs are on, `AppServiceHTTPLogs.CsBytes` for that request, which gives the **real encoded size** and settles the escaping question.
    - `MemoryWorkingSet` peak on the plan.
  - **PASS:** 200, the draft is staged with 3 files, the call takes < 30 s, and the widget opens.
  - **FAIL → escalate** (trigger 1): any refusal not explained by our route constant.
- **Step 2 — over the 30 MiB total, under the route limit:** step 1's set plus a 4th file of about 300 KB.
  - **PASS:** `isError` `record.files_too_large`, the user sees the limit text, and nothing is staged.
- **Step 3 — over the route limit:** 5 files of 10 MiB − 1 KiB each (about 50 MiB decoded, about 67 MiB encoded; under Cowork's 150 MiB).
  - Observe:
    - An App Insights `requests` row with `resultCode` 413 and no tool log line. This proves the 413 came from Kestrel at our route limit.
    - **Screenshot what Cowork shows the user** and record it verbatim in this file.
  - **PASS:** a 413 row and no tool execution.
  - **FAIL:** no row reaches App Insights. Something upstream refused, so record the status Cowork shows.
  - **Escalate** only if the upstream refusal happens at a size ≤ step 1.
- **Sampling caveat:** App Insights samples 25–33 % of rows (runbook Verification 2). Repeat a step if its row is missing; the Cowork result is the primary evidence.
- **RESULT 2026-12-31 (DEV build 118), step 3:** 5 files, 49,986,870 bytes. Our server answered 413 in 32 ms (one `requests` row, no tool line). Cowork shows the step as "Using Spaarke MCP, Failed" and the model reads it as a **502**: "The 502 looks like a size problem: the payload is about 50MB against a 30MB limit." It then offered to send the first three files under a new key (declined). Final answer: "All five files at once: Spaarke takes up to five files, but each must be under 10 MB and together they can't go over 30 MB. [...] When I sent all five, the Spaarke service failed with a server error. The size limit is the likely cause." Nothing was staged. So the host hides the 413 status, but the limits in the tool description give the user the right reason.
- **Chat:** not run for (d). Chat has no file channel (spike a), so a large Chat request cannot occur.

## Related risks seen (not spike answers; for the main session)

- **Memory per request (inferred).** The SDK deserializes the whole JSON-RPC body: about 42 MB UTF-8, then about 84 MB as UTF-16 strings, plus about 31 MB decoded. Expect a peak of roughly 150+ MB per full-allowance call on a P1v3 plan. Step 1 records `MemoryWorkingSet`.
- **30 MiB draft values in `ITenantCache` (Redis).** Large values affect the < 30 s bar (FR-01(e)) and Redis latency. Worth a look in task 023/024 design review.
