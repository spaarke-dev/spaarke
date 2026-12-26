# Office / Country Region (`sprk_countryregion_ref`)

> **Last Updated**: 2026-12-08
> **Project**: spaarke-ip-module-r1, task 011 (FR-03, D-IP-07, NFR-08; design 5.4)
> **Solution**: SpaarkeMaster (columns added in dev 2026-12-08; unpacked source sync and version bump are task 046)
> **Script**: `scripts/Set-IpOfficeSchema.ps1` (`-Apply`, `-Verify`) · **Seed file**: `scripts/seed-data/reference/sprk_countryregion_ref.json`

## Purpose

One reference row per **office** (the EPO, WIPO, EUIPO, a national office) or country. The IP module, the rules engine's calendars and matters share this one list. A right's office is a lookup to a row here (design 5.3); a filing type is valid at an office by ST.3 code or by a treaty group read from the flags below (design 5.5.2).

The table existed before the IP module with a name column only. It is organization-owned, with no other column and no relationship from another table (checked in dev 2026-12-08: 0 rows, 0 keys). Every column below is new.

## Fields

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Country Region | `sprk_countryregionname` | Text (primary name) | Unchanged. Display name of the office, e.g. "European Patent Office". |
| ST.3 Code | `sprk_st3code` | Text (10) | WIPO ST.3 code (`US`, `EP`, `WO`, `EM`). **Alternate key** `sprk_countryregion_ref_st3code_key`. Rules, fixtures and filing types name the code, never the label. Not required: a country row that is not an office keeps it blank (rows with a blank code do not collide in the key). |
| Office Kind | `sprk_officekind` | Choice (local) | National 100000000, Regional 100000001, International 100000002. |
| PCT Member | `sprk_treatypct` | Yes/No (default No) | A PCT national office, or a regional office that takes PCT regional-phase entry (EP, EA, AP, OA). |
| EPC State | `sprk_treatyepc` | Yes/No | European Patent Convention contracting state. National offices only; the EP row itself is No. |
| Unitary Patent State | `sprk_treatyup` | Yes/No | State taking part in the Unitary Patent. National offices only. |
| Madrid Member | `sprk_treatymadrid` | Yes/No | Madrid Protocol contracting party that can be designated (national offices, and the EM, BX and OA regional offices). |
| Hague Member | `sprk_treatyhague` | Yes/No | Hague Agreement contracting party that can be designated. |
| Paris Convention Member | `sprk_treatyparis` | Yes/No | Paris Convention state (priority claims). National offices. |
| EU Member State | `sprk_treatyeu` | Yes/No | European Union member state. National offices only. |
| One Class Per Application | `sprk_oneclassperapplication` | Yes/No | At such an office a multi-class trademark instruction becomes one right per class (FR-12, design 5.5.6). The BFF refuses a second class row on a right at a flagged office. |
| Maximum Classes | `sprk_maxclasses` | Whole number 1-45, optional | Maximum classes in one trademark application. Blank = no limit recorded. |
| One Design Per Application | `sprk_onedesignperapplication` | Yes/No | At such an office a multi-design instruction becomes one right per design (FR-12). |
| Regional Office | `sprk_regionaloffice` | Lookup -> `sprk_countryregion_ref` (self) | The regional office a national office belongs to (DE, FR and GB -> EP). Relationship `sprk_countryregion_ref_regionaloffice`, delete Restrict. Exported by the target's ST.3 code. |
| Default Agent | `sprk_defaultagent` | Lookup -> `sprk_organization` | Default local agent or firm at this office. Relationship `sprk_organization_countryregion_ref_defaultagent`, delete RemoveLink. Customer data: **not seeded and not exported**. |
| Content Version | `sprk_contentversion` | Text (20) | Reference content version of the row (NFR-08). Seed rows are `1.0.0`. |
| Source Note | `sprk_sourcenote` | Text (500) | Where the row's office content came from (NFR-08). |

No annuity or renewal rule column exists on this table (FR-21): renewal rules belong to the rules engine.

A Yes/No flag that was never set reads `false` on rows created after the columns existed (default No). A reader must still treat a null as No: rows created before the columns, or by an import that leaves the column out, hold a null.

## Alternate key

`sprk_countryregion_ref_st3code_key` on (`sprk_st3code`), index Active. Web API addressing:

```
GET /api/data/v9.2/sprk_countryregion_refs(sprk_st3code='EP')
```

## Seeded offices (content version 1.0.0)

17 rows, authored in dev 2026-12-08 and exported to `sprk_countryregion_ref.json` with their primary keys. The list is the eight international and regional offices of FR-03 (US first, WO, EP, EM, BX, EA, AP, OA) and the rules engine's working top-10 list (D-DK-07: EP, CN, JP, KR, DE, FR, GB, IN, CA, AU).

| Code | Kind | PCT | EPC | UP | Madrid | Hague | Paris | EU | One class | One design | Regional office |
|---|---|---|---|---|---|---|---|---|---|---|---|
| US | National | Y | | | Y | Y | Y | | | Y | |
| WO | International | | | | | | | | | | |
| EP | Regional | Y | | | | | | | | | |
| EM | Regional | | | | Y | Y | | | | | |
| BX | Regional | | | | Y | Y | | | | | |
| EA | Regional | Y | | | | | | | | | |
| AP | Regional | Y | | | | | | | | | |
| OA | Regional | Y | | | Y | Y | | | | | |
| CN | National | Y | | | Y | Y | Y | | | | |
| JP | National | Y | | | Y | Y | Y | | | Y | |
| KR | National | Y | | | Y | Y | Y | | | | |
| DE | National | Y | Y | Y | Y | Y | Y | Y | | | EP |
| FR | National | Y | Y | Y | Y | Y | Y | Y | | | EP |
| GB | National | Y | Y | | Y | Y | Y | | | | EP |
| IN | National | Y | | | Y | | Y | | | Y | |
| CA | National | Y | | | Y | Y | Y | | | | |
| AU | National | Y | | | Y | Y | Y | | | | |

No seeded office is flagged one class per application and none has a maximum class count: every office above takes multi-class trademark applications. The single-class tests use the test-only offices `XT` and `XU` of `tests/fixtures/ip-module/single-class-office.json`, which are not seeded anywhere. A real single-class office is added by a reference-data release.

Every row's source note says it is a Spaarke draft (WIPO ST.3 list, public WIPO treaty membership tables, office practice summaries), with no counsel gate (NFR-08, owner 2026-12-07). The content is unverified: the flags to confirm first are the OA Madrid and Hague flags, the Hague flags of CN and AU, and the one-design flags of JP and IN. A correction is a reference-data release (new content version), never a schema change.

## Export and seeding

`scripts/seed-data/reference/Export-ReferenceData.ps1 -OnlyTable sprk_countryregion_ref` writes the file: active rows sorted by primary key, columns sorted by name, the regional office as a `keyLookups` entry by ST.3 code. `sprk_defaultagent` is excluded (a customer's organization row). Provisioning does not embed this file yet: that needs a `ReferenceDataSet` entry and a csproj item in `Sprk.Provisioning.ControlPlane.Core`, which is outside task 011.

## Related

- Design: `projects/spaarke-ip-module-r1/design.md` 5.4, 5.5.2, 5.5.6 · Spec: FR-03, FR-08, FR-12, NFR-08
- Fact contract: `projects/spaarke-ip-module-r1/notes/ip-fact-contract-v1.md` 1.3 (`office.st3Code`, `office.kind`, `office.treaties`, `office.oneClassPerApplication`, `office.maxClassesPerApplication`, `office.oneDesignPerApplication`)
- Consumers: filing-type validity (tasks 016, 022), single-class refusal (tasks 051, 052), office detection in inbound mail (task 033)
