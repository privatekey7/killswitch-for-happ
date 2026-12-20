@echo off
rem Double-click: asks for Administrator rights, then removes Kill Switch for Happ: filters, task, tray and files.
net session >nul 2>&1 || (
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" Uninstall
echo.
pause
