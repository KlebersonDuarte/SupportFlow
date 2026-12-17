#Requires -Version 7.2
param([string]$Bicep = 'bicep')

$ErrorActionPreference = 'Stop'
$infra = Join-Path $PSScriptRoot 'infra'
$template = & $Bicep build "$infra/main.bicep" --no-restore --stdout
if ($LASTEXITCODE) { throw 'Bicep compilation failed.' }
$arm = ($template -join [Environment]::NewLine) | ConvertFrom-Json -AsHashtable
$bindings = (Get-Content "$infra/main.parameters.json" -Raw | ConvertFrom-Json -AsHashtable).parameters
if (Compare-Object @($bindings.Keys) @($arm.parameters.Keys)) { throw 'Parameter file is out of sync.' }

$stack = ($arm.resources | Where-Object type -eq 'Microsoft.Resources/deployments').properties.template
$api = $stack.resources | Where-Object type -eq 'Microsoft.App/containerApps'
$ingress = $api.properties.configuration.ingress
$rule = $ingress.ipSecurityRestrictions
if (!$api.condition -or !$ingress.external -or $ingress.allowInsecure -ne $false -or
    $rule.Count -ne 1 -or $rule[0].action -ne 'Allow' -or $rule[0].ipAddressRange -notmatch '/32') {
    throw 'Expected conditional deployment, HTTPS and exactly one allowed IPv4 address.'
}
if ($api.properties.template.scale.maxReplicas -ne 1 -or
    $api.properties.template.volumes[0].storageType -ne 'AzureFile') {
    throw 'Expected one replica and a persistent file share.'
}
if ($arm.parameters.jwtKey.type -ne 'securestring' -or $stack.parameters.jwtKey.type -ne 'securestring' -or
    (@($arm.outputs, $stack.outputs) | ConvertTo-Json -Depth 20) -match 'jwtKey|listKeys') {
    throw 'Check secret handling in the template.'
}
$sql = $stack.resources | Where-Object type -eq 'Microsoft.Sql/servers'
$registry = $stack.resources | Where-Object type -eq 'Microsoft.ContainerRegistry/registries'
if ($registry.properties.adminUserEnabled -ne $false -or
    $registry.properties.roleAssignmentMode -ne 'LegacyRegistryPermissions') {
    throw 'Expected a registry compatible with the managed identity AcrPull role.'
}
if ($sql.properties.administrators.azureADOnlyAuthentication -ne $true) {
    throw 'Azure SQL must use Microsoft Entra authentication.'
}
Write-Host 'Bicep compiled. Parameter, ingress, identity, volume and secret checks passed.'

function Assert-InvalidInput($name, $value) {
    $old = [Environment]::GetEnvironmentVariable($name)
    try {
        [Environment]::SetEnvironmentVariable($name, $value)
        try { & "$infra/Check-Inputs.ps1" } catch { return }
        throw "Expected rejection of $name."
    }
    finally { [Environment]::SetEnvironmentVariable($name, $old) }
}

$sample = @{
    AZURE_ENV_NAME = 'local-check'
    SUPPORTFLOW_ADMIN_OBJECT_ID = [guid]::NewGuid().ToString()
    SUPPORTFLOW_ADMIN_LOGIN = 'presenter@example.com'
    SUPPORTFLOW_PRESENTER_IP = '203.0.113.12'
    SUPPORTFLOW_JWT_KEY = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    SUPPORTFLOW_IMAGE_DIGEST = 'foundation'
}
$previous = @{}
try {
    foreach ($key in $sample.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, $sample[$key])
    }
    & "$infra/Check-Inputs.ps1"
    $env:SUPPORTFLOW_IMAGE_DIGEST = 'sha256:' + ('a' * 64)
    & "$infra/Check-Inputs.ps1"
    foreach ($ip in @('0.0.0.0', '192.168.1.1', '0.0.0.0/0', '198.51.100.1/24', '::1', '127.0.0.1', 'invalid', '')) {
        Assert-InvalidInput SUPPORTFLOW_PRESENTER_IP $ip
    }
    Assert-InvalidInput SUPPORTFLOW_ADMIN_OBJECT_ID ([guid]::Empty.ToString())
    Assert-InvalidInput SUPPORTFLOW_JWT_KEY 'bad'
    Assert-InvalidInput SUPPORTFLOW_IMAGE_DIGEST 'latest'
    Assert-InvalidInput AZURE_ENV_NAME 'INVALID!'
    Write-Host 'Accepted both deployment phases and rejected all 12 invalid inputs.'
}
finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
}
