@echo off
rem Publish a self-contained build and compile the installer.
rem SDK, NuGet cache and Inno Setup all live on E: so nothing is written to C:.
rem Usage: pack.cmd
rem Output: dist\app\ (self-contained app)  dist\FocusSearch-Setup-2.2.0-x64.exe (installer)
set DOTNET_ROOT=E://dotnet-sdk
set NUGET_PACKAGES=E://Global search\.nuget-packages
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
set ROOT=%~dp0

echo [1/2] Publishing self-contained win-x64 ...
"%DOTNET_ROOT%\dotnet.exe" publish "%ROOT%src\FocusSearch.App\FocusSearch.App.csproj" ^
    -c Release -r win-x64 --self-contained true -p:DebugType=none ^
    -o "%ROOT%dist\app"
if errorlevel 1 exit /b 1

echo [2/2] Compiling installer ...
"E://InnoSetup//ISCC.exe" "%ROOT%installer\FocusSearch.iss"
if errorlevel 1 exit /b 1

echo Done: %ROOT%dist
