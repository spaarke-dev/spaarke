# Current state — release-coordinator

> **Last Updated**: 2026-12-30 20:05Z. State, not history: rewrite at every checkpoint.
> Conditions for gates and later deploys: `notes/conditions.md`. Deployed work: `notes/deploy-log.md`. How-to: `notes/lessons.md`. Standing rules: `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Active** | **Build 117 goes to dev at 21:03Z 2026-12-30** (background `go117.ps1`: server, read-back, Console `ecece69571ee`, `sprk_recorddecisions` `4c063f6f5027`, `sprk_invoicereviewpage` `4597199b0e6e`). All gates passed 20:55Z (tests green, 0 "Failed!", 247 names, counts 0, queues 0 active). If this still says so after 21:12Z: read healthz, the live ProductVersion and the three hashes first; never run it twice blindly. Snapshot of 116: `C:/wtbffe-1e85f4a259/deploy/rollback/wwwroot-20261230T201338Z`. IP waits with `-Apply` until the end of the watch |
| **Next, in this order** | 1. (done 20:05Z: IP, uac-r2 and ontology told that the watch ended.) 2. IP's 038b on dev: dry runs done or running (#5018 open); then uac-r2's and provisioning's review, the owner's go in IP's session, `-Apply` by IP (it tells me before). 3. IP's test on 116: NO restart while it runs; IP writes before its first right (log it, tell uac-r2 and rules-engine: closes 111) and at the end. 4. uac-r2's two IP locks (IpRightBaseDates, IpRightTypeAndParent; about an hour, NO deploy; once set, `-Revert` before any build without #4888). 5. Build 117, earlier only if IP is not ready |
| **Build 117** | FIXED: `1e85f4a259104b1c35aee0ea4e3ee0cf6f7b41fe` (20:11Z). Contents: ebilling #5006, ontology #5016, ebilling #5017, mcp-r2 #5015, ai-consolidation #5020. Surfaces: server, then Console `ecece69571ee` (CI run 52828192023, source `b6a9bf0e04`, file `ai117/spaarkeai.html`), `sprk_recorddecisions`, `sprk_invoicereviewpage` (takes sign-in library 2.2.0, dev only). GATES: full tests run 52830929796; package, pages and the snapshot of 116 in the background (task `beo1fhvl9`, worktree `C:/wtbffe-1e85f4a259`, `build117.ps1`); AGREE of uac-r2, rules-engine, IP, ebilling, all on condition that the full tests are green (uac-r2: not while IP's `-Apply` or test runs; server first on the way back; nothing to count; ask it first unless dev is down; a series of 503 `ontology.decision.access_not_checked` goes to it; ontology: one decision goes through in Console and page; mcp-r2: the next ordinary test e-mail says filed; ebilling looks at Invoice Review and an invoice card itself; my watch counts new errors of the ebilling routes and 503 with `ebilling.blocked.check_unavailable`); then `go117.ps1` (ready, copy in coordinator-scripts), live checks (names, counts, queues). Planned 21:15Z or later. If IP starts its `-Apply` first, 117 waits. Looks after LIVE: ai-consolidation (earlier file in its test chat), mcp-r2 (card opens; tool list, portfolio, matter finance answer), ebilling, ontology, code-reuse (sign-in on Invoice Review). Way back: 116 with Console `9b2eb65ef488`, pages `93bb96a466dc` and `5df855e50244` (saved 20:12Z), ask uac-r2 first. Out: #5021 (until RQST-0035 is done), #5019, #5022 |
| **Queue for 118** | mcp-r3 #5025 `fe9f303b24e436e948ca58dfb8295499fbbf5bf4` (server only, limit on large Copilot requests, #4242; not urgent; look by mcp-r3: one small create, logs; tell it build and commit). To come: ai-consolidation #5021 (after RQST-0035 is done), ebilling #5022, IP #5019 |
| **ebilling #3859, dates to Date Only (dev)** | Dry run from `C:/wtbffe-0e568ee74c` 19:47Z: exit 0, 19 invoice values (18 at 00:00Z, one 05:00Z form entry), 180 billing events, all clear, no warning. Values and output in `C:/code_files/spaarke-restore-points/dev/dates-3859`. ebilling agrees (19:58Z): no corrections file; if the repeated dry run differs from 1 form entry and all others at 00:00Z, send it to ebilling first. Right before `-Apply` ask data-onboarding (its import batch column on `sprk_invoice`, 2026-12-25: published?) and anyone else working on that table. Send ebilling the `-Apply` and `-Verify` output. `-Apply` (ONE WAY) only after: Console with #5017 live, the owner's "Yes, change both" read by me in ebilling's session, a fresh dry run, no solution import running. Then `-Verify`. Steps: `docs/data-model/sprk_invoice-date-columns.md` 3.1; rules in `conditions.md` |
| **Way back from 116** | Ask uac-r2 first. Server 115 `0a3b89d1bf` (snapshot `C:/wtbffe-e81be54b7c/deploy/rollback/wwwroot-20261230T183624Z`) with the Console file of hash `1ae3030f93c1` (source `6d2c0372f2`) and the page file `b66e53a5b1ae` (restore points); count open FAMILY change requests first (0 = fine). Below 115: 114 `cd08965c20` (snapshot `C:/wtbffe-0a3b89d1bf/deploy/rollback/wwwroot-20261230T162753Z`) with Console `18556e093d33`; 113 `2e60f20634` with Console `79d4084b32`; 112 server alone after that. Compose text saved as documents first. 111 only until IP's first right (section below) |
| **Not to do** | Nothing at ACME, no cut commit yet. No control plane deploy before 038b is on master. No build with #4841 to an environment without its nine columns. #5000's dev writes (two prompts, firm profile) need the owner's go in specialist-legal-agents' session; it asks me before its ten contract reviews: no restart during them. When the ACME commit is named: tell ebilling (it opens the package PR then) |
| **Background** | Two-hourly session check `8f2ae8da` (`17 */2 * * *`, session-only: look at CronList after a restart). The PC is loaded: a BFF package takes 40 to 60 minutes. Scripts in `C:/Users/ralph/AppData/Local/Temp/claude/s/842711544126/scratchpad`, copies in `C:/code_files/spaarke-restore-points/coordinator-scripts`: `buildNNN.ps1`, `goNNN.ps1`, `alerts_on.sh`, `saveweb.py save|show`, `extra109.sh`, `q.py`, `hum4.py` (survey; since-time inside), `names116.txt` (247 names) |
| **Uncommitted** | None |

## Way back to 111 (only until IP's first right)

Snapshot `C:/wtbffe-5c23b8f816/deploy/rollback/wwwroot-20261230T043056Z`, together with the Console `58a80c01f2` (`6d01420a3c3d`), IP's three pages, EventDetailSidePane and SmartTodo from the restore points; `bff_auth.js` only for a sign-in fault. First: uac-r2's agreement (dev down: at once, tell it after), rules-engine's and IP's counts still 0, queues empty, Compose text saved and Console tabs closed, IP locks reverted if set. Nobody deletes test chats on 111. Going up again is a new question to uac-r2.

## Other queue

- The status tool for a person without Read (intake asks uac-r2 which test user; the owner signs in).
- Docketing: the look with real notices and suggestions before `Rules:DocketCandidates:Enabled` anywhere (deploy log).
- One Outlook save with an attachment (a save was seen 17:27Z on 114; content not read).
- Keep `C:/wtbffe-a8c6a2a492` (111, snapshot of 110) and `C:/wtbffe-314d0cb403` (snapshot of 109). `C:/wtbffe-edbca08cb3` (snapshot of 108) can go now with the safe script.

## IP buttons on dev

Imported 00:38Z, stored definitions right; NOT live in the app. The server's app feed is one import behind (read ~10:05Z). Only the owner can fix it now: Regenerate ribbon metadata (Command checker, a real browser, about 15 minutes, then clear the browser cache); it also brings #4570. The owner answered "later" on 2026-12-24: told again 2026-12-28 as information, do not press. Otherwise it may catch up by itself. IP told. No re-import.

## ACME

- Owner 2026-12-28: "One update" (03:23Z, provisioning's session): a new release from the latest master plus the matching API. Any time of day suits. NOT a go for the release, the rehearsal copy, the backup or anything at ACME: each is its own question. Start nothing there.
- Window: `6dfc10772c`, then the final build, both rehearsed, with the step back (uac-r2 and rules-engine agree).
- **Agreed with provisioning 14:20Z:** one cut commit with its own dev server build and checks . From naming it until provisioning's PUBLISH RUN HAS STARTED (it packs master's tip; corrected ~16:00Z) I ask every session to hold merges that touch SpaarkeMaster, the pages or the API; provisioning lists what landed since, before the release PR merges and before the publish. The release PR rebuilds all pages and changed controls inside the hold: warn provisioning shortly before naming, and name it when few sessions have something to merge. If IP's PCT work is in the cut, its job type must exist at ACME too.
- Still needed before the cut is named: IP's checks on build 112 passed; code-reuse's dev checks of library 2.2.0 passed (the owner's six steps are open) and the owner's go for it; the cut contains #4928 `38c840e049`; (the real inbound email PASSED on build 114, 17:30Z, provisioning) the owner's look at Invoice Review, Procedures and Financials. SpaarkeMaster hold lifted for a release built from `063d8d31ee` or later. No H2a run for ACME with #4920 before the owner's yes. #4799: a Matter form field points to a missing column (provisioning looks at it).
- **IP's branch #4888 is on master**, so it is in the cut: name the cut only after a dev build with #4888 has run and its dev checks passed, in the order of its `notes/release-order.md` (provisioning).
- On dev from the cut commit first: a real inbound email (#4703, #4715, #4721), the portal lists (#4210), a slow sign-in (#4088). provisioning says when its items are on master; then I name the commit and announce the cut.
- #4196 passed on build 106 (uac-r2, 2026-12-28; no scheduled run seen, all seven notification playbooks on dev are inactive). After the ACME update: if notification playbooks are active there, look at the first scheduled run (child runs Succeeded, no warning 46102 for every playbook).
- Real ACME `https://spaarke-acme.crm.dynamics.com`, id starts `db2ccd38`, still 1.4.0.1.

## Live on dev

| Surface | Commit / version | Rollback |
|---|---|---|
| BFF | Build 116 `e81be54b7c3fcda87c69d4133defa3c693c4bff1`, since 2026-12-30 19:28:12Z, 247 settings (`SystemAlerts__Enabled` true, dev only) | 115 with its Console and page (deploy log) |
| Four wizard pages (create matter, project, work assignment; summarize files) | `4b9813e656`, 2026-12-28 11:40:42Z | Restore points `-20261210T04320xZ.html` |
| External portal | `external-spa-dev-c6fecc13f0`, 2026-12-30 05:47:16Z | Tag `external-spa-dev-cc4de21355` |
| Console | file hash `9b2eb65ef488`, source `a1854a0937`, 2026-12-30 19:31:00Z | file hash `1ae3030f93c1` (source `6d2c0372f2`), together with server 115 |
| IP's three pages, `bff_auth.js`, EventDetailSidePane, SmartTodo | `5c23b8f816`, 2026-12-30 05:10Z to 05:15Z (hashes in the deploy log) | Restore points of 04:31Z, together with server 111 |
| Ten pages | `edbca08cb3`, 2026-12-29 02:54Z (hashes in the deploy log) | `C:/code_files/spaarke-restore-points/dev/webresources`, files of before 02:53Z |
| `sprk_procedurespage` | `421a7378f5`, 2026-12-25 16:12:22Z, sha `1a5f8b62…` | `sprk_procedurespage-20261224T141433Z.html` |
| `sprk_invoicereviewpage` | `421a7378f5`, 2026-12-25 16:12:34Z, sha `5df855e5…` | `sprk_invoicereviewpage-20261211T055711Z.html` |
| Control plane (API and Worker) | `2b99622153`, 2026-12-26 16:54Z | Only while no run has started with it (H7b version 19): swap the API slots back (staging holds `8e32dd6d35`), redeploy the Worker at `8e32dd6d35`. After a run, fix forward |
| `sprk_communicationconversationpage.html` | `e25dd1a715`, 2026-12-26 03:35:37Z, sha `f23f5785…` | `sprk_communicationconversationpage-20261224T185516Z.html` |
| `sprk_fieldmapping_push` | `e25dd1a715`, 2026-12-26 03:35:15Z | `sprk_fieldmapping_push-20261207T025301Z.js` |
| Office add-ins | `e25dd1a715`, 2026-12-26 02:51Z | The same workflow with `95ed14b0dc` |
| `sprk_recorddecisions` | `e81be54b7c`, 2026-12-30 19:31:16Z, `93bb96a466dc` | `b66e53a5b1ae`, restore points |
| Other web resources | No single commit; full read-back of 301 on 2026-12-23 ~19:00Z | Restore points, `drift-20261223T1900Z` |
| PCF | 24 controls, own versions; newest from `e25dd1a715` (2026-12-26): CommunicationActions 1.3.36, CommunicationConversationPanel 1.18.21, CommunicationMessageActions 1.0.15, SemanticSearchControl 1.1.103; CommunicationTimeline 1.0.17 from `aee6f64718`; FormWizardHost 1.0.2 from `4b9813e656` (2026-12-28 11:52Z) | Previous solution version; live files `pcf\*-build102-round` |

## Open for the owner (survey of the sessions, 2026-12-30 19:55Z; next check compares with it)

The owner answers in the session that asked. Test data on dev: allowed inside the limits of root `CLAUDE.md` section 6. Security details stay in the session that asked: this file is public.

**Asked and waiting, newest first**

1. word-add-in `local_d857e298-8a0c-4815-ae17-ca7e087eafa3`: NEW: fix #4857, attachments stored but never finished (recommend yes). Its live check of the first fix passed (uac-r2 accepted). Older there: the signed-in, read-only count of stored attachment copies (yes); delete its leftover folder `C:\wt172d` (yes if it holds nothing unsaved). Do not nudge.
2. specialist-legal-agents `local_4b9e6f54-af11-4f41-854e-60f66968649b`: NEW: write two prompt rows and a new firm profile version to dev, then rerun ten test reviews (recommend yes; it asks me right before it starts, no restart during the round). "Helios" files: answered.
3. admin monitoring `local_734d80f5-4971-40eb-881a-328cd02b2d29`: NEW: fix two faults of the alert form by a PR (recommend yes; the form update on dev is a separate yes). Next there: name the administrator group, give people the role.
4. IP team and role on dev (038b, #5018): NEW, asked in uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a` and IP `local_81160a7a-39e8-4363-82bb-3c1491cfb17d` (recommend yes; dev only; after the first ordinary IP right the team has to stay). IP waits for this answer AND the end of the watch of 116.
5. spa-r4 `local_4f22de38-eff7-4c25-942f-5c42fcb0ec97`: read-only look on dev for messages stored with a filing reference (yes); narrower Event and Description columns in the portal (yes).
6. provisioning `local_c07833dc-a83d-4b31-af51-ec9ad3fd594f`, for the ACME cut: the look at Invoice Review, Procedures and Financials on dev. Also there: is the matter suggested for the test e-mail the right one? Optional: the name of an ordinary ACME user for the save test. Later: the control plane deploy with #4945.
7. code-reuse `local_3dd16224-8038-4d8d-a0bc-81c2570fc793`: six sign-in steps in an incognito window (needed before library 2.2.0 goes anywhere else, ACME included), then the go for 2.2.0. The sign-in screen for the older pages: answered ("Add the screen"), being built.
8. system-monitor `local_c77256be-5437-4c17-a693-ba947ce9cd45`: NEW: ask two sessions to stop their newest local test runs and repeat them later, to free memory (recommend let them run). ontology `local_b4304758-3423-4111-9df5-9f6286f31743`: NEW: delete the leftover folder `C:\code_files\wt5004` (recommend yes, all merged).
9. field-mapping `local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b`: #4343, leave copied fields empty when a new record does not get its access from the Restricted record they come from, with a message (recommend yes).
10. rre-414 `local_40bb426b-9bac-41c2-a50a-b7093d6ec210`: where a larger set of test notices comes from (its proposal: B for the documents, A for the emails, D from first use; `projects/spaarke-rules-engine-r1/notes/task-509-interpreter-calibration.md` in #4707); a second paid measurement (#4774); the interpreter's Action row on dev.
11. intake `local_2df7a54d-6642-484c-b142-188761c4df4e`: NEW: approve RQST-0035 (synthetic NDA on build 116; closes look (a) of 116). Also a one-time sign-in as Test User 1. The reconciliation page look is done. RQST-0032 and RQST-0033 stay undecided.
12. quality triage `local_66265b0f-2d0e-43be-8529-dc63cfd08a91`: move the daily run until after the nightly checks (recommend yes).
13. mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`: add the ticked proposals to #4624 (recommend yes).
14. accelerator-claude-r2 `local_a9fa34df-9cec-42c2-879e-e8a1ab01c174`: run L1 in Claude. accelerator-r1 `local_733112e7-19ce-4e32-bf88-fa257400f6a8`: install the rebuilt RC1 zips.
15. Here: two small add-in checks (`.md` file; remove a file during upload). Optional: the two redirect URIs on the BFF's app registration. Worktree `C:\code_files\spaarke-wt-qa-4046` holds an uncommitted edit to `host-budget.json`: keep or drop; nobody touches it.

**Put off by the owner (do not ask):** Regenerate ribbon metadata ("later"); ai-consolidation's two-person check (#4901, "Later", 17:20Z; must pass on dev before ACME's users get the version).

**Expected later:** ci-self-hosting `local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`: runs the approved test alert on ACME on 2026-12-31 after 12:05 PM Eastern; app and session must be open. uac-r2: data-onboarding's three batch columns. rules-engine: gitleaks (a yes there, install not seen).

**Answered 18:01Z:** alerts on for dev; messaging's second PR public (being tested); rre-408b's sentence; spa-r4's test e-mail (done). Working: IP, rules-engine, rre-408b, messaging, ebilling, mcp-r3 (PR to come). Waiting for tests, memory or IP: ai-consolidation, code-reuse, rre-414.

**Messages sent this check (19:56Z):** mcp-r2 (#5015 green; merged since), data-onboarding (#5007 green, look at its own runs). If either stops for the same reason again: owner's list.

## Pull request

None open for this branch; its commits are notes only and need a PR at a natural point.
