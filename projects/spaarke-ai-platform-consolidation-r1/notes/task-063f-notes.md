# Task 063f notes: the on-behalf-of resolver and the stored read scope

Design: `notes/task-063-design.md` §3.2, as overridden by §8 items 2 and 4 (uac-r2) and §10 item 1 (mcp-r2). The evaluator follows uac-r2's ruling of 2026-12-11, relayed by the coordinator (§3 below). Nothing under `src/server/api/Sprk.Bff.Api/Services/Intake/**` changes, and there is no intake code. The `spaarke_run_playbook` arguments, `RunPlaybookTool`, its tests and the MCP ledger are unchanged. 063g wires intake to the resolver.

## 1. What changed

| File | Change |
|---|---|
| `Services/Ai/DurableWorkflows/Runner/RunOnBehalfOfResolver.cs` (new) | `RunOnBehalfOfResolver.ResolveAsync(runId, principal, subject, ct)` returns `RunOnBehalfOfDecision(UserId?, Scope)`. It writes nothing and is not registered in DI: no producer calls it yet, the same choice 063b made. |
| `Services/Ai/DurableWorkflows/RunInputContext.cs` | `onBehalfOfScope` member (`"status"` or `"full"`), written last and only when passed, and kept past the 16 KiB `argumentsOmitted` fallback. `Read` accepts only the exact strings; anything else reads `null`. Adds `StoredRunInput.OnBehalfOfScope` and the `RunOnBehalfOfScope` enum. |
| `Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs` | See the bullets below. |
| `Services/Ai/PlaybookRuns/DetachedPlaybookRunner.cs` | `NonStarterMay`: Status mode also takes `OnBehalfOfStatus`. StarterOrAdmin and StarterOnly do not, so the detail, the results and cancel stay closed. |
| `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Ledger.cs` (REST ledger) | Corrected the `DecideReadAsync` line citations (`:634`→`:662`, `:771`→`:823`, `:784`→`:836`). The four "full scope, never cancel" reason texts now say status-only on a no-starter run whose stored scope is not full, and enabled user only. Not test-verified text. |

Changes in `PlaybookRunRecordStore.cs`:
- **Writer.** `StoredOnBehalfOfScope`: a Person run stores no key, so its bytes are unchanged. Every other run stores the key explicitly. It is `"full"` only when the run names an on-behalf-of person and its producer passed Full; otherwise `"status"`.
- **Reader.** `DecideReadAsync` step 2 is now `IsOnBehalfOfCallerAsync` plus `OnBehalfOfScopeOf(row)`.
- **K-a.** The lookup reads `oid` and `isdisabled`. A disabled user, an unreadable flag or a missing user matches nobody.
- **K-b.** The lookup is bounded by `ReadAccessCheckBudget` (3 s, through a linked token plus `WaitAsync`) and caught. A fault matches nobody and is logged with the outcome, run id, check name and error type only.
- **Status scope.** A status-scope person gets the new `PlaybookRunReadGrant.OnBehalfOfStatus` (status only, no `errorMessage`). A Full read by that person falls through to the admin step.
- **Person runs.** `OnBehalfOfScopeOf` returns Full for a Person run whatever the key says, and the starter's own lookup (`ReadTriggeredByOidAsync`) is unchanged.

The guards:
- `OnBehalfOfProducerGuardTests` is unchanged and green. `OnBehalfOfScope` does not match its `\bOnBehalfOf\s*=` pattern or `set_OnBehalfOf`, and the resolver assigns nothing: `RunOnBehalfOfDecision.UserId` is not named `OnBehalfOf`.
- `RunArguments.IsReserved` already refuses any name containing `onBehalfOf` (case-insensitive), so `onBehalfOfScope` is refused. Tests in the 061 seam suite and in `PlaybookRunOnBehalfOfScopeTests` cover it.

## 2. Who may be named (start time)

- A principal that is not a `systemuser`, such as a team, names nobody, with no read.
- Otherwise there is one bounded, caught app-only read of `isdisabled`, `accessmode` and `applicationid`.
- That row is judged by `InternalShareEndpoints.ClassifyEligibility(isDisabled, accessMode, applicationId, isExternal: null, rootIsRestricted: false)`, the one share-eligibility rule, called in place.
- An application user, a disabled user (including an unreadable flag), access mode 3, 4 or 5, a missing user, a fault or a timeout all name nobody.

## 3. Scope: the evaluator, and why

**uac-r2's ruling (2026-12-11, binding):** for the user, on the subject record and on each subject document, all of these must hold:
1. `CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync` (app-only `RetrievePrincipalAccess`, Principal = the user) includes Read.
2. `SecureShareNoAccessGuard.CheckRecordAndSecureParentsAsync` (AsFlagged) answers neither Walled nor Unverifiable on each governing root: the request itself, and each document's core ancestors through `CoreAncestorResolver`.
3. The user is enabled (K-a). A flagged-external user (`sprk_isexternal`) also gets the stricter `NotificationRecipientAccess` external rule, which can only narrow, not the Restricted-only test.

**Evaluator used: `NotificationRecipientAccess.CheckAsync`, called as it is.** Its `DecideAsync` is exactly conditions 1–3:
- step 1 is the probe's Read flag;
- step 2 is `WallAsync` → `SecureShareNoAccessGuard.CheckRecordAndSecureParentsAsync(..., AsFlagged)` over `GoverningRecordsAsync` (`CoreAncestorResolver.ResolveStampsAsync`);
- step 3 is `ISystemUserIdentityResolver.IsExternalAsync` and then THE external visibility predicate. A Restricted root hides a record from an external user, and the predicate also hides more.

uac-r2 preferred reusing it over composing a parallel copy, so no new access component was built.

The enabled check is the resolver's own eligibility read, which runs before the evaluator is asked. The resolver asks the record and then each distinct document, one at a time, under one shared 3 s budget. Any answer other than Allowed gives Status:
- Refused or Unverified;
- a throw (the evaluator turns it into Unverified);
- the budget passing;
- a run with no subject.

Alternatives considered and not used:
- `IAccessibleRecordSetService.CheckGranteeNoAccessAsync` (named first in the ruling) is keyed to a **contact** and its organizations, and is documented for root tables. Asked about a systemuser with no contact, it answers Allowed after checking nothing. The guard is that check's systemuser form (the same `ResolveDenyVetoAsync`, over the user's subjects). The question was raised and ruled on.
- `IAccessibleRecordSetService` set composition covers only project, matter and work-assignment roots.
- Spaarke.Core `AuthorizationService` and `IAiAuthorizationService` need the user's bearer token, which a start-time decision does not have.

## 4. Tests

| File | Tier | Count | What it pins |
|---|---|---|---|
| `tests/integration/auth/Ai/RunOnBehalfOfResolverTests.cs` (new) | auth | 10 facts and theories | See the first list below. |
| `tests/integration/auth/Ai/RunOnBehalfOfResolverCompositionTests.cs` (new) | auth | 9 | The ruling's conditions through the **real** `NotificationRecipientAccess` and the real `CoreAncestorResolver`. See the second list below. |
| `tests/integration/auth/Ai/PlaybookRunOnBehalfOfScopeTests.cs` (new) | auth | 13 | Read time over 031's `RunReadAccessWorld`. See the third list below. |
| `tests/integration/seam/Ai/RunArgumentsStartValidationSeamTests.cs` (061, one test added) | seam | 1 | The serialization pin: unset gives no key and bytes identical to before; the key is written last and exactly; it survives `argumentsOmitted`; garbled values read null; a v0 row has none; `IsReserved("onBehalfOfScope")`. |
| `tests/integration/data-mutation/PlaybookRuns/PlaybookRunOnBehalfOfTests.cs` (062, minimal edits) | data-mutation | 0 new | See §6. |

`RunOnBehalfOfResolverTests` covers:
- an eligible user gets Full, with the request and each document asked AS that user, and the eligibility columns checked;
- an application user, a disabled user (true or unreadable), access modes 4, 3 and 5, or an unreadable mode names nobody, and the evaluator is never asked;
- modes 0, 1 and 2 are eligible;
- a team names nobody, with no read;
- a null or empty principal, or a missing user, names nobody;
- a user read that throws or hangs names nobody within the budget, and the log carries codes only;
- an evaluator answering Refused or Unverified on the request or on one document gives Status, with the user kept;
- an evaluator that throws or hangs gives Status;
- the subject shapes (request only, documents only with duplicates and an empty id, none at all);
- spoofing: reflection over the parameters and members.

`RunOnBehalfOfResolverCompositionTests` covers:
- all conditions pass gives Full, with the probe asked AS the user per record and the guard asked on the request and on the document's matter;
- **condition 1:** rights without Read on the request or on a document; the probe unanswered, throwing or hanging;
- **condition 2:** the guard Walled or Unverifiable on the request or on the matter; the guard throwing or hanging; the ancestors unresolvable;
- **condition 3:** a disabled user (true or unreadable) names nobody, and neither the probe nor the guard is asked; an external user with a Hidden (RootRestricted) or Undecided subject; an external user who sees everything is Full (the rule only narrows); `IsExternalAsync` throwing; the predicate throwing or faulted.

`PlaybookRunOnBehalfOfScopeTests` covers:
- Full reads as the starter does (status with `errorMessage`, detail, MCP status and results; cancel refused);
- Status reads the status only (no `errorMessage`, no detail, MCP results equal to the unknown-id answer, cancel refused);
- a missing or garbled key reads Status (8 cases);
- a status-scope Full read falls through to the admin step;
- disabled at read time (true or absent) reaches nothing;
- the lookup columns: on-behalf-of reads `oid` and `isdisabled`, and the starter lookup is unchanged;
- a throwing lookup is no match and the log carries ids only; a hanging lookup is no match within the budget;
- the writer stores the key explicitly for every non-Person run and none for Person runs (7 cases);
- **a terminal upsert keeps the key byte for byte** (Full and Status);
- spoofed argument names (5) are reserved and never raise the scope;
- nested and review keys are not the scope;
- a Person run ignores the key.

## 5. Seeding proofs

Each break was applied to the source by a script, the 063f, 062, 031 and 061 classes were run (168 tests), and the file was restored byte for byte. `git status` and the diff stat were unchanged afterwards. Seeds that would have compiled to a constant condition (`CS0162`/`CS8360` under warnings-as-errors) were re-seeded with a non-constant equivalent.

| # | Break | Red tests (count, which) |
|---|---|---|
| S1 | `OnBehalfOfScopeOf`: a missing or unknown key reads Full | 9: every `MissingOrGarbledKey` variant (8), and nested/review keys are not the scope |
| S2 | K-a: the read-time lookup ignores `isdisabled` | 2: `DisabledAtRead` (true, absent) |
| S3 | K-b: the read-time lookup's catch removed (only OCE caught) | 2: the throwing and hanging lookups |
| S4 | K-b: the read-time lookup unbounded (no `WaitAsync`) | 1: the hanging lookup |
| S5 | The writer stores Full regardless | 10: the writer theory (4), the terminal upsert, spoofed argument names (5) |
| S6 | The status-scope grant leaks `errorMessage` | 1: `StatusScope_ReadsTheStatusOnly` |
| S7 | A status-scope person reads Full | 11: status only, missing or garbled key (8), terminal upsert, falls through to admin |
| S8 | The resolver ignores Refused | 11: condition 1 (4), condition 2 Walled (2), condition 3 external hidden or undecided (3), evaluator veto (2) |
| S9 | The resolver ignores Unverified | 10: condition 1 faults (2), condition 2 Unverifiable (2), the guard or ancestor faults (2), condition 3 faults (3), evaluator veto (1) |
| S10 | The resolver skips documents | 13: Full (composed and plain), document-level conditions 1–3, subject shapes, external narrows-only |
| S11 | The resolver turns a fault or timeout into Full | 4: probe hangs, guard hangs, evaluator throws or hangs |
| S12 | The resolver ignores `isdisabled` at start | 4: disabled (true, null) in both resolver suites |
| S13 | The resolver accepts application users | 1: the application-user case |
| S14 | The resolver names a team | 1: `TeamOwner_IsNone` |
| S15 | `NotificationRecipientAccess` ignores the Read flag (shared code, temporary) | 4: condition 1 without Read (all 4) |
| S16 | The runner's StarterOrAdmin accepts `OnBehalfOfStatus` | **0, by construction.** StarterOrAdmin reads at Full scope, and a Full read never yields `OnBehalfOfStatus`: the store falls through to the admin step, which S7 proves. The runner line is a second guard with no path that reaches it. |

## 6. What in the design was wrong or changed

1. **§3.2 "absent for Full"** is superseded by mcp-r2 §10.1. The key is explicit for every non-Person run, and missing or unreadable reads Status.
2. **§3.2 app-only `RetrievePrincipalAccess` alone** is superseded by uac-r2 §8.2 and the 2026-12-11 ruling: principal Read, plus No Access on governing roots, plus enabled, plus the external rule, through `NotificationRecipientAccess`.
3. **§3.2 "moved to a shared place"** was not done. `InternalShareEndpoints.ClassifyEligibility` is `internal static` and is called in place. Moving it would touch the share endpoints for no behaviour change.
4. **062's tests needed edits** under the bindings (uac-r2 §8.4 K-a, mcp-r2 §10.1):
   - the fake `systemuser` now seeds `isdisabled = false`;
   - the one non-Person Full-read test now stores `"full"`;
   - the "no request type carries an on-behalf-of member" census now lists `StoredRunInput`. That is the read of the stored row, never filled from a request.
   - 062's Person-run tests are untouched and green.
5. **The ledgers' "full scope" text** was stale. The REST ledger is updated (§1). The MCP ledger (`RouteAuthorizationGuardTests.Mcp.Playbooks.cs`) has the same text and was NOT changed, per the brief. That is an mcp-r2 notice.
6. **A run with no subject** (no record, no documents) is Status. The design did not say.
7. **The resolver is not in DI.** 063g registers it when intake calls it.
8. **A status-scope person's Full read** falls through to the admin and subject steps rather than being refused outright, so an administrator or subject reader keeps their own reach.

## 7. Verification

- `dotnet build src/server/api/Sprk.Bff.Api -p:NuGetAudit=false`: succeeded, with no warnings in the changed files.
- The touched and new classes: 168 passed (063f, 062, 031 and 061).
- The run-record, read-access, 062, RunArguments, MCP playbooks, `NotificationRecipientAccess`, durable-run and intake suites (one filter): 2645 passed, 5 skipped, 0 failed.
- `dotnet test tests/Spaarke.ArchTests`: 3409 passed, 0 failed (9 m 34 s, on the final tree; an earlier run on the pre-composition tree was also 3409/3409). `OnBehalfOfProducerGuardTests`, `RunnerCoreDependencyDirectionTests`, `ExternalDocumentNarrowingGuardTests` and the route ledgers are green.
- `dotnet format whitespace . --folder --include <changed .cs> --verify-no-changes`: clean.
- **Publish size delta.** Release, framework-dependent publish of the base tree and the changed tree:

  | | Delta |
  |---|---|
  | Raw | +17,616 B (149,193,614 → 149,211,230) |
  | Zip | +7,562 B (45,190,407 → 45,197,969) |
  | `Sprk.Bff.Api.dll` | +14,848 B (32,572,928 → 32,587,776) |

  The trees were removed afterwards.
- No Dataverse or Azure calls; everything ran in memory.
