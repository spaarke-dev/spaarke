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
