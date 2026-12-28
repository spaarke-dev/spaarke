# Project Plan: MDA Dark Mode Theme R3

> **Last Updated**: 2026-11-29
> **Status**: Complete (2026-12-11)
> **Spec**: `spec.md` · **Design**: `design.md`

---

## 1. Executive Summary

**Purpose**: Make the Light/Dark choice consistent, findable and portable across every Spaarke surface. Remove the dark-mode defects users see, and move record-launched wizards into Spaarke's themable `SprkModal`.

**Scope**:
- shared-library visual fixes;
- theme module simplification and Dataverse sync;
- surfaces that bypass the module;
- Theme switch reach (ribbon and custom pages);
- record launches in `SprkModal` (conditional on spike A);
- guards and rule documents.

**Estimated effort**: 18–26 days. Phase 6 is about a third of that, and only proceeds if spike A passes.

## 2. Architecture Context

### Design Constraints

- **ADR-021**: Fluent v9, tokens only; the theme is Spaarke's choice, never the OS.
- **ADR-012**: shared UI lives in `@spaarke/ui-components`; React 19 compatible, with React 16/17 verified for PCF consumers.
- **ADR-022**: PCFs use platform React 16/17 and Fluent, bundle no React, and stay under 5 MB.
- **ADR-006** (amended in this project, Path B): ribbon scripts may hand a launch to a form-level wizard host; `sprk_ThemeMenu.js` may save the preference and reload the shell.
- **ADR-050**: one modal shell (`SprkModal` / `WizardShell`); `hideTitle` under platform chrome; no injection into platform chrome; `dismiss="explicit"`, `uiScale`.
- **ADR-051**: canonical thin scrollbar only.
- **ADR-028**: BFF calls from a PCF host go through `@spaarke/auth`.
- **ADR-038**: guard and behaviour tests, no coverage targets.
- `.claude/constraints/theme-consistency.md`: the key is `spaarke-theme`; resolution goes only through `themeStorage`. FR-23 rewrites this file as the single rule statement.

### Key Technical Decisions

| Decision | Rationale | Impact |
|----------|-----------|--------|
| Light/Dark only (D2) | Auto behaved differently per surface | `ThemePreference` narrows; stored `auto` reads light |
| Resolution = stored choice, default light (FR-10) | Navbar/URL guesses disagreed between PCF and code pages | One answer everywhere |
| Sync inside `useTheme` (owner) | No new surface; consumers already use it | Console and LegalWorkspace pass `{ webApi, userId }` |
| One ribbon definition at `{!EntityLogicalName}` template locations (FR-18) | 11 per-entity copies missed every newer table | Spike B proves it first |
| Form-level host mounting `InAppWizardHost` (D1, FR-20) | The only route to a themed, single-header record launch | Spike A gates it; ADR-006 amendment |

### Discovered Resources

**Applicable ADRs**: ADR-006, ADR-012, ADR-021, ADR-022, ADR-028, ADR-038, ADR-050, ADR-051 (concise files in `.claude/adr/`).

**Constraints**: `.claude/constraints/theme-consistency.md`, `.claude/constraints/pcf.md`. BFF is not touched, so `bff-extensions.md` does not apply.

**Applicable skills**:
- `fluent-v9-component`: any Fluent v9 component change;
- `pcf-deploy`: PCF build:prod, pack, import;
- `code-page-deploy`: code page build and upload;
- `ribbon-edit`: ribbon export/import;
- `ui-test`: browser checks of PCF and code pages;
- `adr-check`, `code-review`: quality gates;
- `conflict-check`: hot-path and shared-file overlap.

**Patterns**:
- `.claude/patterns/pcf/theme-management.md`;
- `.claude/patterns/ui/modal-shell.md`;
- `.claude/patterns/ui/record-modal-selection.md`;
- `.claude/patterns/ui/thin-scrollbar.md`;
- `.claude/patterns/ui/wizard-side-pane-lookup-and-email-compose.md`.

**Guides**:
- `docs/guides/PCF-DEPLOYMENT-GUIDE.md`;
- `docs/guides/RIBBON-WORKBENCH-HOW-TO-ADD-BUTTON.md`;
- `docs/guides/DOCUMENT-UPLOAD-WIZARD-INTEGRATION-GUIDE.md`;
- `docs/guides/RECORD-HEADER-PCF-AUTHORING-GUIDE.md`;
- `docs/architecture/ui-dialog-shell-architecture.md`;
- `docs/standards/MODAL-DESIGN-SYSTEM.md`.

**Scripts**:
- `scripts/Build-AllClientComponents.ps1`: shared libraries first, then dependents;
- `scripts/Invoke-PcfBuildProd.ps1`;
- `scripts/Deploy-WizardCodePages.ps1`;
- `scripts/Deploy-AllWebResources.ps1`;
- `scripts/Export-ThemeRibbon.ps1`;
- `infrastructure/dataverse/ribbon/CreatePrivilegeRibbons/Set-CreatePrivilegeRibbon.ps1` (shape to copy);
- `infrastructure/dataverse/ribbon/AccessRibbons/Merge-AccessRibbon.ps1` (merge-from-live);
- `infrastructure/dataverse/ribbon/Test-RibbonExportCurrent.ps1`.

**Reusable code** (verdicts in `notes/reuse-scan.md`):
- `UIC/utils/themeStorage.ts`: `getEffectiveDarkMode`, `setupThemeListener`, `applyMdaTheme`, `syncThemeFromDataverse`, `persistThemeToDataverse`;
- `UIC/hooks/useTheme.ts`: extended with sync;
- `UIC/components/Wizard/InAppWizardHost.tsx` and `UIC/components/WorkspaceShell/wizardLaunchers.ts`: the in-app launch seam;
- `src/client/pcf/MatterHeader/control/MatterHeaderHost.tsx:73-102`: source for `usePcfTheme`;
- `src/client/pcf/CommunicationConversationPanel/.../ConversationModal.tsx`: `SprkModal` inside a PCF;
- `UIC/utils/useWizardPageBootstrap.ts`;
- `UIC/components/ThemeToggle/ThemeToggle.tsx`, `UIC/components/DataGrid/DataGridPageShell.tsx`;
- `UIC/src/__tests__/wizardLookupPatternGuard.test.ts` and `scripts/quality/client-lint/`: the guard patterns.

**Dataverse**: no schema change. `sprk_userpreference` (type `100000003`) is used through the existing functions. Dataverse MCP was unavailable at planning (connection closed); no schema check was needed.

## 3. Implementation Approach

### Phase Structure

```
Phase 0: Evidence and spikes (FR-01..04)        ← dev reads; spikes need the owner's go
Phase 1: Shared-library visual fixes (FR-05..08)
Phase 2: Theme module (FR-09..13)
Phase 3: Surfaces that bypass the module (FR-14..17)
Phase 4: Theme switch reach (FR-18, FR-19)      ← ribbon uses spike B
Phase 5: Guards, rules and records (FR-23..25)
Phase 6: Record launches in SprkModal (FR-20..22) ← only if spike A passes
Deploy:  dev deploy after phases 1–4 and after phase 6 (owner go each time)
Wrap-up: 090
```

### Critical Path

- Phase 1 and Phase 2 can start at once; they touch different files.
- Phase 3's PCF work (`usePcfTheme`) needs Phase 2's resolution rule.
- Phase 4 ribbon (FR-18) needs spike B (FR-04) and the FR-02 export.
- Phase 2 opens with ADR-006 revision 2.2 (theme-menu allowance, task 024), which merges in task 020's PR.
- Phase 6 needs spike A (FR-03) and the Phase 1 header fixes. ADR-006 revision 2.3 (form host) merges with FR-20.
- Phase 5 guards need Phases 1–3 done, so their baselines are small.

**High-risk items**:
- spike A (platform React/Fluent under a PCF host, bundle size, ribbon-to-host hand-off);
- the ribbon import across every table (shared entity ribbons; uac-r2 gate);
- the shared-library rebuild fan-out (every bundling code page and PCF).

## 4. Phase Breakdown

### Phase 0: Evidence and spikes ✅
**Objectives**: settle the unknowns that decide phases 4 and 6, and the #3360 cause.
**Deliverables**:
- [x] `notes/spikes/event-wizard-palette.md` (FR-01)
- [x] ApplicationRibbon export in source (FR-02)
- [x] `notes/spikes/spike-a-form-host.md` with 6 answers and a verdict (FR-03)
- [x] `notes/spikes/spike-b-template-ribbon.md` (FR-04)

**Inputs**: dev access, owner go for spike imports. **Outputs**: verdicts that gate FR-18, FR-20, FR-21 and FR-22.

### Phase 1: Shared-library visual fixes ✅
**Deliverables**:
- [x] `WizardStepHeader`, with the 5 broken steps migrated (FR-05)
- [x] `color-scheme` on every shared resolution path (FR-06)
- [x] Canonical thin scrollbars on the listed scrollers (FR-07)
- [x] Tokens at the listed hard-coded sites (FR-08)

### Phase 2: Theme module ✅
**Deliverables**:
- [x] ADR-006 revision 2.2: the named `sprk_ThemeMenu.js` allowance, concise and full, merged in task 020's PR (FR-23, ADR Tensions row 2)
- [x] `ThemePreference = 'light' | 'dark'`; Auto gone from all UI (FR-09)
- [x] One resolution rule (FR-10)
- [x] `useTheme({ webApi, userId })` sync, wired in the Console and LegalWorkspace; ribbon persists before reload (FR-11)
- [x] `applyMdaTheme` as the single routine, MDA-only; `sprk_ThemeMenu.js` parity test (FR-12)
- [x] Guarded storage, GUID check, stray detectors folded (FR-13)
- [x] Header logo black in Light, white in Dark (FR-26)

### Phase 3: Surfaces that bypass the module ✅
**Deliverables**:
- [x] DocumentUploadWizard on `useWizardPageBootstrap`; `spaarke_theme` gone (FR-14)
- [x] No `prefers-color-scheme` outside the Office add-ins (FR-15)
- [x] `usePcfTheme` in `pcf-safe`, adopted by 8 PCFs (FR-16)
- [x] VisualHost "+" titles (FR-17)

### Phase 4: Theme switch reach ✅
**Deliverables**:
- [x] Single ribbon definition and its dry-run/-Apply/-Verify script; stale sources removed (FR-18)
- [x] Dev import (owner go), RibbonDiff re-export
- [x] `ThemeToggle` on every full-page code page; none when embedded (FR-19)

### Phase 5: Guards, rules and records ✅
**Deliverables**:
- [x] Source-scan guards with must-fire controls and baselines (FR-24)
- [x] One theme rule statement; pattern files, ADR-021 table and docs aligned (FR-23)
- [x] r2 status correction (FR-25)

### Phase 6: Record launches in `SprkModal` (conditional on FR-03 passing) ✅
**Deliverables**:
- [x] Form-level host mounting `InAppWizardHost` (FR-20)
- [x] Ribbon scripts and VisualHost "+" route in-app, with a `navigateTo` fallback (FR-20)
- [x] ADR-006 revision 2.3 (form host), concise and full (FR-23, ADR Tensions row 1)
- [x] Home-grid "New" decision recorded and implemented (FR-21)
- [x] ~~Fluent pin, only if FR-01 shows drift (FR-22)~~ — not needed: no drift (task 064 cancelled by its own rule)

## 5. Dependencies

### External Dependencies
- Dataverse dev: read-only exports; owner-gated imports and deploys.
- uac-r2 owns the entity-ribbon merge tooling and its sequencing.
- Platform behaviour as verified 2026-11-29: the frame cannot be themed, MDA dark mode is unsupported, and the URL flag is undocumented.

### Internal Dependencies
- `@spaarke/ui-components` (UIC): every change fans out to the code pages and PCFs that bundle it (NFR-07).
- Draft PR #1293 edits UIC Jest tests and `jest.setup.js` (soft overlap).
- `src/solutions/SpaarkeAi/src/App.tsx` is a hot path shared with other SpaarkeAi projects; r3's change is narrow (toggle plus sync).

## 6. Testing Strategy

- **Unit (Jest, UIC)**:
  - `WizardStepHeader` render;
  - theme resolution, sync and persist (newer-wins, no echo, timeout), `applyMdaTheme` (fragment, existing flags, non-MDA host), blocked storage, invalid `userId`;
  - `usePcfTheme` cleanup;
  - the `sprk_ThemeMenu.js` parity test.
- **Guards (FR-24)**: source scans with must-fire and must-not-fire controls and ratchet baselines.
- **Builds**: UIC build; `npm run build:prod` for every changed PCF, with each bundle under 5 MB; code-page builds.
- **Live checks on dev (owner go)**: `ui-test` passes in both themes and both OS modes over the FR-05–FR-20 surfaces; the ribbon `-Verify`; a two-profile sync check.

## 7. Acceptance Criteria

### Technical Acceptance
- [x] Spec Success Criteria 1–10 met, each by its stated verification method.
- [x] No hex/rgb/named colour in changed UI; no `prefers-color-scheme` outside the Office add-ins; no `spaarke_theme`.
- [x] Every changed PCF under 5 MB on platform React; every bundling consumer rebuilt and deployed to dev.

### Business Acceptance
- [x] A user on any main page can switch the theme, and every Spaarke surface follows it.
- [x] Record-launched wizards look the same as Console-launched ones (if spike A passed).

## 8. Risk Register

| Risk | Likelihood | Impact | Mitigation |
|------|-----------|--------|------------|
| Spike A fails (React 16/17, bundle, hand-off) | Medium | High | Phase 6 stops and D1 goes back to the owner; phases 0–5 still deliver |
| Template-location ribbon doesn't render on some tables | Medium | Medium | Spike B first; per-entity fallback through the merge script |
| Ribbon import clobbers other entity actions | Low | High | Merge from live (AccessRibbons approach); `-Verify`; uac-r2 gate |
| Shared-library change breaks a consumer not rebuilt | Medium | Medium | Rebuild list from the import graph at the time (NFR-07) |
| SpaarkeAi `App.tsx` conflicts with other projects | Low | Low | Narrow edit; `/conflict-check` before the PR |
| Removing Auto surprises users who chose it | Low | Low | Stored `auto` renders light; one click to change |

## 9. Next Steps

1. `task-create` decomposes this plan into POML tasks (`tasks/TASK-INDEX.md`).
2. Register the project on GitHub (project-pipeline Step 4.2).
3. Start Phase 0 evidence tasks and Phases 1–2 in parallel; spikes wait for the owner's go.
