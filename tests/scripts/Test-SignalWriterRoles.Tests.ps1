# tests/scripts/Test-SignalWriterRoles.Tests.ps1
# ---------------------------------------------------------------------------
# field-mapping-server-write-path-r1 #2612: scripts/Test-SignalWriterRoles.ps1 checks live who may create or write Signals and
# Decision Records. These tests prove its pure checks with no az or Dataverse call: the allow-list is read whole from the guard test
# (or the script stops), a role outside a privilege's list is a problem, a service role held by a person or a team is a problem, and
# only a sign-in that is a System Administrator, directly or through a team, can see enough for a pass.
#
# Pester 5:  Invoke-Pester tests/scripts/Test-SignalWriterRoles.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $errs = $null; $tokens = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $repoRoot 'scripts/Test-SignalWriterRoles.ps1'), [ref]$tokens, [ref]$errs)
    $errs.Count | Should -Be 0
    foreach ($name in 'Get-SignalWriterAllowList', 'Get-UnlistedWriterProblems', 'Get-ServiceRoleHolderProblems', 'Test-SignInIsAdministrator') {
        $fn = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }, $true) | Select-Object -First 1
        Invoke-Expression ($fn.Extent.Text -replace "^function $name", "function script:$name")
    }
    $script:Guard = Get-Content -Raw (Join-Path $repoRoot 'tests/Spaarke.ArchTests/SignalWriterRoleGuardTests.cs')
    $script:List = @{ 'prvA' = @('Admin', 'Service'); 'prvB' = @('Admin') }
}

Describe 'Get-SignalWriterAllowList' {
    It 'reads all four privileges from the real guard test, each with System Administrator' {
        $list = Get-SignalWriterAllowList -Source $script:Guard
        $list.Count | Should -Be 4
        foreach ($roles in $list.Values) { $roles | Should -Contain 'System Administrator' }
        $list['prvCreatesprk_DecisionRecord'] | Should -Contain 'Spaarke Ontology Service'
        $list['prvWritesprk_DecisionRecord'] | Should -Not -Contain 'Spaarke Ontology Service'
    }
    It 'stops when the list is missing, empty or only partly readable' {
        { Get-SignalWriterAllowList -Source 'class X { }' } | Should -Throw
        { Get-SignalWriterAllowList -Source "AllowList = new D()`n{`n};" } | Should -Throw
        { Get-SignalWriterAllowList -Source "AllowList = new D()`n{`n [`"prvA`"] = [`"Admin`"],`n [`"prvB`"] = Shared,`n};" } | Should -Throw
        { Get-SignalWriterAllowList -Source "AllowList = new D()`n{`n [`"prvA`"] = [],`n};" } | Should -Throw
    }
}

Describe 'Get-UnlistedWriterProblems' {
    It 'finds nothing when every holder is listed, or a listed role holds nothing' {
        @(Get-UnlistedWriterProblems -AllowList $script:List -HoldersByPrivilege @{ 'prvA' = @('admin', 'Service'); 'prvB' = @() }).Count | Should -Be 0
    }
    It 'finds a role that is on no list, and one that is on another privilege''s list only' {
        $p = @(Get-UnlistedWriterProblems -AllowList $script:List -HoldersByPrivilege @{ 'prvA' = @('Admin', 'Extra'); 'prvB' = @('Service') })
        $p.Count | Should -Be 2
        $p[0] | Should -Match "'Extra' holds prvA"
        $p[1] | Should -Match "'Service' holds prvB"
    }
}

Describe 'Get-ServiceRoleHolderProblems' {
    BeforeAll {
        $script:App = [pscustomobject]@{ applicationid = 'a' }
        $script:Person = [pscustomobject]@{ applicationid = $null }
    }
    It 'finds nothing for application users only, or no holder' {
        @(Get-ServiceRoleHolderProblems -Role 'Service' -Users @($script:App) -TeamCount 0).Count | Should -Be 0
        @(Get-ServiceRoleHolderProblems -Role 'Service' -Users @() -TeamCount 0).Count | Should -Be 0
    }
    It 'finds a person, and a team even when no person holds the role' {
        @(Get-ServiceRoleHolderProblems -Role 'Service' -Users @($script:App, $script:Person) -TeamCount 0) | Should -Match '1 user'
        @(Get-ServiceRoleHolderProblems -Role 'Service' -Users @() -TeamCount 2) | Should -Match '2 team'
    }
}

Describe 'Test-SignInIsAdministrator' {
    BeforeAll {
        $script:Me = '11111111-1111-1111-1111-111111111111'
        $script:Other = '22222222-2222-2222-2222-222222222222'
    }
    It 'is true for a direct holder' {
        Test-SignInIsAdministrator -UserId $script:Me -DirectHolderIds @($script:Other, $script:Me) -TeamMemberIds @() | Should -BeTrue
    }
    It 'is true for a member of a team that holds the role' {
        Test-SignInIsAdministrator -UserId $script:Me -DirectHolderIds @($script:Other) -TeamMemberIds @($script:Me) | Should -BeTrue
    }
    It 'is false for neither, for no holders read, and for an empty id' {
        Test-SignInIsAdministrator -UserId $script:Me -DirectHolderIds @($script:Other) -TeamMemberIds @($script:Other) | Should -BeFalse
        Test-SignInIsAdministrator -UserId $script:Me -DirectHolderIds @() -TeamMemberIds @() | Should -BeFalse
        Test-SignInIsAdministrator -UserId ([guid]::Empty) -DirectHolderIds @([guid]::Empty) -TeamMemberIds @() | Should -BeFalse
    }
}
