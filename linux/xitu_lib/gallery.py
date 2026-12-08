"""Gallery-owned path rules and filename conventions."""

import re
import time
from datetime import datetime

LABELS = ("截图", "剪贴板", "拖入", "文件", "其他")
NAME_PATTERN = re.compile(r"^(截图|剪贴板|拖入|文件|其他)_(\d{8})_(\d{6})(?:_(\d+))?\.png$", re.I)
MONTH_FOLDER = re.compile(r"^\d{4}-\d{2}$")
FAVORITES = "收藏"


def unique_named(directory, label, when):
    """目录里按「来源_时间戳」找一个空文件名。重名从 _2 起，和 Library.UniquePath 一样。"""
    directory.mkdir(parents=True, exist_ok=True)
    stamp = when.strftime("%Y%m%d_%H%M%S")
    p = directory / f"{label}_{stamp}.png"
    n = 2
    while p.exists():
        p = directory / f"{label}_{stamp}_{n}.png"
        n += 1
        if n >= 1000:
            p = directory / f"{label}_{stamp}_{time.time_ns()}.png"
            break
    return p


def unique_path(root, label, when):
    return unique_named(root / when.strftime("%Y-%m"), label, when)


def _is_owned(path, root):
    # 正常化路径之前先检查链接，避免把链接本身误认作图库里的目标。
    try:
        if (not NAME_PATTERN.fullmatch(path.name)
                or not (path.parent.name == FAVORITES or MONTH_FOLDER.fullmatch(path.parent.name))
                or path.is_symlink() or path.parent.is_symlink() or root.is_symlink()):
            return False
        return path.parent.parent.resolve() == root.resolve()
    except (OSError, RuntimeError):
        return False


def _stamp_of(name):
    match = NAME_PATTERN.match(name)
    if not match:
        return None
    try:
        return datetime.strptime(match.group(2) + match.group(3), "%Y%m%d%H%M%S"), match.group(1)
    except ValueError:
        return None
