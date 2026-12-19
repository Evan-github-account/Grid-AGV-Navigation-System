@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

dotnet build AgvVcs\AgvVcs.csproj -c Release -v q -nologo
if errorlevel 1 ( echo [錯誤] 編譯失敗 & pause & exit /b 1 )

"AgvVcs\bin\Release\net7.0-windows\AgvVcs.exe" --selftest
pause
endlocal
