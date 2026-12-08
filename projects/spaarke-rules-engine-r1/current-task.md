# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-07 (design session). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1` (from master 7639101098).

## Active work

Spec phase: `design.md` v0.5.2 (all decisions taken) and `spec.md` (2026-12-07). No spec or tasks yet. Sibling design `spaarke-ip-module-r1` (branch `work/spaarke-ip-module-r1`) owns the IP records; keep aligned (its §11, this §5.3).

## Files (committed on `work/spaarke-rules-engine-r1`)

- `design.md`: v0.3.2 (split storage §5.1, docket build §8.4, interactive path §8.5, families §8.6, volume method §15.1)
- `notes/input-ip-docketing-design-v0.2.md`: owner's v0.2 input (copy from Downloads)
- `notes/codebase-seams-inventory.md`, `notes/legacy-ip-rules-inventory.md`, `notes/research-microsoft-platform-2026-12.md`, `notes/research-rules-ai-ipdata-2026-12.md`: evidence, 2026-12-07
- `current-task.md` (this file)

## Owner decisions taken (2026-12-07)

- Fold in: official library as signed release bundles + organization rules in the policy store (D-DK-14 revised); docket build mode for onboarding imports of 10,000s of records; Phase 0 volume sizing method. Done in v0.3.1.

- v0.3.2 (same day): interactive in-request path (§8.5), family creation via Field Mapping Framework + purpose key (§8.6, D-DK-23), lifecycle-split volume model (§15.1, D-DK-21). Owner input: tens of thousands of matters, most granted/closed; past throttling came from plugins/flows; users expect fast task generation; families copy fields parent→children (e.g. PCT national entry).

- Owner reference firm (mid-sized): TM 90k/10k/50k/30k, patents 40k/10k/20k/10k, designs 8k/2.5k/2.5k/3k (total/active/in force/closed) = 138k assets. In §15.1; profiles rescaled to ~15k / ~140k / 300k+.

- v0.4 (owner answers): D-DK-14/16/20/23/21 accepted; D-DK-01 rights confirmed (SQL db + Excel report, shippable; 12–18 months stale → catch-up review §12; Excel report not yet located, owner to supply); D-DK-07 US first then top 10 incl. DE, FR; record import = separate cross-domain onboarding project (D-DK-26); task blocks with closure groups (§6.2); quick close vs guided Decision (§8.7, D-DK-24); admin control + record integrity (§14.1, D-DK-25); IP records → `spaarke-ip-module-r1`.

## Open owner questions (design.md §17, bold = before /design-to-spec)

- D-DK-24 (closure modes), D-DK-25 (admin controls), D-DK-26 (onboarding project name/owner).
- `spaarke-ip-module-r1` D-IP-01 decided 2026-12-07: one `sprk_ipright` table with a type; the fact resolver reads one table.

## Key facts not to re-derive

- Policy store (`sprk_policy`/`sprk_policyversion`/`sprk_ruleset`/`sprk_procedure`) exists; `sprk_policydomain` Docketing = 100000002 reserved (D-26). Readers filter domain server-side (`RuleDomains.AddOntologyPolicyAllowlist`). Required ontology columns: `sprk_lane`, `sprk_subjecttype`, `sprk_proposedaction`. `sprk_rulebody` max 100,000 chars.
- eBilling note `projects/ebilling-r1/notes/research/rule-engine-first-principles.md`: one rules system, workload-specific evaluators. Docketing is the third strategy.
- Dataverse service protection (Learn, verified 2026-12-07): per user per web server, 6,000 requests / 20 min execution / 52 concurrent in 5 min; CreateMultiple/UpsertMultiple on all custom tables; standard-table bulk rolls back on any error.
- ADR-012 is frontend packages only (not relevant to `Spaarke.Rules`).

## Done in v0.5 (2026-12-07, late): owner's two new points, now D-DK-27 / D-DK-28 awaiting owner review

Owner raised:
1. Rules and task relationships must use **codes, not subject text** (legacy matched on Activity name). Evidence: `sprk_EventType_Ref` already has `sprk_EventTypeCode`; `sprk_event` has `sprk_eventtypecode` text + `sprk_eventset` lookup (`sprk_EventSet`: name + parameters; usage unchecked). Plan: §6.1a "Identity by code": action/task type codes in a versioned catalog, labels firm-renamable, rules + closure groups + block membership reference codes only.
2. Chained triggers vs creating all tasks at case setup. Plan §8.8: hybrid. Create now what is computable on the current path (all tiers of a block, long-lead statutory dates like PCT 30-month); show the rest as a **projected timeline computed on read** (no rows); branch tasks created only when an **Action** records the branch; triggers are Action codes, not task completions (a confirm close records an Action). Estimate rows for full upfront generation vs hybrid with the §15.1 reference firm.

## Done in v0.5.2 (2026-12-07, owner)

- Owner: "never on Task completion" was too absolute (TM renewal completed → next renewal). §8.8 revised: Task types declare a **completion Action** per outcome (§6.7); triggers stay Action type codes; closure-group / not-applicable closes start nothing; quick close records it automatically; anchor usually the asset date (term expiry), not the completion date; undo retracts. Cycles after the next one are created by the previous cycle's completion Action, never by horizon.
- Owner: AI mapping of emails/documents → **§9.0a AI signal interpreter** (D-DK-30): maps to Action type code + right + base date + facts (never to a rule); closed candidate set; engine's expected next steps as prior; per-type calibrated thresholds; R1 never green, always human-confirmed; learns from human confirmations only (like `AffinityConfirmationRecorder`); JPS Action behind a PublicContracts facade (like `ICommunicationTriageAi`).
- IP module session reports design v0.4 + spec.md (fb44f24467, 865d42d38a); its §11.1 changes still to be checked against this §5.3 / §8.6.

## /design-to-spec done (2026-12-07)

- `spec.md` written: R1 = Phases 0–2, 40 FRs, 13 NFRs, 12 unresolved questions (U-01 executor seams is the Step 5 reuse question). `notes/reuse-scan.md` written.
- Owner answers: Phases 0–2; rule content in this repo (`content/docketing/`); no counsel gate (dev + demo ASAP); USPTO public APIs (ODP + TSDR) first, yellow. Assumptions A1–A8 accepted (signing deferred, top-10 not an R1 criterion, synthetic corpus, owner provides perf env, fixtures until IP tables exist).
- design.md §16.2 hot-path declaration uses non-template tags (`bff-api`, `spaarke-ai`); spec has the normalized copy.

## Coordination (2026-12-07)

- Onboarding R1 now loads the OLD DOCKET (migrated sprk_event, sprk_source=Migration, sprk_legacytypelabel) plus a signed legacy docket crosswalk; design §8.4 step 5 and FR-25 updated. Answers sent: crosswalk targets event types now, Task type codes + ruleKey/memberKey once the first US release bundle exists; build identity = same bulk-work profile, decided by Phase 0 M5 / D-DK-19; WP-7 amendment + invariant-registry contract REVIEWED and answered 2026-12-07 (Q-R1: bulk entry + new EngineRun principal; agree in principle, conditional on amendment scope covering engine runs; see spec U-07 status). Onboarding applied both conditions (contract rev. 2, verified). Engine = 5 is our schema task's; owners come through the BFF batch owner route. Still open: field-mapping-r1's review and the owner's approval of the amendment.
- IP session task 001 waits on the OWNER's OK to create spike tables in dev and delete them after.

## IP module alignment (2026-12-07)

- Owner adopted IP review R-01 to R-04 (identity discriminator, wizard-run idempotency + duplicate check, route-completed closed reasons + National phase stage, Planned-right approval facts). Design §8.6 idempotency key updated. IP v0.4.2 / fact contract v1.1.0 pushed (7c78ecd0ee): identity key office + IP type + number + discriminator (BASE/UP/C09/D3/R2); wizard key run id + parent + purpose + office (+class/design) (+ordinal). Adopted engine-side R-24 to R-27 (design §5.3, §8.4, §8.6, §12, §14.2; FR-25).
- Fact-contract asks (milestone Actions, R17 facts, null distinction) wait for the IP owner's later review: spec U-15.

## Fable reviews (2026-12-07): all three folded in

- Legacy rules → design §12.1 + spec (63b626eafa). Helios IP records → relayed; R-01..R-04 adopted by IP; R-24..R-27 adopted here (a2b8539bf7). Helios docketing → design §12.2, §6.2 + spec FR-01/02/04/05/14/17/18/21/25/26/29/33, NFR-05.
- New owner questions: U-13 (historical dockets), U-14 (contentious + domain scope). U-15 waits on the IP owner.
- Tell the owner: Helios tree has hard-coded credentials at six locations (review lists locations only).

## U-01 resolved (2026-12-08)

- Owner: use the existing seams (Decide lane `DecisionCommitService` + `DecisionActionCatalog` for decision closes; `IActionSeam` + `IEventsCapability` for Auto). Spec Owner Clarifications updated. Next: `/project-pipeline spaarke-rules-engine-r1`.

## Next action

Owner (2026-12-07): keep ALL Phase 0 spikes (spec unchanged on that), and approved Fable reviews to fully vet both projects. Three Fable agents running (2026-12-07), output in notes/: review-legacy-rules-2026-12.md (legacy rule DB vs schema/triggers/facts/signal map/US pack sizing), review-helios-docketing-2026-12.md (Helios DocketEngine/IDE/annuity/holiday/intake/volume), review-helios-records-for-ip-module-2026-12.md (for the IP module; relay to its session). Legacy DB decoded to JSON in session scratchpad legacy-json/ (skip tblAppToken/tblUserInfo/Sessions). Then: fold findings into design.md + spec.md, answer U-01, run /project-pipeline.
