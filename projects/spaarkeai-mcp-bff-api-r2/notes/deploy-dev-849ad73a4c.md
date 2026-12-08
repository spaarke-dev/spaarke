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

## Matter summary script (owner "Yes, run it", 2026-12-01)

`Set-MatterSummaryCapability.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -NarrateSystemPromptFile infra/dataverse/actions/sum-matter-narrate-v1.prompt.json`, after a `-WhatIf` run:
- [a] SUM-MATTER@v1 (d5d9887e-e7ec-f111-84ea-002248359bb2): no change.
- [b] SUM-MATTER-NARRATE@v1 (4f9cdb7a-e7ec-f111-84ea-7ced8dda31f8): PATCHED `sprk_systemprompt`.
- [c] Binding 05618e5d-ab79-f111-ab0e-7ced8ddc4cc6 (chat-summarize / matter-summary): PATCHED from SUM-CHAT@v1 (eeb05bfd-…) to SUM-MATTER@v1, name "Summarize the current matter", new tool description.
- A second `-WhatIf` run reports no change on all three.

`Export-AiContent.ps1` (read-only) then ran. Committed: only the two SUM-MATTER action rows and the Binding change. Left out: a new dev action `agreement-edit-plan` (22172ab1-82ea-f111-84ea-00224820fd20), which belongs to another project's seed (`infra/dataverse/actions/agreement-edit-plan.action.json` on master). Its owner's next export brings it in. Provisioning AI seeder tests: 32/32.

## Still open (need a signed-in test user, or an owner go)

- **019:** runbook E1 (uninstall and delete both "Spaarke AI" Registry rows) is not confirmed (decisions.md #5). Authenticated POST /api/agent/message → 404. Console smoke: worklist, Daily Briefing, a playbook run, an event list.
- **029:** one call per Phase 1 tool returns isError false; Decisions widget renders in Copilot Chat; `notes/routing-eval-A.md`.
- **039:** each Phase 2 tool once; `spaarke_run_playbook` start then status to completion; `spaarke_get_matter_summary` twice (start, then cached ≤ 3 s), after the matter-summary script re-run below; briefing and search widgets render in Copilot Chat; FR-13 restart check only with the owner's restart go; `notes/routing-eval-B.md`.
- **After r2 is live (owner go each):** ~~matter summary script re-run~~ and ~~AI content export~~ (done, above); deploy MatterHeader 1.0.23 and RecordHeader 1.1.14; 012 live check.

## Follow-on deploy

uac-r2 then deployed **a49c4c75aa** (owner go) = 849ad73a4c + master 0478529063 (#3513); probe unchanged. Rollback: 849ad73a4c, which passed its gate at 23:35Z. a49c4c75aa: live 00:01:57Z, **GATE PASS** at 00:42Z (72 requests, 0 external errors, DLL match, 28 MCP tools). The probe stays until the owner says remove.

Then **641fa7e5b2** (owner go) = a49c4c75aa + the theme merge (#3516); no server code change; the embedded decisions and briefing widgets are rebuilt on the theme shared lib; probe unchanged. Live 01:19:30Z, **GATE PASS** 01:51Z (0 5xx, 0 external errors, 0 exceptions, DLL match). Rollback: a49c4c75aa.

Then **2fe93e583f** (owner go) = 641fa7e5b2 + #3523 (master 3e619c5ed0); spike and probe unchanged. Live 02:19:11Z, **GATE PASS** 02:54Z (44 requests; the only 5xx was uac-r2's own catalog smoke; 0 exceptions; DLL match; 28 MCP tools; the assigned-access reconciliation error is known #3391). Rollback: 641fa7e5b2.

## Header PCFs (held, 2026-12-02)

Owner said "Yes, deploy both" for MatterHeader 1.0.23 / RecordHeader 1.1.14, but dev already reports those numbers (installed 05:16Z/05:17Z 2026-12-01 by mda-darkmode-theme-r3 batch B), built on the theme branch WITHOUT r2's 032d envelope change (03d41d80c5). r2's own 1.0.23/1.1.14 lacks the theme work, so deploying it would regress dark mode on dev. Master now has MatterHeader 1.0.24 / RecordHeader 1.1.15 (after #3516), which carry both. Nothing deployed; asked the owner whether to deploy master's 1.0.24 / 1.1.15 instead.

**Deployed 2026-12-02 (owner "Yes deploy").** Source: a fresh worktree of master 3e619c5ed0. Shared libs (Spaarke.Auth, Spaarke.UI.Components via `prebuild:prod`) built first; `Invoke-PcfBuildProd.ps1` PASS for both. The fresh bundles equal master's committed Solution copies apart from line endings. Packed with each `pack.ps1`, imported with `Import-SolutionScoped.ps1` (scoped publish, no tenant-wide publish).

| Control | Solution version on dev | Import job | Published bundle |
|---|---|---|---|
| MatterHeader | MatterHeaderPcf 1.0.24.0 (02:18:09Z) | progress 100 | `cc_Spaarke.Records.MatterHeader/bundle.js` 69,180 bytes, envelope-aware |
| RecordHeader | RecordHeaderPcf 1.1.15.0 (02:18:57Z) | progress 100 | `cc_Spaarke.Records.RecordHeader/bundle.js` 124,574 bytes, envelope-aware |

Both carry r2's 032d envelope parsing and the theme project's dark-mode work. Next: the 012 live check (a matter card's AI summary shows the TL;DR and narrative, not raw JSON), which needs a signed-in user.

Then **32928f2e2d** (owner go, in uac-r2's session) = 2fe93e583f + master 1d22ef7b7d (#3518, #3525, #3527 docs); spike and probe unchanged; #3496's fix (727c73301d) not in it. Live 05:56:57Z, **GATE PASS** 06:34Z (45 requests; the only 5xx was uac-r2's catalog smoke; 4 BadImageFormatException = known #2549 burst; 0 external callers; DLL match; 28 MCP tools). Rollback: 2fe93e583f.
