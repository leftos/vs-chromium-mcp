#requires -Version 7
# Tests the copy, stop and swap steps of scripts/install.ps1 on scratch folders. Throws on the first failure.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts\install.ps1')

$exes = 'VsChromiumMcp.exe', 'VsChromiumMcp.Daemon.exe', 'server\VsChromium.Server.exe'
$started = [System.Collections.Generic.List[System.Diagnostics.Process]]::new()

function Assert-Equal($expected, $actual, [string]$what) {
    if ("$expected" -cne "$actual") { throw "${what}: expected '$expected', got '$actual'" }
}

function Assert-Throws([scriptblock]$action, [string]$pattern) {
    try {
        & $action
    } catch {
        if ($_.Exception.Message -notmatch $pattern) { throw "expected an error like '$pattern', got: $($_.Exception.Message)" }
        return
    }
    throw "expected an error like '$pattern', got none"
}

# A folder with the three programs, each a copy of cmd.exe, and a file that names the version.
function New-Programs([string]$dir, [string]$version) {
    foreach ($exe in $exes) {
        $path = Join-Path $dir $exe
        $null = New-Item -ItemType Directory -Force (Split-Path $path)
        Copy-Item $env:ComSpec $path
    }
    Set-Content (Join-Path $dir 'version.txt') $version
}

function Get-Version([string]$dir) {
    Get-Content (Join-Path $dir 'version.txt')
}

# It runs until its input is closed or it is stopped.
function Start-Program([string]$path) {
    $info = [System.Diagnostics.ProcessStartInfo]::new($path)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $process = [System.Diagnostics.Process]::Start($info)
    $started.Add($process)
    $process
}

$tests = [ordered]@{
    'the new files replace the old ones, and their processes are stopped' = {
        New-Programs $app 'old'
        New-Programs "$root\build\main" 'new'
        New-Programs "$root\elsewhere" 'other'
        $running = @($exes | ForEach-Object { Start-Program (Join-Path $app $_) })
        $other = Start-Program "$root\elsewhere\VsChromiumMcp.exe"

        Copy-Build @(@{ From = "$root\build\main"; To = '.' }, @{ From = "$root\build\main\server"; To = 'server' }) $new
        Assert-Equal 'old' (Get-Version $app) 'the installed version before the swap'
        Stop-InstalledProcess $app
        Switch-Folder $app $new $old

        foreach ($process in $running) { Assert-Equal $true $process.HasExited "process $($process.Id) has exited" }
        Assert-Equal $false $other.HasExited 'the process of another folder has exited'
        Assert-Equal 'new' (Get-Version $app) 'the installed version'
        Assert-Equal $false (Test-Path $new) 'app.new exists'
        Assert-Equal $false (Test-Path $old) 'app.old exists'
    }
    'a first install needs no old folder' = {
        New-Programs $new 'new'
        Switch-Folder $app $new $old
        Assert-Equal 'new' (Get-Version $app) 'the installed version'
    }
    'a build without one of the programs is refused' = {
        New-Programs $app 'old'
        New-Programs "$root\build" 'new'
        Remove-Item "$root\build\server\VsChromium.Server.exe"
        Assert-Throws { Copy-Build @(@{ From = "$root\build"; To = '.' }) $new } 'the build has no server\\VsChromium\.Server\.exe'
        Assert-Throws { Copy-Build @(@{ From = "$root\none"; To = '.' }) $new } 'Build output missing'
        Assert-Equal 'old' (Get-Version $app) 'the installed version'
    }
    'a new folder that cannot be renamed brings the old one back' = {
        New-Programs $app 'old'
        New-Programs $new 'new'
        $held = [System.IO.File]::Open("$new\version.txt", 'Open', 'Read', 'Read')
        try {
            Assert-Throws { Switch-Folder $app $new $old } 'denied|used by another process'
        } finally {
            $held.Dispose()
        }
        Assert-Equal 'old' (Get-Version $app) 'the installed version'
        Assert-Equal $false (Test-Path $old) 'app.old exists'
    }
    'an installed folder in use stays as it is' = {
        New-Programs $app 'old'
        New-Programs $new 'new'
        $held = [System.IO.File]::Open("$app\version.txt", 'Open', 'Read', 'Read')
        try {
            Assert-Throws { Switch-Folder $app $new $old } 'denied|used by another process'
        } finally {
            $held.Dispose()
        }
        Assert-Equal 'old' (Get-Version $app) 'the installed version'
    }
    'an old folder that cannot be deleted is only a warning' = {
        New-Programs $app 'old'
        New-Programs $new 'new'
        function Remove-Item { throw 'it is in use' }
        $warnings = @(Switch-Folder $app $new $old 3>&1)
        Assert-Equal 1 $warnings.Count 'the number of warnings'
        if ("$($warnings[0])" -notmatch 'app\.old could not be deleted.*it is in use') { throw "unexpected warning: $($warnings[0])" }
        Assert-Equal 'new' (Get-Version $app) 'the installed version'
    }
    'a process whose path cannot be read stops the install' = {
        function Get-Process { [pscustomobject]@{ Name = 'VsChromiumMcp'; Id = 4711; Path = $null } }
        $expected = 'cannot tell where VsChromiumMcp \(4711\) runs from; close it, or run this from an elevated shell'
        Assert-Throws { Stop-InstalledProcess $app } $expected
    }
}

foreach ($name in $tests.Keys) {
    $root = Join-Path ([System.IO.Path]::GetTempPath()) "vs-chromium-mcp-install-$([guid]::NewGuid().ToString('N'))"
    $app = "$root\app"
    $new = "$root\app.new"
    $old = "$root\app.old"
    $null = New-Item -ItemType Directory $root
    try {
        & $tests[$name]
        Write-Host "passed: $name"
    } catch {
        throw "FAILED: ${name}: $($_.Exception.Message) $($_.ScriptStackTrace)"
    } finally {
        foreach ($process in $started) {
            $process.Kill()
            $process.WaitForExit()
        }
        $started.Clear()
        Remove-Item $root -Recurse -Force
    }
}
Write-Host "all $($tests.Count) tests passed"
