# Phase 0 Dataverse spike: results (task 001, FR-01)

> **Date:** 2026-12-07 (dev clock 2026-12-08 UTC) · **Environment:** spaarkedev1 (dev, from `config/environments.json`) · **Auth:** the operator's own `az` login
> **Owner approval (in chat, 2026-12-07):** "yes create spike and then delete". It covers dev only and spike artefacts only: the two spike tables and their relationships, keys, choices, form and form script; test rows; and one temporary lookup to the spike right on `sprk_event`.
> **Scripts:** `notes/spikes/Set-IpSpikeSchema.ps1` (schema: `-Plan` / `-Apply` / `-Verify` / `-Remove`), `notes/spikes/Invoke-IpSpikeChecks.ps1` (items a, b, c, e), `notes/spikes/ipspikeright_form.js` (item d). Nothing was added to SpaarkeMaster source; no plugin was created (ADR-002, ADR-027).

## Verdict

| Item | FR-01 acceptance | Result | Phase 1 consequence |
|---|---|---|---|
| (a) | The hierarchical self-relationship returns the PCT → national-phase and EP → validation trees | **PASS** | Keep one hierarchical `sprk_parentright` on `sprk_ipright` (task 012). The platform refuses loops for free. |
| (b) | Retrieve and upsert by alternate key on the normalised number, including numbers printed with `/` | **PASS** | Key `office + normalised application number + IP type` as designed (task 012). Never key a printed column. Map Dataverse's duplicate-key refusal to the FR-10 error code (task 021). |
| (c) | An event regarding a right is stamped with the right's family through `CoreAncestorResolver`'s single hop | **FAIL (with reason): not provable in the spike; covered by tasks 015 and 030** | The data shape gives a one-read derivation. Today's resolver does not know the IP tables, and the spike had no family column on `sprk_event` to hold the stamp. No schema change is needed. |
| (d) | One main form shows and hides sections by filing type | **PASS** | Section switching by filing type works on load and on change (task 040). Note that the form auto-saves when a dialog closes (see (d)). |
| (e) | The §5.5.4 worked examples can be entered with no free-text classification | **PASS** (20 of 20 rows) | One filing-type choice per right is enough. No combination fields are needed. |

FR-01 is **not fully passed**, because (c) could not be shown end to end. The task's escalation trigger applies; see "Escalation" at the end.

## What was built in dev

| Artefact | Detail |
|---|---|
| `sprk_ipspikefamily` | User-owned table with a primary name only. |
| `sprk_ipspikeright` | User-owned table with these columns: `sprk_iptype` (local choice, 5 values); `sprk_officecode` (ST.3 code, text); `sprk_filingtype` (local choice holding the **47** filing types of design §5.5.4, with labels such as `US-PAT-CON  Continuation`); `sprk_applicationnumber` (printed); `sprk_applicationnumbernorm` (normalised); `sprk_entitysize` and `sprk_markform` (local choices); `sprk_designcount` (whole number). |
| `sprk_ipspikefamily_ipspikeright` | 1:N; lookup `sprk_regardingipspikefamily` on the right. It mirrors the design's `sprk_regardingipfamily` stamp. |
| `sprk_ipspikeright_parent` | 1:N self-relationship, **`IsHierarchical = true`**, lookup `sprk_parentright`. |
| `sprk_ipspikeright_sprk_event` | **Temporary** lookup `sprk_regardingipspikeright` on `sprk_event`, for item (c). |
| `sprk_ipspikeright_identity` | Alternate key on `sprk_officecode + sprk_applicationnumbernorm + sprk_iptype`. Index status **Active**. |
| `sprk_ipspikeright_printed` | Alternate key on `sprk_officecode + sprk_applicationnumber + sprk_iptype`. Index status **Active**. Negative control for (b). |
| Main form of `sprk_ipspikeright` | The auto-created main form, rewritten: one tab with the sections `sec_general`, `sec_us_patent`, `sec_trademark` and `sec_design`, and an onload handler `IpSpike.onLoad`. |
| `sprk_/ipspike/ipspikeright_form.js` | Spike-only web resource (JScript). |
| Test rows | 4 families; 20 worked-example rights; 3 rights for (b) (one upserted, two with no number); 1 `sprk_event` row. |

All artefacts were created with no solution header, so they sit in the Default Solution only.

## (a) Hierarchy: PASS

The 20 worked-example rights were written with their procedural parents from the fixtures. FetchXML hierarchy operators were then run against the `sprk_ipspikerightid` column:

| Query | Returned | Expected | Result |
|---|---|---|---|
| `under` PCT (`pat-wo-pct`) | pat-cn-div, pat-cn-np, pat-ep-epct, pat-ep-up, pat-gb-val, pat-us-con, pat-us-ns | same | PASS |
| `under` Euro-PCT (`pat-ep-epct`), i.e. EP → validation | pat-ep-up, pat-gb-val | same | PASS |
| `above` CN divisional (`pat-cn-div`) | pat-cn-np, pat-wo-pct | same | PASS |
| `eq-or-under` Madrid IR (`tm-wo-ir`) | tm-cn-md, tm-em-md, tm-jp-md, tm-wo-ir | same | PASS |
| `under` Hague IR (`dsg-wo-ir`) | dsg-jp-hd, dsg-us-hd | same | PASS |

Two more results:
- **Loop refusal.** Setting the PCT's parent to its own grandchild (`pat-cn-div`) was refused by the platform with `0x80040387` "Creating this parental association would create a loop in this entity hierarchy." The BFF does not need its own cycle check for the parent.
- **The relationship can be created.** Creating the hierarchical self-relationship through `RelationshipDefinitions` with `IsHierarchical: true` succeeded on a new table. The one-per-table limit (project gotcha) was not re-tested.

## (b) Alternate keys: PASS

The test number was **US 17/123,456**, normalised `17123456`, IP type Patent. Each request and its result:

| Request | Result |
|---|---|
| `PATCH sprk_ipspikerights(sprk_officecode='US',sprk_applicationnumbernorm='17123456',sprk_iptype=659490000)`: upsert of a row that does not exist | **204**: created |
| The same `PATCH` again with a new name | **204**: updated the **same** row (same entity id) |
| `GET` by the identity key | **200**: returned the row with printed `17/123,456` |
| `GET` by the **printed** key, `'17/123,456'` | **400** `0x80060888` "Bad Request - Error in query syntax." |
| `GET` by the printed key, percent-encoded `17%2F123%2C456` | **400**, same error |
| `PATCH` (upsert) by the printed key, percent-encoded | **400**, same error |
| Control: `GET` by the printed key, `'PCT/US2025/000100'` (slash, no comma), raw and encoded | **400**, same error |
| Control: `GET` by the printed key, `'EP25000100.7'` (no slash) | **200**: the printed key itself works, so the **slash** is the cause |
| Control: FetchXML `eq` filter on the printed column, `17/123,456` | Row found. Searching by printed number works through a filter, just not as a key |
| `POST` of a second row with the same office, normalised number and type | **412** `0x80060892` "Entity Key Identity (office + normalised number + type) violated … A duplicate record cannot be created." |
| `POST` of two rows at US / Patent with **no** number (Planned rights) | **204 / 204**: both written, so the key does not block rows whose numbers are still blank |

What this means:
- A key on a printed column can be **created** (index Active). It only fails at retrieve and upsert time, so a wrong key would not be caught when the schema is built. Task 012 must key the normalised columns only.
- The key accepts a local choice column (IP type) and a text column (office code). Phase 1 makes the office a **lookup** to `sprk_countryregion_ref`. Lookups are a supported key column type, but the spike did not test one, because it would have needed a third table outside the approval. Task 012 should confirm a lookup-based key retrieves and upserts the same way.
- The duplicate refusal is HTTP 412 with platform code `0x80060892`. The BFF write path (task 021) should map it to the FR-10 duplicate-identity error and must not retry it. The reference-number allocator (FR-15, task 024) retries only on its own key.

## (c) Family stamp in one hop: FAIL (with reason): not provable in the spike; covered by tasks 015 and 030

**What was shown in dev:**
- A `sprk_event` row (`IP SPIKE TEST …`) was created regarding the spike right `pat-us-con` through the temporary typed lookup `sprk_regardingipspikeright`. Result: **204**, and the lookup reads back as the right's id. So an event can regard a right through a typed lookup, as ADR-024 requires.
- The resolver's intermediate rule was mirrored: read the target's root column, then stop. One read of the right (`_sprk_regardingipspikefamily_value`) returned the family id `af3fd541-…`, which equals the expected `fam-pat` family. The script counted **exactly one read**, and there was no walk to a grandparent. The right holds its family directly, so the chain event → right → family is one hop by construction. This is ADR-034's rule with no amendment.
- None of the event's four existing core stamp columns were set (0 of 4), as expected.

**Why this is not the full acceptance:**
1. **The event cannot hold the stamp yet.** `sprk_event` has no family lookup (`eventHasFamilyStampColumn: false`). The owner's approval covered only a lookup to the spike *right*, so no stamp column was created. The stamp column is `sprk_regardingipfamily` on event, document and communication, and task 015 adds it.
2. **The real `CoreAncestorResolver` cannot derive a family today**, so it cannot be run against the spike without a BFF change. The brief forbids that change.
   - `DeriveStampsAsync` returns `Unclassified` with no read for any table missing from `IntermediateRootColumns` (`CoreAncestorResolver.cs` ~line 661). `sprk_ipright` is not in it.
   - `StampColumnFor` looks the root up in `CoreAncestorLookups` with `First(...)` (~line 412), so an `sprk_ipfamily` root would throw.
   - Task 030 adds `("sprk_ipfamily", "sprk_regardingipfamily")` to `CoreAncestorLookups` / `CORE_RECORD_ENTITIES` (pinned) and `["sprk_ipright"] = [("sprk_regardingipfamily", "sprk_ipfamily")]` to `IntermediateRootColumns`.
   - Those are **data rows in tables the derivation already reads**, not new logic.
3. **Evidence that the code path is one hop.** The existing resolver suite was run unchanged: `dotnet test --filter CoreAncestorResolverTests`, **71 of 71 passed**. These tests cover:
   - `Derivation_TakesExactlyOneHop`: exactly one `RetrieveAsync` on the intermediate, then stop;
   - `ChildOfChild_DerivesTheMatterAncestor`: an intermediate's root becomes the child's stamp;
   - `UnclassifiedTarget_TakesNoReadAndIsNotAnError`: today's behaviour for a right;
   - `ApplyStamps_SurfacesAnAncestorTheHostCannotStoreInsteadOfSwallowingIt`: what happens when a host such as the spike `sprk_event` lacks the stamp column.

**Assessment:** nothing found contradicts design §10.2. No column or relationship changes for Phase 1. The end-to-end proof is already an acceptance criterion of task 030: "an event … regarding the right carry the same family stamp after one hop" and "a write whose family stamp cannot be derived is refused". Under the task's rule, however, an item not shown is a fail. It is escalated below.

## (d) Form sections by filing type: PASS

The script `ipspikeright_form.js` (onload handler, plus `addOnChange` on `sprk_filingtype`) reads the filing-type code from the choice label. It then shows or hides three sections:
- `sec_us_patent` (entity size) for the US filing types that need entity size;
- `sec_trademark` for `*-TM-*`;
- `sec_design` for `*-DES-*`.

It was observed live in dev in the operator's signed-in browser, with the record opened as a dialog. The spike table is in no app's site map, so a direct record URL is refused with "no permission"; that is expected.

| Record | Filing type | Sections rendered |
|---|---|---|
| `pat-us-con` | `US-PAT-CON  Continuation` | Right + **US patent facts** (trademark and design hidden) |
| `pat-us-prov` | `US-PAT-PROV  Provisional application` | Right only |
| `tm-em-md` | `XX-TM-MD  Madrid designation` | Right + **Trademark** |
| `dsg-eu` | `EM-DES-RCD  EU design` | Right + **Design** |
| `pat-us-prov`, on change to `US-PAT-UTIL` | (changed in the form) | **US patent facts** appeared immediately |

Observations for task 040:
- Hidden sections are **not rendered in the DOM** at all. Tests and UI automation must check visibility through `formContext`, not by looking for the element.
- **The form auto-saves when its dialog closes.** The on-change test was not meant to be saved, but closing the dialog saved `pat-us-prov` as `US-PAT-UTIL` (modifiedon 02:59 UTC). That was a spike test row, deleted with the table, and the (e) evidence had already been captured.
- So a model-driven form writes straight to Dataverse. This confirms task 040's rule that classification, number, family, parent and lifecycle fields are **read-only** on the forms. Its existing escalation trigger, about the write pattern for model-driven saves on BFF-owned tables, is the right gate.
- The product script reads the section list from `sprk_ipfilingtype_ref` (design §5.5.2), not from a label prefix as the spike did.

## (e) Worked examples with no free-text classification: PASS

The worked-example fixtures were loaded: `tests/fixtures/ip-module/patent-family.json`, `trademark-madrid.json` and `design-hague-eu.json` (task 002).

- **20 of 20 rights written; 0 failed.** Every right read back with exactly one `sprk_filingtype` value (0 without one).
- The filing-type choice holds all **47** codes of design §5.5.4. Every fixture code mapped to one option, with no fallback.

| Fixture | Rights (filing type @ office) |
|---|---|
| Patent family | US-PAT-PROV@US, WO-PAT-PCT@WO, US-PAT-NS@US, US-PAT-CON@US, EP-PAT-EPCT@EP, EP-PAT-UP@EP, XX-PAT-VAL@GB, XX-PAT-NP@CN, XX-PAT-DIV@CN |
| Trademark | US-TM-APP@US, WO-TM-IR@WO, XX-TM-MD@EM, XX-TM-MD@CN, XX-TM-MD@JP, XX-TM-TRANS@US |
| Design (+ utility-model priority source) | XX-UM-APP@DE, EM-DES-RCD@EM, WO-DES-IR@WO, XX-DES-HD@US, XX-DES-HD@JP |

The only custom text columns on the spike right were:
- the name;
- the office code;
- the two application number columns;
- the lookup name shadows.

None of them classifies the right. The office is a ST.3 **code** here only because the spike had no office table; in Phase 1 it is a lookup (task 011 / 012). Facts that appear in the fixtures (entity size, mark form) went into ordinary choice columns, as design §5.5.2 rule 3 says. Classes, design items, links, inventors and ownership rows were outside the spike: they are child tables (tasks 013, 014, 050), not classification.

## Other findings

- **Metadata cache lag.** Straight after `POST EntityDefinitions`, `EntityDefinitions(LogicalName=…)/Attributes` returned `0x80060888` "Entity … does not exist" for a few seconds. The spike script retries; the Phase 1 schema scripts should do the same.
- **The key index builds asynchronously.** Both keys reached Active within the script's 10-minute wait. A schema script must wait for Active before seeding, because a Pending key does not yet refuse duplicates.

## Deviations from the POML steps (prescriptive mode)

- **Step 1:** `Set-IpSpikeSchema.ps1` also creates a **second** alternate key, on the printed number. It is a spike-only negative control for step 4's "the printed form cannot be keyed", and was deleted with the table.
- **Steps 3–7:** the data and checks live in a second script, `notes/spikes/Invoke-IpSpikeChecks.ps1`, instead of the schema script. Both are under `notes/spikes/`.
- **Step 5 (c):** run as a mirror of the resolver rule plus the existing resolver unit tests, not through the resolver itself. The resolver cannot target the IP tables without a BFF change, which the brief forbids. See (c).
- **Step 6 (d):** the form was observed in the operator's signed-in Chrome, with the record opened as a dialog. The Claude browser pane had no dev sign-in, and no credentials were entered. Closing the dialog auto-saved one test row (see (d)).
- **Step 10:** the status is `⛔ [blocked]` / `blocked-shipped`, not `✅ [done]`, because FR-01(c) is a fail-with-reason that waits for the owner (escalation trigger).
- **Not in my edit scope for this run:** `current-task.md` and the POML `<notes>`. The main session updates them.

rework: none task 001

## Deletion record

The order follows the owner's instruction: `sprk_event` test rows and the temporary lookup first, then the spike tables, then the web resource. Command: `Set-IpSpikeSchema.ps1 -Remove`, then a separate `-Verify` run.

**State before the delete:** both tables, all three relationships, the `sprk_event` column, both keys (Active), the forms (3 per table: main, quick create and card, all auto-created), the web resource and 1 `sprk_event` test row.

| # | Deleted | Verification |
|---|---|---|
| 1 | `sprk_event` row `69543e8b-b2f2-f111-a5ed-00224829aef9` ("IP SPIKE TEST event regarding spike right (delete)") | `sprk_events` named `IP SPIKE…` → 0 |
| 2 | Relationship `sprk_ipspikeright_sprk_event`, which removed the temporary column `sprk_event.sprk_regardingipspikeright` | `sprk_event` attributes like `ipspike` → 0; the relationship returns 404 |
| 3 | Table `sprk_ipspikeright`: 23 rights, keys `sprk_ipspikeright_identity` and `sprk_ipspikeright_printed`, its 3 forms (including the spike main form), relationships `sprk_ipspikefamily_ipspikeright` and `sprk_ipspikeright_parent`, and its 4 local choices | `EntityDefinitions` like `ipspike` → 0; `RelationshipDefinitions` like `ipspike` → 0; `systemforms` named "IP Spike…" → 0 |
| 4 | Table `sprk_ipspikefamily`: 4 families and its 3 forms | as row 3 |
| 5 | Web resource `sprk_/ipspike/ipspikeright_form.js` | `webresourceset` containing `ipspike` → 0 |

- `Set-IpSpikeSchema.ps1 -Remove` ended `[OK] every spike artefact is gone` (exit 0).
- A separate `-Verify` run ended `[ABSENT] no spike artefact remains in the environment` (exit 0).
- **No plugin was created.** The only plugin assembly created in dev on 2026-12-07 is the managed Microsoft `Microsoft.CDS.PowerAIExtensions.Plugins`. It was created by SYSTEM at 04:58 UTC, before this spike, and is not a Spaarke component.
- **Nothing was added to SpaarkeMaster source.** No file under `src/dataverse/` changed.
- **Browser tabs.** The tab used for (d) was closed after the check.

## Escalation

🔔 **Human Input Required: FR-01(c) not proven in the spike**

**Situation:**
- (a), (b), (d) and (e) pass.
- (c) was shown only for the data shape: an event regarding a right, and the family reached in one read.
- It was not shown through the real `CoreAncestorResolver`, which needs task 030's two table entries (a BFF change, forbidden in this task). Nor was it shown with the stamp stored on the event, which needs task 015's `sprk_regardingipfamily` column on `sprk_event` (outside the spike approval).
- Under the task's escalation trigger, the schema tasks (010 onward) do not start until you decide.

**Options:**
1. **Accept (c) as covered by tasks 015 and 030 (recommended).**
   - The spike found nothing that changes the schema.
   - The resolver's one-hop rule is proven by its 71 passing tests.
   - The IP case needs data rows in the tables the derivation already reads, not new logic.
   - Task 030 already has the end-to-end criteria: an event regarding a right carries the family stamp after one hop, and a write whose stamp cannot be derived is refused.
   - Phase 1 schema (010–017) can start now.
2. **Re-run (c) as a second spike** with two more approvals: a temporary family lookup on `sprk_event`, and a scratch harness (outside the repo) that runs the compiled resolver against spike rows. Without a source change, that harness would have to inject the IP topology into the resolver's static tables by reflection.
   - Cost: another create and delete cycle in dev, and a contrived proof.
   - Value: little beyond option 1.
3. **Design fallback, if you doubt that the family can be the access anchor in one hop.** Make the **right** the core record and grant per right (design §10.2: "exceptions are per record"; §15 "Customers need per-type table isolation late").
   - Cost: a grant per right instead of per family. That is the access model D-IP-05 rejected.
   - Nothing in the spike points to this.

**Recommendation:** option 1. Record it in `notes/decisions.md` and keep tasks 015 and 030 as the binding proof of FR-01(c).

The other §15 risks that the spike touched are retired or confirmed:
- "the shape is wrong": hierarchy, keys and one filing type all hold;
- "users still mis-classify": one choice per row is enough for every worked example;
- "duplicate rights": the identity key refuses with 412 / `0x80060892`.
