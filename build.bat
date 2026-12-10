@echo off
rem 编译 Release 版主程序与安装程序
pushd "%~dp0"
dotnet build BillSystem.sln -c Release
set ERR=%ERRORLEVEL%
popd
if %ERR% neq 0 (
    echo.
    echo 编译失败。
    pause
    exit /b %ERR%
)
echo.
echo 编译完成：
echo   主程序：%~dp0src\BillSystem\bin\Release\net8.0-windows\BillSystem.exe
echo   安装器：%~dp0src\BillSystem.Installer\bin\Release\net8.0-windows\BillSystem-Setup.exe
pause