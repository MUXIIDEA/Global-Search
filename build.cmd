@echo off
rem 构建聚焦搜索。SDK 与 NuGet 缓存都放在 E 盘，不往 C 盘写。
rem 用法：build.cmd [Debug|Release]
set DOTNET_ROOT=E:\dotnet-sdk
set NUGET_PACKAGES=E:\Global search\.nuget-packages
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1

set CONFIG=%1
if "%CONFIG%"=="" set CONFIG=Debug

"%DOTNET_ROOT%\dotnet.exe" build "%~dp0FocusSearch.sln" -c %CONFIG%
