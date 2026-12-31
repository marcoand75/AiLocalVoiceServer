# Genera il pacchetto di rilascio del server in dist/.
# Uso: pwsh tools/release.ps1 [-Version 1.0.0] [-OutputDir dist]
#
# Pacchetto Windows generato (solo server, avvio da console):
#   AiLocalVoiceServer-<version>.zip   server (installazione headless/completa)
# Oltre all'alias stabile AiLocalVoiceServer-win-x64.zip, il pacchetto ha il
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
$zip = Join-Path $dist "AiLocalVoiceServer-$Version.zip"
$checksumFile = "$zip.sha256.txt"

foreach ($dir in @($publish, $stage)) {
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
  if (Test-Path (Join-Path $root 'THIRD-PARTY-NOTICES.txt')) {
    Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.txt') (Join-Path $PackageRoot 'THIRD-PARTY-NOTICES.txt') -Force
  }
  if (Test-Path (Join-Path $root 'CHANGELOG.md')) {
    Copy-Item (Join-Path $root 'CHANGELOG.md') (Join-Path $PackageRoot 'CHANGELOG.md') -Force
  }
  Set-Content -Path (Join-Path $PackageRoot 'VERSION') -Value $Version -Encoding UTF8

  # Desktop tray launcher (zero-flash Edge app window + NotifyIcon + graceful stop).
  foreach ($f in @('launch-ailocal.vbs', 'run-ailocal.bat')) {
    $src = Join-Path $root $f
    if (Test-Path $src) { Copy-Item $src (Join-Path $PackageRoot $f) -Force }
  }
  New-Item -ItemType Directory -Path (Join-Path $PackageRoot 'scripts'), (Join-Path $PackageRoot 'assets') -Force | Out-Null
  if (Test-Path (Join-Path $root 'scripts/launcher.ps1')) {
    Copy-Item (Join-Path $root 'scripts/launcher.ps1') (Join-Path $PackageRoot 'scripts/launcher.ps1') -Force
  }
  if (Test-Path (Join-Path $root 'assets/ailocal.ico')) {
    Copy-Item (Join-Path $root 'assets/ailocal.ico') (Join-Path $PackageRoot 'assets/ailocal.ico') -Force
  }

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
  Set-Content -Path (Join-Path $PackageRoot 'START.bat') -Value @"
@echo off
cd /d "%~dp0"
echo Avvio AiLocalVoiceServer $Version ...
echo Dashboard: http://127.0.0.1:17500/
AiLocalVoiceServer.exe
pause
"@ -Encoding ASCII
  Set-Content -Path (Join-Path $PackageRoot 'START.txt') -Value @"
AiLocalVoiceServer $Version (Windows x64)

1. Metti i modelli in .\models (oppure configurali / scaricali dal tab Setup della dashboard).
2. Metti la build CUDA di llama.cpp (llama-server.exe) in .\llamacpp.
3. Avvia START.bat (o AiLocalVoiceServer.exe).
4. Alla fine del caricamento compare un riquadro con i link:
   - Dashboard / controllo:  http://127.0.0.1:17500/
   - In LAN (se Server:Host = 0.0.0.0): http://<ip-lan>:17500/
"@ -Encoding UTF8
}

Write-Host "== publish server =="
dotnet publish AiLocalVoiceServer/AiLocalVoiceServer.csproj -c Release -o (Join-Path $publish 'server') --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (server) failed with exit code $LASTEXITCODE" }

Write-Host "== assemble package =="
Copy-Tree (Join-Path $publish 'server') $stage
Trim-Runtimes $stage
Add-CommonFiles $stage

Remove-Item $publish -Recurse -Force

Write-Host ""
Write-Host "== zip =="
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal

# Le cartelle di staging non servono dopo la compressione.
Remove-Item $stage -Recurse -Force

Write-Host ""
Write-Host "== checksum =="
# SHA-256 del pacchetto: file .sha256.txt (formato usato dai repository pubblici)
# e riepilogo SHA256SUMS.txt con tutti gli artefatti presenti in dist/.
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
Set-Content -Path $checksumFile -Value "$hash  $([System.IO.Path]::GetFileName($zip))" -Encoding ASCII

# Copia con nome stabile: /releases/latest/download/AiLocalVoiceServer-win-x64.zip
# punta sempre all'ultima versione, senza dover aggiornare i link a ogni release.
$alias = Join-Path $dist 'AiLocalVoiceServer-win-x64.zip'
Copy-Item $zip $alias -Force
$aliasHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $alias).Hash.ToLowerInvariant()
Set-Content -Path "$alias.sha256.txt" -Value "$aliasHash  $([System.IO.Path]::GetFileName($alias))" -Encoding ASCII

$sums = Get-ChildItem -LiteralPath $dist -File -ErrorAction SilentlyContinue |
  Where-Object { $_.Extension -eq '.zip' } |
  Sort-Object Name |
  ForEach-Object { "$((Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash.ToLowerInvariant())  $($_.Name)" }
if ($sums) {
  Set-Content -Path (Join-Path $dist 'SHA256SUMS.txt') -Value $sums -Encoding ASCII
}

Write-Host ""
Write-Host "== done =="
Write-Host "package: $zip"
Write-Host "size: $([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB"
Write-Host "sha256: $hash"
Write-Host "checksum file: $checksumFile"
Write-Host "stable alias: $alias"
