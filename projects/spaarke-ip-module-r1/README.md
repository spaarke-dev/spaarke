# Spaarke IP Module R1

> **Portfolio**: [Project #3910](https://github.com/spaarke-dev/spaarke/issues/3910) · [Board #2](https://github.com/users/spaarke-dev/projects/2) · Epic [#535](https://github.com/spaarke-dev/spaarke/issues/535) — _registered 2026-12-07 by /project-pipeline_

> **Last Updated**: 2026-12-07
>
> **Status**: In Progress (initialized via `/project-pipeline`; tasks generated, execution not started)

## Overview

This project gives Spaarke IP records:
- the record model for patents, utility models, SPCs, trademarks and designs;
- a family for every right, and one right per office, classified by one plain-language filing type;
- typed links, class and design rows, inventors and ownership, firm reference numbers and renewal records.

The records join the BFF write path, the access model, the regarding pattern and the Console. They are what the sibling rules engine (`spaarke-rules-engine-r1`) computes deadlines and renewals on.

## Quick Links

| Document | Description |
|----------|-------------|
| Project Plan — `plan.md` | Phases, critical path, discovered resources, risks |
| Specification — `spec.md` | FR-01…FR-28, NFR-01…NFR-08 (R1 = phases 0–3) |
| Design — `design.md` | v0.4, all owner decisions D-IP-01…D-IP-14 |
| Tasks — `tasks/TASK-INDEX.md` | Task breakdown, waves and status |
| Operating manual — `CLAUDE.md` | Binding rules, coordination, gotchas |

## Current Status

| Metric | Value |
|--------|-------|
| **Phase** | Development (Phase 0 — Prove, not started) |
| **Progress** | 0% |
| **Target Date** | — |
| **Completed Date** | — |
| **Owner** | Spaarke product owner |

## Problem Statement

Spaarke has no IP records. A firm or legal department cannot run its patent, trademark or design portfolio in Spaarke. The rules engine has no records to compute on. IP intake and the onboarding import have no target schema. The legacy system (Helios) shows the cost of the wrong model:
- separate tables per type;
- free combinations of type, jurisdiction, subtype, route and kind;
- renewal rules spread across reference rows.

## Solution Summary

Records:
- Two new core tables: `sprk_ipfamily`, the access anchor, and `sprk_ipright`, one row per office with a type.
- Child and link tables: classes, design items, inventors, ownership, links and renewals.

Classification and numbering:
- The user picks type, office and one filing type from `sprk_ipfilingtype_ref`. Its hidden codes drive validation and the rules engine.
- Firm reference numbers are assigned in the create write.

Write path and platform:
- Every write goes through the BFF write path (`RecordCreationService`); there are no plugins.
- Access flows from the family through the core-ancestor stamp.
- A family wizard creates child applications as one previewed, idempotent `decision` change set.

Renewals:
- Renewal rows are only the rules engine's output, received through the BFF.
- A stub engine stands in until the engine is live.

## Graduation Criteria

The project is considered **complete** when:

- [ ] The patent family, trademark (with Madrid) and design (with Hague and EU multi-design) worked examples are created through the BFF with no free text, validated, and readable as engine facts (integration tests)
- [ ] Every FR-08 / FR-12 / FR-15 negative case is refused with a stable `errorCode` (unit + integration tests)
- [ ] The family wizard creates a 20-office PCT national phase idempotently in ≤ 5 s server time and writes a Decision Record
- [ ] No family access means no access to its rights and children; an external grant on one right is scoped to it; the core-record pin test passes
- [ ] An inbound email naming an office number files to the right
- [ ] Renewals are created only from (stub) engine output; pay/abandon writes a Decision Record; the module holds no renewal rules
- [ ] The MDA areas and Console create wizard work on dev (UI test)
- [ ] The Phase 0 spike report passes every item
- [ ] The fact contract is agreed with the rules engine and versioned in both projects

## Scope

### In Scope

- Phase 0 Dataverse spike with worked-example fixtures
- IP schema in SpaarkeMaster and office extension of `sprk_CountryRegion_Ref`
- Reference content: 47 filing types, link types (+ "filed together"), stages, offices
- BFF write path and validations, reference numbering, access through the family, regarding wiring, inbound office-mail match
- Family wizard with Field Mapping purpose keys and propagation
- Trademark classes, design items, Madrid/Hague, single-class offices
- Renewal records, the engine-output endpoint, pay/abandon decisions, provider-managed scope
- Rules engine seam with a stub engine
- MDA areas in Matter Management, Console IP section and create wizard, family-wizard code page, admin surfaces
- Optional matter lookup on family and right

### Out of Scope

- Registration requests (Phase 4, r2)
- Automatic matter creation (r2)
- Deadline/renewal computation and rule content (rules engine)
- Customer data import (onboarding project)
- Fees, annuity payment execution, office data feeds
- Proceedings as records; licences, domains, plant varieties, copyright
- Inventor sync from HR systems
- Filing types for offices beyond the generic entries

## Key Decisions

| Decision | Rationale | ADR |
|----------|-----------|-----|
| One `sprk_ipright` per office with a type (D-IP-01) | One write path and one set of wiring; width check passed | ADR-024 |
| Family is the core record; right carries the family stamp (D-IP-05) | Keeps access one hop | ADR-034 |
| One filing type per right carrying hidden codes (D-IP-12) | Ends the legacy combination problem | — |
| No Dataverse plugins; BFF owns every invariant | Write-path architecture | ADR-002 |
| Renewals only from the rules engine (D-IP-04) | One owner for dates | ADR-052 |
| Numbering: firm pattern + `{family}-{office}{seq:2}{suffix}`, fixed (D-IP-13) | Firm docket numbers that never drift | — |

## Risks & Mitigations

| Risk | Impact | Likelihood | Mitigation |
|------|--------|------------|------------|
| Rules engine not live for Phase 3 | Med | High | Seam + stub engine; records work without it (FR-23) |
| BFF hot-path contention with many active worktrees | Med | High | `/conflict-check` before every BFF PR; small, scoped PRs |
| Phase 0 spike fails (hierarchy, keys or stamp) | High | Low | Spike before schema is final; escalate on any fail |
| Access wiring overlaps unified-access-control-r2 | Med | Med | Coordinate core-record and ethical-wall changes with uac-r2 |
| Legacy numbers collide with the pattern on import | Low | Med | Alternate key refuses; listed in the import validation report |

## Dependencies

| Dependency | Type | Status | Notes |
|------------|------|--------|-------|
| `spaarke-rules-engine-r1` | Internal | Design | Fact contract (design §11.1); stub until live |
| `unified-access-control-r2` | Internal | In progress | Core record + ethical-wall root |
| Field Mapping Framework owners | Internal | Pending | Purpose key (shared with rules engine D-DK-23) |
| Email / communication owners | Internal | Ready | Office-number match rung |
| Onboarding import project | Internal | Planned | Loads through this write path |

## Changelog

| Date | Version | Change | Author |
|------|---------|--------|--------|
| 2026-12-07 | 1.0 | Initialized via `/project-pipeline` from spec.md (design v0.4) | Claude Code |

---

*Template version: 1.0 | Based on Spaarke development lifecycle*
