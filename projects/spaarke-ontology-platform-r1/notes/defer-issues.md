# Defer / Issue Tracking — Spaarke Ontology Platform R1

> Deferred items renamed F-nn → DI-nn on 2026-10-13 (D-121 Q11, D-137): I-nn is the write-path invariant registry; GitHub issue numbers unchanged.

> **Protocol**: [`/project-defer-issue-tracking`](../../../.claude/skills/project-defer-issue-tracking/SKILL.md).
> **The two-write rule**: every entry here MUST carry a GitHub Issue URL. An entry without one is invisible
> to anyone outside this project, which is the failure this file exists to prevent.
>
> **Owner directive, 2026-09-30**: *"we do not want to bury or miss or lose any work items — so they must be
> either fixed or scheduled, not merely added to a list."* Accordingly:
> - Work that is **cheaper to do now**, because this project already holds the diagnosis, is pulled **into
>   scope** (`design.md` §5) and becomes a spec item → task. It does **not** appear here.
> - Work that genuinely belongs to another domain, or needs a decision this project cannot make, is filed
>   **here AND as a GitHub Issue**.
>
> **Pulled INTO scope rather than deferred** (see `design.md` §5): the space-bearing matter-number tokenizer
> (was D-6) and the false association `reason` string (was D-7). Both had complete diagnoses in hand;
> re-deriving them later would cost more than fixing them here.

---

### ISS-004 — the Console rename: engineering identifiers deferred

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | when the active SpaarkeAi worktree count drops, or alongside solution packaging |
| **Filed** | 2026-10-02 |
| **Source** | Owner decision 2026-10-02 during ontology-platform-r1 design review (item A) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1095 |
| **Task** | None — deferred by explicit owner decision (2026-10-02; concurrency with 37 SpaarkeAi worktrees); stays deferred under D-81 |

**Description**

The **product** surface is renamed to **Spaarke Console** now. The **engineering identifiers** are not: the
Dataverse web resource `sprk_spaarkeai` and the source directory `src/solutions/SpaarkeAi/`.

Measured: **32 occurrences across 16 files in `src/`**, plus 3 deploy scripts, 1 workflow and 1 ribbon XML —
**~21 live files, entirely mechanical.**

**Why it is deferred is concurrency, not difficulty.** `projects/INDEX.md` lists **37 of 62 active projects
with `SpaarkeAi = Y`**, several actively editing the files that carry the name. The rename would hand those 37
worktrees a merge conflict they did not ask for.

It is **not** blocked by broken deep links, which was the first reason given and was wrong: R1 is dev-only with
no managed solutions, and deep links are server-generated in `HandoffUrlBuilder`, so a coordinated redeploy
regenerates them.

**Must land as one change**: web resource + source directory + ribbon XML + 16 launch points +
`HandoffUrlBuilder`, deployed together.

---

## Issues (newly-discovered defects, cross-project)

### ISS-001 — `suggest-followups` is running a stale prompt in dev

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-09-30 |
| **Source** | Exposed by the `Deploy-ActionMirrors.ps1` fix in PR #1032 — with the deployer working, `-Filter '*' -DryRun` reports drift it previously could not see |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1048 |
| **Task** | [125](../tasks/125-action-mirror-drift-suggest-followups-create-task.poml) (no-parking sweep 2026-10-08) |

**Description**

The repo mirror `infra/dataverse/actions/suggest-followups.action.json` is **1,058 characters longer** than
the `sprk_systemprompt` on the live `sprk_analysisaction` row, and its `sprk_description` differs by 75
characters. The BFF reads `sprk_systemprompt` **at runtime** to build the model request, so that capability
is currently being asked for an **older contract than the repo declares**.

This is the same failure class `Deploy-ActionMirrors.ps1`'s own header documents: `spaarkeai-compose-r8`
added `target_para_id` to four compose actions, the mirror never reached Dataverse, the model was still asked
for `target_text`, and every AI edit arrived with no anchor — discovered only at UAT on 2026-08-26. The
difference now is that the deployer reports the drift instead of hiding it.

**Not fixed by this project deliberately**: deploying it changes `suggest-followups`' runtime behaviour, and
this project cannot validate that capability's output. Two other mirrors also drift
(`create-task-from-email`, `propose-field-updates`) but only in `sprk_outputschemajson` formatting
(indented → compact), which is semantically inert.

⚠️ **One live consequence already observed**: App Insights shows repeated
`HTTP 400 invalid_request_error … response_format 'Create_Task_From_Email' … 'required' is required to be
supplied and to be an array including every key in properties. Missing 'dueDate'` at 2026-09-29 18:59–19:09.
The `create-task-from-email` schema may be more than cosmetically stale — worth checking before dismissing
it as formatting.

**Entry-points**

- `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-ActionMirrors.ps1 -Filter 'suggest-followups' -DryRun`
- `infra/dataverse/actions/suggest-followups.action.json`
- KQL: `exceptions | where timestamp > ago(7d) | where outerMessage contains "response_format"` (App Insights appId `6a76b012-46d9-412f-b4ab-4905658a9559`)

**Suggested fix** (if known)

Run the fixed deployer for that action once its owner has confirmed the repo mirror is the intended contract.
Separately, verify whether `create-task-from-email`'s live schema is missing `required: [dueDate]` and is the
cause of the observed 400s — if so that is a real defect, not formatting drift.

**Estimated effort**: 1–2 hours including verification of the 400s
**Blockers**: needs the communication/AI-actions domain owner to confirm the repo mirror is authoritative
**Related**: PR #1032 · `design.md` §8 D-8 · `Deploy-ActionMirrors.ps1` header (compose-r8 incident)

---

### ISS-002 — `$choices` resolution degrades silently to the 100%-null failure

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-09-30 |
| **Source** | Noted while verifying the taxonomy mechanism for `design.md` §4 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1049 |
| **Task** | [123](../tasks/123-triage-category-resolution-and-choices-visibility.poml) (counter added by 072 on this branch; 123 covers the remaining ActionRunner paths + alert) |

**Description**

`ActionRunner.ResolveLookupChoicesAsync` is best-effort by design (NFR-04): a missing scope factory, a missing
resolver, a non-JPS prompt, or **any Dataverse read failure** returns `null` and the prompt renders with
unresolved `$choices`, logged only at Warning.

That degraded state **is** the defect that produced *"category null on 100% of captures"* before the
2026-09-04 fix. So the system can silently return to a known-broken condition, and the only signal is one
Warning line in a sink nobody watches. Live data shows the shape of it: of 270 communications, 28 carry a
triage priority but only 15 carry a category — all 13 gap cases predate the fix.

This matters more than a typical monitoring gap because the **entire ontology design rests on this
mechanism** — registry-bounded classification is what makes the taxonomy declarable without a deployment
(`design.md` §4). If it fails quietly, every rule whose predicate names a category stops matching, and
nothing errors.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Ai/LinearConsumers/ActionRunner.cs:379-405` (`ResolveLookupChoicesAsync`)
- `:424` (`EnrichOutputSchemaWithResolvedChoices`)
- KQL: `traces | where message contains "$choices pre-resolution failed" or message contains "output-schema $choices enum injection failed"`
- Detection query: communications with a triage priority but no category —
  `SELECT COUNT(*) FROM sprk_communication WHERE sprk_triagepriority IS NOT NULL AND sprk_triagecategory IS NULL`

**Suggested fix** (if known)

Two candidates, not exclusive: (a) raise the log to Error and add an alert on the two Warning messages;
(b) emit a metric for resolved-choice count per run so a drop to zero is visible. Do **not** make resolution
fatal — NFR-04 is deliberate, and a hard failure would take the whole enrichment path down.

**Estimated effort**: 2–4 hours
**Blockers**: needs an owner decision on where Spaarke alerts (no alerting convention found in this session)
**Related**: `design.md` §9 risks · `notes/mvp-technical-spec.md` §10.2–10.3

---

### ISS-003 — 49 `sprk_event` rows stranded in Draft, invisible to Daily Briefing

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-09-30 |
| **Source** | Found while fixing `TaskActionCore`'s missing `statuscode` (PR #1032) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1050 |
| **Task** | [060](../tasks/060-iss003-stranded-draft-events.poml) — done (D-74) |

**Description**

`TaskActionCore` never set `statuscode`, so every task it created took `sprk_event`'s default of `Draft(1)`,
while `DailyBriefingCollector`'s task channels filter `sprk_eventtype_ref = Task AND statuscode = Open
(659490001)`. PR #1032 fixes **new** tasks. It does not remediate the **49 existing rows** in spaarkedev1
that are sitting in Draft and therefore invisible to the briefing.

This is filed rather than fixed because a bulk update is **not obviously safe**: some of those 49 may be
genuine user-authored drafts, where "Draft" is correct and flipping them to Open would fabricate work items
on someone's list. The distinction has not been established.

**Entry-points**

- `SELECT statuscode, statecode, COUNT(sprk_eventid) FROM sprk_event GROUP BY statuscode, statecode`
  → Draft 49 / Open 16 / Completed 7 / Cancelled 1
- `src/server/api/Sprk.Bff.Api/Services/Ai/Nodes/ActionCore/TaskActionCore.cs` (the fix)
- `src/server/api/Sprk.Bff.Api/Services/Ai/Narrators/DailyBriefingCollector.cs` (`EventStatusOpen`)

**Suggested fix** (if known)

First **classify** the 49: which were created by the application user (system-generated, so Draft is a bug)
versus by a human (Draft may be intentional)? `createdby` plus `sprk_regardingcommunication IS NOT NULL`
should separate them. Then flip only the system-generated set. Dev-only data today, so the cost of getting it
wrong is low — but the same latent problem will exist in any environment where tasks were created before the
fix ships.

**Estimated effort**: 1–2 hours including the classification query
**Blockers**: none technically; wants a decision on whether human-authored Drafts are to be left alone (recommend yes)
**Related**: PR #1032 · `design.md` §3.1 · FAILURE-MODES AP-14

---

### ISS-005 — C-21: Pillar-9 `getAgentVisibleState` client derivation is structurally bypassed

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round (privacy/architecture judgment call) |
| **Filed** | 2026-10-03 |
| **Source** | Task 080 (six-hazards cleanup), escalated per root CLAUDE.md §6.5 rather than guessed |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1112 |
| **Task** | [086](../tasks/086-dead-code-own-pr.poml) — done (PR #1120 deleted it; issue closed) |

**Description**

`@spaarke/ai-widgets`' Pillar-9 `getAgentVisibleState()` machinery (`pillar9-visibility.ts`,
`getWorkspaceWidgetVisibleStateFn`, 8+ per-widget visibility wrappers) is an ADR-015-governed privacy contract
with extensive doc comments describing caps and minimization — and is never consulted at runtime. Verified: it
has zero call sites outside its own test; the server independently re-derives the same shapes via its own C#
mirror (`SprkChatAgentFactory.TryDeriveVisibleState`), by design (the server's own comment: "not by trusting
client serialization"); and as of a later change the server's actual prompt output is trimmed to
`{type, label, active}` only, so even the server's own richer derivation output is mostly unused today.

**Why not fixed here**: three remediation paths exist (delete as dead code / wire into the live request path /
re-document as non-authoritative), and choosing between them is a privacy + architecture judgment call — path
2 in particular would mean trusting client-computed data for an LLM prompt, which root CLAUDE.md §6 reserves
for human sign-off. The hazard this project found ("fixing a privacy bug here changes nothing at runtime")
remains true regardless of which path is chosen, so it is reported rather than guessed.

**Entry-points**: see the GitHub issue for the full file:line list (TS + the C# mirror).

**Suggested fix**: owner picks one of the three paths in the issue body; re-run `/adr-check` against ADR-015
once chosen.

**Estimated effort**: 2-4 hours once a path is chosen (mostly path A or C; path B is materially larger)
**Blockers**: owner decision on which path
**Related**: `notes/reuse-verification-2026-10-02.md` §8.8 finding X15 · task 080 · ADR-015

---

### ISS-006 — C-19 residual: `useKeyboardShortcuts.ts` liveness unresolved

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | low (cleanup follow-up, no hazard) |
| **Filed** | 2026-10-03 |
| **Source** | Task 080 (six-hazards cleanup) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1113 |
| **Task** | [086](../tasks/086-dead-code-own-pr.poml) — done (PR #1120 deleted both; issue closed) |

**Description**

C-19 deleted the confirmed-dead `CommandRegistry` cluster (`CommandRegistry.ts`,
`EntityConfigurationService.ts`, `CustomCommandFactory.ts`, `components/Toolbar/CommandToolbar.tsx` — zero
consumers outside their own tests). `src/hooks/useKeyboardShortcuts.ts` was NOT deleted: it has one real,
non-test importer, `components/PageChrome/CommandBar.tsx`. Per the task's own escalation trigger, a live
consumer stops a deletion — so it was kept. But `PageChrome/CommandBar.tsx` itself appears to have zero
consumers outside its own test (grepped its barrel-exported types across `src/solutions/` and `src/client/pcf/`;
none found), so this may simply push the same dead-code question one level up a chain that is itself
unreachable. Confirming that needs a more thorough consumer trace than this cleanup task's narrow scope covered
(see the reuse audit §8.6's own warning about grep over/under-counting).

**Entry-points**: see the GitHub issue.

**Suggested fix**: trace `PageChrome`'s real reachability (including lazy/dynamic imports); if genuinely
unreachable, delete `useKeyboardShortcuts.ts` + `PageChrome/CommandBar.tsx` + its barrel export together.

**Estimated effort**: 30-60 minutes
**Blockers**: none
**Related**: `notes/reuse-verification-2026-10-02.md` §8.8 finding X11 · task 080

---

### ISS-008 — `OntologyPlatformSolution` held 11 core tables whole (export would overwrite them)

> Numbered ISS-008 because ISS-007 is already used in the main worktree's uncommitted copy of this file.

| Field | Value |
|---|---|
| **Status** | Done (fixed 2026-10-08 00:09 UTC, owner decision D-60) |
| **Urgency** | now |
| **Filed** | 2026-10-07 |
| **Source** | Stream C2, task 047 live describe of `sprk_workassignment` (its solution list) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1385 (closed, completed) |
| **Task** | [069](../tasks/069-d60-solution-hygiene.poml) — done |

**Description**

In spaarkedev1, `OntologyPlatformSolution` held `sprk_budget`, `sprk_communication`, `sprk_document`, `sprk_event`,
`sprk_invoice`, `sprk_matter`, `sprk_project`, `sprk_recordtype_ref`, `sprk_servicerequest`, `sprk_todo` and
`sprk_workassignment` as whole-entity components with rootcomponentbehavior 0. They were added when this project's
lookups to them were created under the solution header. **Failure mode**: an export ships those tables' every column,
form, view and ribbon as they are in dev. An unmanaged import overwrites the target's customizations; a managed import
layers over core tables this project does not own.

**Fix (done)**: `RemoveSolutionComponent` ×11 (references only; nothing deleted). The project's own
`sprk_servicerequest` columns from task 001 were re-added as attribute components. 17 → 10 components. Evidence:
[`d60-solution-hygiene.md`](d60-solution-hygiene.md).

**Entry-points**: `GET /api/data/v9.2/solutioncomponents?$filter=_solutionid_value eq f258ed0a-a6be-f111-aaad-7c1e520a989f`

**Prevention**: when a lookup from an ontology table to another domain's table is created under
`MSCRM.SolutionUniqueName: OntologyPlatformSolution`, re-check the solution's component list afterwards. Remove any
foreign table it picked up with rcb 0.

**Estimated effort**: done (≈1 hour)
**Blockers**: none
**Related**: D-60 · task 047 · `notes/007-schema-verification.md` (solution membership)

---

### ISS-009 — G5 AppendTo check denies every business-owned lookup target (`systemuser`/`team`)

| Field | Value |
|---|---|
| **Status** | Open (owned by unified-access-control-r2) |
| **Urgency** | next-round |
| **Filed** | 2026-10-07 |
| **Source** | Stream C2, follow-up to PR #1391 (D-68) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1399 |
| **Task** | [126](../tasks/126-appendto-business-owned-lookup-targets-uac.poml) (uac-r2 picks the rule on #1355) |

**Description**

After #1391, `OwnedChildWrite.CheckCallerMayAppendToAsync` answers AppendTo for user/team-owned targets
(`RetrievePrincipalAccess`) and organization-owned targets (table AppendTo privilege + a caller read). Business-owned
tables (`systemuser`, `team`, `businessunit`, measured live in spaarkedev1) fit neither path, so a lookup to them is
denied with the uniform not-found for every caller. **Failure mode**: fails closed (nothing over-granted). No current
browser create sends such a lookup; the chat `dataverse.create_record` tool and any future create that does will be refused.

**Why not in #1391**: for business-owned tables Dataverse checks AppendTo at a depth relative to the target's business
unit; choosing that rule is uac-r2's access-model call, and getting it wrong over-grants. The issue carries a suggested fix.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/Dataverse/OwnedChildWrite.cs` (`CheckCallerMayAppendToAsync`)

**Estimated effort**: small once uac-r2 picks the depth rule
**Blockers**: uac-r2 decision
**Related**: #1391 · D-68 · task 046 (work-assignment create, if it sends a user/team lookup) · task 048 (moves this file)

---

### ISS-013 — `EventRoutesLiveTests`: 097 leg leaks the analysis row when `OData-EntityId` is missing

| Field | Value |
|---|---|
| **Status** | Open — fixed by task 106 (POML constraint) |
| **Urgency** | next-round |
| **Filed** | 2026-10-08 |
| **Source** | Independent re-check of PR #1359 (task 098) final round, K1/K2 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1402 (filed as ISS-011, renumbered: task 112 took ISS-011/012) |
| **Task** | [106](../tasks/106-todo-date-columns-date-only-own-pr.poml) — done (PR #1429; issue closed) |

**Description**: test code only. `CreateAnalysisAsync` in the 097 live leg returns `created[^1]` (an event id) when
Dataverse omits `OData-EntityId`, leaking the analysis row; the Briefing leg's find-by-name + register-for-cleanup
pattern should be copied. The "found by name" message also counts every registered event.

**Related**: #1359 · task 106

---

### ISS-014 / ISS-015 / ISS-016 — found by task 106, outside its scope

| Id | GitHub | What | Urgency |
|---|---|---|---|
| ISS-014 | [#1412](https://github.com/spaarke-dev/spaarke/issues/1412) | The **Deploy SpaarkeAi** workflow fails on master | next-round (affects task 114's deploy path) |
| ISS-015 | [#1416](https://github.com/spaarke-dev/spaarke/issues/1416) | Daily Briefing `emailShareDraft` test mock is wrong (one pre-existing jest failure) | next-round |
| ISS-016 | [#1417](https://github.com/spaarke-dev/spaarke/issues/1417) | SmartTodo jest config key typo `setupFilesAfterEach` (should be `setupFilesAfterEnv`), so the setup file never loads | next-round (small) |

Filed 2026-10-08 by the task 106 author; reported to the owner.

**Task** (no-parking sweep 2026-10-08): ISS-014 → [127](../tasks/127-spaarkeai-ribbon-build-clean-checkout-own-pr.poml) · ISS-015, ISS-016 → [128](../tasks/128-client-test-harness-repairs-own-pr.poml)

---

## Deferred scope

*(none — scope deferrals are recorded in `design.md` §5 "Out" with rationale, and the two items previously
listed as D-6/D-7 were pulled INTO scope rather than deferred.)*

---

### ISS-007 - source freshness + landing-contract columns (D-50)

| Field | Value |
|---|---|
| **Status** | Open |
| **Filed** | 2026-10-07 (task 057) |
| **Source** | D-50; `notes/v4-prototype-vs-solution.md` #8; `notes/v4-reconciliation.md` H-5 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1381 |
| **Task** | None — deferred by explicit owner decision D-50; stays deferred under D-81 |

Not built in R1: per-source freshness (sources, last sync, cadence) and the landing columns `sourcesystem` /
`sourceid` / `sourceetag` / `sourceasof` (spec section 2.1). R1 renders a null fact as Missing (`EvidenceLine`).

---

## Owner decisions 2026-10-03 (cleanup placement)

| Item | Decision | Where it lands |
|---|---|---|
| **C-21** Pillar-9 `getAgentVisibleState` shim (ISS-005, #1112) | **DELETE.** The server re-derives the shape itself and trims it to identity fields; wiring the client copy live would feed browser-computed data into an LLM prompt. | Dead-code PR for `Spaarke.UI.Components`; trace `SerializedWidgetState.ts` / `WorkspaceTab.ts` consumers first. Closes #1112. |
| **C-17** to-do due-date tier scheme | **3/7/10 days.** | This branch (Do lane). |
| Cleanup placement rule | Fix everything, never defer to issues; items unrelated to ontology go to their own PRs grouped by area. | See `notes/cleanup-placement-plan.md`. |

### ISS-010 — Triage category resolution ignores `statecode` and `sprk_enabled`

> Renumbered from a duplicate ISS-007 on 2026-10-07 (ISS-007 is the source-freshness deferral, #1381; ISS-008/009 were taken).

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-10-07 |
| **Source** | Independent review of task 072 (stream D) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1387 |
| **Task** | [123](../tasks/123-triage-category-resolution-and-choices-visibility.poml) |

**Description**

`CommunicationEnrichmentService.ResolveTriageCategoryIdAsync` (email project) resolves the model's category name
with an exact query and a normalized fallback over up to 200 rows; neither filters on `statecode` or
`sprk_enabled`. A disabled or deactivated category the model still emits is saved on the communication, although the
classifier is meant never to see it (spec `mvp-technical-spec.md:956`).

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationEnrichmentService.cs` (~634-675).

**Suggested fix**: add both conditions to both queries, reusing `LookupChoicesResolver.AdditionalFilterFor("sprk_triagecategory")`; add a disabled-row test.

**Estimated effort**: 1 hour
**Blockers**: none; the file is owned by the email project
**Related**: task 072, issue #1049

---

### ISS-011 — Create Work Assignment never reports a committed create to `launchSurface`

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-10-08 |
| **Source** | Task 112 review (found in passing; pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1420 |
| **Task** | [113](../tasks/113-migrate-remaining-wizards-in-app.poml) (amended 2026-10-08) |

**Description**

`WorkAssignmentWizardDialog` has no `onComplete` seam, so neither the code page nor `InAppWizardHost` writes
`completeHandoff`. `launchSurface({ consumerType: 'create-work-assignment' })` therefore always resolves as cancelled,
and Quick Start's `onRecordCreated` (task 064 E1b) never fires for "Assign Work".

**Suggested fix**: add `onComplete` and route the success close through `completeOrClose`, as `CreateMatterWizard`
does; wire it in both hosts.

**Estimated effort**: 1-2 hours
**Blockers**: none
**Related**: task 112

---

### ISS-012 — `CreateProjectWizardWidget` still opens Create Project via its own `navigateTo`

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round (candidate for task 113) |
| **Filed** | 2026-10-08 |
| **Source** | Task 112 (outside its file scope) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1421 |
| **Task** | [113](../tasks/113-migrate-remaining-wizards-in-app.poml) (amended 2026-10-08) |

**Description**

The `create-project-wizard` workspace widget (`Spaarke.AI.Widgets/.../CreateProjectWizardWidget.tsx` ~:140-170) calls
`Xrm.Navigation.navigateTo(webresource)` directly. That path keeps the white platform header that task 112 removed
everywhere else.

**Suggested fix**: replace it with the shared `navigateToWebResourceSurfaceAsync`, which opens the wizard in-app when
the host is mounted.

**Estimated effort**: 1 hour
**Blockers**: none
**Related**: task 112, D-26

---

---

### ISS-017 — `GridOverviewHandler` resolves `{{today}}` in UTC (D-25)

| Field | Value |
|---|---|
| **Status** | Open |
| **Filed** | 2026-10-08 (independent review of PR #1429, task 106) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1447 |
| **Task** | [124](../tasks/124-grid-overview-today-user-local-own-pr.poml) |

`GridOverviewHandler.cs:214` computes today as the UTC date; D-25 wants the caller's day. No live grid uses `{{today}}` yet.

---

### ISS-018 — Notification playbooks fail in dev (FetchXML id lists, Condition operands, Due Soon stubs, silent scheduler)

| Field | Value |
|---|---|
| **Status** | Open — fix in progress |
| **Filed** | 2026-10-08 (task 068) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1452 |
| **Task** | [120](../tasks/120-notification-playbooks-iss018-fix.poml) (D-77..D-80) |

Full evidence: [`iss-018-fetchxml-list-rendering-investigation.md`](iss-018-fetchxml-list-rendering-investigation.md).

---

### Issues filed without an ISS number (tasks 056, 111)

| GitHub | What | Task |
|---|---|---|
| [#1388](https://github.com/spaarke-dev/spaarke/issues/1388) | WorkspaceLayoutWizard: 14 jest tests fail on master (stale test ids) | [128](../tasks/128-client-test-harness-repairs-own-pr.poml) |
| [#1392](https://github.com/spaarke-dev/spaarke/issues/1392) | SemanticSearchControl PCF: jest red (9 of 11 suites) | [128](../tasks/128-client-test-harness-repairs-own-pr.poml) |
| [#1428](https://github.com/spaarke-dev/spaarke/issues/1428) | External SPA hand-off (056 wizard + 106 To Do changes undeployed) | [122](../tasks/122-external-spa-dev-deploy.poml) — replaces the hand-off (D-81) |

---

## D-106 — Ontology critical path only (owner, 2026-10-09): issues documented for post-project review

> **Rule (supersedes the 2026-10-08 no-parking rule):** fix an issue in this project **only if ontology functionality
> (spec + goals) needs it**. Everything else is documented here, with a GitHub link, and reviewed with the owner
> **after the project completes**. Nothing here is fixed or deployed in the meantime. Open PRs stay open (not merged,
> not closed) so their review history is kept.
>
> **Pickup context (owner, 2026-10-11):** there are no owning teams, only projects and worktrees, and every item here
> still has to be done somewhere. So each item must be pickable **cold** by any session (this project, another
> project's worktree, or a fresh session on master): its own GitHub issue carries the problem, verified `path:line`
> at a named ref, evidence, fix approach, done-when checks (with a negative case), dependencies and decisions, and
> any context gaps. Notes that exist only on this branch are summarised in the issue, not just linked. This file is
> the index; the issue is the context. After the ontology works, the items are scheduled as a close-out phase in
> TASK-INDEX, batched by area.

### Pickup index (2026-10-12): one self-contained GitHub issue per item

75 open, 11 closed as fixed. Every open issue carries the label `ontology-deferred` (`gh issue list --label ontology-deferred`) and the full pickup context (problem, verified `path:line`, evidence, fix approach, done-when, dependencies, gaps). The rows above are history; the **issue is the context**.

| Item | Issue | Pickup title |
|---|---|---|
| DI-54 | [#1675](https://github.com/spaarke-dev/spaarke/issues/1675) | Two copies of the Dataverse "access denied" classifier (SignalWriter and DecisionRecordWriter) must be consolidated |
| DI-58 | [#1624](https://github.com/spaarke-dev/spaarke/issues/1624) | ~~A long association-provenance document makes email triage silently never run for that communication~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-59 | [#1625](https://github.com/spaarke-dev/spaarke/issues/1625) | Budget-commitment policy only fires for emails with a regarding matter, so real yield can be below the 89% classifier recall |
| DI-62 | [#1647](https://github.com/spaarke-dev/spaarke/issues/1647) | Nightly Signal re-evaluation never evaluates tenant- or matter-scoped policies and reports the run as unhealthy every night once one exists **Pulled into R1: task 102b (D-165).** |
| DI-63 | [#1648](https://github.com/spaarke-dev/spaarke/issues/1648) | Signals about an email show no record name or number because `sprk_communication` has no record-type catalog row |
| DI-65 | [#1658](https://github.com/spaarke-dev/spaarke/issues/1658) | A budget revision created outside the BFF raises no Signal trigger (and the BFF-side trigger is not yet wired on the project branch) |
| DI-66 | [#1659](https://github.com/spaarke-dev/spaarke/issues/1659) | ~~The "association confirmed" Signal trigger exists but nothing calls it, so an email filed after classification waits for the nightly pass~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| #1661 | [#1661](https://github.com/spaarke-dev/spaarke/issues/1661) | ~~Dismissing hidden (secure) Signals stamps a suppression date onto Signals the user can see, leaking that hidden dismissals exist~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| #1662 | [#1662](https://github.com/spaarke-dev/spaarke/issues/1662) | `PredicateCompiler.DateOnlyColumns` omits `sprk_workassignment.sprk_respondedon`; the live seam test fails |
| #1663 | [#1663](https://github.com/spaarke-dev/spaarke/issues/1663) | Matter finance roll-ups can be stale or inconsistent, so spend Threshold Signals may be wrong or missing |
| DI-21 | [#1678](https://github.com/spaarke-dev/spaarke/issues/1678) | Budget inquiry email: no resend/idempotency, wrong "refused vs transient" answer on a Dataverse hiccup, unvalidated recipients, and an unauthored Action row |
| DI-27 | [#1679](https://github.com/spaarke-dev/spaarke/issues/1679) | ~~A budget inquiry email and its replies do NOT appear on the matter's communication timeline~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-28 | [#1680](https://github.com/spaarke-dev/spaarke/issues/1680) | Inquiry preflight duplicates the write core's refusal rules; post-send pipeline ignores client disconnect; two failure cases untested |
| DI-43 | [#1681](https://github.com/spaarke-dev/spaarke/issues/1681) | Inquiry disposition tallies silently undercount for users without Read on service requests; the Report Card has no reader yet |
| DI-48 | [#1682](https://github.com/spaarke-dev/spaarke/issues/1682) | Confirming a Suggested reply association sets Resolved on all core lookups and skips the learning call; inbound step 4.9 adds a read per email |
| DI-22 | [#1683](https://github.com/spaarke-dev/spaarke/issues/1683) | Worklist row component: accessibility, locale and date-parsing nits |
| DI-26 | [#1684](https://github.com/spaarke-dev/spaarke/issues/1684) | Worklist row text colour falls below 4.5:1 contrast on the hover background for three tiers |
| DI-39 | [#1685](https://github.com/spaarke-dev/spaarke/issues/1685) | Communication queue feed "Total" understates beyond 200 rows; one stale test comment |
| DI-42 | [#1686](https://github.com/spaarke-dev/spaarke/issues/1686) | Reconciliation count card: no refresh handle, a latent over-count risk, and CI never runs its jest |
| DI-45 | [#1687](https://github.com/spaarke-dev/spaarke/issues/1687) | Reconciliation card follow-ups: unused export, missing section-11 answers, bare spinner, two lint warnings |
| DI-46 | [#1688](https://github.com/spaarke-dev/spaarke/issues/1688) | Lane count cards: missing "next due" note, wrong wording on Decide cards, progress line not announced, stale filter re-activates |
| ISS-009 | [#1399](https://github.com/spaarke-dev/spaarke/issues/1399) | Creates that bind a user, team or business-unit lookup are refused as "not found" for every caller; uac-r2 has now named the rule |
| DI-1 | [#1689](https://github.com/spaarke-dev/spaarke/issues/1689) | A missing AppendTo privilege on an organization-owned lookup table answers "filed under ... not found" instead of naming the privilege |
| DI-13 | [#1690](https://github.com/spaarke-dev/spaarke/issues/1690) | A refusal message says "from chat" but also reaches non-chat callers (decision commit route, wizard route) |
| DI-23 | [#1691](https://github.com/spaarke-dev/spaarke/issues/1691) | The record-ownership census regex misses `Dataverse.PatchAsync` writes in the Do-lane decision executors |
| DI-60 | [#1607](https://github.com/spaarke-dev/spaarke/issues/1607) | ~~Create wizards fail for ordinary users whose business unit names an AI search index (no AppendTo on `sprk_aisearchindex`)~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-61 | [#1608](https://github.com/spaarke-dev/spaarke/issues/1608) | uac-r2 G5 core: chat create can carry a root's `sprk_containerid`/`sprk_securitybu`; a missing AppendTo privilege answers "not found" |
| Task 134 | [#1546](https://github.com/spaarke-dev/spaarke/issues/1546) · [#1547](https://github.com/spaarke-dev/spaarke/issues/1547) · [#1548](https://github.com/spaarke-dev/spaarke/issues/1548) | Three uac-r2 follow-ups from the playbook sweep: membership role credit (#1546), AiAnalysis write tools (#1547), notification access (#1548) |
| ISS-002 + DI-29 | [#1049](https://github.com/spaarke-dev/spaarke/issues/1049) | `$choices` taxonomy resolution can silently degrade to the "category null on 100% of captures" state |
| ISS-007 | [#1381](https://github.com/spaarke-dev/spaarke/issues/1381) | Source freshness and landing-contract columns were removed from R1 (D-50) and are unscheduled |
| ISS-010 | [#1387](https://github.com/spaarke-dev/spaarke/issues/1387) | ~~Triage category resolution ignored `statecode` and `sprk_enabled` (FIXED on the project branch by PR #1526; not yet on master)~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-41 | [#1692](https://github.com/spaarke-dev/spaarke/issues/1692) | Category-to-team routing keys on the model's raw category text, so a disabled category can still route an email to a team when routing is on |
| Task 136 | [#1693](https://github.com/spaarke-dev/spaarke/issues/1693) | Create Analysis Finish 404: the task's own changes (route tests, refusal-reason log, retry-upload fix) are unmerged and the PR conflicts |
| DI-2 | [#1694](https://github.com/spaarke-dev/spaarke/issues/1694) | A failed Create Analysis Finish leaves the uploaded document orphaned (no compensating delete) |
| DI-3 | [#1695](https://github.com/spaarke-dev/spaarke/issues/1695) | #1501 tests use a status value the wizard never sends, and the changed-file retry case is untested |
| ISS-001 + Task 125 | [#1048](https://github.com/spaarke-dev/spaarke/issues/1048) | AI action prompts in Dataverse drift from the repo mirrors, and the create-task-from-email schema itself omits `dueDate` from `required` (OpenAI strict mode returns HTTP 400) |
| ISS-018 | [#1452](https://github.com/spaarke-dev/spaarke/issues/1452) | ~~Notification playbook FetchXML `in` conditions rendered a comma list (Dataverse 0x80040203): code fix merged, playbooks now retired~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| Task 131 (#1493 + #1507) | [#1696](https://github.com/spaarke-dev/spaarke/issues/1696) | Finish retiring the seven notification playbooks: merge two open PRs and make four `.claude` edits |
| Task 132 (#1494) | [#1697](https://github.com/spaarke-dev/spaarke/issues/1697) | Held-email admin alert and last-day grant-expiry reminder write invalid `appnotification` priority and are never delivered |
| Task 133 (#1497) | [#1698](https://github.com/spaarke-dev/spaarke/issues/1698) | Make repo-deployed system playbooks read-only in the BFF so one Designer save cannot wipe them |
| DI-4 | [#1699](https://github.com/spaarke-dev/spaarke/issues/1699) | Demo environment still runs an old canvas PlaybookBuilder that saves canvas JSON and deletes unmarked nodes straight from the browser |
| DI-5 | [#1498](https://github.com/spaarke-dev/spaarke/issues/1498) | Per-node create/update/delete endpoints can still change nodes of system playbooks (bypass the D-97 read-only guard) |
| DI-6 | [#1700](https://github.com/spaarke-dev/spaarke/issues/1700) | Matter Health insight card is mounted nowhere, its form glue reads fields the API does not return, and the engine/executor fixes from closed PR #1496 are unmerged |
| DI-9 | [#1701](https://github.com/spaarke-dev/spaarke/issues/1701) | Insights Layer-2 gate-fail skip is counted twice and universal-ingest never runs `emitObservations` on the sufficient path |
| ISS-004 | [#1095](https://github.com/spaarke-dev/spaarke/issues/1095) | Rename the `sprk_spaarkeai` web resource and `src/solutions/SpaarkeAi/` to Console identifiers in ONE change (deferred: many in-flight worktrees) |
| DI-20 | [#1702](https://github.com/spaarke-dev/spaarke/issues/1702) | Ten built Dataverse artifacts committed in `SpaarkeMaster` still contain the removed `SprkModal` `legacySize` option |
| DI-24 | [#1703](https://github.com/spaarke-dev/spaarke/issues/1703) | `todo_unassigned ... sprk_assignedto left blank` warning is logged for reschedule/reassign when the caller simply has no linked contact (misleading) |
| DI-30 | [#1704](https://github.com/spaarke-dev/spaarke/issues/1704) | To Do detail date input can show the NEXT day for US evening users (`toDateInputValue` formats via UTC) |
| DI-31 | [#1705](https://github.com/spaarke-dev/spaarke/issues/1705) | `useKanbanColumns.ts` comment above `assignColumnByDate` claims a within-column score sort that nothing implements |
| DI-33 | [#1706](https://github.com/spaarke-dev/spaarke/issues/1706) | ~~Demo data loader writes `sprk_eventdescription`, a column `sprk_event` does not have, so every demo event create returns 400~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-34 | [#1707](https://github.com/spaarke-dev/spaarke/issues/1707) | A stale copy of the Event ribbon script in the solution export lacks the Date Only helpers and still uses `sprk_eventstatus` |
| DI-35 | [#1708](https://github.com/spaarke-dev/spaarke/issues/1708) | `EventStatusWritePathTests` pins the side-pane status map by regex over `App.tsx`, so any reformat breaks the test |
| DI-36 | [#1709](https://github.com/spaarke-dev/spaarke/issues/1709) | Six task/event views, two grid configs, two charts and a personal view still filter on the deprecated `sprk_eventstatus`, so open tasks are missing from lists (user-visible) |
| DI-37 | [#1710](https://github.com/spaarke-dev/spaarke/issues/1710) | Event ribbon "save then set status" is not atomic, Reassign can fail for cross-BU/secure targets, and event/calendar client tests are not in PR CI |
| DI-38 | [#1711](https://github.com/spaarke-dev/spaarke/issues/1711) | Task 066 follow-ups: five side-pane forms still fall back to `statecode`, release script ships a stale ribbon, deploy order must be BFF first, plus note corrections |
| DI-40 | [#1712](https://github.com/spaarke-dev/spaarke/issues/1712) | To Do score cleanup (PR #1525): stale comments, weak "no second copy" test, `@param now` cites the wrong rule, bundles still carry the old math, new tests run locally only |
| Task 121 | [#1713](https://github.com/spaarke-dev/spaarke/issues/1713) | Human check that the Console shows correct To Do overdue counts after 20:00 local (LegalWorkspace date filters); code and scripts already done |
| Task 122 (#1428) | [#1428](https://github.com/spaarke-dev/spaarke/issues/1428) | External SPA dev deploy is DONE; the owner browser checks (modal behaviour, To Do dates, calendar, access dialog) are still outstanding |
| Task 129 | [#1714](https://github.com/spaarke-dev/spaarke/issues/1714) | D-63 follow-through is mostly applied in dev; what remains is the human browser check and the `customcontrols.version` row still reading 1.4.38 (master VisualHost is now 1.4.40) |
| DI-8 | [#1715](https://github.com/spaarke-dev/spaarke/issues/1715) | Scoped-publish wrapper scripts cannot pass `-AllowPendingCollateral`, and their printed re-run skips their own verification; pre-flight misses derived entities and is slow on SpaarkeMaster |
| DI-12 | [#1716](https://github.com/spaarke-dev/spaarke/issues/1716) | Scoped-publish collateral check skips fully-included entities entirely, so someone else's pending form/view/chart on them can be overwritten or published without a stop |
| DI-10 | [#1717](https://github.com/spaarke-dev/spaarke/issues/1717) | About 205 pre-existing broken Markdown links repo-wide (advisory validator is red on most PRs) |
| DI-49 | [#1718](https://github.com/spaarke-dev/spaarke/issues/1718) | CI job "Server tests (office scope)" hits its 20-minute cap and is cancelled even when every test passes |
| DI-15 | [#1719](https://github.com/spaarke-dev/spaarke/issues/1719) | `Spaarke.UI.Components` standalone `tsc --noEmit` reports 9 errors (unresolved `@spaarke/auth` / `@spaarke/sdap-client`, `unknown` caught errors) |
| DI-16 | [#1720](https://github.com/spaarke-dev/spaarke/issues/1720) | `npm install --legacy-peer-deps` in `src/solutions/SpaarkeAi` rewrites the committed `package-lock.json` (stale lockfile) |
| DI-17 | [#1721](https://github.com/spaarke-dev/spaarke/issues/1721) | `buildDynamicWorkspaceConfig` test (h) fails deterministically: it expects section maxHeight "480px", the code now sets the row height ("100vh") |
| DI-18 | [#1722](https://github.com/spaarke-dev/spaarke/issues/1722) | `ConversationView.forward` and `emailInFlow` jest tests fail under the full parallel run but pass alone (timeout-sensitive) |
| DI-19 | [#1723](https://github.com/spaarke-dev/spaarke/issues/1723) | WorkspaceLayoutWizard's own `tsc` fails (`scope` missing from `LayoutJson`, unused declarations) and the SpaarkeAi typecheck gate tolerates 236 shared-library errors |
| DI-25 | [#1724](https://github.com/spaarke-dev/spaarke/issues/1724) | Full BFF unit suite: host-based contract tests time out (3-4 min each) under load, and the `PredictMatterCost` eval test runs about 18 minutes |
| DI-32 | [#1725](https://github.com/spaarke-dev/spaarke/issues/1725) | A fresh worktree cannot build `Spaarke.UI.Components` (sibling packages unbuilt), so jest suites that need its dist fail; `SmartTodo.Components/package-lock.json` is stale |
| DI-44 | [#1726](https://github.com/spaarke-dev/spaarke/issues/1726) | Pre-existing client test breakage: `buildDynamicWorkspaceConfig` test (h) and two DailyBriefing test files that no longer compile (TS2307) |
| DI-47 | [#1727](https://github.com/spaarke-dev/spaarke/issues/1727) | CI Prettier gate can never fail: the job runs `prettier --write` and then `prettier --check` |
| DI-51 | [#1728](https://github.com/spaarke-dev/spaarke/issues/1728) | Stale path references after `OwnedChildWrite` / `DataverseWriteItemMapper` moved to `Services/Dataverse/` (docs and one test comment) |
| DI-57 | [#1622](https://github.com/spaarke-dev/spaarke/issues/1622) | No test renders every JPS action mirror, so a broken action prompt silently falls back to flat text |
| DI-70 | [#1731](https://github.com/spaarke-dev/spaarke/issues/1731) | Decision commit replay: review hash does not bind the Signal's core record (uac-r2 K-B on #1665) |
| DI-71 | [#1836](https://github.com/spaarke-dev/spaarke/issues/1836) | New-environment seeder does not create the worklist grid configuration row (task 050) |
| DI-72 | [#1843](https://github.com/spaarke-dev/spaarke/issues/1843) | Prove worklist row membership on `zz-050-` Signals (task 050 acceptance 1-3, 8) |
| DI-73 | [#1845](https://github.com/spaarke-dev/spaarke/issues/1845) | Provisioning check: every BU default team holds Read on `sprk_signal`, including BUs created later |
| DI-74 | [#1846](https://github.com/spaarke-dev/spaarke/issues/1846) | Signal event trigger redelivers deterministic skipped/owner refusals until dead-letter |
| DI-75 | [#1848](https://github.com/spaarke-dev/spaarke/issues/1848) | Decision plan hint for `revise-budget.budget` shows a decision id and developer wording to users |
| DI-76 | [#1849](https://github.com/spaarke-dev/spaarke/issues/1849) | Decision Record `sprk_steps` stores Lookup/Person values as ids only, so replay cannot show names |
| DI-77 | [#1868](https://github.com/spaarke-dev/spaarke/issues/1868) | spaarkedev1 `sprk_recordtype_ref` row for `sprk_workassignment` names a display column that does not exist (`sprk_workassignmentname`, should be `sprk_name`): `POL-WA-RESPONSE` fails every night once enabled (task 061) |
| DI-78 | [#1871](https://github.com/spaarke-dev/spaarke/issues/1871) | ~~Decision Record `sprk_factsnapshot` keeps a witness subject/sender after a re-file~~ **Closed, not a defect**: the DR snapshot holds no evidence text (premise corrected by uac-r2) |
| DI-79 | [#1872](https://github.com/spaarke-dev/spaarke/issues/1872) | `SignalWriter` writes no `sprk_regarding*` stamp at create (C2 parity with the Decision Record writer) |
| DI-80 | [#1873](https://github.com/spaarke-dev/spaarke/issues/1873) | ~~Signal evidence quotes an ordinary witness owned by another business unit. **Read side RESOLVED by task 151 (D-142)**; the stored-value residual is DI-88 (#1900)~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-81 | [#1879](https://github.com/spaarke-dev/spaarke/issues/1879) | Column audit keeps redacted Signal evidence text: disable audit on `sprk_signal.sprk_evidencerefs` / `sprk_decisionrecord.sprk_factsnapshot`, decide on purge (owner, schema) |
| DI-84 | [#1876](https://github.com/spaarke-dev/spaarke/issues/1876) | ~~Gate Decision Records are not visible for unfiled communications~~ **Closed 2026-10-18 by task 042b (#2096, D-169).** |
| DI-85 | [#1877](https://github.com/spaarke-dev/spaarke/issues/1877) | D-37 core pick duplicated in SignalWriter and DecisionRecordWriter, with different tie behaviour |
| DI-82 | [#1881](https://github.com/spaarke-dev/spaarke/issues/1881) | `SignalEvaluator.AssigneeColumnBySubject` uses `sprk_assignedto` for a work assignment; D-129 / `ForPersonColumns` use `sprk_assignedtointernal` (task 038) |
| DI-83 | [#1882](https://github.com/spaarke-dev/spaarke/issues/1882) | ~~The worklist FetchXML's outer link to `sprk_policy` makes the worklist empty for users without Read on `sprk_policy` (task 038 live)~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-86 | [#1883](https://github.com/spaarke-dev/spaarke/issues/1883) | ~~Per-Signal access (036) admits Do-lane and no-core Signals that the worklist rule (038) does not; owner to reconcile~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-87 | [#1890](https://github.com/spaarke-dev/spaarke/issues/1890) | ~~**RESOLVED in task 038's PR** (close #1890 on merge): 038's read-time witness rule now calls 145's `KeepsDetail` / `WitnessOf` (one rule)~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-88 | [#1900](https://github.com/spaarke-dev/spaarke/issues/1900) | ~~Stored `sprk_signal.sprk_evidencerefs` keeps a witness's subject/sender that a Signal reader cannot read (D-142 write-time residual; direct Dataverse reads only; owner picks: store no detail, field security, or accept)~~ **Closed 2026-11-26, accepted as a known limit (owner, D-228).** |
| DI-89 | [#1913](https://github.com/spaarke-dev/spaarke/issues/1913) | Decide-lane `subjectName` (`sprk_regardingrecordname`) is returned without checking the caller can read the subject; latent for a `sprk_communication` subject (its name is `Email: <subject line>`), live once DI-63's catalog row exists and a Communication-typed policy fires (D-142 follow-up; owner picks: caller read of Decide subjects, gate DI-63's row on it, or accept per D-15) |
| DI-90 | [#1947](https://github.com/spaarke-dev/spaarke/issues/1947) | A Do item's suppression stamp follows the old person for up to one night after a reassignment (task 152 K1; scoped `ApplyAsync` on person change) |
| DI-91 | [#1948](https://github.com/spaarke-dev/spaarke/issues/1948) | lint-staged pre-commit hook pushes a `git stash` backup on the stack shared by every worktree (repo tooling; `--no-stash`) |
| DI-92 | [#1961](https://github.com/spaarke-dev/spaarke/issues/1961) | DecisionWizard test "Escape and the backdrop never close" fails in a folder run (pre-existing; task 058 K1 jsdom/tabster) |
| DI-93 | [#1976](https://github.com/spaarke-dev/spaarke/issues/1976) | Task 146 K-1: during the re-own window a Signal counted in the ordinary suppression partition |
| DI-94 | [#1977](https://github.com/spaarke-dev/spaarke/issues/1977) | Task 146 items 9, 2 and 5 ran with every test user in BU1, so the D-134/D-135 assignee-BU ownership was not distinguished from the To Do's own team |
| DI-95 | [#1978](https://github.com/spaarke-dev/spaarke/issues/1978) | Task 146 K-3: one batch of user-B reads was 403 at 20:56:51Z and then 200 from 20:57:16Z, unexplained |
| DI-96 | [#1979](https://github.com/spaarke-dev/spaarke/issues/1979) | Task 146 item 8 (root flip) was NOT RUN on the product route (`provision-project` make-secure / `unsecure-project`), only as an admin patch; on dev the children stayed BU-owned for more than 420 s |
| DI-97 | [#1980](https://github.com/spaarke-dev/spaarke/issues/1980) | A new Decision Record is unreadable (403) to the committer for up to 92 s, until the share mirror runs |
| DI-98 | [#1981](https://github.com/spaarke-dev/spaarke/issues/1981) | Task 146 coverage gaps: items 4-7 not re-run on build `e276357a7`; item 7 sharee-of-X-only leg; item 11 {X, Y}; non-dismissal Decision Record forms; proof that no thread was auto-created |
| DI-99 | [#1984](https://github.com/spaarke-dev/spaarke/issues/1984) | Inquiry-outcome To Do can be completed from TodoDetail without a disposition (D-111) |
| DI-100 | [#1985](https://github.com/spaarke-dev/spaarke/issues/1985) | Inquiry-outcome To Do id is predictable: a user can pre-create it and block the real one (task 071) |
| DI-101 | [#1991](https://github.com/spaarke-dev/spaarke/issues/1991) | Recording an inquiry disposition leaves the To Do's Signal open until the nightly run |
| DI-102 | [#1992](https://github.com/spaarke-dev/spaarke/issues/1992) | Disposition picker unreachable when paging inside the decision wizard; Start loses the walk |
| DI-103 | [#2006](https://github.com/spaarke-dev/spaarke/issues/2006) | Worklist (and Reconciliation/Matters) layouts missing from `scripts/system-layouts.json`, so provisioned environments can't reach them |
| DI-104 | [#2015](https://github.com/spaarke-dev/spaarke/issues/2015) | Decision Records tab misses earlier reviews of a Signal (lookup overwritten) and gate DRs; needs a record-first read |
| DI-105 | [#2023](https://github.com/spaarke-dev/spaarke/issues/2023) | Ontology Service role XML lists `prvReadsprk_InvoiceLineItem`; live dev lacks it (repo/live drift from `65eb1cb2b`) |
| DI-106 | [#2030](https://github.com/spaarke-dev/spaarke/issues/2030) | EntityNameScrubber allow-list two-way substring match lets name fragments through (pre-existing; 062 widened slightly) |
| DI-107 | [#2046](https://github.com/spaarke-dev/spaarke/issues/2046) | Ontology writer's AppendTo on matter/project/work assignment/invoice comes only from the root team's Basic User (Deep), not its own role (fragile) |
| DI-108 | [#2051](https://github.com/spaarke-dev/spaarke/issues/2051) | `sprk_memo` as second classifier source (task 073, deferred out of R1 by the owner, D-157) |
| DI-109 | [#2058](https://github.com/spaarke-dev/spaarke/issues/2058) | Repoint the Assistant "Daily Briefing" card (`surfaceLaunchRegistry.ts`, dev GUID) to the Worklist after the Briefing is removed |
| DI-110 | [#2057](https://github.com/spaarke-dev/spaarke/issues/2057) | Remove the Daily Briefing section, registry entry and layout row after the 064 revert window (keep `/api/ai/daily-briefing/narrate`) |
| DI-111 | [#2059](https://github.com/spaarke-dev/spaarke/issues/2059) | Know awareness (Briefing TL;DR Know counts, Monitored records) has no Console surface once the Briefing is retired |
| DI-112 | [#2069](https://github.com/spaarke-dev/spaarke/issues/2069) | Rule dry run ignores tenant/matter scope while re-evaluation skips scoped policies, so publish counts overstate a scoped rule **Pulled into R1: task 102b (D-165).** |
| DI-113 | [#2070](https://github.com/spaarke-dev/spaarke/issues/2070) | Authoring catalog lacks a per-lane quiet-window flag and the clause kinds, so the wizard holds `Decide`, `exists`/`notExists`, `Threshold` |
| DI-114 | [#2082](https://github.com/spaarke-dev/spaarke/issues/2082) | ~~Finance rollup invoice query is not paged: the stored `sprk_totalspendtodate` under-counts past 5,000 counted invoices (the live evaluator sum has no cap)~~ **Closed 2026-11-25, already fixed on master** (ebilling 165b-4: `FinanceRollupService` reads spend through `FinanceBaseValues.ReadCountedInvoicesAsync`, whose `InvoiceRowQuery` pages at 5,000 ordered by invoice id). |
| DI-115 | [#2084](https://github.com/spaarke-dev/spaarke/issues/2084) | ~~A rule limited to a matter that LATER becomes Secure still exposes the matter through the `sprk_policy` row~~ **Closed 2026-10-19 by uac-r2 #2102 (master `947d98e31`, D-168 final).** |
| DI-116 | [#2085](https://github.com/spaarke-dev/spaarke/issues/2085) | Deleted-rule evidence redaction stalls past 100,000 empty-lookup Signals: no rotating cursor, and the run fails nightly. **Fixed** 2026-11-25 by task 224 (#3164, `ef1dc4f2c9`) |
| DI-117 | [#2092](https://github.com/spaarke-dev/spaarke/issues/2092) | A gate Decision Record keeps a participant's Read share after they are removed from the unfiled communication (grants mirrored, revokes not) |
| DI-118 | [#2093](https://github.com/spaarke-dev/spaarke/issues/2093) | A team-owned gate Decision Record does not follow its communication when it is re-filed between ordinary records (A→B) |
| DI-119 | [#2114](https://github.com/spaarke-dev/spaarke/issues/2114) | A gate Decision Record stays user-owned (under-shared) when its communication's owner later changes to an ordinary team without a re-file (FR-E7 routing or a manual reassign) |
| DI-120 | [#2118](https://github.com/spaarke-dev/spaarke/issues/2118) | A billing Duplicate Signal keeps the prior invoice's tracking number and line detail after the prior moves behind a Secure wall (D-123 redaction never runs on billing Signals) |
| DI-121 | [#2219](https://github.com/spaarke-dev/spaarke/issues/2219) | Post-R1: decide whether ontology matter-scoped rules (102b) and ebilling's Procedures / record-scoped rule sets converge into one record-limited rule mechanism |
| DI-122 | [#2281](https://github.com/spaarke-dev/spaarke/issues/2281) | Field mapping reads a rule stored with option value 100000001 (Lookup) as Text, so every Copy rule in its profile is skipped (`[object Object]` warning); found in 114 UAT; owner: field-mapping · **Fixed** on master `1fa0cf5cb8` (#2282, our review: no findings), #2281 closed; dev check after the BFF candidate after `f5bf481185` |
| DI-123 | [#2291](https://github.com/spaarke-dev/spaarke/issues/2291) | DocumentUploadWizard invoice entry uses the non-existent relationship `sprk_invoice_document`; every invoice upload logs a false NavMap warning and falls back to `sprk_Invoice` (works); found in the task 162 review; outside the ontology critical path |
| DI-124 | [#2300](https://github.com/spaarke-dev/spaarke/issues/2300) | Release pipeline never applies the Do-lane and know-promotion policies to customer environments; found by task 164; outside the ontology critical path |
| DI-125 | [#2302](https://github.com/spaarke-dev/spaarke/issues/2302) | The caller-externality rule exists in three copies (document narrowing, retrieval trim, worklist); found by the task 163 review (K2); outside the ontology critical path |
| DI-126 | [#2310](https://github.com/spaarke-dev/spaarke/issues/2310) | A direct `sprk_signal` read (native form, views, Web API) of a billing Duplicate shows the earlier invoice's tracking number and line detail to a reader who cannot read that invoice; the BFF route withholds it (157, D-176); found in the review of ebilling task 122; outside the ontology critical path · **Accepted as a known limit (option C)**, owner 2026-10-26 (EB-D-152, confirmed in this session); #2310 closed |
| DI-127 | [#2315](https://github.com/spaarke-dev/spaarke/issues/2315) | `DocumentLinkFieldMap` calls the unprefixed document parent lookups (`sprk_matter` etc.) superseded by `sprk_related*`; D-188 makes the unprefixed columns current; fix the map and decide on the near-empty `related` columns; found in task 162; outside the ontology critical path |
| DI-128 | [#2336](https://github.com/spaarke-dev/spaarke/issues/2336) | Ontology policy authoring creates `sprk_policy`/`sprk_policyversion` without `sprk_createdbyperson`, now field-secured to the BFF-Managed Field Writers (ebilling, 2026-10-27), so F3's "or the creator" branch never admits the author; outside the ontology critical path |
| DI-129 | [#2364](https://github.com/spaarke-dev/spaarke/issues/2364) | `SignalSuppressionService.IsSecureOwned` decides Secure by comparing one resolved team id, not by the Secure Record BU; correct today, misses per-family teams if `sprk_securefamily` is ever built (UAC round 130 rule 3, #2362); fix = `SecureRecordOwnerTeam.IsInSecureBusinessUnit`; outside the ontology critical path |
| DI-130 | [#2382](https://github.com/spaarke-dev/spaarke/issues/2382) | Spaarke Core User cannot create a project: no AppendTo on `sprk_organization`, user-level AppendTo on `contact`; the wizard shows `{0}..{6}`; handed to uac-r2 (owner, 2026-10-28); outside the ontology critical path **CLOSED 2026-10-28** by uac-r2 PR #2394 (`bafe310ca4`). Roles are live on dev with -Verify PASS: Core User AppendTo is Deep on contact, organization and account and Global on the four `_ref` tables. The owner re-checks project create. |
| DI-131 | [#2405](https://github.com/spaarke-dev/spaarke/issues/2405) | `CallerWriteAuthorization.cs:333` asks `RetrievePrincipalAccess` on organization-owned `sprk_recordtype_ref`; Dataverse answers 400 and the code falls back correctly. Cost: 3 failed calls and about 0.27 s per decision commit. Fix: read OwnershipType first. Owners: field-mapping-server-write-path-r1 and uac-r2. Found in task 170. Outside the ontology critical path |
| DI-132 | [#2424](https://github.com/spaarke-dev/spaarke/issues/2424) | `CommunicationService.SendAsUserAsync` reports `GRAPH_SEND_FAILED` after a delivered send when the tracking write fails, so callers fall back or retry and the email is sent twice. Found in the task 168 review; outside the critical path |
| DI-133 | [#2425](https://github.com/spaarke-dev/spaarke/issues/2425) | `IdempotencyService`: a redelivery within `OwnerTakeoverAge` (1 min) of a handler crash completes the message without doing the work. Found in the task 168 review; outside the critical path |
| DI-134 | [#2430](https://github.com/spaarke-dev/spaarke/issues/2430) | `verdict-script-tests` is not pinned to Pester 5.7.1, so a 6.x release could turn it red. Not ours (CI/CD); found in the #2428 review |
| DI-135 | [#2445](https://github.com/spaarke-dev/spaarke/issues/2445) | The external portal shows a matter's tasks as generic events: no Task type, no assignee, no link to a single task (D-199). R3's portal; not a 168 blocker |
| DI-136 | [#2457](https://github.com/spaarke-dev/spaarke/issues/2457) | Swap `AssignTaskRecipientGate`'s copied contact-represents logic for uac-r2 `ContactUserRepresentation` when 193 merges (DecideOnLink; read Restricted up front) |
| DI-137 | [#2458](https://github.com/spaarke-dev/spaarke/issues/2458) | `GrantAccessNotifier` emails a WorkforceHome contact linked to a licensed user by its home pair as external; the portal resolves that person as the user. External access (uac-r2 / R3); 168 fixed the same gap in its gate |
| DI-138 | [#2518](https://github.com/spaarke-dev/spaarke/issues/2518) | Customer provisioning never creates the ontology writer identity (UAMI + Dataverse app user + Spaarke Ontology Service + `Ontology:Writer:ManagedIdentityClientId`); Signal and Decision Record writes fail closed outside dev. Provisioning / control plane |
| DI-139 | [#2572](https://github.com/spaarke-dev/spaarke/issues/2572) | ~~Console decision route and Worklist accept billing Signals that only the invoice review decides; invoice-line Signals are refused 403 (no Write on lines, ebilling D-18). Ontology (route, Worklist) + ebilling; owner picks the Worklist UX~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-140 | [#2578](https://github.com/spaarke-dev/spaarke/issues/2578) | External-access secured-column readability proof faults every 5 min on dev (WhoAmI 403 "not a member of the organization"); fail closed. Owner: R4 (R3 closed 2026-11-03; routed by R3) |
| DI-141 | [#2584](https://github.com/spaarke-dev/spaarke/issues/2584) | SpaarkeMaster source behind dev: 6 tables and 34 columns missing (found by the D-206 audit mirror). Owner: SpaarkeMaster export owner / customer-provisioning |
| DI-142 | [#2611](https://github.com/spaarke-dev/spaarke/issues/2611) | OntologyAdmin Rules jest test failed once under a full-package run (passes alone 3/3). Owner: ontology |
| DI-143 | [#2630](https://github.com/spaarke-dev/spaarke/issues/2630) | Decision Record privilege flag is always false: the Signal column it copies has no source. Owner ruled option A widened (D-212); reuse mcp-bff 018's `WorkItemPrivilege` once on master. Owner: ontology |
| DI-144 | [#2632](https://github.com/spaarke-dev/spaarke/issues/2632) | Writer-identity Decision Record lookups should also require `createdonbehalfby` to be empty (defence-in-depth, consistent with ebilling). Owner: ontology. **Fixed** 2026-11-25 by task 223 (#3167, `feef9a9c72`) |
| DI-145 | [#2639](https://github.com/spaarke-dev/spaarke/issues/2639) | Remove environment identity ids from source, tests and notes (public-repo hygiene; predates the rule). After UAT. Owner: ontology |
| DI-146 | [#2650](https://github.com/spaarke-dev/spaarke/issues/2650) | Decision commit closes a row's items one by one: 41.7 s for 18 items, about 18 sequential Dataverse calls per extra item; around 100 items would pass the 230 s App Service limit. Performance only. Owner: ontology |
| DI-147 | [#2653](https://github.com/spaarke-dev/spaarke/issues/2653) | A budget inquiry reply saved from the Outlook add-in (`EmailUploadCaptureService`) has no task 176 inquiry hook, so it stays filed under the service request only: not under the matter, not in the inquiry thread. Parity gap, not an over-share; after UAT. Owner: ontology (uac-r2 reviews) |
| DI-148 | [#2671](https://github.com/spaarke-dev/spaarke/issues/2671) | Record Messages (task 177 union): when the filed-message read is bounded it drops the newest threads, says nothing in the response (log only), and spends its 500-row scan on already-anchored messages. After #2666; after UAT. Owner: ontology (uac-r2 reviews) |
| DI-149 | [#2672](https://github.com/spaarke-dev/spaarke/issues/2672) | The outgoing-archive opt-out (`sprk_archiveoutgoingoptin`) is read on the send-as-user path only when the request names `FromMailbox`; a user sending from their own mailbox always archives. Pre-existing gate, matters now that filed sends archive by default (D-217). Owner: ontology |
| DI-150 | [#2774](https://github.com/spaarke-dev/spaarke/issues/2774) | After every Email send the Sent Items lookup for the Internet-Message-Id returns 400 (`$filter` subject + `$orderby` sentDateTime), so reply-thread matching and the archive lose the id. Pre-existing. Owner: ontology |
| DI-151 | [#2775](https://github.com/spaarke-dev/spaarke/issues/2775) | `CommunicationArrivedProducer` selects `sprk_regardingreportcard` on the thread, which has no such column; the read throws and every arrival notification is treated as private (under-fans, no deep link). Owner: ontology |
| DI-152 | [#2776](https://github.com/spaarke-dev/spaarke/issues/2776) | `Create_Task_From_Email` output schema is rejected by Azure OpenAI (strict mode; `dueDate` not in `required`). Owner: to confirm (AI action) |
| DI-153 | [#2779](https://github.com/spaarke-dev/spaarke/issues/2779) | Every email send is retried by the Graph handler on 5xx/408 (`sendMail` is not idempotent), so a message Graph accepted can be delivered up to four times; also makes a failed send unclassifiable (blocks safe retry in task 191). Owner: ontology |
| DI-154 | [#2813](https://github.com/spaarke-dev/spaarke/issues/2813) | EmailComposer local uploads are left orphaned (unreferenced documents) on cancel, failed send or re-upload; same in the Send Email dialog, widened by tasks 182/188. Owner: ontology |
| DI-155 | [#2814](https://github.com/spaarke-dev/spaarke/issues/2814) | WizardShell keeps stale dynamic follow-on steps (e.g. "Create Event") in the stepper after a reopen; cosmetic, Finish unaffected; same on master. Owner: ontology |
| DI-156 | [#2885](https://github.com/spaarke-dev/spaarke/issues/2885) | RuleReview `assignmentPanelFirmPicker.test.ts` mocks `@spaarke/ui-components` without `{ virtual: true }`, so the suite cannot start in a fresh worktree with no shared-lib `dist`. Test infrastructure only (ours, task 187). Owner: ontology |
| DI-157 | [#2945](https://github.com/spaarke-dev/spaarke/issues/2945) | Rule wizard: tables shown by logical name; Actions step shows raw `(plan_missing)`. Owner: ontology |
| DI-158 | [#2946](https://github.com/spaarke-dev/spaarke/issues/2946) | Email composer: closing discards a typed draft without asking; network send failure worded "on this page". Owner: shared UI (found by ontology) |
| DI-159 | [#2950](https://github.com/spaarke-dev/spaarke/issues/2950) | Decision wizard wording: "How this was determined" shows raw "state is 0"; Assign Task says "the person above" for a field below. Owner: ontology |
| DI-160 | [#2951](https://github.com/spaarke-dev/spaarke/issues/2951) | Budget Category option set ships placeholder labels ("Budget Category 0".."4"), shown in the Create budget step. Owner: to confirm (finance / budget schema) |
| DI-161 | [#2952](https://github.com/spaarke-dev/spaarke/issues/2952) | ~~Worklist narrative: past-due Do items sent as a third category, so the Assistant writes "241 notifications across 3 categories" (wrong count of lanes, retired vocabulary). Owner: ontology (task 062)~~ **Closed 2026-11-26, already fixed on master** (triage group A, `notes/deferred-triage-2026-11.md`). |
| DI-162 | [#2982](https://github.com/spaarke-dev/spaarke/issues/2982) | D-170 Signal close reads not-in-force policies without paging; past 5,000 Off/Inactive policies the rest are silently skipped. Found by ebilling-r1 (ISS-044). Owner: ontology (`Services/Signals/**`) |
| DI-163 | [#2985](https://github.com/spaarke-dev/spaarke/issues/2985) | Focus lost after the Dataverse lookup pane closes at 9 trigger sites outside `@spaarke/ui-components` (AI widgets, Compose, Communication components, CommunicationConnections PCF, 3 code pages). Owner: ontology (follow-up to task 200) |
| DI-164 | [#3014](https://github.com/spaarke-dev/spaarke/issues/3014) | Nightly D-170 close sends one Signal query per not-in-force policy (unbounded since task 204 pages the read); cost grows as ebilling 117 switches rules Off. Owner: ontology |
| DI-165 | [#3020](https://github.com/spaarke-dev/spaarke/issues/3020) | Decision wizard "How this was determined" shows `statuscode` as a raw number; the describer has no per-table label source. Owner: ontology |
| DI-166 | [#3026](https://github.com/spaarke-dev/spaarke/issues/3026) | VisualHost does not build from master: TypeScript error at Spaarke.Visuals `LineChart.tsx(9,88)` (`IChartProps` from `@fluentui/react-charting`). Owner: whoever next deploys VisualHost |
| DI-167 | [#3028](https://github.com/spaarke-dev/spaarke/issues/3028) | Decision commit never reports `signal_changed`: a second row-version mismatch on close is reported as `signal_close_failed`. Owner: ontology |
| DI-168 | [#3034](https://github.com/spaarke-dev/spaarke/issues/3034) | Admin Rules page no longer logs or counts why a stored plan is refused; one authoring sentence covers four refusals; a policy-order comment is untrue. Owner: ontology (task 206) |
| DI-169 | [#3040](https://github.com/spaarke-dev/spaarke/issues/3040) | Rule wizard and decision describer show column logical names instead of display names. Owner: ontology |
| DI-170 | [#3062](https://github.com/spaarke-dev/spaarke/issues/3062) | Decision wizard Assign Task "Assign to" picker and Confirm summary show the name only; same-name contacts cannot be told apart. Owner: ontology |
| DI-171 | [#3063](https://github.com/spaarke-dev/spaarke/issues/3063) | Assign Task email refused as "no access" for an assignee Dataverse lets read the task; refusal reason not captured. Owner: ontology. **Fixed** 2026-11-24 by task 207 (#3068, `20129e985c`): new warning `assignee_email_not_sent_admin_account`; dev check after the next dev BFF build |
| DI-172 | [#3091](https://github.com/spaarke-dev/spaarke/issues/3091) | Nightly evidence redaction reads every Signal (all statuses) of every Off/Retired ontology policy, one query per policy, every night; same scaling shape as DI-164. Owner: ontology |
| DI-173 | [#3119](https://github.com/spaarke-dev/spaarke/issues/3119) | User-mode send reads ArchiveOutgoingOptIn from the client-supplied FromMailbox, not the signed-in account that sends; an opted-out user can be archived (or the reverse). Owner: ontology. **Fixed 2026-12-02** (owner go): PR #3574 merged |
| DI-174 | [#3120](https://github.com/spaarke-dev/spaarke/issues/3120) | Contact-to-user link read capped at 10 rows, no truncation signal; a partial read can make the Assign Task gate / grant notifier pick one user out of several (D-199). Owner: uac-r2 (store) |
| DI-175 | [#3125](https://github.com/spaarke-dev/spaarke/issues/3125) | Manually triggered scheduled jobs lose all logs: `TriggerNowAsync` Task.Run inherits the trigger request's Activity, which the rate-limited (5/s) Azure Monitor sampler drops. Owner: Spaarke.Scheduling |
| DI-176 | [#3170](https://github.com/spaarke-dev/spaarke/issues/3170) | Nightly re-evaluation fails a policy code with more than 100,000 Signals (per-code read bound in `ReadPolicySignalsAsync`) instead of continuing; the redaction sweep never finishes that code. Owner: ontology |
| DI-177 | [#3275](https://github.com/spaarke-dev/spaarke/issues/3275) | System-closed (ConditionCleared) Decision Records always read not privileged: `SignalReevaluationJob` copies the unwritten Signal column (DI-64); D-212 reads "as the caller" and a system closure has none. Owner decision needed. Owner: ontology |
| DI-178 | [#3276](https://github.com/spaarke-dev/spaarke/issues/3276) | Billing Decision Records on secure matters are not shared inline (`BillingDecisionRecorder` makes no `SyncChildAsync` call, unlike the commit route after #3270); sharees wait for the reconcile. Owner: ebilling-r1 **Resolved 2026-11-27:** PR #3290 (ebilling-r1) merged as 6f4d7bc7e4; #3276 closed; not yet on dev. |
| DI-179 | [#3279](https://github.com/spaarke-dev/spaarke/issues/3279) | An open inquiry's outcome To Do can still be closed without a disposition from SmartTodo Kanban / LegalWorkspace (`Xrm.WebApi`), the chat tool `dataverse.update_record` and the native Deactivate; #3273 guards only the BFF PATCH. Owner decision on routing. Owner: ontology |
| DI-180 | [#3283](https://github.com/spaarke-dev/spaarke/issues/3283) | Decision Records tab lists Signal-backed and email-gate records only; billing, Record Procedure and assign-firm records with no Signal are not listed (#3277 scope). Owner decision. Owner: ontology |
| DI-181 | [#3291](https://github.com/spaarke-dev/spaarke/issues/3291) | The chat update tool refuses closing an open inquiry's outcome To Do only after its confirm dialog (task 234); refusing before needs an async pre-confirm validation in the shared chat gate. Owner decision. Owner: ontology / AI chat. **Fixed 2026-12-03** (owner go, option a): PR #3577 merged |
| DI-182 | [#3294](https://github.com/spaarke-dev/spaarke/issues/3294) | An open inquiry's outcome To Do can still be deleted from the SmartTodo toolbar (Xrm, unguarded) or completed through external access (`ExternalDataService.UpdateTodoAsync`, app-only). Owner: ontology |
| DI-183 | [#3356](https://github.com/spaarke-dev/spaarke/issues/3356) | A faulted budget inquiry service-request create (generic fault or HttpClient timeout) stores Failed naming nothing as possibly written; the generic-fault text says it was not created though it may have landed. Fix: pre-chosen id on `RecordCreationRequest` + possibly-written naming. Owner: ontology (shared RecordCreationService review) **Fixed** 2026-11-29 by task 241 (#3372, `134627f542`); #3356 closed 2026-11-29 (owner go) |
| DI-184 | [#3414](https://github.com/spaarke-dev/spaarke/issues/3414) | After a user-mode send the Sent Items lookup runs once, 0.2 s after `sendMail` 202, with no delay or retry, so the Internet-Message-Id is almost never stored (reply matching on it and the archive lose it). Task 214 follow-up. Owner: ontology |
| DI-185 | [#3415](https://github.com/spaarke-dev/spaarke/issues/3415) | Budget inquiry footer (and `sprk_regardingrecordname`) names the subject, not "{name} ({number})", for an all-internal recipient on a Standard matter; cause not isolated. Task 160. Owner: ontology |
| DI-186 | [#3416](https://github.com/spaarke-dev/spaarke/issues/3416) | Decision wizard display: evidence row shows a stale "as of" date and "tested: all[0]"; skipped steps show done after recording; the summary collapses the message's paragraphs. Owner: ontology (DecisionWizard UI) |
| DI-187 | [#3427](https://github.com/spaarke-dev/spaarke/issues/3427) | Deleting a core record leaves its Decision Records orphaned (append-only, core missing); no defined outcome, and reconciliation reports the run failed. Owner: ontology (Decision Record lifecycle); report side with uac-r2 |
| DI-188 | [#3429](https://github.com/spaarke-dev/spaarke/issues/3429) | Task 222 latency harness test asserts a wall-clock order (many.Ms < one.Ms), not in the reliability registry; assert on peak concurrency instead. Owner: ontology. **Fixed 2026-12-02** (owner go): PR #3570 merged |
| DI-189 | [#3432](https://github.com/spaarke-dev/spaarke/issues/3432) | Shared Dataverse reader (`DataverseWebApiService.cs:2419`) returns every JSON number as double; callers matching long/int read nothing (root of DI-185; invoice-family person check denies all). Owner: shared reader; invoice caller uac-r2. **Fixed 2026-12-03** (owner go, option a): PR #3578 merged (`addef12fb3`) |
| DI-190 | [#3446](https://github.com/spaarke-dev/spaarke/issues/3446) | Sent Items tag lookup (`EmailChannelSender.cs:782/792/797`) uses `$top=1` + `FirstOrDefault()`, so a second tagged row would be taken arbitrarily; guard `$top=2`, one id or none. Task 243 K1. Owner: ontology |
| DI-191 | [#3447](https://github.com/spaarke-dev/spaarke/issues/3447) | Post-send tail on `CancellationToken.None` (`CommunicationService.cs:2738/3142`) has no overall cap; add an unlinked CTS with `CancelAfter` ~60-120 s. Task 243 K2. Owner: ontology |
| DI-192 | [#3452](https://github.com/spaarke-dev/spaarke/issues/3452) | Dormant `DecisionCoreRecord.Name` (`DecisionActionExecutors.cs:74/1299/1502`) would write a record name into email with no Standard/secure test; no production code sets it. Guard: ArchTest that nothing in `src` assigns it. Owner: ontology |
| DI-193 | [#3542](https://github.com/spaarke-dev/spaarke/issues/3542) | Threaded email replies (Graph createReply, `EmailChannelSender.cs:264`) need Mail.ReadWrite; dev BFF app has only Mail.Read + Mail.Send (delegated and app), so user-mode replies and threaded intake status emails fail. Fix: owner consent / Exchange RBAC, or switch to Graph `reply` (Mail.Send). Owner: intake-pipeline-r1 (task 006). **Permissions granted on dev 2026-12-02 22:27Z** (owner go, delegated + application Mail.ReadWrite); PR #3571 merged (script + H3 catalog + guides); issue open until one threaded reply per mode on dev |
| DI-194 | [#3549](https://github.com/spaarke-dev/spaarke/issues/3549) | Budget inquiry: To is pre-filled from the outside firm's contact but Addressee firm starts empty, so an untouched inquiry is not tracked per firm. Fix: lookup default in the plan (DTO + baselines + client seed + discard rule). Owner: ontology. **Fixed 2026-12-02** (owner go): PR #3564 merged `0b4abac52a`; dev BFF deploy pending (uac-r2 next candidate) |
| DI-195 | [#3617](https://github.com/spaarke-dev/spaarke/issues/3617) | Budget inquiry replies go to the sender's mailbox; if that mailbox is not a receive-enabled Communication Account the reply is never filed and the inquiry never resolves, silently. Fix (owner 2026-12-03, both): Reply-To {sender, shared intake} when the sender is not collected, else a commit warning; setup rule (every sender needs a collected mailbox) to provisioning-r1 (their ISS-063 #3620). Owner: ontology (task 160 criterion 10). **PR #3625** merged `651b23d1b1`; live on dev in `29a17262f6`; UAT round 5 item 4 re-run without a Cc PASS 2026-12-04 (Reply-To {sender, shared intake}; reply filed; outcome To Do created). Issue stays open until the owner's go to close. |
| DI-196 | [#3622](https://github.com/spaarke-dev/spaarke/issues/3622) | Decision commit replay (`DecisionCommitService.cs` ~:993/:999) rebuilds `warnings[]` from Signals only, dropping the first attempt's step warnings (e.g. `inquiry_email_not_archived`). Low severity. Owner: ontology |
| DI-197 | [#3639](https://github.com/spaarke-dev/spaarke/issues/3639) | Budget inquiry: a sender's deliberate archive opt-out (`sprk_archiveoutgoingoptin` off) is returned as `inquiry_email_not_archived`, which the wizard words as a failure ("could not be saved … Please check"). Fix: a structured opt-out flag from the core, then no warning or an informational code (owner picks). Low severity. Owner: ontology |
| DI-198 | [#3672](https://github.com/spaarke-dev/spaarke/issues/3672) | Success criterion 5 not met: no rule version has `sprk_confidencethreshold` set, the evaluator has no reader for it, and the comms gate fallback (0.45) was chosen by reasoning, not from confirmed-vs-dismissed Decision Records. Needs a reader plus a derivation on real usage data. Owner: ontology (follow-up release) |
| DI-199 | [#3674](https://github.com/spaarke-dev/spaarke/issues/3674) | `ClassifierRecallLiveHarness.BuildServices` does not register `AppOnlyExternalVisibility` (needed by `RetrievalAccessTrim` since #2726), so a re-run of the criterion 11 recall measurement fails before the first model call. One registration line plus one run. Owner: ontology |
| DI-200 | [#4281](https://github.com/spaarke-dev/spaarke/issues/4281) | Event-, To Do-, communication- and invoice-family-subject Signals are created without their core-ancestor stamps (all subjects traced 2026-12-14); the reconcile adds them up to 5 minutes later. Known limit (a delay only): every reader checked fails closed. Fix, if wanted: stamp at create through the shared stamp path (uac-r2 review). Owner: ontology + uac-r2 |
| 034 test gaps | [#1729](https://github.com/spaarke-dev/spaarke/issues/1729) | Dismissal-count tests do not pin the window cutoff or a walled-but-known caller (uac-r2 NIT-b/NIT-c on #1654) |

**Closed as fixed (verified 2026-10-12):** DI-50 (none (fixed; PR-only)), DI-52 ([#1575](https://github.com/spaarke-dev/spaarke/issues/1575)), DI-56 (none (fixed; PR-only)), DI-53 ([#1584](https://github.com/spaarke-dev/spaarke/issues/1584)), ISS-011 ([#1420](https://github.com/spaarke-dev/spaarke/issues/1420)), ISS-012 ([#1421](https://github.com/spaarke-dev/spaarke/issues/1421)), ISS-003 ([#1050](https://github.com/spaarke-dev/spaarke/issues/1050)), ISS-005 ([#1112](https://github.com/spaarke-dev/spaarke/issues/1112)), ISS-006 ([#1113](https://github.com/spaarke-dev/spaarke/issues/1113)), ISS-013 ([#1402](https://github.com/spaarke-dev/spaarke/issues/1402)), ISS-017 ([#1447](https://github.com/spaarke-dev/spaarke/issues/1447)). ISS-010 (#1387) is fixed only on this branch and closes when #1111 reaches master.

**Closed 2026-11-26, triage group A (owner go; evidence comment on each issue; `notes/deferred-triage-2026-11.md` §A):** [#1387](https://github.com/spaarke-dev/spaarke/issues/1387), [#1452](https://github.com/spaarke-dev/spaarke/issues/1452), [#1607](https://github.com/spaarke-dev/spaarke/issues/1607), [#1624](https://github.com/spaarke-dev/spaarke/issues/1624), [#1659](https://github.com/spaarke-dev/spaarke/issues/1659), [#1661](https://github.com/spaarke-dev/spaarke/issues/1661), [#1679](https://github.com/spaarke-dev/spaarke/issues/1679), [#1706](https://github.com/spaarke-dev/spaarke/issues/1706), [#1770](https://github.com/spaarke-dev/spaarke/issues/1770), [#1772](https://github.com/spaarke-dev/spaarke/issues/1772), [#1774](https://github.com/spaarke-dev/spaarke/issues/1774), [#1778](https://github.com/spaarke-dev/spaarke/issues/1778), [#1783](https://github.com/spaarke-dev/spaarke/issues/1783), [#1873](https://github.com/spaarke-dev/spaarke/issues/1873), [#1882](https://github.com/spaarke-dev/spaarke/issues/1882), [#1883](https://github.com/spaarke-dev/spaarke/issues/1883), [#1890](https://github.com/spaarke-dev/spaarke/issues/1890), [#1958](https://github.com/spaarke-dev/spaarke/issues/1958), [#1959](https://github.com/spaarke-dev/spaarke/issues/1959), [#1960](https://github.com/spaarke-dev/spaarke/issues/1960), [#2572](https://github.com/spaarke-dev/spaarke/issues/2572), [#2952](https://github.com/spaarke-dev/spaarke/issues/2952). #1770 and #1960 were closed as superseded (not planned), the rest as completed. Eight of them (#1770, #1772, #1774, #1778, #1783, #1958, #1959, #1960) had no DI row here.


### Deferred tasks (open work, not ontology functionality)

| Task | What | State at deferral | GitHub |
|---|---|---|---|
| 121 | LegalWorkspace 106 date filters live on dev; LW deploy path | Not started; owner checklist r6 open | [#1428](https://github.com/spaarke-dev/spaarke/issues/1428) (context) |
| 122 | External SPA dev deploy (056/098/106/111 changes) | Not started | [#1428](https://github.com/spaarke-dev/spaarke/issues/1428) |
| 125 | ISS-001 drifted AI action mirrors, `Create_Task_From_Email` 400s | Not started | [#1048](https://github.com/spaarke-dev/spaarke/issues/1048) |
| 129 | D-63 completion: chart/view/grid definitions off `sprk_finalduedate`; VisualHost 1.4.39 (`customcontrols.version` still 1.4.38) | Not started; owner checklist r8 open | task POML |
| 131 | Retire notification playbooks: repo deletions + docs | [#1493](https://github.com/spaarke-dev/spaarke/pull/1493) round 2 done (`afd2ced88`), needs re-check plus `.claude` edits (dataverse-create-schema SKILL.md:671 points at the deleted script; ADR-034:23/94 "(retired, D-100)"). [#1507](https://github.com/spaarke-dev/spaarke/pull/1507) code deletion (-20 KB), unreviewed; the ADR-036:21 edit belongs with #1507. **Dev is already retired** (7 playbooks inactive, alert deleted) | #1493, #1507 |
| 132 | Invalid appnotification option values in non-playbook writers (held-email alert; last-day grant reminder never delivered) | [#1494](https://github.com/spaarke-dev/spaarke/pull/1494) approvable (`c86ff04dd`); must merge **after #1493** (4 expected Issue1452 failures until then) | #1494 |
| 133 | System playbooks read-only in the Designer | [#1497](https://github.com/spaarke-dev/spaarke/pull/1497) round 2 pushed (`b2d1d776b`), not re-checked | #1497 |
| 134 | uac-r2: PB-07 membership role credit; AI-EX7 AiAnalysis write tools; PB-28 notification access | **Filed by uac-r2 2026-10-09, uac-r2 owns the fixes:** PB-07 [#1546](https://github.com/spaarke-dev/spaarke/issues/1546), AI-EX7 [#1547](https://github.com/spaarke-dev/spaarke/issues/1547), PB-28 [#1548](https://github.com/spaarke-dev/spaarke/issues/1548) (keep New Documents / New Emails / New Events notifications paused until #1548 lands). Notification Lookup nodes direction: all 7 use `targeting: "people"` with no `roles` filter (ADR-034 A3), keep the record-owner `ownerid eq-userid` branch, drop the linked-matter-owner branch (post-project, D-105) | [#1355 comment](https://github.com/spaarke-dev/spaarke/issues/1355#issuecomment-6089838200) |
| 136 | Create Analysis hub 404: the task's own changes (route tests, refusal log, retry-upload fix) | [#1501](https://github.com/spaarke-dev/spaarke/pull/1501), review requested changes (DI-1..DI-3 below). **The root-cause fix (#1391) stays on the ontology critical path (D-68)** | #1501 |

### Findings documented, not fixed

| # | Finding | Where found | GitHub |
|---|---|---|---|
| DI-1 | A missing AppendTo privilege on an org-owned lookup table returns 404 "filed under … not found" instead of a 403 naming the privilege (uac-r2's `OwnedChildWrite.cs:501-545`, `ChildRecordEndpoints.cs:215`) | #1501 review F1-a | [#1501](https://github.com/spaarke-dev/spaarke/pull/1501); asked on [#1355](https://github.com/spaarke-dev/spaarke/issues/1355#issuecomment-6080141491) |
| DI-2 | A failed Create Analysis Finish orphans the uploaded `sprk_document` (no compensating delete). Dev orphan `2cf67ed0-207b-4c58-a43d-11d8a7c9a424` (`nda_sample.pdf`) | #1501 review F1-c | #1501 |
| DI-3 | #1501 tests send status 100000001, not the wizard's real value (1); the changed-file retry case is untested | #1501 review F2-a/b | #1501 |
| DI-4 | Demo runs the 2026-05-19 canvas PlaybookBuilder, which saves canvas JSON and deletes unmarked nodes from the browser (bypasses any server guard). Legacy `PlaybookBuilderHost` PCF still in dev (on no form) | #1497 review F2 (cancelled task 138) | [#1497](https://github.com/spaarke-dev/spaarke/pull/1497) |
| DI-5 | Per-node create/update/delete endpoints can change system playbook nodes; they also write configs without `__canvasNodeId`, which 133's rule would treat as protected | #1497 author + review K3 (cancelled task 137) | [#1498](https://github.com/spaarke-dev/spaarke/issues/1498) |
| DI-6 | Matter Health: the Insights card is mounted nowhere in production; its form glue reads `artifact.body` / `decline.message`, which the API doesn't return; master's `matter-health-single.playbook.json` differs from dev's synced nodes; engine PB-02 skip propagation, AgentService prompt-from-Action and GroundingVerify fixes are unmerged | Task 135 (cancelled, D-105) | [#1496](https://github.com/spaarke-dev/spaarke/pull/1496) (closed; full findings in its body) |
| DI-8 | Scoped-publish wrappers (`Deploy-NoAccessEntryRibbon.ps1`, `Deploy-SecureChildNewCommands.ps1`, `Set-AccessRibbon.ps1`, `Deploy-FieldMappingAdminSolution.ps1`) can't pass `-AllowPendingCollateral`, and their printed re-run skips their own verification. The pre-flight misses derived entities (K1); an in-solution app's out-of-solution settings are unchecked (K2); the per-entity check is slow on SpaarkeMaster (K3, about 25 min vs about 1 min in bulk) | #1467 round-8 review F3, K1-K3 | [#1467](https://github.com/spaarke-dev/spaarke/pull/1467) |
| DI-9 | Insights Layer-2 gate-fail skip is double-counted; universal-ingest `emitObservations` is skipped on the sufficient path | #1496 review #3/#4 | #1496 |
| DI-10 | About 205 pre-existing broken Markdown links repo-wide (Tier 2 advisory validator) | #1467 author, 2026-10-09 | CI on #1467 |
| DI-12 | Scoped publish (#1467 round 9): a fully-included entity (`rootcomponentbehavior` 0) is skipped entirely in the D-103 collateral check, so someone else's pending form/view/chart on it is overwritten (if in the zip) or published without a stop (if not, or on `-PublishOnly`). A narrower D-103 hole. Precise fix: exclude by the form/view/chart ids in the zip's `customizations.xml`. Also N2: a zip root missing `behavior` is treated as fully owned; N3: the sitemap read-back passes if the filtered unpublished query returns no row | #1467 round-9 review N1-N3 (non-blocking for ontology deploys) | [#1467](https://github.com/spaarke-dev/spaarke/pull/1467) |
| DI-13 | `OwnedChildWrite.cs` ~line 340 `SecureFilingRefused` text says "from chat" but also reaches non-chat callers (the decision commit route) — uac-r2 code | Task 070 author | [#1509](https://github.com/spaarke-dev/spaarke/pull/1509) |
| DI-15 | `Spaarke.UI.Components` package-level `tsc --noEmit` reports 9 errors on master and the project branch: `FileUploadService.ts` (5, `'error' is of type 'unknown'`, e.g. lines 139/143/144); unresolved `@spaarke/auth` / `@spaarke/sdap-client` in `AccessGrantModal/types.ts`, `EntityCreationService.ts`, `document-upload/types.ts`, `useWizardPageBootstrap.ts` | Task 051 author | [#1508](https://github.com/spaarke-dev/spaarke/pull/1508) |
| DI-16 | `npm install --legacy-peer-deps` in `src/solutions/SpaarkeAi` rewrites `package-lock.json` (stale lockfile) | Task 051 author | #1508 |
| DI-17 | `buildDynamicWorkspaceConfig` rowHeight test fails deterministically (expects "480px", gets "100vh") in code #1415 doesn't touch | #1415 master-merge agent | [#1415](https://github.com/spaarke-dev/spaarke/pull/1415) |
| DI-18 | `ConversationView.forward` / `emailInFlow` jest tests fail under full parallel run, pass alone (timeout-sensitive) | #1415 master-merge agent | #1415 |
| DI-19 | WorkspaceLayoutWizard's own `tsc` has errors from #1480 code (`App.tsx`, `ArrangeStep.tsx`, `SectionStep.tsx`: unused declarations; `scope` not in `LayoutJson`); the SpaarkeAi typecheck gate counts surface-owned errors only (236 pre-existing shared-library errors) | #1415 master-merge agent | #1415 |
| DI-20 | Built artifacts `TrackingFieldTrio/.../bundle.js` and `SpaarkeMaster/WebResources/sprk_spaarkeai` still contain `legacySize` (clear on rebuild) | #1415 master-merge agent | #1415 |
| DI-21 | Inquiry executor (#1512): no idempotency key / resume-send (a SendFailed Outbound row stays and inflates any "inquiries sent" count); a Dataverse ClientFailure on the caller check (e.g. throttling) is reported as Refused, not transient; recipients not validated as addresses (Graph rejects; no injection: Graph SDK JSON as the user); registered in CommunicationModule while siblings are in SignalsModule; adds a non-AI caller of the AI-namespace write core (include in task 048's move); Action row/Binding not authored though spec line-76 table lists them (owner decision after 043); should the plan hide send-budget-inquiry on Secure matters (owner) | #1512 review | [#1512](https://github.com/spaarke-dev/spaarke/pull/1512) |
| DI-22 | Row component (#1513): line accessible name reads age as "3d" (needs aria-label); due date uses the browser locale (`toLocaleDateString(undefined)`); assignee-local (D-25) vs viewer-local display can differ for a WA assigner in another zone (owner chose viewer-local); shared `parseDueDate` accepts impossible dates ("2026-02-30"; Dataverse never returns them); barrel exports `composeIssueLine`/`formatAge`/`formatDueState` (test-only surface); no CI job runs the Worklist jest suite; notes header stale | #1513 review c-k | [#1513](https://github.com/spaarke-dev/spaarke/pull/1513) |
| DI-23 | `RecordOwnerAssignmentCensusTests.cs:1418` regex `\b(?:_dataverse|user)\s*\.` misses `_user.PatchAsync` (no `\b` after `_`), so the census never sees ReviseBudget/ExtendResponseDate/RecordTheResponse executor writes (uac-r2 test) | Task 044 author | [#1515](https://github.com/spaarke-dev/spaarke/pull/1515) |
| DI-24 | `EventEndpoints.ResolveActingUserContactAsync` logs `todo_unassigned ... sprk_assignedto left blank` whenever the caller has no linked contact, misleading for reschedule/reassign (now also called by 044's route) | Task 044 author | #1515 |
| DI-25 | Full BFF unit suite: host-based contract tests time out (3-4 min each) under load; `PredictMatterCost` eval test runs ~18 min | Task 044 author | #1515 |
| DI-26 | Row component tones on the transient hover background fall to 4.19-4.40:1 contrast (light yellow, dark red, dark orange); all tiers are >= 4.5:1 on the card background | #1513 round 2 author | [#1513](https://github.com/spaarke-dev/spaarke/pull/1513) |
| DI-27 | **User-visible (owner should know):** the budget inquiry email and its replies thread under the service request, not the matter, so they do NOT appear on the matter's communication timeline (`/by-regarding` filters the thread's single regarding record). Criterion 10 / FR-36/37 are met via `sprk_servicerequest.sprk_regardingmatter`. Also: users with only a matter-level grant reach the email only if they can read the service request (core record, direct grants) | #1512 round-2 review (a) | [#1512](https://github.com/spaarke-dev/spaarke/pull/1512) |
| DI-28 | Inquiry preflight duplicates `OwnedChildWrite`'s refusals; a NEW refusal added to `CreateAsync` would surface only at execute (fails closed, after earlier writes). Lasting fix: a check-only mode in uac-r2's core. Also: after the row exists the send runs with `CancellationToken.None`, so the whole post-send pipeline completes after a client disconnect (bounded by Polly/HttpClient timeouts); unresolved-owner and empty-firm-guard cases untested (both fail closed) | #1512 round-2 review (b)(c) | #1512 |
| DI-29 | ISS-002: `$choices` degrade paths not counted / not logged as Error (task 123's second half, split off under D-106) | ISS-002 | [#1049](https://github.com/spaarke-dev/spaarke/issues/1049) |
| DI-30 | `TodoDetail.tsx` `toDateInputValue` (~line 138) formats with `toISOString().split('T')[0]` (UTC date): after ~20:00 in a US zone the date input shows the next day (D-25 hazard `formatDateOnly` documents); reachability not checked | Task 067 author | [#1525](https://github.com/spaarke-dev/spaarke/pull/1525) |
| DI-31 | `useKanbanColumns.ts` doc comment above `assignColumnByDate` says the score is the within-column sort key; nothing in the hook computes or uses it (stale) | Task 067 author | #1525 |
| DI-32 | `Spaarke.UI.Components` standalone `tsc`/dist build fails in a fresh worktree (`@spaarke/auth`, `@spaarke/sdap-client` unbuilt), so jest suites that mock `@spaarke/ui-components` need a prebuilt dist; `SmartTodo.Components/package-lock.json` stale (rewritten by install) | Task 067 author | #1525 |
| DI-33 | Demo loader `scripts/Load-DemoSampleData.ps1:366-367` / `demo-records.json` writes `sprk_eventdescription`, which `sprk_event` lacks (has `sprk_description`): creates 400 | Task 066 author | [#1528](https://github.com/spaarke-dev/spaarke/pull/1528) |
| DI-34 | Stale copy `src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_event_ribbon_commands.js` lacks task 098's date helpers; deploy from `src/solutions/EventCommands` | Task 066 author | #1528 |
| DI-35 | `EventStatusWritePathTests.cs` pins the side-pane map by regex over `App.tsx` (`STATUSCODE_STATECODE_MAP[^{]*\{`), so any reformat breaks it | Task 066 author | #1528 |
| DI-36 | **Six task/event views + 2 grid configs + 2 charts + a personal view still filter on `sprk_eventstatus`** and are wrong today: e.g. "All Tasks Open" family returns 15 rows and misses 18 of 24 open tasks (27 events Open by `statuscode`). Fix as one Dataverse change; also add `statuscode` (hidden) to the **Event modal form** (90d2eff7) so the ribbon enable rule stops falling back to `statecode` there. Column removal (`sprk_eventstatus`) only after both (task 066 prerequisite list) | #1528 review F2-B + owner decisions 1/2/4 | [#1528](https://github.com/spaarke-dev/spaarke/pull/1528) |
| DI-37 | Event ribbon save-then-PATCH not atomic: save ok + PATCH fail leaves history/completed date without status, no refresh, generic error, retry duplicates history; Reassign PATCHes after the owner change (Write Deep fails for cross-BU/secure targets); ribbon mutation gaps (save/PATCH order, statecode fallback, PATCH failure); EventsPage/calendar pinned as constants only; `client-tests.yml` nightly-only so jest/node:test never run in PR CI; repo-walk guard 45-63 s | #1528 review | #1528 |
| DI-38 | 066 notes nits: data line says 10 rows disagree (live: 18); decision 2 drops that modal + six side-pane forms still fall back to `statecode` (Complete/Cancel stay enabled on finished events); LegalWorkspace isn't a separate bundle (2 bundles carry the reconcile tab, not 3); `Deploy-Release.ps1` Phase 4 doesn't redeploy the ribbon JS / Console / CommunicationReconciliation / EventDetailSidePane while Phase 3 imports the stale ribbon copy (DI-34); deploy note must say BFF FIRST (a new client against an old BFF silently ignores `statusCode`) | #1528 round-2 review | [#1528](https://github.com/spaarke-dev/spaarke/pull/1528) |
| DI-39 | `CommunicationQueueFeedService.GetQueueFeedAsync` `Total` = ranked.Count, capped by `top` and `MaxCandidateScan` (200), so it understates beyond 200; stale "never reconciled" comment in `register-workspace-widgets.test.ts:417-420` | Task 054 author | task 054 |
| DI-40 | To Do score (#1525): stale comments (`dateLocal.ts:28-30` says the formula stays in `todoScoring.ts`; `todoScoreMappings.ts:9,38` + guard title `todoScoreMappings.test.ts:177`; `useKanbanColumns.ts:74-89,112`); the no-second-copy test catches only a verbatim copy in 4 folders; `@param now` cites D-25 (server evaluator) where FR-63 (browser zone) applies; built bundles in `SpaarkeMaster/WebResources` (`sprk_corporateworkspace`, `sprk_alldocuments`, `sprk_analysisworkspace`, `sprk_calendarsidepane.html`) keep the old math until redeployed (AllDocuments/CalendarSidePane need the ui-components dist rebuilt first); Console `SmartTodoWidget.tsx:240` orders by `sprk_priorityscore`, not the composite (pre-existing); the new test files run only locally (CI runs only the Compose jest suite) | #1525 review | [#1525](https://github.com/spaarke-dev/spaarke/pull/1525) |
| DI-41 | Category-to-team routing keys on the model's raw category string, not the resolved row (`CommunicationEnrichmentService.cs:609,731`, `CategoryRoutingGate.cs:52`), so a disabled/inactive name resolution drops can still assign `ownerid` when routing is on (off by default, `CategoryRoutingOptions.cs:38`); fix: route only when a category id resolved. Also: the normalized-fallback 200-row set can differ from the offered first-200-by-name set above 200 enabled rows (live 10); `statecode = 0` written twice (guarded by tests) | #1526 review | [#1526](https://github.com/spaarke-dev/spaarke/pull/1526) |
| DI-42 | Reconciliation count hook (#1531): no refresh handle (stale if 059 shows the card beside a live reconciliation tab); a `distinct` / one-to-many outer join in a future config would over-count; CI never runs `Spaarke.Communication.Components` jest (`sdap-ci.yml:481-486` only builds) | #1531 review | [#1531](https://github.com/spaarke-dev/spaarke/pull/1531) |
| DI-43 | Disposition tallies (#1532) run as the caller and undercount silently (Console/Basic users have no Read on `sprk_servicerequest`; Core User Deep): contract must say so; a cross-BU firm Report Card would undercount; the Report Card has no reader yet (`v4-prototype-vs-solution.md` #37) — decide app-only aggregate behind a Report Card privilege when built | #1532 review | [#1532](https://github.com/spaarke-dev/spaarke/pull/1532) |
| DI-44 | Pre-existing client test breakage: `buildDynamicWorkspaceConfig.test.ts:292` test (h) (same as DI-17); DailyBriefing `emailShareDraft.test.ts` / `legalWorkspaceSectionRegistry.test.ts` fail to compile (TS2307 `@spaarke/ui-components/types/LookupTypes`, `react`, `@fluentui/react-icons`, `@spaarke/communication-components`); DailyBriefing `tsc` resolves `@spaarke/ui-components` to an unbuilt dist | Task 052 author | [#1536](https://github.com/spaarke-dev/spaarke/pull/1536) |
| DI-45 | #1531: `extractEntityFromFetchXml` exported from the DataGrid barrel/package root with no consumer; PR body lacks §11 answers for the two new UI.Components exports; loading spinner is a bare div (layout may jump; 059 to check); 2 unused eslint-disable warnings on moved lines | #1531 round-2 review | [#1531](https://github.com/spaarke-dev/spaarke/pull/1531) |
| DI-46 | Lane count cards (#1536): "Coming due" card lacks W-7's "next due 2 Oct" note; Decide cards always "oldest N days" where the prototype shows "N overdue"; progress line not announced to screen readers (`laneCountFilters.ts:141` aria-label omits "n of m done today"); a stale `selectedKey` re-activates a filter when an item of that type reappears (`laneCountFilters.ts:68-76`) | #1536 review | [#1536](https://github.com/spaarke-dev/spaarke/pull/1536) |
| DI-47 | CI Prettier gate can never fail: `sdap-ci.yml:396-402` runs `prettier --write` then `--check` | #1536 review | #1536 |
| DI-48 | Inquiry disposition (#1532): ~~anyone with Write on the service request can record the disposition, not only the Assigned To Internal~~ **resolved as intended (D-114, owner 2026-10-09): anyone who can edit the service request may record it**; confirming a Suggested reply association sets Resolved for all core lookups on that reply and skips the client's `confirm-affinity` learning call; inbound step 4.9 adds one Dataverse read per inbound email (could reuse the in-memory association decision) | #1532 round-2 review | [#1532](https://github.com/spaarke-dev/spaarke/pull/1532) |
| DI-49 | CI "Server tests (office scope)" (`office-addins-tests.yml:643`, `timeout-minutes: 20`) runs the office shard in ~16 min on a good runner, so a slow runner hits the 20-min cap and the job is cancelled (#1532 run 37990392445, 2026-10-09: cancelled at 20m16s mid-run, no test failed). Not an ontology defect; rerun clears it. **2026-10-10: no longer clears on rerun** — #1610 was cancelled twice; the second run finished `Passed 5037 / Failed 0 / 17 m 28 s` and was cancelled during cleanup at the cap (job 114299626646). The job runs the whole BFF suite, so every BFF PR now risks it. The workflow comment says narrow the filter, do not raise the cap: CI project's call. Merged #1610 on the log evidence (PR comment) | #1532 CI | #1532 |
| DI-50 | **Fixing now in #1553 (uac-r2 asked; 054 created the surface). uac-r2 confirmed the configured-savedquery retrieval is intended (Q1).** `resolveSource` / `fetchConfigRecord` (`DataGrid/resolveGridSource.ts`, moved there by 054) are public exports of `@spaarke/ui-components` and do not check the external host: a future external-SPA consumer calling them would list saved views, bypassing the grid's external-host rule. Not reachable today (only `DataGrid.tsx` calls them, and it refuses savedquery-set first; the 054 card is not mounted externally). Fix later: gate inside the resolver or stop exporting them. Also for uac-r2 to confirm: on the external host a `savedquery` source still calls `retrieveSavedQuery(<configured id>)` (unchanged, narrower than "no saved-query retrieval") | #1553 author | [#1553](https://github.com/spaarke-dev/spaarke/pull/1553) |
| DI-51 | Stale path references after 048 moved `OwnedChildWrite`/`DataverseWriteItemMapper` to `Services/Dataverse/`: `projects/spaarke-ai-architecture-redesign-r1/spec.md` (~353, ~391), uac-r2 `notes/task-146-server-child-writers.md` and `tasks/146-server-child-writers-secure-owner.poml` cite `Services/Ai/Handlers/Dataverse/OwnedChildWrite.cs`; `tests/Spaarke.ArchTests/TenantIsolation/I6_ObAppRegDerivationTests.cs` (~98) comment cites `Services/Ai/Handlers/Dataverse/DataverseUserClient.cs`, moved by an earlier task. Historical/doc only | #1555 author | [#1555](https://github.com/spaarke-dev/spaarke/pull/1555) |
| DI-52 | **uac-r2 is fixing it (2026-10-10, branch `fix/uac-r2-1575-scheduler-refresh-tick`: keep an unchanged definition's next fire across refresh).** `Spaarke.Scheduling/ScheduledJobHost.RefreshDefinitionsAsync` (~590) resets every job's next fire to `GetNextOccurrence(now)`, which excludes now, so the tick due at the hourly refresh minute is dropped. Live: refresh 01:28:00Z skipped both secure-child jobs; 42 of 61 even-minute refreshes over 3 days had no share run. The 2-minute secure-sync bound becomes ~4 min about hourly (039 gate's first revoke check failed on it; re-run passed) | Task 039 live gate | [#1575](https://github.com/spaarke-dev/spaarke/issues/1575) |
| DI-53 | **Resolved by #1602 + D-117; the 074 recall gate passed (run 4, 89.1%). Originally: blocked the gate; the Action belongs to email-communication-intelligence.** In spaarkedev1 the `triage-email` Action's `sprk_systemprompt` has all 9 `instruction.constraints` replaced by `{"Length": N}`, a PowerShell `ConvertTo-Json` artefact (row modified 2026-09-29). As a result `PromptSchemaRenderer` falls back to flat text on EVERY triage (App Insights: 18 runs / 18 fallbacks, 2026-09-29 → 2026-10-08). The 9 constraints and the task-072 `## Allowed values` tie-breaker guidance never reach the model. The repo mirror `infra/dataverse/actions/triage-email.action.json` is intact. Fix: restore the row from the mirror, read it back, confirm `PromptSchema` deserializes, re-measure 074. **Update 2026-10-10:** the owner repaired the row; it STILL falls back, because `examples[*].input` are objects and JPS/`ExampleEntry.Input` require strings. They have been objects since task 022 (`71ac39087`), so the Action has never rendered on the JPS path. A render with stringified inputs passes (no fallback, guidance present). Next: re-author the 4 inputs as strings (owner). **Resolved 2026-10-10:** mirror PR [#1602](https://github.com/spaarke-dev/spaarke/pull/1602) (to master) + dev row written 15:12:08Z (read back, only the 4 inputs changed); render verified on the JPS path with the guidance present. Run 2 still fails at 34.5%, for a design reason (notes §8.4), not this defect | Task 074 live run | [#1584](https://github.com/spaarke-dev/spaarke/issues/1584) |
| DI-54 | `DecisionRecordWriter.cs` carries a copy of `SignalWriter`'s private access-denied (0x80040299) classifier, made while lane 037 was editing SignalWriter. Consolidate into one shared helper once #1600 and #1603 are both merged | #1600 author | [#1600](https://github.com/spaarke-dev/spaarke/pull/1600) |
| DI-56 | **uac-r2 is fixing it in the core (2026-10-10, round 90, branch `fix/uac-r2-pair-appendto`: pair target AppendTo-checked as the caller always; uniform 404; mismatched pair refused; covers child-records, dataverse.create_record, re-file). 046 had a route-level 400 for a pair no typed lookup names; it is removed (046 round 4), the core is the single rule.** **Security (uac-r2's core):** `OwnedChildWrite.cs:309-331` AppendTo-checks a record named only by the ADR-024 regarding pair ONLY when it is secure (a missing or ordinary target is not checked), so a create that is refused vs accepted tells the caller whether a record id exists and is secure. Pre-existing on `dataverse.create_record` (`DataverseCreateRecordHandler.cs:339-349`). Task 046 closes it on the new work-assignment route (pair id must also be a typed lookup); the core fix is uac-r2's call (told 2026-10-10) | Task 046 review | #1355 (uac-r2) |
| DI-57 | No regression test deserializes and renders every JPS `infra/dataverse/actions/*.action.json` (17 files) and asserts no flat-text fallback. This is how the object-valued `examples[*].input` defect in TRIAGE-EMAIL went unnoticed from July: `PromptSchemaRenderer` logged "Failed to parse JPS schema; falling back to flat text rendering" on every run and nothing failed. Add an offline test (OpenAI mocked) over the mirror directory. Deferred per D-106 | Task 074 review | [#1622](https://github.com/spaarke-dev/spaarke/issues/1622) |
| DI-58 | **Known limit.** When the association provenance JSON exceeds 10,000 characters, `IncomingAssociationResolver.SerializeProvenance` (`:741-760`, `ProvenanceMaxLength = 10000`) falls back to a compact document with `Signals = []`, so `PersistedClassificationSignalReader` finds no classification signal and email triage never runs for that communication. The 074 harness does not exercise it (short synthetic provenance). Decide whether the compact fallback should keep the classification signal. Deferred per D-106 | Task 074 review | [#1624](https://github.com/spaarke-dev/spaarke/issues/1624) |
| DI-59 | **Known limit.** POL-COMMIT-BUDGET (`notes/004-seed-policy-rows.md`) requires `sprk_communication.sprk_regardingmatter` to be set, `sprk_reviewoutcome <> Dismiss` and no recent budget revision. A correctly classified fee/scope email with no regarding matter never fires the policy, so end-to-end yield can be below the classifier recall 074 measures (89.1%). Not measured by 074; measure on real traffic. Deferred per D-106 | Task 074 review | [#1625](https://github.com/spaarke-dev/spaarke/issues/1625) |
| DI-60 | Create wizards (Matter/Project/Event/Invoice/Work Assignment) fail for ordinary users (Spaarke Basic + Core User) whose business unit names an AI search index: the BU cascade binds `sprk_AI_Search_Index`, and those roles hold Read but not AppendTo on `sprk_aisearchindex` (live 403 `0x80040220`, spaarkedev1 2026-10-10). Fix is a role privilege (owner/uac-r2) or dropping the client bind | Task 046 live proof | [#1607](https://github.com/spaarke-dev/spaarke/issues/1607) |
| DI-61 | uac-r2 G5 core: `OwnedChildWrite.ServerOwnedColumns` does not cover a root's `sprk_containerid` / `sprk_securitybu`, so `dataverse.create_record` can carry a caller-chosen container on a work-assignment/project create (046's route refuses them); a missing AppendTo PRIVILEGE on a user-owned lookup target answers "not found" | Task 046 | [#1608](https://github.com/spaarke-dev/spaarke/issues/1608) |
| DI-62 | The nightly re-evaluation (031) evaluates only UNSCOPED enabled policies: a policy with `sprk_tenant` or `sprk_matter` set needs a scope the nightly pass does not have, so it is counted (`scopedNotEvaluated`), logged at Warning every run and makes the run not-successful (health check not Healthy), never evaluated. None exist in dev. Decide whether a matter-scoped policy evaluates with `subjectId` = that matter (subject `sprk_matter` only) or is refused at save | Task 031 | [#1647](https://github.com/spaarke-dev/spaarke/issues/1647) (found in #1626) |
| DI-63 | `sprk_communication` has no `sprk_recordtype_ref` catalog row (live, 2026-10-10), so a Signal whose subject is a communication gets an empty `sprk_regardingrecordname` and no `sprk_regardingrecordnumber` (D-36: names come from the catalog row). Catalog data, not code: add the row (display `sprk_subject` or `sprk_name`) | Task 031 | [#1648](https://github.com/spaarke-dev/spaarke/issues/1648) (found in #1626) |
| DI-65 | A `sprk_budgetrevision` created outside the BFF raises no Signal trigger. The trigger is queued only by the decision commit route after a revise-budget decision (task 043, `DecisionCommitFollowUps`; moved there from `ReviseBudgetExecutor` in 032's review round); hand-seeded revisions (MVP) and Create by the Ontology Administrator role in Dataverse have no event (plugins forbidden, ADR-002; a Dataverse service endpoint needs owner approval), so such a Work Item keeps asserting no revision until the nightly pass (up to 24 h). Owner decision: accept nightly-only for hand-made revisions, approve a service endpoint to a BFF route, or route Admin creates through a BFF route | Task 032 (POML escalation trigger, partly) | [#1658](https://github.com/spaarke-dev/spaarke/issues/1658) (found in 032) |
| DI-66 | The association-confirmed trigger (D-48) is exposed (`SignalEvaluationTrigger.EnqueueAsync(AssociationConfirmed, ...)`) but no filing path calls it: the call sites belong to email-communication-intelligence / uac-r2 (candidates: `PATCH /api/communications/{id}/filing` after 204; `IncomingAssociationResolver` auto-file). The email owner must accept the call (POML escalation: no polling substitute). Until then a classified-then-filed email waits for the nightly pass | Task 032 (D-48) | [#1659](https://github.com/spaarke-dev/spaarke/issues/1659) (found in 032) |
| DI-67 | **Owner decision (uac-r2 review K1 of PR #1654).** Suppression is counted and stamped per (policy, core record) (D-11/D-34). Dismissals of Secure-team-owned Signals under a NON-secure core record (a secure subject filed under a readable matter) stamp `sprk_suppresseduntil` onto the readable Signals of the same pair, so a user who can read one of them may infer hidden dismissals from the stamp on their own row. The count ROUTE is fixed in #1654 (it counts only what the caller can read); the stamp follows from the grain definition. Decide: Secure-team-owned Signals form their own grain, or accepted | Task 034 (uac-r2 review) | [#1661](https://github.com/spaarke-dev/spaarke/issues/1661) |
| DI-68 | **RESOLVED: fixed in #1664** (entry added, live seam passes 22/22; close #1662 when the PR merges). `PredicateCompiler.DateOnlyColumns` lacked `sprk_workassignment.sprk_respondedon` (Date Only live, added with 047), so the live seam `SignalPredicateTests.DateOnlyColumns_MatchTheLiveSchema_InBothDirections` fails on the project branch (22 live vs 21 listed). No shipped rule reads the column, so nothing is wrong at run time; add the entry when a rule needs it (the main session renumbers on merge) | Task 025 (live seam run) | [#1662](https://github.com/spaarke-dev/spaarke/issues/1662) (found in task 025) |
| DI-69 | Matter finance roll-ups can be stale or inconsistent: in dev `REAL-2026-123456.02` has spend 250000, budget 150000 and `sprk_budgetutilizationpercent` 1.25 (the service computes 166.67), and only 3 matters hold any roll-up. A Threshold policy (025) fires on whatever the roll-up holds, so a stale roll-up gives a wrong or missing Signal; the rule type cannot detect it. Related (K2): when a compared column becomes null (a roll-up cleared or recalculated to nothing), a null never satisfies the comparison, so the open Signal closes as ConditionCleared. Owner to decide whether roll-up freshness needs a guard before spend policies are enabled for a customer | Task 025 (live read) | [#1663](https://github.com/spaarke-dev/spaarke/issues/1663) (found in task 025) |
| DI-71 | A freshly provisioned customer environment has no worklist grid configuration row: `DataverseWebApiDataGridSeeder.cs` (`src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/`) seeds only the reconciliation rows, not the worklist row (id `00000000-0000-4000-8000-000000005010`, `config/worklist.gridconfiguration.json`, task 050), which the Signal read route (038) reads. Dev-only is in MVP scope; add the row to the seeder (reading the same JSON file) before any customer environment gets the ontology | Task 050 | [#1836](https://github.com/spaarke-dev/spaarke/issues/1836) |
| DI-72 | Task 050 acceptance 1-3 and 8 are proven on the schema, not on rows: `sprk_signal` was empty on spaarkedev1 and no dev write was approved, so nothing yet shows the five worklist queries select the right Signals (a wrong operator or a lost `statecode`/status condition keeps every test green). Needs an opt-in seam over `zz-050-` Signals (Open+matter, Acknowledged, Resolved today and 10 days ago, suppressed future stamp, lapsed stamp, project core, no core) that asserts exact membership per query and deletes the rows after | Task 050 review (F4) | [#1843](https://github.com/spaarke-dev/spaarke/issues/1843) |
| DI-73 | Provisioning check: every business-unit default team holds Read on `sprk_signal`, including BUs created later (uac-r2 suggestion on PR #1834). A team without it makes every Signal create and re-own for that BU fail with `0x80040299`. Owner Q26 (2026-10-13) assigned Spaarke Basic User to the Dev 1 and Test 1 default teams; the recurring check and new BUs remain | 143 follow-up (PR for K1/K2) | [#1845](https://github.com/spaarke-dev/spaarke/issues/1845) |
| DI-74 | The event trigger redelivers DETERMINISTIC skipped/owner refusals (`IsSkipped`, the re-own default branch, `RefusedHits`) until dead-letter; K1 made only privilege refusals (`0x80040299` / `0x80040220`) non-retryable. Also records the K1 limit: `IsDataverseAccessDenied` falls back to message substrings after the typed fault code, so a transient fault whose message contains one of those phrases would be completed, not redelivered (the nightly pass is the backstop). Stamp (suppression) failures are out of K1 scope: they are `PolicyFailures` that mix partition reads and counts with writes, and a stamp only updates `sprk_suppresseduntil` on an existing row, which cannot hit the owner-Read check (0x80040299); a 0x80040220 stamp refusal still retries, as does a denial wrapped in a writer escalation | 143 follow-up (adversarial review) | [#1846](https://github.com/spaarke-dev/spaarke/issues/1846) |
| DI-75 | The decision plan's `hint` for the `budget` parameter of `revise-budget` is developer text (`DecisionActionCatalog.cs` ~156: "Pre-selected when the matter has one budget; the user picks one when it has several (D-18)"), and the decision wizard shows it to users under the field. Rewrite as user wording without the decision id | Task 058 | [#1848](https://github.com/spaarke-dev/spaarke/issues/1848) |
| DI-76 | `sprk_steps` on a Decision Record (task 043) stores Lookup/Person parameter values as GUIDs only, so the wizard's read-only replay of a decided item can show only "(selected record)" for the budget, contact or person. Store the display name alongside the id at commit time, or resolve names on replay | Task 058 | [#1849](https://github.com/spaarke-dev/spaarke/issues/1849) |
| DI-77 | Found by task 061's live proof (2026-10-14): the active `sprk_recordtype_ref` row `e8e1608c-781e-f111-88b3-7ced8d1dc988` for `sprk_workassignment` has `sprk_recorddisplaynamefield` = `sprk_workassignmentname`, a column the entity does not have (its name column is `sprk_name`). `SignalEvaluator.ReadCatalogFieldsAsync` adds that column to the subject query, so Dataverse refuses it (`entity doesn't contain attribute with Name = 'sprk_workassignmentname'`) and `POL-WA-RESPONSE` (`00000000-0000-4000-8000-000000006103`, applied Off) would fail every night once enabled. A one-row data update (`sprk_recorddisplaynamefield` -> `sprk_name`) on shared catalog configuration, outside task 061's approved writes, so reported not edited; check the seeding path for other environments too. Repro and proof: `DoLanePolicySeamTests.TheLiveCatalogRow_ForWorkAssignment_NamesColumnsThatExistOnTheEntity` (red until fixed). Task 052's note line 37 lists the same wrong name. |
| DI-78 | **Closed 2026-10-14 as not a defect (premise corrected by the uac-r2 review of #1874, verified in code).** `sprk_decisionrecord.sprk_factsnapshot` is `{facts, decidedBy.role, because}`. `facts` is each resolved Signal's own `sprk_factsnapshot` (`DecisionCommitService.FactValues`, `DecisionRecordWriter.cs:963`), and a Signal's fact snapshot holds only the subject's `when`/threshold columns, the derived value and the rule's literals (`SignalEvaluator.cs:285-299`). It never holds evidence `text`/`source`, so there is no leak. The wizard's `factSnapshot` is session state, not persisted. Evidence lives only in `sprk_signal.sprk_evidencerefs` (redacted by 145); its audit history is DI-81 | Task 145 (review F1) | [#1871](https://github.com/spaarke-dev/spaarke/issues/1871) (closed) |
| DI-79 | `SignalWriter` writes no `sprk_regarding{core}` stamp at create; the Decision Record writer does (`CoreAncestorResolver.StampAsync`, C2). A Signal filed under an intermediate has no stamp until task 144's job writes it, which waits for the main session to release the report-only hold (D-138). Fix: the same C2 step in `SignalWriter`'s create, from the SUBJECT (144 K1) | Task 145 (K-145-2; found in 144) | [#1872](https://github.com/spaarke-dev/spaarke/issues/1872) |
| DI-80 | **Read side RESOLVED by task 151 (owner D-142, 2026-10-15): the worklist route withholds a witness's detail from a caller who cannot read it; the stored-value residual is DI-88 (#1900).** Signal evidence keeps an ordinary witness's subject and sender on an ordinary Signal whatever business unit owns each (Ordinary == Ordinary in `KeepsDetail`), so an A-team matter Signal can quote a B-unit communication A cannot read. Outside D-123 (secure families); pre-existing. Decide whether to require the witness to be readable by the Signal's owning team (coordinate with uac-r2) | Task 145 (adversarial review pass 1, known limit) | [#1873](https://github.com/spaarke-dev/spaarke/issues/1873) |
| DI-81 | **Owner decision (schema change).** Column audit keeps the value of `sprk_signal.sprk_evidencerefs` from before task 145's redaction, so a secure witness's subject and sender stay in audit history. Live, spaarkedev1, 2026-10-14: org audit is on; `sprk_signal.sprk_evidencerefs` and `sprk_decisionrecord.sprk_factsnapshot` are column-audited; `prvReadRecordAuditHistory` is held by none of Spaarke Basic User, Spaarke Core User, Spaarke Console User or Basic User (admin-class roles only), so this is a known limit, not a defect. Decide: turn off audit on both columns, and whether to purge existing audit rows on redacted Signals. The guard `SpaarkeRoleAuditReadGuardTests` (ArchTests) now fails if a source-controlled Spaarke role grants `prvReadRecordAuditHistory`/`prvReadAuditSummary` | Task 145 (adversarial pass 2, reclassified K) | [#1879](https://github.com/spaarke-dev/spaarke/issues/1879) |
| DI-84 | The communications gate writes no Decision Record for a communication filed under no record: the owner resolver keeps the creator (E1, owner round 10 item 8) and the writer refuses a non-team owner, so the BU default team never sees a decision about a private communication. **Owner decided 2026-10-18 (D-169):** the DR is visible to the communication's internal sharees; task 042b builds it (re-own via `SecureChildReconciler.AfterRefileAsync`). Three re-file writers that skip that hook are UAC's [#2091](https://github.com/spaarke-dev/spaarke/issues/2091) | Task 042 | [#1876](https://github.com/spaarke-dev/spaarke/issues/1876) |
| DI-85 | The D-37 core pick exists in `SignalWriter.PickStampAsync` and `DecisionRecordWriter.ResolveGateCoreAsync`; a tie refuses in the first and is recorded without a core pair in the second. Extract one pick with the tie behaviour passed in | Task 042 | [#1877](https://github.com/spaarke-dev/spaarke/issues/1877) |
| DI-82 | `SignalEvaluator.AssigneeColumnBySubject` names `sprk_assignedto` as a work assignment's individual, while D-129 and `OwnedChildWrite.ForPersonColumns` name `sprk_assignedtointernal`. The worklist route (038) follows D-129, so where the two columns differ the evaluator's assignee (and its "today") and the worklist's "mine" disagree. Confirm with the owner, then point the evaluator at `ForPersonColumns` and pin the two maps together in a test | Task 038 | [#1881](https://github.com/spaarke-dev/spaarke/issues/1881) |
| DI-83 | Task 050 note #8 assumed the worklist FetchXML's OUTER link to `sprk_policy` degrades gracefully without policy Read. Live, Dataverse refuses the whole query (0x80040220). A Basic + Core user without Console User (`d6f8f439-40bf-f111-a05b-3833c5e9614d`) reads `sprk_signal` but not `sprk_policy`, so the route returns an empty worklist (fails closed, but hides all of their work). Fix: Read on `sprk_policy` for the role that reads Signals (standing approval covers Basic/Core Read), or drop the link and read policy columns app-only for the rows already admitted | Task 038 (live seam) | [#1882](https://github.com/spaarke-dev/spaarke/issues/1882) |
| DI-86 | `SignalCoreRecordAccess` (036, the per-Signal routes) checks only the core record for Do Signals and admits any subject reader for no-core Signals. The worklist (038) also requires Do-lane "mine" and lists no-core Signals only in Do and only if they are the caller's. A same-BU colleague with a Signal id can open another person's Do-item plan by id. The owner decides whether the per-Signal routes take 038's rule (one shared helper) | Task 038 review (outside diff) | [#1883](https://github.com/spaarke-dev/spaarke/issues/1883) |
| DI-87 | **RESOLVED in task 038's PR (fold-in done after #1874 merged; close #1890 on merge).** Task 038's read-time witness rule (`SignalSuppressionService.WitnessDetailShownOnReadAsync`) carries private copies of task 145's `KeepsDetail` / `WitnessOf` (`WitnessDetailWithinFamily` / `WitnessOnRead`) because #1874 was unmerged when 038's PR opened. Once both are on the project branch, delete the copies and call 145's helpers, keeping 038's single `PartitionsAsync` call (one walker run) | Task 038 (main-session direction) | [#1890](https://github.com/spaarke-dev/spaarke/issues/1890) |
| DI-88 | **Known limit of task 151 (D-142 write-time residual; owner decision).** Task 151 withholds a witness's subject and sender on the worklist route (the only BFF route that returns evidence) unless the caller's own batched read returns the witness. The STORED `sprk_signal.sprk_evidencerefs` (written at create; redacted by the job only for the D-123 secure wall) still holds detail of a witness in another business unit's ordinary matter, or unfiled and privately owned. Any user with Read on the Signal can read the column directly from Dataverse (`sprk_Signal/Entity.xml:719-731`: not field-secured; no repo form or view shows it). No write-time rule built on existing ownership primitives matches "readable by the reader" (POML write-time constraint), so 145's rule is unchanged. Options: (1, recommended) store no detail and read it at read time as the caller; (2) field security on the column (owner + uac-r2); (3) accept | Task 151 | [#1900](https://github.com/spaarke-dev/spaarke/issues/1900) |
| DI-89 | **Found closing task 151's review (K-d); latent, not live.** `SignalReadService` returns a Decide row's `subjectName` from stored `sprk_regardingrecordname` with no check that the caller reads the subject. `ReadSubjectsAsync` reads Decide subjects as the caller only for `HighPriorityTables` and cataloged types. Live check on spaarkedev1 (2026-10-15): no `sprk_policy` has subject type Communication (5 policies: Event, Work Assignment, To Do, Matter), and `sprk_communication` has no catalog row (DI-63), so a communication-subject Signal stores an empty name. A communication's primary name `sprk_name` is `Email: <sprk_subject>`, so the exposure becomes real when the DI-63 row is added and such a policy fires. Not a one-line fix (new batched caller read of every Decide subject table, plus a D-15 decision). Options: (1, recommended) read Decide subjects as the caller and null the name when not returned, together with the DI-63 row; (2) gate DI-63 on (1); (3) accept per D-15 | Task 151 review | [#1913](https://github.com/spaarke-dev/spaarke/issues/1913) |
| DI-90 | **Found in task 152 review (K1).** After a Do subject is reassigned, its open Signal keeps the previous person's `sprk_suppresseduntil` until the nightly pass re-derives the holder (no trigger on person-column change). Fix: scoped `ApplyAsync` on reassign; decide on out-of-band edits | Task 152 review | [#1947](https://github.com/spaarke-dev/spaarke/issues/1947) |
| DI-91 | **Found by task 152/149 agents.** The lint-staged pre-commit hook takes its own `git stash` backup; the stash stack is shared across worktrees (root CLAUDE.md §16). Fix: `--no-stash`. Not ontology code | Task 152 | [#1948](https://github.com/spaarke-dev/spaarke/issues/1948) |
| DI-92 | **Found in task 059.** `DecisionWizard.test.tsx` "Escape and the backdrop never close" fails when the whole DecisionWizard folder runs under jest (re-opened nested Discard dialog focus trap), passes alone. Same on the untouched 058 worktree. Fix: reset/unmount between the two openings | Task 059 | [#1961](https://github.com/spaarke-dev/spaarke/issues/1961) |
| DI-93 | **Found in task 146 review.** Task 146 K-1: during the re-own window a Signal counted in the ordinary suppression partition. Most likely the probe's `sprk_dedupekey` did not name the subject, so the walk ran from the Signal only (`SecureChildShareSynchronizer.cs:1700-1702` stops at an ordinary-owned intermediate child). The comment at `SignalSuppressionService.cs:152-156` overstates; an unparseable key drops the subject silently. Needs: a unit test, an intended-behaviour decision, and a writer-made live re-run | Task 146 | [#1976](https://github.com/spaarke-dev/spaarke/issues/1976) |
| DI-94 | **Found in task 146 review.** Task 146 items 9, 2 and 5 ran with every test user in BU1, so the D-134/D-135 assignee-BU ownership was not distinguished from the To Do's own team. Needs: a cross-BU assignee re-run plus a no-systemuser control | Task 146 | [#1977](https://github.com/spaarke-dev/spaarke/issues/1977) |
| DI-95 | **Found in task 146 review.** Task 146 K-3: one batch of user-B reads was 403 at 20:56:51Z and then 200 from 20:57:16Z, unexplained. K-2's re-own time is unmeasured as a result | Task 146 | [#1978](https://github.com/spaarke-dev/spaarke/issues/1978) |
| DI-96 | **Found in task 146 review.** Task 146 item 8 (root flip) was NOT RUN on the product route (`provision-project` make-secure / `unsecure-project`), only as an admin patch; on dev the children stayed BU-owned for more than 420 s | Task 146 | [#1979](https://github.com/spaarke-dev/spaarke/issues/1979) |
| DI-97 | **Found in task 146 review.** A new Decision Record is unreadable (403) to the committer for up to 92 s, until the share mirror runs. No Console path re-reads it today; this becomes visible with #1959 item 2 (task 045) | Task 146 | [#1980](https://github.com/spaarke-dev/spaarke/issues/1980) |
| DI-98 | **Found in task 146 review.** Task 146 coverage gaps: items 4-7 not re-run on build `e276357a7`; item 7 sharee-of-X-only leg; item 11 {X, Y}; non-dismissal Decision Record forms; proof that no thread was auto-created | Task 146 | [#1981](https://github.com/spaarke-dev/spaarke/issues/1981) |
| DI-99 | **Found in task 154 review.** TodoDetail's Complete (`TodoDetail.tsx:675-707`) completes an inquiry-outcome To Do with no disposition; 154's guard covers only the worklist wizard. No server owner of the invariant (no plugins). Needs: decide the owner (TodoDetail shows the picker, or a BFF completion route) | Task 154 review | [#1984](https://github.com/spaarke-dev/spaarke/issues/1984) |
| DI-100 | **Found in task 154 review (pre-existing, 071).** `TodoIdFor` is predictable, so a user with Create on `sprk_todo` can pre-create the outcome To Do; `InquiryReplyTodoCreator` treats the duplicate as already existing. Fix: check the existing row's `createdby` on duplicate, meter and alert | Task 154 review | [#1985](https://github.com/spaarke-dev/spaarke/issues/1985) |
| DI-101 | **Found in task 155 review.** The disposition POST (`InquiryDispositionService.cs:186-213`) completes the To Do but never closes its Do-lane Signal; it closes only at the nightly `SignalReevaluationJob`. Fix: enqueue a re-evaluation of the subject via the D-12 event-hook path. 155 shows an honest stopgap notice | Task 155 review | [#1991](https://github.com/spaarke-dev/spaarke/issues/1991) |
| DI-102 | **Found in task 155 review.** The picker opens only from the To Do's own row; paging to it inside the wizard shows no picker (fails safe: Mark complete is refused), and Start on a lane whose first item is an inquiry To Do opens only the picker | Task 155 review | [#1992](https://github.com/spaarke-dev/spaarke/issues/1992) |
| DI-103 | **Found in task 156 review.** The dev Worklist row is created by a one-off seed; `scripts/system-layouts.json` (used by `Deploy-SystemWorkspaceLayouts.ps1` and the provisioning seeder) has no Worklist, Reconciliation or Matters entry. Shipping it to every customer is an owner scope decision | Task 156 review | [#2006](https://github.com/spaarke-dev/spaarke/issues/2006) |
| DI-104 | **Found in task 045 review.** Signal-first `set=decided` shows only the latest DR per Signal (`sprk_signal.sprk_decisionrecord` is overwritten) and no D-139 gate DRs | Task 045 review | [#2015](https://github.com/spaarke-dev/spaarke/issues/2015) |
| DI-105 | **Found in task 049 review.** `Roles/Spaarke Ontology Service.xml` grants Read on `sprk_invoicelineitem`; the live root role does not. Next import would add an unreviewed grant | Task 049 review | [#2023](https://github.com/spaarke-dev/spaarke/issues/2023) |
| DI-106 | **Found in task 062 re-check.** `IsAllowed` strategy 1 matches allow-list entries by substring both ways; category names in the allow list keep spans like "Ed", "Chan", "Matters Group" | Task 062 re-check | [#2030](https://github.com/spaarke-dev/spaarke/issues/2030) |
| DI-107 | **Found in the ebilling 026 review (2026-10-16).** Spaarke Ontology Service grants no AppendTo on the core tables its Signal/DR lookups target; the writer gets it only via the root team 'Spaarke' Basic User role. Grant AppendTo on every map target + an ArchTest (role change: owner) | ebilling 026 review |
| DI-108 | **Deferred scope (owner, 2026-10-17, D-157).** Task 073, memo as source #2. Five decisions (trigger, storage columns, second policy row, coverage, recall set), with recommendations in the issue | Task 073 escalation | [#2051](https://github.com/spaarke-dev/spaarke/issues/2051) |
| DI-109 | **Found in the task 064 review (PR #2055).** The card still opens the Briefing row by id; valid until DI-110 because it is also the revert target | Task 064 review | [#2058](https://github.com/spaarke-dev/spaarke/issues/2058) |
| DI-110 | **Found in the task 064 review (PR #2055).** Section and row kept only as the one-release revert path; `briefingCutoverLayouts.test.ts` guards them | Task 064 review | [#2057](https://github.com/spaarke-dev/spaarke/issues/2057) |
| DI-111 | **Found in the task 064 review (PR #2055).** Needs its own design (where Know surfaces); off the R1 critical path (D-106); must land before or with DI-110 | Task 064 review | [#2059](https://github.com/spaarke-dev/spaarke/issues/2059) |
| DI-112 | **Found in the task 102 review (PR #2066).** BFF gap from 101; the wizard warns on a scoped rule's confirmation. All dev rules are unscoped | Task 102 review | [#2069](https://github.com/spaarke-dev/spaarke/issues/2069) |
| DI-113 | **Found in the task 102 review (PR #2066).** Works today; a lane rename would silently drop a Decide rule's quiet window on New version | Task 102 review | [#2070](https://github.com/spaarke-dev/spaarke/issues/2070) |
| DI-114 | **Found in the ebilling 015 review (2026-10-17); pre-existing.** No parent is near 5,000 invoices | ebilling 015 review | [#2082](https://github.com/spaarke-dev/spaarke/issues/2082) |
| DI-115 | **Found by uac-r2 in the 102b round-4 re-check.** **Owner ADOPTED the lineage entry 2026-10-18 (D-168, relayed by uac-r2); UAC built it: #2102 merged to master `947d98e31` 2026-10-19 after two ontology adversarial passes and two re-checks. CLOSED.** Live on dev after the next R3 BFF deploy (BFF before/with Console) and uac-r2's SRO Read apply. Interim: Secure/Restricted matters refused at authoring. Dev has no matter-scoped rule | 102b review (uac-r2) | [#2084](https://github.com/spaarke-dev/spaarke/issues/2084) |
| DI-116 | **Found in the 102b round-4 re-check.** No environment is near the bound, and the failure is loud | 102b review | [#2085](https://github.com/spaarke-dev/spaarke/issues/2085) |
| DI-117 | **Found in the 042b adversarial review (pass 1).** No BFF path revokes shares on an unfiled communication today; only a model-driven-app Unshare. Internal users only | 042b review | [#2092](https://github.com/spaarke-dev/spaarke/issues/2092) |
| DI-118 | **Found in the 042b adversarial review (pass 2).** Owner question whether a DR (a point-in-time decision) should follow a later re-file; Secure moves are handled by UAC | 042b review | [#2093](https://github.com/spaarke-dev/spaarke/issues/2093) |
| DI-119 | **Found in the uac-r2 review of 042c (#2113).** Pre-existing; the record is under-shared, never over-shared; a Secure move is covered by the reconciler. Fix: an after-owner-change hook in the routing writer, or extend the recent-changes pass to re-mirror; owner (UAC or ontology) picked when scheduled | #2113 review | [#2114](https://github.com/spaarke-dev/spaarke/issues/2114) |
| DI-120 | **Found in the owner review of ebilling's D-170 sweep (`07a2f67b3`), confirmed by ebilling.** Pre-existing; Duplicate only (no other billing type quotes a record outside its subject family). Options: (a) re-check on Secure transition and redact/close, (b) re-check on read in SignalReadService, (c) accept as known limit; owner decides, owner (ebilling or ontology) picked when scheduled | D-170 review | [#2118](https://github.com/spaarke-dev/spaarke/issues/2118) |
| DI-121 | **Filed per D-175(3) (owner, 2026-10-21) and D-177.** Not a defect: two mechanisms limit a rule to one record on purpose in R1. Ontology's `sprk_policy.sprk_matter` (102b; D-165/D-167/D-168): a whole Policy, matter only, deleted with the matter. ebilling's Procedure assignments plus record-scoped `sprk_ruleset` (EB-D-148): waive, pin or change a shared rule on any core record; unlinked, then retired by a sweep. Options: (A) keep both and guard the boundary, (B) ontology adopts Procedures, (C) a shared generalised policy scope, (D) share the primitives; owner decides after R1. Two boundary guards (billing never writes `sprk_policy.sprk_matter`; no Ontology-domain policy in a record-scoped set) are part of every option | D-175 / EB-D-148 review | [#2219](https://github.com/spaarke-dev/spaarke/issues/2219) |
| DI-122 | **Found in UAT round 1 (owner, 2026-10-22), task 114's Create Work Assignment wizard on a matter.** `FieldMappingEndpoints.cs:414` `MapFieldTypeToString` knows only 0..6, while the `sprk_targetfieldtype` option set is 100000000..100000007. On dev 24 of the 25 active rules store the legacy 0/1 and 1 stores 100000001, so that rule reads as Text. The client then selects the plain lookup name (400) and its single `$select` voids every Copy/Concat/Template rule in the profile. The warning prints `[object Object]` (`FieldMappingService.ts:381`). Not from the wizard migration. Field-mapping's code; reported to their session the same day. Full evidence and proposed fix: #2281. |
| DI-123 | **Found in the task 162 adversarial review (PR #2286, 2026-10-23); pre-existing.** `src/solutions/DocumentUploadWizard/src/services/uploadOrchestrator.ts:659` passes `relationshipSchemaName: "sprk_invoice_document"`; the live relationship is `sprk_document_Invoice_n1`. The NavMap call fails and logs a warning, then the hard-coded `sprk_Invoice` fallback binds correctly. Fix: one string, a test, and a deploy of the DocumentUploadWizard solution. Issue #2291 has the pickup context. |
| DI-124 | **Found by task 164 (PR #2299, 2026-10-23).** `Deploy-Release.ps1`, the H12b seeder and no workflow apply the Do-lane and know-promotion policies (`Apply-DoLanePolicies.ps1`); a customer environment has no policy rows, or older ones, until an operator runs the script. Fix: a phase shaped like 164's Phase 2b (`Invoke-OntologyConfigPhase` is the model), probably not blocking later phases. Issue #2300 has the pickup context. |
| DI-125 | **Found by the task 163 review (PR #2298, K2, 2026-10-23).** `InternalPlaneDocumentNarrowing.cs:202`, `RetrievalAccessTrim.cs:321` and `SignalReadService.cs:800` each decide "external or unknown caller" the same way, with different fault mappings by design. A change to what counts as external must be made three times and nothing fails if one is missed. Fix: a Services-layer `Internal/External/Unknown/Fault` classifier each caller maps its own way, or a source-scan ArchTest keeping the bodies in step. Coordinate with uac-r2. Issue #2302 has the pickup context. |
| DI-126 | **Found in the review of ebilling task 122 (#2235, 2026-10-23); raised by ebilling as an FYI.** `SignalWriter.cs:1529-1531` stores `sprk_sentence`, `sprk_factsnapshot` and `sprk_evidencerefs` as written. `EarlierInvoiceReadability` (157) withholds a Duplicate's earlier-invoice detail only on the BFF read route. Basic User's Basic-depth `prvReadsprk_Signal` (D-33(b)) lets any member of the matter's owning team read the stored text natively. Wider than DI-120 (not Secure-only). Options: (A) store only the earlier id and render at read, (B) remove native Read (FR-24), (C) accept, (D) field-secure the detail columns to the BFF-Managed Field Writers profile (uac-r2; `sprk_sentence` too, since it quotes the number); owner decides. Issue #2310 has the pickup context. **Owner decision 2026-10-26: option C, accept as a known limit** (EB-D-152; confirmed in this session). A matter-team member reading a Duplicate Signal natively can see the earlier invoice's tracking number and line; the BFF route still withholds it (157, D-176). |
| DI-127 | **Found during task 162 (UAT round 1); owner decision D-188, 2026-10-23.** `DocumentLinkFieldMap.cs:33-49` (`SupersededBy`, `IsLegacy`) marks `sprk_matter`, `sprk_project`, `sprk_invoice` and `sprk_workassignment` legacy. On dev, 173 of 614 documents use those columns, and the four `sprk_related*` columns hold 1 row in total; parent Documents subgrids bind to the unprefixed relationships. Fix: invert or remove the map and its remarks; then either document the `related` columns as unused or retire them (schema removal needs the owner). Issue #2315 has the pickup context. |
| DI-128 | **Found reviewing ebilling's `Set-ChildRecordCreatorPersonSchema.ps1` after-notice, 2026-10-27.** `OntologyAdminAuthoringService` does not stamp `sprk_createdbyperson` (unlike the Signal, Decision Record and budget-revision writers, D-135). The ontology writer has no field permission on the two policy tables. Fix: stamp the calling systemuser on create, through an identity allowed to write the secured column. A change to the ontology field profile needs a uac-r2 review, owner approval and an ebilling `-Verify` update. Issue #2336 has the pickup context. |
| DI-129 | **Found checking ontology code against UAC round 130's build-later rules (owner, 2026-10-28, #2362).** `SignalSuppressionService.cs:285-286` compares the owner with the single Secure owner team id (resolved through uac-r2, not hard-coded). Rule 3 wants one shared predicate keyed on the Secure Record BU; `TodoAssigneeOwnerReconciliationJob.cs:855-881` already does that. The shared predicate (uac-r2, 2026-10-28, on master): `SecureRecordOwnerTeam.IsInSecureBusinessUnit` (`SecureRecordOwnerTeam.cs:287`) plus `ResolveSecureBusinessUnitAsync` (now `SecureChildShareSynchronizer.cs:1293`; moving to `SecureRecordOwnerTeam` in 194b). Select `owningbusinessunit`; `null` = undetermined (fail closed). Switch the job's local BU check to the same pair when it is next touched. Must-fire and must-not-fire tests. Issue #2364 has the pickup context. |
| DI-130 | **Found in the owner's UAT round 1 re-check, check 5 (2026-10-28), as testuser1 / Spaarke Core User.** `CreateProjectWizard/projectService.ts:282-388` creates `sprk_project` directly as the user and binds contact, `sprk_organization` and `sprk_aisearchindex`. On Core User's root role (`75e1b627-…`), `prvAppendTosprk_Organization` is absent and `prvAppendToContact` is Basic. The message shows Dataverse's template with `{0}..{6}` unfilled (:385-390). The owner handed it to unified-access-control-r2. Issue #2382 has the pickup context. **Closed 2026-10-28:** fixed by uac-r2 in #2394 (`bafe310ca4`); dev roles applied, -Verify PASS. Follow-ups #2395–#2398 are uac-r2's. |
| DI-131 | **Found in ontology task 170 (D-196), 2026-10-28.** App Insights operation `855d8644…`: each typed-pair child create or update (budget, event, To Do) makes one 400 `0x80040800` on `RetrievePrincipalAccess` against org-owned `sprk_recordtype_ref` (`CallerWriteAuthorization.cs:333`, GET at `:569`, at docs `36372fb8fb`), then the correct privilege fallback. Fix: read the target's OwnershipType (cacheable metadata) and skip `RetrievePrincipalAccess` for organization- and business-owned targets. Done when: no 400 during a commit, AppendTo answers unchanged, and a must-not-fire test shows user-owned targets still ask. Issue #2405 has the pickup context. |
| DI-132 | **Found in the task 168 review (#2418), 2026-10-28.** `CommunicationService.cs` ~:2385 maps any exception after a successful Graph `Me.SendMail` (for example a failed `sprk_communication` tracking write) to `GRAPH_SEND_FAILED`. Callers that fall back on failure (the 168 notifier, the budget inquiry) then double-send. Fix: track whether the send returned, and report "sent, not tracked" separately. Issue #2424 has the pickup context. |
| DI-133 | **Found in the task 168 review (#2418), 2026-10-28.** `IdempotencyService.cs:25` `OwnerTakeoverAge` = 1 min. If a handler crashes after taking the lock and the message is redelivered within that minute, the redelivery returns Success and the work is lost. This affects `GateDecisionRecordJob`, and task 168's job once it merges. Fix: on a lock that can't be taken over, retry or defer instead of completing. Issue #2425 has the pickup context. |
| DI-134 | **Found by uac-r2 in the #2428 review, 2026-10-29.** `ci-standalone-checks.yml` job `verdict-script-tests` still installs Pester with `-MinimumVersion 5.5.0` (no pin). Pester 6.x was seen to fail a container (`Export-ModuleMember ... inside a module`). `owner-teams-script-tests` and `ontology-script-tests` pin 5.7.1. Fix: the same two-line pin; the CI/CD owner decides. Issue #2430. |
| DI-135 | **Found by the ontology project mapping the portal for D-199, 2026-10-29.** A contact with Read on the matter sees every `sprk_event` filed to it (`ExternalDataService.cs:2299-2305`; secure multi-root rows withheld at :1796), so an Assign Task (159/168) appears there. But the query selects neither `sprk_eventtype_ref` nor `sprk_assignedto`, and the portal has no `event` deep-link token (`record-targets.ts:34-62`). The task looks like any event, its assignee isn't shown, and task 168's email links to the matter. Fix: return the type and the assignee's display name, show a Task badge and "Assigned to", and optionally add an `event` token. R3 (portal owner). |
| DI-136 | **Found by the task 168 fix-round review, 2026-10-29.** The 168 gate copies `GrantAccessNotifier`'s "which internal user represents this contact" logic (~L131-214) because uac-r2 193 `ContactUserRepresentation` isn't on master; uac-r2 confirmed the copy matches master and said not to wait. When 193 merges: call `ResolveAsync` with `BindingColumnMissingPolicy.DecideOnLink`, read Restricted once up front for `ClassifyEligibility(rootIsRestricted)`, keep D-199's differences (SeveralUsers refuses; eligibility after the count), and rerun the AssignTask tests and mutations. Ours. |
| DI-137 | **Found by the task 168 fix round 3, 2026-10-29.** `NotifyContactGrantAsync`'s "represents" step reads `sprk_primarycontact` and the Spaarke-tenant oid only, never the field-secured home pair. The portal asks the home link first (`WorkforcePrincipalResolver.ResolveHomeAsync` → `ForSystemUser`). So a grant to such a contact sends an external "you were given access" email that the person's portal view (the user's) may not honour. Reference fix: `AssignTaskRecipientGate.HomeLinkAsync` (#2418, `bd32be448f`). Owner: external access. |
| DI-138 | **Found 2026-11-02 while answering field-mapping's FR-21 question** (the answer itself is reviewed privately with uac-r2, not kept in this public repo). Dev's writer identity was set up by hand (task 006); nothing in `infrastructure/**`, `.github/**`, `scripts/provisioning/**` or the control plane creates it, and the customer deployment guide has no step for it. The writer fails closed by design (no fallback to the sysadmin BFF identity), so a new environment writes no Signals or Decision Records. Provisioning must create the UAMI, attach it additively, register the app user in the root BU with exactly `Spaarke Ontology Service`, add it to the D-136 and Firm Reason profiles (#1808), set the config key, and verify no Write/Delete on `sprk_decisionrecord`. No secret (ADR-028 A4 App-only; D-1 path A). |
| DI-139 | **Found 2026-11-05 while answering field-mapping's task 046 G10 question.** `BillingFindingSignalMapper` writes billing Signals in the Decide lane; the Worklist row filters lane and status only; the commit route has no domain or subject filter, and `DecisionCallerRights` asks Write on the subject, which person roles never hold on `sprk_billingevent`. Dev: 16 open line Signals + 2 open invoice Signals. Fix: the route refuses billing-domain / invoice / line Signals with a distinct code before any write; the Worklist either opens the invoice review for them or leaves them out (owner). Not a role grant. ebilling (2026-11-05): not relied on; no billing Signal is meant for the route; deep link `sprk_invoicereviewpage` with `data=invoiceId%3D{guid}` (line Signal → parent invoice); both lean (a). **Owner 2026-11-05 (this session): billing Signals stay in the Worklist ("important decision points"); asked why they would not open the Decision modal.** Option (c) proposed: the modal offers the billing actions and commits through the eBilling endpoints; awaiting the owner's choice. ebilling EB-D-185 (owner 2026-11-05; first relayed as D-148): with no firm, held for firm, or the re-run pending, line decisions, Override and approve refuse 409 (`ebilling.*.firm_missing`); only Set firm / Open Invoice Review and Return are useful then (EB-D-190: Reject refused too). **Resolved 2026-11-06 by the owner (EB-D-194, relayed): D-207** — billing decisions only in Invoice Review, opened from the Worklist as a pop-up; Console route refuses billing Signals; Invoice decisions card, and the modal shows those codes' reason. |
| DI-140 | **Found 2026-11-05 while reading App Insights after the owner's Worklist load.** `ContactIdentityStore.ReadProofAsync` (~:2321) throws every 5 min (863 in 72 h): WhoAmI over the store's Web API channel returns 403 `0x80072560`; `SecuredColumnReadProof` reports Faulted (fail closed). Likely the store's environment URL or its application user. Not on ontology's path; reported to R3, routed to R4 (uac-r2's gate ties it to the link reconciliation over the registered "acme" environment). Done when no such exception for 24 h on dev. |
| DI-141 | **Found 2026-11-06 while mirroring dev's D-206 audit flags into SpaarkeMaster source (PR #2582).** Source has no `Entity.xml` for 6 dev tables (`sprk_ebillingoverride`, `sprk_procedure`, `sprk_procedureassignment`, `sprk_procedureversion`, `sprk_storedfile`, `sprk_workassignmenttype`) and no `<attribute>` node for 34 audited dev columns (e.g. `sprk_invoice.sprk_firmhold`). A flag flip cannot fix it; needs a SpaarkeMaster re-export, then `Sync-SpaarkeMasterAuditFlags.py` + `--check`. Not ontology's path. Done when `--check` exits 0 against a fresh dev export. |
| DI-142 | **Found 2026-11-06 by field-mapping in passing.** `Rules.test.tsx` (OntologyAdmin Rules area, tasks 100/102) failed 1 of 5935 tests in a full-package jest run on a branch that does not touch it; the failing test was not recorded. Alone it passes 38/38 three times. Likely a default-timeout `findBy` under load (the class 5071edff67 fixed for the Retire dialog). Pickup steps, done-when and the ADR-038 rule are in [#2611](https://github.com/spaarke-dev/spaarke/issues/2611). |
| DI-143 | **Found 2026-11-07 while answering mcp-bff-api's FR-04 privilege question.** `DecisionRecordWriter` copies `sprk_privilegeflagged` from the Signal, which nothing writes (DI-64), so every DR records "not flagged" even when its subject or witness communication is classified Privileged or Potentially Privileged. Fix after the owner picks mcp-bff's option: (A) derive at commit from subject and witness communications, with one helper shared with mcp-bff's list read; (B) closes when the Signal column is populated. Pickup steps and done-when are in [#2630](https://github.com/spaarke-dev/spaarke/issues/2630). **2026-11-08:** owner ruled option A widened (D-212). Build on mcp-bff 018's `WorkItemPrivilege.SourcesOf` + `FlaggedAsync` with the deciding caller's client, once 018 is on master. |
| DI-144 | **Raised 2026-11-07 by ebilling-r1 (165b).** Seven Signals lookups trust a Decision Record as the writer's when `createdby` is the writer identity, without also requiring `createdonbehalfby` to be empty. The writer never impersonates (dev: 96/96 empty), and no Spaarke role grants the delegate privilege, so this is hardening and consistency with ebilling's `InvoiceLineOrigin`, not a reachable defect. Fix with one shared helper used at every site. Sites, pickup steps and done-when are in [#2632](https://github.com/spaarke-dev/spaarke/issues/2632). |
| DI-145 | **Raised 2026-11-08 by ebilling-r1 (165b-4 review FYI).** About 21 files on master and the docs branch (Signals source doc comments, seam/unit tests, one script, project notes) carry a literal dev identity id written before the public-repo rule. Fix: fake GUIDs in unit tests, env-var names in live tests, role wording in comments and notes; history rewrite is an owner decision. Not critical path (D-106). Pickup steps and done-when are in [#2639](https://github.com/spaarke-dev/spaarke/issues/2639). |
| DI-146 | **Found 2026-11-09 by the task 170 post-deploy check (`notes/168-173-live-proof.md` §6).** `DecisionCommitService` handles every item in the decided row in sequence: one Retrieve per Signal (`CommitCoreAsync` :959), caller access per item (`CallerMayDecideAsync`, 34 `RetrievePrincipalAccess` calls), the same matter read 20 times, then a read and a row-version update per close (`CloseSignalAsync` :2122). One decision took 18.6 s (135 calls); the owner's Create budget that also closed 17 billing items (D-214) took 41.7 s (315 calls). Fix: one paged read, one access check per subject, one matter read, closes via `ExecuteMultiple` or bounded parallelism, keeping the per-item row-version, D-120 and resume behaviour. Not on the UAT path. Pickup steps, KQL and done-when are in [#2650](https://github.com/spaarke-dev/spaarke/issues/2650). |
| DI-147 | **Found 2026-11-10 by the task 176 adversarial review (K8).** Task 176 (D-216) files a budget inquiry reply under the inquiry service request AND the matter, internal-only, in the inquiry thread, but only on the inbound mail path (`IncomingCommunicationProcessor.ResolveInboundFilingAsync`). A reply saved from the Outlook add-in goes through `EmailUploadCaptureService` (~:127), which has no inquiry hook, so it stays service-request-only. Pre-existing; not an over-share (a service-request-only row is not reachable through the matter). Fix: extract the 176 inquiry-reply decision into one helper and call it from both paths, failing closed the same way. Pickup steps and done-when are in [#2653](https://github.com/spaarke-dev/spaarke/issues/2653). |
| DI-148 | **Found 2026-11-10 by the task 177 adversarial review (K-177-1, K-177-2, K1).** `CommunicationThreadReadService.ReadThreadsOfFiledMessagesAsync` (branch `task/ontology-177-archive-and-messages` @ `2fbe93772a`, :438-494) adds threads whose messages are filed to the record by their own lookup. Its message scan is capped at `MaxRegardingScan` (500) and includes messages on threads already anchored to the record (discarded after the read, :461); added threads are taken oldest first (:482-484); a bound is only logged (:489-494), never returned. A busy record silently loses its newest filed conversations. Fix: exclude anchored threads in the query, newest first, return `Truncated` as the external plane does (:566). Pickup steps and done-when are in [#2671](https://github.com/spaarke-dev/spaarke/issues/2671). |
| DI-149 | **Found 2026-11-10 by the task 177 adversarial review (K2).** `CommunicationService`'s send-as-user archive step (:2404-2435 @ `2fbe93772a`) reads the sender account's `ArchiveOutgoingOptIn` only `if (archive && request.FromMailbox is not null)`; the app-only path (:2057-2090) always reads it. So an opted-out user sending from their own mailbox is archived anyway. Fix: resolve the account from the address the send used; no account still archives. Pickup steps and done-when are in [#2672](https://github.com/spaarke-dev/spaarke/issues/2672). |
| DI-150 | **Found 2026-11-13 in the task 176/160 dev run diagnosis.** `EmailChannelSender` (:227-245) reads Sent Items with `$filter=subject eq` and `$orderby=sentDateTime desc`; Graph returns 400 for that pair, seen straight after each `sendMail` 202 (11-12 16:52Z, 17:00Z). The id lookup returns null for every send. Fix: put `sentDateTime` in the filter first, or sort in code; pin the query shape in a test. Pickup steps and done-when are in [#2774](https://github.com/spaarke-dev/spaarke/issues/2774). |
| DI-151 | **Found 2026-11-13 in the same diagnosis (03:11Z FaultException).** `CommunicationArrivedProducer.ThreadColumns` (:106-107) appends every regarding field, including `sprk_regardingreportcard`, which the thread entity lacks (`CommunicationThreadReadService.cs:51-56` already excludes it). The retrieve at :182 throws and the thread is treated as private. Fix: one shared thread-regarding list plus a test. Pickup steps and done-when are in [#2775](https://github.com/spaarke-dev/spaarke/issues/2775). |
| DI-152 | **Found 2026-11-13 in the same diagnosis.** Azure OpenAI 400 for `Create_Task_From_Email`: strict schema with `dueDate` outside `required`. Fix in the Dataverse-stored action; validate with `/jps-validate`. Pickup steps and done-when are in [#2776](https://github.com/spaarke-dev/spaarke/issues/2776). |
| DI-153 | **Found 2026-11-13 by the task 191 implementer (escalation).** `EmailChannelSender.cs:62/77` sends through the standard Graph policy (`GraphHttpMessageHandler.cs:116-119`: 5xx, 408, 429, RetryCount 3). The opt-out `NoTransientRetryOption` (#1755) exists but sends don't use it. Fix: use it on sends and surface "outcome unknown" on `GRAPH_SEND_FAILED`. Pickup steps and done-when are in [#2779](https://github.com/spaarke-dev/spaarke/issues/2779). |
| DI-154 | **Found 2026-11-13 by the task 182 adversarial review (known limit).** `onUploadLocalAttachment` uploads a document immediately; cancel, a failed Finish send or a re-run upload leaves it unreferenced. Fix: track session upload ids and clean them up on cancel/failure, never touching picked existing documents. Pickup and done-when are in [#2813](https://github.com/spaarke-dev/spaarke/issues/2813). |
| DI-155 | **Found 2026-11-13 by the task 180 implementer (pre-existing).** Reset-on-open (`WizardShell.tsx:282-303`) dispatches `GO_TO_STEP` + `clearSkipped`; the reducer (`wizardShellReducer.ts:142-153`) keeps old dynamic steps in `state.steps`. Fix: reset to the static step list. Pickup and done-when in [#2814](https://github.com/spaarke-dev/spaarke/issues/2814). |
| DI-156 | **Found 2026-11-17 by ebilling-r1 (ISS-033, task 130e-2 review).** `src/solutions/RuleReview/src/__tests__/assignmentPanelFirmPicker.test.ts:15` (master, since `e9208abc5e`, our task 187) mocks `@spaarke/ui-components` with a factory but not `{ virtual: true }`; jest still resolves the real module first and fails when `Spaarke.UI.Components` has no `dist`. Not on the ontology critical path (D-106): no runtime effect. Fix: add `{ virtual: true }` (or a moduleNameMapper stub) and run the suite in a fresh worktree. Done when the suite starts and passes without a built shared lib. Pickup detail in [#2885](https://github.com/spaarke-dev/spaarke/issues/2885). |
| DI-157 | **Found 2026-11-22 by the main session (browser check, Ontology admin → New rule).** Condition step lists tables by logical name (`sprk_matter`); Actions step with nothing chosen shows "The decision plan is refused (plan_missing): …", which shows an internal code. Cosmetic, ours (rule wizard, task 102b family). |
| DI-158 | **Found 2026-11-22 by the main session (browser check, Console Send Email).** Shared `EmailComposer`/`SendEmailDialog`: closing with × after typing discards the draft without a prompt (the rule wizard asks "Discard this rule?"); a network-level send failure is worded "Something went wrong on this page". Minor UX; not ontology critical path. |
| DI-159 | **Found 2026-11-22 by the main session (browser check, Worklist decision wizard).** `RuleBodyDescriber.cs:87` labels `statecode` "state" and prints the raw value ("where state is 0"); `DecisionActionCatalog.cs:265` says "assigned to the person above" but the field renders below. Cosmetic, ours. |
| DI-160 | **Found 2026-11-22 by the main session (browser check, decision wizard Create budget step).** `SpaarkeMaster/OptionSets/sprk_budgetcategory.xml` labels are placeholders (100000000-100000004 = "Budget Category 0".."4"); dev metadata matches. Labels-only fix by the budget schema owner. Not ontology critical path. |
| DI-161 | **Found 2026-11-22 by the main session (browser check, Worklist).** `worklistNarrative.ts:73-88` sends [decide, do, do-past-due] as sibling categories to the Daily Briefing `/narrate` route; the prose double-counts lanes and says "notifications". Fix: two lane categories + past-due as a fact, or a deterministic summary line. |
| DI-162 | **Found 2026-11-23 by ebilling-r1 (task 117 review), taken by ontology.** `SignalClosureService.ReadPoliciesNotInForceAsync` (`SignalClosureService.cs:200-216` at `1993760f4b`) runs one unpaged `RetrieveMultipleAsync` per condition (Off, Inactive), ignoring `MoreRecords`. ebilling 117 switches record rules Off on core-record delete, so the Off count grows. Fix: page with the id cursor (`SecureChildReconciliationJob.cs:1384`), report truncation; consider limiting to policies with open Signals. Not on the MVP critical path (dev is far below 5,000). |
| DI-163 | **Found 2026-11-23 by task 200's inventory.** Task 200 (PR #2988) fixes the shared components with the package-internal helper `utils/focusReturn.ts`; nine call sites in other packages and code pages await `openLookup`/`lookupObjects` the same way and return no focus (sites with lines at `2dcbe35e34` in the issue). Fix: expose the helper to those packages, then apply it per site. Accessibility defect, not on the MVP critical path. |
| DI-164 | **Found 2026-11-23 by the task 204 independent review (K1).** Task 204 (PR #3011) reads every Off/Inactive policy by id cursor; `SignalClosureService.ClosePoliciesNotInForceAsync` then sends one Signal query per policy, most with no open Signals left. At ~50 ms each the close fills the 2 h `MaxRunDuration` near 140,000 not-in-force policies. Fix: select only policies that still have open Signals (one paged query over open Signals linked to Off/Inactive policies), keeping D-170/D-120/D-61 and the 204 truncation reporting. Not on the MVP critical path; nothing fails today. Detail in the issue. |
| DI-165 | **Found 2026-11-23 in the task 203 fix round.** Task 203 labels `statecode`; `statuscode` labels differ per table and `RuleBodyDescriber` cannot reach them without a new metadata read (authoring catalog has only policy labels; `DecisionParameterSources` is per-caller, wizard-only). Fix: an app-level cached (table, column) option-label map from entity metadata, number as fallback, formal line unchanged. Not on the MVP critical path. Detail in the issue. |
| DI-166 | **Found 2026-11-23 in the task 202 dev deploy.** A fresh master build of VisualHost fails in TypeScript at the `IChartProps` import; the source is unchanged since 2026-07-11, so the installed react-charting version drifted (Spaarke.Visuals asks `^5.0.0`, VisualHost `^5.23.0`). Blocks any VisualHost redeploy (#1950, #1956, #1895); not on the ontology UAT path. Detail in the issue. |
| DI-167 | **Found 2026-11-23 by the task 205 implementer (PR #3027).** `CloseSignalAsync` retries once on a version mismatch, but the mismatch filter only matches attempt 0, so the second mismatch falls into the general catch (`signal_close_failed`, counted as a writer failure) and the declared `signal_changed` warning is unreachable. Fix: map the last-attempt mismatch to `signal_changed`; update the 205 pinning test. Not on the UAT critical path. |
| DI-168 | **Found 2026-11-24 by uac-r2 in its pre-deploy review of tasks 203-205 (filed by uac-r2).** `OntologyAdminRulesService.ResolvePlan` uses the static `DecisionPlanService.Resolve`, which neither logs nor counts; task 203 removed the reason code from the admin text, so a refused plan leaves no trace. Plus two nits (authoring sentence, sort comment). Not a deploy blocker. Taken as task 206. |
| DI-169 | **Found 2026-11-24 by the main session (dev check of task 203 on dev BFF `996928732e`).** Rule wizard column list (Condition → Add a test; Wording "Values the message can quote") shows logical names (`createdon`, `sprk_openeddate`, `statecode`); the decision wizard's plain "How this was determined" line says "where createdon is on or before 5 days ago". Task 203 covered tables and statecode only. Fix: display names with logical values, reuse an existing name source first. Low risk, user-facing wording. |
| DI-170 | **Handed over 2026-11-24 by mcp-r1 (their ISS-008, owner's live Copilot run on dev `0362599b94`).** Dev has three active contacts with the same full name; the picker (shared `LookupField` renders `item.name` only; `ParameterFields` `LookupParameter` maps to `{id, name}`) and the Confirm summary show the name only. The BFF already returns `DecisionLookupCandidate.Email`. Fix: an optional secondary line on `ILookupItem` (extend, not fork) and "Name (email)" in the Confirm summary. Shared UI library change; Console and Copilot widget both consume it. |
| DI-171 | **Handed over 2026-11-24 by mcp-r1 (their ISS-009).** Commit at 14:40:38Z created task `67913cae…` (created 14:40:36Z by the BFF identity, owned by the BU team from create, never modified since) but warned `assignee_email_not_sent_no_access`. Assignee user: one linked user, enabled, Administrative access mode (eligible: modes 0–2), unlicensed, `sprk_isexternal` null; matter not secure; RetrievePrincipalAccess answers Read on task and matter (mcp-r1, later the same day). Main-session code read rules out: inactive contact, several users, external-on-Restricted, ownership race. Left: the gate's app-only task Read answer at commit time (AssignTaskRecipientGate.TaskRightsAsync) and the no-confirmed-user branch. The `[ASSIGN-TASK-NOTIFY]` reason line was sampled out. Fix: capture the reason (keep the line out of sampling or carry it on the warning), reproduce with one Assign Task decision on dev (owner go: creates a task and may send an email), then decide defect vs intended; the warning must name the real reason. **Reproduced 2026-11-24 15:21Z (owner go; deploy-log):** the refusing check is `TaskRightsAsync`: `RetrievePrincipalAccess` asked AS the assignee (impersonated) answered 403 access-denied → rights None → "the user cannot read the task", while the same question without impersonation answers Read. Open: why the impersonated form denies (likely the call needs the user to read its own systemuser row, which a team-only role does not give) and whether the probe should ask without impersonation; the probe is uac-r2's (`CallerRecordAccessProbe`, task 036), auth-sensitive. **Diagnosed 2026-11-24 ~15:50Z by uac-r2 (read-only, dev; comment on #3063):** the impersonated 403 is `0x80040220`: the assignee's account is an unlicensed administrator (Administrative access mode, filtered privileges), so as itself it cannot read business records; Read-Write users with team-only roles answer Read both ways. Not a probe defect; the gate keeps the impersonated probe and its decision (no email) is right. **Fix (ours, message only):** name the real reason (the account cannot use the app: unlicensed / Administrative access mode) instead of "does not have access to this record"; owner to choose a new warning code vs rewording the existing sentence. **Owner 2026-11-24: "New warning code". Fixed by task 207:** #3068 squash-merged `20129e985c`, closes #3063. Open: the dev re-check after the next uac-r2 dev BFF build. |
| DI-172 | **Found 2026-11-25 by the task 209 implementer (PR #3087).** `SignalReevaluationJob.RedactPoliciesNotInForceAsync` → `SweepStoredEvidenceAsync` → `ReadPolicySignalsAsync(forRedactionSweep: true)` reads each Off/Retired ontology policy's Signals by dedupe-key prefix (every status) nightly. Billing excluded, so growth is slow; nothing fails today. Fix: read only Signals still needing redaction, or skip a policy once swept; keep task 145's rule and failure accounting. Not on the MVP critical path. Detail in the issue. |
| DI-173 | **Found 2026-11-25 by the task 216 implementer (PR #3117).** `CommunicationService` user-mode send: `FromAddress = userEmail` (token claims), but the opt-in is read from `request.FromMailbox ?? userEmail`. Fix: read the switch from `userEmail` in user mode, after a caller inventory and an owner decision on what FromMailbox means in user mode. Pre-existing, not on the MVP critical path (D-106). Detail in the issue. |
| DI-174 | **Found 2026-11-25 by an independent review of PR #3118 (task 215).** `AssignedAccessStore.ReadLinkCandidatesAsync` `top: 10` (~870 at b005279c4d), treated as complete by `ContactUserRepresentation`. Fix: top 11 → Unreadable (fail closed) or page; uac-r2's code, their review. Low likelihood (>10 users linked to one contact). Not on the MVP critical path (D-106). Detail in the issue. |
| DI-175 | **Found 2026-11-25 investigating the manual signal-reevaluation run 7f929ff2 (refused=39).** `ScheduledJobHost.cs` ~342 `Task.Run` carries `Activity.Current`; `Program.cs:36` `UseAzureMonitor()` default RateLimitedSampler 5 traces/s (pkg 1.6.0). Fix: clear Activity.Current around the Task.Run (ExternalAccessAudit pattern). Shared code; not on the MVP critical path (D-106). Detail in the issue. |
| DI-176 | **Found 2026-11-25 by the independent review of PR #3164 (task 224).** `SignalReevaluationJob.ReadPolicySignalsAsync` (~1443 at 520ca7917d) throws past `MaxPages` (100,000 Signals per code); callers are the evaluation pass (~323) and the evidence sweep (~1398). Fix: page the sweep with an id cursor or read only unredacted rows (cf. DI-172); keep or document the evaluation-pass bound. Loud, not near any environment; not on the MVP critical path (D-106). Detail in the issue. |
| DI-177 | **Found 2026-11-26 by the task 225 implementer and the PR #3270 review.** `SignalReevaluationJob.cs:965` (master c438119bca) stamps `PrivilegeFlagged` from `sprk_signal.sprk_privilegeflagged`, which nothing writes, so every ConditionCleared Decision Record reads not privileged. #3270 fixes the human commit (D-212, as the caller); the nightly has no caller. Options in the issue: A derive app-only with `WorkItemPrivilege` (recommended), B stamp unknown, C document. Waits for #3270 and an owner decision. |
| DI-178 | **Found 2026-11-26 by the PR #3270 review.** `BillingDecisionRecorder.cs:165,185` (master c438119bca) write Decision Records with no inline `SyncChildAsync`, so on a secure matter sharees wait for the reconcile (up to about 2 min). Fix: reuse #3270's `ShareSecureRecordAsync` pattern. ebilling-r1's code (D-106: routed, not fixed). Detail in the issue. **Resolved 2026-11-27:** PR #3290 (ebilling-r1) merged as 6f4d7bc7e4; #3276 closed; not yet on dev. |
| DI-179 | **Found 2026-11-26 by the PR #3273 review (task 228).** `TodoDataverseService.ts:98-111` and `DataverseUpdateRecordHandler.cs:195-215` (master c438119bca) close a To Do without the inquiry check; no UI reaches the guarded PATCH. Options: A route SmartTodo status writes through the BFF PATCH and add the check to the chat tool (recommended), B the chat tool only. #1984 stays open until then. |
| DI-180 | **Found 2026-11-26 by the PR #3277 reviews (task 226).** The Decided set reads two bounded sets (Signal-backed; gate records joined to their email). Procedure (`resolvedSignalIds` always empty), billing and assign-firm records with no Signal are in neither. D-231 decided gate records only. Each kind listed would need its own bounded caller-trimmed read. Detail in the issue. |
| DI-181 | **Found 2026-11-27 by the task 234 implementer.** `IToolHandler.ValidateChat` (pre-confirm gate via `SideEffectGateAIFunction` / `ToolHandlerToAIFunctionAdapter.ValidateForGate`) is synchronous with no I/O by design (`ChatPreSuspendServiceRefusalTests`); the inquiry check needs 1-2 caller reads. Task 234 refuses in `ExecuteChatAsync` (fails closed, nothing written). Option: a default async `ValidateChatBeforeConfirmAsync` overridden only by `DataverseUpdateRecordHandler`. Detail in the issue. |
| DI-182 | **Found 2026-11-27 by the task 234 implementer (PR #3293).** SmartTodo toolbar Delete removes any To Do via `Xrm.WebApi` with no inquiry check; `ExternalDataService.UpdateTodoAsync` (~:4112) completes To Dos app-only (reachability of inquiry To Dos by external users unverified). Also: a future board dismiss/restore control would roll back silently on failure. Detail in the issue. |
| DI-183 | **Found 2026-11-29 by the task 240 implementer (PR #3354), confirmed by the main session at `656acf2830`.** `BudgetInquiryExecutor.cs:370-374` maps a create fault to CreateFailed (nothing written); `RecordCreationService.cs:251-257` rethrows faults that may have landed; a timeout escapes to the route catch. Both non-resumable, so no double-create in one review; a fresh review may duplicate. Kept out of 240 (shared surface). Detail in the issue. |
| DI-184 | **Found 2026-11-30 by the main session (task 160/214 dev check).** `EmailChannelSender.TryCaptureInternetMessageIdAsync` (:619-664) queries Sent Items once; dev: sendMail 202 at 15:30:33.573Z, sentitems GET 200 at :33.793Z, then "Internet-Message-Id not found". Fix: bounded retry, or capture in the deferred post-send job. Detail in the issue. |
| DI-185 | **Found 2026-11-30 by the main session (task 160 dev check, owner's screenshot of the email).** `BudgetInquiryExecutor.cs:176` falls back to the subject when `InquiryRecordFacts` returns no label; the link chosen was the app link (recipient internal), the matter GET returned 200, no warning seen (telemetry sampled). Detail in the issue. |
| DI-186 | **Found 2026-11-30 by the main session (task 160 dev check).** Three wizard display defects; screenshots described in the issue. |
| DI-187 | **Found 2026-11-30, reported by uac-r2's gate check.** The dev orphan came from our own test clean-up, which deleted the budget inquiry service request after the gate's Decision Record named it as core. Three fix options in the issue (block delete / define the orphan state / clean-up procedure). |
| DI-188 | **Found 2026-11-30 by mcp-r1's task 090 test-diet.** The harness injects 40 ms per call, so the margin is normally wide; the test already records the peak in flight, which is the structural check. |
| DI-189 | **Found 2026-11-30 by task 242's implementer.** Owner decision: fix the reader (true fix, needs a caller inventory) or a shared tolerant accessor; a guard either way. uac-r2 told about InvoiceFamilyLockedWrite the same day. |
| DI-190 | **Found 2026-11-30 by uac-r2's access review of #3430 (PASS; K1).** No live case: the tag is a GUID per send. Fix and tests in the issue. |
| DI-191 | **Found 2026-11-30 by uac-r2's access review of #3430 (PASS; K2).** Each step has only its own client timeout. Fix and tests in the issue. |
| DI-192 | **Found 2026-11-30 by task 242's implementer; uac-r2 asked for a guard.** Known limit, not a fix now. Detail in the issue. |
| DI-193 | **Found 2026-12-02 by ontology checking the /me reply-path open item.** Not ontology code; intake told. Not yet hit on dev (no reply sent in 60 days). |
| DI-194 | **Found 2026-12-02 by the adversarial review of PR #3546 (K3).** Not contained in that PR (wire contract + client); after #3546. |
| DI-195 | **Found 2026-12-03 by the main session (UAT round 5 item 4 on dev).** First reply not filed after 15 min; resend with the shared mailbox copied was filed and created the outcome To Do. Critical path (fix now). |
| DI-196 | **Found 2026-12-03 by the adversarial review of the #3617 fix.** Code reading only; outside that PR's scope. |
| DI-197 | **Found 2026-12-04 by the main session (UAT round 5 item 7 on dev, archive off).** The email was sent and not archived (correct); only the warning's meaning is wrong. |
| DI-198 | **Found 2026-12-04 by task 090 (success-criteria verification).** Evidence: `notes/success-criteria-verification.md` §5. |
| DI-199 | **Found 2026-12-04 by task 090 (criterion 8 live run).** Broken since `9df5e34f9a` (#2726); invisible to CI because the test returns early unless `ONTOLOGY_RECALL_LIVE_RUN=1`. |
| DI-200 | **Found 2026-12-14 by ontology-r1 while confirming #4111 on dev; uac-r2 asked for the issue.** Signal `a3e2764e` created 02:30:24Z unstamped, reconciled 02:35:43Z. Per-reader analysis sent to uac-r2 by message (not here: public repo). Accepted by uac-r2 as K. 2026-12-14: To Do, communication, invoice and invoice-line subjects traced too, same result (Copilot tools and briefing also checked). |

### Closed by the owner, 2026-10-11 (no work needed)

| # | Reason | Original row |
|---|---|---|
| DI-7 | note only: the playbook stays active on purpose | Finance Invoice Processing playbook `1e657651-9308-f111-8407-7c1e520aa4df` left active (production invoice extraction resolves it by GUID). Recorded, no action |
| DI-11 | one-off dev restart (not re-checked); closed by the owner | The dev BFF restarted on its own between 04:15Z and 04:45Z on 2026-10-09 (same build `e9f08b764`) |
| DI-14 | a design constraint, not a defect; 043/044 executor design already respects it | ADR-010 arch test caps 1:1 interfaces at 157 (fails on a new one): a constraint on 043/044 executor design, not a defect |
| DI-55 | note only: the seed script is the single source for the output schema | `sprk_analysisaction.sprk_outputschemajson` (the structured-output schema the model receives) is not hand-authored in the repo: it is derived from the mirror `infra/dataverse/actions/triage-email.action.json` (`output.fields[]`) by `scripts/seed-email-intelligence-actions.ps1`, and the live TRIAGE-EMAIL value was reviewed to match that derivation exactly. The D-117 edit to `properties.category.description` (2026-10-10, before/after in `notes/classifier-recall-measurement.md` section 9) is therefore carried by the mirror; the remaining risk is only drift between a live row and a re-seed. Keep the seed script as the single source for this column |
| DI-64 | nothing to fix until a subject table gains a privilege flag; the task that adds one owns the copy (design note, #1649 closed) | `sprk_signal.sprk_privilegeflagged` (ADR-015 "copied forward") has no source: no subject table has the column (live, 2026-10-10), so 031 copies nothing and the Signal column stays empty. Whichever task first adds a privilege flag to a subject table owns the copy (031's evaluator reads subject columns in one query) |
