# Defer / Issue Tracking — unified-access-control-r2

> **Source of truth** for deferred work + newly-discovered issues in this project.
> Each entry has a paired GitHub Issue. See `/project-defer-issue-tracking` skill for the protocol.
>
> **Rollup view**: `gh issue list --state all --label unified-access-control-r2`. The label was created
> 2026-09-15 and applied to every issue this file tracks (the Disposition table below). Before that the
> command returned nothing, because the label did not exist.
> **CLAUDE.md §11 rule**: every entry MUST name a concrete behavior or contract that fails without it.

## Disposition rule (owner, 2026-09-15)

> *"Issues should only go past the project if they are not material to the project or they are
> confirmed/validated as another project's subject matter."*

An entry **stays and is fixed here** unless (a) it is shown **not material** to this project, with the
evidence recorded below, or (b) another project's **ownership is confirmed** (named project + evidence).
When materiality is unclear, it stays. A hand-off is recorded here AND as a comment on the issue. Task 090
(wrap-up) cannot close the project while an entry material to it is open.

## Disposition (reviewed 2026-09-15)

| Entry | Issue | Disposition | Where / evidence |
|---|---|---|---|
| DEF-001 — FR-33 expiry | #961 | **In project** | Tasks 097 / 098 / 100 ✅; 099, 101, **107** open |
| ISS-001 — group double-count | #962 | Handed off — not material | The only consumer is `RagService` (AI search trimming — out of scope, finding A-21); `Services/Ai/` internals belong to `spaarke-ai-architecture-redesign-r2` (`projects/INDEX.md`) |
| ISS-002 — `$top=200` truncation | #963 | **In project** | Task **105** |
| ISS-003 — requester PATCH on SR to-dos | #964 | ✅ **R59 (2026-10-05): CLOSED as a known limit** — task 054 cut; fails closed, nothing can trigger it; #964 closed with that reason. *Was:* **In project** — blocked on the owner's product question | Task **054**, amended 2026-09-15 (its fourth-root premise contradicts task 028's ruling) |
| ISS-004 — org-revoke N+1 | #968 | ✅ Done | Task 024 |
| ISS-005 — `BulkUpdateAsync` not atomic | #970 | ✅ Done | Task 096 |
| ISS-006 — singleton `LastException` | #971 | Handed off — not material; **no confirmed owner** | No access-control path branches on exception text (grep of `ExternalAccess/**`, `Auth/**`, `PlaybookSharingService`); `AssociateAsync` callers are AI + Insights only; `BulkUpdateAsync` guarded by task 096 |
| ISS-007 — layout defaults | #972 | Handed off — not material | Workspace layouts, not access control |
| ISS-008 — re-grant 409 | #973 | **In project** | Task **106** |
| ISS-009 — non-BFF grants unbounded | #974 | **In project** — ✅ **rescoped by D-1 (2026-09-19): plugins ruled out repo-wide** | **Three tasks, not one.** **107** = option A, invert the read default so a null `sprk_expiresdate` confers NOTHING (count before deploy). **117** = option B, the shared scheduled reconciliation job that stamps undated rows (reusing `ExternalGrantLifecycle.DefaultExpiry`, not a second `90`). **118** = option C, retire the `Create`-privilege proxy — 🔴 **code before config**, or Manage Access vanishes for every user. C is explicitly **not deferred** (owner: *"if this is needed for the best solution then do not defer"*) |
| ISS-010 — H9 slot guard | #987 | **In project** — fixed `6149edecf` | Closes when #950 merges; real-ARM check before merge |
| ISS-011 — Service Bus accepts SAS | #988 | Handed off — not material; **no confirmed owner** | Every job handler uses `SubjectId` for logs / telemetry only — none acts as that user, so a forged message cannot change an access decision in this project's evaluator. A standing security risk; ADR-052 §6 blocks Function impersonation until it lands |
| ISS-012 — typed requester on `JobContract` | #989 | Handed off — not material | Needed only by a Function that impersonates; none is in scope. ADR-052 §6 makes it a prerequisite for the first project that builds one |
| ISS-013 — impersonation helper fail-closed | #990 | **In project** — ✅ implemented by task **104** on the branch; closes when #950 merges | Residuals recorded on #990: the service's `Guid?` still means impersonate-or-app-only for writes; `ApplyAsEntraUser` has no production caller yet |
| ISS-014 — TipTap 2.x advisory | #991 | Handed off — Compose confirmed as owner | LegalWorkspace gets TipTap only by transpiling `Spaarke.Compose.Components` (`composeEditor.registration.ts`); Compose owns the editor (ADR-049); next round `spaarkeai-compose-r7` |
| ISS-015 — xmldom / dompurify | #992 | Handed off — not material | Same versions on master before this project; `@xmldom/xmldom` arrives via `mammoth`, declared by six packages |
| #2028 (new, 2026-10-16) | The shared Graph handler retries every non-idempotent POST on 5xx/408/transport faults | The SPE container create is opted out in PR #2024. Other POSTs risk a duplicate only when a response is lost after commit (rare), and none is an access decision | Owner: BFF platform. Trigger: an inventory of every Graph POST/PATCH |
| #2032 (new, 2026-10-16) | The SPE admin-plane container create (`SpeAdminGraphService` ~:1416) still re-POSTs on 5xx/408 (duplicate/orphan container) | Not a uac-r2 path; the file belongs to sdap-SPE-admin-app-r2 (do-not-touch). The fix is one option once #2024 lands | Owner: sdap-SPE-admin-app-r2 (told 2026-10-16). Trigger: #2024 merged |
| #2033 (new, 2026-10-16) | A user disabled in Dataverse but active in Entra can still send mail (no enabled-user gate on the send path); after #2025, `sprk_sentby` is null with a Warning | Pre-existing and not a UAC access decision (Entra governs the mailbox). #2025 made it visible | Owner: the communication flow. Decision: refuse, or allow and record |
| #2034 (new, 2026-10-16) | The guest-user writer returns Success for a disabled guest (`isdisabled` is never read) | Provisioning control plane, active project; the file is not editable here | Owner: customer-provisioning-orchestration-r1 (told 2026-10-16) |
| #2036 (new, 2026-10-16) | Flaky: the `AccessCacheFaultCachingTests` timeout case fails under load | A test-only timing issue; production behaviour is unaffected | Owner: uac-r2 or BFF platform. Trigger: the next test-hygiene pass |
| #2040 (new, 2026-10-16) | The BU/customer container scripts never call `/activate` (inactive SPE containers auto-delete after 24h) | Not a BFF path. Provisioning-owned scripts. The BFF create gets an explicit activate in #2024; the admin plane is tracked in #2032 | Owner: customer-provisioning-orchestration-r1. Live check: `GET container ?$select=status` on a BU container older than 24h |
| #2047 (new, 2026-10-16) | Invoice-line storage ignores the line's `sprk_invoice`, but ownership counts it (secure wins). Also tracks: invoice single-root (needs a live count first) | Latent: nothing resolves a container for a line today, and no upload route accepts lines. Found in UAC's D-94 review of ebilling 026 (no F-class findings) | Owner: uac-r2 topology. Trigger: before any upload or storage route accepts invoice lines. Fix: read `sprk_invoice` as a CARRIER, never the root, so D-75 holds; plus the walk-time single-root check |
| #2064 (new, 2026-10-17) | The AI `dataverse.create_record` tool can create `sprk_externalrecordaccess` outside the grant core (skipping policy, ceiling, No Access and D-11 resolution) | Admin-only on dev (System Administrator, System Customizer and Service Writer hold Create). Pre-existing; found by the 099b adversarial review (PR #2063) | Owner: AI line or uac-r2. Fix: block the table in the tool, like `sprk_document` |
| #2065 (new, 2026-10-17) | `DataverseWebApiClient.UpdateAsync` sends no `If-Match: *`, so a PATCH to a deleted id creates a row (application-owned, skipping create invariants) | Race window only (row deleted between read and write). Pre-existing; found by the 099b adversarial review | Owner: BFF platform. Fix: `If-Match: *` on update, plus a caller audit |
| #2071 (new, 2026-10-17) | `Backfill-RecordOwnership.ps1` has no child look-through for document and to-do targets that are not team-owned (the resolver has one) | 0 document or to-do writes planned on dev; grants are unaffected (root targets). Pre-existing; found by the 099b pass 2 | Owner: uac-r2. Trigger: before the next document/to-do backfill -Apply |
| #2076 (new, 2026-10-17) | The external feed shows a false "renewed" item when a grant's owner changes (099b re-own moves `modifiedon`; renewal = modifiedon − createdon) | The fix needs a `sprk_renewedon` column (a schema change), out of scope for 099b. User-visible but cosmetic: no access changes. Release: known limit, put it on the UAT checklist note for the backfill -Apply. |
| #2079 (new, 2026-10-17) | external-spa `DocumentLibrary` has no stale-response guard: a slow list for the previous record can render under the new one | Predates 036 and sits outside its diff (found by the 036 round-2 re-check). Display only: the server refuses cross-parent downloads. Low; known limit for release. |
| #2080 (new, 2026-10-17) | Client code selects `sprk_name` on `sprk_organization` (CreateProjectWizard org search, projectService, CommunicationConnections PCF fallback map); the column is `sprk_organizationname` | Not UAC code. Found while reviewing ebilling 051. UAC's own BFF instance (Manage Access suggestions) is fixed in #2083. |
| #2081 (new, 2026-10-17) | Generic update paths (playbook UpdateRecord, output orchestrator) upsert: a stale id creates an app-owned row with no core record (FR-05, D-11) | Predates ebilling 026; found by UAC's 026 review. Ebilling asked whether they take it. Medium; no known live occurrence. |
| #2084 (new, 2026-10-17) | A rule (`sprk_policy`) scoped to a matter that later turns Secure still exposes the matter via the rule row (D-123) | From UAC's #2075 round-4 re-check. Proposed UAC fix: one `SecureChildLineage` entry so the reconciler re-owns matter-scoped rules. Owner decision via ontology; no live instance on dev. |
| #2193 (new, 2026-10-21) | A queued F3 release retry does not re-check the release permission when it runs | K1 from the #2161 review: the retry runs only after a permitted re-file. Known limit for release. |
| #2194 (new, 2026-10-21) | Relocation copies kept after a pointer write with an unknown outcome are only logged | K2 from the #2161 review: fails closed, and the copy is unreachable. Owner: uac-r2. Trigger: the next relocation pass. |
| #2195 (new, 2026-10-21) | A crash between the re-file write and the F3 release record or enqueue loses the release | K2 from the #2161 review: the record stays held (over-refusal), never exposed. |
| #2196 (new, 2026-10-21) | Operator check: who holds Data Owner on the `sdap-jobs` Service Bus namespace | An operator question, not code. Owner: the platform operator. |
| #2201 (new, 2026-10-21) | Office edit-open makes a flagged-external caller a writer on the whole secure container | Belongs with task 191 (D7 on the Dataverse and SPE side). Round-70 JIT writer model. Trigger: task 191's design. |
| #2202 (new, 2026-10-21) | The relocation pointer write is not conditional on row version, so a checkout that lands between the re-check read and the write is missed | Narrow race; fails toward a stale pointer that is refused. Owner: uac-r2. |
| #2203 (new, 2026-10-21) | `sprk_agreement` becomes a core record (a root, or a child of a matter or project) | A UAC model change requested by another project. It needs an owner decision; not in uac-r2's release scope. |
| #2204 (new, 2026-10-21) | #2159 residual: a re-point that commits late, after a definite refusal, can leave the row naming a deleted copy (404 until repaired) | Fails closed (404). Known limit. |
| #2206 (new, 2026-10-21) | A stamped `sprk_ai_search_index` is not re-derived when a record's owner changes (make-secure, reparent) | Search-index owner; also covered by fm-016's `search_index_owner_unsettled`. Owner: AI/indexing, with uac-r2. |
| #2207 (new, 2026-10-21) | #2161 K2: the F3 walk and container derivation disagree on non-secure intermediates | Over-refusal (the file is held), never exposure. Known limit. |
| #2213 (new, 2026-10-21) | `CrossPathLink` re-points an archive document already linked to another communication, which can un-hide it under D7 | Owner: word-add-in / the communication flow, with uac-r2 review. Task 190's sweep never re-points (null only). |
| #2217 (new, 2026-10-21) | `Deploy-WebResourceInline.ps1` resolves `-FilePath` against the process directory, so it can upload the wrong file | Tooling. Workaround: pass absolute paths and compare a read-back hash (already the rule). |
| #2222 (new, 2026-10-21) | Archive-by-communication lookups reveal whether a document exists (404 vs 403, an unread `ArchiveDocumentId`) | Pre-existing; found by task 190's review. Existence only, no content. Owner: uac-r2. |
| #2225 (new, 2026-10-21) | A communication with several linked `.eml` archives: four consumers pick one at random (TOP 1, no order) | Found by task 190's review pass 2. On dev, 6 communications have more than one archive. The 190 sweep reports `communicationAlreadyArchived`. |
| #2226 (new, 2026-10-21) | Scheduled sweep jobs' remarks claim durable run history and a standing `/enable`, but the scheduler store is in memory | Documentation accuracy; the reference job carries the same wording. Task 190's own remarks are corrected. |
| #2227 (new, 2026-10-21) | `sprk_emailmessageid` and `sprk_isemailarchive` on `sprk_document` are user-writable but drive server-side linking | The 190 sweep only hides (D7), never shows; a forged key needs an exact, unique match. Owner: uac-r2. Fix: field security, or a server-written key. |
| #2229 (new, 2026-10-21) | `Spe.Integration.Tests`: 9 Analysis and SemanticSearch tests fail on master with 403 (expected 200) | Fixture drift from uac-r2 task 188 (#2170): the two fixtures never resolve an internal systemuser caller, so D7 narrowing hides every document. Not a product regression. Fix: PR #2230 (test-only). |
| #2237 (new, 2026-10-22) | `DocumentProfileOutputMapper` writes any AI-output key app-only, bypassing `RefuseAppOnlyWrite` and the link-column refusals | Found while reviewing ebilling 095. **In project:** the fix is in progress (C:/wt2237); it deploys with round 122 (#2234). #2236 was closed as a duplicate. **Deployed 1283c41817 (dev, 2026-10-22 12:50Z); server gate PASS (§6 of `notes/task-190-round122-linked-eml-access.md`). Closed.** |
| #2238 (new, 2026-10-22) | `RecordCreationService` step-9 server binds (owner, creator person, `sprk_issecure`) are not de-duplicated case-insensitively for system items | Pre-existing; found by UAC's 018a condition (b) review (K-c). Only server code builds system items, and none sends a case variant today. Offered to field-mapping for 018b. |
| #2240 (new, 2026-10-22) | `RefuseAppOnlyWrite` does not refuse the BFF-only document pointer columns or `sprk_emailmessageid` for the generic app-only writers | Pre-existing; found by #2239's review (F1). Affects UAC (pointer forgery; a D7 link via the sweep). **In project**, after #2239. #2239 closes the AI-profile path with an allowlist. **Deployed 1283c41817 (dev, 2026-10-22 12:50Z); server gate PASS (§6 of `notes/task-190-round122-linked-eml-access.md`). Closed.** |
| #2241 (new, 2026-10-22) | `BuildSearchProfile` looks up unprefixed keys, so AI content never reaches `sprk_searchprofile` | Pre-existing; found by #2239's review. Search quality only. Owner: the AI line. |
| #2242 (new, 2026-10-22) | `InvoiceExtractionJobHandler` writes the invoice extraction status through the `sprk_document` update, so invoices are never marked Failed | Pre-existing; found by #2239's review. Owner: finance / ebilling. **Closed by ebilling 050b, which deletes the handler.** |
| #2245 (new, 2026-10-22) | `sprk_driveitemid` is not field-secured but is an AI access key (any readable row with that value passes the drive-item trim) | Pre-existing; found by #2244's review. A user with Write on document A can set it to B's item and read B through AI chat. **Owner decision needed:** field-secure it (an environment change), or bind the trim to `sprk_graphitemidbound`. #2244 closes the app-only path. |
| #2246 (new, 2026-10-22) | `ArchiveExistingAttachmentsAsync` copies an attachment row's unverified graph item id into a new document's bound pointer | Pre-existing; found by #2244's review. Pointer laundering through `sprk_communicationattachment`. **Owner: uac-r2** (word-add-in: not theirs; the email-r4 code has no live session). Fix: verify the item against the communication's own Graph source (option 1), with field security as defence in depth. **Fixed: PR #2248, merged 1283c41817 (2026-10-22); issue closed.** Deploy through R3, then redeploy the CommunicationActions PCF and the EmailPage, LegalWorkspace and Console code pages. **Deployed 1283c41817 (dev, 2026-10-22 12:50Z); server gate PASS (§6 of `notes/task-190-round122-linked-eml-access.md`). Closed.** |
| #2247 (new, 2026-10-22) | Generic app-only update writers do not refuse `ownerid` / `sprk_createdbyperson` | Pre-existing; found by #2244's review. Verified: a path exists through the Update Record node and output mapping. **Fix: PR #2249**, which also covers `sprk_createdbycontact` and `sprk_requestedby`. K2 (create-time mapping) was handed to field-mapping 018b. **Merged 2e5a7606c6 (2026-10-22); issue closed.** Deploy through R3. **Deployed 1283c41817 (dev, 2026-10-22 12:50Z); server gate PASS (§6 of `notes/task-190-round122-linked-eml-access.md`). Closed.** |
| #2250 (new, 2026-10-22) | App-only playbook writers can set `sprk_assigned*` and so cause an Assigned To access grant with no grantor | Pre-existing; found by #2249's review (K3). Live field-mapping rules map these columns legitimately. **Owner decision:** recommend refusing on the app-only playbook writers only. |
| ✅ #2251 (closed 2026-10-22: PR #2253 merged as 93f96d215f after 5 fix rounds; AccessTables, SecureRootColumns, AccessColumns, WriteIdentity, DataverseIdentifier URL guard. Deployed 2026-10-23 in R3 batch 1fa0cf5cb8 with #2258, #2268 and #2277; server gate PASS) | App-only playbook writers can update the access-grant, membership, no-access and secure-root columns (no table deny-list) | Pre-existing; found by #2249's review pass 2 (K5). `systemuser.sprk_primarycontact` was added to #1802. Owner: uac-r2. Fix: a table-level refusal next to `RefuseAppOnlyWrite`. |
| #2292 (new, 2026-10-23) | The `sprk_userentityassociation` membership junction is never populated: an alternate-key miss throws instead of creating (about 850 faults a day on dev, 0 rows) | Pre-existing; found by the 1fa0cf5cb8 server gate. Not an access input today (readers: `ParticipantCorrelationRung`, `MembershipReconciliationJob`). **Filed**; fix when there is capacity. |
| #2320 (new, 2026-10-23) | Access-record cascade readability proof sees only the BFF user's DIRECT System Administrator role and field-security profiles; team-held grants are not seen | Fails closed (empty records stay undetermined, so the backfill stops); no exposure. Found while removing the record-based proof leg (#2321). **CLOSED 2026-10-27:** fixed by #2323 (f183dd9c92) and #2324 (3ff2c04bf5, server-side team join); deployed in 3ff2c04bf5, gate PASS. |
| #2325 (new, 2026-10-27) | To-do generation Rule 2 (matter over budget) queries `sprk_matter.sprk_name`; the column is `sprk_mattername`, so the rule fails daily | Not access control; found in the 3ff2c04bf5 gate. **Filed** for the to-do owners (round 90: not UAC-impacting). |
| #2326 (new, 2026-10-27, filed by R3) | Re-send the welcome email to an external person whose account is already linked | Enhancement. For now `/invite` on a linked contact answers `contact_already_has_account` with `emailSent: false` and gives staff the portal sign-in URL. Needs a secured bound-address hash column and the owner's go. |
| GHSA-hq7m-w2pf-v8j7 (2026-10-23) | A pre-existing access finding in the external contact identity model (R3 ISS-005) | **Tracked privately** as a draft security advisory, on the owner's direction; the details are kept out of this public repo. **Owner: R3** (spa-external-access-platform-r3). The fix design is with the owner for sign-off. UAC accepted the ISS-005 guard at c05d1b2788 and will review the design-change diff. |
| ISS-016 — `DataverseWebApiClient` gets the container's `TokenCredential` | #993 | Handed off — not material; **no confirmed owner** | SpeAdmin audit/dashboard client (`SpeAdminModule.cs:71`), not access control. Equivalent credential when managed identity is on (deployed); differs only with it off (local/dev). Found by task 104 |
| ISS-017 — `PlaybookSharingService` reads bit 524288 as Share | #994 | Handed off — not material | That bit is **Assign**; Share is 262144 (SDK values). A display-only projection in `Services/Ai/**`, which the AI line owns; no access decision reads it. Found by task 063 |
| ISS-018 — unsecure cannot see a failed share read | #995 | **In project** | Task **108**. `RevokeAllSharesAsync`'s `catch` cannot fire for the failure it names — the soft read answers an EMPTY LIST on failure, so "0 shares revoked" reports as success. This project's own code (task 061), on an access path. Found by task 063 |
| ISS-019 — junction query failure removes the deny veto's org axis | #998 | **In project** — ✅ **gate ANSWERED (D-2, 2026-09-19); task 109 authored as the single implementing task** | Task **109**, which now carries ISS-019 + ISS-020 + ISS-026's read guard as **ONE CHANGE** (task 110 became the verifier that closes #999 against 109's tests). 🔴 Corrected 2026-09-18: this entry's own suggested fix — a *second* query (`QueryActiveOrgIdsOutcomeAsync`) for the veto path — would **re-introduce the two-snapshot hazard task 043 deliberately removed** by hoisting ONE junction read. The right shape is one read projecting `sprk_enddate`, returning an outcome plus two named sets. Pre-dates task 043; 043 briefly documented the property as HELD using a double that throws where the real path does not |
| ISS-020 — date-ended membership still confers | #999 | ✅ **R59 (2026-10-05): CLOSED as met** by task 109 (PR #1093); task 110 cut as a task; #999 closed. *Was:* **In project** — ✅ **FULLY DECIDED 2026-09-19** | **Implemented by task 109**; task **110** (authored 2026-09-19) is the verifier that checks ISS-020's own criteria against 109's tests and closes #999 — it implements nothing, because a second query would re-introduce the two-snapshot hazard task 043 removed. **Owner**: *"if an external user is removed from an organization then that external user must be reassigned access"* → **bound the ADDITIVE path**. ✅ **(2) DECIDED — NO**: an org-keyed **ethical wall KEEPS binding a former member**; the veto subject stays on `statecode` alone and deliberately over-matches (FR-23 `spec.md:86`; `AccessibleRecordSetService.cs:550-554`). ✅ **(3)** count + list date-ended-but-active rows **before** deploy — part 1 removes live access. ✅ **(4)** the deactivation writer is **D-1 option B**, one shared scheduled job (also serves ISS-026 and the rescoped #974). The dilemma **dissolved**: it was an artifact of `$select`ing bare ids, not a real conflict — one READ can serve both with two named sets |
| ISS-021 — org-baseline N+1 on the hot path | #1000 | **R59 (2026-10-05): task 111 CUT — known limit** (no measurable impact; fails class (c)). #1000 left open for the main session to close or re-home. *Was:* **In project** | Task **111** (queued 2026-09-18). N is currently 0 (no org holds a standing grant), so the shape is wrong but the cost is not yet paid |
| ISS-022 — a stale snapshot can shorten access | #1001 | **R59 (2026-10-05): task 112 CUT — known limit (class e)** (rare, toward less access; revisit cheaply with 140's If-Match if it ever occurs). #1001 left open for the main session to close or re-home. *Was:* **In project** | Task **112** (queued 2026-09-18). Task **106** Step 9.5 (code-review F5). The election key is now a MUTABLE column; V1's fix does not cover it, and the revoke-race half is pre-existing |
| ISS-023 — a duplicate collapse can lower the effective LEVEL | #1002 | ✅ **R59 (2026-10-05): CLOSED as met** — `SetRecordShareExpiryEndpoint.cs:215`, pinned by `RecordShareExpiryTests.cs:133` + `GrantorCeilingTests.cs:232`; #1002 closed. ISS-028 stays open under task 113. *Was:* **In project** — ✅ **decided 2026-09-18; design chosen (D-7 option 1)** | Task **113**. ✅ **Owner D-7 = option 1: pin what exists, NO contract change** — `AccessLevel` stays non-nullable. The rule *already holds* on the renewal route: `SetRecordShareExpiryEndpoint.cs:213-216` writes **only** `sprk_expiresdate`; the gap is that nothing pins it. 🔴 **Task 099 MUST gain the level constraint** — its criteria never mention level, so as specified it shows a date picker while the server changes the level. ⚠️ **ISS-028 folds into this task** (same endpoint, same region). Rejected: "infer renewal from row state" — **clock-dependent** (same payload = set at 23:59Z, renew at 00:01Z) and reminders fire *before* expiry, so the ordinary renewal hits a live key and is misclassified. **Pre-existing** (task 010): 106 cannot change level outcomes, because the requested level is written to whichever row is elected |
| ISS-024 — external licensed user refused as "not internal" | #1003 | **In project** — ✅ **owner decided 2026-09-18** | Task **114** (queued 2026-09-18). Found by task 063; the owner has ruled an external **licensed** user is treated the same as an internal one. ⚠️ The stale surface is SHIPPED CODE plus an **asserting** contract test, not a POML |
| ISS-025 — the drift check cannot see an index row with no POML | #1004 | **In project** — ✅ **owner approved queuing 2026-09-18** | Task **116**. Found 2026-09-18 by creating the condition: six index rows with no POML, and `scripts/check-task-status-drift.ps1` printed both counts and still said "No drift". The mirror of a guard it already has. ⚠️ Re-verified by hand 2026-09-18: **111 POMLs / 111 index rows, zero orphans in BOTH directions** — no live drift, only a blind instrument |
| ISS-026 — a DEACTIVATED organization still confers access | #1006 | **In project** — ✅ **owner decided 2026-09-18** **SPLIT ACROSS TWO TASKS, authored 2026-09-19.** *"Check statecode and deactivate if org is inactive"* — a **read guard** AND a **write action**. **Read guard → task 109**, because it touches the same junction query 109 is already rewriting as a single snapshot; putting it in the job would split one query's correctness across two tasks and re-introduce the hazard task 043 removed. **Write action → task 117**, the one shared scheduled reconciliation job that also serves ISS-020 part 4 and D-1 option B for #974 — designed once, as required. Nothing in the repo writes the junction today (verified: all 13 `sprk_contactorganization` hits under `src/server` are reads, projections or comments) |
| ISS-027 — the To Do wizard silently DISCARDS uploaded files | #1007 | **In project** — ✅ **owner decided 2026-09-18** | Task **119** (authored 2026-09-19). *"Fix; To Do needs files."* The only one of the three a **user** can notice. Shows a files step promising association, then never reads `context.uploadedFiles`. ⚠️ This issue's body cites `matterService.ts:243-248` as the precedent — **wrong lines** (that is the BU cascade comment); the real sequence is `:357` → `:375` → `:394` from `CreateMatterWizard.tsx:501-508`. Correction posted to #1007. Link column confirmed as `sprk_relatedtodo` (`Models.cs:214`), and the **409 "No storage container is configured"** path is live-reachable (3 of 6 BUs have `sprk_containerid` unset) |
| ISS-029 — the drift parser keeps the wrong line for eight ids | #1009 | **In project** — folded into task **116** | Found 2026-09-19 while authoring 116. `$map[$id] = …` (`check-task-status-drift.ps1:80`) is last-write-wins, and the row regex matches **119 lines for 111 distinct ids** — the second hit for 036/064/082/088/093/094/095/107 is a **reference** row from the dependency or accuracy-audit table, whose `**` marker reads as *open*. Green by luck: all eight are open on both sides today. Distinct from ISS-025 — that is the missing comparison, this is the parser feeding it, and the parser must be settled first |
| ISS-028 — a 409 saying "did not take effect" has already written the level | #1008 | **R59 (2026-10-05): task 113 is narrowed to this issue alone.** *Was:* **In project** — ✅ **owner decided 2026-09-18** | **Folds into task 113.** *"Fix."* Write at `GrantExternalAccessEndpoint.cs:260`, ADR-003 refusal at `:306-319` — wrong order. Bites only when expiry is absent AND level differs; pre-existing, not from task 106 |
| DEF-002 — contact routes for a matter's/WA's children (task 056) | #1072 | **Deferred to a new project** (owner round 59) | New capability, no consumer screens yet. Entry below |
| DEF-003 — evaluator versioning + point-in-time replay (task 088) | #1303 | **Deferred to a new project** (owner round 59) | 🔴 FR-32 / success criterion 9 stay formally UNMET in UAC-r2; Dataverse audit keeps accumulating. Entry below |
| DEF-004 — attestation seam tests + docs (task 089) | #1304 | **Deferred to a new project** (owner round 59) | Follows DEF-003. Entry below |
| DEF-005 — upload collision pre-flight probe (task 094) | #1305 | **Deferred to a new project** (owner round 59) | Speed-up; no data loss today. Entry below |
| DEF-006 — document multi-association (task 095) | #1306 | **Deferred to a new project** (owner round 59) | New capability. Entry below |
| ISS-031 — duplicate record-target authorization filters | #1307 | **Future project** — class (b) maintainability (owner round 56/59) | Found via task 170 (cut). Entry below |

> Portfolio board: issues are not on it — the `gh` token lacks the `project` scope
> (`gh auth refresh -s read:project,project`).

---

## Open (in priority order)

### DEF-001 — External grant expiry becomes mandatory, bounded and renewable (spec FR-33)

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-09-08 |
| **Source** | Owner reframe of task 023's escalation — *"from a data control should we make expireDate mandatory and with a limit (similar to app reg certs/keys)? is this a security feature, not a bug?"* Accepted in principle the same day. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/961 |

**Description**

Task 023 fixed the *bug* — the grant upsert silently failed to write `sprk_expiresdate`, so re-granting
to bound access was a no-op that returned 200. It did **not** change the *policy*: expiry remains
optional, so an unbounded external grant is still a legal, one-request outcome.

FR-33 makes expiry **mandatory** on external grants, bounded by a **tenant-configurable maximum**, with
the granting internal user notified before lapse. Expiry should be **matter-bound first** (the closure
cascade already deactivates a project's grants) with the calendar cap as the backstop — that is what
keeps renewal volume survivable.

**Concrete failure mode this prevents** (CLAUDE.md §11): an external grantee — a client contact,
opposing counsel, a vendor — retains read access to a matter indefinitely after the engagement ends,
because revocation requires someone to act on a **non-event**. Nothing fires when access stops being
needed. Their affiliation can change invisibly to us (they leave the firm, the firm is acquired, they
move to the other side of the matter) and no signal reaches Spaarke. Today a single `/grant` with no
`expiryDate` produces exactly that, and nothing in the system ever revisits it.

🔴 **Sequencing constraint**: the renewal notification is a **precondition**, not an enhancement. An
expired app credential breaks a *system* — loud, monitored, fixed in minutes. An expired human grant
breaks a *person*, silently, at a moment they did not choose, discovered through a channel they may no
longer have. Shipping the mandate before the notification converts a silent over-permission problem
into a silent lockout problem. **Do not ship the cap before the notification.**

**Entry-points**

- `projects/unified-access-control-r2/notes/decisions/external-grant-expiry-mandatory.md` — the full decision record, maintenance-debt analysis, and 5 open scoping questions
- `projects/unified-access-control-r2/spec.md` — FR-33 (the requirement) and FR-09 (amended by task 023)
- `src/server/api/Sprk.Bff.Api/Api/ExternalAccess/GrantExternalAccessEndpoint.cs` — the write path; `FormatDateOnly` + the match-path expiry write landed in task 023 (`6ce9c52c2`)
- `src/server/api/Sprk.Bff.Api/Api/ExternalAccess/ProjectClosureEndpoint.cs` — the existing closure cascade that already deactivates a project's grants (the matter-bound half)
- `src/server/api/Sprk.Bff.Api/Services/Notifications/` — `OutboxService`, `SignalRDeliveryService` (delivery exists)
- `IScheduledJob` (ADR-004) — the sweep contract, as used by `PlaybookSchedulerJob`
- `projects/unified-access-control-r2/notes/task-023-grant-upsert-expiry.md` §4 — the escalation FR-33 supersedes

**Suggested fix** (if known)

Four pieces, in this order: (1) a scheduled `IScheduledJob` sweep that finds grants nearing expiry and
emits notifications through the existing outbox — **ship this first**; (2) tenant configuration for the
maximum lifetime; (3) `/grant` validation rejecting a missing or over-cap expiry; (4) a staged backfill
plan for existing unbounded grants. Renewal must extend from **today**, not from the previous expiry,
or repeated renewals drift.

**Estimated effort**: unknown — needs a spike. The four pieces are individually small, but the backfill
and the notification-heartbeat design are the risk, not the code.

**Blockers**:
- Five open scoping questions in the decision record §7 — cap default, scope (external only vs internal POA shares too), backfill strategy, renewal authority, notification lead time. **All are owner decisions.**

**Related**:
- Supersedes the open escalation in task **023** (`completed-with-escalation`). With expiry mandatory, `null` unambiguously means "leave unchanged" and there is no clear-operation to design — which is why 023 is NOT being closed with a contract patch that FR-33 would remove.
- Interacts with task **007** (`ExpiryPredicate`, the read-side enforcement this relies on) and task **010** (grant lifecycle / idempotency).
- ADR-003 (fail closed — a grant that confers nothing must not report success), ADR-004 (`IScheduledJob`).

### ISS-001 — PrivilegeGroupResolver double-counts the first page of Graph group memberships

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | someday |
| **Filed** | 2026-09-09 |
| **Source** | Uncovered while designing task 024 (SPE Graph paging) — it is the canonical in-repo `PageIterator` example, so it will get copied |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/962 |

**Description**

`PrivilegeGroupResolver.ResolveGroupMembershipsAsync` collects page 1 in a `foreach` over
`memberOfResponse.Value`, then hands **that same response** to `PageIterator.CreatePageIterator`.
The iterator iterates the page it is given before following `@odata.nextLink`, so every page-1 group
id lands in `groupIds` **twice**.

**Concrete failure mode**: `groupIds` is a `List<string>`, so duplicates reach the caller. Today
likely harmless — the result appears to be used as a membership test, where a duplicate changes no
decision. It is filed because any future consumer that COUNTS, pages or logs groups gets wrong
numbers, and because this is the file task 024 must copy for its own paging. **NOT this project's
surface** (`Services/Ai/Security/` is AI-owned); two-line fix.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Ai/Security/PrivilegeGroupResolver.cs:190` — the pre-loop
- `src/server/api/Sprk.Bff.Api/Services/Ai/Security/PrivilegeGroupResolver.cs:202` — `CreatePageIterator` over the same response

**Suggested fix**: delete the pre-loop; let the iterator callback be the single collection point.

**Estimated effort**: <1h
**Blockers**: none
**Related**: task 024 design note §2.2 — `notes/decisions/spe-paging-and-revoke-honesty-design.md`

### ISS-002 — The external data plane silently truncates at `$top=200` (no `@odata.nextLink`)

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-09-09 |
| **Source** | Task 029 code review (Step 9.5). Pre-existing; 029 widened one of the four call sites to two more roots and declined to widen it silently. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/963 |

**Description**

`ExternalDataService.GetCollectionAsync` returns `result?.Value` and never reads `@odata.nextLink`.
Four call sites pin `$top=200` — `sprk_documents` (`:213`), `sprk_todos` (`:545`), `sprk_events`
(`:564`), `sprk_externalrecordaccesses` (`:1034`). A root with more than 200 children returns exactly
200 and the caller cannot distinguish that from a complete list.

**Concrete failure mode**: a matter with 250 to-dos renders 200 in the external SPA with no "load
more" and no truncation signal — a list that looks complete and is not. Not a disclosure; the mirror
image of one. Same **honesty** class as task 024 (`container_not_cleared` on a multi-page container),
but a different plane — 024 is SPE, this is Dataverse, and fixing one does not touch the other.

⚠️ `:1034` first: it feeds an authorization-adjacent read, where a truncated set can mean a
participant is not seen.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Infrastructure/ExternalAccess/ExternalDataService.cs` — `GetCollectionAsync` (~`:1040`) + the four call sites
- [`notes/decisions/spe-paging-and-revoke-honesty-design.md`](decisions/spe-paging-and-revoke-honesty-design.md) — the honesty rule to reuse: an unverified set is never reported as clean
- `Services/Ai/Security/PrivilegeGroupResolver.cs:202` — the in-repo paging precedent, **which carries its own double-count bug** (ISS-001 / #962). Read that first.

**Suggested fix**: follow `@odata.nextLink` behind an explicit max-pages cap, OR return a truncation
flag the caller must handle. **Do not just raise `$top`** — that moves the cliff without removing it.

**Estimated effort**: unknown — the code is small; the client-contract decision (flag vs transparent
paging) is the real work, and these call sites feed shipped SPA views.
**Blockers**: none technical; needs the contract decision.
**Related**: task 024 (same honesty class, different plane) · ISS-001 (#962, the precedent's bug).

### ISS-003 — Workforce caller cannot PATCH a to-do parented to their own service request

| Field | Value |
|---|---|
| **Status** | ✅ **Closed 2026-10-05 (owner round 59): known limit, fails closed.** Task 054 cut; #964 closed |
| **Urgency** | someday (latent — zero service requests exist in dev) |
| **Filed** | 2026-09-09 |
| **Source** | Task 028, after the owner ruled service requests internal-only |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/964 |

**Description**

`PATCH /api/v1/external/todos/{id}` serves BOTH planes. `GetTodoRootAsync` projects only project,
matter and work assignment, so a to-do parented via `sprk_regardingservicerequest` resolves to
`None` and is denied for **everyone** — including the workforce user who submitted that service
request and can see it in their own Service Requests widget.

**Concrete failure mode**: correct for partners (service requests are never externally grantable),
wrong for the requester, who legitimately holds the record — the `service-requests` module already
scopes exactly that (`sprk_requestedby == caller`, workforce plane only).

**Why 028 did not fix it**: (1) it needs a different rights shape — the other three roots answer
*"is this id in my set?"* synchronously from `CallerPrincipal`; a service request answers *"is
`sprk_requestedby` me?"*, a Dataverse read, and putting I/O behind `RightsForRoot` would quietly
change a contract that is pure for every other root. (2) **What a requester may DO to their own
service request's to-dos is an unanswered product question**, and inventing one to close a task is
how the level asymmetry entered task 009.

**Entry-points**

- `ExternalDataService.GetTodoRootAsync` + `TodoRootBinding`/`RootBindings` (task 029)
- `ExternalProjectDataEndpoints.RightsForRoot` — shared by list/create/update since 029
- `ExternalAccessModule.cs:270-279` — the `service-requests` requester predicate to reuse
- [`notes/task-028-service-request-root.md`](task-028-service-request-root.md) §6

**Suggested fix**: answer the product question first, then decide whether the requester check belongs
inside `RightsForRoot` or as a branch resolving before it. 🔴 **Do NOT add
`AccessibleServiceRequestIds` to `CallerPrincipal`** — note §5 explains why that is actively wrong.

**Estimated effort**: small once the product question is answered; the question is the work.
**Blockers**: the product question (owner).
**Related**: task 028 (this decision) · task 029 (the three-root parity it completes).

---

### ISS-004 — Org-revoke N+1 on container permissions, amplified by task 024's paging

| Field | Value |
|---|---|
| **Status** | ✅ **CLOSED 2026-09-09** — same day, same task, at owner direction ("we need to fix all of these"). |
| **Urgency** | ~~next-round~~ done |
| **Filed** | 2026-09-09 |
| **Source** | Task 024. Introduced by task 020, which deliberately declined it; 024's paging made it worse. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/968 |

**Resolution**

`SpeContainerMembershipService.RemoveMembershipsAsync(containerId, emails, ct)` — ONE paged read, then
match every email locally and delete by permission id. Returns one `SpeContainerMembershipResult` per
distinct email, keyed case-insensitively, so `RevokeExternalAccessEndpoint` classifies each member with
the **same** logic it already used and the blast radius stays at the loop.

The endpoint now resolves every member's email FIRST, then makes a single call. Read count is **1 per
revoke** instead of 1 per member — and, since task 024 made reads paged, it no longer multiplies by
page count either.

Preserved deliberately: per-member failure never aborts the sweep (tasks 016/017 — stopping early
leaves strictly MORE access in place); a read failure marks EVERY member failed rather than absent; an
incomplete enumeration flows through `ClassifyRevokeResult`, so an unseen member is never reported
"genuinely absent"; `RevokeMembershipAsync` is untouched because the per-CONTACT revoke still uses it.

⚠️ **One behaviour change worth knowing**: results are keyed by EMAIL, so two contact rows sharing one
address both report the outcome of the single permission that address owns. Previously the second call
found it already deleted and reported `NoPermissionFound` — which read as "this person never had
access". Keying by identity is the more truthful of the two.

**Perturbation**: re-reading the container inside the per-member loop (i.e. restoring the N+1) fails
**3** tests, one of which asserts the read count directly.

**Description**

`RevokeExternalAccessEndpoint`'s organization sweep calls `RevokeMembershipAsync` once per member, and
each call reads the container's **entire** permission collection. N members = N full reads.

**Concrete failure mode**: task 024 made each of those reads **paged**, so the cost went from N reads to
**N × pages**. Negligible at today's 1 member/org; real at the 200-member `MaxMembersPerSweep` bound.

🔴 **This is a COST defect, not a correctness one.** Each member's read is individually paged and
individually honest, and an incomplete enumeration correctly yields `Failed` for that member. The answer
is right; the number of round trips producing it is not.

**Entry-points**

- `RevokeExternalAccessEndpoint.RemoveOrganizationSpePermissionsAsync` — the sweep loop
- `SpeContainerMembershipService.ReadPermissionsAsync` / `PermissionReadResult` (new in 024) — the primitive to reuse

**Suggested fix**: ONE paged read → match all member emails locally → delete by permission id.
⚠️ **Do NOT use `RemoveAllExternalMembersAsync` as the paged primitive** — it removes EVERY external
member, not just the target org's (task 020's warning, still binding). A new service method is needed:
the endpoint reports per-member arithmetic (`SpeOrgMemberCleanupSummary`) that `SpeBulkRemovalResult`
cannot express.

**Estimated effort**: small–medium.
**Blockers**: none — deferred on regression risk, not on a dependency.
**Related**: task 020 (introduced) · task 024 (amplified, filed) · design §2.1 row 3.

---

### ISS-005 — `BulkUpdateAsync` claims transactional behaviour that `ExecuteMultiple` does not provide

| Field | Value |
|---|---|
| **Status** | ✅ **Closed 2026-09-10** — fixed by task 096 (`3570d24e4` + review follow-up); #970 closed |
| **Urgency** | next-round |
| **Filed** | 2026-09-10 |
| **Source** | FR-33 redesign (record-level expiry). Pre-existing; found while choosing an atomic write for it. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/970 |

**Description**

`DataverseServiceClientImpl.BulkUpdateAsync` (`:2324-2329`) uses `ExecuteMultipleRequest` with
`ContinueOnError = false` and the comment *"Stop on first error for transactional behavior"*.
**`ExecuteMultiple` is not transactional** — stopping at the first failure leaves every earlier request
committed, with no rollback. The all-or-nothing mechanism is `ExecuteTransactionRequest` (or a Web API
`$batch` changeset).

**Concrete failure mode**: the helper sits on the shared `IGenericEntityService` interface and its name
plus comment make it look like the tool for "update these N rows together". This project nearly used it
to set `sprk_expiresdate` across every grant on a record — where a partial failure while **shortening**
an expiry leaves some grants at the later date: **fail-open on an access control**, behind a comment
saying it cannot happen. Today's two callers (`CommunicationAccountService`, `WorkspaceLayoutService`)
are low-stakes; the risk is the next reuse.

**Entry-points**

- `src/server/shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs:2324` — the helper
- `IGenericEntityService.cs:41` — the shared interface that exposes it

**Suggested fix**: switch to `ExecuteTransactionRequest` (preferred — both callers very likely want
all-or-nothing), or delete "transactional" from the comment and rename so it no longer reads as atomic.

**Estimated effort**: small.
**Blockers**: none.

🔴 **REVISED 2026-09-10 — this is no longer "filed for someone else".** The owner challenged the original
plan (FR-33 building its own atomic changeset beside this helper) as a §11 violation, and was right. The
fix is now **FR-33's first task**: switch `BulkUpdateAsync` to `ExecuteTransactionRequest` once,
system-wide, and have FR-33 **reuse** it via the `IDataverseService` ExternalAccess already injects. Both
existing callers want all-or-nothing, so the change helps them too. Runs `/conflict-check` first —
`Spaarke.Dataverse` is a shared hot-path surface. See `notes/decisions/external-grant-expiry-mandatory.md` §12.2.
**Related**: FR-33 redesign — `notes/decisions/external-grant-expiry-mandatory.md` §11.

✅ **RESOLVED 2026-09-10 by task 096** (`3570d24e4` + its review follow-up). `BulkUpdateAsync` now sends ONE
`ExecuteTransactionRequest`; signature unchanged; the failure message states only what is known. The review
surfaced two adjacent defects, filed below as **ISS-006 (#971)** and **ISS-007 (#972)**. Details:
`notes/task-096-bulkupdate-transactional.md`.

---

### ISS-006 — Singleton `ServiceClient` throws the client-wide `LastException` (concurrent requests can surface each other's errors)

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-09-10 |
| **Source** | Task 096 code review; verified against the `Microsoft.PowerPlatform.Dataverse.Client` 1.1.32 source. Not reproduced live. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/971 |

**Description**

`ServiceClient`'s async request paths end with `if (resp == null) throw LastException;`. `LastException`
is a plain property on the client's single logger (not thread- or async-local), set by any failed call and
cleared at the start of every call. The BFF registers `IDataverseService` as a **singleton**
(`Infrastructure/DI/GraphModule.cs:47`), so a failed call can throw a **different concurrent request's
exception**, or `throw null`.

**Concrete failure mode**: wherever `DataverseServiceClientImpl` branches on exception text, a foreign
exception changes behaviour. `AssociateAsync` treats "duplicate" / "already exists" as **idempotent
success** — another request's duplicate error can turn a genuine association failure into a silent success.

**Entry-points**

- Every `DataverseServiceClientImpl` method; most acute at `AssociateAsync` (the duplicate/already-exists
  filter) and `IsAlternateKeyDuplicate`.

**Suggested fix**: check whether a later SDK release stores the failure per call (then bump); otherwise use
a per-call client for paths that branch on exception content, or stop branching on exception text.

**Estimated effort**: medium. **Blockers**: none.
**Related**: ISS-005 / task 096 — worked around for `BulkUpdateAsync` only (it claims "no update was
applied" only for an `ExecuteTransactionFault` naming an in-range request).

---

### ISS-007 — `WorkspaceLayoutService` writes a new default layout even when clearing the old defaults failed

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | low |
| **Filed** | 2026-09-10 |
| **Source** | Task 096 code review. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/972 |

**Description**

`ClearUserDefaultsAsync` (`Services/Workspace/WorkspaceLayoutService.cs:944-953`) catches any exception
from `BulkUpdateAsync`, logs it, and proceeds to write the new default. Since task 096 the clear is
all-or-nothing, so a failure leaves **every** old default set — and the new default is written anyway:
the user still has two defaults. Atomicity fixed the helper, not this caller's policy. (The FR-33 decision
note §12.2 had cited "two defaults" as something the fix would resolve — corrected there.)

**Suggested fix**: do not write the new default when the clear fails (propagate the error), or perform the
clear and the new default in one transaction.

**Estimated effort**: small. **Blockers**: none. **Related**: ISS-005 / task 096.

---

### ISS-008 — Re-grant over an EXPIRED survivor returns 409 without looking at live duplicates on the same key

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-09-10 |
| **Source** | Task 097 code review. Pre-existing (task 023). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/973 |

**Description**

In `GrantExternalAccessEndpoint.CreateGrantAsync`'s match path, when the elected survivor (lowest id) is
**expired** and the request carries no new expiry, it returns the task-023 warning (`/grant` → 409
`sdap.grant.expired_not_restored`, "still confers no access") **before** `CollapseDuplicatesAsync`. A duplicate
active row on the same key with a later or null expiry is still live, so the grantee **does** have access
while the 409 says not. Pre-existing duplicates are real in dev (task 097 notes: one contact, five rows, one
matter).

**Suggested fix**: judge "confers access" across all active rows on the key, or elect the survivor with the
latest effective expiry. NOT "collapse first" — collapsing onto an expired survivor would revoke live access.

**Estimated effort**: small–medium. **Blockers**: none. **Related**: task 023, task 010, task 097.

---

### ISS-009 — `sprk_externalrecordaccess` rows created outside the BFF can still have no expiry

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-09-10 |
| **Source** | Task 097 code review. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/974 |

**Description**

Since task 097 the BFF never writes a grant without `sprk_expiresdate`, but the column is optional in
Dataverse and users hold Create on the table (the `TrackingFieldTrio` PCF checks for it). A row created
through a form, the Web API directly, a flow or an import can still be unbounded — and the read filter
treats null as never-expiring. FR-33 therefore holds for BFF writes only.

**Suggested fix**: a Dataverse-side guard — make the column required (after the dev backfill no active row is
null) or default it on create via a plugin / business rule. Schema changes are code + docs; the live change
is an operator step (owner directive 2026-09-04). Once no null can arrive from any path, the read filter's
`eq null` clause could flip to fail-closed — still the owner's call (097 escalation trigger 2).

**Estimated effort**: small (+ operator step). **Blockers**: none. **Related**: task 097, FR-33.

---

### ISS-010 — H9 provisioning deploy does not set the scheduled-jobs slot guard

| Field | Value |
|---|---|
| **Status** | Fixed on the branch (`6149edecf`) — closes when PR #950 merges |
| **Urgency** | now |
| **Filed** | 2026-09-14 (entered here 2026-09-15) |
| **Source** | Task 103 Step 9.5 code review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/987 |

H9 Kudu-deployed to the staging slot without `Scheduling__RunScheduledJobs=false`, so the staging slot ran production's cron jobs. Owner (2026-09-15): *"do not defer"* — fixed here: H9 sets the guard slot-sticky, fail-closed, before the deploy; `SchedulingSlotGuardKeyTests` pins the key across all four slot-deploy paths. **Before merge**: verified against a fake ARM transport only — needs one real-ARM check.

---

### ISS-011 — The Service Bus namespace still accepts SAS keys

| Field | Value |
|---|---|
| **Status** | Open — handed off (not material); **no confirmed owner** |
| **Urgency** | next-round |
| **Filed** | 2026-09-15 |
| **Source** | Function-impersonation research (session 11); prerequisite P1 of ADR-052 §6 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/988 |

A namespace-wide Send+Listen rule (`SpaarkeAppAccess`) and a connection-string fallback in `ServiceBusClientFactory`: anyone holding the string can enqueue any job. **Why not material here** (verified 2026-09-15): every job handler uses `JobContract.SubjectId` only for logs and telemetry — none acts as that user — so a forged message cannot change an access decision in this project's evaluator. A standing platform risk that needs an owner; ADR-052 §6 blocks Function impersonation until it lands. Full body on the issue.

---

### ISS-012 — `JobContract` has no typed, BFF-set requester field

| Field | Value |
|---|---|
| **Status** | Open — handed off (not material) |
| **Urgency** | someday (until a Function needs to impersonate) |
| **Filed** | 2026-09-15 |
| **Source** | Prerequisite P2 of ADR-052 §6 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/989 |

A handler that impersonates the requester needs the JWT-validated `oid` + `tid`, written only by the BFF. **Why not material here**: needed only by an Azure Function that impersonates; none is in this project's scope. ADR-052 §6 makes it a prerequisite for the first project that builds one.

---

### ISS-013 — `DataverseImpersonation` degrades to app-only on an empty id

| Field | Value |
|---|---|
| **Status** | ✅ **Implemented by task 104** on the branch (2026-09-15): `6be320e82` + `134bdb73e` (Step 9.5 fixes) + `43ac00a18` (ADR-028 A5). #990 closes when PR #950 merges. Residuals are recorded on #990 and in `notes/task-104-impersonation-helper-fail-closed.md` §5 |
| **Urgency** | now |
| **Filed** | 2026-09-15 |
| **Source** | Prerequisite P3 of ADR-052 §6; ADR-028 A5 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/990 |

`Apply(null / Empty)` adds no header and returns, so a call site that bypasses `RetrieveMultipleImpersonatedAsync` silently runs an app-only, unscoped query. Material: the evaluator's impersonated root sets (task 036) rely on this helper. Entry-points and criteria: `tasks/104-iss013-impersonation-helper-fail-closed.poml`.

---

### ISS-014 — `@tiptap/core` 2.x carries GHSA-cp6q-959q-f8rh (fixed only in 3.30.4)

| Field | Value |
|---|---|
| **Status** | Open — handed off to Compose (ownership confirmed) |
| **Urgency** | next-round |
| **Filed** | 2026-09-15 |
| **Source** | Trivy code scanning on PR #950 (the LegalWorkspace build repair, `9edbb011c`, declared the TipTap packages) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/991 |

MEDIUM: `mergeAttributes()` turns an own `__proto__` key into inherited executable DOM attributes. 2.27.2 on master (`Spaarke.Compose.Components`, `SpaarkeAi`), 2.27.3 on this branch (`LegalWorkspace`). **Owner confirmed**: LegalWorkspace gets TipTap only by transpiling Compose (`composeEditor.registration.ts`); Compose owns the editor (ADR-049). The fix is a TipTap 3 migration across all three packages together.

---

### ISS-015 — `@xmldom/xmldom` 0.8.13 and `dompurify` 3.4.7 in front-end lockfiles

| Field | Value |
|---|---|
| **Status** | Open — handed off (not material) |
| **Urgency** | next-round (8 HIGH) |
| **Filed** | 2026-09-15 |
| **Source** | Trivy code scanning on PR #950 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/992 |

8 HIGH + 2 MEDIUM on xmldom (via `mammoth`; fixed 0.8.15), 2 MEDIUM + 3 LOW on dompurify (fixed 3.4.13). **Why not material here**: the same versions are on master in the same lockfile — PR #950 only edited it; `mammoth` is declared by six packages repo-wide. First question for the owner: is `mammoth` still needed at all (Compose R4.5 recorded it deleted)?

---

### ISS-016 — `DataverseWebApiClient` receives the container's singleton `TokenCredential`

| Field | Value |
|---|---|
| **Status** | Open — handed off (not material); **no confirmed owner** |
| **Urgency** | someday |
| **Filed** | 2026-09-15 |
| **Source** | Task 104: its Step 9.5 review of the sibling `DataverseWebApiService` test seam |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/993 |

`DataverseWebApiClient` has a public optional `TokenCredential? credential = null` constructor parameter that bypasses credential selection. It is registered as `AddSingleton<DataverseWebApiClient>()` (`SpeAdminModule.cs:71`), and the container holds a singleton `TokenCredential` (`Program.cs:48`). DI fills optional parameters from registered services, so the client always gets that credential.

**Why not material here**: it is SpeAdmin's audit and dashboard REST client, not an access-control path. The injected credential (a `DefaultAzureCredential` pinned to the configured managed identity and tenant) is equivalent in deployed environments, where managed identity is on. It differs only where managed identity is off (local/dev).

**Suggested fix**: register it through a factory lambda, or make the credential constructor protected, as task 104 did for `DataverseWebApiService`.

---

### ISS-017 — `PlaybookSharingService` reads AccessRights bit 524288 as Share

| Field | Value |
|---|---|
| **Status** | Open — handed off (not material) |
| **Urgency** | someday |
| **Filed** | 2026-09-15 |
| **Source** | Task 063: establishing the Dataverse AccessRights values for the FR-29 internal share endpoints |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/994 |

`MapFromDataverseAccessRights` (`Services/Ai/PlaybookSharingService.cs:461`) maps POA `accessrightsmask` bit **524288** to `PlaybookAccessRights.Share`, commented `// ShareAccess`. That bit is **AssignAccess**; `ShareAccess` is **262144**. Values read by reflection from `Microsoft.Crm.Sdk.Proxy` 1.2.26: Read 1, Write 2, Append 4, AppendTo 16, Create 32, Delete 65536, Share 262144, Assign 524288.

Wrong in both directions: a playbook shared with Assign is displayed as re-shareable, and a genuine Share right is not displayed at all.

**Why not material here**: the projection is display-only and lives in `Services/Ai/**`, the AI line's surface (`projects/INDEX.md`); no access decision in this project's evaluator reads it. This project's own level→rights table (`Services/Access/RecordShareLevels.cs`, task 063) holds the correct values and pins them in tests as literals.

**Suggested fix**: `262144` for Share; add `524288` as Assign only if that right is meant to be surfaced at all.

---

### ISS-018 — unsecure-project cannot see a failed share read, and reports "0 shares revoked" as success

| Field | Value |
|---|---|
| **Status** | Open — **in project**; task 108 |
| **Urgency** | next-round |
| **Filed** | 2026-09-15 |
| **Source** | Task 063: adding the strict share read |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/995 |

`UnsecureProjectEndpoint.RevokeAllSharesAsync` (`:301-340`) reads the project's POA shares inside a `try/catch` whose `catch` logs *"Could not read the shares on project {ProjectId}; none were revoked"*. **That catch cannot fire for the failure it names**: `GetPrincipalAccessAsync` fails SOFT — a non-success status, or an unreadable object type code, returns an EMPTY LIST. So a failed read is indistinguishable from "this project has no shares": nothing is revoked, the endpoint answers success with `sharesRevoked: 0`, and the warning is never written. Unsecuring can leave every POA share in place, silently. Ownership has already moved by then, so the record is reachable regardless — but the stale access path the code's own comment promises to report is not reported.

**Why it stays in the project** (owner rule 2026-09-15): this is the project's own code (task 061), on an access-control path.

**Fix**: the strict read task 063 added (`GetPrincipalAccessOrThrowAsync`), so the existing `catch` starts working — plus a report the caller can see, not only a log line. Two behaviour changes need review, which is why 063 did not apply it as a drive-by: the strict read also refuses a record whose shares span more than one page (>5000 rows) or that carries an unreadable row, where the soft read would have revoked the rows it could see. For a "revoke everything" sweep, partial progress may be preferable to none. Task **108** carries that decision and an escalation trigger for it.

---

### ISS-019 — a junction *query* failure silently removes the deny veto's ORGANISATION axis

| Field | Value |
|---|---|
| **Status** | Open — **in project** |
| **Urgency** | next-round |
| **Filed** | 2026-09-17 |
| **Source** | Task 043 Step 9.5 code-review finding H-2, while hoisting the junction read for the org-expansion term |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/998 |

`ExternalParticipationService.QueryActiveOrgIdsAsync`'s **private** overload catches query faults and
non-success statuses and returns an **empty list** (`:1078-1084`, `:1093-1097`). Only the public
overload's token/API-url acquisition can throw. So an HTTP 500/403 or a timeout on the
`sprk_contactorganization` query reaches `AccessibleRecordSetService.ReadActiveOrgMembershipsAsync` as a
*successful* read of zero organisations — `Unreadable: false` — which the FR-23 deny veto cannot
distinguish from "this subject belongs to no organisation". Every deny row keyed on an organisation the
subject belongs to stops matching. Contact-keyed rows (contact×record, contact×org) still apply, so the
ethical wall **narrows rather than vanishes** — but the narrowing is silent and is exactly the case the
veto's own documentation claims to cover.

**The hole pre-dates task 043.** What 043 briefly did was worse than leaving it alone: it documented and
unit-tested the property as *held*, using a test double that throws where the real path does not. A
confident comment plus a green test is how a gap stops being looked for. Both `ActiveOrgMemberships`'
and `ResolveDenyVetoAsync`'s remarks were corrected in `62e5d5d0c` to state the exact scope and name
this residual.

**Why it was not fixed in 043**: the correct fix is one layer down — surface an outcome from the junction
query itself — and that same query also serves the **additive** org-grant term, whose caller
*deliberately* wants empty-on-fault so a read failure cannot GRANT access. That is the same
inverted-fail-direction problem 043 solved at the evaluator, recursing into
`ExternalParticipationService`. It needs its own change with its own tests, not a drive-by.

**Suggested fix**: a `QueryActiveOrgIdsOutcomeAsync` (ids + `Unreadable`) consumed by the veto path,
leaving the additive callers on the existing empty-on-fault overload.

---

### ISS-020 — 🔔 the org-membership read bounds on `statecode` only, so a date-ended membership still confers

| Field | Value |
|---|---|
| **Status** | ✅ **Closed 2026-10-05 (owner round 59): met by task 109 (PR #1093).** Task 110 cut as a task; #999 closed |
| **Urgency** | next-round |
| **Filed** | 2026-09-17 |
| **Source** | Filed onto task 043 by task 020; decided-and-recorded in 043 (notes §4.1), sharpened by 043's code-review finding H-3 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/999 |

The `sprk_contactorganization` junction carries `sprk_enddate`, but `QueryActiveOrgIdsAsync` filters
`statecode eq 0` alone (`:1067-1069`). **A membership ended by date but never deactivated still confers
inherited access** — via the org-grant term today, and via task 043's org-expansion term from now on.

Task 020 deliberately declined to change it and filed the decision here with the instruction *"do not
inherit the revoke's shape by default, because its fail direction is inverted relative to yours"*.
Task 043's decision: **leave the query shape unchanged**, because one shape cannot be right for both
callers — `QueryActiveOrgIdsAsync` serves an **additive** term (over-inclusion = over-GRANT, so a date
bound is a tightening) *and* the **deny-veto subject** (over-inclusion = a stricter wall, so the same
date bound makes the wall match FEWER subjects — a fail-OPEN change to a veto).

**Why this needs the owner and not another implementer decision**: the hedge that made 043 safe is a
**data state, not a control** — exposure is nil only because **zero organisations hold a standing grant
today** (task 042 §3). One administrator ticking `sprk_standinggrant` on one organisation arms an
over-grant to every stale member of that firm. And fixing it properly *changes who has access today*
(it narrows live org-grant inheritance), which is beyond any single task's remit.

**Suggested fix**: a date-bounded variant for the additive callers only, leaving the veto subject on
`statecode`-only; plus a decision on whether to backfill/deactivate date-ended junction rows.

---

### ISS-021 — the org-baseline read is an unbounded N+1 on the authorization hot path

| Field | Value |
|---|---|
| **Status** | **Known limit (owner round 59, 2026-10-05).** Task 111 cut: no measurable impact. #1000 open pending main-session close |
| **Urgency** | someday |
| **Filed** | 2026-09-17 |
| **Source** | Task 043 Step 9.5 code-review finding M-3 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1000 |

`AccessibleRecordSetService.ComposeForContactAsync` awaits one
`ISubjectStandingGrantReader.ReadForOrganizationAsync` per distinct active organisation, serially, and
`QueryActiveOrgIdsAsync` applies no `$top` — so N is unbounded by construction. `IsRecordAccessibleAsync`
and `IsOperationPermittedAsync` call `ComposeAsync` once per authorization check with no
composition-level cache, so the cost multiplies per decision.

🔴 **CORRECTED 2026-09-19 — the previous rationale was FALSE.** It read: *"zero organisations hold a
standing grant, so N is currently 0 and the loop never executes."* That conflates two different Ns.
Verified at source: the loop gates on `activeOrgs.OrganizationIds.Count > 0` and iterates **active org
MEMBERSHIPS** (`AccessibleRecordSetService.cs:1197`, `:1200`); the read happens at `:1215-1216`; and the
`Rights == AccessRights.None` skip is at `:1218-1221` — **after** the read. So a read is paid per
membership whether or not any organisation holds a standing grant; standing grants gate only the *walks*.
Live evidence contradicts N=0 directly: **2 active membership rows across 2 organizations**
(`notes/task-020-org-grant-spe-cleanup.md` §1, live Dataverse 2026-08-26).

It remains **low priority** — N is small, not zero — but "the cost is unpaid" is wrong, and task 111 must
re-measure N and state which N it means. The remediation plan's wave-2 note ("safe alone because N is 0")
rested on the same conflation and is corrected there too.

**Suggested fix**: a batched org-baseline read (one query for N organisation ids), or an explicit bound
with `Capped` surfaced per NFR-03 — the same treatment the membership walk already gets.

---

### ISS-022 — a stale snapshot of the grant rows can SHORTEN access on the collapse

| Field | Value |
|---|---|
| **Status** | **Known limit, class (e) (owner round 59, 2026-10-05).** Task 112 cut. #1001 open pending main-session close |
| **Urgency** | next-round |
| **Filed** | 2026-09-18 |
| **Source** | Task 106 Step 9.5 code-review finding F5 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1001 |

`GrantExternalAccessEndpoint.CreateGrantAsync` reads the key's active rows, elects a survivor, then
deactivates the rest — with **no ETag or conditional update** between the read and the write. Task 106
changed the election key from an **immutable** `sprk_externalrecordaccessid` to a **mutable**
`sprk_expiresdate` read at T₀, which makes one new outcome reachable.

Rows r₁ (expires today+10, lower id) and r₂ (today+200). A date-less grant reads both and elects r₂.
Concurrently `/set-record-share-expiry` moves r₂ to today+1. A then collapses onto r₂ — now the shorter
row — and deactivates r₁. The union conferred access until +10 before the call and until +1 after:
**shortened by a stale read**. Pre-106 the same interleaving elected r₁ and kept +10.

**Honest scope split** (the reviewer's, and it is the reason this is `next-round` rather than urgent):
only the *shortening* shape is new. The **revoke-race** variant — a racer deactivates the elected row,
then this collapse removes the others, leaving zero active rows — is **pre-existing and symmetric**, and
pre-106 it fired whenever the revoked row happened to be the lowest id. **V1's fix does not address
either**: V1 removed request-dependence from the ranking; this is about the ranked column being mutable.

**Suggested fix**: a conditional update on the deactivation (`If-Match` on the row's ETag) so a collapse
cannot apply to a row whose state changed since the read — the read-then-write pair currently has no
optimistic concurrency at all. A re-read immediately before the collapse narrows but does not close it.

**Estimated effort**: medium. **Blockers**: none. **Related**: tasks 010, 023, 098, 106.

---

### ISS-023 — 🔔 a duplicate collapse can lower the effective access LEVEL

| Field | Value |
|---|---|
| **Status** | ✅ **Closed 2026-10-05 (owner round 59): met by existing code + tests.** #1002 closed; ISS-028 (#1008) stays open under task 113 |
| **Urgency** | next-round |
| **Filed** | 2026-09-18 |
| **Source** | Task 106 Step 9.5 — code-review finding F10, adr-check W3 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1002 |

The read path composes effective access as `GroupBy(root).Max(level)` over active, unexpired rows
(`ExternalParticipationService`, `DedupeByHighestLevel`). The write path's `CollapseDuplicatesAsync`
writes the **requested** level to the survivor and deactivates every other row. So a re-grant at
ViewOnly over a key that holds a FullAccess duplicate reduces effective access from FullAccess to
ViewOnly — on a request whose caller may have meant only to renew.

**This is PRE-EXISTING (task 010's convergence semantics), and task 106 does not make it worse.** The
review verified the stronger statement: the final level is **invariant** under the election change,
because `requestedLevel` is written to whichever row is elected — so 106 cannot alter level outcomes in
either direction. It is filed now because task 106's own argument, that a deduplication must not decide
**how long** access lasts, applies verbatim to **how much** access it confers; 106 made "rank on
duration, ignore level" an explicit ranking choice for the first time, so the asymmetry deserves a
register entry rather than a paragraph in a task note.

### ✅ Owner decision (2026-09-18)

**"When access is renewed the user should have the same level as previous access period."**

So a **renewal must not lower the effective level**. The prior period's level carries forward, rather
than the requested level overwriting it.

**The open design question this leaves** — to be surfaced at implementation, not guessed: the request
**always** carries an `AccessLevel`, so a *renewal* has to be distinguished from an *explicit level
change*. An explicit downgrade MUST remain possible: task 063's `share-user` path exists to set a
system user to View Only, and the real-Dataverse DOWNGRADE check before merge of PR #950 is specifically
about that working. So the rule cannot be "always take `max(requested, existing)`" — that would make
downgrades impossible. Candidate discriminators (an explicit intent flag, a dedicated renew route, or
treating "same level as one of the existing rows" as a renewal) are the task's first decision, and it
carries an escalation trigger for it.

**Estimated effort**: small once decided. **Blockers**: the owner's product answer. **Related**: tasks
010, 106.

---

### ISS-024 — ✅ an external *licensed* system user is refused as "not internal"

| Field | Value |
|---|---|
| **Status** | ✅ **Fixed by task 114** (branch `task/uac-r2-114`, 2026-10-06) under owner round 67, which refined the 2026-09-18 decision: a licensed user flagged external is shared with on any record except a **Restricted** one, which refuses `sprk_isexternal = true` (`user_not_internal`); a blank flag is NOT external. See `notes/task-114-isexternal-eligibility.md`. The text below is the pre-fix finding. |
| **Urgency** | next-round |
| **Filed** | 2026-09-18 (the finding itself dates from task 063, session 13) |
| **Source** | Task 063; raised as an open owner question in every handoff since |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1003 |

`POST /api/v1/external-access/share-user` refuses a system user flagged as external with HTTP 422
`sdap.access.user_share.user_not_internal`.

⚠️ **Both citations in this entry were WRONG — corrected 2026-09-19.** `InternalShareEndpoints.cs:80` is
the reason-code **constant**; the refusal branch is `:677-680`, inside `EligibilityRefusal:666-683`. And
`SystemUserIdentityResolver.cs:57` does **not** justify this refusal — it documents internal-only
**message** exclusion feeding `CommunicationAccessContext.IsInternalUser`, a different feature the share
path never calls, still pinned live by `FanOutTargetingSecuritySeamTests.cs:249-255`. Following this entry
literally would have deleted a live rule's documentation.

🔴 **There are TWO asserting test sites, not one**: `InternalUserShareContractTests.cs:94` asserts the
literal string, and `InternalUserShareTests.cs:430-441` asserts through the **constant** (`:439`) — so a
reason-code string grep misses it. That is exactly how a green suite could be reached with one site still
encoding the retired rule.

⚠️ **Licence is read NOWHERE on this path** — no licence column in `SystemUserSelect:117`, and nothing in
`src/**` reads `islicensed`/`caltype`. So the owner's stated discriminator (licence) is not implementable
as stated today; task 114 raises that as its first escalation rather than silently proxying it. Note also
that `IsExternal == null` currently REFUSES, so deleting the branch retires a fail-closed guard.

### ✅ Owner decision (2026-09-18)

**"For task 063 an 'external' licensed user is treated the same as an internal licensed user."**

So **licence, not the external flag, is the discriminator.** A licensed system user is a Dataverse
security principal and can hold a POA share; whether the directory marks them external is irrelevant to
that. The refusal should go.

### ⚠️ Why this is riskier than it looks

The old rule is **asserted by a contract test**:
`tests/integration/contract/Api/ExternalAccess/InternalUserShareContractTests.cs:94` asserts the 422 and
its reason code. So the test encodes the retired rule and **must change in the same commit as the code** —
a green suite after changing only the endpoint would mean the test was never exercising the path, and a
green suite after changing only the test would mean nothing at all.

**What must NOT change**: a *contact* is still not a security principal (project CLAUDE.md fact 4) and
still cannot be a POA share target. This decision is about **licensed system users** only, and the
contact plane must keep computing access rather than storing it. Whoever implements this should confirm
what `isExternal` on a systemuser actually denotes in live metadata before deleting the branch that reads
it — the guard may be load-bearing for some *other* distinction.

**Estimated effort**: small. **Blockers**: none. **Related**: tasks 063, 065 (the "+ User" picker),
069 (Phase-4 seam tests).

---

### ISS-025 — the status-drift check cannot see an index row that has no POML

| Field | Value |
|---|---|
| **Status** | Open — **in project** |
| **Urgency** | next-round |
| **Filed** | 2026-09-18 |
| **Source** | Found by accident while queuing tasks 109–114: I created the condition and the check passed |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1004 |

`scripts/check-task-status-drift.ps1` reconciles by iterating the **POMLs**
(`foreach ($id in ($poml.Keys | Sort-Object))`) and looking up each one's index marker. An index row with
**no corresponding POML is therefore never examined.**

Demonstrated, not theorised: after adding six `🔲 [open]` rows (109–114) with no task files, the script
printed **`task POMLs parsed : 105`, `index rows parsed : 111`** and then **"No drift: every task POML
status agrees with its index marker."** `rc=0`. Both numbers were on screen and the verdict ignored the
difference.

**Why it matters.** This script exists because completion is recorded in two places and nothing enforced
agreement — a 2026-09-03 audit found 17 disagreements across 92 tasks. It closes the *POML-stale* and
*index-stale* directions for paired tasks, but **an orphan index row is a third direction it does not
cover**: the index can advertise work that no task file backs, `task-execute <id>` then fails to find a
file, and `push-to-github` Step 1.65 passes on the way there. It already guards the inverse case (POMLs
present but zero index rows parsed, i.e. a format change) — this is the mirror of that guard.

**Suggested fix**: after the POML loop, assert the row set and the POML set are equal, and report
unpaired **index** rows as drift with their ids. Two or three lines. Keep the existing message shape so
the failure is legible.

⚠️ **Note the verdict was not wrong, it was narrow** — true about what it measured and silent about what
had changed. Same class as this project's recurring root error: *an observation taken outside the thing
being observed.* The 105/111 mismatch was printed and I nearly accepted the green over it.

**Estimated effort**: small. **Blockers**: none. **Related**: task 106 Step 10; the 2026-09-03 drift audit.

---

### ISS-026 — ✅ a DEACTIVATED organization still confers access

| Field | Value |
|---|---|
| **Status** | Open — **in project**; ✅ **owner decision received 2026-09-18** |
| **Urgency** | next-round |
| **Filed** | 2026-09-18 |
| **Source** | Found while verifying ISS-020's consumer census — by asking a question the census did not: *is the ORGANISATION itself active?* |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1006 |

**Neither query on the organization access path ever consults `sprk_organization.statecode`.**

- `BuildOrganizationGrantFilter` (`ExternalParticipationService.cs:68-72`) —
  `({orgs}) and _sprk_contact_value eq null and statecode eq 0 and {ExpiryPredicate(today)}`.
  That `statecode` is the **grant row's**.
- `QueryActiveOrgIdsAsync` (`:1092-1094`) — `statecode eq 0` is the **junction row's**.

So **deactivating a firm revokes nothing**: its grants stay active, its memberships stay active, and
every member keeps inherited access. Deactivation is the obvious operator gesture for *"this firm is
no longer engaged"* and it is a **silent no-op**.

**Strictly separate from ISS-020** — that one is an ended *membership*, this is an ended
*organization*. Arguably worse: it is the gesture an operator would most expect to work.

### ✅ Owner decision (2026-09-18)

> **"Need to check statecode and deactivate if org is inactive."**

Two halves: a **read guard** (conferring queries exclude grants/memberships of an inactive org) and a
**write action** (when an org goes inactive, deactivate its rows, so `statecode` on the row is the
single truth rather than something re-derived from the parent on every read).

⚠️ The write half needs a **scheduled reconciliation writer** — nothing in the repo writes the
junction today; those rows are maker-authored. **The same mechanism is required by ISS-020 part 4 and
by the rescoped #974**, so it must be designed **once**, on the ADR-036 `IScheduledJob`
infrastructure task 103 hardened (lease, slot guard, `AddScheduledJob<TJob>`).
`GrantExpiryReminderJob` is the working precedent — it already queries these rows daily.

⚠️ **Undeterminable offline**: whether any inactive organization currently holds active grants. Must
be counted before the read guard ships — it removes live access.

**Estimated effort**: medium. **Blockers**: shares D-1's mechanism decision. **Related**: ISS-020,
ISS-021, tasks 020, 043, 109, 110.

---

### ISS-027 — ✅ the Create To Do wizard silently DISCARDS uploaded files

| Field | Value |
|---|---|
| **Status** | Open — **in project**; ✅ **owner decision received 2026-09-18** |
| **Urgency** | next-round |
| **Filed** | 2026-09-18 |
| **Source** | Found while verifying task 093's scope — the wizard census asked "does it upload?" and this one answered "it shows a files step" |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1007 |

The wizard **shows a file-upload step, promises to associate the files, and throws them away without
telling the user.**

- Files step shown and captioned: `TodoWizardDialog.tsx:178` — *"Upload documents to associate with
  this to do, or click Next to skip."*
- `onFinish` (`:236-305`) reads `association`, `selectedActions`, `followOn` — and **never
  `context.uploadedFiles`**.
- Grep of the **entire** `CreateTodoWizard` directory for
  `uploadedFiles|uploadFilesToSpe|createDocumentRecords` → **no matches**.
- The shell does not upload either: `CreateRecordWizard.tsx` holds the state and hands it to
  `onFinish` (`:612`), but calls **no** upload method. Every other wizard uploads inside its own
  `onFinish` (e.g. `matterService.ts:243-248`).
- `resolveSpeContainerId` falls back to `() => Promise.resolve('')` (`:224`) — vestigial, a relic of
  the pre-076 client-supplied-container shape.

User sees **"To Do created!"**, no warning. **The only one of the three 2026-09-18 findings a USER
can notice.**

### ✅ Owner decision (2026-09-18)

> **"Fix; To Do needs files."**

Shape: `createTodo(...)` → `uploadFilesToSpe('sprk_todo', todoId, files)` → `createDocumentRecords(...)`.

⚠️ `uploadFilesToSpe` **requires the record id** (`EntityCreationService.ts:479-484`, `:475`) —
create-first is compiler-enforced since task 076 changed its arity. Do **not** use
`uploadFilesWithoutRecord`: the to-do exists by then.

⚠️ `sprk_document` **can** reference a to-do — `sprk_relatedtodo → sprk_todo`
(`Spaarke.Dataverse/Models.cs:214`). Three prior records in this repo wrongly claimed it could not,
each having looked for a bare `sprk_todo` column and never the `sprk_related*` family
(`Models.cs:393-399`). Do not make that mistake a fourth time.

Decide and record: a partial upload failure should surface as a **warning** on the success panel
(the `warnings` array `onFinish` already returns), not discard a created to-do — matching
`matterService.ts`'s soft-warning contract.

**Estimated effort**: small-medium. **Blockers**: none. **Related**: tasks 076, 093.

---

### ISS-028 — ✅ a 409 saying "did not take effect" has already written the level

| Field | Value |
|---|---|
| **Status** | Open — **in project**; ✅ **owner decision received 2026-09-18** |
| **Urgency** | next-round |
| **Filed** | 2026-09-18 |
| **Source** | Found while verifying the ISS-023 renewal-level design |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1008 |

The write happens **before** the refusal in `GrantExternalAccessEndpoint.cs`:

- `:248` — `levelChanged = survivor.AccessLevel != requestedLevel`
- `:250-260` — `UpdateAsync` writes `sprk_accesslevel = requestedLevel`
- `:306-319` — **only then** the ADR-003 conferral check returns 409 `sdap.grant.expired_not_restored`

whose message says *"it still confers no access. Re-send with an expiryDate to restore it."* The
level has already changed.

**Precise scope**: bites **only** when expiry is absent **and** level differs (`:281-282` correctly
notes a supplied expiry resolves first). **Pre-existing** — task 106 changed the *election*, not this
ordering. **Unpinned**: `GrantLifecycleCharacterizationTests.cs:812-825` sends the **same** level, so
`levelChanged` is false and the write is skipped — the one test aimed at this path cannot see it.

**The detail worth keeping**: task 106's own comment (`:296-302`) cites *"the ADR-003 ordering
below"* as **load-bearing and true**. It is — for *expiry*. It is wrong for *level*. A comment
vouching for an ordering is what stopped anyone asking what else that ordering covers.

### ✅ Owner decision (2026-09-18)

> **"Fix."**

Move the conferral check **ahead of** the write, so a refused request mutates nothing — ADR-003's
"do not report success over a grant that confers nothing" should also mean "do not mutate the row you
are about to refuse". Then pin it: send a **different** level and assert the level is unchanged after
the 409.

**Folds into task 113** — same endpoint, same region, and 113 already opens this file for ISS-023.

**Estimated effort**: small. **Blockers**: none. **Related**: tasks 010, 106, 113.

---

### ISS-029 — the drift check's index-row parser keeps the WRONG line for eight task ids

| Field | Value |
|---|---|
| **Status** | Open — **in project** |
| **Urgency** | next-round (it gates two workflows) |
| **Filed** | 2026-09-19 |
| **Source** | Found while authoring task 116 (ISS-025 / #1004) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1009 |

`Get-IndexMarkers` keys a hashtable by task id — `$map[$m.Groups[2].Value] = $m.Groups[1].Value.Trim()`
(`scripts/check-task-status-drift.ps1:80`) — so **last write wins**. Against this project's index the row
regex **matches 119 lines but yields only 111 distinct ids**: eight match twice, and the second hit is
**not a status row**. It comes from the "Dependencies added 2026-09-15" table (`| 055, 064 | 105 | … |`
matches as id=`064`, marker=`055,`) and from the accuracy-audit table (`| **107** | … |` matches as
id=`107`, marker=`**`).

Affected ids: **036, 064, 082, 088, 093, 094, 095, 107**.

**Green today by luck, not construction.** A marker of `**` carries no `[done]` token and no ✅, so it
reads as *open* — and all eight are currently open on both sides, so the wrong marker coincidentally
agrees with reality.

**Two consequences**, in a script `/push-to-github` Step 1.65 and `task-execute` Step 10 both treat as a
gate (exit 1 = do not proceed):

1. The day any of those eight completes, the reference row overrides its real ✅ and the **existing**
   check reports **phantom drift**.
2. ISS-025's set comparison, layered on this parser, would report a **false orphan** the first time a
   reference table names a task with no POML — so fixing #1004 without this makes the new assertion
   unreliable in exactly the direction that erodes trust in it.

**Distinct from ISS-025 (#1004)**: that is the *missing comparison*; this is the *parser that feeds it*.
The parser decision has to be settled first — you cannot diff two sets while one is assembled from prose
tables.

⚠️ Do **not** reformat `TASK-INDEX.md` to suit the parser; that is an owner escalation, not a licence.
⚠️ Match the bracketed ASCII token, never the emoji (G-16: grep-class tools silently return 0 above
U+FFFF; 🔲 is U+1F532).

**Estimated effort**: small. **Blockers**: none. **Home**: folded into **task 116**, whose POML already
carries it as an acceptance criterion and an escalation trigger — 116 must make the
status-row-vs-reference-row decision before it can diff sets. If 116 ships first, this needs its own task.

---

### DEF-002 — Contacts cannot work with a matter's or work assignment's children (task 056)

| Field | Value |
|---|---|
| **Status** | Deferred to a new project (owner round 59, 2026-10-05) |
| **Urgency** | next-round (owner called contact coverage of children "CRITICAL" in C10) |
| **Filed** | 2026-09-30 (as #1072); deferred 2026-10-05 |
| **Source** | Session-26 defect C10; task 056; scope review [`notes/batch5-scope-review-2026-10-05.md`](batch5-scope-review-2026-10-05.md) row 056 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1072 |

New external module registrations so contacts can reach a matter's or work assignment's events, communications,
memos, analyses and documents (today events and upload exist only under projects,
`ExternalProjectDataEndpoints.cs:106-222`). **Deferred, not cut:** a new capability with no consumer yet. No external
screen shows these children, and the Documents widget is a read-only grid. Ship it with the SPA screens that use it.
055 is cut (children inherit through the core-ancestor stamp), so a future 056 scopes by the stamp. 057's scenarios
move with it.

---

### DEF-003 — Evaluator versioning + point-in-time access replay (task 088, FR-32 read half)

| Field | Value |
|---|---|
| **Status** | Deferred to a new project (owner round 59, 2026-10-05) |
| **Urgency** | someday (no consumer asking) |
| **Filed** | 2026-10-05 |
| **Source** | Task 088; scope review [`notes/batch5-scope-review-2026-10-05.md`](batch5-scope-review-2026-10-05.md) row 088 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1303 |

"Who could see record X on date D, and why": an `EvaluatorVersion`, injectable evaluator inputs, and a replay entry
point over Dataverse field audit. 🔴 **FR-32 point-in-time replay, and success criterion 9, remain formally UNMET in
UAC-r2** (the owner accepted this in round 59). **No data is lost:** Dataverse auditing has been on for every access
table since 2026-09-10. 087 (the custom append log) is cut, so a future replay reconstructs from Dataverse audit.

---

### DEF-004 — Attestation seam tests + architecture docs (task 089, FR-32 closure)

| Field | Value |
|---|---|
| **Status** | Deferred to a new project (owner round 59, 2026-10-05) |
| **Urgency** | someday |
| **Filed** | 2026-10-05 |
| **Source** | Task 089; scope review [`notes/batch5-scope-review-2026-10-05.md`](batch5-scope-review-2026-10-05.md) row 089 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1304 |

Tests and docs for DEF-003, so it follows DEF-003. Task 090 records one known-gap line (FR-32 unmet) in the
architecture docs instead.

---

### DEF-005 — Upload collision: ask before the bytes move (task 094)

| Field | Value |
|---|---|
| **Status** | Deferred to a new project (owner round 59, 2026-10-05) |
| **Urgency** | someday |
| **Filed** | 2026-10-05 |
| **Source** | Task 094; scope review [`notes/batch5-scope-review-2026-10-05.md`](batch5-scope-review-2026-10-05.md) row 094 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1305 |

A pre-flight, record-keyed `(entity, recordId, name)` existence probe, so the user is asked before a large upload
(up to 250 MB) moves its bytes; plus "Use existing" once DEF-006 lands. **No data loss today:** the server refuses
duplicates (`93d5e673e`) and the two-option 409 dialog exists (`09025ab39`). It is a speed-up that needs a new endpoint.

---

### DEF-006 — Document ↔ record multi-association via an intersection entity (task 095)

| Field | Value |
|---|---|
| **Status** | Deferred to a new project (owner round 59, 2026-10-05) |
| **Urgency** | someday |
| **Filed** | 2026-10-05 |
| **Source** | Task 095; scope review [`notes/batch5-scope-review-2026-10-05.md`](batch5-scope-review-2026-10-05.md) row 095 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1306 |

One document filed to several matters or projects (owner chose an intersection entity, not native N:N). Today a
document has two lookup slots per record type. Needs schema work and a product decision on whether a link grants access.

---

### ISS-031 — Two record-target authorization filters do the same job (FinanceAuthorizationFilter vs RecordRouteAccessAuthorizationFilter)

| Field | Value |
|---|---|
| **Status** | Open — **future project** (class (b) maintainability under owner round 56; owner round 59 item 7) |
| **Urgency** | next-round (after UAC-r2 tasks 165–167 land) |
| **Filed** | 2026-10-05 |
| **Source** | Scope review [`notes/batch5-scope-review-2026-10-05.md`](batch5-scope-review-2026-10-05.md), side finding 1 (found via task 170, which round 59 cut) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1307 |

`FinanceAuthorizationFilter` (through `AuthorizationService.GetCallerRecordAccessAsync` → `IAccessDataSource`) and
`RecordRouteAccessAuthorizationFilter` (through `CallerRecordAccessProbe.GetCallerRightsAsync`; task 159's
fixed-entity-set overload at `EventEndpoints.cs:97/133/150`) answer the same question with different denial shapes.
Renaming the first (task 170) would have hidden the duplication. **Suggested fix:** converge on one filter and update
`RouteAuthorizationGuardTests`'s recognised-filter list in the same change. Not now: the route-sweep tasks are in
flight on the same routes.

---

### ISS-032 — Regression test owed: search authorization filters with a real-shape principal (090)

`SemanticSearchAuthorizationFilter` / `RecordSearchAuthorizationFilter` and their handlers need a test whose principal carries the long-form `oid` claim AND a `NameIdentifier` that differs from it. A perturbation of the oid fix left 45 tests green (archive L3821–3835). Owner: task 090 wrap-up.

### ISS-033 — Bare 401 from `TypedResults.Unauthorized()` has no ProblemDetails (ADR-019) (090)

Wrap-up candidate: make the 401 answer a ProblemDetails like every other refusal (archive L4761). Owner: task 090 note.

### ISS-034 — #969 residuals: not this project's (CI lane)

`sdap-ci.yml:799` calls `listComments` unpaginated; the `createComment` branch may be broken; two redundant `continue-on-error` full-suite runs remain (archive L1712). Tracked on #969 (open, the CI lane). UAC-r2 does not take CI-workflow work (owner 2026-09-07).

## Release disposition review (2026-10-16, owner directive)

> **Owner, 2026-10-16:** *"ensure that none of these are required or important for uac-r2 release; if any are determined that they should be addressed now then move into open work items; otherwise determine if they are never important then remove and if should be done in the future then clearly mark why deferred and add to github issues / deferred list".*
> Every item below has a GitHub issue; the reason is also on the issue. **NEVER**: none. Every deferred item is a real gap or capability, not noise.

### NOW (moved into open work)

| Issue | Item | Where |
|---|---|---|
| #1755 | Secure provisioning: a client disconnect after the container create leaves it unrecorded (Step 7) | PR #2024 |
| #1735 (create-POST site) | Caller cancel during the create POST strands a container | PR #2024. The `SpeAdminGraphService` site goes to sdap-SPE-admin-app-r2. Orphan sweep: FUTURE (below) |
| #1350, #1752 (link half) | Share-link route dead (502) and a latent Secure / No Access bypass | **Done**, PR #2021 `b1eaecb49` (task 012 closed) |
| #1010 / ISS-030 | Manage Access shows no grants to non-root users; a failed read looks like "no grants" | Task 099 amendment 4 (D-11 ownership plus gated BFF read) |
| #1576 | Disabled users resolve; the shared OBO default header | PR #2025 |
| #1620 | Owner unshare via the owner-aware revoke | PR #2016 |
| #1363 | Demo SPE writer marker and expiry | PR #2017 |
| #994 | Playbook Share bit | **Done**, PR #2013 `0ccc75b4c` |
| #1077 / 153 §7, 062 NFR-05 | Owner live checks | UAT checklist |
| **#2027** (new, 2026-10-16) | Customer environments: provisioning never sets org auditing (`isauditenabled`) or retention, and FR-32's interim audit trail depends on both | **Release-relevant.** The code belongs to customer-provisioning-orchestration-r1 (the H6 org-settings contract), handed over with the facts. The retention value is an owner decision (recommended -1, Forever) |

### FUTURE (deferred, with the reason and the trigger)

| Issue | Item | Why it is not needed for the uac-r2 release | Trigger / owner |
|---|---|---|---|
| #1303 (absorbs #1304) | 088/089 evaluator versioning, point-in-time replay, attestation | No history is lost while Dataverse auditing is on for the access tables. "Who could see X on date D" is answered by audit review. The FR-32 known gap is stated in spec/README | The first attestation or legal-hold request; after uac-secure-project-r3's family model |
| #1305 | 094 upload collision: ask before the bytes move | Owner round 59: a capability, not a defect. The server refuses duplicates (`Fail`) and the 409 dialog exists, so no data is lost | A future project; "Use existing" needs #1306 |
| #1306 | 095 document-to-many-records intersection entity | Owner round 59: a capability. Two lookup slots per type work today | A product decision on whether a link grants access |
| #1307 | Two record-target authorization filters | Both are caller-scoped and fail closed (`AuthorizationService.cs:265-278`). Maintainability, not a leak | After task 036 (the FR-20 swap on the same seam), or uac-secure-project-r3 |
| #1313 | The 165 binding backfill skips a secret-less (MI-FIC) config | Fails closed. New environments stamp the binding at container create (`ContainerCreationStampContractTests`), so the backfill is only for pre-165 containers. The dev Model 1 container belongs to the untouchable secure project `65a3fab2` | The BFF SPE admin plane supports MI-FIC configs (D16). Shares its fix with the #1735 orphan sweep |
| #1735 (orphan sweep) | Reconciliation sweep for containers committed but never bound | #2024 closes the cancel windows. Only a create-POST timeout after Graph commits remains | With #1313's code fix |
| #962 | PrivilegeGroupResolver counts page 1 twice | RAG uses it as a membership filter, so duplicates change no answer | No active owner (ai-architecture-redesign-r2 dormant). A two-line fix for the next editor of `Services/Ai/Security` |
| #971 | Singleton ServiceClient `LastException` crosstalk | No access path branches on exception text. Re-check under client 1.2.26 first | Needs an owner (Board #2) |
| #972 | Workspace layout: a failed default-clear still writes a new default (two defaults) | Workspace UI correctness, not access control. The user can reset it | Needs an owner: the next Workspace/dashboard round |
| #989 | `JobContract` typed requester (oid + tid) | Prerequisite P2 of ADR-052 §6 conditional impersonation. No uac-r2 handler impersonates the requester | The first job handler that impersonates |
| #991 | TipTap 2.x GHSA-cp6q-959q-f8rh | Compose editor dependency, unrelated to access control. Fixed only in 3.x (a major upgrade) | The next active Compose round (compose-r7 never started) |
| #992 | `@xmldom/xmldom` 0.8.13 (8 HIGH) and dompurify 3.4.7 in LegalWorkspace's lockfile | Pre-existing on master and unrelated to access control. **HIGH CVEs, so it needs an owner soon** | Needs an owner for front-end dependency hygiene (Board #2) |

### OTHER PROJECT (owned and active elsewhere; not needed for the uac-r2 release)

| Issue | Item | Owner |
|---|---|---|
| #1072 | 056 remainder: external event create, communications, memos, analyses | SPA-external-access-platform-r3. FR-27's acceptance is met |
| #988 | Service Bus Entra-only (remaining: the connection-string fallback, dev/platform namespaces) | customer-provisioning-orchestration-r1. Done for customer stamps by T244 |
| #993 | SpeAdmin `DataverseWebApiClient` takes the singleton `TokenCredential` | sdap-SPE-admin-app-r2 |
| #1574 | BFF auth pipeline hardening (agent audience, single Admin role, CORS echo, token logger) | spaarke-auth-system-of-record-r1 (ISS-017) |
| #1355 | Register sprk_signal / sprk_decisionrecord as secure children; D-113 | spaarke-ontology-platform-r1 (D-113 amended 2026-10-16) |
| #1752 (hard-delete half) | Hard-delete relocated sources on secure transition | The secure-transition container-migration project (scoped out 2026-08-31; `notes/finding-secure-transition-container-migration.md`) |

### ALREADY DONE (closed)
#1563 (Model 1 guests, auth-system-of-record), #1364 (the provisioning hand-off for `sprk_noaccessentry`), #1350.

### ISS-030 — the Manage Access modal's existing-grants list is invisible to non-root users, and the failure looks like "no grants"

| Field | Value |
|---|---|
| **Status** | Open — **scheduled in task 099, amendment 4 (2026-10-16)**: D-11 team ownership on create plus a backfill, and a gated BFF read |
| **Urgency** | next-round (access-control UI correctness; not a data-loss or privilege-escalation path) |
| **Filed** | 2026-09-22 |
| **Source** | Tip from the `spaarkeai-word-add-in-r1` session during BFF deploy coordination; **verified independently here against code AND live dev data** |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1010 |

**Two defects that compound.**

**(a) Grant rows are created app-only and never own themselves into a child BU.**
`GrantExternalAccessEndpoint`'s create payload (`:666-700`) sets the root bind, `sprk_accesslevel`,
`sprk_granteddate`, optionally `sprk_Contact` / `sprk_GrantedBy` / `sprk_expiresdate` /
`sprk_Organization` — and **never `ownerid`**. The BFF writes app-only, so ownership defaults to the
BFF application user, which sits in the **root** business unit.

**Live confirmation (dev, 2026-09-22)** — not inferred:

| Owning BU | Active grants |
|---|---|
| **Spaarke** (the ROOT — every other BU lists it as `parentbusinessunitid`) | **28** |
| Spaarke Demo (a child) | 1 |

**(b) The modal reads those rows in USER context, and swallows the failure.**
`src/client/pcf/TrackingFieldTrio/index.ts:805` —
`this.context.webAPI.retrieveMultipleRecords(EXTERNAL_ACCESS_ENTITY, options)` — is a host-context
`Xrm.WebApi` read, not a BFF call. A user in a child BU whose role grants **Deep** depth on
`sprk_externalrecordaccess` traverses **downward only** and therefore cannot see a row owned by the
root BU. The read is wrapped in:

```ts
} catch { return []; }
```

so a permission failure returns an **empty list**, which the UI renders identically to "nobody has
access to this record."

**Why nobody has hit it**: the people testing hold System Administrator (root BU / Organization
depth), so they see all 28 rows. The defect is invisible to exactly the population most likely to test.

**Consequence**: a non-admin with legitimate Manage Access rights opens the modal on a record that HAS
external grants and is told it has none. They may re-grant access that already exists, or conclude
nobody has access and fail to revoke someone who does. The access is real and conferring throughout —
only the UI's view of it is empty.

🔴 **This is task 108's defect shape in the client**: an access read whose failure is indistinguishable
from an empty result. 108 fixed exactly this on the server (`GetPrincipalAccessAsync` returning an
empty list on failure → strict read + `SweepComplete`). The same reasoning applies here and the fix
should follow the same principle — **distinguish "no grants" from "could not read grants"**, and never
render the second as the first.

**Fix directions (not decided — needs its own task):**
1. **Stamp `ownerid` on create** — the precedent is `sprk_matter`, which is assigned to a child BU's
   default Owner team. This is the same root-BU ownership defect the `spaarkeai-word-add-in-r1`
   project is fixing in its task **080** for `sprk_document` / `sprk_communication` / `sprk_todo`.
   ⚠️ Coordinate: a shared ownership convention is better than two projects inventing one each.
2. **Or read the grants through the BFF** (app-only, already authorization-gated by
   `DelegationRuleFilter`) instead of host-context `Xrm.WebApi` — consistent with v1.0.31's own
   direction of travel, which moved the *gate* server-side for exactly this class of reason.
3. **Independently of 1 and 2**, the bare `catch { return [] }` must stop reporting a failed read as an
   empty one. That part is a defect on its own terms whatever the ownership decision.

**Not yet verified**: whether an actual non-admin user is currently affected in dev (would need a test
user in a child BU with Deep depth on this table). The ownership data and the code path are confirmed;
the end-user symptom is inferred from Dataverse depth semantics and has NOT been reproduced.

---

#### 🔴 Amendment 2026-09-22 — the "`sprk_matter` precedent" is RETIRED, the ADR citation is WRONG, and both candidate conventions are broken in different ways

**(1) Fix direction 1 above cited a precedent that may not exist.** The `spaarkeai-word-add-in-r1`
session, which supplied it, retracted it the same day: *"I said `sprk_matter` is the precedent to copy…
That was an inference from LIVE DATA. I had not found the code that does it, and going looking just
now, I still haven't."* Matter rows do **look** team-owned, but no BFF code has been found that makes
them so — it may be a plugin, the model-driven UI, or manual assignment. **Do not conform to it.**

**(2) What IS in code is the OPPOSITE shape — caller-ownership.** Verified here independently:
`OfficeService.cs:1464` and `:1593` set `entity["ownerid"] = new EntityReference("systemuser", ownerGuid)`,
and `IOfficeService.cs:175` documents the parameter as *"Caller's resolved `systemuserid` for `ownerid`
attribution (ADR-024); null → app-owned."*

**(3) 🔴 That code comment MISCITES ITS ADR, and we would both have propagated it.** **ADR-024 is the
Polymorphic Resolver Pattern and contains ZERO mentions of `ownerid`, ownership, or business unit**
(grep-verified). The citation is simply wrong. The ADR that actually governs record ownership is
**ADR-034**, and specifically **amendment A1.1 — authored by THIS PROJECT** (task 043, owner-approved
2026-09-17, CLAUDE.md §6.5 path B), which makes `ownerid` / `owningteam` / `owningbusinessunit`
**structurally conferring on the authorization surface without a registry entry**.

**(4) So the decision is ours to get right, and BOTH candidates have a named failure mode:**

| Convention | Failure mode |
|---|---|
| **Caller-ownership** (`ownerid` = acting user) — what the code does today elsewhere | Each grant row is owned by whoever created it. Grants are records **a team must see and manage**; this gives each user their own island. Wrong shape for this table. |
| **Team / BU ownership** | 🔴 **ADR-034:76 says this breaks our own membership resolution**: *"discovery binds the FIRST matching target and `IncludedIdentityTables` starts at `systemuser`, so a polymorphic Owner column always resolves to SystemUser and binds the caller's own id — on a team-owned record `ownerid` holds the TEAM's id and never matches."* |

ADR-034:76 also records that omitting owner-based membership **caused a production outage once
already** — R7 W12 task 130 (2026-06-30): *"`sprk_matter` resolved rows=0 for a user who owns 44
matters via `ownerid` … verified via raw SQL."* This is not a theoretical axis.

**Consequence for this issue**: fix direction 1 is **not** a matter of copying a convention; it is a
real design decision with an owner-level tension, and it should not be taken by inheriting either
project's shape. Recorded as blocked pending `spaarkeai-word-add-in-r1` task 080 establishing which
convention is real — with the ADR-034:76 hazard passed to them, since their 080 is about to choose.

#### ✅ SPLIT OUT — the silent `catch` is a SEPARATE defect and must not wait on ownership

Per the same exchange, and correct: **fixing ownership does NOT close the `catch { return [] }`.**
Correct ownership removes the common *trigger*; the catch still converts **any** transient failure —
throttling, a network blip, a token refresh — into *"nobody has access to this record"*, indistinguishable
from a true empty result.

It is also the more dangerous half of this issue. A 403 fails loudly; a confident empty list does not.

**Therefore**: fix direction **3** is severable, has no dependency on the ownership decision, and should
be scheduled on its own. If ownership is fixed first and the symptom disappears, the silent catch
becomes much harder to justify prioritising later — and it will still be lying.

#### 🔴 Amendment 2026-09-22 (2) — the team-ownership hazard is CONFIRMED at a call site, and our own ADR stated its mechanism WRONG

The `spaarkeai-word-add-in-r1` session refused to accept the hazard on the strength of an ADR line it
could not read, and asked for the call site. Correct of them on both counts — and tracing it falsified
our own wording.

**The hazard is REAL. Call site, three parts:**

| Step | Location | What it does |
|---|---|---|
| 1 | `MembershipFieldDiscoveryService.cs:531-534` | an `AttributeTypeCode.Owner` attribute is given **synthetic** targets |
| 2 | `:94-95` | those come from hardcoded `OwnerAttributeTargets = new[] { "systemuser", "team" }` — **`systemuser` first** |
| 3 | `:288-300` | the scan walks `lookup.Targets` **in order** and `break`s on the first hit in `identityTypeByTable` |

So a polymorphic Owner column binds **SystemUser**, compares against the caller's own `systemuserid`,
and on a **team-owned** record — where `ownerid` holds the *team's* id — never matches.

**🔴 What we got wrong.** A1.1 said the ordering came from *"`IncludedIdentityTables` starts at
`systemuser`"*. **It does not.** The scan tests against `identityTypeByTable`, which is a **dictionary**
and therefore unordered; operator configuration order is irrelevant. The determinant is the **hardcoded
`OwnerAttributeTargets` array**.

**This makes the hazard WORSE, not weaker**: it cannot be configured away. Reordering
`Membership:IncludedIdentityTables` would change nothing. ADR-034 A1.1 corrected accordingly.

**Status of the hazard for cross-project use**: now resting on a **code path plus** the R7 W12 task 130
production symptom (`sprk_matter` rows=0 for a user owning 44 matters via `ownerid`, verified by raw
SQL) — **not** on our ADR text. That matters because, per CLAUDE.md §6.5 path B, an amendment must merge
before or alongside code that depends on it, and **A1.1 lives only on `work/unified-access-control-r2`,
which is unmerged** (PR #950, 27 tasks still open). Nobody outside this branch can read it. Any other
project must cite the **call site**, not A1.1.

**Net effect on fix direction 1**: team/BU ownership now looks close to disqualified for any table whose
rows must resolve through membership — but the decision still belongs to a task, not to this register
entry.

#### Amendment 2026-09-22 (3) — SCOPING: the Owner hazard probably does NOT settle this table's ownership, so access semantics must

The `spaarkeai-word-add-in-r1` session raised the right challenge: the Owner-binding hazard is confirmed
**for the resolver**, but it only bites where an entity's Owner column is actually consumed by
membership resolution — which is not automatic. Checked:

**`CanonicalAccessConferringRegistry` (`MembershipOptions.cs:300-372`) holds SEVEN entities:**
`sprk_matter` · `sprk_project` · `sprk_workassignment` · `sprk_event` · `sprk_invoice` · `sprk_todo` ·
`sprk_analysis`.

🔴 **`sprk_externalrecordaccess` is NOT among them.** Every registered column is a maker-authored
`sprk_assigned*` Contact/Organization lookup; **no registry entry names an Owner column at all**.

**Consequence for fix direction 1**: the team-ownership hazard most likely does **not** decide this
table, which throws the choice back onto **access semantics** — and there, the two options invert:

| Option | Fit for a GRANT row |
|---|---|
| **Caller-ownership** (what `OfficeService` does, and the likely answer for a document someone saves) | 🔴 **Poor.** Each grant becomes an island owned by whoever created it. Grants are records **several people must see and manage** — the modal's whole purpose. |
| **Team / BU ownership** | Better matches "a team administers these grants" — *if* the resolver hazard genuinely does not reach this table. |

⚠️ **So `spaarkeai-word-add-in-r1` task 080's answer may be RIGHT for documents and WRONG for grants.**
ISS-030's ownership half must **not** simply adopt 080's convention; it must re-derive for this table.
That reverses the earlier plan in amendment (1) to conform to 080.

**🔴 NOT RESOLVED — the question a fix task must answer first.** ADR-034 **A1.1** makes the platform
ownership columns *"structurally conferring on the authorization surface **WITHOUT a registry entry**"*.
Whether that pulls a **non-registry** entity's Owner column into the surface — which would make the
hazard bite `sprk_externalrecordaccess` after all — was **not** established here. Registry membership
was checked; the structural-ownership path was not traced to its call site. **Do not treat "not in the
registry" as "hazard does not apply" without tracing that path.**

Also recorded, per the same session's refinement: *"the hazard cannot be configured away"* is very
nearly true but overstated. Reordering `IncludedIdentityTables` is inert (it materialises to an
unordered dictionary), **but removing `systemuser` from it entirely WOULD** make the scan fall through
to `team`. That is not a workaround — it would break every user-owned membership resolution in the
product — so the honest phrasing is **"the only configuration that touches it is disqualifying,"** not
"no configuration touches it." The first closes the door; the second invites someone to try it.

#### ✅ Amendment 2026-09-22 (4) — OWNERSHIP HALF **DECIDED** by owner decision D-11; the hazard is re-filed as a resolver defect

**The owner settled the convention directly** (2026-09-22): *"records are owned/assigned to the acting
user's BU default owner team — not the individual user."* Full record: `owner-decision-brief-2026-09-18.md`
§ **D-11**.

So fix direction **1 is decided**: `sprk_externalrecordaccess` rows get `ownerid` = the **default Owner
team of the acting user's BU** (`isdefault = true` AND `teamtype = 0` — **both** predicates required).
`owningbusinessunit` derives and is never set directly. Precedent: `CommunicationEnrichmentService.cs:712`.

**Amendment (3)'s reversal is itself now moot, and both paths converged.** (3) reversed the plan to
conform to `spaarkeai-word-add-in-r1` task 080, because caller-ownership would make each grant an island
owned by its creator — wrong for records a team must manage. 080 then landed **team-ownership**, which
is precisely the shape argued for here. Same answer, reached independently on this table's own
semantics rather than inherited. The reversal was still correct at the time: it is why this entry
records grant-specific reasoning instead of a borrowed convention.

**Implementable directly**: `GrantExternalAccessEndpoint.cs:330` already resolves the acting user
(`ResolveGrantedBySystemUserIdAsync`), so only the BU → default-team resolution and the `ownerid` bind
are missing.

#### 🔴 The Owner-binding hazard is NO LONGER an input to this decision — it is a separate defect

Re-filed as **issue #1011**. The reasoning was backwards: the hazard is a **defect in the membership
resolver** (it cannot bind a team-owned Owner column), not evidence about what ownership *should* be.
Team ownership is how Dataverse does BU-scoped access; choosing per-user ownership to dodge a resolver
limitation would have let a tool defect dictate the security model. Fix belongs in the resolver.

**The unresolved structural-ownership question moved to #1011 with it, and matters MORE now**: if A1.1's
without-a-registry-entry rule pulls non-registry entities' Owner columns into the surface, then
team-owned grants **and** team-owned documents both go dark in membership queries — a shared defect with
a shared fix.

⚠️ **Verification note**: measured 2026-09-22, **172 of 186 `systemuser` rows** (⚠️ **unfiltered — NOT
enabled-only**; `isdisabled = false` is rejected by the query surface as *"Condition not supported"*, and
an earlier draft's "enabled" qualifier was wrong. Corrected after `spaarkeai-word-add-in-r1` reproduced
the figures and caught the mismatch. Conclusion unaffected: root is ~92% on any filter) sit in the ROOT BU**, where
this convention resolves to root's own default team and nothing changes. **Verify with a child-BU test
user** (Test User 1 is in "Spaarke Business Unit 1"); testing as a root-BU administrator will show no
difference and would be misread as the fix failing. 🔴 **The symmetric half matters equally: a root
account cannot distinguish a working fix from a no-op, so a SUCCESS reported from root is as meaningless
as a failure.** Testing from root proves nothing in either direction; `Test User 1` in `Spaarke Business
Unit 1` is the only account that exercises the convention, and "no change from root" is the **expected**
result rather than a defect to chase. (Symmetric framing credit: the `spaarkeai-word-add-in-r1` session.)
User relocation remains out of scope per owner
direction 2026-09-09.

**Unchanged and still severable**: fix direction **3**, the `catch { return [] }` at
`TrackingFieldTrio/index.ts:805`. It has no dependency on any of the above and should be scheduled on
its own.

### 2026-11-22 — post-wrap-up, filed from the #1821 follow-ups (SecureChild reconciliation jobs)

Filed by the #1821 follow-up session during the adversarial review of PR #2957 (#2745, #2746). uac-r2 owns it. Its
siblings #2745 and #2746 (PR #2957) and #2750 (PR #2958) are being fixed in scope, so they are not deferred.

| ID | Title | GitHub Issue |
|---|---|---|
| D-2959 | Direct share pass: a capped listing moves the watermark to its horizon with no overlap, so a row stamped before the horizon but committed after the read waits for the rolling sweep. Not only a late grant: the pass also revokes (Restricted or tainted parent, non-participant shares), so a missed change can also delay a revoke. Proposed fix: bound the capped watermark by `startedAt - DirectOverlap`, the `WatermarkAfter` rule PR #2958 adds to the sibling job, and key it (#2745) only at an instant older than that | https://github.com/spaarke-dev/spaarke/issues/2959 |

### 2026-11-23 — filed from the #1821 follow-ups (mutation catch-up run 45178690788)

Test-strength gaps, not a production defect. Survivors on the lines #2745/#2746/#2750 changed are covered in the #1821 session's own tests-only PR (uac-r2 reviews it); the rest are deferred here.

| ID | Title | GitHub Issue |
|---|---|---|
| D-2989 | ~340 pre-#2958 mutation survivors in `SecureChildReconciliationJob.cs` (52.4% score) and `ChildAccessPermissionReconciler.cs` (51.0%) | https://github.com/spaarke-dev/spaarke/issues/2989 |

### 2026-11-22 — filed from the fm 056b review (private Direct messages)

Accepted as a known limit of fm task 056b (approved at 2967cd5bd8). uac-r2 owns it.

| ID | Title | GitHub Issue |
|---|---|---|
| D-2979 | A Direct message's owner is not held: an Assign made outside the BFF widens who reads it and is never reverted | https://github.com/spaarke-dev/spaarke/issues/2979 |

### 2026-10-28 — filed from the ebilling 086/098 reviews

| ID | Title | GitHub Issue |
|---|---|---|
| D-2368 | Unsecure and ordinary creates fail on tables no default team can read (stored file, procedure assignment, rule set, policy); fix option (a), pending owner, built in 194b | https://github.com/spaarke-dev/spaarke/issues/2368 |
| D-2377 | /invite-and-grant: an internal user's email with no active contact still gets a CIAM invite (task 193 review) | https://github.com/spaarke-dev/spaarke/issues/2377 |
| D-2378 | 194b K-a: undetermined rows from bad data block their own root's Unsecure | https://github.com/spaarke-dev/spaarke/issues/2378 |
| D-2379 | 194b K-b: the ordinary-moves time slice does not bound a single root's walk | https://github.com/spaarke-dev/spaarke/issues/2379 |
| D-2380 | 194b K-c: RecordCreationService Repair has no live caller (field-mapping decides) | https://github.com/spaarke-dev/spaarke/issues/2380 |
| D-2381 | 194b K4: an undetermined Signal or Decision Record (read fault) blocks its root's Unsecure | https://github.com/spaarke-dev/spaarke/issues/2381 |
| D-2371 | Granting access to an inactive contact: /grant writes a dormant row, the contact-side route refuses (owner to choose one rule) | https://github.com/spaarke-dev/spaarke/issues/2371 |
| D-2369 | read_query and semantic search: base completeness and labels on the caller-visible result set (tracked with task 191) | https://github.com/spaarke-dev/spaarke/issues/2369 |
| D-3153 | Cross-ref (owned by spa-r4, D-39): workforce record tabs use one `assigned-work` code over five tables; per-tab codes, each ceiling-mapped to its own table, in WorkforceRoleCeilingGate (uac task 186's file); UX only, each fetch is ceiling-checked | https://github.com/spaarke-dev/spaarke/issues/3153 |
| D-3143 | Cross-ref (owned by ebilling-r1, ISS-054): external-visibility registry has no marker for never-external reference tables outside the lineage (sprk_procedure, sprk_procedureversion); fail closed today (Undecided → Hidden); separate marker, revisit with/after ebilling task 121 | https://github.com/spaarke-dev/spaarke/issues/3143 |

## Closed

*(none yet)*

### #3849: notification writers outside the action seam (filed 2026-12-06, #1548 review)

Nine writers call `NotificationService.CreateNotificationAsync` directly and skip the per-recipient record check that #1548 adds to the seam. Filed under the wrap-up rule; each needs routing through the seam or a stated reason, plus an ArchTest.

## #3861: flagged-user Office edit of a secure document (191i AC-8)

Found 2026-12-07 in the 191i step 11 part B live gate. SharePoint Embedded refuses the per-item writer invite for a flagged member account ("sharing scenario not supported" on the container). The Office route fails closed with 503 and makes no grant, but the 503 text says "try again shortly", which is misleading for a refusal that will not change. Not fixed under wrap-up: access holds (no grant is made); the feature does not work. Next step: a read-only investigation plus one test with a guest recipient.
