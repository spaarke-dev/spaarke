# ADR-024: Polymorphic Resolver Pattern (Concise)

> **Status**: Accepted
> **Domain**: Dataverse Data Model
> **Last Updated**: 2026-03-12

---

## Decision

Use a **dual-field strategy** for polymorphic associations where a child record can be related to multiple parent entity types. This pattern combines entity-specific lookup fields (for subgrid filtering) with denormalized resolver fields (for unified cross-entity views).

**Rationale**: Dataverse's native "Regarding" lookup has limitations - it cannot be used in views, filters, or Advanced Find. The dual-field approach provides the benefits of both native lookups and polymorphic flexibility.

---

## The Pattern

### Dual-Field Strategy

Each polymorphic entity (e.g., `sprk_event`, `sprk_memo`, `sprk_document`) has:

**1. Entity-Specific Lookup Fields** (for subgrid filtering)
- `sprk_regardingmatter` (Lookup to sprk_matter)
- `sprk_regardingproject` (Lookup to sprk_project)
- `sprk_regardinginvoice` (Lookup to sprk_invoice)
- ... one for each supported parent type

**2. Resolver Fields** (for unified views)
- `sprk_regardingrecordtype` (Lookup to sprk_recordtype_ref) - Identifies which entity type
- `sprk_regardingrecordid` (Single Line Text, 50 chars) - GUID of the parent record
- `sprk_regardingrecordname` (Single Line Text, 200 chars) - Display name of parent
- `sprk_regardingrecordurl` (URL) - Clickable link to parent record
- `sprk_regardingrecordnumber` (Single Line Text) - Denormalized copy of the target record's business-key number, resolved via `sprk_recordtype_ref.sprk_regardingrecordnumberfield` metadata

### Visual Representation

```
┌────────────────────────────────┐
│ sprk_event                     │
├────────────────────────────────┤
│ Entity-Specific Lookups:       │
│ ├─ sprk_regardingmatter        │ ← For Matter subgrid filtering
│ ├─ sprk_regardingproject       │ ← For Project subgrid filtering
│ ├─ sprk_regardinginvoice        │ ← For Invoice subgrid filtering
│ └─ ... (8 total)               │
│                                 │
│ Resolver Fields (Denormalized):│
│ ├─ sprk_regardingrecordtype    │ ← Lookup to sprk_recordtype_ref
│ ├─ sprk_regardingrecordid      │ ← "abc-123-def..."
│ ├─ sprk_regardingrecordname    │ ← "Smith v. Jones"
│ ├─ sprk_regardingrecordurl     │ ← "/main.aspx?..."
│ └─ sprk_regardingrecordnumber  │ ← "MAT-2026-0042"
└────────────────────────────────┘
```

### Record Type Entity (`sprk_recordtype_ref`)

The Record Type entity serves as the lookup target for resolver fields:

| Field | Purpose |
|-------|---------|
| `sprk_recordlogicalname` | Entity logical name (e.g., "sprk_matter") |
| `sprk_recorddisplayname` | Entity display name (e.g., "Matter") |
| `sprk_regardingfield` | Name of the corresponding lookup field (e.g., "sprk_regardingmatter") |

**Why a lookup instead of choice?**
- Admin-configurable (add new entity types without schema changes)
- Supports metadata for field mapping framework
- Enables dynamic entity picker in AssociationResolver PCF

---

## Constraints

### ✅ MUST

- **MUST** include both entity-specific lookups AND resolver fields for polymorphic entities
- **MUST** populate only ONE entity-specific lookup at a time (mutually exclusive)
- **MUST** populate ALL 5 resolver fields when an association is made (extended from 4 → 5 per SRFR-071)
- **MUST** clear the previous lookup when changing parent entity type
- **MUST** use the shared `PolymorphicResolverService` for all client-side programmatic record creation
- **MUST** use `IncomingAssociationResolver` (or equivalent) for server-side resolver field population
- **MUST** reference `sprk_recordtype_ref` (not hard-coded choice fields)
- **MUST** pass `parentRecordName` when calling `EntityCreationService.createDocumentRecords()`

### ❌ MUST NOT

- **MUST NOT** use native "Regarding" lookup in model-driven apps (use resolver pattern instead)
- **MUST NOT** allow multiple entity-specific lookups to be populated simultaneously
- **MUST NOT** hard-code entity types in choice fields (use sprk_recordtype_ref lookup)
- **MUST NOT** skip resolver fields (they enable cross-entity views)
- **MUST NOT** duplicate resolver logic in individual services — use the shared `PolymorphicResolverService`

---

## Single Direct Relationship — "Regarding" (clarification, 2026-07-30)

> Added to settle a recurring "regarding vs related-to" confusion surfaced by
> `email-communication-intelligence-r1` FR-12 (regarding-vs-related intent).

**There is exactly ONE direct child→parent relationship in this pattern: `regarding`.** A child record
(communication, event, todo, memo, …) points at exactly one primary parent per type via the typed
`sprk_regarding{entity}` lookup, denormalized into the `sprk_regardingrecord*` resolver fields. This ADR
defines **no** `related`, `related-to`, or `sprk_relatedrecord*` field family on a polymorphic child, and
none should be added to express "this record merely references another record."

**Cross-references are NOT a second field.** When a record is *about* one thing but *mentions / is
subject-matter-related to* another (e.g. an email that opens a **new** matter while referencing an existing
one), that cross-reference is expressed WITHOUT a second lookup family, via one of:

1. **Derivation from the target records' own relationships** — parent/child/grandchild lineage between two
   matters lives on the *matters* (their own `sprk_related*` / hierarchy fields), never as a second link on
   the child communication. A "new" record is not structurally special; once created it is just a record.
2. **An LLM summary note** — "references LIT-123456; appears to open a new matter" belongs in a narrative
   field (e.g. `sprk_triagesummary`), which is informational, not a structural association.

**Consequence for association intelligence (FR-12).** Recognizing that a communication *presents a new
record while referencing an existing one* does not create a "related" link. It (a) **suppresses** the
misfile — the referenced record's explicit-ID match is demoted from auto-file (`Resolved`) to `Suggested`
so a human decides, rather than silently filing the email onto a record it is not actually about — and
(b) may **propose creating** the new record (gated, human-confirmed). The one `regarding` relationship is
untouched; no second mechanism is introduced. This is why FR-12 required **no** schema change and **no**
ADR-024 exception: the tension dissolves once "related-to" is understood as intent + summary, not a field.

---

## Implementation Components

### Active (Shared Services)

| Component | Purpose | Location |
|-----------|---------|----------|
| **PolymorphicResolverService** | Client-side shared helpers: `resolveRecordType`, `buildRecordUrl`, `findNavProp`, `applyResolverFields` | `src/client/shared/.../services/PolymorphicResolverService.ts` |
| **EntityCreationService** | Document creation with automatic resolver field population | `src/client/shared/.../services/EntityCreationService.ts` |
| **IncomingAssociationResolver** | Server-side resolver for Communication entity (BFF API) | `src/server/api/.../Services/Communication/IncomingAssociationResolver.cs` |
| **IDataverseService** | `QueryRecordTypeRefAsync()` for server-side `sprk_recordtype_ref` lookups | `src/server/shared/Spaarke.Dataverse/IDataverseService.cs` |
| **RecordCreationService** (server) | Applies parent field values to new child records at create, fill-only (the client engine was deleted in field-mapping-server-write-path-r1 task 035) | `src/server/api/.../Services/RecordCreation/RecordCreationService.cs` |

### Active PCF (single consolidated resolver, post-SRFR-045)

| Component | Purpose | Location |
|-----------|---------|----------|
| **RegardingResolver PCF** | Polymorphic parent picker for ANY child entity in an N:1 polymorphic relationship. Writes 5 resolver fields + entity-specific lookup via `applyResolverFields`. Auto-detects pre-populated parent lookup on subgrid "+ new" flow (SRFR-045). Placed on child forms: sprk_todo, sprk_event, sprk_invoice, sprk_communication, sprk_kpiassessment. | `src/client/pcf/RegardingResolver/` (v1.4.0+) |

### Retired (SRFR-045, 2026-07-05)

| Component | Retirement rationale |
|-----------|----------------------|
| AssociationResolver PCF | Deleted. Primary function (5-field write on polymorphic child) was identical to RegardingResolver. Unique features either ported to RegardingResolver v1.4.0 (auto-detect from subgrid) or redundant with parent-side push (SRFR-062 ribbon supersedes child-write-time cascade). Never placed on any form → zero user-facing regression. |

### Archival (PCF Controls — deployed but not actively used in wizard/service code paths)

| Component | Purpose | Location |
|-----------|---------|----------|
| RegardingLink PCF | Deleted 2026-03-15 (`ded4e037c2`, removal of 10 deprecated PCF controls). Was a grid customizer for clickable regarding links. | — |
| Push Updates + Record Family panel | Parent form button to push field mappings | `src/client/webresources/js/sprk_fieldmapping_push.js` (UpdateRelatedButton PCF removed 2026-12-16, #4147) |

---

## Usage Patterns

### Client-Side: Wizard/Service Creating Child Records

```typescript
import { applyResolverFields, findNavProp, type INavPropEntry } from '@spaarke/ui-components';

// 1. Discover nav-props (one-time, cache in service constructor)
const navProps = await this._discoverNavProps('sprk_workassignment');

// 2. Build entity payload, then apply resolver fields
await applyResolverFields(webApi, entity, navProps,
  'sprk_matter', 'sprk_matters', matterId, 'Smith v. Jones', 'matter');

// 3. Create record — entity now has entity-specific bind + all 4 resolver fields
await webApi.createRecord('sprk_workassignment', entity);
```

### Client-Side: Document Creation (EntityCreationService)

```typescript
// EntityCreationService handles resolver fields internally
await entityService.createDocumentRecords(
  'sprk_matters', matterId, 'sprk_Matter', uploadedFiles,
  { containerId, parentRecordName: 'Smith v. Jones' }
);
```

### Server-Side: BFF API (Communication)

```csharp
// IncomingAssociationResolver.PopulateResolverFieldsAsync()
// Determines primary entity from matched lookups, sets all 4 fields
await PopulateResolverFieldsAsync(communication, resolvedFields, ct);
```

### In Views

- **Unified views**: Use `sprk_regardingrecordname` for cross-entity display
- **Entity-specific subgrids**: Filter on entity-specific lookup (e.g., `sprk_regardingmatter`)

---

## Field Mapping Integration

The resolver pattern integrates with the Field Mapping Framework. When a parent association is established, field mappings can auto-populate child fields (e.g., copy `sprk_client` from Matter to Event).

**See**: `.claude/patterns/dataverse/polymorphic-resolver.md` for implementation details

---

## Benefits

| Benefit | How Achieved |
|---------|--------------|
| **Native subgrid filtering** | Entity-specific lookup fields work with Dataverse views |
| **Unified cross-entity views** | Resolver fields enable "All Events" view across all parent types |
| **Admin configurability** | `sprk_recordtype_ref` allows adding entity types without schema changes |
| **User-friendly picker** | RegardingResolver PCF provides a single UI for all entity types (AssociationResolver, which did this first, is deleted) |
| **Clickable links in grids** | Provided until 2026-03-15 by the RegardingLink PCF (rendered the resolver name as a navigation link); that control is deleted (`ded4e037c2`) |
| **Automatic field mapping** | Integration with Field Mapping Framework auto-populates child fields |

---

## Examples in Spaarke

| Entity | Polymorphic Association | Resolver Service |
|--------|------------------------|-----------------|
| `sprk_event` | Matter, Project, Invoice, Analysis, Account, Contact, Work Assignment, Budget | Client: `PolymorphicResolverService` via wizard services |
| `sprk_document` | Matter, Project, Invoice, Work Assignment | Client: `EntityCreationService.createDocumentRecords()` |
| `sprk_workassignment` | Matter, Project, Invoice, Event | Client: `PolymorphicResolverService` via `WorkAssignmentService` |
| `sprk_communication` | Matter, Project, Invoice, Work Assignment, Budget, Analysis, Organization, Person | Server: `IncomingAssociationResolver` (BFF API) |
| `sprk_memo` | Matter, Project, Event, Document | Client: `PolymorphicResolverService` |

---

## Integration with Other ADRs

| ADR | Relationship |
|-----|--------------|
| [ADR-006](ADR-006-pcf-over-webresources.md) | RegardingResolver is a PCF control (AssociationResolver and RegardingLink, also PCFs, are deleted) |
| [ADR-021](ADR-021-fluent-design-system.md) | PCF controls use Fluent UI v9 |
| [ADR-022](ADR-022-pcf-platform-libraries.md) | PCF controls use React 16 APIs |

---

## Source Documentation

**Implementation Pattern**: [.claude/patterns/dataverse/polymorphic-resolver.md](../patterns/dataverse/polymorphic-resolver.md) — Full implementation guide with code examples

**Original Project**: events-and-workflow-automation-r1 (schema + PCF controls)
**Shared Service Refactor**: sdap-file-upload-document-r2 (PolymorphicResolverService, EntityCreationService, IncomingAssociationResolver)

---

**Lines**: ~200

---

## Revision Log

- **2026-07-30 (email-communication-intelligence-r1 FR-12, owner-requested)**: Added the "Single Direct Relationship — Regarding" clarification (Path B amendment per CLAUDE.md §6.5). States that `regarding` is the sole direct child→parent relationship; cross-references ("related-to") are derived from the target records' own relationships or noted in an LLM summary, never a second `sprk_relatedrecord*` field family on the child. FR-12's "regarding-vs-related intent" therefore introduces no related field and no ADR-024 exception — it suppresses the misfile (demote `Resolved`→`Suggested` on the referenced record) and may propose creating the new record (gated). No MUST/MUST NOT rule changes; a clarification of scope.
- **2026-07-02 (SRFR-071)**: Extended field write from 4 → 5 (added `sprk_regardingrecordnumber`); no MUST/MUST NOT rule changes.
- **2026-07-05 (SRFR-045)**: Retired AssociationResolver PCF (deleted source + spaarkedev1 solution). RegardingResolver v1.4.0 becomes the sole active resolver PCF for the polymorphic-child pattern. Added subgrid auto-detect capability: on form mount, iterate the bound catalog's `sprk_regarding{entityName}` field names via `Xrm.Page.getAttribute()`; first pre-populated lookup found (from a parent's "+ new" subgrid click) triggers auto-write of the 5 denormalized fields — via `setValue` in CREATE mode + `__sprk_regarding_pending__` bridge for the SRFR-040 presave webresource; via `applyResolverFields` + `webApi.updateRecord` in UPDATE mode. (Since v1.6.15, #5080: on a new record only; opening a saved record's form writes nothing. Since v1.6.16, #5193: a pick goes onto the new form at once, and the presave webresource (v1.5.0) takes the bridge only when that form holds its record. Since v1.6.17, #5200: the control reports only the record type to the form, and the presave webresource (v1.5.1) finds the bridge in the window the control runs in, completes only what differs on the form it was made on, and removes it after a successful save. Since v1.6.18, #5206: a pick, a clear and the stamps name only the host's own `sprk_regarding…` lookups, one per target table; a target the host has no such lookup for is refused.) No MUST/MUST NOT rule changes; the auto-detect path uses the same 5-field write contract as the existing picker path.
