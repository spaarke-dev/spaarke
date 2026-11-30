# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives + gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log + `notes/handoff-history/` (do not load on recovery).

> **Last Updated**: 2026-11-30. Task 145 ✅ closed (owner Outlook check PASS). **Next: task 146** (owner "Yes, add (2)"), then 144 (owner questions open).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task 146 (NEXT)** | Same-name attachments get distinct document names (`exhibit1 (2).pdf`; `sprk_filename` keeps the attachment's own name and every saved-name match keys on it) + the "Saved to Spaarke" card's icons (top right; View Document / Open record with the ADR-025 entity icon, Briefcase for a matter / Copy Link with the link icon; one icon map with the record picker). POML `tasks/146-same-name-document-names-and-saved-card-icons.poml`, FULL, opus/high. Before the worker change: tell field-mapping-r1 (W3). Owner words 2026-11-30: "for the attachments they have the same document name" → "Yes, add (2)"; icons: "Should be to the top right; also not duplicate icons; we have a standard matter icon and the 'copy link' should be the link icon not the copy icon". |
| **Task 145 (closed 2026-11-30)** | PR #3349 merged 1bf1be58c7; live on dev since BFF 5d7286a9bb and in every later dev build (latest gate PASS: ab23e2aaec, base master 93dee771f2, contains 1bf1be58c7). Owner check: mailbox-captured email with two different exhibit1.pdf → two documents on two stored files (read back from dev). The pane's own save path for that case was not exercised live. |
| **Task 144 (design)** | Communication and Document always filed to the same record. Inventory `notes/144-email-filing-alignment-inventory.md`, DRAFT design `notes/144-email-filing-alignment-design.md` (peers recommend A: copy, mirror inside `RecordOwnershipResolver.ReparentAsync`). **Owner 2026-11-30: "what if the user wants to change it? i don't see how to do that in the UI"** (saved view in Outlook has no way to change the filed record, inventory row 8) — reconcile with the 2026-11-27 decision that re-filing is done in Email Reconciliation (Change action opening it for this email, or an in-pane re-file through the same path). Owner Q0 (A/B) + Q1-Q6 + this → POML. |
| **Tasks 141 + 143** | Both merged and live on dev (143 = 3580b766bd, in every dev build since). Owner Outlook check of 143's cases (attachments without the email or a record; "Already in Spaarke") still open → then close 141 and 143. |
| **Worktrees to remove** | `C:\wt145p`, `C:\wt145`, `C:\wtrev143`, `C:\wt143`, `C:\wt141`, `C:\wt142`, `C:\wt136`–`C:\wt140`, only with `scripts/worktree/Remove-WorktreeSafe.ps1`. `C:\wt137pub` needs manual deletion (tell the owner). |
| **Deploy rule** | Dev BFF deploys only through uac-r2, on the owner's exact-SHA go in uac-r2's session. The add-in deploys on every master merge. uac-r2 sends BEFORE / LIVE / GATE notices: check each candidate's base contains our merged SHAs (`git merge-base --is-ancestor`). Mcp OriginCheck=Enforce is on dev since fe9df633b4; the add-in makes no `/mcp` calls (checked 2026-11-30). |
| **Owner questions open** | 144 Q0-Q6 + the Outlook change question above. Older: the pane message for ebilling's 413 `too_large`; confirm ISS-043 was meant (not ISS-034). |
| **Tell others** | field-mapping-r1 (W3) and the Compose/mailbox owners: duplicate notifications no longer carry the document link (143). |
| **Other open items** | `deploy-spaarke-ai.yml` paths omit `src/client/shared/Spaarke.Communication.Components/**` (file or fix); task 090 wrap-up (`/test-diet`). NOTE: stash@{0} cfc415984e is intake-pipeline-r1's — leave it. |

## Still with the owner
- Test-diet deletions (`notes/test-diet-report.md`); #996 blocking gate (ruleset choice); 125/135 checks; ISS-001 has no GitHub issue; F-g leftover `event` entry in EntityAccessFilter; task 065 leftover checks.
- Mention: three stray python processes spinning since 11/23–24 (PIDs 41460, 84288, 43772); quality alerts #1821, #1906, #2060, #2067 (failing nightly checks; do not fix).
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
