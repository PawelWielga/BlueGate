@echo off
setlocal
title BlueGate - Windows hardware test
set "BLUEGATE_SCRIPT=%~dp0BlueGate.ps1"
if not exist "%BLUEGATE_SCRIPT%" (
    echo ERROR: BlueGate.ps1 not found. Extract the entire ZIP first.
    pause
    exit /b 1
)
echo Starting BlueGate. Accept the administrator prompt if shown.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -Command "$ErrorActionPreference = 'Stop'; try { $p = $env:BLUEGATE_SCRIPT; $exe = Join-Path $PSHOME 'powershell.exe'; $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent()); if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { & $exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $p -Action Menu; exit $LASTEXITCODE }; $q = [char]34; $arguments = '-NoLogo -NoProfile -ExecutionPolicy Bypass -NoExit -File ' + $q + $p + $q + ' -Action Menu'; $process = Start-Process -FilePath $exe -ArgumentList $arguments -Verb RunAs -Wait -PassThru; exit $process.ExitCode } catch { Write-Host ('ERROR: ' + $_.Exception.Message) -ForegroundColor Red; exit 1 }"
set "BLUEGATE_EXIT=%ERRORLEVEL%"
echo.
echo BlueGate exited with code %BLUEGATE_EXIT%.
pause
exit /b %BLUEGATE_EXIT%
