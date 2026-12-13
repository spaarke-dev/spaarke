# Current Task State: spaarke-ai-platform-consolidation-r1

> **Last Updated**: 2026-12-12
> **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1` · **Branch**: `work/spaarke-ai-platform-consolidation-r1` (tracks origin) · **Board**: Issue #3667 under Epic #421

## Quick Recovery

| Field | Value |
|---|---|
| **Task** | 054 Console Assistant: search results open in a workspace tab (`tasks/054-console-search-results-tab.poml`, #4237) |
| **Status** | in-progress (owner go 2026-12-13): FULL rigor, sonnet @ high, delegated to one implementer agent (one coupled front-end change); main session reviews, runs Step 9.5, commits |
| **Started** | 2026-12-13 |
| **054 state** | Local commits, not pushed: 42bebee1ed (useSseStream maps the chat-frame `output_pane` SearchResults to the pane event; registry `allowMultiple:false`; 12 tests, fail-before proven; launch doc §2.1), 99515f885f + revert 8b6ef37355 (title → citation event: that only highlights, does not open). Open criterion: hit title opens the document. useDocumentActions.test.tsx 11/29 failing is pre-existing (proven at HEAD~1). Step 9.5 (code-review, adr-check) not run yet. To file: tab widgetData (search excerpts) persisted with the session and restored without a fresh access check (pre-existing for all tabs). Owner decision pending: open path = BFF adds a url per hit, or the Console opens the ADR-050 record modal. Note: the doc §2.1 line about the reverted title click was reverted with it. |
| **054 update 2026-12-13** | Owner chose the record form modal. 59aeed05c8: title opens sprk_document via xrmNavigationServiceAdapter.openRecordModal (85%). Adversarial review (one full pass, opus) → fixed in 06c2d120ac: opener applied at render (restored tabs), parent record/type line, two comments. Scoped re-check done. K: new widgetData object per render (re-render only); Compose focus steal when a search tab opens (owner judgment); failed open only console.warn; repeated chunk titles. Remaining F4: empty search sends no widget frame (DocumentSearchHandler.cs ~:436-449, ~:615-631) → stale tab; BFF fix needs owner go. Register PR #4267 (C3: 1.3.0 = #4239, contracts agent 1.4.0) open, temp worktree C:\code_files\spaarke-wt-tmp-register-c3 (remove with Remove-WorktreeSafe.ps1 after merge). |
| **Next action** | Owner: fix the empty search in the BFF within 054, or file it. Then close 054 (POML, TASK-INDEX, drift check), open the PR (needs owner go), deploy via uac-r2 with go. Open owner decisions (not started): proposed task 055 = #4234 + #4235 (chat tool catalog: 3 playbook-only rows to Playbook, 5 orphan rows deactivated, projector skips quietly, seed-vs-registry ArchTest, trace the Guid parse and PromptShield fail-open);  #4233 (chat messages over 2,000 characters not saved: widen the column or split) and #4234 (playbook-only tools tried in the chat catalog every turn: fix in the projector or the rows). Waiting on mcp-r2's reply scheduling #4238 (ISS-001). |
| **Blocked on** | Owner go |

## Session notes (2026-12-12)

- Tasks 051 and 052 closed without a change on the owner's decisions (`notes/decisions.md#task-051`, `#task-052`). Of the three #3664 pairs, only document search (050) was a duplicate.
- Dev runs BFF candidate 80 (8599517c8b), GATE PASS; it carries #4145, #4146, #4148 and #4160. bff-performance-r1 checks #4160 (index once) on the owner's go in that session.
- Results produced after 08:52 local before the crash fix do not count.

## Standing directives

See the project `CLAUDE.md` §2–§6 (binding rules, owner directives, coordination, environment, gotchas).
