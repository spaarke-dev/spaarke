# Task 013 notes: hard-coded colours to tokens

Edits (uncommitted):
- regardingRowStyles.ts: fieldLabel -> colorNeutralForeground3, recordName -> colorNeutralForeground1; header and inline comments no longer state the ADR-021 exception.
- CommunicationConnectionsApp.tsx and RegardingResolverApp.tsx: title colour -> colorNeutralForeground1 (tokens already imported); adjacent comments that claimed the exception reworded.
- sprk_communicationconversationpage/src/main.tsx: bootstrap-failure fallback now renders via createRoot inside FluentProvider (resolveCodePageTheme()), detail line uses colorNeutralForeground3 (the error text is now React-escaped, not innerHTML).
- FindSimilarCodePage/src/main.tsx: fallback colour -> colorPaletteRedForeground1 (tokens imported).
- SpeDocumentViewer.css:198 -> var(--colorNeutralBackgroundAlpha2); overlay selector removed from the dark-override block.
- Versions: CommunicationConnections 1.7.5 -> 1.7.6, RegardingResolver 1.6.6 -> 1.6.7, SpeDocumentViewer 1.0.29 -> 1.0.30 in ControlManifest.Input.xml, CONTROL_VERSION, Solution solution.xml and (CC, RR) pack.ps1. SpeDocumentViewer's pack.ps1 reads solution.xml. Generated Solution/Controls copies not hand-edited.

Not run (wave override, and this worktree has no node_modules): UIC build, build:prod for the three PCFs, Jest suites, code-page builds, tsc. The main session runs these after the wave. UIC must be built before the PCF builds so dist/ holds the new regardingRowStyles.

Deviation / observation: SpeDocumentViewer/package.json is at 1.0.28 (already out of step with the manifest); left unchanged.

Consumers to rebuild in task 045: CommunicationConnections, RegardingResolver, SpeDocumentViewer, sprk_communicationconversationpage, FindSimilarCodePage.

Class grep: remaining hex/rgb in the six sites is limited to historical comments in RegardingResolverApp.tsx (OOB DevTools capture notes) and issue numbers; none in code values.

## Main-session verification (2026-11-29)
- UIC `npm run build` passes; full UIC jest 535 suites / 7,943 tests, with 2 load timeouts that pass when rerun alone (Rules, AccessGrantModal.followsParent).
- `build:prod` succeeds: CommunicationConnections 488,735 bytes, RegardingResolver 486,090 bytes, SpeDocumentViewer 446,285 bytes. CommunicationConnections first failed only because `Spaarke.Communication.Components` had no `node_modules`; it passed after an install.
- `vite build` succeeds for FindSimilarCodePage and sprk_communicationconversationpage.
- `colorNeutralBackgroundAlpha2` exists in SpeDocumentViewer's `@fluentui/tokens` (1.0.0-alpha.22) light and dark; the overlay renders inside the host's `FluentProvider`, so the variable resolves.

rework: none task 013
