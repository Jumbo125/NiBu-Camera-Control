<#
    Erstellt die Release-ZIPs (inkl. SHA256) fuer:
      - DNP CLI               -> DEV\Releases\<version>\DNP_<version>.zip
      - Camera-Control Bundle -> DEV\Releases\<version>\CameraControl_<version>.zip
        (ApiServer, Worker, Browser, Launcher, CameraBridgeCli, Extern_PC)

    Es wird NICHT compiliert. Es werden nur bereits vorhandene Release-Ordner
    gezippt. Fehlt ein Release-Ordner, bricht das Script mit einer klaren
    Fehlermeldung ab ("bitte zuerst compilen").
#>

[CmdletBinding()]
param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'

$Root = $PSScriptRoot

if (-not $Version) {
    $Version = Read-Host "Versionsnummer (z.B. 1.4.0)"
}
$Version = $Version.Trim()
if (-not $Version) {
    throw "Keine Versionsnummer angegeben."
}

$OutDir = Join-Path $Root "Releases\$Version"
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

function Assert-ReleaseDir {
    param(
        [string]$Path,
        [string]$ProjectName
    )
    if (-not (Test-Path $Path)) {
        throw "Kein Release vom Projekt '$ProjectName' gefunden ($Path). Bitte zuerst compilen."
    }
}

function New-ZipFromFolders {
    param(
        [string]$ZipPath,
        [hashtable[]]$Entries   # je Entry: @{ Source = '...'; Dest = '...' }  Dest = Unterordner im ZIP
    )

    if (Test-Path $ZipPath) {
        Remove-Item $ZipPath -Force
    }

    $stageDir = Join-Path ([System.IO.Path]::GetTempPath()) ("release_stage_" + [System.Guid]::NewGuid())
    New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

    try {
        foreach ($entry in $Entries) {
            $destPath = Join-Path $stageDir $entry.Dest
            New-Item -ItemType Directory -Path $destPath -Force | Out-Null
            Copy-Item -Path (Join-Path $entry.Source '*') -Destination $destPath -Recurse -Force
        }

        Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $ZipPath -CompressionLevel Optimal
    }
    finally {
        Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function New-Sha256File {
    param([string]$FilePath)

    $hash = Get-FileHash -Path $FilePath -Algorithm SHA256
    $shaLine = "$($hash.Hash.ToLower())  $([System.IO.Path]::GetFileName($FilePath))"
    $shaPath = "$FilePath.sha256"
    Set-Content -Path $shaPath -Value $shaLine -Encoding ASCII
    Write-Host "  SHA256 -> $shaPath"
}

Write-Host "=== Release-Build $Version ===" -ForegroundColor Cyan
Write-Host "Output: $OutDir`n"

# ---------------------------------------------------------------------------
# 1) DNP CLI
# ---------------------------------------------------------------------------
Write-Host "--- DNP CLI ---" -ForegroundColor Yellow

$dnpWinX64 = Join-Path $Root "DNP2\C#\bin\Release\net8.0\win-x64\publish"
$dnpWinX86 = Join-Path $Root "DNP2\C#\bin\Release\net8.0\win-x86\publish"
$dnpPy     = Join-Path $Root "DNP2\PY"

Assert-ReleaseDir -Path $dnpWinX64 -ProjectName "DNP2 (win-x64)"
Assert-ReleaseDir -Path $dnpWinX86 -ProjectName "DNP2 (win-x86)"
Assert-ReleaseDir -Path $dnpPy     -ProjectName "DNP2 (PY)"

$dnpZip = Join-Path $OutDir "DNP_$Version.zip"

New-ZipFromFolders -ZipPath $dnpZip -Entries @(
    @{ Source = $dnpWinX64; Dest = 'win-x64' }
    @{ Source = $dnpWinX86; Dest = 'win-x86' }
    @{ Source = $dnpPy;     Dest = 'PY' }
)
Write-Host "  ZIP    -> $dnpZip"
New-Sha256File -FilePath $dnpZip

# ---------------------------------------------------------------------------
# 2) Camera-Control Bundle (ApiServer, Worker, Browser, Launcher, CameraBridgeCli, Extern_PC)
# ---------------------------------------------------------------------------
Write-Host "`n--- Camera-Control ---" -ForegroundColor Yellow

$apiServerDir = Join-Path $Root "APIServer\Photobox.Bridge.ApiServer\bin\Release\net8.0-windows\win-x64\publish"
$workerDir    = Join-Path $Root "Worker\Photobox.CameraBridge\bin\Release\net48\win-x86\publish"
$browserDir   = Join-Path $Root "Browser\bin\Release\net8.0-windows\win-x64\publish"
$launcherDir  = Join-Path $Root "Launcher\src\NiBuLauncher\bin\Release\net8.0-windows\win-x64\publish"
$cliDir       = Join-Path $Root "CameraBridgeCli\bin\Release\net8.0\win-x64\publish"
$externPcDir  = Join-Path $Root "Extern_PC (Pi-Pico)"

Assert-ReleaseDir -Path $apiServerDir -ProjectName "ApiServer"
Assert-ReleaseDir -Path $workerDir    -ProjectName "Worker"
Assert-ReleaseDir -Path $browserDir   -ProjectName "Browser"
Assert-ReleaseDir -Path $launcherDir  -ProjectName "Launcher"
Assert-ReleaseDir -Path $cliDir       -ProjectName "CameraBridgeCli"
Assert-ReleaseDir -Path $externPcDir  -ProjectName "Extern_PC (Pi-Pico)"

$cameraZip = Join-Path $OutDir "CameraControl_$Version.zip"

New-ZipFromFolders -ZipPath $cameraZip -Entries @(
    @{ Source = $apiServerDir; Dest = 'ApiServer' }
    @{ Source = $workerDir;    Dest = 'Worker' }
    @{ Source = $browserDir;   Dest = 'Browser' }
    @{ Source = $launcherDir;  Dest = 'Launcher' }
    @{ Source = $cliDir;       Dest = 'CameraBridgeCli' }
    @{ Source = $externPcDir;  Dest = 'Extern_PC (Pi-Pico)' }
)
Write-Host "  ZIP    -> $cameraZip"
New-Sha256File -FilePath $cameraZip

Write-Host "`n=== Fertig ===" -ForegroundColor Green
Write-Host "Alle Dateien liegen in: $OutDir"
