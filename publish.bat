@echo off
rem 打包正式发布版：先发布自带 .NET 8 运行时的主程序，再打成单个可执行安装程序（exe）。
rem 最终产物：publish\BillSystem-Setup-<版本>.exe，可直接上传到 GitHub Release 供用户下载或应用内自动更新。
setlocal
pushd "%~dp0"

set "APP_VER=2.0.0"
for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "([xml](Get-Content 'src\BillSystem\BillSystem.csproj')).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1"`) do set "APP_VER=%%v"

if exist "publish\payload" rd /s /q "publish\payload"
if exist "publish\setup-out" rd /s /q "publish\setup-out"
if exist "src\BillSystem.Installer\payload.zip" del /f /q "src\BillSystem.Installer\payload.zip"

echo [1/3] 正在发布主程序 BillSystem %APP_VER%...
dotnet publish src\BillSystem\BillSystem.csproj -c Release -r win-x64 ^
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
    -p:EnableCompressionInSingleFile=true -p:DebugType=none ^
    -o publish\payload
if %ERRORLEVEL% neq 0 goto :fail

echo [2/3] 正在压缩程序负载...
powershell -NoProfile -Command "Compress-Archive -Path 'publish\payload\*' -DestinationPath 'src\BillSystem.Installer\payload.zip' -CompressionLevel Optimal -Force"
if %ERRORLEVEL% neq 0 goto :fail

echo [3/3] 正在生成单文件安装程序 BillSystem-Setup-%APP_VER%.exe...
dotnet publish src\BillSystem.Installer\BillSystem.Installer.csproj -c Release -r win-x64 ^
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
    -p:EnableCompressionInSingleFile=true -p:DebugType=none ^
    -o publish\setup-out
if %ERRORLEVEL% neq 0 goto :fail

if not exist "publish" mkdir "publish"
move /y "publish\setup-out\BillSystem-Setup.exe" "publish\BillSystem-Setup-%APP_VER%.exe" >nul
if exist "src\BillSystem.Installer\payload.zip" del /f /q "src\BillSystem.Installer\payload.zip"
if exist "publish\setup-out" rd /s /q "publish\setup-out"
if exist "publish\payload" rd /s /q "publish\payload"

echo.
echo 打包完成：%~dp0publish\BillSystem-Setup-%APP_VER%.exe
echo 将该 exe 上传至 GitHub Release（标签 %APP_VER%）后，用户可直接双击安装，旧版用户也可自动识别原目录并保留数据升级。
popd
if "%~1"=="--nopause" exit /b 0
pause
exit /b 0

:fail
if exist "src\BillSystem.Installer\payload.zip" del /f /q "src\BillSystem.Installer\payload.zip"
echo.
echo 打包失败。
popd
if "%~1"=="--nopause" exit /b 1
pause
exit /b 1