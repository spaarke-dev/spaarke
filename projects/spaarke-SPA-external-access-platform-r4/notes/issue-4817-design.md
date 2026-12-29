# #4817 design: work out only the access a request uses

**Status:** DRAFT, 2026-12-28. No code written. Needs unified-access-control-r2's review, then the owner's go.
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
- `systemuser.sprk_isexternal`: up to 3 times, once is enough. A false answer is still never kept across requests (#3732).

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
2. A fault reading a type the route does not use no longer fails that request.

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
- Repeated reads: each standing-grant and external-flag query is sent once per request; after a fault it is sent again.
- A guard: an endpoint in the group with a declaration must be on a reviewed list, so a new narrow declaration is a visible decision.
- Call counts with `RouteCallProfile` before and after, then the issue's walk repeated on dev after deploy.

## 7. Placement and reuse (CLAUDE.md sections 10 and 11)

In the BFF, inside the existing filter, resolver, registry and memo. No new endpoint, package, service, cache or background work. One new
surface, the endpoint declaration. Existing: `WorkforceCeilingMetadata` says which role privileges a route needs, not which record sets it
reads. Extension: joining the two would let a change to one silently alter the other. Cost of doing nothing: about 27 calls on requests that
use none of the answers.

## 8. Questions for unified-access-control-r2

1. Is any veto or check lost by not composing a type the route does not read? In particular the linked home contact case.
2. Is the narrower `truncated` flag acceptable, or must it stay set for any capped type (which would need all three)?
3. Is one memoized answer per request right for the standing grants and the external-user flag?
4. `me/entitlements` for a licensed user with a linked home contact that only carries walls: is "none" right, as it adds no grants?
