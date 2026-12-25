# Task 061 design: durable-workflow contract and typed run arguments (step 1)

Step 1 draft, agreed with mcp-r2 and intake-r1 on 2026-12-10. §9 records their answers and what changed while building steps 2–7. Line numbers are at `d712ffa0f1`; the POML's have drifted (`IPlaybookRunAi.cs:288` → :304, `DetachedPlaybookRunner.cs:150/:285` → :171/:302, `PlaybookRunRecordStore.cs:536` → :605).

## 1. Contract types (`Services/Ai/DurableWorkflows/DurableWorkflowContract.cs`)

- `enum WorkflowHost { InRequest, BffRunner, DurableTask }`. `InRequest` exists so the four existing coded workflows can declare a host.
- `[Flags] enum WorkflowShape { Sequential = 0, FanOut = 1, DurableTimer = 2 }`.
- `[WorkflowHost(host, Shape = …)]` is the declaration; the guard reads it without creating an instance.
- `enum DurableWaitKind { ExternalJob, PersonDecision }` is a closed list.
- `DurableStepDefinition(Name, Kind, Group?)`, where `Kind` is `Inline`, `ExternalJob` or `PersonDecision`.
- `StepResultReference(Kind, Reference)` holds a blob path or a record id, never content.
- `DurableStepOutcome` is one of `Completed(ref)`, `Waiting(kind, externalId)` or `Held(code)`. `FanOut(…)` and `WaitUntil(at)` also exist, for Durable Task only.
- `DurableStepContext` holds:
  - `RunId`, `Arguments` (validated) and `CompletedSteps`;
  - `Identity { StartedBy, OnBehalfOf }`, which the server sets (the column comes in 062);
  - `CorrelationId`, `Subject`, `Attempt` and `IsFinalDelivery`.
- `DurableWorkflowDefinition` holds `Key`, `Host`, `Shape`, `Steps`, `Arguments` (a `RunArgumentSchema`), `Waits` and `Cancel` (`BetweenSteps`).
- `interface IDurableWorkflow : ICodedWorkflow` has `Definition` and `RunStepAsync(step, ctx, ct)`. The authoring shape stays `ICodedWorkflow` (`ICodedWorkflow.cs:42`), found by the same assembly scan.

**How intake maps onto the contract** (063's adapter; intake itself does not change):

| Intake | Contract |
|---|---|
| `Key` (`IIntakeHarness.cs:43`) | `Key` |
| `IntakeHarnessStep(Name, Stage, External)` (`IntakeHarnessContracts.cs:90`) | `DurableStepDefinition(Name, External ? ExternalJob : Inline, Stage)` |
| `Completed`, `Dispatched`, `Held` (:103) | `Completed`, `Waiting(ExternalJob, executionId)`, `Held` |
| `IntakeHarnessResultReference` (:93) | `StepResultReference` |
| Approval wait (`ApprovalRequired` :164; `IntakeRunJobHandler.cs:726`) | A final `PersonDecision` step |
| Subject loop (`IntakeRunJobHandler.cs:425`, runs in sequence) | `ctx.Subject`; not fan-out |

Three things stay intake-only: `PersistAsync` (:75), `CanHandle` (:51) and the request stages. `IntakeAwaitingStep` (`IntakeRunContracts.cs:192`) is runner state, not contract. A seam test maps the NDA harness's five steps into the contract with a test-only mapper (FR-24's acceptance), with no change to `Services/Intake/**`.

## 2. Typed run arguments (`DurableWorkflows/RunArguments.cs`)

- **Types.** `RunArgumentType` is one of `Text`, `Token`, `Integer`, `Boolean`, `IsoDateTime` or `RecordId`. One argument is declared by `RunArgumentDeclaration(Name, Type, Required, EntityLogicalName?, Min, Max, MaxLength)`, and a list of them makes a `RunArgumentSchema`. `RunArgumentSchema.Undeclared` is the default.
- **Reserved names.** A schema throws if it uses a reserved name. The reserved names are `PlaybookParameterPolicy.ServerOwnedKeys` (:88), `version`, `onBehalfOf*`, `runAs` and `actingUser*`. This is FR-24a's refusal at declaration time.
- **Where each workflow declares its arguments:**
  - A JPS playbook: a new optional `arguments` array in its Start node's ConfigJson, beside `inputContract` (`StartNodeExecutor.cs:136`). No new column.
  - A Binding or coded Action: the existing `sprk_inputschema`, parsed alongside `BindingInputSchemaValidator` (:53).
  - A durable workflow: `Definition.Arguments`.
  - No declaration: today's global allow-list applies, unchanged (`PlaybookParameterPolicy.Evaluate`, :157).
- **Validation at start.** It runs in the shared `DecideRunAsync` (`PlaybookAuthorizationFilter.cs:856`), so REST and MCP run the same check.
  - It comes after step 0, the global policy (:877), and step 1, playbook use (:886, which keeps the uniform 404).
  - It comes before step 2, the rights check (:892). That is before the pre-warm, the analysis create (`DetachedPlaybookRunner.cs:281`) and any node, so no run row or job exists yet.
  - A mismatch returns `ArgumentsInvalid(name, problem)`, where the problem is `Missing`, `Undeclared`, `WrongType`, `TooLong` or `Reserved`. The reason code is `playbook.arguments.invalid`, with HTTP 400.
- **Signature** (`IPlaybookRunAi.cs:304`):
  ```csharp
  Task<PlaybookRunStartResult> StartAsCallerAsync(HttpContext http, Guid playbookId, Guid[] documentIds,
      RunArguments arguments, string? userContext, CancellationToken cancellationToken);
  ```
  `StartBindingRunAsCallerAsync` (:341) also gains `RunArguments arguments`. There is no second start API.
- **Adapting the string map.** `RunArguments.FromStringMap(map)` wraps the raw strings, and validation then types them, reusing `IsValidTypedValue` (:221). The engine keeps `PlaybookRunRequest.Parameters` (`IPlaybookOrchestrationService.cs:133`), filled from `arguments.ToStringMap()` at `DetachedPlaybookRunner.cs:302`, so template substitution does not change. A new `PlaybookRunRequest.Arguments` carries the typed set to the run record.

## 3. `spaarke_run_playbook` compatibility

- **Chosen path: typed arguments come from the existing `parameters` object** (`RunPlaybookTool.cs:131-137`).
  - `playbookId`, `documentIds`, `parameters`, `instructions` and `idempotencyKey` stay exactly as the model sees them now.
  - Neither the input schema nor the description changes; the description stays at 1,003/1,024 characters (:102-111).
- **Errors.** `ErrorOf` (:383) gains one case: `playbook.arguments.invalid`, 400, with a one-line message.
  - The message names only the argument, cut to 64 characters, for example: "The parameter 'X' is missing / not one this JPS playbook takes / not a valid Integer. Send the call again with it fixed."
  - Refusals by the global policy keep `playbook.parameter-rejected` (`PlaybookAuthorizationFilter.cs:923`).
- **Idempotency.** `FingerprintOf` (:421) is unchanged: it hashes the `parameters` map in ordinal key order, so a retry across the deploy still replays. Under one key, `"07"` and `"7"` count as different inputs and are refused, so they never start a second run.
- **Routing impact: none.** There is no diff to the description, its "Use for"/"Not for" text or the schema, so no K1–K8 re-run is needed. If declared arguments are made visible later, the added words would be offset by removing "consoleLink only opens the documents in Spaarke; the user does not need it." (75 characters). That would need mcp-r2's diff review and a re-run.

## 4. `sprk_inputcontextjson` v1

```json
{ "version": 1,
  "documentIds": ["3f2c…", "9a10…"],
  "declaredBy": "start-node",
  "arguments": {
    "matterId":         { "type": "recordId", "entity": "sprk_matter", "id": "7b1e…" },
    "timeWindowHours":  { "type": "integer", "value": 24 },
    "documentTypeHint": { "type": "text", "length": 38 },
    "brief":            { "type": "text", "ref": "staging/<run>/args/brief", "length": 1840 } } }
```
- **Version marker.** `version` (an integer) marks the document; the name is reserved for arguments.
- **What is stored inline.** Record id, integer, boolean, ISO date, and token values (64 characters or fewer, `[A-Za-z0-9._-]`).
- **Text is never stored inline.** An in-memory run stores only its `length`; a BFF-runner run stores a claim-check `ref` (063).
- **Size limits.** At most 32 arguments, names of at most 64 characters, inline values of at most 64 characters, and at most 16 KiB for the document. The column is ntext, 1 MiB. Validation at start enforces the limits (`TooLong`), so a write never hits them.
- **Writes.** `PlaybookRunRecordStore.cs:120`, from a new `PlaybookRunRecord.Arguments` (:674), and the Binding write (`DetachedPlaybookRunner.cs:764`).
- **Reading v0.** A row with no `version` is v0: document ids, no arguments.
  - A blank or malformed row reads as empty, as at :605-619.
  - An unknown version reads `documentIds` only.
  - `ReadDocumentIds` delegates to the new reader, so :337 and :380 are unchanged.
  - No backfill.
  - Old code reading a v1 row still gets `documentIds`, because it ignores unknown properties. That keeps rolling deploys safe.

## 5. Never in model-visible text

Argument values of any type, stored refs and "on behalf of" never reach the model. Four things enforce this:

1. **No new members.** `PlaybookRunView` (`IPlaybookRunAi.cs:143`) and `PlaybookRunResults` gain no arguments member. `RunResult` (`GetPlaybookRunTool.cs:233`) and `ResultsBody` (`GetPlaybookRunResultsTool.cs:245`) are unchanged and frozen by the existing contract tests. A v0 row's `get_playbook_run` text keeps its current shape.
2. **A sentinel contract test.** It starts a run with sentinel text, GUID and integer values, then asserts that none of them appears in the text or `structuredContent` of the start call, `get_playbook_run` or `get_playbook_run_results`. It covers both in-memory runs and v1 rows.
3. **Errors name only the argument.**
4. **Logs carry only the argument count and the problem code.** A test with a capturing logger asserts this.

There is no `tools/list` diff, so the conformance host is unaffected.

## 6. FR-26 routing guard (`tests/Spaarke.ArchTests/DurableWorkflowRoutingGuardTests.cs`)

**What it scans.** Every concrete, base-most `ICodedWorkflow` or `IDurableWorkflow` in `typeof(Program).Assembly`. Today that is four workflows, each declared `InRequest`: `DailyBriefingCollector`, `DailyBriefingNarrator`, `MatterSummaryWorkflow` and `SendUploadNotificationWorkflow`.

**It fails when:**
- (a) a workflow has no `[WorkflowHost]`, or more than one;
- (b) a `BffRunner` or `InRequest` workflow declares `FanOut` or `DurableTimer`;
- (c) the IL of a `BffRunner` or `InRequest` workflow, or of its same-assembly callees, references `DurableStepOutcome.FanOut`, `DurableStepOutcome.WaitUntil`, `JobSubmissionService.ScheduleJobAsync` or `ServiceBusSender.ScheduleMessage(s)Async`. The scan uses `IlCallScan` (task 022). Check (c) catches a declaration that hides what the code does.

**Planted controls:**
- Must fire:
  - `PlantedBffFanOut`;
  - `PlantedBffHiddenTimer` (declares `Sequential`, calls `WaitUntil`);
  - `PlantedUndeclared`.
- Must stay silent: `PlantedDurableTaskFanOut` and `PlantedBffSequential` (which uses both wait kinds).

**Seeding proof.** Temporarily mark `MatterSummaryWorkflow` as `BffRunner` with `FanOut`; the guard should go red. Revert it and record the result in `task-061-notes.md`. No baseline is needed.

## 7. Open questions

**mcp-r2**
1. Is splitting the reason codes acceptable? `playbook.parameter-rejected` stays for the global allow-list, and `playbook.arguments.invalid` is used only for a mismatch with the playbook's declaration.
2. Is it acceptable for a playbook to declare its arguments in the Start node's ConfigJson, with no new column?
3. Should `"07"` and `"7"` under one key be refused rather than replayed?
4. Is it acceptable that `spaarke_list_playbooks` shows no declared arguments in r1?

**intake-r1**
1. Should approval become a final `PersonDecision` step, with persist and `CanHandle` staying intake-only?
2. Where should the 063 adapter live? `Services/Ai` would then reference intake types, which runs into the ADR-013 boundary.
3. How should the front door map into the run arguments? The proposal: `IntakeRunSeed.SubjectDocumentIds` becomes `documentIds`, and the requester's notes become a `text` argument stored by ref.
4. Will subjects stay sequential?

## 8. Files and effort (steps 2–5)

| Step | Files | Effort |
|---|---|---|
| 2 | Two new files: `DurableWorkflowContract.cs`, `RunArguments.cs` | 0.75 d |
| 3 | `IPlaybookRunAi.cs` (:304, :341); `DetachedPlaybookRunner.cs` (:167-302, :395); `PlaybookAuthorizationFilter.cs` (:145, :232, :856-892, :923); new `RunArgumentDeclarations.cs` (Start node and `sprk_inputschema` readers); `IPlaybookOrchestrationService.cs` (:133); `RunPlaybookTool.cs` (:230, :383); `GetMatterSummaryTool.cs`; three test fakes (`PlaybookRunToolsContractTests`, `MatterSummaryWorld`, `RouteAuthorizationGuardTests.Mcp.Playbooks`) | 1.75 d |
| 4 | `PlaybookRunRecordStore.cs` (:120, :605-629, :674); `PlaybookOrchestrationService.cs` (`BuildRunRecord`, near :767); `DetachedPlaybookRunner.cs` (:764) | 0.5 d |
| 5 | Guard and fixtures; `[WorkflowHost]` on the four workflows; `RunArgumentsStartValidationSeamTests.cs` (missing, undeclared, wrong type, on-behalf-of refused, v0 read, v1 refs only, MCP isError with no row or job, replay, NDA expressible); the sentinel test | 1.5 d |

Total: about 4.5 days plus review. Publish-size delta about 0 (no package).

## 9. Agreements and as-built changes (steps 2–7)

**mcp-r2 answers (2026-12-10).**
- Required change A is built. `ErrorOf(PlaybookRunAuthorization)` (`RunPlaybookTool.cs`) maps `ArgumentsInvalid` to `playbook.arguments.invalid` with 400, not the default 403. The text names the argument (cut to 64 characters with `Cut`) and the expected type, never the value, for example "The argument 'X' must be an Integer. Send the call again with a value of that type."
- Q1: keep both codes. `playbook.parameter-rejected` is for the global allow-list; `playbook.arguments.invalid` is only for a mismatch with the declaration.
- Q2: the Start node's ConfigJson is the declaration.
- Q3: refuse. `FingerprintOf` is unchanged, with no normalisation.
- Q4: `spaarke_list_playbooks` does not change in r1. The description (1,003 characters) and the input schema are unchanged, and a test pins both.

**intake-r1 answers (2026-12-10).**
- Approve is a skippable `PersonDecision` step, but not the final one: … → Persist → Approve → Return. It is skipped by returning `Completed` with no wait when `ApprovalRequired = false`. The wait's external id is the request or the run, never a job.
- Persist, `CanHandle`, Return and the request stages stay intake-only.
- Subjects run in sequence. Intake declares `BffRunner` with `Sequential`.
- ADR-013 placement: the types intake will reference (step definition, outcome, result reference, context, definition, `IDurableWorkflow`, the run-argument types) are in `Services/Ai/PublicContracts/` (`DurableWorkflowContract.cs`, `RunArguments.cs`). The internals are in `Services/Ai/DurableWorkflows/` (`RunArgumentDeclarations.cs`, `RunInputContext.cs`). The adapter goes in `Services/Intake/**` in task 063.
- The front-door mapping for 063 is in `task-061-notes.md`.

**contracts-r2 review keys (coordinator, 2026-12-10).** On `work/specialist-legal-agents-contracts-r2` (not yet on master), `sprk_inputcontextjson` also carries `reviewType`, `reviewSide` and `reviewOperation`. These are top-level camelCase members (`JsonSerializerDefaults.Web`), written only when set, and its review, redline and key-term reads branch on them.
- v1 keeps them at the top level with the same names and casing. `RunInputContext.Serialize(documentIds, arguments, StoredReviewKeys? review)` writes them.
- `RunInputContext.Read(...).Review` reads them back for v0 and v1 rows.
- Their reader ignores the members v1 adds, so it reads a v1 row unchanged. A seam test runs a copy of their reader on a v1 row.
- After their merge: their `InputContext` write becomes `RunInputContext.Serialize(run.DocumentIds, run.Arguments, new StoredReviewKeys(run.ReviewType, run.ReviewSide, run.ReviewOperation))`, and `ReadInputContext` should delegate to `RunInputContext.Read`. The 061 edits to `PlaybookRunRecordStore.cs` are kept to the write line and one `Arguments` property, so theirs merges first with a one-line conflict.

**Deviations from §1–§8.**
1. **File placement.** The contract types are in `PublicContracts/`, not `DurableWorkflows/` (the ADR-013 answer above).
2. **`IDurableWorkflow` does not extend `ICodedWorkflow`.** A BFF-runner or Durable Task step function has no `ExecuteAsync`. A workflow that also runs in a request implements both. The FR-26 guard scans implementers of either.
3. **The signatures take `RunArguments?`.** Null means no arguments, so callers with none (the matter-summary tool) need no wrapper.
4. **Declarations only narrow the global allow-list.** A Start-node name must already be allowed by `PlaybookParameterPolicy`. A record key takes its entity from the policy, a typed key keeps the policy's type and range, and a text key may narrow to token, integer, boolean or date. A name off the list is dropped and logged by name. Values render into app-only nodes, so a declaration never widens what a caller can send.
5. **The Binding path validates too.** `StartBindingRunAsCallerAsync` validates against the Action's `sprk_inputschema` before the rights check, and passes the typed values to the coded workflow as `ArgumentsJson`. Previously that was always `"{}"`.
6. **The FR-26 census is seven types.** The three AI-off stand-ins (`NullDailyBriefingCollector`, `NullDailyBriefingNarrator`, `NullMatterSummaryWorkflow`) subclass workflows. The attribute is not inherited, so each declares `InRequest`. Check (c) applies to `InRequest` as well as `BffRunner`, and none of the seven reaches a forbidden primitive.
7. **Size cap.** If a document would go past 16 KiB, v1 writes `"argumentsOmitted": true` in place of the arguments and keeps the document ids.
