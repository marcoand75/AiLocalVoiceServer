# Genera il pacchetto di rilascio in dist/.
# Uso: pwsh tools/release.ps1 [-Version 1.0.0] [-OutputDir dist]
#
# Il pacchetto contiene: server + launcher (runtime Windows CPU), documentazione,
# le note di rilascio e i checksum SHA-256.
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
$stage = Join-Path $dist "AiLocalVoiceServer-$Version"
$zip = Join-Path $dist "AiLocalVoiceServer-$Version.zip"
$checksumFile = "$zip.sha256.txt"

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

Write-Host "== publish server =="
dotnet publish AiLocalVoiceServer/AiLocalVoiceServer.csproj -c Release -o (Join-Path $stage 'server') --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (server) failed with exit code $LASTEXITCODE" }

Write-Host "== publish launcher =="
dotnet publish AiLocalVoiceServer.Launcher/AiLocalVoiceServer.Launcher.csproj -c Release -o (Join-Path $stage 'launcher') --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (launcher) failed with exit code $LASTEXITCODE" }

Write-Host "== assemble =="
# Raccogli in un'unica cartella: server + launcher affiancati.
Get-ChildItem (Join-Path $stage 'server') -Recurse -File | ForEach-Object {
  $target = Join-Path $stage $_.FullName.Substring((Join-Path $stage 'server').Length + 1)
  $dir = Split-Path -Parent $target
  if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
  Copy-Item $_.FullName -Destination $target -Force
}
Get-ChildItem (Join-Path $stage 'launcher') -Recurse -File | ForEach-Object {
  $target = Join-Path $stage $_.FullName.Substring((Join-Path $stage 'launcher').Length + 1)
  $dir = Split-Path -Parent $target
  if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
  Copy-Item $_.FullName -Destination $target -Force
}
Remove-Item (Join-Path $stage 'server') -Recurse -Force
Remove-Item (Join-Path $stage 'launcher') -Recurse -Force

# Tieni solo il runtime Windows CPU: gli altri runtime e i binari CUDA pesano
# gigabyte e non vanno nel pacchetto (si aggiungono a mano se serve la GPU).
Get-ChildItem (Join-Path $stage 'runtimes') -Directory -ErrorAction SilentlyContinue | ForEach-Object {
  if ($_.Name -ne 'win-x64') { Remove-Item $_.FullName -Recurse -Force }
}
Remove-Item (Join-Path $stage 'runtimes/win-x64/native/cuda12') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $stage 'runtimes/win-x64/native/onnxruntime_providers_cuda.dll') -Force -ErrorAction SilentlyContinue

# Documentazione e versioni.
Copy-Item (Join-Path $root 'README.md') (Join-Path $stage 'README.md') -Force
Copy-Item (Join-Path $root 'README.en.md') (Join-Path $stage 'README.en.md') -Force
Copy-Item (Join-Path $root 'API.md') (Join-Path $stage 'API.md') -Force
Copy-Item (Join-Path $root 'API.en.md') (Join-Path $stage 'API.en.md') -Force
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'LICENSE') -Force
Copy-Item (Join-Path $root 'SECURITY.md') (Join-Path $stage 'SECURITY.md') -Force
Set-Content -Path (Join-Path $stage 'VERSION') -Value $Version -Encoding UTF8

# Note di rilascio (obbligatorie: il rilascio non è pubblicabile senza).
$notes = Join-Path $root "docs/RELEASE_NOTES/$Version.md"
if (Test-Path $notes) {
  Copy-Item $notes (Join-Path $stage 'RELEASE_NOTES.md') -Force
} else {
  Write-Warning "Note di rilascio non trovate: docs/RELEASE_NOTES/$Version.md"
  Set-Content -Path (Join-Path $stage 'RELEASE_NOTES.md') -Value "# $Version" -Encoding UTF8
}

# Cartelle vuote per modelli e llama.cpp.
New-Item -ItemType Directory -Path (Join-Path $stage 'models') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage 'llamacpp') -Force | Out-Null
Set-Content -Path (Join-Path $stage 'models/README.txt') -Value "Put GGUF/ONNX models here. See README.md." -Encoding UTF8
Set-Content -Path (Join-Path $stage 'llamacpp/README.txt') -Value "Put llama-server.exe (llama.cpp build) here." -Encoding UTF8

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal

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
Write-Host "zip: $zip"
Write-Host "size: $([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB"
Write-Host "sha256: $hash"
Write-Host "checksum file: $checksumFile"
Write-Host "stable alias: $alias"
