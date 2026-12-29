@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0test.ps1"
if errorlevel 1 (echo Smoke tests failed. & pause & exit /b 1)
echo Smoke tests completed.
pause
