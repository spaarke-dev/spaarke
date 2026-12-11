# Task 060b - a renewal's invoice is a lookup to sprk_invoice (owner decision 2026-12-11)

Not applied to DEV: `sprk_iprenewal` is still not created there (task 060's apply waits on the owner's OK), so nothing live changed and no live write was made.

## What changed
- `scripts/Set-IpRenewalSchema.ps1`: `sprk_invoiceurl` (URL text) is replaced by lookup `sprk_invoiceid` (display "Invoice", schema `sprk_InvoiceId`) to `sprk_invoice`; relationship `sprk_invoice_iprenewal_invoice` (the script's convention is `<target>_iprenewal_<column without Id>`, as `sprk_ipdesignitem_iprenewal_designitem`); delete RemoveLink; optional; Related menu hidden (default). `sprk_invoice` is now a prerequisite of `-Apply`. `sprk_quoteurl` and `sprk_orderurl` stay URL text columns. `-Verify` reads the spec: the lookup target, its relationship delete behaviour, and the closed column set (so a leftover `sprk_invoiceurl` is reported as an unlisted custom column).
- Probe: no probe row set the invoice URL, so nothing to change.
- `docs/data-model/sprk_iprenewal.md`: money section, relationship table and access section.
- `scripts/Deploy-IpMatterManagementUi.ps1`: the renewal form's Money section shows `sprk_invoiceid` (person-edited; it is not in `RENEWAL_READ_ONLY`). `sprk_invoice` is added to `$AppTables` so the lookup opens inside the IP app (the same reason the reference tables are listed). Flag for the owner: this adds one app component to the IP app on the next `-Apply`.
- `ipRightForm.test.ts`: the person-edit control list names `sprk_invoiceid`.

## Access plumbing (for unified-access-control-r2)
The invoice is a CITATION: never lineage, never a stamp source, never an ownership source. `sprk_invoice` IS an ownership-parent table (`RecordOwnershipResolver.OwnershipParentEntities`), so without a declaration the lookup would be read as a parent by `RecordOwnershipContext.ParentsOf`, and a Secure invoice would pull an ordinary right's renewal into isolation.
- `src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs`, `CitationLookups`: added `("sprk_iprenewal", "sprk_invoiceid")`.
- `SecureChildLineage.cs`: NOT listed as a lineage lookup (the renewal still has exactly `sprk_rightid` and `sprk_regardingipfamily`); comment only.
- `RecordFamilyEdges` / `RecordFamilyReader`: no change (the renewal's edges are the right and the family stamp; the reader's citation filter reads `IsCitation`).
- `CoreAncestorResolver.StampSourceColumns`: the renewal is not listed, so the invoice can never be a stamp source. `scripts/Backfill-CoreAncestorStamps.ps1`: schema-driven, covers a fixed entity list that does not include `sprk_iprenewal`; there is no citation skip list in it. No change.
- Pinned test lists: `ExternalDocumentNarrowingGuardTests` `CitationLookups` exemption now `["sprk_iprenewal", "sprk_ipright"]`.
- New test `SecureChildLineageTests.ARenewalsInvoice_IsACitation_NotAParent` (fails without the entry).
- Merge note: task 051 (branch `ip-r1/task-051`) appends `("sprk_ipdesignitem", "sprk_representationdocumentid")` to the same `CitationLookups` list and changes the same pinned exemption (`["sprk_ipdesignitem", "sprk_ipright"]`, so the merged list is `["sprk_ipdesignitem", "sprk_iprenewal", "sprk_ipright"]`). Expect a trivial textual conflict in both places.
