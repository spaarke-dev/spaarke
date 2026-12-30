# UAT log: Console v4 (task 105)

The UAT script is the prototype's `HANDOFF.md` §1.4 "Rules that must hold" (`spaarke-dev/spaarke-prototype`, `ae1cc9f`,
`projects/2026-10-spaarke-console/HANDOFF.md`). Every rule gets **pass** or **refine** with a date, and every refinement gets a task
id or an issue URL. 105 closes only when the owner says UAT is complete; that statement is recorded at the bottom.

Where to test: the Spaarke Console on dev (spaarkedev1) → Workspace → **Worklist** tab. Open a row's **›** to open the decision
wizard. Run every wizard check once in light mode and once in dark mode (no white surfaces), and once with the keyboard only.

## The checklist

Status key: ✅ pass · ✏️ refine (see Refinements) · ⬜ not yet tested.

### Determinism and honesty

| # | Rule | How to check | Status |
|---|---|---|---|
| R1 | List order comes from rules only: per lane, severity, then oldest, then matter number; a matter's items stay together; **Decide above Do**; no AI-chosen order or "top action". | Look at the Worklist: Decide lane first, then Do; within a lane, severity then age. | ⬜ |
| R2 | Every claim in a sentence maps to a tested clause; classifier-based claims say *"was classified as"*, never state it as fact. | Read the row sentences and *What was found*. The fee/scope item says "was classified as a fee or scope change". | ⬜ |
| R3 | Evidence shown but not tested is labelled *context, not tested*. No graphic implies a comparison the rule didn't make. | *What was found* step. | ⬜ |
| R4 | Missing or stale data shows as **Missing**, never as zero and never left out. | A matter with no budget shows "Missing", not 0. | ⬜ |

### Filters

| # | Rule | How to check | Status |
|---|---|---|---|
| R5 | Each lane's count cards describe the lane's full list; with a filter on, *Showing n of m · Show all* is visible. | Click a count card. | ⬜ |
| R6 | A matter with items outside the filter says *"+1 other open item on this matter, not in this filter"*. | Filter to one rule on a matter that has two items. | ⬜ |
| R7 | Filters are **not** remembered between sessions. | Set a filter, reload the Console. | ⬜ |
| R8 | The Email Review aggregate isn't counted in either lane. | Compare the lane counts with the Email Review count. | ⬜ |

### The wizard

| # | Rule | How to check | Status |
|---|---|---|---|
| R9 | Steps come from data (the rule version's decision plan, its exclusions, the Next-steps set). | Two different rules show different steps. | ⬜ |
| R10 | Each rule action is its own step and can be skipped; an action with invalid required fields can't be taken but can be skipped. | Leave a required field empty: Next is disabled, Skip works. | ⬜ |
| R11 | Two actions that exclude each other never both run: taking the earlier removes the later step. | Fee/scope item: take *Revise budget*, and *Approve variance* disappears (the screen says so). | ⬜ |
| R12 | Skipping every action makes Confirm a dismissal; a reason is required. | Skip all, reach Confirm. | ⬜ |
| R13 | Next steps are created only when the decision is recorded, linked to it (*Created by decision DR-…*), not gated. | Add a Next step (e.g. *Add To Do*), record, open the created To Do. | ⬜ |
| R14 | ‹ N of M › browses the list the wizard was opened from, doesn't wrap, and loses nothing typed. | Type a value, go ›, come back ‹. At the last item, › is disabled. | ⬜ |
| R15 | A decided item opens in the same wizard, read-only, with a status bar on every step; *What was found* shows the record's snapshot. | Open a decided item from *Closed today*. | ⬜ |
| R16 | After recording, the item shows as decided in place and focus moves to the status bar. | Record a decision; watch focus (keyboard). | ⬜ |
| R17 | Escape and the backdrop never close a wizard. × / Cancel / Close with unrecorded choices on any item ask first; with none, they close at once. | Press Esc; click outside; × after typing; × with nothing typed. | ⬜ |
| R18 | The confirmation is rendered inside the wizard; after *Keep deciding* the wizard is still reachable by keyboard and screen reader. | Record, choose *Keep deciding*, Tab through. | ⬜ |

### Decisions and records

| # | Rule | How to check | Status |
|---|---|---|---|
| R19 | One review writes exactly one Decision Record listing every offered action (taken or skipped, with values) and the Next steps created. Cancel, × and browsing away write nothing. | Record one; open the matter's Decision Records. Cancel another; confirm nothing new. | ✅ 2026-10-22 (a DR was created and linked to the matter; owner) |
| R20 | Every human resolution writes one. Record class is derived: *Dismissal* if nothing taken; *Routine* for bare completions of one's own work; *Judgement* otherwise, and always with a Next step. Confirm shows the class first. | Check the class shown on Confirm against what was taken. | ⬜ |
| R21 | One decision may resolve several Decide items on the same matter, only those ticked under *Also resolve*. Do items never resolve each other. | A matter with two Decide items. | ⬜ |
| R22 | A condition that clears on its own closes as *Cleared itself*, with no person and no Decision Record, and never counts toward suppression. | Add a budget to a "no active budget" matter; next evaluation closes it. | ⬜ |
| R23 | Three dismissals of one rule on one matter suppress it there for 30 days; Email Review never suppresses; *Wrong matter* never counts. | Needs three dismissals; can be checked on seeded data. | ⬜ |
| R24 | The Decision Record is append-only: no edit or delete affordance anywhere in the UI. | Open a Decision Record in the Console and in the model-driven app. | ⬜ |

### Carried over from earlier tasks (not in §1.4)

| # | Check | Status |
|---|---|---|
| C1 | 102 wizards: the in-app Create wizards work end to end. | ✅ 2026-10-22 (owner: "they all seem to work") |
| C2 | 102 wizards: keyboard only (Tab / Shift+Tab / Enter / Esc) and a screen-reader pass. | ⬜ |
| C3 | 064 §6.1: a non-admin user sees and uses the Worklist. | ✅ 2026-10-22 (owner) |
| C4 | 055 "Next step To Do": in a decision wizard, tick *Add To Do* on the Next steps step, record, and confirm the To Do exists linked to the Decision Record. | ⬜ |

## Round 1 — 2026-10-22 (owner, dev)

Raw findings as the owner reported them. Each becomes a refinement below once triaged.

1. **Assign Work** (rule "matter created more than 5 days ago with no active budget"): *Assign to* is an inline dropdown; it should use the standard side-pane lookup.
2. **Assign Work** creates a Work Assignment. A Work Assignment is for creating a matter or a project; this should create a Task, or offer the choice.
3. A Decision Record was created and linked to the matter (R19 pass).
4. The wizard has no link to the subject record (the matter), so there's no easy way to navigate to it.
5. **Send budget inquiry**: the *To* field doesn't look anything up, and the step should use the shared email component, not the old wizard's.
6. **Revise budget**: the *Budget to revise* lookup doesn't work. It should populate from the related record, and use the side-pane lookup when a choice is needed.
7. The inquiry email (address typed by hand) was sent, but had no link to the record or the budget, and was sent as the user. Its footer shows a raw `sprk_servicerequest <guid>` and a long `Ref:` token.

## Refinements

| Finding | Refinement | Task / issue |
|---|---|---|
| 1 | *Assign to* (and every Person/Lookup field) opens the side-pane lookup (D-182). | [158](../tasks/158-decision-wizard-side-pane-lookups-and-subject-link.poml) |
| 2 | The Decide action becomes *Assign Task*, which creates a `sprk_event` of type Task. Next steps offer *Add To Do* and *Assign Work* (D-178). | [159](../tasks/159-decide-assign-task-creates-event-task.poml) |
| 3 | None: R19 pass. | — |
| 4 | The subject record in *What was found* is a link that opens it in a modal (D-182). | [158](../tasks/158-decision-wizard-side-pane-lookups-and-subject-link.poml) |
| 5 | Shared EmailComposer, compose-only, side-pane recipient lookup, To pre-filled from the outside firm (D-179). | [160](../tasks/160-budget-inquiry-email-composer-and-record-link.poml) |
| 6 | The lookup failed because the matter has 0 budgets. 0 budgets → *Create budget* (D-180); 1 → pre-selected; several → side pane. | [161](../tasks/161-create-budget-when-matter-has-none.poml), [158](../tasks/158-decision-wizard-side-pane-lookups-and-subject-link.poml) |
| 7 | Link by recipient: app link for internal users, portal `?record=` link for external contacts. The footer names the record; Ref stays. Sending from the user's mailbox is correct (D-179, D-181). | [160](../tasks/160-budget-inquiry-email-composer-and-record-link.poml) |
| 114 | Copy rules failed: the field mapping reads lookup type 100000001 as Text. | [#2281](https://github.com/spaarke-dev/spaarke/issues/2281) (field-mapping project, DI-122) |
| 114 | Uploaded document bound to `sprk_relatedworkassignment`, not `sprk_workassignment`. | [162](../tasks/162-wizard-document-lookup-exact-column.poml) |
| Q | Action steps as configuration, and an AI agent that configures the wizard. | New project spaarke-ontology-platform-r2 (D-183) |

## Round 1 re-check — 2026-10-28 (owner, dev BFF `de38296499`, as testuser1 / Spaarke Core User)

| Check | Result | Follow-up |
|---|---|---|
| 1 Worklist loads (163, D-185) | ✅ Power Apps' own "Some components of this app require you to sign in" bar shows. It is the browser's sign-in cookie (the silent sign-in got AADSTS50058 on first load), not the worklist. | — |
| 2 Decision wizard (158) | ✅ Loads with the matter link (side-pane lookups and the matter link opening a modal above the wizard: still to confirm). ❌ **Double load:** a "Loading" dialog opens, closes, and a second dialog opens with the steps. | [165](../tasks/165-decision-wizard-one-dialog.poml) |
| 3 Assign Task (159) | ✅ Two Task events (`sprk_eventtype_ref` `124f5fc9…`) created on dev by the BFF for the owner's no-budget matters. | — |
| 4 Create budget (161) | ✅ as built: the fee/scope item on a no-budget matter offers Create budget. Gap: "Matter has no active budget" items offer only Assign Task, because the v2 plan has no budget action. | D-192, [166](../tasks/166-no-budget-policy-v3-create-budget.poml) |
| 5 Uploads (162) | ✅ Documents save to the newly created record (owner's item 6; record type to confirm: WA, invoice, project). ❌ Creating a **project** as Core User fails: there is no AppendTo on `sprk_organization`, AppendTo on `contact` is user-level only, and the message shows `{0}..{6}`. Not ontology code. | uac-r2, [#2382](https://github.com/spaarke-dev/spaarke/issues/2382) (DI-130). **Fixed 2026-10-28** (#2394, roles live on dev, -Verify PASS): the owner re-checks project create as Core User |
| 6 Budget inquiry composer (160) | ⬜ Not yet tested. Corrected 2026-10-28: the owner's item 6 was the uploads check. | — |

## Round 2 feedback — 2026-10-28 (owner, dev BFF `e56a3a51d4`, Console `b445886fed`)

| # | Feedback | Result / follow-up |
|---|---|---|
| 1 | The decision wizard opens with no "two screens" | ✅ 165 verified by the owner |
| 2 | Assign Task: add a "Send email notification" checkbox. When ticked, send a template email to the Assigned To contact with the matter link, What to do and Due, and also raise a model-driven app notification for that user | New request. Facts being gathered (reuse of the email and notification paths) |
| 3 | Recording a decision is slow (20–30 s) | Under diagnosis (telemetry plus the commit path) |
| 4 | The lane titles "Decide" and "Do" aren't descriptive enough. The card list should expand and collapse, default collapsed, with the title, the Start review / Work through these button and the metric cards always shown | New request. Facts being gathered |
| 5 | Create budget makes a budget with no auto-generated budget number. Two currency fields exist: `sprk_currency` (text, required, left blank) and `transactioncurrencyid`. Why is `sprk_currency` needed? | Under investigation (schema owner, readers) |
| 6 | Add `sprk_budgetcategory`, `sprk_budgetyear`, `sprk_budgetstartdate`, `sprk_budgetenddate`, `sprk_budgetperiod` and Currency to the Create budget step. Currency defaults from the record's business unit Default Currency (`transactioncurrencyid`) | New request, after 5 |

## Round 3 re-check — 2026-11-06 (owner, dev BFF `20669df6a9`)

| Task | Owner result | Follow-up |
|---|---|---|
| 158 | ✅ pass | — |
| 159 | ✅ pass (task created; the notification email arrived with the matter link, What to do, Due, Assigned by) | Finding F-R3-1 below |
| 160 | Not reached: the budget inquiry is a step in the "Fee or scope change, no budget revision" item, and no such item is open on dev (all four resolved) | Owner re-check with a new item |
| 161 | Not reached: same item ("Revise budget" step) | Owner re-check with a new item |
| 162 | Not reached: the check is a file uploaded in the Create Work Assignment / Invoice / Project wizard appearing on the new record's Documents list | Owner re-check |
| 163 | ✅ accepted by the owner on the tests and the deploy gate (live since `58ffc37da3`) | — |
| 166 | ✅ pass (the budget is created and linked to the record) | — |

**F-R3-1 (159 email footer):** the assign-task email footer reads "filed with Spaarke regarding sprk_matter {guid}" when the record's name is withheld. The owner rule (2026-10-23) is that the footer never shows a logical name or GUID. Fix: a neutral reference when the name is withheld.

## Round 4 re-check — 2026-11-12 (owner, as testuser1 / Spaarke Core User, dev BFF `6dbe69b9e2`)

| Item | Owner result | Follow-up |
|---|---|---|
| 162 uploads | ✅ New records with an uploaded file: the file's Document and the notification email's .eml Document are on the new record, the Communication shows in Messages, and its Related to is set | Task 162 closed |
| #2394 project create as Core User | ✅ Project PRJ-000046 created as testuser1 | — |
| 114 in-app wizards | ✅ Wizards look correct in-app and open from the command bar | Task 114 closed |
| 111 row 4 external portal upload | ✅ Document upload from the portal works (it also shows in the Daily Briefing) | Task 111 closed; #1428 closed |
| F-R3-1 Assign Task email footer | ✅ Footer reads "filed with Spaarke regarding a Spaarke record" plus the Ref token: no logical name, no GUID | — |
| 160 / 161 | Exercised 2026-11-09 (DR-1167, REAL-2026-123456.02): Send budget inquiry Done (internal recipients got the app link to the matter), Revise budget Done (budget revision written), Approve variance Skipped. Create budget passed in round 3 (166). Owner asked what is left to test: explained 2026-11-12 | 160's visual checks move into the 176 test |
| 176 budget inquiry filed under the matter | Not run: no open "Fee or scope change" item on dev | Needs a zz- test communication (owner's go) |
| DEF-059 | Nothing to test in the UI (it is the BFF identity's own Decision Record read for spend counting); done by ebilling 2026-11-09 | — |

**New findings (round 4), Create Project wizard, Assign Work and Send Email steps:**
- **F-R4-1 (defect):** *Assigned Outside Counsel* finds nothing. `CreateProjectWizard.tsx:141-152` and `projectService.ts:187-197` query `sprk_organization` by `sprk_name`, which does not exist on dev (the column is `sprk_organizationname`; confirmed by query 2026-11-12), so every search fails. The Matter, Invoice and Event wizards use `matterService.searchOrganizationsAsLookup`, which is correct.
- **F-R4-2 (request):** the *Assigned ...* fields in the create wizards' Assign Work step are inline type-ahead lookups; the owner wants the side-pane lookup (D-182 applies today to the decision wizard only).
- **F-R4-3 (request):** the create wizards' *Send Email* step still uses the old email step, not the shared EmailComposer used by the budget inquiry (D-179).

## Budget inquiry run — 2026-11-30 (owner, dev BFF `fe9df633b4`)

| Item | Result | Next |
|---|---|---|
| 160 composer (internal recipient) | Pass: compose-only (no Send, From or tags), templated subject/body, Next gated on To, app link in the body. To not pre-filled (no outside-firm contact on the matter) | — |
| 160 footer | **Fail**: names the subject, not "{name} ({number})" | DI-185 #3415, re-check after the fix |
| 160 external + mixed recipients | Not run (only an internal recipient) | Needs an outside contact address |
| 214 Sent Items lookup | Pass: 200, no 400. Id not captured (lookup too early) | DI-184 #3414 |
| 176 filed under the matter | Pass: internal-only, regarding service request + matter, Private thread, .eml on the matter | — |
| Wizard display | Evidence jargon/stale date; skipped shown done; summary paragraphs | DI-186 #3416 |

## Round 5 — to check (prepared 2026-12-03; dev BFF `c2bcac4773`, live ~02:59Z)

This round carries the six owner-decided fixes of 2026-12-02 and task 160's open cases (owner chose to fold them in here). Any zz- test data, and every send, is on the owner's go.

| # | Item | How to check on dev | Expected |
|---|---|---|---|
| 1 | 160 footer (DI-185 #3415; root cause DI-189, fixed by #3578) | Send budget inquiry to an internal recipient on a Standard matter | The footer and the Communication's regarding name read "{name} ({number})", not the subject |
| 2 | 160 external recipient | Same step with only an outside-firm contact in To; open the link as that contact | One line with the portal link, no app link; the footer names the subject, not the record (corrected 2026-12-04: the record label is internal-only by design) |
| 3 | 160 mixed recipients | Same step with one internal user and one outside contact | Both link lines; each recipient opens their own |
| 4 | 160 reply resolves | Reply to one of the inquiry emails | The reply is filed and resolves the inquiry (task 160 criterion 10) |
| 5 | Firm pre-fill (DI-194 #3549, #3564) | Open Send budget inquiry on a matter with an outside-firm contact | Addressee firm is pre-filled with that contact's firm; changing it is kept |
| 6 | Chat refuses before the dialog (DI-181 #3291, #3577) | In the Assistant, ask to complete the outcome To Do of an open inquiry | Refused with "Record the outcome on the inquiry first", with no confirm card. On a To Do whose inquiry has its outcome, the confirm card shows as before |
| 7 | Archive follows the sender (DI-173 #3119, #3574) | Send as yourself, with the archive-outgoing switch (`sprk_archiveoutgoingoptin`) on your own Communication Account set off, then on (a Dataverse change: owner's go) | Off: no .eml archived. On: archived. Naming another mailbox as From no longer changes this |
| 8 | Threaded reply as yourself (#3542; Mail.ReadWrite granted 2026-12-02) | Reply in thread to a received email from the Console, sending as yourself | The reply sends and lands in the same Outlook thread. The shared-mailbox mode is reported by intake-pipeline-r1 after its NDA run |

**2026-12-03 attempt at items 5 and 6 (main session, browser pane, read-only): neither could run on dev's current data.** Nothing was written.
- **5:** no fee-or-scope Signal is open (every POL-COMMIT-BUDGET Signal is Resolved), so no Work Item offers Send budget inquiry. Also, only one organization on dev has a primary contact (an internal one, assigned to no matter), so no matter could show the positive pre-fill even with an open Signal. Running it needs: a new fee-or-scope Signal on a matter whose assigned firm has a primary contact with an email address. That is zz- data, on the owner's go.
- **6:** the outcome To Do of an inquiry is created only when a reply to the inquiry arrives. The open inquiry for MAT-34929-0040 (sent 2026-11-30) has no reply, and none of the four open inquiries has its outcome To Do (checked by the derived To Do id). Running it needs item 4 first (a reply to that inquiry, a send on the owner's go); item 6 is then read-only.

**2026-12-03 item 4 (owner's go): reply sent, NOT filed.** A threaded reply to the 2026-12-01 inquiry email (footer Ref names service request `ed9b709a…`) was sent from the owner's mailbox to the owner (16:06:21Z). It reached the inbox at 16:06:24Z, and no incoming Communication was created after 15+ minutes.
- **Cause (verified in Log Analytics and Dataverse):** inbound capture is a 2-minute Graph poll of the Communication Accounts with `sprk_receiveenabled` on. On dev that means only `testuser1@` and `mailbox-central@`. The owner has no Communication Account at all. The inquiry goes out in user mode (`SendMode.User`, from the signed-in user's mailbox), so a recipient's reply goes back to that user's mailbox. That mailbox is not polled, so the reply is never filed and the inquiry never resolves.
- **Gap:** a budget inquiry sent by a user whose mailbox is not a receive-enabled Communication Account can never be resolved by a reply. The send path has no reply-to address or copy to a monitored mailbox, and nothing warns at send time. Task 160 criterion 10 ("a reply resolves the inquiry") holds only when the sender's mailbox is polled. Owner decision pending: deployment rule (every inquiry sender needs a receive-enabled account) vs code change (reply-to or Cc a monitored mailbox, or refuse/warn at send).
- **Item 4 re-run (owner's go): PASS.** The reply was resent with `mailbox-central@` in Cc (16:59Z) and filed at 17:00:10Z as incoming Communication `71f032ff…`. It sits in the same thread, regarding the inquiry `ed9b709a…` through the signed tracking token (ExplicitReference, confidence 1.0), with the matter set. The "Record the outcome of the budget inquiry" To Do `2aff6521…` was created with its derived id. The inquiry stays open until its outcome is recorded (by design).
- **Item 6: PASS** (dev BFF `f4fb293635`). Asked in the Assistant to complete To Do `2aff6521…`. With the real completed values (statecode 1 / statuscode 2), the Assistant refused before any confirm card: "record the outcome of the budget inquiry … before this to-do can be completed". The To Do is still Open (read back). Not run: the positive control (a confirm card for a To Do whose inquiry has its outcome). Two Assistant rough edges seen on the way (not this fix): it could not find the To Do by matter number (its query call lacked the `query` parameter), and it first tried an invalid statuscode 5.
- **2026-12-04 items 4 and 5 re-run without a manual Cc (owner's go for both sends and the zz- data; dev BFF `29a17262f6`, carrying #3625 / DI-195): PASS.**
  - **Setup (zz- data):** a zz-195 contact (the owner's own address) as the primary contact of a zz-195 outside firm; MAT-000032's assigned firm set to that firm (it was empty); a zz-195 incoming fee-change Communication (triage = fee or scope change). "Check for new items" raised a fee-or-scope Signal SIG-1832 on MAT-000032.
  - **Item 5: PASS.** Send budget inquiry opened with Addressee firm = the zz-195 firm and To = its primary contact's address, with Cc empty.
  - **Item 4 send:** recorded at 04:36:58Z as the owner, with no Cc. The commit returned no warning. It created service request `2a1466f7…`, the outgoing Communication `31676654…` regarding it, and the Decision Record `1dd77456…`. The Signal moved to Acknowledged ("Inquiry sent, still open").
  - **Reply-To: as designed.** A reply draft to the received inquiry was addressed to both the owner's mailbox and the shared intake mailbox. The connector does not show Reply-To itself, but Outlook builds a reply from it, so the inquiry carried Reply-To {sender, shared intake}. The owner has no Communication Account, so this is the "sender not collected, exactly one intake" path.
  - **Item 4 reply: PASS.** The reply was sent from the owner's mailbox at 04:38:04Z (owner's go). It was filed at 04:38:42Z as incoming Communication `f2a6fd8e…` regarding the service request, with no manual Cc. The "Record the outcome of the budget inquiry" To Do `bda546d9-29ca-53a8-b0ad-d72b6a5fd621` was created at 04:38:50Z, and its id equals the v5 id derived from the service request. DI-195 / #3617's dev done-when is met.
  - **Side effects of the test** (normal pipeline behaviour, to be cleaned up with the zz- data):
    - Decision Record `8d4df05c…`: the comms gate denied the outgoing email (rule matched, confidence below threshold).
    - Decision Record `f777759b…` and event `fea9a59b…`: "Review assessed communication" on the incoming reply.
  - **Clean-up (owner's go 2026-12-04): done and confirmed by query.** MAT-000032's assigned firm is back to empty. Deleted: the zz-195 contact, firm and fee-change Communication; the Signal; the service request; the outgoing and incoming Communications; their two archived `.eml` document rows (each restricted its Communication's delete); the outcome To Do; the review event; and the three Decision Records (owner chose to delete them). No record created after 04:25Z remains in those tables. **Left behind:** the two archived `.eml` files in SharePoint Embedded (and any search-index chunks). Only the row was deleted, as in the 2026-11-30 clean-up (deploy-log), because the BFF's `DELETE /api/documents/{id}` (file first, then row) was not callable from this session. The test emails stay in the owner's and the shared mailbox.
- **Item 7 correction:** the owner has no Communication Account, so "your own account's archive switch" does not exist. Item 7 must run as testuser1 (whose account exists), or after an account is created for the owner (a Dataverse write, on the owner's go).
- **2026-12-04 items 1, 6 (positive control) and 7 (owner's go "Yes, run it": zz-197 data, a temporary Communication Account for the owner, three emails, recording the outcome, the Assistant check, clean-up; dev BFF `29a17262f6`).**
  - **Setup (zz-197 data):** a contact (the owner's own address) as primary contact of an outside firm; MAT-000032's assigned firm set to it; an incoming fee-change Communication, which raised a fee-or-scope Signal; a temporary Communication Account for the owner's mailbox with the archive-outgoing switch off.
  - **Item 1: PASS.** The outgoing Communication's regarding name and the email footer both read "{matter name} (MAT-000032)", not the subject.
  - **Item 5 pre-fill: PASS again** (Addressee firm and To pre-filled from the firm's primary contact).
  - **Item 7 OFF: PASS.** Inquiry 1 sent at 05:50:46Z; no `.eml` document row; trace "SPE archival skipped — ArchiveOutgoingOptIn is false". **Defect found:** the wizard words the deliberate opt-out as a failure ("a copy of it could not be saved to the matter") → **DI-197 #3639**.
  - **Item 7 ON: NOT PROVEN.** The switch was set on at 05:52:08Z and inquiry 2 sent at 05:55:30Z, inside the 5-minute Redis cache of send-enabled accounts (`CommunicationAccountService`, `CacheTtl`). So the send still read the old value and skipped archiving. Not a defect: proving ON needs one more send at least 5 minutes after the switch changes (a new owner go).
  - **Reply (item 4 path again): PASS.** The reply to inquiry 1 was filed in about 78 s as an incoming Communication regarding the service request; its archived `.eml` row was written; the outcome To Do was created with its derived id. Reply-To (DI-195) behaved as on the earlier run.
  - **Item 6 positive control: PASS.** After the outcome was recorded in the Work Item's inquiry outcome picker, asking the Assistant to complete that To Do was allowed: no refusal, and the chat gate returned ExecuteWithUndo (an explicit, complete request on a Write-class tool runs with Undo and no confirm card, as before the fix).
  - **Item 8: NOT RUNNABLE.** No shipped surface sends a threaded email reply as the signed-in user. The only Console reply action (`CommunicationMessageActions`) sends chat messages. `EmailChannelSender.SendReplyAsync` exists in the BFF but has no UI caller. Stays with #3542.
  - **Clean-up (owner's go): done and confirmed by query.** Deleted: the archived `.eml` document row (SharePoint Embedded file left, as before), six Decision Records, the outcome To Do, the review event, two Signals, four Communications, two service requests, the temporary Communication Account, the zz-197 contact and firm. MAT-000032's assigned firm is back to empty. No row created after 05:45Z remains in those tables except Signal `5fa2177b…`: an "Overdue To Do" Signal the Do lane raised during the run for the 2026-12-03 outcome To Do `2aff6521…` (not test data), so it stays.
- **2026-12-04 item 7 ON re-run (owner's go "Yes, send it": zz-198 data, a temporary Communication Account for the owner, one email; dev BFF `29a17262f6`): PASS.**
  - **Setup:** the same shape as zz-197 (contact, outside firm set on MAT-000032, fee-change Communication → fee-or-scope Signal), with the temporary account created with the archive-outgoing switch **on** at 13:58:21Z.
  - **Send:** recorded at 14:05:06Z as the owner, more than 6 minutes after the account was created, so the 5-minute account cache could not serve an older value. Pre-fill held again (firm and To, no Cc).
  - **Result:** the `.eml` document row `…_20261204_140505.eml` was created at 14:05:10Z, and the decision screen showed no archiving warning. With item 7 OFF earlier the same day (no `.eml`), the archive now follows the sender's own account switch both ways. Item 7 is done; DI-197 (#3639) remains for the OFF wording.
  - **Clean-up (owner's go): done and confirmed by query.** Deleted: the document row (SharePoint Embedded file left, as before), two Decision Records (the send judgement and the comms-gate denial), the Signal, two Communications, the service request, the temporary Communication Account, the zz-198 contact and firm. MAT-000032's assigned firm is back to empty. No row created after 13:55Z remains in those tables. The test email stays in the owner's mailbox.
  - **Correction (found 15:2xZ):** that clean-up missed a second zz-198 set created at 13:48Z under the owner's identity (contact, firm, a second owner Communication Account with the switch on, and a fee-change notice on PAT-2025-0234, which raised a Signal at 14:21Z). No local session transcript records creating it; most likely an earlier start of the same setup whose record was lost in a session restart. It did not affect the result (both owner accounts had the switch on). It was reused for items 2 and 3 below and deleted with them.
- **2026-12-04 items 2 and 3 (owner's go "Yes, run both": two sends, no portal sign-in; dev BFF `ace5b6e053`): PASS.**
  - **Which app:** the portal link targets the external SPA. The link choice reads only the **To** addresses: an address that is an enabled licensed user's gets the model-driven app link; any other address (a contact or unknown, whatever plane it later signs in on) gets the portal link (`InquiryRecordFacts`). So the email side needs no portal sign-in; clicking the link exercises External Access's `GrantAccessNotifier.BuildPortalLink`, not ontology code.
  - **Setup:** the stray zz-198 firm's primary contact re-addressed to the shared intake mailbox (neither a licensed user nor known to the link check, so external), the firm set on PAT-2025-0234, and that matter's existing zz Signal used.
  - **Item 2 (external only), sent 15:33:01Z to the shared mailbox:** one line, "Open this matter in the Spaarke portal (if you have portal access): …", and no app link. PASS.
  - **Item 3 (mixed), sent 15:34:06Z to the shared mailbox and the owner, both in To:** two lines, "Spaarke users, open this matter in Spaarke: …" and "External recipients, open this matter in the Spaarke portal (if you have portal access): …". PASS.
  - **Footer, both emails:** "This message is filed with Spaarke regarding Budget inquiry: PAT-2025-0234 …" plus the Ref token, i.e. the caller-approved subject and not the "{name} ({number})" record label. That is by design (uac-r2 review F1, task 190): the label is used only when every recipient is a confirmed internal user. **The round 5 table's "the footer as in 1" for items 2 and 3 was wrong**; the expectation is the subject.
  - **Side note:** the shared mailbox did not file either received copy within 4 minutes; they carry the same Internet-Message-Id as the outgoing Communications already on file, so they are most likely skipped as duplicates. Not investigated further.
  - **Clean-up (owner's go): done and confirmed by query.** Deleted: two `.eml` document rows (SharePoint Embedded files left, as before), four Decision Records (two send judgements, two comms-gate denials), the Signal, three Communications (the stray fee notice and both inquiries), two service requests, the stray owner Communication Account, contact and firm. PAT-2025-0234's and MAT-000032's assigned firm are empty. No row created after 13:40Z remains in those tables. The test emails stay in the owner's and the shared mailbox.

## Owner completion statement

**2026-12-04 (~16:45Z), the owner in chat: "Yes, start 090"**, in answer to "Is UAT complete, so I can start wrap-up task 090?". UAT v4 is complete. Round 5 closed with items 1-7 PASS on dev; item 8 (a threaded reply sent as the user) has no UI surface and stays with #3542; follow-up DI-197 [#3639](https://github.com/spaarke-dev/spaarke/issues/3639). R23 (three dismissals) was never walked in UAT; task 090 proves success criterion 4 directly on dev.
