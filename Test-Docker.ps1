#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Docker-Input.ps1')
Push-Location -LiteralPath $PSScriptRoot
$project = 'supportflow-test-' + [Guid]::NewGuid().ToString('N')
$previousPassword = $env:SUPPORTFLOW_TEST_SQL_PASSWORD
$compose = @('compose', '--project-name', $project, '--file', 'compose.test.yaml')
try {
    Invoke-SupportFlowContainer {
        $env:SUPPORTFLOW_TEST_SQL_PASSWORD = 'Sf9!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
        try {
            docker @compose up --abort-on-container-exit --exit-code-from tests --attach tests
            if ($LASTEXITCODE -ne 0) { throw 'Falha na execução dos testes em Docker.' }
        }
        finally {
            docker @compose down --volumes
            if ($LASTEXITCODE -ne 0) { Write-Warning "Confira a limpeza do projeto temporário $project." }
        }
    }
}
finally {
    $env:SUPPORTFLOW_TEST_SQL_PASSWORD = $previousPassword
    Pop-Location
}
