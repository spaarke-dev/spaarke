# Task 016: Event forms deploy + owner E2E (FR-35, FR-36, FR-37)

**Rigor:** STANDARD (live deploy and E2E, no code). Steps prescriptive.

## Step 1 — order
- 014 merged (#2852, #2869, #2872 → `3c9a2ff4e1`); 015 merged (#2886 → `242696586f`).
- Dev BFF `e46b6b453b` (uac-r2 deploy, live since 2026-11-17T03:40Z) already carries 014. BFF rollback stays `be0420d763` (uac-r2).

## Step 2 — SPA deploy (owner go 2026-11-17: "Yes, deploy")
- Workflow `deploy-external-spa.yml`, environment dev, ref master `ed3a5c2752` (includes 015). Run 44153057447, success (2026-11-17 ~18:56Z). Build-output check passed.
- Also shipped with it: master changes since `c1eb6e4a8e` in the shared UI library (field-mapping Create Event wizard, ontology email fixes, reuse-governance item 4). None are SPA screens; master CI built the SPA green.
- **Rollback:** rerun the workflow on `c1eb6e4a8e`. The previous SPA already ran against BFF `e46b6b453b`, so no paired BFF rollback is needed for an SPA-only rollback.
- **Bundle check** (live `app.js`): contains `assignable-people`, `creatableEventTypes`, `eventTypeId`, `allowedStatuses`, `canChangeStatus`; `canCreateTask` (old Event/Task radio rule) is absent. The `event:` deep-link token is built at run time, so it has no literal.

## Step 3 — owner retest (done 2026-12-02)
Owner 2026-11-18, on dev BFF `326781c50f` + SPA `ea7ba661d6`: "the event form works". Recorded as a pass for items 1–2 and as the D-21 retest (typed create no longer 500s). Items 3–8 not yet reported. Owner 2026-12-02: items 3–7 pass (partner session, dev SPA `690006cb04`, BFF `2fe93e583f`). Task done; #2445 closed.
Use a Collaborate user and a View Only user on a matter, a project and a work assignment.

| # | Check | Result |
|---|---|---|
| 1 | Add event: Type is required and lists only allowed types; Due Date becomes required for a type that needs it | ✅ owner 2026-11-18 |
| 2 | Priority, Assigned To and Description are saved and shown on the new row | ✅ owner 2026-11-18 |
| 3 | Assigned To lists only people with access to the record, "Me" first | ✅ owner 2026-12-02 (dev SPA `690006cb04`) |
| 4 | An event row opens the event over the record; Close returns to the list | ✅ owner 2026-12-02 (dev SPA `690006cb04`) |
| 5 | Copy link → the link opens the event on its own; a user without access gets "no longer available" | ✅ owner 2026-12-02 (dev SPA `690006cb04`) |
| 6 | Collaborate: Edit (type read-only) and Change status (any status) work and the list shows the new values | ✅ owner 2026-12-02 (dev SPA `690006cb04`) |
| 7 | View Only: no Add event, Edit, Change status or Delete | ✅ owner 2026-12-02 (dev SPA `690006cb04`) |
| 8 | uac-r2's post-deploy gate shows no new 5xx | ✅ uac-r2 2026-11-18: BFF `326781c50f`, 2026-11-17 22:03Z → 2026-11-18 22:44Z, 1,075 requests, 0 5xx; external 46 requests, 3 × 499 on notifications (client closed); retest routes 200/201 incl. matter events POST 201; no new exception type tied to an external route |

## Step 3 finding — typed event create answered 500 (D-21 #2892)
- Owner E2E 2026-11-17, matter root, type Task: POST /matters/{id}/events → 500 InvalidOperationException. Cause: the external create bound the event type as `sprk_eventtype_ref@odata.bind`; the case-sensitive navigation property is `sprk_EventType_Ref` (task 008 regression). Every typed create failed.
- Fix: PR #2894 (uac-r2 gate review PASS, checked against live metadata), squash-merged to master as `08161cfb0e` after Router and Client lint passed.
- Same key in Signals (D-22 #2893) closed as not a defect: that path goes through `DataverseWriteItemMapper`, which corrects the case.
- Waiting on: the dev BFF redeploy by uac-r2 from merged master (the owner names the SHA there), then retest items 1–6.
- Dev BFF `326781c50f` live 2026-11-17T22:03Z (uac-r2; read-back, healthz and 401 checks OK; rollback `e46b6b453b`). Retest can resume.
