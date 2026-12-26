# Hand-over: IP fact contract v1.0.0 for the rules engine session (2026-12-07)

From `spaarke-ip-module-r1`, task 003. **Operator: relay this to the `spaarke-rules-engine-r1` session.** The IP session does not edit the rules engine worktree.

- **Contract**: `projects/spaarke-ip-module-r1/notes/ip-fact-contract-v1.md` on branch `work/spaarke-ip-module-r1` (worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`). The file is not committed until the IP main session commits it.
- **Version**: 1.0.0, a draft for agreement. Its header has an open "Agreed by rules engine session" line, and its §7 change log has an open "Agreed" cell. Fill both in when you accept it, and keep a copy in your project's notes (spec Success Criterion 9: "the contract document is in both projects").
- **Built from**: IP design v0.4.1 §11 / §11.1, spec FR-21 / FR-23, and your design v0.5.2 (§5.3, §6.7, §8.6–8.8, §14.1).

## What it fixes
1. **Fact read model** `IpRightFacts` (§1): filing-type code plus the hidden route, kind and subtype codes; office ST.3 code, treaty codes and class/design limits; lifecycle, stage and closed reason; dates, including the designation date, the current-term expiry and the next renewal date; entity size, mark form, kind of mark, language and claims count; classes with per-class filing basis; design items; parent with its filing type and dates; designations; links in both directions with their flags; current ownership; annuity provider; family and client; normalised numbers. Ids, codes, dates, counts and flags only (ADR-015). GUIDs are bare and lowercase (ADR-044).
2. **Creating-Action raise** (§2): on create (any lifecycle) and on Planned → Pending, after commit. Payload: right, family, filing type, purpose key, parent, base date, Decision Record id, idempotency key. With no engine registered it does nothing, and the create never errors. Imports do not trigger it.
3. **Engine writes through the BFF only** (§3): W1 tasks regarding the right (the BFF stamps the family); W2 a Confirm-gated stage change (the BFF derives the lifecycle); W3 `CycleSchedule` output for the **next period only** (row + two tasks + the right's next renewal date in one operation; at most one open period per right and design item); W4 the completion Action → next period through the same W3 operation, **anchored on the asset date (term expiry)**.

## Open questions for you and the owner (contract §8)
- OQ-1 How the engine is called: an in-process interface, jobs or HTTP. Also the raise's delivery guarantee and the batch fact read.
- OQ-2 The engine caller identity and authorization for writes and reads (security; owner).
- OQ-3 Who writes the right's current-term expiry on `…RENEWAL.FILED`. Your §8.8 has a `FieldDerivation` do it; IP §11.1 names only the stage as engine-written. Also its gate.
- OQ-4 The creating-Action type codes: generic codes plus purpose, or one code per purpose.
- OQ-5 Which completion starts the next period. Your design §5.3 says the pay/abandon decision on the instruction task; your §8.8 and spec FR-07 say the renewal task (`TM.RENEWAL` → `TM.RENEWAL.FILED`). Also how the renewal row's pipeline relates to those closes.
- OQ-6 Where the provider-managed / engine-managed scope settings live, and what "monitor only" writes.
- OQ-7 Onboarding's `sprk_importbatch` / `source = migration` on IP tables, raise suppression for imports, and the `IRecordInvariant<T>` registry for the W2/W3 invariants in the bulk docket-build path.
- OQ-8 A renewal row on recalculation or undo (update or supersede, cancelled state), and the §7.3 stamp columns on `sprk_iprenewal`.
- OQ-9 Your spec FR-08 checks filing-type, route, kind, subtype and link-type codes. Should stage and closed-reason codes (used by `FieldDerivation`) be checked too?

Reply through the shared side-session notes folder, or ask the operator to relay.

## Update 2026-12-07: contract v1.1.0 (Helios review R-01..R-04 adopted)

- Identity key: office + IP type + identity number + identity discriminator (`BASE`, `UP`, `C09`/`D3`, `R2`; never null). Numberless (Planned) rights are not keyed.
- New stage National phase; seven route-completed closed reasons (National Phase Filed, PCT Filed, Non-Provisional Filed, Validations Filed, Not Filed, Stop Prosecution, No Request for Exam).
- Planned-right facts: approver, approval date, batch, target date, not-filed outcome.
- Wizard retries keyed on the run (run id + parent + purpose + office [+ class/design] [+ ordinal]); duplicate check refuses PCT/regional phase, validation and unitary duplicates and warns on the rest.

