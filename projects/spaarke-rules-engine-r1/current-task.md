# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-07 (design session). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1` (from master 7639101098).

## Active work

Design phase: `design.md` v0.3.2 under owner review. No spec or tasks yet. Design files committed on the work branch.

## Files (committed on `work/spaarke-rules-engine-r1`)

- `design.md`: v0.3.2 (split storage §5.1, docket build §8.4, interactive path §8.5, families §8.6, volume method §15.1)
- `notes/input-ip-docketing-design-v0.2.md`: owner's v0.2 input (copy from Downloads)
- `notes/codebase-seams-inventory.md`, `notes/legacy-ip-rules-inventory.md`, `notes/research-microsoft-platform-2026-12.md`, `notes/research-rules-ai-ipdata-2026-12.md`: evidence, 2026-12-07
- `current-task.md` (this file)

## Owner decisions taken (2026-12-07)

- Fold in: official library as signed release bundles + organization rules in the policy store (D-DK-14 revised); docket build mode for onboarding imports of 10,000s of records; Phase 0 volume sizing method. Done in v0.3.1.

- v0.3.2 (same day): interactive in-request path (§8.5), family creation via Field Mapping Framework + purpose key (§8.6, D-DK-23), lifecycle-split volume model (§15.1, D-DK-21). Owner input: tens of thousands of matters, most granted/closed; past throttling came from plugins/flows; users expect fast task generation; families copy fields parent→children (e.g. PCT national entry).

- Owner reference firm (mid-sized): TM 90k/10k/50k/30k, patents 40k/10k/20k/10k, designs 8k/2.5k/2.5k/3k (total/active/in force/closed) = 138k assets. In §15.1; profiles rescaled to ~15k / ~140k / 300k+.

## Open owner questions (design.md §17, bold = before /design-to-spec)

- D-DK-14 (split storage: now recommended), D-DK-16 (IP rights data model as a separate project), D-DK-20 (content repo for official packs), D-DK-01 (rule content provenance/licensing; legacy set vs Helios DocketEngine/Anaqua), D-DK-07 (initial jurisdictions), D-DK-21 (volume targets: profiles 2k/20k/80k assets, onboarding SLA).

## Key facts not to re-derive

- Policy store (`sprk_policy`/`sprk_policyversion`/`sprk_ruleset`/`sprk_procedure`) exists; `sprk_policydomain` Docketing = 100000002 reserved (D-26). Readers filter domain server-side (`RuleDomains.AddOntologyPolicyAllowlist`). Required ontology columns: `sprk_lane`, `sprk_subjecttype`, `sprk_proposedaction`. `sprk_rulebody` max 100,000 chars.
- eBilling note `projects/ebilling-r1/notes/research/rule-engine-first-principles.md`: one rules system, workload-specific evaluators. Docketing is the third strategy.
- Dataverse service protection (Learn, verified 2026-12-07): per user per web server, 6,000 requests / 20 min execution / 52 concurrent in 5 min; CreateMultiple/UpsertMultiple on all custom tables; standard-table bulk rolls back on any error.
- ADR-012 is frontend packages only (not relevant to `Spaarke.Rules`).

## Next action

Owner review of the bold §17 decisions (D-DK-16, D-DK-20, D-DK-01, D-DK-07, D-DK-23, D-DK-21), then `/design-to-spec`.
