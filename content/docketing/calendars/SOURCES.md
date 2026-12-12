# Office calendar sources (task 204)

Draft, not counsel-verified. Every closed day in `USPTO.json`, `EPO-offices/*.json` and `WIPO.json` cites one of the sources below through `sourceRef`; `EPO.json` is the union of the three EPO filing offices and holds the two notification fictions, which cite the Rules of the EPC and the Official Journal notice below. The `assurance` of every file is `authored-draft`; nothing here is labelled verified.

All URLs were fetched and read on 2026-12-08 while authoring (the downloads are kept outside the repository). A URL that did not resolve was corrected or left out; see `projects/spaarke-rules-engine-r1/notes/task-204-calendars-content.md` for the gaps and the corrections made to the task 104 fixture URLs.

## Conventions

- **recordedAt** is when the closure became knowable to a user of the calendar: the signature or publication date of the notice for scheduled lists (the EPO notice date, the PCT Newsletter month end), 2014-12-31 for the USPTO statutory holidays, and the signature date of the notice for USPTO unscheduled closures. The office's own same-day announcement may be earlier than the recorded instant.
- **provisional: true** marks a day the office has not yet published. USPTO: 2027 and later (2027-2028 follow the statutory list as OPM shows it; 2029-2037 are computed from 5 U.S.C. 6103 so the golden corpus can roll to 2037). EPO filing offices: 2028 (the 2027 notice, OJ EPO 2026, A30, is published). WIPO: 2027 and later except 2027-01-01, which PCT Newsletter 11/2026 publishes.
- An entry count of 0 marks a source cited as the legal basis or as corroboration (in the calendar `description` or the notes file), not by an individual closed day.
- Unscheduled closures appear only where a notice was found; closures without one are listed as gaps in the notes file, never guessed.

## USPTO (`USPTO.json`, America/New_York, coverage 2015-01-01 to 2037-12-31, 278 closed days, 26 sources)

The OG notices are read from the consolidated Official Gazette page for the closing notices; the URL numbers an item on that page.

| Id | Source | Published | Entries citing it |
|---|---|---|---|
| `OPM-FEDERAL-HOLIDAYS` | OPM - Federal Holidays (list of legal public holidays and observed dates, 2015-2028) <https://www.opm.gov/policy-data-oversight/pay-leave/federal-holidays/> | n/a | 142 |
| `USC5-6103` | 5 U.S.C. 6103 - Holidays (Legal Information Institute copy) <https://www.law.cornell.edu/uscode/text/5/6103> | n/a | 92 |
| `USC35-21` | 35 U.S.C. 21 - Filing date and day for taking action (Legal Information Institute copy) <https://www.law.cornell.edu/uscode/text/35/21> | n/a | 0 |
| `USPTO-OG-1488-139` | USPTO notice: Change in Legal Holidays (Juneteenth added; Federal holidays within the District of Columbia), 1488 OG 139, signed 2021-06-21 <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-7.htm> | 2021-06-21 | 17 |
| `USPTO-CLOSING-20150217` | USPTO notice: Closing of the United States Patent and Trademark Office on Tuesday, February 17, 2015 (1414 OG 189, signed 2015-03-30) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-25.htm> | 2015-03-30 | 1 |
| `USPTO-CLOSING-20150305` | USPTO notice: Closing of the United States Patent and Trademark Office on Thursday, March 5, 2015 (1414 OG 190, signed 2015-03-30) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-24.htm> | 2015-03-30 | 1 |
| `USPTO-CLOSING-20151222` | USPTO notice: Shutdown of Certain Electronic Systems of the USPTO from Tuesday, December 22, 2015 through Thursday, December 24, 2015 (1422 OG 188, signed 2015-12-23) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-5.htm> | 2015-12-23 | 3 |
| `USPTO-CLOSING-20160125` | USPTO notice: Closing of the United States Patent and Trademark Office on Monday, January 25, 2016 and Tuesday, January 26, 2016 (1424 OG 101, signed 2016-02-10) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-23.htm> | 2016-02-10 | 2 |
| `USPTO-CLOSING-20180302` | USPTO notice: Closing of the United States Patent and Trademark Office on Friday, March 2, 2018 (1449 OG 269, signed 2018-03-30) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-22.htm> | 2018-03-30 | 1 |
| `USPTO-CLOSING-20180321` | USPTO notice: Closing of the United States Patent and Trademark Office on Wednesday, March 21, 2018 (1450 OG 225, signed 2018-04-13) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-21.htm> | 2018-04-13 | 1 |
| `USPTO-CLOSING-20181205` | USPTO notice: Closing of the United States Patent and Trademark Office on Wednesday, December 5, 2018 (1458 OG 59, signed 2018-12-04) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-20.htm> | 2018-12-04 | 1 |
| `USPTO-CLOSING-20181224` | USPTO notice: Closing of the United States Patent and Trademark Office on Monday, December 24, 2018 (1458 OG 198, signed 2018-12-21) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-19.htm> | 2018-12-21 | 1 |
| `USPTO-CLOSING-20190114` | USPTO notice: Closing of the United States Patent and Trademark Office on Monday, January 14, 2019 (1459 OG 117, signed 2019-01-16) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-18.htm> | 2019-01-16 | 1 |
| `USPTO-CLOSING-20190220` | USPTO notice: Closing of the United States Patent and Trademark Office on Wednesday, February 20, 2019 (1460 OG 262, signed 2019-03-01) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-17.htm> | 2019-03-01 | 1 |
| `USPTO-CLOSING-20191224` | USPTO notice: Closing of the United States Patent and Trademark Office on Tuesday, December 24, 2019 (1471 OG 64, signed 2019-12-23) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-16.htm> | 2019-12-23 | 1 |
| `USPTO-CLOSING-20201224` | USPTO notice: Closing of the United States Patent and Trademark Office on Thursday, December 24, 2020 (1482 OG 140, signed 2020-12-18) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-15.htm> | 2020-12-18 | 1 |
| `USPTO-CLOSING-20210218` | USPTO notice: Closing of the United States Patent and Trademark Office on Thursday, February 18, 2021 (1485 OG 299, signed 2021-03-04) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-14.htm> | 2021-03-04 | 1 |
| `USPTO-CLOSING-20220103` | USPTO notice: Closing of the United States Patent and Trademark Office on Monday, January 3, 2022 (1495 OG 183, signed 2022-01-11) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-13.htm> | 2022-01-11 | 1 |
| `USPTO-CLOSING-20220107` | USPTO notice: Closing of the United States Patent and Trademark Office on Friday, January 7, 2022 (1495 OG 184, signed 2022-01-13) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-12.htm> | 2022-01-13 | 1 |
| `USPTO-CLOSING-20240116` | USPTO notice: Closing of the United States Patent and Trademark Office on Tuesday, January 16, 2024 (1519 OG 223, signed 2024-01-30) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-11.htm> | 2024-01-30 | 1 |
| `USPTO-CLOSING-20241224` | USPTO notice: Closing of the United States Patent and Trademark Office on Tuesday, December 24, 2024 (1531 OG 116, signed 2025-01-07) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-10.htm> | 2025-01-07 | 1 |
| `USPTO-CLOSING-20250106` | USPTO notice: Closing of the United States Patent and Trademark Office on Monday, January 6, 2025, and Tuesday, January 7, 2025 (1531 OG 236, signed 2025-01-15) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-8.htm> | 2025-01-15 | 2 |
| `USPTO-CLOSING-20250109` | USPTO notice: Closing of the United States Patent and Trademark Office on Thursday, January 9, 2025 (1531 OG 235, signed 2025-01-15) <https://www.uspto.gov/web/offices/com/sol/og/2025/week52/TOCCN/item-9.htm> | 2025-01-15 | 1 |
| `USPTO-BULLETIN-20251223` | USPTO bulletin: Closing of the USPTO on Wednesday, Dec. 24, and Friday, Dec. 26, 2025 (sent 2025-12-23 2:15 PM EST) <https://content.govdelivery.com/accounts/USPTO/bulletins/401462b> | 2025-12-23 | 2 |
| `USPTO-OG-1542-393` | USPTO notice: Closing of the United States Patent and Trademark Office on Wednesday, December 24, 2025, and Friday, December 26, 2025 (1542 OG 393, notice dated 2025-12-29) <https://www.uspto.gov/web/offices/com/sol/og/2026/week03/TOC.htm> | 2025-12-29 | 0 |
| `USPTO-OG-1544-129` | USPTO notice: Closing of the United States Patent and Trademark Office on Monday, January 26, 2026, and Tuesday, January 27, 2026 (1544 OG 129, notice dated 2026-02-05) <https://www.uspto.gov/web/offices/com/sol/og/2026/week09/TOC.htm> | 2026-02-05 | 2 |

## EPO union (`EPO.json`, Europe/Berlin, coverage 2015-01-01 to 2028-12-31, members EPO-MUNICH, EPO-THEHAGUE, EPO-BERLIN, 4 sources)

Rule 134(1) EPC extends a period that expires on a day on which any filing office is closed; the union therefore has no closed days of its own. The two fictions (`EPO.R126`) carry the Rule 126(2) EPC ten-day rule and the Rule 126(2) change of 2023-11-01 (OJ EPO 2022, A101).

| Id | Source | Published | Entries citing it |
|---|---|---|---|
| `EPC-R134` | EPC Rule 134 - Extension of periods <https://www.epo.org/en/legal/epc/2020/r134.html> | n/a | 0 |
| `EPC-R126` | EPC Rule 126 - Notification by postal services <https://www.epo.org/en/legal/epc/2020/r126.html> | n/a | 1 |
| `EPO-OJ-2022-A101` | OJ EPO 2022, A101 - Decision of the Administrative Council of 13 October 2022 amending Rules 46, 49, 50, 57, 65, 82, 126, 127 and 131 EPC (CA/D 10/22) <https://www.epo.org/en/legal/official-journal/2022/11/a101> | 2022-11-30 | 1 |
| `EPO-OJ-2026-A27` | OJ EPO 2026, A27 - Decision of the Administrative Council of 19 March 2026 deleting Rules 126, 127 and 128 EPC and amending Rule 134 EPC (CA/D 2/26), in force 1 April 2027 <https://www.epo.org/en/legal/official-journal/2026/04/a27> | 2026-04-30 | 0 |

## EPO-MUNICH (`EPO-offices/EPO-MUNICH.json`, Europe/Berlin, coverage 2015-01-01 to 2028-12-31, 210 closed days, 15 sources)

| Id | Source | Published | Entries citing it |
|---|---|---|---|
| `EPO-OJ-2014-A108` | OJ EPO 2014, A108 - Notice of 30 October 2014: closing days of the EPO filing offices in 2015 <https://www.epo.org/en/legal/official-journal/2014/11/a108> | 2014-11-30 | 15 |
| `EPO-OJ-2015-A69` | OJ EPO 2015, A69 - Notice of 27 July 2015: closing days of the EPO filing offices in 2016 <https://www.epo.org/en/legal/official-journal/2015/08/a69> | 2015-08-31 | 15 |
| `EPO-OJ-2016-A74` | OJ EPO 2016, A74 - Notice of 21 July 2016: closing days of the EPO filing offices in 2017 <https://www.epo.org/en/legal/official-journal/2016/09/a74> | 2016-09-30 | 15 |
| `EPO-OJ-2017-A97` | OJ EPO 2017, A97 - Notice of 7 November 2017: closing days of the EPO filing offices in 2018 <https://www.epo.org/en/legal/official-journal/2017/11/a97> | 2017-11-30 | 14 |
| `EPO-OJ-2018-A81` | OJ EPO 2018, A81 - Notice of 5 October 2018: closing days of the EPO filing offices in 2019 <https://www.epo.org/en/legal/official-journal/2018/10/a81> | 2018-10-31 | 17 |
| `EPO-OJ-2019-A97` | OJ EPO 2019, A97 - Notice of 14 November 2019: closing days of the EPO filing offices in 2020 <https://www.epo.org/en/legal/official-journal/2019/11/a97> | 2019-11-29 | 14 |
| `EPO-OJ-2020-A115` | OJ EPO 2020, A115 - Notice of 16 October 2020: closing days of the EPO filing offices in 2021 <https://www.epo.org/en/legal/official-journal/2020/10/a115> | 2020-10-30 | 14 |
| `EPO-OJ-2021-A85` | OJ EPO 2021, A85 - Notice of 11 November 2021: closing days of the EPO filing offices in 2022 <https://www.epo.org/en/legal/official-journal/2021/11/a85> | 2021-11-30 | 14 |
| `EPO-OJ-2022-A107` | OJ EPO 2022, A107 - Notice of 14 November 2022: closing days of the EPO filing offices in 2023 <https://www.epo.org/en/legal/official-journal/2022/11/a107> | 2022-11-30 | 15 |
| `EPO-OJ-2023-A80` | OJ EPO 2023, A80 - Notice of 11 September 2023: closing days of the EPO filing offices in 2024 <https://www.epo.org/en/legal/official-journal/2023/09/a80> | 2023-09-29 | 16 |
| `EPO-OJ-2024-A91` | OJ EPO 2024, A91 - Notice of 16 October 2024: closing days of the EPO filing offices in 2025 <https://www.epo.org/en/legal/official-journal/2024/10/a91> | 2024-10-31 | 16 |
| `EPO-OJ-2025-A40` | OJ EPO 2025, A40 - Notice of 10 June 2025: closing days of the EPO filing offices in 2026 <https://www.epo.org/en/legal/official-journal/2025/06/a40> | 2025-06-30 | 14 |
| `EPO-OJ-2026-A30` | OJ EPO 2026, A30 - Notice of 27 May 2026: closing days of the EPO filing offices in 2027 <https://www.epo.org/en/legal/official-journal/2026/06/a30> | 2026-06-30 | 26 |
| `EPO-OJ-2020-A56` | OJ EPO 2020, A56 - Decision of 27 April 2020: closure of the EPO filing offices on 22 May 2020 <https://www.epo.org/en/legal/official-journal/2020/05/a56> | 2020-05-29 | 1 |
| `EPO-OJ-2020-A139` | OJ EPO 2020, A139 - Notice of 16 December 2020: additional days on which the EPO filing offices are closed in 2021 <https://www.epo.org/en/legal/official-journal/2020/12/a139> | 2020-12-22 | 4 |

## EPO-THEHAGUE (`EPO-offices/EPO-THEHAGUE.json`, Europe/Amsterdam, coverage 2015-01-01 to 2028-12-31, 177 closed days, 15 sources)

| Id | Source | Published | Entries citing it |
|---|---|---|---|
| `EPO-OJ-2014-A108` | OJ EPO 2014, A108 - Notice of 30 October 2014: closing days of the EPO filing offices in 2015 <https://www.epo.org/en/legal/official-journal/2014/11/a108> | 2014-11-30 | 15 |
| `EPO-OJ-2015-A69` | OJ EPO 2015, A69 - Notice of 27 July 2015: closing days of the EPO filing offices in 2016 <https://www.epo.org/en/legal/official-journal/2015/08/a69> | 2015-08-31 | 11 |
| `EPO-OJ-2016-A74` | OJ EPO 2016, A74 - Notice of 21 July 2016: closing days of the EPO filing offices in 2017 <https://www.epo.org/en/legal/official-journal/2016/09/a74> | 2016-09-30 | 12 |
| `EPO-OJ-2017-A97` | OJ EPO 2017, A97 - Notice of 7 November 2017: closing days of the EPO filing offices in 2018 <https://www.epo.org/en/legal/official-journal/2017/11/a97> | 2017-11-30 | 14 |
| `EPO-OJ-2018-A81` | OJ EPO 2018, A81 - Notice of 5 October 2018: closing days of the EPO filing offices in 2019 <https://www.epo.org/en/legal/official-journal/2018/10/a81> | 2018-10-31 | 13 |
| `EPO-OJ-2019-A97` | OJ EPO 2019, A97 - Notice of 14 November 2019: closing days of the EPO filing offices in 2020 <https://www.epo.org/en/legal/official-journal/2019/11/a97> | 2019-11-29 | 14 |
| `EPO-OJ-2020-A115` | OJ EPO 2020, A115 - Notice of 16 October 2020: closing days of the EPO filing offices in 2021 <https://www.epo.org/en/legal/official-journal/2020/10/a115> | 2020-10-30 | 13 |
| `EPO-OJ-2021-A85` | OJ EPO 2021, A85 - Notice of 11 November 2021: closing days of the EPO filing offices in 2022 <https://www.epo.org/en/legal/official-journal/2021/11/a85> | 2021-11-30 | 11 |
| `EPO-OJ-2022-A107` | OJ EPO 2022, A107 - Notice of 14 November 2022: closing days of the EPO filing offices in 2023 <https://www.epo.org/en/legal/official-journal/2022/11/a107> | 2022-11-30 | 11 |
| `EPO-OJ-2023-A80` | OJ EPO 2023, A80 - Notice of 11 September 2023: closing days of the EPO filing offices in 2024 <https://www.epo.org/en/legal/official-journal/2023/09/a80> | 2023-09-29 | 11 |
| `EPO-OJ-2024-A91` | OJ EPO 2024, A91 - Notice of 16 October 2024: closing days of the EPO filing offices in 2025 <https://www.epo.org/en/legal/official-journal/2024/10/a91> | 2024-10-31 | 12 |
| `EPO-OJ-2025-A40` | OJ EPO 2025, A40 - Notice of 10 June 2025: closing days of the EPO filing offices in 2026 <https://www.epo.org/en/legal/official-journal/2025/06/a40> | 2025-06-30 | 13 |
| `EPO-OJ-2026-A30` | OJ EPO 2026, A30 - Notice of 27 May 2026: closing days of the EPO filing offices in 2027 <https://www.epo.org/en/legal/official-journal/2026/06/a30> | 2026-06-30 | 21 |
| `EPO-OJ-2020-A56` | OJ EPO 2020, A56 - Decision of 27 April 2020: closure of the EPO filing offices on 22 May 2020 <https://www.epo.org/en/legal/official-journal/2020/05/a56> | 2020-05-29 | 1 |
| `EPO-OJ-2020-A139` | OJ EPO 2020, A139 - Notice of 16 December 2020: additional days on which the EPO filing offices are closed in 2021 <https://www.epo.org/en/legal/official-journal/2020/12/a139> | 2020-12-22 | 5 |

## EPO-BERLIN (`EPO-offices/EPO-BERLIN.json`, Europe/Berlin, coverage 2015-01-01 to 2028-12-31, 176 closed days, 15 sources)

| Id | Source | Published | Entries citing it |
|---|---|---|---|
| `EPO-OJ-2014-A108` | OJ EPO 2014, A108 - Notice of 30 October 2014: closing days of the EPO filing offices in 2015 <https://www.epo.org/en/legal/official-journal/2014/11/a108> | 2014-11-30 | 13 |
| `EPO-OJ-2015-A69` | OJ EPO 2015, A69 - Notice of 27 July 2015: closing days of the EPO filing offices in 2016 <https://www.epo.org/en/legal/official-journal/2015/08/a69> | 2015-08-31 | 11 |
| `EPO-OJ-2016-A74` | OJ EPO 2016, A74 - Notice of 21 July 2016: closing days of the EPO filing offices in 2017 <https://www.epo.org/en/legal/official-journal/2016/09/a74> | 2016-09-30 | 11 |
| `EPO-OJ-2017-A97` | OJ EPO 2017, A97 - Notice of 7 November 2017: closing days of the EPO filing offices in 2018 <https://www.epo.org/en/legal/official-journal/2017/11/a97> | 2017-11-30 | 14 |
| `EPO-OJ-2018-A81` | OJ EPO 2018, A81 - Notice of 5 October 2018: closing days of the EPO filing offices in 2019 <https://www.epo.org/en/legal/official-journal/2018/10/a81> | 2018-10-31 | 14 |
| `EPO-OJ-2019-A97` | OJ EPO 2019, A97 - Notice of 14 November 2019: closing days of the EPO filing offices in 2020 <https://www.epo.org/en/legal/official-journal/2019/11/a97> | 2019-11-29 | 12 |
| `EPO-OJ-2020-A115` | OJ EPO 2020, A115 - Notice of 16 October 2020: closing days of the EPO filing offices in 2021 <https://www.epo.org/en/legal/official-journal/2020/10/a115> | 2020-10-30 | 12 |
| `EPO-OJ-2021-A85` | OJ EPO 2021, A85 - Notice of 11 November 2021: closing days of the EPO filing offices in 2022 <https://www.epo.org/en/legal/official-journal/2021/11/a85> | 2021-11-30 | 11 |
| `EPO-OJ-2022-A107` | OJ EPO 2022, A107 - Notice of 14 November 2022: closing days of the EPO filing offices in 2023 <https://www.epo.org/en/legal/official-journal/2022/11/a107> | 2022-11-30 | 12 |
| `EPO-OJ-2023-A80` | OJ EPO 2023, A80 - Notice of 11 September 2023: closing days of the EPO filing offices in 2024 <https://www.epo.org/en/legal/official-journal/2023/09/a80> | 2023-09-29 | 14 |
| `EPO-OJ-2024-A91` | OJ EPO 2024, A91 - Notice of 16 October 2024: closing days of the EPO filing offices in 2025 <https://www.epo.org/en/legal/official-journal/2024/10/a91> | 2024-10-31 | 13 |
| `EPO-OJ-2025-A40` | OJ EPO 2025, A40 - Notice of 10 June 2025: closing days of the EPO filing offices in 2026 <https://www.epo.org/en/legal/official-journal/2025/06/a40> | 2025-06-30 | 12 |
| `EPO-OJ-2026-A30` | OJ EPO 2026, A30 - Notice of 27 May 2026: closing days of the EPO filing offices in 2027 <https://www.epo.org/en/legal/official-journal/2026/06/a30> | 2026-06-30 | 21 |
| `EPO-OJ-2020-A56` | OJ EPO 2020, A56 - Decision of 27 April 2020: closure of the EPO filing offices on 22 May 2020 <https://www.epo.org/en/legal/official-journal/2020/05/a56> | 2020-05-29 | 1 |
| `EPO-OJ-2020-A139` | OJ EPO 2020, A139 - Notice of 16 December 2020: additional days on which the EPO filing offices are closed in 2021 <https://www.epo.org/en/legal/official-journal/2020/12/a139> | 2020-12-22 | 5 |

## WIPO International Bureau (`WIPO.json`, Europe/Zurich, coverage 2015-01-01 to 2028-12-31, 100 closed days, 15 sources)

The International Bureau publishes its non-working days each year in the PCT Newsletter (PCT Rule 80.5); the December issue lists the following year.

| Id | Source | Published | Entries citing it |
|---|---|---|---|
| `PCT-NL-2015-01` | PCT Newsletter No. 01/2015 (January 2015): non-working days at the IB in 2015 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2015-pct_news_2015_1.pdf> | 2015-01-31 | 9 |
| `PCT-NL-2015-12` | PCT Newsletter No. 12/2015 (December 2015): non-working days at the IB in 2016 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2015-pct_news_2015_12.pdf> | 2015-12-31 | 8 |
| `PCT-NL-2016-11` | PCT Newsletter No. 11/2016 (November 2016): non-working days at the IB in 2017 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2016-pct_news_2016_11.pdf> | 2016-11-30 | 8 |
| `PCT-NL-2017-12` | PCT Newsletter No. 12/2017 (December 2017): non-working days at the IB in 2018 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2017-pct_news_2017_12.pdf> | 2017-12-31 | 8 |
| `PCT-NL-2018-12` | PCT Newsletter No. 12/2018 (December 2018): non-working days at the IB in 2019 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2018-pct_news_2018_12.pdf> | 2018-12-31 | 8 |
| `PCT-NL-2019-12` | PCT Newsletter No. 12/2019 (December 2019): non-working days at the IB in 2020 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2019-pct_news_2019_12.pdf> | 2019-12-31 | 6 |
| `PCT-NL-2020-12` | PCT Newsletter No. 12/2020 (December 2020): non-working days at the IB in 2021 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2020-pct_news_2020_12.pdf> | 2020-12-31 | 8 |
| `PCT-NL-2021-12` | PCT Newsletter No. 12/2021 (December 2021): non-working days at the IB in 2022 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2021-pct_news_2021_12.pdf> | 2021-12-31 | 8 |
| `PCT-NL-2022-12` | PCT Newsletter No. 12/2022 (December 2022): non-working days at the IB in 2023 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2022-pct_news_2022_12.pdf> | 2022-12-31 | 7 |
| `PCT-NL-2023-12` | PCT Newsletter No. 12/2023 (December 2023): non-working days at the IB in 2024 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2023-pct_news_2023_12.pdf> | 2023-12-31 | 8 |
| `PCT-NL-2024-12` | PCT Newsletter No. 12/2024 (December 2024): non-working days at the IB in 2025 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2024-pct_news_2024_12.pdf> | 2024-12-31 | 8 |
| `PCT-NL-2025-12` | PCT Newsletter No. 12/2025 (December 2025): non-working days at the IB in 2026 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2025-pct_news_2025_12.pdf> | 2025-12-31 | 12 |
| `PCT-NL-2026-11` | PCT Newsletter No. 11/2026 (November 2026): non-working days at the IB at the end of 2026 and 1 January 2027 <https://www.wipo.int/documents/d/pct-system/newsletters-en-2026-pct-news-2026-11.pdf> | 2026-11-30 | 1 |
| `PCT-NL-2015-02` | PCT Newsletter No. 02/2015 (February 2015): change in one of the non-working days at the IB (24 September replaced by 23 September 2015) <https://www.wipo.int/documents/d/pct-system/newsletters-en-2015-pct_news_2015_2.pdf> | 2015-02-28 | 1 |
| `WIPO-HOLIDAYS-PAGE` | WIPO - Official Holidays (closing days 2026: corroborates PCT Newsletter 12/2025) <https://www.wipo.int/contact/en/holidays.html> | n/a | 0 |
