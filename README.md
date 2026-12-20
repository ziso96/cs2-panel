# CS2 Panel — live stats dashboard for Counter-Strike 2

[![build](https://github.com/ziso96/cs2-panel/actions/workflows/build.yml/badge.svg)](https://github.com/ziso96/cs2-panel/actions/workflows/build.yml)

A second-screen dashboard for Counter-Strike 2. It reads the game's official **Game State Integration (GSI)** feed and shows your health, armour, money, weapons and ammo, the live score, map, K/D, HS % and ADR, personal records, opponents and a round-by-round history, with sound effects and announcements for multi-kills and clutches.

![CS2 Panel screenshot](docs/screenshot.png)

▶ **Try it in the browser:** open `index.php` on a PHP server. Demo mode plays a fake match on Mirage, so no game is needed.

## Features

- **Live HUD:** health and armour, money and equipment value, active weapon with ammo, low-ammo and low-HP alerts.
- **Match stats:** score, K / A / D, K/D, HS %, ADR, MVPs and kill streak.
- **Personal records** per game mode (most kills, headshots, damage, streak, MVPs, best ADR and HS %), saved between sessions.
- **Rounds tab:** result, kills, damage taken and who killed you, plus a screenshot of CS2's own damage report.
- **Killfeed analysis:** OCR with the built-in Windows OCR engine (`app/ocr.ps1`) and weapon-icon matching on a canvas.
- **Announcer and effects:** double, triple, quadra and ace announcements, clutch mode and confetti; custom sounds can be dropped into `app/sounds/`.
- **Multilingual:** follows the game's language (Azerbaijani, English, Turkish, German and more).
- **Auto start:** starts with Windows and opens the panel when CS2 starts, full screen on a second monitor if there is one.

## How it works

```
CS2 ──GSI (HTTP POST)──▶ CS2Panel.exe (local server) ──Server-Sent Events──▶ panel.html (Edge app window)
                               │
                               ├─ /records    personal records (JSON)
                               ├─ /roundshot  screenshot of the damage report
                               └─ /ocr        Windows OCR via ocr.ps1
```

The installer (`setup.ps1`) copies the app to `%LOCALAPPDATA%\CS2Panel`, creates a Start menu shortcut and writes `gamestate_integration_cs2panel.cfg` into the CS2 config folder. `Uninstall.cmd` removes everything.

## Build from source

No Visual Studio or .NET SDK is needed. The C# compiler that ships with Windows (.NET Framework 4.x) is enough:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1   # creates app/CS2Panel.exe
```

Then run `Install.cmd`, or start `app/CS2Panel.exe` directly.

## Install (Windows)

1. Download `CS2Panel-Setup.zip` from [**Releases**](https://github.com/ziso96/cs2-panel/releases/latest) and extract it.
2. Run `Install.cmd`.
3. Optional: add `-condebug` to the CS2 launch options for per-player damage and "who killed you".

Requirements: Windows 10 or 11, Microsoft Edge, Steam and CS2.

## Project structure

| Path | Purpose |
|---|---|
| `src/CS2Panel.cs` | Tray app in C#: local HTTP server for GSI, Server-Sent Events to the panel, records, screenshots, OCR bridge, auto start, CS2 config writer |
| `build.ps1` | Builds `app/CS2Panel.exe` with the C# compiler built into Windows |
| `app/panel.html` | The whole dashboard (HTML, CSS, JS) |
| `app/ocr.ps1` | Text recognition with the Windows OCR engine |
| `app/icons/`, `app/maps/` | Weapon, agent, HUD and map images |
| `setup.ps1`, `Install.cmd`, `Uninstall.cmd` | Installer and uninstaller |
| `index.php`, `demo/demo-server.js` | Browser demo with a simulated match |

## Notes

- Counter-Strike 2 and its icons, agent and map images are © Valve Corporation. This is an unofficial fan project and is not affiliated with Valve.
- The app only reads what CS2 sends through GSI and what is on screen. It does not touch game memory or files, so it is not a cheat.

## License

The code is under the [MIT](LICENSE) license. Valve's game assets are not covered.
