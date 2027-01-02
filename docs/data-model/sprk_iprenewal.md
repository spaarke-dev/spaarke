# IP Renewal (`sprk_iprenewal`)

> **Last Updated**: 2026-12-22
> **Solution**: SpaarkeMaster (to be created in dev by `scripts/Set-IpRenewalSchema.ps1 -Apply`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 067)
> **Project**: spaarke-ip-module-r1, task 060 (FR-21, D-IP-04). Design: `projects/spaarke-ip-module-r1/design.md` sections 9.1 to 9.4; fact contract `notes/ip-fact-contract-v1.md` sections 2.4, 3.3 and 3.6; R-07 note `notes/r07-renewal-instruction-proposal.md`
> **Source of truth**: live Dataverse metadata (`spaarkedev1`) once applied; `scripts/Set-IpRenewalSchema.ps1 -Verify` checks every column, relationship and key below. Until the owner's go for the dev run the table does not exist in dev.

## Purpose

One row is **one renewal or annuity period of one right that the rules engine has written**. A renewal has money, a decision with an approver, an exchange with an outside payer and a status pipeline of its own; a deadline task has none of these. One table serves every IP type (D-IP-04).

### Only the next period is a row; later periods are projected

This is the rule that shapes the table (FR-21, design 9.3, rules engine 8.8):

- **Only the next period exists as a row.** The rules engine computes the schedule from the right's facts and writes the next period through one BFF operation (fact contract 3.3, W3). Later periods are **projected**: the engine computes them on read, with no row, no task and no placeholder column here.
- A period is **recorded** when its row has a terminal outcome (Paid, Paid by another channel, Abandoned, Not paid). Recording raises the period's completion Action, and that Action starts the next period (fact contract 2.4 and 3.4). The next period is anchored on the asset date (term expiry), not on the completion date.
- Whether a later period will exist, and when it falls due, is the engine's computation. This table therefore has **no column for a later or projected period**, and an instruction about future periods sits on the family and the right (the standing renewal instruction, design 9.4), never on a renewal row.

### No renewal or annuity rules here

The table holds **no renewal or annuity rule**: no term length, fee table, period count, schedule definition or cycle (FR-21). Helios kept annuity rules as columns on each country row; here the schedules are the engine's `CycleSchedule` rules in its own library. `Set-IpRenewalSchema.ps1 -Verify` fails on any rule-, schedule-, annuity- or later-period-named column on `sprk_iprenewal`, `sprk_ipright`, `sprk_ipfamily` and the office table `sprk_countryregion_ref`, and on any table whose name says annuity or renewal rule. Exactly two rule-named columns are allowed and are plain text: `sprk_engineruleref` and `sprk_engineruleversion` (traceability: which engine rule, at which version, produced the period).

Who writes what:

- **The writer (W3).** `IpRenewalPeriodWriter` (task 063), an in-process seam the rules engine's renewal executor calls (no public endpoint; its caller pin is empty until rules task 405). It writes app-only, with no user identity, the row (period, periods covered, basis date and kind, due date, grace end, instruction deadline, original due date, rule stamps, name, family stamp, owner) and the right's `sprk_nextrenewaldate`, in one transaction. It writes no task (the renewal's Tasks are the engine's own CreateTask intents), no money, payer, basis fact or decision. A period paid by another channel is created with outcome Paid by another channel. Onboarding's import writer (task 070) is the only other creator.
- **Users** change only these columns, through the generic update (owner 2026-12-17, question A; `IpRenewalRules.UserEditableColumns`, pinned by `IpRenewalUserEditableColumnsGuardTests`):
  - payer: `sprk_payerkind`, `sprk_payerreference`;
  - money: `sprk_officialfee`, `sprk_servicefee`, `sprk_surcharge`, `sprk_amountbasis`, `transactioncurrencyid`, `sprk_quoteurl`, `sprk_orderurl`;
  - agent confirmation: `sprk_agentconfirmation`, `sprk_agentconfirmedby`, `sprk_agentconfirmedon`;
  - basis facts: `sprk_entitysizeapplied`, `sprk_claimscount`, `sprk_classordesigncount` (inputs to the next engine run; W3 never writes them back).

  Every other column is refused with `ip_renewal_column_not_user_editable`: the right (fixed after create), the design item, the engine-only columns, the decision, outcome, pipeline and paid date (W5, task 064), who decided, the invoice (until a caller-checked path exists: Read and AppendTo on the invoice as the caller, no secure, Restricted or walled invoice), the family stamp, the creator person and the landing columns. A generic create and a generic delete of a renewal are refused (`record_creation.table_unsupported`, `record_delete.changed_only_by_its_writer`).
- Plugins are not used (ADR-002); the editable-column rule is BFF code (`RecordTableRules.RefuseFixedAfterCreateColumns`, asked by every generic BFF update path). A native Dataverse edit by a role holding Write is not checked by the BFF (#4395).

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_iprenewal` / `sprk_iprenewals` |
| Ownership | User-owned; audit enabled |
| Primary name | `sprk_name` (text 400, application-required): the BFF writes a readable title, e.g. "Year 4" |
| Currency | The platform's `transactioncurrencyid` (created with the first money column): one currency per row, shared by the three money columns. The BFF sets it when it writes the row (task 063) |

## Alternate keys

| Key | Columns | Purpose |
|---|---|---|
| `sprk_iprenewal_source` | `sprk_sourcesystem` + `sprk_sourceid` | Onboarding landing contract; not applied while either is null. Created while the table is empty |

`sprk_rightid`, `sprk_designitemid` and `sprk_periodnumber` **must not be members of an alternate key**: the three columns are to be field-secured, and Dataverse does not allow column security on an alternate key column. **One row per period** comes from the row id, computed from the three (`IpRenewalRowId.RowIdOf`) and written with Create; a reader trusts a row's period only through that id. The BFF also allows at most one open period per right and design item (fact contract 3.3, task 063).

The right and the period number are **SystemRequired**. The design item is optional (a right that renews as a whole has none).

The retired key `sprk_iprenewal_rightperiod` must be absent from every environment. Where an environment has it, `Set-IpRenewalSchema.ps1 -RemovePeriodKey` shows the removal (dry run) and `-RemovePeriodKey -Apply` performs it; a managed customer environment removes it through a solution upgrade. `-Verify` fails while it exists.

## Columns

Display names are the form labels. "Written by" is who sets the column in normal operation; none is enforced here (the form disables the engine and BFF columns, the BFF enforces the rest, task 063).

### What

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Name | `sprk_name` | Text (400), required | Primary name |
| Right | `sprk_rightid` | Lookup to `sprk_ipright`, **SystemRequired** | Delete behaviour Restrict; the right's Related menu shows its renewals |
| Design Item | `sprk_designitemid` | Lookup to `sprk_ipdesignitem` | Optional; per-design renewals. A citation, not a parent. Restrict |
| Classes Renewed | `sprk_classesrenewed` | Text (200) | Trademarks: the class numbers covered, as a text list. Empty = all classes |
| Period Number | `sprk_periodnumber` | Whole number 1 to 200, **SystemRequired** | Annuity year or renewal term number. Engine |
| Basis Date | `sprk_basisdate` | Date only | The date the period is counted from. Engine |
| Basis Kind | `sprk_basiskind` | Choice (5, local) | Filing date, Grant date, Registration date, International registration date, Term expiry (the anchor of the next term; fact contract 3.3 `basisDateKind`). Engine |

### When

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Due Date | `sprk_duedate` | Date only | Empty while the period is due with the grant fee. Engine |
| Grace Period End | `sprk_graceperiodend` | Date only | Engine |
| Instruction Deadline | `sprk_instructiondeadline` | Date only | The date the client must decide by, before the payer's cut-off. Engine |
| Original Due Date | `sprk_originalduedate` | Date only | R-07: the due date before any recalculation. Engine |
| Manually Pinned | `sprk_manuallypinned` | Yes/No | R-07: a user-fixed date the engine does not move |
| Due With Grant Fee | `sprk_duewithgrantfee` | Yes/No | R-07: no calendar date; the engine anchors the period on the grant-fee Action |
| Periods Covered | `sprk_periodscovered` | Whole number 1 to 200 | R-07: how many periods one payment covers |

### Decision and outcome

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Decision | `sprk_decision` | Choice (4, local), default Undecided | Undecided, Pay, Abandon, Hold. Recorded through W5 |
| Decision Actor | `sprk_decisionactor` | Choice (2, local) | User, **Standing instruction** (design 9.4: actor = the instruction when it decided) |
| Decided By | `sprk_decidedbyid` | Lookup to `systemuser` | Who made the last recorded decision or outcome (below). Empty when the standing instruction decided. RemoveLink |
| Decided On | `sprk_decidedon` | Date and time | When, with Decided By. Written only by W5; W3's create leaves both empty |
| Decision Reason | `sprk_decisionreason` | Multiline text (2,000) | Required for an abandon (BFF); the Decision Record holds the entry |
| Outcome | `sprk_outcome` | Choice (7, local) | R-07: Paid, Paid by another channel, Not payable, Abandoned, Cancelled, On hold, Not paid (100000006: the period's last payable day passed without a payment, and the right lapsed by it). A period is recorded when it is Paid, Paid by another channel, Abandoned or Not paid. Nothing writes Not paid yet, and no person can choose it |

**Decided By and Decided On belong to the last W5 write**, not to the column Decision. When a person closes a period on which Pay or Hold was recorded, the pair names that person and time, and the decision stays as it was. A screen or list that shows who decided Pay reads the Decision Record.

**What a person's own record writes (W5, `IpRenewalDecisionWriter`).** Each entry takes the row version the person saw, writes under the right's lease with one version-conditional update, and answers `ip_renewal.changed` when the row moved.

| Entry | When | Columns written |
|---|---|---|
| A person closes the period (Paid by another channel or Not payable) | The outcome is empty or On hold, the current decision is not Abandon, the pipeline is not Lapsed, the right is active and not closed, and no reinstatement leaves the period behind | Outcome, Decided By, Decided On; Pipeline is cleared. Decision, actor, reason and Paid On stay |
| The true outcome of a period stated as closed by mistake (Paid, Paid by another channel, Not payable) | A trusted statement for exactly this row is in force | Outcome, Decided By, Decided On (also when the outcome stays the same); Paid On for Paid, cleared otherwise; Pipeline is Paid awaiting receipt for Paid, cleared otherwise |
| The true outcome Abandoned | As above, and the right or design item has no later period, a block counted to its last period | All eight columns, as a person's Abandon does; Paid On is cleared |

The record of a person's close and a statement "closed by mistake" name when the row was created (`createdon`, UTC, to the whole second), as a fact and in their key, because a row's id is computed and a row that is deleted and created again has the same one. A close of the new row, or a statement about it, is therefore another record. W5 refuses a close of the earlier row, and a true outcome whose statement is about the earlier row, for good (`ip_renewal.record_of_earlier_row`).

A trusted statement "closed by mistake" is in force while the row it is about (the same id and the same `createdon`) holds the Outcome and the Decided On that the statement names. Until then only its true outcome writes the row: a later Decided On is what ends the statement. A row created again under the same id starts without it, whether it is created open or already closed. The reason and the reference of a close or a true outcome are in the Decision Record; only Abandoned also writes Decision Reason.

### Agent confirmation and payer

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Agent Confirmation | `sprk_agentconfirmation` | Text (200) | R-07: the agent's confirmation value, separate from the client's instruction |
| Agent Confirmed By | `sprk_agentconfirmedby` | Text (100) | R-07: the person at the agent, as the agent gave it |
| Agent Confirmed On | `sprk_agentconfirmedon` | Date only | R-07 |
| Payer Kind | `sprk_payerkind` | Choice (3, local) | Provider, Agent, In-house |
| Payer Reference | `sprk_payerreference` | Text (100) | The payer's reference |
| Paid On | `sprk_paidon` | Date only | The paid date. Not listed in design 9.2; added because fact contract 1.3.0 reads `renewal.lastPaidOn` and the completion Action's base date is the paid date |

### Money

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Official Fee | `sprk_officialfee` | Money (0 to 1,000,000,000, 2 decimals) | Platform base-currency columns are created with it |
| Service Fee | `sprk_servicefee` | Money | The agent or provider service fee |
| Surcharge | `sprk_surcharge` | Money | Late-payment surcharge |
| Amount Basis | `sprk_amountbasis` | Choice (2, local) | Estimate, Actual |
| Quote Link / Order Link | `sprk_quoteurl`, `sprk_orderurl` | Text (500, URL format) | Links to the payer's quote and order. Plain links, not lookups: no quote or order table exists |
| Invoice | `sprk_invoiceid` | Lookup to `sprk_invoice` | Optional. Owner decision 2026-12-11: the payer's invoice is a real lookup, N:1 (many renewals may share one invoice, such as a provider's bulk annuity invoice). A **citation**, not a parent: the right is the parent; the invoice never files, stamps or owns the renewal (`RecordOwnershipResolver.CitationLookups`). RemoveLink: deleting an invoice clears the link and never deletes or blocks a renewal. Replaces a URL text column that was never created |

### Pipeline, basis facts, engine reference

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Pipeline | `sprk_pipeline` | Choice (9, local) | Unprocessed, Reminder sent, Instructed to pay, Instructed to abandon, Paid awaiting receipt, Receipt received, Closed, Abandoned, Lapsed |
| Entity Size Applied | `sprk_entitysizeapplied` | Choice (3, local) | Large, Small, Micro: the same set as `sprk_ipright.sprk_entitysize` |
| Claims Counted | `sprk_claimscount` | Whole number 0 to 100,000 | Number only; claim text is never stored |
| Classes or Designs Counted | `sprk_classordesigncount` | Whole number 0 to 1,000 | |
| Engine Rule Reference | `sprk_engineruleref` | Text (100) | Traceability: the key of the engine schedule rule that produced the period. A reference, not rule content |
| Engine Rule Version | `sprk_engineruleversion` | Text (50) | Traceability: the rule's version when the period was written |
| Office Time Zone | `sprk_officetimezone` | Text (64) | Task 064h: the IANA time zone id of the office calendar the rules engine planned the period on, from the engine's trusted release data. Written only by W3; read by W5 for the office-local lapse date. Empty when the release has no calendar for the office (W5 then never closes a decision on the lapse date). Writer-only and mapping-protected in the BFF registry; field security pending (DEF-40) |

### Access and landing

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Created By (Person) | `sprk_createdbyperson` | Lookup to `systemuser` | The PERSON a renewal row was created for (task 063; the standard creator-person column, task 146 c1-r1). Stamped by the BFF only and field-secured by `scripts/Set-ChildRecordCreatorPersonSchema.ps1`; empty for a period the rules engine wrote (nobody asked). Provenance only: never read for access. RemoveLink, hidden |
| Regarding IP Family | `sprk_regardingipfamily` | Lookup to `sprk_ipfamily` | The family core-ancestor stamp (ADR-034), equal to the family of the row's right. Written by the BFF: W3 at create, then `CoreAncestorRestamper` (after the create and when the right is re-filed) and `CoreAncestorStampReconciliationJob` (`CoreAncestorTaxonomy.StampSourceColumns`). Restrict |
| Source System | `sprk_sourcesystem` | Text (50) | Landing contract. Null for records created in Spaarke |
| Source Id | `sprk_sourceid` | Text (100) | Landing contract, URL-safe |
| Source ETag | `sprk_sourceetag` | Text (100) | Landing contract |
| Source As Of | `sprk_sourceasof` | Date and time | Landing contract |
| Import Batch | `sprk_importbatchid` | Lookup to `sprk_importbatch` | Landing contract. Added because onboarding's table exists in dev. Delete behaviour Restrict, so an import batch that has rows cannot be deleted (`projects/spaarke-ip-module-r1/notes/import-batch-restrict.md`); hidden from the batch's Related menu |

The four landing columns are optional; the BFF write path never requires them, and a user request never sets them (writer-only and mapping-protected in the create registry since task 063b; `IpLandingColumnGuardTests`). The choices are local to each column. The table has **no IP type, lifecycle or ST.27 column**, so it holds no copy of the `sprk_iptype`, `sprk_iplifecycle`, `sprk_ipst27state` or `sprk_ipst27stage` value sets (task 010).

## Relationships

| Relationship | From | To | Delete | Related menu on target |
|---|---|---|---|---|
| `sprk_ipright_iprenewal_right` | `sprk_iprenewal.sprk_rightid` | `sprk_ipright` | Restrict | Shown (collection name) |
| `sprk_ipdesignitem_iprenewal_designitem` | `sprk_iprenewal.sprk_designitemid` | `sprk_ipdesignitem` | Restrict | Hidden |
| `sprk_ipfamily_iprenewal_regardingipfamily` | `sprk_iprenewal.sprk_regardingipfamily` | `sprk_ipfamily` | Restrict | Hidden |
| `sprk_invoice_iprenewal_invoice` | `sprk_iprenewal.sprk_invoiceid` | `sprk_invoice` | RemoveLink | Hidden |
| `sprk_systemuser_iprenewal_decidedby` | `sprk_iprenewal.sprk_decidedbyid` | `systemuser` | RemoveLink | Hidden |
| `sprk_importbatch_sprk_iprenewal_importbatchid` | `sprk_iprenewal.sprk_importbatchid` | `sprk_importbatch` | Restrict | Hidden |

None is hierarchical. A right or design item with renewal rows cannot be deleted (Restrict): rights are closed, not deleted, and a wizard rollback deletes the right's renewal rows first.

## Access

The renewal row is a child of the right and reaches the family through the stamp `sprk_regardingipfamily`, like the class and design item rows (design 10.2, ADR-034). It is registered in the secure lists in the same change set as the table (uac-r2 condition 3a): `SecureChildLineage.Children` (lookups `sprk_rightid` and `sprk_regardingipfamily`, never externally visible; `sprk_designitemid`, `sprk_decidedbyid` and `sprk_invoiceid` are citations or a user and are left out), `RecordOwnershipResolver.CitationLookups` (`sprk_iprenewal.sprk_invoiceid`, task 060b), `config/secure-record-owner-role.json`, the owner-assignment census and the edge registry. See `projects/spaarke-ip-module-r1/notes/task-060-notes.md`. The IP User and IP Administrator roles hold their privileges on the table through `scripts/Set-IpPartySchema.ps1 -ApplyRoles` (task 014): Read, Write, Append and AppendTo at Deep, and **no Create and no Delete** (task 063, uac-r2 condition 2, owner's OK 2026-12-17). Renewal rows come only from the BFF's app-only writers (the rules engine's renewal writer and onboarding's import writer); the script lists the table in `$EngineCreatedTables`, and `IpRoleSecureRecordDepthGuardTests` fails the build if either role file or the script grants Create or Delete on it. **Open (task 063, K2):** the SpaarkeMaster role XML carries no `sprk_iprenewal` privilege yet, and no provisioning script runs `-ApplyRoles`, so on a stamped environment the IP roles cannot read renewals until a SpaarkeMaster release exports Read, Write, Append and AppendTo at Deep (expectations file `spaarkemaster-1.6.0.0.json` already lists Create and Delete as absent).

A renewal has **no `sprk_accesspermission`** (uac-r2 ruling 2026-12-17 (1)): its Secure or Restricted state is its right's, through the family stamp and the lineage edge. The fact document reads renewal rows only for a right the caller may read (`IpFactSource`, app-only rows after the caller's check; `IpRenewalReadAccessTests`). Renewal facts follow the caller's rights on the renewal rows, and so do the renewal routes: Read on the rows, and Write on the row that a route changes; without them the answer is the 404 of a right that is not found.

## Behaviour owned elsewhere

- The renewal period writer (W3), the editable-column rule, the one-open-period invariant and the family stamp: BFF (task 063, ADR-002). The currency is set by whoever first writes money (the user update).
- The decision, outcome and pipeline write (W5), pay/abandon, provider scope: BFF (task 064).
- The form, the Renewals subgrid on the right form and the renewal views: `scripts/Deploy-IpMatterManagementUi.ps1`.
- Source sync of the unpacked solution: task 067.

## Related

- [`sprk_ipright.md`](sprk_ipright.md) (next renewal date, standing renewal instruction), [`sprk_ipfamily.md`](sprk_ipfamily.md), [`sprk_ipdesignitem.md`](sprk_ipdesignitem.md), [`sprk_iptrademarkclass.md`](sprk_iptrademarkclass.md)
- Spec: FR-21, FR-22. Reuse scan: `notes/reuse-scan.md` (design 9.1: `sprk_event` holds the deadline tasks, not money, decision or pipeline)
