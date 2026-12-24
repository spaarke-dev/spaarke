# Find-IpColumnWriter.ps1 - what in an environment writes a column of an IP field-security target (spaarke-ip-module-r1 DEF-40).
# Dot-sourced by scripts/Set-DocumentPointerFieldSecurity.ps1 for the targets of scripts/Set-IpFieldSecurity.ps1. Pure text checks: nothing
# here reads or writes an environment.
#
# Web resources use the two detectors the other targets use, with the IP list in place of theirs:
#   Find-IpClientWrite      Find-InvoiceFamilyWrite (Find-ClientInvoiceFamilyWrite.ps1): table-scoped, a payload it cannot read counts;
#   Find-IpFormScriptWrite  Find-PointerWrite (Find-ClientPointerWrite.ps1): by column name, so only for a library that a form of the
#                           target's tables loads. The form's table is not named in the script, so the table-scoped check cannot see it.
# Both read their list from variables of the calling scope, which each function sets for its own call only.
# Forms, views and processes:
#   Find-IpFormColumn       the columns a form shows in an editable control;
#   Find-IpViewColumn       the columns a view shows (a view writes only where the table's grid is editable: Test-IpEditableGrid);
#   Find-IpProcessWrite     the columns a workflow, business rule, action, business process flow or cloud flow sets. A business process flow
#                           counts when it names one, because its steps are editable.
# Limits: a name built at run time, an editable subgrid set up on another table's form, and a personal view are not seen. Column security is
# the control for those.

. (Join-Path $PSScriptRoot 'Find-ClientInvoiceFamilyWrite.ps1')
. (Join-Path $PSScriptRoot 'Find-ClientPointerWrite.ps1')

function New-IpColumnList {
    # $Columns: table -> column names. $EntitySets: table -> entity set name.
    param([hashtable]$Columns, [hashtable]$EntitySets)
    $locked = @{}; $setToTable = @{}
    foreach ($t in $Columns.Keys) {
        $locked[$t] = @{ EntitySet = $EntitySets[$t]; Columns = @($Columns[$t]) }
        $setToTable["$($EntitySets[$t])".ToLowerInvariant()] = $t
    }
    $tables = ($locked.Keys | Sort-Object | ForEach-Object { [regex]::Escape($_) }) -join '|'
    $sets = ($setToTable.Keys | Sort-Object | ForEach-Object { [regex]::Escape($_) }) -join '|'
    @{
        Locked = $locked; SetToTable = $setToTable; Tables = $tables; Sets = $sets
        Prefilter = [regex]::new("(?i)(?:$tables|$sets)", 'Compiled')
        ColumnPattern = '(?:' + ((@($Columns.Values | ForEach-Object { $_ }) | Select-Object -Unique | Sort-Object | ForEach-Object { [regex]::Escape($_) }) -join '|') + ')'
    }
}

function Find-IpClientWrite {
    param([string]$Text, [hashtable]$List, [hashtable]$NavigationNames = @{})
    $InvoiceFamilyLockedColumns = $List.Locked
    $InvoiceFamilyTableAlternation = $List.Tables
    $InvoiceFamilySetToTable = $List.SetToTable
    $InvoiceFamilySetAlternation = $List.Sets
    $InvoiceFamilyPrefilter = $List.Prefilter
    foreach ($write in (Find-InvoiceFamilyWrite -Text $Text -NavigationNames $NavigationNames)) { $write }   # it answers one list object
}

function Find-IpFormScriptWrite {
    param([string]$Text, [hashtable]$List)
    $PointerWriteColumn = $List.ColumnPattern
    Find-PointerWrite $Text
}

function Find-IpFormColumn {
    param([string]$FormXml, [string[]]$Columns)
    if (-not $FormXml) { return @() }
    @(([xml]$FormXml).SelectNodes('//control[@datafieldname]') |
        Where-Object { $_.GetAttribute('disabled') -ne 'true' -and $_.GetAttribute('datafieldname') -in $Columns } |
        ForEach-Object { $_.GetAttribute('datafieldname').ToLowerInvariant() } | Sort-Object -Unique)
}

function Get-IpFormLibrary {
    param([string]$FormXml)
    if (-not $FormXml) { return @() }
    @(([xml]$FormXml).SelectNodes('//Library[@name]') | ForEach-Object { $_.GetAttribute('name') } | Sort-Object -Unique)
}

function Find-IpViewColumn {
    param([string]$LayoutXml, [string[]]$Columns)
    if (-not $LayoutXml) { return @() }
    @(([xml]$LayoutXml).SelectNodes('//cell[@name]') | ForEach-Object { $_.GetAttribute('name').ToLowerInvariant() } | Where-Object { $_ -in $Columns } | Sort-Object -Unique)
}

function Test-IpEditableGrid {
    param([string]$ControlDescriptionXml)
    $ControlDescriptionXml -match '(?i)<EnableEditing[^>]*>\s*yes\s*</EnableEditing>|name="MscrmControls\.Grid\.GridControl"'
}

function Find-IpProcessWrite {
    # Each 'table.column' of $List the definition sets. $Category: 0 workflow, 2 business rule, 3 action, 4 business process flow, 5 cloud flow.
    param([int]$Category, [string]$PrimaryEntity, [string]$Xaml, [string]$ClientData, [hashtable]$List)
    $text = "$Xaml`n$ClientData"
    if (-not $List.Prefilter.IsMatch($text) -and -not $List.Locked.ContainsKey("$PrimaryEntity")) { return @() }
    $found = foreach ($table in $List.Locked.Keys) {
        $named = "(?i)(?<![A-Za-z0-9_])(?:$([regex]::Escape($table))|$([regex]::Escape($List.Locked[$table].EntitySet)))(?![A-Za-z0-9_])"
        $isPrimary = $PrimaryEntity -eq $table
        if (-not $isPrimary -and $text -notmatch $named) { continue }
        foreach ($column in $List.Locked[$table].Columns) {
            $c = [regex]::Escape($column)
            $sets = switch ($Category) {
                5 { $text -match "(?i)[""/]$c(?:@odata\.bind)?\\*""\s*:" }                                     # a key of the row a flow action sends
                4 { $text -match "(?i)(?<![A-Za-z0-9_])$c(?![A-Za-z0-9_])" }
                default {
                    @([regex]::Matches($text, "(?i)<[\w:]*Set(?:EntityProperty|AttributeValue|DefaultValue)\b[^>]*""$c""[^>]*>") | Where-Object {
                            $entity = [regex]::Match($_.Value, '(?i)\bEntityName="([^"]*)"')
                            if ($entity.Success) { $entity.Groups[1].Value -eq $table } else { $isPrimary }
                        }).Count -gt 0
                }
            }
            if ($sets) { "$table.$column" }
        }
    }
    @($found | Sort-Object -Unique)
}
