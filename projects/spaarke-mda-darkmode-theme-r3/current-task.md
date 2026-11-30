# Current Task — spaarke-mda-darkmode-theme-r3

## Status: Step 5, Wave 1 done except task 001's browser step (2026-11-29)
## Worktree / branch: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (no PR yet)

## State
- 33 POMLs; lint clean; no status drift. Project #3375 (Epic #1299).
- Done in Wave 1, one commit each: 002 (`c4dd93ee5b`), 010 (`81aecc3926`), 011 (`3f87af404c`), 012 (`0a3a538fdf`), 013 (`7703b966cc`).
- Verified: UIC `npm run build`; full UIC jest (535 suites, 7,943 tests; 2 load timeouts pass alone); `build:prod` for CommunicationConnections, RegardingResolver, SpeDocumentViewer; `vite build` for DocumentUploadWizard, FindSimilarCodePage, sprk_communicationconversationpage. Nothing deployed.
- 011 changed in review: `resolveCodePageTheme()` itself sets `color-scheme`, so every code page gets it (FR-06). The per-hook effects were removed. Task 020 rewrites the resolver body: keep the `applyColorScheme` call in the exported wrapper.
- Follow-ups done: CAPABILITY-INDEX row 21 names `WizardStepHeader`; tasks 004 and 040 must keep the global SidePaneManager and SprkChat actions; #3393 filed (SprkChat button location, DI-002).

## Task 001 (in progress, main session)
- Static evidence is done: CreateEventWizard Fluent 9.73.4, SpaarkeAi 9.73.8, tokens 1.0.0-alpha.23 in both; the dev `sprk_createeventwizard` is current.
- Browser step WAITS for the owner to sign in to dev in the browser pane. Then: set Dark, open the Event wizard from Console Quick Start and from Matter Create Event, read `getComputedStyle(.fui-FluentProvider)` tokens, write `notes/spikes/event-wizard-palette.md`.

## Next
- Wave 2 = 020, 033, 052, plus 024 in the main session (it goes in 020's PR).

## Open owner questions
- Sign in to dev in the browser pane, for task 001.
- Later: home-grid "New" (063) and host choice (spike A). Spikes 003 and 004 need the owner present for dev writes.

## Gotchas
- A fresh worktree needs `npm install` at the repo root, `src/client/pcf`, `Spaarke.Auth` and `Spaarke.Communication.Components` before commits (lint-staged) and PCF builds work. Restore the lock files the installs rewrite.
- Build `Spaarke.Auth` before the UIC build.
- `sprk_spaarkefulllogoSVG` is grey in source; the black logo already exists (C05).
- Use a Python file in the scratchpad for bulk edits; `/tmp` differs between bash and Python on Windows.
