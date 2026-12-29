@echo off
setlocal EnableExtensions

set "ROOT=%~dp0"
if "%AILOCAL_PORT%"=="" set "AILOCAL_PORT=17500"

rem Resolve server executable: release package layout first, then repo Release build.
set "SERVER_EXE="
if exist "%ROOT%AiLocalVoiceServer.exe" (
  set "SERVER_EXE=%ROOT%AiLocalVoiceServer.exe"
) else if exist "%ROOT%AiLocalVoiceServer\bin\Release\net10.0\AiLocalVoiceServer.exe" (
  set "SERVER_EXE=%ROOT%AiLocalVoiceServer\bin\Release\net10.0\AiLocalVoiceServer.exe"
) else if exist "%ROOT%AiLocalVoiceServer\AiLocalVoiceServer.csproj" (
  echo [INFO] Compilazione AiLocalVoiceServer in Release...
  dotnet build "%ROOT%AiLocalVoiceServer\AiLocalVoiceServer.csproj" -c Release --nologo
  if errorlevel 1 exit /b 1
  set "SERVER_EXE=%ROOT%AiLocalVoiceServer\bin\Release\net10.0\AiLocalVoiceServer.exe"
)

if "%SERVER_EXE%"=="" (
  echo [ERRORE] AiLocalVoiceServer.exe non trovato.
  pause
  exit /b 1
)

set "ICON=%ROOT%assets\ailocal.ico"
start "" powershell.exe -NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "%ROOT%scripts\launcher.ps1" -ServerExe "%SERVER_EXE%" -Port "%AILOCAL_PORT%" -Icon "%ICON%"

endlocal
