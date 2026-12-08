<p align="center">
  <img src="windows/Assets/xitu-256.png" width="92" alt="系图图标">
</p>

<h1 align="center">SnapShelf（系图）</h1>

<p align="center">
  <b>把新截的图留在屏幕顶边，随手复制、打开，或直接拖进聊天框。</b><br>
  一款轻量、跨平台的桌面截图架与 Material Design 3 临时图库，支持 Windows 与 Linux (Wayland)。
</p>

<p align="center">
  <a href="https://github.com/quin-nqin46/snapshelf/releases/latest"><img src="https://img.shields.io/github/v/release/quin-nqin46/snapshelf?style=flat-square&color=3D6FE0&label=release" alt="最新版本"></a>
  <a href="https://github.com/quin-nqin46/snapshelf/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/quin-nqin46/snapshelf/build.yml?branch=main&style=flat-square&label=CI" alt="CI 状态"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-b5302a?style=flat-square" alt="MIT 许可"></a>
  <img src="https://img.shields.io/badge/Windows-.NET%208%20%2F%20WPF-2e3440?style=flat-square" alt="Windows">
  <img src="https://img.shields.io/badge/Linux-Wayland%20%2B%20Quickshell-c8a57a?style=flat-square" alt="Linux">
</p>

<p align="center">
  <a href="#安装">快速安装</a> ·
  <a href="#界面预览">界面预览</a> ·
  <a href="#核心特性">核心特性</a> ·
  <a href="#桌面支持">桌面支持</a> ·
  <a href="#从源码开发">从源码开发</a> ·
  <a href="README.md">English</a> · <b>简体中文</b>
</p>

<p align="center">
  <img src="docs/demo-rope.gif" width="760" alt="截图飞上绳子并切换主题">
</p>

---

## 核心特性

| 能力 | 说明 |
|---|---|
| **无感自动收图** | 自动监听截图目录（含 **Omasnap** / `grim` / `hyprshot` / 系统截图）与剪贴板图片，双端像素级去重；浏览器「复制图片」也能收，自动忽略与文字/表格一起复制的位图。 |
| **随手取用与直拖** | 悬停顶边展开：**单击复制**、**双击打开**、**长按编辑**、**直接拖进微信/浏览器/设计软件**；悬停点叉取下，原图安全留在图库。 |
| **双形态 + 生态配色** | 支持**浮动抽屉**与**模拟微风轻摆的绳子**两种形态；Windows/Linux 共用 `shared/themes/` JSON 主题，Linux 原生支持跟随 **Omarchy 4.6**、**KDE Plasma** 与 **Caelestia** 配色。 |
| **Material Design 3 图库** | 按日期与来源（截图 / 剪贴板 / 拖入 / 收藏）浏览、多选批量操作；自动清理默认按**入库时间**计算并带归属校验，收藏与挂在顶边的图永不误删。 |

---

## 界面预览

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/demo-drawer.gif" alt="Linux 浮动抽屉与悬停展开"><br>
      <sub><b>浮动抽屉模式</b>（Linux 默认，右上角悬停或快捷键唤出）</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/preview-gallery.png" alt="Material Design 3 图库窗口"><br>
      <sub><b>Material Design 3 图库</b>（响应式网格、分类筛选、批量操作）</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <img src="docs/preview-settings.png" width="540" alt="Material Design 3 设置窗口"><br>
      <sub><b>Material Design 3 设置页</b>（图库搬家、保留期 Chips、收图规则、界面模式与主题色标）</sub>
    </td>
  </tr>
</table>

---

## 安装

### Windows（10 / 11 x64）

1. 前往 [Releases](https://github.com/quin-nqin46/snapshelf/releases/latest) 下载 `SnapShelf-<版本>-win-x64.zip`，解压到固定目录（如 `D:\Apps\SnapShelf\`）。
2. 双击 `SnapShelf.exe` 运行（自包含 .NET 8 运行时，无需额外安装依赖）。
   > 首次运行若触发 SmartScreen 提示（无代码签名证书），点「更多信息」→「仍要运行」。
3. 右键右下角托盘图标可开启**开机自启**、切换主题或打开设置；默认截图热键 `Ctrl+Shift+A`（与微信/QQ 冲突时可在 设置 › 快捷键 中更换）。

### Linux（Wayland + Quickshell）

1. 前往 [Releases](https://github.com/quin-nqin46/snapshelf/releases/latest) 下载 `snapshelf-<版本>-linux.tar.gz` 解压，或 `git clone` 本仓库。
2. 在解压目录或仓库根目录执行：

```sh
sh linux/install.sh
```

脚本不会调用 `sudo`，缺包时会按你的发行版打印安装命令；支持**原地原子升级、自动停旧重启与启动失败自动回滚**，升级默认保留你的自定义快捷键。

| 常用命令 | 作用 |
|---|---|
| `snapshelf` | 展开 / 收起（未运行时自动启动；保留 `xitu` 兼容命令） |
| `snapshelf capture` | 触发自带截图（默认 `Ctrl+Shift+A`） |
| `snapshelf gallery` / `snapshelf settings` | 打开图库 / 设置窗口 |
| `snapshelf quit` | 退出当前实例 |
| `sh linux/install.sh --reconfigure` | 强制重写桌面快捷键与自启片段 |
| `sh linux/install.sh --uninstall` | 卸载程序与安装器配置（保留图库与设置） |

<details>
<summary><b>查看 Linux 完整依赖清单与可选工具</b></summary>

- **必需**：`quickshell`（`qs`）、`python3` + `Pillow`、`wl-clipboard`（`wl-paste`/`wl-copy`）、`inotify-tools`（`inotifywait`）、`xdg-utils`（`xdg-open`）、`glib2`（`gio` 进回收站）
- **可选（按桌面与功能增强）**：
  - KDE Plasma：`spectacle`、`gdbus`、`dbus-python`、`PyGObject`（窗口点选与全局快捷键）
  - Hyprland / Sway / niri：`grim`、`slurp`（自带截图）
  - 编辑器与对话框：`satty` / `swappy`（长按编辑）、`zenity` / `kdialog`（另存为与选目录）、`libnotify`（缺依赖通知）、`xdg-user-dirs`
- 只检查依赖不安装：`sh linux/install.sh --check`

</details>

---

## 桌面支持

| 桌面环境 | 支持度 | 说明 |
|---|---|---|
| **Windows 10 / 11** | 完整支持 | 托盘常驻、每屏独立绳子、框选/点窗口/全屏截图、多屏 DPI |
| **Hyprland** | 完整支持 | 原生聚焦屏、全屏抑制、点选窗口截图；支持 **Omarchy 4.6** 主题自动跟随与 **Omasnap** 收图 |
| **Sway** | 完整支持 | 原生聚焦屏、全屏抑制、点选窗口截图 |
| **niri / river 等 wlroots 系** | 完整支持 | 基于 `wlr-foreign-toplevel` 判定聚焦与全屏；框选/整屏截图 |
| **KDE Plasma（Wayland）** | 完整支持 | KGlobalAccel 全局快捷键、Spectacle 冻结当前屏并支持点选窗口与编辑、跟随 KDE 系统强调色 |
| **其他 `wlr-layer-shell` 合成器** | 通用降级 | 可正常挂绳/抽屉与自动收图；缺窗口协议时自动退回指针屏/首屏 |
| **GNOME / 任意 X11 会话** | 不支持 | 缺少 `wlr-layer-shell` 与 Wayland 剪贴板监听协议 |

---

## 从源码开发

<details>
<summary><b>仓库结构</b></summary>

| 路径 | 内容 |
|---|---|
| `windows/` | Windows 端（.NET 8 / WPF、`Clothesline.csproj`、单测 `windows/tests/Xitu.Tests/`） |
| `linux/` | Linux 端（Quickshell QML、`xitu_helper.py`、`xitu_lib/` 模块、`manifest.txt`、`install.sh`、`dev.sh`） |
| `shared/themes/` | 双端共享绳子主题（JSON） |
| `shared/tests/` | 双端共享规则夹具（JSON，xunit 与 pytest 共同执行） |
| `docs/` | 演示动图与预览截图 |

</details>

<details>
<summary><b>Windows 从源码构建与发布</b></summary>

需要 .NET 8 SDK：

```sh
# 本地构建
dotnet build windows/

# 在 macOS / Linux 上交叉构建
dotnet build windows/ -p:EnableWindowsTargeting=true

# 发布自包含单文件（与 Release 产物一致）
dotnet publish windows/ -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true -o publish
```

推送 `v*` 标签（如 `git tag v0.5.0 && git push origin v0.5.0`）会自动触发 `.github/workflows/release.yml` 打包双端产物、执行隔离冒烟测试并发布 GitHub Release。

</details>

<details>
<summary><b>Linux 隔离开发与单元测试</b></summary>

```sh
# 运行全部 Python 单测（无需 Wayland 环境）
python3 -m pytest linux/tests/

# 使用独立临时数据目录在真机隔离调试（不污染真实图库与设置）
sh linux/dev.sh
```

IPC 接口（`snapshelf <命令>` 或 `qs ipc -p linux call xitu <命令>`）：
`toggle` · `peek` · `clear` · `hang <路径>` · `openLibrary` · `gallery` · `closeGallery` · `settings` · `capture` · `quit` · `setTheme <id>` · `themes` · `nextTheme` · `appInfo`

</details>

<details>
<summary><b>可选：Omarchy / Caelestia 主题集成与环境变量</b></summary>

- **Omarchy 4.6**：检测到 `OMARCHY_PATH` 时主题列表提供「跟随 Omarchy」（全新配置默认启用，不覆盖老用户已有主题），自动监听主题状态与 `~/.config/omarchy/shell.toml`。
- **Caelestia**：内置 `shared/themes/caelestia.json`；`linux/XituCore.qml` 与界面解耦，可嵌入其他 Quickshell 外壳；支持 `"drawerStyle": "edge"` 贴边抽屉。
- **常用环境变量**：
  - `XITU_SCREENSHOT_DIR` / `OMASNAP_SCREENSHOT_DIR` / `OMARCHY_SCREENSHOT_DIR`：自定义监听的截图目录（按顺序优先，支持首次自动创建目录后补扫挂载）
  - `XITU_DATA_DIR`：覆盖数据目录（默认 `${XDG_DATA_HOME:-~/.local/share}/Xitu`）
  - `XITU_UI`：临时覆盖界面形态（`drawer` 或 `rope`）
  - `XITU_EDITOR`：自定义长按编辑器命令（支持 `{}` 占位符）
  - `XITU_ACCENT_QML` / `XITU_ACCENT_STATE`：外部强调色与明暗状态覆盖

</details>

<details>
<summary><b>配置与数据文件位置</b></summary>

- **Windows**：数据目录 `%LOCALAPPDATA%\Xitu\`（`settings.json`、`state.json`、`log.txt`、`themes\`），默认图库 `%USERPROFILE%\Pictures\系图\`。
- **Linux**：数据目录 `${XDG_DATA_HOME:-~/.local/share}/Xitu/`（`settings.json`、`state.json`、`hashes.json`、`log.txt`、`themes/`），默认图库 `~/Pictures/系图/`（或 `xdg-user-dir PICTURES` 下的 `系图/`）。

</details>

---

## 致谢与许可

- 系图最初移植自 Alejandro Buján 的 [Tendedero](https://github.com/alejandrobujan/tendedero)（MIT 许可，全文见 [NOTICE](NOTICE)），拥有独立名称与图标。
- 本项目按 [MIT License](LICENSE) 开源发布。
