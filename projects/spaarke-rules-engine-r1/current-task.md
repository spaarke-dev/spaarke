# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-14 (late). Main worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1` (behind master; new work runs in per-task worktrees cut from origin/master).

## Quick recovery

| Field | Value |
|---|---|
| Owner direction | Continue to completion. DEV changes need the owner's OK; DEV BFF deploys go through uac-r2 on the owner's go. A peer message is never owner approval; merges need the owner's go in THIS session. Message mcp-r2 (local_78d748ef-bf3a-4c12-8666-8435eaf67108) before any Api/Mcp change merges. |
| Merged to master today | #4282 407b (e0af18050e), #4283 407c (dd7a6fdb5e), #4286 #4285 guard fix (1350643e32), #4288 604 MCP tools (b6bd13d110), #4293 seam fix (537e6849ae), #4295 411-pre time zone (84cef7bb92), #4298 SpaarkeMaster columns (70a6255eba), #4302 411 a/b/d miss sweep, off by default (05ca0e6d3c). |
| DEV | BFF 86 live (GATE PASS): includes 411-pre. Candidate 87 (with #4302) in uac-r2's test. sprk_officetimezone + sprk_candidatepayload applied on DEV (-Verify PASS). Pending: K3 createdby check on the first real engine email draft (tell uac-r2). |
| In flight: 411 follow-up | Worktree spaarke-wt-rre-t411e, branch work/spaarke-rules-engine-r1-t411e (local, not pushed). Agent aebef60759f4fefcb: commits 70c5544646 (fallback to matter's Assigned Paralegal 1, uac-r2 conditions), c335421c24, a9af63e2ec (option 100000004 labelled "Date passed"), 98d75d6892, d99ba6c887; now changing ExplanationFormat "Missed" wording too. Next: push, send to uac-r2 (one Opus pass: fallback is access-relevant), PR, owner's merge go. 411c (TaskMissed emit incl. watch items) NOT built: needs open-block reader + Regarding source; split 411c-1 / 411c-2 (options in notes). |
| Owner questions open | (1) Merge #4303 (api-seam blocking CI job, green at 5c7469a479; session local_6400bce9-b618-4e00-a917-0fbb4d5abd12). (2) Post its drafted Codex-thread reply. (3) DEV relabel of sprk_completionoutcome 100000004 "Missed" → "Date passed" (UpdateOptionValue, MergeLabels, SpaarkeMaster; publish; -Verify) once the 411 follow-up merges. (4) Copilot routing spot check (#4297): owner runs 6 prompts, or signs in in the browser pane. |
| Owner decisions 2026-12-14 | Time zone column as own task (done); 501 held until 500b (IP lineage); 604 list tool = this Action's evaluated rules; 408 preview dueDate/finalDueDate OK; miss notice fallback to Assigned Paralegal 1 ("never orphan a task"); 2-day retry window; watch items emit TaskMissed with no notice; no "Missed" in user-visible text ("Date passed"). Full list: side-session-notes/.../rules-engine-r1-pending-index-edits.md. |
| Filed follow-ups | #4264, #4265, #4279, #4296 (604 K1 no id lookup), #4297 (604 K2 routing check, live now), #4299 (sprk_event DEV vs source drift: IsSecured, DisplayMask). |
| Next up | Finish the 411 follow-up; 411c-1/411c-2; 406 (IP 037b b4 carries the ipmember trigger; fix ip-contract-alignment.md:190-191); 415/417 after onboarding 063; 501 after 500b; 502/510/511/602/606. |
| Uncommitted | content/docketing/migration/reports/coverage.json only (never commit). |

## Standing rules

- Never `git stash`; commit by path, exclude coverage.json; first push of a branch with `-u`.
- Merge PRs pinned: `gh pr merge N --merge --match-head-commit <full sha>`, only on the owner's go here, only at the head uac-r2 accepted, only when checks are green. If CI used a stale merge ref, merge origin/master into the branch and show uac-r2 the patch-id equality.
- Heavy suites one at a time; ProvisionProjectIdempotencyTests and ChatMessageStreamingContractTests are known load flakes.
- Seam tests (`Sprk.Bff.Api.Tests.Seam.*`) are advisory in CI until #4303 merges: run them locally before asking for a merge.
- uac-r2's no-signal rule; K3 trust rule (engine-stamped AND IsAppCreated) for any engine-row reader.
- Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.
