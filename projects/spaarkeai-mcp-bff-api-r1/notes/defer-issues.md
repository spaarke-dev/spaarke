# Defer / Issue Tracking — spaarkeai-mcp-bff-api-r1

> **Source of truth** for deferred work + newly-discovered issues in this project.
> Each entry has a paired GitHub Issue. See `/project-defer-issue-tracking` skill for the protocol.
>
> **Rollup view**: `gh issue list --label spaarkeai-mcp-bff-api-r1` (visible to whole team via portfolio board)
> **CLAUDE.md §11 rule**: every entry MUST name a concrete behavior or contract that fails without it. "For future flexibility" / "improve testability" / "separation of concerns" = NOT a valid deferral reason — refuse to file.

---

## Open (in priority order)

### DEF-001 — Copilot widget Decide lane: "done today" not supplied (no v1 tool returns closed-today)

| Field | Value |
|---|---|
| **Status** | Done — PR #3247 merged 2026-11-26 as `51ce01a116` (owner go; mcp-r2 approved). Not yet deployed; show p95 checked in 042 |
| **Urgency** | next-round |
| **Filed** | 2026-11-14 |
| **Source** | Task 031 adversarial review (F4); spec FR-13 (spec.md:232) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2832 |

**Description**

FR-13 asks the widget's category cards for count, oldest age and "done today". Task 031 built the lane, but no v1 MCP tool returns the items closed today, so `DecideLane.tsx` renders the line only when a value is given and nothing supplies one (the widget does not fake it). Failure mode: the Copilot widget's cards lack the progress line the Console shows.

**Entry-points**

- `src/client/widgets/spaarke-decisions/src/lane/DecideLane.tsx` (`doneToday`)
- `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Decisions/ShowDecisionsTool.cs` (where a `closedToday` count could go)

**Suggested fix**

Owner decides: (a) `closedToday` per category on `spaarke_show_decisions` (Services/Signals read, ontology review); (b) a separate app-only tool; (c) drop it from v1 and amend FR-13.

**Estimated effort**: (a) about half a day plus ontology review; (c) a spec edit.
**Blockers**: owner decision.
**Related**: tasks 022, 031.

---

### DEF-002 — Copilot connector runbook: follow it from scratch (second admin or clean re-run)

| Field | Value |
|---|---|
| **Status** | Handed off → customer-provisioning-orchestration-r1 (owner, 2026-12-02; label swapped on #3509). Decided 2026-12-02 (owner): the next real tenant setup that follows the runbook is the test. The runbook's Status line says so, and tells whoever runs it to fix the guide and close #3509 |
| **Urgency** | next-round |
| **Filed** | 2026-12-01 |
| **Source** | Task 042 close (`live-e2e-results.md` "Close"); success criterion 11; owner 2026-12-01: "we do need to test it - but I can't do it now" |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3509 |

**Description**

`docs/guides/SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md` was written from the dev registration and reviewed against the latest findings on 2026-12-01 (PR #3508), but nobody has followed it from scratch. 042 closed without that test. Failure mode: a missed step or a changed portal screen shows up only when someone relies on the guide, at the next tenant setup or secret rotation.

**Entry-points**

- `docs/guides/SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md` (Steps 1–5, Users, Verification)
- `.claude/constraints/copilot-tenant.md` (R1–R8; register a new artifact before creating it)

**Suggested fix**

A second admin, or the owner in a clean pass, follows the guide end to end with a fresh app id and `test` names, so nothing collides with the live connector (R1, R3). Fix what was wrong in the same change, then remove the test artifacts. Or count the first real tenant setup that follows the guide as the test.

**Estimated effort**: about half a day of admin time, plus fixes to the guide.
**Blockers**: owner time (every portal step is the owner's, R6).
**Related**: PR #3508, task 042. Needs an owning project before this project is archived (like #3240, #3261).

---

### ISS-001 — April 2026 Copilot agent code: an unregistered handler, two services nothing resolves, and a package the csproj calls "USED"

| Field | Value |
|---|---|
| **Status** | Handed off → spaarkeai-mcp-bff-api-r2 (accepted 2026-11-26; their task 001 commit `8a92da8751` removes it all; closes with their merge PR) |
| **Urgency** | someday |
| **Filed** | 2026-11-05 |
| **Source** | design.md §3 and §8 B-9 (BFF component-model review, 2026-11-05); owner approved filing (Q-11) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2575 |

**Description**

The April 2026 Copilot attempt left a chain of BFF code that no request reaches:
- `SpaarkeAgentHandler` (an `ActivityHandler`) is not registered anywhere: no `AddAgent`, no adapter, no `/api/messages` route. It is the only code that uses `Microsoft.Agents.Hosting.AspNetCore 1.0.1` (through `Microsoft.Agents.Builder` / `.Core`).
- `PlaybookInvocationService` and `EmailDraftService` are registered in `AgentModule` (L55, L58), but no endpoint, handler or test resolves them.
- `AdaptiveCardFormatterService` is registered (`AgentModule.cs:43`), but only those two services inject it. The `/api/agent/*` endpoints carry TODOs saying it is "not available" (`AgentEndpoints.cs:275,538`).

Concrete failure: the csproj comment (`Sprk.Bff.Api.csproj:68-70`) says the M365 Agents SDK package is "USED" by `SpaarkeAgentHandler`. A maintainer reading it keeps and upgrades a package that runs on no path. It still counts toward publish size (§10) and CVE scans, and two DI registrations build services nobody calls.

Not covered by existing issues: #1523 covers `AgentTokenService` / `AgentTokenOptions`; #1579 covers the auth-side dead surfaces and the bot template.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Api/Agent/SpaarkeAgentHandler.cs:21`
- `src/server/api/Sprk.Bff.Api/Infrastructure/DI/AgentModule.cs:43,55,58`
- `src/server/api/Sprk.Bff.Api/Api/Agent/EmailDraftService.cs`, `PlaybookInvocationService.cs`
- `src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj:68-70,81`
- `grep -rn "SpaarkeAgentHandler\|EmailDraftService\|PlaybookInvocationService" --include=*.cs src tests`

**Suggested fix**

Decide with the Copilot surface's owner. `spaarkeai-mcp-bff-api-r1` replaces this route with an MCP server, so remove the handler, the two services, the formatter and the package (measure the publish-size delta), and correct the csproj comment. Keep the `/api/agent/*` endpoints while the "Spaarke AI" agent package still calls them.

**Estimated effort**: half a day, plus the publish-size measurement
**Blockers**: none. If `spaarkeai-mcp-bff-api-r1` adopts the declarative-agent fallback (design §5.2), do this together with retiring the April OpenAPI action.
**Related**: #1523, #1579, #1574 (the "remove before production" token logger, also found by this design and already filed there); ADR-010; CLAUDE.md §10

### ISS-005 — Rate-limit OnRejected log writes the user's name (a claim value) on every 429

| Field | Value |
|---|---|
| **Status** | Done 2026-11-13 — PR #2759 merged to master (`0d676cc66a`); #2756 closed |
| **Urgency** | soon (MCP routes now reach the handler) |
| **Filed** | 2026-11-12 |
| **Source** | Task 020 adversarial review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2756 |

**Description**

`RateLimitingModule.cs` `OnRejected` (~L321-326) logs `User.Identity.Name` and the client IP at Warning on every 429. ADR-015 / NFR-05 allow ids, sizes, timings and reason codes, not claim values. Concrete failure: a Copilot client over the 60/min `mcp` limit writes the user's UPN to App Insights on each rejected call.

**Suggested fix**

Log the opaque caller key the limiter partitions by (`oid`, else `sub`), or no user at all; add a regression test that the rejected-request log has no UPN or email. Shared code: the BFF platform owner fixes it, not task 020.

Fix in review 2026-11-12: PR #2759 (branch `fix/2756-ratelimit-log-claim`) logs the opaque caller key and `TraceIdentifier`, no name or IP; regression test `Issue2756_RateLimitRejectionLogTests`; ArchTests 2530/2530. Merge waits on the owner's go.

### ISS-006 — CopilotAuth auth-failure log writes token audience and issuer on every route, /mcp included

| Field | Value |
|---|---|
| **Status** | Done 2026-11-13 — PR #2763 merged to master (`2da422bb9c`, uac-r2 auth gate PASS); #2762 closed |
| **Urgency** | soon (before `Mcp:Enabled` goes on in dev, task 041) |
| **Filed** | 2026-11-12 |
| **Source** | Task 021 adversarial review, pass 1 (reproduced with an expired connector-shaped token on `POST /mcp/legal-operations`) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2762 |

**Description**

The `CopilotAuth` `OnAuthenticationFailed` handler (`AuthorizationModule.cs:160-184`) decodes every bearer token that fails the default JwtBearer scheme and logs `aud`, `iss`, `appid`/`azp` and the exception message at Warning, on every route. ADR-028 A10 / NFR-05 forbid logging the caller's token claims (allowed: `oid`, `appid`, `obo`, `tenantId`, `correlationId`). Concrete failure: Copilot presents expired tokens on each refresh cycle, so with MCP on, each refresh writes the BFF audience, the issuer and the connector client id to App Insights. Not #1574 (a different logger).

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Infrastructure/DI/AuthorizationModule.cs:160-184`

**Suggested fix**

Log only the failure code and correlation id (or remove the April-era diagnostic); regression test that the failure log has no audience or issuer. Shared auth file: uac-r2 owns the change; outside task 021's scope.

**Estimated effort**: 1–2 hours plus the test
**Blockers**: none
**Related**: #1574, #2756, ADR-028 A10, ADR-015

---

### ISS-007 — MCP route: Host/Origin validation per the MCP transport requirements

| Field | Value |
|---|---|
| **Status** | Done 2026-11-30: enforced on dev (Mode=Enforce, host list set) and guarded in code by PR #3410 (mcp-r2), merged `f62aa62247`; #2835 closed. |
| **Urgency** | now |
| **Filed** | 2026-11-14 |
| **Source** | Task 025 conformance run (`--spec-version 2026-07-28 --suite all`) and its adversarial review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2835 |

**Description**

The MCP transport requirements for 2026-07-28 ask servers to validate the `Host`/`Origin` of incoming requests. `/mcp/legal-operations` does not enforce this (`AllowedHosts` is `*`; no host or origin filter on the route). The conformance suite's DNS-rebinding scenario fails on it, and task 025 baselined that one check so the rest of the suite can gate. Risk is low: every call needs a valid bearer token, there are no ambient credentials, and CORS is an allow-list. Concrete failure: NFR-09's conformance run stays green only with this check excused.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Api/Mcp/McpEndpoints.cs` (route mapping)
- `tests/integration/Mcp.Conformance.Host/conformance/conformance-baseline.yml` (the baselined check)

**Suggested fix**

Owner decision first (validate on `/mcp/*`, against which allow-list). Copilot and Cowork call server-to-server, so their `Host`/`Origin` behaviour must be observed live (task 042) before a rejection rule ships; then remove the baseline entry.

**Estimated effort**: 2–4 hours plus a live check
**Blockers**: owner decision; task 042 observation
**Related**: NFR-09, task 025

**Progress 2026-11-30** (each step on the owner's go in the uac-r2 session)

1. **Shipped.** The filter #3242 (`7f48825d90`) and its follow-up #3332 (`837969e9fd`). LogOnly on dev from BFF `5fb5cfb389`.
2. **Observed.** 13:57–14:00Z, Copilot Cowork and Chat, including the widget's app-only calls: every `[MCP-ORIGIN]` line had no `Origin`, host `spaarke-bff-dev.azurewebsites.net` (the app's only host name) and `wouldReject=False`.
3. **Allowed host set.** 14:14:51Z: `Mcp__OriginCheck__AllowedHosts__0=spaarke-bff-dev.azurewebsites.net`. Re-checked 14:17Z: `wouldReject=False`.
4. **Enforce.** 14:29:46Z: `Mcp__OriginCheck__Mode=Enforce` on BFF `fe9df633b4`.
   - uac-r2 probes: signed in with no `Origin` → 200; signed in with a foreign `Origin` → 403; anonymous with a bad `Origin` → 401.
   - mcp-r1, 14:39–14:41Z: Copilot Chat (widget, Show items) and Cowork returned data. MCP requests were 200, and the only refusals were the probes.
   - Rollback: delete `Mcp__OriginCheck__Mode`.
5. **Docs (mcp-r1): PR #3403, merged `c6687fd4b6` 2026-11-30.**
   - `SPAARKE-MCP-SERVER-ARCHITECTURE.md`: "Host/Origin check" section, guard order, controls, telemetry, constraint.
   - `SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md`: per-environment settings, Verification 7, rollback, troubleshooting.
   - `HOW-TO-ADD-AN-MCP-TOOL.md`: the area chain now includes `.RequireMcpOriginCheck()`; it was missing.
   - `.claude/skills/mcp-tool-handler/SKILL.md`: a rule row.
6. **Handed to mcp-r2 2026-11-30** (they own the conformance host and the MCP route ledger):
   - (a) the conformance host runs Enforce with `127.0.0.1`/`localhost` allowed, and the baseline entry `dns-rebinding-protection:localhost-host-rebinding-rejected` is removed;
   - (b) `RouteAuthorizationGuardTests.Mcp.cs` requires `.RequireMcpOriginCheck()` on every `MapMcp`, with must-fire and must-not-fire controls.
   - mcp-r2 accepted both 2026-11-30: one PR to master from branch `fix/iss-2835-enforce-guards`. **mcp-r1 closes #2835 when that PR merges.**
   - **Merged 2026-11-30: PR #3410 as `f62aa62247`** (owner go "Yes, merge when green"). The conformance host runs Enforce, the baseline entry is gone, and the route guard fails any `MapMcp` without `.RequireMcpOriginCheck()`. #2835 closed.
7. **Customer environments.** No infrastructure code sets any `Mcp__*` setting today; customer stamps are out of v1 scope. The rule, Enforce plus the host list wherever `Mcp__Enabled` is true, is recorded as a MUST in the architecture doc and as a prerequisite in the runbook, so a stamp that turns MCP on picks it up there.

---

### ISS-008 — Decision wizard person picker shows only the name, so same-name contacts cannot be told apart

| Field | Value |
|---|---|
| **Status** | Handed off → spaarke-ontology-platform-r1 (their DI-170, accepted 2026-11-24, commit 5f4453db1d) |
| **Urgency** | next-round |
| **Filed** | 2026-11-24 |
| **Source** | Owner, live Copilot run on dev `0362599b94` (Assign Task step) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3062 |

**Description**

In the Assign Task step, "Assign to" lists matching contacts by name only. Dev has three active contacts with the same full name (different email domains), and the owner could not tell which one they were picking. The Confirm step's summary ("Assign to: …") also shows the name only. The server already returns the contact's email on every Person candidate (`DecisionLookupCandidate.Email`), so the data is there: the inline field drops it. Concrete failure: the decision assigns the task to the wrong person, and the summary does not let the assigner catch it before or after recording.

**Entry-points**

- `src/client/shared/Spaarke.UI.Components/src/components/LookupField/LookupField.tsx:726` (an option renders `item.name` only)
- `src/client/shared/Spaarke.UI.Components/src/components/DecisionWizard/steps/ParameterFields.tsx:80-94, 221` (`LookupParameter` maps search results to `ILookupItem` { id, name })
- `src/server/api/Sprk.Bff.Api/Services/Signals/IDecisionLookupSearch.cs:59` (`Email` already on the candidate)
- The Confirm summary of a Person parameter (decision draft keeps `{ id, name }`)

**Suggested fix**

Extend the shared `ILookupItem` with an optional secondary line and render it under the name (reuse, no fork). Carry the email from the lookup result into the draft label so the Confirm summary reads "Name (email)". The Console's side-pane picker is unaffected; check it shows the email too.

**Estimated effort**: 2–4 hours plus tests
**Blockers**: none
**Related**: D-182 (side-pane lookup), task 168 (Assign Task)

---

### ISS-010 — Decision commit takes ~27 s, so Copilot stops waiting and shows "may not have been recorded"

| Field | Value |
|---|---|
| **Status** | Done 2026-11-30, #3184 closed. On dev BFF `5d7286a9bb` (carries #3362) the four-action commit took 13,990 ms server-side (client 14.18 s), under the 15 s NFR-01 target. The 14:02Z run on `5fb5cfb389` took 14,285 ms; EntityDefinitions calls went from 30 to 26. ontology-r1 ran it on the owner's go and deleted the zz- children afterwards. |
| **Urgency** | now |
| **Filed** | 2026-11-25 |
| **Source** | Owner, task 042 live run 3 in Cowork as the non-admin test user; App Insights on dev BFF `a1b7db1def` (`notes/live-e2e-results.md` "Run 3") |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3184 |

**Description**

One decision with four actions (Create budget, Assign Task, Add To Do, Assign Work) took **26,924 ms** on the server for `spaarke_complete_decision` (outcome ok, 2026-11-25 21:09:27Z). The Copilot host stopped waiting before the answer arrived, so the widget showed "The decision may not have been recorded". It had been recorded. Try again took 697 ms, made 13 reads and 0 writes, and returned the server-side replay, so there was one Decision Record and no duplicate writes or email. The safety path works. The cost does not: NFR-01 sets 15 s for complete and 30 s as the hard bound for every call, and this call used 90% of the hard bound. A user who sees "may not have been recorded" after every multi-action decision stops trusting the tool, and a slightly slower call would cross the 30 s bound. The Console's REST commit runs the same service, so it is likely as slow there.

Where the 27 s went, in one call (dependency sums):
- about 110 SDK (`Organization.svc`) calls, 13.3 s;
- 51 caller-access calls on `systemusers(…)/Microsoft.Dynamics.CRM.…`, 5.1 s;
- about 40 `EntityDefinitions` metadata reads (the same tables re-read: `sprk_matter` ×8, `sprk_recordtype_ref` ×8, `contact` ×4), about 3.5 s;
- four writes (budget, event, to-do, work assignment), about 1.4 s;
- inside the same request after the writes: the assignee notification email (Key Vault secret, token, `sendMail`, sent-items read, SPE archive PUT), about 3 s, and two Azure OpenAI `gpt-4o-mini` calls plus analysis-action reads, about 1.3 s.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Signals/DecisionCommitService.cs` (commit order and writes)
- `src/server/api/Sprk.Bff.Api/Services/Signals/DecisionCommitFollowUps.cs`, `AssignTaskNotifier.cs` (what runs after the writes)
- App Insights app `6a76b012-…`: `dependencies | where operation_Id == '23ff642a15526e99ab9df9b869eef423' | summarize count(), sum(duration) by type, target, name`; the retry is `f265871405f3bf6b5b6a74db7942a4ed`
- `traces | where message startswith 'MCP tool spaarke_complete_decision'` for the duration of each call

**Suggested fix**

Hypotheses for the owner to validate:
- Move the email, archive and AI work out of the request into the ADR-004 job queue once the record is written (non-fatal already per task 043).
- Cache the `EntityDefinitions` reads per process.
- Batch or memoise the per-record caller-access checks within one commit.
- Find what the ~110 SDK calls are; that is the largest single block.

No change to validation, idempotency or execution order (spec MUST NOT).

**Estimated effort**: 1–2 days, starting with a profile of the SDK calls
**Blockers**: none
**Related**: NFR-01; ontology task 222 (the read-side fixes); task 043 (follow-ups must not fail the commit); ADR-004, ADR-052

---

### ISS-009 — Assign Task email refused as "no access" for an assignee whom Dataverse lets read the task

| Field | Value |
|---|---|
| **Status** | Handed off → spaarke-ontology-platform-r1 (their DI-171, accepted 2026-11-24, commit 5f4453db1d). Owner's fix (ontology task 207): new warning code `assignee_email_not_sent_admin_account` for an Administrative-access assignee. No widget change here: the widget uses the shared `describeWarning`, and `spaarke_complete_decision` passes `warnings[]` through verbatim; the sentence reaches Copilot with the next dev BFF build that includes their PR (https://github.com/spaarke-dev/spaarke/pull/3068, closes #3063). |
| **Urgency** | next-round |
| **Filed** | 2026-11-24 |
| **Source** | Owner, live Copilot run on dev `0362599b94`: the commit at 2026-11-24 14:40:38Z warned `assignee_email_not_sent_no_access` |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3063 |

**Description**

The task was created and assigned; the email was not sent, with "the assignee does not have access to this record". Read-only checks the same day found nothing that refuses: the contact is active and linked (`sprk_primarycontact`) to exactly one enabled systemuser whose Entra oid matches the contact's binding; the user is Administrative access mode, unlicensed, with no security roles of its own, and is a member of its business-unit team (role "Spaarke Basic User"), which owns the task and the matter; the matter is not secure; no No Access entry names the matter or the user; and `RetrievePrincipalAccess` answers Read for that user on both the task and the matter. The gate's reason line (`[ASSIGN-TASK-NOTIFY] … no email, {Reason}`) was dropped by App Insights sampling, so which check refused is unknown. Concrete failure: an assignee who can see the record gets no email, and the assigner is told they lack access, which sends them looking for a security-role problem that may not exist.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Signals/AssignTaskRecipientGate.cs:174-278` (internal path; every `NoAccess` exit logs its reason at Information)
- `src/server/api/Sprk.Bff.Api/Services/ExternalAccess/ContactUserRepresentation.cs:61-155`
- App Insights: `traces | where message startswith '[ASSIGN-TASK-NOTIFY]'` (the 14:40Z line is missing; sampling ~33%)
- Dev task `67913cae-2f3d-4184-a40b-1921f826f6b7`, assignee contact `65e3a2c9-d1be-f111-a05b-3833c5e9614d`

**Suggested fix**

Reproduce it: run the gate for that contact and task (a test over dev data, or a repeat assignment with the reason line captured), name the check that refused, then decide whether it is a defect or intended (for example, if Administrative-mode users should not be emailed, the warning should say so rather than "no access"). Consider excluding the gate's reason line from sampling, since it is the only record of why an email was withheld.

**Estimated effort**: 2–4 hours to reproduce; fix unknown
**Blockers**: none
**Related**: D-199, task 168, uac-r2 task 193 (`ContactUserRepresentation`)

---

### ISS-004 — The decision commit does not require a prior plan read, although the spec says it must

| Field | Value |
|---|---|
| **Status** | Closed 2026-11-07: intended behaviour (ontology ruling). A missing stamp means "review starts now", the fail-safe direction. Spec FR-08, NFR-06 and the MUST rule are amended; the pinning test is kept. |
| **Urgency** | soon (before task 024 ships the MCP complete tool) |
| **Filed** | 2026-11-07 |
| **Source** | Task 014 (B-1 commit capability), acceptance criterion "a commit with no prior plan read returns the existing refusal reason code" |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2628 |

**Description**

NFR-06, FR-08's negative case, the MUST "fail closed on … a missing plan read" and design §11 say a commit needs a prior plan read. `DecisionCommitService` does not refuse a commit that has no plan-read stamp: it takes the review start as now (`DecisionCommitService.cs:672-674`). The only refusal that a missing plan read causes is `ontology.decision.signal_not_open` (409), for a Signal the system closed before the commit.

Concrete failure: a client, or an MCP host after task 024, that sends a confirmed review with the plan's action codes and never reads the plan gets the decision recorded while the Signal is open. The commit is still as the caller, rights-checked, confirmed and idempotent; only the "plan read first" condition is not enforced.

**Suggested fix**

Owner and ontology choose: (1) amend the spec text (the stamp sets the review start and is not a gate), or (2) ontology adds a refusal for "no stamp" in `DecisionCommitService`, which is a REST contract change with a new 011 baseline case. Do not gate only the MCP tool (a second rule outside the single owner; ADR-002 WP-1, ontology condition 2). Task 014 could not do either: the spec forbids changing `DecisionCommitService` validation and B-1 adds no rule.

**Estimated effort**: option 1, one spec edit; option 2, half a day in ontology plus a baseline case
**Blockers**: owner decision; option 2 needs ontology-platform
**Related**: task 014 (`DecisionCommitServiceTests.Capability.cs` pins today's behaviour), task 024, FR-06, FR-08, NFR-06

---

## In Progress

### ISS-003 — PrecedentAdminEndpoints background task may use a disposed request-scoped service (unconfirmed)

| Field | Value |
|---|---|
| **Status** | Closed 2026-11-26, not a defect: every dependency the task reaches is a singleton or has no disposable state (evidence in the #2623 comment). Optional hardening (fresh scope) left to the Precedents/Insights owners. |
| **Urgency** | soon |
| **Filed** | 2026-11-07 |
| **Source** | Sibling scan for ISS-002 (#2620 / PR #2622) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2623 |

**Description**

`Api/Insights/PrecedentAdminEndpoints.cs:294` starts a fire-and-forget `Task.Run` that uses `IPrecedentProjectionSync`. That service is request-scoped (`Infrastructure/DI/InsightsModule.cs:67`). If the task outlives the request, it can use disposed services. This is not caused by this project; the Precedents/Insights owners decide the fix (a fresh scope inside the task, or an ADR-004 job).


### ISS-002 — ComposeProfileDispatcher may null the originating request's HttpContext

| Field | Value |
|---|---|
| **Status** | Done 2026-11-26: PR #2622 merged as `24d53fb333` after an independent Opus review (approve, no fix-now; K1–K4 accepted, see the PR comment); #2620 closed. Pre-existing finding filed as ISS-011 (#3240). |
| **Urgency** | now |
| **Filed** | 2026-11-07 |
| **Source** | Read-only investigation for task 010 (option C analysis), 2026-11-06 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2620 |

**Description**

`ComposeProfileDispatcher.cs:130-134` sets `IHttpContextAccessor.HttpContext` inside `Task.Run`. In ASP.NET Core 10.0.14 the setter clears the existing AsyncLocal holder's context. That holder flowed into the task from the originating Compose save request, so code later in that request may read a null context intermittently. That code comes after `ComposeService.cs:2323`. A null context would make caller-dependent paths fail closed. No test proves it yet.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Compose/ComposeProfileDispatcher.cs:88`, `:117-134`
- `src/server/api/Sprk.Bff.Api/Services/Compose/ComposeService.cs:2323`

**Suggested fix**

Reproduce it with a test first. If it is real, never mutate the shared holder inside the task: use an explicit detached context, or `ExecutionContext.SuppressFlow()` plus a fresh holder.

**Estimated effort**: 0.5–1 day
**Blockers**: none
**Related**: task 010 option C (owner, 2026-11-06); Compose owners review the fix PR

---


*None.*

---

## Closed (Done / Won't Fix / Superseded)

*None.*

---

## Notes

- IDs are sequential per kind: DEF-001, DEF-002, ... ISS-001, ISS-002, ...
- ID never gets reused after closure — preserves traceability.
- **Already filed elsewhere, not duplicated here:** the "DEBUG" token logger (`MiddlewarePipelineExtensions.cs:121-158`) is #1574 (labels `unified-access-control-r2`, `spaarke-auth-system-of-record-r1`).

### ISS-011 — Compose profile AI calls run with no metering tenant (AiMeteringContext never opened on the save path)

| Field | Value |
|---|---|
| **Status** | Done — PR #3523 merged 2026-12-02 as `3e619c5ed0` (owner: fix here, do not defer); #3240 closed. Not yet on dev (needs a dev BFF deploy, owner go via uac-r2). Also fixed: `IncludeScopes` was off, so no ILogger scope reached App Insights |
| **Urgency** | next-round |
| **Filed** | 2026-11-26 |
| **Source** | Independent Opus review of PR #2622 (ISS-002), "pre-existing, outside this diff" |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3240 |

**Description**

The Compose save path never opens an `AiMeteringContext` scope, so the detached profile's AI calls are metered with a null tenant, both before and after #2622. Concrete failure: per-tenant AI spend under-counts Compose, and any per-tenant limit that reads the context misses these calls. Also unverified: `IncludeScopes` is never set, so whether `ILogger` scopes (the audit scope) reach Azure Monitor is unknown.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Compose/ComposeProfileDispatcher.cs` (`RunAsync`)
- `src/server/api/Sprk.Bff.Api/Services/Compose/ComposeService.cs` ~:2300-2365

**Suggested fix**: open the metering scope for the captured tenant around the profile run, with a test.
**Estimated effort**: about 2 hours plus the Azure Monitor check.
**Blockers**: none. **Related**: #2620, #2622.

### ISS-012 — Decision email not filed and no sender resolved: nobody is told

| Field | Value |
|---|---|
| **Status** | Done — PR #3523 merged 2026-12-02 as `3e619c5ed0`: the bell resolves the payload's sender oid again (uac-r2 access review passed); #3261 closed. Not yet on dev |
| **Urgency** | someday |
| **Filed** | 2026-11-26 |
| **Source** | ISS-010 Part E (PR #3260) known limit; ontology-r1 asked for it to be filed |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3261 |

**Description**

When the `CommunicationPostSend` job finally fails to file a decision email's .eml, it bells `sprk_sentby`, else the payload's `SenderSystemUserId`. With neither (the oid → systemuser lookup failed at send time), no bell is raised; the only trace is one Error (`[COMM-POSTSEND] Archive bell not raised: no sender for communication {id} ...`). Concrete failure: the email stays unfiled and nobody clicks Save to SharePoint.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationPostSendJobHandler.cs` (bell recipient, no-sender Error)
- `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` (sender systemuser resolution; `TryEnqueuePostSendAsync`)

**Suggested fix**: another individual recipient (D-129), e.g. the Assigned To Internal contact's systemuser or the decider from the Decision Record; or show the unfiled state on the communication form.
**Estimated effort**: half a day. **Blockers**: none. **Related**: #3184, #3260.

### ISS-013 — Copilot widget: an open item list makes the decision wizard fill the whole frame; show only the lane cards

| Field | Value |
|---|---|
| **Status** | Done — PR #3448 merged 2026-11-30 as `2aa4d01cc4` ; on dev since 2026-12-01 (Console auto-deploy, dev BFF `a2ae130777`) and checked live in the Console and Copilot (`live-e2e-results.md` Run 6) |
| **Urgency** | next-round |
| **Filed** | 2026-11-30 |
| **Source** | Owner, during the 042 live checks in Copilot Chat (Run 5) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3442 |

**Description**

The widget's Decide lane has the Console's "Show items" / "Hide items" toggle (`WorklistLanePanel`; the open state is remembered per device by `useLaneOpen`). With the list open, Copilot sizes the frame to every row. The in-frame wizard opens maximized (`WizardDialog`, place `dialog`) and fills that whole frame, so it runs the full page height instead of its 640 px room. Owner direction: in Copilot, show only the count cards, with no Show/Hide toggle and no row list.

**Entry-points**

- `src/client/shared/Spaarke.UI.Components/src/components/Worklist/WorklistLanePanel.tsx` (toggle and list region)
- `src/client/widgets/spaarke-decisions/src/lane/DecideLane.tsx` (mounts the panel)
- `src/client/widgets/spaarke-decisions/src/wizard/WizardDialog.tsx` (`WIZARD_ROOM_HEIGHT`, maximized dialog)

**Suggested fix**: an optional `hideItemList` prop on `WorklistLanePanel` (default false, so the Console is unchanged), passed by `DecideLane`. Agreed with mcp-r2 on 2026-11-30: r1 makes it as one PR from master; mcp-r2 reviews the widget side, ontology-r1 the shared panel; nothing in r2 depends on the row list.
**Estimated effort**: half a day. **Blockers**: none. **Related**: 042 Run 5 (`live-e2e-results.md`).
