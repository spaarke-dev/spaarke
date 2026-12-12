# Spaarke Rules Engine R1

> **Portfolio**: [Project #3932](https://github.com/spaarke-dev/spaarke/issues/3932) · [Board #2](https://github.com/users/spaarke-dev/projects/2) · Epic [#535](https://github.com/spaarke-dev/spaarke/issues/535) — _registered 2026-12-08 by /project-pipeline_

> **Last Updated**: 2026-12-08
>
> **Status**: In Progress (initialized via `/project-pipeline`; tasks generated, execution not started)

## Overview

This project builds a deterministic, versioned and explainable legal rules engine and applies it first to IP docketing for patents, trademarks and designs, starting with the United States. An Action (an office letter, a filing, a grant, a completed renewal) goes through a pure engine that returns an outcome plan: Tasks with computed deadlines, closures, field updates and notices. A gated executor applies the plan and stamps every outcome with the rule version that produced it. R1 covers design Phases 0–2: the engine and its US rule content, the onboarding docket build, and auto docketing from USPTO public data, email and documents.

## Quick Links

| Document | Description |
|----------|-------------|
| Project Plan — `plan.md` | Phases 0–2, critical path, discovered resources, risks |
| Specification — `spec.md` | FR-01…FR-40, NFR-01…NFR-13 (R1 = design Phases 0–2) |
| Design — `design.md` | v0.5.2, owner decisions D-DK-01…D-DK-30 |
| Tasks — `tasks/TASK-INDEX.md` | Task breakdown, waves, gates and status |
| Task briefs — `notes/task-briefs.md` | Per-task brief the POMLs are written from |
| Operating manual — `CLAUDE.md` | Binding rules, ADR tensions, coordination, gotchas |
| Discovery — `notes/discovery-2026-12-08.md` | ADRs, skills, knowledge docs, canonical code to copy |

## Current Status

| Metric | Value |
|--------|-------|
| **Phase** | Phase 0 — spikes and sizing (not started) |
| **Progress** | 0% |
| **Target Date** | — (owner priority: dev and demo as soon as possible) |
| **Completed Date** | — |
| **Owner** | Spaarke product owner |

## Problem Statement

Spaarke cannot compute a legal deadline. There is no date or calendar code, no rule store for event-driven deadlines, and no IP docketing. The existing rule assets cannot be used as they are:
- the legacy rule set (3,415 rules) has no usable evaluator, keeps its offsets in outcome rows, and links rules by subject text;
- the Helios engine computed dates with no roll, time zone or month-end rule, and its comparison operators are wrong.

Firms also need deadlines to arrive without typing. That means office feeds, office-notice emails and documents must become Actions, and every Action must become the right Tasks with a visible derivation.

## Proposed Solution

- **Pure core** (`src/server/shared/Spaarke.Rules`): a closed, typed JSON rule schema with a validator, static analysis, an evaluator, a NodaTime date library with cited office calendars, a plan model and a controlled-English explanation renderer. It has no Dataverse, HTTP or clock references.
- **Rule content as code** (`content/docketing/`): the US pack migrated from the legacy set as labelled drafts, with golden, property and mutation tests in CI. Content builds into a content-hashed release bundle that is imported into an environment and compiled into an in-memory index.
- **Gated executor in the BFF**:
  - reuses `IActionSeam` and `IEventsCapability` for Auto, Confirm and Draft intents, and the Decide lane's `DecisionCommitService` and `DecisionActionCatalog` for decisions (U-01);
  - takes an atomic claim per intent, stamps every outcome, and writes held changes instead of overwriting manual values.
- **Sweeps and runs**: miss and reminder sweeps; recalculation and impact preview as change sets; a docket build for onboarding batches with a reconciliation diff against the old docket.
- **Auto docketing**: one signal map shared by USPTO Open Data Portal and TSDR pollers, an office-notice detector in the Communication engine, and an AI signal interpreter that a person always confirms in R1 (never green).
- **Surfaces**: a Console review queue with the three-part review card, the right and family timeline, closing UI and decision wizards; rules browser and administration code pages; read-only MCP tools.

## Scope

### In Scope

- **Phase 0**: spikes and sizing (FR-40):
  - rule schema v1 and the 38+ date edge cases;
  - the legacy migration spike (12-step plan);
  - Todo-rules fit, policy-store fit, and the block-id and field-write decisions;
  - IP fact fixtures, the extraction probe (D-DK-17) and the volume test M1–M9 (D-DK-19);
  - the date library and USPTO / EPO / WIPO calendars.
- **Phase 1**: the official-rule spine:
  - the core library, content CI and release bundles, the migration tool and the US pack as drafts;
  - schema additions, the executor and its outcomes, the interactive path, closures and decisions;
  - sweeps, recalculation, impact preview, docket build and admin controls;
  - provenance, the timeline, USPTO ODP and TSDR auto docketing, and the read-only MCP tools.
- **Phase 2**: auto docketing from email and documents:
  - the office-notice detector and field extraction;
  - the AI signal interpreter with calibration, and dual-path verification;
  - the docketing intake harness, and signal-map coverage for the top-10 jurisdictions.

### Out of Scope

- Organization rules, template authoring, approver separation, `UpdateRecordFamily`, external email release (design Phase 3, R2).
- AI rule authoring, law-change monitoring, shadow mode, long-tail jurisdictions, `CalendarEntry` (design Phase 4).
- Counsel verification and catch-up review as gates; cryptographic signing of bundles (content hash only in R1).
- Firm-authenticated USPTO feeds and any green automatic docketing from a feed.
- The IP record model (`spaarke-ip-module-r1`) and customer record import (`spaarke-data-onboarding-r1`).
- Court docketing, fee calculation and payment, auto-filing, outbound instruction letters.
- Dataverse plugins of any kind (ADR-002).

## Graduation Criteria

- [ ] The US golden set passes at 100% and the 38 date edge cases pass in CI.
- [ ] Property, metamorphic and mutation tests run in CI, and every one-unit offset mutation is caught.
- [ ] A recorded US non-final rejection produces its block of Tasks, visible in ≤ 1 s, each showing rule key, version, release and derivation.
- [ ] Completing a trademark renewal creates the next renewal from the new expiry date. Closing it as not applicable creates nothing, and undo cancels it.
- [ ] A 20-country PCT national phase decision creates 20 rights and their Tasks in one previewed change set, with no duplicates on retry.
- [ ] A USPTO ODP or TSDR event and a USPTO notice email each become a yellow candidate with computed Tasks on the review card, de-duplicated when both arrive.
- [ ] The AI signal interpreter reaches ≥ 99% precision at its high threshold per Action type on the labelled corpus, and never produces a green result.
- [ ] Docket build on the synthetic Mid profile meets ≤ 8 h, finds every planted discrepancy, resumes after a kill, and keeps interactive p95 within +10%.
- [ ] Impact preview of a US release over the Mid profile completes in ≤ 15 min, and its rollback restores before-values.
- [ ] Miss detection fires at office-local midnight, and reminders follow moved due dates.
- [ ] Administrators can disable a rule with a preview of affected Tasks, and a manual value is never overwritten silently.
- [ ] Reader isolation: Signals and Billing never load Docketing rows.
- [ ] Static analysis has must-fire and must-not-fire fixtures for every check.
- [ ] Phase 0 notes exist, and D-DK-17 and D-DK-19 are recorded in design §17.
- [ ] BFF publish-size delta and CVE scan are recorded per BFF task, within thresholds.

## Changelog

| Date | Change |
|------|--------|
| 2026-12-08 | Project artifacts and task decomposition generated by `/project-pipeline` (Step 2 Part 2 and Step 3) |
