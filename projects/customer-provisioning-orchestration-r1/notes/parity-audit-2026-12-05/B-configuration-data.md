# B — Configuration and reference DATA rows (dev vs fresh stamp)

## 1. Method
- Seeders read on origin/master: H12b `Handlers/AppConfigSeed/**` (ReferenceDataSet.cs, *Seeder.cs), H12a `AiSeedChain/AiContentSet.cs` + `scripts/seed-data/**`, H12c `RuntimeReferences/PinnedModelCatalog.cs`.
- Listed all 163 Standard `sprk_*` tables on dev (EntityDefinitions, filtered client-side); `$count=true&$top=1` per table on dev and ACME.
- For 29 config-like tables (<=200 rows): pulled primary id + primary name on both; listed dev ids absent on ACME and whether the name exists on ACME.
- `git grep` of origin/master `src/**` for each missing row's id/name and for readers of each table (BFF/client code, not just sitemap XML).

Seeded today: H12b — sprk_eventtype_ref, sprk_agreementtype, sprk_triagecategory, sprk_gridconfiguration (fixed ids/natural key, ReferenceDataSet.cs:95-101), packs/legal-standard (billingcode/codeset, contacttype, documenttype, mattertype/subtype, organizationtype, practicearea, projecttype refs), sprk_recordtype_ref (by logical name), sprk_chartdefinition (embedded ChartDefs; by recordId or sprk_name), sprk_workspacelayout (by name + issystem), sprk_fieldmappingprofile/rule (3 Attorney Matrix profiles), sprk_policy/policyversion (3 policy JSONs), sprk_aisearchindex (4 keys), reconciliation grid rows. H12a — ai types, analysistool/skill/knowledge/action, analysisplaybook (+N:N, nodes, canvas), playbookconsumer (stable ids). H12c — sprk_aimodeldeployment (by name).

## 2. Gap table
| # | Item (what dev has) | Fresh stamp gets it? | Evidence | Where it should come from | User-visible effect | Issue |
|---|---|---|---|---|---|---|
| 1 | sprk_aipersona `SYS-DEFAULT` (4fe49430-aa62-…) | No | dev 1 / ACME 0; no seed file; PlaybookChatContextProvider.cs:229-241 says "production deployments MUST keep the SYS-DEFAULT row seeded" and logs CRITICAL + falls back | H12a/H12b seed | Chat runs on hard-coded fallback prompt with a CRITICAL log; tenant persona override model absent | none found |
| 2 | sprk_aitopicregistry `matter-health/single`, `matter-summary/single` | No | dev 2 / ACME 0; not in any seed; read by Spaarke.AI.Widgets InsightSummaryCard and GetMatterSummaryTool.cs:28 | H12a seed | Insights summary card / MCP matter-summary topic has no registry row | none found |
| 3 | sprk_aichatcontextmap (3 rows → Document Profile: Matter Form, Matter List, Global Fallback) | No | dev 3 / ACME 0; read by ChatEndpoints.cs; no seed | H12a seed | Chat context→playbook mapping empty on stamp (fallback behaviour only) | none found |
| 4 | sprk_analysisactiontype: 16 of 21 dev rows (e.g. 22 Update Record, 50 Create Notification, 51 Query Dataverse, 60 Agent Service, 70-120 grounding/retrieval types) | No | dev 21 / ACME 5 (5 names match, all ids differ); table not in AiContentSet.Phases | H12a seed (add table) | Playbook nodes of those action types have no type row on stamp | none found |
| 5 | AI playbooks not in seed: Daily Briefing Narrate (7b5a6ed3), predict-matter-cost@v1 (fd584739), 6 notification playbooks (New Emails/Documents/Events, Tasks Due Soon/Overdue, New Work Assignments, Activity Summary), Patent Claims, Lease/Financial-terms/Quick review | No | dev 33 / ACME 12; ids absent from scripts/seed-data; `predict-matter-cost@v1` referenced by StructuredOutputStreamWidget.tsx and PublicContracts/AssistantQueryFacadeResult.cs | H12a seed (Export-AiContent) | Daily Briefing narration, notification playbooks, cost prediction unavailable on stamp | #3661 (seed sets disagree), #3250 |
| 6 | Playbooks IN the seed but missing on ACME: summarize-document-for-chat@v1 (44285d15), summarize-document-for-workspace@v1 (9b44cb6a) | Partly (seed has them; ACME lacks) | seed file hits=1 each; ACME has neither id nor name; referenced by NodeRoutingConfig.cs, PaneEventTypes.ts | H12a (ACME pre-dates seed or seed run failed — not determined) | Document summarize-for-chat/workspace routing missing on ACME | #3661 |
| 7 | sprk_playbooknode 92 vs 25 | Partly | count only; follows #5 | H12a | Node graphs for unseeded playbooks absent | #3250 |
| 8 | sprk_analysistool `SYS-*` tools (8): Working Document Edit/Append/Write Back, Analysis Query, Invoke Playbook, Get/Close/Update Workspace Tab | No | dev 51 / ACME 43; names not in seed or src | H12a seed | Assistant tools for workspace tabs / working doc / invoke playbook missing on stamp | none found |
| 9 | sprk_analysisknowledge KNW-001…KNW-010 (10 rows) | Partly | seed-data references KNW-001 (4 files) but ACME has 0 of 10 by name; ReferenceRetrievalService.cs references KNW-001 | H12a knowledge-content | Reference-retrieval knowledge not available on ACME | none found |
| 10 | sprk_analysisaction Agreement Edit Plan/Replan, Brief Narrate Channel; playbookconsumer NDA Edit Plan/Replan + Intake Harness | Partly | Edit Plan/Replan in infra/dataverse/actions (seed hits=3) but absent on ACME; Brief Narrate Channel not seeded | H12a | NDA tracked-change edit plan; briefing narrate channel | none found |
| 11 | sprk_aioutputtype `Review Summary Memo` | No | dev 6 / ACME 5; name used in ReviewMemoEndpoints.cs, AnalysisResultPersistence.cs, ComposeWorkspace.tsx; not in seed | H12a seed | Review memo output type absent | none found |
| 12 | sprk_chartdefinition: 15 dev rows not on ACME (Matter/Project KPI + Financial scorecards & gauges, Documents by Type, Open Tasks, Due Date card/matrix, Events by Type, RECENT EVENTS, Matter Tasks, Number of Documents Card) | No | dev 21 / ACME 10; none of the 15 ids referenced in src (incl. SpaarkeMaster forms) | H12b chart seeder if product wants them | Not bound by forms by id; only users/visuals choosing them lose them. Six form-bound ids ARE seeded (ISS-057) | #3539 closed |
| 13 | sprk_ebillingsetting `Default` | No | dev 1 / ACME 0; read by CodeSetResolver.cs, FinanceModule.cs | H12b seed | e-billing code-set resolution has no settings row | none found |
| 14 | sprk_communicationrule `Default - all matters, 0.45` | No | dev 1 / ACME 0; read by CommunicationRiActionService.cs, CommsPolicyOptions.cs | H12b seed | Email→matter association rule absent (behaviour depends on code default) | none found |
| 15 | sprk_emailupdatefield (4: Matter/Project Description + Next Review Date) | No | dev 4 / ACME 0; read by CommunicationEndpoints.cs; 3 script hits but not in a handler | H12b seed | Email-intelligence "propose field updates" has no target fields | none found |
| 16 | sprk_approlemodulemap (Front Door User, Front Door User Policy Library) | No | dev 2 / ACME 0; read by ExternalAccessEndpoints.cs + external-spa me-client.ts | H12b seed | External SPA entitlements/module map empty | none found |
| 17 | sprk_reportingentity (5) + sprk_reportingview (4) | No | dev 5/4, ACME 0/0; used by sprk_chartdefinition_form.js | H12b seed | Chart-definition authoring form has no entity/view choices | none found |
| 18 | sprk_practicearea_documenttype (6 rows) | No | dev 6 / ACME 0; read by InsightsActionRouter.cs, PlaybookOrchestrationService.cs; names look like test fixtures ("NDA (gate-fail)") | judgment left to caller | Insights routing by practice area × doc type has no rows | none found |
| 19 | sprk_fieldmappingprofile: Matter→Project, Project→Matter, Matter→Work Assignment (Attorney Matrix) | No | dev 12 / ACME 3; seeder carries only 3 (Event, Invoice, Report Card) | H12b field-mapping seeder | Attorney matrix not cascaded to Project / Work Assignment | none found |
| 20 | sprk_gridconfiguration `Semantic Search Documents View` (d99a4352-4913-…) | No | dev 24 / ACME 23; id not in seed or src | judgment left to caller (not code-referenced) | Possibly unused; none if unreferenced | #3189 |
| 21 | sprk_policy "Classified fee or scope change, with no budget revision since" | No | dev 9 / ACME 8; not in config/*.policies.json | H12b policies (if product policy) | One Do-lane policy absent | none found |
| 22 | sprk_aisearchindex `spaarke-knowledge-index-v2`, `spaarke-discovery-index` | Partly | dev 10 / ACME 4; seeder has 4 keys; discovery index named in AiSearchOptions.cs | H12b search-index catalog | Picker lacks knowledge/discovery indexes | none found |
| 23 | sprk_communicationaccount | Only by hand | dev 2 / ACME 1; no handler creates rows | H-handler (undecided) | Mailbox processing needs manual row | #1562, #3620 |

## 3. Not gaps (checked, OK)
- eventtype_ref 17/17, agreementtype 10/10, triagecategory 10/10 (ISS-039 seed, PR #3088 merged) — rows present on ACME. #3075 still OPEN.
- gridconfiguration 23 of 24 present, incl. 17 fixed-id rows (ISS-045, #3244 merged); workspacelayout system rows present on ACME by name (ids differ — seeder keys by name; acceptable only if no code uses layout ids; layout-id references not re-checked). #3189 still OPEN.
- ISS-057 #3539 CLOSED; PR #3548 merged 2026-12-02 (f4525033a3); ACME has 10 chart rows.
- billingcode 161/161, billingcodeset 8/8; type refs (contact/document/matter/subtype/org/practice/project) ACME ≥ dev (pack).
- recordtype_ref 15 of 16 by name (missing: Invoice Line); aimodeldeployment by name; ai*type tables 5/5.
- ISS-040 #3089, ISS-042 #3105 OPEN — not data-countable; not verified here.

## 4. Dev-only by design
- sprk_dataverseenvironment (4), sprk_speenvironment (1), sprk_specontainertypeconfig (2): per-environment operator rows (stamp needs its own, not dev's).
- sprk_affinity (21), navitem (179, per-user), userpreferences, fieldmapping "FMSWP-0xx live check (temporary)" + "UAT (SRFR-084)" profiles, "New Playbook" drafts (5), workspacelayouts "Documents I/III", "Dashboard II/IV/V": test/personal data.
- All business tables (matter, document, communication, chat, etc.).

## 5. Confidence + not checked
- Medium-high on counts/ids (live reads 2026-12-05). Classification "needed by product" is from code grep, not runtime test.
- Not checked: environmentvariablevalue for sprk_*; N:N association counts (ERR on $count); sprk_playbooknode ids; canvases (#3250); whether ACME's AI seed run predates current seed files; workspacelayout id references in code.
- Noticed outside my scope: none.
