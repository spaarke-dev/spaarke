<#
.SYNOPSIS
    Builds the IP user interface of the Matter Management app in DEV (spaarke-ip-module-r1 task 040, FR-24): the four areas
    Patents, Trademarks, Designs and All IP, the IP Family and IP Right main forms, the portfolio / per-type / family-member
    views, the form-script web resource, the app-module components, and a SCOPED publish. DRY RUN by default; -Apply writes;
    -Verify checks (read-only, exit 0 / 1).

.DESCRIPTION
    What it writes (all idempotent: each item is compared with the live copy and written only when it differs):
      1. Web resource  sprk_ipright_form.js (JScript) from src/client/webresources/js/sprk_ipright_form.js, added to SpaarkeMaster.
      2. Views (savedquery, public, stable ids, added to SpaarkeMaster):
           sprk_ipright   IP Portfolio (every type), Patents, Utility Models, SPCs, Trademarks, Designs, Family Members (rights
                          grouped by parent), and three subgrid views (Right Links, Inventors, Owners)
           sprk_ipfamily  IP Families (every type), Patent Families, Trademark Families, Design Families
         Views filter on the indexed columns (IP type, office, lifecycle, family) and on statecode only.
      3. Forms: the existing MAIN form of sprk_ipright and of sprk_ipfamily is rewritten (name "IP Right" / "IP Family"):
           - IP Right: one tab; sections sec_core, sec_numbers, sec_dates, sec_parties, sec_parent, sec_priority,
             sec_patentfacts, sec_entitysize, sec_pctfacts. Each is named sec_<name> after the filing-type section vocabulary
             (sprk_ipfilingtype_ref.sprk_formsections), so the form script shows or hides it by the right's filing type.
           - IP Family: general, renewal instruction (read-only), members, inventors and owners.
         Controls are built from the column metadata in the environment (label, type), so a column that does not exist yet is
         left out and reported PENDING (sprk_allowancedate and sprk_nationalphaseentrydate arrive with task 050; re-run -Apply
         after it). Every column the BFF owns (the list in sprk_ipright_form.js: RIGHT_READ_ONLY / FAMILY_READ_ONLY) is
         written with disabled="true"; the form library locks them again at run time. The forms register the library and
         its OnLoad handler.
      4. Site map of sprk_MatterManagement: four Area elements (area_ip_patents, area_ip_trademarks, area_ip_designs,
         area_ip_all) inserted after the main area. Existing areas are not touched (proved by comparing their XML before and
         after). Sub areas open a view of sprk_ipright / sprk_ipfamily; they carry a Read privilege check on the table.
      5. App module components: the IP tables (and the reference tables the forms look up) are added to the app.
      6. PublishXml scoped to exactly: sprk_ipright, sprk_ipfamily, the web resource, the site map, the app module. Never a
         tenant-wide publish (D-83). Pending changes on those entities that this script did not write stop the publish
         (scripts/lib/Publish-SolutionComponents.ps1, D-103).

    What it never does: write a record of any IP table, import a solution ZIP, touch another environment, delete a component,
    or create a table, column or plugin. The source sync of forms, views, site map and web resource into the unpacked
    SpaarkeMaster solution is task 046 (ADR-027); this script is the dev-side authoring step.

    Rollback: see projects/spaarke-ip-module-r1/notes/task-040-notes.md (remove the four areas by id, restore the two forms from
    the saved copies, delete the views and the web resource by id).

.PARAMETER EnvironmentUrl
    Must be the DEV environment (spaarkedev1). Any other host is refused: another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    Unmanaged solution the new components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Write what differs, publish the scoped plan, then run the checks.

.PARAMETER Verify
    Read-only: every component, the read-only controls, the site map and the published state.

.PARAMETER BackupPath
    Folder for the saved copies of the forms and site map taken before the first write (default: a temp folder, printed).

.EXAMPLE
    pwsh scripts/Deploy-IpMatterManagementUi.ps1            # dry run
    pwsh scripts/Deploy-IpMatterManagementUi.ps1 -Apply
    pwsh scripts/Deploy-IpMatterManagementUi.ps1 -Verify

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login`. No secrets. Exit codes: 0 = done / dry run / VERIFY PASS; 1 = VERIFY FAIL
    or an error.
#>

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [ValidatePattern('^[A-Za-z0-9_]+$')][string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify,
    [string]$BackupPath = ''
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; pass at most one.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if (([uri]$EnvironmentUrl).Host -ne 'spaarkedev1.crm.dynamics.com') {
    throw "Refusing $EnvironmentUrl : task 040 is authorised for DEV (spaarkedev1) only. Another environment needs the owner's OK."
}
. (Join-Path $PSScriptRoot 'lib/Publish-SolutionComponents.ps1')
. (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
$RepoRoot = Split-Path $PSScriptRoot -Parent
$ScriptFile = Join-Path $RepoRoot 'src/client/webresources/js/sprk_ipright_form.js'

$AppUniqueName = 'sprk_MatterManagement'
$WebResourceName = 'sprk_ipright_form.js'
$Right = 'sprk_ipright'
$Family = 'sprk_ipfamily'
$script:Problems = New-Object System.Collections.Generic.List[string]
$script:Pending = New-Object System.Collections.Generic.List[string]
$script:Changed = New-Object System.Collections.Generic.List[string]

function Write-Step([string]$Text) { Write-Host "`n== $Text" -ForegroundColor Cyan }
function Write-Ok([string]$Text) { Write-Host "  OK       $Text" -ForegroundColor Green }
function Write-Would([string]$Text) { Write-Host "  WOULD    $Text" -ForegroundColor Yellow }
function Write-Did([string]$Text) { Write-Host "  CHANGED  $Text" -ForegroundColor Magenta; $script:Changed.Add($Text) }
function Add-Problem([string]$Text) { Write-Host "  FAIL     $Text" -ForegroundColor Red; $script:Problems.Add($Text) }
function Add-Pending([string]$Text) { Write-Host "  PENDING  $Text" -ForegroundColor DarkYellow; $script:Pending.Add($Text) }

$ctx = Get-DataverseApiContext -EnvironmentUrl $EnvironmentUrl
$Api = $ctx.Api

function Invoke-Dv {
    param([string]$Method = 'GET', [string]$Path, $Body = $null, [hashtable]$Extra = @{})
    $h = @{} + $ctx.Headers
    foreach ($k in $Extra.Keys) { $h[$k] = $Extra[$k] }
    $p = @{ Method = $Method; Headers = $h; Uri = "$Api/$Path" }
    if ($null -ne $Body) { $p.Body = ($Body | ConvertTo-Json -Depth 20 -Compress); $p.ContentType = 'application/json; charset=utf-8' }
    try { return Invoke-RestMethod @p }
    catch {
        $msg = $_.Exception.Message
        if ($_.ErrorDetails.Message) { $msg = "$msg :: $($_.ErrorDetails.Message)" }
        throw "Dataverse $Method $Path failed: $msg"
    }
}

function New-StableGuid([string]$Seed) {
    $md5 = [Security.Cryptography.MD5]::Create()
    return ([guid]::new($md5.ComputeHash([Text.Encoding]::UTF8.GetBytes("spaarke-ip-ui/$Seed")))).ToString()
}
function Esc([string]$s) { return [System.Security.SecurityElement]::Escape($s) }

# ================================================================================================================
# Specification
# ================================================================================================================
$ClassId = @{
    Text = '{4273EDBD-AC1D-40D3-9FB2-095C621B552D}'; Lookup = '{270BD3DB-D9AF-4782-9025-509E298DEC0A}'
    Picklist = '{3EF39988-22BB-4F0B-BBBE-64B5A3748AEE}'; Date = '{5B773807-9FB2-42DB-97C3-7A91EFF8ADFF}'
    Whole = '{C6D124CA-7EDA-4A60-AEA9-7FB8D318B68F}'; Memo = '{E0DECE4B-6FC8-4A8F-A065-082708572369}'
    Boolean = '{67FAC785-CD58-4F9F-ABB3-4B7DDC6ED5ED}'; Decimal = '{C3EFE0C3-0EC6-42BE-8349-CBD9079AFD23}'
    Subgrid = '{E7A81278-8635-4D9E-8D4D-59480B391C5B}'
}
$AttrTypeToClass = @{ String = 'Text'; Lookup = 'Lookup'; Owner = 'Lookup'; Customer = 'Lookup'; Picklist = 'Picklist'; DateTime = 'Date'; Integer = 'Whole'; BigInt = 'Whole'; Memo = 'Memo'; Boolean = 'Boolean'; Decimal = 'Decimal'; Double = 'Decimal'; Money = 'Decimal' }

# The IP type option values (global choice sprk_iptype, task 010).
$IpType = @{ Patent = 659490000; UtilityModel = 659490001; Design = 659490002; Trademark = 659490003; Spc = 659490004 }

# The columns the form library locks: ONE list, read from the library so the form XML and the script cannot drift.
function Get-LibraryList([string]$Name) {
    $js = Get-Content $ScriptFile -Raw
    $m = [regex]::Match($js, "ns\.$Name\s*=\s*\[(?<body>[^\]]*)\]")
    if (-not $m.Success) { throw "Cannot read ns.$Name from $ScriptFile" }
    return @([regex]::Matches($m.Groups['body'].Value, '"([a-z0-9_]+)"') | ForEach-Object { $_.Groups[1].Value })
}
$RightReadOnly = Get-LibraryList 'RIGHT_READ_ONLY'
$FamilyReadOnly = Get-LibraryList 'FAMILY_READ_ONLY'

# Columns the task requires on the right form and read-only (criterion 4): the form must carry them.
$RightMustBeLocked = @('sprk_iptype', 'sprk_officeid', 'sprk_filingtypeid', 'sprk_parentrightid', 'sprk_familyid', 'sprk_referencenumber',
    'sprk_applicationnumber', 'sprk_publicationnumber', 'sprk_registrationnumber', 'sprk_internationalnumber', 'sprk_lifecycle')

# View ids are stable so a form subgrid can name its view before the view exists.
function Get-ViewId([string]$Key) { return New-StableGuid "view/$Key" }

# --- views ----------------------------------------------------------------------------------------------------
$RightCols = @('sprk_name', 'sprk_referencenumber', 'sprk_iptype', 'sprk_officeid', 'sprk_filingtypeid', 'sprk_stageid', 'sprk_lifecycle', 'ownerid', 'a_family.sprk_clientid', 'sprk_filingdate', 'sprk_nextrenewaldate')
$PerTypeCols = @('sprk_name', 'sprk_referencenumber', 'sprk_officeid', 'sprk_filingtypeid', 'sprk_stageid', 'sprk_lifecycle', 'ownerid', 'a_family.sprk_clientid', 'sprk_filingdate', 'sprk_nextrenewaldate')
$FamilyCols = @('sprk_name', 'sprk_referencenumber', 'sprk_iptype', 'sprk_clientid', 'sprk_matterid', 'sprk_earliestprioritydate', 'ownerid')
$Views = @(
    @{ Key = 'right-portfolio'; Table = $Right; Name = 'IP Portfolio'; Desc = 'Every IP right of every type, by owner, office and status.'; Cols = $RightCols; Type = $null; Order = @('sprk_referencenumber') }
    @{ Key = 'right-patents'; Table = $Right; Name = 'Patents'; Desc = 'Patent rights only.'; Cols = $PerTypeCols; Type = $IpType.Patent; Order = @('sprk_referencenumber') }
    @{ Key = 'right-utilitymodels'; Table = $Right; Name = 'Utility Models'; Desc = 'Utility model rights only.'; Cols = $PerTypeCols; Type = $IpType.UtilityModel; Order = @('sprk_referencenumber') }
    @{ Key = 'right-spcs'; Table = $Right; Name = 'SPCs'; Desc = 'Supplementary protection certificate rights only.'; Cols = $PerTypeCols; Type = $IpType.Spc; Order = @('sprk_referencenumber') }
    @{ Key = 'right-trademarks'; Table = $Right; Name = 'Trademarks'; Desc = 'Trademark rights only.'; Cols = $PerTypeCols; Type = $IpType.Trademark; Order = @('sprk_referencenumber') }
    @{ Key = 'right-designs'; Table = $Right; Name = 'Designs'; Desc = 'Design rights only.'; Cols = $PerTypeCols; Type = $IpType.Design; Order = @('sprk_referencenumber') }
    @{ Key = 'right-familymembers'; Table = $Right; Name = 'Family Members'; Desc = 'Rights of a family, grouped under their procedural parent (root rights first).'
        Cols = @('sprk_name', 'sprk_referencenumber', 'sprk_parentrightid', 'sprk_filingtypeid', 'sprk_officeid', 'sprk_stageid', 'sprk_lifecycle', 'sprk_filingdate'); Type = $null
        Order = @('sprk_parentrightid', 'sprk_referencenumber') }
    @{ Key = 'link-subgrid'; Table = 'sprk_iprightlink'; Name = 'Links of a Right'; Desc = 'Priority, benefit and other links of one right (subgrid).'
        Cols = @('sprk_name', 'sprk_linktypeid', 'sprk_torightid', 'sprk_outsidenumber', 'sprk_outsideofficeid', 'sprk_outsidedate', 'sprk_claimed'); Type = $null; Order = @('createdon') }
    @{ Key = 'inventor-subgrid'; Table = 'sprk_ipinventorlink'; Name = 'Inventors of a Right or Family'; Desc = 'Inventor links in order (subgrid). Personal columns are not shown.'
        Cols = @('sprk_name', 'sprk_inventorid', 'sprk_sortorder', 'sprk_sharepercent', 'sprk_employeeinvention', 'sprk_inheritedfromfamily'); Type = $null; Order = @('sprk_sortorder') }
    @{ Key = 'ownership-subgrid'; Table = 'sprk_ipownership'; Name = 'Owners of a Right or Family'; Desc = 'Applicants and owners with share and period (subgrid).'
        Cols = @('sprk_name', 'sprk_organizationid', 'sprk_contactid', 'sprk_ownershiprole', 'sprk_sharepercent', 'sprk_fromdate', 'sprk_todate', 'sprk_inheritedfromfamily'); Type = $null; Order = @('sprk_fromdate') }
    @{ Key = 'family-all'; Table = $Family; Name = 'IP Families'; Desc = 'Every IP family of every type.'; Cols = $FamilyCols; Type = $null; Order = @('sprk_referencenumber') }
    @{ Key = 'family-patents'; Table = $Family; Name = 'Patent Families'; Desc = 'Patent families.'; Cols = $FamilyCols; Type = $IpType.Patent; Order = @('sprk_referencenumber') }
    @{ Key = 'family-trademarks'; Table = $Family; Name = 'Trademark Families'; Desc = 'Trademark (mark) families.'; Cols = $FamilyCols; Type = $IpType.Trademark; Order = @('sprk_referencenumber') }
    @{ Key = 'family-designs'; Table = $Family; Name = 'Design Families'; Desc = 'Design families.'; Cols = $FamilyCols; Type = $IpType.Design; Order = @('sprk_referencenumber') }
)
$ViewPk = @{ sprk_ipright = 'sprk_iprightid'; sprk_ipfamily = 'sprk_ipfamilyid'; sprk_iprightlink = 'sprk_iprightlinkid'; sprk_ipinventorlink = 'sprk_ipinventorlinkid'; sprk_ipownership = 'sprk_ipownershipid' }
$ViewJump = @{ sprk_ipright = 'sprk_name'; sprk_ipfamily = 'sprk_name'; sprk_iprightlink = 'sprk_name'; sprk_ipinventorlink = 'sprk_name'; sprk_ipownership = 'sprk_name' }
# Tables whose views this script owns (each is published with the script's other changes).
$ViewTables = @('sprk_ipright', 'sprk_ipfamily', 'sprk_iprightlink', 'sprk_ipinventorlink', 'sprk_ipownership')

# --- forms ------------------------------------------------------------------------------------------------------
# Each section: Name, Title, Fields (column logical names), Grids (title, relationship, target table, view key).
$RightSections = @(
    @{ Name = 'sec_core'; Title = 'Right'; Fields = @('sprk_name', 'sprk_familyid', 'sprk_iptype', 'sprk_officeid', 'sprk_filingtypeid', 'sprk_stageid', 'sprk_lifecycle', 'sprk_closedreasonid', 'sprk_matterid', 'ownerid') }
    @{ Name = 'sec_numbers'; Title = 'Numbers'; Fields = @('sprk_referencenumber', 'sprk_referencenumberalias', 'sprk_applicationnumber', 'sprk_publicationnumber', 'sprk_publicationkindcode', 'sprk_registrationnumber', 'sprk_registrationkindcode', 'sprk_internationalnumber', 'sprk_officestatuscode', 'sprk_officestatustext', 'sprk_officestatusdate') }
    @{ Name = 'sec_dates'; Title = 'Dates and renewal'; Fields = @('sprk_filingdate', 'sprk_earliestprioritydate', 'sprk_publicationdate', 'sprk_allowancedate', 'sprk_grantdate', 'sprk_nationalphaseentrydate', 'sprk_expirydate', 'sprk_nextrenewaldate', 'sprk_renewalscope', 'sprk_renewalinstruction', 'sprk_renewalinstructionfromperiod', 'sprk_renewalservicestartdate') }
    @{ Name = 'sec_parties'; Title = 'Parties'; Fields = @('sprk_agentid', 'sprk_agentreference', 'sprk_annuityproviderid', 'sprk_annuityproviderreference', 'sprk_billingpartyid', 'sprk_billingpartyreference')
       Grids = @(@{ Id = 'subgrid_inventors'; Title = 'Inventors'; Rel = 'sprk_ipright_ipinventorlink_right'; Target = 'sprk_ipinventorlink'; View = 'inventor-subgrid' },
                 @{ Id = 'subgrid_owners'; Title = 'Applicants and owners'; Rel = 'sprk_ipright_ipownership_right'; Target = 'sprk_ipownership'; View = 'ownership-subgrid' }) }
    @{ Name = 'sec_parent'; Title = 'Parent right'; Fields = @('sprk_parentrightid')
       Grids = @(@{ Id = 'subgrid_childrights'; Title = 'Child rights'; Rel = 'sprk_ipright_parentright'; Target = 'sprk_ipright'; View = 'right-familymembers' }) }
    @{ Name = 'sec_priority'; Title = 'Priority and related rights'; Fields = @()
       Grids = @(@{ Id = 'subgrid_links'; Title = 'Priority, benefit and related rights'; Rel = 'sprk_ipright_iprightlink_from'; Target = 'sprk_iprightlink'; View = 'link-subgrid' }) }
    @{ Name = 'sec_patentfacts'; Title = 'Patent facts'; Fields = @('sprk_languagecode', 'sprk_claimscount', 'sprk_docdbfamilyid', 'sprk_inpadocfamilyid') }
    @{ Name = 'sec_entitysize'; Title = 'Entity size'; Fields = @('sprk_entitysize') }
    @{ Name = 'sec_pctfacts'; Title = 'PCT facts'; Fields = @('sprk_receivingofficeid', 'sprk_isaid') }
)
$RightHeader = @('sprk_referencenumber', 'sprk_lifecycle', 'sprk_officeid', 'ownerid')
$FamilySections = @(
    @{ Name = 'fam_general'; Title = 'Family'; Fields = @('sprk_name', 'sprk_iptype', 'sprk_referencenumber', 'sprk_referencenumberalias', 'sprk_clientid', 'sprk_matterid', 'sprk_earliestprioritydate', 'sprk_firstfilingrightid', 'ownerid') }
    @{ Name = 'fam_renewal'; Title = 'Standing renewal instruction'; Fields = @('sprk_renewalscope', 'sprk_renewalinstruction', 'sprk_renewalinstructionfromperiod', 'sprk_renewalservicestartdate') }
    @{ Name = 'fam_members'; Title = 'Family members'; Fields = @()
       Grids = @(@{ Id = 'subgrid_members'; Title = 'Rights in this family'; Rel = 'sprk_ipfamily_ipright_family'; Target = 'sprk_ipright'; View = 'right-familymembers' }) }
    @{ Name = 'fam_parties'; Title = 'Parties'; Fields = @()
       Grids = @(@{ Id = 'subgrid_inventors'; Title = 'Inventors'; Rel = 'sprk_ipfamily_ipinventorlink_family'; Target = 'sprk_ipinventorlink'; View = 'inventor-subgrid' },
                 @{ Id = 'subgrid_owners'; Title = 'Applicants and owners'; Rel = 'sprk_ipfamily_ipownership_family'; Target = 'sprk_ipownership'; View = 'ownership-subgrid' }) }
)
$FamilyHeader = @('sprk_referencenumber', 'sprk_iptype', 'sprk_clientid', 'ownerid')

# --- site map -----------------------------------------------------------------------------------------------------
# Sub area: title, table, view key.
$Areas = @(
    @{ Id = 'area_ip_patents'; Title = 'Patents'; Group = 'Patents'; Items = @(
            @{ Title = 'Patent families'; Table = $Family; View = 'family-patents' }, @{ Title = 'Patents'; Table = $Right; View = 'right-patents' },
            @{ Title = 'Utility models'; Table = $Right; View = 'right-utilitymodels' }, @{ Title = 'SPCs'; Table = $Right; View = 'right-spcs' }) }
    @{ Id = 'area_ip_trademarks'; Title = 'Trademarks'; Group = 'Trademarks'; Items = @(
            @{ Title = 'Trademark families'; Table = $Family; View = 'family-trademarks' }, @{ Title = 'Trademarks'; Table = $Right; View = 'right-trademarks' }) }
    @{ Id = 'area_ip_designs'; Title = 'Designs'; Group = 'Designs'; Items = @(
            @{ Title = 'Design families'; Table = $Family; View = 'family-designs' }, @{ Title = 'Designs'; Table = $Right; View = 'right-designs' }) }
    @{ Id = 'area_ip_all'; Title = 'All IP'; Group = 'All intellectual property'; Items = @(
            @{ Title = 'IP portfolio'; Table = $Right; View = 'right-portfolio' }, @{ Title = 'All families'; Table = $Family; View = 'family-all' },
            @{ Title = 'Family members'; Table = $Right; View = 'right-familymembers' }) }
)

# App components: the IP tables and the reference tables the forms look up (lookups and subgrids open them).
$AppTables = @('sprk_ipfamily', 'sprk_ipright', 'sprk_iprightlink', 'sprk_ipinventorlink', 'sprk_ipinventor', 'sprk_ipownership',
    'sprk_ipfilingtype_ref', 'sprk_ipstage_ref', 'sprk_ipclosedreason_ref', 'sprk_iplinktype_ref', 'sprk_countryregion_ref')

# ================================================================================================================
# Metadata
# ================================================================================================================
function Get-ColumnMap([string]$Table) {
    $r = Invoke-Dv -Path "EntityDefinitions(LogicalName='$Table')/Attributes?`$select=LogicalName,AttributeType,DisplayName,IsValidForForm"
    $map = @{}
    foreach ($a in $r.value) {
        $label = $a.DisplayName.UserLocalizedLabel.Label
        if (-not $label) { $label = $a.LogicalName }
        $map[$a.LogicalName] = @{ Type = $a.AttributeType; Label = $label; ValidForForm = [bool]$a.IsValidForForm }
    }
    return $map
}

# ================================================================================================================
# Form XML
# ================================================================================================================
function New-CellXml {
    param([string]$FormKey, [string]$Column, [hashtable]$Cols, [string[]]$ReadOnly, [string]$IdPrefix = '', [bool]$Header = $false)
    $meta = $Cols[$Column]
    $class = $ClassId[$AttrTypeToClass[$meta.Type]]
    $cid = if ($Header) { "header_$Column" } else { $Column }
    $disabled = if ($ReadOnly -contains $Column) { ' disabled="true"' } else { '' }
    $id = '{' + (New-StableGuid "$FormKey/cell/$IdPrefix$Column") + '}'
    $label = Esc $meta.Label
    $showLabel = if ($Header) { ' showlabel="false"' } else { '' }
    $span = if ($meta.Type -eq 'Memo') { ' colspan="2" rowspan="2"' } else { '' }
    return "<cell id=`"$id`"$showLabel$span><labels><label description=`"$label`" languagecode=`"1033`" /></labels><control id=`"$cid`" classid=`"$class`" datafieldname=`"$Column`"$disabled /></cell>"
}

function New-GridCellXml {
    param([string]$FormKey, [hashtable]$Grid)
    $id = '{' + (New-StableGuid "$FormKey/cell/$($Grid.Id)") + '}'
    $view = '{' + (Get-ViewId $Grid.View).ToUpper() + '}'
    return ('<cell id="{0}" colspan="2" rowspan="6" showlabel="true"><labels><label description="{1}" languagecode="1033" /></labels>' +
        '<control id="{2}" classid="{3}" indicationOfSubgrid="true"><parameters><ViewId>{4}</ViewId><IsUserView>false</IsUserView>' +
        '<RelationshipName>{5}</RelationshipName><TargetEntityType>{6}</TargetEntityType><AutoExpand>Fixed</AutoExpand>' +
        '<EnableQuickFind>false</EnableQuickFind><EnableViewPicker>false</EnableViewPicker><EnableJumpBar>false</EnableJumpBar>' +
        '<ChartGridMode>Grid</ChartGridMode><VisualizationId /><IsUserChart>false</IsUserChart><EnableChartPicker>false</EnableChartPicker>' +
        '<RecordsPerPage>10</RecordsPerPage></parameters></control></cell>') -f $id, (Esc $Grid.Title), $Grid.Id, $ClassId.Subgrid, $view, $Grid.Rel, $Grid.Target
}

function New-FormXml {
    param([string]$FormKey, [object[]]$Sections, [string[]]$Header, [hashtable]$Cols, [string[]]$ReadOnly, [string]$OnLoadFunction)
    $sb = New-Object System.Text.StringBuilder
    $left = @()   # columns the form wants but the environment does not have yet
    $onForm = New-Object System.Collections.Generic.List[string]
    [void]$sb.Append('<form headerdensity="HighWithControls" shownavigationbar="true"><tabs>')
    $tabId = '{' + (New-StableGuid "$FormKey/tab/general") + '}'
    [void]$sb.Append("<tab name=`"tab_general`" id=`"$tabId`" IsUserDefined=`"1`" verticallayout=`"true`" expanded=`"true`" showlabel=`"true`"><labels><label description=`"General`" languagecode=`"1033`" /></labels><columns><column width=`"100%`"><sections>")
    foreach ($s in $Sections) {
        $cells = @()
        foreach ($f in $s.Fields) {
            if (-not $Cols.ContainsKey($f) -or -not $Cols[$f].ValidForForm -or -not $AttrTypeToClass.ContainsKey($Cols[$f].Type)) { $left += $f; continue }
            $cells += (New-CellXml -FormKey $FormKey -Column $f -Cols $Cols -ReadOnly $ReadOnly)
            $onForm.Add($f)
        }
        $secId = '{' + (New-StableGuid "$FormKey/section/$($s.Name)") + '}'
        [void]$sb.Append("<section name=`"$($s.Name)`" id=`"$secId`" IsUserDefined=`"1`" showlabel=`"true`" showbar=`"true`" layout=`"varwidth`" celllabelalignment=`"Left`" celllabelposition=`"Top`" columns=`"11`" labelwidth=`"115`"><labels><label description=`"$(Esc $s.Title)`" languagecode=`"1033`" /></labels><rows>")
        for ($i = 0; $i -lt $cells.Count; $i += 2) {
            [void]$sb.Append('<row>' + $cells[$i] + $(if ($i + 1 -lt $cells.Count) { $cells[$i + 1] } else { '' }) + '</row>')
        }
        foreach ($g in @($s.Grids)) { if ($g) { [void]$sb.Append('<row>' + (New-GridCellXml -FormKey $FormKey -Grid $g) + '</row>') } }
        [void]$sb.Append('</rows></section>')
    }
    [void]$sb.Append('</sections></column></columns></tab></tabs>')
    $hcells = @($Header | Where-Object { $Cols.ContainsKey($_) } | ForEach-Object { New-CellXml -FormKey $FormKey -Column $_ -Cols $Cols -ReadOnly $ReadOnly -IdPrefix 'header/' -Header $true })
    $hid = '{' + (New-StableGuid "$FormKey/header") + '}'
    [void]$sb.Append("<header id=`"$hid`" celllabelposition=`"Top`" columns=`"1111`" labelwidth=`"115`" celllabelalignment=`"Left`"><rows><row>" + ($hcells -join '') + '</row></rows></header>')
    $libId = '{' + (New-StableGuid "$FormKey/library") + '}'
    $hdl = '{' + (New-StableGuid "$FormKey/handler/onload") + '}'
    [void]$sb.Append("<formLibraries><Library name=`"$WebResourceName`" libraryUniqueId=`"$libId`" /></formLibraries>")
    [void]$sb.Append("<events><event name=`"onload`" application=`"false`" active=`"false`"><Handlers><Handler functionName=`"$OnLoadFunction`" libraryName=`"$WebResourceName`" handlerUniqueId=`"$hdl`" enabled=`"true`" parameters=`"`" passExecutionContext=`"true`" /></Handlers></event></events>")
    [void]$sb.Append('</form>')
    return [pscustomobject]@{ Xml = $sb.ToString(); Left = @($left | Select-Object -Unique); OnForm = @($onForm) }
}

# ================================================================================================================
# View XML
# ================================================================================================================
function New-ViewXml {
    param([hashtable]$V, [hashtable]$ObjectCodes, [hashtable]$ColMaps)
    $table = $V.Table
    $pk = $ViewPk[$table]
    $colMap = $ColMaps[$table]
    $cols = @($V.Cols | Where-Object { $_ -like 'a_family.*' -or $colMap.ContainsKey($_) -or $_ -in @('createdon', 'ownerid') })
    $fetch = "<fetch version=`"1.0`" mapping=`"logical`" distinct=`"false`"><entity name=`"$table`">"
    foreach ($c in $cols) { if ($c -notlike 'a_family.*') { $fetch += "<attribute name=`"$c`" />" } }
    $fetch += "<attribute name=`"$pk`" />"
    foreach ($o in @($V.Order)) { $fetch += "<order attribute=`"$o`" descending=`"false`" />" }
    $fetch += '<filter type="and"><condition attribute="statecode" operator="eq" value="0" />'
    if ($null -ne $V.Type) { $fetch += "<condition attribute=`"sprk_iptype`" operator=`"eq`" value=`"$($V.Type)`" />" }
    $fetch += '</filter>'
    if ($cols | Where-Object { $_ -like 'a_family.*' }) {
        $fetch += '<link-entity name="sprk_ipfamily" from="sprk_ipfamilyid" to="sprk_familyid" alias="a_family" link-type="outer">'
        foreach ($c in ($cols | Where-Object { $_ -like 'a_family.*' })) { $fetch += "<attribute name=`"$($c.Split('.')[1])`" />" }
        $fetch += '</link-entity>'
    }
    $fetch += '</entity></fetch>'
    $widths = @{ sprk_name = 240; sprk_referencenumber = 170; sprk_iptype = 110; sprk_officeid = 120; sprk_filingtypeid = 190; sprk_stageid = 150; sprk_lifecycle = 110; ownerid = 150; 'a_family.sprk_clientid' = 170; sprk_filingdate = 110; sprk_nextrenewaldate = 130; sprk_parentrightid = 190 }
    $layout = "<grid name=`"resultset`" object=`"$($ObjectCodes[$table])`" jump=`"$($ViewJump[$table])`" select=`"1`" icon=`"1`" preview=`"1`"><row name=`"result`" id=`"$pk`">"
    foreach ($c in $cols) { $w = if ($widths.ContainsKey($c)) { $widths[$c] } else { 140 }; $layout += "<cell name=`"$c`" width=`"$w`" />" }
    $layout += '</row></grid>'
    return @{ Fetch = $fetch; Layout = $layout }
}

# ================================================================================================================
# Sitemap
# ================================================================================================================
function New-AreaXml([hashtable]$A, [hashtable]$ViewIds) {
    $client = 'Client="All,Outlook,OutlookLaptopClient,OutlookWorkstationClient,Web" AvailableOffline="true" PassParams="false" Sku="All,OnPremise,Live,SPLA"'
    $sub = ''
    $n = 0
    foreach ($i in $A.Items) {
        $n++
        $viewId = '{' + $ViewIds[$i.View].ToUpper() + '}'
        $url = "/main.aspx?pagetype=entitylist&amp;etn=$($i.Table)&amp;viewid=$viewId&amp;viewtype=1039"
        $sub += "<SubArea Id=`"$($A.Id)_$n`" Icon=`"/_imgs/imagestrips/transparent_spacer.gif`" Url=`"$url`" $client><Titles><Title LCID=`"1033`" Title=`"$(Esc $i.Title)`" /></Titles><Privilege Entity=`"$($i.Table)`" Privilege=`"Read`" /></SubArea>"
    }
    return "<Area Id=`"$($A.Id)`" ResourceId=`"SitemapDesigner.NewArea`" ShowGroups=`"true`" IntroducedVersion=`"7.0.0.0`"><Titles><Title LCID=`"1033`" Title=`"$(Esc $A.Title)`" /></Titles>" +
    "<Group Id=`"group_$($A.Id)`" ResourceId=`"SitemapDesigner.NewGroup`" DescriptionResourceId=`"SitemapDesigner.NewGroup`" IntroducedVersion=`"7.0.0.0`" IsProfile=`"false`" ToolTipResourseId=`"SitemapDesigner.Unknown`"><Titles><Title LCID=`"1033`" Title=`"$(Esc $A.Group)`" /></Titles>$sub</Group></Area>"
}

function Get-MergedSiteMap([string]$CurrentXml, [hashtable]$ViewIds) {
    $doc = New-Object System.Xml.XmlDocument
    $doc.PreserveWhitespace = $true
    $doc.LoadXml($CurrentXml)
    $root = $doc.DocumentElement
    $mine = @($Areas | ForEach-Object { $_.Id })
    foreach ($old in @($root.SelectNodes('Area') | Where-Object { $mine -contains $_.GetAttribute('Id') })) { [void]$root.RemoveChild($old) }
    $anchor = $root.SelectSingleNode("Area[@Id='area_mattermanagement']")
    if (-not $anchor) { throw "Site map has no Area area_mattermanagement; refusing to guess where the IP areas go." }
    $after = $anchor
    foreach ($a in $Areas) {
        $frag = $doc.CreateDocumentFragment()
        $frag.InnerXml = New-AreaXml -A $a -ViewIds $ViewIds
        $node = $frag.FirstChild
        [void]$root.InsertAfter($node, $after)
        $after = $node
    }
    return $doc.OuterXml
}

# ================================================================================================================
# Run
# ================================================================================================================
Write-Host "Task 040 IP user interface  |  environment $EnvironmentUrl  |  mode: $(if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY' } else { 'DRY RUN' })" -ForegroundColor White

Write-Step 'Preconditions'
$ColMaps = @{}
foreach ($t in @($Right, $Family, 'sprk_iprightlink', 'sprk_ipinventorlink', 'sprk_ipownership')) {
    try { $ColMaps[$t] = Get-ColumnMap $t; Write-Ok "$t : $($ColMaps[$t].Count) columns" }
    catch { Add-Problem "table $t not readable: $($_.Exception.Message)" }
}
if ($script:Problems.Count -gt 0) { throw 'A required table is missing; run the schema scripts first.' }
$ObjectCodes = @{}
foreach ($t in $ColMaps.Keys) { $ObjectCodes[$t] = (Invoke-Dv -Path "EntityDefinitions(LogicalName='$t')?`$select=ObjectTypeCode").ObjectTypeCode }
$filingTypeRows = (Invoke-Dv -Path 'sprk_ipfilingtype_refs?$select=sprk_code&$top=1').value
if (@($filingTypeRows).Count -eq 0) { Add-Problem 'sprk_ipfilingtype_ref has no rows: the form script has no sections to read (task 016 seed)' } else { Write-Ok 'filing types are seeded' }
$solution = (Invoke-Dv -Path "solutions?`$select=solutionid,uniquename&`$filter=uniquename eq '$SolutionUniqueName'").value | Select-Object -First 1
if (-not $solution) { throw "Solution $SolutionUniqueName not found." }
$membership = Get-DvSolutionMembership -Api $Api -Headers $ctx.Headers -SolutionId ([guid]$solution.solutionid)
$app = (Invoke-Dv -Path "appmodules?`$select=appmoduleid,name&`$filter=uniquename eq '$AppUniqueName'").value | Select-Object -First 1
if (-not $app) { throw "App $AppUniqueName not found." }
$siteMap = (Invoke-Dv -Path "sitemaps?`$select=sitemapid,sitemapxml&`$filter=sitemapnameunique eq '$AppUniqueName'").value | Select-Object -First 1
if (-not $siteMap) { throw "Site map $AppUniqueName not found." }

$ViewIds = @{}
foreach ($v in $Views) { $ViewIds[$v.Key] = Get-ViewId $v.Key }

# ---- 1. web resource -------------------------------------------------------------------------------------------
Write-Step "1. Web resource $WebResourceName"
$wantContent = [Convert]::ToBase64String([IO.File]::ReadAllBytes($ScriptFile))
$wr = (Invoke-Dv -Path "webresourceset?`$select=webresourceid,content,webresourcetype&`$filter=name eq '$WebResourceName'").value | Select-Object -First 1
$wrId = $null
if ($wr) { $wrId = $wr.webresourceid }
if ($wr -and $wr.content -eq $wantContent) { Write-Ok "web resource up to date ($wrId)" }
elseif ($Apply) {
    if ($wr) { Invoke-Dv -Method PATCH -Path "webresourceset($wrId)" -Body @{ content = $wantContent } | Out-Null; Write-Did "web resource $WebResourceName updated ($wrId)" }
    else {
        $created = Invoke-Dv -Method POST -Path 'webresourceset' -Body @{ name = $WebResourceName; displayname = $WebResourceName; webresourcetype = 3; content = $wantContent; description = 'IP Right and IP Family form library (spaarke-ip-module-r1 task 040)' } `
            -Extra @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName; Prefer = 'return=representation' }
        $wrId = $created.webresourceid
        Write-Did "web resource $WebResourceName created ($wrId)"
    }
}
elseif ($Verify) { Add-Problem "web resource $WebResourceName $(if ($wr) { 'differs from the repository copy' } else { 'is missing' })" }
else { Write-Would "web resource $WebResourceName $(if ($wr) { 'update' } else { 'create' })" }
if ($wrId -and -not $Verify) {
    $inSol = Test-DvInSolution -Membership $membership -ComponentId $wrId
    if (-not $inSol -and $Apply) { Invoke-Dv -Method POST -Path 'AddSolutionComponent' -Body @{ ComponentId = $wrId; ComponentType = 61; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null; Write-Did "web resource added to $SolutionUniqueName" }
}

# ---- 2. views --------------------------------------------------------------------------------------------------
Write-Step '2. Views'
foreach ($v in $Views) {
    $id = $ViewIds[$v.Key]
    $xml = New-ViewXml -V $v -ObjectCodes $ObjectCodes -ColMaps $ColMaps
    $live = (Invoke-Dv -Path "savedqueries?`$select=savedqueryid,name,description,fetchxml,layoutxml,statecode&`$filter=savedqueryid eq $id").value | Select-Object -First 1
    # Dataverse stamps savedqueryid onto the <fetch> element on save; compare without it.
    $liveFetch = if ($live) { [regex]::Replace($live.fetchxml, ' savedqueryid="[0-9a-fA-F-]+"', '') } else { '' }
    $same = $live -and $live.name -eq $v.Name -and $liveFetch -eq $xml.Fetch -and $live.layoutxml -eq $xml.Layout -and $live.description -eq $v.Desc
    if ($same) { Write-Ok "view '$($v.Name)' on $($v.Table)"; continue }
    if ($Verify) { Add-Problem "view '$($v.Name)' on $($v.Table) $(if ($live) { 'differs' } else { 'is missing' })"; continue }
    if (-not $Apply) { Write-Would "view '$($v.Name)' on $($v.Table): $(if ($live) { 'update' } else { 'create' })"; continue }
    $body = @{ name = $v.Name; description = $v.Desc; fetchxml = $xml.Fetch; layoutxml = $xml.Layout }
    if ($live) { Invoke-Dv -Method PATCH -Path "savedqueries($id)" -Body $body | Out-Null; Write-Did "view '$($v.Name)' on $($v.Table) updated ($id)" }
    else {
        $body.savedqueryid = $id; $body.returnedtypecode = $v.Table; $body.querytype = 0; $body.isdefault = $false; $body.isquickfindquery = $false
        Invoke-Dv -Method POST -Path 'savedqueries' -Body $body -Extra @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } | Out-Null
        Write-Did "view '$($v.Name)' on $($v.Table) created ($id)"
    }
}
# Execute every view once: proves the FetchXML runs (a bad column or filter fails here, not in a user's grid).
foreach ($v in @($Views)) {
    $set = (Invoke-Dv -Path "EntityDefinitions(LogicalName='$($v.Table)')?`$select=EntitySetName").EntitySetName
    $live = (Invoke-Dv -Path "savedqueries?`$select=savedqueryid&`$filter=savedqueryid eq $($ViewIds[$v.Key])").value
    if (-not $live) { continue }
    try { Invoke-Dv -Path "${set}?savedQuery=$($ViewIds[$v.Key])" | Out-Null; Write-Ok "view '$($v.Name)' executes" }
    catch { Add-Problem "view '$($v.Name)' does not execute: $($_.Exception.Message)" }
}

# ---- 3. forms --------------------------------------------------------------------------------------------------
Write-Step '3. Forms'
if (-not $BackupPath) { $BackupPath = Join-Path $env:TEMP "ip040-backup-$(Get-Date -Format 'yyyyMMdd-HHmmss')" }
$formSpecs = @(
    @{ Table = $Right; Name = 'IP Right'; Key = 'form/right'; Sections = $RightSections; Header = $RightHeader; ReadOnly = $RightReadOnly; OnLoad = 'Spaarke.IpRight.onLoad'; Desc = 'IP right: sections follow the filing type; BFF-managed fields are read-only (spaarke-ip-module-r1 task 040).' }
    @{ Table = $Family; Name = 'IP Family'; Key = 'form/family'; Sections = $FamilySections; Header = $FamilyHeader; ReadOnly = $FamilyReadOnly; OnLoad = 'Spaarke.IpRight.onLoadFamily'; Desc = 'IP family: members, parties and the standing renewal instruction; BFF-managed fields are read-only (spaarke-ip-module-r1 task 040).' }
)
$writtenForms = @()
foreach ($f in $formSpecs) {
    $forms = @((Invoke-Dv -Path "systemforms?`$select=formid,name,formxml,description&`$filter=objecttypecode eq '$($f.Table)' and type eq 2").value)
    if ($forms.Count -ne 1) { Add-Problem "$($f.Table): expected exactly one main form, found $($forms.Count); refusing to guess which to rewrite"; continue }
    $form = $forms[0]
    $writtenForms += $form.formid
    if ($form.name -notin @('Information', $f.Name)) { Add-Problem "$($f.Table): the main form is named '$($form.name)', not 'Information' or '$($f.Name)'; refusing to overwrite someone's form"; continue }
    $built = New-FormXml -FormKey $f.Key -Sections $f.Sections -Header $f.Header -Cols $ColMaps[$f.Table] -ReadOnly $f.ReadOnly -OnLoadFunction $f.OnLoad
    foreach ($c in $built.Left) { Add-Pending "$($f.Table).$c is not in the environment yet; the form leaves it out (re-run -Apply after the task that adds it)" }
    if ($f.Table -eq $Right) {
        foreach ($c in $RightMustBeLocked) { if ($built.OnForm -notcontains $c) { Add-Problem "right form is missing the required read-only column $c" } }
    }
    if ($form.formxml -eq $built.Xml -and $form.name -eq $f.Name) { Write-Ok "$($f.Name) form up to date ($($form.formid))"; continue }
    if ($Verify) { Add-Problem "$($f.Name) form differs from the specification"; continue }
    if (-not $Apply) { Write-Would "$($f.Name) form: rewrite ($($form.formid), $($built.OnForm.Count) fields, $(($f.Sections | Measure-Object).Count) sections)"; continue }
    New-Item -ItemType Directory -Force -Path $BackupPath | Out-Null
    $backup = Join-Path $BackupPath "$($f.Table)-main-form-$($form.formid).xml"
    if (-not (Test-Path $backup)) { [IO.File]::WriteAllText($backup, $form.formxml); Write-Host "  saved the previous form to $backup" }
    Invoke-Dv -Method PATCH -Path "systemforms($($form.formid))" -Body @{ name = $f.Name; description = $f.Desc; formxml = $built.Xml } | Out-Null
    Write-Did "$($f.Name) form rewritten ($($form.formid))"
    $tableId = (Invoke-Dv -Path "EntityDefinitions(LogicalName='$($f.Table)')?`$select=MetadataId").MetadataId
    $inSol = Test-DvInSolution -Membership $membership -ComponentId $form.formid -TableMetadataId $tableId
    if (-not $inSol) { Invoke-Dv -Method POST -Path 'AddSolutionComponent' -Body @{ ComponentId = $form.formid; ComponentType = 60; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null; Write-Did "$($f.Name) form added to $SolutionUniqueName" }
}

# ---- 4. site map -----------------------------------------------------------------------------------------------
Write-Step '4. Site map (areas)'
$currentXml = $siteMap.sitemapxml
$merged = Get-MergedSiteMap -CurrentXml $currentXml -ViewIds $ViewIds
# Proof the existing areas are untouched: every Area that is not ours has identical XML before and after.
$beforeDoc = New-Object System.Xml.XmlDocument; $beforeDoc.PreserveWhitespace = $true; $beforeDoc.LoadXml($currentXml)
$afterDoc = New-Object System.Xml.XmlDocument; $afterDoc.PreserveWhitespace = $true; $afterDoc.LoadXml($merged)
$mineIds = @($Areas | ForEach-Object { $_.Id })
$beforeOthers = @($beforeDoc.DocumentElement.SelectNodes('Area') | Where-Object { $mineIds -notcontains $_.GetAttribute('Id') } | ForEach-Object { $_.OuterXml })
$afterOthers = @($afterDoc.DocumentElement.SelectNodes('Area') | Where-Object { $mineIds -notcontains $_.GetAttribute('Id') } | ForEach-Object { $_.OuterXml })
if (($beforeOthers -join "`n") -ne ($afterOthers -join "`n")) { throw 'Internal check failed: the merge would change an existing area. Nothing written.' }
Write-Ok "existing areas untouched ($($beforeOthers.Count) areas compared)"
if ($merged -eq $currentXml) { Write-Ok 'IP areas already in the site map' }
elseif ($Verify) { Add-Problem 'the site map does not carry the four IP areas as specified' }
elseif (-not $Apply) { Write-Would "site map: add/replace areas $($mineIds -join ', ')" }
else {
    New-Item -ItemType Directory -Force -Path $BackupPath | Out-Null
    $sb = Join-Path $BackupPath "sitemap-$($siteMap.sitemapid).xml"
    if (-not (Test-Path $sb)) { [IO.File]::WriteAllText($sb, $currentXml); Write-Host "  saved the previous site map to $sb" }
    # Re-read right before the write so a concurrent edit by someone else is merged, not overwritten.
    $fresh = (Invoke-Dv -Path "sitemaps($($siteMap.sitemapid))?`$select=sitemapxml").sitemapxml
    if ($fresh -ne $currentXml) { $merged = Get-MergedSiteMap -CurrentXml $fresh -ViewIds $ViewIds; Write-Host '  the site map changed since the first read; merged into the fresh copy' }
    Invoke-Dv -Method PATCH -Path "sitemaps($($siteMap.sitemapid))" -Body @{ sitemapxml = $merged } | Out-Null
    Write-Did "site map: areas $($mineIds -join ', ') written ($($siteMap.sitemapid))"
}

# ---- 5. app components -----------------------------------------------------------------------------------------
Write-Step '5. App module components'
$inApp = @((Invoke-Dv -Path "RetrieveAppComponents(AppModuleId=$($app.appmoduleid))").value | Where-Object { $_.componenttype -eq 1 } | ForEach-Object { "$($_.objectid)" })
$toAdd = @()
foreach ($t in $AppTables) {
    $md = (Invoke-Dv -Path "EntityDefinitions(LogicalName='$t')?`$select=MetadataId").MetadataId
    if ($inApp -contains $md) { Write-Ok "$t is in the app" } else { $toAdd += @{ Table = $t; Id = $md } }
}
if ($toAdd.Count -gt 0) {
    if ($Verify) { $toAdd | ForEach-Object { Add-Pending "$($_.Table) is not an app component of $AppUniqueName yet (manual app-designer step)" } }
    elseif (-not $Apply) { $toAdd | ForEach-Object { Write-Would "add $($_.Table) to the app" } }
    else {
        $components = @($toAdd | ForEach-Object { @{ '@odata.type' = 'Microsoft.Dynamics.CRM.entity'; entityid = $_.Id } })
        Invoke-Dv -Method POST -Path 'AddAppComponents' -Body @{ AppId = $app.appmoduleid; Components = $components } | Out-Null
        # AddAppComponents can answer 204 and add nothing on spaarkedev1 (known hazard, notes/029 7A; seen again 2026-12-10).
        # Read back before claiming it; a miss is PENDING with the manual step, never a silent success.
        $nowIn = @((Invoke-Dv -Path "RetrieveAppComponents(AppModuleId=$($app.appmoduleid))").value | Where-Object { $_.componenttype -eq 1 } | ForEach-Object { "$($_.objectid)" })
        foreach ($c in $toAdd) {
            if ($nowIn -contains $c.Id) { Write-Did "app component added: $($c.Table)" }
            else { Add-Pending "AddAppComponents accepted $($c.Table) but the app does not list it: add the table in the app designer (Matter Management > Add page > Table > Use existing), save and publish, then re-run -Verify" }
        }
    }
}

# ---- 6. publish ------------------------------------------------------------------------------------------------
Write-Step '6. Scoped publish'
if ($Apply -and $script:Changed.Count -gt 0) {
    if (-not $wrId) { $wrId = (Invoke-Dv -Path "webresourceset?`$select=webresourceid&`$filter=name eq '$WebResourceName'").value[0].webresourceid }
    # Pending collateral on the two entities that this run did not write would be published too (D-103). The views and forms this
    # run wrote are in $script:Changed; anything else pending is someone else's.
    $written = @($ViewIds.Values) + $writtenForms
    foreach ($e in $ViewTables) {
        $collateral = @(Get-EntityPublishCollateral -Context $ctx -Entity $e -ExcludeIds $written)
        if ($collateral.Count -gt 0) { throw "Publishing $e would also publish pending changes this script did not make: $($collateral -join '; '). Resolve them with their owner, then re-run." }
    }
    $xml = New-PublishParameterXml -Entities $ViewTables -WebResources @($wrId) -SiteMaps @($siteMap.sitemapid) -AppModules @($app.appmoduleid)
    Write-Host "  $xml"
    Invoke-PublishXml -Context $ctx -ParameterXml $xml
    Write-Did 'published (entities, web resource, site map, app module)'
}
elseif ($Apply) { Write-Ok 'nothing changed, nothing to publish' }
else { Write-Host '  (not in this mode)' }

# ---- 7. checks (read back what the users will see) ----------------------------------------------------------------
if ($Apply -or $Verify) {
    Write-Step '7. Read-back'
    foreach ($f in $formSpecs) {
        $forms = @((Invoke-Dv -Path "systemforms?`$select=formid,name,formxml&`$filter=objecttypecode eq '$($f.Table)' and type eq 2").value)
        if ($forms.Count -ne 1) { Add-Problem "$($f.Table): $($forms.Count) main forms"; continue }
        $x = [xml]$forms[0].formxml
        $libs = @($x.SelectNodes('//formLibraries/Library') | ForEach-Object { $_.GetAttribute('name') })
        if ($libs -notcontains $WebResourceName) { Add-Problem "$($f.Name): the form does not register $WebResourceName" } else { Write-Ok "$($f.Name): library registered" }
        $handlers = @($x.SelectNodes('//events/event[@name="onload"]/Handlers/Handler') | ForEach-Object { "$($_.GetAttribute('functionName'))|$($_.GetAttribute('enabled'))|$($_.GetAttribute('passExecutionContext'))" })
        if ($handlers -notcontains "$($f.OnLoad)|true|true") { Add-Problem "$($f.Name): OnLoad handler $($f.OnLoad) missing or disabled" } else { Write-Ok "$($f.Name): OnLoad $($f.OnLoad)" }
        $controls = @($x.SelectNodes('//control[@datafieldname]'))
        $unlocked = @($controls | Where-Object { $f.ReadOnly -contains $_.GetAttribute('datafieldname') -and $_.GetAttribute('disabled') -ne 'true' } | ForEach-Object { $_.GetAttribute('datafieldname') })
        if ($unlocked.Count -gt 0) { Add-Problem "$($f.Name): BFF-managed columns not disabled: $($unlocked -join ', ')" } else { Write-Ok "$($f.Name): every BFF-managed control is disabled ($(@($controls | Where-Object { $f.ReadOnly -contains $_.GetAttribute('datafieldname') }).Count) controls)" }
        $locked = @($controls | Where-Object { $f.ReadOnly -notcontains $_.GetAttribute('datafieldname') -and $_.GetAttribute('disabled') -eq 'true' } | ForEach-Object { $_.GetAttribute('datafieldname') })
        if ($locked.Count -gt 0) { Add-Problem "$($f.Name): controls disabled that are not BFF-managed: $($locked -join ', ')" }
        if ($f.Table -eq $Right) {
            $names = @($x.SelectNodes('//section') | ForEach-Object { $_.GetAttribute('name') })
            $secs = @($names | Where-Object { $_ -like 'sec_*' })
            Write-Ok "right form sections: $($secs -join ', ')"
            $other = @($names | Where-Object { $_ -notlike 'sec_*' })
            if ($other.Count -gt 0) { Add-Problem "right form has sections the script does not drive: $($other -join ', ')" }
        }
    }
    $smNow = (Invoke-Dv -Path "sitemaps($($siteMap.sitemapid))?`$select=sitemapxml").sitemapxml
    foreach ($a in $Areas) { if ($smNow -match "<Area Id=`"$($a.Id)`"") { Write-Ok "site map has $($a.Id)" } else { Add-Problem "site map lacks $($a.Id)" } }
    $comp = @((Invoke-Dv -Path "RetrieveAppComponents(AppModuleId=$($app.appmoduleid))").value | Where-Object { $_.componenttype -eq 1 } | ForEach-Object { "$($_.objectid)" })
    foreach ($t in $AppTables) { $md = (Invoke-Dv -Path "EntityDefinitions(LogicalName='$t')?`$select=MetadataId").MetadataId; if ($comp -notcontains $md -and -not ($script:Pending | Where-Object { $_ -like "*$t *" })) { Add-Pending "$t is not an app component of $AppUniqueName (manual app-designer step)" } }
    # Published state: the unpublished copy must equal the published copy for what this script owns.
    $planNow = [pscustomobject]@{ WebResources = @($wrId); AppModules = @($app.appmoduleid); SiteMaps = @($siteMap.sitemapid); Entities = $ViewTables; AppSettings = @(); Dashboards = @() }
    if (-not $wrId) { $planNow.WebResources = @((Invoke-Dv -Path "webresourceset?`$select=webresourceid&`$filter=name eq '$WebResourceName'").value | ForEach-Object { $_.webresourceid }) }
    $pending = @(Test-PublishedReadBack -Context $ctx -Plan $planNow)
    if ($pending.Count -gt 0) { Add-Problem "still unpublished: $($pending -join '; ')" } else { Write-Ok 'published copies equal the saved copies (web resource, site map, app module, both entities)' }
}

# ---- summary ---------------------------------------------------------------------------------------------------
Write-Host ''
if ($script:Pending.Count -gt 0) { Write-Host "PENDING ($($script:Pending.Count)):" -ForegroundColor DarkYellow; $script:Pending | ForEach-Object { Write-Host "  - $_" } }
if ($script:Problems.Count -gt 0) {
    Write-Host "RESULT: FAIL ($($script:Problems.Count) problem(s))" -ForegroundColor Red
    exit 1
}
if ($Apply) { Write-Host "RESULT: APPLIED ($($script:Changed.Count) change(s)); read-back clean." -ForegroundColor Green }
elseif ($Verify) { Write-Host 'RESULT: VERIFY PASS' -ForegroundColor Green }
else { Write-Host 'RESULT: DRY RUN (nothing written). Re-run with -Apply.' -ForegroundColor Green }
exit 0
