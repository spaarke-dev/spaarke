# Task 606: rules browser code page, task notes

Worktree `spaarke-wt-rre-t606ui`, branch `work/spaarke-rules-engine-r1-t606ui` (from master a966d2b59d). FULL rigor, model sonnet at effort high. Not pushed. Reads: task 606a (`notes/task-606a-rules-browser-reads.md`, merged #4339) and task 419 (`GET /api/rules/reports/by-version`).

## What was built

`src/solutions/RulesBrowser/` (Vite single-file code page, web resource `sprk_rulesbrowser`, built to `dist/sprk_rulesbrowser.html`):

- **Screens.** One page, three panes: filter pane (left), rule list (middle), rule view (right), plus four full-pane states.
  - Filter pane: search (rule key or title, after a 300 ms pause), jurisdiction, IP type, stage, rule family (the trigger Action type code), rule type. Every dropdown lists the release's facet values with counts; facets cover the whole release, so a choice never narrows the other lists. "Clear filters" appears when anything is set.
  - Rule list: one row per rule version (title, key and version, rule type, jurisdiction, IP type, stage, family). Lazy scroll (ADR-051): an IntersectionObserver on a bottom sentinel, 200 px ahead, pages of 50, no pager or "load more" button, the canonical `thinScrollbarStyle`. Footer reads `N of TOTAL rules`.
  - Rule view: title, assurance badge (the server's label, "draft - not counsel-verified ..."), facts (rule, jurisdiction, IP type, stage when sent, family, in-force window, release), "The rule in plain English" (the server renderer's text, plain, line breaks kept), "Sources" (authority, edition, locator, quote, link only for http(s)), and "Tasks created" (per-version table from the 419 report: version, release, Tasks created, Open Tasks, the version being read marked; footnote says counts are the caller's own).
  - States: no docketing administrator access (any 403), no release applied (404 `rules.release.none_applied`), list failure with Try again, and in the rule view a failed rule or a failed count (the rule stays visible when only the counts fail).
- **Auth and fetch.** Copied from RecordProcedures / RuleReview: `useCodePageBootstrap` (theme, fail-closed auth bootstrap with retry), `createCodePageAuthInitializer`, `authenticatedFetch`; failures go through `_ebilling-shared/apiFailure.toFailure`. The client has three GET methods and no write method.
- **Navigator side pane.** `useCodePageBootstrap({ registerNavigator: true })` calls `ensureNavigatorSidePane()` on mount.
- **Stage filter (606b, in parallel).** The stage control renders only when the response carries a `stage` facet with values; `stage` is sent only when a stage is picked; a rule's `stage` shows in the list row and the rule view when present. Against today's API the page has no stage control. Facet values `FILING ... FORMALITIES` are shown as words; `unset` is shown as "No stage" and sent as `stage=unset`, the facet's own value, as the brief wrote it. If 606b spells the unset value differently, the facet value is sent back unchanged, so only the label rule in `services/model.ts` (`STAGE_UNSET`) needs a look.
- **Deploy config.** `package.json` build renames to `sprk_rulesbrowser.html`; `vite.config.ts` is the shared e-billing factory; `scripts/quality/client-lint/eslint.client.config.mjs` has the `rules-browser` package, `.github/workflows/client-lint.yml` has the path filters and the lockfile cache key, and `docs/procedures/testing-and-code-quality.md` names the page. Deploying the web resource is task 703's (owner OK needed); nothing was deployed or touched live.

## RuleReview reuse decision (acceptance criterion)

**Do not reuse `src/solutions/RuleReview/`; build the separate page.** RuleReview is the e-billing (Signals billing guideline) rule-set reviewer: its model is `RuleSetApi` over `/api/finance/rulesets` (rule sets drafted from a guideline document, accept/reject/edit/publish/assign, firm lookup, Lexical editors, typed parameter catalogue for the eleven billing rule types) and every route is a write-capable review workflow. Docketing rules are a different store (the applied release's JSON, read-only), have a different shape (offices, IP types, triggers, hit policy, sources) and a different access gate (SystemAdmin plus the docketing administrator marker). Hosting them there would couple two models and drag RuleReview's heavy dependency set and write paths into a read-only page. What is shared is the scaffold: the e-billing shared chrome (`_ebilling-shared`), `useCodePageBootstrap`, the auth initializer pattern and the build factory.

## Deviations and decisions

1. **`npm run build:prod` does not exist for a Vite code page.** No `src/solutions/*` package defines it (it is the PCF script, FAILURE-MODES AP-1). The page gate is `npm run build` (check-html-css-reset, tsc surface gate, vite build, rename).
2. **Stage is out of the current API** (606a K-note, option still open with the owner). The page is ready for 606b and shows no stage control until the facet arrives. The UI test "Filter to US, patent, prosecution, non-final rejection" can be run in full only after 606b is deployed.
3. **Family = trigger.** The family dropdown lists the trigger Action type codes (for example `US.PAT.OA.FINAL.MAILED`) as the server sent them. No label is invented for a code; the rule's title and its English text carry the words. A code-to-label catalog read does not exist.
4. **Task counts are one report call per opened rule**, narrowed with `ruleKey` (the unnarrowed report can answer 422 `rules.report.too_large`). A rule key that is not a valid key shape would answer 400 from the report and shows the generic "try again" sentence; release rule keys all match the pattern.
5. **No release-change banner.** The list restarts from the first page when a later page answers for another release (`releaseId` or `contentHash` differs), which is the detection 606a K-note suggests. An open rule view keeps the release id of the list it was opened from.
6. **`current-task.md` was not touched** (it holds the rules branch's state; rewriting it here would conflict on merge). Same as task 602.
7. **TASK-INDEX.md and the POML status** were set to done on this branch only; the merge to the rules branch will need to take the one-line change.
8. **No live visual check.** The Browser pane cannot reach the Dataverse host and no deploy is allowed, so the three `<ui-tests>` in the POML (find and read a rule, per-version counts, console and dark mode at 1280x720 and 1440x900) were not run. Colours are all Fluent v9 tokens; no raw colour appears in the page. Layout is a three-column grid with minimum widths of 200 + 280 px for the two left panes, so 1280 px leaves about 800 px for the rule view. To run after 703.

## Gates

See the completion report in the session; the commands are `npm run typecheck`, `npm run lint`, `npx jest`, `npm run build` in `src/solutions/RulesBrowser/`.

## Known limits (K-class, one line each)

- K1: the English text of a rule is shown as the server wrote it; whether it contains the retired outcome name is checked on the fixture release by 606a only (this page's own text and sources have a scan test).
- K2: the rule view holds the release id of the list it was opened from; if the release changes while a rule is open, the open rule still reads the old release (it is stored, so it answers).
- K3: lazy scroll depends on IntersectionObserver; a host without it shows the first 50 rules only (every supported browser has it).

rework: none task 606
