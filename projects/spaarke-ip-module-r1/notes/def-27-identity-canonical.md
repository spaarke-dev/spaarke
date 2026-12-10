# DEF-27 (#4057): office-canonical identity number

**Defect.** The identity key (office + IP type + identity number + discriminator, FR-10) used `IpNumberNormalizer.Normalise`, which does not know the office. One application typed two ways keyed two rights: `EP23123456.7` gives `EP231234567` and `23123456.7` gives `231234567`; at WO, `PCT/US2023/050012` gives `PCTUS2023050012` and `US2023/050012` gives `2023050012`. The alternate key let the second right through.

## The canonical rules (in the function's doc comment)

Applied to the `Normalise` result. Null input stays null, so a right with no number is still not keyed.

1. **The right's own office prefix is removed.** The prefix is the office's two-letter ST.3 code followed by a digit. At EP, `EP23123456.7` and `23123456.7` both give `231234567`. A prefix of a **different** office is never removed: `DE…` at EP stays `DE…`. US needs no step: `Normalise` already drops it.
2. **At WO, the `PCT` marker is removed and the receiving office is kept.** `PCT/US2023/050012` and `US2023/050012` both give `US2023050012`. The bare form is built from the printed text, because `Normalise` would drop its `US` receiving office. A marker with no receiving office (`PCT/2023/050012`) gives the bare digits. Rule 1 then applies, so a leading `WO` is removed. A Madrid `IR` or Hague `DM` number at WO is unchanged.
3. **No office** (null, or not two ASCII letters): the `Normalise` result, unchanged.

The result is idempotent per office, and it is always one of the forms `NormaliseForOffice` returns. `NormaliseForOffice` now appends the identity form when it is not already in the list, so mail matching on `sprk_identitynumbernorm` still finds the right.

## Contract (for spaarke-data-onboarding-r1)

```csharp
// Sprk.Bff.Api.Services.Ip.IpNumberNormalizer — public, static, pure
public static string? IdentityNumber(string? officeSt3Code, string? printed);
```

- `Normalise(string?)` is **unchanged** and stays public. Use it for the normalised number columns.
- Use `IdentityNumber(officeSt3Code, applicationNumber) ?? IdentityNumber(officeSt3Code, internationalNumber)` for the identity number. Onboarding's in-batch duplicate check (its task 034) must key on this, not on `Normalise`.

## Write paths changed

- `IpIdentity.Derive(officeSt3Code, applicationNumber, internationalNumber, discriminatorPart)` gains the office parameter.
- `IpIdentity.DeriveAsync` reads the right's office (`IpFilingTypeReader.ReadOfficeAsync`, the read the classification rules already make). An office that does not exist is the uniform not-found. One that cannot be read is undecided (`ip_check_failed`, fail closed). A right with no office keys the plain form.
- The create (`RecordTableRules` via `IpRightChecks`), its duplicate confirmation (`RecordCreationService`, which reads the derived column) and the key-field change (`IpKeyFieldChange`) all go through `DeriveAsync`.
- The printed columns, and `sprk_applicationnumbernorm` / `sprk_internationalnumbernorm`, keep the as-typed `Normalise` form.

**Not changed (not identity keys):**
- `IpLinkRules` `sprk_outsidenumbernorm`: a link's outside number.
- `IpOfficeNumberExtractor`: per-mail candidate de-duplication.

## Re-key of existing rows: `scripts/Set-IpIdentityRekey.ps1`

- **Modes:** dry run by default; `-Apply` writes. It needs the owner's OK in chat.
- **Normaliser:** it computes targets with the BFF's own function, loaded from a built `Sprk.Bff.Api.dll`, never a PowerShell copy.
- **Reports:** the rows that would change. It also reports the **collision groups**: rights that would share office + type + identity + discriminator. A person decides each group. The script never merges, closes or re-keys a row in such a group.
- **Output:** ids and counts only (ADR-015).

**DEV dry run (spaarkedev1, 2026-12-10, read-only; exit 0):**

| Count | Value |
|---|---|
| Rights read | 0 |
| Rights with an identity | 0 |
| Identity number would change | 0 |
| Collision groups | 0 |
| Offices with an ST.3 code | 17 |

DEV has no `sprk_ipright` rows at all; this was confirmed with a separate `$count` read. So there is nothing to re-key there today, and `-Apply` is not needed in DEV. The write path, the collision grouping and the rollback have therefore not run against real rows. Run the dry run again before any environment that holds rights, including an onboarding import made before this change.

## Rollback

1. Revert the code commit, so `Derive` keys the `Normalise` form again.
2. Deploy that BFF.
3. Run `pwsh scripts/Set-IpIdentityRekey.ps1 -Rollback` (dry run), then `-Rollback -Apply` with the owner's OK. `-Rollback` re-keys to `IpNumberNormalizer.Normalise`, so no saved list of numbers is needed. Rows that collided under the old form were never keyed apart in the first place.

The new-form re-key is only needed if rows were written before this change. Every right saved after the change derives the new form on its own.
