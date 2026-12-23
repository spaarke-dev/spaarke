# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-23 (task 090; owner: "Yes, fix both before closing the project"; 17/18 tasks done)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/090-project-wrap-up.poml`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, in-progress. FULL, opus/high, prescriptive steps. |
| **Current step** | Between steps 2 and 3: fixing D16 (#4501) and D17 (#4502) on the owner's go. |
| **Branch** | `work/messaging-communication-app-r4`; nothing pushed since 3a8ae3f6a4. |
| **Next action** | Write the #4501 tests, then #4502 in the client. |

## #4501 (server code written, builds with 0 warnings; NO tests yet)
- `IDirectThreadAccessService.GrantMessageAttachmentAccessAsync` (new) in `DirectThreadAccessService.cs`: a Direct join, message not owned by the Direct team; grants Read on the message's own attachment rows and documents to the message's current readers. Called last in `CommunicationService` (`GrantMessageAttachmentsAsync`), after `GrantDirectContentAfterEnrichmentAsync`.
- `DirectMessageParticipantShares`: `RowOwnedByAsync` / `GrantContentRowAndConfirmAsync` take an owner column (default `owningteam`).
- Tests to write: `DirectThreadAccessServiceTests.cs` (unit), `MessageAttachmentAccessTests.cs` (auth), the order in `CommunicationServiceMessageAttachmentSendTests.cs`. Must-fire: user-owned message, ordinary team. Must-not-fire: outsider, secure owner, Direct team, other rows, hidden row for a flagged user, owner changed.
- Reviewer point: a message later moved to the Direct team keeps content shares of extra sharees.

## #4502 (not started)
- Server field `recipientsNotReached` `{address, reason, detail}`. Client: `communicationApi.ts` parse; show it where a Message is sent without a thread: PCF `CommunicationMessageActionsApp.tsx` (says "Message sent." and also ignores `attachmentsNotAttached`), and `ConversationView.tsx`.

## Left
- One adversarial review of the access change + uac-r2 review; dev check once a build contains it.
- Full BFF suite, ArchTests, messaging tests, client suites, PCF `build:prod`; publish-size delta; `/conflict-check`.
- Step 3: `notes/{debug,drafts,spikes}` empty, remove; `notes/handoffs/` to `.archive/handoffs/`. Step 4: README + plan.md. Step 5: `notes/lessons-learned.md`. Steps 6-7: `pwsh scripts/check-task-status-drift.ps1`, TASK-INDEX, POML status + rework line. Step 8: archive #3887 (ask first; board fields need `gh auth refresh -s project` by the owner).
- `defer-issues.md` D16/D17 + issues #4501/#4502; #3885 close (ACS removed); #3902 closes once ACME has a BFF deploy.

## Open with the owner
- Older open defects: #4421, #4422, #3930, #3931, #4318, #4319, #4236; new: #4503, #4504, #4505.
- A PR for this branch (needs the owner's request). Then: Console deploy, code page deploy, PCF build + import; server fixes a BFF deploy by uac-r2.

## Rules
- No deploys; no live Dataverse/Azure change without the owner's go here. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
