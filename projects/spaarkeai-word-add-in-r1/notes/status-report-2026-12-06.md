# spaarkeai-word-add-in-r1 — status report and completion plan (2026-12-06)

> This is the plan to complete the project. Update it in place as items close; do not create a new one each day.
> Live working state stays in `current-task.md`. Decisions stay in the project `CLAUDE.md`.

## 1. Summary

- **Tasks.** 160 in `tasks/TASK-INDEX.md`: about 150 done, 4 handed to other projects (057, 061, 066, 081), 9 open (090, 125, 135, 144, 154–158).
- **The one remaining feature** is task 144: an email's Communication and its Documents are always filed to the same record. It is split into 154–158.
  - 154 is merged (#3777, 18c8aa0d1c) but not yet on dev.
  - 158 is in progress.
  - 155, 156 and 157 have not started.
- **Everything else in the original scope is on master and live on dev.**

## 2. What the project was to build (spec: 20 FRs)

The goal: turn the save-only Office add-in into a Spaarke surface in Word and Outlook.

1. **Spikes.** Four Phase-0 de-risking spikes.
2. **Document identity.** The open document is recognised from its cloud URL, with an invisible XML stamp as the fallback.
3. **Save-flow fixes.** Name defaulting, a Profile section, Generate Profile, save as a new version, a related-record card, open the record.
4. **Server-side record creation.** Matter and Project are created with number, owner and mapped fields.
5. **Surface Spaarke.** A permission-trimmed Find tab, Add To Do, Send Email, Word ribbon commands, and a Copilot launch button if one was possible.
6. **Outlook parity and housekeeping.**

## 3. What was built (on master, live on dev)

- **Identity and save.**
  - Identity: cloud URL first, then the stamp; a save of a known document creates a new version; "save as new" links to the original.
  - Collisions: a name collision is refused with a prompt, and a name the user typed is never changed.
  - Pane features: Profile, Generate Profile (a queued job that survives restarts), the related-record card, and Open-record in a new browser tab.
- **Pane.**
  - Tabs: Word has Save and Find; Outlook has the same, gated by host capability.
  - Find is permission-trimmed for both documents and records.
  - Actions: Add To Do; Send Email (Outlook only); ribbon Quick Save and Share; the Word Email tab on the shared composer.
- **Record creation.** Matter and Project are created on the server with owner, business-unit defaults and mapped fields. Numbering is an interim Dataverse autonumber until the numbering project ships.
- **Hardening.**
  - Every record the add-in creates is owned by a business-unit team.
  - Authorization gaps on the Office routes are closed.
  - Office job state is durable.
  - Errors are ProblemDetails.
- **Scope added with the owner's go.**
  - A shared multi-customer add-in that guests can use.
  - Guest sign-in across PCFs and code pages.
  - Attachment-only saves, with "Already in Spaarke" for duplicates.
  - The Quick Save dialog and Submit Invoice.
  - Fixes to the reconciliation review panel (tasks 140, 142, 149, 153).
- **Dropped.** The Copilot launch button: no documented mechanism exists (spike 3), and the spec allowed omitting it.

## 4. Completion plan

### 4.1 Remaining feature: task 144 (email filing alignment)

| Order | Task | State | Depends on |
|---|---|---|---|
| 1 | 158 part 1: plain writers run 154's mirror; call-site guard | Committed in `C:\wt158` (886840cc98, 2a919b4612); final test run in progress | — |
| 2 | 158 part 2: marked-communication retry pass; `sprk_relatedcommunication` stamp; fill-empty backfill route; `scripts/Repair-EmailDocumentFiling.ps1` | Briefed (`notes/158-part2-brief.md`) | Part 1 |
| 3 | 158 gates, adversarial review, PR, uac-r2 access gate, merge | — | Owner's merge go |
| 4 | 154 and 158 to dev together (uac-r2 deploy candidate) | — | Owner's deploy go in uac-r2 |
| 5 | 158 dry run on dev; report to uac-r2 and the external-access owner; Apply | — | S18 OK, uac-r2 window, owner's Apply go |
| 6 | 155: documents created or linked after the Communication copy its filing | Not started | 154 and 158 on dev; field-mapping-r1 080 is on master |
| 7 | 156: re-filing an email document re-files its Communication | Not started | 155 |
| 8 | 157: Outlook Change / Clear dialog | Not started | 154 and 156 |
| 9 | 144: owner end-to-end check, then close | — | 154–158 live |

### 4.2 Issues this project owns: work order

The issue number is the GitHub issue; the ISS number is in `notes/defer-issues.md`.

| Order | Issue | What fails | Can start now? |
|---|---|---|---|
| 1 | #3135 (ISS-040) | Two attachments with the same name in one email overwrite each other's bytes (data loss) | After field-mapping-r1 confirms; it touches the upload-finalization path they coordinate |
| 2 | #3750 (ISS-046) | A re-file checks only the destination records, not the records being left | After 158 merges (same code) |
| 3 | #3136 (ISS-041) | The Generate Profile wait can end early or reset | **Yes** (client only) |
| 4 | #3123 (ISS-039) | The architecture doc is wrong on the To Do owner, the invoice save target, the tabs and the package versions | **Yes** (docs only) |
| 5 | #2306 (ISS-023) | The newest-copy rule can hide the caller's own readable saved copy | After #3135 |
| 6 | #2307 (ISS-024) | A communication filed to an unsupported record type reads as unfiled | After #3135 |
| 7 | #1505 (ISS-031) | The Graph fallback sends an EWS item id without converting it | After field-mapping-r1 confirms (email save path) |
| 8 | #2355 (ISS-025) | Inline images lose their cid link in the saved .eml | After #1505 |
| 9 | #2356 (ISS-026) | Quick-create type parsing accepts numbers and comma-joined names | After field-mapping-r1 confirms (create path) |
| 10 | #1504 (ISS-030) | The Office server test job hits its 20-minute cap and gives no signal | Yes, but CI time is shared; run after the 158 PR |
| — | #996 (ISS-004) | The office-addins typecheck job reports but does not block | Owner decision (§6) |

### 4.3 Owned by other projects (status requested 2026-12-06)

| Item | Owner | What we need |
|---|---|---|
| #1044 (ISS-012): team-owned To Dos missing from the Daily Briefing | uac-r2 (tasks 141/152) | Status |
| #3789: re-file write not conditional on its planned version (K-3) | uac-r2 | Status; it touches the same core as 158 |
| S18: the backfill shows existing inbound mail on the external portal | spa-r4 (external access) | Their OK before the 158 Apply |
| SpaarkeMaster 1.3.7.0 cut (carries 154's marker), #3779 | provisioning-r1 | Cut date; ACME is held until it is imported |
| Directory endpoint (240c) + customer selection for the production add-in deploy | provisioning-r1 | Status |
| `GET /api/communications/templates` (task 189) for the Email tab | ontology-r1 | Status |
| Upload contract (task 123) for Submit Invoice supporting files | ebilling-r1 | Status |
| Office create/save paths (W3) for #3135, #1505, #2356 | field-mapping-r1 | Whether we may change `UploadFinalizationWorker` / `OfficeDocumentPersistence` / quick-create parsing |
| #1034, #1035, #1036, #1089 | Their surface owners | No action from us (tracked there) |

### 4.4 Project close (task 090)

Once 144 and the owned issues are closed:
- re-run `/test-diet` on the tests added since 2026-11-24;
- reconcile `notes/defer-issues.md`;
- refresh `notes/lessons-learned.md`;
- run the drift check;
- then `/repo-cleanup` and the final merge.

## 5. Next release (not in r1)

- **First production deploy of the multi-customer add-in.** Needs provisioning's directory endpoint, customer selection at runtime, its own package id, and a manual prod deploy job. Then AppStore publishing.
- **Model 2 (multi-tenant) sign-in**, only if Model 2 proceeds.
- **Email tab templates and AI draft**, after ontology task 189.
- **The permanent numbering component**, replacing the interim autonumber.
- **Redlining**: our own Word add-in, or the Word legal plugin (D-A14, owner).
- **Excel and PowerPoint add-ins** (no go yet).

## 6. Owner action list

| # | Action | Unblocks |
|---|---|---|
| 1 | Live-check task **135**: the Invoice tab shows no false "filed to another record" warning | Close 135 |
| 2 | Give the deploy go for task **125** (guest sign-in rebuild and redeploy to dev, per its deploy list), then do the guest and member live check | Close 125 |
| 3 | Visual check of the Outlook suggestions pane after #3682 (record numbers on the cards) | Close the #3681/#3682 item |
| 4 | When the 158 PR is ready: the merge go; then, in uac-r2, the dev deploy go for 154 + 158 | Steps 3–4 in §4.1 |
| 5 | After the 158 dry run: read the report; the external-access owner's OK; then the Apply go in uac-r2 for the exact script SHA | Step 5 in §4.1 |
| 6 | Decide #996: should the office-addins typecheck block merges (ruleset change) or keep reporting only? | ISS-004 |
| 7 | Review the test-diet deletion list (`notes/test-diet-report.md`) and approve or reject it | Task 090 |
| 8 | Add the production Entra redirect (`brk-…://addins.spaarke.com`) on app `1958aec2` | Production sign-in |
| 9 | Submit Invoice "Slice C" (remove Invoice from Save and "+ New"): go or no-go | ebilling 096 |
| 10 | Teams admin: reject the duplicate "Spaarke portal" submission `5d88b948…` | Housekeeping |
| 11 | Delete `C:\wt137pub` by hand (a locked folder the cleanup script cannot remove) | Housekeeping |
