[CmdletBinding()]
param(
    [switch]$SkipTests,
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
$RepoRoot = $PSScriptRoot
$PublishDir = Join-Path $RepoRoot "artifacts\publish\$Runtime"
$ZipPath = Join-Path $RepoRoot "artifacts\DevMaster-$Runtime.zip"
$VersionProperties = "-p:Version=$Version", "-p:AssemblyVersion=$Version.0", "-p:FileVersion=$Version.0", "-p:InformationalVersion=$Version"

Push-Location $RepoRoot
try {
    Write-Host "=== Restoring & Building DevMaster.sln ($Configuration) ===" -ForegroundColor Cyan
    dotnet restore DevMaster.sln @VersionProperties
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed." }

    dotnet build DevMaster.sln -c $Configuration --no-restore @VersionProperties
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed." }

    if (-not $SkipTests) {
        Write-Host "=== Running DevMaster Test Suite ($Configuration) ===" -ForegroundColor Cyan
        dotnet test DevMaster.sln -c $Configuration --no-build
        if ($LASTEXITCODE -ne 0) { throw "dotnet test failed." }
    }

    if (Test-Path $PublishDir) {
        Remove-Item -Recurse -Force $PublishDir
    }
    New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null

    Write-Host "=== Publishing Self-Contained Desktop ($Runtime) ===" -ForegroundColor Cyan
    dotnet publish src\DevMaster.Desktop\DevMaster.Desktop.csproj `
        -c $Configuration `
        -r $Runtime `
        --self-contained true `
        -p:PublishSingleFile=false `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        @VersionProperties `
        -o $PublishDir
    if ($LASTEXITCODE -ne 0) { throw "Desktop publish failed." }

    Write-Host "=== Publishing Self-Contained CLI ($Runtime) ===" -ForegroundColor Cyan
    dotnet publish src\DevMaster.Cli\DevMaster.Cli.csproj `
        -c $Configuration `
        -r $Runtime `
        --self-contained true `
        -p:PublishSingleFile=false `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        @VersionProperties `
        -o $PublishDir
    if ($LASTEXITCODE -ne 0) { throw "CLI publish failed." }

    if (Test-Path $ZipPath) {
        Remove-Item -Force $ZipPath
    }
    Write-Host "=== Packaging $ZipPath ===" -ForegroundColor Cyan
    Compress-Archive -Path "$PublishDir\*" -DestinationPath $ZipPath -Force

    Write-Host "Done! Artifacts ready:" -ForegroundColor Green
    Write-Host "  Desktop: $(Join-Path $PublishDir 'DevMaster.exe')"
    Write-Host "  CLI:     $(Join-Path $PublishDir 'DevMaster.Cli.exe')"
    Write-Host "  Archive: $ZipPath"
}
finally {
    Pop-Location
}
