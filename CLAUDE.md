# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

An MCP server (Windows-only) that wraps Google's vs-chromium indexer and gives MCP clients (Claude Code etc.) its indexed text and file name search. vs-chromium is a git submodule at `vendor/vs-chromium`, pinned to v0.10.1 and **never modified**. The build patches an exported copy of it.

## Build / install / run

All scripts need PowerShell 7+ (`pwsh`), can be run again safely, and live in `scripts/`. The build needs only the .NET 10 SDK and git.

```powershell
git submodule update --init        # one-time after clone
pwsh scripts/build.ps1             # build the indexer when out of date, then the solution
pwsh scripts/install.ps1           # build, swap into %LOCALAPPDATA%\VsChromiumMcp\app, register that copy at user scope
pwsh scripts/install.ps1 -Uninstall
```

Claude runs the installed copy, never the repo's `bin` output (a daily clean of build folders on D:\ deletes it). A change goes live only after `install.ps1` runs again.

`scripts/build-vendor.ps1` alone always rebuilds the indexer. With `-OnlyWhenStale`, as `build.ps1` calls it, it rebuilds when the submodule's commit or a patch differs from what is recorded beside the output, or the output is missing.

Tests run after `scripts/build.ps1`, since they start the built programs and the patched server:

```powershell
dotnet test --project tests/VsChromiumMcp.Tests/VsChromiumMcp.Tests.csproj -c Release
pwsh tests/Install.Tests.ps1       # the copy, stop and swap steps of install.ps1
```

The solution is `VsChromiumMcp.slnx` (XML), not `.sln`. A daemon or client run from the repo's output finds the daemon and the indexer by looking for that file above itself.

`VSCHROMIUM_MCP_HOME` moves the daemon's state to another folder, with a pipe and a daemon of its own. Use it to try a build beside the installed one.

## Architecture

```
Claude Code  -stdio->  VsChromiumMcp.exe  -named pipe->  VsChromiumMcp.Daemon.exe  -JSON-RPC over stdio->  VsChromium.Server.exe
 (per session)          (per session)                     (one per user, stays up)                          (child, stopped when idle)
```

- **`src/VsChromiumMcp/`**: the stdio MCP server. `Tools.cs` declares the tools. `DaemonClient` makes one pipe connection per call. `DaemonBootstrap` connects, and starts the daemon with `cmd /c start /b` when none answers.
- **`src/VsChromiumMcp.Daemon/`**: `Program.cs` holds a per-user mutex so only one runs. `PipeServer` reads one request and writes one answer per connection, and cancels a call whose client closed the pipe. `RequestHandler` routes the request.
- **`src/VsChromiumMcp.Index/`**: `IndexHost` owns the indexer process. `IndexReadiness` is its Ready state, `JsonRpcConnection` its protocol, `IndexedRoots` and `RootRegistry` the roots, `SearchService` the searches.

  It compiles the server's `Protocol/Generated/Protocol.g.cs` from the submodule by link, so no protocol type is written by hand.
- **`src/VsChromiumMcp.Shared/`**: the pipe protocol (`PipeProtocol.cs`, `SearchRequests.cs`) and the paths and names (`Paths.cs`).

### Why this shape

- **An unmodified submodule plus patches**, not a fork: the build stays one `dotnet publish`, and each change to upstream is a file to read.
- **A daemon that stays up**: an MCP server is started for each session, and would index from nothing each time.
- **Named pipes between MCP and daemon**: any later MCP process can reach the daemon, with no port to clash over.
- **The daemon finds the lines**: the index only names the files of a text search. `LineSearch` reads them from disk, so line numbers are right when the index lags.

### Key cross-file flows

**One owner of the indexer.** `IndexHost` alone admits calls and starts, stops and talks to the server. A search is a *unit*: its requests run one at a time, in arrival order, and it is run again when files changed under it.

**One Ready bit.** `IndexReadiness` turns it on and off from the server's notifications, read by one loop in order. A search waits for it on the state change, never by polling, and fails after 30 s with the reason. The server's "idle" status does not mean the index is current.

**Life of the indexer.** It starts on the first call with all roots. It stops after 30 minutes with no call, restarts when the roots change or Ready stays off for 2 minutes while a call waits, and counts as failed after repeated unasked exits.

**Roots.** `projects.json` lists them. `vs_chromium_ensure_indexed` registers the outermost folder above the path that holds `vs-chromium-project.txt`, and the daemon never writes that file. A root covers many repos.

**Searches.** Every search names a required `folder` under a root and shows only files under it. Files with secrets names (`SecretNames.Patterns`) are dropped from every answer. A text search also leaves out a link that leads to one.

A new, deleted or renamed file can take up to 30 s to reach the index, and each answer says so.

**Line and column numbers** are 1-based, and a match never crosses a line.

**Daemon state on disk** (`%LOCALAPPDATA%\VsChromiumMcp\`, or `VSCHROMIUM_MCP_HOME`):
- `projects.json`: the registered roots
- `cache\`: the indexer's cache
- `daemon.pid`: the running daemon
- `logs\daemon-YYYYMMDD.log`: the daemon's log, with the indexer's standard error

## Critical constraints

- **MCP stdout is protocol; logs go to stderr.** `src/VsChromiumMcp/Program.cs` sets `LogToStandardErrorThreshold = LogLevel.Trace`. Never `Console.WriteLine` from the MCP process: it corrupts the JSON-RPC stream.
- **Every project targets `net10.0-windows`.** Don't switch to `net10.0`.
- **Never edit or commit inside `vendor/vs-chromium`.** A change to the server is a patch in `patches/vs-chromium`.
- **Both patches are needed**: without them the server loses file changes and searches miss files without saying so. Check them again at each upgrade.
  - `0001-keep-waiting-changes.patch`: the server's queue keeps one waiting task per id, so a batch of file changes that waits is replaced by the next. The patch keeps them all; `LostChangesTests` covers it.
  - `0002-created-after-changed.patch`: names and writes come from separate watchers, so a new file's "changed" can be read before its "created". The server merged the two into "changed" and never added the file; `ChangeOrderTests` covers it.
- **Patch files keep their own line endings** (`.gitattributes`, `prek.toml`).
- **Detached daemon spawn is `cmd /c start /b`**: known brittle (dies if the desktop session ends abnormally). An open Linear issue in team VSCM; if you change spawn semantics, update this line too.

## Plan workflow (project-specific)

The plan lives in Linear: every task is a Linear issue in team VSCM, grouped into projects worked in order (the `vs-chromium-mcp-nextup` profile names the order). `docs/plans/MAIN.md` is a generated snapshot of it, never edited by hand: change Linear, then regenerate it. A steer or finding mid-task gets an **add** first, before any reply in prose. The operations (**add**, **land**, **triage** and the rest) are in `~/.claude/docs/plan-operations.md`.

## Conventions specific to this repo

- C# style follows global CLAUDE.md (file-scoped namespaces, `var`, braces always, `static` where possible).
- The daemon logs with its own `Log` (`Daemon/Log.cs`), not `Console` or `ILogger`. The index library takes a log action. There is no DI container in either.
- All calls to the indexer go through `IndexHost.RunUnitAsync` and the `IndexUnitClient` it hands over. Don't bypass it. A unit can run again, so it must have no side effect.
- The pipe carries one JSON line each way per connection (UTF-8, no BOM, `PipeJson.Options`). Both sides assume one message per line.
