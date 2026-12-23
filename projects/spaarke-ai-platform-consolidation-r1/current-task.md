# Current Task State: spaarke-ai-platform-consolidation-r1

> **Last Updated**: 2026-12-23
> **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1` · **Branch**: `work/spaarke-ai-platform-consolidation-r1` (tracks origin) · **Board**: Issue #3667 under Epic #421

## Quick Recovery

| Field | Value |
|---|---|
| **Task** | none active. 055 done: PR #4341 merged (010ff3754e), on dev since BFF build 90; dev data change run 2026-12-15 (notes/055-dev-data-change.md). Dev runs build 97 (edd015abb0), gate PASS 2026-12-23. |
| **Status** | architecture discussion with the owner (no code task). Survey of how mcp-r2, mcp-r3, specialist-legal-agents-r1/contracts-r2 and intake-r1 split Copilot and server work; patent drafting is the example. |
| **Next action** | (1) Answer the owner's survey question: designs read 2026-12-23, code checks on master last. (2) Open owner decisions: packaging (core Spaarke package plus one per practice area; would replace the 'one Spaarke plugin' part of D-A12, because a package holds at most one declarative agent); server-side patent drafting (would revise OD-4, 2026-11-25). (3) Register row C3: update once, register-only PR: agent listed as "Spaarke", sign-in and search work, review and redline tools untested. |
| **Also open** | Owner decisions: #4233 (chat messages over 2,000 characters); should a search tab take focus from Compose. contracts-r2 PR #4397 was open and clean when last checked; 063l follows its merge. Leftover folder C:\tmp\wt-c3-v140 (partial worktree removal) and local branch docs/register-c3-v140-live. To file: tab widgetData restored without a fresh access check. Filed 2026-12-23: #4528 (PromptShield time-out), #4529 (read query 400). Other open tasks: 015, 026, 027, 034, 044, 063-068, 070, 090 (gated, see TASK-INDEX). |

## Session notes (2026-12-12)

- Tasks 051 and 052 closed without a change on the owner's decisions (`notes/decisions.md#task-051`, `#task-052`). Of the three #3664 pairs, only document search (050) was a duplicate.
- Results produced after 08:52 local before the crash fix do not count.

## Standing directives

See the project `CLAUDE.md` §2–§6 (binding rules, owner directives, coordination, environment, gotchas).
