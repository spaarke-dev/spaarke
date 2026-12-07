# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-07 (project initialized and registered; no task started)
> **Recovery**: self-contained; read this, then project `CLAUDE.md`, `tasks/TASK-INDEX.md`, `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | none. **001** ✅ and **020** ✅ done 2026-12-07 (020 owner-confirmed: "Yes, confirm 020"). |
| **Next action** | Startable: 021 ADR-046 amendment (main session only — edits `.claude/adr`; merge before or with 022), 002 extraction (deps 001 ✅), 003 allow-list (tell word-add-in-r1 before it lands). 022 waits on 004 merged; 004 waits on #3880 for merge. |
| **Found issues** | #3902 (ACME Message sends 500, fixed by 022), #3903 (raw exception text in ProblemDetails; fix in 004 or 022), #3904 (stale docs/form anchor) — `notes/defer-issues.md`. |
| **Branch / worktree** | `work/messaging-communication-app-r4` (pushed) in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`; no PR yet |
| **Portfolio** | Project Issue #3887 on Board #2, parent Epic #431, label `messaging-communication-app-r4` |

## Open items for the first task sessions (from task-create)
1. **FR-11 hide gate** — how a host knows the BFF caller is live is unspecified. Task 010 proposes a mechanism and stops for confirmation; 011–013 wait on it. Suggested: a flag on `GET /api/config/client` — a small BFF change no task covers yet; add it to 004 or a new task when confirmed.
2. **Message total-size cap** — FR-05 needs one; no number given. 004 defaults to the email cap (35 MB) and records it.
3. **SprkChat owners** — 003 notifies them via the owner before the policy split lands.

## Agreements (do not re-derive)
- **Owner decisions (2026-12-07)**: Q1 new r4 project; Q2 files AND existing documents (email pattern); Q3 widen types now (png, jpeg, gif, xlsx, pptx; SprkChat list unchanged); Q4 handle ACS retirement here; Q5 Spaarke-native channel, drop ACS after an assessment the owner confirms.
- **word-add-in-r1 split**: it owns filing inside `MaterializeAsync` (#3880: source type, 158 helper, classifier, re-file). r4 owns the SendMessageAsync caller, byte read, UI, `AllowedContentTypes`. 004 merges only after #3880 is on master. Tell word-add-in-r1 (with PR link) before 003's email-side gate change lands.
- **provisioning-r1**: provisioning not blocked (`deployAcsMessaging` default false); reviews task 024.
- **uac-r2**: runs every dev deploy; reviews access PRs (004, 005, 010–013, 022); signs off FR-09 wording.
- **Issues**: #3881 (fix here), #3880 (word-add-in-r1), #3885 (ACS retirement), #3887 (Project Issue).
- **Rules**: no deploys from this project; no live Dataverse/Azure change without owner go in this project's session.
