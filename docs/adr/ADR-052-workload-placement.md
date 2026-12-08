# ADR-052: Workload placement — the BFF, Azure Functions, or Container Apps Jobs

| Field | Value |
|-------|-------|
| Status | **Accepted** (2026-09-13) — owner-approved direction 2026-09-12 (decisions D1–D7) and identity wording 2026-09-13; lands with `unified-access-control-r2` (PR #950) |
| Date | 2026-09-12 |
| Updated | 2026-09-13 (identity wording: ADR-028 A4 app-only row; app-registration-bound access named; ArchTest coverage of Functions projects stated exactly) · 2026-09-15 (Dataverse impersonation permitted under conditions — owner-accepted; §5 MUST NOT narrowed to the caller's token) · 2026-11-26 (detached caller run, accepted) · 2026-12-08 (§7: durable workflows, two hosts, one contract, routing by shape — owner decision 2026-12-06; `spaarke-ai-platform-consolidation-r1` task 060) |
| Authors | Spaarke Engineering — `unified-access-control-r2` task 102 |
| Supersedes | ADR-001's Azure Functions and Durable Functions provisions (ADR-001 Amendment A1); ADR-004's Durable Functions prohibition (ADR-004 Amendment A1) |
| Amends | ADR-013 (placement pointers), ADR-036 (placement statement + runtime rules) |
| Evidence | [`projects/unified-access-control-r2/notes/decisions/workload-placement-policy-evaluation.md`](../../projects/unified-access-control-r2/notes/decisions/workload-placement-policy-evaluation.md) |

> **Single source of truth.** This ADR is the ONLY place the placement rule is stated in full. Every other
> document states it by a one-line summary and a link here. `tests/Spaarke.ArchTests/WorkloadPlacementDocDriftTests.cs`
> fails the build when a contradicting phrasing reappears outside a marked historical region.

---

## ✅ AMENDMENT 2026-12-08 — durable workflows: two hosts, one contract, routing by shape (§7)

> **Path**: CLAUDE.md §6.5 **path B**. **Source**: owner decision 2026-12-06 ("two hosts, one contract"), recorded in
> `projects/spaarke-ai-platform-consolidation-r1/notes/decisions.md#durable-host` and design §5.6; routing by shape
> settled in that project's spec interview the same day (FR-26). Takes effect when the PR that carries it merges on the
> owner's go, before or with the first runner PR (consolidation-r1 task 063).
> **Scope**: §7 only. The placement decision, the signals, §5 and §6 are **unchanged**. Durable Task still runs in its
> own host, never inside `Sprk.Bff.Api`.

**Why.** §7 permitted Durable Task for multi-step orchestration and allowed a hand-rolled Service Bus + state machine
only with a written reason. Intake's BFF runner is such a state machine: it runs NDA intake on dev today, with about
450 tests, as ADR-004 job handlers. The owner decided that the BFF keeps the multi-step work it runs most efficiently,
and that Durable Task takes the high-volume and complex work. This amendment is the written reason, and the rule that
keeps two hosts from becoming two engines.

**The rule.**
- **One contract.** A multi-step durable workflow runs under the host-neutral durable-workflow contract (steps,
  declared arguments, waits, cancel, results). Each workflow declares its host; moving it is configuration plus a
  parity test, not a rewrite.
- **Routing by shape.** A workflow runs on the **BFF durable runner** if its steps run one after another, with no
  fan-out and no durable timers, and it stays under the volume cap ({cap: set by consolidation-r1 task 067}, from a dev
  measurement). **Waits of any length are allowed**: a waiting run costs a stored row, so intake's attorney-approval
  wait stays on the runner. **Anything else** (fan-out/fan-in, durable timers, volume above the cap) runs on
  **Durable Task** in its own host. Steps that need BFF code still execute in the BFF as job handlers: Durable
  orchestrates, the BFF executes.
- **The BFF runner is frozen at the contract.** Arguments, cancel and the run record, nothing beyond. Its steps are
  ADR-004 job handlers (job type 7 with `sprk_harnesskey`, ADR-036 path C); no document content in run payloads. A
  workflow that needs fan-out, timers or a new kind of wait moves to Durable Task; the runner does not grow.
- **One run record and one status API.** Both hosts write `sprk_playbookrun` through `PlaybookRunRecordStore`, with the
  same failure categories and the same cancel. A caller cannot tell which host ran a workflow.
- **No third host.** No other durable or multi-step workflow runtime inside `Sprk.Bff.Api`; a shrink-only ArchTest
  stops new ones. Single-step or batch ADR-004 work (including chunked job handlers) is not a durable workflow, and the
  §3 signals place it as before.

**Unchanged.** Durable Task needs owner approval for any Durable Task Scheduler resource (§10) and a task hub per
customer stamp (2026-09-28 amendment). No user token leaves its request (§5); the 2026-11-26 detached caller run is a
separate exception and is not a durable workflow host.

---

## ✅ AMENDMENT 2026-11-26 (ACCEPTED) — a playbook run a user started may finish after its request (§3 B1, §5 MUST NOT)

> **Path**: CLAUDE.md §6.5 **path B**. **Source**: owner decision D-030-run-model
> (`projects/spaarkeai-mcp-bff-api-r2/notes/decisions.md`), 2026-11-26.
> **Status**: **accepted.** The owner approved the approach (Option A) and gave security sign-off on 2026-11-26 (row 1a)
> and 2026-11-30 (row 1b, D-032-adr052). The owner confirmed both rows on 2026-12-01, with the 50-minute revoke limit
> and row 1b's shared-output limit. `unified-access-control-r2` reviewed the task 030 caller-path code, and on
> 2026-12-01 this text. It lands with `spaarkeai-mcp-bff-api-r2` task 030 and takes effect when that merges.
> **Scope**: one narrow exception to §5's token rule and to B1. The placement decision is **unchanged**, and so is
> §6's impersonation.

**Why.** Microsoft 365 Copilot (Chat and Cowork) expects an MCP tool call to answer in under 30 seconds
(Microsoft's connector requirements). Spaarke's MCP host keeps no state between requests, so each tool call's request
ends when the tool answers. A JPS playbook run takes minutes and acts as the user who started it: it reads
documents and Dataverse through on-behalf-of (OBO) tokens exchanged from that user's request.

The owner ruled that runs must finish inside Copilot, not be handed to the Spaarke Console. The rule before this
amendment left three routes, and each fails:
- **§6 impersonation:** it covers Dataverse only, not SharePoint Embedded document reads. It is not usable until
  #988–#990 land, and it would need an engine change, which ADR-039 freezes.
- **App-only:** ADR-028 A10 forbids it for a user's action. It would read data wider than the user may see.
- **Cutting the run at the request's end:** this sends the user out of Copilot.

**The exception: a detached caller run.** A JPS playbook run that a user started through an authenticated BFF request
**MAY** continue in the same BFF process after that request has answered. It carries that user's own access token,
so every read is still limited to what the user may see. Every one of these conditions must hold:

1. **Which work.** Only a playbook run the user started. Any other kind of work needs a new row in this amendment,
   with the owner's approval. The rows:

   | Row | Work | Today | Added |
   |---|---|---|---|
   | 1a | A JPS engine run the user started | MCP `spaarke_run_playbook` | 2026-11-26 (D-030-run-model) |
   | 1b | A Binding's composite capability the user started: a coded workflow, the ADR-039 2026-11-25 shape, acting on one record the caller may read and write | MCP `spaarke_get_matter_summary`, which generates a missing or expired matter summary | 2026-11-30 (owner, D-032-adr052; security sign-off "Yes option A") |

   Both rows go through the same helper under the same seven conditions, caps and ArchTests. Row 1b is recorded on
   the run record as a coded run that regards its record.
   **Row 1b known limit (owner decisions D-032-internal, D-032-internal-gaps, D-032-finance-shared; owner rule 2026-12-01):** row 1b's output
   is stored on the record, so it is shared, not caller-scoped. The matter summary is built from what the generating
   user can see, including the matter's spend and documents narrower than the matter. Owner rule: anyone with Read on
   the matter may read it, including content from any field or document related to it (so also a user without
   `finance.read`). The external plane does not expose the column; nothing else limits who reads it. A future row whose output is stored on a record states its own rule for whose view the output may
   carry.
   **Both rows:** access is checked once, at start. A revoke during a run can take up to the 50-minute cap to apply
   (the run's app-only SPE broker reads don't see it). The owner confirmed this on 2026-12-01.
2. **One helper.** The run goes through the BFF's one shared detached-run helper, added by task 030.
   - No other production code may build a detached `HttpContext` or copy the caller's `Authorization` header out
     of a request.
   - Existing code that does is the ratchet baseline:
     - Compose's `ComposeProfileDispatcher` (#3224). It moves to the helper when next touched.
     - `DecisionRouteCores` and `AssignTaskNotifier`. These scratch contexts carry no header.
3. **Memory only.** The token lives only in that process's memory, on the detached context.
   - It is never written to a store, a cache key, a queue, a log, telemetry, the run record or an exception message.
   - The OBO tokens that MSAL derives stay in the caches they use today. That includes MSAL's own OBO cache, which
     already holds refresh tokens today; this amendment adds no new store or lifetime to it.
   - It is never handed to another host: no queue, job, Function or other process.
4. **No leak into the original request.** The helper suppresses `ExecutionContext` flow before it detaches. Detaching
   must not change the original request's `IHttpContextAccessor` (the defect in #3224).
5. **Bounded.** The run is capped at **50 minutes**, and it ends when the app shuts down. The cap, not the token's
   expiry, is what bounds the run.
   - Token expiry is no guide: the caller's token may have only minutes left when the run starts.
   - Delegated downstream tokens (Graph, Dataverse) are obtained at the start, while the request is still
     authenticated.
   - If a downstream token cannot be renewed during the run, the run ends as failed (`auth_expired`), possibly before
     the cap. So does an expired assertion, or a consent or Conditional Access challenge. The run is never retried
     app-only.
   - Each user may have at most a small fixed number of detached runs in progress at once. A start beyond it is
     refused with a clear reason. This limits how much exposure one user or one stolen token can build up.
6. **Authorized first.** The run's authorization completes inside the original request, before the run starts
   (ADR-028). The run acts only on the inputs that were authorized.
7. **Visible.** The run's state is recorded on the run record, which the user can read. A run ended by the cap or by a
   graceful shutdown is recorded as cancelled at once. A run lost to a crash, which leaves no final write, reads as
   interrupted once the cap plus a margin has passed (about 60 minutes after it started); until then it reads as running.

**Known limits (accepted):**
- **Access is checked once, at start.** Access changes made during the run don't stop it: a removed share, a new No
  Access entry or a newly set Restricted value. Reads that go through the BFF's app-only paths (the SharePoint
  Embedded broker's document reads) still return data for up to the 50-minute cap. Dataverse reads made with the
  user's token see such a change at once. Closing this gap would need an access recheck at each node in the engine,
  and ADR-039 freezes the engine, so the cap is the bound.
- **Which user.** Runs are keyed to the user's Entra object id alone. This holds because the MCP host accepts only
  Spaarke-tenant tokens: `McpToolAuthorization.A10DenyReason` refuses any other `tid`, any issuer other than the exact
  v2 issuer, and the home-directory (A9) and CIAM schemes. If the host ever accepts another tenant's tokens, runs must
  be keyed on tenant plus object id (ADR-028 A9).

**Not permitted under this exception:**
- MSAL's long-running OBO sessions. They hold a refresh token that stays valid for up to 90 days, a larger exposure
  than an access token that expires within the run's cap.
- Any detached run started by a timer, a webhook or the system. Those stay app-only, or use §6 impersonation.

**Enforced by:** ArchTests added with task 030, each with must-fire and must-not-fire controls:
- In production code, a detached `HttpContext` may be built only in the shared helper and the baseline files above.
- The caller's `Authorization` header may be read only in the token-acquisition (OBO) files and the shared helper. The
  existing readers are a ratchet baseline.
- At most **3 detached runs in progress per user** (`PlaybookRunLimits.MaxConcurrentRunsPerCaller`, per BFF instance; starts still being accepted count towards it). Enforced in the helper and tested there.

---

## 🟡 AMENDMENT 2026-09-28 — no shared Model 1 compute (§6 Tenancy, §6 Identity, §7)

> **Path**: CLAUDE.md §6.5 **path B**. **Source**: owner decision D-12 §1/§3/§3a
> (`projects/unified-access-control-r2/notes/D-12-deployment-model-redefinition.md`), 2026-09-28.
> **Scope**: the tenancy and identity rules only. The placement decision — *no default host, no prohibition;
> weigh the signals; fewer moving parts as tie-breaker* — is **unchanged**.

**What changed.** §6 previously allowed *"a shared multi-tenant Function app"* for Model 1, one shared BFF
UAMI for Model 1, and *"a shared hub for Model 1 with `tenantId` in every orchestration input"* in §7. D-12
retires the shared Model 1 tier: every customer now gets a dedicated environment and, per the ADR-027
amendment of the same date, **its own Azure subscription**. So:

- **A Function app per customer stamp, in both models.** A shared multi-tenant Function app is not permitted.
- **The stamp UAMI, in both models.** There is no shared Model 1 BFF UAMI.
- **A Durable Task hub per customer stamp, in both models.**

**Why the old rule was not merely outdated — it was unsound.** It justified shared Model 1 compute by
pointing at invariants I2–I5, which key on **`tenantId`**. Under Model 1 every customer presents the *same*
`tenantId` (Spaarke's), so those invariants cannot separate customers **and their ArchTests pass anyway**.
The rule cited as the safeguard was the thing that could not work. I2–I5 remain in force and remain
ArchTest-enforced, but as **belt-and-braces** — the customer boundary is the per-customer resource in the
per-customer subscription.

⚠️ **§10's approval gate is retained deliberately.** *"The first Function under each tenancy model"* still
requires owner approval, even though the two models are now infrastructurally near-identical (D-12 §4). The
gate is cheap and the models still differ in tenant ownership, consent and Lighthouse.

✅ **Checked, no CI impact**: `WorkloadPlacementDocDriftTests` matches phrasings about *Functions-versus-BFF*
placement (e.g. a flat ban on Functions), not tenancy wording. This amendment adds none of them.

## Related AI Context

- [ADR-052 Concise](../../.claude/adr/ADR-052-workload-placement.md) — decision, signals, MUST / MUST NOT, guardrails
- [BFF extensions checklist](../../.claude/constraints/bff-extensions.md) — the Placement Justification this ADR feeds
- [Background jobs constraints](../../.claude/constraints/jobs.md) — the in-BFF mechanisms (ADR-004, ADR-036)

---

## Context

Background work — work triggered by a queue, a schedule or an external event rather than a user request — had
four contradictory placement rules by 2026-09, never reconciled:

<!-- adr052-drift:allow reason="quotes the superseded rules as history" -->
| Era | Rule |
|---|---|
| 2025-09 → 2026-04 | "No Azure Functions" |
| 2026-05-19 | Functions permitted for narrowly-scoped out-of-band integration; "default to BackgroundService when close" |
| 2026-05-20 | "Event-driven (timer, queue, webhook) → Functions"; "`IJobHandler<T>`, not a free-form `IHostedService`" |
| 2026-06-21 | Scheduled work = in-process `IScheduledJob`; ADR-001 restated as "no Azure Functions" |
<!-- /adr052-drift:allow -->

The code followed none consistently: zero Azure Functions projects, fourteen hand-rolled timer `BackgroundService`s
(five added after ADR-036 forbade new ones), three `IScheduledJob`s. An agent following the newest ADR was flagged
for violating an older constraint, and every new project was seeded with a flat ban.

Two facts made the question urgent:

1. **Each rule decided the host from the trigger.** Trigger and host are independent: a queue can be consumed
   in-process or by a Function; a schedule can fire in-process or as a Function timer.
2. **The in-process scheduler dispatches every job once per instance.** `ScheduledJobHost` has no lease; its
   duplicate probe is process-local; staging slots run it too; the full-stack template autoscales from two
   instances. Microsoft's guidance names exactly this: a scheduler on every instance "starts multiple copies".

Microsoft's current guidance (Azure Architecture Center *Background jobs*, 2026-03-30; *Web-Queue-Worker*;
*Choose a compute service*) places background work **per workload**, weighing independent scaling, security
boundary, release cadence and failure isolation against the added hosting cost.

The original caution against Functions was written at project start to avoid fragmenting the BFF — duplicated
auth, correlation and error handling, cold starts on user requests. That concern still holds for **user-facing
API endpoints**. It was never a sound rule for background or event work.

---

## Decision

### 1. Two questions, answered separately

| Question | Governed by | Depends on |
|---|---|---|
| **Where does this workload run?** (host) | **This ADR** | Coupling, lifecycle, scale signal, isolation — §3 |
| **How does it run inside the BFF?** (mechanism) | ADR-004 (queue) · ADR-036 (schedule) | The trigger |

Inside the BFF the mechanism follows the trigger:

| Trigger | Mechanism | ADR |
|---|---|---|
| Queue or topic message | Service Bus → `ServiceBusJobProcessor` → `IJobHandler` | ADR-004 |
| Schedule (cron, interval, daily-at-time) | `IScheduledJob` on `ScheduledJobHost` | ADR-036 |
| Once at startup · a long-lived connection that is not a message consumer (e.g. a Redis pub/sub subscriber) | Plain `IHostedService` | — |

A queue or topic consumer is **never** a "long-lived listener": it is ADR-004 work. The only exceptions are the
named non-conforming consumers listed in ADR-004 Amendment A1.

**No new hand-rolled timer `BackgroundService`** (a `BackgroundService` driving its own `PeriodicTimer`,
`Task.Delay` loop or wait-until loop). Existing ones migrate **when next touched** — meaning any PR that changes
the service's behaviour or its timer loop; log-only or comment-only edits do not count. An ArchTest ratchet holds
the existing set and lets it only shrink (tracked in #976).

### 2. Principle

**No default host and no prohibition.** Azure Functions are the right solution when they streamline the system or
improve performance or flexibility, and the wrong one when they only add moving parts (owner, 2026-09-12). When
neither host is clearly stronger, **choose the option with fewer moving parts.** The choice and its reasoning are
recorded in the Placement Justification (`.claude/constraints/bff-extensions.md` §A; root CLAUDE.md §10).

### 3. Placement signals

**Favour Azure Functions** (or Container Apps Jobs — §8):

| # | Signal | Why |
|---|---|---|
| F1 | Event intake that should not depend on the BFF's availability — external webhooks, Event Grid, blob events, change feeds | Events keep flowing and retrying through BFF deploys, restarts and outages |
| F2 | Independent scaling — bursty or heavy work | Scales on queue depth rather than API load, and cannot starve the API |
| F3 | One dispatch per schedule without building coordination | A Functions timer trigger is a singleton across instances by design (storage lease) |
| F4 | Isolation — failure, security boundary, or release cadence | A bad parse or runaway job cannot take the API down |
| F5 | Multi-step durable orchestration — waits, human gates, fan-out/fan-in | Durable Task (§7): checkpoint and replay instead of a hand-rolled state machine |

**Favour the BFF:**

| # | Signal | Why |
|---|---|---|
| B1 | Needs the calling user's identity — OBO tokens, files the user wrote to SharePoint Embedded | Must run inside the user's request (`bff-extensions.md` Pattern 4). The one exception is a user-started playbook run (a JPS engine run or a Binding's composite capability), which may finish in the same BFF process under the 2026-11-26 amendment's conditions |
| B2 | Uses a large share of BFF domain code | A Function cannot reference `Sprk.Bff.Api`; the code must first move to shared libraries |
| B3 | Low volume, with the BFF's scale signal, identity and release cadence | Colocation is cheaper; Microsoft's partitioning guidance allows it |
| B4 | Tied to a live request — streaming, chat, sub-500 ms responses | Latency coupling |

A workload moves out of the BFF when at least one F-signal is material **and** outweighs the costs in §4.

### 4. The Spaarke cost of a Function — weigh it explicitly

1. **Identity and access.** Reusing the stamp's user-assigned managed identity (§6) gives a Function exactly the
   app-only access the BFF's managed-identity work has — its Dataverse application user; its Key Vault, AI Search,
   Service Bus and Cosmos role assignments; and the SharePoint Embedded access the BFF's app-only Graph path uses
   (`GraphClientFactory` authenticates app-only as that identity when `Graph:ManagedIdentity:Enabled=true` —
   ADR-028 A4, app-only row). Nothing new to grant, and no user sign-in: users only ever authenticate to the BFF.
   SharePoint Embedded grants container-type permissions per appId, so that access exists exactly where the
   container-type registration grants the managed identity's appId. As of 2026-09-13 the SPE topology guide
   describes granting the BFF app registration; reconciling the guide with the code is tracked in #986.
   **Not inherited** is anything bound to an *app registration* rather than the managed identity: the
   user-delegated (OBO) path, which a Function must never use (§5), and the BFF's separate confidential clients
   for CIAM Graph provisioning (`CiamGraphClientFactory`) and Power BI (`ReportingEmbedService`). A Function that
   needs one of those needs a dedicated identity or grant (§6, owner approval).
2. **Code sharing.** BFF-coupled work needs its domain logic extracted into `src/server/shared/*` first.
3. **A deployable per stamp.** A Function app, its host storage account (`AzureWebJobsStorage`, which also holds
   the timer lease), provisioning steps (Bicep, app settings, acceptance), a CI/CD path, a deploy procedure and a
   test harness. The first Function carries this as a one-time cost (§10).
4. **Money and platform limits.** Flex Consumption with one always-ready instance: roughly $15–25 a month per
   stamp (knowledge-base estimate, 2026-05). Flex is Linux-only, has no deployment slots, runs timers in UTC only,
   and is not in every region.

### 5. Rules

**MUST**
- **MUST** record the host decision in the Placement Justification, citing the §3 signals and §4 costs.
- **MUST** give scheduled work that must not run concurrently on several instances **one dispatch per schedule
  across instances** — a Functions timer trigger, or an `IScheduledJob` under `ScheduledJobHost`'s distributed
  lease (ADR-036 A1). Never a per-instance timer. (Execution remains at-least-once under retry.)
- **MUST** make every background handler idempotent per unit of work, whatever its host.
- **MUST** keep `IScheduledJob` implementations host-neutral: no dependency on `ScheduledJobHost`,
  `IBackgroundJobStore` or `ScheduledJobRegistry`. (While jobs live in `Sprk.Bff.Api`, moving one to a Function
  still requires extracting its dependencies — host-neutrality removes the host coupling, not that work.)
- **MUST** place a Functions project under `src/server/functions/<Name>/`, so the ArchTests that scan all of
  `src/server/**` cover it — the credential guards and the I2/I3 tenant-isolation tests. As of 2026-09-13 the I4,
  I5 and I6 tests scan BFF and shared paths only; widening them to `src/server/functions/**` is part of the first
  Function's one-time setup (§10).

**MUST NOT**
- **MUST NOT** host user-facing BFF API endpoints in Azure Functions.
- **MUST NOT** let the calling user's **token** (OBO, user tokens) leave the BFF request that holds it. Acting for
  that user outside the request is permitted only as §6's conditional impersonation (ADR-028 A5), which uses the
  host's own app-only identity and never the user's token. (Until 2026-09-15 this line read "run work that needs the
  calling user's identity outside the BFF request" — which, taken literally, forbade even a BFF job handler from
  impersonating the user who started the work.) **Exception (2026-11-26 amendment, row 1b added 2026-11-30):** a
  playbook run that the user started (a JPS engine run, or a Binding's composite capability) may carry that user's
  token, in the same process and through the shared detached-run helper only, under all seven of the amendment's
  conditions.
- **MUST NOT** add new Azure WebJobs.
- **MUST NOT** add a new hand-rolled timer `BackgroundService` (§1).

### 6. Guardrails when a Function is chosen

| Area | Rule |
|---|---|
| Hosting | .NET isolated worker on **Flex Consumption**. Premium only for a named Flex limitation (owner approval, §10). |
| Tenancy — **both models** | **A Function app per customer stamp, in that customer's own subscription** (ADR-027 as amended 2026-09-28). *Amended 2026-09-28 per D-12 — see the amendment block at the top of this ADR.* A shared multi-tenant Function app serving many customers is **NOT** acceptable. The tenant-isolation invariants I2–I5 still apply and are still ArchTest-enforced, but they are **belt-and-braces, not the customer boundary**: they key on `tenantId`, which under Model 1 is Spaarke's for *every* customer, so they cannot separate customers and would pass while failing. The boundary is the per-customer resource, in the per-customer subscription. |
| Tenancy — fleet-scoped | Platform-level work that is not per customer (e.g. the provisioning control plane) runs in the platform subscription under the platform's identity, never a customer stamp's. |
| Identity | **Reuse the stamp's user-assigned managed identity by default** — attach the UAMI the BFF runs as — **the stamp UAMI, in both models** (*amended 2026-09-28 per D-12; there is no shared Model 1 BFF UAMI*) and authenticate **app-only** as it (`DefaultAzureCredential` pinned to the UAMI's client ID, e.g. `AZURE_CLIENT_ID`). This is ADR-028 A4's **app-only** row, so it needs no new grants (§4). The Function **MUST NOT** use A4's **confidential-client** row: no MSAL confidential client, no client-assertion or certificate credential to act as the BFF app registration, no OBO, no accepting or exchanging user tokens. **Impersonating a Dataverse user (ADR-028 A5) is permitted only under these conditions** (owner-accepted 2026-09-15; `projects/unified-access-control-r2/notes/decisions/function-impersonation-proposal.md`): (1) only for a unit of work that user started through an authenticated BFF request — never for timer, webhook or system-triggered work, which runs app-only with explicit filtering; contacts and CIAM users are never impersonated; (2) the caller id comes from a typed requester field (`oid` + `tid`) the BFF writes from the validated token into the job message (#989), on a channel only the stamp identity can write — Entra-only Service Bus (`disableLocalAuth`), *Data Sender* held only by the stamp identity (#988) — never from a client payload, a webhook body or Dataverse data; (3) the impersonated user is the user the output is delivered or attributed to, and writes are impersonated only where attributing the record to that user is intended; (4) only through the shared fail-closed helper in `Spaarke.Dataverse` (#990), with the NFR-04 canary extended to it; (5) only the stamp's application user holds `prvActOnBehalfOfAnotherUser`, assigned directly. **Not usable until #988, #989 and #990 land.** Model 1 additionally binds the message's tenant to the Dataverse environment URL. Impersonation cannot widen what the identity can already do app-only — the effective rights are the overlap — so the controls are about *which* user, not *how much*. (The UAMI is technically able to mint the assertion and to send the headers, so the Functions-project ArchTest bans the confidential-client, credential and OBO types and the raw impersonation headers under `src/server/functions/**`; impersonation passes only through the helper.) It **MUST NOT** call BFF endpoints. A dedicated identity only when isolation is the reason for the Function, or when it needs access bound to another app registration (owner approval, §10). No secrets (ADR-028 A4), including the host storage account: identity-based `AzureWebJobsStorage`, no shared keys. |
| Inbound HTTP | Webhook-shaped triggers only, and each MUST validate its sender (Graph `clientState`, Event Grid subscription validation, or an Entra app role). A Function never serves an interactive API. |
| Deployment | Bicep inside the stamp's provisioning (the per-customer stamp stack, both models); same repo, same CI/CD. |
| Configuration | Key Vault references. |
| Observability | The stamp's shared App Insights, using the supported App Insights / OpenTelemetry integration for the .NET isolated worker, with W3C trace context so a trace spans BFF → Service Bus → Function. |
| Events | Service Bus buffers event sources whose delivery must survive a Function outage. Handlers idempotent (atomic per-unit claim — ADR-004 A1); `MaxDeliveryCount` sends poison messages to the dead-letter queue, which is monitored and alerted; lock renewal configured for long handlers; sessions when ordering matters. Latency-sensitive intake (e.g. Graph notifications, which expect a fast acknowledgement) keeps **≥1 always-ready instance**. |
| Code | Shared logic lives in `src/server/shared/*`. A Functions project **MUST NOT** reference `Sprk.Bff.Api` and **MUST NOT** copy BFF code. |

### 7. Orchestration

**Durable Task** — Durable Functions, or the Durable Task SDK in a dedicated worker — backed by **Durable Task
Scheduler**, is permitted for multi-step, long-running, human-gated or fan-out orchestration. It runs in its **own
host, never inside `Sprk.Bff.Api`**; the ADR-001 ArchTest keeps the Durable Task namespaces banned in the BFF
assembly. Durable Task Scheduler follows the tenancy rules: **a task hub per customer stamp in both models** (*amended 2026-09-28 per D-12 — a shared
hub keyed on `tenantId` cannot separate Model 1 customers, who all present Spaarke's tenant GUID*); no document content in orchestration payloads (ADR-004).
Hand-rolled orchestration (Service Bus plus a state machine) remains permitted but needs a written reason in the
Placement Justification.

**Durable workflows: two hosts, one contract** (*amended 2026-12-08, see the amendment above*). A multi-step durable
workflow runs under the host-neutral durable-workflow contract on one of two hosts, chosen by shape: the **BFF durable
runner** when its steps run one after another with no fan-out and no durable timers and it stays under the volume cap
({cap: set by consolidation-r1 task 067}) — waits of any length allowed — and **Durable Task** in its own host for
everything else. The BFF runner is the written reason for its own state machine; its features are frozen at the
contract (arguments, cancel, run record). Both hosts write one run record and answer one status and cancel API. No
third durable or multi-step workflow runtime inside `Sprk.Bff.Api`.

### 8. Container Apps Jobs

For heavy or long-running work that needs a custom runtime, OS tooling or execution beyond Functions limits —
including scheduled jobs. Identity, tenancy, deployment and observability rules as in §6.

### 9. Worked examples

| Workload | Signals | Placement |
|---|---|---|
| A daily job reading BFF-owned records and notifying users through BFF services | B2, B3; one dispatch per schedule | BFF: `IScheduledJob` under the lease |
| A Dataverse change feed projected into AI Search, independent of any user request | F1, F2 | Azure Functions (Service Bus trigger) |
| CPU-heavy processing of files the managed identity wrote | F2, F4 | Azure Functions — or the BFF while volume is low (tie-breaker) |
| A multi-day provisioning run with manual gates | F5; fleet-scoped | Durable Task in the platform subscription |
| An NDA intake: sequential steps and a wait for an attorney's approval, at moderate volume | Sequential, no fan-out, no timers, under the cap (§7, 2026-12-08) | The BFF durable runner |
| Analysing a data room of hundreds of documents, then aggregating | Fan-out/fan-in (§7, 2026-12-08) | Durable Task; each document's AI step a BFF job |
| Chat streaming | B1, B4 | BFF |

The inventory of current workloads and their assessed placement lives in the evidence note, not here, so this ADR
does not go stale as the inventory changes.

### 10. Governance and operations

- **Owner approval (🔔, root CLAUDE.md §6)** is required for: the first Function under each tenancy model; any
  dedicated identity; any Premium plan; any Durable Task Scheduler resource.
- **The first Function's one-time setup is its own task**: provisioning handlers (Bicep, app settings,
  acceptance), a CI workflow, a deploy procedure, a pinned Azure Functions Core Tools version, widening the I4 /
  I5 / I6 tenant-isolation ArchTests to `src/server/functions/**`, and aligning
  `infra/insights/modules/function-app.bicep` with §6 (#985).
- **Moving an existing BFF workload to a Function**: run both behind an ADR-032 kill switch on the BFF side, drain
  the dead-letter queue, then remove the BFF path.
- **Tests** for Functions projects follow ADR-038's KEEP paths; no new test category.

---

## Consequences

**Positive**
- One citable rule for every project, provisioning handler and future Functions project.
- The trigger no longer decides the host; each workload's host follows from stated signals and costs.
- One-dispatch-per-schedule becomes a rule with a named mechanism, closing the duplicate-dispatch defect.
- Durable orchestration becomes available where it fits.

**Negative**
- The first Function carries a one-time cost that a project must budget (§10).
- Placement needs judgment. Mitigated by the signal table, the tie-breaker, owner approval for the first Function,
  and the review checklist.
- Stale phrasings existed across ~70 documents. Mitigated by one alignment pass plus the drift guard.

---

## Alternatives considered

| Alternative | Rejected because |
|---|---|
| Keep ADR-001's narrowed wording | Still forbids Functions where Microsoft recommends them (F2–F5); leaves trigger-versus-host confusion |
| Amend ADR-001 only | ADR-001 is about the BFF runtime; provisioning, identity and future Functions projects need one citable placement ADR (owner) |
| All background work in Functions | A deployable per stamp and code extraction for workloads with no F-signal — complexity without benefit |
| All background work in-process with a lease | Ignores workloads where isolation or independent scaling is the point |
| Reuse the BFF app registration (not just the managed identity) in Functions | Gives a Function the BFF's delegated power, including OBO — a shadow BFF by credential. And a Function never holds a user token, so OBO has nothing to exchange |
| A dedicated identity for every Function | New grants to provision and keep in parity (Dataverse application user, SharePoint Embedded, RBAC) for no isolation benefit in the common case — more moving parts |
| Container Apps for everything | Heavier operations than Functions for the event-driven majority |

---

## Compliance

| Mechanism | Checks |
|---|---|
| `ADR001_MinimalApiTests` | No Functions or Durable Task packages, and no Function-attributed types, methods or parameters, inside the BFF assembly |
| `WorkloadPlacementDocDriftTests` | Contradicting placement phrasings do not reappear outside marked historical regions |
| `WorkloadPlacementGuardTests` — timer ratchet | No new hand-rolled timer `BackgroundService`; the allow-listed existing set may only shrink |
| `WorkloadPlacementGuardTests` — host-neutrality | `IScheduledJob` implementations do not depend on `ScheduledJobHost`, `IBackgroundJobStore` or `ScheduledJobRegistry` |
| `WorkloadPlacementGuardTests` — Functions projects | A project referencing the Functions worker SDK lives under `src/server/functions/`, does not reference `Sprk.Bff.Api`, uses no confidential-client, client-assertion, certificate-credential or OBO types, and impersonates only through the shared `Spaarke.Dataverse` helper |
| `NoThirdDurableHostGuardTests` (2026-12-08 amendment) | No third durable runtime in the BFF: only intake's runner (`IntakeRunJobHandler` and its engine completion and timeout handlers) continues a run across job deliveries; the named baseline is empty and only shrinks. The BFF durable runner extraction (consolidation-r1 task 063) updates the allowed list in the same change |
| Credential guards and I2/I3 tenant-isolation ArchTests | Cover Functions projects automatically, because they scan `src/server/**`. As of 2026-09-13, I4–I6 scan BFF and shared paths and are widened by the first Function's setup (§10) |
| Placement Justification + `code-review` / `adr-check` | Host recorded with signals and costs; routing to ADR-052 / ADR-036 / ADR-004 |

**Review checklist**
- [ ] Host chosen with §3 signals and §4 costs recorded; tie-breaker applied where close
- [ ] The caller's token never leaves the BFF request, except a user-started playbook run (amendment rows 1a and 1b) through the shared detached-run helper under the 2026-11-26 amendment (same process, memory only, 50-minute cap); any impersonation meets §6's conditions (BFF-initiated work, BFF-written requester field, shared helper)
- [ ] Scheduled work that must not run concurrently gets one dispatch per schedule (timer trigger or lease)
- [ ] Handlers idempotent with an atomic per-unit claim; dead-letter queue monitored
- [ ] For a Function: §6 guardrails met (Flex, tenancy row, managed identity app-only, impersonation only per §6's conditions, no secrets, sender validation, Bicep, Key Vault, telemetry, shared code only) and §10 approval obtained where required
