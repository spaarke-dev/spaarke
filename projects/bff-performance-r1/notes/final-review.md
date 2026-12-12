# Final review — bff-performance-r1 (task 090 step 1)

> Cross-task code-review and adr-check of the project's code, run at wrap-up. Each task already had one adversarial pass and fix
> rounds (`notes/task-*-notes.md`); this pass looks for what only shows across tasks: interactions, ADR drift, leftover TODOs or
> debug code, stale comments, and anything a later task broke in an earlier one. Date: 2026-12-10, branch `work/bff-performance-r1`.

## Scope reviewed

- Merged: PR #3999 (merge `a575733be4`), 85 source files plus tests; `git diff a575733be4^1 a575733be4`.
- Unmerged on the branch since: tasks 022 and 035, the 040/041 deploy and measurement commits, `492e7aa2df` (permanent refusals).
  `git log --no-merges origin/master..HEAD`.
- Production files read in full or by diff: `CommunicationPostSendJobHandler.cs`, the send/defer/fallback blocks of
  `CommunicationService.cs`, `RagIndexingJobHandler.cs` (bell and first-index rule), `DataverseDocumentsEndpoints.cs` (attach
  enqueue), `ChatToolMetadataReads.cs` and the seven chat handlers, `CallerMetadataReadMemo.cs`, `NotificationService.cs` and
  `NotificationKind.cs`, `TelemetryModule.cs`, `EntityCreationService.ts` (gate, lanes, ordering), `useRegardingPoll.ts`, the
  Conversation Panel app, PCF manifest versions, the Document Upload wizard, `Spaarke.Notifications` taxonomy.

## Mechanical checks (all clean)

| Check | Result |
|---|---|
| `TODO`, `FIXME`, `HACK`, `console.log/debug`, `debugger`, `Console.Write*`, `.only(`, skipped tests in added lines (PR and post-PR) | none (the only hits were `sprk_todo` names and `Enumerable.Skip`) |
| New `GraphServiceClient` injection, `IMemoryCache`/`IDistributedCache`, static dictionaries, `Task.Run`, sync-over-async, `new HttpClient`, new DI registration in added lines | none |
| PCF versions agree across `ControlManifest.Input.xml`, `Solution/.../ControlManifest.xml`, `solution.xml`, `pack.ps1` or `index.ts` | Panel 1.18.14, Timeline 1.0.12, Timeline Regarding 1.0.10: consistent |
| Leftover callers of the deleted `indexFile` / `IndexFileOperation` / `/index-file` from the wizards | none; the two remaining `rag/index-file` users are Find Similar and Send to Index, by decision (task 031) |
| Reliability registry entries for touched tests | none listed |

## Findings

Class key: F = fix now (confirmed defect or drift on a real path), K = known limit (no defect on a real path; K1 to K4 as in
root CLAUDE.md §8.5).

| # | Class | Where | Finding | Outcome |
|---|---|---|---|---|
| 1 | F4 (stale comment) | `Services/Communication/CommunicationPostSendJobHandler.cs` class remarks, "Outcomes" | The list of faults that poison a job named only the owner refusal and `ARCHIVE_NOT_CONFIGURED`. Commit `492e7aa2df` (task 020 access review) added `ATTACHMENT_NOT_FOUND` and `ATTACHMENT_MISSING_SPE_REF`, and task 022 added the item-mismatch 409 refusal, without updating it. | Fixed (comment only; the catch filter is unchanged). |
| 2 | F4 (doc drift across projects) | `projects/messaging-communication-app-r1/spec.md` NFR-07 amendment | The amendment (task 034) names only "the regarding-mode poll"; task 035 moved the Conversation Panel (four main forms) onto the same hook and added the panel modal as a `paused` host, which the amendment did not mention. NFR-07's owner (messaging project) would not learn that the panel is a poll consumer. | Fixed: one sentence added to the amendment. |
| 3 | K4 | `Spaarke.UI.Components/.../hooks/useRegardingPoll.ts:203-204` | Every poll maps the read to timeline groups (`onGroups`) even when the host renders from the raw result (`onResult`, the panel). The panel passes a no-op `onGroups`. CPU only, bounded by the preview size; no behaviour effect. | Known limit, no change (task 035 notes chose the minimal hook change). |
| 4 | K3 | Document Upload wizard, Find Similar step | A document opened in Find Similar after upload can be indexed twice: by the queued job from the attach route and by Find Similar's own `rag/index-file` request. Same document id and chunk keys; the owner-approved scope left Find Similar's request in place (`task-031-notes.md`). Waste, not a defect. | Known limit, recorded. |
| 5 | K3 | `RecordOwnerLookupCacheTests.R7_IsNotCached_TheCacheHasNoActingUserEntry`, `R3_IsNotCached_NoReaderTakesTheCache` | Reflection tests that pin the absence of cache members by name (swept by test-diet, written by another project, ISS-010 D1). They do guard the access-review condition "the acting user's row and the Secure-owner check are not cached". | Left in place; see `notes/test-diet-report.md` (AMBIGUOUS, swept). |
| 6 | K2 | `CommunicationService.cs` response details and warnings that carry exception text (lines listed in ISS-004) | Pre-existing; owned by #3903; the pinned post-send path was cleaned in task 022. | Filed (ISS-004, comment on #3903). No new site was added by this project. |
| 7 | K2 | ISS-001 (#3977), ISS-002 (#3986), ISS-003 (#3994) | Defects found on the way, filed. | Filed; unchanged. |
| 8 | K4 | Known limits recorded per task (012, 021, 031, 032/033, 034, 010; `current-task.md` "Known limits") | Reviewed together for interactions: none combine into a path that loses data. 021's "pending window" and 022's pin refusal both end in the one archive bell. 032/033's per-user rate window only applies to 20+ file batches. | No change. |

No F1, F2 or F3 finding. No finding needed a behaviour decision by the owner.

### Cross-task interactions checked

- **Send path (010 + 020 + 021 + 004 + 022):** the user-token and app-only send blocks both carry the defer decision, the inline
  fallback claim, the owner-lookup cache and the stage timers; the differences between the two blocks are the existing
  user-mode versus server-mode ones. The post-send job runs the same steps in the order thread, archive, enrichment, participant
  index, arrived; thread stays inline on every interactive send and the job skips it when the row is threaded. The archive
  pin check order in `DownloadSentAttachmentsAsync` (row, pointer, container check, recorded item compare, metadata, bytes) keeps
  the container check first, as the access review required.
- **Failure surfaces (020 + 030 + 492e7aa2df):** a queued archive failure and a queued index failure each raise one bell,
  guarded by a marker set before the create; the attach route's own enqueue failure uses the same marker as the job, so a later
  job failure adds no second bell.
- **Wizard Finish (031 + 032 + 033):** `EntityCreationService` chains keep results in input order (slots by input index), cap
  concurrency at 3, run an over-10 MiB file alone, and group same-name files in input order. Nothing else in the repo still
  calls the removed index client. The Create Matter sends overlap as designed and wait for counsel when counsel is chosen.
- **Poll (034 + 035):** `onResult` is additive; `paused` restarts the effect, which resets the cadence and polls at once on
  resume, as the panel needs. The `paused = modalOpen && result !== null` rule (035 review F1) is consistent with the hook's
  rule that the first poll of a mount runs unless the tab is hidden or `paused`.
- **Telemetry (004 + 010 + 020):** the communication meter is registered once in `TelemetryModule`; stage names in the post-send
  job and the send agree with the tests that assert the exact stage set.

## ADR check

| ADR | Result |
|---|---|
| ADR-004 (jobs: ids only, idempotent) | Pass. `CommunicationPostSendPayload` carries ids, flags and recorded versions; the job is keyed on the communication; the RagIndexing payload adds only the uploader object id and a flag. No new job type. |
| ADR-007 (SPE through `SpeFileStore`) | Pass. The only change is `GetCurrentVersionIdAsync` made `virtual` for a module-boundary double. |
| ADR-009 (caching) | Pass. `RecordOwnerLookupCache` per request or per job run, found answers only; `CallerMetadataReadMemo` per request in `HttpContext.Items`, successful `EntityDefinitions` answers only; no process-wide cache. |
| ADR-010 (DI minimalism) | Pass. No new registration, interface or package. |
| ADR-012 / ADR-022 (shared components, PCF React 16) | Pass. The panel reuses the shared hook; the hook uses only React 16 APIs; one optional option added (`onResult`). |
| ADR-013 (AI facade) | Pass. The attach route reaches indexing through `IRelocatedFileIndexing` in `PublicContracts`. |
| ADR-021 (Fluent v9, tokens) | Not affected (no UI markup changed). |
| ADR-028 / auth | Pass. No new credential, token or secret site; queued work is app-only; the uploader id comes from the validated token. |
| ADR-038 (testing) | Pass after `/test-diet` (`notes/test-diet-report.md`): four new test files moved to a KEEP path, one scaffolding test deleted. |
| ADR-052 (workload placement) | Pass. Token-bound steps (thread) stay inline; the tail runs in the existing queue handler app-only; no new background service. |
| NFR-05 (no new job type, queue, endpoint, package, column or deployable) | Pass: none added in the diff. |

Publish size: no production code was changed in this pass beyond one XML doc comment; the per-task deltas are in each task's
notes (none reached the +5 MB threshold).

## Repo cleanup (`/repo-cleanup projects/bff-performance-r1`)

Removed: nothing. The project folder holds only the manual, README, design, spec, plan, current-task, the task POMLs and the
`notes/` result, decision, deploy and per-task files. One spike artifact was considered and kept:
`notes/spikes/docintel-retry-after.ps1` (task 005). It is linked from the retained result `notes/spikes/docintel-retry-after.md`
as the method of record, it holds no secret (the key is read at run time into a local variable and cleared), and deleting it
would break that link. Delete it with its result doc if the owner prefers (`git rm`; it stays in history).

## Verification

- `dotnet test tests/Spaarke.ArchTests`: 3309 passed, 0 failed.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests` filtered to the suites the project touched (post-send including the pin cases,
  route budgets and call profile, step timings, chat tool metadata reads, Document Intelligence poll, RAG indexing, send and
  attach contract baselines, owner lookup cache, server send): 277 passed, 0 failed.
- `dotnet format whitespace --verify-no-changes` on the edited handler: clean. The edit is a comment, so no behaviour test applies
  (no fail-before test is possible for a comment).
- Jest `SdapApiClient.test.ts`: 11 passed.
- Not re-run here: the full client jest and PCF builds (no client production code changed in this pass), the live dev checks
  (owner-run and recorded in `notes/results-2026-12.md` and `notes/deploy-log.md`), and the publish-size delta (no production
  code change beyond one comment).
