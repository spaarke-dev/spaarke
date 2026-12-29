# Authored drafts: patent annuities

Rules written new from the cited law, with no legacy rule behind them, for EP (pending applications and unitary patents), GB, DE, FR, JP, KR, CA and AU. **Draft - not counsel-verified.** They are not in `rules/` and not in any release: the content CLI does not read this folder, and `assemble` reads only the migrated drafts beside it.

| Folder | Holds |
|---|---|
| `rules/{JUR}/PAT-ANNUITY/` | One start rule per route and its `-NEXT` rule (same cycle, fires when a yearly fee is recorded as paid) |
| `catalog/PAT-ANNUITY.json` | The IP stage codes the rules name. No new Action or Task type: the rules use those of the shared and the draft catalogs |
| `golden/{JUR}/PAT-ANNUITY/` | Golden cases of each rule (`rule-golden-v1`). Expected dates come from the cited law, not from the engine |

`AuthoredDraftTests` (`tests/unit/Spaarke.Rules.Cli.Tests`) assembles these rules with the curated content and the draft catalogs, validates and analyses the result, and runs the golden cases.

**The rule for every date here**: never later than the law allows. Where the law allows a later day than the format can show, or where the source leaves a doubt, the rule shows the earlier day and names a gap. A route whose date could come out too late is not planned at all, and says so in the rule's description.

**Period numbers** are patent years as the office counts them (year N is due on anniversary N-1), except CA and AU, whose offices number the anniversary.

**Effective from** 2020-01-01 (CA: 2019-10-30, when its present late-period rule began): the law before that date was not checked.

## Before a release holds them

**The end of the term.** The JP and KR rules end 20 years after the filing date (`until` with a `period`), one rule per route: a national application counts from its own filing date, a PCT entry from the PCT application's, a divisional from the first application's. The expiry date (`asset.dates.expiry`) never bounds a yearly fee: a field derivation writes it, for a patent it is not the end of the term, and the validator refuses it (RV081). Every date these rules read counts in `RenewalInputsFingerprint`.

A rule that counts from the first application above the parent (`asset.parentChain.firstApplication.filingDate`) also tests that application's filing type with `in`; the validator refuses one that does not, or that names a type with an application above it (RV044; the list is `IpFactDocument.FirstFilingTypes`). The rules for a European patent in DE, FR and GB and for a unitary patent read it, for a direct European application, one from the PCT and a divisional alike.

**The first year after a European grant.** These rules start with the first patent year that begins on or after the grant date (`firstTermOnOrAfter`), and do not read which years were paid at the EPO: a record of those payments that is incomplete, or that already holds the next year, does not move the first national or unitary fee. The grant date must be the day of the mention in the European Patent Bulletin. The unitary rules plan only for a mention on or after 2023-06-01, when the system began.

## Not drafted

- **CN**: the year of grant is paid with the registration, and a fee is owed only for the years after it. The cycle cannot start strictly after the grant, so about half of all grants would get an overdue Task for a year already paid.
- **IN**: fees that passed before a late grant are due together three months after the recording. While that block is open the cycle hides the next yearly fee, which can fall due earlier than the block.

## Gaps

`MG-01` (the office has no calendar yet: no move for closed days) is defined in `projects/spaarke-rules-engine-r1/notes/task-203-migration-full.md`.

| Id | Meaning |
|---|---|
| AN-01 | One closed-day setting serves the due day and the end of the late period. The EPO moves only the second for a pending application, so neither is moved: the end of the late period can be up to a few days early |
| AN-02 | A UK divisional whose own parent is a PCT entry or another divisional is not planned: the filing date that counts is more than one level up and the rule does not read it |
| AN-03 | Divisional applications are not planned: the fees that had passed are due on or shortly after the divisional's own filing |
| AN-04 | After a PCT entry the law can move the first due date, or start its payment periods, later than the normal date; the normal date is shown |
| AN-05 | A PCT entry without a recorded priority date is not planned, and the plan names the missing date, also where there is no priority claim: the entry can come after the late period of year 3, and that fee would be passed over. The same can still happen with a priority less than a month older than the international filing, or with a late entry |
| AN-06 | Year 3 may be paid from six months before the due date; the window shows three months |
| AN-07 | A Task for the next year that is already open when the patent is granted is not closed by the grant; a person closes it, because that year belongs to the national offices or the unitary patent |
| AN-08 | A first fee that falls due shortly after the mention of grant (or, for a unitary patent, around the notice of registration) may be paid later without surcharge; the normal date is shown |
| AN-10 | The renewal date (the anniversary, on which an unpaid patent ends) and the first day to pay are not shown |
| AN-11 | Late grant: the block is shown three months after the grant, the law allows to the end of that month. An anniversary shortly before or after the grant is shown on its normal, earlier day |
| AN-12 | The surcharge starts after the second month; only the end of the sixth month is shown |
| AN-13 | The last day of the late period is derived from the text; the office gives no example |
| AN-14 | The fees for years 1 to 3, paid around the registration, are not planned |
| AN-16 | If the registration has the same day and month as the filing that the 20 years are counted from, one fee too many is planned at the end, on the last day of the term |
| AN-17 | Where the due day is the last day of a short month the law gives the whole sixth month; the rule shows the same day number, one to three days early |
| AN-18 | The late period runs to two months after the office's notice when that is later; only the six months are shown |
| AN-19 | Applications filed before 1 October 1989 count from the issue date and are not planned |
| AN-20 | A fee that is unpaid when the patent issues is due with the first anniversary on or after the issue; the original dates are shown |
| AN-21 | Fees for an extended or supplementary term are not planned |
| AN-22 | A patent of addition owes no renewal fee, and no fact tells it apart |
| AN-23 | A filing on 29 February: 28 February is used in other years; not confirmed by the office |
| AN-24 | A payment history loaded with another way of numbering the years gives the wrong next year |
| AN-25 | A year closed as not payable does not start the next one: the shared Task type has no Action for it |
| AN-26 | The series starts from a recorded Action (filing, entry, grant or registration). The check for loaded rights plans from the stored filing, entry, grant or registration date instead; a right without the date it needs gets no plan |
| AN-27 | A correction of the filing date of the parent, or of the first application above it, does not by itself plan the open year again |
| AN-28 | Filed on 29 February: whether the new year begins on 28 February or on 1 March in a year without that day is open. For the comparison with the grant date 1 March is used, so a grant on 1 March still takes the year that began that day; the due dates are not moved |
