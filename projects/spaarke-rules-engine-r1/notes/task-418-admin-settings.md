# Task 418 — Admin settings service (results)

Decisions are in `task-418-escalation-admin-marker.md` (owner decision 2026-12-11, points 1 to 5). This note records what was built, the
deviations, the gates, and what tasks 700 / 701 and the reviewer must do.

## What was built

| Piece | File |
|---|---|
| Docketing administrator marker (ADR-008 filter) | `src/server/api/Sprk.Bff.Api/Services/Rules/Admin/DocketingAdminMarker.cs` |
| Settings rows (DK-SETTINGS, versions) | `Services/Rules/Admin/DocketingSettingsStore.cs` |
| Checks (schema + release) | `Services/Rules/Admin/DocketingSettingsValidator.cs` |
| Propose / apply / seed / preview check | `Services/Rules/Admin/DocketingSettingsService.cs` |
| Audit event per change | `Services/Rules/Admin/AdminAuditWriter.cs` (EventIds 50560-50562) |
| Per-run settings version + gate snapshot | `Services/Rules/Admin/DocketingRunSettingsLoader.cs` |
| Routes | `Api/Rules/RulesAdminEndpoints.cs` (4 routes); marker added to both routes of `Api/Rules/RulesStoreEndpoints.cs` |
| DI | `Infrastructure/DI/RulesModule.Admin.cs` |
| Job wiring (401 hand-off) | `EvaluateActionJobHandler.SettingsVersionOfAsync` + `LoadGatesAsync` |
| Gate map per (rule, kind) (402 hand-off) | `Execution/Core/GatePolicy.cs` (`GateSettings.ByRuleKeyAndKind`, one line in `Effective`) |
| Deterministic settings ids | `Release/ReleaseManifestRow.cs` (`DocketingSettingsPolicyId`, `DocketingSettingsVersionIdFor(n)`; v1 = the H12b seeder's ids, pinned by a test) |
| Unversioned index reuse | `Store/CompiledIndexCache.cs` (`UnversionedSettings`, `ServesUnversioned`) |
| Embedded content | `Sprk.Bff.Api.csproj`: `settings.schema.json`, `rule.schema.json`, `default-settings.json` (linked) |
| Schema description fix | `content/docketing/schema/settings.schema.json` `gateOverrides` item: GatePolicy.Rank order, tightening only |

### Routes (all: `RequireAuthorization("SystemAdmin")` then `RequireDocketingAdministrator()`)

- `GET /api/rules/settings` — the version in force; the embedded defaults with `seeded: false` before the first change.
- `GET /api/rules/settings/versions/{versionId}` — one version; 404 `rules.settings.not_found` for any id that is not a DK-SETTINGS version.
- `POST /api/rules/settings/proposals` — body = the whole settings document; 201 `{proposalId, versionNumber, previewRequired}`.
- `POST /api/rules/settings/proposals/{versionId}/apply` — body `{previewId?}`; 200 `{versionId, versionNumber, replacedVersionId, settingsVersion}`.
- `POST /api/rules/releases`, `GET /api/rules/releases/current` — unchanged handlers, marker added.

### Marker

`prvReadsprk_RuleSimulation` (schema name casing; the probe compares ordinal-ignore-case), asked through
`CallerRecordAccessProbe.CallerPrivilegeAnswerAsync` with the caller's bearer token. Held: next. NotHeld: 403 `rules.admin.not_docketing_admin`
(reasonCode `sdap.access.deny.insufficient_privilege`). Faulted, an exception, or no probe registered: 403 `rules.admin.system_failure`
(reasonCode `sdap.access.error.system_failure`). The policy runs first, so a non-admin is 403 before the probe is asked.

### Settings flow

1. Propose: strict parse (no duplicate keys, at most 100,000 characters) → JSON Schema (settings + rule schema, embedded) → release checks →
   seed DK-SETTINGS if absent → create version N+1 (id = v5 UUID of `docketing-settings-policy-v{N+1}`; `sprk_inforcefrom` empty; author = caller's
   systemuser; owner from the resolver) → audit `SettingsProposed`.
2. Apply: proposal must be a DK-SETTINGS version, not already applied, numbered above the version in force and created after it was applied
   (else 409 `stale_proposal`) → re-check against the release applied NOW → when `profile`, `ruleApplicability` or `killSwitches` differ from the
   version in force, a preview is required → stamp proposal `inforcefrom` = now and old `inforceto` = now → move `sprk_currentversion`
   conditionally on the policy row version (DBConcurrency → undo both stamps, 409 `concurrent_change`) → `CompiledIndexCache.Invalidate` → audit `SettingsApplied`.
3. Preview check (`sprk_rulesimulation`): kind 100000002, status 100000002, domain Docketing, `sprk_settingsversion` = the proposal,
   `sprk_createdbyperson` = the caller, `sprk_completedon` set, not more than 1 minute in the future, and at most `PreviewValidity` (30 min) old.
   Missing id 400 `preview_required`; mismatch 400 `preview_invalid`; too old 400 `preview_expired`.
4. Seed: the policy is found by code AND the Docketing domain filter (re-checked per row); two rows = 503. Absent: create the policy with the
   seeder's id, version 1 from the embedded defaults (in force from 2026-01-01, the seeder's date), then the pointer (`SettingsSeeded`). A policy with
   no current version is completed only when it has the seeder's id (the seeder refuses the other case too). A create fault is re-read; never a second policy.

### Checks (DocketingSettingsValidator)

- `excludedRuleKeys`: unknown key 400 `unknown_rule`; Mandatory rule (any Mandatory member or a Mandatory watch) 400 `mandatory_rule`.
- `suppressedReminderSets`: a set used by a Mandatory member or watch 400 `mandatory_reminders`.
- `gateOverrides`: unknown rule 400; an `outcomeType` the rule has no gate for 400 `gate_scope_empty`; rank below the strictest covered gate 400
  `gate_looser_than_rule` (GatePolicy.Rank: Auto 0, Draft 1, Confirm 2, Manual 3 — so Confirm→Auto and Confirm→Draft are both 400).
  Covered gates are the evaluator's: members, watch, watch lapse Action (Auto), cycle schedule → CreateEvent; closure-group close gates, block close
  (Confirm if a Mandatory member, else Auto), watch close (quick Auto, else Confirm) → CloseEvent; gated outcomes by type.
- No release applied while the document names rule keys or reminder sets: 409 `no_release`. A release that is pending or unavailable: 503.

### Engine wiring

- `SettingsVersionOfAsync`: the id of the version in force; `"none"` when DK-SETTINGS does not exist or no settings service is registered
  (the evaluation unit rigs); unreadable/unusable settings → the run fails retryable with `rules.settings.unavailable` before evaluation.
- `LoadGatesAsync(settingsVersion)` runs at the start of `ExecuteAsync`, before anything is written, so a redelivery executes under the version its
  first delivery recorded. `GateSettings` is registered scoped from `DocketingRunSettingsLoader.Gates` in `RulesModule.Admin.cs` (after
  `RulesModule.Executor.cs`'s `TryAddSingleton(GateSettings.None)`; AddAdmin runs after AddExecutor).
- `outcomeType` → IntentKind: CreateEvent→CreateTask, CloseEvent and SupersedeEvent→CloseTask, UpdateField, CreateRecord, CreateFamilyMembers,
  Notify, Email→EmailDraft. An override with no outcomeType goes to `ByRuleKey` (every intent of the rule, RaiseRenewal included).
- Index: the compiled index does not depend on the settings, so an unversioned (`"none"`) load reuses the tenant's index of the same release and
  content whatever its settings version; a versioned load is never served another version's index. Without this the one-entry cache would rebuild
  every time a job (versioned) and an interactive / provenance / office-notice request (`"none"`) alternate.

## Deviations (for review)

1. **Handler edit beyond `SettingsVersionOf()`.** The method became `SettingsVersionOfAsync` (async; it reads Dataverse), its one call site awaits
   it and fails the run retryable when it returns null, and `ExecuteAsync` gained the `LoadGatesAsync` call (the resume path must apply the gates of
   the recorded version). `UnversionedSettings` now aliases `CompiledIndexCache.UnversionedSettings` (same value, pinned by a test).
2. **Files outside the brief's edit list:** `GatePolicy.cs` (the per-(rule, kind) map: without it an override limited to one outcome type cannot be
   applied), `ReleaseManifestRow.cs` (deterministic ids, the seeder's), `CompiledIndexCache.cs` (index thrash), `Sprk.Bff.Api.csproj` (embedding),
   `settings.schema.json` (description fix, decided).
3. **Audit is a structured log event**, not a table row (EventIds 50560-50562, ids only). The durable record of what changed and who authored it is
   the immutable version row (`sprk_authoredby`, `sprk_inforcefrom`, `sprk_inforceto`), as the Ontology change history does. Known limit: who
   applied a version (as opposed to who authored it) and with which preview is only in the log.
4. **Preview requirement trigger** is `profile`, `ruleApplicability` or `killSwitches` differing from the version in force (the sections that can
   switch rules or engine parts off). The notes say "a disable"; this is the reading used.

## Undecided / hand-offs (not done here)

- **`ruleApplicability.entries` semantics.** The schema says a bulk disable "never reaches a Mandatory rule (service check, 400)" and "most specific
  scope wins (the precedence table of Helios review R14 is task 418's acceptance test)". The notes do not decide whether a bulk entry that covers
  Mandatory rules is a 400 or is applied minus the Mandatory rules, and nothing in the engine applies applicability, profile or kill switches yet.
  The validator does not refuse bulk entries. Owner / later task.
- **Engine-time application** of profile, applicability, kill switches, reminders suppression, severity overrides: not built (only gates are wired).
- **Remaining schema "service checks"** not built: `pinnedRelease` exists, field allow-list (task 404), `severityOverrides` registry, recordScope client resolve.
- **A new release is not re-checked against the settings in force** (a later release could make an excluded rule Mandatory). The engine-time
  application must ignore an exclusion of a Mandatory rule.
- **Interactive path** (`InteractiveRulesService`) still records `"none"` and applies no gate overrides; it now shares the job's index (no thrash).
- **By-version report route** (`RulesProvenanceEndpoints.cs`, 419): its ledger text says 418 adds the marker; not in this brief, not added.

## Tasks 700 / 701

- **700 (live, owner's yes per step):** create the security role **Docketing administrator** on DEV and in SpaarkeMaster: Organization-depth
  Read on `sprk_rulesimulation` (privilege `prvReadsprk_RuleSimulation`) and nothing else docketing-specific; no other role gets any privilege on
  `sprk_rulesimulation`. Assign it to the people who also hold the BFF Admin or SystemAdmin app role. Until then every docketing admin route
  (settings AND `/api/rules/releases`) answers 403 to everyone except Dataverse System Administrators (who hold every privilege).
- **701 (smoke):** on DEV, a platform admin WITHOUT the role gets 403 `rules.admin.not_docketing_admin` on `GET /api/rules/settings` and
  `GET /api/rules/releases/current`; WITH the role gets 200 (settings) / 200 or 404 `rules.release.none_applied` (releases).

## Gates

All local; no DEV/Azure call. Rigor FULL. `/conflict-check` not run (sub-agent; the caller runs it at merge). Ledger count: 167 here (166 + the
new `RulesAdminEndpoints.cs`); a count conflict with parallel branches at merge is expected.

- **BFF build:** 0 warnings, 0 errors.
- **Rules unit + auth tests** (`dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules`): 2654 passed, 0 failed (final run after every fix and after the mutation files were restored). The first full run
  found 14 failures caused by this change and fixed: the 4 admin handlers took services without `[FromServices]` and minimal APIs inferred a body,
  which broke every host that maps `MapRulesEndpoints` (11 `HeldChangeAcceptAuthTests` cases plus the admin source test's repo-root lookup).
- **Full ArchTests:** first run 5 failed / 3411 passed; all five were this change and are fixed (re-run of the affected classes: 257/257):
  - ADR-010: a `*Settings` type must be an options POCO, so the scoped run-settings service is now `DocketingRunSettingsLoader`.
  - ADR-038 B3: the DI test asserted `NotBeNull`; it now exercises the resolved loader.
  - 082d current-version ratchet: the guard did not know the task-302 helpers `RuleDomains.AddDomainFilter` / `IsDomainRow` (the store uses
    both). Added them to the guard's set, with two must-not-fire controls; the existing must-fire controls are unchanged.
  - 188 r4e generic writers: `DocketingSettingsStore::MovePointerAsync` listed (writes `sprk_policy.sprk_currentversion` only).
  - 146 child-record census: `DocketingSettingsService.cs` `sprk_policy` 1 and `sprk_policyversion` 1, both Routed (IRecordOwnershipResolver,
    refusal 403 `owner_unresolved`, nothing written).
- **`dotnet format whitespace --verify-no-changes`** on every changed C# file: clean.
- **Mutation proofs** (one build, six mutations, then every file restored from a copy; filter Rules.Admin + AdminAuthTests + ReleaseImportAuthTests,
  17 failed / 100 passed under mutation):
  - Marker lets NotHeld through → the 4 "platform administrator WITHOUT the docketing privilege" settings cases fail.
  - `RulesStoreEndpoints.cs` back to HEAD (no marker) → the releases marker must-fire cases (4) and the ADR-008 source test fail.
  - Preview age check disabled → the 31- and 600-minute expired-preview cases fail.
  - Per-(rule, kind) gate lookup broken → `A_rule_and_kind_override_tightens_only_that_kind_of_that_rule` fails.
  - Cache unversioned reuse off → the reuse test and the two apply/cache-drop tests fail.
  - Handler ignores the settings loader (the old behaviour: records "none", no gates) → both `EvaluateActionSettingsTests` fail.
- **Publish size** (BFF Hygiene §10 + NFR-01): `dotnet publish -c Release`, framework-dependent linux-x64, Release, `Compress-Archive -CompressionLevel
  Optimal` (PowerShell 7) over the publish folder, PDBs included; both sides from clean exports at short scratch paths. Master b5b356aade (the
  merge-base): 45,193,430 bytes; branch: 45,385,646 bytes; **delta +192,216 bytes (+0.19 MB)**. Uncompressed: `Sprk.Bff.Api.dll` +512,000,
  `.pdb` +79,512; no new files (188 = 188). No package added.
- **CVE:** `dotnet list package --vulnerable --include-transitive` for Sprk.Bff.Api: no vulnerable packages.
- **Placement:** BFF, per the design's placement section and `.claude/constraints/bff-extensions.md` (admin surface of an existing BFF module; no
  new package, no new hosted service).
