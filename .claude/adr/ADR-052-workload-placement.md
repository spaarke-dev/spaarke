# ADR-052: Workload Placement — BFF, Azure Functions, Container Apps Jobs (Concise)

> **Status**: Accepted (2026-09-13) — owner-approved direction 2026-09-12 (D1–D7) and identity wording 2026-09-13; lands with `unified-access-control-r2` (PR #950)
> **Domain**: Background, scheduled and event-driven work; hosting
> **Last Updated**: 2026-12-08 (durable workflows: two hosts, one contract, routing by shape — the BFF durable runner and Durable Task; owner decision 2026-12-06; `spaarke-ai-platform-consolidation-r1` task 060) · 2026-11-26 (ACCEPTED: detached caller run for a user-started JPS playbook run, D-030-run-model; owner security sign-off 2026-11-26 (1a) and 2026-11-30 (1b), confirmed 2026-12-01; uac-r2 reviewed the text 2026-12-01; lands with spaarkeai-mcp-bff-api-r2 task 030) · 2026-09-15 (conditional Dataverse impersonation, owner-accepted; §5 MUST NOT narrowed to the caller's token)
> **Supersedes**: ADR-001's Functions / Durable provisions · ADR-004's Durable prohibition · **Amends**: ADR-013, ADR-036

> **This ADR is the only place the placement rule is stated in full.** Other documents link here.
> `WorkloadPlacementDocDriftTests` fails the build if a contradicting phrasing reappears.

---

## Decision

| Question | Governed by |
|---|---|
| **Where does it run?** BFF · Azure Functions · Container Apps Jobs | **This ADR** |
| **How does it run inside the BFF?** | Queue/topic message → `IJobHandler` (**ADR-004**) · Schedule → `IScheduledJob` (**ADR-036**) · Startup, or a long-lived non-message connection → plain `IHostedService` |

A queue or topic consumer is never a "long-lived listener" — it is ADR-004 work.

**Principle: no default host, no prohibition.** Use Azure Functions where they streamline the system or improve
performance or flexibility; not where they only add moving parts. **Tie-breaker: fewer moving parts.** Record the
choice in the Placement Justification.

## Signals

| Favour Functions | Favour the BFF |
|---|---|
| **F1** Event intake that should not depend on BFF availability | **B1** Needs the caller's identity (OBO, user-written SPE files); runs inside the user's request, except a user-started JPS playbook run under the 2026-11-26 amendment |
| **F2** Independent scaling — bursty or heavy work | **B2** Uses a large share of BFF domain code |
| **F3** One dispatch per schedule without building coordination | **B3** Low volume; same scale signal, identity, release cadence |
| **F4** Isolation — failure, security, release cadence | **B4** Tied to a live request (streaming, chat, sub-500 ms) |
| **F5** Multi-step durable orchestration | |

Move out of the BFF when an F-signal is material **and** outweighs the costs. Reusing the managed identity needs no
new grants for managed-identity app-only access (it is not OBO, and not the CIAM Graph or Power BI app
registrations). The costs are: BFF code extracted to shared libraries; a deployable per stamp (app + host storage +
provisioning + CI/CD); Flex cost and limits.

---

## Constraints

### ✅ MUST

- **MUST** record the host decision in the Placement Justification (`bff-extensions.md` §A), citing signals and costs
- **MUST** give scheduled work that must not run concurrently **one dispatch per schedule across instances** — a Functions timer, or an `IScheduledJob` under `ScheduledJobHost`'s distributed lease (ADR-036 A1). Never a per-instance timer. Execution stays at-least-once under retry
- **MUST** make every background handler idempotent per unit of work
- **MUST** keep `IScheduledJob` implementations free of `ScheduledJobHost` / `IBackgroundJobStore` / `ScheduledJobRegistry` / dispatch-lease dependencies
- **MUST** place a Functions project under `src/server/functions/<Name>/` so the `src/server/**` ArchTests cover it (credential guards and I2/I3 as of 2026-09-13; the first Function's setup widens I4–I6)

### ❌ MUST NOT

- **MUST NOT** host user-facing BFF API endpoints in Azure Functions
- **MUST NOT** let the caller's **token** (OBO, user tokens) leave the BFF request that holds it. Acting for a user outside that request is only the conditional impersonation in the Identity row below (ADR-028 A5). **One exception, the detached caller run (2026-11-26 amendment, full ADR):**
  - **Which work:** a playbook run the user started may finish in the **same BFF process** after its request answers, carrying that user's token. Only the amendment's rows: 1a a JPS engine run (`spaarke_run_playbook`); 1b a Binding's composite capability on one record the caller may read and write (`spaarke_get_matter_summary`, 2026-11-30); its stored output is shared, built from the generating user's view, and readable by anyone with Read on the record (owner D-032-internal, -internal-gaps, -finance-shared). Access is checked once at start, so a revoke can take up to the 50-minute cap to apply. Any other work needs a new row and the owner's approval.
  - **One helper:** only through the shared detached-run helper. A detached `HttpContext` is built nowhere else (ArchTest; ratchet baseline `ComposeProfileDispatcher`, `DecisionRouteCores`, `AssignTaskNotifier`).
  - **Memory only:** never stored, logged, queued or handed to another host.
  - **No leak back:** `ExecutionContext` flow is suppressed, so the original request's accessor is untouched.
  - **Bounded:** a **50-minute cap**, which bounds the run (the token may have only minutes left at start). Downstream tokens are taken at start. A token that can't be renewed, or any auth failure mid-run, fails the run closed (`auth_expired`), never app-only. At most **3 detached runs in progress per user** (per instance).
  - **Guards:** ArchTests check that a detached `HttpContext` is built only in the helper and that the `Authorization` header is read only in the OBO files and the helper, each with a ratchet baseline.
  - **Known limits:** access is checked once at start, so reads on the BFF's app-only SPE broker paths don't see access removed mid-run for up to the cap. Runs are keyed on oid alone because MCP accepts only Spaarke-tenant tokens; they must be keyed on (tid, oid) if that changes.
  - **Authorized first:** authorization happens inside the request.
  - **Visible:** the run state is recorded, and a lost run reads as interrupted.
  - **Not permitted:** MSAL long-running OBO (90-day refresh tokens), or timer, webhook or system work
- **MUST NOT** add new Azure WebJobs
- **MUST NOT** add a new hand-rolled timer `BackgroundService` (existing ones migrate when next touched — any PR changing their behaviour or timer loop)

### When a Function is chosen

| Area | Rule |
|---|---|
| Hosting | .NET isolated worker, **Flex Consumption** (Premium only for a named Flex limit, with owner approval) |
| Tenancy | **Both models**: one app per customer stamp, in that customer's own subscription (*amended 2026-09-28 per D-12*). A shared multi-tenant app is **NOT** permitted — invariants I2–I5 key on `tenantId`, which is Spaarke's for every Model 1 customer, so they cannot separate customers and pass anyway; they are belt-and-braces, not the boundary · **Fleet-scoped**: platform subscription, platform identity |
| Identity | **Reuse the stamp's user-assigned managed identity**, app-only (`DefaultAzureCredential` pinned to its client ID) — ADR-028 A4's **app-only** row: the BFF's managed-identity access, no new grants, no user sign-in. **MUST NOT** use A4's **confidential-client** row (no MSAL confidential client, no client-assertion or certificate credential, no OBO, no user tokens) and **MUST NOT** call BFF endpoints. **MAY impersonate a Dataverse user only under ADR-028 A5's conditions** (owner-accepted 2026-09-15): for work that user started through an authenticated BFF request — never timer, webhook or system-triggered work; the caller id from a typed requester field the BFF writes from the validated token (#989), on an Entra-only channel only the stamp identity can write (#988) — never from a client payload, webhook body or Dataverse data; the impersonated user is the one the output is delivered or attributed to; only through the shared fail-closed `Spaarke.Dataverse` helper (#990). **Not usable until #988–#990 land.** No secrets — including identity-based host storage. Dedicated identity only for isolation or for access bound to another app registration (e.g. CIAM Graph, Power BI), with owner approval |
| Inbound HTTP | Webhook-shaped only, with sender validation (Graph `clientState`, Event Grid validation, or an Entra app role) |
| Deploy / config | Bicep in the stamp's provisioning; same repo and CI/CD; Key Vault references |
| Observability | Shared App Insights; the supported isolated-worker telemetry integration; W3C trace context |
| Events | Service Bus buffer; atomic per-unit idempotency; `MaxDeliveryCount` → monitored DLQ; lock renewal; sessions for ordering; ≥1 always-ready instance for latency-sensitive intake |
| Code | Shared logic in `src/server/shared/*`; **MUST NOT** reference `Sprk.Bff.Api` or copy BFF code |

### Orchestration, other hosts, governance

- **Durable workflows: two hosts, one contract** (*amended 2026-12-08; owner decision 2026-12-06, `spaarke-ai-platform-consolidation-r1`*). A multi-step durable workflow runs under the host-neutral durable-workflow contract (steps, declared arguments, waits, cancel, results) on exactly **one of two hosts**, chosen by its shape. Each workflow declares its host; moving it is configuration plus a parity test, not a rewrite.
  - **The BFF durable runner** (intake's runner, extracted behind the contract): steps run **one after another**, **no fan-out**, **no durable timers**, and the workflow stays **under the volume cap** ({cap: set by consolidation-r1 task 067}). **Waits of any length** are allowed: a waiting run is a stored row. Its steps run as ADR-004 job handlers (job type 7 with `sprk_harnesskey`, ADR-036); no document content in run payloads. Its features are **frozen at the contract** (arguments, cancel, the run record): a workflow that needs fan-out, durable timers, a new kind of wait, or volume above the cap moves to Durable Task, and the runner does not grow.
  - **Durable Task** (Durable Functions or the Durable Task SDK in a dedicated worker) on **Durable Task Scheduler**, for everything else (fan-out/fan-in, durable timers, high volume) — **in its own host, never inside `Sprk.Bff.Api`**. Steps that need BFF code run as BFF job handlers ("Durable orchestrates, the BFF executes"). A task hub per customer stamp in both models (*amended 2026-09-28 per D-12*). No document content in orchestration payloads (ADR-004).
  - **One run record and one status API.** Both hosts write `sprk_playbookrun` through `PlaybookRunRecordStore` with the same failure categories and the same cancel; a caller cannot tell which host ran a workflow.
  - **No third host.** No other durable or multi-step workflow runtime inside `Sprk.Bff.Api` (shrink-only ArchTest). Any other hand-rolled Service Bus + state machine needs a written reason. Single-step or batch ADR-004 work (including chunked job handlers) is not a durable workflow: the signals above place it.
- **Container Apps Jobs** for heavy or long-running work needing a custom runtime; same guardrails.
- **Owner approval (🔔)** for the first Function per tenancy model, any dedicated identity, any Premium plan, any Durable Task Scheduler resource.
- **The first Function's one-time setup is its own task**: provisioning handlers, CI, deploy procedure, pinned Core Tools, widening the I4–I6 tenant ArchTests to `src/server/functions/**`, and aligning `infra/insights/modules/function-app.bicep` (#985).
- **Moving a BFF workload to a Function**: run both paths behind an ADR-032 kill switch, drain the dead-letter queue, then retire the BFF path.

---

## Compliance

| Check | Where |
|---|---|
| No Functions / Durable Task packages or Function-attributed types, methods or parameters in the BFF assembly | `ADR001_MinimalApiTests` |
| No contradicting placement phrasing outside marked historical regions | `WorkloadPlacementDocDriftTests` |
| No new hand-rolled timer `BackgroundService` (ratchet) · `IScheduledJob` host-neutrality · Functions projects under `src/server/functions/<Name>/`, not referencing `Sprk.Bff.Api`, no confidential-client / assertion / OBO types, impersonation only through the shared helper | `WorkloadPlacementGuardTests` |
| No third durable runtime in the BFF: only intake's runner continues a run across job deliveries (allowed list + shrinking baseline; task 063 moves it to the extracted runner) | `NoThirdDurableHostGuardTests` |
| Host choice recorded with signals + costs | Placement Justification; `code-review` / `adr-check` |

## Integration with Other ADRs

| ADR | Relationship |
|---|---|
| [ADR-001](ADR-001-minimal-api.md) | BFF runtime (Minimal API, one pipeline); its Functions provisions are superseded here |
| [ADR-004](ADR-004-job-contract.md) | Mechanism for queue-driven work in the BFF; its Durable prohibition is superseded here. Its A2 sets the guarantees a queue consumer in a Function or Container Apps Job meets without `IJobHandler` |
| [ADR-036](ADR-036-background-job-infrastructure.md) | Mechanism for scheduled work in the BFF; the distributed lease |
| [ADR-028](ADR-028-spaarke-auth-architecture.md) | A4: the app-only row a Function uses; the confidential-client row it must not. A5: the conditional impersonation (scope extended 2026-09-15 to BFF-initiated jobs) |
| [ADR-032](ADR-032-bff-nullobject-kill-switch.md) | Kill switch when moving a workload out of the BFF |
| [ADR-038](../../docs/adr/ADR-038-testing-strategy.md) | Test KEEP paths for Functions projects |
| [ADR-013](ADR-013-ai-architecture.md) | AI placement of non-request work defers to this ADR |

## When to Reference This ADR

**Load when**: adding background, scheduled, queue- or event-driven work; proposing an Azure Function, Container
Apps job or Durable Task orchestration; writing a Placement Justification; reviewing where work runs.

**Full ADR**: [docs/adr/ADR-052-workload-placement.md](../../docs/adr/ADR-052-workload-placement.md) · **Evidence**:
`projects/unified-access-control-r2/notes/decisions/workload-placement-policy-evaluation.md`
