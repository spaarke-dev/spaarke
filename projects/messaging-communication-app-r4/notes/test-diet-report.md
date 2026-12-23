# Test diet report — messaging-communication-app-r4

**Run date**: 2026-12-23
**Branch**: work/messaging-communication-app-r4
**Scope**: C# tests added or changed by PRs #4010, #4100, #4181, #4199, #4219, #4314 and task 090. PR #4440 changed no C# test.

## Summary (test methods in files this project added)

| Class | Count | Action |
|---|---|---|
| MAINTAIN at a KEEP path | 93 | confirmed |
| MAINTAIN, fitness function (`tests/Spaarke.ArchTests`) | 5 | confirmed |
| PATH-VIOLATION | 47 (3 files) | moved |
| SCAFFOLDING | 3 (1 file) | deleted |
| AMBIGUOUS | 1 (in an older file) | kept, reason below |
| ORPHAN | 0 | ACS tests were deleted with their subject in #4181 (`AcsEventGridRouteRetirementTests` replaces them) |
| DETACHED | 0 | — |

Methods this project added to older files under `tests/unit/Sprk.Bff.Api.Tests` assert behaviour and stay (the files predate the 2026-10-12 path rule).

## Deleted

`tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceAttachmentCheckTests.cs` (B8: it calls an internal helper). The same cases are asserted through the send:

- size cap 413 and type 415, with `failedDocumentId`: `CommunicationServiceMessageAttachmentSendTests`
- email has no per-file cap and no type rule: `CommunicationServiceEmailAttachmentReadCharacterizationTests`

## Moved to `tests/integration/data-mutation/Communication/`

- `CommunicationServiceEmailAttachmentReadCharacterizationTests.cs`
- `CommunicationServiceMessageAttachmentSendTests.cs`
- `CommunicationServiceMessageSendCharacterizationTests.cs`

## Ambiguous, kept

| Test | Reason |
|---|---|
| `RestrictedCommunicationLegTests.CommunicationRestricted_HasItsOwnLogCode` | Pins a log code operators search for; small, but a contract |

## Count delta

Files added by the project: 148 methods, 3 deleted, 145 remain.
