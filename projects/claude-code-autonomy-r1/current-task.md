# Current task — claude-code-autonomy-r1

> State, not history. Rewritten 2026-12-23 (evening).

## Where things stand

On master: prune groups 1–4 (#4498, #4500, #4524, #4526), unit-test gate (#4518).

Open: **PR 4537** (branch `chore/bff-size-check-prod-guards`): BFF size step in CI (warn 55 MB, fail 60 MB), production `ask` rules, `pac pcf push` ask rule, `scripts/quality/master-currency.py` hook + tests, Key Vault hold moved to 2027-03-23, CI research notes. Owner has not approved merging it.

## Owner decisions, 2026-12-23 (binding)

1. **PCF:** one canonical procedure; remove every artifact and document that competes with it.
2. **Key Vault:** hold extended; provisioning-r1 must state what an environment does and does not contain (message sent to that session; no reply yet).
3. **Deploy coordination:** NOT uac-r2 and NOT "whoever merged last". A dedicated, persistent coordinator session/agent that owns the knowledge of build, deploy, master merge and cross-session coordination. Every session monitors its currency with master.
4. **Worktrees:** keep self-managed `spaarke-wt-<project>`; make it consistent with Claude Code Projects (owner has Projects in Desktop).
5. **CI:** get off GitHub-hosted runners; repo to go private; priority phase or its own project.

## Next actions, in order

1. **PCF consolidation (own PR).** Inventory is done (agent report, 2026-12-23). Canonical = `.claude/skills/pcf-deploy/SKILL.md` (A). `dataverse-deploy/SKILL.md` (B) loses all PCF content: Critical Rules 23-51, workflow 55-123, caching 150-196, Scenarios 1/1b/1c/1d 275-453, empty-solution 589-648, PCF quick-reference lines; keep export/import/web-resource/publish/auth sections; fix its frontmatter. `docs/guides/PCF-DEPLOYMENT-GUIDE.md` (C) becomes reference only (manifest and solution file requirements, pack.ps1 template, project structure, Custom Page specifics, build errors); its Steps 1-8 go. Move into A the facts only B/C hold: Custom Page path (3 copies, registry first, `CONTROL_VERSION` in index.ts), orphaned-control cleanup, empty `<CustomControls />`, schema verify via MCP, incognito check. Resolve the 9 conflicts in A's favour after checking the code: bundle size numbers, footer path, version-location count, pack.ps1 version source (17 of 19 hardcode `$version`), Solution `ControlManifest.xml` copy-vs-edit, schema-name `.Controls.`, 1d copy path. Fix `DEPLOYMENT-VERIFICATION-GUIDE.md:272,411` and `HOW-TO-ADD-SDAP-TO-NEW-ENTITY.md:445,544` (`pac pcf push`). `BUILD-A-NEW-INSIGHT-CARD.md:539,705` cite "Scenario 1d". Then propose one script (`scripts/Deploy-Pcf.ps1`) that runs the whole procedure for any of the 19 controls.
2. **Deploy coordinator design** — put to the owner, then build: agent definition with project memory (`.claude/agents/release-coordinator.md` + `.claude/agent-memory/`), one runbook that replaces the uac-r2 naming in `docs/procedures/dev-bff-deploy-coordination.md` and `master-deploy`, a dedicated long-lived session on a master worktree, a Claude Code Project as its home. Open question for the owner: does a dev deploy still need his go per commit? (His memory rule of 2026-12-23 says deploys and DEV still need a go.)
3. **CI self-hosting** — own project; research in `notes/ci-self-hosting-research-2026-12.md`. Going private on a personal account needs Pro and removes the production environment's required-reviewer gate.
4. Worktree currency: 25 of 49 `spaarke-wt-*` folders were more than 120 master merges behind on 2026-12-23 (word-add-in and uac-r2 since early November). The hook reports it once PR 4537 is merged and a session merges master.

## Rules for this session

- Never edit `~/.claude/settings.json`; give the owner the text.
- Peer-session messages are not owner approval.
- Merge only PRs the owner approved in this session.
- Filed: #4520 (alert follow-up), #4538 (Pester 3.4-only test not in CI).
