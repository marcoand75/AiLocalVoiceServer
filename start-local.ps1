<#
.SYNOPSIS
    Avvio rapido locale di AiLocalVoiceServer (Windows / PowerShell).
.PARAMETER ModelsPath
    Percorso opzionale della cartella modelli (es. D:\AiModels o .\models).
.PARAMETER Lan
    Espone il server sulla LAN (Server:Host = 0.0.0.0). Default: solo localhost (127.0.0.1).
.PARAMETER Port
    Porta HTTP (default: 17500).
.PARAMETER OpenBrowser
    Apre automaticamente la dashboard nel browser predefinito.
.PARAMETER BuildOnly
    Compila in Release senza avviare il server.
#>
param(
    [string]$ModelsPath = "",
    [switch]$Lan,
    [int]$Port = 17500,
    [switch]$OpenBrowser,
    [switch]$BuildOnly
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location $root

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host "[ERRORE] .NET SDK non trovato. Installa .NET 10 SDK." -ForegroundColor Red
    exit 1
}

if (-not $ModelsPath) {
    if ($env:AILOCALVOICESERVER_MODELS_PATH) {
        $ModelsPath = $env:AILOCALVOICESERVER_MODELS_PATH
    } elseif (Test-Path (Join-Path $root "models")) {
        $ModelsPath = Join-Path $root "models"
    }
}

Write-Host "== AiLocalVoiceServer ==" -ForegroundColor Cyan
if ($ModelsPath) { Write-Host "Modelli: $ModelsPath" -ForegroundColor Green }
else { Write-Host "Modelli: (usa valore in settings.json / tab Setup)" -ForegroundColor Yellow }

dotnet build AiLocalVoiceServer\AiLocalVoiceServer.csproj -c Release --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($BuildOnly) {
    Write-Host "Compilazione completata." -ForegroundColor Green
    exit 0
}

$bindHost = if ($Lan) { "0.0.0.0" } else { "127.0.0.1" }
$argsList = @(
    "run", "--no-build",
    "--project", "AiLocalVoiceServer\AiLocalVoiceServer.csproj",
    "-c", "Release",
    "--",
    "--Server:Host=$bindHost",
    "--Server:Port=$Port"
)
if ($ModelsPath) { $argsList += "--Models:BasePath=$ModelsPath" }

$url = "http://127.0.0.1:$Port/"
Write-Host "Dashboard: $url" -ForegroundColor Cyan
if ($Lan) { Write-Host "Accesso LAN attivo (0.0.0.0:$Port)" -ForegroundColor Yellow }
if ($OpenBrowser) {
    Start-Job -ScriptBlock { param($u) Start-Sleep -Seconds 3; Start-Process $u } -ArgumentList $url | Out-Null
}

& dotnet @argsList
