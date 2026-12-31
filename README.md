# vs-chromium-mcp

A Model Context Protocol server for Claude Code (and any other MCP client) on Windows. It gives them the indexed code search of Google's [vs-chromium](https://github.com/chromium/vs-chromium): text and file name search under a folder, in milliseconds.

One project file can cover a whole tree of repos, such as a folder that holds all your checkouts and their worktrees. Each search names the folder it covers, and answers only with files under it.

## Architecture

```
Claude Code  -stdio->  VsChromiumMcp.exe  -named pipe->  VsChromiumMcp.Daemon.exe  -JSON-RPC over stdio->  VsChromium.Server.exe
 (per session)          (per session)                     (one per user, stays up)                          (stopped when idle)
```

- **`VsChromiumMcp.exe`** is the MCP server of one session. It sends each tool call to the daemon over a pipe connection of its own.
- **`VsChromiumMcp.Daemon.exe`** owns the indexer. The first tool call starts it, and it stays up when Claude restarts. It reads the matching lines of a text search from disk.
- **`VsChromium.Server.exe`** is the vs-chromium indexer. The daemon starts it for a call and stops it after 30 minutes with no call. It keeps a cache of the index, so the next start is faster.

## Requirements

- Windows 10 / 11
- .NET 10 SDK and git, to build
- PowerShell 7 or newer, for the scripts
- Claude Code CLI on PATH, for `scripts/install.ps1`

## Build

```powershell
git clone <this-repo> X:\dev\vs-chromium-mcp
cd X:\dev\vs-chromium-mcp
git submodule update --init

pwsh scripts/build.ps1
```

`build.ps1` builds the indexer when it is out of date, then the solution.

## Install (register with Claude Code at user scope)

```powershell
pwsh scripts/install.ps1
claude mcp list              # should show "vs-chromium ... Connected"
pwsh scripts/install.ps1 -Force       # register again over an existing entry
pwsh scripts/install.ps1 -Uninstall   # unregister and delete the installed copy
```

`install.ps1` builds and registers a copy in `%LOCALAPPDATA%\VsChromiumMcp\app`. Claude never runs the server from the repo's `bin` folders, which builds overwrite and build-output cleaners delete. Run it again after every change to take the change live.

It first copies the new files beside the installed ones. Then it stops the programs running from the installed copy and swaps the folders by renaming them. A failure on the way leaves the installed copy and its registration as they were.

## The project file

A folder is indexed when it, or a folder above it, holds a `vs-chromium-project.txt`. The outermost such folder is the root. You write this file; the daemon never does.

One file at the top of a tree covers every repo below it. A sample for such a tree:

```
# Not indexed at all.
[SourceExplorer.ignore]
.git/
node_modules/
bin/
obj/
.env
.env.*
*.pem
*.key
*.pfx
*.p12
*.ppk
id_rsa*
id_ed25519*
.credentials.json
.dev.vars
.npmrc
.netrc
.pypirc
*.jks
*.keystore
appsettings.Local.json

# Listed by name, but their text is not searched.
[SearchableFiles.ignore]
*.exe
*.dll
*.pdb
*.png
*.jpg

# Whose text is searched.
[SearchableFiles.include]
*
```

Without a `[SearchableFiles.include]` section no file's text is searched.

The daemon never lists or searches files with secrets names, which are the names in the sample from `.env` to `appsettings.Local.json`. Exclude them in the file as well, so the indexer does not load them.

## Tools exposed

| Tool | Purpose |
|------|---------|
| `vs_chromium_search_text(pattern, folder, file_filter, match_case, whole_word, regex, max_results)` | Searches the text of the indexed files under a folder, or in one file. Answers with each file's path, then `line:column: text`. |
| `vs_chromium_search_files(pattern, folder, match_case, regex, max_results)` | Finds indexed files under a folder by name. Answers with one absolute path per line. |
| `vs_chromium_ensure_indexed(path)` | Registers the root that covers a folder, and waits up to 30 s for its index. |
| `vs_chromium_remove_indexed(path)` | Stops indexing a root. Deletes no files. |
| `vs_chromium_status` | Shows whether the index is ready, when it was last updated, the roots and the log file. |

`folder` is required: an absolute Windows path under a root. `file_filter` takes file name globs separated by `;`, with `-` in front to leave out, and no paths. A `regex` uses .NET syntax without backtracking.

A search waits up to 30 s for the index to be ready, then tells the caller to use `rg`.

The index lags behind the disk. A new, deleted or renamed file can take up to 30 s to reach it, so use `rg` for files written just now. The lines of a text search come from disk, so their numbers are right for the files it finds.

## State on disk

All under `%LOCALAPPDATA%\VsChromiumMcp\`:

- `projects.json`: the registered roots
- `cache\`: the indexer's cache of the index
- `logs\daemon-YYYYMMDD.log`: what the daemon and the indexer did, named for the day the daemon started
- `daemon.pid`: the process id of the running daemon
- `app\`: the installed copy

Set `VSCHROMIUM_MCP_HOME` to another folder to keep all of this there, except the installed copy. Programs with that setting use a daemon of their own.

## Project layout

```
src/
  VsChromiumMcp/             stdio MCP server (ModelContextProtocol SDK)
  VsChromiumMcp.Daemon/      the daemon: named pipe server
  VsChromiumMcp.Index/       owns the indexer and answers searches
  VsChromiumMcp.Shared/      pipe protocol types, paths
tests/
  VsChromiumMcp.Tests/       the test project
  Install.Tests.ps1          tests of install.ps1
patches/
  vs-chromium/               patches applied to a copy of the indexer's source
vendor/
  vs-chromium/               submodule, pinned to v0.10.1
scripts/
  build-vendor.ps1           build the indexer into vendor-build/
  build.ps1                  build everything
  install.ps1                install and register with Claude Code
```

## Tests

```powershell
pwsh scripts/build.ps1
dotnet test --project tests/VsChromiumMcp.Tests/VsChromiumMcp.Tests.csproj -c Release
pwsh tests/Install.Tests.ps1
```

## Vendor build notes

The submodule stays unmodified. `build-vendor.ps1` exports its commit to `vendor-build/source`, applies the patches in `patches/vs-chromium` there, and publishes the server to `vendor-build/publish/win-x64`. It builds again when the commit or a patch changes, or the output is missing.

The patches keep file changes from being lost. In the upstream server, a batch of changes that waits in its queue is replaced by the next batch, and a new file whose write is reported before its creation is never added. Check the patches again at each upgrade of vs-chromium.

## License

This wrapper is MIT-licensed (see [LICENSE](LICENSE)). vs-chromium itself, vendored as a submodule, is BSD-licensed by Google.
