# Task 418: escalation before implementation (docketing-admin marker)

Date: 2026-12-11. Status: **stopped at the POML escalation trigger.** No code was written; nothing changed on any environment.

## Trigger that fired

POML `<escalation>`: "If the admin marker requires a security role change, STOP, list it for tasks 700 and 701 and escalate", together with "If ADR-028 questions arise, STOP and escalate (auth)."

## Why it fires

- The repo has two admin markers, and both are a Dataverse table privilege the CALLER holds, asked of Dataverse as the caller and failing closed:
  - billing uses `prvWritesprk_ruleset` (`Api/Finance/BillingAdminAuthorization.cs`);
  - ontology uses `prvCreatesprk_PolicyVersion` (`Services/Ontology/OntologyAdminAuthoringService.AuthoringPrivilegeName`).
- No privilege marks out docketing administration today:
  - `sprk_policy`, `sprk_policyversion` and `sprk_ruleset` are shared with Ontology and Billing. Since task 210, Docketing writes `sprk_ruleset` rows too, and Write on it is billing's marker.
  - The only docketing-only grant planned is the Docketing administrator role's Org-depth Read on `sprk_rulesimulation` (303 data-model doc, Security).
- No "Docketing administrator" role exists on DEV (`notes/task-700-dev-apply-plan.md` B3, still open: a new role, or grant it to "Spaarke IP Administrator").
- So any docketing-specific marker needs a security role change. Who counts as a docketing administrator is also an ADR-028 decision.

## Options

| | Marker | Role change | Singles out docketing | Notes |
|---|---|---|---|---|
| **A (recommended)** | Platform admin (`SystemAdmin` policy: Admin or SystemAdmin app role) AND the caller holds `prvReadsprk_rulesimulation`, asked as the caller (the `CallerRecordAccessProbe.CallerPrivilegeAnswerAsync` / `FinanceAuthorizationCheck.CallerPrivilege` shape; NotHeld 403, Faulted 403 `system_failure`) | Yes. This is the change 303 already lists for 700: a Docketing administrator role (B3: new role in SpaarkeMaster, or Spaarke IP Administrator) with Org Read on `sprk_rulesimulation`, assigned to people who also hold the BFF Admin app role | Yes: by design no other role gets any privilege on `sprk_rulesimulation` | Mirrors billing exactly. Read is the right privilege because no user gets Create/Write on the table. Caveat (same as billing): the Dataverse System Administrator role holds every privilege. The table lives beside the policy store, not in it. |
| B | Platform admin AND an existing policy-store privilege (`prvCreatesprk_PolicyVersion`, the ontology marker) | None | No: every Ontology administrator who is also a platform admin becomes a docketing admin | Literally "in the policy store". Hardly narrows the release-import K1 limit (owner-questions.md line 90). |
| C | Platform admin AND membership of a team named in a policy-store row (DK-SETTINGS or a new DK-ADMINS policy) | None | Yes | A new authorization mechanism that reads data the BFF itself writes, with no precedent in the repo. An ADR-028 question. |

**Recommendation: A**, plus a B3 decision on the role. To list for **700**: create or extend the role with `prvReadsprk_rulesimulation` (Organization) and assign it. To list for **701**: smoke-test 403 for a platform admin without the role, and 200 with it.

## Other points the re-run needs (no decision needed unless noted)

1. **Gate order disagrees between schema and code.**
   - `settings.schema.json` `gateOverrides` says "Auto, Confirm, Draft, Manual in that order".
   - `GatePolicy.Rank` (task 402) ranks Auto 0, Draft 1, Confirm 2, Manual 3.
   - Code wins, so the validator should use `GatePolicy.Rank`: an override with a lower rank than any in-scope outcome gate of the rule is a 400, which makes Confirm to Draft a 400 as well.
   - Fix the schema description in the same PR.
2. **Impact preview (414) is not built.** The preview check can still be written against the `sprk_rulesimulation` contract. A preview passes only when all of these hold:
   - kind Settings change 100000002;
   - status Completed 100000002;
   - domain Docketing;
   - `sprk_settingsversion` = the proposed (not yet current) settings version;
   - `sprk_createdbyperson` = the caller;
   - `sprk_completedon` is less than N minutes ago.

   That implies a two-step flow: (a) save the proposal as a version that is not in force; (b) apply it with a preview id that moves the pointer. **N is not set anywhere.** Propose 30 minutes as a constant; owner to confirm.
3. **Places to wire in, as named by the earlier tasks:**
   - `EvaluateActionJobHandler.SettingsVersionOf()` (401 hand-off: edit that method only);
   - `GateSettings` (402 registers `GateSettings.None` with `TryAddSingleton` in `RulesModule.Executor.cs`; 418 must register its snapshot in `RulesModule.Admin.cs`, and the order of `AddAdmin` against `AddExecutor` in `RulesModule.cs` decides which registration wins);
   - the two `/api/rules/releases` routes (`RulesStoreEndpoints.cs`, 210 hand-off);
   - `RouteAuthorizationGuardTests` `GovernedFiles` / `AdminOnlyRoutes` / `ExpectedEndpointFileCount`.
4. **DI file location.** `RulesModule.Admin.cs` is in `Infrastructure/DI/`. The project CLAUDE.md says the same; the brief's "Services/Rules/RulesModule.*" wording is wrong.
5. **Seeding.** DK-SETTINGS may already exist from H12b (task 304; fixed ids `f9fef3b6-bc7b-55f6-a4de-15d0988ed373` / `69164621-23d0-5508-a764-03766cce15ff`). Find it by code (domain Docketing) and never create a second one.

rework: none task 418 (escalated before implementation)

## Owner decision (2026-12-11)

- **Option A, with a NEW role (B3).** A docketing administrator is a platform admin (`SystemAdmin` policy: Admin or SystemAdmin app role) who also holds `prvReadsprk_rulesimulation`. That privilege is asked of Dataverse as the caller, in the billing shape: NotHeld gives 403; Faulted gives 403 `system_failure`.
- **The role:** a new security role, **Docketing administrator**, in the SpaarkeMaster source. It carries Organization-depth Read on `sprk_rulesimulation` and nothing else docketing-specific. No other role gets any privilege on `sprk_rulesimulation`.
  - **Task 700:** create the role on DEV and in SpaarkeMaster, then assign it.
  - **Task 701:** smoke-test 403 for a platform admin without the role, and 200 with it.
- **Defaults, applied (the owner was told and did not object):**
  - an impact preview is valid for 30 minutes (a constant);
  - gate overrides follow `GatePolicy.Rank` (Auto 0, Draft 1, Confirm 2, Manual 3), so lowering Confirm to Draft is a 400;
  - the `settings.schema.json` description is fixed in the same PR.
- **418 is startable.** It re-runs with these decisions and points 1–5 above.
