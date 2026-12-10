# Task 029: owner test sitting, Fri 11 Dec 2026

These steps close intake Phase 1. All of them run on dev, using synthetic documents only. Tell the intake session when each step is done, and it checks the result on dev and records it in `029-phase1-e2e-report.md`.

**Documents**
- NDA #1 (approve): `src/accelerators/practices/nda/evals/corpus/nda-01-bluefin-harbor-mutual.docx`
- NDA #2 (reject): `src/accelerators/practices/nda/evals/corpus/nda-02-bluefin-harbor-counterparty-markup.docx`
- Non-NDA (triage): `C:\tmp\intake-a7\Synthetic-SOW-Office-Plant-Care-NOT-AN-NDA.docx`

Before you start, check that dev build 77 is live (uac-r2 sends its live time) for step 6.

## 1. A8.3: Record Decisions button (do this first, because step 3 uses it)
Open any service request in the model-driven app. Check that the **Record Decisions** button is on the command bar.
- If it's missing, stop here and tell intake. consolidation-r1 scopes the ribbon fix, and nothing is imported without your go.

## 2. E2E-1: Front Door NDA, approved in the Console
1. Sign in to the External SPA as the test external contact. Submit **NDA #1** for NDA review.
2. Tell intake. It watches until the request reaches Awaiting approval and records the time (NFR-05).
3. In the Console, as an approver (e.g. Test User 1), claim and approve the Work Item. Look at the finish screen (A8.2).
4. Back in the External SPA as the requester:
   - the bell shows **one** notification;
   - the external redline and the clean copy are listed and open.
5. Intake checks that exactly one Decision Record row exists.

## 3. A4 (E2E-2): Front Door NDA, rejected from the model-driven form
1. As the test external contact, submit **NDA #2**.
2. When intake says it's at Awaiting approval, open that service request in the model-driven app. Use **Record Decisions** to **reject** it, and look at the dialog's finish screen (A8.2).
3. As the requester in the External SPA:
   - **no** outputs are visible;
   - the request shows "In review".
4. Intake checks the Decision Record row and that no output was released.

## 4. A7 (E2E-5): non-NDA → triage
1. As the test external contact, submit the **non-NDA** document.
2. Intake checks there is **one** triage Work Item and that the run is not Failed.

## 5. A8.1: an unrelated contact sees nothing
Sign in to the External SPA as a **second**, unrelated test contact. Check they see **none** of the documents on the requests from steps 2–4.

## 6. A1 retest, after build 77 is live
1. In the Console, open a **new chat** and upload `nda-01-bluefin-harbor-mutual.docx`.
2. **Submit as a request** with **"Let Spaarke classify"**.
3. Intake checks the run classifies the document, infers NDA and reaches Awaiting approval.
4. Approve it in the Console. Then, as the submitter, check the app's **notification bell**: one "Your request has been reviewed" item, linking to the request.

## 7. Given in the intake session (not relayed)
- **A5 status emails:** an email address you control for the test emails, plus your go. Intake then runs one request with "send email updates" off (no email), and one with it on (one email per status change, only to that address).
- **A6 duplicate re-send:** your go. Intake re-sends one stage's message for a run with the same idempotency key, and one for a finished run. Expected: no duplicate documents, analyses, Work Items, messages or emails.

## After the sitting (intake)
Close task 008 (spike report), task 018 (UI test result from steps 1 and 3) and task 029 (report, with any defects filed in the notes and on GitHub). Then tell consolidation-r1 that Phase 1 is closed, so 063 can start.
