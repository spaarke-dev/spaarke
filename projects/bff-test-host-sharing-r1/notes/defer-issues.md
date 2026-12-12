# Deferred work and issues — bff-test-host-sharing-r1

Each entry has a GitHub issue (label `bff-test-host-sharing-r1`); project CLAUDE.md §2.

| Date | From | Issue | What | Owner |
|---|---|---|---|---|
| 2026-12-11 | task 023 review F3 | #4133 | `OfficeEndpointsContractTests`: `Get_OfficeJobStatus_WhenCallerOwnsTheJob_Returns200` and `Get_OfficeJobStream_ReturnsSSEContentType` still build `OfficeJobOwnershipTestWebAppFactory` hosts (2 extra). Task 025 may not edit the file and task 029 may not change tests. | Task 023 follow-up PR after 025 merges. **Resolved by branch `claude/ths-p2-023b` (2026-12-11), see `task-023b-notes.md`.** |
| 2026-12-11 | task 024 review F3 | #4138 | Four private copies of the optional-slot `Registered<T>` helper (OptionalSwapsHost, 022, 024, 025); fold into one helper in `TestInfrastructure/SharedHost/`. | First later task editing `SharedHost/` (can ride with the #4133 follow-up), at the latest wrap-up 090. **Resolved by branch `claude/ths-p2-023b` (2026-12-11): `TestInfrastructure/SharedHost/RegisteredDefault.cs`, see `task-023b-notes.md`.** Two more items from task 021's review remain on #4138 (keyed-singleton default in `OfficeQuickCreateMakersContactHost`; three `ResetSharedHost` copies). |
| 2026-12-11 | #4165 investigation | #2460 (existing; evidence added) | Office test hosts reach real third-party Azure AI Search and OpenAI hosts (`test.search.windows.net`, `test.openai.azure.com`); `TestOutboundNetworkGuard` misses key-credential SDK clients. Caused the 100 s CI hang in #4165 (closed as duplicate). Not host sharing. | Owner decision: separate task (test infrastructure, assembly-wide) |
| 2026-12-11 | #4165 investigation | #4171 | Production: association rungs in the Office save have no time budget; `SearchClient` uses Azure.Core defaults (100 s x 3 retries). | Owning project (email/communications); `src/**` is out of scope here |
