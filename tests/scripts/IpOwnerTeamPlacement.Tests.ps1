# Must-fire / must-not-fire controls for scripts/common/IpOwnerTeamPlacement.ps1 (IP owner team business-unit placement,
# spaarke-ip-module-r1 task 046). Run: Invoke-Pester -Path tests/scripts/IpOwnerTeamPlacement.Tests.ps1 (Pester 5; CI pins 5.7.1).

BeforeAll {
    . (Join-Path $PSScriptRoot '..' '..' 'scripts' 'common' 'IpOwnerTeamPlacement.ps1')

    function New-Unit([string]$Id, [string]$Parent) { [pscustomobject]@{ businessunitid = $Id; _parentbusinessunitid_value = $Parent } }

    # root R; Secure Record S, ontology writer W, External Collaborators E and Direct messages D below it; one customer C with a child C1.
    $script:Root = 'aaaaaaaa-0000-0000-0000-000000000001'
    $script:Secure = 'aaaaaaaa-0000-0000-0000-000000000002'
    $script:Writer = 'aaaaaaaa-0000-0000-0000-000000000003'
    $script:External = 'aaaaaaaa-0000-0000-0000-000000000004'
    $script:Direct = 'aaaaaaaa-0000-0000-0000-000000000005'
    $script:Customer = 'aaaaaaaa-0000-0000-0000-000000000006'
    $script:CustomerChild = 'aaaaaaaa-0000-0000-0000-000000000007'
    $script:Reserved = @($Writer, $External, $Direct)
    $script:Units = @(
        (New-Unit $Root $null), (New-Unit $Secure $Root), (New-Unit $Writer $Root), (New-Unit $External $Root),
        (New-Unit $Direct $Root), (New-Unit $Customer $Root), (New-Unit $CustomerChild $Customer)
    )
}

Describe 'Test-IpOwnerTeamPlacement' {
    It 'must not fire: the customer unit, a unit below it, and the other reserved units are accepted' {
        Test-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $Customer -SecureBusinessUnitId $Secure | Should -BeTrue
        Test-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $CustomerChild -SecureBusinessUnitId $Secure | Should -BeTrue
        Test-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $Writer -SecureBusinessUnitId $Secure | Should -BeTrue
    }
    It 'must not fire: ids compare without regard to case' {
        Test-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $Customer.ToUpper() -SecureBusinessUnitId $Secure.ToUpper() | Should -BeTrue
    }
    It 'must fire: the root, which is the Secure Record unit''s parent' {
        Test-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $Root -SecureBusinessUnitId $Secure | Should -BeFalse
    }
    It 'must fire: the Secure Record unit itself' {
        Test-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $Secure -SecureBusinessUnitId $Secure | Should -BeFalse
    }
    It 'must fire: an ancestor further up the chain (Secure Record nested two levels below the team''s unit)' {
        $deep = @(
            (New-Unit $Root $null), (New-Unit $Customer $Root), (New-Unit $CustomerChild $Customer), (New-Unit $Secure $CustomerChild)
        )
        Test-IpOwnerTeamPlacement -Units $deep -TeamBusinessUnitId $Customer -SecureBusinessUnitId $Secure | Should -BeFalse
        Test-IpOwnerTeamPlacement -Units $deep -TeamBusinessUnitId $CustomerChild -SecureBusinessUnitId $Secure | Should -BeFalse
        Test-IpOwnerTeamPlacement -Units $deep -TeamBusinessUnitId $Root -SecureBusinessUnitId $Secure | Should -BeFalse
    }
    It 'must fire: a child of the Secure Record unit' {
        $withChild = $Units + (New-Unit 'aaaaaaaa-0000-0000-0000-0000000000a1' $Secure)
        Test-IpOwnerTeamPlacement -Units $withChild -TeamBusinessUnitId 'aaaaaaaa-0000-0000-0000-0000000000a1' -SecureBusinessUnitId $Secure | Should -BeFalse
        { Assert-IpOwnerTeamPlacement -Units $withChild -TeamBusinessUnitId 'aaaaaaaa-0000-0000-0000-0000000000a1' -SecureBusinessUnitId $Secure } | Should -Throw '*IP owner team business-unit placement refused*'
    }
    It 'must fire: a grandchild of the Secure Record unit' {
        $withGrandchild = $Units + (New-Unit 'aaaaaaaa-0000-0000-0000-0000000000a1' $Secure) + (New-Unit 'aaaaaaaa-0000-0000-0000-0000000000a2' 'aaaaaaaa-0000-0000-0000-0000000000a1')
        Test-IpOwnerTeamPlacement -Units $withGrandchild -TeamBusinessUnitId 'aaaaaaaa-0000-0000-0000-0000000000a2' -SecureBusinessUnitId $Secure | Should -BeFalse
    }
    It 'must not fire: a sibling customer unit, and a unit below it, next to a populated Secure Record subtree' {
        $withSubtree = $Units + (New-Unit 'aaaaaaaa-0000-0000-0000-0000000000a1' $Secure) + (New-Unit 'aaaaaaaa-0000-0000-0000-0000000000a2' 'aaaaaaaa-0000-0000-0000-0000000000a1')
        Test-IpOwnerTeamPlacement -Units $withSubtree -TeamBusinessUnitId $Customer -SecureBusinessUnitId $Secure | Should -BeTrue
        Test-IpOwnerTeamPlacement -Units $withSubtree -TeamBusinessUnitId $CustomerChild -SecureBusinessUnitId $Secure | Should -BeTrue
    }
    It 'must fire (fail closed): a parent that is not in the list, a parent loop, and a unit that is not in the list' {
        $orphan = @((New-Unit $Root $null), (New-Unit $Secure $Root), (New-Unit $Customer 'aaaaaaaa-0000-0000-0000-0000000000ee'))
        Test-IpOwnerTeamPlacement -Units $orphan -TeamBusinessUnitId $Customer -SecureBusinessUnitId $Secure | Should -BeFalse
        $loop = @((New-Unit $Root $null), (New-Unit $Secure $Root), (New-Unit $Customer $CustomerChild), (New-Unit $CustomerChild $Customer))
        Test-IpOwnerTeamPlacement -Units $loop -TeamBusinessUnitId $Customer -SecureBusinessUnitId $Secure | Should -BeFalse
        $secureLoop = @((New-Unit $Root $null), (New-Unit $Secure $Customer), (New-Unit $Customer $Secure))
        Test-IpOwnerTeamPlacement -Units $secureLoop -TeamBusinessUnitId $Root -SecureBusinessUnitId $Secure | Should -BeFalse
        Test-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId 'aaaaaaaa-0000-0000-0000-0000000000dd' -SecureBusinessUnitId $Secure | Should -BeFalse
    }
    It 'must fire (fail closed): a missing team or Secure Record id' {
        Test-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId '' -SecureBusinessUnitId $Secure | Should -BeFalse
        Test-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $Customer -SecureBusinessUnitId '' | Should -BeFalse
    }
}

Describe 'Assert-IpOwnerTeamPlacement' {
    It 'must not fire: returns for the customer unit' {
        { Assert-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $Customer -SecureBusinessUnitId $Secure } | Should -Not -Throw
    }
    It 'must fire: throws, naming the placement, for the root and for the Secure Record unit' {
        { Assert-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $Root -SecureBusinessUnitId $Secure } | Should -Throw '*IP owner team business-unit placement refused*'
        { Assert-IpOwnerTeamPlacement -Units $Units -TeamBusinessUnitId $Secure -SecureBusinessUnitId $Secure } | Should -Throw '*IP owner team business-unit placement refused*'
    }
}

Describe 'Resolve-IpTeamBusinessUnit' {
    It 'finds the one customer unit and leaves out Secure Record and the reserved units' {
        $r = Resolve-IpTeamBusinessUnit -Units $Units -RootId $Root -SecureId $Secure -ReservedIds $Reserved
        $r.Status | Should -Be 'Customer'
        $r.BusinessUnitId | Should -Be $Customer
    }
    It 'is ambiguous with two customer units and none requested; a requested one decides' {
        $two = $Units + (New-Unit 'aaaaaaaa-0000-0000-0000-000000000008' $Root)
        $r = Resolve-IpTeamBusinessUnit -Units $two -RootId $Root -SecureId $Secure -ReservedIds $Reserved
        $r.Status | Should -Be 'Ambiguous'
        $r.Candidates.Count | Should -Be 2
        (Resolve-IpTeamBusinessUnit -Units $two -RootId $Root -SecureId $Secure -ReservedIds $Reserved -RequestedId $Customer).BusinessUnitId | Should -Be $Customer
    }
    It 'refuses a requested unit that is the root, Secure Record, reserved, below a customer unit, or unknown' {
        foreach ($bad in $Root, $Secure, $Writer, $External, $Direct, $CustomerChild, 'aaaaaaaa-0000-0000-0000-0000000000ff') {
            (Resolve-IpTeamBusinessUnit -Units $Units -RootId $Root -SecureId $Secure -ReservedIds $Reserved -RequestedId $bad).Status | Should -Be 'Refused' -Because $bad
        }
    }
    It 'falls back to the root only when no customer unit exists, and that placement fails the assertion (no role is granted there)' {
        $none = @((New-Unit $Root $null), (New-Unit $Secure $Root), (New-Unit $Writer $Root))
        $r = Resolve-IpTeamBusinessUnit -Units $none -RootId $Root -SecureId $Secure -ReservedIds $Reserved
        $r.Status | Should -Be 'RootOnly'
        $r.BusinessUnitId | Should -Be $Root
        Test-IpOwnerTeamPlacement -Units $none -TeamBusinessUnitId $r.BusinessUnitId -SecureBusinessUnitId $Secure | Should -BeFalse
    }
}
