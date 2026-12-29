> **Portfolio**: GitHub Issue [#3911](https://github.com/spaarke-dev/spaarke/issues/3911) · Epic: [#1300](https://github.com/spaarke-dev/spaarke/issues/1300) · Status: Active (initialized; execution not started) · [Portfolio board view](https://github.com/users/spaarke-dev/projects/2)

# Spaarke Data Onboarding R1

> **Last Updated**: 2026-12-07
>
> **Status**: In Progress (planned; execution not started)

## Overview

One pipeline brings a new customer's existing records into Spaarke at volume, for law firms and corporate legal departments alike:
- extract into staging;
- map, translate and validate outside Dataverse;
- get the customer's sign-off;
- bulk-load through a shared write path that applies the same rules as the BFF.

Every migrated row carries its source key, batch and lineage. Loads can be re-run, rolled back, kept quiet towards notifications and AI jobs, and corrected. The project supersedes Data CLI Phase 3.

## Quick Links

| Document | Description |
|----------|-------------|
| Project Plan — `plan.md` | Phases, WBS, risks |
| Spec — `spec.md` | FR-01 to FR-32, NFR-01 to NFR-11 |
| Design — `design.md` | Narrative design v0.2 and owner decisions |
| Tasks — `tasks/TASK-INDEX.md` | Task breakdown and status |
| Research — `notes/research-dataverse-bulk-load-2026-12.md` | Microsoft best practice for Dataverse bulk loads |
| Reuse scan — `notes/reuse-scan.md` | Existing components each capability extends |

## Current Status

| Metric | Value |
|--------|-------|
| **Phase** | Development (Phase 0 next) |
| **Progress** | 0% |
| **Target Date** | — |
| **Completed Date** | — |
| **Owner** | Spaarke platform team |

## Problem Statement

Spaarke has no repeatable way to bring a customer's existing matters, contacts, organisations, document records, history, old docket and IP records in at volume. A mid-sized IP firm holds about 138,000 IP assets and about 1.4M history rows. Hand loads are slow. They also bypass the write-path rules, fire notifications and AI jobs for historic data, and cannot be traced, corrected or reversed.

The hardest part of every migration is translating the old docketing system's action and task names into Spaarke's vocabulary. Get it wrong and the docket build and users' trust break in week one.

## Solution Summary

A Container Apps Job per stamp runs the stages, and staging holds customer data in Blob storage or in a per-customer Azure SQL repository. Mapping definitions are versioned and use a closed set of transforms. A docket crosswalk translates legacy codes, and the customer signs it off on its own. Loading uses `CreateMultiple`/`UpsertMultiple` through a shared bulk writer in `Spaarke.Dataverse`, which runs the write-path owners' extracted invariants. Batches carry a marker, so reactive consumers skip them until release, and a verified batch signals the rules engine's docket build.

## Graduation Criteria

The project is considered **complete** when:

- [ ] A Mid synthetic batch goes from extract to Verified within 8 h, with interactive BFF p95 latency rising no more than 10% (NFR-01, NFR-04).
- [ ] Re-running a loaded batch changes 0 rows; a killed run resumes with no duplicates or gaps (FR-14).
- [ ] Every planted data defect and docket naming variant shows up in the validation report and the crosswalk profile (FR-09, FR-21).
- [ ] A Main batch is blocked by an unsigned or incomplete crosswalk, and by an unapproved report (FR-03, FR-22).
- [ ] Zero notifications, reminders, To Do items or profile jobs fire from an unreleased batch; the guard ArchTest is green (FR-19).
- [ ] A one-value mapping change corrects exactly the affected rows and leaves user edits alone (FR-27).
- [ ] Parity tests show the single and bulk paths accept and reject the same rows (FR-15).
- [ ] The rules engine's docket build starts from `ImportBatchLoaded` and reads the crosswalk (FR-18, FR-24).
- [ ] A second person rehearses the runbook successfully (FR-30); all tests pass with no regressions.

## Scope

### In Scope

- A staged pipeline with a customer approval gate, and Pre-load, Main, Delta and Correction batches.
- A mapping and transformation layer, a validation report, and extensibility registries.
- The legacy docket crosswalk (profiling, suggestions, sign-off, preserved labels) and the old docket import.
- Landing columns and alternate keys, `sprk_importbatch`, the shared bulk writer and invariant extraction (WP-7 amendment).
- Lineage and Correction batches, `MigrationGuard`, batch signals, and rollback.
- Blob and Azure SQL staging, the `Sprk.Onboarding.Job` host, and the migration identity.
- Document **records** only, marked "content not migrated".
- Phase 0: research and a measured volume test.

### Out of Scope

- Document and file content (r2), and the docket build itself (rules engine).
- Continuous sync, direct API extraction, and named source templates until the source systems are known (D-ON-04).
- The IP record model (`spaarke-ip-module-r1`), a self-service UI or Console screen, demo data, and export.

## Key Decisions

| Decision | Rationale | ADR |
|----------|-----------|-----|
| Supersede Data CLI Phase 3 (D-ON-01) | One server-side pipeline; the CLI keeps demo and test data | — |
| Container Apps Job, own identity (D-ON-05) | Hours of heavy work, raw customer data, isolation from interactive traffic | ADR-052 (`.claude/adr/ADR-052-workload-placement.md`) |
| Amend WP-7 for a bulk path outside the BFF (D-ON-14) | The bulk path runs the same invariant owners | ADR-002 (`.claude/adr/ADR-002-thin-plugins.md`) |
| Both staging stores (D-ON-06) | Blob for efficiency; SQL gives the customer an ongoing repository | ADR-028 |
| Old docket and crosswalk in R1 (owner, 2026-12-07) | Legacy naming translation is the hardest migration problem | — |

## Risks & Mitigations

| Risk | Impact | Likelihood | Mitigation |
|------|--------|------------|------------|
| Throughput falls short of the window | High | Med | Phase 0 measures first; pre-load plus delta; tune batch size and DOP |
| Crosswalk mis-maps legacy docket names | High | High | Profiling, offset evidence, a separate sign-off gate, 100% open-task coverage |
| Invariant extraction collides with `field-mapping-server-write-path-r1` | Med | High | Sequence after its `RecordCreationService` lands; reconcile-only fallback |
| Microsoft enforces the request entitlement during a load | High | Low | Written position before the first customer load |
| Imported history fires as live work | High | Med | `MigrationGuard` in every consumer, enforced by an ArchTest |

## Dependencies

| Dependency | Type | Status | Notes |
|------------|------|--------|-------|
| WP-7 amendment | Internal | Pending | Agreed with write-path owners and rules engine |
| `field-mapping-server-write-path-r1` | Internal | In progress | Owns `RecordCreationService` changes |
| `spaarke-rules-engine-r1` | Internal | Design | Consumes `ImportBatchLoaded` and the crosswalk; owns the target vocabulary |
| `spaarke-ip-module-r1` | Internal | Design | IP schema before the IP records phase |
| `customer-provisioning-orchestration-r1` | Internal | In progress | Bicep wiring per stamp |
| Microsoft account team | External | Not started | Request-entitlement position (D-ON-11) |
| Customer-sized dev environment | External | Not started | D-ON-09 |

## Team

| Role | Name | Responsibilities |
|------|------|------------------|
| Owner | Spaarke owner | Decisions, approvals, live changes |
| Developer | Claude Code sessions | Implementation via task-execute |
| Reviewer | Owner + code-review skill | Code and design review |

## Changelog

| Date | Version | Change | Author |
|------|---------|--------|--------|
| 2026-12-07 | 1.0 | Initialized by project-pipeline from spec.md | Claude Code |

---

*Template version: 1.0 | Based on Spaarke development lifecycle*
