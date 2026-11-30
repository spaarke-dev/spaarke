# Current Task — spaarke-mda-darkmode-theme-r3

## Status: Step 5, Waves 1 and 2 done (2026-11-30)
## Worktree / branch: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (no PR yet)

## State
- 33 POMLs; lint clean; no status drift. Project #3375 (Epic #1299). 10 done, 1 cancelled (064).
- Wave 1: 001 (spike note `c46d3d635e`), 002 (`c4dd93ee5b`), 010 (`81aecc3926`), 011 (`3f87af404c`), 012 (`0a3a538fdf`), 013 (`7703b966cc`).
- Wave 2: 052 (`9465ceeb8b`), 024 ADR-006 revision 2.2 (`a59fcaf32b`), 020 remove Auto (`a3ae4c8a43`), 033 VisualHost titles (`0ba54cb54f`).
- Verified for Wave 2: UIC `npm run build`; full UIC jest 7,955 of 7,956 (Worklist "#2658" load timeout, passes alone twice); ArchTests WebResourceMirrorParity 28 of 28; VisualHost `build:prod` (bundle 788,832 bytes). Nothing deployed.
- 020 and 024 must merge in the same PR (ADR-006 revision 2.2 carries the theme-menu allowance).
- 020 changed one ebilling-r1 test case (Worklist invoice review: dark URL flag with nothing stored now expects light). Tell ebilling-r1 in the PR.
- `.claude/constraints/theme-consistency.md` still describes the old cascade: task 051 owns it.
- Task 001: Event wizard palette EQUAL in both hosts; cause is the light platform frame title bar (D1) and Next-button state. Task 064 cancelled.

## Next
- Wave 3 = 021, 030, 031, 032 (prerequisites 020, 011, 012, 013 all done). 021 is opus and a SpaarkeAi hot path; 032 is opus and spans 8 PCFs.
- Then the serial chain 022 → 023 → 042, with 025 after 022.

## Open owner questions
- Home-grid "New" (063) and host choice (spike A). Spikes 003 and 004 need the owner present for dev writes.

## Gotchas
- A fresh worktree needs `npm install` at the repo root, `src/client/pcf`, `Spaarke.Auth`, `Spaarke.Communication.Components` and `Spaarke.Visuals` before commits (lint-staged) and PCF builds work. Restore the lock files the installs rewrite.
- Build `Spaarke.Auth` before the UIC build. VisualHost builds against the UIC: don't build it while the UIC is rebuilding.
- `sprk_spaarkefulllogoSVG` is grey in source; the black logo already exists (C05).
- Use a Python file in the scratchpad for bulk edits; `/tmp` differs between bash and Python on Windows.
- The dev Console Quick Start has no Create Event; Console wizard palette checks can use any in-app wizard (same provider).
