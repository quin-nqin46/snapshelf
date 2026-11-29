#!/bin/sh
# 系图 Linux 版安装脚本。在仓库或发布包的根目录运行：sh linux/install.sh
#
#   sh linux/install.sh            检查依赖，装到 ~/.local/share/Xitu/app，装命令 ~/.local/bin/xitu，
#                                  按桌面写开机自启和 Ctrl+Shift+A 截图：
#                                    Hyprland ~/.config/hypr/xitu.conf、Sway ~/.config/sway/xitu.conf（问要不要接进主配置），
#                                    niri 打印要加进 config.kdl 的几行，KDE 写 XDG 自启并登记全局快捷键
#   sh linux/install.sh --yes      不问，直接接进 hyprland.conf / sway config 并启动
#   sh linux/install.sh --check    只检查依赖，打印安装命令
#   sh linux/install.sh --uninstall  删掉程序、命令和上面写的配置（图库、设置、绳上条目都留着）
#
# 不会用 sudo 装任何东西：缺的包只打印安装命令，由你自己运行。
set -eu

SRC=$(cd "$(dirname "$0")/.." && pwd)
DATA_HOME=${XDG_DATA_HOME:-$HOME/.local/share}
APP="$DATA_HOME/Xitu/app"
BIN="$HOME/.local/bin"
CONFIG=${XDG_CONFIG_HOME:-$HOME/.config}
HYPR_DIR="$CONFIG/hypr"
HYPR_CONF="$HYPR_DIR/hyprland.conf"
XITU_CONF="$HYPR_DIR/xitu.conf"
SWAY_DIR="$CONFIG/sway"
SWAY_CONF="$SWAY_DIR/config"
SWAY_XITU="$SWAY_DIR/xitu.conf"
NIRI_DIR="$CONFIG/niri"
AUTOSTART="$CONFIG/autostart/xitu.desktop"
KDE_SHORTCUT_NAME=org.xitu.Capture.desktop
KDE_SHORTCUT="$DATA_HOME/applications/$KDE_SHORTCUT_NAME"
KDE_ACTION="['$KDE_SHORTCUT_NAME', '_launch', '系图截图', '系图截图']"
KDE_KEY=$((0x04000000 + 0x02000000 + 0x41))

mode=install
yes=0
for a in "$@"; do
    case "$a" in
        --check) mode=check ;;
        --uninstall) mode=uninstall ;;
        --yes|-y) yes=1 ;;
        -h|--help) sed -n '2,13p' "$0"| sed 's/^# \{0,1\}//'; exit 0 ;;
        *) echo "不认识的参数：$a（--help 看用法）" >&2; exit 2 ;;
    esac
done

say() { printf '%s\n' "$*"; }
have() { command -v "$1" >/dev/null 2>&1; }

# ---- 当前桌面 ----
# 支持 Hyprland、Sway、niri 和 KDE Plasma 的 Wayland 会话。
desktop=other
cur=$(printf '%s' "${XDG_CURRENT_DESKTOP:-}:${XDG_SESSION_DESKTOP:-}" | tr '[:upper:]' '[:lower:]')
if [ -n "${HYPRLAND_INSTANCE_SIGNATURE:-}" ]; then desktop=hyprland
elif [ -n "${SWAYSOCK:-}" ]; then desktop=sway
elif [ -n "${NIRI_SOCKET:-}" ]; then desktop=niri
else
    case "$cur" in
        *hyprland*) desktop=hyprland ;;
        *sway*) desktop=sway ;;
        *niri*) desktop=niri ;;
        *gnome*|*ubuntu*|*unity*|*pantheon*|*budgie*|*cinnamon*) desktop=gnome ;;
    esac
fi
if [ "$desktop" = other ]; then
    current=$(printf '%s' "${XDG_CURRENT_DESKTOP:-}" | tr '[:upper:]' '[:lower:]')
    case ":$current:${KDE_FULL_SESSION:-}:" in *:kde:*|*:true:) desktop=kde ;; esac
fi
x11=0
[ "${XDG_SESSION_TYPE:-}" = x11 ] && [ -z "${WAYLAND_DISPLAY:-}" ] && x11=1

# ---- 发行版和包名 ----
distro=other
if [ -r /etc/os-release ]; then
    # shellcheck disable=SC1091
    ids=$(. /etc/os-release; echo "${ID:-} ${ID_LIKE:-}")
    case " $ids " in
        *" arch "*|*" manjaro "*|*" endeavouros "*|*" cachyos "*) distro=arch ;;
        *" fedora "*|*" rhel "*) distro=fedora ;;
        *" opensuse"*|*" suse "*) distro=suse ;;
        *" alpine "*) distro=alpine ;;
        *" void "*) distro=void ;;
        *" nixos "*) distro=nixos ;;
        *" ubuntu "*) distro=ubuntu ;;
        *" debian "*) distro=debian ;;
    esac
fi

# 命令 → 包名。第二列 1 = 必需，0 = 可选
pkg_of() {
    case "$distro:$1" in
        *:qs) echo quickshell ;;
        arch:pillow|void:pillow) echo python-pillow ;;
        fedora:pillow) echo python3-pillow ;;
        suse:pillow) echo python3-Pillow ;;
        alpine:pillow) echo py3-pillow ;;
        *:pillow) echo python3-pil ;;
        *:wl-paste) echo wl-clipboard ;;
        *:inotifywait) echo inotify-tools ;;
        *:xdg-open) echo xdg-utils ;;
        debian:gio|ubuntu:gio|debian:gdbus|ubuntu:gdbus) echo libglib2.0-bin ;;
        suse:gio|suse:gdbus) echo glib2-tools ;;
        alpine:gio|void:gio|alpine:gdbus|void:gdbus) echo glib ;;
        *:gio|*:gdbus) echo glib2 ;;
        *:xdg-user-dir) echo xdg-user-dirs ;;
        *:grim) echo grim ;;
        *:slurp) echo slurp ;;
        debian:notify-send|ubuntu:notify-send) echo libnotify-bin ;;
        suse:notify-send) echo libnotify-tools ;;
        *:notify-send) echo libnotify ;;
        *) echo "$1" ;;
    esac
}

need_required=""
need_optional=""
check_one() {  # 命令 必需(1/0) 用途
    ok=0
    if [ "$1" = pillow ]; then
        have python3 && python3 -c 'import PIL' >/dev/null 2>&1 && ok=1
    else
        have "$1" && ok=1
    fi
    if [ $ok = 1 ]; then
        say "  ✓ $1"
    elif [ "$2" = 1 ]; then
        say "  ✗ $1（必需）$3"
        need_required="$need_required $(pkg_of "$1")"
    else
        say "  - $1（可选）$3"
        need_optional="$need_optional $(pkg_of "$1")"
    fi
}

check_deps() {
    say "检查依赖："
    if ! have python3; then
        say "  ✗ python3（必需）"
        need_required="$need_required python3"
    fi
    check_one qs 1 "Quickshell，界面运行时"
    check_one pillow 1 "Pillow，读写图片"
    check_one wl-paste 1 "剪贴板里的截图自动挂上"
    check_one inotifywait 1 "截图文件夹自动挂上"
    check_one xdg-open 1 "双击打开图片"
    check_one gio 1 "删除进回收站"
    if [ "$desktop" = kde ]; then
        check_one spectacle 0 "KDE 上的自带截图与编辑"
        check_one gdbus 0 "KDE 聚焦屏与全局快捷键登记"
    else
        check_one grim 0 "自带截图 Ctrl+Shift+A"
        check_one slurp 0 "自带截图框选"
    fi
    check_one xdg-user-dir 0 "找「图片」文件夹"
    check_one notify-send 0 "缺东西时弹通知"
    if [ $x11 = 1 ]; then
        say "  ! 现在是 X11 会话。系图只能在 Wayland 下运行（Hyprland、Sway、niri、KDE Plasma）。"
    else
        case "$desktop" in
            hyprland) say "  ✓ 桌面：Hyprland" ;;
            sway) say "  ✓ 桌面：Sway" ;;
            niri) say "  ✓ 桌面：niri" ;;
            kde) say "  ✓ 桌面：KDE Plasma" ;;
            gnome) say "  ! 桌面：GNOME 系。GNOME 不支持系图要用的 layer-shell 和剪贴板监听，系图在这里跑不起来。" ;;
            *) say "  ? 没认出桌面。支持 layer-shell 的 Wayland 合成器一般能用；多屏和全屏判断要合成器支持 wlr-foreign-toplevel。" ;;
        esac
    fi
    # wl-paste 和 wl-copy 同一个包，去重
    # shellcheck disable=SC2086
    req=$(printf '%s\n' $need_required | sort -u | xargs)
    # shellcheck disable=SC2086
    opt=$(printf '%s\n' $need_optional | sort -u | xargs)
    if [ -z "$req" ] && [ -z "$opt" ]; then say "依赖都齐了。"; return 0; fi
    say ""
    print_install "$req" "$opt"
    [ -z "$req" ]
}

print_install() {  # 必需包 可选包
    all=$(echo "$1 $2" | xargs)
    case "$distro" in
        arch) cmd="sudo pacman -S --needed $all" ;;
        fedora) cmd="sudo dnf install $all" ;;
        suse) cmd="sudo zypper install $all" ;;
        alpine) cmd="sudo apk add $all" ;;
        void) cmd="sudo xbps-install $all" ;;
        debian|ubuntu) cmd="sudo apt install $all" ;;
        nixos) cmd="" ;;
        *) cmd="" ;;
    esac
    if [ -n "$1" ]; then say "缺必需的包：$1"; fi
    if [ -n "$2" ]; then say "可选的包：$2"; fi
    if [ -n "$cmd" ]; then
        say "安装命令（不想要可选的就从里面删掉）："
        say "  $cmd"
    else
        say "请用你的包管理器安装上面这些包。"
    fi
    case " $all " in *" quickshell "*)
        case "$distro" in
            ubuntu) say "Ubuntu 官方源没有 quickshell：用 PPA avengemedia/danklinux，或见 https://quickshell.org/docs/guide/install-setup" ;;
            debian) say "quickshell 在 Debian testing / unstable 里；稳定版见 https://quickshell.org/docs/guide/install-setup" ;;
            fedora) say "quickshell 在 Fedora 44 及以后的官方源里；更早的版本用 COPR errornointernet/quickshell" ;;
            arch) ;;
            *) say "Quickshell 的安装方法见 https://quickshell.org/docs/guide/install-setup" ;;
        esac ;;
    esac
}

kde_accel() {
    method=$1
    shift
    gdbus call --session --timeout 2 --dest org.kde.kglobalaccel --object-path /kglobalaccel \
        --method "org.kde.KGlobalAccel.$method" "$@"
}

kde_register_shortcut() {
    mkdir -p "$(dirname "$KDE_SHORTCUT")"
    cat > "$KDE_SHORTCUT" <<EOF
[Desktop Entry]
Type=Application
Name=系图截图
Exec="$BIN/xitu" capture
NoDisplay=true
X-KDE-GlobalAccel-CommandShortcut=true
EOF
    have gdbus || return 1
    owner=$(kde_accel action "$KDE_KEY" 2>/dev/null) || return 1
    case "$owner" in
        "(['$KDE_SHORTCUT_NAME', '_launch',"*)
            say "KDE 截图快捷键 Ctrl+Shift+A 已登记。"
            return 0 ;;
        '(@as [],)'|'([],)') ;;
        *)
            say "KDE 快捷键 Ctrl+Shift+A 已被占用。"
            return 0 ;;
    esac
    kde_accel doRegister "$KDE_ACTION" >/dev/null 2>&1 || return 1
    # SetPresent | NoAutoloading = 6，只有 NoAutoloading 时按键不会生效。
    keys=$(kde_accel setShortcut "$KDE_ACTION" "[$KDE_KEY]" 6 2>/dev/null) || return 1
    [ "$keys" = "([$KDE_KEY],)" ] || return 1
    say "已登记 KDE 截图快捷键 Ctrl+Shift+A。"
}

# ---- 卸载 ----
if [ $mode = uninstall ]; then
    if have qs && [ -d "$APP/linux" ]; then
        qs ipc -p "$APP/linux" call xitu quit >/dev/null 2>&1 || true
    fi
    rm -rf "$APP"
    [ -f "$BIN/xitu" ] && grep -q 'Xitu/app' "$BIN/xitu" && rm -f "$BIN/xitu"
    rm -f "$XITU_CONF" "$SWAY_XITU" "$NIRI_DIR/xitu.kdl"
    if [ -f "$AUTOSTART" ] && grep -q 'xitu start' "$AUTOSTART"; then rm -f "$AUTOSTART"; fi
    if [ -f "$KDE_SHORTCUT" ]; then
        if ! have gdbus || ! kde_accel unRegister "$KDE_ACTION" >/dev/null 2>&1; then
            say "当前无法通过 D-Bus 注销 KDE 快捷键；可在 KDE 系统设置中移除「系图截图」。"
        fi
        rm -f "$KDE_SHORTCUT"
    fi
    if [ -f "$HYPR_CONF" ] && grep -q 'xitu.conf' "$HYPR_CONF"; then
        sed -i -e '/xitu\.conf/d' -e '/^# 系图$/d' "$HYPR_CONF"
        say "已从 hyprland.conf 去掉 source xitu.conf 那一行。"
    fi
    if [ -f "$SWAY_CONF" ] && grep -q 'xitu.conf' "$SWAY_CONF"; then
        sed -i -e '/xitu\.conf/d' -e '/^# 系图$/d' "$SWAY_CONF"
        say "已从 Sway 的 config 去掉 include xitu.conf 那一行。"
    fi
    if [ -f "$NIRI_DIR/config.kdl" ] && grep -q 'xitu' "$NIRI_DIR/config.kdl"; then
        say "niri 的 config.kdl 里还有系图的几行（spawn-at-startup 和 Ctrl+Shift+A），请自己删掉。"
    fi
    say "系图已卸载。图库（图片/系图）、设置和日志（$DATA_HOME/Xitu）都还在，不要了可以自己删。"
    exit 0
fi

if [ $mode = check ]; then
    check_deps
    exit $?
fi

# ---- 安装 ----
if [ ! -f "$SRC/linux/shell.qml" ] || [ ! -d "$SRC/shared/themes" ]; then
    say "找不到 linux/shell.qml 或 shared/themes。请在仓库或发布包解压出来的目录里运行：sh linux/install.sh" >&2
    exit 1
fi

deps_ok=1
check_deps || deps_ok=0
say ""

# 程序文件：linux/ 和 shared/ 保持仓库里的相对位置（助手按 ../shared/themes 找内置主题）
tmp="$APP.new"
rm -rf "$tmp"
mkdir -p "$tmp/linux" "$tmp/shared"
for f in "$SRC"/linux/*.qml "$SRC"/linux/*.js "$SRC"/linux/xitu_helper.py; do
    cp "$f" "$tmp/linux/"
done
cp -R "$SRC/shared/themes" "$tmp/shared/"
[ -f "$SRC/VERSION" ] && cp "$SRC/VERSION" "$tmp/"
rm -rf "$APP"
mv "$tmp" "$APP"
say "程序装到了 $APP"

# 命令 xitu：不带参数启动（已经在跑就切换界面），带参数转成 qs ipc call xitu ...
mkdir -p "$BIN"
cat > "$BIN/xitu" <<EOF
#!/bin/sh
# 系图启动器（install.sh 生成）。
#   xitu start   启动（开机自启用这个）
#   xitu         已经在跑就展开 / 收起，没在跑就启动
#   xitu capture | toggle | gallery | settings | clear | quit ...   发给正在跑的系图（qs ipc call xitu ...）
APP="$APP/linux"
if [ "\${1:-}" = start ]; then exec qs -p "\$APP"; fi
if [ \$# -eq 0 ]; then
    if qs ipc -p "\$APP" call xitu toggle >/dev/null 2>&1; then exit 0; fi
    exec qs -p "\$APP"
fi
exec qs ipc -p "\$APP" call xitu "\$@"
EOF
chmod +x "$BIN/xitu"
say "命令装到了 $BIN/xitu"
case ":$PATH:" in *":$BIN:"*) ;; *) say "（$BIN 不在 PATH 里；桌面配置里用的是完整路径，不受影响）" ;; esac

ask() {  # 提示 → 0 = 同意。--yes 时直接同意，不在终端里时不同意
    [ $yes = 1 ] && return 0
    [ -t 0 ] || return 1
    printf '%s [Y/n] ' "$1"
    read -r answer || return 1
    case "${answer:-y}" in y|Y|yes) return 0 ;; *) return 1 ;; esac
}

hook_into() {  # 主配置 要加的一行 桌面名：往主配置末尾接一行（已经接过就不动）
    if [ ! -f "$1" ]; then
        say "没找到 $1。要开机自启和快捷键，在你的 $3 配置里加一行：$2"
    elif grep -q 'xitu.conf' "$1"; then
        say "$3 的配置里已经接上了 xitu.conf。"
    elif ask "要在 $1 末尾加一行 $2 吗？"; then
        printf '\n# 系图\n%s\n' "$2" >> "$1"
        say "已加上。"
    else
        say "没改 $1。要开机自启和快捷键，就自己在里面加一行：$2"
    fi
}

# ---- 各桌面的开机自启和 Ctrl+Shift+A ----
# 当前桌面一定写；别的桌面有配置文件夹也写上，换桌面登录时也能用。

# Hyprland：单独一个文件，hyprland.conf 里 source 它，卸载时好删
if [ $desktop = hyprland ] || [ -d "$HYPR_DIR" ]; then
    mkdir -p "$HYPR_DIR"
    cat > "$XITU_CONF" <<EOF
# 系图（install.sh 生成，重新安装会覆盖；要改快捷键就改这里或在 hyprland.conf 里另绑）
exec-once = $BIN/xitu start
bind = CTRL SHIFT, A, exec, $BIN/xitu capture
EOF
    say "Hyprland 配置写到了 $XITU_CONF（开机自启，Ctrl+Shift+A 截图）"
    hook_into "$HYPR_CONF" "source = $XITU_CONF" Hyprland
fi

# Sway：同样单独一个文件，config 里 include 它
if [ $desktop = sway ] || [ -d "$SWAY_DIR" ]; then
    mkdir -p "$SWAY_DIR"
    cat > "$SWAY_XITU" <<EOF
# 系图（install.sh 生成，重新安装会覆盖；要改快捷键就改这里或在 config 里另绑）
exec $BIN/xitu start
bindsym Ctrl+Shift+a exec $BIN/xitu capture
EOF
    say "Sway 配置写到了 $SWAY_XITU（开机自启，Ctrl+Shift+A 截图）"
    if [ ! -f "$SWAY_CONF" ] && [ -f /etc/sway/config ]; then
        say "你还在用系统默认的 /etc/sway/config。先 cp /etc/sway/config $SWAY_CONF，再在末尾加一行：include $SWAY_XITU"
    else
        hook_into "$SWAY_CONF" "include $SWAY_XITU" Sway
    fi
fi

# niri：KDL 配置不好自动改，写一份片段并打印出来，由你加进 config.kdl
if [ $desktop = niri ] || [ -d "$NIRI_DIR" ]; then
    mkdir -p "$NIRI_DIR"
    cat > "$NIRI_DIR/xitu.kdl" <<EOF
// 系图（install.sh 生成）。把下面的内容加进 config.kdl：
// spawn-at-startup 放在最外层，Ctrl+Shift+A 那行放进已有的 binds { } 里。
spawn-at-startup "$BIN/xitu" "start"
binds {
    Ctrl+Shift+A { spawn "$BIN/xitu" "capture"; }
}
EOF
    if [ -f "$NIRI_DIR/config.kdl" ] && grep -q 'xitu' "$NIRI_DIR/config.kdl"; then
        say "niri 的 config.kdl 里已经有系图了。"
    else
        say "niri：把下面两处加进 $NIRI_DIR/config.kdl（也存在了 $NIRI_DIR/xitu.kdl）："
        say "  最外层：spawn-at-startup \"$BIN/xitu\" \"start\""
        say "  binds { } 里：Ctrl+Shift+A { spawn \"$BIN/xitu\" \"capture\"; }"
    fi
fi

# KDE 和没认出的桌面：写 XDG 自启文件。KDE 另用 KGlobalAccel 登记截图键。
if [ $desktop = kde ] || [ $desktop = other ]; then
    mkdir -p "$(dirname "$AUTOSTART")"
    cat > "$AUTOSTART" <<EOF
[Desktop Entry]
Type=Application
Name=系图
Comment=在屏幕顶边收集截图（install.sh 生成）
Exec=$BIN/xitu start
NoDisplay=true
EOF
    say "开机自启写到了 $AUTOSTART"
    if [ $desktop = kde ]; then
        if ! kde_register_shortcut; then
            say "无法自动登记截图快捷键。打开系统设置 › 键盘 › 快捷键，添加命令 $BIN/xitu capture 并绑定 Ctrl+Shift+A。"
        fi
    else
        say "截图快捷键：在你的桌面设置里把 Ctrl+Shift+A 绑到命令 $BIN/xitu capture。"
    fi
fi

# 在能跑的 Wayland 桌面里装的就顺手启动（重新加载配置不会再跑开机自启那一行）
can_start=0
if [ -n "${WAYLAND_DISPLAY:-}" ] && [ $desktop != gnome ]; then can_start=1; fi
if [ $deps_ok = 1 ] && [ $can_start = 1 ] && have qs; then
    if qs ipc -p "$APP/linux" call xitu themes >/dev/null 2>&1; then
        say "系图已经在运行；要用新装的版本，先 xitu quit 再 xitu。"
    else
        (setsid qs -p "$APP/linux" >/dev/null 2>&1 &) 2>/dev/null || (nohup qs -p "$APP/linux" >/dev/null 2>&1 &)
        say "系图已启动。运行 xitu 可展开或收起。"
    fi
elif [ $deps_ok = 0 ]; then
    say ""
    say "先把上面缺的必需包装上，再运行 xitu（或重新登录）。"
elif [ $desktop = gnome ] || [ $x11 = 1 ]; then
    say "装好了，但当前桌面跑不了系图；换到 Hyprland、Sway、niri 或 KDE Plasma（Wayland）登录后会自动启动。"
else
    say "运行 xitu 启动，或重新登录。"
fi
