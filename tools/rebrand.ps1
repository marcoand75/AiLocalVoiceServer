<#
.SYNOPSIS
    R rebranding completo del progetto: rinomina cartelle/progetti e allinea tutti i
    riferimenti testuali (namespace C#, package Android, documentazione, sito, script).

.DESCRIPTION
    Il script sostituisce il nome del prodotto in tre forme:
      <Old>  ->  <New>  (CamelCase: namespace C#, package Android, documentazione)
      <OLD>  ->  <NEW>  (variabili d'ambiente, costanti)
      <old>  ->  <new>  (chiavi localStorage, package Android, path XDG)

    Vengono rinominati anche i contenitori e i file di progetto:
      <Old>/<Old>.csproj, <Old>.Launcher, <Old>.Tests, <Old>.Android, <Old>.slnx
      e la cartella del package Android dev/<old-lowercase>.

    Lo script è idempotente: se il nome vecchio non esiste più, la fase di rinomina
    viene saltata e restano solo le sostituzioni testuali residue.

.PARAMETER Old
    Nome attuale del progetto (es. AiLocalServer).

.PARAMETER New
    Nuovo nome del progetto (es. AiLocalVoiceServer).

.EXAMPLE
    pwsh tools/rebrand.ps1 -Old AiLocalServer -New AiLocalVoiceServer

    Rinomina il progetto da "AiLocalServer" a "AiLocalVoiceServer": cartelle,
    file .csproj/.slnx, package Android e tutti i riferimenti testuali.
#>
param(
    [Parameter(Mandatory = $true)][string]$Old,
    [Parameter(Mandatory = $true)][string]$New
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$oldUpper = $Old.ToUpperInvariant()
$newUpper = $New.ToUpperInvariant()
$oldLower = $Old.ToLowerInvariant()
$newLower = $New.ToLowerInvariant()

# ---------------------------------------------------------------- file system
function Rename-Target([string]$from, [string]$to) {
    $source = Join-Path $root $from
    $destination = Join-Path $root $to
    if (-not (Test-Path -LiteralPath $source)) { return $false }
    if (Test-Path -LiteralPath $destination) { return $false }
    Move-Item -LiteralPath $source -Destination $destination
    Write-Host "Rinominato: $from -> $to"
    return $true
}

$renames = @(
    @("$Old", "$New"),
    @("$Old.Launcher", "$New.Launcher"),
    @("$Old.Tests", "$New.Tests"),
    @("$Old.Android", "$New.Android"),
    @("$Old.slnx", "$New.slnx"),
    @("$Old/$Old.csproj", "$New/$New.csproj"),
    @("$Old.Launcher/$Old.Launcher.csproj", "$New.Launcher/$New.Launcher.csproj"),
    @("$Old.Tests/$Old.Tests.csproj", "$New.Tests/$New.Tests.csproj"),
    @("$New.Android/app/src/main/java/dev/$oldLower", "$New.Android/app/src/main/java/dev/$newLower"),
    @("$Old.Android/app/src/main/java/dev/$oldLower", "$New.Android/app/src/main/java/dev/$newLower")
)

foreach ($pair in $renames) {
    $null = Rename-Target -from $pair[0] -to $pair[1]
}

# ------------------------------------------------------------------ contenuti
$skipDirectories = @(
    '.git', '.gradle', '.kotlin', '.idea', '.vs', '.vscode', '.playwright-mcp',
    'bin', 'obj', 'build', 'out', 'dist', 'llamacpp', 'models', 'native', 'node_modules',
    'TestResults', 'artifacts'
)

$extensions = @(
    '.cs', '.csproj', '.slnx', '.json', '.md', '.html', '.js', '.css', '.ps1', '.kts',
    '.xml', '.properties', '.yml', '.yaml', '.txt', '.gradle', '.pro', '.kt', '.java',
    '.sh', '.bat', '.cmd', '.config'
)

$specialFiles = @('.gitignore', 'VERSION', 'LICENSE', 'Dockerfile')

function Test-TextFile([string]$path) {
    $bytes = [System.IO.File]::ReadAllBytes($path)
    if ($bytes.Length -eq 0) { return $false }
    $limit = [Math]::Min(4096, $bytes.Length)
    for ($i = 0; $i -lt $limit; $i++) {
        if ($bytes[$i] -eq 0) { return $false }
    }
    return $true
}

$changed = @()

$files = Get-ChildItem -LiteralPath $root -Recurse -File -Force |
    Where-Object {
        $relative = $_.FullName.Substring($root.Length + 1)
        $segments = $relative -split '[\\/]'
        -not ($segments | Where-Object { $skipDirectories -ccontains $_ })
    }

foreach ($file in $files) {
    $extension = $file.Extension.ToLowerInvariant()
    $isSpecial = $specialFiles -contains $file.Name
    if (-not $isSpecial -and -not ($extensions -contains $extension)) { continue }
    if (-not (Test-TextFile -path $file.FullName)) { continue }

    $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
    $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $encoding = New-Object System.Text.UTF8Encoding($hasBom)
    $text = $encoding.GetString($bytes)
    if ($hasBom) { $text = $text.TrimStart([char]0xFEFF) }

    $updated = $text.Replace($oldUpper, $newUpper).Replace($Old, $New).Replace($oldLower, $newLower)
    if ($updated -eq $text) { continue }

    [System.IO.File]::WriteAllText($file.FullName, $updated, $encoding)
    $changed += $file.FullName.Substring($root.Length + 1)
}

Write-Host ""
Write-Host "File aggiornati: $($changed.Count)"
$changed | Sort-Object | ForEach-Object { Write-Host "  - $_" }
