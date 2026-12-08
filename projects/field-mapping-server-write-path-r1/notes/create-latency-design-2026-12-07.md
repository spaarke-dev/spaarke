# Record create latency — design and wider performance assessment (2026-12-07)

> Measured case: one Create Matter wizard create on dev, `POST /api/v1/child-records/sprk_matter` = 8,963 ms
> (breakdown in `track-a-results.md`, "Matter create latency"). Owner goal: under 5 s. Owner direction: fixes sit at
> shared seams other routes use; document whether a wider performance assessment is needed.
> Line numbers are origin/master on 2026-12-07; re-grep before use. "Inferred" = from code and call counts, not traced.

## 1. Causes

| Cost | Cause | Evidence |
|---|---|---|
| Pre-create repeats (88 Dataverse calls; `EntityDefinitions(sprk_matter)` ×4, lookup metadata ×3, `RetrieveUserSetOfPrivileges` ×6, each lookup row read twice) | The supplied-value check and the merged-row check run in parallel (`RecordCreationService.Mapping.cs:1478-1479`) over one `CallerMetadataReadMemo`, which stores an answer only after it completes (`CallerMetadataReadMemo.cs:180-186`): concurrent identical reads both miss. | Inferred |
| No access memo on the route | `CallerMetadataReadMemo` keeps schema only (ADR-009). The request-scoped access window (`DecisionAccessWindow`) is opened only by the decision commit (`DecisionCommitService.cs:1331`, ArchTest `DecisionAccessWindowGuardTests.cs:235`). | Code |
| 4 `RetrievePrincipalAccess` answer 400 | `CallerMayAppendToAsync` (`CallerWriteAuthorization.cs:464`) asks `RightsOnAsync` first; Dataverse answers 400 for organization-owned tables (matter type, practice area), then the privilege path answers. 2 tables × 2 checks. | Inferred |
| Inline maker grant, ~4.8 s | `GrantAssignedAccessAsync` (`RecordCreationService.cs:2486`) → `AssignedAccessMaterializer.RunAfterWriteAsync(onlySubject)` (`:411-482`) → `WriteShareAsync` (`:1937`): mask read, `GrantAccess` (3,757 ms), read-back, ledger rows, child sync. Runs in-request by a uac-r2 ruling (commits 1519eb77d3, 41ee8952a9): the maker's own share stays immediate. | Measured + code |
| Service Bus, ~300 ms per send | A new sender (AMQP link) per send at 8 sites; `JobSubmissionService.cs:131` also never disposes its sender. The client is already a singleton (`JobProcessingModule.cs:148`). | Measured + code |

Why one `GrantAccess` takes 3.7 s is not settled: likely share-cascade evaluation over `sprk_matter`'s relationships
and/or the post-share child sync. Check `CascadeConfiguration.Share`; changing cascades is a schema decision, out of scope.

## 2. Design (each at a shared seam)

1. **Single-flight reads** in `CallerMetadataReadMemo` and `DecisionAccessWindow.RouteGetAsync`: concurrent identical
   reads share one in-flight request; only successful answers are kept (unchanged). Every user of either store gains.
2. **Open the existing access window for every create**: `ChildRecordEndpoints.CreateAsync` opens the request-scoped
   window when the request has none (never over a suspended commit window), closes it when the create returns, same
   off switch. Sound for the reason the commit's window was approved (ADR-009 path C: it keeps Dataverse's answers,
   not decisions; every caller-access question precedes the one write). Second opener added to the ArchTest with
   must-fire / must-not-fire controls; rename to `CallerAccessWindow` or document the second opener.
3. **Ownership type first** in `CallerWriteAuthorization`: organization/business-owned targets go straight to the
   privilege path (same answer, no failed call).
4. **Inline maker grant only when needed**: after the create, one app-only
   `IDataverseRecordShareService.RetrievePrincipalRightsOrUnknownAsync` for the maker on the new row. If the maker
   already holds every right the share confers (⊇ `CollaborateMask`), the inline grant is skipped; the queued full pass
   writes the share as today (idempotent; inline fallback when the queue is down). Unknown or faulted answer = not held
   = today's behaviour. Dataverse's own evaluation covers owner-team membership, role depth and secure owner teams, so
   the BFF rebuilds none of it; a maker without other access still gets the share inside the request (049b promise).
   Detaching the grant from the response was rejected: the remaining cases are exactly those where the maker has no
   other access.
5. **`ServiceBusSenderCache`** singleton beside `ServiceBusClientFactory`: one sender per queue/topic, replaced when
   closed, disposed at shutdown. Lifted from `JobMessageRetry.RetrySender` (§11: existing = `RetrySender`; extension =
   make it the shared DI singleton; cost of doing nothing = ~300 ms per awaited send, link churn, a sender leak). All
   eight sites use it.

Owned files that must change: `CallerMetadataReadMemo`, `CallerWriteAuthorization`, `ChildRecordEndpoints`,
`DecisionAccessWindow` (+ its ArchTest). Not needed: `ChildCreateExecutorBase`, `DecisionCommitService`,
`OwnedChildWrite`, `RecordOwnershipResolver`. Items 2 and 4 change uac-r2 rulings and need uac-r2's review.

## 3. Expected result

Grant skip ~4.6 s; cached sender ~0.3 s; pre-create ~0.3–0.6 s → about 3.5–4.0 s (meets < 5 s). Reaching ~3 s also
needs the independent post-create steps (number read-back, restamp, I-16) run in parallel (~1 s) and a look at
Principal (305 ms) and Owner (287 ms).

## 4. Wider performance assessment — recommended

The create is the smaller part of the wizard's Finish (measured on MAT-000120): uploads + document creates ~12 s,
two indexing calls ~8 s, `POST /api/communications/send` 19.2 s (attachment and archive-to-SPE work inside the request,
`CommunicationService.cs:316`, `:402`; queueing it is inferred, not profiled). The same patterns recur across the BFF
(grep counts, not measured cost): per-call Service Bus senders at 8 sites; `EntityDefinitions(` reads in 37 files with
request memos only on the create path.

Proposed scope (its own project or work item):
1. Trace the wizard Finish end to end: server step timings for create, upload, document, indexing and send, plus the
   client's call ordering (sequential awaits that could overlap).
2. BFF-wide sweep: repeated metadata reads, per-call senders/clients, independent awaits run in series, in-request work
   that can be queued.
3. Turn the step trace and call profile into a standing per-route latency budget check.

## 5. uac-r2 review (2026-12-07) — accepted with conditions (binding on the build)

**Item 4 (inline maker grant only when needed):**
- The superset check uses the exact mask the share would write (ShareAccess and AppendTo included). A maker with Read
  and Write through role depth but no Share still gets the inline grant; tested.
- Skip only when the queued full pass was actually submitted; a failed submit runs the inline grant as today.
- Unknown, faulted or 403 0x80048306 = not held → grant runs.
- Information log per skip (record, maker, rights seen) so App Insights shows the skip rate.
- Must-not-fire tests: a secure record owned by the Secure Record Owners team with a non-member maker (grant runs); a
  flagged external maker on a Restricted record (eligibility still decides; a skip never grants).
- The 049b promise is tested on both paths: when the create returns, the maker can open the row.

**Item 2 (access window for every create):**
- The window stops answering at the write (closed or suspended before the first post-write step), not when the create
  returns; an ArchTest or test fails if a post-write step reads through it.
- Opens only when none exists; never over a suspended commit window; same off switch; keyed to the one caller; the
  second opener is in the guard with must-fire / must-not-fire controls. Rename to `CallerAccessWindow` or document both.

**Item 1 (single-flight):** only successful answers kept; a fault or cancel of the shared read reaches every waiter as a
failure (fail closed), never a cached allow or deny.
**Item 3 (ownership type first):** if the ownership-type read fails, fall back to today's order.
**Item 5 (sender cache):** no access concern.

**Sequencing:** word-add-in-r1 task 158 changes the create-time filing path; check its diff against
`RecordCreationService.GrantAssignedAccessAsync` before starting and land after it if they overlap.

**GrantAccess 3.7 s:** not share cascade from custom code (no processes; 3 system Share cascades on `sprk_matter`:
`sharepointdocument`, `sharepointdocumentlocation`, `team`). Leading guess: the cascade onto the SharePoint-backed
virtual `sharepointdocument`. Confirming needs a timed GrantAccess on dev (a write; owner OK needed); changing the
cascade is an owner schema decision, out of scope.

## 6. Status (2026-12-07)

- **Merged:**
  - #3905 `ServiceBusSenderCache` as 3c611e76a2 (+893 bytes);
  - #3912, items 1–4, as 8489a2081b (+8,245 bytes at 81bae65f59). It had two adversarial passes plus uac-r2's own pass, and uac-r2 PASS at dbbb62e647. Rulings: the creator share satisfies the secure-root condition (F4), and 4e option (a).
- **Hardening in #3912:** the maker-rights read has a 2 s fail-closed timeout (`MakerRightsReadTimeout`), and the window re-checks the generation after storing. Ownership-first runs only on a remembered metadata read, so no other route gets slower.
- **Next:**
  - re-time the MAT-000120-style create on dev once a uac-r2 candidate carries 8489a2081b (expect PostCreate under ~1.5 s and a `MakerGrantSkipped` log line);
  - the wider performance assessment (§4) awaits an owner decision on scope and owner.

## 7. Re-time on dev (2026-12-08, owner go)

One Create Matter run from PRJ-000044 (subgrid New Matter, standalone wizard page from master d2b48b089e) on dev BFF
candidate 68 (4db44d0870, which carries 8489a2081b). Result: MAT-000121, create request `d770f647dc43a626dc6a5f3799e5dce2`
at 23:02:37Z, 201.

| Measure | MAT-000120 (2026-12-07) | MAT-000121 (2026-12-08) |
|---|---|---|
| Server create total (`totalMs`) | 8,963 ms | 3,319 ms |
| PostCreate step | 6,378 ms | 805 ms |
| Request duration | — | 3,641 ms |

- `[ASSIGNED-ACCESS] MakerGrantSkipped` logged: the maker already held all seven rights on the new row, so the grant went
  to the `AssignedAccessCreateGrant` job (idempotency key `assigned-access-create:<id>`) instead of an inline GrantAccess.
- Of the 805 ms PostCreate, about 350 ms is the first Service Bus send link on this instance (`sdap-jobs`, authorize and
  link creation); a warm sender should bring it lower.
- Other steps: TableRules 313 ms, FieldMapping 857 ms (6 columns), CallerChecks 542 ms, Owner 212 ms, Create 567 ms.
- The document create in the same run (`79966c8929b3cae064f743b0ad88a5d8`) took 3,253 ms, PostCreate 1,456 ms.
- Outside this project: the wizard's email send (`POST /api/communications/send`) took 16.7 s (200).

Expectation met: PostCreate under ~1.5 s and a `MakerGrantSkipped` line.
