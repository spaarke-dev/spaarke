# Messaging Communication App R4 — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

Delivers file attachments on Spaarke Messages (files from the computer and existing documents, email pattern; #3881), wider
communication file types, and the move off ACS Chat to a Spaarke-native message channel with ACS removed (#3885). Out of scope:
filing of message attachments (#3880, word-add-in-r1), external SPA attachments, the SprkChat allow-list, live channel / Teams / SMS.

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`.

## 2. Binding rules for this project

- MUST keep one send path: attachments ride `SendCommunicationRequest.AttachmentDocumentIds` and the existing filter (ADR-045; NFR-04 no new endpoints).
- MUST pre-flight every named document before anything is sent; a refusal sends and writes nothing (FR-05).
- MUST write attachment rows only through `MessageAttachmentMaterializer`, after the message row exists and before `OwnDirectAfterContentAsync` (FR-06).
- MUST end every send in a defined outcome, reported in `attachmentsNotAttached` (FR-07, NFR-02).
- MUST NOT let anyone see an attachment they could not see through its message; contacts see none (NFR-01).
- MUST NOT put document ids, URLs or SAS links in any transport payload (NFR-03).
- MUST reuse the email composer's attachment pieces; lift into a shared hook rather than fork (FR-03, root §11).
- MUST keep the client and server communication allow-lists equal (test-pinned) and leave the SprkChat list unchanged (FR-12).
- MUST NOT change `MessageAttachmentMaterializer`'s document-create field values beyond the `OwnAccessPermission` line (word-add-in-r1 owns filing, #3880); `AllowedContentTypes` and the #3924 compensation are ours.
- The BFF caller (004+005 PR) may merge before #3880 (owner, 2026-12-09); the Attach button stays hidden in an environment until #3880 is live there.
- MUST NOT remove ACS code before the owner confirms the task-020 assessment and the ADR-046 amendment merges (FR-13/14).
- Every BFF task: Placement Justification in the PR, publish size vs a fresh master build, `/conflict-check` (root §10).
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue — never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5):
- ADR-046 — Path B (amendment) — ACS Chat retires; native channel replaces it; amendment merges before or with task 022 — spec.md "ADR Tensions", design.md §12.

## 3. Owner directives and standing decisions

- 2026-12-07 — Q1 new project r4; Q2 files AND existing documents, email pattern; Q3 widen types now (png, jpeg, gif, xlsx, pptx); Q4 handle the ACS retirement here; Q5 Spaarke-native channel, drop ACS after an assessment the owner confirms — see notes/decisions.md.
- 2026-12-07 — #3880 (owner): message attachments follow their message's filing like email attachments; built by word-add-in-r1.

## 4. Coordination

- **spaarkeai-word-add-in-r1** — `MessageAttachmentMaterializer.cs` create block, source type, classifier, 158 helper (theirs); `SendMessageAsync` caller and `AllowedContentTypes` (ours). Tell it before task 003 lands (email client gate changes). It sends the 158 helper signature with the merge SHA.
- **unified-access-control-r2** — runs every dev deploy; reviews access PRs (004, 005, 010–013, 022) and signs off FR-09 wording.
- **customer-provisioning-orchestration-r1** — reviews task 024 (customer.bicep/json ACS params and module, `SubscriptionReadinessOptions` + H1 tests, resource inventory doc).
- **field-mapping-server-write-path-r1** — Direct threads/ownership in `CommunicationService`; `/conflict-check` before BFF PRs.
- **messages-enhancements-r1** — Teams (MR-3), live channel (MR-4); task 025 adds the cross-reference.
- **messaging-communication-app-r3** — closes through its own 050/090; not touched here.

## 5. Environment and live actions

- No deploys from this project's sessions: send deploy requests to unified-access-control-r2. PCF: build + pack, the owner imports the zip.
- No live Dataverse or Azure change without the owner's go given in this project's session (task 031 deletes the dev ACS resource and Event Grid subscription only with that go; delete, never archive).
- Shared conversation UI redeploys to three surfaces (SpaarkeAi widget, PCF, code page): build `@spaarke/ui-components` first.

## 6. Gotchas — do not re-learn

- 2026-12-07 — This worktree's branch was first cut from uac-r2's branch; it was reset onto origin/master. Check `git merge-base` before trusting a new worktree's base.
- 2026-12-07 — Provisioning does not create ACS (`deployAcsMessaging` defaults to false); Messages likely fail where ACS is absent. Task 020 confirms.
- 2026-12-07 — Never run a `python -` heredoc from Bash on this machine; it hung. Use pwsh or a script file.
- 2026-12-07 — No conversation host wired `onOpenAttachment` before r4; chips render without Open until tasks 011–013.

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/decisions.md` · `notes/defer-issues.md` · `notes/reuse-scan.md`
- Applicable ADRs: ADR-045, ADR-046 (amended here), ADR-002, ADR-007, ADR-008, ADR-010, ADR-012, ADR-019, ADR-024, ADR-028, ADR-038, ADR-004/036/052
- Related projects: messaging-communication-app-r1–r3, messages-enhancements-r1, spaarkeai-word-add-in-r1, unified-access-control-r2, customer-provisioning-orchestration-r1
- Research: `.claude/agent-memory/researcher/acs-chat-attachments-metadata-retirement-2026-12-07.md`; issues #3880, #3881, #3885
