@echo off
rem 发布自包含版本并编译安装包。SDK、NuGet 缓存与打包工具都放在 E 盘，不往 C 盘写。
rem 用法：pack.cmd
rem 产物：dist\app\（自包含程序）  dist\FocusSearch-Setup-2.0.0-x64.exe（安装包）
set DOTNET_ROOT=E:\dotnet-sdk
set NUGET_PACKAGES=E:\Global search\.nuget-packages
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
set ROOT=%~dp0

echo [1/2] 发布自包含 win-x64 ...
"%DOTNET_ROOT%\dotnet.exe" publish "%ROOT%src\FocusSearch.App\FocusSearch.App.csproj" ^
    -c Release -r win-x64 --self-contained true -p:DebugType=none ^
    -o "%ROOT%dist\app"
if errorlevel 1 exit /b 1

echo [2/2] 编译安装包 ...
"E:\InnoSetup\ISCC.exe" "%ROOT%installer\FocusSearch.iss"
if errorlevel 1 exit /b 1

echo 完成：%ROOT%dist
