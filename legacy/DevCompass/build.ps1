[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [switch]$SkipTests,
    [switch]$SkipPublish,
    [switch]$CleanUiInstall
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$uiDir = Join-Path $root 'src\DevCompass.App\ui'
$appProj = Join-Path $root 'src\DevCompass.App\DevCompass.App.csproj'
$sln = Join-Path $root 'DevCompass.sln'
$publishDir = Join-Path $root 'artifacts\publish\win-x64'

$normalizedVersion = $Version.Trim().TrimStart('v')
if ($normalizedVersion -match '^(\d{2})\.(\d{1,2})$') {
    $assemblyVersion = "$($Matches[1]).$([int]$Matches[2]).0"
    $informationalVersion = $normalizedVersion
    $packageTag = "v$normalizedVersion"
}
elseif ($normalizedVersion -match '^(\d{4})-(\d{1,2})$') {
    $assemblyVersion = "$($Matches[1]).$([int]$Matches[2]).0"
    $informationalVersion = $normalizedVersion
    $packageTag = $normalizedVersion
}
elseif ($normalizedVersion -match '^(\d+\.\d+\.\d+)(?:[-+].*)?$') {
    $assemblyVersion = $Matches[1]
    $informationalVersion = $normalizedVersion
    $packageTag = "v$normalizedVersion"
}
else {
    throw "Unsupported version format '$Version'. Expected 'YY.MM', 'YYYY-MM', or 'X.Y.Z'."
}

$msbuildVersionArgs = @(
    "-p:Version=$assemblyVersion",
    "-p:InformationalVersion=$informationalVersion"
)

Write-Host '==> Building Vue 3 UI...' -ForegroundColor Cyan
Push-Location $uiDir
try {
    if ($CleanUiInstall -or -not (Test-Path (Join-Path $uiDir 'node_modules'))) {
        if (Test-Path (Join-Path $uiDir 'package-lock.json')) {
            npm ci
        }
        else {
            npm install
        }
        if ($LASTEXITCODE -ne 0) { throw "npm install/ci failed with exit code $LASTEXITCODE" }
    }

    npm run build
    if ($LASTEXITCODE -ne 0) { throw "npm run build failed with exit code $LASTEXITCODE" }
}
finally {
    Pop-Location
}

Write-Host "==> Building .NET solution (version $informationalVersion)..." -ForegroundColor Cyan
dotnet build $sln -c Release @msbuildVersionArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

if (-not $SkipTests) {
    Write-Host '==> Running xUnit tests...' -ForegroundColor Cyan
    dotnet test $sln -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE" }
}

if (-not $SkipPublish) {
    Write-Host '==> Publishing single-file win-x64 executable...' -ForegroundColor Cyan
    if (Test-Path $publishDir) {
        Remove-Item $publishDir -Recurse -Force
    }

    dotnet publish $appProj -c Release -p:PublishProfile=win-x64 -p:PublishDir=$publishDir @msbuildVersionArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

    $exePath = Join-Path $publishDir 'DevCompass.exe'
    if (-not (Test-Path $exePath)) {
        throw "Expected single-file executable was not produced at $exePath"
    }

    $sizeMb = [math]::Round((Get-Item $exePath).Length / 1MB, 2)
    Write-Host "Published: $exePath ($sizeMb MB)" -ForegroundColor Green

    $zipPath = Join-Path $root "artifacts\DevCompass-$packageTag-win-x64.zip"
    if (Test-Path $zipPath) {
        Remove-Item $zipPath -Force
    }
    $readmePath = Join-Path $root 'README.md'
    $filesToZip = @($exePath)
    if (Test-Path $readmePath) {
        $filesToZip += $readmePath
    }
    Compress-Archive -Path $filesToZip -DestinationPath $zipPath -CompressionLevel Optimal
    $zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 2)
    Write-Host "Packaged ZIP: $zipPath ($zipMb MB)" -ForegroundColor Green
}
