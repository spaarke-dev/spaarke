# eBilling R1 — owner testing checklist

Updated 2026-12-06 (AI added; dev BFF 4ade5f9186). Each section says when it can be tested. Report anything odd to the `ebilling-r1` session with the record and the time.

## A. Testable on dev now (pane from #2789 / #2793, plus #2913 live 2026-11-18)

In Outlook, open an invoice email, then the Spaarke pane's Invoice tab.

- [x] With no firm linked to the record, the Firm field is a law-firm search. Pick a firm and it is added to the record, then used for the submission. (Passed, owner, 2026-11-18. #2913 removed the old "Check again" and separate add button.)
- [ ] The banner shows the firm's name.
- [ ] "Open in Spaarke" opens the record.
- [ ] Submit a Correction with a note. The new invoice shows the saved note (Correction Note field).

## B. After task 112 deploys 084 to dev (Procedures on a matter, project or work assignment)

Sign in as a **billing administrator** unless a step says otherwise.

**Impact preview (084d-4)**
- [ ] Open a Procedure's wizard (Follow, Pin or Exclude) and go to Impact. It shows "if saved now", with before and after, and how many open invoices are affected.
- [ ] If it times out or fails, Retry works. A count that can't be computed reads "can't be counted", not 0.

**Assign Procedure (084d-5)**
- [ ] The "Assign Procedure" button shows in the Procedures header for a billing admin.
- [ ] As a user who is not a billing admin, the button is not there at all (not greyed out).
- [ ] The list shows Procedures not yet on the record, each with the status it would have here and its version.
- [ ] A Procedure with no version on today's date shows a warning that it will hold invoices.
- [ ] A Procedure that already has an override on this record is greyed out, with the reason.
- [ ] With more than 50 matches, you get a search box instead of a list. Typing part of a name narrows it.
- [ ] Draft-only Procedures, and Procedures for another firm, are not listed. A note says why.
- [ ] Switch the panel's firm. The list changes to that firm's Procedures.
- [ ] Assign one with Follow latest, then one with Pin (it asks for a version and a reason). Impact shows the change. After Confirm, the Procedures list refreshes with it.

**Refusals**
- [ ] Deactivate a Procedure in Dataverse while leaving its Status Active. It disappears from the Assign list.
- [ ] Assigning or pinning that deactivated Procedure, by any route, is refused with a "deactivated" message.
- [ ] Changing one of its rules is refused as "not in force". Excluding one of its rules still works. Removing its assignment still works.
- [ ] A Procedure whose Area is not Billing cannot be assigned.

**Procedure-change banner on the Invoice Review page (113b, needs the dev BFF with #2839)**
- [ ] Open an invoice in review whose firm has a Procedure. With nothing changed since it was checked, no banner shows.
- [ ] Change that firm's Procedures (for example pin a different version), then reopen the invoice. A warning says the procedures have changed and need a re-check. There is no re-check button yet (R2).
- [ ] Decisions and corrections still work while the banner shows.
- [ ] A decided invoice shows no banner.

**Invoices (ISS-021)**
- [ ] On a record that has the deactivated Procedure, submit or re-run an invoice. That Procedure's rules no longer produce findings.

## C. After field-mapping-r1's 045g reaches dev (invoice filing, EB-D-231)

- [ ] In the Create Matter wizard, "Associate To" no longer offers Invoice.
- [ ] Moving an invoice to another matter or project through Spaarke is refused. The message says to return it to the firm and resubmit.
- [ ] Approve, Reject, Return and corrections on an invoice still work as before.

## D. 095e and 095f: ready to test on dev (deployed 2026-11-14 ~15:19Z, BFF 5a9b687a0b)

- [ ] A submission with no firm is refused in every channel (portal, internal wizard, Outlook pane), and nothing is created.
- [ ] A new invoice's name reads "{firm name} - {invoice number}" (or the date when there is no number), whatever the PDF says.
- [ ] Invoices already waiting on "Set firm" can still be given a firm.
- [ ] After Set firm on a held invoice, new findings in the Worklist show the new invoice name.
- [ ] In the Outlook pane, a Correction asks for a note. Without one it is refused. With one, the new invoice shows the note (Correction Note field).

## E. 093 invoice files in the external portal: after uac-r2's dev BFF deploy and spa-r4's SPA deploy

Not yet. #2839 (BFF) and #2840 (SPA) are merged to master. uac-r2 deploys the BFF on your go in its session, then spa-r4 deploys the SPA straight after. Sign in to the external portal as a law-firm user.

- [ ] Open one of your firm's invoices. Its files are listed with name, type, size and date.
- [ ] A file that is still being virus-scanned shows as checking, and opening it says it isn't ready yet. Once the scan is clean it opens.
- [ ] A clean file opens in the browser.
- [ ] An invoice of another firm cannot be opened. It looks the same as an invoice that doesn't exist.
- [ ] Nothing in the portal still calls the old invoice-documents address (no "not found" error in the files section).

## F. Decision notes (095f part 2): after the decision-note columns are applied (open question (c)), then a BFF and an Invoice Review page that carry 095f-2a..2ui

Nothing here is testable until those deploys run. On an In Review invoice in Invoice Review:

- [ ] Approve, Reject and Return each show an optional **Note** box with an n / 2000 counter. A note over 2000 shows a field error, and nothing is cut off silently.
- [ ] Line decisions (accept, reduce, disallow), Correct value and Confirm as read each take a note. **Accept all Clean has no Note box.**
- [ ] Add adjustment and Remove adjustment take a note.
- [ ] On a blocked internal submission, Override and Return take a note.
- [ ] A note with only spaces is treated as no note.
- [ ] After a decision, the note appears on its Decision Record (and the reject/return note appears on the invoice's decision note). The firm does NOT see the note in the SPA.
- [ ] Confirm a value that is already confirmed, with a note: the page says the note was not saved (instead of "Saved").

## G. Finish a stranded decision as operator (ISS-034, iss034a + iss034b): after a BFF and an Invoice Review page that carry them

Not yet deployed. You need a held invoice whose Override (or blocked Return) by person A was recorded but did not finish; sign in as a billing admin B.

- [ ] B sees **Finish as operator** on the hold banner, naming A's pending Override or Return. A non-admin, and A themself, do not see it.
- [ ] Finishing needs a reason (note optional). Afterwards the invoice is released (or returned) exactly as A recorded it, and the Decision Records show A's decision plus B's "finish" step.
- [ ] If the page says the decision was saved in part, the form stays open with that message; repeating it finishes the close.

## H. Submit a corrected invoice from Invoice Review (095f-2e2a server + 095f-2e2b client): after a BFF and the Create Invoice wizard / Invoice Review pages that carry them

Not yet built end to end (2e2b in progress).

- [ ] On an In Review invoice, **Submit corrected invoice** opens the Create Invoice wizard with the firm invoice number filled in and the record locked.
- [ ] The wizard asks for a note; without one it refuses.
- [ ] After upload, the new invoice gets the next tracking number (`number.2`), shows the note, and the old invoice becomes Superseded.
- [ ] A double click on submit sends one correction only.

## I. Correction rows are writer-only on dev (iss028, applied 2026-11-17)

- [ ] As an ordinary user (Spaarke Core User), open an invoice that has a correction. Try to delete it from the model-driven app. **Expect** a refusal (no privilege on the correction rows). End invoices by status instead.
- [ ] As the same user, open an invoice-correction row directly (Advanced Find or the table view). **Expect** read-only: no Save, Delete, Assign or Share.
- [ ] In Invoice Review, correct a line value and confirm a line. **Expect** both to save, with the correction rows written as usual (the app writes them, not the user).

## J. Finish a decision that did not finish (iss032): after a BFF and an Invoice Review page that carry it

These states are hard to cause by hand; they need a fault during a decision. If you see one in normal use, test it then:
- [ ] An invoice showing Rejected, Returned or Approved with the "This decision did not finish" banner: **Finish decision…** opens a form. Before the decision was recorded, it asks for the reason again and says why. After it was recorded, the reason is shown locked. Submitting finishes the decision, and the page then shows "View decision".
- [ ] A decided invoice with no banner shows only "View decision" (nothing changed for complete decisions).

## K. "Finished by" on the History tab (iss034d): after a BFF and an Invoice Review page that carry it

- [ ] A blocked Override or Return that one person recorded and an operator finished (section G): its History entry shows **Finished by {operator}** under the decision.
- [ ] A blocked decision its own decider finished, and any decision made before iss034c, shows no "Finished by" line.

## L. Rule set "Visible to Firms" is set only by Spaarke (ISS-040): applied to dev 2026-11-17, ready to test

- [ ] As an internal user, open a rule set in the model-driven app. The "Visible to Firms" value still shows on the form and in the view.
- [ ] Try to change "Visible to Firms" directly on the form. **Expect** it to be read-only (only Spaarke changes it).
- [ ] Create a rule set in the model-driven app. **Expect** the save to succeed with "Visible to Firms" = No.
- [ ] In Rule Review, switch a rule set's visibility on and off. **Expect** it to work as before.

## M. Notifications (task 132): ready to test on dev (BFF 5ae2804884 live ~02:01Z 2026-11-19; firm notice Action seeded ~02:05Z)

Firm emails come from the shared mailbox. Reject and Return emails go only when the reviewer confirms a notice. The step that does that is built (132ui) but is not on dev until task 112 deploys the Invoice Review page (see M2).
- [ ] Submit an invoice that the checks reject. The submitter (and the firm's billing contact, if they can open that matter) gets one email with the findings table in the body.
- [ ] Approve an invoice with an adjustment. The same two people get one email; approving with no adjustment sends none.
- [ ] A billing contact who has no access to a secure matter gets no email for that matter's invoice.
- [ ] In the external portal, the bell shows an item (with the invoice name) for your own Rejected / Returned / adjusted invoices only; another firm member who neither submitted nor is the billing contact sees none.
- [ ] Approvers get one in-app notification "Invoice ready for your review" per invoice; non-approvers get none.
- [ ] With eBilling switched off, the portal bell shows no billing items.
- [ ] The "notice text" field is locked (applied to dev 2026-11-17, ready to test now). As a non-admin user, the submission form shows the field masked (\*\*\*\*\*) and you can't edit it. It disappears from the form once the SpaarkeMaster release with task 132's form change is imported.

### M2. Notice to the firm on Reject / Return (task 132ui): after task 112 deploys the Invoice Review page to dev (owner 2026-11-23: wait for 112; the page has never been on dev)

On an In Review invoice, choose Decide → Reject or Return to firm, give a reason, then Next:
- [ ] A **Notify firm** step shows the drafted subject and message, and says whether the AI wrote it or the standard wording was used. Approve never shows this step.
- [ ] Edit the message and finish. The firm's email carries your edited text plus the findings table, which Spaarke adds.
- [ ] Type a figure or an amount into the message (for example "$500" or "two lines"). Finishing is refused with a message under the notice, and nothing is decided. Remove it and finish again.
- [ ] Turn "Send this notice to the firm" off, or Skip the step. The Confirm step says the firm gets no email, and none is sent. The decision is still recorded.
- [ ] Switch between Reject and Return. Each keeps its own draft and edits.
- [ ] "Restore draft" puts back the drafted text.
- [ ] (ISS-041) A stranded Reject or Return finished after a page reload: if a "Finish decision…" banner shows on an invoice (a Reject or Return that stopped part way), reload the page and use the banner. The finish form offers the same Notify fields, and the firm's email carries the notice you confirm there. Turning sending off sends none. Hard to set up by hand; skip it if no banner appears.

## N. Billing Guidelines in the external portal (task 135): the dev BFF carries it (5ae2804884); test after spa-r4 deploys the external SPA

Dev has no rule sets yet, so this needs a published Billing rule set first.
- [ ] As a firm user, open the Billing Guidelines card. It lists the published billing rules in force for your firm(s), with rule set name, version, section and quoted clause text; never a document link.
- [ ] A user linked to several firms sees all of them, and the firm filter narrows the list (EB-D-260).
- [ ] A rule set with "Visible to Firms" off does not appear at all; neither does an Internal Standard Procedure's rule set.
- [ ] With eBilling switched off, the card stays and shows "Billing guidelines aren't available." (no error styling, no Retry).

## O. The firm's invoice outcome (tasks 130g and 134): after the dev BFF and external SPA carry both (deploy task 136)

Both are merged into the work branch. Sign in to the external portal as a law-firm user and open one of your firm's invoices; the record shows an **Outcome** section.
- [ ] An Approved invoice with adjustments lists each reduced, disallowed or added item with its reason or the quoted guideline, and the billed and approved totals.
- [ ] An In Review invoice says "Under review", lists only items already decided or added, and shows no approved total.
- [ ] A Rejected or Returned invoice lists its findings, each with its reason code, and shows no approved amount, per line or in total.
- [ ] **Print** opens the browser print dialog with only the report on the page (no portal chrome, nothing cut off), from the record and from the submit result screen.
- [ ] After you submit an invoice, the result screen shows the same report.
- [ ] With eBilling switched off, the Outcome section is not shown.
- [ ] Open one of your firm's invoices that a reviewer Rejected or Returned **with** a notice (M2). The page shows the message the reviewer sent, as plain text, without the subject and without the internal reason or note.
- [ ] An invoice rejected or returned **without** a notice (send off or Skip), an invoice the checks rejected automatically, and an In Review or Approved invoice show no message line.

## P. Legacy extraction removed (task 050b): after the next dev BFF deploy that carries it

Merged into the work branch 2026-11-22 (18b02cbdcf). Nothing visible changes; this is a regression check.
- [ ] Submit an invoice from the Create Invoice wizard: it is read and coded as before (In Review, lines filled).
- [ ] In Invoice Review, **Confirm** an invoice document from the review queue: it still creates the invoice through the submission (as 050a).
- [ ] The BFF starts with no warnings about `Finance:InvoiceExtractionPlaybookId` or `Finance:ExtractionDeploymentName` (both keys are gone).
- DONE 2026-11-30 (no test needed): the old **FinanceExtraction** (PB-013) playbook was removed from dev, ACME and the package new customer environments get (DEF-075 #3368).

## Q. A firm submits through the external portal (task 053): PASSED 2026-11-24 (053 closed)
This closes task 053. After it, task 079 has no open dependency. The dev BFF and the external portal both run master (the portal was deployed 2026-11-23).
- 2026-11-24, first run: **Failed** on matter MAT-000113. The cause is that matter's dev setup, not the invoice: MAT-000113 and MAT-000065 cannot take invoices on dev. Re-run on another of the firm's matters, e.g. PAT-792345. In the form, type the invoice number as `2026024892` (the portal stores exactly what is typed in Invoice number and PO number) and leave PO number blank.
- 2026-11-24 ~16:10Z: the dev setup that blocked MAT-000113 was fixed (owner-approved, done by uac-r2), so MAT-000113 can take invoices again; PAT-792345 is still fine. Use a matter, project or work assignment that already exists; one newly created with no parent may still hit the same block (#3047).
- 2026-11-24 ~22:05Z, second run: **Passed** on MAT-000113. The invoice was accepted with tracking number INV-123.1.1, and in Spaarke it is In Review with 42 lines (1 Flagged) and an approval portion (checked read-only). Found: the lines carry no resolved UTBMS code in their code columns; ISS-051 #3080 is filed. The Invoice Review page was blank on dev because it had not been deployed; it was deployed ahead of task 112 at 22:48Z (section S).
- [x] Sign in to the external portal as a firm user who has access to a matter. Submit the sample `Accepted-sample-B-0050-INV-2026024892.pdf` (sent in the session; evaluation-set B-0050, invoice 2026024892) on that matter. The portal shows **Processing**, then **Accepted**, with a tracking number such as `INV-123.1`.
- [x] In Spaarke, that invoice is **In Review** on the matter. Its lines are filled in with codes, and it has an approval portion.
- Moved to task 079 (2026-11-24): the **Rejected** check. Dev has no published Reject rule yet; 079 step 10 publishes the first rules. Once it does, you submit `Rejected-sample-B-0082-INV-2025-34586-dated-2025-04-01.pdf` (sent in the session), which breaks a 180-day invoice-age rule, and the portal should show **Rejected**.
- [ ] The portal's submission screens look right in dark mode too.
- [ ] After the next portal deploy from master (iss048): the result screen's title follows the outcome ("Invoice accepted", "Invoice rejected", "Invoice not processed"). A failure caused by the record's setup no longer says "Submit it again".

## R. Office add-in no longer files to an invoice (task 096): live on dev since 2026-11-24 (BFF 996928732e)
- [ ] In the Outlook add-in, open Save and search for an invoice. It appears in the search results, but it cannot be chosen as the place to save the email.
- [ ] Saving an email to a matter or a project still works, and so does quick-create of a matter or a project.

## S. Invoice Review page on dev (deployed ahead of task 112, 2026-11-24 22:48Z)
Deployed with the owner's go: web resource `sprk_invoicereviewpage` built from master fa96792811 (sha256 08b373e0…ae43ee, read back from dev). Dev's BFF is 20129e985c, so the ISS-050 lock renewal (#3073) is not live yet; the ISS-041 Finish-step change is in the page. The web resource is in the Default solution only; task 112 adds it to SpaarkeMaster (AddSolutionComponent, type 61) so the next export carries it.
- [ ] In the Console, open the review worklist and open the invoice "Morrison Foerster LLP - INV-123.1" (MAT-000113). The dialog is no longer blank: the lines grid shows 42 lines (38 Fee, 4 Expense), one Flagged, with the PDF on the right.
- [ ] Click the Flagged line: the pane shows the finding (rule, severity) and the line's values on the PDF.
- [ ] The resolved UTBMS codes show on the lines (the page reads them from the coding result; ISS-051 is about other readers, not this page).
- [ ] Dark mode: the page follows it and the PDF page stays light.
- Optional, changes data (only if you want to try it): decide one line (Accept or Reduce with a reason), then Approve. Approve needs you to be an eligible approver on MAT-000113.

## T. Resolved codes on invoice lines (ISS-051): the dev BFF carries iss051 since 2026-11-25 15:58:53Z (a1b7db1def); the backfill waits for your typed OK
Once a dev BFF with iss051 is live, new and corrected lines carry the resolved UTBMS code in their task / activity / expense code fields. Existing lines need a one-off backfill, which is a live dev write that needs your typed OK. Run it only after that BFF is live, because today's dev BFF does not update the fields when a reviewer corrects a code. Report run on 2026-11-24: 80 lines on open (In Review) invoices, 139 fields to set; lines of Sent to AP and Superseded invoices are skipped so they keep matching what AP received.
- [ ] Owner OK, then `-Apply` and the re-index sweep the script prints.
- [ ] Open INV-123.1's lines in Spaarke: the Task / Activity / Expense code columns show codes.
- [ ] After the next AP export of a coded invoice, the export file carries the resolved code, not the firm's own text.

## U. Links on the portal's "Invoice received" screen (ISS-052): dev BFF done (a1b7db1def, 2026-11-25 15:58:53Z); test after spa-r4 deploys the external portal from master
- [ ] Submit an invoice in the portal. When it is Accepted, the result screen shows **Open invoice** and **Open matter** (or project / work assignment). Each opens that record.
- [ ] Open the resume link (`/invoices/submit?submissionId=…`) of the same submission: the same two links show.
- [ ] From a matter's record view, use **Submit invoice**; on the result, **Open invoice** opens the invoice over the matter, and closing it returns you to the matter with focus on the Submit invoice button. **Open matter** just closes back to the matter.
- [ ] A Rejected submission shows no **Open invoice**, and its red bar says "The invoice was rejected." with no code like `invoice.read.unreadable` (the report below still lists rule findings with their descriptions).

## V. Task 079 on dev: Billing tab, Rule Review page (2026-11-25, by script; owner plan A)
Live on dev since ~02:20Z. The billing-rule-draft Action and Binding, the Billing-tab firm fields, the Rule Review page (`sprk_rulereviewpage`, built from master 2146b8fdaf) and its menu entry. There is no command on the rule-set form yet (DEF-069, #3112): open Rule Review from the menu.
- [ ] Open a matter's main form: the **Billing** tab has a "Billing firm" section with **Billing firm** and **Billing responsible**. Do the same on a project, and on a work assignment, which now has a Billing tab of its own.
- [ ] The forms still load as before: no script error, and the header and other tabs are unchanged.
- [ ] In the Spaarke Administration app, the eBilling group lists **Rule Review** after Rule Sets. It opens the page, which lists rule sets, in light and dark mode.
- [ ] Signed-in route checks (079 step 9, second half). I need a token for each user, so I do these with you:
  - As a billing admin, the WP3 reads answer 2xx.
  - As a non-admin, a write answers 403.
  - As a flagged-external test user, `/review` answers 403, and `/invoice-submissions/{id}` answers the same 404 for a real id and a made-up id.
  - The four retired `/documents` routes answer 404.
- [ ] 079 step 12: 077's UI tests against dev, including dark mode. This runs after the step 10 data exists.

## W. Invoice Review review points 2-4 (#3130, merged 2026-11-25 at 6e04bc024e): READY, all three checks (page live 14:19:37Z, dev BFF a1b7db1def live 15:58:53Z)
uac-r2 deployed `sprk_invoicereviewpage` from a fresh worktree at 6e04bc024e: 2,002,832 B, sha256 fc4b9ec2…231095, read back identical (it replaced the 2026-11-24 build, 08b373e0…43ee). The first two checks can run now; the descriptions check waits for the dev BFF.
- **2026-11-25 22:20Z: all three W checks can run now, the descriptions check included.** The batch 4 deploy (dev BFF and page from aa933c09e6, which contains 6e04bc024e) replaced the builds above and passed uac-r2's 30-minute gate; the only 5xx was the known catalog 503.
Your review points: (2) UTBMS code without its description, (3) the highlight covering two invoice lines, (4) By rule showing nothing. Point 1 (no `<` `>` to the next invoice) is filed as DEF-070, #3124.
- [ ] Open INV-123.1 (MAT-000113) and click a line that shares its timekeeper and rate with the line above or below it: the yellow row box covers only that line on the PDF, not its neighbour. Click a value (Hours, Amount): the value box sits inside the row box.
- [ ] Switch to **By rule**. Rule findings show first (if any). Then the heading "Other checks (not billing rules)" lists groups such as "UTBMS code differs from the firm's", "Codes not checked by the AI" or "Timekeeper not on the firm's roster", each with a line count. Clicking **Line n** selects that line in the grid. An invoice with nothing flagged shows "No rule findings or other checks on these lines."
- [ ] UTBMS descriptions (point 2): the dev BFF carries #3130 since 2026-11-25 15:58:53Z (a1b7db1def, uac-r2). Reload the page; the pane shows the code with its description from the matter's code set (for example "L190 · …"), and a line whose code differs from the firm's shows a "Firm billed" line with the firm's code and its description.

## X. Batch 4 on dev (#3155): READY since 2026-11-25 21:50Z (dev BFF aa933c09e6 live 21:49:11Z; Invoice Review page from the same SHA 21:50:21Z, uac-r2's deploy)
- **30-minute gate PASSED** (uac-r2, checked 22:20Z): the only 5xx was the known catalog 503.
- [ ] **SKIP for now.** The Billing firm field that sets a missing firm (095d-3) is built on work (9ad5c99e02) but not deployed, and dev has no invoice without a firm. The page's behaviour is covered by jest. Original check: **Firm gate opens without a reload (ISS-014):** open an In Review invoice whose firm is not set in Invoice Review (the lines grid, By-rule suggestions, corrections and Add line are disabled and the firm-needed message shows). In another tab (or the Office add-in) set the firm. Expected: within about the Pending-line poll interval the review page enables itself on its own; no reload, no click.
- [ ] **Too-large file refused (DEF-052), only if convenient:** submit an invoice from email (Office add-in) marking an attachment bigger than the per-file limit (eBilling settings, default MB). Expected: a clear "Each marked file may be at most N MB. Nothing was submitted or saved." message; no invoice, no saved email. A portal upload over the limit was already refused before this change.
- Nothing else in batch 4 is visible: ISS-053 is a build check, DEF-063 is a deploy-script fix.

## Y. Batch 5 on dev (#3174): READY since 2026-11-26 01:59Z (dev BFF 1e64e94168 live 01:56:50Z; Invoice Review page from the same SHA 01:59:31Z, uac-r2's deploy; 30-minute gate PASSED 02:27Z, 146 requests, 0 5xx)
- [ ] **A decision can't be left while it saves (ISS-016):** in Invoice Review, open an invoice decision (Approve, Reject or Return) and press Finish. While it saves, the ‹ › step buttons, ×, Escape, clicking outside and Cancel do nothing, and the extra buttons at the bottom left are greyed. When it finishes, the wizard closes or shows the result as before.
- [ ] **Pages still open after the shared-code move (#2965), only if convenient:** AP Export, Invoice Files and the Rule Review page still open and load normally. Those three pages were not redeployed this time, so this check waits for our next page deploy.
- Nothing else in batch 5 is visible: DEF-046 is a deploy-script fix, DEF-064 is a build check.

## Z. Billing firm field in Invoice Review (#3211, merged 2026-11-26 04:37:54Z at 1459a14916): READY since 2026-11-26 12:15:10Z (page from 1459a14916, uac-r2's deploy; dev BFF unchanged 1e64e94168)

Deployed by uac-r2 on your go in its session: `sprk_invoicereviewpage` live 12:15:10Z, sha256 e124c6d2…1306 (read-back equals the build). Rollback 49a8243a…9502.

- [ ] **Set the firm from the header (095d-3):** open an invoice that has no firm. The header's firm value is a dropdown listing the firms linked to its matter; the note under the lines says to set the firm in the header. Pick a firm and save: the field shows the firm, and once the rules re-run finishes the lines, By-rule suggestions, corrections and Add line unlock without a reload. Needs a dev invoice with no firm; dev had none on 2026-11-26, so skip this if there still is none.
- [ ] **Read-only otherwise:** on an invoice that already has a firm, or as a user who can't edit the invoice, the firm is plain text, not a dropdown.
- [ ] **Pages still open after the shared-code move (#2965), only if convenient:** carried over from Y; AP Export, Invoice Files and Rule Review are not in this deploy either.

## AA. Invoice Review in the Console's own modal, with browse (task 195): READY on dev

Merged to master 2026-11-27 21:28Z (#3274, merge commit c55b9812d8). Both parts are on dev from that commit: the Console (`sprk_spaarkeai`, the modal and browse) since 21:33Z, deployed automatically by the Deploy SpaarkeAi workflow on the master push; the Invoice Review page (`sprk_invoicereviewpage`, the compact cards and the unsaved-work answer) since 21:44Z, deployed by uac-r2 on your go, read-back hash equal to the build. Hard-refresh (Ctrl+F5) before testing.

- [ ] **Opens in the Console, not the platform dialog:** in the Console, open a billing item in the Worklist. Invoice Review opens in Spaarke's own modal: the title bar says "Invoice Review" in the Console's style (dark when the Console is dark), not the grey Dataverse dialog bar.
- [ ] **Dark mode with no stored choice:** with the Console in dark mode and no theme picked in Spaarke's own theme menu, the page inside the modal is dark too.
- [ ] **"N of M" browse:** the header shows "1 of 5" style counts over the billing items of the lane you clicked in (with its count filter, if one is on), one entry per invoice. Next and previous move to the neighbouring invoice. At the first invoice previous is greyed; at the last, next is. A lane with one invoice shows "1 of 1" with both greyed.
- [ ] **Unsaved work is not lost:** type in a note box (don't save), then press next: you are asked "Discard what you haven't saved?". Cancel keeps you on the invoice with the text; Discard moves on. The same question comes with an open decision wizard, a firm chosen but not set, or a save still running. With nothing unsaved, next moves at once with no question. Opening "View decision" on a decided invoice is not unsaved work.
- [ ] **Back button:** after a few next presses, the browser Back button does not change the invoice inside the modal while the count stays put.
- [ ] **Keyboard at the ends:** using Tab and Enter on next until the last invoice, focus stays on a header button (previous, or close) instead of jumping out of the dialog.
- [ ] **Closing refreshes the lanes:** close the modal with ×; the Worklist lanes reload (an invoice you decided moves or drops out).
- [ ] **Nothing stuck after closing:** after closing, the Console responds to clicks and keys as normal (nothing stays greyed or unreachable). Open a different billing item next: the modal opens fresh on that one ("3 of 3", say), not on the one you closed.
- [ ] **Count cards on one row:** at 1280 px wide or more, the five cards (All lines, Processing, To decide, Clean, Decided) sit on one row as shorter cards; count, label and the "done today" line stay readable.
- [ ] **Navigator still there:** the Navigator side pane still registers on the page inside the modal, as it did in the old dialog.

When AA passes, DEF-070 (#3124, next/previous in Invoice Review) closes.

## AB. Create Invoice and Rule Review fixes (#3339 + #3345, master 486146eb53): ALL on dev, ready to check

**Live on dev 2026-11-28:** the Console (auto-deploy run 46198671270, from 486146eb53); the pages `sprk_createinvoicewizard` and `sprk_rulereviewpage` and the web resource `sprk_/scripts/apexport_ribbon.js` (uac-r2, 23:11Z, read back by hash); the Rule Set ribbon import (the "Rule Review" command, ~23:14Z, verified in the ribbon). Nothing here has been opened in a browser yet.

- [ ] **Invoice locked to the record (ISS-057, #3334):** on a matter, Billing tab > "+ New Invoice". The wizard opens on the file upload: there is no "Choose the record" step and no way to pick another record. Same from a project and a work assignment.
- [ ] **Create Invoice in the Console (DEF-071, #3335):** in the Console, open Quick Start. A "Create Invoice" card is there. It opens the wizard in the Console's own modal (Console-styled title bar, not the white Dataverse dialog). The Record step has "Choose a record": it opens the Dataverse lookup over matters, projects and work assignments; the one you pick shows as "Selected: name · kind" and Next becomes available. Cancelling the lookup keeps what was selected. The list below still works too.
- [ ] **Keyboard at the ends of any browse modal (ISS-055, #3262):** in any modal with ‹ › (Invoice Review, record browse in the portal, wizard browse), press Enter on › until the last record: focus moves to ‹ instead of leaving the dialog; the same at the first record with ‹. If both arrows are off, focus is on Close.
- [ ] **Rule Review from a rule set (DEF-069, #3112):** open a rule set record. The command bar has "Rule Review"; it is not there on a new, unsaved rule set. It opens the Rule Review page in a dialog straight on that rule set (not the list). Back in the page shows the list. Closing the dialog refreshes the rule set form. A user without the billing administrator right sees the page's read-only notice.
- [ ] **Keyboard after a refused or partial save (ISS-058, #3343; merged in #3345):** in any form modal that stays open after a failed Save (for example Invoice Review > Override… on a held invoice when the service answers an error), press Enter on the Save / Override button. After the error appears, keyboard focus is back on that button (Tab moves inside the form), not on the page behind it. The same for a confirm modal that stays open after an error.

## AC. Add a law firm inside Create Invoice (DEF-072, #3336): merged to master 2026-11-29 (PR #3348, e14c0dab84). ALL LIVE on dev, ready to check: Console (run 46207638756) and the form launch (`sprk_createinvoicewizard` deployed by uac-r2 from e14c0dab84, published 2026-11-29 01:40Z)

Hard-refresh (Ctrl+F5) first. Uses ebilling 095g's two routes on the dev BFF (the same ones the Outlook add-in's "Add a firm" uses); 5fb5cfb389 carries them.

**Changed by #3369 (2026-11-29, in the Console since run 46297897446; the form launch gets it with uac-r2's next `sprk_createinvoicewizard` deploy):** "Add a law firm…" now opens the Dataverse side-pane lookup over law firms (active rows of the Law Firm type, no recent-records list) instead of the search list, and the Record step is the lookup only. The dev server 5d7286a9bb (live 2026-11-30 03:5xZ) also sets the record's **Billing firm** to the added firm when it has none. So in the checks below, read "a search over law firms" as the side-pane lookup, and add: after the add, the matter's Billing firm shows the firm if it was empty, and is unchanged if it already had one.

- [ ] **No firm is said before the upload:** use a matter that has no law firm assigned. In Create Invoice (from the matter, or in the Console after choosing the matter), the File step shows "No law firm is assigned to this record…" with "Add a law firm…", and no upload. A matter that has a firm shows the upload as before, with no such message.
- [ ] **The access statement comes first:** press "Add a law firm…". A search over law firms opens (typing filters it; long lists load more as you scroll). Choose a firm: before anything is sent, it says "Adding <firm> to <matter> will give the firm's people access to this record, the same as assigning it on the record. This happens now and stays even if you don't finish the invoice." "Add firm" is off until a firm is chosen. Cancel closes the search and changes nothing.
- [ ] **The add, then the invoice:** press "Add firm". Spaarke's own sentence about access appears (for example "<firm>'s people will get access to this record."), the upload appears, and the invoice submits as usual. On the matter, the firm is now assigned (the same as assigning it on the record).
- [ ] **A refusal stays on the step:** try a Restricted or secure matter (or a firm you cannot use). The search shows the reason and the upload does not appear. Nothing is added.
- [ ] **Back during the add:** choose a firm, press "Add firm" and at once press Back, then Next. The step shows Spaarke's sentence about access and the upload (the add counted); it never offers "Add a law firm…" again for that matter.

## AD. Invoice Review layout (DEF-074, #3367): READY. Merged 2026-11-30 (PR #3394, 8945615fc6); Console deployed from it; page `sprk_invoicereviewpage` deployed by uac-r2 at 14:25Z (read back by hash). The wizard page `sprk_createinvoicewizard` went out with it, so AC's #3369 changes are on the form launch too.

Checked by Claude 2026-11-30 ~15:40Z (page view only, light, 1440×900, invoice INV-12345, no command pressed):
- The command bar is on top, in the stated order. "Decide invoice…" is first and plain. With nothing ticked, the five commands fit on one row.
- The record header, count cards and PDF pane are in place.
- The indicator column shows one mark per line with a count, and its hover text names every mark.
- The column menus are there.

**Found and fixed, now LIVE (PR #3413, 9bf61cb93d; page deployed by uac-r2 at 17:17Z):** every column was the same 76 px wide, so the tick box was as wide as Narrative and most headers were cut off ("St…", "Ti…"). Each column now has its own width: checked by Claude on dev at 17:2xZ (tick 32 px, Indicators 52, Status 96, Date 88, Timekeeper 100, Narrative 120, Hours 64, Amount 88, Findings 72, Approved 88). At 1440 wide the lines panel is narrower than the ideal widths, so Timekeeper and Amount headers still shorten and Approved needs a sideways scroll; drag the splitter to widen the lines panel. **Caching:** a normal reload kept showing the old equal columns, because the app cached the old page. If you still see equal columns, clear the browser cache for the site (or use a private window). The sign-in problem from earlier is gone.

Also seen (data, not this layout): on this invoice nearly every line is marked low confidence on almost every field, and its timekeepers are "not on the firm's roster". That matches the provisional confidence weights (D-69, to be validated in 161/162) and a firm with no roster.

Still yours: dark mode, the Console modal, ticking lines, sort and filter in use, and the keyboard check (it saves, so Claude did not do it).

Hard-refresh (Ctrl+F5) first. Check both in the Console's Invoice Review modal and on the Invoice Review page, in light and dark.

- [ ] **Reads like a form:** top to bottom: the command bar, the record header (firm and invoice number with the status badge and tracking number on the left; Matter or Project, Period and Invoice date on the right), any banners, the totals, then the lines. There is no footer bar at the bottom any more.
- [ ] **Commands:** "Decide invoice…" (or "View decision") is first and plain, not blue. Then Accept all clean lines (n), Correct an invoice value…, Add line…, Submit corrected invoice…. Tick lines: Accept selected (n)…, Disallow selected (n)… and Clear selection appear. While something saves, the commands grey out (they do not vanish) and "Saving…" shows at the end of the bar. A command you are not allowed to use is not shown at all.
- [ ] **Width:** with lines ticked the bar holds 7 buttons. In the modal, does it fit, or wrap onto a second row in a way you can live with? (If not, the less-used commands move into a "More" menu.)
- [ ] **One indicator column:** right after the tick box, one small icon per line: low confidence, timekeeper not on the roster, AI observation, or added by you (no more "Added" text in Status). Several marks show the top one with a count. Hover names all of them. Clicking it selects the line (for low confidence, the PDF boxes the value).
- [ ] **Sort and filter:** column headers have a menu (A→Z, Z→A, filter). Filter Indicators to "Added by reviewer", Timekeeper by a name, Date by a range. "Show all" clears them. The count cards still filter by status and combine with the column filters.
- [ ] **Keyboard:** Tab to "Accept all clean lines" and press Enter. While it saves, focus stays on the button (it does not jump to the top of the page).

## AE. Close the invoice wizard while it processes (ISS-062, #3366): ALL LIVE. Merged 2026-11-30 (PR #3408, 65c8f8c2bd); the Console deployed from it; the form launch (`sprk_createinvoicewizard`) deployed by uac-r2 from 9bf61cb93d at 17:17Z.

Measured first: about 72 s from Submit to the result for a 42-line invoice; the bell notification already fires when it ends.

**Tested by Claude 2026-11-30 in the Console (your Chrome, dark mode), with your OK:** synthetic invoice B-0033 on LITG-153116, firm invoice number INV-2025-79967. Submitted at 17:16:29Z. The result screen showed Processing, the new note and **Close**, and Close shut the wizard at once. The invoice (INV-2025-79967.1, Morrison Foerster LLP) was accepted and In Review at 17:17:01Z, 32 s after submit. The bell pane then listed "Invoice INV-2025-79967 accepted" (Open invoice) and "Invoice ready for your review" (Open). The bell's badge still said "1 new" until the pane was opened. The test invoice stays on dev; reject or return it in Invoice Review if you want it out of the worklist.

- [x] **Close while processing:** Processing, the caption "You can close this now…" and **Close**; Close shuts the wizard at once (Claude, Console).
- [x] **The notification:** "Invoice INV-2025-79967 accepted" in the bell 32 s after submit (Claude). Not checked: where its "Open invoice" link goes.
- [x] **From the Console too:** the Console has the bell and the notification arrived (Claude).
- [ ] **From the record form:** the same from a matter's Create Invoice (the form launch page, live since 17:17Z). Owner 2026-11-30: submit works from the form; the Close-while-processing caption and button not yet confirmed there.
- [ ] **Staying works as before:** submit another and wait. When the result arrives, the caption goes and the button reads **Done**.
- [ ] **Portal unchanged:** in the firm portal, the submit page still says "You can leave this page. The result will be here when you come back." with **Done**.

## AF. Invoice Review right pane: hide, thin scrollbars, up/down divider (owner request 2026-11-30): ALL LIVE, ready to check. Merged #3454 (master fa7ece12a7). Console deployed from 2aa4d01cc4 (later 9340a84008). Page `sprk_invoicereviewpage` deployed by uac-r2 from master 2aa4d01cc4 at 01:37Z (read back by hash). A cached old page: reopen the tab or add a cache-busting reload.

> **2026-12-01:** the theme session's deploys (04:10Z and 05:07Z) overwrote both pages with builds that did not include this work. uac-r2 redeployed both at 10:33Z from 9689a36915 (the theme tree plus master 569cfe88f8; contains #3454, #3460 and #3461; served review page sha d52608ad…f035, wizard sha 1d08b9b0…be30). **Claude checked AF and AG in the browser pane at about 10:45Z (items ticked below). Nothing was saved.** Note: the app kept serving the old cached page until the web resource was loaded fresh, so if you still see no hide icon, sign out and back in or wait for the cache to refresh.


- [x] **Hide:** a "Hide row details" icon at the right end of the right pane's tab row. Click it: the grid takes the full width and a "Show row details" icon appears at the right end of the grid's toolbar. Show brings the pane back. The choice is remembered on the next invoice. *(Claude 2026-12-01: pass. Hidden on INV-0112-1 stayed hidden on INV-2025-79967; Show moves focus to Hide.)*
- [x] **Nothing lost:** choose Disallow on a line, type a reason, hide the pane, show it again: the reason is still there. *(Claude 2026-12-01: pass. Disallow and the typed reason were both still there; not saved.)*
- [x] **Up/down divider:** between the row details and the PDF there is a thin bar. Drag it up and down; the row details keep at least about 120 px and the PDF at least 160 px. With the bar focused, Up/Down arrows move it, Enter or a double-click puts it back to half. The position is remembered. *(Claude 2026-12-01: pass. Drag 50→73%; Up 73→68, Down +5; End stops with the PDF at 160 px, Home with the row details at 120 px; Enter and double-click reset to 50; the position is stored.)*
- [x] **Scrollbars (light mode only; dark not checked):** the row details, the other pane tabs and the PDF now use the same thin grey scrollbar as the grid (light and dark). Owner 2026-11-30: keep the ADR-051 rule and the thin scrollbar (path C); "hidden until hover" is liked as a possible later rule change, not built. *(Since then the owner made hide-until-hover solution-wide: #3461, merged at 569cfe88f8 and in this build. Claude 2026-12-01: the row details and the PDF are both thin; the thumb is hidden until the pointer is over the pane.)*

## AG. Create Invoice firm step wording and firm list (owner 2026-11-30): ALL LIVE, ready to check. Merged #3460 (master fa7ece12a7). Console deployed from 2aa4d01cc4; form launch `sprk_createinvoicewizard` deployed by uac-r2 from master 2aa4d01cc4 at 01:37Z (read back by hash).


- [x] **Wording:** on a matter with two or more law firms, Create Invoice's Firm step says "This record has more than one law firm. Pick the one that issued this invoice." It no longer says "Your account belongs to more than one firm". *(Claude 2026-12-01: pass on MAT-000113 → Billing → Invoices → New Invoice; cancelled, nothing submitted.)*
- [x] **Firm list:** a list of two firms shows no scrollbar. *(Claude 2026-12-01: pass for two firms; a long list not tried, as there is no such record.)* A long list scrolls down only, with the thin grey scrollbar.
- [ ] **Portal unchanged in words:** the firm portal's submit page still says "Your account belongs to more than one firm…" (its firm list gets the same thin scrollbar).

## AH. Portal invoice submit: record list and "can submit" flag (#3632 + #3630, master 608b7b7cb9): READY on dev: the BFF has carried both since ace5b6e053 (now 4ade5f9186), and the portal runs master 1d1f0c481e (tag external-spa-dev-1d1f0c481e, which includes #3630)

- [ ] **Partner firm user, unchanged:** in the firm portal, Submit invoice lists the same matters, projects and work assignments as before.
- [ ] **Workforce user (only if dev has one set up):** the record list offers only the record types that user's role can submit invoices to, and the portal offers Submit invoice only on those records. A role that can submit to none of them sees an empty list, not an error.
- **Not hand-checkable:** Retry on the record list after a failed or partial read (#3631) needs a failing read; covered by the wizard's tests.

## AI. Procedure-table role grants (task 121, PR #3818): READY on dev. The live run was done 2026-12-07 on your go: 6 changes, both checks passed, and a second run changed nothing. uac-r2 accepted it.

Note: no screen creates a Procedure yet (079 step 10). Until one does, the first item can only be checked through the BFF routes.
- [ ] As a **billing administrator**, create a Procedure, edit it and publish a version: no "unavailable" or permission error.
- [ ] As a billing administrator, a record's Procedures list (matter, project or work assignment) shows its versions.
- [ ] As an internal user who is **not** a billing administrator, a record's Procedures list loads (read only); there is no Assign or edit button.
- [ ] As an external portal user, nothing about Procedures appears anywhere.

## AJ. FIX-R1 batch (task 197, PR #3848): MERGED 2026-12-07 (83275cbe7e). LIVE ON DEV: BFF candidate 66 = 5e9f2c610c since 2026-12-08 ~03:02Z (uac-r2 gate pass). Ready to test

- [ ] Optional now (no deploy needed; #1957): open a Paid or Rejected invoice in Matter Management. The command bar shows no Activate / Deactivate (Re-activate) button, and the invoice grid shows none either. If one appears, tell me: the ribbon may need Command Checker > Regenerate ribbon metadata.
- [ ] After deploy: the BFF starts and /healthz is green. Nothing visible changes: the retired job was never run.
- Known, not part of this PR: the matter finance summary (summary page, Copilot finance tool, matter summary) shows "no financial data" for most matters. That is ISS-063 #3832, now fixed by task 198 (section AK).

## AK. Matter finance summary reads counted spend (task 198, PR #3886): MERGED 2026-12-07 (935a483025). LIVE ON DEV: BFF candidate 66 = 5e9f2c610c since 2026-12-08 ~03:02Z. Ready to test

- [ ] Ask Copilot for a matter's finance figures, on a matter with at least one approved invoice. Total spend equals the matter's "Total Spend to Date" after a Recalculate. It does not say "no financial data".
- [ ] On a matter with a budget and no approved invoice: spend is $0 and the remaining amount equals the budget.
- [ ] On a matter with spend and no budget row: it does not say "over budget".
- [ ] Velocity is worded as this month so far compared with last month.
- [ ] Alerts: the answer says "Spend and budget alerts: not available here." It never says "no alerts". The real alerts come with task 201.
- Known, not part of this PR: the stored finance fields do not refresh on approve (task 199). Use Recalculate or a subgrid change until then.

## AL. Matter and project finance fields refresh on approve (task 199, PR #3906): LIVE on dev since 2026-12-08 18:16Z (uac-r2 candidate 67, 875882bc14, gate passed). Ready to test

- [ ] Approve an invoice on a matter. Reopen the matter (no Recalculate, no subgrid change): "Total Spend to Date", "Invoice Count" and "Remaining Budget" already include it.
- [ ] Same for an invoice filed under a project: the project's fields update.
- [ ] On a matter with spend and no budget row: "Remaining Budget" shows 0, not a negative amount, after an approve or a Recalculate.
- [ ] Ask Copilot for the matter's finance figures on a matter with spend and no budget: remaining budget is 0, not a negative amount (the AI finance tool now uses the same rule).
- Known: no screen cancels an Approved invoice today. The refresh on Approved → Cancelled is built and tested for when one exists.



## AT. Procedures page: create, version, file, draft, publish (task 196; ISS-080 PR #4443, ISS-082 PR #4460): PASSED on dev 2026-12-23, build 97 (run by Claude in the owner's signed-in browser as Test User 1)

Sign in as a billing administrator who is not homed in the root business unit (Test User 1). A user in the root unit is refused by design.

- [x] (needs #4443) Create a Guideline Procedure. It opens and shows in the list.
- [x] (needs #4443) Add a version to it.
- [x] (needs #4460) Upload a file to the version, then choose Draft. Proposed rules appear in Rule Review.
- [x] (needs #4460) Review the rules, then publish the version. It shows as Active.
- [x] On a Procedure's form, "Manage in Procedures page" opens that Procedure.

- [x] (role step done 2026-12-23) Create a Rate card Procedure and add a version to it.

Not a fault, for now: the page has no buttons yet to import or publish rates; they come with PR #4506.

Run notes: the file was a small invented text file (PDF and Word not tried), given to the page's file field by script because the browser tool cannot reach it. Drafting took under 35 seconds; 2 rules were proposed (one accepted, one rejected) and 3 clauses listed as not converted. Test records left on dev, both "Assigned records only" with nothing assigned: "TEST AT Guideline 2026-12-23" (version 1 Active) and "TEST AT Rate card 2026-12-23" (version 1 Draft, no rates). Two small faults filed: ISS-090 (#4531), ISS-091 (#4532).

## AS. Stacked spend timeline (task 207): LIVE on dev 2026-12-13 (BFF candidate 81, RecordSection 1.0.4, layout re-applied from master 19:18Z). PASSED 2026-12-13 (owner: Pending stack shows for a recently dated In Review invoice)
Hard-refresh the browser first (Ctrl+Shift+R). On a record, click Refresh in the Financials section once, so the timeline is rewritten with pending amounts.
- [ ] Open a matter with approved and pending invoices this year (MAT-000113). The timeline shows one bar per month in up to three colours: Approved, Pending, Accrued, with a legend under the chart. The footer shows 1.0.4.
- [ ] Hover a bar: the tooltip shows each part. The figure above the bar is the month's total.
- [ ] Type an Accrued Spend amount with an Accrued Reporting Date in this month and save. An Accrued part appears on this month's bar without clicking Refresh. Clear the accrual afterwards.
- [ ] Open a matter or project with no spend in the last 12 months. The chart area shows "No spend in the last 12 months", not an empty chart.
- [ ] Switch the app to dark mode: the axis text, legend and bars stay readable.
- [ ] On a record whose chart was last recalculated in an earlier month, an accrual dated this month still appears, on a new bar for this month.
- Known: an accrual dated in a future month, more than 12 months back, or with no date is not drawn. An open invoice with no invoice date counts in Pending Spend but sits on no bar.

## AR. Financials layout, accruals and reload on save (task 206, PR #4122): LIVE on dev 2026-12-11 22:30Z. PASSED 2026-12-12 (owner: Total Incurred Spend updates without Refresh)
Hard-refresh the browser first (Ctrl+Shift+R).
- [ ] Open a matter (MAT-000113 has pending invoices). The Financials section shows, in order: Total Spend to Date, Pending Spend, Pending Invoice Count, Accrued Spend, Total Incurred Spend, then the budget fields and the timeline. The footer shows 1.0.3.
- [ ] Directly below it, an "Accruals" section holds Accrued Spend and Accrued Reporting Date, both editable.
- [ ] Type an Accrued Spend amount and a date, then save. Total Incurred Spend goes up by that amount WITHOUT clicking Refresh. If it only changes after Refresh, tell Claude: the control's stored definition on dev is stuck at 1.0.1 (see ISS-073), so the reload may not reach the form.
- [ ] Do the same on a project (PRJ-000046).
- [ ] Afterwards, clear or lower the accrual you typed, or the test amount stays in the total.
- Pending Invoice Count is empty on most records until an invoice changes or Recalculate runs (no nightly roll-up).

## AQ. New columns on dev (2026-12-10, created by Claude on your go): DONE, nothing to test yet
- `sprk_pendinginvoicecount` "Pending Invoice Count" (whole number) on Matter and Project, by `scripts/ebilling/Deploy-EbillingPendingInvoiceCountSchema.ps1`. Empty until the task 205 BFF (PR #4045) is on dev.
- `sprk_totalincurredspend` "Total Incurred Spend" (formula, decimal, 2 places) on Matter and Project, made in the maker portal inside Spaarke Master: `Decimal('Total Spend to Date') + Decimal('Pending Spend') + Decimal('Accrued Spend')`. Read-back: MAT-000113 shows 48,450.83 (77.25 + 48,373.58, blank accrual counted as 0); PRJ-000046 shows 77.25.
- [ ] Optional: on a matter, type an Accrued Spend amount (Advanced find or the form once task 206 places it) and check that Total Incurred Spend goes up by that amount.

## AP. Pending Spend in the Financials section (task 204, PR #4029 merged ba5b671fe1): LIVE on dev 2026-12-10 01:59Z. PASSED (owner saw it 2026-12-10; Claude browser test 04:37Z)

- [x] Open a matter with an In Review invoice (hard-refresh the browser first): the Financials section shows Pending Spend next to Total Spend to Date. (Owner, and Claude on MAT-000113: $48,450.83 = its four In Review invoices.)
- [x] Approve that invoice: Pending Spend goes down and Total Spend to Date goes up by the same amount. (Claude 2026-12-10 04:37Z: INV-0112 $77.25 on MAT-000113; pending 48,450.83 → 48,373.58, total 0 → 77.25, count 0 → 1, at once.)
- [x] Open a project: the same field shows there. (PRJ-000046, Claude 04:41Z.)
- Note: with no approved spend the Monthly Spend Timeline is a large blank area with no message (MAT-000113 before the approval). Looked at again in task 206 (stacked timeline).

## AO. Financials figures follow invoice changes (task 203, PR #4004 merged 9ad51dddfe): LIVE on dev (uac-r2 candidate 71, 5665e73d58, 2026-12-09 22:37Z). READY TO TEST

After the deploy, about one minute after each step, open the Matter (or Project) and look at the Financials section. No Refresh click.

- [x] Approve an In Review invoice on a matter: Total spend and Invoice count go up by that invoice; Pending spend goes down. (Claude 2026-12-10, in the Console's Invoice Review: MAT-000113 INV-0112 approved 04:37:51Z, figures written at once by the approval; the task 203 job ran again 04:38:47Z, 56 s later. PRJ-000046 INV-123456.7 approved 04:40:24Z; project job 04:41:21Z; Financials showed $77.25, 1 invoice, an October bar.)
- [ ] Add an adjustment to an approved invoice: Total spend goes down by the adjustment. **(The most useful one left: adjustments have no immediate recalculation, so only the task 203 job updates them.)**
- [ ] Submit a new invoice to the matter (In Review): Pending spend goes up; Total spend does not change.
- [ ] Reject or return an In Review invoice: Pending spend goes down.
- [ ] An old matter whose figures were never calculated still needs Refresh once (or the one-time recalculation, if you approve it).

## AN. "Invoice Pending" to-dos go to the invoice's approvers (task 202, PR #3942) and close after review (202b, PR #3958): ALL LIVE on dev (202 since candidate 67; 202b since candidate 69, 87838be08e). The to-dos appear after the next to-do generation pass

- [ ] Put an invoice In Review on a matter whose approver role names two people. After the next pass, each of them has an "Invoice Pending: {invoice name}" to-do on their to-do list, linked to the invoice. The matter's responsible person does not get one unless they are an approver.
- [ ] Two invoices with the same name, both In Review: each gets its own to-dos.
- [ ] Dismiss one of those to-dos: it does not come back on the next pass.
- [ ] An invoice with no stored approvers: one to-do goes to the matter's default person, as before.
- [ ] (task 202b, merged b67ce2a17a; LIVE on dev since 2026-12-09 with candidate 69, 87838be08e, gate passed) Approve one of those invoices. After the next pass, its approvers' "Invoice Pending" to-dos show as Completed. The same happens for Sent to AP, Paid, Rejected and Returned to Firm.
- [ ] (202b) A to-do you created yourself for that invoice, in the Console or on the to-do form, stays open after approval.
- [ ] (202b) A superseded invoice: its to-dos stay open (it can be reopened), as designed.

## AM. Financials section control (task 200, PR #3915 merged e5c2fe84e9; placement PR #3983 merged 37f47a69ee): PASSED by the owner 2026-12-09 ("it looks good"). The stale figures it showed are task 203 (PR #4004): the totals now follow every invoice change; old records need Refresh or a one-time recalculation

New control `RecordSection` 1.0.0. RecordHeader is unchanged (your ruling 2026-12-07).

- [ ] On a matter's Billing tab, the Financials section shows the nine figures read only. Spend, budget, remaining and average show as currency; the invoice count as a number; utilization and velocity as "12.50%"; the monthly timeline as a bar chart, not JSON text.
- [ ] On a matter with no invoices: the timeline shows "No timeline".
- [ ] Click the section title: the body collapses and the toolbar stays. Enter and Space do the same. Reload the form: it stays collapsed for you, and another user is not affected.
- [ ] Click Refresh: the figures re-read without the section flashing, and focus stays on the button.
- [ ] Change a field so the form has unsaved changes: Refresh is greyed out, and its tooltip says "Save your changes, then refresh".
- [ ] Add an invoice row in the invoice subgrid: within a few seconds the figures update by themselves.
- [ ] As a user without finance access, Refresh says "You can't refresh these figures."
- [ ] The AI summary, Notepad and to-do buttons work as on the record header.
- [ ] Switch to dark mode and look at the chart: the axis text and bars must be readable. This is a known risk: the chart library uses older theming.
- [ ] Same checks on a project's Financials section.
