# Task 407 (Notify and Email-draft outcomes): design escalation

> 2026-12-11. The 407 agent stopped at the POML's own trigger: "If no draft-only capability exists in the Communication engine, STOP and escalate." No code was written. This note lists the open decisions, the main session's proposals and who rules on each.

## What is missing in the code

1. **No draft capability the engine can call.** `CommunicationService` has no draft mode. The only draft writer is `Services/Ai/Handlers/EmailDraftToolHandler.cs`, an AI tool handler that runs on behalf of the signed-in user (OBO). The engine runs app-only, and ADR-013 keeps Communication code from depending on AI types.
2. **No closed map from roles to recipients.** Rule content uses `RESPONSIBLE_ATTORNEY`, `CLIENT_CONTACT`, `ANNUITY_TEAM` and `DOCKETING_TEAM`. Task 421's map (the six assignee columns) is not built, and team roles have no source.
3. **The outbox cannot dedupe.** `OutboxService.WriteAsync` takes no dedupe key, and there is no intent-key column. `NotificationKind` is a closed set owned by the notification spine (messaging-communication-app-r4) and has no rules-notice kind.
4. **Draft details are undecided:** who the draft is for and who owns it; whether the template is an id or a code; which record it is filed under; and which `External` values still allow a draft.

## Proposals (main session)

- **P1, recipients: a closed map, built once in 421, reused by 407.** Person roles resolve from the six assignee columns on the record or its core ancestor (no related hops, per the 421 review).
  - **Team roles** (`ANNUITY_TEAM`, `DOCKETING_TEAM`) are **not resolved in R1**: they raise a diagnostic and produce no outcome, until a team-source decision exists.
- **P2, trimming.** Every recipient must hold Read on the record, checked as the app for that principal (`RetrievePrincipalAccess`). A recipient without it is dropped with a diagnostic, and nothing names the record to them.
- **P3, dedupe without a schema change.** Reuse the executor's atomic claim (the D7 claim-only row with `sprk_intentkey`):
  - claim first, then enqueue;
  - a re-delivery that finds the claim re-checks for the outbox item and enqueues only when it is missing. This needs a lookup by source and kind. If the outbox cannot look that up, a dedupe column is the alternative (spine owner).
- **P4, the notification kind.** Add one `NotificationKind.RulesNotice` with an ids-only envelope (record id, rule key, outcome kind), and no record text. **The spine owner (messaging-r4) rules on this.**
- **P5, drafts.**
  - A new narrow system-principal create of `sprk_communication` in Draft status, through `RecordCreationService` (a kind of its own, with an ArchTest pinning its caller to the 407 handler).
  - The draft is **for, and owned by, the resolved person recipient's principal**: the responsible attorney, never a team or the app. Team-role drafts are not produced in R1.
  - Filed under the outcome's target record. No send path exists or is wired; an ArchTest asserts the handler never references a send API.
  - Template: the rule's `template` is a code, resolved to an id through a closed content map. An unknown code gives a diagnostic and no draft.
  - `External = true` drafts are allowed (still drafts). **uac-r2 rules on the identity and ownership; the communication owner rules on the Draft-status create.**
- **Split once ruled:**
  - **407a:** recipient resolver use, plus Notify (kind, envelope, dedupe).
  - **407b:** the email draft. It depends on 421's map; 421 goes first, or 407a builds the map as 421's first slice.

## Status

407 is **blocked on rulings** from three places: uac-r2 (P2, P5 identity), the messaging-r4 spine owner (P3 lookup or column, P4 kind), and the 421 ordering. Nothing is built.
## uac-r2 rulings (2026-12-11)

- **P2: accepted, with one change.** Use the existing `NotificationRecipientAccess.CheckAsync`, the recipient question IP's wizard gate uses: eligibility, externals, the Restricted rule, the secure family, Read for that principal. Do not hand-roll `RetrievePrincipalAccess`.
  - Only Allowed delivers. Denied, NotKnown or a fault drops the recipient with an ids-only diagnostic.
  - It is asked fresh at delivery time.
  - Roles come only from 421's closed map, with no related hops. Teams are not resolved in R1.
- **P5: person ownership is accepted, through the resolver.**
  1. **Owner.** `ForRow(sprk_communication, target, callerSystemUserId: recipient)`, asked through `RecordCreationService` under the new narrow kind.
     - A secure family's answer wins, so the draft is never person-owned there.
     - A refusal means no draft and a diagnostic.
     - No owner logic lives in the handler.
  2. **Re-check.** P2 is asked again immediately before the create.
  3. **Template merge.** It uses only the target's own columns, from a closed list pinned in a test: no field-secured columns, nothing from related records or documents.
  4. **No send.** There is no send path, and an ArchTest asserts it. The To address is only the resolved person's own; the draft cannot be addressed outward.
  5. **Writer-only.** Any engine stamps on the draft are writer-only.
  6. **ArchTest.** The new kind's caller is pinned to the 407 handler, with must-fire and must-not-fire controls.
  - The code gets two uac-r2 passes.
- **Consequence to confirm before 407b builds.** Because of P5.4 plus P2's eligibility, an R1 email draft is addressed only to an internal person, for example the responsible attorney. It works as a prepared email they can forward or edit; it is not a draft to the client.
  - So `CLIENT_CONTACT` as the To of a draft is out of scope in R1.
  - If the rules content expects client-addressed drafts, that is a scope question for the owner. Check the content library's use of Email outcomes with `CLIENT_CONTACT` first.
- **Still waiting:** messaging-r4 on P3 (dedupe) and P4 (notification kind).
## messaging-r4's answer and main-session decisions on P3, P4 and P5 (2026-12-11)

messaging-r4 does not own the spine. `NotificationKind` and `OutboxService` belong to `spaarke-notification-spine-r1`, which has no live session (initialized 2026-07-20). So the main session decides. The spine's own rules are kept, and the diff goes to uac-r2 and to the PR's reviewers as a cross-project change, announced in the PR.
- **P4: add `RulesNotice`.** The server enum and its fail-closed wire converter change together. The client mirror `src/client/shared/Spaarke.Notifications/src/types.ts` gains the kind, and every switch over the union gains a case or a default (find them by grepping `document-index-failed`). The envelope is ids only (NFR-02/03).
- **P3: dedupe with a deterministic outbox row id, no schema change.**
  - `OutboxService.WriteAsync` gains an optional caller-supplied row id. The engine passes a deterministic Guid from the intent key, built like `RunRecorder.RunIdFor`.
  - A second create with the same id fails as a duplicate. That is atomic even between two concurrent re-deliveries, which a check-then-enqueue lookup is not.
  - The duplicate is treated as already delivered.
- **P5: the draft is filed under the target record** (as proposed), so E1 (an unfiled communication keeps its creator) is not touched. `sprk_communicationtype` is Email, never Message, so thread and Direct logic leave it alone.
- **Still blocking 407:** 421's closed recipient map. 407a (Notify) can build the kind, the dedupe and the handler against 421's interface once 421's map contract is fixed.
## uac-r2 conditions on P3 and on 411 (2026-12-11)

- **P3:** the deterministic outbox id is derived from the intent key AND the recipient, so one recipient's row never suppresses another's.
  - `sprk_notificationoutbox` must be writer-only, or a guessed id could silence a notice: `CreatedOnlyByItsWriter` and refused on every generic create and upsert path.
  - **Today it has no `RecordTableRules` entry** (grep: none; `OutboxService.cs:56` names the table). 407a adds the registration, with must-fire tests on the generic create, the chat create tool, the Create Record node and upsert. It also checks how the generic paths treat an unregistered table.
- **411:** an invalid or unknown `sprk_officetimezone` fails closed for that row: a diagnostic, and no miss. It never falls back to UTC or the server zone. Must-fire test.
## Outbox forgery check on DEV (2026-12-11, read-only, no identities recorded)

- **Count:** two person-created `sprk_notificationoutbox` rows (of 481), both kind `suggestion`, created 2026-07-23 by one user. One is self-addressed and was dismissed the same day. The other is addressed to another user and was never dismissed or delivered.
- **Neither can reach anyone now.** Both have `sprk_expiresat` = 2026-07-29, and the inbox read (`OutboxService.GetPendingAsync`, owner + not dismissed + not expired) drops expired rows. There is no other reader (`NotificationsEndpoints` only).
- **Disposal:** both rows are left untouched; removal is the owner's call. Tracked under #4168.
