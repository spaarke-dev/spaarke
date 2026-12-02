# Provisioning-Runs Registry

> **Created by**: `customer-provisioning-orchestration-r1` task 203a per punch list row A05.
> **Source-of-truth spec**: [`projects/customer-provisioning-orchestration-r1/notes/provisioning-run-structure-design.md`](../projects/customer-provisioning-orchestration-r1/notes/provisioning-run-structure-design.md).
> **Analog of**: [`projects/INDEX.md`](../projects/INDEX.md) — one row per coding project ↔ one row per provisioning run.

Every folder under `provisioning-runs/` (except `_archive/` and `_templates/`) is one bounded customer-provisioning transaction with (a) declared intake, (b) tracked handler progress, (c) manual-gate log, (d) postmortem lessons. Runs older than 90 days move to `_archive/` preserving the same 8-file structure.

Runs are authored INCREMENTALLY by `/provision-environment` skill during execution — Step 0 creates the folder + `intake.md`; Step 5 appends `manual-gates.md`; Step 7 writes `lessons-learned.md`. Templates for each per-run file live at [`_templates/`](_templates/).

Storage discipline: `provisioning-runs/` lives in the **main git repo at root**, NOT in per-worktree copies. Worktrees don't own runs; runs belong to Spaarke platform ops.

---

## Active runs

| runId | customerId | tenancyModel | profile | started | ended | status | lessons-count | tenant-hot-path* | link |
|-------|-----------|--------------|---------|---------|-------|--------|---------------|------------------|------|
| `b6941254-ac1b-42a6-8b12-dec7587090fc` | acme | Model1 | spaarke-hosted-model2 | 2026-10-15 | 2026-10-20 | Completed | 62 | Y (Exchange app roles, SPE container type, L2 Worker sidecar) | [lessons](acme-b6941254-ac1b-42a6-8b12-dec7587090fc/lessons-learned.md) · [handoff](../runs/b6941254-ac1b-42a6-8b12-dec7587090fc.md) · [run log](../projects/customer-provisioning-orchestration-r1/notes/t186-acme-run-log.md) |
| `3b6f7b65-033d-400b-bba4-59541a0cc340` | acme | Model1 | spaarke-hosted-model2 | 2026-11-20 | 2026-11-23 | Completed | 9 | N (upgrade: SpaarkeMaster 1.3.0.0 → 1.3.2.1, BFF pinned) | [lessons](acme-3b6f7b65-033d-400b-bba4-59541a0cc340/lessons-learned.md) · [handoff](../runs/3b6f7b65-033d-400b-bba4-59541a0cc340.md) · [run log](../projects/customer-provisioning-orchestration-r1/notes/t186-acme-run-log.md) |
| `85561c4a-0c28-41a8-ad35-66f0aede9ce9` | acme | Model1 | spaarke-hosted-model2 | 2026-11-25 | 2026-11-25 | Completed | 4 | N (upgrade: SpaarkeMaster 1.3.2.1 → 1.3.3.0, BFF pinned) | [lessons](acme-85561c4a-0c28-41a8-ad35-66f0aede9ce9/lessons-learned.md) · [handoff](../runs/85561c4a-0c28-41a8-ad35-66f0aede9ce9.md) · [run log](../projects/customer-provisioning-orchestration-r1/notes/t186-acme-run-log.md) |
| `7a7cbda1-325e-4cad-a1a5-351bb866d414` | acme | Model1 | spaarke-hosted-model2 | 2026-11-26 | 2026-11-26 | Completed | 1 | N (upgrade: no version change; H3 Demo-only operator client; H13 429 resumed once) | [lessons](acme-7a7cbda1-325e-4cad-a1a5-351bb866d414/lessons-learned.md) · [handoff](../runs/7a7cbda1-325e-4cad-a1a5-351bb866d414.md) |
| `fe9ec82b-1b7c-4fdc-9a65-f02de36064cd` | acme | Model1 | spaarke-hosted-model2 | 2026-11-27 | 2026-11-27 | Completed | 1 | N (upgrade: no version change; brings demo seeds W1/W2/W4; H13 429 resumed once) | [handoff](../runs/fe9ec82b-1b7c-4fdc-9a65-f02de36064cd.md) |
| `e054b844-8622-4f7b-b278-76891199babe` | acme | Model1 | spaarke-hosted-model2 | 2026-12-02 | 2026-12-02 | Completed | 2 | N (upgrade: BFF 2026.12.02-110 at gated 3e619c5ed0; H9 Kudu 504 and H13 429 each resumed once) | [handoff](../runs/e054b844-8622-4f7b-b278-76891199babe.md) |

T186, the first live run. Intake, handler progress and manual gates were kept in the run log rather than the per-run file set below; the folder holds the Step 7 postmortem.

`*tenant-hot-path`: Y if the run touched a shared tenant resource that another concurrent run might contend on (SPE container-type, shared BFF Entra app-reg, per-tenant KV RBAC bootstrap). Feeds the shared-tenant coordination workflow (analog of `/conflict-check`). Updated atomically by skill Step 6 (Completion Handoff) — no cron.

## Archived runs (>90 days old)

See [`_archive/`](_archive/) — same 8-file per-run structure preserved. Move by human decision after the run's postmortem has been rolled up into [`PROVISIONING-PREREQUISITES.md`](../docs/guides/PROVISIONING-PREREQUISITES.md) / [`.claude/patterns/provisioning/`](../.claude/patterns/provisioning/) updates.

## Per-run folder shape (from structure design)

```
{customerId}-{runId}/
├── CLAUDE.md                # per-run AI context (loaded when in dir)
├── intake.md                # analog of spec.md — operator's inputs + decisions
├── prerequisites-check.md   # PROVISIONING-PREREQUISITES.md verification snapshot
├── preflight-report.md      # H0 output + Step 2 preflight report
├── handler-log.md           # analog of current-task.md — LIVE handler progress
├── manual-gates.md          # H0.5 / H8 / H11 / any WaitingOnGate transitions
├── handoff-report.md        # final report — supersedes runs/{runId}.md
└── lessons-learned.md       # mandatory Step 7 postmortem
```

Templates at [`_templates/`](_templates/) — copy on run start.
