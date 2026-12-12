# bff-performance-r1 — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

A **closed-scope performance project**: make the Create-record wizards' Finish ≤ 15 s (≤ 20 s with attached wizard files)
and stop the `by-regarding` poll being the top BFF route, through P1–P9 only (spec.md § In Scope). It is **not** a
code-quality program: no refactoring for its own sake, no new infrastructure, no access-model changes, not the record-create
pipeline, not the untraced routes, not the nightly App Insights alert (spec.md § Out of Scope). **Timebox: 3 weeks of
execution from the first task**; stop rules in design.md §2.3.

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`.

## 2. Binding rules for this project

- MUST keep the scope to P1–P9. A new item needs the owner's OK **with measured evidence and a saving**; without a yes it goes to the backlog (design §2.3).
- MUST touch only the code a P-item needs. A defect found on the way: fix it if it is in a touched path, else `/project-defer-issue-tracking` — never absorb it into scope.
- MUST keep the **thread step inline** on every send; enqueue the tail **after** the attachment rows; job archive == inline `ArchiveToSpe` rule (incl. D-217); archive failure → the existing single bell (FR-01).
- MUST keep `archivedDocumentId` / `archivalWarning` in the send response, null when queued (FR-01; owner 2026-12-08).
- MUST run queued work app-only; a tail step that needs the caller's token stays inline (ADR-052).
- MUST enqueue wizard indexing from the attach endpoint with the document id; a final failure → one bell to the uploader, at most one per document (FR-02).
- MUST keep Finish results in input order; the Analysis wizard's primary document is the first file chosen (FR-03).
- MUST NOT add a cache mechanism: widen `RecordOwnerLookupCache`; never keep not-found/ambiguous (FR-06).
- MUST NOT use `MetadataService` for reads that must run under the caller's token; use `CallerMetadataReadMemo` (FR-07).
- MUST NOT add a job type, queue, endpoint, package, Dataverse column or deployable (NFR-05).
- MUST measure the publish-size delta against a fresh master build on every BFF task (root §10).
- Public repo: commits, PRs, issues and notes describe behaviour, never a security weakness (NFR-08).
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue — never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5):
- None (spec.md § ADR Tensions). Compliance decisions: ADR-052 (token-bound steps stay inline), ADR-009 (request/run scope only).

## 3. Owner directives and standing decisions

- 2026-12-08 — R1: all interactive sends (incl. attachments, threads) queue the post-send tail — design.md §3.
- 2026-12-08 — R2: wizard indexing moves to the app-only `RagIndexing` job, enqueued by the attach endpoint — design.md §3.
- 2026-12-08 — R3: the `by-regarding` poll backs off to ~30 s when idle and pauses under a modal; NFR-07 of `messaging-communication-app-r1` is amended — design.md §3.
- 2026-12-08 — P2 failure surface = one bell to the uploader; P1 response fields kept (null when queued); P8 = call-count guard + metrics, the nightly alert is a follow-up; P3 includes overlapping the two Create Matter sends — spec.md § Owner Clarifications, `notes/decisions.md`.

## 4. Coordination

- **unified-access-control-r2 (uac-r2 session):** the DEV BFF deploy gate — deploys only from a master SHA the owner names there; never run `/bff-deploy` from here. Reviews P3 (concurrent document create/attach under one parent) and P6 (owner-lookup cache) before merge.
- **field-mapping-server-write-path-r1:** owns the record-create pipeline; its re-timed create on dev after candidate 66 is this project's baseline.
- **spaarke-intake-pipeline-r1** and **word-add-in-r1 task 158 (PR #3907):** both change `Services/Communication/**`. Run `conflict-check` before 020, 021, 010 and 004.
- **messaging-communication-app-r1:** owns NFR-07 (poll load); task 034 amends it in the same PR.
- **PR #3860** (docs: app-only indexing enqueue follows task 171): read before 030.

## 5. Environment and live actions

- Dev only. Measurement is read-only App Insights (`az monitor app-insights query` from PowerShell, with `--offset`).
- A DEV deploy is requested in the uac-r2 session, never run here. Shared-library consumers (the Create wizards' code pages and widgets) deploy through their deploy skills only with the owner's OK.
- A Finish run on dev that creates records (e.g. a with-attachments baseline) is done by the owner or with their OK.

## 6. Gotchas — do not re-learn

- 2026-12-07 — Document Intelligence: the SDK waits max(polling interval, Retry-After), so a shorter interval alone does nothing (verification §4.5). P5 is a spike first.
- 2026-12-07 — `RecordOwnerLookupCache` already caches owner/team reads per request; the assessment's "new tenant cache" was wrong (verification §4.7).
- 2026-12-07 — The chat tool handlers read metadata under the user's token on purpose; `MetadataService` is app-only and shared (verification §4.8).
- 2026-12-07 — A message with no thread is not shown by `by-regarding`; that is why the thread step stays inline (verification §4.1).
- 2026-12-08 — This machine is slow under load: run git, gh and dotnet in the background when they may take > 2 min.
- 2026-12-10 — A master merge auto-deploys the Console (`deploy-spaarke-ai.yml`) to dev at once, before any BFF deploy. A client change that relies on a new BFF behaviour reaches dev client-first; check the gap (here: 0 documents, `notes/deploy-log.md`).

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/decisions.md` · `notes/defer-issues.md` · `notes/reuse-scan.md` · `notes/assessment-verification.md`
- Evidence: `docs/assessments/bff-performance-2026-12.md`
- Applicable ADRs: ADR-004, ADR-007, ADR-009, ADR-010, ADR-012, ADR-021, ADR-028, ADR-038, ADR-052
- Related projects: field-mapping-server-write-path-r1, unified-access-control-r2, spaarke-intake-pipeline-r1, spaarkeai-word-add-in-r1, messaging-communication-app-r1
