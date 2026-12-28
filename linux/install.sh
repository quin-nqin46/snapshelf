#!/bin/sh
# 系图 Linux 版安装与升级脚本。在仓库或发布包的根目录运行：sh linux/install.sh
#
#   sh linux/install.sh                安装或升级到 ~/.local/share/Xitu/app，安装命令 ~/.local/bin/xitu；
#                                      首次安装按桌面写开机自启和 Ctrl+Shift+A 截图，升级默认保留用户自定义配置
#   sh linux/install.sh --yes          非交互自动确认接进 hyprland.conf / sway config
#   sh linux/install.sh --reconfigure  升级时强制重写桌面配置片段（会覆盖自定义快捷键）
#   sh linux/install.sh --no-start     只安装/升级文件，不自动启动或重启系图
#   sh linux/install.sh --check        只检查依赖，打印安装命令
#   sh linux/install.sh --uninstall    删掉程序、命令和安装器写入的配置（图库、设置和日志都保留）
#
# 不会用 sudo 装任何东西：缺的包只打印安装命令，由你自己运行。
set -eu

SRC=$(cd "$(dirname "$0")/.." && pwd)
DATA_HOME=${XDG_DATA_HOME:-$HOME/.local/share}
APP="$DATA_HOME/Xitu/app"
BIN="$HOME/.local/bin"
QS_LINK="$BIN/snapshelf-qs"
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
MANIFEST="$SRC/linux/manifest.txt"
LOCK_DIR="$DATA_HOME/Xitu/.install.lock"

mode=install
yes=0
reconfigure=0
no_start=0
for a in "$@"; do
    case "$a" in
        --check) mode=check ;;
        --uninstall) mode=uninstall ;;
        --yes|-y) yes=1 ;;
        --reconfigure) reconfigure=1 ;;
        --no-start) no_start=1 ;;
        -h|--help) sed -n '2,14p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
        *) echo "不认识的参数：${a}（--help 看用法）" >&2; exit 2 ;;
    esac
done

say() { printf '%s\n' "$*"; }
have() { command -v "$1" >/dev/null 2>&1; }

# 统一解析实际使用的 qs 与 python3，依赖检查与生成启动器绑定同一解释器
QS_BIN=${XITU_QS:-$(command -v qs 2>/dev/null || true)}
PY_BIN=${XITU_PYTHON:-$(command -v python3 2>/dev/null || true)}

# ---- 安装锁与清理 ----
LOCK_HELD=0
STAGE_DIR=""
cleanup() {
    if [ -n "$STAGE_DIR" ] && [ -d "$STAGE_DIR" ]; then
        rm -rf "$STAGE_DIR"
    fi
    if [ "$LOCK_HELD" = 1 ]; then
        rm -rf "$LOCK_DIR"
    fi
}
trap cleanup EXIT INT TERM

acquire_lock() {
    mkdir -p "$DATA_HOME/Xitu"
    if mkdir "$LOCK_DIR" 2>/dev/null; then
        printf '%s\n' "$$" > "$LOCK_DIR/pid" 2>/dev/null || true
        LOCK_HELD=1
        return 0
    fi
    old_pid=$(cat "$LOCK_DIR/pid" 2>/dev/null || true)
    if [ -n "$old_pid" ] && ! kill -0 "$old_pid" 2>/dev/null; then
        rm -rf "$LOCK_DIR"
        if mkdir "$LOCK_DIR" 2>/dev/null; then
            printf '%s\n' "$$" > "$LOCK_DIR/pid" 2>/dev/null || true
            LOCK_HELD=1
            return 0
        fi
    fi
    say "另一个系图安装/卸载进程正在运行（锁：${LOCK_DIR}）。" >&2
    exit 1
}

# ---- 当前桌面 ----
# 支持 Hyprland、Sway、niri、KDE Plasma 及其他支持 wlr-layer-shell 的 Wayland 会话。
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
        [ -n "$PY_BIN" ] && "$PY_BIN" -c 'import PIL' >/dev/null 2>&1 && ok=1
    elif [ "$1" = qs ]; then
        [ -n "$QS_BIN" ] && [ -x "$QS_BIN" ] && ok=1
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
    if [ -z "$PY_BIN" ]; then
        say "  ✗ python3（必需）"
        need_required="$need_required python3"
    else
        say "  ✓ python3 ($PY_BIN)"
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

# 按精确目标行移除安装器写入的 hook 行（以及紧邻其前的 "# 系图" 注释），不误删用户其他行
remove_hook_line() {  # 配置文件 精确包含目标路径的串
    cfg=$1
    target=$2
    [ -f "$cfg" ] || return 1
    grep -Fq "$target" "$cfg" || return 1
    tmp_cfg=$(mktemp "${cfg}.xitu.XXXXXX")
    awk -v tgt="$target" '
        {
            if (prev_comment) {
                if (index($0, tgt) > 0) {
                    prev_comment = 0
                    next
                }
                print "# 系图"
                prev_comment = 0
            }
            if ($0 == "# 系图") {
                prev_comment = 1
                next
            }
            if (index($0, tgt) > 0) {
                next
            }
            print
        }
        END {
            if (prev_comment) print "# 系图"
        }
    ' "$cfg" > "$tmp_cfg"
    mv "$tmp_cfg" "$cfg"
    return 0
}

# 读取 manifest.txt 复制全部运行时文件，缺文件立即失败
stage_from_manifest() {  # 源根目录 目标暂存目录
    src_root=$1
    dst_root=$2
    if [ ! -f "$MANIFEST" ]; then
        say "找不到发布清单 $MANIFEST" >&2
        return 1
    fi
    while IFS= read -r raw || [ -n "$raw" ]; do
        entry=$(printf '%s' "$raw" | sed 's/#.*$//' | xargs)
        [ -z "$entry" ] && continue
        src_item="$src_root/$entry"
        if [ ! -e "$src_item" ]; then
            say "发布清单中的文件缺失：$entry" >&2
            return 1
        fi
        dst_item="$dst_root/$entry"
        mkdir -p "$(dirname "$dst_item")"
        if [ -d "$src_item" ]; then
            cp -R "$src_item" "$dst_item"
        else
            cp "$src_item" "$dst_item"
        fi
    done < "$MANIFEST"
    cp "$MANIFEST" "$dst_root/linux/manifest.txt"
    [ -f "$src_root/VERSION" ] && cp "$src_root/VERSION" "$dst_root/"
    return 0
}

ipc_alive() {  # qs_bin app_linux_dir
    [ -n "$1" ] && [ -d "$2" ] && "$1" ipc -p "$2" call xitu themes >/dev/null 2>&1
}

wait_stopped() {  # qs_bin app_linux_dir
    i=0
    while [ "$i" -lt 30 ]; do
        if ! ipc_alive "$1" "$2"; then return 0; fi
        sleep 0.1
        i=$((i + 1))
    done
    return 1
}

wait_started() {  # qs_bin app_linux_dir
    i=0
    while [ "$i" -lt 30 ]; do
        if "$1" ipc -p "$2" call xitu appInfo >/dev/null 2>&1 || ipc_alive "$1" "$2"; then
            return 0
        fi
        sleep 0.1
        i=$((i + 1))
    done
    return 1
}

start_detached() {  # bin_path
    (setsid "$1" start >/dev/null 2>&1 &) 2>/dev/null || (nohup "$1" start >/dev/null 2>&1 &)
}

# ---- 卸载 ----
if [ "$mode" = uninstall ]; then
    acquire_lock
    if [ -n "$QS_BIN" ] && [ -d "$APP/linux" ]; then
        "$QS_BIN" ipc -p "$APP/linux" call xitu quit >/dev/null 2>&1 || true
        wait_stopped "$QS_BIN" "$APP/linux" || true
    fi
    rm -rf "$APP"
    [ -f "$BIN/snapshelf" ] && grep -q 'Xitu/app' "$BIN/snapshelf" && rm -f "$BIN/snapshelf"
    if [ -L "$BIN/xitu" ]; then rm -f "$BIN/xitu"; elif [ -f "$BIN/xitu" ] && grep -q 'Xitu/app' "$BIN/xitu"; then rm -f "$BIN/xitu"; fi
    [ -L "$QS_LINK" ] && rm -f "$QS_LINK"
    rm -f "$XITU_CONF" "$SWAY_XITU" "$NIRI_DIR/xitu.kdl"
    if [ -f "$AUTOSTART" ] && grep -q 'xitu start' "$AUTOSTART"; then rm -f "$AUTOSTART"; fi
    if [ -f "$KDE_SHORTCUT" ]; then
        if ! have gdbus || ! kde_accel unRegister "$KDE_ACTION" >/dev/null 2>&1; then
            say "当前无法通过 D-Bus 注销 KDE 快捷键；可在 KDE 系统设置中移除「系图截图」。"
        fi
        rm -f "$KDE_SHORTCUT"
    fi
    if remove_hook_line "$HYPR_CONF" "$XITU_CONF"; then
        say "已从 hyprland.conf 去掉 source ${XITU_CONF}。"
    fi
    if remove_hook_line "$SWAY_CONF" "$SWAY_XITU"; then
        say "已从 Sway 的 config 去掉 include ${SWAY_XITU}。"
    fi
    if [ -f "$NIRI_DIR/config.kdl" ] && grep -q 'xitu' "$NIRI_DIR/config.kdl"; then
        say "niri 的 config.kdl 里还有系图的几行（spawn-at-startup 和 Ctrl+Shift+A），请自己删掉。"
    fi
    say "系图已卸载。图库（图片/系图）、设置和日志（$DATA_HOME/Xitu）都还在，不要了可以自己删。"
    exit 0
fi

if [ "$mode" = check ]; then
    check_deps
    exit $?
fi

# ---- 安装 / 升级 ----
if [ ! -f "$SRC/linux/shell.qml" ] || [ ! -d "$SRC/shared/themes" ] || [ ! -f "$MANIFEST" ]; then
    say "找不到 linux/shell.qml、shared/themes 或 linux/manifest.txt。请在仓库或发布包解压出来的目录里运行：sh linux/install.sh" >&2
    exit 1
fi

acquire_lock

deps_ok=1
check_deps || deps_ok=0
say ""

is_upgrade=0
was_running=0
BACKUP_DIR=""
if [ -d "$APP" ]; then
    is_upgrade=1
    if ipc_alive "$QS_BIN" "$APP/linux"; then
        was_running=1
        say "检测到系图正在运行，先停止旧实例再切换版本…"
        "$QS_BIN" ipc -p "$APP/linux" call xitu quit >/dev/null 2>&1 || true
        wait_stopped "$QS_BIN" "$APP/linux" || true
    fi
fi

# 按 manifest.txt 准备暂存目录（任一文件缺失直接失败，绝不碰现有 $APP）
STAGE_DIR=$(mktemp -d "$DATA_HOME/Xitu/app.stage.XXXXXX")
stage_from_manifest "$SRC" "$STAGE_DIR"

# 原子切换：先备份旧版本，再移入新版本
if [ "$is_upgrade" = 1 ]; then
    BACKUP_DIR=$(mktemp -d "$DATA_HOME/Xitu/app.prev.XXXXXX")
    rmdir "$BACKUP_DIR"
    mv "$APP" "$BACKUP_DIR"
fi
if ! mv "$STAGE_DIR" "$APP"; then
    if [ -n "$BACKUP_DIR" ] && [ -d "$BACKUP_DIR" ]; then
        mv "$BACKUP_DIR" "$APP" || true
    fi
    say "切换到新版本目录失败，已恢复旧版本。" >&2
    exit 1
fi
STAGE_DIR=""
say "程序装到了 $APP"

# 生成主启动器 $BIN/snapshelf（绑定实际解析出的 qs 与 python3，原子替换），并建 $BIN/xitu 兼容软链。
# 用独立软链名 snapshelf-qs 启动 Quickshell，避免进程名停留在裸 qs/quickshell
# 与依赖 `pgrep -x 'quickshell|qs|hyprlock'` 的锁屏恢复脚本（如 Omarchy）冲突。
mkdir -p "$BIN"
LAUNCHER_QS="$QS_BIN"
if [ -n "$QS_BIN" ] && [ -x "$QS_BIN" ]; then
    if [ "$QS_BIN" != "$QS_LINK" ]; then
        ln -sf "$QS_BIN" "$QS_LINK"
    fi
    LAUNCHER_QS="$QS_LINK"
fi
launcher_tmp=$(mktemp "$BIN/.snapshelf.XXXXXX")
cat > "$launcher_tmp" <<EOF
#!/bin/sh
# SnapShelf（系图）启动器（install.sh 生成）。
#   snapshelf start   启动（开机自启用这个）
#   snapshelf         已经在跑就展开 / 收起，没在跑就启动
#   snapshelf capture | toggle | gallery | settings | clear | quit ...   发给正在跑的实例
APP="$APP/linux"
QS_BIN="\${XITU_QS:-$LAUNCHER_QS}"
if [ -z "\$QS_BIN" ] || [ ! -x "\$QS_BIN" ]; then
    QS_BIN=\$(command -v qs 2>/dev/null || echo qs)
fi
PY_BIN="\${XITU_PYTHON:-$PY_BIN}"
if [ -z "\$PY_BIN" ] || [ ! -x "\$PY_BIN" ]; then
    PY_BIN=\$(command -v python3 2>/dev/null || echo python3)
fi
export XITU_PYTHON="\$PY_BIN"
export QS_APP_ID=io.github.quin_nqin46.SnapShelf
if [ "\${1:-}" = start ]; then exec "\$QS_BIN" -p "\$APP"; fi
if [ \$# -eq 0 ]; then
    if "\$QS_BIN" ipc -p "\$APP" call xitu toggle >/dev/null 2>&1; then exit 0; fi
    exec "\$QS_BIN" -p "\$APP"
fi
exec "\$QS_BIN" ipc -p "\$APP" call xitu "\$@"
EOF
chmod +x "$launcher_tmp"
mv "$launcher_tmp" "$BIN/snapshelf"
ln -sf "$BIN/snapshelf" "$BIN/xitu"
say "命令装到了 $BIN/snapshelf（已创建兼容软链 $BIN/xitu）"
case ":$PATH:" in *":$BIN:"*) ;; *) say "（$BIN 不在 PATH 里；桌面配置里用的是完整路径，不受影响）" ;; esac

ask() {  # 提示 → 0 = 同意。--yes 时直接同意，不在终端里时不同意
    [ $yes = 1 ] && return 0
    [ -t 0 ] || return 1
    printf '%s [Y/n] ' "$1"
    read -r answer || return 1
    case "${answer:-y}" in y|Y|yes) return 0 ;; *) return 1 ;; esac
}

hook_into() {  # 主配置 要加的一行 桌面名 精确路径
    if [ ! -f "$1" ]; then
        say "没找到 $1。要开机自启和快捷键，在你的 $3 配置里加一行：$2"
    elif grep -Fq "$4" "$1"; then
        say "$3 的配置里已经接上了 $4。"
    elif ask "要在 $1 末尾加一行 $2 吗？"; then
        printf '\n# 系图\n%s\n' "$2" >> "$1"
        say "已加上。"
    else
        say "没改 $1。要开机自启和快捷键，就自己在里面加一行：$2"
    fi
}

# ---- 各桌面的开机自启和 Ctrl+Shift+A ----
# 升级默认保留用户自定义配置片段，传 --reconfigure 时强制重写。

# Hyprland
if [ "$desktop" = hyprland ] || [ -d "$HYPR_DIR" ]; then
    mkdir -p "$HYPR_DIR"
    if [ ! -f "$XITU_CONF" ] || [ "$reconfigure" = 1 ]; then
        cat > "$XITU_CONF" <<EOF
# 系图（install.sh 生成；升级默认保留你的修改，如需重置请加 --reconfigure）
exec-once = $BIN/xitu start
bind = CTRL SHIFT, A, exec, $BIN/xitu capture
EOF
        say "Hyprland 配置写到了 ${XITU_CONF}（开机自启，Ctrl+Shift+A 截图）"
    else
        say "保留现有 Hyprland 配置 ${XITU_CONF}（如需重置请加 --reconfigure）"
    fi
    hook_into "$HYPR_CONF" "source = $XITU_CONF" Hyprland "$XITU_CONF"
fi

# Sway
if [ "$desktop" = sway ] || [ -d "$SWAY_DIR" ]; then
    mkdir -p "$SWAY_DIR"
    if [ ! -f "$SWAY_XITU" ] || [ "$reconfigure" = 1 ]; then
        cat > "$SWAY_XITU" <<EOF
# 系图（install.sh 生成；升级默认保留你的修改，如需重置请加 --reconfigure）
exec $BIN/xitu start
bindsym Ctrl+Shift+a exec $BIN/xitu capture
EOF
        say "Sway 配置写到了 ${SWAY_XITU}（开机自启，Ctrl+Shift+A 截图）"
    else
        say "保留现有 Sway 配置 ${SWAY_XITU}（如需重置请加 --reconfigure）"
    fi
    if [ ! -f "$SWAY_CONF" ] && [ -f /etc/sway/config ]; then
        say "你还在用系统默认的 /etc/sway/config。先 cp /etc/sway/config ${SWAY_CONF}，再在末尾加一行：include ${SWAY_XITU}"
    else
        hook_into "$SWAY_CONF" "include $SWAY_XITU" Sway "$SWAY_XITU"
    fi
fi

# niri
if [ "$desktop" = niri ] || [ -d "$NIRI_DIR" ]; then
    mkdir -p "$NIRI_DIR"
    if [ ! -f "$NIRI_DIR/xitu.kdl" ] || [ "$reconfigure" = 1 ]; then
        cat > "$NIRI_DIR/xitu.kdl" <<EOF
// 系图（install.sh 生成）。把下面的内容加进 config.kdl：
// spawn-at-startup 放在最外层，Ctrl+Shift+A 那行放进已有的 binds { } 里。
spawn-at-startup "$BIN/xitu" "start"
binds {
    Ctrl+Shift+A { spawn "$BIN/xitu" "capture"; }
}
EOF
    fi
    if [ -f "$NIRI_DIR/config.kdl" ] && grep -q 'xitu' "$NIRI_DIR/config.kdl"; then
        say "niri 的 config.kdl 里已经有系图了。"
    else
        say "niri：把下面两处加进 $NIRI_DIR/config.kdl（也存在了 $NIRI_DIR/xitu.kdl）："
        say "  最外层：spawn-at-startup \"$BIN/xitu\" \"start\""
        say "  binds { } 里：Ctrl+Shift+A { spawn \"$BIN/xitu\" \"capture\"; }"
    fi
fi

# KDE 和没认出的桌面
if [ "$desktop" = kde ] || [ "$desktop" = other ]; then
    mkdir -p "$(dirname "$AUTOSTART")"
    if [ ! -f "$AUTOSTART" ] || [ "$reconfigure" = 1 ]; then
        cat > "$AUTOSTART" <<EOF
[Desktop Entry]
Type=Application
Name=系图
Comment=在屏幕顶边收集截图（install.sh 生成）
Exec=$BIN/xitu start
NoDisplay=true
EOF
        say "开机自启写到了 $AUTOSTART"
    else
        say "保留现有开机自启 ${AUTOSTART}（如需重置请加 --reconfigure）"
    fi
    if [ "$desktop" = kde ]; then
        if ! kde_register_shortcut; then
            say "无法自动登记截图快捷键。打开系统设置 › 键盘 › 快捷键，添加命令 $BIN/xitu capture 并绑定 Ctrl+Shift+A。"
        fi
    else
        say "截图快捷键：在你的桌面设置里把 Ctrl+Shift+A 绑到命令 $BIN/xitu capture。"
    fi
fi

# 提醒旧独立目录避免双实例冲突
if [ -d "$CONFIG/quickshell/xitu" ]; then
    say "注意：检测到旧目录 $CONFIG/quickshell/xitu。请确认桌面自启已改为 $BIN/xitu start，避免两套实例同时收图。"
fi

# ---- 启动校验与失败回滚 ----
can_start=0
if [ "$no_start" = 0 ] && [ -n "${WAYLAND_DISPLAY:-}" ] && [ "$desktop" != gnome ]; then can_start=1; fi

if [ "$deps_ok" = 1 ] && [ "$can_start" = 1 ] && [ -n "$QS_BIN" ]; then
    start_detached "$BIN/xitu"
    if wait_started "$QS_BIN" "$APP/linux"; then
        [ -n "$BACKUP_DIR" ] && [ -d "$BACKUP_DIR" ] && rm -rf "$BACKUP_DIR"
        say "系图已启动并校验通过。运行 xitu 可展开或收起。"
    else
        say "新版本启动校验失败！" >&2
        if [ -n "$BACKUP_DIR" ] && [ -d "$BACKUP_DIR" ]; then
            say "正在自动回滚到上一版本…" >&2
            rm -rf "$APP"
            mv "$BACKUP_DIR" "$APP"
            if [ "$was_running" = 1 ]; then
                start_detached "$BIN/xitu"
            fi
            say "已回滚到上一版本。" >&2
        fi
        exit 1
    fi
else
    [ -n "$BACKUP_DIR" ] && [ -d "$BACKUP_DIR" ] && rm -rf "$BACKUP_DIR"
    if [ "$deps_ok" = 0 ]; then
        say ""
        say "先把上面缺的必需包装上，再运行 xitu（或重新登录）。"
    elif [ "$desktop" = gnome ] || [ "$x11" = 1 ]; then
        say "装好了，但当前桌面跑不了系图；换到 Hyprland、Sway、niri 或 KDE Plasma（Wayland）登录后会自动启动。"
    else
        say "运行 xitu 启动，或重新登录。"
    fi
fi
