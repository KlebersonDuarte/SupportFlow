#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
$project = 'supportflow-production-test-' + [Guid]::NewGuid().ToString('N')
$compose = @('compose', '--project-name', $project, '--file', 'compose.production-test.yaml')

function New-CheckPassword {
    'Sf9!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
}

function Start-CheckApi {
    docker @compose up -d --no-deps --force-recreate api | Out-Host
    if ($LASTEXITCODE) { throw 'Could not start the API.' }
    $address = docker @compose port api 8080
    if ($address -notmatch '^127\.0\.0\.1:\d+$') { throw 'Expected a loopback port.' }
    $base = "http://$address"
    for ($attempt = 0; $attempt -lt 45; $attempt++) {
        try {
            $probe = Invoke-WebRequest "$base/api/v1/auth/me" -SkipHttpErrorCheck -TimeoutSec 3
            if ($probe.StatusCode -eq 401) { return $base }
        } catch { }
        Start-Sleep -Seconds 1
    }
    throw 'API readiness check failed.'
}

function Invoke-CheckRequest($auth, $method, $path, $expected, $body = $null) {
    $options = @{
        Uri = "$base/api/v1/$path"
        Method = $method
        SkipHttpErrorCheck = $true
        StatusCodeVariable = 'code'
        ResponseHeadersVariable = 'responseHeaders'
        TimeoutSec = 20
    }
    if ($auth) { $options.Headers = $auth }
    if ($body -is [Net.Http.HttpContent]) { $options.Body = $body }
    elseif ($null -ne $body) {
        $options.Body = $body | ConvertTo-Json -Compress
        $options.ContentType = 'application/json'
    }
    $data = Invoke-RestMethod @options
    if ($code -ne $expected) { throw "$method $path returned $code, expected $expected ($($data.code))" }
    if ($code -eq 201 -and $path -in 'admin/users', 'tickets') {
        $key = if ($path -eq 'tickets') { $data.protocol } else { $data.id }
        if (($responseHeaders.Location -join ',') -cne "/api/v1/$path/$key") {
            throw "Expected a root-relative Location after creating $path behind HTTPS ingress."
        }
    }
    return $data
}

function Get-CheckAuth($name, $password) {
    $login = Invoke-CheckRequest $null POST auth/login 200 @{ email = "$name@example.com"; password = $password }
    return @{ Authorization = "Bearer $($login.accessToken)" }
}

function Test-PrivateTicket {
    $owner = Get-CheckAuth 'owner' $ownerPassword
    $other = Get-CheckAuth 'other' $otherPassword
    $detail = Invoke-CheckRequest $owner GET $path 200
    if ($detail.protocol -ne $ticket.protocol -or $detail.status -ne 'Closed') { throw 'Ticket changed.' }
    $events = (Invoke-CheckRequest $owner GET "$path/history" 200).items
    if (($events.action -join ',') -ne 'Created,AttachmentsAdded,Claimed,Resolved,Confirmed') {
        throw 'Unexpected event history.'
    }
    $response = Invoke-WebRequest "$base/api/v1/$download" -Headers $owner
    if ([Convert]::ToBase64String($response.Content) -ne $encoded) { throw 'File changed.' }
    $null = Invoke-CheckRequest $other GET $path 404
    $null = Invoke-CheckRequest $other GET $download 404
    Write-Host "$path closed, five events, identical PNG, other requester denied twice."
}

$settings = @{
    SF_CHECK_SQL = New-CheckPassword
    SF_CHECK_ADMIN = New-CheckPassword
    SF_CHECK_APP = New-CheckPassword
    SF_CHECK_JWT = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    SF_CHECK_IMAGE = 'supportflow-api:production-check'
}
$previous = @{}
Push-Location -LiteralPath $PSScriptRoot
try {
    foreach ($name in $settings.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $settings[$name])
    }
    docker build -t $env:SF_CHECK_IMAGE .
    if ($LASTEXITCODE) { throw 'Image build failed.' }
    docker run --rm --network none --entrypoint sh $env:SF_CHECK_IMAGE -ec 'test "$(id -u)" != 0 && test -z "$(dotnet --list-sdks)" && test -z "$(find /app -name "*.cs" -o -name ".env" -o -name ".supportflow-files" -o -name "*.pfx")"'
    if ($LASTEXITCODE) { throw 'Unexpected runtime image contents or user.' }

    docker @compose up --wait -d sql
    if ($LASTEXITCODE) { throw 'SQL Server did not start.' }
    @"
CREATE DATABASE SupportFlow;
GO
CREATE LOGIN supportflow_app WITH PASSWORD = '$env:SF_CHECK_APP';
GO
"@ | docker @compose exec -T sql /bin/sh -ec 'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b'
    if ($LASTEXITCODE) { throw 'Database initialization failed.' }

    docker @compose run --rm --no-deps bootstrap
    if ($LASTEXITCODE) { throw 'Bootstrap failed.' }
    $base = Start-CheckApi
    foreach ($endpoint in @('swagger/index.html', 'swagger/v1/swagger.json')) {
        if ((Invoke-WebRequest "$base/$endpoint" -SkipHttpErrorCheck).StatusCode -ne 404) {
            throw 'Development Swagger must be disabled.'
        }
    }
    $admin = Get-CheckAuth 'admin' $env:SF_CHECK_ADMIN
    $users = Invoke-CheckRequest $admin GET admin/users 200
    if ($users.totalCount -ne 1) { throw 'Unexpected accounts in a new database.' }
    $category = Invoke-CheckRequest $admin POST admin/categories 201 @{ name = 'Network' }
    $ownerPassword = New-CheckPassword
    $otherPassword = New-CheckPassword
    $techPassword = New-CheckPassword
    foreach ($item in @(
        @{ name = 'owner'; password = $ownerPassword; role = 'Requester' }
        @{ name = 'other'; password = $otherPassword; role = 'Requester' }
        @{ name = 'tech'; password = $techPassword; role = 'Technician' }
    )) {
        $null = Invoke-CheckRequest $admin POST admin/users 201 @{
            fullName = $item.name; email = "$($item.name)@example.com"; password = $item.password; role = $item.role
        }
    }
    $owner = Get-CheckAuth 'owner' $ownerPassword
    $tech = Get-CheckAuth 'tech' $techPassword
    $encoded = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII='
    $form = [Net.Http.MultipartFormDataContent]::new()
    try {
        $form.Add([Net.Http.StringContent]::new('Network issue'), 'title')
        $form.Add([Net.Http.StringContent]::new('No connection'), 'description')
        $form.Add([Net.Http.StringContent]::new([string]$category.id), 'categoryId')
        $file = [Net.Http.ByteArrayContent]::new([Convert]::FromBase64String($encoded))
        $file.Headers.ContentType = [Net.Http.Headers.MediaTypeHeaderValue]::new('image/png')
        $form.Add($file, 'files', 'test.png')
        $ticket = Invoke-CheckRequest $owner POST tickets 201 $form
    } finally { $form.Dispose() }
    $path = "tickets/$($ticket.protocol)"
    $id = (Invoke-CheckRequest $owner GET "$path/attachments" 200).items[0].id
    $download = "$path/attachments/$id"
    $claim = Invoke-CheckRequest $tech POST "$path/claim" 200 @{ rowVersion = $ticket.rowVersion }
    $resolution = Invoke-CheckRequest $tech POST "$path/resolve" 200 @{
        rowVersion = $claim.rowVersion; resolution = 'Replaced the cable'
    }
    $null = Invoke-CheckRequest $owner POST "$path/confirm" 200 @{ rowVersion = $resolution.rowVersion }
    Test-PrivateTicket

    # Running the bootstrap again must never reset an existing administrator's password.
    $adminPassword = $env:SF_CHECK_ADMIN
    $env:SF_CHECK_ADMIN = New-CheckPassword
    docker @compose run --rm --no-deps bootstrap
    if ($LASTEXITCODE) { throw 'Second bootstrap failed.' }
    $base = Start-CheckApi
    $null = Get-CheckAuth 'admin' $adminPassword
    $null = Invoke-CheckRequest $null POST auth/login 401 @{ email = 'admin@example.com'; password = $env:SF_CHECK_ADMIN }
    Test-PrivateTicket
    Write-Host 'Production rehearsal passed. Swagger disabled, credentials preserved across container replacement.'
}
finally {
    docker @compose down --volumes
    $cleanupFailed = $LASTEXITCODE
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
    Pop-Location
    if ($cleanupFailed) { throw "Check cleanup of temporary project $project." }
}
