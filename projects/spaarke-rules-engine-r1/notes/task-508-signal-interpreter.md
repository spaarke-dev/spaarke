# Task 508 - AI signal interpreter facade and checks (FR-33)

Nothing deployed; no live Dataverse, Azure or model call was made. Rigor FULL, model tier opus. The session's effort was below the task's `high`.

## 1. What was built

| File | Role |
|---|---|
| `Services/Ai/PublicContracts/IDocketSignalInterpreter.cs` | The facade contract and its types. Internal, because the band and the gate are internal to the BFF and every caller lives in it |
| `.../DocketSignalInterpreter.cs` | Runs DOCKET-INTERPRET through the ADR-043 spine and keeps what the checks confirm |
| `.../NullDocketSignalInterpreter.cs` | ADR-032 Null-Object: Unresolved for any input, never throws |
| `.../DocketActionCall.cs` | The resolve, tier check and run path plus the input nodes, taken out of `DocketExtractionAi` (506) so both facades share one |
| `Services/Rules/Intake/Interpreter/PostChecks.cs` | The pure checks and their codes |
| `Services/Rules/Intake/Interpreter/InterpretationContext.cs` | Pure: the closed candidate list from the signal map, and the prior from the projected timeline |
| `Services/Rules/Intake/Interpreter/DocketInterpreterOptions.cs` | Section `Rules:Interpreter`: `Enabled` (false), `PinnedModelTier` (Fast), `MaxSourceCharacters` (60,000), `MaxBaseDateAgeDays` (365), `HighThresholds` (none) |
| `Infrastructure/DI/RulesModule.Interpreter.cs` | Registration; off resolves the Null-Object and builds no AI service |
| `Services/Rules/Intake/Gate/CandidateGate.cs` | The score rule is now `AiScoreReason`, read by the gate and by the interpreter's result |

## 2. Decisions

- **D-508-1 The escalation trigger does not fire.** The closed code list reaches the Action as Input data, and the facade refuses any other code after the call (the 507 design). A per-call enum in the output schema was not added: it would not replace the check.
- **D-508-2 Every real result is red until task 509.** Yellow needs the token probability of the chosen code. The spine does not return it, and 509's contract says to add that read first. The band rule is built and tested for any score; the facade passes none. The model's own `confidence` is never read.
- **D-508-3 An Action the projection does not expect is red** (FR-33), beside the task's "projected plan non-empty" check. Expected means: a next step's Action, the trigger of a projected item, or an expected Action whose estimated date has passed without a record. A recorded Action that triggers a projected item is not expected again; a milestone the projection still starts from (its date is on the right, its Action is not recorded) is. An overdue expectation alone counts as a plan.
- **D-508-4 A quote found in more than one part is red.** This is the 507 constraint taken literally ("verbatim in exactly one input part"). An email whose subject repeats the body's title will meet it. It is safe (a person classifies the item), but 509 should measure how often it happens and whether to relax it.
- **D-508-5 The right's office number is sent only when the item prints it**, so the prompt holds no identifier the notice does not carry. An expected code outside the candidates is not sent either.
- **D-508-6 The number must match in digits and in kind.** A right without numbers stays red: nothing ties the item to it.
- **D-508-7 Plausible dates.** The base date is on or before receipt and at most 365 days before it (configurable); a date fact lies within 50 years of receipt. `ReceivedOn` is a calendar date where the office is, supplied by the caller.
- **D-508-8 Candidates.** Unresolved signal: every entry in force whose scope covers the right (today 22 codes for a US patent, 126 for an EP patent). Ambiguous: only the tied entries, including the one the resolver returned. Resolved: none, because the interpreter does not run.

## 3. Left to other tasks

- 509: token probability, thresholds, the EP list size and D-508-4. `HighThresholds` is read from configuration; 509 plans a content file and decides how it reaches this setting.
- 510 (`DualPathVerifier`): stated against computed response period. 500: already recorded (the claim key).
- 511: calls the facade. Design 9.0a shows the top 3 candidates for a middling score; the Action returns one.
- 710: creates the Action row, the Binding row and the `ConsumerTypes` constant in one step, then the flag, on the owner's OK.

## 4. Placement and justification (CLAUDE.md sections 10 and 11, `.claude/constraints/bff-extensions.md`)

In the BFF: the AI call must go through a PublicContracts facade and the ADR-043 spine, which exist only there; the checks sit beside the gate that uses their result. No endpoint, package, table or background work.

- **Existing:** `IDocketExtractionAi` extracts fields for a known Action type; `AiClassificationRung` classifies communications.
- **Extension:** neither chooses an Action type from a closed list or abstains; what they share (call path, parser, quote verifier) is reused.
- **Cost of doing nothing:** notices the signal map cannot place stay fully manual (FR-33).

## 5. Verification

- **Tests:** `Services.Rules.Interpreter`, `.Extraction` and `.Intake`: 381 passed, 0 failed, 0 skipped. The complete unit suite is left to CI.
- **Publish size** (fresh worktrees, `Compress-Archive -CompressionLevel Optimal`): master `54e9bd477f` 44.18 MB, branch 44.20 MB, +0.02 MB, 185 files each. Measured before the review fixes, which add no file to the publish.
- **Packages:** none changed; `dotnet list package --vulnerable --include-transitive` reports none.

## 6. Review (one independent pass)

Fixed: an overdue expectation alone now counts as a projected plan; the number-kind check, the failure codes and the candidate scope (against the real resolver) now have tests that reach them; the shared call builds its input after the tier check, as 506 did.

Known limits:

- The Null-Object answers quietly, as 506's does; ADR-032 prefers an error for a query service. NFR-09 and the task ask for Unresolved, and the result carries `rules.interpreter.disabled`.
- Action type codes hold dots, so thresholds may not survive environment-variable settings. That leaves the type red-only; 509 settles where thresholds live.
- "Printed in the item" is a digit match over the text, so a short office number may match by coincidence and be sent.
- Candidates ignore the signal's source, so the list can be wider than the resolver's, never narrower.
- `Rules:*` settings are not documented in `appsettings.template.json`, for this and every earlier rules flag.
