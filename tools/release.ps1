# Genera i pacchetti di rilascio in dist/.
# Uso: pwsh tools/release.ps1 [-Version 1.0.0] [-OutputDir dist]
#
# I pacchetti Windows generati sono tre:
#   AiLocalVoiceServer-<version>.zip         server + launcher (installazione completa)
#   AiLocalVoiceServer-<version>-server.zip   solo server (installazione headless)
#   AiLocalVoiceServer-<version>-launcher.zip solo launcher (da mettere accanto al server)
# Oltre all'alias stabile AiLocalVoiceServer-win-x64.zip, ogni pacchetto ha il
# checksum SHA-256 e il riepilogo SHA256SUMS.txt.
#
# L'APK Android non e' prodotto qui: viene compilato dal workflow release.yml
# (job "android") e pubblicato come asset della release.
param(
  [string]$Version = "",
  [string]$OutputDir = "dist"
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not $Version) {
  $Version = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -Raw).Trim()
}
$Version = $Version.Trim().TrimStart('v')

$dist = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $root $OutputDir }
$publish = Join-Path $dist "_publish"

$stage = Join-Path $dist "AiLocalVoiceServer-$Version"
$serverStage = Join-Path $dist "AiLocalVoiceServer-$Version-server"
$launcherStage = Join-Path $dist "AiLocalVoiceServer-$Version-launcher"

$zip = Join-Path $dist "AiLocalVoiceServer-$Version.zip"
$serverZip = Join-Path $dist "AiLocalVoiceServer-$Version-server.zip"
$launcherZip = Join-Path $dist "AiLocalVoiceServer-$Version-launcher.zip"
$checksumFile = "$zip.sha256.txt"

foreach ($dir in @($publish, $stage, $serverStage, $launcherStage)) {
  if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
  New-Item -ItemType Directory -Path $dir -Force | Out-Null
}

# Copia un albero di file dentro un'altra cartella, mantenendo la struttura.
function Copy-Tree {
  param([string]$Source, [string]$Destination)
  Get-ChildItem -LiteralPath $Source -Recurse -File | ForEach-Object {
    $relative = $_.FullName.Substring($Source.Length).TrimStart('\', '/')
    $target = Join-Path $Destination $relative
    $dir = Split-Path -Parent $target
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    Copy-Item $_.FullName -Destination $target -Force
  }
}

# Tiene solo il runtime Windows CPU: gli altri runtime e i binari CUDA pesano
# gigabyte e non vanno nel pacchetto (si aggiungono a mano se serve la GPU).
function Trim-Runtimes {
  param([string]$PackageRoot)
  Get-ChildItem (Join-Path $PackageRoot 'runtimes') -Directory -ErrorAction SilentlyContinue | ForEach-Object {
    if ($_.Name -ne 'win-x64') { Remove-Item $_.FullName -Recurse -Force }
  }
  Remove-Item (Join-Path $PackageRoot 'runtimes/win-x64/native/cuda12') -Recurse -Force -ErrorAction SilentlyContinue
  Remove-Item (Join-Path $PackageRoot 'runtimes/win-x64/native/onnxruntime_providers_cuda.dll') -Force -ErrorAction SilentlyContinue
}

# Documentazione, versione e cartelle vuote per i modelli.
function Add-CommonFiles {
  param([string]$PackageRoot)
  Copy-Item (Join-Path $root 'README.md') (Join-Path $PackageRoot 'README.md') -Force
  Copy-Item (Join-Path $root 'README.en.md') (Join-Path $PackageRoot 'README.en.md') -Force
  Copy-Item (Join-Path $root 'API.md') (Join-Path $PackageRoot 'API.md') -Force
  Copy-Item (Join-Path $root 'API.en.md') (Join-Path $PackageRoot 'API.en.md') -Force
  Copy-Item (Join-Path $root 'LICENSE') (Join-Path $PackageRoot 'LICENSE') -Force
  Copy-Item (Join-Path $root 'SECURITY.md') (Join-Path $PackageRoot 'SECURITY.md') -Force
  Set-Content -Path (Join-Path $PackageRoot 'VERSION') -Value $Version -Encoding UTF8

  # Note di rilascio (obbligatorie: il rilascio non e' pubblicabile senza).
  $notes = Join-Path $root "docs/RELEASE_NOTES/$Version.md"
  if (Test-Path $notes) {
    Copy-Item $notes (Join-Path $PackageRoot 'RELEASE_NOTES.md') -Force
  } else {
    Write-Warning "Note di rilascio non trovate: docs/RELEASE_NOTES/$Version.md"
    Set-Content -Path (Join-Path $PackageRoot 'RELEASE_NOTES.md') -Value "# $Version" -Encoding UTF8
  }

  New-Item -ItemType Directory -Path (Join-Path $PackageRoot 'models') -Force | Out-Null
  New-Item -ItemType Directory -Path (Join-Path $PackageRoot 'llamacpp') -Force | Out-Null
  Set-Content -Path (Join-Path $PackageRoot 'models/README.txt') -Value "Put GGUF/ONNX models here. See README.md." -Encoding UTF8
  Set-Content -Path (Join-Path $PackageRoot 'llamacpp/README.txt') -Value "Put llama-server.exe (llama.cpp build) here." -Encoding UTF8
}

Write-Host "== publish server =="
dotnet publish AiLocalVoiceServer/AiLocalVoiceServer.csproj -c Release -o (Join-Path $publish 'server') --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (server) failed with exit code $LASTEXITCODE" }

Write-Host "== publish launcher =="
dotnet publish AiLocalVoiceServer.Launcher/AiLocalVoiceServer.Launcher.csproj -c Release -o (Join-Path $publish 'launcher') --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (launcher) failed with exit code $LASTEXITCODE" }

Write-Host "== assemble full package (server + launcher) =="
# Server e launcher affiancati: il launcher avvia il server che trova nella
# stessa cartella.
Copy-Tree (Join-Path $publish 'server') $stage
Copy-Tree (Join-Path $publish 'launcher') $stage
Trim-Runtimes $stage
Add-CommonFiles $stage

Write-Host "== assemble server-only package =="
Copy-Tree (Join-Path $publish 'server') $serverStage
Trim-Runtimes $serverStage
Add-CommonFiles $serverStage

Write-Host "== assemble launcher-only package =="
Copy-Tree (Join-Path $publish 'launcher') $launcherStage
Add-CommonFiles $launcherStage
@"
AiLocalVoiceServer Launcher $Version

This package contains the launcher only (Windows x64).

The launcher starts the server executable, so it needs AiLocalVoiceServer.exe in
the same folder. Use one of these options:

  1. Download the full package (AiLocalVoiceServer-$Version.zip) instead.
  2. Download the server package (AiLocalVoiceServer-$Version-server.zip) and
     extract both archives in the same folder.

Questo pacchetto contiene solo il launcher (Windows x64).

Il launcher avvia l'eseguibile del server: deve trovarsi AiLocalVoiceServer.exe
nella stessa cartella. Alternative:

  1. Scarica il pacchetto completo (AiLocalVoiceServer-$Version.zip).
  2. Scarica il pacchetto del server (AiLocalVoiceServer-$Version-server.zip) ed
     estrai entrambi gli archivi nella stessa cartella.
"@ | Set-Content -Path (Join-Path $launcherStage 'README.txt') -Encoding UTF8

Remove-Item $publish -Recurse -Force

Write-Host ""
Write-Host "== zip =="
foreach ($item in @(@($stage, $zip), @($serverStage, $serverZip), @($launcherStage, $launcherZip))) {
  if (Test-Path $item[1]) { Remove-Item $item[1] -Force }
  Compress-Archive -Path $item[0] -DestinationPath $item[1] -CompressionLevel Optimal
}

# Le cartelle di staging non servono dopo la compressione.
Remove-Item $serverStage -Recurse -Force
Remove-Item $launcherStage -Recurse -Force

Write-Host ""
Write-Host "== checksum =="
# SHA-256 di ogni pacchetto: file .sha256.txt (formato usato dai repository pubblici)
# e riepilogo SHA256SUMS.txt con tutti gli artefatti presenti in dist/.
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
Set-Content -Path $checksumFile -Value "$hash  $([System.IO.Path]::GetFileName($zip))" -Encoding ASCII

# Copia con nome stabile: /releases/latest/download/AiLocalVoiceServer-win-x64.zip
# punta sempre all'ultima versione, senza dover aggiornare i link a ogni release.
$alias = Join-Path $dist 'AiLocalVoiceServer-win-x64.zip'
Copy-Item $zip $alias -Force
$aliasHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $alias).Hash.ToLowerInvariant()
Set-Content -Path "$alias.sha256.txt" -Value "$aliasHash  $([System.IO.Path]::GetFileName($alias))" -Encoding ASCII

foreach ($item in @($serverZip, $launcherZip)) {
  $h = (Get-FileHash -Algorithm SHA256 -LiteralPath $item).Hash.ToLowerInvariant()
  Set-Content -Path "$item.sha256.txt" -Value "$h  $([System.IO.Path]::GetFileName($item))" -Encoding ASCII
}

$sums = Get-ChildItem -LiteralPath $dist -File -ErrorAction SilentlyContinue |
  Where-Object { $_.Extension -eq '.zip' } |
  Sort-Object Name |
  ForEach-Object { "$((Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash.ToLowerInvariant())  $($_.Name)" }
if ($sums) {
  Set-Content -Path (Join-Path $dist 'SHA256SUMS.txt') -Value $sums -Encoding ASCII
}

Write-Host ""
Write-Host "== done =="
Write-Host "full package: $zip"
Write-Host "server only:  $serverZip"
Write-Host "launcher only: $launcherZip"
Write-Host "size: $([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB"
Write-Host "sha256: $hash"
Write-Host "checksum file: $checksumFile"
Write-Host "stable alias: $alias"
