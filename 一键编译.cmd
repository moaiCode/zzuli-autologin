@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
if errorlevel 1 (echo Build failed. Do not use an old executable. & pause & exit /b 1)
echo Build completed.
pause
