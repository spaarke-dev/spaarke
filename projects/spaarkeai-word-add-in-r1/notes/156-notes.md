# Task 156 — re-filing an email document re-files its Communication

Worktree `C:\wt156`, branch `task/wai-156-email-doc-refile-delegates`, from origin/master 263989db3a (2026-12-13). Gate met: 154 (#3777), 159, 155, 158, 160 and field-mapping-r1 080 (#3685) are on master. No open PR touches the task's files (33 checked).

Status (2026-12-15): **code built (156a–d), merged with master (f1940c75a6). Fixing the independent Opus review's findings; then PR and uac-r2's two passes.**

### Rulings after the plan (uac-r2, 2026-12-15)
- **Parent-document rule.** It is narrowed, and applies through one shared gate rule on every path. `sprk_relatedcommunication`, `sprk_email` and `sprk_isemailarchive` are refused on every document. `sprk_parentdocument` is refused only when:
  - the document is an email document (including moving it away from its archive, and clearing it); or
  - the new parent would make it one.

  A fault, a missing row or a non-document parent → refuse. An ordinary → ordinary change keeps task 188 r4d's path.
- **Condition 4.** PUT keeps the route's own 403 for a target the caller can't see, before the refused-field 400. That 403 is byte-identical for invisible and unwritable targets.
- **Playbook paths refuse, they don't delegate.** UpdateRecordActionCore and DataverseUpdateHandler refuse every non-Unchanged / non-OwnRefile decision. Named-principal delegation (Q1's named form) is **not built**; it is follow-up #4325. The NamedPrincipalRightsSource was removed (no caller). Behaviour change: a playbook can no longer re-file an email document.
- **Unfile through an email document is refused on the AI paths.** The user unfiles the Communication itself.
- **DataverseUpdateHandler** survives 156 (D4 deletes it separately). It reads the document as the person first, so unknown and invisible get a uniform not-found before the gate.
- **Inherited Access Permission refresh.** The chat tool and the action core never refreshed it after a re-file. This is a master defect, fixed in 156 through RefileCompletionStep.
- **RefileCompletionStep guard edit.** Accepted, with must-fire controls for (a) a skipped hook, and (b)–(d) each missing call.

Filed from 156: #4311 (D7 alternative), #4316 (Signal trigger on a partial move), #4325 (actor abstraction).

### uac-r2 review round (2026-12-15)
Fixed on the branch (one commit each, each with a test that fails on the old source):
- **A1** `sprk_emailmessageid` refused on every generic writer (gate `AlwaysRefusedColumns` + PUT identity-link set); `CrossPathLink` links only an archive with no communication link yet (as the sweep) and logs the others.
- **A2** `sprk_sourcetype` in `EmailDocumentMappingTargets.AlwaysRefusedColumns`: push, Repair and create-time mapping skip it on every document.
- **A3** PUT and the chat tool ask the caller's AppendTo on a new parent document before the gate; a refusal never calls the gate.
- **B1** `MarkUnconfirmedMoveAsync` adds no document to `pending` (keeps a valid marker's list, else none).
- **B2** a filing-route 200 with `DocumentsLeftBehind > 0` (move or confirm) is Unfinished (409 `refile_unfinished`).
- **B3** fallback taken: a held filing whose mark does not hold is not confirmed; Unfinished. One write (move + Resolved) would need the filing route to accept a mixed body, which it refuses by contract.
- **B4** the gate delegates only a document that follows C as stored (`FollowsAsStored`: C's filing + a valid marker's prior); otherwise OwnRefile. The delegated re-read requires the record in the named column (a related column also counts the direct one).
- **B6** (floor and must-not-loosen tests, guard extension): not done in this round; split out.
- **#3880 integration** (after merging master 396ea25d18): a Message C and its Message Attachments (source type 659490007) are treated as an email C and its email attachments. `EmailClassOf` and the gate's `sprk_sourcetype` set now include Message Attachment (parent-document and source-type rules); the movable-set check already used `HasFollowers` (via the mirror's `IsEmail`) and `Classify`. Tests `Message3880_*` (gate, PUT, chat tool, action core).

Accepted known limits (uac-r2):
- `NormalizeColumn` assumes a navigation property name equals its column name.
- The action core answers differently for a visible email document and a visible ordinary document.
- C's inherited Access Permission is refreshed twice on the email path (idempotent).
- A losing concurrent mover gets the "not filed everywhere yet" wording, which can mislead.
- Creates are not gated (155 and 080 cover them).

## 1. The paths today (master 263989db3a, under `src/server/api/Sprk.Bff.Api/`)

| Path | Writes document lookups | Via 159 core? | Identity | Hook |
|---|---|---|---|---|
| PUT `/api/v1/documents/{id}` | `Api/DataverseDocumentsEndpoints.cs:195-206`; `ParentChangesOf` (`RecordOwnershipResolver.cs:2040`) sets only; `ContactLookup` plain; `ParentDocumentLookup`, `IsEmailArchive`, `EmailLookup` pass unrefused (`DataverseServiceClientImpl.cs:1440-1464`) | yes (`DocumentRefileCore`) | user (Write filter `:257`), row written app-only | after existence read `:167`, before core `:195` |
| child-records PATCH | none: `RefileTables` (`ChildRecordEndpoints.cs:121-124`) excludes `sprk_document` → 400 (`:656-659`) | n/a | user | none |
| chat tool `dataverse.update_record` (missing from the POML) | `Services/Ai/Handlers/DataverseUpdateRecordHandler.cs:633-641` → `OwnedChildWrite.RefileAsync` → `ReparentAsync` (`OwnedChildWrite.cs:2492`); link columns NOT refused (`:216-219` refuses writer-only only) | no | user (OBO) | `ExecuteChatAsync` before `RefileIfFiledAsync` `:502` |
| `UpdateRecordActionCore` (playbook update node, `ActionSeam`) | `:506` `ReparentAsync`; related-only lookups written plain | no | impersonated user **or app-only** (`UpdateRecordNodeExecutor.cs:176` passes null for a system run; `ActionSeam.cs:165-176` nullable) | before `ParentChangesOf` `:383` |
| `DataverseUpdateHandler` | `:295` `ReparentAsync`; refuses link columns (`:109-118`) | no | nullable impersonation (**app-only possible**) | before `:250`. **No production caller**: only registered (`FinanceModule.cs:391`); `IDataverseUpdateHandler.cs:7` says its injector was deleted |
| field-mapping push | `FieldMappingEndpoints.cs:2130` `ReparentAsync` | no | impersonated caller `:561` | none: task 080 already skips every record-lookup rule on an email document with a named warning (`:1774`), refuses link columns on every document (`:1739`), reports `refile_unfinished` per record (`:2260`). Tests + guard only |

A document write touching only `sprk_relatedcontact` / `sprk_relatedorganization` / `sprk_relatedservicerequest` skips `ReparentAsync`, so detection keys on "any document link column touched", not on `ParentChanges`.

## 2. Reuse

- Classifier `EmailDocumentClassifier.Classify` (`Services/Communication/EmailDocumentClassifier.cs:59`): Archive / ArchiveChild / EmailAttachment / LinkedOnly. Mirror: `IsEmail` `:1125`, `IsSubmissionDocument` `:1128`, `TargetsOf` `:243`, `IsConfirmed` `:257` (Resolved only).
- Document → C read: `DocumentRefileCore.ReadCommunicationFilingAsync` (~`:334`).
- C re-file: `CommunicationEndpoints.cs:157`. Write on C is ONLY in the endpoint filter (`CommunicationRecordAuthorizationFilter.AuthorizeMessageWriteAsync` `:726`, `RefileDenial` `:741`) and must be extracted for delegation. Then `RefileCommunicationAsync` `:70` → `ChildRecordEndpoints.UpdateAsync(filingOnly)` `:818` → `OwnedChildWrite.RefileAsync` (AppendTo, F3) → `ReparentAsync` → mirror (M5 pre-check `RefuseBeforeWriteAsync`, `EmailDocumentFilingMirror.cs:2291`). Mixed filing + status body = 400 (`ChildRecordEndpoints.cs:242`).
- Unfinished: mirror `UnfinishedReasonCode` / `UnfinishedMessage` (`:100`, `:108`), `CommunicationEndpoints.IsRefileUnfinished`.
- Not-found: `DataverseUpdateHandler.RecordNotFoundRefusal` / `RecordNotFoundPhrase` (`:449`, `:459`).
- Link columns: `InheritedAccessPermission.DocumentLinkColumns` (`ParentLineage.cs:688`), `RefuseAppOnlyWrite` (`:1461`), `BffOwnedDocumentColumns` (`:732`).

## 3. Inverse mapping (M7)

Source: `EmailDocumentFilingMap` (`Spaarke.Dataverse/Models.cs:511`), `RegardingFieldMap.cs:15-26`.

| Document column(s) | C column |
|---|---|
| `sprk_matter`, `sprk_relatedmatter` | `sprk_regardingmatter` |
| `sprk_project`, `sprk_relatedproject` | `sprk_regardingproject` |
| `sprk_invoice`, `sprk_relatedinvoice` | `sprk_regardinginvoice` |
| `sprk_workassignment`, `sprk_relatedworkassignment` | `sprk_regardingworkassignment` |
| `sprk_relatedservicerequest` | `sprk_regardingservicerequest` |
| `sprk_relatedevent` | `sprk_regardingevent` |
| `sprk_relatedorganization` | `sprk_regardingorganization` |
| `sprk_relatedcontact` | `sprk_regardingperson` |

- Not mappable (refused): `sprk_relatedagreement`, `sprk_relatedtodo`, `sprk_relatedvendororg`, `sprk_canonicaldocument`.
- Identity links (always refused on the generic paths): `sprk_relatedcommunication`, `sprk_parentdocument`, `sprk_email`, `sprk_isemailarchive`.
- Proposed (Q8, "re-filing means moving"): one record named → move C there (C's other regarding columns cleared); every filing lookup cleared → unfile C; several records, a partial clear or a non-mappable column → refused with the path's not-found body.

## 4. Guard (`tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs`)

Source scan modelled on `DocumentReparentSingleCoreGuardTests` (closer than the POML's reflection-based `OwnedChildWriteCallerWriteAuthorizationNameGuardTests`).
- Rule A: a method calling `ReparentAsync` / `OwnedChildWrite.RefileAsync` with a variable table, or `DocumentRefileCore(...).RefileAsync`, must call the new gate first. Sites: PUT, chat handler, `UpdateRecordActionCore`, `DataverseUpdateHandler`, `FieldMappingEndpoints` (080 predicate counts). Allow-list: `DocumentRefileCore`, the mirror.
- Rule B: typed lookup writes (`MatterLookup`, `ProjectLookup`, `InvoiceLookup`, `WorkAssignmentLookup`, `EventLookup`, `TodoLookup`, `ContactLookup`, `ParentDocumentLookup`, `EmailLookup`, `IsEmailArchive`, `RelatedFiling`, `RelatedCommunicationId`, `DocumentAssociationMap.TryApply(`, `EmailDocumentFilingMap.TryApply(`) only in the core and task 155's files (`EmailDocumentFilingApplyCallerGuardTests.ApprovedCallers` `:28-36`).
- No ratchet baseline needed: every Rule B hit is already approved; Rule A's five sites comply in this task. Stale-entry check included.
- Must-fire: new file setting `MatterLookup =`; ungated generic `ReparentAsync(table)`; `DocumentRefileCore` outside the allow-list ungated; a `"Sprk_Document"` literal. Must-not-fire: gated write; a comment; indexing jobs' `UpdateDocumentRequest { SearchIndexed = … }`; an approved create.
- Known limit: dictionary-built creates (`RecordCreationService`) are invisible to the scan; creates are covered by 155 and 080.

## 5. Open decisions (asked 2026-12-13)

| # | Question | Recommendation | Who |
|---|---|---|---|
| D1 | A person's re-file of an email document whose C is not Resolved (unfiled, Suggested, under review): the mirror moves documents only for a Resolved C, so delegating would move C and leave its documents behind | The re-file also confirms C (Resolved): design §7 Q1 counts an explicit re-file as confirmation. Filing core, then the status-only core | owner |
| D2 | Which documents delegate | The mirror's movable set only (classifier Archive / ArchiveChild / EmailAttachment, C is an email, not an invoice submission). LinkedOnly, submission and chat-C documents keep their own re-file; the link columns stay refused on all | uac-r2 (narrows R2-S4 as for 158) |
| D3 | Escalation: no-person writers (`UpdateRecordActionCore` on a system playbook run / `ActionSeam` with no user; `DataverseUpdateHandler` with no impersonation) cannot reach the C re-file | Refuse (not-found body / failed result); never write the document alone | owner + uac-r2 |
| D4 | `DataverseUpdateHandler` has no production caller | Delete it as a separate cleanup (also drops it from 159's baseline); until then refuse as D3 | owner |
| D5 | Push: refuse (080) instead of delegate | Keep 080's refusal; it meets Q4's intent | uac-r2 |
| D6 | Refusal bodies | Write on C / AppendTo / F3 reuse each route's existing deny for the same failure on an ordinary document (PUT 403 `:208`; AI paths `RecordNotFoundRefusal`); M5 = not-found; the body cannot tell "C refused" from "target refused" | uac-r2 |

**Owner answers 2026-12-13:** D1 "Also confirm it" (a person's re-file of an email document whose C is not Resolved moves C and marks it Resolved). D3 "Refuse" (no-person writers refuse an email document; nothing written). D4 "Delete separately" (DataverseUpdateHandler removed in its own change; task 156 makes it refuse meanwhile). D2, D5, D6 wait on uac-r2.

**uac-r2 rulings 2026-12-14 (plan ACCEPTED, "go ahead with the code; two Opus passes"):** D2, D3, D5 agreed as recommended. D6 agreed plus four gate requirements:
- G1: check everything first, as the caller, before any write: Write on the document, Write on C (logic extracted from `AuthorizeMessageWriteAsync`), AppendTo on the target, F3 where it applies. Any failure → nothing written (no half state).
- G2 (round 87 access floor): moving or unfiling C never lowers C's own stricter Secure / Access Permission values; a looser target does not lower them; inherited values follow the new parent through the reparent core.
- G3: a Restricted/Secure target follows the existing rules for C's participants via the existing reparent path; no new share logic.
- G4: a failure after the first write → the mirror's M5 / 409 `refile_unfinished`.
- D1 ("also confirm"): the Resolved status write is covered by the same Write-on-C check the move needs (no separate weaker path); a status write failing after the move → M5 like any post-write failure.
- Guard (Rule A + Rule B source scan, no baseline): accepted. The PR must state that the chat tool `update_record` link-column gap (`DataverseUpdateRecordHandler.cs:216-219`, re-files an email document's link columns without moving C) is pre-existing and closed by 156.

**uac-r2 build rulings 2026-12-14 (Q1–Q4 all OK, with conditions):**
- Q1: two forms of the extracted Write-on-C check (token: routes + chat; named principal: playbook paths) from ONE rule set (one function taking a rights source), not two copies. Named principal: (a) the person the run is recorded as acting for, read from the run/source, never from playbook input or model output; (b) one enabled systemuser, not flagged external (`sprk_isexternal` = true → refuse as D3); (c) Guid.Empty / unresolved → D3 refuse, nothing written; (d) tests run the SAME rights matrix (Write doc, Write C, AppendTo target, F3) through both forms and assert identical decisions.
- Q2: Resolved status written impersonated as that same named person (existing impersonation helper, which refuses Guid.Empty), only after the same principal check as the move; failure after the move → M5/409; no app-only status write on that path.
- Q3: PUT mapping table accepted (403 → PUT's document 403; 404 and M5 → not-found; 409 refile_unfinished → 409 no names; 400 → PUT generic 400; 503 → 503). Map by result KIND, not by parsing bodies; a test asserts every C-side result maps to a body byte-identical to the ordinary-document case (no C noun/id/name, no extra header).
- Q4: one shared "C re-file completion" step (Signal trigger, core-ancestor re-stamp, SecureChildReconciler follow-up) called by PATCH /filing, PUT and the AI paths. PATCH /filing behaviour unchanged (existing tests unedited and passing); runs only after a committed move; its failures follow each route's existing post-write handling (M5 where it applies), never silently undoing the move.
- Reviews: two Opus passes when 156a–c are ready (or per part).

**G2 conflict (2026-12-14, 156a):** the existing core lowers a filed C's own stricter Access Permission when C moves to a looser target (`CoreAncestorResolver.RefreshInheritedAccessPermissionAsync` :1377-1396 overwrites non-document rows; only `sprk_document` records its own narrowing, `ParentLineage.cs:653-656`). Master behaviour on PATCH /filing today. Test `CommunicationRefileAccessFloorTests` (uncommitted): 4 pass, 1 fails. Sent to uac-r2: (a) restate G2 as inherited-follows + unfile-keeps (recommended), or (b) separate core change. Waiting.

## 6. POML drift

- child-records PATCH does not reach documents; the chat tool (`DataverseUpdateRecordHandler`) and `ActionSeam` are the missing paths. "`UpdateRecordActionCore` = chat tool" is wrong.
- Dependency 154 shown "pending": done.
- `ReparentAsync` lines moved (OwnedChildWrite 2492, DataverseUpdateHandler 295, UpdateRecordActionCore 506, FieldMappingEndpoints 2130).
- The C re-file entry is not `OwnedChildWrite` alone: Write on C lives in the endpoint filter.
- PUT accepts `ParentDocumentLookup` and `IsEmailArchive`; they must be refused (no client sends them).

## 7. Order and tests

1. `Services/Communication/EmailDocumentWriteGate.cs` next to the classifier (app-only classify + the §3 plan); `tests/unit/domain/Communication/EmailDocumentWriteGateTests.cs`.
2. PUT: extract Write-on-C (shared with `AuthorizeMessageWriteAsync`), call the filing core, map 409 `refile_unfinished`.
3. Chat tool: refuse link columns; delegate via `OwnedChildWrite.RefileAsync` on C.
4. `UpdateRecordActionCore`: re-enter on (`sprk_communication`, C) as the impersonated user; refuse with no person; close the link-column hole for confirmed proposals (`:212-214`).
5. `DataverseUpdateHandler`: delete or refuse (D4).
6. Guard + seeding proof (remove the gate from PUT, guard fails, restore).

Tests (new files; integration tests compile into `tests/unit/Sprk.Bff.Api.Tests`):
- `tests/integration/data-mutation/RecordOwnership/EmailDocumentRefileDelegationPutTests.cs` (on `EmailFilingMirrorWorld`).
- `.../EmailDocumentRefileDelegationGenericWritersTests.cs` (chat tool, node, `ActionSeam`, handler; no person → refused; unfinished → failed result).
- `.../EmailDocumentRefileDelegationPushTests.cs` (refused with warning, document stays with C; Copy rules apply; no `ReparentAsync` on `sprk_document`; batch reports unfinished).
- `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs`.
