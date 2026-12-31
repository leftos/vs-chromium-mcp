# Port to vs-chromium 0.10.1: design

Issue: VSCM-14 (Port to vs-chromium 0.10.1 and fix the wrapper review's findings). It carries the review findings and the owner's rulings.

## Shape

~~~
Claude Code  -stdio->  VsChromiumMcp.exe  -named pipe->  VsChromiumMcp.Daemon.exe  -JSON-RPC over stdio->  VsChromium.Server.exe
 (per session)          (per session)                     (one per user, stays up)                          (child, stopped when idle)
~~~

Owner rulings:
- One config file covers a whole tree of repos (on the owner's machine, X:\dev with about 45 repos and 44 worktrees). Worktrees are indexed.
- Every search names the folder it covers, and sees only files under it.
- The index stays under 4 GB of memory. Measured with 0.10.1: 223,000 searchable files, 2.9 GB of text, 3.1 GB private, full index in 4.5 s, start from the index cache in 1.7 s, folder-scoped search 6 to 20 ms.

## Facts about the 0.10.1 server, checked against its source

- Started as "VsChromium.Server.exe --jsonrpc --cache-dir {dir}". JSON-RPC 2.0 with Content-Length framing. It exits when its standard input closes. First request: server/initialize with protocolVersion 1; a mismatch is only logged by the server, so the daemon compares the returned version and refuses a difference.
- files/register takes an absolute path of a file or folder. Its response only means "queued", and a path with no project also succeeds. The scan and load it causes can be reported before its response.
- search/code and search/paths share one cancellation: any new search of either kind cancels the one running, with error -32800.
- On a file watcher overflow the server drops changes and sends status "yield". It restarts its watcher by itself after about 4 s and rescans. index/resume is not needed.
- Status "idle" does not mean the index is current: a cold start sends busy, idle, busy, idle, and the first idle comes while the index is empty. stateChanged is sent from another thread than scan* and loaded, so it interleaves with them. "busy" hides "yield" while work runs.
- index/loaded with fromCache true means the cached index is in use and unverified. A second one follows only if verification succeeds. index/loaded can carry an error. A failed scan sends index/scanFinished with an error and no index/loaded.
- A load that takes over 5 s publishes a partial index on the way (index/loadingProgress).
- Edits reach the index after 0.5 s of quiet, 5 s at most. Creates, deletes and renames take 1 s of quiet, 30 s at most. Changes in excluded folders also break the quiet.
- hitCount is capped near maxResults and can exceed it a little, with nothing saying it was cut.
- "*" in the text is a wildcard also when regex is false, there is no escape, and the text "**" gives an internal error. A regex is .NET non-backtracking syntax. Non-regex text under 2 characters is refused with -32001, whose message is meant for the user.
- filePathPattern on search/code: "/a/b/" limits to that folder of the root, in any letter case. "/a/**/*.md" matches at any depth, directly in a included. For the root itself "/" matches nothing, and "**/*.md" is the form that matches at any depth. ";" joins patterns with no spaces allowed, "-" in front excludes, quotes make a name exact. A trailing "**" is a plain "*". "{", "}" and "?" are literal. The pattern applies under every registered root.
- search/paths ignores filePathPattern; its text is parsed as the same pattern language.
- files/extracts reads the index as it is at that moment, not as it was at the search. An unknown file gives an empty list with no error.
- A child started while another one still runs on the same cache folder gets the cache read-only for its whole life.

## Client (VsChromiumMcp.exe)

- One pipe connection per tool call: connect, one request line, one response line, close. No cached connection, so no answer can reach the wrong call. Cancelling a call closes its pipe.
- Failures reach the agent as an McpException with the daemon's message, never the SDK's generic text.
- The daemon's pipe has an ACL for the current user's SID only. PipeOptions.CurrentUserOnly is not used: it also compares elevation, so an elevated session's daemon would lock out the others.

## Daemon

**One owner.** IndexHost owns the child process and is the only code that admits a call, starts, stops or talks to the child. Process states: Stopped, Running, Failed.

**One reader.** The child's standard output is read by one loop that handles responses and notifications strictly in the order read. It feeds a small state machine, IndexReadiness, which has no I/O and is tested on its own. The JSON-RPC client is our own small class, since a general library completes responses on other threads and loses that order.

**One Ready bit.** It turns on only at an index/loaded that has no error and no fromCache, whose treeVersion equals the newVersion of the last scanFinished without an error, when a scanStarted has been read since the last "yield", and the last status other than "busy" is not "yield" or "paused". When the tree version is new, tree/get must also list every expected root before calls are admitted. It turns off at scanStarted, loading, loadingProgress, any error, "yield", "paused", or the child's exit.

**Admission.**
- A search waits for Ready, on the state change and never by polling, up to its deadline of 30 s. After that it fails with "The index is not ready (reason); use rg for now".
- A unit is the requests of one search: the search itself, and tree/directoryDetails when it found nothing. It resolves the folder against the roots the running child was started with. Units run one at a time, in arrival order. The slot is held until the last response has been read, also when the caller has gone; a cancelled caller's unit is ended with $/cancelRequest and its responses awaited.
- When index/loading was read between a unit's first request and its last response, the unit is run again once Ready is on, at most twice. After that the answer goes out with a line saying files changed during the search, unless a loadingProgress was read, in which case it goes on waiting until the deadline.
- One rule for every other interruption (a -32800 the caller did not ask for, a child exit): the unit goes back in the queue until its deadline. A unit running when the child crashed is sent again only once, then fails with "this search crashed the indexer".

**Start and stop.**
- The child starts on the first call and always with the full root set; a new child is started only after the old process has exited.
- After 30 minutes with no call the host closes the child's standard input, waits for its exit, and is Stopped. A call arriving meanwhile waits and gets a new child.
- When Ready stays off for 2 minutes while a call has been waiting, the child is restarted.
- Three unasked exits within 5 minutes give Failed: calls fail at once, naming the exit code and the log file. The first call after 1 minute tries again.
- The child's standard error goes to the daemon's log.
- The cache folder is %LOCALAPPDATA%\VsChromiumMcp\cache.

**Roots**, kept in projects.json, written to a temporary file and renamed into place. A file that cannot be parsed is an error naming it, never an empty list.
- The root set is fixed for a child's life. A change restarts the child.
- ensure_indexed(path): a path under a registered root answers with that root. Otherwise the outermost ancestor (or the path itself) holding vs-chromium-project.txt is registered, and entries inside it are dropped. With none, it is refused, with a message showing a minimal config that has the [SearchableFiles.include] section and the secrets names in [SourceExplorer.ignore]. The daemon never writes a project file.
- A new tool, vs_chromium_remove_indexed(path), unregisters a root.
- An entry whose folder or project file is missing is kept, skipped and listed as "missing".
- The folder is registered with the server, not the project file.

## Searching

- "folder" is a required absolute Windows path of a folder or a file under a registered root. A relative path, a missing path and a path outside every root are refused, the last with "not indexed; use rg". The root itself is allowed and searches everything.
- file_filter takes file-name globs only, ";"-separated, "-" in front to exclude, each trimmed. "/", "\", "{", "}" and "?" are refused with a message saying to narrow the folder instead.
- One function, FolderPattern, builds the server's pattern for both searches, by the table in its tests. Excludes and the secrets names match file names only, never folder names.
- A folder name holding ";" or starting with "-" or holding a quote cannot be expressed and is refused.
- Hits are kept only when the project's rootPath is the folder's root. With more than one root, a cut answer that keeps too few is asked again without a cap.
- searchedFileCount of 0 is an error, "no indexed file matches (excluded by {config}, or empty); use rg", never "0 matches".
- A literal text holding "*" is sent as an escaped regex. A text with a line break is refused.
- max_results plus one is requested, and an answer is cut when hitCount is greater than max_results; it then says "more matches exist". The default is 200.
- Secrets names: .env, .env.*, *.pem, *.key, *.pfx, *.p12, *.ppk, id_rsa*, id_ed25519*, .credentials.json, .dev.vars, .npmrc, .netrc, .pypirc, *.jks, *.keystore, appsettings.Local.json. Besides the excludes, a hit in such a file is dropped from the answer.
- **The index names the files; the daemon finds the lines.** files/extracts is not used. After the unit has ended, the daemon reads each matched file from disk and matches it line by line, literally or with a .NET non-backtracking regex, so a match never crosses a line and its number is right even when the index lags. A matched file with no matching line on disk is listed as changed since it was indexed, one that cannot be read as unreadable.
- Before a file is read its final link target is resolved, and a target with a secrets name is dropped.
- A folder that is a junction or symbolic link, or lies below one inside the root, is refused; the index does not follow links, as rg does not.
- Output is grouped by file: the absolute path once, then "line:column: text", one entry per line of the file. The first line says how many matches, in how many of how many files.
- The last line of every search answer: "Index updated {local time}. Files written in the 30 s before that, or since, may be missing; use rg for those."
- With 0 matches, tree/directoryDetails is asked for the folder and the answer adds "{n} of {m} files here are not text-searched (by name rule in {config}, or binary)".
- search_files uses the same folder rule. Its pattern is a file name or a "*" glob; "/" and "\" are refused. A regex is matched in the daemon, against each path below the folder.
- The tool descriptions say: regex is .NET syntax without backtracking, and "$" does not match before CRLF.

## Build and install

- vendor/vs-chromium moves to tag v0.10.1 and stays unmodified. scripts/build-vendor.ps1 exports its commit to a build folder, applies the patches in patches/vs-chromium, and runs one "dotnet publish" of src/Server for win-x64. No nuget.exe, MSBuild or C++ workload. It is rerun when the submodule's commit or a patch differs from what is recorded beside the output, or the output is missing.
- **Two patches, both for changes the server loses** (owner ruling: patch our copy). The first: The server's TaskQueue keeps one waiting task per id, and each change task carries only its own batch, so a batch that arrives while an earlier one still waits replaces it. The patch keeps the changes in a list that the task empties when it runs, in SearchEngine (edited files) and FileSystemSnapshotManager (created, deleted and renamed files).
- The second: the server has separate watchers for file names and for writes, so "changed" can be read before "created". Its watcher merges the two into "changed", and the tree ignores a change to a path it does not have, so the file never enters the index. The patch lets a "created" that follows a "changed" or a "deleted" win.
- Every project targets net10.0-windows.
- The protocol types are not written by hand: the daemon compiles vendor/vs-chromium/src/Server/Protocol/Generated/Protocol.g.cs by link. It needs only System.Text.Json and carries a source-generated ProtocolJsonContext.
- src/Prototype is deleted.
- install.ps1 stops the clients first, then the daemon, then the indexer, and repeats until none from the install folder remains.
