# Must-fire / must-not-fire controls for scripts/quality/Assert-SpaDeployRef.ps1 (FAILURE-MODES G-28).
# Run: Invoke-Pester -Path tests/scripts/Assert-SpaDeployRef.Tests.ps1 (Pester 5; CI pins 5.7.1).

BeforeAll {
    $script:Guard = Join-Path $PSScriptRoot '..' '..' 'scripts' 'quality' 'Assert-SpaDeployRef.ps1'
    $script:Full = 'b3968a45eb0c1d2e3f405162738495a6b7c8d9e0'

    function Invoke-Guard([string]$Ref, [string]$Sha, [string]$Environment) {
        $out = & pwsh -NoProfile -File $script:Guard -Ref $Ref -Sha $Sha -Environment $Environment 2>&1
        [pscustomobject]@{ Code = $LASTEXITCODE; Output = ($out -join "`n") }
    }
}

Describe 'Assert-SpaDeployRef must fire' {
    It 'refuses a branch ref' {
        $r = Invoke-Guard 'refs/heads/master' $Full 'dev'
        $r.Code | Should -Be 1
        $r.Output | Should -Match '::error::.*external-spa-dev-<sha>'
    }
    It 'refuses a tag for the other environment' {
        (Invoke-Guard 'refs/tags/external-spa-prod-b3968a45eb' $Full 'dev').Code | Should -Be 1
        (Invoke-Guard 'refs/tags/external-spa-dev-b3968a45eb' $Full 'prod').Code | Should -Be 1
    }
    It 'refuses a tag whose sha is not the commit being built' {
        $r = Invoke-Guard 'refs/tags/external-spa-dev-e767345bdc' $Full 'dev'
        $r.Code | Should -Be 1
        $r.Output | Should -Match 'names e767345bdc but the run checked out'
    }
    It 'refuses a malformed tag' {
        foreach ($ref in 'refs/tags/external-spa-dev-', 'refs/tags/external-spa-dev-b39', 'refs/tags/external-spa-dev-B3968A45EB',
                         'refs/tags/external-spa-dev-b3968a45eb-extra', 'refs/tags/x-external-spa-dev-b3968a45eb', '') {
            (Invoke-Guard $ref $Full 'dev').Code | Should -Be 1 -Because $ref
        }
    }
    It 'refuses an unknown environment or a short checked-out sha' {
        (Invoke-Guard 'refs/tags/external-spa-test-b3968a45eb' $Full 'test').Code | Should -Be 1
        (Invoke-Guard 'refs/tags/external-spa-dev-b3968a45eb' 'b3968a45eb' 'dev').Code | Should -Be 1
    }
}

Describe 'Assert-SpaDeployRef must not fire' {
    It 'accepts a deploy tag on the commit being built' {
        $r = Invoke-Guard 'refs/tags/external-spa-dev-b3968a45eb' $Full 'dev'
        $r.Code | Should -Be 0
        $r.Output | Should -Match "builds $Full \(dev\)"
    }
    It 'accepts a rollback tag, a full-sha tag and a prod tag' {
        (Invoke-Guard 'refs/tags/external-spa-dev-rollback-b3968a45eb' $Full 'dev').Code | Should -Be 0
        (Invoke-Guard "refs/tags/external-spa-dev-$Full" $Full 'dev').Code | Should -Be 0
        (Invoke-Guard 'refs/tags/external-spa-prod-b3968a4' $Full 'prod').Code | Should -Be 0
    }
}
