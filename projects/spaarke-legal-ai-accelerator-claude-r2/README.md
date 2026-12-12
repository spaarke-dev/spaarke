# Spaarke Legal AI Accelerator for Claude (r2)

> **Portfolio**: [Project #4225](https://github.com/spaarke-dev/spaarke/issues/4225) · [Board #2](https://github.com/users/spaarke-dev/projects/2) — _registered 2026-12-12 under Epic #421; board fields pending (gh token lacks the `project` scope)_

> **Last Updated**: 2026-12-12
>
> **Status**: In Progress

## Overview

This project ships the Spaarke Legal AI Accelerator for Anthropic's Claude apps. v1 is a standalone "email a zip"
kit: one Claude plugin, `spaarke-legal`, with r1's four skills, positions seeds generated from Spaarke's NDA standard,
and a README. It needs no Spaarke server. It is built by extending r1's build in `src/accelerators/`, not by forking
it.

## Quick Links

| Document | Description |
|----------|-------------|
| Project Plan — [`plan.md`](plan.md) | Phases, critical path, risks |
| Spec — [`spec.md`](spec.md) | Requirements FR-01…FR-12 |
| Design — [`design.md`](design.md) | Design v0.1 |
| Research — [`research.md`](research.md) | Findings, owner decisions, coordination log |
| Tasks — [`tasks/TASK-INDEX.md`](tasks/TASK-INDEX.md) | Task breakdown and status |

## Current Status

| Metric | Value |
|--------|-------|
| **Phase** | Development |
| **Progress** | 0% |
| **Target Date** | — |
| **Completed Date** | — |
| **Owner** | Spaarke (owner) |

## Problem Statement

Spaarke's legal accelerator exists for Microsoft 365 (Copilot Cowork and Word). Lawyers on Claude have no Spaarke
offering. Anthropic's own legal plugins are method only and ship no positions. Without a Claude edition, Spaarke has
no presence on the platform that makes frontier-model vendors an alternative to Harvey or Legora (owner direction
§7.2).

## Solution Summary

Extend r1's build with a Claude target that writes one gated plugin zip from the same source as the Cowork package.
Shared skills get build-time platform tokens, so one skill text serves both platforms. A seed writer generates the
positions files that Anthropic's plugins need from the one NDA standard. Live tests on the owner's Claude account settle
which surfaces work before the README is final.

## Graduation Criteria

The project is considered **complete** when:

- [ ] One build command produces `spaarke-legal-v<version>.zip`, and every Claude zip gate passes (FR-05, FR-06)
- [ ] The Cowork package is byte-identical before and after the platform-token change (FR-04)
- [ ] Both positions seeds regenerate identically from the declared standard (FR-07)
- [ ] No shared skill names a Microsoft or Anthropic legal skill (FR-08)
- [ ] The NDA review runs in Claude chat and Cowork on the owner's account, and `check_outputs.py` passes (FR-01, FR-11)
- [ ] Live tests L1–L8 are recorded, each with its design change or "no change" (FR-01, FR-11)
- [ ] The accelerator suites pass on Python 3.11 and 3.13 in CI (FR-12)
- [ ] accelerator-r1 has reviewed and approved the shared-file PR

## Scope

### In Scope

- Phase 0 spike: live tests L1–L3 on a hand-built test zip
- The Claude build target and zip gates
- Platform tokens in the four shared skills
- Anthropic legal skill names in the `description-handoff` lint
- Generated positions seeds (a `commercial-legal` section and `legal.local.md`)
- The Claude README
- A Python 3.11 CI run; live tests L4–L8

### Out of Scope

- v2 connected mode (server, connector, OAuth, BFF)
- Scheduled work; Foundry-mode Word; commands, agents and hooks
- Bundling or copying Anthropic's plugins or templates
- New practices or skills; the enterprise layer of design doc v0.3

## Key Decisions

| Decision | Rationale | ADR |
|----------|-----------|-----|
| v1 is the sanctioned standalone edition; it single-sources five things with the connected edition | Owner D7, 2026-12-04 | — |
| No disclaimers on outputs; a provenance line only | Owner, D7 amended | — |
| Shared skills name no Microsoft or Anthropic skill | D-A13 rule 4 | — |
| Plugin name `spaarke-legal`; r2 builds the shared changes and r1 reviews them; spike first; section-only seed | Owner, 2026-12-12 (spec Owner Clarifications) | — |
| New gates ship with must-fire and must-not-fire controls | Testing strategy | ADR-038 (`.claude/adr/ADR-038-testing-strategy.md`) |

## Risks & Mitigations

| Risk | Impact | Likelihood | Mitigation |
|------|--------|------------|------------|
| Claude chat runs scripts from another working directory | High | Med | L1 in Phase 0; `{{script_dir}}` token |
| Claude for Word doesn't run scripts | Med | Med | Instruction-only Word steps |
| Anthropic's plugins take Spaarke's tasks | Med | Med | Hold the recommendation; L8 |
| Shared-file changes collide with r1's open PRs #2528 and #3266 | Med | Med | Notice first; r1 reviews; rebase on their merges |
| Mail gateways quarantine `.py` zips | Med | High | Download URL beside the email |

## Dependencies

| Dependency | Type | Status | Notes |
|------------|------|--------|-------|
| `src/accelerators/` on master | Internal | Ready | Merged into this branch 2026-12-12 |
| accelerator-r1 review of shared-file changes | Internal | Pending | Notice first (FR-02) |
| Owner's Claude account for live tests | External | Ready | The owner runs the uploads and sign-ins |
| G6 shared task set (specialist-legal-agents-r1) | Internal | To request | For L8 |

## Team

| Role | Name | Responsibilities |
|------|------|------------------|
| Owner | Spaarke owner | Decisions, live tests, approvals |
| Developer | Claude Code (accelerator-claude-r2) | Implementation |
| Reviewer | accelerator-r1 session | Shared-file review |

## Changelog

| Date | Version | Change | Author |
|------|---------|--------|--------|
| 2026-12-12 | 1.0 | Initialized by project-pipeline | accelerator-claude-r2 |

---

*Template version: 1.0 | Based on Spaarke development lifecycle*
