#requires -Version 5.1
<#
.SYNOPSIS
    Scans repository files for accidentally committed secrets or private keys.

.DESCRIPTION
    Checks every tracked and untracked-but-not-ignored file for:
      - PEM private key blocks (the embedded release *public* key is allowed)
      - cloud / model / GitHub access tokens in text files
      - non-empty secret fields inside JSON configuration files
      - local-only runtime or credential files (config.json, auth.dat, *.pem other
        than the embedded public key, connection files such as workspace.json/device.json/chat.json)

    Exits with code 1 when anything suspicious is found, 0 when clean.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\check-secrets.ps1
#>
[CmdletBinding()]
param(
    [switch]$Quiet
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$selfRel = "scripts/check-secrets.ps1"
$allowedPublicKey = "src/PaperLens.Core/Resources/Updates/release_public.pem"

function Fail([string]$message) {
    Write-Host "[check-secrets] ERROR: $message" -ForegroundColor Red
    exit 1
}

$gitCmd = Get-Command git -ErrorAction SilentlyContinue
if (-not $gitCmd) { Fail "git was not found in PATH." }

# Git prints UTF-8 paths; make sure Windows PowerShell decodes them correctly
# (non-ASCII docs filenames would otherwise turn into invalid mojibake).
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

Push-Location $root
try {
    $listed = & git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard 2>$null
    if ($LASTEXITCODE -ne 0) { Fail "git ls-files failed." }
} finally {
    Pop-Location
}

$files = @($listed | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $root $_)) } | ForEach-Object { $_ -replace '\\', '/' } | Sort-Object -Unique)
if ($files.Count -eq 0) { Fail "No repository files were listed." }

$findings = New-Object System.Collections.Generic.List[string]
$scanned = 0

function Add-Finding([string]$file, [string]$reason) {
    $findings.Add("$file : $reason")
}

# Rules by file name
foreach ($rel in $files) {
    if ($rel -eq $selfRel) { continue }
    $name = [System.IO.Path]::GetFileName($rel)
    $lower = $rel.ToLowerInvariant()

    if ($rel -eq $allowedPublicKey) { continue }

    if ($name -match '\.(pem|key|pfx|p12|snk)$') {
        Add-Finding $rel "key material file must not be committed"
        continue
    }
    if ($name -ieq "auth.dat" -or $name -ieq "config.json" -or $name -ieq "tasks.json" -or $name -ieq "workspace.json" -or $name -ieq "workspace.meta.json" -or $name -ieq "device.json" -or $name -ieq "chat.json" -or $name -ieq "stage.json") {
        Add-Finding $rel "local runtime/credential file must not be committed"
        continue
    }
    if ($lower -match '(^|/)\.verify-data/' -or $lower -match '(^|/)data/' -or $lower -match '(^|/)dist/' -or $lower -match '(^|/)out/' -or $lower -match '(^|/)node_modules/') {
        Add-Finding $rel "generated or local data file must not be committed"
        continue
    }
}

$textPatterns = @(
    @{ Name = "PEM private key"; Pattern = '-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----' },
    @{ Name = "GitHub token"; Pattern = '\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}\b|\bgithub_pat_[A-Za-z0-9_]{20,}\b' },
    @{ Name = "OpenAI-style secret key"; Pattern = '\bsk-(?:proj-|ant-)?[A-Za-z0-9_-]{20,}\b' },
    @{ Name = "AWS access key"; Pattern = '\bAKIA[0-9A-Z]{16}\b' },
    @{ Name = "Slack token"; Pattern = '\bxox[baprs]-[A-Za-z0-9-]{10,}\b' },
    @{ Name = "Baidu / generic bearer token"; Pattern = '"(?:access_token|refresh_token|appSecretKey|apiKeyProtected|appSecretKeyProtected)"\s*:\s*"[A-Za-z0-9._~+/=-]{8,}"' }
)

$jsonSecretPatterns = @(
    @{ Name = "non-empty apiKeyProtected"; Pattern = '"apiKeyProtected"\s*:\s*"[^"]+"' },
    @{ Name = "non-empty appSecretKey"; Pattern = '"appSecretKey"\s*:\s*"[^"]+"' },
    @{ Name = "non-empty appSecretKeyProtected"; Pattern = '"appSecretKeyProtected"\s*:\s*"[^"]+"' },
    @{ Name = "non-empty apiKey"; Pattern = '"apiKey"\s*:\s*"[^"]+"' },
    @{ Name = "non-empty access_token"; Pattern = '"(?:access_token|refresh_token)"\s*:\s*"[^"]+"' }
)

foreach ($rel in $files) {
    if ($rel -eq $selfRel -or $rel -eq $allowedPublicKey) { continue }
    $full = Join-Path $root $rel
    $item = Get-Item -LiteralPath $full -ErrorAction SilentlyContinue
    if (-not $item -or $item.Length -eq 0) { continue }
    if ($item.Length -gt 4MB) { continue }

    # Read as bytes; skip binary files unless they are JSON/config-like.
    $bytes = [System.IO.File]::ReadAllBytes($full)
    $probeLen = [Math]::Min($bytes.Length, 8192)
    $isBinary = $false
    for ($i = 0; $i -lt $probeLen; $i++) {
        if ($bytes[$i] -eq 0) { $isBinary = $true; break }
    }
    if ($isBinary) { continue }

    $scanned++
    $text = [System.Text.Encoding]::UTF8.GetString($bytes)

    foreach ($rule in $textPatterns) {
        if ([regex]::IsMatch($text, $rule.Pattern)) {
            Add-Finding $rel ("matched " + $rule.Name)
        }
    }

    if ($rel -match '\.json$') {
        foreach ($rule in $jsonSecretPatterns) {
            if ([regex]::IsMatch($text, $rule.Pattern)) {
                Add-Finding $rel ("JSON contains " + $rule.Name + " (secrets must stay empty or be stored via DPAPI at runtime)")
            }
        }
    }
}

# The embedded update key must be a public key only, and must exist.
$pubKeyPath = Join-Path $root $allowedPublicKey
if (-not (Test-Path -LiteralPath $pubKeyPath)) {
    Add-Finding $allowedPublicKey "embedded update public key is missing"
} elseif (-not (Select-String -LiteralPath $pubKeyPath -Pattern 'BEGIN PUBLIC KEY' -Quiet)) {
    Add-Finding $allowedPublicKey "embedded update key is not a PUBLIC KEY block"
}

if (-not $Quiet) {
    Write-Host ("[check-secrets] Scanned {0} text files ({1} paths listed)." -f $scanned, $files.Count)
}

if ($findings.Count -gt 0) {
    Write-Host "[check-secrets] FAILED: potential secrets found:" -ForegroundColor Red
    foreach ($f in $findings) { Write-Host ("  - " + $f) -ForegroundColor Red }
    exit 1
}

Write-Host "[check-secrets] OK: no secrets or private keys detected."
exit 0
