# 路线图

目标是先统一两端的截图、剪贴板和图库功能，再逐步支持更多 Linux 桌面。界面可按平台分别设计。

## v0.1 两边一致

已完成：

- 默认外观统一为蓝绳 + 拍立得，Windows 支持切换主题，主题 JSON 两边共用（`shared/themes/`）
- 当时两端发布版共用绳子界面，Linux 的默认界面在 v0.4 改为抽屉
- 剪贴板规则、自动挂上设置（`Collect`）、过期清理、清空绳子、绳子容量两边一致
- Linux 设置窗口：图库位置（可搬图）、保存时间、自动挂上、主题
- Windows 单元测试（xunit）和主题预览图在 CI 上跑
- Linux 编辑：长按或右键「编辑」，`$XITU_EDITOR` → satty / swappy → xdg-open，存盘后卡片刷新
- Linux 自带截图：`ipc capture`（Hyprland 绑 Ctrl+Shift+A），slurp 框选 + grim；没装就提示改用系统截图键；截完从框选处飞上绳子，同 Windows
- 修顶部误触发：只有顶边中间挂照片的那一段感应，两角和标签页、标题栏不再触发（Windows 窄带从 20 降到 4 DIP）
- 卡片右键「另存为…」，两边都有
- 共用测试用例：`shared/tests/*.json`（剪贴板规则、绳子容量、顶边感应段、保存时间文字），xunit 和 pytest 都跑；CI 上 Linux 也跑 pytest

v0.1 的项目都做完了。

## v0.2 第一次正式发布

已完成：

- 正式下载包：推 `v*` 标签就由 `release.yml` 打包、冒烟测试并发 GitHub Release
- Windows 单文件自带 .NET 运行时，不用另装
- Linux 安装脚本 `linux/install.sh`：检查依赖并按发行版给出安装命令，装 `xitu` 命令，写 Hyprland 自启和 Ctrl+Shift+A；运行时缺必需的包会弹通知
- 小问题：界面字体按已装的挑（不再写死 HarmonyOS Sans SC）；截图文件夹认 `XDG_SCREENSHOTS_DIR` 和「图片」根目录（grim / grimblast / hyprshot 的默认位置），不再替用户建空文件夹；musl 上找得到 libc；图库空白页提示的截图键改成 Ctrl+Shift+A
- README 两个平台的下载与安装步骤

剩下：打 `v0.2.0` 标签发第一个版本。

## v0.3 Linux 跨桌面

已完成：

- 支持 Hyprland、Sway、niri，开始适配 KDE（进展见 v0.4）。运行环境为 Wayland，GNOME 尚未支持
- 聚焦屏和全屏判断抽到 `linux/Desktop.qml`：Hyprland / Sway（I3）/ wlr-foreign-toplevel / 鼠标最近停过的屏
- 自带截图点窗口：Hyprland 和 Sway 都有预设窗口框
- 安装脚本按桌面写自启和 Ctrl+Shift+A：Hyprland、Sway 自动接进配置，niri 打印要加的两行，KDE 写 XDG 自启并说明快捷键

CI 上验证过的（`.github/workflows/build.yml`）：

- Sway（无头）：整套界面测试，加上「全屏时不放下绳子」「两块屏时在聚焦的那块放下」
- niri（嵌在无头 Sway 里）：启动、放下绳子、全屏时不放下、图库
- KDE 的 KWin（`kwin_wayland --virtual`，两块虚拟屏）：启动、放下绳子、图库，没有 QML 报错；全屏时会放下（已知限制）
- 安装脚本：Hyprland、Sway、niri、KDE 的配置写入与卸载（Release 冒烟测试）

未验证（CI 做不到）：

- Hyprland 上的跨桌面改动：Hyprland 要显卡的渲染节点（/dev/dri），GitHub 的跑器没有，起不来（试过嵌在无头 Sway 里）。逻辑沿用 v0.2 的 Hyprland 代码，只是挪进了 `DesktopHyprland.qml`
- niri 多屏时的聚焦屏判断（嵌套运行只有一块屏）
- 当时 KDE 尚未验证剪贴板和拖放，原有 grim 截图链也需要另接 KWin 支持的截图工具
- 真机上的开机自启和 Ctrl+Shift+A 绑定

## v0.4 KDE 适配与 Linux 默认抽屉

- Quinn 于 2026-11-29 决定，Linux 默认使用右上角的浮动抽屉，设置可切换到绳子，Windows 继续使用绳子。这是有意保留的平台差异。贴边抽屉与 Caelestia 嵌入样式保留。
- KWin 后端按需通过 D-Bus 查询活动输出。查询失败或超过 500 毫秒时使用指针最近停过的屏。顶边感应条在 Top 层，由 KWin 的活动全屏窗口遮挡。界面主体与图库仍在 Overlay 层，主动唤出在全屏下有效。
- KDE 截图先用 Spectacle 冻结活动屏，再在系图中点窗口、拖框或点空白截整屏。Esc 或右键取消。截图从选区飞到抽屉大图或绳子的挂点。冻结失败时回退到 Spectacle 框选，从目标屏中央飞入。编辑继续使用 Spectacle。安装脚本登记 Ctrl+Shift+A，保留已有绑定并在卸载时注销系图快捷键。
- 抽屉、图库和设置跟随 Caelestia 或 KDE 配色，KDE 的绳子强调色也可跟随系统。抽屉按屏幕缩放倍率解码缩略图，剪贴板导入按最近 15 秒的图片像素去重。

验证状态

- 移植前的 KDE 分支已在 CachyOS、Plasma 6.8.3、Quickshell 0.3.2 真机验证剪贴板、拖放、快捷键登记和全屏遮挡。v0.3 已通过上面列出的 CI 用例。
- helper 测试覆盖 KWin 窗口筛选、跨屏坐标与分数缩放裁剪。CI 已配置 Sway 默认抽屉冒烟、原有绳子测试，以及 KWin 感应条层级、缺 Spectacle 提示和冻结浮层的检查。
- 2026-11-29 已在 CachyOS、Plasma 6.8.3 真机（外接屏分数缩放 1.1）验证：快捷键截图的冻结浮层、点窗口截窗口、拖框、Esc 取消，浮动抽屉、另存为、Spectacle 编辑后刷新、设置与图库跟随深色配色、全屏下顶边不误弹。截图浮层在 KWin 下以 `dock` 命名空间、透明底色映射，避免窗口动画和整屏闪烁。
- 仍待验证：双屏快捷键落点、两级截图回退、安装脚本在真机上的快捷键登记与卸载（CI 已用 D-Bus 替身覆盖），以及 Hyprland 上的默认抽屉。

## 以后再看

- 截图备注（v0.3 之后）

不做：悬停放大预览。
