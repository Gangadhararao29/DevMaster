# DevMaster — Manual Build & Release Guide

DevMaster uses a self-contained Windows x64 release process. Pushing a commit to `master` runs
the GitHub Actions release workflow, creates a semantic version and changelog, and uploads
`artifacts/DevMaster-win-x64.zip` to the GitHub Releases page.

Versions are derived from conventional commit subjects since the previous `v` tag:

- `feat:` increments the minor version.
- `fix:` or an otherwise conventional/merged change increments the patch version.
- Any `BREAKING CHANGE:` or `!:` commit increments the major version.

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
