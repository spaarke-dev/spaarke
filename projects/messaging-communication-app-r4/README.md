# Messaging Communication App R4 — Message Attachments and a Spaarke-Native Message Channel

> **Portfolio**: [Project #3887](https://github.com/spaarke-dev/spaarke/issues/3887) · [Board #2](https://github.com/users/spaarke-dev/projects/2) · Epic [#431](https://github.com/spaarke-dev/spaarke/issues/431) — _registered 2026-12-07_

**Quick links**: [plan.md](plan.md) · [tasks/TASK-INDEX.md](tasks/TASK-INDEX.md) · [spec.md](spec.md) · [design.md](design.md) · [CLAUDE.md](CLAUDE.md)

**Status**: in progress. 12 of 18 tasks done; tasks 001–005, 010–013, 020, 021 merged in PR #4010 (2026-12-10); 022 (native Message sender) in PR #4100. Next: 023/024/025, 030/031, 090. Epic #431 (EMAIL & MESSAGING).

## Overview

Users attach files from their computer or existing Spaarke documents to Messages in the shared conversation UI, and
recipients who can read the message open them, following the email attachment pattern. Because Microsoft retires ACS
Chat on 2028-09-30, the project also replaces the ACS transport with a Spaarke-native message channel and removes ACS.

## Problem Statement

- The in-conversation composer has no attach control; the BFF drops `attachmentDocumentIds` on a Message send while returning
  success (#3881); no conversation host wires "open attachment".
- ADR-046 made ACS Chat the Messages transport on 2026-07-16. Microsoft announced its retirement on 2026-09-23 (end
  2028-09-30; onboarding limited since 2026-10-23); nothing in the repo recorded it (#3885). No user feature depends on ACS
  (Dataverse is the record), and Messages most likely fail where ACS is not deployed.

## Proposed Solution

- Reuse the email composer's attachment pieces in the conversation composer; send through the existing send request; pre-flight
  every named document before anything is sent; write attachment rows through `MessageAttachmentMaterializer` after the message
  row exists; report a defined outcome per file; wire open through `useAttachmentPreview` in all three hosts.
- Widen the communication file types (png, jpeg, gif, xlsx, pptx) for email and message compose with a second named allow-list.
- Filing of message attachments is built by spaarkeai-word-add-in-r1 (#3880); r4's BFF caller merges after it.
- Assess, then amend ADR-046 and replace the ACS sender with a native one behind the existing seam; remove ACS from the BFF,
  provisioning and dev.

## Scope

**In scope**: attach on compose (files and documents), BFF send path (#3881), open on receipt in three hosts, file-type policy
split, secure-source copy rule, transport assessment, ADR-046 amendment, native sender, ACS removal (BFF, provisioning, dev
resource with the owner's go).

**Out of scope**: filing of message attachments (#3880, word-add-in-r1); external SPA attachments; the SprkChat allow-list; live
channel, Teams, SMS (messages-enhancements-r1); migrating historical ACS ids.

## Graduation Criteria

- [ ] A user attaches a local file and an existing document to a message in each of the three hosts; a recipient opens both.
- [ ] #3881 closed: no named attachment is dropped without the response saying so (seam tests).
- [ ] A Direct-thread non-participant and a contact cannot open a message attachment; a record-thread reader can (access tests, uac-r2 review).
- [ ] A Resolved message's attachments appear on its record's documents (with #3880).
- [ ] png, jpeg, gif, xlsx, pptx attach in email and message compose; SprkChat unchanged; list-equality test green.
- [ ] Messages send with no ACS configured; no `Azure.Communication` reference remains; publish size decreases.
- [ ] Dev ACS resource deleted with the owner's go; Messages still work on dev.
- [ ] ADR-046 amended (concise + full); build, unit tests and ArchTests green.
