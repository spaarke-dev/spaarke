# Dev-to-new-stamp parity audit — 2026-12-05

**Question (owner, 2026-12-05):** for all of the changes on dev, would a NEW customer environment get them automatically from provisioning?

**Answer:** not yet. Four read-only audits found gaps in every area.

**Method:** each audit compared spaarkedev1 / spaarke-bff-dev with what the pipeline delivers:
- H6 imports SpaarkeMaster 1.3.6.0;
- H12a/b/c seed configuration rows;
- H2a/H4b/H9 deploy Azure resources and app settings;
- H3 registers Entra apps.

ACME was used as the empirical stamp, allowing for the hand-applied steps recorded in `current-task.md`. Rules: `RULES.md`. Full reports: `A-solution-components.md`, `B-configuration-data.md`, `C-azure-bff-identity.md`, `D-script-only-changes.md`. Every agent ran read-only on opus. Nothing was written to any environment.

## Gap groups (as filed)

| Group | What a new stamp misses | Effect | Fix lives in | Filed |
|---|---|---|---|---|
| **G1. Columns the BFF writes, added on dev by script** (A4, D1–D4) | `sprk_playbookrun` (runkind, parentrunid, summary, correlationid, errorcode, playbookconsumerid, regarding*, analysisactionid); `sprk_playbooknoderun` (5); `sprk_processingjob` (harnesskey, redrivecount, lastredriveon, stagingblobprefix, engineexecutionid, outputdocument, servicerequest, createdbyperson, jobtype option); `sprk_servicerequest` (intakechannel, intakestage [secured], sendemailupdates, currentrun, correlationid); `sprk_document`/`sprk_analysis` sourcestandard | Playbook-run recording and intake writes rejected on a stamp | SpaarkeMaster 1.3.7.0 | ISS-069 (#3753) |
| **G2. Field security dev has, stamps don't** (D5) | `sprk_document.sprk_parentdocument` and `sprk_relatedcommunication` secured, 3 permission rows each (`Set-DocumentPointerFieldSecurity.ps1`) | Direct writes allowed on a stamp | SpaarkeMaster 1.3.7.0 | ISS-069 (#3753) |
| **G3. Ribbons and other components only in side solutions** (A1, A2, A6–A9, A3, A5) | Dark Mode switch commands on 83 entities (SpaarkeThemeSwitchRibbons, imported on dev 2026-12-05; source only in unpushed commit 1a3b159e88); application ribbon SprkChat + SidePaneManager commands; e-billing view "Submissions needing attention"; 4 PCF controls; 8 web resources (incl. `sprk_recordprocedures`, `sprk_kpi_ribbon_actions.js`); 3 tables + columns + 4 site maps (product or legacy: owner/owning project decides) | No dark-mode switch, no global chat button, Navigator not registered on app load, missing view and pages | SpaarkeMaster (owning projects export to source) | ISS-070 (#3754) |
| **G4. Configuration rows not seeded** (B1–B22) | default chat persona `SYS-DEFAULT`; 2 topic-registry rows; 3 chat-context maps; 16 of 21 action types (table not in H12a order); ~21 playbooks + nodes (Daily Briefing Narrate, predict-matter-cost@v1, notification playbooks, …); 8 `SYS-*` tools; knowledge KNW-001..010; agreement edit-plan actions; Review Summary Memo output type; e-billing `Default` setting; communication rule; 4 email-update fields; 2 app-role module maps (external SPA entitlements); reporting entities and views; 3 Attorney Matrix field-mapping profiles; 1 policy; 2 search-index catalog rows; 15 optional chart definitions | Chat falls back (CRITICAL log), briefing narration, notification playbooks and cost prediction don't work, the assistant lacks tools, the external SPA has no entitlements, attorney matrix doesn't cascade | H12a / H12b seeds | ISS-071 (#3755) |
| **G5. App settings with no stamp source** (C3) | 152 keys on dev only. Most features run on code defaults (on); default-off features (membership event publisher, tracking footer, Agent Service, suggestion gate, category routing, auto index to RAG) stay off unless set | Unknown per key: needs a per-key decision | H4b catalog or template | ISS-072 (#3756) |
| **G6. AI model deployments** (C2) | gpt-5-reasoning, gpt-5.4-mini, gpt-5.6-luna, text-embedding-3-small | Reasoning Actions fall back to the standard model | `openai.bicep` / PinnedModelCatalog | ISS-072 (#3756) |
| **Known, already filed** | intake engine (#3210); mailboxes / communication accounts (#1562, #3620) | — | — | existing |

## Existing issues whose state the audit changes
- **#3075 ISS-039 and #3189 ISS-045:** ACME has all the seeded event-type, agreement-type, triage, grid and layout rows. Candidates to close after the owner's review. #3189's playbook part moves to ISS-071.
- **#3512 ISS-055:** fixed in SpaarkeMaster 1.3.6.0 (published 2026-12-05). Close once ACME is upgraded and checked.
- **#3542 (Mail.ReadWrite):** now in the H3 catalog.

## Dev-only by design (not gaps)
- Test and legacy solutions: SpaarkeMasterTest*, SPRKMAINDEV*, SPRKDOCINTELLIGENCE, spaarke_core, SpaarkeCore, Cr2b7d5, tooling temp solutions.
- Per-environment operator rows.
- Per-user nav items.
- Test field-mapping profiles and draft playbooks.
- Operator-only keys (`SpeAdmin__PlatformOperatorEnvironment` must never be on a stamp).
- Legacy key-based settings (stamps are keyless).
- The dev BFF app's broad Graph permissions.
- Stale dev queues `office-jobs` and `document-events`.

## Not covered (limits)
- System-table form and view changes.
- Option-set values.
- Workflows and flows.
- App-module component lists.
- App-setting values.
- The UAMI's Graph app roles.
- Why ACME lacks some rows that are in the H12a seed files (summarize-document playbooks, KNW-*, edit-plan actions). ACME may predate the current seeds, or the H12a phase skipped them: check on the next ACME run.

## Prevention
ISS-055 and every G1–G3 item have the same cause: a change is made on dev by a script or a side solution, and nothing compares dev with the SpaarkeMaster source. A recurring parity check (this audit's method, scripted) is proposed in ISS-070.
