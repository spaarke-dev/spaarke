# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08 (late, checkpoint before the owner's computer restart)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Waves 1–3 (coordinator session). Each task runs as an agent in its own worktree branch (`worktree-agent-*` under `C:\code_files\spaarke\.claude\worktrees\`), reset to `work/bff-performance-r1` first; the coordinator cherry-picks its commits onto `work/bff-performance-r1`. Agent cap = 4. |
| **Step** | Paused for a computer restart. All agents were stopped. Finished agent commits wait on their branches (they survive the restart). |
| **Status** | in-progress (timebox started 2026-12-08) |
| **Next Action** | See "Resume steps" below, in order. |

## Resume steps (in order)

1. **Re-run the master merge** (the merge agent was stopped mid-run; its worktree may hold a half-done merge: ignore it, start fresh). Launch an `implementer` (opus, isolation worktree): reset to `work/bff-performance-r1`, `git merge --no-ff origin/master` (merge commit `--no-verify` per owner rule), known conflict `CommunicationService.cs` `ArchiveExistingAsync` → `ArchiveToSpeAsync(...)` from PR #3907: keep master's form + add the project's two attachment args; keep master's email filing AND the project's pinned-version job; build BFF; scoped tests `CommunicationPostSendTests|BudgetInquiryEmailFilingTests|OutboundAttachmentArchive|EmailDocumentFiling|RouteCallBudgetTests|RagIndexingJobHandlerTests|ChatToolMetadataReadsTests|TextExtractor` + ArchTests. Then fast-forward the work branch to its result (`git merge --ff-only <branch>` here).
2. **Cherry-pick the held commits on top:** `f2cc2f6f59` (031 review fixes, branch `worktree-agent-a9b5a5c2f5cd68e63`) and `5a8391c808` (032, branch `worktree-agent-ad8fe574cead7c11e`). Then mark 031 ✅ in TASK-INDEX.
3. **Re-launch the 032 independent review** (`adversarial-reviewer`, opus, read-only, `git show 5a8391c808`): order preservation, cap, same-name sequencing, cleanup once, consumers zipping arrays by index, tests prove it. The first run was stopped before reporting.
4. **uac-r2 review of 032** was requested by SendMessage to `uac-r2` (2026-12-08 late): concurrent document creates/attaches (cap 3) under one parent — asks (a) must post-create steps under a secure parent be serialised, (b) is cap 3 OK. Await reply; 032 does not go to master without it. If no reply arrived after restart, re-send.
5. **Launch 021** (defer interactive send tail, opus) after step 1: enqueue after the attachment rows, use the pinned-version payload (`SentAttachments`), lift the guard that rejects deferred sends with attachments, add the end-to-end test that a deferred send's payload carries the versions read; in-memory server attachments keep the tail inline.
6. Then **034** (poll backoff, sonnet) and **010** (owner-lookup cache, opus → uac-r2 review) after 021; **033** (opus) after 032 + its uac-r2 OK → uac-r2 review; **004** after 010.

## Task status (see tasks/TASK-INDEX.md)

- ✅ 002, 003, 005, 011 (uac-r2 OK), 012 (reviewed clean), 020 (fixes `e75b66d027`, `ccd719c18e`), 030 (fixes `73b276c1be`).
- 🔄 031 merged (`2c8e39c4ec`); review fixes `f2cc2f6f59` held (step 2).
- 🔄 032 done on its branch (`5a8391c808`), held; needs independent review + uac-r2 OK.
- 🟡 001 blocked on the owner: two Create Matter Finish runs on dev (with and without wizard files) — hand steps `notes/baseline-2026-12.md` §5; dev runs **candidate 69** (`87838be08e`), which changes the send path, so the baseline is on 69.
- 🔲 021, 034, 010, 004, 033, 040, 041, 090.

## Owner decisions (all in notes/decisions.md)

- Task 005 key use approved (done). #archive-pin: job archives exactly the sent attachment versions; unreadable version → archive-failed bell. #upload-wizard: Document Upload wizard also drops index-file (spec FR-02 amended). #enqueue-fail (coordinator, R2): attach-time enqueue failure → immediate bell. Find Similar keeps its own index request (coordinator call, reported).

## Known limits recorded (no action unless they change)

- 012: first 3 s of polling ignore Retry-After (fine on S0 unless ~15+ analyses start together).
- 031: documents filed under a contact/account are indexed with no parent (search does not authorize those parents today).
- 032: `/analyze` burst after the chains is uncapped; a throwing progress callback now fails the whole upload call (no caller passes one).
- Deploy order: client builds (031, 032) reach dev only after the BFF with task 030 is live (task 040).

## Open items / owed

- Issue #3977 filed (grid overview tool table-name check) — done, `b120a8440d`.
- Full `tsc --noEmit` for the Document Upload wizard (031's ran on a partial install; Spaarke.UI.Components is now clean per 032).
- Machine is very slow: git/gh/dotnet in the background. Never `python -` heredocs (Windows store stub spins).

## Applicable ADRs
ADR-004, ADR-007, ADR-009, ADR-010, ADR-012, ADR-021, ADR-028, ADR-038, ADR-052
