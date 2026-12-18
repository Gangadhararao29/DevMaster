# DevMaster — Manual Build & Release Guide

DevMaster uses a manual build and self-contained Windows x64 release process (no GitHub Actions CI/CD).

## Prerequisites

- .NET 10 SDK (or newer SDK targeting `net10.0-windows`)
- Windows 10 (19044+) or Windows 11 x64 for running and verifying the desktop app

## Build & Test

```powershell
dotnet restore DevMaster.sln
dotnet build DevMaster.sln -c Release
dotnet test DevMaster.sln -c Release
```

## Publish Self-Contained Windows x64

```powershell
dotnet publish src/DevMaster.Desktop/DevMaster.Desktop.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish/win-x64
dotnet publish src/DevMaster.Cli/DevMaster.Cli.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish/win-x64
```

Package `artifacts/publish/win-x64` into `artifacts/DevMaster-win-x64.zip` and verify on both Windows 10 IoT Enterprise LTSC 2021 (build 19044) and Windows 11 without pre-installed .NET runtime or Node.js.
