# Claude Sessions

A small Windows app that lists every saved Claude Code conversation on this PC and reopens the one you pick, with its history, in a new terminal.

Conversations are read from `%USERPROFILE%\.claude\projects` (one `.jsonl` file each).

## Build

Run `build.cmd`. It uses the C# compiler that ships with Windows (.NET Framework 4, C# 5), so nothing needs installing. It produces `ClaudeSessions.exe`.

## Updates

On start the app asks GitHub for the newest release. If it is newer, the app downloads it, swaps itself and offers to restart.

To publish an update: raise `AssemblyVersion` in `Update.cs`, commit, push, then run `release.cmd` (needs the GitHub CLI, `gh`).

## Files

- `Update.cs` — the self-update check
- `release.cmd` — builds and publishes a GitHub release

- `ClaudeSessions.cs`, `Repos.cs` — the app
- `ClaudeSessions.ico` — its icon
- `build.cmd` — builds the exe
- `claude-sessions.ps1` — a script version: `claude-sessions` opens a searchable picker, `claude-sessions -List` prints the list
