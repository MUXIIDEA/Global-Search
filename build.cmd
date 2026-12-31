@echo off
rem Build FocusSearch. SDK and NuGet cache live on E: so nothing is written to C:.
rem Usage: build.cmd [Debug or Release]
set DOTNET_ROOT=E://dotnet-sdk
set NUGET_PACKAGES=E://Global search\.nuget-packages
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1

set CONFIG=%1
if "%CONFIG%"=="" set CONFIG=Debug

"%DOTNET_ROOT%\dotnet.exe" build "%~dp0FocusSearch.sln" -c %CONFIG%
