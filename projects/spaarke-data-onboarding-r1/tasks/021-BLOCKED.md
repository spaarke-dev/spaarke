# Task 021 — BLOCKED (escalation triggers 1 and 2)

> Date: 2026-12-08. Executor: task 021 sub-agent (opus / high, FULL rigor).
> Nothing was written to any environment. Nothing was built under `scripts/onboarding/` or `tests/scripts/`: both the plan builder's privilege table and the user script's default depend on the answers below.
> Evidence: read-only Web API GETs on DEV (`spaarkedev1`) with the operator's `az` token, 2026-12-08. The Dataverse MCP `read_query` refused with "User is not entitled to perform operation", so the GETs were used instead.

## Trigger 1: the loader needs privileges outside the POML's lists

The POML allows only **Read** on "the reference and identity tables the loader binds to (systemuser, team, businessunit, and the reference-data tables)". Setting a lookup in Dataverse needs **Append** on the row being written **and AppendTo on the table the lookup points to**. Microsoft Learn says: "For every lookup field on the custom table, also add AppendTo on the entity the lookup points to" (Customer Insights journeys, "Roles and permissions"). The Dataverse privilege table says the same: "Append to: required to associate a record with the current record".

The R1 tables on DEV have these lookups to tables outside the R1 lists:

| Target table (ownership on DEV) | Lookups on R1 tables that point to it | Will the loader bind it? |
|---|---|---|
| `sprk_mattertype_ref` (Organization) | matter, project `sprk_mattertype` | Yes: a core code list (design §6.2 step 1) |
| `sprk_practicearea_ref` (Organization) | matter, project `sprk_practicearea` | Yes: a core code list |
| `sprk_eventtype_ref` (**User**-owned) | event `sprk_eventtype_ref` | Yes: the crosswalk target (spec FR-23, line 176) |
| `sprk_organizationtype_ref` (Organization) | organization `sprk_organizationtype` | Likely (contract row 17 already names its AppendTo) |
| `sprk_contacttype_ref` (Organization) | contact `sprk_contacttype` | Likely |
| `sprk_projecttype_ref` (Organization) | project `sprk_projecttype_ref` | Likely |
| `sprk_recordtype_ref` (Organization) | `sprk_regardingrecordtype` on matter, project, event, communication, externalidentifier | Possibly (the regarding pair may be server-derived; task 015 decides) |
| `systemuser` (Business) | contact `sprk_systemuser`; communication `sprk_sentby`, `sprk_directrecipient`; document `sprk_checkedinby`, `sprk_checkedoutby`, `sprk_invoicereviewedby`, `sprk_modifiedbyperson`; `sprk_createdbyperson` on five tables | Possibly: task 035's `user_ref` maps source users to `systemuser` ids. `sprk_sentby` and the creator person are proposed empty (contract Q-F4) |
| `businessunit` (Business) | matter, project `sprk_securitybu` | Should be no (server-owned; secure rows are refused, contract row 6) |

Without AppendTo on a target table, every row that binds that lookup fails at send. Adding AppendTo is outside the constraint's list, so the trigger says to stop and not add it.

**Second gap: who writes the reference data?** Design §6.2 step 1 and FR-08 put "reference data" first in the load order: "the customer's taxonomy … merged with or replacing the H12b starter pack". Task 012's script says the `_ref` tables are "loaded by the reference-pack seeder by natural key". If the onboarding job loads the customer's taxonomy itself, the role also needs **Create and Write** on the `_ref` tables. If the seeder loads it under another identity, the role needs only Read and AppendTo.

**Questions (owner; uac-r2 to review):**
- **Q-021-1.** Add **AppendTo** (and Read) on the reference tables the R1 descriptors bind: `sprk_mattertype_ref`, `sprk_practicearea_ref`, `sprk_eventtype_ref`, `sprk_organizationtype_ref`, `sprk_contacttype_ref`, `sprk_projecttype_ref`, and `sprk_recordtype_ref` if task 015 does not derive it? *Recommendation: yes.* AppendTo only lets a row point at the reference row. It changes nothing on the reference row, and without it nothing that carries a type can load.
- **Q-021-2.** Add **AppendTo on `systemuser`** for the person lookups `user_ref` fills (at least `contact.sprk_systemuser`)? Or keep person fields on contacts only in R1? *Recommendation: decide with task 035. If any descriptor maps a `systemuser` lookup, add AppendTo on `systemuser` and nothing else on it (no Write, no Assign).*
- **Q-021-3.** Who loads the customer's reference taxonomy: the onboarding job (the role then needs Create and Write on those `_ref` tables, no Delete) or the reference-pack seeder under its own identity? *Recommendation: the seeder. That keeps the migration role off the shared taxonomy, which every customer user reads.*

## Trigger 2: the business unit and the depth model are not settled

Code and docs on the branch do not settle the application user's business unit, and the role's depths depend on it.

DEV topology (read 2026-12-08): the root is `Spaarke` (06fbf21c-…). Its direct children are `Secure Record`, `Spaarke Business Unit 1`, `Spaarke Direct Messages`, `External Collaborators`, `Spaarke Demo`, `Spaarke Dev 1` and `Spaarke Test 1`. Secure Record is a **sibling** of the customer units, not their parent.

Facts on the branch:
- H10 (`DataverseWebApiAppUserCreator.cs`) creates stamp application users (the BFF's, the ontology writer's) **in the customer's business unit**, resolves the role's copy in that unit, and never moves a user with roles ("a business-unit change strips every role").
- The uac-r2 conditions in the registry contract (§3, binding on 021) require: privileges stated per table **including Assign**; no Share; no Delete; **not a member of the Secure Record BU or its teams**; never a BFF caller; never in `AccessConferringRoles`.
- Owners of migrated rows come from the BFF batch owner route (contract row 5). Contact rows go to the customer BU's default team, and record-first children follow their parent. Secure rows are refused (row 6). On Update the writer drops `ownerid` (§2.7).
- The ebilling role script notes that **Deep** "stops at the admin's business-unit subtree once UAC design section 5.2 makes Secure a sibling". On DEV it already is a sibling.

**Proposed model (needs uac-r2's confirmation before the user script gets a default):**
- The application user sits in the **customer's business unit** (the H10 unit), never the root and never Secure Record.
- On the user-owned R1 tables and `sprk_processingjob`, Create, Read, Write, Append, AppendTo and Assign are held at **Deep**. From the customer unit, Deep covers that unit's subtree. It does **not** reach the Secure Record unit or another customer's unit, which a Global depth (or a user in the root unit) would. On a shared environment such as DEV, with several customer-like units, this is also the tenant boundary.
- Organization-owned reference tables can only be held at Global (Organization) depth. That is Read plus AppendTo (Q-021-1), which is harmless.
- `sprk_eventtype_ref` is user-owned. Its Read and AppendTo depth needs a decision: Deep would miss event types owned outside the customer's subtree. *Recommendation: Global Read and AppendTo; type rows are not customer data.*
- `systemuser`, `team` and `businessunit`: Read at Global or Deep. The loader resolves users by UPN and BU default teams, so Deep from the customer unit may miss nothing, but the root unit's teams are invisible at Deep. *Question for uac-r2.*

**Questions (to unified-access-control-r2; main session relays):**
- **Q-021-4.** Is the migration application user's business unit the customer's business unit (the H10 unit), as proposed? On DEV, which unit is "the customer's": `Spaarke Dev 1`, `Spaarke Business Unit 1` or another?
- **Q-021-5.** Do migrated rows' owners (the batch owner route's answers) always fall inside the customer unit's subtree, so that Deep depth is enough? Would any non-secure answer be a team in another unit (the root, `Spaarke Direct Messages`, `External Collaborators`)?
- **Q-021-6.** Assign depth: Deep, the same as Create? Is the "assignee must hold Read on the table" check already met by the customer BU default team's roles?
- **Q-021-7.** Read on `systemuser`, `team` and `businessunit`: Deep or Global?

## Smaller facts for the eventual implementation (no decision needed)

- **auth-v4 §10.4 dual app-user trap.** The application user's `azureactivedirectoryobjectid` must be the managed identity's **principal (object) id**, written in the same POST as `applicationid`, never its client id. The user script must therefore take both `onboardingJobIdentityClientId` and `onboardingJobIdentityObjectId` from task 018's outputs (`infrastructure/bicep/customer.bicep`) and refuse an existing row whose object id differs, as H10 does.
- A role can be assigned only from the user's own unit: the script assigns the role's **copy in the user's business unit**, as H10's `FindRoleCopiesAsync` does.
- `sprk_importbatch` does not exist on DEV yet (task 011's live apply is pending). The dry run must report it as planned, as task 012's script does.
- No role named "*Onboarding*" or "*Migration*" exists on DEV today, so there is no conflict for the fixed role id.
- If the owner drops `sprk_externalidentifier` from R1 (Q-O5), the role's table list goes from 8 tables to 7.

## What unblocks this task

Answers to Q-021-1 to Q-021-3 (owner, with uac-r2 review) and Q-021-4 to Q-021-7 (uac-r2). After that, the remaining work is the task as written: the plan builder and its Pester tests (bypass, Delete, Share and out-of-list refusals; `-IncludeCreatedOnOverride` needing `-Reason`), both scripts in dry-run mode, the environment guard, `-Remove` limited to the migration role, `notes/migration-role-privileges.md`, and a read-only DEV dry run.
