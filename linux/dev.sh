#!/bin/sh
# 系图 Linux 端本地仓库隔离开发启动脚本。
# 使用独立 XITU_DATA_DIR，不污染真实 ~/.local/share/Xitu 设置与绳上状态。
# 用法：sh linux/dev.sh [额外传给 qs 的参数...]
set -eu

REPO=$(cd "$(dirname "$0")/.." && pwd)
DATA_DIR=${XITU_DEV_DATA:-"${TMPDIR:-/tmp}/xitu-dev-${USER:-user}"}
PY_BIN=${XITU_PYTHON:-$(command -v python3 || true)}
QS_BIN=${XITU_QS:-$(command -v qs || true)}

if [ -z "$QS_BIN" ]; then
    echo "找不到 qs（Quickshell），请先安装 quickshell 或设置 XITU_QS。" >&2
    exit 1
fi
if [ -z "$PY_BIN" ]; then
    echo "找不到 python3，请先安装或设置 XITU_PYTHON。" >&2
    exit 1
fi

mkdir -p "$DATA_DIR"
DEV_QS="$DATA_DIR/snapshelf-qs"
if [ "$QS_BIN" != "$DEV_QS" ]; then
    ln -sf "$QS_BIN" "$DEV_QS"
fi
export XITU_DATA_DIR="$DATA_DIR"
export XITU_PYTHON="$PY_BIN"
export QS_APP_ID=io.github.quin_nqin46.Xitu.dev

echo "[xitu-dev] repo=$REPO/linux data=$XITU_DATA_DIR python=$XITU_PYTHON"
exec "$DEV_QS" -p "$REPO/linux" "$@"
