# Genera il pacchetto di rilascio in dist/.
# Uso: pwsh tools/release.ps1 [-Version 1.0.0]
param(
  [string]$Version = ""
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not $Version) {
  $Version = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -Raw).Trim()
}

$dist = Join-Path $root 'dist'
$stage = Join-Path $dist "AiLocalVoiceServer-$Version"
$zip = Join-Path $dist "AiLocalVoiceServer-$Version.zip"

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

Write-Host "== publish server =="
dotnet publish AiLocalVoiceServer/AiLocalVoiceServer.csproj -c Release -o (Join-Path $stage 'server') --nologo

Write-Host "== publish launcher =="
dotnet publish AiLocalVoiceServer.Launcher/AiLocalVoiceServer.Launcher.csproj -c Release -o (Join-Path $stage 'launcher') --nologo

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
Set-Content -Path (Join-Path $stage 'VERSION') -Value $Version -Encoding UTF8

# Cartelle vuote per modelli e llama.cpp.
New-Item -ItemType Directory -Path (Join-Path $stage 'models') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage 'llamacpp') -Force | Out-Null
Set-Content -Path (Join-Path $stage 'models/README.txt') -Value "Put GGUF/ONNX models here. See README.md." -Encoding UTF8
Set-Content -Path (Join-Path $stage 'llamacpp/README.txt') -Value "Put llama-server.exe (llama.cpp build) here." -Encoding UTF8

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal

Write-Host ""
Write-Host "== done =="
Write-Host "zip: $zip"
Write-Host "size: $([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB"