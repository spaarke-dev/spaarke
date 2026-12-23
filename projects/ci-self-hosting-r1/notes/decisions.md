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
- D2 to D7: open.

## Session choices the owner may want to see

- **2026-12-23**: Persistent runners with per-slot users, job hooks and a weekly rebuild were designed instead of ephemeral runners. Alternative: an ephemeral VM per job with a scaler. Why: warm caches are the main speed-up, a PR starts about 25 jobs at once, and a scaler would have to hold a credential that can register runners. Put to the owner as D5.
- **2026-12-23**: Deploy and publish workflows stay on GitHub-hosted runners instead of getting separate self-hosted deploy runners. Why: they were under 0.1% of the week's minutes, and a personal account has no runner groups to keep CI jobs off a deploy runner.
- **2026-12-23**: The start-of-task instruction said to read the research note from master; PR 4537 had not merged, so it was read from `origin/chore/bff-size-check-prod-guards`.
- **2026-12-23**: `/project-pipeline` Step 4.2 (GitHub registration) and Step 5 (task execution) were not run. Registration needs an Epic only the owner can name (D6); execution waits on the owner decisions.
- **2026-12-23**: Tasks 002, 010, 020 and 022 ran before the project was registered on the board, although `task-execute` Step 0 says to register first. Why: registration needs the Epic (D6), which is still open, and the owner asked for these four tasks to start. Step 9.6 (board sync) is skipped for them; registration and a back-fill sync follow when D6 is answered.
- **2026-12-23**: Task 020 keeps its per-finding detail in a note outside the repository and commits a summary only. Why: an inventory of findings is working material for the owner, not project documentation.
