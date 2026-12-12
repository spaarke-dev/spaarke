# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-12 (checkpoint: task 023 merged, candidate 80 deploying, git config broken repo-wide)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Role** | Coordinator session for bff-performance-r1 (worktree `C:\code_files\spaarke-wt-bff-performance-r1`, branch `work/bff-performance-r1`). Tasks run as task-execute agents; coordinator reviews, fixes, merges. |
| **Status** | All tasks done except 090 (wrap-up). 023 added 2026-12-11 on the owner's "these need to be fixed"; merged. |
| **Waiting on** | (1) uac-r2 LIVE + GATE for dev BFF candidate 80 (master `8599517c8b`, replacing 79 `b2414faad9`; owner go given in uac-r2). (2) Shared git config `C:/code_files/spaarke/.git/config` was zeroed ~13:52Z 2026-12-12: every git command fails ("bad config line 1"). uac-r2 is raising it with the owner. **Do NOT repair it.** |
| **Next Action** | When candidate 80 is LIVE: App Insights checks (PowerShell, app `6a76b012-46d9-412f-b4ab-4905658a9559`, `--offset`): (a) task 023 — a refused shared-mailbox sender (INVALID_SENDER) has no "Downloading attachment" lines before the refusal; (b) consolidation #4160 — a saved .eml after the deploy shows "[ProfileReindex] No re-index after the profile: the document has no completed index yet" and ONE RagIndexing run (a profile after the first index still gets one [ProfileReindex] enqueue). Needs a new email after the deploy; if none arrives, ask the owner to send one. Log results in notes/deploy-log.md. Then on/after 2026-12-17: NFR-03 7-day re-read (`requests | where name has 'by-regarding' | summarize count() by bin(timestamp, 1h)`, `--offset 7d`), delete MAT-000122..125 (owner OK; cascades to emails/documents — confirm children first per owner's delete rule), finish 090 steps 5, 7, 8, 9. |

## Uncommitted (git broken — commit when git works)

- `notes/defer-issues.md` — ISS-010 status → Won't Fix (owner 2026-12-12).
- `notes/decisions.md` — `#daily-limit-read-fault` entry.
- `current-task.md` — this rewrite.
Commit message when possible: `docs(bff-performance-r1): ISS-010 won't fix (owner); checkpoint`, then push.

## Done this stretch (2026-12-10 → 12)

- #4040 merged (4ab0c73918) → dev candidate 77 LIVE + GATE PASS 2026-12-10 23:38Z.
- Owner live send 2026-12-11 on candidate 77: pass (deploy-log § "Candidate 77 — live send check"). Two findings:
  - Double indexing of a saved .eml = consolidation-r1 task 043 profile re-index racing the enrichment index → fixed by consolidation, PR #4160 merged 1ea131f5e6, in candidate 80. Not filed (they fixed it).
  - Sender refused only after downloading attachments → task 023: both email send paths (shared mailbox: approved sender + daily limit; send-as-user: email claim + enabled Dataverse user) now check before the download. Commits c05a01bcfd, c80a029053; adversarial review no F-findings; uac-r2 ACCEPTED. PR #4166 MERGED 2026-12-12 04:00:15Z as `8599517c8b` (owner "Yes, merge when green"; all Tier 2 shards first-run pass).
- Filed from the 023 review: ISS-008 #4163 (bulk send downloads attachments per recipient), ISS-009 #4164 (MCP send-email tool holds a pre-send attachment read failure as outcome unknown). ISS-010 #4167 (daily limit skipped when the sender account read fails) → owner: keep current behaviour, closed won't fix.
- Known limit (023 review): record preparation and reply-parent check still run after the download (rare config-fault refusals; no measured saving).

## Owner decisions (notes/decisions.md)

#d005, #archive-pin, #upload-wizard, #enqueue-fail, #chains-ok, #d021, #finish-overlap-ok, #owner-cache-ok, #keep-test-matters (keep MAT-000122..125 until the 12-17 re-read), #daily-limit-read-fault (2026-12-12).

## Open issues of this project

#3977, #3986, #3903 (ISS-004 sites), #4064, #4065, #4066, #4163, #4164.

## Standing rules (do not re-learn)

- DEV BFF deploys only via the uac-r2 session with the owner's go there; a merge go is not a deploy go. uac-r2 now sends BEFORE/LIVE/GATE to this session id.
- Merge only on the owner's ask; never auto-merge; read Tier 2 annotations ("All tests passed on first run") before calling green; PR text "see #N".
- Never `git stash`, never `python -` heredocs; agents never checkout/switch in this worktree; every agent launch states a model.
- Public repo: describe behaviour, never weaknesses.
- Client deploys and record-creating runs need the owner's OK; permanent Dataverse deletes need explicit confirmation.

## Applicable ADRs
ADR-004, ADR-007, ADR-009, ADR-010, ADR-012, ADR-021, ADR-028, ADR-038, ADR-052
