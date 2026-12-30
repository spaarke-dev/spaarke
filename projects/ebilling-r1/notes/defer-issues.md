# Defer / Issue Tracking — ebilling-r1

> **Source of truth** for deferred work + newly-discovered issues in this project.
> Each entry has a paired GitHub Issue. See `/project-defer-issue-tracking` skill for the protocol.
>
> **Rollup view**: `gh issue list --label ebilling-r1` (visible to whole team via portfolio board)
> **CLAUDE.md §11 rule**: every entry MUST name a concrete behavior or contract that fails without it.

---

## Open (in priority order)

### ISS-021 — A deactivated Procedure (statecode 1, Status Active) still applies and can still be assigned

| Field | Value |
|---|---|
| **Status** | In progress: resolver fix PR https://github.com/spaarke-dev/spaarke/pull/2798 (ontology-r1 reviewed, auto-merge on). Version reads are known limits. The 089 assign refusal was decided by the owner as EB-D-232 and is being built. |
| **Urgency** | next-round |
| **Filed** | 2026-11-13 |
| **Source** | 084d-5a adversarial review (Opus), pre-existing finding, CONFIRMED |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2797 |

**Description**

A Procedure that is deactivated in Dataverse (`statecode` 1) but still has Status Active is applied by the resolver and accepted by 089's assign write, because neither reads `statecode`. An admin who deactivates a Procedure expects it to stop applying. Instead it keeps judging invoices and can still be assigned. The 084d-5a assignable list reads only `statecode` 0, so the list and the write disagree, though only by the list offering less.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Signals/Billing/ProcedureResolver.cs` ~1033-1041 and ~1062: the Procedure read has no `statecode` filter.
- `src/server/api/Sprk.Bff.Api/Services/Finance/Procedures/ProcedureAssignmentService.cs` ~450 (the row read) and `AssignRefusalOf` ~457-476: no `statecode` check.

**Suggested fix**

The resolver treats `statecode` != 0 as not applicable, through the same path as Retired. The assign write refuses it, which needs the owner's OK, like EB-D-228. Add parity tests for both.

**Estimated effort**: about half a day.
**Blockers**: none.
**Related**: EB-D-228, 084d-5a.

---

### ISS-020 — Invoice family: a filed invoice is never moved; children match their invoice's core record

| Field | Value |
|---|---|
| **Status** | Done. Decided by the owner (EB-D-231, 2026-11-13). Built by field-mapping-r1 as task 045g (#2819, merged to master at b76276a314), with line detach also refused; ebilling-r1 reviewed it (round 4 PASS). The operator note for legacy invoices is in `notes/153-wp6-deploy.md`. |
| **Urgency** | now |
| **Filed** | 2026-11-13 |
| **Source** | Owner question 2 (follow-on from #2772 / ISS-017); owner chose return-and-resubmit |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2794 |

**Description**

A wrongly filed invoice is corrected by returning it to the firm and resubmitting it on the right record; it is never moved (EB-D-231, fits EB-D-148). Two rules follow:

1. Every invoice core-record change after create is refused. Today D-96 refuses it only while a line names another core record, and its message suggests detach, move and re-attach. That path splits the family, because approvals, submissions, corrections and identifiers never move. Every invoice has its submission row. The detach hint is dropped and the message points to return-and-resubmit.
2. The approval, submission, correction and external-identifier rows each name the same core record as their invoice, as lines already must.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Dataverse/InvoiceFamilyCoreRecordGuard.cs`: D-96 ~282-304, `DetachMoveReattachHint` ~518, `CodeOnlyRefusalMessage` ~508.
- The generic update paths that call the guard (field-mapping-r1 045d/e/f).

**Suggested fix**: both rules in the guard, in one change by one owner, with tests over every family table and the generic paths plus must-fire controls. Decide whether detaching a line (clearing its invoice) is now refused too.

**Estimated effort**: about a day.
**Blockers**: none.
**Related**: #2772 (ISS-017), D-96, D-68, EB-D-148, EB-D-231, field-mapping-r1 045e.

---

### ISS-019 — Procedure assign and dry-run routes: one answer for a named firm (NFR-01)

| Field | Value |
|---|---|
| **Status** | Open (known limit K-6 for 084d, accepted by uac-r2 2026-11-13) |
| **Urgency** | next-round |
| **Filed** | 2026-11-13 |
| **Source** | 084d-2a adversarial review; uac-r2 asked for one issue covering both routes |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2782 |

**Description**

The order of checks on a firm named in the request body does not yet give NFR-01's single answer for an unknown id and a denied id. It applies to the assign write route and the 084d dry run alike. uac-r2 rated it low sensitivity. The mechanism is not recorded here; it is in the uac-r2 thread.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Api/Finance/ProcedureAssignmentEndpoints.cs`
- `src/server/api/Sprk.Bff.Api/Services/Finance/Procedures/RecordProcedureReadService.cs` (`DryRunAsync`)

**Suggested fix**: check the named firm as the caller before planning runs, on both routes, with tests on both.

**Estimated effort**: about half a day.
**Blockers**: none; not a blocker for 084d.
**Related**: NFR-01, 084d, uac-r2

---

### ISS-018 — Pending Spend column missing on dev and from SpaarkeMaster; the rollup's Pending Spend PATCH gets 400

| Field | Value |
|---|---|
| **Status** | Done 2026-12-02: SpaarkeMaster 1.3.4.0 published 2026-12-01 from master 30c3880a96 (publish run 46670343203), #2777 closed. Source done 2026-12-01: PR #3499 (merge 666ba9a61e, owner "Yes auto merge") adds both columns to SpaarkeMaster source, together with three more that also existed only on dev (`sprk_invoice.sprk_correctionnote`, `sprk_invoice.sprk_decisionnote`, `sprk_invoicecorrection.sprk_note`), all copied unchanged from a dev export. They ship in SpaarkeMaster 1.3.4.0, which provisioning-r1 is preparing for ACME, so no customer environment runs the scripts. Dev DONE 2026-11-13 (owner OK in session; uac-r2 before and after notices): WhatIf, then apply created 2 and published both tables; read-back Money, precision 2, not secured; a re-run skipped 2. |
| **Urgency** | now |
| **Filed** | 2026-11-13 (reported by ontology-r1 from the dev log) |
| **Source** | Dev log, 2026-11-13 03:27:38Z: `POST /api/finance/matters/{id}/recalculate` → Dataverse 400 `0x80048d19` on the Pending Spend PATCH |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2777 |

**Description**

`sprk_pendingspend` (Money, D-104) is missing on dev on both `sprk_matter` and `sprk_project`; a read-only metadata query on 2026-11-13 returned only `sprk_totalspendtodate`. It is also missing from the SpaarkeMaster source. Task 049 wrote `scripts/ebilling/Deploy-EbillingPendingSpendSchema.ps1` and noted "NOT run against any environment", and no later task picked the script up.

The rollup writes Pending Spend in its own PATCH (ontology-r1 review F1), so Dataverse refuses that PATCH and logs an Error. The counted rollup is still written. Pending Spend never gets a value on any matter or project, here or on a customer stamp.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Finance/FinanceRollupService.cs` (`WriteRollupAsync`, `BuildPendingSpendFields`)
- `scripts/ebilling/Deploy-EbillingPendingSpendSchema.ps1` (run with `-WhatIf` first)

**Suggested fix**

1. Run the script on dev. This needs the owner's OK, and uac-r2 is told before and after.
2. Add both columns to the SpaarkeMaster source in the next solution version.
3. Put the script on task 112's dev apply list.

**Estimated effort**: about 1 hour, plus a solution version.
**Blockers**: the owner's OK for the live schema write.
**Related**: D-104, task 049, task 165b-4, task 112, SpaarkeMaster 1.3.1.0

---

### ISS-017 — Invoice-family rows: a regarding pair that disagrees with the core lookup

| Field | Value |
|---|---|
| **Status** | Decided: option (a), refuse (owner, 2026-11-13, given in field-mapping-r1's session, recorded there and on #2772). Built by field-mapping task 045e after 045d; ebilling-r1 reviews the diff before merge. |
| **Urgency** | next-round |
| **Filed** | 2026-11-13 (by field-mapping-r1 as DI-029, during the 045d review) |
| **Source** | field-mapping-server-write-path-r1 task 045d adversarial review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2772 |

**Description**

On invoice-family tables, a write that changes only the regarding pair can leave the core lookup unchanged. The row then names one core record while its derived fields describe another. On an external identifier, the D-68 key moves with it. Filing follows the typed core lookup, so this is a consistency defect, not an access one. Rule options:
- (a) refuse a pair that disagrees with the stored or written core lookup (ebilling-r1's preferred option);
- (b) re-derive the derived fields from the core lookup on any write.

It touches field-mapping's FR-23, so the owner decides, and field-mapping-r1 confirms in its own session before acting.

**Entry-points**: the invoice-family core-record guard (`InvoiceFamilyCoreRecordGuard.cs`) and field-mapping's pair-derivation rule (045b rule 3).

**Estimated effort**: small, once decided.
**Blockers**: none (decided). field-mapping 045e runs after 045d merges.
**Related**: D-68, D-96; field-mapping 045d (the neighbouring gap was closed there by widening the guard to all six family tables).

---

### DEF-067 — Invoice submission: other file types, supporting files, several invoices (owner E2E feedback)

| Field | Value |
|---|---|
| **Status** | Open (scope and design not decided) |
| **Urgency** | next-round |
| **Filed** | 2026-11-13 (issue filed by spa-r4 on 2026-11-12, owner's split) |
| **Source** | Owner's E2E on dev (spa-r4). The invoice flow passed: Submit invoice from a project created a linked invoice with amount and date extracted. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2770 |

**Description**

The owner's feedback assigns three items to ebilling-r1:
1. Invoice files other than PDF, for example Excel or other data files.
2. A "Submit other files" section, for supporting files that are not treated as the invoice.
3. Several invoices in one submission.

Today submission takes one PDF as the invoice, so a firm that bills in a spreadsheet, or needs to attach backup, cannot do it in one step. R4 separately builds, under our review:
- (a) Submit invoice as a modal over the record modal;
- (b) a locked record when launched from a record;
- (c) Submit invoice in the Invoices grid toolbar.

For (a) and (b), our submission wizard must be hostable in a SprkModal and accept a locked record. spa-r4 will send the proposed contract before writing code.

**Entry-points**

- The submission operation (FR-17, FR-20): the 044 path and the SPA submit wizard.
- Extraction expects a PDF (Content Understanding analyzer `sprk_invoice_vN`).

**Suggested fix**: none yet. Item 1 needs a design decision: extraction for non-PDF files, or a structured import such as LEDES, which is out of scope for R1. Items 2 and 3 fit the Stored Files model (EB-D-148).

**Estimated effort**: unknown; needs a design pass.
**Blockers**: none.
**Related**: #2770; R4's post-E2E rework task.

---

### DEF-066 — Readers field-security profile is not guaranteed on business units created after provisioning

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-11-09 |
| **Source** | unified-access-control-r2 review of the task 166 dev apply |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2651 |

**Description**: EB-D-200 (task 166) field-secures seven `sprk_invoice` columns. Users read them through the "Spaarke BFF-Managed Field Readers" profile on each business unit's default team. That is checked only when the 166 script ((p8), `-Verify`) or the provisioning stamp check runs. A business unit created later (a Customer business unit, #2270/#2278, or one an administrator adds) gets a default team without the profile, so its users see blank totals and a blank firm.

**Fix direction**: a read-only check that every business unit's default team holds the Readers profile, runnable nightly or by an administrator, plus a step in the business-unit create path that assigns it. Coordinate with customer-provisioning-orchestration-r1 and unified-access-control-r2.

**Entry-points**: `scripts/ebilling/Set-EbillingInvoiceMoneyFieldSecurity.ps1` ((p8), `-Verify`); `src/dataverse/solutions/SpaarkeMaster/Other/FieldSecurityProfiles.xml`; `projects/ebilling-r1/notes/166-invoice-field-security.md`.

**Estimated effort**: 0.5–1 day. **Related**: #2270, #2278, EB-D-200, task 166.

---

### DEF-065 — Billing fact loader: an unknown secure-root answer must fail closed

| Field | Value |
|---|---|
| **Status** | Open (after the 130 batch) |
| **Urgency** | next-round |
| **Filed** | 2026-11-09 (filed by unified-access-control-r2; ebilling-r1 owns the file, task 072) |
| **Source** | unified-access-control-r2 review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2644 |

**Description**: `BillingFactLoader.SecureRootsAsync` (~:723) treats one inconclusive answer from the secure-owner lookup as a definite one. Only a misconfigured environment can produce that answer. The fix makes an inconclusive answer fail closed, so prior-invoice detail is never used when it cannot be decided.

**Fix direction**: use the tri-state check that the 198 branch adds (`SecureChildShareSynchronizer.IsSecureOwnerTeamAsync`: true / false / unknown) once it is on our base. Treat unknown as secure. Add a must-fire test for the unknown answer and a must-not-fire test for a decided non-secure answer.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Signals/Billing/BillingFactLoader.cs` (~:723); issue #2644.

**Estimated effort**: 2-4 hours, after the 198 branch is merged into ours.
**Blockers**: the 198 branch's tri-state helper reaching master. Do not add a local copy (reuse, do not fork); if 198 slips badly, unified-access-control-r2 splits that method out to master first. Scope: only the `BillingFactLoader` half of #2644; the `SignalSuppressionService` half stays open for spaarke-ontology-platform-r1.
**Related**: task 072, D-112.

---

### DEF-064 — Guard that every BFF writer of an invoice's core-record lookups calls InvoiceFamilyCoreRecordGuard

| Field | Value |
|---|---|
| **Status** | Done (master PR #3174, fbde7ef9a1, 2026-11-25 23:06Z; #2643 closed). Was: fixed on work (merged 2d8aa1d59b from task/ebilling-def064 cde47c85a9; review + 2 fix rounds + re-check).  Enforced by: `InvoiceFamilyCoreLookupWriterGuardTests` |
| **Urgency** | next-round |
| **Filed** | 2026-11-09 |
| **Source** | ebilling-r1 task 130b fix round 4, review question Q1 (uac-r2 ruling (ii)) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2643 |

**Description**: an invoice-family row names exactly one core record (matter, project or work assignment). `InvoiceFamilyCoreRecordGuard.Check` enforces that, and today every known BFF write path calls it (submission persist and service, `OwnedChildWrite`, and the three generic update paths), each pinned by tests. Nothing pins the completeness of that set: a new BFF code path that writes those lookups without asking the guard would compile and pass every test. Readers such as the firm-outcome filter rely on "exactly one", so a second core set by such a path would change what they admit.

**Fix direction**: an ArchTest (IL scan, as `FirmFindingsProjectionCallerBoundaryGuardTests` does) that every BFF type writing `sprk_matter` / `sprk_project` / `sprk_regardingworkassignment` on an invoice-family table either calls `InvoiceFamilyCoreRecordGuard` or is on a reviewed allow-list with a one-line reason; must-fire and must-not-fire controls. Writes made outside the BFF stay a documented known limit.

**Entry-points**: `src/server/api/Sprk.Bff.Api/**/InvoiceFamilyCoreRecordGuard.cs` (`Check`, :658-724); its callers (grep `InvoiceFamilyCoreRecordGuard.Check`); `tests/Spaarke.ArchTests/FirmFindingsProjectionCallerBoundaryGuardTests.cs` (pattern).

**Estimated effort**: 0.5 day.
**Blockers**: none.
**Related**: task 130b, D-28, unified-access-control-r2 review.

---

### DEF-063 — Import-SolutionScoped.ps1 reports failure for a successful import of a solution with nothing to publish

| Field | Value |
|---|---|
| **Status** | Done (master PR #3155, 6a968b2a00, 2026-11-25; issue closed). Was: fixed on work (merged 2026-11-25 from task/ebilling-def063 32a5f8a388: -AllowNothingToPublish on the import paths; exit 0 'Nothing to publish; import complete'; app-settings-only plans still throw; Pester 96/0). |
| **Urgency** | someday |
| **Filed** | 2026-11-09 |
| **Source** | ebilling-r1 DEF-059 dev apply (a role-only solution import) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2642 |

**Description**: `scripts/Import-SolutionScoped.ps1` imports the zip, then builds a publish request from the solution's components. A solution whose components need no publish (for example one that carries only a security role) imports successfully, and then the publish step throws "Nothing to publish: refusing to build an empty ParameterXml" and the script exits 1. Refusing the empty publish is correct (it must never widen into a publish-all), but an operator, or a pipeline that checks the exit code, reads a successful import as a failure and may retry or roll back.

**Fix direction**: when the plan has no publishable components, skip the publish step with an explicit "nothing to publish; import complete" line and exit 0. Keep the throw inside the ParameterXml builders so no caller can build an empty publish. Add a Pester case for a role-only solution.

**Entry-points**: `scripts/Import-SolutionScoped.ps1`; `scripts/lib/Publish-SolutionComponents.ps1:149` and `:699`.

**Estimated effort**: 1-2 hours.
**Blockers**: none.
**Related**: DEF-059.

---

### DEF-062 — Dormant spend snapshot job sums billing events without the approve-record rule

| Field | Value |
|---|---|
| **Status** | Done: PR #3848 (task 197) merged 83275cbe7e on 2026-12-07; issue closed |
| **Urgency** | someday |
| **Filed** | 2026-11-08 |
| **Source** | ebilling-r1 task 165b-4 adversarial review, finding 11 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2641 |

**Description**: from 165b-4 on, counted spend comes only from invoices with the writer's approve Decision Record under the invoice's own key (`InvoiceApproveRecord`). `SpendSnapshotService` still sums billing events with no such rule. It is dormant today: nothing enqueues `SpendSnapshotGeneration`. If anything starts enqueuing it, its figures would differ from the rollup, the evaluator and the financial tool, and would count spend that approval never recorded.

**Fix direction**: either retire `SpendSnapshotService` and its job type, or route it through the shared counted reader (`FinanceBaseValues.ReadCountedInvoicesAsync`) and add it to the spend-reader ArchTest guard.

**Entry-points**: `SpendSnapshotService` (grep `SpendSnapshotGeneration`); `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceApproveRecord.cs`; `projects/ebilling-r1/notes/165b-integrity-checks.md` §8.7.

**Estimated effort**: 2-4 hours.
**Blockers**: none.
**Related**: task 165b-4, EB-D-208.

---

### DEF-061 — Record when a Procedure version was published (server-written publish stamp)

| Field | Value |
|---|---|
| **Status** | Done: merged into work `0775d2a443` (branch head `340b6c53ad`, ontology-r1 approved). Applied on dev 2026-11-10: column created; `-Backfill` read 0 rows; `-Verify` PASS. The new BFF reaches dev with the next batch deploy. |
| **Urgency** | next-round |
| **Filed** | 2026-11-08 |
| **Source** | ebilling-r1 task 085 pass 2, ontology-r1 ruling (c) on D-203 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2640 |

**Description**: whether a Retired `sprk_procedureversion` ever opened a window (D-203 (5a)/(9)) is inferred from a Published policy version under it. A version that governed only rate cards, was in force, and was then retired without a successor reads as never opened. Work in its dates is then "not applicable" instead of a gap, so its rates are not checked there, and it does not lock the Procedure's scope. Task 085 tried a Published rate card as the evidence, but a card can be Published while its version is still a Draft, so ontology-r1 ruled the card evidence out.

**Fix direction**: `ProcedureService.PublishVersionAsync` stamps a new `sprk_publishedon` (date and time) on the version when it publishes. "Opened a window" becomes `From` not null AND the stamp not null. Backfill Active and Superseded versions; leave Retired versions on the policy-version evidence. This is a schema change on `sprk_procedureversion`, so it needs the owner's approval. Get ontology-r1's review for the resolver change.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Signals/Billing/ProcedureResolver.cs` (`ProcedureVersionRow.OpenedAWindow`); `ProcedureService.PublishVersionAsync` and `ScopeLockedAsync`; `projects/ebilling-r1/notes/085-ratecard-procedure-version.md`.

**Estimated effort**: 1 day plus the schema apply.
**Blockers**: the owner's approval of the schema change.
**Related**: task 085, D-203, 165b (server-written sources).

---

### DEF-060 — No writer populates the Signal firm reason shown to partners

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-11-08 |
| **Source** | ebilling-r1 task 130 prep (firm findings projection) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2637 |

**Description**: task 026 created `sprk_signal.sprk_firmreason`: Memo 2000, field-secured, with a writer profile whose only member is the ontology writer identity. Nothing in `src` writes it. Task 130's firm findings projection reads it, as the BFF identity, to tell partners why a finding applies to their invoice. Until a writer exists, every finding a partner sees carries no firm-facing reason, only the rule name, plus the clause quote when the rule set is visible to firms. Task 130 shows the reason when present and omits it when null; it never substitutes other text.

**Fix direction**: decide the source of the text, for example the rule's firm-facing description resolved when the Signal is created. Then set `sprk_firmreason` in the Signal writer path that the ontology writer runs, with ontology-r1 review because it owns the Signal writer.

**Entry-points**: `projects/ebilling-r1/notes/026-signal-dr-line-subject.md`; `projects/ebilling-r1/tasks/130-firm-findings-projection.poml` (~:62); `src/server/api/Sprk.Bff.Api/Services/Signals/` (Signal creation through `OntologyWriterDataverseClient`).

**Estimated effort**: 0.5-1 day, plus a decision on the text source.
**Blockers**: the decision on the text source.
**Related**: task 026 (D-95(2)), task 130.

---

### DEF-059 — Environment setup grants the BFF identity Decision Record read through a SpaarkeMaster role

| Field | Value |
|---|---|
| **Status** | Done (2026-11-09) |
| **Urgency** | next-round |
| **Filed** | 2026-11-08 |
| **Source** | ebilling-r1 task 165b-4 design note §7.8 / §7.12 (uac-r2 answer 4) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2635 |

**Description**: from 165b-4, counted spend reads `sprk_decisionrecord` (the writer-created approve record) as the BFF application identity. No SpaarkeMaster role assigned to that identity at environment setup grants that read today. The read works only through whatever other role the identity holds in a given environment. If that role is removed or absent, the spend evaluator loses the read, and the result is unknown spend, so the evaluator fails closed. 165b-4 adds a live privilege check that fails closed or alerts. The durable fix is least privilege: environment setup assigns the BFF identity Spaarke Ontology Service, or a narrower Decision Record read role.

**Fix direction**: add the role assignment to customer environment provisioning and to the customer deployment guide. Add a provisioning verify step that the BFF identity holds `prvReadsprk_DecisionRecord` through a SpaarkeMaster role. Proposed owner: customer-provisioning-orchestration-r1 (hand-off when they accept). **Owner decision needed (2026-11-08):** uac-r2 wants this grant (least privilege), and ontology-r1 does not. ontology-r1 says the live Global-depth test is enough, and a role assignment needs owner sign-off. 165b-4 ships the live test either way.

**Entry-points**: `src/dataverse/solutions/SpaarkeMaster/**/Roles/Spaarke Ontology Service.xml`; `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md`; the provisioning role-assignment step; `projects/ebilling-r1/notes/165b-integrity-checks.md` §7.8.

**Fails without it**: in an environment where the BFF identity has no broader role, counted spend for every core record is unknown, and spend-based Signals stop evaluating.

**Resolution (2026-11-09, in progress)**: new role `Spaarke Decision Record Reader` with one privilege, `prvReadsprk_DecisionRecord` at Global, in `src/dataverse/solutions/SpaarkeMaster/Roles/Spaarke Decision Record Reader.xml` (pinned by `FeatureRolePrivilegeGuardTests.ExactPrivilegeSets`), assigned to the BFF application users only by `scripts/ebilling/Set-BffDecisionRecordReaderRole.ps1` (`-Verify` exits 1 on drift); the live dev import and assignment follow under the owner's approval.

**Done (2026-11-09)**: owner chose option C (a new role) in the ebilling session; uac-r2 reviewed the source and the script. Merged to `work/ebilling-r1` at `1678e1ae85`. Applied to dev: role-only carrier import through `Import-SolutionScoped.ps1`, added to SpaarkeMaster, carrier solution record deleted; `-Apply` removed the platform-added privileges outside the one declared privilege and assigned the role; `-Verify` exits 0. A smoke read through the dev BFF returned 200. Follow-ons owned elsewhere: customer-environment assignment in provisioning (customer-provisioning-orchestration-r1 accepted it; deployment guide §7.7 covers it until then). Still open, not part of this fix: retiring the BFF identity's broader roles, which needs least-privilege grants for its other app-only writes first (tracked with the unified-access-control-r2 work).

---

### DEF-058 — Only the billing recorder writes billing action codes to the Decision Record

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-11-08 |
| **Source** | ebilling-r1 task 165b-3 part B review (uac-r2, option (b)) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2634 |

**Description**: only `BillingDecisionRecorder` should be able to write a Decision Record with a billing action code (`approve-invoice` and the other billing codes in `DecisionActionCatalog`). The writer's other paths (gate decisions, Signals commits) take an action code from their caller and do not refuse billing codes. ebilling's readers do not rely on this: since 165b-3 they match the billing decision key as well as the writer identity. This is defence in depth for any future reader that counts records by action code alone.

**Fix direction**: the writer refuses a billing action code on every path except the billing recorder's, plus an ArchTest that the recorder is the only caller able to write one; test pair: a gate or commit naming `approve-invoice` is refused, the recorder's approve still writes. Owner: spaarke-ontology-platform-r1 (`DecisionRecordWriter`).

**Entry-points**: `Services/Signals/DecisionRecordWriter.cs` (~:1133); `Services/Signals/DecisionActionCatalog.cs` (~:407); `BillingDecisionRecorder`.

**Fails without it**: a reader that counts writer-created billing records by action code alone would count a record written by a non-billing path.

---

### DEF-057 — App-only write refusals on an update say "No owner could be resolved for a new <table>"

| Field | Value |
|---|---|
| **Status** | Done 2026-12-02: #3543 merged as 41ccd8c97d (uac-r2 passed df3b0b0514; owner "Yes, merge"), #2631 closed. Live on dev 2026-12-02 in BFF e95ba7d7a8 (uac-r2 gate passed). Fix: `RecordOwnerUnresolvedException.UpdateNotWritten` gives every RefuseAppOnlyWrite refusal at both update sites the update's own words ("The update was NOT written: {reason} ({code})."); codes unchanged. Regression test `tests/integration/regression/Issue2631_UpdateRefusalWordingTests.cs`. |
| **Urgency** | next-round |
| **Filed** | 2026-11-07 |
| **Source** | ebilling-r1 task 165d adversarial review (pre-existing; not introduced by 165d) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2631 |

**Description**: when `RefuseAppOnlyWrite` refuses an UPDATE from the Update Record node or the playbook output mapping, the thrown `RecordOwnerUnresolvedException` message starts "No owner could be resolved for a new {table}, so it was not written". No record is being created, so the prefix misleads. It affects every refusal thrown from those two update sites. The refusal itself is correct.

**Fix direction**: an update-specific message (or exception type) at the two update sites. Owner of `RefuseAppOnlyWrite` / `RecordOwnerUnresolvedException`: unified-access-control-r2.

**Entry-points**: `Services/Dataverse/RecordOwnershipResolver.cs:1619`; `Services/Ai/Nodes/UpdateRecordNodeExecutor.cs` (~:329); the output-mapping update path.

**Fails without it**: a configuration refusal on an update reads as an owner-resolution failure on a create, so whoever reads it looks in the wrong place.

---

### DEF-056 — A line-decision repeat cannot finish its Decision Record once the invoice leaves In Review

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-11-06 |
| **Source** | ebilling-r1 task 164a fix round (adversarial correctness review; pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2614 |

**Description**: a line decision that committed but did not finish its Decision Record (503 `incomplete`, record step) cannot be finished by a repeat once the invoice leaves In Review or while a correction is pending: the status and correction checks refuse the repeat before it recognises its own committed decision. Add line was fixed in 164a by looking up its derived row first; the line row stores no decision id, so the line-decision service cannot tell a repeat from a new decision on a decided line.

**Fix direction** (design choice): a decision marker on the line row in an existing server-written column, or a lookup in the Decision Record store by the decision key, read before the status checks; then always finish the record (the recorder is idempotent).

**Entry-points**: `Services/Finance/InvoiceLineDecisionService.cs` (~:554).

**Fails without it**: the line decision keeps no Decision Record (FR-30, D-75).

---

### DEF-053 — FR-20 held-submission test is not anchored in a field-secured column

| Field | Value |
|---|---|
| **Status** | Resolved 2026-11-07 by task 165a (`1864e1ed69`, merged into work in `79e2bf2178`): approve, the approval state view, reject and return decide the FR-20 hold from server-written sources (`InvoiceBlockedHold`). The pending-spend paths follow the same hold in task 165 item 4 (165b). |
| **Urgency** | next-round (before any release beyond dev) |
| **Filed** | 2026-11-05 |
| **Source** | 114 adversarial review pass 1 (pre-existing; not introduced by 114) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2571 |

**Description**: `HeldSubmissionConditions` decides "held" from `sprk_processingstatus` + `sprk_outcomereasoncode` only. Neither is field-secured. The firm hold and the Procedure hold (114, after its F1 fix) are anchored in the field-secured findings column instead.

**Entry-points**: `Services/Finance/FinanceBaseValues.cs:179` and its approval / counted-spend consumers.

**Fix direction**: anchor the FR-20 release on the findings `override` stamp (as 114 does), or field-secure both columns (live FLS step, owner go).

**Fails without it**: the FR-20 hold can be lifted outside the Override path, with no Decision Record.

---

### DEF-052 — The job's document copy and from-email parts skip the per-file size limit

| Field | Value |
|---|---|
| **Status** | Done (master PR #3155, 6a968b2a00, 2026-11-25; issue closed; BFF part reaches dev with the next dev BFF deploy). Job: over-limit source document is Failed `ebilling.submission.too_large` (permanent, refused before download when `sprk_filesize` is over). From-email: a marked file over the limit is 413 `too_large` at step 1 (`FromEmailMarkRules.Check`), before the `.eml`, its `sprk_document` row or its Communication row is written (the reader check stays as a backstop). Regression: `tests/integration/regression/Ebilling/Issue2553_SubmissionFileSizeLimitTests.cs` |
| **Urgency** | next-round |
| **Filed** | 2026-11-03 |
| **Source** | 118b adversarial review (finding 2, parity) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2553 |

**Description**: `MaxSubmissionFileSizeMb` (default 25 MB, exposed as `MaxFileBytes`) is enforced on uploads (413) and imports. Two copy paths skip it: `SourceDocumentFileRead.ReadAsync` as called by the processing job, which buffers the whole file at about twice its size, and the from-email marked `.eml` parts. The 118b fix applies the limit to supporting documents at intake only.

**Entry-points**: `Services/Finance/Submission/SourceDocumentFileRead.cs`; `InvoiceSubmissionProcessingJobHandler.cs`; the from-email part reader (094).

**Fails without it**: a file far over the limit is held in memory by the API process, which also runs the job processor. Concurrent submissions multiply that, while an upload of the same file is refused.

---

### DEF-051 — Dates read day-for-month at high confidence get past the reliability gate

| Field | Value |
|---|---|
| **Status** | Open, for 162 to decide |
| **Urgency** | before go-live |
| **Filed** | 2026-11-03 |
| **Source** | ebilling-r1 task 161 offline baseline (notes/calibration-report.md section 7) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2547 |

**Description**: on two non-US evaluation items (B-0002 and B-0021), the GA analyzer read the invoice date day-for-month at 0.992 confidence. No D-47 signal checks whether a date is plausible, so the seeded settings would trust both. The preview analyzer read them correctly. The proposed check: when the day and month are both 12 or less and the invoice is not in USD, cap the date below the threshold, or check it against the billing period and the line dates.

**Entry-points**: `Services/Finance/Resolution/` (`CombinedConfidenceCalculator` and its signals); task 162.

**Fails without it**: a misread invoice date is trusted, and can cause a rejection (for example a date outside the billing period or a guideline window). That breaks NFR-06 whenever the GA fallback analyzer is in use.

---

### DEF-050 — Orphaned submission-marked .eml after a from-email re-attempt race

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-10-28 |
| **Source** | uac-r2 acceptance review of task 095 at cc7bb5eeee (condition K2) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2390 |

**Description**

On the from-email route (task 095), two users who re-attempt one Failed submission at once (EB-D-165) both run their own in-process email save before the submission create. The deterministic id lets only one create; the loser answers 409 `document_already_submitted`, but the `.eml` its save created stays. It is own-Restricted and marked, so nothing leaks, but no submission names it and nothing removes it (the same holds for the same-caller race, 095 notes section 7 K1). Each race leaves one orphaned Restricted `.eml` and its SPE file under the core record.

Not fixed in the request path: the save has already queued its upload-finalization job, so a delete would race the worker; it would need a new SPE and row delete on the request path; and on the duplicate path the `.eml` is the caller's earlier save, which must not be deleted.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Finance/Submission/FromEmailSubmissionService.cs` — `SubmitAsync`, the `FromEmailSubmitOutcome.AlreadyCreated` case
- `src/server/api/Sprk.Bff.Api/Services/Office/OfficeService.cs` — `SaveCoreAsync` (queues the finalization job before returning)
- `tests/unit/Sprk.Bff.Api.Tests/Services/Finance/Submission/FromEmailSubmissionServiceTests.cs` — `ReAttempt_TwoCallersRaceOnOneFailedAttempt_ExactlyOneNewGeneration_TheOtherGets409`

**Suggested fix** (if known)

A scheduled sweep (ADR-036 `IScheduledJob`) of `.eml` documents with `sprk_restrictedbysubmission = true`, older than a grace period, that no submission's Stored File names as its source (`sprk_sourcedocument`), once task 094 records the source.

**Estimated effort**: 1-2 days, after task 094.
**Blockers**: task 094 (records each submission's source `.eml`).
**Related**: EB-D-165; `notes/095-submit-invoice-from-email.md` sections 7 (K1) and 10.

---

### ISS-009 — Before merging to master: every BFF environment must define CONTENT_UNDERSTANDING_ENDPOINT (task 043)

| Field | Value |
|---|---|
| **Status** | Open - merge gate |
| **Urgency** | before the first ebilling-r1 BFF merge to master (and before any dev BFF deploy of this branch) |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 043 |
| **GitHub Issue** | none - project merge checklist item (task 190) |

**Description**: `appsettings.template.json` now carries `#{CONTENT_UNDERSTANDING_ENDPOINT}#`. An unreplaced token fails options validation at startup (intended: fail loud). Every environment's token set must define it (the endpoint where eBilling runs, an empty string elsewhere, which leaves `ReadInvoiceAsync` refused as `ai.invoice.read.not_configured` and the health check Healthy). `spaarke-bff-dev` additionally needs `ContentUnderstanding__Endpoint` set to `spaarke-docintel-invoices-dev` and the BFF identity granted access before eBilling reads work there. See `src/server/api/Sprk.Bff.Api/appsettings.tokens.md`.

### ISS-007 — Invoice status can be changed outside IInvoiceLifecycleService (OOB Activate / Deactivate, direct writes)

| Field | Value |
|---|---|
| **Status** | Done: PR #3848 (task 197) merged 83275cbe7e on 2026-12-07; issue closed |
| **Urgency** | before task 029 (forms and command bar) |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 014 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1957 |

**Description**: the FR-06 transition matrix holds only for callers of the service. Activate on a Paid invoice returns it to In Review; Web API and flow writes bypass it too. ADR-002 rules out a plugin.

**Resolution (technical, per DATAVERSE-WRITE-PATH-ARCHITECTURE.md L1-L4)**: task 029 hides the OOB Activate / Deactivate commands on sprk_invoice, so the product's only status writer is the service; non-product writes are the architecture's accepted L4 gap (statuscode is audited). A report-only reconciliation job is not planned for R1.

### ISS-008 — Console user-profile role reads the timekeeper list and hard-codes its options (D-83, D-84)

| Field | Value |
|---|---|
| **Status** | Resolved for ebilling (D-84, 2026-10-15). #1954 stays open for the Console improvement only |
| **Urgency** | none for ebilling; low for the Console |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 017 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1954 |

**Description**: `sprk_userprofile.sprk_primaryrole` was bound to `sprk_timekeeperrole`, and `userProfileService.ts` (`PRIMARY_ROLE_OPTIONS`) and `StatedProfileReader.cs` hard-code its 14 original options. D-83 planned to move it to a lookup on `sprk_contacttype_ref` first and delete the 10 non-LEDES options afterwards.

**Outcome (D-84, 2026-10-15)**: ebilling did not wait for the Console. `Deploy-EbillingUserProfileRoleChoice.ps1` created the global choice `sprk_userprofilerole` with the same 14 values and labels, recreated `sprk_userprofile.sprk_primaryrole` (same logical and schema name) on it with the one stored value (Legal Operations) restored and the User Profile main form position kept, then **deleted the 10 non-LEDES options**: `sprk_timekeeperrole` now holds exactly the 20 LEDES classifications. The Console code is unchanged and still correct. #1954 remains open only for reading the role list from Dataverse (a choice or `sprk_contacttype_ref`) instead of the hard-coded constants; nothing in ebilling waits on it.

### DEF-013 — Customer environments need the Procedure Library and E-Billing Output Files containers (hand-off to customer-provisioning-orchestration-r1)

| Field | Value |
|---|---|
| **Status** | **Resolved 2026-11-22 (task 124, EB-D-163)** - no per-customer SPE container is needed; the main session closes #1967 |
| **Urgency** | before eBilling is enabled on any customer stamp (blocks FR-16 outside dev) |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 028 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1967 |

**Description**: dev has both containers (D-55, owner-created). Each customer environment needs: two containers of the stamp's EXISTING container type (no new type); both marked `spaarkeCustomerId` = `Customer__Id`; neither stamped on a business unit; two app settings written by H4b from new `per_env_settings` entries in `scripts/canonical-secret-catalog/manifest.yaml`: `Finance__ProcedureLibraryContainerId`, `Finance__EbillingOutputContainerId` (dev examples in task 028 notes). Repeatable per environment.

**Fails without it**: on a customer stamp the keys stay empty, so the consumers (075, 078, 133, 150) refuse with "container not configured" and guidelines and exports have nowhere to go (D-35). The BFF still boots: the keys are optional at start-up.

**Update (task 092, 2026-10-27)**: the E-Billing Output Files half is **superseded** by task 091's storage hand-off (Finance file store, `Finance__FileStore__*`): 092 retired `Finance:EbillingOutputContainerId` from the BFF, so customer environments need neither that container nor its setting, and no manifest entry should be added for it. The Procedure Library half stays open: `Finance:ProcedureLibraryContainerId` is still read by `RuleSetService.cs:406` (CreateAsync upload), `RuleSetService.cs:655` (draft source) and `RateCardImportService.cs:158` (workbook), and retires only when those move to Procedure Version Stored Files (no task owns that yet; escalated in `notes/092-submission-on-files.md` §6). Comment on #1967.

**Resolution (task 124, 2026-11-22; EB-D-163)**: 092 retired the output key, 124 retires this one (`notes/124-retire-procedure-library-key.md`). Task 116 moved the three readers to Procedure Version Stored Files, so no code reads the key or names a Procedure Library container. eBilling needs no SPE container on a customer stamp: every eBilling file is a Stored File in the Finance file store that task 091 provisions (`Finance__FileStore__*`). No `per_env_settings` manifest entry is to be added for either container. A setting of either name left on an App Service binds to nothing and the BFF starts normally (tested). The main session closes #1967 and tells customer-provisioning-orchestration-r1; nothing was done on GitHub from this task.

### DEF-014 — The document-pointer check refuses app-only reads of `sprk_document` rows whose file is in an eBilling container

| Field | Value |
|---|---|
| **Status** | **Done** (GitHub #1968 closed 2026-12-06, owner-approved triage). **Resolved 2026-11-22 (task 124)** - the eBilling SPE containers no longer exist; see Resolution below |
| **Urgency** | before 075 / 078 create Procedure Library documents; also 133 / 150 |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 028 (CIAM trace) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1968 |

**Description**: `RecordContainerResolver`'s document-pointer check (run by `DocumentStorageResolver` and by `FileIndexingService.IndexFileAppOnlyAsync` when a document is named) serves only a container DERIVED for the document's records: business-unit, secure-record, archive or unfiled default. The eBilling containers are none of those by design. This is what keeps CIAM users out of the Procedure Library (task 028 test `ProcedureLibraryCiamDenyTests`), but it also refuses every INTERNAL app-only read of such a row: the RAG job, upload enqueuer and send-to-index return "Document storage could not be verified", so a Procedure Library guideline with a `sprk_document` row is never indexed (D-55 says it is), and standard download / preview returns 409.

**Fails without a decision**: D-55 "Procedure Library documents are indexed" and internal opening of guideline / export documents through the standard routes.

**Options**: (1) the derivation learns that a BFF-marked eBilling document belongs in the configured eBilling container (shared UAC code: coordinate with unified-access-control-r2; re-check the CIAM deny tests); (2) an eBilling-owned read path that names the configured container itself, with indexing through a server-built request carrying no document id.

**Warning for option 1**: the pointer check is the ONLY thing that keeps CIAM callers from the Procedure Library's bytes today. If the derivation starts serving the eBilling containers, the external download routes would serve them too. Option 1 therefore needs an explicit refusal of the eBilling containers on the `/api/v1/external` routes in the same change, and `ProcedureLibraryExternalDownloadTests` must stay green.

**Resolution (task 124, 2026-11-22)**: the premise is gone. There is no eBilling SPE container: Procedure sources are Stored Files (116) and the output files are Stored Files (092), so no `sprk_document` row of the eBilling kind exists and nothing needs an internal read of one. Option 1 was the #2151 declared-unfiled-home mechanism in `RecordContainerResolver`; task 124 removed it with its only key (`notes/124-retire-procedure-library-key.md`, "#2151 declared unfiled home - retired"). The Procedure sources that are drafted and indexed are read from the file store by `BillingRuleDraftJobHandler` and the rule-set pipeline, not through the document-pointer check. The deny proof that task note named survives under its general name (`ExternalDownloadUnderivedContainerDenyTests`, restored in review fix round 1) and stays green. The general rule it pins, that the pointer check serves only a container a record derives, is unchanged.

### DEF-015 — External document lists still show the name and summary of a Procedure Library row filed under a firm-readable record

| Field | Value |
|---|---|
| **Status** | **Done** (GitHub #1975 closed 2026-12-06, owner-approved triage). **Narrowed 2026-11-22 (task 124)** - the eBilling-specific exposure is gone; the general limit stays recorded in the two deny tests; see Resolution below |
| **Urgency** | before 075 / 078 create Procedure Library `sprk_document` rows linked to matters or projects |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 028 (adversarial review pass 1) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1975 |

**Description**: task 028 proves a CIAM caller cannot download the BYTES of a Procedure Library document (`ProcedureLibraryCiamDenyTests`). The external document LIST and fetch routes on `/api/v1/external/{record}/documents` filter only on the record lookup, not on the file's container. A Procedure Library `sprk_document` row filed under a record the firm can read (by design or by mistake) would still show its name and `sprk_filesummary` to the firm user.

**Fails without it**: D-63 "firm users never see the Procedure Library" holds for content but not for metadata, if any Procedure Library row is ever linked to a matter or project a firm collaborates on.

**Options**: (1) the eBilling consumers (075 / 078) never link Procedure Library rows to a matter or project (a convention, with a test in those tasks); (2) the external list and fetch routes exclude rows whose `sprk_graphdriveid` is a configured eBilling container (a change to shared external-access code owned by SPA-external-access-platform-r3 / unified-access-control-r2).

**Owner (2026-10-15)**: needs more discussion. Procedure files need not be `sprk_document` rows at all: a dedicated Procedures table with its own SPE file association, or Documents that cannot be linked to matters / projects. Today every environment writes to one container, so the container is never checked; eBilling introduces the first internal-only containers. Until decided, no task creates Procedure Library `sprk_document` rows linked to a core record (constraint on 075 / 078). The independent 028 review adds a second exposure route: the external module-data documents grid (`ExternalAccessModule.cs:397-421`), which cannot filter on `sprk_graphdriveid`.

**Resolution / narrowing (task 124, 2026-11-22)**: the eBilling part is closed by evidence. Procedure files are no longer `sprk_document` rows: 116's census (dev, 2026-11-10) found 0 `sprk_sourcedocument` rows on `sprk_ruleset` and `sprk_ratecard`, the writers (`RuleSetService`, `RateCardImportService`) create Stored Files with purpose Procedure source and a Procedure Version parent, and dev holds 0 `sprk_document` rows in the former Procedure Library container (`notes/124-retire-procedure-library-key.md` section 3). A Procedure Stored File is refused to an external caller by the firm file gate (`ExternalInvoiceFileRoutesTests`, `IsFirmFile` single-defect cases, the route census guard's call-closure check). What remains is the general fact the two deny tests still cite, in their assertion messages: the module-data route can return `sprk_documentname` for a document filed under a firm-readable record. That is how any document filed under a record the firm can read behaves, and with no internal-only container left it concerns no eBilling content. No eBilling task waits on it; the owner may close it or hand it to unified-access-control-r2.

### ISS-010 — Generic child-record create route bypasses the FR-05 invoice-family core-record guard

| Field | Value |
|---|---|
| **Status** | Resolved 2026-10-15 (unified-access-control-r2 direction; see "Resolution" below) |
| **Urgency** | before the first eBilling writer ships (tasks 044 / 049) |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 013 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1973 |

**Description**

`POST /api/v1/child-records/{table}` (`ChildRecordEndpoints.CreateTables`) creates `sprk_invoice` and `sprk_billingevent` from the caller's payload without `InvoiceFamilyCoreRecordGuard.Check`, so a row naming two core records is accepted there and FR-05's negative acceptance fails on that route. The secure-record ribbon's "New Billing Event" uses it.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Api/ChildRecordEndpoints.cs` (unified-access-control-r2 owns the route)
- `src/server/api/Sprk.Bff.Api/Services/Dataverse/InvoiceFamilyCoreRecordGuard.cs`

**Suggested fix**

For a table in `InvoiceFamilyCoreRecordGuard.CoreRecordLookups`, call `Check` on the payload (merged with the stored row on update) and refuse with its stable code before the write; fill the five resolver fields from `DeriveResolverFieldsAsync`. Test both refusals on the route.

**Estimated effort**: 2-3 hours

**Blockers**: unified-access-control-r2 agreement (their route)

**Related**: FR-05, D-75, task 013 notes

**Resolution (2026-10-15, as unified-access-control-r2 directed; details in the task 013 notes, section 11)**

- Call the guard, do not refuse the tables: `sprk_invoice` and `sprk_billingevent` stay in `CreateTables`, `sprk_invoice` in `RefileTables`.
- The guard is invoked from the shared write core, not per route: `OwnedChildWrite.CreateAsync` (after the caller's G5 check) and `OwnedChildWrite.RefileAsync` (first, before re-file or ordinary update) call `OwnedChildWrite.CheckInvoiceFamilyAsync`, keyed by table. That covers `POST /api/v1/child-records/{table}`, `PATCH /api/v1/child-records/sprk_invoice/{id}`, and the chat create and update tools. `InvoiceFamilyCoreRecordGuard` owns the rule (`CheckWriteAsync`, `GuardedLookups`).
- Merge: on an update that sets or clears a guarded lookup, the stored lookups are read once as the caller (`ReadLookupsAsCallerAsync`) and overlaid with the patch (`EffectiveLookups`) before the guard runs. A read fault is the caller's own error, and a column the answer lacks is `invoice_family_read_failed`. Neither counts as "not set".
- `sprk_supersedesinvoice` is a peer reference. The superseding and superseded invoices must regard the same core record, or the write is refused with `invoice_family_supersedes_core_record_mismatch`. A superseded invoice the caller cannot read gets the uniform not-found.
- Not done here: filling the five resolver fields on these routes (`DeriveResolverFieldsAsync`) was not in the direction, so it is left to the eBilling writers.

---

### ISS-011 — AP export batches of secure invoices are outside the secure-record family (owner decision)

| Field | Value |
|---|---|
| **Status** | Closed - owner decision D-85 (2026-10-15): batch stays outside the secure family; accepted that secure invoices in a batch are visible to anyone who can see the batch |
| **Urgency** | before task 150 writes the first batch |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 013 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1974 |

**Description**

Task 013 did not register `sprk_billingexport` in the secure-record family (the POML listed it): its only lookups are the export documents, a batch spans many core records, and the role file admits only tables a writer assigns to the Secure Record team. A batch holding secure invoices is therefore ordinary-owned, and its row and export files are readable by that team's business unit, which can expose secure invoice numbers and amounts.

**Entry-points**

- `docs/data-model/sprk_billingexport.md`; task 150 (export writer); task 028 (containers); `config/secure-record-owner-role.json`

**Suggested fix**

Owner choice: (1) separate batches for secure invoices, owned by the Secure Record team (then the table joins the family with a lineage row through its invoices); (2) one batch restricted to the AP role and a restricted container; (3) accept AP users seeing every invoice.

**Estimated effort**: depends on the option (1: about a day with task 150)

**Blockers**: owner decision

**Related**: tasks 023, 028, 150; task 013 notes

---
### ISS-012 — A transient fault in submission step 5 permanently blocks the document on internal routes (owner decision)

| Field | Value |
|---|---|
| **Status** | Closed - owner decision EB-D-167 (2026-10-28), built in task 094: after a Failed attempt the confirm starts a new attempt (the next generation's derived id, created by the caller, every check run again); Rejected stays 409 (D-139) |
| **Urgency** | next-round |
| **Filed** | 2026-10-28 |
| **Source** | ebilling-r1 task 094 adversarial review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2374 |

*(ID is provisional: other worktrees may allocate ISS-012 in parallel; renumber on merge.)*

**Description**: model 9.1 step 5 treats any fault of its re-run as a failure (uac-r2 condition 1), so a transient Dataverse fault undoes the commit and ends the submission Failed `source_check_failed`. Since D-139 a document whose existing-document submission ended Failed is refused on the internal routes (`submission_already_ended`), so the document can never be submitted again.

**Entry-points**: `Services/Finance/Submission/SubmissionCommitGate.cs` (`RunAsync`, the re-run fault path); `Services/Finance/Submission/InvoiceSubmissionService.cs` (`AnswerWithEarlierAsync`).

**Suggested fix**: owner choice: extend EB-D-160's re-attempt to a fault-caused `source_check_failed` (its own code), or make a re-run fault a retry while the file is still Not yet servable. Not built.

**Fails without it**: one transient fault blocks a valid invoice document for good; only an operator edit frees it.

---
### ISS-013 — ContentConflict re-stage can replace a concurrent delivery's staged copy

| Field | Value |
|---|---|
| **Status** | Open: known limit of task 094 (addendum K4). Moved to R2 (owner-approved triage 2026-12-06; GitHub label next-round) |
| **Urgency** | someday |
| **Filed** | 2026-10-28 |
| **Source** | ebilling-r1 task 094 adversarial review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2375 |

*(ID is provisional; renumber on merge.)*

**Description**: on `StoredFileRefusal.ContentConflict` the job deletes the staged blob under the same `ForSourceVersion` id and stages its own. The delete is row-guarded, but a concurrent delivery (expired lock) that staged other bytes and has not committed yet loses its blob; its commit then names a blob whose hash differs from its SHA. The flip refuses it (`HashMismatch`), so it fails closed, but the submission is undone instead of evaluated once more.

**Entry-points**: `Services/Jobs/Handlers/InvoiceSubmissionProcessingJobHandler.cs` (`LoadDocumentAsync`, the ContentConflict branch); `Services/Finance/Files/StoredFileService.cs` (`DeleteStagedAsync`).

**Suggested fix**: answer ContentConflict as transient instead of replacing, or include the content hash in the staged id.

**Fails without it**: a rare double delivery over a source changed without a new row version is undone instead of retried.

---
### ISS-016 — WizardShell keeps header navigation and close active while a save is running

| Field | Value |
|---|---|
| **Status** | Done (master PR #3174, fbde7ef9a1, 2026-11-25 23:06Z; #2755 closed). Was: fixed on work (merged 6444b25adb from task/ebilling-iss016 8d802b9102; review + fix round 1). |
| **Urgency** | someday |
| **Filed** | 2026-11-12 |
| **Source** | ebilling-r1 task 084b adversarial review (finding 2) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2755 |

**Description**: `WizardShell` disables only its footer buttons while `onFinish` runs (`isFinishing`). The ‹ › `nav` and the × / dismiss it passes to `SprkModal` stay active. After navigating mid-save, the earlier save's result shows under another item's title. After closing mid-save, an error from a multi-call save is never shown. 084b guards this locally in `WizardFrame`; the other WizardShell consumers (9 solutions) do not.

**Entry-points**: `src/client/shared/Spaarke.UI.Components/src/components/Wizard/WizardShell.tsx` (`handleFinish` ~336, the `SprkModal` render ~548); `grep -rln WizardShell src/solutions --include=*.tsx`.

**Suggested fix**: while `isFinishing`, disable `nav` and make `onClose`/dismiss no-ops; add a WizardShell test; then drop 084b's local guard.

**Fails without it**: a save's outcome is shown against the wrong item, or not at all.

**Estimated effort**: 2-3 hours. **Blockers**: none. **Related**: task 084b.

---
### ISS-015 — eBilling code pages are not linted (lint script without eslint, outside client-lint CI)

| Field | Value |
|---|---|
| **Status** | Done on work/ebilling-r1 at dbbad24b09 (task iss015: InvoiceFiles, InvoiceReview, CreateInvoiceWizard, RuleReview and RecordProcedures under client-lint locally and in CI; 39 found, 2 fixed, 37 ratcheted); closes with the master PR |
| **Urgency** | someday |
| **Filed** | 2026-11-12 |
| **Source** | ebilling-r1 task 084a quality gate (the Step 9.5 lint check could not run) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2743 |

**Description**: `src/solutions/{InvoiceFiles,InvoiceReview,CreateInvoiceWizard,RuleReview,RecordProcedures}` declare `"lint": "eslint src --ext .ts,.tsx"` but none lists `eslint` as a dependency, so `npm run lint` fails. CI `client-lint.yml` path filters cover only the shared lib, DocumentUploadWizard, SpaarkeAi, LegalWorkspace, Reporting and SemanticSearch. These pages are linted nowhere.

**Entry-points**: the five `package.json` files; `.github/workflows/client-lint.yml` lines 28-37 and the pull-request filter; `scripts/quality/client-lint/**`.

**Suggested fix**: add the folders to client-lint's filters and package list; fix or ratchet the errors found.

**Fails without it**: hooks-rule and unused-code errors in these pages reach master unchecked.

**Estimated effort**: half a day plus errors found. **Blockers**: none. **Related**: #780, #1966.

---
### ISS-014 — Invoice Review does not notice the firm gate opening while firmNeeded

| Field | Value |
|---|---|
| **Status** | Done (master PR #3155, 6a968b2a00, 2026-11-25; issue closed). Was: fixed on work (merged 2026-11-25 from task/ebilling-iss014 aa80d83b99: approval re-read every pollIntervalMs while firmNeeded, one review re-read when it clears; jest 667/0).; reaches dev with the next Invoice Review page deploy. |
| **Urgency** | someday |
| **Filed** | 2026-11-12 |
| **Source** | ebilling-r1 task 095d0 review (Codex P2 fix `546296be5c` covers only the re-read case) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2730 |

**Description**: while the approval state's `firmNeeded` is true, the Invoice Review page disables header Correct, Add line, the By-rule suggestions, the bulk Accept / Disallow and Accept all clean, and the wizard's Adjust step (EB-D-185 / EB-D-197). When the firm is set elsewhere (another tab, another user, the From-email firm step), the page does not notice: it stays disabled until something re-reads the review (an action, the Pending-line poll, which runs only while a line is Processing, or a reload). Nothing polls while `firmNeeded`.

**Entry-points**: `src/solutions/InvoiceReview/src/components/InvoiceReviewPage.tsx` (the F-1 poll effect ~line 371; the `firmNeeded` prop ~226 / 292 and its uses ~759–897); the approval state's `firmNeeded` (`InvoiceApprovalService`, `GET .../invoices/{id}/approval`); `notes/095d0-firm-gate.md`.

**Suggested fix**: while `firmNeeded` is true, re-read the approval state at the Pending-line interval and stop when it clears (then re-read the review once); or a Refresh action next to the firm-needed message.

**Fails without it**: a reviewer waiting on the page after the firm was set sees every line action disabled until a reload. No wrong data: the server refuses writes with 409 `firm_missing` while the gate is closed.

**Estimated effort**: 2–4 hours including a jest test. **Blockers**: none.

---
### ISS-001 — InvoiceLiveFactResolver reads non-existent sprk_invoice columns (sprk_total, sprk_status)

| Field | Value |
|---|---|
| **Status** | Done (fixed by task 015, e0df773395: the resolver reads sprk_totalamount and statuscode; closed 2026-11-25) |
| **Urgency** | next-round |
| **Filed** | 2026-10-15 |
| **Source** | `/project-pipeline` task authoring (POML 015 discovery) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1904 |

**Description**

`InvoiceLiveFactResolver` reads `sprk_total` and `sprk_status` from `sprk_invoice`. Neither column exists: the table has `sprk_totalamount`, and status is `statecode` / `statuscode` plus the legacy `sprk_invoicestatus`. Requesting a column that doesn't exist fails the Dataverse retrieve, so the invoice live facts fail or come back empty.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Insights/LiveFacts/InvoiceLiveFactResolver.cs:70-77`, `:142-143`, `:297-316`
- `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Invoice/Entity.xml`

**Suggested fix**

Read `sprk_totalamount` and `statuscode`, in task 015's scope.

**Estimated effort**: 1–2 hours

**Blockers**: none

**Related**: #1771. The private invoice-status copies tracked there now carry an added comment: `FinancialCalculationToolHandler.cs:44-45` uses status values 100000002 and 100000003, which do not exist. Both are fixed in scope by task 015.

---

### DEF-001 — Customer stamps need gpt-5.2 / gpt-5.4-mini and a Content Understanding region (hand-off to customer-provisioning-orchestration-r1)

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 003 (step 8 hand-off) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1915 |

**Description**

eBilling R1 deployed `gpt-5.2` (Content Understanding extraction, FR-47, D-51, D-53) and `gpt-5.4-mini` (UTBMS coding, D-46) in dev, with a CU resource whose model defaults map to them. Customer stamps built from `openai.bicep` / `PinnedModelCatalog` have neither model and no CU-capable (AIServices) resource. Without them the extraction and coding Actions fail on a stamp: CU analyze has no completion deployment, and the coding Action resolves a deployment that does not exist. gpt-4o / gpt-4o-mini retire 2027-04-14.

**Entry-points**

- `infrastructure/bicep/modules/openai.bicep` and `PinnedModelCatalog` (owned by customer-provisioning-orchestration-r1; not edited by ebilling-r1).
- CU GA regions (api 2025-11-01): australiaeast, canadacentral, eastus, eastus2, japaneast, southcentralus, southeastasia, swedencentral, uksouth, westeurope, westus, westus3 (westus2 is NOT listed). Cross-region Bring Your Own Capacity is supported.
- Dev reference inventory: `projects/ebilling-r1/notes/003-model-deployments.md`.

**Suggested fix**

Add the model pins and a CU resource + `PATCH contentunderstanding/defaults` step to the stamp template or handlers (single owner for the pin catalog), with `Cognitive Services Content Understanding Reader` for the stamp BFF identity in the runtime RBAC module (keyless, ADR-028 A6).

**Estimated effort**: unknown - needs design in customer-provisioning-orchestration-r1.
**Blockers**: none for eBilling R1 (dev only); needed before any customer-stamp eBilling go-live.
**Related**: ebilling-r1 tasks 003, 004, 043.

---

### DEF-002 — Dev BFF still uses key-based Azure OpenAI / Document Intelligence settings

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | backlog |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 003 (found, not caused) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1916 |

The dev App Service has `Ai__OpenAiKey`, `AzureOpenAI__ApiKey`, `DocumentIntelligence__OpenAiKey` and `DocumentIntelligence__DocIntelKey` (values not read). ADR-028 A6 requires keyless access. Out of eBilling scope; the new Content Understanding path is keyless.

---

### DEF-003 — Dev deployment `gpt-4o-mini` serves gpt-4.1-mini (deprecated 2027-04-14)

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | backlog |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 003 (found, not caused) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1917 |

The deployment name misdescribes its model and the model retires 2027-04-14. eBilling does not use it (coding uses `gpt-5.4-mini`, D-46).

---

### ISS-002 — Dev cannot run the legacy Finance extraction pipeline (no playbook-id setting, no FinanceExtraction / FinanceClassification playbooks, no gpt-4o deployment)

| Field | Value |
|---|---|
| **Status** | Resolved 2026-11-22: task 050b deleted the legacy extraction path, so there is nothing left to run (#1918 closed) |
| **Urgency** | next-round |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 001 (baseline; escalation trigger 1) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1918 |

**Description**

`spaarke-bff-dev` has no `Finance__InvoiceExtractionPlaybookId` setting, so `InvoiceExtractionJobHandler` marks every invoice Failed at `:329-336`. The `FinanceExtraction` and `FinanceClassification` playbook rows that `InvoiceAnalysisService` loads by name do not exist in dev (and have no seed in the repo), and the dev OpenAI account has no `gpt-4o` deployment (the `FinanceOptions` extraction default). Any Confirm in dev enqueues a job that cannot succeed.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Jobs/Handlers/InvoiceExtractionJobHandler.cs:328-336`
- `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceAnalysisService.cs:35,41`
- `src/server/api/Sprk.Bff.Api/Configuration/FinanceOptions.cs:37,42`

**Suggested fix**

None before 044: the path is replaced by Content Understanding + Actions (D-52) and deleted in 050. Owner decides whether to repair dev for an interim run.

**Estimated effort**: 1-2 hours (config + seed), only if the owner wants an interim run
**Blockers**: owner decision (task 001 escalation)
**Related**: ebilling-r1 tasks 001, 044, 050; evidence `notes/baseline-finance-pipeline.md`

---

### ISS-003 — Legacy InvoiceExtraction persists nothing on success (output mapping unreachable, placeholder loads, no Extracted status, no billing events)

| Field | Value |
|---|---|
| **Status** | Resolved 2026-11-22: task 050b deleted the legacy extraction path and its output mapping (#1919 closed) |
| **Urgency** | next-round (superseded by 050 deletion) |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 001 (baseline) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1919 |

**Description**

The handler's only success-path write is `OutputOrchestrator.ApplyOutputMappingAsync`, which is a no-op because `PlaybookService.GetPlaybookAsync` never selects `sprk_configjson`; `LoadInvoiceRecordAsync` (and the indexing handler's loads) are placeholders; success never sets the extraction status; no `sprk_billingevent` rows are ever written by this path. Related existing issues: #229, #233, #1087 (wrong-entity failure-status write).

**Entry-points**

- `InvoiceExtractionJobHandler.cs:339, 499-527, 559-583`
- `Services/Ai/PlaybookService.cs:223-274`; `Services/Ai/OutputOrchestratorService.cs:317-346`
- `InvoiceIndexingJobHandler.cs:259-328`

**Suggested fix**

No fix: task 050 deletes the legacy extraction path (D-71); 044/152 build the replacement and the real indexing inputs.

**Estimated effort**: n/a (deleted by 050)
**Blockers**: none
**Related**: #229, #233, #1087; ebilling-r1 tasks 044, 050, 152

---

### ISS-004 — AttachmentClassification job is never enqueued; finance architecture doc describes triggers and writes that do not exist

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 001 (baseline) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1920 |

**Description**

No code in `src/` submits an `AttachmentClassification` job, and `EmailToDocumentJobHandler` (named as the trigger in `docs/architecture/finance-intelligence-architecture.md`) does not exist. Dev has 0 classified documents. The same doc also claims extraction writes billing events and that the snapshot job runs after extraction; neither is true.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Jobs/Handlers/AttachmentClassificationJobHandler.cs:38`
- `src/server/api/Sprk.Bff.Api/Infrastructure/DI/FinanceModule.cs:156-159, 168-174`
- `docs/architecture/finance-intelligence-architecture.md` (data flow steps 1-4, 7)

**Suggested fix**

Task 042 migrates classification to an Action + Binding with its own trigger; correct the architecture doc in the eBilling docs work.

**Estimated effort**: 30 min (doc), trigger design is task 042
**Blockers**: none
**Related**: ebilling-r1 tasks 001, 042; rollup evidence is on existing issue #1663 (comment 2026-10-15)

---

### ISS-005 — Linear AI path ignores the Binding's sprk_modeltieroverride

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | before 047 / 075 tune their tier |
| **Filed** | 2026-10-15 |
| **Source** | Task 041 (found in passing; platform code, not changed) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1934 |

**Description**

Spec "Rules for the AI steps" says the model is the Action's tier *with* the Binding's `sprk_modeltieroverride`. On the linear path (`IActionResolver` → `IActionRunner`, which every `IInvoiceAi` capability method uses) the override is never applied: `ActionResolver.ResolveAsync` returns the Action row, and `ActionRunner` resolves `action.ModelTier` only. Only `SessionDispatchOrchestrator` (chat dispatch) applies `binding.ModelTierOverride`. A maker who sets the override on an eBilling Binding sees no effect.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Ai/LinearConsumers/ActionResolver.cs:44-72`
- `src/server/api/Sprk.Bff.Api/Services/Ai/LinearConsumers/ActionRunner.cs:144` (`ModelTierDeploymentResolver.Resolve(action.ModelTier, …)`)
- Contrast `Services/Ai/Chat/SessionDispatchOrchestrator.cs:630`

**Suggested fix**

Platform (ADR-043 engine owner): have the linear resolver return the Action with the Binding's override folded into its tier. Not in 041 scope (its escalation trigger forbids ActionRunner changes). Workaround for R1: set the tier on the Action row (D-51).

**Estimated effort**: 1–2 hours plus a seam test

**Blockers**: platform owner decision

**Related**: ebilling-r1 tasks 041, 042, 047, 075, 131; ADR-016, ADR-043

---

### ISS-006 — `## Input` operand escapes every non-ASCII character as \uXXXX

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | low (cost, not correctness) |
| **Filed** | 2026-10-15 |
| **Source** | Task 041 code review (found in passing; frozen platform format, not changed) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1935 |

**Description**

`PromptInputSection.Render` serializes the operand with `new JsonSerializerOptions { WriteIndented = true }`, whose default `JavaScriptEncoder` escapes every non-ASCII and HTML-sensitive character (`€` → `€`, `§` → `§`, `'` → `'`). Document text sent through `## Input` (`ClassifyAsync`, `DraftRulesAsync`) therefore costs several tokens per such character and is harder for the model to quote back verbatim — relevant to `clauseQuote` in rule drafting. The format is golden-pinned (ADR-043 frozen contract), so a fix is a platform decision.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Ai/PromptInputSection.cs:37`
- Golden test `tests/integration/seam/Ai/ContextBinderActionRunnerSeamTests.cs` (`PromptInputSection_Render_ProducesTheFrozenGoldenFormat`)

**Suggested fix**

Use `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` (prompt text is not HTML) and re-pin the golden test, coordinated with the ADR-043 engine owner. Measure in 075's evaluation whether clause quotes are affected first.

**Estimated effort**: 1 hour plus re-pinning

**Blockers**: platform owner decision

**Related**: ebilling-r1 tasks 041, 075; ADR-043

---

### DEF-004 — SpendSnapshotService ignores sprk_costtype and approved amounts: new Adjustment lines would be summed as spend

| Field | Value |
|---|---|
| **Status** | Done: PR #3848 (task 197) merged 83275cbe7e on 2026-12-07; issue closed |
| **Urgency** | before the first Adjustment line is stored as Invoiced (tasks 014 / 016 / 100) |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 010 (reader of a column task 010 extended; not changed) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1923 |

**Description**

`SpendSnapshotService` reads `sprk_costtype` into `BillingEventData.CostType` but never uses it. Spend is `billingEvents.Sum(e => e.Amount)` over every line of the matter / project with `sprk_visibilitystate = Invoiced`, summing the billed `sprk_amount`. Task 010 added the option Adjustment (100000002) to `sprk_costtype`, plus `sprk_approvedamount` and `sprk_linestatus`. Once Adjustment lines are stored as Invoiced, their `sprk_amount` (never negative: the column is 0 .. 1,000,000,000) is added to spend instead of reducing it, and Disallowed / Reduced lines still count at the billed amount. Not reachable today: nothing writes those lines yet.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Finance/SpendSnapshotService.cs:185, 235, 253, 268, 286, 402, 455-459`

**Suggested fix**

Settle the spend definition with the line writers (exclude or sign Adjustment lines; sum `sprk_approvedamount`, falling back to `sprk_amount` when unreviewed) and add a unit test.

**Estimated effort**: 1-2 hours plus test

**Blockers**: owner decision on the spend definition for adjusted lines

**Related**: ebilling-r1 tasks 010, 014, 016, 100; evidence `notes/010-invoice-line-columns.md`

---

### DEF-005 — UTBMS LOC 2013 revised activity/expense lists and IP expense codes E125-E131 are not seeded

| Field | Value |
|---|---|
| **Status** | Open. Moved to R2 (owner-approved triage 2026-12-06; GitHub label next-round) |
| **Urgency** | before IP (patent / trademark) or eDiscovery customers' invoices are coded |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 018 (UTBMS code sets) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1929 |

**Description**

Task 018 seeded the original ABA Activity (A101-A111) and Expense (E101-E124) lists, which utbms.com publishes as clean spreadsheets. Not seeded: the LOC 2013 revised Activity list (A112-A128, incl. discovery / eDiscovery codes) and Expense list (X-series), and the seven IP expense codes E125-E131. utbms.com publishes them only as PDFs whose tables do not extract reliably (code and name columns misalign), so rows could not be produced with confidence. A patent / trademark / eDiscovery line carrying one of these codes is outside the seeded set: FR-22 cannot propose it and a firm-supplied one is flagged as a mismatch.

**Entry-points**

- `scripts/seed-data/ebilling/utbms-activity.csv`, `utbms-expense.csv`
- `scripts/ebilling/Seed-EbillingBillingCodes.ps1` (create-only: re-running after adding rows adds them without touching existing rows)

**Suggested fix**

Owner decides the product standard (original ABA, LOC 2013 revised, or ABA plus E125-E131). Then add hand-verified rows to the CSVs and re-run the seed.

**Estimated effort**: 2-3 hours plus the owner decision

**Blockers**: owner decision on which revision is the standard

**Related**: ebilling-r1 tasks 018, 047; evidence `notes/018-utbms-code-sets.md`

---

### DEF-006 — Billing code / code set primary names are not application-required in dev

| Field | Value |
|---|---|
| **Status** | Closed |
| **Resolution** | Fixed 2026-10-15: `Set-PrimaryNameRequired` now runs for `sprk_billingcodeset.sprk_name` (ApplicationRequired) and `sprk_billingcode.sprk_code` is SystemRequired (alternate-key column), both in dev; the helper lives in `scripts/ebilling/EbillingSchema.psm1` (`notes/schema-script-hardening.md`). |
| **Urgency** | before admins edit code sets by hand |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 017 (found while fixing the same defect in its own script) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1931 |

**Description**

`Deploy-EbillingBillingCodeSchema.ps1` (task 018) asks for `ApplicationRequired` on the primary names `sprk_billingcode.sprk_code` and `sprk_billingcodeset.sprk_name` in the entity-create body. Dataverse ignores that property (like the primary-name `MaxLength`); dev reads back `RequiredLevel = None` on both. A form or API write can create a code or code set with an empty name, which the alternate key (`sprk_codeset`, `sprk_code`) cannot address.

**Entry-points**

- `scripts/ebilling/Deploy-EbillingBillingCodeSchema.ps1` (`Add-Table`, then `Set-PrimaryNameLength`)
- `scripts/ebilling/Deploy-EbillingTimekeeperRateCardSchema.ps1` (`Set-PrimaryNameRequired`, the model fix)

**Suggested fix**

Add the `Set-PrimaryNameRequired` step to the 018 script after table creation and re-run it in dev (existing rows are unaffected).

**Estimated effort**: 30 minutes

**Blockers**: none

**Related**: ebilling-r1 tasks 017, 018; `notes/017-timekeeper-ratecard-schema.md` sections 6 and 7

---

### DEF-007 — `sprk_ruleset` primary name is not application-required in dev

| Field | Value |
|---|---|
| **Status** | Closed |
| **Resolution** | Fixed 2026-10-15: `Deploy-EbillingPolicyStoreSchema.ps1` calls `Set-PrimaryNameRequired` for `sprk_ruleset.sprk_name`; dev now reads ApplicationRequired. |
| **Urgency** | before admins create rule sets by hand (task 076) |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 020 (found while fixing the same defect in its own script) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1937 |

**Description**

`Deploy-EbillingPolicyStoreSchema.ps1` (task 019) asks for `ApplicationRequired` on `sprk_ruleset.sprk_name` in the entity-create body. Dataverse ignores that property; dev reads back `RequiredLevel = None`. A form or API write can create a rule set with an empty name. The rule set name is shown to firms and cited on every finding (D-66, D-79), so a nameless rule set yields a finding that cites nothing. Same class as DEF-006.

**Entry-points**

- `scripts/ebilling/Deploy-EbillingPolicyStoreSchema.ps1` (`Add-Table`, then `Set-PrimaryNameLength`)
- `scripts/ebilling/Deploy-EbillingSubmissionSchema.ps1` (`Set-PrimaryNameRequired`, the model fix)

**Suggested fix**

Add the `Set-PrimaryNameRequired` step to the 019 script after `Set-PrimaryNameLength` and re-run it in dev (existing rows are unaffected).

**Estimated effort**: 30 minutes

**Blockers**: none

**Related**: DEF-006; ebilling-r1 tasks 019, 020

---

### DEF-008 — eBilling schema scripts fail a re-run on a stale lookup read (`0x80072551` is not treated as already-exists)

| Field | Value |
|---|---|
| **Status** | Closed |
| **Resolution** | Fixed 2026-10-15: `0x80072551` (and every other duplicate code) is recognised by one `Test-DuplicateRefusal` in `scripts/ebilling/EbillingSchema.psm1`, which all seven schema scripts now import; confirmed on a settled read before it counts as skipped. |
| **Urgency** | before the next schema script re-run (tasks 021-028 should copy the fixed helper) |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 020 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1938 |

**Description**

A lookup (relationship) create that hits an existing relationship returns `0x80072551: NavigationPropertyName ... is not unique within an entity`. The scripts only treat "already exists" as a skip, so a re-run whose existence read is stale stops with exit 1 instead of reporting no change. "A second run reports no change and exits 0" is an acceptance criterion of every schema task. Nothing is lost (the scripts are re-runnable). Fixed in `Deploy-EbillingSubmissionSchema.ps1` (`Invoke-DvCreate`).

**Entry-points**

- Not fixed in: `Deploy-EbillingInvoiceLineSchema.ps1`, `Deploy-EbillingInvoiceHeaderSchema.ps1`, `Deploy-EbillingTimekeeperRateCardSchema.ps1`, `Deploy-EbillingBillingCodeSchema.ps1`, `Deploy-EbillingPolicyStoreSchema.ps1`, `Deploy-EbillingApprovalSchema.ps1` (grep: none contains `0x80072551`; not individually verified)
- `scripts/ebilling/Deploy-EbillingSubmissionSchema.ps1` (`Invoke-DvCreate`, the model fix)

**Suggested fix**

Add `0x80072551` to the duplicate test of each script's lookup-create helper (confirm on a settled read, throw if the column never becomes readable), or move the helper into one shared file.

**Estimated effort**: 1 hour

**Blockers**: none

**Related**: DEF-006, DEF-007; ebilling-r1 task 020

---

### DEF-009 — ApplicationRequired is not enforced on API writes; eBilling schema scripts and docs rely on it (SystemRequired is)

| Field | Value |
|---|---|
| **Status** | Closed |
| **Resolution** | Fixed 2026-10-15: SystemRequired (null-row guarded) on `sprk_ratecardrate.sprk_ratecard`, `sprk_billingcode.sprk_codeset` / `sprk_code`, `sprk_invoicesubmission.sprk_vendororg` / `sprk_trackingnumber`; other columns stay ApplicationRequired with scripts and `docs/data-model/*.md` corrected; per-column table in `notes/schema-script-hardening.md`. |
| **Urgency** | before any writer relies on a "required" column from schema 017-020 |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 021 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1939 |

**Description**

Verified live: a Web API create of `sprk_invoiceapproval` without the lookup marked ApplicationRequired succeeded. After raising `sprk_invoice` to SystemRequired and publishing, the same create is refused (`Attribute 'sprk_invoice' cannot be NULL`). Scripts, comments and docs of tasks 017-020 say an API write without the value is refused; only forms refuse. Where a null breaks an invariant, nothing but a server-side writer stands between the data and a broken row.

**Entry-points**

- `scripts/ebilling/Deploy-EbillingTimekeeperRateCardSchema.ps1` (`sprk_ratecardrate.sprk_ratecard`, line 665; `Set-PrimaryNameRequired` comment)
- `scripts/ebilling/Deploy-EbillingBillingCodeSchema.ps1` (`sprk_codeset`, `sprk_codetype`, lines 531, 533)
- the primary-name steps and comments in the 019 and 020 scripts; the matching data-model docs (grep, not individually verified)
- `scripts/ebilling/Deploy-EbillingApprovalSchema.ps1` (`Set-LookupRequiredLevel`, the working model)

**Suggested fix**

Raise the level to SystemRequired for each lookup or column whose null breaks an invariant (idempotent PUT of the attribute plus publish, as in `Set-LookupRequiredLevel`); keep primary names at ApplicationRequired and correct the comments and docs. Check that no writer, seed or import creates rows without the value first.

**Estimated effort**: 2 hours

**Blockers**: none

**Related**: DEF-006, DEF-007; ebilling-r1 tasks 017, 018, 019, 020, 021

---

### DEF-010 — eBilling schema scripts: table-create duplicate (`0x8009050d`) not recognised and false "has rows" in `Set-PrimaryNameLength`

| Field | Value |
|---|---|
| **Status** | Closed |
| **Resolution** | Fixed 2026-10-15: `0x8009050d` is in `Test-DuplicateRefusal` and `Set-PrimaryNameLength` counts rows with `$count=true` (no false "has rows"), both once in `scripts/ebilling/EbillingSchema.psm1`. |
| **Urgency** | before the next schema script re-run (tasks 022-028 should copy the fixed helpers) |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 021 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1940 |

**Description**

(1) A table create whose existence read was stale is refused with `0x8009050d: Entities already exist`; the helpers match only `already exists` and a few codes, so the re-run stops with exit 1 instead of reporting no change. (2) Right after a table create, `Set-PrimaryNameLength` judged `@($rows).Count -gt 0` true on an empty table and left the primary name at 850 until the next run. Both fixed in `Deploy-EbillingApprovalSchema.ps1` (`Add-Table` / `Invoke-DvCreate` regex; row count by `$count=true` repeated until a count is returned).

**Entry-points**

- Regex not fixed in: `Deploy-EbillingBillingCodeSchema.ps1`, `Deploy-EbillingInvoiceHeaderSchema.ps1`, `Deploy-EbillingInvoiceLineSchema.ps1`, `Deploy-EbillingPolicyStoreSchema.ps1`, `Deploy-EbillingSubmissionSchema.ps1`, `Deploy-EbillingTimekeeperRateCardSchema.ps1` (grep for `already exists|0x80047013`)
- Row count not fixed in: the 017, 018, 019 and 020 scripts (grep for `@($rows).Count`)
- `scripts/ebilling/Deploy-EbillingApprovalSchema.ps1` (the model fix)

**Suggested fix**

Port both changes to the other scripts, or move the helpers into one shared file so the next fix lands once. Nothing is lost today (the scripts are re-runnable).

**Estimated effort**: 1 hour

**Blockers**: none

**Related**: DEF-008; ebilling-r1 tasks 017-021

---

### DEF-011 — `sprk_matter.sprk_billingapproverrole` is single-select; Project and Work Assignment are multi-select (D-33 / task 024)

| Field | Value |
|---|---|
| **Status** | Resolved 2026-10-15 - owner OK; Matter column recreated as multi-select in dev (task 024) |
| **Urgency** | before task 024 and task 103 start |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 021 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1941 |

**Description**

D-33, FR-14 and task 024 describe `sprk_billingapproverrole` as multi-select on Matter, Project and Work Assignment. In dev, Project and Work Assignment hold a `MultiSelectPicklistAttributeMetadata`, but Matter holds a plain `PicklistAttributeMetadata` (one value). Approver resolution (task 103) cannot store or read the default "Assigned Attorney 1 + Assigned To Internal" on a Matter. Also noted: Matter and Project have no `sprk_assignedto` lookup, so the option "Assigned To" resolves only on Work Assignment. All assignment lookups that exist target `contact` (task 021's pre-check), so the eligible-approver store is unaffected.

**Entry-points**

- `sprk_matter.sprk_billingapproverrole` (dev metadata, read-only check 2026-10-15)
- `projects/ebilling-r1/tasks/024-approver-role-billing-contact.poml`; task 103

**Suggested fix**

In task 024 decide with the owner: replace the Matter column with a multi-select (a column type cannot change in place, so this is destructive and needs the owner's OK and a check that no Matter row has a value) or accept single-select on Matter and amend the spec. Task 103 handles both shapes until then.

**Estimated effort**: 1-2 hours

**Blockers**: owner decision (destructive change)

**Related**: D-33, D-54; ebilling-r1 tasks 024, 103

**Evidence (task 024, 2026-10-15, dev spaarkedev1)**

- Rows: `sprk_matter` 65 total (62 on the final read; test rows are being deleted by other work), **0 hold a value** in `sprk_billingapproverrole` (counted by `ne null` and by reading every row). Project 0 of 23, Work Assignment 0 of 22.
- Dependencies (`RetrieveDependenciesForDelete`, component type 2): **1**, the platform-generated `aiskillconfig` `ais_FormFillFieldOptOut_sprk_matter_sprk_billingapproverrole` (type 10314, Default solution), created with the column. No form (5 forms), view (9), personal view (1), chart or workflow / business rule of `sprk_matter` references the column; no other table's dependency is listed. So no form or view needs re-adding after the replacement.
- The column and the global choice are already SpaarkeMaster components (`sprk_matter` is a whole-table component).
- Prepared path: `scripts/ebilling/Deploy-EbillingApproverRoleSchema.ps1 -ReplaceMatterApproverRole`. It re-runs the guards and refuses (exit 2, nothing changed) when any Matter row holds a value, when anything other than that skill config depends on the column, or when a form / view / chart / workflow references it; otherwise it deletes the single-select column, waits until it is gone and creates `sprk_billingapproverrole` as a multi-select on the same global choice, then verifies and publishes. `-WhatIf -ReplaceMatterApproverRole` runs the guards without writing. Without the switch the script only reports the evidence and lists the column as deferred. **The switch has not been run** (it needs the owner's OK: deleting a column).
- The "Assigned To" option: Matter and Project have no `sprk_assignedto`; task 024 does not depend on it. Task 103 must treat option 100000006 as "no approver" on Matter and Project.
- Side effect to check on first use: whether the platform recreates the `FormFillFieldOptOut` skill config for the new column (it is deleted with the old one). Harmless either way.

**Resolution (2026-10-15)**: owner OK given. The column delete was first refused (0x8004f01f) by the generated `aiskillconfig`; the script now deletes that config first. `-ReplaceMatterApproverRole` then recreated `sprk_matter.sprk_billingapproverrole` as a multi-select on the global choice (0 rows before and after); re-run reports no change. #1941 closed.

---

### DEF-012 — eBilling schema scripts: `Set-PrimaryNameRequired` can undo the primary-name length change on a stale read

| Field | Value |
|---|---|
| **Status** | Closed |
| **Resolution** | Fixed 2026-10-15: the shared module (`EbillingSchema.psm1`) waits for a settled read of the length `Set-PrimaryNameLength` set before the required-level PUT and checks it again afterwards (commit `0cfeec7c1`); the last two scripts that carried their own helper copies, `Deploy-EbillingExternalIdentifierSchema.ps1` (022) and `Deploy-EbillingExportSchema.ps1` (023), now import the module (the module gained `Set-PicklistRequiredLevel` for 022's choice key column). Evidence, dev spaarkedev1: both scripts re-run with `created : 0  changed : 0  skipped : 20` (022, key Active) and `skipped : 12` (023), "nothing changed - no publish", exit 0; 020 and 018 (module users) re-run unchanged after the module edit. |
| **Urgency** | before the next new-table schema script run (tasks 022 and 024-028 copy these helpers) |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 023 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1942 |

**Description**

`Set-PrimaryNameLength` shortens a new table's primary name (850 to N); `Set-PrimaryNameRequired` then reads the attribute and PUTs the whole attribute back with ApplicationRequired. When that read still shows the old MaxLength (850), the second PUT silently restores it. Seen on the first run of `Deploy-EbillingExportSchema.ps1`: the log said "CHANGED max length 850 -> 100", verification then read 850, exit 1; a second run fixed it. Nothing is lost (empty table, re-runnable).

**Entry-points**

- `scripts/ebilling/EbillingSchema.psm1` (`Set-PrimaryNameRequired` / `Set-ColumnRequiredLevel`, same read-modify-PUT)
- `scripts/ebilling/Deploy-EbillingExternalIdentifierSchema.ps1` (own copy, task 022)
- model fix: `scripts/ebilling/Deploy-EbillingExportSchema.ps1` (`Set-PrimaryNameRequired` takes the wanted length and waits up to 60 s until the read shows it)

**Suggested fix**

Make the required-level update wait for a settled read of the length the previous step set (or set both in one PUT), once, in the shared module.

**Estimated effort**: 1 hour

**Blockers**: none

**Related**: DEF-010; ebilling-r1 tasks 017-023

---

### DEF-016 — Binding mirror `sprk_playbookconsumer-rows.json` is missing four live dev rows; `Seed-PlaybookConsumers.ps1 -DiffOnly` is never clean

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | before the next task that adds a Binding row and is asked for a clean `-DiffOnly` |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 042 (pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1986 |

**Description**: the mirror (dated 2026-07-07) lacks `assistant-suggest|default|`, `chat-summarize|reanalyze|*`, `create-project|default|*` and `create-todo|default|`, which exist in dev, so `-DiffOnly` reports four differences on every run (none for `invoice-classify`). `-Export` would also drop the per-row `$comment` fields. Fails without a fix: the mirror cannot serve as the drift gate and a stamp seeded from it misses four routed capabilities.

**Suggested fix**: add the four rows with comments, make Export keep comments, then gate on `-DiffOnly`. **Estimated effort**: 1 hour. **Blockers**: none. **Related**: task 042.

*(ID is provisional: other worktrees allocated DEF-013..015 in parallel; renumber on merge.)*

---

### DEF-017 — Dev `/healthz/catalog` is Unhealthy: eight Binding rows have no `ConsumerTypes` constant; the check is documented backwards

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | before `/healthz/catalog` is used as a deploy gate |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 042 (pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1987 |

**Description**: rows without a constant on this branch: `agreement-classify`, `compose-make-concise`, `compose-rewrite-instruction`, `create-project`, `create-todo`, `list-tasks`, `nda-review`, `nda-standard-summary`. `RoutingConsumerTypeHealthCheck` reports a row with no `All` entry as Unhealthy and an `All` entry with no row as Degraded (forward-declared); the task 042 POML and the `ConsumerTypes.cs` block comment said the opposite (comment corrected in task 042; main `/healthz` stays Healthy). Fails without a fix: an always-Unhealthy check masks real routing regressions.

**Suggested fix**: reconcile constants and rows per branch at merge. **Estimated effort**: 1-2 hours. **Blockers**: other branches' constants. **Related**: task 042.

---

### DEF-018 — `FinanceOptions.ClassificationConfidenceThreshold` is declared but never read

| Field | Value |
|---|---|
| **Status** | Done 2026-12-02: master PR #3558 merged as 27fdbf5270 (owner "Yes, merge"; uac-r2 passed 5a15cff07f), #1988 closed. No deploy needed until intake-pipeline-r1 042 enqueues the job. `AttachmentClassificationJobHandler` reads `Finance:ClassificationConfidenceThreshold` (default 0.5): an answer below it is written Unknown and so goes to review (To Review), whatever the model said; the model's own confidence is written unchanged; at or above the threshold nothing changes. Regression test `tests/integration/regression/Issue1988_ClassificationConfidenceThresholdTests.cs`. Origin: Finance Intelligence MVP (e5850a8509, 2026-02-12) declared the setting ("if confidence < configurable threshold → classify as Unknown (send to review anyway)") and never read it. Dormant until intake-pipeline-r1 task 042 enqueues the job (#1920); intake-pipeline-r1 told. |
| **Urgency** | when classification routing is next changed |
| **Filed** | 2026-10-15 |
| **Source** | ebilling-r1 task 042 (pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1988 |

**Description**: the handler writes every verdict and sends InvoiceCandidate and Unknown to review without comparing the confidence to the threshold. Fails without a fix: an operator who sets it expects different handling and gets none.

**Suggested fix**: implement the intended routing or delete the option and its docs. **Estimated effort**: 1 hour. **Blockers**: owner decision on intended behaviour. **Related**: task 042.

---

### DEF-019 — Contact key `sprk_externalobjectiduniquekey` is unmapped in SpaarkeMaster (another project)

| Field | Value |
|---|---|
| **Status** | Open (owned by the identity work that added the key) |
| **Urgency** | before the next SpaarkeMaster release import |
| **Filed** | 2026-10-16 |
| **Source** | ebilling-r1 task 029 (pre-existing on master) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2010 |

**Description**: `Import-SolutionScoped.ps1 -PlanOnly` warns `Unmapped component 14/18e5156a-89be-f111-aaaf-0022482913fc`. That component is the contact alternate key, which is already in master's `Entities/Contact/Entity.xml`. The same 6 identity components make the F12 guard in `Export-SpaarkeMasterSource.ps1` throw against dev. It fired task 029's escalation trigger. eBilling did not add it and does not depend on it.

**Suggested fix**: map the components in the components inventory or package scope, or move them to their owning solution. **Estimated effort**: 1 hour. **Blockers**: none. **Related**: task 029.

---

### DEF-020 — Invoice line coding cannot run on gpt-5.4-mini with low reasoning effort (AI platform gap)

| Field | Value |
|---|---|
| **Status** | Open (AI platform; eBilling interim: Fast tier) |
| **Urgency** | before task 162 sets the final coding model |
| **Filed** | 2026-10-16 |
| **Source** | ebilling-r1 task 047 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2011 |

**Description**: D-51 puts coding on gpt-5.4-mini with low reasoning effort, but:
- no dev tier maps to that deployment;
- `OpenAiClient` sends `max_tokens` to every deployment except the configured ReasoningModel, and gpt-5.4-mini rejects it with 400;
- the Action dispatch path has no reasoning-effort setting (ADR-043).

Measured on 120 lines: 55.0% task top-1 on gpt-4.1-mini and 63.3% on gpt-5.4-mini; NFR-05 is 80%.

**Suggested fix**:
- detect the gpt-5 or o-series family by model and send `max_completion_tokens`;
- let a tier or Action name its deployment;
- add an Action reasoning-effort setting.

**Estimated effort**: 1–2 days (platform). **Blockers**: AI platform ownership. **Related**: tasks 047, 162; D-51.

---

### DEF-022 — FR-05 invoice-family guard missing on three generic update paths (pre-existing)

| Field | Value |
|---|---|
| **Status** | Resolved 2026-10-17 (task 026 fix-round-2, commit 553bc6f41; the PR can close #2056) |
| **Urgency** | before any playbook or field-mapping rule targets `sprk_invoice` / `sprk_billingevent` core lookups (none configured today) |
| **Filed** | 2026-10-17 |
| **Source** | ebilling-r1 task 026 fix-round-1 (K7) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2056 |

**Description**: `InvoiceFamilyCoreRecordGuard` runs from the shared write core (`OwnedChildWrite`; ISS-010). Three paths can write an invoice's or line's core lookups without going through it:

- `UpdateRecordActionCore.cs:251` (the playbook update);
- `DataverseUpdateHandler.cs:95` (the output orchestrator);
- `FieldMappingEndpoints.cs:1068` (the field-mapping push).

Each restamps afterwards, but none refuses any of these:

- a two-core invoice;
- a line with no core;
- a line whose invoice has another core record.

**Suggested fix**: on each path, call `CheckWriteAsync` for tables in `GuardedLookups` before the write. unified-access-control-r2 direction (2026-10-17):
- Do not route these paths through `OwnedChildWrite`. Instead, each path calls `InvoiceFamilyCoreRecordGuard` before the write when the target is `sprk_invoice` or `sprk_billingevent` and the patch touches a core lookup.
- Keep the same refusal codes and leave the paths' write mechanics unchanged. Add one test per path.
- Fix it before any customer uses playbooks or field mapping on invoices. Until then the reconciler and the 409s fail closed, so this is a data-quality gap, not an access leak.

**Estimated effort**: 0.5 day. **Related**: FR-05, D-75, ISS-010 (#1973), task 026.

**Resolution (2026-10-17, task 026 fix-round-2 item 2, commit 553bc6f41)**: as unified-access-control-r2 directed, each path calls `InvoiceFamilyCoreRecordGuard.CheckGenericUpdateAsync` before its write. It runs when the target is `sprk_invoice` or `sprk_billingevent` and the patch touches a guarded lookup. The stored lookups are read as the app and overlaid with the patch. The check includes D-96's line check.
- The playbook update and the output orchestrator throw `RecordOwnerUnresolvedException` with the guard's stable code.
- The push records a code-only error.
- Write mechanics are unchanged; there are no new DI registrations.
- Tests: `InvoiceFamilyGenericUpdatePathTests` (a refusal test and an unaffected test per path). With the three guard calls disabled, the three refusal tests fail.
- The PR that carries this can close #2056.

---

### DEF-021 — SpaarkeMaster export blocked by the F12 dependency guard (pre-existing)

| Field | Value |
|---|---|
| **Status** | Open (owning projects; not ebilling) |
| **Urgency** | before the next full SpaarkeMaster export/commit (any project) |
| **Filed** | 2026-10-16 |
| **Source** | ebilling-r1 task 026 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2045 |

**Description**: exporting the live SpaarkeMaster solution stops at its F12 guard on 7 missing dependencies: `sprk_externaltenantid`, `sprk_homeobjectid`, `sprk_hometenantid` (each twice, type 70) and the `sprk_SpaarkePlatform` app module. The live solution also differs from source in ~238 files owned by other projects. Task 026 synced only its own 4 files.

**Suggested fix**: bring the components into scope (or move dependants out) with their owning projects, then re-baseline drift per project.

**Deploy order while this is open (task 026 fix-round-1)**: the BFF from task 026 on selects `sprk_regardinginvoiceline` on every Signal and Decision Record read, so in any environment the SpaarkeMaster schema (an import, or on dev `Deploy-EbillingSignalLineSubjectSchema.ps1`) must land BEFORE that BFF, or every Signal and Decision Record read answers 400. Then run `Set-EbillingFirmReasonFieldSecurity.ps1` (its profile member is per environment). Task 053 step 5 is the binding check.

**Estimated effort**: 0.5–1 day (owning projects). **Related**: task 026, 053.

---

### DEF-023 — System billing policy: disable only in the model-driven app; not shown in Rule Review; delete refused only by privilege

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | before UAT (163) |
| **Filed** | 2026-10-19 |
| **Source** | ebilling-r1 task 049, ontology-r1 review of the D-125 system policy (`039c3fda9..212bdc935`) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2106 |

**Description**: D-125 says an admin may disable `BILL-SYSTEM-SUBMISSION`, new versions and deletion are refused, and Rule Review shows it read-only. Today: disabling is possible only in the model-driven app (the ontology admin routes return 404 for a Billing-domain policy, and the billing side has no route); Rule Review lists rule sets only, so it never shows the policy; new versions are refused on BFF routes only; deletion is refused only by the Dataverse privilege, and a deletion stops these Signals while the ontology sweep closes the open ones as PolicyRetired.

**Suggested fix**: A read-only "System rules" section in Rule Review with an admin-only enable/disable route; decide whether a delete guard is needed beyond the privilege.

---

### DEF-024 — Seed-BillingSystemPolicy.ps1 (and Apply-DoLanePolicies.ps1) set no owning team

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | before the seed script runs on any environment |
| **Filed** | 2026-10-19 |
| **Source** | ebilling-r1 task 049, ontology-r1 review of the D-125 system policy (`039c3fda9..212bdc935`) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2107 |

**Description**: Both scripts leave the policy owned by whoever runs them, which conflicts with ontology decisions D-129 / D-130 on policy ownership.

**Suggested fix**: Bind `ownerid` to the team the ontology decisions name, check it in `-Verify`, and agree the team with ontology-r1.

---

### DEF-025 — SubmissionIntegrity cleanup: unreachable Describe arm; tests loop over authorable types only

| Field | Value |
|---|---|
| **Status** | Done (master PR #3581 merged 2026-12-03 as 323b3c7b85; #2108 closed; ontology-r1 D-125 item closed). Was: fixed on work/ebilling-r1 (2026-12-03): `Describe` refuses the system type (throws with `SystemRuleRefusal`); `SubmissionRejectionRuleTests` loops over every billing type, plus a system-type test (Flag only, never reject-eligible, no reject-capable reason). The save-path consequence tests stay authorable-only: `BillingSystemPolicyTests` covers the system type's refusal there. Master PR #3581 (754f66e79b on master 836a015073), open; review asked of ontology-r1 (Services/Signals) and uac-r2; merge on the owner's go |
| **Urgency** | low (cleanup) |
| **Filed** | 2026-10-19 |
| **Source** | ebilling-r1 task 049, ontology-r1 review of the D-125 system policy (`039c3fda9..212bdc935`) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2108 |

**Description**: `BillingRuleCatalogue.Describe` has an unreachable SubmissionIntegrity arm. Several `SubmissionRejectionRuleTests` and consequence-gate checks loop over `BillingRuleCatalogue.Types` (authorable) only, so a future system type would escape them.

**Suggested fix**: Remove the arm or make it throw; add a loop over the system types with the system expectations (Flag only, never reject-capable, never authorable).

---

### DEF-026 — Billing Duplicate Signal keeps the prior invoice's detail after a later Secure transition

| Field | Value |
|---|---|
| **Status** | Open (owner picks the scope and the owning project when scheduled) |
| **Urgency** | medium (information exposure across a secure wall, after the fact) |
| **Filed** | 2026-10-19 (by ontology-r1 as their DI-120, label ontology-deferred) |
| **Source** | ontology-r1 review of the D-170 billing PolicyRetired sweep (`07a2f67b3`); facts from ebilling-r1 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2118 |

**Description**: D-112 withholds a Duplicate finding's detail only at write time. A same-partition Duplicate renders `duplicateOf.trackingNumber` (the earlier invoice's tracking number) and, for line reasons, the matched line's date and timekeeper into `sprk_sentence` and the fact snapshot (`BillingRuleCatalogue.cs:131`, `Handlers/DuplicateHandler.cs`). If the prior's core record later becomes Secure, or the subject ends up behind a different wall, the stored Signal still shows that detail. Nothing re-derives the root sets (`SecureChildShareSynchronizer.SecureRootsAboveAsync`) after the write. No other billing type quotes a record outside its own subject family. The D-123 stored-evidence redaction never runs on billing Signals.

**Suggested fix (owner options)**: (a) re-check on a Secure transition and redact or close the affected Duplicate Signals; (b) re-check on read in `SignalReadService`; (c) accept as a known limit (a tracking number plus one line's date and timekeeper).

---

### DEF-027 — Rate card becomes firm-wide when its matter, project or work assignment is deleted outside the BFF

| Field | Value |
|---|---|
| **Status** | Superseded by EB-D-148: cards keyed to Procedure Version (085); live after 079 |
| **Urgency** | medium (wrong rates applied to a whole firm's invoices) |
| **Filed** | 2026-10-20 |
| **Source** | rule-set scope design for #2129 (`notes/rule-set-scope-design.md`); relationships checked live on dev |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2132 |

**Description**: The rate card's core-record lookups (`sprk_matter_ratecard_matter`, `sprk_project_ratecard_project`, `sprk_workassignment_ratecard_workassignment`) are RemoveLink on dev. `RateCardResolver.cs:13/:138` treats a card with no core-record scope as firm-wide. A matter deleted outside the D-120 BFF delete path (for example in the model-driven app) clears the link, and its matter-specific card silently becomes the firm's general card.

**Suggested fix (owner decision, 2026-10-20, ontology D-172 / ebilling D-137)**: option (b) only. Deleting a matter must never require first deleting its rate cards, because the user may lack permission, so **no Restrict: the three relationships stay RemoveLink**.
- **Explicit scope.** A new `sprk_ratecard.sprk_scope` (Firm / CoreRecord), with a one-time backfill of existing cards, which lists every card it marks Firm so the owner can check it.
- **Fail-closed resolution.** `RateCardResolver` and the rate query in `InvoiceResolutionService` require the lookup for a CoreRecord card. A card whose record is gone applies to nothing and never widens to firm-wide. An empty scope is not used either.
- **Q10 cleanup.** *(Superseded by D-146, 2026-10-20: a core-record delete always keeps the card, unlinked, and never deletes or re-owns it; no notice is sent.)* Was: the card is deleted with its record, or retired if something that survives the delete cites it. Cards orphaned by a delete outside the BFF are listed in an admin view added by 079.
- **Tasks.** **080** adds the column and runs the backfill, after the owner approves the script. **085** changes the resolver, the rate query and the import writer. **079** re-runs the backfill before it deploys the BFF.
- **Design.** `notes/rule-set-scope-design.md`, S6 and §3.5.

**UAC context (2026-10-20, also on #2132)**: the UAC delete design D1 keeps RemoveLink deliberately. D6 removes `prvDelete` on the core tables from Core User and replaces the model-driven app's Delete with the BFF flow. After UAC delete task 1 ships, only admins and holders of the named delete role can delete a core record outside the BFF. That narrows the defect but does not close it: a D-120 preview check or a sweep is still worth having, and (b) remains the structural fix.

**Columns retired by task 193 (branch task/ebilling-193)** (not closed: the live dev run and the other environments follow).

---

### DEF-028 — Rate-card import does not check AppendTo on the scoped core record

| Field | Value |
|---|---|
| **Status** | Open (separate fix, owner D-172 Q12) |
| **Urgency** | medium (a card can be scoped to a record the admin cannot file under) |
| **Filed** | 2026-10-20 |
| **Source** | rule-set scope design for #2129 (Q12) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2135 |

**Description**: `RateCardImportService.cs:173` checks only that the scoped matter, project or work assignment exists. It does not check that the caller holds AppendTo on it. The rule-set scope work (081) requires AppendTo on the core record for a record-scoped set.

**Suggested fix**: before any write, probe AppendTo on the core record as the caller. A caller without it gets a 403 and nothing is written. Add a must-fire and a must-not-fire test.

Moot once task 193's columns are gone on every environment; close then.

---

### DEF-029 — 105: a planted empty Signal set makes a decision resolve no Signals (known limit)

| Field | Value |
|---|---|
| **Status** | Closed 2026-10-26 by task 122: sprk_findingsjson is field-secured to the BFF writer profile on dev (-Verify 0), so a user with Write on a submission can no longer plant a set. Was: open known limit (ontology-r1 2nd pass 2026-10-20). |
| **Urgency** | low |
| **Filed** | 2026-10-20 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2144 |

**Description**: a user with Write on a submission can plant an empty `humanDecisionSignalSet`. The Signals then stay open, and the record names the real caller. The harmful variant (another invoice) is refused since F1-a. Fix: rebuild the set from an app-only read when the stored set is empty, or add field security on `sprk_findingsjson`.

---

### DEF-030 — 105: a Signal deleted between storing the set and writing the record leaves the decision stuck at 409

| Field | Value |
|---|---|
| **Status** | Done (master PR #3581 merged 2026-12-03 as 323b3c7b85; #2145 closed; reaches dev with uac-r2's next BFF candidate). Was: fixed on work/ebilling-r1 at 4b44623d1d (2026-12-03): the override and return copy 049's shrink path (`RecordWithoutMissingSignalsAsync`: drop only the missing Signals, store the smaller set, record once more). Regression `tests/integration/regression/Issue2145_OverrideSignalDeletedBeforeRecordTests.cs` (seed-proven: 3 must-fire fail without the fix). Review items fixed at c75a87505d. Master PR #3581 (754f66e79b on master 836a015073), open; review asked of ontology-r1 and uac-r2; merge on the owner's go |
| **Urgency** | medium (a decision can stay blocked) |
| **Filed** | 2026-10-20 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2145 |

**Description**: 105 has no shrink-and-retry path like 049's. A retry re-uses the stored set that names the missing Signal, so it ends 409 `record_refused` every time. Fix: give 105 the 049 shrink path, plus a test.

---

### DEF-031 — 105: a junk Signal set in the user-writable findings JSON blocks a submission's decision

| Field | Value |
|---|---|
| **Status** | Done (closed 2026-12-03): resolved by task 122 (#2235, owner OK EB-D-149), the fix this entry proposed. `sprk_findingsjson` is field-secured to the BFF writer profile (live on dev, -Verify 0), so an ordinary user can no longer plant a set. Same grounds as DEF-029 |
| **Urgency** | medium |
| **Filed** | 2026-10-20 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2146 |

**Description**: `sprk_findingsjson` has no field security, and Core User has Write Deep. A planted junk set makes every Override or Return answer 409 `findings_unreadable`. Fix: field security that lets only the writer identity write the column, or move the set to a writer-owned row.

---

### DEF-032 — 115: AddedFee 'not allowed' and 'after N days' wait for extraction of fee kind and due date

| Field | Value |
|---|---|
| **Status** | Open (deferred to ebilling-r2) |
| **Urgency** | low |
| **Filed** | 2026-10-21 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2216 |

**Description**: Task 115 runs only the AddedFee cap form. The other two forms are refused at save and at evaluation (`rule_form_not_supported`) until extraction gives a per-line fee kind and the invoice due date. Known limit: fee lines are matched on expense codes only.

---

### DEF-033 — BFF fails to start with the AI gates off (ChatEndpoints IChatClient)

| Field | Value |
|---|---|
| **Status** | Open (pre-existing; not ebilling scope) |
| **Urgency** | medium |
| **Filed** | 2026-10-21 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2218 |

**Description**: Found by task 099's fix round. With analysis/document-intelligence off, building the endpoint table throws "Failure to infer one or more parameters ... chatClient | UNKNOWN" because `ChatEndpoints` binds an unregistered `IChatClient`. `GateCombinationConstructibilityTests` does not build the endpoint data source, so it misses this. 099's AI-off registration guard therefore composes `CommunicationModule` + `NotificationsModule` directly instead of booting the host.

---

### DEF-034 — 091 hand-off: wire the e-billing file store into the customer stamp

| Field | Value |
|---|---|
| **Status** | Open (owned by customer-provisioning-orchestration-r1) |
| **Urgency** | medium |
| **Filed** | 2026-10-21 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2232 |

**Description**: Task 091's §6 hand-off. Wire `modules/ebilling-file-store.bicep` into `customer.bicep` for the stamp UAMI, then recompile `customer.json` (never hand-merge). Also covered: the per-environment scanning setting, task 090's config keys, network Deny at prod hardening, and the per-stamp verification scripts. Never remove the account-scope grant on ACME or any existing stamp from ebilling.

---

### DEF-035 — D-176: native forms still show Duplicate earlier-invoice detail

| Field | Value |
|---|---|
| **Status** | Fixed 2026-10-26 (task 122, live on dev, -Verify 0; merged into work/ebilling-r1). Was: decided 2026-10-22: fix (owner). Field-secure sprk_findingsjson (BFF read/write only, also closes DEF-029) and remove it from the submission form; Decision Records store the generic Duplicate sentence. New task after 090. |
| **Urgency** | medium |
| **Filed** | 2026-10-21 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2235 |

**Description**: 119's second adversarial pass found two native surfaces that still show the detail to anyone with Read on the row:
- the `sprk_invoicesubmission` main form, which binds `sprk_findingsjson`;
- the reject Decision Record, which copies plan sentences into `sprk_factsnapshot` (`InvoiceSubmissionAfterSteps.cs:1429`);
- the override and return Decision Records, which copy `reasons[].sentence` the same way (`SubmissionOverrideService.cs:1056`; found in 119 round 2, added 2026-10-21).

The BFF routes (`/review`, `/blocked`) are covered by 119.

---

### DEF-036 — Document profile app-only write skips the ParentLineage refusal

| Field | Value |
|---|---|
| **Status** | Handed to uac-r2 (their #2237; #2236 closed as duplicate). Whichever of 088 and #2237 merges second makes sure `sprk_restrictedbysubmission` is in the filtered set |
| **Urgency** | medium |
| **Filed** | 2026-10-22 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2237 (owner uac-r2; #2236 closed as duplicate) |

**Description**: Found by 088's adversarial pass, pre-existing. `DocumentProfileOutputMapper.BuildFields` (`DocumentProfileOutputMapper.cs:50-106`) maps every top-level property of the Document Profiler output to a `sprk_document` column of the same name. Two app-only writers use it, at `AppOnlyAnalysisService.cs:570` and `PublicContracts/DocumentProfileAi.cs:169`. Neither runs the `ParentLineage` app-only refusal that protects the access columns and, after 088, `sprk_restrictedbysubmission`. Fix options: run the refusal on the dictionary, or limit the mapper to an allowlist of profile columns.

---

### DEF-037 — /review shows a submission planted by a user-writable sprk_invoice link

| Field | Value |
|---|---|
| **Status** | Done (closed 2026-12-03): resolved by task 165a (1864e1ed69, on master). `InvoiceReviewReadService.ReadSubmissionAsync` reads only the invoice's OWN submission through `InvoiceBlockedHold.ReadOwnSubmissionAsync` (the id derived by `InvoiceIdFor`), so a planted link is never shown; the ArchTest `OwnSubmissionRuleSingleSourceTests` keeps every reader on that one rule |
| **Urgency** | medium |
| **Filed** | 2026-10-22 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2254 |

**Description**: Found by ontology-r1's 119 review; it dates from task 100. `InvoiceReviewReadService.ReadSubmissionAsync` takes the latest submission whose user-writable `sprk_invoice` points at the invoice, and has no planted-link check like `/blocked`'s (`SubmissionOverrideService.cs:458-459`). The D-176 gate still applies, so this is an integrity problem, not a disclosure. Fix: accept a submission only when `InvoiceIdFor(submission.Id)` equals the invoice id, with a must-fire test.

---

### DEF-038 — File store has no blob soft delete or versioning

| Field | Value |
|---|---|
| **Status** | Decided 2026-10-22: 30 days, all environments incl. dev; module change on task/ebill-2255-softdelete; applied on dev 2026-10-22 (091 §8.8); other environments get it through the stamp wiring (#2232) |
| **Urgency** | medium |
| **Filed** | 2026-10-22 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2255 |

**Description**: Raised by uac-r2 in the 091 review. `ebilling-file-store.bicep` leaves blob soft delete and versioning off, and the BFF identity can delete blobs (the 091 probe returned 202). A wrong delete of an invoice file cannot be recovered. Options: soft delete or versioning with retention in the module, at least for non-dev environments, with each environment's value coming in through the stamp wiring (#2232).

---
### DEF-039 — Rule-set firm-visibility columns are not refused to app-only generic writers

| Field | Value |
|---|---|
| **Status** | Done: PR #3848 (task 197) merged 83275cbe7e on 2026-12-07; issue closed |
| **Urgency** | medium |
| **Filed** | 2026-10-22 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2274 |

**Description**: Raised by uac-r2 in the 081 review. `sprk_ruleset.sprk_visibletofirms`, `sprk_scope` and `sprk_firm` decide which firm sees clause quotes (`GetFirmClauseAsync`), which has no consumer yet. When one lands, add the three columns to `InheritedAccessPermission.AccessColumns` with a must-fire test.

---
### DEF-040 — Creator-person schema script: a raced secure FAIL is not reported on re-run

| Field | Value |
|---|---|
| **Status** | Open: needs a design (legitimate stamps on a secured column cannot be told apart afterwards) |
| **Urgency** | low |
| **Filed** | 2026-10-22 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2280 |

**Description**: Raised by uac-r2 in the 081 re-check. `Set-ChildRecordCreatorPersonSchema.ps1` fails a run when a value lands between its count and the secure, but a re-run sees the column secured and exits 0; values written on columns secured before the gate existed are never counted. Dev was checked read-only (9 existing values, all app-user stamps).

---
### DEF-041 — Rule sets: 403 vs 404 reveals a Procedure-owned rule set exists

| Field | Value |
|---|---|
| **Status** | Open: known limit accepted by uac-r2; a uniform 404 if wanted |
| **Urgency** | low |
| **Filed** | 2026-10-22 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2284 |

**Description**: Raised by uac-r2 in the 081 round-2 re-check. A billing admin without Read on a Procedure gets 403 on its rule set where a missing set gives 404; the 409 procedure_owned answers reveal the same. The caller already holds the GUID and the billing-admin privilege.

---
### DEF-042 — Basic/Core User read sprk_ruleset and sprk_policy around the BFF Procedure Read gate

| Field | Value |
|---|---|
| **Status** | Open: OWNER decision on the issue (should Billing policy and rule-set rows be hidden from internal users using Dataverse directly?). ontology: Read on sprk_policy is intended (Console worklist outer link) and must stay; any fix is row scoping or a split |
| **Urgency** | medium |
| **Filed** | 2026-10-22 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2285 |

**Description**: Raised by uac-r2 in the 081 round-2 re-check; pre-existing. Spaarke Basic User holds prvReadsprk_ruleset and prvReadsprk_Policy at Deep, Spaarke Core User prvReadsprk_ruleset at Deep, so internal users read rule sets and policies in Dataverse whether or not they can Read the Procedure. UAC 191 covers flagged-external users only.

---

### DEF-043 — Duplicate detail after a line or subject re-point (fixed: number-only Duplicates show the generic sentence)

| Field | Value |
|---|---|
| **Status** | Fixed on work/ebilling-r1 (0bba46c1ba, b2f9c28e61), pending uac-r2 / ontology re-check; K1 below accepted as a fail-closed known limit |
| **Urgency** | low |
| **Filed** | 2026-10-23 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2294 |

**Description**: sprk_billingevent.sprk_invoice stays writable by generic paths (D-96's same-core re-attach). A line can also be moved within its core record by a person's run, or by a native edit from a user with Write. The fix, under uac-r2's decision:
- A Duplicate identified only by tracking number always shows the generic withheld sentence, on the worklist, /review and /blocked. The tracking-number lookup was removed.
- `duplicate.line_same_invoice` is judged by the caller's Read of the line's own invoice, inside the Signal's frozen core-record bound.
- Findings carrying the earlier invoice id keep the readability check.
- sprk_signal's regarding pair, its subject lookups and its core pair are refused to app-only generic writers.

K1 (ontology): a D-96 re-file across core records withholds line Duplicates permanently. It fails closed.

---|---|
| **Status** | Open: known limit accepted by ontology-r1 (F4(b) design); bounded by core record on write and read |
| **Urgency** | low |
| **Filed** | 2026-10-23 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2294 |

**Description**: sprk_billingevent.sprk_invoice is not refused to app-only generic writers, because D-96's detach/move/re-attach sequence writes it through generic paths. InvoiceFamilyCoreRecordGuard refuses a cross-core-record re-point, and DuplicatesShownAsync shows nothing when the invoice's core record differs from the Signal's frozen sprk_corerecordid. Residual: a generic re-point within the same core record means the Duplicate is judged in that invoice's submission's firm. Exploiting it also needs a tracking-number match there.

---
### DEF-044 — Stored file: ETag pin misses a reused staged blob

| Field | Value |
|---|---|
| **Status** | Fixed, merged into work at `1c581b33ae` (owner option B 2026-11-05; 1 adversarial pass, F1 fixed; filtered 6232/0). Not Closed until it is on master AND the L6 live check (Defender rescans an overwrite; notes 090 §14.3) passes on dev. It must be Closed before StoredFileReconcileJob is enabled anywhere |
| **Urgency** | medium |
| **Filed** | 2026-10-23 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2296 |

**Description**: Staging that reuses an existing blob doesn't write it, so its ETag is unchanged (StoredFileReconcileJob.cs:446-453, StoredFileService.cs:342). If a deterministic-id create is retried more than 24 h after staging, reconcile deletes the orphan, the retry reuses it, and the flip answers BlobMissing: the row stays not servable, with a refusal and an alert. DeleteStagedBlobAsync (null ifMatch) has the same gap. Fix: touch metadata on reuse; carry the ETag in StagedBlob and pin DeleteStagedBlobAsync.

**Fix on branch (option B, owner 2026-11-05)**: the prescribed "touch metadata" was rejected: any ETag-changing metadata call moves Last-Modified, Defender does not rescan metadata-only changes, so the scan rule (`StoredFileBlobs.ClassifyScan`: scan time >= Last-Modified) would hold the blob Pending for good. Instead, on reuse `StoredFileBlobs.StageAsync` rewrites the same verified bytes under `If-Match` on the existing blob's ETag (new `BlobGateway.OverwriteIfMatchAsync`): the ETag and Last-Modified move and Defender scans again, so a delete judged on the old ETag gets 412. `StagedBlob` carries the ETag; `DeleteStagedBlobAsync` and `DeleteStagedAsync` are pinned (412 = kept). `DeleteBlobForUndoAsync` is not pinned (its judgment is the row, not the blob). Details, evidence and live items: `notes/090-file-store-service.md` section 14.

---
### DEF-045 — Stored file: parent-gone pass doesn't check the blob path's parent

| Field | Value |
|---|---|
| **Status** | Open: defence in depth (uac-r2 090 round-2 K3); not reachable after F4 |
| **Urgency** | low |
| **Filed** | 2026-10-23 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2297 |

**Description**: StoredFileReconcileJob.cs:283-321 deletes the blob named by pathFile == row.Id without checking that pathParent is one of the gone lookups. Fix: also require row.Parents.Contains(pathParent) or ParentConfirmedGoneAsync(pathParent).

---
### DEF-046 — Deploy-EbillingFormsViews.ps1 navigation step crashes on dev

| Field | Value |
|---|---|
| **Status** | Done (master PR #3174, fbde7ef9a1, 2026-11-25 23:06Z; #2312 closed; a live full run still needs the owner's go). Was: fixed on work (merged caac9a518d from task/ebilling-def046 3c91bceba7: navigation anchors in the Invoice group, read-only preflight of both sitemaps, early refusal; Pester 49/0) |
| **Urgency** | medium |
| **Filed** | 2026-10-23 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2312 |

**Description**: A full run fails in step 3 (Navigation) with InsertAfter "The reference node is not a child of this node". The live sprk_MatterManagement sitemap has sprk_invoice in two areas. It fails after the forms/views steps and before publish. Fix: a deterministic anchor or an early refusal, and/or correct the sitemap (check first who added the second entry).

---
### DEF-047 — Uploaded invoices are not indexed (the invoice index is document-keyed)

| Field | Value |
|---|---|
| **Status** | Open: known limit of task 092 (K1) |
| **Urgency** | next-round |
| **Filed** | 2026-10-27 |
| **Source** | ebilling-r1 task 092 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2351 |

*(ID is provisional: other worktrees may allocate DEF-047 in parallel; renumber on merge.)*

**Description**: since 092 an upload (SPA or internal) is a Stored File, not a `sprk_document`. The `InvoiceIndexing` job is keyed by a document (`InvoiceIndexingJobHandler`), so `InvoiceSubmissionAfterSteps` skips it for uploads (logged). Since task 094 (owner K) no submission is indexed: a confirm or a Submit Invoice copies its source into a Stored File too, and the after-steps no longer take the job submitter. Per D-44 (second half) indexing takes no bytes from a Stored File. Fix: key the job on the invoice id and index the structured record for every invoice In Review.

**Fails without it**: invoice search and AI retrieval over invoices miss every uploaded invoice.

---

### DEF-048 — Field-secure sprk_invoicesubmission.sprk_document (owner OK)

| Field | Value |
|---|---|
| **Status** | Open: follow-up of task 094 fix round F1-1 |
| **Urgency** | next-round |
| **Filed** | 2026-10-28 |
| **Source** | ebilling-r1 task 094 adversarial review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2372 |

*(ID is provisional; renumber on merge.)*

**Description**: the BFF binds a source-document submission to the id derived from its document (`ExistingDocumentSubmissionIdFor`) at the job's snapshot read and in the persister, so a row whose `sprk_document` was changed after the intake fails closed (`document_unavailable`). The column is still writable by anyone with Write on the submission; field security (users may not update it) would refuse the change at write time.

**Entry-points**: `Services/Finance/Submission/SubmissionEvaluationOutcome.cs` (`SubmissionSnapshot.Read`); `Services/Finance/Submission/InvoiceSubmissionPersister.cs`; Dataverse column security on `sprk_invoicesubmission.sprk_document`.

**Fails without it**: a user with Write on a submission can strand it Failed by re-pointing its document.

---

### DEF-049 — Commit gate step 6 and the undo must key to the submission's own file ids before O-14 / 150

| Field | Value |
|---|---|
| **Status** | Open: precondition for O-14 and task 150 (task 094 uac K2 / addendum K3) |
| **Urgency** | next-round |
| **Filed** | 2026-10-28 |
| **Source** | ebilling-r1 task 094 review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2373 |

*(ID is provisional; renumber on merge.)*

**Description**: `SubmissionCommitGate` reads "the invoice's files" by the invoice: step 6 skips the re-run when any file of the invoice is Servable, and the undo deletes every file row of the invoice. Today those are the submission's own files. Once O-14 (files added to an invoice) or 150 (export files) put other Stored Files under an invoice, both must filter to the submission's file ids.

**Entry-points**: `Services/Finance/Submission/SubmissionCommitGate.cs` (`RunAsync` step 6, `CompensateAsync`); `Services/Finance/Files/StoredFileService.cs` (`ReadRowsForInvoiceAsync`).

**Fails without it**: after O-14 / 150 a Servable export file makes step 6 skip a new copy's re-run (a re-filed copy is served), and an undo deletes files that are not the submission's.

---

### DEF-055 — A failed job is redelivered without delay, so its delivery budget is spent at once (all handlers)

| Field | Value |
|---|---|
| **Status** | Done on work/ebilling-r1 at 6e9054434c (task iss025: scheduled re-send with back-off 1, 2, 4, 8 min capped at 15, logical attempt count, on sdap-jobs and sdap-communication; the communication HOLD final branch now fires); closes with the master PR |
| **Urgency** | next-round |
| **Filed** | 2026-11-06 |
| **Source** | ebilling-r1 task 095d-2b-1 fix round |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2600 |

*(ID is provisional; renumber on merge.)*

**Description**: `ServiceBusJobProcessor` abandons a message whose handler returned Failure, and the broker redelivers it at once. The five deliveries (`JobContract.MaxDeliveryCount`) therefore happen within moments, and a transient fault that lasts minutes dead-letters the message before it clears. It applies to every `IJobHandler`. Fix: complete the message and re-send it with a scheduled enqueue time (back-off by delivery count), keeping the final-delivery rule.

**Entry-points**: `Services/Jobs/ServiceBusJobProcessor.cs` (Failure outcome: abandon); `Services/Jobs/JobContract.cs` (`DeliveryCount`, `IsFinalDelivery`); `Services/Jobs/JobSubmissionService.cs`.

**Fails without it**: a transient dependency outage longer than a few seconds dead-letters the eBilling re-run job (and any other job whose handler returns Failure on a transient condition), leaving the invoice held until an operator replays it.

---

### DEF-054 — No operator path queues the Set firm rules re-run directly

| Field | Value |
|---|---|
| **Status** | Open: found in the task 095d-2b-1 fix round (adversarial access review) |
| **Urgency** | next-round |
| **Filed** | 2026-11-06 |
| **Source** | ebilling-r1 task 095d-2b-1 fix round |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2601 |

*(ID is provisional; renumber on merge.)*

**Description**: the re-run is queued only by the Set firm request (a first apply, or a repeat that names the same firm and is accepted). When that enqueue is lost (503 `incomplete`, failedStep `rerun`) and the repeat then answers 409 `changed` or `no_submission`, or when the re-run was refused and its cause is fixed, nothing queues it again and the invoice stays held. Fix: an operator-only path (script or authenticated admin endpoint) that enqueues the re-run job for a submission whose stored `rulesRerun` is pending, from the stored decision id. The job is idempotent (the re-run commits once), so a second enqueue is safe.

**Update (task 095d-2b-2 re-check, 2026-11-07)**: a repeat Set firm on a committed row (rules completed, `assignFirmRerun.state` not done) now queues the re-run job again, so a dead-lettered after-commit step can be finished from the same route (F4). A permanent Signal-step refusal after the commit (`Refused` in the job's after-commit steps) still leaves the row at state `committed`: decisions on the invoice stay refused as re-run pending until the data is repaired and the job is replayed, and the job's log now says so (K2). Check (g) reports such a row as "re-run committed, after-commit steps incomplete" (K3).

**Entry-points**: `Services/Finance/InvoiceAssignFirmService.cs` (`QueueRerunAsync`, `JudgeRepeatAsync`); `Services/Ai/Jobs/InvoiceSubmissionRerunJobHandler.cs` (`BuildJob`); `scripts/ebilling/Set-EbillingInvoiceFirmHoldColumn.ps1` (check (g)).

**Fails without it**: check (g) reports "recorded, re-run not done" with no supported action that clears it in those cases.

---

### DEF-067 — External callers: rows whose child chain exceeds N hops are withheld (N = 5)

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-11-10 |
| **Source** | ebilling-r1 task 130-0 F3b fix round 1; owner ruling EB-D-215 (uac-r2 condition C4) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2667 |

*(ID is provisional; renumber on merge.)*

**Description**: rows whose child-to-child chain exceeds 5 hops are withheld from external callers (fail closed). On a list, `truncated` is set. On tables with more than one parent edge this can withhold rows that are not invoice-linked, because any one undecidable edge makes the row undecidable. A service request in the chain counts as a hop. Each such row logs one `EXT-INVOICE-WALK-PAST-BOUND` warning (table, row id, hops walked, plane).

**Fix direction**: the deepest chain on dev is measured by a follow-up read-only query (uac-r2 condition C3, not a gate). If any firm-visible row exceeds the bound, raise `InvoiceLinks.MaxWalkHops` to that depth plus 1.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Infrastructure/ExternalAccess/InvoiceLinks.cs` (`MaxWalkHops`, `StepAsync`); `projects/ebilling-r1/notes/130-0-external-invoice-firm-rule.md` ("Fix round 1").

**Fails without it**: a row that has no invoice at all is hidden from a caller who should see it, if its chain is longer than the bound.

---

### DEF-070 — Invoice Review: no next/previous invoice in the dialog (owner review)

| Field | Value |
|---|---|
| **Status** | Delivered by task 195 (master #3274 at c55b9812d8; Console and page live on dev 2026-11-27). Close once owner checklist AA passes |
| **Urgency** | next-round |
| **Filed** | 2026-11-25 |
| **Source** | Owner review of the Invoice Review page on dev, 2026-11-25 (point 1 of 4; points 2-4 fixed on branch `task/ebilling-ir-review`) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3124 |

**Description**

The Invoice Review dialog opens one invoice and has no `<` `>` to move to the next or previous invoice of the worklist it was opened from. The page is launched with a single `invoiceId` and an optional `lineId`; the worklist launcher passes one invoice. The only "next" in the page is `nextToDecide`, which moves between lines of one invoice. Not in spec FR-31.

Failure without it: a reviewer working through a queue must close the dialog and open each next invoice from the worklist. No wrong data, no access effect.

**Entry-points**

- `src/solutions/InvoiceReview/src/services/launch.ts` (launch parameters)
- `src/client/shared/Spaarke.UI.Components/src/components/Worklist/openInvoiceReview.ts` (the launcher)
- `.claude/patterns/ui/record-modal-selection.md` (use `BrowseModal` with `nav` and `onBeforeNavigate`)

**Suggested fix** (if known)

The worklist passes its ordered invoice ids; the page hosts the review in `BrowseModal`, guards an unsaved decision or note with `onBeforeNavigate`, and keeps the line selection per invoice. Rebuild the Console bundle for the launcher change.

**Estimated effort**: 1-2 days
**Blockers**: none
**Related**: FR-31, ADR-050, tasks 108 and 112

---
### DEF-069 — Rule set main form: no command that opens the Rule Review page for that rule set (D-114, second half)

| Field | Value |
|---|---|
| **Status** | Done 2026-11-28: on master (#3339 c767c2a663), page + web resource live on dev via uac-r2 from 486146eb53, sprk_ruleset ribbon-only import applied and verified (scripts/ebilling/Deploy-EbillingRuleSetRibbon.ps1). Hand check: checklist AB |
| **Urgency** | next-round |
| **Filed** | 2026-11-25 |
| **Source** | Task 079 (owner chose the least-impact path, 2026-11-25; notes/079-wp3-deploy.md) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3112 |

**Description**

D-114 asked for two ways into the Rule Review page (`sprk_rulereviewpage`, task 077): a "Rule Review" entry in the Spaarke Administration sitemap and a command on the `sprk_ruleset` main form that opens the page for that rule set. Task 079 delivered the sitemap entry by script (2026-11-25) and did not build the form command, which needs ribbon XML on `sprk_ruleset` (its `RibbonDiff.xml` is empty today) plus a script function that calls `Xrm.Navigation.navigateTo` with the rule set id, and the page has to open that rule set directly when given an id (today `App.tsx` starts on the list; `openId` is set only by a click).

Failure without it: an administrator working on a rule set record has no way into its review from the record; they must go to Spaarke Administration > Rule Review and find the same rule set in the list again. No wrong data, no access effect.

**Entry-points**

- `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_RuleSet/RibbonDiff.xml` (empty)
- `src/solutions/RuleReview/src/App.tsx:51` (`openId` state; no URL parameter read)
- `.claude/skills/ribbon-edit/SKILL.md` (export/import of a temporary solution holding the entity's ribbon)
- Precedent for a code page opened with a record id: `docs/architecture/ASSISTANT-SURFACE-LAUNCH-MECHANISM.md`, `docs/standards/MODAL-DECISION-CRITERIA.md`

**Suggested fix** (if known)

Read a `ruleSetId` from the page's `data` parameter and open that rule set; add a form command (display rule: form, existing record) through the ribbon-edit procedure, imported with `scripts/Import-SolutionScoped.ps1` as a temporary solution holding only `sprk_ruleset`; sync the ribbon into SpaarkeMaster source.

**Estimated effort**: 0.5-1 day
**Blockers**: none
**Related**: D-114, task 077, task 079

---

### DEF-068 — Client resolver: `PolymorphicResolverService.ts` warns where it could refuse; consider refusing

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | someday |
| **Filed** | 2026-11-10 |
| **Source** | ebilling-r1 task 130-0 F3b fix round 1 review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2668 |

*(ID is provisional; renumber on merge.)*

**Description**: `PolymorphicResolverService.ts` (around lines 637-642) logs a warning where it could refuse the operation. Consider refusing instead.

**Fix direction**: return a refusal at that point and cover it with a test.

**Entry-points**: `src/client/shared/Spaarke.UI.Components/src/services/PolymorphicResolverService.ts` (around lines 637-645, the "No nav-prop" warning).

**Fails without it**: the call carries on after the warning instead of stopping.

---

### ISS-022 — Invoice indexing job selected the removed `sprk_invoice.sprk_document`

| Field | Value |
|---|---|
| **Status** | Done (2026-11-16). Fix #2846 (c88ed7105a) live on dev BFF f451e0874d; the dev index got task 152's fields; the sweep re-run indexed all 12 invoices (uac-r2: 12 "Indexed invoice" traces, 12 distinct invoices, no exceptions). #2844 closed |
| **Urgency** | now |
| **Filed** | 2026-11-15, by uac-r2 (its 30-minute gate on dev BFF aa7d6345f3) |
| **Source** | `InvoiceIndexingJobHandler` faulted on dev at 18:51:58Z |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2844 |

**Description**

Task 094 (merged 2026-10-27) removed `sprk_document` from the invoice, but `InvoiceIndexDocument.InvoiceColumns` still named it. Dataverse refuses a query that names a column the table does not have, so every invoice re-index has failed since then and invoice search went stale.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Jobs/Handlers/InvoiceIndexDocument.cs` (`InvoiceColumns`, `Read`, `ToSearchDocument`)

**Fix**

- Drop the column, and write `documentId` as null so a Merge clears old values. Nothing reads that field.
- Regression test: `tests/integration/regression/Issue2844_InvoiceIndexRemovedDocumentColumnTests.cs`, which fails on the old code.
- Guard: `tests/Spaarke.ArchTests/InvoiceIndexColumnsGuardTests.cs`. Every index column must exist in the SpaarkeMaster `Entity.xml`, with must-fire and must-not-fire controls.

**After deploy**

Re-index every `sprk_invoice` with modifiedon ≥ 2026-10-27 through the normal indexing job: `scripts/ebilling/Invoke-EbillingInvoiceReindexSweep.ps1 -Apply` (12 invoices on dev, dry run 2026-11-15). This writes to the dev search index, so it needs the owner's go here. Report the count and the result to uac-r2.

Done 2026-11-16 on the owner's go. The first `-Apply` was refused 401 with nothing sent, because the account had no Service Bus data role. The owner granted "Azure Service Bus Data Sender" on the dev namespace, and the retry queued 12 with 0 failed (correlation id `ebilling-iss022-sweep-20261116T005512Z`). uac-r2 was told before and after.

**Second fault (found 2026-11-16 by uac-r2's gate)**

With `sprk_document` gone, all 12 sweep jobs failed with a 400 from AI Search: `coreRecordType` is not on the index. The live dev `spaarke-invoices-index` predates task 152, which added 14 fields, all additive. `Deploy-AllIndexes.ps1 -Environment dev -Indexes invoices-index -VerifyOnly` reports 7 required fields missing. The checked-in `infrastructure/ai-search/spaarke-invoices-index.json` matches `InvoiceIndexDocument` (31 fields each), which 152's document-vs-JSON test already enforces. The index deploy was task 153's step, but 152's BFF code reached dev through master before it. The first fault hid this one, so invoice indexing on dev has not worked since 152 reached dev.

- Fix (needs the owner's go here; uac-r2 notified before and after): run `Deploy-AllIndexes.ps1 -Environment dev -Indexes invoices-index` (an in-place PUT, no recreate), then `-VerifyOnly`, then re-run the sweep.
- Guard for live vs code: no offline test can see the live index. uac-r2's post-deploy gate now runs `-VerifyOnly` across all indexes; the stronger place, inside `Deploy-BffApi.ps1`, is ISS-023 / #2849.
- Done 2026-11-16 ~01:16Z on the owner's go: the index PUT succeeded in place, `-VerifyOnly` passes, and the sweep re-run queued 12 with 0 failed (correlation `ebilling-iss022-sweep-20261116T011634Z`). uac-r2 confirmed all 12 ran clean: 12 handler traces for 12 distinct invoices, sum(itemCount) 12, no exceptions. The search dependency telemetry shows only 3 rows because it under-counts the SDK calls; the handler traces are the authoritative count.

**Known limits**

- K2: the guard checks the exported solution source, not live dev.
- K3: `documentId` is now always null. The index field and `InvoiceSearchDocument.DocumentId` could later be removed with a schema change.

---

### ISS-023 — BFF deploy should verify live AI Search indexes match their checked-in definitions

| Field | Value |
|---|---|
| **Status** | Open. Interim: uac-r2's post-deploy gate on dev runs `Deploy-AllIndexes.ps1 -VerifyOnly` (2026-11-16) |
| **Urgency** | next-round |
| **Filed** | 2026-11-16 |
| **Source** | ISS-022's second fault: the dev invoice index lacked task 152's fields while the BFF wrote them |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2849 |

**Description**

A BFF deploy can ship code that writes index fields the live index doesn't have. Task 152's code reached dev through master, but its additive fields waited for task 153's index deploy, so every invoice index write failed with a 400. Repo-side consistency is already tested; the gap is between the repo and the live service, which no offline test can see.

**Entry-points**

- `scripts/Deploy-BffApi.ps1`
- `scripts/ai-search/Deploy-AllIndexes.ps1 -Environment <env> -VerifyOnly` (read-only; exit 0 = pass, 6 = drift)

**Suggested fix**: call `-VerifyOnly` from `Deploy-BffApi.ps1` before the swap, with must-fire and must-not-fire controls.

**Estimated effort**: about half a day.
**Blockers**: none.
**Related**: ISS-022 / #2844; task 153.

---

### ISS-024 — Dev BFF selects `sprk_policyversion.sprk_rejectionreason`, which was never created on dev

| Field | Value |
|---|---|
| **Status** | Done on dev 2026-11-16 (owner "Yes, add both"; uac-r2 and ontology-r1 notified before and after): column created (Memo 2000, not secured), a read naming it returns 200; #2858 closed. SpaarkeMaster source sync is task 079 (the guard's pending list holds it) |
| **Urgency** | now |
| **Filed** | 2026-11-16 |
| **Source** | uac-r2's review of 130e-1 (the guard's pending entry said "Deployed"); confirmed by a read-only metadata GET (404) and the script's -WhatIf (would create 1) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2858 |

**Description**: task 077 (2026-10-18) added the column to `RuleSetService.VersionColumns`, but `Deploy-EbillingRuleRejectionReasonSchema.ps1` was never applied to dev (077 notes :91). The dev BFF (master ce6c241964) selects it, so every `VersionColumns` read (Rule Review, accept/reject, publish, copy-forward, the Procedure-version publish plan and redraft) fails on dev. This is the #2844 class. **Impact so far (uac-r2, App Insights):** no /rulesets requests on dev in 7 days, so no user has hit it yet. The dev "drafting 503" is unrelated (a package mismatch in POST /api/communications/draft, fixed by uac-r2's pending deploy). uac-r2 closed its duplicate #2857 in favour of #2858.

**Entry-points**: `RuleSetService.cs` (`VersionColumns`); `scripts/ebilling/Deploy-EbillingRuleRejectionReasonSchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -WhatIf`.

**Suggested fix**: apply the script on dev with the owner's go, then 079 syncs SpaarkeMaster. `PolicyVersionColumnsGuardTests` (130e-1) keeps it on the pending list until then.

**Estimated effort**: minutes. **Blockers**: owner go. **Related**: ISS-022 / #2844, ISS-023 / #2849, task 130e-1.

---

### ISS-025 — Job pipeline redelivers failed jobs back to back; repair jobs dead-letter during short outages

| Field | Value |
|---|---|
| **Status** | Done on work/ebilling-r1 at 6e9054434c (task iss025: scheduled re-send with back-off 1, 2, 4, 8 min capped at 15, logical attempt count, on sdap-jobs and sdap-communication; the communication HOLD final branch now fires); closes with the master PR |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | Opus adversarial review of task 084h-3 (`RecordProcedureDecisionJob`), finding 6 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2876 |

**Description**: `ServiceBusJobProcessor` abandons a failed job's message with no delay, so all `JobContract.MaxDeliveryCount` deliveries happen within seconds. A repair job (084h-3's `RecordProcedureDecisionJob`, ontology's `GateDecisionRecordJob`) that fails because Dataverse or Redis is down for a minute or more uses up every delivery and is dead-lettered as `MaxRetriesExceeded`; the decision is then recorded only if someone replays it by hand, and no resubmit tool exists. #2848 covers the missing dead-letter alert.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Jobs/ServiceBusJobProcessor.cs` (retry branch: `AbandonMessageAsync(args.Message, null, ...)`); `JobContract.MaxDeliveryCount`.

**Suggested fix**: on a retryable failure, complete and re-send with `ScheduledEnqueueTime` on an exponential backoff (or defer); add an operator resubmit tool by job type; coordinate with #2848.

**Estimated effort**: 1-2 days. **Blockers**: none. **Related**: #2848, ADR-004, task 084h-3.

---

### ISS-026 — RecordProcedures page has a `lint` script but no ESLint config, and is outside client-lint

| Field | Value |
|---|---|
| **Status** | Done on work/ebilling-r1 at dbbad24b09 (task iss015: InvoiceFiles, InvoiceReview, CreateInvoiceWizard, RuleReview and RecordProcedures under client-lint locally and in CI; 39 found, 2 fixed, 37 ratcheted); closes with the master PR |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | Sonnet review of task 084h-4 (found in passing; pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2877 |

**Description**: `src/solutions/RecordProcedures/package.json` declares `"lint": "eslint src --ext .ts,.tsx"`, but the folder has no ESLint config, so `npm run lint` cannot run, and `.github/workflows/client-lint.yml` does not list the page. Hooks-rule and unused-code mistakes in this page (seven wizards, the Procedures grid) reach master unchecked; 084h-4's review could not run lint at all.

**Entry-points**: `src/solutions/RecordProcedures/package.json:14`; `.github/workflows/client-lint.yml:30-34,64-68` (path lists); compare a listed page such as `src/solutions/Reporting/`.

**Suggested fix**: add the page to client-lint's shared config (the way Reporting and LegalWorkspace are covered), fix what it reports, and drop or repoint the local `lint` script. CI workflow edits are a hot path: coordinate with the CI owner.

**Estimated effort**: half a day (unknown finding count). **Blockers**: none. **Related**: task 084h-4.

---

### ISS-027 — RecordProcedures Reason boxes silently cut pasted text at 2,000 characters

| Field | Value |
|---|---|
| **Status** | Done in work (fbba523806, 2026-11-24); #2878 closes when it reaches master |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | Sonnet review of task 084h-4 (the Note box had the same flaw and was fixed in 084h-4's fix round; the Reason boxes are pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2878 |

**Description**: the Reason textareas set `maxLength={MAX_REASON_CHARS}`. A paste longer than 2,000 characters is truncated by the browser with no message, and the cut reason is saved as the Procedure change's reason; the user never learns part of it was lost.

**Entry-points**: `src/solutions/RecordProcedures/src/components/wizards/AssignProcedureWizard.tsx:417`, `ProcedureWizard.tsx:213`, `RuleWizard.tsx:300`.

**Suggested fix**: do what 084h-4 did for the Note box: remove `maxLength`, show a character counter, and let the existing validation hold Finish over the limit; test that a 2,600-character paste keeps all 2,600 characters and sends nothing.

**Estimated effort**: 1-2 hours. **Blockers**: merge 084h-4 first (same files). **Related**: task 084h-4.

---

### ISS-028 — Correction rows are not marked writer-only in the record table rules

| Field | Value |
|---|---|
| **Status** | Open (owner question: mark the table writer-only, or keep and guard) |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | Opus adversarial review of task 095f-2d2 (found in passing; pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2879 |

**Description**: `sprk_invoicecorrection`'s entry in `RecordTableRules` sets neither `CreatedOnlyByItsWriter` nor `GenericCreateOnlyRefused`, unlike `sprk_decisionrecord` and `sprk_signal`. The BFF's generic record create and update paths therefore accept this table, so a row (and, since 095f-2d2, its note) can be written outside `InvoiceCorrectionService`: a later update can change a note that EB-D-242 says the first writer keeps, and a generic create can add a row carrying a label, which pollutes the D-47/D-64 calibration data. The second part predates 095f-2d2.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.cs` (the `sprk_invoicecorrection` rule, ~line 437; compare the `CreatedOnlyByItsWriter = true` rules ~489-515); `InvoiceCorrectionNote.cs` (`CorrectionRowColumn` doc).

**Suggested fix**: set `CreatedOnlyByItsWriter = true` on the rule (check that no generic caller writes correction rows today), with a must-fire test on the create and update refusals; or, if a generic writer must stay, a writers guard like `InvoiceDecisionNoteWritersGuardTests`.

**Estimated effort**: 2-4 hours. **Blockers**: owner choice. **Related**: task 095f-2d2, EB-D-242, D-64.

---

### ISS-029 — Line decision repeat with other content answers 503 "repeat to complete", which can never complete

| Field | Value |
|---|---|
| **Status** | Done in work (5f75e3e930, 2026-11-24); #2880 closes when it reaches master |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | Opus adversarial review of task 095f-2d1 (extends existing behaviour for a changed reason or amount) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2880 |

**Description**: a line decision repeated with the same `decisionId` but another reason, amount or (since 095f-2d1) note is refused by the Decision Record writer as other content. The route answers 503 `ebilling.decision.incomplete` with `failedStep` `record` and the detail "Repeat the same decision ... to complete it", but repeating never succeeds. Each refused repeat:
- rewrites the line's reviewed fields;
- recalculates the invoice totals;
- skips that line's Signal close;
- counts a writer failure.

In a multi-line call whose earlier lines were recorded, the remaining lines take the new content, so the lines disagree. The shipped InvoiceReview client cannot reach this today (it mints a new `decisionId` per submit and its Repeat resends the exact request), but any other client or a future change can.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceLineDecisionService.cs` (the record loop, ~802-825, `Incomplete(..., "record", ...)`); `Api/Finance/InvoiceLineReviewEndpoints.cs` (route description); compare `ebilling.adjustment.id_reused`.

**Suggested fix**: map the writer's other-content refusal on a repeat to 409 (e.g. `ebilling.decision.id_reused`), checked before the line rewrite so nothing is written; keep 503 only for retryable faults.

**Estimated effort**: half a day. **Blockers**: none. **Related**: task 095f-2d1, 095f-2f (client).

---

### ISS-030 — A refused totals recalculation after an adjustment removal leaves the line deactivated and the totals stale

| Field | Value |
|---|---|
| **Status** | Done (task iss030, merged 46bd83d459) |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | 095f-2b build and Opus review (found in passing; pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2881 |

**Description**: the add path undoes its new adjustment row when the totals recalculation is refused, but the remove path does not. If the recalculation after a removal is refused, the adjustment line stays deactivated, the invoice totals stay stale (they still include the removed adjustment), and no undo runs. Since 095f-2b the removal's Decision Record and note are also never written, because every repeat hits the same deterministic refusal. The trigger is narrow: removing an adjustment raises the total, so the negative-total check cannot fire; it needs lines changed outside the lock, or a dry run that disagrees with the stored rows.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceAdjustmentService.cs` (remove path, ~1004-1007 at 22d4c29d36; compare the add path's undo).

**Suggested fix**: on a refused recalculation after the deactivation, reactivate the row in the same pattern the add path uses to undo, and answer the refusal; test both paths.

**Estimated effort**: 2-4 hours. **Blockers**: merge 095f-2b first (same file). **Related**: task 095f-2b.

---
### ISS-031 — A blocked Return can run after a stranded Override (and the reverse), leaving two conflicting decisions

| Field | Value |
|---|---|
| **Status** | Done (task iss031, merged ececf32dbd) |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | 095f-2ui round-1 re-check (Opus; found in passing; pre-existing server behaviour) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2882 |

**Description**: an Override writes its Decision Record and closes the open Signals as Acted before it releases the hold. If the release then fails (503 `ebilling.blocked.unavailable`, or 409 `ebilling.blocked.concurrent_change` after the retries), the invoice stays In Review and held. A Return sent now looks up a stored record only under its own decision id (`ReturnDecisionIdFor`), finds none, reads the open Signals (none are left, because the Override closed them) and goes ahead. The invoice ends up Returned to Firm while carrying an Override Decision Record and Signals closed by that Override. The reverse order (a stranded Return, then an Override) has the same gap. The 095f-2ui client now blocks the switch while it holds the page lock, but a reload, another tab or another reviewer still reaches it.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Finance/SubmissionOverrideService.cs`: the stored-record lookup at ~916-920 (it checks only the calling verb's id); the decision ids `OverrideDecisionIdFor` / `ReturnDecisionIdFor` at ~430-433.

**Suggested fix**: before deciding, look up the OTHER verb's stored record as well. If it exists, refuse with 409 (a new code, e.g. `ebilling.blocked.other_decision_pending`) and tell the caller to repeat that decision to finish it. Test both orders, plus a must-not-fire case where neither record exists.

**Estimated effort**: 3-5 hours. **Blockers**: none. **Related**: tasks 095f-2c, 095f-2ui.

---

### ISS-032 — An invoice decision stranded after its transition cannot be finished from Invoice Review once the wizard is closed

| Field | Value |
|---|---|
| **Status** | Done (task iss032; on master in #2904, merge commit fe51619cfc, 2026-11-18) |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | 095f-2ui round-1 re-check (Opus; found in passing; pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2883 |

**Description**: reject, return and approve make the status transition before they write the Decision Record and the after-steps. If a later step fails (503 incomplete, `failedStep` `record` or later), the invoice already shows Rejected, Returned or Approved. The open wizard can repeat the request, but once it is closed (or the page reloads), the page treats the invoice as decided and the wizard reopens read-only ("View decision"). Nothing in the UI then sends the repeat that writes the record and the note. The server's repeat would finish it; only the client has lost the path. The state is not visible to the reviewer.

**Entry-points**: `src/solutions/InvoiceReview/src/components/decision/DecideInvoiceAction.tsx` (`decided` and `decisionAccess`); `src/solutions/InvoiceReview/src/services/decisionModel.ts`; server: `InvoiceRejectReturnService.cs` (~539, transition before the record), `InvoiceApprovalService.cs`.

**Suggested fix**: let the approval-state read report "decision incomplete" (status changed, but no Decision Record yet for the decision id the server derives). The page then offers "Finish decision", which sends the repeat. Alternatively, have a repair job finish stranded decisions. Decide the approach with the 095f-2c known limits.

**Estimated effort**: 1 day (server signal + client affordance). **Blockers**: none. **Related**: tasks 095f-2a, 095f-2c, 095f-2ui.

---
### ISS-033 — RuleReview `assignmentPanelFirmPicker.test.ts` cannot start without a built shared library

| Field | Value |
|---|---|
| **Status** | Open (owner: ontology-r1, ontology 187) |
| **Urgency** | someday |
| **Filed** | 2026-11-17 |
| **Source** | 130e-2 build and review (found in passing; pre-existing since e9208abc5e) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2885 |

**Description**: the test mocks `@spaarke/ui-components` with `jest.mock(...)` but without `{ virtual: true }`. Jest resolves the real module first, so in a fresh worktree, where the shared library has no `dist`, the suite fails to start with "Cannot find module". The other RuleReview suites run. CI or a developer with a fresh checkout sees a red suite that has nothing to do with their change.

**Entry-points**: `src/solutions/RuleReview/src/__tests__/assignmentPanelFirmPicker.test.ts:15`.

**Suggested fix**: pass `{ virtual: true }` to the mock, or map the module in the package's Jest config the way the other suites get their stub. Check that the suite starts in a fresh worktree.

**Estimated effort**: under 1 hour. **Blockers**: none. **Related**: ontology 187 (#2754), task 130e-2.

---
### ISS-034 — No operator path for a blocked decision stranded by a decider who is gone

| Field | Value |
|---|---|
| **Status** | Done (EB-D-244; iss034a–d; on master in #2904, merge commit fe51619cfc, 2026-11-18) |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | iss031 review (Opus): made reachable by the ISS-031 guard |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2888 |

**Description**: suppose decider A's Override (or blocked Return) writes its Decision Record and then fails before it finishes, and A then leaves or loses the privilege. Today:
- nobody else can finish it: the stored-decider rule from 095f-2c answers 409 `decision_conflict`;
- since the ISS-031 guard, nobody can take the other verb either: 409 `other_decision_pending`;
- invoice-level decisions are refused while the hold is on.

The invoice stays held for good. Before ISS-031 the other verb was a wrong but working way out (it produced two conflicting decisions). Decision Records are append-only, and there is no admin route or script that finishes a stranded decision.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Finance/SubmissionOverrideService.cs` (the stored-decider check after the other-verb guard); `notes/095f-2c-override-blocked-return-notes.md` (the decider rule).

**Suggested fix (owner decides)**: (1) an admin "finish as operator" route that repeats the stranded decision from its stored record, with the operator recorded as a step; or (2) let any caller holding the same privilege finish another person's stranded decision from the stored text; or (3) an operator script. Option 1 keeps the audit trail clearest.

**Estimated effort**: 1 day. **Blockers**: owner decision. **Related**: ISS-031, task 095f-2c.

---

### ISS-035 — Invoice upload joins a repeated firmInvoiceNumber or poNumber field with a comma

| Field | Value |
|---|---|
| **Status** | Done in work (263aa4c674, 2026-11-24, task iss043); closes when it reaches master |
| **Urgency** | someday |
| **Filed** | 2026-11-17 |
| **Source** | 095f-2e2a review (Opus), found in passing |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2889 |

**Description**: the shared multipart reader (`InvoiceSubmissionHttp.ReadSubmissionFormAsync`, used by the internal upload routes and the external SPA route) reads `firmInvoiceNumber` and `poNumber` with `form[...].ToString()`, so a field sent twice becomes `"A,B"` and is validated and stored as one value. The invoice then gets a tracking number from `"A,B"` and does not match a later resubmission or Correction of `A`. The 095f-2e2a Correction fields already refuse a repeated field.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Api/Finance/InvoiceSubmissionHttp.cs:66-67`; `InvoiceSubmissionCorrectionFields.ReadForm` in `InvoiceSubmissionEndpoints.cs` (the "sent at most once" rule to reuse).

**Suggested fix**: refuse a repeated `firmInvoiceNumber` or `poNumber` with a field error. It touches the external route, so spa-r4 reviews it.

**Estimated effort**: 2 hours. **Blockers**: none. **Related**: task 095f-2e2a.

---

### ISS-036 — Invoice Review: open decision form may be hidden from screen readers when the hold clears under it

| Field | Value |
|---|---|
| **Status** | Not a browser bug (checked 2026-11-28); closes with the next push. The related real bug is ISS-058 |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | 095f-2e2b test-flake investigation (finishAsOperator.test.tsx) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2891 |

**Description**: when an open Override, blocked Return or Finish form stays open while a re-read clears the hold (iss034b round 1), its surface carries `aria-hidden="true"` in jsdom once the banner unmounts. If a browser does the same, a screen reader loses the form and its "saved in part: repeat it" message. Unconfirmed in a browser.

**Entry-points**: `src/solutions/InvoiceReview/src/components/decision/BlockedBanner.tsx`; `src/solutions/InvoiceReview/src/__tests__/finishAsOperator.test.tsx` ("re-read shows the hold gone").

**Outcome (2026-11-28)**: checked in a focused Chromium with the shared `FormModal` on a local page, through this exact sequence (busy submit, the banner unmounts, the error is shown): the open form is never aria-hidden and stays the active modal. The jsdom result is a test-environment artifact: Fluent's focus manager (tabster) hides every registered modal that is not the active one and activates a modal only on a focus event, which an unfocused document (jsdom, or a hidden browser pane) does not fire. In a focused browser 8 of 8 close-and-reopen patterns (keyed or not, 0 to 1500 ms apart) stayed visible; in an unfocused one, even a plain Fluent `Dialog` is hidden. The tests keep `hidden: true` for that reason (comment in `finishAsOperator.test.tsx` updated). The same check found a real, related bug: focus is lost to the page after a busy submit, filed and fixed as ISS-058.

**Suggested fix**: browser check on dev first; if it reproduces, keep the modal container mounted independently of the banner.

**Estimated effort**: half a day. **Blockers**: Invoice Review deployed to dev. **Related**: iss034b, 095f-2e2b.

---

### ISS-038 — Firm clause visibility for record-scoped billing rules must also check the base rule set

| Field | Value |
|---|---|
| **Status** | Done (PR 2902 merged to master e5da41db7a; ISS-039 is the write side) |
| **Urgency** | now |
| **Filed** | 2026-11-17 |
| **Source** | Opus adversarial review of task 135 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2896 |

**Description**

Per-record visibility uses both rule sets' flags (see uac-r2 thread). `RuleSetService.GetFirmClauseAsync` decides a record-scoped rule's firm clause from the record set's flag alone. It must also require the base rule's own set to be visible, through one shared helper that 135's per-record view also calls, with a source-scan guard. Without it a firm user can in some cases see clause text meant to stay internal (D-66, FR-28, EB-D-209). The fix goes to master on its own PR (it is live there); 135 waits for the helper.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Finance/RuleSetService.cs` (`ReadFirmClauseAsync`)

**Estimated effort**: half a day
**Related**: ISS-039 (write side), task 135

---

### ISS-039 — Record-scoped billing rule sets: one per base rule set, flag copied from the base

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-11-17 |
| **Source** | uac-r2 review of ISS-038 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2897 |

**Description**

Write side of ISS-038 (see uac-r2 thread). Record sets should be keyed (record, firm, base rule set) with the flag copied from the base set; not "most restrictive", which would retroactively hide rules already shown. Until then ISS-038's read helper is the enforcement point and existing data needs no repair.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Finance/Procedures/ProcedureAssignmentService.cs` (record rule set creation)

**Estimated effort**: 1-2 days
**Blockers**: ISS-038

---

### ISS-040 — Rule set visibility: native write hardening

| Field | Value |
|---|---|
| **Status** | In Progress (on master in #2904, fe51619cfc; applied to dev 2026-11-17, Verify PASS; closes when SpaarkeMaster 1.3.2.0 is released and imported) |
| **Urgency** | now |
| **Filed** | 2026-11-17 |
| **Source** | ISS-038 review; uac-r2 thread |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2901 |

**Description**

Every firm-visibility reader trusts `sprk_ruleset.sprk_visibletofirms`, so only the BFF paths that own it may change it (see uac-r2 thread). Field-secure the column: "Spaarke BFF-Managed Field Writers" (and System Administrator) read/create/update; "Spaarke BFF-Managed Field Readers" read only, so the form and the "Visible to Firms" view column still show it. Pinned by an ArchTest. The BFF writers (RuleSetService create and visibility update, ProcedureService type change, ProcedureAssignmentService record-set create) run as the app user, which is in the writers profile. A rule set created natively by anyone else keeps the default No.

**Entry-points**

- `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_ruleset/Entity.xml` (`sprk_visibletofirms`)
- `scripts/ebilling/Set-EbillingFindingsJsonFieldSecurity.ps1` (pattern)
- `tests/Spaarke.ArchTests/FindingsJsonFieldSecuredGuardTests.cs` (pattern)

**Suggested fix**: script + Entity.xml IsSecured 1 + guard; dev apply with the owner's typed OK and uac-r2 notices before and after.

**Estimated effort**: half a day
**Blockers**: none
**Related**: ISS-038 (#2896)

### ISS-041 — Stranded reject/return finished after a page reload sends no firm notice

| Field | Value |
|---|---|
| **Status** | Done on work (efab4736b6, task iss041); closes when the next master PR merges |
| **Urgency** | next-round |
| **Filed** | 2026-11-20 |
| **Source** | Adversarial review of task 132ui (finding 2) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2930 |

**Description**

A reject or return carrying the reviewer-confirmed notice can stop part way: a 503 `decision_incomplete`, or no answer. 132ui makes the "Finish decision…" banner repeat carry the notice from the page's in-memory lock. After a page reload the lock is gone, so the banner repeats only reason and note. The server answers `Decided` and enqueues without the notice (`InvoiceRejectReturnEndpoints.cs:121` uses the repeat's body), and the firm silently gets no email although the reviewer confirmed one.

**Entry-points**

- `src/solutions/InvoiceReview/src/components/decision/DecideInvoiceAction.tsx` (IncompleteDecisionBanner)
- `src/server/api/Sprk.Bff.Api/Api/Finance/InvoiceRejectReturnEndpoints.cs:121`
- `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceRejectReturnService.cs` (`CompleteOrNoOpAsync`)

**Suggested fix**: one of two options.
- (a) Client-only: the banner's finish form for a reject or return offers the Notify fields (draft route plus the 132ui NotifyStep).
- (b) Server: the first attempt stores the screened notice, and the finishing repeat uses it. This also covers a repeat from another tab.

**Estimated effort**: half a day for (a)
**Blockers**: none
**Related**: task 132ui, EB-D-258, #2930. Not a security issue.

---

### ISS-042 — Firm rejection findings show raw valuesRead keys (e.g. line.rate)

| Field | Value |
|---|---|
| **Status** | Done in work (1b756a83d3, 2026-11-24); #2933 closes when it reaches master |
| **Urgency** | next-round |
| **Filed** | 2026-11-20 |
| **Source** | Adversarial review of task 134 (found in passing, server side) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2933 |

**Description**

A rejected submission's firm outcome (130c) carries each rejecting finding's `valuesRead` as `{ name, value }`, and `name` is the raw internal key the rule read (for example `line.rate`, `FirmOutcomeScopeTests.cs:1365`). The SPA (134) shows the list as received, so a firm reads "line.rate: 650" instead of "Rate: 650". The data is firm-safe; the defect is presentation only.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Finance/FirmRejectionFindings.cs` (`ValueRead`, the parse at about line 288)
- `src/server/api/Sprk.Bff.Api/Services/Finance/FirmFindingsProjection.cs` (`FirmOutcomeValueRead`)
- `src/client/external-spa/src/components/ebilling/InvoiceOutcomeReport.tsx` (where the list is rendered)

**Suggested fix**: the projection maps each known key to a firm label from a closed table in code. An unknown key falls back to a generic label (or the entry is dropped), as `FirmRejectionReasonText` does. The client is not changed.

**Estimated effort**: half a day
**Blockers**: none
**Related**: tasks 130c and 134, #2933. Not a security issue.

### ISS-043 — Multipart upload routes answer a malformed body with 500 instead of 400

| Field | Value |
|---|---|
| **Status** | Done in work (263aa4c674, 2026-11-24, task iss043); closes when it reaches master |
| **Urgency** | next-round |
| **Filed** | 2026-11-23 |
| **Source** | Task 123 adversarial review, pass B (found in passing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2978 |

**Description**

Three existing multipart routes catch only `InvalidDataException` and `BadHttpRequestException` around `ReadFormAsync`. A malformed multipart body makes `ReadFormAsync` throw `System.IO.IOException`. The three inputs are a body with no closing boundary, truncated part headers, and a non-multipart body with a multipart content type. The exception reaches the global handler. The client gets 500 `server_error`, logged at Error, instead of the route's 400. Task 123's new upload route handles it (fix round 1).

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Api/Finance/InvoiceSubmissionHttp.cs:60`
- `src/server/api/Sprk.Bff.Api/Api/Finance/ProcedureEndpoints.cs:543`
- `src/server/api/Sprk.Bff.Api/Api/Finance/RateCardImportEndpoints.cs:385`

**Suggested fix**: add `IOException` to each route's 400 mapping, keeping the pass-through for a cancelled request. Add one regression test per route with a body that has no closing boundary.

**Estimated effort**: 1–2 hours
**Blockers**: none
**Related**: task 123 (`notes/123-invoice-supporting-file-upload.md`)

---

### ISS-044 — D-170 Signal close reads not-in-force policies without paging (stops past 5,000)

| Field | Value |
|---|---|
| **Status** | Done by spaarke-ontology-platform-r1 (DI-162): fixed on master by PR #3011 (merge 33d7c6a6ad), #2982 closed 2026-11-23. Id-cursor paging, no 5,000 cap; a truncated or failed read counts as a PolicyFailure. Follow-up cost item DI-164 #3014 (one Signal query per not-in-force policy). |
| **Urgency** | next-round |
| **Filed** | 2026-11-23 |
| **Source** | Task 117 adversarial review, pass A (found in passing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2982 |

**Description**

`SignalClosureService.ReadPoliciesNotInForceAsync` reads the Off and the Inactive policies with one `RetrieveMultipleAsync` each, with no paging and no `MoreRecords` check; `IGenericEntityService` does not page either. Once more than 5,000 policies are not in force, the rest never have their open Signals closed (D-170), silently. Task 117's sweep switches record rules Off on every core-record delete, so the count grows.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Signals/SignalClosureService.cs:200-216`
- `src/server/api/Sprk.Bff.Api/Services/Signals/SignalReevaluationJob.cs` (`ClosePoliciesNotInForceAsync`)

**Suggested fix**: page with the id cursor (as `SecureChildReconciliationJob.cs:1384`) and report a truncated read; consider limiting to policies that still have open Signals.

**Estimated effort**: half a day.
**Blockers**: none; ontology-r1 owns `Services/Signals/**`.
**Related**: D-170; task 117.

### ISS-045 — Invoice forms still show the retired extraction fields; PB-013 seed and verify script describe the deleted playbook

| Field | Value |
|---|---|
| **Status** | Fixed in work 96bcf65dbb, dev forms cleaned 2026-11-23; closes when the next eBilling master PR merges |
| **Urgency** | next-round |
| **Filed** | 2026-11-23 |
| **Source** | ontology-r1 review of #2992 (050b follow-up 3) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2997 |

**Description**

Task 050b deleted the legacy invoice extraction path, so nothing writes `sprk_invoice.sprk_extractionstatus` or `sprk_extractedjson` any more. Both columns are still on the invoice main and quick-create forms, so users see an "Extraction Status" that never changes. The PB-013 playbook seed and `Verify-Finance-Playbook.ps1` still describe the deleted extraction playbook. 050b notes §9 lists the rows, not the forms.

**Entry-points**

- `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Invoice/FormXml/main/{93aa1c69-0406-f111-8406-7c1e525abd8b}.xml` (+ `_managed`)
- `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Invoice/FormXml/quickCreate/{c5e5807d-e20c-f111-8342-7c1e520aa4df}.xml` (+ `_managed`)
- `scripts/seed-data/playbooks.json` (PB-013), `scripts/seed-data/Verify-Finance-Playbook.ps1`

**Suggested fix**: take both controls off both forms through 079's export-to-temp procedure and publish on dev with the owner's OK; drop PB-013 from the seed and verify script. Deleting the columns is a separate, destructive owner decision.

**Estimated effort**: half a day plus the dev form publish.
**Blockers**: the dev form change is a live step (owner OK).
**Related**: 050b, #2263.

### ISS-046 — Deploy-EbillingFormsViews.ps1 Section mode would delete the invoice main form's Batch quick view on re-run

| Field | Value |
|---|---|
| **Status** | Done in work/ebilling-r1 (task iss046, merge 234828cfb2; Sonnet review + fix round 1). #3001 closes when it reaches master |
| **Urgency** | next-round |
| **Filed** | 2026-11-23 |
| **Source** | Task 194 adversarial review, finding 7 (found in passing; pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3001 |

**Description**

In Section mode the forms script rebuilds `section_ebilling` from its `Cols` list and replaces the whole section, which drops the `qv_billingexport` "Batch" quick view that 151e added to the source and that no script creates. Once the 151e form is on an environment, a later run there silently removes the quick view.

**Entry-points**

- `scripts/ebilling/Deploy-EbillingFormsViews.ps1:350-352`, `:176-186`
- `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Invoice/FormXml/main/{93aa1c69-0406-f111-8406-7c1e525abd8b}.xml` (`qv_billingexport`)

**Suggested fix**: keep the existing section's non-managed cells (quick views, subgrids), or list the quick view; add a re-run test.

**Estimated effort**: half a day.
**Blockers**: none. Task 194 does not use the forms script for its removal.

### ISS-047 — Task-status drift check misreads iss-prefixed and hyphen-suffixed task ids

| Field | Value |
|---|---|
| **Status** | Done on work (219c0c6207, task iss047); closes when the next master PR merges |
| **Urgency** | next-round |
| **Filed** | 2026-11-24 |
| **Source** | Index tidy-up (2026-11-24): running `scripts/check-task-status-drift.ps1` on this project |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3042 |

**Description**

The status-first row pattern lets `[^\s|]+` take the letters of `iss028` as a marker and reads `028` as the id. So the `iss028` and `iss040` rows overwrite the real `028` and `040` rows, which gives a phantom status drift on 028 and 040. Ids with hyphenated suffixes (`084h-1`, `095f-2e2a`, `130-0`) match neither pattern, so their POMLs are reported as having no index row: 62 unpaired entries here, mostly phantoms. The check is the task-completion gate, and noise hides real drift. The 7 real drifts were resolved by hand on 2026-11-24:
- POML set to completed: 084d, 093, 113.
- 053: the POML is now in-progress, and its index marker is now 🔄 (the script reads 🟡 as done).
- 161: index marker now 🔄.

**Entry-points**

- `scripts/check-task-status-drift.ps1` around :134 (`$rowPattern`) and :146 (`$idFirstPattern`)
- `pwsh scripts/check-task-status-drift.ps1` on `work/ebilling-r1`

**Suggested fix**: forbid a letter right before the id (lookbehind), extend the id grammar to a letter prefix and hyphenated suffixes, add must-fire and must-not-fire cases, and compare `-All` parse counts before and after.

**Estimated effort**: half a day.
**Blockers**: none.
**Related**: the shared script is used by every project's task-execute Steps 10-11.

---

### ISS-049 — Chat document, visualization and SPE admin upload routes mishandle a broken multipart body

(ISS-048 is not used: the task id `iss048` was a checklist-Q fix, not an issue entry, and reusing the number would read as related.)

| Field | Value |
|---|---|
| **Status** | Done on work/ebilling-r1 at 7affeb4768 (task iss049: 400 for a broken body, 499 for an abandoned or reset upload, on all three routes); closes with the master PR |
| **Urgency** | next-round |
| **Filed** | 2026-11-24 |
| **Source** | Task iss043 Opus adversarial review (found in passing, outside Finance) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3057 |

**Description**

Task iss043 fixed the Finance multipart routes. Three routes elsewhere in the BFF still mishandle a broken upload body:
- `ChatDocumentEndpoints` and `VisualizationEndpoints` catch nothing around `ReadFormAsync`. A truncated multipart body throws `IOException`, which reaches the global handler: 500 logged at Error, instead of 400.
- The SPE admin upload catches every exception except `SdapProblemException`, including `OperationCanceledException`, so an abandoned upload is logged at Warning with a stack trace and answered 400.

Concrete failure: an authenticated caller who sends a truncated upload gets a server error, and the BFF logs an Error for a client fault.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Api/Ai/ChatDocumentEndpoints.cs:377`
- `src/server/api/Sprk.Bff.Api/Api/Ai/VisualizationEndpoints.cs:281`
- `src/server/api/Sprk.Bff.Api/Api/SpeAdmin/ContainerItemEndpoints.cs:1036-1039`
- Reference: the Finance routes after iss043 (`Api/Finance/InvoiceSubmissionHttp.cs`, `StoredFileEndpoints.cs`)

**Suggested fix**: the iss043 catch (`IOException` when the request is not cancelled and is not a connection reset, answering 400 and logging a Warning with type and HResult only) on the first two; add `and not OperationCanceledException` plus the request-token check to the SPE admin catch-all. One regression test per route with a body that has no closing boundary.

**Estimated effort**: 2–3 hours.
**Blockers**: none.
**Related**: task iss043, ISS-043 (#2978). `IFormFile`-bound routes are not affected. Not a security issue.

---

### ISS-054 — External-visibility registry: no marker for never-external reference tables outside the lineage (sprk_procedure, sprk_procedureversion)

| Field | Value |
|---|---|
| **Status** | Done 2026-12-02: master PR #3551 merged as 5c3fc5ea35 (uac-r2 passed a931269600; owner "Yes merge"), #3143 closed; reaches dev with the next BFF candidate. Was: fixed on work: both tables declared `ExternalMarker.HardDeny` in `SecureChildLineage.OutsideLineage` (the existing hard-deny kind of policy, rule set, Procedure assignment; not the communication-content Never set, so `RefusedContentTables` and the duplicate-list guard are unchanged); `ExternalVisibility` hides an outside-lineage HardDeny row as Hidden/HardDeny (was Undecided/UnknownTable; neither is ever visible, and UnknownTable is not transient, so no consumer behaves differently). uac-r2 decides the registry semantics on the PR. |
| **Urgency** | next-round |
| **Filed** | 2026-11-25 |
| **Source** | Task 189 (docs) model-vs-code check; option (c) agreed with uac-r2 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3143 |

**Description**

`sprk_procedure` and `sprk_procedureversion` sit outside the secure-child lineage, and the external-visibility registry declares no marker for them. Today this fails closed: `SecureChildLineage.ExternalMarkerOf` returns null, `ExternalVisibility` decides the row Undecided (`UnknownTable`), and every consumer treats Undecided as hidden. They cannot be added as `ExternalMarker.Never`, because there "Never" means communication content: the 191b duplicate-list ArchTest flags nine BFF types that name the Procedure tables, three unit tests pin the set, and `ExternalCallerCommunicationGuard.RefusedContentTables` is the same set. The concrete gap: the registry is meant to be the one map of never-external tables, and these two rely on the unknown-table default instead, so a consumer that reads the markers directly would not see them as never-external.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Access/SecureChildLineage.cs` (`OutsideLineage`, `ExternalMarkerOf`, `NeverExternalTables`)
- `src/server/api/Sprk.Bff.Api/Infrastructure/ExternalAccess/ExternalVisibility.cs` (`DecideAsync`)
- `tests/Spaarke.ArchTests/ExternalDocumentNarrowingGuardTests.cs`; `tests/unit/domain/Access/SecureChildLineageTests.cs`

**Suggested fix**: a separate "outside the lineage, never external, not communication content" marker, kept out of `RefusedContentTables` and the duplicate-list guard; declare both tables with it and test `ExternalMarkerOf` for both. Revisit with or after task 121.

**Estimated effort**: half a day, including the registry decision (uac-r2 reviews).
**Blockers**: the registry semantics decision (uac-r2).
**Related**: task 189, task 121. Not a security exposure (fails closed).

---

### ISS-053 — Nothing checks that duplicate detection stays off on the BFF job queues (ISS-025's retry copy relies on it)

| Field | Value |
|---|---|
| **Status** | Done (master PR #3155, 6a968b2a00, 2026-11-25; issue closed). Was: fixed on work (merged 2026-11-25 from task/ebilling-iss053 8b9d8c0aa6: ArchTest JobQueueDuplicateDetectionOffGuardTests, 8/0; jobs.md names it). Live stamps checked 2026-11-25 by customer-provisioning-orchestration-r1: ACME (the only live stamp) is false on all 7 queues; new stamps are covered by the Bicep guard (create-time property), so no per-run check. |
| **Urgency** | next-round |
| **Filed** | 2026-11-25 |
| **Source** | uac-r2 review of master PR #3084 (ISS-025), 2026-11-25 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3106 |

**Description**

ISS-025 (#2876, in #3084) retries a failed job by scheduling a copy of the same message with the same `MessageId`, then completing the original. That is safe only while Service Bus duplicate detection is off on the queues the BFF processors read (`sdap-jobs` via `ServiceBusJobProcessor`, `sdap-communication` via `CommunicationJobProcessor`). With it on, the broker silently drops the copy inside the detection window, the original is already completed, and the job is lost with no dead-letter and no log.

Today the rule is prose only (`JobSubmissionService.cs` comment, `.claude/constraints/jobs.md`). `infrastructure/bicep/modules/service-bus.bicep:42` sets `requiresDuplicateDetection: false` for every queue it creates (customer stamps take the queue list from `customer.bicep:90-93`), but no test pins that value, and the property is create-time only, so a later edit would only reach new stamps, where nothing would notice. uac-r2 confirmed dev live, read-only: False on both queues (max delivery 10). `sprk-provisioning-jobs` has it True on purpose, but no BFF processor reads that queue.

**Entry-points**

- `infrastructure/bicep/modules/service-bus.bicep:36-48` (the queue resource)
- `infrastructure/bicep/customer.bicep:90-93` (stamp queue list)
- `src/server/api/Sprk.Bff.Api/Services/Jobs/JobMessageRetry.cs`, `JobSubmissionService.cs` (the assumption)
- Precedent for a live check: `scripts/provisioning-prereqs/prereqs.yaml:671-689` (asserts the opposite value on `sprk-provisioning-jobs`)

**Suggested fix** (enforcement ladder, root CLAUDE.md §16)

A source-scan ArchTest that fails when the queue resource in `service-bus.bicep` sets `requiresDuplicateDetection` to anything but `false` (must-fire control: a fixture with `true`; must-not-fire: the real file), plus a read-only prereq/verify recipe for stamps that reads the live value on `sdap-jobs` and `sdap-communication` (like the `sprk-provisioning-jobs` recipe). customer-provisioning-orchestration-r1 owns the stamp side.

**Estimated effort**: 2-4 hours
**Blockers**: none
**Related**: ISS-025 (#2876), DEF-055 (#2600), ADR-004, customer-provisioning-orchestration-r1

---

### ISS-052 — The SPA "Invoice received" screen has no link to the invoice or its record

| Field | Value |
|---|---|
| **Status** | Done on work/ebilling-r1 at 45e2db2bb8 (task iss052: Open invoice / Open record on the result screen, resume view and record modal; the external status route returns the invoice id only for an Accepted invoice the caller may see; uac-r2 PASS. Fixed in passing: the firm-facing Rejected bar no longer shows the raw reason code); closes with the master PR |
| **Urgency** | now |
| **Filed** | 2026-11-24 |
| **Source** | Owner checklist Q (2026-11-24): "the 'invoice received' should have navigation to the Invoice and to the related record (e.g., project or matter)" |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3082 |

**Description**

After a firm submits an invoice in the external SPA, the result screen ("Invoice received", then Accepted / Rejected / Failed) shows the status, the tracking number and the outcome report, but offers no way to open the invoice or the matter / project / work assignment it was filed against. The same is true of the resume view (`/invoices/submit?submissionId=`) and of the record modal's Submit invoice action. The firm has to leave the screen and find both by hand. The SPA already opens either by id (`useOpenRecord`; `intakeSuccess.tsx` does this for a new service request). The BFF's external status route already returns the core record (`InvoiceSubmissionView.CoreRecord`); the invoice id is read but `[JsonIgnore]`d.

**Entry-points**

- `src/client/shared/Spaarke.UI.Components/src/components/InvoiceSubmission/InvoiceSubmissionOutcome.tsx`, `InvoiceSubmissionWizard.tsx`, `types.ts` (`InvoiceSubmissionStatusView`)
- `src/client/external-spa/src/pages/InvoiceSubmitPage.tsx`, `src/client/external-spa/src/components/record/actions/SubmitInvoiceAction.tsx`
- `src/client/external-spa/src/components/detail/RecordOpener.tsx` (`useOpenRecord`), `src/client/external-spa/src/intake/intakeSuccess.tsx`
- `src/server/api/Sprk.Bff.Api/Services/Finance/Submission/InvoiceSubmissionContracts.cs` (`InvoiceSubmissionView.InvoiceId`), `Api/ExternalAccess/ExternalInvoiceSubmissionEndpoints.cs` (`GetAsync`)

**Suggested fix**: optional open-invoice / open-record callbacks on the shared result screen, wired in the SPA to `useOpenRecord`; the external status route returns the invoice id only for an Accepted submission whose invoice the caller may see under the existing predicate. Task iss052.

**Estimated effort**: half a day. **Blockers**: none. **Related**: FR-17, FR-38 (SPA invoice detail), D-70; uac-r2 reviews the route change, spa-r4 gets a copy.

---
### ISS-051 — Resolved UTBMS codes are never written to the Invoice Line code lookups

| Field | Value |
|---|---|
| **Status** | Done on work/ebilling-r1 at be99e31311 (task iss051: every writer of a resolved code also sets the lookup; backfill scripts/ebilling/Backfill-EbillingLineCodeLookups.ps1 report run 2026-11-24: 80 open-invoice lines, 139 slots; -Apply and the re-index sweep wait for the owner's OK); closes with the master PR |
| **Urgency** | now |
| **Filed** | 2026-11-24 |
| **Source** | Owner checklist Q (invoice INV-123.1.1 on MAT-000113): read-only check of the created lines on dev |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3080 |

**Description**

FR-04 gives `sprk_billingevent` UTBMS task / activity / expense code lookups (`sprk_taskcode`, `sprk_activitycode`, `sprk_expensecode`) next to the as-billed text. The coding step (FR-22) resolves a code per line and stores it only in the `coding` member of `sprk_extractionconfidence`. No BFF code writes the three lookups: 0 lines on dev have one, including the 42 lines of the checklist-Q invoice, whose coding JSON says Coded (e.g. expense E118). Readers of the lookups therefore never see the resolved code. `ApExportService.CodeAsync` falls back to the firm's as-billed text, so the AP export sends what the firm typed, not the resolved code, and a line with no as-billed code exports nothing. `InvoiceIndexDocument` indexes the lookups (`LineTaskCode` and the others), so the invoice index has no codes. The Invoice Review page reads the JSON, so the page itself is not affected.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Finance/Submission/InvoiceSubmissionPersister.cs` (~1820, as-billed text only; ~2109 coding JSON)
- `src/server/api/Sprk.Bff.Api/Services/Finance/ApExportService.cs:1287` (`CodeAsync`)
- `src/server/api/Sprk.Bff.Api/Services/Jobs/Handlers/InvoiceIndexDocument.cs:42-44`
- Line-decision code corrections (`InvoiceLineDecisionService` ~1486): check whether a corrected code updates the lookup

**Suggested fix**: write the lookups when the line is persisted (resolve code + code set to the `sprk_billingcode` row; an unresolvable code leaves the lookup empty and keeps the finding), and update them when a reviewer corrects a code; or make export and index read the coding JSON. Decide by checking how `sprk_billingcode` rows are keyed and which readers exist.

**Estimated effort**: half a day to a day. **Blockers**: none. **Related**: FR-04, FR-22, FR-30, D-56.

---
### ISS-050 — Line-decision lock expires after 2 minutes while a 1,000-line call can still be writing

| Field | Value |
|---|---|
| **Status** | Done on work (7da8f29320, task iss050); closes when the next master PR merges. The 1,000-line duration on dev is still not measured |
| **Urgency** | next-round |
| **Filed** | 2026-11-24 |
| **Source** | Task iss029 Opus adversarial review (found in passing, pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3059 |

**Description**

A line-decision call holds the invoice's processing lock for a fixed 2 minutes and never renews it. One call can cover up to 1,000 lines (Accept all Clean), and the record step writes one Decision Record per line with several Dataverse round trips each. If a large call outlives the lock, a second reviewer's decision can write a line the bulk call already updated but has not recorded; the bulk call then records "accept" on a line that shows Reduced, so line and record disagree. The real duration of a 1,000-line call on dev is not measured.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceLineDecisionService.cs:194` (`MaxLinesPerRequest`), `:210` (`LockDuration`), `:315` (acquire), the record loop (~843)
- The approval path shares the lock (`RunAsync`)

**Suggested fix**: measure a 1,000-line Accept all Clean on dev; then renew the lock per record chunk, size it to the call, or cap lines per call to what fits.

**Estimated effort**: half a day plus the measurement.
**Blockers**: none.
**Related**: task iss029 (its pre-check relies on the lock between check and write). Not a security issue.

---

### ISS-055 — SprkModal browse nav drops keyboard focus when the pressed button becomes disabled at either end

| Field | Value |
|---|---|
| **Status** | Done 2026-11-28: on master (#3339), live on dev (Console run 46198671270, pages from 486146eb53). Hand check: checklist AB |
| **Urgency** | next-round |
| **Filed** | 2026-11-26 |
| **Source** | Task 195 adversarial review (2026-11-26), finding 4 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3262 |

**Description**

In the shared `SprkModal` header nav group, the previous/next button the user just pressed becomes `disabled` when the move reaches the first or last record, while it still has focus. Chrome and Edge then move focus to the document body, so a keyboard or screen-reader user who reaches either end loses their place in the dialog. Every `nav` consumer is affected (BrowseModal, WizardShell browse, task 195's Invoice Review modal). Task 195 works around it locally in `InvoiceReviewModal` (after a move, focus the other enabled nav button) because it may not edit `SprkModal`.

**Entry-points**

- `src/client/shared/Spaarke.UI.Components/src/components/SprkModal/SprkModal.tsx:401` (`disabled={nav.disabled || nav.index <= 0}`) and `:414` (`disabled={nav.disabled || nav.index >= nav.total - 1}`)
- `src/client/shared/Spaarke.UI.Components/src/components/Worklist/InvoiceReviewModal.tsx` (the local workaround to remove once fixed)

**Suggested fix**

After `onNavigate`, if the focused nav button is now disabled, move focus to the other nav button (or the title or close); or use `aria-disabled` so the button keeps focus. Hypothesis only.

**Estimated effort**: 1-2 hours with tests.
**Blockers**: none. Stale open PR #1293 also edits `SprkModal.tsx`.
**Related**: ADR-050; ebilling task 195. Owner of `SprkModal`: the modal-system / ontology area.

---

### ISS-056 — Billing Decision Records on secure matters are not shared inline (DI-178)

| Field | Value |
|---|---|
| **Status** | Done (PR #3290 merged to master 2026-11-27, merge commit 6f4d7bc7e4; not yet on dev) |
| **Urgency** | now |
| **Filed** | 2026-11-26 (by ontology-r1 as DI-178; taken by ebilling-r1 the same day, owner go) |
| **Source** | PR #3270 review (ontology task 225). Fix: PR #3290 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3276 |

**Description**

PR #3270 made the decision commit route share a new secure-child Decision Record inline. The billing entry points (`BillingDecisionRecorder.RecordAsync` and `RecordProcedureAsync`) do not, so on a secure matter the matter's sharees cannot read an Invoice Review or Procedure decision's record until the secure-child reconcile runs (up to about 2 minutes).

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Finance/BillingDecisionRecorder.cs:165` and `:185`
- Reference: `src/server/api/Sprk.Bff.Api/Services/Signals/DecisionCommitService.cs` `ShareSecureRecordAsync` (#3270)

**Suggested fix**

After each write, call `SecureChildShareSynchronizer.SyncChildAsync` for the one record when it was written Secure-team-owned or already existed. Use app-only access and `CancellationToken.None`. Log a fault and never fail the decision. The recorder is a singleton and the synchronizer is scoped, so resolve it in a fresh scope.

**Estimated effort**: half a day with tests.
**Blockers**: none (#3270 merged 2026-11-26 at 77433e5660).
**Related**: ontology D-229, D-106; branch `fix/ebilling-3276-billing-dr-inline-share`; uac-r2 reviews.

---

### ISS-057 — Create Invoice wizard: the launch record is not locked in record context

| Field | Value |
|---|---|
| **Status** | Done 2026-11-28: on master (#3339), page sprk_createinvoicewizard live on dev from 486146eb53 (uac-r2). Hand check: checklist AB |
| **Urgency** | next-round |
| **Filed** | 2026-11-28 |
| **Source** | Owner UAT on dev 2026-11-28 (relayed by ontology-r1): matter form > Billing tab > + New Invoice |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3334 |

**Description**: the form launch sends `entityType`/`entityId` (secure_child_ribbon.js `WIZARDS.sprk_invoice`) and `useWizardPageBootstrap` sets `lockAssociation`, but `CreateInvoiceWizard` passed the record to `InvoiceSubmissionWizard` only as `initialRecord`, so the Record step still showed (a one-item searchable list). The owner wants the record fixed in record context.

**Entry-points**: `src/client/shared/Spaarke.UI.Components/src/components/CreateInvoiceWizard/CreateInvoiceWizard.tsx` (the `lockedRecord` prop).

**Fix**: pass `lockedRecord` when `lockAssociation` (no Record step; the wizard opens on the File step). Tests updated; 9 fail without the fix.

**Estimated effort**: done. **Blockers**: none. **Related**: tasks 052, 095f; DEF-071, DEF-072.

---

### DEF-071 — Create Invoice: no Console Get Started / Quick Start entry and no in-app launch

| Field | Value |
|---|---|
| **Status** | Done 2026-11-28: on master (#3339), Console live on dev (runs 46194474779, 46198671270). Hand check: checklist AB |
| **Urgency** | next-round |
| **Filed** | 2026-11-28 |
| **Source** | Owner UAT on dev 2026-11-28 (relayed by ontology-r1) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3335 |

**Description**: the owner wants "Create Invoice" in the Console's Get Started / Quick Start, opened in-app (ADR-050). The card list is in SpaarkeAi `ContextPaneController.tsx` and `QuickStartModal.tsx`; `Wizard/InAppWizardHost.tsx` has no case for `sprk_createinvoicewizard` (the `sprk_createtodowizard` case is the pattern). With no record context the Record step should offer a lookup, not a first-page list. Failure without it: an invoice can be started only from a record form.

**Entry-points**: `src/solutions/SpaarkeAi/src/**/ContextPaneController.tsx`, `QuickStartModal.tsx`; `src/client/shared/Spaarke.UI.Components/src/components/Wizard/InAppWizardHost.tsx`; `InvoiceSubmission/InvoiceSubmissionWizard.tsx` (record step).

**Estimated effort**: 1-2 days with tests; Console redeploy. **Blockers**: none. **Related**: ISS-057, ADR-050.

---

### DEF-072 — Create Invoice: a record with no linked firm fails only at submit

| Field | Value |
|---|---|
| **Status** | Delivered: merged 2026-11-29 (PR #3348, e14c0dab84), live on dev (Console run 46207638756; `sprk_createinvoicewizard` deployed by uac-r2 2026-11-29). Close #3336 once owner checklist AC passes. |
| **Urgency** | next-round |
| **Filed** | 2026-11-28 |
| **Source** | Owner UAT on dev 2026-11-28 (relayed by ontology-r1) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3336 |

**Description**: with no firm linked to the record, the wizard lets the user upload and fill the details, then fails at submit with `NO_FIRM_LINKED` (`internalInvoiceSubmission.ts`). The server accepts only a firm assigned to the record (D-106). The owner wants the user able to choose a firm.

**Options**: (1) show the no-firm state before the upload, with what to do, and no new write path; (2) link a firm from inside the wizard through the existing record-firm assignment path, then continue (a new write from the wizard; uac-r2 reviews the access).

**Entry-points**: `internalInvoiceSubmission.ts` (`NO_FIRM_LINKED`); `InvoiceSubmissionService.SubmitAsync`.

**Estimated effort**: (1) half a day; (2) 1-2 days plus review. **Blockers**: owner decision. **Related**: D-106, ISS-057.

---

### ISS-058 — FormModal / ConfirmModal: keyboard focus is lost to the page after a busy submit that keeps the modal open

| Field | Value |
|---|---|
| **Status** | Done 2026-11-28: on master (#3345, 486146eb53), live on dev (Console run 46198671270, pages from 486146eb53). Hand check: checklist AB |
| **Urgency** | next-round |
| **Filed** | 2026-11-28 |
| **Source** | ISS-036 browser check (focused Chromium, 2026-11-28) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3343 |

**Description**: `FormModal` and `ConfirmModal` disable the pressed Save / Confirm while `busy`. A real browser moves focus to `<body>` when the focused button is disabled, and nothing brought it back when the host cleared `busy` and kept the modal open (a refusal, a 503, "saved in part: repeat it"). A keyboard or screen-reader user was left outside the form. Same class as ISS-055 (#3262). Affects every consumer that keeps the modal open after a failed submit, Invoice Review's decision forms included.

**Entry-points**: `src/client/shared/Spaarke.UI.Components/src/components/SprkModal/presets/FormModal.tsx`, `ConfirmModal.tsx`, new `presets/useFocusAfterBusy.ts`; `utils/focusReturn.ts` (`scheduleFocusReturn`, reused).

**Fix**: when `busy` goes from true to false and the modal is still open, focus goes back to the primary button (Cancel when the primary is disabled), only when focus was lost, through `scheduleFocusReturn`. Review round 1 (one Opus pass, no F1): the return is skipped when the document has no focus (the user moved to another frame while busy), the render-time ref write was removed, and the two tests that could not fail were replaced (a spy proves no return is scheduled for a closing form; a busy-again test proves the pending return is cancelled); each guard now has a test that fails without it. Known limit (K): focus returns to Save, not to a field the server refused. Buttons keep `disabled`, so consumers' `toBeDisabled` assertions are unchanged. Tests: `presets/__tests__/useFocusAfterBusy.test.tsx` (3 must-fire tests fail without the hook, 3 must-not-fire pass); verified in Chromium (focus back on Send after the error).

**Estimated effort**: done. **Blockers**: none. **Related**: ISS-036, ISS-055, ADR-050.

---

### ISS-059 — SprkModal: the return to the opener on close can take focus from another frame

| Field | Value |
|---|---|
| **Status** | Done 2026-12-02: master #3530 (merge c43da8bf07; fix 1e37e456c0 + lint 3b682c6c55); #3344 closed. The real cause was `focusReturn.ts` `topPageFocus`: any focused iframe on the top page counted as free, so a framed surface took focus from a sibling frame or from a real element in an ancestor document. The suggested `!doc.hasFocus()` in SprkModal's isKept would have changed nothing in a frame (isKept is read only while the frame holds focus) and, in a top-level page, would skip the return whenever the browser window lacks focus. Opus review: no fix-now finding; K2 a cross-origin ancestor frame now ends the retries ('unreadable') where the old rule took focus (no Dataverse host is cross-origin); K1 the behind-the-dialog exemption applies only in the top document (no path found) |
| **Urgency** | next-round |
| **Filed** | 2026-11-28 |
| **Source** | Found in passing by the ISS-058 review (Opus, 2026-11-28) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3344 |

**Description**: `SprkModal`'s `restoreFocusToOpener` treats `<body>` as "focus lost" without checking `doc.hasFocus()`. When a host closes the modal after an async step while the user is in another frame (the Console modal around an embedded page), the return focuses the opener in the unfocused frame and takes focus from the user. ISS-058's hook has the guard; this one does not.

**Entry-points**: `src/client/shared/Spaarke.UI.Components/src/components/SprkModal/SprkModal.tsx` (`restoreFocusToOpener`, `isKept`); `presets/useFocusAfterBusy.ts` (the guard).

**Suggested fix**: add `!doc.hasFocus() ||` to that `isKept`; the SprkModal focus-return tests then need a focused-window mock (jsdom turns `hasFocus()` false on blur) and a must-not-fire test for an unfocused document.

**Estimated effort**: 1-2 hours. **Blockers**: none. **Related**: ISS-058, ISS-055.

---

### ISS-060 — Create Invoice: the project record list always fails (wrong column names), so the Record step says "Some of your records could not be loaded"

| Field | Value |
|---|---|
| **Status** | Delivered: master #3369 (673a698312, fix 7513b3eb46); live on dev with the 2026-11-30 page deploy. Close once owner checklist AC passes |
| **Urgency** | now |
| **Filed** | 2026-11-29 |
| **Source** | Owner test of checklist AB/AC (Console Quick Start → Create Invoice), 2026-11-29; cause found by running the wizard's queries on dev |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3363 |

**Description**: `CORE_KINDS.project` in `internalInvoiceSubmission.ts` reads `sprk_project` with `name: 'sprk_name'` and `number: 'sprk_referencenumber'`. Neither column exists on `sprk_project` (dev: `0x80060888 Could not find a property named 'sprk_name'`); the table's columns are `sprk_projectname` and `sprk_projectnumber` (its primary name). The project query therefore fails on every load, `loadRecords` marks the list partial, and every user sees "Some of your records could not be loaded, so this list is incomplete" while no project is ever listed. Matter and work assignment queries succeed.

**Entry-points**: `src/client/shared/Spaarke.UI.Components/src/components/CreateInvoiceWizard/internalInvoiceSubmission.ts:97-104` (`CORE_KINDS.project`), `:682-719` (`readRecords`, `loadRecords`).

**Suggested fix**: `name: 'sprk_projectname'`, `number: 'sprk_projectnumber'`, plus a test that pins the three tables' column names to the schema (Entity.xml) so a wrong name fails the build. Ships with DEF-073 (the list itself goes away where the lookup exists).

**Estimated effort**: 1 hour. **Blockers**: none. **Related**: DEF-071, DEF-073.

---

### DEF-073 — Create Invoice: use the side-pane lookup for the record and the firm, and make an added firm the Billing firm

| Field | Value |
|---|---|
| **Status** | Delivered: master #3369 (673a698312; 41458f55ab, 211fa94470, 841f6a64ec); live on dev (BFF 5d7286a9bb, wizard page 2026-11-30). Close once owner checklist AC passes |
| **Urgency** | now |
| **Filed** | 2026-11-29 |
| **Source** | Owner feedback on checklists AB and AC, 2026-11-29 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3364 |

**Description**: Owner direction:
1. The Record step shows both "Choose a record" (the Dataverse side-pane lookup) and a "Find a record" search with a radio list. The list does not scale (thousands of records); where the lookup is available (Console, model-driven forms) the step offers the lookup only.
2. "Add a law firm…" opens an in-wizard search list. It must use the same side-pane lookup pattern (over law firms) where Xrm is available; the server's add route still decides (refusals unchanged).
3. A firm added through the wizard is written to Assigned Law Firm 1 (`sprk_assignedlawfirm1`) but not to Billing firm (`sprk_billingfirm`). The owner wants it set as the Billing firm too (when the record has none).

**Entry-points**: `InvoiceSubmissionWizard.tsx` (Record step ~:880-1010, `renderFirmGate`), `InvoiceSubmission/RecordFirmAddPanel.tsx`, `CreateInvoiceWizard/CreateInvoiceWizard.tsx:227` (`createInvoiceRecordLookup`), `InAppWizardHost.tsx:396`; server `Services/Finance/CoreRecordFirmAssignmentService.cs:232-233,745` (slot write), `Api/Finance/CoreRecordFirmEndpoints.cs:59`.

**Suggested fix**: (1) render the list only when no `lookupRecord` is supplied; (2) a `lookupFirm` prop built on `Xrm.Utility.lookupObjects` over `account` with the same law-firm filter as `GET /api/finance/firms`, the in-panel search kept only for hosts without Xrm; (3) the add route also sets `sprk_billingfirm` in the same conditional write when it is empty (never overwrites), uac-r2 reviews (route behaviour on a core record).

**Estimated effort**: 1-2 days. **Blockers**: none. **Related**: DEF-072, ISS-060, 095g.

---

### ISS-061 — Create Invoice from a record form shows two title bars (the platform dialog and the wizard's own)

| Field | Value |
|---|---|
| **Status** | Delivered: master #3369 (673a698312, fix 05ca46f71d); live on dev with the 2026-11-30 page deploy. Close once owner checklist AE (from a record form) passes |
| **Urgency** | next-round |
| **Filed** | 2026-11-29 |
| **Source** | Owner test of checklist AB, 2026-11-29 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3365 |

**Description**: "+ New Invoice" on a matter's Billing tab opens `sprk_createinvoicewizard` through `Xrm.Navigation.navigateTo` (target 2, `sprk_secure_child_ribbon.js:127,232`). The platform dialog draws its white title bar ("Create Invoice", with its own ×) and the wizard inside draws a second header ("Create New Invoice", with another ×). The white platform chrome cannot be themed from a ribbon launch (`.claude/patterns/ui/record-modal-selection.md`), but the duplicate inner header and second close button are ours.

**Entry-points**: `src/solutions/CreateInvoiceWizard/src/main.tsx:17` (`embedded`), the WizardShell header, `sprk_secure_child_ribbon.js:127,232`; compare the other form-launched wizards (`sprk_wizard_commands.js`).

**Suggested fix**: in the dialog host, drop the wizard's own title bar and × (the platform supplies both), matching how the other form-launched wizards behave; check Create Matter first so all form launches match.

**Estimated effort**: half a day. **Blockers**: none. **Related**: DEF-071, ADR-050.

---

### ISS-062 — Create Invoice: the user waits about 2 minutes on the result screen after Submit

| Field | Value |
|---|---|
| **Status** | Delivered (owner option a, close the wizard while it processes): master #3408 (65c8f8c2bd); live on dev 2026-11-30 17:17Z. Close once owner checklist AE passes |
| **Urgency** | next-round |
| **Filed** | 2026-11-29 |
| **Source** | Owner test of checklist AC, 2026-11-29 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3366 |

**Description**: The submit route answers 202 quickly; the wizard then polls the submission every 2 s (`InvoiceSubmissionOutcome.tsx:46`) until a terminal state, so the user sits on the result screen while extraction (Content Understanding), UTBMS coding and rule evaluation run in `InvoiceSubmissionProcessingJobHandler`. The owner measured about 2 minutes. Not yet known: how the time splits between the queue wait, extraction, coding and evaluation.

**Entry-points**: `InvoiceSubmissionOutcome.tsx:46`, `Services/Finance/InvoiceSubmissionService.cs:794,867,1539`, `Services/Jobs/Handlers/InvoiceSubmissionProcessingJobHandler.cs`.

**Suggested fix**: first measure the stages on dev (App Insights per stage); then either shorten the slow stage or let the user close the wizard once the submission is Received ("Processing — you'll be notified"), with the invoice listed as Processing.

**Estimated effort**: half a day to measure; fix unknown. **Blockers**: none. **Related**: 161 (pipeline timings), task 132 notifications.

**Measured 2026-11-30** (App Insights `spe-insights-dev-67e2xz`, the owner's test submission 67ca0eca, INV-12345.1, 42 lines, 29 Nov 15:39Z):

| Stage | Time | Note |
|---|---|---|
| Submit (POST, 202) | 1.7 s | 15:39:36.6 |
| Queue wait | ~0 s | job started 15:39:38.35 |
| Setup before extraction | ~7 s | to the first Content Understanding poll at 15:39:45 |
| Content Understanding | ~36 s | 15:39:45 → 15:40:21; polls every 2 s until 15:39:59, then the service's `Retry-After` made the client wait ~22 s (`ContentUnderstandingClient.PollAsync` honours it, capped at 30 s) |
| Mapping, code set, routing | ~7 s | 15:40:21 → 15:40:28 |
| Line coding (`invoice-line-code`, gpt-4o-mini) | ~10 s | 2 chunks of up to 25 lines, run one after the other: 6.3 s + 3.4 s |
| Evaluation and commit | < 1 s | "steps 1-5" at 15:40:38.97 |
| After-commit steps | ~9 s | Signals, Decision Record, index enqueue, approvers, notification; terminal status written LAST (D-130 a) |
| **Total, submit → terminal** | **~72 s** | job 69.9 s |

The wizard polled every 2 s for 20 s, then at 15:40:34 and 15:40:49 (the browser throttled its timer, most likely because the page was in the background); it showed the result at 15:40:49, 1 s after completion. Other dev runs since 23 Nov: 18 s, 27 s, 37 s, 66 s (job time). The owner's "about 2 minutes" likely includes the upload before Submit.

Options (owner's choice): (a) let the user close the wizard once the submission is Received ("Processing — you'll be notified"); the biggest win, independent of speed. (b) Code the chunks in parallel (~3 s here, more on long invoices). (c) Cap the service's `Retry-After` lower while polling (up to ~20 s here; risks throttling). (d) Move work out of the after-commit steps (~9 s), which conflicts with D-130 a's "terminal last" rule.

**Fix, 2026-11-30 (owner chose a, "Close early + notify")**: client only. `InvoiceSubmissionWizard` takes `processingNote` and `processingCloseLabel`; while the status is not final the button reads the processing label and the outcome shows the note (`InvoiceResultCloseButton`, `InvoiceSubmissionOutcome`). The internal Create Invoice wizard passes "You can close this now… you'll get a notification in the app (the bell)…" and **Close**; the firm portal keeps its defaults. The bell is task 095b's `SubmissionOutcomeNotifier`, which already fires on every final status. Independent review (Sonnet): no fix-now finding. Known limits, accepted:
- K1: a linked submission whose after-commit steps keep failing, or whose commit is refused to the last delivery, stays Processing with an admin-attention note and no bell (`InvoiceSubmissionProcessingJobHandler` `LeaveLinkedSubmissionAsync` and the final transient path). Before the fix the screen showed Processing forever in the same case; now the user who closed hears nothing. Rare; the admin note is the recovery path.
- K2: no bell when `sprk_createdbyperson` is empty (the caller's sign-in maps to no single enabled Dataverse user) or the bell write fails (Warning log).
- K3: whether the bell is visible in the Spaarke Console host is checked by the owner (checklist AE).
- K5: the from-email submit (`SubmitInvoiceFromEmail.tsx`) renders the outcome directly and keeps the default caption; correct, just worded differently.

---

### DEF-074 — Invoice Review: command bar and record header like a standard record, the shared grid, one indicator column

| Field | Value |
|---|---|
| **Status** | Delivered: master #3394 (8945615fc6) + column fix #3413 (9bf61cb93d); live on dev 2026-11-30. Close once owner checklist AD passes |
| **Urgency** | now |
| **Filed** | 2026-11-29 |
| **Source** | Owner feedback on checklist AA, 2026-11-29 (screenshots of Invoice Review and a Project form) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3367 |

**Description**: Owner direction for the Invoice Review page:
1. Invoice actions (Decide invoice…, Submit corrected invoice…, Accept all clean lines, Correct an invoice value…, Add line…) move from the footer into a command bar at the top, above a record header laid out like a standard Spaarke record (title, then key fields), using the shared UI components.
2. The lines grid uses the shared grid component where possible, so it gets the standard functions (sort, filter).
3. The per-cell indicator icons (low-confidence mark after each value, roster warning, AI observation) make the grid busy: one first column shows whatever indicators apply to the row.

**Entry-points**: `src/solutions/InvoiceReview/src/components/InvoiceReviewPage.tsx` (header :968-1012, footer :1134-1160), `LinesGrid.tsx` (local Fluent grid :173-319; icons :114-135, :222-240), `decision/DecideInvoiceAction.tsx`, `decision/SubmitCorrectedInvoiceAction.tsx`; shared `RecordCommandBar`, `HeaderToolbar`, `RecordHeader/RecordHeaderShell.tsx`, `DataGrid` (`rowSource` page loader, `DataGrid.tsx:236-250`); `.claude/patterns/ui/record-header-composition.md`.

**Suggested fix**: a design note first (which shared header and command bar; whether the shared `DataGrid` with a `rowSource` and a grid config can carry the lines with row ticks and the status/findings renderers, or what it lacks), then a task. Keep the pane, the PDF view and the count cards.

**Estimated effort**: 3-5 days. **Blockers**: none. **Related**: task 195 (modal and browse), D-58 (prototype layout, superseded where the owner now differs).

---

### DEF-075 — Retire the legacy FinanceExtraction playbook (PB-013): dev rows and the AI content package

| Field | Value |
|---|---|
| **Status** | Done 2026-11-30 (#3368 closed). Seed set fixed and merged (dacfce0d3b, in master via #3369 at 673a698312). ACME: playbook deleted by provisioning-r1 with the owner's OK (2026-11-29; read-back 404 for the playbook and its node). New stamps: the dev L2 (API + worker) was redeployed from d9df7b56e6 (contains 673a698312), all checks passed. Dev: owner "delete if not needed"; a reference check found nothing else using it (no analysis, binding or other 1:N row), so playbook 1e657651… was deleted 2026-11-30 01:06:33Z (HTTP 204), node bb62553e removed by cascade (read-back 404 for both), uac-r2 notified before and after. Shared actions Extract Entities and Calculate Values and skill Invoice Processing kept |
| **Urgency** | now |
| **Filed** | 2026-11-29 |
| **Source** | Owner answer on checklist P, 2026-11-29 ("remove them, and make sure they do not go to other customer environments") |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3368 |

**Description**: 050b removed every code reader of the legacy extraction playbook `FinanceExtraction` (PB-013, "Finance Invoice Processing"), but the playbook still exists on dev and still ships in the AI content package that provisioning seeds onto customer stamps (#3251): the playbook row, its canvas, its node, and its action and skill associations. The export allow-list still describes it as "offered in the playbook picker", so a stamp user can pick a playbook that no longer has a working pipeline behind it.

**Entry-points**: `scripts/seed-data/ai-content/sprk_analysisplaybook.json:55-68`, `sprk_analysisplaybook.canvas.json:10`, `sprk_playbooknode.json:310`, `associations/sprk_analysisplaybook_action.json:10-11`, `associations/sprk_playbook_skill.json:9`, `Export-AiContent.ps1:91`; `infra/dataverse/sprk_analysistool-invoice-extractor-row.json` (the INVEXT tool, check for other users first); `scripts/seed-data/playbooks.json`; dev row `sprk_analysisplaybook` 1e657651-9308-f111-8407-7c1e520aa4df.

**Suggested fix**: remove PB-013 and its node, canvas and associations from the package and the export allow-list (coordinate with provisioning-r1, owner of the package); keep shared actions and skills that other playbooks use; on dev, delete the playbook and its node after a listed confirmation (or deactivate if a delete is refused). The INVEXT tool row goes too if nothing else references it.

**Estimated effort**: half a day. **Blockers**: provisioning-r1 agrees the package change. **Related**: 050b, #3251.

---

### DEF-076 — DataGrid: rowSource with inline column definitions (no configId)

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | someday |
| **Filed** | 2026-11-30 |
| **Source** | DEF-074 design, section B (`notes/def074-invoice-review-layout.md`), and the DEF-074 adversarial review finding 7 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3392 |

**Description**: the shared `DataGrid` cannot host a list whose rows come from a BFF read model. Even with `rowSource` it requires a `sprk_gridconfiguration` (`configId`) and loads entity metadata through `IDataverseClient`, and its columns are Dataverse logical names. It also ignores column filters with `rowSource`, has no controlled selection or decidable-row rule, no row-click or highlighted-row callback, and always draws its own header card and footer. So Invoice Review's lines grid (DEF-074) stays a local Fluent `DataGrid`: it reuses the shared `HeaderCellContent` for sort and filter but keeps its own comparators, filter predicate and selection. Failure mode: each BFF-read-model grid repeats this code and drifts from the shared grid's look.

**Entry-points**: `src/client/shared/Spaarke.UI.Components/src/components/DataGrid/DataGrid.tsx` (~:136, :240-241, :1086-1119, :1280, :1392, :1859-1863, :1971-2015, :2158-2164); `src/solutions/InvoiceReview/src/components/LinesGrid.tsx`; `src/solutions/InvoiceReview/src/services/reviewModel.ts` (`sortLines`, `applyColumnFilters`).

**Suggested fix**: inline column definitions with `rowSource` and no `configId`; filters applied to `rowSource` rows; controlled selection with a decidable predicate; a row-click / highlighted-row callback; a host option to hide the header card and footer. Then move the lines grid onto it.

**Estimated effort**: 2-3 days. **Blockers**: none. **Related**: DEF-074 #3367.

---

### ISS-063 — Finance summary reads spend snapshots that nothing writes

| Field | Value |
|---|---|
| **Status** | Done: task 198, PR #3886 merged 935a483025 on 2026-12-07; issue closed |
| **Urgency** | now |
| **Filed** | 2026-12-06 |
| **Source** | ebilling-r1 task 197 scoping (retiring the SpendSnapshotGeneration job, #2641) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3832 |

**Description**: `FinanceSummaryService` builds a matter's summary from the latest `sprk_spendsnapshot` ToDate row. With none, it returns "no financial data" and skips the signals and recent-invoices reads. Nothing writes snapshots: no code enqueues the job, and task 197 retires it. Dev has 2 rows (2026-10-03). Failure mode: for almost every matter, the summary route, the Copilot tool `spaarke_get_matter_finance` and the matter summary workflow report no financial data even when approved invoices exist. Where an old row exists, they show figures from before the approve-record rule (165b-4).

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Finance/FinanceSummaryService.cs` (`ReadFinanceDataAsync`, `QueryLatestToDateSnapshotAsync`); callers `Api/Finance/FinanceEndpoints.cs:596`, `Api/Mcp/LegalOperations/Finance/GetMatterFinanceTool.cs`, `Services/Ai/Workflows/MatterSummaryWorkflow.cs`.

**Suggested fix**: read the summary from the shared counted reader or from the matter rollup fields (`FinanceRollupService`), not from snapshots; ontology-r1 reviews the spend semantics (D-103, EB-D-208).

Also: nothing calls `FinanceSummaryService.InvalidateSummaryAsync` (the retired job never did either; corrected 2026-12-06), so a cached summary refreshes only when its TTL ends (default 5 minutes). The fix should decide whether the rollup path invalidates it.

**Estimated effort**: half a day to a day with tests. **Blockers**: none. **Related**: #2641, task 197.

---
### ISS-064 — Older docs still describe the retired spend snapshot job

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | someday |
| **Filed** | 2026-12-06 |
| **Source** | ebilling-r1 task 197 adversarial review, finding 3 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3847 |

**Description**: task 197 retired the `SpendSnapshotGeneration` job, `SpendSnapshotService` and `SignalEvaluationService`, and fixed `finance-intelligence-architecture.md` and `jobs-architecture.md`. Older docs and two role-config reason strings still describe them as live. Failure mode: a developer enqueues the job type (it dead-letters as NoHandler) or expects snapshots and spend signals to stay current.

**Entry-points**: `docs/architecture/sdap-overview.md:280`; `docs/architecture/sdap-workspace-integration-patterns.md:139`; `schema-additions-alternate-keys.md:64-65,134`; `schema-corrections.md:241`; finance guides (grep `SpendSnapshot` in `docs/guides`); `infrastructure/dataverse/charts/README.md` (:95, :211, :221, :270, :323); `docs/architecture/multi-environment-portability-strategy.md:145` (`sprk_BudgetWarningPercentage`, no reader since task 197); `config/secure-record-owner-role.json:140,148` (reason text; change it in a uac-r2-reviewed role-config change).

**Suggested fix**: one docs pass marking each mention retired, with a pointer to ISS-063 (#3832).

**Estimated effort**: 1-2 hours. **Blockers**: none. **Related**: #2641, #3832, task 197.

---

### ISS-065 — Monthly spend buckets use the stored UTC value of a user-local invoice date

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-07 |
| **Source** | ebilling-r1 task 198 adversarial review, finding 4 (found in passing; pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3859 |

**Description**: `sprk_invoice.sprk_invoicedate` is a date-only column with User Local behaviour (`Behavior` 1 in Entity.xml), so Dataverse stores the user's local midnight as a UTC instant. `FinanceRollupService` buckets current-month, prior-month and monthly spend on that UTC value's `yyyy-MM`. Since task 198 the finance summary uses the same buckets. Failure mode: a user east of UTC enters or corrects an invoice date of 1 November. It is stored as 31 October (for example 14:00Z at UTC+10) and counted as October spend, so current-month spend, prior-month spend, velocity and the monthly series are wrong for that invoice. Server-written dates at UTC midnight are not affected. The rollup and the summary agree, so both are wrong the same way.

**Entry-points**: `src/server/api/Sprk.Bff.Api/Services/Finance/FinanceRollupService.cs` (the month bucketing loop, ~428-440, `invoiceDate.Value.ToString("yyyy-MM")`); `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Invoice/Entity.xml` (`sprk_invoicedate`, `<Behavior>1</Behavior>`, `<Format>date</Format>`).

**Suggested fix**: change the column's behaviour to Date Only (Behavior 2; `CanChangeDateTimeBehavior` is 1, and the change is one-way), or bucket on the date as entered. Check which writers set the column (submission/extraction, review corrections) before choosing. ontology-r1 reviews, since the rollup feeds its Signals.

**Estimated effort**: half a day with tests and a schema change. **Blockers**: none. **Related**: task 198, #3832.

---

### ISS-066 — VisualHost charts ignore dark mode (react-charting reads Fluent v8 theme)

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-07 |
| **Source** | ebilling-r1 task 200 adversarial review, finding 8, and the chart-theme bridge built for it (found in passing; VisualHost belongs to another project) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3921 |

**Description**: `@spaarke/visuals` charts (BarChart, LineChart, DonutChart and the rest) wrap `@fluentui/react-charting` v5. It styles through Fluent v8 `styled()` and reads its theme from the v8 Customizer context or the global default light theme, never from the Fluent v9 `FluentProvider`. Failure mode: under a dark or high-contrast v9 theme, VisualHost's axis text, gridlines and tooltip keep v8 light colours (axis text #323130), which can be unreadable on a dark background. Task 200 added an opt-in `ChartThemeBridge` to `@spaarke/visuals` (commit 12a4023f65, PR #3915). It is a v8 `ThemeProvider` with a `createTheme` palette mapped to v9 token CSS variables, and renders no DOM. Only RecordSection uses it so far.

**Entry-points**:
- `src/client/shared/Spaarke.Visuals/src/components/ChartThemeBridge.tsx` (the bridge).
- `src/client/shared/Spaarke.Visuals/src/components/BarChart.tsx` (wraps VerticalBarChart).
- `src/client/pcf/VisualHost/control` (the host that would wrap its charts).
- `src/client/pcf/RecordSection/control/TimelineFieldCell.tsx` (reference usage).

**Suggested fix**: wrap VisualHost's chart rendering in `ChartThemeBridge`, or make the bridge the default inside `@spaarke/visuals` once VisualHost's owner agrees. Then check light, dark and high contrast in the browser, including whether SVG `fill="var(--token)"` bar colours resolve.

**Estimated effort**: 2–4 hours, including a visual check. **Blockers**: none: the bridge reached master with PR #3915 (merged 2026-12-09, e5c2fe84e9). **Related**: ADR-012, ADR-021, PR #3915.

---

### ISS-067 — Invoice create builder is invisible to the owner census (computed table name)

| Field | Value |
|---|---|
| **Status** | Open (blocked on the spaarke-data-onboarding-r1 master PR) |
| **Urgency** | next-round |
| **Filed** | 2026-12-08 |
| **Source** | spaarke-data-onboarding-r1 task 014 (commit dbca49b552): its census scanner fix found this create and listed the file in the new `ComputedTableBaseline` ratchet; agreed with that session 2026-12-08 that the entry lands with their PR and we remove it after |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3934 |

**Description**: `InvoiceLifecycleService.BuildInvoiceCreateRequest` builds its `sprk_invoice` create as `new Entity(invoice.LogicalName, invoice.Id)`. Before task 014, the owner-assignment census read that member access as an unrelated const and never saw the create. Failure mode: the census can neither see nor check this create path. Its owner comes only from the caller: InvoiceSubmissionPersister applies the resolver's owner to the invoice before the build. A second caller could create an owner-less invoice with no guard failing. There is no gap today, because the persister is the only caller and refuses an unresolved owner before the transaction. Naming the table alone would not clear the census. sprk_invoice is a child table, so the file must then be named, and it cannot be an UnscannedWriter because it never calls the resolver. So it becomes an OwnerSeam.

**Entry-points**:
- `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceLifecycleService.cs`, `BuildInvoiceCreateRequest`
- `src/server/api/Sprk.Bff.Api/Services/Finance/Submission/InvoiceSubmissionPersister.cs`: `owner.ApplyTo(invoice)` in the invoice builder, then `_lifecycle.BuildInvoiceCreateRequest(invoice, initial)`
- `tests/Spaarke.ArchTests/RecordOwnerAssignmentCensusTests.cs`: `ComputedTableBaseline`, `OwnerSeams`, `Refusal`, as they land with the data-onboarding PR
- Test callers that build without an owner, such as `tests/integration/data-mutation/Ebilling/ApExportWorld.cs`

**Suggested fix**: one PR after the data-onboarding PR merges:
1. Name the table as `InvoiceReviewService.InvoiceEntity`.
2. Refuse a row without `ownerid` (`throw new InvalidOperationException(... refusing to create ...)`), with a seeded proof.
3. Add `OwnerSeam("InvoiceLifecycleService.cs", "BuildInvoiceCreateRequest", Refusal)`.
4. Fix the test callers.
5. Delete the baseline entry.

**Estimated effort**: 2–3 hours. **Blockers**: the spaarke-data-onboarding-r1 master PR (it adds the census rule and the baseline). **Related**: ADR-002, ebilling-r1 tasks 014 and 049 part C.

---

### ISS-068 — To Do Generation Rule 4 creates an "Invoice Pending" to-do for every In Review invoice

| Field | Value |
|---|---|
| **Status** | Done — task 202, PR #3942 merged 20dc923205 (2026-12-08); closing approvers' to-dos after review follows as task 202b (owner "Yes, close them") |
| **Urgency** | next-round |
| **Filed** | 2026-12-08 |
| **Source** | Found in passing while answering spaarke-data-onboarding-r1's import-volume check (ontology-r1 Q4 list) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3935 |

**Description**: `TodoGenerationService` Rule 4 ("Pending invoices") creates a `sprk_todo` titled "Invoice Pending: {name}" for every `sprk_invoice` with statecode 0 and statuscode 1. Since D-41, statuscode 1 is In Review, so every invoice under eBilling review gets a generic to-do next to the eBilling approval worklist (D-33, D-78). The `EnableEventSourcedGeneration` flag gates only Rules 1 and 3, so it does not gate Rule 4; Rule 4 also ignores the eBilling kill switch. Dedup is by title only, so two invoices with the same name share one to-do. Failure mode: duplicate work items for every In Review invoice, a silently missing one for a same-named invoice, and one to-do per row on the next run for any bulk-written In Review invoices.

**Entry-points**:
- `src/server/api/Sprk.Bff.Api/Services/Workspace/TodoGenerationService.cs` `ProcessPendingInvoicesAsync`, `QueryPendingInvoicesAsync`
- `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceLifecycleService.cs` `InvoiceStatusCodes.InReview = 1`

**Suggested fix**: decide with the job's owner. Either retire Rule 4 now that eBilling owns invoice review, or gate it on `Ebilling:Enabled`, assign it from the resolved approvers and dedup on the invoice id.

**Estimated effort**: 1–3 hours once decided. **Blockers**: owner decision; the job's owner agrees. **Related**: D-41, D-33, D-78.

---

### ISS-069 — SpaarkeMaster publish check misses a form that names a custom control the package lacks

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-09 |
| **Source** | Task 200 adversarial review of PR #3983 (finding F1): the branch's SpaarkeMaster form source named `sprk_Spaarke.Records.RecordSection`, which `SpaarkeMaster/Controls/` does not contain; no check in the publish workflow flagged it |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3985 |

**Description**

`Find-MissingWebResourceReferences` (run by `publish-dataverse-solutions-manifest.yml`) refuses a package whose forms, ribbons, sitemap or app modules point at a `sprk_` web resource the package lacks. That import failure is documented in its own synopsis (SpaarkeMaster 1.3.1.0-1.3.2.0). Custom controls have the same failure mode and no check: a form whose `controlDescription` carries `customControl name="sprk_..."` for a control that is not under `SpaarkeMaster/Controls/` imports into dev (where the control exists) but fails in any environment without it. Task 200 hit it: the branch's form source edit was reverted, and its Pester suite now guards that one control. The general case is still open.

**Entry-points**

- `scripts/solution-authoring/SpaarkePackageScope.psm1:342` (`Find-MissingWebResourceReferences`, the model to copy)
- `.github/workflows/publish-dataverse-solutions-manifest.yml:113` (where the check runs)
- `src/dataverse/solutions/SpaarkeMaster/Controls/` (packaged control names: folder names)
- `tests/scripts/Set-EbillingFinancialsSection.Tests.ps1` T6 (the narrow guard task 200 added)

**Suggested fix**

Add `Find-MissingCustomControlReferences` beside the web-resource check: collect `customControl/@name` values with the `sprk_` prefix from `Entities/**/FormXml/**`, compare them case-insensitively with the folder names under `Controls/`, and fail the same way. Include must-fire and must-not-fire Pester controls.

**Estimated effort**: 2-3 hours with tests
**Blockers**: none
**Related**: PR #3983, task 200, task 153 (the SpaarkeMaster sync that will bring RecordSection and the placed forms together)

---

### ISS-070 — Re-filing an invoice to another core record leaves both records' finance roll-ups stale

| Field | Value |
|---|---|
| **Status** | Done 2026-12-30. The suggested recalculation is not needed: an invoice no longer moves (EB-D-231, server refusals). PR #5002 (d6ae7de4bf) makes matter, project and work assignment read-only on the Invoice main form; live on dev 18:20Z and seen locked in the open form. |
| **Urgency** | next-round |
| **Filed** | 2026-12-09 |
| **Source** | Task 203 adversarial review, finding 8 (2026-12-09) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4003 |

**Description**

An invoice's core record (`sprk_matter` / `sprk_project`) can change after create through the generic update paths: a re-file allowed by D-96 when no line names another core, checked by `InvoiceFamilyCoreRecordGuard.CheckGenericUpdateAsync`. Those paths queue neither the re-index nor the finance roll-up. Task 203's roll-up job only knows an invoice's current parent and runs only from the invoice-change producers. So after a re-file the old matter keeps the invoice's spend and invoice count, and the new matter lacks them, until someone presses Refresh on each record or a later change recalculates them. A Threshold Signal can then read the wrong figures.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Dataverse/DataverseUpdateHandler.cs` (~146, the invoice family guard on generic updates)
- `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceChangeJobs.cs` (task 203's producer helper)
- `src/server/api/Sprk.Bff.Api/Services/Jobs/Handlers/InvoiceParentRollupJobHandler.cs`

**Suggested fix**: when a generic update writes an invoice's core lookup, recalculate both the old and the new parent. Either queue a roll-up job that names both parents, or call `FinanceRollupService` for the old parent after the write. Re-index the invoice in the same place.

**Estimated effort**: half a day with tests
**Blockers**: task 203 merged
**Related**: D-96, task 203, task 199 (EB-D-274)

---

### ISS-071 — Dependency audit fails on master's Microsoft.Identity.Web 4.14.2 (GHSA-699m-v2jh-245p, Moderate)

| Field | Value |
|---|---|
| **Status** | Done (PR #4028 merged 51703fa006: Microsoft.Identity.Web 4.16.1; on dev in uac-r2 candidate 74) |
| **Urgency** | now |
| **Filed** | 2026-12-09 |
| **Source** | PR #4004 CI, job "Dependencies audit (dotnet, transitive)", run 48384453272 (2026-12-09 19:25Z) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4006 |

**Description**

The .NET dependency audit (`dotnet list Spaarke.sln package --vulnerable --include-transitive`, accepted-risk list empty) now fails. The cause is a newly published advisory against `Microsoft.Identity.Web` 4.14.2, which `Sprk.Bff.Api` references top-level and `Sprk.Bff.Api.Tests` and `Spe.Integration.Tests` pick up transitively. Master's audit passed at 18:56Z the same day, so this is a new advisory, not a change from any PR. Every BFF PR's audit job will now fail. The check is not a required check, so merges are not blocked, but the signal is red for everyone. This is an auth library (root CLAUDE.md §6: security-sensitive), so this project does not bump it in passing.

**Entry-points**

- `gh run view 48384453272 --repo spaarke-dev/spaarke --log-failed`
- `dotnet list Spaarke.sln package --vulnerable --include-transitive`
- `src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj` (or `Directory.Packages.props`) for the `Microsoft.Identity.Web` version

**Suggested fix**: bump `Microsoft.Identity.Web` 4.14.2 to **4.16.1** (advisory API 2026-12-09: 4.0.0-4.15.0 has no fix in range; 4.16.1 is patched; the 3.x fix 3.16.0 is not an option), then run the auth tests and an OBO/MI smoke test on dev. Alternatively, record an ADR-029 accepted-risk entry with a reason.

**Estimated effort**: 1-2 hours including the auth checks
**Blockers**: none
**Related**: ADR-029, ADR-028, `.github/workflows` dependency audit

---

### DEF-077 — Accruals: define what an accrual is, collect it from outside counsel, and show it beside spend

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-10 |
| **Source** | Owner, 2026-12-10, after the task 200/203 Financials check: "we need ... also accruals (which require a clear definition of what constitutes accruals; this is a process that most companies request from their outside counsel)". D-14 (2026-10-14) made accruals a fast follower outside R1; design.md "Fast followers" says they are keyed by period × firm × core record and reuse coding and the export batch. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4030 |

**Description**

The Financials section now shows approved spend (Total Spend to Date) and, with task 204, Pending Spend: invoices submitted and in review. It has no figure for work a firm has done but not yet invoiced. Legal departments get that figure by asking outside counsel for periodic accrual estimates (typically at month or quarter close), and finance books them. Without it, a matter's financial position is understated between invoices, and budget utilization is late by one billing cycle. No definition exists yet:
- what an accrual covers: unbilled fees and expenses through a cut-off date;
- the period and cut-off;
- who submits it: the firm through the SPA, or an internal user;
- how it is reversed when the invoice arrives;
- whether it appears in remaining budget and utilization;
- whether it is exported to AP or GL.

**Entry-points**

- `projects/ebilling-r1/design.md` "Fast followers" (Accruals row) and `notes/decisions-log.md` D-14
- `src/server/api/Sprk.Bff.Api/Services/Finance/FinanceRollupService.cs` (where a third figure would join counted and pending spend)
- `scripts/ebilling/Set-EbillingFinancialsSection.ps1` (the section layout)

**Owner 2026-12-10 (EB-D-279):** the definition is settled: accrued = worked, not yet billed or invoiced. For now it is entered by hand on matter/project (`sprk_accruedspend`, `sprk_accruedspendtodate`); the Financials display is R1 tasks 205/206. What stays here: the collection and reporting workflow with firms, as its own project.

**Suggested fix**: first, a short definition and design note for the owner to decide on. It covers the accrual definition, period and cut-off, submission channel, the reversal rule against the matching invoice, its effect on budget, and export. Then the schema: an accrual record keyed by period × firm × core record. Then the firm request and submission, a roll-up field, and the Financials display.

**Estimated effort**: definition note 1 day; build 1-2 weeks depending on decisions
**Blockers**: owner decisions on the definition
**Related**: D-14, D-103, D-104, task 203, task 204

---

### ISS-072 — Invoice date hint shows the next day for users at UTC+12 and later

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-10 |
| **Source** | Codex review comment on PR #4054 (task 208) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4061 |

**Description**

`sprk_document.sprk_invoicedatehint` is a date-only column with UserLocal behavior. Task 208's `InvoiceAttachmentClassificationJobHandler` writes the extracted invoice date at 12:00 UTC.

- This replaced midnight UTC, which showed the previous day west of UTC (review finding F1).
- Noon UTC shows the right calendar day from UTC-12 to UTC+11, but the next day at UTC+12 and later.
- Example: an extracted 2026-11-30 shows as 2026-12-01 in the Invoice Review Queue for a user at UTC+13.

The only fully correct fix is DateOnly behavior on the column.

**Entry-points**

- `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Document/Entity.xml`, attribute `sprk_invoicedatehint` (~line 3644)
- `src/server/api/Sprk.Bff.Api/Services/Jobs/Handlers/InvoiceAttachmentClassificationJobHandler.cs`, the `ColDateHint` write (~line 513)

**Suggested fix**

1. Add an idempotent script under `scripts/ebilling` that sets DateTimeBehavior to DateOnly. This is one-way; only this job writes the column. The dev apply needs the owner's OK and uac-r2 notices.
2. Update Entity.xml from an export.
3. Change the handler to write midnight with Unspecified kind, and update its test.

**Estimated effort**: 1-2 hours
**Blockers**: PR #4054 merged
**Related**: EB-D-281, task 208, PR #4054

---

### ISS-073 — Dev PCF imports update the bundle but not the stored control definition

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | now |
| **Filed** | 2026-12-11 |
| **Source** | ebilling-r1 task 206 dev import of RecordSectionPcf 1.0.2 and 1.0.3 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4169 |

**Description**

The import job reports `customControl ... result="success"`, the solution version moves up and the bundle.js web resource is rewritten, but the `customcontrols` row stays at the old version. Its `manifest`, `clientjson`, `version`, `modifiedon` and Active layer are all unchanged.

What happened:
- `sprk_Spaarke.Records.RecordSection` stays at 1.0.1 (2026-12-10 13:58) after three imports on 2026-12-11: 1.0.2 twice, then 1.0.3, all via `scripts/Import-SolutionScoped.ps1`.
- The same unmodified import method updated the row on 2026-12-10.
- A read-only research pass found VisualHost 1.4.46 in the same state: solution 1.4.46, row 1.4.45.
- The lead, at medium-low confidence: the dev org's serviceability build moved from 9.2.26114.00156 to .00157 between 2026-12-10 21:49Z and 2026-12-11 06:43Z, and every PCF import seen since leaves the row stale.

Failure: a version that adds or changes a manifest property does not take effect. RecordSection's new optional property `reloadOnChange` (task 206, reload after save) may never reach the forms, while the new code runs. Every other PCF that changes its manifest on dev is affected the same way.

**Entry-points**

- Check the row: in PowerShell, `GET /api/data/v9.2/customcontrols?$select=version,modifiedon&$filter=name eq 'sprk_Spaarke.Records.RecordSection'`, with the `Consistency: Strong` header.
- The import job data: `GET importjobs?$filter=solutionname eq 'RecordSectionPcf'&$orderby=createdon desc`. Look at the customControl result and `targetCrmServerServiceabilityVersion`.
- The research notes are in `.claude/agent-memory/researcher/pcf-import-customcontrol-row-stale-2026-12-11.md`, if it was written.

**Suggested fix**

1. Import the same zip through the maker portal (Solutions > Import) and re-read the row.
2. If the row is still stale, open a Microsoft support ticket with the import job ids and the org build.
3. Do not PATCH or delete the customcontrol row, and do not run PublishAll.

**Estimated effort**: unknown (platform side)
**Blockers**: none
**Related**: task 206, PR #4122, `.claude/skills/pcf-deploy/SKILL.md` (stale published bundle note ~line 425)

---

### ISS-074 — Publish can go ahead while a Procedure Version's rule drafting is still running

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | now |
| **Filed** | 2026-12-14 |
| **Source** | ontology-r1 review of the task 196 design note; confirmed on origin/master |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4284 |

**Description**

`ProcedureService.PublishVersionAsync` never checks for an accepted, unfinished drafting run on the version.

**Failure:** after "Start drafting" (202), and before the job writes its first Proposed rule, a publish succeeds with only the copy-forward rules. The job then stops with 409 (version not Draft), so the drafted rules never land and no one is told. The wrong rules are in force.

**Fix direction:** the server refuses publish while a draft run is in flight. The owner chooses the mechanism; task 196's page also disables Publish until the job's StatusUrl reports done.

### ISS-075 — Job processing lock acquires on a cache fault and is not atomic

| Field | Value |
|---|---|
| **Status** | Resolved 2026-12-30: PR #5022 (4bd3dc2e1f). Left over: #5041, #5035, #5037 (messaging-r4) |
| **Urgency** | next-round |
| **Filed** | 2026-12-14 |
| **Source** | task 196 build (ISS-074 fix); pre-existing in `Services/Jobs/IdempotencyService.cs` |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4300 |

**Description**

`TryAcquireAsync` returns true on a cache fault (fails open), and its get-then-set is not atomic. During a Redis outage, job processing locks (including the billing rule draft run lock and the redraft lock) do not exclude.

**Failure:** duplicate deliveries run at once, and drafted rules are stored twice. Two concurrent acquirers can both win even with Redis healthy.

**Mitigation:** task 196's publish gate confirms each acquire with Renew.

**Fix direction:** fail closed, and use an atomic SET NX.

### ISS-076 — Rule Review shows write buttons to read-only users

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-14 |
| **Source** | task 196 adversarial review; pre-existing in `src/solutions/RuleReview/src/App.tsx:68,82` |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4301 |

**Description**

Any successful rule set read promotes the page to admin, so a Billing Rule Reader sees every write button. The server still refuses each write with 403, so this is UX, not access.

**Fix:** solve it with the same positive write signal chosen for task 196.

### ISS-077 — Front-end lock files pin dompurify and ws below their fixed versions

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-15 |
| **Source** | task 196 CI (Trivy on the new ProceduresPage lock); pre-existing on master in 53 lock files |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4342 |

**Description**

Many front-end lock files on master pin vulnerable versions:
- dompurify below 3.5.0 (CVE-2026-144292, high);
- ws 7.x below 7.5.14, brought in by `@microsoft/signalr` (CVE-2026-140009, high);
- ws 8.x below 8.23.0, brought in by jsdom (test-only).

Our pages affected: ApExport, InvoiceFiles, InvoiceReview, RecordProcedures and RuleReview. Trivy fails any PR that changes one of these lock files.

**Fix:** per lock file, bump dompurify to ^3.5.1 and add the override `"@microsoft/signalr": { "ws": "^7.5.14" }` (done for ProceduresPage in PR #4306, commit 51b0902600).

### ISS-078 — Rule Review stays read-only after one billing-admin 403, including a transient fault

| Field | Value |
|---|---|
| **Status** | Resolved 2026-12-30: PR #5006 (1b4126bb53), live on dev |
| **Urgency** | next-round |
| **Filed** | 2026-12-15 |
| **Source** | ISS-076 adversarial review; pre-existing in `src/solutions/RuleReview/src/App.tsx` (`accessAfterFailure`) and the Finance filter's Forbidden mode |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4351 |

**Description**

The Finance filter maps a privilege fault to the same 403 `insufficient_privilege` as a denial. The page then turns read-only for every rule set until it is reloaded.

**Fix (uac-r2 2026-12-15):** a probe fault in the Finance filter's Forbidden mode answers 503 (same problem shape and code as other store faults, no detail; a test for each mode); a real denial stays 403. In its own PR, with uac-r2's two review passes.

## ISS-079 — drop `activeSignals` from the sum-matter-narrate-v1 inputShape (#4362)

- **Found:** task 201 review, 2026-12-15. Follow-up requested by ontology-r1.
- **What:** under EB-D-281, the matter summary never sends alerts, but `infra/dataverse/actions/sum-matter-narrate-v1.prompt.json` and `scripts/seed-data/ai-content/sprk_analysisaction.json` still list `activeSignals[{type,severity}]` in `inputShape`. This is harmless because the member is never sent.
- **Fix:** remove the member from both files and reseed at the next reseed of that playbook.
- **Issue:** https://github.com/spaarke-dev/spaarke/issues/4362

## ISS-080 — Procedure create always fails: owner team lacks Read on sprk_procedure

- **Found:** owner DEV test, 2026-12-22 (task 196). Urgency: now; blocks 196's form-button check.
- **What:** ProcedureService gives the row to the caller's business unit default team, which must not hold Read on the table (EB-D-168). Version create uses the same context.
- **Fix:** proposed: restricted-content owner team for both tables; waiting for uac-r2's ruling.
- **Issue:** https://github.com/spaarke-dev/spaarke/issues/4432

## ISS-081 — billing administrators cannot open the Spaarke Administration app

- **Found:** task 196 test setup, 2026-12-22. The app admits only System Administrator and System Customizer.
- **Fix:** owner decision: add the role to the app, or move the eBilling entries.
- **Issue:** https://github.com/spaarke-dev/spaarke/issues/4433

## ISS-082 — a billing administrator cannot upload, draft or publish a Procedure version

- **Found:** uac-r2's review of PR #4443, 2026-12-22; older than that PR. Urgency: now; blocks the task 196 retest after create.
- **What:** the version upload and draft ask for the caller's Write on sprk_procedureversion, which no role holds by design.
- **Fix (uac-r2 ruling):** the caller's Write on the version's Procedure (read server-side) plus Read on the version, in one shared function. Own PR on #4443, two uac-r2 passes.
- **Issue:** https://github.com/spaarke-dev/spaarke/issues/4452

## ISS-083 — a Procedure version can come into force without a Published rate card, or with conflicting cards

- **Found:** trace for uac-r2, 2026-12-22 (source only). Urgency: next; nothing is approved by mistake, every hourly line gets a finding.
- **What:** PublishVersionAsync never reads the version's cards; card publish checks overlaps within one card only.
- **Fix:** proposed: refuse the version publish without a Published card; check a card against the version's other Published cards.
- **Issue:** https://github.com/spaarke-dev/spaarke/issues/4465 (closed 2026-12-24, checked on dev)

## ISS-084 — billing administrators cannot import or publish rate cards

- **Found:** uac-r2's review of PR #4443, 2026-12-22. Urgency: now.
- **What:** the role lacks the table privileges the rate card routes ask for.
- **Fix (uac-r2 ruling):** Create only, at Basic, on card, rate and timekeeper, in a list of their own; the publish route asks Create plus prvWritesprk_ruleset plus Write on the card's Procedure; guards; one uac-r2 pass; live role step on the owner's go in uac-r2's session.
- **Issue:** https://github.com/spaarke-dev/spaarke/issues/4466

## ISS-085 — publishing, re-dating or retiring a Procedure version, or publishing a rate card, does not record who did it

- **GitHub:** #4482. Found by uac-r2 reviewing PR #4460 (2026-12-22). Fix before a customer uses Procedures.
- **Closed 2026-12-30.** PR #4841, checked on dev build 112. The person is stored, not shown on the Procedures page or the forms yet; no backfill.

## ISS-086 — dates, publish and retire of a Procedure version do not ask Read on the version

- **GitHub:** #4483. Left out of PR #4460: the page's flags are per Procedure and would disagree with the routes. No effect with the shipped roles.

## ISS-087 — a timeout escapes the stored file re-read after a failed create

- **GitHub:** #4484. `StoredFileService.TryReadRowAsync`; same filter fix as PR #4460 made elsewhere.

## ISS-088 — when Dataverse does not answer the first rights question, finance routes say the right is missing

- **GitHub:** #4489. `FinanceAuthorizationFilter`, default 403 mode (about 80 routes). Found by uac-r2 in pass 2 of PR #4460. Own PR, together with #4351.

**Known limit of ISS-084 (PR #4470), accepted by uac-r2 2026-12-23:** a version retired between the status check and the last publish write still gets its card published. The resolver never uses a Retired version, so the card has no effect.

## ISS-089 — publishing a rate card says "retired" for a version that is gone or has no status

- **GitHub:** #4496. `RateCardImportService.PublishAsync`, 409 `ratecard.version_retired`. The refusal is right, the text is not. Found by uac-r2 reviewing PR #4470; do it the next time that text is changed.

## ISS-090 — Rule Review shows the old "Applies to" for a Procedure's rules

- **GitHub:** #4531. Billing goes by the Procedure's own setting; Rule Review shows and offers to change the rule set's. Found on dev, checklist AT, 2026-12-23.

## ISS-091 — the New Procedure form keeps a corrected field's message, and typing in the Firm box can land in Name

- **GitHub:** #4532. Found on dev, checklist AT, 2026-12-23.
- **Closed 2026-12-24.** Point 1 is fixed and live on dev. Point 2 was the browser test tool: its "type" action refocuses the last text box, also after a click on a plain button; with key presses Name keeps its text.

## ISS-092 — a rate card import says "nothing was saved" when creating the card timed out after it was saved

- **GitHub:** #4533. `RateCardImportService`, PR #4506: the card's id is unknown, so the clean-up skips it and the answer is `ratecard.import_failed`. The leftover Draft is on no version and billing never uses it; only the text is wrong. Found by ontology-r1, 2026-12-23.

## ISS-093 — Rule Review offers to edit a published Procedure rule that the server then refuses

- **GitHub:** #4571. The hint says "Edit it to draft a new version"; a Procedure needs a new version first. Nothing is lost or saved wrongly. Found on dev, 2026-12-23.

## ISS-094 — Procedures page: message text runs out of its box, import dialog keeps an old error, wrong size limit shown

- **GitHub:** #4590. Display only; nothing is saved wrongly. Found on dev (build 99), 2026-12-24 UTC.
- **More, 2026-12-24:** the squeezed bar's Dismiss does not respond to the mouse; after publishing a Rate card version the notice says "no rules, so nothing is checked against it".

## ISS-095 — a published rate card version can show the workbook of rates that are not in force

- **GitHub:** #4602. Billing is right (published rates); the document shown is the last import's workbook. Found on dev (build 100), 2026-12-24. Owner's choice 2026-12-24: the publish window names the document to check; no new column.
