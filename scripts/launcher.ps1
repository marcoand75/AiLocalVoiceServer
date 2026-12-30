# AiLocalVoiceServer desktop launcher (Windows PowerShell 5.1 and PowerShell 7+).
# Modeled on the same zero-bloat launcher pattern as adastrata-studio, with robust
# tray-attachment and single-instance wake handling:
#
# 1. Single-instance mutex + show-event per port:
#    - If a tray launcher is already active, launching again signals it to restore/focus
#      the existing Edge app window instead of spawning a duplicate.
#    - If AiLocalVoiceServer.exe is already running WITHOUT a tray launcher (e.g. started
#      via console/restart), this launcher attaches to that process and shows the tray icon!
# 2. Starts AiLocalVoiceServer.exe hidden (no console window); logs go to
#    %LOCALAPPDATA%\AiLocalVoiceServer\logs\server-*.log (keeps the last 10).
# 3. Opens the dashboard as a dedicated Edge app window (separate profile folder),
#    falling back to the default browser when Edge is not installed.
# 4. Notification-area (tray) icon driven live by /api/settings (settings.ui.*):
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
[System.Runtime.InteropServices.DllImport("user32.dll", SetLastError=true)] public static extern bool DestroyIcon(System.IntPtr hIcon);
[System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(System.IntPtr hWnd, out uint processId);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool PostMessage(System.IntPtr hWnd, uint msg, System.IntPtr wParam, System.IntPtr lParam);
delegate bool EnumProc(System.IntPtr hWnd, System.IntPtr lParam);
[System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, System.IntPtr lParam);
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetWindowText(System.IntPtr hWnd, System.Text.StringBuilder s, int n);
public static string TitleOf(System.IntPtr h) { var s = new System.Text.StringBuilder(256); GetWindowText(h, s, 256); return s.ToString(); }
public static System.IntPtr[] WindowsOf(uint pid) {
  var found = new System.Collections.Generic.List<System.IntPtr>();
  EnumWindows(delegate(System.IntPtr h, System.IntPtr l) { uint p; GetWindowThreadProcessId(h, out p); if (p == pid) found.Add(h); return true; }, System.IntPtr.Zero);
  return found.ToArray();
}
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

# --- single instance check (mutex + wake event) --------------------------------------------
$showEventName = "Local\AiLocalVoiceServerShow_$Port"
$first = $false
$script:single = New-Object System.Threading.Mutex($true, "Local\AiLocalVoiceServerLauncher_$Port", [ref]$first)
for ($i = 0; -not $first; $i++) {   # another launcher holds it: signal it to show the window; if it is closing, take its place
  try {
    $ev = [System.Threading.EventWaitHandle]::OpenExisting($showEventName)
    Write-LauncherLog "second launch: signaling active tray launcher to show window"
    [void]$ev.Set()
    $ev.Dispose()
    exit 0
  } catch { }
  if ($i -ge 100) { exit 1 }   # 20 seconds
  try { $first = $script:single.WaitOne(200) }
  catch { $first = $true }     # abandoned: previous launcher was killed, the mutex is ours
}

$script:showEvent = New-Object System.Threading.EventWaitHandle($false, [System.Threading.EventResetMode]::AutoReset, $showEventName)

# --- check if port is already listening (attach if ours, error if foreign) -----------------
$script:serverProc = $null
$listener = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
if ($listener) {
  $isIt = (Get-UICulture).TwoLetterISOLanguageName -eq "it"
  if (Test-OurServer) {
    # Attach to the existing server process so the tray icon & watcher work properly!
    $script:serverProc = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
    Write-LauncherLog "attached to existing server PID=$($listener.OwningProcess) port=$Port"
  } else {
    $who = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
    $name = if ($who) { "$($who.ProcessName) (PID $($who.Id))" } else { "PID $($listener.OwningProcess)" }
    Show-Notice $(if ($isIt) {
      "La porta $Port $([char]0xE8) occupata da $name. AiLocalVoiceServer non $([char]0xE8) stato avviato: chiudi quel programma e riprova."
    } else {
      "Port $Port is already used by $name. AiLocalVoiceServer was not started."
    })
    exit 1
  }
}

# --- start server helper (hidden with file logging) ----------------------------------------
function Start-ServerProcess {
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

  for ($i = 0; $i -lt 150; $i++) {
    if ($script:serverProc.HasExited) { break }
    if (Test-OurServer) { break }
    Start-Sleep -Milliseconds 200
  }
}

# --- start server hidden with file logging (only when not attached) ------------------------
if (-not $script:serverProc) {
  Start-ServerProcess
  if ($script:serverProc.HasExited) {
    Write-LauncherLog "server exited early with code $($script:serverProc.ExitCode)"
    Show-Notice "AiLocalVoiceServer si $([char]0xE8) chiuso inattesamente (codice $($script:serverProc.ExitCode)). Controlla i log in: $logDir"
    exit 1
  }
}

# --- UI window management ------------------------------------------------------------------
$edge = Find-EdgeExe
$script:uiProc = $null
$script:uiSince = Get-Date
$script:uiStarted = [datetime]::MinValue   # when a window was last asked of Edge
$script:hiddenToTray = $false

# The Edge browser process that owns our app window (dedicated --user-data-dir => own process tree).
# Never relies on MainWindowHandle (Windows resets it to 0 when the window is hidden).
function Find-UiProc {
  try {
    $cands = Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" -ErrorAction Stop |
      Where-Object { $_.CommandLine -and $_.CommandLine -match ([regex]::Escape($edgeProfile) + '(?=["\s\\]|$)') -and $_.CommandLine -notlike "*--type=*" }
    foreach ($c in $cands) {
      $p = Get-Process -Id $c.ProcessId -ErrorAction SilentlyContinue
      if ($p -and -not $p.HasExited) { return $p }
    }
  } catch { }
  return $null
}

# Our app windows (hidden ones too, topmost first), filtered by PID and exact title
# (or loopback address while loading). Never matches normal Edge windows or external links.
function Get-UiWindows($proc) {
  if (-not $proc -or $proc.HasExited) { return }
  foreach ($h in [AiLocalWin.Native]::WindowsOf([uint32]$proc.Id)) {
    if ([AiLocalWin.Native]::TitleOf($h) -match '^(AiLocalVoiceServer\s*[\u2014\-]\s*Centro di controllo|127\.0\.0\.1([:_]\d*)?/?)$') { $h }
  }
}

function Close-Window([IntPtr]$h) {
  [AiLocalWin.Native]::PostMessage($h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null   # WM_CLOSE
}

# Keep exactly one window: the visible one, or else the topmost hidden one. Close duplicates.
function Get-OnlyWindow($proc) {
  $all = @(Get-UiWindows $proc)
  if (-not $all.Count) { return [IntPtr]::Zero }
  $keep = $all | Where-Object { [AiLocalWin.Native]::IsWindowVisible($_) } | Select-Object -First 1
  if (-not $keep) { $keep = $all[0] }
  foreach ($h in $all) { if ($h -ne $keep) { Close-Window $h } }
  return $keep
}

function Hide-Window([IntPtr]$h) {
  [AiLocalWin.Native]::ShowWindow($h, 0) | Out-Null   # SW_HIDE: stays in tray until reopened
  $script:hiddenToTray = $true
}

function Show-Window([IntPtr]$h) {
  $how = if ([AiLocalWin.Native]::IsIconic($h)) { 9 } else { 5 }   # SW_RESTORE, or SW_SHOW (keeps maximized state)
  [AiLocalWin.Native]::ShowWindow($h, $how) | Out-Null
  [AiLocalWin.Native]::SetForegroundWindow($h) | Out-Null
}

function Close-Ui {
  foreach ($h in @(Get-UiWindows (Find-UiProc))) { Close-Window $h }
}

function Open-Ui {
  if (-not $script:hiddenToTray -and ((Get-Date) - $script:uiStarted).TotalSeconds -lt 4) { return }   # debounce rapid re-clicks
  $script:hiddenToTray = $false
  $existing = Find-UiProc
  if ($existing) {
    $script:uiProc = $existing
    $h = Get-OnlyWindow $existing
    if ($h -ne [IntPtr]::Zero) { Show-Window $h; return }
    if (((Get-Date) - $script:uiStarted).TotalSeconds -lt 20) { return }   # Edge is slow to draw on a busy PC
  }
  if ($edge) {
    $script:uiProc = Start-UiWindow $edge
    $script:uiSince = Get-Date
  } else {
    Start-Process "$base/" | Out-Null
    $script:uiProc = $null
  }
  $script:uiStarted = Get-Date
}

function Hide-UiToTray {
  if (-not $script:uiProc -or $script:uiProc.HasExited) {
    $existing = Find-UiProc
    if ($existing) { $script:uiProc = $existing }
  }
  $h = Get-OnlyWindow $script:uiProc
  if ($h -ne [IntPtr]::Zero) { Hide-Window $h }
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
  if ($script:serverProc -and -not $script:serverProc.HasExited) {
    if (-not $script:serverProc.WaitForExit(10000)) {
      Write-LauncherLog "server did not exit within 10s; killing"
      try { $script:serverProc.Kill() } catch { }
    }
  }
}

# --- tray icon (status dot + structured context menu) ------------------------------------
function Get-SourceBitmap([string]$iconPath) {
  if (-not $iconPath -or -not (Test-Path $iconPath)) { return $null }
  $bytes = [System.IO.File]::ReadAllBytes($iconPath)
  # Extract the largest PNG frame directly from PNG-compressed .ico (avoids GDI+ DrawIcon corruption).
  if ($bytes.Length -ge 22 -and $bytes[0] -eq 0 -and $bytes[1] -eq 0 -and $bytes[2] -eq 1 -and $bytes[3] -eq 0) {
    $count = [BitConverter]::ToUInt16($bytes, 4)
    $bestPng = $null
    $bestSize = -1
    for ($i = 0; $i -lt $count; $i++) {
      $off = 6 + ($i * 16)
      if (($off + 16) -gt $bytes.Length) { break }
      $w = [int]$bytes[$off]; if ($w -eq 0) { $w = 256 }
      $sz = [BitConverter]::ToUInt32($bytes, $off + 8)
      $doff = [BitConverter]::ToUInt32($bytes, $off + 12)
      if (($doff + 4) -le $bytes.Length -and ($doff + $sz) -le $bytes.Length) {
        if ($bytes[$doff] -eq 0x89 -and $bytes[$doff + 1] -eq 0x50 -and $bytes[$doff + 2] -eq 0x4E -and $bytes[$doff + 3] -eq 0x47) {
          if ($w -gt $bestSize) {
            $bestSize = $w
            $bestPng = New-Object byte[] $sz
            [Array]::Copy($bytes, $doff, $bestPng, 0, $sz)
          }
        }
      }
    }
    if ($bestPng) {
      $ms = New-Object System.IO.MemoryStream(,$bestPng)
      try {
        $img = [System.Drawing.Image]::FromStream($ms)
        try { return New-Object System.Drawing.Bitmap($img) } finally { $img.Dispose() }
      } finally { $ms.Dispose() }
    }
  }
  try {
    $ic = New-Object System.Drawing.Icon($iconPath, 64, 64)
    try { return $ic.ToBitmap() } finally { $ic.Dispose() }
  } catch { return $null }
}

$script:iconStreams = New-Object System.Collections.Generic.List[System.IO.Stream]

function New-StatusIcon([string]$iconPath, [string]$hexColor) {
  $srcBmp = Get-SourceBitmap $iconPath
  $sizes = @(16, 24, 32)
  $pngFrames = New-Object System.Collections.Generic.List[byte[]]
  try {
    foreach ($size in $sizes) {
      $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
      $g = [System.Drawing.Graphics]::FromImage($bmp)
      try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)
        if ($srcBmp) {
          $g.DrawImage($srcBmp, (New-Object System.Drawing.Rectangle(0, 0, $size, $size)))
        } else {
          $appBmp = [System.Drawing.SystemIcons]::Application.ToBitmap()
          try { $g.DrawImage($appBmp, (New-Object System.Drawing.Rectangle(0, 0, $size, $size))) } finally { $appBmp.Dispose() }
        }
        $dotD = [Math]::Max(6, [int][Math]::Round($size * 0.36))
        $x = $size - $dotD - 1
        $y = $size - $dotD - 1
        $penW = [Math]::Max(1.0, [double]($size * 0.06))
        $brush = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml($hexColor))
        $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, $penW)
        try {
          $g.FillEllipse($brush, $x, $y, $dotD, $dotD)
          $g.DrawEllipse($pen, $x, $y, $dotD, $dotD)
        } finally {
          $brush.Dispose(); $pen.Dispose()
        }
        $pms = New-Object System.IO.MemoryStream
        try {
          $bmp.Save($pms, [System.Drawing.Imaging.ImageFormat]::Png)
          $pngFrames.Add($pms.ToArray())
        } finally { $pms.Dispose() }
      } finally {
        $g.Dispose(); $bmp.Dispose()
      }
    }
  } finally {
    if ($srcBmp) { $srcBmp.Dispose() }
  }

  # Clean multi-size PNG-in-ICO stream (planes=1, bpp=32; avoids GetHicon/DestroyIcon corruption).
  $icoMs = New-Object System.IO.MemoryStream
  $bw = New-Object System.IO.BinaryWriter($icoMs)
  $bw.Write([uint16]0)
  $bw.Write([uint16]1)
  $bw.Write([uint16]$pngFrames.Count)
  $dataOffset = 6 + (16 * $pngFrames.Count)
  for ($i = 0; $i -lt $pngFrames.Count; $i++) {
    $sz = $sizes[$i]
    $png = $pngFrames[$i]
    $bw.Write([byte]$sz)
    $bw.Write([byte]$sz)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$png.Length)
    $bw.Write([uint32]$dataOffset)
    $dataOffset += $png.Length
  }
  foreach ($png in $pngFrames) { $bw.Write($png) }
  $bw.Flush()
  $icoMs.Position = 0
  $script:iconStreams.Add($icoMs)
  return New-Object System.Drawing.Icon($icoMs)
}

$script:cfg = Get-TraySettings
if (-not $script:cfg) { $script:cfg = @{ tray = $true; minimize = $true; close = $true; confirm = $true; lang = "it" } }

$script:statusIcons = @{
  running  = New-StatusIcon $Icon "#10b981"
  external = New-StatusIcon $Icon "#06b6d4"
  working  = New-StatusIcon $Icon "#f59e0b"
  error    = New-StatusIcon $Icon "#ef4444"
  stopped  = New-StatusIcon $Icon "#64748b"
}
$script:currentState = "working"
$script:manualStop = $false
$script:restarting = $false

$tray = New-Object System.Windows.Forms.NotifyIcon
$tray.Icon = $script:statusIcons["working"]
$tray.Text = "AiLocalVoiceServer (:$Port)"

$menu = New-Object System.Windows.Forms.ContextMenuStrip
$miStatus  = $menu.Items.Add("AiLocalVoiceServer")
$miStatus.Enabled = $false
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
$miOpen    = $menu.Items.Add("")
$miMin     = $menu.Items.Add("")
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
$miStart   = $menu.Items.Add("")
$miStop    = $menu.Items.Add("")
$miRestart = $menu.Items.Add("")
$miCopyUrl = $menu.Items.Add("")
$miLogs    = $menu.Items.Add("")
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
$miExit    = $menu.Items.Add("")

function Get-StateLabel([string]$state, [bool]$isIt) {
  switch ($state) {
    "running"  { if ($isIt) { "In esecuzione" } else { "Running" } }
    "working"  { if ($isIt) { "Avvio / operazione..." } else { "Starting / busy..." } }
    "external" { if ($isIt) { "Attivo (rete)" } else { "Online (network)" } }
    "error"    { if ($isIt) { "Errore" } else { "Error" } }
    default    { if ($isIt) { "Fermo" } else { "Stopped" } }
  }
}

function Probe-ServerState {
  if (-not $script:serverProc -or $script:serverProc.HasExited) { return "stopped" }
  try {
    $h = Invoke-RestMethod -Uri "$base/health" -TimeoutSec 2
    if ($h -and $h.status -eq "ok") { return "running" }
    return "working"
  } catch {
    return "working"
  }
}

function Update-TrayState([string]$state = "") {
  if ($state) { $script:currentState = $state }
  $st = $script:currentState
  $isIt = ($script:cfg.lang -ne "en")
  $stLabel = Get-StateLabel $st $isIt
  $alive = ($script:serverProc -and -not $script:serverProc.HasExited)

  if ($script:statusIcons.ContainsKey($st)) { $tray.Icon = $script:statusIcons[$st] }
  $tip = "AiLocalVoiceServer - $stLabel`n$base/"
  if ($tip.Length -gt 63) { $tip = $tip.Substring(0, 63) }
  $tray.Text = $tip

  $miStatus.Text  = "AiLocalVoiceServer — $stLabel"
  $miOpen.Text    = if ($isIt) { "Apri AiLocalVoiceServer" } else { "Open AiLocalVoiceServer" }
  $miMin.Text     = if ($isIt) { "Riduci nella tray" } else { "Minimize to tray" }
  $miStart.Text   = if ($isIt) { "Avvia servizio" } else { "Start service" }
  $miStop.Text    = if ($isIt) { "Ferma servizio" } else { "Stop service" }
  $miRestart.Text = if ($isIt) { "Riavvia servizio" } else { "Restart service" }
  $miCopyUrl.Text = if ($isIt) { "Copia URL" } else { "Copy URL" }
  $miLogs.Text    = if ($isIt) { "Apri cartella log" } else { "Open logs folder" }
  $miExit.Text    = if ($isIt) { "Ferma server ed esci" } else { "Stop server and exit" }

  $miStart.Enabled   = (-not $alive -and -not $script:restarting)
  $miStop.Enabled    = ($alive -and -not $script:restarting)
  $miRestart.Enabled = ($alive -and -not $script:restarting)
}

function Dispose-TrayResources {
  $tray.Visible = $false
  $tray.Dispose()
  foreach ($ic in $script:statusIcons.Values) { try { $ic.Dispose() } catch { } }
  foreach ($ms in $script:iconStreams) { try { $ms.Dispose() } catch { } }
}

Update-TrayState (Probe-ServerState)
$tray.ContextMenuStrip = $menu
$tray.Visible = [bool]($script:cfg.tray -or $script:cfg.close)
Write-LauncherLog "tray created visible=$($tray.Visible) closeToTray=$($script:cfg.close) minimizeToTray=$($script:cfg.minimize) confirmClose=$($script:cfg.confirm)"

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
  try { $script:showEvent.Dispose() } catch { }   # a simultaneous launch waits for this launcher to exit and takes over
  Close-Ui
  Stop-ServerGracefully
  Dispose-TrayResources
  try { $script:single.ReleaseMutex(); $script:single.Dispose() } catch { }
  [System.Windows.Forms.Application]::Exit()
}

$miOpen.add_Click({ Open-Ui })
$miMin.add_Click({ Hide-UiToTray })
$miStart.add_Click({
  if (-not $script:serverProc -or $script:serverProc.HasExited) {
    $script:manualStop = $false
    Update-TrayState "working"
    Start-ServerProcess
    Update-TrayState (Probe-ServerState)
  }
})
$miStop.add_Click({
  if ($script:serverProc -and -not $script:serverProc.HasExited) {
    $script:manualStop = $true
    Update-TrayState "working"
    Stop-ServerGracefully
    Update-TrayState "stopped"
  }
})
$miRestart.add_Click({
  if ($script:restarting) { return }
  $script:restarting = $true
  $script:manualStop = $false
  Update-TrayState "working"
  Stop-ServerGracefully
  Start-ServerProcess
  $script:restarting = $false
  Update-TrayState (Probe-ServerState)
})
$miCopyUrl.add_Click({
  try {
    [System.Windows.Forms.Clipboard]::SetText("$base/")
    $isIt = ($script:cfg.lang -ne "en")
    $tray.ShowBalloonTip(1800, "AiLocalVoiceServer", $(if ($isIt) { "URL copiato: $base/" } else { "URL copied: $base/" }), [System.Windows.Forms.ToolTipIcon]::Info)
  } catch { }
})
$miLogs.add_Click({ Start-Process explorer.exe $logDir | Out-Null })
$miExit.add_Click({ Quit-All $false })
$tray.add_MouseClick({
  param($sender, $e)
  if ($e.Button -eq [System.Windows.Forms.MouseButtons]::Left) { Open-Ui }
})

# Initial cleanup of any duplicate window left by an earlier run, then open/restore the single window.
$script:uiProc = Find-UiProc
if ($script:uiProc) { [void](Get-OnlyWindow $script:uiProc) }
Open-Ui

# --- watcher loop --------------------------------------------------------------------------
$script:tick = 0
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 500
$timer.add_Tick({
  $script:tick++

  # Wake signal from a second launch of run-ailocal.bat / launch-ailocal.vbs
  try {
    if ($script:showEvent.WaitOne(0)) {
      Write-LauncherLog "received show event: restoring UI window"
      Open-Ui
    }
  } catch { }

  if (-not $script:serverProc -or $script:serverProc.HasExited) {
    if ($script:manualStop -or $script:restarting) {
      if ($script:currentState -ne "stopped" -and -not $script:restarting) { Update-TrayState "stopped" }
      return
    }
    # Re-check port briefly in case the server process restarted externally
    $re = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($re -and (Test-OurServer)) {
      $script:serverProc = Get-Process -Id $re.OwningProcess -ErrorAction SilentlyContinue
      Write-LauncherLog "re-attached to server PID=$($re.OwningProcess)"
      Update-TrayState (Probe-ServerState)
      return
    }
    $exitCode = if ($script:serverProc) { $script:serverProc.ExitCode } else { "unknown" }
    Write-LauncherLog "server exited (code $exitCode)"
    $script:quitting = $true
    $timer.Stop()
    Close-Ui
    Dispose-TrayResources
    try { $script:showEvent.Dispose() } catch { }
    try { $script:single.ReleaseMutex(); $script:single.Dispose() } catch { }
    [System.Windows.Forms.Application]::Exit()
    return
  }

  # Refresh tray settings, live server status, and deduplicate UI windows every ~3 seconds.
  if (($script:tick % 6) -eq 0) {
    $n = Get-TraySettings
    if ($n) {
      $script:cfg = $n
      $tray.Visible = [bool]($n.tray -or $n.close)
    }
    Update-TrayState (Probe-ServerState)
    $h = Get-OnlyWindow $script:uiProc
    if ($h -ne [IntPtr]::Zero) { $script:hiddenToTray = -not [AiLocalWin.Native]::IsWindowVisible($h) }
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
    foreach ($h in @(Get-UiWindows $script:uiProc)) {
      if ([AiLocalWin.Native]::IsIconic($h) -and [AiLocalWin.Native]::IsWindowVisible($h)) { Hide-Window $h }
    }
  }
})

$timer.Start()
[System.Windows.Forms.Application]::Run()
