# Deploy log (spaarke-ontology-platform-r1)

## 2026-12-01 05:03Z — Tasks 242 + 243 budget inquiry run on dev BFF `a2ae130777`: 243 PASS, 242 fail-closed as designed (positive case still to run)

- **Run:** the owner sent a budget inquiry from the Console Decide lane on MAT-34929-0040 (Signal raised 02:15Z by zz- test data). Recipients: To one internal user; Cc one outside address, which the owner added. `POST /api/v1/signals/{id}/decision` returned 200 (13.3 s). The email arrived.
- **243 (Internet-Message-Id): PASS.**
  - sendMail (/me) returned 202 at 05:03:46.0Z.
  - The first Sent Items lookup (+0.2 s) missed and the second (+1.3 s) hit: "found in Sent Items after 2 lookups". The id was stamped on the outgoing `sprk_communication`.
  - Added wait about 1.3 s, under the 3 s cap. No "not found in Sent Items" and no "tag refused".
  - Not exercised: shared-mailbox mode, which an inquiry cannot reach.
- **242 (footer label): fail-closed, correct under D-181.**
  - One Warning: "the record's name is left out of the footer … recipient not confirmed internal". That is caused by the outside Cc.
  - The footer and `sprk_regardingrecordname` hold the subject.
  - No "secure flag not confirmed" and no "record is secure".
  - The positive case ("{name} ({number})" with internal-only recipients) still has to be run. The item stays open by design (until the budget is revised or the variance approved), so the same item can be reused.
- **Also written:** the .eml was archived to SPE and RAG-indexed; it was saved as a Document and as a Message.
- **Noise:** a Key Vault 401 at 05:03:45.1Z looks like the SDK's normal first challenge, not a failure.

## 2026-11-29 14:06Z — Wizard code pages (task 239 "Generate with AI") to dev from master `e8ed55895f`

- **Owner go:** "Yes deploy them now" (2026-11-29, ontology session), for `sprk_createprojectwizard`, `sprk_creatematterwizard` and `sprk_summarizefileswizard`.
- **Source and build:** fresh detached worktree `C:\wtdepwiz` at master `e8ed55895f` (contains 239 `ebdcdbb249`). Built `Spaarke.Auth`, then `Spaarke.UI.Components`, then each page with a clean `dist/` (Vite single-file). Only these three `dist/` folders existed, so the script skipped every other page.
- **D-126 clobber check:**
  - Live copies were last modified 2026-11-27 ~21:20Z, in field-mapping-r1's bulk-import window.
  - User-facing string literals were compared. Create Matter and Summarize Files: no live string missing from the build.
  - Create Project: one live-only string, "Couldn't get a response from the Spaarke server. Check your network connection." Master removed it on 2026-11-25 (#3145, task 220 email-composer wording). So live was older master code, and the check passed.
  - `sprk_wizard_commands` (always sent by the script) was byte-identical to live.
  - Live was re-read just before the write and equalled the snapshot.
- **Write:** `Deploy-WizardCodePages.ps1` 14:06:20–14:06:40Z. Each page was updated by id, then one `PublishXml` named only those four ids. No `PublishAllXml`, no solution import, no other Dataverse write.
- **Read-back:** the API content and the served `/WebResources/…` both equal the build SHA-256:
  - `sprk_creatematterwizard` `ee21900e6396` → **`5718e96441df`**
  - `sprk_createprojectwizard` `a9c5d4f7300e` → **`5a70b36412ee`**
  - `sprk_summarizefileswizard` `229f1b4b60e9` → **`2d257e8f3457`**
  - `sprk_wizard_commands` `2b99bcaaf27e` (unchanged)
- **Rollback:** pre-deploy copies are in the session scratchpad (`wizsnap/`).
- **ui-test (owner's Chrome, own tab; nothing saved):**
  - Standalone Create Project → Skip → Skip → Enter Info, with name "zz-185 …" → "Generate with AI": **PASS**, a two-paragraph description streamed into Project Description. The wizard was then cancelled.
  - Standalone Create Matter → Enter Info: the "Generate with AI" button is present (disabled until a name is entered), as in the Console. Not run; the matter path is unchanged and passed in the Console check (entry below).
  - Summarize Files: not clicked through.
- **Cleanup:** `C:\wtdepwiz` was removed with `Remove-WorktreeSafe.ps1 -Force`.

## 2026-11-30 19:40Z — DR-1248 deleted on dev (test data orphan)

- **Owner go:** "Yes to all" (2026-11-30, ontology session).
- **Why:** the 15:30Z budget inquiry run's clean-up deleted the inquiry service request after the communications gate's Decision Record DR-1248 named it as core. uac-r2's secure-child reconciliation then refused it on every run (fail-closed) and reported each run failed. It was the only orphan among the Decision Records whose core is a service request. Gap filed as DI-187 #3427.
- **Done:** DELETE `sprk_decisionrecords(DR-1248)` returned 204; a GET by id returned 404. uac-r2 told.
- **Confirmed:** uac-r2's gate on dev BFF `78c2de884c` (2026-11-30 ~22:16Z) reports secure-child reconciliation `success=True` again.
- **Lesson for clean-ups:** never delete a core record that a Decision Record references without removing that Decision Record in the same approved step (DI-187 option 3).

## 2026-11-30 15:30Z — Task 160 (internal case) + task 214 budget inquiry run on dev BFF `fe9df633b4`: 214 PASS, 160 footer FAIL

- **Owner go:** "Budget inquiry run" and "we need to do both" (the 176 clean-up and the run), recipient the owner (2026-11-30, ontology session).
- **176 clean-up:** the half-done 2026-11-13 decision's budget revision (prior and new amount equal, so the budget did not change) and its service request were deleted (204, then 404). Nothing referenced either.
- **Item:** the Signal re-evaluation job was triggered through `POST /api/admin/jobs/signal-reevaluation/trigger` (202, 15:26:18Z). It raised a new "Fee or scope change, no budget revision" Signal on the 176 test matter from the existing zz- communication at 15:26:20Z.
- **Run (Console, owner signed in):** Send budget inquiry taken, Revise budget and Approve variance skipped; recorded 15:30:34Z as DR-1247 (Judgement, Authorized). The Signal stays Acknowledged (open), as designed.
  - Written: one service request, one outgoing `sprk_communication` (internal-only, `sprk_regardingservicerequest` + `sprk_regardingmatter`, Private thread, plain text), the .eml archived on the matter (SPE upload + RAG index). The communications gate wrote DR-1248 (Denied, confidence below threshold: no review task) for the outgoing email.
  - Graph: `POST /me/sendMail` 202, then `GET /me/mailFolders/sentitems/messages` **200** (was 400): **task 214 PASS** on dev. The lookup ran 0.2 s after the send and found nothing, so no Internet-Message-Id was stored: **DI-184 #3414**.
- **Task 160 checks (internal recipient only):** the composer has no Send, no From row and no Internal/External tags; subject and body are templated; Next is disabled until To has a recipient; To was not pre-filled (no outside-firm contact resolved for the matter). The body carries the app link only. **The footer names the subject**, "…regarding Budget inquiry: {number} {name}", not "{name} ({number})" (owner's screenshot): **DI-185 #3415**. External and mixed cases not run (one internal recipient). Reply correlation not tested (no reply sent).
- **Wizard display:** evidence row "as of 11/11/2026 · tested: all[0]"; skipped steps shown done after recording; summary collapses paragraphs: **DI-186 #3416**.
- **Cleanup:** the .eml document row, the outgoing communication, its thread, the inquiry service request and the zz- inbound communication were deleted (204, then 404). The Decision Records stay (append-only). The SPE .eml file and its search-index chunk remain. The Signal closes as ConditionCleared at the next nightly run (its communication is gone).

## 2026-11-30 04:21Z — Task 240/241 no-regression decision + mcp-r1 ISS-010 timing on dev BFF `5d7286a9bb`: PASS

- **Owner go:** "Yes, run it" (2026-11-29 local, ontology session), for one zz- test decision. Dev BFF `5d7286a9bb` (carries #3354 task 240 `3c3f710624`, #3372 task 241 `134627f542`, #3362 `3a072be4ed`) was deployed by uac-r2 on the owner's go, live 03:53Z.
- **Run:** same shape as 2026-11-29 14:02Z. Console Decide lane, POL-MATTER-NOBUDGET Work Item on the non-secure test matter "Test New Matter via Workspace" (CMRCL-482295). One commit with Create budget (1,000 USD) + Assign Task (email notification off) + Add To Do (`zz-241 To Do`) + Assign Work (`zz-241 …`), recorded as a judgement.
- **Result:** `POST /api/v1/signals/{signalId}/decision` returned 200 in **13,990 ms** server-side (request in 04:21:33.338Z; the client saw 14.18 s). For comparison: 14,285 ms at 14:02Z on `5fb5cfb389`, 15.4 s on 11-27, 26.9 s before Part C. Operation id `13c064bde969258d8ba7e4664eb79b16`.
  - Dependencies: HTTP 74 (RetrievePrincipalAccess 25, of which 5 were the known 400s, DI-131 #2405; EntityDefinitions 26; WhoAmI 1; other 22). WCF 55. AAD GetToken 57 (in-process). Redis 46.
  - No exceptions. The only Warning was the per-request token line.
  - All 4 steps Done, nothing in PossiblyWritten. All 4 children were owned by the matter's team. The Decision Record was written (04:21:46Z), and the Signal was resolved (04:21:47Z).
  - Tasks 240 and 241: the normal path is unchanged on dev. Their refusal and fault paths cannot be triggered deliberately on dev; route and executor tests cover them.
- **Cleanup:** the budget, Task event, `zz-241` To Do and `zz-241` work assignment were deleted (204) and confirmed gone (404). The Decision Record stays (append-only). The fetch timing hook went with the closed tab.
- **Before the run (read-only):** no decision commits on the new build between 03:53Z and 04:02Z.

## 2026-11-29 14:02Z — mcp-r1 ISS-010 Part C timing rerun on the live dev BFF (last known `5fb5cfb389`): PASS

- **Owner go:** "Yes run it" (2026-11-29, ontology session), for the zz- test data.
- **Run:** same shape as 2026-11-27 20:41Z. Console Decide lane, a POL-MATTER-NOBUDGET Work Item on the non-secure test matter "Test New Matter via Workspace". One commit with Create budget + Assign Task (email notification off) + Add To Do + Assign Work, recorded as a judgement.
- **Result:** `POST /api/v1/signals/{signalId}/decision` returned 200 in **14,285 ms** server-side (request in at 14:02:23.758Z; the client saw 14.46 s). For comparison, 11-27 was 15.4 s and the pre-Part C baseline was 26.9 s. Operation id `0565b0dd8a5a9e82b8b1e14ebc09a6eb`.
  - Dependencies: HTTP 76 (RetrievePrincipalAccess 25, of which 5 were the known 400s, DI-131 #2405; EntityDefinitions 30; WhoAmI 1; other 20). WCF 54. AAD GetToken 54 (in-process). Redis 46.
  - No exceptions. The only Warning was the per-request token line.
  - All 4 children were team-owned. The Decision Record was written (14:02:37Z), and the Signal was resolved (Acted) and linked.
- **Cleanup:** the budget, Task event, `zz-240` To Do and `zz-240` work assignment were deleted (204) and confirmed gone (404). The Decision Record stays (append-only). The fetch timing hook was removed and the tab closed. mcp-r1 confirmed it meets the 15 s target.
- **Not checked:** the BFF dll version was not re-read for this run.

## 2026-11-29 04:12–04:25Z — Task 237 re-check and task 239 server check on dev BFF `5fb5cfb389`: PASS

- **Build:** uac-r2 deployed `5fb5cfb389` (live 03:34:05Z; GATE PASS 04:06Z). It contains 237 `bf7d6a969f` and 239 `ebdcdbb249`.
- **Owner go:** "Yes run check" (2026-11-27), for the 237 re-check. The 239 check is read-only: the wizards were cancelled and nothing was saved.
- **237 data:** two test To Dos on the open outbound inquiry used for 234: `zz-237 Record the outcome (test)` (the derived outcome id with the notes hint) and `zz-237 ordinary To Do (test)`.
- **237 route** (`PATCH /api/v1/child-records/sprk_todo/{id}`, as the owner's signed-in Console session, in our own Chrome tab):
  - Outcome To Do with `{"statecode":"1","statuscode":"2"}` (strings): **409 `inquiry.disposition_required`**. On 11-27 this same body returned 204 and completed the To Do.
  - `{"statuscode":"659490002"}`, `{"statecode":"garbage"}`, raw `{"statecode":1.0,"statuscode":2}` and raw `{"statecode":1e0,"statuscode":2}`: all **409**, with the same reason code.
  - Ordinary To Do with string values: 204, and it read back Completed (must-not-fire).
  - The outcome To Do read back still open. The inquiry is still open with an empty disposition.
- **237 cleanup:** both To Dos were deleted (204) and confirmed gone (404). The fetch hook was removed and the tab closed; the token stayed in the page.
- **239 (Console in-app wizards):**
  - Create New Project → Enter Info: "Generate with AI" sits beside Project Description and is disabled until a name is entered. With the name `zz-239 …` it streamed a project description into the field, which stays editable. PASS.
  - Create New Matter → Enter Info: "Generate with AI" still streams a matter description (must-not-fire). PASS.
  - Both wizards were cancelled. No project or matter was created; checked by query.
- **Not checked:** the AI error path ("Create Matter keeps text on failure"), because an AI failure can't be forced on dev. Jest covers it. The code-page hosts (`sprk_createprojectwizard`, `sprk_creatematterwizard`, `sprk_summarizefileswizard`) are not yet deployed with 239; that needs the owner's go.

## 2026-11-28 22:57Z — `sprk_documentrelationshipviewer` (task 238 follow-up #3346) to dev from master `486146eb53`

- **Owner go:** "Yes after merge" (2026-11-28, ontology session), to redeploy the viewer after #3346 merged.
- **Source:** the same detached worktree `C:\wtdep238`, moved to master `486146eb53` (contains #3346 `1b76950bef`; #3347 was still open, and it is a type-import-only change). Rebuilt `Spaarke.UI.Components`, then the viewer.
- **D-126 clobber check:** live content was our own 21:02:55Z deploy (`c1553977625c`). Nothing else changed it in between.
- **Deploy:** `Deploy-WebResourceInline.ps1` (PATCH by id + `PublishXml` of that web resource only). **Read-back:** the API content and the served page both equal the build `c753500826c1`.
- **ui-test:** focus PASS on the RelatedDocumentCount host (notes/task-185-notes.md). No tenant-wide publish was run, and no other component was touched.

## 2026-11-28 21:02–21:05Z — task 238 client set to dev from master `ebdcdbb249`

- **Owner go:** "Yes deploy after merge" (2026-11-28, ontology session), for Smart To Do, the Document Relationship Viewer and the SemanticSearchControl, CommunicationActions and TrackingFieldTrio PCFs once #3338 merged.
- **Source:** fresh detached worktree `C:\wtdep238` at master `ebdcdbb249` (contains 238 `3fc8f33bbd` and 239 `ebdcdbb249`). Shared builds: `Spaarke.Auth` → `Spaarke.UI.Components`; `Spaarke.SmartTodo.Components` and `Spaarke.Communication.Components` installed. `Spaarke.SdapClient` no longer exists (folded into ui-components by #3071), so it is gone from the build order.
- **D-126 clobber check:**
  - `sprk_smarttodo` was last modified 2026-11-27 21:58Z by our own task 234 deploy from master `c55b9812d8`, which is an ancestor of this build. No live string was missing from the build.
  - `sprk_documentrelationshipviewer` was last modified 2026-11-27 21:20Z, in field-mapping-r1's bulk import window. Six live strings are missing from the build, and each was removed on master on 11-24 or 11-25 (#3071, #3093/#3132, #3145, task 028). So live was older master code, and the check passed.
  - The PCFs on dev were SpaarkeSemanticSearch 1.1.93, CommunicationActionsSolution 1.3.27 and TrackingFieldTrioSolution 1.0.68. Master had the same versions, except that SemanticSearchControl's manifests already read 1.1.94 while its `pack.ps1` read 1.1.93.
- **Code pages** (PATCH by id + `PublishXml` naming only that web resource):
  - `Deploy-SmartTodo.ps1` (21:02:39Z) and `Deploy-WebResourceInline.ps1` for the viewer (21:02:55Z).
  - **Read-back:** the API content and the served `/WebResources/…` both equal the build SHA-256: Smart To Do `25a04769be4c`, viewer `c1553977625c`.
  - Markers: "New To Do" is in Smart To Do, and "Could not add" is in both pages.
- **PCFs:**
  - Built with `build:prod` (`Invoke-PcfBuildProd.ps1`: Succeeded ×3), packed, and imported with `Import-SolutionScoped.ps1` (no `--publish-changes`; scoped publish only).
  - Versions: SpaarkeSemanticSearch **1.1.94**, CommunicationActionsSolution **1.3.28**, TrackingFieldTrioSolution **1.0.69**.
  - **Read-back:** the solution versions are new, each importjob progress is 100, and the served `cc_…/bundle.js` matches each build (`fa1f2cec4b78`, `8bfcb11b0c2b`, `b4e246060c39`).
  - The scoped publish also republished the web resources these solutions contain (1, 2 and 2).
  - Versions and bundles are recorded to master in chore PR #3342 (auto-merge on).
- **No tenant-wide publish was run.** The BFF was not touched. The Console had already auto-deployed both `3fc8f33bbd` and `ebdcdbb249` (`deploy-spaarke-ai.yml` success).
- **Not deployed:**
  - The wizard code pages (`sprk_createprojectwizard`, `sprk_creatematterwizard`, `sprk_summarizefileswizard`) that bundle 239's `CreateProjectStep` were not in the go.
  - 239's server part reaches dev with uac-r2's next dev BFF build. uac-r2 cleared it for the candidate (2026-11-28); it waits for #3329 and the owner's exact-SHA go in uac-r2's session.
- **ui-tests:** PASS for the label and the recipient notice. Focus failed in the RelatedDocumentCount host, and fix #3346 + redeploy then PASSED (entry above).

## 2026-11-27 21:58Z — `sprk_smarttodo` (task 234 client message) to dev from master `c55b9812d8`

- **Owner go:** "Yes deploy" (2026-11-27, main session chat), for the SmartTodo + LegalWorkspace code pages carrying #3293's client change.
- **Source:** fresh detached worktree `C:\wtst234` at origin/master `c55b9812d8` (contains #3293 `e140b01761`). Clean Vite build; `Spaarke.UI.Components` needed its own `npm install` (Rollup could not resolve `dompurify` from the aliased shared source otherwise).
- **D-126 clobber check:** live `sprk_smarttodo` was last modified 21:20:05Z by a bulk solution import (every web resource modified around 21:20Z; field-mapping-r1's import + Publish All window). Live had 5 user-facing strings the build lacks; each was removed from master on 2026-11-24/25 (#3071 sdap-client fold, task 028 field-mapping client, #3145 email-composer wording). So live was older master code, not newer work; check passed.
- **Deploy:** `scripts/Deploy-SmartTodo.ps1` 21:58:02–21:58:24Z; PATCH by id + `PublishXml` of that web resource only. API content and served `/WebResources/sprk_smarttodo` both equal the build byte for byte (1,698,162 B).
- **LegalWorkspace:** has no standalone web resource; it ships inside the Console (`sprk_spaarkeai`). The Console auto-deploy ran on `49eece4926` (19:56Z) and `c55b9812d8` (21:28Z run, `sprk_spaarkeai` modified 21:33:34Z, after the bulk import); both contain #3293. Nothing to deploy.
- **Not checked by hand:** completing an outcome To Do in the SmartTodo page in a browser (needs an open inquiry with an outcome To Do; none exists on dev now).

## 2026-11-27 21:01Z — Task 234 dev check on dev BFF `af8a5547ef` (d9595dd98e + uac-r2 spike tools): PASS, plus one live bypass that task 237 fixes

- **Owner go:** "Merge, check after" (2026-11-27). Run as the owner's signed-in Console session, after uac-r2's LIVE notice.
- **Data:** dev had no open inquiry outcome To Do (none of the 4 open outbound inquiries has a reply yet). I created two test To Dos on the matter of one open outbound inquiry:
  - `zz-234 Record the outcome (test)`, with the derived v5 id and the notes hint, the shape the reply handler creates;
  - `zz-234 ordinary To Do (test)`.
- **Route** (`PATCH /api/v1/child-records/sprk_todo/{id}`):
  - Outcome To Do, `{"statecode":1,"statuscode":659490002}`: **409 `inquiry.disposition_required`**, with the user-facing detail. Nothing saved.
  - Ordinary To Do, same body: 204, and it read back Dismissed.
  - **Bypass, live:** the outcome To Do with `{"statecode":"1","statuscode":"2"}` (strings) returned **204** and read back **Completed while the inquiry was still open**. Dataverse accepts string values, and `ClosesTodo` on this build reads only JSON numbers. This is uac-r2's note on #3293. **Task 237 (PR #3308) fixes it.** The row was reopened for the next step.
- **Chat** (Assistant, `dataverse.update_record`):
  - Completing the outcome To Do: the tool prepared the update and the confirm card was shown. After Confirm: "The update was NOT written: record the outcome on the inquiry first … Nothing was saved (inquiry.disposition_required)". Read back: still open.
  - Completing the ordinary To Do: written, and read back Completed.
- **Inquiry:** still open, disposition empty.
- **Cleanup:** both test To Dos were deleted (204) and confirmed gone (404). The fetch hook used for the route call was removed and the tab was closed. The token was used only inside the page and never read out.
- **Not done here (done 21:58Z, entry above):** the SmartTodo and LegalWorkspace code pages carrying #3293's client message. The Console auto-deployed from `e140b01761`.

## 2026-11-27 20:41Z — mcp-r1 #3272 (ISS-010 Part C) live decision check on dev BFF `d9595dd98e`: PASS

- **Owner go:** "Yes, run it" (2026-11-27, typed in the main session's chat). Dev BFF `d9595dd98e` was deployed by uac-r2 on the owner's go, live about 20:19Z. It carries #3270, #3277, #3278, #3292, #3293, #3295 and #3272.
- **Run:** Console Decide lane, POL-MATTER-NOBUDGET Work Item on a non-secure test matter. Actions: Create budget + Assign Task (email notification off) + Add To Do + Assign Work, recorded as a judgement. The two secure matters' items are not in the owner's worklist (the owner is not a family member), so the secure inline share (#3270) was not exercised.
- **Result:** `POST /api/v1/signals/{signalId}/decision` returned 200 in **15.4 s** server-side (the 4-action baseline before Part C was 26.9 s, #3184).
  - Dependencies: HTTP 78 (RetrievePrincipalAccess 25, of which 5 were the known 400s, DI-131 #2405; RetrieveUserSetOfPrivilegesByNames 11; EntityDefinitions 28). WCF 66. AAD GetToken 68 (in-process). Redis 46.
  - No exceptions. No Warning naming `Signals:DecisionAccessWindow:Enabled`. The only Warning was the per-request token line.
  - All 4 children were owned by the matter's team. The Decision Record was written and the Signal was resolved and linked.
- **Cleanup:** the budget, Task event, `zz-3272` To Do and `zz-3272` work assignment were deleted (204) and confirmed gone (404). The Decision Record stays (append-only). Results were sent to mcp-r1.

## 2026-11-26 ~13:02Z — `sprk_communicationreconciliation` redeployed to dev from master `6a2a569ac9`

- **Owner go:** "Yes redeploy the reconciliation" (2026-11-26, typed in the main session's chat).
- **Why:** live was our 2026-11-24 build `a2a1ab60009c` from `57a68b06c5`. About 60 master commits since then touch the page or the libraries it bundles, including task 140's communication-components fixes, #3071 (sdap-client folded into ui-components) and #3058.
- **Source and build:** implementer agent (Sonnet) in a fresh detached worktree `C:\wtdep-recon` at origin/master `6a2a569ac9`. Libraries were built in the order Auth, UI.Components, Communication.Components (`@spaarke/sdap-client` no longer exists). The page was built with caches cleared: vite built 3,636 modules into `dist/sprk_communicationreconciliation.html`.
- **D-126 clobber check:** acorn parse of the inline script; string literals and template quasis compared, 9,365 in live against 9,374 in the build. **Live-only: 0.** Build-only: 9, of which the user-facing ones are "Open invoice", "work assignment", " column options, filtered", and the error tail "… because of how the record you chose is set up. Submitting it again will not help until that is fixed. Contact the team".
- **Write:** live was re-read just before the write and equalled the snapshot. PATCH by id returned 204, then one `PublishXml` naming only that id returned 204. No `PublishAllXml`, no solution import, and no other Dataverse write.
- **Result:**
  - Live `a2a1ab60009c` (1,578,908 B) → **`a6735d597819`** (1,584,859 B), modifiedon 13:02:09Z.
  - The API content and the served `/WebResources/` content both equal the build. The main session re-read it independently: `a6735d597819`, "Open invoice" present, "Link Invoice" absent.
- **Rollback:** the pre-deploy content was saved as `live.html` in the session scratchpad.
- **Cleanup:** `C:\wtdep-recon` was removed with `Remove-WorktreeSafe.ps1 -Force`. The force was needed only because `npm install` had rewritten the page's `package-lock.json`.
- **Not done:** no UI click-through. The page opens from the Email Review sitemap entry.

## 2026-11-26 ~03:15Z — #3199 (D-227 finding first) live in the Console on dev (read-only check)

- The owner asked for a LegalWorkspace deploy. None was needed: LegalWorkspace has no web resource of its own (`sprk_corporateworkspace` was retired) and is compiled into the Console bundle `sprk_spaarkeai`. `deploy-spaarke-ai.yml` republished the bundle from master for `14f45b7412` (#3199, run started 02:51:37Z) and again for `5577cace71` (02:58:13Z); both succeeded. Nothing was deployed by hand.
- **Console Worklist PASS** (Claude in Chrome, fresh tab, new bundle): each Decide row now leads with the finding ("Submission integrity") and puts the subject under it ("Invoice INV-123456.7"). At 02:36Z, before the merge, the subject came first.
- **Not yet verified:**
  - The DecisionWizard's first step heading (FoundStep) was not opened.
  - The MCP widget's DecideLane ships with the next dev BFF; its SHA was sent to uac-r2.

## 2026-11-26 02:30–03:00Z — read-only checks on dev BFF `1e64e94168` (uac-r2, live 01:56:50Z, 30-min gate PASS 02:27Z; rollback `aa933c09e6`)

- Main session; nothing written. This build adds #3161 `75e01f35f1`, #3164 `ef1dc4f2c9` (task 224) and #3167 `feef9a9c72` (task 223). Tasks 209, 217, 221 and 222 were already on dev.
- **Nightly re-evaluation, 02:30Z** (ScheduledJob, attempt 1): Succeeded in 43.7 s. 164 items, policiesEvaluated 6, policyFailures 0, written 2, unchanged 154, noDatedEvidence 8, evidenceRedacted 0, closed 0, anomalies 0.
- **Task 224 PASS:** this is the first run with the redaction cursor live. There was no deleted-policy bound Warning, so the pass finished inside the bound and the cursor was cleared as designed; the run did not fail.
- **Tasks 209 and 217 PASS:**
  - Neither changed read failed or fell back: no truncation failure, no "falls back to the full sweep" Warning.
  - Every Dataverse SDK call in the run (Organization.svc, 25% sampled, n=129) took p50 84 ms, p95 246 ms, max 915 ms.
  - Limit: the SDK telemetry does not name the query, so the join (209) and the LIKE read (217) are bounded by the whole-run figures above rather than timed one by one.
- **Task 223 PASS (no user-visible change):**
  - Console Worklist (Claude in Chrome, new tab) loaded with the same lanes: Decide 36 / 8 / 0 / 28.
  - `GET /api/v1/signals/worklist` returned 200 with 88 Work Items.
  - The Ontology admin Rules and Classification tabs loaded.
- **Task 222 and #3161 timings** (`GET` under the main session's own token, curl from the workstation, one fresh TLS connection per call):
  - Worklist, 10 reads: cold 3.14 s, warm 1.22–1.74 s. App Insights 7-day server-side baseline: p50 1.99 s, p95 3.45 s.
  - `decision-plan`, 9 reads on approveOrRebudget items: 1.02–1.98 s. 7-day server-side baseline: p50 0.87 s, p95 1.32 s. The client figures include network and TLS.
  - Plan reads on billing "Submission integrity" items return 422 `plan_missing`. This is expected: billing items carry no work type and open the invoice review instead.
  - Worklist requests are sampled at 25% in App Insights, so single browser loads often do not appear. That is why these timings were taken directly.
- **Warnings at 02:30Z, both pre-existing:**
  - "no core-ancestor stamp" rose from 55 to 82. This is more `sprk_todo`, `sprk_event` and `sprk_communication` rows plus 2 `sprk_invoice`; nothing new in kind.
  - SECURE-CENSUS rose from 3 to 15. The cause is a demo account created 2026-11-25 20:44Z, before the deploy. uac-r2 confirmed it is known, the owner chose to keep it as is on dev, and it is an accepted dev artifact. Details were passed privately.
- **Still open:** 214 (needs an email sent from the app on dev, owner), #2650 timing.

## 2026-11-25 18:15Z — manual signal re-evaluation on dev (owner "Yes, run it"; task 218 dev check)

- Dev BFF `a1b7db1def` (uac-r2 deploy, live 15:58:53Z; 30-min gate passed 16:29Z). Also checked on it: task 210 (rule wizard column display names; "How this was determined" reads "created on") and task 211 (Assign to lookup lists emails) PASS in the Console, nothing saved.
- `POST /api/admin/jobs/signal-reevaluation/trigger` 18:15:51Z → 202, ManualAdmin run, correlation `22f148d417dd41dca112a4ce22f04ac2`; Succeeded 18:16:48Z (55.7 s).
- Result: policiesEvaluated 6, hits 163, written 1, reraised 5, closed 119, unchanged 149, noDatedEvidence 8; refused, accessDenied, policyFailures, anomalies, evidenceRedacted all 0.
- Closures by policy (SignalWriter traces, resolution 100000002): POL-MATTER-NOBUDGET 114 (the orphaned NOBUDGET Signals expected at the 2026-11-26 nightly closed now), POL-TASK-OVERDUE 4, POL-TODO-OVERDUE 1; 6 created.
- **Task 218 PASS:** the manual run's logs reach App Insights: SignalWriter 125, SignalReevaluationJob 2, ScheduledJobHost 9 traces in 18:15:51–18:16:48Z.
- Still open: 214 (needs a send from the app), 209 and 217 timing (nightly 02:30Z).

## 2026-11-25 05:40Z — manual signal-reevaluation run 7f929ff2 (mcp-r1, owner go in their session): Failed refused=39, cause found

mcp-r1 switched POL-MATTER-NOBUDGET On (04:51:17Z) and triggered the job once (04:51:23–04:54:01Z): hits 316, reraised 147, unchanged 122, noDatedEvidence 8, refused 39, written 0. Cause (read-only investigation, verified): 154 `sprk_matter` rows were deleted 04:52:22–04:56:39Z from the owner's account (interactive, not a BFF identity; owner confirmed 2026-11-25 the deletion was intended) while the run wrote; the 39 refusals are matters deleted before the run reached them (38 owner_refused: parent unresolved; 1 write_failed). Fail-closed as designed (D-38), not a regression in ef0c566d2c (only DecisionCommitService changed). After the deletes: 144 open NOBUDGET Signals, of which 30 on existing matters and 114 with the matter lookup cleared by the delete cascade (expected to close ConditionCleared at the next nightly: check the 02:30Z heartbeat). No secure-child item. The run's logs were missing: filed DI-175 #3125 (manual trigger inherits the request trace; rate-limited sampler drops it).

## 2026-11-25 05:00Z — POL-MATTER-NOBUDGET switched back On (read-only check)

Owner chose to switch it back On for mcp-r1's task 042 live E2E. Read back at 05:00Z: `sprk_enabled` true, statecode Active, modified 04:51:17Z from the owner's account (already On when the main session went to switch it, so the main session wrote nothing). Its Work Items return at the next re-evaluation (02:30Z nightly or an owner-approved `POST /api/admin/jobs/{jobId}/trigger`). Also checked 04:42Z dev BFF ef0c566d2c (uac-r2): healthz 200, no Signals/ontology errors; `RoutingConsumerTypeHealthCheck` AI catalog drift is pre-existing since 2026-11-23 12:29Z, not ontology.

## 2026-11-25 04:10Z — read-only check: nightly close of the switched-off POL-MATTER-NOBUDGET (spaarkedev1)

- Main session, Web API GETs only (az CLI token; nothing written). Dev BFF at the time: `20129e985c` (contains task 204's paged policy read; not yet 208-210).
- **Result: PASS.** The rule (Off since 2026-11-24 02:58:50Z, statecode Active) has **0** open Signals (183 before). **183** Signals closed with resolution type PolicyRetired, all at 02:30:39-02:30:40Z 2026-11-25, each with `resolvedon` = `sprk_lastevaluated` (D-120). No other policy's Signal was closed PolicyRetired. One other resolution tonight: an "Open task coming due" Do item, Condition Cleared at 02:30:05Z (normal). Billing items untouched. 135 open Signals remain on other policies.
- App Insights 02:29-03:06Z: no warning or error from the Signals job (no "could not be read" / truncation errors), so the paged policy read ran clean.
- Switching the rule On again would re-raise them (D-32).

## 2026-11-24 22:02Z — dev write: #3063 re-check after task 207 (dev BFF `20129e985c`, live 21:36:18Z by uac-r2 on owner go)

- **Owner go:** "Yes, run it" (2026-11-24, chat), answering whether to run the #3063 reproduction now.
- **What was written** (Console Worklist, product path, Claude in Chrome): POL-MATTER-NOBUDGET item on "New Matter Created in Word Add-in 10-3-2026" (rule is Off; the item would have closed at tonight's pass). Create budget skipped; Assign Task to the same contact as the 14:40Z and 15:21Z runs, email notification on; no next steps. Result: task `3f2c3db8-51e7-4147-9fd8-7e1c24988075` (team-owned), Decision Record `e7aa6ab6-52e8-f111-84ea-00224829aef9`, the item closed (183 left for the rule).
- **Result: PASS.** The commit showed the new task 207 sentence: "The task was assigned, but no email was sent: the assignee's user account is set up for administration only and cannot use the app." No email activity created since 22:02Z (read back). Nothing else written.

## 2026-11-24 15:21Z — dev write: one Assign Task decision to reproduce #3063 (DI-171)

- **Owner go:** "Yes, reproduce it" (2026-11-24, chat), answering whether to run one Assign Task decision on dev with the reason captured.
- **What was written** (Console Worklist, product path): POL-MATTER-NOBUDGET item on "Commercial matter" (rule is Off; the item would have closed at tonight's pass). Create budget skipped; Assign Task to the same contact as the 14:40Z run (picked by its email in the lookup), email notification on; no next steps. Result: task `887c91df-b9a5-47ae-b308-81582a6cdbf8` (team-owned), Decision Record `0c88e1b7-1ae8-f111-84ea-002248359bb2`, the item closed (184 left for the rule). Same warning as before: "The task was assigned, but no email was sent: the assignee does not have access to this record." No email sent; nothing else written.
- **Reason captured** (App Insights, operation `6d9b3d8e525c69eea462b213f8e11b0c`): `RetrievePrincipalAccess` for the assignee's linked user on the new task, asked app-only AS that user (impersonated), answered **403** with an access-denied code, read as rights `None`; gate line: "[ASSIGN-TASK-NOTIFY] … no email, the user cannot read the task." The same question asked without impersonation answers Read (mcp-r1, earlier). The user is Administrative access mode, unlicensed, no roles of its own; its only role comes through its BU team.
- **Main session did not** run the impersonated call itself (blocked by this session's permission rules; not worked around).

## 2026-11-24 ~05:35Z — check: task 206 on dev (dev BFF `0362599b94`, deployed by uac-r2 on owner go, live ~05:21Z)

- Main session, Claude in Chrome, read-only (nothing clicked beyond tabs; nothing saved). Console Worklist and Ontology admin → Rules load on the new build; all 6 rules listed with their lane, On/Off, version, open items and action rate; POL-MATTER-NOBUDGET still Off (187 open until the nightly pass).
- Not exercisable on dev without test data: no stored plan on dev is refused, so the new DecisionPlanRefused log and `ontology.decisionplan.refused` count on the admin path cannot fire; the three authoring sentences (PlanMalformed, UnknownAction, nextSteps misplacement) are unreachable from the wizard, which builds plans from its own choices (only a direct `POST /authoring/validate` reaches them). Both are covered by 206's unit tests; no further dev check planned.

## 2026-11-24 ~03:20Z — check: task 203 wording on dev (dev BFF `996928732e`, deployed by uac-r2 on owner go)

- Main session, Claude in Chrome, read-only (wizards opened and cancelled; nothing saved or recorded). All task 203 strings PASS: table display names in the rule wizard; "Choose at least one action."; "where the budget is active"; Assign Task "the person you choose"; Worklist summary names two lanes only. Gap outside scope filed: DI-169 #3040 (column logical names).
- 206 (#3035) is not in this build. 205 measurement on dev waits for an owner go (an 18-item row decision closes real items).

## 2026-11-24 02:58Z — live change: POL-MATTER-NOBUDGET switched Off on dev (spaarkedev1)

- **Owner go:** "Switch it off" (2026-11-24, chat), answering how to clear the Worklist (192 items, 186 of them this rule: one per test matter with no budget); owner added "and then we can switch it back on if we want to run this particular rule".
- **How:** Console → Ontology admin → Rules → POL-MATTER-NOBUDGET → On/Off switch to Off (the product path; no direct Dataverse write). Read back: `sprk_enabled` false, statecode Active, modified 02:58:50Z.
- **Effect:** 187 open Signals of the rule stay open until the next nightly `SignalReevaluationJob` pass (02:30 UTC 2026-11-25), which closes them as PolicyRetired (D-170). The 6 BILL-SYSTEM-SUBMISSION Decide items and the Do-lane items are untouched.
- **Switching back On** (Ontology policy, D-32) re-raises an item for every matter that still has no budget at the next pass.
- **Next:** main session checks the open count after 02:30 UTC 2026-11-25 (expect 0 for this rule).

## 2026-11-24 ~00:20–00:58Z — task 202 follow-up: five more code pages to dev (spaarkedev1), master `33d7c6a6ad` (record family: `56c8acc0e9`)

- **Owner go:** "Yes deploy; we also need to address communication reconciliation being on master" (2026-11-23, chat; answering whether to deploy the other code pages that bundle the changed SprkModal from task 202).
- **Source:** detached worktree `C:\wtdep202b` at `33d7c6a6ad` (contains 202 and its follow-up). Shared libs built in the pcf-deploy order (Auth, SdapClient, UI.Components); each page built with `rm -rf dist node_modules/.vite .vite`, `npm install --legacy-peer-deps`, `npm run build`.
- **No tenant-wide publish.** PATCH of the web resource content by id, then one `PublishXml` naming only those four ids. No BFF, PCF, data, schema, role or Azure change; no other record written.
- **Deployed (4), D-126 clobber check passed for each.** Method: live content snapshotted, every string literal (JS parsed with acorn, not a regex) compared with the build; live re-read just before the PATCH and its SHA-256 equalled the snapshot. Read-back: API content and served `/WebResources/…` SHA-256 equal the build for all four.
  - `sprk_createinvoicewizard`: live `1b573c092174` → **`bed61a230ffd`**. Live-only strings 0 (build adds the corrected-invoice flow: "Correction note", "Submit corrected invoice", …).
  - `sprk_findsimilar`: live `8badde617b75` → **`a04b8ee5c512`**. Live-only 0.
  - `sprk_speadmin`: live `4131a3d6708e` → **`d2ddf7e3b714`**. Live-only 0.
  - `sprk_alldocuments`: live `97ceebf58461` → **`9ad51a1240bd`**. Live-only 0.
- **`sprk_recordfamily` deployed in a second pass** (master had moved to `56c8acc0e9`, which contains `4d24082a95` and the 202 follow-up `738648c7fb`; fresh worktree `C:\wtdep202c`, libs and page rebuilt). The first pass stopped on one live-only string: "This update includes the Assigned To fields. Changing them can change who has access to a record." Master reworded it on purpose in `4d24082a95` (2026-11-08, field-mapping 032b-1 review) to "…On records where these fields grant access, changing them can change who has access."; the coordinator confirmed the wording and told me to accept that one string only. The re-run clobber check had no other live-only string. Live re-read before the PATCH equalled the snapshot. Live `bd4e6b52222b` → **`08eff62f8456`**; API content and served `/WebResources/…` SHA-256 equal the build. `PublishXml` named that one id.
- **NOT deployed, investigated only: `sprk_communicationreconciliation`.** Live `990d4a367670`, last modified 2026-10-14T03:00:14Z; master build `a2a1ab60009c`, 50,454 bytes larger. Live-only strings (7 literals, each found in master history): "Link Invoice" (removed by `f10ded91cc`, 2026-11-03, ebilling-r1 task 118; the PCF side by `450fb52753`), the three "[CommunicationConnections] Nav-prop discovery …" lines and the "Verify the Host Entity input matches…" text (consolidated into the shared PolymorphicResolver by `bf5a1975ea`, 2026-11-18, #2911), "DataGrid configuration could not be resolved." (`6a907a5cd4`, 2026-11-22, #2971), and the React key prefix `fg-` (`9d08576e63`, 2026-11-23, #3000). The build adds 85 user-facing strings (the Submit Invoice flow). Live is a pre-2026-10-14 build never redeployed; nothing in live is outside master.
- **`sprk_communicationreconciliation` deployed in a third pass (~01:05–01:13Z).** Owner go: "Yes, deploy it" (2026-11-23, chat, relayed by the main session; it answered whether to deploy communication reconciliation from master given that live is a 2026-10-14 build and master replaces "Link Invoice" with "Submit Invoice"). Source: fresh detached worktree `C:\wtdep202d` at master `57a68b06c5` (libs built in order Auth, SdapClient, UI.Components, Communication.Components; page built with caches cleared). Live `990d4a367670` (modified 2026-10-14T03:00:14Z) → **`a2a1ab60009c`** (1,528,454 → 1,578,908 bytes). D-126 clobber check (acorn string literals, live vs build) found exactly the 7 accepted live-only literals and no other: "Link Invoice" (`f10ded91cc`); the three "[CommunicationConnections] Nav-prop discovery …" messages and "Verify the Host Entity input matches a real logical name…" (`bf5a1975ea`); "DataGrid configuration could not be resolved." (`6a907a5cd4`); the `fg-` key prefix (`9d08576e63`). Live re-read just before the PATCH still `990d4a367670`. PATCH by id (204), then one `PublishXml` naming only that id (204). Read-back: API content and served `/WebResources/sprk_communicationreconciliation` SHA-256 both equal the build (`a2a1ab60009cb805…`). No other Dataverse write.
- **Cleanup:** `C:\wtdep202b` and `C:\wtdep202c` removed with `Remove-WorktreeSafe.ps1`; `C:\wtdep202d` removed the same way after the third pass.
- **Main-session check (owner's Chrome, 2026-11-24 ~01:20Z):** all six served `/WebResources/` contents equal the builds above (createinvoicewizard, findsimilar, speadmin, alldocuments, recordfamily with the new access wording, communicationreconciliation with "Submit Invoice" and no "Link Invoice"). Email Review (sitemap) opens the reconciliation page with the new bundle and lists the Needs Review rows; no console error after load (tracking began after load). Nothing clicked or saved.

## 2026-11-23 ~20:40–21:55Z — task 202 (SprkModal focus return) to dev (spaarkedev1), master `9d08576e63`

- **Owner go:** "yes await CI and task 202 check and deploy" (2026-11-23, chat).
- **Source:** detached worktree `C:\wtdep202` at `9d08576e63` (contains 202 `6311cd0a69` and follow-up `738648c7fb`). Shared libs built in the pcf-deploy order; builds one at a time, caches cleared.
- **Console:** auto-deploys; not part of this job.
- **State after the session restart:** the first run was stopped before any import. Dev still held the previous deploy's versions and every code page its 16:03Z content, except `sprk_communicationconversationpage.html`: someone else deployed it at 20:52Z, and its live content is byte-identical to the fresh build of master (it already carries 202), so it was not redeployed.
- **No tenant-wide publish.** PCFs via `Import-SolutionScoped.ps1` (no `--publish-changes`); code pages by `Deploy-WizardCodePages.ps1` (only the 8 wizard dists present, the rest skip) and by PATCH plus `PublishXml` naming only the four ids. No BFF, data, schema, role or Azure change.
- **PCFs** (versions on master verified, not bumped again; every dev old version was a master version, so nothing clobbered). Each: `Invoke-PcfBuildProd.ps1` judged by output, fresh `out/` copied into Solution, `pack.ps1`, solution version equals ZIP `<Version>`, importjob progress 100, served `cc_…/bundle.js` SHA-256 equals the build:
  - CommunicationActionsSolution 1.3.25 → **1.3.26** (`5310a7ec4bf0`).
  - CommunicationConversationPanelSolution 1.18.6 → **1.18.7** (`65a1d0413902`).
  - SpaarkeSemanticSearch 1.1.92 → **1.1.93** (`e23de03b9ff4`).
  - TrackingFieldTrioSolution 1.0.67 → **1.0.68** (`63406a99c0dc`); its build writes `out/controls/` directly (no control subfolder).
  - SpaarkeRelatedDocumentCount 1.21.7 → **1.21.8** (`9458360af37c`).
  - CommunicationAttachmentsSolution 1.3.4 → **1.3.5** (`3cc2ca86b092`).
- **Other PCFs that import `@spaarke/ui-components`** (built, compared with dev's served bundle; none deployed, none bumped, none bundles SprkModal): identical to dev: RecordHeader, RegardingResolver, ScopeConfigEditor, CommunicationConnections. Differ from dev for reasons unrelated to 202 (no SprkModal in the bundle): CommunicationTimeline, CommunicationTimelineRegarding, MatterHeader, DocumentRelationshipViewer, CommunicationMessageActions, UpdateRelatedButton. VisualHost does not build on master (TS error in `Spaarke.Visuals/src/components/LineChart.tsx(9,88)`, not caused by 202); it imports only `cleanGuid` and `themeStorage` from ui-components, so it carries no SprkModal.
- **Code pages (12 deployed + 1 already current), D-126 clobber check passed for each** (no live user-facing string missing from the build; live re-read just before deploy equalled the snapshot). Read-back: API content and served `/WebResources/…` SHA-256 equal the build for all 13.
  - `Deploy-WizardCodePages.ps1`: create matter (`8a10008bcd83`), project (`16374a3b424d`), event (`972384bf780c`), todo (`fec6fb953803`), work assignment (`02a824e900b5`), report card (`0b0b550c68bb`) wizards; `sprk_summarizefileswizard` (`7d6598ea4e50`); `sprk_documentuploadwizard` (`bf9a86137d46`) (+ unchanged `sprk_wizard_commands`).
  - PATCH by id + `PublishXml` of those four ids: `sprk_smarttodo` (`616c3c0aefa0`), `sprk_emailpage` (`a6656b5cc434`), `sprk_dailyupdate` (`161faab4eb7e`), `sprk_documentrelationshipviewer` (`1634ad42b86a`).
  - Already current, not redeployed: `sprk_communicationconversationpage.html` (`b079135d939a`).
- **Not deployed, and now carrying changed SprkModal code on dev (needs an owner decision; not in the 13):** `sprk_createinvoicewizard`, `sprk_communicationreconciliation` (also differs from live by ~50 KB and lacks the live string "Link Invoice", so check before any deploy), `sprk_findsimilar`, `sprk_recordfamily`, `sprk_speadmin`, `sprk_alldocuments`. Built, no SprkModal in the bundle: `sprk_communicationspage.html`, `sprk_eventdetailsidepane.html`, `sprk_semanticsearch`. Not on dev: RuleReview, InvoiceReview, CommunicationPage.
- **Bundle record:** chore PR #3021 commits the six rebuilt Solution `bundle.js` files (not merged).
- **Dev focus checks:** main session.

## 2026-11-23 ~15:31–16:04Z — tasks 199 + 200 (lookup focus return) to dev (spaarkedev1), master `973d72b67e`

- **Owner go:** "Wait for 200 - continue working on 200" (2026-11-23, answering "deploy 199's controls now or with 200's").
- **Source:** detached worktree `C:\wtdep200` at `973d72b67e` (contains 199 `1e6ee676d7` and 200). Shared libs built in the pcf-deploy order; builds one at a time, caches cleared.
- **Console:** `deploy-spaarke-ai.yml` succeeded for `973d72b67e` (14:55Z push); not touched by hand.
- **No tenant-wide publish.** PCFs via `Import-SolutionScoped.ps1` (no `--publish-changes`); code pages published by `PublishXml` naming only those web resources. No BFF, data, schema, role or Azure change.
- **PCFs** (`Invoke-PcfBuildProd.ps1` judged by output; fresh `out/` copied into Solution before `pack.ps1`; every dev old version was a master version, so nothing clobbered). All importjob progress 100; served `cc_…/bundle.js` SHA-256 equals the build:
  - CommunicationActionsSolution 1.3.23 → **1.3.25** (`d2c1717ae1dd`); one transient DNS failure before import, version re-checked, retried.
  - TrackingFieldTrioSolution 1.0.65 → **1.0.67** (`f61111983284`).
  - SpaarkeSemanticSearch 1.1.90 → **1.1.92** (`27f118fb0135`).
  - RecordHeaderPcf 1.1.12.0 → **1.1.13.0** (`afadcc8f81c3`).
  - RegardingResolverSolution 1.6.4 → **1.6.5** (`6a0aeb09276a`).
  - CommunicationConversationPanelSolution 1.18.5 → **1.18.6** (`f11e2f6e6180`).
- **Code pages (13), D-126 clobber check passed for each** (no live user-facing string missing from the build, except DailyBriefing's "Critical today", removed on purpose by task 062 `94ab2967d4`). Read-back: API content and served `/WebResources/…` equal the build SHA-256 for all 13.
  - `Deploy-WizardCodePages.ps1`: create matter, project, event, todo, work assignment, report card wizards; `sprk_summarizefileswizard`; `sprk_documentuploadwizard` (+ unchanged `sprk_wizard_commands`).
  - PATCH by id + `PublishXml` of those ids: `sprk_smarttodo`, `sprk_emailpage`, `sprk_dailyupdate` (live copy dated 2026-10-10, so it also brings ~6 weeks of master changes the Console already runs), `sprk_communicationconversationpage.html`, `sprk_documentrelationshipviewer`.
  - Not deployed: built but not carrying the changed modules (`sprk_createinvoicewizard`, `sprk_communicationspage.html`, `sprk_communicationreconciliation`, `sprk_findsimilar`, `sprk_recordfamily`, `sprk_eventdetailsidepane.html`, `sprk_speadmin`, `sprk_alldocuments`, `sprk_semanticsearch`); not on dev, not created (RuleReview, InvoiceReview, CommunicationPage).
- **Bundle record:** chore PR #2995 commits the six rebuilt Solution `bundle.js` files (auto-merge, squash).
- **Not fixed by this deploy:** the nine triggers outside `@spaarke/ui-components` (DI-163 #2985).
- **Dev focus checks:** see `notes/task-185-notes.md` (main session, 2026-11-23).

## 2026-11-07 — ACME upgraded to SpaarkeMaster 1.3.0.0 (owner go given directly in this session)

- **Publish:** SpaarkeMaster 1.3.0.0 published from master `d53d67f604` (`publish-dataverse-solutions-manifest.yml`; dry run first, then publish). The store's `latest` is now 1.3.0.0. ebilling confirmed its pending field-security lock targets 1.3.0.1.
- **Import:** customer-provisioning cannot act on a relayed go, so ontology ran it. `Import-SpaarkeMasterPackage.ps1 -WhatIf` planned a staged upgrade 1.2.3.1 → 1.3.0.0 (managed); the real run completed in ~49 min, and the read-back shows only SpaarkeMaster 1.3.0.0 managed. Components that 1.3.0.0 removed had no data on ACME (checked by customer-provisioning beforehand).
- **Post-checks:** `Test-RolePrivilegeExpectations.ps1` against `spaarkemaster-1.3.0.0.json` passed for all 7 Spaarke roles. The second ontology writer field-security profile now exists, and the stamp's writer identity was added to it (read back). The service roles' holders are application users only. No role was added to the default team (#2618). `/healthz` returned 200.

## 2026-11-06 — ACME: ontology writer identity provisioned (#2605); dev UAT test data for 160/161

- **ACME (owner go given directly in this session; customer-provisioning could not apply it from theirs):** created the stamp's ontology writer identity, attached it to the BFF App Service (production and staging), set the writer app setting on both, and created its Dataverse application user in the customer business unit with the ontology service role and the writer field-security profile. Every step was read back; the role's holders are application users only. The BFF restarted; `/healthz` returned 200 afterwards.
- **Pending on ACME:** the second writer profile does not exist until SpaarkeMaster 1.3.0.0 (upgrade awaiting the owner in customer-provisioning's session). Customer-provisioning's #2605 step adds it, and its bicep adopts the identity. Identifiers are in customer-provisioning's ACME run log, not here.
- **Dev test data (UAT round 3, owner asked):** two `zz-` inbound communications classified as a fee or scope change, on MAT-34929-0040 (no budget) and REAL-2026-123456.01 (has a budget). The nightly evaluator (02:30Z) raises the "Fee or scope change, no budget revision" items; delete both rows after the owner's 160/161 checks.

## Task 111 - WizardShell consumer regression and deploy (2026-10-08)

Environment: **spaarkedev1** (https://spaarkedev1.crm.dynamics.com) only. Owner approval D-71 (2026-10-08). BFF and other environments untouched.
Build base: PR #1415 `feat/wizard-consumers-111`, head `be5ee3bf1`, 0 commits behind origin/master `23c359eaf` at deploy time.

### Deploys (all UTC, 2026-10-08)

| Surface | Method | Time | Result |
|---|---|---|---|
| sprk_spaarkeai (Console, incl. CreateAnalysisWizardWidget) | scripts/Deploy-SpaarkeAi.ps1 | 13:43 | Updated + published. Content byte-identical to dist/spaarkeai.html (5,910,332 B). Prior dev copy modified 2026-10-06 05:05Z |
| sprk_smarttodo | scripts/Deploy-SmartTodo.ps1 | 13:43 | Updated + published. Byte-identical (1,373,682 B). Prior: 2026-10-06 13:15Z |
| sprk_documentrelationshipviewer | scripts/Deploy-WebResourceInline.ps1 | 13:43 | Updated + published. Byte-identical (1,279,517 B). Prior: 2026-05-19 |
| External SPA (Power Pages `sprk-external-workspace`) | - | - | **NOT DEPLOYED** - see deviations |
| SemanticSearchControl PCF 1.1.82 (solution SpaarkeSemanticSearch) | build:prod via Invoke-PcfBuildProd.ps1; pack.ps1; `pac solution import --publish-changes` | 13:45 | Imported; dev solution now 1.1.82 (was 1.1.80). Note: `--publish-changes` publishes all customizations (PublishAll) |

PCF bundle: master source (1.1.81) 773,714 B -> this branch (1.1.82) 773,660 B (-54 B). Committed Solution bundle before: 770,149 B. Escalation trigger (growth) not hit.

### Regression rows (modal note 5.2) - live, light and dark, 100% and large

**NOT EXECUTED.** The session has no browser / UI automation tool (no Chrome or built-in browser MCP), and Dataverse SSO cannot be scripted. No row below has been verified live. Rows need a human (or a session with browser tooling).

| # | Row | Live result |
|---|---|---|
| 1 | CreateAnalysisWizardWidget (canary), SpaarkeAi | NOT VERIFIED live. Deployed + byte-verified; jest (CreateAnalysisWizardWidget 11/11) green |
| 2 | SmartTodo CreateTodoWizard | NOT VERIFIED live. Deployed + byte-verified |
| 3 | DocumentRelationshipViewer DocumentEmailWizard | NOT VERIFIED live. Deployed + byte-verified |
| 4 | external-spa DocumentUploadPage | NOT DEPLOYED, NOT VERIFIED |
| 5 | SemanticSearchControl PCF (preview -> Email stacked; bulk Email) | NOT VERIFIED live. Imported 1.1.82 |
| - | 8 embedded navigateTo wizard smoke opens | NOT VERIFIED live (embedded markup is locked by the characterization snapshot test, class hashes only changed) |

Dark-mode (ADR-021) check and Escape/close/finish checks: not executed live. Covered only by unit tests (explicit dismiss, snapshot).

### Expected user-visible changes to check when verifying
- Create Analysis wizard: 62vw x min(74vh,760px) (was 60vw x 70vh).
- SemanticSearch Email wizard: `lg` = min(1280px,94vw) x min(85vh,880px); height now capped at 880px on tall viewports.
- Wizard stepper hairline/ring widths now use strokeWidthThin/Thick tokens (visually same at 100%, scale with UI scale).

## 2026-10-08 - D-75: master 73d3b970e (PR #1429, task 106) to dev (spaarkedev1 / spaarke-bff-dev)

Owner decision D-75, dev only. Deployed from a fresh detached worktree at origin/master = `73d3b970e0077beed39be84c4675f9bf7bb4de67`.

Pre-check: dev BFF was running `7bae5950f` (assembly informational version; deployed 16:57Z), an ancestor of master (master = 7bae5950f + #1429). Not newer, so no STOP.

| Surface | Result (UTC) |
|---|---|
| BFF `spaarke-bff-dev` | `scripts/Deploy-BffApi.ps1`, 17:10-17:12Z. Package 36.25 MB. 4 critical files SHA-256 verified; /healthz Healthy; CORS check passed. Deployed DLL carries +73d3b970e. |
| `sprk_spaarkeai` (Console) | `Deploy-SpaarkeAi.ps1`, 17:19:09Z, PublishXml for that web resource only. Byte-verified against dist (5920196 B). |
| `sprk_smarttodo` | `Deploy-SmartTodo.ps1`, 17:19:33Z. Byte-verified (1373816 B). |
| `sprk_dailyupdate` | `Deploy-DailyBriefing.ps1`, 17:19:17Z. Byte-verified (1553914 B). |
| LegalWorkspace | NOT deployed: delivered as a custom page/solution (`Deploy-LegalWorkspaceCustomPage.ps1` imports a solution + publish-all), forbidden by D-75 scope. Its task 106 changes (quickSummaryConfig, useActivityFeedFilters, queryHelpers) are date-filter reads. |
| External SPA | NOT deployed (separate surface, not in scope). |

Live verification: `POST /api/v1/child-records/sprk_todo` with a user token (az CLI, api://1e40baad...) body `{"sprk_name":"zz-075-duedate-check","sprk_duedate":"2026-10-15"}` returned 201; Dataverse stored sprk_duedate = 2026-10-15; row deleted (204), zero zz-075- rows remain. External To Do routes need an external-user token: not testable here.

Build notes: fresh worktree needed `npm install --legacy-peer-deps` in the three solutions plus `src/client/shared/Spaarke.UI.Components` (dompurify unresolved otherwise). SpaarkeAi `build:ribbon` step fails in a clean worktree (`@spaarke/sdap-client` unresolved); the HTML artifact is produced before that step and the ribbon is not part of the web-resource deploy.

Still needs a human in the browser: SmartTodo quick-add with a due date; Daily Briefing "Add to To Do"; Console To Do widget add/complete; external app To Do create with a due date and Mark complete/incomplete (also needs the external SPA built/deployed if its client change is wanted: web-api-client.ts, SmartTodo.tsx); LegalWorkspace To Do date filters unverified until its solution is deployed.

## 2026-10-08 - Task 121: which live surface serves LegalWorkspace code (read-only, spaarkedev1 only)

No import, no web-resource write, no publish of any kind was run. Read-only repo and Web API GETs (az CLI token) only.

### Import graph (repo)
`src/solutions/SpaarkeAi/vite.config.ts` (lines 62-66, 149-157, 232-243) aliases/transpiles `../LegalWorkspace/src` and the `@spaarke/legal-workspace` barrel (`src/client/shared/Spaarke.LegalWorkspace/src`, re-exports `LegalWorkspaceApp`). `SpaarkeAi/src/components/workspace/WorkspacePane.tsx` and `main.tsx` import `LegalWorkspaceApp`; `LegalWorkspaceApp` -> QuickSummaryRow -> `quickSummaryConfig.ts` -> `services/queryHelpers.ts`; `ActivityFeed` -> `useActivityFeedFilters.ts`. All three 106 files are reachable from the Console bundle. `git diff 73d3b970e^1 73d3b970e -- src/solutions/LegalWorkspace`: quickSummaryConfig.ts and queryHelpers.ts changed runtime code (`formatDateOnly(new Date())` replaces `now.toISOString()` / UTC-midnight ISO); useActivityFeedFilters.ts changed COMMENTS ONLY (no runtime effect, nothing to verify live).

### Live sprk_spaarkeai (webresourceid 5206a442-3451-f111-bec7-7ced8d1dc988, modifiedon 2026-10-08T17:19:09Z, 5,920,196 B decoded)
Carries both runtime changes. Minified bundle contains `case ar.Overdue:return\`sprk_duedate lt ${sE(new Date)} and statuscode eq 1\`` and `...(statuscode eq 1 or statuscode eq 659490001) and sprk_duedate lt ${e}` with `e=sE(new Date)`; `sE` is `getFullYear()-pad(getMonth()+1)-pad(getDate())` (local calendar date). The old forms (`setUTCHours(0,0,0,0)` + `toISOString()` in the `sprk_duedate lt` filters) are absent. Deviation: step 1's clean-worktree vite build at 73d3b970e was not run; the live bundle's distinct template strings are the stronger evidence, and D-75 already byte-verified the deployed content against its dist. The escalation trigger (Console lacks the changes) did NOT fire.

### Other surfaces
| Item | Result |
|---|---|
| canvasapps `sprk_LegalOperationsWorkspace` (and any name/displayname containing "Legal") | **Does not exist** (47 canvas apps listed; none match) |
| solution `SpaarkeLegalWorkspace` | Exists, unmanaged, v1.0.1, modifiedon 2026-02-18. Contains ONE component: customcontrol `sprk_Spaarke.LegalWorkspace` v1.0.1 (modifiedon 2026-02-18). Web resource `cc_Spaarke.LegalWorkspace/bundle.js` (2026-02-18) is its bundle |
| webresource `sprk_corporateworkspace` (8b7e8863-020d-f111-8342-7ced8d1dc988) | Exists, modifiedon 2026-07-07T16:40:38Z, 3,759,131 B, **OLD code** (UTC-midnight `toISOString()` filter, no `formatDateOnly`). Member of 7 solutions. Retired 2026-05-26 (OC-R4-05); orphaned |
| references to the above | Sitemaps of all 11 apps referenced by appmodulecomponents checked: none mention corporateworkspace or LegalOperations (Matter Management references sprk_spaarkeai, sprk_smarttodo, etc.). No systemform XML contains LegalWorkspace/corporateworkspace. No appmodulecomponent points at sprk_corporateworkspace or sprk_spaarkeai directly |
| repo: PCF source `src/client/pcf/LegalWorkspace` | Removed from master (commit 5557abaa80); `scripts/Package-LegalWorkspace.ps1` and `Deploy-LegalWorkspaceCustomPage.ps1` cannot build or find a ZIP |

### Conclusion
No LegalWorkspace deploy is needed: the 106 date filters are already live inside the Console (D-75). Deploy-LegalWorkspaceCustomPage.ps1 targets a Custom Page that does not exist and a PCF whose source is gone. Recommendation: RETIRE it (guard copied from Deploy-CorporateWorkspace.ps1) and apply the same to Package-LegalWorkspace.ps1. PENDING OWNER DECISION. Live UI check (step 6) still needs a human; checklist below.

### Step 6 checklist for a human (after 20:00 local, Console embedded workspace)
1. Create To Dos `zz-121-today` (due today) and `zz-121-yesterday` (due yesterday), owned by you, open status.
2. Quick Summary: overdue count includes zz-121-yesterday and NOT zz-121-today; Activity Feed Overdue filter agrees.
3. Repeat in dark mode (badges/filters themed).
4. Delete both rows; confirm `sprk_todos?$filter=startswith(sprk_name,'zz-121-')` returns 0.

### Task 121 - owner decisions D-82 applied (2026-10-08)
- Scripts: grep of origin/master found no caller of Deploy-LegalWorkspaceCustomPage.ps1 / Package-LegalWorkspace.ps1 (no workflow, skill, README or script); targets gone (PCF source removed in 5557abaa80; Custom Page absent live). DELETED both in PR #1455 (branch fix/legalworkspace-deploy-121, head 748106457d); LEGALWORKSPACE-RETIREMENT.md updated. Not merged.
- Orphan web resource DELETED from spaarkedev1 (owner-approved): `sprk_corporateworkspace`, id 8b7e8863-020d-f111-8342-7ced8d1dc988, modifiedon 2026-07-07T16:40:38Z, 3,759,131 B decoded, sha256 60f0e524711b7e755f4f45d67c8e0e3767d17d23b02dc389ecc2f29de5d12e35. Backup: scratchpad `sprk_corporateworkspace.backup.html`. DELETE returned 204; GET by id returns 404; name query returns 0 rows. No publish run.
- Live UI check (step 6) moved to the owner's checklist page; no zz-121- rows were created.
- Tenant-wide publish in other scripts/skills moved to task 130 (D-83).

### Task 129 - D-63 definitions + VisualHost 1.4.39 (2026-10-08, PARTIAL: awaiting owner approval)
- Inventory (read-only) and build done; see notes/129-finalduedate-definitions.md. No Dataverse definition edited, no import run, no publish of any kind.
- Build from a throwaway worktree of origin/master (C:\wt129) because this branch lacks #1413. Invoke-PcfBuildProd.ps1 succeeded; bundle 783,088 B, reports 1.4.39, 0 sprk_finalduedate strings. Zip: C:\wt129\src\client\pcf\VisualHost\Solution\bin\VisualHostSolution_v1.4.39.zip (250,670 B).
- Browser checklist after approval: zz-129-A (due in 3 days, final due in the past) and zz-129-B (due yesterday, final due in the future), open Task type, on a matter. Due Date Card List shows A with sprk_duedate and not overdue, B overdue; TASKS & EVENTS calendar places each on its sprk_duedate; "All Tasks Open 7 Days" lists A and B by sprk_duedate; Matter Tasks overdue count includes B not A; dark mode themed; delete both and confirm `sprk_events?$filter=startswith(sprk_eventname,'zz-129-')` returns 0.

### Task 122 - external SPA dev deploy (2026-10-08, owner-approved D-84; browser checks pending)
- Target: Static Web App swa-spaarke-external-spa-dev, https://green-dune-0c4f1221e.7.azurestaticapps.net (dev only; workflow unchanged; Power Pages path not used).
- Deployed SHA: 885d0c5f92c89bcb44fc01ad678a318ce835001f (origin/master; contains 23c359eaf/056 and 73d3b970e/106). Master unchanged between ship-list review and dispatch.
- Run: 37823351696, `gh workflow run deploy-external-spa.yml --ref master`, created 2026-10-08T18:19:12Z, finished success 18:30:21Z. Previous run 37741946955 (37d0c944c).
- Ships: 056 WizardShell in SprkModal (#1386); 106 To Do date-only (#1429); 098 event DateOnly (#1359); uac-r2 067 AccessGrantModal No Access list (#1434); spaarkeai SprkChat playbook opt-in (60ccc1b95, 414cfa9643); test-only timezone fixes.
- Local build/tests at the SHA before dispatch: vite build OK, SPA vitest 5 files / 43 tests pass.
- Verification: build emits unhashed names (assets/app.js), so compared content. Live assets/app.js is 1,343,276 B, sha256 begins 9a6ea229a62f17b9f6e0, identical to the local build of the same SHA (same size, same hash prefix; was 7ed8a75bfe2be008 before deploy). index.html references assets/app.js.
- Not done: live browser checks; #1428 stays open until the owner's checks pass (task 111 regression row 4 to be updated then).

Owner browser checks (dev external SPA, test data prefixed zz-122-):
1. Start a document upload (DocumentUploadPage wizard): Escape and a backdrop click must NOT close it; the x and Cancel must close it; no resize corner; light and dark both fully themed.
2. Create a To Do `zz-122-today` due today: it shows today's date and is not overdue. Mark it complete, then reopen it, no error.
3. Events calendar / dashboard dates fall on the correct day (not shifted by one).
4. Manage Access dialog shows the No Access list without error.
5. Sign-in works (a CIAM authority/client/audience error means stop and report).
6. Delete zz-122- To Dos; confirm none remain.

### Task 129 - applied under D-85 / D-86 (2026-10-08)
- Edited 2 views + 2 chart rows (before/after in notes/129-finalduedate-definitions.md); one PublishXml (entity sprk_event). Matter Tasks cardDescription fixed to `{overdue} overdue`.
- VisualHost: `pac solution import` without --publish-changes succeeded; served bundle only flipped after PublishXml of the two cc_Spaarke.Visuals.VisualHost web resources (bundle.js now 783,088 B, has 1.4.39). `customcontrols.version` still 1.4.38 (no scoped publish element for custom controls). No PublishAllXml.
- Stale-bundle guard: PR #1463 (f173e1b8f), not merged. C:\wt129 removal started.

## 2026-10-09 - D-89: task 120 (ISS-018) live steps, spaarkedev1 only - STOPPED at step 5 (two new defects)

| Step | Result (UTC) |
|---|---|
| Pre-check | dev BFF ran `d7fdcafc3` (ancestor of master; 31 commits behind). Not newer; proceed. |
| 1 BFF | Fresh detached worktree `C:\wt120d` at origin/master `e9f08b764` (PR #1461 + ADR-034 97d6e0be3). `pwsh scripts/Deploy-BffApi.ps1` 02:24:04-02:25:53Z. Package 36.33 MB; 4 critical files SHA-256 verified; /healthz Healthy; CORS OK. Deployed DLL InformationalVersion `1.0.0+e9f08b76490ac6527489c42e49c76fd4f815d669`; /healthz/dataverse 200. Console untouched (#1456 auto-deploy). |
| 2 D-80 audit | org isauditenabled=True (unchanged). `sprk_playbooknode` IsAuditEnabled False -> True (PUT 02:27:06Z), PublishXml for sprk_playbooknode ONLY 02:27:15Z, read back True. Attributes configjson/dependsonjson/executortype/isactive/name/outputvariable already audit-enabled. |
| 3 Sync (4) | `Deploy-NotificationPlaybooks.ps1 -Only 'Tasks Overdue','Tasks Due Soon','New Work Assignments','Matter/Project Activity Summary'`: -DryRun 02:27:29Z (4/4 OK), real 02:28:14-02:28:32Z, 4/4 OK, every node + playbook row read back equal to the definition. Records: `notes/task-120-records/*.before.json` / `*.after.json`. Docs/Emails/Events NOT synced (uac-r2 #1355). |
| 4 Alert | `az deployment group create -g spe-infrastructure-westus2 -n iss018-notification-alert ...` first attempt failed (Git Bash rewrote `/subscriptions/...` into a Windows path; nothing created); re-run with MSYS_NO_PATHCONV=1 02:29:47Z Succeeded. Rule `notification-playbook-total-failure-dev`: enabled, Sev 1, every 15 min / 1 h window, scope spe-insights-dev-67e2xz, action group ag-spaarke-oncall-dev (enabled, dev@spaarke.com). |
| 5 Live proof | zz-120 rows 02:32:31-02:33:05Z: matter fc04e4a8 (created by operator 1d02f31c, then owner = team "Spaarke" 09fbf21c), Task events 428e45bd (due 2026-10-06), 448e45bd (due 2026-10-10), work assignment 01af6abc, all team-owned -> only the fetchInGuids membership branch can match. Cleared sprk_lastrundate on the 4 synced playbooks (before: Overdue/Due Soon 2026-10-08 18:00:39/18:00:26, WA/MA 11:00:27/11:00:19 as returned by the Web API); triggered `POST /api/admin/jobs/notification-playbook-scheduler/trigger` 02:33:42Z, run 4d79e284 (correlation 51190a4bfc7c4789b3230ad060e4d268) completed 02:34:30Z **Failed**. **STOPPED.** |
| 6 Live test | Not re-run (stopped at step 5). |

Run 4d79e284 results: Matter Activity Failed 0/15; Tasks Overdue Failed 0/15; Tasks Due Soon PartialFailure 1/15; New Work Assignments PartialFailure 1/15; Emails/Docs/Events Skipped (not due). D-78 worked: Error traces "failed for every user" for MA and Overdue (02:33:55Z, 02:34:19Z), lastrundate not advanced, job run Failed; the alert KQL returns both rows (fires at next evaluation).

Per-user errors (App Insights, run window): 14 users x 4 playbooks "Create Notification ... Notification body is required" (Condition false but Create still runs); 1 user (operator) on Overdue/MA "priority 300000000 / 100000000 outside the valid range. Accepted 200000000, 200000001".

Delivered (appnotification, all to operator 1d02f31c only): Due Soon 7 (6 real + "Due soon: zz-120-due-soon task", regardingId 448e45bd, viaMatter.name "zz-120-matter (ISS-018 live proof)"), WA 1 ("New assignment: zz-120-work assignment", regardingId 01af6abc, viaMatter.name zz-120-matter). No zz-120 notification for any other user. Overdue and MA zz-120 not delivered (priority defect).

Cleanup 02:36Z: deleted 2 zz-120 notifications, 2 events, 1 work assignment, 1 matter; confirmed 0 zz-120 matters/events/work assignments/notifications. The 6 real Due Soon notifications stay (product output).

### D-91 pause (2026-10-09, spaarkedev1)
- Mechanism verified in code before the change: `PlaybookSchedulerJob.QueryNotificationPlaybooksAsync` (deployed master e9f08b764, lines 389-392) selects `sprk_playbooktype = 2 AND statecode = 0`; no `sprk_enabled` exists on that path. So `statecode` is the switch. sprk_analysisplaybook status pairs: Active 0/1, Inactive 1/2.
- Before (02:42:37Z): all 7 statecode=0 statuscode=1. Overdue/MA lastrun null (cleared for the D-89 proof, not advanced by D-78); Docs 2026-10-08 18:00:10; Emails 11:00:08; Events 18:00:19; Due Soon 2026-10-09 02:34:08; WA 02:34:30.
- Change (PATCH statecode=1, statuscode=2 only; names + type checked first), 02:42:39-02:42:40Z: Tasks Overdue 4369cab2, Matter/Project Activity Summary 24051c80, New Documents 29051c80, New Emails 2f46208e, New Events a4bc529c. No node edit, no publish (data row, nothing to publish).
- Read back (02:42:40Z): the five statecode=1 statuscode=2; Due Soon and WA unchanged (0/1). lastrundate values untouched.
- Next tick 03:00:00Z (run 99196f19, trigger Scheduled, Succeeded, 0.36 s): children = Tasks Due Soon (Skipped - not due) and New Work Assignments (Skipped - not due) ONLY; the five paused playbooks are absent (not queried). Due Soon / WA last ran 02:34Z and are daily, so their next real run is the first tick after ~02:34Z 2026-10-10.
- To resume a playbook: PATCH statecode=0, statuscode=1 (its sprk_lastrundate decides when it is next due).

### D-100 retire (2026-10-09, spaarkedev1)
Owner D-100: retire the notification playbooks (the Daily Briefing does not read appnotification; they only fed the model-driven bell). Switch = statecode (scheduler selects sprk_playbooktype = 2 AND statecode = 0, verified for D-91).
- Before (04:14:57Z): Tasks Due Soon 77f77aa5 statecode=0 statuscode=1 (lastrun 2026-10-09 02:34:08); New Work Assignments be7874be 0/1 (lastrun 02:34:30). The other five already 1/2 (D-91).
- Change: PATCH statecode=1, statuscode=2 (name + type checked first): Tasks Due Soon 04:14:58Z, New Work Assignments 04:14:59Z. Nothing else written (no node, alert, repo or code change; lastrundate untouched).
- Read back (04:14:59Z): all 7 notification playbooks statecode=1 statuscode=2 - Matter/Project Activity Summary, New Documents, New Emails, New Events, New Work Assignments, Tasks Due Soon, Tasks Overdue.
- BFF process restarted between 04:15Z and 04:45Z (in-memory run history empty); same build still running (`1.0.0+e9f08b764`, no new deploy - last OneDeploy 02:24:46Z).
- Next tick 05:00:00Z: run 1e29021b, trigger Scheduled, Succeeded in 0.37 s, processedItems=0, children=[] -> no notification playbook queried or run.
- Left as is (task 131 / owner): alert rule notification-playbook-total-failure-dev (no new Error traces can occur), node rows, repo JSONs, code, C:\wt120d.

## 2026-10-09 - D-104(a): delete the notification alert rule (spaarkedev1 subscription, main session)

- Before (11:37Z, `az monitor scheduled-query show`): `notification-playbook-total-failure-dev` in `spe-infrastructure-westus2`, enabled, severity 1.
- Action: `az monitor scheduled-query delete -g spe-infrastructure-westus2 -n notification-playbook-total-failure-dev --yes` at 2026-10-09T11:37:11Z.
- After: `show` returns `ResourceNotFound`. The bicep that created it is deleted by PR #1493 (task 131), so no deploy recreates it.

## 2026-10-09 - D-108: writer role grants (spaarkedev1, main session)

Spaarke Ontology Service (root copy `b1fb7ee0-bfbe-f111-aaaf-0022482913fc`): 46 -> 50 privileges at 15:04:10Z (`AddPrivilegesRole`, HTTP 204): Append budget revision, AppendTo budget, AppendTo User, Assign budget revision, all Global. Before/after read back with `RetrieveRolePrivilegesRole`: only those four added. Details: notes/security-roles.md.

## 2026-10-09 - D-109: Read on budget revision (spaarkedev1, main session)

Spaarke Basic User +`prvReadsprk_BudgetRevision` Deep (16:06:59Z, 648 -> 649). Secure Record Owner +`prvReadsprk_BudgetRevision` Basic via `Set-SecureRecordOwnerRolePrivileges.ps1` (-Apply 28 -> 33, SharePoint four stripped -> 29, -Verify PASS), negative control 403 before, positive control 201 x2 after (probes deleted). Details: notes/security-roles.md.

## 2026-10-10 - Repair the triage-email Action prompt (spaarkedev1, main session; owner approved)

- **Why:** task 074's recall run failed at 21.8%. The `sprk_analysisaction` row `triage-email` (`c1fa96bf-2697-f111-b8dc-7ced8ddc4a05`, last modified 2026-09-29T18:07:46Z) had 33 values replaced by PowerShell `ConvertTo-Json` artefacts (`{"Length": N}` / `{"Count": N}`): all 9 `instruction.constraints`, the 5 `metadata.tags`, and fields in the examples. `PromptSchemaRenderer` fell back to flat text, so the task-072 tie-breaker guidance never reached the model (#1584).
- **What:** PATCH `sprk_systemprompt` = the repo mirror `infra/dataverse/actions/triage-email.action.json` minus the six deploy-row scalars and every `$comment*` key (the original deploy shape). Before writing, every non-corrupt value in the live row was verified byte-identical to the mirror, and every damaged string's `Length` matched the mirror text.
- **Read-back:** 2026-10-10T13:33:08Z, identical to the repaired document; 9 string constraints; 0 Length/Count objects. A scan of all 79 `sprk_analysisaction` rows found no other row with the artefact.
- **Backup** of the corrupt row: session scratchpad `triage-fix/live-row-backup.json`.
- **Owner of the row:** the email project (email-communication-intelligence); told on #1584.

## 2026-10-10 - D-110: AppendTo on AI search index for Spaarke Core User (spaarkedev1, main session)

- **Why:** task 046 live proof (#1609 notes §F.1, issue #1607): ordinary users holding Create on `sprk_workassignment` (Spaarke Core User, Deep) could not create a work assignment when their business unit names an AI search index — the wizard binds `sprk_AI_Search_Index` and the role had Read but not AppendTo on `sprk_aisearchindex` (UserOwned). Same bind in the Matter/Project/Event/Invoice wizards. Needed for Assign Work as a decision next step (043/046).
- **What:** `AddPrivilegesRole` on the root **Spaarke Core User** (`75e1b627-2ab6-f111-aaad-0022482913fc`): `prvAppendTosprk_AISearchIndex` at **Deep** (matching its Read). Standing approval D-110 (CRUD-class privilege on Core User for users to work).
- **Read-back:** 743 → 744 privileges; exactly one added (`748d407e-3d88-4ba4-86bc-1245bbe00862`, Deep); none removed or changed. Repo role XML updated to match.

## 2026-10-10 - Task 074 D-49: write run 4 recall to the triage category rows (spaarkedev1, fix round for PR #1585)

- **Why:** 074 acceptance criterion: each measured category row holds measured recall, set size and date. The rows still held run 2 values.
- **What:** PATCH (`If-Match: *`) on `sprk_triagecategory` `8b62dd84-1fbc-f111-aaaf-3833c5e9614d` (Fee / rate change) and `8d62dd84-1fbc-f111-aaaf-3833c5e9614d` (Scope / budget change) at 2026-10-10T21:18Z, HTTP 204 each: `sprk_measuredrecall`, `sprk_labelledsetsize`, `sprk_recallmeasuredon` only. `sprk_recallmeasuredon` is DateOnly, written as `2026-10-10`. Guidance and every other column untouched.
- **Before (read back first):** Fee 25.93 / 92 / 2026-10-10; Scope 39.29 / 92 / 2026-10-10 (run 2, as expected).
- **After (read back):** Fee **88.89** / 92 / 2026-10-10 (`modifiedon` 21:18:20Z); Scope **89.29** / 92 / 2026-10-10 (`modifiedon` 21:18:21Z). Strict per-category recall from run 4 (24/27, 25/28).

## 2026-10-15 - Task 035: BFF + evaluator deployed to dev (spaarke-bff-dev); verification, alerts, report-only runs

Dev only. Deploy approved by the owner (D-138); the alert deploy is an Azure change approved under D-138 as part of 035. No Dataverse writes in this section: every run below is read-only (GETs, admin-jobs reads, App Insights queries).

### Deploy outcome (done by the main session)

- Built and deployed from **master `f292ad119`** with `scripts/Deploy-BffApi.ps1` to `spaarke-bff-dev` (`rg-spaarke-dev`) at about 05:00Z.
- Package 37.1 MB. All 4 critical files matched by SHA-256. `/healthz` 200. Signed-in `GET /api/v1/signals/worklist` 200. `/healthz/dataverse` 200.
- **Publish-size delta: zero by construction.** The deployed branch was master itself, so "branch vs a fresh master build" compares master with master. The per-task deltas were measured in each task's PR (CLAUDE.md section 10 bullet 4). Absolute 37.1 MB (below the 55 MB review and 60 MB hard-stop thresholds).
- The branch was master (0 behind). Another project (R3) may redeploy its own branch build over `spaarke-bff-dev` at any time; that is expected and does not invalidate this record.

### Schema pre-flight (step 3.5), passed 2026-10-14

On the target environment (spaarkedev1): `sprk_signal.sprk_regardingrecordtype` and `sprk_decisionrecord.sprk_regardingrecordtype` are both **Lookup to `sprk_recordtype_ref`**, matching the repo solution source; `sprk_decisionrecord` carries all 14 `sprk_Regarding*` attributes from task 140. The BFF was not deployed ahead of its schema.

### Criterion 83: the Signal re-evaluation job is registered (read 2026-10-15 04:47Z, signed in)

`GET https://spaarke-bff-dev.azurewebsites.net/api/admin/jobs` (`JobsEndpoints.cs`, `RequireAuthorization("SystemAdmin")`; token from `az account get-access-token --resource api://1e40baad-e065-4aea-a8d4-4b7ab273458c`) returned 200 with the registry. `GET /api/admin/jobs/signal-reevaluation/status`:

```
{"jobId":"signal-reevaluation","displayName":"Signal Re-evaluation","enabled":true,"cronSchedule":"30 2 * * *",
 "lastRunStartedOn":null,"lastRunCompletedOn":null,"lastRunStatus":null,"nextScheduledOn":"2026-10-16T02:30:00+00:00","recentRuns":[]}
```

Registered and enabled; it has not run yet (first run 2026-10-16 02:30Z). Also registered and running every 5 minutes: `todo-assignee-owner-reconciliation` and `core-ancestor-stamp-reconciliation` (both Succeeded at 04:45Z and 04:50Z).

Side observation (not 035's): `identity-link-reconciliation` reported `lastRunStatus: Failed` at 04:45Z. Not investigated.

### Criterion 85: no 404 behind RequireAuthorization (2026-10-15 04:47Z)

| Route | Anonymous | Signed in |
|---|---|---|
| GET /api/v1/signals/worklist | 401 | 200 |
| GET /api/admin/jobs | 401 | 200 |
| GET /api/admin/jobs/signal-reevaluation/status | 401 | 200 |
| GET /api/me | 401 | 200 |
| GET /api/v1/signals/{guid}/decision-plan (zero guid) | 401 | 404 (ProblemDetails "requested record not found": handler-level, the route matched) |
| GET /api/v1/signals/{guid}/suppression (zero guid) | 401 | 404 (same ProblemDetails) |
| POST /api/v1/signals/{guid}/decision | 401 | not probed (it would write) |
| GET /healthz | 200 | - |

Every protected route answers 401 anonymously, so the route exists and the package is complete. The two signed-in 404s are the handlers reporting an unknown Signal id.

### Alert rules (step 3, deployed 2026-10-15, dev)

Both are `Microsoft.Insights/scheduledQueryRules` in `spe-infrastructure-westus2` (the App Insights resource group; the other deployed alerts live there), scoped to `spe-insights-dev-67e2xz`, action group `ag-spaarke-oncall-dev` (`rg-spaarke-dev`), Sev 1 (critical), enabled, autoMitigate on. Read back with `az monitor scheduled-query list`: both `enabled: true`.

| Rule | Id | Frequency / window | Query |
|---|---|---|---|
| writer failures | `/subscriptions/484bc857-3802-427f-9ea5-ca47b43db0f0/resourceGroups/spe-infrastructure-westus2/providers/Microsoft.Insights/scheduledQueryRules/spaarke-bff-dev-ontology-writer-failures` | 5 min / 15 min | `customMetrics \| where name == "ontology.writer.failures" \| summarize failures = sum(valueSum) \| where failures > 0` (no dimension filter) |
| evaluator stalled | `/subscriptions/484bc857-3802-427f-9ea5-ca47b43db0f0/resourceGroups/spe-infrastructure-westus2/providers/Microsoft.Insights/scheduledQueryRules/spaarke-bff-dev-ontology-evaluator-stalled` | 1 h / 1 day | `customMetrics \| where name == "ontology.evaluator.runs" \| where tostring(customDimensions.outcome) == "succeeded" \| summarize succeededRuns = countif(valueSum > 0) \| where succeededRuns == 0` |

Source: `infrastructure/bicep/modules/alerts.bicep` (alerts 7 and 8).

Deviations from the POML, with reasons:
1. **Scheduled-query rules, not metric alerts.** The module's other six alerts are metric alerts, but (a) "no successful run" is an absence condition and a metric alert never fires on missing data, and (b) `customMetrics` held no `ontology.*` series at all on dev (checked 2026-10-15), so a metric alert on a never-emitted series is not creatable. Scheduled-query rules are the pattern the deployed dev alerts use (`redis-cache-*`, and the retired notification-playbook rule).
2. **Window 24 h, not 26 h.** The first deploy failed on `WindowSize of 1560 minutes is not supported` (the allowed set is 5 to 720 minutes, 1440 and 2880). 1440 is the closest to the nightly cadence (job at 02:30Z); 2880 would let one missed night go unreported. A run that finishes a few minutes after the evaluation minute can fire the rule for up to an hour; autoMitigate clears it.
3. **Scoped deployment.** The module also declares six AI metric alerts that were never deployed and a conditional action group. To deploy only the two new rules, the module was compiled (`az bicep build`), the ARM template filtered to the two `ontology` resources, and deployed with `az deployment group create -g spe-infrastructure-westus2 -n ontology-035-alerts` with `alertNamePrefix=spaarke-bff-dev`, `appInsightsId`, `actionGroupId=.../ag-spaarke-oncall-dev`. What-if showed exactly 2 Create and no other change. The first attempt created nothing for the `/subscriptions/...` id (Git Bash rewrote it into a Windows path); the re-run used `MSYS_NO_PATHCONV=1`. A second attempt at 26 h failed after creating the writer-failures rule only; the final run is idempotent.

**Expect `spaarke-bff-dev-ontology-evaluator-stalled` to fire** at its first evaluation: the job has never run on dev, so there is no succeeded run in the last 24 h. It clears after the first nightly run succeeds (2026-10-16 02:30Z plus export delay). It emails the on-call group.

### Report-only runs (step 4); no Dataverse writes

**(a) 144 stamp reconciliation: `pwsh scripts/Invoke-OntologyStampBackfill.ps1` (no `-Apply`), 2026-10-15T04:54:37Z, spaarkedev1:**

```
sprk_signal          total=0 coreSubject=0 intermediate=0 (stampEmpty=0 stampSet=0) noSubject=0
                       typed sprk_matter: set=0 inStamp=0 notInStamp=0
sprk_decisionrecord  total=0 coreSubject=0 intermediate=0 (stampEmpty=0 stampSet=0) noSubject=0
                       typed sprk_matter: set=0 inStamp=0 notInStamp=0
                       typed sprk_project: set=0 inStamp=0 notInStamp=0
                       typed sprk_workassignment: set=0 inStamp=0 notInStamp=0
Report only: nothing was written. The backfill is -Apply (see the help for its prerequisites).
```

Both tables are empty on dev (confirmed independently: `GET sprk_signals?$count=true&$top=1` and `sprk_decisionrecords` both `@odata.count: 0`), so the inventory proves nothing about re-file or stale-stamp behaviour; there is nothing to backfill. The scheduled job itself (`core-ancestor-stamp-reconciliation`, run 2026-10-15T04:50:00Z, Succeeded) reported: `mode=write writesEnabled=true reportOnlyTables=[sprk_decisionrecord,sprk_signal] reportedOnly=0 scanned=64 stale=0 repaired=0 cascaded=0 alreadyApplied=0 claimHeld=0 repairFailures=0 unverified=0 orphanSourceGone=0 scanFailures=0 truncated=false`. The two Ontology tables are held report-only (default `ReportOnlyTables`); `-Apply` was not run.

**(b) 148 to-do assignee/owner reconciler: read from the admin jobs history, not triggered** (`GET /api/admin/jobs/todo-assignee-owner-reconciliation/history`). The job runs every 5 minutes with `Ontology:TodoAssigneeOwner:WritesEnabled` unset (report-only), and the nightly full pass was already taken by the first tick after the deploy, so no trigger, no app-setting change and no write was needed. Full pass, 2026-10-15T04:40:00Z, Succeeded:

```
{"status":"ok","mode":"report-only","writesEnabled":false,"attempt":1,"fullPass":true,"recentToDos":0,"carriedToDos":0,"scanned":0,"stale":0,"reowned":0,"alreadyApplied":0,"skippedCored":0,"filedNonCore":0,"skippedSecure":0,"skippedRefused":0,"configurationRefusals":0,"assigneeTeamRefusals":0,"skippedUserOwned":0,"skippedGone":0,"skippedConflict":0,"fallbackNoAssignee":0,"fallbackAmbiguous":0,"fallbackDisabled":0,"accessDenied":0,"accessDeniedHeld":0,"claimHeld":0,"repairFailures":0,"unverified":0,"scanFailures":0,"truncated":false,"resumed":false,"sampleStale":[]}
```

The incremental runs at 04:45Z and 04:50Z are identical apart from `fullPass:false`. App Insights heartbeat: `[TODO-ASSIGNEE-OWNER] heartbeat status=ok mode=report-only attempt=1 fullPass=False ... scanned=0 ... durationMs=353 trigger=Scheduled runId=a25e95db-b37f-47f7-bace-e704eca298e6`. Zero refusals of any kind. `scanned=0` because dev holds no Signal or Decision Record, so the re-own logic, the `accessDenied` path (F2) and the stale-ETag gate remain unexercised; this run proves only that the job is registered, schedules, reads cleanly and stays report-only. `notes/148-report-only-run.md` ("pending") was not edited.

### Not done (by instruction)

Criterion 89 (blank the writer client id, expect the writer-failure alert to fire, restore the setting): **not run.** The main session schedules it around R3's redeploy. Task 035's POML status and TASK-INDEX are not changed here.

## 2026-10-15 — 035 criterion 89: negative alert test + writer setting (main session)

- **Finding (task 146)**: `Ontology__Writer__ManagedIdentityClientId` had never been set on spaarke-bff-dev, so the deployed writers could not write (`OntologyWriterCredentialFactory` throws on first use). UAMI `mi-ontology-writer-dev` (client id `69040982-612e-469e-a85f-26d5172367c5`) was attached.
- **Negative test** (setting absent, 13:41:44Z): one enabled zz-146 test policy (`ZZ-146-RECIPE`, one matching zz matter), `POST /api/admin/jobs/signal-reevaluation/trigger` → outcome `failed`, policiesEvaluated 1, hits 1, written 0, refused 1. `ontology.writer.failures` reasons `credential_unresolvable` 1, `write_failed` 1. Alert `spaarke-bff-dev-ontology-writer-failures` **fired 13:44:53Z** (Sev 1, action group `ag-spaarke-oncall-dev`).
- **Setting added** 13:46:55Z (D-138 035 deploy approval; word-add-in, R3 and uac-r2 notified before and after); healthz 200 at 13:47:38Z; code unchanged (master `f292ad119`).
- **Positive run** 13:48:04Z → outcome `succeeded`, policiesEvaluated 1, hits 1, written 1, refused 0. First proof of the writer's managed-identity token path on dev.
- The test policy and its rows are cleaned up by task 146 (zz-146 prefix).


## 2026-10-16 — task 055 (dev, spaarkedev1): Console + grid configuration from master; policies on (D-146)

- **BFF:** not deployed by ontology. R3 deployed `1.0.0+eb5ba4011` (R3 + master `7315b3e85`, ancestor check passed, hash-verified, healthz 200) at 01:55Z under the owner-approved plan (a).
- **Policies (D-146):** `sprk_enabled=true` on 6101–6104 and `4d204810…` at 01:56:00Z; manual `signal-reevaluation` run `dd1ebeec`: 5 policies, 87 written, 0 refused.
- **Grid configuration:** `Apply-WorklistGridConfiguration.ps1` from master `44b6a72c1` (worktree `C:\wts-055`): `-Verify` DRIFT → `-WhatIf` one UPDATE → applied 01:56:17Z (read-back OK) → `-Verify -RequireRow` IN SYNC.
- **Console:** `npm run build` in `src/solutions/SpaarkeAi` at master `44b6a72c1` (#1989 + #1996); `Deploy-SpaarkeAi.ps1` updated `sprk_spaarkeai` (`5206a442-…`), PublishXml for that web resource only (D-83). Live 01:56:32Z; live content SHA-256 = local build `0470e7f11752cdffb9a0aaa42c507ba5574e89527db1cec18584eddc40db23f2`.
- **Peer notices:** word-add-in, uac-r2, R3 before and after.
- **Worklist reachability (task 156, found at this deploy):** no Console path opened the worklist. #2004 → master #2008 `a8c3182ec`. Console rebuilt from `a8c3182ec` in `C:\wts-055` (contains the 01:56 build's `44b6a72c1`; live hash checked unchanged before deploying); `Deploy-SpaarkeAi.ps1` 03:44:03–03:44:16Z, live SHA-256 = build `06d393561564f5835ba5702941b5767095b91f8abdf1a32dcba7670c43f218e1`. `seed-worklist-workspace-layout.ps1`: `-WhatIf` one create → CREATED `Worklist` (`202bcde0-13c9-f111-a05c-0022482913fc`, system, sortorder 13, sections `["worklist"]`) → re-run SKIP. The BFF layout route does not cache. Peer notices before and after.
  CI also published the same commit at 03:45:41Z (`deploy-spaarke-ai.yml` run 38846776203, push to master): live SHA-256 `b62f6fca…e8b849` differs from the Windows build only in CRLF/LF on 13 HTML wrapper lines. The owner's `Unknown section ID: worklist` was a browser still on the pre-03:44 bundle (hard reload).
- **Pending (criteria 1–4, 6, 7):** owner checks in the browser (worklist renders real items; one full review with two actions + one Next step; network log; console errors; Daily Briefing).

## 2026-10-17 — task 055 closed (owner browser check)

- Owner: "checked and it seems correct; formal UAT once delivered" (D-154).
- Dataverse read-back (main session): DR-1066 `67d34ab5-…` 15:03:15Z (Judgement; Send budget inquiry + Revise budget; confirmed by the owner; policy version `e51906ea-…`); budget revision 15:03:06Z (amount 150000); inquiry `sprk_communication` status Send; Signal `b35d4ec2-…` Resolved with the record linked. DR-1064 (12:25Z, Revise budget) likewise.
- Not exercised: Next step To Do (DR follow-ons empty, no new `sprk_todo`). Carried to 105 UAT.

## 2026-10-17 — owner answers: policy on, landing tab switched

- ~14:36Z: POL-MATTER-NOBUDGET (`00000000-0000-4000-8000-000000006301`) `sprk_enabled` = Yes (PATCH with If-Match *, read back; unscoped; current version `…6311`) (D-163).
- 14:38Z: dev landing tab switched to the Worklist by `scripts/Set-DefaultWorkspaceLayout.ps1 -To Worklist` (WhatIf first, verified) (D-164). Peers notified before and after.
- Same day, R3 deployed dev BFF `1.0.0+9721819ed…` (14:32:19Z): master `88b3ecb1f` (sync #2073: 063, 102a, 102, 064) + UAC #2074. Console from `88b3ecb1f` at 07:32:56Z.

## 2026-10-21 — task 130 live proof (dev, spaarkedev1): scoped PublishXml, owner-approved (D-176)

- **What ran:** `scripts/Publish-ThemeIcons.ps1` from origin/master (git-archive copy, with `scripts/lib/Publish-SolutionComponents.ps1`), `-DataverseUrl https://spaarkedev1.crm.dynamics.com`. 20:28:43–20:28:58Z. One `PublishXml` built by `New-PublishParameterXml -WebResources` for six web resources: `sprk_ThemeMenu.js`, `sprk_ThemeMenu16.svg`, `sprk_ThemeMenu32.svg`, `sprk_ThemeAuto16.svg`, `sprk_ThemeLight16.svg`, `sprk_ThemeDark16.svg` (all six "Found:"). Output "Published successfully!", exit 0. No import, no PublishAllXml.
- **Before snapshot** (unmanaged web resources 640, saved queries 1001, sitemaps 8, app modules 5): **0 pending** in every set. The run was only allowed to proceed because nothing was pending.
- **After snapshot:** 0 pending everywhere. **0** published-stamp changes on web resources, sitemaps and app modules. Sentinel content hashes (`sprk_spaarkeai`, `sprk_ThemeMenu.js`) are unchanged.
- **Saved queries 1001 → 1008:** the seven new rows are the default system views of `sprk_procedureversion` (Active, Inactive, My, Advanced Find, Associated, Lookup, Quick Find). That table was being created by ebilling's concurrent task 080 schema run, which owns them; the web-resource publish created none of them.
- **Peer notices:** R3, uac-r2, word-add-in and ebilling, before and after.
- **Limit:** this proves the web-resource branch of the scoped publish. The entity, ribbon, app-module and sitemap branches are covered by the module's unit tests (`tests/scripts/Publish-SolutionComponents.Tests.ps1`). ebilling's `Deploy-Ebilling*` scripts use the same module for their entity publishes.

## 2026-10-21 — ebilling 115 option run on sprk_policyversion.sprk_ruletype (dev; ebilling owner OK + ontology PASS)

- ebilling inserted 100000015 AddedFee and 100000016 Discount into the local choice, then ran a scoped publish of sprk_policyversion only.
- Ontology read-back: a local choice (not global) with 16 options. Ontology's 100000000 Threshold, 100000001 Switch and 100000002 Existence are unchanged, as are billing's 100000003–100000013.
- 100000014 SubmissionIntegrity is still absent on dev; ebilling task 049's option script hasn't run.

## 2026-10-21 — ebilling 080 Procedure schema on dev (ebilling owner OK + ontology PASS of 11ead6c938)

- **ebilling's run:** exit 0; created 64, changed 20, skipped 40. Verbatim verify output: `projects/ebilling-r1/notes/080-dev-run-2026-10-21.md` on work/ebilling-r1.
- **Ontology independent read-back** (metadata GETs, after the run):
  - `sprk_procedureassignment`:
    - core lookups `sprk_matter` (repaired from Cascade), `sprk_project` and `sprk_workassignment`: RemoveLink, Assign/Share/Unshare/Reparent NoCascade;
    - `sprk_excludedpolicy`: Cascade, the only cascading relationship;
    - `sprk_procedure`, `sprk_pinnedversion`, `sprk_firm`: Restrict;
    - `sprk_createdbyperson`: RemoveLink.
  - `sprk_procedureversion`: `sprk_procedure` Cascade is the only cascading relationship; `sprk_previousversion` and `sprk_createdbyperson` are RemoveLink.
  - `sprk_ruleset`: the matter, project and work-assignment lookups are RemoveLink; `sprk_procedure` is Restrict.
- **D-146 / #2132:** holds. No core-record delete reaches a Restrict or a cascade on the new tables.


## 2026-10-22 — dev BFF `a7b956fb55` (R3): ontology smoke and nightly heartbeat

- **Deploy:** R3 deployed master `a7b956fb55` at 02:17–02:18:52Z (ProductVersion `1.0.0+a7b956fb55d6…`). Its predecessor `f1b3dadcf5` is an ancestor, and it contains R3 077 `283466d40`. It adds field-mapping #2223/#2228 and UAC #2221. No ontology-owned file changes; the edits to `SecureChildShareSynchronizer`, `CoreAncestorRestamper` and `SecurableEntityRegistry` are additive. We gave OK before the deploy; the owner approved it in R3's session.
- **Smoke:** PASS. Validate on Secure PAT-908068 (`5d46df87`) returns `valid:false` / `scope_matter_secured`; on Standard REAL-2026-123456.01 (`2444af6d`) it returns `valid:true`.
- **Nightly sweep:** `[SIGNAL-EVALUATOR] heartbeat outcome=succeeded` at 02:30:29Z with policies=6 hits=142 written=0 closed=0, the same as 2026-10-21. Since 21:45:37Z the only 503xx trace is the heartbeat, with 0 Signals/Ontology/Gate exceptions.

## 2026-10-26 — ebilling task 122 on dev: `sprk_invoicesubmission.sprk_findingsjson` field-secured (owner OK in ebilling's session + ontology PASS)

- `Deploy-EbillingFormsViews.ps1 -FormsOnly`: removed the column from the submission "Information" form (c412f942); published `sprk_invoicesubmission` only.
- `Set-EbillingFindingsJsonFieldSecurity.ps1`:
  - The column is secured; "Spaarke BFF-Managed Field Writers" gets read, create and update; Readers has no row.
  - The second run wrote nothing; `-Verify` exits 0.
  - The masked window was 16.3 s, but the BFF app users hold System Administrator, so they were never masked.
  - 0 submission rows carry findings; no role change.
- **Ontology impact:** none. No ontology code reads the column; `mi-ontology-writer-dev` is not and must not be in the profile.

## 2026-10-23 — dev BFF `58ffc37da3` (R3) + D-185 live order on spaarkedev1 (worklist config, POL-MATTER-NOBUDGET v2, Console User)

- **BFF:** R3 deployed master `58ffc37da3` at 11:18:12Z (owner approved in R3's session). Ontology read-back at about 11:20Z: `Sprk.Bff.Api.dll` ProductVersion `1.0.0+58ffc37da303a6b169b9b6b3d4d1ad6539dfc94b`, `/healthz` 200. It carries 158, 159, 161, 162, 163, 164 (#2303), 160 + #2314 (#2313) and R3 077.
- **(1) Worklist config** (owner approved in this session): `Apply-WorklistGridConfiguration.ps1`.
  - `-WhatIf`: one UPDATE of row `…5010`.
  - Apply at 11:20:10Z: UPDATED, READ-BACK OK.
  - `-Verify -RequireRow`: IN SYNC. Lane counts: decide 56, do 84, closedToday 4, suppressed 0, closedEarlier 8.
- **(2) POL-MATTER-NOBUDGET v2** (D-186): `Apply-DoLanePolicies.ps1 -DefinitionPath config/know-promotion.policies.json`, run 11:20:38Z.
  - Created v2 `…6312` (plan `assign-task`; next steps `add-todo`, `assign-work`).
  - Ended v1 `sprk_inforceto` 2026-10-22T00:00:00Z.
  - Current version now points at v2. The enabled flag is unchanged (True).
  - `-Verify -RequireRows`: all IN SYNC.
- **(3) D-185 role change**: `RemovePrivilegeRole` on root-BU Spaarke Console User `51c924e2-bdbe-f111-a05b-3833c5e9614d`.
  - Removed `prvReadsprk_Policy` (`eda1df58-…`, HTTP 204, 11:21:51Z) and `prvReadsprk_PolicyVersion` (`22640ee9-…`, HTTP 204, 11:21:53Z).
  - Read-back: 21 → 19 privileges. Neither Read is left; `prvReadsprk_Signal` is kept.
  - A first attempt at 11:21:18Z used the wrong payload (`PrivilegeId`). It was rejected with 0x80048d19, and the read-back confirmed nothing had changed. The working payload is `{"Privilege":{"@odata.type":"Microsoft.Dynamics.CRM.privilege","privilegeid":…}}`, as in `Remove-ConsoleSignalWriteAndDecisionRecordCreate.ps1:307`.
  - Spaarke Basic User was not changed (see security-roles §19).
- **uac-r2 server gate: PASS** (window 11:18:00–11:51:05Z):
  - 77 requests: 0 403, 0 5xx; the 9 failures are all 401 probes.
  - 0 `worklist_unavailable`, 0 `signal_unreadable`.
  - No new exception class (one restart-class Redis lease exception at 11:21:20Z).
  - Not covered: no traffic reached the worklist or the inquiry routes, so the owner's browser checks cover them.
  - Evidence: `projects/unified-access-control-r2/notes/deploy-gate-2026-10-23-58ffc37da3.md`.

## 2026-10-23 — Spaarke Core User: AppendTo on `sprk_eventtype_ref` (D-110, task 159), spaarkedev1

- 00:32:20Z, root role `75e1b627-…`: `prvAppendTosprk_EventType_Ref` at Global. Read-back 784 → 785, exact. Details in security-roles.md §18. uac-r2 told on #1355.

## 2026-10-23 — dev BFF `1fa0cf5cb8` (R3): ontology smoke; 157 now on dev

- **Deploy:** R3 deployed master `1fa0cf5cb8` (ProductVersion `1.0.0+1fa0cf5cb88443d9a4279851e558495d71ec9169`); started ~23:58Z on 2026-10-22, new version first read at 00:00:36Z. Its ancestors include R3 077 `283466d40` and our **157** `aa3dc49897` (Duplicate earlier-invoice withholding is now live, latent until Duplicate Signals exist). Changes since our OK'd `f5bf481185`: field-mapping #2282 only (we reviewed it; fixes #2281).
- **Smoke (~00:10Z):** PASS. Validate on Secure PAT-908068 (`5d46df87`) returns `valid:false` / `scope_matter_secured`; on Standard REAL-2026-123456.01 (`2444af6d`) it returns `valid:true`.
- **Logs since 00:00:00Z:** no 503xx trace at Warning or above, no Signals/Ontology/Gate exceptions. The last `[SIGNAL-EVALUATOR]` heartbeat is 2026-10-22 02:30:29Z (succeeded); tonight's run is the next check.
- **Owner check (via R3):** Create Work Assignment from a matter with `sprk_assignedattorney1` copies the attorney with no warning (#2281).

## 2026-10-22 — dev BFF `1283c41817` (R3): ontology smoke

- **Deploy:** R3 deployed master `1283c41817` (ProductVersion `1.0.0+1283c41817`, read via Kudu VFS) after `a7b956fb55`, with 25 commits between them. It contains R3 077 `283466d40` and no change under `Services/Signals`, `Services/Ontology` or `DecisionRecordWriter.cs`. It does **not** yet contain 157 (`aa3dc49897`, #2233), so 157 reaches dev with the next R3 deploy from master.
- **Smoke (re-run 2026-10-22 ~13:35Z):** PASS. Validate on Secure PAT-908068 (`5d46df87`) returns `valid:false` / `scope_matter_secured`; on Standard REAL-2026-123456.01 (`2444af6d`) it returns `valid:true`.
- **Logs since 12:50:18Z:** no 503xx trace at Warning or above, and no Signals/Ontology/Gate exceptions. The last `[SIGNAL-EVALUATOR]` heartbeat is still the 02:30:29Z run (succeeded; policies=6 hits=142); tonight's run is the next check.

## 2026-10-22 — ebilling 088 Stored File schema on dev (owner OK in ebilling's session + ontology PASS)

- **Run 1** stopped with exit 1. The field-permission service refused the BigInt `sprk_sourceversion` (0x8004f508), even though CanBeSecuredFor* read true. The script reverted that column to unsecured. The owner approved a retype: `sprk_sourceversion` becomes text 20 and `sprk_sizebytes` becomes Integer 0..2147483647. ebilling deleted the two empty BigInt columns; our read-only check confirmed 0 rows and 0 permission rows on them, and that 9 columns were already secured, including `sprk_filestatus`.
- **Retype scoped check:** PASS on `44c1ef6a2d..5af7f6c879`. We reproduced the Pester runs (088 74/74, 080 85/85; Pester 3.4 under pwsh 7). -WhatIf creates 13, changes 6, skips 31.
- **Run 2:** exit 0 (13 created, 6 changed, 31 skipped). **Run 3:** idempotent (39 skipped, no publish).
- **Our independent read-back:**
  - `sprk_storedfile` (SchemaName `sprk_StoredFile`, UserOwned, audited, primary `sprk_name` 400 required, 0 rows).
  - 15 columns secured with Writers 444 / Readers 400 plus the platform's System Administrator row; `sprk_blobpath` has Writers only.
  - Marker `sprk_document.sprk_restrictedbysubmission` secured, default No, 0 Yes rows.
  - 6 relationships: RemoveLink ×4 (procedureversion, invoice, billingexport, createdbyperson) and Restrict ×2 (sourcedocument, sourcecommunication). All have NoCascade for assign/share/unshare/reparent and Related menu DoNotDisplay.
  - `sprk_invoice` statuscode 659490005 Superseded at statecode 1, 0 invoices.

## 2026-10-27 01:29:15Z — dev BFF `3ff2c04bf5` (R3 deploy, uac-r2 only)

- Range from `bc99fc3e6b`: #2322 (census accepted exceptions), #2323 and #2324 (access-record proof sees team-held grants). No ontology file. Ontology OK given 2026-10-26.
- R3 verified DLL ProductVersion `1.0.0+3ff2c04bf5a516a314e4aecae41b4308148c5627`. The 30-minute gate was clean: 0 5xx, 0 403, 0 `worklist_unavailable`, 0 `signal_unreadable`, 0 `access_record_hidden`. The census lines are unchanged (Console User and Ontology Administrator stay Critical until UAC §5.2; security-roles §20).
- Rollback snapshot: `bc99fc3e6b` at `deploy/rollback/wwwroot-20261027T012731Z`.

## 2026-10-27 — ebilling `Set-ChildRecordCreatorPersonSchema.ps1` on dev (`842c0be38d`, owner-approved for ebilling 081/090)

- Ran dry run, -Apply and -Verify, all exit 0 (VERIFY PASS). It created or secured `sprk_createdbyperson` on procedure, procedureversion, policy, policyversion, ruleset and procedureassignment. Publish was entity-scoped: one PublishXml over the script's 35 child tables, including ours and the two policy tables.
- Ontology tables were checked only, all OK: the writer profile's only member is `mi-ontology-writer-dev`; it holds field permission on `sprk_createdbyperson` for budgetrevision, decisionrecord and signal, and nothing else.
- Policy tables: only the BFF-Managed Field Writers may set `sprk_createdbyperson`. Ontology authoring never references the column (checked on master and ebilling), so nothing breaks. The missing creator stamp is DI-128 (#2336).


## 2026-10-28 — POL-MATTER-NOBUDGET v3 on spaarkedev1 (D-192, task 166)

- **Approval and source:** owner approved in this session, after a clean `-WhatIf`. Source: docs `4e6f26c1f1` (PR #2385, reviewed).
- **Command:** `Apply-DoLanePolicies.ps1 -DefinitionPath config/know-promotion.policies.json`, about 12:38Z.
  - `-WhatIf`: create v3, end v2, move the pointer; no other write.
  - Apply: created v3 `…6313` (plan `revise-budget`, `assign-task`; next steps `add-todo`, `assign-work`). Ended v2 `sprk_inforceto` at 2026-10-28T00:00:00Z (backdated to v3's `inForceFrom`; review K1, accepted). Current version now points at v3. The enabled flag is unchanged (True). READ-BACK OK.
  - `-Verify -RequireRows`: policy, v1, v2 and v3 all IN SYNC (exit 0).
- **Effect:**
  - Open v2 Signals keep v2's plan (Assign Task only) until the next re-evaluation pass, nightly at 02:30Z. That pass closes them as Superseded and raises v3 Signals, which offer Create budget, then Assign Task.
  - Matters whose v2 item was Acted are not re-raised (D-119).
  - The job was not triggered manually.
- **Re-evaluation run by hand (owner asked, 2026-10-28):**
  - `POST /api/admin/jobs/signal-reevaluation/trigger` at 13:02:40Z → run `5414d2d6`, ManualAdmin; Succeeded at 13:04:02Z (82 s).
  - Result: policiesEvaluated 6, hits 149, supersededClosed 54, reraised 54, written 2, unchanged 86. Zero refused, policyFailures, accessDenied and anomalies.
  - Read-back, `sprk_signalstatus` (`statecode` stays Active by design): v2 has 56 Resolved (54 superseded, plus 2 Acted); v3 has 54 Open.

## 2026-10-28 14:23Z — Console `b445886fed` on dev (task 165, docs→master #2391)
- **What:** PR #2391 (docs→master, head `756aa0b866`) merged as `b445886fed`. All CI checks passed with none pending. Before merging, a merge-tree preview against master was clean, and master's 11 newer commits (field-mapping docs) overlap none of its files.
- **Deploy:** `deploy-spaarke-ai.yml` run 40704903667, triggered by the push. It completed with success at 14:23:32Z. No BFF, external SPA or landing change.
- **Contents:** an optional `WizardShell` `resetKey`; `DecisionWizard` stays one dialog (165). Also the POL-MATTER-NOBUDGET v3 config and tests (166, already applied) and notes.
- **Notices:** before and after notices went to R3 and uac-r2. word-add-in had no objection and asked not to receive the after-notice.
- **Dev BFF at the same time:** R3 deployed `e56a3a51d4`. R3's read-back at 14:11:58Z showed DLL `1.0.0+e56a3a51d4…` with `OrdinaryMovesWritesEnabled` off. Ontology gave its OK first. The decide-lane smoke runs after R3's after-notice.
- **Owner:** reload with Ctrl+F5, then re-check check 2 (one dialog on open, on › and on record) and check 4 (Create budget on v3 items).

## 2026-10-28 — dev BFF `e56a3a51d4` (R3): ontology decide-lane smoke
- **Deploy:** R3. DLL `1.0.0+e56a3a51d431d924003948ce88ae85940eefbda8`, live from 14:11:58Z. The UAC server gate (14:11–14:41Z) passed. `OrdinaryMovesWritesEnabled` is off: the report-only pass shows moved=0 and writesAttempted=0. Rollback point: the `de38296499` snapshot.
- **Smoke, run as the owner via az CLI against the BFF API:** PASS.
  - `GET /api/v1/signals/worklist` returned 200 in 3.8 s, with the Decide lane populated.
  - `GET /api/v1/signals/47dfaafa-…/decision-plan` returned 200 for a v3 item (`policyVersionId …6313`). Actions: `create-budget` (recommended, first), then `assign-task`. Next steps: `add-todo`, then `assign-work`. This is D-192, and it is check 4 on the server.
  - **fm-037:** `POST /api/v1/child-records/sprk_workassignment` with `{sprk_name: "zz-fm037-ontology-smoke", sprk_assignedtointernal: contact 8e9918a9…}` returned 201 (id `57e37569-a2c2-4d50-a7a1-b889cf73b168`). Read back: `sprk_assignedto` = `sprk_assignedtointernal` = 8e9918a9…, and the row is team-owned (owneridtype 9). Assign Work rows created before the deploy (for example `10686fa6…`, 00:05Z) have `sprk_assignedto` empty.
  - **Not exercised:** a real decision commit through Assign Work. Committing one would act on the owner's open UAT items, so the owner's re-check covers it.
- **Test data:** `zz-fm037-ontology-smoke` (`57e37569-…`) was deleted on 2026-10-28 with the owner's OK. A query by name returns no rows.

## 2026-10-28 — `sprk_budgetnumber` autonumber `BUD-{SEQNUM:6}` on spaarkedev1 (task 167, D-193, owner-approved schema change)
- **Before:** `AutoNumberFormat` was empty and MaxLength was 20. Existing budget numbers (`B001`, `B002`, `B003-01`, and some blank) are not renumbered.
- **Change:** a Web API `PUT EntityDefinitions(LogicalName='sprk_budget')/Attributes(LogicalName='sprk_budgetnumber')`.
  - The body is the full `StringAttributeMetadata` with only `AutoNumberFormat` changed.
  - Headers: `MSCRM.MergeLabels: true` and `MSCRM.SolutionUniqueName: SpaarkeMaster`. The repo source carries the same format in `SpaarkeMaster/Entities/sprk_Budget/Entity.xml`.
  - Then `PublishXml` for `sprk_budget` only. There was no tenant-wide publish.
- **Read-back:** `AutoNumberFormat = BUD-{SEQNUM:6}`, MaxLength 20.
- **Proof of numbering:** comes with the next budget created (the owner's UAT). No test budget was created, because deleting one needs the owner's OK.
- **Code:** PR #2403 merged to docs as `4f52d3641f`. It reaches dev with the next docs→master merge and R3's BFF deploy (currency default, budget fields, year rule). The autonumber works now for any create path.

## 2026-10-28 21:14Z — Console `a8314c2e0e` on dev (tasks 167, 169, 170; docs→master #2409)
- **Merge:** PR #2409 (head `58daec8c2b`) merged to master as `a8314c2e0e`.
  - Origin/master was merged into docs first, with no conflicts. R3 077 is an ancestor.
  - The BFF build was clean, and the full ArchTests passed 1609/1609.
  - CI had nothing pending. The only failure was the advisory Tier 2 "Last Reviewed Stamp". It passed on the previous head (`082f9cf51a`), and the newer head only added project notes.
- **Deploy:** the push triggered `deploy-spaarke-ai.yml` run 40768831264, which succeeded at 21:14:15Z.
- **Console contents:**
  - 169: worklist lane subtitles, collapsed by default and remembered per device.
  - 167: the budget fields in the DecisionWizard.
- **BFF contents on master, NOT deployed:**
  - 167: budget parameters and the currency default.
  - 170: the WhoAmI memo and the entity-set-name cache.
  - The dev BFF deploy is R3's operator step. It needs the owner's approval in R3's session.
- **Notices:** before and after notices went to R3 and uac-r2. word-add-in replied with no hold.
- **Owner:** hard-reload (Ctrl+F5) to see the worklist lanes. The budget fields need the BFF deploy before they can be committed.
- **Not on master yet (docs only):** #2414 (`f634761a63`, the owning business unit read as the caller) and 167c / D-198 (in progress).

## 2026-10-29 ~02:24Z — dev BFF `136568cf70` (R3) and SpaarkeMaster 1.2.4.0 (R3)
- **BFF:** R3 deployed master `136568cf70`. The DLL reads back `1.0.0+136568cf701b68fe8b4132fe2223185a45f8f7a2` at 02:23:53Z. It contains #2409: 167 budget parameters and currency default, 170 WhoAmI memo and entity-set cache. `OrdinaryMovesWritesEnabled` is off. Rollback point: snapshot `e56a3a51d4`. Ontology gave its OK first, and the owner gave the go in R3's session.
- **Solution:** SpaarkeMaster 1.2.4.0 published by run 40806065681 from master `a4b6459da3` (same SpaarkeMaster source as `136568cf70`). The manifest reads back 1.2.4.0 at 02:24:48Z.
  - It carries our `3c6b316899`, `accfc2d2f7`, `4e9e295a30`, `7d6f7044bd`, `423fac833d`, `5098b423bb`, `0140c1cbc6` and `cf6e09a393`.
  - Our condition, passed to provisioning: after a stamp's stage-and-upgrade, confirm the removed privileges (D-185 Reads, 049 Writes) are gone.
- **R3 after-notice:** DLL `1.0.0+136568cf70…` live since 02:23:53Z. UAC's gate passed. Ordinary moves stayed report-only (moved=0).
- **Decide-lane smoke (~03:10Z, as the owner via az CLI against the BFF API):** PASS.
  - `GET /api/v1/signals/worklist`: 200, 3.1–4.6 s, 53 Decide and 21 Do groups.
  - `GET /api/v1/signals/c0084ce2-…/decision-plan` (v3 `…6313`): 200 in 1.6 s.
    - `create-budget` is recommended and first, then `assign-task`. Next steps: `add-todo`, `assign-work`.
    - The budget parameters include amount, category (5 options from metadata), year (max 4), start and end dates (`notBefore: startDate`), period (5 options), and reason.
    - **Currency is prefilled with US Dollar** (`73d7a6ea…`, from `currency:active`). That is the 167/D-193 budget plan check, PASS.
- **Task 170, App Insights (spe-insights-dev-67e2xz):**
  - **WhoAmI per request after the deploy:** worklist 1 (27 Dataverse calls, then 20 on the second call); decision-plan 0.
  - **Baseline on `e56a3a51d4` (2026-10-27..29):** worklist 1; decision-plan 0; `POST …/decision` averaged **28 WhoAmI (max 35), 179 Dataverse calls, 22.4 s** across 2 commits. 170 targets that commit path.
  - **Not exercised:** no decision commit since the deploy. A commit would act on the owner's open UAT items. The commit-side check (at most 2 WhoAmI per commit, plus the wall time) and the `BUD-` number on a new budget wait for the owner's next commit. Then query App Insights for `POST /api/v1/signals/{id}/decision` after 02:23:53Z.


## 2026-11-10 — task 176 on dev: Console `26d135bc8f` and BFF `755987b385` (mcp-r1 spike carrying master)
- **Master:** docs→master #2660 merged as `26d135bc8f`. It carries task 176 (#2655, D-216) and F-R3-1 (#2606). Field-mapping #2659 is NOT in it (master was at `c2fa55aa99`); uac 198 is not on master.
- **Console:** `deploy-spaarke-ai.yml` succeeded at 14:41Z from `26d135bc8f` (`Spaarke.Communication.Components` reply mapping). The owner needs a hard reload.
- **BFF:** the D-126 ancestor check against master FAILED. Live was `6fbb3a7642`, which is mcp-r1's `spike/spaarkeai-mcp-phase0`, not on master.
  - The owner chose to preserve the spike, so mcp-r1 merged master into it as `755987b385` (clean; BFF 0 warnings; ArchTests 2114/2114). The owner gave the per-SHA go in uac-r2's session, and mcp-r1 deployed with /bff-deploy (4 critical files hash-verified).
  - Ontology read-back: the DLL reads `1.0.0+755987b3851058381da0703b7e1f529e8dfe3215`; `26d135bc8f` is an ancestor of it; `/healthz` returns 200.
  - The owner gave the 176 deploy go in the ontology session (2026-11-10).
- **Smoke:** a live inquiry send needs the owner (UAT). After one Budget inquiry from Revise budget, verify by query: the communication carries `sprk_regardingservicerequest` + `sprk_regardingmatter` + `sprk_isinternalonly` = true; its thread is Private; an .eml Document is archived on the matter.

## 2026-11-16 ~13:40–13:42Z — tasks 194 + 195: Email documents lookup and Summary on dev (master `04f5c943f9`)
- **Owner go:** "Yes proceed" (2026-11-16, ontology session).
- **Source:** detached worktree `C:\wtdep195` at master `04f5c943f9`, which contains 194 `e476e9b61b` and 195 `04f5c943f9`. Caches were cleared before building.
  - Build order: `Spaarke.SdapClient` → `Spaarke.Auth` → `Spaarke.UI.Components`.
  - Then each PCF with `build:prod`, judged by its output ("[build] Succeeded").
  - Then the DRV code page: `rm -rf out; npm run build; build-webresource.ps1`.
  - The builds ran one at a time.
- **D-126 clobber check (before any write):**
  - Live SpaarkeSemanticSearch was 1.1.86 and SpaarkeRelatedDocumentCount 1.21.6, both older than master (1.1.87 / 1.21.7).
  - Live `sprk_documentrelationshipviewer` was last modified 2026-11-15 14:49Z, by the 185 deploy. Its user-facing strings are a subset of the master build's. The three that looked live-only ("(no summary available)", "Compose email", "Generating combined summary…") are in master source and in the build.
- **Markers in the built bundles:**
  - SemanticSearchControl: `yieldToFrameSidePane`, `summary-tldr`, `TL;DR`.
  - DRV: `sidePaneFrameSignal`, `summary-tldr`, `TL;DR`.
  - RelatedDocumentCount: `yieldToFrameSidePane` only. It does not import `DocumentEmailWizard`, so it carries 194 only.
- **PCFs:** packed and imported with `Import-SolutionScoped.ps1` (no `--publish-changes`; scoped publish only).
  - SpaarkeSemanticSearch 1.1.86 → **1.1.87**, importjob progress 100.
  - SpaarkeRelatedDocumentCount 1.21.6 → **1.21.7**, importjob progress 100.
  - **Read-back:** the served `cc_…/bundle.js` SHA-256 matches each build (`13a0a742d443`, `b84a19216b0c`).
  - **Main-session check:** solution versions and modifiedon (13:40–13:42Z) confirmed by query.
- **Code page:** `sprk_documentrelationshipviewer` was deployed by PATCH (base64) by id, then PublishXml naming only that web resource id.
  - **Read-back:** the API content and the served `/WebResources/…` both match the build SHA-256 (`b0a8741ee9fc`).
- **Bundle drift:** the SemanticSearchControl bundle committed by 194 differs from the deployed build. It is recorded to master in chore PR #2868. RelatedDocumentCount's committed bundle equals the deployed one apart from line endings.
- **No tenant-wide publish was run.** The BFF and Console were not touched, and no other code page or PCF was deployed.
  - The Console auto-deployed `04f5c943f9` from master separately (`deploy-spaarke-ai.yml`).
  - 195's BFF part (template render) reaches dev only with uac-r2's next dev BFF build.
- **ui-tests for 194 and 195:** owner checks on dev, hard reload first. Results: pending.

## 2026-11-15 ~14:48–14:52Z — task 185: create-wizard lookup and composer set on dev (master `acc96e1927`)
- **Owner go:** "Yes proceed" (2026-11-14, ontology session).
- **Source:** detached worktree `C:\wtdep185` at master `acc96e1927`, which contains 178–184, 186–188 and 192. Caches were cleared, and every host was rebuilt from that tree (shared libs: `Spaarke.SdapClient` → `Spaarke.UI.Components`; `Spaarke.Communication.Components` installed for CommunicationActions).
- **D-126 clobber check (before deploy):**
  - Each live page was downloaded and its user-facing strings were compared with the master build. No live string was missing from the build, except the text of the retired old email step (removed by 182/183/184) and one dead "File upload skipped -- no SPE container configured" warning (removed by 184).
  - Two pages had changed on 2026-11-14:
    - `sprk_creatematterwizard` (13:17Z) was master at 182.
    - `sprk_createinvoicewizard` (08:45Z) was ebilling, and its strings are all in master.
  - `sprk_wizard_commands` was byte-identical. Each PCF on dev was one version behind master, and every one of those versions came from master.
- **Console:** `deploy-spaarke-ai.yml` succeeded for `f7174f6fc1` (22:38Z 2026-11-14). `acc96e1927` (#2830) did not touch the Console paths.
- **Code pages:**
  - Deployed by `Deploy-WizardCodePages.ps1` (only built pages; PublishXml of those web resources only): `sprk_creatematterwizard`, `sprk_createprojectwizard`, `sprk_createeventwizard`, `sprk_createtodowizard`, `sprk_createworkassignmentwizard`, `sprk_createinvoicewizard`, `sprk_createreportcardwizard`, `sprk_summarizefileswizard`, `sprk_documentuploadwizard`, and `sprk_wizard_commands` (unchanged).
  - Deployed by the same PATCH + PublishXml-by-id step: `sprk_smarttodo`, `sprk_speadmin` and `sprk_documentrelationshipviewer`.
  - **Read-back:** all 13 served contents match the build SHA-256.
- **PCFs:**
  - Built with `build:prod` from master, packed, then imported with `Import-SolutionScoped.ps1` (no `--publish-changes`; scoped publish only). Versions: SpaarkeSemanticSearch **1.1.86**, CommunicationActionsSolution **1.3.22**, TrackingFieldTrioSolution **1.0.64**.
  - **Read-back:** the solution versions are new, and the served `cc_…/bundle.js` SHA-256 matches each build (`eb20159bcd31`, `1a93a37e2b0b`, `f3f1698ab6ef`). `customcontrols.version` still reads the old value; pcf-deploy documents that as harmless.
  - The master-committed bundles were older than master's own shared lib (they lacked `composeOnlyShowsFrom` and the 183 wording), so the rebuilt bundles are what was deployed. They are recorded back to master in a chore PR.
- **No tenant-wide publish was run.**
- **Not deployed (not on dev, so there was nothing to update):**
  - CommunicationPage (`sprk_communicationpage`, task 188). The live `sprk_communicationspage.html` is a different page ("All Communications").
  - RuleReview (`sprk_rulereviewpage.html`, task 187).
  - Creating either page is not in task 185's scope.
- **ui-tests 179–183:** owner checks on dev, hard reload first. Results: pending (see `notes/task-185-notes.md`).

## 2026-12-04 — Task 160 dev check (UAT round 5), no deploy by ontology

- **Builds:** dev BFF `29a17262f6` (items 1, 4-7) and `ace5b6e053` (items 2-3, deployed by uac-r2 14:08Z). The Console was current from master.
- **Recipient cases, all PASS:** internal only → app link, footer "{name} ({number})"; external only (the shared intake mailbox, neither a licensed user nor a contact) → one portal line, no app line; mixed To → both lines, labelled. With any external recipient the footer names the approved subject (label internal-only by design, uac-r2 F1 / task 190).
- **Reply resolves the inquiry:** PASS (item 4, no manual Cc, #3625 / DI-195).
- **Test data:** zz-195, zz-197, zz-198 deleted and confirmed by query. Detail: `notes/uat-v4-log.md` round 5.
