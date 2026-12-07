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
| 1 | 158 part 1: plain writers run 154's mirror; call-site guard | **Done** in `C:\wt158` (886840cc98, 2a919b4612): 12/12 new tests, guard + route tests 121/121 | — |
| 2 | 158 part 2, split into 2A (marked-communication retry job), 2B (fact sheet: hand-linked documents, Restricted veto, columns written, external paths, containers), 2C1 (fill-empty backfill + `sprk_relatedcommunication` stamp), 2C2 (admin run route + reports, including spa-r4's counts-only section), 2D (`scripts/Repair-EmailDocumentFiling.ps1`) | 2A and 2B running; brief `notes/158-part2-brief.md` | Part 1 |
| 2b | 158 part 3: the Console review-panel Confirm writes the status from the client and skips the mirror; a filing PATCH that clears a non-parent regarding lookup runs no mirror (both found by part 1) | Part 3 (gap 2) done (dc3843daaa). Part 3b server done: only Resolved is confirmed (197e5e1539); the filing PATCH takes a status-only body (f54fc5597b). Part 3c running: review-panel client + PCF, pair-type change, and uac-r2's corrected (a): a status-only body answers like a filing body (one 403, no 404 for an unknown id) | Owner rulings 2026-12-06 |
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
| 1 | #3135 (ISS-040) | Two attachments with the same name in one email overwrite each other's bytes (data loss) | **Yes** (field-mapping-r1 OK 2026-12-06: no collision) |
| 2 | #3750 (ISS-046) | A re-file checks only the destination records, not the records being left | After 158 merges (same code) |
| 3 | #3136 (ISS-041) | The Generate Profile wait can end early or reset | Both halves **live on dev** (2026-12-07): server #3829 in BFF candidate 65 (live 05:36:57Z; our signed-in probe of `GET /api/office/jobs/{id}` answers the route's own 404 OFFICE_008); client #3856 merged at 8b6fb366de and deployed with the add-in site. Waits for the owner's live check |
| 4 | #3123 (ISS-039) | The architecture doc is wrong on the To Do owner, the invoice save target, the tabs and the package versions | **Yes** (docs only) |
| 5 | #2306 (ISS-023) | The newest-copy rule can hide the caller's own readable saved copy | After #3135 |
| 6 | #2307 (ISS-024) | A communication filed to an unsupported record type reads as unfiled | After #3135 |
| 7 | #1505 (ISS-031) | The Graph fallback sends an EWS item id without converting it | Yes (field-mapping-r1 OK) |
| 8 | #2355 (ISS-025) | Inline images lose their cid link in the saved .eml | After #1505 |
| 9 | #2356 (ISS-026) | Quick-create type parsing accepts numbers and comma-joined names | Yes (field-mapping-r1 OK, with two conditions: the 400 comes before any `RecordCreationService` call, with a test that a refused type never reaches it; rebase if their #3803 merges first) |
| 11 | Submit Invoice: wire the pane's supporting-files choice to ebilling's `POST /api/finance/invoices/{invoiceId}/files` | It is unwired today | **Yes**: ebilling task 123 is on master (72c416e948); contract in ebilling-r1 `notes/123-invoice-supporting-file-upload.md`. New task |
| 10 | #1504 (ISS-030) | The Office server test job hits its 20-minute cap and gives no signal | Yes, but CI time is shared; run after the 158 PR |
| — | #996 (ISS-004) | The office-addins typecheck job reports but does not block | Owner decision (§6) |

### 4.3 Owned by other projects (status requested 2026-12-06)

| Item | Owner | What we need |
|---|---|---|
| #1044 (ISS-012): team-owned To Dos missing from the Daily Briefing | uac-r2 (tasks 141/152) | **Fixed on master** (the briefing now matches the creator, the assignee and a personal owner). uac-r2 closes it after 152's live check on dev. Nothing needed from us |
| #3789: re-file write not conditional on its planned version (K-3) | uac-r2 | Queued after #1548, expected this week; 158 does not wait. The fix stays inside `DocumentRefileCore` and adds one outcome, "record changed since the plan"; the backfill counts it as a skip (no retry). uac-r2 tells us when it merges |
| S18: the backfill shows existing inbound mail on the external portal | spa-r4 (external access) | **Answered 2026-12-06:** the owner gives the OK in spa-r4's session after reading the dry-run report (counts only, items a–e); uac-r2 gives the access OK separately. D-57 is live: K8 mail also shows in the workspace Documents tab |
| SpaarkeMaster 1.3.7.0 (carries 154's marker) | provisioning-r1 | **Published 2026-12-06** as `dataverse-solutions-latest.json` (run 47706900078, master 54aee809e4); carries `sprk_documentfilingpending` and its lock. Next, each with the owner's OK: an L2 Worker built from master at or after 18c8aa0d1c, then a BFF containing 154 (our 154+158 dev deploy through uac-r2). The ACME 1.3.7.0 import is a separate owner decision. **Dev is not gated by the Worker** (provisioning-r1, 2026-12-06): the column is live and locked there, and uac-r2 deploys the dev BFF directly. The Worker order applies only to environments the L2 control plane provisions or upgrades (customer stamps, ACME), which get the 154+158 BFF only in a run that also imports 1.3.7.0 |
| #3779: release check in `Deploy-ControlPlane.ps1` | provisioning-r1 | Open, not scheduled; the order is held by hand meanwhile |
| Directory endpoint (240c) + customer selection for the production add-in deploy | provisioning-r1 | **Not built, no date.** Blocked on 240b (live B2B guest token test in Outlook and Word) and the owner's OK for a service in `rg-spaarke-shared-prod` |
| `GET /api/communications/templates` (task 189) for the Email tab | ontology-r1 | **Owner decided 2026-12-06: ontology-r1 builds #3806**, the route and the add-in wiring (Word Email tab via the shared `EmailComposer` / `SendEmailPane`). They send the route contract before coding. We stay out of `EmailView`, `SendEmailPane`, `paneEmailService`; `App.tsx` changes are announced first |
| Upload contract (task 123) for Submit Invoice supporting files | ebilling-r1 | **Done**: on master (72c416e948), dev check passed. Wiring is our work (§4.2 item 11). Slice C was our #2927, live since 2026-11-21 |
| Office create/save paths (W3) for #3135, #1505, #2356 | field-mapping-r1 | **OK given 2026-12-06.** Message them before editing `RecordCreationService*` or the create pipeline |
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
| 12 | SpaarkeMaster 1.3.7.0 is published and the dev L2 Worker is on master b531468657 (your OK, done 2026-12-07). Still yours: the ACME import decision; provisioning-r1 expects ACME's next import to be 1.3.8.0 (MatterHeader retirement, #3864) | 154 + 158 beyond dev |
| 13 | Provisioning 240b/240c: the B2B guest token live test in Outlook and Word, and the OK for the directory service in shared prod | Production add-in deploy |
| 14 | #3136 live check in Word: Generate Profile on a saved document waits for its own job and ends Completed (or shows the job's error), and a refresh during the wait does not show an earlier result | Close #3136 |
| 10 | Teams admin: reject the duplicate "Spaarke portal" submission `5d88b948…` | Housekeeping |
| 11 | Delete `C:\wt137pub` by hand (a locked folder the cleanup script cannot remove) | Housekeeping |
