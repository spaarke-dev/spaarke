# Slow Office save and Change filing (tasks 165, 166) and "Save again" removal (164)

Owner, 2026-12-22: "yes fix slow save/Change"; "yes remove save again" (emails only; Word's save-as-new stays).

## Measured (dev build 94, App Insights appId 6a76b012-46d9-412f-b4ab-4905658a9559)
| Request | Operation id | Time | Dataverse calls |
|---|---|---|---|
| PATCH /api/communications/{id}/filing (moved, 1 document) | 3abe648fc9b7f9bf1a3bb6a5d8bfcbba | 28.2 s | 264 (214 SDK + 50 Web API) |
| POST /api/office/save (new capture) | 0e96cd71608c45475cbef5c4e6ad7270 | 21.8 s | 129 (107 SDK + 22 Web API) |

The calls run one after another. Over 24 h the fastest 5% of Dataverse calls took 78 ms and the median about 87 ms.

## Measured on build 97 (2026-12-23, owner's go; one test email, three Changes, one document)
Server times. Client times are about 0.4 s more. Build 97 holds task 165 and task 166 step 1, not step 2.

| Request | Operation id | Time | Dataverse calls |
|---|---|---|---|
| POST /api/office/save (new capture) | bb38c95d4a59d2505109f620ca1d37d8 | 16.5 s (was 21.8) | 64 (was 129) |
| PATCH filing, move 1 | a04eafb58994914c97613fc5984b37a5 | 22.4 s (was 28.2) | 239 (was 264) |
| PATCH filing, move 2 | 0ab708f9a33e805a270d1587a8302b7f | 19.2 s | 238 |
| PATCH filing, move 3 | 240e248ce5fe5e992d680718760a0730 | 19.8 s | 238 |
| PATCH filing, confirm after a move | ba2e456de9583c804cf76372fe396689 | 1.4 s | 15 |

- Enrichment left the request as designed. The save includes one GrantAccess call of 3.1 s; its median that day was 0.14 s, so a usual save is about 13.6 s (estimate, one sample).
- The largest part left in the save is the AI classification in the association ladder: 3.0 s, plus 0.45 s to prepare it, run although the user had picked the matter. The rest is about 60 Dataverse calls one after another.
- The two emails differ in size and content, so the save comparison is indicative only.
- Move 1 had one GrantAccess answered 400 (cause unknown: the response body is not logged). The share was carried to the two-minute job and is in place now. Reported to uac-r2.
- Left on dev: the test email (subject "TEST word-add-in timing 2026-12-23"), its document, its thread and one unassigned review item, all on MAT-000122.

## Measured on build 98 (35ec5014ab, 2026-12-24 02:26-02:29Z, owner's go; same script, one test email, three Changes)
Server times. Build 98 adds task 166 step 2 (#4515) and task 167 (#4569).

| Request | Operation id | Time (build 97) | Dataverse calls (build 97) | Mean ms per call (build 97) |
|---|---|---|---|---|
| POST /api/office/save (new capture) | 1e5beb8808a7e4ec616f3e9d0ad27c10 | 11.2 s (16.5) | 54 (64) | 156 (172) |
| PATCH filing, move 1 | cd3ecb92674550cc92ae0a937b24a1fa | 28.2 s (22.4) | 195 (239) | 151 (101) |
| PATCH filing, move 2 | 45d1ff76197c4cafd031a6328c79f82c | 20.2 s (19.2) | 222 (238) | 100 (90) |
| PATCH filing, move 3 | 80ed57f1af83faa61847687d18b38f39 | 19.8 s (19.8) | 222 (238) | 98 (92) |

- **Save: 5.3 s faster.** About 2.4 s of that is one GrantAccess call that was unusually slow on build 97 (3.1 s, now 0.6 s). The other 2.9 s or so fits 167's estimate of 3.4 s. The save made no chat-model call; one embedding call (0.3 s) remains.
- **Change: not faster.** Step 2 removed 16 calls on moves 2 and 3, but each call took about 7-10 ms longer, which cancelled the gain. Move 1 had six calls of 0.6 to 1.7 s; why they were slow, and why it made only 195 calls, is not known. It was the first Change measured after the restart.
- The AI labels were already on the email at the first read, 0.3 s after the save answered. The email stayed Resolved on the picked matter, and its document followed each move. No failed call in any of the requests.
- One save and three Changes only; treat as indicative.
- Left on dev, all on MAT-000122: the email "TEST word-add-in timing build 98" (communication 24f3ec6b-41ff-f111-a2cf-002248359bb2), its document 2ff3ec6b-41ff-f111-a2cf-002248359bb2, and one review event.

## Causes
1. **Distance (both).** The BFF runs in West US 2. Dataverse resolves to `bn1--namcrmlivesg711`, which reads as a Virginia datacentre (inferred from the name, not confirmed). The 78 ms floor fits that. OpenAI and Service Bus are in East US; Search, Redis and Document Intelligence are in West US 2. Moving the BFF is an owner/infrastructure decision, not part of 165 or 166.
2. **Save waits for enrichment.** `EmailUploadCaptureService` awaits `EnrichAsync` before the file is stored: 14:53:27.6 to 14:53:38.0 = **10.4 s of 21.8 s** (two of the three gpt-4o-mini calls, proposals, task, notifications). The rest: association ladder 4.1 s (needed: it decides C's status, which decides the filing), C + thread 3.5 s, store and record 3.2 s.
3. **Change repeats reads.** By log count: `businessunit` 21 times and `team` 22 times for a few distinct rows, `sprk_matter` 25+, `sprk_communication` 34. `RecordOwnerLookupCache` exists for this but the filing route does not use it. The child tables (about 14) are probed one by one, for the document and again for C.

## Task 166: uac-r2's agreement and conditions (2026-12-22)
uac-r2 agreed to (1) the request cache on the filing route and (2) parallel child-table probes. This project builds; uac-r2 reviews with two passes.

**1. Cache**
- `RecordOwnerLookupCache.ForRequest` only, passed explicitly. Never `new RecordOwnerLookupCache()` on this route.
- The reconciler `Pass` keeps its own cache; never hand it the request's.
- Audit every step the cache reaches: none may write a team, a business unit or a user's business unit. Show it in the PR, and update the guard list and the cache's doc comment with the reason.
- Every new parameter defaults to null = read as before. Other re-file writers and the jobs are unchanged.
- Tests: a refusal, "not found" and a fault are read again. A re-file into, out of and between Secure records gives the same owner, shares and order of writes with and without the cache.

**2. Parallel probes** (`ExternalTeamShareSynchronizer.DescendantsAsync`)
- Within one level only, at most 4 at a time; finish the level before the next.
- Tasks return rows only; merge on one thread in `LineageTables` order, so `seen`, `found`, the row cap and the truncated flag are exactly as today.
- Any fault still faults the whole walk (the caller answers Incomplete). Started reads settle before the rethrow (`CallerWriteAuthorization.WhenAllSettledAsync`, `RecordFamilyReader`).
- Opt-in for this route; the two-minute job keeps its serial walk.

**3. Matter and communication reads** are all deliberate in 166. Never reuse a row's owner, version, parents, secure or restricted flags, or shares across a step. List candidate repeats by file:line for uac-r2 to rule on.

**4. Expected gain is modest** (uac-r2's estimate): about 3-4 s from 1 and about 2 s from 2, so a Change still takes over 20 s. Next, design first: the call-site inventory of all 264 calls, and one family walk instead of two (`SyncFamiliesAsync` takes several starting rows) if nothing between the two relies on the first and a failure in between still leaves the job to finish it.

Measure before and after on the same kind of Change, by call count and time.

## Task 166 step 2 (agreed by uac-r2 2026-12-22, separate PR after step 1)
One family walk instead of two where that is safe, plus three approved groups of repeats. The call inventory and uac-r2's binding rulings are in the local file `word-add-in-166-call-inventory.md` in this session group's shared notes folder (kept out of the public repo). Read both before building.

Expected after steps 1 and 2: a Change of about 18-20 s. Going lower needs finishing part of the work after the response (owner decision plus uac-r2) or shorter distance to Dataverse.

## Task 166 step 2: known limits after a fault (agreed with uac-r2, 2026-12-23)

- **A prerequisite team cannot be read** (the Secure Record owner team or the External Collaborators unit or team): nothing can be decided, so nothing is retried in the request. The two-minute share job finishes the email's step too, a removal included. This is how it was before step 2.
- **Documents that fault:** after a shared walk with a fault, each waiting document is walked on its own until the second one faults. The share job takes the rest. On the document itself only a grant can wait. On a row filed under it in a table the re-stamp does not read (a file version, for one) a removal can wait; a warning names the document.
- **Without a fault the shared walk leaves no removal waiting.** When it stops at its cap of 100 rows, it is followed by one walk of the email and one of each document. A withheld revoke or a refused re-own is no fault (`ExternalTeamShareResult.Faults`).
- **The email** comes first, and its own fault does not count toward that bound.
