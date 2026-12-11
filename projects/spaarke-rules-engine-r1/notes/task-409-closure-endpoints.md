# Task 409: closure endpoints, design decisions (2026-12-11)

The first 409 executor (sonnet) stopped before writing any code. The POML names "the task 403 CloseTask handler" as the reference, but no such handler exists: CloseTask intents are still `HeldNoHandler` (Q-404-1 / Q-404-2). Only the decision logic (`ClosureGroupDecision` in `Services/Rules/Execution/Outcomes/Events/ClosureGroup.cs`) and the enqueue (`CompletionActionEnqueuer.RecordAsync`) exist. Q-404-1 proposed 409 as the home of the close write, and this note settles it.

## Split

- **409a: close and bulk close.** It runs now, and it builds the D1 writer extension.
- **409b: confirm.** It uses the same writer extension for the D2 confirm effect. It starts after 409a merges. Q-402-2 (whether a Pending `sprk_event` row is the right shape for a confirmation) is an open owner question. What is built today (the claim row is the Task) is the shape 409b confirms. If the owner answers Q-402-2 differently, 409b changes.

## D1: the close write (main session decision)

**Option 1 is adopted.**
- Add `EngineRunKind.Closure`.
- Add `CompletionOutcome`, status and closed-by members to `EngineEventUpdate`.
- One row-version-conditional SDK update writes, together:
  - the outcome (`sprk_completionoutcome`);
  - the status triple, through an SDK form of `EventStateColumns.AddStatus` (Q-404-2), with the status owner unchanged;
  - the closing person, in the field provenance.

  No closed-by column is added.
- Update the writer-caller and `EventStateWriteOwnerGuard` ArchTests with justified rows and must-fire controls.

**Status mapping:**
- Completed → statuscode Completed (659490002) plus `sprk_completeddate`.
- Every other outcome, and Closed by block → Closed (659490003), with no completed date. The precise outcome stays in `sprk_completionoutcome`.

**Not adopted:**
- Option 2 (the complete core, then the outcome) is not atomic.
- Option 3 (Completed only) weakens FR-07.

## D2: the confirm effect (409b)

**Option 1:**
- Add `EngineRunKind.Confirmation`.
- The route re-reads the run's stored plan, finds the intent by the row's `sprk_intentkey`, and applies the handler's columns plus `sprk_confirmationstate` Confirmed in one conditional update.
- A repeat is a 200 no-op. A run whose plan was not stored answers 409 `rules.closure.plan_not_stored`, failing closed.
- The interactive commit's run binding is respected: confirm acts on runs the engine recorded, never on a body-supplied plan.

## Smaller points (decided)

- **Route slot.** Use the existing empty slot `Api/Rules/RulesClosuresEndpoints.cs` (partial `RegisterClosuresRoutes`).
- **Design §8.7 rules in R1:**
  - refuse a future-dated completion (400);
  - refuse a `decision` member in bulk (400).
  - The Mandatory-member confirm rule is enforced only if the member's closure mode is stored somewhere today. If it is not, record it as a known limit and leave it unbuilt.
- **Bulk cap.** Default 200, from the module's options with a validated default. No new settings table.
- **UndoService Failed-run code (403).** Out of scope: 409 exposes no undo route. It is filed as a follow-up in the project's issue list.

## Authorization (all routes)

- Each route uses an ADR-008 endpoint filter that checks Write on the Task row as the CALLER (the `RecordRouteAccessAuthorizationFilter` pattern).
- No Read gives the uniform 404; Read without Write gives 403.
- A fault or timeout fails closed.
- Only internal callers are allowed (the 422 internal-caller filter is reused once 422 merges; until then, use the same check).
- The route ledger is updated.
- The diff goes to uac-r2 before merge.
