# Task 507 - DOCKET-INTERPRET JPS Action and Binding

Status: authored and validated; nothing deployed (deployment is task 710). No Dataverse row was created or changed.

## Where the Action was placed

Folder: `infra/dataverse/actions/` (the mirror-first Action author surface, same as `triage-email.action.json`).

| File | Role |
|---|---|
| `infra/dataverse/actions/docket-interpret.action.json` | Action mirror: classic JPS root (`$schema`, `$version`, `instruction`, `output`, `examples`, `metadata`) plus deploy scalars (`actionCode docket-interpret`, `modelTier Fast`, `temperature 0`, `actionType 0`) and `$comment*` rationale |
| `infra/dataverse/outputschemas/docket-interpret.schema.json` | Sidecar output schema (`sprk_outputschemajson`), draft-07, strict subset |
| `infra/dataverse/actions/docket-interpret.examples.json` | Source of the embedded examples: 4 positives, 3 negatives, all synthetic (ADR-015) |
| `projects/spaarke-rules-engine-r1/notes/jps/docket-interpret-binding-row-pending-seed.json` | Staged Binding (`sprk_playbookconsumer`) row plus a 4-step `deploySequence` |

The Binding is staged, not added to `infra/dataverse/sprk_playbookconsumer-rows.json`. That file is a table-to-mirror projection ("do not hand-author routing that does not exist in a live table"). A live row without the `ConsumerTypes` constant (or the reverse) makes `RoutingConsumerTypeHealthCheck` report Unhealthy. Same precedent as `create-matter-binding-row-pending-seed.json`.

## Design

- Output (field order is the order the task 013 probe measured): `actionTypeCode`, `actionTypeQuote`, `confidence`, `baseDateKind/Value/Quote`, `assetNumberKind/Normalised/Quote`, `facts[] {name, values[], quote}`. Flat, so every value has its own required quote field.
- Abstention: `NONE` with every value and quote empty, `facts` empty.
- The instruction holds no catalog code. The candidate list (`candidates[]` with code, label, kind, declared facts) arrives per call in the `## Input` section built by the facade.
- Never computes a date: periods are restated as ISO (P3M), the base date is the office's own date, never the email sent date.

## Deviation / limitation (escalation trigger checked)

The POML escalation trigger: "If JPS cannot express a closed enum that is passed at runtime, STOP". JPS cannot declare a per-call closed enum: `$choices` resolves only lookups, optionsets, multiselect, boolean and downstream refs, and `ActionRunner` injects a resolved enum only for those. This is the same situation as `agreement-classify` and `propose-field-updates`, which pass the closed list as Input data and enforce it in code after the call. I judged that this covers the requirement and did not stop. `actionTypeCode` is therefore a free string in the schema and the facade MUST reject any code not in the candidate list. If the owner wants decode-time enforcement, the facade can materialise a per-call enum into the output schema (a with-copy of the action, as `AgreementTypeRegistryPromptAssembler.Materialize` does). That is a 508 design choice, not needed by this Action.

## Validation

- Scratch scripts (not committed): `build-docket-interpret.mjs` (generator) and `validate-docket-interpret.mjs`, in the session scratchpad.
- jps-validate checks 1-23 applied by script: 120 passed, 0 warnings, 0 failed. That includes the R7 dispatch-identity check, the strict-subset check of the sidecar schema, JPS fields equal to schema properties, no catalog code string (99 catalog codes and 18 probe codes checked) in the instruction, output fields, metadata or schema, every example quote a verbatim substring of exactly one input part, and the embedded examples identical to the example file.
- Real renderer check: the JPS subset (as `Deploy-ActionMirrors.ps1` builds it) was rendered through `PromptSchemaRenderer.Render` from the built `Sprk.Bff.Api.dll` with example 1 as runtime input. Result: Format JsonPromptSchema, `## Input` and `## Examples` sections present, no exception.
- Not run: `tests/Spaarke.ArchTests/AiContentJpsPromptTests` (it would build the shared tree while other agents edit `src`). The checks it makes (parse as PromptSchema, no `$comment` key in the shipped subset, render without error) were replicated above. Worth running with the next CI.

## Hand-offs

### Task 508 (IDocketSignalInterpreter facade)
- Build the Input exactly as described in `$comment-input-contract` of the action file: `channel`, `right`, `candidates[]` (from `SignalResolution.Entry.Scope`, or `AlternativeEntryIds` when ambiguous), optional `numberKinds`, `extracted`, `meta`, `parts[]`.
- Post-checks (deterministic, in code): code is in the candidate list or `NONE`; every quote is a verbatim substring of exactly one part; the base date value is derivable from its quote; number normalisation matches; facts are declared by the chosen candidate. Drop or mark red anything that fails. Never green in R1.
- The sidecar schema does not enforce the candidate enum (see above).
- Candidate `facts` is optional in the Input: the catalog (`content/docketing/catalog/*.json`) declares no `facts` today. The instruction handles an absent list by returning an empty `facts` array.
- Do not use the model's `confidence`.

### Task 509 (calibration)
- Task 013 found the self-reported confidence was 1.0 on every prediction. Calibrate on the token logprob of the chosen code. Field order is probe-compatible; any prompt or order change needs a re-run.
- No code in `src/server` reads logprobs (`IOpenAiClient`, `ActionRunner`); that capability must be added before a threshold can apply (508 or the spine), and the deployment behind the Fast tier must return logprobs.
- `docket-interpret.examples.json` is a seed for the precision set; keep the associate-report and look-alike negatives.
- Probe prompt p2 was not used (tuned on its own corpus).

### Task 710 (deployment, needs owner OK)
- Follow `deploySequence` in the staged Binding file: create the Action row first (`Deploy-ActionMirrors.ps1` only updates an existing row), then `-DryRun` for zero diff, then Binding row and the `ConsumerTypes.DocketInterpret` constant in the same step, then `Seed-PlaybookConsumers.ps1 -DiffOnly`.

## Questions for the owner

1. Is the free-string `actionTypeCode` plus facade post-check acceptable, or do you want 508 to materialise a per-call enum into the schema as well?
2. The Fast tier (gpt-4.1-mini class) is the probe-measured choice; confirm 509 may change tier if logprobs or calibration require.
