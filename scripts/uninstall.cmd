@echo off
rem Double-click: asks for Administrator rights, then removes Kill Switch for Happ: filters, task, tray and files.
chcp 65001 >nul
rem Opened from inside the zip: Windows extracts this file alone, without install.ps1.
if not exist "%~dp0install.ps1" (
    echo Сначала распакуйте архив: правый клик по нему, "Извлечь все",
    echo затем запустите uninstall.cmd из распакованной папки.
    echo.
    pause
    exit /b 1
)
net session >nul 2>&1 || (
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" Uninstall
echo.
pause
