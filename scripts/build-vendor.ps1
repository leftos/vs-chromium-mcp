#requires -Version 7
# Builds the VsChromium.Server.exe that VsChromiumMcp.Daemon runs. The submodule stays untouched: its commit is
# exported to vendor-build/source, the patches in patches/vs-chromium are applied there in name order, and the
# server is published from there to vendor-build/publish/win-x64. A marker beside the output records the commit
# and the patches it was built from.
#
# Usage:
#   ./scripts/build-vendor.ps1               # always builds
#   ./scripts/build-vendor.ps1 -OnlyWhenStale # builds when the marker differs, or it or the exe is missing
[CmdletBinding()]
param(
    [switch]$OnlyWhenStale
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot   = Split-Path -Parent $PSScriptRoot
$vendor     = Join-Path $repoRoot 'vendor\vs-chromium'
$patchDir   = Join-Path $repoRoot 'patches\vs-chromium'
$buildDir   = Join-Path $repoRoot 'vendor-build'
$sourceDir  = Join-Path $buildDir 'source'
$publishDir = Join-Path $buildDir 'publish\win-x64'
$serverExe  = Join-Path $publishDir 'VsChromium.Server.exe'
$markerFile = Join-Path $buildDir 'built-from.txt'

function Get-PatchHash([System.IO.FileInfo[]]$patches) {
    # Each file is hashed by itself, so that a line moved from one patch to the next one changes the result.
    $list = $patches | ForEach-Object { "$($_.Name) $((Get-FileHash $_.FullName -Algorithm SHA256).Hash)" }
    $bytes = [System.Text.Encoding]::UTF8.GetBytes(($list -join "`n"))
    [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($bytes))
}

function Export-Source([string]$commit) {
    if (Test-Path $sourceDir) { Remove-Item $sourceDir -Recurse -Force }
    $null = New-Item -ItemType Directory -Force $buildDir
    $archive = Join-Path $buildDir 'source.zip'
    # The settings of this machine must not change the line endings, which the patches have to match.
    & git -c core.autocrlf=false -c core.attributesFile= -C $vendor archive --format=zip -o $archive $commit
    if ($LASTEXITCODE -ne 0) { throw "exporting $commit of $vendor failed" }
    [System.IO.Compression.ZipFile]::ExtractToDirectory($archive, $sourceDir)
    Remove-Item $archive
}

function Invoke-Patch([System.IO.FileInfo]$patch) {
    # Without the ceiling, git would find this repository and use its line ending rules for the exported files.
    $ceiling = $env:GIT_CEILING_DIRECTORIES
    $env:GIT_CEILING_DIRECTORIES = $repoRoot.Replace('\', '/')
    try {
        & git -c core.autocrlf=false -c core.attributesFile= -C $sourceDir apply --whitespace=nowarn $patch.FullName
        if ($LASTEXITCODE -ne 0) { throw "applying $($patch.Name) to $sourceDir failed" }
    } finally {
        $env:GIT_CEILING_DIRECTORIES = $ceiling
    }
}

if (-not (Test-Path (Join-Path $vendor 'src\Server\Server.csproj'))) {
    throw "vendor submodule not initialized. Run: git submodule update --init"
}
$commit = & git -C $vendor rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw "cannot read the commit of $vendor" }
$patches = @(Get-ChildItem $patchDir -Filter '*.patch' -ErrorAction SilentlyContinue | Sort-Object Name)
$marker = "commit $commit`npatches $(Get-PatchHash $patches)`n"

if ($OnlyWhenStale -and (Test-Path $serverExe) -and (Test-Path $markerFile) -and [System.IO.File]::ReadAllText($markerFile) -ceq $marker) {
    Write-Host "[build-vendor] up to date: $commit with $($patches.Count) patches"
    return
}

if (Test-Path $markerFile) { Remove-Item $markerFile }
Write-Host "[build-vendor] exporting $commit"
Export-Source $commit
foreach ($patch in $patches) {
    Write-Host "[build-vendor] applying $($patch.Name)"
    Invoke-Patch $patch
}

Write-Host "[build-vendor] publishing the server (Release, win-x64)"
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
$project = Join-Path $sourceDir 'src\Server\Server.csproj'
& dotnet publish $project -c Release -r win-x64 "-p:PublishDir=$($publishDir.Replace('\', '/'))/"
if ($LASTEXITCODE -ne 0) { throw "server publish failed" }
if (-not (Test-Path $serverExe)) { throw "missing build output: $serverExe" }

[System.IO.File]::WriteAllText($markerFile, $marker)
Write-Host "[build-vendor] OK. $serverExe from $commit with $($patches.Count) patches"
