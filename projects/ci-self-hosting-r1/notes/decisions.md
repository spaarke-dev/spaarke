# Decisions — ci-self-hosting-r1

One entry per decision: date, who decided, the words used, what it binds. Task 001 adds the owner's answers to D1 to D7.

## Direction

- **2026-12-23, owner**: "we need to get off of github actions--there are probably other advantages to self hosting; we should streamline which will also help with our turnaround times; let's make this a priority phase for this project (or a separate project/session); whatever the cost it will be much less then github minutes". Binds: self-hosting is the goal; turnaround is a goal; cost is bounded, not minimised.
- **2026-12-23, owner**: "yes start the project; and if there are 'deploy coordinator' implications let's ensure we include them". Binds: this project; design §6.
- **2026-12-23, research (relayed in the starting task, not an owner statement)**: GitHub Actions stays the engine; rewriting 31 workflows for Azure Pipelines is not worth it.

## Open — owner decisions D1 to D7

See `design.md` §8.

- **D1 GitHub Pro — done.** 2026-12-23, owner, relayed by the claude-code-autonomy-r1 session (his words there, not typed in this project's session): "i've upgraded to Pro; but have not moved to private repo". Not yet read back from the account (`gh api user --jq .plan.name`); task 040 step 2 verifies it. Binds: nothing further; the repository is still public, so no runner may be registered.
- **Start of Group A.** 2026-12-23, owner, relayed the same way: "yes start the four CI tasks that need no decision". Binds: tasks 002, 010, 020, 022 only.
- **Priority.** 2026-12-23, owner, typed in this session: "let's prioritize getting the core work items done as soon as possible, and the full project a fast follow so we can get it all wrapped up and working". Binds: blockers of the private switch come first; the runner build-out follows.
- **D2 date private — superseded the same day.** First answer, chosen in this session: "As soon as blockers clear" (private before the runners). Replaced by the owner, typed in this session, 2026-12-23: "we do not want to change to private until everything is in place for us to handle all of the in scope CI that we are moving internal". Binds: the repository stays public until the runners, the workflow changes and the cutover steps are ready and proven. Private, runner registration and `CI_SELF_HOSTED` then happen on one day, in that order, because a runner may never be registered while the repository is public. The runner tasks are on the critical path again.
- **Payment method, Actions budget and write collaborators — done.** 2026-12-23, owner, typed in this session: "its already set in github". Owner's statement; not read back (the billing API is not readable here).
- **D3 Azure spend — benchmark approved.** 2026-12-23, owner, chosen in this session: "Approve both", for long-lived runners plus a benchmark of up to about $150. Binds: task 032 may create one benchmark VM after the owner has seen the exact resources. The monthly size is not approved; it returns to the owner after the benchmark.
- **D4 production approval — option A, built before the switch.** 2026-12-23, owner, chosen in this session: "Build the window first" (over locking production deploys during the gap). Binds: task 026 blocks the private switch.
- **D5 persistent runners — approved.** Same answer as D3.
- **D6 Epic — open.** Registration under #429 was offered on 2026-12-23 and not selected. Do not register until the owner names an Epic.
- **D7 — start delay 90 seconds: yes.** 2026-12-23, owner, chosen in this session: "Delay to 90 seconds". Verdict reuse is moot (task 015 cancelled).
- **Task 012 fix approved.** 2026-12-23, owner: "yes go ahead with that fix for task 012" (exclude seam from two shards, widen the Tier 1 trigger, guard it).

## Session choices the owner may want to see

- **2026-12-23**: Persistent runners with per-slot users, job hooks and a weekly rebuild were designed instead of ephemeral runners. Alternative: an ephemeral VM per job with a scaler. Why: warm caches are the main speed-up, a PR starts about 25 jobs at once, and a scaler would have to hold a credential that can register runners. Put to the owner as D5.
- **2026-12-23**: Deploy and publish workflows stay on GitHub-hosted runners instead of getting separate self-hosted deploy runners. Why: they were under 0.1% of the week's minutes, and a personal account has no runner groups to keep CI jobs off a deploy runner.
- **2026-12-23**: The start-of-task instruction said to read the research note from master; PR 4537 had not merged, so it was read from `origin/chore/bff-size-check-prod-guards`.
- **2026-12-23**: `/project-pipeline` Step 4.2 (GitHub registration) and Step 5 (task execution) were not run. Registration needs an Epic only the owner can name (D6); execution waits on the owner decisions.
- **2026-12-23**: Tasks 002, 010, 020 and 022 ran before the project was registered on the board, although `task-execute` Step 0 says to register first. Why: registration needs the Epic (D6), which is still open, and the owner asked for these four tasks to start. Step 9.6 (board sync) is skipped for them; registration and a back-fill sync follow when D6 is answered.
- **2026-12-23**: Task 020 keeps its per-finding detail in a note outside the repository and commits a summary only. Why: an inventory of findings is working material for the owner, not project documentation.

## Session decisions on the runners (2026-12-23, not owner decisions)

- **Production builds stay on hosted runners.** Task 031 leaves the NuGet and build folders shared by all slots, and each slot keeps its home directory between jobs. Alternative considered: a cache per slot, which costs disk and still leaves one slot's own history. Chosen: accept shared caches for CI verdicts, and require that no deployable artifact comes from a run with a self-hosted job (task 024, with a guard). Remaining limit: someone with write access could falsify a CI result on a shared runner.
- **Runner auto-update is off**, because the runner application is now root-owned so that a job cannot change it. The runner is updated by `Redeploy-CiRunner.ps1`; the health check warns first (task 034).
- **Disk is watched by a job, not by Azure** (task 034). An Azure disk alert needs a monitoring agent and an identity on the VM, which NFR-04 forbids. Chosen: an hourly job on the runner that fails above 85%, read by the health check. Alternative: give the VM an identity limited to writing metrics; rejected, because any CI job could use it. FR-17, design 6.5 and the task were amended. Limit: with more than one VM, a run covers only the VM that takes the job.
