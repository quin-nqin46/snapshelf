# DESIGN.md 与 SnapShelf 代码的 token 对照

本文件记录 Stitch Canvas 设计稿（项目 `SnapShelf 图库设计`，`projects/8321423225206096518`）的 `DESIGN.md` 与现有代码之间的映射关系、已落地部分和缺口。设计稿原文见同目录 `DESIGN.md`。

## 1. 已落地：两套内置主题

`shared/themes/cobalt.json`（浅色）与 `shared/themes/cobalt-dark.json`（深色）把设计稿里能由现有主题 JSON 表达的颜色带了进来。两个平台都会自动发现这两个文件（Linux 读目录，Windows 以 `themes/*.json` 嵌入）。

| DESIGN.md token | 浅色 | 深色 | 主题 JSON 字段 |
|---|---|---|---|
| primary / 品牌强调 | `#2557D6` | `#B5C4FF` | `accent` |
| primary（绳子、夹子实色） | `accent-strong` → `#2557D6` | `#B5C4FF` | `rope.color` / `clip.color` |
| surface / background | `#FAF8FF` | `#11131A` | `gallery.bg` |
| surface-container-lowest / container | `#FFFFFF` | `#1E1F27` | `frame.paper`、`hint.bg` |
| on-surface | `#191B23` | `#E2E1EC` | `hint.fg` |
| outline-variant | `#C3C5D7` | `#434654` | `hint.border` |
| surface-container-highest | — | `#282A32` | `ends.pinColor`（深色） |

## 2. 画廊配色是代码派生的，不在主题 JSON 里

`DESIGN.md` 里大量角色（on-surface-variant、card、hover、selected、danger、outline……）在代码里没有对应字段，而是由 `gallery.bg`、`frame.paper`、`hint.fg`、`accent` 计算出来，且两端公式不同：

| 角色 | Linux（`linux/ThemeEngine.qml`） | Windows（`windows/ThemeSpec.cs` `ResolveGallery`） |
|---|---|---|
| `galleryFg` / `fg` | 无系统调色板时硬编码 `#171922`（浅）/ `#fcfaff`（深） | 浅色固定 `#2E3440`（**忽略主题**）；深色取 `hint.fg` 并校验对比度 |
| 强调色 / 链接 | `clip.color` 派生 `galleryPrimary`，浅色可拿到钴蓝 | 浅色固定 `#B5302A`（**忽略 accent**）；深色取 `accent` |
| hover / selected | `stateLayer` 由前景色/强调色叠出 | 固定 `#F0E9DC` / `#EFDDD6`（浅）、`#1F252E` / `#262D38`（深），**与主题无关** |
| card / 卡纸 | `galleryFrame` 由 `gallery.bg` 与前景叠色 | `frame.paper` 叠在 `gallery.bg` 上 |
| muted 次要文字 | 由前景色叠出 | `#655F55`（浅）/ `#B2B6BE`（深） |
| danger | `#a52620`（浅）/ `#ffb4ab`（深） | 未在 `GalleryLook` 中单列 |

实际影响：只有 Linux 能把 `cobalt.json` 的钴蓝强调色用进画廊，Windows 浅色画廊仍会显示红链接和暖米色 hover/selected。这是两端派生公式分叉造成的，不是主题文件写错。

## 3. 缺口清单（设计稿有、代码里没有对应 token）

**颜色/主题结构**
- 主题 JSON 只描述绳子、夹子、相框、提示胶囊和 `gallery.bg`；`DESIGN.md` 的完整 M3 角色（secondary/tertiary/error、surface-container-*、outline、inverse-*）没有字段可放。
- 浅色下的 `on-surface`、`primary` 已写进 `cobalt.json` 的 `hint.fg` / `accent`，但 Windows 浅色画廊不会读取；hover/selected 两端都无法由主题控制。

**排版**
- `DESIGN.md` 定义 9 级字阶（Alatsi / Instrument Sans / Red Hat Mono，`label-sm` 12px）。
- Linux 用 `linux/fonts.js` 从系统中文字体里挑一个默认 UI 字体，字号在 QML 里写死 11–22px；Windows WPF 同理。没有跨端字阶。

**圆角 / 间距 / 动效**
- 设计稿：卡片圆角 16px、缩略图 12px，间距 4/8 栅格，motion 120ms / 220ms / 160ms。
- 代码：圆角在 QML/WPF 各处写死（8/10/12/13/18/20 等），Linux `galleryMotion: 150`、Windows `Motion.cs` 各自常量。

**布局与交互（设计稿新增，代码目前没有）**
- 224px 左侧分类导航栏（现有分类在底部/别处，没有独立 rail）。
- 64px 顶部工具栏：搜索框、来源/日期筛选芯片、多选批量栏、主题切换按钮（当前无搜索/筛选，主题切换在设置/托盘）。
- 300px 右侧详情抽屉（现有 `DrawerWindow` 是另一种抽屉，需要对齐）。
- 按日期分组的自适应网格与卡片悬浮快捷操作（复制/打开/收藏目前有部分操作，但没有悬浮条）。

## 4. 建议的后续改动

1. **P1 扩展主题 schema（真正让 token 落地）**：在 `shared/themes/*.json` 增加可选的 `gallery` 角色字段（如 `fg`、`fgDim`、`primary`、`hover`、`selected`、`outline`、`card`、`cardMuted`、`danger`），`windows/ThemeSpec.cs` 与 `linux/xitu_lib/themes.py` + `linux/ThemeEngine.qml` 同步读取，缺省时保持现有派生逻辑；补对比度单测。做完后 `cobalt.json` 能带全套 M3 角色，且两端一致。
2. **P2 共享设计 token**：新增 `shared/design-tokens.json` 收拢字阶、圆角、间距、动效时长，QML 与 WPF 各写一层映射，逐步替换写死常量。
3. **P3 功能对齐设计稿**：搜索/筛选工具栏、左侧导航 rail、右侧详情抽屉，逐项单独提 PR，避免和主题体系改动混在一起。

## 5. 验证记录

- 新主题通过 `linux/xitu_lib/themes.py` 的 `normalize_theme` 解析，字段完整。
- `python -m pytest linux/tests -q`：305 passed。
- 对比度复算：`cobalt.json` 强调色 `#2557D6` 在 `#FAF8FF` / `#F0E9DC` / `#EFDDD6` 上分别为 5.84 / 5.10 / 4.68；`cobalt-dark.json` 的 `#B5C4FF` 在 `#11131A` / `#1F252E` / `#262D38` 上分别为 10.87 / 9.03 / 8.12。
- 未在本机运行 Windows 构建与 WPF 测试（本机无 .NET SDK），Windows 侧仅按 `ThemeSpec.cs` 公式核对派生结果。
