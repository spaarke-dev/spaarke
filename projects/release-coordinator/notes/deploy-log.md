# Deploy log

Newest first. One section per deploy or rollback: date, surface, commit, who asked, checks, read-back, watch result, rollback target.

## 2026-12-31 — Dev build 124: LIVE, stop-first

- **Commit:** `cfea77076ea200f59c174c96c9a9cccbb3e0aefe` (on master), server only. Console and pages unchanged (`4d27aac7bf49`, `072a9521f120`).
- **In it:** #5089 (IP, first filing right of a family), #5093 and #5095 (rules-engine; a Task due today is under Upcoming in the Daily Briefing), #5094 (rre-414, stricter check for ordinary IP rights), #5097 (a test), #5092 (data-onboarding, a script the build does not run).
- **Gates:** full tests 52952336936 (15 Passed!, 0 Failed!), CI 52952120962 (seam tests; ArchTests 1640 + 3075 + 880, 0 skipped), 247 setting names unchanged before and after. AGREE uac-r2 (stop-first too), rules-engine, IP on the full commit.
- **Method:** `Deploy-BffApi.ps1 -StopFirst -SkipBuild` from the commit's own worktree, by the rules in `stop-first.md`; the script passed over two slots (a job's "completed" line was missing) and took 12:12:50Z. Stop command 12:13:38Z, Stopped 12:13:49Z, old process proven ended 12:14:25Z and again 12:15:03Z, 4 of 4 critical files equal while stopped, started 12:15:09Z, healthy 12:16:02Z. **Down for 144 s.** One process start (12:15:58Z), no telemetry in between, 0 exceptions in the first minute.
- **Read-back** 12:17:00Z: exact commit, on master, healthz and healthz/dataverse 200, api/me anonymous 401. The first try at 12:16:16Z stopped on `git fetch` ("incorrect old value provided": another session fetched at the same second), not on the server. Queues 0 active, dead letters unchanged.
- **Way back:** server 123 `74fdbe80a6` alone, stop-first (snapshot `C:/wtbffe-cfea77076e/deploy/rollback/wwwroot-20261231T113125Z`); nothing to count, IP locks stay.
- **Watch 12:13Z to 12:47Z PASSED:** 59 requests, 0 with 5xx, 0 exceptions, one process start, no lock fault, no file move. First completed runs: `secure-child-share-reconciliation` 12:17:10Z, `secure-child-reconciliation` 12:20:04Z; 16 of 16 and 9 of 9 runs good. The switched-off rules jobs run with 0 items in a few ms. Queues 0 active and dead letters unchanged at 12:52:44Z. Intake's 401s are its expired sign-in.
- **IP PASS** (12:54Z to 12:59Z): a right of the family is taken as first filing right, one of another family is refused with nothing changed, clearing works; facts of a right with a parent complete; its rows deleted. Not tried: a screen (none yet).
- **rules-engine PASS** (13:01Z, #5095): own test Tasks due today and tomorrow are under Upcoming, not under Overdue; read through the server's route, not on the Console screen; all three test Tasks deleted. A new Task shows after up to 2 minutes (cached list, as before). No look open.

## 2026-12-31 — Dev build 123: LIVE

- **Commit:** `74fdbe80a65c3051b88825fb4e48b74a5523050f` (on master), server only, the usual way. Console and pages unchanged.
- **In it:** #5088 and #5091 (ai-consolidation), #5090 (data-onboarding, list entries only; no script run), #5081 (the deploy script).
- **Gates:** full tests 52934313640 (15 Passed!, 0 Failed!), CI 52933656504 (seam tests; ArchTests 3071 + 880 + 1638, 0 skipped), 247 setting names unchanged. AGREE uac-r2 on the full commit; IP told, no objection.
- **Times:** started 10:47:07Z, 4 of 4 critical files match, read back 10:49:00Z (exact commit, healthz and healthz/dataverse 200, api/me anonymous 401). Queues 0 active, dead letters unchanged.
- **Way back:** server 122 `5b3e41f0cd` alone (snapshot `C:/wtbffe-74fdbe80a6/deploy/rollback/wwwroot-20261231T090715Z`); nothing to count, IP locks stay.
- **Watch 10:47Z to 11:19Z PASSED for 123:** 117 requests, 0 with 5xx, one process start (10:48:26Z), no lock fault, no file move, no job that failed for good; queues 0 active and dead letters unchanged at 11:25:00Z. Intake's 401s from 11:08Z are its expired sign-in.
- **Found, the usual way itself:** the OLD process went on for about 30 s after its files were replaced (about 10:48:04Z), 10 s of it beside the new one, and misread them: 4 `BadImageFormatException` and 2 `InvalidOperationException` ("Unable to resolve service") between 10:48:06Z and 10:48:36Z, the first in telemetry in 4 days. The two access jobs that start at the even minute (`secure-child-reconciliation`, `secure-child-share-reconciliation`) failed there on each try I can see (attempts up to 10:48:30Z); their runs in the new process ended normally (10:51:16Z). Stop-first does not have this window. uac-r2 checked it: all three tries of both jobs failed and left nothing wrong; the first full pass in the new process (10:54:25Z) found everything already correct, both alerts closed. Stop-first is the normal way on dev from now on (`stop-first.md`).
- **ai-consolidation PASS** (10:50Z to 10:53Z): three turns in its own marked chat, each with the expected outcome. No look open.

## 2026-12-31 — Dev build 122: LIVE, first stop-first deploy

- **Commit:** `5b3e41f0cd76077a91b35dafbf022cbc006858c8` (on master). Server, then page `sprk_invoicereviewpage`; Console unchanged (`4d27aac7bf49`).
- **In it:** #5061 and #5086 (rre-414, one reading of an IP right's facts), #5065 (ebilling, an unanswered caller is a try-again; server and page), #5084 (uac-r2, a .msg from storage).
- **Gates:** full tests 52921247672 (15 Passed!, 0 Failed!), CI 52921110989 (seam tests; ArchTests 1638 + 880 + 3071, 0 skipped), 247 setting names unchanged. AGREE uac-r2, rules-engine, IP on the full commit.
- **Method:** `Deploy-BffApi.ps1 -StopFirst -SkipBuild` from `e2cd3a1e6c` (#5081), its first live run. Stop command 08:08:00Z, app Stopped 08:08:07Z, old process proven ended 08:08:40Z at the first question, deployed 70 s after the stop command (08:09:10Z), app still Stopped and end proven again 08:09:18Z, 4 of 4 critical files read and equal while stopped 08:09:22Z, started, healthy 08:10:16Z. **Down for 136 s.** Queues 0 active before and at 08:10:53Z, dead letters unchanged. The script had to ask once each time. The app's telemetry agrees: last line of the old process 08:08:10.2Z, first of the new one 08:10:09.8Z, no overlap. The old process still logged 3 s after Azure said "Stopped", so the state alone proves nothing; the 30 s wait and the log check are needed. No "shutting down" line, which is usual here (2 of 21 starts in 3 days).
- **Read-back** 08:10:35Z: exact commit, healthz and healthz/dataverse 200, api/me anonymous 401. Page 08:10:49Z, `072a9521f120`.
- **Way back:** server 121 `b9906fcb8a` (snapshot `C:/wtbffe-5b3e41f0cd/deploy/rollback/wwwroot-20261231T074028Z`), then page file `4597199b0e6e` (`sprk_invoicereviewpage-20261230T210616Z.html`). Nothing to count; IP locks stay.
- **Watch 08:08Z to 08:41Z PASSED:** 97 requests, 0 with 5xx, 0 exceptions, no failed job message, no lock fault, no file move, one process start; no `check_unavailable`; no-access job 6 of 6 ok; `secure-child-share-reconciliation` normal again. Queues 0 active and dead letters unchanged at 08:45:52Z.
- **Cut off by the stop:** one run of `secure-child-share-reconciliation` (started 08:08:00.0Z; it logged updated=0, granted=0, revoked=0 and then only reads until 08:08:10Z). Its next runs ended normally at 08:13:19Z, 08:15:12Z and 08:16:39Z and changed nothing; their higher item counts (3,542, 3,053, 721) come after every restart. `secure-child-reconciliation` ended normally 08:16:35Z.
- **uac-r2 PASS** (08:14Z): a .msg saved, indexed, To and Cc read; test document, file and index entry deleted. uac-r2 accepts the stop-first run; it can be used again on dev under the same rules.
- **IP PASS** (08:48Z): facts of both test rights equal to 121 in every field (85 and 101); its eight marked rows deleted, counts as before. No look open.
- **ebilling PASS** (08:14Z, reading only): two invoices open on `072a9521f120`, the page's reads all 200. The "try again" answer rests on its tests; one 404 in the browser console not traced.

## 2026-12-31: Dev build 121, `b9906fcb8a1f1ebb86d90bacd930a9cb1b2c708f`, server and Console

- **Times:** started 06:12:04Z, deploy done 06:13:50Z, read back 06:13:57Z (exact commit, healthz and healthz/dataverse 200, api/me anonymous 401, 4 critical files match). Console 06:14:13Z, live `4d27aac7bf49` = the CI bundle of run 52906601399 from this commit. healthz/catalog 200. No setting, schema, role or row.
- **New since 120:** #5062 (IP, an unanswered caller question is a fault), #5069 and #5075 (ai-consolidation, short files in all-files questions; Console: a chat's own suggestions), #5066 (messaging, thread name limit), #5073 (uac-r2, To and Cc of a .msg), #5074 (mcp-r2, a playbook run reads its document), #5077 (data-onboarding, reports), #5072 (rules-engine, daily renewal check, off), #5078 (ontology, "try again"), #5063 and #5079 (script and CI). Not in it: #5061, #5065.
- **Gates:** full tests SUCCESS (run 52906712261, 15 "Passed!", 0 "Failed!"), CI 52906601591 green with all three ArchTests parts (5,582 passed, 0 skipped); BFF seam tests skipped there (Console-only change), green on `d58e36e650`, no server change after it, accepted by uac-r2. AGREE of uac-r2, IP and rules-engine. 247 setting names unchanged, `Rules:RenewalCheck:Mode`, both `OnboardingAdmin` settings, both IP switches and the Copilot door absent. Start checks 06:10:52Z: 0 active, 0 writes in 10 minutes, 0 file moves; queues 0 again 06:12:46Z.
- **onboarding look PASS:** stage start and validation report without a token = 401 (06:14Z).
- **Way back:** server 120 `4bd8b74469` (snapshot `C:/wtbffe-b9906fcb8a/deploy/rollback/wwwroot-20261231T053757Z`), then the Console file `ecece69571ee` (`sprk_spaarkeai-20261230T210542Z.html`). Nothing to count, the IP locks stay; ask uac-r2 first unless dev is down; same start rule.
- **mcp-r2 #5074 PASS:** from Copilot Chat, "Document Summary" on one .docx completed with a summary of the document's own text; two documents in one call refused with `playbook.single-document-required`, nothing started.
- **ontology #5078 PASS** (06:15Z to 06:18Z, own marked record): a decision 200, one record, the task completed, the Signal closed; the identical request again 200 with the same record, no second one. The "no answer" case rests on its tests.
- **uac-r2 #5073 FAILED, no way back needed:** a saved .msg that comes from storage is not read at all ("Stream must support seeking"), so To and Cc could not be seen. Older than 121 by reading the code, no older build tested; a direct upload in a form is not affected. uac-r2 writes the fix for 122 and repeats the look. Its test at about 06:20Z leaves two failed send-to-index results and one logged error in the watch; test document deleted.
- **ai-consolidation #5069 and #5075 PASS** (06:16Z to 06:27Z): an all-files question in a 20-file chat read all 20 (4 unread before); an action started in one conversation shows the short notice in the next one, not its result; suggestions, a pending file and an upload carry nothing over. Not tested: two people.
- **IP PASS** (ended 06:54Z): one marked family with two rights, a stage and a date change, no 5xx; the after-create step of #5024 seen live; #5062 only on its ordinary path, the "no answer" case rests on its tests. Rows "TEST IP 121" (1 family, 2 rights, 1 link, 1 Action, 3 job rows) stay until 122 is live and compared.
- **Looks open:** uac-r2's .msg look (after #5084).
- **Watch 06:12Z to 06:44Z PASSED:** 312 requests, 0 with 5xx, no 4xx except the usual 401s, one process start, no failed scheduled job, no lock fault, no event taken twice, no file move; queues 0 active and dead letters unchanged at 06:47:39Z. No line with `access_not_checked`; decision route 2 x 200. Explained: uac-r2's .msg test (3 exceptions, 2 errors); one 15-second Dataverse timeout at 06:25:38Z (worklist answered 200 after 17 s, without claim facts); one Dataverse 500 and the known 400 on `sprk_externalrecordaccesses`. One more item is with ai-consolidation, in its session.
- **rules-engine, first runs of `rules-renewal-check`:** 06:15:00Z and 06:30:00Z, success, 0 items, 13 ms and 1 ms; no line names `sprk_renewalcheck`. The code `renewal_check.off` is not in the log lines.

## 2026-12-31: Dev build 120, `4bd8b744690a3dd15dc8dca5b988256571af66b5`, server and `sprk_ipadministration`

- **Times:** started 04:32:00Z, deploy done 04:33:40Z, read back 04:33:47Z (exact commit, healthz and healthz/dataverse 200, api/me anonymous 401, 4 critical files match). Page `sprk_ipadministration` published 04:34:11Z, live `13a17bcf54cf` = build. Console unchanged `ecece69571ee`. healthz/catalog 200. No setting, schema or role.
- **New since 119:** #5018 (IP owner team and role: scripts, control plane, not run), #5024 (a row created directly runs the after-create step), #5050 (IP follow-up job also for the renewals setting), #5052 (script), #5049 (data-onboarding, stage start, off), #5047 (ebilling, late failure), #5053 (rre-414), #5056 and #5060 (messaging, emails), #5055 (mcp-r3, create form).
- **Gates:** full tests SUCCESS (run 52890625800, 15 "Passed!", 0 "Failed!"), three ArchTests parts and BFF seam tests green; AGREE of uac-r2, rules-engine (with rre-414) and IP; 247 setting names unchanged, `OnboardingAdmin:*`, both IP switches and the Copilot door absent; start checks 04:30:47Z: 0 active, 0 writes in 10 minutes, 0 file moves; queues 0 again 04:32:45Z.
- **onboarding look PASS:** stage start without a token = 401 (04:34Z).
- **Way back:** server 119 `c3f30e53a5` alone (snapshot `C:/wtbffe-4bd8b74469/deploy/rollback/wwwroot-20261231T033855Z`), nothing to count, the IP locks stay, the page may stay (old one: `sprk_ipadministration-20261230T051152Z.html`); ask uac-r2 first unless dev is down; same start rule.
- **messaging, archived emails PASS on the server** (3 existing test emails, each file returned with 200, text right). The email page itself shows the stored text, because its archive lookup names a missing column (#3487, older than this build). Not seen live: the after-create step of #5056 (no email arrived or saved since).
- **messaging, saved email PASS on the server** (word-add-in's marked test save 04:51:14Z, 202): filed on the test matter, owner and access permission as on a save before 120, archived file 200. The after-create step left no trace to read, so this shows an unharmed save, not that the step did work. The Outlook screen itself was not used.
- **IP PASS** (reported 2026-12-31, clean-up ended 05:13Z): one new right with owner, unit and family stamp, one date change, the test writes for #4958. All ten IP tables back to 0 rows, no change request left. uac-r2 decides whether 111 counts as open again.
- **mcp-r3, single check PASS** (05:09Z to 05:12Z): the create form filled by the AI, the record card saved a description on its own test project. Five windows together (05:13:38Z to 05:14:04Z): 50 calls, all 200, all forms filled; the limit of 60 was not reached, so #4961 is not seen live. One run with eight windows agreed.
- **ontology #5024 PASS** (05:12Z to 05:19Z, own marked rows): a new Signal got its matter link in the same second from the after-create step (on 119 about five minutes later, from the reconcile job). Decision Record: the writer sets the matter itself, the step had nothing to write and logged no warning. The 404 on a signal decision at 05:15:06Z was its own test task without a person.
- **mcp-r3 #4961 PASS** (eight windows together, 05:24:28Z to 05:28:53Z): 40 answers 429, all on `/mcp/legal-operations` between 05:24:40Z and 05:25:27Z, expected; after the limit cleared all eight forms got their values; no 5xx; all drafts cancelled, nothing created.
- **Looks open:** messaging (a new incoming email), ebilling.
- **Watch 04:32Z to 05:04Z PASSED:** 100 requests, 0 with 5xx, one 400 (04:38:33Z, `PATCH /api/communications/{id}/filing`, during messaging's look: opening a saved communication's form sends a filing request, messaging's D39, not from this build), no exception, no error line, no failed dependency, one process start, no failed job in the gate's list, no lock fault, no event taken twice; queues 0 active and dead letters unchanged at 05:06:37Z. The one save ended 202, no job Failed.

## 2026-12-31: Two IP column locks on dev (by uac-r2)

- `IpRightBaseDates` 03:48Z and `IpRightTypeAndParent` 04:00Z, set by uac-r2 on the owner's yes in its session, after IP's test on 119; both `-Verify` runs through with the accepted result (uac-r2's report). No deploy or restart meanwhile.
- The locks stay on every way back down to 112 `5c23b8f816`. A build without #4888 needs `-Revert` of both first.

## 2026-12-31: System alert form on dev (#5038), two setup scripts

- **Owner's yes** 02:31Z in admin monitoring's session ("Yes run both"), dev only, one run each. Run from `d51e9e97085a5f6d6ed554928aeede789bc6738b` in a detached worktree, while IP had released dev.
- `Set-SystemAlertSchema.ps1`: dry run exit 0; `-Apply` 02:37:50Z exit 0, wrote one change (`sprk_whattodo` format Text to TextArea) and published the table; `-Verify` exit 0.
- `Deploy-SystemAlertUi.ps1`: dry run exit 0 (only the main form); `-Apply` 02:39:41Z exit 0, wrote the main form of `sprk_systemalert` and published the table (the script counts these as 2 changes); its read-back differed once and was clean 60 seconds later; `-Verify` exit 0. Views, app and menu not written.
- **Way back:** the form as it was: `C:/code_files/spaarke-restore-points/dev/system-alert-ui-20261231T023941Z`. Column format back to Text: no data involved.

## 2026-12-31: Dev build 119, `c3f30e53a5f543cae1df816014b87ac65f52797c`, server and one tool row

- **Times:** started 01:42:00Z, deploy done 01:43:43Z, read back 01:43:54Z (exact commit, healthz and healthz/dataverse 200, api/me anonymous 401, 4 critical files match). Tool row RECALL-SESSION-FILE written 01:44:01Z with `Seed-TypedHandlers.ps1 -OnlyHandler`, read back equal to the source (description `ca66018dc9f6`), healthz/catalog 200. Console unchanged, `ecece69571ee`. No setting, schema or role.
- **New since 118:** #5034 (data-onboarding, caller of the onboarding job, no route), #5045 (ebilling, 503 instead of 403 when the rights check gets no answer), #5032 (intake, Copilot submit card; door absent), #5046 (messaging, after-send job renews its lock), #5042 (ai-consolidation, recall over all files of a chat, #5036), #5044 (word-add-in, attachments of a saved email, #4857), #5048 (rre-414, classes moved to `Spaarke.Rules.Data`), #5031 (IP, scripts only, not run).
- **Gates:** full tests SUCCESS (run 52869981466, 15 "Passed!", no "Failed!"), CI green with the three ArchTests parts; AGREE of uac-r2, rules-engine and IP; 247 setting names unchanged, `IntakePipeline:Doors:Copilot` and `OnboardingAdmin:JobResourceId` absent; queues 0 active, no write in 10 minutes, no file move; queues 0 again at 01:42:45Z.
- **Start moved from 01:32Z to 01:42Z:** this PC's network dropped for a moment at 01:27Z. The new start script stops by itself when the network or a check gives no clean answer.
- **Way back:** the saved tool row first (`C:/code_files/spaarke-restore-points/dev/rows/RECALL-SESSION-FILE-20261231T002555Z.json`), then server 118 `8620de2d16` (snapshot `C:/wtbffe-c3f30e53a5/deploy/rollback/wwwroot-20261231T002510Z`); nothing to count; ask uac-r2 first unless dev is down; same start rule.
- **intake #5032 PASS with the door off** (from 01:46Z): both submit tools answer INTAKE_DISABLED (503), also when repeated; no new request, run or document in Dataverse (the file storage was not looked at). These 503 are expected in the watch.
- **ai-consolidation #5042 PASS:** 20-file chat, the right file found twice (9 and 14, 20 of 20 read, quoted exactly); a text in none of them answered with none, and that 4 of 20 could not be fully checked. 3-file chat right too, but read file by file, so not over the new path. Follow-ups, not blocking: #5058 (4 files came back without a ranking score), #5059 (Console keeps the suggestions of the previous chat; not from this build).
- **word-add-in #5044 PASS** (02:20Z): one marked test email with two attachments, job Completed in 11.5 s, both documents complete in their create, no second write by the save. The failure paths were not tried live (automated tests only).
- **Looks open:** ebilling (needs a test user's sign-in), one sent message.
- **IP's owner team (no members) and read-only role** made by IP on dev 02:31:03Z on the owner's yes in its session, read back and verified. IP announced its first right, then corrected it: the first create was refused as designed and nothing was stored, so the way back to 111 stayed open until about 02:46Z, when IP wrote its first IP row, the marked family row "TEST IP 119 FAMILY". **Closed since then:** 112 `5c23b8f816` is the oldest build left.
- **IP's functional test on 119 PASSED** (IP's report, 03:08Z): create, stage, dates, key fields, filing type, parent, refusals, Actions page, facts route; no unexpected 5xx; filing a memo between a right and a matter again worked. Not tried: moving a right to another family (no screen or route offers it, so #4946 is only partly covered), creating a family in the app, renewals, a close with a reason.
- **Watch 01:42Z to 02:14Z PASSED:** 143 requests, 0 with 5xx, one process start, no failed job in the gate's list, no lock fault, no event taken twice, 0 OpenAI retries, 0 `check_unavailable`; queues 0 active and dead letters unchanged at 02:16:51Z. Explained: 5 exceptions of the 02:00Z and 02:08Z night jobs (`sprk_name` on Matter, no table `sprk_task` or `sprk_opportunity`), the same every night since at least 2026-12-26; one catalog drift line at 01:42:55Z, before the tool row was written (healthz/catalog 200 at 02:17Z); 6 refused intake reads (401), in the minutes an expired token was logged. The census job reports failure as on every run.

## 2026-12-30: Dev build 118, `8620de2d16eba529c5a7980023523e130fcf0b90`, server only

- **Times:** started 23:22:00Z (two minutes after a job mark), deploy done 23:23:54Z, read back 23:24:00Z (exact commit, healthz and healthz/dataverse 200, api/me anonymous 401, 4 critical files match). Console unchanged, `ecece69571ee`. No page, setting, package or schema.
- **New since 117:** #5007 (data-onboarding, store for import stages), #5025 and #5029 (mcp-r3, limit on large Copilot requests, create widget keeps polling), #5019 (IP, renewal routes follow the caller's rights), #5030 (ai-consolidation 063e, intake runs through the shared runner core), #5022 (ebilling, atomic job lock), #5038 (admin monitoring; its two scripts were NOT run).
- **Gates:** full tests SUCCESS (run 52853515203, 15 "Passed!", no "Failed!"), CI green with the three ArchTests parts; AGREE of uac-r2 (with terms), rules-engine and IP; intake no objection; 247 setting names unchanged; the switches that must stay off are absent. Rights, renewals and families were not counted: the way back to 117 needs no count.
- **Job lock:** old and new builds do not see each other's locks. Queues 0 active at 23:21:26Z, 23:22:46Z (before the overlap) and 23:24:11Z; no write request in the 6 minutes before; no file move.
- **Dead letters before and right after, equal:** sdap-jobs 4116, sdap-communication 78, office-upload-finalization 14, sprk-provisioning-jobs 10, document-events 4, intake-engine-requests 2.
- **Way back:** server 117 `1e85f4a259` alone (snapshot `C:/wtbffe-8620de2d16/deploy/rollback/wwwroot-20261230T223219Z`), nothing to count; ask uac-r2 first unless dev is down; same start between the job marks, queues empty, not within 10 minutes of 00:00Z, 05:00Z or 06:00Z.
- **ebilling #5022, 23:25Z to 23:28Z:** nothing wrong: 32 locks taken, 32 released; two indexing jobs, one document analysis and one intake run ended well. NOT shown: an invoice job (none ran; the next real submission should end with one "completed" line) and a lock renewal (it comes every 20 s, the longest job took 18 s).
- **intake #5030 PASS up to Awaiting approval:** RQST-0036 (marked test) submitted 23:25:57Z, exactly one run, all stages to Persist done, Approve reached 23:32:59Z, no redrive, hold or dead letter. Not covered: Return and Record (RQST-0035, after the owner's approval), the same submit pressed twice. This is uac-r2's look c.
- **Watch:** 23:22Z to 23:54Z PASSED: 103 requests, 0 with 5xx (p50 7 ms, p95 3.4 s), no exceptions, no failed job, no failed scheduled job. No lock fault, no renewal warning, every lock taken was released, no file moved. Overlap 23:22:30Z to 23:25:00Z read again with all lines in: no lock taken, nothing handled twice. 0 OpenAI retries, no `check_unavailable`. Known lines only: secure census, issuer notices, 6 WF-AUTHZ vetoes, Dataverse 500 six times. Queues at 23:57:52Z: 0 active, 1 message scheduled for later on sdap-jobs; dead letters unchanged. Little traffic, so this is a quiet watch.
- **uac-r2's list:** a done (watch), b done through intake's document (one document analysis and two index jobs ended well; not an add-in save), c done (intake). e done (mcp-r3). Open: d one message or email sent from dev.
- **mcp-r3 #5025 and #5029 PASS** (00:00Z to 00:22Z, 2026-12-31): 30.9 MB create in 4.4 s, 50 MB refused with 413 and nothing created, three create windows at once good, ordinary Copilot requests and the other widgets open; drafts cancelled. The 429 case of #4961, one run of five create windows (00:31:27Z to 00:32:24Z): 60 calls accepted, 20 got 429, no 5xx, drafts cancelled; the forms kept reading but gave up at 55 s, before the one-minute limit clears, so #4961 needs a second fix (mcp-r3, PR follows, not urgent). In that time 187 requests, 0 with 5xx, one Redis timeout that failed no request.
- **Found, not from 118:** the playbook "Document Summary" stopped twice at the node "Document Profile Analysis" (00:20Z, 00:21Z); the same warning is in the log on 2026-12-24 and 2026-12-28. Filed as #5051: playbooks with an AI analysis node always fail from `spaarke_run_playbook`, because the run never gets its document.

## 2026-12-30: Invoice date columns to Date Only on dev (#3859): DONE, one way

- **What:** `sprk_invoice.sprk_invoicedate` and `sprk_billingevent.sprk_eventdate` from User Local to Date Only, with `scripts/ebilling/Deploy-EbillingDateOnlyColumns.ps1` from `1e85f4a259`, `-Apply` 21:40:43Z to 21:42:12Z, exit 0; both tables published. 19 invoice values (one form entry converted by a job, the rest already at midnight UTC) and 180 billing events: every value is the day it should be. `-Verify` 21:42:21Z: exit 0, VERIFY OK.
- **Approval:** the owner's "Yes, change both" (17:20:57Z, in ebilling's session, dev only, told that it can't be undone); read there by me.
- **Before it:** Console with #5017 live (117), two equal dry runs (19:47Z, 21:39Z), no pending form or view, published and unpublished definitions of both tables equal, no solution import running, data-onboarding and ebilling agreed.
- **ebilling's check: good** (read back all 199; INV-0112-1 right on the form and on Invoice Review). Two faults of the record header control found on the way, not caused by this: "12:00 AM" beside date-only values (#5039) and a project's Opened Date one day early (#5040).
- **Way back:** none for the columns. The values before the change are in `C:/code_files/spaarke-restore-points/dev/dates-3859` (`dev-dates-before-apply.json`), outputs `apply.txt` and `verify.txt` there.
- **From now on:** no SpaarkeMaster import on dev until the package source carries the change (branch `fix/ebilling-3859-package-source`, no PR until the ACME commit is named). Any other environment: the owner's own yes and a dry run there first.

## 2026-12-30: Dev build 117, `1e85f4a259104b1c35aee0ea4e3ee0cf6f7b41fe`, server, Console, Record Decisions and Invoice Review pages

- **Times:** server started 21:03:15Z, read back 21:05:28Z (exact commit, healthz and healthz/dataverse 200, api/me anonymous 401, 4 critical files match). Console 21:05:42Z, live file hash `ecece69571ee` = the CI bundle of run 52828192023, source commit `b6a9bf0e04` (no client change after it). `sprk_recorddecisions` 21:06:00Z, `4c063f6f5027`; `sprk_invoicereviewpage` 21:06:16Z, `4597199b0e6e` (now with sign-in library 2.2.0, dev only); both = the build from this commit. No setting, package or schema.
- **New since 116:** #5006 (ebilling, override check fault), #5016 (ontology, unanswered rights checks answer 503), #5017 (ebilling, Console invoice dates; its script was NOT run by this), #5015 (mcp-r2, e-mail card), #5020 (ai-consolidation, earlier chat files, #470).
- **Gates:** full tests SUCCESS (run 52830929796, no "Failed!"), CI green; AGREE of uac-r2, rules-engine, IP and ebilling; 247 setting names unchanged; rights, renewals and families 0; IP's team not there yet; queues 0 active.
- **Way back:** ask uac-r2 first, unless dev is down. Server first: 116 `e81be54b7c` (snapshot `C:/wtbffe-1e85f4a259/deploy/rollback/wwwroot-20261230T201338Z`), then the Console file of hash `9b2eb65ef488` and the page files `93bb96a466dc` and `5df855e50244` (restore points). Nothing to count.
- **mcp-r2 #5015 PASS** as far as it goes: portfolio and matter finance answer in Copilot Chat, the e-mail card opens with its draft and matter. Not seen live: the "filed" text after a real send (nobody sent; open until an ordinary test e-mail goes out from the card), the alert text and the "not fully saved" warning (tests cover them).
- **ebilling:** Invoice Review opens without a sign-in loop, two invoices with matter, dates, PDF and decision button, no "saved in part" (PASS). Not looked at: a blocked submission (none on dev), the invoice card in the Console (tests only).
- **ai-consolidation #5020 PASS:** first of two files found, right code and word-for-word quote; missing sentence and missing file answered honestly; file 9 of 20 by name right (115 gave a wrong code). New issue #5036, not a regression: "which file has code X" over 20 files wrongly answers none (one file read per call), and "quote file 5" asks for a search phrase first.
- **ontology #5016 PASS:** an ordinary decision goes through in the Console (21:12:59Z) and on the Record Decisions page (21:14:04Z), on its own two marked test matters. Not tested live: the 503 case (tests), a person without the rights, a decision that needs a claim.
- **Watch:** 21:03Z to 21:37Z PASSED: 503 requests, 0 with 5xx (p50 87 ms, p95 2.6 s), no exceptions, no OpenAI retries, no 503 of the two new codes, queues 0 active and dead letters unchanged. Two side effects of the restart, no faults: (1) 21:04Z the old process logged two "System alert ... not raised" lines with BadImageFormatException while its files were replaced; (2) `record-repair-pass` reported failure at 21:10Z, 21:15Z and 21:20Z because the stopped process still held its claim on `sprk_document`; it succeeded from 21:25Z and its alert closed by itself.

## 2026-12-30: Dev build 116, `e81be54b7c3fcda87c69d4133defa3c693c4bff1`, server, Console and Record Decisions page

- **Times:** server started 19:28:12Z, read back 19:30:34Z (exact commit, healthz and healthz/dataverse 200, api/me anonymous 401, 4 critical files match). Console 19:31:00Z, live file hash `9b2eb65ef488` = the CI bundle of run 52796498975, source commit `a1854a0937` (no client change after it). `sprk_recorddecisions` 19:31:16Z, live file hash `93bb96a466dc` = the build from this commit. No setting, package or schema.
- **New since 115:** #5001 (ai-consolidation 063c), #4999 (intake, record number in the Decision wizard), #4995 (rules preview text), #5000 (Word playbook export, no caller; its dev writes are NOT part of this), #5008 (spa-r4), #5003 (IP family change).
- **Gates:** full tests SUCCESS (run 52812690658, no "Failed!"), CI green; AGREE of uac-r2, rules-engine and IP; ontology no objection; 247 setting names unchanged; rights, renewals and families 0; queues 0 active; no user traffic.
- **Way back:** ask uac-r2 first. Server 115 `0a3b89d1bf` (snapshot `C:/wtbffe-e81be54b7c/deploy/rollback/wwwroot-20261230T183624Z`) with the Console file of hash `1ae3030f93c1` (source commit `6d2c0372f2`) and the page file of hash `b66e53a5b1ae`, both in the restore points. Count open change requests of the kind FAMILY before: 0 = fine, else to uac-r2.
- **spa-r4 #5008 PASS:** one marked test e-mail (owner's yes, test addresses only): the portal's file has To and Cc and no blind-copy line, the stored file still has it, versions show no size. Not tried live: opening it in a mail program, the other three record types (tests cover them).
- **intake:** #4999 PASS (record number in the wizard title in the Console and on the page, and under What was found). #5001: RQST-0035 by the Console door reached Approve in 6.5 minutes (19:32:56Z to 19:39:28Z), no hold, no re-drive, status readable; Return and Record follow after the owner's approval. No run stuck by the restart.
- **Watch:** 19:28Z to 20:02Z PASSED: 240 requests, 0 with 5xx (p50 21 ms, p95 2.7 s), no exceptions, no job failures other than the two known reports, no OpenAI retries, queues 0 active and dead letters unchanged. Three alert sweeps successful, the same five alerts, none new. Known lines only: issuer notices, work assignment deny vetoes (34), census lines, Dataverse 500 (6).

## 2026-12-30: System alerts switched on, dev only

- **18:31:24Z:** `SystemAlerts__Enabled` = `true` on the dev server (owner's "Yes, dev only", 18:01Z, admin monitoring's session; uac-r2 and rules-engine: no objection). 247 setting names, that one the only new one. `AdministratorTeamId` and `AzureResourceGroupId` stay unset: nobody gets a bell or an e-mail.
- Started 18:32:06Z, build 115 `0a3b89d1bf`, healthz and healthz/dataverse 200. First `system-alert-sweep` run successful 18:45:07Z (5 items, 7 s). 38 requests, 0 5xx, no exceptions.
- **23 open rows at 18:51Z** by reason: Poisoned 10, MaxDeliveryCountExceeded 8, run-failed 2, none 3. Expected: they describe what lay in the dead-letter queues before, and two jobs that have failed for days.
- **Way back:** set it to `false`, one restart; rows stay.

## 2026-12-30: Invoice main form on dev (ebilling #5002, #4003)

- **18:20Z:** `Deploy-EbillingFormsViews.ps1 -FormsOnly -Tables sprk_invoice` from master `28bf259069`. Exactly three controls became read-only: matter, project, work assignment. Form xml `c67268ad5da2` to `2b3f7b46427a`, as the dry run predicted; published `sprk_invoice` only; a second run reports no change.
- **Way back:** PATCH the saved form xml (`spaarke-restore-points/dev/forms`) and publish `sprk_invoice`. The script has no `-Apply`: without `-WhatIf` it writes; `-Tables` alone also goes through views and sitemaps.

## 2026-12-30: Dev build 115, `0a3b89d1bf5031ef7aacad7a36a2a808ffb2e87b`, server and Console

- **Times:** server started 17:43:15Z, read back 17:45:40Z (exact commit, healthz and healthz/dataverse 200, api/me anonymous 401, 4 critical files match). Console 17:45:59Z, live hash `1ae3030f93c1` = the CI bundle of run 52786454848, built at `6d2c0372f2` (client sources identical to the server commit). No setting, schema, role or other page. The onboarding job is not deployed.
- **New since 114, server:** #4985, #4993 (ai-consolidation), #4997 (messaging). **Console:** #4985, #4987, #4989, #4991, #4992, #4996, #4998.
- **Gates:** full unit tests SUCCESS (run 52791029111, no "Failed!"), CI green; AGREE of uac-r2, rules-engine and IP; 246 setting names unchanged, no must-be-off name; rights, renewals and families 0; queues 0 active.
- **Way back:** uac-r2's agreement first; server 114 `cd08965c20` (snapshot `C:/wtbffe-0a3b89d1bf/deploy/rollback/wwwroot-20261230T162753Z`) with its Console `18556e093d33`, together.
- Doesn't touch inbound mail (by reading), so provisioning's e-mail test on 114 stands.
- **messaging #4997 PASS (about 17:54Z):** two ordinary archived e-mails render with formatting (`eml-render` 200). An overly complex e-mail was not tried live. No e-mail screen reaches that route by itself today, because the lookup of the archived file fails (#3487, #2555, both known): the tester corrected the lookup in its own browser tab.
- **ai-consolidation's looks: no reason to go back.** History PASS; upload: files are added, one over the session limit is refused with its name; Compose undo PASS. Found, not new with 115: the Assistant often cannot read a file uploaded earlier in the same chat (#470, cause known, small PR follows).
- **Watch 17:43Z to 18:17Z PASSED:** 471 requests, 0 5xx, no job failure, queues 0 active (dead letters unchanged), 0 "OpenAI call retried". 15 Redis timeouts are ONE 5.7 s stall at 17:45:05Z, 35 s after the start (scheduler leases); the jobs ran from 17:45:10Z. Five 429 and one 400 on chat documents (17:55Z, 17:57Z): ai-consolidation's upload test. Known lines as before.

## 2026-12-30: Dev build 114, `cd08965c20ef690e28a22b07ab30aaaf20402f0c`, server and Console

- **Times:** server started 14:05:14Z, read back 14:07:36Z (exact commit, healthz and healthz/dataverse 200, api/me anonymous 401, 4 critical files match). Console directly after, 14:07:56Z, live hash `18556e093d33` = the CI bundle of run 52757819961. No setting, schema, role or other page.
- **New since 113, server:** #4963 (spa-r4), #4966 (intake), #4968 (rules-engine), #4970, #4973, #4974 (ai-consolidation), #4972 (data-onboarding), #4965 (specialist-legal-agents), #4971 (mcp-r2), #4979 (IP), #4982. **Console:** #4970, #4973, #4981.
- **Gates:** full unit tests SUCCESS (run 52757950162, no "Failed!" in the logs), CI green on the commit; AGREE of uac-r2, rules-engine and IP; 246 settings, names unchanged, no must-be-off name; rights, renewals and families 0; columns read by the new code exist; queues empty, no user request in the 15 minutes before.
- **Way back:** 113 `2e60f20634` (snapshot `C:/wtbffe-cd08965c20/deploy/rollback/wwwroot-20261230T135425Z`) together with the Console `79d4084b32` (`9614c3e0eeeb`, restore point of 05:07:42Z). First: Compose text saved as documents, Console tabs closed. Tell uac-r2 first if a match confirmation or a renewal row exists. Below 113 the rules for 112 and 111 apply.
- **Watch 14:05Z to 14:39Z: PASSED.** One start (14:06:28Z), 65 requests, no 5xx, no exception, no job failure, no ownership or share refusal; active queues 0, dead letters unchanged (sdap-jobs 4,116, sdap-communication 78, office-upload-finalization 14). "OpenAI call retried": 0. Stamp reconciliation reads `sprk_iprenewal` now, 0 rows. The usual census lines and one Dataverse call with 500.
- **IP's test, 15:28Z to ~15:31Z: PAUSED, nothing stored.** The first create was refused (409, `record_owner_ip_owner_team_unresolved`): the IP record owner team and its role (IP task 038b) do not exist on dev yet. Not a fault of 114. Read by me 15:31Z: 0 rights, families, renewals, so **the way back to 111 is still open**. Passed: the wizard page opens and signs in, lists offices and US filing types, shows the refusal; the administration page refuses a person without the role. Not tested: everything that needs a right, the re-file (#4946) included.
- **#4898 (messaging) PASSED 15:27Z on 114:** one approved test Message; its row holds record type, name, number and address. #4934 not tried live yet.
- **#4971 (mcp-r2), 15:27Z to 15:31Z, 4 new chats: PARTLY.** Refusals 0 of 4 (113: 4 of 4); points to the card 4 of 4; still says the detailed output was "not included in the API response" 3 of 3. The owner decides in mcp-r2's session: accept, or take the note out. The condition (dev only) stays until then.
- **#4963 (spa-r4): no problem found**, read only as the partner test user: 54 messages, no filing reference, none empty or replaced, all calls 200. Not known whether any of them holds a reference as stored, so the removal itself is shown by the tests only.
- **#4970 (ai-consolidation) PASSED:** two windows: typing in one, typing in both, opening the other text, closing the tab.
- **RQST-0034 (intake) COMPLETED 15:38:46Z on 114:** approved by the owner as Test User 1, no failure. The "returned" status e-mail arrived through #4895's fallback; the threaded reply still fails at Graph (#3542), so the condition for `IntakePipeline:Doors:Email` is not met.
- **Real inbound e-mail with an attachment PASSED on 114 (provisioning, an ACME condition):** received 17:27:15Z, record 17:30:07Z, attachment and archived e-mail stored, summarised and indexed. It came in through the backup poll: the instant notification answered 401 (#1561, known). `sprk_hasfile` stays false on such documents (provisioning files an issue).
- **Not proven, no traffic:** no person used a feature in the window. The checks came after it, above. No AI call, so #4965 not seen.

## 2026-12-30: BFF dev build 113, `2e60f2063431f627d3dd05cd7014639db5a12f47`

- **Server only.** Started 08:33:34Z, read back 08:34:21Z (exact commit, healthz and healthz/dataverse 200, api/me anonymous 401, 4 critical files match). Console, pages, settings (246, names unchanged) not touched.
- **New since 112:** #4939 (ebilling), #4946 and #4954 (IP), #4949 (data-onboarding), #4944 (word-add-in), #4959 (mcp-r2), #4952 (messaging).
- **Gates:** full unit tests SUCCESS and CI green on the commit; AGREE of uac-r2, rules-engine and IP; no must-be-off name present; IP counts all 0 and job types 9 and 10 at 0 (08:31Z); queues empty, no other requests in the 10 minutes before.
- **Way back:** 112 `5c23b8f816`, server alone, queues empty where possible; snapshot `C:/wtbffe-2e60f20634/deploy/rollback/wwwroot-20261230T082944Z`. Below 112 the rules for 111 apply.
- **Watch 08:33Z to 09:05Z: PASSED.** One start, 61 requests, no 5xx, no exception, no job failure, dead letters unchanged (sdap-jobs 4,116, sdap-communication 78, office-upload-finalization 14). `core-ancestor-stamp-reconciliation` runs every 5 minutes, about 40 s, success, 0 rows changed, no warning; its 408 "carries no core-ancestor stamp" lines for 68 rows are the same in the half hour on 112. One Dataverse call answered 500 (7 in 3.4 hours on 112).
- **FAILED, #4959 (mcp-r2), 09:06Z to 09:13Z:** asked for the status of a completed playbook run, Copilot Chat shows the card but refuses the text (4 of 4 new chats). A regression against 112. Not rolled back: only this text is affected, and IP's test needs 113. Fix-forward PR follows.
- **Not proven, no traffic:** a re-file (restamp job), an e-mail with an attachment saved (#4944), a message sent (#4952).

## 2026-12-30 — External portal at `c6fecc13f0` (#4947, spa-r4): LIVE on dev

- **Commit:** `c6fecc13f06fc3897e0340d19c81ed7eed98fddf` (master), tag `external-spa-dev-c6fecc13f0`, run 52689144923, success. Before: `cc4de21355`. Portal only: message threads with a heading and count, open and close, newest first (owner's choice, #4236). Two architecture test jobs on the merge commit were still running.
- **Read-back 05:47Z:** 200, last changed 05:47:16Z, `app.js` sha256 `e31ade8266786d12`…. spa-r4's check 05:49Z to 05:51Z: PASS as the partner test user (heading, count, order, open and close, no console error). Not checked: dark theme, sending, a workforce account.
- **Rollback:** `gh workflow run deploy-external-spa.yml --ref external-spa-dev-cc4de21355 -f environment=dev`.

## 2026-12-30 — Dev build 112 `5c23b8f816a6f68bf5a329bcf06571a756d86d80` with the Console and six more files: LIVE, watch PASSED

- **Content since 111:** 37 merges, among them #4888 (IP), #4928 and #4935 (Compose, chat delete), #4841 (ebilling), #4924 with #4932, #4927, #4929, #4931, #4933, #4917, #4895, #4923, #4899. NOT #4939. No setting, schema or role step in the window.
- **Checks:** full unit tests and CI success on this commit; 246 settings, no must-be-off name; schema verifies PASS; IP's deciding count 05:01Z all 0 (rights, families, renewals, held items, job types 9 and 10, rules simulations; 158 event rows, 346 Decision Records; 50 of 50 filing types); seal check PASS (uac-r2).
- **Agreed at this commit:** uac-r2, rules-engine, IP; intake, specialist-legal-agents and ai-consolidation had nothing running.
- **Order and times:** Console 05:07:42Z (from `79d4084b32382e2d01b1a00619bbd0ace01fe354`, #4941, run 52679575212; its sources differ from the server commit by one test), server started 05:09:20Z, read-back 05:10:26Z: commit matches, healthz 200, dataverse 200, anonymous 401.
- **Files, live hash = build:** Console `9614c3e0eeeb`; `sprk_createiprightwizard` 05:10:36Z `3172d5310ec9`; `sprk_iprightactions` 05:10:54Z `dd754f16b192`; `sprk_ipadministration` 05:11:52Z `5291999de80b`; `sprk_/scripts/bff_auth.js` 05:12:12Z `732fd40a1182` (Windows line ends; equal to git without them); `sprk_eventdetailsidepane.html` 05:14:41Z `9eebbd068655`; `sprk_smarttodo` 05:14:56Z `f6ddc2b457ae`.
- **My script's fault:** its hash function was called `H`, which PowerShell reads as `Get-History`, so its own check of the Console file before the publish did not work. The hashes above were compared afterwards and match.
- **Passed:** side pane (05:32Z, own test Task opened, due date saved, record deleted; no engine event on dev to check the read-only Base Date). ebilling's #4841 (05:25Z to 05:29Z, Test User 1, own records): change dates, publish a rate card, publish a version, retire a version, retire a Procedure; each names the person and the time.
- **Watch 05:09Z to 05:41Z:** one start, 580 requests, p50 17 ms, p95 2.1 s, no 5xx, no failed job, no ownership or share refusal, no dispatch error, upload queues empty. Three 15-second Dataverse timeouts at 05:11Z (also seen on earlier days). The usual census lines, sign-in notices of portal visitors and one work assignment refused because its filing is inconsistent (same kind before 112). Memory not read. No message was sent in the window, so the messaging send route was not exercised.
- **Sign-in library 2.2.0 (code-reuse):** its own part passed, no regression (Console, Matter form with the new `bff_auth.js`, SmartTodo, IP Administration, Create IP Right, blocked pop-ups). NOT the full pass: the owner's clicks in the Microsoft window and the abandoned MSAL 5 window are open, so 2.2.0 stays on dev. `sprk_iprightactions` not opened.
- **Compose and chat (ai-consolidation):** PASS: typed text comes back on the record page after its chat was deleted elsewhere (failed on 111), "Try again" with a quick switch, one chat entry per stored document. Not run: the home page case with one chat delete (after 07:00Z); a second person in the same browser profile (#4901) and a source withdrawn and given back (need the owner; uac-r2 asked whether the ACME cut waits for them). The 400s on `context-mappings/standalone` are harmless, #4960.
- **IP:** checks start after 07:00Z; the first test right closes the way back to 111.
- **Memory test (mcp-r3, #4242), 06:00Z to 06:12Z:** four Cowork creates at once, 30.9 MB of files each. Private bytes 815 MB before, highest one-minute sample 3,057 MB, still 3,020 MB at 06:11Z. No restart, no 5xx, no eviction, no records. Step 2 (about six) not run, because step 1 reached the 3 GB limit. 2,869 MB at 06:20Z, 2,888 MB at 07:41Z, then about 1 GB released at 07:42Z (1,738 to 1,870 MB until the restart at 08:33Z; 562 MB after it). Why about 1 GB stayed is not known (#4242). The four 429 came from the MCP route's own limit of 60 requests a minute per user (four windows under one account); the windows did not ask again, #4961.
- **Chat delete (ai-consolidation), 06:17Z:** PASS. One marked test chat deleted, handled by the cleanup job, same server instance afterwards, no 5xx, healthz 200. Home page case PASS. Left there: the two checks with the owner.
- **Contract reviews (specialist-legal-agents, #4899), 06:30Z to 06:49Z:** 10 of 10 completed, two at a time, the two fixed defects did not come back. No review matches the expected answers fully (1 to 12 topics differ): content, not the build. One took 595 s, close to the 10 minutes the job lock is renewed for; being looked at.
- **Intake (RQST-0034), 07:03Z to 07:12Z:** review done, #4923 PASS (inserted sentences spaced correctly in all three documents), first status e-mail sent once. #4895 follows with the "returned" e-mail after the owner's approval.
- **Failed, wording only:** mcp-r2's #4917 check in Copilot Chat (05:30Z): the card shows the results, the text still sends the user to the Console. #4894 reopened, a new PR follows; no step back.
- **Way back:** only 111, all of it together: snapshot `C:\wtbffe-5c23b8f816\deploy\rollback\wwwroot-20261230T043056Z`, Console `6d01420a3c3d`, IP's three pages, the side pane and SmartTodo from the restore points; `bff_auth.js` only for a sign-in fault. Conditions: `conditions.md` and `current-task.md`.

## 2026-12-30 — External portal at `cc4de21355` (#4938, spa-r4): LIVE on dev

- **Commit:** `cc4de21355837ce248dbd1c9c3c971766e051d03` (master), tag `external-spa-dev-cc4de21355`, run 52677745915, success. Before: `3f9acbfe92`. Portal only: the notification bell reads every 5 minutes instead of every minute (owner's choice in spa-r4).
- **Read-back 04:20Z:** 200, last changed 04:19:30Z, `app.js` sha256 `fa9c3da76c1436c8`…. The PR checks were green; three architecture test jobs on the merge commit were still running. spa-r4's check signed in, 04:29Z to 04:52Z: PASS (reads 5 minutes apart, none while the page is hidden, all 200). Opening the bell not checked.
- **Rollback:** `gh workflow run deploy-external-spa.yml --ref external-spa-dev-3f9acbfe92 -f environment=dev`.

## 2026-12-30 — System alerts table, views and form (#4929, admin monitoring): LIVE on dev

- **Owner:** "Yes, run both" in admin monitoring's session, 03:27Z (dev only; `SystemAlerts` stays off).
- **Commit:** scripts from `332ffb4224185b0069be0c7fa760b587f2d6f74e` (master), detached worktree. Both dry runs planned exactly what was asked.
- **03:34Z to 03:38Z:** `Set-SystemAlertSchema.ps1`: format of `sprk_link` is Url; VERIFY PASS, exit 0. `Deploy-SystemAlertUi.ps1`: filter of "Active system alerts", new view "Held e-mails", link control on the form; VERIFY PASS, exit 0. Published: the table `sprk_systemalert` only.
- **Order:** done before the server build that contains `332ffb4224`, as required.
- **Not checked:** the screen in the app (no alert rows on dev; admin monitoring looks after the next server build).
- **Copies from before:** `C:/code_files/spaarke-restore-points/dev/systemalert-ui-20261229-223702` (site map, form, views, script output).

## 2026-12-30 — External portal at `3f9acbfe92` (#4919, spa-r4): LIVE on dev

- **Commit:** `3f9acbfe92495fdf1c7ec1c2940af89bf7d6b8f3` (master), tag `external-spa-dev-3f9acbfe92`, run 52647991858, success. All checks on this commit green. Before: `bd39b306fe` (2026-12-28).
- **Content:** record windows share one `/me` answer for up to a minute (#4817). Also from shared code since `bd39b306fe`: wizards move the focus to the new step after Next, Back or Skip (#4851). No server build needed.
- **Read-back 00:45Z:** 200, last changed 00:43:31Z, the kept `/me` answer is in the served `app.js` (sha256 `18f324103ee505ae`…). Not checked: anything behind a sign-in; spa-r4 does that and counts the calls.
- **spa-r4's signed-in check 00:48Z: PASS** (partner test user). `/me` on the same walk: 3 requests and 75 Dataverse calls before, 1 and 24 after. Whole walk 776 to 587, but 129 of that is the notification timer (the first walk took longer). 37 requests, all succeeded, no console errors. Invoice wizard: focus right, nothing submitted, Details step not seen. Not checked: a workforce account.
- **Rollback:** `gh workflow run deploy-external-spa.yml --ref external-spa-dev-bd39b306fe -f environment=dev`.

## 2026-12-29 — Dev BFF build 111 `a8c6a2a4927c437d3b1103babf5d5d74808765b4` and Console `58a80c01f2`: LIVE, watch PASSED with one finding

- **Go:** the owner, "yes proceed" (2026-12-29 ~22:27Z, this session), to the question that says open Compose drafts must be saved as documents first.
- **Content since 110:** #4884 (reopened chat sessions, server and Console), #4872 (system alerts part 2b, switched off), #4881 (rules engine), #4885 (Copilot update wording), #4887 (three email fixes). #4880 and #4886 only touch the onboarding job. NOT #4841, #4888 (IP), #4895, #4899.
- **Checks:** `master-full-unit-tests` success on this commit; 246 settings (110 had 245; the new one is the contract review switch), must-be-off names absent; both schema checks pass; import batches 0; engine and Office queues empty; intake's NDA test RQST-0033 ended before the start (its word came during the update).
- **Agreed at this commit:** uac-r2, rules-engine, ai-consolidation, intake, mcp-r3, admin monitoring, messaging.
- **Deploy:** Console published 22:52:05Z, sha `6d01420a3c3d` read back; server directly after it, 22:52:17Z to 22:54:30Z, `-SkipBuild` from `C:\wtbffe-a8c6a2a492`. Read-back: commit matches, on master, healthz 200, dataverse 200, anonymous 401.
- **Rollback:** fix forward first. Server only, to 110: snapshot `C:\wtbffe-a8c6a2a492\deploy\rollback\wwwroot-20261229T172136Z`, Console stays, with uac-r2's agreement unless dev is down; conditions in `conditions.md`, "Reopened chat sessions". Previous Console: `sprk_spaarkeai-20261229T165836Z.html` (kept as a file; the Console is not put back).
- **Watch 22:54Z to 23:25Z: PASS, no rollback.** 135 requests, 0 5xx, 0 job failures, 0 engine or save errors, no "a pattern timed out". Alert sweep runs with enabled=False, 0 alert rows (admin monitoring). Census lines, `sprk_triggerphrases` (#3005) as every day.
- **Finding:** one fault in code that is the same in 110, so not from this build; ai-consolidation fixes it for the next server build.
- **ai-consolidation's checks (#4884) on 111, finished:** passed: reload keeps chat, tabs and typed text; a chat deleted in its own window on the home page keeps the typed text; a record starts its own chat; a drafted answer of a chat deleted elsewhere does not come back. Failed: record page, text typed in a blank page, chat deleted elsewhere: the text is in the browser but does not open. Its cause and the finding above are being fixed; 111 is not promoted beyond dev. Still to run on the next build: that case again, "Try again" with a quick switch, a source withdrawn and given back, a second person (needs another sign-in). Open too: mcp-r3's routing prompts.

## 2026-12-29 — Dev engine job `spaarke-intake-job-dev`: new image, LIVE, intake's check PASSED; contract reviews ON

- **Approved** by the owner 2026-12-24 (after the NDA test). RQST-0031 ended Completed 16:48:59Z: segment, redline and return passed. Its one failure (the "returned" status email, Graph answered with an error) is server code, not the engine; the owner knew it when saying "Yes, turn them on" (17:00Z, specialist-legal-agents), a question that builds on this swap.
- **Swap** 17:08:12Z to 17:08:43Z, image only: from `sha256:81b77e8e…` to `sha256:f2e7beffb2eca63a7689f370429652891b2f840d94de336fee2a3f009688219f`. No execution in flight. Read-back: Succeeded; image the only setting that differs.
- **Rollback:** the same command with `sha256:81b77e8ec6943f2dd352b1ce590fe67890d8d13d893d451d840df2db248822f5`; first on any failure of the check.
- **Check PASSED (intake, RQST-0032, a marked test request):** awaiting approval at about 17:21Z; three engine executions on the new image, all Succeeded (read in Azure too). Not checked: the legal content, approval and return.
- **Contract reviews ON, dev only:** `ContractAgents__EngineOperations__Enabled` = true at 17:32:55Z, on the owner's go. One setting added (246 names), nothing else. After the restart, build 110: healthz 200, dataverse 200, anonymous 401. **Way back:** remove the setting. Off in every other environment.

## 2026-12-29 — Console from `ae92ff8e4876e9fbb71a651ce4cbfb64bd332ae6` and the "Docketing" workspace row: LIVE on dev, look done in part

- **Asked by:** rre-601 (#4871, #4874). The owner's yes to the row, "Yes, add it", 16:55Z in rre-601's session, read in its transcript.
- **Content:** Docketing is a workspace in the list; the header button is gone. NOT #4884.
- **Checks:** full unit tests success on `8da470be79`, only client files after it; all push runs on `ae92ff8e48` success; sign-in pages present; dry run of the row BEFORE the publish: 16 skipped, 1 new, no schema change.
- **Published** 16:58:36Z, live hash = build `05da6126723a` (artifact of run 52475924679). **Row** created 16:58:51Z without `-Force`; a second dry run skips all 17.
- **Way back:** Console `sprk_spaarkeai-20261229T025329Z.html` in the restore points AND delete the row "Docketing" (made by this deploy): the older Console does not know that section.
- **Look, 17:50Z to 17:53Z:** items 1, 2 and 4 passed, light and dark, normal and low window; keyboard passed for changing views (focus visible). **Still open, because dev has no notices and the switch is off:** 3, 5 and 6 with rows, 7. They stay a condition before `Rules:DocketCandidates:Enabled` goes on anywhere. Sent to rre-601.

## 2026-12-29 — Dev pages from `edbca08cb350c2261a9d7a1342e52104f6896fd5`: Console and ten pages, LIVE

- **Published 02:53:15Z to 02:54:06Z**, live hash = build for all eleven: Console `83ff68bea675` (artifact of run 52420067138), matter `c59400de8f1d`, project `722d1e7ffc1d`, summarize files `07d8e093adcc`, work assignment `c0977ecc2cf9`, invoice `95f02d8da1e7`, report card `b7d365595a78`, event `adc611d99925`, to do `bd52c76e806f`, document upload `17ba774748d0`, communication reconciliation `755b0f3746f8`. LegalWorkspace is part of the Console, not a page.
- **Why:** #4855 (focus after Next, second Enter), #4840 (intake card), #4853 (review card text). The upload and reconciliation pages were from 12-10 and 12-07 and also take everything merged since.
- **NOT published:** `sprk_createiprightwizard` (needs IP's agreement), FormWizardHost PCF (next normal build).
- **Way back:** `C:\code_files\spaarke-restore-points\dev\webresources`, the files with the live times before this publish (Console `20261228T204732Z`, four wizards `20261228T204746Z`, the others of 12-07 and 12-10).
- **Passed (mcp-r3, by keyboard):** focus after Next in Create Matter, Create Project, Summarize Files and Create Invoice (in the Console); Enter twice on the last Next of Create Project created nothing. Not checked: last step of Create Matter and Create Invoice, the other wizards.
- **Open:** uac-r2's look (Console opens, email card shows no error); intake; one upload with the document upload page.

## 2026-12-29 — Dev BFF build 110 `314d0cb4033b2c3bdbbc6a0a051af965693a23b7`: LIVE, watch PASSED

- **Content since 109:** #4859 (Outlook attachments not saved), #4863 and #4870 (Copilot create), #4866 (filed access level), #4875 (read-only status tool for requests), #4876 (onboarding answers filter, rate limit, bulk writer), #4879 (external portal, fewer Dataverse calls). #4865 only touches the onboarding job. NOT #4841, #4872, #4880. No setting, schema or role step.
- **Checks:** `master-full-unit-tests` success on this commit (10:51Z); 245 settings, same names, must-be-off names absent; IP's stop condition not triggered; no import batch; no engine execution running; RQST-0031 at the approval stage right before the restart.
- **Agreed at this commit:** uac-r2, intake, mcp-r3, mcp-r2, word-add-in, data-onboarding, spa-r4. rules-engine informed.
- **Deploy:** `-SkipBuild` from `C:\wtbffe-314d0cb403`, 12:11:14Z to 12:13:09Z. Read-back 12:13:15Z: commit matches, on master, healthz 200, dataverse 200, anonymous 401.
- **Rollback:** 109, snapshot `C:\wtbffe-314d0cb403\deploy\rollback\wwwroot-20261229T115534Z`; safe for all seven owners; let the Office upload queue run empty first if possible. Not once onboarding's three batch columns are on dev without asking it. Further back: the conditions of 109 below, and ask uac-r2.
- **Watch 12:13Z to 12:44Z: PASS.** 203 requests, 0 5xx, 0 job failures, no OFFICE_012, no upload finalization error, no EXT_SCOPE_NOT_COMPOSED (NO external portal request came in: spa-r4's walk is the real check), no 429 on the onboarding routes (none called). Census lines as every day; one 499 is mcp-r3's planned slow create.
- **Passed:** intake's status tool with Read (two requests, two not-found answers); mcp-r3's wording check and the 30 MB create (host gave up at 29.6 s, all 5 files saved, one project). Seen once, cause unknown: Copilot opened the decisions list twice after that create, #4883.
- **Passed (spa-r4, 17:06Z to 17:09Z):** the second portal walk, every request 200, EXT_SCOPE_NOT_COMPOSED 0; results on #4817.
- **Open:** the status tool for a person WITHOUT Read (needs a test user's sign-in); one Outlook save with an attachment.
- **Scheduled jobs, first night on 109 (02:19Z to 11:50Z):** all ran (telemetry; run history is in memory only, the run table stays empty by design). Failing on every run, as before: assigned-access-reconciliation (#3391, #4183), secure-record-isolation-census.

## 2026-12-29 — Dev BFF build 109 `edbca08cb350c2261a9d7a1342e52104f6896fd5`: LIVE, watch PASSED

- **Content since 108:** docket interpreter #4818, #4823, #4832, #4843, #4845 (off), #4826, #4828, #4829, #4838 (system alerts part 2, off), #4839 and #4852 (onboarding), #4840 and #4844 (intake), #4847 (Outlook save jobs: Failed OFFICE_012 instead of Completed without attachments), #4853 (docketing step, not registered), #4855 (Copilot widgets). NOT #4841, #4859. No setting, package, schema or role step.
- **Checks:** full unit tests recorded as passed for this commit (status `master-full-unit-tests`); 245 settings, same names, must-be-off names absent; IP's stop condition not triggered; no import batch on dev; no engine execution running.
- **Agreed at this commit:** uac-r2, intake, rules-engine (with rre-414, rre-408b), word-add-in, data-onboarding, ai-consolidation, ontology, mcp-r3, admin monitoring.
- **Deploy:** `-SkipBuild` from `C:\wtbffe-edbca08cb3`, 02:17:16Z to 02:19:07Z. Read-back 02:19:14Z: commit matches, on master, healthz 200, dataverse 200, anonymous 401; 245 settings; RQST-0031 unchanged.
- **Rollback:** 108, snapshot `C:\wtbffe-edbca08cb3\deploy\rollback\wwwroot-20261229T015313Z`, only for a real fault, `CommunicationPostSend` empty first, and ONLY when no intake run is held at Return with "ad" or "wd" in `sprk_processingjob.sprk_stagestatus`, RQST-0031 is not between approval and Returned, onboarding's three batch columns are not on dev and `FiledEmailContainerSince` is unset.
- **Passed:** intake's read-only look (02:20Z); ai-consolidation's Analysis check (earlier conversation returns; playbook run status NOT checked live, no screen calls it).
- **Watch 02:19Z to 02:50Z: PASS.** 213 requests, 0 5xx, 0 job failures; `system-alert-sweep` ran at 02:30Z and 02:45Z, success, 0 items; reconcile runs failed=0, moved=0; no OFFICE_012. Secure-census messages as on every day before. One known old error: `sprk_triggerphrases` missing (#3005, in the log since 12-15 at least).
- **mcp-r3 in Copilot (server part): passed** (save, cancel, create, focus after Next); wording fix #4863 for the next build.
- **mcp-r3's 30 MB test, 03:50Z to 03:54Z:** dev stayed healthy. Create from Copilot took 33.3 s, Copilot gave up at about 30 s: record and 4 of 5 files saved, the fifth cancelled. One 499 on `/mcp/legal-operations` and one [STAGED-DOC-SAVE] error at 03:52:43Z belong to it: a defect in mcp-r3's code, not of build 109.
- **Open:** a return on this build (RQST-0031); one Outlook save with an attachment ending Completed; tomorrow: nightly signal jobs recorded (ontology).

## 2026-12-28 — Console and four wizard pages from `f74ba49091ef93b806aa8fa190e9bbd376b710a5`: LIVE on dev

- **Content:** #4810 (review screen), #4819 (AI marks stay), #4820 (Docketing button and tab). NOT #4840 (intake's card): it needs a server after build 108, so the workflow (which takes master's tip) was not used.
- **Source:** Console bundle built by GitHub for this commit (run 52341766326), checked again; wizard pages built in `C:\wtcon-4b9813e656`. Published with `Deploy-SpaarkeAi.ps1` and `Deploy-WizardCodePages.ps1 -Name`, 20:47:20Z to 20:47:46Z, after uac-r2's schema step was done.
- **Read-back, live hash = build:** Console `264c764a19ba`, matter `91ceebef0310`, project `25385e143a9e`, work assignment `48a3a089ece9`, summarize files `912c8e752343`.
- **Rollback:** the five pages of before, saved 20:47Z in the restore points (`*-20261228T105107Z`, `*-20261228T11404*Z`).
- **Passed:** mcp-r3's retest of the AI marks: Console Create Matter, matter page, project page, the Create Project step in summarize files; no record created. The work assignment page shows no AI marks, so it was not tested.
- **Open:** a look at the Docketing tab in the real Console (needs a signed-in browser pane).

## 2026-12-28 — Dev BFF build 108 `7d5e4db55aa7352cfb450258750aa1e026e70858`: LIVE, watch PASSED, FINAL

- **Content since 107:** #4805 (intake Accept, not reachable while `JobBSuggest` is unset), #4809 (onboarding fallback team), #4813 (Compose copies keep the access level), #4688 (system alerts, off), #4815 (chat playbook Actions write a run record), #4816, #4819 (AI marks, Copilot form). No setting, package or schema step.
- **Checks:** full tests on this commit, run 52336053650, every shard passed; Router green; both schema verifies pass; 245 settings, same names as 107, must-be-off names absent; IP's stop condition not triggered; no import batch on dev.
- **Agreed at this commit:** uac-r2, intake, rules-engine, ai-consolidation, data-onboarding, ontology. Intake agreed to deploy during the owner's NDA test, before the approval of RQST-0031 (nothing in flight; its state unchanged after the deploy).
- **Deploy:** `-SkipBuild` from `C:\wtbffe-7d5e4db55a`, 19:48:50Z to 19:50:31Z. Read-back 19:50:37Z: commit matches, on master, healthz 200, dataverse 200, anonymous 401; 245 settings.
- **Passed:** mcp-r3's Copilot create form (marks stay after Back then Next, no record created); intake's first read-only look. ai-consolidation's chat run (19:56:48Z): one playbook Action, exactly one run row, it names the signed-in person, no document text in it; not tested: a failing or cancelled Action, a coded Action, a chat opened on a record. uac-r2's access reconcile job: full pass 19:59:29Z, 1,615 rows, 0 changed, 0 failed.
- **Rollback:** 107, snapshot `C:\wtbffe-7d5e4db55a\deploy\rollback\wwwroot-20261228T171327Z`; only for a real fault, `CommunicationPostSend` empty first. Not once data-onboarding's three batch columns are on dev, and not while `JobBSuggest` is on.
- **Watch 19:50Z to 20:21Z: PASS.** 141 requests, no 5xx, no 403, no job failure; census errors and renewals reads as on 107; one handled time-out of the prompt safety scan (500 ms limit; also seen on 2026-12-23). Two HTTP 400 from Dataverse on one access table read: not from 108 (14 to 32 a day since at least 2026-12-15), handed to uac-r2.
- **Open:** intake (approval and return of RQST-0031, the run list as administrator); after the first night: scheduled jobs still record their runs (ontology).

## 2026-12-28 — Eight PCF controls at `3967cbe1cf` (dev was behind since #4723): LIVE, look at the forms done

- **Imported** one by one with `Import-SolutionScoped.ps1`, 16:43:46Z to 16:51:24Z. For each: solution version as built, import job 100% without a failure, live `bundle.js` equal to the build.

| Control | Version | Was | Live sha |
|---|---|---|---|
| SpaarkeGridCustomizer | 1.1.2 | 1.1.1 | `9df6915e98c4` |
| CommunicationAttachments | 1.3.11 | 1.3.10 | `a8c1743ab55d` |
| CommunicationConnections | 1.8.2 | 1.8.1 | `0e5c21c69afd` |
| DocumentRelationshipViewer | 1.0.44 | 1.0.43 | `559b21a6062c` |
| RegardingResolver | 1.6.14 | 1.6.13 | `dcf6078239fb` |
| RelatedDocumentCount | 1.21.14 | 1.21.13 | `cde6ec0d2154` |
| SpeDocumentViewer | 1.0.35 | 1.0.34 | `383d82cca78b` |
| TrackingFieldTrio | 1.0.76 | 1.0.74 | `b548acf83cb7` |

- **On active forms:** RegardingResolver, RelatedDocumentCount, SpeDocumentViewer, TrackingFieldTrio. The other four are on no active form (read from `systemforms`).
- **Looked at 2026-12-29 17:53Z to 17:57Z, signed in as the owner:** Document (viewer, similar-documents count), Message (related record) and Matter (tracking) open and show data, light mode; the pop-up of the search button and saving were not tried. Known, not from this deploy: the Matter's search filter labels are clipped (#3585). Found: 135 of the newest 300 linked messages have no regarding record type, so the related-record box is empty or shows a name only; sent to messaging.
- **Rollback:** the live files from before: restore points `dev/pcf/eight-controls-20261228T1600Z`; or the previous solution version from git.

## 2026-12-28 — Dev BFF build 107 `c439983a87b4bc4b73bf957e0c102068f1c6b0d6`: LIVE, watch PASSED

- **Content since 106:** #4775, #4785, #4786, #4790, #4793, #4794, #4796, #4797 (Copilot create form), #4801, #4802, #4804, #4806, #4807. No setting, package or schema step.
- **Checks:** full tests on this commit, run 52291233245, every shard passed; Router green; both schema verifies pass; 245 settings, must-be-off names absent; IP's stop condition not triggered.
- **Agreed at this commit:** uac-r2, rules-engine, intake.
- **Deploy:** `-SkipBuild` from `C:\wtbffe-c439983a87`, 12:49:56Z to 12:53:28Z (received 12:51:58Z). Read-back 12:54:20Z: commit matches, on master, healthz 200, dataverse 200, anonymous 401; 245 settings, same names.
- **Rollback:** 106, snapshot `C:\wtbffe-c439983a87\deploy\rollback\wwwroot-20261228T121854Z`; only for a real fault, `CommunicationPostSend` empty first; if the candidates switch was ever on, ask rules-engine first.
- **Watch 12:53Z to 13:24Z: PASS.** 97 requests, no 5xx, no 403, no exception, no job failure; 22 Copilot calls, all 200; the census errors as on 106. One 401 on the Compose document webhook: not from this build, open issue #1561 (30 days: 70 such calls refused there, 36 on the mail webhook; no notification accepted on either).
- **mcp-r3:** Copilot create form PASSED (~13:17Z). Not seen live: the failed-link warning and #4793's text.
- **uac-r2:** access reconcile job PASS: 11 completed runs in write mode 12:53Z to 13:27Z, no failure, full sweep of 1,608 rows complete; every row was already correct, so no written value was seen live. **107 is final.** Open: intake, the next real inbound email.
- **Seen later, ~15:07Z:** three 503 on external portal routes after 15 s. Dataverse stalled in bursts (14:54Z to 14:58Z, 15:03Z to 15:11Z; 66 calls over 8 s on about 12 tables), normal again 15:16Z. No sign that 107 caused it; cause not proven. Each portal request makes 30 or more Dataverse calls: #4817.

## 2026-12-28 — PCF FormWizardHost 1.0.2 at `4b9813e656` (#4800, #4797): LIVE

- **Asked by** provisioning; uac-r2 agreed to the sign-in part. Before: 1.0.1. Built from `4b9813e656`; the bundle equals the one in the SpaarkeMaster source except for 9 line endings. Not in it: #4801 (console line), still open.
- **Import** of its own solution `SpaarkeFormWizardHost` (one control, no form, no table): 11:51:47Z to 11:52:40Z, import job 100%, solution 1.0.2, live bundle sha `2f056aa6d492`, equal to the build.
- **Seen ~11:57Z:** a Matter form carries `data-sprk-control-version` 1.0.2; New Matter opens the wizard inside the app, no sign-in window. Cancelled, nothing saved.
- **Rollback:** the bundle of before in `restore-points\dev\pcf\FormWizardHost-1.0.1-live`, or solution 1.0.1 built from the commit before #4800.

## 2026-12-28 — Console and four wizard pages at `4b9813e656` (#4797 create dialogs, #4753 titles): LIVE

- **Commit:** `4b9813e6560aacc104314a2a09da82d24a8a2e28`; asked by mcp-r3. The Console also carries #4745, IP's parts (#4702) and rules-engine's review screen (#4794, #4802), which nothing opens yet.
- **Console** `sprk_spaarkeai`: run 52279135222, live 10:51:07Z, sha `b501ae3306a6`, equal to the run's artifact; loads, and its Create Matter wizard opens.
- **Pages, 11:40:42Z**, from the checkout `C:\wtcon-4b9813e656`, four names given to `Deploy-WizardCodePages.ps1`: `sprk_creatematterwizard` `b415cbde4e7c`, `sprk_createprojectwizard` `e80e7496ee49`, `sprk_createworkassignmentwizard` `bf4b44cfc493`, `sprk_summarizefileswizard` `0dcb04eb2121`. Live bytes equal the builds; each page loads its first step. Nothing was saved in them. **mcp-r3's full retest PASSED** (~12:06Z, Console and all four pages; the failed-link warning only by tests).
- **Rollback:** the five files of before in the restore points (`sprk_spaarkeai-20261226T033643Z.html`, the pages `-20261210T04320xZ.html`).
- **Not updated:** the Copilot create form (ships in the BFF, build 107).

## 2026-12-28 — External portal at `bd39b306fe` (D-25, spa-r4): LIVE on dev

**spa-r4's signed-in checks PASSED** 2026-12-28 for one partner and one workforce account. Not checked: a workforce contact with granted records.

- **Commit:** `bd39b306fec64838315c29ad8fe5ccb9fdeb896a`, tag `external-spa-dev-bd39b306fe`, run 52277048123, success. Before: `604e525e59` (2026-12-11). The grid rows were on dev already (owner's yes in spa-r4).
- **Read-back 10:43Z:** 200, last changed 10:37:05Z, the texts of the new Events and Invoices lists are in the served bundle. Not checked: anything behind a sign-in (spa-r4 arranges it with the owner).
- **Rollback:** tag `external-spa-dev-rollback-604e525e59` (`gh workflow run deploy-external-spa.yml --ref <tag> -f environment=dev`), the portal first, the grid rows after.

## 2026-12-28 — Dev BFF build 106: `bd39b306fe` (master): LIVE, watch PASSED

- **Commit:** `bd39b306fec64838315c29ad8fe5ccb9fdeb896a`, 25 merges after 105; among them #4757, #4759, #4760, #4761, #4781, #4196, #2153. Agreed at this commit by uac-r2, rules-engine and intake.
- **Checks:** full unit tests green (run 52213630394, 0 failed in every shard log), both schema `-Verify` PASS, 245 settings, no must-be-off switch set, IP's stop condition not triggered. Read again 09:41Z: no running engine execution, no fresh intake run, queues empty.
- **Built** 05:49Z, **deployed** with `-SkipBuild` 09:49:04Z to 09:51:23Z; process start 09:50:44Z. A first attempt at 03:55Z stopped in the build, before anything was sent: this PC held every newly created program at its first start. The upload starts no such program, so it did not wait for a full all-clear.
- **Read-back 09:52:59Z:** ProductVersion carries the commit, on master, healthz 200, Dataverse 200, anonymous 401; the same 245 setting names; the document "modified by person" check PASS.
- **Watch:** PASS, 09:50:30Z to 10:21:30Z. 42 requests, no 5xx, no 403, no exception, no job failure, no failed dependency; no-access job 6 runs ok; census errors 48, the same as on 105. Very light traffic: playbook queries (#4196), inbound mail and external posts were not seen; uac-r2, intake and messaging check them.
- **#4196 live (uac-r2):** a short and a 41,645-character query returned the same 12 rows, no 400, 401 or 403. Not shown: a scheduled notification run (all seven playbooks inactive on dev) and a person with fewer rights.
- **Rollback:** build 105, `C:\wtbffe-bd39b306fe\deploy\rollback\wwwroot-20261228T032735Z`; floor and steps in `notes/conditions.md`.

## 2026-12-28 — System alerts role on dev (admin-monitoring task 004, part B): LIVE

- **Owner's go:** "Yes both", in admin monitoring's session (2026-12-27 21:09Z) and in uac-r2's (00:23Z), both read in the transcripts. Script `Set-SystemAlertRole.ps1` of `c0c97731af`.
- **Result:** role "Spaarke System Alert Administrator" (5 rights), 4 rights on the alerts table for "Spaarke Ontology Service". Dry run as expected, apply 00:55Z, verify PASS 00:57Z, second apply 0 changes; all exit 0. Nobody was given the role.

## 2026-12-28 — IP buttons: New and Save & New hidden for seven IP tables on dev: APPLIED, not visible in the app yet

- **Owner's go:** "Yes all seven", here and in IP's session (00:25Z). File `IpRibbons_seven-tables_v2_2026-12-27.zip`, SHA-256 `f27cae0a...6024bcf2`; source merged in #4765.
- **Before:** a fresh export equal to the approved state. **Import (scoped publish):** 00:37:12Z to 00:38:04Z, 100%, no failure or warning.
- **Read-back:** 21 hides added, nothing removed, no table setting changed; the seven field locks and change tracking of nine tables still on. The effective ribbon no longer has the buttons (two tables read). **Not live in the app: New still shown** on two lists at 01:15Z, 07:57Z and ~10:03Z. Cause read ~10:05Z in the app feed (`GetClientMetadata`): it is one import behind, with the 2026-12-27 hides and without these. A browser cache clear or a re-import does not help; the remedy is Regenerate ribbon metadata by the owner (Command checker), which also brings #4570.
- **Way back:** `C:\code_files\spaarke-restore-points\dev\ribbons-ip-20261228T002720Z\IpRibbons-before.zip`.

## 2026-12-27 — Trial run of SpaarkeMaster 1.6.0.0 on a temporary copy of ACME: PASSED (the real ACME is unchanged)

- **Owner's go:** 17:15Z here (copy, import, follow-up steps, delete the copy) and 19:19Z in provisioning's session (its steps).
- **Copy:** full copy into a new sandbox, 19:46Z to ~20:37Z; disconnected by provisioning before background work was switched on (21:03Z); administration mode on throughout.
- **Import:** published managed package 1.6.0.0 (hash checked), 21:08:59Z to 22:16:27Z, **67.5 minutes**, 1.4.0.1 to 1.6.0.0, 0 failures, no holding solution. 3 warnings: mobile offline can't be disabled by import for Account, Business Unit, Person (harmless).
- **pac stopped waiting at 60 minutes and printed "Solution import failed"** while the server went on. For the real run: `--max-async-wait-time 180`, the server's status decides, never a second start.
- **Provisioning's follow-up steps:** 22:27Z to 22:42Z, nothing failed; roles and keys as expected.
- **Real window (proposal):** 4 hours with nobody in ACME: backup and check 30 min, import up to 2 h, setup 30 min, user test 30 min, reserve 30 min.
- **Not proven by the copy:** an ordinary user saving records after the import; needs such a person in the window.
- **Kept:** the import job data in `C:\code_files\spaarke-restore-points\acme-rehearsal-20261227`.
- **Copy deleted:** started 23:12Z, confirmed gone 23:19Z; the real ACME reads Ready.

## 2026-12-27 — PCF CommunicationMessageActions 1.0.16 at master `3ab7fba67a` (#4770, for #4767): LIVE

- **Asked by:** messaging. **Contents:** on a record that is not a Message, the control shows nothing instead of a "Message actions are unavailable" box. No server change.
- **Checks before:** clean worktree build equal to the committed bundle (without CR); dev had 1.0.15.
- **Import (scoped publish):** job 21:48:08Z to 21:48:22Z, 100%, no failure; solution 1.0.16; live bundle 21:48:39Z identical to the build (762,720 bytes, `4b9cb191dd58df97`).
- **Browser, look only:** an email (Timesheet 12312026): the box is gone, timeline and reply box show. A Message record: reply box "Respond" with v1.0.16 and the timeline show. **PASS**; messaging told.
- **Rollback:** solution 1.0.15 from `3ab7fba67a^1`; live files in `C:\code_files\spaarke-restore-points\dev\pcf\CommunicationMessageActions-20261227T214035Z`.

## 2026-12-27 — System alerts table, views, form and menu entry on dev (admin-monitoring task 004, part A): LIVE

- **Asked by:** admin monitoring. **Owner's go:** in that session, 21:09Z ("Yes both"), dev only, for commit `c0c97731af`, run by the coordinator. The commit is NOT on master (draft #4688): an exception the owner approved, no server code. Part B (role) waits for uac-r2.
- **Steps:** `Set-SystemAlertSchema.ps1 -Apply` 21:23Z (table, 15 columns), `Deploy-SystemAlertUi.ps1 -Apply` 21:27Z (2 views, form, 1 ADMIN menu entry), the table added in the app designer without a menu entry and published ~21:40Z (`AddAppComponents` does nothing on dev).
- **Read-back:** both `-Verify` PASS (21:43Z), both second applies 0 changes. The app gained this one table, lost none; menu 113 to 114 entries, order unchanged. The first UI read-back failed on two form texts: publishing delay, gone minutes later.
- **Seen:** adding a table in the app designer switches its change tracking on (false before, true after).
- **Way back:** menu, form and view backups in rules-engine's side-session notes folder (`system-alerts-004-dev-run`); the empty table can stay. Alerts stay off (setting).

## 2026-12-27 — PCF CommunicationTimeline 1.0.17 at master `aee6f64718` (#4745): LIVE

- **Asked by:** messaging, after the owner's "Yes merge" in its session. **Contents:** email replies from the reply box are linked to the conversation they answer. No server change.
- **Checks before:** clean worktree build equal to the committed bundle (without CR); the same `/api/` routes as 1.0.16; dev had 1.0.16.
- **Import (scoped publish):** job 19:14:37Z to 19:14:50Z, 100%, no failure; solution 1.0.17. Live bundle 19:15:27Z, identical to the build (831,520 bytes, `01921294ff0f152d`).
- **Browser, look only, nothing sent: PASS** on one email-only conversation: the email shows, the reply box has To (filled), Cc, Bcc, subject and attachments, Send disabled while empty, footer v1.0.17. 30 to 60 seconds until the content showed (busy PC); one 401 and several 404 in the console, requests unknown. Not tested: a real send, mixed and Messages-only conversations.
- **Rollback:** solution 1.0.16 packed from `272ac637c0^1`; live files in `C:\code_files\spaarke-restore-points\dev\pcf\CommunicationTimeline-20261227T191057Z`.

## 2026-12-27 — IP buttons, forms, views and menu from `2b99622153`: steps 2 and 3 LIVE; New on the main lists still to hide

- **Decision:** the owner's yes in this session: 2026-12-26 for the change itself, 2026-12-27 ("Yes to both") for the two extra hides (Add Existing on the lists, Delete on the forms of trademark classes, design items, renewals).
- **Checks before:** `IpRibbons` unchanged on dev since 2026-12-10; a fresh export against IP's file (SHA-256 `1400612c1431`) showed additions only; the three new tables had no sprk ribbon entries; the dry run of step 3 showed exactly the approved items.
- **Step 2, buttons:** `Import-SolutionScoped.ps1 -SolutionUniqueName IpRibbons`, job 17:49:44Z to 17:51:06Z, 100%, no failure or warning. Read-back: the exported ribbons equal the file for all nine tables; the hidden buttons are no longer served for the three tables; "Right actions" is served on `sprk_ipright`.
- **Step 3:** `Deploy-IpMatterManagementUi.ps1 -Apply` 18:01:38Z to 18:04:03Z (form script, six new views, IP Right and IP Renewal forms, two menu entries), 11 changes, read-back clean; `-Verify` PASS 18:05Z.
- **App table:** `AddAppComponents` answers success and does nothing on dev (known), so `sprk_iprenewal` was added in the app designer without a menu entry; published 18:27:41Z, site map unchanged, `-Verify` PASS with "sprk_iprenewal is in the app".
- **Seen in the app:** All IP > Renewals opens, both menu entries are there, 0 rows. The main list still shows Delete (hidden on the server, old client copy) and New (NOT in the file: it hides New only on subgrids, for all three tables). Reported to IP, which builds a small follow-up file.
- **Not checked:** no form, subgrid or "Right actions" button opened in the app.
- **Rollback** (`C:\code_files\spaarke-restore-points\dev`): `ribbons-ip-20261227T172605Z`, `ip040-backup-20261227-130241` (forms and site map), `forms-ip-20261227T174525Z`, `webresources\sprk_ipright_form.js-20261210T144342Z.js`.

## 2026-12-27 — Dev BFF build 105: `bc95e5efb4` (master): LIVE, watch PASSED

- **Contents since 104:** intake #4746 (email door, off), rules-engine #4752 (tests) and #4753 (European renewals; planner number 4 to 5). Not in it: #4756, and IP's change to the id of a right's creating Action.
- **Decision:** the coordinator's. intake, rules-engine and uac-r2 agreed at this commit.
- **Checks before:** `master-full-unit-tests` success on the commit (run 52101342876, 15 result lines, 0 failed), Router and complete ArchTests green; both schema verifies exit 0; 245 settings; every must-be-off switch absent, now also `IntakePipeline:Doors:Email`; work queues empty, no engine job, no open rules job.
- **Deploy:** started 12:06:00Z (build included), finished 12:29:40Z; application started 12:28:42Z.
- **Read-back 12:30:48Z:** ProductVersion exact, on master; healthz and healthz/dataverse 200; `/api/me` 401; 245 settings, names unchanged; document-modifier verify exit 0.
- **Watch:** PASS, 12:28:42Z to 12:58:42Z. 41 requests, no 5xx, no 403, no exception, no failed dependency; no-access job 6 runs ok; census errors 48, the same as on 104; dead letters unchanged; no line from the email door and no error naming its two columns. **Inbound mail: not seen** (no email arrived), so the changed association code is unproven; intake checks the next one. No traffic from people. 0 events and 0 IP rights created since the start of sealing.
- **Rollback target:** build 104, `deploy/rollback/wwwroot-20261227T120323Z`. It reads what 105 writes (code reading by intake and rules-engine, not tried) as long as no rules release with the new renewal conditions is applied on dev; after such a release never below 105.

## 2026-12-27 — Dev BFF build 104: `2671a192d2` (master): LIVE, watch PASSED

- **Asked by:** word-add-in (#4747, attachments on emails Spaarke stored itself). **Also since 103:** uac-r2 #4748 (one record rule for sends into a conversation), rules-engine #4729 and #4740 (the two USPTO pollers, off), #4733, #4737; data onboarding #4731 and the IP script #4749 are not in the server. Not in it: IP's change to the id of a right's creating Action.
- **Decision:** the coordinator's. uac-r2 and rules-engine agreed at this commit; word-add-in: queued messages are read by both versions (read in the code).
- **Checks before:** `master-full-unit-tests` success on the commit (run 52059314621), Router green; both schema verifies exit 0; 245 settings; every must-be-off switch absent, now also `Rules:Connectors:Tsdr:Enabled`; work queues empty, no engine job.
- **Deploy:** started 05:35:10Z (build included), finished 06:00:58Z; application started 06:00:11Z.
- **Read-back 06:01:53Z:** ProductVersion exact, on master; healthz and healthz/dataverse 200; `/api/me` 401; 245 settings, switches absent; document-modifier verify exit 0.
- **Watch:** PASS, 06:00:11Z to 06:30:11Z. 49 requests, no 5xx, no 403, no exception; no-access job 6 runs ok; census errors 48, the same as on 103; two 500s from Dataverse's organization service, seen on earlier builds too. No traffic from people: attachments, sends into a conversation and every other write are not proven. 0 events and 0 IP rights created since the start of sealing.
- **Rollback target:** build 103, `deploy/rollback/wwwroot-20261227T053323Z` (it seals); let `office-upload-finalization` run empty first; tell uac-r2, it takes #4747 and #4748 away. Never 102 or older.

## 2026-12-27 — IP pages and the event form script from `2b99622153`: steps 1 and 4 LIVE, 2 and 3 waiting

- **Decision:** the owner's yes in this session (2026-12-26, "yes, after the build"); after uac-r2's END notice.
- **Live, each equal to the build byte for byte:** `sprk_event_sidepane_form.js` 02:14Z (`b8308763020b`), `sprk_accesspermission_inherited` 02:15Z (`187fcfb86e65`), `sprk_iprightactions` new 02:16Z (`1d44773490b5`), `sprk_createiprightwizard` (`a64746aeba17`), `sprk_wizard_commands` (`909596a6a32e`), `sprk_ipadministration` ~02:20Z (`a3719fa1300d`; `-Verify` PASS, the menu area existed already).
- **Waiting:** IP ribbons (the file also hides Add Existing on the lists and Delete on the forms: not approved yet), and `Deploy-IpMatterManagementUi.ps1 -Apply` behind it (its class and design-item lists rely on the ribbons to hide New and Delete). Dry run of the latter clean.
- **Not checked:** nobody has opened the pages yet.
- **Rollback:** `C:\code_files\spaarke-restore-points\dev\webresources\*-20261227T014711Z`; `sprk_iprightactions` did not exist before.

## 2026-12-27 — Dev BFF build 103: `2b99622153` (master), the first with the IP module: LIVE, watch PASSED

- **Contents since 102:** IP module #4702, #4707, rules-engine #4713, #4716, #4718 (off), #4703, #4705, inbound mail #4715, #4721, data onboarding #4695, #4722, #4720, #4726. Not in it: #4729, #4731, #4740.
- **Decision:** the coordinator's, after uac-r2's "gate done". The owner's yes (00:23Z, in uac-r2's session) covers the filing type codes and recording the start of sealing for exactly this commit; uac-r2 does both.
- **Checks before (00:36Z to 01:14Z):** full master tests green on the commit; 50 of 50 filing type codes; IP reference, IP ownership, creator-person and document-modifier verifies exit 0; 245 settings, every must-be-off switch absent; queues empty, no open rules job, no engine job; `sdap-jobs` 4,116 dead letters (all kinds, `rules.*` not counted apart); #4487, #4490, #4660 live before; IP's counts all 0 (00:56Z); uac-r2 OK (01:14Z).
- **Deploy:** package of 19:24Z, `-SkipBuild`, 01:20:00Z to 01:22:38Z; application started 01:21:07Z.
- **Read-back 01:24:16Z:** ProductVersion exact, on master; healthz and healthz/dataverse 200; `/api/me` 401; 245 settings, switches absent.
- **Watch:** PASS, 01:21:07Z to 01:51:07Z. 43 requests, no 5xx, no exception, no failed dependency; no-access job 6 runs ok; census errors 48, the same as on 102. New: the access jobs now also read `sprk_iprenewal` (0 rows). Hardly any traffic: IP, rules, finance and mail writes are not proven.
- **Start of sealing:** recorded by uac-r2 at 2026-12-27T01:58:50Z, read back, `-Verify` parts 1 and 2 PASS, 0 engine rows since the start of the deploy. Field security of the five changing values is a later step.
- **Rollback target:** none. Since the start of sealing, never a build that does not seal, so not 102: roll forward, or ask uac-r2 first.

## 2026-12-26 — PCF CommunicationTimeline 1.0.16 at master `447f147c7a`: LIVE

- **Asked by:** messaging (#4732, for #4687). **Contents:** under a conversation that holds Messages or is empty, the form's reply box sends a Message into it; an email-only conversation still replies by email. No server change.
- **Checks before:** PR head `4d2d512218` 38 passed, 10 skipped, 0 failed; dev served the committed 1.0.15 exactly; every route the bundle calls is in the live server (`e25dd1a715`), the only new one is `/api/config`; clean worktree build equal to the committed bundle (without CR).
- **Import (scoped publish):** 20:14:56Z; solution 1.0.16, import job 100, no failure in the job data. Live bundle 20:15:26Z, identical to the build (831,412 bytes).
- **Browser (messaging's report, nothing sent): PASS** on three conversation forms (Messages only, email only, mixed): messages load, no sign-in prompt, reply box shown and right for each kind; footer 1.0.16 read on two of them. Seen, not blocking: 20 to 40 seconds until the content shows (pane hidden, not a reliable time), one 401 in the console of the first form, request unknown. Not tested: a real send, needs the owner's yes.
- **Rollback:** solution 1.0.15 packed from `447f147c7a^1`; live files in `C:\code_files\spaarke-restore-points\dev\pcf\20261226T200920Z-timeline-1016`.

## 2026-12-26 — Control plane (provisioning service) at master `2b99622153`: LIVE, API and Worker

- **Asked by:** provisioning-r1, because the live one was too old for the published SpaarkeMaster 1.6.0.0. It also reaches ACME. **Owner's go:** in this session, 2026-12-26 ("Yes to both", for this commit).
- **Contents since `8e32dd6d35`:** #4559 (H7b version 19), #4670, #4693, #4694, #4700, the IP seeders. The customer template was already published from `9aad3e9ac4` (unchanged since).
- **Checks before:** full master tests green on the commit (15 passed lines, 0 failed); no new setting, permission or sidecar image (provisioning); 4 environment rows without a current run; queue `sprk-provisioning-jobs` 0 active, 0 scheduled, 10 dead letters (left).
- **Deploy:** `Deploy-ControlPlane.ps1 -Environment dev -Target Both -Swap`, finished 16:54:33Z, exit 0, all the script's checks OK.
- **Read-back ~16:57Z:** the shared Core file on both services and the Worker file carry the commit and equal the build byte for byte; `/healthz` and `/ping` 200 on both; still no current run, queue unchanged. The API's own host file carries the commit too (17:05Z). provisioning's after-checks, 16:52Z to 17:14Z (its report): clean, one start each, two canceled operations during the swap, none after. No provisioning run has used it yet.
- **Way back, only while no run has started with it:** swap the API slots back, redeploy the Worker from `8e32dd6d35`. After a run, fix forward.

## 2026-12-26 — Control CommunicationTimelineRegarding removed from dev

- **Asked by:** the daily triage session (#4679). **Owner's go:** in this session, 2026-12-26 ("Yes to both").
- **Done 16:43Z:** right before, one component and 0 dependencies; deleted CommunicationTimelineRegardingSolution 1.0.12, then the control. Read back: both gone, no web resource with that name; CommunicationTimeline 1.0.15 and SpaarkeMaster 1.3.7.0 still there.
- **Way back:** import `C:\code_files\spaarke-restore-points\dev\pcf\20261226T161456Z-timelineregarding-retire\CommunicationTimelineRegardingSolution_1.0.12.zip` (not tried).

## 2026-12-26 — Five controls at master `e25dd1a715`: LIVE

- **Asked by:** messaging (#4643). Built in a clean worktree; all five builds equal the committed bundles (without CR). Imported one at a time, scoped publish, every import job 100 without a failure, every live bundle identical to the build.
- **Versions, before to after, and bundle time:** CommunicationActions 1.3.34 to 1.3.36 (03:39:41Z), CommunicationConversationPanel 1.18.20 to 1.18.21 (03:40:39Z), CommunicationMessageActions 1.0.14 to 1.0.15 (03:41:34Z), CommunicationTimeline 1.0.14 to 1.0.15 (03:42:49Z), SemanticSearchControl 1.1.101 to 1.1.103 (03:45:17Z).
- **Browser, Matter form (03:52Z):** PASS for ConversationPanel (v1.18.21, three conversations) and SemanticSearchControl (v1.1.103, documents listed); no sign-in prompt. Not seen by me: MessageActions, Timeline (Message and Communication Thread forms) and CommunicationActions (on no main form).
- **messaging's result (reported, 03:53 to 04:00Z, nothing sent):** loads correctly. MessageActions 1.0.15 (no To, Cc or Bcc; Attach present), Timeline 1.0.15 on both forms, ConversationPanel, SemanticSearchControl; Console makes one config request per page load. Not checked: CommunicationActions (on no form), everything that needs a test send (waits for the owner's yes), and the texts for a refused Message and an unconfirmed email. Forms take 20 to 40 seconds to show their controls in the browser pane; cause unknown, no earlier measurement.
- **Rollback:** the previous solution versions, packed from `421a7378f5`; live files in `C:\code_files\spaarke-restore-points\dev\pcf\*-build102-round`.

## 2026-12-26 — Console, conversation page and Push Updates script: LIVE

- **Why now:** #4643 (messaging) needed the server first; #4693's script (field-mapping) goes in the same round. `@spaarke/auth` changed (public config store, #4643); code-reuse told before.
- **Script `sprk_fieldmapping_push`** (live name without `.js`): 03:35:15Z, 15,798 bytes, sha256 `022e1e5f…9b65ff`, read back identical. The version before was exactly the previous source.
- **Conversation page:** clean build from `e25dd1a715`, 03:35:37Z, 1,563,818 bytes, sha256 `f23f5785…e04117`, read back identical. The page has no tests of its own.
- **Console:** run 51891057658 at master `6dfc10772c` (no client difference from `e25dd1a715`), 03:36:43Z, 6,699,458 bytes, sha256 `8fc146f1…8aed02`, identical to the run's build.
- **Browser, conversation page in the Matter Management app (03:47Z):** PASS, silent sign-in, thread list and a conversation with its attachment loaded. **Console (03:50Z):** PASS, silent sign-in, Worklist loaded.
- **Rollback:** `sprk_fieldmapping_push-20261207T025301Z.js`, `sprk_communicationconversationpage-20261224T185516Z.html`, `sprk_spaarkeai-20261225T161629Z.html`.

## 2026-12-26 — Dev BFF build 102: `e25dd1a715` (master): LIVE, watch PASSED

- **Contents since 101:** messaging #4675 (a Message notifies everyone in its conversation), field-mapping #4674, #4684, #4689, #4692, #4693, #4698, word-add-in #4680 (HTML email text; the welcome email's stored copy no longer holds the password), rules-engine #4690, #4696 (docket interpreter, off). No IP module, no setting, schema or role step.
- **Decision:** the coordinator's. intake agreed that it goes before the owner's NDA test; the hold had been the coordinator's own precaution. The owner decided that the IP module merges after 102 (reported by IP).
- **Checks before:** `master-full-unit-tests` success on this commit (run 51882882845, started by hand); 48 job logs read: 19 test assemblies, 87,408 passed, 0 failed, no retry; uac-r2 AGREE at the exact SHA; messaging, word-add-in and intake OK; both schema verifies exit 0; 245 settings; five switches absent (now also `Rules:Interpreter`); three parked intake runs, no engine job, queues empty.
- **Build:** ahead in `C:\wtbffe-e25dd1a715`, 185 files, all 7 widgets embedded. Deployed with `-SkipBuild` 02:54:30Z to 02:56:41Z.
- **Read-back 02:56:52Z:** ProductVersion exact, on master; healthz and healthz/dataverse 200; `/api/me` 401; 245 settings, switches absent, both DirectMessage settings present. Application started 02:55:55Z.
- **Watch:** PASS, 02:55:55Z to 03:25:55Z. 47 requests, no 5xx, no 403, no exception; the no-access job ran 6 times, all ok; census errors 48, the same as on 101. Very light traffic: Messages, HTML email, filing and field-mapping pushes are not proven. Open: uac-r2's two looks (a Message to several test users, a task from an HTML email waits for approval).
- **Rollback target:** build 101, `deploy/rollback/wwwroot-20261226T022915Z`; let the `CommunicationPostSend` queue run empty first. The newer add-ins may stay.

## 2026-12-26 — Office add-ins at master `e25dd1a715`: LIVE

- **Contents since `95ed14b0dc`:** #4680 (Quick Save), and through shared code #4118 (`@spaarke/auth` 2.1.0) and #4643 (Email tab says "may have been sent" when the mail service does not confirm). No manifest change.
- **Upload:** run 51886207716, 02:48:49Z to 02:51:20Z, success, just before BFF build 102 as #4680 needs.
- **Read-back 02:51Z:** all 66 public files identical to the run's build (the settings file cannot be downloaded).
- **Pane sign-in (#4118):** PASS in Outlook and Word (the owner, reported by word-add-in 2026-12-26). Saving from Word and Outlook and sending emails from the add-in: done by the owner (told here 2026-12-26). Not named: a `.md` attachment, removing a file during upload.
- **Rollback target:** the same workflow with `95ed14b0dc` (full SHA).

## 2026-12-25 — Console `sprk_spaarkeai`, `sprk_procedurespage` and `sprk_invoicereviewpage`: LIVE

- **Why now:** they needed BFF build 101 first. Console: #4632 (mcp-r3). Pages: #4642 (ebilling).
- **Pages:** built clean from `421a7378f5`; page tests 197 and 768 passed, 0 failed. `sprk_procedurespage` 16:12:22Z, 1,335,537 bytes, sha256 `1a5f8b62…cea9d0b`; `sprk_invoicereviewpage` 16:12:34Z, 2,122,383 bytes, sha256 `5df855e5…e9cf76`. Both read back identical and served. Both also get the `@spaarke/auth` of #4118 (code-reuse told before); Invoice Review was last published 2026-12-11, so it also carries #4413 and #4598. Its live name is `sprk_invoicereviewpage`, not `sprk_invoicereview` as my notes said.
- **Console:** workflow run 51812790669 at master `6c616a3f30` (client inputs equal to `421a7378f5`), 16:16:29Z, 6,697,421 bytes, sha256 `9d72446a…2fde7d`.
- **Sign-in (code-reuse's report, 2026-12-25): PASS** on both pages and the Console: silent, no prompt, data loads. Both pages run MSAL 5 (I had told code-reuse 3.x).
- **Not seen in the app by me:** ebilling checks both pages, mcp-r3 the Console.
- **Rollback:** `sprk_procedurespage-20261224T141433Z.html`, `sprk_invoicereviewpage-20261211T055711Z.html`, `sprk_spaarkeai-20261224T182345Z.html`.

## 2026-12-25 — Control plane (provisioning service) at master `8e32dd6d35`: LIVE, API and Worker

- **Asked by:** provisioning-r1. It also reaches ACME. **Owner's go:** given in this session on 2026-12-25 ("Yes, update it", for this commit). Without #4559.
- **Checks before:** the Worker's Graph permission read back (granted by the owner's approval in provisioning's session); no environment row with a current run; queue `sprk-provisioning-jobs` 0 active, 0 scheduled, 10 dead letters (left); BFF build 101's watch finished.
- **Deploy:** `scripts/provisioning/Deploy-ControlPlane.ps1 -Environment dev -Target Both -Swap` from a clean checkout, 15:49:27Z to 15:55:34Z, exit 0, all the script's checks OK (health, queue properties, required settings).
- **Read-back 15:57Z:** the live API and Worker files both carry `8e32dd6d35`; `/healthz` and `/ping` 200 on both; still no current run; queue unchanged. provisioning's after-checks (its report, 16:29Z): clean, no warnings, errors, 5xx or restarts; one harmless refused connection to the metadata address per service at start. No provisioning run has used it yet.
- **Way back, only while no new run has started:** API: swap the slots back (staging now holds the earlier API, `fd94b72588`). Worker: redeploy `b531468657`. After a run, fix forward.

## 2026-12-25 — Dev BFF build 101: `421a7378f5` (master): LIVE, watch PASSED

- **Contents since 100:** #4592, #4607, #4608, #4612, #4614, #4619, #4630, #4632, #4640, #4642, #4646, #4649, #4653, #4655, #4656, #4660 (#4664 is a script and tests, #4665 notes). No IP module, no setting or schema step.
- **Decision:** the coordinator's. The owner no longer waits for the NDA test (relayed by the owner's session, "Yes deploy"); intake was told before and adjusted its test.
- **Checks before:** CI on `2700b36dac` and on #4664's merge: 19 job logs each, 0 failed, 87,113 and 87,135 passed (nothing under `src` changed after that); uac-r2 AGREE at the exact SHA; both schema verifies exit 0; 245 settings; four switches absent; both DirectMessage settings present; no open intake job; no `sprk_familyvalues` in the diff.
- **Build:** ahead in `C:\wtbffe-421a7378f5`, 185 files, all 7 widgets embedded, zip 46.45 MB. Deployed with `-SkipBuild` 15:15:51Z to 15:17:50Z.
- **Read-back:** ProductVersion exact, on master; healthz and healthz/dataverse 200; `/api/me` 401; 245 settings; four switches absent; both DirectMessage settings present. Application started 15:16:57Z. First messages: no 5xx, no exception.
- **Watch:** PASS, 15:16:57Z to 15:46:57Z. 44 requests, no 5xx, no 403, no exception; the no-access job ran 6 times, all ok; census warnings at the usual level. Very light traffic: Messages, record create and update, filing, finance and share writes are not proven. messaging's unfiled-Message test (#4646) waits for the owner's sign-in in its browser pane.
- **Unfiled Message (#4646), messaging's report: PASS**, sent 20:21:57Z on 101. uac-r2's read of the row: PASS, right owner and exactly the two expected shares. No rollback reason.
- **Rollback target:** build 100, `deploy/rollback/wwwroot-20261225T144827Z`. Let the `CommunicationPostSend` queue run empty first and note the time for messaging. No data step.

## 2026-12-24 — PCF CommunicationConversationPanel 1.18.20 at master `3a9fd07b69`: LIVE

- **Asked by:** field-mapping (#4629, bundle replaced by #4637). **Contents:** unread marks no longer late on long lists (#4618), `@spaarke/auth` 2.1.0. No server change.
- **Not published:** the bundle of `678c7c78b9`. It was built without the lock files (webpack 5.114.3 instead of 5.108.4) and differed from a clean build. #4637 replaces only `bundle.js`; field-mapping's build and mine are equal (`e5ae0b21f8fb…`, without CR). Lock file drift: #4638.
- **Checks before:** #4637: 33 passed, 12 skipped, 0 failed. Dev served 1.18.19 (`9c95cf9940ed…`), equal to the restore point.
- **Import (scoped publish):** 22:31:01Z; solution 1.18.20, import job 100, no failure in the job data. Live bundle equals the build.
- **Browser (Matter form, Overview tab):** PASS. Shows v1.18.20, threads and messages load, no sign-in prompt. Not checked: the unread marks themselves (field-mapping, after the owner's sign-in), the Project and Work Assignment forms.
- **Later check (field-mapping's report, 2026-12-25): PASS.** 1.18.20 loads on a Matter with messages and on a Project and a Work Assignment without; no sign-in prompt, no blank page. Not covered: a Project or Work Assignment with messages, form load times.
- **Rollback:** solution 1.18.19 from `31c3b40c7d`; live files in restore points `dev\pcf\20261224T195724Z-conversationpanel`.

## 2026-12-24 — Console `sprk_spaarkeai` and `sprk_communicationconversationpage.html` at master `2e832e1017`: LIVE

- **Asked by:** field-mapping (#4618, unread marks appear as they arrive). **Also in it:** #4118 (a sign-in button when silent sign-in fails, `@spaarke/auth` 2.1.0). No server change.
- **Checks before:** master CI green on this commit, 0 failed in every test job; `ConversationWorkspace` tests 65 passed, 0 failed; code-reuse (#4118), field-mapping and intake agreed; both live files saved first.
- **Console:** live 18:23:45Z (run 51642753803), 6,697,030 bytes, sha256 `a013ef27…8d024e`, identical to the run's build. **Conversation page:** live 18:55:16Z, 1,560,280 bytes, sha256 `2ee45987…1faa84e`, identical to a clean worktree build; served file identical too.
- **Browser, direct URL, no cached account:** the new sign-in screen appeared, after more than a minute. The sign-in window then failed with AADSTS50011: the direct URL uses the BFF's app registration, which does not list the two redirect pages. Inside the app the pages use another registration, which lists both. Older versions have the same fault, so no rollback. code-reuse files the slow prompt and the mismatch.
- **Browser, inside the Matter Management app, signed-in user (~19:02Z):** PASS for both. No sign-in prompt, `@spaarke/auth` 2.1.0 in the Console's log, Console connected with the Worklist loaded; the conversation page showed its thread list with unread marks and a thread's messages. The conversation page signed in silently without a cached account. Not timed: the marks appearing one by one (field-mapping checks). **Owner's incognito check inside the app (code-reuse's report):** PASS, signed in without a Spaarke prompt. So the sign-in window itself has not been completed successfully anywhere yet.
- **Unread marks (field-mapping's report, 2026-12-25): PASS**, read only. Conversation page: 50 threads, 50 count calls, all 200, six at once, complete after about 4 s, next 50 too. Console Messages workspace: marks shown, same calls.
- **Not deployed:** the conversation panel PCF (field-mapping sends 1.18.20) and `sprk_/scripts/bff_auth.js` (code-reuse: leave it).
- **Rollback target:** `sprk_spaarkeai-20261224T060512Z.html` and `sprk_communicationconversationpage-20261224T001742Z.html`.

## 2026-12-24 — PCF CommunicationTimeline 1.0.14 and CommunicationTimelineRegarding 1.0.12 at master `45996df8f8`: LIVE

- **Asked by:** the daily quality-alert session (#4611). **Contents:** version bumps and rebuilt bundles; they bring in the shared-library changes since 2026-12-10, mainly #4385 (switching threads mid-load). No server change.
- **Checks before:** PR checks 33 passed, 12 skipped, 0 failed; a fresh build in a clean worktree equals the committed bundles; dev served the previously committed bundles exactly; messaging agreed, for dev only.
- **Import (scoped publish):** 15:47:46Z and 15:48:36Z. Both solutions at the new version, import jobs 100, no failure in the job data.
- **Read-back:** live bundles identical to the build: `7b925673…` (15:48:25Z) and `8cab47b1…` (15:49:04Z).
- **Browser (the quality-alert session's report, 2026-12-24):** PASS for CommunicationTimeline: v1.0.14 shown and messages load on the Message and Communication Thread forms, polling continues, and moving to another thread while the first response was held back showed only the second thread's messages. Limits: moving between records rebuilds the control, so #4385's in-place switch is covered by unit tests only; CommunicationTimelineRegarding 1.0.12 not checked, no main form uses it (custom pages not searched).
- **Later check (quality-alert triage's report, 2026-12-25):** the in-place thread switch of #4385 PASSES live on the conversation page (a late answer of a 12-second poll changed nothing). CommunicationTimelineRegarding is on no form on dev and has no dependencies; the owner is asked whether to retire it, so keep it as it is.
- **Rollback target:** solutions 1.0.13 and 1.0.11, packed from the commit before `45996df8f8`. Live files saved in `C:\code_files\spaarke-restore-points\dev\pcf\20261224T152138Z-timeline`.

## 2026-12-24 — `sprk_procedurespage` at master `6b3637be4d`: LIVE

- **Asked by:** ebilling. **Contents since `437893234b`:** #4604 (#4590), #4606 (#4602), and #4598 (a refactor that does not change this page). No server change.
- **Checks before:** #4606's PR checks all passed and its page inputs equal the merge commit's; clean worktree build; the page's tests 196 passed, 0 failed. Master CI on this commit had not finished.
- **Live 14:14:33Z,** 1,332,376 bytes, sha256 `e7245548…f044de`, read back identical; the served page holds the new text.
- **Peer's check:** ebilling's browser check 14:16Z to 14:20Z PASS (its report): messages and Dismiss, upload windows without a size, publish window text (shown with a changed read answer in its browser; the real data case is covered by automated tests only). Nothing was published. Retry after a failed save: automated tests only. The first reload still showed the old page, the second the new one. Left on dev: a draft version 2 with a draft rate card on the test Rate card.
- **Rollback target:** `sprk_procedurespage-20261224T060534Z.html`.

## 2026-12-24 — Office add-ins at master `95ed14b0dc`: LIVE

- **Contents since `6cca022eba`:** messaging-r4's composer fixes `dcfb6872ae` and `deca377cb1` (Email tab: a file without a browser type is judged by its extension; removing a file during upload no longer blocks Send). No change in `src/client/office-addins` code.
- **Checks before:** master CI green (86,207 passed, 0 failed, unit tests "pass"); word-add-in agrees on the content; nothing in it needs a newer BFF than build 100.
- **Upload:** first use of the manual path from #4593: run 51597106896, 13:42:25Z to 13:45:20Z, success.
- **Read-back 13:46Z:** all 65 public files identical to the run's own build; both task panes and their scripts answer 200.
- **Not checked:** nobody has opened the add-ins in Outlook or Word yet. A pane left open from before needs to be reopened: the old script files are gone (404), as after every upload.
- **Rollback target:** the same workflow with `6cca022eba` (full SHA). A copy of the old live files is in `C:\code_files\spaarke-restore-points\dev\office-addins\20261222T195009Z-6cca022eba` (66 files; the site settings file cannot be downloaded).

## 2026-12-24 — Dev BFF build 100: `437893234b` (master)

- **Contents since 99:** #4555, #4566, #4584. No setting, schema or infrastructure step.
- **Checks before:** master CI green (19 job logs, 0 failed, 86,110 passed; fewer than on 99 because #4579 stopped running the seam tests twice, no test file deleted); uac-r2 AGREE at the exact SHA; every project's OK; both schema verifies exit 0; 245 settings; four switches absent; no open intake job; 0 matters and 0 projects created since 03:55Z.
- **Build:** ahead in `C:\wtbffe-43789323b`, 185 files, all 7 widgets embedded (record-card and record-create included, uac-r2's condition). Deployed with `-SkipBuild` 05:26:46Z to 05:29:04Z.
- **Read-back:** ProductVersion exact; healthz and healthz/dataverse 200; `/api/me` 401; the new project-to-matter link route 401 without a token; 245 settings; four switches absent. Application started 05:28:30Z. First messages: no 5xx, no exception, no widget or record tool error.
- **Watch:** PASS, 05:28:30Z to 05:58:30Z. 49 requests, no 5xx, no 403, none of the peers' warning messages. One exception: a 15-second timeout in `NoAccessShareReconciliationJob` at 05:45:15Z; the same job has had it once or twice a day since at least 2026-12-18, so it is not from this build. uac-r2 (from the code): harmless, the job runs every 5 minutes and repeats the work. Tell uac-r2 if two runs in a row fail (`[NO-ACCESS-RECON] heartbeat status=error`) or it happens clearly more often than twice a day. Very light traffic: record create and update, pre-fill, finance, filing, share writes, decisions and the intake engine are not proven.
- **mcp-r3's live checks (its report, 2026-12-24):** Console create matter and project with a file, and Cowork create, update and refusal of a stale change: PASS. Copilot Chat create and update: FAIL, a permission loop, nothing saved (#4621). Also filed: #4622, #4623, #4624. No rollback asked. Not run: large files, file refusals, light theme, keyboard.
- **intake's synthetic NDA (its report):** RQST-0030 reached Awaiting approval, so the intake engine works on this build with image `81b77e8e`.
- **Console `sprk_spaarkeai`:** live 06:05:12Z, 6,690,636 bytes, sha256 `c482fef0…ea6209e`, read back identical. It is the workflow's own build of `3442e94243`; no Console input changed from there to `437893234b`. Rollback: `sprk_spaarkeai-20261224T041845Z.html` (`35ec5014ab`). **If the BFF goes back to 99, restore this too.**
- **`sprk_procedurespage` (with #4583):** built from `437893234b`, live 06:05:34Z, 1,331,482 bytes, sha256 `21739acf…2e4966`, read back identical. Rollback: `sprk_procedurespage-20261224T042846Z.html`. ebilling's browser check: PASS ("Choose a firm"; both missing-firm cases refused next to the field; no record created). #4584 has no browser check: only automated tests cover a save that times out.
- **Peers' checks:** contracts-r2, read-only: PASS (agent and matter profiles, 401 without a token, 39 MCP tools as expected). Not checked by it: tool calls, profile writes, a non-admin caller, contract reviews. ebilling, ~13:08Z (its report, with the owner's yes for the irreversible steps): PASS for the rest of #4506 and #4573: draft card deleted with its rates, card published, version published and in force, Rule Review read-only without a Draft version. messaging-r4 (its report): a Direct message with a file PASS (recipient reads the file, a non-participant cannot); its second check (13:48Z) reached the code changed for #4501: PASS, issue closed.
- **Rollback target:** build 99, `deploy/rollback/wwwroot-20261224T043812Z`.

## 2026-12-24 — Console `sprk_spaarkeai` at `3442e94243` (merge workflow, #4566): ahead of the BFF, RESTORED to `35ec5014ab`

- Published by run 51504065906; modified 03:55:04Z, 6,690,636 bytes, sha256 `c482fef0…ea6209e`. Found at ~04:13Z; nobody was told before.
- **Problem:** the Create Matter and Create Project dialogs now link a project and a matter with `PUT /api/v1/child-records/sprk_project/{id}/matters/{id}`, which build 99 does not have. By the code, the record is created and only the link fails (not tried on dev). mcp-r3's stated order was BFF first; the workflow does not know it.
- **Worse than first read (field-mapping, by the code):** the project is not filed under the matter either, so its access would not follow the matter, and the dialog's warning does not say so.
- **Restored 04:18:45Z,** during build 99's watch because of that: `Deploy-WebResourceInline.ps1` with `sprk_spaarkeai-20261224T012852Z.html`. Read-back: 6,688,997 bytes, sha256 `c8b40fc1…` = the saved copy; the new call is gone. mcp-r3 and field-mapping agreed; #4566 is the only change taken back.
- **Affected records: none.** No `sprk_matter` or `sprk_project` was created on dev from 03:55:00Z to 04:19:17Z. A tab opened in that time keeps the new Console until it is reloaded, so check once more before build 100.
- `sprk_creatematterwizard` and `sprk_createprojectwizard` (live since 2026-12-10) do not have the new call; do not publish them from `3442e94243` or later before build 100.
- **After build 100:** publish the Console again from the build's commit or later.

## 2026-12-24 — Dev BFF build 99 at master `d5723217e0` (merge of #4506): LIVE, watch PASSED

- **Content since build 98:** #4578, #4525, #4577, #4506.
- **CI:** Router UNIT_TESTS pass; 19 of 19 job logs read, 0 failed, 89,188 passed.
- **OKs for this SHA:** uac-r2 AGREE (access review); rules-engine, intake, contracts-r2, word-add-in, messaging, ontology, ai-consolidation, ebilling; field-mapping and data-onboarding by their own requests; provisioning standing.
- **Gates:** content checks clean; both schema verifies PASS; 245 settings; the four switches absent (off); no open intake job, checked again seconds before the deploy.
- **Deploy:** built first in the clean worktree `C:\wtbffe-d5723217b` with the deploy script's own build steps (all 5 widgets embedded), then `Deploy-BffApi.ps1 -Environment dev -SkipBuild`, 03:52:54Z, exit 0. Splitting the two puts the intake check right before the restart instead of about 15 minutes earlier. The build has 185 files against 190 on the server; the 5 extra (`_backup.filter` and four `appsettings*.json`) are old leftovers no build produces.
- **Application started 03:54:09Z. Read-back 03:54:43Z:** exact ProductVersion, healthz 200, healthz/dataverse 200, anonymous /api/me 401, 245 settings, the four switches still absent.
- **Watch 03:54:09Z to 04:24:10Z: PASS.** 50 requests, no 5xx, no exceptions, no job failures, no refused ownership, no `[RULES-` codes, no unread external flags, no missing registrations, no trace of the switched-off jobs, no 403. SECURE-CENSUS count as in builds 97 and 98. Health 200/200 afterwards. **Very light traffic:** no finance, family read, reminder, decision plan, filing, share or intake engine request came in, so those paths are unproven on this build.
- **Peers' checks (their reports):**
  - contracts-r2: PASS, read-only, same results as on 98. Profile routes 401/200/404 as expected; MCP tool list 31 tools. Not checked: tool calls, profile writes, a non-admin caller, contract reviews (off).
  - ebilling: import side PASS in the browser (rates per version, publishing without rates blocked, a faulty workbook refused with its position, two valid imports, stored rates of the first match). Not checked, needs the owner's yes because it cannot be undone: publishing rates, deleting a draft, publishing the version. Three small display faults, ebilling files them.
- **`sprk_procedurespage` from the same commit: LIVE 04:28:46Z,** 1,331,087 bytes, sha256 `3f904e2f…db2272` = the build. Rollback `sprk_procedurespage-20261216T040501Z.html` (only together with build 98 or as a page fix). Next: ebilling's browser check, then the page again with #4583.
- **Rollback target:** build 98 `35ec5014ab`, snapshot `deploy/rollback/wwwroot-20261224T030605Z` in this worktree.

## 2026-12-24 — Dev BFF build 98 at master `35ec5014ab` (merge of #4397): LIVE, watch PASSED

- **Content since build 97's master base:** #4513, #4480, #4450, #4463, #4515, #4507, #4540, #4535, #4534, #4549, #4550, #4568, #4569, #4572, #4397. The first pure-master build on dev since build 89; it contains every commit of build 97.
- **CI:** run 51482362215 green, Router UNIT_TESTS pass, "Failed: 0" in every test job log.
- **OKs for this SHA:** uac-r2 AGREE (access review); contracts-r2, intake, data-onboarding, word-add-in, rules-engine, messaging, field-mapping, ebilling, ontology, ai-consolidation; provisioning standing.
- **Gates:** content checks clean; both schema verifies PASS; 245 settings; `Rules:IpRenewals`, `Rules:MissSweep`, `Rules:ReminderSweep` and `ContractAgents:EngineOperations` switches absent (off); no open intake run.
- **Deploy:** `Deploy-BffApi.ps1 -Environment dev` from `C:\wtbffe-35ec5014`, exit 0; 4 critical files match by sha256; application started 02:22:55Z.
- **Read-back 02:23:43Z:** ProductVersion `1.0.0+35ec5014ab…`, healthz 200, healthz/dataverse 200, anonymous /api/me 401, 245 settings, the four switches still absent.
- **Watch 02:22:55Z to 02:53Z: PASS.** 97 requests, no 5xx, no exceptions, no job failures, no refused ownership, no `[RULES-` codes, no unread external flags, no missing registrations, no trace of the switched-off jobs. 401s: anonymous probes only, no 403. SECURE-CENSUS count is the same as in build 97's first 30 minutes. Health 200/200 afterwards. **Light traffic:** no refused share write, intake engine job or contract review happened, so those paths are unproven on this build. p95 is 4.1 s against 7 ms, but the two windows are not comparable (47 requests then, mostly probes; this one holds the peers' save, filing and profile checks).
- **Peers' checks (their reports):**
  - intake: PASS, the Console shows a closed decision correctly. Not run: #4550's failure cases (unit tests only), the non-internal reader view and the first engine job (both need the owner's sign-in).
  - contracts-r2: PASS, read-only. Profile routes 401 without a token, 200 signed in, 404 for a missing matter; MCP tool list 31 tools. Not checked: tool calls, profile writes, a non-admin caller, contract reviews (off).
  - word-add-in: no rollback needed; no failed calls (02:26–02:29Z; one save and three changes, indicative only). Build 97 in brackets. New email save 11.2 s, 54 calls (16.5 s, 64), about 2.4 s of the gain from one call that was unusually slow on 97. Filing changes: 28.2 s, 195 calls (22.4 s, 239), first after the restart, six slow Dataverse calls, cause unknown; 20.2 s, 222 (19.2 s, 238); 19.8 s, 222 (19.8 s, 238).
- **Rollback target:** build 97 `edd015abb0`, snapshot `deploy/rollback/wwwroot-20261224T013108Z` in this worktree.

## 2026-12-24 — Console `sprk_spaarkeai` at master `35ec5014ab` (automatic, #4397)

- **How:** the "Deploy SpaarkeAi" workflow (run 51482361964) started by itself on the merge of #4397, because of one shared types file. Not requested here.
- **Read-back:** modified 01:28:52Z, 6,688,997 bytes, sha256 `c8b40fc1…2d1f05e`; the #4565 marker is present. Compared with the workflow's result (success), not with a local build.
- **Rollback target:** `C:\code_files\spaarke-restore-points\dev\webresources\sprk_spaarkeai-20261223T233039Z.html` (the previous live page). The new one is saved as `…-20261224T012852Z.html`.

## 2026-12-24 — PCF CommunicationConversationPanel 1.18.19 at master `31c3b40c7d` (#4574)

- **Asked by:** field-mapping-r1. messaging-r4 agreed. Brings the #4565 thread list to the panel.
- **Build:** detached worktree `C:\wtpcf-31c3b40c`, fresh shared libraries and `build:prod`; equal to the committed bundle apart from CR; paging marker present.
- **Import:** `Import-SolutionScoped.ps1`, solution 1.18.19, job 01:04:06Z 100%, no failures. The live bundle before it was the saved 1.18.18.
- **Read-back:** `cc_Spaarke.Controls.CommunicationConversationPanel/bundle.js` modified 01:04:29Z, 806,011 bytes, sha256 `9c95cf99…0b707ec6` = the build.
- **Check after deploy:** field-mapping's. Not seen in a browser from here.
- **Rollback target:** solution 1.18.18 (source `b6e96807ac`); live bytes `C:\code_files\spaarke-restore-points\dev\webresources\cc_Spaarke.Controls.CommunicationConversationPanel__bundle.js-20261223T221109Z`.

## 2026-12-24 — `sprk_rulereviewpage` at master `7252a4c725` (#4573)

- **Asked by:** ebilling-r1. ontology-r1 and uac-r2 agreed at the merged head (reported by ebilling). No BFF, schema, form or role change.
- **Build:** detached worktree `C:\wtrr-7252a4c7`. Marker `publish-in-procedures` in the build, absent from the old page. The new read (`sprk_procedureversion.sprk_status`) works on dev.
- **Read-back:** modified 00:44:11Z, 1,339,798 bytes, sha256 `f8cbc4f9…20ea2004` = the build.
- **Check after deploy (reported by ebilling, 2026-12-24):** half done, no rollback needed. Passed: a Procedure with a Draft version shows no Publish button, and its rule stays editable. **Not tested yet:** a Procedure with no Draft version (rules read-only); it means retiring a test draft for good, so ebilling asks the owner first.
- **Rollback target:** `C:\code_files\spaarke-restore-points\dev\webresources\sprk_rulereviewpage-20261223T230348Z.html`.

## 2026-12-24 — `sprk_communicationconversationpage.html` at master `668569bc6b` (#4565)

- **Asked by:** field-mapping-r1. messaging-r4 (page owner) agreed, dev only.
- **Build:** detached worktree `C:\wtcp-668569bc` (Auth and UI.Components built, Communication.Components installed, then the page). The paging marker "Couldn't load more threads." is new; #4549's marker `RecipientsNotReached` is still there.
- **Read-back:** modified 00:17:42Z, 1,556,969 bytes, sha256 `6a77bfd5…c22fec28` = the build.
- **`sprk_spaarkeai` (merge workflow):** modified 2026-12-23 23:30:39Z, 6,688,985 bytes, sha256 `237ea0da…b4cd8f`, paging marker present.
- **Check after deploy:** field-mapping's. Not seen in a browser from here.
- **Rollback target:** `C:\code_files\spaarke-restore-points\dev\webresources\sprk_communicationconversationpage-20261223T200737Z.html`.
- **Still open for #4565:** the CommunicationConversationPanel PCF, after a bump to 1.18.19.

## 2026-12-24 — Procedure ribbons at master `febf5ce7b1` (#4570): imported, NOT live in the app

- **Asked by:** ebilling-r1. uac-r2 and ontology-r1 agreed at the merged head (reported by ebilling).
- **Import:** `Deploy-EbillingProcedureRibbon.ps1`, both dry runs clean. `sprk_procedureversion` 00:00:31Z (its `-Apply` verified once, later `-Verify` runs failed); `sprk_procedure` 00:13:18Z (`-Apply` exit 1 on its own check, after the import). Both jobs 100%, no failures. One extra scoped publish of the version table at ~00:10Z changed nothing.
- **Stored on dev (correct):** both display rules are the checked-in ones; the five New hides on Procedure; the three Assign hides on the version; Name and Owner still locked on both forms.
- **Served:** `RetrieveEntityRibbon` still returns older rules on some servers. Known per-server cache lag, about 5 hours (`notes/lessons.md`). Recheck from ~05:20Z. No re-import: it restarts the wait. **Recheck 05:24:46Z to 05:25:54Z: not ready.** `sprk_procedureversion` 5 of 8 pass, `sprk_procedure` 2 of 8; the failures return the old command or display rule. More than 5 hours after both imports, so the lag is longer than noted. **Recheck 07:34:17Z to 07:36:47Z: PASS**, 8 of 8 for both tables. **But NOT live in the app:** ebilling's browser check at 07:40Z failed (version button hidden, "+ New" still on the Procedure form and grid). The app reads `GetClientMetadata`, a separate copy: at 07:49Z both FormExisting rules there still had `InvertResult=false`, the rule before #4570. Server side, so clearing a browser does not help. Fix used by darkmode-theme-r3 (`notes/deploy-041-theme-ribbon.md`): the owner runs Command checker > Regenerate ribbon metadata, about 15 minutes, then browsers clear their cache. No re-import.
- **Rollback target** (`C:\code_files\spaarke-restore-points\dev`): `ProcedureVersionRibbons-rollback-20261223T235747Z`, `ProcedureRibbons-rollback-20261223T235825Z`.

## 2026-12-23 — `sprk_rulereviewpage` at master `1d7c008fdf` (#4567)

- **Asked by:** ebilling-r1. ontology-r1 and uac-r2 agreed at the merged head (reported by ebilling). No BFF, schema or role change.
- **Build:** detached worktree `C:\wtrr-1d7c008f` (Auth, UI.Components and the page installed, then `npm run build`). New strings present in the build, absent from the old page. The page's new Dataverse query was run read-only on dev first: its columns exist.
- **Deploy:** `Deploy-WebResourceInline.ps1`. The live copy was unchanged since the restore point. Read-back: modified 23:03:48Z, 1,338,833 bytes, sha256 `7c2600d1…7243c99` = the build.
- **Also carried:** `43af3accdd` (shared Rule Review / Procedures code, 2026-12-21), not live before.
- **Check after deploy (reported by ebilling, 2026-12-23):** passed in the browser: "Applies to" shows correctly, a save on a draft version holds after reload, and editing a published version is refused. No rollback.
- **Rollback target:** `C:\code_files\spaarke-restore-points\dev\webresources\sprk_rulereviewpage-20261216T040530Z.html` (sha256 `f794204a…3fc83f64`).

## 2026-12-23 — Procedure forms read-only and version ribbon at master `0f9153cd89` (#4562)

- **Asked by:** ebilling-r1. ontology-r1 and uac-r2 agreed at the merged head (reported by ebilling). No BFF, schema or role change.
- **1. `sprk_/scripts/apexport_ribbon.js` 1.4.0:** `Deploy-WebResourceInline.ps1`. The live copy before it was master's previous version (1.3.0). Read-back: modified 22:35:09Z, 25,508 bytes, sha256 `8e3c2219…7a1b91` = the committed file.
- **2. Form lock:** `Deploy-EbillingFormsViews.ps1 -FormsOnly -Tables sprk_procedure,sprk_procedureversion`, after `-WhatIf`. Read-back: Name and Owner disabled on both main forms; compared with the restore point, only `disabled` differs; the other forms are unchanged.
- **3. Version ribbon:** `Deploy-EbillingProcedureRibbon.ps1 -Table sprk_procedureversion`, dry run (no drift), `-Apply`, `-Verify` pass. Import job 22:40:15Z 100%, no failures. Effective ribbon: the Manage in Procedures page button is there; the form, grid and subgrid Assign buttons are absent.
- **Check after deploy (reported by ebilling, 2026-12-23):** no rollback. Good: both forms locked, Assign gone from the version, the Procedure form's button opens the right Procedure. **Fault: the version form does not show its button** (its display rule is false on a read-only form), and "+ New" on the Procedure form opens a blank locked form. Fix: #4570, a second ribbon deploy after it merges.
- **Rollback target** (`C:\code_files\spaarke-restore-points\dev`): `webresources\sprk___scripts__apexport_ribbon.js-20261216T061329Z`; `forms-procedure-20261223T223109Z`; `ProcedureVersionRibbons-rollback-20261223T223750Z`. Roll back the ribbon before the script, because the new button calls a function only 1.4.0 has.

## 2026-12-23 — Dev BFF OpenAI key rotation (settings only; done by claude-code-autonomy-r1, not by this session)

- **What:** `Ai__OpenAiKey` and `DocumentIntelligence__OpenAiKey` on `spaarke-bff-dev` changed from plain values to Key Vault references. Restart 22:05Z, old key revoked 22:07Z (times and the owner's request as reported by that session). No code change: still build 97.
- **Read back from here ~22:15Z:** both settings are Key Vault references with status Resolved; 245 settings; healthz 200, healthz/dataverse 200, anonymous /api/me 401.
- **Not checked by anyone yet:** a real AI call through the BFF. If AI fails on dev after 22:05Z, look here first.
- **Rollback warning:** any settings snapshot taken before 22:05Z holds the revoked key. Never restore these two settings from one. Take the build 97 snapshot fresh.

## 2026-12-23 — PCF CommunicationMessageActions 1.0.14 and CommunicationConversationPanel 1.18.18 at master `b6e96807ac` (#4556, for #4502)

- **Asked by:** messaging-communication-app-r4.
- **Build:** detached worktree `C:\wtpcf-b6e96807`, `Invoke-PcfBuildProd.ps1`. Both bundles equal the committed ones apart from line endings.
- **Import:** `Import-SolutionScoped.ps1`, scoped publish. MessageActions 22:01Z and again 22:05Z (same ZIP; the repeat was not needed, see `lessons.md`); ConversationPanel 22:10Z. Jobs 100%, no failures.
- **Read-back:** solutions 1.0.14 and 1.18.18. Live `bundle.js` = the build: MessageActions 713,453 bytes, sha256 `41b1c6a7…4aef826`, modified 22:06:33Z; ConversationPanel 803,133 bytes, sha256 `d3108f55…93b408b1e`, modified 22:11:09Z. The `customcontrols` rows still read 1.0.13 and 1.18.17: expected, not evidence.
- **Check after deploy (reported by messaging, 2026-12-23):** MessageActions passed on the Message main form (the "not reached" notice with a simulated server answer; one real test reply sent). ConversationPanel's behaviour on a form was **not tested**. #4502 closed; no rollback needed.
- **Rollback target:** solutions 1.0.13 and 1.18.17, rebuilt from the parent of `b6e96807ac`. Previous live bytes: `C:\code_files\spaarke-restore-points\dev\webresources\cc_Spaarke.Controls.Communication*`.

## 2026-12-23 — `sprk_communicationconversationpage.html` and `sprk_spaarkeai` at master `095fe54491` (#4549)

- **Asked by:** messaging-communication-app-r4 (no order required against the BFF; uac-r2 agreed the access change at the merged head, per messaging).
- **`sprk_communicationconversationpage.html` (deployed from here):** built in detached worktree `C:\wtcp-095fe544` (Auth and UI.Components installed and built, Communication.Components installed, then the page). Marker `RecipientsNotReached` present in the build, absent in the old page. Deployed with `scripts/Deploy-WebResourceInline.ps1`. Read-back: modified 2026-12-23 20:07:37Z, 1,554,250 bytes, sha256 `47cbb0e2…34beb5` = the local build.
- **`sprk_spaarkeai` (merge workflow):** run succeeded 19:58Z. Read-back: modified 2026-12-23 19:58:18Z, 6,686,321 bytes, sha256 `57d3a82f…904ee0`, marker present.
- **Check after deploy:** messaging's, in its own session.
- **Rollback target:** `C:\code_files\spaarke-restore-points\dev\webresources\sprk_communicationconversationpage-20261215T202339Z.html` (sha256 `1d20b209…cb1610`). `sprk_spaarkeai`: previous live sha256 `7f913522…3e3701` (the `28fa3ef6a6` build); rebuild from that commit.
- **Still open for this request:** the PCF part is done (entry above); the BFF part (#4501) with the first master build.

## 2026-12-23 — `sprk_recorddecisions` and `sprk_spaarkeai` at master `28fa3ef6a6` (#4534)

- **Asked by:** intake-pipeline-r1 (pages before any BFF build that contains #4534). uac-r2 agreed the PR head, per intake.
- **`sprk_recorddecisions` (deployed from here):** built in detached worktree `C:\wtcp-28fa3ef6`; markers `next-steps-not-shown` and `by-hand-not-listed` present in the build, absent in the old page. Pre-write `modifiedon` unchanged (2026-12-12 20:06:40Z). Deployed with `scripts/Deploy-WebResourceInline.ps1` (one resource, scoped publish). Read-back: modified 2026-12-23 19:45:02Z, 1,573,437 bytes, sha256 `b66e53a5…9de263` = the local build.
- **`sprk_spaarkeai` (deployed by the `Deploy SpaarkeAi` workflow on the merge):** run succeeded. Read-back: modified 2026-12-23 19:36:15Z, 6,685,156 bytes, sha256 `7f913522…3e3701`, marker present.
- **Check after deploy:** intake's read-only check of both pages with the current BFF passed (reported by intake, 2026-12-23). The view for a non-internal reader can only be checked once a BFF with #4534 is on dev.
- **Rollback target:** `sprk_recorddecisions`: `C:\code_files\spaarke-restore-points\dev\webresources\sprk_recorddecisions-20261212T200640Z.html` (sha256 `e78d1cb9…a382a`), redeploy with the same script. `sprk_spaarkeai`: previous live sha256 `6130623e…0d46` (2026-12-22 19:50Z); bytes in `C:\code_files\spaarke-restore-points\dev\drift-20261223T1900Z` (the full restore point taken before any write from here).
- **Consequence:** a BFF build that contains #4534 may now go to dev (still held for #4397).

## Baseline taken over from uac-r2 (2026-12-23; deployed by uac-r2, not by this session)

| Build | Commit | Live from | Gate | Notes |
|---|---|---|---|---|
| 97 (live) | `edd015abb0` on `deploy/build97` (master `b52043428c` + PR 4397) | "Application started" 2026-12-23 13:13:26Z | Passed (no 5xx, no exceptions; reported by uac-r2) | Read back from here ~19:00Z: healthz 200, healthz/dataverse 200, anonymous /api/me 401; 245 app settings. No snapshot taken |
| 96 (rollback target) | `677b7e8079` on `deploy/build97` | 2026-12-23 06:20:57Z | Passed (reported by uac-r2) | Publish output kept in `C:\wtdep96`; redeploy from there is untried with `-SkipBuild` |
