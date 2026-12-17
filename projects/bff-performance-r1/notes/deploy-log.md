# Deploy log — bff-performance-r1 (task 040)

All times UTC, 2026-12-10. Environment: dev (`spaarkedev1`).

| When | What | Source | Result |
|---|---|---|---|
| 02:28:08 | PR #3999 merged to master (owner asked the coordinator to merge) | merge commit `a575733be4` | — |
| 02:28 | Console `sprk_spaarkeai` (includes Legal Workspace, Document Upload wizard source) auto-deployed by `deploy-spaarke-ai.yml` on the merge push | `a575733be4` | success — **ahead of the BFF** (see below) |
| 04:27:03 | Dev BFF candidate 74 started, through the uac-r2 gate on the owner's go | `7fc6201c40` = live `98b63bd83c` + master `a575733be4` | LIVE + GATE PASS (uac-r2): 4 critical files match, package 44.76 MB, 0 5xx, 0 token failures. Rollback `98b63bd83c` |
| ~04:31 | Wizard code pages via `scripts/Deploy-WizardCodePages.ps1` (owner OK: "Yes, deploy all 14") | work branch at `a575733be4` | UPDATE + publish: `sprk_creatematterwizard`, `sprk_createprojectwizard`, `sprk_createeventwizard`, `sprk_createtodowizard`, `sprk_createworkassignmentwizard`, `sprk_summarizefileswizard`, `sprk_documentuploadwizard`, `sprk_createreportcardwizard`. The script also re-uploaded the committed `sprk_wizard_commands`, `sprk_authredirect.html`, `sprk_authbridge.html` (master content, unchanged). Pages without a local build were skipped |
| 04:33:09 | `CommunicationTimelineSolution` 1.0.12 via `Import-SolutionScoped.ps1` | `0c701cdba3` | solution version 1.0.12, import progress 100 |
| 04:33:48 | `CommunicationTimelineRegardingSolution` 1.0.10 via `Import-SolutionScoped.ps1` | `0c701cdba3` | solution version 1.0.10, import progress 100 |
| 10:25:04 | `CommunicationConversationPanelSolution` 1.18.14 (dev had 1.18.11) via `Import-SolutionScoped.ps1`, owner OK "Yes deploy conversation panel", from the work branch before PR #4040 merged | work branch at `48936d1df5` (task 035 + review fix); also carries master's #3096 shared shell/resolvers (PR #3822) and the 12-05 shared-library rebuild, never before on dev for this panel | solution version 1.18.14, import progress 100; scoped publish (2 web resources), no tenant-wide publish |

## Checks on the built bundles

- The eight wizard pages contain no `index-file` call; the Document Upload wizard keeps exactly one, Find Similar's own index request (owner decision, kept).
- Both timeline bundles contain the modal selector and the visibility handling of the idle/modal poll back-off (task 034).

## Not deployed, on purpose

- `CommunicationConversationPanel`, `CommunicationMessageActions`: they bundle none of the changed code (no `CommunicationTimeline`/`useRegardingPoll`), so a rebuild would deploy nothing new.
- Notepad, Record Family, Record Header, Semantic Search, Document Relationship Viewer, external SPA, Office add-ins: they bundle the shared library but none of the changed paths; they pick the changes up on their next normal deploy.

## The Console went first (02:28 → 04:27)

`deploy-spaarke-ai.yml` deploys the Console to dev on every master push that touches its source trees, so the merge put the client side of task 031 (no `index-file` call) on dev two hours before the BFF that enqueues indexing from the attach endpoint. Documents filed through the Console in that window would have had no search entry. A read-only count found **0** `sprk_document` rows created between 02:28Z and 04:27:03Z, so no backfill was needed (uac-r2 informed). Lesson: a PR that changes the Console's client together with a BFF contract the client relies on reaches dev client-first; order the merge after the BFF deploy, or make the client tolerate the old BFF.

## Conversation Panel 1.18.14 — live check on MAT-000125 (2026-12-10 ~10:40 UTC, browser pane, Email & Messages tab)

Reads of `by-regarding` recorded with a PerformanceObserver (seconds since page load). The page clears its resource-timing list, so `getEntriesByType` alone undercounts.

| Check | Expected | Seen | Result |
|---|---|---|---|
| Idle back-off | ~30 s after 3 unchanged reads | 61 → 92 → 123 → 154 (31 s steps) | pass |
| Paused under the panel's own modal | no poll while open | modal opened at 172 (one read: the modal's own load); none 172–214 although the next poll was due at ~185 | pass |
| Immediate read on close | read at close, then 5 s | close at 214 → read 214, then 220 | pass |
| Paused while hidden | no poll while hidden | hidden (simulated: `visibilityState`/`hidden` overridden + `visibilitychange`) 225–267: no reads although 5 s polls were due | pass |
| Immediate read on resume | read when visible | visible at 267 → read 267 | pass |

Before a hard reload the page ran its cached 1.18.11 bundle (fixed 5 s reads). Not checked live: a Dataverse `navigateTo` dialog over the form (task 034's iframe-dialog rule).

**Gotcha (dev, 2026-12-10):** after a successful import the `customcontrols` row keeps its old `version` and `modifiedon` (the panel still reads 1.18.11 from 12-02; the timeline controls 1.0.9 / 1.0.7). It is not evidence of a failed deploy. Verify the deployed code through the `cc_<namespace>.<control>/bundle.js` web resource instead: panel bundle modified 10:25:17 and contains `1.18.14`; both timeline bundles modified 04:33 and contain the modal selector. Then hard-reload the form, because the browser keeps the old bundle cached.

## After the panel deploy

| When | What | Source | Result |
|---|---|---|---|
| 15:07:17 | PR #4040 merged to master on the owner's go ("Yes, merge when green"); all checks green, every test shard first-run pass | merge commit `4ab0c73918` | BFF parts (task 022, 492e7aa2df) wait for a DEV candidate through uac-r2 with the owner's deploy go; client parts already on dev |
| 2026-12-10 (after 15:23Z) | uac-r2 BEFORE: dev BFF candidate 77 `95f9c76302` (= live `e9d1161deb` + master `baff617c56`) deploying with the owner's go; restart in ~30 min; rollback `e9d1161deb`. Carries #4040 + task 022, plus #4069 #4010 #4054 #4074 #4079 #4085 #4087 #4086 | uac-r2 message | Pending LIVE. Expected one-time effect (task 022): a post-send attachment job queued by the old build has no recorded drive item id, so the new build refuses it once with one bell, no retries. No dev BFF tests until LIVE. |
| 2026-12-10 23:38:37Z | uac-r2 LIVE + GATE PASS: dev BFF candidate 77 `95f9c76302` live; runtime .NET 10.0.16 / ASP.NET Core 10.0.16; rollback `e9d1161deb` | uac-r2 message | 0 5xx, 0 exceptions, heartbeats ok. #4040 (incl. task 022) and #4069 live on dev: every BFF and client part of this project is now on dev. |
| 2026-12-12 04:00:15Z | PR #4166 (task 023, sender checked before the attachment download on both email send paths) merged to master on the owner's go ("Yes, merge when green"); 49 checks pass, every Tier 2 test shard "All tests passed on first run"; uac-r2 ACCEPTED | merge commit `8599517c8b` | Waits for a DEV candidate through uac-r2 with the owner's deploy go. Consolidation's #4160 (one index per saved email) goes in candidate 80. |
| 2026-12-12 | uac-r2 BEFORE: dev BFF candidate 80 (master `8599517c8b`, replacing 79 `b2414faad9`) deploying on the owner's go; carries #4166 (task 023) and consolidation's #4160 | uac-r2 message | Pending LIVE; then check: a refused sender answered before any attachment read; one index per saved email ("[ProfileReindex] No re-index after the profile"). |

## Candidate 77 — live send check (2026-12-11, owner sent "New test email" from a service request, three attachments)

Read from App Insights (`6a76b012-…9559`), no records written by the coordinator.

| Check | Seen | Result |
|---|---|---|
| Send | 14:16:28 first try refused `INVALID_SENDER` (the chosen From mailbox is not a send-enabled account; expected), 400 after 6.8 s. 14:16:57 second try 200 in 11.3 s | pass |
| Inline part | thread created inline, three attachment rows, then job `be1e606d` queued (`comm-postsend:<id>`) | pass |
| Job | started at once; .eml (with its 3 attachments) saved and filed as a document; each attachment filed as a new file (the task 022 item check passed on real stored files); "thread skipped, archive archived, enrichment enriched, arrived emitted"; done in 16.7 s, attempt 1/5 | pass |
| Errors and bells | no warning, error or exception for the communication; no failure bell | pass |
| Indexing | the saved .eml was indexed by two jobs (78ee187d, c87accf4), 1.5 s each, the second replaced the first's chunks. Every .eml before this deploy (11-30 to 12-10) was indexed once | note, see below |
| Panel reads | 37 reads 14:11–14:18 while the form was in use (mostly 5–6 s, some 19–33 s idle steps), none after the form closed | consistent; the controlled idle/modal test is the 12-10 table above |

Notes:
- The second indexing enqueue is not from this project's code: neither `492e7aa2df` nor #4069 adds one, and the Communication diff of candidate 77 has no enqueue change. One enqueue is the enrichment step's (since 2026-07); the other carries a different key. Harmless (same chunks, ~1.5 s of background work), reported to the owner rather than chased here.
- The refused first try downloaded all three attachments (6.8 s) before the sender check refused it; the user waits that long for a refusal. Pre-existing order in the send path, reported to the owner.

## Candidate 80 — live send check (2026-12-12, owner sent two test emails with attachments)

uac-r2: candidate 80 (`8599517c8b`) LIVE 17:31:59Z, GATE PASS; restarted twice for field-mapping's DI-045 setting, back to normal settings 21:53:22Z. Read from App Insights (`6a76b012-…9559`, via `az rest` on the query API: this account's CLI has no app-insights extension), no records written by the coordinator.

| Check | Seen | Result |
|---|---|---|
| Send 1 (Spaarke shared mailbox) | 22:39:44 `POST /api/communications/send` 200 in 8.5 s; `SendMode: SharedMailbox`, From `mailbox-central@`; sender checks, then 2 attachments downloaded, sent, 2 attachment rows, `CommunicationPostSend` job queued | pass |
| Send 2 (My mailbox) | 22:41:02 200 in 6.2 s; `SendMode: User` (OBO) as the owner; 1 attachment, 1 row, job queued | pass |
| Task 023 (refused sender answered before any download) | Not exercised: both senders allowed. The From picker offers only allowed senders (the owner's 12-11 refusal was "My mailbox" sent in shared-mailbox mode, which the picker no longer does). Covered by the three task 023 tests that fail on the old order | not observable from the UI |
| #4160: each sent .eml indexed once | Send 1's .eml (`98f916f0`): "[ProfileReindex] No re-index after the profile" + one index job (`06fcaa0f`). Send 2's .eml (`e619111b`): the same + one index job (`fc62fd8c`) | pass |
| Second saved copy of send 1, 4 s later, filed under the matter (likely the received copy; `…223954.eml` `89b1f901` and its two attachments `c675e9fb`, `bbb0f901`; correlation `b975e9fb`) | each indexed, then its profile finished afterwards and queued one re-index ("[ProfileReindex] Queued re-index … after the profile"): 2 runs each | by design: consolidation confirmed (a profile re-indexes only when the first index already finished, so the party names reach the index) |
