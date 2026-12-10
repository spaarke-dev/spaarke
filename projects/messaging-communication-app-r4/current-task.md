# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-09 late (PR #4010 open, lint fixed; Identity.Web upgrade PR #4028 accepted by uac-r2)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **Two PRs waiting on the owner's merge go.** (1) **PR #4010** (branch `work/messaging-communication-app-r4`, HEAD `d5f16eb913`): tasks 001–005, 010–013, 020, 021 + #3924; uac-r2 PASS; publish +0.01 MB. CI: the required "Client lint (type-aware ratchet)" failure was ours and is fixed (`7d2890ae5d` ref type for the decisions widget, `d5f16eb913` 11 no-unnecessary-condition findings; local lint/tsc/jest green). The "Dependencies audit" failure was master-wide (GHSA-699m on Microsoft.Identity.Web 4.14.2) and is fixed by (2). Re-read #4010's CI, including the Tier 2 shard annotations, before calling it green. (2) **PR #4028** (branch `fix/identity-web-4.16.1`, HEAD `3a80cb8d08`, closes #4006): Identity.Web 4.16.1, MSAL 4.90.1 (BFF + Spaarke.Dataverse), ControlPlane.Api Identity.Web 4.16.1, Spe.Integration.Tests Jwt 8.23.0, plus the uac-r2-requested guard test `tests/integration/auth/Identity/WorkforceSchemeScopeOrRoleRequirementTests.cs` (no scp/roles → 401 IDW10201; +roles/+scp → 200; seeded with the ACL switch). uac-r2 ACCEPTED (no findings); publish −0.01 MB (KeyAttestation.dll dropped, unused); audit clean; ArchTests 3163/3163. The owner said "yes let's do it" to the upgrade; the merge go is still open. The dev deploy needs the owner's go IN uac-r2's session. No worktrees left open (C:\idw/idm/idv/idt, C:\r4m6/r4b6 removed). |
| **Branch / worktree** | `work/messaging-communication-app-r4` in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`; pushed; PR #4010 open (bound to this session) |
| **Portfolio** | Project Issue #3887, Board #2 (Tasks Completed kept in sync by hand), Epic #431 |
| **Next action** | Ask the owner: merge #4028 when CI is green? (and #4010 when CI is green; #4010 needs a master merge after #4028 lands for its audit to pass). Before any merge, read each PR's CI including the Tier 2 shard annotations. After the merges, task 022 (native Message sender behind ICommunicationChannelSender). |

## Inputs for task 004 (do not re-derive)

- Use `CheckAttachmentSourcesAsync` with no `onChecked` callback for the pre-flight (it reads nothing), and `ReadAttachmentSourceAsync` after the record exists.
- Refusal codes: reuse 413 `ATTACHMENT_TOO_LARGE` and 415 `ATTACHMENT_TYPE_NOT_ALLOWED` (main-session decision, 2026-12-07).
- Fix K3 (a file with no reported size counts as 0 bytes) and K4 (`InferContentType` has no `.md` mapping) in 004.
- Caps: the email limits (150 files, 35 MB total) apply to messages; 5 files is only SprkChat's cap (told to the owner 2026-12-07).
- #3903 (raw `ex.Message` in ProblemDetails, `CommunicationService.cs:1134`): fix in 004 or 022.
- Run one adversarial review over the 002–004 change set before its PR.

## Open with the owner / others

- ADR-046 A1 kept `ICommunicationChannelIngestor` as a dormant seam (assessment recommendation); the owner may ask to delete it instead (then 023 deletes it).
- word-add-in-r1: notice of the widened email types sent 2026-12-07, queued (that session was offline). Hold 003's merge if it reports a 4-type assumption.
- Found issues: #3902 (ACME Message sends 500, fixed by 022), #3903 (r4 sites fixed in 004; email-send sites ~421/~3051/~3442 wait for PR #3907; sender sites go in 023), #3904, #3924 (materializer partial state, word-add-in-r1's create block) — `notes/defer-issues.md`.
- word-add-in-r1 = `[126a86]` (owner confirmed 2026-12-08). Notice expired undelivered; relay from notes/handoffs/.
- Known limits from the 004 review (no action yet): the `CommunicationMessageActions` PCF and `TimelineComposeBox` ignore `attachmentsNotAttached` (they send no ids today); tasks 010–013 do not name `CommunicationMessageActions` — decide in 010 whether it needs the attach UI.

## Agreements (do not re-derive)

- **Owner decisions (2026-12-07)**: Q1 new r4 project; Q2 files AND existing documents; Q3 widen types (done in 003); Q4/Q5 Spaarke-native channel, drop ACS. Assessment confirmed ("Yes, confirm 020").
- **word-add-in-r1 split**: it owns filing inside `MaterializeAsync` (#3880). r4 owns the caller, byte read, UI and `AllowedContentTypes`.
- **provisioning-r1** reviews 024; **uac-r2** runs deploys and reviews access PRs (004, 005, 010–013, 022).
- **Rules**: no deploys; no live Dataverse/Azure change without the owner's go here. Never run `python -` heredocs in Bash. Use absolute paths with `[IO.File]`.
- **Environment**: the 4 `ComposeReadFidelityHarnessSeamTests.NumberingCharacterization_*` failures here are un-smudged Git LFS fixtures (`git lfs pull`); the shared UI package's tsc build lacks a built `@spaarke/auth` in this worktree.
