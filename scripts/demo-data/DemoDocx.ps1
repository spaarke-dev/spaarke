# DemoDocx.ps1 - turns a demo document's Markdown source into a real Word file (.docx), with no Office and no module.
#
# Dot-sourced by scripts/Load-DemoSampleData.ps1 (-Files) and its tests. Pure: text in, bytes out. The content of every
# demo document lives in git as Markdown (scripts/demo-data/documents/*.md) so a change is reviewed as a text diff;
# the loader converts it at upload time, so the stamp gets a .docx that the viewer, Compose and Document
# Intelligence all handle like a user's own file.
#
# Supported Markdown (all the demo sources use): '# ' to '### ' headings, paragraphs, '- ' / '* ' bullets,
# '1. ' numbered lines (kept as typed text), '**bold**', '---' (an empty paragraph), and a first line of HTML
# (the "SAMPLE DATA" banner) which becomes a small grey paragraph. Anything else is written as plain text.

function ConvertTo-DemoXmlText {
    param([AllowEmptyString()][string]$Text)
    return [System.Security.SecurityElement]::Escape($Text)
}

function ConvertTo-DemoDocxRuns {
    <# One paragraph's text -> <w:r> runs, honouring **bold**. #>
    param([AllowEmptyString()][string]$Text, [switch]$AllBold, [string]$Size, [string]$Color)
    $rPrBase = ''
    if ($Size) { $rPrBase += "<w:sz w:val=`"$Size`"/>" }
    if ($Color) { $rPrBase += "<w:color w:val=`"$Color`"/>" }
    $parts = [regex]::Split($Text, '(\*\*[^*]+\*\*)')
    $sb = [System.Text.StringBuilder]::new()
    foreach ($p in $parts) {
        if ($p -eq '') { continue }
        $bold = $AllBold.IsPresent
        $t = $p
        if ($p -match '^\*\*(.+)\*\*$') { $bold = $true; $t = $Matches[1] }
        $rPr = $rPrBase + $(if ($bold) { '<w:b/>' } else { '' })
        $rPrXml = if ($rPr) { "<w:rPr>$rPr</w:rPr>" } else { '' }
        [void]$sb.Append("<w:r>$rPrXml<w:t xml:space=`"preserve`">$(ConvertTo-DemoXmlText $t)</w:t></w:r>")
    }
    return $sb.ToString()
}

function ConvertTo-DemoDocxBodyXml {
    <# Markdown text -> the <w:body> paragraphs. #>
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Markdown)
    $sb = [System.Text.StringBuilder]::new()
    $para = [System.Collections.Generic.List[string]]::new()
    $flush = {
        if ($para.Count) {
            [void]$sb.Append("<w:p>$(ConvertTo-DemoDocxRuns ($para -join ' '))</w:p>")
            $para.Clear()
        }
    }
    foreach ($raw in ($Markdown -split "`r?`n")) {
        $line = $raw.TrimEnd()
        if ($line -match '^\s*$') { & $flush; continue }
        if ($line -match '^\s*<[^>]+>(.*?)</[^>]+>\s*$') {
            & $flush
            [void]$sb.Append("<w:p>$(ConvertTo-DemoDocxRuns $Matches[1] -Size '16' -Color '888888')</w:p>")
            continue
        }
        if ($line -match '^(#{1,3})\s+(.+)$') {
            & $flush
            $level = $Matches[1].Length
            $text = $Matches[2] -replace '\*\*', ''
            [void]$sb.Append("<w:p><w:pPr><w:pStyle w:val=`"Heading$level`"/></w:pPr>$(ConvertTo-DemoDocxRuns $text)</w:p>")
            continue
        }
        if ($line -match '^\s*(-{3,}|\*{3,})\s*$') { & $flush; [void]$sb.Append('<w:p/>'); continue }
        if ($line -match '^\s*[-*]\s+(.+)$') {
            & $flush
            [void]$sb.Append("<w:p><w:pPr><w:pStyle w:val=`"ListBullet`"/></w:pPr>$(ConvertTo-DemoDocxRuns $Matches[1])</w:p>")
            continue
        }
        if ($line -match '^\s*\d+[.)]\s+') { & $flush; [void]$sb.Append("<w:p>$(ConvertTo-DemoDocxRuns $line.Trim())</w:p>"); continue }
        $para.Add($line.Trim())
    }
    & $flush
    return $sb.ToString()
}

function Get-DemoDocxStylesXml {
    $w = 'http://schemas.openxmlformats.org/wordprocessingml/2006/main'
    $heading = {
        param($n, $size)
        "<w:style w:type=`"paragraph`" w:styleId=`"Heading$n`"><w:name w:val=`"heading $n`"/><w:basedOn w:val=`"Normal`"/><w:next w:val=`"Normal`"/><w:qFormat/>" +
        "<w:pPr><w:keepNext/><w:spacing w:before=`"240`" w:after=`"80`"/><w:outlineLvl w:val=`"$($n - 1)`"/></w:pPr><w:rPr><w:b/><w:sz w:val=`"$size`"/></w:rPr></w:style>"
    }
    return "<?xml version=`"1.0`" encoding=`"UTF-8`" standalone=`"yes`"?><w:styles xmlns:w=`"$w`">" +
        '<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:cs="Calibri"/><w:sz w:val="22"/></w:rPr></w:rPrDefault>' +
        '<w:pPrDefault><w:pPr><w:spacing w:after="120" w:line="264" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults>' +
        '<w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/><w:qFormat/></w:style>' +
        (& $heading 1 32) + (& $heading 2 26) + (& $heading 3 23) +
        '<w:style w:type="paragraph" w:styleId="ListBullet"><w:name w:val="List Bullet"/><w:basedOn w:val="Normal"/><w:pPr><w:ind w:left="360" w:hanging="360"/></w:pPr></w:style>' +
        '</w:styles>'
}

function ConvertTo-DemoDocxBytes {
    <#
      Markdown -> .docx bytes. -Title sets the document's core title property. Deterministic for the same input
      (fixed timestamps in the zip and core properties), so a re-run uploads identical bytes.
    #>
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Markdown, [string]$Title = '')
    $w = 'http://schemas.openxmlformats.org/wordprocessingml/2006/main'
    $parts = [ordered]@{
        '[Content_Types].xml'          = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">' +
            '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/>' +
            '<Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>' +
            '<Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/>' +
            '<Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/></Types>'
        '_rels/.rels'                  = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' +
            '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>' +
            '<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/></Relationships>'
        'docProps/core.xml'            = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" ' +
            'xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">' +
            "<dc:title>$(ConvertTo-DemoXmlText $Title)</dc:title><dc:creator>Spaarke demo data</dc:creator>" +
            '<dcterms:created xsi:type="dcterms:W3CDTF">2026-01-01T00:00:00Z</dcterms:created></cp:coreProperties>'
        'word/_rels/document.xml.rels' = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' +
            '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>'
        'word/styles.xml'              = Get-DemoDocxStylesXml
        'word/document.xml'            = "<?xml version=`"1.0`" encoding=`"UTF-8`" standalone=`"yes`"?><w:document xmlns:w=`"$w`"><w:body>" +
            (ConvertTo-DemoDocxBodyXml $Markdown) +
            '<w:sectPr><w:pgSz w:w="12240" w:h="15840"/><w:pgMar w:top="1440" w:right="1440" w:bottom="1440" w:left="1440" w:header="720" w:footer="720" w:gutter="0"/></w:sectPr></w:body></w:document>'
    }
    $ms = [System.IO.MemoryStream]::new()
    $zip = [System.IO.Compression.ZipArchive]::new($ms, [System.IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($name in $parts.Keys) {
            $entry = $zip.CreateEntry($name, [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $s = $entry.Open()
            try { $b = [Text.UTF8Encoding]::new($false).GetBytes($parts[$name]); $s.Write($b, 0, $b.Length) } finally { $s.Dispose() }
        }
    }
    finally { $zip.Dispose() }
    return $ms.ToArray()
}
