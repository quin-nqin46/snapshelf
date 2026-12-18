# DESIGN.md 与 SnapShelf 代码的 token 对照

本文件记录 Stitch Canvas 设计稿（项目 `SnapShelf 图库设计`，`projects/8321423225206096518`）的 `DESIGN.md` 与现有代码之间的映射关系、已落地部分和缺口。设计稿原文见同目录 `DESIGN.md`。

## 1. 已落地：两套内置主题

`shared/themes/cobalt.json`（浅色）与 `shared/themes/cobalt-dark.json`（深色）把设计稿的颜色带进了主题 JSON。两个平台都会自动发现这两个文件（Linux 读目录，Windows 以 `themes/*.json` 嵌入）。

| DESIGN.md token | 浅色 | 深色 | 主题 JSON 字段 |
|---|---|---|---|
| primary / 品牌强调 | `#2557D6` | `#B5C4FF` | `accent`、`gallery.primary` |
| primary（绳子、夹子实色） | `accent-strong` → `#2557D6` | `#B5C4FF` | `rope.color` / `clip.color` |
| surface / background | `#FAF8FF` | `#11131A` | `gallery.bg` |
| surface-container-lowest / container | `#FFFFFF` | `#1E1F27` | `frame.paper`、`hint.bg`、`gallery.card` |
| surface-container-low / high | `#F3F3FE` / `#E8E7F2` | `#1E1F27` / `#282A32` | `gallery.hover` / `gallery.selected` |
| on-surface | `#191B23` | `#E2E1EC` | `hint.fg`、`gallery.fg` |
| on-surface-variant | `#434654` | `#C3C5D7` | `gallery.muted`、`gallery.cardMuted` |
| outline-variant | `#C3C5D7` | `#434654` | `hint.border`、`gallery.outline` |
| error | `#BA1A1A` | `#FFB4AB` | `gallery.danger` |
| surface-container-highest | — | `#282A32` | `ends.pinColor`（深色） |

## 2. 画廊配色：显式角色优先，缺省仍自动派生

主题 JSON 的 `gallery` 支持可选角色字段（`fg`、`muted`、`primary`、`hover`、`selected`、`outline`、`card`、`cardMuted`、`danger`），Linux（`linux/xitu_lib/themes.py` + `linux/ThemeEngine.qml`）与 Windows（`windows/ThemeSpec.cs`）同步读取：

- 显式写了颜色且文字色在底色 / hover / selected 上对比度 ≥ 4.5（`cardMuted` 在 `card` 上 ≥ 4.5）时，直接使用该角色色；否则退回自动派生。
- `hover` / `selected` / `card` 支持带透明度的颜色，会叠在 `gallery.bg` 上。
- 不写这些字段的主题（现有内置四套、自定义主题）行为不变，仍走原来的派生公式。
- 系统调色板（omarchy / caelestia / KDE）生效时，底色仍以系统 surface 为准，显式角色色优先。

没有显式字段时，两端原有派生逻辑仍有差异：

| 角色 | Linux 缺省 | Windows 缺省 |
|---|---|---|
| `fg` | 无系统调色板时 `#171922`（浅）/ `#fcfaff`（深） | 浅色 `#2E3440`；深色取 `hint.fg` 并校验对比度 |
| 强调色 / 链接 | `clip.color` / `rope.color` 派生 | 浅色 `#B5302A`；深色取 `accent` |
| hover / selected | 由前景色/强调色叠出 | `#F0E9DC` / `#EFDDD6`（浅）、`#1F252E` / `#262D38`（深） |
| card | 由 `gallery.bg` 与前景叠色 | `frame.paper` 叠在 `gallery.bg` 上 |
| muted | 由前景色叠出 | `#655F55`（浅）/ `#B2B6BE`（深） |

## 3. 缺口清单（设计稿有、代码里没有对应 token）

**颜色/主题结构**
- 主题 JSON 现已覆盖图库主色与交互角色；`DESIGN.md` 的其余 M3 角色（secondary/tertiary/error 各容器、inverse-*）仍没有字段，也暂无使用场景。
- `gallery.cardMuted` 只在 Windows 生效（Linux 卡片文字复用 `fg`/`muted`）。

**排版**
- `DESIGN.md` 定义 9 级字阶（Alatsi / Instrument Sans / Red Hat Mono，`label-sm` 12px）。
- Linux 用 `linux/fonts.js` 从系统中文字体里挑一个默认 UI 字体，字号在 QML 里写死 11–22px；Windows WPF 同理。没有跨端字阶。

**圆角 / 间距 / 动效**
- 设计稿：卡片圆角 16px、缩略图 12px，间距 4/8 栅格，motion 120ms / 220ms / 160ms。
- 代码：圆角在 QML/WPF 各处写死（8/10/12/13/18/20 等），Linux `galleryMotion: 150`、Windows `Motion.cs` 各自常量。

**布局与交互（对照真机截图后的差异）**
- 左侧分类导航（全部/截图/剪贴板/拖入/文件/收藏）、底部保存策略卡片与设置入口、按日期分组（今天）和右上角全选/关闭，现有图库已经具备，设计稿与之一致。
- 64px 顶部工具栏里的搜索框、来源/日期筛选芯片、主题切换按钮目前没有（主题切换在设置/托盘）。
- 300px 右侧详情抽屉（现有 `DrawerWindow` 是另一种抽屉，需要对齐）。
- 卡片悬浮快捷操作条（复制/打开/收藏）目前部分操作有，但没有 hover 浮层。

## 4. 后续改动

1. ~~P1 扩展主题 schema~~（已完成）：可选 `gallery` 角色字段与对比度兜底已接入 Linux / Windows，`cobalt.json`、`cobalt-dark.json` 已带全套角色色。
2. **P2 共享设计 token**：新增 `shared/design-tokens.json` 收拢字阶、圆角、间距、动效时长，QML 与 WPF 各写一层映射，逐步替换写死常量。
3. **P3 功能对齐设计稿**：搜索/筛选工具栏、左侧导航 rail、右侧详情抽屉，逐项单独提 PR，避免和主题体系改动混在一起。

## 5. 验证记录

- `python -m pytest linux/tests -q`：309 passed（含新增的 gallery 角色字段归一化用例）。
- `dotnet test windows/tests/Xitu.Tests`：256 passed（含显式角色覆盖、低对比度回退、透明叠色、cobalt 主题角色断言）。
- 对比度复算：`cobalt.json` 的 `fg`/`muted`/`primary` 在 `#FAF8FF` / `#F3F3FE` / `#E8E7F2` 上最低 5.02；`cobalt-dark.json` 最低 8.37；`cardMuted` 9.36 / 9.60；`danger` 6.13 / 10.93。
- 本机无 Qt/Quickshell；在 `quinn-linux` 用无头 Sway + Quickshell 跑了 `linux/tests/ui/drive.py`，切换 `cobalt` / `cobalt-dark` 截取图库，日志 QML 警告 0 行；浅色干净、深色无刺眼高亮，确认采用。
