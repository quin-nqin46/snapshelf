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
- `gallery.cardMuted` 已在 Linux 与 Windows 双端同步生效（显式值对比度 ≥ 4.5 优先，不足时回退自动派生）。

**排版**
- `shared/design-tokens.json` 已收拢 `DESIGN.md` 的 9 级字阶（`Alatsi` / `Instrument Sans` / `Red Hat Mono`，`label-sm` 12px）与角色映射；Linux（`ThemeEngine.textFont` + `fonts.js` 字体可用性回退）与 Windows（`DesignTokens` + `GalleryText`）已接入图库主要文本。

**圆角 / 间距 / 动效**
- `shared/design-tokens.json` 已统一卡片圆角 16px、缩略图 12px、4/8 间距栅格及动效时长（120ms / 220ms / 160ms）；Linux（`ThemeEngine.qml` / `GalleryWindow.qml` / `M3Button.qml`）与 Windows（`DesignTokens.cs` / `Motion.cs` / `GalleryWindow.cs`）已接入并替换图库核心写死常量。

**布局与交互（对照真机截图后的差异）**
- 左侧分类导航（全部/截图/剪贴板/拖入/文件/收藏）、底部保存策略卡片与设置入口、按日期分组（今天）和右上角全选/关闭，现有图库已经具备，设计稿与之一致。
- 64px 顶部工具栏里的搜索框、来源/日期筛选芯片、主题切换按钮目前没有（主题切换在设置/托盘）。
- 300px 右侧详情抽屉（现有 `DrawerWindow` 是另一种抽屉，需要对齐）。
- 卡片悬浮快捷操作条（复制/打开/收藏）目前部分操作有，但没有 hover 浮层。

## 4. 后续改动

1. ~~P1 扩展主题 schema~~（已完成）：可选 `gallery` 角色字段与对比度兜底已接入 Linux / Windows，`cobalt.json`、`cobalt-dark.json` 已带全套角色色。
2. ~~P2 共享设计 token~~（已完成）：新增 `shared/design-tokens.json` 收拢字阶、圆角、间距、动效时长，Linux（`xitu_lib/design_tokens.py` + `ThemeEngine.qml`）与 Windows（`DesignTokens.cs` + `Motion.cs`）双端接入并替换图库核心写死常量，同时在 Linux 补齐 `gallery.cardMuted`。
3. **P3 功能对齐设计稿**：搜索/筛选工具栏、卡片悬浮快捷操作条、300px 右侧详情抽屉，逐项单独提 PR，避免和主题/token 体系改动混在一起。

## 5. 验证记录

- P2 本地验证：`python -m pytest linux/tests -q` 共 319 passed（含 `test_design_tokens.py` 10 项，覆盖文件缺失、异常字段回退、主题切换、字体回退与 `gallery.cardMuted` 对比度）；本机无 `dotnet` / Qt / Quickshell，Windows `dotnet test windows/tests/Xitu.Tests` 与 Linux CI 交由 PR GitHub Actions 验证。
- P1 历史验证：`python -m pytest linux/tests -q`（309 passed）、`dotnet test windows/tests/Xitu.Tests`（256 passed）、对比度复算与 `quinn-linux` 无头 Sway + Quickshell 实测（0 行 QML 警告）。
