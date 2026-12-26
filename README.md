# winrust-antigravity-status

Shows live **Antigravity** agent status (`thinking`, active tool, `waiting`, `background`, `idle`, `stopped`, `error`) as a pill on the [WinRust](https://github.com/HuhDept/WinRust) topbar — the Antigravity equivalent of WinRust's Claude-only `agent-status.rhai` + `topbar-agent-status`.

Repository: <https://github.com/Kaankrby/winrust-antigravity-status>

## How it works

1. **WinRust mod** (`mods/antigravity-status.rhai`, zero permissions): polls `status` and `until` every 2 seconds from `%APPDATA%\WinRust\mods\settings\antigravity-status.ini` and hides the pill once `until` passes or is empty.
2. **Antigravity plugin** (`plugin.json`, `hooks.json`, `scripts/`): hooks `PreInvocation`, `PreToolUse`, `PostToolUse`, and `Stop` to update active session state in `state.json` and write `antigravity-status.ini`.
3. **Single-instance heartbeat** (`scripts/heartbeat.cjs`): spawned detached on demand (zero npm dependencies). Every 25s it checks whether `Antigravity.exe` / `language_server.exe` / `agy.exe` is still running:
   - Renews `until` while sessions remain active (without resetting `lastEventAt`).
   - Expires quiet sessions (`idle`, `stopped`, `error`) after `idle_minutes` (default `5`).
   - Safety-expires silent busy sessions after `30` minutes.
   - Keeps showing `<prefix> · idle` on the bar after sessions expire while Antigravity is running (controlled by `keep_idle`, default `true`).
   - Clears `status`/`until`, removes `heartbeat.pid`, and exits cleanly when Antigravity closes (or immediately after sessions expire if `keep_idle = false`).
4. **Native Windows tray & popup helper** (`tray/AntigravityStatusTray.cs` → `bin/antigravity-status-tray.exe`, compiled with built-in Windows `csc.exe`): adds a colored status-dot icon to the system tray using `NOTIFYICON_VERSION_4`:
   - **Bar pill hover / click**: hovering or left-clicking directly on the bar pill (in addition to the tray icon) opens or pins the floating session list directly above/below the pill. Accounts for WinRust taskbar power/keyboard buttons (`topbar-no-power.txt`, `topbar-keyboard.txt`, `topbar-no-bar-hibernate.txt`).
   - **Tray hover**: shows a dark floating list of all active sessions (workspace, state badge, active tool detail / prompt snippet, elapsed time) without stealing focus.
   - **Left-click**: pins the popup; click any session card to focus Antigravity.
   - **Right-click**: quick menu (`Durum Listesini Göster`, `Antigravity'yi Öne Getir`, `Ayarları Aç`, `Çıkış`).

## Multi-session summary

| Running | Pill |
| --- | --- |
| 1 session | `Antigravity · Shell` |
| 3 sessions, 1 busy | `Antigravity ×3 · Shell` |
| 3 sessions, 2 busy | `Antigravity ×3 · 2 working` |
| 2 sessions waiting on user | `Antigravity ×2 · 2 waiting` |
| 3 sessions, all quiet | `Antigravity ×3 · idle` |

## Install

Install the **Antigravity status** mod from the WinRust Mod Store (or clone this repo and run `install.ps1` to install both halves at once):

```powershell
git clone https://github.com/Kaankrby/winrust-antigravity-status.git
cd winrust-antigravity-status
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
```

Then:
1. Press `Alt+Space` once in WinRust so it loads `antigravity-status.rhai`.
2. Start a new Antigravity conversation (or restart Antigravity if newly added plugin hooks are not yet active).

## Settings

Open the mod's settings file via WinRust Mod Store (**Installed → Antigravity status → Settings**), or edit `%APPDATA%\WinRust\mods\settings\antigravity-status.ini`:

```ini
prefix = AGY
idle_minutes = 5
keep_idle = true
pill_x_offset = 0
```

- `prefix`: pill label prefix (default `Antigravity`, max 16 chars).
- `idle_minutes`: minutes before `idle` / `stopped` / `error` sessions expire (default `5`, clamped `0.5`–`120`).
- `keep_idle`: keep `<prefix> · idle` visible on the bar while Antigravity is running even after sessions expire (default `true`; set `false` to hide immediately when no session is active).
- `pill_x_offset`: optional horizontal pixel offset (default `0`, clamped `-800`–`800`) to fine-tune direct bar-pill hover alignment.

## Test

```powershell
node --test tests/state.test.cjs
```

## Uninstall

Remove:
- `%APPDATA%\WinRust\mods\antigravity-status.rhai`
- `%APPDATA%\WinRust\mods\settings\antigravity-status.ini`
- `%USERPROFILE%\.gemini\config\plugins\winrust-antigravity-status`
- `%LOCALAPPDATA%\winrust-antigravity-status`

## License

MIT
