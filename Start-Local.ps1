param([switch]$DatabaseOnly, [switch]$NoBuild)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function New-SupportFlowSecret {
    $bytes = New-Object byte[] 32
    $generator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $generator.GetBytes($bytes)
        return [Convert]::ToBase64String($bytes)
    } finally {
        $generator.Dispose()
    }
}

if (-not (Test-Path -LiteralPath '.env')) {
    @(
        "MSSQL_SA_PASSWORD=Sf9!$(New-SupportFlowSecret)"
        "Jwt__Key=$(New-SupportFlowSecret)"
        "Seed__Password=Demo9!$(New-SupportFlowSecret)"
    ) | Set-Content -LiteralPath '.env' -Encoding ascii
}

docker compose up -d --wait sql
if ($LASTEXITCODE -ne 0) { throw 'Falha ao iniciar o SQL Server.' }
if ($DatabaseOnly) { return }

$settings = @{}
foreach ($line in Get-Content -LiteralPath '.env') {
    $key, $value = $line -split '=', 2
    $settings[$key] = $value
}
$env:ConnectionStrings__SupportFlow = "Server=localhost,14339;Database=SupportFlow;User Id=sa;Password=$($settings.MSSQL_SA_PASSWORD);Encrypt=True;TrustServerCertificate=True"
$env:Jwt__Key = $settings.Jwt__Key
$env:Seed__Password = $settings.Seed__Password
try {
    $runOptions = @('run', '--project', 'src/SupportFlow.Api', '--launch-profile', 'SupportFlow')
    if ($NoBuild) { $runOptions += '--no-build' }
    dotnet @runOptions
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao iniciar a API.' }
} finally {
    $env:ConnectionStrings__SupportFlow = $null
    $env:Jwt__Key = $null
    $env:Seed__Password = $null
}
