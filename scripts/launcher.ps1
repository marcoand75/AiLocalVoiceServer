# AiLocalVoiceServer desktop launcher (Windows PowerShell 5.1 and PowerShell 7+).
# Modeled on the same zero-bloat launcher pattern as adastrata-studio:
#
# 1. Single-instance mutex per port: launching again restores/opens the existing window.
# 2. Starts AiLocalVoiceServer.exe hidden (no console window); logs go to
#    %LOCALAPPDATA%\AiLocalVoiceServer\logs\server-*.log (keeps the last 10).
# 3. Opens the dashboard as a dedicated Edge app window (separate profile folder),
#    falling back to the default browser when Edge is not installed.
# 4. Notification-area (tray) icon driven live by /api/settings (ui.*):
#      trayEnabled     show the tray icon (menu: Open / Minimize / Logs / Stop & Exit)
#      minimizeToTray  minimizing the window hides it into the tray
#      closeToTray     closing the window keeps the server running in the tray
#      confirmClose    ask confirmation before closing and stopping the server
#
# Optional environment variables:
#   AILOCAL_PORT, AILOCALVOICESERVER_MODELS_PATH, AILOCAL_NO_DIALOG

param(
  [Parameter(Mandatory = $true)][string]$ServerExe,
  [int]$Port = 17500,
  [string]$Icon = ""
)

$ErrorActionPreference = "Stop"
$base = "http://127.0.0.1:$Port"

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

Add-Type -Namespace "AiLocalWin" -Name "Native" -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr hWnd, int nCmdShow);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsIconic(System.IntPtr hWnd);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr hWnd);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr hWnd);
"@

# --- app data, logs & Edge profile ---------------------------------------------------------
$appDir = Join-Path $env:LOCALAPPDATA "AiLocalVoiceServer"
$logDir = Join-Path $appDir "logs"
$edgeProfile = Join-Path $appDir "edge-app"
New-Item -ItemType Directory -Force -Path $appDir, $logDir | Out-Null

Get-ChildItem -Path $logDir -Filter "server-*.log" -ErrorAction SilentlyContinue |
  Sort-Object LastWriteTime -Descending | Select-Object -Skip 9 |
  Remove-Item -Force -ErrorAction SilentlyContinue

$launcherLog = Join-Path $logDir "launcher.log"
function Write-LauncherLog([string]$msg) {
  try { Add-Content -Path $launcherLog -Value ((Get-Date -Format "yyyy-MM-dd HH:mm:ss") + "  " + $msg) } catch { }
}

function Show-Notice([string]$text) {
  if ($env:AILOCAL_NO_DIALOG) { Write-Output $text; return }
  [void][System.Windows.Forms.MessageBox]::Show(
    $text,
    "AiLocalVoiceServer",
    [System.Windows.Forms.MessageBoxButtons]::OK,
    [System.Windows.Forms.MessageBoxIcon]::Information
  )
}

function Confirm-Stop([bool]$isIt) {
  if ($env:AILOCAL_NO_DIALOG) { return $true }
  $msg = if ($isIt) {
    "Vuoi davvero chiudere AiLocalVoiceServer e fermare il servizio?"
  } else {
    "Do you really want to close AiLocalVoiceServer and stop the service?"
  }
  $title = if ($isIt) { "Conferma chiusura" } else { "Confirm exit" }
  $res = [System.Windows.Forms.MessageBox]::Show(
    $msg,
    $title,
    [System.Windows.Forms.MessageBoxButtons]::YesNo,
    [System.Windows.Forms.MessageBoxIcon]::Question,
    [System.Windows.Forms.MessageBoxDefaultButton]::Button2
  )
  return $res -eq [System.Windows.Forms.DialogResult]::Yes
}

function Find-EdgeExe {
  return @(${env:ProgramFiles(x86)}, $env:ProgramFiles) |
    Where-Object { $_ } |
    ForEach-Object { Join-Path $_ "Microsoft\Edge\Application\msedge.exe" } |
    Where-Object { Test-Path $_ } |
    Select-Object -First 1
}

function Start-UiWindow([string]$exe) {
  $uiArgs = @(
    "--app=$base/",
    ("--user-data-dir=" + [char]34 + $edgeProfile + [char]34),
    "--no-first-run",
    "--no-default-browser-check"
  )
  return Start-Process -FilePath $exe -ArgumentList $uiArgs -PassThru
}

function Test-OurServer {
  try {
    $info = Invoke-RestMethod -Uri "$base/api/info" -TimeoutSec 2
    return ($info.service -eq "AiLocalVoiceServer")
  } catch {
    return $false
  }
}

# --- single instance check -----------------------------------------------------------------
$first = $false
$script:single = New-Object System.Threading.Mutex($true, "Local\AiLocalVoiceServerLauncher_$Port", [ref]$first)
if (-not $first) {
  for ($i = 0; $i -lt 40 -and -not (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue); $i++) {
    Start-Sleep -Milliseconds 200
  }
}

$listener = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
if ($listener) {
  $isIt = (Get-UICulture).TwoLetterISOLanguageName -eq "it"
  if (Test-OurServer) {
    $edgeExe = Find-EdgeExe
    if ($env:AILOCAL_NO_DIALOG) { Write-Output "already running" }
    elseif ($edgeExe) { Start-UiWindow $edgeExe | Out-Null }
    else { Start-Process "$base/" | Out-Null }
  } else {
    $who = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
    $name = if ($who) { "$($who.ProcessName) (PID $($who.Id))" } else { "PID $($listener.OwningProcess)" }
    Show-Notice $(if ($isIt) {
      "La porta $Port $([char]0xE8) occupata da $name. AiLocalVoiceServer non $([char]0xE8) stato avviato: chiudi quel programma e riprova."
    } else {
      "Port $Port is already used by $name. AiLocalVoiceServer was not started."
    })
  }
  exit 0
}

# --- start server hidden with file logging -------------------------------------------------
$serverLog = Join-Path $logDir ("server-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".log")
$serverErrLog = Join-Path $logDir ("server-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".err.log")
$workDir = Split-Path -Parent $ServerExe

$serverArgs = @("--Server:Port=$Port")
if ($env:AILOCALVOICESERVER_MODELS_PATH) {
  $serverArgs += "--Models:BasePath=$($env:AILOCALVOICESERVER_MODELS_PATH)"
}

Write-LauncherLog "start server=$ServerExe port=$Port log=$serverLog"
$quotedArgs = ($serverArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } })
$script:serverProc = Start-Process -FilePath $ServerExe `
  -ArgumentList $quotedArgs `
  -WorkingDirectory $workDir `
  -WindowStyle Hidden `
  -RedirectStandardOutput $serverLog `
  -RedirectStandardError $serverErrLog `
  -PassThru

# Wait until the HTTP endpoint responds (up to 30 s)
for ($i = 0; $i -lt 150; $i++) {
  if ($script:serverProc.HasExited) { break }
  if (Test-OurServer) { break }
  Start-Sleep -Milliseconds 200
}

if ($script:serverProc.HasExited) {
  Write-LauncherLog "server exited early with code $($script:serverProc.ExitCode)"
  Show-Notice "AiLocalVoiceServer si $([char]0xE8) chiuso inattesamente (codice $($script:serverProc.ExitCode)). Controlla i log in: $logDir"
  exit 1
}

# --- UI window management ------------------------------------------------------------------
$edge = Find-EdgeExe
$script:uiProc = $null
$script:uiSince = Get-Date
$script:hiddenToTray = $false

function Find-UiProc {
  try {
    $cands = Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" -ErrorAction Stop |
      Where-Object { $_.CommandLine -and $_.CommandLine -like "*$edgeProfile*" -and $_.CommandLine -notlike "*--type=*" }
    foreach ($c in $cands) {
      $p = Get-Process -Id $c.ProcessId -ErrorAction SilentlyContinue
      if ($p) { return $p }
    }
  } catch { }
  return $null
}

function Open-Ui {
  $script:hiddenToTray = $false
  if ($script:uiProc -and -not $script:uiProc.HasExited) {
    $script:uiProc.Refresh()
    $h = $script:uiProc.MainWindowHandle
    if ($h -ne [IntPtr]::Zero) {
      [AiLocalWin.Native]::ShowWindow($h, 9) | Out-Null   # SW_RESTORE
      [AiLocalWin.Native]::SetForegroundWindow($h) | Out-Null
      return
    }
  }
  $existing = Find-UiProc
  if ($existing) {
    $script:uiProc = $existing
    $existing.Refresh()
    $h = $existing.MainWindowHandle
    if ($h -ne [IntPtr]::Zero) {
      [AiLocalWin.Native]::ShowWindow($h, 9) | Out-Null
      [AiLocalWin.Native]::SetForegroundWindow($h) | Out-Null
      return
    }
  }
  if ($edge) {
    $script:uiProc = Start-UiWindow $edge
    $script:uiSince = Get-Date
  } else {
    Start-Process "$base/" | Out-Null
    $script:uiProc = $null
  }
}

function Hide-UiToTray {
  if ($script:uiProc -and -not $script:uiProc.HasExited) {
    $script:uiProc.Refresh()
    $h = $script:uiProc.MainWindowHandle
    if ($h -ne [IntPtr]::Zero) {
      [AiLocalWin.Native]::ShowWindow($h, 0) | Out-Null   # SW_HIDE
      $script:hiddenToTray = $true
    }
  }
}

function Get-TraySettings {
  try {
    $resp = Invoke-RestMethod -Uri "$base/api/settings" -TimeoutSec 2
    $ui = $resp.settings.ui
    return @{
      tray     = if ($null -ne $ui.trayEnabled)    { [bool]$ui.trayEnabled }    else { $true }
      minimize = if ($null -ne $ui.minimizeToTray) { [bool]$ui.minimizeToTray } else { $true }
      close    = if ($null -ne $ui.closeToTray)    { [bool]$ui.closeToTray }    else { $true }
      confirm  = if ($null -ne $ui.confirmClose)   { [bool]$ui.confirmClose }   else { $true }
      lang     = if ($ui.language)                 { [string]$ui.language }     else { "it" }
    }
  } catch {
    return $null
  }
}

function Stop-ServerGracefully {
  Write-LauncherLog "stopping server gracefully"
  try {
    Invoke-RestMethod -Method Post -Uri "$base/api/service/shutdown" -TimeoutSec 3 | Out-Null
  } catch { }
  if (-not $script:serverProc.HasExited) {
    if (-not $script:serverProc.WaitForExit(10000)) {
      Write-LauncherLog "server did not exit within 10s; killing"
      try { $script:serverProc.Kill() } catch { }
    }
  }
}

# --- tray icon -----------------------------------------------------------------------------
$script:cfg = Get-TraySettings
if (-not $script:cfg) { $script:cfg = @{ tray = $true; minimize = $true; close = $true; confirm = $true; lang = "it" } }

function Update-MenuText([System.Windows.Forms.ToolStripItem]$mOpen, [System.Windows.Forms.ToolStripItem]$mMin,
                         [System.Windows.Forms.ToolStripItem]$mLogs, [System.Windows.Forms.ToolStripItem]$mExit, [bool]$isIt) {
  $mOpen.Text = if ($isIt) { "Apri AiLocalVoiceServer" } else { "Open AiLocalVoiceServer" }
  $mMin.Text  = if ($isIt) { "Riduci nella tray" } else { "Minimize to tray" }
  $mLogs.Text = if ($isIt) { "Apri cartella log" } else { "Open logs folder" }
  $mExit.Text = if ($isIt) { "Ferma server ed esci" } else { "Stop server and exit" }
}

$tray = New-Object System.Windows.Forms.NotifyIcon
if ($Icon -and (Test-Path $Icon)) {
  try { $tray.Icon = New-Object System.Drawing.Icon($Icon) } catch { $tray.Icon = [System.Drawing.SystemIcons]::Application }
} else {
  $tray.Icon = [System.Drawing.SystemIcons]::Application
}
$tray.Text = "AiLocalVoiceServer (:$Port)"

$menu = New-Object System.Windows.Forms.ContextMenuStrip
$miOpen = $menu.Items.Add("")
$miMin  = $menu.Items.Add("")
$miLogs = $menu.Items.Add("")
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
$miExit = $menu.Items.Add("")
Update-MenuText $miOpen $miMin $miLogs $miExit ($script:cfg.lang -ne "en")

$tray.ContextMenuStrip = $menu
$tray.Visible = [bool]($script:cfg.tray -or $script:cfg.close)

$script:quitting = $false
function Quit-All([bool]$skipConfirm = $false) {
  if ($script:quitting) { return }
  $isIt = ($script:cfg.lang -ne "en")
  if (-not $skipConfirm -and $script:cfg.confirm) {
    if (-not (Confirm-Stop $isIt)) {
      Write-LauncherLog "quit cancelled by user"
      if (-not $script:uiProc -or $script:uiProc.HasExited) { Open-Ui }
      return
    }
  }
  $script:quitting = $true
  $timer.Stop()
  if ($script:uiProc -and -not $script:uiProc.HasExited) {
    try { $script:uiProc.CloseMainWindow() | Out-Null } catch { }
  }
  Stop-ServerGracefully
  $tray.Visible = $false
  $tray.Dispose()
  [System.Windows.Forms.Application]::Exit()
}

$miOpen.add_Click({ Open-Ui })
$miMin.add_Click({ Hide-UiToTray })
$miLogs.add_Click({ Start-Process explorer.exe $logDir | Out-Null })
$miExit.add_Click({ Quit-All $false })
$tray.add_MouseDoubleClick({ Open-Ui })

Open-Ui

# --- watcher loop --------------------------------------------------------------------------
$script:tick = 0
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 500
$timer.add_Tick({
  $script:tick++

  if ($script:serverProc.HasExited) {
    Write-LauncherLog "server exited (code $($script:serverProc.ExitCode))"
    $script:quitting = $true
    $timer.Stop()
    if ($script:uiProc -and -not $script:uiProc.HasExited) {
      try { $script:uiProc.CloseMainWindow() | Out-Null } catch { }
    }
    $tray.Visible = $false
    $tray.Dispose()
    [System.Windows.Forms.Application]::Exit()
    return
  }

  # Refresh tray settings live every 3 seconds from the server.
  if (($script:tick % 6) -eq 0) {
    $n = Get-TraySettings
    if ($n) {
      $langChanged = ($n.lang -ne $script:cfg.lang)
      $script:cfg = $n
      $tray.Visible = [bool]($n.tray -or $n.close)
      if ($langChanged) { Update-MenuText $miOpen $miMin $miLogs $miExit ($n.lang -ne "en") }
    }
  }

  $uiAlive = $script:uiProc -and -not $script:uiProc.HasExited
  if (-not $uiAlive -and $script:uiProc) {
    $other = Find-UiProc
    if ($other) { $script:uiProc = $other; return }
    if (((Get-Date) - $script:uiSince).TotalSeconds -lt 4) { return }

    Write-LauncherLog ("UI window closed (closeToTray=" + [bool]$script:cfg.close + ", confirmClose=" + [bool]$script:cfg.confirm + ")")
    if ($script:cfg.close) {
      $tray.Visible = $true
      $script:uiProc = $null
      $script:hiddenToTray = $true
      $isIt = ($script:cfg.lang -ne "en")
      $tray.ShowBalloonTip(
        2500,
        "AiLocalVoiceServer",
        $(if ($isIt) { "Il server resta attivo nella tray. Tasto destro > Ferma server ed esci per chiudere." }
          else { "The server keeps running in the tray. Right-click > Stop server and exit to quit." }),
        [System.Windows.Forms.ToolTipIcon]::Info
      )
    } else {
      Quit-All $false
    }
    return
  }

  if ($uiAlive -and $script:cfg.minimize -and ($script:cfg.tray -or $script:cfg.close) -and -not $script:hiddenToTray) {
    $script:uiProc.Refresh()
    $h = $script:uiProc.MainWindowHandle
    if ($h -ne [IntPtr]::Zero -and [AiLocalWin.Native]::IsIconic($h) -and [AiLocalWin.Native]::IsWindowVisible($h)) {
      [AiLocalWin.Native]::ShowWindow($h, 0) | Out-Null   # SW_HIDE
      $script:hiddenToTray = $true
    }
  }
})

$timer.Start()
[System.Windows.Forms.Application]::Run()
