# Legal research: the six draft rules excluded since draft2 (SA123, SA231)

Date: 2026-12-20. Web research (Fable, high effort), asked for by the owner. It replaces the "needs a legal reading" hand-off in `issue-4352-draft-exclusions.md` and `task-213-full-rule-set-release.md`. It is research, not counsel verification: the drafts stay `migrated-draft`, and each "A practitioner should still confirm" list stays open. No draft was edited.

Source handling:
- **Extracted and read locally:** CNIPA Examination Guidelines 2023 (Chinese, a JETRO-hosted copy), the Israel Designs Regulations 2019 (ILPO), and the ILPO renewal page.
- **Through a fetch tool that relays short verbatim quotes:** the CNIPA Implementing Regulations, the CNIPA fee announcements and replies, the Israeli Designs Law, and the Ordinance. Re-read these before counsel verification.
- **Law-firm notes:** used as corroboration only.

## Answers in brief

| Drafts | Finding | Correction |
|---|---|---|
| CN t4 | A second extension is a real CNIPA option. | Keep t4, anchored on `due` + P2M (the same date as t3). |
| CN `bar` | `due` + 2M is not the restoration deadline; it is only the latest date under a 2-month total extension. | — |
| IL | A design filed on 2018-08-07 falls under the new Law (25 years). | Narrow D3744's upper bound to 2018-08-06 inclusive. D3743 is right as drafted. |

## A. China (CNIPA)

### A1. Response periods and the base date

| Case | Period | Confidence |
|---|---|---|
| Invention, first OA | 4 months (Guidelines Part V Ch.7 §1.2; Part II Ch.8 §4.10.3) | High |
| Invention, subsequent OAs | 2 months (Guidelines; CNIPA reply 2022) | High |
| Utility model and design, first notice | 2 months by the general designated-period rule; the period printed on the notice governs. The Guidelines set no UM- or design-specific period. | High, as a default |
| Hague design designating CN | 4-month response to a refusal | High |

Base date and computation:
- Periods run from the notice's service date (Part V Ch.7 §2.1(2)).
- **By post:** presumed served 15 days after issue (Rule 4).
- **Electronic, from 20 Jan 2024:** served on the date the notice enters the party's system, with no 15 days (Rule 4; Part V Ch.6 §2.3.1; Announcement 559 Art. 7).
- **Electronic notices issued before 20 Jan 2024:** issue + 15 days. Seen only in search summaries, not verified.
- **Rule 5:** a month period ends on the corresponding day, or the month's last day; an end date on a holiday rolls to the next working day. The drafts' `roll: none` does not reflect this.

### A2. Extension of a designated period

| Point | Finding | Confidence |
|---|---|---|
| Request and fee | Rule 6 para 4: request before expiry, with reasons. The fee is due before expiry and counted per month. | High |
| Guidelines Part V Ch.7 §4.2 | A part month counts as a month. An extension may not exceed two months. For the same notice, generally only one extension is allowed. CNIPA quoted this in its 20 Jun 2024 reply on second extensions. | High, on the text |
| Second extension | Exists: the fee schedule lists a first extension at CNY 300 per month and a further extension at CNY 2,000 per month. Granting it is discretionary. Restoration costs CNY 1,000. Announcement 594 (2024) did not change these fees. | High that it exists; Medium on how often it is granted |
| Maximum total | Not settled by the primary text: the 2-month cap may be cumulative or per request. Firm notes say per request (2 + 2 = 4 months; a third request is refused). | Low–Medium |

### A3. t4 and `bar`

A first 1-month extension plus a second 1-month extension ends at the original due date + 2 months under either reading of the cap.

**Recommended t4 (all four drafts):**
- Anchor on member `due` (itself anchored on the root `actionBaseDate`, as t2 and t3 already are), + P2M.
- Activation unchanged: on `Extended` of the 1-month member (t2 in L1400, L3753 and L3754; t3 in L1402).
- Notes: a second request, discretionary, CNY 2,000 per month, with the request and fee before the first-extended date.

Caveats:
- **Month ends:** `due` + 2M can be 2–3 days later than (`due` + 1M) + 1M. For example, a due date of 30 Jan gives 30 Mar, against 28 Mar. No primary text was found on how CNIPA computes it; the extension approval notice's date should override.
- **"Final" is house policy:** under the per-request reading, neither t3 nor t4 is strictly final.

**`bar`:**
- Restoration (Rule 6 para 2; Part V Ch.7 §6.2) runs 2 months from receipt of the loss-of-rights notice, not from the due date.
- CNIPA processes a missed time limit one month after expiry (Part V Ch.7 §3.2), so that notice comes more than a month after the due date. `bar` therefore cannot be the legal bar. It is earlier than the real one, which is safe.
- Restoration belongs in its own rule: triggered by the Notice of Deemed Withdrawal, the service date + 2 months, not extendable.
- If 4-month extension practice is adopted, a validly extended date could fall after a terminal `bar`.

### A4. Utility models, designs, PCT and Hague

- **Utility models and designs:** the same extension regime (Part I Ch.2 §3.4 and Ch.3 §3.4 refer to Part V Ch.7 §4); only the base period differs.
- **PCT national phase (XX-PAT-NP, XX-UM-NP):** no separate rule found (Part III Ch.2). Medium–High confidence, because this rests on the absence of a special rule.
- **Hague designs:** a 4-month refusal response. CN-DES-L3753's P2M would be wrong for them if they are docketed as `XX-DES-APP`.

### A5. Per draft

| Draft | `due` | t2/t3 | t4 corrected |
|---|---|---|---|
| CN-PAT-L1400 | base + P4M, correct | correct | `due` + P2M, activate on t2 Extended |
| CN-DES-L3753 | base + P2M, correct as the default (handle Hague separately) | correct | `due` + P2M, activate on t2 Extended |
| CN-UM-L3754 | base + P2M, correct as the default | correct | `due` + P2M, activate on t2 Extended |
| CN-PAT-L1402 | base + P2M, correct | correct | `due` + P2M, activate on t3 Extended |

A Chinese practitioner should still confirm:
1. Whether the extension cap is cumulative or per request, and how reliably a second request is granted.
2. How a second extension is computed at month ends.
3. That the fees are current.
4. How the service date is set for e-notices issued before 2024 and for paper service.
5. That UM and design first notices carry 2 months in practice, and how Hague designs are docketed.
6. The Rule 5 holiday roll.

## B. Israel

### B1. Designs Law 5777-2017

| Item | Finding | Confidence |
|---|---|---|
| Publication | 7 Aug 2017 (Sefer HaChukim 2662) | High |
| Commencement | One year after publication, 7 Aug 2018 (s.128(a)) | High |
| Ordinance amendment | The amended Ordinance ss.33 and 37A took effect on 7 Aug 2017 (s.128(b)(1)) | High |
| Governing law | Ordinance s.3B keeps a design under the Ordinance if, on the eve of commencement, an application had been filed or the design was registered or made public. Filings up to 6 Aug 2018 stay under the Ordinance; a filing on 7 Aug 2018 is under the Law. | High, on the text |
| Term | s.39: 25 years from the filing date of the registration application (not the priority or registration date) | High |
| Renewals | Before the end of years 5, 10, 15 and 20 from filing (reg. 41(b)); payable from 6 months before; a 6-month late period (s.41); an unpaid design lapses back-dated (s.42) | High |

### B2. The old regime (Patents and Designs Ordinance)

| Item | Finding | Confidence |
|---|---|---|
| Anchor | s.33(1): 5 years from registration; s.30(5): the registration date is the application date. So the term runs from the Israeli filing date. | High |
| Before 2017 | 15 years maximum (5 + 5 + 5) | High |
| Amendment No. 10 (2017) | Added s.33(3A), a fourth period of 3 years, giving 18 years maximum, in force 7 Aug 2017 | High |
| Who gets 18 years | s.129(a): designs that on 6 Aug 2017 were registered and whose s.33(3) period had not elapsed, or that had lapsed with a late-renewal request filed | High, on the text |
| A 2002 amendment raising the term? | No. Amendment No. 7 (Jun 2002) changed s.52 (priority), not s.33. | Medium–High |
| Is 2002-08-07 a real boundary? | It is derived, not statutory: the publication day minus 15 years. Earlier filings had used their full 15 years and stay at 15. The exact edge day depends on how "not elapsed" is counted. | Medium |
| Filings 2002-08-07 to 2018-08-06 | Under the Ordinance: up to 18 years from filing, subject to renewals. ILPO: designs last up to 18 years. | High |
| Priority | s.52 substitutes the foreign date only for novelty, so the term runs from the Israeli filing date | Medium |

As of 2026-12-20, every design filed before about 20 Dec 2008 is past even an 18-year term. The 2002 bound therefore matters only for historical records.

### B3. Per draft

| Draft | Recommended rule | Confidence |
|---|---|---|
| IL-DES-D3743 | Filing date ≥ 2018-08-07 inclusive; expiry = Israeli filing date + 25 years (the maximum, conditional on renewals). Correct as drafted. | High |
| IL-DES-D3744 | Filing date 2002-08-07 inclusive to **2018-08-06** inclusive; expiry = filing + 18 years (the maximum, conditional on renewals). Only the upper bound is wrong; earlier filings would be + 15 years, and no draft covers them. | High on the upper bound and term; Medium on the lower-bound day |

An Israeli practitioner should still confirm:
1. The 6/7 Aug 2018 reading of s.3B, including a design made public before commencement but filed after it.
2. Whether designs registered under the Ordinance after 6 Aug 2017 also get the fourth period. ILPO says 18 years for every design; s.129(a) literally covers designs registered on the eve of publication.
3. The exact lower-bound day, and whether a 15-year rule for earlier filings is wanted.
4. The term anchor for old-regime priority filings.
5. Whether "expiry" should be the maximum term or the next renewal date.
6. Hague registrations designating Israel, which were not researched.

## Sources

China:
- [Implementing Regulations 2023](https://www.cnipa.gov.cn/art/2023/12/21/art_98_189197.html)
- [Guidelines 2023, Chinese, JETRO-hosted copy](https://www.jetro.go.jp/ext_images/world/asia/cn/ip/law/pdf/section/20240120_2.pdf)
- [CNIPA reply on second extensions, 2024-06-20](https://www.cnipa.gov.cn/art/2024/6/20/art_707_374.html)
- [CNIPA reply to NPC proposal 6463, 2022](https://www.cnipa.gov.cn/art/2022/8/11/art_516_177259.html)
- [Announcement 244 (fees)](https://www.cnipa.gov.cn/art/2017/6/20/art_74_27458.html)
- [CNIPA English fee page](https://english.cnipa.gov.cn/col/col3000/index.html)
- [Announcement 594 (2024)](https://www.cnipa.gov.cn/art/2024/8/6/art_74_194102.html)
- [Announcement 559, transitional measures](https://www.cnipa.gov.cn/art/2023/12/21/art_66_189190.html)
- Secondary: [Foundin, 2024-08-26](https://www.foundin.cn/en/industry-news/117.html); [Linda Liu & Partners](https://www.lindapatent.com/cn/info/insights_foreign/974.html)

Israel:
- [Designs Law, Hebrew (Nevo)](https://www.nevo.co.il/law_html/Law01/501_659.htm)
- [Designs Law, unofficial English (WIPO Lex)](https://www.wipo.int/wipolex/edocs/lexdocs/laws/en/il/il118en.pdf)
- [Patents and Designs Ordinance (Nevo)](https://www.nevo.co.il/law_html/Law01/P187_001.htm)
- [Designs Regulations 2019 (ILPO)](https://www.gov.il/BlobFolder/legalinfo/designs-law/en/designs_Design-regulations-2019.pdf)
- [ILPO renewal service page](https://www.gov.il/he/service/design_renewal)
- Secondary: [World Trademark Review, 2019](https://www.worldtrademarkreview.com/global-guide/designs/2019/article/protecting-and-enforcing-design-rights-israel); [Reinhold Cohn, 2018-11-12](https://www.rcip.co.il/en/?p=4668)

The official Sefer HaChukim print was not opened.

## Applied (2026-12-20, owner's go)

Applied to the drafts (still `migrated-draft`, not counsel-verified):
- **CN-PAT-L1400, CN-DES-L3753, CN-UM-L3754, CN-PAT-L1402:** member t4 now anchors on `due` + P2M. It was the 1-month member's date + P1M. Activation is unchanged.
- **IL-DES-D3744:** the filing-date range now ends at 2018-08-06 inclusive.

`assemble ... --updatable-field asset.dates.expiry` on this tree gives:
- 1,451 of 1,492 drafts included (was 1,445);
- 0 `error-findings` (was 6);
- the other exclusions unchanged (superseded 27, deferred-u14 14).

Warnings: RV026 rose to 1,451 (one per included draft), and SA114 fell from 53 to 47 (task types the six drafts now use).

Not done, and still open for counsel:
- a separate CN restoration rule, triggered by the Notice of Deemed Withdrawal, 2 months from service;
- the Rule 5 holiday roll (the drafts use `roll: none`);
- Hague designs designating CN (4 months);
- a 15-year IL rule for filings before 2002-08-07;
- the A5 and B3 confirmation lists above.

The committed `2027.Q1-full-draft2` release is unchanged; the next full cut picks these drafts up.
