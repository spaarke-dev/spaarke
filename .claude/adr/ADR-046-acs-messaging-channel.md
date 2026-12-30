# ADR-046: Messaging Channel — Spaarke-Native Transport, First-Class Threads, Inbound Ingestor Seam (Concise)

> **Status**: Accepted — **Amended 2026-12-07 (A1, Path B): a Spaarke-native message channel replaces the ACS Chat transport.** File name kept for link stability.
> **Domain**: Communication (messaging channel over the ADR-045 seams) — native transport + first-class thread model
> **Last Updated**: 2026-12-07
> **Source projects**: `messaging-communication-app-r1` (original, 2026-07-16); `messaging-communication-app-r4` (A1: spec FR-14, task 021; owner Q5 2026-12-07; assessment `projects/messaging-communication-app-r4/notes/acs-transport-assessment.md`, owner-confirmed 2026-12-07)
> **Cross-references**: extends **ADR-045** (channel seams); **ADR-034** (open-thread membership); **ADR-024** (thread anchor); **ADR-007** (transcript/attachment archive); **ADR-015** (AI flags privilege, never decides); **ADR-047** (notification spine — the live-channel direction). A1 retires this ADR's ties to ADR-028 (ACS token minting), ADR-004/036 (Event Grid capture, membership reconcile) and ADR-027 (per-customer ACS resource).

---

## Context

ADR-045 established one communication platform: `sprk_communication` as the record, a normalized-envelope association engine, direction-symmetric enrichment, and **channel seams** (`ICommunicationChannelSender` / `ICommunicationArchiver`, dispatch by `sprk_communicationtype`). This ADR added **messaging as the second channel**, an **inbound** seam and a **first-class thread model**.

The 2026-07-16 decision used **Azure Communication Services (ACS) Chat** as the transport. **A1 (2026-12-07)** replaced it:
- Microsoft announced ACS Chat's retirement on 2026-09-23 (onboarding limited since 2026-10-23; the service ends **2028-09-30**; #3885).
- No user feature depends on ACS.
- Messages fail with a 500 where no ACS endpoint is configured (#3902).
- The Graph Teams chat APIs were rejected as a replacement: they need Teams licences, are Entra-only (no contacts), and would make native Teams chat a record.

**Dataverse is now both the record and the channel.**

---

## Decision

Messaging is a **provider on the ADR-045 process**, governed by these rules (as amended by A1):

1. **Spaarke-native channel / Dataverse-as-record.** A Message is sent by persisting it: the Message `ICommunicationChannelSender` transmits nothing and returns no provider ids. `SendMessageAsync` follows the same pipeline as `PostToRecordThreadAsync` ("same pipeline, no send"): persist `sprk_communication` (type=`Message`=100000004), thread, enrich, own, notify. `MessagingArchiver` stays as a channel-neutral transcript archive. *(A1 replaced "ACS-as-transport".)*
2. **No transport identity or token.** *(A1 retired the server-side ACS token minting.)* No ACS identities are created and no ACS tokens are minted. `sprk_communicationuserid` is history only.
3. **Inbound ingestor seam.** `ICommunicationChannelIngestor` stays as ADR-045's inbound seam for future channels (Teams/SMS, `messages-enhancements-r1`). **Message has no ingestor:** `MessagingIngestor`, the ACS Event Grid webhook and the `IncomingMessaging` job retire.
4. **Persist-on-send.** Outbound persists on send (ADR-045 rule 3) and enrichment is direction-symmetric. *(A1 retired the ACS message-id idempotent capture and echo dedupe for Message; `sprk_acsmessageid` is history only.)* A future inbound channel brings its own idempotency on its own provider id.
5. **First-class thread model (unchanged).** `sprk_communicationthread` + `sprk_communication.sprk_thread`, assigned by a direction-symmetric `IThreadResolver` (find-or-create) on both paths, for every channel. Email uses `sprk_inreplyto` ancestry. A Message uses the explicit `ThreadId` the client sends, else the Direct pair thread, else the native `MessagingThreadKeyStrategy` (no ACS id). The thread↔channel table `sprk_communicationchannelref` gets no Message rows; it stays as history and as an access table. Topologies: **record-anchored** and **1:1 direct**; email grouping is point-forward.
6. **Access = Dataverse record security, only.** Open-thread membership comes from `MembershipResolverService` (ADR-034); private threads use an explicit per-record sharing grant; 1:1 Direct threads use an explicit two-participant list. Privacy, internal-only and privilege are enforced by BFF query-filters, and the privacy switch is point-forward. AI may FLAG privilege, never decide it (ADR-015). *(A1 retired the ACS membership projection, its reconcile job and the sweep.)*
7. *(A1 retired the ACS retention rule and the per-customer ACS resource.)* Provisioning carries no ACS module and no `Microsoft.Communication` or `Microsoft.EventGrid` readiness entries.

**Transition (A1):** until r4 task 022 (native sender) and task 023 (ACS code removal) land, the existing ACS code is maintained as-is, but **no new ACS surface may be added**. Order and inventory: assessment §6.

---

## Constraints

### ✅ MUST

- **MUST** implement messaging over the ADR-045 seams and dispatch by `sprk_communicationtype`. A new channel MUST NOT change the engine, enrichment, regarding model, thread model or review surface.
- **MUST** persist every message as `sprk_communication`; Dataverse is the record (and, for Message, the channel).
- **MUST** derive open-thread membership from `MembershipResolverService` (ADR-034), with private threads via the existing per-record sharing grant.
- **MUST** extend the ADR-024 regarding family for thread anchoring, never a second regarding mechanism.
- **MUST** inject the central `TokenCredential` and canonical Dataverse interfaces (ADR-028), and keep enrichment and thread assignment best-effort and non-fatal.
- **MUST** measure BFF publish size on every BFF-touching task (ceiling ≤ 60 MB).
- **MUST** give any future inbound channel idempotent capture on its own provider message id, and a DLQ.

### ❌ MUST NOT

- **MUST NOT** use Dataverse/Power Apps Activities, OOB `email`/activity entities, or portal comments.
- **MUST NOT** capture native Teams chat (Graph chat/channel-message APIs). Teams participates later only as a *host*.
- **MUST NOT** add new ACS surface (SDK, client, identity, Event Grid, Bicep). ACS Chat retires on 2028-09-30.
- **MUST NOT** use `@azure/communication-chat` or `@azure/communication-react`. A live channel (push, typing, read receipts) uses Azure Web PubSub / SignalR or the notification spine (ADR-047), under its own ADR.
- **MUST NOT** let any channel's membership exceed Dataverse-derived access, and MUST NOT let AI decide privilege (flag only, ADR-015).
- **MUST NOT** build a messaging-only notification fabric; consume `spaarke-notification-spine` (ADR-047).
- **MUST NOT** `new` a credential or a `ConfidentialClientApplication` in the messaging stack (ADR-028).

---

## Consequences

- **Positive**:
  - Proves the ADR-045 abstraction and completes the inbound seam.
  - The thread model gives email *and* chat a queryable conversation home.
  - After A1, Messages work on every stamp with no extra Azure resource; the identity plane, Event Grid ingress, two jobs, two packages and a provisioning module go, and publish size drops by about 0.22 MB.
- **Cost / risk**:
  - Without a real-time transport, the UI polls, as it already did; a live channel is future work under its own ADR.
  - `Services/Communication/` is shared code, so thread targeting is pinned by r4's characterization tests (task 001).
  - Privacy and privilege enforcement remains the highest-risk surface and is gated by code-review and `adr-check`.
- **Coordination**: `Services/Communication/` is shared with the email projects; run `/conflict-check` before every BFF wave.

## ADR Tensions (per CLAUDE.md §6.5)

| ADR | Rule | Path | Resolution |
|---|---|---|---|
| **ADR-026** | Code Pages are default for new UI | **A — project-scoped exception** | R1's message surface is the OOB main form plus PCFs (mirrors email-r4's W4 pivot). The timeline PCF is form-bound, so it stays within ADR-006. |
| **ADR-045** | Outbound persistence pattern | **C — comply** | Persist-on-send plus direction-symmetric enrichment, per ADR-045 rule 3. |
| **ADR-046 itself** | Rule 1 "ACS-as-transport" and its dependents | **B — amendment (A1)** | ACS Chat retires; a Spaarke-native channel replaces it (`messaging-communication-app-r4`, 2026-12-07). |

## Related

| ADR | Relationship |
|---|---|
| ADR-045 (Communication architecture) | The spine this extends: sender/archiver seams; this ADR adds the ingestor seam and the thread model. ADR-045 needs no amendment for A1. |
| ADR-034 (User-record membership) | Open-thread membership derivation |
| ADR-024 (Regarding family) | Thread anchor; never a second regarding mechanism |
| ADR-007 (SpeFileStore) | Message transcript and attachment archive to SPE |
| ADR-015 (Privilege) | AI flags privilege, never decides |
| ADR-047 (Notification spine) | Push/notification fan-out; direction for any live channel |
| ADR-028 / ADR-004 / ADR-036 / ADR-052 / ADR-027 | Former ACS ties (token minting, Event Grid and reconcile jobs, per-customer ACS resource), retired by A1 |
| ADR-021/022/026/006/012 (Fluent v9 + PCF + Code Page) | Polling timeline component and PCF accessories on the OOB form (ADR-026 Path A) |
| ADR-029 / ADR-038 (Publish hygiene / Testing) | Publish-size tracking; ACS tests deleted or moved per ADR-038 in r4 task 023 |

## References

- Full ADR (rationale, alternatives, Amendment A1, revision log): `docs/adr/ADR-046-acs-messaging-channel.md`
- Sources: `projects/messaging-communication-app-r1/` (original); `projects/messaging-communication-app-r4/` (A1: `spec.md` FR-14, `notes/acs-transport-assessment.md`)
- Depends on: ADR-045 (`.claude/adr/ADR-045-communication-architecture.md`)
