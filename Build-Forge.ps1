param([string]$SptRoot)
$ErrorActionPreference = 'Stop'
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'Install the .NET 10 SDK (not just the runtime) from https://dotnet.microsoft.com/download/dotnet/10.0 and reopen this script.'
    }
    if (-not ((& dotnet --list-sdks) -match '^10\.')) { throw 'The .NET 10 SDK is required.' }
    if (-not $SptRoot) { $SptRoot = Read-Host 'Full path to SPT 4.1.6 (folder containing EscapeFromTarkov.exe)' }
    $SptRoot = (Resolve-Path -LiteralPath $SptRoot.Trim('"')).Path
    $required = @('EscapeFromTarkov.exe', 'BepInEx\core\BepInEx.dll', 'BepInEx\core\0Harmony.dll', 'EscapeFromTarkov_Data\Managed\UnityEngine.CoreModule.dll', 'SPT_Runtime\user\mods')
    foreach ($rel in $required) { if (-not (Test-Path -LiteralPath (Join-Path $SptRoot $rel))) { throw "Not the expected SPT 4.1 folder: missing $rel" } }
    if (Get-Process -Name 'EscapeFromTarkov','SPT.Server','SPTushonka.Server' -ErrorAction SilentlyContinue) { throw 'Close SPT game and server before building.' }
    $confirmation = Read-Host 'Confirm your SPT version is 4.1.6 (type YES)'
    if ($confirmation -ne 'YES') { throw 'Installation cancelled: this source targets SPT 4.1.6.' }
    $client = Join-Path $PSScriptRoot 'Client\MakeItFoundInRaid.Client.csproj'
    $server = Join-Path $PSScriptRoot 'Server\MakeItFoundInRaid.Server.csproj'
    $clientOut = Join-Path $PSScriptRoot 'build\client'
    $serverOut = Join-Path $PSScriptRoot 'build\server'
    & dotnet build $client -c Release -o $clientOut "-p:SptRoot=$SptRoot"
    if ($LASTEXITCODE -ne 0) { throw 'Client build failed.' }
    & dotnet build $server -c Release -o $serverOut
    if ($LASTEXITCODE -ne 0) { throw 'Server build failed.' }
    $stage = Join-Path $PSScriptRoot ('forge-stage-' + [Guid]::NewGuid().ToString('N'))
    $clientDest = Join-Path $stage 'BepInEx\plugins\MakeItFoundInRaid'
    $serverDest = Join-Path $stage 'SPT_Runtime\user\mods\MakeItFoundInRaid'
    New-Item -ItemType Directory -Force -Path $clientDest,$serverDest | Out-Null
    Copy-Item -LiteralPath (Join-Path $clientOut 'MakeItFoundInRaid.Client.dll') -Destination $clientDest
    Copy-Item -LiteralPath (Join-Path $serverOut 'MakeItFoundInRaid.Server.dll') -Destination $serverDest
    $zip = Join-Path $PSScriptRoot 'MakeItFoundInRaid-4.1.6-FORGE.zip'
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
    Remove-Item -LiteralPath $stage -Recurse -Force
    Write-Host "Upload this ZIP to Forge: $zip" -ForegroundColor Green
    exit 0
} catch { Write-Host $_ -ForegroundColor Red; exit 1 }
