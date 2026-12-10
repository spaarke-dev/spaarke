# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-10 ~02:50Z (uac-r2; candidate 73 LIVE; #4025 merge approved after CI).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work. |
| **Live** | Dev BFF **98b63bd83c (candidate 73 = 72 + rules-engine 1cf9e2560e)**, started 2026-12-10 02:22:18Z, GATE PASS. Rollback 0830dc898e (C:/wtdep72). Live carries the specialist spike (not on master) and the rules engine (not on master): every candidate = live + master. |
| **#4025** | PR (C:/wtpj, branch fix/processingjob-addin-user-write, head 84a3513c9f with master merged in). **Owner said "Yes, after CI" (merge).** Waiting on CI; check the Tier 2 annotations, then `gh pr merge 4025 --merge`. After the merge: the processing-job role apply on dev needs a SEPARATE owner go (`scripts/Remove-ProcessingJobEndUserWritePrivileges.ps1` dry run, -Apply, -Verify). Tell rules-engine (who lands second deletes the 4 "OPEN, NOT RULED" entries), onboarding (K3) and provisioning-r1 (ACME). |
| **#4013** | APPLIED on dev (00:56Z) and on ACME (provisioning-r1, 01:59Z). The dev -Verify fully PASSES with #4025's accessmode-3 script change. |
| **Candidate 74 (next)** | live 98b63bd83c + master a575733be4: #3999 bff-performance, #4028 Identity.Web 4.16.1 (gate accepted), #4026, #4029, #4027, #4031 (+ #4025 if merged first). The #3999 access review (Opus) is RUNNING. Then the owner's build go, then the deploy go. The gate adds CommunicationPostSend/RagIndexing success and dead-letter counts, 401s, and OBO/MI dependency failures. |

## Gates in flight
- **IP 032:** F4 and F3 accepted. F1 (Person run with unresolved user skips the check, CreateTaskNodeExecutor:144) sent; waiting for the fix commit, then re-check that diff only. Storage: owner chose 1a now and 2b later; 032c comes for review under conditions (a)–(d).
- **IP 023:** the transactional-close ruling was sent (7 conditions; schema needs owner OK; two passes when built).
- **Rules-engine:** live in 73. The owner sets `Rules__Facts__SyntheticPortfolio__Enabled` and `..AllowedEnvironmentUrls__0` (not set yet). Smoke test runs on the owner's go in their session.
- **Data-onboarding 048:** accepted; the DEV column is live. Their BFF goes into a candidate when they ask.
- **Consolidation:** owns the RoutingConsumerTypeHealthCheck boot error (full text sent).
- **To file (cross-project K):** system playbook runs create tasks app-only on non-IP regardings with no caller check; ActionSeam.CreateTaskAsync has no check.

## Owner questions open
- #4025 merge: approved after CI (in progress).
- #3979 and #3973 merges; deleting the empty folders C:/wtrv036, C:/wtrv036c, C:/wtrv030b, C:/wtrv3980b, C:/wtrv402; C:/wtdep70 and C:/wtdep71 can go.

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents a9bd8869, mcp-r2 d05d2f6b, field-mapping b58f031d, word-add-in 62e28201, intake-r1 9e0e5cb3, ebilling 04b9d03a, consolidation eb6b8a72, bff-performance e7d45967, doc-twins 31d5d378, #3933 316c4206, rules-engine d24ab78c.
- **GATE only:** provisioning-r1 5ce4ec98.
- Gate script: scratchpad `gate-now.ps1 <startup time>` (heartbeat alias fixed). Find the startup time first ("Application started" trace).

## Leave alone
- the untracked 0-byte DirectMessageParticipantSharesTests.cs;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml.
