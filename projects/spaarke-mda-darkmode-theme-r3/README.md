# MDA Dark Mode Theme R3

> **Portfolio**: [Project #3375](https://github.com/spaarke-dev/spaarke/issues/3375) · [Board #2](https://github.com/users/spaarke-dev/projects/2) · Epic [#1299](https://github.com/spaarke-dev/spaarke/issues/1299) — _registered 2026-11-29 by /project-pipeline_

> **Last Updated**: 2026-12-11
>
> **Status**: Complete

## Overview

R3 makes Spaarke's Light/Dark choice consistent and easy to find. It puts the switch on every main page, fixes the dark-mode defects users see, and makes the choice follow the user across devices. It also opens record-launched wizards in Spaarke's own themable modal, once a spike proves that works. It follows `mda-darkmode-theme` (r1) and `spaarke-mda-darkmode-theme-r2`; the alignment with both is in `design.md`.

## Quick Links

| Document | Description |
|----------|-------------|
| Project Plan — `plan.md` | Phases, critical path, risks |
| Specification — `spec.md` | FR-01..FR-26, NFR-01..NFR-07, ADR tensions |
| Design — `design.md` | Owner decisions D1–D5, r1/r2 alignment |
| Tasks — `tasks/TASK-INDEX.md` | Task breakdown and status |
| Review findings — `notes/theme-review-findings-2026-11-29.md` | F1–F15 with file:line evidence |

## Current Status

| Metric | Value |
|--------|-------|
| **Phase** | Complete |
| **Progress** | 100% |
| **Target Date** | — |
| **Completed Date** | 2026-12-11 |
| **Owner** | Spaarke product engineering |

## Problem Statement

Users can't find the Theme switch on most pages: only 11 tables carry it, and no full-page custom page does. Record-launched wizards open in the light platform dialog frame, and five wizards run the step title and subtitle together on one line (#3358). Several surfaces ignore the stored choice: they follow the OS theme, read a misspelt storage key, or don't update live. Native scrollbars and form controls stay light in dark mode. The "Auto" option behaves differently on different surfaces, and the Dataverse sync that should carry the choice across devices never runs where users are.

## Solution Summary

Fix the shared library first: step headers, `color-scheme`, thin scrollbars and tokens. Then simplify the theme module to Light/Dark resolved from the stored choice, with working Dataverse sync through `useTheme` and one URL-flag routine. Move the bypassing surfaces onto the module. Put the switch on every table's views and main forms through one ribbon definition, and on every full-page code page. If spike A passes, mount the existing `InAppWizardHost` on main forms, so record launches open in `SprkModal` and `navigateTo` stays as the fallback. Guards and one rule document hold the result.

## Graduation Criteria

The project is considered **complete** when:

- [x] Every entity view and main form, and every full-page code page, has the Light/Dark switch; subgrids, wizards, modals and embedded surfaces have none (spec SC-1) — verification-phase-1-4.md
- [x] No surface offers "Auto", and a stored `auto` renders light (SC-2) — verification-phase-1-4.md
- [x] With Dark chosen, every Spaarke surface renders dark, including native scrollbars and controls; with Light, everything is light even with the OS dark (SC-3) — verification-phase-1-4.md (D-046-1 fixed, rechecked 2026-12-10)
- [x] Wizard step titles and subtitles sit on separate lines in all 24 step files (SC-4) — verification-phase-1-4.md
- [x] A Dark choice on one device appears on another after one load; a stale Dataverse value never overrides a newer local choice (SC-5) — verification-phase-1-4.md (one-profile simulation)
- [x] Record-launched create wizards open in `SprkModal` with one header, and fall back to `navigateTo` without the host, if spike A passed (SC-6) — spike A passed; verification-phase-6.md
- [x] The FR-24 guards run in CI and each fires on its control (SC-7, SC-8) — themeGuards.test.ts runs in the shared-library jest suite in CI; task 050
- [x] The rule documents agree; the ADR-006 amendment and ADR-021 table are merged (SC-9) — tasks 051, 062; ADR-006 rev 2.4 and ADR-021 rev 1.4 on master
- [x] r2's status files reflect the deployed state (SC-10) — task 052
- [x] The header logo is black in Light and white in Dark (SC-11) — verification-phase-1-4.md

## Scope

### In Scope

- Shared-library visual fixes: `WizardStepHeader`, `color-scheme`, thin scrollbars, tokens
- Theme module: remove Auto, one resolution rule, Dataverse sync via `useTheme`, one URL-flag routine, robustness
- Surfaces that bypass the module: DocumentUploadWizard, SpeDocumentViewer, EventCommands dialogs, `sprk_todo_hide_tabnav.js`, 8 PCFs without a listener
- Theme switch reach: one ribbon definition (HomepageGrid + Form on every table), `ThemeToggle` on full-page code pages
- Record launches in `SprkModal` (spikes A and B, then rollout) and the ADR-006 amendment
- Guards, one theme rule statement, docs, r2 status correction, #3360 palette evidence

### Out of Scope

- Theming the MDA shell, header, navigation or the `navigateTo` frame (no injection into platform chrome)
- Brand themes, new high-contrast work, the SPE preview iframe, Office add-ins
- ebilling-r1 items (#3359, the Invoice Review correction wizard) and smart-todo-r3 ribbon cleanup
- The Theme switch inside wizards, modals, side panes, subgrids or embedded components
- Migration of stored `auto` values; deployment to test or production

## Key Decisions

| Decision | Choice | Record |
|----------|--------|--------|
| D1 platform dialog frame | Known limit; record launches move to `SprkModal` if spike A passes | `design.md`, spec FR-03/FR-20 |
| D2 Auto | Removed | spec FR-09 |
| D3 switch placement | Views, main forms, full-page custom pages only | spec FR-18/FR-19 |
| D4 palette | Stock Fluent | spec FR-23 |
| D5 delivery | Separate project, aligned with r1/r2 | `design.md` |
| ADR-006 | Amended (Path B): form-level wizard host + theme-menu allowance | spec ADR Tensions |
| Theme sync | Extend `useTheme`, no new hook | spec FR-11 |

Full log: `notes/decisions.md`.

## Changelog

| Date | Change |
|------|--------|
| 2026-11-29 | Project created by /project-pipeline (36 tasks). |
| 2026-12-11 | Project complete. All graduation criteria pass; 064 cancelled by its own rule (no Fluent drift). Pre-close issue sweep: stale ribbon sources removed, ThemeEnforcer retired (dev and source), VisualHost charts follow the theme (1.4.46 on dev), worklist hover contrast fixed. |
