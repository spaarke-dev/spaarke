<#
.SYNOPSIS
    Refuses an external SPA deploy that was not dispatched from a deploy tag for the commit it builds.

.DESCRIPTION
    `deploy-external-spa.yml` builds the ref it is dispatched from. Dispatched from a branch, it builds whatever
    that branch holds at that moment, which may be later than the commit the owner approved (2026-11-19: a later
    master SHA went out and was reported only afterwards). This check runs first in the workflow and passes only
    when:
      - the ref is a tag `refs/tags/external-spa-<environment>-<sha>` or
        `refs/tags/external-spa-<environment>-rollback-<sha>`, with <environment> the run's target (dev or prod);
      - <sha> is 7 to 40 hex characters and the commit the run checked out starts with it.
    On success it prints the tag and the full SHA being built. See .claude/FAILURE-MODES.md G-28.

    Enforced by: this script (step "Check the deploy ref" in .github/workflows/deploy-external-spa.yml); controls in
    tests/scripts/Assert-SpaDeployRef.Tests.ps1 (CI ci-standalone-checks.yml, agent-guard-tests).

.PARAMETER Ref
    The dispatching ref (GITHUB_REF), for example refs/tags/external-spa-dev-b3968a45eb.

.PARAMETER Sha
    The commit the run checked out (GITHUB_SHA).

.PARAMETER Environment
    The target environment input: dev or prod.

.OUTPUTS
    Exit 0 when the ref is a deploy tag for the commit being built; exit 1 otherwise, with a ::error:: line.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][AllowEmptyString()][string]$Ref,
    [Parameter(Mandatory)][AllowEmptyString()][string]$Sha,
    [Parameter(Mandatory)][AllowEmptyString()][string]$Environment
)

function Write-RefError([string]$Message) {
    Write-Output "::error::$Message See .claude/FAILURE-MODES.md G-28 and docs/guides/EXTERNAL-ACCESS-TEAMS-APP-GUIDE.md (deploy steps)."
    exit 1
}

if ($Environment -notin @('dev', 'prod')) {
    Write-RefError "environment must be dev or prod (got '$Environment')."
}
if ($Sha -notmatch '^[0-9a-f]{40}$') {
    Write-RefError "the checked-out commit is not a full SHA (got '$Sha')."
}

$pattern = "^refs/tags/external-spa-$Environment-(?:rollback-)?(?<sha>[0-9a-f]{7,40})$"
$m = [regex]::Match($Ref, $pattern)
if (-not $m.Success) {
    Write-RefError ("the deploy must be dispatched from tag external-spa-$Environment-<sha> " +
        "(or external-spa-$Environment-rollback-<sha>), not '$Ref'. A branch builds whatever it holds when the run " +
        "starts, which may not be the commit that was approved.")
}

$tagSha = $m.Groups['sha'].Value
if (-not $Sha.StartsWith($tagSha)) {
    Write-RefError "tag '$Ref' names $tagSha but the run checked out $Sha. Re-create the tag on the approved commit."
}

Write-Output "Deploy ref OK: $Ref builds $Sha ($Environment)."
exit 0
