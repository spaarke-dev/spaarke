# Deferred work and found issues — External Access Platform R4

Each entry here has a matching GitHub issue (project rule, `CLAUDE.md` §2 Process). An entry marked
**Issue: PENDING** was recorded by a sub-agent that may not file issues; the main session files it and replaces the
marker with the issue number.

## Owner triage after the archive (2026-12-03)

The owner ruled that every open issue is handed off **to be fixed, not deferred**. Each row has a named owner and a board
Priority. "Asked" means the receiving session has the hand-off and is waiting for the owner's go in that session; the
project label moves only when that session confirms. This table overrides the Status lines in the entries below.

| Issue | Entry | Priority | Owner | State (2026-12-03) |
|---|---|---|---|---|
| #3159 | D-41 | P1 | spa-r4 (this project) | In progress. Owner decided: a workforce contact may submit invoices. Design (per-record `canInvite` / `canListIssuedGrants` / `canSubmitInvoice` on `/me`, from the routes' own extracted decisions) approved by uac-r2 and ebilling-r1 with conditions (parity tests, omit only on a read fault, one membership read). Both review the PR; the dev BFF deploy goes through uac-r2 |
| #3576 | D-54 | P1 | spa-r4 | In progress, with #3159 (same `/me` change) |
| #2693 | D-4 | P2 | spa-r4 | Done: PR #3599 (4c1c814f22). Reaches dev with the next SPA deploy |
| #2699 | D-5 | P2 | spa-r4 | Done: PR #3603 (ebfa9e58a4) |
| #3201 | D-42 | P2 | spa-r4 | Done: PR #3621 (a42f174dd6), owner said add the action. Reaches dev with the next SPA deploy |
| #2964 | D-29 | P3 | spa-r4 | Done: PR #3603 |
| #2975 | D-30 | P3 | spa-r4 | Done: PR #3605 (15c1044b66). Reaches dev with the next SPA deploy |
| #3149 | D-38 | P3 | spa-r4 | Waiting on the owner: which of the three live checks to run (each needs a setting change, a test email or contrast mode) |
| #3331 | D-48 | P3 | spa-r4 | Done: PR #3599 |
| #2534 | R3 ISS-031 | P2 | spa-r4 | Moved here: auth-system-of-record-r1 has been inactive since 2026-10-10, and the issue names R4 as its fallback |
| #1840 | R3 ISS-008 | P3 | spa-r4 | Moved here (no active owner); the removal is a live solution change and needs the owner's go |
| #1737 | R3 DEF-002 | P2 | spa-r4 | Blocked on #1562 (provisioning-r1), which waits on the owner's Model 1 mailbox decision |
| #2960 | D-25 | P3 | spa-r4 | Owner added it here 2026-12-03. After code-reuse-r1's DataGrid PR |
| #2707 | D-7 | P2 | spa-r4 | Done: PR #3604 (c4ce28d603). Reaches dev with the next SPA deploy |
| #2704 | D-8 | P2 | spa-r4 | Done: PR #3604 |
| #2809 | D-14 | P3 | spaarke-ontology-platform-r1 | Accepted, scheduled 2026-12-03; label moved |
| #3426 | D-51 | P2 | customer-provisioning-orchestration-r1 | Done there: PR #3598, issue closed. Not live on any stamp until an L2 Worker deploy and run (owner's OK each) |
| #2823, #3050, #3046, #2961 | D-16, D-36, D-35, D-26 | P2 | code-reuse-r1 (`reuse-governance-tightening-r1`) | Accepted (owner confirmed there), started 2026-12-03; one DataGrid PR in this order |
| #3129, #3008 | D-37, D-31 | P3 | code-reuse-r1 (`reuse-governance-tightening-r1`) | As above |
| #2686 | D-1 | P1 | field-mapping-r1 | Accepted (owner's go there), scheduled as field-mapping task 070; uac-r2 reviews before merge |
| #3433, #3313, #2687, #2688, #2854, #3153, #2270, #3154, #2800, #2278 | D-52, D-46, D-2, D-3, D-19, D-39, R3, D-40, D-13, R3 | P1 (D-52), P2/P3 | unified-access-control-r2 | All accepted (owner: "Take all ten"), labels moved; worked in this order. D-52 started 2026-12-03. D-40 design goes to the owner first (ADR-028 A9). D-13 waits until BFF `bacb39b0a7` is live and retested. #2278 is a dry run, then the owner's go per environment. D-39 will change the SPA's tab gating; uac-r2 sends the shape |

| # | Found | Item | Severity | Issue |
|---|-------|------|----------|-------|
| D-1 | 2026-11-11, task 002 review pass 2 (F1, pre-existing) | External event create does not write the ADR-024 resolver fields | Defect (user-visible) | #2686 |
| D-2 | 2026-11-11, task 002 review pass 2 (K1, pre-existing) | External event create's `Location` header names a route that does not exist | Defect (contract) | #2687 |
| D-3 | 2026-11-11, task 002 review pass 2 (K4) | Documents-list `canCreate` ceiling is tested for service requests only | Test gap | #2688 |
| D-4 | 2026-11-11, task 003 review (K2, owner question) | Copy link omits the `?customer=` key the grant email carries | UX (multi-customer users) | #2693 |
| D-5 | 2026-11-11, task 005 review (K4, pre-existing) | external-spa test files are never type-checked | Tooling gap | #2699 |
| D-6 | 2026-11-11, task 004 (pre-existing) | Create Event dialog collects an event type that is never sent | Defect (user-visible) | #2703 |
| D-7 | 2026-11-11, task 004 (shared library gap) | SprkModal presets give no focus return for a controlled child dialog | Component gap (shared) | #2707 |
| D-8 | 2026-11-11, task 004 review (K-class, pre-existing) | A child dialog opened within ~250 ms of its parent modal is left aria-hidden | Accessibility (shared) | #2704 |
| D-9 | 2026-11-11, task 006 review (F1, pre-existing, owner question) | ProjectPage offers creates the project list refused (workforce ceiling → 403) | Defect (user-visible) — **resolved in R4** (owner folded it in, 2026-11-11) | #2716 (closed) |
| D-10 | 2026-11-11, task 006 | No server answer for the to-do PATCH right; status toggle hidden in the record view | Feature gap (BFF) | #2717 |
| D-11 | 2026-11-11, task 006 review pass 2 (F2, out of scope) | Access-level label switch duplicated in five places | Maintainability | #2718 |
| D-23 | 2026-11-20, wave 4 review (F2, out of task 022's scope) | Document preview and download each carry their own parent-order loop | Maintainability — fold into task 023 | #2928 |

## D-1 — External event create does not write the ADR-024 resolver fields

**Where.** `ExternalDataService.BuildEventCreatePayload` (`src/server/api/Sprk.Bff.Api/Infrastructure/ExternalAccess/ExternalDataService.cs`),
used by `POST /api/v1/external/{projects|matters|workassignments}/{id}/events`.

**What.** The payload binds only the root lookup (`sprk_RegardingProject|Matter|WorkAssignment@odata.bind`). It does
not write `sprk_regardingrecordid`, `sprk_regardingrecordname`, `sprk_regardingrecordurl` or
`sprk_RegardingRecordType@odata.bind`, though `sprk_event` has them (`docs/data-model/` sprk_event, lines 96-101) and
the internal create writes them (`Api/Events/EventEndpoints.cs` ~`:955-958`).

**Effect.** An event created from the external SPA is missed by any read keyed on the resolver fields, e.g.
`GET /api/v1/events?regardingRecordId={matterId}` in the internal app. Pre-existing on the project route since R3;
task 002 extends the same payload to matters and work assignments.

**Why deferred.** Task 002's contract is "the project route behaves exactly as before"; fixing it changes the write
path for all three roots (record-type lookup resolution, name/url derivation) and the payload assertions in
`ExternalDataServiceTests`. The code remark that claimed the fields were a `sprk_todo`-only construct was corrected
in task 002.

**Fix shape.** Reuse the resolver-field writer the internal `EventEndpoints` uses (no new helper), add the four
fields in `BuildEventCreatePayload`, extend `ExternalRootEventCreateContractTests` to assert them, and add a
data-mutation test. Owner of the decision: R4 (candidate for a P1 follow-up task) or the event/write-path owner.

## D-2 — External event create's `Location` header names a route that does not exist

**Where.** `CreateEventForRoot` in `Api/ExternalAccess/ExternalProjectDataEndpoints.cs` (inherited from the project
route): `Results.Created($"/api/v1/external/{segment}/{id}/events/{eventId}", …)`.

**What.** No `GET …/events/{eventId}` route is mapped on the external plane; a client that follows `Location` gets
404. The SPA does not follow it today. `ExternalRootEventCreateContractTests` pins the current value so a change is
deliberate.

**Fix shape.** Either point `Location` at an existing read (the list route) or drop it and answer 201 with the body
only — a contract change for all three roots, so it needs the owner's choice.

## D-3 — Documents-list `canCreate` ceiling is tested for service requests only

**Where.** `UploadCeiling` map in `ExternalProjectDataEndpoints.cs`;
`tests/integration/contract/Api/ExternalAccess/ExternalRecordDocumentRoutesTests.cs`
(`List_ForAWorkforceContact_CanCreate_FollowsTheUploadRoutesCeiling`).

**What.** Task 002 made the documents list's `canCreate` apply the upload route's workforce ceiling. The over-the-wire
test covers the service-request root (the only root the document-route fixture serves); project, matter and work
assignment use the same map entry shape but are not driven over HTTP.

**Fix shape.** Extend the document-route fixture to serve a project/matter/WA document list for a workforce contact
and add the three cases.

## D-4 — Copy link omits the `?customer=` key the grant email carries

**Where.** `recordLinkFor` in `src/client/external-spa/src/components/detail/record-targets.ts`, called by Copy link in
`components/record/RecordTemplateModal.tsx` (task 003).

**What.** Task 003's POML fixes the link as `{origin}{path}?record={token}:{id}`, the inverse of `parseRecordLink`.
The grant email's link is `{PortalUrl}/?customer={key}&record={type}:{id}` (`GrantAccessNotifier.cs` ~`:546`). The
backend for a fresh tab is chosen at bootstrap (`resolveBackendSelection`): a `?customer=` key wins, else the tab's
active key (sessionStorage, so not carried to a new tab), else the only candidate, else the picker.

**Effect.** A single-customer user is unaffected. A CIAM user with several customers who opens a copied link in a new
tab (or a colleague of theirs) gets the customer picker before the record opens; choosing the other customer shows
"You don't have access to this record". Nothing leaks: the selection fails closed and the read is scoped by the server.

**Why deferred.** The link shape is a spec/POML decision (FR-04); adding the active customer key changes it.

**Fix shape.** If the owner agrees: pass the tab's active customer key (the `backend-selection` seam, never a host)
to `recordLinkFor` and emit `?customer={key}&record=…`, the same shape as the grant email; extend the round-trip
tests. Owner question.

## D-5 — external-spa test files are never type-checked

**Issue: #2699**

**Where.** `src/client/external-spa/tsconfig.json` (`"include": ["src"]`), used by `npm run typecheck`; vitest
transpiles tests with esbuild and does not type-check them.

**What.** No script or CI step type-checks `src/client/external-spa/tests/**`. A type error in a test (a wrong prop on
a component under test, a stale mock shape) passes typecheck, lint and vitest. An ad-hoc check of the task 005 test
files (a temporary tsconfig including them) found one pre-existing error: `tests/DetailDocumentsDelete.test.tsx:412`
TS6133 (unused parameter `path`); none from task 005.

**Effect.** No user-visible effect; tests can drift from the component contracts they exercise without a signal.

**Why deferred.** Outside task 005's scope (a tooling change for the whole SPA test tree); the full test tree may hold
more pre-existing errors that need a ratchet baseline.

**Fix shape.** Add a `tsconfig.test.json` (extends `tsconfig.json`, includes `tests`) and a `typecheck:tests` script;
run it in the SPA CI job with a baseline of the existing errors (new errors fail, known ones listed and worked down),
per root `CLAUDE.md` §16 enforcement ladder.

## D-6 — Create Event dialog collects an event type that is never sent

**Issue: #2703**

**Where.** `src/client/external-spa/src/components/EventsCalendar.tsx`, `CreateEventDialog` (the `eventType` state and
its `Select`; identical at the commit before task 004), and the `POST .../events` body built in `handleSubmit`.

**What.** The dialog shows an Event Type select (default `meeting`) but the request body carries only `sprk_name`,
`sprk_duedate` and the regarding lookup. The choice is dropped.

**Effect.** A user who picks "Deadline" (or any non-default type) gets an event with no type. Task 004 keeps the request
payload unchanged by rule, so this is carried over, not introduced.

**Why deferred.** Sending the type changes the request payload and needs the BFF create endpoint to accept it (it does
not today): a contract change outside task 004.

**Fix shape.** Either send the type and have `BuildEventCreatePayload` map it to the event-type column, or remove the
select. Owner question: which.

## D-7 - SprkModal presets give no focus return for a controlled child dialog

**Issue: #2707**

**Where.** `src/client/shared/Spaarke.UI.Components/src/components/SprkModal/` (the presets); worked around locally in
`src/client/external-spa/src/components/createAction.tsx` (`useChildDialog`, `restoreFocusTo`, `currentFocusTarget`).

**What.** A controlled dialog opened from a toolbar button (not a `DialogTrigger`) returns focus to the page body when it
closes, so the next Esc reaches no dialog and the Esc that should close the record does nothing. (Esc itself is settled:
the owner chose Path C on 2026-11-11, so `FormModal` / `ConfirmModal` keep ignoring Esc per the modal standard and the
earlier local Esc override was removed.)

**Effect.** Without the local workaround a keyboard user who cancels a child loses their place. The workaround lives in
external-spa only; any other host nesting a preset inside a modal from a plain button has the same gap.

**Why deferred.** `src/client/shared/**` is out of scope for task 004 (no edits allowed).

**Fix shape.** Make SprkModal restore focus to the opener on close (and, when the opener is gone, to the enclosing dialog),
then delete the local `useChildDialog` / `restoreFocusTo` helpers.

## D-8 - A child dialog opened within ~250 ms of its parent modal is left aria-hidden

**Issue: #2704**

**Where.** Shared SprkModal / Fluent tabster modalizer; seen with the record modal's child dialogs (task 004).

**What.** When the parent modal opens, tabster's delayed pass (~250 ms) sets `aria-hidden` outside the active modal. A
child opened before that pass finishes is hidden by it. Pre-existing (R3's recall dialog shows it too); tests wait 350 ms
before opening a child and assert the child is not aria-hidden.

**Effect.** Only a very fast keyboard/AT user who opens a child within ~250 ms of the record opening hits it.

**Fix shape.** Confirm in a real browser (task 018 ui-tests); if reproducible, fix in the shared SprkModal with a test that
an immediately opened child is not aria-hidden.

## D-9 — ProjectPage offers creates the project list refused

**Resolved 2026-11-11 (owner: fold into R4).** ProjectPage now uses the record view's one rule (`listCreateRightOf` in
`record/recordAccess.ts`): Add Task / Create Event / Upload are offered only when the `/me` level allows AND the list has
answered AND `canCreate` is not false. The status toggle is excluded (no server answer; D-10 #2717). Detail:
`notes/task-006-notes.md` "D-9 follow-up".

**Where.** The standalone ProjectPage's own create buttons: `src/client/external-spa/src/components/EventsCalendar.tsx` and `SmartTodo.tsx` (standalone rule `levelAllows ?? listCanCreate === true`), `DocumentLibrary.tsx` (`uploadFromList` is `null` for a level-decided project caller), and the to-do status toggle in `SmartTodo.tsx`. Same gate at the commit before task 006.

**What.** For a project caller without `writeAccessPerRecord`, ProjectPage offers Create Event / Add Task / Upload / the status toggle on the `/me` level alone. The BFF's create and PATCH routes also apply the workforce role ceiling (`WorkforceRoleCeilingGate`), which the `/me` level does not reflect. Since task 002 each project list returns `canCreate` equal to the POST's decision, and ProjectPage ignores a `canCreate: false`.

**Effect.** A workforce contact at Collaborate on a project whose role lacks Create on `sprk_event` sees "Create Event" on ProjectPage; the POST answers 403. Same for Add Task, Upload and the toggle with their own ceilings. A CIAM partner is unaffected (Collaborate maps to Create, so level and list agree). Violates R4 FR-07 / NFR-04 "no action the UI offers may answer 403". The record view (task 006) is not affected.

**Why deferred.** Task 006's POML says both "ProjectPage behaviour is unchanged; its tests pass unchanged" and "[the /me level] must agree with the list when both exist" — conflicting; owner decision needed.

**Fix shape.** Apply the record view's rule (`createRightOf` in `record/recordAccess.ts`) in standalone mode too: offer only when the level allows AND the list's `canCreate` is true. Updates ProjectPage tests. The toggle needs a server PATCH answer (D-10) or stays level-only with the ceiling gap.

## D-10 — No server answer for the to-do PATCH right

**Where.** `src/client/external-spa/src/components/SmartTodo.tsx` (status toggle); BFF `PATCH /api/v1/external/todos/{id}` in `Api/ExternalAccess/ExternalProjectDataEndpoints.cs` (ceiling `WorkforceRoleCeilingGate.UpdateTodo`, Ambiguous-root refusal).

**What.** No server answer tells the SPA whether the caller may PATCH a to-do (no list- or row-level flag). Task 006 therefore keeps the to-do status toggle hidden inside the record view on every root (project, matter, work assignment), so it is never offered to fail.

**Effect.** In the record view nobody can mark a to-do complete, even callers the PATCH would admit. ProjectPage still offers it on the `/me` level (see D-9).

**Why deferred.** Adding the answer is a UAC-reviewed BFF change (task 006 escalation rule: a new server answer is a new task).

**Fix shape.** Add `canUpdate` to the to-do list response (same evaluation as the PATCH: rights + Dataverse confirmation + `UpdateTodo` ceiling; per row if the Ambiguous-root case matters), contract tests list = PATCH, then show the toggle when it is true.

**Status.** Closed as superseded, 2026-11-30: R4 removed To Do from the external SPA (owner 2026-11-12), so no client needs the PATCH right. Route retirement: D-13 #2800.

## D-11 — Access-level label switch duplicated in five places

**Where.** The access-level → label switch exists in five places in `src/client/external-spa/src`: `pages/ProjectPage.tsx` ~:177, `components/ContactsOrganizations.tsx` ~:74, `components/OutsideCounselDashboard.tsx` ~:293, `components/InviteUserDialog.tsx` ~:79, and task 006's `components/record/recordAccess.ts` (now exported).

**What.** The same View Only / Collaborate / Full Access labels are hand-written in each.

**Effect.** No user-visible effect today; a label change (or a new level) must be made five times and drifts otherwise.

**Why deferred.** Outside task 006's files.

**Fix shape.** Use the label map exported from `record/recordAccess.ts` (or move it next to `mapAccessLevelString` in `hooks/useAccessLevel.ts`) in all five places; no behaviour change.

## D-12 — Record Documents section columns overlap at the modal width (#2769)

**Where.** `src/client/external-spa/src/components/record/sections/DocumentsSection.tsx` (the document list inside `RecordTemplateModal.tsx`).

**What.** Found in the owner's E2E on dev (2026-11-12, task 018): the file name runs into the Type badge and the Date Added column.

**Effect.** Document name, type and date are hard to read in every record with documents.

**Why deferred.** Owner decision 2026-11-12: finish the E2E first, then one rework pass.

**Fix shape.** In the post-E2E rework task: column widths / truncation at the modal width, with a layout test.

## D-13 — Retire the external to-do BFF routes (#2800)

**Where.** The external to-do routes (list / create / PATCH on projects, matters and work assignments) in `src/server/api/Sprk.Bff.Api/Api/ExternalAccess/**`.

**What.** R4 task 009 removes To Do from the SPA (owner directive 2026-11-12). The SPA was the only client caller, so after that the routes have no caller.

**Effect.** None for users: the routes stay mapped and authorized but unused.

**Why deferred.**
- uac-r2 (round 10 item 1) asked that the routes be deleted in the same change.
- **Owner decision 2026-11-13: keep them for now** as a rollback option while Task-typed events (tasks 008/011) go live.

**Fix shape.**
- After the R4 deploy and the owner retest, re-check that the routes have no callers.
- Delete the routes.
- Update the route ledger and the external route counts.
- Remove the routes' contract tests, with the ADR-038 A3 evidence.

## D-14 — Task event-type GUID still duplicated in three BFF files (#2809)

**Where.** `TaskActionCore.cs:68`, `DailyBriefingCollector.cs:128`, `PortfolioService.cs:99`. Each has its own literal Task type id. Task 008 introduced the shared `EventTypeRef.Task` (`Spaarke.Dataverse/Models.cs`).

**Effect.** Nothing changes today. If the id differs per environment or the constant changes, the AI task action, the daily briefing and the portfolio silently create tasks of the wrong type, or miss them.

**Why deferred.** These files are outside R4 and belong to other projects.

**Fix shape.** Replace the three literals with `EventTypeRef.Task`. Optionally add an ArchTest that bans the literal elsewhere.

## D-15 — Project header icons and dashboard Tasks button do nothing

**Where.** The external SPA project page header (Mail, Tasks and Notifications icons) and the dashboard's "Tasks" button. The code already worked this way before task 009.

**Effect.** Clicking one of them does nothing, which reads as a dead action. That breaks the hide-don't-disable rule.

**Why deferred.** Found by task 009; outside its scope.

**Fix shape.** Wire each control to its destination (Tasks after task 011) or hide it. Add a test.

**Status.** Fixed 2026-11-30 (R4 closing fixes PR): the dead Mail, Tasks, Notifications and AI Assistant buttons are removed from `ProjectPage.tsx`, and the dead Tasks button from `OutsideCounselDashboard.tsx` (its bell works and stays). Test `tests/HeaderNoDeadButtons.test.tsx`. Merged in #3437; deployed to dev 2026-12-01 in SPA `9340a84008` (run 46558381852), checked on desktop and at 375px. Issue: https://github.com/spaarke-dev/spaarke/issues/2810 (closed).

## D-16 — Shared DataGrid: failed command handler and failed bulk delete are silent (#2823)

**Where.** `Spaarke.UI.Components/src/components/DataGrid/commandBar/CommandBar.tsx`: the `invokeItem` handler catch and the `performBulkDelete` catch. Both are older than R4 and recorded in the client-lint suppression baseline. Task 010 part 3 touched the file, so the CI rule reported them.

**Effect.** If a delete is refused, the confirm dialog closes, the rows stay, and the user sees no message. Other failed commands are also silent.

**Why deferred.** It needs a new user-visible error surface in the shared grid. That is outside R4 scope.

**Fix shape.** Add an error surface to the grid (an inline MessageBar or an `onCommandError` prop) and route both catches to it. Add tests, then prune the suppressions.

## D-17 — External API: every request repeats access resolution (#2845)

**Status.** Handed off → `unified-access-control-r2`, on the owner's direction, 2026-11-15. Accepted by uac-r2 the same day; it will run FULL rigor on Opus with two adversarial passes, once its owner gives the go. Filed as an issue (found outside R4), not as deferred R4 scope.

**Where.** The shared external access layer in the BFF:
- `Infrastructure/ExternalAccess/NoAccessListReader.cs:182` (deny list, deliberately uncached across requests);
- `ExternalParticipationService.cs`, `AccessibleRecordSetService.cs`, `CallerPrincipalResolver.cs`, `Services/Dataverse/ParentLineage.cs`.

**Effect.** Every external request takes 3–4 s on the server: 50–60 Dataverse calls one after another at about 85 ms each. Within one request, `sprk_noaccessentries` is read 8 times, Organization.svc is called 6.7 times, `sprk_matters` is read 6.5 times, and `sprk_contactorganizations` and `contacts({id})` 4 times each. The route's own data is 1–2 calls. The owner reported the SPA as very slow. It isn't capacity: P1v3, 1 worker, `/ping` about 0.1 s.

**Source.** App Insights `spe-insights-dev-67e2xz`, read-only queries shown to the owner first, 2026-11-15. The KQL is in #2845.

**Fix shape.** Keep "live per request" (no cross-request TTL), but memoize the caller, grant set, deny list and lineage once per request, run the independent reads in parallel, and batch the per-candidate lookups. Add a test that counts Dataverse calls per request. Target: under 1 s.

## D-18 — RequestAccessMemo.For races on a fresh HttpContext.Items (#2851)

**Status.** Handed off → `unified-access-control-r2` (accepted 2026-11-16; fixed in #2845 round 2, branch `perf/2845-round2`). 014a keeps its local pre-create.

**Where.** `Infrastructure/ExternalAccess/RequestAccessMemo.cs:38`. The lock on `context.Items` doesn't cover the lazy creation of `Items` itself.

**Effect.** When concurrent compositions are the first to touch `Items` in a request, the dictionary can be corrupted (the read is treated as unknown, giving a 503) or the memo can be lost (the #2845 saving silently disappears). Task 014a's memo test reproduced it in 3 of 4 runs.

**Fix shape.** Create the memo once, single-threaded, before any fan-out (in a filter or middleware, or at the evaluator's entry). Add a concurrency test on a fresh `DefaultHttpContext`. 014a works around it locally.

## D-19 — Assignee picker omits workforce contacts with standing access (#2854)

**Status.** Open, next round. Agreed with uac-r2 in its gate review of #2852 (K1, confirmed 2026-11-16).

**Where.** `Infrastructure/ExternalAccess/RecordContactAccessService.cs` (the class remarks document the exclusion). The terms it leaves out are at `AccessibleRecordSetService.cs` ~2888-3017 (standing-grant / derived-member, ContactOnly plane only).

**Effect.** A workforce contact-only user with standing access can see the record, but:
- is not offered as an assignee;
- gets `isMe` = false.

This under-lists, which fails closed.

**Why deferred.** The service can't tell which plane a contact signs in on. Including the terms for every contact would over-list CIAM sign-ins.

**Fix shape (D-19).** A way to know a contact's sign-in plane (for example a workforce-bound marker). Then add the standing-grant / derived-member terms for those contacts only. Needs uac-r2's review.

## D-20 — QueryAsync turns a malformed 2xx into an empty list (#2860)

**Status.** Handed off → `unified-access-control-r2`, which proposed it and owns the follow-up (2026-11-16). Filed as an issue, not deferred R4 scope.

**Where.** `Spaarke.Dataverse/DataverseWebApiClient.cs`, `QueryAsync<T>` (`result?.Value ?? new`). It has 87 callers.

**Effect.** A 2xx response whose `value` is missing or null reads as "no rows". An access-relevant read can then give a believable wrong answer instead of an error.

**R4 part.** 014a adds `QueryStrictAsync<T>` and moves only `ExternalGrantLifecycle.QueryActiveRowsForRootAsync` to it. The owner chose this option (A) on 2026-11-16.

**Fix shape.** Audit the remaining callers. Move the access-relevant ones to the strict method, checking that each fails closed on a throw.

## D-21 — External event create with a type answers 500: wrong-case event-type bind key (#2892)

**Status.** Fixed in the task 016 fix PR (BFF). Found in the owner E2E, 2026-11-17 (matter root, type Task).

**Where.** `Infrastructure/ExternalAccess/ExternalDataService.cs` `EventTypeBindKey`, introduced by task 008 (c9b9492c86).

**Effect.** Every external event create that names a type wrote `sprk_eventtype_ref@odata.bind`. `@odata.bind` keys are the navigation property name and are case-sensitive; for `sprk_event` it is `sprk_EventType_Ref` (metadata-verified in 9b32c1c8ab, and the internal create already uses it). Dataverse refused the write, and the BFF answered 500 `InvalidOperationException`. The R4 form always sends a type, so every create failed.

**Why the tests missed it.** The contract tests pinned the same wrong literal; nothing compared it with the metadata or with the internal create.

**Fix.** The key is `sprk_EventType_Ref@odata.bind`; the three contract pins are corrected; `tests/integration/regression/Issue2892_ExternalEventTypeBindKeyTests.cs` pins the payload key (the internal create's key, `sprk_EventType_Ref`), with a must-not-fire pair for an untyped create.

**Closed 2026-11-30:** fixed in #2894 (`08161cfb0e`), live on dev since BFF `326781c50f`, owner retest passed 2026-11-18.

## D-22 — Signals assign-task writes the event-type bind key in the wrong case (#2893)

**Status.** Closed, not a defect (2026-11-17, ontology-r1; checked against the source). The Signals executors write through the child-records core, which runs `DataverseWriteItemMapper.MapWebApiPayloadAsync`; it matches each `@odata.bind` key to metadata case-insensitively (~305-333) and sends the metadata navigation name. The external create (D-21) posts directly without that mapper, which is why only it failed.

**Where.** `Services/Signals/Actions/DecisionActionExecutors.cs` ~1509 (lowercase keys, mapped before the write).

## D-23 — Document preview and download each carry their own parent-order loop (#2928)

**Where.** `readDocumentFromParents` in `src/client/external-spa/src/components/record/sections/DocumentPreview.tsx` (task 022) mirrors `downloadDocumentFromParents` in `src/client/external-spa/src/components/DocumentLibrary.tsx`.

**Why it matters.** A change to the parent rule in one copy only makes Preview and Download disagree on which parent serves the file.

**Fix.** Task 023 hoists one `readFromParents(parents, read)` helper used by both (task 022 could not edit `DocumentLibrary.tsx`). **Done in task 023c** (2026-11-22): `readFromParents` in `DocumentLibrary.tsx`, used by `downloadDocumentFromParents` and `DocumentPreview`; the 023c PR closes #2928.

## D-24 — Shared DataGrid: a failed FetchXML page load shows an empty list (#2939)

**Where.** `src/client/shared/Spaarke.UI.Components/src/components/DataGrid/DataGrid.tsx`: `useLazyLoad`'s `error` is never read (~:1149), so a failed row page renders "No records". Found by the task 023a implementer, 2026-11-22.

**Why it matters.** Every grid on the FetchXML path (34 consumers) tells a user whose load failed that there are no records, with no retry prompt.

**Fix.** Reuse task 023a's row-error banner for the FetchXML path, with a must-fire / must-not-fire test pair. It was kept out of 023a because it changes visible behaviour for every existing grid. Status: Fixed 2026-11-30 (R4 closing fixes PR): a failed FetchXML load shows a fixed sentence with Try again (detail to the console only, review F1) instead of "No records"; a failed next page stops automatic paging until Try again or Refresh. Tests `DataGrid.fetchXmlLoadError.test.tsx`, `DataGrid.fetchXmlPagingError.test.tsx`. Merged in #3437; deployed to dev 2026-12-01 in SPA `9340a84008` (the failure path is covered by the tests, not forced live). Issue #2939 closed.

## D-25 — Move the record Invoices section, Events list and invoice Files onto the shared grid seams (#2960)

**What.** R4 task 023c put the external record Documents list on the shared DataGrid through the new host seams (rowSource, rowActions, truncateWithTooltip, rowNoun; task 023a). The record Invoices section, the Events list and the invoice Files list still use hand-rolled Fluent tables, so they lack column resize and ellipsis + tooltip, and each keeps its own width rules.

**Why it matters.** Long names and summaries in those lists stay truncated with no way to read them, and columns overlap at narrow widths, the same faults #2490 fixed for Documents.

**Fix.** One grid configuration per list (like config/external-record-documents.gridconfiguration.json plus its apply script and BFF id admission), rows from the existing record routes as rowSource, actions as rowActions. Status: PR #4210 open 2026-12-12 (`work/spa-r4-d25-shared-grid-lists`; owner chose full-width Events with all eight columns). After merge: grid-config apply on dev (owner go), BFF id admission via a uac-r2 gate and deploy. Issue: https://github.com/spaarke-dev/spaarke/issues/2960 (board Type=Idea).

## D-26 — Shared grid row actions do not name their row for screen readers (#2961)

**What.** The shared DataGrid row-actions column (RowActionsCell.tsx, R4 task 023a) labels each button with the static action label. In the external Documents list every row has "Download", "Version history" and "Delete" buttons with the same accessible name. Before task 023c they were "Download <document name>".

**Why it matters.** A screen-reader user moving by buttons, or reading the buttons list, hears N identical "Download, button" entries and cannot tell which document each acts on.

**Fix.** Let DataGridRowAction take an optional ariaLabel(record) function (the tooltip keeps the short label); the Documents list passes "Download <name>". Additive, with a must-fire / must-not-fire test. Status: Open. Issue: https://github.com/spaarke-dev/spaarke/issues/2961 (board Type=Bug).

## D-27 — External Documents: Delete is offered to a workforce user whose role cannot delete documents (#2962)

**What.** The external Documents list shows Delete on the caller's own rows when the list grants write (canCreate). For a workforce caller the server also applies the workforce role ceiling per privilege (WorkforceRoleCeilingGate), so a role with Create but not Delete on sprk_document gets a Delete that the server refuses.

**Why it matters.** An offered action answers 403, which breaks the R4 rule that no action the UI offers may answer 403 (FR-07).

**Fix.** The documents list answers a ceiling-aware canDelete beside canCreate; the SPA shows Delete only when it is true. Needs UAC review (uac-r2). Status: Fixed 2026-11-30 on branch `fix/r4-d27-documents-candelete` (own PR; uac-r2 UAC review and a dev BFF deploy before the SPA): the list answers `canDelete` = Read on the parent + the delete route's workforce ceiling + Dataverse's document Delete privilege for a Dataverse-decided caller (review F4); the SPA shows Delete only when it is true. The delete route still enforces its ceiling (contract test). Merged in #3438 (uac-r2 UAC PASS); BFF live on dev from `78c2de884c` (GATE PASS); SPA deployed to dev 2026-12-01 in `9340a84008`. Dev check: a Collaborate partner sees Delete only on two of six rows of PRJ-000046 (Download and Version history on the rest); a no-delete workforce role is covered by the contract tests (dev has no such account). Per-row remainder: D-52 #3433. Issue: https://github.com/spaarke-dev/spaarke/issues/2962 (closed, board Type=Bug).

## D-28 — The external record Documents grid configuration is not applied by the release or provisioning path (#2963)

**What.** Since R4 task 023c the external record Documents list needs grid configuration 286be8b4-f96f-4d5a-b1d5-82fd83ca9693 in Dataverse. It is applied by scripts/Apply-ExternalRecordDocumentsGridConfiguration.ps1, which nothing runs automatically. Deploy-Release.ps1 already runs Apply-WorklistGridConfiguration.ps1 for the worklist grid, but not this one.

**Why it matters.** In any environment where the row was not applied by hand (a newly provisioned customer), every record's Documents section shows a load error and no Upload.

**Fix.** Add the apply + -Verify -RequireRow step to Deploy-Release.ps1 next to the worklist one, and to the customer provisioning run. Status: Fixed 2026-11-30 (R4 closing fixes PR) for the release path: Deploy-Release Phase 2b applies and verifies the Documents row after the worklist row; messages name the failed step (review F2). Provisioning (H12b) does not seed it: D-51 #3426. Merged in #3437 (release script; takes effect at the next release run). Issue: https://github.com/spaarke-dev/spaarke/issues/2963 (closed, board Type=Bug).

## D-29 — external-spa test suite: eight sign-in and Teams test files time out in a full run (#2964)

**What.** In a full vitest run of src/client/external-spa, tests in invite-code, workforce-auth, workforce-home-auth, no-mock-identity, teams-home-auth, teams-real-msal, InvoiceSubmitPage and DocumentUploadPage.externalUpload intermittently fail after about 86 s. The same eight files pass 452/452 when run on their own. Seen twice on 2026-11-22 (R4 task 023c); not established whether it predates 023c. No CI workflow runs this suite (deploy-external-spa.yml only builds).

**Why it matters.** A full local run is red for reasons unrelated to the change under test, so a real failure in those files can be dismissed as the known flake, and nothing in CI catches it.

**Fix.** Find the slow shared setup (likely dynamic MSAL/app imports under worker contention): raise those files' timeout or isolate them (poolOptions / sequence), then add the suite to a CI job. Status: Open. Issue: https://github.com/spaarke-dev/spaarke/issues/2964 (board Type=Bug).


## D-30 — External SPA: move the remaining hand-rolled empty states onto the shared EmptyState (#2975)

**What.** R4 task 024 (FR-17) moved the record lists (Documents, Events, Messages, Invoices, version history) onto the shared EmptyState from @spaarke/ui-components. Empty states outside FR-17's named files are still hand-rolled: OutsideCounselDashboard.tsx defines its own local EmptyState component (a copy of the shared one), and ContactsOrganizations.tsx, IssuedGrantsList.tsx, shell/NotificationBell.tsx, shell/QuickStartPane.tsx, shell/WidgetLibraryModal.tsx and shell/PortalWorkspaceShell.tsx each draw their own.

**Why it matters.** The same "no items" state looks different from page to page in the external SPA, and some of these do not announce the state to assistive tech (no role="status"), so a screen-reader user is not told a list is empty. The local copy in OutsideCounselDashboard.tsx duplicates a shared component and drifts from it.

**Fix.** Replace each with EmptyState (size compact for lists and panels), keeping wording and any action-conditional hint; delete the local copy and its emptyState* styles. Keep loading, error and truncated states as they are. Status: Open. Issue: https://github.com/spaarke-dev/spaarke/issues/2975 (board Type=Idea).

## D-31 — Shared DataGrid: column minimums cut short header labels at narrow widths (#3008)

**What.** The shared DataGrid's column minimum is `max(80, 0.5 x configured width)`, applied to the border box. That leaves about 30px for the label once padding and the sort chevron are taken off. With the 128px row-actions column, or in a narrow container, every column sits at its minimum. In the external record Documents grid at 1000px, the headers read "Ty…"/"D…" and dates are cut. The fitting only started running with task 028's PR #3000, so every host now shows this squeeze at narrow widths.

**Why it matters.** Users can't read the narrow columns' header names or dates without dragging them wider.

**Fix.** Base the minimum on the header label (about label width + 56px). Give wide free-text columns a lower floor (e.g. 0.35 x width). Status: Open. Issue: https://github.com/spaarke-dev/spaarke/issues/3008 (board Type=Bug).

## D-32 — External record Documents grid: empty band above the grid header (#3009)

**What.** In the record modal, an empty rounded band is drawn above the Documents section's grid header (shared DataGrid with host row source). It was seen in the task 028 E2E on 2026-11-23. Not investigated yet. The likely cause is an empty toolbar or message wrapper rendered when the host turns the command bar off.

**Why it matters.** It looks broken and wastes height in the record modal.

**Fix.** Don't render the wrapper when it has no content, and add a test that nothing empty is drawn above the header. Status: Fixed 2026-11-30 (R4 closing fixes PR): the shared DataGrid omits the header card when there is no view selector and no command-bar item (`commandBarHasItems`). Test `DataGrid.emptyHeaderCard.test.tsx`. The live Documents grid now passes Clear all, so the band no longer showed there; the fix covers any host with the bar off. Merged in #3437; deployed to dev 2026-12-01 in SPA `9340a84008` (the record Documents band shows Clear all, nothing empty). Issue: https://github.com/spaarke-dev/spaarke/issues/3009 (closed, board Type=Bug).

## D-33 — FetchService comment says the client normalizes SDK values; it does not (#3010)

**What.** The comment above `FetchService.ProjectEntity` (about lines 141-144) says `BffDataverseClient` normalizes SDK values. `BffDataverseClient.ts` (~:403) returns the JSON as is. So module-fetch rows carry option-set and Money values as `{ value: n, extensionData: null }`.

**Why it matters.** The comment led task 020 to read bare numbers, which was the cause of the Review detail and closed-request Delete defects fixed in PR #3000. The next reader could repeat the mistake.

**Fix.** Correct the comment and point it to `rawWholeNumberOf`. It's comment-only, so make it part of the next R4 BFF PR. Status: Done (task 031, 2026-11-23: the `ProjectEntity` remarks now state the wire shape and point to `rawWholeNumberOf`; its summary's wrong key name, `FormattedValues` for `@formattedValues`, is fixed too. The issue is closed by the main session). Issue: https://github.com/spaarke-dev/spaarke/issues/3010 (board Type=Bug).

## D-34 — Shared DataGrid: CSV export writes option-set and nameless lookup cells as JSON (#3045)

**What.** The shared DataGrid's export writes an option-set cell, and a lookup with no name, as raw JSON (`{"value":1,"extensionData":null}`). Module-fetch rows carry SDK objects; the grid shows the `@formattedValues` label, but `csvExport.ts`'s object fallback (~:80) stringifies the value. Task 033 fixed Money only (FR-20 scope); its render test pins the current behaviour.

**Why it matters.** An exported status or type column holds JSON instead of the label the user sees.

**Fix.** Extend the grid's `exportCellText` (added in task 033) to return the `@formattedValues` label, else the lookup name, for every column with one; update the pinned test. Needs the dataset-grid owners' OK. Status: **Done** (PR #3055, merged 2026-11-24 `8dd44cf528`: every cell exports the text it shows, dates as shown, export text hardening). Issue: https://github.com/spaarke-dev/spaarke/issues/3045 (board Type=Bug).

## D-35 — Shared DataGrid: currency cells without a server label are always shown as USD (#3046)

**What.** `renderCellValue`'s `currency` case (`DataGrid.tsx` ~:772-776) formats every amount that has no server label with `currency: 'USD'`. Since task 033 the CSV export reuses that text, so the "$" also reaches exported files.

**Why it matters.** A euro or pound amount without a formatted label is shown and exported as dollars.

**Fix.** Without a label, use the row's currency when known, else show the plain number. Status: Open. Issue: https://github.com/spaarke-dev/spaarke/issues/3046 (board Type=Bug).

## D-36 — Shared DataGrid: model-driven hosts may show option-set numbers (OData label annotations not read) (#3050)

**What.** `formattedLabelOf` (`DataGrid.tsx` ~:728) reads labels only from `@formattedValues`. Rows from `XrmDataverseClient` carry `{column}@OData.Community.Display.V1.FormattedValue` annotations, which nothing in the DataGrid path maps, so under model-driven hosts an option set likely shows and exports its integer, and a `_x_value` lookup column may be empty. Found by the #3045 fix review (2026-11-24); medium confidence, not verified live.

**Why it matters.** Model-driven grid users may see numbers instead of labels, in the cell and the export.

**Fix.** Verify on a dev model-driven grid; if confirmed, read the annotation forms in `formattedLabelOf` with tests for both row shapes. Status: Open. Issue: https://github.com/spaarke-dev/spaarke/issues/3050 (board Type=Bug).

## D-37 — Shared DataGrid: Export to Excel ignores the on-screen sort (#3129)

**What.** Found in the task 038 E2E (2026-11-25). The export writes rows in the order they were loaded, not the order the user sorted them on screen. On dev, Invoices sorted by Total Amount (Local) exported 10 rows in served order. The grid passes its loaded `records` to the command bar (`DataGrid.tsx` ~:1999). The export (`commandBar/CommandBar.tsx` `records`, ~:163 and ~:447, then `csvExport.ts` `exportCsv`) never sees the sort, which lives in DataGrid's `userSort` and Fluent's `sortState`.

**Why it matters.** A user sorts by amount, exports, and gets a file in another order, so the export no longer matches what they saw.

**Fix.** Pass the records sorted with the same `compare` the column uses (the active sort column and direction) to the command bar, or let the export take a sorted list. Add a test: the menu sort followed by export gives the sorted order. Needs the dataset-grid owners' OK (the shared export API). Effort: about half a day. Status: Open. Issue: https://github.com/spaarke-dev/spaarke/issues/3129 (board Type=Bug).

## D-38 — External SPA: three low-priority browser checks not run in task 038 (#3149)

**What.** Three task 038 ui-test checks were not run on dev (2026-11-25). Each needs an owner-side change: (1) FR-19 with browser storage blocked (a Chrome site-data block for the portal; `services/gridSettingsStore.ts`, `widgets/useGridSettings.ts`); (2) FR-22, a thread message with a remote image does not load it (needs an internal email with a remote image filed to a portal thread; `components/detail/RecordMessages.tsx`); (3) the high-contrast theme (Windows contrast mode). The behaviour is covered by unit tests; only the live browser check is missing. The owner rated them low priority and closed 038 with them filed ("we can close these three issues (and these are really low priority)").

**Why it matters.** A real-browser regression would not show in the unit tests: a grid that fails to load for a user who blocks site data, or a remote image loading in a portal thread.

**Fix.** Run the three at the next SPA E2E or the R4 closing task, with the owner's OK for the storage block, the test email and contrast mode; file a Bug for any failure. Effort: about an hour. Status: Open (urgency: someday). Issue: https://github.com/spaarke-dev/spaarke/issues/3149 (board Type=Idea).

## D-39 — External SPA: one entitlement code gates five record tabs against one Workforce-role table (#3153)

**What.** Since task 040, `assigned-work` opens the five record tabs for CIAM partners and granted workforce contacts.

The Workforce-role ceiling (`WorkforceRoleCeilingGate.cs` `ModuleTables` ~:273-278) maps the code to `sprk_workassignment` only. For a workforce contact this has two effects:
- A role that reads work assignments but not, for example, invoices still shows the Invoices tab. Its list fetch is refused by the ceiling, and the grid shows its empty state ("No records to display"). The shared DataGrid never renders a row-fetch error, because `useLazyLoad`'s `error` is not read (`DataGrid.tsx` ~:2138).
- A role without work-assignment Read hides all five tabs, even for a project-only grant.

Security holds: every fetch is ceiling-checked per table and Tier-2-scoped. The case arises only for a misconfigured role; the prerequisite role reads all five tables. uac-r2 reviewed it (2026-11-25) and chose to accept it as a known limit for R4, with per-tab codes as the later fix.

**Why it matters.** A workforce contact on a misconfigured role sees a tab that is silently empty, or loses tabs it could use.

**Fix.**
- Give each tab its own code, mapped to its own table, under the same grant rule.
- Optionally, show a row-fetch 403 in the shared grid as "no access" (needs the dataset-grid owners' OK).
- `WorkforceRoleCeilingGate` is uac-r2's file (task 186).

Effort: about a day plus a UAC review. Status: Open (urgency: someday). Issue: https://github.com/spaarke-dev/spaarke/issues/3153 (board Type=Idea).

## D-40 — External SPA: a licensed user linked to a WorkforceHome contact gets none of the contact's record grants (K3) (#3154)

**What.** This is known limit K3 from R3 task 090, revisited in task 040 and kept. A licensed user whose systemuser is linked to a WorkforceHome contact's home identity resolves as the systemuser. The contact's grants (and since task 040 its record tabs) don't apply to that person on the external SPA.

The fix would change principal precedence, which is escalation trigger 3 for task 040 (auth plane). uac-r2 agreed (2026-11-25) and asked for a cross-reference to the stored-link rule in ADR-028 A9.

**Why it matters.** Such a person sees fewer records than the contact's grants give. The grants go unused. This fails closed.

**Fix.** The auth plane needs to decide whether a linked licensed user gets the union of both sets of grants or stays on the licensed model. That needs an auth review and an ADR-028 check. Effort: unknown. Status: Open (urgency: someday). Issue: https://github.com/spaarke-dev/spaarke/issues/3154 (board Type=Idea).

## D-41 — External SPA: decide whether a workforce contact may submit invoices (#3159)

**What.** Since task 040, a workforce contact with record grants sees the Invoices tab. `/me` lists firms for any contact with organization memberships, on either plane, and ebilling never decided whether a workforce contact may submit. The submit routes also apply the Workforce-role ceiling, which `firms` does not reflect, so the command could be offered and then refused. Owner decision 2026-11-25: hide Submit invoice on the workforce plane for now (the Invoices grid command and the record view's action; `callerMaySubmitInvoices` in `src/client/external-spa/src/components/record/recordAccess.ts`).

**Why it matters.** If workforce contacts should submit, they can't from the SPA until this is decided. If they shouldn't, the server should say so (for example `/me` sends no firms on the workforce plane) and the client rule becomes a backstop.

**Fix.** ebilling-r1 decides, with uac-r2 for the ceiling: either (a) workforce contacts don't submit, and `ExternalUserContextEndpoint` sends no firms on the workforce plane; or (b) they do, and the offer also checks the ceiling's Create on the submission table and AppendTo on documents, after which the SPA's plane rule is removed. Effort: under a day either way, plus reviews. Status: Open (urgency: next-round). Issue: https://github.com/spaarke-dev/spaarke/issues/3159 (board Type=Idea).
## D-42 — External SPA: the email-missing screen offers no account link for a licensed user without an email claim (#3201)

**What.** A licensed Spaarke user whose home token has no `email` claim (only a username) and whose silent link failed lands on "We could not read your email address", which has no "Link my account" action. The licensedUser hint needs an email, so it is false; the link route itself needs none, so linking would work. This predates task 042: before it, the person reached the same screen after submitting the form. Found by task 042's adversarial review (K1).

**Why it matters.** Such a person waits for their admin to set the Email, though they could link now.

**Fix.** A secondary action on the email-missing screen, "I already have a Spaarke account – link it", running the existing link step (popup only from the click; `/workforce/link` still proves the account). Needs a UX decision, since the person may not know whether they have a Spaarke account. Entry-points: `RegistrationPage.tsx` (`emailMissing` view, `link()`), `WorkforceHomeGate.tsx` (`afterSilentLinkFailure`). Effort: about half a day plus tests. Status: Open (urgency: someday). Issue: https://github.com/spaarke-dev/spaarke/issues/3201 (board Type=Idea).

## D-43 — External sign-in: Dataverse exceptions in the workforce resolver answer 403; a privilege-refused bind retries forever (#3264)

**What.** Found by task 043's adversarial review (pass 1), outside task 043's scope (the POML limits it to the three binder codes). (1) `WorkforcePrincipalResolver`'s catch arms (~:196-205, :283-293, :383-389, :422-428) answer a thrown Dataverse read with `principal_not_resolved`, which the caller resolver turns into a 403. (2) `ContactIdentityBinder` (~:1769, ~:1834) reports a write refused for a missing privilege (`StoreWriteStatus.Forbidden`) as `contact_bind_failed` / `contact_create_failed`, so since task 043 the caller sees an endless "try again" (it used to be an equally wrong 403); the registration route already answers that case with a non-retryable 500.

**Why it matters.** (1) breaks ADR-028 (an indeterminate result is a retryable 503, never a 403): a workforce caller is told "denied" during a Dataverse blip. (2) makes a misconfigured environment look transient.

**Fix.** (1) map those catch arms to a fault code in `CallerPrincipalResolution.IsBinderFault` (and the SPA's `BINDER_FAULT_CODES` if a new code). (2) DONE in task 043 (UAC review): a sign-in Forbidden bind/create now answers 403 `contact_create_unavailable`. Also: tell an inconsistent-read `lookup_failed` (`DecideIntent`) apart from a fault in the trail. Auth review by uac-r2. Effort: about a day. Status: **Handed off → unified-access-control-r2** (accepted 2026-11-30; uac-r2 will fix it with D-44 and D-47 in its next fix round; label swapped). Issue: https://github.com/spaarke-dev/spaarke/issues/3264 (board Type=Bug).

## D-44 — Workforce principal resolver logs caller identifiers (#3265)

**What.** Existing log lines in `WorkforcePrincipalResolver.cs` (~:200, :288, :307, :386, :406) include the object id and home tenant id. NFR-04 says logs carry no tenant, oid, UPN, email or token. Found by task 043's review; predates R4.

**Why it matters.** Identifiers in log storage are personal data; the external plane's rule is codes only.

**Fix.** Log the deny code and correlation id only (or a hash if support needs to match a caller); check no alert depends on the fields. uac-r2 owns the resolver. Effort: an hour or two. Status: **Handed off → unified-access-control-r2** (accepted 2026-11-30; label swapped). Issue: https://github.com/spaarke-dev/spaarke/issues/3265 (board Type=Bug).

## D-45 — External SPA: seven more test files time out on a cold transform cache (#3309)

**What.** Task 044 fixed the cold-transform timeout (#2275) in `no-mock-identity.test.tsx` with a `beforeAll` module warm-up. In the same full run on a loaded machine, seven other files each failed one or two tests at the 60 s per-test limit, and all passed alone (444/444): `invite-code`, `workforce-auth`, `teams-real-msal`, `DocumentUploadPage.externalUpload`, `teams-home-auth`, `workforce-home-auth`, `InvoiceSubmitPage`. Task 044's POML limits it to the one file.

**Why it matters.** A full `npm test` on a busy machine shows false failures, so a real regression can be dismissed as flaky.

**Fix.** Copy the warm-up into each file, or a suite-level warm-up (owner decision if `vitest.config.ts` changes). Entry-point: `src/client/external-spa/tests/no-mock-identity.test.tsx` (the `beforeAll`). Status: **Superseded → D-29 (#2964)**, which already tracked these files. #3309 closed as a duplicate 2026-11-27, and the task 044 result was added to #2964.

## D-46 — Contact store: a thrown read logs the exception's full text (https://github.com/spaarke-dev/spaarke/issues/3313)

**What.** `DataverseContactIdentityStore.GetAsync` logs the whole exception object (type, message, stack) when a read throws. A transport exception carries no body, but a token-source fault's text is logged as-is, and credential-library messages can name directory or application identifiers. Found by task 045, which removed response bodies from the store's failed-read and failed-write logs.

**Why it matters.** NFR-04: external-plane logs carry no tenant, oid, UPN, email or token. Not yet checked whether such a message can carry a tenant id.

**Fix.** Log the exception type and the fixed label (as `AssignTaskRecipientGate` does), or scrub the message and keep the stack; first check that no alert depends on the text. Effort: one to two hours plus a log-assertion test. Status: Open (urgency: someday). Issue: https://github.com/spaarke-dev/spaarke/issues/3313 (board Type=Idea).

**Added 2026-12-02 (task 090 review).** `ExternalProjectDataEndpoints.cs` ~`:2859`: the event-type AppendTo probe's failure log (R4 task 008) also writes the whole exception. Fix it with the rest of this entry; noted on the issue. Same review (code-review C3): `ExternalDataService.cs` logs the raw Dataverse error body on six failed writes (~`:1083`, `:1556`, `:3484`, `:3908`, `:4138`, `:4394`; mostly pre-R4). Log the status and Dataverse error code only. Also noted on the issue.

## D-47 — Contact identity binder logs the caller's object id (https://github.com/spaarke-dev/spaarke/issues/3315)

**What.** `ContactIdentityBinder.cs` log lines on bind, create, collision and resolve include the caller's oid (~:1751, :1820, :2401, :2509, :2547, :2561). Found by task 045's review; same class as D-44 (#3265, the workforce resolver), whose issue now also lists the resolver's successful-sign-in lines (:433, :484, at Information).

**Why it matters.** NFR-04: external-plane logs carry no tenant, oid, UPN, email or token.

**Fix.** Log the contact id, decision/deny code and correlation id only (or a hash); check no alert depends on the field. uac-r2 owns the binder. Effort: two to three hours plus a log-assertion test. Status: **Handed off → unified-access-control-r2** (accepted 2026-11-30; label swapped). Issue: https://github.com/spaarke-dev/spaarke/issues/3315 (board Type=Bug).

## D-48 — External SPA: local mock mode still redirects to CIAM sign-in when a grid widget loads (https://github.com/spaarke-dev/spaarke/issues/3331)

**What.** With `VITE_DEV_MOCK=true`, a workspace tab with a shared grid widget sends the browser to the real CIAM sign-in. `src/services/gridDataverseClient.ts` (:54, :61) takes its token from `acquireActiveBffToken()`, which ignores `isDevMockEnabled()`; `me-client.ts` (:216) and `bff-client.ts` (:63) honour it. Found by task 048, whose 375px check had to use a throwaway harness.

**Why it matters.** A workspace with a grid widget cannot be used locally in mock mode, so layout and UI checks need a live sign-in or a harness.

**Fix.** In dev-mock mode serve grid reads from mock rows (as `me-client.ts` serves mock personas) or skip the token call. Dev-only; a built bundle has the switch off. Effort: two to three hours plus a test. Status: Open (urgency: someday). Issue: https://github.com/spaarke-dev/spaarke/issues/3331 (board Type=Bug).

## D-49 — External SPA: record-section open buttons under 44px at phone width (https://github.com/spaarke-dev/spaarke/issues/3370)

**What.** On dev at 375px (task 058 E2E, 2026-11-29), the button that opens a child record from a record section is under 44px high: 36px for the invoice row, 40px for the "Open event" title. Task 048's app-wide static rule covers `fui-Button` and table rows; these are custom-styled buttons.

**Why it matters.** FR-32: touch targets of at least 44px on a phone.

**Fix.** Set `min-height: 44px` inside the phone query, in the section styles or in the static rule (`components/phoneLayout.ts`), with a test. Effort: 1–2 hours. Status: Done (2026-11-30). Merged in #3397 (`8f73e70678`) and deployed to dev SPA (run 46445536278). Checked on dev at 375px: invoice row 44px (was 36px), event titles 44–60px (were 40px), no horizontal scroll. The app-wide phone rule now also covers every native button without a `fui-` class (`CUSTOM_BUTTON_SELECTOR`): 44 × 44px. Detail rows align on the first baseline at phone width, and invoice rows centre their content. Tests: `tests/MobileLayout.test.tsx` (rule must-fire; a field link matches; must-not-fire across nine Fluent button kinds). Issue: https://github.com/spaarke-dev/spaarke/issues/3370 (board Type=Bug).

## D-50 — External SPA: focus lost after a dialog opened from More actions closes (https://github.com/spaarke-dev/spaarke/issues/3371)

**What.** At phone width, Change status and Delete open from More actions. After Cancel, focus goes to the page body (seen on dev, task 058 E2E, 2026-11-29). `currentFocusTarget` (`components/createAction.tsx:128-131`) records the menu item, which Fluent portals outside the record dialog, so `closest('[role=dialog]')` is null. On close the item is gone and there is no dialog to fall back to. Desktop (inline toolbar button) is unaffected. Task 048 recorded this path as untested.

**Why it matters.** A keyboard or screen-reader user loses their place in the record. Esc no longer reaches the record, and Tab starts again from the page (FR-03, WCAG 2.4.3).

**Fix.** When the opener sits in a `[role=menu]`, use the menu's trigger (More actions) or its record dialog as the target. Add a must-fire test (phone, Cancel → focus on More actions or the record) and a must-not-fire pair (inline path unchanged). Effort: 1–2 hours. Status: Done (2026-11-30). Merged in #3397 (`8f73e70678`) and deployed to dev SPA (run 46445536278). Checked on dev at 375px: event record → More actions → Change status (Enter) → Cancel leaves focus on More actions inside the event record; Esc then closes only the event record, focus stays in the project record; no console errors. `currentFocusTarget` now returns the open menu button (`aria-haspopup="menu"`, `aria-expanded="true"`, never a submenu item) and its dialog when focus is in a portalled menu. With no such button, it falls back to the topmost open dialog. This also helps the DocumentLibrary row menus on the page. Tests: `tests/RecordTemplateChildDialogs.test.tsx`: a unit must-fire test; a fallback test; a submenu test; two must-not-fire tests; and the phone integration test (Delete request from More actions → Cancel → focus on More actions → Esc closes the record). Issue: https://github.com/spaarke-dev/spaarke/issues/3371 (board Type=Bug).

## D-51 — Customer provisioning does not seed the external record Documents grid configuration (https://github.com/spaarke-dev/spaarke/issues/3426)

**Found.** 2026-11-30, while fixing D-28 (R4 closing fixes).

**What.** L2 provisioning's H12b seeds only the ontology worklist grid row, and H13 checks only that one. D-28 added the external record Documents row (`286be8b4-f96f-4d5a-b1d5-82fd83ca9693`) to `Deploy-Release.ps1` Phase 2b. A stamp provisioned through L2 alone still has no row until a release runs or someone runs the script by hand.

**Why it matters.** On a newly provisioned customer, every external record's Documents section shows a load error and no Upload.

**Entry-points.** `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/` (`DataverseWebApiFixedGridConfigSeeder.cs`, `ExternalRecordDocumentsGridConfiguration.cs`, `AppConfigSeedModule.cs` registration (1d)) and `Handlers/E2EAcceptance/GridConfigurationRowVerifier.cs` (H13 step 7g). Workaround: `scripts/Apply-ExternalRecordDocumentsGridConfiguration.ps1`.

**Fix.** A second `IAppConfigSeeder` backed by `config/external-record-documents.gridconfiguration.json`, plus a matching H13 verifier. About a day. Owner: `customer-provisioning-orchestration-r1` (accepted 2026-12-03). Status: Fixed by the #3426 PR (H12b scope `external-record-documents` + H13 step 7g); live on a stamp once the L2 Worker is deployed. Issue: https://github.com/spaarke-dev/spaarke/issues/3426 (board Type=Bug).

## D-52 — External documents: Delete can still be offered to a Dataverse-decided caller whose row Delete is denied (https://github.com/spaarke-dev/spaarke/issues/3433)

**Found.** 2026-11-30, by the D-27 implementer (pre-existing, outside D-27's list-level scope).

**What.** `canDelete` (D-27) answers the delete route's list-level rules (Read on the parent, workforce ceiling). For a caller whose access Dataverse decides, the DELETE route also checks Dataverse Delete on the row (`AuthorizeDeleteOwnAsync`), per row. The list does not answer that result, so the caller can be offered Delete on their own row and then be refused.

**Why it matters.** It breaks FR-07: no action the UI offers may answer 403.

**Fix.** A per-row `canDelete` for Dataverse-decided callers (one probe per page, reusing the route's check), with a UAC review. About a day. Status: Open (urgency: next-round). Issue: https://github.com/spaarke-dev/spaarke/issues/3433 (board Type=Bug).

## D-53 — External project page shows placeholder dashes for Project Type, Matter Type and Practice Area (https://github.com/spaarke-dev/spaarke/issues/3469)

**Found.** 2026-12-01, in the dev check of the SPA deploy of `9340a84008` (pre-existing).

**What.** `src/client/external-spa/src/pages/ProjectPage.tsx` ~:221-229 renders `'—'` for Project Type, Matter Type and Practice Area on every project; nothing reads them. The record modal for the same project shows the real values (PRJ-000046: Litigation, Appellate).

**Why it matters.** Partners still reach the standalone page through emailed `/project/{id}` links, the upload page's back link and the dashboard's project click, and are told a project has no type or practice area when it has one.

**Fix.** Read the three values the record view already shows, or route `/project/{id}` to the record template (R4's single record view) and retire the standalone page. Owner choice. Hours, or about a day for the route change with link tests. Issue: https://github.com/spaarke-dev/spaarke/issues/3469 (board Type=Bug).

**Owner choice (2026-12-01): "the best technical solution for the product, not the quick fix".** `/project/{id}` redirects to `/?record=project:{id}` (other query parameters kept; a non-GUID id shows the 404 view), so a project opens in the record view; `ProjectPage.tsx` and its tests are removed. Regression inventory: the page's Contacts tab was the only place with Invite User and the caller's issued grants with Revoke, so the project record gains a Contacts section with an "Invite user" section action (contact callers with a known Collaborate/Full Access `/me` level only; never internal staff, whom the grant routes refuse). The invite dialog is now a SprkModal child. Also fixed: the record view retries a sign-in fault (FR-28) as the page did; old `/project/{GUID}` Teams sub-page links are restored. Accepted loss: the "Secure Project" badge (every external project is secure; showing it needs a new allow-listed column). Unverified (K): the grant route checks the caller's direct grant on Secure/Limited projects, so a caller whose `/me` level is inherited could still be refused. **Status: Done.** Merged in #3484 (`690006cb04`). Deployed to dev 2026-12-01 on the owner's go: run 46625887389, tag `external-spa-dev-690006cb04`, headSha checked. The build also carried other projects' shared-UI changes (#3461 auto-hide scrollbar; #3466/#3467 upload file types). Dev check, partner session:
- `/project/{PRJ-000046 id}` opens the record view and leaves `/`;
- the Contacts section shows the intro line, "Access you granted", contacts and organisations;
- Invite user opens the SprkModal child, Cancel closes only that child, and focus returns to Invite user (no grant was made);
- `/project/not-a-guid` shows the 404 view;
- no console errors.

#3469 closed.

**Wrap-up review (task 090, 2026-12-02).** The K above was the wrong check. The grant route reads the same composed rights `/me` reports. The real gaps were the workforce-role ceiling and organization membership. Fixed in the 090 wrap-up PR: Invite user and the issued-grants list are hidden on the workforce plane, and Invite user is hidden when `/me` `firms` is empty. What remains is D-54.

## D-54 — External SPA: Invite user still offered to a partner with no organization when eBilling is off (https://github.com/spaarke-dev/spaarke/issues/3576)

**Found.** 2026-12-02, by the task 090 adversarial review (auth pass), while fixing its F1.

**What.** The grant route refuses a contact with no active organization (403 `no_organization`, `ContactGrantorAuthorizationFilter.cs` ~:199-206). The 090 fix hides Invite user when `/me` `firms` is an empty array. `firms` is built from the same organization memberships, but `/me` fills it only when eBilling is enabled. When eBilling is off, or the read fails, `firms` is absent, so the SPA cannot tell "no organization" from "unknown" and still offers Invite user.

**Why it matters.** FR-06/FR-07: no action the UI offers may answer 403.

**Fix.** A per-project `canInvite` on `/me` from the grant route's own grantor evaluation (this also stops a grant decision from leaning on an invoice field), or an always-populated organization signal. Needs a UAC review. About half a day plus a BFF deploy. Status: **Done** — `/me` per-entry `canInvite` (with `canListIssuedGrants`, `canRevokeIssuedGrants`, `canSubmitInvoice`) shipped in #3630 (merged 608b7b7cb9, 2026-12-04), live on dev BFF and SPA. Issue: https://github.com/spaarke-dev/spaarke/issues/3576 (closed; board Type=Bug).

## D-55 — External SPA: a document filed only on a service request is listed but cannot be opened (https://github.com/spaarke-dev/spaarke/issues/3713)

**Found.** 2026-12-04, by intake-pipeline-r1 on dev (a service request, signed in as its requester); handed to spa-r4 with the owner's go. uac-r2 agreed the approach.

**What.** The request's Documents section lists the document (the list comes from the request's own documents route). Selecting the name opens the document record, which reads itself through the module fetch seam. The documents module reaches a document only through a project, matter or work assignment, so a request-only document is not in the caller's set and the view says "You don't have access to this record". Download and Preview inside the opened document also try only the project, matter and work-assignment routes (`documentParentCandidates`). The failure is closed: nothing is exposed.

**Why it matters.** FR-06/FR-07: the UI must not offer an action it cannot complete.

**Fix (agreed with uac-r2, 2026-12-04).** SPA only, no access-rule change. The document opened from a record's Documents list is read again through that list (a per-opening reader, R4 task 015's pattern), and its Download and Preview go through that record's documents route. **Not** a service-request scope dimension on the documents module: uac-r2's binding rule (task 028) is that a service request is a core record, never grantable to a contact, with no service-request root set. If the list-based read cannot work, take it to uac-r2 before writing code. Status: **Done** in code: PR #3720 merged (f610f1e252, 2026-12-05); **live on dev** 2026-12-05: SPA f610f1e252 deployed from tag `external-spa-dev-f610f1e252` on the owner's go (run 47511346728; rollback tag `external-spa-dev-rollback-95d29b8643`). Issue: https://github.com/spaarke-dev/spaarke/issues/3713 (closed; board Type=Bug).

## D-56 — External SPA: OutsideCounselDashboard truncated-list test fails intermittently (https://github.com/spaarke-dev/spaarke/issues/3719)

**Found.** 2026-12-05, running the full external-spa suite for #3713. Pre-existing on master (reproduced with master's SPA source).

**What.**
- `tests/OutsideCounselDashboard.truncated.test.tsx` "a COMPLETE empty list keeps its empty states and shows no notice" sometimes waits out its timeout for the empty-state text. It passes 5/5 alone (`-t "COMPLETE empty"`) but fails about 1 run in 3 with the whole file, which points to state leaking between cases (the file has no `afterEach(cleanup)` and resets only two mocks).
- A second case ("a cut-short document list ... N+") failed every run (`getByText` right after the heading). It is fixed in the #3713 PR (`findByText`, as d6dc437943 did for the sibling case), plus load-tolerant waits.

**Why it matters.** A red external-spa suite hides real regressions.

**Fix.** Find the leak (explicit cleanup, reset every mocked reader), then check whether the dashboard can show an empty state before a list settles. About 1-2 hours. Status: **Done** 2026-12-06: PR #3815 merged (713b442d4e). Cause: the tests' `useExternalContext` mock built a fresh context object on every render, so the dashboard's `[context]` effects re-fetched in a loop (4-6 loads instead of 1). The fix gives one stable mock in the three dashboard test files and adds load-once guards. Test-only. Issue: https://github.com/spaarke-dev/spaarke/issues/3719 (board Type=Bug).
## D-57 — External SPA: the Documents tab leaves out documents on the caller's service requests (https://github.com/spaarke-dev/spaarke/issues/3734)

**Found.** 2026-12-05, by the owner on dev while retesting #3713 (a requester's two service requests carry returned documents; the Documents tab shows only two matter documents).

**What.** The workspace Documents tab (`widgets/DocumentsWidget.tsx`, grid 3af4102c) reads the `documents` module, whose scope dimensions are project, matter and work assignment (`ExternalAccessModule.cs` ~:540-573). A document filed on a service request is listed only by that request's own Documents route (`GET /servicerequests/{id}/documents`, `ExternalProjectDataEndpoints.cs` ~:346). Owner: "a user expects to see all Documents from across whatever records they have access to".

**Why it matters.** The tab reads as "all my documents" but silently leaves out the outputs returned on the user's requests.

**Fix.** Needs a uac-r2 ruling first: uac-r2's rule (task 028) is that a service request is not a contact access root, and the #3713 fix deliberately added no service-request dimension to the documents module.
- A (recommended): the documents module also lists what the caller's own request Documents routes would list (same requester rule and withholding), and those rows open through the request's route (the #3713 opener). BFF + grid column + SPA opener; uac-r2 review and dev BFF deploy. About 1 day.
- B: SPA only, the tab adds the rows from each of the caller's requests' Documents routes. No access change; one call per request. About half a day.

Status: **Done** in code — owner chose A; uac-r2 ruled it acceptable with conditions (exact parity with the request route, no per-row bypass, read-only, per-request resolution, fail closed) and gated the PR (PASS at ab1607c109). PR #3743 merged 1d1f0c481e (2026-12-05); **live on dev** 2026-12-05: BFF 4890f7f3fb (uac-r2, owner's go; rollback 82100e5dfb), SPA 1d1f0c481e from tag `external-spa-dev-1d1f0c481e` (run 47574678057; rollback tag `external-spa-dev-rollback-f610f1e252`). uac-r2 GATE PASS. **Owner retest passed 2026-12-06** (Tony Howe: the request documents show in the Documents tab and open/download), on BFF candidate 64 (4ade5f9186). Issue: https://github.com/spaarke-dev/spaarke/issues/3734 (board Type=Bug, closed).

## D-58 — External SPA: a request's Documents section can offer Delete that answers 403 (https://github.com/spaarke-dev/spaarke/issues/3744)

**Found.** 2026-12-05, by the D-57 gate-fix implementer. Pre-existing.

**What.** A service request's own Documents section (`DocumentLibrary`) offers Delete on the caller's own upload from the list's `canDelete` (creator stamp). When staff have also filed that document under a matter (or project / work assignment) the caller cannot read, `DELETE /api/v1/external/documents/{id}` (`AuthorizeDeleteOwnAsync`, which needs Read on every parent) answers 403. The 403 is the correct fail-closed answer: nothing is exposed, but the UI offers an action it cannot complete.

**Why it matters.** FR-06/FR-07: no action the UI offers may answer 403.

**Fix.** The list's `canDelete` must apply the same check as the delete route (every root the document is filed under, not only the request). uac-r2 (2026-12-05): belongs with #3433 (D-52, per-row document canDelete); whoever takes #3433 owns it, uac-r2 gates. About 2 hours plus a BFF deploy. Issue: https://github.com/spaarke-dev/spaarke/issues/3744 (board Type=Bug).

**Status: Done and deployed to dev.** BFF candidate 66 (`5e9f2c610c`, uac-r2 gate passed 2026-12-08); portal deploy of master `604e525e59` on 2026-12-11 05:50 UTC (run 48723492224).
- PR #3854 merged as bbc9e42040; issue #3744 closed. Two Opus adversarial reviews and the uac-r2 gate (no findings).
- Document lists (project, matter, WA, SR), event lists and `GET /events/{id}` answer a per-row `canDelete` from the delete route's own decision (`DeleteOwnRowDecisionAsync`), including for a narrower #3154 principal. The SPA offers Delete only on `canDelete === true`.
- Deploy: in uac-r2's next dev candidate, on the owner's go; BFF before SPA.

## D-59 — External SPA: every list tab takes about 3 s, because grid configuration and metadata are re-read in series on each visit (https://github.com/spaarke-dev/spaarke/issues/3813)

**Found.** 2026-12-06, by spa-r4 in the dev portal as Tony Howe, measured in the browser after the owner reported the portal "seems a little slow".

**What.** Opening a list tab (Service Requests, Projects, Matters, Work Assignments, Documents, Invoices) makes three BFF calls strictly in series, each about 1 s:
1. `GET /api/dataverse/record/sprk_gridconfiguration/{id}`;
2. `GET /api/dataverse/metadata/{entity}`;
3. `POST /api/dataverse/fetch`.

So each tab takes about 2.8–3.5 s. Going back to a tab already visited repeats all three calls. The grid configuration and the entity metadata do not change during a session, but the SPA's grid client (`services/gridDataverseClient.ts`) caches neither. The BFF caches metadata for 6 h, but each call still pays the per-request access resolution, which is about 1 s (uac-r2's #3811). The Invoices tab also calls `/me` again.

**Why it matters.** Every tab switch costs about 3 s of waiting, and about 2 s of that is re-reading data that has not changed.

**Fix.**
- Session-scoped cache in the SPA's grid client adapter for grid configuration records and entity metadata, keyed by id or entity plus the requested attributes. A failed read is not cached. This is SPA-local, with no shared-lib or BFF change. Expected: a revisit costs about 1 s (the fetch only).
- Then measure. Parallelizing metadata with the fetch inside the shared DataGrid (first visit about 3 s → about 2 s) is a separate, shared-lib change, offered to its owners.
- The server-side cost per call is uac-r2's #3811.

Issue: https://github.com/spaarke-dev/spaarke/issues/3813 (board Type=Bug).

**Status: Done and deployed to dev.** BFF candidate 66 (`5e9f2c610c`, uac-r2 gate passed 2026-12-08); portal deploy of master `604e525e59` on 2026-12-11 05:50 UTC (run 48723492224). PR #3826 merged as 4c916ceaff. The SPA's grid client caches grid configuration records and entity metadata per session and per backend key (failed reads are not cached; cleared on sign-out). Next: an SPA deploy on the owner's go, then re-time the tabs.

## D-60 — Shared DataGrid reserves cell padding twice on border-box hosts, so columns are squeezed (https://github.com/spaarke-dev/spaarke/issues/4185)

**Found.** 2026-12-11, by spa-r4 while moving the record Events list to a full-width row (D-25, #2960, owner decision 2026-12-11).

**What.** The shared DataGrid's container fit (`DataGrid.tsx` `columnSizingOptions`, ~line 1934) takes 24 px per visible column off the available width (`perColPaddingReserve`), which is right only for `content-box` cells. The portal (`src/client/external-spa/index.html:10`) and the Console set `box-sizing: border-box`, so there the reserve is lost space: about 190 px across eight columns. `columnMinWidth` also counts the header padding and chevron.

**Why it matters.** In the full-width Events row, the eight columns get 803–896 px of fit space in a 1061–1138 px table. The label floors of the six non-date columns alone are 696 px, so Due and Added are squeezed to their 80–96 px floor, and "Dec 12, 2026" and "September 30, 2026" are cut, with a tooltip. No config-only width balance fixes it (measured by the implementer on the D-25 branch). Every portal grid loses the same space.

**Fix.** Take the reserve only when the rendered cells are `content-box`. Check every host in the browser before and after. This is a shared-lib change, so it needs the dataset-grid owners' agreement, or the owner's on their behalf.

Issue: https://github.com/spaarke-dev/spaarke/issues/4185 (board Type=Bug).

**Status: PR #4214 open 2026-12-12** (`work/spa-r4-d60-grid-padding`), as its own PR beside D-25 #4210; whichever merges second flips D-25's Due/Added "below floor" assertions in `EventsCalendar.sharedGrid.test.tsx`. Still to do: browser check of each host at 1280×720 and 1440×900, and the owner's agreement for the shared-lib change.

## D-61 — Shared DataGrid auto-fit measures the padded scroll container, so grids without row actions can scroll sideways by about 24 px (https://github.com/spaarke-dev/spaarke/issues/4213)

**Found.** 2026-12-12, by the adversarial review of D-60 (#4214). It predates D-60. It has not been checked in a browser (medium confidence).

**What.** Fluent's auto-fit measures the grid's parent, the shared `DataGrid` scroll container (24 px padding), with `getBoundingClientRect`, so the measured width includes the padding and any scrollbar. With no pinned row-actions column last, Fluent stretches the last data column to that width.

**Fix.** Confirm it in a browser. If it shows, wrap the FluentDataGrid in a padding-free div or pass `containerWidthOffset`, and add a test that models the padding-inclusive measurement.

Issue: https://github.com/spaarke-dev/spaarke/issues/4213.

**Status: Open.**
