# Task 405: rescope and split (2026-12-21)

The 405 POML predates contract 1.4.0+, the owner decisions of 2026-12-19 and 2026-12-21, and the agreed design note (`renewal-decision-changes-design.md`). It still names the dropped `POST /api/ip/engine/renewals` route, contract 1.2.0 and W2 stage writes, so it is replaced by four sub-tasks. Per the owner (2026-12-20), all four branch from `work/spaarke-ip-module-r1` and land on master after IP does. Each is FULL rigor and Opus; uac-r2 gives each sub-task's diff two Opus passes (design note D6).

## What exists on IP's branch (mapped 2026-12-21, da87cba491)

| Seam | Where | State |
|---|---|---|
| W3 `IpRenewalPeriod.FromIntent(RaiseRenewalIntent, rightId, releaseId, runId)` and `IpRenewalPeriodWriter.WriteAsync` | `Services/Ip/Renewals/` | Built. FromIntent is pinned to 405's executor. No engine caller yet. |
| W5 `IpRenewalDecisionWriter` (`RecordClosureDecisionAsync`, `RecordOutcomeAsync`, `RecordStandingDecisionAsync`) and `IpRenewalDecisionKey` | `Services/Ip/Renewals/` | Built (064a). 064g-1 adds `NextDecidedOn` and the office-local close. |
| Creating-Action raise: IP's `IpCreatingActionRaiser` → `RulesEngineIpGateway` → engine `IpActionEntry.RaiseAsync` | `Services/Ip/Engine/`, `Services/Rules/Evaluation/Ip/` | Built (062 and 412-ip). |
| IpRenewalCompletion | contract §2.4 only (payload `{renewalId}:{outcomeKind}`; kinds COMPLETED, LAPSE_INSTRUCTED) | No type and no engine receiver. LAPSED was added by agreement on 2026-12-19. |
| Office zone on the renewal | — | Absent from RaiseRenewalIntent, IpRenewalPeriod, the W3 payload and the row. |
| `RaiseRenewalIntent` execution | — | No executor maps it. It is produced by `CycleScheduleEvaluator`. |
| `ClosureService.cs:427` | `RecordCompletionAsync` | Passes no Period, so a Task close plus IP's raise would record two completion Actions (uac-r2: fix in 405, with a one-period-one-Action test). |

## The four sub-tasks

**405a: renewal periods to IP (W3)**
- An outcome executor maps `RaiseRenewalIntent` to `IpRenewalPeriod.FromIntent` and then to `IpRenewalPeriodWriter.WriteAsync`. It is idempotent on the period key, and its Tasks stay engine CreateTask intents.
- It adds the office IANA zone id to `RaiseRenewalIntent` (contract MINOR), taken only from trusted app-only data (the release's office calendar). IP stores it on the row in a writer-only, mapping-protected column.
- Scope:
  - a monitor-only right gets the row and its due-date Task, with no instruction Task;
  - an "off" right gets nothing;
  - a Closed right is skipped (Q-IP-4043).
- It fixes the PlanIntent.cs:257/:270 comments, and ThroughPeriodNumber (Q-109-4).

**405b: completion intake**
- An engine receiver for IP's IpRenewalCompletion (COMPLETED, LAPSE_INSTRUCTED, LAPSED), idempotent on `{renewalId}:{outcomeKind}`, that feeds one period-keyed completion Action (`CompletionActionKey`).
- It fixes `ClosureService.cs:427`: pass the Period, and test that one period gives one completion Action.
- K1 ordering: the decision for period N is recorded before the completion Action is evaluated. Test that exactly one N+1 Task results and no second N.
- LAPSED closes the right's remaining open engine Tasks with cause Action: engine-origin K3 rows of that right's chain only.

**405c: the planner follows the latest decision; reconcile (design note D2/D3)**
- The planner stops after a period whose current decision is Abandon, and plans again when that decision changes.
- The reconcile cancels or creates a period's engine Tasks for the latest decision:
  - cancel, never delete; a closed Task is never reopened;
  - K3 scope: that right and that period only;
  - serialized per right, with a race test.
- Intent keys include the decision record id.
- Must-not-fire tests: a person's Task on the same period, another period, and another right.

**405d: reinstatement (D5)**
- The trigger `ASSET.REINSTATEMENT.RECORDED`, raised only by IP's typed reinstatement route (IL-pinned).
- The engine verifies for itself that the reinstatement record and the lapse record are trusted, and that the right is not Lapsed.
- It re-plans future periods only; the lapsed period's decisions stay history (owner, 2026-12-21).

**Order:**
- 405a first. 405b and 405c each need 405a's period rows.
- 405b and 405c touch different files and can run in parallel.
- 405d follows 405c.
- 410 (the decision route) needs 405c's reconcile and IP 064g.

## IP agreements (2026-12-21, IP 064h)

- **Scope "off":** W3 refuses it with the final code `ip_renewal.scope_off`, the same constant W5 uses. Scope is resolved right, then family, app-only, through `IpFactCodes.ResolveRenewalScope`; an unknown value counts as Off. Monitor-only periods are recorded but never decided.
- **The renewal-scope fact (contract 1.5.0):** `renewalScope { code, source }`.
  - Codes: ENGINE_MANAGED, MONITOR_ONLY, OFF.
  - Source: RIGHT, FAMILY or DEFAULT. With no value set, the default is ENGINE_MANAGED.
  - 405c keys the planner on these: MONITOR_ONLY drops the instruction Task, OFF plans nothing, ENGINE_MANAGED is as today.
- **Office zone:** `IpRenewalPeriod.OfficeZoneId` and a trailing `string? officeZoneId` parameter on FromIntent. W3 writes it to `sprk_iprenewal.sprk_officetimezone` (writer-only, mapping-protected) and W5 reads it. The live column waits on the owner's go.

## Changes to the split (2026-12-22)

- **405c is now the planner only** (renewal scope, do-not-renew, the closed record Task). The reconcile moved to a new **405e**, because it needs 405b's close-by-Action write and 405c's created-closed Task. 405b and 405c run in parallel; 405e follows both; 405d and 410 follow 405e.
- **Landing (owner, 2026-12-22):** engine tasks merge into `work/spaarke-ip-module-r1` after uac-r2 AGREE, and reach master with IP. 405a landed there at 2b74fa1f7b.
- **Abandoned on a renewal due or grace Task** is refused in 405b and pointed to the decision flow (ip-064-answers R2.4). Until 410 is built, a renewal cannot be abandoned from its Task.
