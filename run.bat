@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [error] dotnet not found. Install the .NET 7 SDK or later.
    pause
    exit /b 1
)

rem Incremental Release build (quick after the first run)
dotnet build AgvVcs\AgvVcs.csproj -c Release -v q -nologo
if errorlevel 1 ( echo [error] Build failed & pause & exit /b 1 )

rem Arguments are passed on, e.g. run.bat --auto or run.bat maps\xxx.json
start "" "AgvVcs\bin\Release\net7.0-windows\AgvVcs.exe" %*
endlocal
