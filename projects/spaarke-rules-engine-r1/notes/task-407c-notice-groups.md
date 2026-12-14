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

Ineligible → `rules.notify.group_ineligible`, falls back (see below). The team's members are not read.

### Members

- Each member must be an enabled person under THE eligibility rule (`InternalShareEndpoints.ClassifyEligibility`, `rootIsRestricted: false`, as `ContactUserRepresentation` applies it). Otherwise: `rules.notify.group_member_ineligible`, counted `notice-group-member-ineligible`, not written.
- Every other member runs the SAME per-recipient pipeline as a 407a recipient (`DeliverAsync`, extracted unchanged from `ApplyAsync`): delivered-row lookup (P3, skip only) → external skip (a read fault counts as external) → `CheckAsync` on the record the notice names (the role record: core record, else the source Action) → outbox row under `OutboxRowIdFor(intent, member)` (duplicate = delivered) → ping. Transient faults throw `NotifyTransientFaultException` (the run is retried; delivered members are found by the lookup); on the final delivery they are coded, counted drops.
- Intent outcome: Done when at least one member was delivered or covered by another intent; otherwise `Refused(rules.notify.group_none_delivered)`.

### Dedupe against the other recipients

A member (or the fallback paralegal) who is the resolved person of ANOTHER Notify intent of the SAME rule in the same plan, whose role is a person role (closed map, not the external role) and whose effective gate (`GatePolicy.Effective` under the run's settings) is Auto, is skipped: `rules.notify.group_member_duplicate`, counted `notice-group-duplicate`. That person gets exactly one notice, from the person intent. A role that does not resolve covers nobody (a possible second notice is preferred to a lost one).

### Size cap

`NoticeGroups.MaxMembers` = 50. The member read asks for 51; 51 refuses the whole group: `Refused(rules.notify.group_too_large)`, counted `notice-group-too-large`, no row, no fallback. Never truncated.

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

No Dataverse column, table, option or solution component is added. A notice group is identified by the settings mapping (role code → team id) plus the platform's own team type (Access). Open questions:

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
| A team a shipped settings body names is not in any solution, `config/` or `scripts/` file | `AShippedNoticeGroupTeam_IsNamedNowhereElse` | `SolutionAndSettings_Controls` |
| A live team grants nothing: Access type, not default, not system-managed, not a uac-r2 security team name, zero roles, zero owned rows (every UserOwned table), zero shares (`principalobjectaccess`) | `scripts/Test-NoticeGroups.ps1 -Verify` (read-only; `-InputJson` offline judge) | `tests/scripts/Test-NoticeGroups.Tests.ps1`: 1 pass, 12 must-fire (one per check, incl. the three security names and a passed configured name), 5 UNKNOWN-never-PASS, missing team, no-team exit 1, usage exit 2 |
| Delivery-time eligibility (each security team, Owner and Entra types, system-managed, role, default team, configured name) | `NoticeGroups.IneligibleOutcome` + unit theory `AGroupThatCannotBeUsed_FallsBackToTheParalegal` | 13 cases; seam `ASecurityTeam_IsNeverUsed` (members never read) |

No ratchet baseline: the guards find no existing violation.

## Tests

| Test | Location | Count |
|---|---|---|
| `NoticeGroupNotifyTests` | `tests/unit/.../Rules/Execution/Outcomes/Notify/` | 35 (cases incl. theories) |
| `NoticeGroupSeamTests` (real `AddRulesModule`, `PlanExecutor`, registry, handler) | `tests/integration/seam/Rules/` | 5 |
| `DocketingRunSettingsLoaderTests` | `tests/unit/.../Rules/Admin/` | +2 facts, +7 must-fire cases |
| `DocketingSettingsValidatorTests` | `tests/unit/.../Rules/Admin/` | +1 must-not-fire, +4 schema must-fire cases, +2 service must-fire |
| `NoticeGroupGrantsNothingGuardTests` | `tests/Spaarke.ArchTests/` | 9 |
| `Test-NoticeGroups.Tests.ps1` (Pester) | `tests/scripts/` | 20 |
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

## Questions for uac-r2

1. Is "an Access team, not default, not system-managed, not one of the three named owner teams, no role" the right eligibility rule, and is the name check needed on top of the type check?
2. Shares: the BFF does not check `principalobjectaccess` per delivery (a share to the notice group would give members access to that record). `-Verify` checks it. Is `-Verify` (on a schedule and after each change) enough, or must the BFF refuse a team with any share at delivery?
3. Owned rows: same question. Access teams cannot own rows, so the BFF relies on the type; `-Verify` counts owned rows across every UserOwned table.
4. The dedupe skips a member covered by a person intent of the same rule at an effective Auto gate. The interactive commit can raise a gate per call (`requested`); dedupe uses the settings gate only. Acceptable?
5. A member's own access check runs on the record the notice names (the same rule as 407a, ruling 3). Confirm no further check is needed for a team recipient.
6. PRE-DEPLOY: as for 407a, run the #4168 role `-Verify` before deploy; and run `scripts/Test-NoticeGroups.ps1 -Verify` after any notice group is configured in an environment.

## Noticed, out of scope (not fixed here)

- **Content person role codes never resolve.** The content's Notify recipient roles are upper-case codes (`rule.schema.json $defs/code`: `RESPONSIBLE_ATTORNEY` in 8 rules, `CLIENT_CONTACT` in 2), while the 407a person map (`TaskAssigneeRoles.ColumnByRole`) is camelCase (`responsibleAttorney`, ...). As shipped, those notices are `role_not_in_map`, and the dedupe in this task only meets a person intent whose role is in the map. Needs an owner decision (map the content codes in `TaskAssigneeRoles`, or change the content); likely a follow-up issue against 407a.
- The `DocketingSettingsValidator` reads notice groups (not their types), so it is not in the guard's allowed list and names no notice group type.
