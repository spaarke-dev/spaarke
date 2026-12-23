# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Import-RulesRelease.Tests.ps1
# Rules Engine R1 task 702 preparation: scripts/rules/Import-RulesRelease.ps1 imports a rules release through POST /api/rules/releases.
# The script is written only (the live import is task 702, with the owner's go), so it is proved here with NO network and NO Azure CLI:
# its two seams - Invoke-RulesBffRequest (the one HTTP call) and Invoke-RulesAzToken (the one az call) - are replaced, and the real
# script functions run end to end against them. Every refusal test also checks that neither seam was reached.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Import-RulesRelease.ps1'
    $script:Text = Get-Content -Raw $script:ScriptPath
    . $script:ScriptPath   # dot-sourced: the functions only

    $script:Token = 'eyJhbGciOiJub25lIn0.SECRET-PAYLOAD-VALUE-0123456789.SECRET-SIGNATURE-VALUE-0123456789'
    $script:Folder = Join-Path ([System.IO.Path]::GetTempPath()) ("rules-import-test-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $script:Folder | Out-Null

    # A tiny release whose manifest matches its bundle (the real bundle is checked in the last Describe).
    function script:New-Release([string]$Dir, [byte[]]$Bundle, $ManifestOverride = @{}) {
        New-Item -ItemType Directory -Path $Dir -Force | Out-Null
        $hash = ([System.Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($Bundle))).ToLowerInvariant()
        $m = [ordered]@{
            manifestFormat = '1.0'; releaseId = 'docketing/test/2027.Q9-test'; versionLabel = '2027.Q9-test'
            bundleHash = "sha256:$hash"; bundleBytes = $Bundle.Length
            assuranceCounts = [ordered]@{ 'authored-draft' = 1; verified = 0 }
        }
        foreach ($k in $ManifestOverride.Keys) { $m[$k] = $ManifestOverride[$k] }
        [System.IO.File]::WriteAllBytes((Join-Path $Dir 'bundle.json'), $Bundle)
        [System.IO.File]::WriteAllText((Join-Path $Dir 'manifest.json'), ($m | ConvertTo-Json -Depth 5), [System.Text.UTF8Encoding]::new($false))
    }
    $script:BundleBytes = [System.Text.Encoding]::UTF8.GetBytes('{"canonical":"bytes","rules":[1,2,3]}')
    $script:Good = Join-Path $script:Folder 'good'
    New-Release $script:Good $script:BundleBytes

    $script:Base = 'https://spaarke-bff-dev.azurewebsites.net'
    $script:AppId = '1e40baad-e065-4aea-a8d4-4b7ab273458c'

    function script:Run-Import {
        param([string]$Dir = $script:Good, [switch]$Import, [switch]$Current, [switch]$DryRun, [string]$EffectiveFrom, [string]$BaseUrl = $script:Base)
        $global:RulesTestOut = & {
            $global:RulesTestExit = Invoke-RulesReleaseImport -ReleaseFolder $Dir -BffBaseUrl $BaseUrl -EffectiveFrom $EffectiveFrom `
                -BffAppId $script:AppId -Import:$Import -Current:$Current -DryRun:$DryRun
        } *>&1 | Out-String
        return $global:RulesTestExit
    }
}

AfterAll {
    if ($script:Folder -and (Test-Path $script:Folder)) { Remove-Item -LiteralPath $script:Folder -Recurse -Force }
    Remove-Variable -Name RulesTestOut, RulesTestExit, RulesTestCalls -Scope Global -ErrorAction SilentlyContinue
}

Describe 'verification before anything is sent' {
    BeforeEach {
        $global:RulesTestCalls = [System.Collections.Generic.List[object]]::new()
        Mock Invoke-RulesAzToken { [pscustomobject]@{ ExitCode = 0; Token = $script:Token; Error = '' } }
        Mock Invoke-RulesBffRequest { $global:RulesTestCalls.Add(@{ Method = $Method; Uri = $Uri; Parts = $Parts }); [pscustomobject]@{ Status = 200; Body = '{}' } }
    }

    It 'accepts a bundle that matches its manifest' {
        $check = Test-RulesReleaseFiles -BundleBytes $script:BundleBytes -ManifestBytes ([System.IO.File]::ReadAllBytes((Join-Path $script:Good 'manifest.json')))
        $check.BundleBytes | Should -Be $script:BundleBytes.Length
        $check.BundleHash | Should -Match '^sha256:[0-9a-f]{64}$'
        $check.ReleaseId | Should -Be 'docketing/test/2027.Q9-test'
    }

    It 'refuses a hash mismatch (same size, one byte changed) and reaches neither the token nor the BFF' {
        $dir = Join-Path $script:Folder 'hash-mismatch'
        New-Release $dir $script:BundleBytes
        $changed = [byte[]]$script:BundleBytes.Clone(); $changed[5] = $changed[5] -bxor 0x01
        [System.IO.File]::WriteAllBytes((Join-Path $dir 'bundle.json'), $changed)

        $exit = Run-Import -Dir $dir -Import
        $exit | Should -Be 1
        $global:RulesTestOut | Should -Match 'hash mismatch'
        $global:RulesTestOut | Should -Match 'Nothing was sent'
        Should -Invoke Invoke-RulesAzToken -Times 0 -Exactly
        Should -Invoke Invoke-RulesBffRequest -Times 0 -Exactly
    }

    It 'refuses a size mismatch (a pretty-printed or edited file) and reaches neither the token nor the BFF' {
        $dir = Join-Path $script:Folder 'size-mismatch'
        New-Release $dir $script:BundleBytes
        $longer = [byte[]]($script:BundleBytes + [byte[]](10, 32, 32))   # a formatter's newline and indent
        [System.IO.File]::WriteAllBytes((Join-Path $dir 'bundle.json'), $longer)

        $exit = Run-Import -Dir $dir -Import
        $exit | Should -Be 1
        $global:RulesTestOut | Should -Match 'size mismatch'
        $global:RulesTestOut | Should -Match 'never reformats'
        Should -Invoke Invoke-RulesAzToken -Times 0 -Exactly
        Should -Invoke Invoke-RulesBffRequest -Times 0 -Exactly
    }

    It 'refuses a manifest whose byte count is wrong' {
        $dir = Join-Path $script:Folder 'manifest-bytes'
        New-Release $dir $script:BundleBytes @{ bundleBytes = $script:BundleBytes.Length + 1 }
        Run-Import -Dir $dir -Import | Should -Be 1
        $global:RulesTestOut | Should -Match 'size mismatch'
        Should -Invoke Invoke-RulesBffRequest -Times 0 -Exactly
    }

    It 'refuses a manifest with no usable hash, a missing file, and a bad -EffectiveFrom' {
        $dir = Join-Path $script:Folder 'no-hash'
        New-Release $dir $script:BundleBytes @{ bundleHash = 'md5:abc' }
        Run-Import -Dir $dir -Import | Should -Be 1
        $global:RulesTestOut | Should -Match 'bundleHash'

        $empty = Join-Path $script:Folder 'empty'; New-Item -ItemType Directory $empty | Out-Null
        Run-Import -Dir $empty -Import | Should -Be 1
        $global:RulesTestOut | Should -Match 'missing'

        Run-Import -Import -EffectiveFrom '2027-02-30' | Should -Be 1
        $global:RulesTestOut | Should -Match 'uuuu-MM-dd'
        Should -Invoke Invoke-RulesBffRequest -Times 0 -Exactly
    }

    It 'refuses a host that is not an App Service default host, so the token is never sent elsewhere' {
        Run-Import -Import -BaseUrl 'https://evil.example.com' | Should -Be 1
        $global:RulesTestOut | Should -Match 'not an App Service default host'
        Should -Invoke Invoke-RulesAzToken -Times 0 -Exactly
        Should -Invoke Invoke-RulesBffRequest -Times 0 -Exactly
    }

    It 'normalises the BFF base to host only (strips /api and slashes)' {
        ConvertTo-RulesBffBase 'https://Spaarke-BFF-dev.azurewebsites.net/api/' | Should -Be 'https://spaarke-bff-dev.azurewebsites.net'
        ConvertTo-RulesBffBase 'https://spaarke-bff-dev.azurewebsites.net' | Should -Be 'https://spaarke-bff-dev.azurewebsites.net'
    }
}

Describe '-WhatIf and the default mode make no call' {
    BeforeEach {
        Mock Invoke-RulesAzToken { [pscustomobject]@{ ExitCode = 0; Token = $script:Token; Error = '' } }
        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 200; Body = '{}' } }
    }

    It '-Import -DryRun verifies, prints the plan, and calls neither az nor the BFF' {
        Run-Import -Import -DryRun -EffectiveFrom '2027-01-01' | Should -Be 0
        $global:RulesTestOut | Should -Match 'WhatIf: nothing was sent and no token was requested'
        $global:RulesTestOut | Should -Match 'POST https://spaarke-bff-dev.azurewebsites.net/api/rules/releases'
        $global:RulesTestOut | Should -Match "bundle\s+$($script:BundleBytes.Length) bytes, sha256:[0-9a-f]{64}"
        $global:RulesTestOut | Should -Match 'effectiveFrom 2027-01-01'
        $global:RulesTestOut | Should -Match "api://$($script:AppId)"
        Should -Invoke Invoke-RulesAzToken -Times 0 -Exactly
        Should -Invoke Invoke-RulesBffRequest -Times 0 -Exactly
    }

    It 'no mode at all is the same dry run' {
        Run-Import | Should -Be 0
        $global:RulesTestOut | Should -Match 'Choose -Import to send it'
        Should -Invoke Invoke-RulesAzToken -Times 0 -Exactly
        Should -Invoke Invoke-RulesBffRequest -Times 0 -Exactly
    }

    It '-Current -DryRun calls nothing either' {
        Run-Import -Current -DryRun | Should -Be 0
        Should -Invoke Invoke-RulesAzToken -Times 0 -Exactly
        Should -Invoke Invoke-RulesBffRequest -Times 0 -Exactly
    }

    It 'the script passes the real -WhatIf switch through as the dry run' {
        $script:Text | Should -Match '-DryRun:\(\[bool\]\$WhatIfPreference\)'
    }
}

Describe '-Import sends the exact files' {
    BeforeEach {
        $global:RulesTestCalls = [System.Collections.Generic.List[object]]::new()
        Mock Invoke-RulesAzToken { $global:RulesTestCalls.Add(@{ Resource = $Resource }); [pscustomobject]@{ ExitCode = 0; Token = $script:Token; Error = '' } }
        Mock Invoke-RulesBffRequest {
            $global:RulesTestCalls.Add(@{ Method = $Method; Uri = $Uri; Parts = $Parts })
            [pscustomobject]@{ Status = 200; Body = '{"status":"applied","releaseId":"docketing/test/2027.Q9-test","versionLabel":"2027.Q9-test","contentHash":"sha256:abc","ruleSetId":"11111111-1111-1111-1111-111111111111","bundleFileId":"22222222-2222-2222-2222-222222222222","appliedOn":"2026-12-10T10:00:00Z","handlerFailures":0}' }
        }
    }

    It 'asks az for the BFF audience, then POSTs bundle and manifest bytes unchanged, with effectiveFrom only when given' {
        Run-Import -Import -EffectiveFrom '2027-01-01' | Should -Be 0
        $az = $global:RulesTestCalls | Where-Object { $_.Resource }
        $az.Resource | Should -Be "api://$($script:AppId)"
        $post = $global:RulesTestCalls | Where-Object { $_.Method -eq 'POST' }
        $post.Uri | Should -Be 'https://spaarke-bff-dev.azurewebsites.net/api/rules/releases'
        $post.Parts.Keys | Should -Be @('bundle', 'manifest', 'effectiveFrom')
        [System.Linq.Enumerable]::SequenceEqual([byte[]]$post.Parts['bundle'], [byte[]]$script:BundleBytes) | Should -BeTrue
        [System.Linq.Enumerable]::SequenceEqual([byte[]]$post.Parts['manifest'], [byte[]][System.IO.File]::ReadAllBytes((Join-Path $script:Good 'manifest.json'))) | Should -BeTrue
        $post.Parts['effectiveFrom'] | Should -Be '2027-01-01'
    }

    It 'sends no effectiveFrom field when none is given' {
        Run-Import -Import | Should -Be 0
        ($global:RulesTestCalls | Where-Object { $_.Method -eq 'POST' }).Parts.Keys | Should -Be @('bundle', 'manifest')
    }

    It 'prints the result fields including HandlerFailures' {
        Run-Import -Import | Should -Be 0
        foreach ($f in 'Status          : applied', 'ReleaseId       : docketing/test/2027.Q9-test', 'RuleSetId       : 11111111', 'BundleFileId    : 22222222', 'HandlerFailures : 0') {
            $global:RulesTestOut | Should -Match ([regex]::Escape($f))
        }
    }
}

Describe 'result handling' {
    BeforeEach {
        Mock Invoke-RulesAzToken { [pscustomobject]@{ ExitCode = 0; Token = $script:Token; Error = '' } }
    }

    It 'HandlerFailures other than 0 is a failure (exit 1)' {
        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 200; Body = '{"status":"applied","handlerFailures":1}' } }
        Run-Import -Import | Should -Be 1
        $global:RulesTestOut | Should -Match 'HandlerFailures is 1, not 0'
    }

    It 'prints each finding that does not refuse the release, and the result stays a success' {
        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 200; Body = '{"status":"applied","handlerFailures":0,"findings":[{"code":"RV026","severity":"warning","summary":"A citation is needed.","count":2,"ruleKeys":["US-A","US-B"]}]}' } }
        Run-Import -Import | Should -Be 0
        $global:RulesTestOut | Should -Match ([regex]::Escape('Finding         : warning RV026 x2 - A citation is needed. Rules: US-A, US-B'))
    }

    It 'alreadyApplied with no failures is success' {
        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 200; Body = '{"status":"alreadyApplied","handlerFailures":0}' } }
        Run-Import -Import | Should -Be 0
    }

    It 'pendingScan (202) is exit 2 with the instruction to post again' {
        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 202; Body = '{"status":"pendingScan","handlerFailures":0}' } }
        Run-Import -Import | Should -Be 2
        $global:RulesTestOut | Should -Match 'malware scan'
    }

    It 'a problem answer prints the status and stable code, exit 1' {
        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 409; Body = '{"errorCode":"rules.release.content_conflict","detail":"The stored release differs.","traceId":"t-1"}' } }
        Run-Import -Import | Should -Be 1
        $global:RulesTestOut | Should -Match 'HTTP 409'
        $global:RulesTestOut | Should -Match 'rules.release.content_conflict'
    }

    It '-Current GETs with no files, prints the release, and 404 is exit 1' {
        $global:RulesTestCalls = [System.Collections.Generic.List[object]]::new()
        Mock Invoke-RulesBffRequest {
            $global:RulesTestCalls.Add(@{ Method = $Method; Uri = $Uri; Parts = $Parts })
            [pscustomobject]@{ Status = 200; Body = '{"ruleSetId":"11111111-1111-1111-1111-111111111111","releaseId":"docketing/test/2027.Q9-test","versionLabel":"2027.Q9-test","contentHash":"sha256:abc","appliedOn":"2026-12-10T10:00:00Z"}' }
        }
        Run-Import -Current | Should -Be 0
        $global:RulesTestCalls[0].Method | Should -Be 'GET'
        $global:RulesTestCalls[0].Uri | Should -Be 'https://spaarke-bff-dev.azurewebsites.net/api/rules/releases/current'
        $global:RulesTestCalls[0].Parts | Should -BeNullOrEmpty
        $global:RulesTestOut | Should -Match 'releaseId\s+: docketing/test/2027.Q9-test'

        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 404; Body = '{"errorCode":"rules.release.none_applied"}' } }
        Run-Import -Current | Should -Be 1
        $global:RulesTestOut | Should -Match 'No rules release has been applied'
    }

    It '-Import with -Current is refused' {
        Run-Import -Import -Current | Should -Be 1
        $global:RulesTestOut | Should -Match 'separate modes'
    }
}

Describe 'the token is never in the output' {
    It 'a successful import prints nothing of the token' {
        Mock Invoke-RulesAzToken { [pscustomobject]@{ ExitCode = 0; Token = $script:Token; Error = '' } }
        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 200; Body = '{"status":"applied","handlerFailures":0}' } }
        Run-Import -Import -EffectiveFrom '2027-01-01' | Should -Be 0
        $global:RulesTestOut | Should -Not -Match 'SECRET'
        $global:RulesTestOut | Should -Not -Match 'eyJ'
    }

    It 'an error body that echoes the token is scrubbed' {
        Mock Invoke-RulesAzToken { [pscustomobject]@{ ExitCode = 0; Token = $script:Token; Error = '' } }
        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 401; Body = ('{"errorCode":"x","detail":"rejected ' + $script:Token + ' and Bearer ' + $script:Token + '"}') } }
        Run-Import -Import | Should -Be 1
        $global:RulesTestOut | Should -Not -Match 'SECRET'
        $global:RulesTestOut | Should -Match 'HTTP 401'
    }

    It 'an unexpected failure that carries the token is scrubbed too' {
        Mock Invoke-RulesAzToken { [pscustomobject]@{ ExitCode = 0; Token = $script:Token; Error = '' } }
        Mock Invoke-RulesBffRequest { throw ("socket failed while sending " + $script:Token) }
        Run-Import -Import | Should -Be 1
        $global:RulesTestOut | Should -Not -Match 'SECRET'
        $global:RulesTestOut | Should -Match 'Failed'
    }

    It 'a failed az sign-in says what to do and an AADSTS65001 names the pre-authorization' {
        Mock Invoke-RulesAzToken { [pscustomobject]@{ ExitCode = 1; Token = ''; Error = 'AADSTS65001: The user or administrator has not consented' } }
        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 200; Body = '{}' } }
        Run-Import -Import | Should -Be 1
        $global:RulesTestOut | Should -Match 'pre-authorize'
        Should -Invoke Invoke-RulesBffRequest -Times 0 -Exactly
    }

    It 'warns (without printing it) when the token carries no Admin role' {
        $payload = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes('{"roles":["Reader"]}')).TrimEnd('=').Replace('+', '-').Replace('/', '_')
        $jwt = "eyJhbGciOiJub25lIn0.$payload.SIGNATURE-SECRET"
        Mock Invoke-RulesAzToken { [pscustomobject]@{ ExitCode = 0; Token = $jwt; Error = '' } }
        Mock Invoke-RulesBffRequest { [pscustomobject]@{ Status = 403; Body = '{"errorCode":"forbidden"}' } }
        Run-Import -Import | Should -Be 1
        $global:RulesTestOut | Should -Match 'no Admin or SystemAdmin role'
        $global:RulesTestOut | Should -Not -Match 'SIGNATURE-SECRET'
    }

    It 'the script has no file-writing cmdlet the token could reach' {
        $script:Text | Should -Not -Match '(?i)Set-Content|Out-File|Add-Content|Export-Clixml'
    }
}

Describe 'the checked-in 2027.Q1-full-draft release' {
    It 'matches its manifest byte for byte (so -Import would not be refused)' {
        $dir = Join-Path $script:RepoRoot 'content' 'docketing' 'releases' '2027.Q1-full-draft'
        $files = Read-RulesReleaseFiles $dir
        $check = Test-RulesReleaseFiles -BundleBytes $files.Bundle -ManifestBytes $files.Manifest
        $check.VersionLabel | Should -Be '2027.Q1-full-draft'
    }
}

Describe 'the real HTTP seam, against a local loopback listener (no BFF is contacted)' {
    BeforeAll {
        # Serves one request on 127.0.0.1 and records it. The seam under test is Invoke-RulesBffRequest itself (not mocked here).
        function script:Start-OneShotListener([string]$Reply, [int]$Status = 200) {
            $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0); $l.Start(); $port = ([System.Net.IPEndPoint]$l.LocalEndpoint).Port; $l.Stop()
            $ps = [powershell]::Create()
            $null = $ps.AddScript({
                    param($port, $reply, $status)
                    $listener = [System.Net.HttpListener]::new(); $listener.Prefixes.Add("http://127.0.0.1:$port/"); $listener.Start()
                    try {
                        $ctx = $listener.GetContext()
                        $ms = [System.IO.MemoryStream]::new(); $ctx.Request.InputStream.CopyTo($ms)
                        $seen = [pscustomobject]@{
                            Method = $ctx.Request.HttpMethod; Path = $ctx.Request.Url.AbsolutePath
                            Auth = $ctx.Request.Headers['Authorization']; ContentType = $ctx.Request.ContentType; Body = $ms.ToArray()
                        }
                        $bytes = [System.Text.Encoding]::UTF8.GetBytes($reply)
                        $ctx.Response.StatusCode = $status; $ctx.Response.ContentType = 'application/json'; $ctx.Response.ContentLength64 = $bytes.Length
                        $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length); $ctx.Response.Close(); Start-Sleep -Milliseconds 300   # let the client read the answer before the listener stops
                        return $seen
                    }
                    finally { $listener.Stop() }
                }).AddArgument($port).AddArgument($Reply).AddArgument($Status)
            return [pscustomobject]@{ Port = $port; Shell = $ps; Handle = $ps.BeginInvoke() }
        }
        function script:Find-Bytes([byte[]]$Haystack, [byte[]]$Needle) {
            $text = [System.Text.Encoding]::Latin1.GetString($Haystack); $n = [System.Text.Encoding]::Latin1.GetString($Needle)
            return $text.Contains($n)
        }
    }

    It 'POSTs multipart with file parts named bundle and manifest (with file names), the bytes unchanged, effectiveFrom as a field, and the bearer token' {
        $srv = Start-OneShotListener '{"status":"applied"}'
        Start-Sleep -Milliseconds 300
        $manifestBytes = [System.IO.File]::ReadAllBytes((Join-Path $script:Good 'manifest.json'))
        $resp = Invoke-RulesBffRequest -Method POST -Uri "http://127.0.0.1:$($srv.Port)/api/rules/releases" -Token 'T-TOKEN-1' `
            -Parts ([ordered]@{ bundle = $script:BundleBytes; manifest = $manifestBytes; effectiveFrom = '2027-01-01' }) -TimeoutSeconds 20
        $seen = $srv.Shell.EndInvoke($srv.Handle) | Select-Object -First 1
        $srv.Shell.Dispose()

        $resp.Status | Should -Be 200
        $resp.Body | Should -Be '{"status":"applied"}'
        $seen.Method | Should -Be 'POST'
        $seen.Path | Should -Be '/api/rules/releases'
        $seen.Auth | Should -Be 'Bearer T-TOKEN-1'
        $seen.ContentType | Should -Match '^multipart/form-data; boundary='
        $latin = [System.Text.Encoding]::Latin1.GetString($seen.Body)
        $latin | Should -Match 'name=bundle; filename=bundle\.json'
        $latin | Should -Match 'name=manifest; filename=manifest\.json'
        $latin | Should -Match 'name=effectiveFrom\r\n\r\n2027-01-01\r\n'
        (Find-Bytes $seen.Body $script:BundleBytes) | Should -BeTrue
        (Find-Bytes $seen.Body $manifestBytes) | Should -BeTrue
    }

    It 'a non-2xx answer is returned, not thrown, and a GET carries no body' {
        $srv = Start-OneShotListener '{"errorCode":"rules.release.none_applied"}' 404
        Start-Sleep -Milliseconds 300
        $resp = Invoke-RulesBffRequest -Method GET -Uri "http://127.0.0.1:$($srv.Port)/api/rules/releases/current" -Token 'T-TOKEN-2' -TimeoutSeconds 20
        $seen = $srv.Shell.EndInvoke($srv.Handle) | Select-Object -First 1
        $srv.Shell.Dispose()
        $resp.Status | Should -Be 404
        $seen.Method | Should -Be 'GET'
        $seen.Body.Length | Should -Be 0
    }

    It 'an unreachable host is a refusal that does not carry the token' {
        $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0); $l.Start(); $port = ([System.Net.IPEndPoint]$l.LocalEndpoint).Port; $l.Stop()
        { Invoke-RulesBffRequest -Method GET -Uri "http://127.0.0.1:$port/x" -Token 'T-TOKEN-3' -TimeoutSeconds 5 } | Should -Throw -ExpectedMessage '*could not be reached*'
        try { Invoke-RulesBffRequest -Method GET -Uri "http://127.0.0.1:$port/x" -Token 'T-TOKEN-3' -TimeoutSeconds 5 } catch { $_.Exception.Message | Should -Not -Match 'T-TOKEN-3' }
    }
}
