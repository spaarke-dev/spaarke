# DEF-40: who writes and reads the columns to be field-secured (2026-12-22)

Source inventory at 5433960dc2 (src and scripts; no live check). Input for DEF-40 item (c) and for the field-security live step.

| Columns | User-identity writer | Verdict |
|---|---|---|
| sprk_ipright: sprk_lifecycle, sprk_closedreasonid | The routine stage change, reopen included (`IpStageChange.cs:278`, `user.PatchAsync`), also reached from the Right actions dialog | Waits for (c) |
| sprk_iprenewal: officetimezone, graceperiodend, duedate, outcome, decision, decisionactor, decidedbyid, decidedon, paidon, pipeline | None found (W3 and W5 write as the application) | Can be secured before (c) |
| sprk_iprenewal: payer, fee, currency, quote and order columns (`IpRenewalRules.cs:36-60`) | The child-record PATCH and the AI update-record tool, by design | Users edit these: do NOT secure |

**Identities that need the BFF-managed profile:** the main BFF identity, and the Ontology writer identity (it writes the non-routine close: `DecisionRecordWriter.cs:2624`).

**User reads that need a Read grant once secured:**
- lifecycle and closed reason: `IpKeyFieldChange.ReadStoredAsync` (key-field, stage and base-date changes), the Right actions dialog and the main form;
- lifecycle: `IpFamilyWizardService.cs:1461-1472`, seven views and the grid configuration.

**Not on the writer-only list today:** sprk_closedreasonid (refused on update, accepted on a generic create), sprk_duedate and sprk_graceperiodend (refused by the renewal allow-list instead).

**Not determined:** the identity of the playbook Update Record and field-mapping push per caller (payer and money columns only), generic AI and MCP reads, bulk edit and Excel import, forms and flows outside SpaarkeMaster, and which identities hold the profiles live.

## Added 2026-12-22: the renewal instruction columns and periods covered

Source search over server, client, solutions and scripts at 2aba53434d; no live check.

| Columns | Writers found | Verdict |
|---|---|---|
| On sprk_ipright AND sprk_ipfamily: sprk_renewalinstruction, sprk_renewalinstructionfromperiod, sprk_renewalscope, sprk_renewalservicestartdate, sprk_renewalinstructionsetby, sprk_renewalinstructionseton | None, on any path. 064c-2 will add the first (typed route, caller check, then app write) | All six can be secured on both tables once the writer-only commit is deployed |
| sprk_iprenewal.sprk_periodscovered | W3 only, as the application, when it creates the row (`IpRenewalPeriodWriter.cs:361`). The generic update refuses it (`IpRenewalRules.cs:82`); the generic create refuses the table. The operator probe in `Set-IpRenewalSchema.ps1` writes it on its own test rows | Can be secured with the other sprk_iprenewal columns |

- **Writer-only today:** instruction, from-period and scope. Service start, set-by and set-on, and periods covered, join in the commit reviewed with PeriodStanding.
- **Readers as the user:** the right and family main forms and `sprk_ipright_form.js`. Users keep Read.
- **Not covered yet:** the parent and family links on sprk_ipright. `IpKeyFieldChange.cs:375` writes the parent as the user.
