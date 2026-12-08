# Task 011 notes: office columns and office seed

> **Date**: 2026-12-08 · **Environment**: spaarkedev1 (dev only) · **Owner OK**: "Yes, run wave 2" (chat 2026-12-08)

## Dev baseline (step 1)

`sprk_countryregion_ref`: 0 rows, 0 alternate keys, one custom column (`sprk_countryregionname`), organization-owned, only system relationships (no lookup from another table). Escalation trigger 2 did not fire. Because the table was empty, "no pre-existing row's id or name changed" holds trivially: nothing existed to change.

## Live dev writes

| What | Detail |
|---|---|
| 16 columns on `sprk_countryregion_ref` (SpaarkeMaster header) | `sprk_st3code`, `sprk_officekind`, 7 treaty flags (`sprk_treatypct`, `epc`, `up`, `madrid`, `hague`, `paris`, `eu`), `sprk_oneclassperapplication`, `sprk_maxclasses`, `sprk_onedesignperapplication`, lookups `sprk_regionaloffice` (self, relationship `sprk_countryregion_ref_regionaloffice`, Restrict) and `sprk_defaultagent` (-> `sprk_organization`, relationship `sprk_organization_countryregion_ref_defaultagent`), `sprk_contentversion`, `sprk_sourcenote` |
| Alternate key | `sprk_countryregion_ref_st3code_key` on (`sprk_st3code`), index Active |
| 17 rows | US, WO, EP, EM, BX, EA, AP, OA, CN, JP, KR, DE, FR, GB, IN, CA, AU (ids in `scripts/seed-data/reference/sprk_countryregion_ref.json`); DE, FR, GB link to EP |
| Publish | `sprk_countryregion_ref` published once |

Verification: `Set-IpOfficeSchema.ps1 -Verify` exit 0; a second `-Apply` created 0 and skipped 17; a Web API read returned 17 rows, each with kind, content version and source note, and DE/FR/GB show "European Patent Office" as regional office.

## Decisions and deviations

- **D-DK-07 names the ten offices** (EP, CN, JP, KR, DE, FR, GB, IN, CA, AU, "working list, to be confirmed"), so escalation trigger 1 did not fire. EP is already one of the eight FR-03 offices, so the seed is 17 rows, not 18.
- **Column names** follow `ip-fact-contract-v1.md` 1.3 (`sprk_st3code`, `sprk_officekind`, `sprk_oneclassperapplication`, `sprk_maxclasses`, `sprk_onedesignperapplication`). The treaty flags are the seven of spec FR-03. The fact contract also lists `EPC_EXTENSION` and `EPC_VALIDATION`; no seeded office needs them, so they are not columns. If task 016 needs them, add two flags then.
- **Treaty flag meaning on regional rows**: PCT = takes PCT regional-phase entry (EP, EA, AP, OA); EPC and Unitary Patent are on national states only (EP row is No); Madrid and Hague mark the offices that can be designated (EM, BX, OA and nationals). Written into `docs/data-model/sprk_countryregion_ref.md`. Task 016 reads "any EPC state" etc. as flag = Yes, so it should add `kind = National` where it means states.
- **No seeded office is single-class** and no maximum class count is set (all seeded offices take multi-class applications). Tests use the test-only offices XT and XU. One-design is set for US, JP and IN only; other offices were left permissive where unsure (a wrong Yes would block valid filings).
- **Unverified content** (no counsel gate): OA Madrid/Hague, Hague for CN and AU, one-design for JP and IN. Each row's source note says draft/unverified.
- **Regional office**: one lookup, so DE, FR and GB point to EP (the patent route). Trademark and design routes to EM are found through the EU flag.
- **Rows were authored with a scratch upsert script** (by `sprk_st3code`, outside the repo); the committed artifact is `sprk_countryregion_ref.json`, exported by `Export-ReferenceData.ps1 -OnlyTable sprk_countryregion_ref`. `sprk_defaultagent` is not exported (customer organization row).
- **Schema helpers reused**: `Set-IpOfficeSchema.ps1` uses the shared `scripts/ebilling/EbillingSchema.psm1` (retry on the 0x80071151 customization lock hit during the run, key wait) instead of a new copy.
- **Not done here** (per task text): the SpaarkeMaster unpacked-source sync and version bump (task 046).

## Open items for the main session

1. `docs/data-model/INDEX.md` has no entry for the new doc (shared file, not edited here).
2. Stamp provisioning does not embed `sprk_countryregion_ref.json`: it needs an `EmbeddedResource` item in `Sprk.Provisioning.ControlPlane.Core.csproj` and a `ReferenceDataSet.TableNames` entry, and the seeder must create a row's regional-office target before the row (a self-referencing key lookup). Not in any task 011 file; needs a task or issue.
3. The export script header comment still says "three reference tables".

rework: none task 011
