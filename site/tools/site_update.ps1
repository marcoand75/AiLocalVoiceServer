# Genera site/assets/stats.js a partire dal repository.
# Uso:  pwsh site/tools/site_update.ps1
#       (oppure da PowerShell:  & .\site\tools\site_update.ps1)
#
# I file sono presi dal filesystem (non da `git ls-files`), cosi' i numeri sono
# corretti anche con modifiche non ancora committate.

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot  = Split-Path -Parent (Split-Path -Parent $scriptDir)
Set-Location $repoRoot

function Count-Lines([string[]]$paths) {
  $total = 0
  foreach ($p in $paths) {
    if (Test-Path -LiteralPath $p -PathType Leaf) {
      $total += (Get-Content -LiteralPath $p -ErrorAction SilentlyContinue | Measure-Object -Line).Lines
    }
  }
  return $total
}

$commits = 0
try { $commits = [int](git rev-list --count HEAD 2>$null) } catch { $commits = 0 }

# Cartelle escluse dai conteggi: build output, binari e terze parti.
# Il confronto e' case-sensitive ('Models' e' il codice C#, 'models' sono i pesi).
$excludeDirs = @(
  '.git', '.github', '.gradle', '.kotlin', '.idea', '.vs', '.vscode', '.playwright-mcp',
  'bin', 'obj', 'build', 'build-pc', 'build-pc-noomp', 'out', 'dist', 'llamacpp', 'models', 'native', 'node_modules',
  'TestResults', 'artifacts', 'logs'
)

$repoFiles = @(Get-ChildItem -LiteralPath $repoRoot -Recurse -File -Force | Where-Object {
  $relative = $_.FullName.Substring($repoRoot.Length + 1) -replace '\\', '/'
  $segments = $relative -split '/'
  -not ($segments | Where-Object { $excludeDirs -ccontains $_ -or $_ -like 'build-pc-*' })
})

$files = $repoFiles.Count

$srcExt = @('.cs', '.kt', '.java', '.cpp', '.h', '.hpp', '.c', '.kts', '.gradle', '.csproj', '.slnx', '.json')
$srcFiles = @($repoFiles | Where-Object {
  $relative = $_.FullName.Substring($repoRoot.Length + 1) -replace '\\', '/'
  ($relative -like 'AiLocalVoiceServer/*' -or $relative -like 'AiLocalVoiceServer.Android/*' -or
   $relative -like 'AiLocalVoiceServer.Launcher/*' -or $relative -like 'AiLocalVoiceServer.Tests/*') -and
  ($srcExt -contains $_.Extension.ToLower())
})

$webFiles = @($repoFiles | Where-Object {
  $relative = $_.FullName.Substring($repoRoot.Length + 1) -replace '\\', '/'
  $relative -like 'site/*' -and ($relative -like '*.html' -or $relative -like '*.css' -or
    $relative -like '*.js' -or $relative -like '*.svg')
})

$locSrc = Count-Lines @($srcFiles | ForEach-Object { $_.FullName })
$locWeb = Count-Lines @($webFiles | ForEach-Object { $_.FullName })

$endpoints = 0
$apiFile = Join-Path $repoRoot 'AiLocalVoiceServer.Android/app/src/main/java/dev/ailocalvoiceserver/android/ApiServer.kt'
if (Test-Path $apiFile) {
  $endpoints += (Select-String -Path $apiFile -Pattern '^\s*(get|post|delete)\("' -AllMatches).Count
}
$endpoints += (Select-String -Path (Join-Path $repoRoot 'AiLocalVoiceServer/Endpoints/*.cs') -Pattern 'Map(Get|Post|Delete|Put)\(' -ErrorAction SilentlyContinue).Count

# Versione corrente: unica fonte di verita' = file VERSION.
$version = '0.0.0'
$versionFile = Join-Path $repoRoot 'VERSION'
if (Test-Path $versionFile) {
  $version = (Get-Content -LiteralPath $versionFile -Raw).Trim()
}

$out = @"
// Generato da tools/site_update.ps1 — non modificare a mano.
window.SITE_STATS = {
  version: "$version",
  commits: $commits,
  files: $files,
  srcFiles: $($srcFiles.Count),
  webFiles: $($webFiles.Count),
  loc: $($locSrc + $locWeb),
  locSrc: $locSrc,
  locWeb: $locWeb,
  endpoints: $endpoints
};
"@

Set-Content -Path (Join-Path $repoRoot 'site/assets/stats.js') -Value $out -Encoding UTF8
Write-Host "stats.js aggiornato: versione $version, $commits commit, $files file, $($srcFiles.Count) src, $($webFiles.Count) web, $($locSrc + $locWeb) righe, $endpoints endpoint"
