# Status report: spaarke-intake-pipeline-r1 (2026-12-06)

Purpose: one page on where the project stands, so we can close it out. Owner action items are in `owner-action-items-2026-12-06.md`. Live state: `current-task.md`; tasks: `tasks/TASK-INDEX.md`; issues: `notes/defer-issues.md`.

## 1. Summary

Phases 0 and 1 are built and merged to master. The Phase 1 pipeline runs on dev: the first Front Door NDA (RQST-0019) reached "awaiting approval" in 6 m 35 s, was approved, and both outputs were returned. Both doors (Front Door and Console) are on in dev. What is left for Phase 1 is the end-to-end test round on dev (task 029), most of which needs the owner's hands. Phases 2 and 3 have not started; Phase 3 cannot start until eBilling UAT is signed off.

| Phase | Scope | State |
|---|---|---|
| 0 | Engine hosting, AI edit plan, cleanup | Done, except task 008 follow-ups (live steps) |
| 1 | Records, orchestrator, NDA harness, triage, approval, status, Front Door + Console doors, run admin, run status | Built and merged; dev E2E (029) in progress |
| 2 | Intake mailboxes, Job B proposal, email return, MCP tools | Not started (tasks 040–044, 049) |
| 3 | Invoice harness | Not started; gated on eBilling UAT sign-off (050–051) |
| End | Wrap-up (review, ADR check, test diet, archive) | Not started (090) |

## 2. What the project was meant to build

One request pipeline for legal work (`spec.md`, `design.md` v0.3):

- **Doors** create a service request (`sprk_servicerequest`): Front Door (external portal), Console "Submit as a request", intake mailboxes (plus a suggest-only proposal at ordinary mailboxes), Copilot through MCP tools; later the invoice routes.
- **Orchestrator** in the BFF (`IJobHandler` over Service Bus) records each pass as a run (`sprk_processingjob`): idempotent stages, resume without re-running AI, atomic claim, terminal state written last, kill switch per door and per harness.
- **Routing** by `requestType` to a harness; no harness or low confidence goes to manual triage, never a guess.
- **NDA harness**: an app-only AI edit plan over deterministic clause anchors, then the accelerator's Python redline engines in a Container Apps Job (own least-privileged identity, blob staging, ids-only messages). Outputs: internal redline, external redline, clean copy, clause table; existing markup preserved; NDA standard version stamped.
- **Approval**: an attorney claims and approves or rejects from the Console or the model-driven form, through one endpoint; both write the Decision Record; nothing leaves without approval.
- **Return** through the door the request came in by; status at every step; optional status emails.
- **Cleanup**: the design §10.1 defects, fixed along the way.
- Out of scope for r1: Phase 4 harnesses (inventions, trademarks, policies → r2), Compose as the NDA front end, new review AI, auto-send, sending as the attorney, Durable Task.

## 3. What was built

### Phase 0
| Task | What | State |
|---|---|---|
| 001 | Engine container image + ADR-004 A2 consumer + golden-fixture test | Done (CI image build, golden parity, Trivy gate) |
| 002 | Bicep: Container Apps environment, engine Job (KEDA, own identity), staging container with 7-day TTL, queues | Done |
| 003 | CI: engine image build → Trivy → ACR push | Done |
| 004 | App-only classify + edit-plan Action behind `IAgreementAi` | Done (48/48 edits placed live) |
| 005, 006 | Cleanup PRs (§10.1 items 1b, 2, 4, 5a, 6, 7 threaded reply, 8 docs) | Done |
| 007 | ADR-004 Amendment A2 | Merged |
| 008 | Phase 0 dev deploy + engine spike report | Spike done on dev; follow-ups open (Binding seed, CI-image swap) |
| 009 | Engine changes (skip-and-report, reproducible .docx, closed reason codes) | Done (#3237) |

### Phase 1
| Task | What | State |
|---|---|---|
| 010, 011 | Request and run columns | Done, live on dev |
| 012 | `requestType` routing key + harness registry | Done |
| 013 | Orchestrator | Done |
| 014 | Engine dispatch + completion | Done |
| 015 / 015b | NDA harness; one AI rewrite per refused edit, then a manual row | Done |
| 016 | Manual triage | Done |
| 017, 019, 025 | Approval on the Decide lane; Console decides in the Decision wizard; server-described claim | Done |
| 018 | Record Decisions dialog on model-driven forms | Built, reviewed, live on dev; closes with 029 |
| 020 | Stage status + opt-in status emails | Done |
| 021 | Front Door door | Done, on dev, door on |
| 022 | Console "Submit as a request" | Done, on dev, door on since 2026-12-06 00:03Z |
| 023 | Run admin + dead-letter re-drive | Done |
| 024 | Run status API (internal + external) | Done |
| 029 | Phase 1 dev deploy + end-to-end | In progress |

### Dev state (2026-12-06)
- BFF `4ade5f9186` (all of Phase 1, including PR #3671), gate passed.
- `IntakePipeline__Doors__FrontDoor=true`, `IntakePipeline__Doors__Console=true` (gate passed 00:03–00:33Z).
- Console bundle (`sprk_spaarkeai`) from master, published 23:08Z: "Submit as a request" and the Decision wizard finish screen are live.
- Engine job, staging and queues deployed; approval policies applied; Record Decisions ribbon and dialog live.
- Claimer column (`sprk_assignedtointernal`) checked read-only on dev: unsecured, as the claim display requires.

### End-to-end evidence so far
- RQST-0019 (run 50bbaad2): Front Door submit → awaiting approval in 6 m 35 s → approved in the model-driven form → 2 outputs released → run Completed → requester list correct.

## 4. What remains

### Phase 1 close (task 029, each live step needs the owner's go)
- E2E-1 remainder: approve from the Console card; the requester's bell; requester opens a returned document (#3713 fixed, retest).
- E2E-2: reject from the model-driven form.
- E2E-3: status emails off, then on, to an owner-named address.
- E2E-4: duplicate envelope re-send (owner-approved method).
- E2E-5: non-NDA submit → triage.
- E2E-6: Console "Submit as a request".
- Hand checks: unrelated contact sees 0 of 3 documents; finish screen look; Record Decisions button still present after the theme ribbon import.
- Write `notes/029-phase1-e2e-report.md`; close 018 and 029; tell specialist-legal-agents-r1 and consolidation-r1 that Phase 1 closed.

### Phase 0 leftovers (task 008, live)
- Seed the Action/Binding rows on dev; swap the engine job to the CI-built image.

### Phase 2 (tasks 040–044, 049)
Intake mailboxes with a per-sender cap; suggest-only "Submit as request" proposal; attachment classification at intake mailboxes (#1920); threaded email return from the shared legal mailbox; MCP submit and status tools; Phase 2 dev deploy and E2E.

### Phase 3 (tasks 050–051)
Invoice harness and eBilling regression. Hard gate: eBilling UAT sign-off; no edits to `Services/Finance/Submission/` before it.

### Wrap-up (task 090)
Code review, ADR check (incl. ADR-049 scope), repo cleanup, lessons, test diet, archive.

## 5. Open issues and deferred items

| Issue | What | Who | Plan |
|---|---|---|---|
| #3688 | Every intake continuation loses its first delivery to its own marker write (~1 min each) | us | Done: PR #3846, live on dev (candidate 65, gate passed 2026-12-07) |
| #3519 | External run status drops output ids silently when the document list is capped | us | Done: PR #3846, live on dev (candidate 65, gate passed 2026-12-07) |
| #3449 | Claim display precision on Decide-lane intake items | us | Done: PR #3846, live on dev (candidate 65, gate passed 2026-12-07) |
| #3451 | Ontology authoring accepts the intake work type for any policy | us + ontology-r1 | Done: PR #3846, live on dev (candidate 65, gate passed 2026-12-07) |
| (ADR-013 guard) | Console submit takes the AI-internal indexing enqueuer; must use a PublicContracts facade (#3777 baseline) | us | Fix queued (2026-12-06) |
| #3340 | Second approval cycle on one request: no new Work Item, claim kept, decision not bound to its run | us (+ ontology-r1 answered) | Before Phase 2 (first door that can start a second run); 1–2 days |
| #3498 | Analysis routes refuse an analysis filed under a service request | us + uac-r2 (auth) | Needs owner OK (access-control change) |
| #3341 | Harden the claimer column | us + uac-r2 | Needs a Dataverse change (owner go) |
| #3310 | Run access does not follow its request after a model-driven reassign | us + uac-r2 | Needs design with uac-r2 |
| #3450 | Verify intake-stage read coverage in the columns script | us + uac-r2 | After uac-r2 names the rule |
| #3238 | `agreement-classify` registry placeholder not substituted outside `IAgreementAi` | agreements work | Not intake-affecting; left with its owner |
| #3210 | Provisioning does not deploy the intake engine | provisioning-r1 | Theirs (ISS-046) |
| #3456 | Wizard page bootstrap mounts with an empty BFF base on auth failure | shared code | Reported; not ours |
| #3200 | Sidecar image workflow: Trivy findings never reach the Security tab | CI owner | Reported; not ours |
| #3162 | Email joins the ingestor seam | out of scope r1 | Filed |
| #3353, #3713 | Resume a held run; requester opens a request-only document | — | Closed |

Other follow-ups: regenerate the NDA-harness test fixtures (provenance line stale after #3592).

## 6. Next release (r2) and other projects
- r2: Phase 4 harnesses (inventions, trademarks, policies).
- specialist-legal-agents-r1: general contract review (D-A13) by extending `IAgreementAi`, additive only, after our Phase 1 closes; we review the diff.
- spaarke-ai-platform-consolidation-r1: extracts our run engine as a shared run mode after Phase 1 closes; no change to `Services/Intake/**` before then.
- customer-provisioning-orchestration-r1: deploys the intake engine per stamp (#3210).

## 7. Path to close
1. Owner runs the remaining E2E steps (action list); we fix what they find.
2. Fixes from §5 land in one PR (review, uac-r2 read where access is touched, owner merge go, uac-r2 deploy).
3. Close 029 (report) and 018; Phase 1 done.
4. Phase 2 (040–044, 049) with #3340 first.
5. Phase 3 after eBilling UAT sign-off.
6. Wrap-up (090) and archive.
