# Pester 3.4.0 (legacy `Should Be` syntax; the Pester 5/6 modules reject it). Run from the repo root:
#   pwsh -NoProfile -Command "Import-Module Pester -RequiredVersion 3.4.0; Invoke-Pester tests/scripts/Load-DemoSampleData.Tests.ps1"
# A bare `Should Throw` always fails under 3.4: every throw test below passes the expected message.
#
# Data plan D6 (projects/customer-provisioning-orchestration-r1/notes/data-setup-plan.md): demo dataset v2 and the
# refreshed loader. Offline only - no Dataverse, no az. Covers:
#   * the dataset (scripts/demo-data/demo-records.json) against the seed files themselves (D4 taxonomy pack, event-type seed) and the
#     table specs: every lookup reference exists, every required reference is present, no duplicate natural keys,
#     every row would be tagged and owned;
#   * the validator itself (each rule must fire on a bad copy - a validator that cannot fail proves nothing);
#   * the loader's pure functions (scripts/demo-data/DemoDataLib.ps1): tag, payload, reset order, what a reset may
#     delete, the demo guard, operator identity, owner plan, URL and date handling;
#   * source guards on scripts/Load-DemoSampleData.ps1: the only Web API call is inside Invoke-Dv, the only writes go
#     through Invoke-DvWrite, no method other than GET/POST/DELETE, no secret or az context changes.

$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:Loader = Join-Path $script:RepoRoot 'scripts' 'Load-DemoSampleData.ps1'
$script:Lib = Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoDataLib.ps1'
$script:DataFile = Join-Path $script:RepoRoot 'scripts' 'demo-data' 'demo-records.json'
$script:RefFile = Join-Path $script:RepoRoot 'scripts' 'demo-data' 'reference-names.json'
$script:EventTypeSeed = Join-Path $script:RepoRoot 'scripts' 'seed-data' 'reference' 'sprk_eventtype_ref.json'
$script:PackDir = Join-Path $script:RepoRoot 'scripts' 'seed-data' 'reference' 'packs' 'legal-standard'
$script:PackTables = @{ sprk_mattertype_ref = 1; sprk_practicearea_ref = 1; sprk_projecttype_ref = 1; sprk_contacttype_ref = 1; sprk_organizationtype_ref = 1 }

. $script:Lib

function Get-FreshDataset { return (Get-Content $script:DataFile -Raw -Encoding UTF8 | ConvertFrom-Json) }
function Get-Reference { return (Get-DemoSeedReference -ScriptsRoot (Join-Path $script:RepoRoot 'scripts')) }

function New-FakeContext {
    <# A resolved context with made-up ids: what the loader would hold after resolving a healthy stamp. #>
    param($Dataset, [string]$OwnerTeamId = '11111111-1111-4111-8111-111111111111')
    $refIds = @{}
    $optionValues = @{}
    $n = 100000000
    foreach ($r in (Get-DemoReferenceRequirements $Dataset)) {
        if ($r.Kind -eq 'taxonomy') {
            if (-not $refIds.ContainsKey($r.Table)) { $refIds[$r.Table] = @{} }
            $refIds[$r.Table][$r.Name] = [guid]::NewGuid().ToString()
        }
        else {
            $k = "$($r.Entity).$($r.Column)"
            if (-not $optionValues.ContainsKey($k)) { $optionValues[$k] = @{} }
            $optionValues[$k][$r.Name] = $n++
        }
    }
    $nav = @{}
    $keyIds = @{}
    $keyInfo = @{}
    foreach ($spec in (Get-DemoTableSpecs)) {
        $nav[$spec.Logical] = @{}
        foreach ($c in (Get-DemoLookupColumns $spec)) { $nav[$spec.Logical][$c] = "nav_$c" }
        $keyIds[$spec.Section] = @{}
        $keyInfo[$spec.Section] = @{}
        foreach ($row in @($Dataset.($spec.Section))) {
            $keyIds[$spec.Section][$row.key] = [guid]::NewGuid().ToString()
            $f = Get-DemoRowProperty $row 'fields'
            $keyInfo[$spec.Section][$row.key] = @{ Name = $(if ($spec.DisplayName) { "$($f[$spec.DisplayName])" }); Number = $(if ($spec.DisplayNumber) { "$($f[$spec.DisplayNumber])" }) }
        }
    }
    return @{ Today = [datetime]'2026-11-25'; OwnerTeamId = $OwnerTeamId; Nav = $nav; RefIds = $refIds; OptionValues = $optionValues; KeyIds = $keyIds; KeyInfo = $keyInfo }
}

Describe 'Demo dataset v2 (scripts/demo-data/demo-records.json)' {
    $dataset = Get-FreshDataset
    $reference = Get-Reference

    It 'is valid against the table specs and the reference snapshot (0 errors)' {
        $errors = @(Test-DemoDataset -Dataset $dataset -Reference $reference)
        ($errors -join "`n") | Should Be ''
        $errors.Count | Should Be 0
    }

    It 'is versioned' {
        $dataset.datasetVersion | Should Match '^\d+\.\d+\.\d+$'
    }

    It 'has rows in every section and the plan''s record kinds (counts)' {
        foreach ($section in 'organizations', 'contacts', 'matters', 'projects', 'events', 'todos', 'communications', 'documents') {
            (@($dataset.$section).Count -gt 0) | Should Be $true
        }
        @($dataset.matters).Count | Should Be 10
        @($dataset.events).Count | Should Be 29
    }

    It 'types every organization, every contact, every project and every matter (type + practice area)' {
        foreach ($o in @($dataset.organizations)) { [string]::IsNullOrEmpty($o.reference.organizationType) | Should Be $false }
        foreach ($c in @($dataset.contacts)) { [string]::IsNullOrEmpty($c.reference.contactType) | Should Be $false }
        foreach ($p in @($dataset.projects)) { [string]::IsNullOrEmpty($p.reference.projectType) | Should Be $false }
        foreach ($m in @($dataset.matters)) {
            [string]::IsNullOrEmpty($m.reference.matterType) | Should Be $false
            [string]::IsNullOrEmpty($m.reference.practiceArea) | Should Be $false
        }
    }

    It 'types every event with one of the 17 product event types, by code, and covers 16 of them' {
        $codes = @($dataset.events | ForEach-Object { $_.reference.eventTypeCode } | Select-Object -Unique)
        foreach ($c in $codes) { (@($reference.eventTypes | Where-Object { $_.code -ceq $c }).Count) | Should Be 1 }
        $codes.Count | Should Be 16
        @($reference.eventTypes).Count | Should Be 17
    }

    It 'gives every row of every section a unique key and a unique natural key within its section' {
        foreach ($spec in (Get-DemoTableSpecs)) {
            $nks = @($dataset.($spec.Section) | ForEach-Object { (Get-DemoNaturalKeyValue -Spec $spec -Row $_).ToLowerInvariant() })
            @($nks | Select-Object -Unique).Count | Should Be $nks.Count
        }
        $keys = @(foreach ($spec in (Get-DemoTableSpecs)) { @($dataset.($spec.Section)) | ForEach-Object { $_.key } })
        @($keys | Select-Object -Unique).Count | Should Be $keys.Count
    }

    It 'files every event, to-do and communication under exactly one matter or project' {
        foreach ($section in 'events', 'todos', 'communications') {
            foreach ($row in @($dataset.$section)) {
                $n = @($row.links.PSObject.Properties | Where-Object { $_.Name -in 'regardingMatter', 'regardingProject' }).Count
                $n | Should Be 1
            }
        }
    }

    It 'files every document under a matter or a project' {
        foreach ($row in @($dataset.documents)) {
            $n = @($row.links.PSObject.Properties | Where-Object { $_.Name -in 'matter', 'project' }).Count
            $n | Should Be 1
        }
    }

    It 'builds a TAGGED, team-owned payload for every row (every row tagged)' {
        $ctx = New-FakeContext -Dataset $dataset
        $built = 0
        foreach ($spec in (Get-DemoTableSpecs)) {
            foreach ($row in @($dataset.($spec.Section))) {
                $p = New-DemoPayload -Spec $spec -Row $row -Context $ctx
                $p['importsequencenumber'] | Should Be (Get-DemoImportSequenceNumber)
                $p['ownerid@odata.bind'] | Should Be '/teams(11111111-1111-4111-8111-111111111111)'
                $built++
            }
        }
        $built | Should Be 131
    }

    It 'writes document rows as metadata only: sprk_hasfile false and no file pointer column' {
        $ctx = New-FakeContext -Dataset $dataset
        $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq 'documents' }
        foreach ($row in @($dataset.documents)) {
            $p = New-DemoPayload -Spec $spec -Row $row -Context $ctx
            $p['sprk_hasfile'] | Should Be $false
            foreach ($col in 'sprk_graphitemid', 'sprk_graphdriveid', 'sprk_driveitemid', 'sprk_graphitemidbound', 'sprk_filename', 'sprk_filepath', 'sprk_containerid') {
                $p.Contains($col) | Should Be $false
            }
        }
    }

    It 'never writes invoices, invoice lines or submissions directly (demo plan W5: they arrive through the intake); budgets are a tagged section (owner decision 3)' {
        $sections = @(Get-DemoSectionOrder)
        foreach ($s in 'invoices', 'billingEvents', 'invoiceSubmissions') { ($sections -contains $s) | Should Be $false }
        $logicals = @(Get-DemoTableSpecs | ForEach-Object { $_.Logical })
        foreach ($l in 'sprk_invoice', 'sprk_billingevent', 'sprk_invoicesubmission', 'sprk_signal', 'sprk_storedfile') { ($logicals -contains $l) | Should Be $false }
        ($logicals -contains 'sprk_budget') | Should Be $true
        [string]::IsNullOrEmpty($dataset.extensionPoints.ebilling) | Should Be $false
        # The loader source itself never names those tables as a write target.
        $src = Get-Content $script:Loader -Raw
        $src | Should Not Match 'Invoke-DvWrite[^\r\n]*(sprk_invoices|sprk_billingevents|sprk_invoicesubmissions|sprk_signals)'
        $src | Should Match "Invoke-Dv -Url \`$targetUrl -PathAndQuery 'sprk_invoicesubmissions\?"
    }

    It 'has a budget for every matter but the two that deliberately have none, each under exactly one matter (W5)' {
        @($dataset.budgets).Count | Should Be 8
        $budgeted = @($dataset.budgets | ForEach-Object { $_.links.matter } | Sort-Object)
        @($budgeted | Select-Object -Unique).Count | Should Be 8
        $without = @($dataset.matters | Where-Object { $_.key -notin $budgeted } | ForEach-Object { $_.key } | Sort-Object)
        ($without -join ',') | Should Be 'mt-insurance,mt-woodgrove'
        foreach ($b in @($dataset.budgets)) { $b.options.budgetStatus | Should Be 'Open' }
    }

    It 'has the eight demo invoices, each a story, with the planted findings the demo shows (W5)' {
        $inv = @($dataset.billing.invoices)
        $inv.Count | Should Be 8
        foreach ($i in $inv) { [string]::IsNullOrEmpty($i.story) | Should Be $false }
        # D-91: one invoice prints a number that differs from the one the form gives.
        @($inv | Where-Object { $_.PSObject.Properties['printedInvoiceNumber'] }).Count | Should Be 1
        # One fee line with a code the target's UTBMS set does not have, one expense with no code.
        @($inv | ForEach-Object { @($_.fees) } | Where-Object { $_.PSObject.Properties['unknownCode'] -and $_.unknownCode }).Count | Should Be 1
        @($inv | ForEach-Object { @($_.expenses) } | Where-Object { $_ -and -not $_.PSObject.Properties['code'] }).Count | Should Be 1
        # Both demo firms bill.
        (@($inv | ForEach-Object { $_.firm } | Select-Object -Unique | Sort-Object) -join ',') | Should Be 'org-baker,org-whitfield'
    }

    It 'names a Markdown source for every document, and every source exists (W3: no document is left without a file)' {
        @($dataset.documents).Count | Should Be 18
        foreach ($d in @($dataset.documents)) {
            "$($d.file)" | Should Match (Get-DemoDocumentSourcePattern)
            (Test-Path -LiteralPath (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'documents' $d.file) -PathType Leaf) | Should Be $true
        }
        # The retired v1 field must not come back.
        @($dataset.documents | Where-Object { $_.PSObject.Properties['sampleFile'] }).Count | Should Be 0
    }
    It 'gives every document source the SAMPLE DATA banner and a title, in the Markdown subset the .docx converter handles' {
        foreach ($d in @($dataset.documents)) {
            $lines = @(Get-Content -LiteralPath (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'documents' $d.file) -Encoding UTF8)
            $lines[0] | Should Match 'SAMPLE DATA - FOR DEMO PURPOSES ONLY'
            @($lines | Where-Object { $_ -match '^# ' }).Count | Should Be 1
            # No tables, code, links or images: the converter would write them as literal text.
            @($lines | Where-Object { $_ -match '^\s*\|' -or $_ -match '```' -or $_ -match '\]\(' }).Count | Should Be 0
        }
    }

    # The dataset is pinned to the SEED FILES, read here directly (not through the loader's own reader, which would make
    # the check circular). A missing file FAILS: there is no "not on master yet" skip any more.
    It 'finds the D4 pack files and the event-type seed (a missing file fails, it is not skipped)' {
        (Test-Path $script:PackDir) | Should Be $true
        (Test-Path $script:EventTypeSeed) | Should Be $true
        foreach ($t in $script:PackTables.Keys) { (Test-Path (Join-Path $script:PackDir "$t.json")) | Should Be $true }
    }
    It 'uses a name that exists in the D4 pack for every taxonomy lookup (exact: Patent, Trademark, hyphen in Intellectual Property - Patent)' {
        $specs = @{}
        foreach ($s in (Get-DemoTableSpecs)) { $specs[$s.Section] = $s }
        $checked = 0
        foreach ($section in 'organizations', 'contacts', 'matters', 'projects') {
            foreach ($row in @($dataset.$section)) {
                foreach ($p in $row.reference.PSObject.Properties) {
                    $table = $specs[$section].Reference[$p.Name].Table
                    $pack = Get-Content (Join-Path $script:PackDir "$table.json") -Raw -Encoding UTF8 | ConvertFrom-Json
                    $names = @($pack.rows | ForEach-Object { $_.($pack.nameColumn) })
                    ($names -ccontains $p.Value) | Should Be $true
                    $checked++
                }
            }
        }
        $checked | Should BeGreaterThan 40
        foreach ($n in @($dataset.matters | ForEach-Object { $_.reference.matterType }) + @($dataset.projects | ForEach-Object { $_.reference.projectType })) { $n.Contains([string][char]0x2013) | Should Be $false }
        (@($dataset.projects | ForEach-Object { $_.reference.projectType }) -contains 'Intellectual Property - Patent') | Should Be $true
    }
    It 'uses an event type code that exists in the event-type seed for every event' {
        $seed = Get-Content $script:EventTypeSeed -Raw -Encoding UTF8 | ConvertFrom-Json
        $codes = @($seed.rows | ForEach-Object { $_.sprk_eventtypecode })
        foreach ($e in @($dataset.events)) { ($codes -ccontains $e.reference.eventTypeCode) | Should Be $true }
    }
    It 'no longer carries a copy of the taxonomy or event types in reference-names.json (nothing to drift)' {
        $ref = Get-Content $script:RefFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $ref.PSObject.Properties.Name -contains 'taxonomy' | Should Be $false
        $ref.PSObject.Properties.Name -contains 'eventTypes' | Should Be $false
    }
    It 'reads a taxonomy rename from the pack: the seed reference follows the pack file, not a copy' {
        $tmp = Join-Path ([IO.Path]::GetTempPath()) ("demo-seed-" + [guid]::NewGuid())
        try {
            $dest = Join-Path $tmp 'seed-data' 'reference'
            New-Item -ItemType Directory -Path $dest -Force | Out-Null
            Copy-Item (Join-Path $script:RepoRoot 'scripts' 'seed-data' 'reference' 'packs') $dest -Recurse
            Copy-Item $script:EventTypeSeed $dest
            $mt = Join-Path $dest 'packs' 'legal-standard' 'sprk_mattertype_ref.json'
            (Get-Content $mt -Raw -Encoding UTF8).Replace('"Patent"', '"Patent Law"') | Set-Content $mt -Encoding UTF8
            $ref = Get-DemoSeedReference -ScriptsRoot $tmp
            (@($ref.taxonomy.sprk_mattertype_ref) -ccontains 'Patent Law') | Should Be $true
            $errors = @(Test-DemoDataset -Dataset $dataset -Reference $ref)
            ($errors -join "`n") | Should Match "matterType 'Patent' is not a sprk_mattertype_ref name"
        }
        finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    }
    It 'fails (does not return an empty list) when a seed file is missing' {
        { Get-DemoSeedReference -ScriptsRoot (Join-Path ([IO.Path]::GetTempPath()) 'no-such-scripts-root') } | Should Throw 'Reference source not found'
    }
    It 'numbers matters and projects so they cannot collide with the v1 dataset (MTR-2026-001..005, PRJ-2026-001..003)' {
        foreach ($m in @($dataset.matters)) {
            $m.fields.sprk_matternumber | Should Match '^MTR-DEMO-\d{3}$'
            $m.fields.sprk_matternumber | Should Not Match '^MTR-2026-00[1-5]$'
        }
        foreach ($p in @($dataset.projects)) {
            $p.fields.sprk_projectnumber | Should Match '^PRJ-DEMO-\d{3}$'
            $p.fields.sprk_projectnumber | Should Not Match '^PRJ-2026-00[1-3]$'
        }
    }
}

Describe 'Test-DemoDataset fires on bad data (a validator that cannot fail proves nothing)' {
    $reference = Get-Reference

    It 'flags a duplicate natural key' {
        $d = Get-FreshDataset
        $d.matters[1].fields.sprk_matternumber = $d.matters[0].fields.sprk_matternumber
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match 'natural key .* duplicates'
    }
    It 'flags a duplicate row key' {
        $d = Get-FreshDataset
        $d.contacts[1].key = $d.contacts[0].key
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match 'duplicate key'
    }
    It 'flags a document file that is a path, not a Markdown file name (W3)' {
        foreach ($bad in '../secrets.md', 'sub/dc-01.md', 'dc-01.docx', 'dc 01.md') {
            $d = Get-FreshDataset
            $d.documents[0].file = $bad
            (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match 'must be a Markdown file name'
        }
    }
    It 'flags a file on a section other than documents (W3)' {
        $d = Get-FreshDataset
        $d.matters[0] | Add-Member -NotePropertyName file -NotePropertyValue 'dc-01.md'
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match "'file' belongs to documents only"
    }
    It 'accepts the shipped dataset''s document files (must-not-fire control)' {
        (@(Test-DemoDataset -Dataset (Get-FreshDataset) -Reference $reference) | Where-Object { $_ -match 'file' }).Count | Should Be 0
    }
    It 'flags a matter type that is not in the taxonomy' {
        $d = Get-FreshDataset
        $d.matters[0].reference.matterType = 'Nonexistent Matter Type'
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match "matterType 'Nonexistent Matter Type' is not a sprk_mattertype_ref name"
    }
    It 'flags an event type code that is not one of the 17' {
        $d = Get-FreshDataset
        $d.events[0].reference.eventTypeCode = 'ZZZZ'
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match "event type code 'ZZZZ'"
    }
    It 'flags an unknown choice label' {
        $d = Get-FreshDataset
        $d.documents[0].options.documentType = 'Napkin'
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match "documentType 'Napkin' is not an option label of sprk_document.sprk_documenttype"
    }
    It 'flags a link to a row that does not exist' {
        $d = Get-FreshDataset
        $d.matters[0].links.assignedLawFirm1 = 'org-nope'
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match "org-nope' is not a row key in section 'organizations'"
    }
    It 'flags a matter without a matter type or practice area' {
        $d = Get-FreshDataset
        $d.matters[0].reference.PSObject.Properties.Remove('practiceArea')
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match "'practiceArea' is required"
    }
    It 'flags an event that is filed under nothing' {
        $d = Get-FreshDataset
        $d.events[0].links.PSObject.Properties.Remove('regardingMatter')
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match 'exactly one matter or project'
    }
    It 'flags a TASK event with no due date' {
        $d = Get-FreshDataset
        $d.events[0].dates.PSObject.Properties.Remove('sprk_duedate')
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match 'requires a due date'
    }
    It 'flags a column the loader owns (the tag, the owner, a file pointer)' {
        $d = Get-FreshDataset
        $d.matters[0].fields | Add-Member -NotePropertyName importsequencenumber -NotePropertyValue 1
        $d.documents[0].fields | Add-Member -NotePropertyName sprk_graphitemid -NotePropertyValue 'x'
        $text = (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n")
        $text | Should Match 'fields.importsequencenumber is set by the loader'
        $text | Should Match 'fields.sprk_graphitemid is set by the loader'
    }
    It 'flags a malformed date offset' {
        $d = Get-FreshDataset
        $d.events[0].dates.sprk_duedate = 'next tuesday'
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match "Date offset 'next tuesday'"
    }
    It 'flags a missing or malformed datasetVersion' {
        $d = Get-FreshDataset
        $d.datasetVersion = 'two'
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match 'datasetVersion'
    }
    It 'flags an empty section' {
        $d = Get-FreshDataset
        $d.todos = @()
        (@(Test-DemoDataset -Dataset $d -Reference $reference) -join "`n") | Should Match "Section 'todos' is missing or empty"
    }
}

Describe 'The tag' {
    It 'is the pinned constant (changing it orphans rows already loaded: do not)' {
        Get-DemoImportSequenceNumber | Should Be 2026112501
    }
    It 'is the only thing reset filters on' {
        Get-DemoTaggedFilter | Should Be 'importsequencenumber eq 2026112501'
    }
    It 'is carried by a payload built with no owner too' {
        $d = Get-FreshDataset
        $ctx = New-FakeContext -Dataset $d -OwnerTeamId $null
        $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq 'organizations' }
        $p = New-DemoPayload -Spec $spec -Row $d.organizations[0] -Context $ctx
        $p['importsequencenumber'] | Should Be 2026112501
        $p.Contains('ownerid@odata.bind') | Should Be $false
    }
}

Describe 'New-DemoPayload' {
    $dataset = Get-FreshDataset

    It 'binds the typed regarding lookup and stamps the regarding columns for an event' {
        $ctx = New-FakeContext -Dataset $dataset
        $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq 'events' }
        $row = $dataset.events[0]
        $p = New-DemoPayload -Spec $spec -Row $row -Context $ctx
        $matterId = $ctx.KeyIds['matters'][$row.links.regardingMatter]
        $p['nav_sprk_regardingmatter@odata.bind'] | Should Be "/sprk_matters($matterId)"
        $p['sprk_regardingrecordid'] | Should Be $matterId
        $p['sprk_regardingrecordnumber'] | Should Be 'MTR-DEMO-001'
        ($p['sprk_regardingrecordname'] -like 'Meridian Corp v. Pinnacle*') | Should Be $true
        $p['sprk_eventtypecode'] | Should Be 'TASK'
        $p['sprk_duedate'] | Should Be '2026-12-04'
        $p['nav_sprk_regardingrecordtype@odata.bind'] | Should Match '^/sprk_recordtype_refs\('
    }
    It 'writes a choice as the value the target reports for the label' {
        $ctx = New-FakeContext -Dataset $dataset
        $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq 'events' }
        $p = New-DemoPayload -Spec $spec -Row $dataset.events[0] -Context $ctx
        $p['statuscode'] | Should Be $ctx.OptionValues['sprk_event.statuscode']['Open']
    }
    It 'refuses to build a row whose parent has no id (a failed parent never leaves a dangling child)' {
        $ctx = New-FakeContext -Dataset $dataset
        $ctx.KeyIds['matters'].Remove('mt-pinnacle')
        $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq 'events' }
        { New-DemoPayload -Spec $spec -Row $dataset.events[0] -Context $ctx } | Should Throw "has no row id (the parent was not created)"
    }
    It 'refuses to build a row whose reference value was not resolved' {
        $ctx = New-FakeContext -Dataset $dataset
        $ctx.RefIds['sprk_mattertype_ref'].Remove('Litigation')
        $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq 'matters' }
        { New-DemoPayload -Spec $spec -Row $dataset.matters[0] -Context $ctx } | Should Throw "sprk_mattertype_ref 'Litigation' was not resolved"
    }
}

Describe 'Dependency order and reset' {
    It 'creates parents before children: every link points at an earlier section' {
        $order = @(Get-DemoSectionOrder)
        foreach ($spec in (Get-DemoTableSpecs)) {
            foreach ($l in $spec.Links.Values) { ($order.IndexOf($l.Section) -lt $order.IndexOf($spec.Section)) | Should Be $true }
        }
    }
    It 'resets in the reverse order: documents first, organizations last' {
        $reset = @(Get-DemoResetOrder)
        $reset[0] | Should Be 'documents'
        $reset[$reset.Count - 1] | Should Be 'organizations'
        ($reset -join ',') | Should Be 'documents,communications,todos,events,budgets,projects,matters,contacts,organizations'
    }
    It 'resets every child before the parents it points at' {
        $reset = @(Get-DemoResetOrder)
        foreach ($spec in (Get-DemoTableSpecs)) {
            foreach ($l in $spec.Links.Values) { ($reset.IndexOf($spec.Section) -lt $reset.IndexOf($l.Section)) | Should Be $true }
        }
    }
    It 'resetting never reorders the create order in place' {
        $before = (Get-DemoSectionOrder) -join ','
        $null = Get-DemoResetOrder
        ((Get-DemoSectionOrder) -join ',') | Should Be $before
    }

    It 'deletes a tagged row nothing untagged points at' {
        $rows = @([pscustomobject]@{ Id = 'AAAAAAAA-0000-4000-8000-000000000001'; Name = 'MTR-DEMO-001' })
        $plan = Select-DemoDeletableRows -Rows $rows -UntaggedReferences @{}
        @($plan.Deletable).Count | Should Be 1
        @($plan.Kept).Count | Should Be 0
    }
    It 'keeps a tagged row an untagged row points at, and says why (case-insensitive ids)' {
        $rows = @(
            [pscustomobject]@{ Id = 'AAAAAAAA-0000-4000-8000-000000000001'; Name = 'MTR-DEMO-001' },
            [pscustomobject]@{ Id = 'AAAAAAAA-0000-4000-8000-000000000002'; Name = 'MTR-DEMO-002' })
        $refs = @{ 'aaaaaaaa-0000-4000-8000-000000000001' = @('sprk_event.sprk_regardingmatter', 'sprk_event.sprk_regardingmatter', 'sprk_todo.sprk_regardingmatter') }
        $plan = Select-DemoDeletableRows -Rows $rows -UntaggedReferences $refs
        @($plan.Deletable).Count | Should Be 1
        $plan.Deletable[0].Name | Should Be 'MTR-DEMO-002'
        @($plan.Kept).Count | Should Be 1
        $plan.Kept[0].Name | Should Be 'MTR-DEMO-001'
        (@($plan.Kept[0].Reasons) -join ',') | Should Be 'sprk_event.sprk_regardingmatter,sprk_todo.sprk_regardingmatter'
    }
    It 'handles no rows at all' {
        $plan = Select-DemoDeletableRows -Rows @() -UntaggedReferences @{}
        @($plan.Deletable).Count | Should Be 0
        @($plan.Kept).Count | Should Be 0
    }
}

Describe 'Demo guard (Test-DemoTargetAllowed)' {
    function Row($type, $active = $true, $name = 'Test Customer') { [pscustomobject]@{ sprk_name = $name; sprk_environmenttype = $type; sprk_isactive = $active } }

    It 'allows an active Demo environment' {
        $r = Test-DemoTargetAllowed -RegistryRow (Row 1)
        $r.Allowed | Should Be $true
        @($r.Warnings).Count | Should Be 0
    }
    It 'refuses a Development, Sandbox, Trial, Partner or Training environment' {
        foreach ($t in 0, 2, 3, 4, 5) {
            $r = Test-DemoTargetAllowed -RegistryRow (Row $t)
            $r.Allowed | Should Be $false
            (@($r.Reasons) -join ' ') | Should Match 'not Demo'
        }
    }
    It 'refuses a row with no environment type (ACME-style rows that were never marked)' {
        $r = Test-DemoTargetAllowed -RegistryRow (Row $null)
        $r.Allowed | Should Be $false
        (@($r.Reasons) -join ' ') | Should Match '\(not set\)'
    }
    It 'refuses an inactive Demo environment' {
        $r = Test-DemoTargetAllowed -RegistryRow (Row 1 $false)
        $r.Allowed | Should Be $false
        (@($r.Reasons) -join ' ') | Should Match 'not active'
    }
    It 'refuses a target with no registry row' {
        $r = Test-DemoTargetAllowed -RegistryRow $null
        $r.Allowed | Should Be $false
        (@($r.Reasons) -join ' ') | Should Match 'has no row'
    }
    It '-AllowNonDemo accepts a non-demo row and a missing row, with a warning each' {
        $r = Test-DemoTargetAllowed -RegistryRow (Row 0) -AllowNonDemo
        $r.Allowed | Should Be $true
        (@($r.Warnings) -join ' ') | Should Match '-AllowNonDemo'
        $r2 = Test-DemoTargetAllowed -RegistryRow $null -AllowNonDemo
        $r2.Allowed | Should Be $true
        @($r2.Warnings).Count | Should Be 1
        # The warning says exactly what was accepted: the registry was READ and had no row.
        $r2.Warnings[0] | Should Match 'registry was read successfully but has no row'
    }
    It 'refuses Production even with -AllowNonDemo' {
        $r = Test-DemoTargetAllowed -RegistryRow (Row 6) -AllowNonDemo
        $r.Allowed | Should Be $false
        (@($r.Reasons) -join ' ') | Should Match 'Production'
    }
    It 'names the environment type in words' {
        Get-DemoEnvironmentTypeName 1 | Should Be 'Demo'
        Get-DemoEnvironmentTypeName 6 | Should Be 'Production'
        Get-DemoEnvironmentTypeName $null | Should Be '(not set)'
    }
}

Describe 'Target URL, operator identity, owner plan' {
    It 'normalises a Dataverse URL (trailing slash, case)' {
        Resolve-DemoDataverseUrl 'https://Spaarke-Acme.crm.dynamics.com/' | Should Be 'https://spaarke-acme.crm.dynamics.com'
        Resolve-DemoDataverseUrl 'https://org.crm4.dynamics.com' | Should Be 'https://org.crm4.dynamics.com'
    }
    It 'refuses a URL that is not a Dataverse org host' {
        { Resolve-DemoDataverseUrl 'http://spaarke-acme.crm.dynamics.com' } | Should Throw "is not a Dataverse environment URL"
        { Resolve-DemoDataverseUrl 'https://spaarke-acme.crm.dynamics.com/api/data' } | Should Throw "is not a Dataverse environment URL"
        { Resolve-DemoDataverseUrl 'https://example.com' } | Should Throw "is not a Dataverse environment URL"
    }
    It 'accepts a signed-in user and refuses a service principal or no user (NFR-11)' {
        (Test-DemoOperatorIdentity -Account ([pscustomobject]@{ user = [pscustomobject]@{ name = 'a@b.com'; type = 'user' } })).Allowed | Should Be $true
        $sp = Test-DemoOperatorIdentity -Account ([pscustomobject]@{ user = [pscustomobject]@{ name = 'app-id'; type = 'servicePrincipal' } })
        $sp.Allowed | Should Be $false
        $sp.Reason | Should Match 'service principal'
        (Test-DemoOperatorIdentity -Account ([pscustomobject]@{ user = [pscustomobject]@{ name = $null; type = 'user' } })).Allowed | Should Be $false
    }
    It 'owner plan: the customer unit is named after the registry row (H10 convention), default team' {
        $plan = Get-DemoOwnerPlan -RegistryRow ([pscustomobject]@{ sprk_name = 'ACME Corporation'; sprk_businessunitname = $null; sprk_teamname = $null })
        $plan.BusinessUnitName | Should Be 'ACME Corporation'
        $plan.TeamName | Should Be $null
    }
    It 'owner plan: an explicit unit and team on the registry row win over the customer name' {
        $plan = Get-DemoOwnerPlan -RegistryRow ([pscustomobject]@{ sprk_name = 'Dev'; sprk_businessunitname = 'Spaarke Demo'; sprk_teamname = 'Spaarke Demo Team' })
        $plan.BusinessUnitName | Should Be 'Spaarke Demo'
        $plan.TeamName | Should Be 'Spaarke Demo Team'
    }
    It 'owner plan: parameters win over the registry' {
        $plan = Get-DemoOwnerPlan -RegistryRow ([pscustomobject]@{ sprk_name = 'X' }) -OwnerBusinessUnitName 'Other Unit' -OwnerTeamName 'Other Team'
        $plan.BusinessUnitName | Should Be 'Other Unit'
        $plan.TeamName | Should Be 'Other Team'
        $plan.Source | Should Be 'parameter'
    }
    It 'owner plan: no row and no parameter gives no unit' {
        (Get-DemoOwnerPlan -RegistryRow $null).BusinessUnitName | Should Be $null
    }
    It 'never owns demo rows in the Secure Record or ontology writer units' {
        Test-DemoReservedBusinessUnit 'Secure Record' | Should Be $true
        Test-DemoReservedBusinessUnit 'secure record' | Should Be $true   # Dataverse names are case-insensitive
        Test-DemoReservedBusinessUnit 'Spaarke Ontology Writer' | Should Be $true
        Test-DemoReservedBusinessUnit 'ACME Corporation' | Should Be $false
    }
}

Describe 'Dates and OData strings' {
    It 'turns a day offset into a date, or a UTC time with an HH:mm part' {
        $today = [datetime]'2026-11-25 17:45:00'
        ConvertTo-DemoDateValue -Offset '+14d' -Today $today | Should Be '2026-12-09'
        ConvertTo-DemoDateValue -Offset '14d' -Today $today | Should Be '2026-12-09'
        ConvertTo-DemoDateValue -Offset '-3d' -Today $today | Should Be '2026-11-22'
        ConvertTo-DemoDateValue -Offset '0d' -Today $today | Should Be '2026-11-25'
        ConvertTo-DemoDateValue -Offset '+3d 16:00' -Today $today | Should Be '2026-11-28T16:00:00Z'
        ConvertTo-DemoDateValue -Offset '-390d 09:05' -Today $today | Should Be '2025-10-31T09:05:00Z'
    }
    It 'refuses anything else, naming the value' {
        { ConvertTo-DemoDateValue -Offset 'tomorrow' -Today ([datetime]'2026-11-25') } | Should Throw "Date offset 'tomorrow'"
        { ConvertTo-DemoDateValue -Offset '3d 25:00' -Today ([datetime]'2026-11-25') } | Should Throw "Date offset '3d 25:00'"
    }
    It 'doubles single quotes for an OData string literal' {
        ConvertTo-DemoODataString "Pinnacle's" | Should Be "Pinnacle''s"
    }
}

Describe 'Reference requirements (what the loader resolves before it writes)' {
    $dataset = Get-FreshDataset
    $reqs = @(Get-DemoReferenceRequirements $dataset)

    It 'lists every taxonomy name, event type code, record type and choice label the dataset uses, once each' {
        $keys = @($reqs | ForEach-Object { "$($_.Kind)|$($_.Table)|$($_.Entity)|$($_.Column)|$($_.Name)" })
        @($keys | Select-Object -Unique).Count | Should Be $keys.Count
        (@($reqs | Where-Object { $_.Table -eq 'sprk_eventtype_ref' }).Count) | Should Be 16
        (@($reqs | Where-Object { $_.Table -eq 'sprk_recordtype_ref' } | ForEach-Object { $_.Name } | Sort-Object) -join ',') | Should Be 'sprk_matter,sprk_project'
        (@($reqs | Where-Object { $_.Table -eq 'sprk_mattertype_ref' }).Count) | Should Be 10
    }
    It 'every lookup column the loader binds is a column it writes (schema check covers it)' {
        foreach ($spec in (Get-DemoTableSpecs)) {
            $cols = @(Get-DemoSpecColumns $spec)
            foreach ($c in (Get-DemoLookupColumns $spec)) { ($cols -contains $c) | Should Be $true }
            ($cols -contains 'importsequencenumber') | Should Be $true
            ($cols -contains 'ownerid') | Should Be $true
        }
    }
}

Describe 'Loader source guards (scripts/Load-DemoSampleData.ps1)' {
    $parseErrors = $null
    $tokens = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:Loader, [ref]$tokens, [ref]$parseErrors)
    $text = Get-Content $script:Loader -Raw

    function Get-EnclosingFunctionName($node) {
        $p = $node.Parent
        while ($p) { if ($p -is [System.Management.Automation.Language.FunctionDefinitionAst]) { return $p.Name }; $p = $p.Parent }
        return $null
    }

    It 'parses without errors' {
        @($parseErrors).Count | Should Be 0
    }
    It 'supports -WhatIf (SupportsShouldProcess) and every Invoke-DvWrite sits behind ShouldProcess (create) or a section''s -Approve callback (reset delete, redate patch)' {
        $text | Should Match 'SupportsShouldProcess'
        $writes = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Invoke-DvWrite' }, $true)
        @($writes).Count | Should Be 7
        foreach ($w in $writes) {
            $gated = $false
            for ($p = $w.Parent; $p; $p = $p.Parent) {
                if ($p -is [System.Management.Automation.Language.IfStatementAst] -and ($p.Clauses | Where-Object { $_.Item1.Extent.Text -match 'ShouldProcess\(' })) { $gated = $true }
                # -Files: the sprk_filename write is the -WriteFields callback; Invoke-DemoDocumentFiles calls it only after -Approve (tested behaviourally below).
                # -Personas: the link, back-link and owner writes are callbacks; Invoke-DemoPersonas calls them only after -Approve (tested behaviourally below).
                if ($p -is [System.Management.Automation.Language.CommandAst] -and $p.GetCommandName() -in 'Invoke-DemoDocumentFiles', 'Invoke-DemoPersonas') { $gated = $true }
                # The delete runs inside the -Delete callback; Invoke-DemoResetSection calls it only after -Approve (tested behaviourally below).
                if ($p -is [System.Management.Automation.Language.AssignmentStatementAst] -and $p.Left.Extent.Text -in '$deleter', '$patcher') { $gated = $true }
            }
            $gated | Should Be $true
        }
        $text | Should Match '\$confirmer = \{ param\(\$Target, \$Action\) \$PSCmdlet\.ShouldProcess\(\$Target, \$Action\) \}'
        $text | Should Match '-Approve \$confirmer'
        $text | Should Match '-Approve \{ param\(\$Target, \$Action\) \$PSCmdlet\.ShouldProcess\(\$Target, \$Action\) \}'
    }
    It 'keeps -DryRun as the same thing as -WhatIf' {
        $text | Should Match 'if \(\$DryRun\) \{ \$WhatIfPreference = \$true \}'
    }
    It 'makes every Web API call from inside Invoke-Dv' {
        $calls = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -in 'Invoke-RestMethod', 'Invoke-WebRequest', 'Invoke-Expression', 'curl' }, $true)
        @($calls).Count | Should Be 2
        foreach ($c in $calls) { (Get-EnclosingFunctionName $c) | Should Be 'Invoke-Dv' }
    }
    It 'uses no method but GET, POST, PATCH and DELETE, and writes only through Invoke-DvWrite' {
        $dvCalls = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Invoke-Dv' }, $true)
        foreach ($c in $dvCalls) {
            $s = $c.Extent.Text
            if ($s -match '-Method\s+(POST|PATCH|DELETE)') { (Get-EnclosingFunctionName $c) | Should Be 'Invoke-DvWrite' }
        }
        $text | Should Not Match '-Method\s+(PUT|MERGE)'
        $text | Should Not Match "ValidateSet\('GET', 'POST', 'DELETE', 'PATCH', '"
        $text | Should Match "ValidateSet\('GET', 'POST', 'DELETE', 'PATCH'\)"
        $text | Should Match "ValidateSet\('POST', 'PATCH', 'DELETE'\)"
    }
    It 'refuses a write under -WhatIf even if a caller forgot to ask' {
        $text | Should Match "if \(\`$WhatIfPreference\) \{ throw 'Internal error: a write was attempted under -WhatIf.' \}"
    }
    It 'never switches the az subscription, reads a secret or a key vault, or signs in as anything else' {
        $text | Should Not Match 'az account set'
        # 'az login' appears only inside operator-facing error messages; it must never be a command the script runs.
        $text | Should Not Match '(?m)^\s*(&\s*)?az\s+login'
        $text | Should Match "Run 'az login' as yourself"
        $text | Should Not Match 'keyvault'
        $text | Should Not Match '(?i)client_?secret'
        $text | Should Not Match '--service-principal'
    }
    It 'never offers -Force, and finds the rows it deletes only through Get-DemoTaggedRows (behaviour: see the reset tests)' {
        $text | Should Not Match '\[switch\]\$Force'
        $text | Should Not Match 'Get-DemoUntaggedFilter'
        $text | Should Not Match 'Get-UntaggedReferences'
        $text | Should Match 'Invoke-DemoResetSection'
        $text | Should Match 'Get-DemoTaggedRows'
    }
    It 'wires the registry guard through Assert-DemoTargetAllowed, unconditionally, with no try/catch that turns a failed read into "no row" (behaviour: see "The loader entry" below)' {
        $text | Should Not Match 'Registry lookup failed'
        $text | Should Not Match 'Get-RegistryRowByUrl'
        $text | Should Not Match '\$guard\.Allowed'
        $text | Should Not Match 'Resolve-DemoTarget'
        $call = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Assert-DemoTargetAllowed' }, $true)
        @($call).Count | Should Be 1
        for ($p = $call[0].Parent; $p; $p = $p.Parent) {
            ($p -is [System.Management.Automation.Language.TryStatementAst]) | Should Be $false
            ($p -is [System.Management.Automation.Language.IfStatementAst]) | Should Be $false
        }
        $call[0].Extent.Text | Should Match '-CustomerRow \$customerRow'
        $call[0].Extent.Text | Should Match '-AllowNonDemo:\$AllowNonDemo'
    }
    It 'reads choice labels through Get-DemoOptionMap (1033), never UserLocalizedLabel' {
        $text | Should Match 'Get-DemoOptionMap'
        $text | Should Not Match 'UserLocalizedLabel'
    }
    It 'no longer touches AI seed data, SPE, chart definitions or AI Search (product configuration, not demo data)' {
        $text | Should Not Match 'Deploy-All-AI-SeedData'
        $text | Should Not Match 'Sync-RecordsToIndex'
        $text | Should Not Match 'spaarke-search-prod'
        $text | Should Not Match 'sprk_chartdefinitions'
    }
}

# ---------------------------------------------------------------------------------------------------------------------
# A fake Dataverse for the reset and guard tests. It answers the Web API paths the library builds (metadata, relationships,
# filtered row reads) from a hashtable "world", records every path it was asked, and can be told to fail a path. Each test
# that proves a protection also has the opposite case (a must-fire and a must-not-fire), so the protection cannot pass by
# refusing everything.
# ---------------------------------------------------------------------------------------------------------------------

function New-FakeDataverse {
    param([Parameter(Mandatory)][hashtable]$World)
    $state = @{ World = $World; Paths = (New-Object System.Collections.Generic.List[string]) }
    $get = {
        param($Path)
        $p = [uri]::UnescapeDataString($Path)
        $state.Paths.Add($p)
        foreach ($f in @($state.World.Fail)) { if ($f -and $p -match $f) { throw "HTTP 403 (fake) $p" } }
        foreach ($f in @($state.World.NotSupported)) { if ($f -and $p -match $f) { throw "HTTP 500 The 'RetrieveMultiple' method does not support entities of type 'x'. (fake)" } }
        if ($p -match "^EntityDefinitions\(LogicalName='([^']+)'\)/OneToManyRelationships") {
            return @(@($state.World.OneToMany[$Matches[1]]) | Where-Object { $_ } | ForEach-Object { [pscustomobject]@{ SchemaName = 'rel'; ReferencingEntity = $_.Entity; ReferencingAttribute = $_.Attr } })
        }
        if ($p -match "^EntityDefinitions\(LogicalName='([^']+)'\)/ManyToManyRelationships") {
            return @(@($state.World.ManyToMany[$Matches[1]]) | Where-Object { $_ } | ForEach-Object {
                    [pscustomobject]@{ SchemaName = $_.Schema; IntersectEntityName = $_.Intersect; Entity1LogicalName = $_.E1; Entity1IntersectAttribute = $_.A1; Entity2LogicalName = $_.E2; Entity2IntersectAttribute = $_.A2 } })
        }
        if ($p -match "^EntityDefinitions\?.*LogicalName eq '([^']+)'") {
            $e = $state.World.Entities[$Matches[1]]
            if (-not $e) { return @() }
            return @([pscustomobject]@{ LogicalName = $Matches[1]; EntitySetName = $e.Set; PrimaryIdAttribute = $e.Pk })
        }
        if ($p -match '^([a-z0-9_]+)\?\$select=([^&]*)(?:&\$filter=(.*))?$') {
            $set = $Matches[1]; $filter = $Matches[3]
            $rows = @($state.World.Rows[$set])
            $out = New-Object System.Collections.Generic.List[object]
            foreach ($row in $rows) {
                if (-not $row) { continue }
                $hit = $true
                if ($filter) {
                    $hit = $false
                    foreach ($term in ($filter -split ' or ')) {
                        if ($term.Trim().Trim('(', ')') -match '^(\w+) eq (\S+)$') {
                            if ("$($row[$Matches[1]])".ToLowerInvariant() -eq $Matches[2].ToLowerInvariant()) { $hit = $true }
                        }
                    }
                }
                if ($hit) { $out.Add([pscustomobject]$row) }
            }
            return $out.ToArray()
        }
        throw "fake Dataverse: unexpected path $p"
    }.GetNewClosure()
    return @{ Get = $get; Paths = $state.Paths }
}

function New-LoadedWorld {
    <#
      A fake Dataverse holding what a load on $LoadDay would have written: every dated dataset row, TAGGED, with its date
      columns as the loader writes them (ConvertTo-DemoDateValue). Per dated table it also holds one UNTAGGED row (same key as
      the first dataset row, dates a year old) that a redate must never touch. -LoadDayOf (row -> day) lets the rows of one
      table have been loaded on different days.
    #>
    param([Parameter(Mandatory)]$Dataset, [Parameter(Mandatory)][datetime]$LoadDay, [scriptblock]$LoadDayOf)
    $tag = Get-DemoImportSequenceNumber
    $rows = @{}
    $untaggedIds = New-Object System.Collections.Generic.List[string]
    foreach ($spec in (Get-DemoTableSpecs)) {
        if (@($spec.Dates).Count -eq 0) { continue }
        $list = New-Object System.Collections.Generic.List[object]
        $first = $true
        foreach ($row in @($Dataset.($spec.Section))) {
            $day = if ($LoadDayOf) { & $LoadDayOf $row } else { $LoadDay }
            $r = @{}
            $r[$spec.IdColumn] = [guid]::NewGuid().ToString()
            $r[$spec.NaturalKey] = Get-DemoNaturalKeyValue -Spec $spec -Row $row
            $r['importsequencenumber'] = $tag
            foreach ($c in $spec.Dates) { $r[$c] = $null }
            foreach ($kv in (Get-DemoRowProperty $row 'dates').GetEnumerator()) { $r[$kv.Key] = ConvertTo-DemoDateValue -Offset "$($kv.Value)" -Today $day }
            $list.Add($r)
            if ($first) {
                $u = @{}
                $u[$spec.IdColumn] = [guid]::NewGuid().ToString()
                $u[$spec.NaturalKey] = $r[$spec.NaturalKey]
                $u['importsequencenumber'] = $null
                foreach ($c in $spec.Dates) { $u[$c] = $null }
                foreach ($kv in (Get-DemoRowProperty $row 'dates').GetEnumerator()) { $u[$kv.Key] = '2025-01-01' }
                $list.Add($u)
                $untaggedIds.Add($u[$spec.IdColumn])
                $first = $false
            }
        }
        $rows[$spec.EntitySet] = $list.ToArray()
    }
    return @{ Fail = @(); NotSupported = @(); Rows = $rows; UntaggedIds = $untaggedIds.ToArray() }
}

function Get-WorldRowById {
    param([Parameter(Mandatory)][hashtable]$World, [Parameter(Mandatory)][string]$Set, [Parameter(Mandatory)][string]$IdColumn, [Parameter(Mandatory)][string]$Id)
    return @($World.Rows[$Set] | Where-Object { $_[$IdColumn] -eq $Id })[0]
}

function Get-WorldTaggedRow {
    param([Parameter(Mandatory)][hashtable]$World, [Parameter(Mandatory)][string]$Section, [Parameter(Mandatory)][string]$Key)
    $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq $Section }
    return @($World.Rows[$spec.EntitySet] | Where-Object { $_['importsequencenumber'] -and $_[$spec.NaturalKey] -eq $Key })[0]
}

function Invoke-FakeRedate {
    <# Runs the redate the way the loader does (every table with a date column, one shared reader) against a fake Dataverse. A PATCH updates the fake world. #>
    param(
        [Parameter(Mandatory)][hashtable]$World, [Parameter(Mandatory)]$Dataset, [Parameter(Mandatory)][datetime]$Today,
        [bool]$Approve = $true, [string]$FailPatchFor
    )
    $fake = New-FakeDataverse -World $World
    $patched = New-Object System.Collections.Generic.List[object]
    $patch = {
        param($Spec, $Row, $Body)
        if ($FailPatchFor -and $Row.Name -eq $FailPatchFor) { throw 'HTTP 500 (fake patch failure)' }
        # No helper calls in here: a closure does not see the test file's functions.
        $target = @($World.Rows[$Spec.EntitySet] | Where-Object { $_[$Spec.IdColumn] -eq $Row.Id })[0]
        foreach ($k in $Body.Keys) { $target[$k] = $Body[$k] }
        $patched.Add(@{ Section = $Spec.Section; Id = $Row.Id; Name = $Row.Name; Body = $Body })
    }.GetNewClosure()
    $approveSb = { param($Target, $Action) $Approve }.GetNewClosure()
    $counts = @{}
    $plans = New-Object System.Collections.Generic.List[object]
    foreach ($spec in (Get-DemoTableSpecs)) {
        $r = Invoke-DemoRedateSection -Spec $spec -DatasetRows @($Dataset.($spec.Section)) -Get $fake.Get -Patch $patch -Approve $approveSb -Today $Today
        $counts[$spec.Section] = $r.Counts
        foreach ($p in $r.Plans) { $plans.Add($p) }
    }
    return @{ Counts = $counts; Patched = $patched.ToArray(); Plans = $plans.ToArray(); Paths = $fake.Paths }
}

function Get-RedateTotal {
    param($Result, [string]$Key)
    return [int](($Result.Counts.Values | ForEach-Object { $_[$Key] } | Measure-Object -Sum).Sum)
}

function Test-WorldMatchesLoadOn {
    <#
      Empty when every TAGGED dated row of the world holds exactly what a fresh load on $Day writes; otherwise the first
      mismatch as text. (Never return $true / text and assert `Should Be $true`: Pester 3 compares with -eq, and any non-empty
      string equals $true, so the assertion could not fail.)
    #>
    param([Parameter(Mandatory)][hashtable]$World, [Parameter(Mandatory)]$Dataset, [Parameter(Mandatory)][datetime]$Day)
    foreach ($spec in (Get-DemoTableSpecs)) {
        if (@($spec.Dates).Count -eq 0) { continue }
        foreach ($row in @($Dataset.($spec.Section))) {
            $key = Get-DemoNaturalKeyValue -Spec $spec -Row $row
            $w = Get-WorldTaggedRow -World $World -Section $spec.Section -Key $key
            foreach ($kv in (Get-DemoRowProperty $row 'dates').GetEnumerator()) {
                $want = ConvertTo-DemoDateValue -Offset "$($kv.Value)" -Today $Day
                if ("$($w[$kv.Key])" -ne $want) { return "$($spec.Section) '$key' $($kv.Key): have '$($w[$kv.Key])', want '$want'" }
            }
        }
    }
    return ''
}

function Get-UntaggedSnapshot {
    <# Every row of the world that carries no tag, as one comparable string. A redate must leave it exactly as it was. #>
    param([Parameter(Mandatory)][hashtable]$World)
    $lines = foreach ($set in ($World.Rows.Keys | Sort-Object)) {
        foreach ($row in @($World.Rows[$set] | Where-Object { $_ -and -not $_['importsequencenumber'] })) {
            "$set " + (($row.Keys | Sort-Object | ForEach-Object { "$_=$($row[$_])" }) -join ';')
        }
    }
    return ($lines -join "`n")
}

function Invoke-FakeReset {
    <# Runs the reset the way the loader does (reverse create order, shared Gone set). Returns what was deleted, kept and counted. #>
    param([Parameter(Mandatory)][hashtable]$Fake, [bool]$Approve = $true)
    $deleted = New-Object System.Collections.Generic.List[string]
    $kept = New-Object System.Collections.Generic.List[object]
    $counts = @{}
    $gone = New-Object 'System.Collections.Generic.HashSet[string]'
    $delete = { param($Spec, $Row) $deleted.Add("$($Spec.Section):$($Row.Name)") }.GetNewClosure()
    $approveSb = { param($Target, $Action) $Approve }.GetNewClosure()
    foreach ($section in (Get-DemoResetOrder)) {
        $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq $section }
        $r = Invoke-DemoResetSection -Spec $spec -Get $Fake.Get -Delete $delete -Approve $approveSb -Gone $gone
        $counts[$section] = $r.Counts
        foreach ($k in $r.Kept) { $kept.Add($k) }
    }
    return @{ Deleted = $deleted.ToArray(); Kept = $kept.ToArray(); Counts = $counts }
}

function New-ResetWorld {
    <#
      Matters M1..M6 (all tagged): M1 is kept through a TAGGED event E1 that is itself kept (an untagged email points at E1);
      M2 by an untagged EMAIL (a table outside sprk_/contact/account); M3 by an untagged sprk_event; M4 by an association to an
      untagged contact; M5 and M6 are clean (M5 is associated with tagged contact C3, M6 owns the tagged event E6).
      Contacts C1..C3 tagged: C1 has an untagged NOTE (cascade-delete child, a table with no tag column); C2, C3 clean.
    #>
    $tag = Get-DemoImportSequenceNumber
    $id = { param($n) '00000000-0000-4000-8000-{0:D12}' -f $n }
    $m = 1..6 | ForEach-Object { & $id $_ }
    $c = 11..13 | ForEach-Object { & $id $_ }
    return @{
        Fail     = @()
        Entities = @{
            sprk_matter         = @{ Set = 'sprk_matters'; Pk = 'sprk_matterid' }
            sprk_event          = @{ Set = 'sprk_events'; Pk = 'sprk_eventid' }
            contact             = @{ Set = 'contacts'; Pk = 'contactid' }
            email               = @{ Set = 'emails'; Pk = 'activityid' }
            annotation          = @{ Set = 'annotations'; Pk = 'annotationid' }
            sprk_matter_contact = @{ Set = 'sprk_matter_contactset'; Pk = $null }
        }
        OneToMany = @{
            sprk_matter = @(
                @{ Entity = 'sprk_event'; Attr = 'sprk_regardingmatter' },
                @{ Entity = 'email'; Attr = 'regardingobjectid' },
                @{ Entity = 'systemuser'; Attr = 'createdby' }   # plumbing: never queried (systemuser is not even readable here)
            )
            sprk_event  = @( @{ Entity = 'email'; Attr = 'regardingobjectid' } )
            contact     = @( @{ Entity = 'annotation'; Attr = 'objectid' } )
        }
        ManyToMany = @{
            sprk_matter = @( @{ Schema = 'sprk_matter_contact'; Intersect = 'sprk_matter_contact'; E1 = 'sprk_matter'; A1 = 'sprk_matterid'; E2 = 'contact'; A2 = 'contactid' } )
            contact     = @( @{ Schema = 'sprk_matter_contact'; Intersect = 'sprk_matter_contact'; E1 = 'sprk_matter'; A1 = 'sprk_matterid'; E2 = 'contact'; A2 = 'contactid' } )
        }
        Rows     = @{
            sprk_matters           = @(1..6 | ForEach-Object { @{ sprk_matterid = $m[$_ - 1]; sprk_matternumber = "M$_"; importsequencenumber = $tag } })
            sprk_events            = @(
                @{ sprk_eventid = (& $id 101); sprk_eventname = 'E1'; importsequencenumber = $tag; _sprk_regardingmatter_value = $m[0] },
                @{ sprk_eventid = (& $id 106); sprk_eventname = 'E6'; importsequencenumber = $tag; _sprk_regardingmatter_value = $m[5] },
                @{ sprk_eventid = (& $id 103); sprk_eventname = 'E3 (user)'; importsequencenumber = $null; _sprk_regardingmatter_value = $m[2] })
            emails                 = @(
                @{ activityid = (& $id 201); importsequencenumber = $null; _regardingobjectid_value = $m[1] },
                @{ activityid = (& $id 202); importsequencenumber = $null; _regardingobjectid_value = (& $id 101) })
            contacts               = @(
                @{ contactid = $c[0]; emailaddress1 = 'c1@example.com'; importsequencenumber = $tag },
                @{ contactid = $c[1]; emailaddress1 = 'c2@example.com'; importsequencenumber = $tag },
                @{ contactid = $c[2]; emailaddress1 = 'c3@example.com'; importsequencenumber = $tag },
                @{ contactid = (& $id 14); emailaddress1 = 'user@example.com'; importsequencenumber = $null })
            annotations            = @( @{ annotationid = (& $id 301); _objectid_value = $c[0] } )
            sprk_matter_contactset = @(
                @{ sprk_matterid = $m[3]; contactid = (& $id 14) },
                @{ sprk_matterid = $m[4]; contactid = $c[2] })
        }
    }
}

function Add-WallRelationship {
    <# Adds a 1:N relationship of `contact` from another referencing table (a platform table such as postrole), readable unless the test makes it fail. #>
    param([Parameter(Mandatory)][hashtable]$World, [Parameter(Mandatory)][string]$Entity)
    $World.Entities[$Entity] = @{ Set = "$($Entity)s"; Pk = "$($Entity)id" }
    $World.OneToMany['contact'] = @($World.OneToMany['contact']) + @(@{ Entity = $Entity; Attr = 'regardingobjectid' })
}

Describe 'Reset keeps what something else still points at (finding: every relationship, M:N, cascade children, fail closed)' {
    It 'deletes exactly the clean tagged rows and keeps every referenced one, in dependency order' {
        $fake = New-FakeDataverse -World (New-ResetWorld)
        $r = Invoke-FakeReset -Fake $fake
        ((@($r.Deleted) | Sort-Object) -join ',') | Should Be 'contacts:c2@example.com,contacts:c3@example.com,events:E6,matters:M5,matters:M6'
        ((@($r.Kept | ForEach-Object { $_.Name }) | Sort-Object) -join ',') | Should Be 'c1@example.com,E1,M1,M2,M3,M4'
        $r.Counts['matters'].Deleted | Should Be 2
        $r.Counts['matters'].Kept | Should Be 4
        $r.Counts['contacts'].Deleted | Should Be 2
    }
    It 'MUST FIRE: an untagged EMAIL regarding a matter keeps the matter (a table the old sprk_/contact/account filter never looked at)' {
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World (New-ResetWorld))
        $m2 = @($r.Kept | Where-Object { $_.Name -eq 'M2' })
        $m2.Count | Should Be 1
        (@($m2[0].Reasons) -join ',') | Should Be 'email.regardingobjectid'
        ($r.Deleted -contains 'matters:M2') | Should Be $false
    }
    It 'MUST FIRE: an untagged NOTE on a contact (cascade-delete child, a table with no tag column) keeps the contact' {
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World (New-ResetWorld))
        ($r.Deleted -contains 'contacts:c1@example.com') | Should Be $false
        (@($r.Kept | Where-Object { $_.Name -eq 'c1@example.com' })[0].Reasons -join ',') | Should Be 'annotation.objectid'
    }
    It 'MUST FIRE: a many-to-many association to an untagged contact keeps the matter' {
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World (New-ResetWorld))
        (@($r.Kept | Where-Object { $_.Name -eq 'M4' })[0].Reasons -join ',') | Should Be 'm:n sprk_matter_contact'
        ($r.Deleted -contains 'matters:M4') | Should Be $false
    }
    It 'MUST NOT FIRE: an association between two tagged demo rows does not keep either (M5 and tagged contact C3 are both deleted)' {
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World (New-ResetWorld))
        ($r.Deleted -contains 'matters:M5') | Should Be $true
        ($r.Deleted -contains 'contacts:c3@example.com') | Should Be $true
    }
    It 'MUST FIRE: a tagged child that is itself kept keeps its parent (E1 stays because of an untagged email, so M1 stays)' {
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World (New-ResetWorld))
        (@($r.Kept | Where-Object { $_.Name -eq 'M1' })[0].Reasons -join ',') | Should Be 'sprk_event.sprk_regardingmatter'
    }
    It 'MUST NOT FIRE: a tagged child that this run deletes does not keep its parent (E6 goes first, then M6)' {
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World (New-ResetWorld))
        ($r.Deleted -contains 'events:E6') | Should Be $true
        ($r.Deleted -contains 'matters:M6') | Should Be $true
    }
    It 'MUST NOT FIRE: a plumbing relationship (createdby) is not queried and does not make the table unchecked' {
        $fake = New-FakeDataverse -World (New-ResetWorld)
        $null = Invoke-FakeReset -Fake $fake
        (@($fake.Paths | Where-Object { $_ -match 'systemuser' }).Count) | Should Be 0
    }
    It 'FAILS CLOSED: a relationship that cannot be read keeps every row of that table and deletes none of it' {
        $world = New-ResetWorld
        $world.Fail = @('^annotations\?')
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World $world)
        $r.Counts['contacts'].Deleted | Should Be 0
        $r.Counts['contacts'].Kept | Should Be 3
        ((@($r.Kept | Where-Object { $_.Name -like 'c*@example.com' } | ForEach-Object { @($_.Reasons) }) -join ' ')) | Should Match 'could not be read'
        # ...and the other tables are unaffected.
        ($r.Deleted -contains 'matters:M5') | Should Be $true
    }
    It 'MUST NOT FIRE: an ALLOW-LISTED system table the platform refuses to retrieve ("RetrieveMultiple does not support entities of type") is noted, not treated as unreadable' {
        $world = New-ResetWorld
        Add-WallRelationship -World $world -Entity 'postrole'
        $world.NotSupported = @('^postroles\?')
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World $world)
        # c1 stays (its untagged note still blocks); c2 and c3 go. The postrole read did not keep them.
        $r.Counts['contacts'].Deleted | Should Be 2
        $check = Get-DemoBlockingReferences -Get (New-FakeDataverse -World $world).Get -Logical 'contact' -Ids @('00000000-0000-4000-8000-000000000011')
        @($check.Unchecked).Count | Should Be 0
        (@($check.NotRetrievable) -join ',') | Should Be 'postrole.regardingobjectid'
    }
    It 'FAILS CLOSED: unreadable relationship metadata keeps every row' {
        $world = New-ResetWorld
        $world.Fail = @('OneToManyRelationships')
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World $world)
        @($r.Deleted).Count | Should Be 0
        $r.Counts['matters'].Errors | Should Be 0
    }
    It 'FAILS CLOSED: an unreadable many-to-many association keeps the table' {
        $world = New-ResetWorld
        $world.Fail = @('^sprk_matter_contactset\?')
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World $world)
        ($r.Deleted -contains 'matters:M5') | Should Be $false
    }
    It 'a failed READ of the tagged rows is fatal (throws), not "nothing to delete"' {
        $world = New-ResetWorld
        $world.Fail = @('^sprk_matters\?')
        { Invoke-FakeReset -Fake (New-FakeDataverse -World $world) } | Should Throw 'HTTP 403'
    }
    It 'under -WhatIf (Approve says no) nothing is deleted, and the plan matches the real run (children planned first)' {
        $real = Invoke-FakeReset -Fake (New-FakeDataverse -World (New-ResetWorld))
        $dry = Invoke-FakeReset -Fake (New-FakeDataverse -World (New-ResetWorld)) -Approve $false
        @($dry.Deleted).Count | Should Be 0
        (($dry.Counts.Values | ForEach-Object { $_.WouldDelete } | Measure-Object -Sum).Sum) | Should Be @($real.Deleted).Count
        ((@($dry.Kept | ForEach-Object { $_.Name }) | Sort-Object) -join ',') | Should Be ((@($real.Kept | ForEach-Object { $_.Name }) | Sort-Object) -join ',')
    }
    It 'only ever reads rows by the tag filter, and never deletes an untagged row' {
        $fake = New-FakeDataverse -World (New-ResetWorld)
        $r = Invoke-FakeReset -Fake $fake
        foreach ($d in $r.Deleted) { $d | Should Not Match '(user)|user@example.com' }
        $tagged = @($fake.Paths | Where-Object { $_ -match 'importsequencenumber eq 2026112501' })
        ($tagged.Count -ge 3) | Should Be $true
    }
    It 'counts a failed delete as an error and keeps the row''s parents (the failed row is not "gone")' {
        $world = New-ResetWorld
        $fake = New-FakeDataverse -World $world
        $gone = New-Object 'System.Collections.Generic.HashSet[string]'
        $events = Get-DemoTableSpecs | Where-Object { $_.Section -eq 'events' }
        $res = Invoke-DemoResetSection -Spec $events -Get $fake.Get -Delete { throw 'HTTP 500 (fake)' } -Approve { $true } -Gone $gone
        $res.Counts.Errors | Should Be 1
        ($gone.Contains('00000000-0000-4000-8000-000000000106')) | Should Be $false
    }
}

Describe 'Get-DemoBlockingReferences (the check itself)' {
    It 'returns nothing and reads nothing when there are no ids' {
        $fake = New-FakeDataverse -World (New-ResetWorld)
        $r = Get-DemoBlockingReferences -Get $fake.Get -Logical 'sprk_matter' -Ids @()
        $r.Refs.Count | Should Be 0
        @($r.Unchecked).Count | Should Be 0
        $fake.Paths.Count | Should Be 0
    }
    It 'lists every relationship it could not read, by name' {
        $world = New-ResetWorld
        $world.Fail = @('^emails\?')
        $fake = New-FakeDataverse -World $world
        $r = Get-DemoBlockingReferences -Get $fake.Get -Logical 'sprk_matter' -Ids @('00000000-0000-4000-8000-000000000001')
        (@($r.Unchecked) -join ' ') | Should Match 'email.regardingobjectid'
    }
    It 'splits a long id list into several reads (no oversized filter)' {
        $world = New-ResetWorld
        $fake = New-FakeDataverse -World $world
        $ids = @(1..45 | ForEach-Object { '00000000-0000-4000-8000-{0:D12}' -f (900 + $_) })
        $null = Get-DemoBlockingReferences -Get $fake.Get -Logical 'contact' -Ids $ids
        (@($fake.Paths | Where-Object { $_ -match '^annotations\?' }).Count) | Should Be 3
    }
}

Describe 'The demo guard is fed by the registry read and fails closed (finding: a failed read became "no row")' {
    function Reg($url, $type, $active = $true, $name = 'Row') { [pscustomobject]@{ sprk_name = $name; sprk_dataverseurl = $url; sprk_environmenttype = $type; sprk_isactive = $active } }
    $target = 'https://spaarke-acme.crm.dynamics.com'

    It 'MUST FIRE: a registry read that throws is fatal, with or without -AllowNonDemo (it is never "no row")' {
        { Resolve-DemoTarget -ReadRows { throw 'token failure' } -Target $target } | Should Throw 'could not be read'
        { Resolve-DemoTarget -ReadRows { throw 'token failure' } -Target $target -AllowNonDemo } | Should Throw 'never treated as'
    }
    It 'MUST FIRE: a Production row is refused even with -AllowNonDemo, whatever shape its URL has' {
        foreach ($u in 'https://spaarke-acme.crm.dynamics.com', 'https://SPAARKE-ACME.crm.dynamics.com/', 'https://spaarke-acme.crm.dynamics.com/main.aspx?appid=1', 'http://spaarke-acme.crm.dynamics.com', 'spaarke-acme.crm.dynamics.com', ' https://spaarke-acme.crm.dynamics.com:443/ ', 'see https://spaarke-acme.crm.dynamics.com (prod)') {
            $res = Resolve-DemoTarget -ReadRows { @((Reg $u 6 $true 'Prod Customer')) } -Target $target -AllowNonDemo
            $res.Guard.Allowed | Should Be $false
            (@($res.Guard.Reasons) -join ' ') | Should Match 'Production'
        }
    }
    It 'MUST FIRE: an INACTIVE Production row still refuses, even when an active Demo row has the same URL' {
        $rows = @((Reg $target 1 $true 'Demo'), (Reg $target 6 $false 'Prod'))
        $res = Resolve-DemoTarget -ReadRows { $rows } -Target $target -AllowNonDemo
        $res.Guard.Allowed | Should Be $false
    }
    It 'MUST FIRE: -CustomerId resolved a Demo row but another row names the same URL as Production: refused' {
        $rows = @((Reg $target 1 $true 'Demo'), (Reg $target 6 $true 'Prod'))
        $res = Resolve-DemoTarget -ReadRows { $rows } -Target $target -CustomerRow $rows[0] -AllowNonDemo
        $res.Guard.Allowed | Should Be $false
    }
    It 'MUST FIRE: two active rows with the URL is an error, not a guess' {
        $rows = @((Reg $target 1 $true 'A'), (Reg $target 1 $true 'B'))
        { Resolve-DemoTarget -ReadRows { $rows } -Target $target } | Should Throw 'active registry rows'
    }
    It 'MUST NOT FIRE: an active Demo row is allowed with no warning (also by customer row, URL in another shape)' {
        $res = Resolve-DemoTarget -ReadRows { @((Reg 'https://Spaarke-Acme.crm.dynamics.com/' 1)) } -Target $target
        $res.Guard.Allowed | Should Be $true
        @($res.Guard.Warnings).Count | Should Be 0
        $cust = Reg $target 1 $true 'ACME'
        $res2 = Resolve-DemoTarget -ReadRows { @((Reg 'https://spaarke-acme.crm.dynamics.com' 1 $true 'ACME')) } -Target $target -CustomerRow $cust
        $res2.Guard.Allowed | Should Be $true
    }
    It 'MUST NOT FIRE: other customers'' rows, even with an unreadable URL, do not block or match' {
        $rows = @((Reg 'https://someone-else.crm.dynamics.com' 6), (Reg 'not a url at all' 6), (Reg $null 6), (Reg $target 1))
        $res = Resolve-DemoTarget -ReadRows { $rows } -Target $target
        $res.Guard.Allowed | Should Be $true
        $res.Row.sprk_environmenttype | Should Be 1
    }
    It 'a successful read with no row for the URL: refused, or allowed with -AllowNonDemo and a warning that says so' {
        $none = @((Reg 'https://someone-else.crm.dynamics.com' 1))
        $refused = Resolve-DemoTarget -ReadRows { $none } -Target $target
        $refused.Guard.Allowed | Should Be $false
        $res = Resolve-DemoTarget -ReadRows { $none } -Target $target -AllowNonDemo
        $res.Guard.Allowed | Should Be $true
        (@($res.Guard.Warnings) -join ' ') | Should Match 'read successfully but has no row'
        $res.Row | Should BeNullOrEmpty
    }
    It 'compares URLs by host on both sides' {
        ConvertTo-DemoComparableHost 'https://X.crm.dynamics.com/main.aspx?a=b' | Should Be 'x.crm.dynamics.com'
        ConvertTo-DemoComparableHost 'x.crm.dynamics.com' | Should Be 'x.crm.dynamics.com'
        ConvertTo-DemoComparableHost 'https://x.crm.dynamics.com:443/' | Should Be 'x.crm.dynamics.com'
        ConvertTo-DemoComparableHost '' | Should BeNullOrEmpty
    }
}

Describe 'Owner plan: -OwnerTeamName alone overrides the registry team' {
    $row = [pscustomobject]@{ sprk_name = 'Dev'; sprk_businessunitname = 'Spaarke Demo'; sprk_teamname = 'Registry Team' }
    It 'uses the registry unit with the team the operator named' {
        $plan = Get-DemoOwnerPlan -RegistryRow $row -OwnerTeamName 'Operator Team'
        $plan.BusinessUnitName | Should Be 'Spaarke Demo'
        $plan.TeamName | Should Be 'Operator Team'
    }
    It 'still uses the registry team when no team is named' {
        (Get-DemoOwnerPlan -RegistryRow $row).TeamName | Should Be 'Registry Team'
    }
    It 'a blank registry team and no parameter leaves the default team (null)' {
        $r = [pscustomobject]@{ sprk_name = 'Dev'; sprk_businessunitname = 'Unit'; sprk_teamname = $null }
        (Get-DemoOwnerPlan -RegistryRow $r).TeamName | Should BeNullOrEmpty
    }
}

Describe 'Choice labels are matched on the English (1033) label (Get-DemoOptionMap)' {
    function Opt($value, $labels) {
        [pscustomobject]@{
            Value = $value
            Label = [pscustomobject]@{
                LocalizedLabels     = @($labels.GetEnumerator() | ForEach-Object { [pscustomobject]@{ LanguageCode = $_.Key; Label = $_.Value } })
                UserLocalizedLabel  = [pscustomobject]@{ LanguageCode = 1036; Label = 'FR-USER-LABEL' }
            }
        }
    }
    It 'reads the 1033 label even when the operator''s own language (UserLocalizedLabel) is French' {
        $map = Get-DemoOptionMap -Options @((Opt 1 @{ 1033 = 'Open'; 1036 = 'Ouvert' }), (Opt 2 @{ 1033 = 'Closed'; 1036 = 'Fermé' }))
        $map['Open'] | Should Be 1
        $map['Closed'] | Should Be 2
        $map.ContainsKey('Ouvert') | Should Be $false
        $map.ContainsKey('FR-USER-LABEL') | Should Be $false
    }
    It 'leaves out an option with no English label, and marks a label two options share as ambiguous (-1)' {
        $map = Get-DemoOptionMap -Options @((Opt 1 @{ 1036 = 'Seulement' }), (Opt 2 @{ 1033 = 'Dup' }), (Opt 3 @{ 1033 = 'Dup' }))
        $map.Count | Should Be 1
        $map['Dup'] | Should Be (-1)
    }
    It 'handles an empty option list' {
        (Get-DemoOptionMap -Options @()).Count | Should Be 0
    }
}

Describe 'Only an explicit allow-list of system tables may be skipped when the platform refuses to read them (re-check K3)' {
    foreach ($entity in 'postrole', 'subscriptionmanuallytrackedobject') {
        It "MUST NOT FIRE: $entity answering 'does not support entities of type' is noted (NotRetrievable), not Unchecked, and the other contacts are still deleted" {
            $world = New-ResetWorld
            Add-WallRelationship -World $world -Entity $entity
            $world.NotSupported = @("^$($entity)s\?")
            $check = Get-DemoBlockingReferences -Get (New-FakeDataverse -World $world).Get -Logical 'contact' -Ids @('00000000-0000-4000-8000-000000000012')
            @($check.Unchecked).Count | Should Be 0
            (@($check.NotRetrievable) -join ',') | Should Be "$entity.regardingobjectid"
        }
    }
    foreach ($entity in 'postregarding', 'someothertable') {
        It "MUST FIRE: $entity answering the same error is NOT on the allow-list, so it is Unchecked and every contact is kept (fail closed)" {
            $world = New-ResetWorld
            Add-WallRelationship -World $world -Entity $entity
            $world.NotSupported = @("^$($entity)s\?")
            $check = Get-DemoBlockingReferences -Get (New-FakeDataverse -World $world).Get -Logical 'contact' -Ids @('00000000-0000-4000-8000-000000000012')
            (@($check.Unchecked) -join ' ') | Should Match "$entity.regardingobjectid"
            @($check.NotRetrievable).Count | Should Be 0
            $r = Invoke-FakeReset -Fake (New-FakeDataverse -World $world)
            $r.Counts['contacts'].Deleted | Should Be 0
            $r.Counts['contacts'].Kept | Should Be 3
        }
    }
    It 'MUST FIRE: a table that existed with the same error (annotation, which is readable on a live stamp) is Unchecked, not skipped' {
        $world = New-ResetWorld
        $world.NotSupported = @('^annotations\?')
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World $world)
        $r.Counts['contacts'].Deleted | Should Be 0
        $r.Counts['contacts'].Kept | Should Be 3
    }
    It 'MUST FIRE: an allow-listed table that fails for another reason (403) is Unchecked' {
        $world = New-ResetWorld
        Add-WallRelationship -World $world -Entity 'postrole'
        $world.Fail = @('^postroles\?')
        $check = Get-DemoBlockingReferences -Get (New-FakeDataverse -World $world).Get -Logical 'contact' -Ids @('00000000-0000-4000-8000-000000000012')
        (@($check.Unchecked) -join ' ') | Should Match 'postrole.regardingobjectid'
    }
    It 'MUST FIRE: a many-to-many association the platform refuses to read is Unchecked (no intersect table is allow-listed)' {
        $world = New-ResetWorld
        $world.NotSupported = @('^sprk_matter_contactset\?')
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World $world)
        ($r.Deleted -contains 'matters:M5') | Should Be $false
    }
}

Describe 'No 1:N relationship at all means the caller cannot see them: fail closed (re-check K2)' {
    It 'MUST FIRE: a metadata read that returns zero 1:N relationships for a tagged table keeps every row of it' {
        $world = New-ResetWorld
        $world.OneToMany['contact'] = @()
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World $world)
        $r.Counts['contacts'].Deleted | Should Be 0
        $r.Counts['contacts'].Kept | Should Be 3
        ((@($r.Kept | Where-Object { $_.Name -like 'c*@example.com' } | ForEach-Object { @($_.Reasons) }) -join ' ')) | Should Match 'could not be read'
        $check = Get-DemoBlockingReferences -Get (New-FakeDataverse -World $world).Get -Logical 'contact' -Ids @('00000000-0000-4000-8000-000000000012')
        (@($check.Unchecked) -join ' ') | Should Match 'returned none'
    }
    It 'MUST NOT FIRE: a table whose only relationships are the plumbing columns is read as non-empty and its rows are deleted' {
        $world = New-ResetWorld
        $world.OneToMany['contact'] = @(@{ Entity = 'systemuser'; Attr = 'createdby' })
        $r = Invoke-FakeReset -Fake (New-FakeDataverse -World $world)
        $r.Counts['contacts'].Deleted | Should Be 3
    }
}

Describe 'Id lists are chunked by 20 whatever their length (re-check F3: one chunk was unwrapped into one read per id)' {
    foreach ($case in @(@{ N = 1; Reads = 1 }, @{ N = 20; Reads = 1 }, @{ N = 21; Reads = 2 }, @{ N = 40; Reads = 2 }, @{ N = 41; Reads = 3 })) {
        It "$($case.N) ids -> $($case.Reads) read(s) per relationship, every id queried exactly once (1:N and M:N)" {
            $fake = New-FakeDataverse -World (New-ResetWorld)
            $ids = @(1..$case.N | ForEach-Object { '00000000-0000-4000-8000-{0:D12}' -f (900 + $_) })
            $null = Get-DemoBlockingReferences -Get $fake.Get -Logical 'contact' -Ids $ids
            foreach ($pattern in '^annotations\?', '^sprk_matter_contactset\?') {
                $reads = @($fake.Paths | Where-Object { $_ -match $pattern })
                $reads.Count | Should Be $case.Reads
                $terms = @($reads | ForEach-Object { @($_ -split ' or ').Count })
                (($terms | Measure-Object -Sum).Sum) | Should Be $case.N
                (($terms | Measure-Object -Maximum).Maximum -le 20) | Should Be $true
            }
        }
    }
}

Describe 'Host normalisation on both sides of the registry comparison (re-check K4)' {
    It 'reduces every spelling of one environment to one host' {
        foreach ($u in 'https://x.crm.dynamics.com', 'https://X.CRM.Dynamics.com/', 'https://x.crm.dynamics.com./main.aspx?a=1', 'https://x.api.crm.dynamics.com', 'https://X.API.crm.dynamics.com.:443/api/data/v9.2/', 'x.api.crm.dynamics.com.') {
            ConvertTo-DemoComparableHost $u | Should Be 'x.crm.dynamics.com'
        }
        ConvertTo-DemoComparableHost 'https://x.api.crm4.dynamics.com' | Should Be 'x.crm4.dynamics.com'
    }
    It 'MUST NOT FIRE: a different org, or a host that only ends like a Dataverse host, is not rewritten into a match' {
        ConvertTo-DemoComparableHost 'https://x2.api.crm.dynamics.com' | Should Be 'x2.crm.dynamics.com'
        ConvertTo-DemoComparableHost 'https://api.crm.dynamics.com' | Should Be 'api.crm.dynamics.com'
        ConvertTo-DemoComparableHost 'https://x.crm.dynamics.com.evil.com' | Should Be 'x.crm.dynamics.com.evil.com'
        (Test-DemoRegistryUrlMatch -RowUrl 'https://x2.api.crm.dynamics.com' -Target 'https://x.crm.dynamics.com') | Should Be $false
        (Test-DemoRegistryUrlMatch -RowUrl 'https://x.crm.dynamics.com.evil.com' -Target 'https://x.crm.dynamics.com') | Should Be $false
    }
    It 'MUST FIRE: a Production row stored with the api host, a trailing dot or in free text still refuses the org URL, even with -AllowNonDemo' {
        $target = 'https://spaarke-acme.crm.dynamics.com'
        foreach ($u in 'https://spaarke-acme.api.crm.dynamics.com', 'https://spaarke-acme.crm.dynamics.com./', 'https://SPAARKE-ACME.API.CRM.DYNAMICS.COM.', 'see https://spaarke-acme.api.crm.dynamics.com. (prod)', 'see https://spaarke-acme.crm.dynamics.com. (prod)') {
            $row = [pscustomobject]@{ sprk_name = 'Prod'; sprk_dataverseurl = $u; sprk_environmenttype = 6; sprk_isactive = $true }
            $reader = { @($row) }.GetNewClosure()
            $res = Resolve-DemoTarget -ReadRows $reader -Target $target -AllowNonDemo
            $res.Guard.Allowed | Should Be $false
        }
    }
    It 'MUST FIRE: the target given as the api host is compared against an org-host Production row' {
        $row = [pscustomobject]@{ sprk_name = 'Prod'; sprk_dataverseurl = 'https://spaarke-acme.crm.dynamics.com'; sprk_environmenttype = 6; sprk_isactive = $true }
        $reader = { @($row) }.GetNewClosure()
        (Resolve-DemoTarget -ReadRows $reader -Target 'https://spaarke-acme.api.crm.dynamics.com' -AllowNonDemo).Guard.Allowed | Should Be $false
    }
    It 'MUST NOT FIRE: an active Demo row in api-host spelling is allowed for the org URL' {
        $row = [pscustomobject]@{ sprk_name = 'ACME'; sprk_dataverseurl = 'https://spaarke-acme.api.crm.dynamics.com'; sprk_environmenttype = 1; sprk_isactive = $true }
        $reader = { @($row) }.GetNewClosure()
        (Resolve-DemoTarget -ReadRows $reader -Target 'https://spaarke-acme.crm.dynamics.com').Guard.Allowed | Should Be $true
    }
}

Describe 'Assert-DemoTargetAllowed (the refusal is a throw inside the lib)' {
    function Reg2($url, $type, $active = $true, $name = 'Row') { [pscustomobject]@{ sprk_name = $name; sprk_dataverseurl = $url; sprk_environmenttype = $type; sprk_isactive = $active } }
    $target = 'https://spaarke-acme.crm.dynamics.com'
    It 'MUST FIRE: throws for Production (also with -AllowNonDemo), for a non-Demo row, an inactive row and no row' {
        { Assert-DemoTargetAllowed -ReadRows { @((Reg2 $target 6)) } -Target $target } | Should Throw 'REFUSED'
        { Assert-DemoTargetAllowed -ReadRows { @((Reg2 $target 6)) } -Target $target -AllowNonDemo } | Should Throw 'Production'
        { Assert-DemoTargetAllowed -ReadRows { @((Reg2 $target 2)) } -Target $target } | Should Throw 'Sandbox'
        { Assert-DemoTargetAllowed -ReadRows { @((Reg2 $target 1 $false)) } -Target $target } | Should Throw 'not active'
        { Assert-DemoTargetAllowed -ReadRows { @() } -Target $target } | Should Throw 'has no row'
        { Assert-DemoTargetAllowed -ReadRows { throw 'token failure' } -Target $target -AllowNonDemo } | Should Throw 'never treated as'
    }
    It 'MUST NOT FIRE: returns Row and Guard for an active Demo row, and for -AllowNonDemo with a warning for a non-Demo row' {
        $ok = Assert-DemoTargetAllowed -ReadRows { @((Reg2 $target 1)) } -Target $target
        $ok.Guard.Allowed | Should Be $true
        $ok.Row.sprk_name | Should Be 'Row'
        $override = Assert-DemoTargetAllowed -ReadRows { @((Reg2 $target 2)) } -Target $target -AllowNonDemo
        (@($override.Guard.Warnings) -join ' ') | Should Match '-AllowNonDemo'
    }
}

Describe 'Test-DemoOperatorSeesAllRows (Dataverse hides rows the caller cannot read)' {
    $uid = '22222222-2222-4222-8222-222222222222'
    function New-RoleReader {
        param([string[]]$Direct = @(), [string[]]$ViaTeam = @(), [switch]$Fail)
        return { param($p)
            if ($Fail) { throw 'HTTP 403 (fake)' }
            if ($p -match 'systemuserroles_association') { return @($Direct | ForEach-Object { [pscustomobject]@{ name = $_ } }) }
            if ($p -match 'teammembership_association') { return @([pscustomobject]@{ teamid = '33333333-3333-4333-8333-333333333333' }) }
            if ($p -match 'teamroles_association') { return @($ViaTeam | ForEach-Object { [pscustomobject]@{ name = $_ } }) }
            throw "unexpected $p"
        }.GetNewClosure()
    }
    It 'MUST NOT FIRE: a System Administrator, directly or through a team, sees everything' {
        (Test-DemoOperatorSeesAllRows -Get (New-RoleReader -Direct 'System Administrator', 'Basic User') -UserId $uid).IsSystemAdministrator | Should Be $true
        (Test-DemoOperatorSeesAllRows -Get (New-RoleReader -Direct 'Basic User' -ViaTeam 'System Administrator') -UserId $uid).IsSystemAdministrator | Should Be $true
    }
    It 'MUST FIRE: any other role set is not enough, and says which roles it saw' {
        $r = Test-DemoOperatorSeesAllRows -Get (New-RoleReader -Direct 'Basic User' -ViaTeam 'System Customizer') -UserId $uid
        $r.IsSystemAdministrator | Should Be $false
        (@($r.Roles) -join ',') | Should Be 'Basic User,System Customizer'
        $r.Problem | Should BeNullOrEmpty
    }
    It 'MUST FIRE: roles that cannot be read are a Problem, never "verified"' {
        $r = Test-DemoOperatorSeesAllRows -Get (New-RoleReader -Fail) -UserId $uid
        $r.IsSystemAdministrator | Should Be $false
        $r.Problem | Should Match 'could not be read'
    }
    It 'refuses a user id that is not a guid (it goes into a URL)' {
        { Test-DemoOperatorSeesAllRows -Get (New-RoleReader) -UserId "x)/foo" } | Should Throw 'not a user id'
    }
}

Describe 'The loader entry (scripts/Load-DemoSampleData.ps1 run against a fake az and a fake Dataverse; no network)' {
    $admin = 'https://spaarke-admin.crm.dynamics.com'
    $acme = 'https://spaarke-acme.crm.dynamics.com'
    function Reg3($customer, $url, $type, $active = $true, $name = 'ACME Corp') {
        [pscustomobject]@{ sprk_name = $name; sprk_customerid = $customer; sprk_dataverseurl = $url; sprk_environmenttype = $type; sprk_isactive = $active; sprk_businessunitname = 'ACME Corp' }
    }

    # The loader's two outside dependencies, replaced for the duration of this Describe: the az CLI and Invoke-RestMethod
    # (the loader's Invoke-Dv is the only caller). Every request is recorded in $global:LoaderFake.Calls.
    function az {
        $global:LASTEXITCODE = 0
        $a = "$args"
        if ($a -match 'account show') { return '{"user":{"name":"operator@example.com","type":"user"}}' }
        if ($a -match 'get-access-token') { return 'fake-token' }
        $global:LASTEXITCODE = 1
    }
    function Invoke-RestMethod {
        param([string]$Uri, [string]$Method = 'GET', $Headers, $Body, $ContentType, [string]$ResponseHeadersVariable)
        $lf = $global:LoaderFake
        $lf.Calls.Add([pscustomobject]@{ Method = $Method; Uri = $Uri; Body = $Body; Headers = $Headers })
        if ($Method -ne 'GET') {
            if ($lf.OnWrite) { & $lf.OnWrite $Method $Uri $Body }
            if ($ResponseHeadersVariable) { Set-Variable -Name $ResponseHeadersVariable -Value @{} -Scope 1 }
            return $null
        }
        $path = [uri]::UnescapeDataString($Uri.Substring($Uri.IndexOf('/api/data/v9.2/') + '/api/data/v9.2/'.Length))
        if ($Uri.StartsWith($lf.RegistryUrl)) {
            if ($lf.RegistryFail) { throw 'HTTP 401 (fake registry failure)' }
            $rows = @($lf.Registry)
            if ($path -match "sprk_customerid eq '([^']+)'") { $c = $Matches[1]; $rows = @($rows | Where-Object { $_.sprk_customerid -eq $c }) }
            return @{ value = $rows }
        }
        if ($path -eq 'WhoAmI') { return @{ UserId = '22222222-2222-4222-8222-222222222222' } }
        if ($path -match 'systemuserroles_association') { return @{ value = @($lf.Roles | ForEach-Object { @{ name = $_ } }) } }
        if ($path -match 'teammembership_association') { return @{ value = @() } }
        if ($path -match '\$top=1') { return @{ value = @() } }
        return @{ value = @(& $lf.Fake.Get $path) }
    }
    function Invoke-Loader {
        param([hashtable]$Params, [object[]]$Registry, [string[]]$Roles = @('System Administrator', 'Basic User'), [switch]$RegistryFail, [hashtable]$World, [scriptblock]$OnWrite)
        if (-not $World) { $World = New-ResetWorld }
        $global:LoaderFake = @{ Calls = (New-Object System.Collections.Generic.List[object]); Registry = $Registry; RegistryUrl = $admin; Roles = $Roles; RegistryFail = [bool]$RegistryFail; Fake = (New-FakeDataverse -World $World); OnWrite = $OnWrite }
        $err = $null
        try { & $script:Loader @Params -RegistryUrl $admin -Confirm:$false *> $null } catch { $err = "$_" }
        return @{ Error = $err; Calls = $global:LoaderFake.Calls.ToArray() }
    }
    function Get-TargetCalls { param($Result) return @($Result.Calls | Where-Object { $_.Uri.StartsWith($acme) }) }
    function Get-WriteCalls { param($Result) return @($Result.Calls | Where-Object { $_.Method -ne 'GET' }) }

    It 'MUST FIRE: a registry-Production target throws before anything is read from or written to it, with or without -AllowNonDemo, by -CustomerId or -DataverseUrl' {
        foreach ($params in @{ CustomerId = 'acme'; Reset = $true }, @{ CustomerId = 'acme'; Reset = $true; AllowNonDemo = $true }, @{ DataverseUrl = $acme; Reset = $true; AllowNonDemo = $true }, @{ CustomerId = 'acme' }) {
            $r = Invoke-Loader -Params $params -Registry @((Reg3 'acme' $acme 6))
            $r.Error | Should Match 'REFUSED'
            $r.Error | Should Match 'Production'
            (Get-TargetCalls $r).Count | Should Be 0
            (Get-WriteCalls $r).Count | Should Be 0
        }
    }
    It 'MUST FIRE: -CustomerRow reaches the resolver: the customer row (inactive Demo) is the one judged, not the active row that shares its URL' {
        $rows = @((Reg3 'acme' $acme 1 $false), (Reg3 'other' $acme 1 $true 'Other'))
        $r = Invoke-Loader -Params @{ CustomerId = 'acme'; Reset = $true } -Registry $rows
        $r.Error | Should Match 'not active'
        (Get-TargetCalls $r).Count | Should Be 0
    }
    It 'MUST NOT FIRE: an active Demo customer row goes through to the target, and a -WhatIf reset writes nothing' {
        $r = Invoke-Loader -Params @{ CustomerId = 'acme'; Reset = $true; WhatIf = $true } -Registry @((Reg3 'acme' $acme 1))
        $r.Error | Should BeNullOrEmpty
        ((Get-TargetCalls $r).Count -gt 0) | Should Be $true
        (Get-WriteCalls $r).Count | Should Be 0
    }
    It 'MUST FIRE and MUST NOT FIRE: -AllowNonDemo reaches the resolver (no registry row for the URL: refused without it, let through with it)' {
        $rows = @((Reg3 'someone' 'https://someone-else.crm.dynamics.com' 1 $true 'Someone'))
        $no = Invoke-Loader -Params @{ DataverseUrl = $acme; Reset = $true; WhatIf = $true } -Registry $rows
        $no.Error | Should Match 'has no row'
        (Get-TargetCalls $no).Count | Should Be 0
        $yes = Invoke-Loader -Params @{ DataverseUrl = $acme; Reset = $true; WhatIf = $true; AllowNonDemo = $true } -Registry $rows
        $yes.Error | Should BeNullOrEmpty
        ((Get-TargetCalls $yes).Count -gt 0) | Should Be $true
    }
    It 'MUST FIRE: a failed registry read stops the loader before the target is touched, even with -AllowNonDemo (never "no row")' {
        $r = Invoke-Loader -Params @{ DataverseUrl = $acme; Reset = $true; AllowNonDemo = $true } -Registry @((Reg3 'acme' $acme 1)) -RegistryFail
        $r.Error | Should Match 'could not be read'
        (Get-TargetCalls $r).Count | Should Be 0
    }
    It 'MUST FIRE: two active registry rows with the URL stop the loader before the target is touched' {
        $r = Invoke-Loader -Params @{ DataverseUrl = $acme; Reset = $true } -Registry @((Reg3 'a' $acme 1), (Reg3 'b' $acme 1 $true 'Second'))
        $r.Error | Should Match 'active registry rows'
        (Get-TargetCalls $r).Count | Should Be 0
    }
    It 'MUST FIRE: a reset by an operator who is not a System Administrator is refused before any delete' {
        $r = Invoke-Loader -Params @{ CustomerId = 'acme'; Reset = $true } -Registry @((Reg3 'acme' $acme 1)) -Roles @('Basic User')
        $r.Error | Should Match 'System Administrator'
        (Get-WriteCalls $r).Count | Should Be 0
    }
    It 'reset shares ONE Gone set across sections: a tagged child deleted in an earlier section (event E6) does not keep its parent (matter M6)' {
        $r = Invoke-Loader -Params @{ CustomerId = 'acme'; Reset = $true } -Registry @((Reg3 'acme' $acme 1))
        $r.Error | Should BeNullOrEmpty
        $deletes = @(Get-WriteCalls $r | ForEach-Object { $_.Uri.Substring($acme.Length + '/api/data/v9.2/'.Length) })
        (@(Get-WriteCalls $r | Where-Object { $_.Method -ne 'DELETE' })).Count | Should Be 0
        ((@($deletes) | Sort-Object) -join ',') | Should Be ((@(
                    'contacts(00000000-0000-4000-8000-000000000012)', 'contacts(00000000-0000-4000-8000-000000000013)',
                    'sprk_events(00000000-0000-4000-8000-000000000106)',
                    'sprk_matters(00000000-0000-4000-8000-000000000005)', 'sprk_matters(00000000-0000-4000-8000-000000000006)') | Sort-Object) -join ',')
    }

    # ---- -Redate (W7): the same guard, a dry run by default, PATCH only with -Apply -------------------------------------------
    function New-RedateWriter {
        <# What the fake Dataverse does with a PATCH the loader sends: the row in the world takes the new values (so a second run sees them). #>
        param([hashtable]$World)
        $specs = @(Get-DemoTableSpecs)
        return {
            param($Method, $Uri, $Body)
            if ($Method -eq 'PATCH' -and $Uri -match '/api/data/v9\.2/(\w+)\(([0-9a-f-]{36})\)$') {
                $set = $Matches[1]; $id = $Matches[2]
                $spec = @($specs | Where-Object { $_.EntitySet -eq $set })[0]
                $row = @($World.Rows[$set] | Where-Object { $_[$spec.IdColumn] -eq $id })[0]
                foreach ($m in [regex]::Matches("$Body", '"(\w+)":"([^"]*)"')) { $row[$m.Groups[1].Value] = $m.Groups[2].Value }
            }
        }.GetNewClosure()
    }
    function Get-PatchCalls { param($Result) return @($Result.Calls | Where-Object { $_.Method -eq 'PATCH' }) }

    It 'REDATE MUST FIRE: a target that is not an active Demo stamp (Production, Development, inactive Demo, no row) is refused before the target is read or written, even with -Apply and -AllowNonDemo for Production' {
        $dataset = Get-FreshDataset
        $load = (Get-Date).ToUniversalTime().Date.AddDays(-9)
        foreach ($case in @(
                @{ Params = @{ CustomerId = 'acme'; Redate = $true; Apply = $true }; Row = (Reg3 'acme' $acme 6); Match = 'Production' },
                @{ Params = @{ CustomerId = 'acme'; Redate = $true; Apply = $true; AllowNonDemo = $true }; Row = (Reg3 'acme' $acme 6); Match = 'Production' },
                @{ Params = @{ CustomerId = 'acme'; Redate = $true; Apply = $true }; Row = (Reg3 'acme' $acme 0); Match = 'not Demo' },
                @{ Params = @{ CustomerId = 'acme'; Redate = $true; Apply = $true }; Row = (Reg3 'acme' $acme 1 $false); Match = 'not active' },
                @{ Params = @{ DataverseUrl = $acme; Redate = $true; Apply = $true }; Row = (Reg3 'someone' 'https://someone-else.crm.dynamics.com' 1 $true 'Someone'); Match = 'has no row' })) {
            $world = New-LoadedWorld -Dataset $dataset -LoadDay $load
            $r = Invoke-Loader -Params $case.Params -Registry @($case.Row) -World $world -OnWrite (New-RedateWriter -World $world)
            $r.Error | Should Match 'REFUSED'
            $r.Error | Should Match $case.Match
            (Get-TargetCalls $r).Count | Should Be 0
            (Get-WriteCalls $r).Count | Should Be 0
        }
    }
    It 'REDATE MUST FIRE: a failed registry read stops a redate before the target is touched, even with -AllowNonDemo' {
        $world = New-LoadedWorld -Dataset (Get-FreshDataset) -LoadDay ((Get-Date).ToUniversalTime().Date.AddDays(-9))
        $r = Invoke-Loader -Params @{ DataverseUrl = $acme; Redate = $true; Apply = $true; AllowNonDemo = $true } -Registry @((Reg3 'acme' $acme 1)) -RegistryFail -World $world
        $r.Error | Should Match 'could not be read'
        (Get-TargetCalls $r).Count | Should Be 0
    }
    It 'REDATE: with no -Apply it is a dry run: it reads the tagged dates and writes nothing' {
        $dataset = Get-FreshDataset
        $world = New-LoadedWorld -Dataset $dataset -LoadDay ((Get-Date).ToUniversalTime().Date.AddDays(-9))
        $r = Invoke-Loader -Params @{ CustomerId = 'acme'; Redate = $true } -Registry @((Reg3 'acme' $acme 1)) -World $world -OnWrite (New-RedateWriter -World $world)
        $r.Error | Should BeNullOrEmpty
        ((Get-TargetCalls $r).Count -gt 0) | Should Be $true
        (Get-WriteCalls $r).Count | Should Be 0
        (Test-WorldMatchesLoadOn -World $world -Dataset $dataset -Day ((Get-Date).ToUniversalTime().Date.AddDays(-9))) | Should BeNullOrEmpty
    }
    It 'REDATE: -Apply with -WhatIf is still a dry run' {
        $world = New-LoadedWorld -Dataset (Get-FreshDataset) -LoadDay ((Get-Date).ToUniversalTime().Date.AddDays(-9))
        $r = Invoke-Loader -Params @{ CustomerId = 'acme'; Redate = $true; Apply = $true; WhatIf = $true } -Registry @((Reg3 'acme' $acme 1)) -World $world -OnWrite (New-RedateWriter -World $world)
        $r.Error | Should BeNullOrEmpty
        (Get-WriteCalls $r).Count | Should Be 0
    }
    It 'REDATE: -Apply PATCHes only tagged rows (update-only, If-Match *), moves them to today''s dates, and a second run writes nothing' {
        $dataset = Get-FreshDataset
        $today = (Get-Date).ToUniversalTime().Date
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-9)
        $writer = New-RedateWriter -World $world
        $untaggedBefore = Get-UntaggedSnapshot $world
        $untaggedBefore.Length | Should BeGreaterThan 0
        $first = Invoke-Loader -Params @{ CustomerId = 'acme'; Redate = $true; Apply = $true } -Registry @((Reg3 'acme' $acme 1)) -World $world -OnWrite $writer
        $first.Error | Should BeNullOrEmpty
        $patches = @(Get-PatchCalls $first)
        $datedRows = 0
        foreach ($spec in (Get-DemoTableSpecs)) { if (@($spec.Dates).Count -gt 0) { $datedRows += @($dataset.($spec.Section)).Count } }
        $patches.Count | Should Be $datedRows
        (Get-WriteCalls $first).Count | Should Be $datedRows
        foreach ($p in $patches) {
            $p.Uri | Should Match '^https://spaarke-acme\.crm\.dynamics\.com/api/data/v9\.2/sprk_\w+\([0-9a-f-]{36}\)$'
            $p.Headers['If-Match'] | Should Be '*'
            foreach ($id in $world.UntaggedIds) { $p.Uri | Should Not Match $id }
        }
        (Test-WorldMatchesLoadOn -World $world -Dataset $dataset -Day $today) | Should BeNullOrEmpty
        (Get-UntaggedSnapshot $world) | Should Be $untaggedBefore
        $second = Invoke-Loader -Params @{ CustomerId = 'acme'; Redate = $true; Apply = $true } -Registry @((Reg3 'acme' $acme 1)) -World $world -OnWrite $writer
        $second.Error | Should BeNullOrEmpty
        (Get-WriteCalls $second).Count | Should Be 0
    }
    It 'REDATE: -Redate with -Reset, and -Apply without -Redate, are refused before anything is read' {
        $r = Invoke-Loader -Params @{ CustomerId = 'acme'; Redate = $true; Reset = $true } -Registry @((Reg3 'acme' $acme 1))
        $r.Error | Should Match 'different modes'
        $r2 = Invoke-Loader -Params @{ CustomerId = 'acme'; Apply = $true } -Registry @((Reg3 'acme' $acme 1))
        $r2.Error | Should Match '-Apply belongs to -Redate'
        (Get-TargetCalls $r).Count | Should Be 0
        (Get-TargetCalls $r2).Count | Should Be 0
    }
}

# ---------------------------------------------------------------------------------------------------------------------------
# W7: -Redate. Pure functions and the section runner, against a fake Dataverse (no network, no az).
# ---------------------------------------------------------------------------------------------------------------------------

Describe 'Date helpers for the redate' {
    It 'ConvertFrom-DemoDateOffset reads the one offset grammar the loader writes by (and refuses the rest)' {
        $a = ConvertFrom-DemoDateOffset '-3d'
        $a.Days | Should Be -3
        $a.HasTime | Should Be $false
        $b = ConvertFrom-DemoDateOffset '+14d 09:30'
        $b.Days | Should Be 14
        $b.HasTime | Should Be $true
        $b.Hour | Should Be 9
        $b.Minute | Should Be 30
        (ConvertFrom-DemoDateOffset '0d 00:00').HasTime | Should Be $true
        { ConvertFrom-DemoDateOffset 'tomorrow' } | Should Throw "Date offset 'tomorrow' is not"
    }
    It 'ConvertFrom-DemoDateColumnValue reads a date-only string, a date-time string and the [datetime] Invoke-RestMethod makes of it' {
        $d = ConvertFrom-DemoDateColumnValue '2026-11-20'
        $d.Date.ToString('yyyy-MM-dd') | Should Be '2026-11-20'
        $d.DateOnly | Should Be $true
        $t = ConvertFrom-DemoDateColumnValue '2026-11-20T09:30:00Z'
        $t.Date.ToString('yyyy-MM-dd') | Should Be '2026-11-20'
        $t.TimeOfDay.ToString() | Should Be '09:30:00'
        $t.DateOnly | Should Be $false
        $utc = ConvertFrom-DemoDateColumnValue ([datetime]::SpecifyKind([datetime]'2026-11-20 09:30:00', [System.DateTimeKind]::Utc))
        $utc.TimeOfDay.ToString() | Should Be '09:30:00'
        $utc.DateOnly | Should Be $false
        # A Local-kind value (a Z string converted to the machine's zone by some PowerShell versions) is brought back to UTC.
        $local = ConvertFrom-DemoDateColumnValue ([datetime]::SpecifyKind([datetime]'2026-11-20 09:30:00', [System.DateTimeKind]::Utc).ToLocalTime())
        $local.Date.ToString('yyyy-MM-dd') | Should Be '2026-11-20'
        $local.TimeOfDay.ToString() | Should Be '09:30:00'
        (ConvertFrom-DemoDateColumnValue ([datetimeoffset]'2026-11-20T09:30:00+02:00')).TimeOfDay.ToString() | Should Be '07:30:00'
        { ConvertFrom-DemoDateColumnValue 'soon' } | Should Throw "'soon' is not a date Dataverse would return."
    }
}

Describe 'Get-DemoRedateRowPlan (what a redate does to one row)' {
    $today = [datetime]'2026-11-26'
    $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq 'events' }
    function New-EventRow([hashtable]$Dates) { return [pscustomobject]@{ key = 'ev'; fields = [pscustomobject]@{ sprk_eventname = 'E' }; dates = [pscustomobject]$Dates } }
    $row = New-EventRow @{ sprk_duedate = '+3d'; sprk_plannedstart = '+3d 16:00'; sprk_plannedend = '+3d 17:00' }

    It 'shifts every column by today minus the day the dates are counted from, keeps the time of day, keeps a date-only column date-only' {
        # Loaded on 2026-11-14: due 11-17, planned 11-17 16:00-17:00. Today is 11-26: +12 days.
        $current = [pscustomobject]@{ sprk_duedate = '2026-11-17'; sprk_plannedstart = '2026-11-17T16:00:00Z'; sprk_plannedend = '2026-11-17T17:00:00Z' }
        $p = Get-DemoRedateRowPlan -Spec $spec -DatasetRow $row -Current $current -Today $today
        $p.Status | Should Be 'Shift'
        $p.Days | Should Be 12
        $p.Anchor.ToString('yyyy-MM-dd') | Should Be '2026-11-14'
        @($p.Changes).Count | Should Be 3
        (@($p.Changes | Where-Object { $_.Column -eq 'sprk_duedate' })[0]).To | Should Be '2026-11-29'
        (@($p.Changes | Where-Object { $_.Column -eq 'sprk_plannedstart' })[0]).To | Should Be '2026-11-29T16:00:00Z'
        (@($p.Changes | Where-Object { $_.Column -eq 'sprk_plannedend' })[0]).To | Should Be '2026-11-29T17:00:00Z'
    }
    It 'reads a [datetime] column value the same as the string (what Invoke-RestMethod hands back)' {
        $current = [pscustomobject]@{ sprk_duedate = '2026-11-17'; sprk_plannedstart = [datetime]::SpecifyKind([datetime]'2026-11-17 16:00:00', [System.DateTimeKind]::Utc); sprk_plannedend = [datetime]::SpecifyKind([datetime]'2026-11-17 17:00:00', [System.DateTimeKind]::Utc) }
        $p = Get-DemoRedateRowPlan -Spec $spec -DatasetRow $row -Current $current -Today $today
        $p.Days | Should Be 12
        (@($p.Changes | Where-Object { $_.Column -eq 'sprk_plannedstart' })[0]).To | Should Be '2026-11-29T16:00:00Z'
    }
    It 'is Current (no change, no write) when the dates already read as a load today would write them' {
        $current = [pscustomobject]@{ sprk_duedate = '2026-11-29'; sprk_plannedstart = '2026-11-29T16:00:00Z'; sprk_plannedend = '2026-11-29T17:00:00Z' }
        $p = Get-DemoRedateRowPlan -Spec $spec -DatasetRow $row -Current $current -Today $today
        $p.Status | Should Be 'Current'
        $p.Days | Should Be 0
        @($p.Changes).Count | Should Be 0
    }
    It 'is idempotent: planning again on the result of a shift gives Current' {
        $current = [pscustomobject]@{ sprk_duedate = '2026-11-17'; sprk_plannedstart = '2026-11-17T16:00:00Z'; sprk_plannedend = '2026-11-17T17:00:00Z' }
        $p = Get-DemoRedateRowPlan -Spec $spec -DatasetRow $row -Current $current -Today $today
        $after = [pscustomobject]@{}
        foreach ($c in $p.Changes) { $after | Add-Member -NotePropertyName $c.Column -NotePropertyValue $c.To }
        (Get-DemoRedateRowPlan -Spec $spec -DatasetRow $row -Current $after -Today $today).Status | Should Be 'Current'
    }
    It 'MUST FIRE: a row whose date columns no longer move together is skipped (edited by hand), not shifted' {
        $current = [pscustomobject]@{ sprk_duedate = '2026-11-17'; sprk_plannedstart = '2026-12-05T16:00:00Z'; sprk_plannedend = '2026-11-17T17:00:00Z' }
        $p = Get-DemoRedateRowPlan -Spec $spec -DatasetRow $row -Current $current -Today $today
        $p.Status | Should Be 'Skip'
        $p.Reason | Should Match 'do not move together'
        @($p.Changes).Count | Should Be 0
    }
    It 'MUST FIRE: dates later than a load today would write are skipped, never moved backwards' {
        $current = [pscustomobject]@{ sprk_duedate = '2026-12-06'; sprk_plannedstart = '2026-12-06T16:00:00Z'; sprk_plannedend = '2026-12-06T17:00:00Z' }
        $p = Get-DemoRedateRowPlan -Spec $spec -DatasetRow $row -Current $current -Today $today
        $p.Status | Should Be 'Skip'
        $p.Reason | Should Match 'later than a load today would write'
    }
    It 'never writes a column a person cleared, and shifts the rest' {
        $current = [pscustomobject]@{ sprk_duedate = '2026-11-17'; sprk_plannedstart = $null; sprk_plannedend = '2026-11-17T17:00:00Z' }
        $p = Get-DemoRedateRowPlan -Spec $spec -DatasetRow $row -Current $current -Today $today
        $p.Status | Should Be 'Shift'
        ((@($p.Changes | ForEach-Object { $_.Column }) | Sort-Object) -join ',') | Should Be 'sprk_duedate,sprk_plannedend'
        (@($p.Cleared) -join ',') | Should Be 'sprk_plannedstart'
    }
    It 'skips a row when every date column is empty or one cannot be read' {
        (Get-DemoRedateRowPlan -Spec $spec -DatasetRow $row -Current ([pscustomobject]@{}) -Today $today).Status | Should Be 'Skip'
        $p = Get-DemoRedateRowPlan -Spec $spec -DatasetRow $row -Current ([pscustomobject]@{ sprk_duedate = 'soon'; sprk_plannedstart = $null; sprk_plannedend = $null }) -Today $today
        $p.Status | Should Be 'Skip'
        $p.Reason | Should Match 'unreadable'
    }
    It 'only ever looks at columns the table spec says the loader writes' {
        $bad = New-EventRow @{ sprk_modifiedon = '+1d' }
        { Get-DemoRedateRowPlan -Spec $spec -DatasetRow $bad -Current ([pscustomobject]@{ sprk_modifiedon = '2026-11-20' }) -Today $today } | Should Throw "'sprk_modifiedon' is not a date column the loader writes on sprk_event"
    }
}

Describe 'Invoke-DemoRedateSection against a fake Dataverse (W7)' {
    $dataset = Get-FreshDataset
    $today = [datetime]'2026-11-26'

    It 'moves every tagged dated row to the dates a load today would write (shift = today - load day), whole table by table' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-12)
        (Test-WorldMatchesLoadOn -World $world -Dataset $dataset -Day $today) | Should Not BeNullOrEmpty
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        (Test-WorldMatchesLoadOn -World $world -Dataset $dataset -Day $today) | Should BeNullOrEmpty
        (Get-RedateTotal $r 'Errors') | Should Be 0
        (Get-RedateTotal $r 'Skipped') | Should Be 0
        $dated = 0
        foreach ($spec in (Get-DemoTableSpecs)) { if (@($spec.Dates).Count -gt 0) { $dated += @($dataset.($spec.Section)).Count } }
        (Get-RedateTotal $r 'Shifted') | Should Be $dated
        $r.Patched.Count | Should Be $dated
        @($r.Plans | ForEach-Object { $_.Days } | Select-Object -Unique) -join ',' | Should Be '12'
    }
    It 'sends only the date columns the dataset row sets (a subset of the loader''s own Dates), never a tag, owner or name column' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-5)
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        foreach ($p in $r.Patched) {
            $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq $p.Section }
            $row = @($dataset.($spec.Section) | Where-Object { (Get-DemoNaturalKeyValue -Spec $spec -Row $_) -eq $p.Name })[0]
            $allowed = @((Get-DemoRowProperty $row 'dates').Keys)
            foreach ($k in $p.Body.Keys) { ($allowed -contains $k) | Should Be $true; ($spec.Dates -contains $k) | Should Be $true }
        }
        # a date-only column stays date-only, a date-time column keeps its time of day
        $matterSpec = @(Get-DemoTableSpecs | Where-Object { $_.Section -eq 'matters' })[0]
        $m = Get-WorldTaggedRow -World $world -Section 'matters' -Key (Get-DemoNaturalKeyValue -Spec $matterSpec -Row $dataset.matters[0])
        "$($m.sprk_openeddate)" | Should Match '^\d{4}-\d{2}-\d{2}$'
        $timed = @($dataset.events | Where-Object { (Get-DemoRowProperty $_ 'dates').sprk_plannedstart -match ' \d\d:\d\d$' })[0]
        $e = Get-WorldTaggedRow -World $world -Section 'events' -Key $timed.fields.sprk_eventname
        "$($e.sprk_plannedstart)" | Should Match 'T\d\d:\d\d:\d\dZ$'
        ("$($e.sprk_plannedstart)" -replace '^[^T]+T', '') | Should Be (("$((Get-DemoRowProperty $timed 'dates').sprk_plannedstart)" -replace '^.* ', '') + ':00Z')
    }
    It 'is idempotent: a second run on the same day patches nothing and reports every row Current' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-12)
        $null = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        $again = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        $again.Patched.Count | Should Be 0
        (Get-RedateTotal $again 'Shifted') | Should Be 0
        (Get-RedateTotal $again 'Current') | Should BeGreaterThan 0
        (Test-WorldMatchesLoadOn -World $world -Dataset $dataset -Day $today) | Should BeNullOrEmpty
    }
    It 'shifts again on a later day by the days since the last shift (not by the days since the load)' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-12)
        $null = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        $later = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today.AddDays(3)
        @($later.Plans | ForEach-Object { $_.Days } | Select-Object -Unique) -join ',' | Should Be '3'
        (Test-WorldMatchesLoadOn -World $world -Dataset $dataset -Day $today.AddDays(3)) | Should BeNullOrEmpty
    }
    It 'does nothing to data loaded today' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        $r.Patched.Count | Should Be 0
        (Get-RedateTotal $r 'Shifted') | Should Be 0
    }
    It 'gives each row its own shift when rows were loaded on different days (a partial load completed later)' {
        $n = @{ Count = 0 }
        $now = $today
        $alternate = { param($Row) $n.Count++; if ($n.Count % 2 -eq 0) { $now.AddDays(-20) } else { $now.AddDays(-4) } }.GetNewClosure()
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today -LoadDayOf $alternate
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        (@($r.Plans | ForEach-Object { $_.Days } | Select-Object -Unique | Sort-Object) -join ',') | Should Be '4,20'
        (Test-WorldMatchesLoadOn -World $world -Dataset $dataset -Day $today) | Should BeNullOrEmpty
    }
    It 'MUST NOT FIRE on untagged rows: an untagged row with the same key and stale dates is never read for a shift or patched, and the read filters by the tag' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-12)
        $before = Get-UntaggedSnapshot $world
        $before.Length | Should BeGreaterThan 0
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        (Get-UntaggedSnapshot $world) | Should Be $before
        foreach ($id in $world.UntaggedIds) { @($r.Patched | Where-Object { $_.Id -eq $id }).Count | Should Be 0 }
        foreach ($p in @($r.Paths | Where-Object { $_ -match '\$select' })) { $p | Should Match "importsequencenumber eq $(Get-DemoImportSequenceNumber)" }
    }
    It 'reads nothing for a table the loader writes no date column on (organizations, contacts, documents)' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-12)
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        foreach ($set in 'sprk_organizations', 'contacts', 'sprk_documents') { @($r.Paths | Where-Object { $_ -match "^$set\?" }).Count | Should Be 0 }
        foreach ($set in 'sprk_matters', 'sprk_projects', 'sprk_events', 'sprk_todos', 'sprk_communications') { @($r.Paths | Where-Object { $_ -match "^$set\?" }).Count | Should Be 1 }
    }
    It 'a dry run (-Approve false) counts WouldShift, calls -Patch never, and leaves the world as it was' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-12)
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today -Approve $false
        $r.Patched.Count | Should Be 0
        (Get-RedateTotal $r 'Shifted') | Should Be 0
        (Get-RedateTotal $r 'WouldShift') | Should BeGreaterThan 0
        $r.Plans.Count | Should Be (Get-RedateTotal $r 'WouldShift')
        (Test-WorldMatchesLoadOn -World $world -Dataset $dataset -Day $today.AddDays(-12)) | Should BeNullOrEmpty
    }
    It 'skips (and does not write) an edited row, a future-dated row and a tagged row no dataset row names, and still shifts the others' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-12)
        $eventSpec = Get-DemoTableSpecs | Where-Object { $_.Section -eq 'events' }
        $multi = @($dataset.events | Where-Object { (Get-DemoRowProperty $_ 'dates').Count -ge 2 })[0]
        $editedKey = $multi.fields.sprk_eventname
        $edited = Get-WorldTaggedRow -World $world -Section 'events' -Key $editedKey
        $col = @((Get-DemoRowProperty $multi 'dates').Keys)[0]
        $edited[$col] = '2030-01-01'
        $orphan = @{}
        $orphan[$eventSpec.IdColumn] = [guid]::NewGuid().ToString(); $orphan[$eventSpec.NaturalKey] = 'Renamed by a user'; $orphan['importsequencenumber'] = Get-DemoImportSequenceNumber; $orphan['sprk_duedate'] = '2026-11-01'
        $world.Rows['sprk_events'] = @($world.Rows['sprk_events']) + @($orphan)
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        (Get-RedateTotal $r 'Skipped') | Should Be 2
        @($r.Patched | Where-Object { $_.Name -in $editedKey, 'Renamed by a user' }).Count | Should Be 0
        $edited[$col] | Should Be '2030-01-01'
        $orphan['sprk_duedate'] | Should Be '2026-11-01'
        (Get-RedateTotal $r 'Shifted') | Should BeGreaterThan 40
    }
    It 'MUST FIRE: data whose dates are in the future of today (a clock behind the load) is skipped whole, nothing is moved back' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(5)
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        $r.Patched.Count | Should Be 0
        (Get-RedateTotal $r 'Skipped') | Should BeGreaterThan 0
        (Get-RedateTotal $r 'Shifted') | Should Be 0
    }
    It 'counts a failed PATCH as an error, keeps going, and leaves that row for the next run' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-12)
        $failKey = $dataset.matters[0].fields.sprk_matternumber
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today -FailPatchFor $failKey
        (Get-RedateTotal $r 'Errors') | Should Be 1
        (Get-RedateTotal $r 'Shifted') | Should BeGreaterThan 40
        $left = Get-WorldTaggedRow -World $world -Section 'matters' -Key $failKey
        "$($left.sprk_openeddate)" | Should Be (ConvertTo-DemoDateValue -Offset (Get-DemoRowProperty $dataset.matters[0] 'dates').sprk_openeddate -Today $today.AddDays(-12))
        $retry = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        (Get-RedateTotal $retry 'Shifted') | Should Be 1
        (Test-WorldMatchesLoadOn -World $world -Dataset $dataset -Day $today) | Should BeNullOrEmpty
    }
    It 'a table that cannot be read is an error, not a silent pass' {
        $world = New-LoadedWorld -Dataset $dataset -LoadDay $today.AddDays(-12)
        $world.Fail = @('^sprk_todos\?')
        $r = Invoke-FakeRedate -World $world -Dataset $dataset -Today $today
        $r.Counts['todos']['Errors'] | Should Be 1
        $r.Counts['matters']['Shifted'] | Should Be @($dataset.matters).Count
    }
}

# ---------------------------------------------------------------------------------------------------------------------------
# W3: -Files. The plan (which document gets a file, which is skipped and why), the .docx converter, and the BFF client's
# guards. Offline: no BFF, no sign-in.
# ---------------------------------------------------------------------------------------------------------------------------

. (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoDocx.ps1')
. (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoBffAuth.ps1')
. (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoBffClient.ps1')

Describe 'ConvertTo-DemoUploadFileName (the name the file is uploaded under)' {
    It 'keeps an ordinary name and adds .docx' {
        ConvertTo-DemoUploadFileName 'Contoso Supply Agreement v3.2' | Should Be 'Contoso Supply Agreement v3.2.docx'
        ConvertTo-DemoUploadFileName 'Patent US 10,234,567 - Precision Alignment Mechanism' | Should Be 'Patent US 10,234,567 - Precision Alignment Mechanism.docx'
    }
    It 'replaces characters SharePoint refuses, and can never produce a path the BFF refuses' {
        ConvertTo-DemoUploadFileName 'a/b\c:d*e?f"g<h>i|j#k%l' | Should Be 'a-b-c-d-e-f-g-h-i-j-k-l.docx'
        (ConvertTo-DemoUploadFileName '../../etc') | Should Not Match '\.\.|/'
        (ConvertTo-DemoUploadFileName '  ...  ') | Should Be 'document.docx'
    }
}

Describe 'Get-DemoDocumentFilePlan (which document gets its file)' {
    $root = Join-Path $script:RepoRoot 'scripts' 'demo-data' 'documents'
    $me = 'c74ac1af-ff3b-46fb-83e7-3063616e959c'
    $creators = @{ 'u-me' = $me; 'u-other' = '11111111-2222-3333-4444-555555555555' }
    function New-Doc($key, $name, $file = "$key.md") { [pscustomobject]@{ key = $key; fields = [pscustomobject]@{ sprk_documentname = $name }; file = $file } }
    function New-Row($id, $name, $raw) { [pscustomobject]@{ Id = $id; Name = $name; Raw = [pscustomobject]$raw } }
    function Get-Plan($docs, $rows) { @(Get-DemoDocumentFilePlan -DatasetDocuments @($docs) -TaggedRows @($rows) -CreatorObjectIds $creators -CallerObjectId $me -DocumentsRoot $root) }

    It 'attaches a row the operator created, under its matter, from its Markdown source' {
        $p = Get-Plan (New-Doc 'dc-01' 'Doc A') (New-Row 'id-a' 'Doc A' @{ _sprk_matter_value = 'm-1'; _createdby_value = 'u-me' })
        $p[0].Action | Should Be 'Attach'
        $p[0].ParentEntity | Should Be 'sprk_matter'
        $p[0].ParentId | Should Be 'm-1'
        $p[0].FileName | Should Be 'Doc A.docx'
        $p[0].Source | Should Be (Join-Path $root 'dc-01.md')
    }
    It 'files a project document under the project' {
        $p = Get-Plan (New-Doc 'dc-09' 'Doc P') (New-Row 'id-p' 'Doc P' @{ _sprk_project_value = 'p-1'; _createdby_value = 'u-me' })
        $p[0].Action | Should Be 'Attach'
        $p[0].ParentEntity | Should Be 'sprk_project'
    }
    It 'skips a row someone else created (the BFF attaches only for the creator)' {
        $p = Get-Plan (New-Doc 'dc-01' 'Doc A') (New-Row 'id-a' 'Doc A' @{ _sprk_matter_value = 'm-1'; _createdby_value = 'u-other' })
        $p[0].Action | Should Be 'Skip'
        $p[0].Reason | Should Match 'created by another user'
    }
    It 'skips a row whose creator is unknown (fails closed)' {
        $p = Get-Plan (New-Doc 'dc-01' 'Doc A') (New-Row 'id-a' 'Doc A' @{ _sprk_matter_value = 'm-1'; _createdby_value = 'u-missing' })
        $p[0].Action | Should Be 'Skip'
    }
    It 'leaves a row with a file and an index alone, and re-indexes one whose indexing never finished' {
        $p = Get-Plan @((New-Doc 'dc-01' 'Doc A'), (New-Doc 'dc-02' 'Doc B')) @(
            (New-Row 'id-a' 'Doc A' @{ _sprk_matter_value = 'm-1'; _createdby_value = 'u-other'; sprk_graphitemid = 'item'; sprk_searchindexed = $true }),
            (New-Row 'id-b' 'Doc B' @{ _sprk_matter_value = 'm-1'; _createdby_value = 'u-me'; sprk_graphdriveid = 'drive'; sprk_searchindexed = $false }))
        $p[0].Action | Should Be 'Done'
        $p[1].Action | Should Be 'Finish'
    }
    It 'sets sprk_filename on an Attach and on a Finish row that has none; never on a Done row or a Finish row that has one' {
        # The profile and the index take the file type from sprk_filename (falling back to the extension-less document
        # name), so a row without it fails both with "File type '' is not supported" (ACME, 2026-11-28).
        $p = Get-Plan @((New-Doc 'dc-01' 'Doc A'), (New-Doc 'dc-02' 'Doc B'), (New-Doc 'dc-03' 'Doc C'), (New-Doc 'dc-04' 'Doc D v3.2')) @(
            (New-Row 'id-a' 'Doc A' @{ _sprk_matter_value = 'm-1'; _createdby_value = 'u-me' }),
            (New-Row 'id-b' 'Doc B' @{ _sprk_matter_value = 'm-1'; _createdby_value = 'u-me'; sprk_graphitemid = 'item'; sprk_searchindexed = $false }),
            (New-Row 'id-c' 'Doc C' @{ _sprk_matter_value = 'm-1'; _createdby_value = 'u-me'; sprk_graphitemid = 'item'; sprk_searchindexed = $false; sprk_filename = 'Doc C.docx' }),
            (New-Row 'id-d' 'Doc D v3.2' @{ _sprk_matter_value = 'm-1'; _createdby_value = 'u-me'; sprk_graphitemid = 'item'; sprk_searchindexed = $true }))
        $p[0].SetFileName | Should Be 'Doc A.docx'
        $p[1].SetFileName | Should Be 'Doc B.docx'
        $p[2].SetFileName | Should BeNullOrEmpty
        $p[3].SetFileName | Should BeNullOrEmpty
        (Get-DemoDocumentFileColumns) -contains 'sprk_filename' | Should Be $true
    }
    It 'skips: no row on the target, two rows with the name, no parent, two parents, no file named, a missing source' {
        $ok = @{ _sprk_matter_value = 'm-1'; _createdby_value = 'u-me' }
        (Get-Plan (New-Doc 'dc-01' 'Doc A') @())[0].Reason | Should Match 'run the load first'
        (Get-Plan (New-Doc 'dc-01' 'Doc A') @((New-Row 'x' 'Doc A' $ok), (New-Row 'y' 'doc a' $ok)))[0].Reason | Should Match 'refusing to guess'
        (Get-Plan (New-Doc 'dc-01' 'Doc A') (New-Row 'x' 'Doc A' @{ _createdby_value = 'u-me' }))[0].Reason | Should Match 'neither a matter nor a project'
        (Get-Plan (New-Doc 'dc-01' 'Doc A') (New-Row 'x' 'Doc A' @{ _sprk_matter_value = 'm'; _sprk_project_value = 'p'; _createdby_value = 'u-me' }))[0].Reason | Should Match 'both a matter and a project'
        (Get-Plan (New-Doc 'dc-01' 'Doc A' '') (New-Row 'x' 'Doc A' $ok))[0].Reason | Should Match 'names no file'
        (Get-Plan (New-Doc 'dc-99' 'Doc A') (New-Row 'x' 'Doc A' $ok))[0].Reason | Should Match 'source file not found'
    }
    It 'plans every shipped document as an Attach against freshly loaded rows (must-not-fire control)' {
        $ds = Get-FreshDataset
        $rows = @($ds.documents | ForEach-Object { New-Row ([guid]::NewGuid().ToString()) $_.fields.sprk_documentname @{ _sprk_matter_value = 'm'; _createdby_value = 'u-me' } })
        @(Get-Plan @($ds.documents) $rows | Where-Object { $_.Action -ne 'Attach' }).Count | Should Be 0
    }
}

Describe 'ConvertTo-DemoDocxBytes (Markdown -> a real .docx)' {
    Add-Type -AssemblyName System.IO.Compression
    function Read-Part([byte[]]$bytes, [string]$name) {
        $z = [System.IO.Compression.ZipArchive]::new([System.IO.MemoryStream]::new($bytes), [System.IO.Compression.ZipArchiveMode]::Read)
        try {
            $e = $z.GetEntry($name)
            if (-not $e) { return $null }
            $r = [System.IO.StreamReader]::new($e.Open())
            try { return $r.ReadToEnd() } finally { $r.Dispose() }
        }
        finally { $z.Dispose() }
    }
    $md = @(
        '<div style="x">SAMPLE DATA - FOR DEMO PURPOSES ONLY</div>', '', '# Title & Co', '', '## 1. Scope', '',
        'A **bold** term <and> text', 'continued.', '', '- first', '- second', '', '5.1 Numbered line', '', '---'
    ) -join "`n"
    $bytes = ConvertTo-DemoDocxBytes -Markdown $md -Title 'T & C'

    It 'is a zip with the parts Word needs, and its XML parts are well-formed' {
        foreach ($part in '[Content_Types].xml', '_rels/.rels', 'word/document.xml', 'word/styles.xml', 'word/_rels/document.xml.rels', 'docProps/core.xml') {
            (Read-Part $bytes $part) | Should Not BeNullOrEmpty
        }
        { [xml](Read-Part $bytes 'word/document.xml') } | Should Not Throw
        { [xml](Read-Part $bytes 'docProps/core.xml') } | Should Not Throw
    }
    It 'maps headings, bullets, bold and the banner, and escapes XML' {
        $doc = Read-Part $bytes 'word/document.xml'
        $doc | Should Match 'w:val="Heading1"/></w:pPr><w:r><w:t xml:space="preserve">Title &amp; Co</w:t>'
        $doc | Should Match 'w:val="Heading2"'
        @([regex]::Matches($doc, 'w:val="ListBullet"')).Count | Should Be 2
        $doc | Should Match '<w:b/></w:rPr><w:t xml:space="preserve">bold</w:t>'
        $doc | Should Match '&lt;and&gt; text continued\.'
        $doc | Should Match 'SAMPLE DATA - FOR DEMO PURPOSES ONLY'
        $doc | Should Not Match '<div'
    }
    It 'is deterministic (a re-run uploads the same bytes)' {
        [Convert]::ToBase64String((ConvertTo-DemoDocxBytes -Markdown $md -Title 'T & C')) | Should Be ([Convert]::ToBase64String($bytes))
    }
    It 'converts every shipped document source into well-formed XML' {
        foreach ($f in Get-ChildItem (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'documents') -Filter '*.md') {
            $b = ConvertTo-DemoDocxBytes -Markdown (Get-Content -LiteralPath $f.FullName -Raw -Encoding UTF8) -Title $f.BaseName
            { [xml](Read-Part $b 'word/document.xml') } | Should Not Throw
        }
    }
}

Describe 'BFF client and sign-in guards (scripts/demo-data/DemoBffClient.ps1, DemoBffAuth.ps1)' {
    $clientPath = Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoBffClient.ps1'
    $authPath = Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoBffAuth.ps1'
    function Get-FileAst($path) { $t = $null; $e = $null; return [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$t, [ref]$e) }
    function Get-OuterFunctionName($node) {
        for ($p = $node.Parent; $p; $p = $p.Parent) { if ($p -is [System.Management.Automation.Language.FunctionDefinitionAst]) { return $p.Name } }
        return $null
    }

    It 'makes every BFF call from inside Invoke-DemoBff, which refuses a write under -WhatIf' {
        $ast = Get-FileAst $clientPath
        $calls = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -in 'Invoke-RestMethod', 'Invoke-WebRequest', 'curl' }, $true))
        $calls.Count | Should Be 1
        (Get-OuterFunctionName $calls[0]) | Should Be 'Invoke-DemoBff'
        (Get-Content $clientPath -Raw) | Should Match "if \(\`$Method -ne 'GET' -and \`$WhatIfPreference\) \{ throw 'Internal error: a BFF write was attempted under -WhatIf.' \}"
    }
    It 'refuses a BFF write under -WhatIf (behaviour)' {
        $script:DemoBffSession = @{ BaseUrl = 'https://bff.invalid'; Token = @{ AccessToken = 'x'; ExpiresOn = [DateTimeOffset]::UtcNow.AddHours(1) } }
        $WhatIfPreference = $true
        try { { Invoke-DemoBff -Method POST -Path '/api/documents/x/analyze' } | Should Throw 'a BFF write was attempted under -WhatIf' }
        finally { $WhatIfPreference = $false; $script:DemoBffSession = $null }
    }
    It 'refuses a call with an expired sign-in instead of sending it' {
        $script:DemoBffSession = @{ BaseUrl = 'https://bff.invalid'; Token = @{ AccessToken = 'x'; ExpiresOn = [DateTimeOffset]::UtcNow.AddMinutes(-1) } }
        try { { Invoke-DemoBff -Method GET -Path '/ping' } | Should Throw 'has expired' }
        finally { $script:DemoBffSession = $null }
    }
    It 'Send-DemoDocumentFile reports the name SharePoint gave the upload, for sprk_filename' {
        Mock Invoke-DemoBff -ParameterFilter { $Method -eq 'PUT' } -MockWith { [pscustomobject]@{ id = 'item-1'; name = 'Doc A (sp).docx'; parentReference = [pscustomobject]@{ driveId = 'drive-1' } } }
        Mock Invoke-DemoBff -ParameterFilter { $Method -eq 'POST' } -MockWith { [pscustomobject]@{ alreadyAttached = $false } }
        $item = [pscustomobject]@{ ParentEntity = 'sprk_matter'; ParentId = 'm-1'; FileName = 'Doc A.docx'; DocumentId = 'd-1' }
        $r = Send-DemoDocumentFile -Item $item -Bytes ([byte[]](1, 2, 3))
        $r.UploadedName | Should Be 'Doc A (sp).docx'
        $r.alreadyAttached | Should Be $false
    }
    It 'Send-DemoDocumentFile stops on a name collision instead of uploading a renamed copy (each re-run would leave one more unattached file)' {
        Mock Invoke-DemoBff -ParameterFilter { $Method -eq 'PUT' } -MockWith {
            $ex = [System.InvalidOperationException]::new('HTTP 409 Conflict: nameAlreadyExists'); $ex.Data['Status'] = 409; throw $ex
        }
        Mock Invoke-DemoBff -ParameterFilter { $Method -eq 'POST' } -MockWith { throw 'the attach must not run' }
        $item = [pscustomobject]@{ ParentEntity = 'sprk_matter'; ParentId = 'm-1'; FileName = 'Doc A.docx'; DocumentId = 'd-1' }
        { Send-DemoDocumentFile -Item $item -Bytes ([byte[]](1)) } | Should Throw "A file named 'Doc A.docx' is already in the sprk_matter record's container"
        Assert-MockCalled Invoke-DemoBff -ParameterFilter { $Method -eq 'PUT' } -Times 1 -Exactly -Scope It
        Assert-MockCalled Invoke-DemoBff -ParameterFilter { $Method -eq 'POST' } -Times 0 -Exactly -Scope It
    }
    It 'Send-DemoDocumentFile names the uploaded file when the attach fails, so the operator can remove it' {
        Mock Invoke-DemoBff -ParameterFilter { $Method -eq 'PUT' } -MockWith { [pscustomobject]@{ id = 'item-9'; name = 'Doc B.docx'; driveId = 'drive-1' } }
        Mock Invoke-DemoBff -ParameterFilter { $Method -eq 'POST' } -MockWith { throw 'HTTP 403 NotTheCreator' }
        $item = [pscustomobject]@{ ParentEntity = 'sprk_matter'; ParentId = 'm-1'; FileName = 'Doc B.docx'; DocumentId = 'd-2' }
        { Send-DemoDocumentFile -Item $item -Bytes ([byte[]](1)) } | Should Throw "uploaded as 'Doc B.docx' (drive item item-9) but the attach failed"
    }
    It 'calls only the Console''s own record-keyed upload routes, and never names a container' {
        $text = Get-Content $clientPath -Raw
        $text | Should Match '/api/obo/records/\$\(\$Item\.ParentEntity\)/\$\(\$Item\.ParentId\)/files/'
        $text | Should Match '/api/v1/documents/\$\(\$Item\.DocumentId\)/file'
        $text | Should Not Match '(?i)/containers?/|conflictBehavior=replace|/api/obo/me/files'
    }
    It 'signs in with the operator tools client by browser + PKCE only: no secret, no device code, no refresh token, nothing on disk' {
        $text = Get-Content $authPath -Raw
        $text | Should Match "code_challenge_method = 'S256'"
        $text | Should Match 'ec3c52c1-3f6f-41ac-b50e-2a251096fdb7'
        $text | Should Not Match '(?i)client_secret|devicecode|device_code|offline_access'
        $text | Should Not Match "grant_type\s*=\s*'password'"
        $text | Should Not Match '(?i)Set-Content|Out-File|Export-Clixml|WriteAllText'
    }
    It 'Resolve-DemoBffBaseUrl takes the host only, refuses http, and sends the token only to an App Service default host' {
        Resolve-DemoBffBaseUrl -BffUrl 'https://sprk-acme-prod-api.azurewebsites.net/api/' | Should Be 'https://sprk-acme-prod-api.azurewebsites.net'
        Resolve-DemoBffBaseUrl -BffUrl 'https://SPRK-Acme-Prod-API.azurewebsites.net' | Should Be 'https://sprk-acme-prod-api.azurewebsites.net'
        Resolve-DemoBffBaseUrl -AppServiceName 'sprk-acme-prod-api' | Should Be 'https://sprk-acme-prod-api.azurewebsites.net'
        { Resolve-DemoBffBaseUrl -BffUrl 'http://x.azurewebsites.net' } | Should Throw 'must be https'
        { Resolve-DemoBffBaseUrl -BffUrl 'https://bff.example.com' } | Should Throw 'is not an App Service default host'
        { Resolve-DemoBffBaseUrl -BffUrl 'https://x.azurewebsites.net.example.com' } | Should Throw 'is not an App Service default host'
        { Resolve-DemoBffBaseUrl -BffUrl 'https://u@x.azurewebsites.net' } | Should Throw 'no user name or port'
        { Resolve-DemoBffBaseUrl -BffUrl 'https://x.azurewebsites.net:8443' } | Should Throw 'no user name or port'
        { Resolve-DemoBffBaseUrl -AppServiceName 'x@evil.example#' } | Should Throw 'not a valid App Service name'
        { Resolve-DemoBffBaseUrl -AppServiceName 'evil.example/x' } | Should Throw 'not a valid App Service name'
        { Resolve-DemoBffBaseUrl } | Should Throw 'names no App Service'
    }
    It 'the loader reaches the BFF only inside a callback of Invoke-DemoDocumentFiles (-Files) or the reset''s $deleter' {
        $ast = Get-FileAst $script:Loader
        $names = 'Send-DemoDocumentFile', 'Request-DemoDocumentProfile', 'Request-DemoDocumentIndex', 'Invoke-DemoDocumentDelete', 'Invoke-DemoBff'
        $bffOps = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -in $names }, $true))
        $bffOps.Count | Should Be 4
        foreach ($c in $bffOps) {
            $gated = $false
            for ($p = $c.Parent; $p; $p = $p.Parent) {
                if ($p -is [System.Management.Automation.Language.AssignmentStatementAst] -and $p.Left.Extent.Text -eq '$deleter') { $gated = $true }
                # Invoke-DemoDocumentFiles calls its callbacks only after -Approve said yes (behaviour: the Describe below).
                if ($p -is [System.Management.Automation.Language.CommandAst] -and $p.GetCommandName() -eq 'Invoke-DemoDocumentFiles') { $gated = $true }
            }
            $gated | Should Be $true
        }
    }
    It 'a failed BFF sign-in is not asked for again in the same run (a reset would wait the timeout once per document)' {
        $text = Get-Content $script:Loader -Raw
        $text | Should Match 'if \(\$script:DemoBffSessionError\) \{ throw "The BFF sign-in failed earlier in this run'
        $text | Should Match '\$script:DemoBffSessionError = \$_\.Exception\.Message'
    }
}

Describe 'Invoke-DemoBff retries (its own Describe: Pester 3 mocks last for the whole Describe)' {
    It 'retries a 503 on a read but never on an upload (a gateway timeout may have stored the file)' {
        $script:DemoBffSession = @{ BaseUrl = 'https://bff.invalid'; Token = @{ AccessToken = 'x'; ExpiresOn = [DateTimeOffset]::UtcNow.AddHours(1) } }
        try {
            Mock Invoke-RestMethod { throw 'fake 503' }
            Mock Format-DemoBffError { [pscustomobject]@{ Status = 503; Message = 'HTTP 503 fake' } }
            Mock Start-Sleep {}
            { Invoke-DemoBff -Method PUT -Path '/u' -Bytes ([byte[]](1)) } | Should Throw 'HTTP 503 fake'
            Assert-MockCalled Invoke-RestMethod -Times 1 -Exactly -Scope It
            { Invoke-DemoBff -Method GET -Path '/r' } | Should Throw 'HTTP 503 fake'
            Assert-MockCalled Invoke-RestMethod -Times 6 -Exactly -Scope It   # 1 PUT + 5 GET attempts
        }
        finally { $script:DemoBffSession = $null }
    }
}

Describe 'Invoke-DemoDocumentFiles (the -Files steps per document, against fakes)' {
    function New-FilesItem($id, $action, $setName) { [pscustomobject]@{ DocumentId = $id; Name = "Doc $id"; Action = $action; SetFileName = $setName; FileName = "Doc $id.docx" } }
    function New-FilesWorld {
        return @{ Log = New-Object System.Collections.Generic.List[string]; Fields = @{}; Approve = $true; FailUpload = @(); FailWrite = @(); FailProfile = @(); IndexResult = $null; IndexThrows = $false; Said = New-Object System.Collections.Generic.List[string] }
    }
    function Invoke-FilesRun($world, $Items) {
            Invoke-DemoDocumentFiles -Items $Items `
                -Connect { $world.Log.Add('connect') } `
                -Approve { param($T, $A) $world.Log.Add("approve:$T"); $world.Approve } `
                -Upload { param($I) $world.Log.Add("upload:$($I.DocumentId)"); if ($I.DocumentId -in $world.FailUpload) { throw 'upload boom' }; @{ UploadedName = "$($I.FileName)"; Size = 42 } } `
                -WriteFields { param($I, $F) $world.Log.Add("write:$($I.DocumentId)"); if ($I.DocumentId -in $world.FailWrite) { throw 'write boom' }; $world.Fields[$I.DocumentId] = $F } `
                -Profile { param($I) $world.Log.Add("profile:$($I.DocumentId)"); if ($I.DocumentId -in $world.FailProfile) { throw 'profile boom' } } `
                -Index {
                    param($Ids)
                    $world.Log.Add("index:$($Ids -join ',')")
                    if ($world.IndexThrows) { throw 'index boom' }
                    if ($world.IndexResult) { return & $world.IndexResult $Ids }
                    [pscustomobject]@{ results = @($Ids | ForEach-Object { [pscustomobject]@{ documentId = $_; success = $true; chunksIndexed = 3; indexName = 'idx' } }) }
                } `
                -Say { param($Text, $Color) $world.Said.Add($Text) }
    }

    It 'Attach: uploads, writes sprk_filename and sprk_filesize, queues the profile, in that order, then indexes once' {
        $w = New-FilesWorld
        $c = Invoke-FilesRun $w @((New-FilesItem 'a' 'Attach' 'Doc a.docx'), (New-FilesItem 'b' 'Finish' 'Doc b.docx'), (New-FilesItem 'c' 'Done' $null))
        ($w.Log -join '|') | Should Be "connect|approve:sprk_document 'Doc a'|upload:a|write:a|profile:a|approve:sprk_document 'Doc b'|write:b|profile:b|index:a,b"
        $w.Fields['a'].sprk_filename | Should Be 'Doc a.docx'
        $w.Fields['a'].sprk_filesize | Should Be 42
        $w.Fields['b'].sprk_filename | Should Be 'Doc b.docx'
        $w.Fields['b'].ContainsKey('sprk_filesize') | Should Be $false
        $c.Attached | Should Be 1; $c.Reindexed | Should Be 1; $c.Errors | Should Be 0; $c.Planned | Should Be 0
    }
    It 'returns only the counts when the callbacks emit output (a real PATCH returns an object; it must not hide the errors)' {
        $items = @((New-FilesItem 'a' 'Attach' 'x'), (New-FilesItem 'b' 'Finish' 'y'))
        $r = Invoke-DemoDocumentFiles -Items $items -Connect { 'signed-in' } -Approve { param($T, $A) $true } `
            -Upload { param($I) @{ UploadedName = 'x.docx'; Size = 1 } } -WriteFields { param($I, $F) [pscustomobject]@{ status = 204 } } `
            -Profile { param($I) if ($I.DocumentId -eq 'b') { throw 'profile boom' }; 'queued' } `
            -Index { param($Ids) [pscustomobject]@{ results = @([pscustomobject]@{ documentId = 'a'; success = $true }) } } `
            -Say { param($Text, $Color) $Text }
        ($r -is [System.Collections.Specialized.OrderedDictionary]) | Should Be $true
        $r.Attached | Should Be 1
        $r.Reindexed | Should Be 1
        $r.Errors | Should Be 1
    }
    It 'Finish on a row that already has a file name writes nothing to Dataverse' {
        $w = New-FilesWorld
        $null = Invoke-FilesRun $w @((New-FilesItem 'b' 'Finish' $null))
        ($w.Log -join '|') | Should Be "connect|approve:sprk_document 'Doc b'|profile:b|index:b"
    }
    It 'a declined approval (or -WhatIf) runs no step for that document and counts it as planned' {
        $w = New-FilesWorld; $w.Approve = $false
        $c = Invoke-FilesRun $w @((New-FilesItem 'a' 'Attach' 'x'), (New-FilesItem 'b' 'Finish' 'y'))
        ($w.Log | Where-Object { $_ -notmatch '^(connect|approve:)' }).Count | Should Be 0
        $c.Planned | Should Be 2; $c.Attached | Should Be 0; $c.Errors | Should Be 0
    }
    It 'nothing to do: no sign-in, no call' {
        $w = New-FilesWorld
        $null = Invoke-FilesRun $w @((New-FilesItem 'c' 'Done' $null), (New-FilesItem 'd' 'Skip' $null))
        $w.Log.Count | Should Be 0
    }
    It 'a failed upload stops that document: no write, no profile, not indexed; the others go on' {
        $w = New-FilesWorld; $w.FailUpload = @('a')
        $c = Invoke-FilesRun $w @((New-FilesItem 'a' 'Attach' 'x'), (New-FilesItem 'b' 'Attach' 'y'))
        $w.Log -contains 'write:a' | Should Be $false
        $w.Log -contains 'profile:a' | Should Be $false
        $w.Log[-1] | Should Be 'index:b'
        $c.Errors | Should Be 1; $c.Attached | Should Be 1
        ($w.Said -join "`n") | Should Match "ERROR    'Doc a': upload boom"
    }
    It 'a failed sprk_filename write stops that document before the profile (the profile would fail on the file type)' {
        $w = New-FilesWorld; $w.FailWrite = @('a')
        $c = Invoke-FilesRun $w @((New-FilesItem 'a' 'Attach' 'x'))
        $w.Log -contains 'profile:a' | Should Be $false
        ($w.Log | Where-Object { $_ -like 'index:*' }).Count | Should Be 0
        $c.Errors | Should Be 1
    }
    It 'a failed profile request keeps the document out of the index call' {
        $w = New-FilesWorld; $w.FailProfile = @('a')
        $c = Invoke-FilesRun $w @((New-FilesItem 'a' 'Finish' $null), (New-FilesItem 'b' 'Finish' $null))
        $w.Log[-1] | Should Be 'index:b'
        $c.Errors | Should Be 1
    }
    It 'a per-document index failure, a document the index answer leaves out, and a failed index call are all errors' {
        $w = New-FilesWorld
        $w.IndexResult = { param($Ids) [pscustomobject]@{ results = @([pscustomobject]@{ documentId = 'a'; success = $false; errorMessage = "File type '' is not supported" }) } }
        $c = Invoke-FilesRun $w @((New-FilesItem 'a' 'Finish' $null), (New-FilesItem 'b' 'Finish' $null))
        $c.Errors | Should Be 2
        ($w.Said -join "`n") | Should Match "ERROR    index 'Doc a': File type '' is not supported"
        ($w.Said -join "`n") | Should Match "ERROR    index 'Doc b': the index answer did not mention it"
        $w2 = New-FilesWorld; $w2.IndexThrows = $true
        (Invoke-FilesRun $w2 @((New-FilesItem 'a' 'Finish' $null))).Errors | Should Be 1
    }
}

Describe 'Wait-DemoAuthCallback (the loopback sign-in listener)' {
    function Start-TestListener {
        $port = Get-DemoFreeLoopbackPort
        $l = [System.Net.HttpListener]::new(); $l.Prefixes.Add("http://localhost:$port/"); $l.Start()
        return @{ Listener = $l; Base = "http://localhost:$port" }
    }
    $script:Http = [System.Net.Http.HttpClient]::new()

    It 'ignores stray requests (other path, no state, wrong state, state in another case) and returns the code of the real redirect' {
        $t = Start-TestListener
        try {
            $stray = @(
                $script:Http.GetAsync("$($t.Base)/favicon.ico?state=S1aB&code=nope"),
                $script:Http.GetAsync("$($t.Base)/?code=nope"),
                $script:Http.GetAsync("$($t.Base)/?state=other&code=nope"),
                $script:Http.GetAsync("$($t.Base)/?state=s1ab&code=nope")
            )
            # Let the strays reach the listener first, then the real one.
            Start-Sleep -Milliseconds 300
            $good = $script:Http.GetAsync("$($t.Base)/?state=S1aB&code=the-code")
            $code = Wait-DemoAuthCallback -Listener $t.Listener -State 'S1aB' -TimeoutSeconds 20
            $code | Should Be 'the-code'
            $good.Wait(5000) | Out-Null
            [int]$good.Result.StatusCode | Should Be 200
            # The strays were sent first, so the listener answered each before it saw the real redirect.
            foreach ($s in $stray) { $s.Wait(5000) | Should Be $true; [int]$s.Result.StatusCode | Should Be 404 }
        }
        finally { $t.Listener.Stop(); $t.Listener.Close() }
    }
    It 'times out (it does not take a stray request as the sign-in)' {
        $t = Start-TestListener
        try {
            $null = $script:Http.GetAsync("$($t.Base)/?state=wrong&code=x")
            { Wait-DemoAuthCallback -Listener $t.Listener -State 'S1aB' -TimeoutSeconds 2 } | Should Throw 'No sign-in came back within 2 s.'
        }
        finally { $t.Listener.Stop(); $t.Listener.Close() }
    }
    It 'a matching redirect that carries an error ends the sign-in, and the printed text has no control characters' {
        $t = Start-TestListener
        try {
            $desc = [uri]::EscapeDataString("bad`e[31mred")
            $null = $script:Http.GetAsync("$($t.Base)/?state=S1aB&error=access_denied&error_description=$desc")
            $err = $null
            try { $null = Wait-DemoAuthCallback -Listener $t.Listener -State 'S1aB' -TimeoutSeconds 20 } catch { $err = $_.Exception.Message }
            $err | Should Be 'Sign-in refused: access_denied bad[31mred'
        }
        finally { $t.Listener.Stop(); $t.Listener.Close() }
    }
}

# ---------------------------------------------------------------------------------------------------------------------------
# W6: -Personas. The dataset section, the pure functions, the runner, and the loader entry against a fake Dataverse.
# ---------------------------------------------------------------------------------------------------------------------------

Describe 'Personas in the dataset (Test-DemoPersonas)' {
    It 'the dataset names the three internal people as personas, each an internal contact (Meridian Corp)' {
        $d = Get-FreshDataset
        (@($d.personas | ForEach-Object { "$($_.key)=$($_.contact)" }) -join ',') | Should Be 'gc=ct-chen,agc=ct-webb,legalops=ct-raman'
        foreach ($p in $d.personas) { (@($d.contacts | Where-Object { $_.key -eq $p.contact })[0].links.organization) | Should Be 'org-meridian' }
        @(Test-DemoPersonas -Dataset $d).Count | Should Be 0
    }
    It 'MUST FIRE on a missing key, a duplicate key, an unknown contact, a contact used twice and a missing role' {
        foreach ($case in @(
                @{ P = @([pscustomobject]@{ contact = 'ct-chen'; role = 'r' }); M = 'has no key' },
                @{ P = @([pscustomobject]@{ key = 'a'; contact = 'ct-chen'; role = 'r' }, [pscustomobject]@{ key = 'a'; contact = 'ct-webb'; role = 'r' }); M = 'duplicate persona key' },
                @{ P = @([pscustomobject]@{ key = 'a'; contact = 'ct-nobody'; role = 'r' }); M = "contact 'ct-nobody' is not a row key" },
                @{ P = @([pscustomobject]@{ key = 'a'; contact = 'ct-chen'; role = 'r' }, [pscustomobject]@{ key = 'b'; contact = 'ct-chen'; role = 'r' }); M = "already persona 'a'" },
                @{ P = @([pscustomobject]@{ key = 'a'; contact = 'ct-chen' }); M = 'role is missing' })) {
            $d = Get-FreshDataset
            $d.personas = $case.P
            (@(Test-DemoDataset -Dataset $d) -join "`n") | Should Match $case.M
        }
    }
    It 'MUST NOT FIRE when the section is absent (a dataset without personas stays valid)' {
        $d = Get-FreshDataset
        $d.PSObject.Properties.Remove('personas')
        @(Test-DemoPersonas -Dataset $d).Count | Should Be 0
    }
}

Describe 'Get-DemoPersonaRowOwners (which rows a persona owns)' {
    $d = Get-FreshDataset
    $o = Get-DemoPersonaRowOwners -Dataset $d
    It 'matters and projects follow their internal lawyer, events and to-dos their assignee' {
        $o['matters']['mt-pinnacle'] | Should Be 'gc'
        $o['matters']['mt-contoso'] | Should Be 'agc'
        $o['projects']['pj-gdpr'] | Should Be 'legalops'
        $o['todos']['td-04'] | Should Be 'legalops'
        $o['events']['ev-09'] | Should Be 'agc'
    }
    It 'documents follow their matter or project' {
        $o['documents']['dc-10'] | Should Be 'gc'          # mt-pinnacle
        $o['documents']['dc-09'] | Should Be 'legalops'    # pj-vendor
        $o['documents']['dc-01'] | Should Be 'agc'         # mt-contoso
    }
    It 'MUST NOT give a persona a row of outside counsel, a communication (read at Basic depth: it would vanish for everyone else), a contact or an organization' {
        $o['events'].ContainsKey('ev-08') | Should Be $false   # assigned to ct-park (Baker & Associates)
        $o.Contains('communications') | Should Be $false
        $o.Contains('contacts') | Should Be $false
        $o.Contains('organizations') | Should Be $false
    }
}

Describe 'Resolve-DemoPersonaUsers (which user a persona is)' {
    $personas = @([pscustomobject]@{ key = 'gc'; contact = 'c1'; role = 'GC' }, [pscustomobject]@{ key = 'ops'; contact = 'c2'; role = 'Ops' })
    $contacts = @([pscustomobject]@{ key = 'c1'; fields = [pscustomobject]@{ firstname = 'Sarah'; lastname = 'Chen' } }, [pscustomobject]@{ key = 'c2'; fields = [pscustomobject]@{ firstname = 'Priya'; lastname = 'Raman' } })
    function U($id, $name, $mail = '', $upn = '', $pc = $null) { [pscustomobject]@{ systemuserid = $id; fullname = $name; internalemailaddress = $mail; domainname = $upn; _sprk_primarycontact_value = $pc } }

    It 'matches by name, ignoring the unlicensed-guest "# " prefix, case and extra spaces; returns the id and the link lower case' {
        $r = Resolve-DemoPersonaUsers -Personas $personas -Contacts $contacts -Users @((U 'AAA' '#  sarah   CHEN' -pc 'CCC'))
        $gc = $r.Bindings[0]
        $gc.UserId | Should Be 'aaa'
        $gc.UserName | Should Be 'sarah   CHEN'
        $gc.PrimaryContactId | Should Be 'ccc'
        $gc.Problem | Should BeNullOrEmpty
        $r.Bindings[1].Problem | Should Match "no enabled user named 'Priya Raman'"
    }
    It 'MUST FIRE: two users with the persona''s name match nobody (and say how to choose)' {
        $r = Resolve-DemoPersonaUsers -Personas $personas -Contacts $contacts -Users @((U 'a' 'Sarah Chen'), (U 'b' 'Sarah Chen'))
        $r.Bindings[0].UserId | Should BeNullOrEmpty
        $r.Bindings[0].Problem | Should Match '2 users named .*-PersonaUser'
    }
    It '-PersonaUser picks the user by e-mail or UPN instead of the name, case-insensitively' {
        $users = @((U 'a' 'Jane Smith' 'jane@acme.example' 'jane_acme#EXT#@spaarke.example'), (U 'b' 'Sarah Chen'))
        (Resolve-DemoPersonaUsers -Personas $personas -Contacts $contacts -Users $users -Overrides @{ gc = 'JANE@acme.example' }).Bindings[0].UserId | Should Be 'a'
        (Resolve-DemoPersonaUsers -Personas $personas -Contacts $contacts -Users $users -Overrides @{ gc = 'jane_acme#ext#@spaarke.example' }).Bindings[0].UserId | Should Be 'a'
        $r = Resolve-DemoPersonaUsers -Personas $personas -Contacts $contacts -Users $users -Overrides @{ gc = 'JANE@acme.example' }
        $r.Bindings[0].Explicit | Should Be $true
        $r.Bindings[1].Explicit | Should Be $false
        $r.Problems.Count | Should Be 0
    }
    It 'MUST FIRE: a -PersonaUser that matches no user, or two, is a problem that stops the run (not a quiet NOT MATCHED)' {
        $none = Resolve-DemoPersonaUsers -Personas $personas -Contacts $contacts -Users @((U 'a' 'Sarah Chen')) -Overrides @{ gc = 'nobody@x' }
        $none.Bindings[0].Problem | Should Match "with e-mail or UPN 'nobody@x'"
        $none.Problems[0] | Should Match "-PersonaUser gc = 'nobody@x': no enabled user"
        $two = Resolve-DemoPersonaUsers -Personas $personas -Contacts $contacts -Users @((U 'a' 'A' 'x@y'), (U 'b' 'B' '' 'x@y')) -Overrides @{ ops = 'x@y' }
        $two.Problems[0] | Should Match "-PersonaUser ops = 'x@y': 2 users"
    }
    It 'MUST NOT FIRE: a persona with no name match and no -PersonaUser is reported on its binding, not as a run-stopping problem' {
        (Resolve-DemoPersonaUsers -Personas $personas -Contacts $contacts -Users @()).Problems.Count | Should Be 0
    }
    It 'MUST FIRE: an override for a key that is not a persona is a problem of its own' {
        (Resolve-DemoPersonaUsers -Personas $personas -Contacts $contacts -Users @() -Overrides @{ ceo = 'x@y' }).Problems[0] | Should Match "names 'ceo', which is not a persona"
    }
    It 'MUST FIRE: one user for two personas binds neither' {
        $r = Resolve-DemoPersonaUsers -Personas $personas -Contacts $contacts -Users @((U 'a' 'Sarah Chen' 'sarah@x')) -Overrides @{ ops = 'sarah@x' }
        foreach ($b in $r.Bindings) { $b.UserId | Should BeNullOrEmpty; $b.Problem | Should Match 'same user matches personas gc, ops' }
    }
}

Describe 'Get-DemoPersonaPlan (what -Personas would do)' {
    $team = 'TEAM-1'
    function B($key, $user, $pc = $null, $problem = $null, [switch]$Explicit) { [pscustomobject]@{ Key = $key; Name = "Name $key"; ContactKey = "c-$key"; UserId = $user; UserName = "User $key"; PrimaryContactId = $pc; Explicit = [bool]$Explicit; Problem = $problem } }
    function New-PlanRow($id, $owner) { @{ Id = $id; Name = "Row $id"; OwnerId = $owner; EntitySet = 'sprk_matters'; Logical = 'sprk_matter' } }

    It 'links an unlinked user, leaves a correct link as Done, and never replaces another contact (Conflict)' {
        $plan = @(Get-DemoPersonaPlan -Bindings @((B 'a' 'u1'), (B 'b' 'u2' 'cid-b'), (B 'c' 'u3' 'other')) -RowOwners @{} -Rows @{} -ContactIds @{ 'c-a' = 'CID-A'; 'c-b' = 'cid-b'; 'c-c' = 'cid-c' } -ContactHolders @{ 'cid-b' = @('U2') } -ContactUsers @{} -UserContacts @{} -LoadOwnerId $team)
        (@($plan | ForEach-Object { "$($_.Kind):$($_.Persona):$($_.Action)" }) -join ',') | Should Be 'Link:a:Link,BackLink:a:Link,Link:b:Done,BackLink:b:Link,Link:c:Conflict'
        $plan[0].ContactId | Should Be 'cid-a'
        $plan[1].ContactId | Should Be 'cid-a'
        $plan[1].UserId | Should Be 'u1'
        $plan[4].Reason | Should Match 'already linked to another contact'
    }
    It 'points the contact back at the user (Done when it already does); MUST FIRE: either direction makes a contact Taken and a user Conflict; MUST NOT FIRE on the persona contact''s own back-link' {
        $owners = [ordered]@{ matters = @{ m1 = 'b'; m2 = 'c'; m3 = 'e' } }
        $rows = @{ matters = @{ m1 = (New-PlanRow 'id1' 'team-1'); m2 = (New-PlanRow 'id2' 'team-1'); m3 = (New-PlanRow 'id3' 'team-1') } }
        $binds = @((B 'a' 'u1'), (B 'b' 'u2'), (B 'c' 'u3'), (B 'd' 'u4'), (B 'e' 'u5' -Explicit))
        $ids = @{ 'c-a' = 'cid-a'; 'c-b' = 'cid-b'; 'c-c' = 'cid-c'; 'c-d' = 'cid-d'; 'c-e' = 'cid-e' }
        $plan = @(Get-DemoPersonaPlan -Bindings $binds -RowOwners $owners -Rows $rows -ContactIds $ids -ContactHolders @{} -ContactUsers @{ 'cid-a' = 'U1'; 'cid-b' = 'X9'; 'cid-c' = ''; 'cid-d' = 'u4' } -UserContacts @{ 'u3' = @('CID-OTHER'); 'u4' = @('cid-d'); 'u5' = @('cid-own') } -LoadOwnerId $team)
        (@($plan | ForEach-Object { "$($_.Kind):$($_.Persona):$($_.Action)" }) -join ',') | Should Be 'Link:a:Link,BackLink:a:Done,Link:b:Taken,Link:c:Conflict,Link:d:Link,BackLink:d:Done,Link:e:Conflict,Assign:b:Unbound,Assign:c:Unbound,Assign:e:Assign'
        $plan[2].Reason | Should Match "another user \(x9\).*System User"
        $plan[3].Reason | Should Match 'another contact \(cid-other\).*likely a real person'
        $plan[6].Reason | Should Match 'rows still go to the user -PersonaUser named'
    }
    It 'MUST NOT point a contact at a user whose own link is not Link or Done (Conflict, Taken, Skip, Unbound)' {
        $plan = @(Get-DemoPersonaPlan -Bindings @((B 'a' 'u1' 'own' -Explicit), (B 'b' 'u2'), (B 'c' 'u3'), (B 'd' $null $null 'no user')) -RowOwners @{} -Rows @{} -ContactIds @{ 'c-a' = 'cid-a'; 'c-b' = 'cid-b' } -ContactHolders @{ 'cid-b' = @('x1') } -ContactUsers @{} -UserContacts @{} -LoadOwnerId $team)
        @($plan | Where-Object { $_.Kind -eq 'BackLink' }).Count | Should Be 0
    }
    It 'skips the link when the contact is not loaded, and reports an unmatched persona as Unbound' {
        $plan = @(Get-DemoPersonaPlan -Bindings @((B 'a' 'u1'), (B 'b' $null $null 'no user')) -RowOwners @{} -Rows @{} -ContactIds @{} -ContactHolders @{} -ContactUsers @{} -UserContacts @{} -LoadOwnerId $team)
        $plan[0].Action | Should Be 'Skip'
        $plan[1].Action | Should Be 'Unbound'
    }
    It 'MUST FIRE: a contact another user already holds is Taken (even when this user is linked too), and the persona''s rows stay put' {
        $owners = [ordered]@{ matters = @{ m1 = 'a'; m2 = 'b' } }
        $rows = @{ matters = @{ m1 = (New-PlanRow 'id1' 'team-1'); m2 = (New-PlanRow 'id2' 'team-1') } }
        $plan = @(Get-DemoPersonaPlan -Bindings @((B 'a' 'u1'), (B 'b' 'u2' 'cid-b' -Explicit)) -RowOwners $owners -Rows $rows -ContactIds @{ 'c-a' = 'cid-a'; 'c-b' = 'cid-b' } -ContactHolders @{ 'cid-a' = @('X1'); 'cid-b' = @('u2', 'x2') } -ContactUsers @{} -UserContacts @{} -LoadOwnerId $team)
        (@($plan | ForEach-Object { "$($_.Kind):$($_.Persona):$($_.Action)" }) -join ',') | Should Be 'Link:a:Taken,Link:b:Taken,Assign:a:Unbound,Assign:b:Unbound'
        $plan[0].Reason | Should Match 'another user \(x1\) is already linked'
        $plan[1].Reason | Should Match 'another user \(x2\)'
        $plan[2].Reason | Should Match "link is Taken"
    }
    It 'MUST FIRE: a name-matched user linked to another contact (likely a real person) gets none of the rows; MUST NOT FIRE when -PersonaUser named that user' {
        $owners = [ordered]@{ matters = @{ m1 = 'a'; m2 = 'b' } }
        $rows = @{ matters = @{ m1 = (New-PlanRow 'id1' 'team-1'); m2 = (New-PlanRow 'id2' 'team-1') } }
        $plan = @(Get-DemoPersonaPlan -Bindings @((B 'a' 'u1' 'own'), (B 'b' 'u2' 'own2' -Explicit)) -RowOwners $owners -Rows $rows -ContactIds @{ 'c-a' = 'cid-a'; 'c-b' = 'cid-b' } -ContactHolders @{} -ContactUsers @{} -UserContacts @{} -LoadOwnerId $team)
        (@($plan | ForEach-Object { "$($_.Kind):$($_.Persona):$($_.Action)" }) -join ',') | Should Be 'Link:a:Conflict,Link:b:Conflict,Assign:a:Unbound,Assign:b:Assign'
        $plan[0].Reason | Should Match 'likely a real person'
        $plan[1].Reason | Should Match 'rows still go to the user -PersonaUser named'
    }
    It 'MUST FIRE: a persona whose contact is not loaded gets no rows either' {
        $plan = @(Get-DemoPersonaPlan -Bindings @((B 'a' 'u1')) -RowOwners ([ordered]@{ matters = @{ m1 = 'a' } }) -Rows @{ matters = @{ m1 = (New-PlanRow 'id1' 'team-1') } } -ContactIds @{} -ContactHolders @{} -ContactUsers @{} -UserContacts @{} -LoadOwnerId $team)
        (@($plan | ForEach-Object { $_.Action }) -join ',') | Should Be 'Skip,Unbound'
    }
    It 'assigns a row the load''s team owns; Done when the persona owns it; Changed (left alone) when someone else does; Missing when not loaded' {
        $owners = [ordered]@{ matters = @{ m1 = 'a'; m2 = 'a'; m3 = 'a'; m4 = 'a'; m5 = 'b' } }
        $rows = @{ matters = @{ m1 = (New-PlanRow 'id1' 'team-1'); m2 = (New-PlanRow 'id2' 'U1'); m3 = (New-PlanRow 'id3' 'someone'); m5 = (New-PlanRow 'id5' 'team-1') } }
        $plan = @(Get-DemoPersonaPlan -Bindings @((B 'a' 'u1'), (B 'b' $null $null 'no user')) -RowOwners $owners -Rows $rows -ContactIds @{ 'c-a' = 'x' } -ContactHolders @{} -ContactUsers @{} -UserContacts @{} -LoadOwnerId $team | Where-Object { $_.Kind -eq 'Assign' })
        (@($plan | ForEach-Object { "$($_.RowKey):$($_.Action)" }) -join ',') | Should Be 'm1:Assign,m2:Done,m3:Changed,m4:Missing,m5:Unbound'
        $plan[0].RowId | Should Be 'id1'
        $plan[0].EntitySet | Should Be 'sprk_matters'
        $plan[0].UserId | Should Be 'u1'
        $plan[2].Reason | Should Match 'left alone'
    }
}

Describe 'Invoke-DemoPersonas (the runner, against fakes)' {
    function I($kind, $action, $name) { [pscustomobject]@{ Kind = $kind; Action = $action; Persona = 'gc'; Name = $name; Section = 'matters'; Logical = 'sprk_matter'; UserName = 'Sarah Chen'; UserId = 'u1'; ContactId = 'c1'; RowId = $name; EntitySet = 'sprk_matters' } }
    $items = @((I 'Link' 'Link' 'Sarah'), (I 'Assign' 'Assign' 'm1'), (I 'Assign' 'Done' 'm2'), (I 'Assign' 'Changed' 'm3'), (I 'Assign' 'Unbound' 'm4'), (I 'Assign' 'Assign' 'm5'))

    It 'writes only after -Approve, links before it assigns, and counts every action' {
        $log = New-Object System.Collections.Generic.List[string]
        $c = Invoke-DemoPersonas -Items $items -Approve { param($T, $A) $log.Add("approve:$T"); $true } -Link { param($I) $log.Add("link:$($I.UserId)>$($I.ContactId)") } -BackLink { param($I) $log.Add('backlink') } -Assign { param($I) $log.Add("assign:$($I.RowId)") }
        ($log -join '|') | Should Be "approve:systemuser 'Sarah Chen'|link:u1>c1|approve:sprk_matter 'm1'|assign:m1|approve:sprk_matter 'm5'|assign:m5"
        "$($c.Linked)/$($c.Assigned)/$($c.Done)/$($c.Skipped)/$($c.Planned)/$($c.Errors)" | Should Be '1/2/1/2/0/0'
    }
    It 'MUST NOT write when -Approve says no (-WhatIf): every write is Planned' {
        $writes = 0
        $c = Invoke-DemoPersonas -Items ($items + @(I 'BackLink' 'Link' 'Sarah')) -Approve { param($T, $A) $false } -Link { param($I) $writes++ } -BackLink { param($I) $writes++ } -Assign { param($I) $writes++ }
        $writes | Should Be 0
        $c.Planned | Should Be 4
    }
    It 'a back-link is approved for the contact, written through -BackLink only, and a failure is an error' {
        $log = New-Object System.Collections.Generic.List[string]
        $back = @((I 'BackLink' 'Link' 'Sarah'), (I 'BackLink' 'Done' 'Sarah'), (I 'BackLink' 'Conflict' 'Sarah'))
        $c = Invoke-DemoPersonas -Items $back -Approve { param($T, $A) $log.Add("approve:$T"); $true } -Link { param($I) $log.Add('link') } -BackLink { param($I) $log.Add("backlink:$($I.ContactId)>$($I.UserId)") } -Assign { param($I) $log.Add('assign') }
        ($log -join '|') | Should Be "approve:contact 'Sarah'|backlink:c1>u1"
        "$($c.Linked)/$($c.BackLinked)/$($c.Done)/$($c.Skipped)/$($c.Errors)" | Should Be '0/1/1/1/0'
        $f = Invoke-DemoPersonas -Items $back -Approve { param($T, $A) $true } -Link { param($I) } -BackLink { param($I) throw 'boom' } -Assign { param($I) }
        $f.Errors | Should Be 1
    }
    It 'a failed link is an error but the persona''s rows are still assigned; callback output never replaces the counts' {
        $c = Invoke-DemoPersonas -Items $items -Approve { param($T, $A) $true } -Link { param($I) throw 'link boom' } -BackLink { param($I) } -Assign { param($I) [pscustomobject]@{ status = 204 } } -Say { param($Text, $Color) $Text }
        ($c -is [System.Collections.Specialized.OrderedDictionary]) | Should Be $true
        $c.Errors | Should Be 1
        $c.Assigned | Should Be 2
    }
}

Describe 'The loader entry with -Personas (fake az and fake Dataverse; no network)' {
    $acme = 'https://spaarke-acme.crm.dynamics.com'
    $admin = 'https://spaarke-admin.crm.dynamics.com'
    $bu = 'bbbbbbbb-0000-4000-8000-000000000001'
    $team = 'aaaaaaaa-0000-4000-8000-000000000001'
    $sarah = 'dddddddd-0000-4000-8000-000000000001'
    function RegRow($type) { [pscustomobject]@{ sprk_name = 'ACME Corp'; sprk_customerid = 'acme'; sprk_dataverseurl = $acme; sprk_environmenttype = $type; sprk_isactive = $true; sprk_businessunitname = 'ACME Corp' } }
    function New-PersonaWorld {
        param($Dataset, [object[]]$Users)
        $tag = Get-DemoImportSequenceNumber
        $rows = @{}
        $n = 0
        foreach ($spec in (Get-DemoTableSpecs)) {
            $list = New-Object System.Collections.Generic.List[object]
            foreach ($row in @($Dataset.($spec.Section))) {
                $n++
                $r = @{ importsequencenumber = $tag; _ownerid_value = $team }
                $r[$spec.IdColumn] = ('00000000-0000-4000-9000-{0:d12}' -f $n)
                $r[$spec.NaturalKey] = Get-DemoNaturalKeyValue -Spec $spec -Row $row
                $list.Add($r)
            }
            $rows[$spec.EntitySet] = $list.ToArray()
        }
        $rows['businessunits'] = @(@{ businessunitid = $bu; name = 'ACME Corp'; _parentbusinessunitid_value = 'cccccccc-0000-4000-8000-000000000001'; isdisabled = $false })
        $rows['teams'] = @(@{ teamid = $team; name = 'ACME Corp'; _businessunitid_value = $bu; teamtype = 0; isdefault = $true })
        $rows['systemusers'] = @($Users)
        return @{ Rows = $rows }
    }
    function Test-FakeFilter($row, [string]$filter) {
        if (-not $filter) { return $true }
        foreach ($any in ($filter -split ' or ')) {
            $all = $true
            foreach ($term in ($any -split ' and ')) {
                if ($term.Trim().Trim('(', ')') -notmatch "^(\w+) eq '?(.*?)'?$") { throw "fake: cannot read filter term '$term'" }
                $want = $Matches[2].ToLowerInvariant()
                $have = if ($null -eq $row[$Matches[1]]) { 'null' } else { "$($row[$Matches[1]])".ToLowerInvariant() }
                if ($have -ne $want) { $all = $false }
            }
            if ($all) { return $true }
        }
        return $false
    }
    function az {
        $global:LASTEXITCODE = 0
        if ("$args" -match 'account show') { return '{"user":{"name":"operator@example.com","type":"user"}}' }
        if ("$args" -match 'get-access-token') { return 'fake-token' }
        $global:LASTEXITCODE = 1
    }
    function Invoke-RestMethod {
        param([string]$Uri, [string]$Method = 'GET', $Headers, $Body, $ContentType, [string]$ResponseHeadersVariable)
        $pf = $global:PersonaFake
        $pf.Calls.Add([pscustomobject]@{ Method = $Method; Uri = $Uri; Body = $Body })
        $path = [uri]::UnescapeDataString($Uri.Substring($Uri.IndexOf('/api/data/v9.2/') + '/api/data/v9.2/'.Length))
        if ($Method -eq 'PATCH') {
            if ($path -notmatch '^(\w+)\(([0-9a-f-]{36})\)$') { throw "fake: unexpected PATCH $path" }
            $set = $Matches[1]; $id = $Matches[2]
            if ($pf.FailAssign -and $set -ne 'systemusers') { throw 'fake: 403 the principal has no Read privilege on this table' }
            $idCol = if ($set -eq 'systemusers') { 'systemuserid' } else { @(Get-DemoTableSpecs | Where-Object { $_.EntitySet -eq $set })[0].IdColumn }
            $row = @($pf.World.Rows[$set] | Where-Object { $_[$idCol] -eq $id })[0]
            $b = $Body | ConvertFrom-Json
            foreach ($p in $b.PSObject.Properties) {
                if ($p.Name -eq 'ownerid@odata.bind' -and "$($p.Value)" -match '\(([0-9a-f-]{36})\)') { $row['_ownerid_value'] = $Matches[1] }
                elseif ($p.Name -eq 'sprk_PrimaryContact@odata.bind' -and "$($p.Value)" -match '\(([0-9a-f-]{36})\)') { $row['_sprk_primarycontact_value'] = $Matches[1] }
                elseif ($set -eq 'contacts' -and $p.Name -eq 'sprk_SystemUser@odata.bind' -and "$($p.Value)" -match '^/systemusers\(([0-9a-f-]{36})\)$') { $row['_sprk_systemuser_value'] = $Matches[1] }
                else { throw "fake: unexpected PATCH body $Body" }
            }
            return $null
        }
        if ($Method -ne 'GET') { throw "fake: unexpected $Method $path" }
        if ($Uri.StartsWith($admin)) { return @{ value = @($pf.Registry) } }
        if ($path -eq 'WhoAmI') { return @{ UserId = '22222222-2222-4222-8222-222222222222' } }
        if ($path -match 'systemuserroles_association') { return @{ value = @(@{ name = 'System Administrator' }) } }
        if ($path -match 'teammembership_association') { return @{ value = @() } }
        if ($path -match '\$top=1') { return @{ value = @() } }
        if ($path -match "^EntityDefinitions\(LogicalName='systemuser'\)/ManyToOneRelationships") {
            if ($pf.NoNav) { return @{ value = @() } }
            return @{ value = @([pscustomobject]@{ ReferencingAttribute = 'sprk_primarycontact'; ReferencingEntityNavigationPropertyName = 'sprk_PrimaryContact' }) }
        }
        if ($path -match "^EntityDefinitions\(LogicalName='contact'\)/ManyToOneRelationships") {
            if ($pf.NoContactNav) { return @{ value = @() } }
            return @{ value = @([pscustomobject]@{ ReferencingAttribute = 'sprk_systemuser'; ReferencingEntityNavigationPropertyName = 'sprk_SystemUser' }) }
        }
        if ($path -match '^(\w+)\?\$select=[^&]*(?:&\$filter=(.*))?$') {
            $set = $Matches[1]; $filter = $Matches[2]
            return @{ value = @(@($pf.World.Rows[$set]) | Where-Object { $null -ne $_ } | Where-Object { Test-FakeFilter $_ $filter } | ForEach-Object { New-Object psobject -Property $_ }) }
        }
        throw "fake: unexpected path $path"
    }
    function Invoke-PersonaLoader {
        param([hashtable]$Params, $World, [int]$Type = 1, [switch]$NoNav, [switch]$NoContactNav, [switch]$FailAssign)
        $global:PersonaFake = @{ Calls = (New-Object System.Collections.Generic.List[object]); World = $World; Registry = @((RegRow $Type)); NoNav = [bool]$NoNav; NoContactNav = [bool]$NoContactNav; FailAssign = [bool]$FailAssign }
        $err = $null
        $global:LASTEXITCODE = 0
        try { & $script:Loader @Params -RegistryUrl $admin -Confirm:$false *> $null } catch { $err = "$_" }
        return @{ Error = $err; Exit = $global:LASTEXITCODE; Calls = $global:PersonaFake.Calls.ToArray() }
    }
    function Get-Writes($r) { @($r.Calls | Where-Object { $_.Method -ne 'GET' }) }
    function User($id, $name, $buId = $bu, $disabled = $false, $mail = '', $appId = $null, $pc = $null) { @{ systemuserid = $id; fullname = $name; internalemailaddress = $mail; domainname = ''; _businessunitid_value = $buId; isdisabled = $disabled; applicationid = $appId; _sprk_primarycontact_value = $pc } }
    function Get-ChenId($world) { @($world.Rows['contacts'] | Where-Object { $_.emailaddress1 -eq (@($dataset.contacts | Where-Object { $_.key -eq 'ct-chen' })[0].fields.emailaddress1) })[0].contactid }
    $dataset = Get-FreshDataset
    $gcRows = 0
    $owners = Get-DemoPersonaRowOwners -Dataset $dataset
    foreach ($s in $owners.Keys) { $gcRows += @($owners[$s].Values | Where-Object { $_ -eq 'gc' }).Count }

    It 'MUST FIRE: a Production registry row is refused before the target is read or written' {
        $r = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true } -World (New-PersonaWorld $dataset @((User $sarah '# Sarah Chen'))) -Type 6
        $r.Error | Should Match 'REFUSED'
        @($r.Calls | Where-Object { $_.Uri.StartsWith($acme) }).Count | Should Be 0
    }
    It 'links Sarah Chen to her contact and gives her exactly her rows the team owns; not a user of another unit, not a disabled one, not an application user, not a hand-changed row; a re-run writes nothing' {
        $world = New-PersonaWorld $dataset @((User $sarah '# Sarah Chen'), (User 'eeeeeeee-0000-4000-8000-000000000002' 'Marcus Webb' 'ffffffff-0000-4000-8000-000000000009'), (User 'eeeeeeee-0000-4000-8000-000000000003' 'Priya Raman' $bu $true), (User 'eeeeeeee-0000-4000-8000-000000000004' 'Priya Raman' $bu $false '' '12121212-0000-4000-8000-000000000001'))
        $atlas = @($world.Rows['sprk_matters'] | Where-Object { $_.sprk_matternumber -eq (@($dataset.matters | Where-Object { $_.key -eq 'mt-atlas' })[0].fields.sprk_matternumber) })[0]
        $atlas['_ownerid_value'] = '99999999-0000-4000-8000-000000000001'
        $chen = @($world.Rows['contacts'] | Where-Object { $_.emailaddress1 -eq (@($dataset.contacts | Where-Object { $_.key -eq 'ct-chen' })[0].fields.emailaddress1) })[0]

        $first = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true } -World $world
        $first.Error | Should BeNullOrEmpty
        $first.Exit | Should Be 0
        $writes = @(Get-Writes $first)
        @($writes | Where-Object { $_.Method -ne 'PATCH' }).Count | Should Be 0
        $links = @($writes | Where-Object { $_.Uri -match '/systemusers\(' })
        $links.Count | Should Be 1
        $links[0].Uri | Should Be "$acme/api/data/v9.2/systemusers($sarah)"
        ($links[0].Body | ConvertFrom-Json).'sprk_PrimaryContact@odata.bind' | Should Be "/contacts($($chen.contactid))"
        $backs = @($writes | Where-Object { $_.Uri -match '/contacts\(' })
        $backs.Count | Should Be 1
        $backs[0].Uri | Should Be "$acme/api/data/v9.2/contacts($($chen.contactid))"
        ($backs[0].Body | ConvertFrom-Json).'sprk_SystemUser@odata.bind' | Should Be "/systemusers($sarah)"
        $assigns = @($writes | Where-Object { $_.Uri -notmatch '/systemusers\(|/contacts\(' })
        $assigns.Count | Should Be ($gcRows - 1)
        foreach ($a in $assigns) { ($a.Body | ConvertFrom-Json).'ownerid@odata.bind' | Should Be "/systemusers($sarah)" }
        $atlas['_ownerid_value'] | Should Be '99999999-0000-4000-8000-000000000001'

        $second = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true } -World $world
        $second.Error | Should BeNullOrEmpty
        @(Get-Writes $second).Count | Should Be 0
    }
    It '-WhatIf writes nothing' {
        $r = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true; WhatIf = $true } -World (New-PersonaWorld $dataset @((User $sarah 'Sarah Chen')))
        $r.Error | Should BeNullOrEmpty
        @(Get-Writes $r).Count | Should Be 0
    }
    It 'MUST FIRE: a refused assign (for example no privilege on the table) ends the run with exit 1' {
        $r = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true } -World (New-PersonaWorld $dataset @((User $sarah 'Sarah Chen'))) -FailAssign
        $r.Error | Should BeNullOrEmpty
        $r.Exit | Should Be 1
    }
    It 'MUST FIRE: when a user outside the candidate list (here a disabled user of another unit) holds the persona''s contact, Sarah is neither linked nor given rows' {
        $world = New-PersonaWorld $dataset @((User $sarah 'Sarah Chen'))
        $world.Rows['systemusers'] += @(User 'eeeeeeee-0000-4000-8000-000000000005' 'Old Sarah' 'ffffffff-0000-4000-8000-000000000009' $true '' $null (Get-ChenId $world))
        $r = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true } -World $world
        $r.Error | Should BeNullOrEmpty
        @(Get-Writes $r).Count | Should Be 0
    }
    It 'MUST FIRE: a -PersonaUser address that matches no user stops before any write' {
        $r = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true; PersonaUser = @{ gc = 'nobody@acme.example' } } -World (New-PersonaWorld $dataset @((User $sarah 'Sarah Chen')))
        $r.Error | Should Match 'Fix -PersonaUser'
        @(Get-Writes $r).Count | Should Be 0
    }
    It 'MUST FIRE: one user claimed by the name match and by -PersonaUser for another persona owns nothing' {
        $r = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true; PersonaUser = @{ agc = 'sarah@acme.example' } } -World (New-PersonaWorld $dataset @((User $sarah 'Sarah Chen' $bu $false 'sarah@acme.example')))
        $r.Error | Should BeNullOrEmpty
        @(Get-Writes $r).Count | Should Be 0
    }
    It 'MUST FIRE: an unknown -PersonaUser key, -PersonaUser without -Personas, and a target with no sprk_primarycontact stop before any write' {
        $world = New-PersonaWorld $dataset @((User $sarah 'Sarah Chen'))
        $a = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true; PersonaUser = @{ ceo = 'x@y' } } -World $world
        $a.Error | Should Match 'Fix -PersonaUser'
        $b = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; PersonaUser = @{ gc = 'x@y' } } -World $world
        $b.Error | Should Match '-PersonaUser belongs to -Personas'
        $c = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true } -World $world -NoNav
        $c.Error | Should Match 'no systemuser.sprk_primarycontact'
        $d = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true } -World $world -NoContactNav
        $d.Error | Should Match 'no contact.sprk_systemuser'
        foreach ($r in $a, $b, $c, $d) { @(Get-Writes $r).Count | Should Be 0 }
    }
    It 'MUST FIRE: a persona contact whose System User names another user is Taken: nothing is linked, repointed or re-owned (even for a user named with -PersonaUser)' {
        $world = New-PersonaWorld $dataset @((User $sarah 'Sarah Chen' $bu $false 'sarah@acme.example'))
        $chen = @($world.Rows['contacts'] | Where-Object { $_.contactid -eq (Get-ChenId $world) })[0]
        $chen['_sprk_systemuser_value'] = '77777777-0000-4000-8000-000000000001'
        $r = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true; PersonaUser = @{ gc = 'sarah@acme.example' } } -World $world
        $r.Error | Should BeNullOrEmpty
        @(Get-Writes $r).Count | Should Be 0
        $chen['_sprk_systemuser_value'] | Should Be '77777777-0000-4000-8000-000000000001'
    }
    It 'MUST FIRE: a name-matched user whom another contact already names (their own contact) gets no link and no rows' {
        $world = New-PersonaWorld $dataset @((User $sarah 'Sarah Chen'))
        $other = @($world.Rows['contacts'] | Where-Object { $_.contactid -ne (Get-ChenId $world) })[0]
        $other['_sprk_systemuser_value'] = $sarah
        $r = Invoke-PersonaLoader -Params @{ CustomerId = 'acme'; Personas = $true } -World $world
        $r.Error | Should BeNullOrEmpty
        @(Get-Writes $r).Count | Should Be 0
    }
}

# ---------------------------------------------------------------------------------------------------------------------------
# W5: eBilling (-Billing). The dataset's billing section, the invoice plan and runner, the PDF and the multipart body, and the
# loader entry against a fake az and a fake Dataverse (no network, no sign-in).
# ---------------------------------------------------------------------------------------------------------------------------

Describe 'Test-DemoBilling fires on bad invoices (and not on the shipped dataset)' {
    function Bad([scriptblock]$Change) { $d = Get-FreshDataset; & $Change $d; return @(Test-DemoBilling -Dataset $d) }
    function Inv($d, $key) { @($d.billing.invoices | Where-Object { $_.key -eq $key })[0] }

    It 'MUST NOT FIRE: the shipped dataset, and a dataset with no billing section' {
        @(Test-DemoBilling -Dataset (Get-FreshDataset)).Count | Should Be 0
        $d = Get-FreshDataset
        $d.PSObject.Properties.Remove('billing')
        @(Test-DemoBilling -Dataset $d).Count | Should Be 0
    }
    It 'MUST FIRE: an invoice under no record, under both, or under a key that is not a matter' {
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').PSObject.Properties.Remove('matter') }) -join "`n" | Should Match 'names neither a matter nor a project'
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1') | Add-Member -NotePropertyName project -NotePropertyValue 'pj-contracts' }) -join "`n" | Should Match 'names both'
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').matter = 'mt-nope' }) -join "`n" | Should Match "'mt-nope' is not a row key in section 'matters'"
    }
    It 'MUST FIRE: a firm that is not a law firm, not on the matter, or has no address' {
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').firm = 'org-contoso' }) -join "`n" | Should Match 'is not a Law Firm organization'
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').firm = 'org-whitfield' }) -join "`n" | Should Match 'is not an assigned law firm'
        (Bad { param($d) $d.billing.firmAddresses.PSObject.Properties.Remove('org-baker') }) -join "`n" | Should Match "no address for firm 'org-baker'"
    }
    It 'MUST FIRE: a missing, malformed or repeated firm invoice number, and a printed number equal to it' {
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').PSObject.Properties.Remove('firmInvoiceNumber') }) -join "`n" | Should Match 'firmInvoiceNumber is missing'
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').firmInvoiceNumber = 'BA 1' }) -join "`n" | Should Match "firmInvoiceNumber 'BA 1' must be"
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-2').firmInvoiceNumber = (Inv $d 'inv-ba-pinnacle-1').firmInvoiceNumber }) -join "`n" | Should Match 'is used twice for firm'
        (Bad { param($d) (Inv $d 'inv-ba-fabrikam-1').printedInvoiceNumber = (Inv $d 'inv-ba-fabrikam-1').firmInvoiceNumber }) -join "`n" | Should Match 'printedInvoiceNumber is the same number'
        # The intake compares letters and digits only, upper-cased: these are the same number to it.
        foreach ($same in 'ba-260433', 'BA/260433', 'BA260433', 'ba.260.433') { (Bad { param($d) (Inv $d 'inv-ba-fabrikam-1').printedInvoiceNumber = $same }) -join "`n" | Should Match 'printedInvoiceNumber is the same number' }
    }
    It 'MUST NOT FIRE: the same number at two different firms' {
        $d = Get-FreshDataset
        (Inv $d 'inv-wh-contoso-1').firmInvoiceNumber = (Inv $d 'inv-ba-pinnacle-1').firmInvoiceNumber
        @(Test-DemoBilling -Dataset $d).Count | Should Be 0
    }
    It 'MUST FIRE: dates out of order, in the future, with a time, or a line outside the period' {
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').invoiceDate = '+2d' }) -join "`n" | Should Match 'is in the future'
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').periodStart = '-1d' }) -join "`n" | Should Match 'periodStart is after periodEnd'
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').periodEnd = '-1d'; (Inv $d 'inv-ba-pinnacle-1').invoiceDate = '-5d' }) -join "`n" | Should Match 'periodEnd is after invoiceDate'
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').invoiceDate = '-8d 10:00' }) -join "`n" | Should Match 'must be a whole day'
        (Bad { param($d) @((Inv $d 'inv-ba-pinnacle-1').fees)[0].date = '-60d' }) -join "`n" | Should Match 'fees\[1\] : date .* is outside the billing period'
        (Bad { param($d) @((Inv $d 'inv-ba-pinnacle-1').expenses)[0].date = '-1d' }) -join "`n" | Should Match 'expenses\[1\] : date .* is outside the billing period'
    }
    It 'MUST FIRE: a timekeeper of another firm or with no rate, and a bad rate' {
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').rates | Add-Member -NotePropertyName 'ct-voss' -NotePropertyValue 400 }) -join "`n" | Should Match "timekeeper 'ct-voss' is not a contact of firm 'org-baker'"
        (Bad { param($d) @((Inv $d 'inv-ba-pinnacle-1').fees)[0].timekeeper = 'ct-voss' }) -join "`n" | Should Match "timekeeper 'ct-voss' has no rate"
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').rates.'ct-torres' = 0 }) -join "`n" | Should Match "rate of 'ct-torres' must be a positive number"
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').rates.'ct-torres' = 'lots' }) -join "`n" | Should Match "rate of 'ct-torres' must be a positive number"
    }
    It 'MUST FIRE: hours of 0, over 24, or with three decimals; a quantity or unit cost of 0; a bad code; no description; no story' {
        foreach ($h in 0, 24.5, 1.234, -1) { (Bad { param($d) @((Inv $d 'inv-ba-pinnacle-1').fees)[0].hours = $h }) -join "`n" | Should Match 'hours .* must be more than 0 and at most 24' }
        (Bad { param($d) @((Inv $d 'inv-ba-pinnacle-1').expenses)[0].quantity = 0 }) -join "`n" | Should Match 'quantity must be a positive number'
        (Bad { param($d) @((Inv $d 'inv-ba-pinnacle-1').expenses)[0].unitCost = -2 }) -join "`n" | Should Match 'unitCost must be a positive number'
        (Bad { param($d) @((Inv $d 'inv-ba-pinnacle-1').fees)[0].task = 'L 120' }) -join "`n" | Should Match "task code 'L 120' is not a code"
        (Bad { param($d) @((Inv $d 'inv-ba-pinnacle-1').fees)[0].description = ' ' }) -join "`n" | Should Match 'fees\[1\] : description is missing'
        (Bad { param($d) (Inv $d 'inv-ba-pinnacle-1').story = '' }) -join "`n" | Should Match "'story'"
    }
    It 'MUST NOT FIRE: hours of 24 exactly, and 0.1' {
        $d = Get-FreshDataset
        @((Inv $d 'inv-ba-pinnacle-1').fees)[0].hours = 24
        @((Inv $d 'inv-ba-pinnacle-1').fees)[1].hours = 0.1
        @(Test-DemoBilling -Dataset $d).Count | Should Be 0
    }
    It 'MUST FIRE: an unknown client organization and an empty invoice list; Test-DemoDataset reports billing errors too' {
        (Bad { param($d) $d.billing.clientOrganization = 'org-nope' }) -join "`n" | Should Match "clientOrganization 'org-nope'"
        (Bad { param($d) $d.billing.invoices = @() }) -join "`n" | Should Match 'invoices is missing or empty'
        $d = Get-FreshDataset
        (Inv $d 'inv-ba-pinnacle-1').firm = 'org-contoso'
        (@(Test-DemoDataset -Dataset $d -Reference (Get-Reference)) -join "`n") | Should Match 'is not a Law Firm organization'
    }
}

Describe 'Budgets: exactly one parent (OneParent)' {
    It 'MUST FIRE: a budget under a matter and a project, or under neither; MUST NOT FIRE: the shipped budgets' {
        $d = Get-FreshDataset
        $d.budgets[0].links | Add-Member -NotePropertyName project -NotePropertyValue 'pj-contracts'
        (@(Test-DemoDataset -Dataset $d -Reference (Get-Reference)) -join "`n") | Should Match 'budgets/bg-pinnacle : must name exactly one of links.matter / links.project; it names 2'
        $d2 = Get-FreshDataset
        $d2.budgets[0].links.PSObject.Properties.Remove('matter')
        (@(Test-DemoDataset -Dataset $d2 -Reference (Get-Reference)) -join "`n") | Should Match 'it names 0'
        @(Test-DemoDataset -Dataset (Get-FreshDataset) -Reference (Get-Reference)).Count | Should Be 0
    }
    It 'builds a tagged budget payload bound to its matter, with the choice values and dates, and never its autonumber' {
        $d = Get-FreshDataset
        $ctx = New-FakeContext -Dataset $d
        $spec = @(Get-DemoTableSpecs | Where-Object { $_.Section -eq 'budgets' })[0]
        $p = New-DemoPayload -Spec $spec -Row $d.budgets[0] -Context $ctx
        $p['importsequencenumber'] | Should Be (Get-DemoImportSequenceNumber)
        $p['nav_sprk_matter@odata.bind'] | Should Be "/sprk_matters($($ctx.KeyIds['matters']['mt-pinnacle']))"
        $p['sprk_totalbudget'] | Should Be 850000
        $p['sprk_budgetstartdate'] | Should Match '^\d{4}-\d{2}-\d{2}$'
        $p.Contains('sprk_budgetstatus') | Should Be $true
        $p.Contains('sprk_budgetnumber') | Should Be $false
    }
}

Describe 'Billing codes (Get-DemoBillingCodeUse, Test-DemoBillingCodes)' {
    $use = @(Get-DemoBillingCodeUse (Get-FreshDataset))
    $known = @($use | Where-Object { -not $_.Unknown } | ForEach-Object { $_.Code })

    It 'lists every code once; only the planted P999 is unknown' {
        (@($use | Where-Object { $_.Unknown } | ForEach-Object { $_.Code }) -join ',') | Should Be 'P999'
        @($use | ForEach-Object { $_.Code } | Select-Object -Unique).Count | Should Be $use.Count
        ($known -contains 'L120') | Should Be $true
        ($known -contains 'E101') | Should Be $true
    }
    It 'MUST NOT FIRE: a target with every known code and without P999' {
        @(Test-DemoBillingCodes -Use $use -TargetCodes ($known + 'L999')).Count | Should Be 0
    }
    It 'MUST FIRE: a known code the target lacks, a planted code the target has, an empty code table, and a code used both ways' {
        (@(Test-DemoBillingCodes -Use $use -TargetCodes @($known | Where-Object { $_ -ne 'E101' })) -join "`n") | Should Match "Billing code 'E101' is not an active"
        (@(Test-DemoBillingCodes -Use $use -TargetCodes ($known + 'p999')) -join "`n") | Should Match "'P999' is marked unknownCode .* but the target has it"
        (@(Test-DemoBillingCodes -Use $use -TargetCodes @()) -join "`n") | Should Match 'no active billing codes'
        $d = Get-FreshDataset
        @(@($d.billing.invoices)[0].fees)[0].task = 'P999'
        (@(Test-DemoBillingCodes -Use @(Get-DemoBillingCodeUse $d) -TargetCodes $known) -join "`n") | Should Match "'P999' is marked unknownCode on one line and used as an ordinary code"
    }
}

Describe 'Get-DemoInvoiceDocument (what the PDF prints)' {
    $d = Get-FreshDataset
    $today = [datetime]'2026-11-30'
    $inv = @($d.billing.invoices | Where-Object { $_.key -eq 'inv-ba-pinnacle-2' })[0]
    $doc = Get-DemoInvoiceDocument -Invoice $inv -Dataset $d -Today $today

    It 'prints the firm, the client, the matter and its number, and the dates from today' {
        $doc.FirmName | Should Be 'Baker & Associates LLP'
        $doc.ClientName | Should Be 'Meridian Corp'
        $doc.FirmMatterReference | Should Be 'MTR-DEMO-001'
        $doc.InvoiceNumber | Should Be 'BA-260452'
        $doc.InvoiceDate | Should Be $today.AddDays(-2)
        $doc.PeriodStart | Should Be $today.AddDays(-9)
        @($doc.FirmAddress).Count | Should Be 2
    }
    It 'computes each amount as hours x rate (cents) and the totals as their sums' {
        $doc.Fees[0].Timekeeper | Should Be 'Michael Park'
        $doc.Fees[0].Code | Should Be 'L330/A101'
        $doc.Fees[0].Amount | Should Be ([decimal]5978.00)
        $sum = [decimal]0
        foreach ($f in $doc.Fees) { $sum += $f.Amount; $f.Amount | Should Be ([math]::Round($f.Hours * $f.Rate, 2)) }
        $doc.FeesTotal | Should Be $sum
        $doc.TotalDue | Should Be ($doc.FeesTotal + $doc.ExpensesTotal)
    }
    It 'prints the planted number, not the form number, for the D-91 invoice; a code-less expense prints no code' {
        $fab = Get-DemoInvoiceDocument -Invoice @($d.billing.invoices | Where-Object { $_.key -eq 'inv-ba-fabrikam-1' })[0] -Dataset $d -Today $today
        $fab.InvoiceNumber | Should Be 'BA-260438'
        $con = Get-DemoInvoiceDocument -Invoice @($d.billing.invoices | Where-Object { $_.key -eq 'inv-wh-contoso-1' })[0] -Dataset $d -Today $today
        $con.Expenses[0].Code | Should Be ''
    }
}

Describe 'Get-DemoInvoicePlan (what -Billing would submit)' {
    $d = Get-FreshDataset
    $inv = @($d.billing.invoices)
    $baker = 'bbbbbbbb-0000-4000-8000-000000000001'
    $whit = 'bbbbbbbb-0000-4000-8000-000000000002'
    function New-Parents {
        $p = @{}
        $i = 0
        foreach ($row in @($d.matters)) {
            $i++
            $f1 = switch ("$($row.links.assignedLawFirm1)") { 'org-baker' { $baker } 'org-whitfield' { $whit } default { '' } }
            $p["matters|$($row.key)"] = @{ Id = ('aaaaaaaa-0000-4000-8000-{0:d12}' -f $i); Name = $row.fields.sprk_mattername; Firm1 = $f1; Firm2 = '' }
        }
        return $p
    }
    $firms = @{ 'org-baker' = $baker; 'org-whitfield' = $whit }
    function Sub($number, $firm, $record, $status, $id = '11111111-0000-4000-8000-000000000001') { [pscustomobject]@{ sprk_invoicesubmissionid = $id; sprk_firminvoicenumber = $number; _sprk_vendororg_value = $firm; sprk_regardingrecordid = $record; sprk_processingstatus = $status; sprk_trackingnumber = 'SUB-1' } }

    It 'plans every invoice as Submit on a fresh target, with its record, firm and file name' {
        $plan = @(Get-DemoInvoicePlan -Invoices $inv -Parents (New-Parents) -Firms $firms -Submissions @())
        $plan.Count | Should Be 8
        @($plan | Where-Object { $_.Action -eq 'Submit' }).Count | Should Be 8
        $plan[0].ParentEntity | Should Be 'sprk_matter'
        $plan[0].FirmId | Should Be $baker
        $plan[0].FileName | Should Be 'BA-260417.pdf'
    }
    It 'MUST NOT resubmit: Accepted is Done, Received or Processing is Pending, Rejected or Failed is Skip (matched case-insensitively, braces ignored)' {
        $parents = New-Parents
        $pin = $parents['matters|mt-pinnacle'].Id
        $fab = $parents['matters|mt-fabrikam'].Id
        $tm = $parents['matters|mt-trademark'].Id
        $atl = $parents['matters|mt-atlas'].Id
        $subs = @((Sub 'ba-260417' $baker.ToUpperInvariant() "{$($pin.ToUpperInvariant())}" 100000002), (Sub 'BA-260452' $baker $pin 100000001), (Sub 'BA-260433' $baker $fab 100000003), (Sub 'BA-260441' $baker $tm 100000004), (Sub 'WH-2026-0921' $whit $atl 100000000))
        $plan = @(Get-DemoInvoicePlan -Invoices $inv -Parents $parents -Firms $firms -Submissions $subs)
        (@($plan | ForEach-Object { "$($_.Key)=$($_.Action)" }) -join ',') | Should Be 'inv-ba-pinnacle-1=Done,inv-ba-pinnacle-2=Pending,inv-ba-fabrikam-1=Skip,inv-ba-trademark-1=Skip,inv-wh-contoso-1=Submit,inv-wh-adventure-1=Submit,inv-wh-atlas-1=Pending,inv-wh-northwind-1=Submit'
        $plan[2].Reason | Should Match 'rejected'
        $plan[3].Reason | Should Match 'failed'
    }
    It 'an Accepted attempt wins over an earlier Rejected one for the same invoice' {
        $parents = New-Parents
        $pin = $parents['matters|mt-pinnacle'].Id
        $plan = @(Get-DemoInvoicePlan -Invoices @($inv[0]) -Parents $parents -Firms $firms -Submissions @((Sub 'BA-260417' $baker $pin 100000003 '1'), (Sub 'BA-260417' $baker $pin 100000002 '2')))
        $plan[0].Action | Should Be 'Done'
        $plan[0].SubmissionId | Should Be '2'
    }
    It 'MUST NOT match a submission for another record, another firm or another number' {
        $parents = New-Parents
        $pin = $parents['matters|mt-pinnacle'].Id
        $fab = $parents['matters|mt-fabrikam'].Id
        $subs = @((Sub 'BA-260417' $baker $fab 100000002), (Sub 'BA-260417' $whit $pin 100000002), (Sub 'BA-260418' $baker $pin 100000002))
        (@(Get-DemoInvoicePlan -Invoices @($inv[0]) -Parents $parents -Firms $firms -Submissions $subs))[0].Action | Should Be 'Submit'
    }
    It 'MUST FIRE (Skip): no tagged record, no tagged firm, a firm no longer on the record' {
        $parents = New-Parents
        $parents.Remove('matters|mt-pinnacle')
        $a = @(Get-DemoInvoicePlan -Invoices @($inv[0]) -Parents $parents -Firms $firms -Submissions @())
        $a[0].Action | Should Be 'Skip'
        $a[0].Reason | Should Match 'no tagged row for matters'
        $b = @(Get-DemoInvoicePlan -Invoices @($inv[0]) -Parents (New-Parents) -Firms @{ 'org-whitfield' = $whit } -Submissions @())
        $b[0].Action | Should Be 'Skip'
        $b[0].Reason | Should Match "no tagged organization 'org-baker'"
        $p = New-Parents
        $p['matters|mt-pinnacle'].Firm1 = $whit
        $c = @(Get-DemoInvoicePlan -Invoices @($inv[0]) -Parents $p -Firms $firms -Submissions @())
        $c[0].Action | Should Be 'Skip'
        $c[0].Reason | Should Match 'not an assigned law firm'
    }
    It 'MUST NOT FIRE: a firm in the second law-firm slot is linked' {
        $p = New-Parents
        $p['matters|mt-pinnacle'].Firm1 = $whit
        $p['matters|mt-pinnacle'].Firm2 = $baker.ToUpperInvariant()
        (@(Get-DemoInvoicePlan -Invoices @($inv[0]) -Parents $p -Firms $firms -Submissions @()))[0].Action | Should Be 'Submit'
    }
}

Describe 'Test-DemoSubmissionStop (which refusal ends the whole run)' {
    It 'MUST FIRE: eBilling off, no file store, no reader, a refused sign-in, a route that does not exist' {
        Test-DemoSubmissionStop -Message 'HTTP 503 eBilling is disabled [ebilling.disabled]' -Status 503 | Should Match 'turned off'
        Test-DemoSubmissionStop -Message 'HTTP 422 x [ebilling.submission.storage_not_configured]' -Status 422 | Should Match 'file store'
        Test-DemoSubmissionStop -Message 'HTTP 422 x [ebilling.submission.reader_not_configured]' -Status 422 | Should Match 'invoice reader'
        Test-DemoSubmissionStop -Message 'HTTP 401 Unauthorized' -Status 401 | Should Match 'sign-in'
        Test-DemoSubmissionStop -Message 'HTTP 404 Not Found' -Status 404 | Should Match 'no invoice submission route'
        Test-DemoSubmissionStop -Message 'The BFF sign-in has expired; run the same mode again (it resumes where it stopped).' | Should Match 'expired'
    }
    It 'MUST NOT FIRE: a refusal about this one invoice (a product 404 with its code, firm not linked, a duplicate, a bad PDF)' {
        Test-DemoSubmissionStop -Message 'HTTP 404 Record not found [ebilling.submission.record_not_found]' -Status 404 | Should BeNullOrEmpty
        Test-DemoSubmissionStop -Message 'HTTP 403 x [ebilling.submission.firm_not_linked]' -Status 403 | Should BeNullOrEmpty
        Test-DemoSubmissionStop -Message 'HTTP 409 x [ebilling.submission.duplicate]' -Status 409 | Should BeNullOrEmpty
        Test-DemoSubmissionStop -Message 'HTTP 400 x [ebilling.submission.not_pdf]' -Status 400 | Should BeNullOrEmpty
    }
}

Describe 'Invoke-DemoInvoiceSubmissions (the runner, against fakes)' {
    function I($n, $action = 'Submit') { [pscustomobject]@{ Key = "k$n"; FirmInvoiceNumber = "N-$n"; ParentEntity = 'sprk_matter'; ParentName = "M$n"; ParentId = "p$n"; FirmId = 'f'; FileName = "N-$n.pdf"; Action = $action } }
    function Fail($status, $msg) { $ex = [System.InvalidOperationException]::new($msg); $ex.Data['Status'] = $status; throw $ex }

    It 'connects once, submits only after -Approve, and counts Submitted; with no wait every sent invoice is Pending' {
        $log = New-Object System.Collections.Generic.List[string]
        $c = Invoke-DemoInvoiceSubmissions -Items @((I 1), (I 2 'Done'), (I 3)) -Connect { $log.Add('connect') } -Approve { param($T, $A) $log.Add("approve:$T"); $true } -Submit { param($It) $log.Add("submit:$($It.Key)"); @{ submissionId = "s$($It.Key)"; trackingNumber = 'T' } } -Status { param($Id) throw 'not called' }
        ($log -join '|') | Should Be "connect|approve:invoice 'N-1' on sprk_matter 'M1'|submit:k1|approve:invoice 'N-3' on sprk_matter 'M3'|submit:k3"
        "$($c.Submitted)/$($c.Pending)/$($c.Accepted)/$($c.Errors)" | Should Be '2/2/0/0'
    }
    It 'MUST NOT connect or submit when nothing is to be submitted' {
        $calls = New-Object System.Collections.Generic.List[string]
        $c = Invoke-DemoInvoiceSubmissions -Items @((I 1 'Done'), (I 2 'Skip')) -Connect { $calls.Add('c') } -Approve { param($T, $A) $calls.Add('a'); $true } -Submit { param($It) $calls.Add('s') } -Status { param($Id) $calls.Add('t') }
        $calls.Count | Should Be 0
        $c.Submitted | Should Be 0
    }
    It 'MUST NOT submit when -Approve says no (-WhatIf): every invoice is Planned' {
        $posted = New-Object System.Collections.Generic.List[string]
        $c = Invoke-DemoInvoiceSubmissions -Items @((I 1), (I 2)) -Connect { } -Approve { param($T, $A) $false } -Submit { param($It) $posted.Add($It.Key) } -Status { param($Id) }
        $posted.Count | Should Be 0
        $c.Planned | Should Be 2
    }
    It 'MUST FIRE: a stamp-wide refusal (eBilling off) stops the run; the rest are NotRun and never sent' {
        $posted = New-Object System.Collections.Generic.List[string]
        $c = Invoke-DemoInvoiceSubmissions -Items @((I 1), (I 2), (I 3)) -Connect { } -Approve { param($T, $A) $true } -Submit { param($It) $posted.Add($It.Key); Fail 503 'HTTP 503 off [ebilling.disabled]' } -Status { param($Id) }
        ($posted -join ',') | Should Be 'k1'
        "$($c.Errors)/$($c.NotRun)/$($c.Submitted)" | Should Be '1/2/0'
    }
    It 'MUST NOT stop on a refusal about one invoice: the next is still sent' {
        $posted = New-Object System.Collections.Generic.List[string]
        $c = Invoke-DemoInvoiceSubmissions -Items @((I 1), (I 2)) -Connect { } -Approve { param($T, $A) $true } -Submit { param($It) $posted.Add($It.Key); if ($It.Key -eq 'k1') { Fail 403 'HTTP 403 x [ebilling.submission.firm_not_linked]' }; @{ submissionId = 's2' } } -Status { param($Id) }
        ($posted -join ',') | Should Be 'k1,k2'
        "$($c.Errors)/$($c.Submitted)/$($c.NotRun)" | Should Be '1/1/0'
    }
    It 'a 202 with no submissionId is an error, not a success' {
        $c = Invoke-DemoInvoiceSubmissions -Items @((I 1)) -Connect { } -Approve { param($T, $A) $true } -Submit { param($It) @{ trackingNumber = 'T' } } -Status { param($Id) }
        "$($c.Errors)/$($c.Submitted)" | Should Be '1/0'
    }
    It 'polls until each submission ends: Accepted, Rejected and Failed are counted; one still Processing when time is up is Pending' {
        $state = @{ s1 = @('Processing', 'Accepted'); s2 = @('Rejected'); s3 = @('Received', 'Failed'); s4 = @('Processing', 'Processing', 'Processing', 'Processing') }
        $sleeps = New-Object System.Collections.Generic.List[int]
        $c = Invoke-DemoInvoiceSubmissions -Items @((I 1), (I 2), (I 3), (I 4)) -WaitSeconds 30 -PollSeconds 15 -Connect { } -Approve { param($T, $A) $true } `
            -Submit { param($It) @{ submissionId = "s$($It.Key.Substring(1))"; trackingNumber = 'T' } } `
            -Status { param($Id) $q = @($state[$Id]); $s = $q[0]; if ($q.Count -gt 1) { $state[$Id] = @($q | Select-Object -Skip 1) }; @{ status = $s; outcomeReasonCode = 'X' } } `
            -Sleep { param($S) $sleeps.Add($S) }
        "$($c.Submitted)/$($c.Accepted)/$($c.Rejected)/$($c.Errors)/$($c.Pending)" | Should Be '4/1/1/1/1'
        ($sleeps -join ',') | Should Be '15,15'
    }
    It 'an unreadable status is a warning, not an error, and the invoice stays Pending' {
        $c = Invoke-DemoInvoiceSubmissions -Items @((I 1)) -WaitSeconds 15 -PollSeconds 15 -Connect { } -Approve { param($T, $A) $true } -Submit { param($It) @{ submissionId = 's1' } } -Status { param($Id) throw 'HTTP 500' } -Sleep { param($S) }
        "$($c.Errors)/$($c.Pending)" | Should Be '0/1'
    }
    It 'callback output never replaces the counts' {
        $c = Invoke-DemoInvoiceSubmissions -Items @((I 1)) -Connect { 'noise' } -Approve { param($T, $A) $true } -Submit { param($It) @{ submissionId = 's1' } } -Status { param($Id) } -Say { param($Text, $Color) $Text }
        ($c -is [System.Collections.Specialized.OrderedDictionary]) | Should Be $true
        $c.Submitted | Should Be 1
    }
}

Describe 'The invoice PDF and the multipart body (DemoPdf.ps1, DemoBffClient.ps1)' {
    . (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoPdf.ps1')
    . (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoBffClient.ps1')
    $d = Get-FreshDataset
    $doc = Get-DemoInvoiceDocument -Invoice @($d.billing.invoices)[0] -Dataset $d -Today ([datetime]'2026-11-30')
    $bytes = ConvertTo-DemoInvoicePdf -Invoice $doc
    $latin = [System.Text.Encoding]::GetEncoding(28591).GetString($bytes)

    It 'is a PDF the intake accepts (starts %PDF-, ends %%EOF, well under 25 MB) with an xref that points at each object' {
        $latin.StartsWith('%PDF-') | Should Be $true
        $latin.TrimEnd() | Should Match '%%EOF$'
        $bytes.Length | Should BeLessThan (25MB)
        $xref = [int]([regex]::Match($latin, 'startxref\s+(\d+)').Groups[1].Value)
        $latin.Substring($xref, 4) | Should Be 'xref'
        foreach ($m in [regex]::Matches($latin, '(\d{10}) 00000 n')) { $off = [int]$m.Groups[1].Value; $latin.Substring($off) | Should Match '^\d+ 0 obj' }
    }
    It 'carries the header fields and table headings the analyzer reads, as text, and the demo footer' {
        foreach ($s in 'INVOICE', 'BA-260417', 'Baker & Associates LLP', 'MTR-DEMO-001', 'Professional Services', 'Disbursements', 'Timekeeper', 'Rachel Torres', 'Demonstration document - sample data, not a real invoice') {
            $latin.Contains((ConvertTo-DemoPdfText $s)) | Should Be $true
        }
        $latin.Contains("($(Format-DemoInvoiceMoney $doc.TotalDue))") | Should Be $true
    }
    It 'escapes PDF string delimiters and replaces anything that is not printable ASCII' {
        ConvertTo-DemoPdfText 'a(b)c\d' | Should Be 'a\(b\)c\\d'
        ConvertTo-DemoPdfText "caf$([char]0xE9)`tx" | Should Be 'caf??x'
    }
    It 'builds a multipart body with the number field and the PDF part; MUST FIRE on a line break or quote in a field' {
        $b = ConvertTo-DemoMultipartBody -Fields ([ordered]@{ firmInvoiceNumber = 'BA-1' }) -FileField 'file' -FileName 'BA-1.pdf' -FileContentType 'application/pdf' -FileBytes $bytes -Boundary 'XB'
        $b.ContentType | Should Be 'multipart/form-data; boundary=XB'
        $t = [System.Text.Encoding]::GetEncoding(28591).GetString($b.Bytes)
        $t.StartsWith("--XB`r`nContent-Disposition: form-data; name=`"firmInvoiceNumber`"`r`n`r`nBA-1`r`n--XB`r`nContent-Disposition: form-data; name=`"file`"; filename=`"BA-1.pdf`"`r`nContent-Type: application/pdf`r`n`r`n%PDF-") | Should Be $true
        $t.EndsWith("`r`n--XB--`r`n") | Should Be $true
        { ConvertTo-DemoMultipartBody -Fields @{ firmInvoiceNumber = "a`r`nb" } -FileField 'file' -FileName 'x.pdf' -FileContentType 'application/pdf' -FileBytes $bytes } | Should Throw 'line break or a double quote'
        { ConvertTo-DemoMultipartBody -Fields @{ a = 'b' } -FileField 'file' -FileName 'x".pdf' -FileContentType 'application/pdf' -FileBytes $bytes } | Should Throw 'line break or a double quote'
    }
    It 'the submission goes to the internal route of the record with the firm, and is never retried on a gateway error' {
        $src = Get-Content (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoBffClient.ps1') -Raw
        $src | Should Match 'Invoke-DemoBff -Method POST -Path "/api/finance/\$set/\$\(\$Item\.ParentId\)/invoice-submissions\?firmId=\$\(\$Item\.FirmId\)" .*-NoGatewayRetry'
        { Send-DemoInvoiceSubmission -Item ([pscustomobject]@{ ParentEntity = 'sprk_event' }) -PdfBytes $bytes } | Should Throw 'not ''sprk_event'''
    }
}

Describe 'The loader entry with -Billing (fake az and fake Dataverse; no network, no sign-in)' {
    $acme = 'https://spaarke-acme.crm.dynamics.com'
    $admin = 'https://spaarke-admin.crm.dynamics.com'
    $dataset = Get-FreshDataset
    function RegRow($type) { [pscustomobject]@{ sprk_name = 'ACME Corp'; sprk_customerid = 'acme'; sprk_dataverseurl = $acme; sprk_environmenttype = $type; sprk_isactive = $true; sprk_businessunitname = 'ACME Corp' } }
    function New-BillingWorld {
        param([switch]$NoPolicy, [switch]$PolicyOff, [switch]$NoVersionInForce, [string[]]$DropCodes = @())
        $tag = Get-DemoImportSequenceNumber
        $rows = @{}
        $ids = @{}
        $n = 0
        foreach ($spec in (Get-DemoTableSpecs)) {
            $list = New-Object System.Collections.Generic.List[object]
            foreach ($row in @($dataset.($spec.Section))) {
                $n++
                $r = @{ importsequencenumber = $tag }
                $r[$spec.IdColumn] = ('00000000-0000-4000-9000-{0:d12}' -f $n)
                $r[$spec.NaturalKey] = Get-DemoNaturalKeyValue -Spec $spec -Row $row
                $ids["$($row.key)"] = $r[$spec.IdColumn]
                if ($spec.Section -in 'matters', 'projects') {
                    $f1 = "$($row.links.assignedLawFirm1)"
                    $r['_sprk_assignedlawfirm1_value'] = $null
                    $r['_sprk_assignedlawfirm2_value'] = $null
                    if ($f1) { $r['firm1key'] = $f1 }
                }
                $list.Add($r)
            }
            $rows[$spec.EntitySet] = $list.ToArray()
        }
        foreach ($set in 'sprk_matters', 'sprk_projects') { foreach ($r in $rows[$set]) { if ($r.Contains('firm1key')) { $r['_sprk_assignedlawfirm1_value'] = $ids[$r['firm1key']]; $r.Remove('firm1key') } } }
        $rows['sprk_policies'] = $(if ($NoPolicy) { @() } else { @(@{ sprk_policyid = '33333333-0000-4000-8000-000000000001'; sprk_policycode = 'BILL-SYSTEM-SUBMISSION'; sprk_enabled = (-not $PolicyOff); statecode = 0 }) })
        $versionTo = if ($NoVersionInForce) { (Get-Date).ToUniversalTime().Date.AddDays(-1).ToString('yyyy-MM-dd') } else { $null }
        $rows['sprk_policyversions'] = @(@{ sprk_policyversionid = '33333333-0000-4000-8000-000000000002'; _sprk_policy_value = '33333333-0000-4000-8000-000000000001'; sprk_inforcefrom = '2026-01-01'; sprk_inforceto = $versionTo })
        $codes = @(Get-DemoBillingCodeUse $dataset | Where-Object { -not $_.Unknown } | ForEach-Object { $_.Code } | Where-Object { $_ -notin $DropCodes })
        $rows['sprk_billingcodes'] = @($codes | ForEach-Object { @{ sprk_code = $_; statecode = 0 } })
        $rows['sprk_invoicesubmissions'] = @()
        return @{ Rows = $rows; Ids = $ids }
    }
    function Test-FakeFilter($row, [string]$filter) {
        if (-not $filter) { return $true }
        foreach ($any in ($filter -split ' or ')) {
            $all = $true
            foreach ($term in ($any -split ' and ')) {
                if ($term.Trim().Trim('(', ')') -notmatch "^(\w+) eq '?(.*?)'?$") { throw "fake: cannot read filter term '$term'" }
                $want = $Matches[2].ToLowerInvariant()
                $have = if ($null -eq $row[$Matches[1]]) { 'null' } else { "$($row[$Matches[1]])".ToLowerInvariant() }
                if ($have -ne $want) { $all = $false }
            }
            if ($all) { return $true }
        }
        return $false
    }
    function az {
        $global:LASTEXITCODE = 0
        if ("$args" -match 'account show') { return '{"user":{"name":"operator@example.com","type":"user"}}' }
        if ("$args" -match 'get-access-token') { return 'fake-token' }
        $global:LASTEXITCODE = 1
    }
    function Invoke-RestMethod {
        param([string]$Uri, [string]$Method = 'GET', $Headers, $Body, $ContentType, [string]$ResponseHeadersVariable)
        $bf = $global:BillingFake
        $bf.Calls.Add([pscustomobject]@{ Method = $Method; Uri = $Uri })
        if ($Method -ne 'GET') { throw "fake: unexpected $Method $Uri" }
        if ($Uri -notmatch '/api/data/v9\.2/') { throw "fake: unexpected call $Uri" }
        $path = [uri]::UnescapeDataString($Uri.Substring($Uri.IndexOf('/api/data/v9.2/') + '/api/data/v9.2/'.Length))
        if ($Uri.StartsWith($admin)) { return @{ value = @($bf.Registry) } }
        if ($path -eq 'WhoAmI') { return @{ UserId = '22222222-2222-4222-8222-222222222222' } }
        if ($path -match 'systemuserroles_association') { return @{ value = @($bf.Roles | ForEach-Object { @{ name = $_ } }) } }
        if ($path -match 'teammembership_association') { return @{ value = @() } }
        if ($path -match '\$top=1') { return @{ value = @() } }
        if ($path -match '^(\w+)\?\$select=[^&]*(?:&\$filter=(.*))?$') {
            $set = $Matches[1]; $filter = $Matches[2]
            if (-not $bf.World.Rows.ContainsKey($set)) { throw "fake: unexpected set $set" }
            return @{ value = @(@($bf.World.Rows[$set]) | Where-Object { $null -ne $_ } | Where-Object { Test-FakeFilter $_ $filter } | ForEach-Object { New-Object psobject -Property $_ }) }
        }
        throw "fake: unexpected path $path"
    }
    function Invoke-BillingLoader {
        param([hashtable]$Params, $World, [int]$Type = 1, [string[]]$Roles = @('System Administrator'))
        $global:BillingFake = @{ Calls = (New-Object System.Collections.Generic.List[object]); World = $World; Registry = @((RegRow $Type)); Roles = $Roles }
        $err = $null
        $global:LASTEXITCODE = 0
        try { & $script:Loader @Params -RegistryUrl $admin -Confirm:$false *> $null } catch { $err = "$_" }
        return @{ Error = $err; Exit = $global:LASTEXITCODE; Calls = $global:BillingFake.Calls.ToArray() }
    }
    function Get-Writes($r) { @($r.Calls | Where-Object { $_.Method -ne 'GET' -or $_.Uri -notmatch '/api/data/v9\.2/' }) }

    It 'MUST FIRE: a Production registry row is refused before the target is read' {
        $r = Invoke-BillingLoader -Params @{ CustomerId = 'acme'; Billing = $true; WhatIf = $true } -World (New-BillingWorld) -Type 6
        $r.Error | Should Match 'REFUSED'
        @($r.Calls | Where-Object { $_.Uri.StartsWith($acme) }).Count | Should Be 0
    }
    It '-WhatIf on a ready target reads, plans, signs in to nothing and writes nothing (exit 0)' {
        $r = Invoke-BillingLoader -Params @{ CustomerId = 'acme'; Billing = $true; WhatIf = $true } -World (New-BillingWorld)
        $r.Error | Should BeNullOrEmpty
        $r.Exit | Should Be 0
        @(Get-Writes $r).Count | Should Be 0
        @($r.Calls | Where-Object { $_.Uri -match 'sprk_invoicesubmissions' }).Count | Should Be 1
        @($r.Calls | Where-Object { $_.Uri -match 'sprk_policies' }).Count | Should Be 1
    }
    It 'MUST FIRE: a missing or disabled system policy, or a missing billing code, ends a real run with exit 1 before any sign-in or send' {
        foreach ($w in (New-BillingWorld -NoPolicy), (New-BillingWorld -PolicyOff), (New-BillingWorld -NoVersionInForce), (New-BillingWorld -DropCodes 'E101')) {
            $r = Invoke-BillingLoader -Params @{ CustomerId = 'acme'; Billing = $true } -World $w
            $r.Error | Should BeNullOrEmpty
            $r.Exit | Should Be 1
            @(Get-Writes $r).Count | Should Be 0
        }
    }
    It 'MUST FIRE: an operator who is not a System Administrator is refused before any sign-in (the submissions they cannot see would be sent again)' {
        $r = Invoke-BillingLoader -Params @{ CustomerId = 'acme'; Billing = $true } -World (New-BillingWorld) -Roles @('Basic User')
        $r.Error | Should BeNullOrEmpty
        $r.Exit | Should Be 1
        @(Get-Writes $r).Count | Should Be 0
    }
    It 'MUST FIRE: -WhatIf with a missing policy reports it and still exits 1, writing nothing' {
        $r = Invoke-BillingLoader -Params @{ CustomerId = 'acme'; Billing = $true; WhatIf = $true } -World (New-BillingWorld -NoPolicy)
        $r.Exit | Should Be 1
        @(Get-Writes $r).Count | Should Be 0
    }
    It 'a real run on a ready target goes to the sign-in before anything is sent (here it stops there: the registry names no BFF app)' {
        $r = Invoke-BillingLoader -Params @{ CustomerId = 'acme'; Billing = $true } -World (New-BillingWorld)
        $r.Error | Should Match 'BFF application id is not known'
        @(Get-Writes $r).Count | Should Be 0
    }
    It 'MUST NOT sign in when every invoice was already submitted (a re-run sends nothing; exit 0)' {
        $w = New-BillingWorld
        $w.Rows['sprk_invoicesubmissions'] = @(foreach ($inv in @($dataset.billing.invoices)) { @{ sprk_invoicesubmissionid = [guid]::NewGuid().ToString(); sprk_firminvoicenumber = $inv.firmInvoiceNumber; _sprk_vendororg_value = $w.Ids["$($inv.firm)"]; sprk_regardingrecordid = $w.Ids["$($inv.matter)"]; sprk_processingstatus = 100000002; sprk_trackingnumber = 'T' } })
        $r = Invoke-BillingLoader -Params @{ CustomerId = 'acme'; Billing = $true } -World $w
        $r.Error | Should BeNullOrEmpty
        $r.Exit | Should Be 0
        @(Get-Writes $r).Count | Should Be 0
    }
    It 'MUST FIRE: -Billing with another mode, -BillingWaitSeconds without -Billing, and a wait out of range stop before the target is read' {
        $a = Invoke-BillingLoader -Params @{ CustomerId = 'acme'; Billing = $true; Files = $true } -World (New-BillingWorld)
        $a.Error | Should Match 'different modes'
        $b = Invoke-BillingLoader -Params @{ CustomerId = 'acme'; BillingWaitSeconds = 10 } -World (New-BillingWorld)
        $b.Error | Should Match '-BillingWaitSeconds belongs to -Billing'
        $c = Invoke-BillingLoader -Params @{ CustomerId = 'acme'; Billing = $true; BillingWaitSeconds = -1 } -World (New-BillingWorld)
        $c.Error | Should Match '0 to 3600'
        foreach ($r in $a, $b, $c) { @($r.Calls | Where-Object { $_.Uri.StartsWith($acme) }).Count | Should Be 0 }
    }
}

Describe 'Submit-DemoInvoice (one invoice end to end against a fake BFF)' {
    . (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoPdf.ps1')
    . (Join-Path $script:RepoRoot 'scripts' 'demo-data' 'DemoBffClient.ps1')
    $d = Get-FreshDataset
    $item = [pscustomobject]@{ Key = 'inv-ba-fabrikam-1'; FirmInvoiceNumber = 'BA-260433'; ParentEntity = 'sprk_matter'; ParentId = 'aaaaaaaa-0000-4000-8000-000000000003'; FirmId = 'bbbbbbbb-0000-4000-8000-000000000001'; FileName = 'BA-260433.pdf' }

    It 'POSTs once to the record''s intake route with the firm, the typed number and a PDF that prints the planted number; returns the 202 body' {
        $script:DemoBffSession = @{ BaseUrl = 'https://bff.invalid'; Token = @{ AccessToken = 'x'; ExpiresOn = [DateTimeOffset]::UtcNow.AddHours(1) } }
        $global:W5Posts = New-Object System.Collections.Generic.List[object]
        try {
            Mock Invoke-RestMethod { $global:W5Posts.Add([pscustomobject]@{ Uri = $Uri; Method = $Method; ContentType = $ContentType; Body = $Body }); [pscustomobject]@{ submissionId = 's-1'; trackingNumber = 'SUB-1' } }
            $r = Submit-DemoInvoice -Item $item -Dataset $d -Today ([datetime]'2026-11-30')
            $r.submissionId | Should Be 's-1'
            $global:W5Posts.Count | Should Be 1
            $p = $global:W5Posts[0]
            $p.Method | Should Be 'POST'
            $p.Uri | Should Be 'https://bff.invalid/api/finance/matters/aaaaaaaa-0000-4000-8000-000000000003/invoice-submissions?firmId=bbbbbbbb-0000-4000-8000-000000000001'
            $p.ContentType | Should Match '^multipart/form-data; boundary='
            $t = [System.Text.Encoding]::GetEncoding(28591).GetString([byte[]]$p.Body)
            $t.Contains("name=`"firmInvoiceNumber`"`r`n`r`nBA-260433`r`n") | Should Be $true
            $t.Contains("name=`"file`"; filename=`"BA-260433.pdf`"`r`nContent-Type: application/pdf`r`n`r`n%PDF-") | Should Be $true
            $t.Contains('BA-260438') | Should Be $true
        }
        finally { $script:DemoBffSession = $null; Remove-Variable -Name W5Posts -Scope Global -ErrorAction SilentlyContinue }
    }
    It 'MUST NOT retry a submission on a gateway timeout (it may have been received): one call, and the error is thrown' {
        $script:DemoBffSession = @{ BaseUrl = 'https://bff.invalid'; Token = @{ AccessToken = 'x'; ExpiresOn = [DateTimeOffset]::UtcNow.AddHours(1) } }
        try {
            Mock Invoke-RestMethod { throw 'fake 504' }
            Mock Format-DemoBffError { [pscustomobject]@{ Status = 504; Message = 'HTTP 504 fake' } }
            Mock Start-Sleep {}
            { Submit-DemoInvoice -Item $item -Dataset $d -Today ([datetime]'2026-11-30') } | Should Throw 'HTTP 504 fake'
            Assert-MockCalled Invoke-RestMethod -Times 1 -Exactly -Scope It
        }
        finally { $script:DemoBffSession = $null }
    }
    It 'MUST FIRE: an item whose key is not one dataset invoice is refused before any call' {
        $script:DemoBffSession = @{ BaseUrl = 'https://bff.invalid'; Token = @{ AccessToken = 'x'; ExpiresOn = [DateTimeOffset]::UtcNow.AddHours(1) } }
        try {
            Mock Invoke-RestMethod { throw 'must not be called' }
            { Submit-DemoInvoice -Item ([pscustomobject]@{ Key = 'inv-nope' }) -Dataset $d -Today ([datetime]'2026-11-30') } | Should Throw "0 invoices with key 'inv-nope'"
            Assert-MockCalled Invoke-RestMethod -Times 0 -Exactly -Scope It
        }
        finally { $script:DemoBffSession = $null }
    }
    It 'the loader''s submit callback is one call to Submit-DemoInvoice, and the runner assigns none of the names it reads (dynamic scoping)' {
        $src = Get-Content $script:Loader -Raw
        $src | Should Match '-Submit \{ param\(\$Item\) Submit-DemoInvoice -Item \$Item -Dataset \$dataset -Today \$billingToday \}'
        $lib = Get-Content $script:Lib -Raw
        $runner = $lib.Substring($lib.IndexOf('function Invoke-DemoInvoiceSubmissions'))
        foreach ($n in 'dataset', 'billingToday', 'Item') { $runner | Should Not Match "(?m)^\s*\`$$n\s*=" }
    }
}
