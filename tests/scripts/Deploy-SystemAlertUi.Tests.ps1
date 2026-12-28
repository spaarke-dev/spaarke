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
        function Invoke-DryRun([hashtable]$Saved = @{}) {
            $global:AlertUiFake = @{ TableId = $TableId; ViewId = $ViewId; FormId = $FormId; Saved = $Saved; Writes = 0 }
            function global:az { 'test-token' }
            function global:Invoke-RestMethod {
                param($Method, $Uri, $Headers, $Body, $ContentType, $TimeoutSec)
                $f = $global:AlertUiFake
                if ("$Method" -ne 'Get') { $f.Writes++; return }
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
                        break
                    }
                    '/systemforms' { [pscustomobject]@{ formid = $f.FormId; name = 'Information'; formxml = $(if ($unpublished -and $f.Saved.Form) { '<form><tabs><tab /></tabs></form>' } else { '<form><tabs /></form>' }) }; break }
                    '/savedqueryvisualizations' { break }
                    default { throw "the test double has no answer for $Uri" }
                }
                return [pscustomobject]@{ value = @($rows) }
            }
            try { $output = & $Target -EnvironmentUrl 'https://example.test' *>&1 | Out-String; return @{ Exit = $LASTEXITCODE; Output = $output } }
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
