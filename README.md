<p align="center">
  <img src="windows/Assets/xitu-256.png" width="92" alt="Xitu icon">
</p>

<h1 align="center">SnapShelf</h1>

<p align="center">
  <b>A floating shelf & clothesline for your recent screenshots — copy, open, or drag straight into chat.</b><br>
  Lightweight cross-platform screenshot shelf and Material Design 3 gallery for Windows and Linux (Wayland).
</p>

<p align="center">
  <a href="https://github.com/quin-nqin46/snapshelf/releases/latest"><img src="https://img.shields.io/github/v/release/quin-nqin46/snapshelf?style=flat-square&color=3D6FE0&label=release" alt="Latest Release"></a>
  <a href="https://github.com/quin-nqin46/snapshelf/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/quin-nqin46/snapshelf/build.yml?branch=main&style=flat-square&label=CI" alt="CI Status"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-b5302a?style=flat-square" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/Windows-.NET%208%20%2F%20WPF-2e3440?style=flat-square" alt="Windows">
  <img src="https://img.shields.io/badge/Linux-Wayland%20%2B%20Quickshell-c8a57a?style=flat-square" alt="Linux">
</p>

<p align="center">
  <a href="#install">Install</a> ·
  <a href="#preview">Preview</a> ·
  <a href="#highlights">Highlights</a> ·
  <a href="#desktop-support">Desktop Support</a> ·
  <a href="#development">Development</a> ·
  <b>English</b> · <a href="README.zh-CN.md">简体中文</a>
</p>

<p align="center">
  <img src="docs/demo-rope.gif" width="760" alt="Screenshots flying onto the rope and switching themes">
</p>

---

## Highlights

| Feature | Details |
|---|---|
| **Automatic Capture & Dedup** | Watches screenshot folders (including **Omasnap**, `grim`, `hyprshot`, and OS screenshots) plus clipboard images with cross-source pixel deduplication. Picks up browser "Copy image" while ignoring bitmaps copied alongside text or spreadsheet cells. |
| **Instant Actions & Drag-Out** | Hover the top edge to reveal recent shots: **click to copy**, **double-click to open**, **long-press to edit**, or **drag directly into chat/design apps**. Dismissing a card keeps the original safely in your gallery. |
| **Dual UI & Adaptive Themes** | Choose between a **floating drawer** and a **breezy clothesline rope**. Windows and Linux share `shared/themes/` JSON specs; Linux natively follows **Omarchy 4.6**, **KDE Plasma**, and **Caelestia** palettes. |
| **Material Design 3 Gallery** | Responsive grid grouped by date and source (screenshots, clipboard, drops, favorites) with multi-select batch actions. Auto-retention is anchored to **import time** with strict ownership checks so favorites and active cards are never swept. |

---

## Preview

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/demo-drawer.gif" alt="Linux floating drawer mode"><br>
      <sub><b>Floating Drawer</b> (Linux default, hover upper-right edge or trigger via shortcut)</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/preview-gallery.png" alt="Material Design 3 Gallery window"><br>
      <sub><b>Material Design 3 Gallery</b> (responsive grid, category filters, batch actions)</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <img src="docs/preview-settings.png" width="540" alt="Material Design 3 Settings window"><br>
      <sub><b>Material Design 3 Settings</b> (safe library migration, retention chips, capture rules & theme swatches)</sub>
    </td>
  </tr>
</table>

---

## Install

### Windows (10 / 11 x64)

1. Download `SnapShelf-<version>-win-x64.zip` from [Releases](https://github.com/quin-nqin46/snapshelf/releases/latest) and extract it to a permanent folder (e.g. `D:\Apps\SnapShelf\`).
2. Run `SnapShelf.exe` (self-contained .NET 8 build, no separate runtime required).
   > If Windows SmartScreen warns on first launch (unsigned open-source build), click **More info** → **Run anyway**.
3. Right-click the tray icon for **Start at login**, theme switching, and Settings. Default capture hotkey is `Ctrl+Shift+A` (customizable in Settings if another app owns it).

### Linux (Wayland + Quickshell)

1. Download and extract `snapshelf-<version>-linux.tar.gz` from [Releases](https://github.com/quin-nqin46/snapshelf/releases/latest), or `git clone` this repository.
2. Run from the extracted folder or repository root:

```sh
sh linux/install.sh
```

The installer never invokes `sudo` — it checks dependencies and prints your distro's install command when needed. Upgrades perform **atomic replacement with automatic rollback on startup failure** and preserve your custom desktop keybindings by default.

| Command | Action |
|---|---|
| `snapshelf` | Toggle drawer/rope (starts SnapShelf if not running; `xitu` alias also provided) |
| `snapshelf capture` | Trigger built-in capture (`Ctrl+Shift+A` by default) |
| `snapshelf gallery` / `snapshelf settings` | Open the Gallery / Settings window |
| `snapshelf quit` | Stop the running instance |
| `sh linux/install.sh --reconfigure` | Overwrite desktop shortcut & autostart snippets |
| `sh linux/install.sh --uninstall` | Remove app & installer hooks (keeps library & settings) |

<details>
<summary><b>Full Linux dependencies & optional tools</b></summary>

- **Required**: `quickshell` (`qs`), `python3` + `Pillow`, `wl-clipboard` (`wl-paste`/`wl-copy`), `inotify-tools` (`inotifywait`), `xdg-utils` (`xdg-open`), `glib2` (`gio` trash)
- **Optional**:
  - KDE Plasma: `spectacle`, `gdbus`, `dbus-python`, `PyGObject` (window click-capture & global shortcuts)
  - Hyprland / Sway / niri: `grim`, `slurp` (built-in capture)
  - Editors & dialogs: `satty` / `swappy`, `zenity` / `kdialog`, `libnotify`, `xdg-user-dirs`
- Check dependencies only: `sh linux/install.sh --check`

</details>

---

## Desktop Support

| Environment | Status | Notes |
|---|---|---|
| **Windows 10 / 11** | Full | Tray app, one rope per monitor, region/window/full-screen capture, mixed-DPI |
| **Hyprland** | Full | Native focus & fullscreen detection, click-window capture, **Omarchy 4.6** palette sync & **Omasnap** support |
| **Sway** | Full | Native focus & fullscreen detection, click-window capture |
| **niri, river & wlroots compositors** | Full | Focus/fullscreen via `wlr-foreign-toplevel`; region & full-screen capture |
| **KDE Plasma (Wayland)** | Full | KGlobalAccel shortcuts, Spectacle freeze + window click-capture & editing, KDE accent color sync |
| **Other `wlr-layer-shell` compositors** | Graceful fallback | Drawer/rope & auto-import work out of the box; falls back to pointer/primary screen |
| **GNOME / any X11 session** | Not supported | Missing `wlr-layer-shell` and Wayland clipboard watch protocols |

---

## Development

<details>
<summary><b>Repository layout</b></summary>

| Path | Contents |
|---|---|
| `windows/` | Windows client (.NET 8 / WPF, `Clothesline.csproj`, tests in `windows/tests/Xitu.Tests/`) |
| `linux/` | Linux client (Quickshell QML, `xitu_helper.py`, `xitu_lib/`, `manifest.txt`, `install.sh`, `dev.sh`) |
| `shared/themes/` | Shared rope theme specs (JSON) |
| `shared/tests/` | Cross-platform rule fixtures (JSON) shared by xunit and pytest |
| `docs/` | Demo GIFs and preview screenshots |

</details>

<details>
<summary><b>Building Windows from source</b></summary>

Requires .NET 8 SDK:

```sh
# Build on Windows
dotnet build windows/

# Cross-build on macOS / Linux
dotnet build windows/ -p:EnableWindowsTargeting=true

# Publish self-contained single-file executable (same as Releases)
dotnet publish windows/ -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true -o publish
```

Pushing a `v*` tag (e.g. `git tag v0.5.0 && git push origin v0.5.0`) triggers `.github/workflows/release.yml` to build, smoke-test, and publish both Windows and Linux release archives.

</details>

<details>
<summary><b>Linux isolated dev workflow & tests</b></summary>

```sh
# Run all Python unit tests (no Wayland session needed)
python3 -m pytest linux/tests/

# Launch from repo with an isolated XITU_DATA_DIR (never touches your real library)
sh linux/dev.sh
```

IPC commands (`snapshelf <cmd>` or `qs ipc -p linux call xitu <cmd>`):
`toggle` · `peek` · `clear` · `hang <path>` · `openLibrary` · `gallery` · `closeGallery` · `settings` · `capture` · `quit` · `setTheme <id>` · `themes` · `nextTheme` · `appInfo`

</details>

<details>
<summary><b>Omarchy / Caelestia integration & environment variables</b></summary>

- **Omarchy 4.6**: Exposes "Follow Omarchy" in Settings when `OMARCHY_PATH` is present (default for fresh setups without overwriting existing theme choices), watching both theme state and `~/.config/omarchy/shell.toml`.
- **Caelestia**: Ships `shared/themes/caelestia.json`; `linux/XituCore.qml` is decoupled for embedding in external Quickshell shells; supports `"drawerStyle": "edge"`.
- **Environment variables**:
  - `XITU_SCREENSHOT_DIR` / `OMASNAP_SCREENSHOT_DIR` / `OMARCHY_SCREENSHOT_DIR`: override watched screenshot directory (auto-attaches on first creation)
  - `XITU_DATA_DIR`: override data directory (default `${XDG_DATA_HOME:-~/.local/share}/Xitu`)
  - `XITU_UI`: override UI mode (`drawer` or `rope`)
  - `XITU_EDITOR`: custom editor command for long-press edit (supports `{}` placeholder)
  - `XITU_ACCENT_QML` / `XITU_ACCENT_STATE`: external accent color & light/dark state overrides

</details>

<details>
<summary><b>Configuration & data paths</b></summary>

- **Windows**: `%LOCALAPPDATA%\Xitu\` (`settings.json`, `state.json`, `log.txt`, `themes\`); default library `%USERPROFILE%\Pictures\系图\`.
- **Linux**: `${XDG_DATA_HOME:-~/.local/share}/Xitu/` (`settings.json`, `state.json`, `hashes.json`, `log.txt`, `themes/`); default library `~/Pictures/系图/` (or `系图/` under `xdg-user-dir PICTURES`).

</details>

---

## Credits & License

- Originally ported from Alejandro Buján's [Tendedero](https://github.com/alejandrobujan/tendedero) (MIT, full notice in [NOTICE](NOTICE)), with its own name and icon.
- Released under the [MIT License](LICENSE).
