# Task 014 notes: inventors, inventor links, ownership, roles and column security (2026-12-08)

> Script: `scripts/Set-IpPartySchema.ps1` (dry run by default; `-Apply`, `-ApplyRoles`, `-Verify`, `-Probe`). Docs: `docs/data-model/sprk_ipinventor.md`, `docs/data-model/sprk_ipownership.md` (covers the inventor link too).
> Owner approval (chat, 2026-12-08, quoted in the wave-4 brief): "Yes, run wave 4". Dev (`spaarkedev1`) only.
> Rigor STANDARD (POML), step mode prescriptive, model sonnet @ high. **Status: COMPLETE (2026-12-08). Phase 1 delivered the tables, keys, column security and the profile; after the owner decided DEF-3 (`notes/decisions.md`), phase 2 delivered the roles, the owner team and the profile members (section "Phase 2" below).**

## Live writes to dev (SpaarkeMaster, unmanaged)

| Kind | Name |
|---|---|
| Tables (user-owned, audit enabled) | `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_ipownership` (primary name `sprk_name`, 400) |
| Columns | inventor 15 besides the primary name; link 19; ownership 15 (62 created in the first `-Apply`, including the four landing columns on each table); every one is listed in the data-model docs |
| Required level | `sprk_ipinventorlink.sprk_inventorid` raised to SystemRequired (the link needs an inventor); nothing else required |
| Alternate keys (Active) | `sprk_ipinventor_source`, `sprk_ipinventorlink_source`, `sprk_ipownership_source` (source system + source id), created while the tables were empty |
| Column security | `IsSecured = true` on `sprk_ipinventor.sprk_nationality`, `.sprk_residence`, `.sprk_mailingaddress`, `.sprk_employeeid`, `sprk_ipinventorlink.sprk_asfiledaddress`, `.sprk_asfilednationality` |
| Field security profile | "Spaarke IP Inventor Personal Data", id `ab28458b-2b8d-4662-bc08-81ba96f62389`, in SpaarkeMaster; six field permissions (read, create, update = 4). **No members.** |
| Publish | the three tables |
| Test rows | `-Probe` wrote 1 family, 1 inventor, 1 link, 1 ownership (plus refused duplicates), then deleted every one; all four tables counted empty afterwards |

Phase 1 created no role and assigned nothing to any user or team.

## Phase 2: roles, team and profile members (owner decision DEF-3, 2026-12-08)

Live writes to dev (`-ApplyRoles -AddSignedInUserToTeam`, all verified by `-Verify`, a repeat run with `created 0, changed 0, skipped 8`, and `-MaskCheck`):

| Kind | Name |
|---|---|
| Role (root business unit, SpaarkeMaster) | `Spaarke IP User` (`a1d8bbef-8a68-4347-818d-8862cf87c755`): Create/Read/Write/Append/AppendTo at Deep on `sprk_ipfamily`, `sprk_ipright`, `sprk_iprightlink`, `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_ipownership`; Read at Global on `sprk_ipfilingtype_ref`, `sprk_iplinktype_ref`, `sprk_ipstage_ref`, `sprk_ipclosedreason_ref` (34 privileges) |
| Role | `Spaarke IP Administrator` (`9a226331-2a32-4523-9250-6ca94ae02d35`): the same plus Write at Global on `sprk_ipfilingtype_ref` (35 privileges). Business-unit copies (7) hold both sets |
| Team | `Spaarke IP Users` (`fc049365-2df3-f111-a5ed-00224829aef9`): owner team, root business unit, not a default team; holds `Spaarke IP User` only |
| Profile members | the team; the application users `# mi-bff-api-dev` (5967251e...) and `SDAP-BFF-SPE-API` (1e40baad...), both directly (not through the team, no role) |
| Team member | the signed-in operator's user (dev only) |

`-Verify` now covers the roles, privileges, business-unit copies, the team (type, business unit, not default, only the IP User role, no application user, no flagged-external user), the profile members (exactly the team and the two BFF users, on no default team) and that no BFF user holds an IP role. It fails when a team other than `Spaarke IP Users` or any default team holds either role (the old "never a team" check was relaxed for the owner team only).

**Masking check (`-MaskCheck`).** A test inventor was written, read, then deleted (table empty afterwards).
- Member: the signed-in user (in the team) read all four secured columns. **Limit**: that user is a System Administrator, who reads every column by platform rule, so this proves the wiring (checked by `-Verify`), not the masking itself.
- Non-member: `Test User 1` (Basic, Office Add In, Core User; not in the team, not an admin) is refused the whole table: HTTP 403, missing `prvReadsprk_ipinventor`.
- **Not tested**: a user who holds the IP User role but not the profile (the case that reads EMPTY). Dev has no non-admin member, and adding a test user to the team or a role to a user is outside the owner's decision. Platform behaviour for that case is documented; to prove it, add a non-admin test user to the team, remove them from the profile path (only possible by membership removal) and re-run. The owner decides whether that is worth doing.

Tables not yet created (`sprk_iptrademarkclass`, `sprk_ipdesignitem`, `sprk_iprenewal`) show NOT YET in `-Verify`; tasks 050 and 060 (or 046) re-run `-ApplyRoles`.

## Verification

- `-Apply` (with its built-in checks) ended PASS: every column, three keys Active, six columns secured with the profile's permissions, no other profile granting them, no plugin step, solution membership of tables, columns and the profile.
- A second `-Apply` ended `created : 0, changed : 0, skipped : 78`, no publish.
- `-Probe` PASS: an administrator wrote and read the secured columns; a duplicate source key was refused on all three tables; an inventor link without an inventor was refused (SystemRequired).

## Acceptance criteria

| Criterion | Result |
|---|---|
| `-Verify` reports every column of the three tables, the two roles and the profile present | PASS (roles, team and members included; PASS exit 0) |
| A user without an IP role cannot read nationality, residence, address or HR id; an IP User can | PASS within the limits above: non-member refused (403); team member reads all four (but the only member is a System Administrator); the "role without profile reads empty" case is not tested |
| Inventor links and ownership rows carry the inherited-from-family flag and the family stamp | PASS (`sprk_inheritedfromfamily`, `sprk_regardingipfamily` on both) |
| Negative: no plugin; inventor has no required contact lookup; no solution ZIP | PASS (`-Verify` checks the plugin steps and fails if `sprk_contactid` is required; no ZIP made) |
| Onboarding landing contract (four columns and the source key on each table) | PASS. The `sprk_importbatch` lookup is deferred (table absent in dev): DEF-1 extended |

## Why the roles and membership stopped in phase 1 (POML escalation trigger; resolved by the owner, see phase 2)

1. **Role names.** Spec says "IP User" and "IP Administrator" (tasks 027 and 044 repeat it). Every Spaarke role is named "Spaarke ...". The POML trigger "a role naming convention conflicts, STOP and ask the owner before creating new roles" applies. No existing role holds IP privileges (checked: no role of that name, none holds privileges on the IP tables except the platform System Administrator).
2. **Profile membership.** A field security profile is held by users or teams, not by a role. The POML does not state any assignment, and the brief forbids assigning beyond it. Members needed: the IP role holders and the BFF application users (task 026 writes these columns).

Both are DEF-3. Once decided: `pwsh scripts/Set-IpPartySchema.ps1 -ApplyRoles -IpUserRoleName '<name>' -IpAdministratorRoleName '<name>'`, add the members, then `-Verify -IpUserRoleName ... -IpAdministratorRoleName ...`, then the masking check (step 3): with a test user that holds the IP User role and is NOT a member, the secured columns of a test inventor read as null; after adding the user to the profile they read as values. Delete the test rows afterwards.

## Decisions and deviations

1. **Roles are a separate mode** (`-ApplyRoles`), so the tables and the profile could be delivered without the role names. `-Verify` reports the roles PENDING until the names are passed; with the names it checks the role, solution membership, privileges and business-unit copies, and fails when a team holds a role (uac-r2 K-1).
2. **Planned privileges** (applied by `-ApplyRoles`). IP User: Create, Read, Write, Append, AppendTo at Deep on the IP record tables, the depth Spaarke Core User holds on `sprk_matter`; Read at Global on the IP reference tables (organisation-owned, so Global). IP Administrator: IP User plus Write at Global on `sprk_ipfilingtype_ref` (a marker, as the billing administrator holds Write on `sprk_ruleset`; the BFF enforces the actual powers, task 027). Never Delete, Assign or Share. Tables other tasks create later (013, 050, 060) are reported NOT YET and picked up on the next run. The IP roles are additive to Spaarke Core User for the platform basics; they do not duplicate its privileges.
3. **Column names beyond the design.** Design 5.2 names concepts, not columns. New names: the privacy flags (`sprk_namewithheld`, `sprk_privacyrestricted`), `sprk_inventorstatus` (Active, Left, Deceased), `sprk_legalrepresentative`, the remuneration facts (`sprk_employeeinvention`, `sprk_inventionreportedon`, `sprk_inventionclaimedon`, `sprk_remunerationagreedon`, `sprk_remunerationnotes`), and the party lookups. The family stamp is named `sprk_regardingipfamily`, as on the right. Task 026 should read these names from the docs. If the owner wanted different privacy flags or remuneration columns, the change is column-only.
4. **One profile, six columns.** All six secured columns share one profile with read, create and update, rather than a reader and a writer profile pair, because membership is the owner's decision and the BFF identity must write too. If the owner wants read-only holders, add a second profile then.
5. **Not field-secured**: the legal representative text, the privacy flags and the remuneration facts (not on NFR-04's list: nationality, residence, address, HR id).
6. **No sort or match column** for "matches by employer and name" (task 028 can query employer and a name filter); no per-person normalised-name column was added (no concrete failure without it).
7. **Helper duplication.** The five small column builders (`New-BoolDef`, `New-IntDef`, `New-DecimalDef`, the `S`/`L` spec helpers) and the role-privilege helpers are copies of the ones in `scripts/Set-IpRecordSchema.ps1` and `scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1`; neither is in a shared module, and the brief forbids editing other tasks' scripts. The retry, key and lookup helpers come from `scripts/ebilling/EbillingSchema.psm1`, not copied. Suggestion: task 046 or a hygiene task moves the builders into that module.
8. **Solution source untouched.** The unpacked SpaarkeMaster source (including the new profile and, later, the roles) and the version bump are task 046. No solution ZIP was created.
9. **Dry run skipped.** The first run was `-Apply` directly (idempotent, owner-approved), because a dry run against absent tables is very slow.

## Open items for the main session

- TASK-INDEX: task 014 status cell should read `✅ [done]`.
- `docs/data-model/INDEX.md` needs rows for `sprk_ipinventor.md` and `sprk_ipownership.md` (shared file, not edited here).
- File the GitHub issue for DEF-3; DEF-1's issue #3938 now also covers the three party tables (paragraph added).
- Task 026: the inventor and ownership write rules enforce exactly-one-of (family, right) and (organisation, contact); the BFF identities need the profile.
- Task 030: the family stamp columns on the link and ownership are the stamp targets of the registry work.
- Tasks 013, 050, 060 (or 046): re-run `-ApplyRoles` after their tables exist.

rework: none task 014
