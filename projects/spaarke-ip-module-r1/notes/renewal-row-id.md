# One renewal row-id formula, and the registry check that requires it

Slice 1 of "one renewal history" (shape section D6; uac-r2 agreed 2026-12-22). For the IP module and for data-onboarding (its task 070).

## What changed

| File | Change |
|---|---|
| `src/server/shared/Spaarke.Dataverse/Ip/IpRenewalRowId.cs` (new) | The one C# copy of the formula: `public static Guid RowIdOf(Guid rightId, Guid? designItemId, int periodNumber)` and `public const int MaxPeriod = 200`. Moved from the BFF's `IpRenewalPeriodRules`; the input text and bytes are the same, and every caller uses this class |
| `src/server/shared/Spaarke.Dataverse/Ip/IpRenewalRowIdCheck.cs` (new) | The pure row check `IP-renewal-row-id` |
| `src/server/shared/Spaarke.Dataverse/Ip/IpInvariants.cs` | `sprk_iprenewal`, order 100 |
| `src/server/shared/Spaarke.Dataverse/Ip/IpRefusalCodes.cs` | Four codes (below) |
| `scripts/Set-IpRenewalSchema.ps1` | Comments name the new class. Its own PowerShell formula stays; its Pester test compares it with the new source file |
| `.github/workflows/ci-standalone-checks.yml` | The Pester job's sparse checkout includes the folder the test now reads |

## What the check refuses

| Operation | Refused when | Code | Column |
|---|---|---|---|
| Create | The right or the design item is supplied without an id (bound by alternate key, an empty reference, an empty GUID) | `ip_check_failed` | that lookup |
| Create | No right | `ip_renewal_identity_incomplete` | `sprk_rightid` |
| Create | No whole-number period, or one outside 1 to 200 | `ip_renewal_identity_incomplete` | `sprk_periodnumber` |
| Create | `Row.Id` is empty or is not the computed id; or `sprk_iprenewalid` is on the row and is not that same GUID | `ip_renewal_row_id_invalid` | `sprk_iprenewalid` |
| Update | The payload supplies the right or the design item without an id | `ip_check_failed` | that lookup |
| Update | The payload names the right, design item or period, and the stored row does not carry that column with the same value | `ip_renewal_identity_fixed` | that column |

The first fault in this order is the one returned. Whatever passes is refused with `ip_renewal_import_not_open` until slice 4 (below).

**Update, and why.** The row model carries the stored row (`InvariantOperation.StoredRow`), so a payload that repeats a stored value is accepted.
A stored row that does not carry the column is not proof that the column is empty, because the host may not have read it. The payload is then
refused, a payload that clears the design item included. An update that names none of the three needs no stored value.

## For the importer (data-onboarding task 070)

1. Resolve the right (and the design item, when there is one) to ids.
2. `var id = IpRenewalRowId.RowIdOf(rightId, designItemId, period);` with `designItemId` `null`, not an empty GUID, for a right that renews as a whole.
3. Set `Entity.Id = id`. `sprk_iprenewalid` is optional; when set, it is the same GUID.
4. Set `sprk_rightid` and `sprk_designitemid` by id, never by alternate key, and `sprk_periodnumber` as a whole number.
5. Write it with Create, never an upsert. Two source rows for one right, design item and period have one id: report that at validation.
6. On an update, leave the three columns out, or read them into the stored row first (an empty design item as an explicit null).

The check comes with `IpInvariantRegistration.Entries` and needs no fact loader. Call the class; do not copy the formula.

**Imports of renewals are closed in code** (uac-r2, 2026-12-22). `RecordInvariantRegistry` admits a table once it has an entry, so a host that registers
the IP entries gets `Admitted` for `sprk_iprenewal`. The check therefore refuses every create and every update that passes the rules above, with
`ip_renewal_import_not_open` (no column).
- It does not depend on the principal or on any value in the row. The write context says who writes, not what kind of host it is, so every host
  counts as an import host. No declaration was added: no host needs one today.
- A fault in the row's identity is still named first, so an importer can test its rows against the rules before imports open.
- Slice 4 replaces this refusal with the evidence for imported rows (shape section D7). No renewal row loads before that.

**The BFF's own writers do not run this check.** Nothing under `src/server/api` references the registry, `InvariantEntry` or `IpInvariants` (searched
2026-12-22), and no host on this branch registers the IP entries.
- W3 creates at `IpRenewalRowId.RowIdOf`. Its update writes the right, design item and period of the period it was given onto the row at that id, after
  reading the stored columns, and is conditional on the version read. Through this check, such an update would pass the identity rules only when the values are unchanged.
- W5 reads the right and never writes any of the three columns.
- The generic create still refuses the table.

## Enforced by

- `IpRuleCoreGuardTests`: the formula's prefix is in one C# file under `src` (with a must-fire and a must-not-fire control).
- `IpRenewalRowIdTests`: six pinned ids, with and without a design item, computed with the BFF's code before the move.
- `IpRenewalRowIdCheckTests`: every row of the table above, through the real registry.
- `IpInvariantRegistrationTests`: the pinned entry order.
- `Set-IpRenewalSchema.Tests.ps1`: the script's formula against the C# source.

**The purity guard.** `IpRuleCoreGuardTests` forbids the whole of `System.Security.Cryptography` in the IP rule cores. The formula is a hash of its input, so
the guard now allows exactly one member, `SHA256.HashData(byte[])`. Every other member stays forbidden; controls cover random numbers and
the hash of a stream.

## Mutants (each restored; each made at least one test fail)

| Mutant | Tests that fail |
|---|---|
| Design item left out of the comparison | 3 |
| An empty id accepted | 2 |
| Period 0 accepted | 1 |
| Period 201 accepted | 1 |
| The update refusal removed | 2 |
| A changed separator in the formula | 6 (the pinned ids) |
| `sprk_iprenewalid` not compared | 1 |
| A design item without an id not refused on create | 1 |
| An update accepted when the stored row does not carry the column | 1 |

## Component questions (CLAUDE.md section 11)

**`IpRenewalRowId`.** Existing: the formula was in the BFF. Extension: this is that code moved, not a second one; a second host cannot reference the BFF.
Cost of doing nothing: an import host has to copy the formula.

**`IpRenewalRowIdCheck` and its codes.** Existing: `IpLookupIdCheck` requires an id of a lookup, not of the row. Extension: the rule needs three columns
and the row id together, on one table, so it is that table's check in the same registry. Cost of doing nothing: each host states the
requirement for itself.
