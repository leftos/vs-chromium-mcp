#requires -Version 7
# Installs VsChromiumMcp into %LOCALAPPDATA%\VsChromiumMcp\app and registers it with Claude Code at user scope.
#
# The server runs from that installed copy, never from the repo's bin folders: those are build output, which
# clean-builds and every rebuild may delete or overwrite while Claude sessions hold the exe open.
#
# The new files are copied beside the installed ones first, and take their place by a rename, so a failure on the
# way leaves the installed copy and its registration as they were.
#
# Usage:
#   ./scripts/install.ps1             # build, copy into the install folder, register
#   ./scripts/install.ps1 -Force      # the same, re-registering an existing entry
#   ./scripts/install.ps1 -Uninstall  # unregister and delete the install folder
#   . ./scripts/install.ps1           # only define the functions, for tests/Install.Tests.ps1
[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$Uninstall
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Copy-Build([hashtable[]]$copies, [string]$newDir) {
    # Each copy has the folder it comes From and the folder it goes To, relative to the new folder.
    foreach ($copy in $copies) {
        if (-not (Test-Path $copy.From)) { throw "Build output missing: $($copy.From). Run scripts/build.ps1 and check its output." }
    }
    if (Test-Path $newDir) { Remove-Item $newDir -Recurse -Force }
    foreach ($copy in $copies) {
        $target = Join-Path $newDir $copy.To
        $null = New-Item -ItemType Directory -Force $target
        Copy-Item (Join-Path $copy.From '*') $target -Recurse -Force
    }
    foreach ($exe in 'VsChromiumMcp.exe', 'VsChromiumMcp.Daemon.exe', 'server\VsChromium.Server.exe') {
        if (-not (Test-Path (Join-Path $newDir $exe))) { throw "the build has no $exe, so nothing was installed; see $newDir" }
    }
}

function Get-InstalledProcess([string]$name, [string]$dir) {
    $prefix = $dir + '\'
    foreach ($process in @(Get-Process $name -ErrorAction SilentlyContinue)) {
        $path = $process.Path
        if (-not $path) {
            # A process that has just exited has no path either, and is gone when asked for again.
            if (-not (Get-Process -Id $process.Id -ErrorAction SilentlyContinue)) { continue }
            throw "cannot tell where $($process.Name) ($($process.Id)) runs from; close it, or run this from an elevated shell"
        }
        if ($path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { $process }
    }
}

function Stop-InstalledProcess([string]$dir) {
    # These outlive Claude sessions and lock the files being replaced. A client starts the daemon and the daemon
    # starts the indexer, so each is stopped before what it would start again. A call under way can still start one
    # between two steps, hence the passes until none is found.
    $names = 'VsChromiumMcp', 'VsChromiumMcp.Daemon', 'VsChromium.Server'
    for ($pass = 1; $pass -le 10; $pass++) {
        $found = $false
        foreach ($name in $names) {
            foreach ($process in @(Get-InstalledProcess $name $dir)) {
                $found = $true
                Write-Host "[install] stopping $($process.Name) ($($process.Id))"
                # One that has exited by itself in the meantime is what is wanted; the next pass reports any other.
                Stop-Process -InputObject $process -Force -ErrorAction SilentlyContinue
                $process.WaitForExit(10000) | Out-Null
            }
        }
        if (-not $found) { return }
    }
    $left = @($names | ForEach-Object { Get-InstalledProcess $_ $dir } | ForEach-Object { "$($_.Name) ($($_.Id))" })
    if ($left.Count -gt 0) { throw "still running from ${dir}: $($left -join ', '). Stop them and run this again." }
}

function Switch-Folder([string]$dir, [string]$newDir, [string]$oldDir) {
    if (Test-Path $oldDir) { Remove-Item $oldDir -Recurse -Force }
    $hasOld = Test-Path $dir
    if ($hasOld) { [System.IO.Directory]::Move($dir, $oldDir) }
    try {
        [System.IO.Directory]::Move($newDir, $dir)
    } catch {
        if ($hasOld) { [System.IO.Directory]::Move($oldDir, $dir) }
        throw
    }
    if ($hasOld) {
        try {
            Remove-Item $oldDir -Recurse -Force
        } catch {
            Write-Warning "[install] $oldDir could not be deleted, and the next install tries again: $($_.Exception.Message)"
        }
    }
}

if ($MyInvocation.InvocationName -eq '.') { return }

$repoRoot   = Split-Path -Parent $PSScriptRoot
$installDir = Join-Path $env:LOCALAPPDATA 'VsChromiumMcp\app'
$newDir     = "$installDir.new"
$oldDir     = "$installDir.old"
$mcpExe     = Join-Path $installDir 'VsChromiumMcp.exe'
$serverName = 'vs-chromium'

$copies = @(
    @{ From = Join-Path $repoRoot 'src\VsChromiumMcp\bin\Release\net10.0-windows'; To = '.' },
    @{ From = Join-Path $repoRoot 'src\VsChromiumMcp.Daemon\bin\Release\net10.0-windows'; To = '.' },
    @{ From = Join-Path $repoRoot 'vendor-build\publish\win-x64'; To = 'server' }
)

if (-not (Get-Command claude -ErrorAction SilentlyContinue)) {
    throw "claude CLI not found on PATH. Install Claude Code first: https://claude.com/claude-code"
}

if ($Uninstall) {
    Write-Host "[install] removing existing $serverName registration (if any)"
    & claude mcp remove $serverName --scope user 2>&1 | Out-Null
    Stop-InstalledProcess $installDir
    foreach ($dir in $installDir, $newDir, $oldDir) {
        if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    }
    Write-Host "[install] uninstalled"
    return
}

Write-Host "[install] building"
& (Join-Path $PSScriptRoot 'build.ps1')

Copy-Build $copies $newDir
Stop-InstalledProcess $installDir
Switch-Folder $installDir $newDir $oldDir
Write-Host "[install] copied the build into $installDir"

$registered = (& claude mcp get $serverName 2>&1 | Out-String) -match [regex]::Escape($mcpExe)
if ($Force -or -not $registered) {
    & claude mcp remove $serverName --scope user 2>&1 | Out-Null
    Write-Host "[install] registering $serverName at user scope -> $mcpExe"
    & claude mcp add $serverName --scope user -- $mcpExe
    if ($LASTEXITCODE -ne 0) { throw "claude mcp add failed" }
}

Write-Host ""
Write-Host "[install] OK. Restart Claude sessions to pick it up; verify with: claude mcp list"
