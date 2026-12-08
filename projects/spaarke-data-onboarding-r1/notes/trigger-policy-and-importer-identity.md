# Trigger policy and importer identity (D-ON-17, D-ON-18, D-ON-20, D-ON-21)

Status: **proposal, 2026-12-08.** Owner direction is recorded in `decisions.md`. The shape below combines answers from ontology-r1 (Signals) and rules-engine-r1 (docket build), both logged in `coordination-log.md` on 2026-12-08. The owner confirms the shape; then tasks are amended.

## 1. What the owner asked for

- **D-ON-17:** import history must not create large batches of worklist items, from Signals or Decision Records, including after release.
- **D-ON-21:** imports mix active and inactive records. Even for active ones, the customer controls which records may trigger live processes, using data criteria such as "not before a date" or "not for a record type".
- **D-ON-20:** record the person who imported, not only the system identity.
- **D-ON-18:** four-eyes is a switch, not a requirement.

## 2. What the platform allows (ontology-r1)

- **Signal evaluation is state-based.** The nightly sweep and event triggers both ask whether a policy's condition holds now for a subject. Nothing records which writer caused a hit. So "only changes made after release fire" cannot be enforced: users edit in the model-driven app, and system writes move `modifiedon`.
- **A permanent "never fire" exclusion per row would hide real work.** A new fee-change email next month on an imported matter must still raise a Signal.
- **"Baseline" works with today's model.** At release, conditions that already hold are written as Signals resolved "Baselined". They create no worklist item and no Decision Record. Afterwards, only genuinely new conditions raise:
  - **Decide lane:** new evidence dated after the baseline.
  - **Do lane:** a due-date change.
  - **Thresholds:** a re-crossing.
- **Baseline also prevents the second flood:** the Decision Records written when Do-lane Signals later clear.

## 3. Proposed shape: a per-batch trigger policy

A batch carries a **trigger policy**: a small declarative rule set, set before approval and fixed by the approval. Its hash goes into the approval Decision Record, like the mapping version.

```
default: baseline              # what happens to a row no rule makes live
rules (per table):
  live when:
    status in [active statuses]          # inactive records never go live
    and <date column> >= <cutoff>        # e.g. event date >= 2026-01-01
    and record type in [...] / not in [...]
```

- **Live rows** are evaluated normally after release, like any record.
- **Every other row of the batch is baselined at release.** The release step runs the baseline pass over the batch's subjects that the policy does not make live. Conditions that already hold are written as Baselined. Release completes only after the pass succeeds:

  `Approved → Loaded → Verified → Baselining → Released`

  The pass is idempotent and bounded.
- **Do-lane caveat** (ontology-r1): a Do-lane item that is open and future-dated is real work. By default it stays live even when other criteria would baseline it. The policy can override this per table. Past-due items are baselined and listed for verification.
- **New activity after release always fires**, whatever the policy, because the baseline covers only conditions that existed at release.
- **No new per-row column.** The policy decides which subjects the baseline pass touches. After release there is nothing to clear.
- **Presets:**
  - "Initial import": inactive records never live; active records live from the cutover date; open future deadlines live.
  - "Delta": everything live (today's D-240 "On").
  - The customer edits from a preset.
- **One rule set, two consumers.** The rules engine's docket build reads the same policy for its scope options (cutover date, record types). Its own scope stays separate: nothing / open future deadlines / auto-accept per IP type (rules-engine-r1).
- **Unchanged:** the gate Decision Record and AssignTask email skip migrated rows permanently. Signals ignore unreleased batches (the D-240 guard).

What this needs:

| Item | Owner | Notes |
|---|---|---|
| `sprk_resolutiontype` value "Baselined" | ontology-r1 (schema); our owner approves | Schema first, then the BFF |
| Baseline mode in the Signal evaluator via `SignalWriter`; guard term; planner rule; `SystemResolutions` entry | ontology-r1 reviews; built on our branch or theirs (to agree) | `Services/Signals/**` |
| Guard covers related tables that Existence rules read (e.g. migrated communications on a live matter) | ontology-r1 | Every landed row carries the batch lookup (already true: task 012) |
| Trigger-policy column(s) on `sprk_importbatch`, schema and validator | us (task 011 amendment, 036b) | Validated against the table descriptors |
| Baselining status and release ordering | us (036b state machine) | |
| Skip the finance roll-up (task 232) during the baseline pass | ontology-r1 / ebilling-r1 | Or the owner accepts those writes |
| Row count of the baseline pass, for uac-r2's per-pass limit (D-61) | us, to uac-r2 | |
| Docket-build scope reads the same policy | rules-engine-r1 | |

### 3.1 Rules engine refinements (rules-engine-r1, 2026-12-08)

1. **The policy bounds the docket build, and the build may only narrow it.** A row the policy leaves baselined gets no engine Tasks, because a later Task fires reminders. The build's own choices only narrow the live set; widening needs a policy change.
2. **Two dates, not one.**
   - The policy's date criteria are about the RECORD (filing date or status date ≥ cutoff).
   - The build's cutover is the INSTANT a deadline counts as open. It defaults to the batch release time.
   - Each date is stated once.
3. **Snapshot and record.** Consumers record the policy id plus version or hash as of release. The engine's idempotency key is (asset, release, cutover, policy version). A later policy edit shows as a new diff and never silently changes an applied build. Live evaluation reads the same policy version.
4. **A closed, typed predicate set, with no free expressions.** Per table:
   - status in;
   - date field ≥ value;
   - type in / not in.

   It is evaluated in the job/BFF layer against resolved facts, so every outcome can be explained ("not docketed: excluded by policy P v3, rule 'type not in TM-WATCH'").

## 4. Importer identity (D-ON-20)

- **Batch person columns** (task 011 amendment), each a `systemuser` lookup set server-side from the authenticated caller, never from the request:
  - `sprk_stagedby`;
  - `sprk_releasedby`;
  - `sprk_rolledbackby`.
  - The approver is on the approval Decision Record. The Verify step names who ran it in its run record.
- **Stage runs:** `sprk_createdbyperson` and `sprk_initiatedby` hold the person who started the run (uac-r2: census `PersonBearingWriters`). Runs the job starts by itself, such as retries, carry no person.
- **Starting a stage goes through a BFF admin endpoint** authorised on the batch. The endpoint records the caller and then starts the job execution. Operators do not start the Container Apps job directly, because that would record only the Azure identity. This adds BFF surface (§11 justification, uac-r2 review).
- **Every migrated row carries the batch lookup** (task 012), so "who imported this record" is answered through its batch.
- **Four-eyes** (D-ON-18) reads `sprk_stagedby` from the stored batch: a switch, default ON. While on, an unknown stager refuses approval.

## 5. Tasks affected

- **011:** batch columns (trigger policy, person columns, Baselining status). It is not applied yet, so the script is amended.
- **036a/036b/036c:**
  - states and release ordering;
  - the policy hash in the approval Decision Record;
  - four-eyes as a switch reading `sprk_stagedby`.
- **016:** the guard keeps "unreleased → suppressed". The release step gains the baseline pass.
- **017/031:** stage start through the BFF endpoint; person on runs.
- **New tasks:**
  - the baseline pass and evaluator mode (with ontology-r1);
  - the trigger-policy editor and validator;
  - the BFF stage-start endpoint.
- **080 runbook:** presets and how to choose them.

## 6. Review input received (2026-12-08)

### ontology-r1: the shape is right; four gaps
- **Mechanics.** The policy is ONE pure function, `IsLive(table, row)`, in a shared place that the BFF and the docket build both call. We own it.
  - The baseline pass runs each enabled policy ONCE with the batch visible: a guard term, "batch X counts as released for this pass".
  - It writes, as Baselined, only the hits that the policy makes not live.
  - It takes neither a list of ids (Service Bus size limit; ids go stale) nor a filter language.
- **Build.** We build `Services/Signals/**` on our branch. ontology-r1 reviews the Signals parts; uac-r2 reviews the writer, lineage and owner parts. In the same PR:
  - the `Baselined` value in `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Signal/Entity.xml`;
  - a test pairing the constant with the schema;
  - `dotnet test --filter Signals`, which includes the contract baselines.
  - The live schema add needs owner approval and deploys before the BFF.
- **Gap 1, hits that combine rows from several tables.**
  - A hit is live only if its subject is live AND, for an Existence rule with dated witnesses, at least one witness is live: live in the batch, or not in the batch at all.
  - So the pass also covers subjects outside the batch that are hits only because the batch's rows became visible.
  - Do-lane and Threshold hits are decided by the subject alone.
- **Gap 2, a new policy enabled after release.** It has no baseline, so it would raise on all history. Choose one:
  - (a) an admin action, "baseline released batches for this policy", run before enabling the policy (recommended);
  - (b) accept it as a known limit.
  - A new VERSION of an existing policy is fine.
- **Gap 3, rollback after Baselining.** Choose one:
  - (a) Baselined Signals on rolled-back subjects stay as inert resolved history (recommended: no new Delete right);
  - (b) rollback deletes them, which needs Delete on `sprk_signal` for the writer, a role change.
- **Gap 4, count the live side.**
  - The pass reports "baselined N, will raise M".
  - The batch stops at Baselining until a person confirms M.
  - M and N go to uac-r2 (per-pass limit, D-61).
- **Smaller points.**
  - The nightly treats Baselining batches as unreleased.
  - The pass takes a lease (`IScheduledJobLease`, as WorklistRefresh does).
  - Event triggers on baselined rows follow the same planner rules.

### uac-r2: D-ON-20 and D-ON-18 agreed, with conditions
- **Person columns.** `sprk_stagedby`, `sprk_releasedby` and `sprk_rolledbackby` are set only server-side from the caller's resolved systemuser, and are FIELD-LOCKED: field security, or the `sprk_issecure` pattern.
- **The BFF admin route.**
  - A record check, which `RouteAuthorizationGuardTests` enforces.
  - The caller must be an internal systemuser AND a member of the batch's owner team, checked server-side.
  - An unknown batch and a denied batch get the same answer.
  - §10 and §11 justification, plus the publish delta.
- **Order.** The person is committed BEFORE the job execution starts. If the start fails, the batch shows "start failed" with no run.
- **The job's input.** The job gets the batch id ONLY, re-reads the batch and refuses an unexpected state. It stamps the run's person from the stored `sprk_stagedby`. A run the job starts by itself carries no person (PersonLessWriter).
- **The Azure role.** A custom role on the ONE job resource: `Microsoft.App/jobs/start/action`, `jobs/read`, and executions read; add `jobs/stop/action` only for cancel. Never Contributor. Through Bicep with the owner's go.
- **Four-eyes switch (default ON).**
  - It is per-environment server config, read at approval.
  - Turning it OFF is an owner decision, recorded in the deployment guide.
  - While ON, an unknown stager refuses.
  - While OFF, both people are still recorded, and the approval Decision Record states that four-eyes was off.
- **The batch row** is created by the admin route, owned by the approver team (no-core rule), carries the person in `sprk_createdbyperson`, and is counted in the census.
- **014 round 2: PASS.** Merging needs the owner's go and green CI.

### rules-engine-r1: see §3.1

### ebilling-r1: Decision Records and work items from imported billing rows
- **Procedure Decision Records** are written only through `ProcedureAssignmentService` routes. Rows written directly (Procedure, rule set, policy, rate card and assignment tables) get none, and no sweep adds one later.
  - The nightly Signal job refuses Billing policies (`SignalReevaluationJob.cs:200`).
  - Caveat: a direct write skips the service invariants (one assignment per record, deterministic ids, scope checks, owner placement). Validate them in our writer, or route through the services, when Procedures come into scope.
- **Invoice compliance** runs only on submission, correction or line-add. No sweep runs it.
- **Two live jobs DO create work from directly written invoices, depending on status.** The trigger policy and the task 016 guard must cover them:
  - `TodoGenerationService` Rule 4 (daily): one "Invoice Pending" `sprk_todo` per invoice in state 0 / status 1 (In Review). Filed as #3935 (ISS-068) for an owner decision; it applies generally, not only to imports.
  - `EligibleApproverRefreshJob` (every 15 min): Pending approval portions on In Review invoices show in "Invoices to review".
  - Import rule until then: invoice history lands inactive or Approved / Sent to AP, with no Pending approval portions.
- **Wider point for task 016.** `TodoGenerationService` is a daily rule-based To Do generator over record state. Every one of its rules is a live trigger that the trigger policy must gate, not only "To Do sync". Inventory its rules in 016.

### Owner answers to the four ontology gaps (typed in the ontology-r1 session, relayed 2026-12-08; to confirm here)
1. **Mixed-row hits:** "Yes". A hit is live only if the subject and at least one dated witness are live. The pass also covers subjects outside the batch.
2. **A policy enabled after release:** OPEN. The owner wants a way to keep historical records out of monitoring. The two options under discussion:
   - a "Don't Monitor" flag on the record, which can be turned on (ontology-r1 recommends this);
   - a filter query, more flexible but harder to manage.
3. **Rollback:** "There needs to be a delete role somewhere - we can assign as needed". So rollback deletes the Baselined Signals through a role the owner assigns. We propose the role and its exact privileges; the owner approves.
4. **Confirm the counts:** "Yes". The pass reports "N baselined, M will raise" and waits for a person to confirm.

### Gap 2 decided by the owner in the ontology session: a "Don't Monitor" flag (ontology D-241, "Simple flag"; relayed; to confirm here)
- **The column:** one Yes/No column, default No, on every table a Signal rule checks or reads as supporting evidence. The exact list comes from the live rules: matter, project, event, To Do, invoice, work assignment, service request and communications. Each table is an owner-approved schema change, and some belong to other projects. The column name and the final table list are still to propose.
- **The guard:** one more `PredicateCompiler` term, "not flagged", on the record a Signal is about AND on the supporting rows an Existence rule reads.
- **Split:**
  - the trigger policy SETS the flag on inactive historical rows, which are never monitored;
  - active rows dated before the cutoff are baselined, and monitored from release on;
  - the flag also covers rules switched on after release.
- **Turning the flag off later:** the record is baselined at that moment, so its old conditions do not all raise at once.
- **Who may set it:** audited, and editable only by an admin role. To agree with uac-r2; the role or field-security change is the owner's.
- **Build:** `Services/Signals/**`, in the same PR as the baseline mode. We build it; ontology-r1 reviews.

### uac-r2 on the Don't Monitor lock and the rollback role (2026-12-08; recommendations, owner to confirm)

Full text: `coordination-log.md`, same date. In short:

- **Don't Monitor is a server-only column.** It is field-secured and refused by the generic writers. Set and clear go through one BFF route that:
  - checks Write on the record as the user;
  - requires membership of a "Monitoring administrators" team;
  - records the person and a reason, and writes a Decision Record about the record.
- The migration writer stamps the flag only on rows its own batch creates, never on an update. The import makes one Decision Record per batch.
- **Rollback is a server-side operation on the batch, not a person's Delete role.**
  - It deletes, under a code check, only rows stamped with the batch, children first.
  - It skips and reports rows modified since import, and rows that have become secure.
  - Four-eyes applies, and the person who ran it is recorded in `sprk_rolledbackby`.
- The Delete privilege goes on a separate "Onboarding Rollback" role held by an app identity and assigned only for a rollback window. `-Verify` reports it if it is left on.
- This revises our earlier proposal of a role assigned to a person: Dataverse cannot limit Delete to one batch's rows.
