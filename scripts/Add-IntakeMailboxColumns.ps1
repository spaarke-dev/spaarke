<#
.SYNOPSIS
    Adds the two intake mailbox columns to sprk_communicationaccount (spaarke-intake-pipeline-r1, task 040, FR-17).

.DESCRIPTION
    Adds, to the EXISTING sprk_communicationaccount entity (no new entity):

      sprk_isintakemailbox           boolean, default No. Yes: every new email to this mailbox becomes an intake request.
      sprk_intakedefaultrequesttype  local choice. The request type such an email gets. Its options are COPIED from
                                     sprk_servicerequest.sprk_requesttype on the same environment, so the values are equal.

    ORDER: run this BEFORE the email door is switched on (IntakePipeline__Doors__Email=true). The BFF reads the two columns
    only while the door is on; with the door on and a column missing, mail to monitored mailboxes is filed but its job fails
    and is dead-lettered.

    Idempotent: an existing column is left as it is. A re-run on a complete environment writes nothing and publishes nothing.
    An option of the request type that an existing sprk_intakedefaultrequesttype lacks (or the reverse) is reported and the
    script exits 1; it never changes the options of an existing column.

    Uses the Dataverse Metadata Web API and the Azure CLI sign-in (az login).

.PARAMETER EnvironmentUrl
    The Dataverse environment URL. Required: there is no default, so the target is always named.

.PARAMETER WhatIf
    Reports what is missing and writes nothing.

.EXAMPLE
    .\Add-IntakeMailboxColumns.ps1 -EnvironmentUrl "https://spaarkedev1.crm.dynamics.com" -WhatIf

.NOTES
    Running it on any environment needs the owner's OK (project CLAUDE.md section 5).
#>

[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^https://[^/]+$')]
    [string]$EnvironmentUrl
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Entity = 'sprk_communicationaccount'
$IntakeColumn = 'sprk_isintakemailbox'
$TypeColumn = 'sprk_intakedefaultrequesttype'
$SourceEntity = 'sprk_servicerequest'
$SourceColumn = 'sprk_requesttype'

function Get-DataverseToken {
    $token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv
    if ($LASTEXITCODE -ne 0 -or -not $token) { throw "No Azure CLI token for $EnvironmentUrl. Run 'az login'." }
    return $token.Trim()
}

function Invoke-DataverseApi {
    param([string]$Endpoint, [string]$Method = 'GET', [object]$Body)

    $request = @{
        Uri     = "$EnvironmentUrl/api/data/v9.2/$Endpoint"
        Method  = $Method
        Headers = @{
            Authorization      = "Bearer $script:Token"
            'OData-MaxVersion' = '4.0'
            'OData-Version'    = '4.0'
            Accept             = 'application/json'
        }
    }
    if ($Body) {
        $request.ContentType = 'application/json; charset=utf-8'
        $request.Body = $Body | ConvertTo-Json -Depth 20
    }

    return Invoke-RestMethod @request
}

# Null when the column does not exist. Only a 404 means missing: any other failure stops the script.
function Get-Column {
    param([string]$Table, [string]$Column, [string]$Cast = '', [string]$Query = '')

    try {
        return Invoke-DataverseApi "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')$Cast$Query"
    }
    catch {
        $response = $_.Exception.PSObject.Properties['Response']
        if ($response -and $response.Value -and [int]$response.Value.StatusCode -eq 404) { return $null }
        throw
    }
}

function New-Label {
    param([string]$Text)

    return @{
        '@odata.type'   = 'Microsoft.Dynamics.CRM.Label'
        LocalizedLabels = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.LocalizedLabel'; Label = $Text; LanguageCode = 1033 })
    }
}

function Get-ChoiceOptions {
    param([string]$Table, [string]$Column)

    $found = Get-Column $Table $Column '/Microsoft.Dynamics.CRM.PicklistAttributeMetadata' '?$select=LogicalName&$expand=OptionSet($select=Options)'
    if (-not $found) { return $null }
    return @($found.OptionSet.Options | Sort-Object Value | ForEach-Object {
            [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label }
        })
}

Write-Host "Environment: $EnvironmentUrl"
$script:Token = Get-DataverseToken

$sourceOptions = Get-ChoiceOptions $SourceEntity $SourceColumn
if (-not $sourceOptions) { throw "$SourceEntity.$SourceColumn was not found or has no options; nothing was written." }

$added = 0

if (Get-Column $Entity $IntakeColumn '' '?$select=LogicalName') {
    Write-Host "  $IntakeColumn exists"
}
elseif ($PSCmdlet.ShouldProcess("$Entity.$IntakeColumn", 'Add boolean column')) {
    Invoke-DataverseApi "EntityDefinitions(LogicalName='$Entity')/Attributes" 'POST' @{
        '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanAttributeMetadata'
        SchemaName    = 'sprk_IsIntakeMailbox'
        RequiredLevel = @{ Value = 'None' }
        DefaultValue  = $false
        DisplayName   = New-Label 'Is Intake Mailbox'
        Description   = New-Label 'Yes: every new email to this mailbox becomes an intake request with a run. Read only while the email door is on.'
        OptionSet     = @{
            '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanOptionSetMetadata'
            TrueOption    = @{ Value = 1; Label = New-Label 'Yes' }
            FalseOption   = @{ Value = 0; Label = New-Label 'No' }
        }
    } | Out-Null
    $added++
    Write-Host "  $IntakeColumn added"
}

$typeOptions = Get-ChoiceOptions $Entity $TypeColumn
if ($typeOptions) {
    $difference = Compare-Object @($sourceOptions.Value) @($typeOptions.Value)
    if ($difference) {
        Write-Host "  $TypeColumn exists, but its options differ from $SourceEntity.${SourceColumn}: $(($difference.InputObject | Sort-Object) -join ', ')"
        exit 1
    }
    Write-Host "  $TypeColumn exists"
}
elseif ($PSCmdlet.ShouldProcess("$Entity.$TypeColumn", 'Add choice column')) {
    Invoke-DataverseApi "EntityDefinitions(LogicalName='$Entity')/Attributes" 'POST' @{
        '@odata.type' = 'Microsoft.Dynamics.CRM.PicklistAttributeMetadata'
        SchemaName    = 'sprk_IntakeDefaultRequestType'
        RequiredLevel = @{ Value = 'None' }
        DisplayName   = New-Label 'Intake Default Request Type'
        Description   = New-Label 'The request type an email to this intake mailbox gets. Same values as the request type of a service request. Empty: the run classifies the documents.'
        OptionSet     = @{
            '@odata.type' = 'Microsoft.Dynamics.CRM.OptionSetMetadata'
            IsGlobal      = $false
            OptionSetType = 'Picklist'
            Options       = @($sourceOptions | ForEach-Object { @{ Value = $_.Value; Label = New-Label $_.Label } })
        }
    } | Out-Null
    $added++
    Write-Host "  $TypeColumn added ($($sourceOptions.Count) options)"
}

if ($added -gt 0) {
    Invoke-DataverseApi 'PublishXml' 'POST' @{
        ParameterXml = "<importexportxml><entities><entity>$Entity</entity></entities></importexportxml>"
    } | Out-Null
    Write-Host "  Published $Entity"
}

Write-Host "Done: $added column(s) added."
