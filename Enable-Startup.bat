@echo off
setlocal
pushd "%~dp0"

set "EXE=%~dp0FinTip\bin\x64\Release\FinTip.exe"
set "PROJ=%~dp0FinTip\FinTip.csproj"
set "MSBUILD=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"

if not exist "%EXE%" (
    if exist "%MSBUILD%" (
        echo [FinTip] Building FinTip.exe...
        "%MSBUILD%" "%PROJ%" /p:Configuration=Release /p:Platform=x64 /m /nologo /v:minimal
    ) else (
        where msbuild >nul 2>nul
        if not errorlevel 1 (
            msbuild "%PROJ%" /p:Configuration=Release /p:Platform=x64 /m /nologo /v:minimal
        )
    )
)

if not exist "%EXE%" (
    echo [FinTip] ERROR: FinTip.exe not found at "%EXE%".
    popd
    pause
    exit /b 1
)

REM Remove any legacy Startup-folder .lnk so Task Manager shows only one clean entry
if exist "%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\FinTip.lnk" (
    del /f /q "%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\FinTip.lnk" >nul 2>nul
)
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder" /v "FinTip.lnk" /f >nul 2>nul

REM Register FinTip directly so Task Manager Startup Apps shows "FinTip" with its icon
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v "FinTip" /t REG_SZ /d "\"%EXE%\"" /f >nul
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" /v "FinTip" /t REG_BINARY /d 020000000000000000000000 /f >nul

echo [FinTip] Startup enabled for: "%EXE%"
echo [FinTip] You can now Enable/Disable "FinTip" anytime in Task Manager ^> Startup apps.
popd
exit /b 0
