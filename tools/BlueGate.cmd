@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -Command "Start-Process -FilePath 'powershell.exe' -Verb RunAs -WorkingDirectory (Get-Location).Path -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File .\BlueGate.ps1 -Action Menu'"
if errorlevel 1 pause
