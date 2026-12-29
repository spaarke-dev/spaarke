# #4817 design: work out only the access a request uses

**Status:** design agreed by unified-access-control-r2 with the rules in section 8 (2026-12-28). No code written. Waits for the owner's go.
**Base:** `origin/master` `286edf0c59`. Call counts below are read from code, not measured; the issue's table is the measurement.

## 1. Cause

The group filter on `/api/v1/external` composes the caller's projects, matters AND work assignments on every request
(`CallerPrincipalResolver.cs`, `WorkforcePrincipalStrategy.ComposeAsync` and `CiamContactPrincipalStrategy.ComposeAsync`), whatever the
route reads. The veto inputs are live by rule, so a warm cache does not help. The memo (#2845) shares reads inside one request only.

Worked example, warm caches, 2 to 50 candidates per type, open and secure records in each type:

| Part | Licensed user | Workforce contact | CIAM partner |
|---|---|---|---|
| Fixed | 5 | 5 | 4 |
| Standing-grant reads (same query, once per type) | 0 | 3, plus 3 per conferring organization | 0 |
| Matters | 6 | 4 | 4 |
| Projects | 7 | 5 | 5 |
| Work assignments | 9 | 7 | 7 |
| Total | 27 (30 with Restricted records) | 24, plus 3 per organization | 20 |

## 2. What the routes use (71 routes mapped)

| Need | Routes |
|---|---|
| None | `metadata`, `savedquery`, `savedqueries`, `notifications/seen`; `fetch` and `record` for `sprk_gridconfiguration` and `sprk_servicerequest` |
| One type | `fetch` and `record` for `sprk_matter`, `sprk_project`, `sprk_workassignment`; `GET /projects`, `GET /projects/{id}` |
| None or all, by caller | `me/entitlements`: CIAM none; a licensed user with no separate linked home contact none; everyone else all |
| All | `/me`, `notifications`, invoice files, invoice submission lists, `fetch` and `record` for documents and invoices |
| Route root, then any type a returned row links to | documents, events, to-dos, messages under a record |

## 3. Proposal

### Part 1: a route declares the access it needs

- An endpoint declaration naming the root types the route reads, fixed or resolved from the request, in the shape of
  `WorkforceCeilingMetadata` (`ForRoute` / `ForRequest`). `CallerPrincipalAuthorizationFilter` passes it to the resolver, which starts only
  those compositions.
- **No declaration means all three**, as today. An unknown entity name means all three.
- `CallerPrincipal` records which types were composed. **Reading a type that was not composed throws**; it never answers "no access" or
  "access". A wrong declaration therefore fails the request and cannot leak or silently hide a record.
- Module data (`fetch`, `record`): each registered module states its types next to its scope dimensions, so there is one owner. A module that
  applies the secure-roots rule (documents, invoices) must state all three; the registry refuses it otherwise.
- Only the first three rows of section 2 get a declaration. The rows-dependent routes stay on "all" (section 5).

Same worked example, licensed user: none 0, matters 11, projects 12, work assignments 14, against 27. A home-tenant sign-in adds 2 live
identity reads in every case. Handler calls come on top.

### Part 2: ask a repeated question once per request

Per-request memo only (`RequestAccessMemo`, its three rules unchanged: live per request, a fault is never remembered, a write forgets).

- Contact standing grant: read 3 times with an identical query, once is enough.
- Organization standing grant: 3 times per conferring organization, once each.
- `systemuser.sprk_isexternal` stays live, as today (rule 13).

This also helps the routes that need all three types.

## 4. Why access stays the same

- **Nothing is kept between requests**, so a revoked grant and a No Access entry apply as fast as today. ADR-003 and ADR-009 hold; no
  exception is asked for.
- Each type's composition runs its whole veto pipeline unchanged, its own ancestor walk included. No composition reads another type's result.
- **Linked home contact (#3154).** `WorkforceCeilingEndpointFilter` reads `LinkedContactOnlyRights` from every composed type, but the binding
  is per record. Omitting a type omits only that type's entries. `LinkedContactGrantsOpenRecords` is read as an answer only by the tab
  entitlement, which declares all three whenever a linked home contact exists.
- **Inactive or removed contact.** The live contact checks sit in the composition. On a "none" route they would no longer run, but there they
  only empty sets the route does not read. Sign-in denial is separate and unchanged.
- **`DataverseConfirmsWrites`** comes from the composed sets. No write route gets a declaration, so it is unaffected there.

Two visible differences:
1. `fetch` sets `truncated` when ANY root type is capped. With a declaration it is set only when a type that list uses is capped.
2. A fault reading a type the route does not use no longer fails that request. Sign-in refusals are unchanged.

## 5. Not in this change

- Record sub-routes (documents, events, to-dos, messages): a returned row can link to any type, so skipping needs an asynchronous
  "compose when first needed" step inside the rows rule. Larger and riskier; decide after measuring Part 1.
- Reading a root's flags and its organizations in one query (same table, same ids): saves one call per type, but joins two fail-closed answers.
- The portal asking `/me` more than once per page.
- Any reuse of composed access across requests.

## 6. Tests

- Must fire: per route in section 2, the exact set of types composed, for the three caller kinds.
- Must fire: reading a type that was not composed throws, for each of the three and for each derived view.
- Must not fire: an undeclared route composes all three; the record-dependent routes are undeclared.
- Same answer as today: for each declared module, rows and refusals equal to the all-types principal, with a revoked grant, a contact wall, an
  organization wall, a Restricted record, a secure ancestor of another type, and a linked home contact with and without the role's Read.
- Repeated reads: each standing-grant query is sent once per request; after a fault it is sent again.
- Section 8: a test per rule, through the real handlers, for a user with a linked term on every declared route, role with and without Read.
- A guard: an endpoint in the group with a declaration must be on a reviewed list, so a new narrow declaration is a visible decision.
- Call counts with `RouteCallProfile` before and after, then the issue's walk repeated on dev after deploy.

## 7. Placement and reuse (CLAUDE.md sections 10 and 11)

In the BFF, inside the existing filter, resolver, registry and memo. No new endpoint, package, service, cache or background work. One new
surface, the endpoint declaration. Existing: `WorkforceCeilingMetadata` says which role privileges a route needs, not which record sets it
reads. Extension: joining the two would let a change to one silently alter the other. Cost of doing nothing: about 27 calls on requests that
use none of the answers.

## 8. Rules for the build (agreed with unified-access-control-r2, 2026-12-28)

**Declared types**
1. The principal carries the list of composed types, and every copy of it (`WithoutLinkedContactOnlyRights`) keeps that list. Copies and count
   logs read the raw fields, not the guarded views.
2. `LinkedContactGrantsOpenRecords`, `ReadableRecordLevels` and `UndatedAccessTermEntityTypes` are refused unless all three types were composed;
   `DataverseConfirmsWrites` is refused when none was. `HoldsLinkedContactTerm` stays readable, for what was composed.
3. The refusal has its own exception type. No catch-all turns it into "hidden" or "truncated"; it fails the request.
4. `fetch` takes its module from the same `registry.FindByEntity(request.EntityName)` the handler uses. Unknown, empty or unreadable: all three.
5. The registry refuses a narrow statement for a module with the secure-roots rule, document narrowing, a per-request dimension or invoice rows.
6. A module's stated types are tested against its real dimensions.
7. The principal is built once per request and never composed further. No route that writes a record gets a declaration;
   `notifications/seen` (only the caller's own read marker) states "none".
8. `me/entitlements`: every workforce contact composes all three. A licensed user composes all three only when `LinkedHomeContactId` is set and
   differs from its own `ContactId`, otherwise none. The strategy decides this after sign-in is resolved.
9. `truncated` on `fetch` follows the types the list uses. The per-request and invoice parts keep their own flags. `/me` and the notification
   feed stay on all three. The comment in `ExecuteScopedFetchCoreAsync` is corrected with it.

**Standing grants**
10. The state says when a grant was not read (a fault, or a secured column missing from the row). That state and `BaselineUnreadable` are never
    remembered. They confer nothing, as today. Amended 2026-12-29: an empty contact flag counts as read ("not held") once the BFF's read of
    `contact.sprk_standinggrant` is proven by a `SecuredColumnReadProof` of its own.
11. The memo is used in `AccessibleRecordSetService`, not in `SubjectStandingGrantReader`; `AssignedAccessMaterializer` keeps reading live.
12. `ClearStandingGrantAsync` forgets the memo right after its write, also when the write throws.

**External-user flag**
13. Not shared in this change. Every check reads it live.

**Review:** two adversarial passes, call counts before and after, then the full SHA to unified-access-control-r2 before merge.
