#requires -Version 5.1
<#
.SYNOPSIS
    Reproducible publish script for PaperLens (Windows x64, self-contained, unpackaged).

.DESCRIPTION
    Runs `dotnet publish` for src/PaperLens.App/PaperLens.App.csproj with the exact
    properties required to produce a directly runnable dist\PaperLens.exe:
      - .NET 8 self-contained (win-x64)
      - Windows App SDK self-contained (no MSIX packaging, no runtime installer needed)
      - WindowsPackageType=None

    It also publishes the standalone updater (src/PaperLens.Updater) as a single-file
    executable and copies PaperLens.Updater.exe next to PaperLens.exe, because in-app
    updates hand off to that updater after the main window closes.

    Prerequisites:
      - .NET 8 SDK (8.0.x) on PATH
      - MAUI Windows workload: dotnet workload install maui-windows

.PARAMETER Configuration
    Build configuration. Default: Release.

.PARAMETER Runtime
    Target runtime identifier. Default: win-x64.

.PARAMETER Output
    Output directory (absolute, or relative to the repository root). Default: dist.

.PARAMETER Clean
    Delete the output directory before publishing.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 -Clean

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 -Output out\PaperLens
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$Output = "",
    [switch]$Clean
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\PaperLens.App\PaperLens.App.csproj"
$updaterProject = Join-Path $root "src\PaperLens.Updater\PaperLens.Updater.csproj"

function Fail([string]$message) {
    Write-Host "[publish] ERROR: $message" -ForegroundColor Red
    exit 1
}

if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $root "dist"
} elseif (-not [System.IO.Path]::IsPathRooted($Output)) {
    $Output = Join-Path $root $Output
}
$Output = [System.IO.Path]::GetFullPath($Output)

if (-not (Test-Path -LiteralPath $project)) { Fail "Project file not found: $project" }
if (-not (Test-Path -LiteralPath $updaterProject)) { Fail "Updater project file not found: $updaterProject" }

$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnetCmd) {
    Fail "dotnet SDK was not found in PATH. Install .NET 8 SDK first: https://dotnet.microsoft.com/download/dotnet/8.0"
}
Write-Host "[publish] dotnet     : $($dotnetCmd.Source)"
& dotnet --version
if ($LASTEXITCODE -ne 0) { Fail "`dotnet --version` failed with exit code $LASTEXITCODE" }

$workloads = (& dotnet workload list 2>$null | Out-String)
if ($workloads -notmatch "maui-windows") {
    Fail "The 'maui-windows' workload is not installed. Run: dotnet workload install maui-windows"
}

if ($Clean -and (Test-Path -LiteralPath $Output)) {
    Write-Host "[publish] Cleaning   : $Output"
    Remove-Item -LiteralPath $Output -Recurse -Force
}
if (-not (Test-Path -LiteralPath $Output)) {
    New-Item -ItemType Directory -Path $Output -Force | Out-Null
}

$publishArgs = @(
    "publish", $project,
    "-c", $Configuration,
    "-f", "net8.0-windows10.0.19041.0",
    "-r", $Runtime,
    "--self-contained", "true",
    "-p:WindowsPackageType=None",
    "-p:WindowsAppSDKSelfContained=true",
    "-o", $Output
)

Write-Host "[publish] Output     : $Output"
Write-Host "[publish] Command    : dotnet $($publishArgs -join ' ')"
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { Fail "dotnet publish failed with exit code $LASTEXITCODE" }

$exe = Join-Path $Output "PaperLens.exe"
if (-not (Test-Path -LiteralPath $exe)) { Fail "Publish completed but PaperLens.exe was not found at $exe" }

# Publish the standalone updater (single-file, trimmed) and copy only the exe.
$updaterStage = Join-Path $root ("out\updater-stage\{0}-{1}" -f $Configuration, $Runtime)
if (Test-Path -LiteralPath $updaterStage) {
    Remove-Item -LiteralPath $updaterStage -Recurse -Force
}
New-Item -ItemType Directory -Path $updaterStage -Force | Out-Null
try {
    $updaterArgs = @(
        "publish", $updaterProject,
        "-c", $Configuration,
        "-r", $Runtime,
        "--self-contained", "true",
        "-p:PublishSingleFile=true",
        "-p:PublishTrimmed=true",
        "-o", $updaterStage
    )
    Write-Host "[publish] Updater    : dotnet $($updaterArgs -join ' ')"
    & dotnet @updaterArgs
    if ($LASTEXITCODE -ne 0) { Fail "dotnet publish for PaperLens.Updater failed with exit code $LASTEXITCODE" }

    $updaterBuilt = Join-Path $updaterStage "PaperLens.Updater.exe"
    if (-not (Test-Path -LiteralPath $updaterBuilt)) {
        Fail "Updater publish completed but PaperLens.Updater.exe was not found at $updaterBuilt"
    }
    $updaterDest = Join-Path $Output "PaperLens.Updater.exe"
    Copy-Item -LiteralPath $updaterBuilt -Destination $updaterDest -Force
    if (-not (Test-Path -LiteralPath $updaterDest)) { Fail "Failed to copy PaperLens.Updater.exe to $updaterDest" }
} finally {
    if (Test-Path -LiteralPath $updaterStage) {
        Remove-Item -LiteralPath $updaterStage -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (-not (Test-Path -LiteralPath (Join-Path $Output "PaperLens.Updater.exe"))) {
    Fail "PaperLens.Updater.exe is missing from $Output"
}

$files = @(Get-ChildItem -LiteralPath $Output -Recurse -File)
$totalBytes = ($files | Measure-Object -Property Length -Sum).Sum
$totalMb = [math]::Round($totalBytes / 1MB, 1)

Write-Host ""
Write-Host "[publish] Publish succeeded."
Write-Host ("[publish] Exe        : {0} ({1:N0} bytes)" -f $exe, (Get-Item -LiteralPath $exe).Length)
Write-Host ("[publish] Updater    : {0} ({1:N0} bytes)" -f (Join-Path $Output "PaperLens.Updater.exe"), (Get-Item -LiteralPath (Join-Path $Output "PaperLens.Updater.exe")).Length)
Write-Host ("[publish] Output size: {0} files, {1} MB" -f $files.Count, $totalMb)
Write-Host "[publish] Next step  : `"$exe`" --data-dir `"$env:LOCALAPPDATA\PaperLens`""
exit 0
