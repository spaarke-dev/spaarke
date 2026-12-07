# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-07 (checkpoint during project initialization)
> **Recovery**: self-contained; read this, then `design.md` §9/§12 and `spec.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active work** | Project initialization via `/project-pipeline` (NOT a POML task). Session scope ends at: tasks created + project registered. No task execution in this session. |
| **Branch / worktree** | `work/messaging-communication-app-r4` (renamed from `claude/messaging-attachments-bef751`) in `C:/code_files/spaarke-worktrees/demo-w2-ai-content-c381ab`; based on origin/master `7639101098`; not pushed yet |
| **Committed** | design.md (owner Q1–Q5 decided), spec.md (18 FRs, ADR-046 Path B), notes/reuse-scan.md — last commit `721afe2f17` |
| **Uncommitted** | this file only |
| **Pipeline progress** | Pre-flight ✅ (clean, 0 behind, BFF build 0/0). Staleness: 287 work branches, several with unmerged commits (informational). Overlap: open PR #1293 touches a ConversationView test (informational). Spec ✅; ADR tension ADR-046 Path B ✅. Hot-path: BFF shared with many; direct file overlap word-add-in-r1, field-mapping-r1, uac-r2 (+SPA-r4, email-r5). Discovery done (see project-setup args in design §7/spec). |
| **Next action** | `project-setup` Steps 3–7: README.md, plan.md (WBS), CLAUDE.md (from `.claude/skills/project-setup/references/claudemd-template.md`), notes/decisions.md, notes subfolders. Then `task-create` (~18 POMLs + TASK-INDEX.md, lint `scripts/Validate-TaskPoml.ps1`), then pipeline Step 4 (INDEX.md row, commit, push) and 4.2 (register under Epic #431, label). Then shared-notes hand-over + report. |

## Open items / agreements (do not re-derive)
- **Owner decisions (2026-12-07)**: Q1 new r4 project; Q2 files AND existing documents (email pattern); Q3 widen types now (png, jpeg, gif, xlsx, pptx; SprkChat list unchanged); Q4 explain + handle ACS retirement here; Q5 Spaarke-native channel, drop ACS (assessment first, owner confirms before removal).
- **word-add-in-r1 split (agreed)**: it owns filing inside `MaterializeAsync` (#3880: source type, 158 helper, classifier, re-file). r4 owns SendMessageAsync caller, byte read, UI, and the `AllowedContentTypes` constant. r4 caller PR merges only after #3880 on master. Tell word-add-in-r1 before the email-side gate change lands. Helper signature arrives with 158's merge SHA.
- **provisioning-r1**: provisioning NOT blocked (`deployAcsMessaging` default false). Reviews the provisioning part of ACS removal (customer.bicep/json, SubscriptionReadinessOptions + H1 tests, inventory doc).
- **Issues**: #3881 (fix here), #3880 (word-add-in-r1), #3885 (ACS retirement; corrected by comment).
- **Rules**: no deploys (uac-r2 runs every dev deploy, reviews access PRs); no live Dataverse/Azure change without owner go in this project's session.
- **Gotcha**: never run `python -` heredocs in Bash here (hung once this session).
