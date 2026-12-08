# Import batches, Signals and the docket build

> 2026-12-08. Answer sent to the data-onboarding session (Customer data onboarding project), which relayed this owner directive: "With re: Signals and Decision records we need to ensure we can turn these off for new customer imports where historical signals do not create large batches of worklist items." Sources: `design.md` §8.4, `notes/volume-model.md` §1. These are our proposals; the owner chooses the shape and onboarding sends it back.

## What an initial docket build creates

| Output | Amount |
|---|---|
| Open Tasks (current deadline families, next renewal or annuity period, open watch periods) | about 5 per Active asset, 1.5 per In-force asset, 0 per Closed asset. Mid profile (138,000 assets): about 221,000 (base) to 442,000 (stress) |
| To Dos | none (to-do rules are out of R1) |
| Signals | none |
| Email, notifications, calendar entries | none (outbound suppressed; reminders start at cutover) |
| TaskMissed Actions, red alerts | none (past-due-at-cutover items go on a "verify" list) |
| Decision Records | one per access partition (all non-secure items; each secure family), for the approval; none per item (uac-r2 ruling, `ip-contract-alignment.md` §14.1) |

The build never writes live: it stages, reconciles against the legacy docket (match / engine-only / legacy-only / date differs), is reviewed, and is applied as one change set that can be rolled back. Idempotency key: (asset, release, cutover date).

## Proposed switches

1. **Docket build = scope options, not Off/On.** nothing (history only) / open future deadlines only (default) / plus cutover date, per-firm cut-off and auto-accept per IP type (design R8). "Everything" (history recreated as live work) is advised against.
2. **Kept separate from `sprk_importbatch`.** That setting (Off / Baseline / On) governs what live paths do with rows the batch loaded: Signals, Decision Records, the Communication engine, live evaluation jobs. The engine's live path already ignores migrated batch rows (§8.4 step 1) and will honour the flag too. The docket build is its own run; it references the batch id and never flips it.
3. **Off covers batch rows only.** New activity on an imported right after cutover must fire normally, or the firm silently loses deadlines.
4. **Guard fit (contract row 16, principal kind plus batch or run id).** Migrated rows carry the batch id. Docket-build rows carry `source = docket-build`, the run id and the release; per-item Signals and Decision Records are suppressed for them whatever the batch setting. Engine writes are app-only (BFF managed identity) with "Rules engine" as an actor code (OQ-2 conditions), so the guard keys on that actor code plus run id, not on a person.

## To fold once the owner decides

Docket-build tasks and the live evaluation job tasks (the batch-flag check on the live path). Not folded yet.

## Update 2026-12-08: D-ON-21 trigger policy (onboarding)

Onboarding replaced the Off flag with a per-batch declarative **trigger policy** (per table: status in, date field >= cutoff, type in / not in). Rows the policy does not make live are baselined at release (ontology-r1 Baselined Signals); live rows evaluate normally. Proposal: `spaarke-data-onboarding-r1/notes/trigger-policy-and-importer-identity.md`. Our reply:

1. **The policy limits the build.** No engine Tasks for baselined rows, because a Task later fires reminders, which is a live process. Build options (nothing / open future deadlines / auto-accept per IP type) only narrow; widening means changing the policy.
2. **Two dates.** The policy's record-date cutoff filters assets; the build's cutover instant (open from cutover, past due goes to the verify list) defaults to the batch release time.
3. **Snapshot.** The build run records the policy id and version; idempotency key becomes (asset, release, cutover, policy version); live evaluation reads the same version. A later policy edit shows up as a new diff, not a silent change.
4. **Closed predicate set**, evaluated in the BFF job layer (not the pure core), so it is reproducible and the explanation can name the excluding rule.

Fold into the docket-build and live-evaluation tasks after the owner approves D-ON-21.

## Update 2026-12-08: D-ON-23 confirmed by the owner (relayed by onboarding)

Contract (planned; final when onboarding task 040 lands): `Spaarke.Dataverse.Onboarding.ImportTriggerPolicy.IsLive(table, RowFacts) -> LiveDecision` in `src/server/shared/Spaarke.Dataverse/Onboarding/ImportTriggerPolicy.cs`; stored as `sprk_importbatch.sprk_triggerpolicy` + `sprk_triggerpolicyhash` (fixed at approval, in the approval Decision Record). Release runs Baselining -> Released with a person confirming the baseline pass. "Don't Monitor" rows are not live.

Our RowFacts request: `RowFacts(StatusCode, Codes map, Dates map (DateOnly), DontMonitor)` keyed by descriptor column names, validated; DontMonitor decided inside IsLive; a missing value fails its predicate and is named; absolute cutoffs only; stable deciding rule. IP-right descriptor needs IP type, office, filing-type code, lifecycle status, and filing / earliest priority / registration-or-grant / expiry / next renewal dates.

Folded into 401, 415, 416, 608.
