# ADR-002: Dataverse Plugins Are Not an Execution Runtime (Concise)

> **Status**: Accepted (reviewed + clarified 2026-09-25; WP-1 amended 2026-10-03; WP-1/WP-3/WP-7 amended 2026-12-10 for the registry-checked bulk entry)
> **Domain**: Dataverse Extensibility
> **Last Updated**: 2026-12-10

---

## Decision

Spaarke ships **no Dataverse plugins** (C#, plugin-backed Custom API, or low-code/Power Fx). Dataverse is a data platform, not an execution engine.

All business logic, orchestration, integrations, AI processing, **and record invariants** live in the BFF (`Sprk.Bff.Api`) and its workers.

**2026-09-25 review** (vs current Microsoft/MVP guidance, §6.5 Path C + clarification): posture reaffirmed. The real defect was invariants enforced **only in client wizards**, skipped by every other write path (incl. Office add-ins) → **Server-Side Write-Path rule** below. Architecture + invariant registry: [`docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`](../../docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md).

---

## Server-Side Write-Path Rule (WP-1…WP-8)

A **write-path invariant** = a rule that must always be true about a record when it is saved (stamp, default, isolation, derived field).

- **WP-1** — Each invariant has **exactly one owner**, listed in the invariant registry: a **BFF server-side write-path component**, or a **platform-native declarative mechanism** meeting ALL of (a) Dataverse metadata, no Spaarke code runs (autonumber format, alternate key); (b) applied by the platform on **every** create/update, whoever writes; (c) a scripted per-environment `-Verify` named in the registry row. Plugins, low-code plugins, flows, webhooks, business rules and client code **never** own an invariant. *(Amended 2026-10-03, task 087.)* *Amended 2026-12-10 (T1, owner):* a BFF owner's pure core may live in `src/server/shared`, called by the BFF owner and by the WP-7 bulk entry only. It is still one owner.
- **WP-2** — Client code **MAY preview**, **MUST NOT be the only enforcement**.
- **WP-3** — Tables with a **registered invariant** are created/updated **via BFF endpoints** (code pages, Office add-ins, sanctioned import, integrations). `Xrm.WebApi` direct writes stay OK for tables with no registered invariant. *Amended 2026-12-10 (T1, owner):* the one non-BFF writer is the WP-7 registry-checked bulk entry, for sanctioned batches.
- **WP-4** — Security and "user sees it on load" invariants apply **inline, same request** (not via a queue); multi-row effects in one Dataverse transaction (`$batch` changeset / `ExecuteTransaction`).
- **WP-5** — Writes **outside the product** (OOB forms, customer flows, raw imports, 3rd-party integrations) → **async fix-up** (change signal → BFF worker) and/or **reconciliation**; idempotent, **fill-only**.
- **WP-6** — **Security invariants fail closed**: an unstamped/unisolated record is *not visible* to inherited/broad principals until fixed.
- **WP-7** — **Bulk import** via BFF batch path or raw load + server-side reconciliation pass; never per-row logic in Dataverse. *Amended 2026-12-10 (T1, D-ON-14, owner):* + the **registry-checked bulk entry** in `Spaarke.Dataverse`, for sanctioned batches only (an approved onboarding batch or rules-engine run): every row runs the owners' checks and fill-only derivations from the code invariant registry (the BFF's own code: pure over a snapshot, or the BFF owner asked unchanged via a batch route) before any row is sent; no bypass; secure rows refused (WP-4/WP-6 unchanged); check-only reconcile in verify, where a correction fails the batch. No plugin, flow, dataflow or ADF loader.
- **WP-8** — Customer-built forms/flows use Spaarke's **BFF endpoints**; customer plugins re-implementing Spaarke invariants are unsupported.

---

## Constraints

### ❌ MUST NOT

- **MUST NOT** add plugin assemblies/packages, plugin-backed Custom APIs, or low-code plugins / Dataverse Functions
- **MUST NOT** enforce a write-path invariant only in client code
- **MUST NOT** write a registered-invariant table via `Xrm.WebApi` from product code
- **MUST NOT** design a security invariant that fails open
- **MUST NOT** run business logic, HTTP/Graph/AI/SPE calls, retries or orchestration inside the Dataverse pipeline

### ✅ Permitted (not plugins)

- Service endpoint / webhook **step registrations (no code)** as async change signals for WP-5 (HMAC/SAS per ADR-028; idempotent receiver)
- Plugin-less Custom APIs (business-event contracts only)
- Alternate keys (uniqueness) — may own a uniqueness invariant under WP-1 (a)–(c)
- **Autonumber columns** (`AutoNumberFormat`) — may own an invariant under WP-1 (a)–(c); the seed is per environment and not carried by a solution import, so the `-Verify` (c) is mandatory
- Formula/rollup columns — computed on read: not a stored invariant, no registry owner
- Entity-scope business rules — defaults/UX only; **never** an invariant owner
- Native Dataverse security (BU/teams/ownership/sharing/column security)

---

## Reopen Criteria (only via §6.5, human sign-off)

1. A customer **contractually** requires synchronous enforcement for writes outside the product **and** WP-5/WP-6 cannot satisfy it; or
2. Microsoft ships **.NET 8+ plugins** or **GA** Power Fx functions with ISV-grade ALM.

If reopened: one plugin **package**, `net48`, unsigned, in `Spaarke.sln` + CI; ~20-line adapters over a netstandard2.0 rule library shared with the BFF; registration-as-code; frozen `1.0.x`; PreValidation/PreOperation only; `CreateMultiple`/`UpdateMultiple`; **no outbound I/O, no secrets**; p95 < 50 ms. (The retired `Spaarke.CustomApiProxy` is the counter-example.)

---

## Preferred Patterns

| Concern | Mechanism |
|---------|-----------|
| Record invariants | BFF server-side write path (WP-1…WP-4); a platform-native declarative mechanism only under WP-1 (a)–(c) |
| Non-product writes | Async fix-up + reconciliation, fail-closed (WP-5/6) |
| Business logic / orchestration | BFF endpoints + async workers |
| Long-running work | Job contracts + queues (ADR-004); where it RUNS is decided per workload under ADR-052 |
| Authorization | Endpoint-level filters (ADR-008) |

---

## Integration with Other ADRs

| ADR | Relationship |
|-----|--------------|
| [ADR-001](ADR-001-minimal-api.md) | APIs + BackgroundService workers as primary runtime |
| [ADR-004](ADR-004-job-contract.md) | Async job contracts (fix-up/reconciliation) |
| [ADR-008](ADR-008-endpoint-filters.md) | Endpoint-level authorization |
| [ADR-028](ADR-028-spaarke-auth-architecture.md) | HMAC webhooks / managed identity for change signals |
| [ADR-036](ADR-036-background-job-infrastructure.md) | Scheduled reconciliation jobs |

---

## Source Documentation

**Full ADR**: [docs/adr/ADR-002-no-heavy-plugins.md](../../docs/adr/ADR-002-no-heavy-plugins.md)
**Architecture**: [docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md](../../docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md)
