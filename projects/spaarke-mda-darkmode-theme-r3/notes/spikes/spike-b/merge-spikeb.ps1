# Spike B (task 004), step 4: merge spikeb-customaction.xml into a FRESH ApplicationRibbon export and pack it.
# Local only: no Dataverse call. Spike tool, not shipped.
#
#   pwsh merge-spikeb.ps1 -FreshZip .\pre-import\ApplicationRibbon_current.zip -Fragment .\spikeb-customaction.xml `
#        -OutZip .\ApplicationRibbon_spikeb.zip -DiffOut .\dryrun-diff.txt
#
# The merge is text insertion into customizations.xml, so every other byte of the fresh export is kept. The proof is
# element-level: remove every element whose Id starts with sprk.SpikeB. from the merged tree and the result must equal
# the fresh tree. Exit 1 when it does not.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$FreshZip,
    [Parameter(Mandatory)][string]$Fragment,
    [Parameter(Mandatory)][string]$OutZip,
    [Parameter(Mandatory)][string]$DiffOut
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$FreshZip = (Resolve-Path $FreshZip).Path
$Fragment = (Resolve-Path $Fragment).Path
$OutZip = [IO.Path]::GetFullPath($OutZip)
$DiffOut = [IO.Path]::GetFullPath($DiffOut)
$outDir = Split-Path $OutZip -Parent

# 1. Read customizations.xml from the fresh export (bytes, BOM and line endings kept)
$zin = [IO.Compression.ZipFile]::OpenRead($FreshZip)
$entry = $zin.Entries | Where-Object { $_.FullName -eq 'customizations.xml' }
if (-not $entry) { throw 'customizations.xml not found in the fresh export' }
$ms = New-Object IO.MemoryStream
$s = $entry.Open(); $s.CopyTo($ms); $s.Close()
$rawBytes = $ms.ToArray()
$hasBom = ($rawBytes.Length -ge 3 -and $rawBytes[0] -eq 0xEF -and $rawBytes[1] -eq 0xBB -and $rawBytes[2] -eq 0xBF)
$enc = New-Object Text.UTF8Encoding($hasBom)
$fresh = $enc.GetString($rawBytes)
if ($hasBom) { $fresh = $fresh.Substring(1) }
$eol = if ($fresh.Contains("`r`n")) { "`r`n" } else { "`n" }

# 2. Cut the sections out of the fragment (normalised to the target's line endings; fragment indent + 2 = target indent)
$frag = (Get-Content -Raw $Fragment) -replace "`r`n", "`n"
function Get-Section([string]$text, [string]$pattern) {
    $m = [regex]::Match($text, $pattern, 'Singleline')
    if (-not $m.Success) { throw "fragment section not found: $pattern" }
    return $m.Groups[1].Value
}
function Indent2([string]$block) { return (($block -split "`n") | ForEach-Object { if ($_ -ne '') { '  ' + $_ } else { $_ } }) -join $eol }
$customActions = Indent2 (Get-Section $frag '<CustomActions>\n(.*?)\n  </CustomActions>')
$commandDefs   = Indent2 (Get-Section $frag '<CommandDefinitions>\n(.*?)\n  </CommandDefinitions>')
$displayRules  = Indent2 (Get-Section $frag '<RuleDefinitions>\n    (<DisplayRules>.*?</DisplayRules>)')
$enableRules   = Indent2 (Get-Section $frag '</DisplayRules>\n    <EnableRules>\n(.*?)\n    </EnableRules>')
# Indent2 added 2 spaces to a block whose first line was already stripped of its indent for $displayRules: re-add it
$displayRules = '    ' + $displayRules.TrimStart()

# 3. Insert into the fresh text. Each anchor must match exactly once.
function Insert-Once([string]$text, [string]$anchorRegex, [string]$replacement) {
    $n = [regex]::Matches($text, $anchorRegex).Count
    if ($n -ne 1) { throw "anchor matched $n times (expected 1): $anchorRegex" }
    return [regex]::Replace($text, $anchorRegex, { param($m) $replacement })
}
$merged = $fresh
$merged = Insert-Once $merged "(?m)^    </CustomActions>" ($customActions + $eol + '    </CustomActions>')
$merged = Insert-Once $merged "(?m)^    </CommandDefinitions>" ($commandDefs + $eol + '    </CommandDefinitions>')
# The empty <DisplayRules /> directly under RuleDefinitions has 6 spaces of indent (the command-level ones have 8)
$merged = Insert-Once $merged "(?m)^ {6}<DisplayRules />" ('      ' + $displayRules.TrimStart())
$merged = Insert-Once $merged "(?m)^      </EnableRules>(\r?\n    </RuleDefinitions>)" ($enableRules + $eol + '      </EnableRules>' + $eol + '    </RuleDefinitions>')

# 4. Proof: strip every sprk.SpikeB.* element from the merged tree; it must equal the fresh tree
# An element emptied by the removal serialises as <X></X>; the fresh tree has <X />. Make both the same before comparing.
function Get-Norm([xml]$doc) {
    foreach ($e in @($doc.SelectNodes('//*'))) { if (-not $e.HasChildNodes) { $e.IsEmpty = $true } }
    return $doc.OuterXml
}
$freshDoc = New-Object xml; $freshDoc.PreserveWhitespace = $false; $freshDoc.LoadXml($fresh)
$mergedDoc = New-Object xml; $mergedDoc.PreserveWhitespace = $false; $mergedDoc.LoadXml($merged)   # also proves the merge is well-formed
$added = @()
foreach ($n in @($mergedDoc.SelectNodes("//*[starts-with(@Id,'sprk.SpikeB.')]"))) {
    # Count only top-level spike elements (a child of a spike element goes with its parent)
    if (-not $n.SelectSingleNode("ancestor::*[starts-with(@Id,'sprk.SpikeB.')]")) {
        $added += "$($n.LocalName) $($n.GetAttribute('Id'))"
    }
}
foreach ($n in @($mergedDoc.SelectNodes("//*[starts-with(@Id,'sprk.SpikeB.')]"))) {
    if ($n.ParentNode) { [void]$n.ParentNode.RemoveChild($n) }
}
$identical = ((Get-Norm $freshDoc) -eq (Get-Norm $mergedDoc))

# 5. Pack: every other entry copied byte for byte from the fresh export
New-Item -ItemType Directory -Force $outDir | Out-Null
if (Test-Path $OutZip) { Remove-Item $OutZip -Force }
$mergedBytes = $enc.GetBytes($merged)
if ($hasBom) { $mergedBytes = [byte[]](@(0xEF, 0xBB, 0xBF) + $mergedBytes) }
$zout = [IO.Compression.ZipFile]::Open($OutZip, 'Create')
foreach ($e in $zin.Entries) {
    $ne = $zout.CreateEntry($e.FullName, 'Optimal')
    $w = $ne.Open()
    if ($e.FullName -eq 'customizations.xml') { $w.Write($mergedBytes, 0, $mergedBytes.Length) }
    else { $r = $e.Open(); $r.CopyTo($w); $r.Close() }
    $w.Close()
}
$zout.Dispose(); $zin.Dispose()

# 6. Dry-run diff (fresh vs merged customizations.xml)
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("spikeb-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmp | Out-Null
[IO.File]::WriteAllText("$tmp\fresh-customizations.xml", $fresh, (New-Object Text.UTF8Encoding($false)))
[IO.File]::WriteAllText("$tmp\merged-customizations.xml", $merged, (New-Object Text.UTF8Encoding($false)))
Push-Location $tmp
& git diff --no-index --no-color -U2 fresh-customizations.xml merged-customizations.xml | Out-File -Encoding utf8 $DiffOut
Pop-Location
Remove-Item -Recurse -Force $tmp

[pscustomobject]@{
    ElementsAdded          = $added
    OnlySpikeBElementsAdded = $identical
    OutZip                 = $OutZip
    OutZipBytes            = (Get-Item $OutZip).Length
    DiffFile               = $DiffOut
} | ConvertTo-Json
if (-not $identical) { exit 1 }
