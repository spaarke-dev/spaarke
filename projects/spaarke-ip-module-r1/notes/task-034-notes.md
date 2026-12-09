# Task 034 notes: Field Mapping purpose key (FR-20, rules engine D-DK-23)

## Agreement

The proposal is `notes/purpose-key-proposal.md`, moved out of `drafts/` with status "agreed 2026-12-08".
- **Owner (signing off for the Field Mapping Framework):** add `continuation-in-part`; deployment option (a), so the column ships to each environment before or with the BFF build that reads it, with no fallback code; the small edits to `RecordCreationService.cs` and `ChildRecordEndpoints.cs` and the `Spaarke.Dataverse` read are accepted.
- **Rules engine:** agreed with no change, plus one requirement: an unknown purpose on the in-process path returns the same typed refusal the REST path maps to 400, never an exception. This is tested.

The main session records the agreement in `notes/decisions.md` on `work/spaarke-ip-module-r1`; this task does not edit that file.

## What was built

| Piece | Where |
|---|---|
| Column `sprk_purposekey` (Text 100, optional) on `sprk_fieldmappingprofile`, SpaarkeMaster | `scripts/Set-FieldMappingPurposeSchema.ps1`, run in dev (see "Dev write") |
| Closed list, normaliser and selection rule | `CreateTimeFieldMapping.KnownPurposes`, `TryNormalizePurpose`, `SelectProfile` |
| Pair reads return the blank-purpose profile only; a new purpose read returns the purpose's and the blank profiles | `DataverseWebApiService` (`GetFieldMappingProfile[WithRules]Async` filter `sprk_purposekey eq null`; `GetFieldMappingProfilesForPurposeWithRulesAsync`), a default member on `IFieldMappingDataverseService`, `FieldMappingProfileEntity.PurposeKey`, `FieldMappingColumns.PurposeKey` |
| Purpose on the create | `RecordCreationMapping.Purpose` (via `ForCaller(…, purpose:)`); step 3's profile read in `RecordCreationService.Mapping.cs` |
| Unknown purpose refused before anything is read or written, before the one-member family too | `RecordCreationService.MappingPurposeRefusal` (called first in `CreateAsync`), `RecordCreationRefusal.MappingPurposeUnknownCode` (`Invalid`, so 400) |
| REST | `POST /api/v1/child-records/{table}?mappingPurpose=…`. A purpose with no mapping source gets the same 400 code from the route |
| Docs | Framework doc, new section "Purpose key"; a pointer in `docs/data-model/field-mapping-reference.md`; a Purpose Key line in `docs/guides/FIELD-MAPPING-ADMIN-GUIDE.md` (the agreed proposal says the admin guide tells admins to keep one profile per pair and purpose) |

## Deviations from the POML and the proposal

- **Test paths.** The POML names `tests/unit/Sprk.Bff.Api.Tests/Services/Dataverse/FieldMapping/FieldMappingPurposeKeyTests.cs`, which is not a KEEP path. The brief says new tests go only under KEEP paths, so they are in:
  - `tests/unit/domain/Dataverse/FieldMapping/FieldMappingPurposeKeyTests.cs` (the pure selection rule, the list and the normaliser);
  - `tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.PurposeKey.cs` (the service and the route).
- **Seam pair.** The seam tests use the harness's matter → event pair: the selection does not depend on the table, and the harness scripts event metadata. The criterion's (sprk_ipright, sprk_ipright) profiles are in the domain test.
- **Sibling method, not an overload.** `GetFieldMappingProfilesForPurposeWithRulesAsync` returns the candidates so the selection rule stays in one place in the BFF (`SelectProfile`). It is a default interface member so test doubles of the interface (e.g. `InvoiceReviewWritePathTests.RecordingRecords`) compile unchanged.
- **`ProfileSelect` unchanged.** The purpose read adds `sprk_purposekey` beside it. The existing `FieldMappingSelectColumnsTests` checks `ProfileSelect` against the SpaarkeMaster `Entity.xml`, which gets the column only in task 046's source sync. **Task 046:** once the column is in `Entity.xml`, the key may move into `ProfileSelect`.
- **Solution.** The column was created in SpaarkeMaster (where the select-columns test reads the profile entity), not `FieldMappingAdminSolution` as the draft said.

## Behaviour for consumers outside IP

The pair reads used by create, Repair, `/push`, send-time mapping and `GET /profiles/{s}/{t}` now add `sprk_purposekey eq null`. On dev all 12 profiles are blank (checked after the column was created: 12 in total, 12 blank), so every consumer gets the same profile as before. The no-purpose create path makes the same call as before, and the existing seam tests pass unchanged. Per the owner's deployment decision, an environment without the column fails every profile read (create still succeeds, maps nothing, and gives the "configuration could not be read" warning). The column must ship with or before this BFF build.

## Seed IP mapping profiles

`scripts/seed-data/` has no profile export, and profiles are authored on the admin form, so the set is listed here. Each rule's content (which fields are inherited) is decided by task 035, inherited and local field ownership.

| Source → target | Purpose key | Used by |
|---|---|---|
| `sprk_ipfamily` → `sprk_ipright` | blank | every right created in a family |
| `sprk_ipright` → `sprk_ipright` | blank | a right created from a parent with no purpose |
| `sprk_ipright` → `sprk_ipright` | `paris-filing`, `pct-national-entry`, `pct-regional-entry`, `ep-validation`, `unitary-effect`, `divisional`, `continuation`, `continuation-in-part` | family wizard (036/037), `CreateFamilyMembers` (engine 406) |
| `sprk_ipright` → `sprk_ipright` | `madrid-designation`, `hague-designation` | task 053 |

## Placement Justification (bff-extensions.md)

- **Existing:** profile selection by (source, target) in `DataverseWebApiService`, and the engine `CreateTimeFieldMapping` (reuse-scan row 7).
- **Extension:** yes. One column, a filter on the existing reads, one sibling read, and a list plus a selector on the existing engine class. No new service, DI registration, endpoint or package. The route gains one optional query parameter.
- **Cost of doing nothing:** national entry, divisional and designation copies cannot differ for the same right → right pair, so the wizard would copy the wrong fields (FR-20).
- **AI facade, background work, CVE:** none touched or added. No package change.

## Publish size (bff-extensions.md, method of task 020)

`dotnet publish -c Release` of `Sprk.Bff.Api`, zipped with `Compress-Archive -CompressionLevel Optimal`. Fresh build of the merge base with master (`e2be1b02a9`, a throwaway worktree removed with `Remove-WorktreeSafe.ps1`): **42.090 MB**, 186 files. This branch: **42.117 MB**, 186 files. Delta **+0.027 MB**, including the earlier IP-branch tasks. No package change.

## Deploy order

The column must reach an environment before or with this BFF build (owner option (a)). Nothing enforces that yet: tracked as DEF-7 in `notes/defer-issues.md` (task 046 puts the column in SpaarkeMaster source).

## Tests

- `tests/unit/domain/Dataverse/FieldMapping/FieldMappingPurposeKeyTests.cs`: the selection rule, the list and the normaliser.
- `tests/integration/seam/RecordCreation/RecordCreationServiceMappingSeamTests.PurposeKey.cs`: the service and the route.
- `tests/integration/seam/RecordCreation/FieldMappingProfilePurposeReadSeamTests.cs` (review fix): the real `DataverseWebApiService` over a Web API double that filters on the key as Dataverse does. The pair reads return the blank profile and never a purpose profile listed first; the purpose read returns the named purpose's and the blank profiles; a key that is not a lower-case code never reaches Dataverse.

## Dev write

`pwsh scripts/Set-FieldMappingPurposeSchema.ps1 -Apply` created the column on spaarkedev1 (2026-12-08, owner wave-5 approval):
- **Verify output:** PASS, `sprk_purposekey` String 100, optional, ships in SpaarkeMaster. Re-check with `-Verify`.
- **Read-only OData check:** `sprk_purposekey eq null` matches all 12 profiles, and the purpose filter `(… eq 'divisional' or … eq null)` parses.

## Known limits (K-class, one line each)

- K2/K4: two active profiles with the same pair and purpose: the first row Dataverse returns, as before for one pair. The admin guide says keep one.
- K4: `GET /field-mappings/profiles` (the list) and its DTO do not show the purpose key. Admin authoring uses the native form; the list's only consumer is the E2E count.
- K3: the column is free text (agreed shape). A profile whose stored key is not a code on the list (a typo such as `national`, or a key with leading spaces) is read by neither the pair read nor any purpose read, so it is never applied. A choice column or a save-time check would catch it; neither is in scope. The admin guide points to the list and says any other value is never used.
- K4: the ribbon enable rule in `sprk_fieldmapping_push.js` shows "Push" when any active profile has the form's table as its source, a purpose profile included. Push applies the blank profile only, so a source with purpose profiles and no blank one shows a button that maps nothing. The seed set has a blank `sprk_ipright` → `sprk_ipright` profile.
- K4: Repair and `/push` read only the blank profile. Repair maps from the filing parent (the family), whose profile is blank. Purpose-aware push is task 035.
