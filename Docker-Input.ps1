#Requires -Version 7.2
function Invoke-SupportFlowContainer {
    param([Parameter(Mandatory)][scriptblock]$Run)
    $root = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    $name = 'supportflow-input-' + [Guid]::NewGuid().ToString('N')
    $inputPath = Join-Path $root $name
    $previousInput = $env:SUPPORTFLOW_DOCKER_INPUT
    try {
        Copy-SupportFlowSources -InputPath $inputPath
        $env:SUPPORTFLOW_DOCKER_INPUT = $inputPath
        & $Run
    }
    finally {
        $env:SUPPORTFLOW_DOCKER_INPUT = $previousInput
        if (Test-Path -LiteralPath $inputPath) {
            $resolved = (Resolve-Path -LiteralPath $inputPath).Path
            if ($resolved -eq (Join-Path $root $name) -and $name -match '^supportflow-input-[0-9a-f]{32}$') {
                Remove-Item -LiteralPath $resolved -Recurse -Force
            }
        }
    }
}

function Copy-SupportFlowSources {
    param([Parameter(Mandatory)][string]$InputPath)
    $source = Join-Path $inputPath 'source'
    $packages = Join-Path $inputPath 'packages'
    New-Item -ItemType Directory -Path $source, $packages | Out-Null
    $files = git ls-files --cached --others --exclude-standard -- '*.cs' '*.csproj' 'Directory.Build.props' 'global.json' 'SupportFlow.slnx' 'src/SupportFlow.Api/appsettings.json'
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao listar os arquivos do projeto.' }

    # Stage only project sources and the pinned package archives, never .env, uploads or Windows binaries.
    foreach ($file in $files) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        $destination = Join-Path $source $file
        [IO.Directory]::CreateDirectory((Split-Path -Parent $destination)) | Out-Null
        Copy-Item -LiteralPath $file -Destination $destination
        if ($file -notlike '*.csproj') { continue }
        $assetsFile = Join-Path (Split-Path -Parent $file) 'obj/project.assets.json'
        if (-not (Test-Path -LiteralPath $assetsFile)) { throw 'Execute dotnet restore antes do primeiro teste.' }
        $assets = Get-Content -LiteralPath $assetsFile -Raw | ConvertFrom-Json -AsHashtable
        foreach ($library in $assets.libraries.Values) {
            if ($library.type -ne 'package') { continue }
            $archive = $library.path.Replace('/', '.') + '.nupkg'
            $outFile = Join-Path $packages $archive
            if (Test-Path -LiteralPath $outFile) { continue }
            foreach ($folder in $assets.packageFolders.Keys) {
                $candidate = Join-Path $folder $library.path $archive
                if (Test-Path -LiteralPath $candidate) {
                    Copy-Item -LiteralPath $candidate -Destination $outFile
                    break
                }
            }
            if (-not (Test-Path -LiteralPath $outFile)) { throw "Pacote ausente no cache local. Execute dotnet restore para obter $archive." }
        }
    }
}
