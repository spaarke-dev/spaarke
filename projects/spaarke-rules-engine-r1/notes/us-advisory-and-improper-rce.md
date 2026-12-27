# US-PAT-L540 and US-PAT-L793: reply dates counted from the wrong letter

**State (2026-12-26):** both drafts are listed in `content/docketing/drafts/withheld.json`, so the next assembled release leaves them out (owner, 2026-12-26). The committed releases are unchanged. The corrected rules come in their own PR, which merges only after the owner has confirmed their content.

Read against the primary sources; not legal advice, and not counsel-verified.

| | US-PAT-L540 | US-PAT-L793 |
|---|---|---|
| Letter | Advisory action | Notice of improper request for continued examination (RCE), form PTO-2051 |
| The draft said | File an amendment within 1 month of the letter, Mandatory | Reply within 2 months of the letter, Mandatory |
| The source says | The letter starts no period. The final rejection's period keeps running, at most to six months (MPEP 706.07(f), 714.13; 35 U.S.C. 133) | The letter starts no period. The earlier action's period keeps running from that action's mailing date (MPEP 706.07(h); PTO-2051, boxes 3, 6 and 7) |
| Exception | First reply within two months of the final rejection AND the advisory action mailed after the three-month date: the shortened period ends on the advisory action's own mailing date | None found that gives two months from this notice. Two months do run from other letters: a reply made in good faith but incomplete (7.42.08), and some letters in appealed applications (7.42.12, 7.42.14) |

## What stays on the calendar without them

- **Advisory action:** the after-final reply before it closes US-PAT-OA-FINAL's dates (a person confirms). US-PAT-APPEAL-NOTICE keeps the three-month to six-month dates open (G205-10), for designs too; US-PAT-RCE does so for patents.
- **Improper RCE:** the RCE closes the dates of US-PAT-OA-FINAL, US-PAT-RCE and US-PAT-APPEAL-NOTICE alike. Nothing is left, so the corrected rule is needed. Until then a person must reopen the dates.

## Decisions

- **A `withheld.json` list, not `migratedFrom`.** A draft also leaves the release when a curated rule names its legacy ids. For L793 that would claim a coverage that does not exist. The `_deferred/` folder has one fixed reason about another question.
  - Existing: `superseded`, `deferred-u14`, `error-findings`. Extension: one more reason in the same assembler. Without it: two wrong dates go into the next release, or the coverage report gives a false reason.
- **A wrong key stops the assembly,** so a typing error cannot let a rule back in.

## Checks

Trial `assemble` of the real content: 1,497 rules before, 1,495 after; 2 withheld; the other counts unchanged. `build-bundle` on that tree: 0 errors.

## Not settled by the sources, for a lawyer

- Whether the exception for advisory actions applies when the final rejection lacks its standard paragraph.
- An improper RCE in an application under appeal, or in one of a type that cannot have an RCE.
- Three more drafts may have the same fault: US-PAT-L584 (after a final rejection), US-PAT-L302, US-PAT-L766. US-PAT-L291 and US-PAT-L316-T1/-T2/-T3 need checking against the letter. US-PAT-L91 (check after an advisory action, 30 days) can be late.
