# Current Task State

> **Last Updated**: 2026-12-23
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target <= 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Deploys 019 / 039 / 049 to DEV (`/project-pipeline` Step 5), through PR [#4566](https://github.com/spaarke-dev/spaarke/pull/4566) |
| **Step** | All build tasks are done (001-003, 010-013, 020-030, 040-044). PR open; reviews requested 2026-12-23 (receipt confirmed in all four transcripts). Nothing is deployed. |
| **Status** | GitHub head 0f06529fd1 (#4397 merged; uac-r2 AGREE on it) fails Arch Tests and so Router: `Choice` in UpdateRecordTool matched a new Services/Ai type name. Fixed locally: 67dd07eef2 (one-word rename), then c4917f8c21 merges master 062ad7bfae (#4578, no conflicts). NOT pushed: the combined version is under test (task bi174mj52; logs c49-*.log in $TEMP/r3full-0f0652). |
| **Next Action** | (1) When c49-arch-routes and c49-mcp-records pass, push. Any new failure goes to uac-r2 first. (2) Send uac-r2 (`local_94feedd9-4df1-43b0-b64b-8f530ca3626a`) the head, the arch failure and the rename; it asked to see any other failure before the merge. (3) Order (release coordinator): whoever is ready first merges. If another PR lands before ours, run RouteAuthorizationGuardTests on the combination locally; if it passes and nothing conflicts, no new CI round. (4) Merge without asking on clean CI, Router pass included (owner rule 2026-12-23), pinned to the checked head; tell the owner and uac-r2 the merge commit. (5) Send the release coordinator (`local_3e41986c-c4c9-45e5-8384-395a824ad1c3`) the merge SHA and the DEV deploy request, with the deploy order (BFF before any rebuilt wizard bundle) and the DEV Redis sizing question (drafts up to about 42 MB, 4 h). (6) Live checks 019/039/049, then 080 and 090. |

### Reviews requested (answer: AGREE or changes, on the head read)

| Session | Part | Message |
|---|---|---|
| uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a` | access control, ported gates, 4 h cached values | abfeb056 |
| mcp-r2 `local_78d748ef-bf3a-4c12-8666-8435eaf67108` | AppOnlyTools, ledger, 48 MiB limit, widgets | 27162e5f |
| ai-consolidation-r1 `local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f` | pre-fill entry point and job | 7b194748 |
| field-mapping-r1 `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b` | shared create wizards | b6c34445 |

### Review answers
- mcp-r2: AGREE on 2ae95ce0c3. Settle #4242 (memory, concurrent large bodies) before any environment beyond DEV. Report the real 5-file/30 MB commit time (039). Test merge with contracts-r2 (47b2ac7756) conflicts in McpToolAuthorization.cs ModelCallableWrites and RouteAuthorizationGuardTests.Mcp.cs area list: keep both sides.
- field-mapping-r1: AGREE on c4f21ed40c. Deploy condition (now in the PR text): BFF live before any rebuilt wizard bundle.
- ai-consolidation-r1: CHANGES on 2ae95ce0c3, fixed locally (AI off = not configured). Send the new head to `local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f`; it re-checks that diff only. Its lock suggestion does not cover a redelivery with the same job id: say so. DEV checks: Console routes hold all uploads in memory (#4242); the widget stops polling at 55 s.
- uac-r2: CHANGES at 2ae95ce0c3; create half fixed (04685f186d), K3 accepted. The caller path, link rights, the port and the 4 h proposal cache are accepted (the cache on condition of fix 2). Commit and PR wording stays neutral: say what the code does now.
  - Fix 1 (done), `RecordUpdateService.ApplyAsync`: when the PATCH outcome is unknown (MayHaveLanded) or the PATCH throws, still run the after-write steps with CancellationToken.None, then return unknown or rethrow: `_restamp.AfterWriteAsync`, `_rootFiling.SecureAfterWriteAsync`, `AssignedAccessMaterializer.RunAfterWriteAsync`. Read 2026-12-23: all three work from the row's current state. Never PATCH again. Tests: status 0, 504 and a thrown PATCH, each with the row changed and unchanged. Chat path too if the frozen-bytes tests stay green; otherwise tell uac-r2 (it files privately, no public issue).
  - Fix 2 (done), `GetRecordDraftTool.RunAsync`: for Kind == Update, decide Read on the record as the caller (`RecordToolSupport.ResolveAsync` with `CallerRecordAccessProbe`, as `GetRecordCardTool`) before the body or file lookups; no Read = NotFound, cannot answer = Unavailable. Correct the GetRecordDraftTool text in `RouteAuthorizationGuardTests.Mcp.RecordsCreate.cs`. Test: Read lost after staging gives no record value.
  - Small (done): pass the caller's oid as grantorOid on the Copilot path (null today).
- CI at c4f21ed40c: 11 compile failures (harness in tests/integration/Shared, moved) and client lint (stale suppressions, pruned): fixed locally.
- The complete run must name every test project, and CI must be clean at the pushed head.

### Checks (2026-12-23)
- 20c90e683d: ArchTests 3,673 passed; MCP/record/email-document/writer-only tests 16,590 passed, 8 skipped; conformance passed; widgets 202 + 108 passed; size 43.61 to 43.78 MB; no vulnerable packages.
- ea2aef2ea2 fixes a Save whose Dataverse answer is lost (was "nothing was saved", now outcome unknown). On 2ae95ce0c3: 1,501 MCP/record tests and 312 guards passed; the full suites were not repeated.

### Deploy route (changed 2026-12-23)
- `docs/procedures/release-coordination.md`: only the release coordinator (`local_3e41986c-c4c9-45e5-8384-395a824ad1c3`) deploys DEV, and only from master. It does not need the owner's go for DEV. The older per-SHA goes for 412bcb7c7b and 7d1f79547d are superseded.

### After the deploys
- Live checks per POML 019/039/049: tool list, Copilot Chat and Cowork end to end, routing eval by hand, NFR-01 30 s with a 30 MB 5-file commit (039), 20-page pre-fill timing, #4242 memory. Ask whether DEV Redis is sized for drafts (up to ~42 MB each, 4 h).
- 080 docs (main session, touches `.claude/`; include 043's reason codes), then 090 wrap-up (fix project CLAUDE.md section 2: the `Mcp.Records.cs` ledger is now split into partials).

### Open
- Issues: #4242, #4250, #4251, #4258, #4270, #4272 (pre-fill re-runs and overwrites edits), #4273, #4274, #4275. gh `project` scope for Board #2.
- Gotcha: widgets compiling UIC sources must build in a clean checkout with only the widget's own npm install. Measure publish size in fresh worktrees with no widget pages built on either side.

## Blockers

Reviews, CI, and #4397 landing first.

---

## Quick Reference

- **Project**: spaarkeai-mcp-bff-api-r3 - `CLAUDE.md` - `tasks/TASK-INDEX.md`
