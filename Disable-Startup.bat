@echo off
setlocal

reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v "FinTip" /f >nul 2>nul
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" /v "FinTip" /f >nul 2>nul
if exist "%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\FinTip.lnk" (
    del /f /q "%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\FinTip.lnk" >nul 2>nul
)
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder" /v "FinTip.lnk" /f >nul 2>nul

echo [FinTip] Removed FinTip from Windows startup.
exit /b 0
