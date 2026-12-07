# Codebase record-structure inventory (facts only) - IP module

> 2026-12-07. Read-only. SM = `src/dataverse/solutions/SpaarkeMaster`. Relationship XML: `SM/Other/Relationships/<entity>.xml`, `SM/Other/Relationships.xml` (1301 relationships). Not covered: live dev environment, SpaarkeCore solution XML, sibling note `projects/spaarke-ip-module-r1/notes/research-ip-record-architecture-2026-12.md`.

## 1. sprk_matter

Columns from `SM/Entities/sprk_Matter/Entity.xml`.

| Group | Columns |
|---|---|
| Identity | `sprk_matterid`, `sprk_mattername`, `sprk_matternumber`, `sprk_matterdescription`, `sprk_recordsummary` |
| Classification | `sprk_mattertype` (lookup), `sprk_practicearea` (lookup) |
| Dates, flags | `sprk_openeddate`, `sprk_closeddate`, `sprk_lastreviewdate`, `sprk_nextreviewdate`, `sprk_highpriority`, `sprk_workspaceflag`, `sprk_monitor` |
| Team (lookups) | `sprk_assignedattorney1/2`, `sprk_assignedparalegal1/2`, `sprk_assignedtointernal`, `sprk_assignedtoexternal` -> contact; `sprk_assignedlawfirm1/2` -> sprk_organization (`docs/data-model/sprk_matter-related-tables.md:14-24`) |
| Financial | `sprk_totalbudget`, `sprk_remainingbudget`, `sprk_totalspendtodate`, `sprk_pendingspend`, `sprk_monthlyspendcurrent`, `sprk_invoicecount`, compliance grades, `sprk_billingstatus`, `sprk_billingfirm`, `sprk_billingresponsible` |
| Security | `sprk_issecure`, `sprk_accesspermission`, `sprk_securitybu`, owner and business-unit columns |
| SPE / search | `sprk_containerid`, `sprk_searchindexname`, `sprk_searchprofile`, `sprk_ai_search_index` |
| Resolver | `sprk_regardingrecordtype`, `sprk_regardingrecordnumber` |

Type, practice area, sub-type:
- Type and practice area are LOOKUPS to reference tables, not option sets.
  - `sprk_mattertype` -> `sprk_MatterType_Ref` (`sprk_mattertypecode`, `sprk_mattertypename`, `sprk_defaultbillingcodeset`).
  - `sprk_practicearea` -> `sprk_PracticeArea_Ref`. The same lookup is on `sprk_project` and `sprk_workassignment`.
- `sprk_MatterSubtype_Ref` exists (`sprk_mattersubtypecode`, `sprk_mattersubtypename`). No column on `sprk_matter` points at it (checked `Entity.xml` and `Other/Relationships/sprk_Matter.xml`).
- `sprk_practicearea_documenttype` is a junction between practice area and document type.
- Hierarchy: no parent-matter self-lookup on `sprk_matter`.
  - ADR-024 says matter lineage "lives on the matters (their own `sprk_related*` / hierarchy fields)" (`.claude/adr/ADR-024-polymorphic-resolver-pattern.md`, "Single Direct Relationship"). No such column was found.
  - `sprk_Project_Matter_nn` is an N:N between project and matter.
- No matter relationship table exists (no `sprk_matterrelationship`), so there are no relationship-type values.
- Tables with a lookup to matter (`Other/Relationships/sprk_Matter.xml`): Agreement, Analysis, Budget, BudgetRevision, Communication, CommunicationThread, CommunicationRule, DecisionRecord, Document (`sprk_matter`, `sprk_relatedmatter`), Email, Event, Invoice, Memo, Policy, ReportCard, ServiceRequest, Signal, Todo, WorkAssignment, BillingEvent, SpendSignal, SpendSnapshot, KPIAssessment, procedureassignment, ruleset, externalidentifier, assignedaccess, ExternalRecordAccess.

## 2. Other first-class record types and the Console

Business tables in SM: Matter, Project (type: `sprk_ProjectType_Ref`), WorkAssignment, ServiceRequest, Agreement (`sprk_AgreementType`), Invoice, Budget, Event, Todo, Document, Communication, Memo, Analysis, ReportCard, Organization, ContactOrganization, DecisionRecord, Precedent, Policy, Signal, plus OOTB account, contact, email.

Core vs child (`docs/architecture/uac-access-control.md:134-140`):
- Core (4): `sprk_project`, `sprk_matter`, `sprk_workassignment`, `sprk_servicerequest`.
- Child (7): `sprk_invoice`, `sprk_communication`, `sprk_document`, `sprk_event`, `sprk_todo`, `sprk_analysis`, `sprk_memo`.
- Unclassified: `sprk_budget`, `sprk_organization`, `contact`, `account`, `sprk_reportcard`.
- Mirrors: `Services/Dataverse/CoreAncestorResolver.cs` and `CORE_RECORD_ENTITIES` (`src/client/shared/Spaarke.UI.Components/src/services/PolymorphicResolverService.ts:880`), pinned together by a test.

Generic framework tables:
- `sprk_RecordType_Ref` (`sprk_recordlogicalname`, `sprk_recorddisplayname`, `sprk_recordtypecode`, `sprk_recordtypename`, `sprk_regardingfield`, `sprk_regardingrecordnumberfield`, `sprk_recorddisplaynamefield`). It is the target of every `sprk_regardingrecordtype`. ADR-024: admin-configurable, "add new entity types without schema changes".
- `sprk_ReportingEntity` (`sprk_logicalname`, `sprk_schemaname`, `sprk_displaynameplural`), `sprk_ReportingView`, `sprk_GridConfiguration` (`sprk_entitylogicalname`, `sprk_gridid`, `sprk_configjson`), `sprk_AppRoleModuleMap` (`sprk_approlename`, `sprk_modulecode`), `sprk_WorkspaceLayout`, `sprk_NavItem`, `sprk_userentityassociation`.

Console / LegalWorkspace:
- Sections are registered in code. `src/solutions/LegalWorkspace/src/sectionRegistry.ts:130-148` lists 18: getStarted, quickSummary, latestUpdates, todo, documents, matters, projects, invoices, workAssignments, communications, dailyBriefing, calendar, composeEditor, email, reconciliation, worklist, decisionRecords, analysisHub.
- One `sections/<x>.registration.ts` per entity. Wizard-pickable catalog: `SECTION_METADATA_CATALOG`.
- So each record type has hard-coded registration. `sprk_GridConfiguration` and `sprk_WorkspaceLayout` rows carry only per-grid and per-layout data.
- Create wizards, one solution each in `src/solutions/`: CreateMatterWizard, CreateProjectWizard, CreateInvoiceWizard, CreateEventWizard, CreateTodoWizard, CreateWorkAssignmentWizard, CreateReportCardWizard. No agreement section or wizard.

## 3. Service request and intake

- Entity `sprk_ServiceRequest` (`SM/Entities/sprk_ServiceRequest/Entity.xml`); doc `docs/data-model/sprk_servicerequest.md`.
- Columns: `sprk_name`, `sprk_servicerequestnumber`, `sprk_requesttype`, `sprk_intakedata` (JSON, field-secured), `sprk_intakechannel`, `sprk_intakestage`, `sprk_currentrun` (-> `sprk_processingjob`), `sprk_sendemailupdates`, `sprk_correlationid`, `sprk_direction`, `sprk_disposition`, `sprk_responseduedate`, `sprk_requestedby`, `sprk_assignedtointernal` (-> contact), `sprk_assignedtoexternal`, `sprk_recordsummary`.
- Regarding lookups: account, communication, contact, invoice, matter, organization, project, todo, workassignment.
- `sprk_requesttype`: NDA Assessment 100000000, Invention Submission 100000001, Policy Question 100000002, Trademark Search 100000003 (`sprk_servicerequest.md:22`).
- Wizards for all four exist: `src/client/external-spa/src/intake/intakeRegistry.ts:28-49`; `inventionModel.ts`; `TrademarkSearchWizard`. The BFF maps 100000001 to harness key "invention-submission" (`Services/Intake/IntakeRunJobHandler.cs:59`).
- Channel: Front Door 100000000, Console 100000001, Email 100000002, Copilot 100000003.
- Stage (BFF-written, column-secured): Submitted 100000000, In review 100000001, Needs triage 100000002, Awaiting approval 100000003, Returned 100000004, Closed 100000005.
- Pipeline code: `src/server/api/Sprk.Bff.Api/Services/Intake/` (IntakeRequestSubmitService, IntakeRunJobHandler, IntakeApprovalService, IntakeSubjectClassifier, `Harnesses/` with IIntakeHarness, IntakeHarnessRegistry and only `Nda/`) and `Api/Intake/IntakeSubmitEndpoints.cs`.
- Project docs: `projects/spaarke-intake-pipeline-r1/spec.md`. `projects/spaarke-legal-front-door-r1/` holds only README, market-survey, phasing-roadmap.
- `spec.md:52`: "Phase 4 harnesses (invention, trademark, policy) -> r2". Only the NDA harness is built.
- Approval: Work Item via `IActionSeam.CreateTaskAsync`, plus Decision Records, ending at Awaiting approval (`spec.md:226-236`).
- Scoring: none on the request. `check_outputs` (`spec.md:212`) and the Needs triage stage are the only evaluation steps.
- Request to matter conversion: none in `Services/Intake` (no `sprk_matter` reference).
- Generic create path: `Services/RecordCreation/RecordCreationService*.cs`, used by `ChildRecordEndpoints.cs`, `EventEndpoints.cs`, `DataverseDocumentsEndpoints.cs`.
- Field Mapping Framework:
  - `sprk_FieldMappingProfile`: `sprk_sourcerecordtype` and `sprk_targetrecordtype` (lookups), `sprk_capabilitymode`, `sprk_defaultvalue`. Rules in `sprk_FieldMappingRule`.
  - API: `Api/FieldMappings/FieldMappingEndpoints.cs`, queried by SourceEntity and TargetEntity.
  - Doc: `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`.

## 4. Event, document and communication parents

All three use the ADR-024 dual-field pattern: one typed lookup per parent type (mutually exclusive) plus resolver fields.
- Resolver fields: `sprk_regardingrecordtype` (lookup to `sprk_recordtype_ref`), `sprk_regardingrecordid` (text), `sprk_regardingrecordname`, `sprk_regardingrecordurl`, `sprk_regardingrecordnumber`. `sprk_event` also has `sprk_regardingrecordtypelogicalname`.
- Sources: `.claude/adr/ADR-024-polymorphic-resolver-pattern.md`; `docs/data-model/sprk_event-related-tables.md:98-99`.

| Table | Typed regarding lookups (from Entity.xml) |
|---|---|
| sprk_event | account, agreement, analysis, budget, communication, contact, event, invoice, matter, organization, project, reportcard, servicerequest, workassignment (14) |
| sprk_communication | account, analysis, budget, event, invoice, matter, organization, person, project, reportcard, servicerequest, workassignment (12) |
| sprk_document | `sprk_matter`, `sprk_relatedmatter`, `sprk_project`, `sprk_relatedproject`, `sprk_invoice`, `sprk_relatedinvoice`, `sprk_workassignment`, `sprk_relatedworkassignment`, `sprk_relatedagreement`, `sprk_relatedcommunication`, `sprk_relatedcontact`, `sprk_relatedevent`, `sprk_relatedorganization`, `sprk_relatedservicerequest`, `sprk_relatedtodo`, `sprk_relatedvendororg`, `sprk_parentdocument` |

- Each new parent type needs a new lookup column on every child table that can point at it.
- A new core type also needs entries in `CoreAncestorResolver.CoreAncestorLookups` and `PolymorphicResolverService`.
- Communication wiring for a new target: `Services/Communication/CommunicationService.cs` (`RegardingLookupMap`) and `IncomingAssociationResolver.cs` (`RegardingFieldPriority`, `GetPrimaryNameField`). Worked example: `docs/data-model/sprk_servicerequest.md` section 4.
- `sprk_EventType_Ref` (`sprk_eventtypecode`, `sprk_requiresbasedate`, `sprk_requiredduedate`, `sprk_fieldconfigjson`, side-pane form GUIDs). Related: `sprk_EventSet`, `sprk_EventLog`, `sprk_EventToDo`. Date columns: `docs/data-model/sprk_event-date-columns.md`.

## 5. Parties

- No `sprk_matterparty`, `sprk_party` or connection-role tables exist. `sprk_party` is named only as a design target in `docs/architecture/INSIGHTS-ENGINE-ARCHITECTURE.md:488`.
- A matter has fixed lookup slots only (section 1). No client or opposing-party column exists.
- `sprk_Organization`: `sprk_organizationname`, `sprk_organizationtype` (-> `sprk_OrganizationType_Ref`), `sprk_primarycontact1/2`, `sprk_billingcontact`, `sprk_domain`.
- `sprk_ContactOrganization`: `sprk_contact`, `sprk_organization`, `sprk_role` (option set), `sprk_isprimary`, `sprk_startdate`, `sprk_enddate`, `sprk_contacttype` (-> `sprk_ContactType_Ref`), `sprk_organizationtype`. It links a contact to an organization over time.
- Others: `sprk_AccountType_Ref`, `sprk_UserType_Ref`, `sprk_CommunicationParticipant`.
- `sprk_externalidentifier`: `sprk_identifiertype`, `sprk_identifiervalue`, `sprk_normalizedvalue`, `sprk_issuingorganization`, `sprk_issuingsystem`; regarding lookups to matter, project, invoice, workassignment. It holds identifiers for a record.
- `MembershipFieldDiscoveryService.cs` (ADR-034) auto-discovers the `sprk_assigned*` columns as membership.

## 6. Existing IP-specific schema or code

- No patent, trademark, family, annuity, PCT or application-number tables or columns. `sprk_CountryRegion_Ref` has `sprk_countryregionname` only. No jurisdiction table.
- Hits:
  - `SM/Entities/sprk_ServiceRequest/Entity.xml:1776` - option "Trademark Search".
  - `SM/Entities/sprk_Document/Entity.xml:1938,1946` - option labels "Patent" and "Trademark".
  - `SM/Entities/sprk_documenttype_ref/Entity.xml:443` - example code `IPPAT_PATENT_APPLICATION`.
  - `docs/data-model/sprk_billingcode.md:73-74` - UTBMS IP Patent Prosecution (23 codes) and UTBMS Trademark (34 codes) packs (`scripts/seed-data/reference/packs`).
  - Client: `src/client/external-spa/src/intake/inventionModel.ts`, `TrademarkSearchWizard`.
  - Docs only: `docs/architecture/INSIGHTS-ENGINE-ARCHITECTURE.md`, `SPAARKE-MCP-SERVER-ARCHITECTURE.md`, `SPAARKE-AI-SURFACES-AND-PACKAGING.md`.

## 7. Reference tables (`*_Ref`)

- In SM: AccountType, ContactType, CountryRegion, DocumentType (also lower-case `sprk_documenttype_ref`), EventType, MatterSubtype, MatterType, OrganizationType, PracticeArea, ProjectType, RecordType, UserType. Also `sprk_AgreementType`, `sprk_TriageCategory`, `sprk_CommunicationChannelRef`.
- Shape: `sprk_<x>_refid`, `sprk_<x>code`, `sprk_<x>name`, statecode, statuscode.
- Seeding: JSON in `scripts/seed-data/reference/` (`sprk_eventtype_ref.json`, `sprk_agreementtype.json`, `sprk_approlemodulemap.json`, `sprk_communicationrule.json`, `sprk_emailupdatefield.json`, `sprk_gridconfiguration.json`, `sprk_reportingentity.json`, `sprk_reportingview.json`, `sprk_triagecategory.json`, `packs/`), exported by `Export-ReferenceData.ps1`. Also `scripts/seed-data/manifest.yaml`, `Invoke-SeedManifest.ps1`, `Deploy-TypeLookups.ps1`.
- No JSON for `sprk_recordtype_ref`, matter type or practice area was found in that folder. Demo data resolves record types by table name (`scripts/demo-data/DemoDataLib.ps1:27,577`).

## 8. Billing and fees

- `sprk_Budget` (`sprk_matter`, `sprk_project`, `sprk_totalbudget`, `sprk_budgetcategory`, `sprk_budgetperiod`, start and end dates, `sprk_budgetyear`, `sprk_budgetstatus`, `sprk_currency`), `sprk_BudgetBucket` (`sprk_budget`, `sprk_bucketkey`, `sprk_amount`, period start and end), `sprk_BudgetRevision`.
- `sprk_Invoice` (`sprk_matter`, `sprk_project`, `sprk_feestotal`, `sprk_expensestotal`, `sprk_approvedtotal`, `sprk_regarding*`). `sprk_BillingEvent` holds invoice lines (`sprk_matter`, `sprk_project`, `sprk_amount`, `sprk_activitycode`, `sprk_taskcode`, `sprk_expensecode`, `sprk_vendororg`).
- Others: `sprk_invoiceapproval`, `sprk_invoicecorrection`, `sprk_invoicesubmission`, `sprk_billingcode`, `sprk_billingcodeset`, `sprk_billingexport`, `sprk_ebillingsetting`, `sprk_ebillingoverride`, `sprk_ratecard`, `sprk_ratecardrate`, `sprk_Timekeeper`, `sprk_SpendSnapshot`, `sprk_SpendSignal`.
- Docs: `docs/data-model/sprk_financial-related-entities.md`, `sprk_budget.md`, `sprk_invoice.md`, `sprk_billingevent.md`.
- No fee-schedule, annuity or deadline-fee table exists.

## 9. Cross-record lists

- DataGrid framework (`docs/architecture/SPAARKE-DATAGRID-FRAMEWORK-ARCHITECTURE.md`): one entity per grid. It resolves a source FetchXML (savedquery, inline, or savedquery-set) and overlays the parent-context filter, host filters, the membership filter and filter chips (lines 130-156).
- A host-supplied `rowSource` callback is the escape hatch (line 242).
- The doc has no multi-entity or union capability. Cross-entity views rely on the denormalized resolver fields (ADR-024: "for unified cross-entity views").
- Other cross-entity surfaces: AI Search (`sprk_searchindexname`, `sprk_searchprofile`, `sprk_ai_search_index` columns), `sprk_Signal`, the worklist and reconciliation sections.

## 10. Security model (mechanism names)

From `docs/architecture/uac-access-control.md` and `docs/data-model/`:
- Dataverse roles, teams, business units, record sharing (Plane 1).
- `sprk_issecure`, `sprk_accesspermission` (Standard 100000000, Limited 100000001, Restricted 100000002) and `sprk_securitybu`; a Secure Record Owners team (line 229).
- `sprk_assignedaccess` (grant ledger), `sprk_noaccessentry` (ethical wall plus per-child revocation, enforced on the three roots project, matter, work assignment), `sprk_externalrecordaccess` (external grants).
- Core-ancestor stamp on child rows (`sprk_regardingproject`, `sprk_regardingmatter`, `sprk_regardingworkassignment`, `sprk_regardingservicerequest`), kept fresh by `CoreAncestorRestamper` and `CoreAncestorStampReconciliationJob`.
- `sprk_userentityassociation` (membership junction), `MembershipFieldDiscoveryService` (ADR-034), `RecordOwnershipResolver`, field-security profile "Spaarke BFF-Managed Field Writers".
- Plane 2 is SPE container access (`sprk_containerid`, BFF `AuthorizationService`). Plane 3 is AI Search.
- Writes go through the BFF only, with no plugins (ADR-002; `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`).
- Per-table rules: `docs/data-model/access-inheritance.md`, `child-access-permission.md`.

## 11. Table count and guidance

| Item | Count |
|---|---|
| Entity folders in SpaarkeMaster | 144 |
| OOTB among them (Account, appnotification, BusinessUnit, Contact, Email, SystemUser) | 6 |
| Custom `sprk_` tables | 138 |
| Relationship definitions | 1301 |
| Other: `src/solutions/SpaarkeCore/entities` folders | 10 |

- Guidance: `docs/procedures/SPAARKE-SOLUTION-RELEASE-PROCESS.md:88` (Minor version bump for a new table; SpaarkeMaster 1.3.0.0 at line 184); root `CLAUDE.md` section 11 (component justification); ADR-024 (polymorphic parents).
- A table the BFF stamps needs `scripts/Set-ChildRecordCreatorPersonSchema.ps1 -Verify` to pass first (`docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md:1081`).
- Schema scripts follow the `scripts/Set-*Schema.ps1` and `Deploy-*Entity.ps1` pattern.
- No single "how to add a table" guide was found.
