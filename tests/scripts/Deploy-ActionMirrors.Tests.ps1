# The prompt that scripts/Deploy-ActionMirrors.ps1 stores must equal its mirror file, minus the $comment* keys (#3763: every string
# in a list was stored as {"Length":N}, so eleven dev actions ran without their constraints). Offline: only the script's functions are loaded.
# Run: Invoke-Pester tests/scripts/Deploy-ActionMirrors.Tests.ps1   (Pester 5)

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
    $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $script:RepoRoot 'scripts/Deploy-ActionMirrors.ps1'), [ref]$null, [ref]$null)
    foreach ($name in 'Remove-CommentKeys', 'Get-JpsSystemPrompt') {
        $fn = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }, $true)
        . ([scriptblock]::Create($fn.Extent.Text))
    }
    $script:Keys = '$schema', '$version', 'instruction', 'input', 'output', 'examples', 'metadata'
    function ConvertTo-StoredPrompt([string]$Mirror) { Get-JpsSystemPrompt -Def ($Mirror | ConvertFrom-Json) -Keys $script:Keys }
    function ConvertTo-Canonical([string]$Json) { ConvertTo-Json -InputObject ($Json | ConvertFrom-Json) -Depth 40 -Compress }
}

Describe 'Deploy-ActionMirrors stored prompt' {
    It 'keeps every value and drops only the comment keys' {
        $mirror = @'
{"actionCode":"x","$schema":"s","$version":1,"instruction":{"$comment":"c","role":"r","task":"t","constraints":["one","two"]},
 "output":{"fields":[{"name":"a","type":"array","enum":["only"],"$comment1":"c"}],"structuredOutput":true},
 "examples":[],"metadata":{"tags":["t1"],"authorLevel":2,"note":null,"nested":[[1,2],["a"]]}}
'@
        $expected = @'
{"$schema":"s","$version":1,"instruction":{"role":"r","task":"t","constraints":["one","two"]},
 "output":{"fields":[{"name":"a","type":"array","enum":["only"]}],"structuredOutput":true},
 "examples":[],"metadata":{"tags":["t1"],"authorLevel":2,"note":null,"nested":[[1,2],["a"]]}}
'@
        ConvertTo-Canonical (ConvertTo-StoredPrompt $mirror) | Should -Be (ConvertTo-Canonical $expected)
    }

    It 'returns nothing for a flat mirror' {
        ConvertTo-StoredPrompt '{"actionCode":"x","systemPrompt":"text"}' | Should -BeNullOrEmpty
    }
}
