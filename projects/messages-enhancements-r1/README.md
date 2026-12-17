# messages-enhancements-r1

The next round of enhancements to Spaarke's internal messages and conversations:
- private 1:1 messages in a record's context;
- a "message a person" entry point;
- Microsoft Teams integration;
- the enhancements the messaging projects r1–r3 deferred.

> **Portfolio**: Idea [#2645](https://github.com/spaarke-dev/spaarke/issues/2645) on Project #2 (backlog). Promote with
> `/devops-idea-promote` when the project starts.

**Status**: requirements captured (2026-11-09); not started. MR-1 and MR-2 moved to field-mapping-server-write-path-r1 (tasks 056 and 055, owner 2026-11-20). Requirements: [`requirements.md`](requirements.md).
Next step: `/design-to-spec`, then `/project-pipeline`.

> **Note (2026-12-11, messaging-communication-app-r4):** file attachments on Spaarke Messages (files from the computer and existing
> Spaarke documents) are delivered by [messaging-communication-app-r4](../messaging-communication-app-r4/README.md), which also
> retires ACS Chat: Messages now use a Spaarke-native channel and ACS is removed. See the amended
> [ADR-046](../../docs/adr/ADR-046-acs-messaging-channel.md) (Amendment A1).
