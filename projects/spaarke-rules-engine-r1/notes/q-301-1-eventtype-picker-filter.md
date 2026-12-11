# Q-301-1 - rules catalog event types are never offered to a person

Status: done, uncommitted (the main session commits). Branch `work/spaarke-rules-engine-r1`. Written 2026-12-09.

Owner decision (accepted recommendation (b) of task 301 notes, decision 1): a `sprk_eventtype_ref` row the rules catalog manages (`sprk_catalogkind` set by task 301's sync) must not appear in the external site's event-type reads or in the Create Event picker. A hand-maintained row has `sprk_catalogkind` blank and stays visible.

## Readers changed (every list or picker of event types offered to a person)

| Reader | Before | After |
|---|---|---|
| External Access event-type read, `ExternalDataService.GetEventTypesAsync` (BFF) | Read every row, active and inactive, 200 per page, throws over 5,000 rows | `$filter=sprk_catalogkind eq null or sprk_requiredduedate eq true`; selects `sprk_catalogkind` and marks a row with a kind `IsCatalog`. The ~1,600 catalog rows are no longer paged through or held against the cap |
| External creatable set, `ExternalDataService.CreatableEventTypes` (list `creatableEventTypes`, create type check, AppendTo candidates) | Every active row (allowed list, AppendTo) | Also `!IsCatalog`: a catalog row is never offered, never probed for AppendTo, and a create naming one is 400 `sdap.event.type_not_allowed`, even if `ExternalAccess:EventTypes:Allowed` lists it |
| External event PATCH due-date rule (`ExternalProjectDataEndpoints`, unchanged code) | The event's own type, active or not (uac-r2 Q3) | Unchanged: a catalog type that requires a due date is still read (the `or` clause); a catalog type that does not cannot refuse the PATCH, so it need not be read |
| Create Event inline search, `EventService.searchEventTypes` (shared UI; Xrm.WebApi direct) | `contains(sprk_name,...)`, top 10, inactive rows included | `statecode eq 0 and sprk_catalogkind eq null and contains(...)` in the query (review finding 2 added the active rule, matching the side pane's lookup view) |
| Create Event side pane, `CreateEventStep` -> `DataverseLookupField` -> `Xrm.Utility.lookupObjects` | Default lookup view, no filter, recent list shown | `filters` = `<filter><condition attribute="sprk_catalogkind" operator="null"/></filter>` on `sprk_eventtype_ref`, `disableMru: true` (the recent list does not apply filters). Covers the Create Event wizard, the Create Record wizard's Create Event step and the Create Event follow-on (all render `CreateEventStep`) |
| Console Calendar widget Event Type filter, `CalendarWorkspaceWidget` (events-components; Xrm.WebApi direct) | `statecode eq 0`, ordered by name, top 200 (catalog rows would crowd hand rows out of the 200) | `statecode eq 0 and sprk_catalogkind eq null`, moved to `utils/eventTypeOptionsQuery.ts` so it is testable. Judgement call: a person can no longer filter the calendar by an engine type |

Shared rule: `lookupFilters.ts` `PICKABLE_EVENT_TYPE_CONDITION_XML`, `PICKABLE_EVENT_TYPE_ODATA_FILTER`, `PICKABLE_EVENT_TYPE_LOOKUP_FILTERS`. The BFF has its own constant `ExternalDataService.EventTypeCatalogKindColumn` (Infrastructure must not depend on `Services/Rules/Catalog`).

## Readers left alone (and why)

- Engine and catalog: `Services/Rules/**` (catalog sync reads every row; evaluation and the engine event creator read by code). Not touched.
- Reads by id or by fixed id: `EventDetailSidePane` `useFormConfig` (the event's own type), `EventTypeService.getEventTypeFieldConfig`, `handoffSeedMapping` (seeds a type id), `PortfolioService`, `DailyBriefingCollector`, `TaskActionCore`, `DecisionActionExecutors` (the Task row), `DataverseWebApiService` (event's type name).
- Not live for event types today (review K): `ConstrainedFieldResolver` generic lookup candidates (field maps cover create-matter only); `LookupMultiFilterChip` for the Events grid (lookup chips render disabled in R1). Either must add the pickable rule when wired.
- `RecordHeader` `lookupSearch` (generic header lookup): on no `sprk_event` form.
- Internal create routes (`EventsCapability`, child-records) accept a catalog type id when sent; they offer no list. Dataverse AppendTo still governs internal users (review K).
- No other BFF endpoint or MCP tool serves an event-type list (grep of `src/server`).
- Model-driven lookups: solution XML views, below.

## Task 700 step: model-driven lookup views (not edited here)

The repo has no script that edits an existing view; the scripted path is "change on DEV, then step 10 exports SpaarkeMaster source" (`scripts/solution-authoring/Export-SpaarkeMasterSource.ps1`). Owner yes needed.

Step (after step 4, before 702): on `sprk_eventtype_ref`, add `<condition attribute="sprk_catalogkind" operator="null" />` to the existing `<filter type="and">` of:

1. "Event Type Lookup View" `{3f00f909-08a3-42c2-9212-bd2f513d6737}` (querytype 64, default): the lookup on every `sprk_event` form (main and quick create) and the side pane opened without filters.
2. "Quick Find Active Event Types" `{c82547f7-a835-480c-a589-ea673da26398}` (querytype 4): the typed search in those lookups. Add it to the `statecode` filter, not the `isquickfindfields` filter.

Leave "Active Event Types", "All Event Types", "Inactive Event Types", "My Event Types", the Advanced Find and the Associated views alone: those are admin lists, where catalog rows must stay visible. Publish `sprk_eventtype_ref`, then step 10 exports the XML. Verify: open a `sprk_event` form lookup after 702 and search a catalog label: no result; a hand type (Hearing, Task) is found.

## Deploy gate (review finding 1, F1)

`sprk_catalogkind` exists on DEV only (task 700 step 4); it is not in `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_EventType_Ref/`. Any environment without the column answers 400 to these queries: the external events lists offer no create, a typed external create and a due-date-clearing PATCH are 503, the inline search throws, the side pane errors and is treated as a cancel, and the Calendar type filter is empty. Same shape as task 303's gate. Do not deploy a BFF or code pages carrying this change to ACME or any provisioned environment until step 10 has exported the 301 columns into SpaarkeMaster and that environment has imported it (or `Deploy-RulesEventTypeSchema.ps1 -Verify` passes there). DEV is safe now. Add this to step 10/11 and to the provisioning-r1 note.

## Tests (fail before, pass after)

| Suite | New or changed | Before | After |
|---|---|---|---|
| `tests/unit/.../ExternalDataServiceEventTypeReadTests.cs` (real query and mapping) | 2 new | 2 fail | pass |
| `tests/integration/contract/.../ExternalEventTypeCatalogFilterContractTests.cs` (real routes) | 8 new: catalog not offered (contact, system user), catalog never probed, create with catalog id 400, hand type 201, AppendTo denied 403 (authorization negative), PATCH due-date on a catalog type still 400, pure set | 5 fail, 3 pass (the 201, the 403 and the PATCH are regression guards) | pass |
| `eventService.searchEventTypes.test.ts` | 3 new | 2 fail | pass |
| Side-pane tests (`CreateEventStep.sidePane`, `CreateEventWizard.enterInfoSidePane`, `CreateEventAndAddTodoFollowOn.sidePane`, `CreateRecordWizard.createEventSidePane`) | 4 changed (they pinned "no filter") | 4 fail | pass |
| `SpaarkeAi/.../calendarEventTypeOptionsQuery.test.ts` (events-components has no runner; the Console hosts its tests, as #3927) | 2 new | 2 fail (old query) | pass |

Fail-before method: the old file copied back over the new one (C#: HEAD `ExternalDataService.cs` plus only the record's optional `IsCatalog` parameter so the tests compile), run, then restored.

## Review (adversarial-reviewer, opus, one pass) and dispositions

1. F1 deploy hazard (column on DEV only): not code-fixable in scope; recorded as the gate above. Escalated to the main session.
2. F1 pre-existing: inline search offered inactive types. Fixed (`statecode eq 0`), test extended.
3. F2 Calendar query untested: fixed (query module + Console test).
4. F2 test remark named the wrong class: fixed.
5. K: the catalog sync takes over a hand row whose code is a catalog code, and that row then leaves every picker. None of today's 17 codes collide (TASK excluded). Worth an owner note; the sync reports only a count.
6-8. K: `ConstrainedFieldResolver`, `LookupMultiFilterChip`, internal create routes (above).
9. K: Calendar cannot filter by engine types; model-driven views pending the 700 step.

## BFF hygiene (CLAUDE.md section 10) and component justification (section 11)

- Placement: the BFF change stays in `ExternalDataService` (the external read's own query and pure set). No endpoint, no DI registration, no background work, no package change (publish-size delta: none; no new CVE surface).
- New surface: `EventTypeOption.IsCatalog` (optional, existing positional callers unchanged), two internal constants; client `PICKABLE_EVENT_TYPE_*` constants beside the existing lookup filters, `DataverseLookupField.disableMru` (pass-through of an existing `LookupOptions` field), `eventTypeOptionsQuery.ts`. Existing: `lookupFilters.ts`, `LookupOptions.disableMru`, `CreatableEventTypes`. Extension: each extends those. Cost of doing nothing: after the full-release import ~1,600 engine types flood the external create list and the Create Event picker, crowd hand types out of top-10/top-200 reads, and each external events list asks ~1,600 AppendTo probes.
- ADR-002: no plugin. No ADR conflict.
