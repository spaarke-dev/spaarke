# NDA clause research: positions and model-clause elements (2026-12-06)

Status: **research input, not legal advice and not attorney-approved.** Written by the research agent on 2026-12-06 for the writer who drafts the NDA playbooks' model language. Scope: United States law; commercial NDAs between businesses (not M&A, not employment); notes where an individual is bound. This file recommends positions and lists required clause content. It contains no final playbook text.

## 1. Method

1. Read the catalogue (`src/accelerators/practices/nda/topics.yaml`, 24 topics), the current standard (`Spaarke NDA – Mutual v1.2.md`), the three unresearched drafts in `notes/nda-attorney-review/` and the licence policy (`src/accelerators/practices/nda/sources.md`).
2. Collected primary law first (U.S. Code, C.F.R., Delaware Code, court opinions), then the two permissively licensed model forms (Common Paper and Bonterms, both CC BY 4.0), then agency guidance, then commentary for market practice only.
3. Tested every v1.2 and draft position against those sources. Where no source supports a specific number or wording (for example a 15-day return period), this file says so instead of choosing one.
4. Each source carries a **verification level**. The writer and the reviewing attorney should cite-check every S and T item before it is relied on in a published rationale.

| Level | Meaning |
|---|---|
| **P** | Primary text fetched and read on 2026-12-06 |
| **S** | Secondary: law-firm commentary or a search summary of the opinion; the opinion itself was not pulled |
| **T** | From the researcher's training knowledge; not re-verified on 2026-12-06 (the site blocked automated access or the item was not fetched) |

5. Licence rule applied (from `sources.md`): wording may be adapted only from CC BY 4.0 sources (with attribution and a note of changes) and quoted from public-domain law. Everything else is cited for the proposition only; none of its wording appears here beyond short phrases.
6. Layout per topic: one shared "Law and market practice" block (item 1), then one table per applicable side with the recommended position, the difference from v1.2 or the draft, the model-clause elements and the sources (items 2 to 4). Side-specific legal reasons are in the side table.

Coverage: 24 topics for mutual, 20 for receiving, 24 for disclosing (the four topics that `topics.yaml` gives to mutual and disclosing only are not covered for receiving: `nda.one-sided-carveouts`, `nda.reverse-engineering`, `nda.data-use-licence-back`, `nda.trade-secret-preservation`).

## 2. Source register

All sources checked 2026-12-06.

### 2.1 Primary law (public domain; may be quoted)

| ID | Source | URL | Level | Used for |
|---|---|---|---|---|
| L1 | 18 U.S.C. § 1833(b) (DTSA immunity and notice) | https://www.govinfo.gov/content/pkg/USCODE-2023-title18/html/USCODE-2023-title18-partI-chap90-sec1833.htm | P | Whistleblower immunity; notice duty runs from an "employer" to an "employee", which "includes any individual performing work as a contractor or consultant" |
| L2 | 18 U.S.C. § 1836(b)(3), (d) (DTSA remedies, limitations) | https://www.govinfo.gov/content/pkg/USCODE-2023-title18/html/USCODE-2023-title18-partI-chap90-sec1836.htm | P | Injunctions may not "prevent a person from entering into an employment relationship" or conflict with state law on restraints of trade; exemplary damages; fees; 3-year limitation from discovery |
| L3 | 18 U.S.C. § 1839(3), (5), (6) (definitions) | https://www.govinfo.gov/content/pkg/USCODE-2023-title18/html/USCODE-2023-title18-partI-chap90-sec1839.htm | P | "reasonable measures to keep such information secret"; misappropriation includes use "without express or implied consent" by one who "knew or had reason to know"; improper means "does not include reverse engineering, independent derivation, or any other lawful means of acquisition" |
| L4 | Delaware Uniform Trade Secrets Act, 6 Del. C. §§ 2001 to 2009 | https://delcode.delaware.gov/title6/c020/index.html | P (§§ 2001, 2002, 2007) | Trade secret needs "efforts that are reasonable under the circumstances to maintain its secrecy"; the Act "does not affect ... contractual remedies" (§ 2007(b)(1)) |
| L5 | 6 Del. C. § 2708 (choice of Delaware law) | https://delcode.delaware.gov/title6/c027/sc01/index.html | P | Choice of Delaware law is conclusively valid where the parties are subject to Delaware jurisdiction and may be served; "shall not apply to any contract ... involving less than $100,000" |
| L6 | 17 C.F.R. § 240.21F-17(a) (SEC whistleblower rule) | https://www.ecfr.gov/current/title-17/section-240.21F-17 (text read through the eCFR API, version dated 2026-06-01) | P | "No person may take any action to impede an individual from communicating directly with the Commission staff ... including enforcing, or threatening to enforce, a confidentiality agreement" |
| L7 | Cal. Bus. & Prof. Code §§ 16600, 16600.1, 16600.5; Cal. Civ. Code § 3426.1(a) | https://leginfo.legislature.ca.gov/faces/codes_displaySection.xhtml?lawCode=BPC&sectionNum=16600 | T (site blocked automated fetch) | Contracts restraining a lawful profession, trade or business are void to that extent; § 16600(c) reaches contracts where the restrained person is not a party; void covenants unenforceable regardless of where signed; reverse engineering alone is not improper means in California |
| L8 | Fed. R. Civ. P. 65(c), 45(d)(3)(B)(i), 26(c)(1)(G) | https://www.law.cornell.edu/rules/frcp | T | Court sets injunction security; a subpoena may be quashed or modified, and a protective order issued, to protect trade secrets or confidential commercial information |
| L9 | Export Administration Regulations, 15 C.F.R. §§ 734.13 to 734.15 | https://www.law.cornell.edu/cfr/text/15/734.13 ; https://www.bis.gov/learn-support/deemed-exports/what-deemed-export | S | Release of controlled technology or source code to a foreign person in the U.S. is a deemed export; release includes visual inspection and oral exchange |
| L10 | Speak Out Act, 42 U.S.C. §§ 19401 to 19404 | https://www.govinfo.gov/content/pkg/USCODE-2023-title42/html/USCODE-2023-title42-chap164-sec19402.htm | P (definitions), T (operative § 19403) | Pre-dispute nondisclosure clauses are not judicially enforceable for sexual-harassment or sexual-assault disputes; relevant only where an individual is bound |
| L11 | DOJ and FTC, Antitrust Guidelines for Business Activities Affecting Workers (16 Jan 2025) | https://www.ftc.gov/system/files/ftc_gov/pdf/p251201antitrustguidelinesbusinessactivitiesaffectingworkers2025.pdf | P (PDF text read). Still posted on ftc.gov on 2026-12-06; whether the current agencies still apply it was **not confirmed** | Agreements between businesses "not to recruit, solicit, or hire workers" can be criminal; fuller analysis where the restraint is "subordinate and collateral to a broader business collaboration" and "reasonably necessary" (fn. 15); "overly broad non-disclosure agreements" listed as a possible violation |
| L12 | FTC Non-Compete Clause Rule (16 C.F.R. Part 910): set aside in *Ryan LLC v. FTC* (N.D. Tex. 2024); FTC dismissed its appeals in Sept. 2025 and removed the rule from the C.F.R. | Commentary: https://www.paulweiss.com/insights/client-memos/ftc-shifts-approach-to-non-compete-enforcement | S | No federal non-compete ban; FTC enforces case by case |

### 2.2 Cases (opinions are public domain; may be quoted)

| ID | Case | URL (where read) | Level | Proposition |
|---|---|---|---|---|
| C1 | *Convolve, Inc. v. Compaq Computer Corp.*, 527 F. App'x 910 (Fed. Cir. July 1, 2013) (nonprecedential; California law) | https://cafc.uscourts.gov/opinions-orders/12-1074.opinion.6-27-2013.1.pdf | P | NDA required oral or visual disclosures to be confirmed in writing "within twenty (20) days"; unconfirmed disclosures lost trade-secret protection; "a written non-disclosure agreement supplants any implied duty of confidentiality" (citing C13) |
| C2 | *nClosures Inc. v. Block & Co.*, 770 F.3d 598 (7th Cir. 2014) (Illinois law); *Tax Track Sys. Corp. v. New Investor World, Inc.*, 478 F.3d 783 (7th Cir. 2007) | https://law.justia.com/cases/federal/appellate-courts/ca7/14-1097/14-1097-2014-10-22.html | S | A confidentiality agreement is enforced only where the information is actually confidential and reasonable efforts were made to keep it so; signing the NDA alone was not enough |
| C3 | *Martin Marietta Materials, Inc. v. Vulcan Materials Co.*, 68 A.3d 1208 (Del. 2012) | https://law.justia.com/cases/delaware/supreme-court/2012/254-2012-1.html ; summary https://www.potteranderson.com/delawarecase-129.html | S (pinpoint T) | Delaware enforced NDA use and disclosure restrictions by a four-month injunction; "legally required" disclosure read narrowly (only on an external demand and after the notice process); "Contractual stipulations as to irreparable harm alone suffice to establish that element" |
| C4 | *Cirrus Holding Co. v. Cirrus Indus., Inc.*, 794 A.2d 1191 (Del. Ch. 2001); *AM Gen. Holdings LLC v. Renco Grp., Inc.*, C.A. No. 7639-VCN (Del. Ch.) (date to verify) | Commentary: https://www.law.com/delbizcourt/almID/1202752354875/Contractual-Stipulations-of-Irreparable-Harm-Helpful-But-Not-Determinative/ | S | Later Chancery decisions treat the stipulation as an admission that the court may decline to follow where the facts plainly show no irreparable harm |
| C5 | *JTH Tax, LLC v. Agnant*, 62 F.4th 658 (2d Cir. 2023); *Ticor Title Ins. Co. v. Cohen*, 173 F.3d 63 (2d Cir. 1999) | https://law.justia.com/cases/federal/appellate-courts/ca2/22-1229/22-1229-2023-03-13.html | S / T | In federal court a contractual irreparable-harm clause carries some weight but does not replace proof |
| C6 | *eBay Inc. v. MercExchange, L.L.C.*, 547 U.S. 388 (2006); *Winter v. NRDC*, 555 U.S. 7 (2008) | n/a | T | Injunctions are discretionary; no automatic entitlement |
| C7 | *D.B. Riley, Inc. v. AB Eng'g Corp.*, 977 F. Supp. 84 (D. Mass. 1997); *Silicon Image, Inc. v. Analogix Semiconductor, Inc.* (N.D. Cal. 2007/2008; citation reported inconsistently); *ECT Int'l, Inc. v. Zwerlein*, 597 N.W.2d 479 (Wis. Ct. App. 1999) | Commentary: https://www.hklaw.com/en/insights/publications/2018/12/trade-secrets-and-nondisclosure-agreements ; https://www.sheppard.com/insights/blogs/a-cautionary-tale-on-including-an-expiration-date-in-ndas | S | Expiry of the confidentiality obligation has been treated as evidence that the owner no longer takes reasonable measures; other courts treat expiry as one factor only |
| C8 | *Space Data Corp. v. X*, No. 16-cv-03260-BLF, 2017 WL 3007078 (N.D. Cal. July 2017) | Commentary: https://www.venable.com/insights/publications/2018/11/residual-clauses-in-an-nda-for-ma-transactions | S | NDA let the recipient "use Residuals for any purpose"; contract and trade-secret claims dismissed with leave to amend because the complaint did not plead conduct outside the residuals clause |
| C9 | *Kewanee Oil Co. v. Bicron Corp.*, 416 U.S. 470 (1974); *Bonito Boats, Inc. v. Thunder Craft Boats, Inc.*, 489 U.S. 141 (1989) | n/a | T | Trade-secret law does not protect against independent invention or reverse engineering |
| C10 | *Bowers v. Baystate Techs., Inc.*, 320 F.3d 1317 (Fed. Cir. 2003) | https://en.wikipedia.org/wiki/Bowers_v._Baystate_Technologies,_Inc. | S | A contractual ban on reverse engineering is enforceable and not preempted by copyright law |
| C11 | *Ixchel Pharma, LLC v. Biogen, Inc.*, 9 Cal. 5th 1130 (2020); *Edwards v. Arthur Andersen LLP*, 44 Cal. 4th 937 (2008); *AMN Healthcare, Inc. v. Aya Healthcare Servs., Inc.*, 28 Cal. App. 5th 923 (2018); *Aya Healthcare Servs., Inc. v. AMN Healthcare, Inc.*, 9 F.4th 1102 (9th Cir. 2021) | Commentary: https://www.orrick.com/en/Insights/2020/08/The-California-Supreme-Court-Clarifies-Section-16600-as-Applied-to-Business-Contracts-and-Holds-Tha ; *Aya* (9th Cir.) is cited in L11 fn. 15 | S / T | California: business-to-business restraints outside employment are judged by a rule of reason; employee non-solicits in employment agreements have been held void; a non-solicit ancillary to a business collaboration is judged by the rule of reason under federal antitrust law |
| C12 | *Meso Scale Diagnostics, LLC v. Roche Diagnostics GmbH*, 62 A.3d 62 (Del. Ch. 2013); *MTA Canada Royalty Corp. v. Compania Minera Pangea, S.A. de C.V.* (Del. Super. Sept. 2020) | https://law.justia.com/cases/delaware/court-of-chancery/2013/ca-5589-vcp.html ; https://law.com/delbizcourt/2020/10/07/anti-assignment-clause-prohibiting-assignment-by-operation-of-law-applies-to-subsequent-merger | S | A reverse triangular merger is not an assignment by operation of law; a merger in which the contracting party does not survive breaches a clause barring assignment "by operation of law" |
| C13 | *Union Pac. R.R. Co. v. Mower*, 219 F.3d 1069 (9th Cir. 2000) | Cited in C1 | P (through C1) | A written confidentiality agreement displaces an implied duty |
| C14 | *Atlantic Marine Constr. Co. v. U.S. Dist. Court*, 571 U.S. 49 (2013); *M/S Bremen v. Zapata Off-Shore Co.*, 407 U.S. 1 (1972) | n/a | T | Forum-selection clauses are enforced in all but exceptional cases |

### 2.3 Model forms

| ID | Source | URL | Licence | Adapt text? | Level and pin |
|---|---|---|---|---|---|
| F1 | Common Paper Mutual NDA, Standard Terms and Cover Page, Version 1.0 (only version published) | https://commonpaper.com/standards/mutual-nda/1.0/ ; text read from https://raw.githubusercontent.com/CommonPaper/Mutual-NDA/main/Mutual-NDA.md | CC BY 4.0 | **Yes**, with attribution and a note of changes. Attribution text is already in `sources.md` | P. `Mutual-NDA.md` SHA-256 `51accb97035821280371ff3088871e3866927ef0ce60e64ed5244883f11b6cfe` |
| F2 | Bonterms Mutual NDA (Version 1.0), © 2021 | https://bonterms.com/forms/bonterms-mutual-nda-v1/ ; text read from https://raw.githubusercontent.com/Bonterms/Mutual-NDA/main/Mutual-NDA.md | CC BY 4.0 (stated in the form footer and the repository README) | **Yes**, with attribution ("Bonterms Mutual NDA (Version 1.0), © 2021, free to use under CC BY 4.0") and a note of changes | P. `Mutual-NDA.md` SHA-256 `f8657f44186a3c19e2999c060df375758c73ed0b0d318fe1ef924a4a9db0e1d7` |
| F3 | Bonterms, Playbook of Additional Terms for Bonterms Mutual NDA (optional clauses: affiliates, feedback, delete independent-development exception, make unilateral, remove similar-product language) | https://github.com/Bonterms/Mutual-NDA (file `Playbook-of-Additional-Terms-for-Bonterms-NDA.docx`) | The repository README places Bonterms Standard Agreements under CC BY 4.0; the playbook file itself shows no licence line in the text read | **Confirm the licence first.** Until then use as a research source for which optional terms exist | P (text). SHA-256 `358d6cc80e64e33b2d6fab85fbd1dc86ff5c400d1157103ab852ee461c191aeb` |
| F4 | Common Paper AI Addendum (model-training default and the definition of "Train") | https://raw.githubusercontent.com/CommonPaper/AI-Addendum/main/AI-Addendum.md | CC BY 4.0 (repository README) | **Yes**, with attribution and a note of changes | P. SHA-256 `49d44a8ef0d5b0cadfc75abda509683d30e6a45af4ab29c6304a1e1a4d544be7` |
| F5 | NIH CDA shell (10-2015) and NIAID CDA template (2019) | https://www.techtransfer.nih.gov/sites/default/files/documents/pdfs/NIH-CDAshell-10-2015.pdf ; https://www.niaid.nih.gov/research/technology-development-model-agreements | U.S. Government works (17 U.S.C. § 105) | Yes in principle, but research-agreement context; used here only as a data point on term (3 to 5 years) | S |
| F6 | oneNDA (v2.1 shown on the site) | https://www.onenda.org/ | CC BY-ND 4.0 per the earlier check recorded in `sources.md` (2026-10-31); the home page read today does not restate the licence | **No.** Cite only | S |

Not relied on: NVCA model documents (no licence granted for redistribution), ACC and Practical Law forms (proprietary), Y Combinator (publishes no NDA form that was found).

### 2.4 Market data and commentary (cite only; no wording carried over)

| ID | Source | URL | Licence | Used for |
|---|---|---|---|---|
| M1 | Common Paper, 2022 Contract Benchmark Report (contracts of "more than 150" U.S. B2B SaaS companies) | https://commonpaper.com/resources/contract-benchmark-2022 | © Common Paper, all rights reserved | NDA term: 1 year 51%, 2 years 17%, 3 years 8%, about 25% no fixed expiry; confidentiality period 1 year 52%, perpetual 15%; governing law Delaware 46%, California 22%, New York 12%; finite confidentiality terms are reported as 15% more likely to be signed. Sample is SaaS companies using Common Paper, so it skews short |
| M2 | Venable, residual clauses in NDAs (2018); Morgan Lewis, residuals clauses (2017) | https://www.venable.com/insights/publications/2018/11/residual-clauses-in-an-nda-for-ma-transactions ; https://www.morganlewis.com/blogs/sourcingatmorganlewis/2017/10/residuals-clauses-in-ip-agreements-and-ndas | Proprietary | Residuals practice and C8 |
| M3 | Holland & Knight, trade secrets and NDAs (2018, 2021); Sheppard Mullin, expiration dates in NDAs; Venable, expiring NDAs (May 2026) | https://www.hklaw.com/en/insights/publications/2021/11/nondisclosure-agreements-and-trade-secrets-12-points-to-consider ; https://www.venable.com/insights/publications/2026/05/the-risk-of-expiring-ndas-to-trade-secret-status | Proprietary | Term and trade-secret tail (C7) |
| M4 | Foley, Seyfarth and others on *Convolve* | https://www.foley.com/insights/publications/2013/10/failure-to-adhere-to-terms-of-a-nondisclosure-agre/ | Proprietary | Marking and oral-confirmation risk |
| M5 | Carta, AI clauses in NDAs; Pillsbury, AI and confidential information in M&A; Mondaq, AI training language in confidentiality provisions; Morgan Lewis (June 2026), vendor training on customer data; Stephenson Harwood (UK firm) | https://carta.com/blog/ai-clauses-nda/ ; https://www.pillsburylaw.com/en/news-and-insights/ai-mergers-acquisitions-confidential-information.html ; https://www.mondaq.com/unitedstates/new-technology/1633388/incorporating-ai-training-language-in-confidentiality-provisions | Proprietary | Emerging practice on AI training, third-party AI tools and residuals |
| M6 | Davis+Gilbert on *JTH Tax*; Delaware Business Court Insider on stipulations | https://www.dglaw.com/whats-the-harm-second-circuit-requires-proof-of-irreparable-harm-to-enjoin-restrictive-covenant-violations | Proprietary | Remedies |
| M7 | Sidley, FY2025 SEC enforcement review | https://www.sidley.com/en/insights/newsupdates/2025/10/2025-fiscal-year-in-review-sec-enforcement-against-investment-advisers | Proprietary | Rule 21F-17 actions continued into 2025 (two advisers, $90 million, 16 Jan 2025); overall enforcement volume fell in FY2025 |
| M8 | Uniform Trade Secrets Act (1985) with comments, Uniform Law Commission | https://www.uniformlaws.org/ | © ULC | Cite only (T); the Delaware enactment (L4) is quoted instead |
| M9 | Restatement (Second) of Conflict of Laws § 187; Restatement (Second) of Contracts §§ 317, 322 | n/a | © ALI | Cite only (T): chosen law needs a substantial relationship or other reasonable basis; contract rights are assignable unless the contract says otherwise |

## 3. Topics

Reading the tables: "Escalate" says when a senior attorney decides rather than the reviewer redlining. "Versus" compares with v1.2 (mutual) or the 2026-12-06 draft (one-sided). "Model clause" lists the content the clause must have; the writer drafts the words. "Adaptable" names CC BY text that may be adapted with attribution.

### 3.1 `nda.definition-unmarked` (Definition and marking)

**Law and market practice.**
- Trade-secret status depends on the owner's "reasonable measures" (L3 § 1839(3)(A); L4 § 2001(4)(b)). The NDA's own definition decides what the recipient owes: a written NDA displaces any implied duty (C1, C13).
- A marking-only or confirm-in-writing definition forfeits protection for anything that misses the formality. In C1 the unconfirmed disclosures lost trade-secret protection.
- A broad definition does not by itself make information protectable: the information must be confidential in fact and actually protected (C2).
- Both permissive balanced forms use a two-limb test tied to the Purpose: information the discloser identifies as confidential, or that "should be reasonably understood as confidential or proprietary due to its nature and the circumstances of its disclosure" (F1 § 1; F2 § 2, which adds "in any form" and "by or on behalf of Discloser").

| Mutual | |
|---|---|
| Preferred | Two-limb definition: identified as confidential, or reasonably understood to be confidential from its nature and the circumstances; disclosed in connection with the Purpose; in any form. Reason: the balanced market standard (F1, F2) and the only form that survives a missed marking (C1). |
| Fallback | Marking required, with written designation within 30 days for unmarked or oral disclosures. Reason: workable only if both businesses can run the process; C1 shows the cost of missing it. |
| Prohibited | Marking-only definition with no designation window. |
| Escalate | No. Redline to Preferred. |
| Priority | High |
| Versus v1.2 | Positions unchanged. Add the Purpose link and "in any form" to Preferred. The fragment model language must become a full definition (question 3). |
| Model clause | Yes. Elements: defined term "Confidential Information"; disclosed by or on behalf of the Disclosing Party to the Receiving Party; in connection with the Purpose; in any form (written, oral, visual, electronic, by inspection); limb (a) marked or identified as confidential or proprietary; limb (b) reasonable-understanding test; examples list optional; cross-reference to the exclusions. Adaptable: F1 § 1, F2 § 2. |
| Sources | L3, L4, C1, C2, C13, F1, F2, M4 |

| Receiving | |
|---|---|
| Preferred | Information marked or identified as confidential when disclosed, or designated in writing within 30 days after an unmarked or oral disclosure; limited to information disclosed for the Purpose. Reason: gives the recipient a fixed, provable scope; courts enforce such formalities strictly (C1). |
| Fallback | The two-limb test (F1, F2). Reason: this is where balanced forms land, so expect to end here. |
| Prohibited | "All information" with no confidentiality qualifier and no link to the Purpose. |
| Escalate | No. |
| Priority | High |
| Versus draft | Agrees with the draft. Note for the attorney: the Preferred departs from both balanced forms; no permissive recipient-side form was found, so the support is C1 and commentary (M4) only. |
| Model clause | Yes. Elements: as mutual, but limb (b) replaced by the 30-day written-designation rule; "non-public"; Purpose link. No CC BY source for the designation rule (C1 describes one; write original words). |
| Sources | C1, C13, F1, F2, M4 |

| Disclosing | |
|---|---|
| Preferred | All non-public information disclosed by or on behalf of the Disclosing Party in connection with the Purpose, in any form, whether or not marked, including disclosures made before signing, plus the recipient's notes and analyses to the extent they contain it. Reason: no forfeiture through a missed marking (C1); pre-signing disclosures are otherwise outside the written NDA, which displaces implied duties (C1, C13). |
| Fallback | The two-limb test (F1, F2). |
| Prohibited | Marking-only definition, or a written-designation rule with no window or a window under 30 days. |
| Escalate | No. |
| Priority | High |
| Versus draft | Agrees. Add "in connection with the Purpose" (both forms have it; an unlimited "all information" definition invites the C2 problem). Keep marking as an internal practice even when the clause does not require it (reasonable measures, L3). |
| Model clause | Yes. Elements: as mutual, replacing the two limbs with "whether or not marked"; "before or after the Effective Date"; derivative materials (notes, analyses, summaries) to the extent they contain or reflect the information; cross-reference to the exclusions. Partly adaptable: F2 § 2 for structure. |
| Sources | L3, C1, C2, C13, F1, F2 |

### 3.2 `nda.oral-disclosure` (Oral and visual disclosure)

**Law and market practice.**
- C1 is directly on point: an NDA that protected oral or visual disclosures only if confirmed in writing within 20 days was enforced as written, and the unconfirmed disclosures lost protection.
- F1 and F2 have no separate oral rule; the two-limb definition covers disclosure "in any form" (F2 § 2).
- Visual inspection and oral exchange also count as a "release" of technology for export control (L9); see section 7.

| Mutual | |
|---|---|
| Preferred | No separate rule: oral and visual disclosures are protected under the same two-limb test as written ones. Reason: F1 and F2; avoids the C1 forfeiture. |
| Fallback | Protected if summarised in writing within 30 days. |
| Prohibited | Oral disclosures excluded entirely. |
| Escalate | No. Flag a confirmation window shorter than 30 days (the C1 window was 20 days and was missed). |
| Priority | Medium |
| Versus v1.2 | Unchanged. The v1.3 draft adds a separate sentence that repeats the definition; recommend one definition clause that covers both topics, with this topic's model language limited to the "in any form, including orally, visually or by inspection" element, so the two clauses cannot conflict. |
| Model clause | Yes, as an element of the definition (not a second definition). Adaptable: F2 § 2 ("in any form"). |
| Sources | C1, F1, F2 |

| Receiving | |
|---|---|
| Preferred | Oral and visual disclosures are protected only if identified as confidential at the time and summarised in a written notice within 30 days. Reason: fixes what was said; enforceable as written (C1). |
| Fallback | Protected under the two-limb test. |
| Prohibited | n/a. A clause protecting all oral disclosures regardless of nature is below Fallback and is redlined, but the standard exclusions limit the exposure, so it does not need a senior attorney. |
| Escalate | No. |
| Priority | Medium |
| Versus draft | Change: the draft lists "all oral and visual disclosures protected regardless of identification or nature" as Prohibited / escalate. Recommend redline-only. |
| Model clause | Yes. Elements: identification at the time of disclosure; written summary, marked confidential, delivered within 30 days; protection applies from the time of disclosure during the 30 days. Original words. |
| Sources | C1 |

| Disclosing | |
|---|---|
| Preferred | Oral and visual disclosures, including information seen on a site visit or by inspection, are protected the same way as written ones, with no identification or summary condition. Reason: C1. |
| Fallback | (1) The two-limb test. (2) Last resort: written confirmation within not less than 30 days, accepted only where the business confirms it can run the process. |
| Prohibited | Oral disclosures excluded entirely; a confirmation window under 30 days. |
| Escalate | Yes, before accepting any written-confirmation condition (business must commit to the process). |
| Priority | Medium |
| Versus draft | Agrees; adds the escalation trigger and orders the fallbacks. |
| Model clause | Yes, as an element of the definition: "orally, visually or through inspection of premises, systems or materials, whether or not identified as confidential at the time". |
| Sources | C1, F2 |

### 3.3 `nda.exclusion-prior-possession` (Exclusion: prior possession)

**Law and market practice.**
- The four standard exclusions keep the NDA within what the law protects: information the recipient already had was not acquired under a duty (L3 § 1839(5)).
- Both forms put the burden on the recipient for all four exclusions: information that it "can demonstrate" (F1 § 3) or "can document" (F2 § 4) it "rightfully knew or possessed prior to receipt ... without confidentiality restrictions".
- No statute or case found requires a particular kind of record.

| Mutual | |
|---|---|
| Preferred | Excluded if the recipient can demonstrate that it rightfully knew or possessed the information, without confidentiality restrictions, before receipt. Reason: F1 and F2. |
| Fallback | Excluded if already known before disclosure (no proof wording). |
| Prohibited | n/a |
| Escalate | No. |
| Priority | Medium |
| Versus v1.2 | Same substance. v1.2 says "shown by its records"; either "can demonstrate" (F1) or "can document" (F2) is supported. Add "rightfully". Consider an `If missing` (add the standard exclusions): without them each party's obligations cover information it already owns. |
| Model clause | Yes. Elements: recipient bears the burden; "rightfully"; known or possessed before receipt from the discloser; free of confidentiality restrictions. Draft the four exclusions as one clause so the lead-in is shared. Adaptable: F1 § 3(b), F2 § 4(b). |
| Sources | L3, F1, F2 |

| Receiving | |
|---|---|
| Preferred | Excluded if known to or possessed by the recipient before disclosure without a confidentiality obligation to the discloser; no evidentiary condition in the clause. |
| Fallback | "Can demonstrate" (F1) or "can document" (F2). |
| Prohibited | No prior-possession exclusion; proof limited to contemporaneous written records. |
| Escalate | Only if the exclusion is refused. |
| Priority | High (draft). Acceptable; Medium also defensible because the forms' wording is an easy fallback. |
| Versus draft | Agrees. Note: silence on proof helps little in litigation, where the party relying on an exception normally has to prove it. |
| Model clause | Yes, with `If missing`. Elements as mutual without the burden phrase. |
| Sources | F1, F2 |

| Disclosing | |
|---|---|
| Preferred | Excluded only if the recipient can show by written records made at the time that it lawfully had the information, free of any confidentiality obligation, before disclosure. |
| Fallback | "Can document" (F2), then "can demonstrate" (F1). |
| Prohibited | Bare prior knowledge with no burden on the recipient. Redline first; escalate only if refused. |
| Escalate | No. |
| Priority | Medium |
| Versus draft | Agrees. "Contemporaneous written records" is stricter than both balanced forms; treat it as an opening position (question 8). |
| Model clause | Yes. Elements as mutual plus the records standard. Partly adaptable: F2 § 4. |
| Sources | F1, F2 |

### 3.4 `nda.exclusion-independent-development` (Exclusion: independent development)

**Law and market practice.**
- Independent derivation is lawful: improper means "does not include reverse engineering, independent derivation, or any other lawful means of acquisition" (L3 § 1839(6)(B); C9).
- Both forms: information the recipient can demonstrate or document "it independently developed without using or referencing" the Confidential Information (F1 § 3(d); F2 § 4(d)).
- F2 § 8 adds a balanced freedom-to-operate sentence: nothing prohibits the recipient from developing similar or competing products, "provided Recipient does not violate any of its obligations under this NDA".
- The discloser-side lever in F3 is to delete the exception altogether for sensitive disclosures, not to impose a clean-team rule.

| Mutual | |
|---|---|
| Preferred | Excluded if independently developed without using or referencing the other party's Confidential Information, as the recipient can demonstrate. |
| Fallback | n/a |
| Prohibited | Independent development without the "without using" qualifier. |
| Escalate | No. |
| Priority | Medium |
| Versus v1.2 | Unchanged. Fragment becomes a full exclusion (question 3). Optional addition for attorney decision: the F2 § 8 freedom-to-operate sentence, which a balanced form already contains. |
| Model clause | Yes. Elements: recipient bears the burden; developed by or for the recipient; "without using or referencing" the Confidential Information. Adaptable: F1 § 3(d), F2 § 4(d). |
| Sources | L3, C9, F1, F2 |

| Receiving | |
|---|---|
| Preferred | Excluded if independently developed by or for the recipient without use of the Confidential Information, plus the freedom-to-operate sentence (F2 § 8). Reason: the F2 sentence is the stronger protection for the recipient's existing and future work and comes from a balanced form. |
| Fallback | "Without using or referencing", as the recipient can demonstrate (F1, F2). |
| Prohibited | No independent-development exclusion; a requirement that developers had no access to the Confidential Information; proof by records only. |
| Escalate | If the exclusion is deleted (the F3 option) for the recipient's core field. |
| Priority | High |
| Versus draft | Agrees on the exclusion. Change: add the F2 § 8 sentence as a required element; it also replaces the residuals position (3.15). |
| Model clause | Yes, with `If missing`. Elements: the exclusion; the freedom-to-operate sentence with its "no breach of this Agreement" proviso. Adaptable: F2 § 4(d), § 8 second sentence. |
| Sources | L3, F2, F3 |

| Disclosing | |
|---|---|
| Preferred | Excluded only if independently developed without use of or reference to the Confidential Information, as the recipient can document by written records. |
| Fallback | "Can demonstrate" (F1). |
| Prohibited | No "without use" qualifier; a freedom-to-operate sentence without the "no breach" proviso. |
| Escalate | Yes, to decide either stronger option for highly sensitive technical disclosures: (a) developers had no access to the Confidential Information, or (b) delete the exclusion (F3). |
| Priority | High |
| Versus draft | **Change.** The draft's Preferred requires development by "personnel who had no access". No source supports that as a standard commercial position; it is a clean-team rule and most recipients will refuse it. Move it to an escalated option. |
| Model clause | Yes. Elements: recipient bears the burden; written records; "without use of or reference to". Adaptable: F2 § 4(d). |
| Sources | L3, F1, F2, F3 |

### 3.5 `nda.exclusion-third-party` (Exclusion: third-party source)

**Law and market practice.**
- Trade-secret law already reaches a recipient who "knew or had reason to know" that the source owed a duty of secrecy (L3 § 1839(5)(B)(ii)(III); L4 § 2001(2)(b)(2)(C)). That is the statutory standard, and it is stricter than actual knowledge.
- F1 § 3(c): information the recipient "rightfully obtained from a third party without confidentiality restrictions"; F2 § 4(c) is the same with "received".

| Mutual | |
|---|---|
| Preferred | Excluded if rightfully received from a third party without confidentiality restrictions. |
| Fallback | Excluded unless the recipient knew or had reason to know that the third party was breaching a confidentiality obligation. |
| Prohibited | n/a |
| Escalate | No. |
| Priority | Medium |
| Versus v1.2 | **Change to Fallback.** v1.2 accepts "without breach known to the recipient" (actual knowledge). Use "knew or had reason to know", which matches the statutory misappropriation standard (L3); an actual-knowledge clause is weaker than the law that applies anyway to trade secrets. |
| Model clause | Yes. Elements: "rightfully"; from a third party; without confidentiality restrictions; shared burden lead-in. Adaptable: F1 § 3(c), F2 § 4(c). |
| Sources | L3, L4, F1, F2 |

| Receiving | |
|---|---|
| Preferred | Excluded if received from a third party, unless the recipient knew or had reason to know that the third party owed a confidentiality obligation for it. Reason: tracks the statute, so it is defensible to the other side. |
| Fallback | "Rightfully obtained ... without confidentiality restrictions" (F1, F2). |
| Prohibited | A condition that the recipient prove the third party's right to disclose. |
| Escalate | No. |
| Priority | Medium |
| Versus draft | **Change.** The draft uses actual knowledge. Recommend "knew or had reason to know": for trade secrets the statute imposes that standard regardless of the clause (L3), so the actual-knowledge wording gives little real protection and is harder to agree. Attorney may keep actual knowledge as an opening position. |
| Model clause | Yes, with `If missing`. Elements: third-party source; knowledge qualifier ("knew or had reason to know"). Original words (statutory phrase may be used). |
| Sources | L3, F1, F2 |

| Disclosing | |
|---|---|
| Preferred | Excluded only if rightfully received from a third party that was free to disclose it without restriction and without breach of an obligation owed to the discloser. |
| Fallback | Excluded unless the recipient knew or had reason to know of the breach. |
| Prohibited | An exclusion for anything received from any third party, with no condition. |
| Escalate | No. |
| Priority | Medium |
| Versus draft | Change to Fallback only: "knew or had reason to know" instead of "known to the Receiving Party". |
| Model clause | Yes. Elements as mutual plus "without breach of any obligation owed to the Disclosing Party". Adaptable: F1 § 3(c). |
| Sources | L3, F1, F2 |

### 3.6 `nda.one-sided-carveouts` (One-sided carve-outs) [mutual, disclosing]

**Law and market practice.**
- F1 and F2 contain exactly four exclusions (public, prior possession, third party, independent development) and apply them to whichever party receives.
- An extra carve-out removes the contractual duty for that class and can be used to argue that the owner did not take reasonable measures for it (L3 § 1839(3)(A)).
- The commonest extras are feedback (F3 has an optional, mutual feedback clause), residuals (3.15) and "information relating to" a named field.
- This is a detection topic: the fix is to delete the carve-out or make it mutual, not to insert a clause.

| Mutual | |
|---|---|
| Preferred | No exclusions beyond the standard four; every exclusion applies equally to both parties. |
| Fallback | A narrow, defined carve-out that applies to both parties (for example a mutual feedback clause limited to feedback about the other party's own products). |
| Prohibited | A carve-out that removes a class of only one party's information. |
| Escalate | Yes, for any one-sided carve-out the other side will not delete or mutualise. |
| Priority | High |
| Versus v1.2 | Positions unchanged. **Change to the v1.3 draft:** drop the drafted model language ("the only exclusions ..."). Neither form has such a sentence, and it could be read against the compelled-disclosure and whistleblower permissions, which are also exceptions. |
| Model clause | **No model language.** Absence is the position: delete the carve-out or redraft it to apply to both parties. Comment text only. |
| Sources | L3, F1, F2, F3 |

| Disclosing | |
|---|---|
| Preferred | No exclusions beyond the standard four. |
| Fallback | A narrow carve-out that does not remove a class of the discloser's information (for example feedback the discloser volunteers about the recipient's products, provided "as is" and without licence to the discloser's Confidential Information). |
| Prohibited | A carve-out that removes a class of the discloser's information (general business information, information "related to" a field, anything retained in memory). |
| Escalate | Yes. |
| Priority | High |
| Versus draft | Positions agree. Drop the drafted model language, as for mutual. |
| Model clause | **No model language.** |
| Sources | L3, F1, F2, F3 |

### 3.7 `nda.purpose-limited-use` (Purpose and limited use)

**Law and market practice.**
- Use beyond what the owner consented to is misappropriation of a trade secret (L3 § 1839(5)(B): use "without express or implied consent" by a person under a duty to "limit the use"). The Purpose clause defines the consent.
- Delaware enforces a use restriction by injunction, and reads the defined purpose closely (C3).
- Both forms: use "solely for the Purpose"; no disclosure to third parties without approval except as permitted; protect "using at least the same protections the Receiving Party uses for its own similar information but no less than a reasonable standard of care" (F1 § 2; F2 § 3).
- F2 § 3(e) adds a bar on export in violation of export laws (see section 7).

| Mutual | |
|---|---|
| Preferred | Use solely for the Purpose; no disclosure except as the agreement permits; protect with at least the care used for its own similar information and no less than reasonable care. |
| Fallback | Use solely for the Purpose; reasonable care. |
| Prohibited | No purpose limit; use "for any lawful purpose"; a blank or open-ended Purpose ("any business purpose"). |
| Escalate | No. Comment where the Purpose is too vague to enforce (C3). |
| Priority | High |
| Versus v1.2 | Same substance. Adopt the two-part care standard of F1 and F2 as Preferred (v1.2 says "at least reasonable care"). Add the open-ended Purpose to Prohibited. Fragment becomes a full clause. |
| Model clause | Yes. Elements: (a) use solely for the Purpose; (b) no disclosure to third parties without prior approval, except to Representatives and as required by law; (c) care standard (own-information standard, reasonable-care floor). Adaptable: F1 § 2, F2 § 3. |
| Sources | L3, C3, F1, F2 |

| Receiving | |
|---|---|
| Preferred | As mutual Preferred (same care as its own similar information, not less than reasonable care). |
| Fallback | Reasonable care. |
| Prohibited | A care standard above reasonable care ("highest", "strict"); liability for any disclosure regardless of fault. |
| Escalate | No. Comment where the Purpose is narrower than the intended evaluation. |
| Priority | High |
| Versus draft | Agrees. |
| Model clause | Yes. Elements as mutual. Adaptable: F1 § 2. |
| Sources | L3, F1, F2 |

| Disclosing | |
|---|---|
| Preferred | As mutual Preferred, stated as obligations of the recipient. |
| Fallback | Use solely for the Purpose; reasonable care. |
| Prohibited | No purpose limit; "any lawful purpose"; open-ended Purpose. |
| Escalate | No. |
| Priority | High |
| Versus draft | Agrees. Optional element: no export in violation of export laws (F2 § 3(e)) where technical data is disclosed. |
| Model clause | Yes. Elements as mutual. Adaptable: F1 § 2, F2 § 3. |
| Sources | L3, C3, F1, F2, L9 |

### 3.8 `nda.representatives` (Representatives)

**Law and market practice.**
- Representatives are not parties, so the discloser's contract remedy is against the recipient. Both forms allow disclosure to "employees, agents, advisors, contractors and other representatives" with a need to know for the Purpose, "provided these representatives are bound by confidentiality obligations no less protective" and the recipient "remains responsible for their compliance" (F1 § 2(b); F2 § 5(a)). Neither form requires those obligations to be in writing.
- F2 § 5(a) also lets each party disclose the NDA's terms, in confidence, to current or prospective investors, lenders or acquirers. F3 offers an optional affiliates clause.
- Commentary treats entering confidential information into a third-party AI system as a disclosure to a third party (M5). A tool provider that retains or trains on inputs is not a Representative unless it is bound like one.

| Mutual | |
|---|---|
| Preferred | Disclosure to Representatives with a need to know for the Purpose who are bound by confidentiality obligations no less protective; each party is responsible for its Representatives' compliance. |
| Fallback | Representatives bound by written or professional obligations. |
| Prohibited | No responsibility for Representatives. |
| Escalate | No. |
| Priority | High |
| Versus v1.2 | Unchanged. Add to the model clause a definition of Representatives and the need-to-know and bound-by-obligations conditions (v1.2 gives only the responsibility sentence). |
| Model clause | Yes. Elements: who counts (employees, agents, advisors, contractors; affiliates only if the parties add them); need to know for the Purpose; bound by obligations no less protective; party remains responsible. Optional: third-party tools and service providers count only if so bound. Adaptable: F1 § 2(b), F2 § 5(a). |
| Sources | F1, F2, F3, M5 |

| Receiving | |
|---|---|
| Preferred | Disclosure without consent to Representatives (affiliates, directors, officers, employees, contractors and professional advisors) who need to know for the Purpose and are bound by confidentiality obligations (written, professional or under the recipient's policies) consistent with the agreement; the recipient is responsible for them. |
| Fallback | Representatives bound by written obligations at least as protective, with an exception for professional advisors bound by professional duties. |
| Prohibited | Consent for each Representative; a requirement that each Representative sign directly with the discloser. |
| Escalate | No. |
| Priority | High |
| Versus draft | Agrees, with one change: drop "financing sources" from the default list. Sharing with financing sources is an M&A term; F2 allows only the NDA's terms to go to investors and lenders. |
| Model clause | Yes, with `If missing`. Elements as mutual plus affiliates. Adaptable: F1 § 2(b), F2 § 5(a). |
| Sources | F1, F2, F3 |

| Disclosing | |
|---|---|
| Preferred | Disclosure only to Representatives who need to know for the Purpose, have been told the information is confidential, and are bound by written obligations at least as protective (professional advisors: professional duties suffice); the recipient is responsible for their acts as its own. |
| Fallback | The F1 and F2 standard (bound by obligations no less protective; responsible for compliance). |
| Prohibited | No responsibility for Representatives; disclosure to non-Representatives without consent. |
| Escalate | No. |
| Priority | High |
| Versus draft | Agrees. Add the professional-advisor exception to the written-obligation rule (lawyers and auditors do not sign such undertakings). Add the third-party-tool element. |
| Model clause | Yes. Elements as mutual; written obligations; informed of confidentiality; responsibility for acts and omissions. Adaptable: F1 § 2(b). |
| Sources | F1, F2, M5 |

### 3.9 `nda.compelled-disclosure` (Compelled disclosure)

**Law and market practice.**
- A contract cannot stop a party obeying legal process; the clause exists so the owner can seek protection first. Courts can quash or modify a subpoena, or issue a protective order, for trade secrets and confidential commercial information (L8).
- Both forms: the recipient may disclose "to the extent required by law, ... subpoena or court order, provided (to the extent legally permitted) it provides ... reasonable advance notice ... and reasonably cooperates, at Discloser's expense, with Discloser's efforts to obtain confidential treatment" (F1 § 4, which also names "regulation or regulatory authority"; F2 § 5(b)).
- Delaware read a "legally required" exception narrowly: it applied only to an external demand and only after the notice process was followed (C3). The wording of the trigger therefore matters to both sides.
- The notice duty must not reach whistleblower reports to agencies (L1, L6; see 3.19).

| Mutual | |
|---|---|
| Preferred | Disclosure to the extent required by law, regulation, subpoena or court order; prompt notice where legally permitted; reasonable cooperation at the discloser's expense; disclosure limited to what is legally required. |
| Fallback | Notice where legally permitted. |
| Prohibited | Recipient may disclose on its own judgment with no notice. |
| Escalate | No. |
| Priority | Medium |
| Versus v1.2 | Unchanged. The model language starts mid-sentence; make it a full clause that states the trigger. |
| Model clause | Yes, with `If missing` (already in v1.2). Elements: trigger (law, regulation or regulatory authority, subpoena, court order); "to the extent required"; advance notice "to the extent legally permitted"; cooperation at the discloser's expense to obtain confidential treatment or a protective order; only the required portion; information stays confidential for all other purposes; cross-reference so the notice duty does not apply to protected whistleblower reports. Adaptable: F1 § 4, F2 § 5(b). |
| Sources | L8, C3, F1, F2, L1, L6 |

| Receiving | |
|---|---|
| Preferred | Notice where legally permitted and reasonably practicable; reasonable cooperation at the discloser's expense; the recipient may disclose what it reasonably determines (or its counsel advises) is legally required. Where the recipient or its Representatives are regulated entities: no notice for routine supervisory examinations not directed at the discloser. |
| Fallback | The F1 and F2 clause. |
| Prohibited | A duty to resist or litigate at the recipient's own expense; a duty to give notice where notice is unlawful; a trigger so narrow that responses to regulators are excluded. |
| Escalate | Yes, where the clause would make compliance with a legal demand a breach (C3 shows the exception can fail). |
| Priority | High |
| Versus draft | Agrees, with one qualification: make the routine-examination carve-out conditional on the recipient being a regulated entity. It is usual in financial-services NDAs (T; no primary source was checked today), and unnecessary elsewhere. |
| Model clause | Yes, with `If missing`. Elements as mutual; "reasonably practicable"; trigger includes requests of a regulatory or supervisory authority; optional regulated-entity sentence. Adaptable: F1 § 4. |
| Sources | L8, C3, F1, F2 |

| Disclosing | |
|---|---|
| Preferred | Prompt written notice where legally permitted; reasonable cooperation at the discloser's expense; disclosure limited to the portion counsel advises is legally required; reasonable efforts to obtain confidential treatment. |
| Fallback | The F1 and F2 clause. |
| Prohibited | Recipient may disclose on its own judgment with no notice. |
| Escalate | No. |
| Priority | Medium |
| Versus draft | Agrees. |
| Model clause | Yes, with `If missing`. Elements as mutual plus the advice-of-counsel limit. Adaptable: F1 § 4, F2 § 5(b). |
| Sources | L8, C3, F1, F2 |

### 3.10 `nda.reverse-engineering` (Reverse engineering) [mutual, disclosing]

**Law and market practice.**
- Reverse engineering is lawful unless a contract forbids it: improper means "does not include reverse engineering" (L3 § 1839(6)(B)); California says the same (L7, Cal. Civ. Code § 3426.1(a)); C9. A recipient who lawfully holds a prototype or software and reverse engineers it commits no misappropriation unless the NDA restricts it.
- A contractual ban is enforceable (C10).
- F2 § 3(d): the recipient will "not remove proprietary markings from Confidential Information or reverse engineer technology provided as Confidential Information". F1 has no such clause.

| Mutual | |
|---|---|
| Preferred | No reverse engineering, decompiling, disassembling or analysing the composition of technology or materials provided as Confidential Information. |
| Fallback | n/a |
| Prohibited | Silence where prototypes, samples, hardware, firmware or software are disclosed; an express right to reverse engineer. |
| Escalate | Yes, if the other side asks for an express right to reverse engineer. |
| Priority | High where tangible items or software change hands (the catalogue default is High; v1.2 says Medium). Silence then leaves the owner with no claim (L3). |
| Versus v1.2 | Positions unchanged; recommend priority High with the existing conditional trigger. |
| Model clause | Yes, with the existing conditional `If missing`. Elements: no reverse engineering, decompiling or disassembling; no analysis of composition (for samples and materials); applies to anything "provided as Confidential Information"; optional: no removal of proprietary markings. Adaptable: F2 § 3(d). |
| Sources | L3, L7, C9, C10, F2 |

| Disclosing | |
|---|---|
| Preferred | As mutual, plus no removal or alteration of proprietary or confidentiality notices. |
| Fallback | n/a |
| Prohibited | As mutual. |
| Escalate | As mutual. |
| Priority | High |
| Versus draft | Agrees. |
| Model clause | Yes, with the conditional `If missing`. Elements as mutual, including the notices element. Adaptable: F2 § 3(d). |
| Sources | L3, L7, C9, C10, F2 |

### 3.11 `nda.copying-and-breach-notice` (Copying and breach notice)

**Law and market practice.**
- No statute requires a recipient to tell the owner about a breach of an NDA; the duty is contractual only. (Personal-data breach laws are a separate matter and out of scope.)
- Neither F1 nor F2 limits copies or requires breach notice. This is an add-on beyond the balanced forms, which supports v1.2's Low priority and its lack of an `If missing`.
- Why owners ask for it: the DTSA limitation period runs for 3 years from when misappropriation "is discovered or by the exercise of reasonable diligence should have been discovered" (L2 § 1836(d)), and delay weakens a claim of irreparable harm (C5, C6).

| Mutual | |
|---|---|
| Preferred | Copies only as needed for the Purpose, with notices retained; prompt notice of unauthorised use or disclosure. |
| Fallback | Prompt notice of unauthorised disclosure. |
| Prohibited | n/a |
| Escalate | No. |
| Priority | Low |
| Versus v1.2 | Unchanged. Do not add an `If missing`: the balanced forms are silent. |
| Model clause | Yes (optional insert). Elements: copies only as needed for the Purpose; reproduce notices on copies; prompt written notice after becoming aware of unauthorised use or disclosure. Original words (F2 § 3(d) supports the notices element only). |
| Sources | L2, F1, F2 |

| Receiving | |
|---|---|
| Preferred | Copies as reasonably needed for the Purpose; notice promptly after the recipient becomes aware of unauthorised use or disclosure. |
| Fallback | Mutual Preferred. |
| Prohibited | A notice deadline measured in hours; a duty to bear the discloser's investigation or remediation costs regardless of fault. |
| Escalate | For cost-shifting only. |
| Priority | Low |
| Versus draft | Agrees. |
| Model clause | Yes (optional). Elements as mutual, "after becoming aware". |
| Sources | F1, F2 |

| Disclosing | |
|---|---|
| Preferred | Copies only as needed for the Purpose, notices retained; prompt written notice of actual or suspected unauthorised use or disclosure; reasonable cooperation to recover the information and prevent further misuse. |
| Fallback | Prompt notice of unauthorised use or disclosure. |
| Prohibited | n/a. Absence is redlined (add the clause), not escalated, because the balanced forms are silent. |
| Escalate | No. |
| Priority | Medium |
| Versus draft | Change: the draft lists "no obligation to notify" as Prohibited / escalate. Recommend `If missing`: add, without escalation. |
| Model clause | Yes, with `If missing`. Elements as mutual plus "actual or suspected" and cooperation. |
| Sources | L2, F1, F2 |

### 3.12 `nda.data-use-licence-back` (Derived data and licence-back) [mutual, disclosing]

**Law and market practice.**
- Any use outside the Purpose is already a breach and, for trade secrets, misappropriation (L3 § 1839(5)(B)). A derived-data or "improve our products" clause is a licence that removes that protection.
- No U.S. statute or reported case addresses AI training under a business NDA. Commentary in 2025 and 2026 reports a growing practice of (a) barring training or fine-tuning on confidential information, (b) treating input into third-party AI tools as a disclosure, and (c) treating outputs that contain the information as confidential; it also reports that clauses banning all AI use are giving way to narrower ones (M5). Information absorbed into a model cannot be returned or destroyed (M5), which ties this topic to 3.14.
- A CC BY source has usable wording: the Common Paper AI Addendum bars use of the customer's inputs or outputs "to Train any Model" unless agreed, and defines "Train" as "the use of data, information, or materials to create or improve a Model" (F4 §§ 1.3, 4.7).
- v1.2's Fallback refers to "services provided to the other party". A pre-contract NDA has no services; that fallback belongs in a services agreement.

| Mutual | |
|---|---|
| Preferred | No use of the other party's information, or anything derived from it, other than for the Purpose; expressly including no use to train or improve any machine-learning or AI model, and no input into a third-party tool that trains on or retains it. Reason: states what the Purpose limit already implies (L3) and matches emerging practice (M5). |
| Fallback | A mutual feedback clause limited to feedback about the other party's own products (3.6). |
| Prohibited | Use of derived, anonymised or aggregated data for general product development, model training or third parties. |
| Escalate | Yes, for any derived-data or aggregated-data licence: it belongs in the definitive agreement. |
| Priority | High |
| Versus v1.2 | **Change.** Add the express AI-training bar (question 6). Replace the "improve the services provided" Fallback, which does not fit an NDA, with the narrow feedback clause; treat aggregated-data rights as an escalation. Word the bar as "no training, no tools that train or retain", not "no AI use": each party is also a recipient and will use enterprise AI tools (M5). |
| Model clause | Yes. Elements: no use of Confidential Information or data derived from it except for the Purpose; includes anonymised and aggregated forms; no training, fine-tuning or improvement of any model; no input into a system whose provider may use it for training or keep it beyond the session, unless that provider is bound as a Representative; outputs containing the information remain Confidential Information. Adaptable: F4 §§ 1.3, 4.7 for the training bar and the definition. |
| Sources | L3, F4, M5 |

| Disclosing | |
|---|---|
| Preferred | As mutual Preferred. |
| Fallback | n/a in an NDA. |
| Prohibited | As mutual. |
| Escalate | Yes, as mutual. |
| Priority | High |
| Versus draft | Agrees on Preferred. Change: drop the "aggregated data ... to improve the services provided to the Disclosing Party" Fallback for the reason above; add the third-party-tool and outputs elements. |
| Model clause | Yes. Elements as mutual. Adaptable: F4. |
| Sources | L3, F4, M5 |

### 3.13 `nda.no-licence-no-warranty` (No licence and no warranty)

**Law and market practice.**
- F1 § 7 and F2 § 8: the discloser "retains all of its intellectual property and other rights in its Confidential Information and its disclosure ... grants no license under such rights". F1 § 8 and F2 § 9: information is provided "AS IS", with all faults and without warranties (F1 names title, merchantability and fitness).
- Both forms add that neither party is obliged to disclose anything or to proceed with a transaction (F1 § 11; F2 § 12).
- F2 § 8 adds the freedom-to-operate sentence (3.4).

| Mutual | |
|---|---|
| Preferred | No licence is granted except to use for the Purpose; each party keeps its rights; information is provided as is. |
| Fallback | n/a |
| Prohibited | An implied licence; a warranty of accuracy or completeness by either party. |
| Escalate | No. |
| Priority | Low |
| Versus v1.2 | Unchanged. |
| Model clause | Yes. Elements: discloser retains all intellectual property and other rights; no licence by disclosure; "as is", without warranties; optional: no obligation to disclose or to proceed. Adaptable: F1 §§ 7, 8, 11; F2 §§ 8, 9, 12. |
| Sources | F1, F2 |

| Receiving | |
|---|---|
| Preferred | As mutual, plus: nothing gives the discloser rights in the recipient's own information or developments. |
| Fallback | Mutual Preferred. |
| Prohibited | An assignment or licence to the discloser of the recipient's feedback, improvements or developments. |
| Escalate | Yes, for any assignment of the recipient's developments. |
| Priority | Medium |
| Versus draft | Agrees. A recipient may also ask the discloser to confirm it has the right to disclose; neither form gives that (F1 disclaims even title), so treat it as an optional comment, not a position. |
| Model clause | Yes. Elements as mutual plus the recipient's-rights sentence. Adaptable: F1 § 7, F2 § 8. |
| Sources | F1, F2 |

| Disclosing | |
|---|---|
| Preferred | Confidential Information remains the discloser's property; no licence except to use for the Purpose; provided as is; no liability for the recipient's use of it. |
| Fallback | Mutual Preferred. |
| Prohibited | An implied licence; a warranty of accuracy by the discloser; a licence to the recipient of improvements based on the Confidential Information. |
| Escalate | No. |
| Priority | Low |
| Versus draft | Agrees. |
| Model clause | Yes. Elements as mutual. Adaptable: F1 §§ 7, 8; F2 §§ 8, 9. |
| Sources | F1, F2 |

### 3.14 `nda.return-destruction` (Return or destruction)

**Law and market practice.**
- Both forms: on expiry or termination, or earlier on request, the recipient will "(a) cease using Confidential Information, (b) promptly after Discloser's request, destroy ... or return it ... and (c) if requested by Discloser, confirm its compliance ... in writing" (F2 wording; F1 says "written request"); the recipient "may retain Confidential Information in accordance with its standard backup or record retention policies or as required by law", and the NDA keeps applying to what is retained (F1 § 6; F2 § 7).
- Neither form sets a number of days ("promptly") or requires an officer's certificate. No source was found for any particular number of days.
- Retained copies must stay under the NDA after the term ends, or retention undermines reasonable measures (L3).
- A party under a litigation hold must preserve relevant material (T), which is why recipients ask for a legal-hold exception.

| Mutual | |
|---|---|
| Preferred | Stop using at expiry or termination; return or destroy promptly, and within 30 days, after written request; written confirmation on request; copies kept under standard backup or record-retention policies or as required by law stay subject to the agreement. |
| Fallback | Return or destroy on request, without a deadline. |
| Prohibited | No obligation to return or destroy. |
| Escalate | No. |
| Priority | Medium |
| Versus v1.2 | **Small change.** v1.2 triggers destruction at "request or termination"; both forms trigger destruction on written request and require only that use stops at expiry. Recommend the forms' structure. Retention wording: use the forms' "standard backup or record retention policies or as required by law". |
| Model clause | Yes, with `If missing`. Elements: cease use at expiry or termination; return or destroy after written request, within 30 days; written confirmation on request; retention exception; retained copies remain subject to the agreement without time limit. Adaptable: F1 § 6, F2 § 7. |
| Sources | L3, F1, F2 |

| Receiving | |
|---|---|
| Preferred | Return or destroy within 30 days after written request; written confirmation on request; backup, archive, record-retention, legally required and legal-hold copies may be kept, still subject to the agreement. |
| Fallback | Confirmation signed by an officer, with the same retention exceptions. |
| Prohibited | A duty to purge routine backups or archives; a deadline shorter than 10 business days. |
| Escalate | No. |
| Priority | Medium |
| Versus draft | Agrees. |
| Model clause | Yes. Elements as mutual plus legal-hold and professional-standards retention. Adaptable: F1 § 6. |
| Sources | F1, F2 |

| Disclosing | |
|---|---|
| Preferred | Return or destroy promptly, and within 30 days, after written request, including notes and analyses that contain the information; written certification signed by an authorised representative, without a further request; only backup copies and legally required copies may be kept, still subject to the agreement. |
| Fallback | The F1 and F2 clause (promptly on request; confirmation on request; backup, record-retention and legal exceptions). |
| Prohibited | No obligation to return or destroy; no deadline and no "promptly". |
| Escalate | No. |
| Priority | Medium |
| Versus draft | **Change.** The draft's 15 days has no source; the forms say "promptly". Recommend 30 days (the same number as the mutual standard) and take the discloser-side gain from mandatory certification and the inclusion of notes. The attorney may choose a shorter period as a business matter (question 8). |
| Model clause | Yes, with `If missing`. Elements as mutual; notes and analyses; certification; narrower retention; survival of obligations for retained copies. Adaptable: F1 § 6, F2 § 7. |
| Sources | L3, F1, F2 |

### 3.15 `nda.residuals` (Residuals)

**Law and market practice.**
- A residuals clause is consent to use whatever stays in unaided memory. Use with consent is not misappropriation (L3 § 1839(5)(B)), so the clause is a defence, and it can be argued to show the owner did not take reasonable measures for memorable information.
- No appellate decision on the enforceability or scope of a residuals clause was found. The one decision located is a district-court pleading ruling: the claims failed because the complaint did not show conduct outside the residuals clause (C8, S). **The law is unsettled.**
- Neither F1 nor F2 has a residuals clause. F2 § 8 offers the milder alternative: freedom to develop similar or competing products provided the NDA is not breached.
- Commentary: recipients with large engineering teams ask for residuals; disclosers strike them or narrow them (unaided memory only, no intentional memorisation, no reference to materials, trade secrets and source code excluded, no patent or copyright licence); information held in or retrieved from an AI system is not "unaided memory" (M2, M5).

| Mutual | |
|---|---|
| Preferred | No residuals clause. |
| Fallback | n/a. If the concern is freedom to operate, offer the F2 § 8 sentence instead (3.4). |
| Prohibited | Any residuals clause. |
| Escalate | Yes: do not negotiate wording at reviewer level. |
| Priority | High |
| Versus v1.2 | Unchanged; add the F2 § 8 alternative to the guidance. |
| Model clause | **No model language.** Absence is the position; the fix is deletion. |
| Sources | L3, C8, F1, F2, M2, M5 |

| Receiving | |
|---|---|
| Preferred | No residuals clause; freedom to operate is secured by the F2 § 8 sentence under 3.4. |
| Fallback | n/a |
| Prohibited | Any restriction on assigning the recipient's personnel to similar work because they saw the information. |
| Escalate | Yes, before the recipient itself proposes a residuals clause (a business decision; expect resistance). |
| Priority | Medium |
| Versus draft | **Change.** The draft's Preferred accepts "a clause the Disclosing Party offers". Disclosers do not offer residuals clauses; recipients ask for them. Restate as above. |
| Model clause | **No model language** under this topic (the freedom-to-operate sentence sits under 3.4). |
| Sources | C8, F2, M2 |

| Disclosing | |
|---|---|
| Preferred | No residuals clause. |
| Fallback | n/a |
| Prohibited | Any residuals clause. |
| Escalate | Yes. If the attorney decides to accept one, the minimum limits from commentary are: unaided memory of individuals who had authorised access; no intentional memorisation; no reference to documents or systems (AI systems are not memory); trade secrets, source code and personal data excluded; use only, no right to disclose; no licence under patents or copyrights. |
| Priority | High |
| Versus draft | Agrees; adds the escalation guidance. |
| Model clause | **No model language.** |
| Sources | L3, C8, M2, M5 |

### 3.16 `nda.term` (Term and survival)

**Law and market practice.**
- There is no legal rule on the right number of years. The legal point is the trade-secret tail: courts have treated the expiry of a confidentiality obligation as evidence that the owner stopped taking reasonable measures, while other courts treat expiry as only one factor (C7, S; L3). **Unsettled; the tail is the safe course.**
- F1's cover page offers two choices: a fixed period "but in the case of trade secrets until Confidential Information is no longer considered a trade secret under applicable laws", or "In perpetuity". Its example period is 1 year and it measures from the Effective Date, not from each disclosure.
- Market data (M1, SaaS companies, 2022): NDA term 1 year 51%, 2 years 17%, 3 years 8%, about a quarter with no fixed expiry; confidentiality period 1 year in 52%, perpetual in 15%; a finite period is reported as more likely to be signed. Commentary generally gives 2 to 5 years; the NIH templates use 3 to 5 years (F5).
- Retained copies stay protected without time limit under 3.14.
- A per-disclosure clock ("2 years after disclosure") is harder to administer than a single end date; both forms use a single date.

| Mutual | |
|---|---|
| Preferred | A 1- to 2-year NDA term (disclosure period); obligations continue for 2 years after disclosure (or, simpler, 2 years after the NDA expires or is terminated); trade secrets protected for as long as they remain trade secrets. |
| Fallback | Not less than 1 year, with the trade-secret tail (the F1 example). v1.2's 18 months is within this. |
| Prohibited | Obligations end with the agreement; trade secrets lose protection at a fixed date. |
| Escalate | No. Comment (do not escalate) on perpetual obligations for all information: lawful between businesses, used in a minority of NDAs (M1), burdensome to administer. |
| Priority | High |
| Versus v1.2 | Keep 2 years (question 1): it sits inside both the data (M1) and the commentary range; nothing found supports 3 years as more correct. Align `baseline-mutual.md` (3 years) to the standard. Attorney to choose the measuring date; a single end date is recommended. Fragment becomes a full clause. |
| Model clause | Yes. Elements: NDA term (disclosure period) and either party's right to terminate on notice; survival period and its start date; trade-secret tail; obligations for retained copies continue (cross-reference 3.14). Adaptable: F1 § 5 and the cover-page trade-secret phrase; F2 § 6. |
| Sources | L3, C7, F1, F2, F5, M1, M3 |

| Receiving | |
|---|---|
| Preferred | A 1-year disclosure period; obligations end 2 years after disclosure (or after expiry); trade-secret tail accepted. |
| Fallback | 3 years, with the trade-secret tail. |
| Prohibited | Perpetual obligations for information that is not a trade secret; a fixed term longer than 5 years. |
| Escalate | For perpetual non-trade-secret obligations. |
| Priority | High |
| Versus draft | Agrees. Open point for the attorney, with no source verified: whether the recipient should ask the discloser to identify in writing the information it claims as a trade secret, so that the open-ended tail is administrable. |
| Model clause | Yes, with `If missing`. Elements as mutual. Adaptable: F1 § 5 and cover page. |
| Sources | C7, F1, M1 |

| Disclosing | |
|---|---|
| Preferred | A 1- to 2-year disclosure period; obligations continue for 3 years after disclosure (or after expiry); trade secrets protected for as long as they remain trade secrets. |
| Fallback | 2 years, with the trade-secret tail. |
| Prohibited | Obligations end with the agreement; under 2 years; trade secrets lose protection at a fixed date. |
| Escalate | Yes, for any clause that ends trade-secret protection at a fixed date (C7). |
| Priority | High |
| Versus draft | Agrees. 3 years is within the commentary range and F5; 5 years is equally supportable for technical information. |
| Model clause | Yes. Elements as mutual. Adaptable: F1 § 5 and cover page; F2 § 6. |
| Sources | L3, C7, F1, F5, M1, M3 |

### 3.17 `nda.non-solicit` (Non-solicitation)

**Law and market practice.**
- Neither F1 nor F2 contains a non-solicit or a non-compete.
- Antitrust: businesses that compete for workers "may be committing an antitrust crime if they enter into an agreement not to recruit, solicit, or hire workers" (L11 § 1). Such a restraint gets fuller (rule-of-reason) analysis only when it is "subordinate and collateral to a broader business collaboration ... and is reasonably necessary" to it (L11 fn. 15, citing *Aya*, C11). A non-solicit in an NDA must therefore be narrow: the employees met through the discussions, a short period, general advertising allowed, no bar on hiring.
- California: restraints on a lawful trade or business are void to that extent (L7 § 16600); business-to-business restraints outside employment are judged by a rule of reason (*Ixchel*, C11), but § 16600(c) extends the section to contracts where the restrained person is not a party, and employee non-solicits have been held void in the employment setting (*AMN*, C11). How these apply to a business-to-business employee non-solicit is **unsettled**.
- Non-competes: no federal ban (L12), but a non-compete in an evaluation NDA is not ancillary to anything and is exposed under antitrust law and § 16600. A DTSA injunction may not "prevent a person from entering into an employment relationship" (L2).
- The 2025 guidelines also list "overly broad non-disclosure agreements" among restraints that can harm competition for workers (L11). Whether the current agencies still apply the guidelines was not confirmed.

| Mutual | |
|---|---|
| Preferred | No non-solicit, no-hire or non-compete in an NDA. |
| Fallback | Mutual non-solicit of employees the party met through the discussions, 12 months, with exceptions for general advertising and for employees who approach unprompted; no bar on hiring. |
| Prohibited | Any non-compete; any no-hire; a non-solicit longer than 12 months, covering all employees, or without the general-solicitation exception. |
| Escalate | Yes, for anything in Prohibited, and for any non-solicit where either party or the affected employees are in California. |
| Priority | High |
| Versus v1.2 | Positions unchanged. Add: no-hire to Prohibited; the California escalation; the antitrust reason (the v1.2 rationale mentions only state enforceability). |
| Model clause | **No model language** for Preferred (absence; the fix is deletion). If the attorney wants a Fallback clause, its elements are: mutual; named class (employees with whom the party had material contact through the Purpose); 12 months from the end of discussions; general-solicitation and unsolicited-approach exceptions; hiring not restricted. No CC BY source; original words. |
| Sources | L2, L7, L11, L12, C11, F1, F2 |

| Receiving | |
|---|---|
| Preferred | As mutual. |
| Fallback | Non-solicit of the discloser's employees the recipient met through the discussions, up to 12 months, with the two exceptions and no bar on hiring. |
| Prohibited | As mutual. |
| Escalate | As mutual. |
| Priority | High |
| Versus draft | Agrees; add the California escalation. |
| Model clause | No model language. |
| Sources | As mutual |

| Disclosing | |
|---|---|
| Preferred | As mutual. |
| Fallback | Non-solicit by the recipient of the discloser's employees met through the discussions, 12 months, with the two exceptions. |
| Prohibited | Any non-compete, whichever party it binds; any restriction on the discloser's own hiring. |
| Escalate | As mutual. |
| Priority | High |
| Versus draft | **Change.** (1) The draft prohibits only a non-compete "binding the Disclosing Party"; a non-compete binding the recipient exposes both parties to the agreement (L11, L7), so any non-compete is escalated. (2) Priority High, not Medium, because the worst case is criminal antitrust exposure (L11). |
| Model clause | No model language. |
| Sources | As mutual |

### 3.18 `nda.remedies` (Remedies)

**Law and market practice.**
- Injunctions are discretionary (C6). A clause cannot oblige a court to grant one.
- Delaware gives an irreparable-harm stipulation real weight: "Contractual stipulations as to irreparable harm alone suffice to establish that element" (C3), though later Chancery decisions decline to follow a stipulation where the facts plainly show no such harm (C4). Federal courts give the clause some weight but still require proof (C5). **Unsettled across forums.**
- The court sets injunction security (L8, Rule 65(c)); a bond waiver is a request to the court, not a guarantee.
- Both forms use the balanced wording: breach "may cause irreparable harm for which monetary damages are an insufficient remedy" and the discloser "is entitled to seek appropriate equitable relief, including an injunction, in addition to its other remedies" (F1 § 10; F2 § 11). Neither has liquidated damages, an indemnity, fee-shifting or a liability cap.
- Statutory remedies for trade secrets exist independently of the clause (L2; L4 § 2007(b)(1)).

| Mutual | |
|---|---|
| Preferred | Breach may cause irreparable harm; the discloser may seek equitable relief, including an injunction, in addition to other remedies. |
| Fallback | n/a |
| Prohibited | Waiver of equitable relief; a liability cap that applies to confidentiality breaches. |
| Escalate | Yes, for liquidated damages, an indemnity or one-way fee-shifting. |
| Priority | Medium |
| Versus v1.2 | Unchanged. Either "the Disclosing Party" or "either party" works; both forms say Disclosing Party (question 5). |
| Model clause | Yes, with `If missing`. Elements: acknowledgement that breach may cause irreparable harm not adequately remedied by damages; right to seek equitable relief including an injunction; in addition to other remedies. Adaptable: F1 § 10, F2 § 11. |
| Sources | C3, C4, C5, C6, L8, F1, F2 |

| Receiving | |
|---|---|
| Preferred | The discloser may seek equitable relief under applicable law, in addition to other remedies. |
| Fallback | The F1 and F2 clause (acknowledgement that breach "may" cause irreparable harm; "entitled to seek"). |
| Prohibited | A stated entitlement to an injunction without proof; a bond waiver; liquidated damages; an indemnity; one-way fee-shifting. |
| Escalate | For liquidated damages, indemnity and fee-shifting. Redline the rest. |
| Priority | Medium |
| Versus draft | Agrees; narrows what is escalated. |
| Model clause | Yes. Elements: right to seek equitable relief "in accordance with applicable law"; in addition to other remedies. Adaptable: F1 § 10. |
| Sources | C4, C5, C6, L8, F1, F2 |

| Disclosing | |
|---|---|
| Preferred | Breach would cause irreparable harm; the discloser is entitled to seek injunctive and other equitable relief without proving actual damages and, to the extent permitted by law, without posting a bond, in addition to other remedies. Reason: the stipulation carries weight in Delaware courts (C3). |
| Fallback | The F1 and F2 clause. |
| Prohibited | Waiver of equitable relief; a liability cap or consequential-damages exclusion that applies to confidentiality breaches. |
| Escalate | For any cap on confidentiality liability. |
| Priority | High |
| Versus draft | Agrees. Tell users the clause helps most in Delaware state court and less in federal court (C5); the bond waiver depends on the court (L8). |
| Model clause | Yes, with `If missing`. Elements as mutual, with "would cause", no proof of actual damages, bond waiver "to the extent permitted by law". Partly adaptable: F1 § 10. |
| Sources | C3, C4, C5, L8, F1, F2 |

### 3.19 `nda.whistleblower-dtsa` (Whistleblower and DTSA notice)

**Law and market practice.**
- Immunity: an individual is not liable under federal or state trade-secret law for disclosing a trade secret in confidence to a government official or an attorney "solely for the purpose of reporting or investigating a suspected violation of law", or in a filing made under seal (L1 § 1833(b)(1)); a retaliation plaintiff may use the trade secret in the case under seal (§ 1833(b)(2)). The immunity exists whether or not the contract mentions it.
- Notice: "An employer shall provide notice of the immunity ... in any contract or agreement with an employee that governs the use of a trade secret or other confidential information"; "employee" "includes any individual performing work as a contractor or consultant"; a cross-reference to a policy document given to the employee is enough; the only penalty for omission is that the employer "may not be awarded exemplary damages or attorney fees" against that employee (§ 1833(b)(3), (4)). The statute prescribes no wording.
- So the notice is **not required between two companies**. It matters when the counterparty, or a person who signs in a personal capacity, is an individual doing work as a contractor or consultant, and it matters to the discloser (it preserves the discloser's enhanced remedies).
- SEC Rule 21F-17(a) covers any "person" and any "individual" and names "enforcing, or threatening to enforce, a confidentiality agreement" (L6). It is not limited to employment agreements; the SEC has used it against agreements with non-employees (T), and actions continued into 2025 (M7). Whether a business NDA with no carve-out, never enforced against an individual, violates the rule is **unsettled**; a carve-out removes the question.
- The Speak Out Act makes pre-dispute nondisclosure clauses unenforceable for sexual-harassment and sexual-assault disputes (L10); relevant only where an individual is bound.
- Neither F1 nor F2 has a whistleblower clause.

The recommended position is the same for all three sides:

| Mutual / Receiving / Disclosing | |
|---|---|
| Preferred | Nothing in the NDA prevents any person from reporting possible violations of law to, or communicating with, a government agency, and no notice to or consent of the other party is needed for that. Where an individual is a party or signs in a personal capacity, include the § 1833(b) notice. |
| Fallback | n/a |
| Prohibited | Language that restricts reporting to regulators, or requires notice or consent before such a report. |
| Escalate | Yes, for any restriction on regulator communications. |
| Priority | Medium; High when an individual is bound. |
| Versus v1.2 and drafts | Positions unchanged. Remove the `[verify]` note: applicability is now stated (L1). Refine the `If missing` trigger (question 2). Disclosing side: the notice protects the discloser's own remedies. Receiving side: the carve-out protects the recipient's people. |
| Model clause | Yes. Two parts. (1) Savings clause, always: no restriction on reporting to or communicating with government agencies; no prior notice or consent; the compelled-disclosure notice duty does not apply. (2) DTSA notice, conditional on an individual being bound: follow the statute's wording closely, covering (b)(1)(A), (b)(1)(B) and (b)(2). The statute is public domain, so its words may be used directly. The draft's paraphrase is substantively accurate; tracking the statute more closely is safer. |
| Sources | L1, L2, L6, L10, M7 |

### 3.20 `nda.trade-secret-preservation` (Trade-secret preservation) [mutual, disclosing]

**Law and market practice.**
- Statutory trade-secret remedies and contract remedies coexist: the Delaware Act "does not affect ... contractual remedies" (L4 § 2007(b)(1)).
- But the NDA's own terms can cap what the law would otherwise protect: a written NDA displaces implied duties (C1, C13), an expiry date can be used against the owner (C7), and a marking rule forfeits unmarked information (C1).
- A general "nothing limits trade-secret rights" sentence is common in discloser-side practice but is not in F1 or F2 (F1 handles it through the cover-page tail). Whether such a sentence would override a specific marking or term clause is **untested** in the cases found; in C1 the specific NDA terms controlled.

| Mutual | |
|---|---|
| Preferred | Nothing in the NDA limits either party's rights and remedies for trade secrets under applicable law, and trade-secret obligations outlast the fixed term. |
| Fallback | n/a |
| Prohibited | Language disclaiming duties implied by law; trade-secret protection ending at a fixed date. |
| Escalate | Yes, for either Prohibited item (C7). |
| Priority | High |
| Versus v1.2 | Unchanged. In the v1.3 draft the tail is stated both here and under 3.16; keep the duration in the term clause only and make this clause the savings sentence, so the two cannot conflict. |
| Model clause | Yes, with `If missing`. Elements: no limitation of rights or remedies under applicable trade-secret law; the NDA's obligations are in addition to duties under that law; cross-reference to the tail in the term clause. Original words (statutory terms may be used). Do not rely on it to cure a marking-only definition; fix that under 3.1. |
| Sources | L3, L4, C1, C7, C13 |

| Disclosing | |
|---|---|
| Preferred | As mutual, for the discloser's rights. |
| Fallback | n/a |
| Prohibited | As mutual. |
| Escalate | As mutual. |
| Priority | High |
| Versus draft | Agrees; same drafting note. |
| Model clause | Yes, with `If missing`. Elements as mutual. |
| Sources | As mutual |

### 3.21 `nda.assignment` (Assignment)

**Law and market practice.**
- Contract rights are assignable unless the contract says otherwise (M9, T), so silence means free assignment; that supports an `If missing`.
- Delaware: a reverse triangular merger is not an assignment by operation of law; a merger in which the contracting party does not survive breaches a clause that bars assignment "by operation of law" (C12). A party that wants to control a change of control must say so expressly.
- Both forms: no assignment without consent, "except that either party may assign ... in connection with a merger, reorganization, acquisition or other transfer of all or substantially all its assets or voting securities"; any other assignment is void; the NDA binds permitted successors (F1 § 11; F2 § 12).
- The discloser's practical remedy if the recipient is acquired is already in the forms: terminate on notice and require return or destruction (F1 §§ 5, 6).

| Mutual | |
|---|---|
| Preferred | No assignment without consent, except to a successor in a merger, acquisition or transfer of all or substantially all of the business or assets, which is bound by the agreement. |
| Fallback | Consent not to be unreasonably withheld. |
| Prohibited | Free assignment. |
| Escalate | No. |
| Priority | Medium |
| Versus v1.2 | Unchanged. |
| Model clause | Yes, with `If missing`. Elements: consent requirement; successor exception; non-permitted assignment is void; binds and benefits permitted successors and assigns. Adaptable: F1 § 11, F2 § 12. |
| Sources | C12, F1, F2, M9 |

| Receiving | |
|---|---|
| Preferred | As mutual, plus assignment to an affiliate. |
| Fallback | Consent not to be unreasonably withheld, with the successor exception. |
| Prohibited | A clause treating a change of control of the recipient as an assignment; a restriction that binds the recipient only. |
| Escalate | No. |
| Priority | Medium |
| Versus draft | Agrees. |
| Model clause | Yes. Elements as mutual plus affiliates. Adaptable: F1 § 11. |
| Sources | C12, F1, F2 |

| Disclosing | |
|---|---|
| Preferred | No assignment by either party without consent, except to a successor of the business; and the discloser may require return or destruction on notice of the recipient's assignment or change of control. |
| Fallback | The F1 and F2 clause. |
| Prohibited | Free assignment by the recipient. |
| Escalate | Yes, to decide the stronger option: a one-sided clause barring the recipient's assignment "by operation of law" and on change of control, used where the recipient is a likely acquisition target of a competitor. |
| Priority | Medium |
| Versus draft | **Change.** The draft makes the one-sided clause Preferred. Both balanced forms let either party assign to a successor, and the discloser's real protection (terminate and recall the information) already exists, so the one-sided clause is better as an escalated option (question 8). If used, it must name change of control and operation of law expressly (C12). |
| Model clause | Yes, with `If missing`. Elements as mutual plus the recall right. Adaptable: F1 § 11. |
| Sources | C12, F1, F2 |

### 3.22 `nda.governing-law-venue` (Governing law and venue)

**Law and market practice.**
- Delaware's statute makes a choice of Delaware law conclusive when the parties are subject to the jurisdiction of Delaware courts and may be served, but it "shall not apply to any contract ... involving less than $100,000" (L5 § 2708(a), (c)). An NDA usually states no value, so the safe harbour may not apply; the general rule then asks for a substantial relationship to the chosen state or another reasonable basis, and yields to a fundamental policy of a state with a greater interest (M9, T), for example California on restraints of trade (L7). **Whether an NDA "involves" $100,000 is unsettled**; no case was found.
- A party organised in Delaware gives a relationship to Delaware. Where neither party has any Delaware link, a party's home state is the safer choice.
- Forum-selection clauses are enforced in all but exceptional cases (C14).
- Both forms choose **exclusive** jurisdiction of the federal or state courts in the chosen place (F1 § 9; F2 § 10). F2 adds: "either party may seek equitable relief or enforcement of a judgment in any court of competent jurisdiction."
- Market data: Delaware 46%, California 22%, New York 12%; over 96% of NDAs use the same state for law and courts (M1).
- The Court of Chancery's jurisdiction cannot be created by consent alone (T), so the clause should name "state and federal courts located in Delaware", not one court.

| Mutual | |
|---|---|
| Preferred | Delaware law where either party has a Delaware connection (otherwise the home state of one party); exclusive jurisdiction of the state and federal courts there; either party may seek equitable relief in any court of competent jurisdiction. |
| Fallback | The other party's home-state law and courts on the same mutual terms; or non-exclusive jurisdiction. |
| Prohibited | Exclusive venue in a place where neither party has a presence. |
| Escalate | No. |
| Priority | Medium (catalogue default High; Medium is supportable for a mutual NDA). |
| Versus v1.2 | **Change for attorney decision.** v1.2 prefers non-exclusive Delaware courts. Both balanced forms use exclusive jurisdiction, which avoids parallel suits, and F2's equitable-relief carve-out keeps the flexibility v1.2 wanted. Also make the Delaware default conditional on a Delaware connection, given § 2708(c). |
| Model clause | Yes, with `If missing`. Elements: governing law without regard to conflict-of-laws rules; exclusive jurisdiction and venue of the state and federal courts located in the chosen state; each party submits to that jurisdiction (needed for § 2708(a)); carve-out for equitable relief and enforcement of judgments in any competent court. Adaptable: F1 § 9, F2 § 10. |
| Sources | L5, L7, C14, F1, F2, M1, M9 |

| Receiving | |
|---|---|
| Preferred | Law and exclusive courts of Delaware or of the recipient's home state. |
| Fallback | Exclusive courts with the F2 equitable-relief carve-out; or non-exclusive venue. |
| Prohibited | Exclusive venue where the recipient has no presence; a jury waiver or fee-shifting clause that runs only against the recipient. |
| Escalate | No. |
| Priority | Medium |
| Versus draft | Agrees (question 7). Add the carve-out as an acceptable Fallback, because disclosers will ask for it and a balanced form contains it. |
| Model clause | Yes, with `If missing`. Elements as mutual, without the carve-out in the Preferred text. Adaptable: F1 § 9. |
| Sources | L5, C14, F1, F2, M1 |

| Disclosing | |
|---|---|
| Preferred | Delaware law (or the discloser's home state); exclusive courts there; the discloser may seek equitable relief in any court of competent jurisdiction. |
| Fallback | The other party's home state, keeping the equitable-relief carve-out. |
| Prohibited | Exclusive venue in the recipient's home jurisdiction, or in a place neither party is in, with no carve-out for equitable relief. |
| Escalate | No. |
| Priority | Medium |
| Versus draft | Agrees. The carve-out is supported by F2 § 10 (question 8); state exclusivity expressly. |
| Model clause | Yes, with `If missing`. Elements as mutual. Adaptable: F1 § 9, F2 § 10. |
| Sources | L5, C3, C14, F1, F2 |

### 3.23 `nda.confidentiality-of-agreement` (Confidentiality of the agreement and discussions)

**Law and market practice.**
- Both forms: "Each party's Confidential Information also includes the existence and status of the parties' discussions and information on the Cover Page" (F1 § 1; F2 § 2). F2 § 5(a) lets each party disclose the NDA's terms, in confidence, to current or prospective investors, lenders or acquirers.
- Delaware enforced a bar on disclosing the fact of negotiations (C3).
- The compelled-disclosure exception and the whistleblower savings clause apply to this information too (3.9, 3.19).

| Mutual | |
|---|---|
| Preferred | The existence and status of the discussions and the terms of the NDA are Confidential Information of both parties. |
| Fallback | Each party may disclose the NDA's existence and terms, in confidence, to investors, lenders or acquirers (F2). |
| Prohibited | n/a |
| Escalate | No. |
| Priority | Low |
| Versus v1.2 | Unchanged; F2's permitted disclosure added as Fallback. |
| Model clause | Yes (optional insert; no `If missing`). Elements: existence and status of discussions; terms of the NDA; treated as each party's Confidential Information. Adaptable: F1 § 1, F2 §§ 2, 5(a). |
| Sources | C3, F1, F2 |

| Receiving | |
|---|---|
| Preferred | Neither party discloses the existence or terms of the NDA or the discussions, except to Representatives or as required by law. |
| Fallback | n/a |
| Prohibited | A restriction that binds the recipient only. Redline; no escalation. |
| Escalate | No. |
| Priority | Low |
| Versus draft | Agrees. |
| Model clause | Yes (optional). Elements as mutual, stated as a mutual duty. Adaptable: F1 § 1. |
| Sources | F1, F2 |

| Disclosing | |
|---|---|
| Preferred | The existence and terms of the NDA and the discussions are the discloser's Confidential Information. |
| Fallback | Mutual treatment (F1, F2). |
| Prohibited | n/a |
| Escalate | No. |
| Priority | Low |
| Versus draft | Agrees; add the mutual Fallback. |
| Model clause | Yes (optional). Adaptable: F1 § 1. |
| Sources | C3, F1, F2 |

### 3.24 `nda.housekeeping` (Housekeeping)

**Law and market practice.**
- These are facts for the business to confirm, not positions: correct legal entities, effective date, notice details, signatory authority, signature blocks. Both forms use a cover page for them and provide for written notices to the addresses given, counterparts and electronic copies (F1 § 11; F2 § 12).
- Three items deserve a comment because they change the legal result: (a) an entire-agreement clause can replace an earlier NDA between the same parties, including one with longer protection (a written NDA displaces other duties, C1, C13); (b) disclosures made before the effective date are covered only if the definition says so (3.1); (c) an individual who signs in a personal capacity triggers 3.19.

The position is the same for all three sides:

| Mutual / Receiving / Disclosing | |
|---|---|
| Preferred | Effective date, legal names, notice details and signatory authority confirmed. |
| Fallback | n/a |
| Prohibited | Prior signature artefacts or another deal's names left in the document. |
| Escalate | No. |
| Priority | Low |
| Versus v1.2 and drafts | Unchanged. Add the three comment triggers above to the reviewer guidance. |
| Model clause | **No model language.** Comment only; the reviewer does not edit. |
| Sources | C1, C13, F1, F2 |

## 4. Answers to the nine README questions

| # | Question | Recommendation | Basis |
|---|---|---|---|
| 1 | Term: 2 years (v1.2) or 3 years (older baseline)? One-sided: disclosing 3 (fallback 2), receiving 2 (fallback 3, escalate above 5)? | Keep **2 years** for the mutual standard and bring `baseline-mutual.md` into line. Keep the one-sided numbers as drafted. Lower the mutual Fallback floor to "not less than 1 year with the trade-secret tail" (18 months stays acceptable). Decide whether the period runs from each disclosure or from one end date; one end date is simpler and is what both forms do. | No law fixes a number. Data: 1 year is the commonest period among SaaS NDAs and a finite period is more likely to be signed (M1); commentary 2 to 5 years; NIH forms 3 to 5 (F5). The legally important part is the trade-secret tail (C7, L3; F1 cover page). |
| 2 | DTSA notice: (a) needed between companies? (b) is the paraphrase adequate? (c) is "binds an individual" the right trigger? | (a) **Not required** between two companies. Include a short regulator-reporting savings clause in every NDA; include the DTSA notice only when an individual is bound. (b) The paraphrase is accurate. The statute prescribes no wording; follow its text more closely, which is free to copy. The policy cross-reference route fits an employer with a reporting policy, not a business NDA. (c) Refine the trigger to: the counterparty is an individual, or an individual signs or joins in a personal capacity (typically a contractor or consultant). | L1 § 1833(b)(3)(A) ("employer ... employee"), (b)(3)(B), (b)(3)(C), (b)(4); L6. |
| 3 | Should the four fragment entries become full clauses? | **Yes.** Give every model-language entry as a complete sentence or clause. Where the agreement already has the clause, the reviewer changes the fewest words needed; the full clause is what is inserted when it is missing. | A fragment cannot be inserted when there is no host sentence. CC BY text exists for all four: definition (F1 § 1, F2 § 2), independent development (F1 § 3(d)), use (F1 § 2), term and tail (F1 § 5 and cover page). |
| 4 | U.S. spelling in inserted text? | **Yes** for anything inserted into, or commented on, a U.S. agreement ("license", "unauthorized", "analyze", "anonymized"). Leave topic ids unchanged (`nda.no-licence-no-warranty`, `nda.data-use-licence-back` are stable ids). | The host documents, the U.S. Code (L3 § 1839(4): "license") and both forms use U.S. spelling. |
| 5 | Mutual remedies: "the Disclosing Party may seek" or "either party may seek"? | Either is correct. Keep "the Disclosing Party", defined so that it means whichever party disclosed. | Both forms use the discloser as the subject (F1 § 10, F2 § 11). |
| 6 | Add the AI-training bar to the mutual standard? | **Yes**, in the next version. Word it as no training or improvement of models and no input into tools that train on or retain the information; do not ban AI use. Add that outputs containing the information stay confidential. | Use outside the Purpose is already barred (L3 § 1839(5)); the express bar reflects emerging practice (M5) and has a CC BY source (F4). No case law yet. |
| 7 | Receiving positions to confirm | (i) Marking with 30-day designation as Preferred: **keep**, knowing it departs from both balanced forms and will often end at the two-limb Fallback. (ii) Independent development without a records requirement: **keep**, and add the F2 § 8 freedom-to-operate sentence. (iii) Third-party exclusion: **change** actual knowledge to "knew or had reason to know". (iv) No notice for routine regulatory examinations: **keep only for regulated recipients**. (v) Residuals: **restate**; Preferred is no residuals clause plus the freedom-to-operate sentence; proposing a true residuals clause is an escalated business decision. (vi) Exclusive Delaware venue: **keep**; accept the equitable-relief carve-out as Fallback; note the § 2708 limit. | (i) C1; F1, F2. (ii) L3; F2 § 8. (iii) L3 § 1839(5)(B)(ii). (iv) T only. (v) C8, F2, M2. (vi) F1 § 9, F2 § 10, L5. |
| 8 | Disclosing positions to confirm | (i) 15-day return with officer certification: **change to 30 days**; keep mandatory written certification; no source supports 15 days. (ii) Contemporaneous written records: **keep** as an opening position ("can document" is the supported floor). "No access" personnel for independent development: **move to an escalated option**. (iii) One-sided assignment clause: **move to an escalated option**; Preferred is the mutual clause plus a recall right. (iv) Injunctive-relief carve-out to any competent court: **keep**. (v) Pre-signing disclosures inside the definition: **keep**. | (i) F1 § 6, F2 § 7 ("promptly"). (ii) F1 § 3, F2 § 4, F3. (iii) F1 § 11, C12. (iv) F2 § 10. (v) C1, C13. |
| 9 | Priorities | Confirm: disclosing reverse engineering High; disclosing remedies High; receiving residuals Medium; receiving compelled disclosure High. Change: non-solicit High on all three sides (the disclosing draft has Medium); mutual reverse engineering High when tangible items or software are disclosed (v1.2 has Medium); whistleblower High when an individual is bound. Others as drafted. | L3 § 1839(6)(B); C3; C8; C3 and L8; L11. |

## 5. Every place v1.2 or the drafts should change

### 5.1 Mutual (v1.2 positions and the v1.3 draft)

| Topic | Change | Type |
|---|---|---|
| All with fragments (definition, independent development, purpose, term, compelled disclosure) | Full clauses instead of fragments | Model language |
| All | U.S. spelling in inserted text | Model language |
| `nda.definition-unmarked` | Add "in connection with the Purpose" and "in any form" | Position detail |
| `nda.oral-disclosure` | Fold into the definition; do not insert a second definition sentence (v1.3 draft) | Model language |
| `nda.exclusion-prior-possession` | "Rightfully"; "can demonstrate" or "can document"; consider `If missing` for the standard exclusions | Detail |
| `nda.exclusion-third-party` | Fallback: "knew or had reason to know" instead of actual knowledge | **Position** |
| `nda.one-sided-carveouts` | Remove the v1.3 drafted model language; no model language | Model language |
| `nda.purpose-limited-use` | Care standard: own-information standard with a reasonable-care floor; open-ended Purpose added to Prohibited | Position detail |
| `nda.representatives` | Model clause to define Representatives and state the conditions; third-party tools count only if bound | Model language |
| `nda.reverse-engineering` | Priority High when tangible items or software are disclosed; express right to reverse engineer added to Prohibited | Priority |
| `nda.data-use-licence-back` | Add the AI-training bar; replace the "improve the services" Fallback with a narrow mutual feedback clause; aggregated-data rights escalate | **Position** |
| `nda.return-destruction` | Destruction triggered by written request, use stops at expiry; retention wording from the forms | Position detail |
| `nda.term` | Keep 2 years; Fallback floor 1 year with tail; choose the measuring date; align `baseline-mutual.md` | Position detail |
| `nda.non-solicit` | No-hire added to Prohibited; California escalation; antitrust reason in the rationale | Position detail |
| `nda.whistleblower-dtsa` | Remove `[verify]`; two-part clause; refined trigger; notice follows the statute's text | Model language |
| `nda.trade-secret-preservation` | Savings sentence only; duration stays in the term clause | Model language |
| `nda.governing-law-venue` | Exclusive courts with an equitable-relief carve-out instead of non-exclusive; Delaware default conditional on a Delaware connection | **Position** (attorney decision) |
| `nda.confidentiality-of-agreement` | Fallback: disclosure of the NDA's terms to investors, lenders or acquirers in confidence | Position detail |
| `nda.housekeeping` | Three comment triggers (superseded earlier NDA, pre-signing disclosures, individual signatory) | Guidance |

No change: `nda.exclusion-independent-development` (apart from the fragment), `nda.compelled-disclosure` (apart from the fragment), `nda.copying-and-breach-notice`, `nda.no-licence-no-warranty`, `nda.residuals`, `nda.remedies`, `nda.assignment`.

### 5.2 Receiving v1.0 draft

| Topic | Change |
|---|---|
| `nda.oral-disclosure` | "All oral disclosures protected" is redlined, not escalated |
| `nda.exclusion-independent-development` | Add the freedom-to-operate sentence (F2 § 8) as a required element |
| `nda.exclusion-third-party` | "Knew or had reason to know" instead of actual knowledge |
| `nda.representatives` | Remove "financing sources" from the default list |
| `nda.compelled-disclosure` | Routine-examination carve-out only for regulated recipients |
| `nda.residuals` | Restate Preferred (no clause; freedom to operate under 3.4); proposing residuals is escalated |
| `nda.non-solicit` | California escalation |
| `nda.remedies` | Escalate only liquidated damages, indemnity and fee-shifting |
| `nda.governing-law-venue` | Equitable-relief carve-out accepted as Fallback |
| `nda.whistleblower-dtsa` | As mutual |

### 5.3 Disclosing v1.0 draft

| Topic | Change |
|---|---|
| `nda.definition-unmarked` | Add "in connection with the Purpose" |
| `nda.oral-disclosure` | Written-confirmation condition accepted only on escalation |
| `nda.exclusion-independent-development` | "No access" personnel moved from Preferred to an escalated option |
| `nda.exclusion-third-party` | Fallback: "knew or had reason to know" |
| `nda.one-sided-carveouts` | Remove the drafted model language |
| `nda.representatives` | Professional-advisor exception to the written-obligation rule; third-party tools |
| `nda.copying-and-breach-notice` | Absence is `If missing`: add, not escalate |
| `nda.data-use-licence-back` | Drop the "improve the services" Fallback; add third-party tools and outputs |
| `nda.return-destruction` | 30 days instead of 15; keep mandatory certification |
| `nda.non-solicit` | Any non-compete escalates, whichever party it binds; priority High |
| `nda.assignment` | One-sided clause moved to an escalated option; Preferred is the mutual clause plus a recall right |
| `nda.confidentiality-of-agreement` | Mutual treatment as Fallback |
| `nda.whistleblower-dtsa` | As mutual |

## 6. Model language: where to have it

| Decision | Topics |
|---|---|
| Model language, adaptable from CC BY text (attribution required) | definition, oral (as an element of the definition), the three exclusions, purpose, representatives, compelled disclosure, reverse engineering (F2), data use (F4), no licence, return, term, remedies, assignment, governing law, confidentiality of agreement |
| Model language, original words (public-domain statutory terms may be used) | whistleblower and DTSA notice, trade-secret preservation, copying and breach notice, the receiving-side designation rules |
| No model language: absence is the position | residuals, non-solicit (all sides), one-sided carve-outs (mutual, disclosing) |
| No model language: comment only | housekeeping |

Attribution when F1, F2 or F4 text is adapted: name the form and version, state the CC BY 4.0 licence, and state that the text was modified. Record the pin (URL, licence, SHA-256 in section 2.3) in `sources.md` before adapting, as that file requires. Confirm the licence of F3 before adapting any of its optional clauses.

## 7. Matters outside the 24 topics that the research turned up

| Gap | Why it matters | Source |
|---|---|---|
| Public-availability exclusion has no topic id | It is the first of the four standard exclusions in both forms ("is or becomes publicly available through no fault of" the recipient) | F1 § 3(a), F2 § 4(a) |
| Export control | A balanced form bars export "in violation of export laws"; releasing controlled technology to a foreign person, even by inspection or orally, is a deemed export | F2 § 3(e), L9 |
| Third-party AI tools as a disclosure channel | Handled in this file under Representatives and data use; could be its own topic | M5, F4 |
| No obligation to disclose or to proceed | In both forms' general clause | F1 § 11, F2 § 12 |
| Earlier NDA superseded by an entire-agreement clause | Can shorten protection already given | C1, C13 |
| Privilege | Sharing privileged material under an NDA does not by itself keep the privilege; a non-waiver clause is an M&A or litigation term and outside this scope | T |
| Feedback and affiliates | Optional clauses in a balanced form's playbook | F3 |

## 8. Where the law or market practice is unsettled

1. **Residuals clauses**: no appellate authority; one district-court pleading ruling (C8).
2. **Fixed-term NDAs and trade-secret status**: courts differ on whether expiry shows a failure of reasonable measures (C7). The trade-secret tail avoids the question.
3. **Irreparable-harm stipulations**: strong weight in Delaware state court (C3), qualified by later Chancery decisions (C4); some weight but no substitute for proof in federal court (C5).
4. **Employee non-solicits between businesses**: rule of reason if ancillary (L11 fn. 15, C11); California's § 16600(c) and the employment-setting cases leave the result uncertain there (L7, C11). The status of the 2025 DOJ and FTC guidelines under the current agencies was not confirmed (L11).
5. **Delaware law for an NDA with no Delaware connection**: the statutory safe harbour excludes contracts "involving less than $100,000" (L5); no case found applying that to an NDA.
6. **AI training and AI tools**: no statute or case; practice is forming (M5).
7. **Whether a general trade-secret savings clause overrides a specific marking or term clause**: untested; specific NDA terms controlled in C1.
8. **Reach of SEC Rule 21F-17 to a business NDA never enforced against an individual**: not decided; the rule's text is broad (L6).
9. **Day counts** (30-day designation, 30-day return, 12-month non-solicit): no legal source; these are conventions and business choices.

## 9. Limits of this research

- Opinions marked S were not read in full; opinions and statutes marked T were not re-verified today. Cite-check both before publishing any rationale that names them. California code sections (L7) and the Federal Rules (L8) are in this group.
- Recipient-side and discloser-side positions that go beyond the two balanced forms rest on case law and commentary, not on a permissively licensed one-sided form; none was found.
- Market data (M1) comes from one vendor's SaaS customers in 2022.
- This file is research for drafting. An attorney admitted in the relevant state decides the positions.
