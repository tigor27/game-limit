@echo off
rem This runs from inside IExpress's temporary extraction folder. It copies
rem everything to a stable location under %TEMP% first, then launches
rem install.ps1 from there - IExpress deletes its extraction folder as soon
rem as this script's top-level process exits, which happens almost
rem immediately once install.ps1 hands off to a separate elevated process,
rem so running install.ps1 directly from the extraction folder risks it
rem being deleted out from under the real, still-running elevated install.
setlocal
set "STAGE=%TEMP%\GameTimeLimiterSetupStage"
if exist "%STAGE%" rmdir /s /q "%STAGE%" >nul 2>&1
robocopy "%~dp0" "%STAGE%" /E >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%STAGE%\install.ps1"
endlocal
