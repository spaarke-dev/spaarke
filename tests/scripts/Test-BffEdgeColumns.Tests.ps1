# tests/scripts/Test-BffEdgeColumns.Tests.ps1
# ---------------------------------------------------------------------------
# The pre-deploy edge-column probe of scripts/Deploy-BffApi.ps1 (scripts/lib/Test-BffEdgeColumns.ps1): an edge in the build
# being deployed => its column is live on the target environment, or the deploy stops before it uploads. These tests use
# injected fakes for the token and the Dataverse metadata reader; nothing here touches a network, Azure or Dataverse.
#
#   must fire    a column missing from a table; a whole table missing; an HTTP fault; a token fault; an empty or malformed
#                column list; a Key Vault reference or no URL on the App Service; the deploy script wired AFTER packaging;
#                the deploy script run on a folder with no Sprk.Bff.Api.dll
#   must not fire  every column present (any letter case); the slot and production URLs both clean
#
# Each must-fire test was run against a probe that always passes (BFF_EDGE_PROBE_LIB pointing at a copy whose
# Test-BffEdgeColumns returns Ok and whose Resolve-BffDataverseUrls returns a fixed URL; BFF_EDGE_PROBE_DEPLOY pointing at a
# copy of the deploy script that runs the probe after packaging) and fails there. Set those to repeat that.
#
# Pester 3.4:  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/Test-BffEdgeColumns.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:DeployScript = if ($env:BFF_EDGE_PROBE_DEPLOY) { $env:BFF_EDGE_PROBE_DEPLOY } else { Join-Path $repoRoot 'scripts/Deploy-BffApi.ps1' }
$script:LibPath = if ($env:BFF_EDGE_PROBE_LIB) { $env:BFF_EDGE_PROBE_LIB } else { Join-Path $repoRoot 'scripts/lib/Test-BffEdgeColumns.ps1' }
. $script:LibPath

$script:Work = Join-Path ([System.IO.Path]::GetTempPath()) ("edge-probe-tests-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $script:Work | Out-Null

$script:Url = 'https://example-org.crm.dynamics.com'

function New-Columns {
    # 'table.column' strings => the objects the tool's JSON gives (.table / .column).
    param([string[]]$Pairs)
    @($Pairs | ForEach-Object { $t, $c = $_ -split '\.', 2; [pscustomobject]@{ table = $t; column = $c } })
}

function New-MetadataFake {
    # A fake GetColumns: $Live is table => columns; a table not in it is absent (Exists = false); $Fault names a table that throws.
    param([hashtable]$Live, [string]$Fault)
    $liveCopy = $Live
    $faultCopy = $Fault
    { param($Url, $Token, $Table)
        if ($faultCopy -and $Table -eq $faultCopy) { throw "Reading the metadata of table '$Table' from $Url failed (HTTP 500)." }
        if ($liveCopy.ContainsKey($Table)) { return @{ Exists = $true; Columns = @($liveCopy[$Table]) } }
        return @{ Exists = $false; Columns = @() }
    }.GetNewClosure()
}

$script:Token = { param($Url) 'fake-token-not-a-secret' }
$script:Manifest = New-Columns @('sprk_child.sprk_regardingmatter', 'sprk_child.sprk_regardingproject', 'sprk_other.sprk_parentdoc')
$script:AllLive = @{
    sprk_child = @('sprk_childid', 'sprk_regardingmatter', 'sprk_regardingproject')
    sprk_other = @('sprk_otherid', 'sprk_parentdoc')
}

Describe 'Test-BffEdgeColumns (one environment)' {

    It 'passes when every column is live' {
        $r = Test-BffEdgeColumns -Columns $script:Manifest -DataverseUrl $script:Url -GetToken $script:Token -GetColumns (New-MetadataFake $script:AllLive)
        $r.Ok | Should Be $true
        @($r.Missing).Count | Should Be 0
    }

    It 'passes when the live names differ only in letter case' {
        $live = @{ sprk_child = @('SPRK_REGARDINGMATTER', 'Sprk_RegardingProject'); sprk_other = @('SPRK_PARENTDOC') }
        $r = Test-BffEdgeColumns -Columns $script:Manifest -DataverseUrl $script:Url -GetToken $script:Token -GetColumns (New-MetadataFake $live)
        $r.Ok | Should Be $true
    }

    It 'FAILS and names the one missing column' {
        $live = @{ sprk_child = @('sprk_regardingmatter'); sprk_other = @('sprk_parentdoc') }
        $r = Test-BffEdgeColumns -Columns $script:Manifest -DataverseUrl $script:Url -GetToken $script:Token -GetColumns (New-MetadataFake $live)
        $r.Ok | Should Be $false
        @($r.Missing).Count | Should Be 1
        $r.Missing[0] | Should Be 'sprk_child.sprk_regardingproject'
    }

    It 'FAILS and names every column of a table that does not exist' {
        $live = @{ sprk_other = @('sprk_parentdoc') }
        $r = Test-BffEdgeColumns -Columns $script:Manifest -DataverseUrl $script:Url -GetToken $script:Token -GetColumns (New-MetadataFake $live)
        $r.Ok | Should Be $false
        @($r.Missing).Count | Should Be 2
        ($r.Missing -contains 'sprk_child.sprk_regardingmatter') | Should Be $true
        ($r.Missing -contains 'sprk_child.sprk_regardingproject') | Should Be $true
        @($r.AbsentTables) -contains 'sprk_child' | Should Be $true
    }

    It 'FAILS CLOSED (throws) on a metadata HTTP fault' {
        { Test-BffEdgeColumns -Columns $script:Manifest -DataverseUrl $script:Url -GetToken $script:Token -GetColumns (New-MetadataFake $script:AllLive -Fault 'sprk_other') } | Should Throw 'HTTP 500'
    }

    It 'FAILS CLOSED (throws) when no token can be had' {
        $noToken = { param($Url) throw 'az account get-access-token returned no token.' }
        { Test-BffEdgeColumns -Columns $script:Manifest -DataverseUrl $script:Url -GetToken $noToken -GetColumns (New-MetadataFake $script:AllLive) } | Should Throw 'no token'
        $emptyToken = { param($Url) '' }
        { Test-BffEdgeColumns -Columns $script:Manifest -DataverseUrl $script:Url -GetToken $emptyToken -GetColumns (New-MetadataFake $script:AllLive) } | Should Throw 'No access token'
    }

    It 'FAILS CLOSED (throws) on an empty column list' {
        { Test-BffEdgeColumns -Columns @() -DataverseUrl $script:Url -GetToken $script:Token -GetColumns (New-MetadataFake $script:AllLive) } | Should Throw 'column list is empty'
    }
}

Describe 'Invoke-BffEdgeColumnProbe (the whole step)' {

    # A fake manifest reader. The columns are built here, not in the closure (a closure cannot see this file's functions).
    $manifestOf = { param($Pairs) $cols = New-Columns $Pairs; { param($PublishPath, $RepoRoot) $cols }.GetNewClosure() }

    It 'passes with -DataverseUrl and reads no App Service' {
        $readSettings = { throw 'must not read app settings when -DataverseUrl is given' }
        $r = Invoke-BffEdgeColumnProbe -PublishPath 'x' -RepoRoot 'y' -DataverseUrl "$script:Url/" `
            -ReadManifest (& $manifestOf @('sprk_child.sprk_regardingmatter')) -ReadAppSettings $readSettings `
            -GetToken $script:Token -GetColumns (New-MetadataFake $script:AllLive)
        $r.Ok | Should Be $true
        $r.Urls[0] | Should Be $script:Url
    }

    It 'FAILS (Ok = false) and lists table.column when a column is missing' {
        $live = @{ sprk_child = @('sprk_regardingmatter') }
        $r = Invoke-BffEdgeColumnProbe -PublishPath 'x' -RepoRoot 'y' -DataverseUrl $script:Url `
            -ReadManifest (& $manifestOf @('sprk_child.sprk_regardingmatter', 'sprk_child.sprk_gone')) `
            -GetToken $script:Token -GetColumns (New-MetadataFake $live)
        $r.Ok | Should Be $false
        $r.Missing[0] | Should Match '^sprk_child\.sprk_gone '
    }

    It 'reads Dataverse__ServiceUrl, falling back to Dataverse__EnvironmentUrl' {
        $settings = { param($Rg, $App, $Slot) @([pscustomobject]@{ name = 'Dataverse__EnvironmentUrl'; value = 'https://fallback-org.crm.dynamics.com/' }) }
        $urls = @(Resolve-BffDataverseUrls -ResourceGroupName 'rg' -AppServiceName 'app' -ReadAppSettings $settings)
        $urls[0] | Should Be 'https://fallback-org.crm.dynamics.com'
        $both = { param($Rg, $App, $Slot) @(
                [pscustomobject]@{ name = 'Dataverse__EnvironmentUrl'; value = 'https://env-org.crm.dynamics.com' },
                [pscustomobject]@{ name = 'Dataverse__ServiceUrl'; value = 'https://service-org.crm.dynamics.com' }) }
        @(Resolve-BffDataverseUrls -ResourceGroupName 'rg' -AppServiceName 'app' -ReadAppSettings $both)[0] | Should Be 'https://service-org.crm.dynamics.com'
    }

    It 'probes the slot and production URLs, and FAILS when only the second is missing a column' {
        $settings = { param($Rg, $App, $Slot)
            if ($Slot) { @([pscustomobject]@{ name = 'Dataverse__ServiceUrl'; value = 'https://slot-org.crm.dynamics.com' }) }
            else { @([pscustomobject]@{ name = 'Dataverse__ServiceUrl'; value = 'https://prod-org.crm.dynamics.com' }) } }
        $perUrl = { param($Url, $Token, $Table)
            if ($Url -like '*prod-org*') { return @{ Exists = $true; Columns = @('sprk_regardingmatter') } }
            return @{ Exists = $true; Columns = @('sprk_regardingmatter', 'sprk_regardingproject') } }
        $r = Invoke-BffEdgeColumnProbe -PublishPath 'x' -RepoRoot 'y' -ResourceGroupName 'rg' -AppServiceName 'app' -SlotNames @($null, 'staging') `
            -ReadManifest (& $manifestOf @('sprk_child.sprk_regardingmatter', 'sprk_child.sprk_regardingproject')) `
            -ReadAppSettings $settings -GetToken $script:Token -GetColumns $perUrl
        $r.Urls.Count | Should Be 2
        $r.Ok | Should Be $false
        $r.Missing[0] | Should Match 'prod-org'
    }

    It 'reads the App Service settings by NAME only (a JMESPath filter), never the full list, and prints only the host' {
        # The other app settings include secret references (uac-r2 gate): the default reader must ask az for the two URL
        # settings alone. Must-fire: a reader that lists every setting has no --query and fails here.
        $global:EdgeProbeAzArgs = $null
        function global:az { $global:EdgeProbeAzArgs = $args; $global:LASTEXITCODE = 0; '[{"name":"Dataverse__ServiceUrl","value":"https://named-org.crm.dynamics.com/api/data/v9.2"}]' }
        try {
            $out = Resolve-BffDataverseUrls -ResourceGroupName 'rg' -AppServiceName 'app' 6>&1 | Out-String
            $line = $global:EdgeProbeAzArgs -join ' '
            $line | Should Match '--query'
            $line | Should Match "\[\?name=='Dataverse__ServiceUrl' \|\| name=='Dataverse__EnvironmentUrl'\]"
            $out | Should Match 'https://named-org\.crm\.dynamics\.com'
            $out | Should Not Match 'api/data'
        }
        finally { Remove-Item function:global:az -ErrorAction SilentlyContinue; Remove-Variable EdgeProbeAzArgs -Scope Global -ErrorAction SilentlyContinue }
    }

    It 'Deploy-Release passes each environment''s registry Dataverse URL to the BFF deploy (no App Service setting read)' {
        # uac-r2 gate: a release target whose URL setting is a Key Vault reference would otherwise stop with no way around it.
        $release = Get-Content -LiteralPath (Join-Path $repoRoot 'scripts/Deploy-Release.ps1') -Raw
        $block = [regex]::Match($release, '(?s)\$bffParams\s*=\s*@\{(.*?)\n\s*\}').Groups[1].Value
        $block | Should Not BeNullOrEmpty
        $block | Should Match 'DataverseUrl\s*=\s*\$env\.DataverseUrl'
    }

    It 'FAILS CLOSED when the URL is a Key Vault reference' {
        $settings = { param($Rg, $App, $Slot) @([pscustomobject]@{ name = 'Dataverse__ServiceUrl'; value = '@Microsoft.KeyVault(SecretUri=https://kv.vault.azure.net/secrets/x)' }) }
        { Resolve-BffDataverseUrls -ResourceGroupName 'rg' -AppServiceName 'app' -ReadAppSettings $settings } | Should Throw 'Key Vault reference'
    }

    It 'FAILS CLOSED when no URL setting exists, or the URL is not https' {
        $none = { param($Rg, $App, $Slot) @([pscustomobject]@{ name = 'Other'; value = 'x' }) }
        { Resolve-BffDataverseUrls -ResourceGroupName 'rg' -AppServiceName 'app' -ReadAppSettings $none } | Should Throw 'is set on'
        { Resolve-BffDataverseUrls -DataverseUrl 'http://org.crm.dynamics.com' } | Should Throw 'https'
        { Resolve-BffDataverseUrls } | Should Throw 'No Dataverse URL'
    }

    It 'FAILS CLOSED (throws) on an HTTP fault while probing' {
        { Invoke-BffEdgeColumnProbe -PublishPath 'x' -RepoRoot 'y' -DataverseUrl $script:Url `
                -ReadManifest (& $manifestOf @('sprk_child.sprk_regardingmatter')) -GetToken $script:Token `
                -GetColumns (New-MetadataFake $script:AllLive -Fault 'sprk_child') } | Should Throw 'HTTP 500'
    }

    It 'FAILS CLOSED (throws) when the build lists no columns or a malformed name' {
        $empty = { param($PublishPath, $RepoRoot) @() }
        { Invoke-BffEdgeColumnProbe -PublishPath 'x' -RepoRoot 'y' -DataverseUrl $script:Url -ReadManifest $empty -GetToken $script:Token -GetColumns (New-MetadataFake $script:AllLive) } | Should Throw 'lists no edge columns'
        { Invoke-BffEdgeColumnProbe -PublishPath 'x' -RepoRoot 'y' -DataverseUrl $script:Url `
                -ReadManifest (& $manifestOf @("sprk_child.sprk_a')/x")) -GetToken $script:Token -GetColumns (New-MetadataFake $script:AllLive) } | Should Throw 'not a Dataverse logical name'
    }

    It 'FAILS CLOSED (throws) when the manifest tool fails' {
        $broken = { param($PublishPath, $RepoRoot) throw 'Sprk.Bff.Api.dll not found' }
        { Invoke-BffEdgeColumnProbe -PublishPath 'x' -RepoRoot 'y' -DataverseUrl $script:Url -ReadManifest $broken -GetToken $script:Token -GetColumns (New-MetadataFake $script:AllLive) } | Should Throw 'Sprk.Bff.Api.dll'
    }
}

Describe 'Deploy-BffApi.ps1 wiring' {

    $text = Get-Content -LiteralPath $script:DeployScript -Raw

    It 'runs the probe after the build and BEFORE it packages, uploads or changes any App Service setting' {
        $probe = $text.IndexOf('if (-not (Invoke-EdgeColumnProbeStep))')
        $probe | Should BeGreaterThan 0
        $probe | Should BeGreaterThan $text.IndexOf('Build successful')
        foreach ($later in 'Compress-Archive', 'az webapp config appsettings set', 'az webapp deploy') {
            $at = $text.IndexOf($later)
            $at | Should BeGreaterThan $probe
        }
    }

    It 'exits non-zero when the probe step fails and offers no skip switch' {
        $text | Should Match 'if \(-not \(Invoke-EdgeColumnProbeStep\)\) \{\s+exit 1'
        $text | Should Not Match '(?i)SkipEdge|SkipProbe'
    }

    It 'stops (exit 1) without deploying when the manifest tool cannot read the build (no Sprk.Bff.Api.dll)' {
        $empty = Join-Path $script:Work 'empty-publish'
        New-Item -ItemType Directory -Path $empty | Out-Null
        $output = & pwsh -NoProfile -NonInteractive -File $script:DeployScript -ProbeOnly -DataverseUrl 'https://example.invalid' -PublishPath $empty 2>&1 | Out-String
        $LASTEXITCODE | Should Be 1
        $output | Should Match 'EDGE COLUMN PROBE COULD NOT RUN'
        $output | Should Match 'Sprk\.Bff\.Api\.dll not found'
    }

    It 'stops (exit 1) when the -ProbeOnly publish folder does not exist' {
        $output = & pwsh -NoProfile -NonInteractive -File $script:DeployScript -ProbeOnly -DataverseUrl 'https://example.invalid' -PublishPath (Join-Path $script:Work 'nope') 2>&1 | Out-String
        $LASTEXITCODE | Should Be 1
        $output | Should Match 'Publish folder not found'
    }
}

Remove-Item -LiteralPath $script:Work -Recurse -Force -ErrorAction SilentlyContinue
