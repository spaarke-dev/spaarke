# Prune groups 2-3: halting lines and CI unit tests

Worktree `work/claude-code-autonomy-r1`. Search excluded `.claude/worktrees/` and `.claude/skills/_archived/`.

## Part 1: instruction lines that halt or ask

Method: two regex passes over the in-scope files, then manual classification. Not listed: hits that are not an instruction to halt or ask (code `.Wait()`, the word "blocked" as a status value, change-log and history rows, "do not stop / do not ask" rules, descriptive text). Class is a judgment on borderline lines. Multi-line ask blocks are listed at the line that matched.

### Counts

| File | FAIL-HALT | ASK-CONTINUE | ASK-CHOICE | ESCALATION-TRIGGER | KEEP | Total |
|---|--:|--:|--:|--:|--:|--:|
| .claude/skills/task-execute/examples/worked-examples.md | 0 | 1 | 0 | 0 | 0 | 1 |
| .claude/skills/task-execute/references/goal-wave-loop.md | 0 | 0 | 0 | 3 | 0 | 3 |
| .claude/skills/task-execute/references/parallel-waves.md | 1 | 0 | 0 | 0 | 0 | 1 |
| .claude/skills/task-execute/references/surface-checklists.md | 0 | 0 | 0 | 0 | 1 | 1 |
| .claude/skills/task-execute/references/ui-testing.md | 0 | 2 | 0 | 0 | 0 | 2 |
| .claude/skills/task-execute/SKILL.md | 2 | 2 | 2 | 9 | 3 | 18 |
| .claude/skills/task-create/references/goal-condition.md | 0 | 0 | 0 | 2 | 0 | 2 |
| .claude/skills/task-create/SKILL.md | 1 | 0 | 1 | 8 | 0 | 10 |
| .claude/skills/task-create/examples/examples.md | 0 | 0 | 1 | 0 | 0 | 1 |
| .claude/skills/project-pipeline/examples/step-reports.md | 0 | 3 | 0 | 0 | 0 | 3 |
| .claude/skills/project-pipeline/examples/usage-examples.md | 0 | 2 | 0 | 0 | 0 | 2 |
| .claude/skills/project-pipeline/references/error-recovery.md | 2 | 0 | 2 | 0 | 0 | 4 |
| .claude/skills/project-pipeline/references/interactive-mode.md | 0 | 8 | 1 | 0 | 0 | 9 |
| .claude/skills/project-pipeline/SKILL.md | 8 | 5 | 4 | 3 | 0 | 20 |
| .claude/skills/project-continue/SKILL.md | 3 | 2 | 3 | 1 | 0 | 9 |
| .claude/skills/code-review/references/bff-hygiene-check.md | 0 | 0 | 0 | 0 | 1 | 1 |
| .claude/skills/code-review/SKILL.md | 0 | 0 | 1 | 0 | 0 | 1 |
| .claude/skills/adr-check/references/adr-validation-rules.md | 0 | 0 | 0 | 1 | 1 | 2 |
| .claude/skills/adr-check/SKILL.md | 0 | 0 | 3 | 0 | 1 | 4 |
| .claude/skills/context-handoff/SKILL.md | 1 | 1 | 3 | 0 | 0 | 5 |
| .claude/skills/conflict-check/SKILL.md | 0 | 1 | 0 | 1 | 0 | 2 |
| .claude/skills/push-to-github/SKILL.md | 9 | 5 | 5 | 0 | 0 | 19 |
| .claude/skills/merge-to-master/SKILL.md | 9 | 4 | 2 | 0 | 3 | 18 |
| .claude/skills/worktree-sync/SKILL.md | 8 | 0 | 1 | 0 | 0 | 9 |
| .claude/skills/worktree-setup/SKILL.md | 6 | 3 | 5 | 0 | 6 | 20 |
| .claude/skills/repo-cleanup/SKILL.md | 0 | 0 | 0 | 0 | 7 | 7 |
| .claude/skills/test-diet/SKILL.md | 0 | 0 | 0 | 0 | 1 | 1 |
| .claude/skills/project-defer-issue-tracking/SKILL.md | 0 | 2 | 3 | 0 | 0 | 5 |
| .claude/skills/devops-project-sync/SKILL.md | 1 | 0 | 0 | 0 | 0 | 1 |
| .claude/agents/implementer.md | 0 | 0 | 0 | 2 | 0 | 2 |
| .claude/agents/researcher.md | 1 | 0 | 0 | 0 | 0 | 1 |
| .claude/constraints/agent-cost.md | 0 | 0 | 0 | 1 | 0 | 1 |
| .claude/constraints/azure-deployment.md | 0 | 0 | 0 | 0 | 3 | 3 |
| .claude/constraints/bff-extensions.md | 0 | 0 | 0 | 1 | 4 | 5 |
| .claude/constraints/copilot-tenant.md | 0 | 0 | 1 | 0 | 2 | 3 |
| .claude/constraints/plugins.md | 0 | 0 | 0 | 1 | 0 | 1 |
| .claude/constraints/pcf.md | 0 | 0 | 0 | 0 | 1 | 1 |
| .claude/constraints/ai.md | 0 | 0 | 0 | 0 | 1 | 1 |
| .claude/constraints/provisioning.md | 0 | 0 | 0 | 0 | 5 | 5 |
| .claude/rules/bff-hygiene.md | 0 | 0 | 0 | 0 | 3 | 3 |
| docs/procedures/AI-CODING-PROCEDURES-GUIDE.md | 0 | 2 | 0 | 0 | 2 | 4 |
| docs/procedures/bff-deploy-emergency.md | 0 | 0 | 0 | 0 | 2 | 2 |
| docs/procedures/context-recovery.md | 0 | 3 | 2 | 0 | 0 | 5 |
| docs/procedures/dev-bff-deploy-coordination.md | 0 | 0 | 0 | 0 | 6 | 6 |
| docs/procedures/parallel-claude-sessions.md | 0 | 6 | 0 | 0 | 1 | 7 |
| docs/procedures/production-release.md | 0 | 0 | 0 | 0 | 4 | 4 |
| docs/procedures/testing-and-code-quality.md | 0 | 10 | 0 | 0 | 3 | 13 |
| **Total** | 52 | 62 | 40 | 33 | 61 | 248 |

`doc-drift-audit` has no halting or asking lines.

### Lines

#### .claude/skills/task-execute/examples/worked-examples.md

- .claude/skills/task-execute/examples/worked-examples.md:85 [ASK-CONTINUE] `Ready to continue?"`

#### .claude/skills/task-execute/references/goal-wave-loop.md

- .claude/skills/task-execute/references/goal-wave-loop.md:3 [ESCALATION-TRIGGER] `Read this when the operator (or 'project-pipeline' Step 5) has run '/goal' for the current wave, or when an '<escalation><trigger>' fires while such a loop is r`
- .claude/skills/task-execute/references/goal-wave-loop.md:18 [ESCALATION-TRIGGER] `2. **'BLOCKED.md' written** (an '<escalation>' trigger fired, or a genuine blocker) → the wave's affected task moves to 'blocked'; 'BLOCKED.md' contents flow to`
- .claude/skills/task-execute/references/goal-wave-loop.md:19 [ESCALATION-TRIGGER] `3. **Turn/time cap hit** → treated as an implicit block: write 'BLOCKED.md' summarizing state + why the cap was reached, then the same escalation path applies.`

#### .claude/skills/task-execute/references/parallel-waves.md

- .claude/skills/task-execute/references/parallel-waves.md:25 [FAIL-HALT] `- If build fails: STOP. Report breakage. Do not start next wave.`

#### .claude/skills/task-execute/references/surface-checklists.md

- .claude/skills/task-execute/references/surface-checklists.md:23 [KEEP] `- [ ] No new HIGH CVE: 'dotnet list package --vulnerable --include-transitive' (no upstream fix → 'bff-hygiene.md' item 5 escalation)`

#### .claude/skills/task-execute/references/ui-testing.md

- .claude/skills/task-execute/references/ui-testing.md:19 [ASK-CONTINUE] `PROMPT: "UI tests defined for this task. Run browser-based testing? [Y/n]"`
- .claude/skills/task-execute/references/ui-testing.md:21 [ASK-CONTINUE] `IF user confirms:`

#### .claude/skills/task-execute/SKILL.md

- .claude/skills/task-execute/SKILL.md:84 [ESCALATION-TRIGGER] `4. If '/conflict-check' reports a hard warn (file overlap with another active worktree), pause and escalate to the user. Soft warns and silent passes proceed no`
- .claude/skills/task-execute/SKILL.md:157 [ASK-CHOICE] `- **Serial / main-session execution**: honor '<effort>' for the session. If the **current session model is lower** than the task's '<model-tier>', STOP and surf`
- .claude/skills/task-execute/SKILL.md:164 [ESCALATION-TRIGGER] `- **'prescriptive'**: the exact sequence is binding (migrations, deployments, anything irreversible). Follow it exactly; a needed deviation is an **escalation**`
- .claude/skills/task-execute/SKILL.md:166 [ESCALATION-TRIGGER] `If the POML carries an '<escalation><trigger>', firing that trigger is a first-class outcome: STOP and escalate per root CLAUDE.md §6 (inside a '/goal' wave loo`
- .claude/skills/task-execute/SKILL.md:206 [FAIL-HALT] `→ The project is not registered on GitHub (Board #2). STOP before the task.`
- .claude/skills/task-execute/SKILL.md:209 [ASK-CHOICE] `→ Ask the operator only for the Epic, if design.md/spec.md does not name it.`
- .claude/skills/task-execute/SKILL.md:427 [KEEP] `STOP after the checkpoint and report "State saved. Ready for /compact."`
- .claude/skills/task-execute/SKILL.md:441 [KEEP] `| Compaction notice, or user asks to compact | Run context-handoff, then stop for /compact | Save state before it is summarized |`
- .claude/skills/task-execute/SKILL.md:450 [KEEP] `| **Blocking** | Compaction notice, or user asks to compact | STOP and request /compact |`
- .claude/skills/task-execute/SKILL.md:483 [ESCALATION-TRIGGER] `ask (root §6) only when it is costly to reverse, and batch the questions`
- .claude/skills/task-execute/SKILL.md:500 [ESCALATION-TRIGGER] `deviation is narrow → ESCALATE in the §6.5 format. If approved: document in`
- .claude/skills/task-execute/SKILL.md:502 [ESCALATION-TRIGGER] `Path B — ADR amendment: the rule itself is no longer right → ESCALATE; if approved,`
- .claude/skills/task-execute/SKILL.md:504 [ESCALATION-TRIGGER] `→ Silent violation is forbidden. If unsure, escalate (A or B) rather than choosing`
- .claude/skills/task-execute/SKILL.md:561 [ESCALATION-TRIGGER] `4. **Escalate when fixes are not converging, not because of a count.** That means the same defect returns after a fix, a fix keeps exposing new F-class defects `
- .claude/skills/task-execute/SKILL.md:573 [ASK-CONTINUE] `Applies when the task's tags include 'pcf', 'frontend', 'fluent-ui' or 'e2e-test', Chrome integration is connected ('--chrome'), a deployed or local environment`
- .claude/skills/task-execute/SKILL.md:599 [FAIL-HALT] `→ FIX IT NOW, before Step 11. Do not proceed on a red check.`
- .claude/skills/task-execute/SKILL.md:625 [ASK-CONTINUE] `4. IF no overlap OR the user chooses to continue: PROCEED with commit and push`
- .claude/skills/task-execute/SKILL.md:671 [ESCALATION-TRIGGER] `the next task. Do not wait for a reply (root §6). Stop only when the next task is`

#### .claude/skills/task-create/references/goal-condition.md

- .claude/skills/task-create/references/goal-condition.md:13 [ESCALATION-TRIGGER] `- **Escalation is a legitimate exit, never an error.** A fired '<escalation>' trigger writes 'BLOCKED.md' and ends the loop.`
- .claude/skills/task-create/references/goal-condition.md:24 [ESCALATION-TRIGGER] `OR: a BLOCKED.md exists under projects/{name}/ documenting a root-CLAUDE.md §6 escalation, shown in transcript.`

#### .claude/skills/task-create/SKILL.md

- .claude/skills/task-create/SKILL.md:80 [FAIL-HALT] `IF validation fails: list the missing elements → offer to help complete plan.md → STOP until it is ready`
- .claude/skills/task-create/SKILL.md:199 [ESCALATION-TRIGGER] `'project-pipeline' Step 5 dispatches each task's agent with model = '<model-tier>'; 'task-execute' declares the tier and escalates if the session model is lower`
- .claude/skills/task-create/SKILL.md:225 [ESCALATION-TRIGGER] `### Step 3.5.5c: Choose Step Mode + Escalation Triggers (REQUIRED)`
- .claude/skills/task-create/SKILL.md:233 [ESCALATION-TRIGGER] `any irreversible or ordered procedure. The sequence binds; deviations require escalation.`
- .claude/skills/task-create/SKILL.md:236 [ESCALATION-TRIGGER] `**Escalation triggers.** A literal model will not infer *when* to escalate (root 'CLAUDE.md' §6 / §6.5), and Sonnet 5 tends to push to *a* completion rather tha`
- .claude/skills/task-create/SKILL.md:240 [ESCALATION-TRIGGER] `<trigger>If the Graph API contract differs from the spec, STOP and escalate (root CLAUDE.md §6) rather than adapting the implementation.</trigger>`
- .claude/skills/task-create/SKILL.md:244 [ESCALATION-TRIGGER] `Inside a '/goal' wave loop (Step 3.85), firing a trigger is the correct exit: the worker writes 'BLOCKED.md' and the loop ends on the escalation branch instead `
- .claude/skills/task-create/SKILL.md:429 [ESCALATION-TRIGGER] `<trigger>{If X differs from the spec, STOP and escalate per CLAUDE.md §6 rather than adapting.}</trigger>`
- .claude/skills/task-create/SKILL.md:531 [ESCALATION-TRIGGER] `- [ ] Each task's '<steps>' has an explicit 'mode' (Step 3.5.5c); tasks with a known failure mode / judgment boundary carry an '<escalation><trigger>'`
- .claude/skills/task-create/SKILL.md:567 [ASK-CHOICE] `- **Re-running over an existing 'tasks/'.** task-create does not merge; numbering collides. Delete 'tasks/' first or merge by hand, and never overwrite without `

#### .claude/skills/task-create/examples/examples.md

- .claude/skills/task-create/examples/examples.md:68 [ASK-CHOICE] `Would you like me to help complete the plan first?`

#### .claude/skills/project-pipeline/examples/step-reports.md

- .claude/skills/project-pipeline/examples/step-reports.md:37 [ASK-CONTINUE] `[Y to proceed / refine to make changes / stop to exit]`
- .claude/skills/project-pipeline/examples/step-reports.md:60 [ASK-CONTINUE] `[Y to proceed with awareness / stop to wait]`
- .claude/skills/project-pipeline/examples/step-reports.md:81 [ASK-CONTINUE] `[Y to proceed / review to view artifacts / refine {file} to edit / stop to exit]`

#### .claude/skills/project-pipeline/examples/usage-examples.md

- .claude/skills/project-pipeline/examples/usage-examples.md:46 [ASK-CONTINUE] `[Y to proceed / refine / stop]`
- .claude/skills/project-pipeline/examples/usage-examples.md:100 [ASK-CONTINUE] `User: "stop"`

#### .claude/skills/project-pipeline/references/error-recovery.md

- .claude/skills/project-pipeline/references/error-recovery.md:35 [FAIL-HALT] `Stop the pipeline here; do not generate artifacts without a spec.`
- .claude/skills/project-pipeline/references/error-recovery.md:47 [ASK-CHOICE] `3. 'stop'   - exit the pipeline and address the issues manually`
- .claude/skills/project-pipeline/references/error-recovery.md:50 [FAIL-HALT] `In autonomous mode, retry once only if the cause is named and fixed. Otherwise stop and report.`
- .claude/skills/project-pipeline/references/error-recovery.md:68 [ASK-CHOICE] `3. 'stop'         - exit and address manually`

#### .claude/skills/project-pipeline/references/interactive-mode.md

- .claude/skills/project-pipeline/references/interactive-mode.md:14 [ASK-CONTINUE] `After each step, report as in autonomous mode, then wait for the user's answer before the next step.`
- .claude/skills/project-pipeline/references/interactive-mode.md:20 [ASK-CONTINUE] `| 0.5 | If master is stale, wait for the user's choice | 'Run /merge-to-master first, or continue? [merge / continue]' |`
- .claude/skills/project-pipeline/references/interactive-mode.md:21 [ASK-CONTINUE] `| 1 | Wait after validation | 'Next: generate the project artifacts. [Y to proceed / refine to change spec.md / stop to exit]' |`
- .claude/skills/project-pipeline/references/interactive-mode.md:22 [ASK-CONTINUE] `| 1.5 | If overlaps were found, wait | '[Y to proceed with awareness / stop to wait]' |`
- .claude/skills/project-pipeline/references/interactive-mode.md:24 [ASK-CHOICE] `| 2 | If the reuse scan found 2+ candidates for a capability, ask which to extend (autonomous mode stops instead). Wait after artifacts are generated | '{capabi`
- .claude/skills/project-pipeline/references/interactive-mode.md:25 [ASK-CONTINUE] `| 3 | Wait after tasks are generated | '[Y to continue to branch creation / review {task-number} to view a task / stop to exit]' |`
- .claude/skills/project-pipeline/references/interactive-mode.md:26 [ASK-CONTINUE] `| 4 | Wait after the branch is pushed | '[Y to continue / stop to exit]' |`
- .claude/skills/project-pipeline/references/interactive-mode.md:71 [ASK-CONTINUE] `- Ask before starting the next task. The user can review the results between tasks.`
- .claude/skills/project-pipeline/references/interactive-mode.md:76 [ASK-CONTINUE] `Stop after the current step. Report what was created and how to continue, for example:`

#### .claude/skills/project-pipeline/SKILL.md

- .claude/skills/project-pipeline/SKILL.md:31 [FAIL-HALT] `- **Safety gates stop in both modes**: pre-flight (0.3), an incomplete spec (1), a reuse choice with 2+ candidates (2; interactive mode asks it as a question), `
- .claude/skills/project-pipeline/SKILL.md:52 [ASK-CONTINUE] `- **Session with an operator present** (autonomous or interactive mode): ask the user to confirm Plan Mode is on (the ⏸ indicator; Shift+Tab cycles modes). If i`
- .claude/skills/project-pipeline/SKILL.md:53 [ASK-CONTINUE] `- In Plan Mode, run the read-only work: Steps 0.3–1.7 and Step 2 Part 1 (discovery). Present the discovery summary and planned artifacts as the plan. Before the`
- .claude/skills/project-pipeline/SKILL.md:54 [ASK-CONTINUE] `- **Non-interactive session** (headless / '-p', nobody to press Shift+Tab): state that Plan Mode cannot be confirmed. Run Steps 0–1.7 read-only and stop with a `
- .claude/skills/project-pipeline/SKILL.md:58 [FAIL-HALT] `Ensure a clean baseline. Report the results; STOP on a failed critical check (both modes, no auto-fix).`
- .claude/skills/project-pipeline/SKILL.md:63 [ASK-CHOICE] `b. Clean tree: git status --porcelain        dirty → STOP; ask the user to commit first (not stash)`
- .claude/skills/project-pipeline/SKILL.md:64 [FAIL-HALT] `c. Current:    git fetch origin; git rev-list --count HEAD..origin/master    > 0 → STOP; pull origin/master first`
- .claude/skills/project-pipeline/SKILL.md:65 [FAIL-HALT] `d. Build:      dotnet build src/server/api/Sprk.Bff.Api/                     fails → STOP; a broken baseline cannot start a project`
- .claude/skills/project-pipeline/SKILL.md:78 [ASK-CONTINUE] `- **Autonomous**: log the warning and continue. **Interactive**: ask whether to merge first or continue.`
- .claude/skills/project-pipeline/SKILL.md:88 [FAIL-HALT] `IF a required section is missing or a placeholder → STOP; list what is missing; offer to help complete it`
- .claude/skills/project-pipeline/SKILL.md:112 [ASK-CONTINUE] `- Overlap → WARN with the PR number, title, branch and overlapping areas, plus options: coordinate scope, designate file ownership, or merge that PR first and r`
- .claude/skills/project-pipeline/SKILL.md:151 [ASK-CHOICE] `Step 3 defines it; Part 2 writes the file. A capability with 2+ viable candidates: interactive → ask the`
- .claude/skills/project-pipeline/SKILL.md:152 [ASK-CHOICE] `owner; autonomous → STOP at this gate with the options.`
- .claude/skills/project-pipeline/SKILL.md:221 [FAIL-HALT] `Any POML missing a required field → FAIL the step. Do not proceed to Step 4 with under-specified tasks.`
- .claude/skills/project-pipeline/SKILL.md:260 [ASK-CHOICE] `EPIC: required (devops-project-register D-12). Take it from design.md/spec.md if named; otherwise ask the`
- .claude/skills/project-pipeline/SKILL.md:274 [FAIL-HALT] `ANY check fails (including gh unavailable) → STOP. Do NOT start Step 5. Report ❌ with the failed check and the`
- .claude/skills/project-pipeline/SKILL.md:288 [ESCALATION-TRIGGER] `Start task execution after Step 4.2 passes. Follow the parallel groups in TASK-INDEX.md until all tasks are complete, an escalation is raised, or a compaction n`
- .claude/skills/project-pipeline/SKILL.md:308 [FAIL-HALT] `- Build fails → STOP. Do not dispatch the next wave. Report the breakage with the wave id. This catches incoherent changes across parallel agents before they co`
- .claude/skills/project-pipeline/SKILL.md:314 [ESCALATION-TRIGGER] `- 'blocked' with an 'escalation' reason (a fired '<escalation>' trigger → BLOCKED.md) is a legitimate outcome, not a failure. Do not retry it; surface it for th`
- .claude/skills/project-pipeline/SKILL.md:316 [ESCALATION-TRIGGER] `- **Retry rule**: retry only after the failure's cause is named and addressed (a fix, missing context supplied, or a switch to sequential execution). A failure `

#### .claude/skills/project-continue/SKILL.md

- .claude/skills/project-continue/SKILL.md:61 [ASK-CHOICE] `- If ambiguous: Ask user to specify`
- .claude/skills/project-continue/SKILL.md:69 [FAIL-HALT] `→ STOP`
- .claude/skills/project-continue/SKILL.md:106 [ASK-CHOICE] `→ ASK user preference`
- .claude/skills/project-continue/SKILL.md:151 [FAIL-HALT] `→ STOP and ask user to resolve manually`
- .claude/skills/project-continue/SKILL.md:152 [ASK-CONTINUE] `→ After resolution: "Ready to continue? [y]"`
- .claude/skills/project-continue/SKILL.md:361 [ESCALATION-TRIGGER] `**MUST request human input for:**`
- .claude/skills/project-continue/SKILL.md:395 [FAIL-HALT] `| Merge conflicts | List conflicts, stop for manual resolution |`
- .claude/skills/project-continue/SKILL.md:398 [ASK-CHOICE] `| Multiple tasks in-progress | "Ambiguous state. Which task to continue?" |`
- .claude/skills/project-continue/SKILL.md:399 [ASK-CONTINUE] `| Context budget high | Suggest /compact before proceeding |`

#### .claude/skills/code-review/references/bff-hygiene-check.md

- .claude/skills/code-review/references/bff-hygiene-check.md:47 [KEEP] `item 5 plus a root §6 escalation`

#### .claude/skills/code-review/SKILL.md

- .claude/skills/code-review/SKILL.md:93 [ASK-CHOICE] `ASK user what to review`

#### .claude/skills/adr-check/references/adr-validation-rules.md

- .claude/skills/adr-check/references/adr-validation-rules.md:46 [KEEP] `- ✅ The Placement Justification cites ADR-052 §3 signals and §4 costs; owner approval obtained for the first Function per tenancy model`
- .claude/skills/adr-check/references/adr-validation-rules.md:80 [ESCALATION-TRIGGER] `- Plugin code → remove; implement in the BFF write path. If genuinely insufficient, escalate via root CLAUDE.md §6.5 against the ADR-002 reopen criteria.`

#### .claude/skills/adr-check/SKILL.md

- .claude/skills/adr-check/SKILL.md:52 [ASK-CHOICE] `3. **If scope unclear**: Ask developer to clarify`
- .claude/skills/adr-check/SKILL.md:158 [KEEP] `- Not an excuse to bypass auth, security, or compliance ADRs without explicit human sign-off`
- .claude/skills/adr-check/SKILL.md:276 [ASK-CHOICE] `| No files specified and no git changes | Ask developer what to validate |`
- .claude/skills/adr-check/SKILL.md:277 [ASK-CHOICE] `| File path doesn't exist | Report error, ask for correct path |`

#### .claude/skills/context-handoff/SKILL.md

- .claude/skills/context-handoff/SKILL.md:95 [ASK-CHOICE] `- If ambiguous: Ask user`
- .claude/skills/context-handoff/SKILL.md:99 [FAIL-HALT] `→ STOP`
- .claude/skills/context-handoff/SKILL.md:193 [ASK-CONTINUE] `→ "Do you want me to commit the state checkpoint? [y/n]"`
- .claude/skills/context-handoff/SKILL.md:303 [ASK-CHOICE] `| Can't determine current task | Ask user: "Which task are you working on?" |`
- .claude/skills/context-handoff/SKILL.md:304 [ASK-CHOICE] `| Conflicting state in file | Ask user: "current-task.md shows task X, but you seem to be on Y. Which is correct?" |`

#### .claude/skills/conflict-check/SKILL.md

- .claude/skills/conflict-check/SKILL.md:174 [ESCALATION-TRIGGER] `| Watchlist match AND another active worktree shares the hot-path AND files overlap | **Hard warn + escalation**: '🛑 Hot-path {X} overlap with {project-Y} on fi`
- .claude/skills/conflict-check/SKILL.md:224 [ASK-CONTINUE] `→ ASK: Proceed anyway, coordinate, or wait?`

#### .claude/skills/push-to-github/SKILL.md

- .claude/skills/push-to-github/SKILL.md:82 [FAIL-HALT] `out (otherwise 'git fetch origin master:master'); STOP and report on refusal. Never 'git reset --hard',`
- .claude/skills/push-to-github/SKILL.md:145 [ASK-CONTINUE] `→ WARN: "You're on the main branch. Create a feature branch first?"`
- .claude/skills/push-to-github/SKILL.md:152 [FAIL-HALT] `→ STOP`
- .claude/skills/push-to-github/SKILL.md:154 [ASK-CONTINUE] `RUN quality checks (ask user first):`
- .claude/skills/push-to-github/SKILL.md:155 [ASK-CONTINUE] `→ "Should I run linting, code review, and ADR check before committing? (recommended)"`
- .claude/skills/push-to-github/SKILL.md:163 [FAIL-HALT] `→ IF lint errors OR critical issues: STOP and ask user to fix first`
- .claude/skills/push-to-github/SKILL.md:177 [ASK-CHOICE] `→ ASK: "These files are NOT staged for commit. Actions:"`
- .claude/skills/push-to-github/SKILL.md:181 [ASK-CHOICE] `4. Abort and investigate`
- .claude/skills/push-to-github/SKILL.md:182 [ASK-CHOICE] `→ REQUIRE explicit user decision before proceeding`
- .claude/skills/push-to-github/SKILL.md:185 [FAIL-HALT] `→ DO NOT proceed to Step 2 until resolved`
- .claude/skills/push-to-github/SKILL.md:222 [ASK-CHOICE] `→ ASK: "These tracking entries are not visible to the team. Actions:"`
- .claude/skills/push-to-github/SKILL.md:225 [ASK-CHOICE] `3. Abort and review the entries`
- .claude/skills/push-to-github/SKILL.md:280 [ASK-CONTINUE] `→ ASK: "Before merge, this change MUST have been exercised with ≥1`
- .claude/skills/push-to-github/SKILL.md:282 [ASK-CONTINUE] `Confirm:"`
- .claude/skills/push-to-github/SKILL.md:471 [FAIL-HALT] `WAIT until EVERY check reports a TERMINAL state (pass / fail / skipping).`
- .claude/skills/push-to-github/SKILL.md:562 [FAIL-HALT] `only, STOP on refusal). → Report: "✅ Main repo synced to {commit-sha}" or why it was not.`
- .claude/skills/push-to-github/SKILL.md:601 [FAIL-HALT] `| No changes to commit | Inform user, stop workflow |`
- .claude/skills/push-to-github/SKILL.md:602 [FAIL-HALT] `| Code review finds critical issues | Report issues, ask user to fix before continuing |`
- .claude/skills/push-to-github/SKILL.md:606 [FAIL-HALT] `| Merge conflicts | Stop and guide user through resolution |`

#### .claude/skills/merge-to-master/SKILL.md

- .claude/skills/merge-to-master/SKILL.md:49 [ASK-CHOICE] `| '/merge-to-master' | Audit (default) → user chooses action |`
- .claude/skills/merge-to-master/SKILL.md:55 [ASK-CONTINUE] `| 'task-execute' | After completing the **final task** in a project | Prompt: "Merge branch to master?" → Single Merge |`
- .claude/skills/merge-to-master/SKILL.md:135 [FAIL-HALT] `IF dirty: STOP — "Commit or stash changes before merging"`
- .claude/skills/merge-to-master/SKILL.md:167 [ASK-CHOICE] `Merge master into the branch, resolve there, re-run the build and affected tests, continue. Ask (root §6) only when a conflict forces a choice between two proje`
- .claude/skills/merge-to-master/SKILL.md:226 [FAIL-HALT] `→ WAIT for checks to reach a TERMINAL state before proceeding to Step 3.`
- .claude/skills/merge-to-master/SKILL.md:259 [KEEP] `→ Path B (Direct Local Merge) requires an EXPLICIT user instruction. "Protection`
- .claude/skills/merge-to-master/SKILL.md:291 [KEEP] `> Path B remains documented for genuine emergencies and requires both an explicit user request **and**`
- .claude/skills/merge-to-master/SKILL.md:305 [FAIL-HALT] `Proceed to Step 4 (build verify). If build fails, STOP — do not open the PR.`
- .claude/skills/merge-to-master/SKILL.md:349 [FAIL-HALT] `commits on master): STOP and report it. The merge already happened on GitHub.`
- .claude/skills/merge-to-master/SKILL.md:424 [ASK-CONTINUE] `ASK: "Fix build errors before pushing? [y/n]"`
- .claude/skills/merge-to-master/SKILL.md:427 [FAIL-HALT] `IF no: STOP — do NOT push broken code to master`
- .claude/skills/merge-to-master/SKILL.md:471 [ASK-CONTINUE] `**Wait for user** before deleting any branches.`
- .claude/skills/merge-to-master/SKILL.md:534 [FAIL-HALT] `| Working tree dirty | STOP — ask user to commit or stash first |`
- .claude/skills/merge-to-master/SKILL.md:535 [FAIL-HALT] `| Main checkout 'master' diverged from origin / A.6 refuses | STOP and report. Never pull-merge, reset, stash or checkout there — the owner resolves it in the m`
- .claude/skills/merge-to-master/SKILL.md:539 [FAIL-HALT] `| No unmerged branches found | Report "Master is current ✅" and stop |`
- .claude/skills/merge-to-master/SKILL.md:541 [KEEP] `| Push rejected | Pull and retry; if force needed, ask user explicitly |`
- .claude/skills/merge-to-master/SKILL.md:596 [FAIL-HALT] `| Merged on a green **required** check while other checks were red | Gated on the required checks alone ('Router' + 'Client lint (type-aware ratchet)'), so 'mer`
- .claude/skills/merge-to-master/SKILL.md:619 [ASK-CONTINUE] `All tasks complete + PR merged. Archive project? [y/N]`

#### .claude/skills/worktree-sync/SKILL.md

- .claude/skills/worktree-sync/SKILL.md:241 [FAIL-HALT] `IF build fails: STOP. Fix before opening the PR. NEVER open a PR on a red solution build.`
- .claude/skills/worktree-sync/SKILL.md:252 [FAIL-HALT] `#    failed — treat UNSTABLE as a STOP, not as a green light. Only CLEAN proceeds.`
- .claude/skills/worktree-sync/SKILL.md:261 [FAIL-HALT] `#    If that command prints nothing or exits non-zero, it is a parse/tool failure: STOP and`
- .claude/skills/worktree-sync/SKILL.md:269 [FAIL-HALT] `STOP — diagnose. Do NOT merge because "only Router is required".`
- .claude/skills/worktree-sync/SKILL.md:272 [FAIL-HALT] `IF a check is still 'pending' after the poll window: STOP and report which one.`
- .claude/skills/worktree-sync/SKILL.md:327 [FAIL-HALT] `STOP. Report it. Do NOT reset, checkout, or stash over someone's changes.`
- .claude/skills/worktree-sync/SKILL.md:346 [ASK-CHOICE] `ASK user how to proceed`
- .claude/skills/worktree-sync/SKILL.md:381 [FAIL-HALT] `REPORT: "{N} conflicts — resolve before continuing"`
- .claude/skills/worktree-sync/SKILL.md:448 [FAIL-HALT] `| 'git fetch' fails | STOP — network/auth issue. Suggest 'dev-cleanup' skill. |`

#### .claude/skills/worktree-setup/SKILL.md

- .claude/skills/worktree-setup/SKILL.md:61 [ASK-CHOICE] `**ASK user:**`
- .claude/skills/worktree-setup/SKILL.md:98 [FAIL-HALT] `(Corrected 2026-10-10: this said 'cd C:\code_files\spaarke; git fetch origin master:master', which git`
- .claude/skills/worktree-setup/SKILL.md:114 [FAIL-HALT] `→ STOP`
- .claude/skills/worktree-setup/SKILL.md:118 [FAIL-HALT] `→ STOP`
- .claude/skills/worktree-setup/SKILL.md:136 [ASK-CONTINUE] `→ ASK: "Open existing worktree? (y/n)"`
- .claude/skills/worktree-setup/SKILL.md:141 [ASK-CONTINUE] `→ ASK: "Use existing branch? (y/n)"`
- .claude/skills/worktree-setup/SKILL.md:143 [ASK-CHOICE] `→ If no: ASK for different project name`
- .claude/skills/worktree-setup/SKILL.md:190 [ASK-CHOICE] `**ASK user:**`
- .claude/skills/worktree-setup/SKILL.md:211 [FAIL-HALT] `→ STOP`
- .claude/skills/worktree-setup/SKILL.md:231 [FAIL-HALT] `→ STOP`
- .claude/skills/worktree-setup/SKILL.md:301 [KEEP] `→ ASK: "Force remove anyway? (y/n)"`
- .claude/skills/worktree-setup/SKILL.md:302 [KEEP] `→ If no: STOP`
- .claude/skills/worktree-setup/SKILL.md:370 [ASK-CHOICE] `**ASK user:**`
- .claude/skills/worktree-setup/SKILL.md:399 [KEEP] `→ ASK: "Discard changes? (y/n)"`
- .claude/skills/worktree-setup/SKILL.md:400 [KEEP] `→ If no: STOP`
- .claude/skills/worktree-setup/SKILL.md:405 [KEEP] `→ ASK: "Proceed anyway? You will lose unmerged commits. (y/n)"`
- .claude/skills/worktree-setup/SKILL.md:406 [KEEP] `→ If no: STOP`
- .claude/skills/worktree-setup/SKILL.md:413 [ASK-CHOICE] `What is the new project name? (use kebab-case, e.g., "playbook-builder")`
- .claude/skills/worktree-setup/SKILL.md:420 [FAIL-HALT] `Run '/merge-to-master' Step A.6 against 'C:\code_files\spaarke' (HEAD guard, fast-forward only, STOP on`
- .claude/skills/worktree-setup/SKILL.md:468 [ASK-CONTINUE] `ASK: "Rename worktree folder to match new project? (y/n)"`

#### .claude/skills/repo-cleanup/SKILL.md

- .claude/skills/repo-cleanup/SKILL.md:329 [KEEP] `IF user approves cleanup:`
- .claude/skills/repo-cleanup/SKILL.md:393 [KEEP] `<step order="13">Review cleanup report and approve removals</step>`
- .claude/skills/repo-cleanup/SKILL.md:446 [KEEP] `Proceed with cleanup? (y/n)`
- .claude/skills/repo-cleanup/SKILL.md:529 [KEEP] `- Never delete files in 'src/', 'docs/' without explicit approval`
- .claude/skills/repo-cleanup/SKILL.md:541 [KEEP] `| Cleanup deletes files that were actually intentional (e.g., '.gitkeep' placeholders, archived projects under '_archive/') | Skill applied "ephemeral" heuristi`
- .claude/skills/repo-cleanup/SKILL.md:558 [KEEP] `Archive this project? [y/N]`
- .claude/skills/repo-cleanup/SKILL.md:563 [KEEP] `Operator confirmation still required — never auto-archive (F3 explicit gate).`

#### .claude/skills/test-diet/SKILL.md

- .claude/skills/test-diet/SKILL.md:226 [KEEP] `2. Apply approved deletions via 'git rm' / Edit`

#### .claude/skills/project-defer-issue-tracking/SKILL.md

- .claude/skills/project-defer-issue-tracking/SKILL.md:89 [ASK-CHOICE] `OR ask: "Which project does this belong to? [list /projects subdirs]"`
- .claude/skills/project-defer-issue-tracking/SKILL.md:92 [ASK-CHOICE] `ASK: "This isn't inside a project. File against the repo root or a specific project?"`
- .claude/skills/project-defer-issue-tracking/SKILL.md:263 [ASK-CONTINUE] `| 'push-to-github' Step 1.6 (NEW) | Before push: scan 'notes/defer-issues.md' for entries with empty GitHub Issue URL. If found, prompt: "You have N defer/issue`
- .claude/skills/project-defer-issue-tracking/SKILL.md:265 [ASK-CONTINUE] `| 'task-execute' Step 9.5 | If quality gate uncovers an issue the task can't fix, prompt: "File as ISS-{NNN}?" |`
- .claude/skills/project-defer-issue-tracking/SKILL.md:312 [ASK-CHOICE] `| Entry would duplicate an existing entry (same title or anchor) | Show existing entry, ask: update existing or file new? |`

#### .claude/skills/devops-project-sync/SKILL.md

- .claude/skills/devops-project-sync/SKILL.md:34 [FAIL-HALT] `- If pointer block missing: STOP and suggest '/devops-project-register'`

#### .claude/agents/implementer.md

- .claude/agents/implementer.md:12 [ESCALATION-TRIGGER] `Sonnet at 'high' effort ('.claude/constraints/agent-cost.md', "Choosing a model and effort"). The brief gives you the files, the expected behaviour and a refere`
- .claude/agents/implementer.md:21 [ESCALATION-TRIGGER] `- **Size:** if the brief will clearly take more than about 100 tool steps, stop and say how to split it.`

#### .claude/agents/researcher.md

- .claude/agents/researcher.md:46 [FAIL-HALT] `If the caller asks you to do work that's out of scope (executing a project task, writing code, doing code review), respond with a brief explanation of why this `

#### .claude/constraints/agent-cost.md

- .claude/constraints/agent-cost.md:66 [ESCALATION-TRIGGER] `**Escalate on evidence.** If an agent's result is wrong despite a clear brief, re-run that piece one tier up and say why in a line. If it skipped verification, `

#### .claude/constraints/azure-deployment.md

- .claude/constraints/azure-deployment.md:128 [KEEP] `**Threshold for escalation**:`
- .claude/constraints/azure-deployment.md:130 [KEEP] `- Cumulative size ≥ 55 MB: escalate to architecture review BEFORE merging the task that would tip it over.`
- .claude/constraints/azure-deployment.md:131 [KEEP] `- Cumulative size ≥ 60 MB: HARD STOP. Roll back or extract; do not exceed the ceiling without an ADR amendment to ADR-029.`

#### .claude/constraints/bff-extensions.md

- .claude/constraints/bff-extensions.md:51 [KEEP] `- **MUST** check 'dotnet list package --vulnerable --include-transitive' before adding any package. New packages MUST NOT introduce HIGH-severity CVEs into the `
- .claude/constraints/bff-extensions.md:89 [KEEP] `**Exception clause**: Exceptions require explicit code review sign-off citing reason (e.g., "test already covers new behavior via existing parametric case", "ch`
- .claude/constraints/bff-extensions.md:231 [KEEP] `- **Avoid**: ad-hoc 'Deploy-BffApi.ps1' from a worktree when another project is mid-test — confirm in team channel first`
- .claude/constraints/bff-extensions.md:338 [KEEP] `- **MUST NOT** add packages that introduce known HIGH-severity CVEs (no upstream fix → escalation in '.claude/rules/bff-hygiene.md' item 5)`
- .claude/constraints/bff-extensions.md:347 [ESCALATION-TRIGGER] `Use this table when designing new functionality. **All four "BFF" answers → BFF. Three or four "elsewhere" answers + concrete justification → write a design doc`

#### .claude/constraints/copilot-tenant.md

- .claude/constraints/copilot-tenant.md:21 [KEEP] `| R6 | The **owner** makes every admin-center, Entra, Azure portal, Copilot Studio, Power Platform admin and Teams Developer Portal change. Sessions write the s`
- .claude/constraints/copilot-tenant.md:28 [ASK-CHOICE] `2. Send the register row to the spaarke-ai-platform-consolidation-r1 session, which coordinates AI work across projects (or add it on that project's branch) and`
- .claude/constraints/copilot-tenant.md:29 [KEEP] `3. Give the owner the upload steps (R6). After upload, ask for the Users-tab screenshot (R7).`

#### .claude/constraints/plugins.md

- .claude/constraints/plugins.md:50 [ESCALATION-TRIGGER] `- ✅ **MUST** escalate via root CLAUDE.md §6.5 (against the ADR-002 reopen criteria) before proposing any plugin`

#### .claude/constraints/pcf.md

- .claude/constraints/pcf.md:149 [KEEP] `- ❌ **MUST NOT** add new native subgrids without tech lead approval`

#### .claude/constraints/ai.md

- .claude/constraints/ai.md:72 [KEEP] `- ❌ **MUST NOT** cache raw document bytes without ADR-015 approval`

#### .claude/constraints/provisioning.md

- .claude/constraints/provisioning.md:89 [KEEP] `- Thresholds: '≥+5 MB single-task delta' → explicit justification required; '≥55 MB cumulative' → architecture review; '≥60 MB' → HARD STOP.`
- .claude/constraints/provisioning.md:148 [KEEP] `- If Entra, Graph or SPE rejects the FIC-acquired token: **STOP and ask the owner.** A Key Vault certificate is A4's sanctioned alternative and is an owner deci`
- .claude/constraints/provisioning.md:195 [KEEP] `app for this (force sync) — ask the owner first if a live run shows the alternate key is not enough.`
- .claude/constraints/provisioning.md:297 [KEEP] `- Drift-detection handlers (H10 for setup registry) MUST audit-log the drift + rotate/repair automatically OR escalate per §6.5 (if drift indicates an ADR confl`
- .claude/constraints/provisioning.md:328 [KEEP] `- Client-cred rotation cadence: **retired for the BFF identity** (secret-free per ADR-028 A4 + E-3 CLOSED 2026-08-24; §6.5 resolution 2026-08-25 — no client sec`

#### .claude/rules/bff-hygiene.md

- .claude/rules/bff-hygiene.md:21 [KEEP] `- Thresholds: ≥ +5 MB per task needs explicit justification in the PR (a trigger, not a ban); ≥ 55 MB cumulative triggers an architecture review; ≥ 60 MB is a h`
- .claude/rules/bff-hygiene.md:23 [KEEP] `5. **No new HIGH-severity CVE** from 'dotnet list package --vulnerable --include-transitive'. Fix it by upgrading (or replacing) the package. If no fixed versio`
- .claude/rules/bff-hygiene.md:24 [KEEP] `6. **Update tests.** Changes under 'Sprk.Bff.Api/Services/' add or update tests in 'tests/unit/Sprk.Bff.Api.Tests/'. Endpoints that map unconditionally need unc`

#### docs/procedures/AI-CODING-PROCEDURES-GUIDE.md

- docs/procedures/AI-CODING-PROCEDURES-GUIDE.md:32 [ASK-CONTINUE] `1. Claude enters Plan Mode (enforced — confirms before proceeding)`
- docs/procedures/AI-CODING-PROCEDURES-GUIDE.md:279 [KEEP] `**What happens**: Claude uses 'mcp__dataverse__create_record' to insert a row. Requires user confirmation for write operations.`
- docs/procedures/AI-CODING-PROCEDURES-GUIDE.md:434 [KEEP] `At **>85%**: Emergency checkpoint and stop.`
- docs/procedures/AI-CODING-PROCEDURES-GUIDE.md:587 [ASK-CONTINUE] `- If all POML tasks complete AND PR merged → prompt "Archive project? [y/N]" (per F3 — explicit gate, never auto-archives)`

#### docs/procedures/bff-deploy-emergency.md

- docs/procedures/bff-deploy-emergency.md:49 [KEEP] `**Backup approver**: currently NONE. If the project owner is unavailable, emergency deploy CANNOT proceed via this procedure. (Owner-unavailability is an unreso`
- docs/procedures/bff-deploy-emergency.md:58 [KEEP] `2. **Obtain owner approval** — the project owner adds a comment to the issue with the literal text: 'Approved: emergency deploy authorized — <reason summary>'. `

#### docs/procedures/context-recovery.md

- docs/procedures/context-recovery.md:60 [ASK-CONTINUE] `6. Asks if you're ready to continue`
- docs/procedures/context-recovery.md:122 [ASK-CONTINUE] `4. Report: "Task 013 was in progress. Steps 1-5 complete. Next: Step 6 - Add dark mode support. Ready to continue?"`
- docs/procedures/context-recovery.md:200 [ASK-CHOICE] `→ ASK user: "Which project should I continue working on?"`
- docs/procedures/context-recovery.md:273 [ASK-CONTINUE] `Ready to continue. Proceed?"`
- docs/procedures/context-recovery.md:619 [ASK-CHOICE] `| Conflicting state | Ask user to clarify current work |`

#### docs/procedures/dev-bff-deploy-coordination.md

- docs/procedures/dev-bff-deploy-coordination.md:8 [KEEP] `Every active project lands code on the dev BFF, and a deploy ships all of master at once. So one session runs each deploy end to end: it collects the checks, de`
- docs/procedures/dev-bff-deploy-coordination.md:13 [KEEP] `2. **Peer OKs for that SHA.** Ask each active BFF project. In 2026-11: ontology, word-add-in, field-mapping and ebilling; provisioning gave a standing OK. Use '`
- docs/procedures/dev-bff-deploy-coordination.md:37 [KEEP] `6. **After-notices** to every peer: SHA, receive time, readback, rollback target. Projects with post-deploy work (a field-mapping re-seed, an ebilling import) r`
- docs/procedures/dev-bff-deploy-coordination.md:42 [KEEP] `## Rollback (a live change: owner approval first)`
- docs/procedures/dev-bff-deploy-coordination.md:50 [KEEP] `- Live reads are read-only, and the commands are shown to the owner before they run. Every live change needs owner approval and a stated rollback.`
- docs/procedures/dev-bff-deploy-coordination.md:52 [KEEP] `- One deploy at a time. Wait until the previous deploy's gate has passed before starting the next.`

#### docs/procedures/parallel-claude-sessions.md

- docs/procedures/parallel-claude-sessions.md:228 [ASK-CONTINUE] `[Y to proceed with awareness / stop to wait]`
- docs/procedures/parallel-claude-sessions.md:231 [ASK-CONTINUE] `**Human action**: Decide whether to proceed or wait.`
- docs/procedures/parallel-claude-sessions.md:343 [ASK-CONTINUE] `| **Project start (Step 1.5)** | Detects PR overlap | Proceed or wait |`
- docs/procedures/parallel-claude-sessions.md:346 [ASK-CONTINUE] `| **Before push** | Reviews changes | Confirm commit message |`
- docs/procedures/parallel-claude-sessions.md:347 [ASK-CONTINUE] `| **Before merge** | Shows PR status | Approve and merge |`
- docs/procedures/parallel-claude-sessions.md:358 [ASK-CONTINUE] `| Rebase execution | User must run commands |`
- docs/procedures/parallel-claude-sessions.md:359 [KEEP] `| Merge | User must approve |`

#### docs/procedures/production-release.md

- docs/procedures/production-release.md:228 [KEEP] `Complete **all** checks before starting a release. Any failure is a hard stop.`
- docs/procedures/production-release.md:419 [KEEP] `**GATE**: BFF API health check must pass before proceeding to Dataverse deployment.`
- docs/procedures/production-release.md:478 [KEEP] `**GATE**: Solution import must succeed before proceeding. Check for import errors in the Power Platform Admin Center if the import fails.`
- docs/procedures/production-release.md:652 [KEEP] `IF validation fails → STOP (do not proceed to next environment)`

#### docs/procedures/testing-and-code-quality.md

- docs/procedures/testing-and-code-quality.md:207 [ASK-CONTINUE] `| **UI Testing** | After deployment | Issues reported | User confirms start |`
- docs/procedures/testing-and-code-quality.md:208 [KEEP] `| **Repo Cleanup** | Project end | None (informational) | User approves deletions |`
- docs/procedures/testing-and-code-quality.md:228 [ASK-CONTINUE] `| Fix warnings now vs later | code-review | "Fix warnings now or proceed?" |`
- docs/procedures/testing-and-code-quality.md:229 [ASK-CONTINUE] `| Start UI testing | ui-test | "Run browser-based testing? [Y/n]" |`
- docs/procedures/testing-and-code-quality.md:231 [KEEP] `| Approve file deletions | repo-cleanup | Review report, approve removals |`
- docs/procedures/testing-and-code-quality.md:244 [ASK-CONTINUE] `│           👤 USER DECIDES: "Fix warnings now or proceed?"`
- docs/procedures/testing-and-code-quality.md:256 [ASK-CONTINUE] `👤 USER DECIDES: "Run browser-based testing? [Y/n]"`
- docs/procedures/testing-and-code-quality.md:903 [ASK-CONTINUE] `👤 PROMPT: "UI tests defined. Run browser-based testing? [Y/n]"`
- docs/procedures/testing-and-code-quality.md:962 [ASK-CONTINUE] `Claude: "UI tests defined for this task. Run browser-based testing? [Y/n]"`
- docs/procedures/testing-and-code-quality.md:1081 [ASK-CONTINUE] `Proceed with cleanup? (y/n)`
- docs/procedures/testing-and-code-quality.md:1716 [ASK-CONTINUE] `│     IF warnings → 👤 "Fix now or proceed?" ─────────────►──┤`
- docs/procedures/testing-and-code-quality.md:1732 [ASK-CONTINUE] `│ 👤 "Run browser-based testing? [Y/n]"`
- docs/procedures/testing-and-code-quality.md:1780 [KEEP] `• Approve file deletions`

## Part 2: CI unit tests

All paths are under `.github/workflows/`.

### (a) What makes the full .NET unit suite advisory

- ci-router.yml:381 `# (non-blocking) per spec FR-A03 — handled by 'allowed-skips: tier2' in` (that comment is out of date: line 504 reads `allowed-skips: tier1,prereqs`; tier2 is left out of the adjudication JSON instead).
- ci-router.yml:397-399 job `tier2`, name `Tier 2 (Advisory)`, `needs: classify`, calls ci-tier2-advisory.yml.
- ci-router.yml:421 `run-unit-tests: ${{ needs.classify.outputs.dotnet_tests == 'true' && 'true' || 'false' }}` (filter at 187 onward).
- ci-router.yml:458 `# tier2 is ADVISORY per FR-A03 — it must never be able to fail this gate.`; the comment block 458-481 explains: `allowed-failures: tier2` covers FAILURE only, a `timeout-minutes` kill reports CANCELLED, which turned the Router red (17/17 runs on one branch, 2026-08-24), so tier2 is excluded by construction.
- ci-router.yml adjudication step (:483-492): `name: Build adjudication set (tier2 excluded — advisory per FR-A03)`; the JSON holds only `classify`, `tier1`, `prereqs`.
- ci-tier2-advisory.yml:3 `# Tier 2 advisory CI per spec FR-A03 / NFR-02`; contract lines below it: `ADVISORY ONLY. NEVER blocking. NEVER referenced by branch protection.`
- ci-tier2-advisory.yml:290 (`full-unit-tests-shard`) and :521 (`full-unit-tests`) `continue-on-error: true`; steps at 358, 393, 409, 527 too.
- ci-tier2-advisory.yml:210-285 timeout and sharding history (suite reached 48m50s, run cancelled every time, split into shards).
- ci-router.yml:378-396 cost comment: unit tests run on every PR and master push; on push only the unit tests run.
- Blocking subset: ci-tier1-blocking.yml:1354-1362 `BFF Seam Tests (blocking)` runs the `.Seam.` namespaces of Sprk.Bff.Api.Tests.

### (b) How the Router verdict is computed

- Workflow `CI` (ci-router.yml). Jobs: `classify` (:131), `tier1` (:332, needs classify, skipped when docs_only or draft), `prereqs` (:352, needs classify), `tier2` (:397, needs classify, same `if` as tier1), `router-result` (:450, name `Router`, `if: always()`, `needs: [classify, tier1, prereqs, tier2]` :453).
- Step 1 writes JSON with the results of classify, tier1, prereqs. Step 2 `re-actors/alls-green@v1.3.0` (:498) with `allowed-skips: tier1,prereqs` (:504). Failure or cancellation of classify, tier1 or prereqs fails `Router`. Step 3 writes a summary table.

### (c) Unit tests on master

`gh run list --workflow ci-tier2-advisory.yml --branch master` returns `[]` (it is a `workflow_call`, so runs belong to ci-router.yml). Figures below are the last 30 ci-router.yml runs on master, 2026-12-21 01:23Z to 2026-12-23 05:17Z.

| `Tier 2 (Advisory) / Full Unit Tests (Debug)` | Runs |
|---|--:|
| ran; all 6 shard verdicts `pass` (from job logs) | 17 |
| skipped (`run-unit-tests` false) | 6 |
| job absent (tier2 not run, or run still in progress) | 7 |
| failed | 0 |

The job and shard conclusions are `success` regardless of test results (continue-on-error), so the pass count comes from the 102 `verdict-Debug-*.txt: pass` log lines; no `##[warning]` lines appeared. `master-ci-alert.yml:10,128-132` raises `tier2-master/full-unit-tests` from these verdicts.

Durations in minutes (job start to completion, completed shard jobs):

| Shard | n | median | min | max |
|---|--:|--:|--:|--:|
| api-office | 18 | 7.2 | 4.8 | 7.7 |
| api-insights-integration | 18 | 8.3 | 6.5 | 10.8 |
| office-version-save | 18 | 7.1 | 4.9 | 8.5 |
| api-ai-finance-external | 18 | 12.0 | 8.6 | 14.3 |
| api-seam | 18 | 14.4 | 12.2 | 17.4 |
| rest | 17 | 20.1 | 15.9 | 25.8 |
| all shards, first start to last finish | 18 | 21.0 | 13.1 | 26.1 |

(n=18 includes the finished shards of the in-progress run.)

### (d) Test projects and CI commands

| Project (`tests/...csproj`) | CI command |
|---|---|
| unit/Sprk.Bff.Api.Tests | tier2:396 `dotnet test -c Debug --no-build --filter <shard>` (solution-wide); tier1:746 (GoldenUtteranceEval), :885 (FidelityGate), :1392-1415 (seam); deploy-bff-api.yml:220 (`-c Release`); nightly-health.yml:158, :703; office-addins-tests.yml:860; publish-bff-artifact.yml:353 |
| Spaarke.ArchTests | tier1:532 (full), :793 (TenantIsolation); tier2:608 (router passes `run-adr-compliance` false); adr-audit.yml:36; publish-bff-artifact.yml:391, :402 |
| integration/Spe.Integration.Tests | tier1:610, :676 (filtered); nightly-health.yml:563-576 |
| integration/Sprk.Provisioning.ControlPlane.NightlyTests | nightly-health.yml:1107 |
| integration/Sprk.Bff.Api.IntegrationTests, unit/Spaarke.Core.Tests, unit/Spaarke.Scheduling.Tests, unit/Spaarke.Rules.* (3) | tier2 shards (`rest`, if in Spaarke.sln); nightly-health.yml:687-696 loops over Spaarke.sln test projects. Spaarke.Rules.Tests and .Cli.Tests also in rules-content-ci.yml (comment at :16) |
| integration/Mcp.Conformance.Host | a host project; used by tier1 `mcp-conformance` (:1217), no `dotnet test` line found |
| integration/Sprk.Provisioning.ControlPlane.LoadTests | no explicit `dotnet test` line found |

Solution membership of each project was not checked.

### (e) SpaarkeAi bundle and PCF builds

| Workflow | What | Triggers |
|---|---|---|
| deploy-spaarke-ai.yml (`build` :81, `npm run build` :104) | SpaarkeAi bundle, then dev deploy; production manual | push to master on `src/solutions/SpaarkeAi/**`, listed shared libs and solutions, the workflow file (:30-57); `workflow_dispatch`. No pull_request trigger |
| pcf-build-prod-nightly.yml (:347 `npm run build:prod`) | every PCF with a `build:prod` script | cron `0 8 * * *`; `workflow_dispatch` |
| ci-standalone-checks.yml:465-485 | PCF ESLint only, no build | pull_request, push master (docs paths ignored), dispatch |
| ci-tier2-advisory.yml:184-190 | PCF lint only | via Router |
| client-lint.yml | type-aware lint incl. SpaarkeAi, no bundle build | pull_request, merge_group, push master (paths), dispatch |
| client-tests.yml | jest for client packages | cron `0 7 * * *`; dispatch |

ci-tier1-blocking.yml `npm run build` lines (:1259-1304) build `src/client/widgets/*`, not SpaarkeAi or PCF.

### deploy-bff-api.yml excerpts


Lines 30-60:

```yaml
      environment:
        # 'dev' was removed 2026-12-23: every job targets spaarke-bff-prod, so a dev run
        # deployed to production resources.
        description: 'Target environment (production only)'
        required: true
        type: choice
        options:
          - production
        default: 'production'

permissions:
  contents: read
  id-token: write  # Required for OIDC-based Azure login

concurrency:
  group: deploy-bff-api-${{ github.event.inputs.environment || 'production' }}
  cancel-in-progress: false  # Never cancel in-progress deployments

env:
  DOTNET_NOLOGO: true
  DOTNET_SKIP_FIRST_TIME_EXPERIENCE: true
  DOTNET_CLI_TELEMETRY_OPTOUT: true
  DOTNET_VERSION: '10.x'
  API_PROJECT: src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj

jobs:
  # ──────────────────────────────────────────────────────────────────────────
  # Job 1: Build & Publish
  # ──────────────────────────────────────────────────────────────────────────
  build:
    name: Build API
```

Lines 240-255:

```yaml
    runs-on: ubuntu-latest
    needs: [build, test]
    if: |
      always() &&
      needs.build.result == 'success' &&
      (needs.test.result == 'success' || needs.test.result == 'skipped')
    environment: staging  # Auto-approve for staging

    env:
      RESOURCE_GROUP: rg-spaarke-platform-prod
      APP_SERVICE: spaarke-bff-prod
      SLOT_NAME: staging

    steps:
      - name: Checkout
        uses: actions/checkout@v6
```

Lines 355-368:

```yaml
  swap-production:
    name: Swap to Production
    runs-on: ubuntu-latest
    needs: verify-staging
    environment: production  # FR-09: requires reviewer approval

    env:
      RESOURCE_GROUP: rg-spaarke-platform-prod
      APP_SERVICE: spaarke-bff-prod
      SLOT_NAME: staging

    steps:
      - name: Azure Login
        uses: azure/login@v2
```
