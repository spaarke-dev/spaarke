# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 ~14:00 (owner: do not archive; complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | Server fixes written, tests for #4318/#4319/#4504 being added; client agent for #3931/#3930/#4422/#4522 still running |
| **Next action** | Build, run the Communication + auth/Ai + filter contract tests, commit the server work, then one Opus review (two passes for #4319) |

## Lanes (all code below is UNCOMMITTED until a commit says otherwise)
1. **Client agent, running** (Opus, this worktree; do not relaunch): #3931, #3930, #4422, #4522 in `Spaarke.UI.Components` and the two PCFs. After it: `ConversationView.describeSendError` must show `err.detail` for the new code `sdap.communication.thread_refused_message` too, with a test.
2. **#4503 done** (Sonnet): `Spaarke.Auth/src/publicConfigReader.ts`, narrow path `@spaarke/auth/publicConfigReader`; 16+28 tests pass. Left: CAPABILITY-INDEX row 65 (main session edits `.claude/`). Rebuilds needed: SpaarkeAi, LegalWorkspace (in the Console), CommunicationConversationPanel PCF (version bump), sprk_communicationconversationpage.
3. **Server, written**: #4421 (`AttachmentNameOf`; type stays the stored file's), #4505 (fixed detail by send outcome), #4548 (`TimeProvider` in `PlaybookRunRecordStore`). 253/254 passed; the one failure is mine: `HangingNoAccess_DropsToStatus_WithinTheBudget` runs on `RunReadAccessWorld`, whose fake clock never moves, so the test must advance it.
4. **Server send path, written, tests to add**: #4318 (409 `thread_refused_message`), #4504 part 1 (3 files at once, a scope per file), #4319 (filter: Read as well as AppendTo on the thread's record, Message only).
   uac-r2 AGREED 2026-12-24: we merge first (unless its PR is green before ours), one PR allowed; diff limited to the named places. Its conditions: only a typed refusal changes the answer; one sentence, no record/owner/team named; undo complete and logged as today; every stored file is in the undo list even when it finishes after another failed (test); response order as sent; #4319 tests: AppendTo without Read refused for a Message and passed for an email, both rights passed, fault refused, no-record thread unchanged, bulk unchanged. **Send uac-r2 the exact head before merging**; #4319 also needs our own independent Opus review.
   #4504 part 2 (enrichment + notification after the answer) waits until uac-r2's PR is merged.
5. Then: PCF version bumps + rebuilds, publish size vs a fresh master build, `/conflict-check`, PRs, merge when green, deploy request to the release coordinator, dev check, close issues, update `notes/defer-issues.md`.
6. #3902 closes once ACME has a BFF deploy (needs the owner; a customer environment).
7. Review uac-r2's PR against the answers in the private notes folder (never copy its content into the repo).

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
