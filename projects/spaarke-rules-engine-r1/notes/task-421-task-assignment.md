# Task 421: rule-defined Event task assignment, notes

## Step 1: uac-r2 design review (2026-12-10): NO objection

The owner's decision on external assignees stands and replaces uac-r2's internal-only condition for this path.

**What an external assignee means today (uac-r2, from code):**
- **Access-conferring columns.** `sprk_assignedto`, `sprk_assignedto1` and `sprk_assignedto2` are Contact entries in the `sprk_event` access-conferring registry (MembershipOptions). Filling them is an access decision.
- **External portal (CIAM).**
  - The contact-plane membership walk is not composed on CIAM (AccessibleRecordSetService ~3255-3275, behind `includeDerivedMemberTerms`).
  - AssignedAccessMaterializer handles only project, matter and work-assignment roots, so no share or grant is created for an event; portal reach follows the root grant.
  - **TO CONFIRM during build:** does the portal's event list for a granted root filter by assignee? If yes, the engine Task's subject and description are visible to the external assignee, so rule task text must be written for that reader. Tell the owner.
- **Internal contact plane:** a contact with a standing grant reaches the event through these columns, by design (FR-34).
- **AssignTaskNotifier** runs only from the FR-51 assign step, never from the engine create. It emails an external assignee a portal link on a later human reassign; unchanged.
- **TodoAssigneeOwnerReconciliationJob** selects only unfiled `sprk_todo` rows; engine `sprk_event` Tasks are out of scope.
- No column-security or table-permission change.

**Conditions (binding):**
1. **No widening.** A slot's contact comes ONLY from one of the six named contact columns on the record the Task is filed under or its FR-26 core chain, then the source Action as the fallback. Never from a related or lookup hop, outcome or payload data, or organization columns. The Task's audience stays a subset of the parent's.
2. **Closed role set.** Rules and customer docketing settings name role CODES from a server-side closed map to exactly those six columns.
   - An unknown code, a missing column or an empty value leaves the slot blank, with a warning carrying the code and no value.
   - Settings never name a column or a contact id.
   - Docketing settings must be admin-only and server-validated. **Confirm who can edit them (task 418)** and tell uac-r2.
3. **Inactive or missing contact:** blank with a warning. The only fallback to a different person is AssignedToDefaults for `sprk_assignedto`, whose internal-only precedence is unchanged.
4. **The 404 conditions hold:** creator-decided; Tasks only; always filed; one parent read set; no notifier; outcomes cannot name any of the three slots (must-fire per slot).
5. **Tests:**
   - must-not-fire: a contact on a sibling or unrelated record;
   - must-fire: each slot from each role code;
   - an external contact is accepted only from the parent's columns.

uac-r2 wants the implementation diff before merge.
## Step 2: build (2026-12-11, FULL rigor)

### 2.1 What was built

- **Rule model (`Spaarke.Rules`).** A closed enum `RuleAssigneeRole` (six codes: `assignedAttorney1`, `assignedAttorney2`, `assignedParalegal1`, `assignedParalegal2`, `assignedToInternal`, `assignedToExternal`) and `RuleTaskAssignees` (slots `assignedTo`, `assignedTo1`, `assignedTo2`; at least one). It is optional on a deadline-family member, on a watch (its Task only, never the lapse Action) and on a cycle schedule (every cycle Task). Loader, converter (canonical round-trip), validator (RV004 for an empty map; RV001 for a code outside the set) and plan (`CreateTaskIntent.Assignees`; `OutcomePlan.Validate` refuses a map on a system Action) carry it. The plan JSON writes it only when present, and `IntentId` does not hash it, so every existing plan and intent id is unchanged.
- **Schemas and corpus.** `rule.schema.json`: `$defs/assigneeRole`, `$defs/taskAssignees` and an optional `assignees` on member, watch and cycle. `settings.schema.json`: an optional `taskAssignment.overrides[]` (by `taskType` or `ruleKey`, exactly one; `assignees` uses the rule schema's closed map). Examples: `rule.valid.synthetic-task-assignees`, `rule.invalid.assignee-law-firm-role`, `rule.invalid.assignees-empty`, `settings.valid.task-assignment`, `settings.invalid.assignee-column`, in the manifest. `RuleSchemaMirrorTests` pins the enum and the object to the schema. `default-settings.json` is unchanged: no section means no overrides.
- **Settings (BFF).** `DocketingRunSettingsLoader.AssigneesOf` reads the overrides into the run snapshot (`GateSettings.Assignees`). A malformed section fails closed (`task-assignment-unreadable`). An unknown code is kept as text and becomes a blank slot with a warning at create time. `DocketingSettingsValidator` refuses, at save time, an unknown role (`rules.settings.unknown_assignee_role`, a server closed-set check behind the schema), an unknown Task type or rule (`rules.settings.unknown_task_type`, `rules.settings.unknown_rule`) and duplicates (`rules.settings.duplicate_assignee_override`).
- **Executor.** `PlanExecutor.ClaimOf` puts the effective map on a Task's create (`TaskAssigneeRoles.Effective`): the settings override by Task type, then by rule key, then the rule's map. An override replaces the whole map. The `settings` parameter is required.
- **Creator.** `EngineEventCreator.DecideAssigneesAsync` (see its remarks):
  1. The role codes go through the closed map (`TaskAssigneeRoles.ColumnByRole`).
  2. One read of the source Action: its FR-26 core lookups, the mapped columns and AssignedToDefaults' responsible columns.
  3. One read of its core record (matter, then project, then work assignment; the first one set), else the Action's own columns.
  4. One active-contact query (`statecode` 0) covering every candidate and the fallback.
  5. `sprk_assignedto` falls back to task 404's rule, with the same precedence (`AssignedToDefaults.ResponsibleContactOf` over the Action row already read).
  - At most three calls. With no map it is exactly task 404 (`DecideAssigneeAsync`, one read).
  - The binds are `sprk_AssignedTo@odata.bind`, `sprk_AssignedTo1@odata.bind` and `sprk_AssignedTo2@odata.bind`, through the one server create (`RecordCreationService`, ADR-002).
  - `OwnedByTheCreator` refuses all three slots in an outcome's columns, in any spelling.

### 2.2 The uac-r2 conditions, met

| Condition | How it is met | Pinned by |
|---|---|---|
| 1 No widening | Only the core lookups on the source Action are followed, or the Action itself when it has no core record. `sprk_regardingevent`, the generic regarding, any other lookup, outcome or payload data, and Organization columns are never read. An empty role on the core record is blank, not taken from the Action. | `AContactOnASiblingOrUnrelatedRecord_IsNeverRead_EvenWhenTheParentsRoleIsEmpty` (strict mock plus `Times.Never` on the sibling), `AnEmptyRoleOnTheMatter_..._IsNotTakenFromTheSourceAction_...`, `TheCoreLookups_AreConsultedInOrder_AndOnlyTheFirstSetIsRead` |
| 2 Closed role set | Role codes only. The six columns are fixed server-side; rules (enum and schema) and settings (schema plus server check) can name nothing else. An unknown code, a missing column or an empty value gives a blank slot and a warning carrying the slot and code, never a value. Settings can name no column or contact id (`settings.invalid.assignee-column`). | `TheRoleMap_IsExactlyTheSixContactColumns_TheEnum_AndTheSchemaEnum` (also: every role is a Contact column of matter, project, work assignment and event in the membership registry, and no slot is a role), `AnUnknownRoleCode_...` (5 codes), validator and loader tests |
| 2 Who edits settings | Every `/api/rules/settings*` route requires the `SystemAdmin` policy AND `RequireDocketingAdministrator` (the caller's own `prvReadsprk_RuleSimulation`, asked of Dataverse as the caller); task 418, `Api/Rules/RulesAdminEndpoints.cs:15-64`. Validation runs on every proposal (`DocketingSettingsService`: `CheckShape`, then `CheckAgainstRelease`). The run loader re-checks the shape and fails closed. **uac-r2: please note this answer.** | `DocketingSettingsValidatorTests`, `DocketingRunSettingsLoaderTests` |
| 3 Inactive or missing contact | One state query; an inactive or missing contact gives a blank slot and a warning. Only `sprk_assignedto` falls back, to AssignedToDefaults' rule (precedence unchanged), and the fallback's contact is state-checked in the same query, so a contact a slot just refused is not assigned through it. | `AnInactiveOrMissingContact_...`, `TheFallback_DoesNotReassignAContactTheRoleJustRefusedAsInactive` |
| 4 The 404 conditions | Creator-decided; Tasks only (an Action, claim or held row has no map and no read); always filed; one parent read set (the source Action read once, plus the core record); no notifier (constructor unchanged); outcomes cannot name any slot (must-fire for each of the three). | `AnOutcomeNamingAnySlot_IsRefused` (8 forms), seam `EngineCreate_ARoleMap_OnARowThatIsNotATask_IsIgnored_AndNothingIsRead`, `PlanExecutorTests.AssigneeRoles_*`, `WithNoRoleMap_ItIsExactlyTask404_*` |
| 5 Tests | must-not-fire: sibling or unrelated record; must-fire: each slot x each code (18 cases); external contact accepted from the parent's column. | `EachSlot_IsFilledFromEachRole_OnTheCoreMatter`, `AnExternalContact_IsAccepted_FromTheParentsColumn`, seam `EngineCreate_FillsTheThreeSlots_FromTheCoreMattersRoles_ThroughTheOneServerCreate` |

### 2.3 TO CONFIRM: the portal's event list does NOT filter by assignee

- `ExternalDataService.GetEventsAsync` (`Infrastructure/ExternalAccess/ExternalDataService.cs:2271`) lists a granted root's events by `BuildEventsQuery` (`:3616`): `$filter={root lookup} eq {rootId}`, with no assignee term.
- `ReadableEventsAsync` (`:2381`) applies the multi-root rule: secure roots, plus the live parents (task 187). The Restricted withholding follows it.
- `EventSelect` (`:3651`) returns the name, description, due date, status, type and priority, and `sprk_assignedto` as a NAME only (`assignedToName`). `sprk_assignedto1` and `sprk_assignedto2` are not selected.
- The SPA (`EventsCalendar.tsx`, `web-api-client.ts`) calls `GET /api/v1/external/{root}/{id}/events` with no assignee filter.
- **Meaning:**
  - An engine Task's subject and description are visible to EVERY external contact with Read on the root, unless the root is secure or the row is Restricted, whether or not that contact is an assignee.
  - The Assigned To name is shown to all of them.
  - Assigning an external contact adds no reach over what the root grant already gives.
  - Rule Task text must be written for any external reader of the root. **Owner: please note this.**
- Nothing in the portal was changed.

### 2.4 Placement justification (CLAUDE.md section 10, `.claude/constraints/bff-extensions.md`)

- **Execution stays in the BFF** (design section 16.3, as for tasks 403 and 404). The assignment is part of the engine create, which needs the Dataverse write path (`RecordCreationService`, ADR-002), the app identity and the run's settings snapshot.
- **The pure model stays in `Spaarke.Rules`.** The model, schema and validation are content shape.
- **One new BFF file:** `Services/Rules/Execution/TaskAssigneeRoles.cs`, a static class with a closed map, the slots and precedence.
- **No new interface, DI registration, endpoint, package, option or background work** (ADR-010, ADR-052).
- `AssignedToDefaults.CoreLookups` became internal, so the role read and the fallback share one list.

### 2.5 Component justification (section 11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `RuleAssigneeRole`, `RuleTaskAssignees` (+ schema `$defs`) | none in the rule model (`CAPABILITY-INDEX` has no assignee row) | the task blocks gain one optional property, not a new block | a rule cannot say who works its Task (owner decision 2026-12-10) |
| `TaskAssigneeRoles` (closed map, slots, `Effective`) | `EligibleApproverResolver.RoleColumns` (the same six columns, for approvers; a different purpose and a list, not a code map); `AssignedToDefaults` (the fallback, reused) | AssignedToDefaults decides one column from fixed precedence and has no codes; the core lookups are reused from it, not copied | the closed set (uac-r2 condition 2) has no single server-side owner |
| `EngineEventCreator.DecideAssigneesAsync` | `DecideAssigneeAsync` (404), kept as the no-map path | it extends the creator; a second writer would break the one-create rule | the slots are never filled |
| `GateSettings.Assignees`, `DocketingRunSettingsLoader.AssigneesOf`, validator checks | the settings snapshot and validator (task 418) | extended in place | a customer cannot tailor assignments; settings would be unchecked |
| `taskAssignment` in `settings.schema.json` | the settings schema (task 418) | one optional section | as above |

### 2.6 Decisions and deviations

- **Only the core lookups are followed.** The POML reads "the source Action's regarding record or its FR-26 core record". A regarding record of another type (another event, an IP right, a generic regarding id) would be a lookup hop, which condition 1 forbids, so it is not read. On DEV every docketing Action is filed under its core record, so this costs nothing today.
- **An override replaces the rule's whole map.** It is not merged slot by slot, so an administrator sees exactly what applies.
- **Settings keep an unknown code at run time instead of failing the run.** Save time refuses it. A value written around the API becomes a blank slot with a warning, never a wrong person.
- **Review F3, a read-count fix.** The first version read the source Action twice and could make five calls. The mapped path now reads it once and decides the fallback from that row with the same precedence: at most three calls. The no-map path is still exactly 404's one read.
- **Test-fake change.** The seam fake's declared `sprk_event` lookups (`SecureChildOwnershipAiToolTests.Lookups`) gain `sprk_assignedto1` and `sprk_assignedto2`, with the live navigation names `sprk_AssignedTo1` and `sprk_AssignedTo2` (`docs/data-model/sprk_event-related-tables.md:143-144`). Without them the fake refuses the binds.

### 2.7 Known limits (K-class)

- **K1 Interactive commit uses no settings.** It resolves its executor before the settings load and passes `GateSettings.None`. That is the existing documented gate limit, which now covers assignee overrides too. The rule's own map still applies. Commit is off (`rules.interactive.commit_unavailable`) until 408 F1.
- **K2 A failed read leaves slots blank for good.** The Task is still created. No later job re-assigns it, which is task 404's accepted "blank is valid". The warnings name the slot and the reason.
- **K3, a binding hand-off to 409b: held Tasks lose the map.** A Task held at Draft, Confirm or Manual (a settings override can move a Task there) is created as a held item with no map (`IsTask` false). When 409b turns a confirmed item into its Task, it must:
  - re-run `EngineEventCreator.DecideAssigneesAsync` with `TaskAssigneeRoles.Effective(intent.TypeCode, ruleKey, intent.Assignees, settings.Assignees)`, using the settings version recorded for the run;
  - write the three slots through the one server create or a uac-r2-reviewed writer extension.
  - Otherwise a confirmed Task has no assignee at all.
  - No confirm route exists yet, so there is no live defect.
- **K4 A HeldFieldChange Task carries no role map.** It gets 404's Assigned To only. Pinned by `UpdateFieldHandlerTests`, which asserts that `AssigneeRoles` is null.
- **K5 The explainer does not print assignees.** The FR-09 snapshot of the new example shows the Task without them.
- **K6 Filling `sprk_assignedto1` and `sprk_assignedto2` confers access** through the membership registry, as uac-r2 accepted in Step 1.

### 2.8 Outside scope (found, not fixed)

- **AssignedToDefaults never checks contact state.** It may name an inactive contact for every server writer that uses it: TaskActionCore, To Do generation and unmapped engine Tasks. Task 421's role path checks state; the no-map path keeps 404's behaviour unchanged, as the brief requires. Reported, not filed.
- **The committed `releases/2027.Q1-full-draft/bundle.json` is stale.** It predates task 404's `SYS.HELD_FIELD_CHANGE` and 500b-1's `SYS.DOCKET_CANDIDATE` in `catalog/GENERIC.json`. A rebuild from today's tree differs only in that catalog artifact (2 Task types) and is not caused by this task. Validation of the rebuilt release: 0 errors.

### 2.9 Seeding proofs

Each mutation was applied to a copy-backed file, the named tests were run, and the file was copied back byte-exact (`cmp`), with no `SEEDING` marker left.

| Mutation | Tests run | Result |
|---|---|---|
| No widening: the creator also follows the source Action's `sprk_regardingevent` (a hop) AND takes an empty core role from the source Action | `EngineEventCreatorRoleAssignmentTests` + `RecordCreationServicePipelineSeamTests` (229) | **2 failed** (`AContactOnASiblingOrUnrelatedRecord_IsNeverRead_...`, `AnEmptyRoleOnTheMatter_..._IsNotTakenFromTheSourceAction_...`) / 227 passed |
| Closed set (BFF): a seventh code `assignedLawFirm1 -> sprk_assignedlawfirm1` in `ColumnByRole` | `EngineEventCreatorRoleAssignmentTests` + `DocketingSettingsValidatorTests` (95) | **3 failed** (`TheRoleMap_IsExactlyTheSixContactColumns_...`, `AnUnknownRoleCode_...(assignedLawFirm1)`, the validator's server closed-set test) / 92 passed |
| Closed set (schema): `assignedLawFirm1` added to `rule.schema.json` `$defs/assigneeRole/enum` | `RuleSchemaMirrorTests` + `RuleValidatorTests` (318) | **1 failed** (the closed-set mirror for `RuleAssigneeRole`) / 317 passed |
| Restored | all of the above | pass |

### 2.10 Verification

- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Rules|FullyQualifiedName~RecordCreation"`: **4281 -> 4357**, all pass. This includes the seam tests compiled into the unit project.
- The wider filter, adding `~SecureChildOwnership|~AssignedToDefaults` (the touched fake and the fallback): 5389 / 5389.
- `Spaarke.Rules.Tests`: **2602 -> 2615**, all pass. `Spaarke.Rules.Cli.Tests`: 176 / 176.
- CLI `validate content/docketing`: 46 rules, 14 catalogs, 13 signal maps, 3 parameter sets: 0 errors, 0 warnings.
- The full-draft release was rebuilt from this tree in scratch, with the commands from `releases/2027.Q1-full-draft/RELEASE-NOTES.md`:
  - `assemble`: exit 0.
  - `build-bundle --allow-uncited-drafts`: `Checked 1534 release file(s): 0 error(s), 1445 warning(s)`, the same as the committed notes.
  - The CLI cannot validate the `releases/` folder directly; it holds a bundle, not a tree.
- Ajv (`scripts/ci/rules-content-ajv.cjs`): every group valid; control examples 47 checked, 0 wrong.
- ArchTests (full): see 2.11.
- `dotnet format whitespace --folder --verify-no-changes` on the 34 changed .cs files: exit 0.
- `dotnet list package --vulnerable --include-transitive` (BFF): no vulnerable packages; no package change.
- Test scope: unit tests for the pure model, loader, converter, validator, settings and creator logic, with a strict Dataverse mock so an unexpected read fails. Seam tests run through the real `RecordCreationService` create with the three binds (ADR-038: the write path is the seam). No live DEV test, since the brief allows no live changes.
- Review: one adversarial-reviewer pass (Opus).
  - Fixed: F2 (the optional `settings` parameter is now required), F3 (single read, at most three calls), F2 (the core lookups are shared with AssignedToDefaults and the bind constant is reused), K4 pinned, F4 (these notes).
  - K1, K2 and K3 are recorded above.

### 2.11 Publish size, CVE scan and ArchTests (BFF hygiene §10 + NFR-01)

How every size below was measured:

- Command: `dotnet publish -c Release src/server/api/Sprk.Bff.Api -o <scratch>`.
- Framework-dependent linux-x64 (the project's RID), Release.
- `Compress-Archive -CompressionLevel Optimal` over the output, PDBs included.
- Each build ran from a fresh temporary worktree, removed afterwards with `scripts/worktree/Remove-WorktreeSafe.ps1`.

| Build | Compressed |
|---|---|
| master `cdd276e1bd` (fresh) | 45,223,957 bytes (43.13 MB) |
| task base `7e77716050` (rules branch, fresh) | 45,480,329 bytes (43.37 MB) |
| task 421 `ad2d0f009c` (fresh) | 45,494,836 bytes (43.39 MB) |

- **Delta against master: +270,879 bytes (+0.26 MB).** Almost all of it is the rules branch's work that is not yet on master.
- **This task's own delta, against its base: +14,507 bytes (+0.01 MB).**
- Well under the +5 MB per-task justification line and the 55 MB / 60 MB limits.
- `dotnet list package --vulnerable --include-transitive`: no vulnerable packages. No package was added or changed.
- Full ArchTests on the final code: **3440 / 3440** pass. The run before the review fixes also passed 3440 / 3440.

## Step 3: uac-r2 pass 1 (2026-12-12): FIX, small; all five conditions hold

### 3.1 F1, fixed: a removed external person was still assignable

- **The problem.** `ActiveContactsAsync` tested only `statecode = 0`. A person removed through `ExternalPersonRemovalService` stays active and stays in `matter.sprk_assignedtoexternal`. A map to `assignedToExternal` would therefore:
  - assign the Task to someone refused everywhere else;
  - skip task 404's internal fallback;
  - let To Do Rule 5 send them the "Assigned:" To Do.
  - No access was gained, but the deadline had no reachable internal owner and no warning.
- **The fix.** The same single state query now also requires `ContactBindingDecision.ExternalAccessRemovedOnColumn` (`sprk_externalaccessremovedon`) to be empty. The constant is reused, not copied.
- **Must-fire:** `AContactWhoseExternalAccessWasRemoved_LeavesTheSlotBlank_AndAssignedToFallsBackToTask404`. The slot is blank, the `contact_inactive_or_missing` warning names the slot and the contact id, and Assigned To falls back to task 404's rule.
- **Must-not-fire:** `AnExternalContact_IsAccepted_FromTheParentsColumn`. An active, unmarked contact is still assigned, and the state query carries the marker condition.
- The test fake answers the way Dataverse would: a marked contact is left out only when the query asks for the marker to be empty.

### 3.2 Filed (CLAUDE.md §8.5)

- **See #4189:** `AssignedToDefaults` never checks contact state or the removal marker, so the mapped path and the no-map path disagree about who may be assigned. (§2.8 recorded this as reported, not filed.)
- **See #4201:** To Do Rule 5 dedups "Assigned: {name}" by title across the whole system. It should be scoped to the source event.

### 3.3 Known limits added by uac-r2

- **K1. The assignee is copied at create.**
  - A later change of role on the matter leaves the old holder in the slot, so the old holder keeps contact-plane reach on that Task.
  - The FR-26 stale-stamp window (≤ 5 min) can take the old matter's people.
  - An optional live-root compare, as `RecordContainerResolver` does, could close both.
- **K2. A malformed `taskAssignment` section stops the whole run.** It fails closed (`task-assignment-unreadable`). Save-time validation keeps it out on the supported path.
- **K3, hand-off to 409b (refines §2.7 K3).**
  - On confirm, re-running `DecideAssigneesAsync` must fill ONLY slots that are still blank: a person may assign the held row while it waits, and condition 4 holds.
  - It must use the run's `state.SettingsVersion`.
  - The coordinator wires this as a separate small change after both merge.

### 3.4 Seeding proof and gates (pass-1 fix)

- **Seeding.** I removed the marker condition from `ActiveContactsAsync`, ran `EngineEventCreatorRoleAssignmentTests` and restored the file byte-exact (`cmp`).
  - With the condition removed: **2 failed / 48**. One is the must-fire test; the other is the must-not-fire test's assertion that the condition is in the query.
  - Restored: 48 / 48 pass.
- **Gates on the fix:**
  - BFF build: 0 warnings, 0 errors.
  - Unit filter `Rules|RecordCreation|SecureChildOwnership|AssignedToDefaults`: 5389 -> **5390**, all pass.
  - Format check on the two changed .cs files: exit 0.
  - Full ArchTests: **3440 / 3440**.
