"""Gallery-owned path rules and filename conventions."""

import os
import re
import time
from datetime import datetime
from pathlib import Path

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


def _read_entries(entries):
    """目录读取中断时保留已枚举的结果。"""
    try:
        yield from entries
    except OSError:
        return


def iter_owned_entries(root):
    """单遍 scandir 枚举图库拥有的 PNG 文件，跳过任何符号链接根/目录/文件。"""
    root = Path(root)
    try:
        if root.is_symlink():
            return
        resolved_root = root.resolve()
    except (OSError, RuntimeError):
        return
    try:
        top_iter = os.scandir(resolved_root)
    except OSError:
        return
    with top_iter as folders:
        for folder in _read_entries(folders):
            name = folder.name
            if name != FAVORITES and not MONTH_FOLDER.fullmatch(name):
                continue
            try:
                if not folder.is_dir(follow_symlinks=False):
                    continue
                sub_iter = os.scandir(folder.path)
            except OSError:
                continue
            is_fav = name == FAVORITES
            with sub_iter as files:
                for entry in _read_entries(files):
                    if not entry.name.endswith(".png"):
                        continue
                    match = NAME_PATTERN.fullmatch(entry.name)
                    if not match:
                        continue
                    try:
                        if not entry.is_file(follow_symlinks=False):
                            continue
                    except OSError:
                        continue
                    yield entry, is_fav, match


def _stamp_of(name):
    match = NAME_PATTERN.match(name)
    if not match:
        return None
    try:
        return datetime.strptime(match.group(2) + match.group(3), "%Y%m%d%H%M%S"), match.group(1)
    except ValueError:
        return None
