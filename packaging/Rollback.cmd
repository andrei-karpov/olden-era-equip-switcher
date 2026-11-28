@echo off
chcp 65001 >nul
"%~dp0OldenEraLoadoutPatcher.exe" --rollback %*
set "patcherExit=%errorlevel%"
echo.
pause
exit /b %patcherExit%
