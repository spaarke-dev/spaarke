# Task 049: deploy Phase 3 to dev (record)

## Prepared before the deploy (2026-12-02)

| Item | Value |
|---|---|
| Code to deploy | PR #3537, merged to master as `3ede489696285db6dc384226eadfcfa7ee791b05` (owner: "Yes, merge on green"; CI 51 pass, 0 fail). |
| Candidate | uac-r2 builds it from the merge (live line + master), with the spike and the file probe carried on. Merge SHA sent to uac-r2 2026-12-02 ~12:40Z. |
| Owner's go | **Not given yet.** It must name the exact candidate SHA and be given in uac-r2's session. A merge go is not a deploy go. |
| Test recipient | Owner-approved: the owner's own Spaarke work mailbox (given in this session 2026-12-02). The address is kept out of the repo; it is in the shared session notes. |
| Test matter | Created on dev (`spaarkedev1`) 2026-12-02 through the Dataverse MCP, on the owner's instruction ("you can create a new test matter via dataverse MCP"). |

### Test matter

| Field | Value |
|---|---|
| `sprk_matterid` | `a95d1835-61ee-f111-84ea-00224829aef9` |
| Name | TEST - Copilot email send (mcp-r2 task 049, 2026-12-02) |
| Number | MCP-R2-049-TEST |
| Type / practice area | Commercial / Commercial Transactions |
| Secure | No, and no container of its own, so the send archives to `Communication:ArchiveContainerId` (the non-secure path, like most dev matters) |
| Status | Working (Active) |
| Owner | The owner's user, so the signed-in test user can read it |

Documents on the matter (owner uploaded 2026-12-02): `Brightwater Mutual NDA WP3.docx` (`21be120d-641a-4cc2-8ed5-c6f3444262f1`, 30,286 B), the attachment for the test send, which also exercises the per-attachment same-matter check; and the archived upload notice `Documents uploaded - document record_20261202_150821.eml` (`d782a135-62ee-f111-84ea-002248359bb2`).

## Deploy record

Reported by uac-r2, which ran the deploy (2026-12-02 ~15:3xZ):

| Item | Value |
|---|---|
| Owner's go | Given in uac-r2's session on the candidate SHA, which is where the go belongs. This session did not see the go itself; uac-r2 reports it. |
| Deployed | `e95ba7d7a8` = the previous live build `32928f2e2d` + master `3ede489696` (PR #3537), with the dev-only spike and file probe carried on. Verified here: `e95ba7d7a8` is "Merge commit '3ede489696' into HEAD". |
| Rollback | `32928f2e2d` (the previous live build) |
| Merge | Six list files conflicted with the spike and probe; both sides were kept. `SpikeReturnFileToolTests` gained email-compose in its resource list (dev line only). |
| After-deploy checks (uac-r2) | All 4 critical files match the build by SHA-256. `/healthz` 200. `tools/list` returns 30 tools, including `spaarke_compose_email` and `spaarke_send_email`. `resources/read ui://spaarke/email-compose.html` is byte-identical to the build (sha256 2FCA58F5…); the decisions widget also matches. `/healthz/catalog` is still 503, from known rows owned by other projects. |
| 31-minute gate | **PASS** (uac-r2), 15:25:51 to 16:01:46Z. 178 requests: 0 5xx, 7 4xx, 0 on external routes. Exceptions, none from 049: 4 Azure OpenAI 400s "Invalid schema for response_format Create_Task_From_Email" at 15:25:29Z during the deploy (known #2142/#2776/#2850); 1 BadImageFormatException (known #2549). All background jobs ran. Two failures are pre-existing: assigned-access-reconciliation (#3391), and the secure-record-isolation census (accepted on dev). After the gate: `/healthz` 200, 30 tools, decisions and email-compose widgets byte-identical to the build. |
| Publish size | 43.65 MB deploy package (previous live 32928f2e2d: 43.24 MB), +0.41 MB. Under the +5 MB and 55 MB thresholds. |
| Send tool hidden from the model | Signed-in `tools/list` on `/mcp/legal-operations` (uac-r2): `spaarke_send_email` `_meta` = `{"ui":{"visibility":["app"]}}`, exactly `["app"]`. For contrast, `spaarke_compose_email` = `{"ui":{"resourceUri":"ui://spaarke/email-compose.html","visibility":["model","app"]}}`. |
| Found | #3550: `scripts/Deploy-BffApi.ps1` checks that only 3 of the 5 widgets are embedded (it misses playbook-run and email-compose). No harm on this deploy. |

### Before the test send (snapshot 2026-12-02)

On matter `a95d1835-…`:
- 1 communication: `eac2a82f-62ee-f111-84ea-002248359bb2`, "Email: Documents uploaded - document record", Outgoing, Send, from the owner's upload.
- 2 documents.

Expected after one test send:
- 2 communications: the new one Outgoing, to the approved recipient, with one attachment;
- 3 documents (+1 archived `.eml`);
- nothing doubled.

### Test send, attempt 1 (~16:35Z): routed to Copilot's built-in Outlook send, not to Spaarke

The owner asked Copilot to send the test email. Copilot drafted it and sent it with its own built-in Outlook send (owner: "Copilot send"). No Spaarke tool was called:
- no `POST /mcp/legal-operations` after uac-r2's 16:02Z checks;
- no communication send request;
- no new `sprk_communication` anywhere (dev App Insights and Dataverse, checked at 16:41Z).

The email went straight from the owner's mailbox, so it is not filed to the matter.

**For 041 / routing-eval run C:** this is one observed miss for `spaarke_compose_email` against Copilot's native mail capability, on an email prompt that named the matter. Copilot's own Outlook send competes for "draft/send an email" prompts. Run C should include prompts that do and do not name Spaarke or the matter. A description fix should make the matter-filing reason explicit: use Spaarke when the email is about a Spaarke matter or must be filed to one.

Attempt 2: the owner names Spaarke in the prompt and presses Send in the Spaarke compose widget.

### Chat vs Cowork (owner, ~16:50Z, with screenshots)

The same prompt behaved differently on the two surfaces:
- **Copilot Chat** answered with Copilot's own Outlook draft card, which inserted the document as a SharePoint link.
- **Cowork** called `spaarke_compose_email` and showed the Spaarke widget, with the matter chip and a real attachment.

The owner wants one behaviour on both, so users don't have to know which surface to pick.

Research (researcher agent, 2026-12-02; `.claude/agent-memory/researcher/chat-vs-cowork-email-tool-routing-2026-12-02.md`):
- Microsoft documents no precedence between built-in capabilities and connector tools.
- The one GA lever Spaarke controls in Chat is a plugin-package **skill**. Chat skills are GA as of Nov 2026, for Copilot Premium only.
- Our package has only `spaarke-decisions`, so nothing steers email.
- Ranked options:
  1. a `spaarke-email` skill;
  2. sharper tool and connector descriptions;
  3. org prompts;
  4. a Spaarke-only declarative agent, which reverses the no-agent decision and does nothing for Cowork;
  5. waiting for Home routing (undocumented).
- Feeds task 041 and routing-eval run C.

The Cowork widget showed the suggested attachment as 0 B: filed as #3556.

### Test send, attempt 2 (Cowork, Spaarke widget, 17:00:53Z): PASS

The owner pressed Send in the Spaarke compose widget in Cowork ("it went through correctly"). Verified in Dataverse:
- **Exactly one new communication:** `3fca65ee-71ee-f111-84ea-7ced8ddb6f85`.
  - Subject "MCP-R2-049-TEST – Brightwater Mutual NDA WP3".
  - Outgoing, status Send, from the shared mailbox, sent by the owner.
  - Regarding MCP-R2-049-TEST, with 1 attachment.
- **One attachment row:** `53ca65ee-…` → document `21be120d-…`, `Brightwater Mutual NDA WP3.docx`. That is the matter's own document, so it is the same-matter attachment path.
- **Exactly one new archived `.eml`:** `49ca65ee-71ee-f111-84ea-7ced8ddb6f85`, related to that communication.
- **Totals after the send:** 2 communications and 3 documents, matching the snapshot plus one send. Nothing doubled.

## Checks

All checks done; 049 closed 2026-12-03.
- [x] `tools/list`: `spaarke_send_email` is app-only (`visibility ["app"]`), so the model view lacks it;
- [x] the compose widget opens (Cowork; in Chat, Copilot used its own Outlook draft, which PR #3560 addresses);
- [x] one test send archives one communication to the test matter: `3fca65ee-71ee-f111-84ea-7ced8ddb6f85`, plus 1 attachment and 1 .eml;
- [x] the briefing, search and Decisions widgets still render (Copilot Chat, 2026-12-03 ~13:50Z on c2bcac4773: briefing, search results and decisions windows all opened with data);
- [x] routing-eval run C prepared: `notes/routing-eval-C.md`, 2026-12-03. It covers all 19 model-visible tools, 8 prompts each, half of them naming Spaarke, plus 12 controls (164 prompts in all). The id-needing tools are tested as same-chat follow-ups. The table is handed to the owner, and task 041 tabulates the results.

## After 049: email routing fix (PR #3560)

| Item | Value |
|---|---|
| PR #3560 | Merged 2026-12-02 18:57Z as `5b3c0e476b2e5327b6b537f9dcddb44e728ca2df` (owner: "Yes, merge on green"). spaarke-email skill + package 1.1.0; sharper `spaarke_compose_email` description; #3556 attachment size; #3550 widget list + ArchTest guard. |
| Copilot package 1.1.0 | Built from bb431a94a2 (`spaarke-plugin.zip`, 5 entries: manifest, two icons, skills spaarke-decisions and spaarke-email). **Uploaded by the owner ~20:30Z** as a new version of app `68427ffa-ce23-4bed-9cdf-f1d6ed16eec4` (register row C3). Re-test from ~21:15Z, after propagation. |
| BFF part | **Live on dev since ~22:16Z as `37c0881fae`** (= `e0d810b019` + master `a27d25104e`, which carries #3560), deployed by uac-r2 on the owner's go in its session. uac-r2 checks: 30 tools; the `spaarke_compose_email` description starts "Use for: any email the user wants to draft or send about a Spaarke matter"; email-compose resource byte-identical to the build (sha256 8B7A9290…); decisions widget matches (44898B98…). **Gate PASS** (uac-r2, 22:10–22:50Z): 170 requests, the only 5xx its own `/healthz/catalog` probe (known 503), 0 exceptions, jobs clean apart from known #3391 and the accepted census; description and both widgets still match the build at the end. The previous build `e0d810b019` passed its gate (20:33–21:14Z). |
| Re-test | Copilot Chat and Cowork, the same matter-email prompt. Pass = both open the Spaarke compose widget; the suggested attachment shows its real size (after the BFF deploy). If Chat still opens Outlook's draft card: decision on a Spaarke-only declarative agent (reverses the no-agent decision). Chat skills need Copilot Premium. |

### Hand checks, 2026-12-03 ~13:50Z (dev BFF c2bcac4773, package 1.1.0), run in the browser pane as the owner

| # | Surface | Prompt | Result |
|---|---|---|---|
| 1 | Copilot **Chat** | "Draft an email to me about matter MCP-R2-049-TEST and attach the Brightwater Mutual NDA WP3 document." (no "Spaarke") | **PASS.** Spaarke email window (not Outlook's card); matter chip; To filled; attachment Brightwater Mutual NDA WP3.docx **29.6 KB** (#3556 fixed); Copilot: "Not sent". Not sent. The routing miss from 049 attempt 1 is fixed by the spaarke-email skill + description. |
| 2 | **Cowork** | same | **PASS.** Same window, same attachment. Not sent. Cowork noted the matter now holds two copies of the NDA (see below). |
| 3 | Chat | "Show my Spaarke daily briefing" | **PASS.** Briefing window with counts and AI summary. |
| 4 | Chat | "Search Spaarke for Brightwater" | **PASS.** Search results window (MAT-000113 Brightwater and Acme Mutual NDA). |
| 5 | Chat | "What decisions are waiting for me in Spaarke?" | **PASS.** Decisions window, 32 items by category. |

### Finding: a second copy of the sent email on the test matter (not from the send)

The matter has 5 documents, not 3. Documents `70ac155b-…` (`2026-12-02_MCP-R2-049-TEST – Brightwater Mutual NDA WP3.eml`, 42,559 B, `sprk_emailmessageid` set, related to communication `3fca65ee-…`) and its child `85ac155b-…` (`Brightwater Mutual NDA WP3.docx`) were created at 2026-12-02 20:38:42Z by the **Outlook add-in save path**: App Insights shows `GET /api/office/communications/by-message-id/{id}/suggestions` from the owner at 20:37:39Z, then `UploadFinalizationWorker` job `5eac155b-…` ("User selected 1 attachments … Created child document 85ac155b"). So the sent email was saved again from Outlook ~3.5 h after the Spaarke send; the send itself filed exactly one communication and one `.eml`.

Open question for the owner: was that save intentional, and did the add-in say the email was already filed? Context: the Spaarke-send archive `.eml` (`49ca65ee-…`) stores no `sprk_emailmessageid` (known: `DocumentUrlIdentityResolution.cs:76`), so key-based duplicate checks on the `.eml` miss it; the add-in linked the new row to the same communication but still filed a second `.eml` and attachment. Outlook add-in is not an r2 surface; file to its owner if it is a defect.

**Closed (owner, 2026-12-03):** the owner may have saved the email from Outlook; not treated as a defect, no issue filed. Same pattern: communication `5dad8c34-…` (Incoming, no attachments, created 2026-12-03 14:24Z) is the attempt-1 email (Copilot's own Outlook send, document as a SharePoint link) saved to the matter from Outlook with the add-in.

### Owner send from the widget, 2026-12-03 14:46Z: PASS

Owner pressed Send in the Spaarke compose widget (Cowork subject "MCP-R2-049-TEST – Brightwater Mutual NDA WP3"); arrived in the owner's mailbox with the 30 KB attachment. Dataverse: communication `29cf6148-28ef-f111-a5ed-002248359bb2` (14:46:14Z); one attachment row `6bcf6148-…` → document `21be120d-…` (the matter's NDA); one archived `.eml` `4acf6148-…` (14:46:17Z). Nothing doubled for this send.

Owner feedback: the tracking footer ("This message is filed with Spaarke regarding … Ref: <signed token>", `CommunicationService.ApplyTrackingFooterAsync`, `TrackingFooterOptions`) is confusing and takes a lot of space; make it more discreet.

### Footer check after #3595, 2026-12-03 23:57:59Z (dev BFF 8bd9d9aa4f): PASS

On the owner's instruction ("You send it"), mcp-r2 sent one email to the owner's own mailbox from the Spaarke email window in Copilot **Chat** (browser pane, owner's account):
- Subject "MCP-R2 footer check 2026-12-03", regarding MCP-R2-049-TEST, no attachments.
- The prompt named Spaarke, and Chat opened the Spaarke window. To was empty ("recipient address not populated") and had to be typed in.
- Widget: "Email sent. It was filed under the matter in Spaarke." Dataverse: communication `9ddb265e-75ef-f111-a5ed-002248359bb2`.

The received message (owner's inbox, from the shared mailbox) ends with:
- The footer as its own paragraph: `font-size:8pt; color:#8a8a8a; border-top:1px solid #e0e0e0; margin-top:16px; word-break:break-all`.
- The text "This message is filed with Spaarke regarding a Spaarke record. Ref: <token>". Small grey text under a faint line, as #3595 intended.

`sprk_body` stores the body without the footer: the footer is added at send time, not filed.

### Search open buttons (#3636) on dev ace5b6e053, 2026-12-04 ~14:15Z (Cowork, browser pane, owner's account)

The owner signed in. mcp-r2 asked Copilot "Search Spaarke documents for Brightwater". Copilot opened Cowork, which showed the Spaarke search window.

- **Buttons:** every document hit has "Open in browser". The .docx hit also has "Open in Word", and the .eml hits have no desktop button, as designed.
- **Open in browser: PASS.** Copilot asked "Open external link?" and showed the document's `spaarke.sharepoint.com/.../Doc.aspx?...action=default` address. mcp-r2 pressed "Open link". The browser pane then blocked the new tab, because a popup opens only from the user's own click, not an agent's. No warning bar appeared, so the host took the link.
- **Open in Word: FAIL, host policy.** Copilot showed "This link was blocked for safety." The widget then showed its own notice: "Copilot did not open the desktop app. Use Open in browser." Cowork refuses the `ms-word:` protocol link. Chat was not tried.

### Owner decision after the #3636 check (2026-12-04)

The owner chose to remove the "Open in Word / Excel / PowerPoint" button and keep "Open in browser". Word Online's own "Open in Desktop App" opens the same document, and edits save back to it. The owner declined a "Download a copy" button: a downloaded file is a disconnected copy, and its edits do not save back to Spaarke. PR #3649 (widget-only; 171 + 49 tests pass; 908,161 B). After it merges, it goes to uac-r2 for the next candidate.

### #3649 dev check — PASS (2026-12-04, dev BFF 2c7a4879e3, ~17:35Z)

uac-r2 deployed 2c7a4879e3 (ace5b6e053 + master 7ef5d4f70d) on the owner's per-SHA go. The served search-results widget hash 1351B24A…C19C4 equals the build. Copilot Cowork, browser pane, owner's account, prompt "Search Spaarke documents for Brightwater":
- The widget rendered, and every hit shows only "Open in browser", including the .docx hit "Brightwater Mutual NDA WP3 - Redline with Comments (internal).docx". No Word button.
- Open in browser on that .docx → Copilot's "Open external link?" dialog with the spaarke.sharepoint.com contentstorage Doc.aspx URL. I pressed Cancel; the link itself was proved in the #3636 check.

### Master 4dd3153167 on dev (`4890f7f3fb`, LIVE 2026-12-05 22:01:39Z): checks

uac-r2 deployed `4890f7f3fb` (the spike base + master 4dd3153167, which carries #3712 and #3717) on the owner's per-SHA go. uac-r2 GATE PASS (30 minutes: 0 5xx, 0 exceptions, no new failure codes; rollback 82100e5dfb). These calls were made over MCP from mcp-r2's workstation:
- **Compose schema (#3717): PASS.** In `tools/list`, the `to` and `cc` items of `spaarke_compose_email` carry `maxLength` 320.
- **list_documents order (#3206 / #3712): PASS.** Documents come newest first, ordered by `modifiedon` and then id, and `hasMore` is set when there is another page. No dev matter has more than 50 documents, so a full 50-row page could not be checked.
- **Search timing (#3714):** improved, but not consistently under 5 s at limit 50. Times are 1.1 to 7.3 s; indemnity at limit 50 (43 hits) took 7.3 s. Posted on #3714, which stays open.
- **Telemetry gap:** only 1 of the 7 searches reached App Insights. Filed as #3752 (D-042-4).

### Tasks 019 / 029 / 039 live checks on dev `4890f7f3fb` (2026-12-05 ~22:55–23:05Z, owner "you can proceed with these")

The calls ran over MCP and REST from mcp-r2's workstation, as the owner's account. The browser pane was signed out, so the checks inside Copilot and the Console wait for the owner to sign in.

**019:** `POST /api/agent/message` → **404** (the legacy agent route is gone) and `/healthz` → 200. Runbook E1 (the tenant Registry rows) is still the owner's step; it is not confirmed here.

**029/039, one call per tool.** 30 tools listed, including `spike_*`.
| Tool | ms | Result |
|---|---|---|
| get_portfolio | 1,566 | ok |
| list_playbooks | 1,100 | ok (20 per page, more on page 2) |
| find_records | 1,817 | ok |
| search_documents (limit 5) | 2,020 | ok |
| list_documents | 650 | ok |
| get_document | 3,098 | ok; over the 3 s read bound once (single sample) |
| list_tasks | 666 | ok (51 matching; the first page is 50) |
| get_task | 727 | ok |
| create_task (on the test matter, `regardingRecordType` 1) | 6,249 | ok; single sample, compare #3730 |
| complete_task | 2,030 | ok |
| get_matter_finance (test matter) | 658 | isError `finance.summary.not_found`: no snapshot for this matter, same as REST (F3) |
| get_briefing | 5,278 | ok (152 highlights); within the new 20 s bound (D-042-briefing-bound) |
| show_decisions | 2,318 | ok |
| compose_email | 721 | ok (a draft, not sent) |
| run_playbook (summarize-document-for-chat@v1, test document) | 4,657 | started run `7841636d-…`, which completed in 4 s |
| get_playbook_run | 585 | completed, 1 node |
| get_playbook_run_results | 1,450 | **"finished, but its results could not be saved"**: see the defect below |
| start_analysis (test document) | 2,662 | created analysis `8c903ff1-…` (Draft, not run) |
| get_analysis | 606 | ok |
| get_matter_summary | 2,601 start, then 830 cached | ok (task 012 §7) |

Test data: task `8c31a495-…`, created and then completed. Analyses `8c903ff1-…` and `73a59297-…` are both named TEST / "Copilot playbook run", on the test document.

**Defect #3757 (D-039-1): no Copilot playbook run's results are ever saved.** All six `sprk_analysis` rows named "Copilot playbook run …" on dev (2026-12-03 to 2026-12-05) are still Draft, with `modifiedon` equal to `createdon` and no working document. So `spaarke_get_playbook_run_results` can never show results. Root cause in #3757.

**FR-13 restart check (owner go): PASS.**
- `az webapp restart` on spaarke-bff-dev at 23:02:09Z; `/healthz` was 200 again at 23:02:21Z. uac-r2 was told first.
- Run `7841636d-…`, started 22:59:24Z (before the restart), reads back after it:
  - over REST, `GET /api/ai/playbooks/runs/{id}` → 200, state 2 (completed), with the same started and completed times as before;
  - over MCP, `spaarke_get_playbook_run` → completed.
- The Binding run `cd39b901-…` (matter summary, no playbook id) answers 404 on that REST route, before and after the restart. The route is keyed to a playbook, so it does not serve Binding runs; MCP reads the run.

**Routing eval runs A and B:** the owner delegated the open question ("you can proceed with these"). mcp-r2 counts A and B as covered by run C, which ran with every tool listed, a superset of A's and B's tool sets. Run D re-runs the misses. `notes/routing-eval-A.md` and `-B.md` are not written.

### Candidate 64 (`4ade5f9186`, LIVE 2026-12-06 14:01:26Z): checks

uac-r2 deployed it with the owner's go: 4890f7f3fb + master 1d8f6e0a59, which carries #3730, #3731, #3732 and #3767. **GATE PASS** 14:01–14:32Z (40 requests; one transient Dataverse reset on code this build did not change, filed by uac-r2 as #3792). Rollback: 4890f7f3fb. These calls were made over MCP from mcp-r2's workstation; times include one network round trip.
- **#3767 / #3757: PASS.** Three `spaarke_run_playbook` runs (summarize-document-for-chat@v1) completed, and `spaarke_get_playbook_run_results` returned `available` with 1 section each. Their `sprk_analysis` rows have `sprk_analysisstatus` Completed and `sprk_completedon` set, and `statuscode` stays 1 (Active). Known limit: the record's Status Reason column still reads "Draft"; the workflow status column reads Completed.
- **#3716 start:** 6,702 ms on the cold first call, then 2,926 and 2,878 ms; before the fixes, 6.3–6.5 s. Warm starts meet the 5 s bound.
- **#3714 search:** 1.3–4.9 s at limits 20/50; indemnity at 50 (43 hits) dropped from 7,306 to 2,181 ms. All under 5 s, with agreement close to it (4.9 / 4.2 s).
- Posted on #3716, #3714 and #3757 (closed by the PR). #3716 and #3714 stay open for one more sample at a later point.
- **Second sample (2026-12-06 ~17:45Z, same build), issues updated:**
  - #3714 search: 4.3 / 3.4 / 1.2 / 3.2 / 2.1 / 2.3 s for the same 6 queries. All 12 samples were under 5 s, so #3714 is **closed**.
  - #3716 start: **6.6 s**, then 2.9 and 3.1 s. The first start after an idle period is reproducibly ~6.6 s; warm starts meet the bound. #3716 stays **open**, retitled to the first-start cost. App Insights holds only 9 of about 30 requests from this window (#3752), so the first call can't be broken down until #3752 is understood.
  - All three runs completed and their results read back as `available` (#3757 holds).

### Telemetry sampling A on dev (2026-12-06 19:14:55Z, owner "Yes, A now + B")
- `OTEL_TRACES_SAMPLER=microsoft.fixed_percentage`, `OTEL_TRACES_SAMPLER_ARG=1.0` set on spaarke-bff-dev (code unchanged, candidate 64). healthz 200 from 19:16:00Z. BEFORE/AFTER sent to uac-r2 and specialist-legal-agents-r1.
- **Check: PASS.** One MCP session, 1 initialize plus 15 tool calls (19:17:04–19:18:26Z): 16 of 16 request rows and 15 of 15 "MCP tool … completed" log lines recorded; no `microsoft.sample_rate` on rows since the restart.
- Same run: starts 7.1 / 3.0 / 2.9 s (client), searches 1.4–4.5 s; all runs completed with results `available`. #3716 first-start breakdown posted on the issue.
- Remove both settings once the request-first sampler (#2158 PR) is live.

## Candidate 65 (b841ac0897) on dev, 2026-12-07: telemetry fixes verified
Live 05:36:57Z (uac-r2, owner go). It carries #3817, #3825, #3830 (sampler) and #3840 (log defaults). The startup trace "Trace sampling: mode=RequestFirst requestRatio=1 backgroundRatio=0.01" was logged at 05:36:57Z.

First ~5 minutes after 05:38Z, compared with 04:30–05:30Z:

| Signal | Before | After |
|---|---|---|
| Requests | 9/min | 9/min; all carry `microsoft.sample_rate`=100 (every request kept) |
| Dependencies | 967/min | 82/min: 307 rate-100 rows (under requests/consumers), 102 rate-1 rows (1% background) |
| AppTraces | 2898/min | 1352/min: Azure.Identity Information 1220/min → 0; HttpClient Information 546/min → 0 |

The remaining traces are mostly the dev Debug level, kept by owner choice (2026-12-06).

Next: after uac-r2's GATE PASS and its GoLive restart, remove the dev `OTEL_TRACES_SAMPLER` and `OTEL_TRACES_SAMPLER_ARG` settings (inert under RequestFirst), with BEFORE/AFTER notices.

## Stopgap A removed, 2026-12-07 (owner go "Yes, remove them")
- Removed `OTEL_TRACES_SAMPLER` and `OTEL_TRACES_SAMPLER_ARG` from spaarke-bff-dev at 14:15:51Z. Setting names went from 244 to 242; only those two differ.
- After the restart: the sampler startup line `mode=RequestFirst requestRatio=1 backgroundRatio=0.01` at 14:16:27Z; `/healthz` 200 at 14:17:02Z.
- First job ticks: record-repair-pass `success=True` at 14:20:06Z. Assigned-access-reconciliation shows the same counts as before the restart (#3391 fail-closed, known).
- BEFORE/AFTER notices went to uac-r2 and specialist-legal-agents-r1.

## #3801 closed, 2026-12-08 (owner "Yes, close it")
Billable `Usage`, 6-hour bins: 1,200 MB (12-07 00–06, before the fix) → 350 → 230 → 226 MB. Steady state is about 0.9 GB/day, down from 2.94 GB on 12-06 and below the 1.7–1.95 GB/day baseline of 12-03 to 12-05.

## Browser checks after the owner's sign-in, candidate 66 (5e9f2c610c), 2026-12-08 ~03:10–03:25Z
Run in the browser pane on the owner's account. uac-r2 reported candidate 66 live at ~03:01:40Z (GATE PASS, 30 tools).

| # | Surface | Check | Result |
|---|---|---|---|
| 1 | Copilot **Chat** | "Show my Spaarke daily briefing" | **PASS.** Briefing widget (MCP App iframe): 151 notifications across 6 categories. |
| 2 | Chat | "Search Spaarke for Brightwater" | **PASS.** Search-results widget with "Open in browser" on each hit; 2 Brightwater matters. One `.eml` hit reads "in matter Unknown Matter": the index parent name. Known as #1516; not filed again. |
| 3 | Chat | "What decisions are waiting for me in Spaarke?" | **PASS.** Decide widget: 32 items (10 invoice decisions, 22 approve or rebudget). |
| 4 | Console (`sprk_spaarkeai`, spaarkedev1) | Worklist | **PASS.** 85 work items: 32 to decide, 53 to do. |
| 5 | Console | Event list | **PASS.** The worklist's Do list shows overdue tasks and to-dos (53). |
| 6 | Console | Daily Briefing workspace | **PASS.** 151 updates, 48 overdue, 50 documents, 52 matters and projects; the AI summary was generated on load. Opened as a tab from Manage Workspaces; nothing saved. |
| 7 | Console | A playbook run | **Not run here.** The Console's playbook entry points (Summarize a document, Quick Start → NDA Analysis) need a file upload, which the browser pane cannot do. The wizard was cancelled before any record was created. A free-text "summarize" request in the Assistant answered from search, without starting a run. Playbook runs on this build path were proven over MCP and REST (candidate 64 checks above). |

019, 029 and 039 browser-pane parts are done, apart from #7. 029's Decisions widget, and 039's briefing and search widgets, were also seen in Chat on 2026-12-03.

## Browser checks on build 110, 2026-12-29 17:14–17:22Z (owner "Yes run the remaining checks and the save failed fix")
Build: the release coordinator named 314d0cb403 for build 110, which contains #4793 (7c8fe6bcde). The app's last deployment is 2026-12-29 12:11:55Z. `/healthz` 200. The deployed SHA itself was not read from the server.

| # | Surface | Check | Result |
|---|---|---|---|
| 7 | Console page `sprk_spaarkeai` | A playbook run (019's last open check) | **PASS.** Summarize a document with the repo's synthetic `nda-01-bluefin-harbor-mutual.docx`: TL;DR and summary shown; `POST /api/workspace/files/summarize` 200 in 6.5 s. Run on the page opened directly, because the pane's upload tool cannot reach the app's frame. Cancelled after the result; nothing saved. |
| 4 | Console in the app | Worklist | **PASS.** 98 items: 37 to decide, 61 to do. |
| 3 | Copilot Chat | Decisions widget | **PASS.** 37 items, the same counts as the Console. |
| 1 | Chat | Briefing widget | **PASS.** 98 updates; tool time 10.8 s. |
| 2 | Chat | Search widget | **PASS.** 2 Brightwater matters. |
| 8 | Chat | Results of coded run cd39b901 (matter summary, test matter) | **PASS on the card** (TL;DR, Summary). Copilot's text says the results are missing: #4894. |

**#4793 ("could not be saved" → "no results"): not exercised live.** It needs a coded run on a record whose Binding is not Work Product. Dev has 23 run rows and none is that shape. No chat capability there can make one: the only coded chat Binding is "Summarize the current matter" (Work Product); the others are the briefing's two, which are not chat capabilities. The fix rests on its regression tests, which failed before it and pass with it. Changing a shared Binding on dev to force the case was not done.
**Chat run 72a396cc (prompted, no record):** `spaarke_get_playbook_run` answers not found. The tool covers runs started with `spaarke_run_playbook`, so this is expected.
**#4883 (decisions shown unasked):** not seen in this session; `spaarke_show_decisions` ran once, for the prompt that asked.

019, 029 and 039 are complete.

## #4894 Chat checks after build 110

Prompt: "Get the results of Spaarke playbook run cd39b901-6cd5-48e3-9414-08f30982c3a0", a new chat each time. The card showed TL;DR and Summary every time.

| Build | Fix | Result |
|---|---|---|
| 112 (2026-12-30 05:30Z) | #4917: "shown to the user in the run card, not in this reply" | **FAIL.** The text said the output was not included and sent the user to the Console. |
| 113 (2026-12-30 09:06-09:13Z) | #4959: instruction-style note in the result | **FAIL, regression.** Copilot refused to answer: 3 of 3 chats, and 1 of 1 on completed run 7841636d. Controls answered normally: failed run cffc6d34 (no note), document search (46 rows). |
| 114 (2026-12-30 15:27-15:31Z) | #4971: one factual sentence | **PARTIAL.** No refusal (0 of 4). Points to the card, not the Console (4 of 4). On "get the results" it still adds that the output was not included in the API response (3 of 3). |

Lesson: a tool result states facts, not orders. The search note (#4238) is instruction-style and is not refused, so the trigger is some of the #4959 wording, not every instruction.
