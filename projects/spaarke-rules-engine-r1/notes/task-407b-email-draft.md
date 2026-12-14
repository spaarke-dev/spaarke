# Task 407b: the Email-draft outcome (design escalation, no code)

Part B of task 407 (`tasks/407-notify-email-draft-outcomes.poml`). Branch `work/spaarke-rules-engine-r1-t407b`, based on the rules branch at 3ffe04c308 (master plus 407a). 2026-12-13.

**Status: stopped before code, under the brief's rule "if the design conflicts with the standing rules, or needs a decision the brief does not answer, stop and report".** Nothing under `src/` or `tests/` was changed.

## What already exists and can be reused (no decision needed)

| Need | Existing piece | Notes |
|---|---|---|
| The handler slot | `IOutcomeHandler`, closed registry (402) | `CanDraft = true`. The executor calls `ApplyAsync(…, Draft)` only at a Draft gate. A Manual gate becomes a review item and the handler is never called (`PlanExecutor.ModeOf`). `OutcomePlan.Validate` refuses Auto and Confirm for EmailDraft. |
| Recipient | `NotifyRecipients.ResolveAsync` and `ContactUserRepresentation` (407a) | Closed 421 role map. `assignedToExternal` is skipped. Exactly one enabled systemuser is required. `CLIENT_CONTACT` is not in the map, so it gives `role_not_in_map`. |
| Gates | 407a's order | Resolve, then the already-delivered lookup, then the external skip (`IsExternalOrUnresolvableAsync`), then `CheckAsync` on the target through `NotificationRecipientAccessLease`. Coded drops, transient faults retried with `FinalDelivery`. |
| The create | `RecordCreationService.CreateAsync` with `RecordCreationPrincipal.ForSystem()` and `PreChosenId` | Same column contract as `EmailDraftToolHandler` (lines 1018-1070): `sprk_name`, `statuscode` = Draft (1), `statecode` 0, `sprk_communicationtype` = Email, `sprk_direction` = Outgoing, `sprk_bodyformat`, `sprk_to`, `sprk_subject`, `sprk_body`, `sprk_sentby`, regarding. `sprk_communication` has no `PreWriteRules`, so a system create filed under a record is not refused today. |
| No send | — | No server path sends a Draft row by status. A grep for `CommunicationStatus.Draft/Queued` finds no job that picks rows up by status. Sending stays the user's action in the composer. An ArchTest can pin that the handler names no `ICommunicationService`, `EmailChannelSender` or Graph send type. |
| Dedupe | `PreChosenId` | A deterministic id from (intent, recipient), built like `NotifyHandler.OutboxRowIdFor`. On a non-engine route, a duplicate primary key propagates from `RecordCreationService` (NFR-03), and the handler would classify it as delivered. |

## Decisions needed (blocking)

### D1. Where the subject and body come from (blocking; owner and uac-r2)

- **What the intent carries.** `EmailDraftIntent` carries only a `Template` code. P5 says the code is resolved "through a closed content map", and P5.3 says the merge uses only the target's own columns, from a closed list pinned in a test.
- **No such map exists.**
  - `content/docketing/` has no Email outcome in `rules/` or `drafts/`. The only ones are the schema examples `schema/examples/rule.valid.notice.json` (`PAT-GRANT-CLIENT` to `CLIENT_CONTACT`, `external: true`) and `rule.invalid.external-email-auto.json`.
  - The code has no template map either.
- **The only renderer does not fit.** `IEmailTemplateService` (`Services/Ai/Delivery`) renders a Dataverse `template` row by id. Its `{!entity:attribute;fallback}` tokens can name any column, which is against P5.3. It also sits in the AI namespace, and ADR-013 keeps the rules handler out of it.
- **Options:**
  - **(a) No merge in R1.** The subject is fixed text plus the template code. The body is fixed text naming the rule key and the target record's link. The person writes the rest. The draft shows no record content beyond the one record already checked. Nothing new is added to the content surface. **Recommended**, because no content uses Email yet.
  - **(b) A closed map in the repo.** `content/docketing/email-templates/*.json` maps each code to a subject and body whose tokens come only from a pinned column list per target table. This needs a loader, validator and content CI. It is a new content surface (§11), and the owner must supply the legal text.
  - **(c) Dataverse `template` rows by unique name, rendered by a new restricted renderer.** This adds environment data and a second renderer.

### D2. The P5 owner: who owns the draft (uac-r2)

- **What P5 says.** The draft is "for, and owned by, the resolved person", through `ForRow(sprk_communication, target, callerSystemUserId: recipient)`.
- **What the resolver actually answers.** A communication FILED under a matter, project or work assignment is owned record-first by the target's business-unit team, or by the Secure team. It is not owned by the person; `EmailDraftToolHandler`'s filed drafts are team-owned the same way. `callerSystemUserId` only matters for an unfiled row, and the engine's draft is always filed.
- **The consequence.** The resolver's answer is a team-owned draft that the target's business unit can see. That is the E1 concern in reverse: one person's prepared email is visible to the whole team.
- **Ruling needed.** Accept team ownership ("no owner logic in the handler"), or decide otherwise.
- **`RequestedBy` / `sprk_createdbyperson`.** Proposed: none, because no person started the chain (uac-r2 absent-record rule 2). `sprk_sentby` (the "for" person) is the recipient.

### D3. A planted row at the deterministic id silences the draft (uac-r2; security)

- **The difference from the outbox.** The 407a outbox is writer-only (#4168), so a row found at the deterministic id is trusted. `sprk_communication` cannot be writer-only, because users create communications.
- **The attack.** A core user who can compute the id can create a row there first, by a direct Dataverse Web API create with a chosen id. The id hashes (source Action, rule key, version, member key) and the recipient. The engine's create then fails as a duplicate, or the lookup finds the row, and the draft is silently treated as delivered.
- **Proposal.** Both the lookup and the duplicate catch read the row app-only. They treat it as delivered only when `createdby` is the BFF application user and `sprk_sentby` is the recipient. Dataverse sets `createdby`, and a caller cannot forge it. Any other row gives a coded drop (`rules.email.id_taken`) plus a warning with ids only.
- **Tests.** One must-fire: a user-created row at the id is not treated as delivered. One must-not-fire: the engine's own row is treated as delivered.

### D4. The narrow RecordCreationService kind (P5.1, P5.6) (uac-r2; write-path owners)

- **Fact.** Today a system-principal create of `sprk_communication` is allowed, and the only `ForSystem()` caller is `EngineEventCreator`.
- **Option (a).** A typed `RecordCreationRequest` field (the `EngineRoute` precedent) that only the 407b handler sets. A system create of `sprk_communication` without it is refused, and an ArchTest pins the setter, with must-fire and must-not-fire controls. This changes `RecordCreationService`, a hot path shared with unified-access-control-r2 and field-mapping.
- **Option (b).** No service change. Only an ArchTest that pins `ForSystem()` callers creating `sprk_communication` to the handler.
- **Ruling needed.** P5 says "new narrow kind", which reads as (a). Confirm that the refusal for every other caller is wanted.

### D5. `External = true` intents (owner)

- **The conflict.** P5 said "External = true drafts are allowed (still drafts)". The standing rule says no communication for external users, and a draft is addressed only to the resolved internal person.
- **Proposal.** Refuse `External = true` with a coded drop (`rules.email.external_intent`). The content meant an email to an outside party, and an internal draft would misrepresent it.
- **Alternative.** Ignore the flag and draft to the internal role.
- **Answer to P5's "check the content first".** The content library has no Email outcomes, so no client-addressed drafts are expected today.

## Placement and §11 (restated for when it is built)

- **Placement.** The BFF (design 16.3, `.claude/constraints/bff-extensions.md`), next to the executor, `RecordCreationService` and 407a's recipient pipeline. No endpoint, package or background work. One DI line goes in `RulesModule.NotifyOutcomes.cs`.
- **§11.** (1) Existing: `RecordCreationService`, `EmailDraftToolHandler`'s column contract, and 407a's recipient pipeline. (2) Extension: the per-kind handler slot of the closed registry. (3) Cost of doing nothing: Email outcomes stay `HeldNoHandler` (FR-18).

## Gates

None run, because no code changed.

## Rulings received (2026-12-13)

- **D1 (owner): option (a).** Fixed text only. The subject is fixed text plus the template code. The body is fixed text with the rule key and a relative link to the target record. There is no record-field merge and no template renderer. **Any future field merge needs a new access review:** every merged field must be readable by every reader of the draft, and the draft is team-owned.
- **D2 (uac-r2, D-11):** the resolver's team owner stands, never a user. `sprk_sentby` is the recipient, and no requesting person is recorded. The recipient passes Notify's gates before the create.
- **D3 (uac-r2):** keep the deterministic id.
  - A found row, or a duplicate on create, counts as delivered only when `createdby` is the BFF app user AND `sprk_sentby` is the recipient.
  - Otherwise the result is the coded, counted drop `rules.email.id_taken`, and the planted row is left untouched.
  - A fault reading the row is also `id_taken`.
- **D4 (uac-r2): option (b).** `RecordCreationService` is not changed. A census ArchTest covers every code site that system-creates `sprk_communication`. Other pins: the generic Create and Update Record nodes cannot target `sprk_communication`; only the Draft status can be set; there is no send path.
- **D5 (owner 2026-12-13, changed during the session):** `External = true` is NOT a drop.
  - The draft goes to the internal person through the same gates.
  - It carries a fixed external marker: a subject prefix and a body line.
  - `sprk_to` is never written, and no external party identity appears anywhere.
  - `rules.email.external_intent` is withdrawn.
  - uac-r2 conditions: (1) no external identity in any column; (2) the same gates, create and owner as an internal draft; (3) no send path and no pre-approval, and no resolution of the external party. Each condition is to be tested.

## Blocking conflict found while building: D3 and D4 cannot both hold

`RecordCreationService` cannot take a deterministic id, and the reason is a deliberate guard (DI-183, #3356):
- **The create is an upsert.** Step 11 is an app-only PATCH by id (`IFieldMappingDataverseService.UpdateRecordFieldsAsync` sends `SendPatchAsJsonAsync` with no `If-None-Match`). Dataverse treats that as an upsert.
- **So the id parameter is fresh-only.** `RecordCreationRequest.PreChosenId` is typed `FreshRecordId`, which has a private constructor and only `FreshRecordId.Create()` (`Guid.NewGuid()`). Its documentation says a supplied existing id "would UPDATE that row (fields, owner, stamp) with no caller write check and still report Created".
- **The guard is pinned by a test:** `RecordCreationServicePipelineSeamTests.FreshRecordId_CanOnlyBeMadeByItsFactory_NeverFromAGuid_DI183`.
- **Consequences:**
  - A deterministic draft id needs a change to `RecordCreationService`, which D4 forbids. A reflection bypass of `FreshRecordId` would defeat the guard and is not used.
  - "A duplicate on create" never happens on this path. A row planted at the id would be written over (fields and owner), not refused. So the D3 rule "left untouched" can only be kept by reading the row first, and a plant between that read and the PATCH would still be overwritten.

Options for uac-r2 and the write-path owners:
- **(A) Allow a create-only id in `RecordCreationService`.** For example, a narrow typed id that sends `If-None-Match: *`, so a second create is a real duplicate (412) and never an upsert. Callers stay pinned by an ArchTest. This reverses D4 for one field, but it gives D3 exactly: an atomic dedupe and no overwrite. **Recommended.**
- **(B) Use a random id and dedupe by lookup.** Store the deterministic key in `sprk_correlationid`, and look it up with `createdby` = app AND `sprk_sentby` = recipient. This needs no service change. It is not atomic, so two concurrent deliveries can make two drafts. It is also weaker against tampering: a user who can edit an app-created communication's `sprk_correlationid` could suppress a draft.
- **(C) Create outside `RecordCreationService`.** Rejected (ADR-002, the one server create).

## State

- **Uncommitted draft.** `src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Notify/EmailDraftHandler.cs` is untracked and not built, and is not to be committed as it stands. It has:
  - the gates in 407a's order, with the D1 fixed text, the D2 create request, the D3 existing-row classification (`IsOurs`) and the D5 marker branch;
  - the transient-fault retry, and codes that fit 50 characters.
- **What is left.** The id strategy is marked BLOCKED. No DI registration, test or ArchTest is written yet, and no gate has run.
