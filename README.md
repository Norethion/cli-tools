# CliTools

**English** · [Turkish translation](README.tr.md)

CliTools manages **Claude Code** and **Codex** conversations on your Windows PC.
Search, preview and transfer conversations between the two tools.
The dashboard and system tray support English and Turkish.

[Download for Windows x64](https://github.com/Norethion/cli-tools/releases/latest) · [MIT license](LICENSE)

## Dashboard tabs

| | Tab | What it does |
|---|---|---|
| 01 | **Chats** | List, search, preview, and delete Claude Code (`~/.claude/projects/`) and Codex (`~/.codex/sessions/`) sessions individually or in bulk |
| 02 | **Usage** | Refresh Claude and Codex subscription limits when the tab opens or with Refresh |
| 03 | **Plugins** | Enable or disable Claude Code and Codex plugins |
| 04 | **Cache** | Empty temporary folders under `~/.claude` and `~/.codex` |
| 05 | **Sync** | Sync chats between the two CLIs in both directions |

Chat search also covers session titles outside the selected project.
Codex sessions show an **In progress** marker based on the last turn's start/end records; the status is read when the page opens or refreshes.
The sync preview includes the **Last message** date for each chat.
On first transfer, the session name is saved in the target CLI’s native format.
For older CliTools copies with missing names, the preview offers a **Name repair** row and preserves previously assigned custom names.
Codex → Claude fast-forward does not change the Codex database or the source chat; Codex Desktop can stay open.
The warning to close it is shown only when rows for transfers that write to Codex or for creating an initial match are selected.

## Installation

1. Download the file ending in `win-x64-Setup.exe` from [Releases](https://github.com/Norethion/cli-tools/releases/latest).
2. Run the installer and launch CliTools on the last screen.
3. On first installation, launching CliTools opens the dashboard in your default browser. To reopen it, select **CliTools** from Start or double-click the system tray icon.

Setup installs for the current Windows user and includes the .NET 10 runtime.
No administrator privileges are required.
CliTools starts in the system tray at Windows sign-in without opening a browser.
Right-click the icon and uncheck **Start with Windows** to disable this.
Updates preserve your choice.
If `localhost:5098` is busy, the app tries `5099`, `5100` and subsequent ports in order.
Hover over the tray icon or select **About** in its menu to see the running version and local address.
Closing the browser leaves the app running.
Right-click the tray icon and select **Exit** to quit.
To uninstall, open **Installed apps** in Windows Settings.
Uninstalling preserves your conversations, sync state and personal settings.

**Before first use**, start Claude Code or Codex with your own account.
CliTools does not install either CLI.
Deleting a Codex session requires a Codex installation with `codex delete` support.
Sync and deletion modify real files.
Back up important data first.
Setup leaves any previous Windows service in place.
Avoid running operations on the same data in both copies at once.

### Interface language

Select **TR** or **EN** in the top right of the dashboard to switch languages without losing the current tab or search.
You can also right-click the tray icon and select **Language**.
Refresh an open dashboard after changing the language from the tray.
The first launch uses Turkish on Turkish Windows profiles and English otherwise.
Both menus share the preference stored in `%LOCALAPPDATA%\CliTools\config\language` or in your custom `CONFIG_DIR`.
Switching languages changes interface text, dates and numbers while preserving chat content, plugin descriptions and sync data.

### Run from source

From the repository root on Windows with the .NET 10 SDK, run the following commands.

```powershell
dotnet test CliTools.slnx
dotnet run --project src/CliTools.Web
```

The development profile uses `http://localhost:5188`.
The installed app defaults to `http://localhost:5098`.
Both profiles read the same user data by default.

To build Setup, install [Inno Setup 6](https://jrsoftware.org/isdl.php) and run `.\build-setup.ps1`.
After the tests pass, the script writes the installer and its SHA-256 checksum to `artifacts`.

### Automated builds and releases

The [Windows workflow](https://github.com/Norethion/cli-tools/actions/workflows/windows.yml) runs the tests and builds the installer for pull requests targeting `main` and every push to `main`.
Download the preview package from the run's **Artifacts** section under `CliTools-win-x64` for seven days.
Preview builds use version `0.0.<run number>`.
A clean Windows runner checks installation, upgrade, startup preferences and port fallback before publishing.

To publish a release, create an unused `vX.Y.Z` tag on the latest `main` commit and push the tag to GitHub.
For example, pushing `v1.0.1` publishes `CliTools-1.0.1-win-x64-Setup.exe` and its checksum in a new GitHub release after the tests and SHA-256 verification pass.

### Automatic updates

To upgrade from `1.0.1` or earlier, run the new installer once.
Official releases running without elevation check GitHub for the latest stable release at startup and every 24 hours.
Select **Check for updates** in the tray menu to check immediately.
If a new version is available, a notification shows its version and download size.
Open the tray menu to see download progress and installer verification.
The app downloads newer installers and checks their size and SHA-256 digest against the GitHub API.
Once an update is ready, CliTools checks local activity once a minute.
Automatic installation waits until both your Windows session and the dashboard have been idle for at least 20 minutes.
Mouse or keyboard activity, opening the dashboard or completing a dashboard request restarts the wait.
CliTools waits while requests are running or Windows cannot report idle time.
It reads only the time of the last input and never records keystrokes or pointer positions.
An update restarts CliTools in the system tray without opening a browser tab, including when you upgrade using Setup.exe.
To install immediately, select the version in the tray menu and confirm, or choose **Update and exit** to leave CliTools closed.
The current version keeps working offline.
Preview and local builds do not update automatically.
Installers are unsigned, so digest verification relies on the release published on GitHub.

### Optional configuration

Copy the [sample configuration](config/app.env.example) to `%LOCALAPPDATA%\CliTools\config\app.env` and restart the application.
Environment variables take precedence over the file.
`LISTEN_URL` accepts only `localhost`, `127.0.0.1` and `[::1]`.
Warning and error logs are kept for 14 days in `%LOCALAPPDATA%\CliTools\data\logs`.

## What the Chats tab hides

The panel mirrors the listing behavior of the two CLIs, rather than the raw filesystem:

- **Codex side:** Codex filters its thread list with `preview <> ''`. The hidden records are subagent work transcripts; they contain agent-to-agent messages rather than a human prompt. The panel does not list them either.
- **Claude side:** Project folders with no sessions left are not listed. The folder is not deleted because it may contain non-chat data such as `memory/`.
- The same directory is sometimes saved as `D:\...` and sometimes as `d:\...`. Windows resolves both to the same folder, so grouping is case-insensitive; otherwise one project would appear twice in the list.

### Project name and ordering

The folder name cannot recover the raw path: encoding replaces every non-alphanumeric character with `-`, so separators cannot be distinguished from content.
The real directory is therefore read from the session file and shown on screen; both tabs display the same project in the same way.

The path is read from the **end** of the file.
When a directory is renamed, the ongoing session's file moves to the new folder, but the early records contain the old path; the current path appears only in later records.
The path read is still checked against the folder name; if it does not match, the panel falls back to the encoded name: an unreadable name is better than showing a project under another project's name.

Ordering is derived jointly from both sides' most recent use times.
A project appears in the same relative position in the Codex tab as in the Claude tab.
Because ordering is a display concern, an unreadable store on the other side (a locked database, for example) is silently skipped and the tab keeps working.

### Search

The box on the Chats tab filters both columns: projects by path and folder name, and sessions in the selected project by title, preview, branch, and uuid.
The counter changes to `matching/total`.
The search is carried in project and session links, so selecting something from the list does not reset the filter.

The filter works within the selected project; searching session text across all projects would require scanning every transcript.

Deletion uses POST + redirect, so the page reloads.
The search term is carried in the return address, and the scroll positions of the chat columns are written once to `sessionStorage`; this avoids having to find the deletion point again in a long list.
The position is saved only for actions that require confirmation: after a search changes the list, returning to the old position would be wrong.

### Layout

The Chats tab manages its own height: `main` does not scroll, the list fills the remaining space, and only the columns scroll.
The grid previously used `calc(100vh - 320px)`; because it did not match the header's actual height, the grid overflowed and the page scrolled too, causing nested scrolling and leaving the bottom toolbar off screen.
Column headers are sticky; the main action is on the left of the toolbar, and destructive project-wide actions are on the right.

### Preview

The preview opens with the first 5 messages and adds 20 at a time as you scroll down (`IntersectionObserver`, next page `/dashboard/chats/messages`).
Rendering all messages at once for a 3000-message session meant a 2 MB page and that much DOM, leaving the browser unresponsive for seconds while it drew the page.

Pagination is inside the stores: the Claude side streams JSONL and keeps only messages in the window, while the Codex side creates blocks only for messages in the window.
In Codex, fragments with the same timestamp and role are combined into one bubble, so a message boundary does not close until the next line arrives; pagination does not shift that combination.
Both sides count to the end of the file for the total, which determines the "5 / 3183" display.

No message object is built for a record outside the window: the code first asks "is this line a message" (`ClaudeTranscript.IsMessage`), and creates the block list only for messages to display.
`Jsonl.Read` also creates one document per line and releases it with `using`; previously `Clone` made a second copy and neither was `Dispose`d, so rented buffers were not returned to the pool.
Measured difference: for a 50 MB session, the message page took 229 ms instead of 330 ms.

### Deleting chats

Session cards have checkboxes: the header checkbox selects all, shift selects a range, and **Delete selected** shows how many it will delete above the button.
Selection code is shared with the sync table (`Html.initRowSelection`); the server sets the `data-select-row` / `data-select-all` / `data-select-apply` markers, and that code binds the rest.

**Delete all chats in the project** deletes only session files and their subagent folders.
The folder itself, the `memory/` tree, `sessions-index.json`, and `.conflict-*` backups from conflict resolution remain.
Previously the whole folder was deleted; real data contained 12 `memory/` folders under that tree, and a comment in `ListProjects` said they should not be deleted, so the two behaviors contradicted each other.

A folder with no sessions left is not shown in the list, but because it is not deleted, the project returns when a new session starts.

Deletion also removes the session's side files outside `projects/`: `file-history/<oturum>/`, `session-env/<oturum>/`, `tasks/<oturum>/`, and `debug/<oturum>.txt`.
Claude Code separates these by session, so they became orphaned when a chat was deleted and nothing collected them.
Cleaning them from the Cache tab is not equivalent: that empties the whole folder, including the history of active sessions.

### Deleting a paired session

Sync treats deletion on only one side as a missing copy and recreates the file from the other side on the next run.
The deletion confirmation therefore says how many selected sessions have a counterpart on the other side and offers a **delete their counterparts too** checkbox (unchecked by default).
If checked, the copies on the other side are deleted too.

All three deletion routes (selection, project, filter) go through `ChatDeleter`, so all three have the checkbox.
Previously only the single-session route deleted the counterpart; the two routes with the widest effect silently left the job half done.

The pair record is removed from the table after every successful deletion if neither side remains on disk.
This does not depend on the checkbox: the other side may have been deleted yesterday, and nothing else collects that dead row.

Counterpart information is read from the pair table, neither side is parsed, and no disk access is needed while building the map.
The existence of a counterpart is checked only for rendered rows; checking all 285 records needlessly slowed the tab.
If deletion on the other side fails, deletion on this side remains valid and the message explains what happened.

## How the Usage tab works

Each CLI uses its own stored token to request its own endpoint:

| CLI | Token | Endpoint |
|---|---|---|
| Claude Code | `~/.claude/.credentials.json` | `api.anthropic.com/api/oauth/usage` |
| Codex | `~/.codex/auth.json` | `chatgpt.com/backend-api/wham/usage` |

CliTools keeps access tokens out of the browser, logs and update requests.
It does not use refresh tokens or edit sign-in files itself.
If the official client renewed the session during a rejected request, CliTools retries once with the new access token.

[Claude Code for VS Code](https://code.claude.com/docs/en/vs-code#sign-in-and-check-usage) shares the Claude Code login in the same Windows profile.
`CLAUDE_HOME` takes precedence over `CLAUDE_CONFIG_DIR`.
The latter affects only Claude Code sign-in and usage checks.
When sign-in is needed, **Sign in with Claude** verifies the Anthropic signature before launching the installed Claude Code executable or the copy bundled with the standard VS Code extension.
Complete sign-in in the browser opened by the official client.
The dashboard stays open, waits up to three minutes for sign-in and refreshes usage limits on success.
Select **Cancel and refresh** to stop waiting and check the current local session, including a sign-in completed in VS Code.
If the button is unavailable, sign in through VS Code and select **Refresh**.
WSL and remote development environments may use a different profile.

[Usage limits are shared across the same account](https://support.claude.com/en/articles/11647753-how-do-usage-and-length-limits-work).
Signing in to Claude Desktop alone may not establish a local Claude Code login.
CliTools does not read Desktop or browser cookies.
In that case, use the **View usage in Claude** link or **Settings → Usage** in Desktop.

Fresh data is fetched from both endpoints whenever the Usage tab opens and when the **Refresh** button is pressed.
The 15-minute timer and usage cache have been removed; the old `USAGE_REFRESH_MINUTES` setting is no longer used.

## Plugins tab

The two CLIs keep plugin status in different places:

| CLI | Source | Manifest |
|---|---|---|
| Claude Code | `~/.claude/settings.json` → `enabledPlugins` | `~/.claude/plugins/cache/<marketplace>/<name>/<version>/.claude-plugin/plugin.json` |
| Codex | `~/.codex/config.toml` → `[plugins."name@marketplace"]` | not available locally |

Because Codex has no local manifest tree, the version and description are not shown; the key and status are.

`config.toml` is not passed through a TOML library and rewritten: the same file also contains model, sandbox, and MCP server settings, and reserialization would change comments, quote style, and ordering.
Only the relevant `enabled` line is changed, the line-ending format (CRLF/LF) is preserved, and reversing the change restores the file byte for byte.
If the section exists without an `enabled` line, the line is added below its header.
A `config.toml.bak` backup is made before writing, and replacement through a temporary file is atomic.

Codex reads the setting at startup, so the change takes effect the next time Codex starts.

## Sync

**Fast-forward model.** On each run, both sides are parsed and their turn signatures compared:

| State | What happens |
|---|---|
| One side is a prefix of the other | Only new turns are **appended** to the other side |
| Both sides are identical | Nothing is done |
| They diverged after a common prefix | **Nothing is written**; a conflict is reported |

The file is not rewritten, only appended to.
This matches how both CLIs work: each appends to the same file when continuing a session.
Rewriting it would erase work done on the other side.

Direction restrictions are optional; both directions are enabled by default.

In a Claude → Codex transfer, a Codex `compacted` boundary is inserted before the last `isCompactSummary` record.
The full history remains in the file and the sync signatures; the model's active context starts with the last Claude summary and the messages after it.
When Claude creates a new summary, fast-forward carries over the new boundary too.

### Identity

Each pair has a neutral `conversationId` **embedded in both files**.
Even if the pair table (`~/.clitools-sync.json`) is lost, the connection is reconstructed from the files; no duplicate is created.
The identity is not derived from content: in the old schema, the thread id depended on the first message's timestamp and shifted when a chat was forked, leaving orphaned records four times in real data.

It was verified with live data that both CLIs ignore unrecognized lines.
In files we create, the marker is at the start with `created=true`; when added later to a user's own file, it is at the end with `created=false`.
Bulk removal can delete only the former.

### Direction

Every row has a clear direction, including an initial transfer: the side without a counterpart is the side to be written, meaning its turn count is zero.
Direction restrictions (`Claude → Codex only` / `Codex → Claude only`) use the same calculation and cover initial transfers as well as fast-forwards.

### Row selection

Every row in the preview table has a checkbox: the header checkbox selects all and shows `indeterminate` for a mixed selection, shift selects a range, and Apply processes only selected rows and shows their count above the button.

The checkboxes sit **outside** the Apply form because the preview loads later; the `form="syncApply"` attribute associates them with that form.
Selection code also lives in the shell: the preview is inserted with `outerHTML`, and `<script>` tags inserted that way do not run, so the table is bound manually after it arrives.

The row key is not `conversationId` but the two sides' local identities (`claudeSessionId|codexThreadId`): during an initial transfer, the embedded identity does not yet exist in the file, because it is generated during application.
Local identities do not change between runs.

On the server, an empty selection means "none", not "all"; interpreting it the other way would write rows the user unchecked.
If the table has not loaded at all, the form has no `selection` field and no selection filter is applied.

The `Limit` option that caps the number of jobs per direction was removed from the panel but remains in `SyncOptions`.

### Removed records

Records marked `claudeRemovedAt` / `codexRemovedAt` in the pair table are skipped during sync: a deliberately removed copy should not be written again.
The mark comes from two places: bulk removal (`POST /dashboard/sync/remove-imports`) and migration from a v1 state file.
The panel's **also write removed copies** checkbox ignores the mark and recreates the copies.

The bulk removal button was removed from the panel, but the endpoint remains.

### Reconciling the table with disk

Chats removed outside the panel (by deleting a file manually) remain in the pair table.
Because the record remains valid, the next run recreates the missing side with `MergeVerdict.Create`, so the deleted chat returns.

**Reconcile the table with disk** (`POST /dashboard/sync/reconcile`) compares the table with disk: records missing one side are marked "removed" for that side, while records missing both sides are dropped.
It does not touch chat files.
If both sides are gone, marking is pointless and there is no source to regenerate, so that row is dropped directly.
The **also write removed copies** checkbox remains available if they are truly wanted back.

Deleting through the panel does not require this operation: `ChatDeleter` already drops records with both sides gone after each successful deletion.

### Conflict

If the same chat was continued on both sides, nothing is written.
The panel offers three choices:

- **Keep Claude** / **Keep Codex** — the losing side is backed up as `.conflict-<ts>` and deleted, then recreated from the winner on the next sync
- **Separate** — the pair is disconnected, and both chats remain as they are and continue independently

### Transfer width

| | What is transferred | Result |
|---|---|---|
| **full** (default) | tool call + its **result**, as structured blocks | The transferred session can be continued |
| **short** | tool call as a one-line summary, without a result | Read-only, much smaller |

In a full transfer, the call and result are **always written together**.
A live test showed that an isolated tool block without a matching result was silently dropped on the destination side; writing only the call is equivalent to writing nothing.

Thinking (`thinking` / `reasoning`) blocks are not transferred.
Claude's thinking blocks always have empty text (the reasoning is in a signed field), and 100% of Codex's reasoning records are encrypted.
There is no plain text to transfer.

### Signature

The turn signature **deliberately excludes** timestamps, ids, model names, and CLI versions — mirroring changes them on each creation, so a file-byte hash produced false conflicts.
Tool arguments are normalized as JSON (independent of key order and whitespace): the two CLIs format the same document differently.

### Performance

The preview parses all files on both sides.
If a file has not changed (mtime + size), signatures come from the cache: **0.09 sn** warm, 0.7 sn cold.

### Backups and safeguards

- `~/.codex/state_N.sqlite.bak-<ts>` — VACUUM INTO snapshot, **once a month**. Taking one on every writing run left 7 copies and 46 MB; because the database is copied whole, nobody needs daily granularity. Old copies are intentionally retained; cleanup is the user's decision
- In conflict resolution, the losing side is saved as `.conflict-<ts>`
- Mirrors migrated from an old version are saved as `.legacy-<ts>`
- The state file is written atomically (temporary file + rename)
- Two syncs cannot run at once (single-runner lock)

### Migration from v1

Old `origin`-based pairs are migrated automatically.
Because the old writer was lossy, those mirrors do not match their sources; this is a format upgrade, not a user conflict.
The panel counts them separately ("to upgrade"), backs them up, and recreates them with full fidelity.

## Security

- The dashboard runs as your Windows user and accepts only local connections.
- The shortcut creates a single-use sign-in link valid for one minute.
- Opening the dashboard from the shortcut or tray authorizes that browser profile for 30 days, including across updates and restarts.
- The dashboard uses an HttpOnly, SameSite=Strict cookie and protects its local keys with Windows DPAPI for the current user.
- To remove access from the browser, clear the `CliTools.Session` cookie for the dashboard host.
- After upgrading from 1.3.1 or earlier, open the dashboard from the tray once to authorize the browser.
- Requests that change data must originate from the same address and port.
- Usage checks send existing CLI credentials only to the relevant provider endpoint listed above. Redirects are disabled.
- Update checks contact GitHub only and send no chat content.

- Project names and session ids are validated against patterns; no name containing a separator is accepted
- Cache deletion uses an allowlist:
  - `~/.claude`: `cache, image-cache, paste-cache, shell-snapshots, file-history, todos, tasks, telemetry, debug, session-env, downloads, ide, backups`
  - `~/.codex`: `cache, tmp, attachments, generated_images, dictation-history, ambient-suggestions, computer-use, visualizations, pets, node_repl, process_manager, thread-writer-locks, mcp-oauth-locks`
  - `~/.codex/.tmp` is intentionally absent: despite being the largest folder, it contains the plugin/marketplace staging tree, not disposable data
- Deletions show an in-page confirmation dialog; all use POST + redirect (reloading the page does not trigger them again)
- `settings.json`, `.credentials.json`, `CLAUDE.md`, `plugins/`, and `projects/` (root) cannot be deleted
- Deleting a Codex session calls the official `codex delete --force <id>` command instead of modifying the database directly; any remaining rollout file is cleaned up separately
- The Codex `threads` table is written by column (`ON CONFLICT DO UPDATE`): the assigned name, pin, archive status, and token count are preserved
- Files are read in shared mode: the panel reads an open session even while the CLI writes to it, rather than crashing

## Structure

```
CliTools.slnx
build-setup.ps1             # installer and SHA-256
installer/CliTools.iss
config/app.env.example
src/
  CliTools.Core/            # all logic, testable
    Claude/                 # transcript reading, session store
    Codex/                  # state sqlite, rollout parsing, store
    Sync/                   # two-way sync
    Usage/                  # limit fetching and normalization
    Maintenance/            # cache, plugins
    Util/                   # paths, jsonl, deterministic uuid, shared IO
  CliTools.Web/             # ASP.NET Core and Windows tray app
tests/
  CliTools.Core.Tests/      # xUnit
  CliTools.Web.Tests/       # Local session and request security
```

## Tests

```
dotnet test CliTools.slnx
```

### Test coverage

| Area | What is checked |
|---|---|
| Localization | English and Turkish resource keys and placeholders, all five tabs, tray preferences, date and number formats, and authenticated language switching |
| Path / name | cwd encoding, `\\?\` long-path prefix, path traversal rejection |
| Project name | reading cwd from the end of a file, rejecting a path that conflicts with the folder, drive letter |
| Ordering | same relative order on both sides, case-insensitive matching |
| Codex plugin | single-line replacement, CRLF preservation, byte-for-byte identical file after reversal |
| Deterministic uuid | same input gives same target, v4/v7 format |
| Codex rollout | repeated messages, import marker, malformed lines, tool summary |
| Claude transcript | injected-context cleanup, sidechain skipping, title selection |
| Version detection | not writing the version of an old session that was continued |
| Signature | independence from formatting/key order, detecting real changes |
| Fast-forward | prefix detection, divergence counted as a conflict, no loop |
| Writer round-trip | both formats preserve the signature; append does not break the parentUuid chain |
| Sync | S1-S6 scenarios, loss of state file, conflict resolution |
| Removal | only generated files, no return, return with force |
| Direction | initial transfer direction, fast-forward direction, no direction for no-op decisions |
| Selection | only selected rows are processed, empty selection means none, stable key between runs |
| Counterpart | the other side of a pair is found, Exists reports a missing file, record dropped when both sides are gone |
| Deletion | chats are removed, memory/ and other content remain, folder remains listable, dead pair is cleaned up |
| Preview | pagination preserves the total, bubble merging does not shift at the window boundary |
| File | line counting matches ReadLine (empty file, no newline on final line, CRLF) |
| Codex store | case-insensitive merging, hidden threads, CLI path, `--force` argument |
| Usage | two different JSON shapes, unrecognized response |
| Cache | rejection outside the allowlist, emptying a folder while preserving it |
