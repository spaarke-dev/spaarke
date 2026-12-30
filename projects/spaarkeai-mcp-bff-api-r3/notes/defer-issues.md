# Deferred work and found issues — spaarkeai-mcp-bff-api-r3

Each row has a GitHub issue (label `spaarkeai-mcp-bff-api-r3`).

| Date | Issue | What | Where it gets resolved |
|---|---|---|---|
| 2026-12-13 | [#4242](https://github.com/spaarke-dev/spaarke/issues/4242) | MCP route memory under concurrent 48 MiB requests (~250-420 MiB working set per call in-process; no concurrency cap). Not known whether a limit is needed. | **Limit merged 2026-12-30, PR 5025.** Measure at task 039 on DEV; add a limiter only if the numbers call for it (owner 2026-12-13) |
| 2026-12-13 | [#4249](https://github.com/spaarke-dev/spaarke/issues/4249) | UploadSessionManager.UploadSmallAsync logs file names (NFR-05 vs ADR-015) | Owner decision before 026/043 |
| 2026-12-13 | [#4250](https://github.com/spaarke-dev/spaarke/issues/4250) | DecideRouteRecordAsync folds probe faults into not-found; no other-tenant record-tool test | Later task / uac-r2 |
| 2026-12-13 | [#4251](https://github.com/spaarke-dev/spaarke/issues/4251) | MCP 413 still writes one framework Error line | Needs a RouteAuthorizationGuard ledger row (mcp-r2) |
| 2026-12-13 | [#4252](https://github.com/spaarke-dev/spaarke/issues/4252) | ProvisionProjectIdempotencyTests times out under full-suite load (not this project's code) | Owning project (external access) |
| #4258 | CreateEventWizard.tsx:346 `authFetch ?? fetch` global-fetch fallback (found by 028; same pattern 028 removed elsewhere) | 2026-12-13 | open — not reachable with real hosts; drop `?? fetch` + test |
| 2026-12-13 | [#4270](https://github.com/spaarke-dev/spaarke/issues/4270) | OBOEndpoints upload routes (~121, ~298, ~426) and request-URL telemetry still carry the file path; #4249 covered UploadSessionManager only | Owner decision: extend #4249 rule? |
| 2026-12-13 | [#4272](https://github.com/spaarke-dev/spaarke/issues/4272) | Returning to Enter Info re-runs pre-fill and overwrites edits (Console + Copilot) | **Fixed 2026-12-28, PR 4797 (with #4588).** Fix before 029 ships or confirm not reproducible |
| 2026-12-13 | [#4273](https://github.com/spaarke-dev/spaarke/issues/4273) | CreateMatterWizard code page passes unknown uploadService prop; solutions lack typecheck | Owning code-page team |
| 2026-12-13 | [#4274](https://github.com/spaarke-dev/spaarke/issues/4274) | CreateProjectWizard private hand-off fetch drops .eml | Shared-wizard owners |
| 2026-12-13 | [#4275](https://github.com/spaarke-dev/spaarke/issues/4275) | No UIC prop to hide the Secure Project toggle; widget refuses secure at Create instead | Shared-wizard owners; small opt-in prop |
| 2026-12-28 | [#4812](https://github.com/spaarke-dev/spaarke/issues/4812) | AI marks disappear after Back then Next in the create wizards (cosmetic; since PR 4797) | This project, small follow-up PR |
| 2026-12-30 | [#4961](https://github.com/spaarke-dev/spaarke/issues/4961) | Copilot create form: polling stops after one 429 (per-caller limit), so AI values can be lost; cause not known | **Fix merged 2026-12-30, PR 5029.** Try on DEV build 118, then close |
