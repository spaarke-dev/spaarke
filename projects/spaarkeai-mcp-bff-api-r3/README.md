# Spaarke MCP r3 — create, view and update records from Copilot

> **Portfolio**: [Project #4221](https://github.com/spaarke-dev/spaarke/issues/4221) · Epic: [#421](https://github.com/spaarke-dev/spaarke/issues/421) · [Portfolio board view](https://github.com/users/spaarke-dev/projects/2)
> **Branch:** `work/spaarkeai-mcp-bff-api-r3` · **Worktree:** `C:/code_files/spaarke-wt-spaarkeai-mcp-bff-api-r3`
> **Builds on:** `spaarkeai-mcp-bff-api-r1` and `-r2` (the MCP server in the BFF and its Ask tools).

> **Last Updated**: 2026-12-30
>
> **Status**: Complete

## Overview

This project lets Spaarke for Microsoft 365 Copilot create, view and update Spaarke matters and projects, in Copilot Chat and Cowork. It adds three model-visible tools, five app-only tools and two MCP App widgets to the existing `/mcp/legal-operations` server. Every write happens only when the user presses Create or Save in a widget, runs as the signed-in user, and goes through the server services the Console uses.

## Quick Links

| Document | Description |
|----------|-------------|
| Project Plan — `plan.md` | Phases, dependencies, risks |
| Spec — `spec.md` | AI implementation specification (19 FRs, 10 NFRs) |
| Design — `design.md` | The owner-reviewed design (v0.5) |
| Decisions — `notes/decisions.md` | Owner answers D-001 to D-005 |
| Tasks — `tasks/TASK-INDEX.md` | Task breakdown and status |

## Current Status

| Metric | Value |
|--------|-------|
| **Phase** | Complete |
| **Progress** | 100% |
| **Target Date** | — |
| **Completed Date** | 2026-12-30 |
| **Owner** | Spaarke (solo owner) |

## Problem Statement

Copilot can read most of Spaarke (25 tools from mcp-r1 and mcp-r2) but cannot create a matter or project or change one. Users must leave Copilot and open the Console for these everyday actions, and a file they are discussing in Cowork cannot be used to fill in a new record.

## Solution Summary

- **Create:** `spaarke_create_record` stages a draft with the user's hints and up to 30 MB of files. The Console's own Create Matter or Create Project wizard opens in a Copilot widget. An `sdap-jobs` background job pre-fills it with visible progress, and the user presses Create.
- **View:** `spaarke_show_record` opens a read-only summary card in an Adaptive Card style.
- **Update:** `spaarke_update_record` stages field changes from the user's words or a file. A confirm card shows only the changed fields, and the user presses Save. A new `RecordUpdateService`, extracted from the Console chat's update handler, owns the update rules.

## Graduation Criteria

The project is considered **complete** when:

- [x] A matter and a project are created from Cowork with an attached file: pre-filled with progress shown, the user presses Create, and the file is saved as a document on the new record (dev E2E).
- [x] A matter is created from Chat from text only (dev E2E).
- [x] Pre-fill p95 ≤ 15 s for a typical file, or the owner accepts the gap measured in Phase 0. *12.4 s for one file (9 runs). Not met for 5 files of 30.9 MB: 20.7 s, 39.3 s with four at once (`notes/prefill-baseline.md` section 11).*
- [x] "Show matter X" shows the summary card in Chat and Cowork.
- [x] "Update the title to …" and "assign it to …" save after Save. "Change the assigned attorney" is refused as not editable, and a concurrent change is refused with `record.changed`.
- [x] An update from a file in Cowork proposes the pre-fill fields and asks the file question; the file is saved only on Yes.
- [x] No model-visible tool writes to Dataverse (tool tests and the ledger ArchTest).
- [x] The Console chat's update behaviour and the Console wizards are unchanged (frozen-bytes tests; existing wizard tests unchanged and green).
- [x] The routing eval meets r2's FR-17 bar for the 3 new tools and the controls. *Second run, after a change to one description; run as the owner's account, not a non-admin test user.*
- [x] The conformance host is green, the kill switch turns everything off, and logs and model text carry no sentinel value. *Shown by tests, not by switching DEV off.*
- [x] The publish-size delta and CVE check are recorded on each BFF task; widget bundles are under 3 MB.

## Scope

### In Scope

- Matter and project records, in Copilot Chat and Cowork.
- Tools: `spaarke_create_record`, `spaarke_show_record`, `spaarke_update_record` (model-visible); `spaarke_get_record_draft`, `spaarke_get_record_card`, `spaarke_search_record_lookup`, `spaarke_commit_record_create`, `spaarke_save_record_changes` (app-only).
- Widgets: `spaarke-record-create` (the Create wizard) and `spaarke-record-card` (summary and confirm modes).
- Supporting: `RecordFieldSets`, a Redis draft store, a pre-fill job on `sdap-jobs`, `RecordUpdateService`, a reusable staged-file persist service, the MCP request-body limit raise, wizard seam fixes and a hide-Next-Steps prop, a routing eval, docs.

### Out of Scope

- Full record-edit forms; these widgets in the Console or the External Access SPA.
- Delete, bulk operations, secure-from-creation roots, access-control changes, invoices.
- A new REST update route, a second MCP route or connector.
- Updating Assigned Attorney, Paralegal, Law Firm or Assigned To External (the Create wizard keeps setting them as today).
- Sending files from Copilot Chat to a tool (Chat is text only, owner Q9).
- Work assignments, more record types, a wider extraction Action (Phase 3, separate decisions).

## Key Decisions

| Decision | Rationale | ADR |
|----------|-----------|-----|
| Update tools wrap a shared `RecordUpdateService`; no REST route (D-003) | One owner of the update rules for chat and Copilot | Project exception, path A (spec ADR Tensions) |
| Pre-fill runs as an `IJobHandler` on `sdap-jobs` (D-004) | No tool call waits on the AI; survives a restart | ADR-004, ADR-052 (path C) |
| Drafts with files cached in Redis for 4 h (D-004) | Files move from the model call to the job and the widget | ADR-009, ADR-015 (owner approval) |
| Assigned To = `sprk_assignedtointernal` (D-005) | Matter and project have no plain Assigned To column | — |

## Risks & Mitigations

| Risk | Impact | Likelihood | Mitigation |
|------|--------|------------|------------|
| Create-wizard bundle too large for a widget (3 MB) | High | Med | Measure first in the widget task; lazy-load steps |
| Wizard seam gaps beyond the three found | Med | Med | Run the wizard in a harness with a fake `IDataService` before wiring tools |
| Pre-fill slower than 15 s p95 | Med | Med | Phase 0 baseline; consolidation-r1 owns the levers |
| `RecordUpdateService` extraction changes chat behaviour | High | Low | Frozen-bytes tests written before the move |
| Routing overlap with `find_records` / `get_matter_summary` | Med | Med | Routing eval each phase; `spaarke-records` skill if needed |
| mcp-r2 still owns `Api/Mcp/**` | Med | High | Agree file ownership per task with mcp-r2 |

## Dependencies

| Dependency | Type | Status | Notes |
|------------|------|--------|-------|
| mcp-r2 file ownership of `Api/Mcp/**`, ledger, widget transport | Internal | Done | mcp-r2 is complete; it confirmed the state on 2026-12-30 |
| consolidation-r1 pre-fill entry point (tenant + staged files) | Internal | Done | `AnalyzeStagedFilesAsync` |
| uac-r2 caller-path review and `$ref` decision | Internal | Done | Link route in the BFF (task 028) |
| Dev deploys | Internal | Done | Through the release coordinator since 2026-12-23 |
| Copilot Chat / Cowork file behaviour | External | Done | `notes/spikes/host-file-spikes.md` |

## Team

| Role | Name | Responsibilities |
|------|------|------------------|
| Owner | Spaarke owner | Decisions, tenant actions, deploy go |
| Developer | Claude Code sessions | Implementation |
| Reviewer | uac-r2 session, adversarial reviewer | Caller-path and code review |

## Changelog

| Date | Version | Change | Author |
|------|---------|--------|--------|
| 2026-12-12 | 1.0 | Initialized by `/project-pipeline` | Claude Code |
| 2026-12-30 | 2.0 | Complete: all tasks done; open follow-ups in `notes/defer-issues.md` | Claude Code |
