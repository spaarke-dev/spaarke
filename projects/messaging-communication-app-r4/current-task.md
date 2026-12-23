# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-23 (task 090, step 1 of 8 in progress; 17/18 tasks done)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/090-project-wrap-up.poml`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, in-progress since 2026-12-23 (owner: "Start 090"). FULL, opus/high, prescriptive steps. |
| **Current step** | Step 1: code-review + adr-check over all project code; fix F-class findings. |
| **Branch** | `work/messaging-communication-app-r4` (long-lived, stay on it). master 1411adf3a6 merged in 9c9ed3d1ba, NOT pushed. PR #4440 merged (85a648c47b), #4423 closed. |
| **Next action** | Add the client tests listed below, run them, then triage the server review (agent launched 2026-12-23; if its report is lost, relaunch `adversarial-reviewer` once for the server half) and the server test run. |

## Step 1 state

**Client review done (adversarial-reviewer, 8 findings).** Edited, uncommitted, in `src/client/shared/Spaarke.UI.Components/src/components/`:
- C1 (F1) `EmailComposer/useComposerAttachments.ts`: removing a file that is still uploading takes it out of `resolvingIds`, so Send is not blocked; a removed file's later upload failure shows no error (C7).
- C2 (F1) `ConversationView/ConversationView.tsx`: a successful send removes only the sent text; text typed during the send stays, and with it the Internal Only tag (never flips to External under an unsent draft).
- C4 client half (F1 low) `EmailComposer/EmailComposer.reducer.ts` `validateLocalAttachmentFile`: a file with an EMPTY browser type is judged by its extension (`.md` on Windows).
- **Tests to add:** `ConversationView/__tests__/ConversationView.attachments.test.tsx` (remove while uploading enables Send and discards on arrival; removed upload that fails shows no alert; text typed during a send is kept with the Internal Only tag; exact text still clears), `EmailComposer/__tests__/validation.test.ts` (empty type + .md accepted; empty type + .exe / no extension refused).

**Still to do from the client review:**
- C4 server half: `CommunicationService.InferContentType` (~6776) does not know extensions browsers give allowed types to (`.jfif` image/jpeg, `.markdown` text/markdown, `.log`/`.text` text/plain) → the file uploads, then every send answers 415. Add the aliases + a test. Needs a BFF deploy (uac-r2).
- C3 (F2): `services/publicFeatureFlags.ts` is a second reader of `GET /api/config` beside `Spaarke.Auth/src/createPublicConfigStore.ts` (CAPABILITY-INDEX row 65). Decide fix vs file as D16 + GitHub issue.
- C5 (K2): spec.md FR-01 "6th file refused" and "up to 5 attachments" contradict FR-05 (150 / 35 MB): correct the spec at close.
- C6 (K3): a failed/partial alert stays after its chip is removed until the user types. C8 (K4): the code page host has no automated test. Record only.

**Server review:** running / report not yet read. **ADR check:** clean on project code; found in passing `Api/CommunicationEndpoints.cs:1446` returns `ex.Message` in ProblemDetails (webhook payload parse; class of #3903) → fix or file.

**Test runs (before the edits):** test projects build 0 warnings. PCF 51/51, Spaarke.Communication.Components 696/696, UI.Components subset 950/951: `sendFailureDialog.test.tsx` "network TypeError + onError" failed under load, 11/11 alone (pre-existing test; timing flake; observation). ArchTests, provisioning and BFF messaging tests: running, logs in the scratchpad `t090/{arch,prov,bffcomm}.log`.

## Steps 2–8 (decided, not applied)

- **Step 2 test-diet**: scope = the test files of PRs #4010 #4100 #4181 #4199 #4219 #4314. DELETE `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceAttachmentCheckTests.cs` (B8 internal access; its cases are covered by MessageAttachmentSend 413/415/failedDocumentId tests and EmailAttachmentRead exact-cap/any-type tests; fix crefs to it). `git mv` CommunicationServiceEmailAttachmentReadCharacterizationTests, CommunicationServiceMessageAttachmentSendTests, CommunicationServiceMessageSendCharacterizationTests to `tests/integration/data-mutation/Communication/` (added after 2026-10-12, so not grandfathered). AMBIGUOUS → keep: `RestrictedCommunicationLegTests.CommunicationRestricted_HasItsOwnLogCode` (log-code contract). All other project tests MAINTAIN at KEEP paths or grandfathered; no reliability-registry entries. Write `notes/test-diet-report.md`. Then the full BFF suite.
- **Step 3** repo-cleanup: `notes/{debug,drafts,spikes}` are empty; archive `notes/handoffs/` to `.archive/handoffs/`.
- **Step 4** README + plan.md Complete with every graduation criterion checked against evidence (task-030-uat.md, task-031-notes.md; ADR-046 A1 is on master; no `Azure.Communication` in src or infrastructure). **Step 5** lessons-learned.md. **Steps 6–7** drift check, TASK-INDEX `✅ [done]`, POML status + rework line.
- **Step 8** archive #3887: needs `gh auth refresh -s project` (owner) for the board fields.
- Issues: #3885 open → close or update; #3902 open → fixed by 022/023, closes once ACME has a BFF deploy.

## Open with the owner

- Open defects at close: D13 #4421, D14 #4422, D5 #3930, D6 #3931, D11 #4318, D12 #4319, D10 #4236. Owner decides who takes them before the archive.
- Client fixes reach users only after a Console deploy, a code page deploy and a PCF 1.18.18 import; the server half after a uac-r2 BFF deploy. A new PR needs the owner's request.

## Rules

- No deploys; no live Dataverse/Azure change without the owner's go here. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
