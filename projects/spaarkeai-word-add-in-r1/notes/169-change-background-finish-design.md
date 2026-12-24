# Task 169: finish part of a Change in the background (design only)

Owner, 2026-12-24: "Yes design it". Nothing is built. A build needs the owner's go.
**uac-r2 ruled on 2026-12-24: option C first, B is out, A only with the added conditions below.** That is a ruling on the design, not agreement to code.
Code read at master `3d6231a1c1`. "Change" is `PATCH /api/communications/{id}/filing`.

## Result

**Background work alone saves less than hoped: about 4 s of about 20 s, and only for some Changes.** The two largest steps after the write also take access away, so they must finish before the user is told "done". Distance to Dataverse is the larger cause. Update 2026-12-24: only dev has that distance. Recommendation: do not build option A now; time a real Change on Acme first.

| Option | What it does | Expected Change (estimate) | Access effect |
|---|---|---|---|
| Today (build 98) | everything before the answer | 19.8-28.2 s measured | - |
| **A. Background, strict** | only steps that can no longer take access away | about 16 s when it applies; otherwise as today | none |
| **B. Background, wide** | also the re-stamp and the walk over what is filed under the email | about 9-10 s | for some seconds after "done", a person who lost access to the email may still reach items filed under it |
| **C. Server near Dataverse** | same work, shorter trips | about 12 s at Acme's distance (estimate, not measured) | none |

A and C can be combined. The estimates use one Change timed step by step on build 94 (28.2 s, 264 calls) and about 200 calls since build 98.

## Why the big steps cannot simply move

uac-r2's line (2026-12-22): filing, owners, Access Permission and every removal stay before the answer.

| Step after the write | Time (build 94) | Can it take access away? | Option A |
|---|---|---|---|
| Re-stamp what is filed under the email | 3.0 s | Yes. Access rules read the stamp; a stale one still points at the old record | stays |
| Access Permission; was it secure | 0.5 s | Yes | stays |
| Thread follows the email, then read grants | 2.3 s | Yes, when the thread changes owner team. Otherwise it only re-files the thread and grants | moves when the owner team is the same |
| The email's own shares | 0.6 s | Yes | stays |
| Walk over the email and what is filed under it | 5.3 s: listing 2.3, preparation 0.8, decisions and shares 2.2 | Yes, if a row has a share or a user owner. Otherwise it can only grant | listing and one read of shares and owners stay; the rest moves when no row has either |
| Restricted check, Direct participants, gate records | 0.7 s | Yes | stays |
| Signal | 0.1 s | No | moves |

The work on the email's document (9.4 s on build 94) is owner, Access Permission, stamp and shares. It stays.

## Option A

**When it applies.** All of these, read in the request. Any doubt or fault means everything runs inline, exactly as today:
1. The email was not in a Secure record before and is not now, and the re-file carries no Secure exit permission.
2. The email's owner team is the same before and after, and its thread (if any) already belongs to that team.
3. No row in the family has a direct share for anyone, and none is owned by a user. The listing finished: no fault, not stopped at its 100-row cap. The email itself counts as a row, and a row missing from the answer counts as shared (uac-r2).
4. The email has a thread, and it is still filed after the change (uac-r2). Without a thread, the join can file it under another record; unfiling takes it out of the old record's thread.
5. The thread it will end in is known before the answer and reads explicitly Open (uac-r2). The thread step can move an email into a thread that is not Open, which narrows who may read it. My first version missed this.

Emails on records shared with outside users will usually fail condition 3 and gain nothing.

**In the request.** Everything up to the write as today, then every step marked "stays". Then queue one job and answer. If the queue does not accept the job, run the remaining steps inline. The answer's status and body do not change (204, 200 with `documentsLeftBehind`, 409 `refile_unfinished`).

**The job.** `IJobHandler`, type `CommunicationRefileCompletion`, on the existing job queue (ADR-004, ADR-052).
- Payload: the communication id and the ids of the matter it left, for the signal. No names, no subject, no user rights.
- It calls the existing `SecureChildReconciler.AfterRefileAsync` for the email, then `RefileCompletionStep.SignalAsync`. One implementation, same order: thread, own shares, walk, Restricted check, gate records.
- It runs the whole step, not only the thread part: the Restricted check, Direct participants and gate records must see where the email ends and run after the new grants (uac-r2).
- It writes neither the association status nor any regarding column of the email. To be shown by the build (uac-r2).
- A refusal or fault is never reported as done. A dead-lettered job raises an error log and the normal job alert, because nothing else repairs the thread (uac-r2).
- It sits behind a switch that is off by default. Switching it on is a separate step with the owner's go (uac-r2).
- It acts for nobody (`secureExitCaller: null`). If the email has become Secure meanwhile, the thread step refuses to move it out, so it fails closed.
- It reads the current state, never the state at the time of the request. Two quick Changes give two jobs; the later one finds nothing left to do. The idempotency key is the communication id plus the request id, so a redelivery is recognised but a second Change is not dropped.

**If something fails.**

| Failure | Result |
|---|---|
| Server stops after the write, before queueing | As today. The two-minute share job gives the shares; the five-minute stamp job repairs stamps; the thread stays behind |
| Job fails | Retried by the queue, then dead-lettered with an error log. This is better than today for the thread, which is tried once |
| Job dead-letters | Shares are repaired by the share job. The thread is not: its sweep is registered disabled, and writes nothing until it is switched to apply |
| Queue is slow | The email is filed; it appears on the new record's Messages panel later |

**What the user sees.** "Done" sooner. The email shows on the record at once; the Messages panel can lag until the job runs, normally seconds (not measured). Until then the email still shows under the old record's panel, only to people who may read the email, and people who get access only through the new record's members wait. uac-r2 accepts both as known limits. No new message in the pane. The pane confirms the email right after a Change, so that request can overlap the job; this needs a test.

**Component justification (CLAUDE.md §11).** Existing: `CoreAncestorRestampJobHandler` is the same shape for one step; the share job repairs shares only. Extension: neither can run the thread step or the signal. Cost of doing nothing: a Change keeps the user waiting about 4 s longer for work that cannot affect who loses access. Placement: BFF, beside `RefileCompletionStep`; no package, endpoint or schedule.

**Tests a build needs.**
- For a move into, out of and between Secure records, across owner teams, with a shared row, with a user-owned row, and with each check faulting: no job, and the same writes in the same order as today.
- One test per condition 1 to 5: when it alone fails, everything runs inline.
- For a move that qualifies: every write that takes access away happens before the answer; after the job, the end state equals today's.
- Queue refuses: inline. Job run twice, a second Change before the first job runs, and a confirm before, during and after the job: same owners, shares, thread and document filing as the all-inline route.
- The email becomes Secure before the job runs: nothing is granted or moved out.
- `RefileWriterAfterRefileGuardTests` must name the job as a caller.
- Review: two Opus passes on the finished head, then uac-r2's read.

## Option B

Same job, but the re-stamp and the whole walk also move for ordinary moves. A person who lost the email would keep items filed under it (events, reviews, files) until the job ends: normally seconds, up to the two- and five-minute repair jobs if it fails. Edits made directly in the model-driven app already depend on those repair jobs, so the window is not new, but here the product would have said "done". This crosses uac-r2's line. **Not recommended.**

## Option C

**Looked up on 2026-12-24 (owner: "Look it up"; read-only).** Dev is the only environment whose server is far from its Dataverse:

| Environment | Dataverse | Server | Time per Dataverse call (median, last 7 days) |
|---|---|---|---|
| Dev | East US | West US 2 | 86 ms (fastest tenth: 80 ms) |
| Acme | West US | West US 2 | 47 ms (fastest tenth: 40 ms) |
| Spaarke Model 1 Prod | West US | its server is stopped | no data |

- So the times measured on dev overstate what a customer would see. The two environments run a different mix of calls, so this compares distance only roughly.
- About 200 calls one after another make up most of a Change. About 39 ms less for each is about 8 s, so about 12 s instead of about 20 at Acme's distance. This replaces the earlier 7 s, which assumed about 10 ms per call. No save or Change has succeeded on Acme in the last 30 days, so there is no real time to compare.
- Customers get `westus2` by default (`infrastructure/bicep/customer.bicep`). Power Platform chose West US for both customer-type environments, but dev got East US, so a new environment can land there too. The search found no step in setup that compares the two; the deployment guide only says to match them.
- Moving the dev server or changing setup is an infrastructure decision with its own cost and downtime (Release coordinator, provisioning project).

## Questions

**uac-r2 (answered 2026-12-24):** (1) one removal was missed; conditions 4 and 5 cover it. (2) Yes, the job may act for nobody. (3) Not called safe yet; the build must show it with the tests above. (4) B is out.

**Owner:** the region is settled: only dev is far away. Recommended: do not build A now. The owner approved timing one save and one Change on Acme on 2026-12-24. Not run yet: Acme's last server swap was 2026-12-17 18:40Z, before the speed fixes (#4462, #4488, #4515, #4569) were merged, so its times would not show the current code. Time it after Acme's next update, then decide about A.

## Limits of this design

Read from code and one timed Change; nothing was run. The timings come from one email with one document on dev. How often real emails meet all five conditions is not known.
