<#
.SYNOPSIS
    eBilling R1 task 029 - builds the WP1 forms, views and navigation in dev (main form + Active view for each new WP1 table,
    the WP1 columns on the sprk_invoice / sprk_billingevent / sprk_timekeeper main forms, the "Invoices to review" view, and the
    sitemap entries), then publishes ONLY the touched entities / sitemaps / app modules.

.DESCRIPTION
    Idempotent Dataverse Web API script (dev only in R1). Every step is check-then-act; a second run reports no change and writes
    nothing (no publish either). Run -WhatIf first: it reads everything, prints what it would do and writes nothing.

    What it does (spec FR-08 / FR-35 / FR-48; tasks/029-wp1-apply-and-export.poml steps 2-3):
      Forms   Rewrites the stub main form of sprk_ebillingsetting, sprk_ratecard, sprk_ratecardrate, sprk_billingcodeset,
              sprk_billingcode, sprk_ruleset, sprk_invoicesubmission, sprk_invoiceapproval, sprk_externalidentifier,
              sprk_billingexport and sprk_invoicecorrection from the table below (the correction form is all read-only; the batch form
              disables only Sent to AP Date, and its "AP emails" subgrid needs Deploy-EbillingCommunicationBatchLink.ps1 run first); the
              rate card form gets a rates subgrid, the code set form a codes subgrid, the approval form an "Eligible approvers" (N:N
              contact) subgrid.
              On the EXISTING sprk_timekeeper, sprk_invoice and sprk_billingevent main forms only the section "section_ebilling" is
              added or refreshed (everything else on those forms is left byte for byte). The section is MERGED, not replaced (ISS-046):
              a field cell the spec lists is added when missing and updated when it differs; every other cell in the section (a quick view,
              a subgrid, a web resource) stays where it is. A control the spec no longer lists is NOT removed by this script: retiring one
              is its own guarded script (Remove-EbillingInvoiceExtractionFormControls.ps1). Read-only (task 014/016 constraint):
              the five invoice totals and sprk_billingevent.sprk_amount (the Adjustment line amount is computed by
              IInvoiceTotalsService; Fee / Expense lines are written by the extraction pipeline, not typed) are disabled controls.
              Task 079: the sprk_matter, sprk_project and sprk_workassignment main forms get section_ebilling (sprk_billingfirm,
              sprk_billingresponsible) on their tab_billing; a form without that tab (Work Assignment) gets it appended.
              Task 196: every field on the sprk_procedure and sprk_procedureversion main forms is disabled (they change only through the
              Procedures page). Apply them alone with -FormsOnly -Tables sprk_procedure,sprk_procedureversion.
              Forms carry no script and no business rule (ADR-002).
      Views   Replaces the columns of each table's "Active ..." view; creates "Invoices to review" on sprk_invoice (In Review
              invoices with a Pending sprk_invoiceapproval that lists the current user's contact as an eligible approver:
              contact.sprk_systemuser equals the current user).
      Sitemap sprk_SpaarkeAdministration gets an eBilling area (settings, timekeeper, rate card, code set, rule set, and, once the
              sprk_rulereviewpage web resource exists, "Rule Review" (task 079, D-114), and, once the sprk_procedurespage web resource exists,
              "Procedures" (task 196, after Rule Review));
              sprk_MatterManagement gets the invoice submission and billing export entries in the Invoice navigation group (DEF-046): when
              sprk_invoice is listed in several areas, the group that also holds an invoice approval / correction / submission / export
              entry (area_finance/group_c6c6d7dd on dev); the submission goes after the invoice entry, the export after the submission. An
              entity the sitemap already lists anywhere is left where it is (WARN when that is outside the Invoice group). A sitemap it
              cannot place them in is refused, naming the areas and groups.
              Both sitemap edits are first run on copies of the live sitemaps (step 0b, read only) before any form is written, and step 3
              evaluates both before it PATCHes either, so a refusal leaves dev untouched.
      Publish PublishXml for the touched entities, the two sitemaps and the two app modules only. Never a tenant-wide publish.

    Pending collateral (D-103): publishing an entity also publishes pending forms / views of that entity. The script lists any pending
    form or view that it does not edit itself and refuses to publish unless -AllowPendingCollateral is given.

    This is also the procedure later serial tasks reuse (053, 079, 112, 136, 153): add the new column names to the spec table
    ($Spec) and re-run.

.PARAMETER EnvironmentUrl
    Default https://spaarkedev1.crm.dynamics.com (dev only in R1).
.PARAMETER SolutionUniqueName
    Default SpaarkeMaster. New views are created inside it.
.PARAMETER AllowPendingCollateral
    Continue when another pending (unpublished) form / view of a touched entity would be published too.
.PARAMETER FormsOnly
    Run step 1 (forms) and the entity-scoped publish only; skip views, navigation (step 3) and app tables, and the navigation preflight
    (step 0b). Added by task 122 (#2235) to take sprk_findingsjson off the live sprk_invoicesubmission form, when step 3 threw on
    spaarkedev1 (2026-10-23) in the sprk_MatterManagement sitemap (sprk_invoice is listed in two areas) after step 1 had written the form
    and before step 4 published it. That crash is fixed by DEF-046 (#2312); the switch stays as the narrow way to touch forms only.
.PARAMETER SiteMapOnly
    Run step 3 (the two sitemaps) and the scoped publish only: no form, no view, no pending-collateral scan and no app table is read or
    written. Added by task 196 to add the "Procedures" entry without planning the form and view spec: with -WhatIf the plan is the sitemap edits
    alone. Cannot be combined with -Tables or -FormsOnly.
.PARAMETER Tables
    Sync only these spec tables' forms and views (unknown names refuse); the sitemaps still run, app tables are skipped. Added by
    task 079 to apply the core-record Billing-tab entries and the Rule Review entry without rebuilding other forms: on spaarkedev1
    (2026-11-25) a full run would also rebuild the sprk_ratecard, sprk_ruleset and sprk_invoicesubmission forms, which differ from
    the spec on dev.
.EXAMPLE
    pwsh scripts/ebilling/Deploy-EbillingFormsViews.ps1 -Tables sprk_matter,sprk_project,sprk_workassignment -WhatIf
    pwsh scripts/ebilling/Deploy-EbillingFormsViews.ps1 -WhatIf
    pwsh scripts/ebilling/Deploy-EbillingFormsViews.ps1
    pwsh scripts/ebilling/Deploy-EbillingFormsViews.ps1 -FormsOnly -WhatIf
    pwsh scripts/ebilling/Deploy-EbillingFormsViews.ps1 -SiteMapOnly -WhatIf
#>
using module .\EbillingSchema.psm1
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$AllowPendingCollateral,
    [switch]$FormsOnly,
    [switch]$SiteMapOnly,
    [string[]]$Tables = @()
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($EnvironmentUrl -notmatch 'spaarkedev1') { throw "Dev only in R1: $EnvironmentUrl" }
# 'a,b' arrives as one string under pwsh -File: split, trim, drop empties.
$Tables = @($Tables | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
# A caller that passes -Tables with nothing in it meant a narrow run: refuse, never widen it to the whole spec.
if ($PSBoundParameters.ContainsKey('Tables') -and $Tables.Count -eq 0) { throw '-Tables was given but names no table; omit it for a full run.' }
if ($SiteMapOnly -and ($FormsOnly -or $Tables.Count -gt 0)) { throw '-SiteMapOnly cannot be combined with -FormsOnly or -Tables.' }
$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$WhatIfPreference
. (Join-Path $PSScriptRoot '..' 'lib' 'Publish-SolutionComponents.ps1')
$Ctx = Get-DataverseApiContext -EnvironmentUrl $EnvironmentUrl

$Changes = [System.Collections.Generic.List[string]]::new()
$Unchanged = [System.Collections.Generic.List[string]]::new()
$Touched = [System.Collections.Generic.HashSet[string]]::new()
$EditedIds = [System.Collections.Generic.HashSet[string]]::new()
$Evidence = [ordered]@{}

# ------------------------------------------------------------------------------------------------------------------
# Spec. Column names only; labels, control types and the grid / form plumbing come from live metadata.
#   Form     'Replace' = the stub main form is rewritten; 'Section' = only section_ebilling on an existing main form.
#            'Lock' = every field control already on the main form is disabled; nothing is added, removed or rebuilt.
#   ReadOnly = every control disabled (invoicecorrection) or the listed ones.
# ------------------------------------------------------------------------------------------------------------------
$Spec = [ordered]@{
    sprk_ebillingsetting   = @{
        Form = 'Replace'; FormName = 'Information'
        Sections = @(
            @{ Name = 'general'; Label = 'General'; Cols = 'sprk_name', 'sprk_singleton', 'sprk_defaultcodeset', 'ownerid'; ReadOnly = 'sprk_singleton' }
            @{ Name = 'approvers'; Label = 'Approver defaults (used when a record has no approver role)'; Cols = 'sprk_matterapproverroles', 'sprk_projectapproverroles', 'sprk_workassignmentapproverroles' }
            @{ Name = 'reliability'; Label = 'Reliability and confidence weights'; Cols = 'sprk_reliabilitythreshold', 'sprk_weightanalyzer', 'sprk_weightarithmetic', 'sprk_weightreferencematch', 'sprk_weightselfreport', 'sprk_arithmeticfailcap', 'sprk_referencemissingcap' }
            @{ Name = 'processing'; Label = 'Processing'; Cols = 'sprk_codingchunksize', 'sprk_relatedwindowdays', 'sprk_firmnoticeaienabled' }
            @{ Name = 'apexport'; Label = 'AP export'; Cols = 'sprk_apexportemail', 'sprk_apexportmapping' }
        )
        View = 'sprk_name', 'sprk_defaultcodeset', 'sprk_reliabilitythreshold', 'sprk_codingchunksize', 'sprk_relatedwindowdays', 'modifiedon'
    }
    sprk_timekeeper        = @{
        Form = 'Section'; FormName = 'Timekeeper main form'
        Sections = @(@{ Name = 'ebilling'; Label = 'Timekeeper roster'; Cols = 'sprk_firm', 'sprk_classification', 'sprk_effectivefrom', 'sprk_effectiveto' })
        View = 'sprk_name', 'sprk_firm', 'sprk_classification', 'sprk_contact', 'sprk_effectivefrom', 'sprk_effectiveto'
    }
    sprk_ratecard          = @{
        Form = 'Replace'; FormName = 'Information'
        Sections = @(@{ Name = 'general'; Label = 'General'; Cols = 'sprk_name', 'sprk_firm', 'sprk_effectivefrom', 'sprk_effectiveto', 'ownerid' })
        Subgrids = @(@{ Name = 'rates'; Label = 'Rates'; Target = 'sprk_ratecardrate'; Relationship = 'sprk_ratecard_ratecardrate_ratecard' })
        View = 'sprk_name', 'sprk_firm', 'sprk_effectivefrom', 'sprk_effectiveto'
    }
    sprk_ratecardrate      = @{
        Form = 'Replace'; FormName = 'Information'
        Sections = @(@{ Name = 'general'; Label = 'General'; Cols = 'sprk_name', 'sprk_ratecard', 'sprk_timekeeper', 'sprk_classification', 'sprk_rackrate', 'sprk_approvedrate', 'sprk_effectivefrom', 'sprk_effectiveto', 'ownerid' })
        View = 'sprk_name', 'sprk_ratecard', 'sprk_timekeeper', 'sprk_classification', 'sprk_rackrate', 'sprk_approvedrate', 'sprk_effectivefrom', 'sprk_effectiveto'
    }
    sprk_billingcodeset    = @{
        Form = 'Replace'; FormName = 'Information'
        Sections = @(@{ Name = 'general'; Label = 'General'; Cols = 'sprk_name', 'sprk_version', 'sprk_body', 'sprk_sourceurl', 'ownerid' })
        Subgrids = @(@{ Name = 'codes'; Label = 'Codes'; Target = 'sprk_billingcode'; Relationship = 'sprk_billingcodeset_billingcode_codeset' })
        View = 'sprk_name', 'sprk_version', 'sprk_body', 'sprk_sourceurl'
    }
    sprk_billingcode       = @{
        Form = 'Replace'; FormName = 'Information'
        Sections = @(@{ Name = 'general'; Label = 'General'; Cols = 'sprk_code', 'sprk_codeset', 'sprk_codetype', 'sprk_phase', 'sprk_description', 'sprk_guidancetext', 'ownerid' })
        View = 'sprk_code', 'sprk_codeset', 'sprk_codetype', 'sprk_phase', 'sprk_description'
        OrderBy = 'sprk_code'
    }
    sprk_ruleset           = @{
        Form = 'Replace'; FormName = 'Information'
        Sections = @(@{ Name = 'general'; Label = 'General'; Cols = 'sprk_name', 'sprk_domain', 'sprk_scope', 'sprk_firm', 'sprk_visibletofirms', 'sprk_effectivefrom', 'sprk_effectiveto', 'statuscode', 'ownerid' })
        # Task 116 fix round 1: no not-converted section. Since 116 the list is the Procedure Version's (sprk_procedureversion.sprk_notconvertedlist);
        # nothing writes sprk_ruleset.sprk_notconverted any more.
        View = 'sprk_name', 'sprk_domain', 'sprk_scope', 'sprk_firm', 'sprk_visibletofirms', 'sprk_effectivefrom', 'sprk_effectiveto', 'statuscode'
    }
    sprk_invoicesubmission = @{
        Form = 'Replace'; FormName = 'Information'
        Sections = @(
            @{ Name = 'general'; Label = 'Submission'; Cols = 'sprk_name', 'sprk_trackingnumber', 'sprk_firminvoicenumber', 'sprk_submissionsequence', 'sprk_vendororg', 'sprk_submitter', 'sprk_channel', 'sprk_processingstatus', 'sprk_receivedon', 'sprk_ponumber', 'sprk_outcomereasoncode', 'sprk_adminattention', 'sprk_correlationid', 'ownerid'
                # Task 095c-4: the firm (setting it natively bypasses the pipeline and the tracking scope) and the outcome reason (it holds
                # the invoice: firm_missing, Blocked) are written only by the BFF's typed writers: disabled on the form.
                ReadOnly = 'sprk_vendororg', 'sprk_outcomereasoncode' }
            # Task 165c: the invoice link, the source document and the correction target are written only by the BFF (the submission's own
            # invoice and its source): read-only on the form, like the firm.
            @{ Name = 'links'; Label = 'Resulting invoice and documents'; Cols = 'sprk_invoice', 'sprk_resubmissionof', 'sprk_document', 'sprk_reportdocument'
                ReadOnly = 'sprk_invoice', 'sprk_document', 'sprk_resubmissionof' }
            @{ Name = 'regarding'; Label = 'Regarding'; Cols = 'sprk_regardingmatter', 'sprk_regardingproject', 'sprk_regardingworkassignment' }
            # sprk_findingsjson and sprk_firmnoticetext are BFF-only columns (task 122 #2235; task 132): field-secured, never on a form
        )
        View = 'sprk_trackingnumber', 'sprk_firminvoicenumber', 'sprk_vendororg', 'sprk_channel', 'sprk_processingstatus', 'sprk_receivedon', 'sprk_invoice', 'sprk_submitter'
    }
    sprk_invoiceapproval   = @{
        Form = 'Replace'; FormName = 'Information'
        Sections = @(@{ Name = 'general'; Label = 'Approval'; Cols = 'sprk_name', 'sprk_invoice', 'sprk_approvalstatus', 'sprk_approvedamount', 'sprk_decidedby', 'sprk_decidedon', 'sprk_decisionrecord', 'sprk_eligibleresolvedon', 'sprk_regardingmatter', 'sprk_regardingproject', 'sprk_regardingworkassignment', 'ownerid' })
        Subgrids = @(@{ Name = 'eligible'; Label = 'Eligible approvers'; Target = 'contact'; Relationship = 'sprk_invoiceapproval_eligibleapprover_contact'; ViewName = 'Active Contacts' })
        View = 'sprk_name', 'sprk_invoice', 'sprk_approvalstatus', 'sprk_approvedamount', 'sprk_decidedby', 'sprk_decidedon'
    }
    sprk_externalidentifier = @{
        Form = 'Replace'; FormName = 'Information'
        Sections = @(@{ Name = 'general'; Label = 'Identifier'; Cols = 'sprk_name', 'sprk_identifiertype', 'sprk_identifiervalue', 'sprk_normalizedvalue', 'sprk_issuingorganization', 'sprk_issuingsystem', 'sprk_regardinginvoice', 'sprk_regardingmatter', 'sprk_regardingproject', 'sprk_regardingworkassignment', 'ownerid' })
        View = 'sprk_name', 'sprk_identifiertype', 'sprk_identifiervalue', 'sprk_issuingorganization', 'sprk_regardinginvoice', 'sprk_regardingmatter', 'sprk_regardingproject'
    }
    sprk_billingexport     = @{
        Form = 'Replace'; FormName = 'Information'
        Sections = @(@{ Name = 'general'; Label = 'Export batch'; Cols = 'sprk_name', 'sprk_exportstatus', 'sprk_invoicecount', 'sprk_totalamount', 'sprk_formats', 'sprk_failurereason', 'sprk_senttoapdate', 'ownerid'
                # Task 151c-1a: the BFF is the one writer of the Sent to AP Date (set once, never overwritten): disabled on the form.
                ReadOnly = 'sprk_senttoapdate' }
            @{ Name = 'mapping'; Label = 'Mapping snapshot'; Cols = 'sprk_mappingsnapshot' })
        # Task 151c-2: the AP emails sent for this batch, through the sprk_communication.sprk_billingexport relationship
        # (Deploy-EbillingCommunicationBatchLink.ps1, which must have run first). The BFF is the only writer of the link; the view is the
        # existing "All Outgoing Email" (to, from, subject, sent). A plain related-records subgrid: nothing on the form writes the link.
        Subgrids = @(@{ Name = 'apemails'; Label = 'AP emails'; Target = 'sprk_communication'; Relationship = 'sprk_communication_billingexport_billingexport'; ViewName = 'All Outgoing Email' })
        # Task 151c-1b: the Sent to AP Date joins the Active view (a batch's delivery state is visible in the list).
        View = 'sprk_name', 'sprk_exportstatus', 'sprk_invoicecount', 'sprk_totalamount', 'sprk_senttoapdate', 'createdon'
    }
    sprk_invoicecorrection = @{
        Form = 'Replace'; FormName = 'Information'; AllReadOnly = $true
        Sections = @(
            @{ Name = 'general'; Label = 'Correction (read-only)'; Cols = 'sprk_name', 'sprk_invoice', 'sprk_invoiceline', 'sprk_fieldname', 'sprk_outcometype', 'sprk_islabel', 'sprk_aiconfidence', 'sprk_sourcecode', 'sprk_sourceversion', 'sprk_reviewedby', 'sprk_reviewedon', 'sprk_reviewerrole', 'ownerid' }
            @{ Name = 'values'; Label = 'Values'; Cols = 'sprk_aivalue', 'sprk_finalvalue' }
            @{ Name = 'regarding'; Label = 'Regarding'; Cols = 'sprk_regardingmatter', 'sprk_regardingproject', 'sprk_regardingworkassignment' }
        )
        View = 'sprk_name', 'sprk_invoice', 'sprk_fieldname', 'sprk_outcometype', 'sprk_islabel', 'sprk_reviewedby', 'sprk_reviewedon'
    }
    sprk_invoice           = @{
        Form = 'Section'; FormName = 'Invoice main form'
        Sections = @(@{ Name = 'ebilling'; Label = 'eBilling'
                Cols = 'sprk_matter', 'sprk_project', 'sprk_regardingworkassignment', 'sprk_supersedesinvoice', 'sprk_billingperiodstart', 'sprk_billingperiodend', 'sprk_invoiceduedate', 'sprk_currency', 'sprk_confidence', 'sprk_billingapproverrole', 'sprk_billingexport',
                'sprk_feestotal', 'sprk_expensestotal', 'sprk_lineadjustmentstotal', 'sprk_invoiceadjustmentstotal', 'sprk_approvedtotal'
                ReadOnly = 'sprk_feestotal', 'sprk_expensestotal', 'sprk_lineadjustmentstotal', 'sprk_invoiceadjustmentstotal', 'sprk_approvedtotal' })
        # IInvoiceTotalsService is the one owner of the five totals (I-1): disabled, never editable on a form.
        # Task 095c-4: the firm is set only by the submission pipeline (and 095d's assign-firm); a native edit would bypass it: disabled.
        # Task 166 (EB-D-200): the billed total is server-written too (the submission create; the Invoice Review correction), so it is disabled as well.
        # The quick-create form is not touched by this script: its sprk_totalamount control is disabled in the SpaarkeMaster source.
        # EB-D-231 (#4003): an invoice is filed under its matter, project or work assignment at create and never moved. Every BFF write path refuses
        # the change; a native edit here would move it and leave both records' finance figures wrong: disabled.
        ForceReadOnly = 'sprk_feestotal', 'sprk_expensestotal', 'sprk_lineadjustmentstotal', 'sprk_invoiceadjustmentstotal', 'sprk_approvedtotal', 'sprk_vendororg', 'sprk_totalamount', 'sprk_matter', 'sprk_project', 'sprk_regardingworkassignment'
    }
    sprk_billingevent      = @{
        Form = 'Section'; FormName = 'Billing Event main form'
        Sections = @(@{ Name = 'ebilling'; Label = 'Invoice line'
                Cols = 'sprk_linestatus', 'sprk_taskcode', 'sprk_taskcodeasbilled', 'sprk_activitycode', 'sprk_activitycodeasbilled', 'sprk_expensecode', 'sprk_expensecodeasbilled', 'sprk_resolvedtimekeeper', 'sprk_approvedrate', 'sprk_approvedamount', 'sprk_codingconfidence', 'sprk_extractionconfidence',
                'sprk_adjustmentmethod', 'sprk_adjustmentvalue', 'sprk_adjustmentrule', 'sprk_adjustmentreason', 'sprk_reviewedby', 'sprk_reviewedon' })
        # Adjustment-line amount: computed by IInvoiceTotalsService; Fee / Expense lines are written by the pipeline (no manual typing).
        ForceReadOnly = 'sprk_amount'
    }
    # Task 079 step 5: the billing firm and the responsible person (task 080's lookups, every FilingCores table) on the Billing tab of
    # each core record's main form. Matter and Project already have tab_billing; the Work Assignment main form has none, so the
    # script adds one (Tab.Name / Tab.Label). Only these two fields: no Rule Set subgrid on a core-record form (uac-r2 081.2).
    sprk_matter            = @{
        Form = 'Section'; FormName = 'Matter main form'; Tab = @{ Name = 'tab_billing'; Label = 'Billing' }
        Sections = @(@{ Name = 'ebilling'; Label = 'Billing firm'; Cols = 'sprk_billingfirm', 'sprk_billingresponsible' })
    }
    sprk_project           = @{
        Form = 'Section'; FormName = 'Project main form'; Tab = @{ Name = 'tab_billing'; Label = 'Billing' }
        Sections = @(@{ Name = 'ebilling'; Label = 'Billing firm'; Cols = 'sprk_billingfirm', 'sprk_billingresponsible' })
    }
    sprk_workassignment    = @{
        Form = 'Section'; FormName = 'Work Assignment main form'; Tab = @{ Name = 'tab_billing'; Label = 'Billing' }
        Sections = @(@{ Name = 'ebilling'; Label = 'Billing firm'; Cols = 'sprk_billingfirm', 'sprk_billingresponsible' })
    }
    # Task 196 step 6: a Procedure and its versions change only through ProcedureService (the Procedures page), so both forms are read-only.
    sprk_procedure         = @{ Form = 'Lock'; FormName = 'Information' }
    sprk_procedureversion  = @{ Form = 'Lock'; FormName = 'Information' }
}
if ($Tables.Count -gt 0) {
    # Task 079: touch only the named tables' forms and views; the sitemaps still run (their edits are idempotent), app tables do not.
    $unknown = @($Tables | Where-Object { -not $Spec.Contains($_) })
    if ($unknown.Count -gt 0) { throw "-Tables: not in the spec: $($unknown -join ', ')" }
    $kept = [ordered]@{}
    foreach ($k in $Spec.Keys) { if ($Tables -contains $k) { $kept[$k] = $Spec[$k] } }
    $Spec = $kept
}
# Task 196: -SiteMapOnly touches no table, so the spec is empty (no form, no view, no pending-collateral scan); step 3 still runs.
if ($SiteMapOnly) { $Spec = [ordered]@{} }

# ------------------------------------------------------------------------------------------------------------------
# Plumbing
# ------------------------------------------------------------------------------------------------------------------
function Get-DetGuid([string]$Seed) {
    $h = [System.Security.Cryptography.SHA1]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes("ebilling029:$Seed"))
    return ([guid]::new([byte[]]$h[0..15])).ToString('B').ToUpperInvariant()
}
function Esc([string]$s) { return [System.Security.SecurityElement]::Escape($s) }

function Get-TableMeta([string]$Table) {
    $r = Invoke-Dv -Path "EntityDefinitions(LogicalName='$Table')?`$select=ObjectTypeCode,PrimaryIdAttribute,PrimaryNameAttribute&`$expand=Attributes(`$select=LogicalName,AttributeType,AttributeTypeName,DisplayName)"
    $attrs = @{}
    foreach ($a in $r.Attributes) { $attrs[$a.LogicalName] = $a }
    return [pscustomobject]@{ Table = $Table; Otc = $r.ObjectTypeCode; Pk = $r.PrimaryIdAttribute; Prim = $r.PrimaryNameAttribute; Attrs = $attrs }
}
function Get-Label($meta, [string]$Col) {
    if (-not $meta.Attrs.ContainsKey($Col)) { throw "$($meta.Table).$Col does not exist in dev metadata (a WP1 script has not run?)" }
    if ($script:LabelCache.ContainsKey("$($meta.Table).$Col")) { return $script:LabelCache["$($meta.Table).$Col"] }
    $a = $meta.Attrs[$Col]
    $l = $null
    if ($a.DisplayName -and $a.DisplayName.LocalizedLabels -and @($a.DisplayName.LocalizedLabels).Count -gt 0) { $l = @($a.DisplayName.LocalizedLabels)[0].Label }
    if ([string]::IsNullOrWhiteSpace($l)) {
        # The bulk $expand read can return an empty DisplayName for an attribute whose label is fine (eventually consistent
        # metadata); re-read the single attribute. Never fall back to a guessed label: a wrong label is written into the form.
        for ($i = 0; $i -lt 4 -and [string]::IsNullOrWhiteSpace($l); $i++) {
            $one = Invoke-Dv -Path "EntityDefinitions(LogicalName='$($meta.Table)')/Attributes(LogicalName='$Col')?`$select=LogicalName,DisplayName"
            if ($one.DisplayName -and $one.DisplayName.LocalizedLabels -and @($one.DisplayName.LocalizedLabels).Count -gt 0) { $l = @($one.DisplayName.LocalizedLabels)[0].Label }
            if ([string]::IsNullOrWhiteSpace($l)) { Start-Sleep -Seconds 2 }
        }
    }
    if ([string]::IsNullOrWhiteSpace($l)) { throw "$($meta.Table).$Col has no display label in dev metadata" }
    $script:LabelCache["$($meta.Table).$Col"] = $l
    return $l
}
function Get-ClassId($meta, [string]$Col) {
    $a = $meta.Attrs[$Col]
    switch ($a.AttributeType) {
        'String' { return '{4273EDBD-AC1D-40D3-9FB2-095C621B552D}' }
        'Memo' { return '{E0DECE4B-6FC8-4A8F-A065-082708572369}' }
        { $_ -in 'Lookup', 'Owner', 'Customer' } { return '{270BD3DB-D9AF-4782-9025-509E298DEC0A}' }
        { $_ -in 'Picklist', 'State' } { return '{3EF39988-22BB-4F0B-BBBE-64B5A3748AEE}' }
        'Status' { return '{5D68B988-0661-4DB2-BC3E-17598AD3BE6C}' }
        'Boolean' { return '{67FAC785-CD58-4F9F-ABB3-4B7DDC6ED5ED}' }
        'DateTime' { return '{5B773807-9FB2-42DB-97C3-7A91EFF8ADFF}' }
        'Money' { return '{533B9E00-756B-4312-95A0-DC888637AC78}' }
        { $_ -in 'Decimal', 'Double' } { return '{C3EFE0C3-0EC6-42BE-8349-CBD9079DFD8E}' }
        'Integer' { return '{C6D124CA-7EDA-4A60-AEA9-7FB8D318B68F}' }
        'Virtual' {
            if ($a.AttributeTypeName.Value -eq 'MultiSelectPicklistType') { return '{4AA28AB7-9C13-4F57-A73D-AD894D048B5F}' }
            throw "$($meta.Table).$Col is a virtual column of type $($a.AttributeTypeName.Value): no control class known"
        }
        default { throw "$($meta.Table).$Col has attribute type $($a.AttributeType): no control class known" }
    }
}

function New-CellXml($meta, [string]$Col, [bool]$Disabled, [string]$Seed, [bool]$Wide) {
    $label = Esc (Get-Label $meta $Col)
    $cls = Get-ClassId $meta $Col
    $dis = if ($Disabled) { ' disabled="true"' } else { '' }
    $span = if ($Wide) { ' colspan="2" rowspan="3"' } else { '' }
    return "<cell id=""$(Get-DetGuid "$Seed/cell/$Col")""$span><labels><label description=""$label"" languagecode=""1033"" /></labels><control id=""$Col"" classid=""$cls"" datafieldname=""$Col""$dis /></cell>"
}

# The field cells a spec section owns, in spec order: Col, Wide (a Memo takes its own row) and Xml (the <cell>). One place computes them, so a
# Replace-mode rebuild and a Section-mode merge cannot disagree about a cell.
function Get-SpecCells($meta, $Section, [bool]$AllReadOnly, [string[]]$ForceReadOnly, [string]$SectionName) {
    $seed = "$($meta.Table)/$SectionName"
    $cells = [System.Collections.Generic.List[object]]::new()
    foreach ($col in $Section.Cols) {
        if ($col -eq 'ownerid' -and -not $meta.Attrs.ContainsKey('ownerid')) { continue }   # organization-owned table (no owner column)
        [void](Get-Label $meta $col)   # fails with a clear message when a WP1 column is missing in dev
        $ro = $AllReadOnly -or ($Section.ContainsKey('ReadOnly') -and ($Section.ReadOnly -contains $col)) -or ($ForceReadOnly -contains $col)
        $wide = ($meta.Attrs[$col].AttributeType -eq 'Memo')
        $cells.Add([pscustomobject]@{ Col = $col; Wide = $wide; Xml = (New-CellXml $meta $col $ro $seed $wide) })
    }
    return , $cells.ToArray()
}

# <row> elements for the cells, two plain cells to a row and a wide cell alone (the layout every section here uses).
function New-RowsXml($Cells) {
    $rows = [System.Text.StringBuilder]::new()
    $pending = $null
    foreach ($c in $Cells) {
        if ($c.Wide) {
            if ($pending) { [void]$rows.Append("<row>$pending</row>"); $pending = $null }
            [void]$rows.Append("<row>$($c.Xml)</row>")
            continue
        }
        if ($null -eq $pending) { $pending = $c.Xml } else { [void]$rows.Append("<row>$pending$($c.Xml)</row>"); $pending = $null }
    }
    if ($pending) { [void]$rows.Append("<row>$pending</row>") }
    return $rows.ToString()
}

function New-SectionXml($meta, $Section, [bool]$AllReadOnly, [string[]]$ForceReadOnly, [string]$SectionName) {
    $seed = "$($meta.Table)/$SectionName"
    $rows = [System.Text.StringBuilder]::new()
    [void]$rows.Append((New-RowsXml (Get-SpecCells $meta $Section $AllReadOnly $ForceReadOnly $SectionName)))
    $label = Esc $Section.Label
    return "<section name=""$SectionName"" id=""$(Get-DetGuid "$seed/section")"" IsUserDefined=""1"" showlabel=""true"" showbar=""false"" columns=""11"" celllabelposition=""Top"" labelwidth=""115"" celllabelalignment=""Left"" layout=""varwidth""><labels><label description=""$label"" languagecode=""1033"" /></labels><rows>$($rows.ToString())</rows></section>"
}

function Get-ActiveViewId([string]$Table, [string]$Name) {
    $q = if ($Name) { "name eq '$Name' and querytype eq 0" } else { "querytype eq 0 and isdefault eq true" }
    $r = Invoke-Dv -Path "savedqueries?`$select=savedqueryid,name&`$filter=returnedtypecode eq '$Table' and $q"
    $rows = @($r.value)
    if ($rows.Count -eq 0) { throw "No view '$Name' for $Table" }
    return $rows[0].savedqueryid
}

# Task 151c-2: a subgrid names its relationship in the form XML, and Dataverse accepts a form whose subgrid relationship does not exist
# (it shows an empty or broken grid). So the relationship is read first, in -WhatIf and in a real run, before any form is written. Cached.
$script:SubgridRelationshipsChecked = @{}
function Assert-SubgridRelationship($Sub) {
    $rel = $Sub.Relationship
    if ($script:SubgridRelationshipsChecked.ContainsKey($rel)) { return }
    $r = Get-DvOrNull "RelationshipDefinitions(SchemaName='$rel')?`$select=SchemaName" -Retries 2
    if (-not $r) {
        $hint = if ($rel -eq 'sprk_communication_billingexport_billingexport') { 'run Deploy-EbillingCommunicationBatchLink.ps1 first' } else { 'create the relationship first' }
        throw "The subgrid '$($Sub.Name)' uses relationship '$rel', which does not exist in ${EnvironmentUrl} ($hint). Nothing was written."
    }
    $script:SubgridRelationshipsChecked[$rel] = $true
}

function New-SubgridSectionXml($Table, $Sub) {
    Assert-SubgridRelationship $Sub
    $seed = "$Table/sub/$($Sub.Name)"
    $viewId = (Get-ActiveViewId $Sub.Target $Sub["ViewName"])
    $label = Esc $Sub.Label
    return "<section name=""section_sub_$($Sub.Name)"" id=""$(Get-DetGuid "$seed/section")"" IsUserDefined=""1"" showlabel=""true"" showbar=""false"" columns=""1"" celllabelposition=""Top"" layout=""varwidth""><labels><label description=""$label"" languagecode=""1033"" /></labels><rows><row><cell id=""$(Get-DetGuid "$seed/cell")"" rowspan=""6"" colspan=""1"" showlabel=""false""><labels><label description=""$label"" languagecode=""1033"" /></labels><control indicationOfSubgrid=""true"" id=""subgrid_$($Sub.Name)"" classid=""{E7A81278-8635-4D9E-8D4D-59480B391C5B}""><parameters><RecordsPerPage>10</RecordsPerPage><AutoExpand>Fixed</AutoExpand><EnableQuickFind>false</EnableQuickFind><EnableViewPicker>false</EnableViewPicker><EnableChartPicker>false</EnableChartPicker><ChartGridMode>Grid</ChartGridMode><RelationshipName>$($Sub.Relationship)</RelationshipName><TargetEntityType>$($Sub.Target)</TargetEntityType><ViewId>{$($viewId.ToUpperInvariant())}</ViewId><ViewIds>{$($viewId.ToUpperInvariant())}</ViewIds></parameters></control></cell></row></rows></section>"
}

function New-ReplaceFormXml($meta, $S) {
    $ro = [bool]($S.ContainsKey('AllReadOnly') -and $S.AllReadOnly)
    $secs = [System.Text.StringBuilder]::new()
    foreach ($sec in $S.Sections) { [void]$secs.Append((New-SectionXml $meta $sec $ro @() "section_$($sec.Name)")) }
    if ($S.ContainsKey('Subgrids')) { foreach ($sub in $S.Subgrids) { [void]$secs.Append((New-SubgridSectionXml $meta.Table $sub)) } }
    return "<form><tabs><tab verticallayout=""true"" id=""$(Get-DetGuid "$($meta.Table)/tab")"" name=""tab_general"" IsUserDefined=""1"" expanded=""true"" showlabel=""true""><labels><label description=""General"" languagecode=""1033"" /></labels><columns><column width=""100%""><sections>$($secs.ToString())</sections></column></columns></tab></tabs></form>"
}

function Get-MainForm([string]$Table, [string]$Name) {
    $r = Invoke-Dv -Path "systemforms?`$select=formid,name,formxml&`$filter=objecttypecode eq '$Table' and type eq 2 and name eq '$Name'"
    $rows = @($r.value)
    if ($rows.Count -ne 1) { throw "Expected exactly one main form '$Name' on $Table, found $($rows.Count)" }
    return $rows[0]
}

function Write-Form([string]$Table, $Form, [string]$NewXml, [string]$What) {
    [void]$EditedIds.Add($Form.formid.ToLowerInvariant())
    if ($WhatIfPreference) { $Changes.Add("WOULD $What ($Table form $($Form.formid))"); Write-Host "  WOULD  $What" -ForegroundColor Yellow; return }
    Invoke-Dv -Path "systemforms($($Form.formid))" -Method PATCH -Body @{ formxml = $NewXml } | Out-Null
    [void]$Touched.Add($Table)
    $Changes.Add("$What ($Table form $($Form.formid))"); Write-Host "  CHANGED  $What" -ForegroundColor Green
}

# The cell of a section that holds the plain field control for $Col (control id and datafieldname both the column). A quick view bound to
# the same column (id qv_..., datafieldname = the lookup) or a subgrid is NOT a field cell: the script does not own it and never matches it.
function Get-FieldCells($Section, [string]$Col) {
    return @($Section.SelectNodes("rows/row/cell[control[@id='$Col' and @datafieldname='$Col']]"))
}

# True when the existing field cell already says what the spec says: control class, disabled flag, label and span. Compared on those
# attributes (not on the whole text), so a form Dataverse re-serialised on save still counts as in step. Label compare is case-strict.
function Test-FieldCellInStep($Have, $Want) {
    $hc = $Have.SelectSingleNode('control'); $wc = $Want.SelectSingleNode('control')
    if ($hc.GetAttribute('classid') -ne $wc.GetAttribute('classid')) { return $false }
    if (($hc.GetAttribute('disabled') -eq 'true') -ne ($wc.GetAttribute('disabled') -eq 'true')) { return $false }
    # A missing span means 1: the form designer writes colspan="1", the spec leaves it out.
    $span = { param($cell, $name) $v = $cell.GetAttribute($name); if ($v) { $v } else { '1' } }
    foreach ($a in 'colspan', 'rowspan') { if ((& $span $Have $a) -ne (& $span $Want $a)) { return $false } }
    $hl = $Have.SelectSingleNode("labels/label[@languagecode='1033']"); $wl = $Want.SelectSingleNode("labels/label[@languagecode='1033']")
    $hd = if ($hl) { $hl.GetAttribute('description') } else { '' }
    return $hd -ceq $wl.GetAttribute('description')
}

# Merges the spec's field cells into an existing section, in place. A spec field already in the section as a field cell is left alone
# (or, when it differs, replaced where it stands); one that is missing is appended in new rows at the end. Nothing else in the section is
# touched. Returns true when the section changed.
function Merge-SpecCells($Doc, $Section, $Cells) {
    $rowsNode = $Section.SelectSingleNode('rows')
    if (-not $rowsNode) { throw "section '$($Section.GetAttribute('name'))' has no <rows> node" }
    $dirty = $false
    $missing = [System.Collections.Generic.List[object]]::new()
    foreach ($c in $Cells) {
        $want = ([xml]$c.Xml).DocumentElement
        $have = @(Get-FieldCells $Section $c.Col)
        if ($have.Count -eq 0) { $missing.Add($c); continue }
        if (Test-FieldCellInStep $have[0] $want) { continue }
        [void]$have[0].ParentNode.ReplaceChild($Doc.ImportNode($want, $true), $have[0]); $dirty = $true
    }
    if ($missing.Count -gt 0) {
        $frag = $Doc.CreateDocumentFragment()
        $frag.InnerXml = New-RowsXml $missing.ToArray()
        [void]$rowsNode.AppendChild($frag); $dirty = $true
    }
    return $dirty
}

# The section the spec owns: by its name, else the one section that already holds every column of the spec as a field cell. The Matter main
# form has its billing fields in tab_billing_section_6 (moved in the form designer); adding section_ebilling beside it would show both
# fields twice, with duplicate cell ids.
function Get-OwnedSection($Doc, [string]$Name, [string[]]$Cols) {
    $named = $Doc.SelectSingleNode("//section[@name='$Name']")
    if ($named) { return $named }
    $holding = @($Doc.SelectNodes('//section') | Where-Object { $s = $_; @($Cols | Where-Object { @(Get-FieldCells $s $_).Count -eq 0 }).Count -eq 0 })
    if ($holding.Count -gt 1) { throw "$($holding.Count) sections hold all of: $($Cols -join ', '). Edit the form by hand. Nothing was written." }
    if ($holding.Count -eq 1) { return $holding[0] }
    return $null
}

function Sync-Form([string]$Table, $S) {
    $meta = $script:Metas[$Table]
    $form = Get-MainForm $Table $S.FormName
    $Evidence["form:$Table"] = $form.formid
    if ($S.Form -eq 'Replace') {
        $want = New-ReplaceFormXml $meta $S
        $cur = [xml]$form.formxml; $wantDoc = [xml]$want
        if ($cur.OuterXml -eq $wantDoc.OuterXml) { $Unchanged.Add("$Table form"); Write-Host "  unchanged  $Table main form" -ForegroundColor DarkGray; return }
        Write-Form $Table $form $want "main form '$($S.FormName)' rebuilt"
        return
    }
    if ($S.Form -eq 'Lock') {
        # Task 196: disable every field control the form has (header and hidden ones included); a form with none is not the form we know.
        $doc = [xml]$form.formxml
        $controls = @($doc.SelectNodes('//control[@datafieldname]'))
        if ($controls.Count -eq 0) { throw "$Table '$($S.FormName)': no field control on the form. Nothing was written." }
        $open = @($controls | Where-Object { $_.GetAttribute('disabled') -ne 'true' })
        if ($open.Count -eq 0) { $Unchanged.Add("$Table form"); Write-Host "  unchanged  $Table '$($S.FormName)' (read-only)" -ForegroundColor DarkGray; return }
        foreach ($c in $open) { $c.SetAttribute('disabled', 'true') }
        Write-Form $Table $form $doc.OuterXml "main form '$($S.FormName)' made read-only: $(@($open | ForEach-Object { $_.GetAttribute('datafieldname') }) -join ', ')"
        return
    }
    # Section mode: only section_ebilling is added / refreshed; read-only flags on listed existing controls.
    $doc = [xml]$form.formxml
    $force = if ($S.ContainsKey('ForceReadOnly')) { @($S.ForceReadOnly) } else { @() }
    $sec = $S.Sections[0]
    $secName = "section_$($sec.Name)"
    $wantSec = ([xml](New-SectionXml $meta $sec $false $force $secName)).DocumentElement
    $oldSec = Get-OwnedSection $doc $secName $sec.Cols
    $dirty = $false
    if ($oldSec) {
        # ISS-046: the section is MERGED, never replaced. Every cell the spec does not own (a quick view, a subgrid, a web resource, the
        # rows that hold them) stays where it is; only the spec's own field cells are added or brought up to date.
        if (Merge-SpecCells $doc $oldSec (Get-SpecCells $meta $sec $false $force $secName)) { $dirty = $true }
    } else {
        if ($S.ContainsKey('Tab')) {
            # Task 079: the section goes on a named tab. A missing tab is appended (last) with one full-width column; an existing
            # tab is used as it is (its first column).
            $tabName = $S.Tab.Name
            $tab = $doc.SelectSingleNode("//tabs/tab[@name='$tabName']")
            if (-not $tab) {
                $tabs = $doc.SelectSingleNode('//tabs')
                if (-not $tabs) { throw "$Table '$($S.FormName)': no tabs node" }
                $frag = $doc.CreateDocumentFragment()
                $frag.InnerXml = "<tab name=""$tabName"" id=""$(Get-DetGuid "$Table/$tabName")"" IsUserDefined=""1"" verticallayout=""true"" expanded=""true"" showlabel=""true""><labels><label description=""$(Esc $S.Tab.Label)"" languagecode=""1033"" /></labels><columns><column width=""100%""><sections /></column></columns></tab>"
                [void]$tabs.AppendChild($frag)
                $tab = $doc.SelectSingleNode("//tabs/tab[@name='$tabName']")
            }
            $host_ = $tab.SelectSingleNode('columns/column[1]/sections')
            if (-not $host_) { throw "$Table '$($S.FormName)': tab '$tabName' has no first column / sections node" }
        } else {
            $host_ = $doc.SelectSingleNode('//tabs/tab[1]/columns/column[1]/sections')
            if (-not $host_) { throw "$Table '$($S.FormName)': no first tab / column / sections node" }
        }
        [void]$host_.AppendChild($doc.ImportNode($wantSec, $true)); $dirty = $true
    }
    # Existing controls that must be read-only, anywhere on the form, section_ebilling included: the section is merged now, so a forced
    # column that sits there without being in the spec's Cols must still be disabled. The spec's own cells are already disabled
    # (Get-SpecCells), so the sweep finds nothing to change for them.
    foreach ($col in $force) {
        foreach ($c in @($doc.SelectNodes("//control[@datafieldname='$col']"))) {
            if ($c.GetAttribute('disabled') -ne 'true') { $c.SetAttribute('disabled', 'true'); $dirty = $true }
        }
    }
    if (-not $dirty) { $Unchanged.Add("$Table form"); Write-Host "  unchanged  $Table '$($S.FormName)'" -ForegroundColor DarkGray; return }
    Write-Form $Table $form $doc.OuterXml "section '$secName' / read-only controls on '$($S.FormName)'"
}

# --- views -------------------------------------------------------------------------------------------------------
function New-ViewXml($meta, [string[]]$Cols, [string]$OrderBy) {
    $order = if ($OrderBy) { $OrderBy } else { $meta.Prim }
    $attrs = ($Cols | ForEach-Object { "<attribute name=""$_"" />" }) -join ''
    $fetch = "<fetch version=""1.0"" mapping=""logical""><entity name=""$($meta.Table)""><attribute name=""$($meta.Pk)"" />$attrs<order attribute=""$order"" descending=""false"" /><filter type=""and""><condition attribute=""statecode"" operator=""eq"" value=""0"" /></filter></entity></fetch>"
    $cells = ($Cols | ForEach-Object { $w = if ($_ -eq $order -or $_ -eq $meta.Prim) { 220 } else { 150 }; "<cell name=""$_"" width=""$w"" />" }) -join ''
    $layout = "<grid name=""resultset"" object=""$($meta.Otc)"" jump=""$order"" select=""1"" icon=""1"" preview=""1""><row name=""result"" id=""$($meta.Pk)"">$cells</row></grid>"
    return @{ Fetch = $fetch; Layout = $layout }
}
function Get-CellNames([string]$LayoutXml) { return @(([xml]$LayoutXml).SelectNodes('//cell') | ForEach-Object { $_.GetAttribute('name') }) }

function Sync-ActiveView([string]$Table, $S) {
    if (-not $S.ContainsKey('View')) { return }
    $meta = $script:Metas[$Table]
    foreach ($c in $S.View) { [void](Get-Label $meta $c) }
    $id = Get-ActiveViewId $Table $null
    $cur = Invoke-Dv -Path "savedqueries($id)?`$select=name,fetchxml,layoutxml"
    $Evidence["view:$Table"] = "$id ($($cur.name))"
    $order = if ($S.ContainsKey('OrderBy')) { $S.OrderBy } else { '' }
    $want = New-ViewXml $meta $S.View $order
    $curCells = (Get-CellNames $cur.layoutxml) -join ','
    $wantCells = (Get-CellNames $want.Layout) -join ','
    if ($curCells -eq $wantCells) { $Unchanged.Add("$Table view"); Write-Host "  unchanged  $Table '$($cur.name)'" -ForegroundColor DarkGray; return }
    [void]$EditedIds.Add($id.ToLowerInvariant())
    if ($WhatIfPreference) { $Changes.Add("WOULD set columns of '$($cur.name)' ($id): $wantCells"); Write-Host "  WOULD  columns of '$($cur.name)'" -ForegroundColor Yellow; return }
    Invoke-Dv -Path "savedqueries($id)" -Method PATCH -Body @{ fetchxml = $want.Fetch; layoutxml = $want.Layout } | Out-Null
    [void]$Touched.Add($Table)
    $Changes.Add("columns of '$($cur.name)' ($id): $wantCells"); Write-Host "  CHANGED  columns of '$($cur.name)'" -ForegroundColor Green
}

function Sync-InvoicesToReview {
    $table = 'sprk_invoice'
    $meta = $script:Metas[$table]
    $name = 'Invoices to review'
    $cols = 'sprk_invoicenumber', 'sprk_name', 'sprk_vendororg', 'sprk_invoicedate', 'sprk_totalamount', 'statuscode'
    $attrs = ($cols | ForEach-Object { "<attribute name=""$_"" />" }) -join ''
    # In Review (statuscode 1, statecode 0) invoices that have a Pending approval (100000000) naming the CURRENT USER's contact as
    # an eligible approver (the intersect of the N:N, then contact.sprk_systemuser = current user).
    $fetch = "<fetch version=""1.0"" mapping=""logical"" distinct=""true""><entity name=""sprk_invoice""><attribute name=""sprk_invoiceid"" />$attrs<order attribute=""sprk_invoicedate"" descending=""true"" /><filter type=""and""><condition attribute=""statecode"" operator=""eq"" value=""0"" /><condition attribute=""statuscode"" operator=""eq"" value=""1"" /></filter><link-entity name=""sprk_invoiceapproval"" from=""sprk_invoice"" to=""sprk_invoiceid"" link-type=""inner"" alias=""ap""><filter type=""and""><condition attribute=""statecode"" operator=""eq"" value=""0"" /><condition attribute=""sprk_approvalstatus"" operator=""eq"" value=""100000000"" /></filter><link-entity name=""sprk_invoiceapproval_eligibleapprover_contact"" from=""sprk_invoiceapprovalid"" to=""sprk_invoiceapprovalid"" link-type=""inner"" visible=""false"" intersect=""true""><link-entity name=""contact"" from=""contactid"" to=""contactid"" link-type=""inner"" alias=""approvercontact""><filter type=""and""><condition attribute=""sprk_systemuser"" operator=""eq-userid"" /></filter></link-entity></link-entity></link-entity></entity></fetch>"
    $cells = ($cols | ForEach-Object { $w = if ($_ -eq 'sprk_name') { 220 } else { 150 }; "<cell name=""$_"" width=""$w"" />" }) -join ''
    $layout = "<grid name=""resultset"" object=""$($meta.Otc)"" jump=""sprk_name"" select=""1"" icon=""1"" preview=""1""><row name=""result"" id=""sprk_invoiceid"">$cells</row></grid>"
    $r = Invoke-Dv -Path "savedqueries?`$select=savedqueryid,fetchxml,layoutxml&`$filter=returnedtypecode eq '$table' and name eq '$name' and querytype eq 0"
    $rows = @($r.value)
    $desc = 'In Review invoices that wait for me: a Pending approval lists my contact as an eligible approver (FR-35).'
    if ($rows.Count -eq 0) {
        if ($WhatIfPreference) { $Changes.Add("WOULD create view '$name'"); Write-Host "  WOULD  create view '$name'" -ForegroundColor Yellow; return }
        $body = @{ name = $name; description = $desc; returnedtypecode = $table; querytype = 0; isdefault = $false; fetchxml = $fetch; layoutxml = $layout }
        Invoke-Dv -Path 'savedqueries' -Method POST -Body $body -ExtraHeaders @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } | Out-Null
        $new = @((Invoke-Dv -Path "savedqueries?`$select=savedqueryid&`$filter=returnedtypecode eq '$table' and name eq '$name' and querytype eq 0").value)[0]
        $Evidence['view:Invoices to review'] = $new.savedqueryid
        [void]$Touched.Add($table)
        $Changes.Add("created view '$name' ($($new.savedqueryid))"); Write-Host "  CREATED  view '$name' $($new.savedqueryid)" -ForegroundColor Green
        return
    }
    $id = $rows[0].savedqueryid
    $Evidence['view:Invoices to review'] = $id
    $normCur = ([xml]$rows[0].fetchxml).SelectSingleNode('//link-entity').OuterXml
    $normWant = ([xml]$fetch).SelectSingleNode('//link-entity').OuterXml
    if ($normCur -eq $normWant -and (Get-CellNames $rows[0].layoutxml) -join ',' -eq (Get-CellNames $layout) -join ',') { $Unchanged.Add("view $name"); Write-Host "  unchanged  view '$name'" -ForegroundColor DarkGray; return }
    [void]$EditedIds.Add($id.ToLowerInvariant())
    if ($WhatIfPreference) { $Changes.Add("WOULD update view '$name'"); Write-Host "  WOULD  update view '$name'" -ForegroundColor Yellow; return }
    Invoke-Dv -Path "savedqueries($id)" -Method PATCH -Body @{ fetchxml = $fetch; layoutxml = $layout; description = $desc } | Out-Null
    [void]$Touched.Add($table)
    $Changes.Add("updated view '$name' ($id)"); Write-Host "  CHANGED  view '$name'" -ForegroundColor Green
}

# --- sitemaps ----------------------------------------------------------------------------------------------------
function New-SubAreaXml([string]$Id, [string]$Entity) {
    return "<SubArea Id=""$Id"" Icon=""/_imgs/imagestrips/transparent_spacer.gif"" Entity=""$Entity"" Client=""All,Outlook,OutlookLaptopClient,OutlookWorkstationClient,Web"" AvailableOffline=""true"" PassParams=""false"" Sku=""All,OnPremise,Live,SPLA"" />"
}
function Get-SiteMapRow([string]$UniqueName) {
    $sm = @((Invoke-Dv -Path "sitemaps?`$select=sitemapid,sitemapxml&`$filter=sitemapnameunique eq '$UniqueName'").value)
    if ($sm.Count -ne 1) { throw "Expected one sitemap $UniqueName, found $($sm.Count)" }
    return $sm[0]
}
function Sync-SiteMap([string]$UniqueName, [scriptblock]$Edit) {
    $sm = @(Get-SiteMapRow $UniqueName)
    $doc = [xml]$sm[0].sitemapxml
    $dirty = [bool](& $Edit $doc)
    $Evidence["sitemap:$UniqueName"] = $sm[0].sitemapid
    if (-not $dirty) { $Unchanged.Add("sitemap $UniqueName"); Write-Host "  unchanged  sitemap $UniqueName" -ForegroundColor DarkGray; return }
    if ($WhatIfPreference) { $Changes.Add("WOULD update sitemap $UniqueName"); Write-Host "  WOULD  update sitemap $UniqueName" -ForegroundColor Yellow; return }
    Invoke-Dv -Path "sitemaps($($sm[0].sitemapid))" -Method PATCH -Body @{ sitemapxml = $doc.OuterXml } | Out-Null
    $script:SiteMapsTouched += $sm[0].sitemapid
    $Changes.Add("updated sitemap $UniqueName ($($sm[0].sitemapid))"); Write-Host "  CHANGED  sitemap $UniqueName" -ForegroundColor Green
}
# DEF-046 (#2312): the anchor is looked up INSIDE the parent group only (a child SubArea of that node), never document-wide. A sitemap can
# list one entity in several areas (sprk_invoice is in two on dev), and a document-wide anchor then belongs to another group and
# InsertAfter throws "The reference node is not a child of this node". An entity already listed anywhere in the sitemap is left alone
# (no second entry, no write). No anchor in the group: the entry is appended to the group.
function Add-SubAreaToGroup($doc, $parent, [string]$Id, [string]$Entity, [string]$AfterEntity, [switch]$Quiet) {
    $existing = $doc.SelectSingleNode("//SubArea[@Entity='$Entity']")
    if ($existing) {
        if ($parent -and -not [object]::ReferenceEquals($existing.ParentNode, $parent) -and -not $Quiet) {
            $g = $existing.ParentNode
            Write-Host "  WARN  '$Entity' is already listed in $($g.ParentNode.GetAttribute('Id'))/$($g.GetAttribute('Id')), outside the target group '$($parent.GetAttribute('Id'))': left where it is, no second entry added" -ForegroundColor Yellow
        }
        return $false
    }
    if (-not $parent) { throw "Cannot add the '$Entity' navigation entry: its target group does not exist in the sitemap. Nothing was written." }
    $other = $doc.SelectSingleNode("//SubArea[@Id='$Id']")
    if ($other) { throw "Cannot add the '$Entity' navigation entry: the sitemap already has a SubArea with Id '$Id' for entity '$($other.GetAttribute('Entity'))'. Nothing was written." }
    $frag = $doc.CreateDocumentFragment(); $frag.InnerXml = New-SubAreaXml $Id $Entity
    $after = if ($AfterEntity) { $parent.SelectSingleNode("SubArea[@Entity='$AfterEntity']") } else { $null }
    if ($after) { [void]$parent.InsertAfter($frag, $after) } else { [void]$parent.AppendChild($frag) }
    return $true
}
function Add-SubArea($doc, $parentXPath, [string]$Id, [string]$Entity, [string]$AfterEntity, [switch]$Quiet) {
    return Add-SubAreaToGroup $doc $doc.SelectSingleNode($parentXPath) $Id $Entity $AfterEntity -Quiet:$Quiet
}

# The group that holds the Invoice entries in the sprk_MatterManagement sitemap, where the invoice submission and billing export entries
# go. One sprk_invoice entry: its group. Several (the dev sitemap lists sprk_invoice under area_mattermanagement/group_work AND under
# area_finance/group_c6c6d7dd): the group that also holds an eBilling sibling of the invoice (approval, correction, submission, export),
# which is the Invoice group of the Finance area. None, or still more than one, is refused with the areas and groups named.
function Get-InvoiceNavGroup($doc) {
    $inv = @($doc.SelectNodes("//SubArea[@Entity='sprk_invoice']"))
    if ($inv.Count -eq 0) { throw 'sprk_MatterManagement has no sprk_invoice subarea: cannot place the invoice submission / billing export entries. Nothing was written.' }
    $groups = [System.Collections.Generic.List[object]]::new(); foreach ($i in $inv) { if (-not $groups.Contains($i.ParentNode)) { $groups.Add($i.ParentNode) } }; $groups = @($groups)
    if ($groups.Count -gt 1) {
        $siblings = 'sprk_invoiceapproval', 'sprk_invoicecorrection', 'sprk_invoicesubmission', 'sprk_billingexport'
        $groups = @($groups | Where-Object { $g = $_; @($siblings | Where-Object { $g.SelectSingleNode("SubArea[@Entity='$_']") }).Count -gt 0 })
    }
    if ($groups.Count -ne 1) {
        $where = (@($inv | ForEach-Object { "$($_.ParentNode.ParentNode.GetAttribute('Id'))/$($_.ParentNode.GetAttribute('Id'))" }) -join ', ')
        throw "sprk_MatterManagement lists sprk_invoice in $($inv.Count) places ($where) and the target group cannot be told apart (none, or more than one, holds an invoice approval / correction / submission / export entry). Fix the sitemap or name the group; nothing was written."
    }
    return $groups[0]
}

# The sprk_MatterManagement edit: invoice submission after the invoice entry, billing export after the submission, both inside the one Invoice
# group. Pure XML: the preflight runs it on a copy before any form is written, Sync-SiteMap runs it for real. Returns true when it changed $doc.
function Update-MatterManagementSiteMap($doc, [switch]$Quiet) {
    $dirty = $false
    $group = Get-InvoiceNavGroup $doc
    if (Add-SubAreaToGroup $doc $group 'subarea_eb_submission' 'sprk_invoicesubmission' 'sprk_invoice' -Quiet:$Quiet) { $dirty = $true }
    # The submission may sit in another group (then the export goes after the invoice entry of this group).
    $anchor = if ($group.SelectSingleNode("SubArea[@Entity='sprk_invoicesubmission']")) { 'sprk_invoicesubmission' } else { 'sprk_invoice' }
    if (Add-SubAreaToGroup $doc $group 'subarea_eb_export' 'sprk_billingexport' $anchor -Quiet:$Quiet) { $dirty = $true }
    return $dirty
}

# The sprk_SpaarkeAdministration edit: the eBilling area / group, its five entries and, once the code page exists, Rule Review. Reads one
# web resource (read only); changes only $doc. Returns true when it changed $doc.
function Update-AdministrationSiteMap($doc, [switch]$Quiet) {
    $dirty = $false
    $siteMap = $doc.SelectSingleNode('/SiteMap')
    if (-not $doc.SelectSingleNode("//Area[@Id='area_ebilling']")) {
        $frag = $doc.CreateDocumentFragment()
        $frag.InnerXml = '<Area Id="area_ebilling" ResourceId="SitemapDesigner.NewTitle" DescriptionResourceId="SitemapDesigner.NewTitle" ShowGroups="true" IntroducedVersion="7.0.0.0"><Titles><Title LCID="1033" Title="eBilling" /></Titles><Group Id="group_ebilling" ResourceId="SitemapDesigner.NewGroup" DescriptionResourceId="SitemapDesigner.NewGroup" IntroducedVersion="7.0.0.0" IsProfile="false" ToolTipResourseId="SitemapDesigner.Unknown"><Titles><Title LCID="1033" Title="Billing administration" /></Titles></Group></Area>'
        [void]$siteMap.AppendChild($frag); $dirty = $true
    }
    foreach ($e in @(@('subarea_eb_setting', 'sprk_ebillingsetting'), @('subarea_eb_timekeeper', 'sprk_timekeeper'), @('subarea_eb_ratecard', 'sprk_ratecard'), @('subarea_eb_codeset', 'sprk_billingcodeset'), @('subarea_eb_ruleset', 'sprk_ruleset'))) {
        # sprk_timekeeper is also on the Matter Management sitemap; the entity check is per sitemap document.
        if (Add-SubArea $doc "//Area[@Id='area_ebilling']/Group[@Id='group_ebilling']" $e[0] $e[1] $null -Quiet:$Quiet) { $dirty = $true }
    }
    # Task 079 (D-114): "Rule Review" opens the sprk_rulereviewpage code page (its own rule set list), after the Rule Sets entry.
    # Added only once the web resource exists, so the entry never points at nothing.
    if (-not $doc.SelectSingleNode("//SubArea[@Id='subarea_eb_rulereview']")) {
        $wr = @((Invoke-Dv -Path "webresourceset?`$select=webresourceid&`$filter=name eq 'sprk_rulereviewpage'").value)
        if ($wr.Count -eq 1) {
            $grp = $doc.SelectSingleNode("//Area[@Id='area_ebilling']/Group[@Id='group_ebilling']")
            if (-not $grp) { throw 'sprk_SpaarkeAdministration has no area_ebilling/group_ebilling group: cannot add the Rule Review entry. Nothing was written.' }
            $frag = $doc.CreateDocumentFragment()
            $frag.InnerXml = '<SubArea Id="subarea_eb_rulereview" Icon="/_imgs/imagestrips/transparent_spacer.gif" Url="$webresource:sprk_rulereviewpage" Client="All,Outlook,OutlookLaptopClient,OutlookWorkstationClient,Web" AvailableOffline="false" PassParams="false" Sku="All,OnPremise,Live,SPLA"><Titles><Title LCID="1033" Title="Rule Review" /></Titles></SubArea>'
            $after = $grp.SelectSingleNode("SubArea[@Id='subarea_eb_ruleset']")
            if ($after) { [void]$grp.InsertAfter($frag, $after) } else { [void]$grp.AppendChild($frag) }
            $dirty = $true
        } elseif (-not $Quiet) {
            Write-Host '  WARN  sprk_rulereviewpage is not on this environment: Rule Review entry not added (deploy the page, then re-run)' -ForegroundColor Yellow
        }
    }
    # Task 196: "Procedures" opens the sprk_procedurespage code page (the Procedure list and detail), next to Rule Review (after it, else after the Rule Sets entry).
    # Added only once the web resource exists, so the entry never points at nothing.
    if (-not $doc.SelectSingleNode("//SubArea[@Id='subarea_eb_procedures']")) {
        $wr = @((Invoke-Dv -Path "webresourceset?`$select=webresourceid&`$filter=name eq 'sprk_procedurespage'").value)
        if ($wr.Count -eq 1) {
            $grp = $doc.SelectSingleNode("//Area[@Id='area_ebilling']/Group[@Id='group_ebilling']")
            if (-not $grp) { throw 'sprk_SpaarkeAdministration has no area_ebilling/group_ebilling group: cannot add the Procedures entry. Nothing was written.' }
            $frag = $doc.CreateDocumentFragment()
            $frag.InnerXml = '<SubArea Id="subarea_eb_procedures" Icon="/_imgs/imagestrips/transparent_spacer.gif" Url="$webresource:sprk_procedurespage" Client="All,Outlook,OutlookLaptopClient,OutlookWorkstationClient,Web" AvailableOffline="false" PassParams="false" Sku="All,OnPremise,Live,SPLA"><Titles><Title LCID="1033" Title="Procedures" /></Titles></SubArea>'
            $after = $grp.SelectSingleNode("SubArea[@Id='subarea_eb_rulereview']")
            if (-not $after) { $after = $grp.SelectSingleNode("SubArea[@Id='subarea_eb_ruleset']") }
            if ($after) { [void]$grp.InsertAfter($frag, $after) } else { [void]$grp.AppendChild($frag) }
            $dirty = $true
        } elseif (-not $Quiet) {
            Write-Host '  WARN  sprk_procedurespage is not on this environment: Procedures entry not added (deploy the page, then re-run)' -ForegroundColor Yellow
        }
    }
    return $dirty
}

# Read only: both sitemap edits on copies of the live sitemaps. A refusal (a missing group, an ambiguous Invoice group, a SubArea Id taken by
# another entity) throws here. Step 0b calls it before any form is written; Sync-Navigation calls it again before its first PATCH, so the order
# of the two sitemaps in step 3 cannot leave one of them written and the other refused.
function Test-NavigationEdits {
    $adm = [xml](Get-SiteMapRow 'sprk_SpaarkeAdministration').sitemapxml
    [void](Update-AdministrationSiteMap $adm -Quiet)
    $mm = [xml](Get-SiteMapRow 'sprk_MatterManagement').sitemapxml
    [void](Update-MatterManagementSiteMap $mm -Quiet)
}

# Step 3: evaluate both edits first (Test-NavigationEdits), then PATCH each sitemap that changed.
function Sync-Navigation {
    Test-NavigationEdits
    Sync-SiteMap 'sprk_SpaarkeAdministration' { param($doc) return (Update-AdministrationSiteMap $doc) }
    Sync-SiteMap 'sprk_MatterManagement' { param($doc) return (Update-MatterManagementSiteMap $doc) }
}

# A sitemap entry only shows when the table is a component of the app module (type 1). AddAppComponents can answer 204 and add
# nothing (project CLAUDE.md section 6), so the result is read back.
function Sync-AppTables([string]$AppUniqueName, [string[]]$Tables) {
    $app = @((Invoke-Dv -Path "appmodules?`$select=appmoduleid,appmoduleidunique&`$filter=uniquename eq '$AppUniqueName'").value)[0]
    $have = @((Invoke-Dv -Path "appmodulecomponents?`$select=objectid&`$filter=_appmoduleidunique_value eq $($app.appmoduleidunique) and componenttype eq 1").value | ForEach-Object { "$($_.objectid)" })
    foreach ($t in $Tables) {
        $id = (Invoke-Dv -Path "EntityDefinitions(LogicalName='$t')?`$select=MetadataId").MetadataId
        if ($have -contains $id) { $Unchanged.Add("app $AppUniqueName has $t"); Write-Host "  unchanged  $AppUniqueName has $t" -ForegroundColor DarkGray; continue }
        if ($WhatIfPreference) { $Changes.Add("WOULD add $t to app $AppUniqueName"); Write-Host "  WOULD  add $t to app $AppUniqueName" -ForegroundColor Yellow; continue }
        Invoke-Dv -Path 'AddAppComponents' -Method POST -Body @{ AppId = $app.appmoduleid; Components = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.entity'; entityid = $id }) } | Out-Null
        $after = @((Invoke-Dv -Path "appmodulecomponents?`$select=objectid&`$filter=_appmoduleidunique_value eq $($app.appmoduleidunique) and componenttype eq 1").value | ForEach-Object { "$($_.objectid)" })
        if ($after -notcontains $id) {
            # Seen on spaarkedev1 2026-10-16 for every table; appmodulecomponent has no Create message either. Only the app designer
            # (or a solution import) adds a table to an app, so this is a manual step reported at the end, not a failure.
            $script:AppTablesMissing += "$t -> $AppUniqueName"
            Write-Host "  WARN  AddAppComponents accepted $t but $AppUniqueName does not list it: add the table in the app designer (Save + Publish)" -ForegroundColor Yellow
            continue
        }
        $script:AppsTouched += $app.appmoduleid
        $Changes.Add("added $t to app $AppUniqueName"); Write-Host "  CHANGED  added $t to app $AppUniqueName" -ForegroundColor Green
    }
}

# ------------------------------------------------------------------------------------------------------------------
# Run
# ------------------------------------------------------------------------------------------------------------------
$script:SiteMapsTouched = @()
$script:AppsTouched = @()
$script:AppTablesMissing = @()
$script:LabelCache = @{}
$script:Metas = @{}
Write-Host "eBilling task 029 - forms, views, navigation   $EnvironmentUrl   solution $SolutionUniqueName   $(if ($WhatIfPreference) { 'WHATIF (no writes)' } else { 'APPLY' })" -ForegroundColor Cyan

Write-Host "`n0. Metadata and pending collateral (read only)"
foreach ($t in $Spec.Keys) { $script:Metas[$t] = Get-TableMeta $t }
$collateral = [System.Collections.Generic.List[string]]::new()
foreach ($t in $Spec.Keys) {
    foreach ($c in @(Get-EntityPublishCollateral -Context $Ctx -Entity $t)) { $collateral.Add("$t | $c") }
}
if ($collateral.Count -gt 0) {
    Write-Host "  pending (unpublished) forms / views of the touched entities:" -ForegroundColor Yellow
    $collateral | ForEach-Object { Write-Host "    $_" -ForegroundColor Yellow }
}
$Evidence['collateralBefore'] = @($collateral)

# Task 151c-2: every subgrid's relationship must exist before any form is written (read only; fails in -WhatIf as well).
foreach ($t in $Spec.Keys) {
    if ($Spec[$t].ContainsKey('Subgrids')) { foreach ($sub in $Spec[$t].Subgrids) { Assert-SubgridRelationship $sub } }
}

# DEF-046: the navigation edit is checked on a copy of the live sitemap BEFORE any form is written, so a sitemap it cannot place the entries in
# refuses here (nothing written) and not in step 3 after the forms are already written and before they are published. Read only.
if (-not $FormsOnly) {
    Write-Host "`n0b. Navigation preflight (read only)"
    Test-NavigationEdits
    Write-Host '  sprk_SpaarkeAdministration and sprk_MatterManagement: the navigation entries can be placed' -ForegroundColor DarkGray
}

Write-Host "`n1. Forms"
foreach ($t in $Spec.Keys) { Write-Host " $t"; Sync-Form $t $Spec[$t] }

if ($FormsOnly) {
    Write-Host "`n2-3. Views, navigation and app tables skipped (-FormsOnly)"
} else {
Write-Host "`n2. Views"
foreach ($t in $Spec.Keys) { Sync-ActiveView $t $Spec[$t] }
if (-not $SiteMapOnly -and ($Tables.Count -eq 0 -or $Tables -contains 'sprk_invoice')) { Sync-InvoicesToReview }

Write-Host "`n3. Navigation"
Sync-Navigation

if ($Tables.Count -eq 0 -and -not $SiteMapOnly) {
    Sync-AppTables 'sprk_SpaarkeAdministration' @('sprk_ebillingsetting', 'sprk_timekeeper', 'sprk_ratecard', 'sprk_billingcodeset', 'sprk_ruleset')
    Sync-AppTables 'sprk_MatterManagement' @('sprk_invoicesubmission', 'sprk_billingexport')
} else { Write-Host "  app tables skipped ($(if ($SiteMapOnly) { '-SiteMapOnly' } else { '-Tables' }))" -ForegroundColor DarkGray }
}

Write-Host "`n4. Publish (entity-scoped; never a tenant-wide publish)"
$pendingOthers = @($collateral | Where-Object {
        $id = ($_ -replace '^.*\(([0-9a-fA-F-]{36})\)\s*$', '$1').ToLowerInvariant()
        -not $EditedIds.Contains($id)
    })
if ($Touched.Count -eq 0 -and $script:SiteMapsTouched.Count -eq 0 -and $script:AppsTouched.Count -eq 0) {
    Write-Host '  nothing changed - no publish' -ForegroundColor DarkGray
} elseif ($WhatIfPreference) {
    Write-Host "  WhatIf: publish skipped (would publish: $(@($Touched) -join ', '))"
} else {
    if ($pendingOthers.Count -gt 0 -and -not $AllowPendingCollateral) {
        Write-Host '  REFUSING to publish: pending forms / views this script does not edit would go live too:' -ForegroundColor Red
        $pendingOthers | ForEach-Object { Write-Host "    $_" -ForegroundColor Red }
        Write-Host '  Re-run with -AllowPendingCollateral after the owner of those changes agrees.' -ForegroundColor Red
        exit 2
    }
    if ($pendingOthers.Count -gt 0) { Write-Host "  -AllowPendingCollateral: publishing $($pendingOthers.Count) other pending item(s) of the touched entities" -ForegroundColor Yellow }
    $apps = foreach ($u in 'sprk_SpaarkeAdministration', 'sprk_MatterManagement') { @((Invoke-Dv -Path "appmodules?`$select=appmoduleid&`$filter=uniquename eq '$u'").value)[0].appmoduleid }
    $ents = (@($Touched | Sort-Object) | ForEach-Object { "<entity>$_</entity>" }) -join ''
    $parts = ''
    if ($ents) { $parts += "<entities>$ents</entities>" }
    if ($script:SiteMapsTouched.Count -gt 0) {
        $parts += '<sitemaps>' + ((@($script:SiteMapsTouched) | ForEach-Object { "<sitemap>{$_}</sitemap>" }) -join '') + '</sitemaps>'
    }
    if ($script:SiteMapsTouched.Count -gt 0 -or $script:AppsTouched.Count -gt 0) {
        $parts += '<appmodules>' + ((@($apps) | ForEach-Object { "<appmodule>{$_}</appmodule>" }) -join '') + '</appmodules>'
    }
    Invoke-PublishXml -Context $Ctx -ParameterXml "<importexportxml>$parts</importexportxml>"
    Write-Host "  published: entities $(@($Touched | Sort-Object) -join ', '); sitemaps $($script:SiteMapsTouched.Count); app modules $(if ($script:SiteMapsTouched.Count -gt 0 -or $script:AppsTouched.Count -gt 0) { 2 } else { 0 })" -ForegroundColor Green
    $left = @()
    foreach ($t in $Touched) { $left += @(Get-EntityPublishCollateral -Context $Ctx -Entity $t | ForEach-Object { "$t | $_" }) }
    if ($left.Count -gt 0) { Write-Host '  WARN still unpublished after publish:' -ForegroundColor Yellow; $left | ForEach-Object { Write-Host "    $_" -ForegroundColor Yellow } }
    else { Write-Host '  read-back: no pending form / view left on the touched entities' -ForegroundColor Green }
}

Write-Host "`n================ Summary ================"
Write-Host "changed  : $($Changes.Count)"
$Changes | ForEach-Object { Write-Host "   $_" }
Write-Host "unchanged: $($Unchanged.Count)"
Write-Host "`nEvidence (ids):"
foreach ($k in $Evidence.Keys) { Write-Host "   $k = $($Evidence[$k] -join '; ')" }
if ($script:AppTablesMissing.Count -gt 0) {
    Write-Host "`nMANUAL STEP (app designer, make.powerapps.com): add these tables to the app, then Save and Publish. Until then the sitemap entry opens nothing:" -ForegroundColor Yellow
    $script:AppTablesMissing | ForEach-Object { Write-Host "   $_" -ForegroundColor Yellow }
}
if ($WhatIfPreference) { Write-Host 'WhatIf run: nothing was written.' }
