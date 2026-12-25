# claude-code-autonomy-r1

Make Claude Code run Spaarke projects from an approved spec to a merged pull request with few interruptions, across 10+ simultaneous sessions, by using what Claude Code already provides and removing what holds it back.

It replaces `spaarke-project-coordination-r1`, which the owner cancelled on 2026-12-23 because its design constrained Claude Code's own cross-session coordination.

| File | What it holds |
|---|---|
| `plan.md` | The six steps, what is done, what each needs from the owner |
| `notes/inventory-2026-12-22.md` | Stop-instruction counts, hooks, CI coverage, deploy paths, stop baseline |
| `notes/research/report-multi-session-orchestration.md` | The research report (2026-12-22) |
| `notes/research/*.md` | Source notes behind the report |

Approach: remove before adding. A rule stays in prose only when it is a judgment call; a rule with no exceptions moves to a permission rule, a hook or CI.
