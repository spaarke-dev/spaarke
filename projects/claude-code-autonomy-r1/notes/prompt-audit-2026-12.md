# Prompt audit: Claude Code configuration for `C:\code_files\spaarke`

> **Date**: 2026-12-23
> **Produced by**: `/doctor prompt-audit` (Claude Code 2.1.354), run in the main checkout on `master` at `b5b356aade`
> **Status**: report and proposed diff only. No configuration file was edited.

## Assumptions and coverage

- **Project root:** `C:/code_files/spaarke`. **Target model:** Claude Fable 5.2 (the session that ran the audit). The subagents pin their own models (`fable`, `sonnet`, `opus`) and were read against those.
- **Git history was not used.** The repository config sets `extensions.worktreeConfig`, which the audit's safety check treats as a stop. So the audit could not tell which side of a conflict is newer, and those conflicts are flagged, not rewritten.
- **The symbolic-link listing timed out** (100 s). The top-level config folders were checked individually instead; none is a link.
- **Read in full:** root `CLAUDE.md`, both rule files, all 4 subagents, 5 of 13 commands, `task-execute/SKILL.md`, and 4 memory files.
- **Pattern search plus excerpts only:**
  - the other 69 skills, including `provision-environment` (243 KB);
  - the other 8 commands;
  - 8 module `CLAUDE.md` files;
  - 173 `projects/*/CLAUDE.md` files;
  - 28 `feedback_*.md` memory files.
- **Not audited:**
  - `.claude/worktrees/**` (other checkouts);
  - `C:/code_files/.claude` (holds only `agent-memory`);
  - plugin skills (`legal`, `commercial-legal`): no skill files found under `~/.claude/plugins`, only a cache JSON that was not opened;
  - the `knowledge/**/AGENTS.md` sample.
- **Not present:**
  - `CLAUDE.local.md`, `AGENTS.md`, `.claude/CLAUDE.md`, `.claude/output-styles`;
  - anything under `~/.claude` in rules, skills, commands, agents or output styles;
  - a managed-policy file;
  - imports in root `CLAUDE.md`.
- .env files, credential files, private keys, and a coding agent's settings and MCP files are outside this audit, so a prompt or model ID kept in one may not have been checked.

## Summary

The always-loaded files are in good shape: root `CLAUDE.md`, the rule files and the subagents carry reasons, scope and no emphasis inflation. The problems are drift between files:

1. **Three different rules for `pac pcf push`** across the deploy skills and the PCF module file.
2. **`task-execute` marks steps "MANDATORY / NOT optional" that its own rigor table says to skip.** Fable 5.2 follows the stricter wording, so MINIMAL and STANDARD tasks do more than the table intends.
3. **Two skills are registered with broken descriptions.** `_template` shows as `<!--` and `master-deploy` as "Master Deploy" in every session's skill list.

Counts: Group 1 (dated prompt text) 4. Group 2 (brittle config) 15. Group 3 (descriptions) 3. Group 4 (request config) not applicable; the subagent roster check found zero redundancy.

This audit did not run your code or prompts, so it has not measured what any change does on your project. Test each change before you rely on it.

## Findings: high confidence

| # | Location | Evidence | Pattern and why | Action |
|---|---|---|---|---|
| H1 | `.claude/agents/researcher.md:18` | "existing ADRs (`ADR-*.md` at the project root)" | Group 2, volatile specifics. No `ADR-*.md` exists at the root; they are in `.claude/adr/` (51 files) and `docs/adr/`. | rewrite |
| H2 | `.claude/commands/adr-check.md:18`, `:33-41` | "(currently ADR-001–ADR-021)" and the "Key ADRs by Domain" table | Group 2, volatile specifics. ADRs now run to ADR-052; the table omits ADR-028, which root §17 names for auth. | rewrite, remove table |
| H3 | `.claude/skills/_template/SKILL.md:1-26` | Frontmatter sits below an HTML comment | Group 3. The file loads as a skill named `_template` with description `<!--`. | flag: moving it breaks 5 references (`check-skill-length.py`, its test, `ci-tier2-advisory.yml:642`, `ai-procedure-maintenance/SKILL.md:254`, the changelog) |
| H4 | `.claude/skills/task-execute/SKILL.md:281-283`, `:295`, `:429-431`, `:463` vs `:117-127` | "This step is NOT optional. Do NOT skip" vs the table's "⏭️ Skip" at MINIMAL or STANDARD | Group 2, contradiction in one file. Line 698 ("unless rigor is MINIMAL") shows the table is the intent. | flag: the passage that would change is a prohibition. Suggested: drop "(MANDATORY)" from the four headings and replace 283 with "Load these at the depth the rigor table sets, before implementing." |
| H5 | `pcf-deploy/SKILL.md:166`, `commands/dataverse-deploy.md:53`, `task-create/SKILL.md:280` vs `dataverse-deploy/SKILL.md:50-51`, `:234`, `:607-642`, `:774` vs `src/client/pcf/CLAUDE.md:57` | "NEVER use `pac pcf push`" vs "use `pac pcf push --publisher-prefix sprk` when solution imports empty" vs "dev-loop convenience only" | Group 2, contradiction across files. Behavior depends on which skill loaded. | flag: the owner decides whether the empty-import fallback survives; then one file states it and the others point to it |
| H6 | `.claude/rules/credentials.md:21` (same date at `.claude/constraints/provisioning.md:57`, `:63`) | "time-boxed hold (sunset 2026-11-23)" | Group 2, time-sensitive content. The date passed a month ago; the text says the owner re-reviews at sunset. | flag: safety rule; needs the owner's re-review, not an edit |

## Findings: medium confidence

| # | Location | Evidence | Pattern and why | Action |
|---|---|---|---|---|
| M1 | 10 command files: `adr-check.md:22`, `ai-procedure-maintenance.md:32`, `code-review.md:27`, `dataverse-deploy.md:32`, `pull-from-github.md:28`, `push-to-github.md:28`, `repo-cleanup.md:32`, `task-create.md:25`, `use-case-to-design.md:36`, `worktree-setup.md:35` | "**IMPORTANT**: When this command is invoked, you MUST:" | 1a, boosters. `design-to-spec.md` already uses the plain form. | rewrite |
| M2 | Root `CLAUDE.md:102`; `task-create/SKILL.md:181`, `:201`, `:213`, `:217`, `:223`, `:236` | "Execution defaults to Sonnet 5"; "Sonnet 5 respects effort strictly" | Group 2, pinned model names. `implementer` runs the `sonnet` alias, and `agent-cost.md:63` says "Sonnet 5.5": three names for one tier. | rewrite to "Sonnet" |
| M3 | `pcf-deploy/SKILL.md:2`, `:17` | "(AP-1 fix verified 2026-05-14)"; "Wrong 'NEVER use npm run build:prod' instruction was removed" | Group 2 history narrative and 1d migration-relative phrasing. Line 2 is the description, sent every session; line 17 restates a rule that no longer exists. | rewrite, remove |
| M4 | `pcf-deploy/SKILL.md:45`; `dataverse-deploy/SKILL.md:25` | "🚨 Critical Rules (MEMORIZE THESE)"; "These rules are MANDATORY." | 1a, boosters. The rules stay (fragile operations); the markers add nothing when each rule already says MUST or NEVER. | rewrite |
| M5 | `task-execute/SKILL.md:530` | "An earlier version capped work at '2 fix rounds' … that reading is wrong and withdrawn." | 1d, migration-relative phrasing. Describes a rule the model never saw. | rewrite, keeping the owner's quote |
| M6 | `task-execute/SKILL.md:667-670` | "Ready to begin? [Y/N]" after every task | Group 2, unsourced ask-first rule on a routine step (Fixed process guidance). Root §4 maps "continue / keep going" to running the next task. | rewrite (proposed only) |
| M7 | `.claude/skills/master-deploy/SKILL.md:1` | No frontmatter; listed as "Master Deploy" | Group 3, under-described. Its when-to-use text exists at lines 6-7 but never reaches the skill list. | add |
| M8 | `.claude/commands/project-status.md:1` | No frontmatter; listed as "/project-status" | Group 3, under-described. | add |
| M9 | 12 of 13 command files | Same names as skills | Group 2, duplicates that drift. The session's skill list shows the skill text for all 12, so the commands appear shadowed. `code-review.md:50-54` uses a severity scheme the skill replaced with F/K classes. | flag: the shadowing was inferred from the skill list, not from Claude Code's documentation. If confirmed, delete the 12, and H2 and M1 become moot |

## Flags and low confidence (no edit proposed)

Memory paths below are under `C:\Users\ralph\.claude\projects\C--code-files-spaarke\memory\`.

- **Memory index.** `MEMORY.md` lists 2 of 78 memory files. The 28 `feedback_*.md` rules are not in the index that loads each session.
- **Memory vs project, package size.** `feedback_bff-deployment-safety.md:17,19` says to verify the BFF package is "~61 MB". Root `CLAUDE.md` §10 makes ≥ 60 MB a hard stop.
- **Memory, dead reference.** `feedback_merge-commit-no-verify.md:21` cites "CLAUDE.md §9 'never skip hooks'". §9 is Security and has no such text.
- **Memory vs skills, merging.** `merge-without-asking.md` (2026-12-23) says to merge finished PRs without asking. `task-execute/SKILL.md:682` ("Merge now? [y/n]") and `merge-to-master/SKILL.md:167` still ask. Changing the skills loosens an approval gate, so this is the owner's decision.
- **Memory vs `master-deploy`.** `master-deploy/SKILL.md:14,28` says "run autonomously. No questions", including the BFF. The memory rule of 2026-11-26 routes DEV BFF deploys through one session.
- **`task-execute/SKILL.md:92,129` vs `:170`.** "Report after EACH step" against "skip … forced interim progress summaries". History cannot order them. Fable 5.2 tends to go quiet on long runs, so the reporting line may be the one to keep.
- **Emphasis density, low confidence.** `provision-environment` (69 hits), `dataverse-deploy` (38), `push-to-github` (19). Content stays; these were not read in full. `dataverse-deploy:790` itself refers to "the four 🚨 CRITICAL callouts" for one point.
- **Project files.** 17 `projects/*/CLAUDE.md` files match old model names or `pac pcf push`. Not examined individually.

If output looks shallower after the M1 and M4 edits, raise the effort in the agent definitions or the session, not the wording.

## Proposed diff

M2's first hunk touches root `CLAUDE.md`. H1, H2, M2 and M6 are proposals for the owner to confirm even on a general "clean it up" request.

```diff
--- .claude/agents/researcher.md   (H1)
@@ 18
-   - The project's existing ADRs (`ADR-*.md` at the project root)
+   - The project's existing ADRs (`.claude/adr/ADR-*.md` for the concise rules; `docs/adr/` for full history)

--- .claude/commands/adr-check.md   (H2)
@@ 18
-This command executes the `adr-check` skill to validate that code complies with the current ADR index in `docs/adr/INDEX.md` (currently ADR-001–ADR-021).
+This command executes the `adr-check` skill to validate that code complies with the current ADR index in `docs/adr/INDEX.md`.
@@ 33-41
-## Key ADRs by Domain
-(table, 9 lines)

--- the 10 command files listed in M1
-**IMPORTANT**: When this command is invoked, you MUST:
+When this command is invoked:

--- CLAUDE.md   (M2)
@@ 102
-Execution defaults to Sonnet 5 at effort `high`;
+Execution defaults to Sonnet at effort `high`;

--- .claude/skills/task-create/SKILL.md   (M2)
@@ 181
-task **execution defaults to Sonnet 5**.
+task **execution defaults to Sonnet**.
@@ 201
-Sonnet 5 respects effort strictly.
+Sonnet respects effort strictly.
@@ 213
-Sonnet 5 follows instructions literally
+Sonnet follows instructions literally
@@ 217
-Sonnet 5 over-triggers on it
+Sonnet over-triggers on it
@@ 223
-(the Sonnet-5 tokenizer yields ~30% more tokens for the same text)
+(the current Sonnet tokenizer yields ~30% more tokens for the same text)
@@ 236
-and Sonnet 5 tends to push to *a* completion
+and Sonnet tends to push to *a* completion

--- .claude/skills/pcf-deploy/SKILL.md   (M3, M4)
@@ 2
-description: Build, pack, and deploy PCF controls to Dataverse via solution ZIP import — uses npm run build:prod for production mode (AP-1 fix verified 2026-05-14)
+description: Build, pack, and deploy PCF controls to Dataverse via solution ZIP import — uses npm run build:prod for production mode
@@ 17
-> **AP-1 fix verified in skill** (2026-05-14): Wrong "NEVER use npm run build:prod" instruction was removed. … for incident history.
@@ 45
-## 🚨 Critical Rules (MEMORIZE THESE)
+## Critical Rules

--- .claude/skills/dataverse-deploy/SKILL.md   (M4)
@@ 25
-**These rules are MANDATORY. See [PCF-DEPLOYMENT-GUIDE.md](../../../docs/guides/PCF-DEPLOYMENT-GUIDE.md) for full details.**
+Full details: [PCF-DEPLOYMENT-GUIDE.md](../../../docs/guides/PCF-DEPLOYMENT-GUIDE.md).

--- .claude/skills/task-execute/SKILL.md   (M5)
@@ 530
-**🔴 Owner correction (BINDING).** The limits below cut CEREMONY: unnecessary review passes, re-reviews of untouched code, speculative findings and pseudo-fixes. They **never** limit FIXING. An earlier version capped work at "2 fix rounds", which let a confirmed security defect wait on a round count; that reading is wrong and withdrawn. Owner: *"we should never allow known broken code to not be fixed just because it takes more than 2 rounds."*
+**Limits apply to ceremony, never to fixing (BINDING).** The limits below cut unnecessary review passes, re-reviews of untouched code, speculative findings and pseudo-fixes. A round count is never a reason to leave a confirmed defect unfixed. Owner: *"we should never allow known broken code to not be fixed just because it takes more than 2 rounds."*

--- .claude/skills/task-execute/SKILL.md   (M6)
@@ 667-670
 5. REPORT to user:
    "✅ Task {completed_id} complete.
-    Next task: {next_id} - {next_title}
-    Ready to begin? [Y/N]"
+    Next task: {next_id} - {next_title}"
+   If the user asked for this one task, stop here. If they asked to continue through
+   the tasks ("continue", "keep going", a wave or pipeline run), begin the next task.

--- .claude/skills/master-deploy/SKILL.md   (M7)
@@ 1
+---
+name: master-deploy
+description: Deploy every deployable surface (code pages, web resources, BFF API) to spaarkedev1 from one unified master HEAD after several PRs have merged. Not for a single code page (use its Deploy-*.ps1) or a BFF-only change (use bff-deploy).
+---
+
 # Master Deploy

--- .claude/commands/project-status.md   (M8)
@@ 1
+---
+description: Report the status of all projects under projects/ (or one named project) and the recommended next step
+---
+
 # /project-status
```

A better description on `master-deploy` (M7) also makes it easier to trigger, and it deploys without asking. Settle the `master-deploy` conflict flagged above before taking that hunk.

`.claude`, `docs`, `scripts` and `.github` were searched for the text these hunks change. Nothing else quotes it apart from the two things already noted: H2's own file and the `_template` references in H3.
