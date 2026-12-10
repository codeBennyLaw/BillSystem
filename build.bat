@echo off
rem 编译 Release 版主程序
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
echo   安装包：运行 publish.bat 打包
pause
