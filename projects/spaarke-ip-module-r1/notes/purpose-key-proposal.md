# Proposal: Field Mapping purpose key (task 034, FR-20, rules engine D-DK-23)

> Status: **agreed 2026-12-08** (recorded in `notes/decisions.md`). The owner, signing off for the Field Mapping Framework, settled three points:
> - `continuation-in-part` is added to the R1 list;
> - deployment uses §6 option (a): the column ships to each environment before or with the BFF build that reads it, with no fallback code;
> - the small edits to `RecordCreationService.cs` and `ChildRecordEndpoints.cs` and the `Spaarke.Dataverse` read are accepted.
>
> The rules engine agreed with no change and added one requirement: on the in-process path (`CreateFamilyMembers`), an unknown purpose returns the same typed refusal the REST path maps to 400 (`record_creation.mapping_purpose_unknown`), never an exception. Implemented in task 034.
>
> Built differences from the draft: the schema lives in SpaarkeMaster (the column was created there), not `FieldMappingAdminSolution`. The `Spaarke.Dataverse` addition is a sibling read (`GetFieldMappingProfilesForPurposeWithRulesAsync`), not an overload.

## 1. Problem

A mapping profile is chosen by (source table, target table) only: `DataverseWebApiService.GetFieldMappingProfileWithRulesAsync` filters on the pair and active state and takes the first row Dataverse returns. A national entry, a divisional and a Madrid designation are all `sprk_ipright → sprk_ipright`, so they cannot copy different fields.

## 2. Column

| | Proposal |
|---|---|
| Table | `sprk_fieldmappingprofile` (SpaarkeMaster) |
| Column | `sprk_purposekey`, single line of text, 100 characters, optional, no default |
| Meaning | Blank = the general profile for the pair (every profile today). A value = a profile used only when the creating flow names that purpose |
| Values | Lowercase kebab codes from one closed list in BFF code (§3). The same spelling as the fact contract's `purpose` field |
| Created | In dev by `scripts/Set-FieldMappingPurposeSchema.ps1` (this task); source sync in task 046 (ADR-027) |

Text rather than a choice column: the codes are the shared contract (the fact contract and the rules engine use the code, not an option number), and the BFF holds the closed list either way. Alternative: a global choice with the code in its description. More work on every new purpose; it does stop typos on the admin form.

## 3. Values for R1

`paris-filing`, `pct-national-entry`, `pct-regional-entry`, `ep-validation`, `unitary-effect`, `madrid-designation`, `hague-designation`, `divisional`, `continuation`, `continuation-in-part` (added at agreement: a CIP adds new matter, so it may copy fewer fields than a continuation).

Notes:
- `disclosure-to-family` and `tm-request-to-family` (design §5.8) belong to r2 requests: add them in r2.
- The fact contract's `direct` and `confirm` are creating-Action values, not mapping purposes. They are not in this list.

## 4. Selection rule

| The flow names | Profile used |
|---|---|
| No purpose | The active profile for the pair with a **blank** purpose. A profile with a purpose is never used. Every profile is blank today, so every existing consumer (create, Repair, the push, send-time mapping, the profile GET) gets the profile it gets today |
| A known purpose P | The active profile for the pair with purpose P. If there is none, the blank one. If there is neither, nothing is mapped, as today, with no warning |
| An unknown purpose | Refused: 400 ProblemDetails, code `record_creation.mapping_purpose_unknown`. Nothing is read or written |
| A purpose, but the create asks for no mapping | Refused with the same 400. The purpose is never silently ignored |

- Two active profiles with the same pair and purpose: as today, the first row Dataverse returns. The admin guide says to keep one. No alternate key, because Dataverse keys handle a blank key column badly.
- A profile whose purpose is not on the list is never selected. No request can name its value.

## 5. Where it goes in code

- `CreateTimeFieldMapping`: a `FieldMappingPurpose` value type parsed from the closed list (`TryParse`), and the pure selection rule above.
- `Spaarke.Dataverse` profile read: the pair query adds `sprk_purposekey eq null`; a purpose read adds the one code; the purpose is selected into `FieldMappingProfileEntity`. This is an overload, so existing test setups compile unchanged.
- `RecordCreationMapping` carries an optional parsed purpose. Its step-3 read in `RecordCreationService.Mapping.cs` passes the purpose.
- `POST /api/v1/child-records/{table}` takes an optional `mappingPurpose` query parameter (400 per §4). The wizard (036/037) and `CreateFamilyMembers` (engine 406) pass the parsed purpose in-process.

## 6. Deployment order (decision needed)

The read names the new column. A BFF build with this change that reaches an environment without the column cannot read any mapping profile. Every create there then maps nothing and returns the "Field-mapping configuration could not be read" warning. The create still succeeds, but this hits every consumer, not only IP. Options:
- (a) The column ships to each environment before or with this BFF build (task 046 for dev source; release order for the others). Recommended.
- (b) A fallback that retries the old pair query when Dataverse says the column does not exist. More code, and it hides a missing column.

## 7. Not in this task

- Purpose-aware update-time push and propagation (task 035). Until then, the push between rights uses only the blank profile.
- The column on the profile's admin form (task 046 solution sync).
- The seed IP profiles (family → right, right → right per purpose) are listed in the task notes. Profiles are authored on the admin form. `scripts/seed-data/` has no profile export.
