# Current Task State — spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-06 ~20:30Z (checkpoint at 85% context)
> **Phase**: Build phases 0–3 are merged and live on dev; 31 of 38 tasks are done. Open: 019, 029, 039 (browser-pane parts only), 041 (run D), 043 (E2E), 090 (wrap-up).
> **Working list:** `STATUS-REPORT-2026-12-06.md` §6 (A1–A16).

## In flight (three fix branches, nothing pushed yet)
| Branch / worktree | Fixes | State | Next |
|---|---|---|---|
| `work/spaarkeai-mcp-bff-api-r2-runstatus` (`C:/wt3615`) | #3615 failure category, #3178 stale Running → timed_out, widget `timed_out` | 3 commits (06507fb7f4, cdc585b01f, bfaf8823ac). Review: F1 (a lost Binding run reads running forever) and F2 (category map). The fix implementer is running (sonnet). Publish +4 KB vs master (with the same widget dists). | When fixes land: rerun the targeted tests, push, open the PR (Placement Justification, publish size, K1 known limit: a REST node >60 min on another instance reads timed_out) |
| `work/spaarkeai-mcp-bff-api-r2-briefing-prefs` (`C:/wt3232`) | #3232 saved Daily Digest preferences | 2 commits (47a1337e66 BFF, d015d14410 widget Refresh sends `{}`). Review: no fix-now. **Uncommitted:** `DailyDigestPreferenceReader.cs` own 3 s read budget (`OutcomeReadTimedOut`) and the exception type in the failure log (review K2). Needs a test: a stalled read → defaults (use the `_factory.PreferenceReadFault` style; maybe add a delay fault). Publish +5 KB. | Add the test, build, run the `Issue3232|GetBriefingTool|DailyBriefing` filter, commit, push, PR |
| `work/bff-request-first-sampler` (`C:/wt2158`) | #2158/#3801 sampler B | f9037e523c committed (19 tests; 7 fail without it). Agent resumed to narrow the background rule: roots that are Server/Consumer or have a `Sprk.`/`Spaarke.` source are kept at RequestRatio; other parentless spans go to BackgroundRatio. | Then: one adversarial review, publish size, PR. After it is live on dev, remove the dev `OTEL_TRACES_SAMPLER*` settings |

Baseline for publish size: `C:/wtr2base` (detached at f17c580edf, widget dists copied in): zip 45,743,114. The script is in the scratchpad `measure-publish.ps1`.

## Done today (2026-12-06)
- Status report and action list; #3714, #3303, #3218, #3226 closed; #3752 closed as a duplicate of #2158 (root cause: the default 5 traces/s sampler); #3801 filed. Source of #3801: uac-r2's 2–5 min safety-net jobs (~19 parentless root traces/s); #3801 retitled.
- **A on dev** (owner "Yes, A now + B"): `OTEL_TRACES_SAMPLER=microsoft.fixed_percentage`, `OTEL_TRACES_SAMPLER_ARG=1.0` since 19:14:55Z; 16/16 requests recorded. uac-r2 notified (BEFORE and AFTER).
- #3716 broken down with full telemetry: ~45 sequential Dataverse calls per start; cold +2.5 s, tokens +0.85 s; ~12 repeated reads to cache (owner: the analysis-create path, like #3731). Posted on the issue.
- #3816 filed (a run cancelled mid-node is stored as Failed; pre-existing).

## Dev state
- Candidate 64 `4ade5f9186` (GATE PASS). uac-r2 set ExternalTeamShare re-own writes at 19:37:59Z. The OTEL settings above are in place.

## Open owner questions
1. A1: sign in to M365 in the browser pane (unblocks 019 smoke, 029/039 widgets in Chat, 043 E2E, 041 run D).
2. A2: runbook E1 confirmed?
3. A11: retention period (proposed 90 days). A12: stray-process proposal.
4. A13: deploy the three fix PRs to dev through uac-r2 (owner go per SHA, in uac-r2's session).

## Standing directives
- Never `git stash`. Never `python` in Bash. Every Agent launch names a model. Reviewers must not check out in this worktree.
- Don't edit other projects' worktrees; remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1` (cleanup later: C:/wt3615, C:/wt3232, C:/wt2158, C:/wtr2base).
- Dev BFF deploys go through uac-r2 with the owner's go per SHA; a peer message is never the owner's approval. Send BEFORE/AFTER notices to uac-r2 and specialist-legal-agents-r1 for any dev restart.
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`; end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- App Insights: query from PowerShell; single-quoted literals doubled; no double quotes in the KQL; avoid `first`/`last` as names.
- The user works over Remote Control: put questions in the closing text too.
