# Current task — spaarke-ip-module-r1

> State, not history. Last checkpoint: 2026-12-07. Worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`, branch `work/spaarke-ip-module-r1` (from master 7639101098). Not pushed.

## Active work

Design phase complete: `design.md` v0.4. **The owner decided every §14 item (D-IP-01 to D-IP-14) on 2026-12-07.** No spec, no tasks. Next is `/design-to-spec`. Sibling `spaarke-rules-engine-r1` (branch `work/spaarke-rules-engine-r1`, design v0.4) must take in this design's §11.1 fact-contract changes; that session edits its own document.

## Files

- `design.md` v0.4
- `spec.md` (R1 scope phases 0–3), `notes/reuse-scan.md`
- `notes/phase0-helios-column-inventory.md`: Helios columns mapped onto the design (width test passed)
- `notes/research-ip-record-architecture-2026-12.md`, `notes/codebase-record-structure-inventory.md`, `notes/helios-ip-record-structure-inventory.md`

## Decisions (all 2026-12-07, owner)

- D-IP-01: one `sprk_ipright` per office with a type. D-IP-02: not a matter type. D-IP-03: family always. D-IP-04: one `sprk_iprenewal`.
- D-IP-05: the **family is the core record** (access anchor). The right is an intermediate record carrying the `sprk_regardingipfamily` stamp, so the one hop is unchanged.
- D-IP-06 (revised by owner): **no generic party table**. `sprk_ipinventor` (not a contact), `sprk_ipinventorlink`, `sprk_ipownership`, and organisation lookups for agent, annuity provider and billing party.
- D-IP-12 (revised by owner after Helios pain): the user picks **type, office and one filing type** (`sprk_ipfilingtype_ref`), which carries hidden route, kind and subtype codes. There are 47 filing types for the US + international routes + generic national entries (§5.5.4), and the status is lifecycle + stage + closed reason (§5.5.5).
- D-IP-07 to D-IP-11 accepted as recommended.
- v0.4 owner review: renewals are calculated only by the rules engine (no renewal rules here, §9.1); the shape comparison is cut to a rationale (§4.2); D-IP-13 numbering (§5.7) is a family token pattern + `{family}-{office}{seq:2}{suffix}`, fixed numbers, an admin renumber that keeps an alias, and imports that keep legacy numbers; D-IP-14 single-class offices give one right per class with a "filed together" link (§5.5.6).

## Key facts not to re-derive

- Helios rights: Spaarke holds them (owner 2026-12-07; rules engine D-DK-01). Schema, attribute lists and reference data (subtypes, treaties, country data, contact types) may be used here as draft seed, reviewed before shipping. Legal content (annuity rules, holidays) stays unverified until it has an official source and belongs to the rules engine.
- Column inventory: 300/182/148 custom attributes. Real type-specific counts are about 25/9/0, so `sprk_ipright` comes to about 95 custom columns.
- `CoreAncestorResolver` derives a child's stamp in one hop through an intermediate target's own root columns (as todo → communication → matter).
- No IP schema on master. No party table. No relationship table. ADR-024 typed lookups per parent.
- Dataverse: no union in views/FetchXML; one hierarchical self-relationship per table; alternate keys break on `/`.

## Next action

`spec.md` written and its six questions answered by the owner 2026-12-07 (R1 = phases 0–3; 28 FRs; no counsel gate; stub engine). Office-status mapping research (Fable) running → `notes/research-office-status-mapping-2026-12.md`, for owner review. Next: `/project-pipeline spaarke-ip-module-r1` (owner asked). Rules engine session: update its §5.3 / §8.6 for this design's §11.1 (hand-over note in the shared side-session notes folder).
