# Spaarke IP Module R1 — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

R1 delivers design phases 0–3:
- Phase 0: prove (Dataverse spike).
- Phase 1: patents end to end:
  - schema, office data and filing types;
  - the BFF write path, numbering, access and regarding;
  - the family wizard and the UI.
- Phase 2: trademark classes, design items, Madrid/Hague and single-class offices.
- Phase 3: renewal records written from rules engine output, pay/abandon decisions, and the engine seam with a stub engine.

**Out of scope:**
- registration requests (Phase 4, r2) and automatic matter creation (r2);
- deadline and renewal computation, and rule content (`spaarke-rules-engine-r1`);
- customer data import (onboarding project);
- fees, office feeds, proceedings as records, licences, domains, copyright, inventor HR sync.

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md` (v0.4). Plan: `plan.md`.

## 2. Binding rules for this project

- No Dataverse plugins, plugin-backed Custom APIs or low-code plugins. Every IP invariant is enforced in the BFF write path (`RecordCreationService` + `RecordTableRules`) and fails closed (FR-07, ADR-002).
- Product code never writes IP tables through `Xrm.WebApi`; forms and wizards preview, and the BFF writes (FR-07, FR-19).
- Every right belongs to exactly one family. A right created without a family gets a one-member family in the same change set (FR-09).
- A right has one filing type. It must be valid at the right's office and match its IP type, and the filing type's parent rule, required links and required facts are enforced (unless the right is Planned) (FR-08).
- At an office flagged one class (or one design) per application, a right has at most one class row (design item) (FR-12).
- Identity = office + IP type + identity number (normalised application number, else the international number) + identity discriminator (`BASE`, `UP`, class/design `C09`/`D3`, repeat designation `R2`; never null), held by an alternate key; a right with no number is not keyed. Normalisation is ONE shared function (FR-10; Helios review R-01, owner 2026-12-07).
- Lifecycle is derived from stage and never written directly. A close needs a closed reason; a non-routine close is a Decision (FR-14, FR-06).
- Numbers:
  - they are assigned in the create write and never change automatically;
  - an admin renumber is audited and keeps an alias;
  - imports keep legacy numbers;
  - the allocator follows `TrackingNumberAllocator` and retries only on a duplicate key (FR-15).
- This module holds **no renewal or annuity rules**. Renewal rows and their dates come only from the rules engine's `CycleSchedule` through a BFF endpoint; users edit decision, payer, money and pipeline fields only (FR-21).
- Filing types are Spaarke reference data. A firm may rename, hide or change the suffix only; the BFF refuses everything else (FR-04).
- Access:
  - the family is a core record;
  - the right carries `sprk_regardingipfamily` and is an intermediate target;
  - `CoreAncestorLookups` and `CORE_RECORD_ENTITIES` stay equal (pin test) (FR-16, ADR-034).
- **Merge order (uac-r2, 2026-12-08):** no IP write path (tasks 021 onward) reaches master or the dev BFF before task 030's secure-root plumbing; no engine write path to a table merges before that table is in the secure lists (`notes/engine-identity-uac-r2-conditions-2026-12.md`).
- Regarding: typed lookups + 5 resolver fields + `sprk_RecordType_Ref`. Update **both** `RegardingLookupMap` copies (`CommunicationService.cs`, `EmailDraftToolHandler.cs`) (FR-17, ADR-024).
- Logs carry identifiers, sizes, timings and outcome codes only: no titles, claims or abstracts. Inventor personal data is column-secured to IP roles (NFR-04, ADR-015).
- Each BFF-touching task states a Placement Justification in its PR (`.claude/constraints/bff-extensions.md`) and measures the publish-size delta against a fresh master build (≤ 60 MB total; ≥ +5 MB needs justification) (NFR-06).
- Reference content rows carry a source note and a content version; there is no counsel gate (NFR-08).
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue — never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5):
- None. ADR-024 and ADR-034 are Path C (comply): see spec "ADR Tensions".

## 3. Owner directives and standing decisions

- 2026-12-07 — D-IP-01…D-IP-14 all decided (design §14). See `notes/decisions.md`.
- 2026-12-07 — R1 = phases 0–3; requests and auto-matter are r2.
- 2026-12-07 — UI = MDA areas in Matter Management + Console IP section + family-wizard code page.
- 2026-12-07 — rules engine not live → build the seam against a stub engine; records work with no engine.
- 2026-12-07 — family joins the ethical-wall roots (coordinate wiring with unified-access-control-r2).
- 2026-12-07 — Field Mapping purpose key on `sprk_FieldMappingProfile`, chosen by the creating flow; shared with rules engine D-DK-23.
- 2026-12-07 — no counsel review gate for seed content.
- 2026-12-08 — rules engine identity (OQ-2): in-process seam, no public endpoint for engine writes; user identity in requests; BFF managed identity + system actor "Rules engine" in background jobs.
- 2026-12-08 — ownership split with the rules engine agreed (`notes/ownership-split-rules-engine-2026-12.md`): one commit operation for every member-creating screen; renewal decisions only through W5.
- 2026-12-07 — Helios schema, attributes and reference data may be used as draft seed (Spaarke holds the rights); legal content (annuity rules, holidays) stays unverified and belongs to the rules engine.
- 2026-12-07 — pipeline stopped after task creation for owner review of `tasks/TASK-INDEX.md`; do not start execution until the owner says so.

## 4. Coordination

- `spaarke-rules-engine-r1` (worktree `spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`):
  - owns the fact contract consumer side, `CreateFamilyMembers`, `CycleSchedule` and closure modes;
  - this project owns record shape and integrity;
  - **never edit its design**. The hand-over note is in the shared side-session notes folder (`ip-module-r1-v0.3-handover-for-rules-engine.md`, items 1–10).
  - **Branch dependency (owner choice (a), 2026-12-20):** engine tasks 405, 406, 410 and 603 branch from `work/spaarke-ip-module-r1` and land on master only after the IP module does.
    - **Never rebase or force-push** `work/spaarke-ip-module-r1` without telling rules-engine-r1 first, and keep it pushed.
    - Send a one-line heads-up when a W5 (064a) type that 405 or 410 calls changes.
- `unified-access-control-r2`: owns `CoreAncestorResolver`, the ethical-wall roots and the access harness. Agree each access PR with it, and run `/conflict-check` first.
- Communication / email owners: `IncomingAssociationResolver` rung and the `RegardingLookupMap` copies.
- Field Mapping Framework owners: the purpose key.
- `spaarke-intake-pipeline-r1`, `spaarkeai-mcp-bff-api-r1/r2`: active BFF projects touching `Services/Communication/**` and `Services/Signals/**`. Check for overlap before PRs there.
- `spaarke-data-onboarding-r1` (Project #3911; session `local_84944a6a-8cc6-4e1e-973c-a39007efb627`): loads through this write path and keeps legacy numbers. Agreed 2026-12-07: every IP record table carries the landing columns + source alternate key (schema tasks 012/013/014/050/060). Onboarding messages us when `sprk_importbatch` exists in dev, after its task 011. Contract OQ-7 (renewal-history import path, no creating Action on import) is settled in onboarding task 070 with the rules engine §8.4; see its `notes/invariant-registry-contract.md` §4. **Contract (DEF-18, 2026-12-09):** its task 070 calls `IpReferenceNumberAllocator.PlanAsync` / `WriteAsync` / `HoldsAsync` from its own BFF writer; tell that session before changing their signatures or the typed `ip_number_collision` refusal.

## 5. Environment and live actions

- **Helios content stays in spaarke (owner, 2026-12-09).** A split into a private content repo was started and cancelled the same day ("go back to how we were working previously"). Helios notes stay in `notes/`, the work branch pushes to `origin`, and there is no history rewrite. Don't re-propose the split unless the owner raises it.

- Dev environment only for R1 work; no customer or demo environment changes without owner OK.
- Schema goes into SpaarkeMaster (unpacked source + version bump; never commit a solution ZIP).
- **BFF deploys to dev:** use the `/bff-deploy` skill only, and send the request to the uac-r2 gate session. Never run `az webapp deploy` directly.
- The Phase 0 spike tables in dev are throwaway. Delete them after the report (owner rule: remove unused artifacts; don't archive).
- Every live Dataverse write (schema import, seed) needs owner OK at the time, unless a task states it.

## 6. Gotchas — do not re-learn

- 2026-12-07 — `sprk_countryregion_ref` on dev has only a name column and no relationships. Every office column is new; do not assume ISO codes exist.
- 2026-12-07 — Dataverse allows one hierarchical self-relationship per table. Use it for the procedural parent; all other relations go in `sprk_iprightlink`.
- 2026-12-07 — Alternate keys break on `/`. Key the **normalised** number columns, never the printed ones.
- 2026-12-07 — Dataverse views and FetchXML cannot union tables. That is why there is one right table; do not split it.
- 2026-12-07 — `RecordCreationService` refuses a caller-named number on autonumber tables. IP tables use the computed allocator, which allows a unique manual family number (a table-rule difference).
- 2026-12-07 — Reference seed data is authored in dev, then exported by `scripts/seed-data/reference/Export-ReferenceData.ps1` into `<table>.json`. Primary keys are kept and are seeded by id. There is no `scripts/seed-data/reference/manifest.yaml`.

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/decisions.md` · `notes/defer-issues.md`
- `notes/reuse-scan.md` (§11 "Existing" answers per capability) · `notes/phase0-helios-column-inventory.md` · `notes/research-ip-record-architecture-2026-12.md` · `notes/research-office-status-mapping-2026-12.md` (when it lands)
- Applicable ADRs: ADR-001, 002, 004, 008, 010, 015, 019, 021, 024, 027, 028, 034, 038, 044, 050, 052
- Related projects: `spaarke-rules-engine-r1`, `unified-access-control-r2`, `spaarke-intake-pipeline-r1`, `spaarke-ontology-platform-r1`
