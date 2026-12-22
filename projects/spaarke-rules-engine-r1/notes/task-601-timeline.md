# Task 601: right and family timeline with provenance panel

## Host placement (agreed with spaarke-ip-module-r1, 2026-12-21)

Asked IP's session (IP task 041 owner) the one hosting question before building. IP's answer: option (A) is acceptable.

- 601 builds a Console workspace widget, `docket-timeline` (`DocketTimelineWidget` in `Spaarke.AI.Widgets`, one registration in
  `register-workspace-widgets.ts`), and the `RuleProvenancePanel` side panel in `Spaarke.UI.Components`.
- **No IP file is edited**: not `ip.registration.ts`, not the `sprk_ipright` form, not IpRightActions or the IP code pages. Where the
  timeline is opened from (an IP grid row action, a form tab, the family code page) is an owner decision that IP raises as its own
  follow-up; 601 does not wait for it.
- Conditions IP set, all met: the family view shows the route's 503 (`rules.timeline.family_unavailable`, no IFamilyMemberSource
  adapter yet) as "The family timeline is not available yet in this environment", never as an error or an empty timeline; the mount
  context is ids only, `{ rightId }` or `{ familyId }`; the widget decides no access, and a 403/404 shows as "not available", never
  partial data.
- After merge: send IP the registration key `docket-timeline` and the context shape `{ rightId: string } | { familyId: string }`
  (GUIDs; exactly one).

## Deviations from the POML

- **Event card styles**: `Spaarke.Events.Components` has no event card component to reuse (its README lists calendar, grid and filter
  components only). The timeline cards are built from Fluent tokens directly (ADR-021), with the same neutral card look.
- **Barrel line**: the export is one line in `Spaarke.UI.Components/src/components/index.ts` (re-exported by `src/index.ts`), as task
  602's `DocketClosing` did, not in `src/index.ts` itself.
- **Read client location**: one injected client for the provenance and both timeline routes, `rulesReadService.ts`, lives in the
  `RuleProvenancePanel` folder, so the widget and the panel share one fetch/error mapping instead of two copies (the GET helper and
  the thrown-error guards are package-internal).
- **Side panel**: a Fluent `InlineDrawer` beside the timeline (no portal, no focus trap, no `aria-modal`), so it is not a modal
  (MODAL-DECISION-CRITERIA) and needs no portal theme re-wrap.
- **Family member names**: the route returns right ids only and the context is ids only, so family rows say "Member 1", "Member 2" in
  the server's member order. Names would need a second, caller-scoped read of `sprk_ipright`; left to the IP follow-up that hosts it.
- **current-task.md** was not edited: several rules-engine tasks run in parallel worktrees and the file is the coordinating session's
  state; this notes file is the task's record.

## Assurance label

`RULE_ASSURANCE_NOT_VERIFIED` mirrors `Spaarke.Rules.Explanation.AssuranceText.NotVerified`; a jest source scan
(`rulesReadService.test.ts`) fails when the two drift. The panel shows the server's label only when it starts with that text;
otherwise (missing or anything else) it shows the constant. Nothing is ever shown as verified.

## Diagnostics

Every `ProjectionDiagnosticKind` (ExpectedMilestoneRecorded included) and `PlanDiagnosticKind.NotStarted` has its own case in
`diagnosticTitle`; all are notes (information), never errors; an unknown kind is a note too. NotStarted shows its stage codes.

## State (checkpoint 2026-12-21)

Branch `work/spaarke-rules-engine-r1-t601` (worktree `.claude/worktrees/rre-t601-736187`). Commit 41e2f151aa holds the build. Adversarial
review (Opus, one full pass) done; fixes in progress (uncommitted at this checkpoint):
- F4 FR-12: draft label badge on every rule-made row (engine Tasks and projected items).
- F4 FR-37: "Created when ..." from `projected.trigger`; projected rows show their rule key, version and hash prefix inline.
- F1: `source: unknown` says "not known", never "not created by a rule".
- F1 a11y: panel `role="complementary"` so its label reaches screen readers (still not a dialog).
- F2: test that ExpectedAction + Computed is not "Estimated".
- K4 fixed in passing: the view is keyed by target (no stale frame); braced/upper-case GUIDs accepted.
Next: run the two targeted suites, scoped re-check of the fix diff, commit, TASK-INDEX + POML status, push, PR, uac-r2 review request,
send IP the key `docket-timeline` and context `{ rightId } | { familyId }` after merge.

Known limits (K): sign-in message without a retry button (app-only callers only); no retry button in the panel (close/reopen
retries); diagnostic kinds typed by hand in the test (an unknown kind fails safe to "Note"); URL built from the host-only
`bffBaseUrl` (as task 602). Server contract gaps outside this diff: FR-27 evaluated-at and derivation trace are not in
`TaskProvenanceResponse`.

## uac-r2 verdict (2026-12-21)

AGREE at 938f0998fd (client-only; reads the two accepted routes). Standing requirement for any later change: "Member N" numbers
only the readable members the server returned (`members[]` order), never a server position or a gap that hints at an unreadable
member. Merge on the owner's go; ships with the Console bundle, not the BFF build.
