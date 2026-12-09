# Task 022: classification validation on create and update (FR-08) — final state (2026-12-08)

Rigor FULL. Branch `ip-r1/task-022` (worktree `C:\wt\ip022`), from `work/spaarke-ip-module-r1` at cabb367b11. BFF code on the branch only. Nothing deployed, no dev Dataverse writes.

## What was built

- **`Services/Ip/IpClassificationRules.cs`** (filled the task 021 seam):
  - `Evaluate(Input)`: the PURE core. The parsed filing type, office, parent, links and facts go in; the first refusal (or `null`) comes out. The wizard preview (036) and the lookup endpoints (028) call it on rows they already hold, with no write.
  - `CheckAsync(IpRuleRow, reader, ct)`: the caller-independent write-path core. It reads the filing type, office, stage and parent the row names through the reader it is given, then calls the same pure rules. The create path runs it through `Rule`; the key-field change runs it on the row as it will be.
  - The five rules, in this order: filing type valid at the office (`ip_filingtype_office_invalid`), IP type matches (`ip_filingtype_iptype_mismatch`), parent (`ip_parent_missing`, `ip_parent_not_allowed`), required links (`ip_required_link_missing`), required facts (`ip_required_fact_missing`).
  - The cheap rules decide before the later reads: a refusal on the office reads only the filing type and the office.
- **`Services/Ip/IpFilingTypeReader.cs`** (new): parses a filing type, an office (treaty flags), a stage's lifecycle and a parent right, and answers `IpFilingType.IsValidAt(office)` (design §5.4, task 016 notes). Typed (`OptionSetValue`, `EntityReference`, `bool`) and the caller's text form both parse.
- **`IpRuleRow.LinkTypeCodes`** (one `init` property): the link-type codes of the right's links, for the required-link rule. `null` = none supplied.
- **`IpKeyFieldChange`** (acceptance criterion 11): the right is read with its stage, parent and fact columns (`ClassificationContext`, never written) and its links (`sprk_iprightlinks` by from-right, link type code expanded), so the checks decide on the whole row. A key change that makes the filing type invalid at the office, or leaves a Pending right without a required fact or link, is refused with the `ip_` code and writes nothing. A key change cannot clear the filing type (it would step around the rules; `ip_key_change_invalid`).
- **`OwnedChildWrite.CallerRecordDisplay`** (shared helper, 6 lines): a number or yes/no now comes back as its invariant text ("659490000", "true"); it was `null`. The caller's reader could not give a rule a choice or a flag before. The existing callers read names, numbers and lookup ids, which are text.

## Decisions (for the PR and the owner)

1. **Office validity** is read exactly as task 016 documents it: the office is in the code list, OR the treaty group's flag is Yes AND the office is National, OR the group is None with an empty list and the office is National. A group of None with a list means those offices only.
2. **Planned** (the stage's lifecycle) skips required links and facts; the parent rule applies at every lifecycle. A right whose stage is not named is not known to be Planned, so links and facts apply (fail closed).
3. **Parent rule None with a parent named** is refused as `ip_parent_not_allowed` (the filing type takes no parent). A parent rule Required with an empty allowed list refuses every parent. Optional with an empty list allows any (no seeded row is Optional). The same-office flag compares the parent's office id with the right's.
4. **A right that names no filing type is admitted** (nothing to classify; the create forms require one, task 042). A key change cannot clear one. Owner option: refuse a create with no filing type once the wizards always send one. K-class: it is a hole only for a generic create that omits the filing type, and the right then has no route, so the engine reads nothing from it.
5. **A right that names no office** with a filing type is refused (`ip_filingtype_office_invalid`): the filing type is valid only at an office.
6. **Fail closed** (ADR-002): no reader, a row with no columns, a filing type with no known treaty group or parent rule, a stage with no lifecycle, or a fact code with no column (`FactColumns`) is `ip_check_failed` (500, undecided). A missing record is the uniform 404. A country row that is not an IP office (no ST.3 code or no office kind) is not unreadable: no filing type is valid at it, so a right naming it is a 400 `ip_filingtype_office_invalid` (adversarial review finding, fixed).
7. **Links on a create**: links are rows of another table, so the create path's row carries none. A right whose filing type requires a link (`WO-TM-IR`, `XX-TM-TRANS`, ...) is created Planned and linked after; the move to Pending is the unchecked step in DEF-5. The wizard preview supplies its planned links to `Evaluate`.
8. **Fact codes** map to right columns in `IpClassificationRules.FactColumns`: `entitySize`, `markForm`, `kindOfMark`, `register`. A test pins the key-field change's context columns to this map.
9. **`FR-12`** (one class / one design per application) is not in this task: it needs the class and design rows (051/052). The seam's description no longer claims it.

## Addendum 2026-12-08 (coordinator): a generic filing type where the office has its own

**Rule** (`IpClassificationRules.GenericShadowed`, step 1b, after "valid at the office" and "IP type"; code `ip_filingtype_generic_shadowed`, 400; added to `IpErrorCodes` on the coordinator's instruction although that file is task 021's): a filing type whose code starts `XX-` is refused at office O when another filing type exists that is not generic, active, not hidden by the firm, valid at O under `IpFilingType.IsValidAt` (the same office-validity function as step 1), and has the same IP type, route and filing kind as the generic row and the same subtype (an empty subtype on the generic row matches any). The message names the office's own code or codes (sorted, "use A or B"). No code is named in the rule: it is data-driven.

- **Why**: the rules engine matches office-specific codes. A US right saved as `XX-PAT-NP` instead of `US-PAT-NS` gets no engine deadlines (no maintenance fees) and nothing reports it. Decided in the main session 2026-12-08, following the fail-closed FR-08 rule.
- **Read**: one extra list read per right whose filing type is generic, none otherwise. `IpFilingTypeReader.CallerSiblings(user)` asks the filing-type table for rows with the generic row's IP type, route and kind and a code that does not start `XX-` (`$filter=sprk_iptype eq .. and sprk_route eq .. and sprk_filingkind eq .. and not startswith(sprk_code,'XX-')`); activity, hiddenness, subtype and office are decided in memory. The `RecordLookup` reader reads one row by id, so the list read is a second delegate on the row: `IpRuleRow.FilingTypeSiblings` (an `init` property like `LinkTypeCodes`), set from `PreWriteRow.Caller` by `IpRuleRow.Rule` on the create path and from the caller by `IpKeyFieldChange`. `IpFilingType` gained `Route`, `FilingKind`, `Subtype`, `IsActive` (`statecode` 0; absent = active) and `IsHidden` as trailing optional members, parsed from the columns the filing type is now read with.
- **Fail closed**: no list reader, a failed or malformed list answer, a live sibling row the rules cannot parse (a hidden or inactive one is skipped first), or a generic filing type with no route or filing kind, is `ip_check_failed` (500, undecided), never admitted. The pure core (`Evaluate` with `Input.FilingTypes`) treats "no filing types supplied" for a generic type the same way, so the wizard preview (036) must pass the filing types it holds.
- **Runs on** create and on the typed key-field change (same `CheckAsync`). It does not run on the other update paths (DEF-5 still covers those).
- **Seed check**: over the 47 seeded filing types and 17 offices the rule refuses exactly four combinations, all at US: `XX-PAT-APP` (US-PAT-UTIL), `XX-PAT-NP` (US-PAT-NS), `XX-TM-APP` (US-TM-APP), `XX-DES-APP` (US-DES-APP). `XX-DES-HD`, `XX-TM-TRANS` and `XX-TM-MD` at US, and `XX-PAT-NP` at CN, are not refused (no office row exists for them). The worked-example fixtures (147 rights) still pass with the list supplied; none uses a generic code at an office with its own.
- **Tests**: the four pairs at US (text and typed readers, write-path core and pure core, replacement named), five must-not-fire cases, own row hidden or inactive (and the two controls), different route, kind or subtype, the generic-with-no-subtype case, fail-closed reads (list fails, no list reader, unparseable live sibling, hidden unparseable sibling skipped, no route), a specific filing type never asks for the list, and the key-field change (refused and names the replacement, hidden or inactive replacement admitted, none admitted, list unreadable 500). `negative-cases.json` gained `neg-generic-shadowed` (XX-PAT-NP at US with a WO PCT parent).
- **Known limit K4**: the list read costs one GET per right with a generic filing type, on every create and key change. Reference rows are the same for every user, so task 037 can cache the list per request with the other reference reads.

## Verification

- **Worked examples**: every right in the eight rights fixtures (147) is admitted by `Evaluate`. The escalation trigger did not fire. Offices the seed lacks (the 12 PCT scale offices, the fixture test offices) are built in the test as National offices with the PCT flag or the fixture's own flags (the open issue from task 016 notes).
- **Negative cases fixture**: the seven FR-08 cases and the Planned positive control give their expected codes (`negative-cases.json` needed no change: its codes were final in 021).
- **Test scope justification** (acceptance criterion 9): one positive and the named negatives per rule, plus the three office-set shapes the seed uses (list, group, any national), the same-office parent rule, and the fail-closed reads, because each is its own branch of the rule or a security property.
- **Existing tests adjusted** (021's, because a right's classification is now read): `IpKeyFieldChangeTests` (filing type, office, stage and links rows), `RecordCreationServiceIpRightSeamTests` (the filing type and office rows), `IpWritePathFoundationTests` (the classification is no longer a seam; a key change cannot clear the filing type).

## Results (2026-12-08, after the review fixes)

- **Build**: Sprk.Bff.Api and the test project build clean.
- **Tests**: 2817 passed, 0 failed, in the targeted run (Domain.Ip, IpKeyFieldChange, RecordCreationService seam and pipeline tests, SecureChildOwnership, RegardingPair, InvoiceFamily; the last three touch `OwnedChildWrite`). ArchTests: 3085 passed, 1 failed: ISS-039 (`sprk_ipfilingtype_ref` has no SpaarkeMaster entity folder), the known pre-existing failure tracked as DEF-4, not caused by this task. The full solution suite was not run (it did not finish in 70 minutes under machine contention).
- **After the generic-shadow rule (addendum)**: the targeted run (Domain.Ip, IpKeyFieldChange, the two RecordCreation seam classes) 305 passed, 0 failed; the wider RecordCreation, SecureChildOwnership, RegardingPair and InvoiceFamily set 3674 passed, 2 failed, both in `RecordTableRulesTests` and not caused by this task (filed as DEF-6). ArchTests 3085 passed, 1 failed (ISS-039, DEF-4). Publish size not re-measured: the addendum adds no package, endpoint or registration (one static method and one query helper).
- **Publish size**: fresh `origin/master` (d2b48b089e) 42.209 MB, branch 42.128 MB, 186 files each (zip, Optimal). Delta -0.08 MB, within noise (master moved since the branch base). No package added.
- **Review**: code-review and adr-check run as a self-review against ADR-002/010/015/019/038 (no violations); one adversarial-verifier pass (agent), findings: (F1) a country row with no ST.3 code or kind gave a 500 instead of a 400, FIXED (parses as a non-office, 400 `ip_filingtype_office_invalid`, test added); (F1) a parent's key change does not re-check its children, recorded in DEF-5 with the fix (a children read) since the key-field change has no children read today and the parent check on a child is its own create/update path; (F4) required links on a Planned right: the brief says Planned skips links and facts, which is what the code does, so a Planned right with a required link is creatable and the move to Pending is the unchecked step in DEF-5 (surfaced to the lead/owner for task 023); (F4) criterion 10 results recorded here. No open F-class finding in the task's own scope.

## Reuse and placement (CLAUDE.md §10, §11)

- **Placement Justification**: no endpoint, DI registration, package or background work. `IpClassificationRules` fills the seam task 021 registered as a `PreWriteRule`; `IpFilingTypeReader` is a static class in `Services/Ip/`. Hot path: BFF write path (task 021's registry).
- **Existing / Extension / Cost of nothing** for `IpFilingTypeReader`: see its remarks (the existing readers return one text column; tasks 028 and 036 need the same parsed rows; three copies of the office rule otherwise).
- **Performance note**: each reference read through the caller's reader is two GETs (the entity-set lookup, then the row). A create reads the filing type and office (4 GETs), a parent adds 4, a stage 2. NFR-02 (20-member commit in 5 s) may need a per-request cache of reference rows in task 037; reference rows are public to every user, so a cache is safe.

## Known limits

- **K2**: the key-field change's links read is as the caller, so a caller who may not read some links sees fewer and a required-link change is refused (fails closed).
- **K4**: the key change reads the links with one extra GET on every right key change, even when the filing type requires none.

## Open issues

- **DEF-5** (`notes/defer-issues.md`): the parent, stage, facts and links can change after create through generic updates without the classification running. Owner of the next step: task 023 (the stage change) and the owner's decision on the parent.

rework: none task 022
