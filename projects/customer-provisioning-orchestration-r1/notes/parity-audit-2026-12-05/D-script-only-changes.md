# D — script-only changes (dev has them, a fresh stamp does not)

## 1. Method
- Listed writer scripts under scripts/** (Set/New/Add/Create/Deploy/Register/Seed/Grant/Apply/Update/Enable-*.ps1, tests/BFF/infra/tooling excluded); `git log --since=2026-10-05` on origin/master for recent ones.
- For each, extracted every quoted `sprk_*` identifier and diffed against all `sprk_*` tokens in src/dataverse/solutions/SpaarkeMaster/** (3,522 tokens). Field-security scripts: diffed target columns against Other/FieldSecurityProfiles.xml.
- Misses checked in ControlPlane.Core handlers, provision-environment SKILL.md, deployment guide (none reference them).
- Confirmed live with Web API reads: EntityDefinitions(...)/Attributes(...) and fieldpermissions on spaarkedev1 vs spaarke-acme.
- Positive control: Set-DirectRecipientSchema.ps1 (3 ids) and Set-PrivateContextSchema.ps1 (10 ids) have 0 misses → covered by (a) since 1.3.6.0. OK.

## 2. Gap table
| # | Item (what dev has) | Fresh stamp gets it? | Evidence | Where it should come from | User-visible effect | Issue |
|---|---|---|---|---|---|---|
| 1 | sprk_servicerequest intake columns: sprk_intakechannel, sprk_intakestage, sprk_sendemailupdates, sprk_currentrun (+ rel sprk_processingjob_servicerequest_currentrun); sprk_intakestage field-secured (3 fieldpermissions) | No | scripts/Add-ServiceRequestIntakeColumns.ps1 (2026-11-27); tokens absent from SpaarkeMaster; dev: attrs yes, intakestage IsSecured=True/3 perms; ACME: attrs NO. projects/spaarke-intake-pipeline-r1/notes/010-servicerequest-intake-columns.md:11 says "solution-sync deploy step must carry the five columns ... Open item" | SpaarkeMaster | Intake engine (#3210) cannot write run state on a stamp | none for the schema (#3210 covers engine deploy only) |
| 2 | sprk_processingjob intake-run columns: sprk_harnesskey, sprk_redrivecount, sprk_lastredriveon, sprk_stagingblobprefix, sprk_engineexecutionid, sprk_outputdocument (+2 lookups/rels) and a sprk_jobtype option insert | No | scripts/Add-ProcessingJobIntakeRunColumns.ps1 (2026-11-26); dev yes (harnesskey, redrivecount, outputdocument checked), ACME NO | SpaarkeMaster | Intake runs/redrive fail on a stamp | none |
| 3 | sprk_document.sprk_sourcestandard (also targets sprk_analysis) | No | scripts/Add-IntakeSourceStandardColumns.ps1 (2026-12-01); dev yes, ACME NO | SpaarkeMaster | Intake source-standard not stored | none |
| 4 | sprk_playbookrun.sprk_runkind, sprk_parentrunid, sprk_summary (+ sprk_sequence per script) | No | scripts/dataverse/Add-PlaybookRunColumns.ps1 (2026-11-26); dev runkind/parentrunid/summary yes, ACME NO (sprk_sequence absent on both — may be on another table) | SpaarkeMaster | Prompted/coded/nested run records lack kind/parent; BFF writes to missing columns may fail | related #3660/#3178, not the schema |
| 5 | Field security on sprk_document.sprk_parentdocument and sprk_relatedcommunication (target DocumentNarrowingLinks) | No | scripts/Set-DocumentPointerFieldSecurity.ps1:269; columns not in FieldSecurityProfiles.xml; dev IsSecured=True, 3 fieldpermissions each; ACME IsSecured=False, 0 | SpaarkeMaster FieldSecurityProfiles | Users can write narrowing links directly on a stamp (security posture differs from dev) | none (#2317 is H7b lock checks, related) |

## 3. Not gaps (checked, OK)
- All other Set-*Schema*.ps1 (AccessInheritance, AssignedAccessLedger, ChildRecordCreator*, ContactIdentityBinding, DocumentAccessPermission, DocumentAnalysisCascade, DocumentRelocation, ExternalAccessContactSecurity, ExternalInvite*, NoAccessSystemUserSubject, RecordCreatorPerson, RecordNumbering, WorkforceHomeIdentity): all ids in SpaarkeMaster.
- All scripts/ebilling/Deploy-*/Set-* schema and field-security scripts: ids present (ProcedureSchema misses are "NEVER CREATED" check names, not on dev).
- Field-security scripts AccessMarker, DocumentNarrowing, InvoiceFamily, ReportCatalog, SecureFlag, ThreadFlag, Ebilling*: target columns in FieldSecurityProfiles.xml (other misses are exclusion-list tables).
- Deploy-WizardCodePages.ps1: DEV ONLY entries (sprk_authredirect/authbridge) carry SpaarkeMaster webresourceids; sprk_corporateworkspace retired (commented out).
- Create-AiChatContextMapEntity / Deploy-OutputTypes / Update-CopilotEntityDescriptions misses are relationship names or text, not missing schema.

## 4. Dev-only by design
- sprk_accessevent (Deploy-AccessEventEntity.ps1), sprk_triggerphrases, sprk_scope.sprk_capabilities/searchguidance: absent on dev too — stale/retired scripts, not gaps.
- Remove-*/Invoke-*Backfill/Migrate-* scripts: upgrade-only, not audited for guide coverage.

## 5. Confidence + not checked
High for gaps 1–5 (repo + live). Token-diff only catches missing identifiers; NOT checked: option-value inserts (sprk_jobtype, sprk_nodetype via Add-*NodeTypeOption.ps1), role-privilege scripts (Set-FeatureRolePrivileges, Set-NoAccessEntryRolePrivileges, Grant-Ebilling*), ribbon/form scripts, env-var setters, seed scripts vs H12, Azure/Entra writers, projects/*/notes "run on dev" scan beyond intake-r1.
Noticed outside scope: none.
