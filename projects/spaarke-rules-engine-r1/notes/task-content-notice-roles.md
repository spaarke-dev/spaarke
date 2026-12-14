# Notice recipient roles: rules content converted to the 421 role codes

Owner decision 2026-12-13: rules content uses the schema's role codes (task 421: `assignedAttorney1`, `assignedAttorney2`, `assignedParalegal1`,
`assignedParalegal2`, `assignedToInternal`, `assignedToExternal`; `TaskAssigneeRoles.ColumnByRole`), with no translation table. Branch
`work/spaarke-rules-engine-r1-tcontent`, based on 3ffe04c308.

## Mapping applied

| Old label | New code | Note |
|---|---|---|
| `RESPONSIBLE_ATTORNEY` | `assignedAttorney1` | |
| `CLIENT_CONTACT` | `assignedToExternal` | Notify skips it silently with a code in this release (internal only); an Email draft to it is allowed |
| `DOCKETING_TEAM`, `ANNUITY_TEAM` | `assignedParalegal1` | interim; marker below |
| party roles (`APPLICANT`, `OWNER`, ...) | untouched | not notice roles |

Greppable marker (the content format has no comments; reminder sets are closed objects): `interim: team role -> assignedParalegal1 until 407c notice groups`,
written as `INTERIM: team role -> assignedParalegal1 until 407c notice groups` in the top-level `description` of each parameter-set example that holds a converted
team role. Find them with `grep -rn "INTERIM: team role" content/`. Remove the marker and move the reminders to notice groups when 407c lands.

## Where the old labels were (all of `content/docketing/`)

The release content itself (`content/docketing/rules/**`, `parameters/*.json`, `settings/default-settings.json`, the draft rules) names no notice recipient at all;
the labels lived only in the schema examples (the 001 examples), and in tests.

| File | RESPONSIBLE_ATTORNEY | CLIENT_CONTACT | DOCKETING_TEAM | ANNUITY_TEAM |
|---|---|---|---|---|
| `schema/examples/rule.valid.notice.json` | 1 | 1 | | |
| `schema/examples/rule.invalid.external-email-auto.json` | 1 | 1 | | |
| `schema/examples/parameters.valid.treaty-periods.json` | 2 | | 1 | 2 |
| `schema/examples/parameters.invalid.label-period.json` | 2 | | 1 | 2 |
| `schema/examples/parameters.invalid.missing-sources.json` | 2 | | 1 | 2 |
| Total | 8 | 2 | 3 | 6 |

19 occurrences in content. Tests and snapshots that pinned the old labels were converted too (see the commit).

## What now refuses an old label

- Rule documents: validator code `RV074` (`DiagnosticCodes.NoticeRecipientRoleInvalid`, `RuleChecker.Outcomes.cs`) on a Notify or Email `recipientRole` that is not one of
  the six codes (ordinal spelling: `assignedattorney1` is refused). It replaces the old "upper-case code" pattern check, which would have refused the camelCase codes.
- Parameter sets (reminder `recipientRole`): loader error `UNKNOWN-VALUE` at `/reminderSets/n/reminders/m/recipientRole` (`ParametersLoader`).
- `rule.schema.json` (outcome `recipientRole`) and `parameters.schema.json` (reminder `recipientRole`) now `$ref` the closed `assigneeRole` enum, for editors.
- Both lists come from `RuleAssigneeRole` (`ContentEnumNames`), the enum `RuleSchemaMirrorTests` and the `TaskAssigneeRoles` test already pin to the schema and to `ColumnByRole`.

## ownership.share

The 14 fixtures that carried `ownership.share` `1.0` now carry `100` (0-100, the IP module's settled contract): `golden/facts/*.json` (11) and
`synthetic/dev-portfolio/*.json` (3). `IpFactDocumentTests` keeps its inline `"share": 0.5`: that test pins how a non-integer number reads (as its JSON text), not an ownership value.

## Left as is, on purpose

- `NotifyHandlerTests`, `NotifyOutcomeSeamTests`: the old labels there are negatives for the Notify handler's own role-not-in-map check (`RoleNotInMap`); the handler still
  refuses a label that reaches it by another route (defence in depth). They stay.
- `PlanSamples`, `PlanExecutorTests`, `CreateTaskHandlerTests`: plan intents built directly with free-text recipient roles (`docketing`, `client`, `owner`); they do not pass content validation.
- `notes/task-407-design-escalation.md` and `current-task.md`: dated history; they describe the labels as they were.
- A Notify to `assignedToExternal` is valid content (the validator does not refuse it); the handler skips it silently. Whether the validator should warn is a question for the owner.

## Follow-up (2026-12-13, with 407c): the closed notice team codes, INTERIM markers removed

- One closed list of notice team role codes, `RuleNoticeTeamRole` (`ANNUITY_TEAM`, `DOCKETING_TEAM`; rule schema `$defs/teamRole`, pinned by `RuleSchemaMirrorTests`). It is the only team text content may name, and the only list the settings `noticeGroups` keys accept (settings schema, `DocketingSettingsValidator` `rules.settings.notice_group_unknown_role`, and `DocketingRunSettingsLoader` at run time). No free text.
- RV074 accepts it for a **Notify** `recipientRole`. An **Email** still names an assignee role only, because no team resolver drafts an email. The schema mirrors this: the outcome `recipientRole` is `anyOf [assigneeRole, teamRole]`, and the Email branch narrows it to `assigneeRole`.
- The parameters loader (reminder `recipientRole`) and `parameters.schema.json` accept it too.
- The three parameter-set examples again name `DOCKETING_TEAM` / `ANNUITY_TEAM`, and the `INTERIM: team role` markers are gone (`grep -rn "INTERIM: team role" content/` finds nothing).
- Tests:
  - must-fire: an unknown team code (`LEGAL_TEAM`), a team code in another case, and an Email to a team code (RV074); `LEGAL_TEAM` / `annuity_team` (loader); `RESPONSIBLE_ATTORNEY_TEAM` / `LEGAL_TEAM` / `annuity_team` (settings schema, service and run-time loader);
  - must-not-fire: each closed code, everywhere.
- Seeds: 5 breaks, each caught; listed in `notes/task-407c-notice-groups.md`.
