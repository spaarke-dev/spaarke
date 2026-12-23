# Task 030 — attachments: deploy request and UAT on dev

Started 2026-12-15, after dev BFF build 89 (884d3aa147, master 098dd79cd6 incl. #3880 / PR #4320) passed uac-r2's 30-minute gate.

## Step 1 — on master (SHAs)

| Task | Evidence |
|---|---|
| 004 BFF caller | PR #4010, merge 186b3207c3 (commit 6c55671911) |
| 005 secure-source rule | in #4010 (db1c3459ae, 66afbee208, ...) |
| 011–013 three hosts | f9b4a81f42 "tasks 011-013 — open and attach in the three conversation hosts" |
| #3880 filing | PR #4320, 396ea25d18 |

## Step 3 — what dev runs

| Host | Build | Contains the attach code? |
|---|---|---|
| BFF | 94, 68a98ce725 (live 2026-12-21 20:16:47Z, GATE PASS; carries #4314 fdddc903f8; vs 93 only a logging argument in EmailDocumentFilingMirror (#4411); attach gate still ON; rollback 93) — earlier 93 (a985d19539), 92 (80ad7015c0), 91 (60a033bfa1), 90 (573d0f6953), 89 (884d3aa147) | yes: 186b3207c3 and 396ea25d18 are ancestors of 098dd79cd6 |
| Conversation Panel PCF | 1.18.16 (284ee8c530), live since 2026-12-10 | yes: f9b4a81f42 is an ancestor |
| SpaarkeAi Console (workspace widget) | `sprk_spaarkeai`, modified 2026-12-15 11:00 | yes: served bundle (6,642,150 bytes) has the flag reader (`messageAttachments` x1, `onUploadLocalAttachment` x27) |
| Conversation code page | `sprk_communicationconversationpage.html`, modified 2026-12-07 02:53 | was **no** (predated f9b4a81f42); **deployed 2026-12-15 20:23:39Z** from origin/master 02cf5ef66a (page + shared libs identical to 098dd79cd6): live copy byte-identical to the build (1,553,008 bytes), `messageAttachments` present |

Gate: `GET https://spaarke-bff-dev.azurewebsites.net/api/config` answers `featureFlags: {}` (2026-12-15), so Attach is hidden in every host.
Switching it on = App Service setting `PublicConfig__FeatureFlags__messageAttachments=true` (restart); needs the owner's go here.

## Step 2 — deploy request

2026-12-15: asked uac-r2 whether the Console and the code page contain f9b4a81f42; a deploy request if not. No PCF hand-over needed (1.18.16 is live and contains the code).

2026-12-15 uac-r2's reply: it deploys only the BFF; host deploys are this project's (owner go here, exact SHA). It sets the flag itself after the owner's go in ITS session. This conflicts with project CLAUDE.md §5 (no deploys from this project's sessions) — POML escalation trigger 1 fired; escalated to the owner.

Gate ON 2026-12-15 17:48:31Z: uac-r2 set PublicConfig__FeatureFlags__messageAttachments=true on spaarke-bff-dev with the owners go given in uac-r2s session (build 89 unchanged). Verified from here: GET /api/config returns featureFlags {"messageAttachments":true}. Rollback: ask uac-r2 to remove the setting.

## UAT evidence

Environment: dev (spaarkedev1, Matter Management app), BFF build 94 (68a98ce725), attach gate ON. Tester: Claude in the desktop app's built-in browser, signed in by the owner as Ralph Schroeder (1d02f31c-…), owner go "Yes test" 2026-12-21. Other identities checked server-side with `RetrievePrincipalAccess` (read-only), because the tester cannot sign in as them.

### Host 3 — conversation code page (`sprk_communicationconversationpage.html` inside main.aspx) — 2026-12-22 04:13Z

| Check | Result |
|---|---|
| Attach menu shows "From this computer" and "Spaarke document" (gate on) | PASS |
| Local file `uat030-direct-local.txt` uploads (89 B) | PASS. Set on the page's file input by script (DataTransfer), because the browser tool cannot reach a file input inside the web-resource iframe |
| Existing document "Test Document 16.docx" via the Lookup Records picker | PASS |
| Send in the Direct thread with Test User 1 | PASS. Message 5b0ff8ff-bdfd-f111-a2cf-002248359bb2, type Message, owner "Spaarke Direct Message Owners", 2 `sprk_communicationattachment` rows (type File): docs 2bd7f705-… (local) and 2fd7f705-… (a copy of Test Document 16, as designed) |
| Sender opens both chips (preview dialog, 1 of 2 / 2 of 2) | PASS. preview-url 200; txt text and docx render in the SharePoint viewer |
| Recipient Test User 1 can read message + both docs | PASS (RetrievePrincipalAccess = ReadAccess on all three) |
| Non-participant Jessica Broyles (7c35232f-…) | PASS (None on the message and both docs) — NFR-01 holds |

Observations (not failures):
- The preview's Details panel shows "—" for Created by, Created and Size on both attachments (Type is filled).
- Opened standalone (`/WebResources/sprk_communicationconversationpage.html`, no Dataverse host) the upload fails with "Dataverse is unavailable — cannot upload the attachment"; the page is only supported inside the app, so not a defect.
- A first trial upload went onto the default (email) thread's draft by mistake; switching threads cleared the draft and no document was created for it.

Code page deploy — ONE-TIME EXCEPTION to project CLAUDE.md §5 (no deploys from this project's sessions), owner go given in this session 2026-12-15 ("Deploy it from here"), after uac-r2 said host deploys are not its job. Built with the code-page-deploy procedure (shared @spaarke/auth and @spaarke/ui-components rebuilt, Vite cache cleared, `npm run build`), uploaded and published with `scripts/Deploy-WebResourceInline.ps1` to web resource 4529e3ae-3c85-f111-8076-7ced8ddc4a05. Rollback: redeploy the previous page build. No other deploy has been run from this session; the exception covers only this page.

### Host 1 — Console (SpaarkeAi `sprk_spaarkeai`, Messages workspace) — 2026-12-22 04:17Z

| Check | Result |
|---|---|
| Message compose accepts png, xlsx, pptx (uploaded 70 B / 1.5 KB / 912 B) | PASS |
| Existing document "nda-01-bluefin-harbor-mutual3 - Clean.docx" via the picker | PASS (attached), but see defect D13 |
| Send in the Direct thread with Test User 1 | PASS. Message cef556a4-befd-f111-a2cf-002248359bb2, 4 attachment rows, 4 docs owned by "Spaarke Direct Message Owners". The composer showed "Sending…" ~30 s before "Sent" |
| Sender opens all four (1 of 4 … 4 of 4) | PASS. preview-url 200 ×4; the NDA renders |
| SprkChat (Assistant) refuses png | PASS. Its file input accepts only txt, md, pdf, docx; a png set on it produced no chip (no message either) |
| Email compose (Email workspace → New Email) accepts png, xlsx, pptx | PASS (all three listed, "Attach" ticked); draft discarded unsent |

Defects found:
- **D13** (#4421) — An existing document attached to a message is copied under its SharePoint stored file name, not its document name: "nda-01-bluefin-harbor-mutual3 - Clean.docx" became "3b8e2afe60815b808baeb9ab20db1490_clean.docx" on the attachment row, the new sprk_document and the recipient's chip. Cause: `CommunicationService.cs` ~5887 `var fileName = metadata.Name` (SPE drive item name) — shared with the email send's existing-document path. Fix: prefer the source `sprk_documentname`/`sprk_filename`. ("Test Document 16.docx" was unaffected: its stored name equals its document name.)
- **D14** (#4422) — Email compose refused a local file because the same name had been uploaded before: "Could not attach uat030-sheet.xlsx: A file named "uat030-sheet.xlsx" already exists in this location." (the message upload of that name minutes earlier). Uploads share one location and do not rename on conflict.

### Host 2 — Conversation Panel PCF 1.18.16 (matter MAT-000032 form → Email & Messages → + New Message) — 2026-12-22 04:25Z

| Check | Result |
|---|---|
| Local file attach + send on the record thread "MAT-000032" (External) | PASS. Message c48946c2-bffd-f111-a2cf-002248359bb2, attachment "uat030-pcf-record-3.txt" → doc c68946c2-bffd-f111-a2cf-002248359bb2. Chip shows on the sent bubble |
| Filing (#3880): the attachment's document follows the message's record | PASS. doc `sprk_matter` = MAT-000032 (49b8eaf8-…), `sprk_relatedcommunication` = the message, owner = the matter's team (Spaarke Business Unit 1) |
| Record-thread readers can read it | PASS. Test User 1 and Jessica Broyles both read the matter, and both read the message and the doc (RetrievePrincipalAccess) |
| Existing document from the PCF host | **FAIL — D15.** The panel closes on the first click in the lookup side pane and the draft is lost (reproduced 3×) |
| Composer state after send | Observation: the sent bubble shows "Sent" while the composer keeps "Sending…" and the text for a while (also seen in the Console host) |

Further checks:
- Recipient/non-participant on the Console message cef556a4 and its 4 docs: Test User 1 READ on all 5; Jessica Broyles None on all 5 — PASS (NFR-01).
- Contact sees no attachments: verified by contract, not live — the external message DTO carries no attachment field (`Api/ExternalAccess/Dtos/ExternalMessageDtos.cs:10`) and external posts with one are refused (`ExternalMessageEndpoints.cs:234`). A live look as the contact needs the owner's external sign-in.
- Dark mode (Console, Messages workspace, MAT-000032 thread): the attachment chip and bubble read correctly; theme restored to light afterwards — PASS.
- Console errors: only the known `sprk_matter … Does Not Exist` worklist errors and platform 404s; none from messaging or attachments.

- **D15** (#4423) — In the Conversation Panel PCF, "Attach → Spaarke document" opens the platform lookup side pane outside the panel's modal; the first click in the pane light-dismisses the panel (`ConversationModal.tsx:226` `SprkModalR16 … dismiss="light"`, no `yieldToSidePane`), closing it and losing the draft. Existing-document attach is unusable in that host. Fix: yield to the side pane while the lookup is open (the `SprkModal` `yieldToSidePane` / `SidePaneYieldContext` mechanism the wizards use), or suspend light dismiss while it is open.

### Result

Attach/send/open passes in all three hosts for local files; existing documents pass in the code page and the Console and fail in the PCF host (D15). Access (NFR-01), filing (#3880), types and dark mode pass. Defects D13–D15 (#4421–#4423) are filed in `defer-issues.md` and on GitHub.
## D15 fix (2026-12-22, owner: "Yes fix here")

- `ConversationModal.tsx` wraps the factory's `onLookupRecord`: while a lookup is pending the modal passes `yieldToSidePane` to `SprkModal` (non-modal, inert, layered under or docked left of the pane), so a click in the pane is no longer a light-dismiss. Same mechanism as the wizards and SemanticSearchControl. A counter clears it when the lookup resolves or fails.
- Tests: 3 new cases in `ConversationModal.attachments.test.tsx` (yields while open and stops on close without closing the modal; stops on failure; no yield before a lookup). Mutation check: with `yieldToSidePane={false}` the yield case fails. 17/17 modal tests pass.
- PCF bumped to 1.18.17; `build:prod` succeeded (bundle 801,744 bytes, carries `yieldToSidePane:…>0`); packed `Solution/bin/CommunicationConversationPanelSolution_v1.18.17.zip`.
- The record-scoped New-conversation modal locks regarding to the host record, so it should open no regarding lookup from the PCF (per the code comment; not checked live).
- Remaining: the owner imports the zip; re-test Attach → Spaarke document in the PCF host on MAT-000032; then close #4423 and task 030.

## D15 re-test on dev: PASS (2026-12-22, about 16:17Z)

- Environment: PCF 1.18.17 (customcontrols version read from Dataverse, imported 15:32:17Z), dev BFF /healthz 200 (uac-r2 reported build 95, e78fd50b83, live 15:40:53Z). User: Ralph Schroeder, matter MAT-000032, thread MAT-000032, marked Internal Only.
- Typed a draft, Attach > Spaarke document: the panel docked left, dimmed, behind the lookup pane. Selecting a document and clicking Add did not close it; the draft stayed and "Test Document 16.docx" was attached.
- Sent; the message shows Sent with the attachment, and the preview opened the document. Closing the preview returned to the panel; a click outside the panel still dismisses it.
- Filing: document 57b2182d-23fe-f111-a2cf-002248359bb2 has sprk_matter = MAT-000032 and sprk_relatedcommunication = 55b2182d-23fe-f111-a2cf-002248359bb2.
- Existing documents now attach, send and open in all three hosts.

## Task 030 close

Limits: the "contact sees no attachments" check is by code contract only, not live (needs an external sign-in). The conversation code page was deployed once from this session as an owner-approved exception to the no-deploy rule. Open defects: D13 (#4421), D14 (#4422). The D15 fix is on the work branch, not yet on master.