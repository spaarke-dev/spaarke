# Task 029 — Phase 1 dev end-to-end report


## A1 (E2E-6) Console submit — 2026-12-10

Dev BFF candidate 75 (#4008 header, #4038 id formats), then 76 (live 15:23:42Z, no intake code). Engine job on CI image 2026.12.10-68 (B1). Synthetic NDA nda-01 only.

| Try | Choice | Request / run | Result |
|---|---|---|---|
| 1 (13:54Z) | Let Spaarke classify | 55bb5d74 / 83ee6858 | 201; run triaged `triage.no_harness` in 7 s. **Defect 3**: an untyped request is never classified (fix branch fix/intake-untyped-request-classify, under review). |
| 2 (14:31Z) | NDA review | f3537161 / d7b372d3 | Routed `nda`; segment OK; agreement-edit-plan HTTP 429 on all 5 deliveries; **held `intake.retries_exhausted` 14:55Z** (clean hold, no duplicates). Cause: dev `gpt-5-reasoning` capacity 10 (10K TPM). Owner go: raised to 100 at 15:11:39Z. |
| 3 (15:32:15Z) | NDA review | b83863b2 / d230f4ff | **PASS: Awaiting approval at ~15:37:29Z (≈5 min).** Stages Receive→Persist complete; dispatches segment 1, redline 1, redline.repair 2; refused edits 0 after repair; outputs redline + external + clean documents, analysis + clause-table results; output document 0ca81691; stamped `Spaarke NDA – Mutual v1.3`; return roles external, clean; approval required. |

Warnings in the window: `[SECURE-CONTAINER] REFUSED` on the draft document (expected per uac-r2: service-request holder, request decision stands); `Failed to parse JPS schema; falling back to flat text rendering` (once per edit-plan call; pre-existing, not intake-owned — to check).

## A2 (E2E-1 remainder) approve from the Console — 2026-12-10: PASS
Owner claimed and approved request b83863b2's Work Item in the Console; approval reached dev ~15:45Z; run d230f4ff completed Approve, Return, Record; request stage Returned (15:45:25Z). Work Item shown under Do list "Closed Today".

## A3 requester checks (Console request) — 2026-12-10
- Returned documents: PASS. Original, Redline, External Redline and Clean are on the service request and open.
- Bell: none, **by design for the Console door** (`ConsoleReturn`: no message; the internal submitter follows the request in the Console). The bell check applies to a Front Door request (FrontDoorReturn posts the message) and moves to A4/A7. Owner asked whether Console submitters should also get a bell: open question.

## Approval fixes on dev — 2026-12-12
- Dev BFF candidate 80 (master 8599517c8b, carries #4120 + #4162) LIVE 17:31:59Z, GATE PASS (uac-r2). The first attempts failed on files zero-filled by the morning's crashes; machine results after 08:52 local are void.
- Record Decisions page (`sprk_recorddecisions`) uploaded and published at 20:06:40Z, built from #4120's merged head 7e8055151f. The stored copy is byte-identical to the build and the page serves. The previous live copy (2026-12-05 build) is kept locally for rollback.
- ontology-r1 post-merge review of #4120 and #4162: AGREE, no defect. Notes: context lines with no clause are left out (never shown withheld) for any older Signal too, which shows less, never more; dev's nightly Signal re-evaluation has failed since 2026-12-03 (#4111), so on dev the intake trigger does the raising.
- Owner sitting steps still to run: fresh NDA evidence check, own list shows "waiting", approve RQST-0023 (A5), reject RQST-0025 (A4).

## A4 (E2E-2) reject from the model-driven form — 2026-12-14, build 84: PASS (server side)
Test User 1 (owner's sign-in in the session browser) opened RQST-0025, used **Decisions** on the command bar → Record Decisions → "1 open decision" → Skip Approve → Reject with a reason → Record decision. Finish screen: "Decision recorded … decided and closed", no other open items. Recording took ~20 s.
- Request stage **In review** (04:15:55Z). Run **Cancelled**, completed 04:15Z; no Return stage ran.
- Exactly **one** Decision Record: "Judgement: Reject", class Judgement, confirmed by Test User 1, policy POL-INTAKE-APPROVAL v1, regarding the request.
- Email updates were off on this request: **no** status email (A5 "off" half: PASS).
- "What was found" showed "No evidence was recorded": expected, the item was raised on 2026-12-11 before #4120; the evidence check runs on a fresh NDA.
- Not yet checked: the requester's view in the External SPA (no outputs, "In review") — needs the test contact's sign-in.

## A6 duplicate re-send — 2026-12-14, build 84: PASS
Owner go (2026-12-11 sitting). One extra `IntakeRun` message on `sdap-jobs`, same MessageId and idempotency key (`intake-run-{runId:N}`) as the original, for each of two runs; before/after snapshots of the request, runs, communications, Decision Records, documents and approval items.
- **Finished run** (RQST-0023, Completed), 05:29:21Z: handler logged "already terminal (2); nothing to do". Nothing changed.
- **Run waiting for approval** (RQST-0026), 05:29:43Z: the run was claimed, re-entered its Approve slot and stayed "awaiting approval"; it re-sent the approval trigger under its original key, which reported hits=1, created=0. No second Work Item, no stage change, no email, no new document or Decision Record. Only the run row changed (claim bookkeeping).
- Side effect, expected from #4120: the re-trigger filled the evidence of RQST-0026's existing approval item (it had none, raised before the fix). See next section.

## Approval evidence (#4120) on a live item — 2026-12-14, build 84: PASS, with #3498
Test User 1 opened RQST-0026's approval in Record Decisions (no decision taken; item still unclaimed). Evidence lists five lines: External Redline, Clean copy, Internal Redline, Clause table, Submitted document, each "Open in Spaarke".
- External Redline opens in one click; the document preview shows it.
- Clause table opens the analysis record in one click (regarding RQST-0026), but its workspace stays empty and the assistant reports a 403 on session create: **#3498** (analysis surfaces refuse an analysis filed under a service request; fails closed). Not a #4120 defect, but #3498 is now visible on the approval path.
- The fresh Front Door NDA (step 1) still covers evidence written at raise time rather than by a later fill.

### Re-check on build 89 (884d3aa147, includes the #3498 fix #4307) — 2026-12-15 ~16:57Z, Test User 1: #3498 PASS; Workspace still empty from other defects
Opened RQST-0026's analysis (`NDA review - Spaarke NDA – Mutual v1.3`, regarding RQST-0026) on its record form as Test User 1.
- **#3498: PASS.** Chat session create now answers 201 (was 403 on build 84); the session's commands and history load (200). The assistant pane works.
- Workspace pane still empty, from three causes unrelated to #3498:
  - **#4338 (new, filed):** the Console's open-existing read expands the agreement-type lookup by its column name; Dataverse answers 400 on every analysis (the navigation-property name returns 200). The document never loads into the Workspace.
  - **#2197 (known):** `sessions/by-analysis/{id}` answers 403 for every analysis (the id is read as a document id), so the analysis's earlier session is not found.
  - Standalone chat context answers 400 for an analysis (entity type not on its allowlist); harmless, in the area of #4309.

### Re-check on build 90 (573d0f6953, includes the #4309 fix #4349) — 2026-12-16 ~04:30Z, Test User 1: #4309 PASS
Called the analysis chat-context route directly (read-only GET, Test User 1's own sign-in in the Console page) for RQST-0026's analysis.
- Reader of the analysis: **200**, with the response shape for no usable playbook (default playbook name, no playbook id, no available playbooks, default chips).
- Same call with an upper-case known entity type: 200, same body (host context canonicalised).
- An analysis id that does not exist: **404** with the uniform not-found body. A non-GUID id: 404 (no route match).
- The Console page still never calls this route: it calls `context-mappings/standalone` (400, allowlist) and `sessions/by-analysis` (403, #2197). The Workspace stays empty from #4338 and #2197, as on build 89.

## A5 status emails, RQST-0023 (approved 2026-12-11 05:25Z, pre-fix build)
- Bell message posted on the request at 05:25:42Z: PASS.
- One status email (Returned, 05:25:50Z): **PASS, as designed.** The request's audit history shows "send email updates" was off at submit (03:40:41Z) and switched on at 03:53:55Z, after the stage changes to In review (03:43:41Z) and Awaiting approval (03:47:27Z). Only the Returned change happened while it was on. The run's state records no status-email failure. (First read as a defect; corrected on 2026-12-14 from the audit rows.)

## Console check for #4338 (dev build 97, 2026-12-23)

- Owner account, analysis `302e32f9` in Matter Management: PASS. The Workspace opens the document the analysis record names (`Synthetic-SOW-Office-Plant-Care-NOT-AN-NDA.docx`). Before the fix it stayed empty.
- Still seen, both known: `context-mappings/standalone` 400 and `sessions/by-analysis` 403 (#2197). The Assistant starts a new conversation instead of the earlier one.

## Decision pages from #4534 (master 28fa3ef6a6) on dev, 2026-12-23, BFF still build 97

Owner account, dark theme, read-only: nothing claimed or recorded.
- Console, a closed decision (DR-1246): PASS. Number, class, decider, date, both taken actions and their values are shown, as before, with the BFF from before the change.
- Record Decisions page on a matter with one open decision: PASS. The list and the wizard's first step load.
- Dark theme on both: PASS (dark surfaces, readable text). This is the dark-theme check task 018's UI tests ask for; the page was opened by its address, not from the form's Decisions button.
- Browser console: 404s, some for matters that no longer exist, and one script fetch error whose source was not traced. Neither page showed an error.
- Not checked: what a reader who is not internal sees. That needs the BFF with #4534 and such an account.

## A7 (E2E-5), non-NDA to triage, on dev 2026-12-23: PASS (Console door, BFF build 97)

Owner's go in chat; submitted by the intake session in the owner's signed-in browser, request type "Let Spaarke classify".
- RQST-0028, submitted 21:25:52Z. Run started 21:25:58Z, completed 21:26:13Z with status Completed (not Failed); stages Receive, Store, Classify, Route.
- Classified as a services agreement, confidence 0.94; triage code `triage.no_harness`. Request stage: Needs triage.
- Exactly one Work Item: "Intake request needs triage" (Decide lane, Open), regarding RQST-0028. No analysis and no Decision Record.
- Document: the original in `C:\tmp\intake-a7` no longer exists, so an equivalent synthetic plant-care SOW with the same file name was written for this run.
- The Console page was opened by its web resource address, not inside the app: the Assistant and the submit work there, the Workspace does not.
- Not covered: the same document through the Front Door.

## Dev BFF build 98 (master 35ec5014ab, live 2026-12-24 02:22:55Z)

Carries #4450, #4463, #4534, #4550 and #4397. Engine image and settings unchanged.
- Console, a closed decision (DR-1245), owner account, read-only: PASS, shown in full by the new BFF.
- #4550's two failure cases are not provoked on dev; unit tests cover them.
- Open, both need the owner's sign-in as Tony Howe: the view of a reader who is not internal, and the first intake engine job on this build (none has run on dev since 2026-12-11).

## Synthetic NDA through both engine jobs, dev 2026-12-24 (BFF build 100, engine image 81b77e8e): PASS

Console, owner's account, submitted by the intake session under root CLAUDE.md §6 "Test data on dev" (#4610). First intake engine jobs since 2026-12-11, and the first with #4397's completion routing.
- RQST-0030 (`Synthetic-NDA-Larkmere-Pellbrook-2.docx`): submitted 16:22:47Z, Awaiting approval by 16:27:08Z. Segment and redline each succeeded on the first try, output checks passed, no repair needed. Redline, External Redline and Clean copy created; one Work Item "Intake request awaiting approval" (Decide, Open). Left at Awaiting approval; not approved.
- RQST-0029 (`Synthetic-NDA-Larkmere-Pellbrook.docx`, submitted 16:02:26Z): segment and analysis passed, redline failed with `engine_failed` on every delivery and was dead-lettered. Cause: the hand-built file has no `word/_rels/document.xml.rels`, which `ooxml_redline.py` assumes. Reproduced locally; filed as #4617 (low; Word files not affected; also in the engine on master). The dispatch timeout should hold the run about 30 minutes after 16:06:26Z.
- The owner's `nda-01-bluefin-harbor-mutual3.docx` passes the same engine steps locally with a one-edit plan.
- Not covered: Front Door, status emails, the approval and return steps, the requester's view. Those are the owner's Tony Howe checks.
- RQST-0029 was held at 16:36:27Z with `intake.engine_timeout`, 30 minutes after dispatch, as designed. It stays held.
- Owner decisions on the Console, read afterwards: RQST-0030 rejected 16:39Z (DR-1423; run Cancelled, request back to In review, Work Item Resolved) and RQST-0028 triage completed 16:38Z (DR-1422; request In review, Work Item Resolved). One Decision Record each.
