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

function ConvertTo-DemoPrintable {
    <# Text from a request, safe to print: control characters (terminal escapes included) removed, length capped. #>
    param([string]$Text)
    $clean = [regex]::Replace("$Text", '[\p{Cc}]', '')
    if ($clean.Length -gt 300) { $clean = $clean.Substring(0, 300) + '...' }
    return $clean
}

function Wait-DemoAuthCallback {
    <#
      Waits on a started loopback listener for the browser's return and gives back the authorization code. Only a
      request from this machine, to path "/", whose state matches exactly (case-sensitive) is the sign-in. Anything
      else (a probe, a favicon, a request with no or another state) gets 404 and the wait goes on, so a stray request
      cannot end the sign-in. A matching request that carries an error ends it with that error. Throws on timeout.
    #>
    param(
        [Parameter(Mandatory)][System.Net.HttpListener]$Listener,
        [Parameter(Mandatory)][string]$State,
        [Parameter(Mandatory)][int]$TimeoutSeconds
    )
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
    $pending = $null
    while ($true) {
        if (-not $pending) { $pending = $Listener.GetContextAsync() }
        $left = $deadline - [DateTimeOffset]::UtcNow
        if ($left -le [TimeSpan]::Zero -or -not $pending.Wait($left)) { throw "No sign-in came back within $TimeoutSeconds s." }
        $ctx = $pending.Result
        $pending = $null
        $req = $ctx.Request
        $params = [System.Web.HttpUtility]::ParseQueryString($req.Url.Query)
        $isCallback = $req.RemoteEndPoint -and [System.Net.IPAddress]::IsLoopback($req.RemoteEndPoint.Address) -and
            $req.Url.AbsolutePath -eq '/' -and ($params['state'] -ceq $State) -and ($params['code'] -or $params['error'])
        $page = if (-not $isCallback) { $null } elseif ($params['code'] -and -not $params['error']) { 'Signed in. You can close this tab and return to the terminal.' } else { 'Sign-in failed. See the terminal.' }
        try {
            if ($page) {
                $buf = [Text.Encoding]::UTF8.GetBytes("<html><body style='font-family:sans-serif'><p>$page</p></body></html>")
                $ctx.Response.ContentType = 'text/html; charset=utf-8'
                $ctx.Response.OutputStream.Write($buf, 0, $buf.Length)
            }
            else { $ctx.Response.StatusCode = 404 }
            $ctx.Response.Close()
        }
        catch { $null = $_ }   # the browser went away; the result below does not depend on the page
        if (-not $isCallback) { continue }
        if ($params['error']) { throw "Sign-in refused: $(ConvertTo-DemoPrintable $params['error']) $(ConvertTo-DemoPrintable $params['error_description'])" }
        return "$($params['code'])"
    }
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
        $code = Wait-DemoAuthCallback -Listener $listener -State $state -TimeoutSeconds $TimeoutSeconds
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
