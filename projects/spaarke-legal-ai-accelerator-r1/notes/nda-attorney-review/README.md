# NDA playbooks: drafts for attorney review (2026-12-06)

Status: **DRAFT.** Spaarke Legal Engineering wrote everything in this folder on 2026-12-06. No attorney
has approved any of it. Nothing here is wired into a skill, the BFF or a build. The approved files
move to `src/accelerators` by PR after review (see "After approval").

## Files

| File | What it is |
|---|---|
| `Spaarke NDA – Mutual v1.3 (draft).md` | The current mutual standard (`src/accelerators/practices/nda/positions/Spaarke NDA – Mutual v1.2.md`) with model language added to every topic that lacked it, and `If missing` added to six topics. **No position changed**: Preferred, Fallback, Prohibited / escalate, Rationale and Priority are identical to v1.2 (checked by diff, below). Header: Version `1.3-draft`, Effective 2026-12-06, draft status. |
| `Spaarke NDA – Receiving v1.0 (draft).md` | New one-sided baseline for a party that only receives. 20 topics: the four topics that apply to mutual and disclosing only (`nda.one-sided-carveouts`, `nda.reverse-engineering`, `nda.data-use-licence-back`, `nda.trade-secret-preservation`) are omitted, as `topics.yaml` requires. |
| `Spaarke NDA – Disclosing v1.0 (draft).md` | New one-sided baseline for a party that only discloses. All 24 topics. |
| `README.md` | This file. |

All three files follow `src/accelerators/core/shared-references/playbook-format.md` and parse with
`playbook_parse.py` (exit 0). The titles end in `v1.3-draft` / `v1.0-draft` so that the parser's
`standards_line` names the version once; on approval they become `v1.3` / `v1.0`.

## Drafting basis

- All wording, positions and model language are original Spaarke Legal Engineering text. No third-party
  text was copied or adapted. oneNDA and any non-commercial, ShareAlike or AGPL source were not used.
  Common Paper informed structure only, as it already did for the v1.2 baseline (`sources.md`).
- Where a one-sided clause builds on existing v1.2 Spaarke text (the reverse-engineering sentence and
  the trade-secret proviso of the term clause), that text is our own.
- The DTSA notice paraphrases the immunity in 18 U.S.C. 1833(b) (a U.S. statute, public domain) in our
  own words. See question 2.
- Defined terms used throughout: "Confidential Information", "Disclosing Party", "Receiving Party",
  "Purpose", "Representatives", "this Agreement". In the mutual playbook these roles apply to each
  party whenever it discloses or receives, so every obligation runs both ways; clauses that speak of
  both parties at once use "each party" or "either party".
- Positions in the one-sided files favour the represented side but stay commercially reasonable for
  U.S. standard commercial discussions (not M&A), Delaware default.

## Model language by topic

Legend: **existing** = already in v1.2; **drafted** = new in this folder; **n/a** = no model language: the playbook leaves the field out (writing `Model language: n/a` would parse as literal clause text, issue #3812).

Reasons for n/a (the same three topics in every file):
- `nda.residuals`: the Preferred position is that no residuals clause exists; the fix is to delete a
  clause, so there is nothing to insert. (Receiving: Preferred accepts absence or a narrow clause
  offered by the other side, so we never ask for one.)
- `nda.non-solicit`: the Preferred position is that no non-solicit or non-compete exists; the fix is
  deletion.
- `nda.housekeeping`: business confirmations (dates, names, signatories). The review comments and does
  not edit.

### Mutual v1.3 (24 topics: 7 existing, 14 drafted, 3 n/a)

| Topic | Model language | If missing |
|---|---|---|
| nda.definition-unmarked | existing (fragment, see question 3) | — |
| nda.oral-disclosure | drafted | — |
| nda.exclusion-prior-possession | drafted | — |
| nda.exclusion-independent-development | existing (fragment) | — |
| nda.exclusion-third-party | drafted | — |
| nda.one-sided-carveouts | drafted | — |
| nda.purpose-limited-use | existing (fragment) | — |
| nda.representatives | existing | — |
| nda.compelled-disclosure | existing | existing |
| nda.reverse-engineering | existing | existing |
| nda.copying-and-breach-notice | drafted | — |
| nda.data-use-licence-back | drafted | — |
| nda.no-licence-no-warranty | drafted | — |
| nda.return-destruction | drafted | added |
| nda.residuals | n/a (absence preferred) | — |
| nda.term | existing (fragment) | — |
| nda.non-solicit | n/a (absence preferred) | — |
| nda.remedies | drafted | added |
| nda.whistleblower-dtsa | drafted | added |
| nda.trade-secret-preservation | drafted | added |
| nda.assignment | drafted | added |
| nda.governing-law-venue | drafted | added |
| nda.confidentiality-of-agreement | drafted | — |
| nda.housekeeping | n/a (comment only) | — |

### Receiving v1.0 (20 topics: 17 drafted, 3 n/a)

| Topic | Model language | If missing |
|---|---|---|
| nda.definition-unmarked | drafted | — |
| nda.oral-disclosure | drafted | — |
| nda.exclusion-prior-possession | drafted | yes |
| nda.exclusion-independent-development | drafted | yes |
| nda.exclusion-third-party | drafted | yes |
| nda.purpose-limited-use | drafted | — |
| nda.representatives | drafted | yes |
| nda.compelled-disclosure | drafted | yes |
| nda.copying-and-breach-notice | drafted | — |
| nda.no-licence-no-warranty | drafted | — |
| nda.return-destruction | drafted | — |
| nda.residuals | n/a (absence or an offered narrow clause accepted) | — |
| nda.term | drafted | yes |
| nda.non-solicit | n/a (absence preferred) | — |
| nda.remedies | drafted | — |
| nda.whistleblower-dtsa | drafted | yes |
| nda.assignment | drafted | — |
| nda.governing-law-venue | drafted | yes |
| nda.confidentiality-of-agreement | drafted | — |
| nda.housekeeping | n/a (comment only) | — |

### Disclosing v1.0 (24 topics: 21 drafted, 3 n/a)

| Topic | Model language | If missing |
|---|---|---|
| nda.definition-unmarked | drafted | — |
| nda.oral-disclosure | drafted | — |
| nda.exclusion-prior-possession | drafted | — |
| nda.exclusion-independent-development | drafted | — |
| nda.exclusion-third-party | drafted | — |
| nda.one-sided-carveouts | drafted | — |
| nda.purpose-limited-use | drafted | — |
| nda.representatives | drafted | — |
| nda.compelled-disclosure | drafted | yes |
| nda.reverse-engineering | drafted (extends the v1.2 sentence) | yes |
| nda.copying-and-breach-notice | drafted | yes |
| nda.data-use-licence-back | drafted | — |
| nda.no-licence-no-warranty | drafted | — |
| nda.return-destruction | drafted | yes |
| nda.residuals | n/a (absence preferred) | — |
| nda.term | drafted (reuses the v1.2 trade-secret proviso) | — |
| nda.non-solicit | n/a (absence preferred) | — |
| nda.remedies | drafted | yes |
| nda.whistleblower-dtsa | drafted | yes |
| nda.trade-secret-preservation | drafted | yes |
| nda.assignment | drafted | yes |
| nda.governing-law-venue | drafted | yes |
| nda.confidentiality-of-agreement | drafted | — |
| nda.housekeeping | n/a (comment only) | — |

## Questions for the attorney

1. **Term drift.** The older skill baseline (`positions/baseline-mutual.md`, v0.1.0) protects disclosures
   for **3 years** after disclosure (fallback 2 years). The current standard v1.2, and therefore v1.3,
   says **2 years** (fallback 18 months). Which is right for the mutual standard? The one-sided drafts
   assume Disclosing 3 years (fallback 2) and Receiving 2 years (fallback 3, escalate above 5).
2. **DTSA notice.** v1.2 marks applicability `[verify]` per party type. The notice matters only where an
   individual (employee, contractor or consultant) is bound; the model language gives it to "any
   individual bound by this Agreement" so it is harmless between companies. Please confirm (a) whether
   the notice belongs in company-to-company NDAs at all, (b) whether the paraphrase is adequate or the
   clause should track the statute more closely or cross-reference a policy document, and (c) whether
   the `If missing` trigger ("binds an individual") is the right test.
3. **Fragment-style model language.** Four v1.2 entries are fragments meant to be spliced into an
   existing sentence (definition-unmarked, exclusion-independent-development, purpose-limited-use,
   term). All new entries are full sentences. Should the fragments become full clauses (the
   definition-unmarked one in particular cannot be inserted where the agreement has no definition)?
   They were left unchanged in v1.3 because this round was not to alter existing text.
4. **Spelling in inserted text.** The playbooks use British spelling ("licence", "unauthorised",
   "analyse", "anonymised"), and the existing v1.2 model language does too. The text is inserted into
   U.S. agreements. Switch inserted clause text to U.S. spelling?
5. **Mutual remedies wording.** The mutual model language says "the Disclosing Party may seek" relief;
   in a mutual NDA that means whichever party disclosed. Acceptable, or prefer "either party may seek"?
6. **Mutual derived data and AI training.** The Disclosing draft expressly bars using information to train
   machine-learning or AI models. The mutual v1.3 text does not, to avoid changing the v1.2 position.
   Add it to the mutual standard in the next version?
7. **Receiving positions to confirm:** marking-based definition with a 30-day written designation as
   Preferred; independent development without a records requirement; a knowledge standard for the
   third-party exclusion; no notice for routine regulatory examinations; residuals Preferred allows a
   narrow clause offered by the other side; exclusive Delaware venue as Preferred.
8. **Disclosing positions to confirm:** 15-day return with officer certification; contemporaneous written
   records for the prior-possession and independent-development exclusions (and "no access" personnel
   for independent development); a one-sided assignment clause; the injunctive-relief carve-out to any
   competent court; pre-signing disclosures inside the definition.
9. **Priorities.** Some one-sided priorities differ from v1.2 (for example Disclosing reverse-engineering
   and remedies High; Receiving residuals Medium, compelled disclosure High). Please confirm.

## Checks run (2026-12-06)

- `topics.json` generated from `topics.yaml` into `%TEMP%\nda-topics.json` (same `yaml.safe_load` → `json.dumps` as `build_accelerator.py`), not into the repo.
- `C:\Python313\python.exe -B src\accelerators\core\engines\playbook_parse.py "<file>" --topics %TEMP%\nda-topics.json`: exit 0 for all three; no silent topics; Mutual 24 topics, Receiving 20, Disclosing 24.
- v1.2 vs v1.3 with the two header lines and every `Model language` / `If missing` line removed: identical (170 lines each).

## After approval

1. **v1.3 becomes the standard.** Replace `src/accelerators/practices/nda/positions/Spaarke NDA – Mutual v1.2.md`
   with v1.3 (title `v1.3`, Version `1.3`, attorney-approved status). This needs coordination: the BFF
   keeps a byte-identical copy of the mutual standard (D7-1), so both copies change in the same PR and the
   parity check must pass.
2. **Side baselines into `src/accelerators`** by PR to master: add the Receiving and Disclosing playbooks
   under `src/accelerators/practices/nda/positions/` with final names and approved status.
3. **Skill wiring for side baselines.** The standards protocol today ships only `baseline-mutual.md` and
   applies it to every side. Wire the side baselines so a receiving or disclosing review uses its own
   baseline, and update the provenance line. Note: the Copilot agent instructions
   (`practices/nda/agent/nda-review.instructions.md`) stop when a playbook has fewer than 24 topics; the
   Receiving playbook has 20 by design, so that check must become side-aware.
4. **`Model language: n/a` handling.** `playbook_parse.py` maps `n/a` to empty for Fallback, Prohibited,
   If missing and Rationale, but not for Model language: the parsed value is the literal string `n/a`.
   Before these files ship, either make the parser treat `n/a` as empty for Model language too or drop
   the n/a lines, so no consumer inserts "n/a" as clause text.
5. **Release gate C1c.** Approved model language for every topic and the side baselines are inputs to
   C1c; re-run the NDA evals against the approved files before the gate is signed off.
