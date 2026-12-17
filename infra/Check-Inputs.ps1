#Requires -Version 7.2
$ErrorActionPreference = 'Stop'

if ($env:AZURE_ENV_NAME -cnotmatch '^[a-z][a-z0-9-]{2,23}$') {
    throw 'Use an environment name of 3 to 24 lowercase letters, digits or hyphens, starting with a letter.'
}

$ip = $null
if (![Net.IPAddress]::TryParse($env:SUPPORTFLOW_PRESENTER_IP, [ref]$ip) -or
    $ip.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork -or
    $ip.ToString() -cne $env:SUPPORTFLOW_PRESENTER_IP -or
    $ip.ToString() -match '^(0|10|127|169\.254|172\.(1[6-9]|2[0-9]|3[01])|192\.168|22[4-9]|23[0-9]|24[0-9]|25[0-5])\.') {
    throw 'Set SUPPORTFLOW_PRESENTER_IP to one public IPv4 address without a CIDR suffix.'
}

$adminId = [Guid]::Empty
if (![Guid]::TryParseExact($env:SUPPORTFLOW_ADMIN_OBJECT_ID, 'D', [ref]$adminId) -or
    $adminId -eq [Guid]::Empty -or [string]::IsNullOrWhiteSpace($env:SUPPORTFLOW_ADMIN_LOGIN)) {
    throw 'Provide the Microsoft Entra user object ID and login for the SQL administrator.'
}

if ($env:SUPPORTFLOW_IMAGE_DIGEST -cnotmatch '^(foundation|sha256:[a-f0-9]{64})$') {
    throw 'Use foundation for the first pass or an immutable sha256 digest for the API.'
}

$keyBytes = [byte[]]::new(32)
$written = 0
if (![Convert]::TryFromBase64String($env:SUPPORTFLOW_JWT_KEY, $keyBytes, [ref]$written) -or $written -ne 32) {
    throw 'Set SUPPORTFLOW_JWT_KEY in this process to 32 random bytes encoded as Base64.'
}
Write-Host 'Local input validation passed.'
