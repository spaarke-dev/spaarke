# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every 2026-12-09 ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-09 ~23:50Z (uac-r2; candidate 71 LIVE; 72 built awaiting the deploy go; #4013 merged, not applied).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work. |
| **Live** | Dev BFF **0830dc898e (candidate 72)**, started 2026-12-10 00:26:02Z, GATE PASS. Rollback 5665e73d58 (C:/wtdep71). Live carries the specialist spike (19 files under Api/Mcp/LegalOperations/Spike, NOT on master): every candidate must be live + master, never a branch alone. |
| **Candidate 72** | BUILT **0830dc898e** (71 + master 27936c9f03) in C:/wtdep72: #4008 (restores dev Console intake submits, which get 400 until then), #4017 (mcp task tools), #4013 role files, #4014. Edge OK, build OK, CI basis OK. **Waiting on the owner's deploy go.** After the deploy: gate, then LIVE/GATE to the notice list plus #3933, intake-r1 (A1 re-run), mcp-r2 (tools/list). |
| **Candidate 73 (next)** | 72 + rules-engine branch `origin/work/spaarke-rules-engine-r1` 1c20f6b0b2. The access review is DONE (OK, with latent F1 on run rows; see decisions). Needs the owner's BUILD go and DEPLOY go here. The OWNER sets 2 app settings: `Rules__Facts__SyntheticPortfolio__Enabled`, `Rules__Facts__SyntheticPortfolio__AllowedEnvironmentUrls__0` (values in rules-engine's request). Keep `Rules__Facts__IpAdapterEnabled` unset. LIVE/GATE to rules-engine. |
| **#4013** | MERGED 3e0339c3e3. NOT applied. Next: ask the owner for the dev apply go, then `scripts/Remove-AppOnlyAiTableEndUserPrivileges.ps1` (dry run, `-Apply`, `-Verify`) from a master checkout. Then notify specialist-legal-agents (021 waits), consolidation (031 waits) and provisioning-r1 (ACME steps). |

## Gates in flight
- **data-onboarding 048:** my F1 ruling (B) was WITHDRAWN. A durable PUT author is required, (A) a column or (A') an immutable run row. Also K2 (writer requires CreatedBy) and K3 (run-row ownership versus Office Add In User Delete). Waiting for their fix commit → re-check the fix diff and callers.
- **IP module 032:** an Opus review of `e2dfc55875..eece5e03eb` is RUNNING (regarding wiring plus the ArchTest listing). Storage ruling on 1a/2b is still to send; my view: 1a OK for R1, with conditions (walls on a family need 2b or an owner-accepted limit before 031 ships; re-own and re-parent moves go through the ordinary-moves pass; fail closed on an unreadable BU). 2b is an access-model change needing the owner.
- **IP 030 search:** ACCEPTED (ruling on post-index links recorded).
- **Cross-project to file:** "Spaarke Office Add In User" has C/R/W/D/Share Basic on sprk_processingjob. It undermines rules run rows and onboarding four-eyes; decide whether end users need write there.

## Owner questions open
- Deploy go for 72 (0830dc898e).
- #4013 dev apply go.
- Build and deploy go for 73, plus the 2 settings.
- #3979 merge (fixes the membership-sync IP faults seen in every gate); delete the empty folders C:/wtrv036, C:/wtrv036c, C:/wtrv030b, C:/wtrv3980b, C:/wtrv402.

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents, mcp-r2, field-mapping, word-add-in, intake-r1, ebilling, consolidation, bff-performance, doc-twins (31d5d378).
- **GATE only:** provisioning-r1. Add #3933 (316c4206) and rules-engine (d24ab78c) when their work is in the build.
- Gate script: scratchpad `gate-now.ps1 <startup time>`. Find the startup time first ("Application started" trace).

## Leave alone
- the untracked 0-byte DirectMessageParticipantSharesTests.cs;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml.
