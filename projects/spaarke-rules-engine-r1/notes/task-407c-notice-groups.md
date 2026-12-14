# Task 407c: notice groups for team notices

Follows 407a (`notes/task-407a-notify.md`). Branch `work/spaarke-rules-engine-r1-t407c`, based on `3ffe04c308` (master plus 407a). Owner decision 2026-12-13 and the uac-r2 required design, now an amended platform rule (round 2 item 9 "no fan-out to a team", Path B): a rules notice may go to an admin-managed NOTICE GROUP.

## Design

| Piece | Where | What |
|---|---|---|
| Identification | settings `noticeGroups.groups` (`content/docketing/schema/settings.schema.json`) | `{ "role": "ANNUITY_TEAM", "teamId": "<guid>" }`, one entry per team role code. Optional, closed, at most 50 entries. Saved only through the docketing settings service (task 418: admin marker, versioned, audited). |
| Save checks | `DocketingSettingsValidator.CheckNoticeGroups` | A role is named once (`rules.settings.duplicate_notice_group`); never a person role code (`rules.settings.notice_group_person_role`; the schema's upper-case `code` pattern already refuses it). The validator reads no Dataverse. |
| Snapshot | `DocketingRunSettingsLoader.NoticeGroupsOf` → `GateSettings.NoticeGroups` (`NoticeGroupSettings`) | Rides on the per-run settings snapshot exactly as task 421's assignee overrides do. A section that does not read fails closed (`notice-groups-unreadable`), never an empty snapshot. |
| Team rule | `Outcomes/Notify/NoticeGroups.cs` (static) | App-only reads at every delivery: the team, its roles (top 1), its members (through `teammembership`, top `MaxMembers + 1`, ordered by systemuserid). |
| Delivery | `NotifyHandler.ApplyGroupAsync` / `FallBackAsync` / `CoveredByOtherIntentsAsync` / `DeliverAsync` | A team role code mapped in the settings (and not a person role code) takes the group path; everything else is the 407a path, unchanged. |

### What a notice group is (the eligibility rule, fail closed)

A user-created **Access team** (`teamtype` = 1). Dataverse lets an Access team neither own a row nor hold a security role ("An access team doesn't own records and doesn't have security roles assigned", Microsoft Learn, *Use access teams and owner teams*), so "grants nothing" is the platform's own rule. The BFF re-checks it at every delivery:

| Check (in order) | Outcome word | Notes |
|---|---|---|
| `isdefault` not false, or the name is a uac-r2 security owner team | `security-team` | Names: `SecureRecordOwnerTeam.OwnerTeamName`, `RestrictedContentOwnerTeam.OwnerTeamName`, `ProductContentOwnerTeam.OwnerTeamName` (configured or default), case-insensitive. |
| `teamtype` is not 1 (or unreadable) | `not-access-team` | Every uac-r2 security team is an Owner team (0), so this refuses them structurally even under a renamed configuration. Entra group teams (2, 3) are refused too: their membership is not admin-managed in Dataverse. |
| `systemmanaged` not false | `system-managed` | A record access-team template's per-record team. |
| any `teamroles` row | `has-role` | Belt and braces over the platform rule. |
| a live share: a `principalobjectaccess` row whose principal is the team and that grants a right | `has-share` | uac-r2 pass 1 F1. An Access team IS a share target: a record shared with the group would give every member access through the group itself, and `CheckAsync` would then pass on that very access. A read fault (or no collection) is Unreadable: retried, fallback only on the final delivery. |

Ineligible → `rules.notify.group_ineligible`, falls back (see below). The team's members are not read.

#### The share read (F1), exactly

`NoticeGroups.SharesQuery(teamId)`, app-only through `IGenericEntityService.RetrieveMultipleAsync`, made after the roles read and before the member read:

```xml
<fetch top="1" no-lock="true">
  <entity name="principalobjectaccess">
    <attribute name="principalobjectaccessid" />
    <filter>
      <condition attribute="principalid" operator="eq" value="{teamId}" />
      <filter type="or">
        <condition attribute="accessrightsmask" operator="gt" value="0" />
        <condition attribute="inheritedaccessrightsmask" operator="gt" value="0" />
      </filter>
    </filter>
  </entity>
</fetch>
```

Web API form (the one `scripts/Test-NoticeGroups.ps1 -Verify` sends; `-ShowQueries -TeamId <id>` prints it offline):
`GET principalobjectaccessset?$select=principalobjectaccessid&$filter=principalid eq {teamId} and (accessrightsmask gt 0 or inheritedaccessrightsmask gt 0)&$top=1`.
A row → `has-share`. A revoked share can leave a zero-mask row behind; the mask filter keeps it from refusing the team (must-not-fire test). Not probed against DEV by this task (the coordinator runs the read-only DEV probe).

### Members

- Each member must be an enabled person under THE eligibility rule (`InternalShareEndpoints.ClassifyEligibility`, `rootIsRestricted: false`, as `ContactUserRepresentation` applies it). Otherwise: `rules.notify.group_member_ineligible`, counted `notice-group-member-ineligible`, not written.
- Every other member runs the SAME per-recipient pipeline as a 407a recipient (`DeliverAsync`, extracted unchanged from `ApplyAsync`): delivered-row lookup (P3, skip only) → external skip (a read fault counts as external) → `CheckAsync` on the record the notice names (the role record: core record, else the source Action) → outbox row under `OutboxRowIdFor(intent, member)` (duplicate = delivered) → ping. Transient faults throw `NotifyTransientFaultException` (the run is retried; delivered members are found by the lookup); on the final delivery they are coded, counted drops.
- Intent outcome: Done when at least one member was delivered or covered by another intent; otherwise `Refused(rules.notify.group_none_delivered)`.

### Dedupe against the other recipients

A member (or the fallback paralegal) who is the resolved person of ANOTHER Notify intent of the SAME rule in the same plan, whose role is a person role (closed map, not the external role) and whose effective gate (`GatePolicy.Effective` under the run's settings) is Auto, is skipped: `rules.notify.group_member_duplicate`, counted `notice-group-duplicate`. That person gets exactly one notice, from the person intent. A role that does not resolve covers nobody (a possible second notice is preferred to a lost one).

### Size cap

SUPERSEDED by the owner decisions of 2026-12-13 (below): the cap is the setting `noticeGroups.maxMembers` (default 50, hard maximum 500), and a group over it falls back. Originally: `NoticeGroups.MaxMembers` = 50, the member read asked for 51, and 51 refused the whole group (`Refused(rules.notify.group_too_large)`, counted `notice-group-too-large`, no row, no fallback). Never truncated, then or now.

### Fallback (Assigned Paralegal 1, the 421 code `assignedParalegal1`)

| Group state | Code (logged with the outcome word) | Counted | Then |
|---|---|---|---|
| no team has the id | `rules.notify.group_missing` | `notice-group-fallback` | fallback |
| ineligible (table above) | `rules.notify.group_ineligible` | `notice-group-fallback` | fallback |
| no member, or no enabled person | `rules.notify.group_empty` | `notice-group-fallback` | fallback |
| a read faulted, not the final delivery | `rules.notify.group_unreadable` | not counted | throw: the run is retried |
| a read faulted, the final delivery | `rules.notify.group_unreadable` | `notice-group-fallback` | fallback |
| over the cap | `rules.notify.group_too_large` | `notice-group-too-large` | refused, NO fallback |

The fallback resolves `assignedParalegal1` through `NotifyRecipients.ResolveAsync` and runs `DeliverAsync`: the same gates, the same retry rule, the same codes (`recipient_unresolved`, `access_refused`, ...). Its row id is `OutboxRowIdFor(group intent, paralegal)`. The intent outcome is the fallback's.

### Unchanged (must-not-fire tests pin them)

- A team role code with no settings mapping is `rules.notify.role_not_in_map` (407a); nothing is read.
- A person role code is never a group, even if a settings body maps it.
- The 407a path, codes and tests are unchanged (`NotifyHandlerTests` 41+ and `NotifyOutcomeSeamTests` all pass). `NotifyHandler`'s constructor gains `GateSettings` and `IConfiguration`, both registered in the host (the rules module and the host builder); the 407a seam world and `NotifyHandlerStandIns` register an empty `IConfiguration`.

## Section 11 answers (CLAUDE.md)

- **Existing:** `NotifyRecipients` (one person per role), the uac-r2 owner-team helpers (`SecureRecordOwnerTeam` and siblings: teams that GRANT access, never recipient lists), task 421's settings home (`taskAssignment`), and #4240's communication team fan-out (a branch, not on master; it fans to an owner team).
- **Extension:** the settings body gains one optional section beside `taskAssignment`, read by the same loader onto the same snapshot (no new registration, store, endpoint or column); `NoticeGroups` is a static reader beside `NotifyRecipients`, because a team has no contact column; every member then runs the existing per-recipient pipeline.
- **Cost of doing nothing:** a team role notice (content: 6 `ANNUITY_TEAM`, 3 `DOCKETING_TEAM`) reaches nobody (`role_not_in_map`).

## Schema decisions and open owner questions

No Dataverse column, table, option or solution component is added. A notice group is identified by the settings mapping (role code → team id) plus the platform's own team type (Access). Open questions (all answered by the owner on 2026-12-13; see "Owner decisions 2026-12-13" below):

1. **Settings mapping vs a team marker.** The mapping lives in the docketing settings (customer-administered, versioned, audited). The alternative is a marker column on `team` (for example `sprk_noticegrouprole`) so a team declares itself; not built (no column without the owner). Keep the settings mapping?
2. **Access team as the type.** A notice group must be a user-created Access team. An existing Owner team with no role and no row can be converted (`ConvertOwnerTeamToAccessTeam`, one-way). Agree?
3. **Cap of 50.** A constant, not a setting. Right number, and should it be a setting?
4. **Too large: refuse with no fallback.** The brief says empty or unreadable falls back; a group over the cap is refused outright (the cap is a misconfiguration to fix, and the fallback would hide it). Fallback instead?
5. **Ineligible falls back.** A team that may not be a notice group (security team, Owner team, role, system-managed) falls back to the paralegal rather than dropping the notice (a deadline notice still reaches a person; the team's members get nothing). Agree?
6. **Unmapped team role.** A team role code with no notice group stays `role_not_in_map` (407a) and does NOT fall back to the paralegal. Should it fall back too?
7. **Group vs group dedupe.** Dedupe covers person-role intents of the same rule. Two group intents of one rule whose teams share a member give that member two notices (two intents, two rows). Content today has no rule with two team roles; extend if needed.
8. **Save-time team check.** The settings validator does not read Dataverse, so a wrong team id is caught at delivery (falls back, coded) and by `-Verify`, not at save. A save-time check would need the settings service to read the team.

## Guards

| Guard | Enforced by | Must-fire / must-not-fire |
|---|---|---|
| A notice group type is named only in the Notify folder, `GatePolicy.cs` and the loader | ArchTest `NoticeGroupGrantsNothingGuardTests.NoticeGroupTypes_AreNamedOnlyInTheAllowedFiles` (Roslyn, code only) | `NoticeGroupNames_Controls` |
| Those files write no owner, share, team, membership or role (no `"ownerid"`, `"owningteam"`, `@odata.bind`, `EntityReference` to a team, write call on a team table, Assign/Associate/GrantAccess/ModifyAccess/AddMembersTeam/... request) | `TheNoticeGroupFiles_WriteNoOwnerOrTeam` | `GrantingWrites_MustFire` (12 shapes), `GrantingWrites_MustNotFire` (the reads NoticeGroups makes, the outbox write, a comment) |
| The outbox row's owner is a systemuser | `TheOutboxOwner_IsASystemUser` | — |
| No solution file declares a team, team template or team-role association | `NoSolution_DeclaresATeamRole` | `SolutionAndSettings_Controls` |
| No shipped settings body (`content/docketing/settings/**`, the file the BFF and the provisioning seeder embed) carries a `noticeGroups` section: a team id is an environment's own (uac-r2 pass 1 F4a replaced the earlier, vacuous "shipped team id named nowhere else" test) | `NoShippedSettings_CarryNoticeGroups` | `SolutionAndSettings_Controls` (a section with groups, an empty one, a null one fire; a body without, or a mention in a value, do not) |
| A live team grants nothing: Access type, not default, not system-managed, not a uac-r2 security team name, zero roles, zero owned rows (UserOwned tables only: an Access team cannot own a row, so this is belt and braces), zero live shares (`principalobjectaccess` with a granting mask; a revoked zero-mask row does not fail, uac-r2 K3) | `scripts/Test-NoticeGroups.ps1 -Verify` (read-only; `-InputJson` offline judge) | `tests/scripts/Test-NoticeGroups.Tests.ps1`: 1 pass, 12 must-fire (one per check, incl. the three security names and a passed configured name), 5 UNKNOWN-never-PASS, missing team, no-team exit 1, usage exit 2 |
| Delivery-time eligibility (each security team, Owner and Entra types, system-managed, role, default team, configured name) | `NoticeGroups.IneligibleOutcome` + unit theory `AGroupThatCannotBeUsed_FallsBackToTheParalegal` | 13 cases; seam `ASecurityTeam_IsNeverUsed` (members never read) |

No ratchet baseline: the guards find no existing violation.

## Tests

| Test | Location | Count |
|---|---|---|
| `NoticeGroupNotifyTests` | `tests/unit/.../Rules/Execution/Outcomes/Notify/` | 44 (cases incl. theories; +9 in uac-r2 pass 1) |
| `NoticeGroupSeamTests` (real `AddRulesModule`, `PlanExecutor`, registry, handler) | `tests/integration/seam/Rules/` | 5 |
| `DocketingRunSettingsLoaderTests` | `tests/unit/.../Rules/Admin/` | +2 facts, +7 must-fire cases |
| `DocketingSettingsValidatorTests` | `tests/unit/.../Rules/Admin/` | +1 must-not-fire, +4 schema must-fire cases, +2 service must-fire |
| `NoticeGroupGrantsNothingGuardTests` | `tests/Spaarke.ArchTests/` | 9 |
| `Test-NoticeGroups.Tests.ps1` (Pester) | `tests/scripts/` | 22 |
| Schema examples | `content/docketing/schema/examples/`: `settings.valid.notice-groups.json`, `settings.invalid.notice-group-person-role.json`, `settings.invalid.notice-group-team-name.json` (+ manifest rows) | 3 |

## Gates

| Gate | Result |
|---|---|
| Format (`dotnet format whitespace --folder --include` the 13 changed C# files, `--verify-no-changes`) | clean (line endings normalised to CRLF first) |
| Build `src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Filtered unit `Rules\|Notify\|Outbox\|NoticeGroup` (incl. the seam tests, which compile into Sprk.Bff.Api.Tests) | 3882 passed, 0 failed |
| Seam through the real executor (`NoticeGroupSeamTests`, 5; `NotifyOutcomeSeamTests` unchanged) | pass |
| Full ArchTests | 3459 passed, 0 failed |
| Full unit suite | 65310 passed, 2 failed, 47 skipped (35 min, machine shared with other sessions). The 2 failures are outside this change (ProvisionProjectIdempotencyTests timeout case; ChatMessageStreamingContractTests model-throws case); both classes re-run alone pass 62/0: timing flakes under load |
| Pester `tests/scripts/Test-NoticeGroups.Tests.ps1` (Pester 5) | 20 passed, 0 failed |
| Publish size (`dotnet publish -c Release`, zipped; `git archive` of each commit into `C:\tmp`) | base 3ffe04c308 45,319,636 B; branch fe30a1ba4f 45,327,711 B (**+8,075 B**); origin/master 263989db3a 45,325,471 B; 185 files each |
| Packages | no csproj or package change |
| Content ajv CI (`scripts/ci/rules-content-ajv.cjs`) | NOT run locally (ajv 2020 and ajv-formats are not installed; installing needs a download). The schema and the three new examples are checked by the BFF JsonSchema.Net `CheckShape` tests (the validator theory above). CI runs ajv. |

## Seeding (each break applied to a copy, the named tests run, the file restored)

| Seed | Break | Tests run | Result |
|---|---|---|---|
| S1 | security team name check off | NoticeGroup (40) | 4 failed |
| S2 | Access-team rule off | NoticeGroup | 3 failed |
| S3 | size cap off | NoticeGroup | 2 failed |
| S4 | has-role check off | NoticeGroup | 1 failed |
| S5 | member eligibility ignored | NoticeGroup | 1 failed |
| S6 | dedupe off | NoticeGroup | 3 failed |
| S7 | fallback becomes a refusal | NoticeGroup | 18 failed |
| S8 | unreadable never retried | NoticeGroup | 4 failed |
| S9 | loader ignores noticeGroups | loader + NoticeGroupSeam (41) | 8 failed |
| S10 | validator duplicate-role check off | validator (52) | 1 failed |
| S11 | an `"ownerid"` = team write added to NoticeGroups.cs | ArchTest guard (9) | 1 failed |

The first S7 form (an unconditional return) did not compile (CS0162 under warnings-as-errors) and was re-run as a runtime condition. The guard's own must-fire fixtures (12 write shapes, 3 type names, 3 solution shapes, a shipped team id) and the Pester must-fire cases are the remaining seeds.

## uac-r2 pass 1 (FIX) and its answers

The questions this section asked are answered by the uac-r2 pass 1 review (relayed by the coordinator; the review's own text is the record):

1. The eligibility rule: no finding raised against it.
2. Shares: the BFF must refuse a team with a live share at every delivery. Done (F1, above): `has-share` → fallback, coded and counted; a read fault is Unreadable.
3. Owned rows: `-Verify` only. An Access team cannot own a row; `-Verify` counts UserOwned tables only and says so (K3).
4. The premise was wrong (F4b): nothing passes a per-call `requested` gate today. `PlanExecutor` takes every gate from `GatePolicy.Effective(intent, _settings)` (`PlanExecutor.cs` :123, :135, :358), as the dedupe does, so the dedupe and the executor agree. On the INTERACTIVE path the `GateSettings` the executor and `NotifyHandler` get are resolved before the settings load (the existing known limit K1, `InteractiveRulesService.cs` ~:296, a precondition of enabling commit), so `GateSettings.NoticeGroups` is EMPTY there: a team role notice committed interactively ends `rules.notify.role_not_in_map` (407a), not delivered to the group and not falling back. The job path loads the settings first and is not affected.
5. The member's access check on the record the notice names: no finding raised against it.
6. Operations: run `scripts/Test-NoticeGroups.ps1 -Verify` after ANY notice group change in an environment AND on a schedule.

Fixed in pass 1 (one commit):

| Finding | Fix | Tests |
|---|---|---|
| F1: delivery never checked shares | `NoticeGroups.SharesQuery` after the roles read: a live share → Ineligible `has-share` → fallback; a fault or no collection → Unreadable (retry; fallback on the final delivery) | unit: query shape; `has-share` and `has-inherited-share` fall back (must fire); a zero-mask row does not (must not fire); the share read faulting and returning no collection are retried; seam `ASharedTeam_IsNeverUsed` (members never read) |
| F4a: the shipped-team-id ArchTest was vacuous (no shipped settings name a group) | replaced by `NoShippedSettings_CarryNoticeGroups` (and both embeds point at the scanned file) | must-fire and must-not-fire controls in `SolutionAndSettings_Controls` |
| F4b: notes | Q4 and the interactive path, above | — |
| K2: each retry recounted the group's drops | `NotifyHandler.PendingCounts`: the fallback, member-ineligible, duplicate, too-large and every member's own refusal (external, access, owner-read, final outbox failure) are held and counted only when the intent SETTLES on this delivery; an attempt that throws for a retry counts nothing. The shared `NotificationOwnerRefusal` report helpers gained an optional `count` (default true: every other producer unchanged). | `AMemberFaultRetried_CountsEachMemberDropOnce`, `AFallbackRetried_IsCountedOnce`, `ASettledIntent_CountsItsDropsAtOnce` (must not fire) |
| K3: `-Verify` failed on revoked zero-mask shares | the mask filter on the share read; the owned-row check documented as UserOwned only | Pester: the share read carries the mask filter; the reads shown (`-ShowQueries`, offline) |
| K5c: the upper-case person codes were accepted as notice group roles | `DocketingSettingsValidator.UpperCasePersonRoleCodes` (RESPONSIBLE_ATTORNEY, CLIENT_CONTACT and the upper-case spelling of the six person roles) → `rules.settings.notice_group_person_role` | 8 must-fire cases (schema-valid, refused by the service), 3 must-not-fire (ANNUITY_TEAM, DOCKETING_TEAM, RESPONSIBLE_ATTORNEY_TEAM) |

Pass 1 gates: format (the 8 changed C# files) clean; BFF build 0 warnings 0 errors; filtered unit `Rules|Notify|Outbox|NoticeGroup` (incl. seam) 3903 passed 0 failed; full ArchTests 3459 passed 0 failed; Pester 22 passed 0 failed.

Pass 1 seeding (break applied to a copy, tests run, file restored):

| Seed | Break | Tests run | Result |
|---|---|---|---|
| P1 (F1) | the share check off | NoticeGroup (50) | 3 failed |
| P2 (F1) | the mask filter dropped from the share read | NoticeGroup | 2 failed |
| P3 (K2) | drops counted at once again | NoticeGroup | 2 failed |
| P4 (K5c) | the upper-case person code check off | validator (63) | 8 failed |
| P5 (F4a) | a `noticeGroups` section added to `default-settings.json` | ArchTest guard (9) | 1 failed |
| P6 (K3) | the mask filter dropped from the `-Verify` share read | Pester (22) | 1 failed |

Accepted known limits (uac-r2 pass 1):

- **K1:** the dedupe skips a member a person intent of the same rule covers even when that person intent is not (yet) delivered: if the person intent is then refused or faults for good, that member gets no notice from either. An issue will be filed (by the coordinator).
- **K2 residual (counting):** an intent that SETTLED is re-applied when a LATER intent of the plan faults the run (the executor resumes claims held by the run); its drops are then counted again, as 407a's settled person refusals are. Not in K2's scope; recorded.
- **K4:** outbox row ids are predictable (name-based over intent and recipient), up to 50 per intent. The #4168 role `-Verify` is a PRE-DEPLOY step in every environment.
- **K5a, K5b:** accepted as known limits in the pass 1 review (their text is the review's; not restated here).

### Accepted known limit (uac-r2 pass 2)

- The share check runs once per delivery, before the members are read. It is not re-run between members within one delivery: a share granted to the team in that millisecond window is not seen by that delivery. The next delivery reads it, finds the team ineligible, and falls back.

### uac-r2 pass 2 (ACCEPTED at 5760d920a1, two conditions)

1. **Runtime twin of K5c.** `DocketingRunSettingsLoader.NoticeGroupsOf` throws `notice-groups-unreadable` (the run fails closed) when a key is in `DocketingSettingsValidator.UpperCasePersonRoleCodes`: a body edited outside the settings service cannot map RESPONSIBLE_ATTORNEY (or another person code) to a team. Tests: 3 must-fire cases (RESPONSIBLE_ATTORNEY, CLIENT_CONTACT, ASSIGNED_PARALEGAL_1) and 1 must-not-fire (RESPONSIBLE_ATTORNEY_TEAM is read). Seed (check removed): 3 failed.
2. **Pre-configuration runbook.** See the next section. It is also in the project runbook, `notes/task-700-dev-apply-plan.md` (the project has no other deploy doc).

Pass 2 gates: format clean; BFF build 0 warnings 0 errors; filtered unit `NoticeGroup|DocketingRunSettingsLoader|DocketingSettings` 198 passed 0 failed; full ArchTests 3459 passed 0 failed.

## Before any notice group is configured in an environment (uac-r2 407c pass 2 condition 2)

Run these, in order, in the environment BEFORE its docketing settings first name a notice group (`noticeGroups.groups`), and send the results to the security reviewer. Each is read-only. If the share read turns out wrong in an environment, the BFF fails closed: the read faults, the group is `rules.notify.group_unreadable`, the run is retried, and the final delivery falls back to Assigned Paralegal 1, coded and counted. No member is ever notified through an unchecked team.

1. **The SDK share read, as the BFF app identity.** Run one read-only probe of `NoticeGroups.SharesQuery(teamId)`: a `QueryExpression` on `principalobjectaccess`, top 1, `principalid = {teamId}` and (`accessrightsmask > 0` or `inheritedaccessrightsmask > 0`). Run it through the BFF's app identity (the `IGenericEntityService` app-only path), against one access team and one team with a known share. The 2026-12-13 DEV probe sent the Web API form with a delegated token. That proved the query's shape, not the app user's read of `principalobjectaccess` or the SDK form. Expect: no fault; a row for the shared team; none for the other.
2. **`pwsh ./scripts/Test-NoticeGroups.ps1 -Verify -EnvironmentUrl <url> -TeamId <team id>[,...]`** for every team about to be configured (or without `-TeamId` once the settings name them). Expect `VERIFY notice groups: PASS`. Re-run after ANY change to a notice group, and on a schedule.
3. **The #4168 role `-Verify`:** `pwsh ./scripts/Set-FeatureRolePrivileges.ps1 -EnvironmentUrl <url> -Verify`. Spaarke Core User must have neither `prvCreatesprk_notificationoutbox` nor `prvAssignsprk_notificationoutbox`. The outbox row ids are predictable (K4) and the delivered-row lookup trusts a row found at its id. This is also 407a's pre-deploy condition in every environment.


## Noticed, out of scope (not fixed here)

- **Content person role codes never resolve.** The content's Notify recipient roles are upper-case codes (`rule.schema.json $defs/code`: `RESPONSIBLE_ATTORNEY` in 8 rules, `CLIENT_CONTACT` in 2), while the 407a person map (`TaskAssigneeRoles.ColumnByRole`) is camelCase (`responsibleAttorney`, ...). As shipped, those notices are `role_not_in_map`, and the dedupe in this task only meets a person intent whose role is in the map. Needs an owner decision (map the content codes in `TaskAssigneeRoles`, or change the content); likely a follow-up issue against 407a.
- The `DocketingSettingsValidator` reads notice groups (not their types), so it is not in the guard's allowed list and names no notice group type.

### DEV probe of the share query (2026-12-13, read-only)

The SHARES query (`principalobjectaccessset?$select=principalobjectaccessid&$filter=principalid eq <team> and (accessrightsmask gt 0 or inheritedaccessrightsmask gt 0)&$top=1`) ran against spaarkedev1 for all 22 teams: 18 owner teams (teamtype 0) and 4 access teams (teamtype 1). There were no errors, and 8 teams returned a share row. The query is valid on DEV, and the filter on both masks is accepted. It was run with the operator's delegated az CLI token, not the BFF app identity, so it validates the query's shape, not the app user's read privilege on principalobjectaccess. That privilege is the platform's (the app user is System Administrator on DEV).

## Owner decisions 2026-12-13 (the eight open questions), and what changed

| # | Decision | Built |
|---|---|---|
| 1 | Groups are set up in docketing settings; no Dataverse column | As built (no change) |
| 2 | Access teams only | As built (no change) |
| 3 | Cap 50, adjustable in settings | `noticeGroups.maxMembers` (settings schema: integer, minimum 1, maximum 500, default 50). `NoticeGroupSettings.MaxMembers` carries it to `NoticeGroups.ResolveAsync`, which reads at most cap + 1 members |
| 4 | Over the cap falls back to `assignedParalegal1`, coded and counted | `NoticeGroupStatus.TooLarge` → `FallBackAsync` with `rules.notify.group_too_large` (outcome `too-large`), counted `notice-group-fallback`. Never truncated. The `notice-group-too-large` reason is removed |
| 5 | Ineligible falls back | As built (no change) |
| 6 | A team role with no group configured falls back, coded and counted | A closed notice team role code (`RuleNoticeTeamRole`) with no mapping → `ApplyUnconfiguredAsync` → `FallBackAsync` with the new code `rules.notify.group_unconfigured` (outcome `unconfigured`), counted `notice-group-fallback`; no team read. A code outside the closed list stays `rules.notify.role_not_in_map` (407a) |
| 7 | A member in two of one rule's groups gets one notice | `CoveredByOtherIntentsAsync` also covers the recipients of every EARLIER (ordinal `IntentId`) Auto notice team intent of the same rule. Those recipients are its group's enabled members, or its fallback person when the group cannot be used or is not configured. A group read that faults covers nobody. Exactly one of two group intents delivers a shared member; the later one logs `group_member_duplicate`, counted `notice-group-duplicate`. Two fallbacks to the same paralegal give one notice |
| 8 | A wrong team id is caught at save | `DocketingSettingsValidator.CheckNoticeGroupTeamsAsync` is called from `DocketingSettingsService.CheckAsync`, so it runs on propose and on apply. It reads each mapped team app-only through `NoticeGroups.ResolveAsync`, with the same reads and eligibility rules as delivery. Outcomes: missing → 400 `rules.settings.notice_group_team_missing`; ineligible → 400 `rules.settings.notice_group_team_ineligible` (the outcome is in the message); unreadable → 503 `rules.settings.notice_group_team_unverified` (nothing saved). A definite answer wins over an unreadable one. An empty or over-cap group is saved, because membership changes without a save and delivery falls back for both |

**Limit of the dedupe (uac-r2 PR fix 3).** "A second notice is preferred to a lost one" holds only when the dedupe's own prediction read faults. The prediction cannot see the earlier intent's timing-dependent gates, which can drop a shared member: a final-delivery outbox fault, an identity read fault, an access check that cannot be answered, a group fault that turns into its fallback, or a member added after the earlier intent settled. In those cases the later intent skips the member as `group_member_duplicate`, and the member gets no notice from either intent. The drop is not silent: the earlier intent codes and counts it on its own delivery.

**Hard maximum (uac-r2 condition a): 500** (`NoticeGroups.HardMaxMembers`). 500 is the bound because:
- the member read stays one page (TopCount 501, far under Dataverse's 5,000-row page);
- each member costs about four reads and one write in one delivery;
- a larger list belongs in a distribution list.

Where it is enforced:
- **Schema and settings service:** `maximum: 500`; 501, 0, 2.5 and "50" are refused at save.
- **Run loader:** `NoticeGroupsOf` refuses a non-number, a fraction, or a value < 1 or > 500 with `notice-groups-unreadable`, fail closed. 50.0 reads as 50, as the schema's `integer` does.
- **Resolver:** `NoticeGroups.ResolveAsync` clamps to 1..500 again, so no path reads more than 501 members.

**Admin guidance: the save-time check and unrelated edits.** The check runs on every save of the settings, not only when `noticeGroups` changes. While a mapped team is ineligible (it gained a role or a share, or was converted) or cannot be read, EVERY settings save is refused: 400 `notice_group_team_ineligible`, or 503 `notice_group_team_unverified`. That includes edits unrelated to notice groups. To unblock, fix the team, or remove that mapping from `noticeGroups.groups`; a save without the mapping still goes through. The notices then fall back to Assigned Paralegal 1 (`group_unconfigured`) until the mapping is restored.

**Cap judged before filtering (uac-r2 PR fix 2).** `NoticeGroups.ResolveAsync` compares the rows read (at most cap + 1) with the cap BEFORE dropping an empty or duplicate id. A page of cap + 1 rows is therefore over the cap and falls back. It is never narrowed to cap members and delivered as if whole. Test: `APageOverTheCap_WithAnEmptyOrDuplicateId_FallsBack` (must fire); `APageWithinTheCap_WithAnEmptyId_IsDelivered` (must not fire).

**The save-time check is advisory (uac-r2 condition b).** A team can gain a role, a share or members after the save, so the Notify handler re-checks everything at every delivery; nothing at run time trusts the save check. Test: `ATeamValidAtSave_ThatChangesAfterwards_IsRefusedAtDelivery` (has-role, has-share). It passes the save check against the same in-memory Dataverse, then the team changes, then delivery refuses it (`group_ineligible`) and falls back.

**Guard.** `NoticeGroupGrantsNothingGuardTests.AllowedFiles` adds `DocketingSettingsValidator.cs` and `DocketingSettingsService.cs`, which name `NoticeGroups` for the save check. Both are therefore also scanned for owner, share, team, membership and role writes; they make none. `DocketingSettingsService` gains an `IConfiguration` constructor parameter, which the security team names need.

**Interactive path (existing known limit K1, consequence).** On the interactive commit path `GateSettings.NoticeGroups` is empty (the settings are not loaded there). With decision 6, a team role notice committed interactively now falls back to the paralegal (`group_unconfigured`), where before it ended `role_not_in_map`. The job path is not affected.

**Tests (part B):**
- **Must fire:**
  - over the default cap and over a settings cap → fallback;
  - unconfigured `DOCKETING_TEAM` and `ANNUITY_TEAM` → fallback;
  - shared member → one notice, from the earlier intent;
  - two unconfigured fallbacks → one notice;
  - save check: missing, ineligible and unreadable → refused;
  - loader: cap 501, 100000, 0, -1, 2.5, "50" or true → fail closed;
  - schema: cap 0, 501, 100000, 2.5 or "50" → refused;
  - valid at save, then a role or a share → refused at delivery and falls back.
- **Must not fire:**
  - at the default cap and at a settings cap → delivered whole;
  - `LEGAL_TEAM`, `annuity_team` and `RESPONSIBLE_ATTORNEY` → `role_not_in_map`, no fallback;
  - a group intent of another rule, or a gated one, does not dedupe;
  - the earlier intent always delivers;
  - an eligible team → saved; settings without groups → no team read;
  - cap 1, 120, 120.0 and 500 → read.
- **Changed tests:**
  - the 407a theory and seam tests that used `DOCKETING_TEAM` / `ANNUITY_TEAM` as an unmapped role now use `LEGAL_TEAM`;
  - the seam over-cap test now asserts the fallback.

**Seeding.** Each break was applied to a copy and the BFF tests filtered to NoticeGroup, DocketingSettings, DocketingRunSettings and Notify (326 tests) were run; the file was then restored and re-stamped. Every break was caught:

| Seed | Break | Result |
|---|---|---|
| B4 | over cap refuses again (no fallback) | 4 failed |
| B3a | handler ignores the settings cap | 8 failed |
| B3b | resolver does not clamp to 500 | 4 failed |
| B3c | loader accepts a cap up to 100000 | 2 failed |
| B3d | schema maximum 5000 | 1 failed |
| B6 | unconfigured team role does not fall back | 3 failed |
| B7a | no cross-group dedupe | 2 failed |
| B7b | dedupe in both directions (a shared member is lost) | 3 failed |
| B8a | save-time check not applied | 3 failed |
| B8b | an unreadable team passes the save | 1 failed |
| B8c | an ineligible team passes the save | 1 failed |

RV074 follow-up (commit 2985004523) seeds, also all caught:
- RV074 accepting any `*_TEAM` text: 1 failed.
- RV074 accepting a team code on an Email: 1 failed.
- Parameters loader refusing team codes: 20 failed.
- Settings service accepting free text: 3 failed.
- Run loader accepting free text: 3 failed.
