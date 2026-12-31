# Test diet report — spaarkeai-mcp-bff-api-r3

**Run date**: 2026-12-30 · **Scope**: C# test files changed by the project's PRs (4566, 4632, 4676, 4797, 4819, 4855, 4863, 4870, 4885, 5025, 5029)

## Summary

| Class | Count | Result |
|---|---|---|
| MAINTAIN | 441 | Kept |
| SCAFFOLDING | 2 | Deleted |
| AMBIGUOUS | 11 | Kept, reasons below |
| ORPHAN / DETACHED | 0 | — |
| PATH-VIOLATION | 55 | Moved |
| **Total** | **509 methods in 42 files** | 507 left |

16 `Spaarke.ArchTests` files are fitness functions and are kept. No project test is in the reliability registry.

## Applied

- Deleted `TheResourceUriAndEmbeddedName_ArePinned` in `RecordCardWidgetResourceTests` and `RecordCreateWidgetResourceTests` (B6). `resources/list` and `resources/read` in the same classes already fail on a changed address.
- Moved `RecordDraftStoreTests.cs` (41) and `RecordUpdateServiceTests.cs` (14) to `tests/integration/data-mutation/Records/`.
- Not moved: `Filters/InternalPlaneDocumentNarrowingCallerTests.cs`; an older file of another project that this one only edited (grandfathered).

## Ambiguous — kept

| Test | Doubt | Why kept |
|---|---|---|
| `ProjectMatterAssociateAuthTests.cs:172` | Compares with constants | They are the access rights a link costs; a silent change would loosen access |
| `RecordFieldSetsTests.cs:20, :39, :211` | Compare with a list | The list is the Copilot write allow-list from the spec |
| `RecordPrefillJobHandlerTests.cs:317` | Uses a literal list, not the handler's keys | Weak: it catches a renamed field key, not a new pre-fill key |
| `MatterPreFillServiceTests.cs:540`, `ProjectPreFillServiceTests.cs:423` | Reflection on a signature (B11) | Keeps user tokens and `HttpContext` out of the job's method |
| `RecordDraftStoreTests.cs:550` | Reflection on property names | Keeps authorization decisions out of the cached draft (ADR-009) |
| `RecordUpdateServiceTests.cs:326` | Null-argument test | Shows no mode falls back to the unconditional write |
| `ShowRecordToolsContractTests.cs:499` | Duplicate of `RecordCardWidgetResourceTests.cs` | Harmless; may be deleted at the next change to that file |
| `RecordCreateWidgetResourceTests`, unknown address | Near-duplicate of the decisions window's test | Cheap |

Possible timing dependence, no failure seen: `RecordDraftStoreTests` (`TimeProvider.System` in one test), `CreateRecordThirtyMegabyteTests` (30 s client timeout).

## Seen in passing, not this project's tests

- `WorkspaceEndpointsContractTests.cs:919, :989` accept any status (B10); `:1093, :1107, :1119` check only a response's shape.
- Seven source-text tests in `MatterPreFillServiceTests` (4) and `ProjectPreFillServiceTests` (3) never call production code (detached), and eight constructor-shape checks use reflection.
