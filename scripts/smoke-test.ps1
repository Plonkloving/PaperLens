#requires -Version 5.1
<#
.SYNOPSIS
    Builds and runs the PaperLens core smoke test suite (tools/PaperLens.SmokeTest).

.DESCRIPTION
    The smoke test exercises the PaperLens.Core library end to end in a temporary data
    directory: config/DPAPI, templates, paper parsing (TXT/MD/DOCX/PDF), skill discovery and
    process-mode execution, single/compare analysis, a loopback OpenAI-compatible mock HTTP
    server, task queue recovery, and Markdown/Word/PDF exports.

    It does not call any external network service and does not modify your real data directory.

.PARAMETER Configuration
    Build configuration. Default: Release.

.PARAMETER KeepData
    Keep the temporary data directory after the run for inspection (passed as --keep).

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\smoke-test.ps1
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [switch]$KeepData
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "tools\PaperLens.SmokeTest\PaperLens.SmokeTest.csproj"

if (-not (Test-Path -LiteralPath $project)) {
    Write-Host "[smoke] ERROR: project not found: $project" -ForegroundColor Red
    exit 1
}
$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnetCmd) {
    Write-Host "[smoke] ERROR: dotnet SDK was not found in PATH." -ForegroundColor Red
    exit 1
}

$runArgs = @("run", "--project", $project, "-c", $Configuration, "--")
if ($KeepData) { $runArgs += "--keep" }

Write-Host "[smoke] Command: dotnet $($runArgs -join ' ')"
& dotnet @runArgs
$code = $LASTEXITCODE
Write-Host "[smoke] Exit code: $code"
exit $code
