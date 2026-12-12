# DemoPdf.ps1 - a demo law-firm invoice as a PDF, with no module and no Office (demo environment plan W5).
#
# Dot-sourced by scripts/Load-DemoSampleData.ps1 (-Billing) and by the tests. Pure: it takes data and returns bytes.
#
# The invoice intake (POST /api/finance/{matters|projects}/{id}/invoice-submissions) accepts a PDF only, and the product reads it
# with its Content Understanding invoice analyzer (sprk_invoice_v2*: header fields, the "Professional Services" time table, the
# "Disbursements" table). The layout below follows the ebilling-r1 evaluation set's default template (T01 in
# projects/ebilling-r1/notes/evaluation-set/generator/layout.py: Helvetica 9, letter portrait, columns Date / Timekeeper /
# Code / Description / Hours / Rate / Amount, expenses in their own table, totals last), which that analyzer was measured on.
# The text is real PDF text (Type1 Helvetica, WinAnsi), so it has a text layer; nothing is an image.
#
# Only printable ASCII is written: any other character becomes '?', so the content stream never needs an encoding guess.

function ConvertTo-DemoPdfText {
    <# A string as a PDF literal string body: printable ASCII only, with \ ( ) escaped. #>
    param([AllowEmptyString()][string]$Text)
    $sb = New-Object System.Text.StringBuilder
    foreach ($ch in "$Text".ToCharArray()) {
        $c = [int]$ch
        if ($c -lt 32 -or $c -gt 126) { $null = $sb.Append('?'); continue }
        if ($ch -in '\', '(', ')') { $null = $sb.Append('\') }
        $null = $sb.Append($ch)
    }
    return $sb.ToString()
}

function Get-DemoPdfTextWidth {
    <# Approximate width in points of Helvetica text (average glyph 0.52 em; digits and capitals are wider). Used to wrap and right-align. #>
    param([AllowEmptyString()][string]$Text, [double]$Size)
    $w = 0.0
    foreach ($ch in "$Text".ToCharArray()) {
        # -cmatch: case-sensitive (a plain -match would count every lower-case letter as a capital).
        if ($ch -cmatch '[A-Z0-9$#%&@mw]') { $w += 0.64 } elseif ($ch -cmatch '[\s.,:;ilfjt|!''()-]') { $w += 0.30 } else { $w += 0.52 }
    }
    return $w * $Size
}

function Split-DemoPdfText {
    <# Word-wraps a string to lines no wider than -Width points at -Size. A single word longer than the width is cut. #>
    param([AllowEmptyString()][string]$Text, [double]$Width, [double]$Size)
    $lines = New-Object System.Collections.Generic.List[string]
    $current = ''
    foreach ($word in @("$Text" -split '\s+' | Where-Object { $_ })) {
        $try = if ($current) { "$current $word" } else { $word }
        if ((Get-DemoPdfTextWidth $try $Size) -le $Width) { $current = $try; continue }
        if ($current) { $lines.Add($current) }
        $current = $word
        while ((Get-DemoPdfTextWidth $current $Size) -gt $Width -and $current.Length -gt 1) {
            $cut = $current.Length - 1
            while ($cut -gt 1 -and (Get-DemoPdfTextWidth $current.Substring(0, $cut) $Size) -gt $Width) { $cut-- }
            $lines.Add($current.Substring(0, $cut))
            $current = $current.Substring($cut)
        }
    }
    if ($current -or $lines.Count -eq 0) { $lines.Add($current) }
    return , $lines.ToArray()
}

function ConvertTo-DemoPdfDocument {
    <#
      A PDF (1.4) from pages of drawing operations. -Pages is an array of pages; each page is an array of ops:
        @{ Op = 'text'; X; Y; Text; Bold = $false; Size = 9; Align = 'l' | 'r' | 'c' }
        @{ Op = 'line'; X1; Y1; X2; Y2 }
        @{ Op = 'rect'; X; Y; W; H; Gray = 0.9 }   (filled)
      Letter size (612 x 792 points), origin bottom left. Fonts: Helvetica and Helvetica-Bold. Returns byte[] (Latin-1).
    #>
    param([Parameter(Mandatory)][object[]]$Pages)
    $ci = [System.Globalization.CultureInfo]::InvariantCulture
    $f = { param([double]$v) $v.ToString('0.##', $ci) }
    $objects = New-Object System.Collections.Generic.List[string]   # object bodies, numbered from 1
    $objects.Add('<< /Type /Catalog /Pages 2 0 R >>')               # 1
    $objects.Add('')                                                 # 2 (pages; filled in below)
    $objects.Add('<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>')        # 3
    $objects.Add('<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>')   # 4
    $kids = New-Object System.Collections.Generic.List[string]
    foreach ($page in $Pages) {
        $sb = New-Object System.Text.StringBuilder
        foreach ($op in @($page)) {
            switch ($op.Op) {
                'text' {
                    $size = if ($op.Size) { [double]$op.Size } else { 9.0 }
                    $text = "$($op.Text)"
                    $x = [double]$op.X
                    $w = Get-DemoPdfTextWidth $text $size
                    if ($op.Align -eq 'r') { $x -= $w } elseif ($op.Align -eq 'c') { $x -= $w / 2 }
                    $font = if ($op.Bold) { 'F2' } else { 'F1' }
                    $null = $sb.Append("BT /$font $(& $f $size) Tf $(& $f $x) $(& $f ([double]$op.Y)) Td ($(ConvertTo-DemoPdfText $text)) Tj ET`n")
                }
                'line' { $null = $sb.Append("0.5 w $(& $f $op.X1) $(& $f $op.Y1) m $(& $f $op.X2) $(& $f $op.Y2) l S`n") }
                'rect' {
                    $g = if ($null -ne $op.Gray) { [double]$op.Gray } else { 0.9 }
                    $null = $sb.Append("q $(& $f $g) g $(& $f $op.X) $(& $f $op.Y) $(& $f $op.W) $(& $f $op.H) re f Q`n")
                }
                default { throw "Unknown PDF drawing operation '$($op.Op)'." }
            }
        }
        $content = $sb.ToString()
        $objects.Add("<< /Length $([System.Text.Encoding]::Latin1.GetByteCount($content)) >>`nstream`n$content" + "endstream")
        $contentNo = $objects.Count
        $objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents $contentNo 0 R >>")
        $kids.Add("$($objects.Count) 0 R")
    }
    $objects[1] = "<< /Type /Pages /Kids [$($kids -join ' ')] /Count $($kids.Count) >>"
    $out = New-Object System.Text.StringBuilder
    $null = $out.Append("%PDF-1.4`n")
    $offsets = New-Object System.Collections.Generic.List[int]
    for ($i = 0; $i -lt $objects.Count; $i++) {
        $offsets.Add([System.Text.Encoding]::Latin1.GetByteCount($out.ToString()))
        $null = $out.Append("$($i + 1) 0 obj`n$($objects[$i])`nendobj`n")
    }
    $xref = [System.Text.Encoding]::Latin1.GetByteCount($out.ToString())
    $null = $out.Append("xref`n0 $($objects.Count + 1)`n0000000000 65535 f `n")
    foreach ($o in $offsets) { $null = $out.Append(('{0:D10} 00000 n ' -f $o) + "`n") }
    $null = $out.Append("trailer`n<< /Size $($objects.Count + 1) /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n")
    return [System.Text.Encoding]::Latin1.GetBytes($out.ToString())
}

function Format-DemoInvoiceMoney {
    <# 1234.5 -> '$1,234.50' (US format, the evaluation set's default). #>
    param([Parameter(Mandatory)][decimal]$Amount)
    $s = [math]::Abs($Amount).ToString('#,##0.00', [System.Globalization.CultureInfo]::InvariantCulture)
    if ($Amount -lt 0) { return "(`$$s)" }
    return "`$$s"
}

function ConvertTo-DemoInvoicePdf {
    <#
      A law-firm invoice as a PDF. -Invoice is the resolved invoice (Get-DemoInvoiceDocument output):
        FirmName, FirmAddress[], InvoiceNumber, InvoiceDate, PeriodStart, PeriodEnd, ClientName, MatterName, FirmMatterReference,
        Fees[]     @{ Date; Timekeeper; Title; Code; Description; Hours; Rate; Amount }
        Expenses[] @{ Date; Code; Description; Quantity; UnitCost; Amount }
        FeesTotal, ExpensesTotal, TotalDue
      Dates are [datetime]; money and hours are [decimal]. Pages break as the tables grow; table headers repeat.
    #>
    param([Parameter(Mandatory)]$Invoice)
    $ci = [System.Globalization.CultureInfo]::InvariantCulture
    $d = { param($v) ([datetime]$v).ToString('MM/dd/yyyy', $ci) }
    $ML = 40.0; $MR = 572.0; $MB = 60.0; $top = 752.0
    $pages = New-Object System.Collections.Generic.List[object]
    $state = @{ Ops = $null; Y = 0.0 }
    $newPage = {
        $state.Ops = New-Object System.Collections.Generic.List[object]
        $pages.Add($state.Ops)
        $state.Y = $top
    }
    $text = { param($x, $y, $s, [bool]$bold = $false, [double]$size = 9, [string]$align = 'l') $state.Ops.Add(@{ Op = 'text'; X = $x; Y = $y; Text = "$s"; Bold = $bold; Size = $size; Align = $align }) }
    $hline = { param($y) $state.Ops.Add(@{ Op = 'line'; X1 = $ML; Y1 = $y; X2 = $MR; Y2 = $y }) }

    # Columns: x of the left edge, width, right-aligned?
    $feeCols = @(
        @{ Key = 'Date'; Head = 'Date'; X = 40; W = 58 }
        @{ Key = 'Timekeeper'; Head = 'Timekeeper'; X = 98; W = 92 }
        @{ Key = 'Code'; Head = 'Code'; X = 190; W = 50 }
        @{ Key = 'Description'; Head = 'Description'; X = 240; W = 170 }
        @{ Key = 'Hours'; Head = 'Hours'; X = 410; W = 42; Right = $true }
        @{ Key = 'Rate'; Head = 'Rate'; X = 452; W = 55; Right = $true }
        @{ Key = 'Amount'; Head = 'Amount'; X = 507; W = 65; Right = $true }
    )
    $expCols = @(
        @{ Key = 'Date'; Head = 'Date'; X = 40; W = 58 }
        @{ Key = 'Code'; Head = 'Code'; X = 98; W = 50 }
        @{ Key = 'Description'; Head = 'Description'; X = 148; W = 262 }
        @{ Key = 'Quantity'; Head = 'Qty'; X = 410; W = 42; Right = $true }
        @{ Key = 'UnitCost'; Head = 'Unit Cost'; X = 452; W = 55; Right = $true }
        @{ Key = 'Amount'; Head = 'Amount'; X = 507; W = 65; Right = $true }
    )
    $tableHeader = {
        param($cols)
        $state.Ops.Add(@{ Op = 'rect'; X = $ML; Y = $state.Y - 15; W = $MR - $ML; H = 15; Gray = 0.88 })
        foreach ($c in $cols) {
            if ($c.Right) { & $text ($c.X + $c.W - 3) ($state.Y - 11) $c.Head $true } else { & $text ($c.X + 2) ($state.Y - 11) $c.Head $true }
        }
        $state.Y -= 15
    }
    $row = {
        param($cols, $cells)
        $wrapped = @{}
        $n = 1
        foreach ($c in $cols) {
            $v = "$($cells[$c.Key])"
            $wrapped[$c.Key] = if ($c.Key -eq 'Description' -or $c.Key -eq 'Timekeeper') { Split-DemoPdfText -Text $v -Width ($c.W - 6) -Size 9 } else { , @($v) }
            $n = [math]::Max($n, @($wrapped[$c.Key]).Count)
        }
        $h = $n * 11 + 4
        if ($state.Y - $h -lt $MB) { & $newPage; & $tableHeader $cols }
        foreach ($c in $cols) {
            $i = 0
            foreach ($s in @($wrapped[$c.Key])) {
                $yy = $state.Y - 11 - $i * 11
                if ($c.Right) { & $text ($c.X + $c.W - 3) $yy $s } else { & $text ($c.X + 2) $yy $s }
                $i++
            }
        }
        $state.Y -= $h
    }
    $section = {
        param($title, $cols)
        if ($state.Y - 60 -lt $MB) { & $newPage }
        $state.Y -= 8
        & $text $ML ($state.Y - 10) $title $true 10
        $state.Y -= 18
        & $tableHeader $cols
    }

    # Page 1 header: the firm, then INVOICE with its number, date and period, then Bill To and the matter.
    & $newPage
    & $text $ML ($state.Y - 14) $Invoice.FirmName $true 15
    $y = $state.Y - 28
    foreach ($a in @($Invoice.FirmAddress)) { & $text $ML $y $a $false 8; $y -= 10 }
    & $text $MR ($state.Y - 14) 'INVOICE' $true 16 'r'
    & $text $MR ($state.Y - 30) "Invoice No.: $($Invoice.InvoiceNumber)" $false 9 'r'
    & $text $MR ($state.Y - 42) "Invoice Date: $(& $d $Invoice.InvoiceDate)" $false 9 'r'
    & $text $MR ($state.Y - 54) "Billing Period: $(& $d $Invoice.PeriodStart) - $(& $d $Invoice.PeriodEnd)" $false 9 'r'
    $state.Y = [math]::Min($y, $state.Y - 60) - 10
    & $hline $state.Y
    $state.Y -= 14
    & $text $ML $state.Y 'Bill To:' $true
    & $text 300 $state.Y 'Matter:' $true
    $state.Y -= 12
    & $text $ML $state.Y $Invoice.ClientName
    $mLines = Split-DemoPdfText -Text "$($Invoice.MatterName)" -Width 270 -Size 9
    $yy = $state.Y
    foreach ($s in $mLines) { & $text 300 $yy $s; $yy -= 11 }
    & $text 300 $yy "Our Matter Ref.: $($Invoice.FirmMatterReference)"
    $state.Y = $yy - 16

    & $section 'Professional Services' $feeCols
    foreach ($l in @($Invoice.Fees)) {
        & $row $feeCols @{
            Date = (& $d $l.Date); Timekeeper = $l.Timekeeper; Code = $l.Code; Description = $l.Description
            Hours = ([decimal]$l.Hours).ToString('0.00', $ci); Rate = (Format-DemoInvoiceMoney $l.Rate); Amount = (Format-DemoInvoiceMoney $l.Amount)
        }
    }
    & $row $feeCols @{ Description = 'Total Fees'; Amount = (Format-DemoInvoiceMoney $Invoice.FeesTotal) }

    if (@($Invoice.Expenses).Count -gt 0) {
        & $section 'Disbursements' $expCols
        foreach ($l in @($Invoice.Expenses)) {
            & $row $expCols @{
                Date = (& $d $l.Date); Code = $l.Code; Description = $l.Description
                Quantity = ([decimal]$l.Quantity).ToString('0.##', $ci); UnitCost = (Format-DemoInvoiceMoney $l.UnitCost); Amount = (Format-DemoInvoiceMoney $l.Amount)
            }
        }
        & $row $expCols @{ Description = 'Total Disbursements'; Amount = (Format-DemoInvoiceMoney $Invoice.ExpensesTotal) }
    }

    if ($state.Y - 70 -lt $MB) { & $newPage }
    $state.Y -= 14
    & $hline $state.Y
    $state.Y -= 14
    & $text 410 $state.Y 'Fees' ; & $text $MR $state.Y (Format-DemoInvoiceMoney $Invoice.FeesTotal) $false 9 'r'
    $state.Y -= 12
    & $text 410 $state.Y 'Disbursements' ; & $text $MR $state.Y (Format-DemoInvoiceMoney $Invoice.ExpensesTotal) $false 9 'r'
    $state.Y -= 14
    & $text 410 $state.Y 'Total Due' $true 10 ; & $text $MR $state.Y (Format-DemoInvoiceMoney $Invoice.TotalDue) $true 10 'r'

    # Footer on every page: page x of n and the demo notice (a demo file must never pass for a real invoice).
    for ($i = 0; $i -lt $pages.Count; $i++) {
        $pages[$i].Add(@{ Op = 'text'; X = $ML; Y = 30; Text = 'Demonstration document - sample data, not a real invoice'; Size = 7 })
        $pages[$i].Add(@{ Op = 'text'; X = $MR; Y = 30; Text = "Page $($i + 1) of $($pages.Count)"; Size = 7; Align = 'r' })
    }
    return ConvertTo-DemoPdfDocument -Pages @($pages | ForEach-Object { , $_.ToArray() })
}
