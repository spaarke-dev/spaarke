# Task 024 notes: ADR-006 revision 2.2 (theme-menu allowance)

- Step 1 check: `sprk_ThemeMenu.js` at HEAD does exactly items (a)–(d): it writes `spaarke-theme` to `localStorage`, saves to `sprk_userpreference` through `Xrm.WebApi` (`persistToDataverse`), reloads the top window with the theme URL flag (`setTheme`, and `init` through the `isEnabled` enable rule), and swaps the header logo `src` (`updateLogo`, `initLogo`). Tasks 020–022 and 025 add nothing beyond these, so no escalation.
- Full ADR: new Allowed Web Resources row; new Exceptions rule **1a** (numbered 1a so the existing "rule 2" citations stay valid); rule 1 now says 1a is the only exception; one AI-guidance line; Revision History 2.2.
- Concise ADR: status line, Last Updated, surface-table cell, MUST and MUST NOT edits, and a short amendment note. 122 lines.
- `.claude/adr/INDEX.md`: ADR-006 status cell.
- `scripts/quality/Test-InstructionPaths.ps1`: 18 missing paths, baseline 18, new 0.
- PR: these files ride in the same PR as task 020 (branch `work/spaarke-mda-darkmode-theme-r3`). That PR must not merge without them.
- No form-level host wording (task 062, revision 2.3). No person named.
