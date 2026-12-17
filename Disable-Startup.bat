@echo off
setlocal

reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v "BrinkPad" /f >nul 2>nul
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" /v "BrinkPad" /f >nul 2>nul
if exist "%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\BrinkPad.lnk" (
    del /f /q "%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\BrinkPad.lnk" >nul 2>nul
)
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder" /v "BrinkPad.lnk" /f >nul 2>nul

echo [BrinkPad] Removed BrinkPad from Windows startup.
exit /b 0
