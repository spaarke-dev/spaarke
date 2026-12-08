# sprk_agentprofile, sprk_agentprofileversion and the contracts-agent run columns

> **Project**: specialist-legal-agents-contracts-r2, task 002 (FR-05, FR-15, FR-17; design section 3.2)
> **Last Updated**: 2026-12-06
> **Status**: Authored in the solution source only. **Nothing is imported to DEV.** The DEV import is task 040 and needs the owner's go.
> **Solution files**: `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_agentprofile/`, `.../sprk_agentprofileversion/`, the new columns in `.../Entities/sprk_playbookrun/Entity.xml`, relationships under `.../Other/Relationships/`, root components in `.../Other/Solution.xml`.
> **Data files**: `infra/dataverse/sprk_agreementtype-rows.json`, `scripts/seed-data/reference/sprk_agreementtype.json`, `infra/dataverse/agreement-practice-map.json`.

The layered attorney profile (firm, role, person, matter) is stored in two new tables. A run record names the profile version it used. The tables are **written only by the BFF** (ADR-002, no Dataverse plugins): the layer compiler, the ratchet check and rollback live in the BFF write path (task 030 and the profile tasks), never in the client or in Dataverse. A client write cannot raise authority because users have no Create or Write privilege on either table.

## sprk_agentprofile (Agent Profile)

User-owned (like `sprk_policy`), entity set `sprk_agentprofiles`, primary name `sprk_name`, audit on. One row per layer instance. A row holds identity only; the content is in versions.

| Logical name | Type | Notes |
|---|---|---|
| `sprk_name` | Text (200), primary name, application-required | A short label (the firm, role or attorney name). |
| `sprk_layer` | Choice (local `sprk_agentprofile_sprk_layer`), application-required | Firm 100000000, Role 100000001, Person 100000002, Matter 100000003. A lower layer can only tighten the layers above it (the ratchet is enforced in the BFF compiler, not here). |
| `sprk_owneruser` | Lookup -> `systemuser` (delete RemoveLink) | The signed-in user a **Person**-layer profile applies to; the caller resolver matches on it. Empty on the other layers. Not the record owner (`ownerid`). Relationship `sprk_systemuser_sprk_agentprofile_owneruser`. |
| `sprk_matter` | Lookup -> `sprk_matter` (delete RemoveLink) | Set only on a **Matter**-layer profile. RemoveLink: if the matter is deleted the profile is inert (the resolver skips a Matter layer with no matter). Relationship `sprk_agentprofile_matter`. |
| `sprk_practicekey` | Text (50) | The practice as the topic-id prefix: `nda`, `msa`, `svc`, `lic`, `dpa`. See the practice map below. Not a selector in Phase 1: there is **one active Firm row** holding every practice's positions (owner decision 2026-12-07), and it leaves this column empty; a second active Firm row refuses every profile (`PROFILE_INVALID`). |
| `sprk_activeversion` | Lookup -> `sprk_agentprofileversion` (delete RemoveLink) | The version in force. Set by the BFF only, in the same request that activates or rolls back a version. Relationship `sprk_agentprofile_activeversion`. |
| `sprk_roleprofile` | Lookup -> `sprk_agentprofile` (self, delete **Restrict**) | Set only on a **Person**-layer profile: the **Role**-layer profile that applies to that person (owner decision 2026-12-07). Set by the BFF only (profile page, tasks 030/031). Not versioned: it is the row's data, so it applies even before the person's own layer has an active version. The resolver follows it from the caller's own Person row only; a link to a missing, inactive or non-Role row refuses the profile (`PROFILE_INVALID`) rather than dropping the role. Ignored on other layers. Restrict: a role profile a person still names cannot be deleted. Deactivating a Role row refuses the profile of every person who still names it until they are relinked (fail closed, at fleet scale); deactivating a Person row stops its link being followed, so the write path refuses that while a role is named. Relationship `sprk_agentprofile_roleprofile`. |
| `statecode` / `statuscode` | State / Status | Active (state 0, status 1), Inactive (state 1, status 2). Retire a profile by deactivating it; a profile with versions cannot be deleted. |

## sprk_agentprofileversion (Agent Profile Version)

User-owned, entity set `sprk_agentprofileversions`, primary name `sprk_name`, audit on (the JSON columns have field audit off: the version row is itself immutable history and the bodies are large). A version is **immutable once written**; a change writes a new version and moves `sprk_activeversion`.

| Logical name | Type | Notes |
|---|---|---|
| `sprk_name` | Text (200), primary name, application-required | A short label (the profile name and version number). |
| `sprk_agentprofile` | Lookup -> `sprk_agentprofile` (delete **Restrict**), application-required | The profile the version belongs to. Restrict: a profile that has versions is retired, not deleted. Relationship `sprk_agentprofileversion_agentprofile`. |
| `sprk_versionnumber` | Whole number 1 to 10000, application-required | Version within the profile, starting at 1. |
| `sprk_layerjson` | Multiline text (1,000,000) | This layer's body in this version: positions, authority limits and the other settings the layer sets. |
| `sprk_compiledjson` | Multiline text (1,000,000) | The profile compiled under the ratchet (all layers merged). What a run reads. |
| `sprk_ratchetresult` | Multiline text (100,000) | What the ratchet check found when the version was compiled (JSON: passed or refused, and any position a lower layer tried to loosen). Interpreted as JSON, not a choice, because it must name the positions involved. |
| `sprk_modeltier` | Choice, global `sprk_aimodeltier` (Fast / Standard / Reasoning) | The tier every run of the version uses (FR-03). **No default**: an empty tier refuses at run time. Reuses the existing global option set. |
| `createdon` | Date and time (system column) | "Created on". The system column is used; no custom column is added. |
| `statecode` / `statuscode` | State / Status | Active / Inactive. |

The shape of the JSON bodies is owned by the BFF compiler (the profile tasks), not by this schema.

## New columns on sprk_playbookrun (AI Run)

`sprk_playbookrun` stays the one AI-run record, written only through `PlaybookRunRecordStore` (FR-05, ADR-039 amendment 2026-11-25). Six columns are added; **all optional**, so every existing writer and row is unaffected.

| Logical name | Type | Notes |
|---|---|---|
| `sprk_profilehash` | Text (128) | The compiled profile's version hash (`CompiledAgentProfile.VersionHash`): `sha256:` + 64 hex over every compiled layer (firm, role, person, matter) and the compiler version. Names exactly which layer versions the run used: recompiling a candidate set of versions reproduces it (FR-15; owner decision 2026-12-08). Empty when the run used no profile. Written by `ReviewIdentityService` (task 012); refused, never truncated, when over length. |
| `sprk_profileversion` | Lookup -> `sprk_agentprofileversion` (delete **Restrict**) | The most specific profile version the run compiled (the person or matter layer when present, else the firm's); `sprk_profilehash` names the whole set. Restrict: a version a run names cannot be deleted (provenance). Relationship `sprk_agentprofileversion_playbookrun_profileversion`. Empty when the run used no profile. Note: `sprk_userprofile` also has a `sprk_profileversion` (a whole number, the questionnaire schema version); the two are on different tables and unrelated. |
| `sprk_gatedecision` | Text (100) | What the one confirmation gate decided: the `GateOutcome` name (`Execute`, `ExecuteWithUndo`, `ConfirmDialog`, `Elicit`, `HonestBlock`). Empty when no gated step ran. Text rather than a choice so a new outcome needs no schema change. |
| `sprk_routecode` | Text (50) | The server-issued route code, derived from the run id and checked by lookup (FR-13). Stored in the canonical ASCII form `SPK-C-XXXX` (four Crockford base32 characters); replies show it as `⟨SPK·C·XXXX⟩`. Filterable. Written by `ReviewIdentityService` (task 012). |
| `sprk_reviewref` | Text (100) | The server-issued review id returned with a contract review result (FR-06): `spk-rv-` + the run id (32 hex). Filterable. Named `-ref`, not `-id`, because it is text, not a lookup (mcp-r2, 2026-12-07). |
| `sprk_conversationhash` | Text (128) | Keyed hash of `X-Microsoft-AI-ConversationId`: `h1:` + 64 hex (HMAC-SHA256, `HeaderHasher`, key from Key Vault secret `Agent-Run-Header-Hash-Key`). Empty when the header was absent; `h1:unavailable` when the header was sent but no key is configured. The raw value is never stored (NFR-02). |
| `sprk_agenthash` | Text (128) | Keyed hash of `X-Microsoft-AI-AgentId`. Empty when the caller sent none (Cowork). The raw value is never stored (NFR-02). |

**Confirmed by spaarkeai-mcp-bff-api-r2 (the owner of `sprk_playbookrun` columns), 2026-12-07**, with the review column named `sprk_reviewref`. No collision with existing run or node columns. New writes go through `PlaybookRunRecordStore` only (written on the run's own path; a write failure is logged with an outcome code and never fails the run; no worker). Creating the columns on DEV needs the owner's go (task 040). The column lengths must be at least the store's limits (route code 50, review ref 100, hashes and profile hash 128): the store refuses an over-length identity value rather than shortening it, because these values are matched exactly on read. The review reads (`GetOwnedReviewRunAsync`, `FindOwnedReviewRunsByRouteCodeAsync`, `FindOwnedReviewRunsInConversationAsync`) are starter-only, with the owner rule inside the query, and stay outside any widening of run reads to admins or document readers.

## Agreement types and the practice map

`sprk_agreementtype` gains two rows, `msa` ("Master Agreement (MSA)", sort order 110) and `dpa` ("Data Processing (DPA)", sort order 120). Both are selectable, not the fallback, and identity-only (no knowledge pack, cue or threshold). The ids are pre-minted in the mirror and the seed file; they are **not in DEV** until task 040 loads them.

`infra/dataverse/agreement-practice-map.json` maps each practice (the topic-id prefix, also `sprk_agentprofile.sprk_practicekey`) to the agreement type it reviews:

| Practice | Agreement type key | Accelerator practice folder |
|---|---|---|
| `nda` | `nda` | `nda` |
| `msa` | `msa` (new) | `msa` |
| `svc` | `services` | `services` |
| `lic` | `licensing` | `licence` |
| `dpa` | `dpa` (new) | `dpa` |

Consulting agreements review under `svc` (FR-17).

## Security-role intent

Security roles for this solution are defined in `src/dataverse/solutions/SpaarkeMaster/Roles/*.xml` (one file per role, `<RolePrivilege name="prvRead<table>" level="..." />`). Task 040 applied the user rows below (config gap `CR2-AGENTPROFILE` in `config/feature-role-privileges.json`, on DEV 2026-12-08); the external collaborator role holds nothing on either table (`config/external-collaborator-role.json` never list).

| Principal | `sprk_agentprofile` | `sprk_agentprofileversion` | `sprk_playbookrun` new columns |
|---|---|---|---|
| Users (`Spaarke Core User`, `Spaarke Basic User`, which already hold `prvReadsprk_playbookrun` at Global) | **Read at User (Basic) depth only** | **Read at User (Basic) depth only** | Read (already granted) |
| BFF application user | Create, Write, Read, Append, AppendTo (it is a System Administrator, see `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`; no role file is needed) | the same | Create, Write through `PlaybookRunRecordStore` |
| Any other role | none | none | none |

- **No user holds Create, Write, Delete, Assign or Share** on either table. That is what stops a client write from raising authority (FR-15, ADR-002 WP-3).
- **Read depth: User (Basic), decided by the owner 2026-12-07.** A person-layer version carries an attorney's positions; Global would let every user read every attorney's layer through the Web API. User depth means a user can read only rows they **own** (`ownerid`). The BFF creates these rows with its application identity, so by default it owns them and users can read none directly. That is fine: the profile Code Page and the resolver both read through the BFF. If an attorney should also be able to read their own Person row directly, task 030 must set `ownerid` to that attorney on the Person row and its versions; Firm, Role and **Matter** rows stay owned by the BFF and are never assigned to a person. A Matter-layer row names a matter (`sprk_matter`) and may hold positions written for that matter, so it must not become readable through a role (uac-r2 condition, 2026-12-08); a row or version that would embed text or ids from a matter, document or other record beyond that one lookup goes back to uac-r2 for record-family ownership.
- The table is not yet in the write-path invariant registry (`DATAVERSE-WRITE-PATH-ARCHITECTURE.md` section 5). Task 030 registers the invariants (one server-side owner each) when it adds the write path.

## What is not in the solution files yet

- **No form and no view** is authored for either table. Both are written and read through the BFF and the profile Code Page, not a model-driven form. If the import shows the tables need a default view in an app, add it then.
- The solution `Version` in `Other/Solution.xml` is not bumped here; the bump belongs to the import task (040).
- `sprk_agentprofile.sprk_activeversion` and `sprk_agentprofileversion.sprk_agentprofile` reference each other. The import creates both tables first and the lookups after; no manual step is expected, but check the import log.
