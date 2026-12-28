@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

echo ================================================
echo   AiLocalVoiceServer - Avvio locale
echo ================================================
echo.

where dotnet >nul 2>&1
if errorlevel 1 (
    echo [ERRORE] .NET SDK non trovato nel PATH.
    echo Installa .NET 10 SDK da: https://dotnet.microsoft.com/download
    pause
    exit /b 1
)

set "MODELS_ARG="
if defined AILOCALVOICESERVER_MODELS_PATH (
    set "MODELS_ARG=--Models:BasePath=%AILOCALVOICESERVER_MODELS_PATH%"
    echo [INFO] Cartella modelli da variabile d'ambiente: %AILOCALVOICESERVER_MODELS_PATH%
) else if exist "%~dp0models" (
    echo [INFO] Cartella modelli locale rilevata: %~dp0models
) else (
    echo [INFO] Usa la cartella modelli salvata in settings.json (oppure configurala in Setup).
)

echo [INFO] Dashboard: http://127.0.0.1:17500/
echo [INFO] Premi Ctrl+C per fermare il server.
echo.

dotnet run --project AiLocalVoiceServer\AiLocalVoiceServer.csproj -c Release -- %MODELS_ARG%
if errorlevel 1 (
    echo.
    echo [ERRORE] Il server si e' arrestato con codice %errorlevel%.
    pause
)
endlocal
