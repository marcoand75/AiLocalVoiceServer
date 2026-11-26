# Genera site/assets/stats.js a partire dal repository.
# Uso:  pwsh site/tools/site_update.ps1
#       (oppure da PowerShell:  & .\site\tools\site_update.ps1)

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

$tracked = @()
try { $tracked = @(git ls-files 2>$null) } catch { $tracked = @() }
$files = $tracked.Count

$srcExt = @('.cs', '.kt', '.java', '.cpp', '.h', '.hpp', '.c', '.kts', '.gradle', '.csproj', '.slnx', '.json')
$srcFiles = @($tracked | Where-Object {
  $p = $_
  ($_ -like 'AiLocalVoiceServer/*' -or $_ -like 'AiLocalVoiceServer.Android/*' -or $_ -like 'AiLocalVoiceServer.Launcher/*' -or $_ -like 'AiLocalVoiceServer.Tests/*') -and
  ($srcExt -contains [System.IO.Path]::GetExtension($p).ToLower()) -and
  ($p -notlike '*/bin/*') -and ($p -notlike '*/obj/*')
})

$webFiles = @($tracked | Where-Object { $_ -like 'site/*' -and ($_ -like '*.html' -or $_ -like '*.css' -or $_ -like '*.js' -or $_ -like '*.svg') })

$locSrc = Count-Lines $srcFiles
$locWeb = Count-Lines $webFiles

$endpoints = 0
$apiFile = Join-Path $repoRoot 'AiLocalVoiceServer.Android/app/src/main/java/dev/ailocalserver/android/ApiServer.kt'
if (Test-Path $apiFile) {
  $endpoints += (Select-String -Path $apiFile -Pattern '^\s*(get|post|delete)\("' -AllMatches).Count
}
$endpoints += (Select-String -Path (Join-Path $repoRoot 'AiLocalVoiceServer/Endpoints/*.cs') -Pattern 'Map(Get|Post|Delete|Put)\(' -ErrorAction SilentlyContinue).Count

$out = @"
// Generato da tools/site_update.ps1 — non modificare a mano.
window.SITE_STATS = {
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
Write-Host "stats.js aggiornato: $commits commit, $files file, $($srcFiles.Count) src, $($webFiles.Count) web, $($locSrc + $locWeb) righe, $endpoints endpoint"