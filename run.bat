@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [錯誤] 找不到 dotnet，請先安裝 .NET 7 SDK 以上版本。
    pause
    exit /b 1
)

rem 增量編譯 Release（第二次之後很快）
dotnet build AgvVcs\AgvVcs.csproj -c Release -v q -nologo
if errorlevel 1 ( echo [錯誤] 編譯失敗 & pause & exit /b 1 )

rem 可帶參數，例如 run.bat --auto 或 run.bat maps\xxx.json
start "" "AgvVcs\bin\Release\net7.0-windows\AgvVcs.exe" %*
endlocal
