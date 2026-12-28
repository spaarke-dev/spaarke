# Shared-change notice: task 010, `IAgreementAi` additive extension (2026-12-08)

To: intake-r1 (owner of `IAgreementAi`). Copy: consolidation-r1, acclerator-r1 (item 6).
Status: **proposal, no code written.** Task 010 step 2 requires your approval of the member list before coding (FR-02).
Branch: `work/specialist-legal-agents-contracts-r2`, on top of master with PR #3857 (Mutual v1.3 re-pin).

## Rule we hold ourselves to

With none of the new inputs set, the operand JSON, the Action used, the prompt and the plan are byte-identical to master. A snapshot test proves it, and your existing NDA tests run unchanged. Every new member is optional and appended after the existing ones. No existing member, default or order changes.

## 1. `AgreementEditPlanRequest`: five optional members

| Member | Type | Meaning |
|---|---|---|
| `ContractType` | `string?` | An `sprk_agreementtype` key (`nda`, `msa`, `dpa`, …) |
| `PartySide` | `string?` | The side the review is for. One of the ten position sides (`mutual`, `disclosing`, `receiving`, `customer`, `supplier`, `provider`, `licensor`, `licensee`, `controller`, `processor`) |
| `Positions` | `IReadOnlyList<AgentPosition>?` | The caller's compiled positions in force (`Services/Ai/AgentProfiles`, task 003). **Null means the pinned-standard path you have today** |
| `ProfileVersion` | `string?` | The compiled profile hash (`sha256:` + 64 hex). It goes into the plan's provenance line only |
| `ModelTier` | `AiModelTier?` | When set, it overrides the Action's tier for this one run (`action with { ModelTier = … }`). When null, the Action/Binding tier applies, as today |

**Refusal:** a request with `Positions` but no `ModelTier`, `ContractType` or `PartySide`, or with a position whose `OnBehalfOf` differs from `PartySide`, throws `AgreementAiException` with a new code, `InputIncomplete = "ai.agreement.input_incomplete"`. This happens before any Action is resolved or run (FR-03: never defaulted). The code is additive; your existing switch on the four codes is unaffected.

## 2. `AgreementEditPlan`: two optional members

| Member | Type | Meaning |
|---|---|---|
| `ReviewId` | `string?` | The server-issued review ref (`spk-rv-…`, task 012). **The facade never sets it.** The MCP review tool issues it and adds it with `plan with { ReviewId = … }`. On your path it is always null |
| `PositionOutcomes` | `IReadOnlyList<AgreementPositionOutcome>?` | Null on the pinned-standard path. On the positions path there is exactly one outcome per position in force |

New record: `AgreementPositionOutcome(string TopicId, string OnBehalfOf, string Outcome)`, with the codes in `AgreementPositionOutcomeCodes`:
- `meets`
- `meets_clause_absent` (FR-07)
- `deviates_edited`: a kept edit on the topic
- `deviates_refused`: only refused edits on the topic
- `deviates_unplaceable`: an unplaceable finding

The facade derives the three `deviates_*` codes from the plan. The model answers only `meets` or `meets_clause_absent` for untouched topics, in a new output member `outcomes`. If the outcomes do not cover the positions in force exactly, the result is `OutputInvalid`: it fails closed and nothing is guessed.

## 3. Positions path inside `AgreementAi` / `AgreementEditPlanAssembler`

- **Operand:** the operand gains `contract_type`, `side` and `positions` (`topic`, `position`), replacing `standard`/`topics`. These are written only on the positions path.
- **Topic check:** the assembler's topic check takes the topic-id set as a parameter, the positions' ids or `PinnedNdaStandard.TopicIds`. Today's call sites pass the pinned set, so behaviour is unchanged. This is a private/internal overload in `AgreementEditPlanAssembler.cs`, which is your file: additive, and listed here so you can see it.
- **`review_basis` on the positions path:** `{ playbook: null, version: <ProfileVersion>, source: "customer", side: <PartySide if mutual/disclosing/receiving, else omitted>, posture: "balanced" }`. See item 6.
- `StandardName` and `StandardVersion` become `"Attorney profile"` and `ProfileVersion`.

## 4. The Action: your choice, A or B

- **A. One Action, generalised.** `agreement-edit-plan` gets a conditional prompt paragraph ("when `positions` is present …") and optional input-schema members. The NDA operand stays identical, but the NDA **prompt bytes change**, so your NDA golden runs would need a re-check.
- **B. A sibling Action (recommended).** A new consumer type `agreement-position-plan` gets its own Action row. It shares the output schema plus the `outcomes` member and the same facade method. The `agreement-edit-plan` row, its prompt and its schemas stay **untouched**, so your path cannot drift. Cost: one `ConsumerTypes` key, one Binding row and one Action row (DEV row in task 040).

We recommend **B**: it is the only option where your NDA path is unchanged at the prompt level, not only at the operand level.

## 5. Replan, optional, your call

`ReplanRefusedEditsAsync` checks rewrite topics against `PinnedNdaStandard.TopicIds`, so a positions-path plan cannot be replanned today. Two options:
- **(a)** Give `AgreementReplanRequest` the same optional `Positions`, `ContractType`, `PartySide` and `ModelTier`.
- **(b)** Defer replan on the positions path to our task 020.

We lean towards (a), for parity. Tell us if you would rather keep replan NDA-only for now.

## 6. Cross-project dependency (acclerator-r1)

`edit-plan.schema.json` limits `review_basis.side` to `mutual | disclosing | receiving`. For MSA, DPA, licence and services sides we **omit** `side` (the schema allows that) until the accelerator decides whether to widen the enum. That decision is the accelerator's, not ours or yours.

## What we ask

1. Approve, or amend, the member list in sections 1–2.
2. Choose A or B (section 4), and (a) or (b) (section 5).
3. Confirm that `NullAgreementAi` needs no change beyond compiling. It throws `FeatureDisabledException` on every method today.

If you do not approve the member list, task 010 stops and goes to the owner with both shapes (POML escalation trigger).
