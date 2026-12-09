# Owner action items: spaarke-intake-pipeline-r1 (2026-12-06)

Work through these in order. Tell the intake session when you finish each one (with the rough UTC time for anything you submit), and it does the checking, the notes and the hand-offs to uac-r2. Synthetic NDAs only, never a real one. Status report: `status-report-2026-12-06.md`.

## A. Phase 1 end-to-end tests on dev (task 029)

- [ ] **A1. E2E-6, Console submit.**
  1. Open the Spaarke Console on dev; start a new chat.
  2. Attach a synthetic NDA to the chat.
  3. Click **Submit as a request** under the conversation, then **Submit** in "Submit for legal review".
  4. Note the time. The session tracks the run to "awaiting approval" and gives uac-r2 the time for its access check.
- [ ] **A2. E2E-1 remainder, approve from the Console.** When the request from A1 (or a new Front Door one) is awaiting approval, open it in the Console as an approver (e.g. Test User 1): claim, approve, then look at the finish screen.
- [ ] **A3. Requester checks.** As the requester: the bell shows one notification; the returned documents are listed and open (retest of #3713).
- [ ] **A4. E2E-2, reject from the model-driven form.** Submit a second synthetic NDA through the Front Door; when it is awaiting approval, open the service request in the model-driven app, use **Record Decisions**, and reject. The requester must see no outputs.
- [ ] **A5. E2E-3, status emails.** Name an address you control for test status emails, and say go. With "send email updates" off: no email. With it on, for a new request: one email per status change, only to that address.
- [ ] **A6. E2E-4, duplicate re-send.** Approve a method (the session proposes re-sending one stage's message with the same idempotency key on dev). Expected: no duplicate documents, analyses, Work Items, messages or emails.
- [ ] **A7. E2E-5, non-NDA → triage.** Submit a synthetic non-NDA document through the Front Door. Expected: one triage Work Item and a run that is not Failed.
- [ ] **A8. Hand checks.**
  - An unrelated external contact sees 0 of the request's 3 documents.
  - The Decision wizard finish screen looks right (Console and model-driven dialog).
  - The service request form still shows the **Record Decisions** button after theme-r3's ribbon import.

## B. Go / no-go decisions (reply in the session)

- [ ] **B1. Task 008 leftovers (live on dev):** seed the classify/edit-plan Action and Binding rows, and swap the engine job to the CI-built image. Go?
- [ ] **B2. #3498 (access-control change):** let attorneys open the NDA analysis filed under a service request (internal readers only; requester blocked until return), with uac-r2's access review. Go to build it?
- [ ] **B3. #3340 (second approval cycle):** 1–2 days; must land before Phase 2 opens any door that can start a second run on one request. Go to start after the current fixes?
- [ ] **B4. #3341 (claimer column hardening):** needs a Dataverse change on dev (and later each environment). Go, and which of uac-r2's two options (column protection or read-only form control)?
- [x] **B5. Merge go** (DONE 2026-12-07: merged, live on dev, gate passed) for the fix PR (#3688, #3519, #3449, #3451, ADR-013 facade) now PR #3846 (reviewed; uac-r2 access read PASS), once CI is green; then the dev BFF deploy goes through uac-r2 on your go there.

## C. Open product decisions

- [ ] **C1. Copilot-door default** for "send email updates" (currently off).
- [ ] **C2. Accelerator fallback rule** for the agreement edit plan, plus an evals re-run (raised by acclerator-r1). Rule (#3536): a clause already at the playbook's Fallback gets no edit unless the approach is Aggressive; the server prompt still edits towards Preferred. Also decide whether **house positions** (accelerator #3694, a per-customer positions store) are r2 scope (recommended). consolidation-r1 tracks both as D7-4 gaps.
- [x] **C6. Relay the NDA v1.3 notice to specialist-legal-agents-r1.** DONE 2026-12-07: consolidation-r1 relayed it and it reached that session; its reply comes to the intake session. No action for you. Its session held our message undelivered (different permission mode), and consolidation-r1 lists it as an owner who must reply before #3857 merges. The notice: the pinned standard moves to v1.3; review_basis becomes `playbook: null, version "1.3", source "spaarke-baseline"`; provenance reads "Spaarke baseline positions (not tailored) v1.3"; `sprk_sourcestandard` becomes "Spaarke NDA – Mutual v1.3"; the plan and replan prompts gain the model-language, n/a, no-disclaimer and If-missing rules.
- [ ] **C3. Staging retention on customer stamps** (7-day TTL today; confirm or change).
- [ ] **C4. Threaded-reply test send (task 006):** an address for one live test of the threaded reply from the shared legal mailbox.

- [x] **C5. NDA standard v1.2 → v1.3** — DECIDED 2026-12-06: yes, move the server to v1.3 and align every resource (owner: "yes ensure all resources are aligned"); mutual-only for r1. (acclerator-r1 proposal, 2026-12-06): accelerator ships "Spaarke NDA – Mutual v1.3" (plus one-sided Receiving/Disclosing v1.0). Our standing decision Q6 pins the server at v1.2. Go to move the server pin to v1.3 (our BFF PR, after their content PR merges)? And confirm mutual-only for r1 (side selection deferred).

## E. NDA v1.3 onto dev (after #3857 merged 2026-12-08)

- [x] **E1. Go to put v1.3 on dev:** the dev BFF deploy through uac-r2 and the re-seed of the `agreement-edit-plan` and `agreement-edit-replan` Action rows, done together so the prompt and the pinned standard never disagree. **Done 2026-12-08:** BFF candidate 67 live 18:16Z, gate pass 18:20Z; both Action rows re-seeded 18:24Z; a dry run afterwards shows no drift.
- [x] **E2. Go for the accelerator to delete v1.2** (its step 4), after E1. **Done 2026-12-09:** PR #3974 merged 01:28Z (9331227165) on the owner's go; intake checked it first (no intake reference to the deleted file).

## D. Before customer rollout / later phases

- [ ] **D1. Counsel ratification** of the NDA standard (now v1.3; was v1.2) before any customer uses the NDA harness.
- [ ] **D2. eBilling UAT sign-off**: confirm when it happens; it unlocks Phase 3 (invoice harness).
- [ ] **D3. Phase 2 start**: go after task 029 closes.

## Done (no action)
- Claimer column unsecured on dev: checked read-only 2026-12-06 (was open question 2).
- Console door on and gated; Console bundle published from master.
