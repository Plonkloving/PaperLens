#requires -Version 5.1
<#
.SYNOPSIS
    Builds a signed PaperLens release: full zip, incremental delta zip, manifest.json and manifest.json.sig.

.DESCRIPTION
    Steps:
      1. Publish the app and updater (scripts\publish.ps1) into out\stage\v<Version>.
      2. Pack the staging folder into out\releases\PaperLens-<Version>-win-x64.zip (flat root layout,
         forward-slash entries) and compute its SHA-256.
      3. If a previous full zip is available (default out\releases\PaperLens-<PreviousVersion>-win-x64.zip),
         build an incremental package PaperLens-<Version>-delta-from-<PreviousVersion>.zip that contains only
         changed / new files plus a delete.txt listing files removed since the previous release.
      4. Write out\releases\manifest.json (schemaVersion 1, camelCase, 2-space indent, UTF-8 no BOM, LF)
         and sign it with RSA-PSS-SHA256 (salt length 32) using the release private key, producing
         out\releases\manifest.json.sig.
      5. Verify that the signing key matches the public key embedded in the app
         (src\PaperLens.Core\Resources\Updates\release_public.pem) before signing.

    The private key is never stored in the repository. Default location:
      %USERPROFILE%\.paperlens\keys\release_private.pem

.PARAMETER Version
    Release version (x.y.z). Defaults to <ApplicationDisplayVersion> in src\PaperLens.App\PaperLens.App.csproj.

.PARAMETER PreviousVersion
    Baseline version for the delta package. Default: 1.0.0. Use -SkipDelta to produce a full-only manifest.

.PARAMETER PreviousZip
    Previous full zip used to compute the delta. Default: out\releases\PaperLens-<PreviousVersion>-win-x64.zip.

.PARAMETER OutputDir
    Where release assets and manifest are written. Default: out\releases.

.PARAMETER SigningKey
    Release private key PEM. Default: %USERPROFILE%\.paperlens\keys\release_private.pem.

.PARAMETER Runtime
    Target RID. Default: win-x64.

.PARAMETER ReuseStaging
    Skip publish.ps1 and reuse an existing out\stage\v<Version> folder.

.PARAMETER SkipDelta
    Do not build a delta package (manifest.deltas = []).

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package-release.ps1 -Version 1.1.0 -PreviousVersion 1.0.0
#>
[CmdletBinding()]
param(
    [string]$Version = "",
    [string]$PreviousVersion = "1.0.0",
    [string]$PreviousZip = "",
    [string]$OutputDir = "",
    [string]$SigningKey = "",
    [string]$Runtime = "win-x64",
    [switch]$ReuseStaging,
    [switch]$SkipDelta
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = Split-Path -Parent $PSScriptRoot
$embeddedPubKey = Join-Path $root "src\PaperLens.Core\Resources\Updates\release_public.pem"
$appCsproj = Join-Path $root "src\PaperLens.App\PaperLens.App.csproj"

function Fail([string]$message) {
    Write-Host "[package] ERROR: $message" -ForegroundColor Red
    exit 1
}

function Get-Sha256HexBytes([byte[]]$data) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return ([BitConverter]::ToString($sha.ComputeHash($data)) -replace '-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

function Get-Sha256HexFile([string]$path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($path)
        try {
            return ([BitConverter]::ToString($sha.ComputeHash($stream)) -replace '-', '').ToLowerInvariant()
        } finally {
            $stream.Dispose()
        }
    } finally {
        $sha.Dispose()
    }
}

function Sort-Ordinal([string[]]$items) {
    $copy = [string[]]$items.Clone()
    [Array]::Sort($copy, [System.StringComparer]::Ordinal)
    return $copy
}

function New-ZipPackage {
    param(
        [string]$ZipPath,
        [string]$BaseDir,
        [string[]]$RelativePaths,
        [AllowNull()][string[]]$DeleteList
    )
    if (Test-Path -LiteralPath $ZipPath) { Remove-Item -LiteralPath $ZipPath -Force }
    $stream = [System.IO.File]::Open($ZipPath, [System.IO.FileMode]::CreateNew)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($stream, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($rel in $RelativePaths) {
                $src = Join-Path $BaseDir ($rel -replace '/', '\')
                if (-not (Test-Path -LiteralPath $src)) { throw "File missing while packing: $src" }
                $entry = $archive.CreateEntry($rel, [System.IO.Compression.CompressionLevel]::Optimal)
                try {
                    $entry.LastWriteTime = (Get-Item -LiteralPath $src).LastWriteTime
                } catch { }
                $out = $entry.Open()
                try {
                    $in = [System.IO.File]::OpenRead($src)
                    try { $in.CopyTo($out) } finally { $in.Dispose() }
                } finally {
                    $out.Dispose()
                }
            }
            if ($null -ne $DeleteList) {
                $text = ""
                if ($DeleteList.Count -gt 0) {
                    $text = (($DeleteList -join "`n") + "`n")
                }
                $bytes = (New-Object System.Text.UTF8Encoding($false)).GetBytes($text)
                $entry = $archive.CreateEntry("delete.txt", [System.IO.Compression.CompressionLevel]::Optimal)
                try {
                    $entry.LastWriteTime = [DateTimeOffset]::UtcNow
                } catch { }
                $out = $entry.Open()
                try { $out.Write($bytes, 0, $bytes.Length) } finally { $out.Dispose() }
            }
        } finally {
            $archive.Dispose()
        }
    } finally {
        $stream.Dispose()
    }
}

function Find-OpenSsl {
    $cmd = Get-Command openssl -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $git = Get-Command git -ErrorAction SilentlyContinue
    if ($git) {
        $gitRoot = Split-Path -Parent (Split-Path -Parent $git.Source)
        foreach ($rel in @("usr\bin\openssl.exe", "mingw64\bin\openssl.exe", "bin\openssl.exe")) {
            $candidate = Join-Path $gitRoot $rel
            if (Test-Path -LiteralPath $candidate) { return $candidate }
        }
    }
    $candidates = @(
        (Join-Path $env:ProgramFiles "Git\usr\bin\openssl.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Git\usr\bin\openssl.exe"),
        (Join-Path $env:ProgramFiles "OpenSSL-Win64\bin\openssl.exe")
    )
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { return $candidate }
    }
    return $null
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    if (-not (Test-Path -LiteralPath $appCsproj)) { Fail "App project not found: $appCsproj" }
    $m = Select-String -LiteralPath $appCsproj -Pattern '<ApplicationDisplayVersion>\s*([^<\s]+)\s*</ApplicationDisplayVersion>'
    if (-not $m) { Fail "Cannot read ApplicationDisplayVersion from $appCsproj; pass -Version explicitly." }
    $Version = $m.Matches[0].Groups[1].Value.Trim()
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { Fail "Version must look like x.y.z (got '$Version')." }
$Version = $Version.TrimStart('v', 'V')

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $root "out\releases"
} elseif (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path $root $OutputDir
}
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)

$staging = Join-Path $root ("out\stage\v{0}" -f $Version)
if (-not [string]::IsNullOrWhiteSpace($PreviousVersion)) { $PreviousVersion = $PreviousVersion.TrimStart('v', 'V') }

if ([string]::IsNullOrWhiteSpace($PreviousZip)) {
    $PreviousZip = Join-Path $OutputDir ("PaperLens-{0}-win-x64.zip" -f $PreviousVersion)
} elseif (-not [System.IO.Path]::IsPathRooted($PreviousZip)) {
    $PreviousZip = Join-Path $root $PreviousZip
}
$PreviousZip = [System.IO.Path]::GetFullPath($PreviousZip)

if ([string]::IsNullOrWhiteSpace($SigningKey)) {
    $SigningKey = Join-Path $env:USERPROFILE ".paperlens\keys\release_private.pem"
}
$SigningKey = [System.IO.Path]::GetFullPath($SigningKey)

if (-not $SkipDelta) {
    if ([string]::IsNullOrWhiteSpace($PreviousVersion)) { Fail "PreviousVersion is empty; pass -SkipDelta to build a full-only release." }
    if (-not (Test-Path -LiteralPath $PreviousZip)) { Fail "Previous release zip not found: $PreviousZip (use -PreviousZip or -SkipDelta)." }
    if ($PreviousVersion -eq $Version) { Fail "PreviousVersion equals Version ($Version); cannot build an incremental delta from itself." }
}
if (-not (Test-Path -LiteralPath $SigningKey)) {
    Fail "Signing private key not found: $SigningKey (set PAPERLENS_RELEASE_KEY or pass -SigningKey)."
}
if (-not (Test-Path -LiteralPath $embeddedPubKey)) { Fail "Embedded public key not found: $embeddedPubKey" }

$openssl = Find-OpenSsl
if (-not $openssl) { Fail "openssl was not found (install Git for Windows or OpenSSL, or put openssl on PATH)." }
Write-Host "[package] openssl     : $openssl"

# ------------------------------------------------------------------ 1. publish
if ($ReuseStaging) {
    if (-not (Test-Path -LiteralPath (Join-Path $staging "PaperLens.exe"))) { Fail "-ReuseStaging was set but staging has no PaperLens.exe: $staging" }
    Write-Host "[package] Reusing staging: $staging"
} else {
    $publishScript = Join-Path $PSScriptRoot "publish.ps1"
    if (-not (Test-Path -LiteralPath $publishScript)) { Fail "publish.ps1 not found: $publishScript" }
    $psExe = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
    Write-Host "[package] Publishing v$Version to $staging ..."
    & $psExe -NoProfile -ExecutionPolicy Bypass -File $publishScript -Configuration Release -Runtime $Runtime -Output $staging -Clean
    if ($LASTEXITCODE -ne 0) { Fail "publish.ps1 failed with exit code $LASTEXITCODE" }
}
if (-not (Test-Path -LiteralPath (Join-Path $staging "PaperLens.Updater.exe"))) {
    Fail "Staging is missing PaperLens.Updater.exe: $staging"
}
if (-not (Test-Path -LiteralPath $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null }

# ------------------------------------------------------------------ 2. full zip
Write-Host "[package] Enumerating staging files ..."
$newRelPaths = New-Object System.Collections.Generic.List[string]
foreach ($file in (Get-ChildItem -LiteralPath $staging -Recurse -File)) {
    $rel = $file.FullName.Substring($staging.Length + 1).Replace('\', '/')
    $newRelPaths.Add($rel)
}
$newSorted = Sort-Ordinal $newRelPaths.ToArray()
$fullName = "PaperLens-$Version-win-x64.zip"
$fullZip = Join-Path $OutputDir $fullName
Write-Host ("[package] Packing full package ({0} files) ..." -f $newSorted.Count)
New-ZipPackage -ZipPath $fullZip -BaseDir $staging -RelativePaths $newSorted -DeleteList $null
$fullSize = (Get-Item -LiteralPath $fullZip).Length
$fullSha = Get-Sha256HexFile $fullZip

# ------------------------------------------------------------------ 3. delta zip
$deltaInfo = $null
if (-not $SkipDelta) {
    Write-Host "[package] Indexing previous release $PreviousZip ..."
    $old = @{}
    $prevArchive = [System.IO.Compression.ZipFile]::OpenRead($PreviousZip)
    try {
        foreach ($entry in $prevArchive.Entries) {
            $name = $entry.FullName.Replace('\', '/')
            if ($name.EndsWith('/')) { continue }
            $key = $name.ToLowerInvariant()
            if ($old.ContainsKey($key)) { continue }
            $sha = [System.Security.Cryptography.SHA256]::Create()
            try {
                $s = $entry.Open()
                try { $hash = $sha.ComputeHash($s) } finally { $s.Dispose() }
                $old[$key] = @{ Path = $name; Sha = ([BitConverter]::ToString($hash) -replace '-', '').ToLowerInvariant() }
            } finally { $sha.Dispose() }
        }
    } finally {
        $prevArchive.Dispose()
    }

    $newMap = @{}
    $changed = New-Object System.Collections.Generic.List[string]
    foreach ($rel in $newSorted) {
        $full = Join-Path $staging ($rel -replace '/', '\')
        $sha = Get-Sha256HexFile $full
        $key = $rel.ToLowerInvariant()
        $newMap[$key] = $true
        if (-not $old.ContainsKey($key) -or $old[$key].Sha -ne $sha) {
            $changed.Add($rel)
        }
    }
    $deleted = New-Object System.Collections.Generic.List[string]
    foreach ($key in $old.Keys) {
        if (-not $newMap.ContainsKey($key)) { $deleted.Add($old[$key].Path) }
    }
    $changedSorted = Sort-Ordinal $changed.ToArray()
    $deletedSorted = Sort-Ordinal $deleted.ToArray()

    $deltaName = "PaperLens-$Version-delta-from-$PreviousVersion.zip"
    $deltaZip = Join-Path $OutputDir $deltaName
    Write-Host ("[package] Packing delta package from v{0} ({1} changed/new, {2} deleted) ..." -f $PreviousVersion, $changedSorted.Count, $deletedSorted.Count)
    New-ZipPackage -ZipPath $deltaZip -BaseDir $staging -RelativePaths $changedSorted -DeleteList $deletedSorted
    $deltaSize = (Get-Item -LiteralPath $deltaZip).Length
    $deltaSha = Get-Sha256HexFile $deltaZip
    $deltaInfo = @{
        Name = $deltaName
        Size = $deltaSize
        Sha = $deltaSha
        From = $PreviousVersion
        Changed = $changedSorted.Count
        Deleted = $deletedSorted.Count
    }
}

# ------------------------------------------------------------------ 4. manifest
$publishedAt = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
function ConvertTo-JsonString([string]$value) {
    $encoded = ConvertTo-Json -InputObject $value -Compress
    return $encoded
}
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("{")
$lines.Add('  "schemaVersion": 1,')
$lines.Add(('  "version": {0},' -f (ConvertTo-JsonString $Version)))
$lines.Add(('  "publishedAt": {0},' -f (ConvertTo-JsonString $publishedAt)))
$lines.Add('  "full": {')
$lines.Add(('    "asset": {0},' -f (ConvertTo-JsonString $fullName)))
$lines.Add(('    "size": {0},' -f $fullSize))
$lines.Add(('    "sha256": {0}' -f (ConvertTo-JsonString $fullSha)))
$lines.Add("  },")
if ($null -ne $deltaInfo) {
    $lines.Add('  "deltas": [')
    $lines.Add("    {")
    $lines.Add(('      "fromVersion": {0},' -f (ConvertTo-JsonString $deltaInfo.From)))
    $lines.Add(('      "asset": {0},' -f (ConvertTo-JsonString $deltaInfo.Name)))
    $lines.Add(('      "size": {0},' -f $deltaInfo.Size))
    $lines.Add(('      "sha256": {0}' -f (ConvertTo-JsonString $deltaInfo.Sha)))
    $lines.Add("    }")
    $lines.Add("  ]")
} else {
    $lines.Add('  "deltas": []')
}
$lines.Add("}")
$manifestJson = ($lines -join "`n")
$manifestPath = Join-Path $OutputDir "manifest.json"
[System.IO.File]::WriteAllText($manifestPath, $manifestJson, (New-Object System.Text.UTF8Encoding($false)))
$manifestSha = Get-Sha256HexFile $manifestPath

# ------------------------------------------------------------------ 5. sign + verify key pair
$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("paperlens-pkg-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tmpDir -Force | Out-Null
try {
    $derPriv = Join-Path $tmpDir "priv_pub.der"
    $derEmbedded = Join-Path $tmpDir "embedded_pub.der"
    & $openssl pkey -in $SigningKey -pubout -outform DER -out $derPriv 2>$null
    if ($LASTEXITCODE -ne 0) { Fail "openssl failed to derive the public key from $SigningKey" }
    & $openssl pkey -pubin -in $embeddedPubKey -outform DER -out $derEmbedded 2>$null
    if ($LASTEXITCODE -ne 0) { Fail "openssl failed to read $embeddedPubKey" }
    $fpPriv = (Get-Sha256HexFile $derPriv).Substring(0, 16)
    $fpEmbedded = (Get-Sha256HexFile $derEmbedded).Substring(0, 16)
    if ($fpPriv -ne $fpEmbedded) {
        Fail ("Signing key does not match the embedded public key (key={0}, embedded={1}). Refusing to sign." -f $fpPriv, $fpEmbedded)
    }
    Write-Host "[package] Release key fingerprint: $fpEmbedded"

    $sigPath = Join-Path $OutputDir "manifest.json.sig"
    if (Test-Path -LiteralPath $sigPath) { Remove-Item -LiteralPath $sigPath -Force }
    & $openssl dgst -sha256 -sigopt "rsa_padding_mode:pss" -sigopt "rsa_pss_saltlen:32" -sign $SigningKey -out $sigPath $manifestPath
    if ($LASTEXITCODE -ne 0) { Fail "openssl failed to sign manifest.json (exit $LASTEXITCODE)" }
    if (-not (Test-Path -LiteralPath $sigPath) -or (Get-Item -LiteralPath $sigPath).Length -eq 0) {
        Fail "manifest.json.sig was not produced."
    }
} finally {
    if (Test-Path -LiteralPath $tmpDir) { Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Host ""
Write-Host "[package] Release v$Version ready in $OutputDir"
Write-Host ("[package] Full   : {0} | {1:N0} bytes | sha256 {2}" -f $fullName, $fullSize, $fullSha)
if ($null -ne $deltaInfo) {
    Write-Host ("[package] Delta  : {0} | {1:N0} bytes | sha256 {2}" -f $deltaInfo.Name, $deltaInfo.Size, $deltaInfo.Sha)
    Write-Host ("[package] Delta  : from v{0}, {1} changed/new files, {2} deleted entries" -f $deltaInfo.From, $deltaInfo.Changed, $deltaInfo.Deleted)
} else {
    Write-Host "[package] Delta  : (skipped)"
}
Write-Host ("[package] Manifest: manifest.json | sha256 {0}" -f $manifestSha)
Write-Host ("[package] Sig    : manifest.json.sig | {0} bytes" -f (Get-Item -LiteralPath (Join-Path $OutputDir "manifest.json.sig")).Length)
Write-Host "[package] Next   : powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish-github.ps1 -Version $Version"
exit 0
