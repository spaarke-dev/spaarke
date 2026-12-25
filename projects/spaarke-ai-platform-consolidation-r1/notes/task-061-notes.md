# Task 061 notes: durable-workflow contract and typed run arguments

Design and agreements: `task-061-design.md` (§9 lists the mcp-r2, intake-r1 and contracts-r2 answers and the deviations). Branch `task/consolidation-061`, cut at `466fe4afed`.

## What changed
- **Contract** (`Services/Ai/PublicContracts/`):
  - `DurableWorkflowContract.cs`: host and shape, the `[WorkflowHost]` attribute, steps, outcomes, waits, context, definition, `IDurableWorkflow`.
  - `RunArguments.cs`: argument types, limits, reserved names, schema, values, validator, messages, reason code.
- **Internals** (`Services/Ai/DurableWorkflows/`):
  - `RunArgumentDeclarations.cs`: reads a Start node's `arguments` and an Action's `sprk_inputschema`.
  - `RunInputContext.cs`: the `sprk_inputcontextjson` v1 codec, which reads v0 and keeps contracts-r2's review keys.
- **Start validation** (`PlaybookAuthorizationFilter.DecideRunAsync`): step 1b runs after playbook use and before record rights, for REST and MCP alike. A refusal returns 400 `playbook.arguments.invalid` and nothing is created. The REST entry publishes the validated arguments (`GetRunArguments`) for the run request.
- **Plumbing**:
  - `IPlaybookRunAi.StartAsCallerAsync` and `StartBindingRunAsCallerAsync` take `RunArguments?`.
  - `PlaybookRunRequest`, `PlaybookRunContext` and `PlaybookRunRecord` gain `Arguments`.
  - The Binding path validates against the Action schema and passes `ArgumentsJson`.
- **MCP**: `RunPlaybookTool` builds `RunArguments.FromStringMap(parameters)`, and `ErrorOf` gains the `ArgumentsInvalid` case (mcp-r2 change A). The description, schema and fingerprint are unchanged.
- **`PlaybookRunRecordStore.cs`**: the input-context write line and the `PlaybookRunRecord.Arguments` property only. That is the minimum, because contracts-r2's branch edits this file and merges first.
- **`[WorkflowHost(WorkflowHost.InRequest)]`** on the seven coded workflows: the four named in the design, plus the three AI-off stand-ins that subclass them.

## Tests
- `tests/integration/contract/Api/Mcp/Playbooks/RunPlaybookToolArgumentsTests.cs` (18) covers:
  - change A: code, 400, names the argument and never the value, name cut to 64 characters;
  - end to end: missing, wrong type and undeclared are refused with no analysis, engine call or run row;
  - on-behalf-of is refused;
  - typed arguments reach the engine, and an undeclared playbook is unchanged;
  - same key and arguments start one run; `"07"` and `"7"` have different fingerprints;
  - a sentinel value never appears in start, `get_playbook_run` or results text, structured content or logs;
  - the descriptor is unchanged.
- `tests/integration/seam/Ai/RunArgumentsStartValidationSeamTests.cs` (35) covers:
  - the validator;
  - declarations (Start node narrowing, Action schema mapping);
  - v1 stores references only; v0 reads as before; the 16 KiB cap;
  - review keys: a v1 row with `reviewOperation` reads back (in our reader and in a copy of contracts-r2's), and a v0 review-shaped row reads all three;
  - REST 400;
  - Binding: `ArgumentsJson` is passed, and a mismatch is refused;
  - the NDA harness's steps plus Persist, Approve and Return form a valid BffRunner/Sequential definition;
  - FR-26 is refused at declaration.
- `tests/Spaarke.ArchTests/DurableWorkflowRoutingGuardTests.cs` (10) and `DurableWorkflowRoutingGuardControls.cs`:
  - census;
  - the rule over the BFF;
  - six planted controls that must fire: fan-out, a timer two helper calls away, a Service Bus scheduled message, `WaitUntil` in a request, a declared timer shape, no declaration;
  - two planted controls that must stay silent.
- Existing fakes updated for the new signatures: `MatterSummaryWorld`, `PlaybookRunToolsContractTests.LinkThrows`, `DetachedBindingRunTests`, `DetachedPlaybookRunnerTests`.

## Seeding proof (FR-26 guard)
- Temporarily changed `MatterSummaryWorkflow` to `[WorkflowHost(WorkflowHost.BffRunner, Shape = WorkflowShape.FanOut)]` and ran the guard: 2 failed, 8 passed.
- The two failures:
  - `EveryBffWorkflow_…` failed with "MatterSummaryWorkflow is BffRunner with FanOut: route it to Durable Task".
  - `Census_…` failed with "Expected: InRequest".
- The file was restored byte for byte, and the guard passed again.
- The first real run of the guard also found the three AI-off subclasses with no declaration: the rule seeing code the census had missed.

## Intake front-door mapping (for task 063, from intake-r1 2026-12-10)
| Intake | Run |
|---|---|
| `SubjectDocumentIds` | `documentIds`, in order |
| `RequestType` | optional `requestType` argument (Integer) |
| Asserted subject ids, reasons | Text arguments stored by `ref`, never inline; a RecordId list only if the contract gains list types (it does not in r1) |
| Classifications | prior step results (`StepResultReference`), not arguments |
| Request id, channel, requester, on-behalf-of | server context (`DurableStepContext`, `RunIdentity`), never arguments; `onBehalfOf*` is a reserved name |

- Approve comes after Persist: … → Persist → Approve (`PersonDecision`) → Return.
- Approve is skipped with `Completed` when `ApprovalRequired = false`. When it waits, its external id is the request or the run.
- `IntakeAwaitingStep` stays runner state.
- Subjects run in sequence (`Sequential`).

## Deviations
These are listed with reasons in design §9:
- the contract types sit in `PublicContracts/`;
- `IDurableWorkflow` stands alone;
- the signatures take `RunArguments?`;
- declarations only narrow the global allow-list;
- the Binding path is validated;
- seven workflows are in the census;
- v1 has a 16 KiB `argumentsOmitted` fallback.

## Test runs
- **BFF build**: clean, with `-p:NuGetAudit=false`.
- **New tests**:
  - `RunPlaybookToolArgumentsTests`: 18/18.
  - `RunArgumentsStartValidationSeamTests`: 35/35.
  - `DurableWorkflowRoutingGuardTests`: 10/10.
- **Regression set** (Playbook, MatterSummary, RunRecord, DetachedBinding, ParameterPolicy, Issue3615, Workflow and Briefing filters): 2215 passed, 2 skipped, 0 failed.
- **ArchTests**: 3317 of 3318 pass. The one failure is `NoThirdDurableHostGuardTests` (task 022), which reports a "NEW RUNNER" `CommunicationPostSendJobHandler` (via `CommunicationService.TryEnqueuePostSendAsync`, reached from intake and other deliveries) and a STALE entry.
  - It is pre-existing: the same failure reproduces at the base `466fe4afed` in a clean detached worktree (1 failed, 10 passed).
  - None of the files involved is touched by 061.
- **MCP conformance** (`run-conformance.sh`, with `MCP_SKIP_WIDGET=1` and `NuGetAudit=false`): every check matches the baseline except `caching:sep-2549-resources-read-caching-hints`. The script says that check fails whenever the widgets are not built.

## Not verified here
- **contracts-r2's review keys.** They are not on master. They were read from `work/specialist-legal-agents-contracts-r2` (`39019a66cd`). The v1 compatibility is tested against a copy of their record shape, not against their code. After their merge: route their write through `RunInputContext.Serialize(..., new StoredReviewKeys(...))`, and have `ReadInputContext` delegate to `RunInputContext.Read`.
- **NU1903.** `Microsoft.Bcl.Cryptography` 10.0.2 fails restore locally, so the builds and tests ran with `-p:NuGetAudit=false`. That is the environment, not this change.
- **Not exercised in Dataverse.** The v1 column write and a Start node `arguments` declaration have not been tried against dev Dataverse; no playbook declares arguments yet.
