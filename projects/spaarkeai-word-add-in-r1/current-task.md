# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives + gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log + `notes/handoff-history/` (do not load on recovery).

> **Last Updated**: 2026-12-02. Tasks 141, 143, 146, 147 ✅ closed (owner Outlook + Word check PASS). **Now: task 148** (Quick Save dialog compact + themed, owner "Yes, go ahead"). Then 144 (owner questions open).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task 148 (IN PROGRESS 2026-12-02)** | STANDARD, opus/high, main session. POML `tasks/148-quick-save-dialog-compact-and-themed.poml`. Files: `shared/commands/quickSaveDialog.ts` (size `{30,35}` today; theme param), `shared/commands/notify.html` (hard-coded light colours today). Plan: worktree `C:\wt148`, branch `fix/word-addin-148` from origin/master; new jest suite (add to ci-gated-suites.txt from the main session); add-in site deploys on merge (no upload). **PR #3555** (head d5db8a1e0a, bound, Auto-fix OFF): size 25×30 (was 30×35), compact centred page (max 420px), `?theme=` from the opener via new `shared/taskpane/services/hostThemeKind.ts` (rule extracted from `useTheme`), page head script + tokens (dark error `#e37d80`), Word `notify()` themed too. New suite `quickSaveDialog.compactThemed.test.ts` (10/15 fail on master; in ci-gated-suites) + Word notify theme test; full jest 185/2360; tsc 68; build OK. Review (sonnet): 3 F4 fixed; K: theme read at open. Researcher: size = % of display, no per-host table, dialog cannot read officeTheme (Outlook needs Mailbox 1.14 in the opener). **Next:** owner merge go → `gh pr merge 3555 --auto --merge` → deploy run → owner live check (dark Outlook + Word: small window, matching theme) → close 148. |
| **Task 149 (open, not started)** | ISS-045 #3554 moved here (owner 2026-12-02: "there is no 'communication owner' … find where this work item will be addressed by a currently active project session"). No active session owns `Spaarke.Communication.Components`; the last changes to `provenance.ts` were this project's task 140. Next: owner go → write POML (FULL; client `provenance.ts` + maybe the rung's provenance/`targetName`), worktree `C:\wt149`. Task 148 merged e4c53c0001 (PR #3555, 2026-12-02 17:48Z). The push deploy never fired (GitHub Actions major outage) → owner go "Yes, start it" → `workflow_dispatch` run 46950300533 on master 5b3c0e476b (contains e4c53c0001) **success**; live `outlook/` + `word/commands-notify.html` carry the theme script (checked). **Next:** owner live check of Quick Save (dark Outlook + Word: small window, matching theme) → close 148. The PR's one CI failure (ebilling multipart 499 test race) is ebilling's: fix PR #3561 (tests only, their owner's go). |
| **Owner check 2026-12-02 (results)** | PASS: attachment-only save with no record; same-name "(2)"; saved-card icons; shared mailbox (package 1.1.5 uploaded); Word loads and saves. Not separately reported: the add under an unfiled saved email (143). Item 1 (Spaarke menu from the Apps flyout opens at the top-left of the screen): Outlook host placement; workaround = the pinned toolbar button; no change. Item 2 → task 148. Item 3: review card titled with an attachment name → **ISS-045 #3554** (communications); clearing the filing in the panel cleared only the communication while the .eml kept its matter slot (pane reads the .eml slot first) + "un-Related from the add-in" → **task 144** (row note added). |
| **Task 144 (design)** | Communication and Document always filed to the same record. Inventory `notes/144-email-filing-alignment-inventory.md`, DRAFT design `notes/144-email-filing-alignment-design.md` (peers recommend A: copy, mirror inside `RecordOwnershipResolver.ReparentAsync`). Owner asks (2026-11-30, 2026-12-02): change or clear the filed record from Outlook. No unfile route exists (`PATCH /api/communications/{id}/filing` clears the communication only). Open owner questions: Q0 (A/B) + Q1-Q6; un-filing from the add-in clears the email, its attachments or both; offer change-to-another-record → POML. |
| **Dev BFF** | Live 32928f2e2d (uac-r2 GATE PASS 2026-12-02; contains 143 3580b766bd, 145 1bf1be58c7, 146 8403dd5ce6; no Office/Communication server change since 2fe93e583f). |
| **Worktrees to remove** | `C:\wt147`, `C:\wt146`, `C:\wt146p`, `C:\wt145p`, `C:\wt145`, `C:\wtrev143`, `C:\wt143`, `C:\wt141`, `C:\wt142`, `C:\wt136`–`C:\wt140`, only with `scripts/worktree/Remove-WorktreeSafe.ps1`. `C:\wt137pub` needs manual deletion (tell the owner). |
| **Deploy rule** | Dev BFF deploys only through uac-r2, on the owner's exact-SHA go in uac-r2's session. The add-in deploys on every master merge. uac-r2 sends BEFORE / LIVE / GATE notices: check each candidate's base contains our merged SHAs (`git merge-base --is-ancestor`). |
| **Owner questions open** | 144 (above). Older: the pane message for ebilling's 413 `too_large`. |
| **Tell others** | field-mapping-r1 (W3) and the Compose/mailbox owners: duplicate notifications no longer carry the document link (143). |
| **Other open items** | `deploy-spaarke-ai.yml` paths omit `src/client/shared/Spaarke.Communication.Components/**` (file or fix); task 090 wrap-up (`/test-diet`). NOTE: stash@{0} cfc415984e is intake-pipeline-r1's — leave it. |

## Still with the owner
- Test-diet deletions (`notes/test-diet-report.md`); #996 blocking gate (ruleset choice); 125/135 checks; ISS-001 has no GitHub issue; F-g leftover `event` entry in EntityAccessFilter; task 065 leftover checks.
- Quality alerts #1821, #1906, #2866 (failing nightly checks; do not fix).
- Prod Entra: the add-in's `brk-…://addins.spaarke.com` redirect on prod `1958aec2`. Teams admin: reject the duplicate "Spaarke portal" submission `5d88b948…` (keep `60055573…`). Excel/PowerPoint add-in (no go yet).

## Word Email tab: templates + AI draft (ontology D-220, owner ruling 2026-11-12)
- Ontology task 189 builds `GET /api/communications/templates`. Then this project adds the pane side as a new task. Trigger: ontology sends the master SHA + contract.

## Submit Invoice
- **Slice C (needs the owner's explicit go):** remove Invoice from Save and "+ New" in both hosts; tell the owner Word loses Invoice save; then tell ebilling for 096.
- ebilling task 123 upload contract agreed (`projects/ebilling-r1/notes/123-upload-contract.md` on `task/ebilling-123`); the pane's supporting-files choice stays unwired until 123 merges.

## Peers (SendMessage by session name)
- `uac-r2`: dev BFF deploys (owner go per SHA); access reviews; review of the 144 design (re-file path owner).
- `field-mapping-r1`: Office create paths (W3); review of the 144 design.
- `ebilling-r1`, `ontology-r1`: as before.
