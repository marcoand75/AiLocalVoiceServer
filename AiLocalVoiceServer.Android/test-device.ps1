<#
.SYNOPSIS
    Test end-to-end su un dispositivo Android: installa l'APK, copia i modelli,
    avvia l'app e verifica backend, fallback e API HTTP.

.DESCRIPTION
    Script di collaudo riutilizzabile:

      1. adb install -r dell'APK
      2. copia (opzionale) del modello e del mmproj nella cartella privata
         dell'app (/sdcard/Android/data/<pkg>/files/models), che non richiede
         permessi di storage
      3. avvio dell'app con logcat pulito
      4. raccolta del log del motore (ailocal_llama, llama, LlamaEngine)
      5. interrogazione di /health e /v1/chat/completions dal dispositivo

.PARAMETER Serial
    Seriale adb del dispositivo (default: il primo collegato).

.PARAMETER Apk
    APK da installare (default: app/build/outputs/apk/debug/app-debug.apk).

.PARAMETER ModelPath
    File .gguf del modello da copiare sul dispositivo.

.PARAMETER MmprojPath
    File .gguf del proiettore da copiare sul dispositivo.

.PARAMETER SkipInstall
    Non reinstalla l'APK.

.PARAMETER Seconds
    Quanto tempo attendere il caricamento del modello (default 120).
#>
[CmdletBinding()]
param(
    [string]$Serial = "",
    [string]$Apk = "app\build\outputs\apk\debug\app-debug.apk",
    [string]$ModelPath = "",
    [string]$MmprojPath = "",
    [switch]$SkipInstall,
    [int]$Seconds = 120
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
Set-Location $root

$adb = Join-Path $env:LOCALAPPDATA "Android\Sdk\platform-tools\adb.exe"
$pkg = "dev.ailocalvoiceserver.android"
$appDir = "/sdcard/Android/data/$pkg/files/models"
$port = 17500

function Say($msg) { Write-Host "[test] $msg" }

# ---------------------------------------------------------------- device

if (-not $Serial) {
    $line = (& $adb devices | Select-String -Pattern "\tdevice$" | Select-Object -First 1)
    if (-not $line) { throw "Nessun dispositivo adb autorizzato. Collega il telefono e accetta il debug USB." }
    $Serial = ($line.ToString() -split "`t")[0]
}
Say "dispositivo: $Serial"

# ---------------------------------------------------------------- install

if (-not $SkipInstall) {
    if (-not (Test-Path -LiteralPath $Apk)) { throw "APK non trovato: $Apk" }
    Say "installazione $([System.IO.Path]::GetFileName($Apk))..."
    & $adb -s $Serial install -r $Apk
    if ($LASTEXITCODE -ne 0) { throw "install fallita ($LASTEXITCODE)" }
}

# ---------------------------------------------------------------- modelli

& $adb -s $Serial shell mkdir -p $appDir | Out-Null
foreach ($f in @($ModelPath, $MmprojPath)) {
    if (-not $f) { continue }
    if (-not (Test-Path -LiteralPath $f)) { throw "File non trovato: $f" }
    Say "copio $([System.IO.Path]::GetFileName($f)) sul dispositivo..."
    & $adb -s $Serial push $f "$appDir/"
    if ($LASTEXITCODE -ne 0) { throw "push fallito ($LASTEXITCODE)" }
}
Say "modelli sul dispositivo:"
& $adb -s $Serial shell ls -la $appDir

# ---------------------------------------------------------------- avvio

& $adb -s $Serial logcat -c
Say "avvio dell'app..."
& $adb -s $Serial shell am start -n "$pkg/.MainActivity" | Out-Null

$deadline = (Get-Date).AddSeconds($Seconds)
$loaded = $false
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 5
    $log = & $adb -s $Serial logcat -d -s ailocal_llama:I LlamaEngine:I llama:I 2>&1
    if ($log -match "omni loaded on") { $loaded = $true; break }
    if ($log -match "omni: the CPU load failed too") { break }
}

Say "--- log del motore ---"
$log = & $adb -s $Serial logcat -d -s ailocal_llama:I LlamaEngine:I llama:I 2>&1
$log | ForEach-Object { Write-Host $_ }

# ---------------------------------------------------------------- API

Say "--- /health ---"
& $adb -s $Serial shell "curl -s --max-time 10 http://127.0.0.1:$port/health"

# Il payload JSON non viene passato inline: in PowerShell la sequenza \" non e'
# un escape (l'escape e' il backtick), quindi la stringa arriverebbe al device
# malformata e il server risponderebbe 400. Si scrive il file e si usa
# --data-binary @file.
$payload = @{
    model     = "omni"
    messages  = @(@{ role = "user"; content = "Rispondi solo: OK" })
    max_tokens = 16
} | ConvertTo-Json -Depth 5 -Compress

$localPayload = Join-Path $env:TEMP "ailocal-chat-req.json"
$remotePayload = "/data/local/tmp/ailocal-chat-req.json"
[System.IO.File]::WriteAllText($localPayload, $payload, (New-Object System.Text.UTF8Encoding $false))
& $adb -s $Serial push $localPayload $remotePayload | Out-Null

Say "--- /v1/chat/completions ---"
& $adb -s $Serial shell "curl -s --max-time 180 -X POST http://127.0.0.1:$port/v1/chat/completions -H 'Content-Type: application/json' --data-binary @$remotePayload"

if ($loaded) {
    Say "RISULTATO: modello caricato (vedi la riga 'omni loaded on ...' sopra)"
    exit 0
} else {
    Say "RISULTATO: il modello non risulta caricato entro $Seconds secondi"
    exit 1
}
