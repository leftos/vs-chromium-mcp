---
name: vs-chromium-mcp-nextup
description: Profile for the user-level `nextup` skill in the vs-chromium-mcp repo — loaded by `nextup` at its step 0 for this project's plan order, gates and landing path. Not a loop of its own; invoke `/nextup`.
---

# vs-chromium-mcp profile for `nextup`

The generic loop is the user-level `nextup` skill; this file supplies only what is vs-chromium-mcp-specific.

siblings: none
linear: vs-chromium-mcp

## Plan and tracker

- The plan lives in Linear: every task is a Linear issue in team VSCM, per `~/.claude/docs/plan-operations.md`; `docs/plans/MAIN.md` is its generated snapshot, never edited by hand. Project order, which is the order the queue is worked: `Build scripts`, `Daemon and MCP tools`, `Backlog`.
- A steer or a finding the item does not fix gets an **add**, in the project whose files it shares, else in `Backlog`.
- Tracker: **triage** as plan-operations says (GitHub issues reach the team through Linear's sync; an untriaged one is top-level with no project), each placed in the project that shares its files, else in `Backlog`.
- The repo is public: every issue title and description is public through the GitHub sync.

## Gates

Each runs through the gate wrapper, from the repo root, in this order, with no warnings:

- `pwsh -NoProfile -File tools/gate.ps1 run --log .tmp/build.log --timeout 900 --slot heavy -- pwsh -NoProfile -File scripts/build.ps1`
- `pwsh -NoProfile -File tools/gate.ps1 run --log .tmp/install-test.log --timeout 600 --slot light -- pwsh -NoProfile -File tests/Install.Tests.ps1`
- `pwsh -NoProfile -File tools/gate.ps1 run --log .tmp/test.log --timeout 900 --slot heavy -- dotnet test --project tests/VsChromiumMcp.Tests/VsChromiumMcp.Tests.csproj -c Release`

## Traps

- `vendor/vs-chromium` is pinned to v0.10.1 and never edited or committed from: a server change is a patch in `patches/vs-chromium`, checked again at each upgrade.

## Landing

Commit on `main` and push, with a ≤4-char type tag, an imperative ≤72-char subject and the session's attribution trailers.
