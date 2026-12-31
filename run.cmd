@echo off
rem Run FocusSearch (Debug build). Requires the .NET 8 desktop runtime.
set DOTNET_ROOT=E://dotnet-sdk
"%~dp0src\FocusSearch.App\bin\Debug\net8.0-windows\FocusSearch.exe" %*
