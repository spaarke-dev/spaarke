# DemoBffAuth.ps1 - a USER token for a DEMO stamp's BFF, for operator scripts (demo environment plan W3, decision 1).
#
# Dot-sourced by scripts/Load-DemoSampleData.ps1 (-Files). The stamp BFF only accepts user tokens from clients that its
# app registration pre-authorizes. The Azure CLI is not one of them (AADSTS65001). Provisioning (H3) pre-authorizes
# "Spaarke Operator Tools (Demo)" (scripts/provisioning/Register-OperatorToolsClient.ps1) on DEMO stamps only. That
# client is a secret-free public client with one redirect, http://localhost, and it does not allow device code or
# username/password sign-in. So the only flow is the interactive browser one used here: authorization code with PKCE
# (RFC 7636) and a loopback listener (RFC 8252 section 7.3: any port is accepted for http://localhost).
#
# The operator opens the printed URL in a browser, signs in as themselves, and the browser returns to the listener.
# Nothing is stored on disk. The access token lives in the calling script's memory only, and the refresh token is
# never requested (the offline scope is not asked for): one sign-in covers one run.

$script:DemoBffOperatorClientId = 'ec3c52c1-3f6f-41ac-b50e-2a251096fdb7'   # Spaarke Operator Tools (Demo), Spaarke tenant
$script:DemoBffSpaarkeTenantId = 'a221a95e-6abc-4434-aecc-e48338a1b2f2'

function ConvertTo-DemoBase64Url {
    param([Parameter(Mandatory)][byte[]]$Bytes)
    return [Convert]::ToBase64String($Bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

function New-DemoPkcePair {
    <# A PKCE verifier (43 chars, 32 random bytes) and its S256 challenge. #>
    $bytes = [byte[]]::new(32)
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    $verifier = ConvertTo-DemoBase64Url $bytes
    $hash = [System.Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($verifier))
    return @{ Verifier = $verifier; Challenge = (ConvertTo-DemoBase64Url $hash) }
}

function Get-DemoFreeLoopbackPort {
    $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $l.Start()
    try { return ([System.Net.IPEndPoint]$l.LocalEndpoint).Port } finally { $l.Stop() }
}

function Get-DemoBffUserToken {
    <#
      Signs the operator in (browser) and returns @{ AccessToken; ExpiresOn; Upn; ObjectId } for the BFF app whose
      application id is -BffAppId. The scope is api://<BffAppId>/user_impersonation, the BFF's one delegated scope.
      -LoginHint pre-fills the account. -TimeoutSeconds bounds the wait for the browser to come back.
    #>
    param(
        [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F-]{36}$')][string]$BffAppId,
        [string]$LoginHint,
        [int]$TimeoutSeconds = 300,
        [string]$ClientId = $script:DemoBffOperatorClientId,
        [string]$TenantId = $script:DemoBffSpaarkeTenantId
    )
    $pkce = New-DemoPkcePair
    $stateBytes = [byte[]]::new(16); [System.Security.Cryptography.RandomNumberGenerator]::Fill($stateBytes)
    $state = ConvertTo-DemoBase64Url $stateBytes
    $port = Get-DemoFreeLoopbackPort
    $redirect = "http://localhost:$port/"
    $scope = "api://$BffAppId/user_impersonation"
    $authority = "https://login.microsoftonline.com/$TenantId/oauth2/v2.0"

    $query = [ordered]@{
        client_id             = $ClientId
        response_type         = 'code'
        redirect_uri          = $redirect
        response_mode         = 'query'
        scope                 = $scope
        state                 = $state
        code_challenge        = $pkce.Challenge
        code_challenge_method = 'S256'
        prompt                = 'select_account'
    }
    if ($LoginHint) { $query['login_hint'] = $LoginHint }
    $qs = ($query.GetEnumerator() | ForEach-Object { "$($_.Key)=$([uri]::EscapeDataString([string]$_.Value))" }) -join '&'
    $authorizeUrl = "$authority/authorize?$qs"

    $listener = [System.Net.HttpListener]::new()
    $listener.Prefixes.Add($redirect)
    $listener.Start()
    try {
        Write-Host ''
        Write-Host '  Sign in as yourself to the stamp BFF. Open this URL in a browser on THIS machine:' -ForegroundColor Cyan
        Write-Host "  $authorizeUrl"
        Write-Host "  Waiting up to $TimeoutSeconds s for the browser to return to $redirect ..." -ForegroundColor Gray

        $pending = $listener.GetContextAsync()
        if (-not $pending.Wait([TimeSpan]::FromSeconds($TimeoutSeconds))) { throw "No sign-in came back within $TimeoutSeconds s." }
        $ctx = $pending.Result
        $params = [System.Web.HttpUtility]::ParseQueryString($ctx.Request.Url.Query)
        $ok = ($params['state'] -eq $state) -and $params['code']
        $page = if ($ok) { 'Signed in. You can close this tab and return to the terminal.' } else { 'Sign-in failed. See the terminal.' }
        $buf = [Text.Encoding]::UTF8.GetBytes("<html><body style='font-family:sans-serif'><p>$page</p></body></html>")
        $ctx.Response.ContentType = 'text/html; charset=utf-8'
        $ctx.Response.OutputStream.Write($buf, 0, $buf.Length)
        $ctx.Response.Close()
        if ($params['error']) { throw "Sign-in refused: $($params['error']) $($params['error_description'])" }
        if ($params['state'] -ne $state) { throw 'Sign-in response had the wrong state value; refusing it.' }
        if (-not $params['code']) { throw 'Sign-in response had no authorization code.' }
        $code = $params['code']
    }
    finally { $listener.Stop(); $listener.Close() }

    $body = @{
        client_id     = $ClientId
        grant_type    = 'authorization_code'
        code          = $code
        redirect_uri  = $redirect
        code_verifier = $pkce.Verifier
        scope         = $scope
    }
    # A public client (desktop redirect type) redeems the code with the verifier and no secret.
    $tok = Invoke-RestMethod -Method Post -Uri "$authority/token" -Body $body -ContentType 'application/x-www-form-urlencoded'
    $claims = ConvertFrom-DemoJwtPayload $tok.access_token
    if ($claims.aud -ne "api://$BffAppId" -and $claims.aud -ne $BffAppId) { throw "Token audience '$($claims.aud)' is not the BFF app $BffAppId." }
    if ($claims.idtyp -eq 'app' -or -not $claims.scp) { throw 'Token is not a delegated user token.' }
    return @{
        AccessToken = $tok.access_token
        ExpiresOn   = [DateTimeOffset]::FromUnixTimeSeconds([long]$claims.exp)
        Upn         = $(if ($claims.upn) { $claims.upn } else { $claims.preferred_username })
        ObjectId    = $claims.oid
    }
}

function ConvertFrom-DemoJwtPayload {
    <# Decodes (does NOT validate) a JWT's payload, for the checks above and the run log. The BFF validates it. #>
    param([Parameter(Mandatory)][string]$Jwt)
    $p = $Jwt.Split('.')[1].Replace('-', '+').Replace('_', '/')
    switch ($p.Length % 4) { 2 { $p += '==' } 3 { $p += '=' } }
    return [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($p)) | ConvertFrom-Json
}
