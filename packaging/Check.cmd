@echo off
chcp 65001 >nul
"%~dp0OldenEraLoadoutPatcher.exe" --check %*
set "patcherExit=%errorlevel%"
echo.
pause
exit /b %patcherExit%
