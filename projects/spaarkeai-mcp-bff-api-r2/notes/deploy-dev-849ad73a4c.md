# Dev BFF deploy of 849ad73a4c (r2 on master) — 2026-12-01

One deploy carries Phases 0–2 (tasks 019, 029, 039 planned three). This note is the record those tasks' acceptance criteria point at; each task closes only when its own remaining checks below are done.

| Field | Value |
|---|---|
| Deployed SHA | 849ad73a4c (branch `spike/spe-file-probe-on-999b06`) = 999b061224 (master 07f33964d4, PR #3259, + specialist spike `spike/specialist-agents-phase0`) + the SPE file probe (#3257) |
| Owner go | "Go 849ad73a4c", given in uac-r2's session; relayed by uac-r2 (BEFORE message, ~22:52Z) |
| Deployed by | uac-r2, `bff-deploy` skill, worktree wtdep47; live ~23:03Z on spaarke-bff-dev |
| Rollback SHA | f796f0f763 |
| Publish size | r2 vs master 2e81b4f844: −256,968 bytes (186 vs 194 files; the 8 removed are Agents SDK / AdaptiveCards dlls). Far under 60 MB. |
| Not in this build | #3513 |

## Checks

uac-r2 (post-deploy, 23:03Z): deployed hashes match the build; `/healthz` 200; MCP `initialize` 200; `tools/list` returns 28 tools, including `spaarke_search_documents` and `SpaarkeMCP_spike_return_file`; decisions widget sha = dist. Gate watch to ~23:35Z.

mcp-r2 (anonymous probes, after LIVE):

| Request | Result | Expected |
|---|---|---|
| GET /healthz | 200 | 200 |
| GET /ping | 200 | 200 |
| POST /api/agent/message, no token | 401 | 401 (fallback auth before routing; the authenticated 404 is a separate check) |
| POST /mcp/legal-operations, no token | 401, `WWW-Authenticate: Bearer` | 401 |
| GET /api/ai/playbooks/runs/{id}, no token | 401 | 401 |

## Still open (need a signed-in test user, or an owner go)

- **019:** runbook E1 (uninstall and delete both "Spaarke AI" Registry rows) is not confirmed (decisions.md #5). Authenticated POST /api/agent/message → 404. Console smoke: worklist, Daily Briefing, a playbook run, an event list.
- **029:** one call per Phase 1 tool returns isError false; Decisions widget renders in Copilot Chat; `notes/routing-eval-A.md`.
- **039:** each Phase 2 tool once; `spaarke_run_playbook` start then status to completion; `spaarke_get_matter_summary` twice (start, then cached ≤ 3 s), after the matter-summary script re-run below; briefing and search widgets render in Copilot Chat; FR-13 restart check only with the owner's restart go; `notes/routing-eval-B.md`.
- **After r2 is live (owner go each):** re-run `scripts/dataverse/Set-MatterSummaryCapability.ps1 -NarrateSystemPromptFile infra/dataverse/actions/sum-matter-narrate-v1.prompt.json`, then `Export-AiContent.ps1` and commit; deploy MatterHeader 1.0.23 and RecordHeader 1.1.14; 012 live check.
