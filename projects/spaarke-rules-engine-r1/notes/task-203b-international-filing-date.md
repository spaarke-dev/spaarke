# Task 203b: which date a rule counts from on a PCT phase right

> Draft, not counsel-verified. The list below is `content/docketing/migration/phase-date-classes.json`; change that file, then this table.

## The rule

Owner, 26 December 2026: the filing date of a right that came through the PCT is the international filing date, never the day of entry.

| Date | Fact | Legacy field |
|---|---|---|
| International filing date | `asset.dates.filing` | Filing Date |
| Day of entry into the national or regional phase | `asset.dates.nationalPhaseEntry` | Local Filing Date |
| Priority date, else the filing date | `asset.dates.earliestPriority` | Priority Else Filing Date |

The class of a rule comes from its legacy field and its period. Where these left a doubt (mostly a short period from the filing date, which ends before any entry), the office's chapter of the WIPO PCT Applicant's Guide decides. What that does not settle is a doubt: the draft keeps the earlier date and the question is in the list.

## Result

135 rules match a right in the national or regional phase (`XX-PAT-NP`, `US-PAT-NS`, `EP-PAT-EPCT`, `XX-PAT-REGPCT`, `XX-UM-NP`, `XX-UM-REGPCT`) and read one of the three dates. Two more are on the list for their doubt only (class none): `WO-PAT-L1482` counts on the international application itself, and `EP-PAT-L3606` reads the day of a notice.

| Class | Rules | With a doubt |
|---|---|---|
| International filing date | 30 | 19 |
| Entry | 44 | 19 |
| Priority | 61 | 30 |
| None | 2 | 2 |
| All | 137 | 70 |

DE-PAT-L44 (seven years) and JP-PAT-L162 (three years) already read `asset.dates.filing`, so by the owner's rule they were right; golden cases now hold them there (`-PCT` for phase rights).

## What changed

Example right for all dates in this note: priority 15 March 2023, international filing date 14 March 2024, entry 9 October 2025. Where the office takes no entry after 30 months, the example enters on 15 August 2025.

The rule for a change (task round 2): a draft moves to a later date only when the source is clear. Where a doubt remains the earlier date stays, unless it lies before any possible entry. "Before any possible entry" is read at the normal time limit, 30 or 31 months from the priority date. An applicant can also ask for an early entry (PCT Articles 23(2) and 40(2)); the old dates of OA and BR could then lie after the entry, so for these the source has to carry the change too.

### Dates that are later than before

| Draft | Before | After | Source | Why the later date stands |
|---|---|---|---|---|
| `OA-PAT-L1824-PCT`, `OA-UM-L2742-PCT` (assignment of priority) | 14 September 2024 | the day of entry: 15 August 2025 | Legacy rules 1824 and 2742, held to the entry; PCT Applicant's Guide OA, version of 3 July 2026, gives no period | The old date lies before a normal entry, so the day of entry is the earliest date there is. After an early entry the old date stays: entry on 3 June 2024, due on 14 September 2024. The six months from the entry (task round 1) stood in the version of 20 March 2025 only and are gone |
| `BR-PAT-L3344` in place of `BR-PAT-L3345` (inventor) | 10 September 2024 | 15 September 2025 | PCT Applicant's Guide BR, version of 1 October 2026: within the time limit for the entry, 30 months from the priority date | The old date came from a legacy rule for other filings and lies a year before a normal entry. The draft gives the earlier of this limit and the 60 days from the entry of legacy rule 3344 |

### Dates that are earlier than before

While a legal doubt is open the draft gives the earlier date. Each of these drafts computes both readings and takes the earlier one (`earliestOf`), so an early entry on request is covered too. Gap **MG-19** marks them.

**A missing date.** A bound that has no date at all stops the date ("could not plan"). A missing priority date does not: the filing date takes its place without a word. That is right only when no priority is claimed. When the priority date was just not recorded, every date that counts from it, and every limit for the entry, is up to twelve months too late. The engine has no message for this (`missing_fact` comes only when both dates are missing; the facts of the Task show the priority date as empty), so a draft cannot give one. The priority date has to be checked when the right is recorded.

| Draft | Before | After | The two readings |
|---|---|---|---|
| `KR-PAT-L3957` (translation) | 9 December 2026 | 15 October 2025 | 14 months from the entry (legacy); 31 months from the priority date (PCT Applicant's Guide KR, version of 1 December 2026) |
| `RO-PAT-L1888-PCT` (inventor) | priority on 16 June 2023, filed on Monday 17 June 2024: 17 December 2025 | 16 December 2025 | 18 months from the filing date (legacy); 30 months from the priority date (PCT Applicant's Guide RO, version of 1 January 2026). In the example of this note nothing changes: 14 September 2025 |
| `BR-PAT-L3344` (inventor) | 8 December 2025 (task round 2) | 15 September 2025 | 60 days from the entry (legacy); 30 months from the priority date |
| `OA-PAT-L1824-PCT`, `OA-UM-L2742-PCT` | 15 February 2026 (task round 2, entry on 15 August 2025) | 15 August 2025 | Six months from the filing date, no day before the entry (`latestOf`); six months from the entry (older version of the chapter) |

`KR-PAT-L3957` now gives the same day as `KR-PAT-L2951`, for the same translation: two Tasks. One of the two rules can go once the attorney has answered.

### Fourth round: the re-check of 27 December 2026

| Draft | Before | After | Source and reason |
|---|---|---|---|
| `EP-PAT-L3606` (observations under Rule 49ter PCT) | 17 November 2025 | the day of the notice, as a check: "Check the Notice and Docket the Period It Sets" | PCT Regulations, Rules 49ter.1(d) and 49ter.2(e): the office sets the period in its notice. A rule cannot read a period from an Action: schema v1 reserves `statedPeriod` (gap G7), and no sibling draft has another way. So there is no reply date, and a doubt |
| `WO-PAT-L1482` (national stage applications, "42 Mo. Countries") | 15 September 2026 | 15 September 2025 | No office in WIPO's table has 42 months; the longest limit is 34 (BA). Held to 30 months from the priority date, with a doubt. The other four drafts of this kind have 20, 21, 30 and 31 months, which offices have (`WO-PAT-L157`, `WO-PAT-L4021`, `WO-PAT-L159`, `WO-PAT-L160`) |
| `AP-PAT-L1812-M36` (examination, direct filings at AP) | 14 March 2027 (in `MULTI-PAT-L1812`) | 15 March 2026 | Chapter AP, AP.03: three years from the filing date or the priority date, whichever is earlier. The other offices stay in `MULTI-PAT-L1812` |
| `EP-PAT-L1805-PCT` (claims fees), `EP-PAT-L1807-PCT` (filing and search fees) | no date | 15 October 2025 | Chapter EP, EP.08 and EP.05: within the 31 months. New drafts that start on the entry (gap MG-20). The search fee is due only when a supplementary European search is made |
| `EP-PAT-L1807-PCT-DES` (designation fee) | no date | 15 October 2025 | Chapter EP, EP.06: the 31 months, or six months from the publication of the international search report if later. No fact has that publication, so the earlier date, with a doubt |
| `MULTI-PAT-L2892` (translation: DK, EE, FI, NO, SE) | 15 October 2025, no final date | 15 October 2025, final 15 December 2025 | The five chapters give two months more for a fee. DK, EE and SE: national fee within the 31 months, late fee within the two months; FI: both fees within the 31 months; NO: late fee within 30 days of an invitation |
| `BX-TM-L1213`, and `MULTI-TM-L1266` at BX | no date | they plan | They asked for the national route, but a direct filing at BX (`BX-TM-APP`) has the regional one. The converter now takes both routes there |
| `MULTI-UM-L3044` | label "4 Mo." | label "3 Mo." | The Action and the period are three months. The date does not change |

A list that is missing stopped nothing before; now `assemble` and `build-bundle` stop without it when there are migrated drafts.

### Third round: dates after the review of the drafts

Every draft that counts from the entry, or gives a date after the time limit for the entry, was read against the office's chapter. Where the chapter gives the period, the draft keeps it. Where it does not, the draft gives no date after the time limit for the entry, and the question is in the list. A legacy rule for offices with different limits is one draft per limit now: `{key}-M30` for 30 months, `-M31`, `-M21`, `-M20`; the draft without a suffix has the offices whose chapter gives the period, or whose limit is the legacy one. Limits: WIPO's table (see Sources).

| Draft | Before | After | Why |
|---|---|---|---|
| `MULTI-PAT-L2881-M30` (DJ, SM) | 9 November 2025 | 15 September 2025 | No period after the entry in the chapters |
| `MULTI-PAT-L2883-M30` (AZ, BN, ES, FR, HN, PA, RO, TN) | 9 December 2025 | 15 September 2025 | As above |
| `MULTI-PAT-L2883-M31` (AL, CZ, IS, MN, UA, UZ) | 9 December 2025 | 15 October 2025 | As above |
| `MULTI-PAT-L2884-M30` (KE, KW, LT, LV, ME, OM, SD, TH, TJ) | 9 January 2026 | 15 September 2025 | As above |
| `MULTI-PAT-L2884-M31` (AM, BG, BW, DE, KG, SY, TM, ZA) | 9 January 2026 | 15 October 2025 | As above |
| `TZ-PAT-L2884-M21` | 9 January 2026 | 15 December 2024 | As above; the limit is 21 months |
| `MULTI-PAT-L2887-M30` (EG, ZW); `IQ-PAT-L2887-M31` | 9 April 2026 | 15 September 2025; 15 October 2025 | As above |
| `MULTI-PAT-L2889-M30` (CL, MT, SA); `DZ-PAT-L2889-M31` | 8 December 2025 | 15 September 2025; 15 October 2025 | As above |
| `AE-PAT-L2890-M30` | 7 January 2026 | 15 September 2025 | As above |
| `MA-PAT-L2954-M31` | 9 January 2026, final 9 March 2026 | 15 October 2025 | The chapter MA names two periods |
| `MG-PAT-L2888` | 9 March 2026 | 15 September 2025 | No period in the chapter MG |
| `ID-PAT-L3956` | 8 November 2025 | 15 October 2025 | No period in the chapter ID |
| `EA-PAT-L2955` | 15 December 2025, final 15 February 2026 | 9 December 2025, final 9 February 2026 | The chapter EA gives two months, and two more for a fee; for an early entry they run from it. Entry at the time limit: 15 December 2025 and 15 February 2026 as before |
| `KP-PAT-L2953` | 15 December 2025, final 15 March 2026 | 15 September 2025, no final date | The chapter KP gives more time only for a fee, with two different periods |
| `OA-PAT-L1826`, `OA-PAT-L1829` | 15 March 2026 | 15 September 2025 | The chapter OA asks for the fee on the day of the entry and is silent on the translation |
| `LA-PAT-L3415-PCT` | 15 November 2025 | 15 September 2025 | The chapter LA is silent on the examination |
| `AO-PAT-L3644` | 8 December 2025 (task round 2) | 13 May 2024 | The chapter AO counts 60 days from the entry, the legacy source from the international filing date. Two sources, so the earlier date |
| `CA-PAT-L2900`, `CA-PAT-L2956` | 15 September 2025, final 15 September 2026 | 15 September 2025, no final date | Patent Rules, SOR/2019-251, s. 154: 42 months are the end of a request for reinstatement after an unintentional failure. The older late entry for a fee was for filings before 30 October 2019; the last of them ended on 30 April 2023, so no draft needs it |
| `RS-PAT-L3099` | 15 September 2025, final 15 March 2027 | 15 September 2025, no final date | The chapter RS gives 30 days more for a fee (15 October 2025), nothing after 48 months |
| `MULTI-PAT-L2902-M30` (AZ, GM, LR, LS, SM, TT, UG, ZW) | 15 October 2025 | 15 September 2025 | 30 months in WIPO's table; 31 only after a demand for preliminary examination, or no longer |
| `TZ-PAT-L2902-M21`, `TZ-PAT-L2893-M21` | 15 October 2025 (L2893: final 15 January 2026) | 15 December 2024 | 21 months; 31 after a demand |
| `LU-PAT-L2903-M20`; `LU-PAT-L2506-M20` | 15 September 2025; 15 October 2025 | 15 November 2024 | 20 months; 30 after a demand |
| `MULTI-PAT-L2506-M30` (GM, LR, LS, NG, TJ, TT, UG) | 15 October 2025 | 15 September 2025 | 30 months in WIPO's table |
| `MULTI-PAT-L2892-M31` (EP, UA) | 15 October 2025, final 15 December 2025 | 15 October 2025, no final date | EP: no source for the 33 months. UA: only an extension on request. For DK, EE, FI, NO and SE the 33 months have a source; their final date is back (fourth round) |
| `MULTI-PAT-L2893-M31` (HU, MZ, TM) | 15 October 2025, final 15 January 2026 | 15 October 2025, no final date | No source for the 34 months; MZ gives 90 days (13 January 2026) |
| `KR-PAT-L2951` | 15 October 2025, final 15 November 2025 | 15 October 2025, no final date | No source for the 32 months: the chapter KR gives no further month |
| `RO-PAT-L2891` | 15 September 2025, final 15 November 2025 | 15 September 2025, no final date | No source for the 32 months |
| `AP-PAT-L1812-PCT-M36` | 14 March 2027 | 15 March 2026 | Chapter AP, AP.03: three years from the international filing date or the priority date, whichever is earlier |

Kept, because the chapter gives the period: `MULTI-PAT-L2883` (BY, EA, GE, IT, JP, KZ, MX, TR: 9 December 2025), `KZ-PAT-L2882` (9 December 2025, final 9 February 2026), `LU-PAT-L2881` (9 November 2025), `MD-PAT-L2884` (9 January 2026), `QA-PAT-L2887` (9 April 2026), `LA-PAT-L2890` (7 January 2026), `NZ-PAT-L2954` (9 January 2026, final 9 March 2026), `AO-PAT-L3641` (32 months, AO.04: 15 November 2025), the final dates of `CN-PAT-L2392`, `CN-PAT-L2958`, `PH-PAT-L2952`, `PH-PAT-L2964`, `TR-PAT-L2898` and `SG-PAT-L3100` (late entry for a fee, WIPO's table), `OA-PAT-L1828` (36 months, OA.06: 15 March 2026). BY, KZ, LU, MD, MX and QA count from the end of the time limit; the drafts count from the entry, which is never later. GE, IT and TR count from the entry, as the drafts do.

**No draft for an office without a national phase.** AR, GC, HK, MO, TW (also BT, LB, NR, PY and codes such as AI, ZN, KI, SB, TV) are not PCT contracting states, or have no phase of their own (HK). Gone: `AR-PAT-L3342-PCT`, `AR-PAT-L3958`, `GC-PAT-L2321-PCT`, `GC-PAT-L2323-PCT`, `HK-PAT-L3372-PCT`, `HK-PAT-L3758`, `MO-PAT-L3386-PCT`, `TW-PAT-L1071-PCT`, `TW-PAT-L1074-PCT`; the offices are taken out of `MULTI-PAT-L1814-PCT` (AI, BT), `MULTI-PAT-L1890-PCT` (HK; now `BR-PAT-L1890-PCT`), `MULTI-PAT-L3955` (KI, SB, TV) and `MULTI-UM-L2797-PCT` (AR). The drafts for direct filings at these offices stay. The converter reads `PctOffices`, WIPO's list of the 159 contracting states: an office that is not on it is not taken for a member.

#### How each chapter was read

WIPO PCT Applicant's Guide, 26 December 2026, the page itself unless the table says otherwise. Not read means: held to the time limit, and a doubt where the draft gives anything later.

| Office | Read | Result |
|---|---|---|
| BY, EA, GE, IT, KZ, LU, LA, MD, MX, NZ, QA, TR | page | Period after the entry (or after the time limit): kept |
| JP | summary of the page | Two months from the entry: kept |
| AE, AZ, CL, DJ, DZ, EG, HN, IQ, KE, KW, OM, PA, RO, SA, SD, TH, TJ, TN, ZW, AL, AM, BN, BW, CZ, DE, ID, KG, MG, SY, TM, TZ, UZ, ZA | page | No period after the time limit: held to it, doubt |
| ES, MN, BG | page | A period only after an invitation: held, doubt |
| IS, UA | page | More time only for a fee: held, doubt |
| MA | page | Names two periods: held, doubt |
| FR, LT, LV, ME, MT, SM | page | National route closed: held at 30 months, doubt |
| HU, MZ | page | HU: within the limit; MZ: 90 days more: held, doubt |
| AO, AP, CA, KP, OA, RS, SK, BR, KR | page | See the rows above and the golden cases |
| DK, EE, FI, NO, SE | page (27 December 2026) | Two months more for a fee: kept |
| EP | page (27 December 2026) | Translation within the limit, no later date: held, doubt. Fees within the limit: new drafts |
| GM, LR, LS, NG, TT, UG (31 months) | not read | WIPO's table only: held, doubt |

#### Two drafts for one translation

At 18 offices two drafts give one right its translation date, so a right would get both Tasks. None was deleted. One of the two has a doubt that names the other, so a release needs a choice: the later one, or the listed one where the dates are the same. At BY, DE, LU and TR the later date is misleading, because the other source ends earlier. A test counts the offices from the drafts (an earlier version of this note said 19 and left out JP; the re-check said 20, but no draft gives a nineteenth).

| Offices | Draft without the question | Draft with it | Dates |
|---|---|---|---|
| AL, CZ | `MULTI-PAT-L2506` | `MULTI-PAT-L2883-M31` | the same: 15 October 2025 |
| BG | `MULTI-PAT-L2506` | `MULTI-PAT-L2884-M31` | the same |
| UA | `MULTI-PAT-L2892-M31` | `MULTI-PAT-L2883-M31` | the same |
| TM | `MULTI-PAT-L2893-M31` | `MULTI-PAT-L2884-M31` | the same |
| KR | `KR-PAT-L2951` | `KR-PAT-L3957` | the same |
| ES, TN | `MULTI-PAT-L1827` | `MULTI-PAT-L2883-M30` | the same: 15 September 2025 |
| RO | `RO-PAT-L2891` | `MULTI-PAT-L2883-M30` | the same |
| TJ | `MULTI-PAT-L2506-M30` | `MULTI-PAT-L2884-M30` | the same |
| TZ | `TZ-PAT-L2893-M21` | `TZ-PAT-L2884-M21` | the same: 15 December 2024 |
| EA | `EA-PAT-L2955` | `MULTI-PAT-L2883` | the same: 9 December 2025 |
| JP | `JP-PAT-L1394` | `MULTI-PAT-L2883` | the same |
| KZ | `KZ-PAT-L2882` | `MULTI-PAT-L2883` | the same; only the first has a final date |
| DE | `MULTI-PAT-L1827` | `MULTI-PAT-L2884-M31` | 15 September 2025, 15 October 2025 (the limit is 31 months) |
| TR | `MULTI-PAT-L1827` | `MULTI-PAT-L2883` | 15 September 2025, 9 December 2025 (two months from the entry) |
| BY | `MULTI-PAT-L2506` | `MULTI-PAT-L2883` | 15 October 2025, 9 December 2025 (the chapter: two months from the end of the time limit) |
| LU | `LU-PAT-L2506-M20` | `LU-PAT-L2881` | 15 November 2024, 9 November 2025 (the chapter: one month from the end of the time limit) |

At every other office of these rules there is one draft.

### Other changes

| Draft | Before | After | Source and reason |
|---|---|---|---|
| `IN-PAT-L2624-PCT` (Form 3) | not converted | 9 April 2026 | PCT Applicant's Guide IN, version of 1 July 2026: six months from the entry; the legacy rule says the same. A new date, not a later one |
| `IN-PAT-L2624` (Form 3, divisional) | not converted | six months from the divisional's own filing date | The other half of the same legacy rule |
| `EP-PAT-L1805`, `EP-PAT-L1807` (fees) | 15 April 2024, when no parent was recorded | no date from these rules | The legacy rules exclude a PCT parent, and the old date lies before a normal entry. The phase right has fee drafts of its own since the fourth round |

### Not changed: KG and MD

`MULTI-PAT-L3384-PCT` (examination, KG and MD) keeps 30 months from the international filing date: **14 September 2026**. The chapters KG (version of 28 May 2026) and MD (version of 1 June 2026) count the 30 months from the entry, which would give 9 April 2028, 19 months later. The old date does not lie before an entry, so it stays until a patent attorney has confirmed the later one.

Proposed rule, only after that confirmation: `MULTI-PAT-L3384-PCT` counts its 30 months from `asset.dates.nationalPhaseEntry`. In the converter this is one line: rule 3384 in `PhaseDateTaxonomy.CountsFromEntry`.

### Not changed: FI, HU and KZ

`MULTI-PAT-L2606-PCT` (filing fees) keeps two months from the filing date: 14 May 2024. Proposal, only after a patent attorney has confirmed it: leave out the phase filing types for FI and HU, where the national fee is due within the time limit for the entry (31 months from the priority date, 15 October 2025), and date KZ from the entry (two months, 9 December 2025).

## How

- `PhaseDateTaxonomy` (converter) lists the legacy rule whose period counts from the entry by law, the three that never applied to phase rights and the fees such a right owes with the entry instead (`DueWithEntry`), the reply whose period the notice sets (`PeriodInNotice`), a limit no office has (`NoOfficeHasLimit`), corrected labels (`CorrectedLabels`), those held to the time limit for the entry (`NotAfterEntryLimit`), the periods a chapter gives after it (`PeriodInChapter`) and the two held to the day of entry. `PctOffices` has the time limit of every office. The converter makes two drafts where direct filings and phase rights count from different dates or start on different Actions: `{key}` for direct filings, `{key}-PCT` for phase rights. A legacy local filing date over both kinds is split the same way; before, such a rule was not converted.
- `CanStartTests` asks of every committed rule whether it can start on the rights it matches, at each of its offices, and proves for every pair `{key}` and `{key}-PCT` that no right matches both (see "One draft per start").
- Gap **MG-18** marks a draft whose legacy field was "Filing Date" but which counts from the entry. **MG-17** now says that the question it asks is settled for phase rights. **MG-20** marks a new draft for a fee that the legacy rule leaves out for phase rights.
- The committed drafts are the converter's output for the changed files only; the five drafts with later hand edits are untouched.
- `PhaseDateClassesTests` reads every committed rule (release content, drafts, deferred drafts, spike). It fails on a rule that matches a phase right and is not on the list, on one that reads another date than its class, on a listed rule that is gone, on a second date or period (`notAfter`, `notAfterPeriod`) that the list does not name, and on a priority rule that does not take the priority date first at every step. Class `none` is for a rule that is on the list for its doubt only; it needs one. Two more tests ask for a doubt: on a draft for a time limit that no office has, and on one of two translation drafts for one right.
- `DraftGoldenTests` runs golden cases over drafts (`tests/unit/Spaarke.Rules.Cli.Tests/DraftGolden/`): the `golden` command reads release rules only.

## One draft per start

A phase right records `ASSET.NATIONAL_PHASE_ENTRY.RECORDED` only (`sprk_ipfilingtype_ref.json`: all six phase types), any other right `ASSET.FILING.RECORDED` only (`EP-PAT-UP` records nothing). Until this task 79 of the 86 rules of the classes filing and priority waited for the recorded filing, so they planned nothing for a phase right. Now:

- 34 drafts match phase filing types only: they keep their key and start on the entry.
- 45 matched both kinds and are two drafts now: `{key}` for direct filings starts on the filing, `{key}-PCT` for phase rights starts on the entry. Dates, period and governing date are the same in both (`RO-PAT-L1888-PCT` also has its limit, see above).

Before, these drafts planned nothing for a phase right. Now a doubt of the group "too early" becomes visible: such a draft makes a Task at the entry whose date is already over. That is the safe side, but it is work for a person until the attorney has answered.

A list of both codes in `match.trigger` was not possible: the schema and `RuleChecker.Match.cs` (`CheckTriggerList`, RV029) allow a list for a `CycleSchedule` only (task 405ad, rule 18). The engine was not changed.

In the third round seven of the 45 lost their `-PCT` half (offices without a national phase), and the rules held to a time limit became one draft per limit; a test checks that no office is in two of them.

**No right gets a Task from both drafts.** For all 47 pairs (38 of the 45, OA 1824 and 2742, IN 2624, four of rule 1812, which has a draft for AP and one for the other offices on each side, and three of the EP fees) the filing types exclude each other, the starts exclude each other, both drafts ask for a filing type (a right without one matches neither), and the slots differ. None of them reads the date of the Action.

**Can one right record both Actions?** Only after a change of its filing type; the IP module has this question.

**References.** No migrated rule names another one. The only files that name a migrated key are the class list, the golden cases and the reports; a test checks that each key exists.

### Drafts that cannot start on any right

`CanStartTests` reads the filing types, treaty groups, parents and creating Actions of the IP reference data and names every rule that no right can start. After this task 87 drafts are left, and no release rule. 86 of them are older than this task and have another cause. They are exceptions with a reason in the test; a new one fails it, and so does one that can start by now.

| Drafts | Cause |
|---|---|
| `EA-PAT-L1820` | See "Gives no date" |
| 33 drafts for the validation of a European patent (`AL-PAT-L1765` to `UP-PAT-L4033`) | They ask for a European parent, which among the patents of these offices only the filing type `XX-PAT-VAL` has, but list `XX-PAT-NP` or `XX-PAT-APP`. **The deadlines to request validation and to file the translation are among them** |
| 47 drafts for direct designs and trademarks at AP, BX, EA and OA | The reference table has no filing type for them: `XX-DES-APP` and `XX-TM-APP` are for national offices |
| `GB-DES-L2595` to `GB-DES-L2598` | They ask for a European Union design as the parent, which no listed filing type has |
| `US-TM-L3791`, `WO-TM-C1186` | Their test on the route and their test on the filing type exclude each other |

## Gives no date

For a phase right these drafts plan nothing, and no message says so. Until an attorney has answered, a person checks by hand. Same example right.

| Draft | Why there is no date | What a person has to check |
|---|---|---|
| `IN-PAT-L3797` (Form 3 after the examination report) | It applies to a right filed after 15 March 2024. The international filing date of the example is a day earlier, so the draft does not match, although the entry is later | For every phase right filed before 16 March 2024 that entered after it: with the first examination report, Form 3 within two months. Report of 10 June 2026: 10 August 2026 |
| `EA-PAT-L1820` (filing fees) | It asks for a Eurasian parent, but a phase right has a PCT application as its parent | At the entry: the filing fees within the time limit, 31 months from the priority date: 15 October 2025 |

### At some of its offices only

`CanStartTests` asks each office of a draft since the review. 45 drafts start at some of their offices and never at others, because the IP module has no filing type for the right there. The test names each of these rules with its offices and the reason. These have a period of their own, so a person has to check it by hand:

| Draft | Offices without a date | Task | What a person has to check |
|---|---|---|---|
| `MULTI-UM-L2797` | AR, BR, VN | File request for examination (direct utility model) | Three years from the filing date: filed on 14 March 2024, 14 March 2027. KR gets its date |
| `MULTI-UM-L2797-PCT` | BR, VN (AR has no national phase) | File request for examination (utility model in the national phase) | Three years from the international filing date: 14 March 2027. Start on the day of entry. KR gets its date |
| `MULTI-PAT-L3482` | BD, BM, CD, DJ, DM, DO, JE, KS, LA, LY, ME, MS, MW, MY, NG, NI, NP, PL, SC, ZM | File power of attorney with application (divisional) | The power of attorney goes in with the divisional, on its own filing day. CN and KR get their date |
| `MULTI-UM-L2705` | AZ, BY, CZ, GE, IT, KH, KZ, LS, PL, SV, UG | File power of attorney (utility model) | Two months from the filing date: 14 May 2024. AP gets its date |

The other 41:

| Drafts | Offices | Cause |
|---|---|---|
| 24 drafts from `MULTI-UM-L2842` to `MULTI-UM-L3074` (answers to office actions), 112 offices each | all but AP, CN, DE, FR, JP, KR, OA | A utility model has filing types at these seven offices only. By hand: the reply period is in the letter itself |
| `MULTI-UM-L2771`, `MULTI-UM-L2863-T1`, `MULTI-UM-L2863-T2` | 6 and 16 offices | As above |
| `MULTI-DES-D3079`, `MULTI-DES-D3080`, `MULTI-DES-D3087`, `MULTI-DES-L2073`, `MULTI-DES-L3927`, `MULTI-TM-L1255`, `MULTI-TM-L1266`, `MULTI-TM-L1410`, `MULTI-TM-L1480`, `MULTI-TM-L1495`, `MULTI-TM-L3830` | AP, BX, OA | No filing type for a direct design or trademark at a regional office, as for the 47 drafts above |
| `MULTI-TM-L1262` | WO | It asks for the national route, which an international registration does not have |
| `MULTI-PAT-L3691`, `MULTI-PAT-L3720` | UP | A European patent with unitary effect is recorded at EP, where the drafts start |


The 33 validation drafts above give no date either, for a European patent that is validated in a state. That is no phase right, but the same silence: check the deadline to request validation and to file the translation by hand.

## Follow-up: divisionals

Not part of this task; it will be corrected in a task of its own. On a divisional `asset.dates.filing` is its own filing day. The date of the first application comes with another branch. A draft that names a divisional filing type and counts from the filing date can therefore be **too late for a divisional**: `JP-PAT-L162` counts three years and `DE-PAT-L44` seven years from the divisional's own filing instead of the first application's.

| Kind | Drafts |
|---|---|
| Marked MG-17, counts from the filing date: can be too late | `CA-PAT-L1884`, `CA-PAT-L1892`, `CA-PAT-L3168`, `CA-PAT-L3170`, `DE-PAT-L44`, `IN-PAT-L1887`, `JP-PAT-L162`, `JP-PAT-L2422`, `MULTI-PAT-L1462`, `MULTI-PAT-L1877` |
| Marked MG-17, counts from the priority date, else the filing date: too late only when the divisional has no priority date recorded | `CA-PAT-L3114`, `DE-PAT-L2561`, `EP-PAT-L890`, `EP-PAT-L2944`, `EP-PAT-L3613`, `EP-PAT-L3620`, `GB-PAT-L54`, `GB-PAT-L2622`, `GB-PAT-L2909`, `US-PAT-L45` |
| Marked MG-17, plainly right: the period runs from the divisional's own filing, or from a notice | `EP-PAT-L1805` (claims fees), `US-PAT-L47` (information disclosure), `IN-PAT-L3797` (examination report) |
| Not marked, plainly right: the period runs from the divisional's own filing | `ANY-PAT-L2873`, `EP-PAT-L4025` (check for the receipt), `CN-PAT-L1398`, `JP-PAT-L2897`, `KR-PAT-L2012` (examination of a divisional), `DE-PAT-L3443` (translation), `EP-PAT-L1744`, `EP-PAT-L1808` (fees of a divisional), `IN-PAT-L2624` (Form 3), `MULTI-PAT-L3482` (with the application); release rules `US-PAT-IDS-FILING`, `US-PAT-BENEFIT-CLAIM-PARENT` |

Designs and trademarks have the same question (`XX-DES-DIV`, `XX-TM-DIV`); they were not looked at here.

## Follow-up: legacy "Claims Priority" is tested too widely

Not part of this task. Rules: `AR-PAT-L3342`, `CA-PAT-L3114`, `HK-PAT-L3372`, `JP-PAT-L2422`, `SG-PAT-L2353`.

The legacy field "Relationship to Parent" has one value. "Claims Priority" therefore excludes a divisional and a right in the national phase, which have their own value. The converter tests `asset.dates.earliestPriority` is set (gap MG-06), and that is also true for a divisional or a phase right with a priority date.

Example of a wrong match: a Japanese divisional with priority 15 March 2023, filed on 20 May 2026. `JP-PAT-L2422` plans "claim convention priority" for 20 July 2026. The legacy rule does not match, because the relationship is "Divisional" (run with the golden suite on the draft without its phase filing type).

A task could add the filing types that carry a priority claim of their own to these five rules (the direct filings), or give the converter a fact for the relationship.

## Doubts for a patent attorney

70 rules, the most urgent first: a wrong answer in part 1 or 2 can cost the right, one in part 5 only makes work too early. Same example right. "Ours" is the date of the draft.

**None can enter a release unnoticed.** The missing citation does not stop them: with `--allow-uncited-drafts` it is a warning, and `releases/2027.Q1-full-draft2` was built that way. So `assemble` (and `build-bundle` over a folder with the class list) now stops on every included draft with a `doubt` in `phase-date-classes.json` and lists the keys. `--accept-doubt KEY`, once per draft, takes it, and the coverage report of the release names it with its question. Without the class list both commands stop when there are migrated drafts.

**The gate protects new builds only.** The committed bundle `releases/2027.Q1-full-draft2` was built before it and holds 22 of the 70 rules (20 of the 65 of the round before), with their old dates.

### 1. No date, or our date could be too late

For the two without a date see "Gives no date". BY, LU, TR and DE (in part 3) are here too, because the later of two drafts can hide the earlier date.

| Country | Rule | Ours | Could be | Question |
|---|---|---|---|---|
| Europe | `EP-PAT-L3606` | the day of the notice, no reply date | the period the notice sets | Which period does the European Patent Office set in its invitation to file observations (Rule 49ter PCT), and does a fixed one stand in its Guidelines? Until then a person takes the date from the notice |
| Eurasia | `EA-PAT-L1820` | none | 15 October 2025 | Are the filing fees due within the time limit for the entry (31 months)? |
| India | `IN-PAT-L3797` | none (filed before 16 March 2024) | two months after the first examination report: report of 10 June 2026, 10 August 2026 | Does the 2024 regime for Form 3 depend on the international filing date or on the day of entry? |
| Kazakhstan; Georgia, Kenya, Tajikistan, Uzbekistan | `MULTI-PAT-L1812-PCT` | 14 March 2027 | KZ: three months after the notice on the formal examination, perhaps **earlier**; the others 9 October 2028 | GE, KE, TJ, UZ: is there a period of three years, and does it run from the international filing date or from the entry? KZ: the chapter gives three months from the notice of the result of the formal examination, which can end earlier. |
| Belarus, Turkey; Eurasia, Japan, Kazakhstan | `MULTI-PAT-L2883` | 9 December 2025 | BY 15 October 2025 (`MULTI-PAT-L2506`), TR 15 September 2025 (`MULTI-PAT-L1827`); EA, JP and KZ the same date in another draft | Two drafts give the translation date, and at BY and TR the other one is earlier. Which one is right? The other can go |
| Luxembourg | `LU-PAT-L2881` | 9 November 2025 | 15 November 2024 (`LU-PAT-L2506-M20`) | As above: one month from the entry, or 20 months from the priority date? |
| Eurasia | `EA-PAT-L2955` | 9 December 2025, final 9 February 2026 | 15 December 2025, final 15 February 2026 | The chapter counts from the request for an early entry. Does an entry shortly before the end of the time limit count as an early one? |

### 2. The time limit for the entry itself, held to the earlier date

| Country | Rule | Ours | Other reading | Question |
|---|---|---|---|---|
| Tanzania | `TZ-PAT-L2902-M21` | 15 December 2024 | 15 October 2025 | Is the limit 21 months from the priority date, or 31 because a demand for preliminary examination was filed? |
| Luxembourg | `LU-PAT-L2903-M20` | 15 November 2024 | 15 September 2025 | Is the limit 20 months from the priority date, or 30 because a demand for preliminary examination was filed? |
| AZ, GM, LR, LS, SM, TT, UG, ZW | `MULTI-PAT-L2902-M30` | 15 September 2025 | 15 October 2025 | Do AZ, GM, LR, LS, TT, UG and ZW still give 31 months after a demand for preliminary examination, and does the office record hold the demand? SM has closed its national route. |
| International applications | `WO-PAT-L1482` | 15 September 2025 | 15 September 2026 | For which offices were the 42 months meant? No office has them for the entry. In Canada they are the end of a request for reinstatement. If for none, the draft can go: the rules for 20, 21, 30 and 31 months stay |
| Serbia | `RS-PAT-L3099` | 15 September 2025 | 15 October 2025 for a fee; legacy 15 March 2027 | The office gives 30 more days for a fee (30 months and 30 days). Where does the legacy final date of 48 months come from? |
| Canada | `CA-PAT-L2900` | 15 September 2025 | 15 September 2026 (reinstatement) | Is a Task wanted for the last day to ask for reinstatement, 42 months from the priority date, and with which wording? |
| Canada | `CA-PAT-L2956` | 15 September 2025 | 15 September 2026 (reinstatement) | As CA-PAT-L2900. |

### 3. Translations, held to the time limit for the entry

| Country | Rule | Ours | Other reading | Question |
|---|---|---|---|---|
| Tanzania | `TZ-PAT-L2893-M21` | 15 December 2024 | 15 October 2025, final 15 January 2026 | The limit is 21 months, or 31 after a demand for preliminary examination: which one counts for the translation? |
| Tanzania | `TZ-PAT-L2884-M21` | 15 December 2024 | 9 January 2026 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of three months from the entry? The limit is 21 months, or 31 after a demand for preliminary examination. A second draft gives the same date (`TZ-PAT-L2893-M21`): choose one. |
| Luxembourg | `LU-PAT-L2506-M20` | 15 November 2024 | 15 October 2025; chapter: one month after the time limit, 15 December 2024 | The limit is 20 months, or 30 after a demand; the chapter gives one more month for the translation. Does the translation have its own later date? |
| KE, KW, LT, LV, ME, OM, SD, TH, TJ | `MULTI-PAT-L2884-M30` | 15 September 2025 | 9 January 2026 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of three months from the entry? LT, LV and ME have closed their national route. A second draft gives TJ the same date (`MULTI-PAT-L2506-M30`): choose one. |
| AM, BG, BW, DE, KG, SY, TM, ZA | `MULTI-PAT-L2884-M31` | 15 October 2025 | 9 January 2026 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of three months from the entry? BG gives three months after an invitation. A second draft gives DE 15 September 2025 (`MULTI-PAT-L1827`), BG and TM the same date (`MULTI-PAT-L2506`, `MULTI-PAT-L2893-M31`): choose one. |
| AZ, BN, ES, FR, HN, PA, RO, TN | `MULTI-PAT-L2883-M30` | 15 September 2025 | 9 December 2025 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of two months from the entry? ES gives two months after an invitation. FR has closed its national route. A second draft gives ES, TN (`MULTI-PAT-L1827`) and RO (`RO-PAT-L2891`) the same date: choose one. |
| AL, CZ, IS, MN, UA, UZ | `MULTI-PAT-L2883-M31` | 15 October 2025 | 9 December 2025 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of two months from the entry? IS and UA give more time for a fee, MN after an invitation. A second draft gives AL, CZ (`MULTI-PAT-L2506`) and UA (`MULTI-PAT-L2892-M31`) the same date: choose one. |
| EG, ZW | `MULTI-PAT-L2887-M30` | 15 September 2025 | 9 April 2026 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of six months from the entry? |
| Iraq | `IQ-PAT-L2887-M31` | 15 October 2025 | 9 April 2026 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of six months from the entry? |
| CL, MT, SA | `MULTI-PAT-L2889-M30` | 15 September 2025 | 8 December 2025 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of 60 days from the entry? MT has closed its national route. |
| Algeria | `DZ-PAT-L2889-M31` | 15 October 2025 | 8 December 2025 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of 60 days from the entry? |
| United Arab Emirates | `AE-PAT-L2890-M30` | 15 September 2025 | 7 January 2026 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of 90 days from the entry? |
| DJ, SM | `MULTI-PAT-L2881-M30` | 15 September 2025 | 9 November 2025 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of one month from the entry? SM has closed its national route. |
| Morocco | `MA-PAT-L2954-M31` | 15 October 2025, final 15 October 2025 | 9 January 2026, final 9 March 2026 | The chapter names two periods for the translation, the time limit for the entry and three months from the entry: which one counts? |
| Madagascar | `MG-PAT-L2888` | 15 September 2025 | 9 March 2026 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of five months from the entry? |
| Indonesia | `ID-PAT-L3956` | 15 October 2025 | 8 November 2025 | The chapter asks for the translation within the time limit for the entry, or gives no later period: is there one of 30 days from the entry? |
| Korea | `KR-PAT-L3957` | 15 October 2025 | 9 December 2026 | Is a translation ever due 14 months after the entry (legacy rule)? The office's rule is 31 months from the priority date. If not, the draft can go: `KR-PAT-L2951` gives this date |
| North Korea | `KP-PAT-L2953` | 15 September 2025 | 15 November or 15 December 2025 for a fee; legacy final 15 March 2026 | The chapter gives two (summary) or three (text) more months only for an additional fee. Is a later final date wanted? |
| GM, LR, LS, NG, TJ, TT, UG | `MULTI-PAT-L2506-M30` | 15 September 2025 | 15 October 2025 | Is the translation due 30 months from the priority date at GM, LR, LS, NG, TJ, TT and UG, or 31 (after a demand)? |
| EP, UA | `MULTI-PAT-L2892-M31` | 15 October 2025 | legacy final 15 December 2025 | Is there a final date of 33 months for the translation? EP: the chapter gives none, only further processing after a notice; UA: an extension on request, for a fee |
| HU, MZ, TM | `MULTI-PAT-L2893-M31` | 15 October 2025 | MZ final 13 January 2026; legacy final 15 January 2026 | Is there a final date after the 31 months? The chapter of MZ gives 90 days more, those of HU and TM none. |
| Korea | `KR-PAT-L2951` | 15 October 2025 | final 15 November 2025 | Can the time for the translation be extended by one month on request (legacy final date of 32 months)? The chapter in force does not say so. Secondary sources describe one month on a request made within the 31 months, for international filings since 1 January 2015; the statute (Patent Act, Article 201) was not confirmed. |
| Romania | `RO-PAT-L2891` | 15 September 2025 | final 15 November 2025 | Is there a final date of 32 months for the translation? |

### 4. Other papers and fees, held to the earlier date

| Country | Rule | Ours | Other reading | Question |
|---|---|---|---|---|
| Europe | `EP-PAT-L1807-PCT-DES` | 15 October 2025 | six months after the publication of the international search report, if later | Designation fee: is the later date wanted for a late search report, and who records its publication? |
| Angola | `AO-PAT-L3644` | 13 May 2024 | 8 December 2025 | 60 days from the entry, as the chapter says, or from the international filing date, as the legacy source says? The earlier date lies before a normal entry. |
| OAPI | `OA-PAT-L1826` | 15 September 2025 | 15 March 2026 | The chapter asks for the publication fee on the day of the entry. What does the legacy rule date six months later: a surcharge period? |
| OAPI | `OA-PAT-L1829` | 15 September 2025 | 15 March 2026 | The chapter gives no period for the translation of the priority document: when is it due? |
| Laos | `LA-PAT-L3415-PCT` | 15 September 2025 | 15 November 2025 | The chapter gives no period for the request for examination: is it 32 months from the priority date? |
| Brazil | `BR-PAT-L3344` | 15 September 2025 | 8 December 2025 | Is the inventor due within the time limit for the entry (30 months from the priority date, PCT Applicant's Guide), or 60 days after the entry (legacy rule)? |
| Romania | `RO-PAT-L1888-PCT` | 14 September 2025 | 15 September 2025 | Inventor: 18 months from the filing date (legacy rule), or 30 months from the priority date (PCT Applicant's Guide)? The draft takes the earlier of the two for each right |
| OAPI | `OA-PAT-L1824-PCT` | day of entry, 15 August 2025 | 15 February 2026 | By when is the assignment of the priority right due in the regional phase? The chapter in force gives no period, its version of March 2025 six months from the entry |
| OAPI | `OA-UM-L2742-PCT` | day of entry, 15 August 2025 | 15 February 2026 | As above, utility model |

### 5. Our date could be too early, or is not needed

| Country | Rule | Ours | Could be | Question |
|---|---|---|---|---|
| Kyrgyzstan, Moldova | `MULTI-PAT-L3384-PCT` | 14 September 2026 | 9 April 2028 | Examination: 30 months from the entry? |
| United Kingdom | `GB-PAT-L54-PCT` | 15 July 2024 | 15 December 2025 | Statement of inventorship: 33 months from the priority date? |
| Germany | `DE-PAT-L189-PCT` | 15 June 2024 | 15 October 2025 | Inventor: within the time limit for the entry (31 months)? |
| Brunei | `BN-PAT-L1882-PCT` | 4 April 2024 | 14 December 2025 or 14 September 2027 | Examination: are the 21 days meant as 21 months, or 42 months for a phase right? |
| Finland, Hungary, Kazakhstan | `MULTI-PAT-L2606-PCT` | 14 May 2024 | FI, HU 15 October 2025; KZ 9 December 2025 | Filing fees: within the time limit for the entry, for KZ two months from the entry? |
| Dominican Republic | `DO-PAT-L1859-PCT` | 14 March 2025 | 9 October 2026 | Examination: one year from the entry? |
| Egypt, Honduras, Qatar | `MULTI-PAT-L1860-PCT` | 14 September 2024 | 9 April 2026 | Examination: six months from the entry? |
| Bulgaria | `BG-PAT-L2499-PCT` | 14 March 2024 | 9 October 2025 | Examination with the application: on the day of entry? |
| Azerbaijan | `AZ-PAT-L2030-PCT` | 12 June 2024 | 7 January 2026 | Formal requirements: 90 days from the entry? |
| 22 offices (AP, AZ, BE, BY, CZ, GD, GE, HR, KH, KZ, LR, LS, MG, MN, MU, PE, PG, SM, SV, TJ, UA, UG) | `MULTI-PAT-L1814-PCT` | 14 May 2024 | 9 December 2025 | Power of attorney: two months from the entry? |
| Singapore | `SG-PAT-L2356-PCT` | 14 June 2024 | 9 January 2026 | Patents Form 56: three months from the entry? |
| Singapore | `SG-PAT-L2357-PCT` | 14 June 2024 | not needed | Withdrawal before the publication: a phase right is already published |
| Algeria | `DZ-PAT-L2005-PCT` | 14 September 2024 | 9 April 2026 | Divisional: six months from the entry? |
| Armenia | `AM-PAT-L1922-PCT` | 15 September 2024 | 9 April 2027 | Divisional: 18 months from the entry? |
| Aruba | `AW-PAT-L2006-PCT` | 15 September 2024 | 9 April 2027 | Divisional: 18 months from the entry? |
| Azerbaijan | `AZ-PAT-L2009-PCT` | 15 March 2024 | 9 October 2026 | Divisional: 12 months from the entry? |
| Mongolia | `MN-PAT-L2026-PCT` | 15 December 2023 | 9 July 2026 | Divisional: nine months from the entry? |
| Europe | `EP-PAT-L890` | 15 July 2024 | the period the notice sets | Corrected declaration of priority after a notice: 16 months from the priority date are over at the entry |
| Europe | `EP-PAT-L2944` | 15 July 2024 | the period the notice sets | As above, biological material |
| Europe | `EP-PAT-L3613` | 15 July 2024 | the period the notice sets | As above, accelerated examination |
| Europe | `EP-PAT-L3620` | 15 July 2024 | the period the notice sets | As above, priority document |
| Eurasia | `EA-PAT-L1777-PCT` | 15 July 2024 | not needed | Withdrawal before the publication: a phase right is already published |
| Eurasia | `EA-PAT-L1818-PCT` | 14 June 2024 | not needed | Priority claim: already made in the international phase? |
| Japan | `JP-PAT-L2422-PCT` | 14 May 2024 | not needed | Priority claim: already made in the international phase? |

## The list

| Rule | Class | Reason | Source |
|---|---|---|---|
| `AE-PAT-L2890-M30` | entry, doubt | Translation 90 days from the entry, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter AE (valid from 7 May 2026) |
| `AE-PAT-L3759` | entry | A step at the office after the entry. | legacy anchor "Local Filing Date" |
| `AM-PAT-L1922-PCT` | priority, doubt | A divisional application within a short period from the priority date. | legacy anchor "Priority Else Filing Date" |
| `ANY-PAT-L2867` | entry | A step at the office after the entry. | legacy anchor "Local Filing Date" |
| `AO-PAT-L3641` | priority | Power of attorney two months from the end of the time limit for the entry (32 months from the priority date). | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter AO (valid from 4 December 2025), AO.04 |
| `AO-PAT-L3643` | filing | Examination within three years from the international filing date. | legacy anchor "Filing Date"; owner's rule of 26 December 2026; WIPO PCT Applicant's Guide, national chapter AO (valid from 4 December 2025) |
| `AO-PAT-L3644` | entry, doubt | Conversion to a utility model within 60 days from the entry (the chapter), but no later than 60 days from the international filing date (the legacy source): the earlier of the two readings. | legacy anchor "Filing Date"; WIPO PCT Applicant's Guide, national chapter AO (valid from 4 December 2025), AO.12 |
| `AP-PAT-L1812-PCT-M36` | filing | Examination within three years from the international filing date or the priority date, whichever is earlier. | legacy anchor "Filing Date"; WIPO PCT Applicant's Guide, national chapter AP (valid from 27 February 2026), AP.03 |
| `AU-PAT-L1456` | filing | Dated from the acceptance; the filing date only chooses the regime (before 16 April 2013). | legacy anchor "Filing Date"; owner's rule of 26 December 2026 |
| `AW-PAT-L2006-PCT` | priority, doubt | A divisional application within a short period from the priority date. | legacy anchor "Priority Else Filing Date" |
| `AZ-PAT-L2009-PCT` | priority, doubt | A divisional application within a short period from the priority date. | legacy anchor "Priority Else Filing Date" |
| `AZ-PAT-L2030-PCT` | filing, doubt | Formal requirements 90 days from the filing date. | legacy anchor "Filing Date" |
| `BA-PAT-L1795` | entry | Power of attorney after the national filing of a right with a European parent. | legacy anchor "Local Filing Date" |
| `BA-PAT-L2901` | priority | The time limit for the entry itself. | legacy anchor "Priority Else Filing Date"; PCT Articles 22 and 39 |
| `BE-PAT-L2487-PCT` | priority | Kept as the legacy rule has it. The state has closed its national route for PCT applications, so there is no phase right at this office. | legacy anchor "Priority Else Filing Date"; WIPO, PCT contracting states for which a regional patent can be obtained (1 June 2026) |
| `BG-PAT-L2499-PCT` | filing, doubt | Examination requested with the application. | legacy anchor "Filing Date" |
| `BG-PAT-L2503` | priority | A paper or fee due with the entry, so the time limit for the entry. | legacy anchor "Priority Else Filing Date"; PCT Articles 22 and 39 |
| `BG-PAT-L2504` | priority | A paper or fee due with the entry, so the time limit for the entry. | legacy anchor "Priority Else Filing Date"; PCT Articles 22 and 39 |
| `BG-PAT-L2505` | priority | A paper or fee due with the entry, so the time limit for the entry. | legacy anchor "Priority Else Filing Date"; PCT Articles 22 and 39 |
| `BG-PAT-L2507` | priority | A paper or fee due with the entry, so the time limit for the entry. | legacy anchor "Priority Else Filing Date"; PCT Articles 22 and 39 |
| `BN-PAT-L1882-PCT` | filing, doubt | Search and examination, 21 days in the legacy rule. | legacy anchor "Filing Date" |
| `BN-PAT-L1883-PCT` | filing | 42 months from the international filing date. | legacy anchor "Filing Date"; owner's rule of 26 December 2026; WIPO PCT Applicant's Guide, national chapter BN (valid from 7 March 2025) |
| `BR-PAT-L1890-PCT` | filing | Voluntary amendments until the examination is requested, 36 months from the international filing date. | legacy anchor "Filing Date"; owner's rule of 26 December 2026; WIPO PCT Applicant's Guide, national chapter BR (valid from 1 October 2026) |
| `BR-PAT-L3344` | entry, doubt | Designation of the inventor 60 days from the entry, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter BR (valid from 1 October 2026) |
| `CA-PAT-L2900` | priority, doubt | The time limit for the entry itself. The legacy rule's final date of 42 months is left out: it is the end of a request to reinstate the rights, with a statement that the failure was unintentional (since 30 October 2019; the older rule, late entry for a fee, ended for every application by 30 April 2023). | legacy anchor "Priority Else Filing Date"; Patent Rules, SOR/2019-251, s. 154(1) and (3) (Canada Gazette, Part II, 10 July 2019); WIPO PCT Applicant's Guide, national chapter CA (valid from 31 August 2026) |
| `CA-PAT-L2956` | priority, doubt | The translation is due with the entry. The legacy rule's final date of 42 months is left out: see CA-PAT-L2900. | legacy anchor "Priority Else Filing Date"; Patent Rules, SOR/2019-251, s. 154(1) and (3) (Canada Gazette, Part II, 10 July 2019); WIPO PCT Applicant's Guide, national chapter CA (valid from 31 August 2026) |
| `CA-PAT-L3114-PCT` | priority | A priority claim or correction within 16 months from the priority date, the period of the international phase. | legacy anchor "Priority Else Filing Date"; PCT Rule 26bis.1 |
| `CA-PAT-L3389` | entry | A step at the office after the entry. | legacy anchor "Local Filing Date" |
| `CG-PAT-L2015-PCT` | priority | Kept as the legacy rule has it. The state has closed its national route for PCT applications, so there is no phase right at this office. | legacy anchor "Priority Else Filing Date"; WIPO, PCT contracting states for which a regional patent can be obtained (1 June 2026) |
| `CN-PAT-L2392` | priority | The translation is due with the entry, so the time limit for the entry. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026: 30 months, 32 months for an additional fee |
| `CN-PAT-L2396` | entry | A step at the office after the entry. | legacy anchor "Local Filing Date" |
| `CN-PAT-L2958` | priority | The time limit for the entry itself. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026: 30 months, 32 months for an additional fee |
| `CN-PAT-L624-PCT` | priority | Examination within three years from the priority date. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter CN (valid from 1 October 2026) |
| `DE-PAT-L189-PCT` | priority, doubt | The declaration of inventorship counts from the priority date. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter DE (valid from 10 April 2026) |
| `DE-PAT-L44-PCT` | filing | Examination within seven years from the international filing date. | legacy anchor "Filing Date"; owner's rule of 26 December 2026; WIPO PCT Applicant's Guide, national chapter DE (valid from 10 April 2026) |
| `DO-PAT-L1859-PCT` | filing, doubt | Examination one year from the filing date. | legacy anchor "Filing Date" |
| `DZ-PAT-L2005-PCT` | filing, doubt | A divisional application six months from the filing date. | legacy anchor "Filing Date" |
| `DZ-PAT-L2889-M31` | entry, doubt | Translation 60 days from the entry, but no later than the time limit for the entry (31 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter DZ (valid from 1 January 2026) |
| `EA-PAT-L1777-PCT` | priority, doubt | Withdrawal before the publication, 18 months from the priority date. | legacy anchor "Priority Else Filing Date" |
| `EA-PAT-L1818-PCT` | filing, doubt | A priority claim a short time after the filing date. | legacy anchor "Filing Date" |
| `EA-PAT-L1820` | filing, doubt | Filing fees two months from the filing date, for a right whose parent is a Eurasian application. | legacy anchor "Filing Date" |
| `EA-PAT-L2955` | priority, doubt | Translation two months from the end of the time limit for the entry (33 months), four for a fee (35 months), but no later than two (four) months from the entry when that is early. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter EA (valid from 1 November 2026) |
| `EP-PAT-L1385` | priority | Examination within the time limit for the entry (31 months), or six months from the publication of the search report if later. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter EP (valid from 1 December 2026); Rule 159(1) EPC |
| `EP-PAT-L1805-PCT` | priority | Claims fees within the time limit for the entry, 31 months from the priority date. | legacy rule for direct filings (one month from the filing date), which leaves a PCT parent out; WIPO PCT Applicant's Guide, national chapter EP (valid from 1 December 2026), EP.08 |
| `EP-PAT-L1807-PCT` | priority | Filing fee, and search fee where a supplementary European search is made (none when the European Patent Office was the International Searching Authority), within the time limit for the entry, 31 months from the priority date. | legacy rule for direct filings (one month from the filing date), which leaves a PCT parent out; WIPO PCT Applicant's Guide, national chapter EP (valid from 1 December 2026), EP.05 and the paragraphs on the supplementary search |
| `EP-PAT-L1807-PCT-DES` | priority, doubt | Designation fee within the time limit for the entry, 31 months from the priority date. The later of the two dates in the chapter is left out: no fact has the publication of the international search report. | legacy rule for direct filings (one month from the filing date), which leaves a PCT parent out; WIPO PCT Applicant's Guide, national chapter EP (valid from 1 December 2026), EP.06 |
| `EP-PAT-L2944` | priority, doubt | The period of the notice counts from the priority date. | legacy anchor "Priority Else Filing Date" |
| `EP-PAT-L3606` | none, doubt | The office sets the period for the observations in its notice, and a rule cannot read it. So the draft gives no reply date, only a check on the day of the notice. The 32 months from the priority date of the legacy rule have no source. | PCT Regulations, Rules 49ter.1(d) and 49ter.2(e): a time limit "reasonable under the circumstances" |
| `EP-PAT-L3613` | priority, doubt | The period of the notice counts from the priority date. | legacy anchor "Priority Else Filing Date" |
| `EP-PAT-L3620` | priority, doubt | The period of the notice counts from the priority date. | legacy anchor "Priority Else Filing Date" |
| `EP-PAT-L890` | priority, doubt | The period of the notice counts from the priority date. | legacy anchor "Priority Else Filing Date" |
| `GB-PAT-L2909-PCT` | priority | The compliance period of four years and six months from the priority date. | legacy anchor "Priority Else Filing Date" |
| `GB-PAT-L54-PCT` | priority, doubt | The statement of inventorship counts from the priority date. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter GB (valid from 1 April 2026) |
| `ID-PAT-L3956` | entry, doubt | Translation 30 days from the entry, but no later than the time limit for the entry (31 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter ID (valid from 12 November 2024) |
| `IN-PAT-L2624-PCT` | entry | Statement and undertaking (Form 3) within six months from the entry (not converted before: its local filing date had two meanings). | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter IN (valid from 1 July 2026) |
| `IN-PAT-L3797` | filing, doubt | Dated from the examination report; the filing date only chooses the regime (after 15 March 2024). | legacy anchor "Filing Date"; owner's rule of 26 December 2026 |
| `IQ-PAT-L2887-M31` | entry, doubt | Translation six months from the entry, but no later than the time limit for the entry (31 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter IQ (valid from 1 January 2026) |
| `JP-PAT-L1394` | entry | Translation due a short time after the entry. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter JP (valid from 1 November 2026) |
| `JP-PAT-L162-PCT` | filing | Examination within three years from the international filing date. | legacy anchor "Filing Date"; owner's rule of 26 December 2026; WIPO PCT Applicant's Guide, national chapter JP (valid from 1 November 2026) |
| `JP-PAT-L2422-PCT` | filing, doubt | A priority claim a short time after the filing date. | legacy anchor "Filing Date" |
| `KP-PAT-L2953` | priority, doubt | Translation 33 months from the priority date, final date 36, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter KP (valid from 13 March 2025) |
| `KR-PAT-L2951` | priority, doubt | The translation is due with the entry; the legacy rule's final date of 32 months has no source, so the time limit for the entry (31 months) is the last one. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter KR (valid from 1 December 2026) |
| `KR-PAT-L3957` | entry, doubt | Translation 14 months from the entry, but no later than the time limit for the entry (31 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter KR (valid from 1 December 2026) |
| `KZ-PAT-L2882` | entry | Translation two months from the entry: the chapter gives this period from the end of the time limit, which is no earlier, and two more for a fee. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter KZ (valid from 1 October 2026) |
| `LA-PAT-L2890` | entry | Translation 90 days from the entry: the chapter gives this period. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter LA (valid from 1 April 2025) |
| `LA-PAT-L3415-PCT` | priority, doubt | Examination 32 months from the priority date, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter LA (valid from 1 April 2025) |
| `LU-PAT-L2506-M20` | priority, doubt | Translation 31 months from the priority date, but no later than the time limit for the entry (20 months from the priority date): the earlier of the two readings. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter LU (valid from 24 April 2026) |
| `LU-PAT-L2881` | entry, doubt | Translation one month from the entry: the chapter gives this period from the end of the time limit, which is no earlier. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter LU (valid from 24 April 2026) |
| `LU-PAT-L2903-M20` | priority, doubt | The time limit for the entry itself: 20 months without a demand, 30 after one; the legacy rule has 30. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026; WIPO PCT Applicant's Guide, national chapter LU (valid from 24 April 2026) |
| `MA-PAT-L2954-M31` | entry, doubt | Translation three months from the entry, but no later than the time limit for the entry (31 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter MA (valid from 25 April 2024) |
| `MC-PAT-L2025-PCT` | priority | Kept as the legacy rule has it. The state has closed its national route for PCT applications, so there is no phase right at this office. | legacy anchor "Priority Else Filing Date"; WIPO, PCT contracting states for which a regional patent can be obtained (1 June 2026) |
| `MD-PAT-L2884` | entry | Translation three months from the entry: the chapter gives this period from the end of the time limit, which is no earlier. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter MD (valid from 1 June 2026) |
| `MD-PAT-L4023` | entry | Power of attorney after the national filing of a right with a European parent. | legacy anchor "Local Filing Date" |
| `ME-PAT-L1788` | entry | Power of attorney after the national filing of a right with a European parent. | legacy anchor "Local Filing Date" |
| `MG-PAT-L2888` | entry, doubt | Translation five months from the entry, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter MG (valid from 7 May 2026) |
| `MK-PAT-L1781` | entry | Power of attorney after the national filing of a right with a European parent. | legacy anchor "Local Filing Date" |
| `MN-PAT-L2026-PCT` | priority, doubt | A divisional application within a short period from the priority date. | legacy anchor "Priority Else Filing Date" |
| `MULTI-PAT-L1462-PCT` | filing | Examination within five years from the international filing date. | legacy anchor "Filing Date"; owner's rule of 26 December 2026; WIPO PCT Applicant's Guide, national chapter AU (valid from 20 August 2026) and NZ (valid from 1 January 2026) |
| `MULTI-PAT-L1780` | entry | Power of attorney after the national filing of a right with a European parent. | legacy anchor "Local Filing Date" |
| `MULTI-PAT-L1785` | entry | Power of attorney after the national filing of a right with a European parent. | legacy anchor "Local Filing Date" |
| `MULTI-PAT-L1789` | entry | Power of attorney after the national filing of a right with a European parent. | legacy anchor "Local Filing Date" |
| `MULTI-PAT-L1812-PCT` | filing, doubt | Examination within three years from the international filing date. | legacy anchor "Filing Date"; owner's rule of 26 December 2026; WIPO PCT Applicant's Guide, national chapters BR, BY (valid from 15 May 2026), CZ, ID, RU, SK (valid from 11 June 2026), UA; no period in the chapters GE, KE, TJ, UZ; KZ: three months from the result of the formal examination |
| `MULTI-PAT-L1814-PCT` | filing, doubt | Power of attorney two months from the filing date. | legacy anchor "Filing Date" |
| `MULTI-PAT-L1827` | priority | The translation is due with the entry, so the time limit for the entry. | legacy anchor "Priority Else Filing Date"; PCT Articles 22 and 39 |
| `MULTI-PAT-L1860-PCT` | filing, doubt | Examination six months from the filing date. | legacy anchor "Filing Date" |
| `MULTI-PAT-L2506` | priority | The translation is due with the entry, so the time limit for the entry. | legacy anchor "Priority Else Filing Date"; PCT Articles 22 and 39 |
| `MULTI-PAT-L2506-M30` | priority, doubt | Translation 31 months from the priority date, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026; not read in the chapters |
| `MULTI-PAT-L2606-PCT` | filing, doubt | Filing fees two months from the filing date. | legacy anchor "Filing Date"; WIPO PCT Applicant's Guide, national chapter FI, HU, KZ |
| `MULTI-PAT-L2881-M30` | entry, doubt | Translation one month from the entry, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapters DJ (valid from 1 January 2026), SM (valid from 8 June 2026) |
| `MULTI-PAT-L2883` | entry, doubt | Translation two months from the entry: the chapter gives this period from the entry, or from the end of the time limit, which is no earlier. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapters BY (valid from 15 May 2026), EA (valid from 1 November 2026), GE (valid from 7 May 2026), IT (valid from 1 January 2026), JP (valid from 1 November 2026), KZ (valid from 1 October 2026), MX (valid from 17 December 2026), TR (valid from 10 April 2026) |
| `MULTI-PAT-L2883-M30` | entry, doubt | Translation two months from the entry, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapters AZ (valid from 2 July 2026), BN (valid from 7 March 2025), ES (valid from 1 April 2026), FR (valid from 1 January 2026), HN (valid from 11 June 2026), PA (valid from 1 January 2026), RO (valid from 1 January 2026), TN (valid from 19 March 2026) |
| `MULTI-PAT-L2883-M31` | entry, doubt | Translation two months from the entry, but no later than the time limit for the entry (31 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapters AL (valid from 12 December 2025), CZ (valid from 1 July 2026), IS (valid from 19 November 2026), MN (valid from 15 May 2026), UA (valid from 1 January 2026), UZ (valid from 1 January 2026) |
| `MULTI-PAT-L2884-M30` | entry, doubt | Translation three months from the entry, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapters KE (valid from 1 January 2026), KW (valid from 13 March 2025), LT (valid from 2 November 2026), LV (valid from 8 May 2026), ME (valid from 30 October 2025), OM (valid from 1 January 2026), SD (valid from 20 March 2025), TH (valid from 15 August 2024), TJ (valid from 1 January 2026) |
| `MULTI-PAT-L2884-M31` | entry, doubt | Translation three months from the entry, but no later than the time limit for the entry (31 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapters AM (valid from 1 January 2026), BG (valid from 26 June 2026), BW (valid from 1 August 2026), DE (valid from 10 April 2026), KG (valid from 28 May 2026), SY (valid from 15 October 2026), TM (valid from 30 July 2026), ZA (valid from 1 September 2026) |
| `MULTI-PAT-L2887-M30` | entry, doubt | Translation six months from the entry, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapters EG (valid from 1 September 2026), ZW (valid from 1 January 2026) |
| `MULTI-PAT-L2889-M30` | entry, doubt | Translation 60 days from the entry, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapters CL (valid from 19 August 2026), MT (valid from 4 June 2026), SA (valid from 1 February 2026) |
| `MULTI-PAT-L2892` | priority | Translation with the entry, 31 months from the priority date; final date two months later for a fee. Conditions: DK, EE and SE the national fee within the 31 months and the late fee within the two months; FI both fees within the 31 months; NO the late fee within 30 days of an invitation. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapters DK (valid from 26 March 2026), DK.03; EE (1 January 2026), EE.01; FI (1 December 2026), FI.03; NO (1 August 2026), NO.03; SE (1 December 2026), SE.03 |
| `MULTI-PAT-L2892-M31` | priority, doubt | The translation is due with the entry; for EP and UA the legacy rule's final date of 33 months has no source, so the time limit for the entry (31 months) is the last one. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapters EP (valid from 1 December 2026), EP.03, and UA (valid from 1 January 2026) |
| `MULTI-PAT-L2893-M31` | priority, doubt | The translation is due with the entry; the legacy rule's final date of 34 months is left out. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapters HU (valid from 1 July 2026), MZ (valid from 29 October 2024), TM (valid from 30 July 2026) |
| `MULTI-PAT-L2902` | priority | The time limit for the entry itself. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026 |
| `MULTI-PAT-L2902-M30` | priority, doubt | The time limit for the entry itself: 30 months without a demand, 31 after one; the legacy rule has 31. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026 |
| `MULTI-PAT-L2903` | priority | The time limit for the entry itself. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026 |
| `MULTI-PAT-L3384-PCT` | filing, doubt | Examination within 30 months from the filing date. The later date the chapters give is not used until a patent attorney has confirmed it. | legacy anchor "Filing Date"; owner's rule of 26 December 2026; WIPO PCT Applicant's Guide, national chapter KG (valid from 28 May 2026) and MD (valid from 1 June 2026) |
| `MULTI-UM-L2797-PCT` | filing | Examination within three years from the international filing date. KR has a filing type for a utility model from the PCT; BR and VN have none, so the rule gives no date there. | legacy anchor "Filing Date"; owner's rule of 26 December 2026; WIPO PCT Applicant's Guide, national chapter KR (valid from 1 August 2026) |
| `MY-PAT-L3463` | filing | Examination within four years from the international filing date. | legacy anchor "Filing Date"; owner's rule of 26 December 2026; WIPO PCT Applicant's Guide, national chapter MY (valid from 14 March 2025) |
| `NZ-PAT-L2954` | entry | Translation three months from the entry: the chapter gives this period and two more on request. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter NZ (valid from 1 January 2026) |
| `OA-PAT-L1824-PCT` | filing, doubt | Assignment of the priority right six months from the filing date, but no day before the entry. | legacy anchor "Filing Date"; WIPO PCT Applicant's Guide, national chapter OA (valid from 3 July 2026) |
| `OA-PAT-L1825` | priority | A paper or fee due with the entry, so the time limit for the entry. | legacy anchor "Priority Else Filing Date"; PCT Articles 22 and 39 |
| `OA-PAT-L1826` | priority, doubt | Publication and acceptance fees 36 months from the priority date, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter OA (valid from 3 July 2026) |
| `OA-PAT-L1828` | priority | Amendments until six months from the time limit for the entry (36 months from the priority date), or until the decision to grant if later. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter OA (valid from 3 July 2026) |
| `OA-PAT-L1829` | priority, doubt | Translation of the priority document 36 months from the priority date, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter OA (valid from 3 July 2026) |
| `OA-PAT-L1830` | priority | A paper or fee due with the entry, so the time limit for the entry. | legacy anchor "Priority Else Filing Date"; PCT Articles 22 and 39 |
| `OA-UM-L2742-PCT` | filing, doubt | Assignment of the priority right six months from the filing date, but no day before the entry. | legacy anchor "Filing Date"; WIPO PCT Applicant's Guide, national chapter OA (valid from 3 July 2026) |
| `PH-PAT-L2952` | priority | The translation is due with the entry, so the time limit for the entry. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026: 30 months, 31 months for an additional fee |
| `PH-PAT-L2964` | priority | The time limit for the entry itself. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026: 30 months, 31 months for an additional fee |
| `PH-PAT-L3458` | entry | A step at the office after the entry. | legacy anchor "Local Filing Date" |
| `QA-PAT-L2887` | entry | Translation six months from the entry: the chapter gives this period from the end of the time limit, which is no earlier. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter QA (valid from 26 June 2026) |
| `RO-PAT-L1769` | entry | Power of attorney after the national filing of a right with a European parent. | legacy anchor "Local Filing Date" |
| `RO-PAT-L1888-PCT` | filing, doubt | Designation of the inventor 18 months from the filing date, but no later than the time limit for the entry (30 months from the priority date): the earlier of the two readings. | legacy anchor "Filing Date"; WIPO PCT Applicant's Guide, national chapter RO (valid from 1 January 2026) |
| `RO-PAT-L2891` | priority, doubt | The translation is due with the entry; the legacy rule's final date of 32 months has no source, so the time limit for the entry (30 months) is the last one. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter RO (valid from 1 January 2026) |
| `RS-PAT-L1793` | entry | Power of attorney after the national filing of a right with a European parent. | legacy anchor "Local Filing Date" |
| `RS-PAT-L3099` | priority, doubt | The time limit for the entry itself. The legacy rule's final date of 48 months has no source and is left out. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter RS (valid from 13 July 2026); WIPO, time limits for entering the national or regional phase, read on 26 December 2026 |
| `SG-PAT-L2353-PCT` | priority | A priority claim or correction within 16 months from the priority date, the period of the international phase. | legacy anchor "Priority Else Filing Date"; PCT Rule 26bis.1 |
| `SG-PAT-L2356-PCT` | filing, doubt | A form or withdrawal three months from the filing date. | legacy anchor "Filing Date" |
| `SG-PAT-L2357-PCT` | filing, doubt | A form or withdrawal three months from the filing date. | legacy anchor "Filing Date" |
| `SG-PAT-L3100` | priority | The time limit for the entry itself. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026: 30 months, longer for a fee |
| `SM-PAT-L1966-PCT` | filing | A statement nine years from the filing date, which for a phase right is the international filing date. | legacy anchor "Filing Date"; owner's rule of 26 December 2026 |
| `TR-PAT-L2898` | priority | The time limit for the entry itself. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026: 30 months, 33 months for an additional fee |
| `TZ-PAT-L2884-M21` | entry, doubt | Translation three months from the entry, but no later than the time limit for the entry (21 months from the priority date): the earlier of the two readings. | legacy anchor "Local Filing Date"; WIPO PCT Applicant's Guide, national chapter TZ (valid from 20 March 2025) |
| `TZ-PAT-L2893-M21` | priority, doubt | Translation 31 months from the priority date, final date 34, but no later than the time limit for the entry (21 months from the priority date): the earlier of the two readings. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter TZ (valid from 20 March 2025) |
| `TZ-PAT-L2902-M21` | priority, doubt | The time limit for the entry itself: 21 months without a demand, 31 after one; the legacy rule has 31. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 26 December 2026; WIPO PCT Applicant's Guide, national chapter TZ (valid from 20 March 2025) |
| `US-PAT-IDS-NATIONAL-STAGE` | entry | Three months from the entry into the national stage. | 37 CFR 1.97(b)(2); legacy anchor "Local Filing Date" |
| `US-PAT-L3307` | entry | Three months from the entry into the national stage. | 37 CFR 1.97(b)(2); legacy anchor "Local Filing Date" |
| `US-PAT-L3308` | entry | A reminder one month after the entry. | legacy anchor "Local Filing Date" |
| `US-PAT-L3309` | entry | A reminder one month after the entry. | legacy anchor "Local Filing Date" |
| `VN-PAT-L3313-PCT` | priority | Examination within 42 months from the priority date. | legacy anchor "Priority Else Filing Date"; WIPO PCT Applicant's Guide, national chapter VN (valid from 28 May 2026) |
| `WO-PAT-L1482` | none, doubt | National stage applications for "42-month countries", counted on the international application itself. No office has 42 months: the longest limit in the table is 34 months (BA). The draft is held to 30 months from the priority date. | legacy anchor "Priority Else Filing Date"; WIPO, time limits for entering the national or regional phase, read on 27 December 2026 |

## Sources

- WIPO PCT Applicant's Guide, national chapters: `https://pctlegal.wipo.int/eGuide/view-doc.xhtml?doc-code={office}&doc-lang=en`, read on 26 December 2026 (AP, CA, DK, EE, EP, FI, KR, NO and SE again on 27 December 2026). The table "How each chapter was read" says how for the third round. AO, OA, BR and KR were read as the page itself, RO too; the chapters cited only in the first two rounds (AU, CN, DE for examination, GB, IN, MY, RU, UA, VN) through a search index, so check their wording there before a lawyer signs off.
- WIPO, time limits for entering the national or regional phase: `https://www.wipo.int/en/web/pct-system/texts/time_limits`.
- Canada, Patent Rules, SOR/2019-251, s. 154, in the Canada Gazette, Part II, 10 July 2019. The Justice Laws site refused automated reading, so later amendments were not checked there; the chapter CA (valid from 31 August 2026) agrees.
- PCT Regulations, Rules 49ter.1 and 49ter.2, `https://www.wipo.int/pct/en/texts/rules/r49ter.html`.
- Korea, one more month for the translation: the European Patent Office's page of questions on Korea and a practitioner's guide, read on 27 December 2026; the statute itself was not read.
- WIPO, states for which a regional patent can be obtained: `https://www.wipo.int/en/web/pct-system/texts/reg_des`; PCT contracting states: `https://www.wipo.int/documents/d/pct-system/docs-en-list_states.pdf`.
- Brunei Patents Rules: `https://www.agc.gov.bn/AGC%20Images/LAWS/ACT_PDF/P/CHAPTER%20262%20R1.pdf`.
