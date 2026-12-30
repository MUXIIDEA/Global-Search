@echo off
rem 启动聚焦搜索（构建产物为 Debug）。需要 .NET 8 桌面运行时。
set DOTNET_ROOT=E:\dotnet-sdk
"%~dp0src\FocusSearch.App\bin\Debug\net8.0-windows\FocusSearch.exe" %*
