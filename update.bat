@echo off
rem Rebuilds Flare Engine from this folder and updates the installed copy in place.
rem Run it after every change: build, close the running app, reinstall silently, done.
setlocal
cd /d "%~dp0"

echo [1/3] Building...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
if errorlevel 1 (
    echo.
    echo Build failed. Nothing was installed.
    goto :end
)

echo [2/3] Closing Flare Engine if it is running...
tasklist /fi "imagename eq Flare Engine.exe" | find /i "Flare Engine.exe" >nul
if not errorlevel 1 (
    taskkill /im "Flare Engine.exe" /f >nul
    timeout /t 1 /nobreak >nul
)

rem Install where it is already installed; if it never was, use the default folder and add shortcuts.
set "DIR="
for /f "usebackq delims=" %%D in (`powershell -NoProfile -Command "(Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\FlareEngine' -ErrorAction SilentlyContinue).InstallLocation"`) do set "DIR=%%D"

echo [3/3] Installing...
if defined DIR (
    "%~dp0dist\Flare Engine Setup.exe" --silent --dir "%DIR%" --keep-shortcuts
) else (
    "%~dp0dist\Flare Engine Setup.exe" --silent
)
if errorlevel 1 (
    echo.
    echo Install failed. If Flare Engine is still open, close it and run this again.
    goto :end
)

echo.
if defined DIR (echo Flare Engine is updated in "%DIR%".) else (echo Flare Engine is installed.)

:end
echo.
pause
endlocal
