# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Save-CloseRecord.Tests.ps1
# Rules Engine R1 task 405o: scripts/rules/Save-CloseRecord.ps1 saves one close record as a file and changes nothing. It is proved here with no
# environment and no network: the shared module's single request function (Invoke-Dv) is replaced inside the module, and the real script runs
# against it end to end. Each refusal has a partner that is saved.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Save-CloseRecord.ps1'
    Import-Module (Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1') -Force

    # $global:Fake is read by the replaced Invoke-Dv.
    $null = & (Get-Module EbillingSchema) {
        function script:Invoke-Dv {
            param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$ExtraHeaders = @{}, [switch]$NoRetry)
            $global:Fake.Calls.Add("$Method $($script:ApiBase)/$Path")
            if ($ExtraHeaders.Count -gt 0) { $global:Fake.Headers = $ExtraHeaders }
            if ($Method -ne 'GET') { throw "fake: unexpected $Method $Path" }
            if ($Path -like 'EntityDefinitions*') { return [pscustomobject]@{ value = $global:Fake.Columns } }
            if ($global:Fake.OnRow) { & $global:Fake.OnRow }
            if (-not $global:Fake.Row) { throw [System.Exception]::new("API error (GET $Path) HTTP 404: does not exist") }
            return $global:Fake.Row
        }
        function script:Get-DataverseToken { throw 'fake: a token must never be requested in these tests' }
    }

    $script:Id = '5b0f7a52-3f5e-4f1c-9d6a-2f1a6f0b7c11'
    $script:Env = 'https://some-env.crm.dynamics.com'

    function New-Row {
        return [pscustomobject][ordered]@{
            '@odata.context' = 'x'; sprk_processingjobid = $script:Id; sprk_jobtype = 9; 'sprk_jobtype@OData.Community.Display.V1.FormattedValue' = 'Rules evaluation'
            sprk_name = 'Rules close with list 0123456789abcdef0123456789abcdef'; sprk_result = '{"closeChoice":{"outcome":"CONTENT-OF-THE-ROW"}}'; sprk_errorcode = $null
            sprk_correlationid = '0123456789abcdef0123456789abcdef'; sprk_taskchoicereasons = 'REASONS-IN-THE-ROW'; _ownerid_value = 'c3333333-3333-4333-8333-333333333333'
            _createdby_value = 'a1111111-1111-4111-8111-111111111111'; createdon = [datetime]::new(2026, 12, 1, 9, 0, 0, [System.DateTimeKind]::Utc)
            _modifiedby_value = 'b2222222-2222-4222-8222-222222222222'; '_modifiedby_value@OData.Community.Display.V1.FormattedValue' = 'NAME-IN-THE-ROW'
            _modifiedonbehalfby_value = $null; modifiedon = [datetime]::new(2026, 12, 2, 10, 30, 0, [System.DateTimeKind]::Utc); versionnumber = [long]9007199254740993
        }
    }

    # The columns of the table, as its metadata lists them: those the row has, and kinds that are no property of a row.
    function New-Columns {
        $column = { param($Name, $Type, $Of, $Read = $true) [pscustomobject]@{ LogicalName = $Name; AttributeType = $Type; AttributeOf = $Of; IsValidForRead = $Read } }
        return @(
            & $column 'sprk_processingjobid' 'Uniqueidentifier'; & $column 'sprk_name' 'String'; & $column 'sprk_jobtype' 'Picklist'; & $column 'sprk_jobtypename' 'Virtual' 'sprk_jobtype'
            & $column 'sprk_result' 'Memo'; & $column 'sprk_errorcode' 'String'; & $column 'sprk_correlationid' 'String'; & $column 'sprk_taskchoicereasons' 'Memo'
            & $column 'ownerid' 'Owner'; & $column 'owneridname' 'String' 'ownerid'; & $column 'owneridtype' 'EntityName'; & $column 'createdby' 'Lookup'; & $column 'createdon' 'DateTime'
            & $column 'modifiedby' 'Lookup'; & $column 'modifiedonbehalfby' 'Lookup'; & $column 'modifiedon' 'DateTime'; & $column 'versionnumber' 'BigInt'; & $column 'sprk_notread' 'String' $null $false
        )
    }

    # Runs the real script in this process; returns its output text and exit code.
    function Invoke-Script([hashtable]$Change = @{}) {
        $arguments = @{ EnvironmentUrl = $script:Env; RecordId = $script:Id; OutputFolder = $script:Folder }
        foreach ($k in $Change.Keys) { if ($null -eq $Change[$k]) { $arguments.Remove($k) } else { $arguments[$k] = $Change[$k] } }
        $out = & $script:ScriptPath @arguments *>&1 | Out-String
        return [pscustomobject]@{ Out = $out; Exit = $LASTEXITCODE }
    }

    function Assert-Refused($Result, [string]$Text, [int]$Calls) {
        $Result.Exit | Should -Be 1 -Because $Result.Out
        $Result.Out | Should -Match $Text
        $Result.Out | Should -Not -MatchExactly 'SAVED|CONTENT-OF-THE-ROW|NAME-IN-THE-ROW|REASONS-IN-THE-ROW'
        $global:Fake.Calls.Count | Should -Be $Calls
        @(Get-ChildItem -LiteralPath $script:Folder -File -Recurse | Where-Object Name -Like 'close-record-*').Count | Should -Be 0
    }
}

AfterAll {
    Remove-Variable -Name Fake -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
}

Describe 'Save-CloseRecord' {
    BeforeEach {
        $script:Folder = (New-Item -ItemType Directory -Path (Join-Path $TestDrive ([guid]::NewGuid().ToString('N')))).FullName
        $script:File = Join-Path $script:Folder "close-record-$($script:Id).json"
        $global:Fake = @{ Calls = [System.Collections.Generic.List[string]]::new(); Headers = $null; Row = (New-Row); Columns = (New-Columns); OnRow = $null }
    }

    It 'saves the whole row with its formatted values, with one GET for it and one for the columns, and shows only the id and the path' {
        $r = Invoke-Script
        $r.Exit | Should -Be 0 -Because $r.Out
        $global:Fake.Calls | Should -Be @("GET $($script:Env)/api/data/v9.2/sprk_processingjobs($($script:Id))",
            "GET $($script:Env)/api/data/v9.2/EntityDefinitions(LogicalName='sprk_processingjob')/Attributes?`$select=LogicalName,AttributeType,AttributeOf,IsValidForRead")
        $global:Fake.Headers.Prefer | Should -Be 'odata.include-annotations="*"'
        ($r.Out -replace '\s') | Should -BeLike "*SAVEDrecord$($script:Id)to$($script:File -replace '\s')*"
        $r.Out | Should -Not -Match 'CONTENT-OF-THE-ROW|NAME-IN-THE-ROW|REASONS-IN-THE-ROW|0123456789abcdef|2222|WARNING'

        $saved = Get-Content -Raw -LiteralPath $script:File
        $row = New-Row
        $copy = $saved | ConvertFrom-Json
        @($copy.PSObject.Properties.Name) | Should -Be @($row.PSObject.Properties.Name)
        foreach ($p in $row.PSObject.Properties) { $copy.($p.Name) | Should -Be $p.Value -Because $p.Name }
        [System.IO.File]::ReadAllBytes($script:File)[0] | Should -Be ([byte][char]'{') -Because 'the file has no byte order mark'
        $saved | Should -Match '"versionnumber": 9007199254740993'
        $saved | Should -Match '"modifiedon": "2026-12-02T10:30:00Z"'
    }

    It '-WhatIf reads and checks the row, and writes no file' {
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'WOULD SAVE'
        $global:Fake.Calls.Count | Should -Be 2
        Test-Path -LiteralPath $script:File | Should -BeFalse
        $global:Fake.Row.sprk_jobtype = 1
        (Invoke-Script @{ WhatIf = $true }).Exit | Should -Be 1
    }

    It 'refuses <Name> before any request (must fire)' -ForEach @(
        @{ Name = 'no record id'; Change = @{ RecordId = $null }; Text = 'exactly one record id' }
        @{ Name = 'an empty record id'; Change = @{ RecordId = '' }; Text = 'exactly one record id' }
        @{ Name = 'two record ids'; Change = @{ RecordId = @('5b0f7a52-3f5e-4f1c-9d6a-2f1a6f0b7c11', '5b0f7a52-3f5e-4f1c-9d6a-2f1a6f0b7c12') }; Text = 'exactly one record id' }
        @{ Name = 'two record ids in one text'; Change = @{ RecordId = '5b0f7a52-3f5e-4f1c-9d6a-2f1a6f0b7c11,5b0f7a52-3f5e-4f1c-9d6a-2f1a6f0b7c12' }; Text = 'not the id of one record' }
        @{ Name = 'text that is no id'; Change = @{ RecordId = 'all' }; Text = 'not the id of one record' }
        @{ Name = 'an empty id'; Change = @{ RecordId = '00000000-0000-0000-0000-000000000000' }; Text = 'not the id of one record' }
        @{ Name = 'no environment'; Change = @{ EnvironmentUrl = $null }; Text = 'not an https environment URL' }
        @{ Name = 'an environment that is not https'; Change = @{ EnvironmentUrl = 'http://some-env.crm.dynamics.com' }; Text = 'not an https environment URL' }
        @{ Name = 'no output folder'; Change = @{ OutputFolder = $null }; Text = 'not an existing folder' }
        @{ Name = 'an output folder that is not there'; Change = @{ OutputFolder = (Join-Path ([System.IO.Path]::GetTempPath()) 'no-such-folder-405o') }; Text = 'not an existing folder' }
    ) {
        Assert-Refused (Invoke-Script $Change) $Text 0
    }

    It 'takes an id in capitals with a blank around it, and an environment with a slash at its end' {
        (Invoke-Script @{ RecordId = " $($script:Id.ToUpperInvariant()) "; EnvironmentUrl = "$($script:Env)/" }).Exit | Should -Be 0
        Test-Path -LiteralPath $script:File | Should -BeTrue
    }

    It 'refuses a folder in a git work tree: <Name> (must fire)' -ForEach @(
        @{ Name = 'its root'; Kind = 'Directory'; Below = '' }
        @{ Name = 'a folder below it'; Kind = 'Directory'; Below = 'a/b' }
        @{ Name = 'a folder below a linked work tree, whose .git is a file'; Kind = 'File'; Below = 'a' }
    ) {
        $null = New-Item -ItemType $Kind -Path (Join-Path $script:Folder '.git')
        $out = if ($Below) { (New-Item -ItemType Directory -Path (Join-Path $script:Folder $Below)).FullName } else { $script:Folder }
        Assert-Refused (Invoke-Script @{ OutputFolder = $out }) 'git work tree' 0
    }

    It 'refuses this repository (must fire), and takes a folder beside a work tree' {
        $null = New-Item -ItemType Directory -Path (Join-Path $script:Folder 'tree/.git')
        $beside = (New-Item -ItemType Directory -Path (Join-Path $script:Folder 'beside')).FullName
        Assert-Refused (Invoke-Script @{ OutputFolder = $PSScriptRoot }) 'git work tree' 0
        (Invoke-Script @{ OutputFolder = $beside }).Exit | Should -Be 0
    }

    It 'refuses a folder that is a link into a git work tree (must fire), and takes a link to another folder' {
        $null = New-Item -ItemType Directory -Path (Join-Path $script:Folder 'tree/.git'), (Join-Path $script:Folder 'tree/in'), (Join-Path $script:Folder 'plain')
        $kind = if ($IsWindows) { 'Junction' } else { 'SymbolicLink' }
        $links = foreach ($to in 'tree/in', 'plain') {
            (New-Item -ItemType $kind -Path (Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))) -Target (Join-Path $script:Folder $to)).FullName
        }
        try {
            Assert-Refused (Invoke-Script @{ OutputFolder = $links[0] }) 'git work tree' 0
            (Invoke-Script @{ OutputFolder = $links[1] }).Exit | Should -Be 0
        } finally {
            foreach ($link in $links) { [System.IO.Directory]::Delete($link) }   # the link only
        }
    }

    It 'refuses a file that is there already and leaves it as it is (must fire)' {
        Set-Content -LiteralPath $script:File -Value 'earlier'
        $r = Invoke-Script
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'there already'
        (Get-Content -Raw -LiteralPath $script:File).Trim() | Should -Be 'earlier'
        $global:Fake.Calls.Count | Should -Be 0
    }

    It 'refuses a row that is not a close record: <Name> (must fire)' -ForEach @(
        @{ Name = 'another job type'; Column = 'sprk_jobtype'; Value = 1 }
        @{ Name = 'no job type'; Column = 'sprk_jobtype'; Value = $null }
        @{ Name = 'another name, and a document that is not of a close'; Column = 'sprk_name'; Value = 'Rules run 0123456789abcdef0123456789abcdef'; Document = '{"schema":"CONTENT-OF-THE-ROW"}' }
        @{ Name = 'another name, and a document whose choice is empty'; Column = 'sprk_name'; Value = 'Rules run'; Document = '{"closeChoice":null}' }
        @{ Name = 'no name, and no document'; Column = 'sprk_name'; Value = $null; Document = $null }
        @{ Name = 'another name, and a document that cannot be read'; Column = 'sprk_name'; Value = 'Rules run'; Document = 'no document' }
    ) {
        $global:Fake.Row.$Column = $Value
        if ($Column -eq 'sprk_name') { $global:Fake.Row.sprk_result = $Document }
        Assert-Refused (Invoke-Script) 'is not a close record' 1
    }

    It 'takes a close record under another name: known by <Name>' -ForEach @(
        @{ Name = 'its document'; Document = '{"closeChoice":{"outcome":"Completed"}}'; RecordId = '5b0f7a52-3f5e-4f1c-9d6a-2f1a6f0b7c11' }
        @{ Name = 'the id of its close'; Document = 'no document'; RecordId = '875955b0-602e-51ee-b5b4-1752142eab5a' }   # the same pair: CloseChoiceRecordTests.cs
    ) {
        $global:Fake.Row.sprk_name = 'another name'
        $global:Fake.Row.sprk_result = $Document
        $global:Fake.Row.sprk_processingjobid = $RecordId
        $r = Invoke-Script @{ RecordId = $RecordId }
        $r.Exit | Should -Be 0 -Because $r.Out
        Test-Path -LiteralPath (Join-Path $script:Folder "close-record-$RecordId.json") | Should -BeTrue
    }

    It 'takes a close record whose document cannot be read' {
        $global:Fake.Row.sprk_result = 'no document'
        (Invoke-Script).Exit | Should -Be 0
    }

    It 'refuses another row than the one that was asked for, a copy that is not whole, and a row that is not there (must fire)' {
        $global:Fake.Row.sprk_processingjobid = '5b0f7a52-3f5e-4f1c-9d6a-2f1a6f0b7c12'
        Assert-Refused (Invoke-Script) 'is not the row' 1
        $global:Fake.Row = New-Row
        $global:Fake.Row.PSObject.Properties.Remove('_modifiedonbehalfby_value')
        Assert-Refused (Invoke-Script) 'came without _modifiedonbehalfby_value\.' 3
        $global:Fake.Row = $null
        Assert-Refused (Invoke-Script) 'HTTP 404' 4
    }

    It 'refuses a row without <Name> (must fire)' -ForEach @(
        @{ Name = 'the column of the reasons'; Column = 'sprk_taskchoicereasons'; Listed = $true }
        @{ Name = 'the column of the reasons, also when the table does not list it'; Column = 'sprk_taskchoicereasons'; Listed = $false }
        @{ Name = 'another column that the table lists'; Column = 'sprk_errorcode'; Listed = $true }
        @{ Name = 'a lookup that the table lists'; Column = '_ownerid_value'; Listed = $true }
    ) {
        $global:Fake.Row.PSObject.Properties.Remove($Column)
        if (-not $Listed) { $global:Fake.Columns = @($global:Fake.Columns | Where-Object LogicalName -NE $Column) }
        Assert-Refused (Invoke-Script) "came without $Column\." 2
    }

    It 'refuses when the table lists no column (must fire)' {
        $global:Fake.Columns = @()
        Assert-Refused (Invoke-Script) 'columns of sprk_processingjob could not be read' 2
    }

    It 'saves a record without reasons, and warns in one line that a System Administrator has to save it: <Name>' -ForEach @(
        @{ Name = 'no value'; Value = $null }
        @{ Name = 'an empty text'; Value = '' }
    ) {
        $global:Fake.Row.sprk_taskchoicereasons = $Value
        $r = Invoke-Script
        $r.Exit | Should -Be 0 -Because $r.Out
        ($r.Out -replace '\s+', ' ') | Should -Match 'WARNING: the row has no reasons in sprk_taskchoicereasons.*a System Administrator has to save the record'
        [regex]::Matches($r.Out, 'WARNING').Count | Should -Be 1
        Test-Path -LiteralPath $script:File | Should -BeTrue
    }

    It 'removes the file that it made when the write fails, so that the next run can save it (must fire)' {
        function global:Set-Content { param($LiteralPath, $Value, $Encoding, [switch]$NoNewline) [System.IO.File]::WriteAllText($LiteralPath, $Value.Substring(0, 9)); throw 'fake: the disk is full' }
        try { Assert-Refused (Invoke-Script) 'the disk is full' 2 } finally { Remove-Item -Path 'Function:\Set-Content' }
        (Invoke-Script).Exit | Should -Be 0
        (Get-Content -Raw -LiteralPath $script:File | ConvertFrom-Json).sprk_processingjobid | Should -Be $script:Id
    }

    It 'leaves a file as it is that somebody made while the row was read (must fire)' {
        $global:Fake.OnRow = { [System.IO.File]::WriteAllText($script:File, 'of somebody else') }
        $r = Invoke-Script
        $r.Exit | Should -Be 1 -Because $r.Out
        $r.Out | Should -Not -MatchExactly 'SAVED'
        [System.IO.File]::ReadAllText($script:File) | Should -Be 'of somebody else'
    }

    It 'names the same job type and name as the code that writes the records' {
        $text = Get-Content -Raw $script:ScriptPath
        $bff = Join-Path $script:RepoRoot 'src' 'server' 'api' 'Sprk.Bff.Api'
        (Get-Content -Raw (Join-Path $bff 'Models' 'ProcessingJob.cs')) | Should -Match 'RulesEvaluation = 9,'
        $text | Should -Match '\$RulesEvaluation = 9\r?\n'
        $prefix = [regex]::Match((Get-Content -Raw (Join-Path $bff 'Services' 'Rules' 'Evaluation' 'RunRecorder.CloseChoice.cs')), 'CloseChoiceNamePrefix = "([^"]+)"').Groups[1].Value
        $prefix | Should -Not -BeNullOrEmpty
        $text | Should -BeLike "*`$NamePrefix = '$prefix'*"
    }
}
