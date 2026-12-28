<#
.SYNOPSIS
    Registers the Base Date read-only OnLoad handler (Spaarke.EventSidePaneForm.onLoadBaseDateLock) on the four Event forms
    that show sprk_basedate - in an environment, or (-UpdateSource) in the solution source. DRY RUN by default; -Verify
    checks the result at any time.

.DESCRIPTION
    Task 405h slice 5a (spaarke-rules-engine-r1): the Base Date of an Event written by the rules engine is read-only on
    every form that shows it. Each of the four forms (see $Targets) needs:
      - the form library sprk_event_sidepane_form.js;
      - exactly one form OnLoad handler Spaarke.EventSidePaneForm.onLoadBaseDateLock from that library, enabled, passing
        the execution context, with empty parameters.
    Nothing else is registered: the library's side pane behaviour (Spaarke.EventSidePaneForm.onLoad) is not added to any
    form, and a form that already has it keeps it as it is.

    The change is ADDITIVE ONLY, made as string insertions into the form XML (never a re-serialization): the library at the
    end of <formLibraries>, the handler at the end of the form-level OnLoad <Handlers>; the <formLibraries>, <events>,
    <event name="onload"> and <Handlers> elements are created only when missing. A parsed comparison proves that only those
    nodes were added. New ids are a stable hash of the form id, so a re-run writes identical XML, and a complete form is
    left as it is ("nothing to do").

    Fail closed (ADR-003). Each of these REFUSES (exit 2), names the form, and writes nothing:
      FORM_NOT_FOUND          a target form is not in the environment (or not an sprk_event form), or a source file is
                              missing;
      MANAGED_FORM            (live) a form that needs a change is managed (change it in its owning solution);
      HANDLER_MISCONFIGURED   the handler is registered more than once, disabled, from another library, or without the
                              execution context;
      WEB_RESOURCE_MISSING    the web resource sprk_event_sidepane_form.js is not there;
      WEB_RESOURCE_OUTDATED   the web resource does not contain onLoadBaseDateLock;
      TRANSFORM_PARSE         the XML is not well-formed, the result changed, removed or reordered an original node, or it
                              is incomplete;
      FORM_CHANGED            a form changed between the scan and its write (-Apply, -UpdateSource), or after the apply
                              (-RestoreFrom);
      SNAPSHOT_MISSING / SNAPSHOT_ENVIRONMENT  (-RestoreFrom) no such snapshot, or one taken in another environment.

    ORDER (live): deploy the web resource (scripts/Deploy-WebResourceInline.ps1), then this script dry run -> -Apply ->
    -Verify. No other formxml writer may run against the environment at the same time.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: https://spaarkedev1.crm.dynamics.com

.PARAMETER Apply
    Snapshot each form that needs the change, PATCH it, publish sprk_event, read back. Without a mode switch the script is
    a READ-ONLY dry run.

.PARAMETER Verify
    Read-only. Exit 0 only when each of the four forms has the library and the handler; no OTHER main or quick create form
    of sprk_event shows a control bound to sprk_basedate without them; and the web resource equals the checked-in library
    apart from line ends. Otherwise exit 1 naming each gap. A read fault is a FAILED check.

.PARAMETER RestoreFrom
    Path to a snapshot written by -Apply. Puts each written form's "before" XML back and publishes sprk_event. A form that
    still holds its "before" XML is skipped.

.PARAMETER SelfTest
    Offline (no token, no network): the transform, refusals and every mode against a simulated environment, and a check
    that the eight solution source files are complete. Exits 1 on any mismatch.

.PARAMETER UpdateSource
    Offline: applies the same change to the four forms' solution source files ({id}.xml and {id}_managed.xml), keeping the
    byte order mark, line ends and every other byte.

.PARAMETER SnapshotDir
    -Apply only. Default: scripts/logs (gitignored).

.PARAMETER SourceRoot
    -UpdateSource and -SelfTest: the folder of the sprk_event main form source files.

.PARAMETER LibraryPath
    The checked-in web resource. Default: src/client/webresources/js/sprk_event_sidepane_form.js.

.EXAMPLE
    pwsh -File scripts/Register-EventBaseDateLockOnForms.ps1 -SelfTest        # offline
    pwsh -File scripts/Register-EventBaseDateLockOnForms.ps1 -UpdateSource    # offline: the solution source files
    pwsh -File scripts/Register-EventBaseDateLockOnForms.ps1                  # dry run
    pwsh -File scripts/Register-EventBaseDateLockOnForms.ps1 -Apply           # snapshot, PATCH, publish, read back
    pwsh -File scripts/Register-EventBaseDateLockOnForms.ps1 -Verify          # read-only (exit 0 / 1)
    pwsh -File scripts/Register-EventBaseDateLockOnForms.ps1 -RestoreFrom scripts/logs/event-base-date-lock-snapshot-<stamp>.json

.NOTES
    Project : spaarke-rules-engine-r1
    Task    : 405h slice 5a - Base Date read-only, form registration
    Docs    : projects/spaarke-rules-engine-r1/notes/task-405h-slice-5a-read-only-date.md

    OPERATOR-RUN ONLY: -Apply and -RestoreFrom. The dry run, -Apply, -Verify and -RestoreFrom require Azure CLI
    (`az login`). PowerShell 7+.

    Exit codes: 0 = done / nothing to do / dry run complete / VERIFY PASS / SELF-TEST PASS;
                2 = refused (nothing was written); 1 = VERIFY FAIL, SELF-TEST FAIL, or an unexpected error.
#>

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [switch]$Apply,
    [switch]$Verify,
    [string]$RestoreFrom,
    [switch]$SelfTest,
    [switch]$UpdateSource,
    [string]$SnapshotDir = (Join-Path $PSScriptRoot 'logs'),
    [string]$SourceRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Event/FormXml/main'),
    [string]$LibraryPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src/client/webresources/js/sprk_event_sidepane_form.js')
)

$ErrorActionPreference = 'Stop'
$modeCount = @($Apply.IsPresent, $Verify.IsPresent, (-not [string]::IsNullOrEmpty($RestoreFrom)), $SelfTest.IsPresent, $UpdateSource.IsPresent) |
    Where-Object { $_ } | Measure-Object | Select-Object -ExpandProperty Count
if ($modeCount -gt 1) { throw '-Apply, -Verify, -RestoreFrom, -SelfTest and -UpdateSource are separate modes; pass at most one.' }

# ============================================================================
# Constants
# ============================================================================

$Table = 'sprk_event'
$Column = 'sprk_basedate'
$Library = 'sprk_event_sidepane_form.js'
$FunctionName = 'onLoadBaseDateLock'
$OnLoadHandler = "Spaarke.EventSidePaneForm.$FunctionName"
$Targets = [ordered]@{
    '835b8ee8-ba1d-f111-88b3-7ced8d1dc988' = 'Event Assign Work main form'
    '90d2eff7-6703-f111-8407-7ced8d1dc988' = 'Event modal form'
    'c4c2a2ba-c302-f111-8407-7c1e520aa4df' = 'Event Action side pane form'
    'eaf22dcb-9aff-f011-8406-7c1e525abd8b' = 'Event main form'
}

# ============================================================================
# Pure functions (no I/O) - exercised by -SelfTest
# ============================================================================

class RefusedException : System.Exception {
    [string]$Code
    RefusedException([string]$code, [string]$message) : base($message) { $this.Code = $code }
}

function ConvertTo-XmlDoc([string]$Xml, [bool]$PreserveWhitespace = $true) {
    $doc = [System.Xml.XmlDocument]::new()
    $doc.PreserveWhitespace = $PreserveWhitespace
    $doc.XmlResolver = $null
    try { $doc.LoadXml($Xml) }
    catch { throw [RefusedException]::new('TRANSFORM_PARSE', "the XML is not well-formed: $($_.Exception.Message)") }
    return $doc
}

function New-StableGuid([string]$Seed) {
    # A deterministic id per form and purpose: a re-run writes identical XML, so the transform is idempotent.
    $bytes = [System.Security.Cryptography.MD5]::HashData([Text.Encoding]::UTF8.GetBytes("rre-405h|$Seed"))
    return '{' + ([guid]::new($bytes)).ToString() + '}'
}

# The <form> element: the root of a live formxml, or /forms/systemform/form in a solution source file.
function Get-FormElement([System.Xml.XmlDocument]$Doc) {
    $form = $Doc.SelectSingleNode('/form')
    if (-not $form) { $form = $Doc.SelectSingleNode('/forms/systemform/form') }
    if (-not $form) { throw [RefusedException]::new('TRANSFORM_PARSE', 'the XML has no <form> element') }
    return $form
}

# Form-level OnLoad events only (a cell's own events are never read or changed).
function Get-OnLoadEvents($Form) {
    return , @($Form.SelectNodes("events/event[@name='onload' and not(@attribute)]"))
}

function Get-OurHandlers($Form) {
    return , @((Get-OnLoadEvents $Form) | ForEach-Object { $_.SelectNodes('Handlers/Handler') } |
        Where-Object { $_.GetAttribute('functionName') -ceq $OnLoadHandler })
}

function Get-OurLibraries($Form) {
    return , @($Form.SelectNodes('formLibraries/Library') | Where-Object { $_.GetAttribute('name') -eq $Library })
}

function Test-HandlerCorrect($Handler) {
    return $Handler.GetAttribute('libraryName') -eq $Library -and
    $Handler.GetAttribute('enabled') -eq 'true' -and
    $Handler.GetAttribute('passExecutionContext') -eq 'true'
}

# The gaps of one form's XML, as text (empty = complete).
function Get-FormGaps([string]$FormXml) {
    $gaps = [System.Collections.Generic.List[string]]::new()
    $form = Get-FormElement (ConvertTo-XmlDoc $FormXml)
    if ((Get-OurLibraries $form).Count -eq 0) { $gaps.Add("library $Library is not registered") }
    $handlers = Get-OurHandlers $form
    if ($handlers.Count -eq 0) { $gaps.Add("no form OnLoad handler $OnLoadHandler") }
    elseif ($handlers.Count -gt 1) { $gaps.Add("form OnLoad handler $OnLoadHandler is registered $($handlers.Count) times") }
    elseif (-not (Test-HandlerCorrect $handlers[0])) {
        $gaps.Add("form OnLoad handler $OnLoadHandler must come from $Library, be enabled and pass the execution context")
    }
    return , $gaps
}

# A control bound to the column, or a custom control parameter bound to it.
function Test-ShowsColumn([string]$FormXml) {
    $doc = ConvertTo-XmlDoc $FormXml
    $controls = @($doc.SelectNodes('//control') | Where-Object { $_.GetAttribute('datafieldname') -eq $Column })
    $parameters = @($doc.SelectNodes('//customControl/parameters/*') | Where-Object {
            $_.GetAttribute('static') -ne 'true' -and $_.get_InnerText().Trim() -eq $Column })
    return ($controls.Count + $parameters.Count) -gt 0
}

# Where an element of the parsed document sits in the text: @{ Start; IsEmpty; CloseStart }.
function Get-ElementSpan([string]$Xml, [System.Xml.XmlDocument]$Doc, [System.Xml.XmlNode]$Node) {
    $index = 0
    foreach ($element in $Doc.SelectNodes('//*')) {
        if ([object]::ReferenceEquals($element, $Node)) { break }
        $index++
    }
    $lineStarts = [System.Collections.Generic.List[int]]::new(); $lineStarts.Add(0)
    for ($i = 0; $i -lt $Xml.Length; $i++) { if ($Xml[$i] -eq "`n") { $lineStarts.Add($i + 1) } }
    $settings = [System.Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [System.Xml.XmlReader]::Create([System.IO.StringReader]::new($Xml), $settings)
    try {
        $seen = -1
        $span = $null
        $depth = -1
        while ($reader.Read()) {
            $line = [System.Xml.IXmlLineInfo]$reader
            if ($reader.NodeType -eq [System.Xml.XmlNodeType]::Element) {
                $seen++
                if ($seen -eq $index) {
                    $span = @{ Start = $lineStarts[$line.LineNumber - 1] + $line.LinePosition - 2; IsEmpty = $reader.IsEmptyElement; CloseStart = -1 }
                    $depth = $reader.Depth
                    if ($span.IsEmpty) { return $span }
                }
            }
            elseif ($reader.NodeType -eq [System.Xml.XmlNodeType]::EndElement -and $null -ne $span -and $reader.Depth -eq $depth) {
                $span.CloseStart = $lineStarts[$line.LineNumber - 1] + $line.LinePosition - 3
                return $span
            }
        }
        throw [RefusedException]::new('TRANSFORM_PARSE', 'an element of the parsed form was not found in its text')
    }
    finally { $reader.Dispose() }
}

function New-Element([string]$Name, [System.Collections.Specialized.OrderedDictionary]$Attributes, [object[]]$Children = @()) {
    return @{ Name = $Name; Attributes = $Attributes; Children = $Children }
}

# $NewLine empty = compact (a one-line live formxml); otherwise one element per line, two spaces per level.
function Format-Element($Element, [string]$Indent, [string]$NewLine) {
    $open = "<$($Element.Name)"
    foreach ($key in $Element.Attributes.Keys) { $open += " $key=""$($Element.Attributes[$key])""" }
    if ($Element.Children.Count -eq 0) { return "$Indent$open />" }
    $childIndent = if ($NewLine) { "$Indent  " } else { '' }
    $inner = @($Element.Children | ForEach-Object { Format-Element $_ $childIndent $NewLine }) -join $NewLine
    return "$Indent$open>$NewLine$inner$NewLine$Indent</$($Element.Name)>"
}

# The text before $At on its line: @{ Indent; NewLine; LineStart } when only white space precedes it, else $null.
function Get-LineLead([string]$Xml, [int]$At) {
    $i = $At
    while ($i -gt 0 -and ($Xml[$i - 1] -eq ' ' -or $Xml[$i - 1] -eq "`t")) { $i-- }
    if ($i -eq 0 -or $Xml[$i - 1] -ne "`n") { return $null }
    $newLine = if ($i -gt 1 -and $Xml[$i - 2] -eq "`r") { "`r`n" } else { "`n" }
    return @{ Indent = $Xml.Substring($i, $At - $i); NewLine = $newLine; LineStart = $i }
}

# Inserts $Element as the last child of $Parent (a node of $Doc, the parsed form of $Xml). Every other character is kept;
# a self-closing parent is opened.
function Add-LastChild([string]$Xml, [System.Xml.XmlDocument]$Doc, [System.Xml.XmlNode]$Parent, $Element) {
    $span = Get-ElementSpan $Xml $Doc $Parent
    if (-not $span.IsEmpty) {
        $lead = Get-LineLead $Xml $span.CloseStart
        if ($null -eq $lead) { return $Xml.Insert($span.CloseStart, (Format-Element $Element '' '')) }
        return $Xml.Insert($lead.LineStart, (Format-Element $Element "$($lead.Indent)  " $lead.NewLine) + $lead.NewLine)
    }
    $tag = [regex]::new('\G<[^>"'']*(?:(?:"[^"]*"|''[^'']*'')[^>"'']*)*>').Match($Xml, $span.Start).Value
    $opened = $tag -replace '\s*/>$', '>'
    $lead = Get-LineLead $Xml $span.Start
    $content = if ($null -eq $lead) { Format-Element $Element '' '' }
    else { $lead.NewLine + (Format-Element $Element "$($lead.Indent)  " $lead.NewLine) + $lead.NewLine + $lead.Indent }
    return $Xml.Substring(0, $span.Start) + $opened + $content + "</$($Parent.get_Name())>" + $Xml.Substring($span.Start + $tag.Length)
}

function Get-Signatures([System.Xml.XmlNode]$Root) {
    $list = [System.Collections.Generic.List[string]]::new()
    $walk = {
        param($n)
        $attributes = if ($n.get_Attributes()) { (@($n.get_Attributes() | ForEach-Object { "$($_.get_Name())=$($_.get_Value())" }) | Sort-Object -CaseSensitive) -join '|' } else { '' }
        $list.Add("$($n.get_NodeType()):$($n.get_Name())[$attributes]$($n.get_Value())")
        foreach ($c in $n.get_ChildNodes()) { & $walk $c }
    }
    & $walk $Root
    return , $list
}

# The parsed comparison (layout white space aside): the result, with our one library and one handler taken out again (and
# the containers that held only them), equals the original. Returns a list of problems (empty = OK).
function Test-OnlyOurNodesAdded([string]$Before, [string]$After) {
    $a = ConvertTo-XmlDoc $Before $false
    $b = ConvertTo-XmlDoc $After $false
    $formA = Get-FormElement $a
    $formB = Get-FormElement $b
    if ((Get-OurLibraries $formA).Count -eq 0) {
        $added = (Get-OurLibraries $formB)[0]
        if ($added) { $added.get_ParentNode().RemoveChild($added) | Out-Null }
    }
    if ((Get-OurHandlers $formA).Count -eq 0) {
        $added = (Get-OurHandlers $formB)[0]
        if ($added) { $added.get_ParentNode().RemoveChild($added) | Out-Null }
    }
    foreach ($path in "events/event[@name='onload']/Handlers", "events/event[@name='onload']", 'events', 'formLibraries') {
        $node = $formB.SelectSingleNode($path)
        if ($node -and -not $formA.SelectSingleNode($path) -and $node.get_ChildNodes().Count -eq 0) { $node.get_ParentNode().RemoveChild($node) | Out-Null }
    }
    $problems = [System.Collections.Generic.List[string]]::new()
    if (((Get-Signatures $a.get_DocumentElement()) -join "`n") -cne ((Get-Signatures $b.get_DocumentElement()) -join "`n")) {
        $problems.Add('the result changed, removed or reordered an original node, or added a node that is not ours')
    }
    return , $problems
}

# Returns @{ Xml; Changed; Added = @(what was added) } for one form, or throws [RefusedException]. $FormId seeds the ids.
function Add-BaseDateLockToFormXml([string]$FormXml, [string]$FormId) {
    $form = Get-FormElement (ConvertTo-XmlDoc $FormXml)
    $handlers = Get-OurHandlers $form
    if ($handlers.Count -gt 1 -or ($handlers.Count -eq 1 -and -not (Test-HandlerCorrect $handlers[0]))) {
        throw [RefusedException]::new('HANDLER_MISCONFIGURED',
            "$OnLoadHandler is registered $($handlers.Count) time(s) and not exactly once from $Library, enabled, passing the execution context")
    }

    $added = [System.Collections.Generic.List[string]]::new()
    $xml = $FormXml
    if ((Get-OurLibraries $form).Count -eq 0) {
        $doc = ConvertTo-XmlDoc $xml
        $form = Get-FormElement $doc
        $element = New-Element 'Library' ([ordered]@{ name = $Library; libraryUniqueId = (New-StableGuid "$FormId|library") })
        $libraries = $form.SelectSingleNode('formLibraries')
        if ($libraries) { $xml = Add-LastChild $xml $doc $libraries $element }
        else { $xml = Add-LastChild $xml $doc $form (New-Element 'formLibraries' ([ordered]@{}) @($element)) }
        $added.Add('library')
    }
    if ($handlers.Count -eq 0) {
        $doc = ConvertTo-XmlDoc $xml
        $form = Get-FormElement $doc
        $element = New-Element 'Handler' ([ordered]@{
                functionName = $OnLoadHandler; libraryName = $Library; handlerUniqueId = (New-StableGuid "$FormId|onload")
                enabled = 'true'; parameters = ''; passExecutionContext = 'true'
            })
        $events = $form.SelectSingleNode('events')
        $onloads = Get-OnLoadEvents $form
        # The onload event that already holds handlers, else the first one.
        $onload = @($onloads | Where-Object { $_.SelectSingleNode('Handlers') }) + @($onloads) | Select-Object -First 1
        $handlerList = if ($onload) { $onload.SelectSingleNode('Handlers') } else { $null }
        if ($handlerList) { $xml = Add-LastChild $xml $doc $handlerList $element }
        else {
            $wrapped = New-Element 'Handlers' ([ordered]@{}) @($element)
            if ($onload) { $xml = Add-LastChild $xml $doc $onload $wrapped }
            else {
                $wrapped = New-Element 'event' ([ordered]@{ name = 'onload'; application = 'false'; active = 'false' }) @($wrapped)
                if ($events) { $xml = Add-LastChild $xml $doc $events $wrapped }
                else { $xml = Add-LastChild $xml $doc $form (New-Element 'events' ([ordered]@{}) @($wrapped)) }
            }
        }
        $added.Add('handler')
    }
    if ($added.Count -eq 0) { return @{ Xml = $FormXml; Changed = $false; Added = @() } }

    $remaining = Get-FormGaps $xml
    if ($remaining.Count -gt 0) { throw [RefusedException]::new('TRANSFORM_PARSE', "the result is incomplete: $($remaining -join '; ')") }
    $problems = Test-OnlyOurNodesAdded $FormXml $xml
    if ($problems.Count -gt 0) { throw [RefusedException]::new('TRANSFORM_PARSE', ($problems -join '; ')) }
    return @{ Xml = $xml; Changed = $true; Added = @($added) }
}

# A web resource's text apart from line ends (and a byte order mark).
function Get-ComparableText([byte[]]$Bytes) {
    return [Text.Encoding]::UTF8.GetString($Bytes).TrimStart([char]0xFEFF).Replace("`r`n", "`n")
}

# The web resource as the handler needs it: $null, or @{ Code; Detail }. $Rows: the webresourceset rows of that name.
function Get-WebResourceProblem([object[]]$Rows) {
    if ($Rows.Count -ne 1 -or -not $Rows[0].content) {
        return @{ Code = 'WEB_RESOURCE_MISSING'; Detail = "web resource $Library is not in the environment (deploy it first: scripts/Deploy-WebResourceInline.ps1)" }
    }
    $text = Get-ComparableText ([Convert]::FromBase64String([string]$Rows[0].content))
    if (-not $text.Contains($FunctionName)) {
        return @{ Code = 'WEB_RESOURCE_OUTDATED'; Detail = "web resource $Library does not contain $FunctionName (deploy it first: scripts/Deploy-WebResourceInline.ps1)" }
    }
    return $null
}

function Write-Step([string]$Text) { Write-Host ''; Write-Host "== $Text" -ForegroundColor Cyan }
function Write-Ok([string]$Text) { Write-Host "   ok    $Text" -ForegroundColor Green }
function Write-Plan([string]$Text) { Write-Host "   PLAN  $Text" -ForegroundColor Yellow }

# ============================================================================
# -UpdateSource (offline). Returns the number of files written.
# ============================================================================

function Update-SourceForms([string]$Root, [string]$CheckedInLibrary) {
    if (-not (Test-Path -LiteralPath $CheckedInLibrary)) { throw [RefusedException]::new('WEB_RESOURCE_MISSING', "$CheckedInLibrary does not exist") }
    if (-not (Get-ComparableText ([IO.File]::ReadAllBytes($CheckedInLibrary))).Contains($FunctionName)) {
        throw [RefusedException]::new('WEB_RESOURCE_OUTDATED', "$CheckedInLibrary does not contain $FunctionName")
    }
    $strict = [Text.UTF8Encoding]::new($false, $true)
    $planned = [System.Collections.Generic.List[object]]::new()
    foreach ($id in $Targets.Keys) {
        foreach ($suffix in '', '_managed') {
            $name = "{$id}$suffix.xml"
            $path = Join-Path $Root $name
            if (-not (Test-Path -LiteralPath $path)) { throw [RefusedException]::new('FORM_NOT_FOUND', "'$($Targets[$id])': $path does not exist") }
            $bytes = [IO.File]::ReadAllBytes($path)
            $bom = if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) { 3 } else { 0 }
            try {
                $text = $strict.GetString($bytes, $bom, $bytes.Length - $bom)
                $result = Add-BaseDateLockToFormXml $text $id
            }
            catch [RefusedException] { throw [RefusedException]::new($_.Exception.Code, "'$($Targets[$id])' ($name): $($_.Exception.Message)") }
            if (-not $result.Changed) { Write-Ok "$name complete"; continue }
            Write-Plan "${name}: add $($result.Added -join ' and ')"
            $newBytes = [byte[]](@($bytes | Select-Object -First $bom) + @($strict.GetBytes($result.Xml)))
            $planned.Add([pscustomobject]@{ Name = $name; Path = $path; Before = $bytes; After = $newBytes })
        }
    }
    foreach ($p in $planned) {
        if (-not [System.Linq.Enumerable]::SequenceEqual([byte[]][IO.File]::ReadAllBytes($p.Path), [byte[]]$p.Before)) {
            throw [RefusedException]::new('FORM_CHANGED', "$($p.Name) changed between the scan and its write; re-run")
        }
    }
    foreach ($p in $planned) { [IO.File]::WriteAllBytes($p.Path, $p.After); Write-Ok "$($p.Name) written" }
    return $planned.Count
}

# ============================================================================
# Live modes. Each returns the exit code; a refusal throws [RefusedException] before any write.
# Invoke-Dv is the only way out (-SelfTest replaces it with a simulated environment).
# ============================================================================

function Invoke-Dv {
    param([string]$Endpoint, [string]$Method = 'GET', [object]$Body = $null, [switch]$AllowNotFound)
    $headers = @{
        Authorization      = "Bearer $script:Token"
        'OData-MaxVersion' = '4.0'
        'OData-Version'    = '4.0'
        Accept             = 'application/json'
        'Content-Type'     = 'application/json; charset=utf-8'
    }
    $params = @{ Uri = "$script:BaseUrl/api/data/v9.2/$Endpoint"; Method = $Method; Headers = $headers }
    if ($null -ne $Body) { $params.Body = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 10)) }
    try { return Invoke-RestMethod @params }
    catch {
        if ($AllowNotFound -and $_.Exception.Response.StatusCode.value__ -eq 404) { return $null }
        $detail = $_.Exception.Message
        if ($_.ErrorDetails.Message) {
            $err = $_.ErrorDetails.Message | ConvertFrom-Json -ErrorAction SilentlyContinue
            if ($err.error.message) { $detail = $err.error.message }
        }
        throw "API error ($Method $Endpoint): $detail"
    }
}

function Get-FormXmlNow([string]$FormId) { return [string](Invoke-Dv "systemforms($FormId)?`$select=formxml").formxml }

function Publish-EventTable {
    Invoke-Dv 'PublishXml' 'POST' @{ ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" } | Out-Null
}

function Get-TargetForm([string]$FormId) {
    $form = Invoke-Dv "systemforms($FormId)?`$select=formid,name,formxml,ismanaged,objecttypecode" -AllowNotFound
    if ($null -eq $form -or $form.objecttypecode -ne $Table) { return $null }
    return $form
}

function Get-WebResourceRows { return , @((Invoke-Dv "webresourceset?`$select=webresourceid,content&`$filter=name eq '$Library'").value) }

function Invoke-VerifyMode([string]$CheckedInLibrary) {
    $gaps = [System.Collections.Generic.List[string]]::new()
    $rows = Get-WebResourceRows
    $problem = Get-WebResourceProblem $rows
    if ($problem) { $gaps.Add($problem.Detail) }
    elseif ((Get-ComparableText ([Convert]::FromBase64String([string]$rows[0].content))) -cne (Get-ComparableText ([IO.File]::ReadAllBytes($CheckedInLibrary)))) {
        $gaps.Add("web resource $Library differs from the checked-in $CheckedInLibrary (deploy it, then publish)")
    }
    foreach ($id in $Targets.Keys) {
        $form = Get-TargetForm $id
        if (-not $form) { $gaps.Add("'$($Targets[$id])' ($id) is not in the environment"); continue }
        foreach ($g in (Get-FormGaps $form.formxml)) { $gaps.Add("'$($form.name)' ($id): $g") }
    }
    $others = @((Invoke-Dv "systemforms?`$select=formid,name,type,formxml&`$filter=objecttypecode eq '$Table' and (type eq 2 or type eq 7)").value)
    foreach ($form in $others) {
        $id = ([string]$form.formid).ToLowerInvariant()
        if ($Targets.Contains($id) -or -not (Test-ShowsColumn $form.formxml)) { continue }
        foreach ($g in (Get-FormGaps $form.formxml)) { $gaps.Add("'$($form.name)' ($id, type $($form.type)) shows $Column without the lock: $g") }
    }
    Write-Host ''
    if ($gaps.Count -eq 0) { Write-Host 'VERIFY PASS' -ForegroundColor Green; return 0 }
    foreach ($g in $gaps) { Write-Host "   GAP   $g" -ForegroundColor Red }
    Write-Host "VERIFY FAIL: $($gaps.Count) gap(s)." -ForegroundColor Red
    return 1
}

function Invoke-ApplyMode([bool]$Write, [string]$Snapshots) {
    $problem = Get-WebResourceProblem (Get-WebResourceRows)
    if ($problem) { throw [RefusedException]::new($problem.Code, $problem.Detail) }
    Write-Ok "web resource $Library present, with $FunctionName"

    $planned = [System.Collections.Generic.List[object]]::new()
    foreach ($id in $Targets.Keys) {
        Write-Step "'$($Targets[$id])' ($id)"
        $form = Get-TargetForm $id
        if (-not $form) { throw [RefusedException]::new('FORM_NOT_FOUND', "'$($Targets[$id])' ($id) is not an $Table form of this environment") }
        $gaps = Get-FormGaps $form.formxml
        if ($gaps.Count -eq 0) { Write-Ok 'complete'; continue }
        foreach ($g in $gaps) { Write-Plan $g }
        if ($form.ismanaged) { throw [RefusedException]::new('MANAGED_FORM', "'$($form.name)' ($id) is managed; change it in its owning solution") }
        try { $result = Add-BaseDateLockToFormXml $form.formxml $id }
        catch [RefusedException] { throw [RefusedException]::new($_.Exception.Code, "'$($form.name)' ($id): $($_.Exception.Message)") }
        Write-Plan "add $($result.Added -join ' and '); everything else kept"
        $planned.Add([pscustomobject]@{ FormId = $id; Name = [string]$form.name; Before = [string]$form.formxml; After = $result.Xml })
    }
    if ($planned.Count -eq 0) { Write-Host "`nNothing to do." -ForegroundColor Green; return 0 }
    if (-not $Write) { Write-Host "`nDRY RUN: $($planned.Count) form(s) would change. Re-run with -Apply." -ForegroundColor Cyan; return 0 }

    Write-Step 'Apply'
    New-Item -ItemType Directory -Force -Path $Snapshots | Out-Null
    $snapshotPath = Join-Path $Snapshots ('event-base-date-lock-snapshot-{0}.json' -f (Get-Date -Format 'yyyyMMddHHmmssfff'))
    $saveSnapshot = {
        @{
            environment = $script:BaseUrl
            forms       = @($planned | ForEach-Object { @{ formid = $_.FormId; name = $_.Name; before = $_.Before; after = $_.After } })
        } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $snapshotPath -Encoding UTF8
    }
    & $saveSnapshot
    Write-Ok "snapshot: $snapshotPath (restore with -RestoreFrom)"
    foreach ($p in $planned) {
        if ((Get-FormXmlNow $p.FormId) -cne $p.Before) { throw [RefusedException]::new('FORM_CHANGED', "'$($p.Name)' ($($p.FormId)) changed between the scan and its write; re-run") }
    }
    foreach ($p in $planned) {
        Invoke-Dv "systemforms($($p.FormId))" 'PATCH' @{ formxml = $p.After } | Out-Null
        Write-Ok "'$($p.Name)' written"
    }
    # Publish BEFORE the read-back: a systemforms GET returns the PUBLISHED form XML.
    Publish-EventTable
    Write-Ok "published $Table"
    foreach ($p in $planned) {
        $back = Get-FormXmlNow $p.FormId
        if ((Get-FormGaps $back).Count -gt 0) { throw "'$($p.Name)' ($($p.FormId)): the read-back is incomplete. Restore with -RestoreFrom '$snapshotPath'." }
        $p.After = $back   # Dataverse may normalise on save; -RestoreFrom compares with the stored text.
    }
    & $saveSnapshot
    Write-Host "`nAPPLIED: $($planned.Count) form(s). Now run -Verify." -ForegroundColor Green
    return 0
}

function Invoke-RestoreMode([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { throw [RefusedException]::new('SNAPSHOT_MISSING', "snapshot '$Path' does not exist") }
    $snapshot = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    if (-not $snapshot.environment -or "$($snapshot.environment)".TrimEnd('/') -ne $script:BaseUrl) {
        throw [RefusedException]::new('SNAPSHOT_ENVIRONMENT', "snapshot '$Path' was taken in '$($snapshot.environment)', not in $script:BaseUrl")
    }
    $restore = [System.Collections.Generic.List[object]]::new()
    foreach ($f in @($snapshot.forms)) {
        $now = Get-FormXmlNow $f.formid
        if ($now -ceq $f.before) { Write-Ok "'$($f.name)' still holds its 'before' XML - skipped"; continue }
        if ($now -cne $f.after) { throw [RefusedException]::new('FORM_CHANGED', "'$($f.name)' changed after the apply; restore it by hand from the snapshot") }
        $restore.Add($f)
    }
    if ($restore.Count -eq 0) { Write-Host "`nNothing to restore." -ForegroundColor Green; return 0 }
    foreach ($f in $restore) { Invoke-Dv "systemforms($($f.formid))" 'PATCH' @{ formxml = [string]$f.before } | Out-Null; Write-Ok "'$($f.name)' restored" }
    Publish-EventTable
    Write-Ok "published $Table"
    return 0
}

# ============================================================================
# -SelfTest (offline)
# ============================================================================

function Invoke-SelfTest {
    $failures = [System.Collections.Generic.List[string]]::new()
    $count = @{ N = 0 }
    function Assert-True([bool]$Condition, [string]$Name) {
        $count.N++
        if ($Condition) { Write-Host "   pass  $Name" -ForegroundColor Green } else { $failures.Add($Name); Write-Host "   FAIL  $Name" -ForegroundColor Red }
    }
    function Get-Refusal([scriptblock]$Action) {
        try { & $Action *> $null; return '' }
        catch [RefusedException] { return $_.Exception.Code }
        catch { return "UNEXPECTED: $($_.Exception.Message)" }
    }
    # One form's checks as a whole: a rule that makes the transform throw fails the named case, not the run.
    function Invoke-Case([string]$Name, [scriptblock]$Checks) {
        try { & $Checks }
        catch { Assert-True $false "${Name}: threw $($_.Exception.Message)" }
    }

    $id = '00000000-0000-0000-0000-000000000405'
    $otherHandler = '<Handler functionName="X.onLoad" libraryName="x.js" handlerUniqueId="{11111111-1111-1111-1111-111111111111}" enabled="true" parameters="{&quot;a&quot;:&quot;/&gt;&quot;}" passExecutionContext="true" />'
    $ownLibrary = "<Library name=""$Library"" libraryUniqueId=""{22222222-2222-2222-2222-222222222222}"" />"
    $sidePaneHandler = "<Handler functionName=""Spaarke.EventSidePaneForm.onLoad"" libraryName=""$Library"" handlerUniqueId=""{33333333-3333-3333-3333-333333333333}"" enabled=""true"" parameters="""" passExecutionContext=""true"" />"
    $xLibrary = '<Library name="x.js" libraryUniqueId="{44444444-4444-4444-4444-444444444444}" />'
    $onSave = '<event name="onsave" application="false" active="false"><Handlers>' + $otherHandler + '</Handlers></event>'
    function New-Events([string]$Inner) { "<events><event name=""onload"" application=""false"" active=""false"">$Inner</event></events>" }
    $events = New-Events "<Handlers>$otherHandler</Handlers>"
    $libraries = "<formLibraries>$xLibrary</formLibraries>"
    $body = '<tabs><tab name="general"><columns><column><sections><section name="s"><rows><row><cell id="{c1}">' +
    '<control id="sprk_basedate" datafieldname="sprk_basedate" /><events><event name="onchange"><Handlers><Handler functionName="X.onChange" libraryName="x.js" /></Handlers></event></events>' +
    '</cell></row></rows></section></sections></column></columns></tab></tabs>'
    function New-Form([string]$Rest) { "<form>$body$Rest</form>" }

    # One element per line, CRLF, wrapped like a solution source file.
    function ConvertTo-SourceShape([string]$FormXml) {
        $doc = [System.Xml.XmlDocument]::new()
        $doc.LoadXml("<forms><systemform><formid>{$id}</formid>$FormXml<IsCustomizable>1</IsCustomizable></systemform></forms>")
        $settings = [System.Xml.XmlWriterSettings]::new()
        $settings.Indent = $true; $settings.NewLineChars = "`r`n"; $settings.OmitXmlDeclaration = $true
        $text = [System.Text.StringBuilder]::new()
        $writer = [System.Xml.XmlWriter]::Create($text, $settings)
        $doc.Save($writer); $writer.Dispose()
        # XmlWriter spells an empty element "<X />", as the solution export does.
        return $text.ToString()
    }

    $shapes = [ordered]@{
        'library there (formLibraries before events)'   = @{ X = (New-Form "<formLibraries>$ownLibrary</formLibraries>$(New-Events "<Handlers>$sidePaneHandler</Handlers>")"); Added = 'handler' }
        'library there (events before formLibraries)'   = @{ X = (New-Form "$events<formLibraries>$xLibrary$ownLibrary</formLibraries>"); Added = 'handler' }
        'library not there (events before formLibraries)' = @{ X = (New-Form "$events$libraries"); Added = 'library,handler' }
        'library not there (formLibraries before events)' = @{ X = (New-Form "$libraries$events"); Added = 'library,handler' }
        'no onload event'                               = @{ X = (New-Form "<events>$onSave</events>$libraries"); Added = 'library,handler' }
        'no events element'                             = @{ X = (New-Form $libraries); Added = 'library,handler' }
        'no formLibraries element'                      = @{ X = (New-Form $events); Added = 'library,handler' }
        'onload event without Handlers'                 = @{ X = (New-Form "<events><event name=""onload"" application=""false"" active=""false"" /></events>$libraries"); Added = 'library,handler' }
        'self-closing <Handlers/>'                      = @{ X = (New-Form "$(New-Events '<Handlers/>')$libraries"); Added = 'library,handler' }
        'self-closing containers'                       = @{ X = (New-Form '<events /><formLibraries />'); Added = 'library,handler' }
    }

    Write-Step 'Form shapes (one-line live formxml, and one element per line as in the solution source)'
    foreach ($shape in $shapes.Keys) {
        foreach ($layout in 'live', 'source') {
            $name = "$shape [$layout]"
            Invoke-Case $name {
                $original = if ($layout -eq 'live') { $shapes[$shape].X } else { ConvertTo-SourceShape $shapes[$shape].X }
                Assert-True ((Get-FormGaps $original).Count -gt 0) "${name}: the original reports gaps"
                $r = Add-BaseDateLockToFormXml $original $id
                Assert-True ($r.Changed -and ($r.Added -join ',') -eq $shapes[$shape].Added) "${name}: adds $($shapes[$shape].Added)"
                Assert-True ((Get-FormGaps $r.Xml).Count -eq 0) "${name}: the result is complete"
                $before = Get-FormElement (ConvertTo-XmlDoc $original)
                $after = Get-FormElement (ConvertTo-XmlDoc $r.Xml)
                $hBefore = @($before.SelectNodes('events/event/Handlers/Handler') | ForEach-Object { $_.OuterXml })
                $hAfter = @($after.SelectNodes('events/event/Handlers/Handler') | ForEach-Object { $_.OuterXml })
                Assert-True ($hAfter.Count -eq $hBefore.Count + 1 -and @($hBefore | Where-Object { $hAfter -cnotcontains $_ }).Count -eq 0) "${name}: existing handlers identical, one added"
                $onload = @($after.SelectNodes("events/event[@name='onload']/Handlers/Handler"))
                $last = $onload[-1]
                Assert-True ($last.GetAttribute('functionName') -ceq $OnLoadHandler -and $last.GetAttribute('libraryName') -eq $Library -and
                    $last.GetAttribute('enabled') -eq 'true' -and $last.HasAttribute('parameters') -and $last.GetAttribute('parameters') -eq '' -and
                    $last.GetAttribute('passExecutionContext') -eq 'true') "${name}: our handler is last in OnLoad, with its five settings"
                $lBefore = @($before.SelectNodes('formLibraries/Library') | ForEach-Object { $_.GetAttribute('name') })
                $lAfter = @($after.SelectNodes('formLibraries/Library') | ForEach-Object { $_.GetAttribute('name') })
                $expected = if ($lBefore -contains $Library) { $lBefore } else { @($lBefore) + $Library }
                Assert-True (($lAfter -join '|') -eq ($expected -join '|')) "${name}: libraries kept in order, ours appended once"
                $again = Add-BaseDateLockToFormXml $r.Xml $id
                Assert-True (-not $again.Changed -and $again.Xml -ceq $r.Xml) "${name}: a second run changes nothing"
                Assert-True ((Add-BaseDateLockToFormXml $original $id).Xml -ceq $r.Xml) "${name}: identical XML from the same original"
                if ($layout -eq 'source') {
                    Assert-True ([regex]::Matches($r.Xml, '(?<!\r)\n').Count -eq 0) "${name}: CRLF only"
                    if ($original -notmatch '<(Handlers|formLibraries|events)\s*/>' -and $original -notmatch '<event [^>]*/>') {
                        $kept = [System.Collections.Generic.List[string]]::new([string[]]($r.Xml -split "`r`n"))
                        $extra = 0; $i = 0
                        foreach ($line in ($original -split "`r`n")) {
                            while ($i -lt $kept.Count -and $kept[$i] -cne $line) { $extra++; $i++ }
                            $i++
                        }
                        Assert-True ($i -le $kept.Count -and $extra -gt 0) "${name}: every original line is kept as it was; only lines are added"
                    }
                }
                elseif ($original -notmatch '<(Handlers|formLibraries|events)\s*/>' -and $original -notmatch '<event [^>]*/>') {
                    Assert-True ($r.Xml -notmatch '[\r\n]') "${name}: a one-line form stays one line"
                }
            }
        }
    }
    Invoke-Case 'control-level events' {
        $form = Get-FormElement (ConvertTo-XmlDoc (Add-BaseDateLockToFormXml $shapes['no events element'].X $id).Xml)
        Assert-True ($form.SelectNodes('.//cell/events//Handler').Count -eq 1) 'control-level events are untouched'
        $sidePane = Add-BaseDateLockToFormXml (New-Form "$events$libraries") $id
        Assert-True ($sidePane.Xml -notmatch 'functionName="Spaarke\.EventSidePaneForm\.onLoad"') 'the side pane behaviour onLoad is not registered'
        Assert-True ((Add-BaseDateLockToFormXml (New-Form "$events$libraries") 'a').Xml -cne (Add-BaseDateLockToFormXml (New-Form "$events$libraries") 'b').Xml) 'new ids differ per form'
    }

    Write-Step 'Transform refusals'
    $done = (Add-BaseDateLockToFormXml (New-Form "$events$libraries") $id).Xml
    $ours = [regex]::Match($done, "<Handler functionName=""$([regex]::Escape($OnLoadHandler))""[^>]*/>").Value
    $bad = [ordered]@{
        'the handler twice'                       = @{ X = $done.Replace($ours, "$ours$ours"); Code = 'HANDLER_MISCONFIGURED' }
        'the handler disabled'                    = @{ X = $done.Replace($ours, $ours.Replace('enabled="true"', 'enabled="false"')); Code = 'HANDLER_MISCONFIGURED' }
        'the handler from another library'        = @{ X = $done.Replace($ours, $ours.Replace("libraryName=""$Library""", 'libraryName="x.js"')); Code = 'HANDLER_MISCONFIGURED' }
        'the handler without the execution context' = @{ X = $done.Replace($ours, $ours.Replace('passExecutionContext="true"', 'passExecutionContext="false"')); Code = 'HANDLER_MISCONFIGURED' }
        'XML that is not well formed'             = @{ X = '<form><tabs></form>'; Code = 'TRANSFORM_PARSE' }
        'XML without a form'                      = @{ X = '<savedquery />'; Code = 'TRANSFORM_PARSE' }
    }
    foreach ($case in $bad.Keys) {
        $x = $bad[$case].X
        Assert-True ((Get-Refusal { Add-BaseDateLockToFormXml $x $id }) -eq $bad[$case].Code) "refuses $case ($($bad[$case].Code))"
    }
    $original = New-Form "$events$libraries"
    $tampered = [ordered]@{
        'a changed attribute'        = $done.Replace('libraryName="x.js"', 'libraryName="y.js"')
        'a removed node'             = $done.Replace($xLibrary, '')
        'a foreign node'             = $done.Replace('</formLibraries>', '<Library name="z.js" libraryUniqueId="{5}" /></formLibraries>')
        'a second copy of a library' = $done.Replace('</formLibraries>', "$ownLibrary</formLibraries>")
        'changed text'               = $done.Replace('<form>', '<form>text')
    }
    foreach ($case in $tampered.Keys) { Assert-True ((Test-OnlyOurNodesAdded $original $tampered[$case]).Count -gt 0) "parsed comparison rejects $case" }
    Assert-True ((Test-OnlyOurNodesAdded $original $done).Count -eq 0) 'parsed comparison accepts the transform'
    # The transform applies both checks to its own result: an insertion gone wrong (simulated here) is refused.
    $format = ${function:Format-Element}
    $faults = @(
        @{ Name = 'adds a node that is not ours'; Spoil = { param($t) "<Foreign />$t" } }
        @{ Name = 'is not well formed'; Spoil = { param($t) "<$t" } }
        @{ Name = 'is incomplete'; Spoil = { param($t) $t.Replace('enabled="true"', 'enabled="false"') } }
    )
    foreach ($fault in $faults) {
        $code = & {
            function Format-Element($Element, [string]$Indent, [string]$NewLine) { & $fault.Spoil (& $format $Element $Indent $NewLine) }
            Get-Refusal { Add-BaseDateLockToFormXml $original $id }
        }
        Assert-True ($code -eq 'TRANSFORM_PARSE') "the transform refuses its own result when it $($fault.Name)"
    }

    Write-Step 'Which forms show the column'
    Assert-True (Test-ShowsColumn (New-Form '')) 'a control bound to sprk_basedate shows it'
    Assert-True (Test-ShowsColumn '<form><controlDescriptions><controlDescription><customControl><parameters><value>sprk_basedate</value></parameters></customControl></controlDescription></controlDescriptions></form>') 'a custom control parameter bound to sprk_basedate shows it'
    Assert-True (-not (Test-ShowsColumn '<form><control datafieldname="sprk_duedate" /><customControl><parameters><value static="true">sprk_basedate</value></parameters></customControl></form>')) 'another column, or a static value, does not'

    Write-Step 'Every live mode against a simulated environment'
    $work = Join-Path ([IO.Path]::GetTempPath()) "base-date-lock-selftest-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    $savedUrl = $script:BaseUrl
    $script:BaseUrl = 'https://selftest.invalid'
    $env405 = @{}
    function ConvertTo-Content([string]$Text) { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Text)) }
    $libraryText = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($LibraryPath))
    function Reset-Environment {
        $env405.Writes = [System.Collections.Generic.List[string]]::new()
        # The environment holds the other line ends than the checkout.
        $otherEnds = if ($libraryText.Contains("`r`n")) { $libraryText.Replace("`r`n", "`n") } else { $libraryText.Replace("`n", "`r`n") }
        $env405.Web = @(@{ webresourceid = 'w'; content = (ConvertTo-Content $otherEnds) })
        $env405.ChangeOnSecondRead = ''
        $env405.Reads = @{}
        $env405.Forms = [ordered]@{}
        foreach ($formId in $Targets.Keys) {
            $env405.Forms[$formId] = @{ formid = $formId; name = $Targets[$formId]; formxml = (New-Form "$events$libraries"); ismanaged = $false; objecttypecode = $Table; type = 2 }
        }
    }
    # Shadows the script's Invoke-Dv for everything called from here (PowerShell scoping).
    function Invoke-Dv {
        param([string]$Endpoint, [string]$Method = 'GET', [object]$Body = $null, [switch]$AllowNotFound)
        if ($Method -ne 'GET') {
            $env405.Writes.Add("$Method $Endpoint")
            if ($Method -eq 'PATCH') { $env405.Forms[[regex]::Match($Endpoint, '\(([^)]+)\)').Groups[1].Value].formxml = $Body.formxml }
            return
        }
        if ($Endpoint.StartsWith('webresourceset')) { return @{ value = $env405.Web } }
        if ($Endpoint.StartsWith('systemforms?')) { return @{ value = @($env405.Forms.Values | ForEach-Object { $_.Clone() }) } }
        $formId = [regex]::Match($Endpoint, '\(([^)]+)\)').Groups[1].Value
        if (-not $env405.Forms.Contains($formId)) { if ($AllowNotFound) { return $null } else { throw "no form $formId" } }
        $env405.Reads[$formId] = 1 + [int]$env405.Reads[$formId]
        $copy = $env405.Forms[$formId].Clone()
        if ($formId -eq $env405.ChangeOnSecondRead -and $env405.Reads[$formId] -gt 1) { $copy.formxml += ' ' }
        return $copy
    }
    function Get-Code([scriptblock]$Action) { try { return "$(& $Action 6> $null)" } catch [RefusedException] { return $_.Exception.Code } catch { return "UNEXPECTED: $($_.Exception.Message)" } }
    $ids = @($Targets.Keys)
    try {
        Invoke-Case 'live modes' {
            Reset-Environment
            Assert-True ((Get-Code { Invoke-ApplyMode $false $work }) -eq '0' -and $env405.Writes.Count -eq 0) 'dry run: exit 0, writes nothing'
            Assert-True ((Get-Code { Invoke-VerifyMode $LibraryPath }) -eq '1') 'verify fails before the apply'
            $code = Get-Code { Invoke-ApplyMode $true $work }
            Assert-True ($code -eq '0' -and @($env405.Writes | Where-Object { $_ -like 'PATCH *' }).Count -eq 4 -and $env405.Writes[-1] -eq 'POST PublishXml') 'apply: writes the four forms, then publishes'
            Assert-True ((Get-Code { Invoke-VerifyMode $LibraryPath }) -eq '0') 'verify passes after the apply (web resource with other line ends)'
            $env405.Writes.Clear()
            Assert-True ((Get-Code { Invoke-ApplyMode $true $work }) -eq '0' -and $env405.Writes.Count -eq 0) 'a second apply writes nothing'

            $snapshot = @(Get-ChildItem -LiteralPath $work -Filter '*.json')[0].FullName
            $env405.Writes.Clear()
            $script:BaseUrl = 'https://other.invalid'
            Assert-True ((Get-Code { Invoke-RestoreMode $snapshot }) -eq 'SNAPSHOT_ENVIRONMENT' -and $env405.Writes.Count -eq 0) 'restore refuses another environment'
            $script:BaseUrl = 'https://selftest.invalid'
            Assert-True ((Get-Code { Invoke-RestoreMode (Join-Path $work 'none.json') }) -eq 'SNAPSHOT_MISSING') 'restore refuses a missing snapshot'
            $applied = $env405.Forms[$ids[3]].formxml
            $env405.Forms[$ids[3]].formxml = "$applied "
            Assert-True ((Get-Code { Invoke-RestoreMode $snapshot }) -eq 'FORM_CHANGED' -and $env405.Writes.Count -eq 0) 'restore refuses a form changed after the apply, writing nothing'
            $env405.Forms[$ids[3]].formxml = New-Form "$events$libraries"
            Assert-True ((Get-Code { Invoke-RestoreMode $snapshot }) -eq '0' -and @($env405.Writes | Where-Object { $_ -like 'PATCH *' }).Count -eq 3) 'restore skips a form still holding its before XML and restores the rest'
            Assert-True (@($ids | Where-Object { $env405.Forms[$_].formxml -cne (New-Form "$events$libraries") }).Count -eq 0) 'restore puts the before XML back'
        }

        $refusals = [ordered]@{
            'a form that is not there'        = @{ Code = 'FORM_NOT_FOUND'; Set = { $env405.Forms.Remove($ids[3]) } }
            'a form of another table'         = @{ Code = 'FORM_NOT_FOUND'; Set = { $env405.Forms[$ids[3]].objecttypecode = 'sprk_todo' } }
            'a managed form to change'        = @{ Code = 'MANAGED_FORM'; Set = { $env405.Forms[$ids[3]].ismanaged = $true } }
            'a misconfigured handler'         = @{ Code = 'HANDLER_MISCONFIGURED'; Set = { $env405.Forms[$ids[3]].formxml = $bad['the handler disabled'].X } }
            'a missing web resource'          = @{ Code = 'WEB_RESOURCE_MISSING'; Set = { $env405.Web = @() } }
            'a web resource without the function' = @{ Code = 'WEB_RESOURCE_OUTDATED'; Set = { $env405.Web = @(@{ content = (ConvertTo-Content 'var x;') }) } }
            'a form changed before its write' = @{ Code = 'FORM_CHANGED'; Set = { $env405.ChangeOnSecondRead = $ids[3] } }
        }
        foreach ($case in $refusals.Keys) {
            Invoke-Case $case {
                Reset-Environment
                & $refusals[$case].Set
                Assert-True ((Get-Code { Invoke-ApplyMode $true $work }) -eq $refusals[$case].Code -and $env405.Writes.Count -eq 0) "apply refuses $case ($($refusals[$case].Code)), writing nothing"
            }
        }

        Invoke-Case 'verify' {
            Reset-Environment
            foreach ($formId in $ids) { $env405.Forms[$formId].formxml = $done }
            $env405.Forms[$ids[0]].ismanaged = $true
            Assert-True ((Get-Code { Invoke-ApplyMode $true $work }) -eq '0' -and $env405.Writes.Count -eq 0) 'a complete managed form needs nothing'
            $env405.Forms['99999999-9999-9999-9999-999999999999'] = @{ formid = '99999999-9999-9999-9999-999999999999'; name = 'Another form'; formxml = '<form />'; type = 7; objecttypecode = $Table }
            Assert-True ((Get-Code { Invoke-VerifyMode $LibraryPath }) -eq '0') 'verify passes when another form does not show the column'
            $env405.Forms['99999999-9999-9999-9999-999999999999'].formxml = New-Form "$events$libraries"
            $output = Invoke-VerifyMode $LibraryPath 6>&1
            Assert-True ($output[-1] -eq 1 -and ($output -join "`n") -match "'Another form'") 'verify fails, naming another form that shows the column without the handler'
            $env405.Forms.Remove('99999999-9999-9999-9999-999999999999')
            $env405.Web = @(@{ content = (ConvertTo-Content "$libraryText // changed") })
            Assert-True ((Get-Code { Invoke-VerifyMode $LibraryPath }) -eq '1') 'verify fails when the web resource differs from the checked-in file'
            Reset-Environment
            foreach ($formId in $ids) { $env405.Forms[$formId].formxml = $done }
            $env405.Forms.Remove($ids[2])
            Assert-True ((Get-Code { Invoke-VerifyMode $LibraryPath }) -eq '1') 'verify fails when a target form is not there'
        }

        Write-Step 'Solution source'
        Invoke-Case 'source files' {
            $copy = Join-Path $work 'source'
            New-Item -ItemType Directory -Force -Path $copy | Out-Null
            $names = @($Targets.Keys | ForEach-Object { "{$_}.xml"; "{$_}_managed.xml" })
            $complete = @($names | Where-Object {
                    $path = Join-Path $SourceRoot $_
                    (Test-Path -LiteralPath $path) -and (Get-FormGaps (Get-Content -LiteralPath $path -Raw)).Count -eq 0
                })
            Assert-True ($complete.Count -eq 8) "the eight repository files are complete ($($complete.Count) of 8)"
            # The repository files with this script's lines taken out again stand in for the files as they were.
            $librarySuffix = [regex]::Escape("<Library name=""$Library""")
            foreach ($name in $names) {
                $bytes = [IO.File]::ReadAllBytes((Join-Path $SourceRoot $name))
                $text = [Text.Encoding]::UTF8.GetString($bytes)
                $formId = $name.Substring(1, 36)
                $text = [regex]::Replace($text, "[ \t]*<Handler [^>]*$([regex]::Escape((New-StableGuid "$formId|onload")))[^>]*/>\r?\n", '')
                $text = [regex]::Replace($text, "[ \t]*$librarySuffix libraryUniqueId=""$([regex]::Escape((New-StableGuid "$formId|library")))"" />\r?\n", '')
                [IO.File]::WriteAllBytes((Join-Path $copy $name), [Text.Encoding]::UTF8.GetBytes($text))
            }
            $missing = Join-Path $copy $names[-1]
            $held = [IO.File]::ReadAllBytes($missing)
            $first = [IO.File]::ReadAllBytes((Join-Path $copy $names[0]))
            Remove-Item -LiteralPath $missing
            Assert-True ((Get-Code { Update-SourceForms $copy $LibraryPath }) -eq 'FORM_NOT_FOUND' -and
                [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $copy $names[0]))) -ceq [Convert]::ToBase64String($first)) '-UpdateSource refuses a missing file, writing nothing'
            [IO.File]::WriteAllBytes($missing, $held)
            Assert-True ((Get-Code { Update-SourceForms $copy (Join-Path $copy 'no-library.js') }) -eq 'WEB_RESOURCE_MISSING') '-UpdateSource refuses without the checked-in web resource'
            # A file edited after its scan (simulated at the PLAN lines, each written after that file was read).
            $edited = Join-Path $copy $names[0]
            $second = [IO.File]::ReadAllBytes((Join-Path $copy $names[1]))
            $code = & {
                function Write-Plan([string]$Text) { [IO.File]::WriteAllBytes($edited, [byte[]](@($first) + 32)) }
                Get-Code { Update-SourceForms $copy $LibraryPath }
            }
            Assert-True ($code -eq 'FORM_CHANGED' -and
                [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $copy $names[1]))) -ceq [Convert]::ToBase64String($second)) '-UpdateSource refuses a file changed before its write, writing nothing'
            [IO.File]::WriteAllBytes($edited, $first)
            Assert-True ((Get-Code { Update-SourceForms $copy $LibraryPath }) -eq '8') '-UpdateSource writes the eight files'
            $different = @($names | Where-Object {
                    [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $copy $_))) -cne [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $SourceRoot $_)))
                })
            Assert-True ($different.Count -eq 0) '-UpdateSource reproduces the repository files byte for byte'
            Assert-True ((Get-Code { Update-SourceForms $copy $LibraryPath }) -eq '0') '-UpdateSource a second time has nothing to do'
        }
        Invoke-Case 'other repository forms' {
            $formRoot = Split-Path -Parent $SourceRoot
            $unlocked = @(foreach ($folder in 'main', 'quickCreate') {
                    Get-ChildItem -LiteralPath (Join-Path $formRoot $folder) -Filter '*.xml' | Where-Object {
                        $xml = Get-Content -LiteralPath $_.FullName -Raw
                        (Test-ShowsColumn $xml) -and (Get-FormGaps $xml).Count -gt 0
                    } | ForEach-Object { $_.Name }
                })
            Assert-True ($unlocked.Count -eq 0) "no main or quick create form in the repository shows the column without the handler $($unlocked -join ', ')"
            Assert-True ((Get-ComparableText ([IO.File]::ReadAllBytes($LibraryPath))).Contains("ns.$FunctionName = function")) "the checked-in library declares $OnLoadHandler"
        }
    }
    finally {
        $script:BaseUrl = $savedUrl
        Remove-Item -LiteralPath $work -Recurse -Force
    }

    Write-Host ''
    if ($failures.Count -eq 0) { Write-Host "SELF-TEST PASS: $($count.N) check(s)." -ForegroundColor Green; return 0 }
    Write-Host "SELF-TEST FAIL: $($failures.Count) of $($count.N) check(s): $($failures -join '; ')" -ForegroundColor Red
    return 1
}

# ============================================================================
# Start
# ============================================================================

$script:BaseUrl = $EnvironmentUrl.TrimEnd('/')
$script:Token = $null

try {
    if ($SelfTest) { exit (Invoke-SelfTest) }

    if ($UpdateSource) {
        Write-Host "Register-EventBaseDateLockOnForms  mode: UPDATE SOURCE (offline)  folder: $SourceRoot"
        $written = Update-SourceForms $SourceRoot $LibraryPath
        Write-Host $(if ($written -eq 0) { "`nNothing to do." } else { "`n$written file(s) written." }) -ForegroundColor Green
        exit 0
    }

    $modeText = if ($Verify) { 'VERIFY (read-only)' } elseif ($Apply) { 'APPLY' } elseif ($RestoreFrom) { "RESTORE from $RestoreFrom" } else { 'DRY RUN (no writes)' }
    Write-Host "Register-EventBaseDateLockOnForms  env: $script:BaseUrl  mode: $modeText"
    $tokenResult = az account get-access-token --resource $script:BaseUrl --query accessToken -o tsv 2>&1
    if ($LASTEXITCODE -ne 0 -or -not $tokenResult) { throw "No Dataverse token for $script:BaseUrl ($tokenResult). Run 'az login' first." }
    $script:Token = "$tokenResult".Trim()

    if ($Verify) { exit (Invoke-VerifyMode $LibraryPath) }
    if ($RestoreFrom) { exit (Invoke-RestoreMode $RestoreFrom) }
    exit (Invoke-ApplyMode $Apply.IsPresent $SnapshotDir)
}
catch [RefusedException] {
    if ($Verify) { Write-Host "`nVERIFY FAIL: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
    Write-Host ''
    Write-Host "REFUSED ($($_.Exception.Code)): $($_.Exception.Message)" -ForegroundColor Red
    Write-Host 'Nothing was written.' -ForegroundColor Red
    exit 2
}
catch {
    if ($Verify) { Write-Host "`nVERIFY FAIL: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
    throw
}
