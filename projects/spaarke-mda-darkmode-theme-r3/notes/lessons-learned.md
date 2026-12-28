# Lessons learned — spaarke-mda-darkmode-theme-r3

One lesson per entry: a one-line summary, then what happened and why it matters.

## L1 — After a ribbon import, regenerate the ribbon metadata; do not re-import

The server's `RetrieveEntityRibbon` showed the new command bar at once, but the app kept serving cached ribbon metadata (the new Event script was never even requested). Publish All did not help. The fix is Command Checker (`&ribbondebug=true`) > Regenerate ribbon metadata, which runs a background job of a few minutes. Why it matters: a re-import to "fix" what looks like a failed import risks a concurrent ribbon import and changes nothing.

## L2 — Check a ribbon definition's Id against the deployed sources before deleting it as stale

The cleanup brief named the 10 `createtodo-button.xml` snippets as stale; they turned out to be the fragments the command-bar standard deploys, and they already named the library correctly. The rule that held up: an Id present in the SpaarkeMaster RibbonDiffs (which match dev) or in the command-bar standard is deployed, whatever the file looks like. Why it matters: deleting by appearance would have broken the standard's `d8` rows.

## L3 — Fluent v8-based libraries ignore the v9 FluentProvider theme

`@fluentui/react-charting` v5 styles through Fluent v8 and reads the v8 theme, so charts stayed light in dark mode while everything around them followed v9. Wrapping the host's chart rendering in `ChartThemeBridge` fixed it. Why it matters: any remaining v8-based component needs the bridge; a v9 provider alone does not reach it.

## L4 — Check contrast on hover and pressed backgrounds, not only at rest

The worklist tier colours passed 4.5:1 on the card but fell to 3.89–4.43 on the hover and pressed backgrounds. Because the palette was an owner decision, the fix changed the interaction (an inset border, no background change) rather than the colours. Why it matters: contrast tests that check only the resting background miss transient states users actually see.

## L5 — The theme URL flag cannot test dark mode on its own

With the Theme menu live, `flags=themeOption=darkmode` in the URL is replaced on load by the user's stored choice, so a light-stored user cannot see dark mode by URL. A dark-mode browser check needs the stored choice set to Dark. Why it matters: a "dark" check run by URL alone silently checks light mode.

## L6 — Defer a theme reload while the form has unsaved edits

Both the Theme menu's reload and the Document Refresh command discarded unsaved form edits without asking. The menu now defers the reload while the form is dirty, and Refresh asks first. Why it matters: a theme switch is not worth losing a user's typing, and the platform gives no warning on a script-driven reload.

## L7 — Print raw API results before acting on a parsed count

A dependency check reported one dependency blocking a delete; the raw `RetrieveDependenciesForDelete` result was an empty `value` array, and the script had read the wrong property (a `$null` wrapped in `@()` counts as 1). Why it matters: before any delete, read the raw shape once; a wrong parse can block a safe change or, the other way round, approve an unsafe one.

## L8 — Save the before state and compare ids for a live sitemap edit

Removing one subarea was done by PATCH plus a sitemap-only `PublishXml`, with the pre-change XML saved and the subarea ids compared before and after (112 → 111, nothing else changed). Why it matters: it proves the change was exactly one entry and gives a restore path, without exporting or importing the whole app.

## L9 — Name every test file in the task notes

At wrap-up, git history could not isolate this project's tests: master merges brought hundreds of other projects' test files into the branch's history. The task notes and POMLs, which name the tests each task wrote, were the reliable list. Why it matters: `/test-diet` needs the project's own tests, and notes are the cheapest place to record them.
