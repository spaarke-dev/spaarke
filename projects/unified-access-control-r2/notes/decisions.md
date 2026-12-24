# Decisions — `unified-access-control-r2`

> **What this file is.** The decisions index for this project, plus every rule that has been superseded or withdrawn, with its date. The project `CLAUDE.md` §3 keeps only the one-line binding outcome of each decision still in force; the reasoning lives here or in the logs below.
> **Created 2026-10-07** by the CLAUDE.md restructure (procedure update, PRs #1335/#1336/#1354). The previous CLAUDE.md is archived verbatim at `handoff-history/CLAUDE-archive-2026-10-07.md`.

## Where the full decision record lives

Kept in place rather than moved: dozens of POMLs, notes and PRs link to them by path.

| Record | Holds |
|---|---|
| [`session27-owner-decisions-and-research.md`](session27-owner-decisions-and-research.md) | The numbered rounds, 2026-09-30 onward: owner rounds and main-session rounds under owner directives. The canonical log; new decisions are appended there as the next round. |
| [`design-register.md`](design-register.md) | Findings, decisions (D-xx), deferrals and prerequisites from design through 2026-09 (§A–I). |
| [`decisions/`](decisions/) | Long-form decision records: external grant expiry, Function impersonation (ADR-052/ADR-028 A5), SPE paging and revoke honesty, workload placement. |
| [`owner-decision-brief-2026-09-18.md`](owner-decision-brief-2026-09-18.md) | The 2026-09-18 owner brief (external licensed users, among others). |
| `task-NNN-*.md` | Each task's own decisions, escalations and known limits. |

## Index: where each standing decision in CLAUDE.md §3 comes from

| CLAUDE.md §3 item | Source |
|---|---|
| Continue autonomously; batch questions | session 27 working agreement (2026-10-01/03) |
| Main session decides the complete fix | round 15 (2026-10-03), as narrowed by rounds 56/59 |
| ADR delegation inside 036 | round 75 |
| "Save the email as documents" | 2026-10-06 owner terminology |
| D1/C9 access model; Created By = FOR, not OPEN | session 27 answers (C9), round 3 (D1) |
| Grant Access rules (C4; cap; contact-to-own-org; Assigned-To uncapped Collaborate) | session 27 answers (C4), round 2 (Q1, Q2, Q5), round 3 (A1), round 3b (A1), round 11 item 1 (ADR-034 A4) |
| Restricted vs Secure | round 2 item 3, round 67 |
| `sprk_isexternal` (blank = internal; Restricted refuses/removes; secure-only allows; guest script first) | rounds 67, 76, 78; task 114 V5 |
| Accepted business-unit read gap | round 77 |
| `sprk_issecure` locked; F3; filed-under-secure is secure; no unsecure cascade | round 2 item 2, round 3b (F3), round 6 |
| A secure record always has a reader (S5), except Restricted wins | round 3 (S5), round 76 |
| Team ownership; record-first; `sprk_createdbyperson`; G5 pattern | D-11 (2026-09-22), round 5, round 3b (G5), rounds 7, 9 |
| Access changes in minutes; ≤2 min child mirror | round 3 (R3/R4), round 11 item 2 |
| Two-root intersection; invoices follow matter; communications inherit; children show the parent's access permission | round 11 item 4, round 10 item 11, round 2 Q6, round 81 |
| No Access on internal users; author-Write enforcement; hidden in SPA; parent permissions control a filed child | round 2 Q4, round 3b (N2, N5), round 82 |
| A child's access follows its parent both ways, locked while it has a parent | round 84 (replaces round 6 item 4) |
| Notifications: Created By + Assigned To; no team fan-out | session 27 answers, round 2 item 9 |
| Broker-only SPE; standing BU writers; JIT Office edit | rounds 69, 70 |
| Locked item-id copy; share-link refusal; Modified by = BFF | round 72 |
| Upload binding for app-uploaded files | task 171 hotfix, PR #1353 (2026-10-07) |
| Reconciliation writes on dev; R4 | round 7 item 1, round 71, round 79 |
| Every route declares authorization; unused unpublished routes are deleted | round 9 item 3, round 14 item 2, round 10 item 1 |
| Finding bar | rounds 56, 59, 74; repo-wide in task-execute Step 9.5 |

## Superseded and withdrawn rules

Each entry: the old rule, what replaced it, and the date. Do not apply these.

- **"At most 2 fix rounds; escalate any F1 still open instead of starting round 3."**
  - WITHDRAWN 2026-10-06 (round 74; repo-wide PR #1336).
  - Review limits cut ceremony, never fixing. Every defect found is fixed in scope, or filed and reported.
- **"Never defer, never sideline; fix every finding in the lane"** (round 15, 2026-10-03).
  - REPLACED 2026-10-05 by round 56: fix real defects, record adversarial or rare fail-closed edges as known limits, guard against over-engineering.
  - Round 59 then clarified that required functionality is still built fully.
  - Round 56's "one more fix round per lane" is itself withdrawn by round 74.
- **"The external flag is irrelevant to sharing"** (2026-09-18 ruling, ISS-024).
  - REPLACED 2026-10-06 by round 67: the flag is load-bearing for Restricted, and blank is internal.
- **"A user flagged `sprk_isexternal` blank is refused" / "an unreadable flag is external"** (task 063's fail-closed reading).
  - REPLACED 2026-10-06 by round 67: blank = internal everywhere. Implemented by task 114.
- **"No user is ever granted an SPE container permission"** (2026-08-25, SECURE-DOCUMENTS-BUILD-PLAN §1).
  - REPLACED 2026-10-06 by rounds 69/70: standing writers on BU containers, and JIT writers on secure containers for Office edit only.
- **SPE writer-identity matching** (`.claude/patterns/.../spe-writer-identity-matching.md`).
  - SUPERSEDED 2026-10-06 by broker-only document bytes (task 171).
- **"The last reader can never be removed," applied to external-flagged users on Restricted records** (S5 as applied by task 114's first build).
  - SUPERSEDED 2026-10-06 by round 76 (Restricted wins).
- **"Integration branches merge with a merge commit and keep the branch."**
  - SUPERSEDED 2026-10-06: PRs squash-merge on Router green; delete the branch only with no check pending.
- **"`work/unified-access-control-r2` is ~314 commits behind master; never build or run code there."**
  - SUPERSEDED 2026-10-07: the work branch was merged with master.
  - Task and fix work still happens in fresh short-path worktrees from `origin/master`, because the work branch lags between merges.
- **"`gh pr checks` never lists Router; probe it by name via the check-runs API."**
  - SUPERSEDED 2026-10-07 (verified): `gh pr checks <N>` lists `Router` with its state.
  - Still gate on the full rollup with no check pending.
- **"The skill files reach this worktree on the next master merge."**
  - DONE 2026-10-07: the merge brought PRs #1335, #1336 and #1354.
- **"Master publish size measured 36.13 MB (2026-10-06)."** Removed as a copied number.
  - Re-measure master fresh for every BFF task (root `CLAUDE.md` §10 / `.claude/rules/bff-hygiene.md`).
- **NFR-07 hard gate** ("characterization suite exists BEFORE Phase 1 changes behaviour").
  - SATISFIED: Phase 0 built it.
  - The gate no longer constrains new work and was dropped from CLAUDE.md's gate list.
- **Line-numbered reuse pointers** (`DataverseWebApiService.RetrieveMultipleImpersonatedAsync:953-989`, `PlaybookSharingService.cs:302-350`). Line numbers removed as stale; the type and member names remain in CLAUDE.md §2.

## Background moved out of CLAUDE.md (still true, kept for its reasoning)

### The MDA PCF disclosure (2026-08-25)

CLAUDE.md fact 1 used to read "on the MDA, Dataverse enforces natively and we write no code". That is false for MDA-hosted PCFs that read through the BFF.
- **What happened:** a non-admin who was denied Read on all 442 documents by Dataverse saw a matter's full document list, and opened and downloaded the files. The path was `SemanticSearchControl` → `POST /api/ai/search` on an MDA form.
- **What it means:** native MDA forms, grids and views are Dataverse-enforced; embedded PCFs that read via the BFF are not.
- **Sources:** design §4.1 correction, and `task-046-secure-project-owner-role.md` §7b.

### Service request is core but not externally grantable (2026-09-09, task 028)

- A service request is **core**: nothing else confers access to it. But it is **never grantable to an external contact**. Internal workforce users submit service requests through the SPA, and a law firm must never reach one.
- `sprk_externalrecordaccess` carries lookups for project, matter, work assignment, invoice and organization, with deliberately no service request. `CallerPrincipal` composes exactly three externally grantable root sets.
- Service-request scoping is a different mechanism: the `service-requests` external module scopes by requester (`sprk_requestedby == caller`), shipped by SPA-external-access-platform-r2 #028.
- Do not "complete the fourth root". Source: `task-028-service-request-root.md`.

### Why CLAUDE.md has a "standing directives" layer (2026-10-06)

`current-task.md` grew from 5 KB to 483 KB because every checkpoint stacked a new block over the old ones. The repo procedure now rewrites it as current state only (context-handoff "State, not history"). Standing items moved to CLAUDE.md. The old journal is at `handoff-history/current-task-archive-2026-10-06.md`, and the conversion review is at `handoff-history/2026-10-06-conversion-review.md`.
- **"`ExternalAccessReconciliationJob` is report-only until the owner reviews a report"** (round 7).
  - SUPERSEDED on dev 2026-10-08 by round 79: writes enabled after a 0-change report. Other environments still need the explain-and-confirm step.
- **"Communications inherit the parent's access permission; a child carries no permission of its own"** (round 2 Q6, as written in `docs/data-model/sprk_communication.md`).
  - EXTENDED 2026-10-08 by round 81: To Do, Event, Communication and Document show the parent's value in their own column; a parentless child keeps its own value (recorded only).
  - Task 173 (PR #1458): the column is a DISPLAY copy (most restrictive across the parents), written by the BFF and locked on the form while a parent exists. Q6's ACCESS rule stands: no access decision reads a child's copy. `scripts/Retire-CommunicationAccessPermission.ps1` is deleted (running it would destroy the column).
- **"Parent unsecured → its secured work assignments and projects STAY secure; no unsecure cascade"** (round 6 item 4, 2026-10-02; task 158 constraint).
  - REPLACED 2026-10-08 by round 84: a child's access always follows its parent, both ways, and is locked while it has a parent.
- **D-113, G5 AppendTo on business-owned lookup targets (systemuser, team, businessunit), as given on #1355 comment 6089838200 §6.** The original rule applied every grant's depth at the caller's own BU.
  - AMENDED 2026-10-16, after UAC's review of ontology PR #2012 (task 126): **each grant applies at its own anchor BU**, as Dataverse evaluates it. Roles can come from any BU, and an owner team's role is anchored at the team's BU.
  - The amended rule:
    - Global: any BU.
    - Deep: the anchor BU or a BU under it (`UnderOrEqual`, asked as the caller).
    - Local: the anchor BU only.
    - Basic: only the caller's own systemuser row. Team and businessunit at Basic are denied.
    - A missing anchor is denied.
    - The row must always be readable as the caller, and every refusal returns the same uniform 404.
  - Why: the literal rule over-grants. It would apply a foreign team's Local or Deep grant at the caller's own BU. PR #2012's own-BU-only narrowing gives a false 404 to matrix-BU and cross-BU owner-team users.
  - Still open: whether `RetrieveUserSetOfPrivilegesByNames` returns team-inherited grants. Ontology's live leg will settle it.

- **A work assignment's owning business unit follows its matter** (owner, 2026-10-29).
  - Primary-parent order for `sprk_workassignment`: matter, project, invoice, event (its filing order, `SecureRootInheritance.TypedLookupsOf`); any other lookup (e.g. `sprk_regardingcommunication`) after, by column name.
  - Before: a work assignment, being a root, had no order entry, so its parents ranked by column name (event before matter). Found by field-mapping's 071 review.
  - Shipped in PR #2451 (3d54ac845d): `SecureChildLineage.RootLookupOrder` entry derived from `TypedLookupsOf`. Dev: 0 of 31 work assignments change primary.
  - Communication ranking last: CONFIRMED by the owner 2026-10-29 ("a work assignment's parent is the core record; it's important that we have this family structure").
  - The two older mismatches (creation vs un-secure for a work assignment filed only under an invoice or event; the Decision Record gate writer vs the owner-check job): owner said FIX BOTH NOW in uac-r2 (2026-10-29); both resolve to the matter.
  - Person-owned work assignment that is filed: owner chose the MATTER's unit on every path (2026-10-29). Shipped on `fix/uac-r2-wa-owner-paths` (creation through intermediates, resolver look-through, core never content, cascade order, matter-move hop).
  - Dev row moves from that change (2 events to BU1; 1 document + 1 communication user-owned, reported only): owner GO (2026-10-29), after the report-only run confirms the list.

- **A family shares one ownership; records are owned by business units/teams, not named users** (owner, 2026-10-29: "records are not owned by named users they are owned by business unit/teams. But whatever the ownership the family members have the same ownership").
  - Consequence: a person-owned core record (a work assignment or project created from the app form) is an anomaly; its family follows its core record (matter, then project) like any other member. Projects follow their matter too.
  - Follow-up (not yet built): re-own person-owned work assignments and projects to their family's team, and make person-owned projects follow their matter on every owner path.
  - **Re-owning roots before task 195** (main session, 2026-10-30; clearly within the owner's 2026-10-29 rule). Fix 3 (`fix/uac-r2-root-family-owner`) re-owns an ordinary work assignment or project to its family's team. An unfiled, person-owned one goes to its person's business-unit default team.
    - Until task 195 (#2352) writes the project pair, every project's pair is empty, so a person-owned project counts as unfiled. Projects are NOT excluded from that rule.
    - Why: the target is the default team of the unit the project already sits in, so the move changes no business-unit visibility, and it removes person ownership now, as the owner asked. When task 195 backfills the pairs, a project filed under a matter in another unit moves on to that unit's team through the same pass.
    - Dev on 2026-10-30: 6 person-owned projects (1 in BU1, 5 in the root unit). All of them stay in their current unit.

## 2026-10-31: task 195, owner decisions on the design note (fix/uac-r2-195-project-filing-root, notes/task-195-project-filing-root.md)

1. **A project can be moved to another matter** ("Allow moving to another matter"), so a second matter is not refused.
   - There is one server step. It files a project under a matter and re-files it to another matter, writing the regarding pair app-only with If-Match and read-back. The client never writes the pair.
   - A move is a re-file and follows the existing guards:
     - nothing is ever released from isolation;
     - filing under a secure matter secures the project;
     - leaving a secure matter never un-secures it;
     - the owner and the documents' expected container follow through the root-owner and ordinary-moves passes.
   - The pair still names one root at a time.
2. **Adding a matter to a project's matter list goes through the wizard only** ("we should move the add a matter to project's matter list to use the wizard so there are not alternative paths; we want consistent 'Create' paths and not e.g. using OOB quick create or form").
   - Scope: replace the model-driven app's out-of-the-box "Add Existing" / quick-create path on the Project ↔ Matter subgrid with the wizard, which calls the server step. There must be no other way to add the link.
3. **The dev backfill is accepted, including all 3 unit moves:**
   - PRJ-000034 and PRJ-000038 move root → BU1;
   - Project 6 moves BU1 → root, following its matter LITG-153116, which is person-owned in the root unit.
   - It is applied after the feature is deployed, report first.

## 2026-11-01: BU1 move on dev, owner decisions (Q1–Q12 of the RBU1 plan)

The owner accepted every recommendation ("yes follow your recommendation for the bu 1 move"). Q1 had been decided on 2026-10-30: Core and Basic User read product configuration org-wide (#2474). The plan and the live re-read behind these answers are in the session scratch plan `rbu1_plan.md` §6–§7 (dev only).

- **Product data (Q2 + K4).** Product configuration rows owned by the administrator's own user are first assigned to the root default team, which is what the resolver answers for an unfiled root row. Records are owned by teams, not people. The administrator then moves to BU1 without moving their records. Their customer records follow their families into BU1. Platform components (apps, bots, AI models, environment variables) stay where they are.
- **Who moves.** Every enabled human in the root, including the administrator's admin-mode account (Q5) and "# Spaarke Demo Access" (to BU1, not to "Spaarke Demo", Q6), plus the two dev BFF application users. The ontology writer identity stays in the root (Q3). Identities that are not dev BFF identities stay where they are; their clean-up is a separate owner step, tracked privately (Q4).
- **Policy versions (Q7).** Accepted on dev for now: a new version lands in its publisher's unit. The fix is that a version follows its policy's owner (family rule), handed to the ontology session.
- **Customer business unit setting (Q8).** Already BU1 on spaarke-bff-dev; no change.
- **Ambiguous rows (Q9).** Communication accounts and the container record are environment configuration and stay in the root. A communication rule with a matter follows its matter. Personal workspace layouts and personal views stay with their user.
- **Scope (Q10).** Every customer scope (A–D) is re-owned in this change, from a fresh dry run. Roots first; children follow through the ordinary-moves pass.
- **Reconciler (Q11).** Not switched off: the setting restarts the BFF. The application users move in a quiet window, with their roles re-added in the same script.
- **Administrator role (Q12).** Pre-assign the BU1 System Administrator copy, only if the one-user probe proves that a pre-assigned target-unit role survives a move. Otherwise the owner restores the role from the Power Platform admin center.
- **Execution.** Each write step shows its dry run and waits for the owner's go. The timing is coordinated with the other sessions on shared dev (R3, ebilling).
- **Playbooks (2026-11-01, owner answer to the product hand-over dry run).** The BFF's playbook routes authorize by owner == caller (#2505), so a team-owned playbook could not be edited, shared or changed through the BFF. The 34 dev playbooks therefore stay owned by their author. The other 263 product configuration rows go to the root default team. The playbooks follow once #2505 is fixed.
- **Done so far (2026-11-01).**
  - **Product hand-over.** All 263 rows are assigned to the root default team and read back (after R3's "done").
  - **Step 1 probe.** The probe ran on the administrator's second account (`rbu1s1_probe_log.json` in the session scratch).
    - The move held: the account is in BU1 and the BU1 default team.
    - Its field-security profiles are unchanged (none).
    - With `DoNotMoveAllRecords`, all 5 of its rows stayed in the root: 2 mailboxes, a queue, user settings and 1 outbox row.
  - **A role from the target unit, assigned before the move, does NOT survive it.** Every role is stripped, so Q12's pre-assignment path is out. The owner restores the administrator's System Administrator role from the Power Platform admin center. Step 3 therefore runs last, while the owner is at the admin center.
  - **Probe roles restored.** The BU1 Console and Office Add In copies are assigned; Basic comes through the BU1 default team.
  - **Outbox row not moved.** Setting the outbox row's owning unit was refused: Dataverse requires the row's owner to hold Read on the table, and no role the account holds grants Read on Notification Outbox (only Core User and the admin and service roles do).
    - The row stays in the root with the same owner. Nothing reads it as that user.
  - **Before step 2.** Check, for each mover's owned tables, that the mover's BU1 roles hold Read, or expect the same refusal.
- **Step 2 done (2026-11-01).**
  - **Who moved.** All 10 humans are in BU1 with the planned BU1 role copies, all read back:
    - Core + Console + Office Add In: Chelsea, Jessica, Lori, Ralph Dewey, Demo Access;
    - Console + Office Add In: Jane, John, Eyal, Jake;
    - none: the admin-mode account.
  - **Rows.** Every owned row (mailboxes, queue, user settings, navitems, outbox) is now in BU1 under the same owner.
  - **How the rows move.** Under the default move, the mailbox and queue move inside the call. Every other row moves in a platform async job ("Update business unit for all records to Owner Business Unit", operationtype 95), which completed in about 30 s per user.
  - **Steps 4 and 5 must wait for that job before reading back.**
- **Step 4 done (2026-11-02).**
  - **Dry run.** A fresh dry run after step 2 gave the same 687 explicit Assigns as step 0. The 3 `sprk_workoffice` rows are skipped: the BU1 team's role (Basic User) has no Read on that table, so Dataverse would refuse that owner. They stay with the administrator.
  - **Roots.** 30 roots were assigned at 13:35:48Z. The reconciler's ordinary-moves pass carried all 119 children by 13:43Z (about 8 min).
  - **The rest.** Then 654 more: 651 assigned and read back (owner = BU1 team, BU = BU1); 3 contacts were already on the BU1 team.
  - **Grant rows.** The 32 grant rows were all non-secure: 17 under records that moved in this step and 15 under records already in BU1.
  - **Failures.** None, and no row was overwritten.
- **Step 5 done (2026-11-02, inside a window agreed with R3 and ebilling).** Both dev BFF app users are in BU1.
  - **Roles.** The roles are the BU1 copies of exactly the set each held before. The time with no roles was 6.8 s and 4.0 s.
  - **Profiles.** Field-security profile membership is unchanged, compared by id: Identity Link Writers, BFF-Managed Field Writers, Standing Grant Administrators, System Administrator.
  - **Records.** Both platform record-move jobs completed, with 0 rows left in the root (a live count per owned table).
  - **Health.** BFF /healthz and /healthz/dataverse were 200 afterwards.
  - **Remaining.** Step 3, the administrator's own account, is the last step. The owner restores System Administrator from the Power Platform admin center.
- **Step 3 not done, by owner decision (2026-11-02).** Dataverse refuses a self-move unless the org setting `DoNotRemoveRolesOnChangeBusinessUnit` is on. Nothing changed.
  - The owner chose to leave the administrator's account in the root, over turning that setting on.
  - **Consequence, accepted.** Records that account creates unfiled are owned by the root team (the creator's unit), so its own test data does not take the customer shape.
- **Move closed (2026-11-02).** All 11 interactive humans except the administrator, and both dev BFF app users, are in BU1. The customer families are owned by the BU1 team. The 156 other app users stay in the root (Q3, Q4).
  - Rollback source: `rbu1s0_snapshot_*` in the session scratch.

## 2026-11-05: Decision Records and Signals for flagged licensed users (owner, from the ebilling 082c-2 review)

**Question.** A system user flagged `sprk_isexternal` is a licensed user (for example, licensed outside counsel). The question was whether such a user should read Decision Records (`sprk_decisionrecord`) and Signals (`sprk_signal`), through the model-driven app or through the BFF's caller-scoped reads (the assistant `dataverse.*` tools and `GET /api/v1/records/{table}/{id}/family`).

**Facts checked on dev (2026-11-05, read-only).**
- These roles grant Read on both tables:
  - Spaarke Basic User (user depth);
  - Spaarke Console User (deep);
  - Spaarke Ontology Administrator;
  - Secure Record Owner;
  - the service and admin roles.
- **Every member of a business unit gets Spaarke Basic User through the unit's default team.** Records are team-owned (D-11), so a member reads team-owned Decision Records and Signals through that role alone.
- The one enabled flagged user on dev is the owner's guest account, and it holds Spaarke Console User. Removing that role would take away the Console and would not stop reads through Basic User.
- **No partner or contact path reads these tables.** The external modules don't list them, the external SPA doesn't read them, and the notifier sends fixed text. The only external touch is an existence check that returns true or false.

**Decision.** Owner, 2026-11-05: option "same as licensed users".
- A flagged licensed user reads Decision Records and Signals as their Dataverse roles allow, like any licensed user and the same as in the model-driven app.
- No role change and no code change; Console access is unchanged.
- This matches the solution approach: Decision Records are for licensed Power Apps users only; contacts and partners have none.
- It is the same class as round 77 (role depth for flagged users).
- The BFF's invoice-family hiding for flagged callers stays as it is: it narrows rows by invoice visibility and does not narrow columns.

**Rejected.** Option "exclude flagged users": refusing the two tables to flagged callers in the BFF read tools and the family route. Roles can't express it, because Basic User comes with unit membership. It would also limit expected functionality for licensed outside counsel, and the model-driven app would still show the rows through their roles.

## 2026-11-05: Security roles: owner rulings on field-mapping task 046 (feature permission matrix)

The matrix and gap table are in `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md` §5.1 (fm task 046). uac-r2 applies the role changes on dev with the owner's go; field-mapping builds the role-file changes and the apply script.

- **Applied as additions** (owner, 2026-11-05):
  - G1: Core User gets Create, Append and AppendTo on `sprk_reportcard` (Deep). AppendTo lets a KPI assessment be filed under a report card.
  - G2: Office Add In User's AppendTo on `sprk_eventtype_ref` goes Deep → Global.
  - G4: Office Add In User's AppendTo on `contact` goes Basic → Deep.
  - G5: Billing Administrator gets Read on `sprk_procedure` (Deep). It is already on dev; the role file aligns.
  - G6: Office Add In User, not Basic User, gets Write on `sprk_document` (Deep), for the Word version save.
  - G7/G8: Office Add In User gets AppendTo on `account` and `sprk_budget` (Deep), for the typed event route.
- **Not applied:**
  - G3: Basic User stays as it is; the contact AppendTo comes through the Office add-on (G4).
  - Office To Do and the Console's Do lane stay Core User features.
- **Add-on roles may be held without a base role** (owner chose "standalone"). Each add-on must therefore meet its own features alone. Field-mapping extends the matrix and guard to check each add-on alone; the resulting additions come back to the owner as one batch before anything is applied.
- **Ontology Administrator is the designated cleanup role** for `sprk_signal`, `sprk_decisionrecord` and `sprk_budgetrevision`.
  - D-160/D-162 stand: it keeps Create, Write, Delete and Assign there. The owner wants a cleanup role other than System Administrator.
  - It is the only person role with those rights, held by a few named admins, with Dataverse auditing on for the three tables.
  - Every generic BFF path refuses changes to these tables (task 048), so the model-driven app, under this role, is the cleanup path.
  - Console User's Append and AppendTo on these tables stay.

## 2026-11-05: Security roles: owner rulings on the add-on gap batch (field-mapping task 046b)

field-mapping checked each add-on role alone against the feature matrix. Owner rulings, 2026-11-05, in this session:

- **Office Add In User and AI Analysis User are NOT standalone.** Neither gets the gaps it shows when held alone (Office: 6, including To Do save and events regarding an analysis; AI Analysis: Read, AppendTo and Write on `sprk_document`, the last being G9). Both need Core User. This narrows the earlier "add-ons standalone" ruling for these two roles.
- **Console User needs Core User.** It does not get the 28 Decide-lane rights it lacks alone. The guard records it as an exception to "standalone", like the two above.
- **Two removals (tightening):**
  - Ontology Administrator loses Create on `sprk_budgetrevision`. A cleanup role needs Write and Delete, not Create; creation stays with the table's writer. The rest of the cleanup ruling above stands.
  - Basic User loses AppendTo on `sprk_reportcard` (Deep). Core User now holds it (G1). field-mapping first confirms that no matrix feature needs it on Basic User.
  - The apply script only adds or raises, so the removals need their own reviewed step; uac-r2 applies them on dev under this go.
- **The root business unit's default team no longer holds Office Add In User on dev.** Removed 2026-11-05 by uac-r2 under the owner's go, before the 046b additions, so they reach only users who hold the role directly. It matches the Office add-ins guide: the role is optional and never assigned to a team.

## 2026-11-05: A secure project created from the Console wizard is secure from creation

The owner asked for the best technical and process answer.

**Decision (uac-r2, under the owner's delegation).** The wizard's create declares that the project is to be secure. The server then creates it through the same path as a record filed under a secure parent (field-mapping task 049): secure and isolated from creation, with the Assigned-To pass run after isolation completes. `provisionSecureProject` keeps the container and the rest of provisioning, and is a no-op for what is already done. field-mapping builds it in 049 (they own the wizard and the create path); uac-r2 reviews it.

**Why not change rule A3 as well.** A3 ("an Assigned-To grant that existed before the record became secure is kept") protects people already working on a record that is secured later. Changing it would remove their access, and this case doesn't need it: the fix is to stop the wizard's project being a non-secure record before it is secured.

**Checked on dev, 2026-11-05:** no secure project holds an active granted or shared Assigned-To row, so no existing data needs repair.

## 2026-11-05: Who holds Spaarke Office Add In User; the next dev deploy

- **Office Add In User is for licensed core users** (attorneys, paralegals and the like), assigned directly, never through a team. After its removal from the root default team, four dev service or demo accounts no longer hold it (# Accounts Payable, # Invoice Processing, # Spaarke Get Started, # UAC Child BU Test User). The owner ruled that none of them gets it back. Office add-in saves by those accounts are refused, as expected.
- **The next dev BFF deploy waits for field-mapping 049.** Master `0f6618094b` (#2573, field-mapping 043) is not deployed alone. One combined deploy follows 049's merge: the BFF plus the LegalWorkspace, SpaarkeAi, CreateProjectWizard and AI.Widgets code pages. Each peer re-checks the combined SHA; ontology's OK covered `0f6618094b` only.

## 2026-11-06: Basic User keeps AppendTo on report cards (046b removal R2 not applied)

The owner's removal of Basic User's AppendTo on `sprk_reportcard` (2026-11-05, above) was conditional on no matrix feature needing it. field-mapping's re-check found two that do. Sending or replying to an email filed against a report card asks AppendTo on each regarding record as the caller, and so does re-filing an email to a report card. The Connections editor offers Report Card as a filing target. Under the ruling's own condition the removal is not applied, and Basic User keeps the privilege. field-mapping adds matrix rows for communication send, reply and re-file so the guard checks them.

Removal R1 (Ontology Administrator loses Create on `sprk_budgetrevision`) stands and was re-verified: only the writer identity creates budget revisions.

If the owner later wants Basic-only users unable to file emails against report cards, that is a separate change (the Connections editor and the regarding map), not a role edit.

## 2026-11-06: Dataverse auditing and field-secured columns

ontology turns on Dataverse auditing on dev for the Spaarke tables and changeable columns (the owner's direction in ontology's session: find what changed and why when there is an issue). Two access rules come with it:

- **`sprk_invoicesubmission.sprk_findingsjson` stays audited** (owner, 2026-11-06, in this session). Once ebilling's option A ships, it holds timekeeper names and AI-quoted text. The owner accepted that past values persist in change history and that any later erasure must cover change history too. This replaces uac-r2's earlier position (column auditing off) and narrows the option-A condition "not logged" to application logs.
- **Change history stays System Administrator only.** On dev, no Spaarke role holds `prvReadRecordAuditHistory` or `prvReadAuditSummary`, so audit history exposes no field-secured value to anyone who couldn't already read it. Before any non-admin role is given those privileges, test that audit history hides field-secured values from a user without the field profile. Without that test, granting them would undo field security for the 102 secured columns.

## 2026-11-06: An AI-flagged quote from a line's own narrative may stay in Signal evidence (EB-D-189 condition 1 scope)

ebilling found that before 095d-2a-2, an AI observation quote already reached `sprk_signal.sprk_evidencerefs`, a column that is not field-secured. uac-r2 ruled that condition 1 ("names and quotes only in field-secured `sprk_findingsjson`") covers the re-run's stored members, not this quote.
- **Why:** the quote is kept only when it occurs inside the line's own narrative (`LineCodingGuard`). The narrative (`sprk_billingevent.sprk_description`) is not field-secured. Every role that reads Signals comes with a role that reads billing events at the same depth. The Signal is filed under the line's own core record. So the quote adds only the label that the text was flagged, for people who can already read the line.
- **Conditions:**
  - a must-fire test proves a quote outside the line's narrative never reaches the evidence or the review read;
  - the dependency is recorded where the containment check lives;
  - evidence text is not logged or indexed;
  - the review read stays internal.
- **Revisit when:** the narrative becomes field-secured, or a role that reads Signals no longer comes with billing-event Read. The quote then becomes non-citable.

## 2026-11-23: Partners may see a work assignment's parent matter and project names (spa-r4 task 031, FR-18)

The owner accepted (in this session) that the external work-assignments module may return `sprk_regardingmatter`, as it already returns `sprk_regardingproject`. A partner who reads a work assignment sees its parent's id and display name, even without a grant on that parent.
- **What this discloses:** a work assignment is a core record with its own direct grant. A partner can therefore hold one without reading its matter or project, and sees that parent's name. That includes a **secure** parent: a work assignment filed under a secure parent is itself secure, so the partner holds a named direct grant on that work assignment.
- **What it does not disclose:** a Restricted parent's name never reaches a partner by this path. Its children are Restricted too, and contacts read no Restricted record. Only the parent's primary name goes out (`@formattedValues`, filtered by `StripToReadableColumns`); no other column of the parent does, and a direct read of the parent is still refused.
- **Recommendation not taken:** uac-r2 recommended dropping `sprk_regardingmatter` and filing a fix that shows a parent's name only when the caller can read that parent. The owner chose to accept both columns.
- **Same review:** the other 11 task-031 columns were approved by uac-r2 (see the task-031 notes in the SPA-r4 project).

## 2026-11-24: External messages may carry the thread GUID (spa-r4 task 035, FR-22; owner chose option A)

**Verdict (uac-r2): APPROVED, with conditions.** `ExternalMessageDto` gains exactly one property, `threadId`: the `_sprk_communicationthread_value` GUID, or null. The value is read in the app-only by-regarding read (`CommunicationThreadReadService`) and carried on `ThreadMessageDto` as an optional property, default null.

**Why a raw GUID is acceptable and no per-response opaque key is needed:**
1. Holding the GUID grants nothing. No external route takes a thread id as input: GET and POST `/api/v1/external/{root}/{id}/messages` key on the record, and the post derives its thread server-side. Record ids are already exposed on this surface (lookup GUIDs, task 031).
2. The internal-only, private-thread and privilege filters run before the projection, so the only thread ids exposed belong to messages the caller can already read.
3. The external notification feed (`ExternalNotificationFeedEndpoints`) builds its own `ExternalNotificationDto` from `ThreadMessageDto`, so the new property does not reach it. That stays true only while no external endpoint serializes `ThreadMessageDto` directly.

**Conditions:**
- (a) Project only the id: no thread name, subject or other thread column.
- (b) No future external route may accept `threadId` as input. Posts keep deriving the thread from the record. If a thread-keyed route is ever needed, it needs its own UAC review.
- (c) Never serialize `ThreadMessageDto` straight to an external caller. Every external DTO keeps an explicit allow-list projection.

**Tests:**
- must-fire: an internal-only message, and a message on a private thread, are still filtered, and their thread id does not appear anywhere in the response;
- must-not-fire: a normal message is listed with its `threadId`;
- a message with no thread lookup yields `threadId: null`, not a failure;
- the serialized `ExternalMessageDto` property set equals the allow-list (a reflection or snapshot test);
- the notification-feed DTO property set is unchanged.

There is no live change. The work goes into the next dev BFF candidate, on the owner's exact-SHA go.

## 2026-11-27: Creating a task from a communication needs Read as well as AppendTo on the record (#3317, D-3181 extended)
**Rule (D-3181, the owner's):** when a create copies a referenced record's name onto the new row app-only, the caller must hold Read **and** AppendTo on that record (all-of), checked as the caller. AppendTo alone does not let a caller learn a record's name.

**Owner, 2026-11-27 ("Yes"):** the rule also covers the communication create-task routes (#3317): the ad-hoc task route and the proposal create-task apply, which copy the regarding record's name into `sprk_regardingrecordname` through TaskActionCore. A caller with AppendTo and no Read gets the same 403 as for a record that does not exist, and nothing is created.

Shipped in PR #3324 (squash `bc22f35481`): `CommunicationRecordAuthorizationFilter.AuthorizeTaskCreateAsync`, contract tests (must-fire "no Read" cases, byte-identical 403), and feature-role guard rows (Core: Read and AppendTo at Deep on the 12 regarding tables). Not yet on dev; it goes in the next dev BFF candidate.

Not covered, owner ruling open (#3323): the other AppendTo-only name copies (thread re-file, the send's ancestor stamp, platform lookup display names, the playbook CreateTask node).

## ADR-052 detached caller run: owner confirmation in uac-r2 (2026-12-01)

**Owner, 2026-12-01 ("Go f796f0f763; confirm"):** confirmed rows 1a and 1b of the ADR-052 amendment.
- **Row 1a:** a user-started JPS playbook run, `spaarke_run_playbook`. First signed off 2026-11-26 in the mcp-r2 session.
- **Row 1b:** `spaarke_get_matter_summary`. First signed off 2026-11-30.

**Known limit, accepted by the owner:** access is checked once, at the start of a run. App-only SPE broker reads do not see a revoke for up to the 50-minute cap.

**Condition on 1b:** the stored matter summary (`sprk_matter.sprk_recordsummary`) may hold only what every matter reader may see. The uac-r2 access review of r2 (b68b97edba) found that the summary is built from the generating caller's finance access and from documents narrowed for that caller, then stored where any matter reader can see it. That is a blocker; mcp-r2 is fixing it before the #3259 merge.

uac-r2 read the amendment text on 2026-12-01 and has no other access objection. Before that, uac-r2 had reviewed only the task 030 caller path.

## Stored matter summary: who may read it (owner ruling in uac-r2, 2026-12-01)

**Owner, 2026-12-01:** "the summary is only on the model driven app form and therefore only accessible to licensed users; if the user has access to the record then they have access to read the summary including content from any fields / documents related to the record."

- **Ruling:** `sprk_matter.sprk_recordsummary` may carry content from the generating user's view, including spend and narrowed documents. Anyone with Read on the matter may read it. This replaces the 1b condition recorded above (stored output limited to what every matter reader may see); the uac-r2 blocker on r2 (b68b97edba) is withdrawn. It agrees with mcp-r2's D-032-finance-shared.
- **Facts checked before the ruling (r2 at b68b97edba):**
  - The external plane does not expose the column: it is not on the matters module's ReadableColumns, and fetch and record refuse or strip it.
  - CIAM identities are refused by MCP.
  - A same-tenant B2B guest with Dataverse Read on the matter can read the summary via the MCP tool or directly in Dataverse. Under this ruling that is intended: record access means summary access.
- **Wording:** the ADR-052 row 1b known limit should state the owner's rule ("readable by anyone with Read on the matter"), not "external users excluded by surface", which no code enforces.

## Front Door "requester content" gate follows the upload's creator stamp (uac-r2 main-session ruling, round 75 authority, 2026-12-02)

**Asked by intake-pipeline-r1:** the document gate on its classify route (021c-4) and submit route (021c-5), `IntakeRunStore.IsRequesterContentAsync`, matched only `sprk_createdbycontact`.

**Problem:** `ExternalDataService.StampCreator` writes exactly ONE creator column. A principal that carries a systemuser gets `sprk_createdbyperson`; any other principal gets `sprk_createdbycontact`. So a requester signed in as a systemuser (for example a licensed user resolved through the stored home-directory link) got the uniform 404 on their own uploads.

- **Ruling, option (a) in mirrored form:** the gate reads the same column the writer stamps, with the same rule. If the principal carries a systemuser, `sprk_createdbyperson` must equal that systemuser id. Otherwise `sprk_createdbycontact` must equal the principal's contact id. It never accepts "either column": a systemuser principal is not matched on a contact id.
- **Single source of truth:** the gate and `StampCreator` share one rule, a helper or the same selection code, so they cannot drift.
- **Fails closed:** a blank or mismatched column, a principal of neither kind, or an empty id is a refusal, with the same uniform 404.
- **Narrowing only:** the parent record gate (`RightsForDocumentParentAsync`, Create) still runs first and alone grants access. This gate only narrows the route to the caller's own uploads, so a wrong `sprk_createdbyperson` value cannot widen access beyond the parent's Create right.
- **Tests:** one must-pass case per principal kind. Must-fail cases: a systemuser principal against a contact-stamped document, a contact principal against a person-stamped document, and a blank creator column.

**Why this is clear-cut:** it matches the Model 1 sign-in decision (ADR-028 A9, recorded in project CLAUDE.md §3), under which a licensed user resolves to their systemuser. It also keeps D1/C9's rule that "Created By" says who a record is FOR: here it narrows, never opens.

## Front Door submit route uses the create route's workforce ceiling (uac-r2 main-session ruling, round 75 authority, 2026-12-03)

**Asked by intake-pipeline-r1:** which `WorkforceRoleCeilingGate` set `POST /api/v1/external/servicerequests/{id}/submit` (021c-5) requires. The draft used `UploadServiceRequestDocument`. The design note named `SubmitServiceRequest`. A third option was a new Write-on-request set.

- **Ruling:** use `SubmitServiceRequest`, which is Create on `sprk_servicerequest`.
- **First answer, withdrawn the same hour:** I first ruled a new Write-on-request set. A read of the role on dev showed that "Spaarke Internal Contact User (Workforce)" holds Create, Read, AppendTo and Delete on `sprk_servicerequest`, and not Write. So the Write set would refuse every workforce requester. Fixing that would mean widening the owner's baseline role (round 101), which a single route does not justify.
- **Why Create fits:**
  - Everything the route writes is app-written intake state: the stage, the channel and the current-run pointer on the request, plus the processing-job row.
  - The caller's act is completing the creation of their own request.
- **Why not the upload set:** submit creates no document.
- **What does the narrowing:** the parent record gate (`RightsForDocumentParentAsync`, Create) and the requester-content rule (the ruling above).
- **Tests asked for:**
  - must-fail: a role without Create gets a 403 before any record read;
  - must-pass: a CIAM partner and a licensed systemuser skip the ceiling;
  - a route-map assertion of the declared set.

## External-access hand-off: uac-r2 takes ten issues from spa-r4 (owner ruling in uac-r2, 2026-12-03)

**Ruling (owner, this session):** "Take all ten". spa-r4 (R4 archived) handed off ten external-access BFF issues, relaying the owner's "these need to be explicitly handed off and prioritized to be reviewed and fixed, not deferred." The owner confirmed it here, so these ten are exceptions to the round-90 wrap-up rule: they are fixed in uac-r2, not filed onward.

**Order:** #3433 D-52 (per-row document canDelete), #3313 D-46 (contact-store log text), #2687 D-2 (event create Location -> the existing `GET /api/v1/external/events/{id}`), #2688 D-3 (canCreate ceiling test gap), #2854 D-19 (assignee picker plane), #3153 D-39 (per-tab entitlement codes), #2270 (foreign-environment contact owner, owner's option (a): customer-BU column on `sprk_dataverseenvironment`), #3154 D-40 (principal precedence; design goes to the owner before code, ADR-028 A9), #2800 D-13 (delete the external to-do routes only after R4's fixes are live and the owner has retested), #2278 (contact owner backfill; live data change, owner go per environment).

**Still needs the owner:** #3154's precedence rule; #2800's retest; #2278's per-environment go; any deploy (exact-SHA go here). The rest of round 90 is unchanged.

## #3154 (R4 D-40): a licensed user linked to a WorkforceHome contact gets that contact's grants too (owner ruling in uac-r2, 2026-12-03)

**Ruling (owner, this session): "Yes, union".** A licensed user whose systemuser is linked (ADR-028 A9 stored link: home tid+oid on the systemuser) to a WorkforceHome contact keeps resolving as the systemuser, and the contact's record grants (`sprk_externalrecordaccess`) join the systemuser's composed rights.

**ADR check (project CLAUDE.md, 2026-10-13 rule):** no conflict. ADR-028 A5 already defines the systemuser branch as "Dataverse's own answer via app-only impersonated read ∪ contact grants" and says the contact-grants union term MUST be kept; the ruling decides which contact's grants that term reads (the A9-linked WorkforceHome contact). Resolution order and the token model are unchanged (A9: the systemuser is reached only through the stored link, never by email).

**Bounds for the fix:**
- Vetoes apply per term, as the evaluator does today: Restricted drops every contact term (the linked contact's included) and the systemuser's own answer only when that user is flagged external; the deny list and Secure suppression apply as for any principal.
- The link must be the stored A9 link, matched by the field-secured columns, never the unsecured key mirrors and never by email; an unreadable link adds nothing (fail closed).
- Entitlement codes (record tabs) follow the composed rights, so the linked person sees the tabs the contact's grants open.

**Review decisions (main session, 2026-12-03, under round 75: clearly consistent with the per-term-veto bound and NFR-01).** The Opus adversarial review of 63a998df09 found no way to the union without a genuine stored link and no skipped veto, but:
- **The workforce role ceiling binds the linked term.** A write whose required right comes only from the linked contact's grants (not the user's own Dataverse answer, not the derived contact) must also pass WorkforceRoleCeilingGate, as when the contact signs in itself. Otherwise the person could do what neither identity can alone. The existing derived-contact gap (B-17) is filed separately.
- **A No Access entry naming the linked contact removes a Secure record whole** (Q4), as one naming the user does: the ruling treats them as one person. On a non-secure record it cuts only the linked term.
- **Grant notices and Assign Task follow the union:** a grant to a linked contact emails as for any contact; the Assign Task gate decides as the linked systemuser.
- **Scoped (owner ruling in uac-r2, 2026-12-03: "Keep it narrow"):** only home-scheme sign-ins get the union (Spaarke-tenant sign-ins do not); only direct record grants and organization-named grant rows count (standing grants and org expansion do not). Delete-own of rows created as the linked contact is filed (narrower, not wider).
- **Round 2 (second Opus review of fb58b0a201, main session 2026-12-03, narrower and fail closed):** the linked term is bound exactly as the contact signing in itself would be: on any external route whose workforce ceiling is unmet, ALL linked-only rights are stripped, Read included (closes the delete-own path that passed on linked-only Read plus the creator stamp, and the read-route gap). A grant notice to a linked contact is suppressed for a walled systemuser. An unreadable linked-contact lookup counts as an unknown veto subject (secure candidates removed whole), never as "no link". Affordances are worked out on the principal bound to the matching write route (closes #3619).
- **Round 3 (third Opus review of 1150b9a3f1..9444298a85, main session 2026-12-04):** the binding covers the table the route actually returns, not only the root's table: module data `/fetch` and `/record` bind to the module's read set, the notification feed binds each section (messages, e-billing) to its read set, and `GET /events/{id}` binds per parent with `ReadEventsCeiling`. A right Dataverse itself grants is never "linked-only" for the ceiling, so a linked user keeps every action they have without the link. A grant notice is also suppressed when a wall on a NON-secure record cuts the linked term. **A wall naming the linked contact keeps binding after that contact is deactivated or removed:** the contact adds no grants but stays a veto subject (a wall names a person; dropping it because the row was deactivated would fail open on a secure record). A removal with an unproven marker is an unknown subject, so secure candidates are removed whole. Pre-existing gap filed: #3628 (task recipient gate ignores the ceiling).

## Unknown Access Permission fails closed; share removal decides like share grant (owner ruling in uac-r2, 2026-12-05: "Yes fix both")

The owner was asked "Fix both #3705 and #3707 to fail closed?" and answered "Yes fix both".

- **#3705:** in every access-ENFORCEMENT reader, an `sprk_accesspermission` value that is not null and not Standard/Limited/Restricted ranks as **Restricted** (the most restrictive level). Null stays Standard. No stored value is rewritten because of an unknown value: writers and the child reconcile keep counting it as undetermined and reporting it.
- **#3707:** share REMOVAL for participants flagged external decides Restricted the same way share GRANT does: the message's own value first (Restricted or unknown → Restricted), then the value it inherits. This covers an unfiled message, and a filed message set stricter by hand (round 87 floor). An inherited value that cannot be read still removes nothing (logged), as before.
- **Correction to the #3700 review's K1:** the access-permission job already barred an UNFILED message whose own value is Restricted (R3 finding 9). The remaining gaps were an unknown own value (reported only) and a filed message's own hand-set Restricted value.

**ADR check:** none in conflict. This narrows access only (ADR-003 / NFR-01 fail closed) and is consistent with round 76 ("Restricted wins").

**Revision (main session, 2026-12-05, round 75 authority: narrower than the bullet above and consistent with the owner's fail-closed ruling).** Share removal decides on a communication's EFFECTIVE value, not its own value first:
- filed: the value it inherits (an unknown value on what it is filed under ranks Restricted; a value that cannot be READ still removes nothing, logged);
- filed under nothing: its own value (Restricted or unknown → remove).
Why: the reconciler writes a filed communication's stored value from its parent in both directions, so a hand-set stricter value does not last (the round-87 gap, filed as #3721). The stored value can also be stale right after a re-file. Reading it first would revoke shares that should stay, and make access flap. Share GRANT stays stricter (own value first): it only withholds, and the backstop retries.
Before any deploy of this rule, count rows whose value is unknown (2026-12-05 on dev: 0 in matters, projects, work assignments, communications, documents, To Dos and events). An unknown value on a root ends paired external grants within one job cycle, and those grants are not restored automatically.

## Governing principle for related records and messages (owner, uac-r2, 2026-12-05)

The owner, replying about #3721: "whatever the correct setting the key is that if a user has access to a record then they have access to the messages (and any other related records). The only exception is if the message is private or internal and the user is external (or for records if the record is explicitly at an access level that excludes the user)."

How it applies:
- **Default:** access to a record means access to its messages and other related records (the 1-hop inheritance).
- **Messages:** the only exclusion is a message marked private or internal, with an external user (contact, or systemuser flagged external).
- **Related records:** excluded only when the record itself is explicitly set to a level that excludes the user (Restricted, or Secure for those it does not name).
- **#3721:** a message an internal user sets Restricted (internal use only) by hand must keep that, even when its parent is Standard, so external users are excluded. Today the reconciler overwrites it with the parent's value. The fix keeps the stricter own value (as documents already do) and enforces max(own, inherited) for external users. Internal users are unaffected.
- **Open point:** what "private" covers for internal users who can see the record (Direct messages) will be checked against today's behaviour before anything changes.

## #3721: a message's "internal" mark is Internal Only (owner, uac-r2, 2026-12-05: "Option 1: Internal Only")

This replaces the "#3721" and "Open point" bullets of the governing principle above.

The owner was asked whether a message's "internal" mark should be the existing Internal Only flag (option 1) or a new per-message Access Permission like documents have (option 2). They answered "Option 1: Internal Only".

What mapping found (2026-12-05):
- **Private:** a private Direct message can never be filed under a record (refused at write); internal non-participants cannot read it. No conflict with the principle.
- **Internal:** `sprk_isinternalonly` already exists. Every BFF read hides a message from external callers (contacts, and systemusers flagged external) unless the flag reads exactly `false`. The parent's Access Permission does not affect this.
- A filed message's own `sprk_accesspermission` cannot be hand-set: the form locks it, the update route reverts it and the reconciler rewrites it.

The rule:
- A filed message's `sprk_accesspermission` keeps following its record (unchanged). A message is made internal with Internal Only.
- **The gap to close:** Dataverse shares can give a user flagged external Read on a message that is not explicitly shareable (Internal Only true or unset). One path: a secure record's shares are mirrored onto its messages. Such a user could then read the message outside the BFF. These shares are withheld and removed, failing closed like the Restricted bar. Direct messages with an external participant are checked before any change.
- No schema change. Auth work: two full Opus adversarial passes. A deploy needs the owner's go.
- **Finding (main session, 2026-12-05, after the ruling):** the Option 1 rule is already built (tasks 191c-191h, merged):
  - The secure mirror, the Direct participant shares and the External-team pass all withhold shares to users flagged external on a message the external predicate hides. Internal Only true or unset counts as hidden.
  - Revoking shares already held is gated by `ExternalAccess:ExternalTeamShare:WritesEnabled`.
  - Moving flagged users out of customer business units (where role depth reaches non-secure rows) is gated by `ExternalAccess:FlaggedUserPlacement:WritesEnabled`. It also needs the External Collaborators unit and role (`Set-ExternalCollaboratorRole.ps1`).

  On dev all three are off or missing: the unit does not exist, and neither setting is present.

  Dev reports (24 h, 2026-12-05):
  - The External-team pass plans flaggedUserRevokes=0.
  - The placement job reports 1 flagged user it cannot place (unit missing).

  So no code change is needed for #3721. What remains is task 191i, the dev rollout: a read-only inventory, then steps that each need the owner's go.

## word-add-in-r1 task 154 S13 re-ruled: the email-document mirror writes the create-path shape (uac-r2, 2026-12-05)

The earlier rule ("the mirror writes only `sprk_related{type}`") rested on the premise that every reader follows both link families. That is false on master: form subgrids, semantic search "associated only", the external record document lists, MCP list/get document, the relationship graph and the add-in record card read the direct lookup only. Ruling: **Option A**. The mirror writes the communication's primary record to the direct lookup and the others to `sprk_related{type}`, and clears stale values. That is the shape the create paths already write. Retiring the direct lookups stays one later migration that moves readers and rows together.

Conditions:
- The mirror is the only writer of both families on an email document. Field mapping keeps refusing every filing lookup. The guard widens only for the mirror's direct column of the primary type, with the id taken server-side.
- One If-Match write, never a half state.
- The secure-root refusal covers the direct target too.
- Owner, access-permission floor, secure-child status and container follow the new governing parent through the existing write path (a move never lowers an explicit level), or the move is refused.
- External lists: the document follows the primary record under the usual per-row narrowing.

## #3732 external-flag cache: option (a) (owner, 2026-12-05 ~23:10Z, in the uac-r2 session)

The owner chose **(a)**: `SystemUserIdentityResolver.IsExternalAsync` caches only a `true` (external) answer. A user who is not flagged is re-read from Dataverse on every check, so a newly flagged external user is never treated as internal by the BFF. The cost is one read per check for internal users. The cache moves from raw `IDistributedCache` to `ITenantCache`, with the tenant in the key (ADR-009). Rejected: (b) a 60 s TTL, which shrinks the window but keeps it; (c) accept 10 minutes.

## 191d OQ-1: the External Collaborators default team holds NO field-security profile (owner, 2026-12-06 ~01:50Z, in the uac-r2 session)

The owner chose **(a)**. The External Collaborators unit's default team is on no field-security profile, not even "Spaarke BFF-Managed Field Readers".

**Why.** That reader profile is one profile on dev: about 180 locked columns, 15 of them `sprk_storedfile` (ebilling 088: never for this team). The owner's deciding fact: flagged external users do not use the model-driven app, only the partner SPA, and the SPA reads through the BFF (app-only), so a reader profile changes nothing they see there. A reader profile matters only to a flagged user who goes around the SPA (a licensed user can open the app URL or call the Web API); there, fewer readable columns is safer. Option (b), a second reader list without the Stored File columns, was rejected: it adds a second list to keep in step and shows about 49 more locked columns to direct access, for no SPA benefit. Option (c), the shared profile, was rejected: it overrides ebilling's rule.

**Consequences.**
- 191i step 3 is a no-op on dev: the team holds no profile today (`Set-ExternalCollaboratorRole.ps1 -Verify` PASS, 2026-12-06 00:26Z and 00:28Z).
- Code: every script that puts "every default team" on a reader profile must skip this unit, as it skips the ontology writer unit (one shared helper, `scripts/common/OntologyWriterUnit.ps1`, extended to a reserved set). The access-marker target's (p2) must expect this team OFF the reader profile. Until that change merges, nobody runs `Set-RecordCreatorPersonSchema.ps1 -Apply` (or another every-default-team `-Apply`) on dev without first checking it skips this unit.
- OQ-2 (the role's model-driven-app metadata privileges) is still open; the owner's SPA-only fact bears on it.

## 191e: the External-team share synchronizer on an ambiguous External Collaborators unit (main session, 2026-12-06)

Fix of the placement unit lookup (branch fix/uac-191e-placement-unit-guard). The lookup reports one of four reasons when the unit is not usable: name collision, the configured customer unit, not exactly one default owner team, or a role on the default team. Decided by the main session under the round-75 rule, because it is consistent with fail closed:

- **Name collision, or the configured customer unit:** the whole pass is refused, with no grant, revoke or re-own. With the customer unit, the "External team" would be the customer's own team, so a revoke would strip internal access.
- **Team count, or a role on the team:** REVOKES ONLY, meaning only the revokes a normal pass would make (a row the predicate still shows keeps its External-team share). External-team share revokes run when exactly one default team is identified, and flagged users' own share revokes always run. The job reports Incomplete, not ok. No grant and no re-own; the status is Incomplete, with an Error each pass. Revoking is the safe direction; stopping revokes too would leave stale external access in place until an administrator fixed the unit.
- **Record ownership:** a flagged creator is refused (ActingUserUnresolved) when the configured customer unit is one of the External unit's candidates.
- **Census:** it keeps grading every other drift against the candidate unit, so one problem never hides the rest.

## K8: a service request's requester sees the emails filed to their request (owner, 2026-12-06)

Raised at the uac-r2 access gate of #3777 (word-add-in task 154). Owner ruling, confirmed in uac-r2: "Yes requester should be able to see email and attachments." A service request's requester sees the .eml and the attachments of emails filed to their request (through `sprk_relatedservicerequest`). Every existing veto still applies (deny list, Restricted, Secure, internal-only). The behaviour that shipped in #3777 (18c8aa0d1c) stands; no code change.

## ebilling-r1 task 121: uac-r2 agrees to flip `UntilTask191`, with conditions (main session, 2026-12-06)

The owner chose to finish 191i steps 5–7 on dev before uac-r2 agrees (2026-12-06, "Run 191i steps 5–7"). All three passed on dev (`notes/task-191i-migration-and-live-gate.md`). Dev's one flagged user now holds only the External Collaborator role, in its own unit, with no other team. So an internal role's Read on the Procedure tables no longer reaches it. uac-r2 agrees to the flip under these conditions:
1. **O-6 Read** (Global) on `sprk_procedure` and `sprk_procedureversion` goes to **Spaarke Core User**. A flagged user who still holds Core User beside the External Collaborator role is a placement failure that the placement job (`otherRoles`, Critical) and the secure census (Placement findings) both alert on.
2. **The External Collaborator role**, and any role 191 marks external, holds nothing on the three Procedure tables or on `sprk_storedfile`. This is a guard fact with a must-fire, as 121's constraint says.
3. **`sprk_procedureassignment`:** no role gets any privilege. uac-r2 directs none.
4. **`sprk_storedfile` stays dark.** The flip removes the until-191 rule for the Procedure tables only. The Stored File rule stays in the guard, renamed, until a separate uac-r2 agreement, because 121 grants nothing on it.
5. **Dev live run:** only after the BFF build with 191e (#3786, candidate 65) is live on dev, and with the owner's OK in ebilling-r1.
6. **Any other environment:** import the grants only where `ExternalAccess:FlaggedUserPlacement:WritesEnabled` is on and the secure census shows 0 Placement findings. Otherwise an unplaced flagged user holding Core User would read every Procedure.

Clarification (2026-12-06, asked by ebilling-r1): condition 3 means **121 adds no privilege** on `sprk_procedureassignment`. The existing Billing Administrator Read at Deep on it (agreed 2026-11-12, EB-D-220 / task 084f) stays, as the guard's one allowance on that table. Every other role, privilege or depth on assignments is still reported.

121 follow-up (2026-12-06, ebilling-r1 review questions):
- **Q1, condition 6 on the release path: (A).** Core User's O-6 Read is not in the SpaarkeMaster role source; `Deploy-EbillingBillingAdminRole.ps1` applies it per environment. Every run, dev included, first checks mechanically that no role a flagged-external user holds (directly, through a team, or through its unit's default team) is Core User or Billing Administrator, or holds anything on the four tables, and stops before writing if one does. Outside dev a plain run also needs `-FlaggedUserPlacementConfirmed`. Added by uac-r2: `-Verify` reports a missing O-6 grant as drift, and the deployment guide runs the script after every release import, so a release that resets the role is caught.
- **Q2, config-defined roles: (a).** 121's guard covers source role files only; script-applied roles keep their own guards. This is acceptable because (A)'s runtime check covers every role a flagged user holds, whatever its source.

## 2026-12-06: Round 36 item 2 narrowed: a status-only body on the communication filing route (word-add-in-r1 task 158)

The owner ruled this in word-add-in-r1's session; word-add-in-r1 relayed it, and uac-r2 gave the access agreement. Every association status except Resolved now counts as unconfirmed, no status included: the mirror writes nothing for it, and the backfill skips it and counts it per status. `PATCH /api/communications/{id}/filing` may carry a body whose ONLY key is `sprk_associationstatus`. A body that mixes the status with a filing column or any other key stays 400 `child_record.not_filing`.

Conditions:
- **Filter:** the same `Refile` filter, with the same answers as a filing body: the shape check first with no I/O, then Write on the communication as the caller. Unknown, unreadable and Read-only get ONE 403 (NFR-01: an unknown id must not be told apart). This was corrected the same day: the first wording said "unknown 404", which would let a caller test whether an id exists.
- **Values:** a defined option value or null. Resolved is the only value with an access effect, because it runs the mirror.
- **Write:** the status write is the caller's own PATCH, or else an app write of that one column after the caller's Write is checked.
- **Mirror on Resolved:** M5 (Read/AppendTo on each target as the person) is checked before anything is written. A refusal is 404 and nothing is written. A document the person cannot Write is left and counted in the response, and the status stands. Moved documents take their owner through `RecordOwnershipResolver` and their stamp through the shared path.
- **Undo:** moves nothing back.

uac-r2's three mixed-body 400 tests stay unchanged. Word-add-in adds the must-fire and must-not-fire tests, and uac-r2 reviews 3b's PR as the access gate.

## 2026-12-07: task 158 part 3f, the pair decides an email's owner (word-add-in-r1)

- **Inquiry replies (ontology D-216 R3-1).** Ruling: **Option A**. The pair (`sprk_regardingrecordid`) decides the owner of every communication, an inquiry reply included. When the service request and the matter are in different units, the request's team owns the reply, together with its documents, which already follow the pair.
  - B (a display-only primary) breaks condition 1: one rule.
  - C (dropping the request from the pair) breaks D-216's footer.
  - **Proviso cleared (2026-12-07):** ontology-r1 confirmed that R3-1 was its own task 176 review choice (13cafc14cf), not an owner ruling, and ruled A too (D-216 amendment). Its pinned conditions: only the owner changes; Access Permission stays CoreAncestorResolver's over both parents; `sprk_isinternalonly` stays true; the reply stays in the matter's Messages through `sprk_regardingmatter`.
- **Defect a** (a pair-only change never re-decides the owner): fix in 158, through one owner path (`ReparentAsync`). The 158 gate needs a must-fire test on at least `OwnedChildWrite.PlainUpdateAsync` and the inbound engine's plain write, plus must-not-fire: a pair-only change that keeps the first parent in primary order leaves the owner unchanged.
- **Defect b** (a failed owner write leaves the pair half-restored): fix in 158; the pair columns go into `restore`, with a test.
- **Defect c** (the family view places an email by lineage, not by its pair): a display mismatch, not an access change, because every family row is still read-checked. `RecordFamilyReader` is field-mapping-r1's (W7; #3862 is open on it). Fix it there or in 158 only with field-mapping-r1's agreement, so the two sessions don't edit the same file.
- **Condition 5 answered (word-add-in-r1, 2026-12-07):** 0 dev emails are mis-owned. Of 163 email communications with a primary record, 92 are under a Matter, 64 under a Person (which keeps lineage order), 6 under a Project (all in their project's unit) and 1 under a Service Request (in its unit). No one-off pass is needed. Defect c is filed as #3866 and offered to field-mapping-r1. `OrdinaryMovesWritesEnabled` is not to be turned on for them without the owner's go in uac-r2.

## 2026-12-07: task 158 review round, Undo of a primary and fill-only links (word-add-in-r1)

- **Undo of a primary (`clearPrimaryRegarding`) un-files the documents that follow the email.** The premise of condition (e), that Undo moves nothing, held only for a status-only Undo. The order stays: clear the filing (the mirror runs as the person), then reset the status, because an email and its documents are always filed alike (owner, 2026-11-27). Conditions:
  - Refuse before any write when the host has no status function.
  - Un-filing never loosens: a document keeps its stored `sprk_issecure`/`sprk_accesspermission` (round 87); one under a secure parent stays with Secure Record Owners; its owner changes only through `RecordOwnershipResolver`. Tests cover a secure C and a Restricted C.
  - A status reset that fails after the un-file is a defined outcome (filing cleared, status not, with a retry), never a silent success.
  - The copy is fixed, and the left-behind count is reported on the clear. A document the person cannot Write stays behind (G5).
- **Finding 12:** filling an empty `sprk_relatedcommunication` on archive children of an unconfirmed email is allowed under (k). It is fill-only, through the BFF app path only (task 188), and touches no owner, access flag or record lookup.
- **K7 (subject-first scope):** one rule for every `sprk_communication` type, not only email. The pair means "primary" for every type, and a type split would be the special case that condition 1 forbids. 158 adds a test with a non-email type (chat/ACS). #3866 follows the same rule. (Main session, round 75: consistent with the owner's rule.)
- **K5 (status writers outside the caller's PATCH):** `InquiryDispositionService` is fixed in 158 (the person goes on the mirror, so documents follow, with a test). `ReconciledEmailFiling` stays as it is: it is the owner-ruled 2026-11-25 Office confirm and uses the sanctioned G5 pattern (a caller Write check, then an app write). It is recorded as a known exception and filed as an issue for whether its documents should follow.
- **Inbound create path (pre-existing defect found in the 158 fix round 3):** a resolved inbound email's `.eml` archive and attachment documents are created after the mirror runs, with no record lookup, so they stay filed to nothing. Ruling: fix it in 158 by filing at create (Option A shape).
  - One computation, shared with the mirror and the backfill. One write, no create-then-patch.
  - The owner comes from `RecordOwnershipResolver` with C's pair; access comes from the shared stamp path. An internal-only C's documents stay hidden externally.
  - An undecidable case is created unfiled with the retry marker, logged, and never fails the inbound email. Not Resolved means nothing is written.
  - Tests: resolved, secure, internal-only, unresolved, idempotence with the backfill, and the undecidable case.
  - Existing rows stay for the backfill (condition n).
- **158 round 4, Q1 (condition 5 against F1 rule B):** Option A, a narrow amendment to rule B. A document filed to nothing follows C at retry when C's marker holds a create-path entry ("unfiled at create") for it. Limits:
  - Only the shared create helper writes the entry, keyed by document id, in the create sequence.
  - The entry is bound to C's filing at create time, and is void once C is re-filed, changes status or loses its marker.
  - It is one-shot.
  - The document must still be a classifier follower and still filed to nothing.
  - The retry runs the usual M5, owner and stamp path.
  - Must-not-fire: a document a person left unfiled or linked by hand.
- **158 round 4, Q2 (condition 3):** the create asks `RecordOwnershipResolver` for the document itself (`ForChild(document)` with C's filing staged), so the create and the mirror agree. The idempotence test covers the send `.eml`; any dev send `.eml` that would change unit is counted and left for the backfill.
- **#3880 (owner, 2026-12-07): message attachments follow their message, like email attachments.** Chat and ACS message attachments get a new "Message Attachment" source type that the classifier counts as a follower. They are filed at create through task 158's shared create-time helper, under the same conditions (1–8, plus the round 4 limits), and they follow a re-file of their message. A document filed by hand is still never moved. word-add-in-r1 builds this as a follow-up on #3880; it doesn't block 158.
- **158 round 5 (uac-r2 ruling on word-add-in-r1's adversarial findings, 2026-12-07):**
  - **F1 secure-source copy:** a row that already holds a filing link outside C's records is left as built (no C filing, no entry). The 2026-10-06 "a copy is as protected as its source" rule holds; tests cover both the must-fire and the must-not-fire case.
  - **F1 stale C:** C is re-read just before the create. If `BindingOf` has moved by the time the create finishes, C's marker is set (prior = the plan's filing, pending = the document) and the retry re-decides the owner.
  - **Known limits accepted:** (a) a person's file-then-unfile inside one */2 window, filed as an issue; (b) the two-write mirror move, which fails closed through the parent-derived value.
  - **(c) must be fixed:** a create-path entry retries only the documents it names. Moving C's older documents is the backfill's job, which needs the owner's go (condition n).
- **ebilling task 121 on dev (2026-12-07, ebilling-r1 on its owner's go):** 6 Global privilege adds, matching #3818 and the 2026-12-06 agreement (e876f5b6ff):
  - Billing Administrator: Create, Read, Write on Procedure; Read on Procedure Version;
  - Core User: Read on Procedure and Procedure Version.
  - Nothing was granted on assignments or Stored File. -Verify passed and a second run changed nothing.
  - Global depth on these user-owned tables is accepted: procedures are firm-wide reference data outside any record family, and matter-specific data stays on `sprk_procedureassignment`.
- **158 round 5b (2026-12-07):**
  - **NotConfirmed race: option A.** On the NotConfirmed outcome only, the helper re-reads C once after the create. If C is now Resolved, the new document is still filed to nothing and it is a follower, the helper writes one "unfiled at create" entry bound to C's re-read binding. The retry runs under the Q1 limits unchanged. The reason: confirming soon after arrival is an everyday path, and a document left unfiled with no entry never reaches a defined outcome.
  - **Item 4 deviation accepted:** a faulted pass that moved C still writes the overflow marker.
  - **Known limits accepted:** #3882, the two-write move, the K-1 second re-file, and the 42000-character overflow.
- **158 round 5d (2026-12-07):**
  - **Undecided and NotConfirmed entries use one rule:** the entry is bound to C as the fresh read in the entry write shows it. It is written only when C is Resolved with a pair and the document is still an unfiled follower. Otherwise no entry is written and the Error log says plainly that the document was left unfiled.
  - **Copy of a secure document:** any stamped filing link means the copy is left as built, whatever C's records are (option a). This applies the 2026-10-06 ruling as written; the copy never follows C off its secure placement.
  - **Known limits accepted:** a concurrent entry dropped after a faulted pass that moved C (logged Critical), and the {M}→{M,P} faulted pass that leaves the marker as it was.
- **158 round 5d, secure-source copy after a re-file (2026-12-07):** option (a). "Left as built" applies at create only. Once a person re-files the email through C's gate, the copy follows C like any follower, together with the .eml (which carries the same bytes), and `RecordOwnershipResolver` decides its owner again. This replaces uac-r2's earlier test (1). (b), which drops the source type, and (c), which exempts secure-only documents from rule B and contradicts round 84, are rejected.
- **158 round 5d, secure C re-filed during a create (2026-12-07):** (A), a known limit that fails closed. The document stays on the secure record with its marker pending until the next person action on C or the owner-gated backfill. Conditions: the retry logs a Warning naming the document and C, the backfill dry run counts these documents, and an issue is filed. (B), where a no-person retry acts on a person's gate decision stored in the marker, is rejected: that is stale delegated authority.
- **field-mapping-r1 create-latency design (019108539a), uac-r2 review 2026-12-07:**
  - **(4) Inline maker grant skipped when the maker already holds the share's exact mask** (incl. Share and AppendTo): accepted. Conditions:
    - skip only when the queued pass was submitted;
    - unknown, fault or 403 means not held, so the grant runs;
    - the skip is logged;
    - must-not-fire tests cover secure and Restricted records;
    - the 049b promise is tested on both paths.
  - **(2) Request access window for every create:** accepted, but the window must stop answering at the write, enforced by a guard, because post-write steps would read stale access. The other rules: open only when none exists, never over a commit window, same off switch, keyed to the caller.
  - **Single-flight:** a failure reaches every waiter and is never cached.
  - **Ownership-type-first:** if that read fails, fall back to today's order.
  - **Dev facts:** `sprk_matter` cascades Share only on 3 system relationships (`sharepointdocument`, `sharepointdocumentlocation`, `team`) and has no active processes. GrantAccess latency is unexplained; the virtual-entity cascade is the hypothesis.
- **#3896 (158) backfill dry run, 2026-12-07: option (b).**
  - **What it reports:** per marked communication, the count of pending documents and a total, plus a `pendingOnSecure` proxy sub-count, labelled as one that may over-count.
  - **How the proxy is computed:** through the shared Secure Record BU predicate.
  - **Reads:** app-only and read-only. A failed owner read is counted under `pendingOnSecureUnknown`, never dropped.
  - **Out of 158:** the read-only secure-exit question on the core (option c).
- **L2 Billing Administrator role step (provisioning-r1, owner decision that L2 runs it), uac-r2 2026-12-07.** Condition 6 for L2 stamps is met by provisioning-r1's three structural checks plus two new ones:
  - **Structural checks:**
    1. the External Collaborators default team holds neither of the two roles, nor any privilege on the Procedure, assignment or Stored File tables;
    2. a refusal if any group team holds them;
    3. the flagged-user walk.
  - **New checks:**
    4. `ExternalAccess:FlaggedUserPlacement:WritesEnabled` is on and the BFF build contains #3786 (191e);
    5. order: after the BFF and the setting, the External Collaborators setup and, on Model 1, the B2B flag step in Model 1 mode.
  - **Why the default-team check alone is not enough:** roles assigned later, directly or through a group, are caught only by the placement job.
  - **Grants and depths:** exactly the script's, from one shared data file. ebilling-r1 owns the file; uac-r2 gates changes to it.
- **L2 piece 2 (provisioning-r1; the owner is being asked about the defaults), uac-r2 2026-12-07:**
  - **H4b writes the whole 191 family:** CustomerBusinessUnitId, ExternalTeamShare Writes and ReownWrites, FlaggedUserPlacement Writes.
    - ON by default only on a fresh stamp.
    - An existing stamp gets report-only, then a manual gate with the planned counts, then the owner's go per switch.
    - The External Collaborators unit, team and role must exist first.
  - **L2 flag step:**
    - flag only guests whose directory resolves and is not a listed customer tenant;
    - an unresolved guest goes to a manual gate;
    - never clear a stored true;
    - no -AllGuestsExternal path (guard test);
    - refuse on an empty CustomerTenantIds;
    - runs after H11 and before the role step and placement.
  - **Gate:** all of it goes through the uac-r2 PR gate, with two adversarial passes on the flag step.
- **#3907 (task 158) gate, 2026-12-07: CHANGES REQUESTED.** Two Opus adversarial passes ran (A: filing core; B: routes, clients and guards). B found no F1 or F2.
  - **Must fix:**
    1. Undo racing a create: the helper un-files its own new document.
    2. A consumed or voided entry logs an Error.
    3. Create-race moves off a Restricted record wait for a person, like secure exits, with a `pendingOnRestricted` count.
    4. Parked emails' create entries are consumed in the job's skip path.
    5. The repair script requires a whole-checkout clean state.
    6. The PR names the three guard widenings uac-r2 approved (`DecideAsync` access-permission writer, `StampOneAsync` fill-only link writer, `ReparentPairMoveAsync` unfile exemption), and field-mapping-r1's agreement to the `RecordFamilyReader` edit is recorded.
  - **Owner question:** the PR changes `ReconciledEmailFiling` against K5 / #3878.
  - **Accepted as K:** the chip resets to null; a regression-pin test.
  - **Filed:** #3908 (vetoes not seen by the RetrievePrincipalAccess filing checks, pre-existing) and #3909 (inquiry disposition silent success).
- **Correction to K5 (2026-12-07): `ReconciledEmailFiling` was already decided by the owner.** The owner's 2026-12-06 task 158 ruling (1), option A, in word-add-in-r1's project CLAUDE.md and `notes/158-notes.md` §1, names the status-only confirm writers `ReconciledEmailFiling` (review panel Confirm and Office save), `InquiryDispositionService` and `MarkFiledBySender`. They run the mirror session with the person where there is one, and the same 403/409 shape applies. uac-r2's K5 line ("stays as it is") and #3878 missed that ruling. #3907's change follows the owner, so no owner question is needed. #3878 is closed as decided.
- **#3907 round 6 item 3 (2026-12-07):**
  - **Predicate:** a record counts as Restricted when `RanksAsRestricted(own value)` OR `IsRestrictedThroughFilingAsync`, with null meaning Restricted (as in `ProvisionProjectEndpoint`). If the code is extracted, it goes into one shared helper, never a copy.
  - **Scope, option (b):** every no-person retry move that leaves an effectively Restricted record waits for a person, as secure exits do. It is counted (`pendingOnRestricted`), logged at Warning, and needs no marker-format change.
  - **Item 1:** the Undo un-file's secure-exit hold is accepted as K.
- **#3912 gate (field-mapping-r1 create latency, access half), 2026-12-07:** my Opus pass plus their two found no F1 or F2.
  - **Rulings:**
    - F4: on a secure create, the creator share holding the mask satisfies condition 4, so the skip is fine. A failed queued submit must still grant inline (test).
    - 4e: option (a). A skip never grants and eligibility still decides; the must-not-fire tests are renamed to assert what they prove.
  - **Fixes before PASS:**
    - the single-flight "not kept" test gets distinct pending answers;
    - the window re-checks the generation after storing and removes the entry if it moved;
    - the 049b skip-path assertion is derived from harness state.

## 2026-12-07 ~21:40Z: #3912 fix-diff re-check, PASS (uac-r2 gate)

Fix diff 766ab4246a..dbbb62e647 (field-mapping-r1, create latency, access half). No F-class finding remains.
- Server: `MakerRightsReadTimeout` = 2 s, fails closed to the inline grant. `DecisionAccessWindow` re-reads the generation after the store and removes only the entry this read stored (`Keep` returns it).
- Tests:
  - the single-flight "not kept" test is now a must-fire control (per-call gates; the pre-write read returns a 2xx with different rights and answers last);
  - the Restricted test runs the queued pass and asserts that the BFF's own access check (`ComposeForCiamContactAsync`) gives None;
  - the secure skip asserts no share is written, and the queued pass writes the PendingConfirmation row;
  - 4b: full mask + failed submit → inline grant;
  - narrowed creator share → inline grant;
  - 049b is derived from the role table plus written shares at return.
- Nit (not blocking): the timeout test's 4.5 s upper bound may flake under load.
- Merge: needs the owner's go in this session for head dbbb62e647, plus field-mapping-r1's second adversarial pass (0085683a34 condition).

## 2026-12-08 ~03:00Z: data-onboarding-r1 WP-7 bulk-entry draft, uac-r2 gate positions

Applies to rows 2, 5, 6, 12 and 14 of their `notes/invariant-registry-contract.md`.
- **Q-U1, declined as written:**
  - No pure `DecideOwner` extraction. `ResolveOwnerOnlyAsync` reads inside the decision: the secure-if-any decision, the #2468/197a-2 Direct exception, and the contact rule. This project is in wrap-up mode.
  - Counter-proposal: a BFF admin route that resolves owners for a batch by calling `ResolveOwnerAsync` unchanged, with one lookup cache per batch. A refusal or fault rejects the row. They build it; it comes to my gate with two adversarial passes.
- **Secure rows refused on the bulk path: accepted.**
  - Secure means effective secure (own flag OR effectively secure filing parent), judged by the shared Secure Record BU predicate.
  - An unknown parent counts as secure, so the row is rejected. The same applies to filed contacts.
  - The route also refuses a secure answer, as a backstop.
- **Q-U2:**
  - No batch entry exists.
  - Accepted shape: enqueue the existing `AssignedAccessCreateGrant` job (`NewJob`) per migrated root, throttled. Release waits for the jobs to drain, and failed roots are listed. No new materializer surface.
- **Q-U3:** `sprk_externalidentifier` loads through the BFF single path or is dropped from R1. Don't admit the migration identity to I-24 (an owner decision; ebilling-r1 owns the guard).
- **Step 5:** role + recorded approver is accepted, with conditions:
  - its exact privileges are stated (team-owned creates need Assign);
  - no Share privilege;
  - not in the Secure Record BU;
  - never a BFF caller, and never in `AccessConferringRoles`;
  - row 2 also rejects the task 141 contact identity columns and the workforce link field.

## 2026-12-08 ~03:35Z: provisioning-r1 P2/P3 (L2 port of the 191 setup), uac-r2 gate rulings

- **Ruling 1:** create the External Collaborators unit, team and role on EVERY stamp (placement serves 191's flagged users, not only eBilling).
  - Port the script's must-fire guards. The JSON is the single source; OQ-2 is still open.
  - Idempotent: a wrong shape is refused at a manual gate, never repaired in place.
  - The unit is never the Secure Record BU or the customer BU. Defaults stay the owner's, in provisioning-r1.
- **Ruling 2:** port the Model 1 flag step as is: same classes and refusals, never clearing, unresolved → manual gate.
  - Added: a mismatch between the email domain and the UPN domain, or a missing domain, is unresolved, never "customer".
  - `CrossTenantInformation.ReadBasic.All` for the L2 Worker is acceptable; it is an owner-OK live Entra step.
  - Two adversarial passes.
- **Ruling 3:** no census endpoint.
  - A re-run of an existing stamp never turns the switches on; it stops at a manual gate (heartbeats + the owner's go per switch).
  - "Fresh" means no `provisionedOn` AND no business records; if either is unclear, it counts as existing.
- **Item 5:** prove the BFF contains #3786 by ANCESTRY of `e92d589816` from the manifest SHA. An unknown SHA fails closed.

## 2026-12-08: provisioning-r1 P1, PR #3925 (billing-admin grants file), uac-r2 review PASS

Head 70e91b134f. The file matches the earlier rulings (e876f5b6ff, ca894866e3, conditions 1, 2 and 6, D-185).
- The never-rules are kept and now also checked on the file rows: no Create/Write on versions or assignments, nothing on the Stored File, nothing for external roles.
- placementCheckTables is pinned to ExternalNeverTables.
- The script fails closed on a bad file and keeps its no-Delete/Assign/Share check.
- Nit: add an explicit must-fire guard that adminVerbs never names Delete, Assign or Share.
- Merging needs ebilling-r1's review and the owner's go in provisioning-r1.

## 2026-12-08 — Owner census for the generic bulk writers (data-onboarding-r1 task 014, field-mapping-r1 task 061)

Asked: a new `Registry` census disposition (A), a Pending waiver (B), or the writer calling the resolver (C). Ruled: none of them. The existing **`Seam`** disposition fits. The writer refuses any row with no `ownerid` bind, for every table, and binds what it is handed (`RefusesAndBindsTheOwner`). The batch owner route (contract row 5) is listed in `UnscannedWriters`, so the census asserts it calls `ResolveOwnerAsync`. Task 015 adds a pure registry check that the row's owner equals the route's answer for its source key, failing closed when the answer is missing. Until 015 lands, the seam refuses every child row, so 014 is green and fails closed with nothing waived. A was rejected because the disposition has no teeth before 015 (a waiver by another name); B because it is not needed; C because it copies the invariant onto the bulk path (WP-7). The scanner misresolved a member-access table argument (`request.Table`) to an unrelated `const Table`: a census defect, fixed in data-onboarding's branch with seeds that must fire and must not fire, reviewed by uac-r2.

**Upsert.** Allowed in the writer. Each row is resolved to Create or Update(stored) by a keyed read per chunk before checks run; an unreadable stored row is rejected as undecided. On Update:
- the writer drops `ownerid` (a load never re-owns);
- a stored row that is effectively secure is rejected (`I-2.secure_single_path`);
- a changed filing-parent lookup is rejected (`I-2.reparent_single_path`, the #3907 lesson);
- a changed Assigned * column is rejected (the create-grant job does not revoke).

The batch lease plus landing-key ownership makes read-then-send safe.

## 2026-12-08 — data-onboarding-r1 reviews: task 014 code, task 036 approval, task 021 migration role

**Task 014 (dbca49b552) — CHANGES REQUESTED.** The send logic is sound (independent Opus review plus mine): no Update→Create path, no ownerid on Update, row-version check always sent, registry always before send. Fixes required:
1. Reject rows whose caller columns or derived values name owningbusinessunit / owningteam / owninguser / sprk_securitybu (Create and Update).
2. Capture the owner as an immutable (table, id) at classification; bind a new reference at each build; the registry gets a copy (closes in-place re-owning).
3. Send guard: every `_entities.*Async` except Retrieve*/Get*; members without modifiers; every Entity construction only in the two builders; at least 3 sends found. Preferably a private-constructor token.
4. A contact/account owner test.
Nits: tighten the two census owner regexes; add two scanner KNOWN LIMITS lines (bare-name global fallback; a qualified table in a named file drops silently).
Accepted: ComputedTableBaseline (InvoiceLifecycleService; its only caller is the UnscannedWriter InvoiceSubmissionPersister), provided an ebilling issue is filed and cited.

**Task 036 — batch approval.**
- A Decision Record whose subject is an import batch is owned by the configured batch approver team. The rule is a no-core owner rule inside RecordOwnershipResolver, the same answer on create and in ForExistingRowAsync. It refuses when the team is missing or ambiguous, and secure-if-any still applies.
- No new OwnerSeam (it goes through DecisionRecordWriter), but the resolver needs must-fire and must-not-fire tests.
- The report and the Decision Record name no secure records (an aggregate count at most; that is their owner's call). The StoredFile copy is Routed with the same team.
- The BFF gets Storage Blob Data Reader at container scope on onboarding-staging. It is keyless and pinned in CustomerStampKeylessTemplateTests. The path is built server-side from the batch id, the hash is checked before the copy, and no other blob is read.
- Approvers: one owner team (by id, or by name + business unit); membership read server-side on every approval; four-eyes recommended (their owner's call).

**Task 021 — migration app user and role.**
- The app user sits in the customer main business unit (DEV: Spaarke Business Unit 1).
- R1 tables and processingjob: C/R/W/Append/AppendTo at Deep, plus Assign at Deep. Assign on processingjob only if those rows are owned by a team.
- `_ref` tables: Read + AppendTo, Global. sprk_recordtype_ref only if 015 derives the pair.
- systemuser: Read + AppendTo, Deep, AppendTo only once a person lookup is mapped. businessunit and team: Read, Global.
- BINDING for task 015: the registry refuses before the send any row whose resolved owner is outside the app user's business-unit subtree (root, Direct Messages, Secure Record). An unreadable parent is refused, so R1 cannot load under secure records.
- A preflight checks that the default team holds Read on each R1 table.

## 2026-12-08 — IP module OQ-2: rules-engine caller identity (agreed with conditions)

Owner decision (ip-module-r1, 2026-12-08): an in-process seam with no public endpoint. In a request, access is the signed-in user's; in background jobs, the BFF managed identity plus a named system actor. uac-r2 agrees, with these conditions:
- **Request path:** check the user's record access per right/family, then write app-only with RequestedBy = the user (a PersonBearingWriters entry). Batch reads (docket, impact preview) filter per right and leave unreadable rights out entirely.
- **Background path:** follows SignalReevaluationJob/TodoGenerationService.
  - Each creating member gets a PersonLessWriters entry; sprk_createdbyperson stays null.
  - Owners come from RecordOwnershipResolver (a Routed entry).
  - "Rules engine" is an actor code plus the §7.3 stamps, never a person, user or team row (the creator column confers access).
  - Queue messages carry ids only, and the job reloads before deciding.
  - No new privileges.
- **IP family as a secure root:**
  - The family plumbing lands first and is a uac-r2 review gate: sprk_ipfamily as a core root; its children in SecureChildLineage, secure-record-owner-role.json and the census ChildTables; the family stamp derived by CoreAncestorResolver.
  - Engine outputs outside the family carry no walled content (an aggregate count at most, the owner's call).
  - Ownership is decided at write time, never cached across a run.

## 2026-12-08 — data-onboarding follow-ups: 014 re-check, 036b stage runs, 021 script questions

- **014 re-check (0af416cda0):** all five round-1 items are fixed. Two should-fixes remain before PASS:
  - (A) deep-copy mutable SDK values (EntityReference, OptionSetValue, Money, collections) when building targets, so the registry can't change a parent lookup in place;
  - (B) no Upsert of any kind in the writer, and every CreateRequest Target is CreateTargetOf(.
  Then PASS with CI green.
- **036b stage runs (sprk_processingjob):** Routed through the resolver over the sprk_importbatch lookup (same as IntakeRunStore).
  - sprk_importbatch joins OwnershipParentEntities in 036a's PR (not SecureChildLineage: a batch is not a secure root).
  - One rule per batch: the approver team owns everything filed under it; operators see runs through a BFF endpoint authorized on the batch.
  - Assign Deep on processingjob is allowed only if the approver team sits inside the app user's business-unit subtree (the rule refuses otherwise), the 021 preflight checks the team's Read, and the writer never assigns.
  - A BFF start stamps sprk_createdbyperson (PersonBearingWriters); a job start acts for nobody (PersonLessWriters).
  - Open check: who creates sprk_importbatch, and is that create counted in the census?
- **021 script:**
  - Reserved units are resolved by name to ids, the same as provisioning: read every unit answering each name (case- and accent-insensitive), names from the BFF's per-environment config; a rename means a config change or a refusal (known limit).
  - Inherited Delete or Share from the default team is REFUSED at every depth when the role passes privileges to members. Basic reaches rows owned by the default team.
  - If that blocks a real stamp, it is an owner escalation.

## 2026-12-08: data-onboarding 014 round 2 PASS; D-ON-20 importer identity and D-ON-18 four-eyes switch (uac-r2 gate)

- **014 round 2 (c57720a224): PASS.** CopyValue deep-copies exactly the types Canonical accepts. Any other derived type is refused (`row-value-unsupported`) before a target is built. Every build gets its own objects. The send guard bans Upsert calls and `UpsertRequest`, and requires every CreateRequest Target to be `CreateTargetOf(`, with no `.Target =`. Each rule has a must-fire seed. Optional nit: in ApplyDecision, store `CopyValue(value)` for derived values. The baseline stays accepted (#3934). The merge needs their owner's go and both required checks.
- **D-ON-20, importer identity: agreed with conditions.**
  - `sprk_stagedby` / `sprk_releasedby` / `sprk_rolledbackby`: set server-side from the resolved caller only, and field-locked.
  - The BFF admin stage route: a record check on the batch (an internal, unflagged systemuser who is a member of the batch's owner team, checked server-side; an unknown batch gets the same answer as a denied one). It also needs the §10 and §11 answers.
  - The person is committed before the job starts. A failed start is shown on the batch.
  - The job gets the batch id only. It re-reads the batch's state and stamps the person from the stored `sprk_stagedby`. Self-started runs are PersonLessWriters.
  - The BFF managed identity gets a custom role at the one job resource's scope: `jobs/start`, `jobs/read`, and executions read (stop only if needed). Contributor is refused. No secret. The grant goes through Bicep on the owner's go; agents never write it.
- **D-ON-18, four-eyes as a switch, default ON: agreed.**
  - A server-side, per-environment setting, read at approval time. Turning it OFF is an owner decision.
  - ON: the approver must differ from the stored stager; an unknown stager refuses.
  - OFF: both people are still recorded, and the Decision Record notes that four-eyes was off.
- **The batch row:** created by the admin route, owned by the approver team through the no-core rule, with `sprk_createdbyperson`, and counted in the census.
- **IP §3c (ip-module-r1, owner answer 2026-12-08, their 23c4aa427a):** walled records are treated like any other record; outputs are trimmed per reader; no aggregate count. uac-r2 conditions, gated with task 030:
  - absent everywhere: no total, rank gap or summary counts a walled item; notifications are built per recipient after trimming; an outsider/insider equality test;
  - stored outputs about a walled record are its children, owned through RecordOwnershipResolver; combined outputs are trimmed at read time and never stored combined.
- **rules-engine-r1 Q2 (relayed by ip-module-r1, 2026-12-08): one approval Decision Record per access partition.**
  - The partitions: the non-secure items (owned by the approver team through the no-core rule), plus one per secure family (owned through RecordOwnershipResolver).
  - Each Decision Record references only its own partition and names or counts no rights.
  - Apply (416) checks each right as the approver at apply time. A lost right is refused and reported. The app writes only after that check (G5).
  - A partition with no approver who holds Write waits; it never falls back to the general team.
  - Their rule-2 redesigns (401, 413/416, 414, 513/419, 412 digests) are consistent with the IP 3c conditions; the code comes to my gate.
- **data-onboarding 036a structure (2026-12-08):** `sprk_importbatch` is a non-secure core record, like `sprk_servicerequest`.
  - One `NonSecureCoreRoots` set replaces the hard-coded service-request compares in `IsReparentableChild` / `IsCoreRecord`. The batch stays in `OwnershipParentEntities` (Routed) and must be UserOwned.
  - Its Decision Record lookup comes OUT of `SecureChildLineage` (the batch is in the not-a-lineage-target list). So a batch-only Decision Record is hidden from flagged users (NoRoot).
  - Guards get code-derived entries, not baselines:
    - RecordFamilyEdges rows marked not-secure;
    - 146 b2 skips `NonSecureCoreRoots`;
    - the client-list test uses `IsReparentableChild`;
    - 099b F4 waits on its assertion text.
- **D-241 "Don't Monitor" (recommendation; the owner decides):**
  - server-only (field-secured, plus the generic writers' refusal); set and cleared through a BFF route with a per-record Write check as the user, the duty check, the person and a reason, then an app write;
  - the duty is a dedicated Monitoring administrators team;
  - import sets it only as a writer-owned landing stamp on Create targets;
  - a manual set or clear gets a reason and a Decision Record owned through the resolver; the import gets one Decision Record per batch.
- **Rollback role:** a person with Delete at Deep in the unit is refused as too wide.
  - Rollback is a server-side batch operation: route check, four-eyes, `sprk_rolledbackby`.
  - It deletes row by row, only rows of this batch. Rows modified since import are reported.
  - It runs as an app identity holding a separate rollback role, assigned for the window only. Secure rows are reported, never deleted.
- **#3907 (task 158) round 6 re-check:**
  - At da000669d4: CHANGES REQUESTED for F3. The Restricted Undo test set the matter Restricted in the stamps only, so the hold never fired. The new `HeldRestrictedExit` branch was untested.
  - The fix, 2d8648f0f0 (test only): APPROVED, provided Router and Client lint pass on that head. Items 1, 2, 4 and 5, item 3's code, da000669d4 (reparent status), f4b2c2ed9a and the merge all PASS.
  - Accepted known limit: the parked paths can log a false Error.
  - The owner's merge go is theirs.
- **ebilling #3935 / EB-D-278 Rule 4 (task 152's TodoGenerationService):** agreed; ebilling-r1 builds it and I review.
  - It gets the `Ebilling:Enabled` switch.
  - Assignees: one to-do per eligible approver from the stored N:N, with the `AssignedToDefaults` fallback. The to-dos go through `CreateTodoAsync` / ForChild as system work, and the assignee gets no grant.
  - Dedup on (regarding, assignee) across every status.
  - Item 4 (completing the other approvers' open Rule 4 to-dos) is their owner's call; if adopted, it is limited to open Rule 4 to-dos.
- **191j issue closures (2026-12-08):**
  - Closed with evidence: #2201 (no container role; the item-invite defect is #3861), #2369 (part 1 by 130-0b #2689, part 2 by 191h #2726), #2189 (classified by `ExternalVisibility`).
  - Held for the owner (escalation trigger 1): #2179, #1864, #2125. The gate differs from the design windows in #3836 (an out-of-product per-user share on an unchanged hidden row lasts until the hourly sweep) and in #3861 (AC-8).
- **Owner 2026-12-08 (in uac-r2): "Yes, close them".** #2179, #1864 and #2125 are closed with evidence comments. #3836 (the out-of-product per-user share window) and #3861 (AC-8 Office edit) are tracked separately. All six 191j issues are now closed; docs PR #3939 is open.
- **#3939 Codex P1 (verified):** the flagged users' container-role sweep in `SpeContainerMembershipSync` is gated on `ExternalAccess:FlaggedOfficeEdit:Enabled`. Checklist step 8 now turns the setting ON for existing environments (fresh stamps may leave it off). The decoupling is filed as #3943, with a correction comment on #2201. Dev has the setting on and 0 flagged container roles.
- **#3942 (ebilling task 202, Rule 4):** OK on the fallback dedup and on leaving old to-dos. Change requested: move the eligible-approver N:N read into `EligibleApproverResolver`. Full review pending.
- **Owner confirmed D-ON-23 in data-onboarding** (the Don't Monitor route and the rollback operation as I recommended). Their tasks 1 to 4 come to my gate.
- **intake-pipeline-r1:** #3857 rides in candidate 67. Send them a LIVE/GATE notice with the UTC time; they re-seed two Action rows after it.
- **#3939 MERGED 2026-12-08 (owner: "Yes, merge on green")** as 616e73475f (squash, head eddf986713; Router and Client lint green, the pending checks were advisory). Task 191 (191, 191b–191j) is closed. Open follow-ups: #3836, #3861, #3943, #3940 (provisioning L2 port of the marker field security).
- **#3942 APPROVED 2026-12-08 at bd43ddd1e9** (ebilling task 202, Rule 4). The resolver move is done (`EligibleApproverResolver.ReadStoredForPendingPortionsAsync`, which throws on a fault or a cut-off result). Access check: `sprk_todo.sprk_assignedto` grants nothing (the assigned-access grant job covers only project, matter and work-assignment `sprk_assigned*`), and ownership goes through ForChild over the invoice. Conditions: Router and Client lint green; a new head gets a scoped re-check; the merge go is the owner's, in ebilling-r1.
- **Identity check, 2026-12-08:** the send to provisioning-r1 was refused. A session on this machine (`[9a11f3]`) claims that name, but provisioning-r1 was confirmed earlier as NOT on this machine. Nothing was sent; asked the owner.
- **data-onboarding D-ON-23 tasks 040–048 (2026-12-08): my answers.** My gates are on 042, 043, 044, 046 and 048; 042, 046 and 048 get two adversarial passes.
  1. **Stage runs: yes.**
     - Owner from the resolver over the batch lookup, never passed in by the caller.
     - The job adopts the run by a conditional Queued → Running update, matching both the correlation id and the batch id; no match fails closed.
     - BFF create = PersonBearing; job = PersonLess.
  2. **Rollback: the same migration app user is OK, with a separate window-only rollback role.**
     - An operator assigns it on the owner's go; its removal is verified.
     - The writer's send guard bans Delete outside the rollback class.
     - No stage or import while the role is held.
     - Delete reaches only the app user's own unit, never the Secure Record unit.
  3. **Rollback four-eyes: agreed.**
     - Membership read at confirm time; an unknown `sprk_rolledbackby` refuses.
     - The D-ON-18 switch applies.
     - NEW: a row with any child not created by this batch is reported, never deleted (cascade); children are deleted first.
  4. **`sprk_stagedby` = last stager only: not accepted** unless a re-stage replaces the entire staged set.
     - Recommended: four-eyes checks the approver against `sprk_createdbyperson` on every stage run of the batch.
     - A stage run with no person refuses the approval.
- **Decision Record budget lookups (data-onboarding 046 / ontology, 2026-12-08):** register `sprk_decisionrecord.sprk_regardingbudget` and `.sprk_regardingbudgetrevision` as ordinary secure-if-any lineage lookups, via `Regarding("sprk_budget", "sprk_budgetrevision")`. Budget and revision are already lineage children of matter and project.
  - Their PR adds the entries; I gate it.
  - Register only once the columns are live on dev, and land the entries no later than the writer that sets them.
  - The writer stamps the typed core through CoreAncestorResolver. Ownership goes through RecordOwnershipResolver.
  - Guards are code-derived, plus a test that a record on a budget or revision under a Secure matter resolves as secure.
  - `sprk_memo` is dropped from the flag tables; no action from me.
- **Owner 2026-12-08 (in uac-r2): "Yes, it's mine"**, about the local session `provisioning-r1 [9a11f3]`. The held §7.7 checklist note was sent to it.
- **data-onboarding 036a import-report StoredFile (2026-12-08): option (B).** The batch is the ownership parent of its own report StoredFile, Routed through RecordOwnershipResolver to the approver team. This matches my task 036 ruling ("StoredFile copy is Routed with the same team"). Q2's "a batch files nothing" meant not a secure root and not a lineage target.
  - The batch lookup stays out of `SecureChildLineage`, and `sprk_storedfile` stays dark for flagged-external roles.
  - A missing or ambiguous team refuses, with no fallback.
  - The six Q2 tests are updated to expect the approver team.
  - Must-not-fire: a StoredFile with no batch lookup is unchanged.
  - 099b F4 passes with no census edit. I review 036a and 036b together.
- **provisioning-r1 P2-C (2026-12-08): their reasoning is confirmed against master.**
  - The base sync drops flagged users from the environment and business-unit containers, and Office edit never gives a flagged caller a container role, so a proven-fresh stamp may leave FlaggedOfficeEdit off.
  - Note added: a user flagged LATER on a stamp with the setting off can keep a secure-container role from before. So every later flag run counts as "existing environment", meaning the manual gate citing §7.7 steps 6–8.
  - #3943 is cited as the known limit until it lands.
- **ebilling 202b (their owner adopted item 4, "close them"), 2026-12-08:** Rule 4 closes its own open to-dos once the invoice leaves In Review.
  - Match: regarding the invoice, name BeginsWith "Invoice Pending: ", open, `sprk_createdbyperson` null (a person's to-do is never touched), with no assignee limit.
  - Write: state only, with no ownerid, regarding or person; a PersonLess census entry.
  - Behaviour: the `Ebilling:Enabled` gate, bounded batches, fail closed.
  - Completed vs Cancelled is their owner's choice. One review pass at my gate.
- **DEV deploy precondition (data-onboarding F1 / ontology D-242, 2026-12-08):** "edge present ⇒ column live". `RecordFamilyReader.SelectFor` selects every edge, so a missing column returns 400 on every family read of that table.
  - Before each candidate, diff the `RecordFamilyEdges` / `SecureChildLineage` / `TodoRegardingBuilder` columns against the live build. Every new column must answer a metadata query on spaarkedev1, or the candidate does not deploy.
  - Data-onboarding BFF builds also wait for their "DEV schema live" message.
  - Candidate 67 (875882bc14) has none of these edges.
- **Candidate 67 LIVE 2026-12-08 ~18:16Z, GATE PASS 18:20Z** (875882bc14 = live 5e9f2c610c + master 20dc923205; owner: "Yes, deploy 875882bc14").
  - It carries #3907, #3942, #3874, #3906 and #3857. Rollback is 5e9f2c610c.
  - A new pre-deploy defect was filed as #3955: the container membership sync faults on `sprk_ipfamily` / `sprk_ipright`, which have `sprk_issecure` but no `sprk_containerid`.
  - intake-pipeline-r1 re-seeded E1 at 18:24Z. word-add-in-r1's probe is OK.
  - The old "do not deploy SemanticSearch 1.1.95" note is moot, since 1.1.96 was deployed.
- **SemanticSearchControl 1.1.100 imported on dev, 2026-12-08 19:05Z** (owner in uac-r2: "Yes, import 1.1.100").
  - Built from master d2b48b089e in C:/wtss100.
  - Solution 1.1.100; import job 100%.
  - The served bundle sha256 FEBB6974… equals the build. `customcontrols.version` lags at 1.1.96.
- **#3958 (ebilling 202b), head f24a775e34: CHANGES REQUESTED, one item.**
  - Add `createdby` = the job's own identity (WhoAmI once per run; if unreadable, close nothing), because native-form to-dos have no `sprk_createdbyperson`. Must-fire test.
  - Superseded staying open (their F1) is agreed: only Superseded returns to In Review, and Returned/Rejected become new invoice rows.
  - Everything else passes.
- **188 r4e allow-list: OK for `PlaybookRunRecordStore::UpdateIfUnchangedAsync`** (specialist-legal-agents-contracts-r2, local e35472f6e3, 2026-12-08).
  - Why: it is private; it writes run and node-run status, completed-on, duration and error columns only; and the write is conditional on row version.
  - Condition: a new column or a non-private method comes back to my gate.
- **#3958 (ebilling 202b) APPROVED at f4e7bd4ee4.**
  - `createdby` = the job identity, from the existing `GetCurrentIdentityIdAsync`. An unreadable identity closes nothing. The must-fire test is seeded.
  - Closed with status Completed (2), their owner's choice.
  - Conditions: Router and Client lint green; the merge is their owner's go; it rides the next candidate after it merges.
- **CR2-AGENTPROFILE role gap (specialist-legal-agents-contracts-r2 task 040, already applied on DEV with their owner's go):** Core and Basic users get Read at Basic depth on `sprk_agentprofile` / `sprk_agentprofileversion`. **OK, with conditions:**
  1. The tables are UserOwned, or an org-owned table is stated as global read.
  2. The External Collaborator role (and any role 191 marks external) holds nothing on either table, with a must-fire test.
  3. The rows hold configuration only, never record content; anything else needs record-family ownership and returns to my gate.
- **data-onboarding 036a+036b (9efde5cd1c): CHANGES REQUESTED, 2026-12-08** (Opus adversarial review; finding 1 verified by me).
  - Fix now:
    - (1) `sprk_importbatch` must not be a global ownership parent. It applies only to the Decision Record, stage-run and StoredFile batch lookups; on the 8 landing tables the lookup is a citation.
    - (2) Approved → Loading requires `ApprovedFieldsMatch`; Validated → Approved requires a complete, matching approval.
    - (3) Person columns go through a per-move allow-list, written only from the resolved caller; reserved names compared case-insensitively.
    - (4) A reused stage run must match its person.
    - (5) `ConfiguredOwnerTeam` refuses a Secure Record unit anywhere up the team's chain.
    - (6) Keep the explicit root list in the agreement test.
  - Before master: "edge ⇒ live column" enforced mechanically (deploy probe or edge held).
  - Later: 045 baseline-pass store method; 036c unknown = denied and the batch row owner.
  - The `AddImportBatchState` exemption is accepted until 036c.
- **CR2-AGENTPROFILE (480ab614b1): APPROVED, 2026-12-08.**
  - Verified:
    - Read at Basic only on both tables, for Core User and Basic User (role XML, plus feature-role-privileges rows pinned to Basic).
    - Both tables are on the external never list (guard and config).
  - Matter-layer rows stay owned by the BFF. Condition for task 030: every BFF path that returns or applies a Matter-layer row checks the caller's access to its sprk_matter and fails closed. A must-fire test covers this. These rows are never shared or assigned.
- **data-onboarding:**
  - All six 036a+036b fix-now findings were accepted.
  - Condition 9 goes through a read-only pre-deploy metadata probe in `Deploy-BffApi.ps1`. It takes its column list from `RecordFamilyEdges` and stops the deploy when a column is missing. It comes to this gate as its own PR, with must-fire and must-not-fire tests.
- **Candidate 68 (`4db44d0870`) LIVE on dev, 2026-12-08:**
  - Owner go in this session; swap ~22:02Z; GATE PASS ~22:11Z with 0 5xx and known failures only.
  - The swap-window logger error now also shows as an InvalidProgramException ("error writing to logger(s)"), next to the BadImageFormatExceptions. It is the same window and family, so it is not a new failure.
  - #3958 goes in candidate 69.
- **word-add-in 155, M6 (2026-12-08): option 1, no change to `CoreAncestorResolver`.**
  - A filed communication does not record its own narrowing. Only `sprk_document` does (D7). The stamp path and the reconciler keep a filed communication's value equal to its roots, so "the most restrictive of C's stored and inherited value" is the roots' value.
  - `ExternalDocumentNarrowing` covers the window before the reconciler resets a hand-set value.
  - Condition: every document 155 creates carries the link to C that the narrowing follows, set in the same create. Must-fire and must-not-fire tests.
- **#3963 edge-column probe (79cc1ec5f5): CHANGES REQUESTED, 2026-12-08.**
  - The design meets the condition 9 list.
  - Fixes:
    - (1) Query only the two Dataverse URL settings, not the full app-settings list.
    - (2) `Deploy-Release.ps1` passes `-DataverseUrl` through, or every release target is shown to hold a plain URL.
    - (3) Before merge, run `-ProbeOnly` on every target the script deploys to, the ACME demo first, so a sign-in gap isn't found mid-deploy.
  - Dev's two URL settings are plain (checked kind only).
  - Accepted known limit: the rollback path also runs the probe.
- **word-add-in 155, Q1 and Q2 (2026-12-08).**
  - C Resolved and undecided: the save is refused before any write, naming no record.
  - The D3 path when undecided: create the document with the round-122 provisional Restricted (the one setter; the guard's allow-list may grow only by one named caller), with the value, the marker and `sprk_relatedcommunication` in the same create. The link releases it on the next pass, and an undecided floor keeps it Restricted.
  - A new-capture C is decided from the pick's tops, so it is never refused for this reason.
- **#3963 edge-column probe: APPROVED at 4e8ca365e5, 2026-12-08.** The merge waits on the owner's OK.
  - Scope: `Deploy-BffApi.ps1` and `Deploy-Release.ps1`, whose only registry target is dev.
  - NOT covered:
    - ACME's control-plane H9 deploy;
    - the raw `az webapp deploy` in `deploy-bff-api.yml`.
    data-onboarding raises both with provisioning-r1 as an issue.
  - **ACME HOLD:** no onboarding BFF build carrying the import-batch edge goes to ACME until (a) SpaarkeMaster with the batch columns is imported there and (b) `Setup-OnboardingBatchSchema.ps1 -VerifyOnly` passes against ACME. Enforce it when provisioning-r1 coordinates an ACME build.
- field-mapping AFTER (FYI): 5 wizard pages live at 22:46Z. MAT-000121 created on candidate 68, with PostCreate at 805 ms (was 6,378 ms). The test records stay until the owner decides on cleanup.
- **data-onboarding 036a+036b, pass 2 on 5df5be8f72 (2026-12-08): 5 small fix-now items.**
  - Verified: pass-1 fixes 1, 4, 5 and 6. Fixes 2 and 3 hold as written.
  - Fix now:
    - (A) `sprk_importbatch` gets a writer-only `RecordTableRules` row. Confirmed missing; an app-only playbook update could move the batch status.
    - (B) The store checks that the approval Decision Record regards this batch.
    - (C) `actingPersonId` is required on Staged, Released and RolledBack.
    - (D) The three-argument `IsCitation` is used in Repair, OwnedChildWrite and DataverseCreateRecordHandler.
    - (E) A weak test asserts the exact answer.
  - 036c must:
    - four-eyes covers every stager and validator, plus the outcome and author of the approval;
    - the bulk writer requires Loading;
    - the 045 release goes through the store;
    - the approver team can read StoredFile.
  - Next: a scoped re-check only.
- **messaging r4 task 005 (FR-09), answered 2026-12-08.** Their question never arrived; I read their notes.
  - Q1: option A, built by them under my gate. The resolver walk is split into one core over an `Entity`, with a prepared-row entry beside the row-keyed one; it fails closed and has a parity test.
  - Q2: rule (b) at the pre-flight covers the sender and To/Cc/Bcc. An unresolved or outside address, or a flagged user, refuses a Restricted source. Other readers are covered by the copy carrying its own Restricted (D7) in the create. That is materializer code, so word-add-in-r1 is notified.
  - Q3: 422 `ATTACHMENT_SOURCE_PROTECTED` is approved; `failedDocumentId` is allowed.
  - §4: refusing a local upload when a business-unit container is shared is the right fail-closed answer (a known limit; see the census).
- **Candidate 69 (`87838be08e`) BUILT, 2026-12-09** on the owner's "Yes, build 69": live 4db44d0870 + master e5c2fe84e9. Edge check passed. The deploy waits for a separate go.
- **#3973 (provisioning L2 P2) gate: CHANGES REQUESTED.**
  - Fix now:
    - (1) the wholesale guard counts only Customer rows resolved by domain;
    - (2) on a stamp that isn't proven fresh, step 8 is required when any guest is flagged;
    - (3) `upgradeOfProvisionedOn` means not fresh;
    - (4) a review gate for guests from other tenants before the first write;
    - (5) non-ASCII is rejected before lowercasing.
  - All five were accepted. Known limit: classification is by domain.
- **bff-performance task 011: OK.** Conditions: nothing that outlives the request uses the shared store, and a cached metadata answer never replaces an access check.
- **Candidate 69 (`87838be08e`) LIVE on dev, 2026-12-09.** Owner go in this session. GATE PASS at ~01:45Z: 0 5xx, known failures only. Rollback 4db44d0870.
- **#3973 scoped re-check (5c28ab7476..d58bed1368), 2026-12-09: APPROVED with 2 conditions.**
  - All 5 fixes pass (Opus adversarial; ControlPlane 4928/0/1).
  - Conditions before the owner's merge go:
    - K2: re-probe freshness before the switch write when any flag was written, with a test;
    - K1 minimum: the remedy text says "re-read the listed directories before advancing". An evidence-hash check is optional or filed.
  - Known limits: K3 (all customer-matching guests listed as staff fails closed); round-trip serialization test suggested.
- **#3955 fix: PR #3979** (a291392c23). The membership sync skips a securable table without `sprk_containerid` and counts it, not as a failure; a metadata read error stays a failure.
  - 142/0 locally.
  - Needs one independent adversarial pass before merge.
  - Live on dev only via a later candidate.
- **bff-performance task 032 (5a8391c808), 2026-12-09: OK.**
  - Up to 3 concurrent wizard document chains under one parent need no serialising.
  - Each post-create step (I-1, I-16, sharee mirror) writes only its own new row. The owner decision resolves the one org team, never creates it. The membership event is fire-and-forget. Upload resolves a container and never provisions one.
  - The cap of 3 is fine. Advised: cap `/analyze` too (cost, not access).
- **#3980 filed:** RecordContainerResolver faults on secure tables without `sprk_containerid` (IP tables; 255 dev faults since 2026-12-08 17:05Z). Same cause as #3955.
  - Proposed: the registry answers "owns a container".
  - Fixing it is an owner decision.
- **#3979 hardening (3248d9af26):** an empty or partial column answer is a failure. 143/0.
- **mcp-r2** asks for #3976 (master ≥ 7173d90ac9) in candidate 70. That needs the owner's go in this session.
- **188 r4e entry re-confirmed at 1c97a7423d (specialist contracts-r2 task 020), 2026-12-09.** `UpdateIfUnchangedAsync` is still private.
  - New callers via `WriteIfRunningAsync` write only `sprk_status` / `sprk_completedon`, only while the run is Running, and only if the row is unchanged.
  - The condition stands.
- **data-onboarding 036c (approve endpoint, 4367db0226..e34615009c), 2026-12-09: APPROVED with conditions** (Opus; items 1–5 pass). The 7th admin mechanism is accepted.
  - Before the endpoint is live:
    - K-a: approver team by immutable id only;
    - K-b: the store binds the approval record to reportHash, mappingVersion, triggerPolicyHash and the cycle, with a must-fire test, plus role prerequisites in §7.6;
    - K-d: a start-up warning when four-eyes is off.
  - K-c: an ArchTest or POML rule in 042/045 that every path into Staged and every validation start creates a stage run.
  - K-e and K-f are accepted.
- **036c conditions verified at 93c1fe0818: OK.**
  - K-a: id-only for the approver capability; name-only fails start-up.
  - K-b: the record's facts are bound on Validated→Approved, with 9 refusal tests.
  - K-d: warning when four-eyes is off.
  - K-c is pinned in 042/045; its ArchTest gets checked when those tasks arrive.
- **word-add-in PR #3987 (task 155, head 2249ffa0fd), 2026-12-09: APPROVED with conditions** (Opus).
  - C1 (F5): a decided Access Permission with no record returns AccessUndecided in DecideAccessOnlyAsync. Don't drop it (it would land Standard, i.e. wider) and don't relax the task-189 stager. Add a test.
  - C2: the F2 container resolves through C's own ancestry (ResolveForRecordAsync on the communication), or refuses a secure owner with a non-secure container; test it. The pre-existing pick-path gap (194b R4-2) gets filed as an issue.
  - Q2–Q5 accepted. Notes §7 line 140 gets corrected.
- **PR #3987 conditions verified at head b20ecc5dcf: APPROVED.**
  - C1 is opt-in for the Office callers only. Accepted: the 158 paths fail closed through the task-189 stager.
  - C2: refuse when the owner is secure and the container isn't ResolvedSecure; the check sits before the job row; six-test matrix.
  - N1: a Filed decision with no team throws before the create.
  - The pick-path gap is #3988. Merge needs CI green (billing block) and the owner's go in their session.
- **2026-12-09 — bff-performance task 033 (Finish steps overlap): OK.** Each create is decided on its own row, and the Document Profile writer drops access columns (DocumentProfileOutputMapper.cs:133). Secure parents fail closed server-side; Project keeps its secure hold-back.
- **2026-12-09 — data-onboarding approver role, prvReadsprk_StoredFile: AGREED at User (Basic) depth only; NO at Local.** Local reaches every stored file in the business unit. The guard records exactly (role, privilege, Basic), and a control shows Local still fails. Suggested Basic for the importbatch and processingjob reads too.
- **2026-12-09 — messaging-r4 task 005 (FR-09 copy rule, 3c690f6fd2): FIX FIRST** (Opus).
  - Decision 1: B. A new CommunicationRestricted reason in ExternalDocumentNarrowing, computed before the internal-only continue, with its own CodeOf code. A is the stopgap only if B can't land.
  - Decision 2: no change; a document-level Limited is not enforced.
  - K7: allow-list a small top-level type, not CommunicationService.
  - F1: attachment file names reach flagged-external readers in thread reads. Fix in LoadAttachmentsAsync (it also covers the pre-existing email case); the minimum is a neutral sprk_name.
  - Accepted: rule (b) reads request addressees; SPE container membership.
- **2026-12-09 — bff-performance task 010 (owner-lookup cache in the send path, 61ade39cdc + 9d26187b26): OK.** The cache is per request (HttpContext.Items) or per job delivery, keeps found answers only, and is keyed on configuration only; no access decision reads it. The inline-fallback follow-up gets a scoped look.
- **2026-12-09 — #3980 fix (owner: "Yes, fix it here"): PR #3995, head 2513a4244a.** The registry also derives which secure tables carry `sprk_containerid` (`GetSecurableContainerOwnersAsync`, throws when empty, cache key v3); the resolver asks it before naming the column (reverse lookup + 4 forward reads). Two Opus adversarial passes: both SHIP. Known limits recorded in the PR: (1) a secure table that later gains `sprk_containerid` is skipped for up to the 6 h cache TTL, so evict `sdap:dv:dv-securable-entities:v3` after any schema import adding either column (the IP-module design must carry this line); (2) the hop and link guards have no test (path not live); (3) an org with secure tables but no container column anywhere throws everywhere (fails closed); (4) after #3979 and #3995 both merge, the membership sync should use the registry set. Merge = owner go; dev only through a candidate build.
- **2026-12-09 — spaarke-ip-module-r1 task 030 (IP family as core record + secure root, cabb367b11..b741964654): FIX FIRST** (Opus pass 1 + my check of F2 in code).
  - **F1:** rows filed directly under a family are not withheld from external callers. `LiveParentLookupsOf` drops root lookups, and `ExternalVisibility` counts the family as a reachable root. Fix: keep NonGrantRoots lookups; a reached non-grant root, and the family row itself, are NeverExternal.
  - **F2:** `GateDecisionRecordSharing` and `OwnedChildWrite.PairAgreementColumns` select every `CoreAncestorLookups` column on tables without `sprk_regardingipfamily`. Gate-record sharing fails silently for every communication, and app-only pair writes return 500. Fix: probe columns, and add a guard against unprobed full-list ColumnSets.
  - **F3:** the IP storage refusal holds only by accident, and its test proves nothing. Ruling: an explicit 409 when a walk reaches a NonGrantRoot until 032 decides storage. It goes in RecordContainerResolver, built on #3995 and reviewed by uac-r2. 030 merges after #3995.
  - **Accepted:** the census as `kind: root`. Known limits K1 (the right's access columns are caller-writable), K2, DEF-5/6/9 are each a task 031 entry condition.
  - **Next:** a scoped check of the fix diff, then a second Opus pass, then the `UAC-r2 review:` PR line.
- **2026-12-09 — #3995 MERGED f1c93b7fb8** (owner go in this session: "Yes, after CI"; head 476b64a093; Router + Client lint green; all 6 Tier 2 unit shards "passed on first run"). Not on dev yet: it rides candidate 70, which needs a build go and then a deploy go. Follow-up: #3979's membership sync can switch to `GetSecurableContainerOwnersAsync`.
- **2026-12-09 — IP task 030 + fix (59969ed87a..e6a7b1dcc3, test d29d89c0e7): APPROVED with conditions** (two Opus passes; my scoped check of the fix).
  - **C1, before the IP branch reaches master or 031:** documents linked through `sprk_relatedipfamily`/`sprk_relatedipright` are hidden externally and refused storage via `DocumentLinkFields`. If that waits for 032, no app may expose the family/right→document relationship until then.
  - **C2, this round:** the document-pointer log names the IP refusal code.
  - **C3:** the DEF-10 release gate stands.
  - **Filed:** #4000 (external visibility ignores a pair-only parent; it predates 030).
- **2026-12-09 — ACME BFF SHA named: 87838be08e (candidate 69), rollback 4db44d0870 (68).** provisioning-r1's post-1.3.8.0 checks (a)–(d) pass: edge probe 162 columns / 35 tables present; unknown access permission 0; no IP tables; both settings unset. Neither SHA carries the import-batch edge, so the ACME onboarding hold doesn't apply. The move and latest.json are the owner's go in provisioning-r1. Candidate 70 (b929f9c416) is not for ACME until it gets a dev GATE PASS.
- **2026-12-09 — ACME SHA corrected: master e5c2fe84e9, not 87838be08e.** 69 and 68 aren't on master (publish-bff-artifact.yml refuses them), and they carry the specialist spike: `git diff e5c2fe84e9 87838be08e -- src` = 19 files, +2,010/−0, all spike tools, facade and registrations marked "never merged". So 69's GATE PASS covers e5c2fe84e9's access behaviour: the difference is additive and on no access path. It contains #3722 (846f383f63) and task 154 (#3777). Rollback = ACME's current 582fa06fa7. provisioning-r1 re-runs the edge probe on an e5c2fe84e9 build. Note: dev candidates are built live + master, so they keep carrying the spike until a candidate is cut from master alone.
- **2026-12-09: rules-engine task 305 (233ec7719e, private repo, read locally only): OK.**
  - Stamps are engine metadata; none is an access column or a filing link. The narrowing-guard exemption for `EngineEventWriter::UpdateAsync` is accurate.
  - **C1:** before 402 wires a caller, add an ArchTest caller guard limiting the writer to `Services/Rules/Execution`.
  - **Task 402's create exemption: the shape is acceptable**, on these conditions:
    - **C2:** it lifts only the stamp and `sprk_source = 5` refusal; ownership, ancestor stamp, filing and access inheritance still run.
    - **C3:** it is keyed on a typed `EngineRunRoute`, never on the payload.
    - **C4:** a run acting for a person checks that person's create rights first (G5).
    - **C5:** tests cover a secure parent, a Restricted parent, and the non-engine refusal.
- **2026-12-09: word-add-in, a standalone Outlook attachment follows its email (owner decision in their session; PR #3987 extension).**
  - **(a) Agreed:** an `EmailAttachment` follower of C on the .eml's 155 path. R2-S4, M5, C2, F2, C1 and M6 as approved.
  - **(b) Write the source type at create:** an internal `[JsonIgnore]` member, and the same for the .eml. A failed follow-up update would leave the document LinkedOnly, so a later secure or Restricted re-file of C would leave it on the looser record.
  - **Fallback if create can't take it:** an Error log plus repair by the 158 sweep or the reconcile.
  - **Next:** I check the new commits myself before the merge go.
- **2026-12-09: data-onboarding approver-role live check PASSED on dev (f87c9847a8).**
  - Same-unit file owned by the OTHER team returns 403; the approver team's own returns 200. So Basic depth is confirmed. All test rows removed.
  - Gotcha: a team can't own a row unless it holds Read on the table (0x80040299), so the role goes on the approver team before any batch is filed (guide §7.6).
  - **Open (uac-r2 to check):** base roles Core/Basic grant `prvReadsprk_ProcessingJob` at Deep, which predates this work. Check what a processing-job row carries (names, ids, payload) before calling it acceptable or filing it.
  - **Closed, same day:** the processing-job Deep read is consistent with the model.
    - Intake runs are owned through `RecordOwnershipResolver` (ForChild, secure-if-any; config/secure-record-owner-role.json), so a run under a secure request belongs to Secure Record Owners, whose unit no role reaches (NFR-05).
    - Office job-tracking rows are not team-owned.
    - Deep read therefore reaches only non-secure rows within the unit tree, the same reach accepted for every non-secure record. Not a defect.
- **2026-12-09 — ebilling PR #4004 (task 203, automatic finance roll-up job, head 713d41ee2b): OK from the access side.**
  - The job is app-only and update-only on the existing roll-up columns; no route, owner write or share. No census entry is needed. Full ArchTests must pass in CI before the merge go.
  - A dev bulk recalculation is fine on their owner's go, with BEFORE/AFTER notices and a start time sent to me.
  - **Gap (pre-existing):** a generic re-file of an invoice triggers no roll-up, so the old parent keeps the moved invoice's amounts. Fix by recalculating the old and new parent, or file it.
- **2026-12-09 ~19:10Z — candidate 70 (b929f9c416) test basis.**
  - **Local ArchTests:** 3,126/3,126.
  - **Local full unit suite:** STOPPED by me after 80 min. 166 failures scattered across unrelated classes while 6 test hosts ran machine-wide: starvation, not signal. No result is taken from it.
  - **Taken instead:** master a44741cf09's CI run 48356770738 is a success, with all 6 Tier 2 unit shards "passed on first run" (a failed Master CI Alert run 48358339879 broke at runner setup; later runs passed). Candidate 70 = master + the specialist spike code already live on dev since 68, merged cleanly.
  - Deploy waits on the owner's deploy go.
- **2026-12-09: rules-engine 402 (b2fa9118c1).** Self-check: C1–C5 met.
  - The route is typed, system-only and `sprk_event`-only; the only filing is under the source Action, because outcome columns cannot name any lineage lookup, `ownerid` or a stamp. The claim delete removes only the row this run just created.
  - **Open:** no producer of EvaluateAction jobs exists yet. Whoever adds one (408 interactive commit, 415 batch, triggers) must check the person's rights on the source Action as that person (G5), or record why a system trigger has it in scope.
  - The Opus pass is running.
- **2026-12-09: #3933 (external event PATCH, one owner for status/due).** Fine from the access side, on two conditions:
  - the Completed event log on the external path goes through the ownership resolver (ForChild, secure-if-any), like the internal `/complete`;
  - the pre-write read uses the edit check's scope. `sprk_RescheduledBy` comes from the authenticated caller only.
  - **Opus pass, same day:** C1, C2 and C3 hold, and C5 holds for its three cases. Two fixes are required before handlers are wired (403–407):
    - **F4:** outcome columns can carry the ADR-024 regarding pair or `sprk_accesspermission`. That pair is not in the `sprk_event` lineage set, and `Lookups` lists only `sprk_regardingevent`, so a second filing bypasses ownership and I-16. Fix: allowlist the columns, or refuse `@`/`.` keys, the pair and the access permission.
    - **F3:** the `ReleaseClaimAsync` delete guard has no test. Fix: a seam test against the real creator.
    - **K:** `sprk_eventnumber` is not refused.
  - I verify the fix SHA myself.
- **2026-12-09: ebilling #4004 merge.** Owner go given in ebilling-r1; auto-merge at 2c867f712b. It rides the next dev candidate.
- **2026-12-09: GHSA-699m-v2jh-245p (Moderate) against Microsoft.Identity.Web 4.x ≤ 4.15.0 (#4006, ISS-071).** No patched 4.x exists yet, so there is nothing to bump to. The dependency audit job fails on BFF PRs but isn't required. Bump once a fix ships, with owner review (auth library).
  - **Correction, same day:** a fix does exist: **4.16.1** (the `>= 4.16.0, < 4.16.1` range is patched there). I truncated the advisory output and missed it. The path is 4.14.2 → 4.16.1, an auth-library minor bump: it needs the owner's review plus the auth smoke checks (bff-deploy "Auth Setup").
- **2026-12-09: #3933 cd7c264ae4 (narrow status read) accepted.** The order is readable check → edit decision → app read of `statuscode` alone, on the same id. The read decides side effects only.
- **2026-12-09: theme-r3 task 065 (form-level wizard host on dev): access OK for steps 1–4.**
  - They upload `sprk_secure_child_ribbon.js` 1.2.0 as a web resource only, with no ribbon re-import. The 061 hand-off passes the same page and data as navigateTo, and creates still go through the BFF.
  - Smoke check requested: the secure-parent child New gives a secure record owned by Secure Record Owners; a non-secure parent gives a normal create.
- **2026-12-09: #4009 (#3933, head cd7c264ae4): OK from the access side.** The scoped diff check matches the accepted design; CI was pending at the time. It rides the next dev candidate after merge.
  - **403 fix fe1113de5a: accepted. F4, F3 and K are closed.**
    - The outcome allowlist (Ordinal) holds name, type code, description, base date and final due date.
    - `sprk_sourceaction` is writer-only provenance with the same Action as the regarding link; no access reader uses it.
    - **Deploy precondition:** `sprk_sourceaction` must be live in the target environment (task 700) before any build carrying this code deploys.
    - Q-403-2 (filing under the Task) comes back to uac-r2 first.
- **2026-12-09: messaging-r4 task 005, re-check at db1c3459ae: PASS.**
  - **B:** the veto is decided before the internal-only skip; an asked row that didn't come back counts as vetoed.
  - **K7:** the narrow `MessageAttachmentSourceRule` consumer.
  - **F1:** external thread reads keep only Visible attachment refs, with one batched narrowing per read; every failure path fails closed.
  - **#3924:** compensation census entries accurate.
  - The 002–005 PR may open (owner: no longer waits on #3880).
- **2026-12-09 ~20:35Z: candidate 70 (b929f9c416) dev deploy started on the owner's go in this session.**
  - BEFORE notices sent.
  - **Expected in gate reads until candidate 71 is live:** 400 `INTAKE_IDEMPOTENCY_KEY_REQUIRED` on POST /api/intake/requests. The #4008 Console bundle auto-publishes on merge, ahead of its BFF half; intake-r1 confirmed this.
  - #4008 and #4004 ride candidate 71; tell intake-r1 when 71 is LIVE.
- **2026-12-09: IP task 030 C1 (a9e19e7341..625d8f9d35): accepted.**
  - External withholding and the storage refusal for M+F and M+IP-right documents are approved.
  - The CoreAncestor family stamp source on the document is approved.
  - The two new `RecordFamilyEdgesGuardTests` document edges are approved by uac-r2. Compose copying IP links is OK.
  - Deploy order: `Set-IpRegardingSchema` before a C1 BFF (DEF-16).
  - **Open before master:** search. `DocumentIndexParentResolver` drops the IP links, so an M+F document must not be returned to a caller with Read on M only. Either it is filtered by its secure stamp, or it is held back from the index until 031/032; a test is required.
- **2026-12-09: playbook run tables, a role privilege gap (pre-existing; details in private notes).** uac-r2 owns the fix: remove the end-user grants, add a guard, and a removal script. Being implemented in C:/wtrun on fix/playbook-run-app-only-read. Specialist task 021's storage must not deploy to an environment before the role change is live there.
- **2026-12-09: #3987 task 155g (b20ecc5dcf..8eaeff585f): OK.**
  - The classification is written at create with one writer, through internal `[JsonIgnore]` members.
  - The standalone Attachment save takes the Email filing decision, with submission and add saves excluded.
  - The linked D3 attachment gets Access Permission Standard through M6 (was null): confirmed.
  - The approval covers head 8eaeff585f.
- **2026-12-09 ~20:35Z: candidate 70 (b929f9c416) LIVE on dev; GATE PASS.**
  - Package 44.03 MB, 4 critical hashes match, /healthz 200.
  - Since startup: 53 requests, 0 5xx, 10 4xx.
  - Every failure seen predates this build (all present on 69):
    - assigned-access-reconciliation: undecidable folded flags on five work assignments;
    - spe-container-membership-sync: `sprk_containerid` faults on sprk_ipfamily/sprk_ipright. #3995 fixed the resolver; the sync is fixed only by #3979;
    - the secure-isolation census: the known, accepted dev demo accounts.
  - LIVE/GATE notices sent. Rollback = 87838be08e (C:/wtdep69).
- **2026-12-09 20:53Z: ACME BFF moved to master e5c2fe84e9 (build 2026.12.09-256) by provisioning-r1 on its owner's go.**
  - Production hashes match. (b) unknown access permission is 0 in all seven tables; (d) both settings unset.
  - Rollback is 2026.12.05-159 on staging. Staging wasn't answering yet: S1 plan CPU 78–97% (U2-L03 sizing).
- **2026-12-09 ~21:35Z: PR #4013 opened. It aligns the AI run and chat table privileges with app-only access.**
  - Basic and Core User lose Read on sprk_playbookrun, sprk_playbooknoderun, sprk_aichatmessage and sprk_aichatsummary.
  - Guard: `AppOnlyAiTableRoleGuardTests`.
  - Live script: `Remove-AppOnlyAiTableEndUserPrivileges.ps1`.
  - The completeness review found the chat pair; the premise was checked first (app-only access; per-user scoping via the session store's ownerOid).
  - Two Opus passes; script findings fixed in 16908ae20c.
  - Needs the owner's merge go, then a per-environment apply go (dev first). Details are in the private notes.
- **2026-12-09 21:14Z: ACME staging (rollback build 159) answers /healthz 200.** provisioning-r1 is raising plan sizing (U2-L03) with the owner.
- **2026-12-09 ~21:50Z: IP module task 030 search question: ACCEPTED (range 01e0cafcf3..f27ca301f8, reviewed directly by uac-r2).**
  - **What the fix does:** `DocumentIndexParentResolver` reads `sprk_relatedipfamily`/`sprk_relatedipright` on both the DocumentEntity path (BeyondEntityColumns) and the id path (RowColumns). A document carrying either, or related only to an event or communication under a family, gets the fail-closed "no parent" answer (Decided false, RowUnreadable false). `/index-file` then takes no parent from the request: an empty Named list means Decided false, which gives null; a non-empty Named list checks the body parent and still stores null. The 8 integration cases fail on the old code.
  - **Open, tracked as DEF-17 / #4016 and the task 031 entry condition** (no live gap in R1, because an IP family can't be secure yet): (1) an IP link set after indexing; (2) M plus an event under a family; (3) communication documents via RegardingParentEntityMapper; (4) `scope=documentIds`.
  - **Ruling on (1):** fix it at the write path, so a change to a document's IP links re-runs the index-parent decision. Add a scheduled parent re-check as the backstop. No query-time hold in `RetrievalAccessTrim` for R1. Revisit at 031 if walls make secure families possible before the re-index path exists.
- **2026-12-09 ~22:05Z: condition 6 confirmed on ACME for `Deploy-EbillingBillingAdminRole.ps1` (provisioning-r1 asked; master 90923ed65b; this run only).**
  - **WhatIf result:** Billing Administrator is already complete and held by no one. Core/Basic User already lack prvReadsprk_ruleset. The only write is O-6 (Core User Read Global on sprk_procedure/sprk_procedureversion). 0 flagged-external systemusers.
  - **Basis:** in Model 1, systemuser guests are the customer's workforce; external parties are SPA contacts. H11b (#3973) isn't on the Worker.
  - **Conditions:** the WhatIf must show no Entra group-team item (the switch must not mute that case). A fresh confirmation is needed once H11b deploys, ACME gets a flagged user, or ACME moves to Model 2.
  - Re-run or -Verify after every SpaarkeMaster import (agreed ACME rule). The real run is the owner's go in provisioning-r1's session.
- **2026-12-09 ~22:20Z: ACME `Deploy-EbillingBillingAdminRole.ps1` applied by provisioning-r1 on its owner's go, with -FlaggedUserPlacementConfirmed. Condition 1 checked: 0 Entra group teams, and no group-team item in the WhatIf.**
  - Only O-6 written: Core User gets Read Global on sprk_procedure/sprk_procedureversion; the 3 business-unit copies follow.
  - -Verify PASS.
- **2026-12-09: #4008 ETA.** It was blocked on 2 Client lint errors in its own file. intake-r1 is fixing them; it should land about 45 minutes after 22:15Z (auto-merge on).
- **2026-12-09 ~22:35Z: candidate 71 BUILT = 5665e73d58 (live b929f9c416 + master 9e02a350e9) in C:/wtdep71 (owner: "yes build 71"). Not deployed.**
  - **Carries:** #4004 (ebilling roll-up), #4009 (#3933), #3944 (consolidation), #3957, #4005/#4011/#4015 (arch tests), #4012 (accelerators). Does NOT carry #4008.
  - **Edge precondition:** no Dataverse name, setting or queue is new in BFF code since 70.
  - **Build:** Release build OK.
  - **Test basis:** master CI Tier 1 passes at 4c6aa61476. Tier 2 of #4004 and #4009 passed every shard first time. #3944's final head failed 2 DataverseEntitySchemaTests methods on both tries (hidden by the advisory tier); on 71 that class passes 44/44 locally, so it is fixed on master.
  - **Rollback:** b929f9c416 (C:/wtdep70).
  - Deploy needs the owner's go for this exact SHA.
- **2026-12-09 ~22:50Z: data-onboarding 048 pre-gate (0393f05620). F1 (policy PUT records no person): ruling (B), no schema change.**
  - **Rules:**
    - On Staged, the PUT writes sprk_stagedby = caller.
    - On Draft, only the creator may PUT (anyone else gets 409 ONBOARDING_POLICY_CHANGE_CREATOR_ONLY).
  - **Conditions:**
    - A PUT replaces the whole policy (any merge sends it to (A)).
    - Four-eyes bars the creator, the current stagedby, every stage run's createdbyperson and every validation run's person.
    - The person comes from the server only, in the same row-version write.
    - No PUT after Validated; a PUT on Staged clears the validation.
  - **Basis checked:** no end-user role has Write on sprk_importbatch (Approver Read Basic, Ontology Service AppendTo), and sprk_stagedby is field-secured.
  - **Census:** Waived (Permanent) accepted, per the service-request precedent.
  - **Decision Record:** the creator is added as an additive non-key field if the contract allows; otherwise filed.
  - **Known limits:** all four accepted.
  - Fix commit: uac-r2 check plus one Opus pass.
- **2026-12-09 ~22:55Z: rules-engine 0c8d1b8223 (ExternalDataService, Q-301-1) noted.** Catalog `sprk_eventtype_ref` rows are filtered from the event-type read and never creatable (400). This narrows access, and the AppendTo 403 and incomplete-read 503 are unchanged. **Deploy precondition:** `sprk_eventtype_ref.sprk_catalogkind` must be live in the target before any build carrying it (live on DEV only, 2026-12-09). Not on master; not in candidate 71.
- **2026-12-09 ~22:42Z: PR #4013 MERGED as 3e0339c3e3 (squash) on the owner's go.**
  - **Head 13e4a5b899:** adds collection paging and fails closed on a possibly-cut expand (Codex P2 review finding, fixed and resolved).
  - **CI:** Tier 1 Compile, Arch, Tenant Isolation pass; Tier 2 all 6 shards "All tests passed on first run". Only failure: the dependency audit (master's #4006).
  - **Not applied anywhere yet.** The dev run of `Remove-AppOnlyAiTableEndUserPrivileges.ps1` (dry run, -Apply, -Verify) needs a separate owner go.
- **2026-12-09 22:37:28Z: candidate 71 (5665e73d58) deployed on dev.** Package 44.04 MB, 4 critical hashes match, /healthz 200. Gate pending.
- **2026-12-09 ~22:45Z: candidate 71 GATE PASS.**
  - Since startup at 22:37:28Z: 10 requests, 0 5xx.
  - The only faults are the known membership-sync `sprk_containerid` faults on sprk_ipfamily/sprk_ipright (fixed by #3979).
  - The window is early (about 3 minutes), and the job pattern matches 70. LIVE/GATE notices sent.
- **#4008 (7547a2a13d) merged 22:29:55Z, just before 71 was cut from 9e02a350e9, so it is NOT in 71.** Its Console bundle auto-published at ~22:30Z, so dev Console intake submits get 400 INTAKE_IDEMPOTENCY_KEY_REQUIRED until the BFF carries #4008. Next candidate (72): master 27936c9f03 (#4008, #4013 role files, #4014, #4017).
- **2026-12-09 22:55:41Z: sprk_semanticsearch deployed to dev by consolidation-r1 from master 27936c9f03, on its owner's go.** Scoped publish; content SHA-256 matches the build; carries #3944 send-to-index with no /analyze call. Later Semantic Search deploys must build from 27936c9f03 or later.
- **2026-12-09 ~23:10Z: candidate 72 BUILT = 0830dc898e (live 5665e73d58 + master 27936c9f03) in C:/wtdep72 (owner: "Yes, build 72"). Not deployed.**
  - **Carries:** #4008 (intake idempotency header; restores dev Console intake submits), #4017 (mcp task tool schema labels), #4013 (role files, guard and script only; no BFF change), #4014 (CI).
  - **Edge precondition:** no new Dataverse name, setting or job.
  - **Build:** Release build OK.
  - **Test basis:** #4008, #4017 and #4014 each passed Tier 1 (Compile, Arch, Tenant Isolation) and Tier 2 on every shard first time.
  - **Rollback:** 5665e73d58 (C:/wtdep71).
- **2026-12-09 ~23:20Z: data-onboarding 048 F1 ruling (B) WITHDRAWN (Opus pass on 49b573dba2).**
  - **Why:** 042's validate start overwrites sprk_stagedby, so a Staged PUT author written only there is erased on the path every batch takes. The author could then approve their own request.
  - **Revised ruling:** record the PUT author durably, either as (A) a field-secured `sprk_triggerpolicyrequestedby` column (DEV schema, owner OK) or as (A') an immutable person record the approval reads (a terminal type-8 run row). (A') holds only if run rows can't be deleted by the person they name.
  - Required must-fire test: the full flow including the validate start.
  - **K2:** the writer's backstop must require CreatedBy.
  - **K3:** Office Add In User has Delete Basic on sprk_processingjob; the owner of the run rows decides whether that's fix-now.
  - **K1:** 034 binds its row-version guard with a test.
  - Accepted as implemented: condition 4, the Draft rule, the server-only person, the run query, and Decision Record createdBy.
- **2026-12-09 ~23:25Z: rules-engine asked for a DEV deploy of its branch 1c20f6b0b2, with 2 new app settings (its owner's go was given in its session). Not deployed as asked.**
  - **Blockers:**
    - (1) The deploy go must come from the owner in uac-r2's session for the exact SHA.
    - (2) The branch lacks live 71's specialist spike (19 files not on master), so deploying it alone would remove those tools. The shape is candidate 73 = 72 + the branch.
    - (3) Tasks 210, 213, 401 and the synthetic IP portfolio (6abc01dab9) haven't had an access review; ranges requested.
    - (4) App settings are the owner's to set; they restart the BFF.
  - Dev BFF Dataverse calls go to spaarkedev1 (App Insights dependency targets); no Key Vault read.
- **2026-12-09 ~23:45Z: rules-engine unreviewed pieces (210, 213, 401, synthetic 6abc01dab9, 1c20f6b0b2) access-reviewed (one Opus pass). OK for dev in candidate 73, with one latent fix-now item.**
  - **F1 (latent, must be fixed before anything enqueues `rules.evaluate`):** run rows (sprk_processingjob type 9) are owned by the Action's team. "Spaarke Office Add In User" holds C/R/W/D/Share at Basic on sprk_processingjob, so a team member can pre-create, edit (asOf, runId) or delete a run, and the job trusts that stored state.
    - Fix: take identity fields from the payload; refuse rows not created by the app user, and treat a row modified by anyone else as tampered.
    - Longer term: no end-user write on run rows.
    - `CompletionActionEnqueuer` isn't called yet.
  - **K:** run-row TraceFacts are readable by the Action's team (with walled rights, via Share). Ownership is fixed at create.
  - **K:** 213 changes plan JSON and hashes via the shared core.
  - **Clean:** SystemAdmin policy (Admin or SystemAdmin role required), the StoredFile purpose refusal (trusted read, before rights), ReleaseImporter paths and caps, the synthetic URL gate (fails closed; empty list or missing URL refuses).
  - **Cross-project:** Office Add In User's Write and Delete on sprk_processingjob also undermines data-onboarding 048 four-eyes (K3).
- **2026-12-09 ~00:05Z (12-10): IP module task 032 (e2dfc55875..eece5e03eb; uac-r2 plus one Opus pass).**
  - **Storage 1a ACCEPTED for R1, with conditions:**
    - (a) fail closed on an unreadable business unit or family;
    - (b) cross-unit re-own and re-parent move files via the ordinary-moves pass (show the IP tables are covered);
    - (c) 031 walls on a family need 2b or the owner's explicit acceptance that the wall doesn't hold in SPE;
    - (d) search and external unchanged.
  - **2b:** agreed in principle; an access-model change (fourth Make Secure root), so owner decision.
  - **191b listing NOT accepted.**
    - F4: the app-only external `PostToRecordThreadAsync` uses `RegardingLookupMap` and now accepts IP tables. Refuse non-grant roots and IP inside it.
    - F3: the guard exempts whole types. Make it exact-name exemptions.
  - **K:** playbook task creation has no caller check (predates this; IP widens it).
  - No reachable access hole today. Fix commit to be re-checked.
- **2026-12-10 ~00:15Z: data-onboarding 048 F1(A) fix 3aa55ff0b8 ACCEPTED.**
  - New field-secured `sprk_importbatch.sprk_triggerpolicyrequestedby`, written only by create and the stored PUT. Approval bars it; unknown means 409. The PUT no longer writes stagedby. Decision Record policyRequestedBy is additive. K2 done.
  - The must-fire test goes through a validate start.
  - Pre-existing batches get 409 at approval with four-eyes on; any backfill needs owner OK.
  - Edge rule: no environment before the owner-approved schema run and export.
- **K3 / cross-project (owned by uac-r2):** remove Write, Delete and Share on sprk_processingjob from "Spaarke Office Add In User" (keep Read). Same pattern as #4013: role source, guard, live script, owner go.
  - Affects onboarding four-eyes run rows and rules-engine run rows.
  - Premise so far: Office job writes go through IProcessingJobService; no client writes. Confirm fully before the change.
- **2026-12-10 00:26Z: candidate 72 (0830dc898e) DEPLOYED to dev on the owner's go ("Yes, deploy 0830dc898e").**
  - Package 44.04 MB; 4 critical files hash-verified; health passed; started 00:26:02Z.
  - **Gate PASS:** 0 5xx, no exceptions, jobs OK, placement heartbeat ok.
  - The gate script's heartbeat query alias was fixed.
  - Rollback: 5665e73d58 (C:/wtdep71).
  - LIVE/GATE notices sent to the list, plus #3933 and provisioning-r1 (GATE only).
- **PR #4025** (processing-job role privileges): the first Opus pass found F2. The removals weren't in `config/feature-role-privileges.json` or the pending release gaps, and the same was true of #4013's AI-table removals. Fix in progress.
  - K: the new script has no restore, and its union check uses -AllowMissing.
- **rules-engine F1 fix a89ec50c9a** received; the re-check (one Opus pass) is running. Candidate 73 waits for it and the owner's build go.
- **2026-12-10: data-onboarding reports that `sprk_importbatch.sprk_triggerpolicyrequestedby` is live on DEV** (owner OK in their session). Field-secured, audited, `-VerifyOnly` passed; source d2a91514b6.
  - So the DEV edge for the 048 BFF is met.
  - Other environments still need the SpaarkeMaster import plus `-VerifyOnly`; the ACME hold is unchanged. No deploy requested.
- **2026-12-10: rules-engine F1 fix a89ec50c9a ACCEPTED** (one Opus re-check; no F findings).
  - Before candidate 73: register `sprk_processingjob` writer-only in RecordTableRules, so generic app-only updates (system-started playbook update nodes) can't reset `modifiedby`.
  - K notes: type 9 not 8; a deleted completed row leaves Undo Pending; the tamper block has no operator surface.
- **PR #4025 second commit 4b630b712b:** 14 removals declared (gaps PROCESSINGJOB-4025 and APPONLY-AI-4013, pending against 1.3.8.0); -Restore added; -AllowMissing dropped. The script is kept for its all-roles union check. Second Opus pass running.
- **2026-12-10: PR #4025, second Opus pass: no F findings.**
  - K2 fixed in 88c83bcac5: the script refuses a root role outside the root business unit. The stale comment was fixed too.
  - Ks recorded:
    - restore via Set-FeatureRolePrivileges is root-only;
    - no Pester harness for the new script's -Restore;
    - plain `Set-FeatureRolePrivileges.ps1 -Verify` exits 1 on DEV/ACME until both gaps are removed live (use `-Verify -ChangesOnly`);
    - use ONE tool per environment for the six removals (the new script, for its all-roles union check).
  - CI not reported yet. Merge needs the owner's go.
- **2026-12-10 00:56Z: #4013 applied on DEV** (owner: "Yes, apply on dev"). Run with `Remove-AppOnlyAiTableEndUserPrivileges.ps1`: dry run, `-Apply`, `-Verify`.
  - 8 removals on the root copies of Spaarke Basic User and Spaarke Core User; every inherited copy diffed exactly.
  - U2 and U3 PASS.
  - U1 FAIL only on a built-in platform support role holding Basic Read on two chat tables. Its member is a platform support account, not an end user. Accepted as a known limit; details in the private note.
  - Follow-up: classify that account type as platform in the scripts.
  - Evidence is kept privately (it contains member ids), not in this repo.
- **2026-12-10: #4025 commit:** both role-removal scripts now treat the platform support account (accessmode 3) as non-human. The read-only `-Verify` of #4013 on DEV then gave **PASS** on U1, U2 and U3. The U1 limit above is closed.
- **2026-12-10: #4028 (Identity.Web 4.16.1 / MSAL 4.90.1 / IdentityModel 8.23; closes #4006) gate ACCEPTED.**
  - The diff is packages only.
  - Release-note research: no JwtBearer validation default change for AddMicrosoftIdentityWebApi. GHSA-699m covers web-app sign-in only. The MSAL OBO and client-assertion paths are unchanged (one-time cache miss).
  - messaging-r4 merges it on owner OK; deploy via the next candidate on the owner's go here.
  - Post-deploy gate adds OBO/MI dependency failure rates and 401s.
- **2026-12-10: rules-engine 1cf9e2560e ACCEPTED:** sprk_processingjob is writer-only in RecordTableRules (generic C/U/D refused), with a must-fire test and an IL writers guard.
  - Candidate 73 = 72 + 1cf9e2560e, pending the owner's build go.
  - Merge order with #4025: whoever lands second deletes the 4 "OPEN, NOT RULED" Office entries in FeatureRolePrivilegeGuardTests.
  - Onboarding told: its type-8 writer must stay typed, and join ProcessingJobWriters at merge.
- **2026-12-10: candidate 73 BUILT (owner: "Yes, build 73")**: **98b63bd83c** = live 0830dc898e + rules-engine 1cf9e2560e, in C:/wtdep73. Not deployed.
  - **Edge:** all 35 new sprk_ names exist on DEV, including `sprk_eventtype_ref.sprk_catalogkind` (the 0c8d1b8223 precondition) and sprk_processingjob jobtype 9.
  - **App settings:** `Rules__Facts__SyntheticPortfolio__Enabled` and `Rules__Facts__SyntheticPortfolio__AllowedEnvironmentUrls__0` are set by the owner, not agents; without them the synthetic source refuses. `Rules__Facts__IpAdapterEnabled` stays unset.
  - **Tests and build:** Release build clean (0 warnings); ArchTests 3186/3186; BFF Rules/ProcessingJob/RecordTableRules tests 2131/2131.
  - #4028 (51703fa006) is NOT in 73; it goes in the next candidate.
- **2026-12-10 01:59Z: #4013 applied on ACME by provisioning-r1** (owner go in their session); recorded in their run (a4da5ccdb6).
  - 8 removals, root copies only; U2 and U3 PASS; U1 is the same platform support-role limit as dev, which #4025's classification fix closes.
  - Evidence kept out of git (it contains member ids).
- **2026-12-10: IP 032 storage, owner decision (relayed by ip-module and recorded at their 61ea357470):** 1a now (an ordinary family uses its business-unit container); 2b is the target for secure families (designed with uac-r2 alongside 031). uac-r2 conditions (a)–(d) carry into the follow-up task 032c, which comes to uac-r2 for review.
- **IP 032 fixes eece5e03eb..5461d6c75b** (F4 thread-post refusal, F3 per-member exemptions, K playbook-task caller rights via the app-only principal-access probe) are in re-check (one Opus pass).
- **2026-12-10 02:22Z: candidate 73 (98b63bd83c) DEPLOYED to dev on the owner's go ("Yes, deploy 98b63bd83c").**
  - Package 44.75 MB; 4 critical files hash-verified; health passed; started 02:22:18Z.
  - **Gate PASS:** 0 5xx, no exceptions; reconcile, filing-alignment and placement jobs ok; heartbeats ok.
  - The RoutingConsumerTypeHealthCheck catalog-drift warning predates this deploy (every boot since 12-07); consolidation notified.
  - SyntheticPortfolio settings NOT set (owner step).
  - Rollback: 0830dc898e (C:/wtdep72).
  - LIVE/GATE notices sent.
- **2026-12-10: IP 023 criterion 4 (the non-routine close and its Decision Record in one transaction).** Check-then-write-as-writer ACCEPTED, with conditions:
  1. Fail closed on probe checks.
  2. Column-security check, or a guard proving no secured column.
  3. Server-built fixed column set.
  4. BFF gates (secure, walls, external, non-grant root) still run.
  5. Version condition from the server's own read.
  6. The acting person is on the Decision Record.
  7. Must-fire, rollback and retry tests.
  - Schema `sprk_decisionrecord` IP regarding/family columns accepted in principle (owner OK needed): reader paths narrow by family; pins changed to assert the new rule. Signal only if needed in R1.
  - Two adversarial passes when built.
- **2026-12-10: IP 032 fixes re-checked:** F4 and F3 ACCEPTED.
  - **F1 in the K fix:** a Person playbook run with an unresolved user skips the caller-rights check (CreateTaskNodeExecutor:144). Must gate on PlaybookRunWriteIdentity.TryResolve.
  - **K (pre-existing, cross-project, to file):** system playbook runs create tasks app-only on non-IP regardings with no check; ActionSeam.CreateTaskAsync has no check (its regarding is the record the communication is already filed under).
- **2026-12-10: IP module.**
  - 023 conditions sent to their builder as binding.
  - The Decision Record IP columns were applied on DEV with the owner's OK in their session (f5f8d3ce29). The Signal columns also exist on DEV but are unused in R1; keep or remove is the owner's question.
  - 032 F1 fix pending.
  - The system-run task cross-project K was filed as #4032 (DEF-23).
- **2026-12-10: IP 023 identity.** Option 1 accepted: a narrow grant to the ontology writer identity. Write and AppendTo on sprk_ipright, AppendTo on the stage and closed-reason reference tables; nothing else.
  - Option 2 rejected: sprk_decisionrecord is writer-only (only the writer creates ledger rows).
  - Conditions: declare it in role source and expectations, plus a guard; a single call site (IL guard); the server-built column set; a live change per environment with owner OK.
- **2026-12-10: #3999 (bff-performance task 040) access review ACCEPTED** (one Opus pass; no F findings). Identities are unchanged from inline; the server builds payloads from caller-checked ids; the job re-runs container resolution and refusals.
  - Ks: post-send attachment 404 retried before the bell; a RAG storage refusal treated as transient; a possible false bell after an enqueue timeout; to-do attachments now indexed; ArchivedDocumentId/ArchivalWarning null.
  - Candidate 74 = live 98b63bd83c + master a575733be4, pending the owner's build go.
- **2026-12-10: #4025 MERGED (18cfb1ac3c) on the owner's "Yes, after CI".**
  - Required checks and Tier 1 green; all 7 Tier 2 unit shards report "All tests passed on first run".
  - The only failing check, Dependencies audit, is master-wide: new HIGH GHSA-jhxf-6qff-p2jg on transitive Microsoft.Bcl.Cryptography 10.0.2, tracked by quality alert #3950. Not from #4025.
  - Rules-engine lands second and deletes the 4 OPEN entries.
  - The dev live role apply still needs the owner's go. ACME steps sent to provisioning-r1.
- **2026-12-10: candidate 74 BUILT** on the owner's "Yes, build 74": 7fc6201c40 = live 98b63bd83c + master a575733be4 (worktree C:/wtdep74). The only conflict, projects/INDEX.md, was resolved by keeping both rows.
  - Edge check: the new names `sprk_document.sprk_relatedcommunication` (Lookup) and `sprk_sourcetype` option 659490004 exist on DEV. No appsettings or JobTypeName change.
  - Release build clean. ArchTests 3189/3189. Focused BFF tests (post-send, RAG, attach, relocation, send contract, rules, processing job, record table rules, workforce scheme) 2364/2364.
- **2026-12-10: rules-engine Official release ownership** (owner decided in their session: Official rules releases are root-BU product content). ACCEPTED in principle; consistent with owner round 136. Conditions:
  1. A NEW named memberless Owner team in the root BU with its own config key and name (not "Restricted Content Owners").
  2. Its role is Read Basic on sprk_ruleset and sprk_storedfile only, plus a guard.
  3. Importer, Official scope only, single call site; AnswerIsRootBusinessUnit stays a refusal elsewhere.
  4. Fail closed, no fallback.
  5. Reads only through the BFF.
  6. Provisioning creates the team per environment; the DEV team is the owner's live step.
  7. Two passes. Next candidate (after 74).
- **2026-12-10: #4025 applied on ACME** by provisioning-r1 on the owner's go in their session, at master 18cfb1ac3c.
  - The processing-job script: dry run, then -Apply at 03:28Z, then -Verify PASS. 6 privileges removed, Read kept; the BU copies followed; U1–U3 PASS.
  - The AI-tables -Verify fully PASSES (U1 now clean).
  - Plain Set-FeatureRolePrivileges -Verify PASSES on ACME, with informational depth drift only.
  - DEV apply still pending the owner's go here.
- **2026-12-10: IP 032c storage (option 1a) ACCEPTED** (one Opus pass; no F findings). Secure family or right refused before SPE writes on every path; fixed link order; moves re-derive the container.
  - Ks:
    1. Family .eml goes to the archive container: owner sign-off in their session.
    2. A right uses its own BU, contrary to the claim: decide, and add a test with differing units.
    3. A stale family stamp is a permanent 409.
    4. The skip log message is misleading.
    5. Test gap: secure right under an ordinary family.
    6. The #3980 branch is now unasserted.
  - 2, 4 and 5 requested as cheap fixes.
- **2026-12-10: IP 032 F1 fix (0c3105499e) and the f6cb610686 stage-change reclassification ACCEPTED.**
  - Asked as cheap fixes:
    1. F3: a stray negative-control entry (RecordOwnerAssignmentCensusTests:3214-3217).
    2. Move the TryResolve gate before every create, since a Person run with no user can still create an unfiled task app-only.
  - To file (pre-existing): the task subject logged at Debug; an unparseable regarding silently creates an unfiled task.
  - The 3 branch ArchTest failures are #3954 (IP tables not yet in solution source; the branch can't merge to master until task 046).
- **2026-12-10: candidate 74 (7fc6201c40) LIVE on dev** on the owner's "Yes, deploy 7fc6201c40". Started 04:27:03Z; 4 critical files hash-match; 44.76 MB. GATE PASS:
  - 0 5xx, no new exceptions;
  - jobs and placement heartbeat OK;
  - login.microsoftonline 4/0 failed, no unexpected 401s;
  - no CommunicationPostSend/RagIndexing runs yet (low traffic).
  - Rollback 98b63bd83c (C:/wtdep73).
- **Pre-existing, found in the gate:** SpeContainerMembershipSync's JIT pass has faulted on sprk_ipfamily/sprk_ipright (no sprk_containerid) at every run since 2026-12-08 17:05Z (failed=2 per heartbeat). The #3980 fix covered the resolver, not this pass.
  - Fix ba84e69b3b on fix/membership-sync-ip-tables (C:/wtmsync): use GetSecurableContainerOwnersAsync, plus tests. Two Opus passes running.
  - Also seen: TodoGenerationService logs a missing-attribute exception once a day at 02:00 (3 in 3 days); not yet triaged.
- **2026-12-10: #4025 APPLIED on dev** on the owner's "Yes apply", with scripts/Remove-ProcessingJobEndUserWritePrivileges.ps1 from a master checkout.
  - Dry run PASS, then -Apply at 04:40:09–13Z: 6 privileges off the root Spaarke Office Add In User; 544 → 538 on root and all 7 BU copies; nothing added, no depth change.
  - -Verify PASS (U1–U3). Plain Set-FeatureRolePrivileges -Verify PASS on dev, with no removals pending; the PROCESSINGJOB-4025 and APPONLY-AI-4013 gaps are now live on dev and ACME.
  - Evidence in the private folder (not committed). Rules-engine, onboarding and provisioning told.
- **2026-12-10: PR #4037 opened** (fix/membership-sync-ip-tables, C:/wtmsync): the membership sync JIT pass lists only container-owning securable tables and logs the tables it skips. Two Opus passes, no F findings. Ks: no container-owning tables means a JIT fault every run (fail closed); shared 6h catalog cache.
  - Merge and the next candidate need the owner's go.
- **2026-12-10: #4037 duplicates the open #3979.** I opened #4037 without checking that #3979 (opened 12-09, awaiting the owner's merge go) already fixes the same sync fault, there with a per-table metadata read. #4037 is the follow-up the 12-09 notes planned: use #3995's GetSecurableContainerOwnersAsync, one source of truth shared with the grant side. Recommendation: merge #4037 and close #3979 as superseded. Owner decides; until then both stay open, unmerged.
- **2026-12-10: IP module.**
  - 032c follow-ups (b82253381f..dd4e3de33b) ACCEPTED. The right uses its own BU (matter-child parity, test with different units); direct reassignment is a K shared with matters; a stale family stamp stays permanent (the stale path wouldn't converge, DEF-15); the remedy message is fixed; the secure-right walk is pinned; the theory keeps the #3980 branch asserted. Item 1 (family email to the archive container) is with the owner in their session.
  - 023 slices A+B (582c1d6060, 3c54104743, f8280840cd, 70e7f32cea on ip-r1/task-023b): two Opus passes running.
  - Writer grant OK for the DEV apply (the owner approved in their session): Write, Append and AppendTo on sprk_ipright; AppendTo on sprk_ipstage_ref, sprk_ipclosedreason_ref and sprk_ipfamily; Global, writer role only. Append on the right and AppendTo on the family are Dataverse lookup requirements. Read on sprk_ipright, if needed, comes back to the gate.
- **2026-12-10: owner "Keep #4037, close #3979".** #3979 closed as superseded (its branch is kept). #4037 CI is running. The merge needs a separate owner go.
- **2026-12-10: intake #4038 (b6eba72b3e) ACCEPTED for candidate 75.** The submit body's ids are now strings, parsed as N or D; empty or bad ids get the same 404; the oid session-ownership gate is unchanged.
- **2026-12-10: rules-engine ad658bb682** (Official release root owner, "Spaarke Product Content Owners" plus the "Product Content Owner" role, Read Basic on two tables). Two Opus passes are queued after IP 023's. No DEV script run or import before they're back.
- **2026-12-10: IP 032c K1 closed by the owner's answer**, relayed from ip-module-r1's session: "IP Rights are just another core record like Matters, Project, Work Assignments, etc. so handle them the same." Ordinary IP email files go to the archive container like matters'; secure records keep their own (2b for families). No code change; any future email-container change applies to all core records together.
- **2026-12-10: IP 023 pass 2** (slice A, grant, call-site guard): no live defect; the 6 privileges are minimal.
  - Fix now:
    - F4: the Decision Record one-create-site guard misses the transaction's CreateRequest. Require an internal constructor, a table and id check in Commit, and a guard extension.
    - F3: the call-site guard is a bypassable text scan. Replace it with an IL scan.
  - Also asked: K1, Commit refuses columns outside NonRoutineCloseColumns; K2, a grant-script -Rollback.
  - Recorded: K3, the role pin is exact only for sprk_ip*; K4, Read on the right is likely unneeded, to be proved by one real close on DEV.
  - Rules ad658bb682 pass 1 started (the slot freed up).
- **2026-12-10: IP 023 writer grant APPLIED on DEV** by ip-module-r1 on the owner's approval in their session, to the Spaarke Ontology Service role, root BU.
  - The six privileges went on at Global: 59 → 65 held. -Verify PASS (exactly the 6); no Read added.
  - No live close run yet (023b isn't deployed).
- **IP 032 F3** fixed in 4fb6ef9071.
- **Pre-existing CreateTask items** filed as #4039.
- **2026-12-10: IP 023 pass 1** (slice B close path): conditions 1–6 hold in code.
  - F3: the call-site guard exempts DecisionRecordWriter, so an UpdateIfRowVersionMatchesAsync(IpRightTable) there would pass; the IL scan must cover writer-client updates and delegate references.
  - F3: a vacuous sprk_createdbyperson assertion.
  - Asked: K1, a stray Decision Record id gets its own 500 code.
  - Recorded: K2, a 204 re-send without a record (ADR-002); K3, the wall hook is empty until 031 (tie it with a test or issue); K4, the field-security guard is inert until 046.
  - One combined fix round with pass 2, after slice C commits.
- **2026-12-10: rules product content owner team and role created on DEV** by rules-engine on the owner's go in their session, before my passes (my hold arrived after). Verified read-only here: root, teamtype 0, non-default, 0 members, role exactly Read Basic on ruleset and storedfile, unique name. Inert until the code is live. Pass 2 started; pass 1 running. The import stays held.
- **2026-12-10: rules ad658bb682 (Official release root owner): both Opus passes, no F findings.** ACCEPTED subject to one fix commit, which I re-check before candidate 75:
  - pass 2 K1: Verify checks role assignment;
  - pass 2 K2: handoff recovery and rollback;
  - pass 2 K3: a narrowed exemption via a helper;
  - pass 1 K2: drop the dead scope branch or reword it.
  - Recorded:
    - K1: any Admin-uploaded bundle becomes Official, unsigned; closed by task 418 or signing.
    - K6: membership is checked only at import or Verify; a periodic check is a follow-up for both memberless teams.
    - The child-unit same-name block and the stale old-owner row are acceptable.
  - The H7b checklist was sent to provisioning-r1; their embedded-resource config with a byte-identical test is accepted.
- **2026-12-10: IP 032 gate-reach fix 20be232492 ACCEPTED** (diff-only re-check here). The TryResolve gate is right after Validate and before any read or write, covering every create (filed or unfiled); code `playbook.run_user_unresolved`, the same as UpdateRecordNodeExecutor. The must-fire theory covers 4 configs and the system-run must-not-fire passes. 032 is closed for the gate.
- **2026-12-10: #4037 MERGED b1d87f0342** on the owner's "Yes merge". 47 pass; all 6 Tier 2 unit shards "passed on first run"; Router and Client lint green. The only failure is the master-wide Dependencies audit (#3950). #3955 closed. Reaches dev in candidate 75 (needs the owner's build and deploy go).
- **2026-12-10: ebilling's dev columns** (owner go in their session):
  - `sprk_pendinginvoicecount` (Integer) and `sprk_totalincurredspend` (Decimal formula, SourceType 3) on sprk_matter and sprk_project.
  - Verified here: not secured; no stray cr140_ column.
  - Task 205 writes only the count, in the same PATCH as sprk_pendingspend. The edge check applies at its candidate.
- **2026-12-10: rules fix fdb17f31a3 ACCEPTED** (fix-diff re-check). ad658bb682 + fdb17f31a3 are cleared for candidate 75 = live 7fc6201c40 + master (incl. #4037 b1d87f0342 and #4038 4f43ee4ea9) + rules branch at fdb17f31a3. Since live's 1cf9e2560e, the branch's only src/server changes are those two commits plus master merges. The import is held until the candidate is LIVE.
- **2026-12-10: #4010 merge 7b396deca1** (messaging-r4) resolves a CommunicationService attachment-read conflict with #3999's archive pin. A scoped Opus re-check is running; I asked them not to merge before the result.
- **2026-12-10: #4010 merge 7b396deca1: scoped Opus re-check CLEAN.** Every read is checked before bytes; the total-cap lift is pinned-only; pins are server-only; nothing dropped. #4010 is unblocked from uac-r2 (the owner's merge go is theirs).
  - Pre-existing #3999 items filed as #4044 (bff-performance): ex.Message in the pinned 502 detail, the pin bound by version label only rather than item, and no unit coverage.
- **2026-12-10: #4044 fix** (bff-performance task 022, 6edc0baee4 + 99b045ccb0 on PR #4040) ACCEPTED.
  - The item compare runs after the container check and before any read; a mismatch or a missing id gives the permanent 409 (no label fallback). The exception text is out of the four details.
  - Known limits accepted: compare by item id only; a partial redelivery stops; queued jobs refused once at deploy.
- **2026-12-10: #4043 IP import from the onboarding job** (ip-module design note d6e57ecbb7): option A (shared IP rule cores and numbering in Spaarke.Dataverse, one owner) ACCEPTED from the access side.
  - **Migration identity:** OK in principle on ipfamily/ipright/iprightlink plus AppendTo on the ref tables.
    - Create/Append/AppendTo; Read only as needed; no Delete.
    - No Write or Assign unless proven necessary.
    - A role script with dry-run/Apply/Verify/Rollback, a guard, and back to me.
    - The BFF system-principal refusal stays; the exception is only in the job's IP writer behind MigrationGuard and a Released batch, with an IL caller guard.
  - **Ownership:** the same resolver rule, fail closed, never owned by the migration identity.
  - **Secure families:** refused on import in R1 (a row refusal, no partial family).
  - **Files:** the core-record rule.
  - **Import-only closed rights:** accepted with conditions (a)–(e): migration identity plus landing columns plus a Released batch; the user paths still refuse; a guard; landing columns never from a body; HoldsAsync and the alternate key, a collision refuses.
- **2026-12-10: #4043 follow-ups.**
  - Ownership via onboarding's BFF admin route (ResolveOwnerAsync unchanged, fail closed, never a system or app owner) satisfies ruling 2.
  - The IP tables are added to its lineage with secure refusal plus must-fire tests.
  - Second-pass Write at Global on ipfamily and ipright (never iprightlink) is ACCEPTED.
    - One IL-pinned updater (by full signature).
    - Only firstfilingrightid and parentrightid; refuse RelatedEntities, KeyAttributes other than the landing key, and extra Parameters.
    - Only the current Released batch, read server-side.
    - Rollback removes only what -Apply added.
  - K: the migration credential stays in the job; rollback between imports is an owner option.
- **2026-12-10: candidate 75 built: C:/wtdep75 = a1af4ab364** = live 7fc6201c40 + master b1d87f0342 (#4025, #4034, #4038, #4037; NOT #4019, which landed after the owner's go and isn't access-checked) + rules fdb17f31a3.
  - Edge: no new sprk_ columns; `ProductContent:OwnerTeamName` defaults to the DEV team name (no app setting needed).
  - Release build: 0 warnings.
  - ArchTests 3297/3298. The one failure is test-only: master's new host-sharing ratchet (#4034) flags the live-only specialist spike test; specialist told.
  - Focused unit tests 1145/1145; the rules owner tests 23/23.
  - Awaiting the owner's deploy go for the exact SHA.
- **2026-12-10: IP 023 reviews of the fix round and slice C.**
  - **Fix round** (5cac58521b..29757160ec), two F findings:
    - F3: the IL guard keys callers by name, so a nested same-name method or an overload bypasses it (proved by a probe). Key by full signature and add controls.
    - F4: Commit ignores RelatedEntities, KeyAttributes and Parameters; refuse them.
    - K2: rollback removes only what -Apply added.
    - K1: Decision Record columns are unchecked (pinned caller only); recorded.
  - **Slice C** (70e7f32cea..5cac58521b): no F. StatusIsStored can't be set by a caller; the create refusal is server-only ids; no unnarrowed Decision Record reader.
    - K1/K2/K3 are notes and test-name fixes, plus preferably refusing before the family is created.
  - One fix commit to come; re-check that diff.
- **2026-12-10: candidate 75 (a1af4ab364) LIVE on dev** on the owner's "Yes deploy" (to the question "Deploy a1af4ab364 to dev?").
  - Deploy: t0 10:56:46Z; started 11:13:14Z; 44.76 MB; 4 critical files hash-match; health passed.
  - **GATE PASS:**
    - 0 5xx and 0 exceptions;
    - all jobs ran (the census failure is the known accepted dev demo-account reach, every 15 min since 11-23/11-25; see the private handoff notes);
    - placement heartbeat failed=0;
    - membership sync jit failed=0, and the new skipped-tables log names sprk_ipfamily and sprk_ipright (#4037 verified live);
    - AAD 6/0; one 401 (robots);
    - the sprk_externalrecordaccesses 400 is pre-existing (~15 per 12h since 12-08);
    - the only boot error is the pre-existing catalog drift.
  - Rollback 7fc6201c40 (C:/wtdep74).
  - The rules Official import hold is lifted (owner go in their session).
- **2026-12-10: PR #4052** (test-only): the OrganizationMembershipReadTests junction-fault control uses the default timeout (a flake ebilling reported). Awaiting CI and the owner's merge go.
- **2026-12-10: rules Official release 2027.Q1-full-draft imported on DEV** (11:18:21Z, owner go in rules-engine's session, after the candidate 75 GATE PASS). Verified read-only here: the ruleset and the bundle storedfile are owned by the Spaarke Product Content Owners team; the team has 0 members. The re-post returns alreadyApplied. No rules.evaluate enqueue yet; the smoke test is a separate owner OK.
- **2026-12-10: IP 023 round 3** (29757160ec..df88bba4df) ACCEPTED on a diff-only re-check, so 023b may merge into the IP work branch.
  - F4: refuse RequestName other than Update, related records or keys on either entity, and extra Parameters, before sending.
  - F3: the guard is keyed by signature, with a declared-once rule across nested types and proven probes.
  - K2: record-based rollback; without a record it needs -IncludePreExisting.
  - Slice C K2: the reword is accepted (030 makes it atomic).
  - The K4 proof (one real close on DEV) is still owed after deploy.
- **2026-12-10: owner "Yes merge" for #4052** once #4049 (the #3950 fix) lands and #4052's checks pass.
  - Master is currently red for two reasons:
    - the Bcl.Cryptography NU1903 restore failure (#4049 fixes it);
    - the #4019 task 022 durable-host ArchTest, which flags #3999's CommunicationPostSendJobHandler 5× as a NEW RUNNER, plus 1 STALE baseline entry.
  - Consolidation and bff-performance were told. #4052 is not merged yet.
- **2026-12-10: IP 035 (49da173069..3dbad3fc57), two Opus passes.**
  - **F1, confirmed by both:** the edit-marks-local hook adds sprk_localfields or sprk_inheritedfromfamily before RefileAsync's column refusals, so every right edit and party value-column edit gets a 400. Fix with server marks as an exempt set added after the checks.
  - **F3:** tests through the real route.
  - **Clean:** party route (caller identity, two-table allowlist, body allowlist, version-conditional); push (caller identity, no app-only); all five guard entries; external plane (ExternalMarker.Never, workforce scheme only, no values returned).
  - **Known limits:**
    - unkeyed push token (grants nothing);
    - a chat-confirmed localfields write (existing writer-only gap);
    - sibling-order races and partial reads;
    - D2 = silent push overwrite (FR-20), to be filed;
    - ledger wording (Append/AppendTo, not Read).
  - One fix range to come.
- **2026-12-10: #4052 MERGED dd59a17117** (test-only) on the owner's "Yes merge". 47 pass; 6 Tier 2 unit shards "passed on first run"; Router, Client lint, Compile and ArchTests green. C:/wtflk removed.
- **2026-12-10: #4019 + #4047 (master) access look CLEAN** (one Opus pass; no F).
  - Search is caller-trimmed with recomputed counts; the party fields are never returned; similar documents run as the caller.
  - Catch-up job: off by default, bounded, container-checked before read. Re-index ids come from the row.
  - The DEV edge check passes for all 26 columns.
  - **Preconditions for candidate 76:**
    - (1) the DEV files-index schema has the organizations and people fields (consolidation to confirm);
    - (2) the .NET 10.0.16 runtime requirement from the #4050 note (consolidation to answer with a check).
  - **K1 (asked to fix):** a container-check failure isn't permanent in RagIndexingJobHandler, so it retries pointlessly.
  - **Recorded:** K2, the records index has stale party names after a rename; K3, the as-caller similar-documents method is unused.
  - The empty C:/wtrev-4019 folder remains (owner may delete).
- **2026-12-10: candidate 76 HELD.**
  - (1) DEV spaarke-files-index lacks organizations and people (consolidation read it). Consolidation is asking the owner for the go to push the index (additive, DryRun first) and will send the field list.
  - (2) The .NET runtime 10.0.16+ is a hard requirement (the advisory covers the shared runtime). The owner checks via App Service SSH with `dotnet --list-runtimes` (NETCore.App and AspNetCore.App ≥ 10.0.16). Consolidation proposes a startup log of FrameworkDescription for future LIVE notices.
  - (3) K1 fix plus the runtime log line: a small consolidation PR (owner go in their session).
- **2026-12-10 13:51:15Z: the dev intake engine job (spaarke-intake-job-dev) image moved** from CI 2026.12.03-34 to master CI 2026.12.10-68 (commit 8a9ac50dee, Trivy-gated), by intake-r1 on the owner's go in their session. Image-only update: env, identity and trigger unchanged. No BFF or Dataverse change. Rollback is the previous digest.
- **2026-12-10 ~12:00Z: the owner set the rules app settings** `Rules__Facts__SyntheticPortfolio__Enabled` and `Rules__Facts__SyntheticPortfolio__AllowedEnvironmentUrls__0` on spaarke-bff-dev (reported by rules-engine). The BFF restarted and is healthy; the build is unchanged (candidate 75). The rules smoke test runs on the owner's OK in rules-engine's session; `rules.*` traces in the heartbeat window are expected. The candidate 76 gate must use a start time after this restart.
- **2026-12-10 correction: the rules app-settings restart was at 13:51:52Z** (not ~12:00Z). The smoke test passed 5/5 on the second run, with rows cleaned up. The first run's 3 failures (`rules.facts.not_configured`, 13:52:14–16Z) were taken by the old 11:13Z process during the overlapped recycle; that is fail-closed and not a defect. Gate gotcha added to the project CLAUDE.md §6: attribute failures by process, not by time. The candidate 76 gate window must start after 13:52:16Z at the earliest.
- **2026-12-10: IP 050 D2 ruling.** The Secure Record Owner role (DEV e4ebabd9) gets prvRead at Basic only on all 7 IP tables (ipfamily, ipright, iprightlink, ipinventorlink, ipownership, iptrademarkclass, ipdesignitem), matching the other 41 config privileges (verified on DEV: 41 Basic plus 4 SharePoint Global, outside the file and left alone). The 5 tables from 030 were never applied on DEV, so assigning a walled IP row to the team fails today. The apply is the owner's go in the IP session; I'll check the -Apply output and a clean re-run of the dry run (48/48).
- **2026-12-10: the IP Secure Record Owner grant is applied on DEV** (owner go in the IP session). I verified it on DEV independently: 52 privileges = 48 Basic + 4 SharePoint Global. Exactly the 7 prvRead sprk_ip* privileges were added, all at Basic, with no Create, Write or Append. The assignment probe is deferred because of the privilege cache; it comes with the IP 051 wiring or the first walled IP assignment.
- **2026-12-10: IP 050 (939638b593) ACCEPTED** (one Opus pass, no F). Merge after the K3 spelling fix.
  - DEV depth: IP User and IP Admin are Deep CRUD+Append+AppendTo on the class and design tables, matching the siblings. No external or Core role holds anything; ExternalMarker.Never; D3 has no BFF write path.
  - **K1 (blocks 031's walls):** IP User is held by a root-BU team at Deep, which reaches the Secure Record BU (the census class). IP to file it against 031 and bring the role-holding design to me before 031 builds.
  - **K2 (fix in 051):** add CitationLookups (sprk_ipdesignitem, sprk_representationdocumentid).
  - **K3:** typo in the evidence entity set (ipdesignitemes); re-probe.
- **2026-12-10: DEV spaarke-files-index now has organizations and people** (Collection(Edm.String), searchable, filterable, retrievable; 32 fields). Pushed by consolidation on the owner's go; I verified it myself. Candidate 76's precondition 1 is cleared.
- **2026-12-10: DI-025 (#2652) handed to uac-r2 by field-mapping and DEFERRED.** The DirectMessageRecipient private participant reader on master is correct: Direct gate, owner plus Read-holding systemusers, strict share read, faults stamp nothing. Converging onto DirectThreadAccessService is pure hygiene, so it's out of scope for wrap-up. Its precondition: GetSharedSystemUserIdsAsync must have the same Read-bit and users-only filter as GetPrincipalAccessOrThrowAsync.
- **2026-12-10: #3987 155h (479a42fcbd) ACCEPTED** (one Opus pass, no F). K2 (fix): link the children to resaveCommunicationId. K3: tests for no leak on refusal, the reverse empty case, and a separately re-filed .eml. K1: plain re-saves can now get a 403 or OFFICE_014 (fail closed), optionally answer the duplicate.
- **2026-12-10: owner "Yes, build 76".** Candidate 76 = C:/wtdep76 e9d1161deb (live a1af4ab364 + master b8038a79ca). Edge: the only new sprk_ name is sprk_pendinginvoicecount (verified on DEV); UnindexedDocumentCatchUp is off by default; the EmailProcessing auto flags were removed. Release build 0 warnings.
- **2026-12-10: candidate 76 (C:/wtdep76 e9d1161deb) verified.** ArchTests 3344/3345; the one failure is the same test-only FR-12 entry for the live-only specialist spike test (`SpikeRealHostWiringTests.cs:20`). Focused unit tests 1522/1522 (indexing, record sync and search, post-upload, catch-up, RAG, related documents, ebilling, routing health, membership sync, official rules). Rollback is a1af4ab364 (C:/wtdep75). #4010 (messaging-r4) is not in 76; it merges separately after CI.
- **2026-12-10: IP 035 fix range ad14d24155..96f1cc0fc2 ACCEPTED** (Opus re-check, no F). Server marks: closed list, caller can't shape them, one production caller, caller PATCH, refusals before marks; the tests go through the real route. IP to file: the chat-confirm writer-only gap (UpdateRecordActionCore:211, platform-wide), D2, and the 031 K1 role-holding issue.
- **2026-12-10: #4040 (bff-performance) merged 4ab0c73918**, for candidate 77. I read 492e7aa2df and accept it (only stops retries). Consolidation's #4069 is reconciled onto it, plus the runtime log line.
- **2026-12-10: candidate 76 DEPLOYED.** t0 14:56:17Z; 44.76 MB; 4 files hash-match; health passed; started 15:23:42Z. Gate running.
- **2026-12-10: candidate 76 (e9d1161deb) LIVE + GATE PASS.** Started 15:23:42Z; 0 5xx; 0 new-process exceptions; AAD 4/0; 401s only for / and robots. Job heartbeats ok (membership sync failed=0, placement ok). The catalog-drift boot error is gone (#4047 confirmed). No intake exceptions or dead-letters across the restart. Existing problem: 15 `sprk_scope` MetadataCache exceptions since 2026-12-09 19:06Z (AnalysisChatContextResolver/DynamicCommandResolver), passed to consolidation. Rollback a1af4ab364 (C:/wtdep75). The #3933 session is archived and dropped from the notice list. Told consolidation that #4013's DEV -Verify passed (task 031 gate met).
- **2026-12-10: rules engine Task assignee design (task 402 follow-up). No objection, with conditions:**
  1. Engine Tasks are always filed (no personal To Do, because TodoAssigneeOwnerReconciliation re-owns unfiled To Dos' Signals and DRs to the assignee's BU team).
  2. Internal columns only (assignedtointernal, then attorney1, then the core parent); never external, law-firm, team or name match.
  3. No email or bell from this path; any future one goes through AssignTaskRecipientGate.
  4. Values come from the creator's existing C4 parent read; OutcomeColumns stays lookup-free (must-fire test).
  5. Blank → todo_unassigned warning.
  Reuse AssignedToDefaults. The diff comes to me before merge.
- **2026-12-10: sprk_scope exceptions:** consolidation triaged them as a dead read (there's no sprk_scope table; it's a column on ruleset and external service config). Both reads fail safe with a warning. The owner decides between removing and filing.
- **2026-12-10: IP issues filed:** #4076 (DEF-33, chat-confirm writer-only gap, platform-wide), #4072 (DEF-31, D2), #4060 (DEF-29, IP role holders reach the Secure Record BU; blocks 031 walls; in 031's POML), #4071, #4073. Master was merged into the IP work branch (bf6503a7b7). I read the RecordCreationService resolution: a faithful union, no objection. 035 merges on green.
- **2026-12-10: word-add-in's signed-in probe on 76 passed.** The owner said to do K2 and K3 and record K1 for 155h; the scoped diff comes to me.
- **2026-12-10: intake A1 passed on candidate 76** (request b83863b2, run d230f4ff, 15:32–15:37Z). It reached Awaiting approval with all outputs and 0 refused edits. The only refusal was the expected SECURE-CONTAINER one on the draft (handled by the request's decision). Dev gpt-5-reasoning capacity was raised to 100 (owner); the earlier d7b372d3 hold was capacity.
- **2026-12-10: #4079 (field-mapping, DI-017: a report-card to-do takes the report card's owner) APPROVED.** DEV count: 1 report-card to-do, owner already equals the report card's, so 0 moves. K2 accepted: the family tree follows the report card's access, a less-visible direction. K1 is an existing limit (only communications re-decide the owner at write time on a pair-only PATCH); the PR must cite the generic-update refusal or re-file for a sprk_todo pair change and bound the window by the reconciler cadence, or file it.
- **2026-12-10: #4010 second master merge 46fd6b0382 (messaging-r4) read: clean.** The #4044 item check comes after the container check and before reads; an out-of-range index is refused; pinned is passed only on post-send; the cap is lifted only when pinned. Merges on green, for candidate 77.
- **2026-12-10: #4083 (DI-065) filed to uac-r2 by field-mapping.** A pair-only regarding move on a to-do through the generic child update (RefileAsync ~:2426) keeps the old owner; only communications re-decide at write time, and the bound is the catch-up sweep while OrdinaryMovesWritesEnabled is on. Product clients always write the lookup with the pair, so it isn't on a real path. The secure direction needs AppendTo on the secure target (a member already holding the content). Kept FILED, not fixed in wrap-up. Preferred fix when taken: the generic child update refuses a pair-only move on regarding-builder host tables. #4079 now states the DEV count and K1.
- **2026-12-10: #3987 155h follow-ups read** (d420384f01, local). K2: on a key-matched add, the children link to the .eml row's own C (resaveCommunicationId), the C the decision checked. Scoped, as asked. K3 tests added; K1 recorded as accepted (af712f596f). Accepted. #3987 pushes after the #4041 test-host conversion; a test-only re-check follows.
- **2026-12-10: #4069 merged b11908fd85** (shared storage-unverified constant; host runtime log line). Candidate 77's LIVE notice quotes the "Runtime: .NET 10.0.x; Microsoft.AspNetCore.App 10.0.x" line; both must be ≥ 10.0.16.
- **2026-12-10: #4054 (ebilling invoice attachment classification job, merged 014ee43a2f without a prior look) CLEAN to deploy** (Opus).
  - Pointer check before the download; enqueue internal only (no producer yet); one If-Match PATCH behind RefuseAppOnlyWrite; the human-decision skip holds; logs carry ids only; all columns on DEV.
  - K1: the hint columns aren't field-secured (same audience as the file). K2: a hand-set classification without date or status can be overwritten.
  - Ebilling adopted a rule: BFF background-job PRs come to uac-r2 before merge. Intake 042's enqueue diff comes to me.
- **2026-12-10: #4086 (consolidation 031, playbook run reads) two Opus passes running.** #4074 (030 + 061, 6f20dc6d60, sprk_triggersource) merged without a look; asked consolidation for a summary before candidate 77. Master now also has #4010 186b3207c3, #4079 5c8b8e2c13, #4069, #4054, #4041, #4068.
- **2026-12-10: #4074 (consolidation 030 + 061, 6f20dc6d60) scoped look ACCEPTED**, for candidate 77. triggersource is server-derived (TriggerSourceOf); non-person rows are written only with Analysis:SystemRunRecordsEnabled (off by default); an empty value reads as Person. The 061 argument check comes after playbook-use and before record reads, narrows only, and logs no values. DEV schema applied by the owner.
- **2026-12-10: #4086 pass 1 (head a8dc369): no F.**
  - Clean: the admin signal is the app-role SystemAdmin policy; the no-starter branch is server-written and fails closed; status-only has no free text; a denial looks the same as an unknown run.
  - Ks: K1 timing oracle (needs the GUID); K2 an outer 5 s bound can turn not-found into 500 under a degraded Dataverse; K3 the first-document subject leaks status only; admin reads aren't tenant-partitioned (one environment per customer). Minor: no test for a throwing access check; stale line citations already on master.
  - Pass 2 running.
- **2026-12-10: rules 45fbd26f28 (engine Task assignee, task 404) ACCEPTED.** IsTask only; one app-only read of the source Action via AssignedToDefaults; bound in the server create; always filed; outcomes can't name sprk_assignedto (must-fire); no notifier. The census waiver for the in-memory probe is accepted (InvoiceSubmissionService precedent). #4079 is on master 5c8b8e2c13, for 77.
- **2026-12-10: #4086 pass 2.**
  - F4: the CallerScopedOnly basis no longer fits; ruling: a HandlerDecision credit citing DecideReadAsync, update the pin, and widen the MCP text.
  - F1 (existing): the DEV-only role "Spaarke Internal Contact User (Workforce)" still holds Read on the 4 app-only AI tables (no holders); extend the #4013 removal script and -Verify.
  - Clean: one reader (the store); writers are server-only; the A1 check runs as the caller and fails closed; external plane refused.
- **2026-12-10: #4086 fix range a8dc369..dc655f2dbd ACCEPTED** (scoped re-check). The read routes are HandlerDecision via GetOwnedRunAsync → DecideReadAsync (CallerContextSeams entry accepted); cancel stays CallerScopedOnly; the MCP text is widened; a throwing-check test was added. The F1 script covers the Workforce role (12 removals, single root, read-back, -Verify); the DEV apply is the owner's go in consolidation's session, and the -Verify comes to me. It may merge on green and ride candidate 77.
- **2026-12-10: owner "Wait for #4086".** Candidate 77 is built only after #4086 merges; then ask the owner for the build go.
- **2026-12-10: rules task 421 (role-based engine Task assignment, external contacts allowed by the owner) design: no objection, with conditions.**
  - The event's assignedto/1/2 are access-conferring Contact columns. CIAM portal reach still follows the root grant (no membership walk on CIAM; the materializer covers roots only). Internal standing-grant contacts reach the event by design.
  - Conditions: contacts only from the six contact role columns of the filed record or its core chain (source Action fallback), so no widening; role codes from a closed server map (customer settings admin-only); inactive contact → blank; the 404 conditions hold; must-fire/must-not-fire tests.
  - The implementation diff comes to me. Open with rules: whether the portal event list filters by assignee (affects rule task text written for external readers).
- **2026-12-10: #4086 F1 applied on DEV** by consolidation with the owner's go there. The Workforce contact role's root copy went 646 → 642: Read removed on playbookrun, playbooknoderun, AIChatMessage, AIChatSummary. -Verify (18:43:36Z) U1–U3 pass. uac-r2 read back independently: root 642, none of the four remain. F1 closed. Evidence files are not committed (public repo).
- **2026-12-10: #3973 (provisioning P2) merged 0d7242556a** with the owner's go. No BFF files, so nothing for candidate 77. The Worker needs CrossTenantInformation.ReadBasic.All (the owner's grant) before any Worker deploy with P2.
- **2026-12-10: #3987 test-only re-check (8eaeff585f..5e47aa15b1) ACCEPTED.** The conversion has no src; both master merges have empty src remerge-diffs; ChildAccess tests untouched. It may merge on green with the owner's go.
- **2026-12-10: intake #4085 (7c22e9bd81, inferred request type) and #4087 (9239acd431, Console return bell) scoped look ACCEPTED, for 77.** #4085: a conditional write (empty type, current run, row version); the type only picks the harness. #4087: the recipient is the server-written initiatedby systemuser; fixed text plus the number; one bell per run behind a marker. K (accepted): no access re-check at send. Intake asks for the 77 SHA and live time (owner re-runs A1 and checks the bell).
- **2026-12-10: #4086 merged baff617c56.** Candidate 77 content = live e9d1161deb + master baff617c56. Every BFF PR since b8038a79ca is reviewed. #4078 (onboarding invariant types, 338384f220) adds new Spaarke.Dataverse types that nothing uses yet, so there's no runtime effect. #4077, #4089 and #3973 have no src/server. Asking the owner for the 77 build go.
- **2026-12-10: IP task 042 (9091ccf095..992ea66464) ACCEPTED.** sprk_ipright joins the client BFF_CHILD_CREATE_TABLES; no server change, so the server allow-list plus IpRightChecks still decide. The ribbon import is the owner's live step. Native Delete and form-save direct writes are tracked in #4021.
- **2026-12-10: #4096 (consolidation 062, sprk_onbehalfofuser reads like the starter): two Opus passes running.** Hold the merge; not in 77.
- **2026-12-10: #4096 (062) both passes.** The decision and writer are clean, and DEV cascades are safe.
  - Fix before merge: (1) the SystemUser.xml relationship name and audit setting differ from DEV's script-created one; (2) add a RecordTableRules entry for sprk_playbookrun so playbook nodes can't write triggeredby or onbehalfofuser (existing gap, made worse); (3) the ledger, MCP text and doc comments.
  - Ks: a disabled DV user keeps reading; the lookup fault isn't bounded until 063/064.
  - Binding conditions set for 063/064: server-recorded principal; enabled interactive person; full scope only if they can read the subject; explicit TriggerSource; ArchTest producer pin.
- **2026-12-10: #4096 fix range 5b21225b42..c83368e60b ACCEPTED.** The relationship matches DEV; the sprk_playbookrun RecordTableRules entry makes triggeredby and onbehalfofuser writer-only; ledger and docs updated. Ruling on consolidation's question: also make triggersource, inputcontextjson and the regarding pair writer-only in this PR, with must-fire tests. It may then merge on green with the owner's go and rides the candidate after 77.
- **2026-12-10: #4096 35c254dffc:** all six DecideReadAsync columns are writer-only, pinned equal to the decision's list (83 tests; the seeding check failed 51 of them). Cleared to merge on green with the owner's go. It rides the candidate after 77.
- **2026-12-10: owner "Yes, build 77".** Candidate 77 = C:/wtdep77 95f9c76302 (live e9d1161deb + master baff617c56).
  - Edge check: new BFF columns (the 8 sprk_document classification/hint columns, sprk_playbookrun.sprk_triggersource) all exist on DEV. Other new names are provisioning control-plane test strings. Config: Analysis:SystemRunRecordsEnabled=false, PublicConfig FeatureFlags.messageAttachments=false; no new required sections.
  - #4098 (55069363ab, the dead sprk_scope table reads removed) was merged by consolidation without a prior look; summary read and ACCEPTED for 78. #4096 merges with the owner's go, for 78.
- **2026-12-10: candidate 77 (95f9c76302) checks:** the Release build succeeded; ArchTests 3359/3360 (the one failure is the known test-only FR-12 for the live-only SpikeRealHostWiringTests:20); focused BFF unit tests 14391 passed, 0 failed, 10 skipped. Awaiting the owner's deploy go for 95f9c76302.
- **2026-12-10: candidate 77 (95f9c76302) LIVE + GATE PASS** with the owner's "Yes, deploy". Deploy t0 22:03:22Z; started 23:38:37Z; 44.85 MB; all 4 critical files hash-match; health ok. Boot line: "Runtime: .NET 10.0.16; Microsoft.AspNetCore.App 10.0.16" (≥ 10.0.16, which supersedes the SSH list-runtimes check). Gate: 0 5xx, 0 exceptions, 401s only for / and robots, 8 jobs with 0 failures, heartbeats ok. Rollback e9d1161deb (C:/wtdep76). LIVE notices sent; intake told for the A1 retest, ebilling for the job's first runs.
- **2026-12-10: #3987 merged 3055440839** (word-add-in 155 + 155h + test-host conversion, all accepted). For 78. EmailDocumentFilingAlignment__WritesEnabled stays OFF (a separate owner go). Word-add-in's signed-in probe on 77 passed.
- **2026-12-11: #4100 (messaging-r4 task 022, native Message sender), both passes:** no widening.
  - F2 (both passes): a non-routed unfiled Message plus its new Direct thread are app-owned with no grant, so the sender and recipients can't read it (silent loss; under ACS it failed loudly). Fix: the owner confirms "owner = sender", then (a) the sender owns both or (b) a 409 refusal before the create.
  - Ks: no idempotency; the 503 for every fault; Private default thread → internal-only with no notification.
  - Also: word-add-in task 161 (ISS-048) shape accepted with fail-closed and no-write-before-refusal conditions; field-mapping's DI-017 dev check was inconclusive (pair-only shape = #4083). Leftover empty folder: C:/wtrev-4100a.
- **2026-12-11: word-add-in task 161 (ISS-048), ruling: P (place securely).**
  - When the created document's owner is secure and the picked container isn't, resolve the container from the secure owner's source (the communication's secure container), server-side only. Fail closed (none, non-secure, fault or timeout → refuse before any write).
  - My 194b tests may be edited to also assert the secure container.
  - Pre-fix .eml rows → file a uac-r2 dev-data audit issue. Copy of a secure canonical: same rule if its drive can differ. Existing refusal codes are acceptable.
- **2026-12-11: provisioning #4102 (P3: H11c Billing Administrator role step, the requiredAncestors manifest, H13 dependency refusal) gate ACCEPTED.** It grants exactly config/billing-admin-role-grants.json (unchanged, previously agreed). It never creates the role; it runs only when eBilling is deployed on Model 1 (a skip is Cleared, not Verified); writes are read back; Core User grants sit behind the ancestry gate. ACME runs stop at the ancestry gate until a BFF built from a master containing #3786 is deployed there.
- **2026-12-11: task 161 follow-up.** container_ancestor_unresolved (retryable) is acceptable. F-A (the add paths compare against the pick's container; after P, re-save attachments would drop) is fixed in 161 by the same P rule. F-B (an editable copy of a secure canonical is uploaded to the pick's shared container but owned by the secure team; existing) is to be filed under uac-r2 as significant, with options (a) identify the canonical before the upload (recommended), (b) move after the upload, (c) delete and refuse; plus a DEV count.
- **2026-12-11: intake set the dev BFF app setting IntakePipeline__StatusEmails__Enabled=true** (owner go in intake's session, test A5), causing one restart; the build stays candidate 77. Emails go only to the test requester contact, pointed at the owner's own address. Re-check the restart window by process (CLAUDE.md §6).
- **2026-12-11: gate on the intake setting restart (setting 02:59:17Z, new process 02:59:48Z) CLEAN.** 0 5xx, 0 exceptions, 14 jobs ran, heartbeats ok; the census shows only the two known accepted principals; one Dataverse dependency 500 with no request or exception impact.
- **2026-12-11: task 161 rulings, round 2.**
  1. The attachments-add branch gets a secure-owner check in 161 (secure team plus a drive that isn't C's secure container → refused, fail closed); older emails take no adds until the #4103 repair.
  2. K1 is NOT accepted: the D3 path requires the caller's Read on C (as the caller, like M5) before any write, failing closed. User effect accepted: non-members of the secure team can't save emails of a secure communication.
- **2026-12-11: IP task 029d (143f635e3f..ad84c5a9c8) ACCEPTED.** The IP landing columns are writer-only and mapping-protected on 6 tables, guarded by an ArchTest. Closed-on-import is allowed only under InvariantPrincipal.Migration with batch match, source and a Released batch. Binding condition (sent to IP and onboarding): Migration is built only by the server-side import job from a server-recorded batch; the producer is pinned by an ArchTest; that diff comes to me.
- **2026-12-11: onboarding's two system-principal create gaps (server-owned columns; access, owner and creator columns) confirmed, NOT on a real path.** The only ForSystem() caller is EngineEventCreator (sprk_event, OutcomeColumns allow-list). Filed #4107 (align the refusals plus a ForSystem caller-pin ArchTest before a second caller). Onboarding accepted the Migration producer conditions (task 015, commit 7a692d397e).
- **2026-12-11: provisioning #4102 merged 6daeeef559. #4108 (H7b S31, product content owner team for rules releases, head 3031fafc1d) gate ACCEPTED** against my 8 conditions. Known limits accepted. Persisting the created ids for resume: sign-off offered as a follow-up (strip only what was recorded, re-read, quarantine on any difference). Asked for zero-write DEV run evidence after merge.
- **2026-12-11: task 161 (ISS-048, P + F-A + A + B) scoped re-check of b46dcc2cc8..e5cb66f53b: no F-class, ACCEPTED.** Read on C runs on the P branch over the same C used for placement. Both add paths take C from the .eml row and refuse secure children in a non-secure pick container (fail closed). Nit: confirm the no-Read code maps to OFFICE_014. PR goes ahead under the owner's go; it goes into the candidate after merge.
- **2026-12-11: IP task 029e (ad84c5a9c8..42849a10bd) ACCEPTED.** It adds the Migration producer guard (nothing constructs it), plus IpRegistrySetLoaders and IpInvariantRegistration, which have no src callers. Condition added to onboarding's task 015: the registry wiring comes to me with the Migration producer, and its ArchTest pins the import job as the only caller.
- **2026-12-11: OWNER decided #4105 = option (a)** (identify the canonical before the upload and apply secure placement), with (c) as the fallback (delete the upload and refuse). Existing rows: a DEV count, repaired together with #4103.
- **2026-12-11: design input to onboarding (import staging, owner rule "no owner/access/trigger blocker stops the import").**
  - **B1, B2, B4:** prefer an IJobHandler, not a route; otherwise an app-role policy plus a pinned caller. The request carries only the batch id plus keys; content comes from the server's staging store. A new `ForImport` principal applies the full caller-path refusals (closes #4107 for it). Ownership goes through RecordOwnershipResolver, re-files through RefileAsync. Writes are idempotent per source and audited.
  - **B3:** createdbyperson = the mapped creator, owner = their BU team through the resolver (never user ownership); unmapped, external or unresolvable → the fallback team, flagged.
  - **A8:** prvBypassCustomBusinessLogic is accepted on the migration role only: inventory-gated, time-boxed to the load window with read-backs, in the run log.
  - **A1 additions:** no Global depth (the role stays within the customer BU tree; NFR-05); targets in the Secure BU are staged to the BFF; negative proofs (no Secure BU or team, no Share, Assign, Delete or access tables); exact privilege set; teardown with a read-back.
- **2026-12-11: onboarding §D4 corrected.** Assign is allowed on the user- or team-owned tables the bulk path writes (a Create with a team ownerid needs prvAssign, and the new owner needs Read), at depth ≤ Deep within the customer BU tree; never Share or Delete; never Assign on unwritten or access tables. Preflight additions: each pickable owner team has Read on its table; a one-time DEV proof of create with no Assign → refused, and with Assign → succeeds.
- **2026-12-11: field-mapping's DI-017 dev check PASSED on candidate 77.** A to-do created with the regarding pair plus the report-card bind is owned by the report card's team (not the caller's BU team) in one write by the BFF identity. The two test to-dos await the owner's delete go in field-mapping's session.
- **2026-12-11: provisioning #4108 merged 42b1e2e9f9 (the gated head 3031fafc1d); not deployed.** The DEV zero-write evidence is owed after an L2 dev deploy (owner go, plus the P2 Graph grant for the Worker first).
- **2026-12-11: word-add-in 161 is PR #4112 (head 25462c7fac).** The delta since the re-check (a helper extraction plus reuse of the entity-set constant) is behaviour-equivalent; acceptance stands. OFFICE_014 is confirmed; the generic error chrome is filed as #4109. Task 162 (#4105) is queued behind it with the owner's go.
- **2026-12-11: consolidation 063 runner-core design (notes/task-063-design.md, 0c7beb6eb4), answers.**
  1. A generic durable row is a child of the run subject through RecordOwnershipResolver; with no subject it is refused before any write, visibly.
  2. The full-scope check uses the unified evaluator (vetoes included), not raw principal access; a fault gives status only.
  3. An intake run's status reach is readers of the REQUEST only (documents alone give nothing; #3310).
  4. K-a: isdisabled is checked at read time (bounded, a fault counts as None).

  PRs 063a and e–l come to me before merge, with two passes on authorization paths.
- **2026-12-11: #4100 F2 fix (c202043ecf..7df0992fe2) ACCEPTED.** Owner (messaging's session): the sender owns the new Direct thread (server-side sender id, no anchor only; census E2 PerUser); the message row stays app-owned; SenderOnly sends notify nobody; RecipientsNotReached echoes only the request's addresses (if contacts ever send, collapse to one generic reason). K4 (a thread-create fault leaves an unreadable message) is to be filed as a real-path defect. Field-mapping told about its two changed test assertions.
- **2026-12-11: theme-r3 ribbon import slot (sprk_document and sprk_event; owner go in their session) CLEAR.** The Event Complete and Reassign routes are live with record Write filters. Conditions: Spaarke's Delete and Refresh stay visible; enable rules are display-only; the three -Verify checks run x3 and are reported; stop on any partial failure.
- **2026-12-11: consolidation #4117 (063a/b, head 4dd16e03e7) accepted, CONDITIONAL on one guard addition.** OnBehalfOfProducerGuardTests must also pin the raw column: the `sprk_onbehalfofuser` literal appears only in PlaybookRunRecordStore, RecordTableRules and RunArguments, and OnBehalfOfColumn is referenced only in PlaybookRunRecordStore, each with must-fire controls. The r4e entries are fine. A scoped re-check of the test diff is owed.
- **2026-12-11: the theme-r3 ribbon import (sprk_document and sprk_event) is DONE.** The three -Verify checks passed x3 (9 of 9); Spaarke's Delete and Refresh are present; the Event enable rules are display-only. The client cache awaits an owner Command Checker Regenerate. Slot released.
- **2026-12-11: #4117 guard addition (fdd0a35adf) ACCEPTED.** The raw column is pinned in source (Roslyn) and IL (ldstr, which catches inlined consts), with controls and seeding. Known limits: a run-time-built name, reflection, PersonReaderColumns[1] (reads only). Merges under the owner's go.
- **2026-12-11: consolidation #4117 (063a/b) merged as 299564cde5** (owner go in their session). No runtime change: nothing resolves the core yet. 063c onward comes to me after intake's Phase 1 close.
- **2026-12-11: #4100 (messaging 022 + F2 fix) merged as a8eaba0ae6; it goes into candidate 78.** Messaging's task 023 (removing ACS) waits until it's live and verified on dev; tell messaging when 78 is live. K4 is filed as #4114.
- **2026-12-11: candidate 78 pre-check.** Master since baff617c56 carries #3971 (rules-engine merge bbe36750c1), with rules commits that have no recorded uac-r2 review: 80d53944a0, a7c9c71d51 (UpdateField allow-list, held-change accept path), bbba24be7d, 9bccfd30a5, d64478f717. An Opus access review is running before I ask for the 78 build go.
- **2026-12-11: cleanup with the OWNER's go (this session).** Seven empty review folders removed (rmdir). C:/wtrv402 (a clean rules-402 review worktree; its commit is on remote) and C:/wtdep70-75 (candidate build worktrees; SHAs recorded above) removed through Remove-WorktreeSafe.ps1. Kept: C:/wtdep76 (rollback) and C:/wtdep77 (live).
- **2026-12-11: rules #3971 commits gated AFTER merge (rules-engine's miss).** 80d53944a0, a7c9c71d51, bbba24be7d, 9bccfd30a5 and d64478f717: an Opus access review found no F-class; ACCEPTED for candidate 78. The UpdateField list is closed and server-side (handler unregistered); the modes are config-only; there is no accept route; redelivery fails closed. BINDING preconditions for the accept endpoint, 405 and 413:
  - **K1:** caller Write on the target (fail closed), no contacts or external callers, Read on the Task, one answer for missing and mismatched, and an ArchTest pin on the caller.
  - **K3:** held-change values appear only when the target is a child of the Task's Action (or the Task is filed under the target's parent); a secure or Restricted target never gets values in the text.
  - **K2:** provenance not field-secured is accepted.
  - **K4:** any assignee goes through AssignedToDefaults.
- **2026-12-11: IP task 036 (family wizard preview, 0d8949a4a0..43f48ef062) ACCEPTED.** The read filter resolves the family as the caller; the commit is a 501 until 037. Binding for 037:
  - (b) one generic refusal for a walled duplicate, before any write;
  - Write on the family plus Create as the caller, and AppendTo on the matter;
  - approvers are enabled internal users with Read on the family, checked through the evaluator;
  - the server re-derives everything (no client-computed members); ownership through the resolver; no protected columns from the request;
  - an idempotency key; the Decision Record names the caller; must-fire tests; two passes.
- **2026-12-11: onboarding 015 step 3b agreed.** The Access, Owner, Creator and BFF-owned communication column sets move from ParentLineage to a shared Spaarke.Dataverse/Invariants/RecordColumnSets.cs, as their own PR. Conditions: identical members and comparer, a pinning snapshot test, immutable sets, no other literal copies, nothing else moves.
- **2026-12-11: correction for systemuser rights checks.** CheckGranteeNoAccessAsync is the contact form; it passes systemusers unchecked. For a systemuser (063f on-behalf-of, IP 037 approvers) use:
  - CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync (Read);
  - SecureShareNoAccessGuard.CheckRecordAndSecureParentsAsync on the governing roots (Walled or Unverifiable refuses);
  - enabled, plus the stricter NotificationRecipientAccess external rule.

  Prefer calling NotificationRecipientAccess.CheckAsync where it fits. A fault means status only or a refusal.
- **2026-12-11: IP 051 assignment probe PASSED on DEV** (owner go in IP's session; secure-team ownership on all four tables; rows deleted). **IP 037 job conditions (binding):**
  - a server-written run row before the member creates (audit anchor; the message carries only the key);
  - a closed write set: links among the run's rights plus the basis, the one Decision Record naming the caller, and run status;
  - the server re-derives; rights not on the run row are refused;
  - idempotent retries, Failed is visible to family readers, an admin re-drive;
  - must-fire tests; two passes on 037b.
- **2026-12-11: specialist asked for the next candidate to be plain master (the spike removed; 031 step 6).** Live-only commits are the specialist spike plus mcp-r2 849ad73a4c spike_return_file. Asked mcp-r2 whether theirs is still needed; put plain master vs live+master to the owner.
- **2026-12-11: IP 051 (0d8949a4a0..c691c84ae7): independent Opus review ACCEPTS the access control** (lockstep complete; secure ownership and container fail closed; the citation is safe). Fix before merge: F2 (a duplicate class or item number gives a raw 500 → 409 per key), K2 (the backfill skips the citation lookup), K4 (designnumbernorm writer-only), K5 (a secure-right test). Accepted: K1 (any preview checks the document as the caller), K3, K6. A scoped re-check of the fix commit is owed.
- **2026-12-11: IP 037b adds a creating-Action sprk_event per member to the pinned job write set; OK with conditions.**
  - A fixed server-built body (regarding, type, origin, run key); no sprk_assigned*, owner, access or landing columns.
  - Either #4107 lands first or a fixed-body writer is used; no unpinned ForSystem() caller.
  - The engine-origin rule is confirmed with rules-engine.
  - Ownership goes through the resolver, with must-fire tests.
  - rules.evaluate is submitted with ids only, for Completed runs only.
- **2026-12-11: IP 060 (sprk_iprenewal; 674922eb74) ACCEPTED** (lineage Never under the right and stamp; citations left out; the role Read pending evidence). Binding for 063: the design-item citation must be on the same right (server-checked) plus AppendTo; decidedby server-written and writer-only; the usual stamp, landing, fixed and ownership rules; probe evidence to me before the Read grant.
- **2026-12-11: IP 037b:** sprk_basedate (derived on the server from the member right) added to the creating Action's fixed body; rules-engine confirms its recorder reads only Action/regarding, type, basedate and owner.
- **2026-12-11: IP 037b condition 3 settled.** The creating Action carries sprk_source = 1 (System): not refused by EngineRoute (origin 5 only) and never treated as engine-stamped. Pinned by a test.
- **2026-12-11: OWNER chose plain master for candidate 78** (this session). Candidate 78 = master a8eaba0ae6 in C:/wtdep78p. It drops the specialist spike tools and mcp-r2's spike_return_file probe (owner's call; accelerator's gap-1 test loses the probe). Edge: only sprk_playbookrun.sprk_onbehalfofuser, live on DEV. The live+master build 49015be387 (C:/wtdep78) is superseded.
- **2026-12-11: rules 413 answers.**
  - **Q1:** (c) now (secure partitions "waiting", count only, nothing stored); later (b): child sprk_event items under the Task's source Action, resolver-owned, writer-only values, the simulation row with counts only; rollback follows the K1 rules. Not (a).
  - **Q2:** sprk_intentkey holding values is a K3 breach. For secure or Restricted targets, replace the values with a server-minted opaque token, not a plain hash (low-entropy values can be brute-forced); an HMAC needs an owner-provisioned secret. Must-fire test.
- **2026-12-11: plain-master candidate 78 ArchTests 3409/3409** (the spike FR-12 failure is gone with the spike).
- **2026-12-11: rules 404 held-change defect (K3 class, on master via #3971).** `UpdateFieldHandler.WriteFieldAsync` raises a held change with values in the key and description for any engine-event target, including secure and Restricted ones. Not reachable on DEV: the release's 16 UpdateFields target `asset.dates.expiry`, which is refused as `target_not_writable` before the hold (verified at a8eaba0ae6). Accepted as a known limit for 78. The fix (refuse + waiting; must-fire and must-not-fire tests; a DEV count of existing hfc rows) goes in the next candidate; the importer refuses event-date UpdateFields until then.
- **2026-12-11: IP 046 answers.**
  - Guards accepted if NFR-05 and no-Global still assert over the IP roles and the replacement scan has a must-fire.
  - The 022b SourceOnlyTables line goes in 046.
  - Open: does a Restricted family make its rights Restricted (round 84 floor)? File if not.
  - Linking: option (b), with a closed IP entity-set list, AppendTo at Read depth, and the owner's go for the live role run.
- **2026-12-11: rules confirmed for 78.** DEV has one release (14 UpdateFields, all `asset.dates.expiry`, none event-date); 0 `hfc:` rows on DEV. Until candidate 79, no event-date UpdateField is published (their written commitment); in 79 `ReleaseImporter` refuses one (`rules.release.held_change_unsafe`) together with the WriteFieldAsync fix.
- **2026-12-11: IP 060b.** The renewal's sprk_invoiceid (N:1) is a citation. For 063: Read + AppendTo on the invoice as the caller (generic not-found). Refuse linking to a secure, Restricted or walled invoice regardless of the renewal (K1 is not extended to finance). A secure renewal citing an ordinary invoice is allowed; reverse listings filter renewals as the caller. Must-fire and must-not-fire tests.
- **2026-12-11: IP 051 fixes ACCEPTED** (f36722c5c9 race: a post-create re-check deletes only its own row, fail closed, both racers refuse; 2fc3bd2865: F2 409 per alternate key, K2, K4, K5). FixedTableDeletes entry accepted with a fixed reason. The residual key-field interleave window is a known limit (integrity only); IP files it. Merge OK.
- **2026-12-11: consolidation #4124 (063f) pass 1 (Opus): FIX.** The core is sound (writer-only scope, fail-closed reader, composition per ruling, status grant stripped).
  - **F1:** an admin who is the status person gets less than an admin; fix by checking admin first.
  - **My ruling:** a stale "full" after losing Read is accepted K1 (results still read as the caller), but a No Access wall is a veto, so a Full read re-runs SecureShareNoAccessGuard for the person (3 s bound; else Status).
  - **Binding on 063g/064:** re-resolve when the document list changes; intake passes the request as Record (SubjectOf = request); the resolver is scoped, one scope per start, with an ArchTest.
  - **Accepted K2:** the 3 s budget makes large runs Status.
  - **To file:** the notification log label.
  - **Pass 2** after the fix commit.
- **2026-12-11: IP 060b (0263223eea) ACCEPTED** (the invoice is a citation in CitationLookups, with a must-fire test; lineage unchanged; RemoveLink). The narrowing pin becomes three tables after 051; the second merger applies it.
- **2026-12-11: IP 046 follow-up guards ACCEPTED.** AppendTo Global on reference tables is OK, plus Read Global so the role is self-contained; IP Admin keeps the superset.
  - **Defect (fix before the live grant):** an IP owner team in the root BU with Deep IP privileges reaches the Secure Record BU (NFR-05). The script must place it in the customer BU (never an ancestor of Secure Record) and a guard must assert it; IP reads DEV facts (count only) and re-runs the census; a move needs the owner's go.
  - **To file under my label:** "IP right does not take family Restricted floor", a prerequisite of IP 031.
- **2026-12-11: IP team DEV facts:** the team is in the root BU (Secure Record is under root); 1 member, an admin (no added exposure today); it owns no IP families. Filed #4128 (team BU placement) and #4129 (family Restricted floor, a prerequisite of 031). The fix commit and post-move census come to me before any role grant. 051 + 060b merged on the IP branch (54426dfc95).
- **2026-12-11: IP 046 placement fix 173665cff3 ACCEPTED** (customer-unit resolve, assertion before every team write, no role in root, self-contained roles). Add: refuse a team unit inside the Secure Record subtree too (Pester must-fire). Live: Verify, then ApplyRoles (owner go in IP's session), read back x3, census over all IP-role teams, evidence to me; a refused move means no grant.
- **2026-12-11: IP 037a (b1775f20a8) ACCEPTED** (DecisionRecordWriter wizard kind: shared owner path, idempotent per run, codes and ids only, empty call-site list). Condition: refused-member codes stored on the family-readable record never distinguish a hidden or walled duplicate (allow-list test). 037b answers confirmed: write when final from a server re-derivation; server runs only; share sync after both outcomes; no-person runs refused.
- **2026-12-11: #4124 pass 2 (Opus, e8b3536de5): logic SOUND** (the extraction is behaviour-identical; admin ordering; writers server-only; read check fails closed). FIX: F3, the real CheckNoAccessAsync body is untested (direct cases on the real evaluator plus an empty-targets store test); nit: GetService inside the try; stale texts. Accepted K: sequential 3 s checks vs the 5 s limit (500, fails closed). **Binding (a) extended for 063g/064:** one subject source (stored regarding and documents = Subject), OnBehalfOf and scope carried through PlaybookRunContext, a test through the real record builder. Scoped re-check owed.
- **2026-12-11: rules K3 fix 792f2fcd41 accepted in principle** (refuses held changes on secure, Restricted or undetermined targets via the shared helpers; the importer refuses event-date UpdateFields). Before the PR: (1) parent-derived Restricted (read the lineage parents' accesspermission; unreadable refuses); (2) fail closed when the Secure Record BU exists without its team, decided locally. Scoped re-check, then into candidate 79.
- **2026-12-11: consolidation #4124 (063f) ACCEPTED at 12d60a2b7e** after two Opus passes plus a scoped re-check (F1 admin-first, the read-time No Access veto, the real CheckNoAccessAsync tested, a shared 3 s budget). Merge under the owner's go in their session; the merge SHA goes into the next candidate. 063g comes to me.
- **2026-12-11: rules #4137 (K3 fix, a54c0fe3aa) ACCEPTED** (parent-derived Restricted one hop; fail closed when the Secure Record BU exists without its team). Merge under the owner's go in rules' session; the merge SHA goes into candidate 79.
- **2026-12-11: IP 037b run-binding approved** ((family, run id), not the person). Conditions: only server-known run ids (an engine run recorded for this family, or server-minted for the wizard); the completer passes every check fresh as itself (Write, Create, AppendTo, approvers now, the wall); completion only (server replay, no changes; Completed re-read, Failed re-driven); the result is filtered for the completer; the 037a change: the decider stays A, a writer-only completed-by B, idempotency without the person, a generic refusal; must-fire and must-not-fire tests.
- **2026-12-11: IP 037b engine run verify** (IEngineRunConfirmation.VerifyAsync, an app read after the caller's Write check, one generic NotKnown) accepted. Plus: the family membership is checked from the right's stamp; Intact is created and modified by the app; an ArchTest pins the callers; intentId is REQUIRED (an exact open Confirm intent); must-fire tests.
- **2026-12-11: candidate 78 (plain master a8eaba0ae6, C:/wtdep78p) VERIFIED.** Release build 0/0; ArchTests 3409/3409; unit tests 62695 passed / 156 failed in the full run, all >3 min TaskCanceled (machine starvation), and the re-run of the 86 failing classes passed 1363/0 (7 skipped). C:/wtdep78 (superseded) removed via Remove-WorktreeSafe. Known limit carried: the rules held-change K3 (fixed by #4137 in 79). Deploy go asked.
- **2026-12-11: rules 408 F1 interim** (commit 503, preview only) OK. Rules adds the Action right-regarding lock: fixed after create only for engine or creating Actions (source 1/5 + engine type, read from the stored row), regardingipfamily writer-only, on every update path, with must-fire and must-not-fire tests (user events re-file). Then 408 derives the right from the stored regarding. Both diffs come to me.
- **2026-12-11: rules 422 (held-change accept, 2407229c3a) pass 1 (Opus): ACCEPT, no F.** Required before pass 2: accept requires an INTACT H (created and modified by the app) against forged engine-looking Tasks (field-history integrity), and the endpoint is never registered before UpdateFieldHandler. Limit (b) is a 401 at the group (A9 Teams/SPA users can't accept); fix the stale doc comment.
- **2026-12-11: rules 408b lock rulings.** (1) The lock is keyed on the stored sprk_source in {1,5} alone, freezing both type columns too; fault refuses. (2) regardingipfamily stays a filing lookup, frozen with regardingipright on 1/5 rows. (3) A sibling of PrivateMessageWriteGuard with a census ArchTest (incl. Repair); WorkProductRecordPersister gets a shape-only refusal of the four columns, provided no producer sets them (grep in the notes). Two passes on the lock.
- **2026-12-11: #4124 merged as 5e3bd8dfea** (owner go in consolidation's session) and goes into candidate 79.
- **2026-12-11: rules 408/419 review fix (117b3c95d5, rules branch) ACCEPTED** (commit refused 503 until the stored-right source; preview facts read as the caller). Part B replaces the source via DI with the lock.
- **2026-12-11: candidate 78 (a8eaba0ae6) LIVE on dev** (owner go in this session). Deployed from C:/wtdep78p: package 44.7 MB, all 4 critical files match, health OK. Application started 17:51:15Z, .NET 10.0.16. Early gate (17:51–17:52): 0 5xx, 0 exceptions, 4 jobs ok, placement heartbeat ok. Full 30-minute gate owed (~18:21Z). Rollback 95f9c76302 (C:/wtdep77). LIVE notices sent; bff-performance's session no longer exists (dropped from the list).
- **2026-12-11: #4137 merged 7b3dfd29ba** (owner go in rules' session); #4123 (solution source only) merged ce25bdb14e. Candidate 79 = master at or after ce25bdb14e (includes #4124 5e3bd8dfea and #4137); the build go is asked after 78's gate.
- **2026-12-11: field-mapping merged #4127 (DI-045, dc331a1e43) and #4132 (DI-010 DecideOnlyAsync, 0354481006) to master without my gate.** They go into candidate 79 only after my review of the master diff (RecordCreationService.DecideOnlyAsync: no write; same refusals; not a new oracle). #4131 noted (decision-executor preflight looser; not access).
- **2026-12-11: candidate 78 GATE PASS** (17:51:15Z–18:22Z, one role instance, no restart).
  - **Requests:** 48 requests, 0 5xx; the 401s are anonymous `GET /` probes.
  - **Jobs:** 20 kinds ran. assigned-access-reconciliation 6/6 and secure-record-isolation-census 2/2 "failed", the same as every earlier gate (the census reports the known principals b8da… and bc067eb1 plus child tables). secure-child-share-reconciliation failed 1/16, at 18:07:20 after a SocketException at 18:07:13; it recovered on the next run.
  - **Exceptions:** 3 transients (one TaskCanceled, one Socket, one Redis lease-renew), all recovered.
  - **Heartbeats** OK; AAD OK; no dependency failures.
- **2026-12-11: rules 422 pass 2 (f0ca97708a..3ef780f548, Opus): FIX, wording only.** F4: INTACT checks only the last writer, so an app-only re-file/restamp re-launders a person-edited H; bounded by target Write + key target = route + allow-list + stale check (no added rights; false provenance only). Reword 3 comments; K1 with trigger (field security on engine columns / Q-305-2 / 413c opaque token or HMAC) which must land BEFORE the route is mapped anywhere. K2 distinct post-filter code (decide before mapping); K4 wording; K3 stale ADR-032 row. Merge to the rules branch after my scoped check of the wording commit.
- **2026-12-11: field-mapping #4127 + #4132 gate review (Opus, master 1e77eb8a03): OK to deploy in 79.** No F. K1 (fix asked of field-mapping): a resumed budget-inquiry send re-checks Read but not AppendTo/Create; minimal fix = CheckCallerMayAppendToAsync on resume, refuse uniformly, offer Record without sending. K2 doc nit (temporary bucket = 429 + any 5xx/408). K3 pre-existing: UpdateRelatedButton PCF broken (no targetEntity, no token, wrong response fields); field-mapping to file it. Verified: resent ids re-confirmed as the caller each round; notAttemptedChildIds only readable confirmed ids; DecideOnlyAsync write-free, same refusals, no oracle.
- **2026-12-11: rules 422 wording fix 1984d1e836 ACCEPTED** (scoped check). Post-filter refusals = one 409 rules.field.held_change_not_acceptable, fixed body; route unmapped until the K1 token/HMAC. 422 closed for the gate; rules may merge to its branch.
- **2026-12-11: candidate 79 re-cut at master b2414faad9** (adds #4112 word-add-in 161; only server change since 1e77eb8a03 is OfficeService, no new columns). Earlier cut 1e77eb8a03: Release 0/0, ArchTests 3409/3409; unit run stopped for the re-cut. Contents vs live 78: #4124, #4137, #4127, #4132, #4112, #4123 (files).
- **2026-12-11: rules 413a-2 change-set owner RULING:** every sprk_rulesimulation change set (person- or job-started) and its report Stored File is owned by the customer's restricted-content owner team (no members, customer top BU, rounds 131/136). The business unit comes from the BFF app user's own BU, walked up server-side; fail closed, no fallback. One new resolver question modelled on ForOfficialRulesRelease (private flag, one factory, no parent and no caller, callers pinned to ChangeSetStore). No role grants BU/Deep/Global Read on the table. The read route trims report ids to the reader's readable rows; secure stays count-only. Two passes on the resolver diff. Rejected: (a) changes D6; (b) a new team in every env; (c) the root holds product data only.
- **2026-12-11: consolidation #4148 (task 050) pass 1 (Opus, 51de793ea2): FIX, test only.** F3: the #1533 TotalCount assertion cannot fail (the double sets TotalResults = rows.Count, the test runs scope=all); needs a scope=entity test with an inflated index total. K1 PARTIAL_RESULTS weak existence note (tenant size; same as REST/MCP); K2 scope=all timing (shared); K3 declared narrowing fails safe. Production sound: one way out, caller identity from the token, host Read first, uniform ENTITY_ACCESS_DENIED, withheld = empty. Pass 2 on the fix head.
- **2026-12-11: rules 413a-2 registration (0dda0f0c87) ACCEPTED** (whole sprk_rulesimulation writer-only; secure partitions store nothing). Condition: ChangeSetStore currently owns the row and report file by the requester (ForRow with callerSystemUserId, CreateForAppAsync with requestedBy); 413a-2b must replace both with ForRulesChangeSet before any 413a code reaches master.
- **2026-12-11: field-mapping #4152 (53a8b952a9, K1 resume AppendTo) ACCEPTED** (scoped). Resume asks WhoAmI + AppendTo on matter and landed service request as the caller; fault fails closed; fixed resume message. Known limit: a Dataverse error on AppendTo reads as a refusal, not 503. Goes into candidate 80. K3 filed #4147.
- **2026-12-11: IP 037b browser run id RULING: option (b), the protected run token** (Data Protection, own purpose, time-limited ~1h; payload run/family/basis/action/inputs hash, no person). Conditions: the token is a handle, never authorization; the preview issues it only after its checks; the commit runs the full gate fresh before unprotecting; the inputs hash is re-derived server-side; one generic refusal, indistinguishable from the gate's; never logged; replay by B = completion only, B-filtered, decider stays A. Option (a) rejected (a timed-out commit strands the user).
- **2026-12-11: IP 037b1 pass 1 (Opus, b7fa7ecc2f+89a9722c9f): FIX.** F4-1: basis right not checked to belong to the run's family; the citation bypasses secure-if-any, so a walled right's id/name lands on an ordinary family's run (fix: app read of the right's family, refuse, nothing written). b2 binding: K1 token/engine-verified ids only + one generic refusal; K2 Existing row never shown to B (rebuild as B; request-derived inputs hash); K3 server-set status, run from FindAsync, completer only at Completed and only when it isn't the starter, a stalled Completing can be retried. K4 Read Deep exposure under #4128. Pass 2 = b1+b2.
- **2026-12-11: consolidation #4148 (task 050) ACCEPTED** at 8ee85deb98 after pass 2 (Opus, no F). K1: no Restricted fixture on the discovery path (production applies the veto through the real narrowing; optional test). K2: the citation ChunkId is now a document id (harmless; document it). Merge on the owner's go in consolidation's session; then into the candidate after 79.
- **2026-12-11: rules 409a quick close pass 1 (Opus, 513405cbe5): FIX.** F1: the sibling set is bounded only by person-editable markers (blockid not tied to the target's source Action), so it gives an existence signal and lets one person block another's close; bound it by createdby + source Action, refuse a forged target blockid, cap it, count only the bounded set. F2: faults give a 500 and bulk aborts after partial writes; map them to 503 per item and refuse dates before 1900. K1 residual signal acceptable after F1; K2 marker-blank 422; K3 user-level Write blocks cascades (document it); K4 deleted sibling → 409. Behind the 503 in production. Scoped check + pass 2 owed.
- **2026-12-11: word-add-in 162 (#4105) plan ACCEPTED with changes.** (1) A caller without Read on a matching secure canonical = no canonical: an independent document, never linked, no OFFICE_014 (no existence answer); the post-upload detector links only to canonicals the caller can Read (fix it if it doesn't). OFFICE_014 only for a caller with Read whose save would leave the secure container. (2) Permanent delete (driveItem permanentDelete, verified on SPE DEV) for the fallback and the V-fix 3 deletion of the request's own upload; else recycle-bin purge + alert. (3) Must-fire tests. (ii) Compose create-on-save copy link → issue for the Compose owner. Two passes on the code.
- **2026-12-11: 162 clarification:** owner option (a) stands. A caller with Read + a verifiable secure container → the copy goes into the canonical's secure container, Secure-owned, 202. OFFICE_014 only when it can't be verified (my must-fire 1 was misstated). permanentDelete verification waits for the owner's go in word-add-in's session.
- **2026-12-11: intake #4120 (b5c06972fc) review (Opus): OK, no F.** Ruling on K1: a withheld CONTEXT line (no clause) is dropped, not withheld with its bare id; clause lines keep the D-142 shape. Fix + read-time test (K3) before candidate 80. K2 (external narrowing in WitnessesTheCallerReadsAsync) to be filed; K4 (no retry of a failed fill) file or accept; K5 trusted queue payload accepted.
- **2026-12-11: 162 test amendment OK** (the copy test moved to the option-(a) world with a secure claimant; the old misplacement world kept as a must-fire OFFICE_014). Hash-glitch rule OK: the pre-upload step accepted, the post-upload read finds none → keep the secure container and the Secure owner, no link, log + test.
- **2026-12-11: rules 408b part A pass 1 (Opus, 89354d0985): FIX.** F1-a: a missing row returns a retryable 503 (and an id oracle); give it a non-retryable not-found code. F1-b: the chat tool's lock message names the wrong cause. F3: the RefileEventAsync change has no test, the note is wrong, and 503 isn't listed in ProducesProblem. **Ruling (K4): part B anchors ONLY on IsEngineStamped rows (origin 5 + writer-only stamps), never origin 1**, because any person can create origin 1; file an issue on making origin 1 writer-only. K5 the column-name oracle is accepted (precedent). K6 at the IP merge: the family is derived from the right, and Repair's lock asks over the mapped columns only. K7 the census blind spots are noted. Pass 2 owed.
- **2026-12-11: consolidation #4148 merged 83557829bd; #4145 (066) merged 9d06740afc.** #4145 scoped check: deletes the legacy app-only node fallback in AppOnlyAnalysisService (970 lines removed, no new surface); tightening only, OK for 80.
- **2026-12-11: IP 037b1 F4-1 fix (5f30fd4794) ACCEPTED** (scoped). b2a (842e8a8b19) pass 1 running. Rulings: (a) contact approvers (and teams, unless the design names them) are REFUSED in R1 with the same per-member code; (b) no caller Create on sprk_event (job writes the fixed-body Action app-only); every lookup the Action carries must be covered by a gate check (family Write, basis AppendTo, matter AppendTo).
- **2026-12-11: IP 037b2a pass 1 (Opus, 842e8a8b19): FIX.** Core sound (gate first, one 403 = route filter's, unique purpose, 1h token, no logging). F1 re-preview keeps old run id when inputs change → stuck commit; keep only on equal hash. F4 engine path ignores basis/action → bind them. F3 test gaps (keep-guard, hash drift fields, AppendTo-without-Read basis, raw GUID as token, no-token-in-logs). K1 pin TryRead/Issue/FindAsync/StartAsync + VerifyAsync implementers; K2 doc fix; K3 hash/subject from one server re-composition; K4 redact PrintMembers; K5 contacts/teams refused; K6 expiresOn suggestion; K7 confirm reference tables readable by all internal users. Scoped check + pass 2 owed.
- **2026-12-11: intake #4162 (c387e75249) K1/K3 fix ACCEPTED** (scoped): a context line (witness-table ref, no clause) the reader can't see is dropped; clause lines keep D-142; billing lines untouched; fault fails closed. 5 test edits (clause added) OK. To confirm: the producer always writes text on context lines (otherwise drop regardless of HasDetail). For candidate 80 after the owner's merge go.
- **2026-12-11: rules 409a fix (09f3fed5b1) scoped check clean; pass 2 queued** (it will test whether the creator bound is real: app-created person rows share createdby, so sourceaction/blockid/memberkey must be writer-only). 413a-2b (68762758b9) pass 1 running. Precondition noted: sprk_rulesimulation in SpaarkeMaster + DEV before 413a merges.
- **2026-12-11: rules 418 pass 1 (Opus, b0e40afb02): FIX.** Marker, domain filter, cache, executor tighten-only and handler are sound. F4 role depth: the notes hand task 700 Organization Read on sprk_rulesimulation, which conflicts with D6 → OWNER QUESTION (recommend Basic; report read via app-only + marker + trim). F4 generic writers reach sprk_rulesimulation/sprk_policy/sprk_policyversion (CreatedOnlyByItsWriter + refuse DK columns). F1 concurrent apply undo wipes the winner's stamps (move pointer first). F1 cycle CreateEvent override ignored. F4-low report route marker. F1-low 500→409. F3 stale created-on test. K1–K8 filed/answered. Scoped check + pass 2 owed.
- **2026-12-11: rules 407 design rulings.** P2: recipients are trimmed through `NotificationRecipientAccess.CheckAsync`, asked fresh at delivery; anything but Allowed drops the recipient (fails closed); no team resolution in R1. P5: a draft is person-owned only via the resolver's as-if-recipient answer (`ForRow(sprk_communication, target, caller: recipient)`), so a secure family gets the secure team; P2 is re-checked at create; template merges only a closed list of the target's own non-secured columns; no send path; no outward addressing; writer-only stamps; the new kind's caller pinned in an ArchTest. Code gets two passes.
- **2026-12-11: bff-performance #4166 (90b5317a5e) ACCEPTED** (scoped): sender checks now run before the attachment download; a pure reorder. File: a sender-account read fault skips the daily limit (fails open, pre-existing). bff-performance-r1 (new id local_e7d45967) added to the notices from candidate 80.
- **2026-12-11: rules 409a:** creator bound backed by writer-only sourceaction/blockid/memberkey (EngineEventColumns.cs:80-86, RecordTableRules.cs:313) — pass 2 to verify.
- **2026-12-11: IP DEV role placement (#4128) evidence accepted** (owner team in customer BU 'Spaarke Business Unit 1', not root/default/Secure; IP User held by that team only; -Verify clean x3). #4128 closes after a read-only -Verify on other environments with IP schema (or none exist + provisioning calls -ApplyRoles, cited).
- **2026-12-11: word-add-in 162 Change 2 (permanentDelete) OK with conditions:** ids only from this request's own upload; an app re-check right before the call that nothing references the item; container guard kept; any failure falls back to recycle-bin delete + alert; ArchTest pins callers; must-fire tests; live DEV check post-deploy with the owner's go. Purge-by-recycle-bin refused (risk of purging another user's file).
- **2026-12-11: rules 413a-2b pass 1 (Opus, 68762758b9): FIX.** Owner logic sound (no requester path, fail closed, row+report same team, generic file route refuses the report). F4 precondition wrong: the table is already in SpaarkeMaster source, but released 1.3.8.0 predates it, so the control plane's embedded role config would fail H7c/H13 on 1.3.8 stamps (ACME) → precondition = released+imported SpaarkeMaster on every H7c stamp before a control-plane deploy; DEV Set-CustomerOwnerTeams -Apply/-Verify before the 413a-4 BFF; provisioning-r1 told. F4 418 conflict (role Basic + ship in SpaarkeMaster/Roles). F3 depth guard misses string arrays. F3 3 untested refusals + 5 file-side. K1 (require the app user) to do; K2–K7 recorded; read-route requirements sent. Pass 2 owed.
- **2026-12-11: #4168 filed (rules): sprk_notificationoutbox is creatable by any Core User through the chat create tool** (unregistered table + PerUserTables run-as-user POST + role Create Deep). Fix branch fix/notificationoutbox-writer-only: CreatedOnlyByItsWriter, drop PerUserTables, remove Create/Write from Core User if no client needs them (role via a SpaarkeMaster release; check 1.3.9.0). Read-only DEV count of person-created rows; tests. Inline review owed.
- **2026-12-11: candidate 79 (b2414faad9) VERIFIED.** Release build: 0 warnings, 0 errors. ArchTests 3409/3409. Unit: 62795 passed / 282 failed in the full run (all 3–5 min starvation); re-run of 149 classes → 3 failed (slow); re-run of those 3 classes → 65/65 passed. Rollback a8eaba0ae6. Awaiting the owner's deploy go.
- **2026-12-11: #4168 DEV census (read-only, rules):** 481 outbox rows; 2 were created by one person on 2026-07-23 (kind suggestion, undelivered); 1 is self-addressed, 1 is addressed to another user. Likely a spine development test; identities kept out of issues and commits. Removal needs the owner's go. 408b fix 3fc66ddf3b: scoped look OK (missing row → its own not-found code); pass 2 running.
- **2026-12-11: rules 409a pass 2 (Opus, 09f3fed5b1): FIX (small).** All pass-1 findings closed; writer-only bound confirmed at every cited line. F1: a retried close can record the completion Action under a different base date (use the stored date; 409 on a mismatch). K2: no fallback to the regarding event (422 no_source_action). K1/K3/K4 recorded. The scoped check closes 409a.
- **2026-12-11: IP 037b2a fixes (a96c5697c9) scoped:** F1, F3, K1–K7 and the nit ACCEPTED (sealed InputsHash, redaction, contact/team approvers refused, reference reads as app). F4 half: the basis is bound and no client action-event id is needed, but the engine path must also bind the wizard action code — Known carries the intent's proposed action (engine-derived), compared to request.Action, with a must-fire test. Then pass 2 on b1+b2a.
- **2026-12-11: rules 408b part A ACCEPTED (pass 2, Opus, 3fc66ddf3b).** Pass-1 F1-a/F1-b/F3 closed; faults stay 503; census 5+13 holds. K-1 Optimistic DataverseUpdateHandler oracle (unused path; fix or file); K-2 app-read blind spot (fails closed); K-3 note refresh + part-B anchor line. Merge on the owner's go in their session.
- **2026-12-11: rules 413a-3 pass 1 (Opus, 75dfab647c): FIX.** Compute is sound. F1-1 apply/rollback don't re-check movability (RequireOpenWork in the writer). F1-2 a Task that turned secure/Restricted after compute is written (HeldSecureAsync + key re-check before write). F1-3 rollback restamps rows superseded by a later run (expect sprk_runid). F1-4 rollback leaves held changes open. F4-1 secure Tasks in the stored ErrorCount. F3-1 the test world ignores ColumnSet. K1–K4 (trust only LoadAsync output; run state machine; Restricted under a secure root miscounted; route/job requirements). Pass 2 owed.
- **2026-12-11: IP 037b2a F4 fix (8e00ded317) ACCEPTED** (scoped): Known.WizardAction is engine-derived, ordinal compare, binds on a first bind. Pass 2 on b1+b2a queued.
- **2026-12-11: word-add-in 162 rulings.** K1 = option (b): every create with no target resolves the caller (token exchange) BEFORE any hash lookup; a failure refuses (retryable) whether or not the bytes match — no existence oracle, and closes the app-only save for callers with no Dataverse user. K2: a canonical known to be non-secure with undecided caller rights → save UNLINKED in the default container (logged); undecided secure status → refuse; no Read → unlinked. Tests for each.
- **2026-12-11: IP 037b b1+b2a pass 2 (Opus, through 8e00ded317): FIX (small).** Rulings 1–6 and 8–10 hold. F4-a: the completer is stamped at any status and blocks retries (contradicts b1 K3; the test pins the wrong behaviour). F3-a: engine run/family/intent comparisons untested. F3-b: the probe double ignores the record id. K3 redact the request/preview tokens now. K1 pin UpdateProgressAsync / re-read inside. K2 (with 406) run id from (run, intent) + bind the proposal. K4 BoundRun type. K5 catalogue over-read accepted. K7 sprk_ipwizardrun Deep Read → Basic or writer-only (#4128). b2b 10-item list sent. A scoped check closes it.
- **2026-12-12: IP/rules 406 K2 ruling: the stricter form approved.** Known returns an engine-derived v5 id of (engine run, intent); the proposal is read app-only from a STORED engine-written intent (writer-only/IsEngineStamped — show the file:line, otherwise registering it is a precondition for 406). On the engine path the client sends only runId/familyId/intentId; client members get a 400 shape refusal. Approvers come from the proposal if it carries them, otherwise from the client with the usual gate check. The server composes the members like the preview; any validation failure or empty proposal gets the generic refusal. Must-fire tests listed. IP K7: sprk_ipwizardrun becomes writer-only + BFF-read (no IP-role Read).
- **2026-12-12: 406 condition 2 MET:** the proposal lives in sprk_processingjob.sprk_result (CreatedOnlyByItsWriter, RecordTableRules.cs:568-573; shipped roles Read only); 406 answers Known only when RunRecorder.IntegrityOf (created and modified by the app user) and PlanHash pass. Known limit: a Dataverse admin acting directly or impersonating the app user (same as all engine rows).
- **2026-12-12: #4168 fix (ea21258b6d code, 06850ce1d2 role) rulings:** the census exception (PerUserWriterOnlyCreators, triple condition + controls) is accepted. Role: remove Delete/Share; lower Read from Deep to Basic, or remove it if unused; remove Append/AppendTo unless a lookup needs them; grep the clients first. Existing environments: provisioning (stage-and-upgrade or Set-FeatureRolePrivileges -Remove + expectations). Two passes on the final diff.
- **2026-12-12: rules 413a-2b pass 2 (Opus, dcd239cafb): FIX (two one-liners).** All pass-1 findings closed. F4 IsApplicationUserRow must require applicationid (accessmode 4 alone admits SYSTEM/INTEGRATION/non-interactive humans); flip the test to must-fire. F4 text docs/data-model/INDEX.md:55. K3 depth guard parent-depth gaps; K4 418 marker satisfiable via the team role → require a direct grant or its own privilege; K5 enum not pinned. A scoped check accepts it.
- **2026-12-12: rules 418 fix rulings (pass-1 fixes c93511e964).** A: column-level writer-only on sprk_policy/sprk_policyversion accepted (admin roles' native Write stays: admin trust). Conditions: refuse generic delete of both tables; the writer-only set covers state/status, the in-force pointer + InForceFrom, version number, policy lookup and the Mandatory flag; K: native admin writes (a field-security profile is an optional follow-up). B: K8 met by RulesChangeSetTableSet if every generic read path refuses sprk_rulesimulation (file:line in notes). Pass 2 runs on the head after K4 + A1–A2.
- **2026-12-12: rules 409a ACCEPTED** (scoped check of 22696fad26..d8380907d6): a repeat close uses the stored date (completeddate or writer-only provenance closedOn), an unreadable date is refused, a mismatch gets 409; sprk_sourceaction only (422 no_source_action), regarding fallback removed in both places. K: on Completed, sprk_completeddate isn't writer-only (same reach as the first close; optional: use provenance for every outcome). Nit: unused regarding column. Merge on the owner's go in their session.
- **2026-12-12: rules 413a-2b ACCEPTED** (scoped check of dcd239cafb..97a76e5f34): applicationid only, must-fire for access mode 4 with no application id, INDEX.md fixed. Merge conditions: the owner's go in their session, after 1.3.9.0 is published and imported on every H7c stamp; DEV Set-CustomerOwnerTeams -Apply/-Verify before the 413a-4 BFF; no rollback below 1.3.9.0.
- **2026-12-12: SpaarkeMaster 1.3.9.0 (#4173, f839630f9e) roles/FLS review (Opus): FIX, one note step.** Role delta: removals only (Basic and Core lose 4 AI chat and playbook-run reads; Office Add In User loses 6 on ProcessingJob, keeps Read); no additions or depth changes; FLS additions only; expectations file exact; NFR-05 holds. F2: the release note's per-stamp steps lack a post-import `Set-AccessMarkerFieldSecurity.ps1 -Verify` (H6 overwrites unmanaged customizations; sprk_accesspermission/isinternalonly/privacystate ship unsecured) → add step 6 + template. K2: H7b doesn't verify the new Rules Engine profiles' membership. K3: engine stamp columns on sprk_event are natively writable → ruling to rules: closure/block/recalc bind cross-record refs to the app-user-created intent key + stored plan before go-live outside DEV; FLS on non-key stamps in the next SpaarkeMaster. K1 = #4168.
- **2026-12-12: #4173 SpaarkeMaster 1.3.9.0 ACCEPTED** (scoped check of f839630f9e..c68b76f0fc): post-import AccessMarker -Verify step in the 1.3.9.0 row + generic §3 step 8. Merge: the owner's go in provisioning's session, all checks green; stage-and-upgrade + -Verify per stamp. K2 H7b profile membership is a provisioning follow-up issue.
- **2026-12-12:** #4173 K2 + K3 provisioning side filed as #4174 (ISS-084, provisioning-r1).
- **2026-12-12: #4168 pass 1 (Opus, d42108e949): code ACCEPT; role FIX.** Every BFF path refuses the table before Dataverse; producers server-scoped; pending/dismiss scoped to the caller oid with the same 404. My earlier "remove Read too" is REVERSED: OutboxService sets ownerid = recipient, and an owner must hold Read on the table, so Core User keeps prvReadsprk_notificationoutbox at Basic (own notices only); everything else removed. K2 MustNotHoldRule (writes + Read above Basic). K3 two seam tests aren't must-fire. K1 provisioning removals gap (6 removed + Read Deep→Basic) + version + expectations; 06850ce1d2's -Remove claim is wrong until then. Pass 2 owed.
- **2026-12-12: IP 037b b1+b2a CLOSED** (scoped check of a4281c3b84). Secure Record Owners team Read on sprk_ipwizardrun accepted (an owner must hold Read). Gap: a non-secure run's owning team needs Read Basic on sprk_ipwizardrun through the role it holds (members already read the same family data); refusal probe for both owners before deploy.
- **2026-12-12: IP ownership ruling.** No SpaarkeMaster role holds any sprk_ip* privilege, so the default team (Spaarke Basic User) can't own IP rows (an owner must hold Read). (a) Read on Basic User is rejected. (c) refined: every non-secure IP row (family, right, the rest of the set, wizard runs) is owned by a MEMBERLESS IP owner team in the record-first business unit, holding an IP owner role with Read Basic on the IP tables only. Walled families go to Secure Record Owners. A new resolver branch fails closed (no default-team fallback), pinned callers, census. Provisioning via Set-CustomerOwnerTeams/H7c -Verify. A DEV refusal probe for each owner before 047/037b deploy (owner go). K7 holds: no native run reads. Two passes.
- **2026-12-12:** #4173 refresh: master merged in, with a widened stop trigger (roles, role config, FLS profiles, IsSecured, expectations, guard tests). Scoped check owed on the new head. Shipping the access-marker lock in the package is filed as #4175 (ISS-085); uac-r2 reviews it.
- **2026-12-12: #4168 pass 2 (Opus, 96deb04315): ACCEPT.** Core User keeps only Read Basic (the owner check); the guard is genuine. Before the PR: K2 assert the expectations files carry Read=Basic. K1 file and report: live DEV/ACME keep Core User Read Deep after -Remove (colleagues' notice snippets in the BU subtree; narrower than today); lower per environment (ebilling RemovePrivilegeRole+AddPrivilegesRole pattern) at the owner's go. K3 gap release follows the merge order with #4173. K4 producers target Core User holders only (confirm). Merge on the owner's go in rules-engine's session.
- **2026-12-12: 413a-3 fix-round rulings.** F1-4: rollback can't cancel held changes (no cancel path; accept has no caller), so it becomes an accept-path precondition (refuse when the change set is rolled back, or the value or stamp moved). Rollback lists the open held-change ids; an ArchTest pins AcceptHeldChangeService's callers; a binding 413a-4/405 requirement. K3 (stamps natively writable): option (c) accepted (Actions may be person-recorded): the Task is app-created and its intent key equals the CreateTask key derived from (sourceaction, memberkey); plus, if cheap, the intent appears in the stored, integrity-checked plan of the Action's run. (a) app-created Action is not required. K: the intent key is unsecured; engine Tasks are exposed until the stamp FLS release.
- **2026-12-12: #4168 K1 filed as #4176** (provisioning): live DEV/ACME Core User Read Deep → Basic per environment at the owner's go. To report to the owner.
- **2026-12-12: #4168 K2 ACCEPTED** (scoped check of 4a27983344..6fb863adea); PR may open; merge on the owner's go. Re-raise the gap against 1.3.9.0 in the same commit as #4173 landing. **#4177** (pre-existing: recipients without Core User lose notices silently): a separate follow-up PR granting outbox Read Basic to each receiving person role (externals only if the fan-out intends it); the guard becomes 'no person role above Basic, no writes'; team owner refused and owner-Read failures coded and metered.
- **2026-12-12: 1.3.9.0 release-window HOLD** (provisioning-r1): no merge touching SpaarkeMaster/**, Roles XML or config/*role*.json from #4173's merge until the 1.3.9.0 publish is confirmed done. Covers #4178/#4168 (the owner put it in the next release), 413a-2b, 418, #4177, IP 037b/047. Rules and IP told.
- **2026-12-12: owner decisions relayed by rules-engine (given in their session):** (1) Docketing administrator role Read on sprk_rulesimulation = ORGANIZATION. Conditions: a named census allowance for that one role and privilege; no Org Read on storedfile or other report tables; named users only, never a team; the marker is a direct grant (413a-2b K4); stored counts exclude secure items (F4-1 required). (2) #4168 rides the release after 1.3.9.0. #4178 stays HELD until the 1.3.9.0 publish window closes, despite the owner's merge-once-green go (merging earlier would ship it in 1.3.9.0).
- **2026-12-12: owner decision (relayed by rules-engine):** the 2 expired person-created DEV outbox rows are LEFT (no delete). Owner question 3 closed.
- **2026-12-12: IP owner-refusal probe (DEV, the owner's go in IP's session, artifacts deleted):** Dataverse refuses an owner without Read (0x80040299) for the default team and for a team with no role; a team with IP User and Secure Record Owners are allowed (ipfamily, ipright). Ruling confirmed; task 038 builds the memberless IP owner team. Re-probe with the real Read-Basic owner role and add sprk_ipwizardrun.
- **2026-12-12: 418 rulings (4d7bbb58d7).** K4 direct-grant marker done. A.2 in-force columns incl. state/status. A.1 approved: the delete refusal reads its own flag + 'update-refused ⇒ delete-refused' invariant. Org depth (a)/(b)/(c) are hard acceptance criteria of task 700. K8: QueryDataverseNodeExecutor runs configured FetchXML app-only with no table check; uac-r2 is mapping its reach (who can author and run) before ruling and filing; not in 418.
- **2026-12-12: #4178 native-create fix (0752c7d6b7) ACCEPTED** (scoped): native-create-surfaces entry + Assign hidden on 3 ribbons; UI only. Merge held by the release window.
- **2026-12-12: QueryDataverse node identity → #4179 (uac-r2 fixes).** The node's stored FetchXML runs as the service identity with no table limit or trimming; authors need the AI Analysis Admin role, results go to shared/public runners. Decision (wrap-up rule: a significant real-path boundary gap): uac-r2 fixes it on branch fix/query-dataverse-node-caller-identity (C:/wtqdv): impersonated as the run's user, the context user only, fail closed. Opus implementer, then two passes. Private detail in the private-* memory file.
- **2026-12-12: IP 038 design answers (989252ba3a, pass 1 queued).** Q1: the top customer unit owns IP rows (accepted; -Verify warns with the count of IP User holders homed below it). Q2: ipinventor stays out of the Secure Record Owners role (never secure). Q3: refuse anything not Owned. Q4 relayed to provisioning (H7c on environments missing IP tables). Q5: a root-unit operator can't create IP rows, a known limit like restricted content. Verify-only Set-IpPartySchema deviation accepted.
- **2026-12-12: IP 038 Q4 (provisioning):** H7c fails on an environment missing a declared table, and no skip rule is wanted (agreed: it would hide typos). Order: IP tables ship in SpaarkeMaster (the release after 1.3.9.0 at the earliest), imported on every H7c stamp, then a control plane with ip-owner-role.json; no rollback below it. Needs the embedded resource + CustomerOwnerRoleSet constant + H7c bump (provisioning reviews). So IP non-secure creates can't go live on a stamp before that.
- **2026-12-12: rules 413a-3 pass 2 (Opus, 31d0a8b402): FIX.** F1 IsAppCreated admits person rows the BFF creates app-only (quick-create, chat, child POST) → also require sprk_createdbyperson null (field-secured); same in 409a EngineTaskOrigin. F1 claim order (open-work before the key/NotEngineTask checks). F3 F1-4 pin evadable (map AcceptHeldChange elsewhere, or the marker). F4 OpenHeldChangeIds and HeldSecureWaiting ids leak secure items (K3-filter; 413a-4 binding: report file only). K1 re-check secure on Conflict retry and per Action; K2 creator filter in the query. A scoped check closes it.
- **2026-12-12: OWNER GO in this session ("Yes") to deploy candidate 79 (b2414faad9) to the dev BFF.** BEFORE notices sent; deploy started from C:/wtdep79 (log scratchpad/deploy79.log).
- **2026-12-12: IP 037b2b pass 1 (Opus, ba00b7ac06..4a44456647): FIX.** F4: the run key (filingbatchid + wizardmemberkey) is writable, so another user's right can be adopted as a member; require family + parent/office/filingtype (+createdbyperson) on a run-key match, and writer-only columns as defence in depth. F2: a silent re-read failure leaves the run row permanently missing an id. F3: no real-pipeline seam test; no StartAsync hash must-fire. K1: walled-duplicate oracle against the preview ACCEPTED as residual (fix the comments). K3: number conflict → Faulted. K4: cross-run duplicates recorded. Pass 2 on the whole slice.
- **2026-12-12: #4173 refreshed head 0c8373a242 ACCEPTED (scoped).** No roles, role-config, FLS, expectations or guard changes since c68b76f0fc; no IsSecured changes vs master; post-merge commits are bundles + History only.
- **2026-12-12: 409a follow-up ae911daed8 ACCEPTED (scoped):** the lone close is bound to the release's BlockMembership (fails closed) after the origin check; createdbyperson is required empty. Design approved: lone CycleSchedule members check close mode (Decision → 422 decision_required) and mandatory (Completed only), from the release at the Task's version; no answer fails closed.
- **2026-12-12: candidate 79 LIVE on dev** (b2414faad9; t0 01:21:25Z, Application started 01:45:36Z; 44.72 MB; 4/4 hashes; health passed). The gate is due ~02:16Z. Rollback = 78 a8eaba0ae6.
- **2026-12-12: rules 418 pass 2 (Opus, b05ad65567): FIX.**
  - **F4-1:** make `sprk_authoredby` on policyversion writer-only.
  - **K-3:** the direct-grant check must require Organization depth.
  - **K-5:** complete the stamps when the pointer has moved.
  - **Rulings:** ruling B covers the app-only paths; the chat reads run OBO, which is the owner's Organization choice, protected by (e). K-2 is for 701's smoke (a user with neither admin role). K-4 is binding on 700: a per-privilege direct-only census exception, not the role allow-list.
- **2026-12-12: #4179 fix 5a7572694b** (C:/wtqdv, local). The node runs impersonated as the context systemuser via the existing impersonated query; fails closed (no_run_user / identity_refused / query_failed); fallback removed; IL guard added. Follow-up asked: keep the old value shapes (dates, multi-select etc.), and have the scheduler count no-access users as skipped. Then two passes, then the PR.
- **2026-12-12: PR #4181 (messaging-r4 ACS removal, 99e90eced1): access gate ACCEPTED (scoped).** The anonymous ACS Event Grid route is deleted (ledger too); the reconciler was an ACS projection only; the direct-message sender comes only from the stamped lookup (fails closed); not under the release-window hold. Rides the candidate after its merge.
- **2026-12-12: rules 418 f9ed9bb1e0 and 413a-3 f58beece1e ACCEPTED (scoped checks of the pass-2 fixes).** Access review of both is complete; merges under the release-window hold plus the owner's go. One confirmation asked: 418 v1 is never left with stamps owed.
- **2026-12-12: 409a close-mode 5c66134a4a ACCEPTED (scoped);** reusing the block codes at 400 is accepted. 409a's access review is complete (merge under the hold + the owner's go).
- **2026-12-12: IP 038 design pass 1 (Opus, 0a8322bbe3): FIX.** F1: the team only in the top unit that holds Spaarke IP Users (other units refuse); the Q1 warning also counts direct IP Administrator holders. F4: state the consequences for non-IP default-team ownership and the SPE container; un-wall of a family root via the IP answer (binding for 031); reconciler parity + a wrong-team flag. F3: the smoke reads as users; the guard's table list from SpaarkeMaster plus a pending list. K1–K5 written into the design. (The reviewer started a python heredoc against the brief and killed its own stray processes; nothing was written.)
- **2026-12-12: candidate 79 GATE PASS** (01:45:36Z–02:16Z, one role instance).
  - **Requests:** 45, 0 5xx; 401s only for anonymous `/` and robots.
  - **Jobs:** 20 kinds ran. assigned-access-reconciliation 6/6 and the census 2/2 "failed", as before.
  - **Exceptions:** the daily drift faults are already filed (#2325, #2621, #2850).
  - **New:** one start-up DI failure on secure-child-reconciliation attempt 1, cleared by the retry → **#4182**.
  - **Filed this gate:** the recurring 400 on the sprk_externalrecordaccesses read (~350/day since 12-05, uac-r2's own assigned-access job) → **#4183**. It directly affects uac-r2, so uac-r2 fixes it (wrap-up rule).
  - **Notices:** GATE sent. Live = 79 b2414faad9; rollback = 78 a8eaba0ae6.
- **2026-12-12: IP 038 design rev 4ab90fd248 (pass 2 queued).** Q1': option C accepted (the owner team in the record-first unit; R1 provisions only the IP top unit; elsewhere refused), replacing the top-unit answer; condition: §8 reads a member-created family as another member. F1-2 admins-must-be-members with a failing -Verify accepted. Q7: filed as an IP go-live condition outside DEV (scheduled correction of user-owned IP rows). Q6 is the owner's (recommend: accept for R1 as a known limit).
- **2026-12-12: #4183 diagnosed (read-only).** Two causes:
  - (1) The 400 comes from `_sprk_pairedsystemuser_value`, a column in SpaarkeMaster that was never created on dev. It is handled as "column missing" and is not the failure. It resolves with the 1.3.9.0 import on dev; no code change.
  - (2) The runs report failed because 5 work assignments carry a text regarding id for a DELETED matter. #1616 reads that as undeterminable, so the flags are unreadable and the records are held. This recurs anywhere a parent is deleted. OWNER QUESTION: treat a confirmed-deleted parent (typed lookup cleared AND an app-only read answers not-found) as "no parent", so the record keeps its own stored flags (round 84 parentless rule), as a code fix with two passes? Or clean the 5 dev rows?
  - Organization grants are intact (29/29 have a ledger row).
- **2026-12-12: #4179 follow-up ea9550e1e3:** the SDK value shapes are kept (metadata-typed); no-read-access users are counted as skipped in the scheduler. Asked: remove the same userId fallback in LookupUserMembership. Then two passes. A live shape probe on dev is recommended after deploy.
- **2026-12-12: IP 038 design pass 2 (Opus, b073d0b020): FIX, text-level.** Option C is sound. Fixes: F4-6 mechanised (an ArchTest on un-wall/grant root types ∩ IP tables + 031 POML constraints); IP User isinherited stated + verified; §8 proof reader without other paths + owningbusinessunit read-back; cache key (team, unit); -Verify across role copies; admin docs updated; guard test listed. K6 sub-unit member can't read filed memos/docs; Q6 remedy needs -Verify/H7c change; missing-role detection at check time only. A scoped check next. PR #4186 pass 1 started.
- **2026-12-12: #4179 fix complete locally** (C:/wtqdv: 5a7572694b, ea9550e1e3, 159cd3ed1a; Release 0/0; ArchTests 3417; related filters green; format clean). LookupUserMembership fallback removed too. Pass 1 (Opus) started.
- **2026-12-12: word-add-in 162 PR #4186 pass 1 (Opus, f692d5faeb): FIX.** Rulings built and sound. F1: a copy in the canonical's secure container fails DocumentHangsOffAsync (follows no canonical link), so it can't be opened, saved or indexed; the test world switch hid it. Ruling: follow sprk_canonicaldocument one hop ONLY if the hop can't be forged (writer-only column or a server-only copy stamp); must-fire on a user-set canonical; glitch rows refuse; the resolver diff comes to uac-r2. F4: permanentDelete after a name-collision reclaim destroys a pre-existing item; a created-by-this-upload flag, else the recycle bin. K2 (canonical changed between the lookups → refuse) and K3 (If-Match eTag) are fixed now. K1/K4 recorded. Pass 2 on the fix head.
- **2026-12-12: IP 038 design ACCEPTED** (scoped check of bbb7569263/9bdc9e1e5c + 031 POML db3fc262ed). Conditions: the §8 isinherited read-back is a gate step (≠1 stops and returns to the gate); the isinherited=0 question waits for a DEV probe; UnwallRootTypeGuardTests lands in 038. The code gets two passes. **Rules merge 6ed138a64a** (EngineEventWriter conflict) accepted: additive only vs both parents; 421 editor answer accepted (701 adds a System Customizer + a user with neither admin role).
- **2026-12-12: #4186 F1 options.** Live DEV: sprk_canonicaldocument is NOT field-secured (following that hop is forgeable); graphdriveid and graphitemidbound are field-secured. Gate: option (A), where the copy also carries related S, is acceptable and recommended (no new trust path). Conditions: the link is server-written only, in the same create; an access table per principal through the evaluator (nobody gains Read of the copy row without reading S's canonical); P's name not shown to S viewers who can't read P (or a stated K limit); the Restricted veto holds; must-fires (copy passes, link removed refused, forged drive/item refused). (B) FLS is under the hold; (C) is schema. The owner picks in word-add-in's session.
- **2026-12-12: #4179 pass 1 (Opus, 159cd3ed1a): FIX.** Sound: every row read impersonated; RunUserId not caller-choosable (body never bound; WhoAmI/OBO or scheduler only); strict 403 classification; escaped fetchXml. F1: GET URL cap 32,768, so ~490+ matter ids fail (regression) → $batch fallback with inner MSCRMCallerID. F2: all users skipped = silent success → Warning + principal-id match in IsMissingReadPrivilegeOn. K2 429 rethrow; K1 prefer the real failure code; K4 widen the IL guard to BFF Dataverse wrappers; K3 failure categories; negative test. All sent to the implementer; pass 2 on the fix head.
- **2026-12-12: IP 037b slice pass 2 started** (Opus, C:/wt/ip037 c5c9e5bc85; covers b1/b2a/b2b + the engine path). The author asked to hold commits. Publish-size delta owed before the PR.
- **2026-12-12: IP 037b pass 2 (Opus, c5c9e5bc85): FIX, small.** Pass-1 items closed and sound; engine chain sound; placeholder fails closed. F4: CreateAsync needs a caller pin (CommitAsync) or a bound-run parameter. F3: an engine-path approver must-fire. K1: Conflict→faulted only for transient + NumberUnavailable. BINDING 406 precondition: VerifyAsync gets the caller, and 406 answers Known only for the intent's confirmer. K: direct PATCH of the run-key columns (bounded); low-risk test gaps; non-secure families blocked until 038. Next: a scoped check of the fix.
- **2026-12-12: 406/409b confirmer.** Rules records the confirming user in field provenance (409b). Gate condition: the confirmer source must be unforgeable by a direct Dataverse PATCH (FLS column, a non-user-writable row, or a writer-only cross-check), else a stated K limit for the owner. Must-fire: a PATCHed provenance naming another user is not Known for them.
- **2026-12-12: #4179 pass-1 fixes f5f7a0c457** ($batch fallback >30K with inner MSCRMCallerID; principal-id skip check; all-skipped Warning 46102 (child stays Succeeded); K1-K4; the orchestrator now actually retries 429 for every node type, a behaviour change under review). Gates: Release 0/0, ArchTests 3418, 16.5K broader tests, format clean. Pass 2 (Opus) started. A live long-query batch probe on dev after deploy is owed.
- **2026-12-12: #4179 pass 2 (Opus, f5f7a0c457): FIX, small, no row leak.** F1: the batch outer 400 hides the inner 403/429 → continue-on-error + multipart parse regardless of status. F2: no alert matches 46102 → a bicep rule (deploy = owner approval). The global 429 retry is safe today (every write executor catches all); keep it global with a rule comment. K4: the IL guard becomes an allow-list. Small items: the message, the last 429 code, Retry-After, a CR/LF guard. Next: a scoped check of the fix.
- **2026-12-12 OWNER (this session): records aren't normally deleted; when one is deleted and has related records, the user is asked whether its CHILD records are deleted too (never parents); a delete cleans up the record and its children.** → #4183 access rule stays fail-closed (no code change; orphans are an anomaly, not a supported state). Filed #4187 (deleting a parent offers to delete its children; no orphans). Dev read-only: the 5 orphan work assignments carry 1 event, 1 communication thread, 1 communication, 2 signals, 13 Assigned-To rows and 7 external grant rows. Their cleanup = an owner go (irreversible).
- **2026-12-12 OWNER: build candidate 80 from master.** Cut at 8599517c8b (includes #4120, #4162, #4145, #4146, #4148, #4160, #4152, #4151, #4166, #4181 and #4173's SpaarkeMaster 1.3.9.0 source). Edge check: no new Dataverse names vs 79. Config check: only ACS settings removed.
- **2026-12-12: rules 413a-4 decision (a) → (b) accepted** (trust only the right on the Action's intact evaluate run; a link mismatch → unevaluated, coded; re-filing kept; 408 is not covered). The owner is content with (b), in the rules session. 409b pass 1 started.
- **2026-12-12: SpaarkeMaster 1.3.9.0 PUBLISHED** (provisioning-r1: #4173 = 353f6fb239, publish run 48928533482 from 8599517c8b, publishedAt 04:04:04Z). **The release-window HOLD is LIFTED.** Held merges may go on their own gates and the owner's go. Constraints remain: 413a-2b's control-plane deploy waits for 1.3.9.0 on every H7c stamp; no manifest rollback below 1.3.9.0; ACME import = a separate owner OK. Not imported anywhere yet (dev included).
- **2026-12-12: IP 037b slice ACCEPTED** (scoped check c5c9e5bc85..2bdd0b8f1d): CreateAsync takes the bound run + pin; engine approver must-fire; K1 narrowed; VerifyAsync gets the caller. Last change: FamilyId/BasisRightId from the bound run (a glance). IP Q6 owner decision (top-unit users only in R1) noted.
- **2026-12-12: #4186 option (A) is the owner's choice** (in word-add-in's session). The P-name-to-S-members issue predates it (via the canonical mirror); trimming the BFF surfaces is the owner's call, else a K limit. Pass 2 on the fix head.
- **2026-12-12: #4183 cause (1) is OURS.** provisioning-r1: SpaarkeMaster is never imported on spaarkedev1 (the unmanaged authoring env). The missing sprk_externalrecordaccess.sprk_pairedsystemuser comes from our task 193 script. A dry run on dev (read-only) would create the lookup + FLS lock only; the profiles, members and solution are OK. OWNER GO needed: -Apply, then -Verify.
- **2026-12-12: rules 409b pass 1 (Opus, 4b65eb8f3a): FIX.** Route access sound. F2: the confirmer record is written before the Task write and the service checks less than IsHeldItem, so a phantom confirmer appears via a native Confirmed → Start before / Finish(Completed) only on Written, a full held check, the plan hash in the pass key, must-fires. F2: ConfirmerOf fails open on transient faults → only not-found is not current. Cap at 50 → null. K: right seam not caller-scoped (latent; IP 050); origin TOCTOU; revive via native re-confirm until confirmationstate is FLS. Pass 2 on the fix head.
- **2026-12-12: IP 037b access review COMPLETE** (ebe1d55006: family and basis from the bound run, + must-fire). Master PR after 038 + the owner's go.
- **2026-12-12: #4178 master merge 9cff667387, FeatureRolePrivilegeGuardTests resolution ACCEPTED** (4013/4025 left; 4168 re-raised vs 1.3.9.0). Asked to confirm the ArchTests count after a separate rebuild (3396 looks low). Rides the candidate after 80.
- **2026-12-12: rules 421 (3d22972b71) queued** for two passes. Portal finding: the external event list doesn't filter by assignee, so rule Task text is visible to external readers of the root (for the owner). Filed by rules: #4189 #4190.
- **2026-12-12: IP 038 code pass 1 (Opus, 33261008f7): FIX.** Access logic sound (resolver, cache, reconciler; non-IP unchanged). F1: ip-owner-role.json declares 2 tables not in SpaarkeMaster/DEV, so Set-CustomerOwnerTeams and H7c refuse ALL owner teams → split the provisioning artifacts into a follow-up with the Entity.xml + an every-declared-table-has-Entity.xml guard (or provisioning-agreed PENDING). F4: non-UTF-8 json. Caller-guard pins; -Verify teamtype filter; file the Pester-in-CI gap. 409b pass 2 started (8f55fb02b7).
- **2026-12-12: #4179 → PR #4196** (186f0ae134; pass-2 fixes scoped-checked: continue-on-error + multipart parsed whatever the outer status, CR/LF guard, Retry-After clamp, 46102 alert rule not deployed, IL allow-list). A live long-query batch probe on dev after deploy. IP 038 split 038a/038b agreed (caveat: dev non-secure IP creates refuse until 038b). ACME 1.3.9.0: billing verify flag confirmed for this run's verify only (0 flagged); §7.7 step 5 after the import, own owner go; -BffApplicationIds = exactly the app users the stamp BFF uses.
- **2026-12-12: 409b pass 2: FIX, small** (F1: a completion fault after Written answers 503 although confirmed → Ok + Error log + must-fire; K2 per-row snapshot → read once; a doc nit). Scoped check next. 413a-4 (f1cd401fa7) and 421 (3d22972b71) pass 1 started. Intake ask (Front Door claim): file an issue under our label; design = provisioning places the team, the resolver is the one owner of the choice, the reconciler moves rows; reuse IP 038's two-team shape; the team-admin screen is an admin-only audited BFF endpoint limited to Spaarke members' teams. Owner schedules.
- **2026-12-12: IP DEV team for 047's smoke:** schemas, then the 038b-branch Set-CustomerOwnerTeams; its dry run must show only IP changes (no other-team drift fixes), then Apply and Verify ×3 with §8 evidence to the gate. Owner go per step + provisioning-r1 OK. #4198 filed (Front Door claim).
- **2026-12-12: field-mapping DI-045 request:** a temporary dev setting FieldMappingPush__ChildWriteBudgetSeconds=3 (read by 79 and 80); queued as an owner question; proposed after 80's gate, set → one push → remove.
- **2026-12-12: candidate 80 (8599517c8b) GREEN:** Release 0/0; ArchTests 3390/3390; unit 63,075 passed, 102 failed (97 TaskCanceled + 1 timeout + 1 IO = starvation, 93 classes) → re-run of those classes 451/451 PASS. Deploy go requested. PR #4199 (messaging #3903) ACCEPTED. Filed #4200 (AI endpoints exception text).
- **2026-12-12: 409b ACCEPTED (62b98cdd18), access review COMPLETE. 413a-4 pass 1 (f1cd401fa7): FIX.** (b) holds. F1: passing faults stored permanently → job Failure; F1: type code from the row unchecked → type_mismatch; F1: resolver not configured → Poisoned facts.not_configured; F3: 3 must-fires. Index column: not needed for access, needed for scale before 413b (owner schema decision; DEV query-cost check before a deploy). Keep the run's as-of. Copies: follow-up. K7: recalc covers completion Actions only (for the owner).
- **2026-12-12: rules 421 pass 1 (3d22972b71): FIX, small.** 5 conditions hold; no new reach. F1: a removed external contact counts as active (statecode only) → add the removed-on Null + must-fire. File: AssignedToDefaults ignores contact state; Rule 5 To Do title dedup is system-wide. K1 create-time copy / stale stamp; K2 malformed section stops the run; K3: confirm re-run fills blank slots only, with the run's SettingsVersion.
- **2026-12-12: #4186 fix head 7195d100cd → pass 2 started.** Rulings: I-16 at create = known limit + issue (enforcement folds the linked roots); the pre-existing pointer-rule gap is out of #4186 → uac-r2 checking master (private, no mechanism in public); same-type two roots: leaning a known limit, ruling after pass 2 maps the child paths.
- **2026-12-12: interim pointer-rule residual (from #4186's build agent):** not reachable on DEV (backfilled, both flags set, names present on spaarke-bff-dev); no write path creates unbound rows; owner accepted the residual in round 72. Filed #4203 (tighten the interim rule for BFF-created unbound rows + set the backfill flag at deployment for new environments). Private memo private-document-pointer-interim-2026-12-12.md. Asked provisioning-r1 about ACME's flags and unbound-row count (read-only).
- **2026-12-12: ACME pointer flags (provisioning read-only):** both DocumentPointer settings absent on prod and staging; 18 documents, 0 with an empty bound copy → no exposure. Fix path: make both settings H4b-managed, gated on the backfill -Verify (#4203 item 2); no manual ACME setting.
- **2026-12-12: #4203 item 2 → provisioning-r1** (H4b-managed DocumentPointer settings; H4b keeps unmanaged settings, but a hand-set flag needs both slots and isn't re-asserted). L2 counts the backfill itself: full paged per-row compare (empty + differing = 0/0); an FLS-hidden value refuses with a clear reason; strict after backfill-complete, both sticky and re-asserted; legacy rows → refuse + runbook. Design review after ACME's 1.3.9.0 run.
- **2026-12-12: #4186 pass 2 (7195d100cd): FIX.** F1: the S link is written without a Read+AppendTo check on S (155e precedent) → check before any write, OFFICE_014 (owner-visible: View Only members of S can't copy). F2: K4 retry on 'hash unchanged' deletes an identical-bytes reclaim → cTag + unreferenced re-check, or drop K4. K: ApiException 412. Same-type two roots = (x) known limit + issue; (y) prefer-direct REJECTED (fails open). P's name limit must cover S's flagged external sharees. Scoped check on the fix.
- **2026-12-12: rules 421 ACCEPTED (a805525208), access review COMPLETE** (scoped check; pass 1 found no widening or auth surface, so the one-full-pass default applies). #4189, #4201 filed by rules. 409b merged into the rules branch. K3 confirm-assignment wiring → scoped check later.
- **2026-12-12: #4177 follow-up (fix/notificationoutbox-recipient-read 3e6219ef91): pass 1 started** (role change, two passes). External roles open with the owner (B recommended).
- **2026-12-12: owner go 'Yes, deploy 80' (in this session) → deploy of 8599517c8b started 2026-12-12T13:51:41Z** after BEFORE notices (ACS note included). #4177 externals: owner chose B ('internal only') in rules' session; the fan-out drop is built after pass 1 (resumed after the restart).
- **2026-12-12 13:52Z unclean shutdown:** shared .git/config zero-filled (git down everywhere); also zeroed: 3 worktree indexes (ebilling, consolidation, wt162b), consolidation COMMIT_EDITMSG/TASK-INDEX.md, a word-add-in source file, a node_modules file in C:/wtdep80 (failed the 80 deploy build before upload; dev stays on 79). Owner: 'yes fix git - priority'. Rebuilt config (core, worktreeConfig, origin, master upstream; branch upstreams lost); zeroed copy deleted per owner; working copy config.good-2026-12-12. All sessions told; ebilling and consolidation repaired. fsck: 2 missing trees + invalid reflog ff008d7b51 (bff-performance).
- **2026-12-12 ~14:18Z second unclean shutdown (EXPO memory profile on):** git config zeroed again (restored from the good copy), ~50 LFS object copies zeroed (removed), more worktree indexes rebuilt; fsck clean afterwards. .NET test hosts crashed in the CLR, so every test/gate result produced between 08:52 local and EXPO off is invalid and must be repeated (build 80's own results came before 08:52 and stand). The owner held deploy 80 until EXPO was off.
- **2026-12-12: session resumed under the owner's new Windows account** (old account lost). Owner: "Yes, retry deploy 80". The first attempts failed before upload: az not signed in (device-code sign-in; broker off), npm missing from PATH (Node 22.14 unreadable, so 22.18 is used; npm 10.9.3's ps1 launcher garbles `& npm`), then crash-zeroed widget node_modules (deleted 4 widgets' node_modules; the deploy reinstalled them). BEFORE notices went to the new session ids.
- **2026-12-12: candidate 80 LIVE on dev** (8599517c8b; t0 17:25:01Z, Application started 17:31:59Z; 44.45 MB; 4/4 hashes; health and CORS pass). Rollback = 79 b2414faad9.
- **2026-12-12: candidate 80 GATE PASS** (17:31:59Z–18:02Z, one role instance). Requests 46: 0 5xx; 401s only anonymous `/` and robots. Warnings per category equal 79's gate (census 50, core-ancestor stamp 42, secure-child share 8; assigned-access 30 vs 25 = #4183). #4182's start-up DI failure did not recur. One StackExchange.Redis lease-release exception (pre-existing, 18 in 7 days). Failed dependency: the #4183 400 only. Gate query rebuilt as `notes/gate-bff-dev.ps1`. GATE notices sent incl. provisioning-r1.
- **2026-12-12: re-run of window results (owner "Yes, re-run them"):** uac-r2's own results all predate 08:52 local and stand. Rules re-runs the rules branch 054a066b3b (the 421 merge was pushed unverified) and 413a-4 846be8144d (window numbers void). Word-add-in re-runs everything for #4186 once its owner gives the go there. #4177 pass 1 restarted.
- **2026-12-12: #4177 pass 1 (Opus, 3e6219ef91): FIX.** The role grant is sound: Basic Read on sprk_notificationoutbox reaches only own rows (user-owned, no cascade, no shares; NFR-05 unaffected; role and config agree). F1: arrived-producer outbox rows name the regarding record without the recipient access check the bell runs (NotificationRecipientAccess), and with the grant they now reach Basic-only recipients incl. flagged externals → skip non-internal (owner's "internal only") + run the bell's check before the write. F2 regression: a team-owned communication's RI action no longer creates its follow-up task → keep the task (owner from the parent), refuse only the outbox row, ping and bell. F2 pre-existing: :213 reads the regarding-type lookup as a string (InvalidCastException) → shared reader, shipped only with F1. F3: must-fire/must-not tests + an AddMeter guard. F4: log the exception type only. K: hierarchy-security caveat in the write-path doc; externals miscounted until the drop; a non-owner error aborts later recipients (pre-existing). Sent to rules; pass 2 on the fix head.
- **2026-12-12: candidate 81 requests:** ebilling #4204 (7df77d8378; rollups rewrite sprk_monthlyspendtimeline once per record with a `pending` key, counts toward D-61) and mcp-r2 #4070 (5e8b51e2ac). Cut 81 from master at or after 5e8b51e2ac; owner deploy go needed here.
- **2026-12-12: IP 038a pass 2 (Opus, 0c1c088ad2): ACCEPTED, access review complete.** The pass-1 findings are fixed (038b split: no provisioning creates the IP owner team/role, and non-secure IP creates refuse with no default-team fallback; UTF-8 + guard; exact pins; -Verify teamtype 0 / non-default; Pester in CI). No widening; merge 0c1c088ad2 is not access-relevant. Runs on an export: ArchTests 256, control plane 246, BFF 242, Pester 194, plus mutations. Advisory: a TASK-INDEX 038b row (Entity.xml guard), the IP decisions.md master-order row, Get-IpTeams name-only (fail-closed false positive). K9 subtree acceptance until 038b H7c.
- **2026-12-12: field-mapping DI-045 live check: CANCELLED, setting removed.** Owner go ("Yes, set it"): FieldMappingPush__ChildWriteBudgetSeconds=3 set 21:14:30Z (restart 21:15:13Z). The push preview would fill 27 Assigned-To slots (attorney1/2, paralegal1) on 9 events of a Restricted matter with 3 contacts: the gate REFUSED (Restricted bars contact access), and the owner cancelled in field-mapping's session; nothing written (verified by read). Setting removed 21:52:46Z (restart 21:53:22Z, health 200, build 80; 245 settings). DI-045 stays proven by tests only. Open: whether those contacts already hold grants on the Restricted matter itself (read-only check offered to the owner).
- **2026-12-12: messaging PR #4219 (#4114, e59cd84169) access review: ACCEPTED** (Opus, one pass). An unthreaded unfiled Message whose Direct thread fails now undoes its own rows/doc/SPE item and answers 503 message_not_saved. Every delete targets an id created in this request, as the app, with no client ids; Document→Communication is Restrict, so leftovers stay together; no share is written before the undo point; fixed 503 text. Tests: 390/0 affected, guard 15/0, mutation 14 fail. K: a leftover SPE file is reachable by the archive container's standing internal writers (round 70), so the PR text was corrected to say "unshared" covers the Dataverse rows only; a pair thread shared before the fallback stays (empty, as before); no overall deadline on the uncancellable step; a committed-but-thrown thread create leaves an empty thread (as before). Rides candidate 81.
- **2026-12-12: Restricted matter REAL-2026-123456.02 contact grants (read-only check, owner asked):** active rows exist for contacts: 3 Assigned-To ledger rows (Granted, 2026-10-06, while the matter was Standard) and 7 active sprk_externalrecordaccess rows (Aug). The matter became Restricted 2026-10-07 19:29Z (audit). They confer NOTHING through the BFF: the evaluator's Restricted veto removes every contact-sourced term after the max (AccessibleRecordSetService.cs:646-670); contacts get no SPE permission (broker-only); the materializer skips new contact grants on Restricted (:1182). The rows are dormant by design (veto, not delete) and come back if the matter stops being Restricted. Not a defect; no issue filed. Field-mapping's cancelled push would only have added more dormant rows.
- **2026-12-12: ACME on SpaarkeMaster 1.3.9.0** (provisioning run daab17b3, 22:43:57Z; BFF 256 unchanged). Post-checks pass except the expected 6 #4168 outbox FAILs. -FlaggedUserPlacementConfirmed CONFIRMED for ONE Deploy-EbillingBillingAdminRole APPLY on ACME at 94e9c68488, which restores O-6 (Core User Read Global on sprk_procedure/sprk_procedureversion, reset by the managed import, as on 2026-12-09). Conditions: flagged-external count re-read = 0 right before; -Verify afterwards shows only the 6 #4168 gaps. The owner said yes conditional on uac-r2. §7.7 step 5 -BffApplicationIds list to follow for review.
- **2026-12-12: ACME §7.7 step 5 -BffApplicationIds ruling:** include the stamp UAMI (mi-spaarke-acme-prod) and the AzureAd:ClientId app registration (spaarke-bff-api-acme, while it is an application user); exclude the ontology-writer MI (Signal writer only; least privilege). Don't resolve KV-referenced Dataverse:ClientId/Graph:ClientId: settle them from ACME rows' createdby/modifiedby on sprk_externalrecordaccess/sprk_assignedaccess. Any other writer app user → stop and report. Owner -Apply go with that exact list, then -Verify.
- **2026-12-12: ACME O-6 restored and ACCEPTED.** One apply at 94e9c68488: added Core User Read Global on sprk_procedure/sprk_procedureversion only; flagged count 0 before; billing-admin -Verify PASS; Set-FeatureRolePrivileges -Verify fails on the 6 #4168 outbox removals only (expected until the next release). The confirmation is spent.
- **2026-12-12: #4186 scoped check (7195d100cd..7377d6d6e6): FIX.** Production correct: F1 check AS THE CALLER (Read+AppendTo on S) runs before any write; K4 gone; the 412 catch is narrow. F3: the F2 theory no longer guards K4 (the world's metadata mock was removed; the loose mock returns null). Keep the mock, return the live eTag. K: notes still describe K4; the reclaimed-item recycle path is a known limit; optional negative tests.
- **2026-12-12: ACME lock prerequisites ruling.** LIVE ORDER, each dry run → uac-r2 → owner go → Apply → Verify: Set-ExternalCollaboratorRole (BU under the root; no Secure Record BU role), Set-RecordCreatorPersonSchema -SolutionUniqueName SpaarkeMaster (1.3.9.0 already ships sprk_createdbyperson: field security only; a planned column create = stop), then the lock. The lock must not re-create managed profiles. -BffOmitsMarkersFromCallerCreates is correct (191f commits are in 256). The External Collaborators default team gets no profile.
- **2026-12-12: ACME ECR / RCPS dry runs accepted.** ECR: BU under root spaarkedemo, role in it only, 105 privilege adds (lineage Basic; platform 12 Basic / 4 Local / 28 Global metadata reads per config; catalogs Global), nothing else touched → provisioning may bring ECR -Apply to the owner. RCPS: all present in SpaarkeMaster, a no-op; -Verify only. Then the lock dry run comes to uac-r2.
- **2026-12-12: #4186 ACCEPTED at 983149234c** (tests + notes only; F3 guard shown failing with K4 back; 403/500 must-not-fire added). Its notes paragraph on resolver behaviour before the item-id backfill is to be reworded neutrally, with no history rewrite: on dev both DocumentPointer flags are on (checked by comparison, no values printed), and the flag-off behaviour is already readable from master's resolver comments. Asked provisioning for ACME's two DocumentPointer flags and its unbacked-pointer row count.
- **2026-12-12: #4186 final head 76d0875dd9** (notes-only over 983149234c; resolver line reworded neutrally).
- **2026-12-12: IP source-only SpaarkeMaster PR (ip-r1/spaarkemaster-ip-source).** 022b guard: option (b), a named, self-emptying exception for sprk_ipfamily/sprk_ipright with must-fires (another table added; code names a listed table) and a must-not-fire; option (a) refused (a false SourceOnly fact). IP roles and FSP byte-identical to the IP branch; 0 lines removed versus master. 01e63b466e Ontology Service AppendTo on 2 IP tables accepted (a subset of the IP branch's grants). Release condition: assign no IP role on any stamp until the IP code ships; never to flagged-external users.
- **2026-12-12: ACME DocumentPointer flags:** both unset (prod + staging), and 0 of 18 sprk_document rows are unbacked or differing. Asked provisioning for the two read-only gates (Invoke-DocumentItemIdBoundBackfill -Verify, Invoke-DocumentContainerMigration -Verify) plus a sprk_document createdby identity check. If both pass, uac-r2 asks the owner for the go to set both to true on the ACME production slot (one restart).
- **2026-12-12: ACME pointer gates.** ItemIdBoundBackfill -Verify PASS (18/18 equal). uac-r2 recommends: (A) set ItemIdBoundBackfillComplete=true on the ACME production slot (0 newly refused); (B) run the report-only DocumentContainerMigration -Verify, which triggers a live job, so it needs an owner go. provisioning asks the owner in its session. StrictDerivedContainer waits for uac-r2's read of B. ACME documents: createdby is a human (uploads on the caller's behalf), modifiedby is the stamp MI; MI keys present by name.
- **2026-12-13 01:27Z: ACME DocumentPointer__ItemIdBoundBackfillComplete=true** (owner go in this session, "proceed as recommended"). Production slot only; 83 → 84 settings; reads back true. New process 01:31:38Z; 0 exceptions, 0 sev≥3, 0 5xx since. Staging untouched. B (DocumentContainerMigration -Verify) is blocked here: the az CLI has no consent for the ACME BFF scope (AADSTS65001; consent not changed). Handed to provisioning, which asks the owner in its own session. StrictDerivedContainer waits for that report. A document open by an internal user is untested (no user token).
- **2026-12-12: PR #4227 (IP source-only SpaarkeMaster) ACCEPTED at a1307563c6.** The 022b CodeLandsLater exception = option (b), with the allowed set closed, must-fires A/B and a must-not-fire; it self-empties via the real test. 0 lines removed outside the guard; IP roles identical to the IP branch. Release condition in the PR body.
- **2026-12-13: ACME.** ECR applied and verified (BU under root, role with 0 holders, default team with no role/profile); RCPS -Verify PASS. The lock dry run creates the fixed-id "Spaarke Access Marker Writers" profile (absent from SpaarkeMaster source: #4228). Allowed to proceed to the owner go. Provisioning re-set the backfill flag at 01:53Z (same value, after mine at 01:27Z). B and the document-open check are blocked by the ACME BFF app lacking Azure CLI pre-authorization; advised a user-level consent by the owner rather than a tenant-wide pre-authorization. StrictDerivedContainer stays unset.
- **2026-12-13: #4227 K3/K4 accepted as known limits** (both fail closed). K3: sprk_importbatch (new in the PR, an onboarding table) has 5 secured columns with no profile, so System Administrators only; onboarding adds its grants with its code. K4: the IP roles have no AppendTo on the 2 IP reference tables, because the BFF sets them app-only.
- **2026-12-13: ACME access-marker lock applied** (provisioning, owner go there). -Verify 59 OK / 1 FAIL: p1, the profile is not a SpaarkeMaster component (it is in the unmanaged layer on a managed stamp). Accepted as known until #4228 ships (comment added). The External Collaborators team holds no profile. Masked windows 12-34 s per column during the apply.
- **2026-12-13: #4226 (ontology, Signal core tie-break D-243, merged e919ae9070) requested for candidate 81.** The core pair drives ExternalVisibility (CorePairParentAsync), so the new step 3 (a core record filed under another candidate yields to it) is an access-path change. Opus access review pass 1 started; 81 is cut before e919ae9070 (or with a revert) if FIX. Master now contains #4219 (447c149ce8), #4204, #4070 and #4227.
- **2026-12-13: #4226 ACCEPTED** (two Opus passes). There is no widening via the BFF; vetoes are reached. K1: a step-3 gate Decision Record is now owned by the winning core's BU, so a Console User (Deep Read) in that BU subtree who cannot read the communication can read it in the MDA or Family modal; this matches single-stamp records (the communication is a one-hop child). Owner may choose communication-BU ownership. K2: a frozen core after re-file (D-34). K3/K4: known; test gaps and the "grouping only" remark go to an ontology follow-up. Rides candidate 81 = e919ae9070 (owner go: "When ready deploy 81").
- **2026-12-13: #4232 (word-add-in, hide unreadable parent names in the briefing and viewer) ACCEPTED at 38d3653254** after two Opus passes. Read is the bar; the generic hub label is kept, not dropped. K: the viewer labels were already generic in production (the real fix is the briefing); hub ids keep GUIDs; names inside readable content remain; a failed check withholds silently; Restricted follows Dataverse (round 77). Rides the candidate after 81.
- **2026-12-13: candidate 81 = e919ae9070 LIVE, GATE PASS** (owner go: "When ready deploy 81"). Contains #4219, #4204, #4070, #4226, #4227 since 80. Unit tests 63260/1 failed (a ProvisionProjectIdempotency timeout; 55/55 when run alone, file unchanged since 80); ArchTests 3397/3397. Package 44.46 MB, 4 hashes verified, health and CORS 2/2. Started 03:31:55Z (instance e8b5260…). Gate 03:31:55Z–04:02Z: 93×200, 17×204, 13×401 (anonymous / and robots only), 0 5xx. Exceptions: FR-10 ClauseComparisonHandler 6, Guid format 4, HttpClient timeout 2 (all pre-existing signatures); a new sprk_aichatmessage.sprk_content > 2000 fault, 2 occurrences, not caused by 81 (no chat files changed): filed #4233. Sev≥3: census 48 (known noise). Failed deps: sprk_userpreferences 404 (pre-existing), 1 content-safety timeout, 1 Organization.svc 500 (the chat fault). EventId 5430 count 0. /healthz/catalog stays Unhealthy until the 2026-12-14 02:30Z nightly (ontology confirms).
- **2026-12-13: candidate 82 queue:** #4186 (merge 5479c230d3, Office copy of secure canonical) and #4232 (merge a1ed10ca6e, hide unreadable parent names), both accepted and merged on the owner's go. Also #4231 (tests and comment) when merged. word-add-in's signed-in probe after LIVE needs the owner's go.
- **2026-12-13: dev ACS resource deleted** (messaging-r4 task 031, owner go). Queued with candidate 82's deploy: remove dev app setting Communication__Acs__Endpoint (no reader in 81; the only Communication__Acs* setting). It needs the owner's go and is bundled to keep one restart.
- **2026-12-13: rules-engine heads received.** #4177 pass 2 on 575e85ae31 and 413a-4 pass 2 on c7cd41444b (code = 846be8144d): Opus reviews running. 421 K3 (confirmassign 7c84e4204f) rulings: K3-a fill no slot when the run settings are unreadable (no 503), but coded, counted and visible in the confirm response; K3-b drop the misleading blank warning; no-loader treated as unreadable is accepted; §3.3 K1 is accepted. A code review of confirmassign follows (assignee writes drive Assigned-To grants).
- **2026-12-13: rules 413a-4 pass 2 ACCEPTED** at c7cd41444b (code 846be8144d). Pass-1 F1-1/F1-2/F1-3/F3 are closed and mutation-proved. The AccessTableAppOnlyWriterTests failure comes from 418 and is fixed by 717acd1106. K: an IP placeholder fact source with the IpAdapter flag on would make facts_unavailable final (the flag is not set anywhere); a stale release cache dead-letters.
- **2026-12-13: #4177 pass 2 FIX** at 575e85ae31. Pass-1 findings closed. New F1: the RI notice for a user-owned communication skips the externality check and CheckAsync (CommunicationRiActionService :257-305). F1: the team_refused log wording is now false. Pre-existing (owner decision): the RI notice targets ownerid, which under D-11 is a team, so it is never delivered; round 2 item 9 says Created By / Assigned To. K: a non-owner outbox fault stops later recipients; the lease doc wording. Regarding-record check: not needed (thread name readable; optional: drop the dead Open link).
- **2026-12-13: IP 038a Pester counts received** (ip-module-r1, Pester 5.7.1, IP branch 3c31b321d7 with 038a merge a3900d2a70): 16 suites from the CI owner-teams job, 892 pass / 0 fail / 0 skip, including Set-CustomerOwnerTeams 86 and IpOwnerTeamPlacement 16. Closes the pending item on the 038a acceptance.
- **2026-12-13: rules 421 K3 confirmassign pass 1 FIX** at 7c84e4204f (code 7e68960643). The access logic holds (G5, only-blank with the row-version 409, fail closed, F1 rule); 7867/7867. F2: K3-a unfilled slots are not visible in TaskConfirmResponse and not counted. F1: the K3-b misleading AssignedTo blank warning still fires when a person filled it. K: a cleared slot is refilled (no Declined marker; no new reach); no eligibility check at fill time (421 K6; read-time vetoes apply, event slots write no grant). Not live (NoActionRightSource 503).
- **2026-12-13: candidate 82 = 6f3618bc63 LIVE, GATE PASS** (owner go: "yes deploy 82"). Adds #4186, #4232 and #4231 since 81 (#4210 provisioning only; #4223 and #4230 no server code). Unit tests 63407/25 failed under load; the 23 failing classes re-run alone 286/286. ArchTests 3403/3403. Communication__Acs__Endpoint removed first (restart 06:35:09Z; no Acs setting left). Package 44.47 MB, 4 hashes verified, health and CORS 2/2. Started 06:48:10Z. Gate to 07:18Z: 32×200, 13×401 (anonymous only), 0 5xx, 0 exceptions; failed deps: Organization.svc 500 ×1 (background, 1147 in the prior 7 days) and externalrecordaccesses 400 ×1 (#4183). Census 48 (known).
- **2026-12-13: #4177 re-check ACCEPTED** at b83b95ac4b (575e85ae31..b83b95ac4b; Opus; 4941/0 filtered, ArchTests 3398). RI user-owner checks before the outbox write, wording, per-recipient catch, lease doc: closed. Asked to fix in the same PR: pre-existing F2 SignalRDeliveryService.PingUserAsync resolves the oid outside its best-effort catch (a fault drops later recipients). K: no test for a throw inside the access check; doc comments.
- **2026-12-13: #4177 ACCEPTED at 6b264975a2** (diff b83b95ac4b..6b264975a2 read by uac-r2: the oid read is inside the ping's best-effort catch, the log is type only, the source tag is restored, docs updated, plus a test for a throw inside the access check). K: PingUserAsync's filter lets a timeout TaskCanceledException escape (use the fan-out filter or file it). PR to master next; merge on the owner's go; rides candidate 83.
- **2026-12-13: rules 421 K3 confirmassign ACCEPTED** at 72533f44f2 (code 57f53a18d9; diff read by uac-r2). K3-a: AssigneesNotFilled in TaskConfirmResponse (settings_unreadable, settings_version_missing, role_read_failed, contact_state_read_failed), event 50520 is the count. K3-b: a filled Assigned To skips the fallback and the warning. K: the no-map path read failure has no code. PR #4248 (#4177) opened at 6b264975a2; #4247 (ping timeout filter) and #4240 (RI target) filed.
- **2026-12-13: owner answers (this session):** "yes merge #4248" (passed on to rules-engine, which merges on green; production code is identical to the accepted 6b264975a2 at e7c644d773). "yes test but if I need to manually test will test later" (word-add-in runs its automated signed-in probe on 82; manual steps are listed for the owner).
- **2026-12-13: #4248 (#4177) merged** as 05aeab8523 (head e7c644d773, 50 checks green). Queued for candidate 83.
- **2026-12-13: rules branch to master (#3971):** no per-task review is outstanding (404 parts 1-2 accepted 12-11; K3 on the branch is identical to a54c0fe3aa; deltas come from reviewed 413a-1, 418 and 413a-3). Before the owner's master go: a readiness list from rules-engine (new routes and their authorization and production state; binding preconditions 422 K1 unmapped, 413a-3 F1-4 and F4, 409a behind 503; flags with dev values), then one Opus route-and-authorization pass on master + #3971.
- **2026-12-13: rules 407a rulings.** (1) P3 outbox writer-only: #4168 CreatedOnlyByItsWriter plus new must-fires for the Create Record node and upsert meets it; confirm the outbox isn't exempt from any bulk or import writer kind. (2) Contact to user for notices: only via ContactUserRepresentation's stored link; active contact without the removal marker; enabled user; exactly one user, otherwise drop (none, several, read failure, disabled), coded and counted, ids only; dedupe by systemuserid; then external skip (a throw counts as external), then CheckAsync; per-recipient isolation.
- **2026-12-13: #3971 readiness rulings.** 11 new /api/rules routes (settings and reports SystemAdmin + DocketingAdministrator; close/confirm internal + write, 503; task provenance read). Ruling: interactive preview and commit get the internal-caller filter (with must-fire and must-not-fire tests). 413a-3 F1-4: the rolled-back refusal goes on the unreachable guard's precondition list; RollbackService comment fixed. 422: unmapped via the marker; the unlock condition is to be named in the guard. Asked what the dev settings Rules__Facts__SyntheticPortfolio__* switch. The Opus pass runs on the merge SHA.
- **2026-12-13: rules synthetic facts (dev settings Rules__Facts__SyntheticPortfolio__*).** Served only when enabled and this BFF's Dataverse URL is on the allowlist (default off); every run is labelled with a Review diagnostic. Rulings for the #3971 merge result: a hard refusal of commit and confirm on Synthetic facts (coded, nothing written, must-fires, ArchTest), plus a pin that the fact snapshot is never an assignee source (the IP adapter will carry real parties). Synthetic parties are organisations only; assignees come only from the real record's roles. The dev evaluate job writing Tasks from synthetic rights is accepted for DEV.
- **2026-12-13: #4240 owner decision (in rules-engine's session):** the RI notice goes to (A) the internal people on the message (fan-out candidates) and (B) the internal assignees of the parent matter, project or work assignment (never assignedToExternal). Office notices go only to the docket review queue (enforced when the detector is wired). Fix branch fix/comms-ri-notice-team-recipients, under the 407a contact rules. uac-r2: CheckAsync is on the communication the notice names, never the parent; a parent assignee without Read is dropped (must-fire). Two passes.
- **2026-12-13: #4240 pass 1 (Opus, 0f0c028d94): FIX.** The gates are sound (CheckAsync on the communication, mapping, dedupe, isolation, ids-only logs). F1 (uac-r2 ruling; owner may override): parent assignees (B) are notified on Private record threads, because CheckAsync ignores privacy; add B only when the thread is confirmed Open, coded private-thread. F3: no test that assignedtoexternal is never read; the ColumnMissing to unreadable test is missing. K2: internal + external = several, dropped (pin it). K1: no binding column means every assignee is dropped. K3: bell failure not counted. K (pre-existing): :213 and :436 log the exception object.
- **2026-12-13: #3971 route-and-authorization pass (Opus, b13c53ac0d = master 05aeab8523 + rules 5ccf642e6d + uac-r2 items): ACCEPT, no F.** 12 new /api/rules routes (11 mapped; 422 accept unmapped); admin routes are SystemAdmin + docketing marker; preview/commit/close/confirm are internal + Write and 503 in production; the registry union is clean; no setting unlocks a route; DI validates. Asked before the master go: K1 an ArchTest pinning RightSource unset in the BFF, with the G5 source-Action check as a precondition; K2 internal-caller filter on task provenance; K3 a test rename. K4 to the owner: 11 routes have no caller yet (round 10 item 1 says delete them; an exception is needed).
- **2026-12-13: IP task 061 (fact read model; ip-r1/task-061 in C:\wt\ip061) rulings; Opus pass 1 running.** (1) 403 for unknown and walled alike (same body); a 404 only if the right vanishes after the check. (2) Derived facts from caller-visible links: no hidden-only signal (any label constant), the user-path model is never an engine source (ArchTest), and the UI must not present caller-scoped dates as authoritative. (3) The LinksPendingAsync pin is acceptable if it reads status only, after the check; otherwise a writer-owned status reader. (4) Timing difference accepted; ReadAfterAccessCheckAsync needs a caller-pin ArchTest; the oid lookup uses the shared resolver or is filed; the sequential reads are filed for bff-performance. 038a merge broke 32 BFF tests; ip-module is fixing them on task-038a-fix.
- **2026-12-13: rules 406 × IP 061 rulings.** No conditional partial_visibility diagnostic; one constant caveat on every caller-path preview. unavailableFacts never separates hidden-by-access from absent in the caller path. The K1 RightSource guard preconditions gain: commit re-evaluates with background-path facts after (never instead of) the caller checks. OPEN, before any RightSource: what an interactive commit does when the background plan differs from the caller's preview, and how written Tasks avoid showing a walled-derived date to that caller (no differs-means-refuse, which would be an oracle). Needs a uac-r2 ruling with the owner.
- **2026-12-13: IP 061 pass 1 (Opus): FIX.** F1-1: related rights in the subject's own family skip their own Read check (IpFactSource.cs:184), so per-child share removal is bypassed; facts of an unreadable sibling (parent, designation, link end) are returned (confirmed by a scratch test). K1-2: flagged externals are refused only by configuration (add sprk_isexternal ne true). K1-3: pin ReadAfterAccessCheckAsync via the record filter's fixed-entity-set overload (also gives a uniform 404). K1-4: an unanswered batch question must fail the batch. K2-5: the run family match. K2-6: handler 403 body. K3-7: body compare. K4-8: stored family summary columns, revisit when written.
- **2026-12-13: rules 420 timeline pass 1 (Opus, 53d5aa118a): FIX (small).** The chain holds (internal caller, uniform 404, OBO only, suppression from OBO Tasks only, caps over readable rows). F3: a test pinning the events query to resolved rights, plus an unreadable-Task test. F1: the shared filter's 403 says "make this change" on a GET. K: the 30-member cap relies on IFamilyMemberSource listing readable rights only (told IP 061); the right-level 404 rests on 061's caller path; notes counts. Rulings: a constant caveat with includeProjected; suppressedProjected OK (OBO-only).
- **2026-12-13: #3971 K1-K3 follow-up f366c81edf ACCEPTED** (scoped, read by uac-r2): RightSourceWiringGuardTests with the preconditions and the open question; provenance is internal-callers-first; the interactive refusal parity test; a constant preview notice first on every preview. #3971 is clear from the access side at f366c81edf, pending the owner's K4 ruling (11 routes with no caller).
- **2026-12-13: rules 420 timeline pass 2 ACCEPTED** (scoped, 5b164ab536, read by uac-r2): the events-query pin, the unreadable-Task test, neutral filter wording, a constant top-level caller_scoped_facts caveat when includeProjected, cap wording, and the IFamilyMemberSource readable-only contract. It merges into the rules branch and rides #3971.
- **2026-12-13: rules 407a (Notify, cce984d557) rulings; pass 1 queued (both slots busy).** (1) The Update Record node upsert must-fire is accepted; any future create-chosen-table node needs its own. (2) Channel: no access objection; enum only if added. (3) The access check covers every record the notice names (if the bell shows the created Task, check it too). (4) Transient faults retry (deterministic row id; no re-ping), and drop only after the retry budget; definite answers stay permanent drops. #4240 pass 2 and IP 061 pass 2 running.
- **2026-12-13: #4240 pass 2 (Opus, 98d54b82c0): ACCEPT pending a doc line** (F4: the notification spine doc :65 must state B is Open-thread only). All pass-1 items closed. K: an A-on-Private test (optional); per-parent count; privacy read fresh (accepted). Owner question: a user owner (C) on a Private thread who isn't on the message still gets the notice (unchanged from master).
- **2026-12-13: #4240 ACCEPTED at b15871ba67** (the doc line plus a participant-on-Private test). PR to master next; merge on the owner's go; the owner's private-thread answer may change the B gate or add a C gate first.
- **2026-12-13: IP 061 pass 2 (Opus, 8f8e4828b3): ACCEPTED.** All pass-1 items mutation-proved; per-call verdicts cache; exact TryGetAuthorizedRights; uniform batch omission; ArchTest fires on a real caller. K3: a stale sign-off comment and the contract §1.14a exception (family.firstFilingRightId). K2: refuse non-persons when a user caller is added. K1 accepted: child rows (links, classes, design items, renewals, ownership) follow Read on the right.
- **2026-12-13: IP 038a test fallout (ip-r1/task-038a-fix, d718609827):** record_owner_ip_owner_team_unresolved classed Retryable (like the restricted- and product-content owner-team codes) is confirmed, on the condition that no retry falls back to the unit default team and nothing is written before the refusal. Fixtures are opt-in (WithIpOwnerTeams); Standard() is unchanged.
- **2026-12-13: IP 038a fallout fix ACCEPTED** at d718609827: IpOwnerAnswerAsync returns Refused or the IP owner team only, resolved before any write; the reconciler leaves such rows; pinned in IpOwnerTeamTests.
- **2026-12-13: owner decision on #4240 private threads, given in this session: "Yes, skip them".** On a thread that is not confirmed Open, neither the parent's assignees (B, already gated) nor a user owner (C) who isn't among the message's own people is notified. rules-engine is adding the C gate (coded, counted, tested; the doc updated); uac-r2 checks the scoped diff. The merge still needs the owner's go.
- **2026-12-13: PR #4220 (data-onboarding RecordColumnSets move, f4afbf59c1): ACCEPTED, one-pass scoped review.** It moves data only into Spaarke.Dataverse/Invariants; comparers are unchanged (OrdinalIgnoreCase); members are identical and pinned to the owning constants; BeSameAs proves the BFF holds no copies; no call-site or refusal logic changed; CI is green. A two-pass review isn't needed because no access decision changes. Conditions: member changes to the uac-r2 sets come to uac-r2; the bulk checks use the sets only to refuse, never as an allow-list. Merge on the owner's go.
- **2026-12-13: PR #4220 merged by field-mapping as 432693bf2f** (head f4afbf59c1, the head I agreed; the owner's go was given in field-mapping's session). Candidate 83 queue: #4248 (05aeab8523) and #4220 (432693bf2f), both meant to change no behaviour. Still held: nobody is waiting.
- **2026-12-13: contracts-r2 asks for a dev deploy of branch candidate 9a635df926** (contains 82; lacks #4248 and #4220 from master). I asked them to merge origin/master first and send the merged head; the owner's go must come in this session for that SHA. 030 (/api/agent-profile/*) and 011 (MCP tool narrowing) have had no uac-r2 access review: acceptable for dev, but they need one before master.
- **2026-12-13: owner decision on #3971 K4, given in this session: "ok keep them".** The 11 new /api/rules routes with no caller stay until the rules UI arrives, as a recorded exception to round 10 item 1. Conditions: each keeps its accepted declared authorization (changes come to uac-r2), and the ledger or PR names the UI task that will call them. K4 no longer blocks #3971; the master merge needs the owner's go.
- **2026-12-13: PR #4263 (#3971, the rules branch to master), head f53661060a: access-ACCEPTED.** The tree equals the merge of the accepted f366c81edf and 5b164ab536 plus project notes only; the K4 exception and its route-to-UI-task table are in the body. Merge on the owner's go once Router is green; it rides candidate 83.
- **2026-12-13: #4240 C gate (bf71b8df66) ACCEPTED; PR #4261 access-ACCEPTED at that head.** A user owner is notified only on a confirmed-Open thread or when also in A; a fan-out fault withholds the owner (fail closed); the withheld log has ids only and one count. contracts-r2's merged deploy candidate d05d1c3e10 contains 82 and master 432693bf2f: it is waiting for the owner's go for candidate 83.
- **2026-12-13: 407a final head 8415a974f6; Opus pass 1 running.** (1) The future-node guard is in. (3) The notice names one record, the one checked; no title or Task id. (4) Transient faults retry and are counted Refused once on the final delivery. Rulings: (a) a throwing identity read stays a fail-closed external drop (retry parity is a reliability follow-up); (b) yes: look up the deterministic outbox row first, used only to SKIP as delivered; a missing row or a lookup fault takes the full path. This goes in the pass-1 fix round.
- **2026-12-13: 407a pass 1 (Opus, 8415a974f6): FIX.** Access holds on every path. F1: a retry rechecks a notice it already delivered (fix: look up the deterministic row first, used only to skip; a lookup fault takes the full path). K1: a reassigned role gives a second row (wording fix). K pre-deploy: the #4168 role -Verify (Core User prvCreate/prvAssign on the outbox removed) must pass on any environment before 407a deploys. K4: three comments. K3 accepted: the notice carries one bit about the rule; only SystemAdmin authors rules.
- **2026-12-13: 407a pass 2 (Opus, whole task, 322e9da6d1): ACCEPTED.** F1 closed (5 seeded breaks fail); the lookup only skips, and a fault takes the full path; one writer. K ruled: a role that resolves to no one on a retry records a delivered notice as refused (run record and telemetry only; same root cause as the open resolve-fault limit). Issue plus a wider note asked for. It merges into the rules branch; the #4168 role -Verify is a pre-deploy condition per environment.
- **2026-12-13: OWNER GO in this session: "Yes, all three"** for (1) deploying d05d1c3e10 to dev as candidate 83, (2) merging #4263 at f53661060a, and (3) merging #4261 at bf71b8df66. Merges are pinned to those heads by rules-engine; 407a follows in its own PR.
- **2026-12-13: #4261 merged as 78bfbeb4c2** (rules-engine, the owner's go in its session as well); it rides candidate 84. **Team notices (owner's question via rules-engine):** uac-r2 teams are security teams only (D-11 BU owner teams, Secure Record Owners, content owner teams); do not reuse them as notice audiences, because membership grants access. Requirement for a new notice group: no roles and no owned rows (guarded); app-only, admin-managed membership; per-member gates (one enabled user, external skip, CheckAsync on the named record, per-recipient outbox row); dedupe; a coded cap; empty or unreadable sends to nobody. Round 2 item 9 ("no fan-out to a team") needs an owner amendment.
- **2026-12-13: #4263 head f08409d903 ACCEPTED (scoped):** the Pester fix adds native-create-surfaces entries for sprk_policy, sprk_policyversion and sprk_rulesimulation (system, quick create off, Assign hidden, New kept) plus the RibbonDiff hides; no BFF change. Merge pinned to that head once green.
- **2026-12-13: onboarding 063 census waiver (ImportBatchSignalClaim.cs, sprk_processingjob job type 8, 609535a815) ACCEPTED** as a transport marker (same shape as the DataverseServiceClientImpl processingjob waiver). Condition: no user role may hold prvCreate on sprk_processingjob (a pre-created row at the predictable id would suppress a claim); if one does, remove it, or verify createdby = the app user before treating a row as claimed.
- **2026-12-13: OWNER confirmed in this session: "yes deploy 83 when ready"** (d05d1c3e10), clearing the "nothing deploys" question relayed from rules-engine (that applies to the rules work).
- **2026-12-13: round 2 item 9 AMENDED (Path B), owner decision in rules-engine's session: "1. follow your recommendation 2. assign paralegal fallback".** Rules notices may go to a notice group that grants nothing (no roles, no owned rows; guarded), with admin-managed membership, per-member gates, dedupe and a coded cap; no security team is ever a notice group. An empty or unreadable group falls back to Assigned Paralegal 1, coded and counted. Project CLAUDE.md §3 is updated. The notice-group build is a new rules-engine task: two passes.
- **2026-12-13: #4263 merged as 19cf72f232** (pinned to f08409d903). Candidate 84 queue: #4261 (78bfbeb4c2) and #4263 (19cf72f232). Pre-deploy for the rules content: #4168 role -Verify on dev before 407a deploys (407a is not in master yet).
- **2026-12-13: PR #4268 (407a to master), head 3ffe04c308: access-ACCEPTED.** Merging it into master 19cf72f232 gives exactly the accepted 19db01b2d1 merge plus a TASK-INDEX row. Merge on the owner's go (rules-engine's session). Deploying it needs the #4168 role -Verify on dev first.
- **2026-12-13: onboarding 063 claim:** the createdby check (4ea19b3322) meets the condition. The lease-based claim (3733bfc79b, app-only row-version-conditional updates of status, lease and holder columns, no owner or person column) keeps the waiver. Added condition: also require modifiedby in the app-user set before trusting status, lease or holder; otherwise throw ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW. **Build 83 live** 21:14:03Z (a second process start at 21:16:33Z); the catalog 503 is signal-reevaluation (known, also on 82), and ai-catalog Degraded is contracts-r2's 4 unseeded consumer rows (benign).
- **2026-12-13: build 83 (d05d1c3e10) GATE PASS** over 21:14–21:46Z: 87×200, 3×204, 10×401 (anonymous only), 1×503 (/healthz/catalog, signal-reevaluation, known); 1 start-up Polly timeout (known); 1 Kiota InvalidOperationException from a Graph 503 with an HTML body on the mailbox delta poll (filed as #4269; no Graph or mailbox code changed 82→83); census normal. Notices sent to 12 sessions.
- **2026-12-13: owner in this session: "Deploy 84".** Candidate 84 = master 19cf72f232 (#4261, #4263) plus live 83 (contracts-r2 d05d1c3e10, not on master). Merging them conflicts in 2 ArchTest files (ADR010_DITests, RouteAuthorizationGuardTests.Ledger), so contracts-r2 is merging master into its branch; I check the ledger resolution, then deploy that SHA and confirm the SHA with the owner. #4268 (407a) is not merged, so it is not in 84.
- **2026-12-13: candidate 84 prep:** contracts-r2 merged master 19cf72f232 at 9b21d0dd21; the ledger resolution is accepted (only their already-live agent-profile line, the 168→169 counter and the waivers). DEV role -Verify (rules-engine, owner OK there): NOTIFICATIONOUTBOX-4168 FAILS with 6 removals pending on Core User. An owner decision is pending here: apply the removals and include 407a (1570404fa6), or cut 84 at 9885fe04ab. **IP 037b2c (completion by a non-starter, 402875c38b): Opus pass 1 running.** Rulings: completer stamp option (c) via existing writer-only progress, first completer wins; "rightId null" OK with a fixed shape, and a confirm-read fault or no match gives the generic refusal with nothing written; tests in data-mutation accepted. word-add-in signed-in probe on 83 passed (App Insights clean).
- **2026-12-13: IP 037b2c pass 1 (Opus, 402875c38b): FIX.** F1-1: a confirm-read fault or mismatch wrote per member and set the run Failed; it must be the generic refusal, with nothing written and the status unchanged. F2-1: a hidden member could be dropped from the run row (a completion must never shrink the member list). F4-1: the completer stamp via progress (first non-starter wins). K1–K4 accepted; extend the no-leak guard to fault-path logs.
- **2026-12-13: OWNER in this session: "Yes include and then proceed build 84"** (apply the NOTIFICATIONOUTBOX-4168 removals on dev and include 407a). The removal dry run on dev is REFUSED until one declared change is applied first: Spaarke Basic User prvReadsprk_notificationoutbox None→Basic (NOTIFICATIONOUTBOX-4177, from #4248). That add was not in the question asked, so I am asking the owner before applying it. The 6 removals are confirmed pending (Deep on the root Core User; no stray BU copies).
- **2026-12-13: DEV roles changed on the owner's go in this session** ("Yes give permissions" / "Yes give read access"): NOTIFICATIONOUTBOX-4177 applied (Basic User prvReadsprk_notificationoutbox None→Basic; -Verify -ChangesOnly PASS), then NOTIFICATIONOUTBOX-4168 removed (Core User Create, Write, Delete, Append, AppendTo and Share on sprk_notificationoutbox; -Remove -Verify PASS on the root role and every BU copy). The rollback command is printed by the script. 10 pre-existing depth drifts were reported and left (issue filed). 407a can now ride candidate 84.
- **2026-12-13: rules 407b (email draft) design rulings.** D2: D-11 team ownership (this corrects the earlier "recipient owns" wording); sentby = the recipient; acceptable only while the content is fixed text plus code, rule key and link (field merge would need a new review); the recipient passes the Notify gates first. D3: a found or duplicate row counts as delivered only if createdby = the app user AND sentby = the recipient, otherwise a coded rules.email.id_taken drop (a read fault counts the same); the id stays deterministic. D4: option (b): a census ratchet ArchTest of every code site that system-creates sprk_communication, pins that the generic engine nodes cannot target it, and Draft only with no send path; RecordCreationService is unchanged. **Candidate 84 = d9ca29afae** (contracts-r2 + master 263989db3a: #4261, #4263, #4268, #4271); build and tests running in C:/wtdep84.
- **2026-12-13: word-add-in 156 plan (re-filing an email document moves its Communication) rulings:** D2 delegate the movable set only; D3 no-person writers refused before any write; D5 keep the 080 push refusal; D6 a uniform deny. The gate checks Write on the document and C, AppendTo on the target and F3 as the caller before any write (no half state); the round 87 floor is kept (C's own stricter values never lowered, including on unfile); no new share logic; post-write failures go to M5/409. The chat update_record link-column gap is pre-existing and closed by 156. Two passes on code.
- **2026-12-13: 407b owner rulings (rules-engine's session):** fixed text with no field merge in R1; External intents are still executed as a marker-only internal draft. uac-r2 conditions: no external identity anywhere in the draft; the same gates, ownership and census as internal; no send path and no relaxation (existing send checks apply when the person sends); tests pin no send and no recipient resolution for External.
- **2026-12-13: 407b D3/D4 conflict ruled: option (A).** RecordCreationService upserts by id, so a deterministic id would overwrite a planted row. Add a narrow CreateOnlyRecordId: one factory from (intent, recipient), with EmailDraftHandler as its only caller (ArchTest), sent only with If-None-Match: * and no upsert fallback; 412 → a typed id-taken → the D3 createdby/sentby check, otherwise a coded drop with the row untouched. FreshRecordId/DI-183 unchanged; must-fire tests that a 412 never leads to a PATCH; conflict-check plus field-mapping notice.
- **2026-12-13: IP 037b2c fix round (a87853d4c5) rulings.** (1) The pending completer may sit in sprk_completedbyid while Completing, but every reader shows it only at Completed (tests per reader, note for b3). (2) A run-key mismatch in B's own reads gives the generic refusal with the status unchanged and nothing written; never Failed on B's account (must-fire tests, leak guard). (3) Created-but-unlisted rights are K only if they are ordinary rights and the next commit settles them (otherwise an issue); a Failed progress never records a completer. Pass 2 runs on the final head.
- **2026-12-13: IP 037b2c pass 2 on c5c0136c9e: FIX, one F4** (pin the StoredCompleter readers in IpWizardRunBindingGuardTests, or a source scan). F1-1, F2-1, F4-1, rulings 1-3 and G5 hold; the leak guard is not vacuous; 9639/0 and ArchTests 3593/0. K accepted: a no-op re-commit by B makes B the completer (b3 words it as "completed the run"); refused non-transient creates write progress as on A's path; a transient fault stays 403 (a 503 would let B tell before-create from after-create); B survives A's later Failed; owner-team native reads (K7). Accept after a scoped check of the fix diff.
- **2026-12-13: IP 037b2c ACCEPTED at 01bc61d0a9** (the F4 pin on StoredCompleter readers, with must-fire and must-not-fire controls and a real-assembly probe; scoped check of the fix diff).
- **2026-12-13: rules 407c (notice groups) pass 1 on 7a25ba4a21: FIX.** F1: delivery must check that the team holds no shares (top-1 POA read with a nonzero mask → Ineligible has-share; a fault → Unreadable), because users can share to Access teams. F4: a vacuous ArchTest, plus a notes correction (no per-call gate; groups are empty on the interactive path). Small fixes: count drops once on the final delivery; the validator rejects upper-case person codes as group keys. K: dedupe against undelivered person intents (issue); -Verify limits; predictable outbox ids need the #4168 role -Verify per environment; all members dropped → no fallback; overlapping groups notify twice. Answers to (1)-(5) given. Pass 2 on the fix head.
- **2026-12-13: rules 407b (email draft) pass 1 on 0a8c8d48e3: FIX.** F1-a: the create-only PATCH with If-None-Match is unproven live (the keyed variant answered 404 on dev) → a dev probe (create, re-create → 412 code, createdby vs WhoAmI, delete) needs the owner's go in rules-engine's session; map only the probed 412 code. F1-b: a transient read fault must retry, not drop as id_taken (except on the final delivery). Small: a ratchet on ForSystem() caller types alongside the table census. K: alternate-key 412 handling (note correction), a doc slip, the createdby same-identity assumption (fails closed), and no share to sentby (narrower than D-11). Q2: no widening beyond D-11.
- **2026-12-13: rules 407c (notice groups) pass 2 ACCEPTED at 5760d920a1.** Conditions: a runtime refusal of upper-case person codes as group keys in NoticeGroupsOf (scoped check); before configuring any group in an environment, a read-only SDK share probe through the BFF identity, plus Test-NoticeGroups -Verify and the #4168 role -Verify (runbook). K: the share check isn't re-run between members within a delivery. Merge to master on the owner's go in rules-engine's session; rides the candidate after 84.
- **2026-12-13: 407c conditions met at 1d70b8b860** (runtime refusal of upper-case person codes, with tests; the pre-configuration runbook in task-700). ACCEPTED at 1d70b8b860.
- **2026-12-14: #4111 confirmed fixed on dev** (02:30Z nightly succeeded; /healthz/catalog 200 on 84). **#4281 (DI-200), a Signal created without regarding stamps for up to 5 minutes: accepted as K (a delay only).** ontology traced every reader: the owner is set at create from the resolver's derived stamps; the BFF route gates on the core pair; the contact plane serves invoice-family Signals only; the family/share mirror only narrows; no index path. Not traced: To Do/communication subjects (gap noted in the issue).
- **2026-12-14: rules 407b (email draft) pass 2 ACCEPTED at d972f7f423.** The dev probe (owner go in rules-engine's session) proved a by-id PATCH with If-None-Match: create → 204, a repeat → 412 0x80040237, no overwrite. K: the code-format regex is narrow (fails to create_failed, never an upsert); the alternate-key code is shared (fails closed); createdby vs the app identity is a post-deploy check (also covers EnvironmentCredential); the ratchet reach. Merge on the owner's go there; rides the candidate after 84.
- **2026-12-14: build 84 d9ca29afae LIVE, GATE PASS** (owner go "Yes, deploy 84" for that SHA in this session). Started 04:13:16Z with one process start; 39×200, 4×204, 13×401 (anonymous); no 5xx; /healthz/catalog 200; exceptions at their 8-day baseline (a Redis timeout at start-up, the Organization.svc timeout plus 500, a socket error, an ID-link cancel); census steady. Unit tests 67,165 plus 1 known flake (55/55 alone); ArchTests 3538/3538; package 45.09 MB.
- **2026-12-14: 407c owner changes (cap hard max 500, over-cap/unconfigured → fallback, cross-group dedupe, advisory save-time check, the RV074 team codes) ACCEPTED at 3192e3c9dd**, with 3 small fixes under a scoped check: the schema description, the cap compared before filtering, and the dedupe comment/notes (timing-dependent drops in the earlier intent make the later skip, which is coded). K: dedupe predicts rather than observes; the save check blocks unrelated edits while a mapped team is bad; interactive commits fall back as group_unconfigured.
- **2026-12-14: 407c ACCEPTED at bf8122f24e (PR #4283)**: the three small fixes passed a scoped check. Merge on the owner's go in rules-engine's session → candidate 85.
- **2026-12-14: #4281 gap closed by ontology (owner asked):** the To Do, invoice-family and communication subjects plus Copilot/briefing/intake readers were traced and all fail closed. It stays a K; no stamp-at-create change.
- **2026-12-14: ebilling 196 (Procedure management page) design OK** (note at 0040104c20). A1: a client Xrm read as the user is OK (Dataverse-enforced; it never enables writes). B1: FileId/FileName only inside the gated ProcedureView; the content route's parent-Read check is unchanged; no sprk_storedfile grant; tests for a null file and the per-version filter. C1 OK. A form lock is UX, not a control. A launch id is a hint; 403 and 404 show the same state; no existence hints. B1's BFF diff gets a scoped check.
- **2026-12-14: candidate 85 queue:** master dd7a6fdb5e = #4277 9cdfa40d5c, #4282 407b e0af18050e (tree = accepted d972f7f423), #4283 407c dd7a6fdb5e (tree = accepted bf8122f24e), plus #4239 (Copilot plugin skill, no server code). Base = contracts-r2 4d543a6855 merged with dd7a6fdb5e (asked). Post-deploy: the 407b K3 createdby check on the first real draft; the 407c pre-config runbook before any group.
- **2026-12-14: #4285, master ArchTest red after #4282 + #4283** (407c's grants-nothing guard flags 407b's sprk_SentBy systemuser bind in the Notify folder). Ruled a false positive: scope the granting-write check to files that name a notice group type; flag owner/owningteam and /teams, teammembership or role binds, not /systemusers; with must-fire and must-not-fire controls; the outbox pin and XML checks unchanged. rules-engine fixes it; candidate 85 waits (contracts head 7ebb6c4dcb, its own BFF code unchanged since 84).
- **2026-12-14: #4286 (the #4285 guard fix, test-only) ACCEPTED at 437f29e23b** after a scoped check: scoped to notice-group readers; only literal /systemusers( binds pass; team, membership and role binds are flagged; controls present. Merge on the owner's go in rules-engine's session.
- **2026-12-14: rules 604 (read-only MCP rules tools) pass 1 on 3bad872f9b: ACCEPT, no F.** Before pass 2: K1 the filter and tool share one internal-caller method (no parallel copy); K2 the ledger/IL pin on the explain tool's AuthorizeAsync. Optional: K4 text. K3 accepted (SourceActionId shown as in REST 419).
- **2026-12-14: rules 604 pass 2 on ceaa6ce966: FIX, one F2 (correctness, not access).** The list tool drops, uncounted, rule-less "could not decide" reasons (mixed or unknown hit policy) and says "No rule applies" → add unattributedCount, a text line and a test. Access verified on the whole task (the filter is unchanged, no external admission, hidden = absent, G5 order, non-vacuous guards). Accept after a scoped check of the F2 diff.
- **2026-12-14: rules 604 (read-only MCP rules tools) ACCEPTED at c2f7f3c66e** (two passes; the F2 fix got a scoped check: unattributed reasons counted, no "No rule applies" while one exists). Merge on the owner's go in rules-engine's session.
- **2026-12-14: #4286 merged → 1350643e32 (master green).** #4288 (604) has the owner's merge go plus their decisions (the list = this Action's evaluated rules; the additive dueDate fields approved); candidate 85 waits up to an hour for its merge SHA.
- **2026-12-14: #4288 (604) merged → b6bd13d110** (tree = accepted 006523304c). Candidate 85 = contracts-r2 7ebb6c4dcb + master b6bd13d110 (asked).
- **2026-12-14: candidate 85 = 64743ce5be** (contracts-r2 + master b6bd13d110). Release build: 0 errors. ArchTests 3563/3563. Unit tests 67,385 passed, 7 failed: the ProvisionProject flake, plus 6 NoticeGroupSeamTests failing with the test DI missing RecordCreationService (#4294; the 407b and 407c combination; production registers it unconditionally at OfficeModule.cs:76). Owner asked: deploy 85 as is (test-only fix in 86) or wait for the fix.
- **2026-12-14: rules 411-pre (sprk_officetimezone, writer-only) review on 97e0c8764e: FIX.** The reader trusts the stamps alone; it must also require EngineTaskRow.IsAppCreated (K3 ruling), with must-fire tests and the 411 POML amended. K: native edits stay trusted until field security (add the column and the candidate payload to the K3 list); the own-calendar zone applies only on a moved roll (ambiguous otherwise, fails closed); a null run hash must count as missing (one line); aliases count as ambiguous. Writer-only, TZDB pinning and resume checks hold. A scoped check on the fix.
- **2026-12-14: rules 411-pre ACCEPTED at 5bff4c24c3** (scoped check: the reader requires IsAppCreated; a null run hash counts as missing; K1-a pinned; the K3 field-security list extended). The merge and the DEV schema apply are each on the owner's go in rules-engine's session.
- **2026-12-14: owner go "Yes, deploy 85" for 64743ce5be** in this session (6 test-setup failures from #4294 known; the fix rides 86). Deploy started.
- **2026-12-14: ebilling 196 + ISS-074 (#4284) design (publish blocked while drafting is pending) OK** with conditions: authorization before any 409 or 503; a TTL on the pending key with the run lock as backstop; owner-checked release, including on an enqueue failure; lock then key, held through the write; a test matrix including an unauthorized caller. One Opus pass on the BFF change plus a scoped check of B1. The owner chose A1/B1/C1.
- **2026-12-14: word-add-in 156 build questions ruled:** Q1 token and named-principal forms of one Write-on-C rule set (the principal comes from the run record, is enabled and internal; Empty → refuse; same matrix through both). Q2 the Resolved status is written impersonated as that person after the same check; failures → M5. Q3 the body mapping is by result kind, byte-identical to ordinary-document bodies. Q4 one shared completion step; PATCH /filing unchanged. Two Opus passes on the code.
- **2026-12-14: IP 037b b3 rulings.** (1) A fixed-body app-only link writer in one pinned family with b4's writer: ids from the run row, member/basis PRIORITY links only, the job re-reads the run state/key/hash, found rows count only if createdby = the app, D-11 owner. (2) Carried claims only from the hash-bound canonical inputs (a version bump if added); a missing target is skipped and coded; no app-only lookups; readers keep trimming by target Read (a test). (3) The Decision Record is keyed on (run, final status), append-only; the completer only from a Completed run. Two passes each on b3a and b3b.
- **2026-12-14: word-add-in #3880 plan (Message attachments filed like their message) OK with conditions:** rule (c) tests run through the new path, plus a floor test; Direct/internal-only audiences are not filed (an audience is never widened; a different choice comes back as a design); a test that the 160 veto holds after filing; the container stays as K (broker-only; JIT grants follow the record); the compensate marker holds ids only. The schema add is on the owner's go. Two Opus passes on the code.
- **2026-12-14: candidate 86 queue:** #4293 → 537e6849ae and #4295 (411-pre) → 84cef7bb92, both merged on the owner's go in rules-engine's session. The DEV schema was applied on the owner's go there: 2 created (sprk_officetimezone, sprk_candidatepayload), -Verify PASS. Both are on WriterOnly and the K3 field-security list, not yet field-secured.
- **2026-12-14: rules 411d miss notice: option (b), one shared per-recipient delivery entry** (same gates and order; NotifyHandler unchanged; only K3-trusted Tasks; recipients are the Task slot assignees, each through CheckAsync, no fallback without the owner; check every record the notice reveals, which also answers 407a Q3; kind task-missed; the outbox id includes the due date; the kill switch covers the notice). One Opus pass; a second if NotifyHandler's order changes.
- **2026-12-14: build 85 64743ce5be LIVE, GATE PASS** (started 18:45:26Z, one process start; package 45.14 MB; 31x200, 7x401 anonymous only, no 5xx, no exceptions, no failed dependencies). Rollback = 84.
- **2026-12-14: IP 037b3a: a job-written sprk_iprightlink stamps the run's requester** (from the re-read run row; no person → coded refusal, never a fallback; provenance only, never access; a test per writer). The column add (sprk_iprightlink.sprk_createdbyperson) is on the owner's go in ip-module's session. Drift, stuck-Completing and links_dropped accepted as K. Two passes when the head is sent.
- **2026-12-14: candidate 86 c8a650fcf8 tested** (85 + master 84cef7bb92: #4293, #4295 411-pre; the server change is 411-pre only). Release build 0 errors; unit 67,454 passed, 1 failed (the ProvisionProject flake, 55/55 alone; #4294 is fixed); ArchTests 3563/3563. Waiting for the owner's go.
- **2026-12-14: rules 411a+b+d review on 44ed4042fa: FIX** (F1: the sweep restarts its cursor each run, so permanent skips can starve real misses past 10k rows; F2: a non-concurrency fault on one row aborts the run). The access rulings hold: checking "already delivered" first is safe (skip-only, byte-equivalent move); notice before mark has bounded retries and no double send; a due-date race is K. K for the runbook: the first enable sends final-attempt notices; DateOnly due dates are a precondition. A scoped check on the fix.
- **2026-12-14: rules 411a+b+d ACCEPTED at 74984438c6** (scoped check: the query narrows by the K3 trust rule and the skip classes, with nulls kept; a Redis cursor across runs, written by the lease holder, wrapping on a short page; a per-row fault catch). The merge is on the owner's go in rules-engine; the sweep stays off until the runbook preconditions hold.
- **2026-12-14: owner go "Yes, deploy 86" for c8a650fcf8** in this session. Deploy started.
- **2026-12-14: candidate 87 queue:** #4302 (411 a/b/d) → 05ca0e6d3c and #4298 → 70a6255eba; the sweep ships off. **411 follow-up conditions (owner chose a Paralegal 1 fallback):** fallback only when no assignee is eligible; the matter comes from the trusted row; the same gates including CheckAsync on the Task; the envelope names only the Task; the same outbox key; coded and tested. A watch-item TaskMissed must be K3-trusted, take ActionRegarding from the run, and send no notice. Wording change OK. One Opus pass.
- **2026-12-14: build 86 c8a650fcf8 LIVE, GATE PASS** (started 21:37:08Z, one process start; package 45.15 MB; 31x200, 7x401 anonymous only, no 5xx, no exceptions; one Organization.svc 500 and the census at baseline). Rollback = 85. Candidate 87 394e825df6 in test.
- **2026-12-14: candidate 87 394e825df6 tested** (86 + master 05ca0e6d3c: #4302 411a/b/d with the sweep off, #4298). Release build 0 errors; unit 67,537 passed, 1 failed (the ProvisionProject flake); ArchTests 3569/3569. Waiting for the owner's go.
- **2026-12-14: owner go "Yes, deploy 87" for 394e825df6** in this session. Deploy started.
- **2026-12-14: rules 411 follow-up (Paralegal 1 fallback, wording) on 50cad48541: FIX.** F1: the catalog label "Task missed" still reaches sprk_eventtype.Name. F2: a paralegal fault is miscounted. F3: the query columns aren't pinned. Question (b) ruled as a fix in scope: an identity-read fault on the miss path becomes transient through an opt-in flag (NotifyHandler unchanged; the skip stays fail-closed; it never triggers the fallback). K: a re-pointed source action is bounded by CheckAsync on the Task; a slot-edit race. The 411c split is OK. A scoped check on the fix.
- **2026-12-14: build 87 394e825df6 LIVE, GATE PASS** (started 23:02:41Z, one process start; package 45.16 MB; 31x200, 12x401: 11 anonymous plus 1 incoming-webhook, at its 8-day baseline of about 2/day; no 5xx, no exceptions; Organization.svc 500 and the census at baseline). Rollback = 86.
- **2026-12-14: rules 411 follow-up ACCEPTED at 775e7de61c** (scoped check: an opt-in transient external fault on the miss path only, with the final delivery a fail-closed skip that never triggers the fallback; the fallback counts and the query columns pinned; the catalog relabelled). K: the committed release bundles keep the old label until the owner signs off a re-cut. The merge is on the owner's go in rules-engine.
- **2026-12-14: ebilling 196 Procedures permission flags OK** (the owner chose server flags): each flag calls its write route's own check as the caller (a test pins flag ⇔ route across the role matrix); a fault gives false; UX only; no flags on a 404; any new permissions route declares its authorization; RuleReview (#4301) fixed the same way. One Opus pass on the PR (B1, ISS-074, the flags).
- **2026-12-14: 196 flag clarifications:** the per-version flags share CallerVersionRightsAsync; keep the 403 only if an unknown id gets the same answer (NFR-01), otherwise make them uniform (404 preferred) in this PR; GET /permissions answers 200 false for non-admins and declares a reasoned waiver for RouteAuthorizationGuardTests.
- **2026-12-14: candidate 88 queue:** #4304 (the 411 follow-up, sweep off) → 61575f2b77 and #4303 (seam tests now block) → 87b4c04944; contracts-r2 asked to merge master. The DEV relabel of option 100000004 to "Date passed" was done on the owner's go in rules-engine. The 2027.Q1 re-cut comes to me only if it adds Notify, notice-group or role references, or new Create targets.
- **2026-12-14: the 2027.Q1 re-cut (new ids draft2 and full-draft2) needs no gate review:** rules-engine reports 9 office catalogs and 11 signal maps added, all 46 rules byte-identical, two system Task types with no role or table field, and no Notify, notice-group, role or Create content. The merge and the DEV import are on the owner's go.
- **2026-12-14: 196 flags status accepted:** NFR-01 already holds (an unknown id and an unreadable one give the same 403); /procedures/permissions declares CreateProcedure() with no filter change. The two items found are fixed in the PR: the RecordingPrivilegeProbe fake must honour FaultFor (the fault tests are proven with a seeded break), and the stale ledger citations are updated.
- **2026-12-14: candidate 88 7ec14b022b tested** (87 + contracts docs/seed scripts + master 61575f2b77: #4304 411 follow-up, sweep off; #4303). Release build 0 errors; unit 67,579 passed, 1 failed (the ProvisionProject flake, 55/55 alone; already filed as #4252 and others); ArchTests 3569/3569. Waiting for the owner's go.
- **2026-12-14: ebilling 196 PR #4306 on d8ce915316: no F findings; ACCEPT after three small fixes** (K2: read back the /draft run lock; K3: publish returns any membership outcome before the lock; K4: test verify), then a scoped check. K1 is filed: IdempotencyService take and release are not atomic (existing code; the very unlikely key race is logged run_lost).
- **2026-12-14: ebilling 196 PR #4306 ACCEPTED at d20d20ba3b** (scoped check: the /draft run-lock read-back gives 503 with both keys released; every membership outcome is returned before the lock; test verify). The merge is on the owner's go after a rebase, with CI green including the full ArchTests. K1 is tracked in #4300.
- **2026-12-14: owner go "Yes build 88" for 7ec14b022b** in this session (in reply to "Deploy build 88 (7ec14b022b) to dev?"). Deploy started.
- **2026-12-15: intake #4307 (analysis service-request anchor) AGREE at f4a74196bb** after two Opus passes (the new audience is internal readers of the request and every other anchor; everyone else gets the uniform 404). Pre-existing items to file (intake): **F1** the chat context-mappings route has no effective read rule (a string id, so the filter is a no-op; any internal user can ask for any id; sprk_analysis vs sprk_analysisoutput disagree), to be fixed next as its own PR with two passes; the dataverse.* tools skip the SR-internal rule for external-flagged users (#4308); send-time mapping checks the row, not its anchors (K, file). The merge is on the owner's go.
- **2026-12-15: #4307 issues filed:** context-mappings F1 → #4309 (its own PR, two passes, the owner decides when); the dataverse.* tools → #4308; send-time mapping → #4310. The cosmetic commit 634b9ef5c9 changes log text only.
- **2026-12-15: build 88 7ec14b022b LIVE, GATE PASS** (started 02:43:44Z, one process start; package 45.17 MB; 31x200, 7x401 anonymous only, no 5xx, no exceptions, no failed dependencies). Rollback = 87. rules-engine cleared to import 2027.Q1-full-draft2 (owner go).
- **2026-12-15: rules 2027.Q1-full-draft2 imported on DEV** (owner go, rules-engine; applied 03:14:28Z, 0 handler failures; the catalog now reads "Task date passed" plus 2 system Task types; the recalculate job found nothing to compute: 0 date changes, no change set). This was after the 88 gate window closed.
- **2026-12-15: candidate 89 queue:** #4307 → 7eeccfa541 (merged on the owner's go); contracts-r2 asked to merge master on top of 88.
- **2026-12-15: word-add-in #3880:** the owner approved the 659490007 schema add (the live dev add before the deploy) and "don't file" Direct/1:1 messages (condition 2 settled); conditions 1, 3, 4 and 5 resent. **156 G2 → option (a)** (inherited follows the new parent, a stricter parent raises, an unfile never lowers), matching D7 (only sprk_document records its own narrowing). **Owner question:** a communication set stricter by hand (round 87) loses that on a re-file to a looser parent, because communications have no own-narrowing record. Fix = add sprk_communication to RecordTables plus its writers and a backfill (core/schema). Word-add-in files the issue.
- **2026-12-15: the communication own-narrowing gap is filed as #4311** (owner decision: keep D7, or give communications their own narrowing record). 156 takes (a) with a D7 assertion; the #3880 build has started. Two passes each.
- **2026-12-15: candidate 89 HELD by contracts-r2:** its restricted-material scan (one name rule) matched rules-engine docketing release content from master 563592fb7c (2027.Q1-draft2 and full-draft2). It is likely a name coincidence (live 88 already holds 13 matching docketing files), but contracts-r2's rule is "stop on any hit": the owner must rule in contracts-r2's session. The merge was aborted and the branch is unchanged at e63e9f8b4c.
- **2026-12-15: #3880 build (local, not pushed):** U4 (the email path's JIT writer grants follow the container) filed as #4313; the U5 marker holds ids and hashes only; the Direct signal (no typed regarding, or a thread row that is Direct or missing) is accepted. Shared master defect found by U1 and fixed in b60773984f (CoreAncestorResolver: an own Restricted equal to the parent's value was recorded as inherited at create). It stays a separate commit; tests required: own vs inherited pair, the .eml pair, and no rewrite of existing rows (a dev count only, with any backfill an owner decision). Two Opus passes focused on it.
- **2026-12-15: messaging #4314 (#4211/#4212) CHANGES at 7bd9b730d1** after two Opus passes. #4212 and the undo scoping hold. F1: the #4211 sender-can-read check is gated on Join being null, but the owner step always returns a join for a Direct audience, so the check never runs in production (the rig omits the owner step: F3). F1 (masked): the rights read maps 404 to None right after the create; it must re-ask and split Unknown from None (still failing closed). K: null query = keep; the doc limit when the undo delete fails after a grant; a deterministic refusal answers 503 "try again" (file); a pre-existing NoGrant or party reply (file). Dev check: the app user holds the act-on-behalf privilege (yes/no only), and there were no 403s on rights reads in 7 days. A full pass runs on the new head.
- **2026-12-15: #3880:** tests for the shared fix landed in 998728f77b (seeding proof: a revert fails the must-fire cases); the backfill covers Email+Message (863dd87c3c). The same defect class on RecordCreationService (a user-created document set Restricted under a Restricted matter is recorded inherited) is **#4315**, routed to field-mapping to fix by reusing b60773984f after it lands; two passes. The dev count is counts only; any backfill write is the owner's decision.
- **2026-12-15: dev count for the b60773984f defect class (word-add-in, read-only):** 0 rows recorded the wrong way (10 candidate .eml rows, none narrowed, none above Standard), so no dev backfill is needed. The #4315 path cannot be counted from stored data alone.
- **2026-12-15: #4315 plan (field-mapping) AGREED:** stage OwnNarrowing(own) for a caller-supplied Limited or Restricted value through the b60773984f path, with no second copy of the rule; a caller's record is still refused. Mapped value: inherited only when the server applied the mapping in this request and the value is unchanged; a client-supplied value equal to the parent counts as own (errs toward stricter). Cut from master after #3880 merges; start on the owner's go there; two passes.
- **2026-12-15: 156b R5 narrowed (word-add-in):** sprk_relatedcommunication, sprk_email and sprk_isemailarchive are refused on every document. sprk_parentdocument is refused only when the document is already an email document or the new parent would make it one; otherwise 188 r4d applies (its 7 tests unedited). Conditions: the classifier runs as the app before the write and refuses when it cannot decide; moving away from an archive is refused; one shared rule for the 156a/b/c paths; an invisible target gets the uniform not-found before any 400. Deviations accepted. The RefileCompletionStep guard edit is accepted only with must-fire controls (a skipped hook; a hook missing the restamp, refresh or reconciler). A pre-existing PATCH /filing Signal gap (200 status-changed) is filed by word-add-in.
- **2026-12-15:** the PATCH /filing Signal gap is #4316; the 156b conditions and the guard controls are passed to word-add-in's build.
- **2026-12-15: word-add-in #4320 (#3880) CHANGES at 18db1927aa** after two Opus passes. b60773984f and its callers, the 160 veto, the classifier/R5, the backfill scope and the marker are clean. F1: the Direct check never sees the request's thread at materialize time (a 1:1 reply with a matter association is filed); F3: the tests seed the thread on the row. F1 (confirm by test): a message regarding only a contact, account or org files the attachment with a BU-team owner wider than the message's; file only when the message has an ownership-parent filing. F1: a Direct message filed then unfiled can leave its attachment with the matter team (the content-row move skips filed rows). K: pre-PR attachments are outside the backfill (narrower). File: pre-fix rows with a staged own value equal to the parent's (dev count 0). A full pass on the new head.
- **2026-12-15: #4320:** word-add-in accepted items 1-4 (one commit each, with tests and seeding proofs); item 5 is stated as a K (no stamping without the owner's go); item 6 is filed as **#4321** (count-then-repair per environment, dev 0, any write is the owner's call). A full pass on the new head.
- **2026-12-15: #4314 at c9a42d11c2 CHANGES (full pass):** the gate and rig are fixed, and the 404 re-ask is bounded with no fail-open. F1: the strict-pair exemption relies on the owner-step repair, which does nothing without a resolved Direct team or after an owner-write fault; routed pairs skip the check. Fix: re-check the sender after the owner step for pairs and fail with the undo if they still cannot read. F1: NoGrant joins (no type, or record-anchored without a typed regarding) are never checked; check every join that is not AnchorRecordMembers (overlaps #4319).
- **2026-12-15: 156b done locally (word-add-in):** the parent rule errs toward "email document" and refuses on any fault, missing row or non-document; clearing is refused; seeding proofs given. Condition 4: KEEP the route's existing 403 (AppendTo and narrowing run before the 400, and the 403 is identical for invisible and unwritable targets, so it is uniform); add a test that an invisible target with a refused field gets the 403, not the 400. The guard edit is accepted with its controls. 156c next; two passes on the whole of 156.
- **2026-12-15: #4314 at f50797f6a4:** item 2 (NoGrant joins checked) and K3 are fixed, per messaging-r4. Item 1 (the strict-pair exemption's repair needs the Direct team) is held for the owner. uac-r2's offer: (a) exempt only when the Direct team resolves at check time, otherwise the existing undo (closes the deterministic unconfigured case); (b) file and log the fault-after-resolve residual; (c) file routed-pair sends (pre-existing). One full pass on item 2 + (a).
- **2026-12-15: #4320 at b8466bcacc:** items 1-4 fixed (per word-add-in); the item-3 correction (without the check the filing fails with record_owner_no_source, so nothing widens; #4322 is functional). The secure-unfile variant is K (fails closed), filed as **#4323**: option 2 as a later task under uac-r2 review; options 1 and 3 rejected. A full pass is running.
- **2026-12-15: #4320 at b8466bcacc CHANGES (full pass):** items 1 and 2 verified; the secure K is fail-closed. F1: the item-4 exemption moves any Message Attachment-typed document matching the old owner whatever its current filing, so on Direct and 197a unfiles an attachment re-filed by hand to a Restricted record widens to the Direct or creator BU team. sprk_sourcetype is not field-secured, so a source type can be forged on 197a. Fix: exempt only an attachment whose filings are all prior filings of the message; no widening keyed on sourcetype alone. F1 (functional): a contact-only attachment has no regarding link, so it never follows a later re-file. Item 3 test comment and owner assertion.
- **2026-12-15: 156c (word-add-in, local):** the AI update paths go through the gate with one shared delegation. An unfile of C through an email document on the AI paths is **refused (a)**: the user unfiles the Communication itself. K: DataverseUpdateHandler's app-only gate read separates email from ordinary documents for an invisible id; accepted only if the handler is deleted (D4) or has no caller at merge, otherwise run a uniform not-found as the person first. If the reported missing inherited-AP refresh on the chat-tool and action-core re-file paths is confirmed, it is an F: fix via RefileCompletionStep with must-fire tests.
- **2026-12-15: #4320 at 14a25f7f93: runtime ACCEPT (full pass)** (the move only goes to the message's own audience; the resolver adds the prior filing only; the contact/org columns grant no runtime Read). Before AGREE: Backfill-RecordOwnership.ps1 lists sprk_relatedcontact as an owner source for documents, unlike the resolver, and the new contact link would let -Apply re-own an attachment to the customer BU (fix in the PR); a test for IsAMessageAsync's fail-closed catch. K: the communication type is user-writable (bounded).
- **2026-12-15: 156c part 2:** DataverseUpdateHandler now gives a uniform not-found as the person before the gate. CONFIRMED master defect: the AI re-file paths (DataverseUpdateRecordHandler, UpdateRecordActionCore) never refreshed the inherited AP; fixed through RefileCompletionStep with seeded tests. Action-core delegation **(a)**: refuse every non-Unchanged / non-OwnRefile decision (a playbook can no longer re-file an email document; this closes a silent alignment break); file the actor-abstraction follow-up. (c), an app-only write as a named person, is rejected (an auth change). NamedPrincipalRightsSource stays in 156 only if a production path calls it.
- **2026-12-15:** the filing-core actor abstraction follow-up is **#4325** (uac-r2 review; option (c) rejected). 156 (a) is building; NamedPrincipalRightsSource will be removed unless a production path calls it.
- **2026-12-15: word-add-in #4320 (#3880) AGREE at 474d385fb0** (two Opus passes on 18db1927aa; full passes on b8466bcacc and 14a25f7f93; a scoped check of the last diff: the script drops the contact owner source; a fail-closed catch test). K list in the PR: #4313, #4317, #4321, #4322, #4323, #4324; pre-existing script mismatches #4326. The merge is on the owner's go; the 659490007 option must be live on dev before the BFF candidate carrying it.

## 2026-12-15 — #4328 (156, word-add-in) review at df81085c18: CHANGES
Two Opus passes (gate; inheritance). Build clean; targeted tests pass. Fix in PR: A1 sprk_emailmessageid writable by PUT/chat tool then CrossPathLink re-links app-only (refuse in gate + PUT; CrossPathLink links only unlinked archives); A2 field-mapping push/Repair can write sprk_sourcetype (refuse in mapping targets); A3 gate runs before caller AppendTo on new parent (check AppendTo first); B1 D1 marker pending lists documents never checked for the person; B2 DocumentsLeftBehind>0 read as done; B3 marker write failure ignored (prefer one write of C for move + Resolved); B4 gate delegates by class not by Follows. Ruling B4: a document that does not follow C keeps its own re-file, checked as the caller on that document only, never moves or confirms C. B6 tests: non-email C floor, must-not-loosen at each new refresh site, guard extension. To file: B5 field-mapping push re-files without inherited-AP refresh; A4 Rule C const resolution. Next: scoped check + one full Opus pass on the fix head.

## 2026-12-15 — #4328 rulings during fixes
- A3 → (b): keep the early AppendTo/narrowing check in PUT and the core's own check (two calls; fail closed). No "already authorized" field on DocumentRefileCore's request (new surface, skippable). DocumentWriteRouteNarrowingTests: assert at least once, plus a must-fire test where the early check allows and the core refuses.
- B3 fallback accepted: no mark held → no confirm, answer Unfinished; PATCH /filing 400 contract kept.
- A2 side effect accepted: no mapping (create or push) sets sprk_sourcetype on any document. word-add-in counts dev rules targeting it (read-only) and states it in the PR body.
- Filed by word-add-in: #4329 (B5), #4330 (A4).

## 2026-12-15 — #4311: owner go to build
Owner (this session, verbatim): "Yes my build it". A filed communication set stricter by hand keeps that level when re-filed under a looser parent (max(own, inherited), as documents); replaces D7's "a filed communication equals its roots" for communications. Building on fix/4311-communication-own-narrowing (C:\wt4311, from master 97fbe1ce58) via an Opus implementer; then two Opus passes; PR. DEV has no sprk_accessinheritance on sprk_communication: code must fail closed (raise only) until the schema exists; the dev schema step needs the owner's go here. #4328's CommunicationRefileAccessFloorTests pins the old rule: the second PR to merge updates it.

## 2026-12-15 — #4320 merged; its prerequisite verified
#4320 squash-merged on the owner's go (in word-add-in's session) as 396ea25d18. Read back on DEV: sprk_document.sprk_sourcetype option 659490007 "Message Attachment" is present. The next BFF candidate from master may carry #3880. It still also carries 563592fb7c (rules-engine docketing content), so it waits on the owner's ruling on contracts-r2's scan hit, as 89 does. #4328: 0 dev field-mapping rules target sourcetype (word-add-in's read-only check).

## 2026-12-15 — #4311 build rulings (uac-r2, under the owner's go)
The implementer escalated before coding. Adding sprk_communication to RecordTables fences the stamp-path writers, so the reconcile job's communication rules and several writers must move to the document decision. Rulings:
1. RestrictedFilingShareBar decides a filed communication on max(own, inherited), reusing the one decision. This follows from the owner's choice, matches the unfiled rule, and only removes access.
2. sprk_accessinheritance on sprk_communication is secured, in Set-AccessInheritanceSchema.ps1 with the same writer profile. This holds only if the audit shows every read and write of the record runs as the app; otherwise stop and report.
3. The work is split into A (core and writers), B (readers, incl. the share removal) and C (schema and gates); each is reviewed, then two Opus passes on the whole.

## 2026-12-15 — #4311: column added on DEV (owner go)
Owner (this session, verbatim): "Yes add the column and continue". Ran Set-AccessInheritanceSchema.ps1 with sprk_communication added to $Tables (the same one-line change piece C commits; self-test 29/29). Dry run clean, then -Apply: created sprk_communication.sprk_accessinheritance SECURED in SpaarkeCore, granted the BFF writer profile read/create/update, published; checks PASS (no other profile; both BFF app users can read). No row holds a record yet: re-run -Verify after the first BFF with #4311 runs its job. The live build 88 does not read the column.

## 2026-12-15 — IP 037b3a pass 1 (ccb84ea618): CHANGES (tests only)
No F1/F2. Creator ruling verified as built; IsTrustedForAccess leaves every other table unchanged (no cache bump needed); requester field-secured, app-only re-read. Fix: F3 guard counts only `IsStamped(` (method group / direct StampedChildTables read slip past) — count tokens, pin the sets to RecordCreatorPerson.cs, must-fire controls; F4 pin "refused before any read". K: K6 wording (plain membership mode lists link ids by creator — ids only); no-requester run stays Completing (logged); Readers 4/0/0 accepted. Pass 2 (full) on the fixed head.

## 2026-12-15 — #4328 round 2 (d6b5343ef6): AGREE
One full Opus pass plus a scoped check: A1–A3, B1–B4, B6 and the #3880 merge are FIXED (A3: byte-identical 403, no gate reads, for a hidden archive, a hidden ordinary document and a missing row). Export: BFF filtered 19,159/0, PR classes 1,092/0, guards 35/35, ArchTests 3,504/3,505 (the one failure is the NDA file's dash garbled by the export, not the PR). K: CrossPathLink check-then-write is not atomic; the gate classifies by the stored parent (falls under the accepted visible-class limit). F4 on master: the SourceType comment lacks 659490007. #4331 ThreadResolver.JoinThreadAsync judged a real path on master (a join re-files without refreshing inherited AP until the reconcile job): word-add-in to confirm by test; fix on top of #4311's refresh or fold into #4311. Merge needs the owner's go in word-add-in's session.
IP 037b3a fixes 446c9a9974 (tests only, confirmed no src change); pass 2 (full) started on 117f27bebe.

## 2026-12-15 — #4311 piece A done (local, C:\wt4311)
Commits a14a35a33d, 3480640bca, 36a48bcc5a, 45a581f809. Unit 65,756 passed/0 failed (47 skipped; #4252 flake once, 55/55 alone); ArchTests 3,481/0; BFF 0/0. Rulings: the backfill reading of old stricter-than-parent communications as own is accepted (fail closed, as task 189). Because the DEV column is already secured, the identity audit (every write of the record runs as the app) is a deploy blocker: piece C goes first, then B. #4331 (ThreadResolver join without the inherited-AP refresh) folded into #4311.

## 2026-12-15 — IP 037b3a pass 2 (117f27bebe): CHANGES (tests only)
No product defect. Confirmed: other tables unchanged; no other access reader can see a link's creator (every column reader is single-table or a fixed set); requester not forgeable; schema agrees. Asked: a file-level ratchet of creator-column readers (any quoting, OData _value) replacing the statement-level link check (it missed multi-line QueryExpression, FetchXML, OData, variable tables, and readers asking no trust question); two behavioural tests driving the real readers with a link row (mutation `|| t == LinkTable` must fail); note wording "after reading the run row". Next: scoped check of the test diff, then AGREE.

## 2026-12-15 — IP 037b3a: AGREE at 9937792eef
Scoped check of the pass-2 test fixes (aa9977bc2b, notes 9937792eef): no src change; file-level creator-column ratchet (33 files, 82 references) with must-fire/must-not-fire; real-reader link tests (ReparentAsync refuses NotFullAccessOrCreator; people query has no creator term; controls admitted). Fresh export: guard 12/12, link reader tests 4/4. K: CodeLines strips from the first // on a line. Two passes done; merge needs the owner's go in ip-module's session.

## 2026-12-15 — 411c early access view (rules-engine)
R1 (open blocks read by sprk_blockid, app-only, K3 rows only, right from the source Action's trusted run) + W1 (hold watch emission until Q-404-1): no objection, with conditions: (1) the app-only read decides engine behaviour only; anything shown to a person is filtered by their own read; unknown and denied blocks answer the same; (2) non-K3 rows are ignored and logged and never change the result (must-fire); (3) sprk_blockid on an engine Task must be field-secured or refused on every generic writer, confirmed before code. R2 rejected (a re-file carries blocks). Timeline gap (420 reads by sprk_regardingipright, which the engine never sets) to be confirmed and filed by rules-engine.
- 411c condition 3 follow-up: sprk_blockid is writer-only on BFF writers but not field-secured (K3 list deferred to task 700 §8). Recompute of the block id from the row's stamps accepted, on conditions: every hashed stamp is writer-only (pinned by a test); forged or untrusted rows fail toward alerting (they never suppress a TaskMissed or close a block early; must-fire test); a K remains for native-Write forgery of a consistent stamp set until task 700 field-secures K3. Timeline gap filed by rules-engine.

## 2026-12-15 — #4328 merged; #4315 go
#4328 (task 156) is on master as 098dd79cd6 (merged on the owner's go in word-add-in's session). Owner go on #4315 is in field-mapping's session ("Yes, fix it"); field-mapping accepts the mapped-value condition. I told field-mapping that #3880 is merged (396ea25d18, b60773984f's change verified on master), so it can cut from master now. Overlap with #4311 noted: the second to merge rebases.
#4311: all three pieces done locally (C: every record write is app-only, caller create refused; B: share bar on max(own, inherited); #4331 folded in). Closing the PATCH WriterOnlyColumns gap, then two Opus passes.

## 2026-12-15 — rules-engine R3 (sprk_engineright) rulings
(1) The stamp-keyed reader may act before field security, bounded by K3: the column is writer-only and an identity stamp, added to the task 700 §8 list, set once (BodyOf throws when empty, no update path writes it), and the R1 conditions carry over. (2) The stamp is a TARGET source only for 409 closes and 408b part B; the person is still checked as themselves; when the stamp and the Action's current right link disagree, nothing is closed and RightLinkMismatch is flagged (fail toward alerting). (3) Access does not require the regarding lock on user-origin Actions; freeze, flag and void-and-re-docket is fine; a lock is a product call for the owner. (4) The job takes the right from the Action, re-read app-only, never from the payload; the payload is only a cross-check; a mismatch or no link means no stamp, refuse and log (must-fire). DEV schema needs the owner's go in rules-engine's session.
- R3 follow-up (IP's point b): sprk_engineright is not an access path. The lineage walk follows only the fixed _filing map (ParentLineage.ColumnsAsync), and membership discovery binds only identity lookups (systemuser/team, account/contact). No provenance listing is needed. Required: an ArchTest pin that the column appears only in rules-engine files, never in filing maps, ownership parents or membership allowlists (must-fire). #4333 timeline via a caller-scoped FetchXML join: no objection, with a test that a caller without read on the Action gets none of its Tasks. ipmember runs are trusted like evaluate runs under ruling (4).

## 2026-12-15 — IP b3b (run Decision Record) pre-build rulings
b3a merged into the IP branch (3876761004, owner go). b3b shape accepted: key (run, final status), append-only; the completer only from a Completed row's CompletedBy; lists re-derived from the members; refusal codes from the storable set. Call-site guard sign-off, with a must-fire control. Q1 → (a): on a Completed run the job may do a record-only pass (no link or run-row writes), with the same refusals (run key, hash, requester), the record idempotent under (run, Completed); must-fire tests for fault-then-redelivery and a mismatched hash; ruling 1b now reads "Completed means only the record may be written". Q2 → K: a faulted Failed record is left to the #4278 sweep, logged with a stable code (run id only) and tested.
PR #4335 (#4315) received at fb96b0e1f7; two passes queued. Rules 606a pass 1 running. Candidate 89 884d3aa147 (88 + master 098dd79cd6) building in C:\wtdep89.

## 2026-12-15 — candidate 89 ready: 884d3aa147
contracts-r2's head 884d3aa147 = e63e9f8b4c (88 7ec14b022b plus docs only, verified: no non-md diff) merged with master 098dd79cd6 (#4307, #4327, #4320/#3880, #4328/156). The restricted scan hit only the rules-engine docketing files, which the owner ruled a false positive. The 659490007 option is live on DEV. C:\wtdep89: Release build 0/0; unit 67,918 passed / 4 failed / 47 skipped. The 4 failures were timeouts of about 2-3 minutes under machine load (PipelineHealth, OfficeEmailSave M6a, ChatMessageStreaming, ProvisionProject #4252); all pass alone (14/14 and 55/55). ArchTests 3,593/0. Waiting for the owner's go.

## 2026-12-15 — PR #4335 (#4315) pass 1 (fb96b0e1f7): CHANGES
No forging path. F2: an Undecided in-create decision drops the staged record and the row is later backfilled as inherited (bind OwnNarrowing into the create, as #3880 does; test a parent-read fault). F2 + ruling clarifying my mapped-value condition: inherited ONLY when a Copy rule from the row's filing parent filled it in this request; Default constants, copies from other sources and adapter defaults are own (fails closed). F4: no test for the adapter-default branch; one assertion proves nothing. K: the Restricted-source copy rule is checked only at create (file it); #4311 must handle the communication side once communications take this branch (the mapping exemption is documents-only).

## 2026-12-15 — #4311 built; pushed for review
fix/4311-communication-own-narrowing at 501e6e0ed8 (16 commits, merged with master 098dd79cd6, pushed, no PR yet). Pieces A, B and C, #4331 folded in, and the PATCH writer-only refusal. After the merge, every #4328 refresh site goes through the #4311 decision (no change needed); CommunicationRefileAccessFloorTests is moved to the new rule; the stale #4331 entry is dropped from the refresh guard baseline. Gates: BFF 0/0; unit 66,108 passed / 1 (#4252 flake, 55/55 alone); ArchTests 3,505/0. Open for the passes: the document record column is not writer-only for a caller PATCH (by design, D1: documents' column is unsecured) — reviewers to judge. Two Opus passes next.
PR #4314 at 47905edf61 (owner option 1: pair recheck before enrichment): full pass running. Rules 606a pass 2 running.

## 2026-12-15 — build 89 LIVE; IP b3b rulings
Build 89 884d3aa147 (a merge on work/specialist-legal-agents-contracts-r2: 88 + master 098dd79cd6) deployed on the owner's go ("Yes, deploy 89"). Started 16:51:09Z, one process start, /healthz 200. BEFORE and LIVE notices sent to 11 sessions. Gate at 17:19Z+ (gate89.log). Intake asked to re-check RQST-0026 as Test User 1.
IP b3b (a0bd25e8f4) rulings: (1) the code mapping stays in the job, with the writer as backstop; (2) the commit's own Failed write also writes the Failed record, best-effort, with the same writer and key, logged on fault (must-fire tests); not accepted as a K; (3) its own final code for a Completed record that failed on every delivery. Pass 1 waits for the new head.
Rules 606a pass 2: CHANGES (F3: no test that an unapplied release is refused; F4: catch-all turns code bugs into 503; optional must-fire for gate before validation; K5 %2F in path; K6 cached older release).
- 89: intake re-checked RQST-0026 as Test User 1: #3498 PASS (analysis opens, chat session create 201, was 403 on 84). Workspace pane still empty for reasons outside #4307: #4338 (the Console $expand uses the column name instead of the nav property → 400), #2197 (sessions/by-analysis 403 for every analysis, known), and the standalone chat context answering 400 for sprk_analysis (allowlist, harmless).
- Rules 606a: scoped check of 39217ef60a..9844d0fbe8 AGREE (F3 unapplied-release test; IsStoreFault narrows the 503 and logs ex, CodeBug_Is500Not503; gate-before-validation rows). K5 (%2F in path) and K6 (cached older release) recorded. Merge on the owner's go in rules-engine's session.
- Rules 411c R3 S1 (fd01c5cc63, schema only): OK on a scoped check. sprk_engineright → sprk_ipright is not parental: every cascade is NoCascade and delete is RemoveLink. It is not an access parent and is on the 700 §8 K3 list. DEV apply on the owner's go in rules-engine's session.
  Rulings:
  (A) An engine Action's right comes from its own sprk_engineright, trusted only on a K3 engine-stamped, app-created row. A person's Action's right comes from sprk_regardingipright, user-checked. Neither present or a mismatch is refused with a code. Never write sprk_regardingipright on engine rows. S2 condition: sprk_engineright is writer-only for a caller create or PATCH (403), with an ArchTest pin on the creator sites. Editing it in the model-driven app stays K until 700 §8.
  (B) ipmember stays untrusted for recalculation until 037b's run row lands; follow-up issue to be filed.
  (C) Recalculation and completion take the right from the Task's sprk_engineright (K3-checked), with no fallback to another lookup. A mismatch is refused, and a test covers it.
- #4311 pass 1 (501e6e0ed8): CHANGES. No path writes a communication below its own narrowing, and no record write goes out as the caller. Findings:
  - F2-1: a thread join inside the step after a re-file isn't refreshed (#4331 path).
  - F2-2: a reply or forward drops the source's hand-set narrowing.
  - F4-1: inbound filing of an existing row writes the value after the regarding, not in the same update.
  - F3: tests missing.
  - K: raise-only where the column is absent, so run the schema script before each environment's BFF deploy; the refresh has no re-read (the existing document pattern); a document's record is caller-writable (pre-existing, by design D1; it can only remove an own narrowing).
  Ruling on F2-2 (main session, consistent with round 87 and fail-closed): a reply or forward carries the source's stricter value as its own narrowing (an unreadable source counts as Restricted); the result is max(own, parents). Fixes are being implemented in C:\wt4311.
- 89 GATE PASS (30 minutes from 16:51:09Z, one process e8b526…): 0 5xx; 401s are anonymous GET / ×8 and robots ×1; the 403 is the known #2197 (intake's re-check); one FaultException is the known #3005 (sprk_triggerphrases, also seen 12/10); dependency failures within the 8-day baseline (RetrievePrincipalAccess 404 ×2, sprk_externalrecordaccesses 400 ×1, Organization.svc 500 ×1); SECURE-CENSUS 48 (baseline). GATE sent to 12. 89 stays live; rollback = 88.
- PR #4314 (messaging-r4) full pass at 47905edf61: CHANGES, tests only; no F1 or F2. Findings:
  - F3: the Direct-team identity check (CommunicationService.cs:6354) has no must-fire test; a `return true` mutant survives.
  - F3: no test for the recheck failing with attachments.
  - F4: a null participant read is not logged.
  - Required fix: an empty pair thread created by a failed send is cleaned up (emptyThreadId).
  - K-a: the recipient can read the message for about 1.6 s before the undo.
  - K-b: the exemption relies on the share job; the Warning should say "may".
  Scoped check after the fixes.
- PR #4335 pass 2 (full) started on 797c6147ad.
- Message attachments flag (PublicConfig__FeatureFlags__messageAttachments=true on spaarke-bff-dev, a restart): uac-r2 makes the change on the owner's go in this session; asked.
- Rules #4333 timeline (work/spaarke-rules-engine-r1-t4333, dc724204c3): queued for two uac-r2 passes; rules-engine's own Opus pass doesn't count. Three known limits:
  - Join security: the base row is read as the caller, so no new access, only attribution. The live check as a restricted user is required before non-admin use beyond DEV.
  - The response key spelling: fails closed (503).
  - The paging cookie: covered by the full-page refusal.
- 2026-12-15: PublicConfig__FeatureFlags__messageAttachments=true set on spaarke-bff-dev at 17:48:31Z on the owner's go in this session ("Yes, set it"), for messaging-r4 task 030. Restart 17:49:10Z, same instance; /api/config featureFlags {"messageAttachments":true}; /healthz 200. 10-minute check PASS: 0 5xx, 0 exceptions, no failed dependencies, no sev>=3; 401s baseline; 422 ×3 PUT /api/agent-profile/person and 400 ×1 document upload are validation answers, unrelated. Build 89 unchanged.
- PR #4335 pass 2 (797c6147ad): AGREE, with three small items before the merge:
  1. Tighten CopiedOnly to SourceField == sprk_accesspermission (K1, "when unsure, own").
  2. A test for the catch path that keeps the staged record (F4-1).
  3. A seam test for the adapter-default and value guards (F4-2).
  No F1 or F2. It merges cleanly with #4311; #4311 adds a communication case. Scoped check of the new head next.
- Rules #4333 pass 1 started on dc724204c3.
- PR #4314 scoped check of 47905edf61..4a3c84815c: AGREE. The identity tests kill the `return true` mutant; the attachment undo order is pinned in a regression test; a null read is logged; a failed pair-routed send deletes its pair thread only when empty, after the message delete. K-c (a concurrent filing into the pair thread during the emptiness check) goes in the PR body. Merge on the owner's go in messaging-r4's session.
- Rules #4333 pass 1 (dc724204c3): CHANGES. No F1; reads are caller-only and a denied row looks the same as an unknown one. Findings:
  - F3: the fake ignores the link structure (the inner-link and missing-attribute mutants survive).
  - F3: no must-fire test for the asked-for check (ActualEventReader.cs:276).
  - F4: make arm 2 agree with the label; check that the linked row is an Action; test engine Actions labelled Action.
  - K: sprk_regardingevent is not locked (display only).
  - Live check adds: the tc link on a non-relationship column, and the oracle case (an unreadable Action must give 200 without the Task, not 503).
- IP b3b pass 1 started on dd01bc8f9a.
- PR #4314 merged to master as fdddc903f8 (messaging-r4, owner's go there); #4211 and #4212 closed. It goes to dev in the next BFF candidate.
- #4343 (DI-068) filed by field-mapping on the owner's yes: area-only wording checked, neutral; the mechanism stays in the private note. Design with uac-r2 after #4335 merges.
- #4311 pass-1 fixes in (cd8dc75c50, ebeb1a2f9d, a18260b780, 1f438e16dc; pushed): every mutant of a new must-fire test turned it red; filtered unit tests 9851/0; ArchTests 3505/0. A Limited source carries Limited (as ruled: the source's level). Pass 2 (full) started on 1f438e16dc. Guard gap filed: https://github.com/spaarke-dev/spaarke/issues/4344.
- PR #4335 scoped check of 797c6147ad..953a47e844: AGREE. CopiedOnly requires a same-column Copy; the catch-path test kills its mutant; direct guard tests pin defaultColumns and value equality. Merge on the owner's go in field-mapping's session. After it lands: add a communication case to #4311, and design #4343.
- IP b3b pass 1 (dd01bc8f9a): CHANGES. The rulings hold on existing paths. Findings:
  - F2: the commit's and FailAsync's record write runs under a cancellable token, so it can be skipped silently → use None.
  - F3: the row's provenance isn't pinned (the `with` in the commit) → UpdateProgressAsync returns the written row.
  - F3: the recorder's run-key and not-final refusals and ReviewInvalid are untested (mutants survive).
  - F4: dropped rights are counted as created → exclude them.
  - F4: record_not_written is reported on an already-recorded run.
  Ruling on the completer after a re-drive: it stays as b2c ruled (B, the person who completed; A's re-drive is a retry), pinned by a test.
- Rules #4333 pass-1 fixes at c7451e1aec (the fake models the links; must-fire tests for the asked-for check; arm 2 agrees with the label; the linked row must be an Action). Pass 2 (full) started. Ruling: keep the join on sprk_regardingevent (Tasks people file under an Action belong on the timeline); the missing lock stays K for 700 §8.
- #4311 pass 2 (1f438e16dc, full): CHANGES, tests only. No F1 or F2 on any path; every communication writer goes through the decision and every write is app-only; nothing loosens compared with master. Findings:
  - F3: the reply's own record and the Limited, probe-fault and unknown-level branches are untested (3 of 7 mutants survive).
  - F4: a scope failure in a join that runs no step.
  - F4: the writer guard misses constants that alias InheritedAccessPermission.Column, plus #4344.
  Known limits: K-1, the read-to-update window in inbound filing (same class as the accepted refresh race); K-2, a reply carries the source's stored level (as ruled, fails closed); K-3, a person can lower their own reply by hand (no new ability).
  Fixes being implemented; then a scoped check (the approach is unchanged).
- Rules #4333 pass 2 (c7451e1aec, full): CHANGES, small. No F1 or F2. Findings:
  - F3: the lookup-over-code label is untested (A2 survives).
  - F3: own right wins over the Action's right is untested (A4 survives).
  - F4: the label falls back to the code when the lookup is set with no kind; the fake needs a null kind, and a filter inside a link should throw.
  Scoped check next.
- Rules #4333 scoped check of c7451e1aec..08d2b89210: AGREE (two full passes plus this check). The live checks to record before non-admin use beyond DEV gain the lookup-value key spelling. Merge on the owner's go in rules-engine's session.
- #4311 pass-2 fixes (42ae077da0, 766169494f, ba1adb83e5): a scoped check of the product diff is OK (a join that runs no step tolerates a scope or refresh fault after its write). Every new test was red under its mutant. Filtered unit tests 9890/0; ArchTests 3505/0. The guard now resolves InheritedAccessPermission.Column aliases and local consts (fixes #4344); a non-const local variable is still unseen and noted. Next: merge master 010ff3754e, full unit tests and ArchTests, push, open the PR.
- IP b3b pass-1 fixes at a62c557f37 (None tokens after Failed; UpdateProgressAsync returns the written row; recorder refusal tests; dropped members excluded; existence check for the final code; completer pin). Pass 2 (full) started. Rulings:
  - K7 not accepted: a Completed run whose members were all dropped gets a record with created=0 and the drops counted (an empty record with no drops is still refused); dropped members are not "refused".
  - K8 accepted, provided users can't create sprk_decisionrecord rows with a chosen id (pass 2 checks).
- Rules R3 S2 (c1669fb0e1, fd01c5cc63..c1669fb0e1): pass 1 started. Answers:
  (a) ActionPlanEvaluator uses the K3 check in S3/S6, with no fallback.
  (b) Binding sprk_eventtype_ref at create: no access objection (a catalog lookup, not an access parent); bind when the type row exists, otherwise log, never block; test that the lookup and the code agree on kind.
  Deploy order: S1's DEV apply before S2, each on the owner's go.
- Rules: S1's DEV apply is done (sprk_event.sprk_engineright created and published, -Verify PASS) on the owner's go in rules-engine's session.
  Merged:
  - #4339 (606a) = the agreed 9844d0fbe8;
  - #4345 (#4333) e8f20d6365 = the agreed 08d2b89210 plus notes;
  - #4334 (602) client UI only;
  - #4337 (510).
  All go into build 90. Also merged: #4306 (ebilling 02cf5ef66a, plus the web resource sprk_procedurespage), #4312 and #4336 (field-mapping).
- IP b3b pass 2 (a62c557f37, full): CHANGES, small. No security defect; the rulings hold. Findings:
  - F4: FailAsync reads again instead of using the written row, so a Failed record can be lost → record from the returned row.
  - F3: mutant MB (record on a Failed status the call didn't write) survives → tests.
  - F3: mutant MA (no action-code check) survives → test.
  - K7: the writer already accepts Completed-with-drops (ca1e6d44c3); confirm the sweep path, with a test.
  - F4: a member the link writer drops is still listed as created.
  K8 kept, but move the existence check into the writer (its identity filter), because a forged row (admin only) blocks the real record. Next: a scoped check.
- #4311: PR #4347 opened from fix/4311-communication-own-narrowing at 6b67c65fba (master 010ff3754e merged). Unit tests 66,173/0, ArchTests 3,510/0, publish delta about 0. Two full passes plus scoped checks; no F1 remains. The merge needs the owner's go. Each environment other than DEV needs Set-AccessInheritanceSchema.ps1 -Apply before it gets this BFF.
- #4347: the owner said "Yes, merge when green" in this session. GitHub auto-merge (squash) is enabled, pinned to head 6b67c65fba; it merges when the required checks (Router and Client lint) pass. It goes into build 90.
- #4335 merged to master as 09b837427c (field-mapping; the owner's go there; pinned to 953a47e844). Follow-up after #4347 lands: a small PR adding a communication case of the #4315 rule.
- ADR-024 planner rule 5 (word-add-in task 157; owner's option "Server fills the type"): agreed from the access side for all pair tables. Conditions:
  (a) The type comes only from the catalog row for the one bound lookup.
  (b) A body-sent type means rule 5 doesn't apply (today's mismatch refusal).
  (c) Must-not-fire tests for two lookups, none, and a catalog 403/404.
  (d) Must-fire tests per family.
  (e) A cross-type communication re-file keeps its own narrowing (#4311).
  OwnedChildWrite is field-mapping's; the 157 diff gets two uac-r2 passes.
- Rules R3 S2 pass 1 (c1669fb0e1): CHANGES. No live security defect; 4 of 4 mutants killed. Findings:
  - F2: recalculation, apply and rollback don't refuse a Task engine right that differs from the Action's trusted run right. Ruling C applies there too.
  - F2: a person's Action isn't user-checked. Not live; pin the CreateJob callers with an ArchTest, and any future producer checks as the user.
  - F4: notes and comments.
  Known limits for the PR: K-1 (app-created means the BFF identity, not the engine, until 700 §8), K-2 (bounds after a native edit), K-3 (a refused redelivery leaves earlier effects).
- IP b3b scoped check of 126e8eb799..9d166c0f42: AGREE (after two full passes). FailAsync uses the written row; MB and MA are pinned; the all-dropped record-only pass is tested; a link-writer drop is never listed as created; the existence check is in the writer with its identity filter (K8 resolved). The future sweep (DEF-26 #4278) must reuse the recorder. Merge on the owner's go in ip-module's session.
- PR #4349 (intake #4309) pass 1 (d951399347): AGREE; 4 of 4 mutants caught. Ruling: when the playbook is withheld, return the no-playbook chip shape so the two cases look the same. Asks:
  - F4: a cache key that can't collide with entityType=none;
  - F4: remove the stale UseStubResolver settings and fix the route name;
  - F4 tests: drop the constant test; add a case where the playbook-use read faults.
  Known limits: #4346 must land before or with any #3005 fix and before Create-PlaybookTriggerFields.ps1 runs anywhere; cached anchors up to 30 minutes stale. Pass 2 on the new head.
- Rules 606b (299fa013c9): AGREE on a scoped check. A stage filter and facet on the docketing-admin-gated rules list (validated after the gate); the IL ArchTest shows evaluation never reads Stage; the backfill is an offline tool (any live run needs the owner's go in rules-engine's session).
- PR #4354 (ebilling ISS-076, #4301; rule set write flags; 7a3328a917): pass 1 running.
  - (a) canAssign and canSetVisibility on Admin() are right: the flags mirror their routes exactly, and changing a route's requirement is out of scope; any later narrowing moves the route and its flag together.
  - (b) #4351: prefer 503 for a privilege-probe FAULT in the Finance filter's Forbidden mode, with a real denial staying 403. Conditions: the same 503 problem shape as store faults, no fault detail, a test per mode, and its own PR with two passes.
- PR #4354 pass 1 (7a3328a917): CHANGES, tests only; no F1 or F2 (each flag equals its route; flags run after the GET filters; faults give false). Surviving mutants:
  - F3: the drift guard misses an added privilege (build the matrix from the constants);
  - F3: the outer catch is untested;
  - F3: the page wiring is untested.
  Also F4: the banner wording, and the unused 'admin'. Known limit: about 8 Dataverse calls per GET, bounded.
- R3 S2 pass 2 (full) running on 2f5e97ee1c. The carried actionRight is not accepted until the reviewer confirms whether a stored report can be altered.
- R3 S2 pass 2 (2f5e97ee1c): CHANGES. No F1.
  - The carried actionRight is ACCEPTED: the report is a writer-only blob verified by SHA-256. Condition for S6: re-derive the right per Action at apply.
  - Fixes: F3 producer pin in IL; F3 type-bind pin for the SDK forms; F3 fault-not-cached test; F4 one right per Action; K-b a kind check at bind.
  - F2-1 (held-change rows counted as rule Tasks in the by-version report) is a product decision for rules-engine, not access.
  - Then a scoped check.
- PR #4347 conflicted with master (CoreAncestorResolver: #4315's staged-record helper next to #4311's update decision). Resolved by keeping both, as 1eb31c21f3.
  - Build passed. Unit: 66,420 passed, 2 failed; the 2 known flakes (streaming timing; #4252 ProvisionProject) pass alone. ArchTests 3,511/0.
  - Auto-merge is switched off, because the head moved after the owner's go. Re-asking the owner for 1eb31c21f3.
  - With #4315 merged, its staged-record rule now also covers sprk_communication through #4311's table list; the follow-up PR adds that test.
- R3 S2 scoped check of 2f5e97ee1c..7ccde1d8e3: AGREE after two full passes. IL producer pin; type-bind pin for the SDK and _value forms; fault-not-cached test; one right per Action; kind check at bind (unknown or other kind stays unbound); SYS.* out of the report. The S6 condition (re-derive the right at apply) carries forward.
- #4347: the owner said "Yes, merge 1eb31c21f3" in this session. Auto-merge (squash) is re-enabled, pinned to 1eb31c21f3; it is mergeable.
- PR #4354 pass 2 (ee3c596f92): one F3 left. The failed-reload wiring (RuleSetDetailView.tsx:142) is untested; it's a stale hint, not a hole. Fix with a test, or record it as K; then a scoped check for AGREE.
  - The drift guard is real (9 of 11 drift mutants killed; the 2 survivors are harmless).
  - The initialDetail seam is accepted.
- PR #4349 pass 2 (full) started on 8dbd86b6af.
- PR #4354 at ee3c596f92: AGREE after two full passes. The failed-reload render test is K (no DOM test environment without the ws CVE #4342), with a follow-up linked to #4342. K1, K3 and K4 are in the body. Merge on the owner's go in ebilling's session.
- PR #4356 (word-add-in 157) pass 1 (175a6e9016): CHANGES. No F1; S16, S17 and rule 5 hold; 7 of 7 mutants caught.
  - F2: a Clear that fails after its confirm leaves C confirmed to the old record. Restore the prior status, and show the real outcome.
  - F2: the pane doesn't refresh on unfinished.
  - F4: extend the timing limit (b) to the communication path.
  Rulings: item 4 (no AppendTo on the filled type's catalog row) is harmless, pre-existing and K, with no issue. Condition (e): after #4347 lands, CommunicationCrossTypeChangeAccessRefreshTests.cs:158 must flip to "the narrowing is kept"; check it in pass 2.
- #4358 (R3 S2) after merging master: the type-bind pin flagged #4345's ActualEventReader (a read as the caller). A one-file ReaderFiles exemption is accepted at cd15ab228a, with a check that an exempt reader holds no write form or Create/Update/Upsert call (7 must-fire, 3 must-not-fire, stale-list check). R3 S2 is accepted at cd15ab228a; merge on the owner's go in rules-engine's session.
- PR #4349 pass 2 (8dbd86b6af): one F4. A valid entityType that the normaliser doesn't map keeps the caller's casing, giving separate cache entries and cold reads; canonicalise after IsValid() and add a test. Otherwise clean; 8 of 8 mutants killed.
  Known limits: timing can tell "withheld" from "no playbook" (no identity revealed); #4346 reveals less than master with the gate.
  Then a scoped check for AGREE.
- PR #4349 at 6cdce06709: AGREE after two full passes (scoped check: lower-casing after IsValid(), with a casing test). Merge on the owner's go in intake's session. #4346 is ordered before or with #3005.
- #4347 merged to master as 483778fe92. Follow-up PR #4359 (fix/4311-communication-own-create, f9d9dd6f65), test only: a new communication's own narrowing is kept on create (the #4315 rule now covers sprk_communication); 38/0. Word-add-in was told to flip CommunicationCrossTypeChangeAccessRefreshTests.cs:158.
- PR #4356 pass 2 (c9fa1ed991): CHANGES, one F2. No F1; communicationStatus, the restore gates and condition (e) hold; 10 of 10 mutants caught.
  - F2: a Clear's confirm runs task 158's mirror, which files C's documents under the record the user is leaving, and a failed clear plus restore doesn't undo that.
  - Preferred fix: no confirm before a clear (single request). Otherwise settle unfinished, tell the user, and pin it with tests.
  - Known limits: the prior status can be stale; a clear whose response is lost.
- R3 S3+S4 (411c-1, dbc480c13f; diff c9b889cad5..): pass 1 started. Rulings:
  1. Interactive commit gives one constant refusal for any plan (K) until enabled. Enabling it needs a caller-scoped block source plus uac-r2 review.
  2. Recalculation change sets are a decision output if: the routes are admin-gated; a set holds only date changes for rows those routes show; no block ids, rows or rights; no existence signal.
  3. The by-id Action read is OK if: ids come only from K3-passed rows on a requested right; reads by id only; the Action is still on the same right (engine: sprk_engineright under K3; person: sprk_regardingipright); a mismatch is left out and counted.
  4. Clock skew is K, both directions.
- PR #4356 at 7de2d46d57: AGREE after two full passes. Clear never confirms (one PATCH); communicationStatus and the restore are removed (the server is back to the pass-1 shape); a route test shows a Suggested C clears without moving its .eml; the (e) control asserts the record. Merge on the owner's go in word-add-in's session.
- PR #4356 at 45a87c5554: AGREE on a scoped check (client only: an unfinished outcome ends the dialog and the pane re-reads; this prevents a retry built from a stale record). A stale two-parent body would fail toward stricter (the max over parents), so no server change is asked.
- R3 S3+S4 pass 1 (dbc480c13f): CHANGES. To fix now:
  - F2: the scope filter strips X's own remedy before deciding openness, so recalculation marks a live remedy Superseded;
  - F2: the base-date read doesn't apply ruling A to a person's Action.
  Ruling 1 revised to (c): the interactive commit evaluates with [] and never reads app-only blocks (pinned by an ArchTest); any change comes back to uac-r2.
  Ruling 2: change sets and run rows are decision records (no routes today); any future route comes back to uac-r2.
  Known limits K-2 to K-4; an issue for the TooLarge-on-closed-rows growth.
- PR #4359 merged as 52ace7749c, on the owner's "Yes merge" in this session, pinned to f9d9dd6f65 (test only).
- PR #4349 merged to master as 50a70155c2 (intake; the owner's go there; at the agreed head 6cdce06709). Build 90 candidate. After LIVE, intake re-checks the chat-context route as Test User 1.
- Build 90 candidate adds #4355 (28e1d5724b, mcp-r2 search presents results once). Cut it like 89: master merged into 884d3aa147 (keeping contracts-r2's Agreements tools and McpProfileNarrowing). After LIVE, tell mcp-r2 the build number and SHA.
- #4354, #4356 and #4358 are merged to master (by their sessions, on the owner's go). The owner: "We can deploy but maybe worth waiting for other project session merges". Still open: R3 S3+S4 (pass 2 running) and IP b3b (on its own branch).
- #4354 merged as c8ef7329f4 (at the AGREE head). #4357 (ebilling task 201, Copilot matter finance alerts: SignalReadService narrowing, MatterFinanceAlertReader, GetMatterFinanceTool) merged as bbf2671ca0, with ontology-r1's AGREE; uac-r2 did not review it, so a pre-deploy access look is due. Build 90 adds web resource sprk_rulereviewpage beside sprk_procedurespage.
- IP b4 (the creating Action plus the rules.evaluate trigger per member). Q1: the IpCreatingActionWriter shape is OK while #4107 is open. Conditions:
  1. A fixed server body; no origin 5, stamps, sprk_engineright, sprk_eventtype_ref, assignee, owner, access or landing column; a test that it fails K3.
  2. The right comes from the run's linked member, re-checked at write.
  3. Enqueue only members linked under the wizard's user check; add the b4 job to rules-engine's S2 CreateJob allow-list in the same PR and tell rules-engine; it evaluates as a person's Action.
  4. Ownership via the resolver, with census and caller pins.
  Q2: (b) a deterministic id plus an existence check under the writer identity. A pre-created foreign row ends with its own failure code (not created, not enqueued); test it and a duplicate delivery. Two passes when built.
- R3 S3+S4 pass 2 (5e36c5ce90): CHANGES. The fix for X's own remedy doesn't reach recalculation, because the createdBefore cut runs first and X's remedy is always created after the run instant; the tests used a null cut or impossible timing. Fix: exempt own remedies from the cut, plus a test on the recalculation path. F2 minor: a missing creating Action isn't counted. K: ruling A is checked against any requested right (one today). Fixes 2 and 3 hold. Then a scoped check.
- IP b4 reduced (62d275bb1c): AGREE on a scoped check (src is comments only; tests pin no sprk_event and no rules.evaluate from the completion job). The owner decided 2026-12-15 that Planned members get no creating Action. The writer and trigger move to IP 062. For 062: use rules-engine's engine-owned entry point (it supersedes uac-r2's allow-list suggestion) with ruling A checked as the acting user; the b4 rulings carry over; two passes.
- #4357 access review (merged bbf2671ca0): no authorization defect; OK for dev in build 90. Follow-up PR from ebilling:
  - F3: test the incomplete-policy read → NotAvailable;
  - K4: bound or chunk the PolicyIds URL filter;
  - K2: a truncated flag in the tool result;
  - K2: log only the exception type on the read path;
  - optional: a Map test.
- R3 S3+S4 at c8d1e3834d: AGREE after two full passes (own remedies exempt from the cut and stripped after the openness decision; a recalculation-path test with real timing; a missing creating Action counted). K: the end-to-end "not Superseded" proof waits for a released on: action remedy. Merge on the owner's go in rules-engine's session; it goes into build 91.
- Build 90 candidate 573d0f6953 = 884d3aa147 (89) + master bbf2671ca0 (lint-list conflict: kept both entries), pushed as deploy/dev-build-90. Release build 0 errors. Unit 68,564 passed, 1 failed (the #4252 ProvisionProject flake, which passes alone). ArchTests 3,619/0. Pages built: sprk_procedurespage (SHA-256 B54C5C33…), sprk_rulereviewpage (F794204A…). Waiting for the owner's go for this exact SHA.
- PR #4366 (201b, 2f311c0d57): AGREE on a scoped check (policies limited and chunked; any non-Ok chunk gives NotAvailable; truncation flag; type-only logs). It goes into build 91.
- 411c-2 (rules-engine, 24b1465dfe) pass 1 running. Preliminary: E-1 is K until 700 §8, if claim_untrusted is loud and never blocks a later record; E-2 fix now; E-3 is the owner's; H-1: the sweep stays off on DEV (enabling it is a setting change on the owner's go here).
- 411c-2 pass 1 (24b1465dfe): CHANGES. F4: add a Rules:MissSweep:RecordTaskMissed switch (default false) and fix the runbook (an enabled sweep would lose on: missed remedies silently).
  E-1 ruled K until 700 §8 (Path A; the holder is K3-checked; suffix fallback optional).
  E-2 ruling changed: keep the W1 member-key filter and record K (the proposed fix is insufficient and would reopen the page-budget F1).
  E-3 is the owner's, with two added triggers.
  Known limits: K-1 residual; pre-S2 Tasks; due-date race. Then pass 2.
- 411c-2 pass 2 (1edf3f040a): CHANGES. The switch is correct.
  F1: the E-1 fallback records a second trusted TaskMissed when the Task's right is re-pointed (refuse with a right_changed code).
  F1: the beside lookup can be pushed out by 50 or more forged rows (filter by creator, source and prefix on the server, and order).
  F1 docs: runbook :447 vs :121, and misses marked while the switch is off are lost.
  K: off after a partial record; the lease-loss window; the final-delivery loss; the refusal code hidden.
  A scoped check of the fix follows.
- Build 90 LIVE (owner's go "Yes, deploy 90" in this session): BFF 573d0f6953 started 2026-12-16T04:21:04Z, healthz 200, package 45.28 MB. sprk_procedurespage was created and sprk_rulereviewpage updated; for both, the hash read back matches, they are in SpaarkeMaster, and they are published. Gate running (start 04:21:04Z).
- 411c-2 at 6ad52f67c0: AGREE after two full passes plus a scoped check (right_changed refusal; beside lookup filtered on the server by creator, source and prefix, and ordered; both switches off until H-1). The owner decides E-3; the K-1 residual check comes after #4363. Turning the sweep on is a DEV setting change on the owner's go here. Build 91.
- #4309 re-check on build 90 by intake: PASS.
- Build 90 GATE PASS (window 04:21:04Z + 28 min, one instance). No 5xx requests. The 401/403s are baseline (GET / ×9, robots ×1, #2197 by-analysis 403 ×2); the 400s are context-mappings/standalone ×3 (known).
  Exceptions: the #3005 triggerphrases fault; two background HttpClient 15 s timeouts at 04:22:49 and 04:24:56. The second matches a Dataverse slow spell at 04:24:49 (systemusers result 0 after 6.9 s, Organization.svc 500).
  Organization.svc 500 ×3 (baseline about 1; two were 84 ms at 04:26:31). SECURE-CENSUS 48. RetrievePrincipalAccess 404 ×4, sprk_externalrecordaccesses 400 ×1: baseline. No job failures.
  ai-consolidation: no FR-10 InvalidOperationException and no GetDocumentAsync FormatException, but no chat message was sent in the window, so their path was not exercised.
- Set-AccessInheritanceSchema.ps1 -Verify on dev after build 90 (needs -BffApplicationIds with both BFF app ids): PASS. sprk_accessinheritance is field-secured on work assignment, project and communication; only the BFF field-writer profile (and System Administrator) can read or write it; both BFF identities read it.
- #4315: owner decision (given in field-mapping's session, recorded at their 741ebe8766): no backfill. Documents created before #4335 that were recorded as following their parent keep that record; the fix is forward-only. Access effect: when such a parent is loosened, those documents follow it down (the inherited-value rule), even where a stricter value had been meant.
- Merged on the owner's go in rules-engine's session:
  - #4363 (S3/S4) at c89b66f7e9 → 5f870b973e. The code is identical to the agreed c8d1e3834d (a docs-only commit after it).
  - #4369 (411c-2) at 407d9aad09 → ef1057e236. That is the agreed 6ad52f67c0 plus a master merge with no manual code resolution (combined diff of src/tests is empty).
  Both go into build 91, and both sweep switches stay off. Next to review: the H-1 follow-up and the K-1 residual right check.
- sprk_/scripts/apexport_ribbon.js v1.3.0 (#4370, master 3b8c91e527) deployed to dev on the owner's go "Yes, deploy it" in this session: the hash read back matches (01A4CE32…), openProceduresPage is present, it is in SpaarkeMaster and published. Ebilling's sitemap and ribbon applies follow on the owner's go in their session.

## 2026-12-16 — 411c-3 (rules-engine H-1 follow-up + K-1 residual) pass 1: CHANGES

Head ddd7f7ee81 (base master ef1057e236), Opus pass 1 of 2.
- F1: the "really missed" check compares due date to the UTC date of first delivery; the sweep uses office-local today. A Task due today in its office (all day for offices behind UTC) can be named by an edited TaskMissed Action and its on: missed remedies run early. Fix: read the office time zone, require due < evaluatedAt in that zone; replace the test that encodes the gap; correct the K-11 text (F4).
- F3 (low): silent no-regarding when the block id is cleared; fault swallowed without exception type; in-memory K3 re-check untested (mutant survived). Nit: unused helper.
- Rulings: K-10 K (memoize the confirmed right per source Action before turn-on, recommended); K-11 not accepted as written, the post-fix same-right redirect is K under E-1; K-12 K; K-13 K (fails closed, bounded by 700 §8); watch-item lapse via evaluation K until Q-404-1; the gap between the resolver and reader reads is K.
- Clean: reader overload (only from the evaluate job; old path unchanged), failure paths plan nothing, only read faults retry, ids-only logs, K-1 sound. 8/9 mutants red.
- Pass 2 after fixes. Both switches stay off on DEV.

## 2026-12-16 — 411c-3 pass 2: CHANGES (K-14 reversed)

Head fcc3f7bafb, Opus full pass 2 of 2. All pass-1 fixes hold: the date check uses the persisted first-delivery instant in the office zone (same trust rule as the sweep); M6 equivalence real; server due filter matches date-only storage; Rulings A/C, fail-closed, K-1 sound; K-15/K-16 accurate.
- F1 (reverses my pass-1 K-14 acceptance): an edited TaskMissed Action can name a past-due watch item, which under W1 the sweep never marks missed and the recorder holds; the evaluation would then lapse it, an outcome the engine cannot otherwise produce. Fix: refuse a regarded member with the watch member key (rules.evaluate.missed_task_watch_held), removed together with the W1 hold at Q-404-1; tests flipped accordingly.
- F4: K-11 wording (watch items are not "really missed"); the date-only precondition also covers the new server-side due-date filter.
- K: inter-instance clock skew at office midnight.
- Next: scoped check of the fix diff.

## 2026-12-16 — 411c-3 AGREE at aa8188aed6

Scoped check of fcc3f7bafb..aa8188aed6: a reader-verified watch member is refused (rules.evaluate.missed_task_watch_held), poisoned and not retried, with nothing planned; it is to be removed together with the recorder's W1 hold at Q-404-1. The must-not-fire and the new must-fire (deadline member remedy) tests are sound. The notes fix K-11/K-14 and the DateOnly precondition (DEV sprk_duedate verified DateOnly by the author). Both sweep switches stay OFF on DEV; turning them on needs the owner's go here. Before turn-on: K-10 memoize; check DateOnly in each environment. A later src/test change needs another look.

## 2026-12-16 — #4374 (411c-3) merged; E-3 decided

Merged on the owner's go in rules-engine's session as 126bbf399b (parents 0a9699a09f, aa8188aed6). The only src/test difference from the agreed head is #4372, already on master. Queued for build 91. E-3 owner decision: retries are allowed for two days from the first attempt (option b). 411c-4 builds it, with a hard cap from the due date, together with the K-10 memoize. Both are turn-on prerequisites and come here for review. Switches stay OFF.

## 2026-12-16 — Build 91 cut; #4371 checked; ebilling 196 applied; 411c-4 pass 1 CHANGES

- Build 91 candidate 60a033bfa1 = 884d3aa147 + master 126bbf399b. One merge conflict, in the client-lint package list (agent-profile vs procedures-page); both lines were kept. No BFF code is involved. Tests running.
- #4371 (onboarding 015 step 3, merged 05:13Z, not routed here): checked after the merge. The stamp loop moved to Spaarke.Dataverse/CoreAncestorStamps.cs unchanged (same skip, unstampable and write order; the FR-26 warning has the same template and arguments). OK to ship.
- Ebilling task 196 applied on DEV on the owner's go in its session: the sitemap subarea_eb_procedures, and ProcedureRibbons with an entity-scoped publish. Both verified. No BFF change.
- 411c-4 (E-3 option b plus the K-10 memoize) at b88fa808f3, pass 1: CHANGES.
  - F3: no test shows the memo is keyed per source Action (mutant survived).
  - F3: no test shows a thrown row fault starts the window (mutant survived).
  - Optional hardening: reject a stored first-attempt date later than today.
  - Known limits accepted: K-17, K-18, K-19, Redis slowness, window wording.
  - Runbook K1, the 14-day cap from the due date, is the author's addition and is not in option (b). The owner needs to confirm the value.

## 2026-12-16 — Build 91 ready; K-21 decided; 411c-4 pass 2 running

- Build 91 60a033bfa1 passed: Release build 0/0, unit tests 68,743/0, ArchTests 3,629/0. Pushed as refs/heads/deploy/dev-build-91. Waiting for the owner's go in this session for the exact SHA. mcp-r2 relayed the owner's "Yes, when posted" from before the SHA existed; that is not a go here.
- K-21 (411c-4's 14-day cap from the due date): the owner answered "Keep 14 days" in rules-engine's session. This is a design decision, so the relay is accepted. Closed.
- 411c-4 pass-1 fixes at d79a1aee2d: two tests added, future stored dates rejected, lifetime set to the cap. Opus full pass 2 running.
- Coming from data-onboarding-r1: an EngineRightStampGuardTests allowance for one sprk_engineright mention in the RecordColumnSets refusal set. Conditions:
  - rules-engine's conditions, plus:
  - refusal-only use shown by a guard;
  - a full-equality pin to EngineEventColumns.WriterOnly;
  - two Opus passes.

## 2026-12-16 — Rulings for rules-engine 412 (IpActionEntry, IP 062)

- Ruling 1, the as-user check: IP's pre-commit AppendTo check on the right, as the acting user, is the gate. It runs before the Action and outbox write, fails closed, writes nothing, and treats unknown and denied the same.
  - The entry point does not impersonate.
  - The outbox carries the acting user id for audit only.
  - Only IP's outbox dispatcher may call RaiseAsync (the Producers guard).
  - The entry point also requires the Action to be created by the app with createdonbehalfby null, so a pre-created row with the deterministic id cannot be accepted.
  - K: access lost between the check and the dispatch.
- Ruling 2, the PassKey: every IP raise uses the default "evaluate" pass. It is the trusted first run and can be recalculated. For IP's path this supersedes ruling B's ipmember carve-out (#4340), on conditions:
  - Recalculation uses the right recorded on the run (TrustedRightAsync), not the Action's current field.
  - Recalculation refuses right_changed.
  - "ipmember" stays until its producers are gone; it is not to be used for anything new.
- 412 gets two Opus passes.
- 412 carrier correction (relayed from ip-module-r1): there is no outbox, so the carrier is A (an IP job) or B (a direct RaiseAsync call in the request). Both are acceptable; B is preferred.
  - ActingUserId travels in the raise, for audit only.
  - There is one pinned caller, added by IP's PR, which comes here for review.
  - The IP safety-net sweep may only re-raise existing Actions that the app created and that have no trusted run. It must never create an Action without an as-user check (G5). Rights with no Action are only reported.
  - K: the window between commit and raise.
- 412: IP's owner chose carrier B. The one pinned caller will be Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway, called with a non-null actingUserId. IP's 062 PR adds the pin after 412 merges, for review here. A failed raise is logged and does not change the right-write result. The sweep is a follow-up (re-raise only).

## 2026-12-16 — SpaarkeMaster 1.4.0.0 published; checks for the ACME import

Provisioning-r1 published 1.4.0.0 (#4378 383e428ca1, buildId 2026.12.16-535). Contents:
- the 2 IP roles, unassigned;
- Ontology Service AppendTo on ipfamily and ipright;
- #4168: Core User loses 6 outbox privileges and keeps Read at Basic; Basic User gains outbox Read at Basic.

Checks required in the ACME plan (counts and role names only):
- before the import: the step 6a list of users with neither Core User nor Basic User; baseline privilege snapshots; Ontology Service holders (the service identity only); a check for unmanaged layers on the roles;
- after the import: an exact diff against the expectations file; the IP roles have 0 members; the lock, O-6 and feature-role -Verify runs; a script ready to restore the privileges.

DEV: Core User outbox Read is still Deep. The cause (an unmanaged layer, or 1.4.0.0 not imported) comes first. Lowering it is a DEV security-role change and needs the owner's go here.

## 2026-12-16 — 411c-4 pass 2: CHANGES (small)

Head d79a1aee2d, Opus full pass. No F1 or F2. All pass-1 items closed (M6, M8, PA, PB and PE are killed).
- Fix now:
  - F3: a today+1 boundary test (mutant PC survives).
  - F4: the runbook says "14 or more" overdue.
  - F4 nit: the comment should say 13 days.
- K: the miss-sweep cache keys are not catalogued in SystemCacheKeys.
- Next: a scoped check of the fix diff.

## 2026-12-16 — Build 91 LIVE, GATE PASS

- Deployed on the owner's go in this session ("yes deploy 91 when ready", given after SHA 60a033bfa1 was posted). t0 15:57:42Z; Application started 2026-12-16T16:08:56Z; healthz 200. BEFORE and LIVE notices went to 11 sessions; mcp-r2 was told the build and SHA.
- Gate, 30 minutes:
  - Requests: 200×45, 401×14 (GET / ×13, robots ×1).
  - No 5xx, no exceptions, no job failures.
  - SECURE-CENSUS 48 (baseline).
  - Dependencies: RetrievePrincipalAccess 404×2, sprk_externalrecordaccesses 400×1, Organization.svc 500×1 (baseline).
- PASS. GATE notices went to 12 sessions. 91 is the new baseline; rollback is 90 (C:/wtdep90).
- Ai-consolidation's FR-10 path is still not exercised (no chat POST).

## 2026-12-16 — 411c-4 AGREE at b4c399e7e4

Scoped check of d79a1aee2d..b4c399e7e4: only a comment changed in src (a first attempt is written at most 13 days after due), and a today+1 InlineData was added. The runbook now says "14 or more"; K-21 is closed by the owner; K-22 is accepted. Both switches stay OFF. Turning them on needs the owner's go here. Turn-on prerequisites: the K-10 memo is now in, and DateOnly is checked in each environment.

## 2026-12-16 — #4380 (onboarding 015 step 4a) pass 1: CHANGES; IP 029f pass 1 started

#4380 head 8ed8f5b338, Opus pass 1. The BFF single-record path is unchanged (identical delegations, 14 of 15 mutants killed).

Fix now:
- F2 (latent F1): the Create ownerid skip goes by name, so a source-supplied owner passes. It must go by provenance instead.
- F2: the registry does not check that the row's table is the table being evaluated.
- F2/F3: sprk_organization is admitted with no RecordTableRules entry, and its parity rows use an invented rule.
- F3: the self-comparing pins (mutant M1 survived).
- F3: the guard's substring locator can be bypassed.
- F3, condition (iii): no refusal-only ArchTest.
- F2, condition (iv): mutable sets behind read-only interfaces.
- Refuse deep-insert and alternate-key rows.
- F4: docs and contract fixes. The communication-rule repoint is accepted.

Contract rev. 4.1, item 3 (Update judges the payload): AGREE in substance, subject to three statements: the payload only, with nothing dropped before the registry; Create exclusion by provenance; row 1 as the named exception.

Owner question routed through onboarding: does Q-F3 cover renumbering on Update? Pass 2 runs after the fixes.

IP 029f (local 426242fe88, moves the IP registration and loaders into Spaarke.Dataverse.Ip.Registration): Opus pass 1 started. On the public surface, starting position is to narrow it (InternalsVisibleTo Sprk.Bff.Api).

## 2026-12-16 — IP 029f pass 1: CHANGES

Head 426242fe88 (local), Opus pass 1. No F1: the principal change is sound, the BFF is unchanged, and 12 of 13 mutants were killed.

Fix now:
- F2: FromQuery reads sprk_nonroutine as text, but Dataverse returns a bool. Every closed right then refuses; it fails closed, but the whole closed-rights import is blocked.
- F3: no typed-row FromQuery tests.
- F3: a null query answer is read as missing, so the numbering silently drops the office or suffix.
- F3: the parent-rule IsDefined refusal is untested (pre-existing).
- F4: the docs on by-id read faults.

Rulings:
- Q3: keep the members public. InternalsVisibleTo would expose all internals; my starting position is reversed. Condition: an ArchTest that the BFF never calls FromQuery or Loaders (G5).
- Q4: the sub-namespace is confirmed.
- K: the reflection and `with` limits of the guard; the fake/live differences; `now` only feeds the year token.

## 2026-12-16 — #4381 (411c-4) merged

Merged on the owner's go in rules-engine's session as 5c5a18eed4 (parents 383e428ca1 and the AGREE head b4c399e7e4). The tree is identical to a clean merge-tree of those parents, so there was no manual resolution. Queued for build 92. The miss sweep's code-side turn-on prerequisites are complete once 92 is live: H-1 #4374, E-3/K-10 #4381, DateOnly verified. Both switches stay OFF until the owner's go here, which can only come after 92 is live.
412-ip (1996ea26e5, base 57a6971456) is queued for two passes, pending a free reviewer slot.

## 2026-12-16 — #4380 pass 2: CHANGES; 412-ip pass 1 started

#4380 head f52a32b3a9, Opus full pass. 7 of 8 pass-1 items closed, and e397e80de7 is correct and stricter.

Fix now:
- F1: the registry trusts the writer's SuppliedColumns declaration and never checks it against the row. An empty or partial declaration lets server-owned and ownership columns through on Create and Update. Fix: judge the declaration ∪ the row keys, exempting the seam's ownerid on Create only.
- Derived values are to be enforced in the registry.
- Condition (iii) guard: back it with an IL ldsfld scan, because there are two source-scan bypasses.
- F4: contract text in §2.1, §2.3, §2.5, §3 and the interface docs.
- Add a policy-build test over RecordTableRules.All.

K, with a condition: partial table admission needs a required-rows test before 4e binds owners.

Contract rev. 4.2 is not signed.

412-ip (1996ea26e5) Opus pass 1 started.

## 2026-12-16 — IP 029f pass 2: CHANGES (small); #4380 derivation design accepted

029f head 104a7a81ad, Opus full pass. No F1 or F2; all pass-1 items closed. Remaining:
- F3: a present-but-null sprk_nonroutine is not pinned (mutant M7 survives; under it a closed reason would read as routine).
- F3: the office id fallback has no test (M2b survives).
- F4: three doc statements.
K: the fallback is narrow; the set loaders use row.Id; the BFF guard misses a future wrapper and reflection; the returner scan misses Task<> and out parameters.
Asked IP to confirm: a parent right the caller cannot read is refused check_failed, while an unknown one is refused not_found (NFR-01, pre-existing). Either confirm an earlier uniform refusal or file an issue.

#4380: onboarding's declared server-owned derivations (IRowDerivation.DerivesServerOwnedColumns) are accepted, on conditions:
- a hard set of columns can never be declared;
- the (derivation, column) pairs are pinned in a snapshot test, and any change is reviewed here;
- a declaration counts only for the derivation that made it and its table;
- the 4d derivation is proved against the BFF writer.

## 2026-12-16 — 412-ip pass 1: CHANGES; sweep criterion amended

Head 1996ea26e5, Opus pass 1. No F1: all the entry-point guards are killed by mutants, the caller pin catches every bypass form, and ruling 2 is met.

Fix now:
- F2: an InProgress run is resubmitted unconditionally, which allows concurrent deliveries (no run lease), an overwritten plan and duplicate Tasks. Treat InProgress as in flight unless it is stale. Pre-existing, to be filed: NoteExecutionStartedAsync does not check ExecutionBegan.
- F3: async and derived-type caller-pin controls.
- F4: the K1 wording.

K: K1 (after the fix) to K8; K2 is tied to stamp field security; a deactivated right is accepted on the gateway path; refusal codes stay in server logs.

Ruling 1's sweep criterion is amended, because app-created actions also come from people via BFF seams. A sweep must also require a positive IP marker (the deterministic id recomputed, or a field-secured marker), modifiedby = app with modifiedonbehalfby null, and an active right and filing type. Sent to rules-engine and ip-module.

## 2026-12-16 — IP 029f AGREE at c82f5f8a33

Scoped check of 104a7a81ad..c82f5f8a33. src changes only the class remark. New tests:
- a present-null flag on the BFF shape and FromQuery (M7 killed);
- the office id fallback (M2b killed);
- "maybe" on the BFF path, a fail-closed tightening that is noted.
Also an optional guard that Spaarke.Dataverse outside Registration does not reference FromQuery or Loaders.

NFR-01 trace (pre-existing): steps 5 and 5½ give the same refusal for an unknown or unreadable parent right, except for an AppendTo-without-Read grant on sprk_ipright (500 vs 404). IP is asked to file it, including the untraced wizard route. K, low likelihood.
- 029f follow-up: the NFR-01 case is filed as #4383 (DEF-27), K. Branch at a99524ac3a, a notes-only change since the AGREE head; the verdict carries over.

## 2026-12-16 — #4380 pass 3: CHANGES

Head 81af124813, Opus, focused on the fix plus the F1 area. The pass-2 F1 is closed: the union, the per-derivation and per-table declarations and the IL pins all hold under mutation.

Fix now:
- F2: non-canonical key forms (a space before @, `_x _value`, case or space variants of ownerid) get past the hard set and the ownerid exemption. Preferred fix: ShapeRefusal refuses non-canonical keys.
- F3: Spaarke.Scheduling is missing from the IL guard's assemblies. Build the list from the BFF's reference closure.
- F3: the public NeverDerivedColumns copy has no reader pin.
- F3: no test that a JudgedColumns value set by the writer is ignored (mutant M6 survives).
- F4: contract rev. 4.3, §2.3, §2.5 and §2.1(b).

K: the unicode-escape alias, reflection, the row-5 dependency, FactsNeeded seeing the uncopied row.

Condition for when the onboarding job lands: its assembly goes in the snapshot and guard lists, plus a host-builds-from-Entries ArchTest.
- #4380 renumbering K1 closed. The owner, via onboarding: "No, refuse renumbering". Legacy numbers are kept on Create only. On Update, row 10 (slice 4c) refuses a number that differs from the stored one and accepts the same number. Review it in 4c.

## 2026-12-16 — ACME SpaarkeMaster 1.4.0.0 import plan ACCEPTED (with conditions); DEV Core User outbox

Provisioning plan f9edec8668. Pre-import results (counts only):
- step 6a: 0 people would lose outbox Read;
- privilege baselines taken (scratchpad);
- Ontology Service held by 2 application users and 0 people;
- unmanaged Active layers on Core User and Basic User;
- the rollback dry run shows 0 differences.

Conditions:
- the plan text must confirm the package is 1.4.0.0 (2026.12.16-535) and only the BFF stays at 256;
- if the outbox privileges survive stage-and-upgrade, stop and report; the choice between the fallback and the rollback is the owner's, in provisioning's session, after my diff review;
- a rollback -Apply needs the owner's go unless a role has been left in an unknown state;
- evidence stays counts and role names only;
- the post-run results come here.

DEV: SpaarkeMaster 1.3.7.0 unmanaged. Core User outbox Read is still Deep (the other 6 outbox privileges are absent). The source says Basic, and a dev export would revert it. Lowering it is a DEV security-role change and needs the owner's go here; asked.

## 2026-12-16 — #4380 AGREE at 4a2722413f; contract rev. 4.4 AGREE

Scoped Opus check of 81af124813..4a2722413f: no F-class findings, 12 of 14 mutants killed. The BFF path does not use the registry.

Known limits, to fix here or file:
- K1: the IL pins match readers by type plus method name, so a same-name overload gets past them. This applies to the whole mechanism.
- K2: no test covers the trim in Declares; without it the registry only refuses more.
- K3: non-identifier keys still count as canonical; none can hide a server-owned column.
- K4: interface doc drift.
- K5: contract sentence on the bulk-only shape refusals.

Conditions that still stand: when the job lands, its assembly joins the guard and snapshot lists, plus a host-builds-from-Entries ArchTest; 4d proves its declaration against the BFF writer; 4c refuses renumbering on Update.

## 2026-12-16 — 412-ip pass 2: CHANGES

Head 92371bea01, Opus full pass. No F1: all rulings hold, and the caller pin catches every bypass form.

Fix now:
- F2: the 65-minute staleness window leaves out the queue lockDuration (PT5M). The correct window is 90 minutes.
- F3: the Action read's column list is untested. Dropping createdonbehalfby silently passes the 1d refusal (mutant U25 survives).
- F3: ClaimsEngineReadColumns gives any file a route to sprk_engineright that the source pin does not see. Needs an IL pin.
- F4: wording on duplicate deliveries, and the amended sweep criterion at the allow-list.

K: the K1 race (#4382); modifiedon as the clock; a Failed resubmit does not loop; familyId is unchecked.

## 2026-12-16 — 412-ip AGREE at 013be08344

Scoped check of 92371bea01..013be08344:
- the window is 90 minutes (10-minute lock renewal + 5-minute queue lock, per delivery);
- a column-list test (U25 and U26b killed);
- an IL pin on get_ClaimsEngineReadColumns (A03 killed);
- the K1 wording and the amended sweep criterion are now in the allow-list doc.

K: the window constants are pinned to literals, not to their sources; follow-up filing requested. The allow-list stays empty until the IP 062 PR, which comes here for review.
- #4387 (412-ip) merged as 352e4e860d on the owner's go in rules-engine's session. Tree identical to merge-tree(0b2a817178, 013be08344) = 95e3e1438a. Queued for the next DEV build. No live caller until IP 062.
- #4380 merged as 01c71f12e5 on the owner's go in field-mapping's session. The pinned head 4c2005be22 differs from the agreed 4a2722413f only in /// docs (K4). Tree identical to the merge-tree. Queued for the next DEV build.
- DEV Core User outbox Read: the owner said "We should not lower it because we want users to be able to read messages to the entire team / business unit". It is not lowered; dev stays Deep. The ACME 1.4.0.0 dispatch is on hold, because the source (config/feature-role-privileges.json, #4168/#4177) sets Basic and calls every outbox row the recipient's own notice. I've asked the owner whether they meant these personal notices (the briefing suggestion, communication-arrived, the RI action) or shared messages (sprk_communication, which this does not affect).
- Owner, 2026-12-17: "Notices too". Core User outbox Read stays Deep in the source and on every stamp. This replaces #4168's Basic.
  - Only Read changes; the other 6 outbox privileges stay removed. No reply path writes the outbox as the user: replies are sprk_communication rows, where Core User has Deep on all 7 privileges, and dismiss is written by the BFF as the app after an owner-scoped check.
  - The Console notices list stays owner-scoped. The wider Read applies to model-driven views and Advanced Find.
  - Source fix: role XML plus feature-role-privileges.json, as 1.4.0.1, reviewed here before the ACME import.
  - ACME expected diff: Core User −6 privileges with Read unchanged; Basic User +Read at Basic; Ontology Service +AppendTo ×2 at Global.
- 2026-12-17: FactCaller.ForUser callers on master (IP sync question).
  - TimelineService ×2 and FactResolverCandidateAccess are allowed: display only, or narrow-only.
  - InteractiveRulesService.EvaluateAsync is allowed only while RightSource is unset, because its commit would feed user-read facts into an engine write (ruling 2b). This is already enforced by RightSourceWiringGuardTests (f366c81edf).
  - Wiring RightSource comes back here with the background-facts precondition and the open preview-differs ruling.
  - IP sync merge 2f0af4327a: Opus review running.
- 2026-12-17: #4388 (SpaarkeMaster 1.4.0.1, 7f24de205b) ACCEPTED.
  - One role line: Core User outbox Read Deep. The expectations file differs only in that value. The config change is text only. The guard caps Core at Deep and every other person role at Basic.
  - The ACME dispatch stays held until the updated 1.4.0.1 plan is accepted here.
- 2026-12-17: 1.4.0.1 published: #4388 merged as 353d811eb2 (tree verified), buildId 2026.12.17-538. ACME 1.4.0.1 plan ACCEPTED. Expected diff: Core User −6 with Read unchanged at Deep (any change to Read is a stop); Basic User +Read at Basic; Ontology Service +AppendTo ×2 at Global. The dispatch go is the owner's, in provisioning's session.
- 2026-12-17: IP master sync 2f0af4327a: CHANGES. No access check was dropped or weakened.
  - F2: sprk_ipwizardrun.sprk_createdbyperson is secured with no FieldSecurityProfiles rows. sprk_importbatch has the same gap on master; to be filed.
  - F3: four stale unit tests outside the author's filter.
  - F3: IpReferenceNumber and IpStatus propose writer-only columns that the snapshot misses, because it reads only the R1 entries.
  - F3: four ForUser pins; RightSourceWiringGuardTests already covers RightSource.
  - Accepted: the sprk_event/sprk_engineright citation, with a naming-scan exemption for exactly one mention; email-document IP links refused as NonMappable.
  - K: KnownPurposes → FrozenSet.
- 2026-12-17: IP master sync AGREE at 4ccec56089 (8d0600e9f7 is notes only). Scoped check: profile rows correct; the numbering change is braces only; derivations declared; snapshot covers the IP entries; ForUser pins; one-tuple naming exemption; FrozenSet. #4389 filed (sprk_importbatch). K: the re-file test stops at WhoAmI. The push is OK.

### 2026-12-17 — IP task 062 (creating Action raise) pass 1: CHANGES at 43b69886e5
Two independent Opus passes (access/write path; base-date rule/test strength, 14 mutants, 13 killed). Access core holds: AppendTo as the user before the write, fail closed, denied = unknown; Create not upsert; fixed body pinned; Secure family owner via the resolver; engine gateway selected in a deployed BFF; engine codes never in a response. Fix now: (1) base-date rule must require the date matching the filing type's code (either-date lets a right leave Planned undocketed); (2) CREATED then CONFIRMED double-raises (duplicate deadline Tasks) — CONFIRMED returns AlreadyRaised when the CREATED Action exists; (3) pin the gateway's only caller to the raiser; (4) deterministic CONFIRMED id pre-creatable if any person role holds sprk_event Create — verify, else coded/counted Warning repairable by the sweep (no new secret); (5) Warning-level logs for failed outcomes; (6) call the gateway on AlreadyRaised so a transient Unavailable is retried; (7) lazy raiser resolve on the stage route; (8) IsSecured=0 guard on sprk_creatingactioncode; (9) Trim test; (10) doc/ledger text. Release gate: the column ships before or with this BFF (else dateless moves out of Planned answer 500); fix Entity.xml IntroducedVersion. Accepted K: check-to-dispatch window; create directly in an active stage (owner asked via IP whether to refuse); IP Actions join the engine forgeable-row K (task 700 §8); re-raise sweep filed later. Publish delta +0.48 MiB, ArchTests 3,782/0. Next: scoped check of the fix, then pass 2.

### 2026-12-17 — IP task 063 (W3 renewal period writer) wiring: AGREE with conditions
No route; concrete IpRenewalPeriodWriter with an empty caller pin (rules 405 adds itself under uac-r2 review); background app-only, PersonLessWriters entry, owners via RecordOwnershipResolver at write time. Conditions: (1) it authors K3-trusted engine rows, so the method-caller pin needs must-fire/must-not-fire controls, the payload is constructible only by the engine, and ruling 2b applies to every value; (2) one-open-period under concurrent runs via a per-right lease or deterministic Create with judge-on-collision; a row the writer did not create is never adopted (coded, counted Warning); confirm no person role has native Create on sprk_iprenewal; (3) an open-period update touches engine-only fields only and never reopens or moves a completed or cancelled task; (4) sprk_nextrenewaldate is writer-only; fix the "basis facts" inconsistency per owner question A; (5) sprk_iprenewal is registered as a secure-if-any family edge with the ancestor stamp and accesspermission, and the must-fire test covers walling after the write; (6) user update via G5; user delete of a renewal refused (admin deletes cascade to children only); unknown = denied; (7) Refused results logged at Warning. Owner question A (user-editable columns) is the IP owner's.

### 2026-12-17 — IP task 063: renewal Tasks stay engine-written (split AGREE)
Rules engine: the renewal Tasks are its own CreateTask intents (claim key, K3 stamp, miss sweep), not part of RaiseRenewalIntent. uac-r2 agrees that W3 writes only the sprk_iprenewal row and sprk_ipright.sprk_nextrenewaldate (IP owner decides the change to design §9.3). Conditions: keep the empty method-caller pin, the engine-only payload construction, 2b, and conditions 2/4/6/7, plus condition 5 for the renewal row; define the partial states now that there is no shared change set (a row with no Tasks is repaired by the miss sweep; an orphan Task is written idempotently or reported as a counted Warning; test each); stored Task intent ids are writer-only and never an access source; 405's review must confirm that the engine CreateTask update never reopens or reassigns a user-touched Task, and that its Tasks are owned through the resolver on the secure-if-any edge; the CommitAsync → IPlanExecutor in-request path is acceptable only while RightSource is unset (RightSourceWiringGuardTests), so wiring it brings W3 and 405 back for review; the W3 pin names the 405 executor only; no principal parameter.

### 2026-12-17 — ACME 1.4.0.1 post-run: stop on Core User explained by O-6
Run 942c2c09: H0–H14 done; H13 cost query fault (429), resumable on the owner's go. Diff matches the plan except Core User −2 (Read Global on sprk_procedure and sprk_procedureversion). That is the O-6 Read, kept out of the role source by design and re-applied by Deploy-EbillingBillingAdminRole.ps1 after every release import; the plan left that step out. Expectations exit 0; feature -Verify PASS; IP roles empty; sprk_duedate DateOnly. uac-r2 has no objection to O-6 -Apply → -Verify → resume H13 (owner's go in provisioning's session). The -FlaggedUserPlacementConfirmed switch waits for provisioning's step-P detail (counts and role names only) and a match with the earlier confirmed ACME run. Future release plans add "O-6 -Verify, -Apply if drift" after import.
- Placement confirmed (O-6 condition 6) for this one ACME apply only: step P shows 0 flagged-external users and 0 group teams, as at runs 126857ae and daab17b3; the "GAP" line is the empty-walk warning. Condition: re-read 0/0 immediately before the apply; the owner's go is given in provisioning's session; report back -Verify, the count of privileges changed (2) and the H13 result.

### 2026-12-17 — ACME 1.4.0.1 import reset the access-marker lock
Set-AccessMarkerFieldSecurity -Verify on ACME: all 10 marker columns are IsSecured=false and neither profile has field permissions (the lock lives only in the Active layer; the managed upgrade re-applied the metadata). Profiles and memberships survived. #4013 and #4025 -Verify pass. Ruling: (a) re-apply with the 2026-12-13 parameters only after #4391 (adds sprk_ipright and sprk_ipfamily sprk_accesspermission to AccessMarkerColumns, the Pester pin and the control plane's ScriptAccessMarkerPairs; (p9) refuses -Apply until then; IP writes the column only app-only) merges; dry run → -Apply → -Verify, with the owner's go in provisioning's session. (b) #4228 is widened: ship IsSecured and both profiles' field permissions in source, with membership assigned right after import and before the BFF takes traffic (the ordering is the owner's call). Every release plan adds "access-marker -Verify, -Apply if drift" after import.
- #4391 merged as b8d0609a2f (merged files identical to the PR head a627046afd); the ACME re-lock runs from that SHA.

### 2026-12-17 — IP task 062 pass 2: CHANGES at ad15062c7d
All ten pass-1 items done (13 of 14 mutants killed; ArchTests 3,788/0). Fix now: (1) a right created already Closed is docketed (probe failed on head), so Decide must return closed; (2) a right with no filing type now gets a 500 when it leaves Planned, so answer 400 with an actionable message; (3) a null code counts as the EP-PAT-UP exemption, so an unseeded column lets rights out unchecked: use an explicit "raises nothing" sentinel so null fails closed, or gate the deploy on the seed count; (4) log no_base_date at Warning (on create it now always means never docketed; refusing on create is the open IP owner question, recommended); (5) rules-engine: the Action's sprk_basedate stays user-editable (sprk_event Write at Deep), so IpActionEntry and the evaluate job must refuse base_date_mismatch against the right's date read app-only, landing before the IP module merges to master; (6) test the on-behalf-of half of IsOurs (M13 survived); (7) correct the release-gate note (column absent → every move out of Planned is a 500). Known limits: a code changed between triggers (file with the #4390 sweep); a legacy stage without a lifecycle; an Unavailable on CONFIRMED is repaired only by the sweep.

### 2026-12-17 — IP task 062: AGREE at 6dfdafada9
Scoped check of the pass-2 fixes: a create already Closed decides nothing; no filing type gives 400 ip_filing_type_required; NONE is the only exemption (null, empty or whitespace fails closed; lowercase falls to unknown_code, a 500); no_base_date is a Warning; the on-behalf-of IsOurs theory; the release-gate note is corrected. Before the module merges to master: rules #4392 merges first; the column and its seed (NONE for EP-PAT-UP) ship before the BFF; the owner answers the active-lifecycle create question (built before the merge if yes); the module PR gets a full uac-r2 review.

### 2026-12-17 — IP owner answers (relayed by ip-module-r1; design decisions)
(1) Creating a right directly in an active stage without its matching base date is refused (BaseDateColumnOf; NONE exempt; Planned and Closed creates unaffected). Built as a slice after 063, before the module merges; uac-r2 reviews it. (2) The renewal Tasks are the engine's; W3 writes only the row and the next renewal date. (3) User-editable renewal columns: payer, money, agent confirmation and basis facts. Decision, outcome and pipeline change only through tasks and W5. uac-r2 follow-up: basis facts leave W3's engine-only list, and a same-period W3 update never overwrites a user's basis edit (tested).

### 2026-12-17 — IP 063 build facts: rulings
(1) sprk_iprenewal has no sprk_accesspermission. Agreed, no schema task: the renewal's effective Restricted/Secure state comes from the right through the family stamp and edge (fail closed); shown in the 063b review. (2) Removing native Create on sprk_iprenewal from the IP roles is required (no Delete either), pinned by the expectations file and the feature-role guard; the IP owner's go is given in their session. (3) The user path is the generic PATCH as the user, with IpRenewalRules allowing only payer, money, agent confirmation and basis facts, matching sprk_ipright. Known limit, to be filed: native Write can change engine-only and W5-only columns outside the BFF; the close is field security on them, written by the BFF app only, as a new access-marker-mechanism target that waits on #4228. Until then W3 re-asserts the engine values on a same-period write (Warning), never refuses the engine's period because of a user-edited value, and has a test for it. paidOtherChannel: W3 is the only other writer of a W5-only column, and the guard pins that.

### 2026-12-17 — rules #4392 (IP Action base-date check): CHANGES at af9c9ced3a
Two Opus passes. The reads are app-only, there is no TOCTOU, a recalculation "unavailable" fails the job and stores nothing, non-IP Actions see no regression, and the IL pins hold. F1: the check is scoped by the Action's own sprk_eventtypecode, which is natively editable. Changing the code to an unmapped value, to a different-case value, or to the other mapped code with a matching date escapes the check, and recalculation then accepts the stored code. Fix: scope by identity (a non-engine Action the app created), re-read the creating code app-only, and refuse final unless the code and date match; add must-fire tests. F2: separate the unavailable and mismatch logs and log the exception type. F3: test a Guid.Empty app identity. Known limits: the delete-between-reads label; a legitimate date change fails final (H-3); engine-stamped IP rows are bounded by the field-security K (task 700 §8).
- #4392 AGREE at 2c915e23fc (scoped check): scope by identity (not an engine row, createdby = app); the code must equal the right's filing type's creating code (ordinal after trim), mapped, with a matching date, all read app-only, else final Mismatch; an engine row carrying an IP code is Mismatch; re-pointing to another right is refused by the existing right_mismatch / TrustedRightOf; the logs are split (50514/50515, type name only); a Guid.Empty identity gives Unavailable. This meets IP 062's merge-order condition.
- #4393 merged as 5bb8c0d819 (the files are identical to the PR): (p1) reports the access-marker writer outside a MANAGED solution as INFO, keeps the fixed-id check, and still FAILs on an unmanaged solution. The ACME re-lock runs from that SHA with a fresh owner go in provisioning's session (the earlier go named b8d0609a2f).

### 2026-12-17 — contracts-r2 tasks 030 and 011 (agent profiles, MCP narrowing): CHANGES at c8b87157cd
Two Opus passes; 17 of 19 mutants killed. What holds: profile rows are BFF-owned; the Person row is always the caller's own (token identity, rollback same-row); the matter routes sit behind the record-route filter (Read/Write, uniform 404); the run path never applies a Matter layer; no re-pointing; the cache key includes the user; MCP narrowing only narrows and fails closed; CIAM and home-directory tokens are refused; logs carry ids and codes. F1: users flagged sprk_isexternal are never refused, so they get the firm's house positions, matter layers on shared matters, their own Person rows, and governed MCP tools. Classify the caller with CallerExternality in the resolver and the writer (external gives 403; a fault gives unavailable), with must-fire and must-not-fire tests (including an unflagged Model-1 #EXT# guest); opening profiles to outside counsel would be a new owner decision. F3: test the writer's FindRowAsync re-check on its own. Text: stale ledger line citations and the comment at FeatureRolePrivilegeGuardTests:248. Known limits: free-text positions; the matter gate is Dataverse's own answer (N2); 90-second cache staleness.
- contracts 030/011 AGREE at 7b8aa47543 (scoped check): the resolver and writer share one caller step through CallerExternality.ClassifyCallerAsync (external 403 CALLER_EXTERNAL; no systemuser 403; a lookup fault 503, type only), run before any cache read; MCP hides governed tools on refusal; FindRowAsync re-checks have their own tests; the ledger and comment are fixed. The master PR is clear from the access side.
- #4392 merged as 9b1ac1975b (the Rules files are identical to the AGREE head 2c915e23fc) and is queued for the next dev build. IP 062's merge-order condition is met.

### 2026-12-17 — IP master sync 68ed096f5e verified; IP 063a (W3 writer) pass 1: CHANGES at 476cdc9d89
Sync: it contains #4392 9b1ac1975b, and the merge-tree equals the merged tree. This meets module-merge condition 1. 063a, from two Opus passes. What holds: id plus createdby=app trust, the period taken from the id, restore not refuse, id_foreign, one transaction, ForChild owner, basis facts never written, unambiguous id, lease in finally. Fix now: (1) LastPaid must return the last covered term, because a paid block reads as abandoned (paid < recorded) and the engine stops planning, confirmed by a probe; (2) ruling 2b: the fact source must apply W3's trust rules (app-created rows only, the period from the id) through one shared helper, because a user-edited or person-created row moves openPeriod and lastRecorded; (3) IL-pin the constructor to FromIntent and pin the WriteUnderLeaseAsync/CreateAsync callers (A3 and A4 survived); (4) sprk_nextrenewaldate becomes writer-only on sprk_ipright and is re-asserted on a re-send; (5) tests for U1 and U2. Rulings: sprk_createdbyperson on sprk_iprenewal is accepted as provenance only (add it to ProvenanceOnlyTables now); a false restore Warning is K; periodscovered on recorded rows is K, closed by #4395. Known limits: the W5 race needs a row version in 064; the lease is not renewed; over-length values come back retryable; NotPayable/Cancelled re-plan; a past next-renewal date on paidOtherChannel; doc drift.
- 063a fixes AGREE at 2082e029a4 (scoped Opus check; 12 mutants killed; ArchTests 3,804/0). Known limits: (1) outcome, periodscovered, paidon and the stored period of rows at no W3 id remain user-editable fact inputs, including re-pointing sprk_rightid. This is within #4395; widen that issue's text and the remark. Recommended: drop the stored-period branch until task 070 gives import rows a non-editable discriminator, and fix sprk_rightid after create in 063b. (2) The next expectations file lists IP Create/Delete on sprk_iprenewal as absent; how Read on sprk_iprenewal reaches the IP roles on a stamp is to be confirmed before the module merges. (3) Core User outbox Deep is the owner's 1.4.0.1 decision. (4) History is keyed to the app identity and fails closed. The second full pass covers 063a and 063b together.

### 2026-12-18 — IP 063 full pass 2: CHANGES at abf26642ad; build 92 deployed
063: the renewal code holds (right-scoped ids, the #4395 input list, every generic update path checks shape first and is IL-pinned, create and delete refused, reads gated, no existence leak). Rulings: the invoice lookup is refused until 064 (accepted; 064 checks Read and AppendTo on both rows through CallerRecordAccessProbe). The walled IP family as a known limit is REJECTED: sprk_ipfamily.sprk_issecure is not field-secured and IP User has Write at Deep, so a person can wall a family natively; on the IP branch the reconciliation job then throws in AssignCascadeChildOwners.TablesFor with no per-root catch, which stops the whole run (secure matters and projects too). Not on master or dev. New module-merge conditions: (a) field-lock issecure on the IP tables; (b) contain failures per root in the reconciliation, with a test, reviewed by uac-r2; (c) re-file #4398. Fix now in 063: the design.md:600 and notes:292 wording; an exact-match allow-list test (A2 survived).
Build 92 = 80ad7015c0 (884d3aa147 + master 9b1ac1975b; the FeatureRolePrivilegeGuardTests conflict was resolved with the contracts branch's file). ArchTests 3,640/0; unit tests 69,115 with 1 known failure (ProvisionProject timeout). Deployed with the owner's go; Application started 2026-12-18T02:34:42Z; gate pending.
- IP 063 AGREE at d11caede64 (scoped check: the docs, the exact-match allow-list test and the remark are fixed). Module-merge conditions (a), (b) and (c) are recorded on #4398.
- Build 92 GATE PASS (gate started 2026-12-18T02:34:42Z): no 5xx, no exceptions, no failed jobs; the census Warnings (48), the anonymous 401s and one externalrecordaccess 400 are baseline. 92 is the new dev baseline; rollback is 91. Miss-sweep switches stay OFF until the owner's go.
- Rules small-fixes bundle AGREE at d996ab0a47 (#4386 pin, #4365 undo skip, #4364 RV068, #4360 timeline grouping, text). Known limit: a person can retype a Task as SYS.TASK.MISSED to exclude it from undo; optional fix: also match the TaskMissed intent key. Under review: #4382 run lease 80d09d1d18; H-4 f1c5a4556b. Miss sweep on dev: rules-engine reports 0 engine Tasks and DK-SETTINGS not seeded; turn-on waits for the owner's choice (my recommendation: with 700/702).
- #4382 run lease at 80d09d1d18: CHANGES. F1: FinishAsync and NoteAttemptFailureAsync can overwrite a begun run (erasing the marker and plan, or writing NothingToExecute), so a second delivery can still execute or strand intents; confirmed by a probe. F3: the fresh path's resumesStoredPlan=false is unpinned (M3 survived). Known limits: an unparseable state logs Information (should be a Warning code); a stranded InProgress run happens only when the final write faults; the interactive pass-key collision is to be filed.
- #4382 run lease AGREE at 17ef0f97df (scoped check: MayOverwriteBegunRun on Finish and NoteAttemptFailure; a same-hash job case; state_unreadable at Warning, 50516; K-4 filed as #4402).
- H-4 at f1c5a4556b: CHANGES. The trust checks hold (key matched by recomputation, K3 on both rows, same right, close date; 2b equal to H-1). Fix now: the test fake honours ColumnSet plus a non-Completed must-fire (M11 and M12 survived); an outcome-choice test (M3b survived); F2: a Task-side final refusal must fall back to evaluating without regarding (a Warning code), not fail the whole evaluation and lose next-period planning. K-23 and K-26 reworded; K-26 gates the CloseTask handler.
- H-4 AGREE at e8da21e873 (scoped check: Task-side codes fall back to no regarding with a 50517 Warning; the fake honours ColumnSet; must-fire for all four closes; outcome-choice test). K-26 gates the CloseTask handler.
- Owner 2026-12-18 (in this session): the miss sweep stays OFF on dev until rules-engine tasks 700/702 (real docketing). Then: seed DK-SETTINGS, and set Rules__MissSweep__Enabled and Rules__MissSweep__RecordTaskMissed together, each with the owner's go here.
- ACME access-marker re-lock from 5bb8c0d819 DONE (owner go in provisioning-r1's session): 12 columns on 11 tables, 24 grants, -Verify exit 0 (p1 INFO under #4228), membership unchanged. ACME 1.4.0.1 follow-up closed; future releases keep the post-import O-6 and access-marker -Verify/-Apply steps until #4228.
- Rules merges verified: #4404 at 8e9231f676 (files equal to e8da21e873); #4401 (equal to d996ab0a47); #4400 is CLI-only. #4403 resolution at ba1ade32de checked: the only hand edit keeps both event ids (50516, 50517); merge pending CI. Queued for build 93: #4401, #4403, #4404.
- #4398 (a)+(b) at bef50605d2: CHANGES. (a) the issecure lock on the IP tables is clean (no reader fails open; mutants A-G red). (b) fix now: recent-changes roots unfiltered by Describes (a flagged family still fails the run); log the exception on root_pass_faulted; a modifiedOn test (M5 survived); a ratchet pinning skippable roots to sprk_ipfamily; neutral endpoint detail. Docs: narrow DEF-12 to sprk_securitybu (#4391 covers accesspermission); an IP paragraph in the secure setup guide; a read-only step 0 listing flagged IP rows before the lock. Ordinary-move pass lacks a per-root catch (add or file).
- #4398 (a)+(b) AGREE at 733c050289 (scoped check: recent-changes roots filtered by Describes; LogError(ex); neutral PassFaultedDetail; ratchet pinned to sprk_ipfamily; per-root catch on the ordinary pass too; DEF-12 narrowed; step 0 added). M5 is equivalent; the dead removal will be deleted next round.
- IP 064 shape AGREE (541cba57f5) with rulings: U1 pinned factories and entries (closure/outcome empty until the engine joins under review); U2 the user's Write on the renewal checked as the user inside the pinned closure factory, the W5 core principal-free, decidedby = the Decision Record's confirmed-by and it must equal the checked caller; U4 the superset pairing plus the invoice must relate to the right or family (else rule), 404 for unknown and denied; a payment route under the same G5; U5 the guard covers lookup forms, all eight columns writer-only and mapping-protected; U6 IfRowVersionMatches under the lease with a shared detector and a race test; U7 the right as subject, reason never logged; U8 support field security on renewalscope (owner), meanwhile app-only read and one resolved value for W3 and the engine. 064a and 064d get two passes.
- #4403 merged as 1565d30415 (run-lease files identical to ba1ade32de). Build 93 queue: #4401, #4403, #4404 (all on master).
- IP dateless active-create at 3d273f74e4: CHANGES. The rule is sound on every create path; reading as the caller is OK; the family compensation is OK. Fix now: the wizard offers active stages without a date field (the owner picks a date field or Planned-only); a read-fault test plus a LogCode (M9 survived); the chat create never raises the creating Action (move the raise to the RecordCreationService post-commit). Before the module merges: Closed then reopened to active must check the date and raise (gate on !active(stored) && active(moved)); refuse clearing the base date on an active right; the key-field filing-type change re-runs the rule.
- Dateless fixes at 88a5b5fda0: item 2 closed; item 3 (the raise moved into RecordCreationService post-commit) needs 3a, the HttpContext user equal to the authorised caller principal or skip with caller_mismatch, and 3b, a coded Warning on a caller create with no request. Probe after the write accepted with an explicit allow entry in PostCreateNoCallerAccessGuardTests. Item 4 reopen agreed (contract §2.1 amended). Item 5 option (b): dates fixed after create on generic paths, a typed set-base-date change (user Write, app write, refuses clearing on active), and the key-field change re-runs the rule.
- Dateless fixes 3a/3b/3c + item 4 (reopen) AGREE at 7411d56107 (scoped). Neutral 400 text OK without re-review. Still open: item 1 (wizard, IP owner) and the item 5 slice.
- IP DEF-40 (native writes to sprk_ipright bypass the BFF's rules): a separate slice, a condition for the IP module merging to master. (c) the stage and key-field changes move to check as the caller, write as the app, version-conditional, plus an ArchTest that no BFF code writes a secured column as the caller (two passes); deploy the BFF first. Then (b) field security: the BFF-Managed profile gives the app user Read, Create and Update; the IP profile gives the IP roles Read only; one list of secured columns checks the form, the script and the ArchTest. (a) Remove the IP roles' Create (the owner decides; if not, a recorded known limit). -Verify lists active rights missing their date in the run log only. Live applies with the IP owner's go; I confirm -Verify.
- IP dateless item 5 at 4e421dc835: CHANGES. The route is sound (NFR-01, version-conditional writers, M1-M8 killed; no lease needed). Fix now: the form leaves both dates editable (add to RIGHT_READ_ONLY plus disabled in the XML, and a UI path to the base-date route, or the owner accepts the gap); dates before 1753 must be a 400. K: notes overstate the ArchTest; no engine re-evaluation yet; ledger line number.
- IP dateless item 5 fixes AGREE at 335fb53e04 (form lock, pre-1753 400). Dateless slice may merge into the module branch (not master). Moved to the module merge conditions: the Right actions slice (one SprkModal dialog: stage, dates and key fields through the typed routes) plus the wizard date field; DEF-40. The ArchTest count 3,811 vs 3,815 must be explained before the module PR.
- Rules IP-064 answers (c5f20d559b, FYI): R1 the engine route takes U2's conditions (the caller's Write on the renewal, decider = confirmed-by = the caller, keyed id recomputed, W5 factory pinned to the route). R8/R9 auto-lapse needs a design note before build: IScheduledJob with a lease, facts only from K3/verified records (never user-editable columns unless field-secured), a system decider, version-conditional, a kill switch off by default with dry-run first and the owner's go to turn on, and a reversal path.
- Lapse sweep selects by W5's stored outcome plus the verified record, never by the stage (agreed with rules). BaseDateChanged design conditions: the Action's basedate is written by the app from the stored right (a pinned, version-conditional writer that keeps K3); an ids-only gateway call with the engine re-verifying; the Action's basedate writer-only; a failed raise coded and swept.
- IP will-lapse sweep design (064f, ip-r1/task-064) AGREE with conditions: never lapse early (the later of office-local and UTC; an unknown zone is skipped); one keyed-id helper; record visibility secure-if-any; skip on any payment evidence; skip with stage_diverged when a person moved the stage; System decider, reason never logged; resumable record → transaction → raise; Off by default, Report first, the dev setting changed by uac-r2 only on the owner's go here; reinstatement on the DEF-40 (c) shape. Two passes when built.
- IP base-date Action sync at 6ad8238b54: nearly AGREE. Make the Action update IfRowVersionMatches in the transaction; no filing type → 400 (not 500); a foreign row skipped with an action_untrusted Warning. The 3,811 count was a stale figure (3,815 real), closed.
- IP base-date Action sync AGREE at 7410083c2b (the Action is version-conditional in the transaction; no filing type → 400; a foreign-row Warning). The dateless slice is AGREE through 7410083c2b.
- Build 93 a985d19539 deployed on the owner's go ("Yes build and deploy"); started 15:01:13Z; GATE PASS. Rollback 92.
- #4394 (fixes #4389, sprk_importbatch person columns in the BFF-Managed profiles) on master as d2db8f778d; source only, the DEV grant is an owner gate. The IP dateless slice merged into work/spaarke-ip-module-r1 at df1195de29; the access files are identical to 7410083c2b.
- IP module branch at df1195de29: build 0/0, ArchTests 3,818/0, Ip tests 10,816/0 (matches 7410083c2b). The dateless merge is closed.
- data-onboarding slice 4b (8fbcfddc1c): proposal S (a shared pure AppOnlyColumnRule) agreed. Conditions: a characterization test over every table × set member × principal × op committed on master before the refactor, byte-identical after; pure and fail-closed on missing parameters; the arm order pinned; RecordColumnSets the only source, with an ArchTest against duplicate literal sets; NormalizeColumn forms; every bulk writer runs the registry (census); the owner-bind exemption on Create only; §10/§11 in the PR; two Opus passes, with the baseline and refactor commits sent separately.
- Onboarding 4b clarifications agreed: (a) the guard scoped to refusal sets (2+ members, constants or literals) with a ratchet baseline; (b) a registry-level test now, the bulk-writer census ArchTest as a merge condition of the PR that brings BulkRecordWriter to master.
- Onboarding 4b baseline found untrimmed keys in RefuseAppOnlyWrite's other arms (a pre-existing guard gap on master). Plan: baseline → byte-identical refactor → a normalisation commit (null → refused only), plus refusing any malformed key (whitespace, Unicode lookalikes, empty) with must-fire cases. The communication writer-only arm being unreachable is a known limit; threadtype pins the arm order for both identity outcomes; the record stays complete.
- Rules #4407 (K-4/#4402, reserved pass key poisoned and refused by the producer) AGREE at 4741b713dc (scoped). Next dev build after merge.
- Onboarding 4b baseline 0dc30b2355 accepted (tables from the code's sets, key forms included, header-pinned, lossless). Commit 2 must leave the golden file untouched; commit 3's golden diff only null → refused, plus new malformed forms appended, with a scripted count.
- IP Right actions slice (dc5ad08938, client only): AGREE pending one fix: validate rightId (and the lookup ids in the body) as a bare GUID before building the PATCH paths (a crafted link could send a PATCH to another route); tests. Host list, the type and family omission, and Write-only button visibility agreed. Deploys with the IP owner's go.
- IP Right actions AGREE at d7d54937cb (GUID-validated ids in paths and bodies, rightPathId throws before the fetch; 7 must-fire tests). The module condition stays open until the wizard date field (item 1).
- Onboarding 4b commit 2 ae39bed0d5: golden untouched (verified). Guard alias and reader changes signed off. Conditions: a writer-only mismatch is refused as Undecided with a coded Warning and a test; the five real copies get an equality (or superset) pin test in this PR, with conversion and the array-shaped lists in a filed follow-up.
- Onboarding 4b commit 3: DocumentProfileOutputMapper trims then asks with the listed column it writes (test: a padded protected key is refused); __value and bare _value are malformed; a read-only dev count of padded mapping targets before the PR. #4408 filed for the copies and limits. The PR goes to two Opus passes after commit 4.
- Onboarding 4b: the dev count found 0 of 57 mapping targets malformed; no correction needed.
- Onboarding 4b commit 3: B' agreed (one normaliser (trim + NormalizeColumn) for every arm, the arms first, then column_key_malformed on raw keys; every identity and caller; null → refused only; the 165d bare _value test changed and named; ordering must-fire tests).
- #4407 merged as f40b78a1f6; the handler and test files are identical to 4741b713dc. Queued for build 94.
- IP wizard date field (9d80ac2ad9) AGREE, with small edits needing no re-review (filing-type id validated as a GUID; pre-1753 refused on the client). Reading the code as the caller is OK. The Right actions + wizard date module condition closes once the edits are on the branch.
- IP wizard date edits at 27efba41d5 (bareGuidOrEmpty in utils/guid.ts, pre-1753 refused on the client). The Right actions + wizard date module condition is closed.
- Onboarding 4b pass 1 (00880cf1a8): CHANGES, evidence only. Two padded keys change refused codes (signed off as deliberate refused → refused: threadtype @odata.bind, accessinheritance @odata.bind on communication; add them to the record); the diff script must count refused → other code as forbidden, with an explicit printed allow-list. K: the malformed check doesn't reach the person-path proposal write or the system-principal create; ParentLineage default unreachable. The record re-expanded independently: identical across commit 2; 913 null → refused in commit 3. Pass 2 running on b6524a36d1. #4409 (AccessModelSourceColumns misses sprk_externalobjectidkey) asked of field-mapping-r1.
- IP 064a standing write identity: option (b) ruled (the keyed record first as the record writer, then the W5 row as the app; no widening of the ontology writer's grant or guards). Conditions: W5 verifies the record unchanged; an explicit tested resume mechanism; a refused row after the record is coded and counted, with the row the sole source of truth; a repeated Pay reuses the record only if the row can't reopen, else a per-occurrence key.
- #4412 (#4409, AccessModelSourceColumns derived from ContactAccessColumns) at f0891f21c7: CHANGES. Repair excludes access-model sources only when they are field-secured (Repair.cs:1449), so a non-secured identity column (externalobjectidkey) is still copied. Exclude regardless of field security (in the shared CopyableSourceColumns gate if that is where it belongs), with tests.
- Onboarding #4411 AGREE at 204dd437ee (pass 2: no F; all mutants killed), plus a K4 ArchTest (refuseWriterOnlyColumns test-only) needing no re-review. Merge checklist: K1 derived keys must pass row 2 before slice 4e registers any derivation; K3 BulkRecordWriter escapes Column. #4412 also asked to cover systemuser access columns or pin why not.
- #4412 F1 (Repair) closed at d9a66d6217. Open: the systemuser identity mirrors (homeTenantIdKey, homeObjectIdKey), isexternal and the AAD object id are not in Exact; add them or justify with a pin.
- #4411 K4 guard added at 4f135a7fc3 (a Roslyn walk with a minimum call count, controls); the PR head for the merge check is 4f135a7fc3.
- #4412 AGREE at 95c4eef397 (Exact = contact plus systemuser access sets), with an edit needing no re-review: narrow the guard exemption to the names actually spelled (isexternal, businessunitid, applicationid), per file if possible. The #4411 pin is updated by whichever merges second.
- #4412 final head 5af96730dc (exemption keyed per file: isexternal/Mapping, businessunitid/Repair, applicationid/RecordRepairPassJob; controls). Merge on their owner's go; verify the merge.
- IP 064a pass 1 (42e42d9470): CHANGES. F4: the instruction columns (renewalinstruction, instructionfromperiod, renewalscope on family and right) must be writer-only and mapping-protected, with a pin. RULING 2b: field-secure them (as U8); they change only via 064c's typed path (as the user, then the app); a family-level change needs Write on every affected right, else one coded refusal; it writes a Decision Record naming the person; required before 405. K: pin the W3 and W5 constructors (IL newobj). K (#4395/DEF-40): decisionactor/outcome are natively editable; 064f cross-checks dates against engine data. Pass 2 still running.
- IP 064a pass 2: CHANGES. F1: an aborted standing record is reused with old content (prefer the row's prior decision plus decided-on in the key; same for 410). F4: compare decidedOn at whole seconds. K: delegate to IsRowVersionMismatch; renew or check the lease; 064f detects a reversal from the row (amends 'payment evidence'); 405 tests the re-queue; count orphans inside the try. F1 fix gets a scoped Opus check.
- IP 064a fix head 5785d7d1fd (key carries the transition: prior decision plus second-truncated decided-on stamp; column pins; constructor pins; lease renew; delegated mismatch detector). Scoped Opus check running. 064f: recompute the id from the record's own stated prior and stamp, accepted only after the full trust checks and an id match. Before 405: instructionsetby and seton become writer-only.
- IP 064a catalog commit 815e5a1d1e (hold and do-not-renew catalogued; code tied to decision and actor; ldstr guard): OK, own check.
- IP 064a fix check (5785d7d1fd + 815e5a1d1e): CHANGES. F3: the real writer is untested with a non-null prior (two mutants survived). F4: the closure race should answer Unavailable changed, not invalid. K in 064a: one instant for record and row (064f pairs on decidedOn); a helper to rebuild the key from facts. K for 410: facts carry renewal/prior/stamp and IsClosureRepeat recomputes; keep the id across retries. My own check of the fixes.
- IP 064a AGREE at f8abaf0cc2 (F3 real-writer test; F4 changed only for a genuine earlier-transition record of this renewal; repeat check rebuilds the id from facts; one instant; facts helper pinned). The other-person race is retryable (changed). Open for later slices: 064c, 405, 410, 064f, DEF-40.
- IP 064a merged into the module branch (their owner's go). Owner 2026-12-21 (relayed design): users switch freely until Paid or Lapsed; reinstatement allowed. 064g shape AGREE: strictly increasing decided-on (no key repeat within a second); closed after Paid, Lapsed or grace end; standing never re-decides a user period; stage restore needs Write on the right as the user and only from this period's Will lapse; stagebeforelapse writer-only and protected (2b); the sweep and W5 share the lease; reinstatement typed, with a person's record; two passes.
- Rules 405/410 shape for the owner's 2026-12-21 IP change: early conditions. Stale: final for user decisions with a clear message, retry for standing; agree with W5's changed. Task auto-cancel: source is the trusted decision record; only K3 engine rows of that right and period; cancel never delete, cause recorded, counted, must-not-fire tests. Reinstatement Action IL-pinned to IP's typed route; the engine verifies both records and not Lapsed. Two passes.
- #4412 merged as 3c5a66e0c6 (master); its 9 files are identical to 5af96730dc. Queued for build 94.
- Rules #4414 design note (405/410, renewal decision changes and reinstatement) AGREE at 39d94b08e1 with edits: Write on the right when leaving Abandon (stage restore, also for Hold); closed after the grace end; standing never re-decides a person's period; bounded retries; task reconcile serialized per right, with a race test.
- #4414 note final at d8eee32061 (five edits folded in).
- IP 064g split: 064g-1 (no stage logic) OK, pinned 'W5 moves no stage'; 064g-2 (Will-lapse move, restore, stagebeforelapse writer-only, seed with the owner's go) lands before or with 064f; Paid never cleared. The Write-on-right check is on 410's route for every move away from Abandon; the closure factory stays pinned to 410.
- IP 064g-1 at efbf6ca849, passes pending on the zone commit. The grace-end close uses the office IANA zone (shared IpOfficeLocalDate.HasPassed); no or invalid zone never closes (coded), replacing my UTC-12 ruling. The zone is a trusted app-only source (2b, writer-only when 405 adds it). 064f never lapses without a zone. WillLapseStageMove pin deviation accepted (no operation; nothing targets the right).
- IP 064g-1 pass 2 (7558bad679): CHANGES. F4: closure resume with a fresh OccurredAt answers changed forever (equality on the stamp); use 'record later than the row; row takes the record's instant'. K 064f: pair on decided-on plus code; if several, the latest priorDecidedOn. K: count no_zone after the write.
- IP 064g-1 pass 1: CHANGES. F1: a repeat means the same decision AND the same person (a different person's is a new change). K1: standing skip fails closed (actor != Standing). K2: W3 treats either abandon signal as abandoned. F4: comments say changed retries only for standing. My own check of the fixes.
- IP 064g-1 AGREE at cb2185ace4 (IsAfterRow shared by closure and standing; the repeat needs the same person; standing skip fails closed; W3 treats either abandon signal; counter after the write; 064f pairing on decided-on, code and latest prior, decider checked).
- #4411 merged as f84085f6ba (master); its 40 files are identical to 58f8a37dd4. Build 94 candidate: build 93 (a985d19539) + master 1932613443 (#4407, #4411, #4412, #4413 ebilling refactor, #4394, rules notes and content). Awaiting the owner's go.
- Build 94 (68a98ce725) deployed on the owner's go 2026-12-21; started 20:16:47Z; GATE PASS (baseline only). Notices: mcp-r2 offline (no notice); word-add-in at its new address. 064g-1 merge into the module branch (fcbaba00cf) verified, renewal code identical.
- Onboarding slice 4c design (c195f7fce6) AGREE with conditions. Row 9 FR-38 change: refuse on bulk, keep the BFF drop, one shared SearchIndexColumns with a parity test, every column form. Row 10: ordinal compare on Update (case-only = renumber); prefix case-insensitive with ASCII digits; NotLoaded refuses; 034 dedupe case-insensitive; no numbers in logs. One Opus pass when built.
- #4415 onboarding 4c at 964238ccab: one Opus pass running (006621ec54 is wording only). IP 064h (1133945353: office zone column from the engine calendar, W3 refuses scope Off, renewalScope in the fact doc): one Opus pass running. Provisional: zone-only update is version-conditional, zone column only, not on closed rows, coded when a decision exists. Live column and field security need the owner's go here.
- #4415 onboarding 4c: CHANGES. F1: platform-shape lookalikes (fullwidth digits, letter, hyphen; zero-width) collide via the CI_AI alternate key; NFKC plus strip Cf before the shape check. K: derived keys must reach row 9 (with the 4e K1 condition); the loader keys stored values with NumberKey before comparing.
- #4415 onboarding 4c AGREE at bad7df119d (fold NFKC/-Cf/NFD/-Mn/NFC/trim for the shape check only; the comparer folds and ignores case; renumber stays ordinal on raw values). Verify after merge; next build on the owner's go.
- IP 064h pass (1133945353): CHANGES. F3: the zone guard misses the initializer form. Fix now: one zone check (ZoneIdProblem); correct the Abandoned note and add a test. Before 405's caller: field security on zone, grace end and due date. 064f skips scope Off. 405's review checks the zone comes from PlanExecutor.OfficeZoneOf. Zone update needs no extra logging.
- #4417 (DI-069: the autonumber is fixed after create on every generic update path) AGREE at ec623f3232, own check. Rules 405a (97fa697072): two Opus passes running.
- Rules 405a pass 2: CHANGES. F3: the required standing_pending re-queue test is missing. F1: a refused period still gets its Tasks; cascade the refusal to {key}/ intents. F2 (fix-now): on FinalDelivery map Unavailable to Refused(code), so the rest of the plan runs. K1: W3 should refuse Closed lifecycle (IP).
- Rules 405a pass 1: CHANGES. F4: pin callers of the handler's ApplyAsync and OutcomeContext construction to PlanExecutor. Fix now: verify claim holders like run rows (origin, createdby, modifiedby); keep the detail out of public text. K: lifecycle is natively editable (correct the remark; DEF-40). IP: W3 refuses a Closed lifecycle; DEF-40 adds lifecycle, zone, grace, due and intentkey before 405a goes live.
- IP 064h AGREE at deac7d978c (own check; the golden semantic diff shows 0 of 16,676 answers changed or removed, 2,995 added refusals; right_closed; one zone check; guard forms).
- #4415 merged as c4046206b3 (15 files identical to bad7df119d). #4417 merged as ba6be44292 (its change identical to ec623f3232; RecordTableRules.cs otherwise differs only by #4415, merged first). Build 95 candidate: build 94 (68a98ce725) + master ba6be44292. Awaiting the owner's go.
- #4424 (rules 601 timeline and provenance UI, client-only) AGREE at 938f0998fd, own check. 'Member N' numbers only the readable members returned.
- Rules 405a fix a223f8f2e4: Opus scoped check CHANGES. F4 closed. Claim-holder verification missing in CompletionActionEnqueuer and the HeldFieldChange collision re-read. Ruling: verify creator (app, origin Engine) not modifiedby; person-modified engine holder = AlreadyApplied, never resumed or reused; relies on intentkey field security before go-live. Add the '/' separator control; pin RunIntentAsync and ApplyAsync callers; OutcomeContext compiler-generated only. #4424 AGREE re-pinned to b913497d1e (comments only).
- Rules 405a AGREE at e14733c86a (own check; full ArchTests 3,915/0). HolderOf: creator-verified, Resumable = verified + Intact. Rulings: the TaskMissed path treats an unverified holder as the E-1 squatter (not refused); the RecalculationService pin may read FindClaimAsync. Go-live: DEF-40 field security first (owner go).
- IP 064c shape (66d0a01a22) AGREE with conditions. Must change: no hidden-right ids or counts in caller-readable facts or in the response; keep the governed set app-only (writer-only column or job payload + hash); outsider/insider test. OQ-7: no grant widening (option b if no Update on family). OQ-12: the 405a caller is off on DEV until 064c-1..4 pass and field security is live; prefer a setting that defaults off. #4424 re-pinned to 36eb39c7b0. 405a landed on the IP branch at 2b74fa1f7b (= approved + status docs).
- Rules 405b rulings: closure record (409b shape, run-row trust, closer = OBO caller, repeat close only on a matching open record); a person close after IP paid: an app-only read after the Write check, codes only; two named background-fact entries by signature. Fix-now in 405b: the event complete route refuses engine renewal due and grace Tasks (coded). Rules:IpRenewals:Enabled defaults off; enabling it is a setting change with the owner's go.
- Owner, 2026-12-22, here: a temporary DEV test role on a test user (ebilling Procedure test) is kept until the test is done ("yes keep it"). Removal with notices.
- ebilling Procedure create on DEV fails (a default-team owner lacks Read; by design). Ruling: own sprk_procedure and sprk_procedureversion by the restricted-content team through a named ProcedureTableSet and ForProcedure context (the RulesChangeSetTables precedent), NOT the hard-deny set (that would put Billing Admin's Global Read (D-76) into the depth census). ebilling PR, two Opus passes; the Set-CustomerOwnerTeams -Apply live step needs the owner's go here, before the BFF build carrying it.
- #4434 (sprk_docketreminder schema, no live step) AGREE at fa1f3f11f0. For 412/700: owning principals need Read (Secure: the Secure Record Owners team; ordinary: prefer the restricted-content team via a named context); the reconciler follows the parent; routes check the caller's Task access (NFR-01); per-member trimming; the log holds ids and codes only.
- Build 95 deployed (e78fd50b83, started 15:40:53Z). Gate deferred by the owner's restart. Rules switch e732a8e587 AGREE in shape (+ handler self-refusal, value pins). #4437 (409c) two passes not yet started.
- Build 95 (e78fd50b83) GATE PASS, window from 2026-12-22T15:40:53Z. No 5xx since start. Checked and not from 95: "File is corrupt" x4 while the files were swapped under the old process (also 12-02 and 12-08; one 500 at 15:40:38, before the start; the job retried by the old process succeeded in the new one at 15:42); assigned-access-reconciliation fails every run with the same 5 records as on 94 (#4183); 2 client-cancelled requests. Note: `az monitor app-insights query` looks back 1 hour by default; pass --offset for any history check.
- 2026-12-22 intake #4155: None-marker lineage tables stay withheld for external callers (K: add a table explicitly later through AppOnlyExternalVisibility, with review). Checks: accessor registration, three-state shared lookup in both orders, unchanged AnalysisAuthorizationFilter tests + parity test, unknown table withheld.
- 2026-12-22 rules 414: s0 and M3 (~53,600 rows) OK; Small load (~496,600 rows) on hold until the owner approves a stated number. Auditing is on with no expiry for the three tables, so audit rows remain after cleanup.
- 2026-12-22 word-add-in task 166 (PATCH filing reads): AGREE in shape. (1) ForRequest cache on the route, passed explicitly, null default, reconciler Pass keeps its own; (2) DescendantsAsync probes parallel within a level, max 4, opt-in for the route, merged in LineageTables order, a fault still faults the walk. Matter/communication row reads are not reused without a ruling per pair. Two Opus passes at the head. Expected gain ~5-6 s of 28 s; next designs: call-site inventory, one family walk instead of two.
- 2026-12-22 rules 405c F1 (do-not-pay record created without a confirmed abandonment): fix AGREED (plan carries both sides as alternatives; W3 returns whether the period stands Abandoned). Test = the period stands Abandoned NOW per W5's verified record, asked on AlreadyWritten too; Unavailable creates neither side. Across deliveries open Tasks win: record only when confirmed and no open side exists; record exists + not confirmed = create open Tasks. Executor refuses a record with no open alternative. K: client reverses between confirmation and create, covered by 405f. Two passes at the 405c head; IP's field comes as a small diff.
- 2026-12-22 onboarding slice 4d design: AGREED with one change. sprk_accessinheritance = option B (derive the plain inherited record in the load), because the BFF create writes it, a no-record row whose parent loosens is read as its own narrowing, and the job's 500-write cap is shared by record-only writes and real raises (table/id order). No markers in the load; parity test = DecideDocument writes nothing on a migrated row; the migration identity needs create on sprk_communication's secured column (live step, owner go per environment); batch pacing + DEV trial. Condition (d) closed (RootAccessPermission writes nothing). 4d-4 unmasked exemption agreed in principle: one member, filing parents only, a Secure/Restricted/unknown source maps nothing until 4e; the owner must decide on field-secured source columns. Passes: one each for 4d-1/4d-2, two each for 4d-3/4d-4.
- 2026-12-22 rules 405c addition: three answers StandingAbandoned / Settled / Open (Unavailable separate). AGREED with a change: Settled (creates neither side) needs the engine's own row at its W3 id, the evidence that outcome's writer leaves, and no contradiction; otherwise Open. Existing open Tasks are left for 405g and no more are created. A reopen after Settled must plan its own Tasks (405g or IP reinstatement). IP's diff is reviewed with 405c's two passes.
- 2026-12-22 IP PeriodStanding (405c): AGREED to build as its own commit. The evidence check for Settled is REPLACED by field security: outcome, decision, actor, payment facts and the right's closed reason join the list that must be live before Rules:IpRenewals:Enabled goes on in an environment (pinned by a test; -Verify at switch-on). Switch-on also needs 405e/405d to create open Tasks on reversal of a person's Abandon and on reinstatement. Not payable/Cancelled = Settled; no actor or unreadable closed reason = Open; the re-send lookup needs exactly one intact app-written record.
- 2026-12-22 rules switch-on list (Rules:IpRenewals:Enabled), one copy in rules' notes/renewal-period-standing.md: 064c-1..4, 405b/c/d/e/f/g and IP PeriodStanding landed; full field-security list -Verify; native Create/Delete on sprk_iprenewal removed; the switch's two adds; one gated build with the switch off; then the setting on the owner's go. Per environment.
- 2026-12-22 word-add-in task 166 step 2: (A) skip the document's family walk only when the document holds no direct share and S14 found no children, else walk as today; skipped documents join the final walk in a finally. (B1/B2) memo local to one RefuseUnlessPermittedToLeaveSecureRootsAsync call. (B3) CallerMetadataReadMemo for entity sets; record type reused on success only. (B4) only an id compare against a found cached Secure team; Direct, External and Web API team reads stay out. Separate PR after step 1, two passes.
- 2026-12-22 IP renewals switch-on order: DEF-40 (c) for the stage change (caller check + app write, two passes) is a switch-on condition and is deployed and gated BEFORE sprk_ipright.sprk_lifecycle and sprk_closedreasonid are field-secured; then -Verify, a live stage-change check, then the switch. The guard changes in the same PR as (c). A writer list is needed for every secured column. Rollback below (c) needs the columns unsecured first. The sprk_iprenewal columns and sprk_event.sprk_intentkey may be secured earlier if their writer list is clean.
- 2026-12-22 rules: a secured copy of the intent key (e.g. sprk_event.sprk_intentkeystamp) REPLACES field security on sprk_event.sprk_intentkey in the switch-on list, because the key column is an alternate key. Own task, one Opus pass. Verified = ordinal equality added to the 405a checks; writer-only on every path; no scripted backfill; a refused key is counted and shown to a person; column secured with the app profile first, then the BFF. Live step on the owner's go.
- 2026-12-22 word-add-in task 166: S19 child-table reads may be parallel in step 2 if only one parent's tables are read together, siblings never feed each other's stamps, and the longer read-to-write gap is covered; otherwise leave it out.
- 2026-12-22 rules renewal switch (Rules:IpRenewals:Enabled) AGREE at e13650f4dc; own read of the full src/tests diff against 2b74fa1f7b; author's ArchTests 3,930/0. Merges into work/spaarke-ip-module-r1. Until switch-on, every DEV gate checks by name that the setting is absent or off. Later engine writes to IP renewals must read the same flag and refuse on their own. Intent-key copy = task 405h.
- 2026-12-22 ebilling #4443 (Procedure owner, first head 902f35baae): shape read and matches the ruling. Do NOT add the Procedure tables to secure-record-owner-role.json; instead the resolver refuses a ProcedureRow question that answers with the Secure owner, before any write, tested on both create paths. Two Opus passes start on the NEW head. Then merge, role script dry run, -Apply (owner's go here), -Verify, build.
- 2026-12-22 rules #4437 pass 2 = CHANGES: F1 the new code needs a sentence in docketClosingService.ts CODE_MESSAGES and its test list; F2 a test that a repeat close passes the expected Action. Recommended: re-check sprk_sourceaction in EngineEventWriter.CloseAsync, separate wording for Refused, remember refusals per Action in one bulk request, `required` ExpectedSourceAction. Pass 1 still running; one combined verdict after it.
- 2026-12-22 rules #4437 (409c, d0815af753): both passes in, CHANGES, verdict sent to local_864c1c8b. Must: client sentence + test; repeat-path test; #4436 reorder in this PR; ConfirmAsync takes the same check in this PR; per-request memory of bulk refusals only; `required` ExpectedSourceAction; stale text. Rulings: a check fault answers 403; Write on Task AND Action for every close, NotApplicable included. After the fixes: own check of the fix diff only.
- 2026-12-22 IP DEF-40 writer inventory accepted (IP notes/def40-column-writers.md). The ten sprk_iprenewal period/decision columns may be secured before (c); payer, fee, currency, quote and order columns stay unsecured. sprk_closedreasonid, sprk_duedate and sprk_graceperiodend must join the central writer-only list (create and update) before they are secured. Both writer identities need the managed profile. IP sends a short shape for (c) first: caller check, parity with what Dataverse enforced on the user write, row-version condition, who is recorded, reopen, guard. Two passes at the head.
- 2026-12-22 IP DEF-40 (c) shape AGREE to build (IP notes/def40-c-stage-change-shape.md). OQ-2 record-rights check is the guard's condition; OQ-3 one 403 on both stage branches (base-date route a follow-up); OQ-5 writer profile = BFF + Ontology writer by name, migration identity in its own Create-only profile during an import window; OQ-7 narrow import allowance, reviewed with onboarding 4f; OQ-8 close check repaired in the same PR. Added: a stored stage with no readable lifecycle fails closed in code; DBNull clears tested on the real mapping; person column recommended before the first customer lock (owner decides). OQ-1 AppendTo on sprk_ipclosedreason_ref for the IP roles: no objection, separate change, DEV grant on the owner's go here.
- 2026-12-22 rules switch-on row 6 confirmed (ten sprk_iprenewal columns secured; payer/money/quote/order not); the Settled test reads no unsecured column; sprk_ipright lifecycle and closed reason and the 405h copy still required. Asked where the service start date is stored and who may edit it. f6cb4619b8 = e13650f4dc in src and tests.
- 2026-12-22 ebilling #4443: exception wording for the two Procedure tables in restricted-content-owner-role.json howToExtend agreed; pushed with any fixes from the passes.
- 2026-12-22 rules 414: M3 done and cleaned (53,600 rows, no throttling, about 107,000 permanent audit rows). Smaller load (about 28,800 rows) needs their owner's yes; conditions: stop at uac-r2's notice, background-job list and a 50-row trial first, cleanup check includes rights and Actions, notice at start and finish.
- 2026-12-22 rules: the renewal service start date (sprk_ipright, sprk_ipfamily) is an engine input that ordinary users can edit. Until it is writer-only, field-secured on both tables and shown to a person before it takes effect, no rule may use paidOtherChannelBeforeServiceStart: refused by the shared rule loader/release import (customer rules too), plus a content test. Row 6 also needs the instruction, from-period and scope columns secured on right and family (the 064a ruling 2b, missing from the list), after 064c's typed app-write path is deployed.
- 2026-12-22 rules renewals: the switch stays OFF, no per-right exception, until sprk_periodscovered is secured and the parent and family links on sprk_ipright change only through the typed path (check as the user, app write, effect shown first, column audit on), then secured; IP builds it after DEF-40 (c). Rules makes ONE table of every engine input that can skip a period, drop or close a Task or record an outcome, sorted A system-written / B a person's decision / C ordinary case data, with a guard tying the planner's facts to it; it replaces rows 6 to 6c. Flag refusal = 405i.
- 2026-12-22 IP renewal instruction columns: service start, set-by and set-on become writer-only now (small commit, reviewed with PeriodStanding). One live field-security step for those three plus instruction, from-period and scope on sprk_ipright and sprk_ipfamily, after that build is gated and on the owner's go, which must name that nobody can set an instruction until 064c ships.
- 2026-12-22 rules 414: smaller plan accepted (7,500 families and rights, 2,001 events, two throwaway tables), waiting for their owner's yes. Measured in M3: the External-team pass (500 changed rows per table per 2 minutes, oldest first, no filter for bulk rows) stayed at its limit for 24 runs; runs reached 119.5 s; it caught up after cleanup. KNOWN LIMIT for a customer import (about 15,000 rows an hour per table): sent to data-onboarding-r1 as a pacing and runbook condition before 4f; a job change, if needed, is uac-r2's.
- 2026-12-22 IP DEF-45, CORRECTS the 2026-12-10/11 #4043 rulings and today's OQ-7: wherever they say a "Released batch" for a write by the import job, read "the batch is LOADING and its approval still holds" (hash of staged content, mapping version and trigger policy recomputed against the approval record; four-eyes where on). Every other state refuses, Released included. State read from Dataverse per write block; batch status, approval and hash columns writer-only and field-secured; the fact is renamed. A second pass after Loading needs its own ruling. IP changes the shared core, onboarding supplies the fact; reviewed with 4f, two passes.
- 2026-12-22 #4449 filed (uac-r2 owns it): the External-team pass falls behind in a bulk load; onboarding's target is 2.4 to 2.8 million rows in 8 hours. Direction: a separate list for rows of an unreleased import batch, a released batch fully processed before it counts as finished. Needed before the first delta import; design after onboarding's DEV trial numbers. DEF-45: onboarding asked to recompute the policy and staged-content hashes on entering Loading (stored-to-stored comparison is not enough), and to confirm the batch columns are secured and the updater runs inside Loading.
- 2026-12-22 onboarding import batch columns: secure them before 037 writes a real row. Approval link, approved version, approved report hash and policy hash = BFF writer profile only (migration identity Read); status, report hash and policy text = a second profile with BFF and job. Mapping version and anything ApprovedFieldsMatch compares included; empty never matches; only the BFF routes set Approved or Released; generic paths refuse first. Script plus refusals, two passes; DEV step on the owner's go here. Four-eyes enforced in the approve route, the setting recorded on the Decision Record. Table content hashes now sit inside the approved report; recomputed before the first write and on resume. Self-link updater runs inside Loading.
- 2026-12-22 ebilling #4443 pass 1 (0ff1101a52): AGREE; pass 2 running. Pre-existing defect outside the diff: version upload and draft ask the caller's Write on sprk_procedureversion, which no role holds by design, so a billing administrator cannot publish. RULING: the authority for a version is the caller's own Write on its Procedure (read server-side) plus Read on the version, one shared function in the route and StoredFileService; roles unchanged. Own PR on top of #4443, two passes, tests with the shipped role's rights. Dev check: does the default team hold Read on sprk_ratecard.
- 2026-12-22 rules 405j: the renewal input table is accepted. Two pieces are now required before the renewal switch: (1) a daily renewal check that plans every right in scope, compares it with what is stored and shows a person every difference; (2) 405h widened to one secured seal over an engine Task's fixed stamps. Stage is secured with the lifecycle and closed reason after DEF-40 (c); the renewal row's right and design item and periods covered join row 6; grant and registration dates get the typed change. The repository keeps the classified list the guard needs; the full note stays in the shared notes folder. Notes on public branches state what is required.
- 2026-12-22 rules #4437 (409c) AGREE at fcb8428e82: own check of the fix commits 0e25c3c7d3 and 7cabad30a4 against d0815af753. All verdict items done. Conditions: green PR checks; a master merge that changes a file in the diff comes back; the right-source guard stays armed; check the nightly client tests after the merge.
- 2026-12-22 rules 405b rulings: (1) an InProgress closure record may be replaced (closer, date, outcome) while the Task is open; the close write and the record go in ONE transaction conditional on the record version; a Task reopened after a completed close is refused and shown. (2) A period already paid in IP needs no record and no W5 call when the row is the engine's own; a contradicting outcome is refused. (3) CHANGES an earlier ruling: the event routes refuse renewal Tasks only when the switch is on; 408b part B and a screen that offers the close become switch-on conditions. (4) No closure record while off; the daily check's first run lists such closes for a person to confirm; a payment is never inferred. The IP row is checked before the close write. 405j classes agreed (stage, lifecycle, closed reason = B).
- 2026-12-22 ebilling #4443: AGREE at 0ff1101a52 (both Opus passes). Before merge, one push with three test additions and the wording items; own check of that diff. After the merge: role script dry run plus a read-only check of the caller default team's Read on the two rate card tables, -Apply on the owner's go here, -Verify, then the build.
- 2026-12-22 IP base-date check (e1669084e8): CHANGES, one fix. A supplied stage that gives no id is refused as undecided in the check and in the status derivation; the other lookups read the same way are swept. One full test run with 0 failures is required on the module branch before it goes to master, not per slice.
- 2026-12-22 rules 405k (daily renewal check) shape AGREE to build, with conditions. The two executor guards (one Task per right, type and period; one lease per right) apply to every renewal plan and count only trusted rows. The check may create a first-fee milestone Action without a user check through a separate pinned entry point, from server-held dates only. Reopened cases outside 405d/405e are shown to a person until the period has an outcome. Reinstatement plans the period after the lapsed one onwards; the lapsed period's fee is stated on the reinstatement record. An outside alert is a condition for customer environments. Confirming an earlier close accepts a Completed Task with no outcome, for that route only. The Daily Briefing must be proven to show findings before slice 4 is accepted. Passes: one for slices 1, 3, 4; two for 5, 6, 6a, 7. 405g may move after switch-on only when the owner agrees (asked in the IP session, OQ-12).
- 2026-12-22 rules 408b part B split. B1 (ClosureService: close and confirm) may start after #4437 merges: the trusted right is the row's own engine right, cross-checked against its source Action's right; a difference closes nothing and is flagged; the guard allows exactly that one setter; two passes. B2 (interactive commit) stays off and is not a switch-on condition; a plan that differs from the preview gets one constant refusal (owner decides); a reviewer counts as a person.
- 2026-12-22 IP renewal key: AGREED to remove `sprk_iprenewal_rightperiod` and secure `sprk_rightid`, `sprk_designitemid` and `sprk_periodnumber` (a column in an alternate key can't be secured). Readers keep the computed-id check. Onboarding confirms first that its import uses the landing key or the computed id. Two live steps in one DEV session on the owner's go here; the key removal needs a solution upgrade in customer environments.
- 2026-12-22 ebilling rate cards: the Billing Administrator role carries the five Basic markers the routes ask for (rate card Create and Write, rate Create, timekeeper Create and Write), in its own PR, after ebilling shows what stops a natively made card from being used for billing. Rule set Read stays Deep (EB-D-162): the role is for people homed in the customer's top unit. ISS-082 (#4452, 97bf2d8121) source diff follows the ruling; two passes when the PR is up.
- 2026-12-22 rules 405c: the 405a F2 ruling is REPLACED. When IP stays unavailable through the last delivery, the rest of the plan runs and the run ends Failed with IP's code. A failed run's stored plan is resumed only when it is no older than today's facts; otherwise the daily check starts a new pass. 405c gets two passes with IP's commits.
- 2026-12-22 rules 405h (seal) shape AGREE to build: one secured hash over the row id and stamps; the old seal is checked before any reseal; unverified rows are shown by the daily check before switch-on; engine jobs stay off after a rollback until a sealing build is back; the five changing values are secured with app-only Read. Two passes on slices 2 to 4 as one diff. Live step on the owner's go here.
- 2026-12-22 the renewal alternate key is removed as ruled; a seal on the renewal row would add nothing to its computed id.
- 2026-12-22 rules 408b B1: 422 `rules.closure.right_link_mismatch`, asked before the body's right is compared.
- 2026-12-22 rules 405h base date: correcting an engine Action's base date goes through a checked, resealing step (short shape, two passes). It may follow switch-on only if a written interim route, proven before switch-on, corrects the date without editing the engine row; otherwise it is a switch-on condition. The owner decides the FR-17 change in the rules session.
- 2026-12-22 IP renewal key: onboarding confirmed its import doesn't use the key and will use the computed row id. Repo change being built; the diff comes here before the owner is asked for the live steps.
- 2026-12-22 rules 405r (checked base-date correction) is a SWITCH-ON condition (row 7a, after 405h): no interim route exists. Short shape first.
- 2026-12-22 rules 405k to 405q details AGREED, with point 5 changed: a stale re-driven plan skips only its renewal intents and their Tasks (one code, Completed with diagnostics); the rest resumes. A pass covers one period, re-reads G1 before each create and stops if its lease is lost. The late-payment acknowledgement is proven by the new app-only table (ids, codes, dates; Read for System Administrator only), not by the Task.
- 2026-12-22 onboarding 4d-1 (#4461, a5035eb636): one Opus pass running.
- 2026-12-22 ebilling #4443 AGREE re-pinned to ca12ddc792 (own check of 0ff1101a52..ca12ddc792: tests, config text, docs). Merge on green CI and the owner's yes in their session; then the DEV owner-team script here (dry run, checks, -Apply on the owner's go, -Verify), then the build.
- 2026-12-22 IP 064c-1 (44d38219de) one Opus pass: CHANGES. W5 and the fact document resolve alike (259,200 comparisons). F1: every nested level must carry its service start date, and W5 leaves a pay instruction undecided when the period is due before the covering level's service start (or has no trusted due date); needed before anyone can set that date. F3: a test must read the same stored rows through both paths (six mutants survived). Fix diff only comes back. 064c-1 and rules 405f go live together, before the switch; 405f uses the covering level's date.
- 2026-12-22 intake #4463 (#4155, 6f72111ff3): pass 1 of 2 running. Ruling: a Never or HardDeny marking in the registry overrides a listed map entry (Withheld), with a guard that fails on the conflict. #4439 follows as its own PR on `ExternalInvoiceHiding`, short shape first, two passes.
- 2026-12-22 ebilling rate cards, REPLACES the five markers: Billing Administrator gets Create only (Basic) on rate card, rate and timekeeper; the publish route asks those Create markers, the rule set Write marker and the caller's Write on the card's Procedure. Guards: no Write, Append or AppendTo on the three tables in any source role without a named exception; a timekeeper with no firm never matches. Own issue and PR, one pass, live step on the owner's go here. DEV reads for it go with the owner-team dry run (answers yes or no only, kept out of git).
- 2026-12-22 rules 405h findings: a missing seal holds back evaluation only on an application-created row; overridden creation dates never count as "before the seal"; above the limit there is one alert, which still gives the periods due within 30 days and the earliest date.
- 2026-12-22 onboarding 4d-1 (#4461, a5035eb636) one Opus pass: CHANGES. The derived-key refusal holds. Pair rule: an Update naming neither half nor the URL isn't judged; one naming either half brings both, usable; an alternate-key type is undecided; an unchanged pair leaves the stored URL; a stored column that wasn't read is undecided. Four tests added. 4d-3 must record, per access-deciding column, who may supply it, and refuse sprk_event.sprk_accesspermission from the source too. Fix diff only comes back.
- 2026-12-22 word-add-in 166 step 1 (df14e6973a, base 481aec134f): two passes queued. Rulings: the parallel walk answers as the serial one (a cap reached earlier in lineage order wins over a later fault; the fault is logged); the R3 cache test may change in step 2 only, for one named id comparison against a found cached Secure team.
- 2026-12-22 IP renewal key removal (ip-r1/renewal-key-removal e7c7211403, base 4877be4e76): AGREE by own read, nothing run. DEV order, on the owner's go here: PeriodStanding merged, dry run plus a read-only count of rows whose id isn't the computed one, remove the key, `-Verify`, secure the three columns, `-Verify`, then a person's read of the grid and form. Customer environments need a solution upgrade.
- 2026-12-22 rules 405n/405o: no column for "which plan wrote last". Instead every renewal write path (first evaluation, recalculation, rollback, check pass, resume, second ask) holds the per-right lease and compares the fingerprint, including its own Action's type, base date and right, just before the first renewal write; the lease is checked before each W3 call; a plan with no fingerprint counts as different. Until both land, a failed renewal run is not re-driven on DEV.
- 2026-12-22 IP renewal key removal re-pinned: AGREE at 79eb74373c (publish on re-run, read-only `-CheckRowIds`). The IP field-security script is a thin entry point over `Set-DocumentPointerFieldSecurity.ps1` with three targets, each with its own go: renewal row; instruction columns; stage, lifecycle and closed reason. One Opus pass on the script; the owner is asked for the live steps after it.
- 2026-12-22 rules 405n guard, SWITCH-ON condition: the engine's W3 call carries a required expected state (row version or "no row") read under the lease; a conflict answers "changed" and goes back through the guard. A rollback restores renewal dates only when facts and row are as the apply left them, never for a period with an outcome, and the next daily check must change nothing. Held confirm, accepted held change and interactive commit take the same guard; an out-of-date held item is refused with a clear message.
- 2026-12-22 IP base-date check AGREE at 50fc70db1b (own read of the fix diff and the lookup sweep), on condition that the full unit suite shows no failure from the change. A supplied lookup with no id is refused in every IP rule that decides on it.
- 2026-12-22 rules 405n: an out-of-date held item is updated in place by a check pass (conditional, resealed, old and new dates shown; a confirm carries the version the person saw). Renewal items are not restored when a release or a corrected date is rolled back; the preview says so. Putting the earlier release back in force is rules' own filed issue: required before a customer relies on release rollback, not for the renewal switch.
- 2026-12-22 OWNER DECISION (in this session): "we do not want to delete records unless by an administrator" and "generally we do not want to set records to inactive because we want both active/inactive records to generally be managed in the same process". So ordinary user roles lose Delete on business records, and Archive is NOT the replacement: on events it sets status No Further Action and the platform's Inactive state. Next: an inventory of everything that deletes as the user, then the exact role change goes to the owner. Nothing changed live.
- 2026-12-22 intake #4463 pass 1: CHANGES (held until pass 2 reports; both results go together).
- 2026-12-22 #4443 merged as 6dac9a3139 and #4437 as 16f9b560a2; #4443's files identical to ca12ddc792. Build 96 candidate 677b7e8079 = live 95 (e78fd50b83) + master 16f9b560a2. Needs, in order: rules 414's finish message, the owner-team script with -Apply and -Verify on the owner's go, then the owner's go for the build.
- 2026-12-22 Delete inventory done (static read of the repo). Features that delete as the user: document list bulk delete and clean-up after a failed upload, navigator pins and history, Smart To Do, Reporting's delete, the Assistant's delete tool, and the default grid Delete button. Routes that check the user's Delete: the document delete routes and the external app's delete-own. The Full Access share level and Remove Secure also use the right. So the change needs replacements for personal rows (pins, own to-dos) and upload clean-up before a right is removed.
- 2026-12-22 word-add-in 166 step 1: its repeat runs arrived for df14e6973a (27 of 27; reads 179 to 159, 235 to 220, 247 to 226, 240 to 225; share-store calls unchanged). Pass 1 running, pass 2 queued.
- 2026-12-22 IP renewal key removal merged into the module branch at 04cc31d1f1 (their owner go covers the repo change only). The DEV steps stay held until the field-security script is reviewed.
- 2026-12-22 rules 412, sprk_docketreminder ownership: AGREED that every row (Secure or ordinary Task) is owned by the customer's restricted-content owner team through a named context. Replaces the child-of-Task and follow-the-parent conditions. Conditions: caller-pinned context; ids, codes and dates only; no user role Read; relationship stays NoCascade except Delete; CreatedOnlyByItsWriter; per-recipient check on the Task at send; the role-config entry lands with task 700's table, not before. Person key column required, server-resolved, on a Snooze only; Task-wide delivery skips a person with an active snooze. Routes split agreed; suppress and override need Write on the Task; snooze is Write until the owner rules Read is enough.
- 2026-12-22 rules rollback: no production caller exists until 413b; 413e required before 413b lets anyone roll back a release. Four brief points agreed (note in the description, held date change refused and shown, findings closed as Completed, inactive right still not planned).
- 2026-12-22 IP grant and registration dates (shape note in the shared folder): AGREE to build. Write on the right is enough; a clear on an active right is refused for a recorded period or unreadable history; DEF-43 goes in the slice; old renewal dates may stand until the daily check while the switch is off. A set or correction moves the milestone Action's base date in the same transaction (replaces the 405q rule "not rewritten"): only the Action at the computed id that the application created, conditional on both versions, with a durable trace; it starts no run and moves no Task; a clear is refused while the Action exists. Two passes on slice 1.
- 2026-12-22 IP one renewal history (shape note in the shared folder): AGREE to build. W3 no longer repairs a moved open row (replaces that part of the 2026-12-17 ruling). An application row with an on-behalf-of is unreadable; a person's row that an application created for them is ignored but shown. One unreadable design-item row stops the right. A changed BFF identity stops renewals with ONE alert; the written procedure is required before a customer relies on renewals. Contract 1.7.0. One pass on slice 1, two on slice 2 and on imported rows.
- 2026-12-22 imported renewal rows: none may be loaded until the evidence is agreed: computed id, all landing columns, createdby = a loading identity recorded for the batch by the BFF before the first row, batch Released. Batch rows and job rows are not evidence by themselves; a batch with rows can't be deleted; the loader's user record is kept. Onboarding to confirm how many loading identities a batch uses.
- 2026-12-22 IP DEF-40 (c) head 86168dbe3c (base 2aba53434d): rulings before the passes. (1) A verify step alone is not enough: after the caller check, the stage, key-field and base-date routes also read stage, lifecycle and closed reason as the application, at the same row version, and refuse when they differ from what the caller read; the live verify stays as well. (2) AppendTo "no" and "not answered" giving one refusal is a known limit. (3) 500 "reload" for a deleted right or a throttled write is accepted. Two Opus passes start on the head that carries (1), when slots free.
- 2026-12-22 onboarding, loader evidence AGREED: one secured, writer-only lookup on the batch (`sprk_loadedby`, to systemuser), written once by the load-start route from server config before the job starts; the job compares its own id before the first write and on every resume and refuses the batch when empty or different; batch lookups become Restrict on delete (onboarding's tables; IP changes its own). The privilege to override created-on/created-by is not held by any identity in an environment while renewal rows are loaded, until a DEV probe shows it can't set createdby; the probe needs the owner's go here.
- 2026-12-22 IP trace of a corrected legal date: table audit on `sprk_ipright` agreed (keeps old and new values; live step on the owner's go). A log line for who did it is not durable enough for customers: one writer-only person lookup on the right, set by each app-write route in the same write and audited with it, unless an existing column serves. This also answers (c)'s open question on who changed the stage; the owner decides in the IP session. Required before a customer relies on it, not for DEV.
- 2026-12-22 IP PeriodStanding ready at 5f22d0acc8; reviewed with rules 405c (two passes).
- 2026-12-22 onboarding 4d-1 (#4461): AGREE at 12942270e8 (own check of the fix diff a5035eb636..12942270e8, source read in full; nothing run). Merge once CI is green on that head. Owed: the writer test for dropped blanks and the read declaration on their branch; the column-supply table before any derivation is registered or the first load.
- 2026-12-22 IP order: 064c-1 fix diff, then merged into the period-standing branch; the 405c passes start only on that merged sha. Audit also on `sprk_stageid`, `sprk_closedreasonid` and the person lookup, in the same live step.
- 2026-12-22 rules 405b: (1) the close service may read `sprk_outcome` on a trusted row, one guard entry; (2) on a paid period only Completed is accepted; (3) a fault is 503, but a missing or untrusted row is a 409 with its own code; (4) no new code for the paid-then-unpaid case, with wording true in both cases and a test. The passes look at what finishes the later steps after the 60-second limit and at their identity. Queue: 166 pass 2, #4460, IP stage change, then 405b.
- 2026-12-22 rules 405b point 3 confirmed: with a missing or untrusted IP row, Completed is refused (409) while Not applicable, Extended and Waived go through; the closure record notes the row state, the daily check keeps showing the period until IP has an outcome, and a repaired paid row is shown as a contradiction.
- 2026-12-22 rules 405m/405p: acknowledging a term past grace still ends its finding (until its dates change or a row appears). Cancelling a finding Task no longer quiets a closed Task with no IP outcome, or a paid period whose Task was closed another way: the same finding returns, one per period, no repeat notice on each pass, and it says how to end it.
- 2026-12-22 ebilling #4465: my "refuse a version with a Draft card" ruling is replaced by the smaller rule: refuse with no Published card or with conflicting Published cards; a leftover Draft does not block but the answer lists it before publishing. No deactivation on import: the owner said today that records are generally not set inactive. A "Superseded" status that stays active may follow if the owner wants one.
- 2026-12-22 rules "plan this period again" (one administrator step for a missing Task or attempt, an unsound seal, a result corrected in IP): AGREED. Rules administrator plus Write on the right, asked as the caller, with a stored reason; only when the IP row is trusted with no outcome and no open Task exists; one new attempt per request; the old Task and record stay unchanged. Required before the renewal switch, on DEV too. IP owns the checked correction of a row that is not trusted, and recording not payable or cancelled: before a customer relies on renewals. Short shape first, two passes.
- 2026-12-22 IP import batch links (ip-r1/import-batch-restrict fb06562534, base 8156cf8150): AGREE by own read of scripts and solution source, nothing run. Repo only; the DEV step (dry run, -Apply, -Verify) on the owner go here, with the other IP schema steps. To add: a run stopped between the change and the publish must be publishable by a re-run. Onboarding changes the lookups on its own tables; its test cleanup deletes IP rows before batches. IP base-date check: full unit run 70,940 passed, 47 host time-outs; waits for the re-run of those classes.
- 2026-12-22 IP base-date check: the 46 classes with time-outs passed on the re-run (531/0, their run); AGREE at 50fc70db1b is final. The merge is on their owner go.
- 2026-12-22 rules 016/017 load finished 20:45 UTC, DEV clean (their report). #4471 (bulk event writes fill the External-team pass) is the same problem as #4449, which I own; one design covers both before task 415 and the first delta import.
- 2026-12-22 build 96 candidate 677b7e8079: API, unit and architecture projects build; ArchTests 3,685/0; unit tests running.
- 2026-12-22 onboarding 4d-1 merged as 8cfee13198, files compared with 12942270e8. Not in build 96 (677b7e8079); it goes with build 97.
- 2026-12-22 IP import batch links re-pinned: AGREE at 347c180f01 (publishes on a re-run). DEF-46 (#4474) and DEF-47 (#4475): short shapes first, before a customer relies on renewals.
- 2026-12-22 intake #4463: both passes done, CHANGES: analysis lines withheld for external readers; a narrowed and an unreadable communication give the same privilege flag; the Duplicate sentence follows the external rule; a registry Never or HardDeny marking wins. Subject text and decided-row content for external readers go to their own issues.
- 2026-12-22 rules #4476 (perf harness and sizing notes, 7f85c71878): AGREE by own read of the cleanup, tagging and notes, once three small changes are in (skipped relationships stated correctly, org id out of the committed results, neutral wording for the operator account). The External-team backlog is solved before task 415, whatever the host.
- 2026-12-22 intake #4463: issues filed: DI-89 comment on #1913, #4478 (decided-row values), #4464 (logging). Fix round in progress.
- 2026-12-22 rules 405s "plan this period again" shape: AGREED to build with conditions. Reason in a field-secured column read through one route; the Docketing administrator role by a separate check for this route only (existing routes unchanged); an untrusted row of the check's own table is replaced only after a successful read, its acknowledgement not carried over (405l); the completion Action keeps the earlier date (405r corrects it); the closer may also ask. Conditions: a replaced Task can be closed as replaced with no outcome and nothing sent to IP; "was replaced" fails closed; with no IP row, any recorded outcome refuses; the job repeats the checks under the lease; only engine-claimed Tasks the administrator confirmed are cancelled; the period stays a finding until the new Task exists. Two passes on s1 and s2, one on s3. New column on DEV: owner's go in uac-r2.
- 2026-12-22 build 96 candidate 677b7e8079 tested: unit 69,758 pass, 3 time-outs under load that pass alone; ArchTests 3,685/0. Ready for the owner go, after the owner-team script.
- 2026-12-22 rules #4476 re-pinned: AGREE at 19008bed15 (own read of the code diff from 7f85c71878). Merge on the owner go in their session.
- 2026-12-22 word-add-in 166 step 1 (df14e6973a) pass 1 done: no production defect. To change: the pass-never-gets-the-request-cache test must pin exact counts (11 named-team reads, plus resolver reads); the cap-versus-fault tests must put both tables in one group of four; reject a cache that is not request-scoped at the entry points; one test that the filing answer is not kept. Held until pass 2, then sent together.
- 2026-12-22 rules 405s follow-up: with no IP row, an outcome on any earlier Task, or a run's Task that is gone without a closure record, also refuses; IP's DEF-46 must work for a deleted row. Closing as replaced ends in Cancelled. An untrusted request record may be replaced by a new request (after a successful read; the old record unchanged and named; its Action plans nothing more; an open Task still blocks but may be closed as replaced; next number = highest existing plus one, one winner). Rules decides open or closed from the status value, never the state code, because the owner is deciding whether Cancelled becomes an active status: TELL rules-engine-r1 the decision.
- 2026-12-22 if the owner makes "Cancelled" on events an active status: #4479 (four rules checks that decide from the state code) must be live first, and uac-r2 searches the rest of the BFF, the client, views and jobs for the same pattern before the status changes.
- 2026-12-22 IP 064c-1 AGREE at dedc0288b9 (own read of the fix diff from 44d38219de). No service start date is set on real data until 064c-3 is live. W5 and the planner compare the same due date before the switch (recommended: the rolled date on IP's row), with one shared case where the service start falls between the rolled and unrolled date. The 405c passes wait for the merged sha of ip-r1/period-standing-final.
- 2026-12-22 IP history slice 1 (ip-r1/renewal-row-id f3ae770726, base 990dc86a23): own read of the source, nothing wrong; the guard may allow exactly SHA256.HashData(byte[]). One change first: the check itself refuses renewal creates (and updates) from an import host, or a host that declares nothing, until slice 4 brings the loader evidence. The one pass runs on the next head, queued after DEF-40 (c).
- 2026-12-22 IP period-standing-final merged sha 52ed27911a: the source is exactly 5f22d0acc8 plus 064c-1 (compared line by line); 064c-1 re-pinned to 4a779bcf70 (one shared case and one README sentence). Both sides compare the rolled due date. The 405c passes run on 52ed27911a, after #4460.
- 2026-12-22 rules 412 PR #4480 (head 586311a842, base 6cca022eba) received; two passes, queued after #4460 and the 405c passes. Both passes look at the notice-group guard change, the not-yet-live table list and the resolver merge beside the Procedure rule.
- 2026-12-22 IP history slice 1: AGREE at 6c132b846e. This is its one pass, by own read of the whole diff from 990dc86a23, tests included; the six pinned ids recomputed independently. Every host is refused for renewal creates and updates until slice 4. Merge after the full suites and size delta, on the owner go in the IP session.
- 2026-12-22 onboarding 4d-2 addition AGREED: the core lookup is filled from the pair and counts for owner, Secure decision, stamps and shares as if supplied; an unreadable pair is undecided; an empty intermediate lookup and a differing stored stamp are refused. A private message that carries any filing (pair, typed lookup or stamp) is refused by its own check on the merged row, using the BFF rule for "private"; an unread marker is undecided. One pass.
- 2026-12-22 IP DEF-40 (c) ready at 18525457fd (base 2aba53434d, required change = diff from 86168dbe3c; exports rdef40c, rdef40c.diff, rdef40c-fix.diff). Two passes, before the 405c ones only if a slot frees first; key-field and base-date calls held by tests are fine if a guard fails for a new route without the call.
- 2026-12-22 onboarding 4d-2 readings confirmed. For 4d-3 and 4e: the parent comes from the pair when the lookup is empty; every core record the row names is judged for Secure and Access Permission; no event or communication can load before 4e derives the owner (refused in code). Secure-owner test in 4e.
- 2026-12-22 rules 412 #4480: ArchTests 3,598/0 on 586311a842; three fixes coming (native-create list with live false, a dropped fault becomes a retry, month-end read range). Passes run only on the new head with CI green.
- 2026-12-22 intake #4463 at c716ce7ba5: fix round right except one point: for an external reader every communication source makes the privilege flag undetermined, not only those on lines with detail. DecisionCommitService follows the same rule in #4478.
- 2026-12-22 IP DEF-40 (c): the head for both passes is 557bf227b7 (18525457fd plus a guard that fails for a new route without the comparison; no source change). The passes check the guard's reviewed list, above all RecordOwnershipResolver (family put back after a failed owner assignment) and RecordCreationService (repair).
- 2026-12-22 ebilling #4460 pass 1: CHANGES sent (faults and timeouts reported as such, not as a missing right; the version's Procedure column set only by its own writer; ledger wording; three tests). Pass 2 (tests) runs on the new head. To file: publish, dates, retire and rate card publish record the actor, before a customer.
- 2026-12-22 rules 412 #4480 new head 2a12e73c7d (three fixes; two more dropped faults found and fixed). The passes start when CI is green.
- 2026-12-22 word-add-in 166 step 1 (df14e6973a): both passes done, no production defect; CHANGES for tests sent (exact counts for the pass rule, cap and fault in one group, only request-scoped caches accepted, two missing tests). Check the fix diff only.
- 2026-12-22 intake #4463: AGREE at 5d6fabbd80 (own read of the fix diff). Goes with build 97 after their merge.
- 2026-12-22 ebilling #4460: fix diff accepted at b304dcc364 (own read); pass 2 (tests) runs on that head. Follow-ups #4482 (actor recorded, before a customer) and #4483.
- 2026-12-22 IP PeriodStanding full suites clean at 52ed27911a. The two 405c passes need one head with the rules part merged on it; asked rules-engine-r1.
- 2026-12-22 rules 405b part 1 (b5a10e2ea5) and 405c (37fcbddfa0, with IP 52ed27911a) received; two passes each, 405b first. 405b six points confirmed (sprk_outcome read entry, the rename, the two 409s, the replaced open record, who may finish a stopped close, no person token after the write). 405c: extra Tasks until 405f accepted; NEW switch-on requirement: after IP answers Settled, no open engine due or grace Task for that period stays unnoticed (owner slice to be named by rules).
- 2026-12-22 IP DEF-40 (c) pass 1: AGREE; two older key-field points and three tests go to IP with the pass 2 result.
- 2026-12-22 onboarding 4d-2 (#4486, c07196bfeb) received, one pass on the next head. Ruled: a pair whose type differs from the lookup holding its id is refused; a supplied IP lookup is refused or judged by the full rule before 4e opens a table. The IP branch already counts the IP lookups as filing; the second to merge moves its list changes into CoreAncestorTaxonomy (IP told).
- 2026-12-22 CI green by name: #4460 at b304dcc364, #4480 at 2a12e73c7d.
- 2026-12-22 rules, Settled on an ordinary plan: 405n owns the fix (no due, grace or instruction Task for a finished period; a failed read stops the create), 405k and 405m show open Tasks of a finished period and never close them; for a paid period cancelling the finding does not quiet it, one finding per period, and every such Task has a close that ends it. Row 6f on the switch-on list (405k branch). 405k: one pass after 405c.
- 2026-12-22 IP lookups on a communication: no separate change on master; the lineage and the writers arrive together with the IP merge, and field-mapping tests name both columns then.
- 2026-12-22 rules 405k received at c4406fc40d (one commit on 405c head 37fcbddfa0); one pass after 405c. Rollback of a build that has stored plans with the new diagnostic kinds must be judged before it is deployed.
- 2026-12-22 stored plans: an older build cannot read plans holding the new kinds of 405c, 405k and 405f. RULED: a reader-only PR from MASTER (not the IP branch) accepts them, live one build before the IP module is deployed; fixtures written by the real evaluators prove it; after the writers ran, rollback goes no further back than the reader build. Any new kind or member in a stored plan ships its reader first.
- 2026-12-22 rules reader PR: agreed addition, that build refuses to EXECUTE a stored plan with the two new CreateTask members (run Failed with its own code, state kept); closing, confirming and comparing work. StandingDecision reader ships ahead of 405f. DEPLOY NOTE: after a rollback to the reader build, such interrupted runs stay Failed until the newer build is back and the message is sent again. The pass checks this refusal.
- 2026-12-22 word-add-in 166 step 1: AGREE at 3b43d6dbfd (own read of the fix diff). #4485 accepted as a follow-up.
- 2026-12-22 IP DEF-40 (c), both passes done: CHANGES sent, no lost update or partial close found. The live step that secures the stage column waits until creates that name a stage are handled (create-only exemption, with the create path deciding the allowed start stages).
- 2026-12-22 IP create with a stage: the existing create rule is accepted (no closing stage, own IP type, dates for an active stage, AppendTo as the caller, lifecycle from the stage row), so the create exemption for the stage column goes in. Condition: a create at a stage whose change stamps something (Approved to file) stamps and checks the same, or is refused; one test per stamping stage and create path.
- 2026-12-22 onboarding 4d-2 (#4486) ready at c498025e5c with both rules; one pass, next free slot.
- 2026-12-22 CI: the "Full Unit Tests (Debug)" jobs are advisory and show SUCCESS with failing tests; a CI claim now needs the job log read. This corrects the green entry for #4460 at b304dcc364.
- 2026-12-22 ebilling #4460 pass 2: CHANGES (golden file, one test, one older answer in the finance filter). Check the diff only.
- 2026-12-22 CI job logs read for #4463, #4480, #4443 and #4437: no failing test. Build 96 was tested in full locally and does not depend on this.
- 2026-12-22 IP W3 expected row state (91f1b07f8e, on 405c): shape accepted (state compared under the lease, before the row is judged; a difference is retryable and writes nothing; a failed state read is Unavailable; a row without a version is Unavailable). One pass after 405c. The 405n guard reads the state BEFORE its own facts and hands that same state to the write.
- 2026-12-22 rules 405i (4ac972c75b, on 405c): service-start flag refused at save, publish, import and planning; one pass after 405c. Import checks RULED: every error-level check that save and publish enforce also holds at import, by the same validator, except draft and citation findings, which are reported; updatable fields are judged by the server own list. A change of its own after 405i; the committed releases must pass first; stored releases keep loading. SWITCH-ON row: read-only count that no stored release or unfinished plan carries the flag.
- 2026-12-22 rules reader build #4487 (7f1789af87): one pass, next free slot. A held renewal intent on that build stays as today. A test on the writers branch must run a do-not-renew plan through the job and the executor (merge condition of 405f).
- 2026-12-22 SWITCH-ON rows for `Rules:IpRenewals:Enabled`: the daily check that shows a missing period is live; 405o maps `ip_renewal.changed` to starting again, bounded, then a person sees it (tested); the rollback steps list runs that finished with a held renewal intent and start them again.
- 2026-12-22 IP W3 row state: head now 11370648dc; a create whose answer is lost on the final delivery is a known limit under the rows above.
- 2026-12-22 405o plan (from rules, via IP; not built): changed, busy, standing_pending and unavailable start again once a day, at most three times, shown to a person from the first repeat; with changed facts a check pass runs instead. Meets the bound asked for; check it in the 405o review, and the failed run code in 405l.
- 2026-12-22 rules 405b part 1 pass 1 done: CHANGES, held for pass 2 (both go together). Reader build #4487 pass started.
- 2026-12-22 SWITCH-ON correction: 405o (a completed run that held a period is planned again by a check pass, tested) is part of the same condition as the daily check for `Rules:IpRenewals:Enabled`. The do-not-renew test in 405c (IpUnavailableToTheEnd_FailsTheRun_AndARedriveFinishesIt) is a condition of the merge of master into the IP branch: run with each leftover call, then with none. This replaces the 405f condition.
- 2026-12-22 ebilling #4460: AGREE at 95efdac473, on condition that its server test job logs show no failing test. Follow-ups #4484 and #4489. Build 97. #4470 job logs read, clean.
- 2026-12-22 full suites reported: IP history slice 1 (6c132b846e) 71,025 passed, 4 load time-outs that pass on rerun, ArchTests 3,934/0; rules reader build #4487 size +1,771 bytes, CI ArchTests 3,599/0.
- 2026-12-22 onboarding 4d-2 (#4486, c498025e5c) pass done: CHANGES. RULED: on an Update that changes the regarding pair, a stored core lookup must be sent (kept or cleared), otherwise the row is refused; a stored half or unreadable pair is undecided unless the payload completes or clears it. Diff check only. 405b pass 2 started; next free slot: 405c.
- 2026-12-22 onboarding 4d-2 ruling amended (their point, accepted): a load cannot clear a stored lookup, because the bulk writer drops nulls. So a cleared core lookup is refused too; only sending it again passes, and the message says to correct the stored record outside the load. A stored half pair can be completed, not cleared. In the diff check: a null in the payload is judged as not sent, in every rule of this check.
- 2026-12-22 rules `standingDecision` shape AGREED (PAY_AUTO, DO_NOT_RENEW, PAID_OTHER_CHANNEL, NONE; absent = null = not known, never NONE; other text refused; in no id or key). Its reader is a second PR on #4487; deploy only with both (build 97). For 405f: an unknown code also gives a visible diagnostic; null neither sets nor clears a standing; a held change is judged by its own stored plan hash.
- 2026-12-22 SWITCH-ON row for `Rules:IpRenewals:Enabled`: IP gives UNKNOWN for an instruction value it does not recognise (never ASK), it stays on its own level, W5 leaves the period undecided, and one test runs it from the stored row to the engine diagnostic. Small IP slice, short pass. 405f (60bafb311f, not pushed yet) queued after 405k and 405i. Sizes of three IP slices received, about +0.54 MB against master.
- 2026-12-22 rules second reader PR #4490: AGREE at 7893315c85 (range 7f1789af87..7893315c85, short pass by reading), on condition of clean CI job logs and the AGREE on #4487. For 405f: the explanation of a held renewal shows the client instruction. Merge #4487 first, then #4490; build 97 together.
- 2026-12-22 rules reader build #4487: AGREE at 7f1789af87, no fix-now finding. Follow-ups with rules: a nearly full run record keeps its plan on a failure (before the renewal switch), four tests, the golden tool at the writers merge, more fixtures. 405c pass 1 started.
- 2026-12-22 onboarding 4d-2 (#4486): AGREE at 8edd451dda (diff check), on condition of clean CI job logs and the field-mapping agreement. Build 97. The IP module merge then adds both IP lookups to CoreAncestorTaxonomy and removes them from R1UnsupportedRegardingLookups.
- 2026-12-22 SWITCH-ON row for `Rules:IpRenewals:Enabled`: a renewal held by a stricter gate can be confirmed. RULED shape: one held item per period (renewal first, then its Tasks), judged by the facts of that moment, the same rights as confirming a held Task, asked as the user; a decline is recorded and not held again daily; idempotent; the daily check lists held and declined periods. RaiseRenewal stays under the gate. Two passes, after 405n. 405f head is now 54c519af22.
- 2026-12-22 IP DEF-40 (c): AGREE at 2a809ac574 (diff from 557bf227b7 read), on condition of clean full runs and the size. DEF-48 (reads that end with the host error on a time-out) accepted before the first customer. Securing `sprk_stageid` waits for a build with this change on dev and the owner go.
- 2026-12-22 rules #4490 (7893315c85): condition met, job logs clean, +320 bytes. #4487 and #4490 wait only for the owner go in the rules session.
- 2026-12-22 onboarding 4d-2 (#4486) merged as 1ac46faa10, build 97; merged files compared with the approved head 8edd451dda.
- 2026-12-22 rules 405b part 2 (f6fcbe6037, two passes after part 1) and 405f (54c519af22, one pass after 405k and 405i) received. A raise before IP has its row is a final refusal: accepted if it is logged as an error and the daily check shows that period; the pass decides on two completion Actions for a period that lapses and is paid later.
- 2026-12-22 rules 405b part 1 (b5a10e2ea5): both passes, CHANGES sent as one list. RULED: the completion Action is keyed on the period with the switch on AND off; Completed on a renewal Task needs a completion date from the person (no server default of today); what IP already refuses is refused before the write; an ArchTest census covers every path that can complete a renewal Task. Spaarke clients that complete natively move to the close route before the switch. Part 2 is reviewed on the corrected part 1. 405c pass 2 started.
- 2026-12-22 rules 405b part 2: a lapse is dated by the stored IP decision date (trusted row only, never today; office time zone or a stated reason for UTC). SWITCH-ON row: the IP re-raise sweep in DEF-37 (#4390).
- 2026-12-22 rules 405b part 2: every raise takes a stored date from the trusted row (lapse, paid, and paid by another channel alike), in the office zone of the rule calendar; without one it is refused. Never the current date.
- 2026-12-22 IP renewal history slice 2 (ef5f016c61) received: two passes, after 405c and the row state pass. The source level in the UNKNOWN warning is fine. Row state 11370648dc: full unit 71,046 passed, 3 load time-outs that pass alone, ArchTests 3,943/0.
- 2026-12-22 IP `ip_renewal.history_unreadable`: shown by the daily check (required before the switch); a moved row is restored by an administrator, a foreign row needs DEF-46. Who is told is an owner question in the IP session (their proposal: the paralegal is told, an administrator corrects).
- 2026-12-22 rules 405t (efb5c245d8) received, one pass. RULED: a second post with the same id and the same computed content hash as the applied release is a repair: errors are reported, not refused; any other post is judged in full.
- 2026-12-22 rules 405c with IP PeriodStanding (37fcbddfa0) pass 1: AGREE, known limits only; held for pass 2. Rules 412 #4480 pass 1 started.
- 2026-12-22 rules 405h slice 1 received, one pass. RULED: readers accept the start of sealing only from one definition and one value row with the fixed id, unmodified, within a minute of its creation time; otherwise no valid start (fails closed, own code). -Verify also checks per-record sharing of the column and a start in the future. L4 (audit history) runs before the jobs start. 405t: only an applied release counts as a repair.
- 2026-12-22 rules 412 #4480 (2a12e73c7d) pass 1: CHANGES, held for pass 2 (started). Owner answers for all other tables are unchanged. To rule with the combined list: a reminder goes to the current assignees of the Task.
- 2026-12-22 rules 405b part 2, REPLACES "zone not resolvable: refuse": with no office zone on the row (the renewal rule names no calendar) a lapse takes the stored UTC date of the decision, reported by code and by the daily check; an invalid zone id likewise, logged as an error; a missing date is still refused. Validator error: a rule that starts from a lapse needs a calendar on every renewal rule whose lapse can start it. SWITCH-ON rows: dates counted from an Action without a zone are held for confirmation; a failed calendar read never writes or clears a zone (405n).
- 2026-12-22 rules task 405v (SWITCH-ON row): the calendar check in CheckRelease, and dates planned from an Action without a zone held for a person. 44 of 57 cycle rules in the full draft name no calendar.
- 2026-12-22 rules 405c with IP PeriodStanding (37fcbddfa0): both passes done, CHANGES: tests, one guard and two texts; no wrong plan or execution found. SWITCH-ON rows: unknown renewal scope is a review item (IP passes its own code); open Tasks also looked up by right, rule key and member key; IP asked again on a held or confirmed renewal (405u); the daily check lists a period left with neither side and a final failure; a wiring test through AddIpModule; a closed create proven on dev; field security on the paid columns live. ebilling #4470 pass started.
- 2026-12-22 rules 405h: a start of sealing also needs an empty overridden creation time. Repair of an invalid start: owner go and record first, jobs stopped, engine rows without a valid seal listed and settled BEFORE the value is deleted, then record, verify, a person confirms the change, jobs start. The start never makes a row without a seal trusted.
- 2026-12-22 IP DEF-40 (c) 2a809ac574: AGREE, all conditions met (unit 70,660 passed, 7 load time-outs that pass alone; ArchTests 3,946/0; size +0.005 MB). IP test fix b87c2d4af2: AGREE. Row state and history slice 2 get new heads (tests only) before their passes.
- 2026-12-22 ebilling #4470 (d61a28b55f): one pass, CHANGES. RULED: the rights on a Procedure Version are Read on the version and Write on its Procedure, both as the caller; no role gets Write on a version. Applies to import, draft, version file and the file service. On the three rate card tables no source role holds anything but Read, with Create for the Billing Administrator only. Publish checks the state of the version before the live role step.
- 2026-12-22 rules 405t head c487939c0b: one pass, together with 405i.
- 2026-12-22 rules 405k (c4406fc40d) pass started. 405t repair change read, no objection.
- 2026-12-22 ebilling #4460: AGREE stands at 95efdac473, all conditions met; the one pass-1 failure is the wall-clock test of #4246 and passed on retry. It already holds the version rights rule I listed for #4470, so #4460 merges first.
- 2026-12-22 IP row state c7362e2698 and history slice 2 92e7dceba8 received (tests only against the earlier heads, read). The unknown renewal scope becomes its own slice on top.
- 2026-12-22 rules 412 #4480 (2a12e73c7d): both passes, CHANGES sent as one list. RULED: a reminder goes to the current assignees of the Task; the role from the source Action only when there is none. The reminder table is not applied before its key description is corrected. SWITCH-ON rows for reminders: a Mandatory reminder that reaches nobody is a Warning and in the daily check; one Task never stops the sweep; the size measurement; #4472, #4477, task 700. IP row state pass started.
- 2026-12-22 rules 405w (office time zones, a parameter file in the release; SWITCH-ON row) shape AGREE, one pass after 405n. The office comes from the facts of the run, the zone from the release, the office code is stored on the run. Conditions: offices without a source are listed as "no zone known", never guessed; a provisional zone is reported and the lapse sweep then waits until the date has passed everywhere; IP keeps a stored zone when none is sent; the reader build is the oldest rollback; every id accepted on Linux in CI; test for a changed office. Every office on the rights of a customer is confirmed before it relies on renewals.
- 2026-12-22 405w with IP: while an office zone is provisional the renewal row carries `Etc/GMT+12` (no new column), used only to ask whether a date has passed, never to tell a person how much time is left; Tasks keep the provisional zone; the lapse Action treats it as no zone. W3 may fill a missing or cautious zone on a decided row, never on an Abandoned one, zone column only and conditional on the row version. IP slice (one pass) live before the first release with the zone list. IP unknown scope d40cc98243: pass waits for its results.
- 2026-12-22 405w: a run never changes the zone of an existing Task. When a confirmed zone differs, the daily check lists the open Tasks with the old one (live before that release is applied) and they are corrected through the engine write path, seal checked first.
- 2026-12-22 ebilling #4460 MERGED 603949dc89 on the owner go in their session (build 97); the merged change equals the approved head 95efdac473.
- 2026-12-22 rules readers MERGED on the owner go in their session: #4487 c76d5cd3de, #4490 4e04483487; both equal the approved heads. Build 97 is cut from 4e04483487 or later and must be live before the IP module.
- 2026-12-22 OWNER GO in this session (verbatim: "3. yes proceed - IP session: the stage change, the first part of the renewal history work, the check on renewal base dates, and the protection for import batches."): passed to the IP session for 2a809ac574, 6c132b846e, 50fc70db1b, 347c180f01; merges only. Also "yes proceed" for ebilling #4460 and the two rules builds, which were already merged. No answer yet on build 96 and the owner-team script.
- 2026-12-22 ebilling #4470: AGREE at 87172339e7 on clean job logs. A rate card can be published on a Draft, Active or Superseded version, never on another. Role step after build 97 is live.
- 2026-12-22 rules 405k (c4406fc40d): one pass, CHANGES (ten items sent). RULED: `contradicts_payment` also covers a Task closed as Completed while the row says Abandoned, Not payable, Cancelled or Lapsed, and a paid row whose Task was closed as Abandoned; an abandoned period with an OPEN Task is `open_tasks_left`. 405i with 405t pass started.
- 2026-12-22 OWNER DECISION (in this session), REPLACES "only administrators delete records": "tasks should be able to be deleted; also we will need to be able to delete records if the user has the permission because users will from time to time incorrectly create a record and we do not want them to have to ask an administrator; we DO want to prevent non-permitted users from deleting". So deletion follows the Delete permission. An event made by mistake is deleted; Cancelled stays as it is (inactive), no status change. Open: who gets the permission (own role or every Core User).
- 2026-12-22 OWNER DECISION: the repository stays PUBLIC ("we can't make the repo private because then we have to pay for github actions which cost $3,500+ a month"). Don't propose it again. Notes, commits, issues and PRs keep neutral wording and no sensitive detail.
- 2026-12-22 word-add-in 166 step 1 MERGED (#4488, 1411adf3a6) on the owner go in their session; build 97, filing route times compared at that gate.
- 2026-12-22 rules 405n RULED: a period is finished when a TRUSTED row has an outcome other than open or on hold; exception only for a plan with the closed record and its alternatives while the standing abandonment is verified. An ordinary plan for such a period creates nothing and is shown. Untrusted row, failed read or unknown outcome value: neither finished nor open, no Task, retried or shown. `renewal_superseded` and `period_settled` stay apart. Reader columns in the W5 guard accepted, read only. Two passes on the pushed head (on corrected 405b and 405c).
- 2026-12-22 IP office zone slice bf6c226611 (on d40cc98243): production diff read, no objection, nothing run; one pass together with the unknown scope slice. Accepted: the right's next renewal date travels in the same transaction; an undecided row may take the cautious zone from a late send. IP merges only after the owner answers in their session; the workflow-file resolution comes to me first.
- 2026-12-23 rules, deletion of Actions and Tasks: rules asks the owner in their session how `sprk_event_sourceaction` behaves on delete: Restrict (recommended; Tasks first), cascade after a warning, or no change plus a helper. Matter and right deletes are not affected (event lookups to parents are RemoveLink). If Restrict: DEV probe, clear refusal text in grid, Assistant tool and external delete-own, Tasks before Actions in a bulk delete, script with `-Verify`, live step on the owner go here. Required before the switch: every engine Task without a source Action is listed and the 405n guard answers "can't tell" for it; deleted Tasks and an Action deleted while its run waits are shown to a person; a claim holder that can't be read is retried.
- 2026-12-23 ebilling #4470 MERGED (ca078b4984) on the owner go in the ontology session; equals the approved head 87172339e7, job logs read: 23 passed, 0 failed. Build 97. The rate card role step is not covered by that go. Master at 4e04483487: CI green; ca078b4984 still running.
- 2026-12-23 IP W3 row state c7362e2698: AGREE (one Opus pass; 1,055 renewal tests, 256 ArchTests, 48 mutants). Before the merge: correct the texts of `ip_renewal.changed` and add the cancellation test. REQUIRED with 405n, before the switch: W3 confirms the lease just before each transaction. IP history slice 2 (92e7dceba8) pass 1 started.
- 2026-12-23 rules 412 #4480: AGREE at 79a44be03a once the job logs are clean and the publish size is stated. Confirmed: slot roles become the current assignees, other named roles are told as well, a reassignment during a delivery is retried. REQUIRED with #4473: writes on a snooze row conditional on its row version; the route reactivates an ended snooze.
- 2026-12-23 rules #4476 (documents only): AGREE carries over to 4a02acc016. OWNER (in their session, D-DK-19): docket build and impact preview run in a separate Container Apps Job. Requirements for the re-plan of 414 to 416: not onboarding's migration identity; preview reads and writes only its own result rows; for the build I prefer that the job stages and the BFF writes the approved Tasks, because engine rows are trusted by their creator; one ownership implementation; result rows readable only with Read on the right, no native user Read, fixed retention; runs start through a BFF route with the administrator check. Short shape before code; storage proposal goes to the owner through me.
- 2026-12-23 IP: the owner confirmed the four merges in the IP session. Compared by me: 342e208c22, 9f45c0f64c, 3dc3208b8e, 7be44e7caf have the approved heads as second parents and equal clean merges, except one comment in ci-standalone-checks.yml (read, right). On the IP branch, not master. One full unit run on 7be44e7caf follows. Office zone head is now 8289063bd9 (tests only).
- 2026-12-23 OWNER GO (in this session): "1. yes update permissions 2. yes deploy build 96 when ready". Owner-team script applied on DEV and VERIFY PASS (three declared Read entries added for a team with no members; platform-injected entries taken off by the script as usual). Build 96 (677b7e8079) deploy started after it.
- 2026-12-23 rules 405c with IP PeriodStanding: AGREE at 1b31a70dc1 (fix diff read). Next: the claim-holder commit as its own diff; one full unit run on the head that merges. Rules #4476 merged (b52043428c).
- 2026-12-23 rules 405n RULED: a plan that carries the pair follows the 405c table, also when the row still holds a standing abandonment but W3 answers Open now: the open Tasks are created. An ordinary plan for such a row creates nothing and is shown.
- 2026-12-23 IP row state fixes: AGREE at 023114ad53.
- 2026-12-23 OWNER DECISION (in the rules session): deleting an Action deletes its Tasks too, after a warning ("Delete both"). Shape AGREED: the link becomes Restrict as a safety net; one BFF delete as the person, Tasks and Action in one transaction on the listed row versions, else nothing; refused while a later Action hangs on it (owner asked there); no count of rows the person can't see; other records stay and lose the link; a waiting run ends as "deleted by a person". uac-r2 builds route, grid, Assistant tool and external route together with the Delete permission, after the owner says who gets it. Switch-on row.
- 2026-12-23 master #4498 changes CLAUDE.md section 6 (sessions merge without asking once required checks pass). OPEN: the owner is asked here whether the project sessions take it over. Concern sent: unit test jobs are advisory; access PRs wait for this review.
- 2026-12-23 ebilling ISS-083 (#4465) design: no objection. Deleting a Draft rate card asks what publishing asks, no Delete right for anyone; owner decision in their session that the billing administrator may delete unused drafts. Conditions: Draft judged on the deleted row version, only rates go with it, uniform 404, two overlapping publishes tested, failed reads refuse as temporary. One pass on the PR head.
- 2026-12-23 provisioning #4203 item 2: design AGREED (private file in the shared notes). A new step after H9; the second pointer setting is turned on by provisioning only when no document has an item id, else reported as owed in the run result; no code path removes or lowers a setting; one Opus pass on the PR. Provisioning confirms by name whether ACME's backfill setting is still present.
- 2026-12-23 autonomy session: PR #4500 (open) adds both safeguards to the merge rule (unit-test verdict read; reviews by another project at the head commit). Making the unit-test verdict block a merge waits for the owner. Master is not merged into project branches for this before the owner's answer here.
- 2026-12-23 rules 412 #4480: AGREE carries over to 2f1a8b8e0b (merge of master compared). IP: the four merges are pushed on their branch (4894fb7cd5), ArchTests 3,950/0.
- 2026-12-23 IP lease slice eb0465f05d (W3 renews the lease before each transaction): diff read, no objection; reviewed inside the scope and zone pass on that head.
- 2026-12-23 rules 405i + 405t (c487939c0b), one Opus pass: 405t AGREE, 405i CHANGES (a stored flagged version must refuse, never fall back to an older version). Ruled: CLI layout errors are outside the import refusal; a superseded release or a changed effectiveFrom stays a refusal. One new head, fix diff only.
- 2026-12-23 rules: next heads announced, each checked as a fix diff only: 405k (from c4406fc40d), claim holder (from 1b31a70dc1), 405b part 1 (with IP 4894fb7cd5 merged in as its own commit), 405i/405t (from c487939c0b). New SWITCH-ON row: rules task 405z, the event ribbon, Events page and event side pane close renewal Tasks through the closure route.
- 2026-12-23 build 96 (677b7e8079) LIVE on dev since 06:20:57Z, on the owner go given here. IP history slice 2 pass 1 of 2 (92e7dceba8): CHANGES, two findings (an unknown outcome is unreadable, never none; a repaired right between the two reads is retryable). Ruled: a creator that no longer exists makes the row unreadable with its own reason; a failed read stays retryable. The closure route checks the caller first. Word-add-in 166 step 2: target e35269b9a9.
- 2026-12-23 word-add-in 166 step 2: the per-row walk after a fault gets a bound (none after a failed prerequisite read, stop at the second faulting row), allowed because only grants wait; the email row must not lose a removal to it. New head before pass 1.
- 2026-12-23 rules claim holder 4a5ded5736: AGREE. 405k f179d53b73: ten points met; RULED: a native completion under a trusted Abandoned, Not payable, Cancelled or Lapsed row is `contradicts_payment` (outcome null); a closed right or scope OFF with nothing remembered shows its open Tasks until closed; `task_missing` shows and starts, `deleted` only shows, and 405l proves `Created` comes from every trusted run; the UTC date is fine until 405w. Word-add-in 166 step 2 target e35269b9a9; no extra retry when a prerequisite team cannot be read (known limit).
- 2026-12-23 build 96 GATE PASS: no 5xx, census 48 per 30 min with the same two known principals, Dataverse p95 138 ms (165 ms before), no `Rules:IpRenewals` setting, 43 requests only. One 15 s HttpClient timeout, known noise (10 during build 95). Build 97 candidate being cut from master b52043428c.
- 2026-12-23 rules 405f (54c519af22), one pass: CHANGES, one finding. RULED: a plan with a standing decision names the level it rests on and, for PAY_AUTO, the service start. 405n and 405o compare the engine version beside the fingerprint. 405m shows an instruction Task left open after the instruction changed. Build 97: conflict in the pending release list, both entries kept.
- 2026-12-23 IP history slice 2 pass 2 of 2 (92e7dceba8): AGREE, no new finding; combined list sent, one head to come. RULED: a failed read of the on-behalf-of user of a person row never blocks a right; a parent row with a missing creator removes only the parent facts. Condition: settle `ReadManyAsync` batch failure before its first caller. Rules 405h slice 1 pass started.
- 2026-12-23 onboarding 4d-3 (#4507): RULED option B, narrow: an Update may raise Standard to the inherited level only for a row that had no filing parent, value only (no record), conditional on the row version judged; anything else is refused as built. 4e shows which job removes shares of a row that became stricter. New head, then two passes.
- 2026-12-23 rules 405h slice 1 (050baccce7), one pass: CHANGES, three small fixes. RULED: script output names field security profile members by id only. Onboarding #4507 at 6eec8fe881: the raise matches the ruling; pass 1 started.
- 2026-12-23 rules 405f: AGREE at a5cb698060 once full ArchTests and size are in. Master is merged ONCE on the IP branch, own commit, conflicts listed and read by me, master reader tests unchanged. SWITCH-ON row: `no_period_claim` read by 405l and shown by 405m until settled, never started by itself. 405aa agreed; until it is done the importer refuses a release with two versions of one cycle rule.
- 2026-12-23 build 97 candidate edd015abb0 ready: ArchTests 3,721/0, unit suite 70,414 passed, one load time-out that passes alone. Waits for the owner go.
- 2026-12-23 rules 405h slice 1: AGREE at 4efadb75a9 once full ArchTests are in. RULED: the other schema scripts print ids only, own small commit before their next live run; until CI runs the Pester suites, script PRs state the Pester counts on the final head. 405aa import refusal accepted; a repair must not bring in a second version (test).
- 2026-12-23 word-add-in 166 step 2 pass 1 (e35269b9a9): CHANGES. RULED: a shared walk that stops at its row cap is not done, each row is then walked alone; after a fault during the request a removal under a waiting document may wait for the two-minute job (known limit, stated, logged, tested).
- 2026-12-23 IP renewal history: content AGREE at 2e8cea7b76 (diff read); merge verdict on the final head. IP scope, zone and lease f5f37046ba: the one pass started.
- 2026-12-23 rules 405b part 1: AGREE at 25c11b518a (merge of IP 4894fb7cd5 compared). RULED: the completion date is required only with the switch on; a renewal Task whose source Action was deleted stays refused, says so in its own words, and is shown by the daily check. SWITCH-ON row: the platform refuses deleting an Action alone. `row_changed` after the write gets its own answer (part 2).
- 2026-12-23 rules 405k: AGREE at ae1db22408. 405m adds the reason to `open_tasks_left` (closed right, scope off or settled period). The one merge of master on the IP branch: IP makes the commit on the owner go, rules delivers five resolved files, the conflict list says who resolved each.
- 2026-12-23 rules 405n/405k RULED, REPLACES "compare the engine version beside the fingerprint": the format number of the fingerprint goes up when planner outputs change, pinned with a hash over fixed cases (history kept, lines never edited). Another number means "not comparable" in both directions, never "inputs changed"; a retried run is planned again, no Task twice. 405m says it as one line per pass with a count; findings from the rows themselves stay per right.
- 2026-12-23 rules 405i/405t: AGREE at aaaeea7b10; script id lines AGREE at 309a554240; #4510 (Pester suites in CI) no objection. RULED: scripts name people and teams added to a profile or role by id; a unit and its default team may be named. 405n: a run whose execution began is finished on its own plan and says so (#4382); only a run that has not begun is planned again.
- 2026-12-23 IP: suites on f5f37046ba and on the four merges accepted (time-out classes pass alone). ProvisionProjectIdempotencyTests: fixed by uac-r2 in a PR of its own; until it is on master that one class may be rerun alone, also for the decisive run.
- 2026-12-23 word-add-in 166 step 2: fix head a390ca3ebc, diff read, no objection; pass 2 queued on it.
- 2026-12-23 onboarding #4507 pass 1 (6eec8fe881): AGREE; small commit before pass 2 (literal container tests, refuse a reference with id and keys, texts, guard). Conditions for 4e before any table opens: parents in an earlier chunk or refused; level and stamps from one read; every filing Update conditional on the row version; a loaded email document without a communication is refused, own code, until a shape is agreed. 166 step 2 pass 2 started.
- 2026-12-23 onboarding #4507 at 31c13d83bc: pass 1 points covered, diff read; one refusal text to correct (email documents cannot be loaded yet), then pass 2.
- 2026-12-23 rules 405f complete at a5cb698060. 405n: planner number kept beside the fingerprint, agreed in principle; the format of the inputs keeps its own number; begun run with changed inputs stays under #4382 (looked at in pass 1).
- 2026-12-23 onboarding #4507 at e0e7b00e7d: read, accepted (email document rule runs before row 1); pass 2 queued on it.
- 2026-12-23 IP scope, office zone and lease: AGREE at f5f37046ba (one Opus pass); small follow-up commit (three tests, the "restored" log flag, texts). Known limit: two creates of different periods when a transaction hangs over two minutes. SWITCH-ON rows: the daily check shows a right with two open periods; field security on the zone column (DEF-40); `lease_lost` in the engine check's start-again mapping. #4507 pass 2 started.
- 2026-12-23 rules 405b part 2 pushed at bba0a9099e, first in the queue. Rulings: the deleted-source text says "deleted or removed"; a close that already stands with another date is not shown as "Not closed" and has no Retry; a timed-out write says "could not confirm", with a test that a repeat raises the completion once. 405k `two_open_periods`: agreed, also shown with planning off.
- 2026-12-23 #4511 opened (container-record test: passed in 65 s in a full run on a busy PC). Five other tests hit the 100 s client default in that run, pass alone; filed as an issue.
- 2026-12-23 rules 405h slice 1 complete at 4efadb75a9 (ArchTests 3,930/0, 45,052,150 bytes). 405k `two_open_periods` is said for closed rights too; d5108920de, diff to read when its ArchTests are through.
- 2026-12-23 IP scope, zone and lease: AGREE at bce6068888 (follow-up commit read). Full suites on the final head.
- 2026-12-23 rules #4513 (405h slice 1 and the script id lines, onto master): AGREE at 353b617e96, all six patches identical to the agreed ones. uac-r2 runs the dry run as part of the live step; run sheet comes after the merge.
- 2026-12-23 word-add-in 166 step 2 at a390ca3ebc: suites, ArchTests and size accepted (two load time-outs, pass alone). A test that the job itself lists a changed document comes with the next head (the accepted limit rests on it). Pass 2 still running.
- 2026-12-23 405h live step: run sheet read (shared notes folder), accepted; order dry run, apply, apply again, verify (exit 1 with one line is right). The 405 branch gets master only through the one IP merge; t405h and script-id branches are not landed there separately.
- 2026-12-23 rules 405k: AGREE at d5108920de (`two_open_periods` added). CONDITION for 405l and SWITCH-ON row: the daily check compares per series (right plus design item), so two designs in different periods are never reported; rows with a design item are never dropped in silence.
- 2026-12-23 onboarding #4507 pass 2 (e0e7b00e7d): CHANGES, two small findings in the email document rule (all email source types and the attachment relationship are marks; a named communication or parent document says "leave the document out", never "omit"). RULED: a .msg/.eml file with no email column is an ordinary document if a manual upload gives the same result. 4e conditions: a second load never moves back a record a person has moved; id plus key refused on every owner or access lookup. Rules 405b part 2 pass 1 started.
- 2026-12-23 word-add-in 166 step 2 pass 2 (a390ca3ebc): results equal, one fix asked (withheld or refused rows must not count as faults for the bound), small tests and comments; I read that diff, full suites on the new head. Rules 405b part 2 pass 2 started beside pass 1.
- 2026-12-23 onboarding #4507: AGREE at 0e7586cd33 once full suites, ArchTests and size are in. Email document shape has priority (document type Email is refused by a load). Checked: no server code treats .msg/.eml uploads differently for access.
- 2026-12-23 word-add-in 166 step 2: AGREE at a6c9f94434 once full suites, ArchTests and size are in; goes into build 98. #4511: CI green, logs read; merge waits for the owner.
- 2026-12-23 build 98 gate, filing route (#4515), word-add-in's expectation for one email with one document, matter to matter, both ordinary: 264 calls and 28.2 s before step 1 (measured); about 244 on 97; about 195 to 205 calls and 18 to 20 s on 98 (estimates). Compare calls first. Conditions: the document is shared with nobody just before each run; same email, same matters, same direction; not the first request after a restart. The test email needs the owner's yes in word-add-in's session.
- 2026-12-23 rules 405b part 2 pass 1 (bba0a9099e): CHANGES. RULED: "paid elsewhere" is recorded only when IP's row says so, an open row stays open for a person; only an unverified claim holder and the record's own refusals are final; the claim row's right is compared with the source Action's. SWITCH-ON rows: 405aa refuses renaming a completion Action while a period is open; the daily check shows a period decided to pay with no open Task (abandon, then pay).
- 2026-12-23 rules 405b part 2 pass 2 (bba0a9099e): same F1 as pass 1, small list sent (final-delivery queue fault, texts, log level, tests); one commit for both, I read the diff. #4515 complete at a6c9f94434 (68,595 passed, the known time-out passes alone; ArchTests 3,636; CI logs read).
- 2026-12-23 housekeeping: removing wtam, wtdep78p and wtdep79 to 93 (clean, commits on origin, only build output ignored) with Remove-WorktreeSafe.ps1, and the scratch copies of finished reviews. Kept: wtdep50 to 77 (their commits are only on this PC), 94 to 97.
- 2026-12-23 rules 405n part 1 (b673e8e57a), both passes started. RULED: a neighbouring period with an outcome this build does not know ends the run with its own code, no retry, shown to a person; a failed read is still retried. The planner hashes must be green on Linux CI before part 2 lands.
- 2026-12-23 onboarding #4507 at 017471878f: one gap in the advice text path (a private reference bound by alternate key must count as private, in `IsPrivate` itself); AGREE after that diff. Suites at 0e7586cd33 accepted.
- 2026-12-23 rules 405b part 2: AGREE at e8577eea95. When 405c merges, one `StillOwed` stays and W3 Unavailable on a final delivery becomes StillOwed. SWITCH-ON row: the daily check shows a period IP has recorded and the engine has no completion Action for.
- 2026-12-23 rules 405n part 1, pass 1: CHANGES (b673e8e57a). RULED: (1) the renewal inputs count every fact a cycle rule of any committed release reads; a planned rule that reads an uncounted fact ends with its own code, no retry. (2) While `Rules:IpRenewals:Enabled` is off, the inputs comparison never withholds or delays a Task (review item only); Task guard and lease stay on. Interactive commit with a renewal part: refused up front before that route is wired.
- 2026-12-23 rules 405k stays agreed at d5108920de; the counted-facts fix comes once, in the 405n commit, with a test of 405k's comparison. 405l does not land before 405n. Switch-on row 41 added.
- 2026-12-23 onboarding #4507: AGREE at 30c41a42a0 (CI logs on that head, then the owner go in their session).
- 2026-12-23 rules 405n part 1, pass 2: CHANGES (tests and notes only). Before `RightSource` is wired: a commit with a renewal part is refused before a run is recorded, or evaluated with background facts.
- 2026-12-23 merged on the owner go in the rules session (checked): #4510 (8e7a438f5c), #4513 (38f39b3e4f), 405b both parts on the IP branch (838ad402c7, code equals e8577eea95). #4499 (dev option of the deploy workflow) is on master too.
- 2026-12-23 405h slice 1: my dry run on DEV from 38f39b3e4f is as the run sheet says (created 3, changed 0, skipped 25). The live step waits for the owner go here.
- 2026-12-23 OWNER (relayed by the rules session, design only): "Need warning with details; if user is legitimately deleting then do not want to prevent ; of deleted action then should be able to automatically delete it's tasks without user having to search for them". A later Action no longer refuses the delete. Whether later Actions go too: NOT built until rules confirms. My shape: one transaction when it fits, else one per whole Action from the last period back, all rights asked first; a stored "deleted by a person" mark so no job recreates it; the lease per right; the warning says first that automatic deadlines for the right stop.
- 2026-12-23 #4480 (reminders, off) merged a1ffd8ee46: build 98. Owner chose the separate rules-engine job for 414 to 416.
- 2026-12-23 OWNER in this session: "Yes merge #4511 and deploy build 97 and add new events column". #4511 merged dd3849aa92 at abc4d6492f. Build 97 deploy started.
- 2026-12-23 rules 414 to 416 re-plan (#4517, a395e0918e): SHAPE AGREED with conditions; the owner approves job, identity, store and write cap. Job reads and evaluates, BFF writes. One read-only identity (named tables and columns); own storage account; secure asked before writing and again at reading; per-reader check by a paged query as the user; no counts through progress or hashes; restricted families shown to their own people; approval bound to the file hash; inputs compared again at apply (405n's guard, claims and lease); approver's right at night without a token must be named, no answer is no; #4471 sets the usable write cap. 414a may start (one pass), 414b build only, 414c/e, 415, 416 two passes each after the owner's yes.
- 2026-12-23 IP, owner answers relayed (design only): the order of 405k and 405g is ours, both in this project; IP users and IP administrators may close a right; the last-changed-by field before customer go-live; the lapsed fee at a reinstatement is a Task where still owed and never holds it back. RULED: 064c-4 may go live after 405k with G1 and G2, before 405g; 405g is live before project close and before a customer gets automatic renewals. Fee Task: Write on the right is enough, key outside the period keys, closed through the closing route (the closure record survives a deleted Task). Two passes stand for the reinstatement route. The role change for closing comes to me (one pass), then the owner go here.
- 2026-12-23 rules #4517: AGREE at 90b50925d5 with one change: the approver at night is judged by the three conditions of 2026-12-11 (eligible user, the right on the record, no No Access decision), reusing `RunOnBehalfOfResolver` / `NotificationRecipientAccess`; the No Access question also before a restricted family's file is shown or approved. 414a may start.
- 2026-12-23 IP last-changed-by shape: AGREE to build slice 1 (one pass). An automatic change clears the name in the same write, only when a watched column really changes. Reading rule for the audit written down and checked live (an audit row lists changed columns only). No screen shows the name before the key-field slice; no external route returns it. Closing role: stage and closed reason secured first, then the roles, each on the owner go here.
- 2026-12-23 IP fee Task: the engine reads the answer from the record IP wrote; the raise carries that record's id; an unreadable record is retried, an untrusted one is final and shown; planning goes on.
- 2026-12-23 OWNER (relayed by the rules session, design only), later Actions at a delete: "Keep and list/warn OR make those optional to delete (delete all | deleted only tasks) ; the associated delete should always require confirmation". Shape: choice 1 (preselected) this Action and its Tasks, later ones stay and go on working; choice 2 all. CHANGES my earlier rule: the rights are checked as the person, the transaction runs as the application (it writes the trusted mark and clears links). The mark holds person, time, deleted id, right, period, released rows; an engine row without a source counts only when a trusted mark names it. The confirmation is bound to the list shown. Assistant and external route neither choose nor confirm. Two passes.
- 2026-12-23 IP closing role change (DEF-42): AGREE at dff67a1645, own read. Before the live step: the script refuses the grant while stage or closed reason is not secured, and the 1.4.0.2 release keeps the same order in a customer environment. Live: DEF-40 first, then the roles, each on the owner go here.
- 2026-12-23 OWNER in this session, who may delete records: "Delete should come with the permissions assigned to user". The Delete right in a person's roles decides, no separate list; screens offer Delete only to holders, the server checks it. No role is changed by this.
- 2026-12-23 OWNER in this session, merging, for all project sessions: "Yes merge without asking unless there is a blocking test that must be resolved with the merge ; we don't want to hold up merge but we also do not want to defer or bury a broken test that must be fixed (versus a broken test that is broken because it's no longer relevant, which those tests should be deleted so we don't not have orphaned tests)". Applied: checks green, test logs read, uac-r2 AGREE at the head where access is touched; relevant failing test fixed in the same merge, irrelevant one deleted with a reason; load time-out only when the class passes alone. Deploys and live changes keep their own go.
- 2026-12-23 delete an Action, engine side agreed: a kept row (later Action, or a person's row whose only parent goes) is FILED AGAIN in the same transaction under what the deleted Action was filed under, never left without a parent; the server derives and compares owner, level and container first. Mark = its own kind of run row, survives every clean-up, one engine read with found / not found / can't tell. Known limit: recalculation and undo no longer cover a kept Action, named in the warning. The route is mine, after 405c and 405n.
- 2026-12-23 rules 412: #4473 is an issue without code; its passes come when a head exists. Read or Write for snoozing one's own reminder waits for the owner in their session.
- 2026-12-23 build 97 edd015abb0 LIVE on dev since 13:13:26Z (go in this session). Event column step (405h slice 1) started after it.
- 2026-12-23 merged for build 98: intake #4463 (f3f8a2ed35, agreed head 5d6fabbd80) and #4450 (03cb7fefc6).
- 2026-12-23 405h slice 1 LIVE on DEV from 38f39b3e4f on the owner go here: created 3, second run 0, verify as the run sheet says (start of sealing not recorded, a later request).
- 2026-12-23 IP closing role, order guard: AGREE at 06f775b04f (read only). Live order unchanged: DEF-40, then roles, each on the owner's go here.
- 2026-12-23 intake #4439: agreed to close; a later PR for an external consumer needs its own two passes.
- 2026-12-23 provisioning #4519: points 2 and 3 agreed as built (evidence names both slots, and says when an explicit false was replaced); one pass running at ee02173398.
- 2026-12-23 ebilling rate card role step: dry run from edd015abb0 shows exactly the three expected Creates; owner asked; apply = the same command without -WhatIf, after the gate of build 97, then -Verify.
- 2026-12-23 rules 405c merge: AGREE at 5fa54496b1 (compared with a clean merge of 838ad402c7 and 4a5ded5736; recorded answers: none lost or changed). Lands on the IP branch when their full runs are clean.
- 2026-12-23 405c merge: the AGREE carries over to a landed head that differs from 5fa54496b1 only under projects/spaarke-ip-module-r1/ (the fact contract file excepted: diff first).
- 2026-12-23 intake #4478 shape agreed (points 1 to 5): narrowed record built from what is kept, app-read or evidence prefill withheld, one rule on every way out, no refusal of the caller; one PR, two passes.
- 2026-12-23 rules 405n part 1: AGREE at 20b3557fe7 (fix diff read; full ArchTests and size to come). Lands after 405c, merge compared again. Precondition of part 2: an interactive commit with a renewal part is refused before a run is recorded; planner hashes green on Linux.
- 2026-12-23 build 97 edd015abb0 GATE PASSED: no 5xx, exceptions or failed dependencies; Dataverse p95 124 ms (138 at 96); the renewal switch is absent.
- 2026-12-23 intake #4478 rulings A to E sent: currency options and budget action kept, currency default empty, refused edits replaced by one constant line, commit answer keeps ids only of records written as the caller, 409 names nobody. The three related reads were checked: no issue needed, the record family keeps status label and modified-on.
- 2026-12-23 ebilling #4506 at 15fdecd24c: CHANGES (F1 a card stays out of reach until its import is complete, cleanup conditional; F2 only conflicts that include the card; tests). Fix diff mine; one scoped pass if the import's order of writes changes.
- 2026-12-23 messaging #4501 at deca377cb1 (local commit): approach agreed; the participant reconcile must cover the file rows too, in the same PR; then one pass at the pushed head.
- 2026-12-23 rules #4521 (solution source of 405h slice 1): AGREE at a28aad46dc. Customer order: application user in the engine writers profile before a build that writes the seal. The access-marker difference between DEV and the source is deliberate (task 191f).
- 2026-12-23 provisioning #4519 (H9b) at ee02173398: one Opus pass done, CHANGES (evidence keeps the first slot state; tests that pin the reader checks; the owed command complete; text). The guard should also cover the name constants. Only the fix diff is checked again.
- 2026-12-23 owner, in this session: "1. Yes add the permissions 2. Yes those pr merges should be pushed". (1) DONE on DEV: the three rate card creates on the billing administrator role (dry run repeated: exactly 3; apply exit 0, changed 3; -Verify PASS, exit 0). (2) read as #4500 and #4518; words relayed verbatim to the autonomy session, which merges its own.
- 2026-12-23 rules #4523 (408b B1) at 8d047252f8: in review, one Opus pass here (their two Opus passes are done). Rulings: the two readers, the sibling left open and the own 503 code are agreed; the noted limit is accepted for B1, and 405h comes before the renewals switch; voiding Tasks after a re-filed Action is a separate task (shape first) and a switch-on condition, it does not block B1.
- 2026-12-23 provisioning #4519: AGREE at 185f537e42 (fix diff read; ArchTests and unit jobs were still running in CI, their logs decide).
- 2026-12-23 messaging #4501: gap closed locally at 4ac97f8781 (file rows covered by the participant reconcile); one pass when the pushed head comes.
- 2026-12-23 rules #4525 (#4473 reminder routes) at ad45e409ee: one Opus pass running (theirs is the other). Agreed subject to it: a slot role on an assigned Task is refused, the two guard entries, any reader may snooze for themselves. #4523 now at ad7b695975 (note and one test title since the reviewed head); AGREE names the head after 405c lands.
- 2026-12-23: #4500 (test rule) and #4518 (unit-test verdict in Router) are on master (e36ae2fda5), #4521 too (03708304b9). Project sessions told. For a PR with a verdict from the new workflow, read the verdict; "no verdict" is not a pass. Older CI runs: read the job logs.
- 2026-12-23 rules 405c landed on the IP branch: f61650477c equals the clean merge and differs from the agreed 5fa54496b1 only in four IP project notes: the AGREE carries. Two first-run failures explained (a load time-out, class passes alone; line endings, fixed by 405k).
- 2026-12-23 word-add-in #4515 merged at the agreed a6c9f94434 (merge 27419ebfea). For build 98.
- 2026-12-23 rules 405k merge: AGREE at 57fb0ffe1e (code equals a clean merge of d5108920de and f61650477c; one task file resolved to the agreed text), subject to ArchTests, size and the full suites.
- 2026-12-23 IP closing role: AGREE moves to 5c504d5232 (one notes line since 06f775b04f). Live order unchanged.
- 2026-12-23 IP last changed by, slice 1, at ff27cade44: one pass queued. Agreed subject to it: unknown caller 500 on the base-date route; the server's own person lookup outside the AppendTo check; "really changes" on the caller's read, with a guard that fails when one of those columns becomes secured. Column and audit step on DEV: owner's go here.
- 2026-12-23 rules #4523 (408b B1), Opus pass on 8d047252f8: server side agreed; one client fix (bulk retry keeps an unconfirmed row) and two tests, then AGREE at the head with 405c. DEPLOY CONDITION: no BFF build carries B1 without 405n's guard against a second Task for the same renewal period, tested with the renewals switch off.
- 2026-12-23 IP last changed by, slice 1: the Opus pass on ff27cade44 is running.
- 2026-12-23 rules 405i/405t merge: AGREE at bd93282b88 (three files differ from a clean merge, RuleMatcher.cs read as resolved), subject to ArchTests, size and the full suites; one comment to correct. Lands after 405k.
- 2026-12-23 rules 405f merge: AGREE at 820c620fc5 (one comment differs from a clean merge); 405i/405t AGREE moves to ffd88405dc (comment only). If 405k, 405i and 405f land together, one complete run on 820c620fc5 covers all three.
- 2026-12-23 deploy condition for 408b B1 made exact: 405n part 1 landed, with a test over close, completion and evaluation (renewals switch off, no second Task for any member). Part 2 is not needed. Old renewal Tasks without the stamp: a check on the switch-on list.
- 2026-12-23 rules 405n part 1: ArchTests 4,008 of 4,008 and size 45.21 MB reported clean at 20b3557fe7's tree; its merge comes last (about 19 files with conflicts), compared again.
- 2026-12-23 rules #4525 (reminder routes) at ad45e409ee: CHANGES sent. F1 an override to the external role is accepted but never told; F2 taking back a suppression can be refused; F3 two rules without a test. No access finding. The fix diff comes, then AGREE.
- 2026-12-23 rules 405n part 1: AGREE moves to 483f17c855 (one test added). Before the first BFF build with 408b B1: also the case through the real close route, brought by whichever of 405n and #4523 lands second.
- 2026-12-23 rules 405n part 1: AGREE moves to 4a787d0e35 (second test, all three members). 405k, 405i/405t and 405f land together on one complete run at 820c620fc5.
- 2026-12-23 rules #4525: AGREE at 528f621c4e (fix diff read; equals a clean merge with master 27419ebfea). They merge when CI is finished and clean; build 98.
- 2026-12-23 provisioning #4519 (H9b) merged: 4f5ee86141. Nothing deployed; control plane and ACME steps wait for the owner.
- 2026-12-23 ebilling #4506: AGREE at 2ebfab18fc. The import links the card to its version last; my scoped pass found nothing open; the field permission it needs was read on DEV and is in place. Build 98; the Procedures page after it, on the owner's go.
- 2026-12-23 rules joint landing (405k, 405i/405t, 405f): AGREE carries to 4740e7a55a (clean merge with IP's closing role as agreed at 5c504d5232); one complete run on that head.
- 2026-12-23 onboarding #4507 merged: 3ed811071d (equals a clean merge of the agreed head). Build 98. Next from them: the 4d-4 design before building.
- 2026-12-23 ai-consolidation #4341 on build 97: three chat messages, all 200, no FR-10 and no FormatException, tool discovery failed 0 (read-only log check; reported to them).
- 2026-12-23 rules #4523 at ed61ce8528: compared, nothing left to change; AGREE counts once their complete ArchTests on that head show no failure.
- 2026-12-23 IP last changed by, slice 1, at ff27cade44: CHANGES sent (F1 four lookups without auditing, also off on DEV; F2 and F3 test gaps; one unit case; audit step for the new column). Only the fix diff is read next.
- 2026-12-23 word-add-in timing on build 97: filing change 22.4/19.2/19.8 s, 239/238/238 calls; new email save 16.5 s, 64 calls. Compare after build 98. One refused share write, finished by the share job: #4530 (log Dataverse's error), mine.
- 2026-12-23 draft design "Delete is offered only to people who may delete" written: `delete-offered-to-holders-design.md`. Next: the read-only check on dev of the request form for row rights.
- 2026-12-23 contracts-r2 #4397: AGREE stands at 5a3cf7733d (docs only since 7b8aa47543; one conflict, resolved right). Dev builds are cut from this branch merged with master until it is on master: build 98 must hold it either way.
- 2026-12-23 ebilling checklist AT passed on DEV, build 97; two TEST AT Procedures stay, assigned to nothing. Asked whether the temporary DEV test role is still needed; removal needs the owner's go.
- 2026-12-23 contracts-r2 #4397: the earlier merge d41f9f777f checked as well (it was in the agreed head); role files differ from master only by the four agent profile Read entries at Basic. AGREE stands at 5a3cf7733d.
- 2026-12-23 ebilling: the temporary DEV test role stays until import, publish and delete of rates are checked on the new Procedures page (after build 98 and the page deploy).
- 2026-12-23 messaging #4501 at 01ef302b72 (base 27419ebfea): one Opus pass started; result to local_200a8a1d.
- 2026-12-23 IP last changed by, slice 1: AGREE at 938fbb05d3 (fix diff read; Set-LookupAudit checked: order, dry run, read-back). Comment names the wrong precedent file, to correct. Limit: whole-column update after the required level is set; the final check reports it. Landing needs complete local runs. Live step on DEV: owner go here, full dry run output first, before a BFF build with this change.
- 2026-12-23 rules #4523 (408b B1): AGREE counts at ed61ce8528 (complete ArchTests 3,995/0 reported; base c588acd667 adds a note only). Client lint is red from 13 errors in IP files already on the base; sent to the IP session. Deploy condition unchanged.
- 2026-12-23 rules #4535 (414a, one rule index) at ec9c35c483 (base 4d712c2711): one Opus pass started; result to local_40bb426b.
- 2026-12-23 intake #4534 (#4478), rulings: a faulted caller lookup on refusedEdits answers 503 (external or unresolved: the fixed line), asked only for kinds that can have refused edits. RELEASE ORDER: the pages that bundle the Decision wizard are deployed before any BFF build with #4534; they ask me before merging (preferred: after the build 98 commit is fixed). Limits accepted: privileged flag on a faulted lookup (as D-212), lookup after the writes if the full outcome is stored, the count of withheld references. Two passes at the final head.
- 2026-12-23 rules #4523 (408b B1) LANDED on the IP branch, 307d38130c (compared: only two IP notes files differ from ed61ce8528). The joint landing 4740e7a55a and 405n now take it in; 405n brings the real close route test.
- 2026-12-23 rules joint landing: AGREE moves to 9ecd3e7697 (merge 62b64a6fc0 takes 408b B1 in; one test helper resolution read), once the complete run on that head is clean. Then IP renewal slices, then 405n part 1.
- 2026-12-23 onboarding: raise in the bulk writer (255e818f16, not on master) AGREED on a scoped read; covered again by the two passes of 4e. Order 4e, then 4d-4. No table opens for a real load until both are in, unless the 4e design shows the Secure-source rule cannot apply to it; until then a row with a Secure source is refused with its own code.
- 2026-12-23 messaging #4501 at 01ef302b72: CHANGES (F1 a deferred visibility answer is neither retried nor logged as an Error; F2 five groups of missing tests; F3 disconnect test for two steps). Access design holds. Limits accepted; the reply case is to be filed. Next I read the fix diff only.
- 2026-12-23 Scriban audit fix MERGED (#4536, 07ca92cafb; test package only): open PRs take master in. Intake #4534 pages before the BFF: `sprk_spaarkeai` (deploys itself on merge) and `sprk_recorddecisions` (manual, owner go here); list confirmed at the final head; merge after the build 98 commit is fixed, they ask first.
- 2026-12-23 rules #4535 at ec9c35c483: plans and timelines identical (about 102,000 comparisons, 0 differences); CHANGES for three missing tests only (later cycle periods with derivations; recorded Actions project only cycle rules; open blocks on the recalculation path). Then the test diff and the master merge are read; they merge on the owner yes given in their session.
- 2026-12-23 #4530: PR #4540 (41f51ade23, worktree C:/wt4530): a refused share write logs the error code (code only, no message). 110 local tests pass; I merge when CI is finished and clean (Router verdict pass). Duplicate write question stays open in the issue until a real code is seen.
- 2026-12-23 rules joint landing at 9ecd3e7697: complete run had two failures outside its files (container timeout test, fixed on master by #4511; IP office number rung test, #4527). RULED: lands if the rerun of the `rest` part is clean or fails only in these two and they pass alone.
- 2026-12-23 rules #4535 (414a): AGREE at 976cd36609 (three tests read, merge with 07ca92cafb equals a clean one). They merge when CI is clean; then the build 98 list.
- 2026-12-23 rules joint landing DONE on the IP branch: 09f5948f53 (405k, 405i/405t, 405f; tree equals agreed 9ecd3e7697; rerun had only the known container timeout, alone 55/55). Next there: IP renewal slices, then 405n part 1; deploy hold stays.
- 2026-12-23 intake #4534 at 4074d4a6ab: one Opus pass started (their own independent review counts as the other if a separate Opus agent did it; asked). Merge after the build 98 commit is fixed; then pages, then a BFF build.
- 2026-12-23 messaging #4501: AGREE on the fix at fd232c9c19 (diff read). Next: master merge as its own commit, full suites and ArchTests there; I compare the merge; then a PR with green CI.
- 2026-12-23 intake #4534: their own review at 51366c8a21 was a separate Opus agent, so it counts; my running pass is the second and the only independent look at the four later commits.
- 2026-12-23 #4540 MERGED (7b0c8f9add): refused share writes log the error code. Build 98 list. #4530 stays open for the duplicate write question.
- 2026-12-23 contracts-r2 #4397: AGREE moved to c74cfd9167 (diff from 5a3cf7733d read: the two agent profile tables added to the provisioning never list, as in the config; seed count 12). Merge on the owner go in their session, with clean CI and Router "pass".
- 2026-12-23 IP renewal landing: AGREE at 34f916883f (all agreed heads in it; every merge equals the automatic one apart from the named hand resolutions, all read; the three fit commits read; golden file compared by content: only `sprk_keychangebyid` and its one reason added). Runs: ArchTests 4,012 passed; unit 73,167 passed, 6 load time-outs outside IP that pass alone; 44.185 MB. The two earlier deploy conditions (405n part 1, IP live steps) stay. Next: 405n part 1 on it, then the client lint branch.
- 2026-12-23 intake #4534 at 4074d4a6ab: second pass done, CHANGES, tests only: F1 no test pins that a step write alone narrows the answer (DecisionCommitAnswer.cs:62), F2 none pins the base SubjectWriter default Unknown (DecisionActionExecutors.cs:426). Code sound. I read only the fix diff; merge after the build 98 commit is fixed.
- 2026-12-23 rules 405n part 1 landing merge: AGREE at 39c1b77da7 if their complete run is clean (same tree from their base; 18 hand-edited files read; no test lost). 408b B1's own condition is met when it lands. A BFF build with the IP branch still needs IP's live steps, a master merge that I read, and the owner's go; the renewal switch stays off until part 2.
- 2026-12-23 correction to the IP renewal landing (34f916883f): `Spaarke.Rules.Tests` was not in the reported runs and had 8 failures, a stale expectation for `UNKNOWN`; fixed in ca11ed5af7, test only. RULE: a complete run for this branch names every test project with its numbers (BFF unit, integration, Rules.Tests, Rules.Migration, ArchTests).
- 2026-12-23 OWNER DECISION (`docs/procedures/release-coordination.md`, on master as 84842533f0): the release coordinator session is the only one that deploys to dev; it replaces uac-r2 as deploy orchestrator. Handover sent (97 live, 96 rollback, 245 settings, queue, hazards). uac-r2 stays the reviewer for access, roles and BFF authorization; settings, roles and schema steps still need the owner's go.
- 2026-12-23 IP: client lint landed (1adafb455b); their complete runs now include the five `Spaarke.*` test projects.
- 2026-12-23 intake #4534: AGREE at 40b66fbb23 (test diff read). They merge when CI is clean and the coordinator says that the next build commit is fixed. contracts-r2 #4397 conflicts with master: told to merge it in and send the head; a build from master alone would take their feature off dev.
- 2026-12-23 IP: the test projects missing from the 34f916883f report ran at 1adafb455b: Spe.Integration 431 passed, Bff.IntegrationTests 357 passed, the other Spaarke.* projects clean, Rules.Tests 8 failures fixed by ca11ed5af7; `*LiveTests` left out. Order for the IP branch: 405n part 1, live steps on the owner go, master merge read by me, merge to master, then the coordinator deploys.
- 2026-12-23 Relayed by the release coordinator (owner decision there): dev BFF deploys hold until #4397 is on master, then master is deployed; no more branch candidates. #4534 merges when its CI is clean; no BFF build with it before both pages are live. I get the SHA for the access review.
- 2026-12-23 messaging #4501 is PR #4549: AGREE moved to 806e9b3f82 (clean merge of master, notes on top). Two full runs had different load failures outside the branch, each passing alone; the deciding run is CI on this head with Router "pass". They merge, then ask the coordinator for the deploy with the order of surfaces.
- 2026-12-23 contracts-r2 #4397: AGREE moved to d94284fa5d (equals a clean merge of master d58574d0ec; only the INDEX.md markers resolved). Waits for clean CI and the owner go in their session; dev BFF deploys wait for it.
- 2026-12-23 rules #4535 (414a) MERGED b98af7b13f at the agreed head 976cd36609; compared with a clean merge. Build 98 list. 414b started (one pass).
- 2026-12-23 IP field-security script 88ebc12a01 (ip-r1/field-security-script): one Opus pass started (engine, targets 1 and 2, the list of columns left unsecured). RULED, replaces OQ-5 for the Ontology writer: a third, narrow profile in SpaarkeMaster, Read and Update on exactly the four columns of `sprk_ipright`, only member the Ontology writer, no Create unless a code path needs it; the script accepts it for targets 3 and 4 only; provisioning's S24 list and the ontology session agree first; the SpaarkeMaster version comes before the code that expects it. Targets 3 and 4 and the closing-role grant wait. A live go per target through me.
- 2026-12-23 intake #4534 MERGED 28fa3ef6a6 at the agreed head 40b66fbb23. The coordinator deploys both pages next; no BFF build with it before they are live.
- 2026-12-23 rules 405n part 1 LANDED on the IP branch as 56b00c6822 (tree = agreed 39c1b77da7 plus the IP current-task.md). Complete run, all projects named; one load time-out (ProvisionProject container time-out test, 55 of 55 alone; the fixture change on the branch is an optional logger only). 408b-1 condition met. Next: 405h slices 2-4 and 405n part 2, two passes each.
- 2026-12-23 IP reinstatement route shape AGREE to build (two passes). Creator = the Ontology writer only, code `ip-reinstate` writable by this route only, own commit method that only opens. LAPSED to another closed reason: allowed only when no renewal row of the right has pipeline Lapsed; unreadable history refuses. Key = reinstatement record id, newest one plans, no lapse record needed. Unreadable history refuses before writing. A repeat with other answers or another person is a conflict. The refusal does not reach master without the form. Third profile: ontology-r1 agrees (a test ties its columns to the close columns); provisioning-r1 still to answer.
- 2026-12-23 405d answers (rules) AGREED: creator exactly the Ontology writer, one shared trust check; read but not trusted = no reinstatement, nothing planned from it, one lasting review item (changes the fee shape rule 2). LAPSED to another reason is refused with pipeline Lapsed or an Abandoned period past its last payable date (widens the earlier limit). Every ordinary reopen with the latest period Abandoned: message before saving plus a lasting review item. R1 with R2 only with 405d in the same build; the 405d design note comes to me first. Planner hashes green on Linux at 56b00c6822.
- 2026-12-23 405d: "before the lapse" = `sprk_duedate` before `reinstatedOn` of the trusted record, without grace. Conditions: the form sends back the period it showed and the server refuses when its own computation differs; the review item names a way back for an open period counted as lapsed.
- 2026-12-23 Coordinator: `sprk_spaarkeai` and `sprk_recorddecisions` live on dev from 28fa3ef6a6 (#4534), read back. The BFF stays on 97 until #4397 is on master.
- 2026-12-23 IP: Ontology writer IP right profile (no rows, guard) AGREE at 4d66a7eb44, to master on clean CI. Import test on DEV with a throwaway solution wanted (empty profile accepted; rows kept by a later import): IP prepares zip and commands, then I ask the owner. The IP column locks need `IsSecured` 1 in the source before a customer environment uses the IP module; until then every SpaarkeMaster import includes -Verify and, if needed, -Apply.
- 2026-12-23 messaging #4549 MERGED 095fe54491 at the agreed head 806e9b3f82; compared with a clean merge. They send the deploy request to the coordinator. Build 98 list.
- 2026-12-23 rules #4555 (414b, the empty rules job) at 29a534e42f (base 28fa3ef6a6): one Opus pass started; result to local_40bb426b. First deploy only on the owner's yes.
- 2026-12-23 IP import test (throwaway managed solution on DEV): package and script read, hashes noted in the session, read-only Check OK. ASKED the owner; nothing run. On the go: ask the coordinator that no import runs, then Import1, AddRow, Import2, ReadBack, CleanUp, VerifyClean.
- 2026-12-23 rules 405h: a second seal answer "verified, source deleted" AGREED for one pinned reader (completion Action of a renewal period, to plan the next period). One candidate id from the run row, proved by the stored seal; the source must be not-found as the application; 405b checks still run; nothing sealed again; own log code; every remaining refusal gives one lasting review item. In the same head as slices 2-4 (two passes).
- 2026-12-23 rules 405h, second seal answer: condition 2 rests on write protection of `sprk_engineseal`, not on a key. Required in the same head: `IsSecured` 1 and both profile rows in the solution source with a guard, no other profile with Create or Update, every general BFF write refuses the column. The builder still confirms that the run row holds the source id.
- 2026-12-23 rules `sprk_engineseal`: secured in the solution source on master with one writer row, no reader row (AGREED: only the engine reads it). Its guard test comes as a PR of its own to master, head to me; the table of general writes that refuse it comes with the 405h hand-over.
- 2026-12-23 rules #4558 (guard on the seal column lock): AGREE at e7cf1ee03e, read in full. They merge on clean CI.
- 2026-12-23 rules #4555 (414b) at 29a534e42f: CHANGES. Tests must hold the off switch and the exact role set on `customer.json`; the blob role becomes read/write/add without delete, with container soft delete; an image without a registry address must fail the deployment. Eight conditions before the first deploy sent to local_40bb426b. I read the fix diff, no second pass.
- 2026-12-23 IP field-security script 88ebc12a01: pass done, CHANGES (secure step inside the rollback, unmasked read required for IP targets or the BFF stopped, exact columns per target pinned, both Pester suites in CI, missing tests). Columns: also lock `sprk_decisionreason` and `sprk_nextrenewaldate`; `sprk_localfields` if only the application writes it; alternate-key columns cannot be locked; the W3 and engine-only columns get a decision each. New head includes the third profile; I read the diff, no second pass. Raw output never into the repo.
- 2026-12-23 rules #4555 (414b): AGREE at c1db2b1570 (fix diff read; compiled template: off by default, four conditions, six assignments, a role without delete). They merge on clean CI. Before 414c/414e: the BFF compares each result file hash with the completion. First deploy on the owner yes, through me.
- 2026-12-23 provisioning #4559 (S24, third Ontology writer profile, procedure version 19): AGREE at ad6878baa4, merge hold agreed: after the SpaarkeMaster release with the profile (from a master with 55446444c5, #4551 merged) and after #4443/#4470 are deployed. That release waits for the DEV import test.
- 2026-12-23 provisioning #4559: AGREE carries to a32e6cd958 (guide paragraph on rolling back only). Hold unchanged.
- 2026-12-23 rules #4558 MERGED 269ed21b2f at the agreed head (compared with a clean merge). 405h second seal answer: the run row holds no source id, so the one candidate comes from the completion Action own `sprk_fieldprovenance` entry, written in its create: AGREED (one writer, every other writer keeps it, strict read, end-to-end test, live check in the switch-on list).
- 2026-12-23 IP reinstatement R1a (built, 8367c01507, not yet the head for the pass). RULED, one shared trust rule for reinstatement and renewal decision records: created by the Ontology writer on behalf of nobody; last changed by the writer or one of the two BFF application users on behalf of nobody (an owner change by the reconciler is fine); an unresolved identity is retried, not "not trusted". Required with it: a source guard and a live check that no role but System Administrator has Write on `sprk_decisionrecord`, and a guard that the BFF updates only the owner and the core pair. Sign-off for the second chain in IpCloseWriterCallSiteGuardTests. Pass 1 on the final head.
- 2026-12-23 Owner (this session, verbatim): "Yes, run the test". Import test DONE on DEV and removed (VerifyClean CLEAN). Results: a managed import accepts a field-security profile without rows; a managed upgrade REMOVES permission rows that a script added. RULED: in environments that get SpaarkeMaster by managed import, column locks ship in the source (`IsSecured` 1 plus profile rows), order BFF build, then the solution version, then -Verify; the script's -Apply is for DEV and repair. IP, provisioning and the coordinator told.
- 2026-12-23 word-add-in-r1 design 167 (98703e3872; the Outlook save defers rung 5, AI classification, to the post-send job): AGREED on all three points, not built. Conditions sent: trail and version from the same read, one column pinned, signals and rungsFired only, always run the new method after a re-save filing, select by the `ai-classify:` prefix, host cancellation propagates. One Opus pass on the head. Building needs the owner's go in their session.
- 2026-12-23 contracts-r2 #4397: AGREE moved to 47b2ac7756ab08250adc1cc640e02db56f06fa98 (equals the automatic merge of d94284fa5d and master 2a786db259 except the INDEX.md markers; no conflict with dce8147170, documents only). They report the owner's merge go in their session; they merge on clean CI and send the merge commit.
- 2026-12-23 onboarding slice 4e design (99dd85497f): AGREED with conditions, 4e-1 may start. RULED: Release checks the result on rows raised to Restricted (detail by message), until then such a raise goes to the re-file pass, Limited may be raised; the mapped creator is the acting user for every unfiled row, counts per owner team before the approval, no "created by person" loaded; `modifiedby` test plus empty on-behalf; a row a person deleted is not created again by a re-run; the route may answer while Staged, for counting only; `Unchanged` becomes `Refused`; answers reused within one writer call, one minute at most. Passes: 4e-1 one, 4e-2 two, writer to master two.
- 2026-12-23 provisioning: on ACME the only script-only column security is the #4228 set. RULED: #4228 ships locks, reader rows and the writers profile with its rows in one release, best before ACME's next import; compare the profile ids first; one access pass by me. Until then re-apply after an import on the owner's go. #4559: the import-test part of condition 1 is met.
- 2026-12-23 AI platform model text merged (#4560, dce8147170), no access change. A durable workflow host is a draft only; its access and identity parts come to me before any build.
- 2026-12-23 ebilling #4562 (Name and Owner disabled on the Procedure and Procedure Version forms, button to the Procedures page): AGREE at 18dce51fcf39c333bdf584628848c2a99237b8cc, one read, no pass. A form lock is not protection; the roles are. They merge on clean CI; dev through the coordinator, then check the three Assign hides.
- 2026-12-23 provisioning: the writers profile has the same fixed id on DEV and ACME, so #4228 should not create a second one (not tested; `-Verify` checks the members after the import). #4228 is not started; its timing is part of the owner's open choice of the next ACME step.
- 2026-12-23 IP field-security script: AGREE at c2b8f89fab1968befad558c4cc040e7e4d89f3cf (I read the fix diff; the four Pester suites 154, 15, 24 and 25 pass on an export; ArchTests not run by me). Before landing: the complete run and the CI job result. RULED: `-Revert` removes the Ontology profile's rows once the column reads as not secured; `-OntologyWriterApplicationId` only for targets 3 and 4; `sprk_decisionreason` and `sprk_nextrenewaldate` in target 1; the six other engine columns of the renewal row may follow, but are applied before `Rules:IpRenewals:Enabled` goes on anywhere and ship in the source before customer use; `sprk_localfields` waits for a code change (shape to me first); `sprk_regardingipfamily` with the parent links. Each target on DEV: dry run, counts to me, then the owner's go here.
- 2026-12-23 ebilling #4562 MERGED 0f9153cd897254d7253be8598f3e05ba44440178, same tree as a clean merge of the agreed head. #4567 (Rule Review shows the Procedure's own "Applies to", display only, one read as the signed-in user): AGREE at 0ce77b5292232c511e9c69b09ccd63d4210ae5ff, source read by me, tests not run. They merge on clean CI and send the merge commit.
- 2026-12-23 ebilling #4567 MERGED 1d7c008fdf23980a0c3b759240c9327139d16937, same tree as a clean merge of the agreed head.
- 2026-12-23 mcp-r3 #4566 at 2ae95ce0c3, create/commit/files half: no access defect (one Opus pass, by reading). F1 to fix: file names (safe name, duplicates) are checked at staging, not only at save. Asked: whether the MCP SDK awaits running handlers after a disconnect; one comment fix. The update/save half and the proposal cache are still in review; no AGREE yet. Their waiting change (AI off, lock owner, commit tool pinned by name) comes in the same new head.
- 2026-12-23 ebilling #4570 (button shows on read-only forms; platform New hidden on `sprk_procedure`; `-Verify` checks both): AGREE at e020745083c9b0bd9683e58401cb830344414116, one read, its 17 Pester tests pass on an export. Display only. They merge on clean CI and send the merge commit; dev through the coordinator, then the browser checks (button, New gone, the three Assign hides).
- 2026-12-23 ebilling #4570: AGREE moves to 47ac1437cbbf378a6be0736bdd022a598217a41c (one test file changed, read by me). Provisioning #4559 head is a6028b035b after a master merge (reported, not compared); compare it at the final head.
- 2026-12-23 word-add-in-r1 #4569 (task 167, built from the agreed design): AGREE at 6c011c819380879646363dd6b1d9da977a2d9eba. Source diff read by me against the five conditions, all met; their Opus review counts as the pass; no tests run by me. `UpdateIfRowVersionMatchesAsync` and the one `ExternalDocumentNarrowingGuardTests` entry accepted. They merge after the remaining local runs and clean CI, and send the merge commit.
- 2026-12-23 IP field-security script LANDED on the IP branch, merge 86a826a781 (same tree as a clean merge of c2b8f89fab); complete run accepted; the two suites pass in the CI job. Test change 4e22e42464 (Apply-DoLanePolicies) AGREED. I run the DEV dry runs from this session. Owner question open: a read-only dry run on DEV of IpRenewalInstruction and IpRenewalRow, script at 4b33f2ddfe.
- 2026-12-23 mcp-r3 #4566: their fixes for the create half are in local commit 04685f186d, not pushed; the SDK awaits running handlers (read in its source by them, accepted, re-check on an SDK upgrade).
- 2026-12-23 mcp-r3 #4566 at 2ae95ce0c3: CHANGES (two Opus passes done). REQUIRED: the after-write steps that work from the row's current state run also when a save's outcome is unknown; the draft tool decides Read again for an update proposal. RULED: the proposal cache of up to 4 hours (tenant + oid + draft id) is ACCEPTED with that Read check. The port into `RecordUpdateService` is equivalent; the policy keys are right. Next: one new head with their waiting change; I check only the diff from 2ae95ce0c3; the complete run names every test project; merge after #4397.
- 2026-12-23 field-mapping #4572 (`TodoSourceAccessFilter` uses the shared caller-Read decision, last item of #2137): AGREE at a7228cf04bbe3fc1e9161d21f030e47f7f1446a6, diff and both files read by me, no tests run; their independent review is the second look. They merge when it, CI and the size check are clean. #4568 merged 1e60f7f28e, reported as no access change.
- 2026-12-23 ebilling #4570 MERGED febf5ce7b1001bebd682029efc4e08f57f81ad01, same tree as a clean merge of the agreed head. Browser checks on dev follow from them.
- 2026-12-23 field-mapping #4572: AGREE moves to 892bee077df06be9bacce2506fe2459f4e5a2810 (a comment, a doc line and one test). A later PR may do the same for `RecordFamilyEndpoints.cs`; its head comes to me.
- 2026-12-23 ebilling #4573 (Rule Review takes controls away when a Procedure has no Draft version; no Publish on a Procedure's set): AGREE at 3a889d9a55545e689941753656844c30bd823dc4, source read by me, no tests run; the server makes both refusals itself. They merge on clean CI and send the merge commit.
- 2026-12-23 word-add-in #4569 MERGED d963bf9500a55d2647eef606d331544b11a451c0, same tree as a clean merge of the agreed head.
- 2026-12-23 rules 405h, second seal answer "verified, source deleted": RULED, two more callers may use it, to compare rights only: the closure's right check and the renewal completion intake's. Their six conditions plus mine: the shared methods (`ConfirmedRightOfAsync`, `ActionRightOfAsync`) are not widened, the missed-Task path is a must-not-call control; the Task's own sealed right is always the one used; only the completion Action of a renewal period; no cached answer; order and answers of the closure unchanged; one test through the whole chain over two periods; a restored source verifies normally or is refused. Undo stays refused (known limit, plain message). Part of the head for the two passes.
- 2026-12-23 ebilling #4573 MERGED 7252a4c725f8b4a485e0b63415730ec5a016ea42, same tree as a clean merge of the agreed head.
- 2026-12-23 field-mapping #4575 (read-only role check after every solution import, #2612) at 190d99c64f0e799e9ce56248b028cdf5f69aceba: CHANGES, one fix: the sign-in must be shown to hold System Administrator, else exit 2. 6/6 Pester on an export. New head: the difference only.
- 2026-12-23 onboarding 4e-1 (#4577, 81890db8e243b3812b1b62e6531e705479e0a31e, base 668569bc6b): one Opus pass started; complete run accepted. Five stated differences from the design to rule on with the result (local_88c89de6).
- 2026-12-23 field-mapping #4575: AGREE at d979d4ae346a9fa97944781e4022bee90340571d (difference read). They merge on clean CI and send the merge commit.
- 2026-12-23 field-mapping #4572 MERGED d10f535eb74c6cac79de0ad8f5ef926d3bb9a208, same tree as a clean merge of the agreed head.
- 2026-12-23 field-mapping #4578 (`RecordFamilyEndpoints` uses the shared caller-Read decision): AGREE at 5503a55ca9652b5cc8146335ccade673de4e9668, difference read, no tests run by me. They merge on clean CI and send the merge commit.
- 2026-12-23 contracts-r2 #4397: AGREE at 47b2ac7756 holds without a new head for the combination with master d10f535eb7 (clean merge tree 9c89f06521; no product file changed on both sides) if ArchTests, the whole BFF unit project, Bff.IntegrationTests and provisioning are clean on it. A later server, role or ArchTests change on master comes to me first; #4578 is known (rerun ArchTests).
- 2026-12-23 onboarding 4e-1 (#4577, 81890db8e2): the one Opus pass done, CHANGES: a project with a regarding pair gets the Secure decision before the re-file answer; two tests, the stored thread refused as undecided, the reference's table compared. Differences 1, 2, 4, 5 agreed, 3 with the fix. New head: the difference only, by me.
- 2026-12-23 mcp-r3 #4566: AGREE at 34eea589221b11daa4f7adeca8a112fee6906d7a (difference from 2ae95ce0c3 read; both required fixes in; complete run accepted). It conflicts with #4397 in `McpToolAuthorization.cs` and `RouteAuthorizationGuardTests.Mcp.cs`: after #4397 is on master, one more head with both sides' entries kept; I check only the conflict resolution.
- 2026-12-23 field-mapping #4575 MERGED 9ec0d094eb27cc7f3612d1b3bbc933cfa91675af, same tree as a clean merge of the agreed head. #4578 waits for a new head on top of #4397.
- 2026-12-23 contracts-r2 #4397 MERGED 35ec5014abe9b63f493a6442cb457b6565b28e1e at the agreed head 47b2ac7756; compared with a clean merge. Combined runs clean (ArchTests 3761, BFF unit 71128, Bff.IntegrationTests 424, provisioning 5476, no failures). Schema, roles, seeding and the engine switch keep their own goes.
- 2026-12-23 Build for dev at 35ec5014abe9b63f493a6442cb457b6565b28e1e (master, first pure-master build since 89): AGREE to the Release coordinator, once Router says pass. 15 server merges since b52043428c, all with my AGREE or read now (#4550, #4450, #4568: no access change); no commit of build 97 is missing; four switches off by name. Watch: #4530 codes, email filing calls and time, 401/403/5xx per route. Keep wtdep96 and wtdep97 until the watch passed.
- 2026-12-23 field-mapping #4578: AGREE carries over to bb7be93e5df3bfbc0b4cd6622ea5f7b6198c83e6 (clean merge of master 35ec5014ab, same changed lines). Not in the build at 35ec5014ab.
- 2026-12-23 rules 412 #4525 (#4473): AGREE moves to d7185a4ecc95263148786babf7be3f7013d6b90c (merge of 35ec5014ab, one conflict in the route ledger count, both entries kept, 170 files). They merge on clean ArchTests and CI. Not in the build at 35ec5014ab.
- 2026-12-23 mcp-r3 #4566: AGREE at 0f06529fd12f720cae660c74f6e05bbb060dbd05 (35ec5014ab merged in; both sides kept in the two tool lists; the profile narrowing of #4397 does not reach the record tools). They merge on clean complete runs and CI; carries over a clean master merge.
- 2026-12-23 IP reinstatement R1a, final head 0b49e7230c4e1cb43fcaa568c859c2b90d083351 (base 4b33f2ddfe): complete run accepted, Opus pass 1 of 2 started.
- 2026-12-23 ebilling #4506: AGREE moves to af350909bfb891bd34f8d8c46b4fab5bbadbf451 (clean merge of 35ec5014ab, same changed lines). They merge on clean CI; carries over a clean master merge.
- 2026-12-23 field-mapping #4578 MERGED 062ad7bfae5a87b0d71d3ce3d19d4af1f219d479: same tree as the agreed head. #4566, #4525 and #4506 merge with it without conflicts.
- 2026-12-23 IP reinstatement R1a at 0b49e7230c, Opus pass 1: CHANGES. Required: the shared internal-caller filter on both routes; tests that prove the owner at create and the two failure texts; a repeat raises nothing when the right is closed; a lower bound for `reinstatedOn`; a log code when no BFF identity resolves. For the 405d design note: a Lapsed row followed by a later paid one. IP lists the filter need of the other `/api/ip` routes in the private notes. Pass 2 on the new head, whole slice.
- 2026-12-23 IP, after R1a pass 1: AGREED. The internal-caller filter goes on all five `/api/ip` groups in one commit after R1a, before IP reaches master, with an ArchTest that finds the routes itself (one pass by me). In R1a: a Lapsed row stops counting when a later period is paid; `ShowsALapse` stays stricter on purpose, pinned by a test. No lower bound for `reinstatedOn` where the date is missing; the same day is allowed.
- 2026-12-23 IP R1a/R1b, for the passes: the open-row condition of `LapsedPeriod` leaves out rows with pipeline Lapsed; the skip limit (R1b) is the highest lapsed period of ALL trusted reinstatement records of the right, "none found" changes nothing, a record that cannot be checked = "cannot be read now", an untrusted latest record = no fact, an untrusted older one adds nothing (errs towards planning a period again, never towards missing one). Check both in the passes.
- 2026-12-23 onboarding #4577 (4e-1): AGREE at 6e34288e8d4d59ec46f4472aa0b4dd2698ccff3e (fix 5ab7fd586a read in full, clean merge of 35ec5014ab). NEW-7 advice changes in 4e-2 on every table: complete the pair from the source, never drop it, a person decides when the source has half; tested on the project; before any load runs. 4e-2 also: the route answers Secure for a project whose pair names a Secure record, the email document shape, the stored thread is read. Two passes.
- 2026-12-23 rules 412 #4525 MERGED 5d32d5dde5281bfc78a2252b8d8a9344be053a55, compared with a clean merge of the agreed head d7185a4ecc. Nothing live changed; the reminder table on dev and the sweep switch each wait for the owner here.
- 2026-12-23 onboarding #4577 (4e-1) MERGED e40b871bcccfa7de716abcb6f7df6b789820edd4, compared with a clean merge of the agreed head 6e34288e8d. 4e-2 has started.
- 2026-12-24 dev BFF build 98 LIVE: 35ec5014abe9b63f493a6442cb457b6565b28e1e, started 02:22:55Z, read-back passed, four switches absent (reported by the Release coordinator). Watch until 02:53Z; rollback = 97. wtdep96 and wtdep97 stay until its result.
- 2026-12-24 onboarding 4e-2 (owner-answers route): AGREED. Always the app-only token, the own app role and one enabled application user, before the batch is read. Loading needs `sprk_loadedby` = the caller; Staged accepts it empty; every mismatch is one 404; a column that is missing or unreadable is a refusal, never "empty". The response states the batch status and the loader refuses to write from an answer not given while Loading. Built on the project branch after merging master e40b871bcc or later, NEW-7 text included; two passes on a named range, compared again when it goes to master. Assigning the app role is a live step (owner go here).
- 2026-12-24 word-add-in, build 98 on dev (their measurement): new email save 11.2 s / 54 calls (build 97: 16.5 s / 64); filing changes 28.2, 20.2, 19.8 s / 195, 222, 222 calls (22.4, 19.2, 19.8 s / 239, 238, 238). Fewer calls, no time gained on a change: each call was slower. My estimate (195-205 calls, 18-20 s) held for one change on calls only. Finishing part of a change after the response = open owner question in their session; the design comes to me before any build.
- 2026-12-24 rules 414b #4555: AGREE moves to 8b8aee8909218807481910640e89117f7829a85d (two clean master merges, 5a1f09d1ef read: guide 6.0, NewEnvironmentContentsTests and PRQ-S-03 name the rules job as not included; the job itself is unchanged). The first deployment needs the owner go here.
- 2026-12-24 ebilling #4506 MERGED d5723217e07c18bb3f13b03f203af71d70a9774b, compared with a clean merge of the agreed head af350909bf. After its dev deploy they check the rate flows and that the row version moves on a same-value write; then the temporary DEV test role can go (owner go).
- 2026-12-24 mcp-r3 #4566: AGREE moves to 6a1b0061aea790c07999b47082bb128f1beb1c2b (one renamed tuple element, because the MCP guard compares simple type names; two clean master merges). They merge on clean CI.
- 2026-12-24 build 98 (35ec5014ab): watch PASSED (coordinator): no 5xx, no 403, no trace of the four switched-off jobs. No refused share write occurred, so #4530 is still open. wtdep96 and wtdep97 released; removed with the safe script, branches kept.
- 2026-12-24 build 99 at d5723217e07c18bb3f13b03f203af71d70a9774b: AGREE, once Router says pass. Four merges since build 98 (#4578, #4525, #4577, #4506), all mine. Reminder routes answer 503 rules.reminder.off while the switch is off. The Procedures page is a separate deploy after the BFF.
- 2026-12-24 rules 414b #4555 MERGED ccb136968f2904fcc8211f2a9c3d0c2ad6d26edb, compared with a clean merge of the agreed head 8b8aee8909. Nothing deployed. The 414f design (preview per restricted family) comes to me before code.
- 2026-12-24 read, not a review: ci-self-hosting-r1 (#4579, #4580). By their decisions note the owner wants the repository public until the runners are ready and proven, then private, runner registration and the switch on one day in that order. No runner may be registered while it is public; the workflows skip or fail on a public repository. No action by uac-r2; notes and issues keep the neutral wording either way.
- 2026-12-24 rules 405h slices 2-4 at 660f9cb1834042b55917580b6876ec8e17862a56 (base IP a73a7759b4): complete run accepted, both Opus passes running side by side (seal and writers; readers, closures and source deleted). One combined answer.
- 2026-12-24 rules 414f design (#4585, 088ef0ac4c): SHAPE AGREED with seven changes: the index maps right id to file; a failed run gives one retry, an operator alert and the same line for every reader; a failed read is 503, not an empty list; the internal-caller filter on both routes; one notice per person per set of rule versions; the claim is limited to lists, reports, status, messages and logs; rights decided again at sending. Timing and Azure operators accepted as known limits. 414c is proven on code with the IP lineage. The three owner questions go to the owner in their session. Two passes on the code.
- 2026-12-24 mcp-r3 #4566 MERGED 3442e94243e3b77fd2b8bd06cb0e9fa804f40423, compared with a clean merge of the agreed head 6a1b0061ae. Not in build 99.
- 2026-12-24 rules 405n part 2, five shape questions: AGREED with conditions. One named method reads the facts as a background run for confirm and accept only (takes the verified item, lets out equal / out of date / not available, never says which input). Switch off: the comparison refuses nothing on apply, rollback, confirm, accept; lease, versions, the one-Task look-up and the rollback limits stay on. Held change: inputs from the stored change set; unreadable is 503; a new recalculation replaces an out-of-date item. Confirm with an existing Task: 409, named only when the caller may read it. A held item of a newer rule version is left and shown once; dismissing it is no outcome. Interactive commit with a renewal part: 422 before anything is recorded. Two passes after 405h has landed.
- 2026-12-24 dev BFF build 99 LIVE: d5723217e07c18bb3f13b03f203af71d70a9774b, started 03:54:09Z, read-back passed, four switches absent (Release coordinator). Watch until 04:24Z; rollback = 98. The next build carries at least #4566 and #4555; its exact SHA comes to me.
- 2026-12-24 build 99 (d5723217e0): watch PASSED (coordinator), little traffic; #4530 still without a refused share write.
- 2026-12-24 build 100 at 437893234b25e123c3bb5c35b362aabf457c3c5d: AGREE, once Router says pass (#4555, #4566, #4584; #4584 read now, no access change). Condition: the published assembly holds the two new record widgets (record-card, record-create), because the project file includes them only when they were built. Console after the BFF, from the same SHA: the automatic publish at #4566's merge went out before its server code and the coordinator restored the previous one (04:18:45Z; no matter or project was created meanwhile). I support that `deploy-spaarke-ai.yml` no longer publishes to dev ahead of the BFF; the coordinator raises it with the owner.
- 2026-12-24 rules 405h at 660f9cb183, both passes in: CHANGES, one combined answer. Seal, creator and writers AGREE. Required: a Task of any engine completion Action can be closed when that Action has lost its deleted source (the compare-only answer is widened for the closure check alone, same proof); an overdue Task that does not verify gives one lasting review item; tests for three conditions. Conditions: column and writer profile live before the build in every environment; slice 5 before the engine jobs go on. I read the fix difference, no third pass.
- 2026-12-24 provisioning, ACME BFF to 35ec5014ab: AGREE on the code, by reading, with conditions sent to their session (setup steps and their -Verify before the swap, switches absent, a comparison of live metadata with the columns the build uses; the next SpaarkeMaster release before the BFF is recommended). The #2128 rule does not block this move, but stays relevant and is to be reworded. Each live step needs the owner go in their session.
- 2026-12-24 rules 405h: an ordinary completion Action whose source was deleted leaves one review item and plans nothing: agreed. Notice to the assignee of an overdue Task that could not be verified: SHAPE AGREED ("appears to be overdue", no date, no right or rule; once per Task and person; only to assignees who can read the Task; does not use up the normal notice; nobody reached is said in the review item). Its own small piece, one pass, before the miss sweep goes on; the daily check of unverified rows must not depend on the due date.
- 2026-12-24 provisioning, ACME checks accepted (guests, switches, owner-team dry run); the order release before BFF goes to the owner as a joint recommendation. RULED: the lock on `sprk_ipwizardrun.sprk_createdbyperson` ships with the IP module, with its profile rows. The SpaarkeMaster release PR comes to me for one access pass. Asked rules whether the unsecured `sprk_createdbyperson` on `sprk_rulesimulation` is deliberate.
- 2026-12-24 rules, `sprk_rulesimulation.sprk_createdbyperson`: RULED, secure it with both profile rows; the settings preview check also requires that the application was the last to modify the row; a guard test on the roles. The other four columns need no lock. One PR, one pass by me, merged before 414c writes a preview; the DEV step needs the owner go here.
- 2026-12-24 onboarding 4e-2: range 232dfd26f4..c8d401d143 (branch work/onboarding-015-route), complete run accepted; both Opus passes started side by side. One combined answer.
- 2026-12-24 build 100 (437893234b) LIVE on dev since 05:28:30Z (coordinator); both record widgets are in the published assembly; watch until 05:58:30Z. Ebilling on build 99: two imports 201, one faulty workbook refused with 400, no 403 or 5xx; publishing and draft deletion not tried yet.
- 2026-12-24 IP reinstatement R1a at 92bd7b4d68: the source fixes since 0b49e7230c read by me, all as agreed; complete run accepted. Pass 2 (whole slice 4b33f2ddfe..92bd7b4d68) waits for a free review slot.
- 2026-12-24 rules #4592 (`sprk_rulesimulation.sprk_createdbyperson` lock, preview check, role guard): AGREE at 53b96744235a8613e22a4e18d069caec879cbf9b, one pass by reading, once CI is clean. Next: their DEV dry run from the merged commit (one column, two rows), then the owner go here for the apply.
- 2026-12-24 build 100 (437893234b): watch PASSED (coordinator), very light traffic; share and create paths not exercised, #4530 still without a refused share write.
- 2026-12-24 NoAccessShareReconciliationJob, one or two HttpClient time-outs a day on dev: no issue (read in the code: the run is recorded as failed and the next one, 5 minutes later, repeats the whole work). Issue only when two runs in a row fail or the rate rises.
- 2026-12-24 rules #4592 MERGED as 1e5e79a593. DEV dry run by rules, read-only: one column to secure, two profile rows to add, nothing else. The apply waits for the owner go in this session: `Deploy-RulesSimulationTable.ps1 -Apply` from 1e5e79a593, again, then `-Verify`.
- 2026-12-24 onboarding 4e-2 at c8d401d143, both passes in: CHANGES, one combined answer. No wrong caller, no wrong owner, create unchanged; the acting-user narrowing is sound. Required: an unusable customer unit is a fault, not a refusal of the person; an empty loader column counts only after `SecuredColumnReadProof`; two missing tests (status before loader; the role gets 403 on the keyless routes). I read the fix difference, no third pass.
- 2026-12-24 IP reinstatement R1b at e39c1b9737 (range 92bd7b4d68..e39c1b9737): complete run accepted, pass 1 of 2 started next to R1a pass 2. AGREED: "could not be confirmed" gets its own code in the filter commit; the form repeats the identical request.
- 2026-12-24 IP reinstatement form (R2) at 962ea4ff66, read by me: CHANGES, small. While the outcome is unknown the text never says that nothing was changed; a blocked record is settled, not repeated; closing while unknown refreshes the form behind; tests. Order: the server code `not_confirmed` before or with the form; no environment where people use it before rules 405d creates the fee Task. I read the fix difference.
- 2026-12-24 IP reinstatement form (R2): AGREE at 5b3e4f5bd0 (fix difference read by me). Conditions stand: server commit before or with it; one run against a real BFF on dev first; nobody uses it before rules 405d creates the fee Task, or the text changes.
- 2026-12-24 IP reinstatement R1b at e39c1b9737, pass 1 of 2: CHANGES. Required: a reinstatement that cannot be read now is a failed, retried read, never a normal document; an Error with its own code per cause; the production wiring pinned; the query does not filter on the action code. Skip rule and W3 hold. W5 unchanged agreed; 405d must handle an Abandon on a skipped row. Pass 2 on the fixed head.
- 2026-12-24 IP reinstatement R1a at 92bd7b4d68, pass 2 of 2: CHANGES, small. No wrong permission, record or id. Required: the commit (and the stage route) does not stop with the caller, so the raises always run; the closed-again test only when the version moved; one successful POST through the real endpoint. Limit: the correction rule stands, logged, with a question for the owner on the IP list before customers. I read the fix difference, no third pass.
- 2026-12-24 rules 405h slices 2-4: AGREE at c7dddb38a8 (difference on 660f9cb183 read by me), once the complete run on that head is clean. Conditions before the miss sweep goes on anywhere: "Task date passed" Actions keep their source id and the close can compare them; the daily check (row 51); the notice for an unverified overdue Task; a screen that shows the review items in words. 405n part 2: claim-only items without the comparison are provisionally fine, checked in its passes.
