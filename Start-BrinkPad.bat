@echo off
setlocal
pushd "%~dp0"

set "EXE=%~dp0BrinkPad\bin\x64\Release\BrinkPad.exe"
set "PROJ=%~dp0BrinkPad\BrinkPad.csproj"
set "MSBUILD=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"

if not exist "%EXE%" (
    if exist "%MSBUILD%" (
        "%MSBUILD%" "%PROJ%" /p:Configuration=Release /p:Platform=x64 /m /nologo /v:minimal
    ) else (
        where msbuild >nul 2>nul
        if not errorlevel 1 (
            msbuild "%PROJ%" /p:Configuration=Release /p:Platform=x64 /m /nologo /v:minimal
        )
    )
)

if not exist "%EXE%" (
    echo [BrinkPad] Could not find or build "%EXE%".
    echo [BrinkPad] Ensure Windows .NET Framework 4.8 or MSBuild is available.
    popd
    pause
    exit /b 1
)

start "BrinkPad" "%EXE%" %*
popd
exit /b 0
