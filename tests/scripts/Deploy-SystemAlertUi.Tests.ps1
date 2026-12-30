#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
# scripts/Deploy-SystemAlertUi.ps1 stops when a view or the form it would rewrite has an unpublished change (admin-monitoring-list-r1).
# The script runs in dry-run mode against a test double of az and Invoke-RestMethod: no network, no token.

Describe 'Deploy-SystemAlertUi: unpublished changes on the table' {
    BeforeAll {
        $script:Target = Join-Path $PSScriptRoot '../../scripts/Deploy-SystemAlertUi.ps1'
        $script:TableId = '11111111-1111-1111-1111-111111111111'
        $script:ViewId = '22222222-2222-2222-2222-222222222222'
        $script:FormId = '33333333-3333-3333-3333-333333333333'

        # Dataverse as it is right after the table was created: its generated view and form, which the script rewrites.
        function Invoke-DryRun([hashtable]$Saved = @{}, [hashtable]$Mode = @{}) {
            $global:AlertUiFake = @{ TableId = $TableId; ViewId = $ViewId; FormId = $FormId; Saved = $Saved; Writes = 0 }
            function global:az { 'test-token' }
            function global:Invoke-RestMethod {
                param($Method, $Uri, $Headers, $Body, $ContentType, $TimeoutSec)
                $f = $global:AlertUiFake
                if ("$Method" -ne 'Get') { $f.Writes++; return }
                if ($Uri -match 'StringAttributeMetadata') { return [pscustomobject]@{ FormatName = [pscustomobject]@{ Value = $(if ($f.Saved.TextLink) { 'Text' } else { 'Url' }) } } }
                $unpublished = $Uri -match 'RetrieveUnpublished'
                $columns = 'sprk_name', 'sprk_severity', 'sprk_area', 'sprk_whattodo', 'sprk_link', 'sprk_alertstatus', 'sprk_handledby', 'sprk_note', 'sprk_firstseen',
                    'sprk_lastseen', 'sprk_timesseen', 'sprk_affected', 'sprk_reasoncode', 'sprk_correlationid', 'sprk_key'
                $rows = switch -Regex ($Uri) {
                    '/Attributes\?' { $columns | ForEach-Object { [pscustomobject]@{ LogicalName = $_ } }; break }
                    '/EntityDefinitions\?' { [pscustomobject]@{ LogicalName = 'sprk_systemalert'; MetadataId = $f.TableId; ObjectTypeCode = 10999 }; break }
                    '/solutions\?' { [pscustomobject]@{ solutionid = [guid]::NewGuid() }; break }
                    '/appmodules\?' { [pscustomobject]@{ appmoduleid = [guid]::NewGuid(); name = 'App' }; break }
                    '/RetrieveAppComponents' { [pscustomobject]@{ componenttype = 1; objectid = $f.TableId }; break }
                    '/sitemaps' { [pscustomobject]@{ sitemapid = [guid]::NewGuid(); sitemapxml = '<SiteMap><Area Id="a"><Group Id="group_admin"><SubArea Id="x" Entity="account" /></Group></Area></SiteMap>' }; break }
                    '/savedqueries' {
                        [pscustomobject]@{
                            savedqueryid = $f.ViewId; name = 'Active System Alerts'; isdefault = $true; statecode = 0; layoutxml = '<grid><row /></grid>'
                            fetchxml = '<fetch><entity name="sprk_systemalert" /></fetch>'; modifiedon = $(if ($unpublished -and $f.Saved.View) { '2026-01-02' } else { '2026-01-01' })
                        }
                        if ($f.Saved.OtherHeldView) {
                            [pscustomobject]@{ savedqueryid = [guid]::NewGuid(); name = 'Held e-mails'; isdefault = $false; statecode = 0; layoutxml = '<grid><row /></grid>'; fetchxml = '<fetch><entity name="sprk_systemalert" /></fetch>'; modifiedon = '2026-01-01' }
                        }
                        break
                    }
                    '/systemforms' { [pscustomobject]@{ formid = $f.FormId; name = 'Information'; formxml = $(if ($unpublished -and $f.Saved.Form) { '<form><tabs><tab /></tabs></form>' } else { '<form><tabs /></form>' }) }; break }
                    '/savedqueryvisualizations' { break }
                    default { throw "the test double has no answer for $Uri" }
                }
                return [pscustomobject]@{ value = @($rows) }
            }
            try { $output = & $Target -EnvironmentUrl 'https://example.test' @Mode *>&1 | Out-String; return @{ Exit = $LASTEXITCODE; Output = $output } }
            finally { Remove-Item function:global:az, function:global:Invoke-RestMethod }
        }
    }
    AfterAll { Remove-Variable AlertUiFake -Scope Global -ErrorAction SilentlyContinue }

    It 'plans the rewrite when nothing is pending' {
        $run = Invoke-DryRun
        $run.Output | Should -Match "view 'Active system alerts': update"
        $run.Output | Should -Match 'DRY RUN \(nothing written\)'
        $run.Exit | Should -Be 0
    }

    It 'plans the view of held e-mails, and leaves those rows out of the default view' {
        $run = Invoke-DryRun
        $run.Output | Should -Match "view 'Held e-mails': create"
        $run.Output | Should -Match "'Active system alerts': update .*'Key not-like communications:held-email:%'"
        $global:AlertUiFake.Writes | Should -Be 0
    }

    # The alert's link opens the view by its id, and the views filter by the key: both also stand in the BFF.
    It 'uses the view id and the key of the BFF' {
        $codes = Get-Content (Join-Path $PSScriptRoot '../../src/server/api/Sprk.Bff.Api/Services/SystemAlerts/SystemAlertCodes.cs') -Raw
        $codes -match 'HeldEmailsViewId = "([0-9a-f-]{36})"' | Should -BeTrue
        $inCode = $Matches[1]
        $codes | Should -Match 'SystemAlertArea\.Communications,\s+kind: "held-email"'
        $source = Get-Content $Target -Raw
        $source | Should -Match "\`$HeldEmailKeys = 'communications:held-email:%'"
        $source | Should -Match "Key = 'held-emails'; Name = 'Held e-mails'.*FixedId = \`$true"
        [regex]::Match($source, '(?s)function New-StableGuid.*?\n\}').Value | Invoke-Expression
        New-StableGuid 'view/held-emails' | Should -Be $inCode
    }

    It 'needs the link column to have the format URL' {
        $dry = Invoke-DryRun @{ TextLink = $true }
        $dry.Output | Should -Match "sprk_link is 'Text', expected Url"
        $dry.Exit | Should -Be 0
        $global:AlertUiFake.Writes | Should -Be 0
        $verify = Invoke-DryRun @{ TextLink = $true } @{ Verify = $true }
        $verify.Output | Should -Match "FAIL .*sprk_link is 'Text', expected Url"
        $verify.Exit | Should -Be 1
        (Invoke-DryRun).Output | Should -Not -Match 'expected Url'
    }

    It 'stops when another view has the name of the view the link opens' {
        $run = Invoke-DryRun @{ OtherHeldView = $true }
        $run.Exit | Should -Be 2
        $run.Output | Should -Match "another view of sprk_systemalert is named 'Held e-mails'"
    }

    It 'stops when the <What> it would rewrite has an unpublished change' -ForEach @(
        @{ What = 'view'; Id = '22222222-2222-2222-2222-222222222222' }
        @{ What = 'form'; Id = '33333333-3333-3333-3333-333333333333' }
    ) {
        $run = Invoke-DryRun @{ $What = $true }
        $run.Exit | Should -Be 2
        $run.Output | Should -Match "STOPPED: sprk_systemalert has unpublished changes .*$Id"
        $global:AlertUiFake.Writes | Should -Be 0
    }
}
