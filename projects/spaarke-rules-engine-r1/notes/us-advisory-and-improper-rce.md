# US-PAT-L540 and US-PAT-L793: reply dates counted from the wrong letter

**State (2026-12-27):** the owner confirmed on 2026-12-27 that both letters start no new reply period, that the check is due seven days after the letter, and that the advisory action rule also replaces US-PAT-L91. The drafts are replaced by two curated rules, US-PAT-ADVISORY-CHECK and US-PAT-RCE-IMPROPER-CHECK. Between the two changes, `drafts/withheld.json` kept the drafts out of an assembled release; the file is gone because nothing is withheld now. The committed releases are unchanged.

Read against the primary sources; not legal advice, and not counsel-verified.

| | US-PAT-L540 | US-PAT-L793 |
|---|---|---|
| Letter | Advisory action | Notice of improper request for continued examination (RCE), form PTO-2051 |
| The draft said | File an amendment within 1 month of the letter, Mandatory | Reply within 2 months of the letter, Mandatory |
| The source says | The letter starts no period. The final rejection's period keeps running, at most to six months (MPEP 706.07(f), 714.13; 35 U.S.C. 133) | The letter starts no period. The earlier action's period keeps running from that action's mailing date (MPEP 706.07(h); PTO-2051, boxes 3, 6 and 7) |
| Exception | First reply within two months of the final rejection AND the advisory action mailed after the three-month date: the shortened period ends on the advisory action's own mailing date | None found that gives two months from this notice. Two months do run from other letters: a reply made in good faith but incomplete (7.42.08), and some letters in appealed applications (7.42.12, 7.42.14) |

## The corrected rules

Each creates one Recommended task seven days after the letter, moved back to an open day: look up the earlier action, check when its reply period ends, and reopen the reply dates if they were closed. No reply date is calculated, because a rule can count only from the letter that triggers it, not from the final rejection.

**Example.** A final rejection is mailed on 2 March 2027. The reply is due by 2 June 2027, or with paid extensions by 2 September 2027 at the latest. A letter is mailed on 14 May 2027. The old drafts gave 14 June (advisory action) and 14 July (improper RCE), both after the real date. The new check is due on 21 May.

## Why the check is needed

- **Advisory action:** the after-final reply before it closes US-PAT-OA-FINAL's dates (a person confirms). US-PAT-APPEAL-NOTICE keeps the three-month to six-month dates open (G205-10), for designs too; US-PAT-RCE does so for patents.
- **Improper RCE:** on a patent application after a final rejection, the RCE closes the dates of US-PAT-OA-FINAL, US-PAT-RCE, US-PAT-APPEAL-NOTICE and US-PAT-APPEAL-BRIEF (a person confirms). Without the check nothing would be left. The RCE Action does not exist for designs.

## Decisions and limits

- **Seven days is an office policy, not law.** The letter's own date does not work: the miss sweep closes an open engine Task on the first day after its due date.
- **The check can come too late.** The real period, or the current month of a paid extension, can end within the seven days (golden case `letter-close-to-the-last-day`). The rule text says to look at the earlier action on the day the letter arrives.
- **A letter recorded more than seven days after mailing** gives a task that is already past due. The miss sweep, once switched on, notifies the people responsible and closes it. No rule formula can count from the day of receipt.
- **Both Actions are entered by hand** for now: the signal map has no entry for either (#4704).
- **US-PAT-L91 is replaced too:** it checked the extension 30 days after an advisory action, which can be too late. The new rule covers every filing type it covered.
- **Component justification** for `withheld.json`: the assembler had `superseded`, `deferred-u14` and `error-findings`; `superseded` would have claimed a coverage that did not exist yet. An unknown key, an empty reason or an unreadable file stops the assembly.

## Checks

- With the old periods (one and two months, rolled forward) all golden cases of both rules fail; with the corrected ones they pass.
- Trial `assemble` on 2026-12-27, open questions of other drafts taken by name for the trial only: 1,560 rules, 48 of them curated; US-PAT-L91, US-PAT-L540 and US-PAT-L793 are superseded and not in the release.

## Not settled by the sources, for a lawyer

- Whether the exception for advisory actions applies when the final rejection lacks its standard paragraph.
- An improper RCE in an application under appeal, or in one of a type that cannot have an RCE.
- Three more drafts may have the same fault: US-PAT-L584 (after a final rejection), US-PAT-L302, US-PAT-L766. US-PAT-L291 and US-PAT-L316-T1/-T2/-T3 need checking against the letter.
