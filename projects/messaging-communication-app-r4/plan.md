# Implementation Plan — messaging-communication-app-r4

> **Status**: Complete (2026-12-23). All four phases and their milestones are done; see [tasks/TASK-INDEX.md](tasks/TASK-INDEX.md).

## 1. Executive Summary

- **Purpose**: message attachments (owner request 2026-12-07, #3881) and the move off ACS Chat (#3885, owner Q5).
- **Scope**: spec.md §Scope. Filing (#3880) is word-add-in-r1's.
- **Estimated effort**: 14–20 days across 4 phases (attachments and transport can overlap after the assessment).

## 2. Architecture Context

- **Constraints**: ADR-045 (one send path, channel seams, enrichment both directions), ADR-046 (amended here, Path B), ADR-002
  (one write owner per invariant), ADR-007 (SpeFileStore), ADR-008 (endpoint filters), ADR-010, ADR-012 (Fluent v9, host-agnostic,
  React 16/17 for PCF), ADR-019, ADR-024, ADR-028, ADR-038, ADR-004/036/052. Binding: `.claude/constraints/bff-extensions.md`.
- **Stack**: .NET 10 BFF (`Sprk.Bff.Api`), React shared libs (`Spaarke.UI.Components`, `Spaarke.Communication.Components`), PCF
  `CommunicationConversationPanel`, Vite code page `sprk_communicationconversationpage`, SpaarkeAI code page, Bicep.
- **Integration points**: `POST /api/communications/send` (+ `CommunicationRecordAuthorizationFilter`), `/api/documents/{id}/preview-url`
  and `/open-links`, `MessageAttachmentMaterializer` (filing by word-add-in-r1), `DirectThreadAccessService`, notification spine.

## 3. Implementation Approach

- **Order**: Phase 1 BFF attachment foundations and Phase 2 client run first; Phase 3's assessment (020) runs in parallel and gates
  the rest of Phase 3 on the owner's confirmation. 004 (send path) and 022 (native sender) both edit `SendMessageAsync`: 022 starts
  after 004 merges.
- **Critical path**: 001 → 002 → 004 (merge waits on #3880) → 010 → 011/012/013 → 030; 020 → owner OK → 021 → 022 → 023/024 → 031 → 090.
- **External gates**: word-add-in-r1's #3880 on master (merge of 004); owner confirmation of 020; owner go for 031's Azure deletion;
  uac-r2 deploys and access reviews.

## 4. Phase Breakdown (WBS)

### Phase 1 — BFF attachment foundations
- **Objectives**: Message sends honour attachments with a defined outcome; wider communication allow-list; secure-source rule.
- **Deliverables**: 001 characterization tests (Message send, email attachment read); 002 shared check-and-read extracted from
  `DownloadAndBuildAttachmentsAsync`; 003 policy split + constants + equality test (FR-12); 004 pre-flight, materialize, outcomes,
  attachment-only body (FR-04–08 server; #3881); 005 secure-source rule + access tests (FR-09, NFR-01).
- **Inputs**: spec FR-04–09, FR-12; reuse scan. **Outputs**: BFF changes + tests. **Dependencies**: #3880 for 004's merge only.

### Phase 2 — Client (composer and hosts)
- **Objectives**: attach from computer and documents; open on receipt.
- **Deliverables**: 010 composer attach menu reusing `AttachmentList`/sources (FR-01–04, FR-07/08 client); 011 workspace widget wiring;
  012 PCF `ConversationModal` wiring; 013 conversation code page wiring (FR-10/11).
- **Inputs**: Phase 1 contracts (`attachmentsNotAttached`). **Outputs**: shared-lib + host changes, jest + UI tests.

### Phase 3 — Transport (ACS retirement)
- **Objectives**: messages without ACS; ACS removed.
- **Deliverables**: 020 assessment (FR-13, owner gate); 021 ADR-046 amendment (FR-14); 022 native sender (FR-15); 023 BFF ACS removal
  (FR-16 BFF); 024 provisioning ACS removal (FR-16 infra; provisioning-r1 review); 025 messages-enhancements-r1 cross-reference (FR-18).
- **Dependencies**: owner confirmation of 020 before 022–024; 004 merged before 022.

### Phase 4 — Deploy and UAT (deploys run by unified-access-control-r2)
- **Deliverables**: 030 attachments deploy request + UAT on dev (BFF, SpaarkeAi, code page; PCF zip for the owner); 031 native-channel
  deploy request + dev ACS resource removal with the owner's go (FR-17); 090 wrap-up.

## 5. Dependencies

- **External**: word-add-in-r1 (#3880, 158 helper signature); unified-access-control-r2 (deploys, access reviews, FR-09 wording);
  customer-provisioning-orchestration-r1 (024 review); the owner (020 confirmation, 031 go, PCF import).
- **Internal**: `Spaarke.UI.Components` build before code page and PCF; SpaarkeAi aliases shared libs to source.

## 6. Testing Strategy

- **Unit/seam (BFF)**: characterization first (001); send-path seam tests per FR-05/07 outcome; materializer call order (before
  `OwnDirectAfterContentAsync`); native sender with no ACS configured; ArchTests updated for removed ACS files.
- **Access**: must-fire / must-not-fire per FR-09 and NFR-01 (Direct pair, record reader, contact, secure container).
- **Client**: jest behaviour tests for the composer and host wiring; email composer tests stay green; `<ui-tests>` per host.
- **Acceptance**: UAT on dev after uac-r2's deploy (030, 031).

## 7. Acceptance Criteria

The README graduation criteria, each verified as spec.md §Success Criteria states.

## 8. Risk Register

| Risk | Mitigation |
|---|---|
| `CommunicationService.cs` is edited by several projects | `/conflict-check` before each BFF PR; serialize 004 → 022; rebase on word-add-in-r1's #3880 |
| #3880 slips and blocks 004's merge | Develop and review 004 in parallel; client attach button hidden until the BFF caller is live |
| Native sender breaks thread targeting without an ACS thread id | 020 maps `MessagingThreadKeyStrategy`; 001 characterization pins current thread behaviour |
| ACS removal deletes tests that guard live behaviour | ADR-038 reconciliation in 023 (maintain-class tests moved, not deleted) |
| Copying a secure document into a less protected thread | FR-09 rule, uac-r2 sign-off, must-fire tests |
| Widened types change the email gate | word-add-in-r1 told before 003 lands; email tests stay green |

## 9. Next Steps

None. Follow-ups are in [notes/defer-issues.md](notes/defer-issues.md).

## Discovered Resources

- **ADRs** (`.claude/adr/`): ADR-045, ADR-046, ADR-002, ADR-007, ADR-008, ADR-010, ADR-012, ADR-019, ADR-024, ADR-028, ADR-038, ADR-004, ADR-036, ADR-052.
- **Skills**: task-execute, code-review, adr-check, conflict-check, fluent-v9-component, spe-integration, ui-test, test-diet, azure-deploy (Bicep), pcf-deploy (pack only; the owner imports).
- **Patterns**: `.claude/patterns/api/endpoint-filters.md`, `error-handling.md`, `service-registration.md`, `send-email-integration.md`, `background-workers.md`.
- **Docs**: `docs/architecture/communication-service-architecture.md`, `SPAARKE-NOTIFICATION-SPINE-ARCHITECTURE.md`, `SPAARKE-SPE-CONTAINER-TYPE-TOPOLOGY.md`; `docs/guides/COMMUNICATION-DEPLOYMENT-GUIDE.md`, `PCF-DEPLOYMENT-GUIDE.md`; `docs/data-model/sprk_communication.md`; `docs/standards/CHAT-ATTACHMENT-POLICY.md`.
- **Reusable code**: `notes/reuse-scan.md` (email attach-on-compose, send filter, check-and-read, materializer, Direct grants, thread read, `useAttachmentPreview`, `PostToRecordThreadAsync`).
- **Scripts**: `scripts/Invoke-PcfBuildProd.ps1`; `scripts/Deploy-BffApi.ps1`, `Deploy-SpaarkeAi.ps1` (run by uac-r2 only); `scripts/Validate-TaskPoml.ps1`.

## References

spec.md · design.md · `projects/messaging-communication-app-r3/notes/task-042-notes.md` · #3880 · #3881 · #3885
