@echo off
setlocal
pushd "%~dp0"

set "PROJ=%~dp0BrinkPad\BrinkPad.csproj"
set "MSBUILD=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"

if exist "%MSBUILD%" (
    "%MSBUILD%" "%PROJ%" /t:Rebuild /p:Configuration=Release /p:Platform=x64 /m /nologo /v:minimal
) else (
    msbuild "%PROJ%" /t:Rebuild /p:Configuration=Release /p:Platform=x64 /m /nologo /v:minimal
)
if errorlevel 1 (
    popd
    exit /b %errorlevel%
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Tests\Run-Tests.ps1"
set "RC=%errorlevel%"
popd
exit /b %RC%
