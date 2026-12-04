$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$publishRoot = Join-Path $repoRoot 'publish'

$targets = @(
    @{
        Name = 'Client'
        Project = Join-Path $repoRoot 'src\HizliBaglan.Client\HizliBaglan.Client.csproj'
        OutDir = Join-Path $publishRoot 'client'
        ExeName = 'AtoRemoteSupport.exe'
    },
    @{
        Name = 'Technician'
        Project = Join-Path $repoRoot 'src\HizliBaglan.Technician\HizliBaglan.Technician.csproj'
        OutDir = Join-Path $publishRoot 'technician'
        ExeName = 'AtoRemoteSupport.Panel.exe'
    },
    @{
        Name = 'Relay'
        Project = Join-Path $repoRoot 'src\HizliBaglan.Relay\HizliBaglan.Relay.csproj'
        OutDir = Join-Path $publishRoot 'relay'
        ExeName = 'AtoRemoteSupport.Relay.exe'
    }
)

$commonProps = @(
    '-c', 'Release',
    '-r', 'win-x64',
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=none',
    '-p:DebugSymbols=false'
)

foreach ($target in $targets) {
    Write-Host "Publishing $($target.Name) -> $($target.OutDir) ..."
    & dotnet publish $target.Project @commonProps -o $target.OutDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for $($target.Name) with exit code $LASTEXITCODE."
    }
}

$clientExe = Join-Path $publishRoot 'client\AtoRemoteSupport.exe'
$templateDir = Join-Path $publishRoot 'technician\template'
$templateExe = Join-Path $templateDir 'AtoRemoteSupport.exe'

if (-not (Test-Path $clientExe)) {
    throw "Expected published client executable not found: $clientExe"
}

New-Item -ItemType Directory -Force -Path $templateDir | Out-Null
Copy-Item -Path $clientExe -Destination $templateExe -Force

Write-Host ""
Write-Host "Published .exe sizes:"
$exePaths = @(
    (Join-Path $publishRoot 'client\AtoRemoteSupport.exe'),
    (Join-Path $publishRoot 'technician\AtoRemoteSupport.Panel.exe'),
    $templateExe,
    (Join-Path $publishRoot 'relay\AtoRemoteSupport.Relay.exe')
)

foreach ($exePath in $exePaths) {
    if (Test-Path $exePath) {
        $item = Get-Item $exePath
        $mb = [math]::Round($item.Length / 1MB, 2)
        Write-Host ("  {0} : {1:N2} MB ({2:N0} bytes)" -f $exePath, $mb, $item.Length)
    }
    else {
        Write-Warning "Missing expected executable: $exePath"
    }
}
