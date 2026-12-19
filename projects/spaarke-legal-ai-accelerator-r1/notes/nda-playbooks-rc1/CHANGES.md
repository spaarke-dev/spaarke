# NDA playbooks RC1: change log (2026-12-06)

Files in this folder, all written from `notes/nda-research/nda-clause-research-2026-12.md` ("the research"; section numbers below refer to it):

| File | Side | Topics | Clause text | `Model language: n/a` |
|---|---|---|---|---|
| `Spaarke NDA – Mutual v1.3.md` | mutual | 24 | 20 | 4 (one-sided carve-outs, residuals, non-solicit, housekeeping) |
| `Spaarke NDA – Receiving v1.0.md` | receiving | 20 | 17 | 3 (residuals, non-solicit, housekeeping) |
| `Spaarke NDA – Disclosing v1.0.md` | disclosing | 24 | 20 | 4 (one-sided carve-outs, residuals, non-solicit, housekeeping) |

Parse check (PowerShell, `%TEMP%\nda-topics.json` from `yaml.safe_load` of `topics.yaml` → `json.dump`; `C:\Python313\python.exe -B src\accelerators\core\engines\playbook_parse.py "<file>" --topics <json>`): exit 0 for all three, no silent topics, counts 24 / 20 / 24.

Applied to all three files: U.S. spelling in every field (topic ids unchanged, research §4 q4); every model-language entry is a complete clause (§4 q3); rationales cite only statutes and regulations the research read in full (level P: 18 U.S.C. §§ 1833(b), 1836, 1839; 6 Del. C. §§ 2001, 2007, 2708; 17 C.F.R. § 240.21F-17(a)) and name no cases; header `Status: Release candidate`, Effective 2026-12-06.

## 1. Mutual v1.3: differences from Mutual v1.2

"ML" = model language. v1.2 had model language on 7 topics, four of them fragments.

| Topic | Difference from v1.2 | Research |
|---|---|---|
| `nda.definition-unmarked` | Preferred adds "in connection with the Purpose" and "in any form". ML: fragment replaced by a full definition that also defines the Disclosing Party and Receiving Party roles | §3.1, §4 q3 |
| `nda.oral-disclosure` | Preferred restated as "no separate rule" (same substance). Prohibited adds: comment on a confirmation window under 30 days. ML added: one sentence that applies the definition to oral, visual and inspection disclosures without restating the test | §3.2 |
| `nda.exclusion-prior-possession` | Preferred: "can demonstrate ... rightfully knew or possessed" replaces "shown by its records". `If missing` added. ML added | §3.3 |
| `nda.exclusion-independent-development` | Preferred adds "as the recipient can demonstrate". ML: fragment replaced by a full exclusion | §3.4 |
| `nda.exclusion-third-party` | **Position:** Fallback is "knew or had reason to know" instead of "breach known to the recipient". ML added | §3.5 |
| `nda.one-sided-carveouts` | Fallback gains the mutual-feedback example; escalation sentence added. `Model language: n/a` (absence is the position) | §3.6 |
| `nda.purpose-limited-use` | Preferred: two-part care standard (own-information standard, reasonable-care floor) and "no disclosure except as permitted". Fallback: was n/a, now "solely for the Purpose; reasonable care". Prohibited adds a blank or open-ended Purpose. ML: fragment replaced by a full clause | §3.7 |
| `nda.representatives` | Preferred: "need to know for the Purpose", "no less protective", "compliance". ML: now defines Representatives, states the conditions and says a third-party tool provider is a Representative only if bound | §3.8, §5.1 |
| `nda.compelled-disclosure` | Preferred states the trigger. ML: mid-sentence text replaced by a full clause (trigger, "to the extent required", advance notice, cooperation, required portion only, stays confidential, no notice duty for protected reports) | §3.9 |
| `nda.reverse-engineering` | **Priority Medium → High.** Preferred covers "technology or materials provided as Confidential Information" and disassembling. Prohibited adds hardware and firmware, an express right to reverse engineer, and the escalation trigger. ML rewritten | §3.10, §4 q9 |
| `nda.copying-and-breach-notice` | Positions unchanged. ML added (optional insert; no `If missing`) | §3.11 |
| `nda.data-use-licence-back` | **Position:** Preferred adds the express bar on model training and on tools that train on or retain the information. Fallback "aggregated data ... to improve the services" replaced by a narrow mutual feedback clause. Any derived-data or aggregated-data license escalates. ML added | §3.12, §4 q6 |
| `nda.no-licence-no-warranty` | Preferred adds "each party keeps its rights"; Prohibited adds "or completeness". ML added | §3.13 |
| `nda.return-destruction` | Preferred: use stops at expiration or termination; return or destruction follows a written request (v1.2: "request or termination"); retention wording follows the model forms. `If missing` added. ML added | §3.14 |
| `nda.residuals` | Prohibited adds "escalate; do not negotiate wording". Rationale adds the freedom-to-operate alternative. `Model language: n/a` | §3.15 |
| `nda.term` | Preferred keeps 2 years but measures from expiration or termination (one end date), not from each disclosure. Fallback floor is now "not less than 1 year with the trade-secret tail" (was 18 months). Prohibited adds a comment-only note on perpetual obligations. ML: fragment replaced by a full term clause | §3.16, §4 q1 |
| `nda.non-solicit` | Preferred and Prohibited add no-hire; Fallback adds the unprompted-approach exception and "no bar on hiring"; Prohibited adds "covering all employees" and the California escalation; rationale gives the antitrust reason. `Model language: n/a` | §3.17 |
| `nda.remedies` | Preferred: "the Disclosing Party may seek equitable relief, including an injunction" (v1.2: "either party may seek injunctive relief"). Escalation of liquidated damages, indemnity and one-way fee-shifting added. `If missing` and ML added | §3.18, §4 q5 |
| `nda.whistleblower-dtsa` | Preferred and Prohibited add "no notice or consent". `[verify]` removed. `If missing` added with the refined trigger. ML added in two parts: reporting sentence (always) and the § 1833(b) notice (individual bound), tracking the statute | §3.19, §4 q2 |
| `nda.trade-secret-preservation` | Positions unchanged apart from wording. `If missing` and ML added; the clause is a savings sentence and leaves duration to the term clause | §3.20 |
| `nda.assignment` | Preferred names merger, acquisition or transfer of all or substantially all of the business or assets. `If missing` and ML added | §3.21 |
| `nda.governing-law-venue` | **Position:** exclusive state and federal courts with an equitable-relief exception (v1.2: non-exclusive); Delaware default only where a party has a Delaware connection; Fallback and Prohibited reworded. `If missing` and ML added | §3.22 |
| `nda.confidentiality-of-agreement` | Preferred adds "status" and "the terms of the NDA". Fallback added (disclosure in confidence to investors, lenders or acquirers). ML added | §3.23 |
| `nda.housekeeping` | Positions unchanged. Rationale adds three comment triggers. `Model language: n/a` | §3.24 |

Priority otherwise as v1.2. `nda.governing-law-venue` stays Medium (catalogue default High; §3.22 supports Medium).

## 2. Receiving v1.0: differences from the 2026-12-06 draft

| Topic | Difference from the draft | Research |
|---|---|---|
| `nda.definition-unmarked` | Preferred adds "disclosed for the Purpose". Prohibited reworded ("all information" with no qualifier and no Purpose link). ML: full definition with the 30-day designation rule, made subject to the oral-disclosure clause | §3.1 |
| `nda.oral-disclosure` | **Prohibited is now n/a:** "all oral disclosures protected" is redlined, not escalated. ML adds protection during the 30-day window | §3.2, §5.2 |
| `nda.exclusion-prior-possession` | Fallback names "can demonstrate" / "can document". Escalate only if the exclusion is refused | §3.3 |
| `nda.exclusion-independent-development` | **Preferred and ML add the freedom-to-operate sentence** with its no-breach proviso. Prohibited adds "proof by records only" and the escalation for deletion in the core field | §3.4, §5.2 |
| `nda.exclusion-third-party` | **Position:** "knew or had reason to know" replaces actual knowledge | §3.5, §4 q7(iii) |
| `nda.purpose-limited-use` | ML adds the no-disclosure limb; Prohibited adds the comment on a too-narrow Purpose | §3.7 |
| `nda.representatives` | **"Financing sources" removed** from the Representatives list. Fallback adds the professional-advisor exception | §3.8, §5.2 |
| `nda.compelled-disclosure` | Routine-examination sentence now applies only where the recipient or a Representative is subject to regulatory supervision. Trigger includes regulatory and supervisory authorities. Prohibited adds a too-narrow trigger and the escalation. ML adds "or its counsel advises" and the protected-report sentence | §3.9, §4 q7(iv) |
| `nda.copying-and-breach-notice` | Escalation limited to cost-shifting | §3.11 |
| `nda.no-licence-no-warranty` | Escalation for assignment of the recipient's developments stated; ML follows the model forms | §3.13 |
| `nda.return-destruction` | Preferred and ML add record-retention copies and "cease using at expiration or termination" | §3.14 |
| `nda.residuals` | **Preferred restated:** no residuals clause; freedom to operate comes from the independent-development topic. Escalate before the recipient proposes a residuals clause | §3.15, §4 q7(v) |
| `nda.term` | Obligations measured from expiration or termination (one end date); ML is a full term clause | §3.16, §4 q1 |
| `nda.non-solicit` | Prohibited adds "covering all employees" and the California escalation; Fallback adds the unprompted-approach exception | §3.17 |
| `nda.remedies` | Only liquidated damages, indemnity and one-way fee-shifting escalate; entitlement without proof and a bond waiver are redlined | §3.18 |
| `nda.whistleblower-dtsa` | As mutual; `[verify]` removed | §3.19 |
| `nda.assignment` | ML follows the model forms and adds the void and successors sentences | §3.21 |
| `nda.governing-law-venue` | Fallback adds exclusive courts with the equitable-relief exception. `If missing` covers the no-Delaware-connection case | §3.22, §4 q7(vi) |
| `nda.confidentiality-of-agreement` | Prohibited is redline-only | §3.23 |
| `nda.housekeeping` | Rationale adds the comment triggers | §3.24 |

Priorities as the draft (confirmed by §4 q9): prior possession High, compelled disclosure High, residuals Medium.

## 3. Disclosing v1.0: differences from the 2026-12-06 draft

| Topic | Difference from the draft | Research |
|---|---|---|
| `nda.definition-unmarked` | Preferred and ML add "in connection with the Purpose"; derivative materials covered "to the extent" they contain the information. Prohibited adds a designation window under 30 days | §3.1, §5.3 |
| `nda.oral-disclosure` | Fallbacks ordered; a written-confirmation condition is accepted only on escalation | §3.2 |
| `nda.exclusion-prior-possession` | Fallback: "can document", then "can demonstrate". Prohibited: redline first, escalate only if refused | §3.3 |
| `nda.exclusion-independent-development` | **Position:** the "no access" personnel rule moves from Preferred to an escalated option, with deletion of the exclusion as the other option. Preferred is "can document by written records". Prohibited adds a freedom-to-operate sentence without the no-breach proviso | §3.4, §4 q8(ii) |
| `nda.exclusion-third-party` | Fallback: "knew or had reason to know" | §3.5 |
| `nda.one-sided-carveouts` | Drafted model language removed: `Model language: n/a`. Fallback and Prohibited examples follow the research | §3.6 |
| `nda.purpose-limited-use` | Prohibited adds an open-ended Purpose; ML follows the model forms | §3.7 |
| `nda.representatives` | Professional-advisor exception to the written-obligation rule; third-party tool sentence | §3.8 |
| `nda.compelled-disclosure` | ML states the trigger and the protected-report sentence | §3.9 |
| `nda.reverse-engineering` | Prohibited adds an express right to reverse engineer and the escalation; ML rewritten | §3.10 |
| `nda.copying-and-breach-notice` | **Prohibited is now n/a:** absence is added through `If missing`, not escalated | §3.11 |
| `nda.data-use-licence-back` | **Fallback removed** (the "improve the services" licence). Preferred and ML add third-party tools and outputs. Escalation for any derived-data licence | §3.12 |
| `nda.no-licence-no-warranty` | ML follows the model forms | §3.13 |
| `nda.return-destruction` | **30 days instead of 15**; certification by an authorized representative (draft: an officer), mandatory; Fallback is the balanced clause; Prohibited is "no deadline and no promptly" | §3.14, §4 q8(i) |
| `nda.residuals` | Escalation guidance (minimum limits) added | §3.15 |
| `nda.term` | Obligations measured from expiration or termination; ML is a full term clause; escalation for a fixed end to trade-secret protection | §3.16 |
| `nda.non-solicit` | **Priority Medium → High. Any non-compete escalates, whichever party it binds.** No-hire added to Preferred; California escalation | §3.17, §4 q9 |
| `nda.remedies` | "Would cause"; "entitled to seek"; escalation for any cap on confidentiality liability | §3.18 |
| `nda.whistleblower-dtsa` | As mutual; `[verify]` removed | §3.19 |
| `nda.trade-secret-preservation` | ML is the savings sentence only; duration stays in the term clause | §3.20 |
| `nda.assignment` | **Position:** the one-sided clause moves to an escalated option; Preferred is the mutual clause plus a recall right on assignment or change of control | §3.21, §4 q8(iii) |
| `nda.governing-law-venue` | Exclusivity stated; Fallback is the other party's home state with the exception kept | §3.22 |
| `nda.confidentiality-of-agreement` | Mutual treatment added as Fallback | §3.23 |
| `nda.housekeeping` | Rationale adds the comment triggers | §3.24 |

## 4. Attorney-decision items and the option taken

| # | Item | Option taken | Research |
|---|---|---|---|
| 1 | Mutual venue: exclusive or non-exclusive | Exclusive state and federal courts, with either party free to seek equitable relief or enforce a judgment in any competent court | §3.22 |
| 2 | Delaware as default | Kept in the clause text; positions and `If missing` make it conditional on a Delaware connection, otherwise a party's home state | §3.22, §8 item 5 |
| 3 | Term: measuring date | One end date: obligations run from expiration or termination, not from each disclosure | §3.16, §4 q1 |
| 4 | Term: numbers | Mutual 2 years (fallback floor 1 year); receiving 2 (fallback 3); disclosing 3 (fallback 2). The research gives a 1- to 2-year range for the disclosure period; the clause text needs one number, so the files use 1 year (mutual, receiving: the model form's example and the commonest period in the market data) and 2 years (disclosing: the top of its range). **These two numbers are a drafting choice within the researched range** | §3.16 |
| 5 | Mutual freedom-to-operate sentence | Not added to the mutual model language (the research calls it optional); the residuals rationale tells the reviewer to offer it | §3.4, §3.15 |
| 6 | Mutual `If missing` for the standard exclusions | Added on `nda.exclusion-prior-possession` only, where the research raises it | §3.3 |
| 7 | Third-party tool sentence in Representatives | Included for mutual (listed in §5.1) and disclosing; not for receiving | §3.8 |
| 8 | Removal of proprietary markings in the reverse-engineering clause | Disclosing only; left out of mutual (optional there) | §3.10 |
| 9 | Mutual remedies subject | "the Disclosing Party", as a role | §4 q5 |
| 10 | DTSA notice | Not required between companies; reporting sentence in every NDA; notice where an individual is a party or signs personally; text tracks § 1833(b)(1) and (2) | §4 q2 |
| 11 | Receiving definition | Marking with 30-day designation kept as Preferred, knowing it departs from both balanced forms | §4 q7(i) |
| 12 | Receiving third-party exclusion | "Knew or had reason to know" (the attorney may keep actual knowledge as an opening position) | §3.5 |
| 13 | Receiving regulated-entity sentence | Included in the clause, worded so that it applies only where the recipient or a Representative is subject to regulatory supervision. The research's support for it is level T | §3.9 |
| 14 | Receiving: asking the discloser to identify its trade secrets in writing | Not added (no source) | §3.16 |
| 15 | Disclosing return period | 30 days, with mandatory certification | §4 q8(i) |
| 16 | Disclosing "written records made at the time" | Kept as an opening position; "can document" is the Fallback | §4 q8(ii) |
| 17 | Disclosing tail: 3 or 5 years | 3 years | §3.16 |
| 18 | Non-solicit Fallback clause | No clause written; the research gives its elements only "if the attorney wants" one | §3.17 |
| 19 | Priorities | Mutual reverse engineering High; non-solicit High on all sides; governing law Medium on all sides; whistleblower Medium with "High when an individual is bound" in the rationale | §4 q9 |

## 5. Recommended new topics not added (research §7)

No topic was added or renamed. For a later catalogue change:

| Candidate topic | Why | Where it is touched today |
|---|---|---|
| Public-availability exclusion | First of the four standard exclusions in both model forms; has no topic id, so no model clause exists for it | Named in the one-sided-carve-outs Preferred only |
| Export control | A balanced form bars export in violation of export laws; inspection or oral release can be a deemed export | Not covered |
| Third-party AI tools as a disclosure channel | Could be its own topic | Representatives and data-use clauses |
| No obligation to disclose or to proceed | In both forms' general clause | Not covered |
| Earlier NDA superseded by an entire-agreement clause | Can shorten protection already given | Housekeeping comment trigger |
| Privilege non-waiver | M&A or litigation term | Not covered |
| Feedback and affiliates clauses | Optional clauses in the Bonterms playbook; licence of that file not confirmed | Feedback appears as a Fallback example only |

## 6. Source table (ready to merge into `practices/nda/sources.md`)

| Used for | Source | Licence | How used | Pinned |
|---|---|---|---|---|
| Model language: definition, oral disclosure, the three exclusions, purpose, representatives, compelled disclosure, no license, return, term, remedies, assignment, governing law, confidentiality of agreement (all three playbooks) | Common Paper Mutual NDA, Standard Terms and Cover Page, **Version 1.0**, https://commonpaper.com/standards/mutual-nda/1.0/ (text: https://raw.githubusercontent.com/CommonPaper/Mutual-NDA/main/Mutual-NDA.md) | CC BY 4.0; derivatives allowed | Wording of §§ 1 to 11 and the cover-page trade-secret phrase adapted: roles renamed, clauses split by topic, one-sided variants written | Read 2026-12-06; `Mutual-NDA.md` SHA-256 `51accb97035821280371ff3088871e3866927ef0ce60e64ed5244883f11b6cfe` |
| Model language: same topics, plus reverse engineering (§ 3(d)), the receiving freedom-to-operate sentence (§ 8) and the equitable-relief venue exception (§ 10) | Bonterms Mutual NDA (**Version 1.0**), © 2021, https://bonterms.com/forms/bonterms-mutual-nda-v1/ (text: https://raw.githubusercontent.com/Bonterms/Mutual-NDA/main/Mutual-NDA.md) | CC BY 4.0; derivatives allowed | Wording of §§ 2 to 12 adapted as above | Read 2026-12-06; `Mutual-NDA.md` SHA-256 `f8657f44186a3c19e2999c060df375758c73ed0b0d318fe1ef924a4a9db0e1d7` |
| Model language: `nda.data-use-licence-back` (mutual, disclosing) | Common Paper AI Addendum, https://raw.githubusercontent.com/CommonPaper/AI-Addendum/main/AI-Addendum.md | CC BY 4.0; derivatives allowed | Training bar (§ 4.7) and the meaning of "train" (§ 1.3: use of data "to create or improve a Model") adapted into an NDA clause | Read 2026-12-06; SHA-256 `49d44a8ef0d5b0cadfc75abda509683d30e6a45af4ab29c6304a1e1a4d544be7` |
| Model language: `nda.whistleblower-dtsa` notice | 18 U.S.C. § 1833(b)(1), (2), https://www.govinfo.gov/content/pkg/USCODE-2023-title18/html/USCODE-2023-title18-partI-chap90-sec1833.htm | Public domain (U.S. statute) | Statutory text tracked | Read 2026-12-06 |
| Rationales (citation only) | 18 U.S.C. §§ 1836, 1839; 6 Del. C. §§ 2001, 2007, 2708; 17 C.F.R. § 240.21F-17(a) | Public domain | Cited by section; no text copied | Read 2026-12-06 |
| Own wording | Spaarke Legal Engineering | Spaarke | Reporting savings sentence, trade-secret preservation, copying and breach notice, receiving designation and oral-summary rules, regulated-entity sentence, recall right on assignment, all positions and rationales | n/a |

**Not adapted:** Bonterms Playbook of Additional Terms (licence of the file not confirmed; research source only); oneNDA (CC BY-ND); NIH templates, market reports and law-firm commentary (basis for positions only, no wording).

**Attribution text:**
- "Based on the Common Paper Mutual Non-Disclosure Agreement (Version 1.0), available at commonpaper.com, licensed under CC BY 4.0. Modified by Spaarke."
- "Based on the Bonterms Mutual NDA (Version 1.0), © 2021, free to use under CC BY 4.0. Modified by Spaarke."
- "Based on the Common Paper AI Addendum, available at commonpaper.com, licensed under CC BY 4.0. Modified by Spaarke."

Each playbook's introduction carries a one-paragraph "Sources" statement naming the forms it adapts.

## 7. Research items not applied, or applied differently

| Item | What was done and why |
|---|---|
| Oral disclosure "as an element of the definition" (mutual, disclosing) | The format gives each topic its own model language and the brief requires complete clauses. The oral topic therefore has one full sentence that applies the definition to oral, visual and inspection disclosures without restating the test, so it cannot conflict with the definition |
| "Draft the four exclusions as one clause" | Each exclusion is its own topic, so each is a full sentence with the same lead-in ("Confidential Information does not include information that ..."); they combine into one list. The public-availability exclusion has no topic and so no model text |
| Receiving definition and oral rule | The research's two Preferred positions overlap (designation within 30 days; identification at the time plus a summary within 30 days). The definition is made "subject to any further condition ... for oral and visual disclosures" so the oral clause governs oral disclosures |
| Conditional priorities (reverse engineering "High where tangible items change hands"; whistleblower "High when an individual is bound") | The Priority field takes one value. Reverse engineering is High with the conditional `If missing`; whistleblower is Medium with the condition in the rationale |
| Pin sources in `sources.md` before adapting | This task may not edit `sources.md`; the table in §6 is ready to merge and should be merged in the same PR that moves these files. The adapted wording was written from the excerpts quoted in the research; the pinned files were not re-fetched or re-hashed in this task |
| Align `baseline-mutual.md` (3 years) to 2 years | Outside this task's files; still to do |
| Optional elements left out | Export-law sentence (disclosing purpose clause), "no obligation to disclose or proceed" (no-license clause), examples list in the definition: each is optional in the research and belongs to a candidate topic in §5 |
| Rationale citations | California Bus. & Prof. Code § 16600, the Federal Rules of Civil Procedure, the DOJ and FTC guidelines and all cases are level S or T or are not statutes or regulations, so the rationales give their reasons in plain words without citing them |
| `Model language: n/a` | Written as instructed. `playbook_parse.py` in this worktree returns the literal string `n/a` for it; consumers need the parser change tracked as #3812 before these files ship |
