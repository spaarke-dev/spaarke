# Task 005 spike: measure Document Intelligence Retry-After and readiness (read-only analyses of non-sensitive sample files).
# The key is fetched at run time into a local variable only; it is never printed, logged or written.
# Usage (PowerShell 7): ./docintel-retry-after.ps1 -RepoRoot <repo root> -OutCsv <path>
param(
    [Parameter(Mandatory)] [string] $RepoRoot,
    [Parameter(Mandatory)] [string] $OutCsv,
    [string] $Account = 'spaarke-docintel-dev',
    [int] $FastPollMs = 250,
    [string] $ApiVersion = '2024-11-30'
)
$ErrorActionPreference = 'Stop'

$acct = az cognitiveservices account list --query "[?name=='$Account'] | [0].{rg:resourceGroup, ep:properties.endpoint}" -o json | ConvertFrom-Json
if (-not $acct) { throw "Account $Account not found" }
$key = az cognitiveservices account keys list -g $acct.rg -n $Account --query key1 -o tsv
$endpoint = $acct.ep.TrimEnd('/')

$runs = @(
    @{ File = 'tests/integration/Spe.Integration.Tests/fixtures/sample-5page.pdf'; Model = 'prebuilt-read' },
    @{ File = 'tests/integration/Spe.Integration.Tests/fixtures/sample-5page.pdf'; Model = 'prebuilt-layout' },
    @{ File = 'tests/unit/Sprk.Bff.Api.Tests/Fixtures/Compose/RealTemplates/commonpaper-mutual-nda.docx'; Model = 'prebuilt-read' },
    @{ File = 'tests/unit/Sprk.Bff.Api.Tests/Fixtures/Compose/RealTemplates/commonpaper-cloud-service-agreement.docx'; Model = 'prebuilt-layout' },
    @{ File = 'tests/integration/Spe.Integration.Tests/fixtures/sample.docx'; Model = 'prebuilt-read' }
)

$rows = [System.Collections.Generic.List[object]]::new()
$runNo = 0
foreach ($r in $runs) {
    $runNo++
    $path = Join-Path $RepoRoot $r.File
    $bytes = [System.IO.File]::ReadAllBytes($path)
    $uri = "$endpoint/documentintelligence/documentModels/$($r.Model):analyze?api-version=$ApiVersion"
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $resp = Invoke-WebRequest -Method Post -Uri $uri -Body $bytes -ContentType 'application/octet-stream' `
        -Headers @{ 'Ocp-Apim-Subscription-Key' = $key } -SkipHttpErrorCheck
    $tPost = $sw.ElapsedMilliseconds
    if ($resp.StatusCode -ne 202) { throw "Run $runNo POST returned $($resp.StatusCode)" }
    $opLoc = [string]$resp.Headers['Operation-Location']
    $ra = [string]$resp.Headers['Retry-After']
    $rows.Add([pscustomobject]@{ run = $runNo; file = (Split-Path $r.File -Leaf); model = $r.Model; bytes = $bytes.Length; kind = 'post'; elapsedMs = $tPost; status = 'accepted'; retryAfter = $ra })
    while ($true) {
        Start-Sleep -Milliseconds $FastPollMs
        $p = Invoke-WebRequest -Method Get -Uri $opLoc -Headers @{ 'Ocp-Apim-Subscription-Key' = $key } -SkipHttpErrorCheck
        $t = $sw.ElapsedMilliseconds
        $status = ($p.Content | ConvertFrom-Json).status
        $rows.Add([pscustomobject]@{ run = $runNo; file = (Split-Path $r.File -Leaf); model = $r.Model; bytes = $bytes.Length; kind = 'poll'; elapsedMs = $t; status = $status; retryAfter = [string]$p.Headers['Retry-After'] })
        if ($status -in 'succeeded', 'failed', 'canceled') { break }
        if ($t -gt 120000) { break }
    }
}
$key = $null
$rows | Export-Csv -NoTypeInformation -Path $OutCsv
"wrote $($rows.Count) rows to $OutCsv"
