# CliTools

## Project

CliTools is a local dashboard for the **Claude Code** and **Codex** data that already sits on this machine.
It lists, searches, previews and deletes their chat sessions, shows subscription limits for both, manages their plugins, empties their cache folders, and synchronises chats between the two CLIs in both directions.

.NET 10, ASP.NET Core minimal API, server-rendered HTML and a per-user Windows tray app on `http://localhost:5098` by default.
If the port is busy, the tray app tries the next local port until one is available.
There is no client-side framework and no database of its own: every screen is built from files the two CLIs write, plus one sync-state JSON.

Write code comments, developer documentation, build output, commits, PRs and release notes in English.
The dashboard and system tray support English and Turkish.
Put UI strings in `src/CliTools.Core/Localization/Ui.resx` (English fallback) and `Ui.tr.resx` (Turkish) under the same key with matching placeholders.
Use the generated `Ui` properties, escape HTML with `Html.E` and serialize JavaScript strings with `Html.Js`.
Use `LanguagePreference` for user settings and scope display formats to the UI culture.
Keep API fields, stored identifiers, sync data and user content independent of display language.
Keep `CLAUDE.md` and `AGENTS.md` byte-for-byte identical and in English.
`README.md` is the English project page and `README.tr.md` is the Turkish translation.
Keep both versions in sync.

## Map

```
src/CliTools.Core/     domain logic
  Claude/              transcript reading, session store
  Codex/               state sqlite, rollout parsing, store
  Sync/                two-way merge engine
  Usage/               limit fetching and normalisation
  Maintenance/         cache, plugins, chat deletion
  Util/                paths, jsonl, deterministic uuids, shared IO
src/CliTools.Web/      endpoints, HTML/CSS/JS, Windows tray host
tests/CliTools.Core.Tests/
tests/CliTools.Web.Tests/
```

## Commands and checks

```bash
dotnet build                                  # whole solution
dotnet test --no-build
dotnet test --no-build --filter "FullyQualifiedName~SyncEngine"

dotnet run --project src/CliTools.Web
```

## Boundaries

The panel reads — and **deletes** — the maintainer's actual chat history under `~/.claude/projects` and `~/.codex/sessions`.
There is no fixture mode and no undo.

When verifying a change against the live panel, run a dev instance on a spare port and only issue GET requests.
Never submit a delete form and never POST to a destructive endpoint: a lost session cannot be recovered from anywhere, including the Codex `archived_sessions` folder and the sqlite backups.
The development launch profile uses port 5188 and opens the browser automatically.
Stop that dev instance before rebuilding: while it runs it holds `CliTools.Core.dll` open and the build fails with MSB3021.

Tests get a full temporary `~/.claude` + `~/.codex` layout from `SyncEnvironment`, so anything destructive belongs there instead.

## Git and deployment

Work on a short-lived branch from `main` and open a PR to `main` without an assignee.
The Windows workflow tests and packages pull requests targeting `main` and pushes to `main`.
It also installs and upgrades the package on a clean GitHub-hosted Windows runner.
The owner merges PRs with a regular merge commit, without auto-merge, squash or rebase-merge.
Pushing a new `vX.Y.Z` tag publishes the tested installer and checksum to GitHub Releases.
Use English for commit messages, PR titles, descriptions and review comments.
A commit message is a title line, one blank line, then `*` bullets.
Never add AI or tool signature lines.

Run `.\build-setup.ps1` on Windows with the .NET 10 SDK and Inno Setup 6 to run all tests and produce the self-contained x64 installer and checksum in `artifacts/`.
Never include a user profile, local credentials, sync state, logs or an existing installation in a release.

## Architecture notes

**Core holds the rules, Web draws them.**
The web tests exercise the local browser session against a temporary profile.
Choose the agent (`agent == Codex ? codex : claude`) and format UI messages in Web.
Keep deletion and transfer decisions in Core.

**The panel mirrors what each CLI itself shows, not the raw filesystem.**
Codex rows need a non-empty preview and must not have a structured `subagent` source; the panel and sync engine use the same visibility rule.
Claude project folders with no sessions left are hidden but never removed, because `memory/` and other non-chat data live under them.
The list and the sync engine have to give the same answer here, or the engine mirrors threads the panel never shows; on the Codex side that is why `CodexThread.IsVisible` is a single place, while the Claude session-file rule is still written out separately in `ClaudeStore.SessionFiles`, `SyncService.ClaudeFiles` and `ClaudeWriter`.

**Sync is fast-forward only.**
Both sides are parsed into turn signatures each run; if one side is a prefix of the other, only the new turns are appended, and if they diverged after a common prefix nothing is written and a conflict is reported for the maintainer to resolve.
`SyncedTurns` is the watermark that makes echo loops impossible.
Signatures are cached per file by mtime and length, which is why a warm dry run is ~30 ms and a cold one is seconds.

**Deleting a chat is more than deleting one file.**
`ChatDeleter` is the single path for all three delete routes; it also removes the session's subagent folder, its `file-history`/`session-env`/`tasks`/`debug` side files, optionally the paired copy on the other side, and prunes the pair row once both sides are gone.
Deleting only one side without pruning makes the next sync regenerate it.

**Codex deletion is delegated.**
`codex delete` owns dropping the thread row, so the store shells out to the CLI with `CODEX_HOME` set and `--force` passed; without `--force` the command looks for an interactive terminal that the tray app does not have.

**The app runs as the current Windows user.**
Only loopback listeners are allowed.
Launch links are single-use and must never be logged.
A dashboard request requires a session cookie and every POST must have a matching Origin.

**Everything the browser loads is inline.**
CSS and JS live inside `Html.cs`; the page pulls no external resources.
Fragments fetched after load are inserted with `outerHTML`, and `<script>` tags inserted that way do not run, so any behaviour a fragment needs must be bound by a function that already exists on the page.
