@echo off
rem Build the single-file Windows installer.
powershell.exe -NoProfile -File "%~dp0publish.ps1"
set "ERR=%ERRORLEVEL%"
if "%~1"=="--nopause" exit /b %ERR%
pause
exit /b %ERR%
