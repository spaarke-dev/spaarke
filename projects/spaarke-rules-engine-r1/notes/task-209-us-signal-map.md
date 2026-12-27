# Task 209 - US signal map and fixtures (draft - not counsel-verified)

Status: complete (2026-12-08). All content is `authored-draft`, every entry capped at yellow, nothing `verified`.

## What shipped

| Area | Files |
|---|---|
| Signal maps | `content/docketing/signal-map/US-PAT.json` (51 entries: 1 form number, 11 Office-generated and 15 applicant document codes, 14 ODP transaction event codes, 10 titles) and `US-TM.json` (16 entries: 9 notice titles, 6 TSDR entry wordings, 1 Madrid cancellation title) |
| Feed fixtures | `tests/fixtures/docketing/signals/odp/odp-documents-us-pat.json` (40), `odp/odp-transactions-us-pat.json` (23), `tsdr/tsdr-prosecution-history-us-tm.json` (13), `email/email-signals-us.json` (21), each with its expected Action code, base date and confidence, or the reason it must resolve to nothing |
| Corpus tables | `email/corpus-expectations.json` (the 18 corpus Action types read against the catalogs; titles that stay unresolved), `unreachable-triggers.json` (trigger Actions no signal can reach, with reasons) |
| Test | `tests/unit/Spaarke.Rules.Tests/SignalMap/UsFixtureTests.cs` (11 tests, two must-fire controls) |

Every entry lists at least one fixture (FR-29) and the test proves each listed fixture resolves to that entry. Entries carry `migratedFrom` when the task 004 draft had the same value, and a `citation` for the codes that were checked against a published list.

## Verification of the codes (constraint from task 012)

| Group | Source | Result |
|---|---|---|
| Applicant document codes (A..., A.NE, ELC., A.QU, PEFR, RCEX, N/AP, AP.B, APRB, IFEE, OATH, IDS, 371P, ACPA, DCPA) | USPTO Patent Center document-code list of 27 April 2022 | confirmed |
| Transaction event codes (MCTNF, MCTFR, MCTRS, MABN2, APEA, A..., A.NE, ELC., A.QU, RCEX, N/AP, AP.B, APRB, IFEE) and the document codes CTNF, CTFR, CTRS | Patent Examination Research Dataset, Appendix B (event code tables) | confirmed as event codes; CTNF/CTFR/CTRS are mapped as document codes on the same evidence |
| Form PTOL-85 | MPEP 1303 ("Notice of Allowance and Fee(s) Due" is PTOL-85) | confirmed |
| ABN5, ABN, CTEQ, M905, 371.FEE.M923, NTC.MISS.PRT | Office-generated IFW codes; no current published list was reachable. ABN5 is the corpus code (task 012 README marks it unconfirmed); the others come from the task 004 draft, where they were in legacy production use | unconfirmed (G209-04); a wrong code is a silent miss, never a wrong Action |
| NOA (document code) | the corpus label and the draft; the same notice is PTOL-85 (confirmed above) | in use, not on a list I could reach |
| TSDR entry wording, Madrid cancellation title | the TSDR and WIPO documentation pages returned nothing readable | unverified (G209-05) |

The ODP and TSDR data dictionaries could not be retrieved, so the feed fixtures are synthetic, written from the documented field names (`documentBag.documentCode/officialDate`, `eventDataBag.eventCode/eventDate`, `prosecutionHistory.entryDescription/entryDate`), and say so in `shapeNote`.

## Coverage of the trigger Actions (25 triggers in rules/US)

Reachable (17): US.PAT.OA.NONFINAL.MAILED, OA.FINAL.MAILED, OA.RESTRICTION.MAILED, OA.QUAYLE.MAILED, MISSINGPARTS.MAILED, 371.FORMALITIES.MAILED, NOA.MAILED, APPEAL.EXAMINER_ANSWER.MAILED, ABANDONED.NOTICE, APPEAL.NOTICE.FILED, US.TM.OA.ISSUED, OA.FINAL.ISSUED, NOA.ISSUED, ABANDONED.NOTICE, PUBLISHED (TSDR entry only), MADRID.IR.CANCELLED, ASSET.REGISTRATION.RECORDED.

Unreachable (8, listed with reasons in `unreachable-triggers.json`, and the test fails if the list and the rules disagree either way): ASSET.FILING.RECORDED, ASSET.NATIONAL_PHASE_ENTRY.RECORDED, US.PAT.GRANTED, US.DES.GRANTED (milestones whose dates come from the application record), US.DES.HAGUE.IR.PUBLISHED (WIPO Hague source, no verified code), US.PAT.MAINT.FEE.PAID, US.TM.RENEWAL.FILED, US.TM.S71.TENTH_YEAR.FILED (completion Actions recorded when a person completes the Task).

Closing Actions reachable from applicant codes: OA.RESPONSE.FILED, OA.AFTER_FINAL.RESPONSE.FILED, RESTRICTION.RESPONSE.FILED, QUAYLE.RESPONSE.FILED, MISSINGPARTS.RESPONSE.FILED, RCE.FILED, APPEAL.NOTICE/BRIEF/REPLY_BRIEF.FILED, ISSUE_FEE.PAID, OATH.FILED, IDS.FILED, PCT_US_ENTRY.FILED, US.DES.CPA.FILED. Not reachable and not listed as triggers: PRIORITY_CLAIM.FILED, PROV.CLAIMING_APPLICATION.FILED (no code identifies them), PETITION.ABANDONMENT_WITHDRAWAL.FILED (PET.OP does not say what the petition asks), the TM filing and lapse Actions.

## Decisions and deviations

| Id | Decision |
|---|---|
| D209-1 | **The corpus is not renamed.** The task 012 constraint says to rename the corpus folder, `actionTypeCode` and ids together when task 205 renames a code. Only one corpus code differs from the catalog in a way a rename would fix (US.TM.OA.NONFINAL.ISSUED is US.TM.OA.ISSUED), but `tests/eval/docketing-extraction/**` (task 013 recordings), the corpus README, `NTC-NEG-LOOK-003.json` and `validate_corpus.py` (which reads `code.split('.')[1]` for the folder and ipType rule) all use the corpus codes. A translation table (`email/corpus-expectations.json`) carries the difference, and a ratchet test fails when a corpus code that has no catalog Action gets one. Owner: rename later in one task together with 013's recordings, or keep the table. |
| D209-2 | **Grant, filing and national-stage dates are not mapped from notices.** A milestone Action writes its base date to the asset (`recordsFact`). The filing receipt, issue notification and grant recordation event carry the date of the notice or of the recordation, not the asset date; mapping them would write wrong dates and so wrong maintenance and term deadlines. The registration certificate is mapped (its date is the registration date; `documentDate`), as are the TSDR "registered" entry (`transactionDate`). |
| D209-3 | **Mailing events only in the transaction channel.** CTNF/CTFR/CTRS are counting events; MCTNF/MCTFR/MCTRS are the mailings. Mapping both would record one Office action twice, the first on the wrong date. The document codes CTNF/CTFR/CTRS are mapped in the document channel. A poller that reads both documents and events still sees one notice twice; de-duplication by Action type and date is the poller's job (hand-off to the feed tasks). |
| D209-4 | **Overlap between the two maps.** The release check treats a signal that names no IP type as matching both areas, so a title in both US-PAT and US-TM would be ambiguous (RV112). Two titles are shared by the corpus: "Final Office Action" and "Notice of Abandonment". They are mapped in neither (G209-02), and the corpus items carrying only these titles are listed as needing the AI interpreter or an asset match. |
| D209-5 | **Draft entries not carried.** The task 004 draft has 416 entries; 17 named a catalog Action. 13 are carried. Not carried: SA.. (a supplemental amendment is not a complete reply, so mapping it to OA.RESPONSE.FILED could close an Office-action deadline wrongly), REQ.MIS.PARTS (a request, not a reply to the notice), PEFRREISS (reissue notice, not missing parts), ANE.I (unknown code); G209-03, owner question. The other draft entries name legacy `ACTION.*` codes that no catalog defines and are not carried; the 10 duplicate signals (CM-2) are therefore resolved by dropping the unmapped sides, except ACPA, which now maps once to US.DES.CPA.FILED. CTEQ, M905, APEA and 371P were re-mapped from legacy ACTION.* codes to the catalog Actions they correspond to. |

## Gap decisions for the owner

| Id | Gap |
|---|---|
| G209-01 | The base-date enum has no value for a date stated in the document body. A notice of publication is dated the day it is sent, but the opposition period counts from the Official Gazette publication date in the body; a filing receipt is dated the day it is sent, not the filing date. Both stay unmapped. Fix: a base date taken from a declared fact (for example `fact:publicationDate`), then map "Notice of Publication" to US.TM.PUBLISHED. The TSDR entry PUBLISHED FOR OPPOSITION is mapped meanwhile (its date is the publication date). |
| G209-02 | Titles shared by a patent and a trademark notice cannot be mapped while IP type is unknown when the map runs (design 9.1). |
| G209-03 | Legal reading of legacy closers: SA.., REQ.MIS.PARTS, PEFRREISS, ANE.I. |
| G209-04 | Office-generated document codes not confirmable against a published list (see the verification table). |
| G209-05 | TSDR entry wording and the Madrid cancellation title unverified against live TSDR and WIPO material. |
| G209-06 | The schema's code pattern (`^[A-Za-z0-9][A-Za-z0-9_./-]*$`) cannot hold a code with `=`, so the notice-of-allowance events `N/=.` and `MN/=.` cannot be mapped. The NOA document code and PTOL-85 cover the notice. Fix: allow `=` in the pattern (schema change, task 104/115 owner). |
| G209-07 | Milestone Actions and completion Actions have no signal (see coverage). The grant-recordation event PGM/ and the 371 completion event 371COMP exist, but whether their dates equal the grant date and the national-stage entry date is not verified; a wrong date would shift every maintenance fee. Owner: confirm, then map with `transactionDate`, restricted by `filingTypeCodes` so a design never reaches US.PAT.GRANTED. |
| G209-08 | Catalog Actions the corpus and the feeds name that no catalog defines (not invented here): advisory action (CTAV, MCTAV; the corpus code ADVS is probably CTAV), issue notification (ISSUE.NTF, WPIR), filing receipt (APP.FILE.REC, FLRCPT.O), maintenance-fee reminder, trademark suspension notice, trademark post-registration Office action (G207-03). Suggested codes: US.PAT.OA.ADVISORY.MAILED, US.PAT.ISSUE.NOTIFICATION, US.PAT.FILING.RECEIPT, US.PAT.MAINTFEE.REMINDER.MAILED, US.TM.SUSPENSION.NOTICE, US.TM.POSTREG.OA.ISSUED. Also: `US.PAT.MISSINGPARTS.MAILED` is scoped PATENT only in the catalog while the rule covers designs (G208-14), so a design's missing-parts notice stays unresolved until the catalog scope is widened. **2026-12-26 (#4704):** the first three codes now exist in the migrated draft catalog, which the full draft release includes, but still not in the curated catalog. Their signal map entries wait: each code starts a migrated draft rule that nobody has confirmed (US-PAT-L55, L491, L91, L540). |
| G209-09 | "Offc Action Outgoing" is the USPTO title of both a non-final and a final action; it is mapped to US.TM.OA.ISSUED (the corpus label). Both carry the same 3-month period, but only the final one offers an appeal; a person confirms (yellow). |
| G209-10 | US.DES.HAGUE.IR.PUBLISHED needs a WIPO Hague feed signal; none is verified and the source belongs to a WO map. |

## Results

- `validate content/docketing`: 46 rules, 5 catalogs, 2 signal maps, 3 parameter sets, 0 errors, 0 warnings.
- `analyze --with-validator --stage publish --ip-filing-types sprk_ipfilingtype_ref.json`: 0 errors, 7 warnings (the 7 of the baseline: SA131 and SA211 on PAT-MAINT, PAT and DES rules; none on a signal map); no unknown-code finding.
- `golden content/docketing`: rule golden 46 files, 229 cases for 46 of 46 rules, 0 failed; fact golden 275 evaluations, 0 failed; 0 errors, 0 warnings (the maps are not an input of golden).
- `dotnet test tests/unit/Spaarke.Rules.Tests`: 2519 passed, 0 failed (baseline 2508 + the 11 new tests). `dotnet test tests/unit/Spaarke.Rules.Cli.Tests`: 145 passed.
- Before/after proof: with the CTNF document-code entry redirected to US.PAT.OA.FINAL.MAILED, 3 of the 11 tests fail (feed fixtures, corpus positives, and the control that expects the broken-map failures); restored, 0 fail. The maps and fixtures are generated by a scratch script outside the repo and committed as plain JSON.
- A later run of the test project was blocked by a concurrent edit of `Timeline/ProjectionRun.cs` and `Timeline/TimelineMilestoneTests.cs` (wave 4b fix A, another agent): build errors CS8858 and CS0103 there, none in the files of this task. The citation locators of the maps were corrected after the full run (Appendix B table names); that change touches text only. When the build settled, `validate` passed again (0 errors, 0 warnings) and the SignalMap tests were re-run on the final files: 112 passed, 0 failed (the 11 new ones included).

## Hand-offs

- **Main session:** TASK-INDEX.md status cell for 209 (`✅ [done]`) and the drift check, not done here by dispatch rule.
- **Catalog owners (205, 207, 208):** G209-08 codes; the PATENT-only scope of MISSINGPARTS.
- **Schema owner:** `=` in the code pattern (G209-06); a body-derived base date (G209-01).
- **Feed tasks (poller):** de-duplication of a document and an event for one filing (D209-3); the adapters used by the test are the contract the poller must build (code and date fields in each fixture's `adapter`).
- **IP / owner:** G209-07 grant and 371 dates; corpus rename (D209-1).
- **Verification:** G209-04 and G209-05 need a person with TSDR/ODP access before publish.

rework: none - task 209
