# Task 010 notes: IP reference tables schema (2026-12-08)

> Script: `scripts/Set-IpReferenceSchema.ps1` (dry run by default; `-Apply`, `-Verify`). Docs: `docs/data-model/sprk_ipfilingtype_ref.md`, `docs/data-model/sprk_ipstage_ref.md`.
> Owner approval (chat, 2026-12-08): "Yes, run wave 2". Dev (`spaarkedev1`) only.

## Live writes to dev (all under the SpaarkeMaster solution header, unmanaged)

| Kind | Name |
|---|---|
| Global choices | `sprk_iptype` (5), `sprk_iplifecycle` (4), `sprk_ipst27state` (4), `sprk_ipst27stage` (7) |
| Tables (organization-owned) | `sprk_ipfilingtype_ref` (22 columns incl. primary name), `sprk_ipstage_ref` (9), `sprk_ipclosedreason_ref` (7) |
| Alternate keys (Active) | `sprk_ipfilingtype_code` on `sprk_code`; `sprk_ipclosedreason_code` on `sprk_code` |
| Rows | None. Seeds come in tasks 016 and 017 |

Verification: `-Verify` exits 0 (every column, both keys Active, every component in SpaarkeMaster, no renewal or annuity column). A second `-Apply` made no change (0 DONE lines, no publish).

## Deviations and decisions

1. **Stage code column added.** The POML column list for a stage has no code, but spec FR-06, the fact contract (stage code `NATIONAL_PHASE`) and task 017 name stage codes. `sprk_ipstage_ref.sprk_code` exists, **not keyed**: the same code may be used per IP type, and the acceptance criteria require keys only on filing-type and closed-reason code. Task 017 decides whether stage codes are unique and may add a key.
2. **Four global choices instead of local choices** for IP type, lifecycle, ST.27 state and ST.27 stage, so every IP table (`sprk_ipfamily`, `sprk_ipright`, link type) shares one value set. Tasks 012, 013 and 060 should bind to `sprk_iptype` rather than define their own. Option values start at 659490000.
3. **List columns are multiline text (4,000)**, comma-separated codes, not single-line text, because office lists can be long.
4. **Treaty group has the six values the POML names.** Design 5.5.4 also describes "Any national office", "Offices with divisionals / utility models / series marks / re-registration", "EU and EEA offices", "EA, AP, OA". Task 016 must express these through the office list or the office flags of task 011 (an empty office list with treaty group None is documented as any national office). If 016 needs more treaty values, that is a choice edit to this table.
5. **Subtype choice** holds Utility, Plant, Design patent, Utility model, SPC (the design's "…" is open; add values by choice edit).
6. **Solution source not touched.** The unpacked SpaarkeMaster source and its version bump are task 046 (ADR-027 constraint in the POML); the components are in the dev SpaarkeMaster solution so 046 can export them.

## Script behaviour found live (fixed in the script)

- A global choice binds to a choice column by MetadataId; the `Name=` key is refused ("Guid should contain 32 digits").
- The attribute list lags a few seconds behind a create: a repeat create returns `0x80047013` ("already exists"), which the script treats as present.
- Dataverse runs one customization at a time: `0x80071151` (another solution or metadata write) is retried up to 20 times, 15 s apart. A transient `0x80040216` stopped one run; re-running resumed cleanly.

rework: fix-round-3 task 010
