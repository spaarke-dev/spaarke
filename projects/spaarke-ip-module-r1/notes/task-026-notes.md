# Task 026: Inventor and ownership write rules with inheritance flags (FR-13)

Rigor FULL. All 7 acceptance criteria met. Branch `ip-r1/task-026` (from `work/spaarke-ip-module-r1` at cabb367b11). BFF code on the branch only; nothing deployed. The one dev write set was the masking proof (owner OK 2026-12-08), fully undone.

## What was built

`Services/Ip/IpPartyRules.cs` (the task 021 seam, filled; same `Rule` registration on `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_ipownership`):

- **Row core** `CheckAsync(IpRuleRow, read, ct)`: caller-independent, reads nothing. Inventor link and ownership rows only (the inventor person is admitted). First refusal wins, in this order:
  1. exactly one of right and family, else `ip_party_row_target_invalid`;
  2. ownership only: exactly one of organisation and contact, else `ip_party_row_target_invalid`;
  3. `sprk_sharepercent` a finite number in 0 to 100 (a string, bool, NaN or infinity is refused, never read as 0), else `ip_share_out_of_range`;
  4. ownership only: `sprk_todate` not before `sprk_fromdate`, and both parse as dates (equal days are allowed), else `ip_date_range_invalid`.
- **Set core** `CheckInventorOrders(links)`: the same order twice on one right or on one family is `ip_inventor_order_duplicate`; a link with no order never collides; different rights or the family never collide with each other.
- **Effective parties** (pure, for task 036 and task 061):
  - `EffectiveInventors(familyLinks, rightLinks)`: the right's own links when it has any, otherwise the family's; ordered by order, then id.
  - `CurrentOwners(familyRows, rightRows, asOf)`: per ownership role, the right's own rows replace the family's rows of that role; then only current rows (no to-date, or to-date on or after `asOf`, as in fact contract 1.11).
  - Each row carries `Inherited` (from the family list, or a right copy still flagged `sprk_inheritedfromfamily`).
- Types are nested in `IpPartyRules` (`InventorLink`, `OwnershipRow`, `Effective<T>`); no DI, no interface (ADR-010).

## Decisions and deviations

- **Code name.** The POML says `ip_party_target_invalid`; task 021's `IpErrorCodes.PartyRowTargetInvalid` is `ip_party_row_target_invalid` (final, and the POML forbids editing the file). The constant is used. The fixture uses the constant's value.
- **Owner party rule (org or contact)** is in scope although the POML lists four codes: `docs/data-model/sprk_ipownership.md` (task 014) assigns "exactly one of organisation and contact" to this task, and `PartyRowTargetInvalid` is the code that fits. One-line justification per the "test scope" criterion.
- **Own rows override, flag or not.** A right's rows count as its own whether or not they are flagged inherited, so a copy the family wizard made stays the right's list when the family later gets a third inventor (acceptance 1), and deleting one copy does not make the right fall back to the family. The flag only reports which rows still follow the family (task 035 propagates to those).
- **Override of ownership is per role**, including a right's ended rows (the right records its own chain for that role).
- **Date columns on the inventor link** (remuneration dates) are not checked: no rule is stated.
- No read is made, so there is no read-failure path and no `ip_check_failed` here.
- No log line anywhere; refusal details carry column names only (ADR-015, NFR-04); one test proves a refusal never echoes values.

## Deferred (notes/defer-issues.md)

- **DEF-6**: a single create cannot see its siblings, so a duplicate order is caught only by the set rule (callers with a list: wizard, import, propagation); generic updates of party rows skip the party rules (no per-table update hook, E1). Options listed; the owner decides.
- **DEF-7**: shares adding up to more than 100 (the code's own doc mentions it) need a period model first.

## Placement Justification (CLAUDE.md §10)

In the BFF: pure static functions of the write path, reused by the family wizard preview (036), the fact read (061) and propagation (035); no separate-host question (ADR-052: no background work). ADR-010: static, no DI. Component justification (CLAUDE.md §11): existing = the task 021 seam `IpPartyRules` (extended, not duplicated); extension = filled in place; cost of doing nothing = invalid party rows (two targets, shares of 250, reversed periods) are written and the wizard/fact read have no single definition of "effective inventors" or "current owners".

## Publish size (NFR-06, CLAUDE.md §10)

Fresh `origin/master` (d2b48b089e) vs this branch with the change, both `dotnet publish -c Release src/server/api/Sprk.Bff.Api/` in short-path worktrees, `Compress-Archive -CompressionLevel Optimal`, 186 files each:

| Side | Zip |
|---|---|
| master d2b48b089e | 42.209 MB |
| branch (cabb367b11 + this task) | 42.123 MB |

Delta -0.086 MB (master is ahead of the branch base; the task adds a few KB of IL). No package or csproj change, so no new CVE. Temporary master worktree removed with `Remove-WorktreeSafe.ps1`.

## Tests

`tests/unit/domain/Ip/IpPartyRulesTests.cs` (domain KEEP path, no mocks): target (both, neither, cleared, owner party), share (range, non-numbers), dates (equal, reversed, unparseable, typed), order set rule, effective inventors (the divisional case with a third family inventor, copies, empty, no-order stability), current owners (ended, open, future, same-day, per-role override, ended own chain), refusal text carries no values, and 6 cases from `tests/fixtures/ip-module/negative-cases.json` run through the same cores. Domain `Ip` filter: 147 passed.

Negative-case fixture entries added for the four codes plus a positive control (`neg-party-both-targets`, `neg-party-no-target`, `neg-inventor-order-duplicate`, `neg-share-over-100`, `neg-ownership-to-before-from`, `pos-ownership-valid`); they use `input.row` / `input.links` and `via: party-core-check | party-set-check`.

## Column-security proof (acceptance 7): PASS (2026-12-08, dev, owner OK "Yes, run it in dev")

Run: `pwsh scripts/Test-IpInventorColumnMasking.ps1 -Apply`, Test User 1 (testuser1@spaarke.com, not an administrator; Spaarke Basic User, Office Add In User, Core User; no IP role; in no IP team before the run).

| Reading | Result |
|---|---|
| Test User 1 holds `Spaarke IP User` directly, is not in the team (so not in the profile path): reads the test inventor and test inventor link | rows readable (names present); all six secured columns EMPTY (nationality, residence, mailing address, employee id on the inventor; address and nationality as filed on the link) |
| Test User 1 added to team `Spaarke IP Users` (a profile member): same two rows | all six secured columns carry their values |
| Undo | team membership and direct role removed, both test rows deleted |

Read back by a separate query after the run: Test User 1 holds Spaarke Basic User, Spaarke Office Add In User and Spaarke Core User only (no `Spaarke IP User`); is not a member of `Spaarke IP Users` (its only team is `Spaarke Business Unit 1`); `sprk_ipinventors` and `sprk_ipinventorlinks` hold 0 rows.

First-run history (the write branch had never run): the first two `-Apply` runs stopped at "create the test inventor" with a 403, and the script's undo left dev clean each time (read back: no IP role, tables empty). The first run created the rows, owned by the test user, before assigning the role; the script was reordered to assign the role first and wait 20 s (a row cannot be assigned to an owner who holds no read privilege on the table). The second run still got a 403 at the same step, while a direct probe with the same payload (role, 20 s, create with owner) succeeded, so the second 403 looks like role-propagation timing; its exact cause was not established. The third run passed with no change to that part. The script now names the failing step and prints the Dataverse error body, so a repeat 403 can be read. If it recurs, raise the wait after the role assignment.
## Review results

- **Adversarial verifier** (one full pass, opus): the row cores, value-type handling, inheritance and the fact-contract definition of current owners held. Findings fixed in this task:
  - F1: the proof script never assigned `$linkSet` (dry run silently skipped the link-table emptiness check; `-Apply` would have failed before any role or team change). Fixed, plus `Set-StrictMode`, a property-presence read for masked columns, and the names-present check.
  - F2: the script header and the fixture README were out of date. Fixed.
  - Re-check scope: the script's parse and dry run (read-only) were re-run against dev: preconditions and plan print, nothing written.
  - F4 reported, not fixable inside this task: DEF-6 (order uniqueness has no single-row path; generic updates skip the party rules). The owner decides the option; no GitHub issue was filed (the owner asked for none in wave 5).
- **Known limits**: K1 dates compare by the day as written (one client, Date columns). K3 a right's copy still flagged `sprk_inheritedfromfamily` reports `Inherited = true`, which matches FR-13's "marked inherited"; task 061 maps it to the fact contract's `inherited`.
- **code-review / adr-check**: ADR-002 (server-side, fail closed: unreadable shares and dates are refused), ADR-010 (static, no DI), ADR-015 (no values in refusals; a test proves it), ADR-019 (codes from `IpErrorCodes`, file untouched), ADR-038 (domain KEEP path, no mocks). No violation.
- **Class grep (9.5 rule 6)**: the repeatable pattern is "a numeric column read as `IpRuleRow.Number` (long only) that a JSON body can send as a double"; `IpPartyRules` reads decimals itself. Other IP cores read whole numbers and choices only, so no other match in the task's files.

rework: fix-round-1 task 026
