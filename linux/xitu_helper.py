#!/usr/bin/env python3
"""系图 Linux 版的文件与剪贴板助手。QML 做不了的事都在这里：进图库、去重、读写剪贴板。

子命令（每行输出一个结果，出错写 stderr、退出码非 0）：
  import <文件> <来源>   复制进图库（来源：截图/剪贴板/拖入/文件/其他），输出图库里的路径；内容相同的直接返回已有那张
  auto-import <文件>     截图文件夹来的新文件：按设置 Collect 决定收不收（own 时不收）、「图片」根目录里文件名不像截图的不收，收就同 import <文件> 截图
  import-b64 <来源>      从 stdin 读 base64 的图像字节，进图库（拖放里直接带的 image/*）
  fetch <url>            下载一张 http(s) 图片（超时 15 秒、上限 30 MB、只要 Content-Type image/*），
                         存临时文件后走 import，来源「拖入」。不跟随到非 http(s)
  clip                   给 `wl-paste --watch` 调用：剪贴板里是图片就进图库并输出路径，否则什么也不输出
  copy <文件>            把图片写进剪贴板，并记下来，免得 clip 又把它挂回绳上
  missing <文件>...      输出其中已经不存在的
  missing-daemon         常驻检查：从 stdin 逐行读 JSON 路径数组，每行输出其中不存在的路径 JSON 数组
  load-state / save-state <路径>...   读写 state.json（与 Windows 版格式相同）
  run <命令>...          设好「父进程退出就跟着退出」再 exec 这个命令。监听进程都经它启动，
                         否则 Quickshell 被杀后 wl-paste / inotifywait 会变成孤儿继续导入
  scan                   列出图库里系图自己的文件，一行 JSON：items（path/source/time/favorite/size，时间倒序）、
                         retention、occupied、capture。不读文件内容
  favorite <路径> <0|1>  收藏或取消。在「收藏」和对应月份文件夹之间移动，重名按原版另起 _n。只对 IsOwned 生效，输出新路径
  favorite-batch         从 stdin 读 JSON 数组 [{"path","want"}]，一次加锁批量收藏/取消，输出 JSON 结果数组
  trash <路径>           把系图自己的文件放进回收站（gio trash）。别的路径拒绝，退出码 1
  trash-batch            从 stdin 读 JSON 路径数组，校验归属后分批调用 gio trash，输出 JSON 结果数组
  sweep [绳上路径]...    过期清理（同 Windows Retention.cs）：超过 RetentionDays、没收藏、不在绳上的进回收站，
                         输出清理张数。RetentionDays 为 0（永久）时什么也不做
  reveal <路径>          在文件管理器中显示。只对 IsOwned 生效
  screenshot-dir         每行一个要盯的截图文件夹（只列已存在的，不建）：$XITU_SCREENSHOT_DIR /
                         $OMASNAP_SCREENSHOT_DIR / $OMARCHY_SCREENSHOT_DIR；否则 XDG_SCREENSHOTS_DIR；
                         否则「图片」下的 Screenshots / 屏幕截图 和「图片」根目录
  watch-shots            盯上面这些文件夹（含首次创建目录自动挂载与补扫），每行输出 JSON 事件 {"event","path"}
  check-deps [--notify]  列出缺的依赖；--notify 时缺必需的就弹一次通知
  theme-current          输出当前主题（缺字段已补上）的一行 JSON
  omarchy-palette        输出当前 Omarchy 色板 JSON
  watch-omarchy          监听 Omarchy 配色变化，每行输出一份色板 JSON
  theme-list [--json [--previews]]  每行「id 显示名」，或输出主题选项数组（可附预览色）
  theme-set <id>         把 settings.json 的 Theme 写成这个 id（保留其他字段），并输出主题 JSON
  theme-next             切到列表里的下一个主题，并输出主题 JSON
  save-as <路径> [目标]   另存一份（同 Windows 右键「另存为…」）：没给目标就用 zenity / kdialog 问，
                         输出保存位置；取消时不输出，没有对话框工具时退出码 3
  capture                自带截图：slurp 框选（拖一块、点窗口、点屏幕），grim 截下进图库，
                         输出一行 JSON：path 和框选位置 x/y/w/h（飞上绳子的起点）；
                         CopyToClipboard 开着（默认）就同时复制。取消时不输出；没装 grim / slurp 时退出码 3
  capture-prepare <屏名> <x> <y> <w> <h> <DPR>  KDE 冻结活动屏，输出逻辑坐标、缩放和窗口列表；
                         标准输入收到一行或关闭后，删除冻结图并退出
  capture-crop <冻结图> <x> <y> <w> <h> <sx> <sy> <屏x> <屏y>  按屏内逻辑坐标裁剪，输出 capture JSON
  edit <路径>            用编辑器打开系图自己的文件：$XITU_EDITOR，否则 satty / swappy（存回原文件），否则 xdg-open。
                         输出编辑器名字，不等编辑器退出
  settings-get           设置窗口用：一行 JSON，当前图库位置、保存时间、Collect、主题和各自的可选项，图库张数和占用
  settings-set <键> <值> 改 RetentionDays、Collect、CollectImageUrls 或 ui，其他字段保留
  library-move <目录> <0|1>  换图库位置；1 时把系图自己的文件搬过去（同 Library.ChangeRoot），
                         输出一行 JSON：root、moved（[旧, 新] 路径对）
  pick-folder [起点]     用 zenity / kdialog 选文件夹，输出路径；取消时不输出，两个都没有时退出码 3

图库规则与 Windows 版一致（Library.cs）：根目录下 yyyy-MM 和「收藏」两种子文件夹，
文件名「来源_yyyyMMdd_HHmmss[_n].png」。只认这种文件，别的一概不碰。
"""

import hashlib
import io
import json
import os
import re
import socket
from stat import S_ISREG
import struct
import subprocess
import sys
import threading
import time
import urllib.parse
import warnings
from contextlib import ExitStack, closing, contextmanager
from datetime import datetime, timedelta
from pathlib import Path

_HERE = Path(__file__).resolve().parent
# Also support loading this entry point directly by file path.
if str(_HERE) not in sys.path:
    sys.path.insert(0, str(_HERE))

from xitu_lib import omarchy_palette, settings as _settings
from xitu_lib.gallery import (FAVORITES, LABELS, MONTH_FOLDER, NAME_PATTERN,
                              _is_owned, _stamp_of, iter_owned_entries,
                              unique_named, unique_path)
from xitu_lib.settings import (COLLECT_OPTIONS, DEFAULT_CAPTURE_LABEL, RETENTION_OPTIONS,
                               _key_name, capture_label, collect_image_urls, retention_days, retention_label)
from xitu_lib.themes import (_COLOR, _COLOR_TOKEN, THEME_FALLBACK, THEME_ID, _color, _num,
                             normalize_theme as _normalize_theme)

HOME = Path.home()
_DATA_ENV = os.environ.get("XITU_DATA_DIR", "").strip()
DATA = Path(_DATA_ENV).expanduser() if _DATA_ENV else Path(os.environ.get("XDG_DATA_HOME", HOME / ".local/share")) / "Xitu"
STATE_FILE = DATA / "state.json"
SETTINGS_FILE = DATA / "settings.json"
HASH_CACHE = DATA / "hashes.json"
RECENT_IMPORTS = DATA / "recent-imports.json"
OWN_CLIP = DATA / "own-clipboard.json"
LOG_FILE = DATA / "log.txt"

# 剪贴板里同时有这些文字格式时不当截图（WPS 复制单元格也会带位图）
RICH_TYPES = ("text/rtf", "application/rtf", "text/richtext")
# X11 风格的纯文本类型名，经 XWayland 复制时会出现
PLAIN_TEXT_ATOMS = ("utf8_string", "string", "text", "compound_text")
OWN_CLIP_SECONDS = 30
CLIP_MATCH_SECONDS = 15
PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"
PNG_IEND = b"\x00\x00\x00\x00IEND\xaeB`\x82"
FETCH_TIMEOUT = 15
FETCH_MAX = 30 * 1024 * 1024
MAX_IMAGE_PIXELS = 100_000_000
MAX_IMAGE_DIM = 32_768
_SUBPROCESS_RUN = subprocess.run
_XDG_DIR_CACHE = {}
_HASH_MEM = {"key": None, "cache": {}, "by_hash": {}}
_DL_STATE = threading.local()


def log(msg):
    DATA.mkdir(parents=True, exist_ok=True)
    with open(LOG_FILE, "a", encoding="utf-8") as f:
        f.write(f"{datetime.now():%Y-%m-%d %H:%M:%S} [helper] {msg}\n")


def _xdg_user_dir(kind):
    env_key = (
        kind,
        str(HOME),
        os.environ.get("XDG_CONFIG_HOME", ""),
        os.environ.get("XDG_PICTURES_DIR", ""),
        os.environ.get("XDG_SCREENSHOTS_DIR", ""),
    )
    use_cache = subprocess.run is _SUBPROCESS_RUN
    if use_cache and env_key in _XDG_DIR_CACHE:
        return _XDG_DIR_CACHE[env_key]
    val = None
    try:
        out = subprocess.run(["xdg-user-dir", kind], capture_output=True, text=True, timeout=3).stdout.strip()
        if out and out != str(HOME):
            val = Path(out)
    except Exception:
        pass
    if use_cache:
        _XDG_DIR_CACHE[env_key] = val
    return val


def pictures_dir():
    found = _xdg_user_dir("PICTURES")
    if found is not None:
        return found
    for name in ("Pictures", "图片"):
        if (HOME / name).is_dir():
            return HOME / name
    return HOME / "Pictures"


def _xdg_screenshots_dir():
    """XDG_SCREENSHOTS_DIR：环境变量，或 user-dirs.dirs 里的 XDG_SCREENSHOTS_DIR（xdg-user-dir 取）。"""
    env = os.environ.get("XDG_SCREENSHOTS_DIR", "").strip()
    if env:
        return Path(env).expanduser()
    return _xdg_user_dir("SCREENSHOTS")


def _env_screenshot_dir():
    """显式环境变量指定的截图目录：XITU_SCREENSHOT_DIR > OMASNAP_SCREENSHOT_DIR > OMARCHY_SCREENSHOT_DIR。"""
    for var in ("XITU_SCREENSHOT_DIR", "OMASNAP_SCREENSHOT_DIR", "OMARCHY_SCREENSHOT_DIR"):
        val = os.environ.get(var, "").strip()
        if val:
            return Path(val).expanduser()
    return None


def configured_screenshot_targets():
    """期望监听的截图文件夹列表 [(文件夹, 只认像截图的文件名)]，包含尚未创建的目录。"""
    env_dir = _env_screenshot_dir()
    if env_dir is not None:
        return [(env_dir, False)]
    xdg = _xdg_screenshots_dir()
    if xdg is not None:
        return [(xdg, False)]
    pics = pictures_dir()
    return [(pics / "Screenshots", False), (pics / "屏幕截图", False), (pics, True)]


def screenshot_dirs():
    """要盯的截图文件夹，[(文件夹, 只认像截图的文件名)]。不建文件夹：只返回已经存在的。

    设了 $XITU_SCREENSHOT_DIR / $OMASNAP_SCREENSHOT_DIR / $OMARCHY_SCREENSHOT_DIR 就只盯它；
    否则 XDG_SCREENSHOTS_DIR（grimblast 等用它）；
    都没有时盯「图片」下的 Screenshots / 屏幕截图，再加「图片」根目录本身——grim、grimblast、hyprshot
    没配置时都存在那里。根目录里别的图也很多，只收文件名像截图的（见 SHOT_NAME）。"""
    env_dir = _env_screenshot_dir()
    if env_dir is not None:
        return [(env_dir, False)] if env_dir.is_dir() else []
    xdg = _xdg_screenshots_dir()
    if xdg is not None and xdg.is_dir():
        return [(xdg, False)]
    pics = pictures_dir()
    found = [(pics / name, False) for name in ("Screenshots", "屏幕截图") if (pics / name).is_dir()]
    if pics.is_dir():
        found.append((pics, True))
    return found


# 「图片」根目录里认作截图的文件名：grim 的 20261106_07h47m35s_grim.png、hyprshot 的
# 2026-11-06-074735_hyprshot.png、grimblast 的 2026-11-06T07:47:35+08:00.png、各种 Screenshot*.png
SHOT_NAME = re.compile(r"(grim|hyprshot|screenshot|screen[ _-]?shot|截图|屏幕截图|^\d{4}-?\d{2}-?\d{2}[T_ -]?\d{2})", re.I)


def is_screenshot_file(path):
    """新文件算不算截图：在专门的截图文件夹里就算；在「图片」根目录里要文件名像截图。"""
    path = Path(path)
    parent = path.parent.resolve()
    for d, by_name in screenshot_dirs():
        if parent == d.resolve():
            return bool(SHOT_NAME.search(path.name)) if by_name else True
    return False


def screenshot_dir():
    """第一个截图文件夹（兼容旧调用）；一个都没有时是「图片」/Screenshots，不建。"""
    dirs = screenshot_dirs()
    return dirs[0][0] if dirs else pictures_dir() / "Screenshots"


def library_root():
    try:
        s = json.loads(SETTINGS_FILE.read_text(encoding="utf-8"))
        if s.get("LibraryPath"):
            return Path(s["LibraryPath"])
    except Exception:
        pass
    return pictures_dir() / "系图"


def owned_files(root):
    for entry, _, _ in iter_owned_entries(root):
        yield Path(entry.path)


def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


class ImageDecodeError(Exception):
    """字节不是一张完整的图。调用方不进图库，退出码 1。"""


def _load_pil_image():
    from PIL import Image
    Image.MAX_IMAGE_PIXELS = MAX_IMAGE_PIXELS
    return Image


def _validate_image_dimensions(width, height):
    if width <= 0 or height <= 0:
        raise ImageDecodeError(f"图片尺寸无效：{width}x{height}")
    if width > MAX_IMAGE_DIM or height > MAX_IMAGE_DIM:
        raise ImageDecodeError(f"图片尺寸超过上限（{width}x{height}，单边上限 {MAX_IMAGE_DIM}）")
    if width * height > MAX_IMAGE_PIXELS:
        raise ImageDecodeError(f"图片像素数超过上限（{width}x{height}，上限 {MAX_IMAGE_PIXELS}）")


def _validate_png_ihdr_dimensions(data):
    if len(data) >= 24 and data.startswith(PNG_SIGNATURE + b"\x00\x00\x00\x0dIHDR"):
        width, height = struct.unpack(">II", data[16:24])
        _validate_image_dimensions(width, height)


def _rgba_digest(image):
    rgba = image if image.mode == "RGBA" else image.convert("RGBA")
    digest = hashlib.sha256(f"{rgba.width}x{rgba.height}:".encode("ascii"))
    digest.update(rgba.tobytes())
    return digest.hexdigest()


def pixel_hash(data):
    """忽略编码、压缩和元数据，只比较尺寸与 RGBA 像素。"""
    try:
        Image = _load_pil_image()
    except ImportError:
        _validate_png_ihdr_dimensions(data)
        return sha256_bytes(data)
    try:
        with warnings.catch_warnings():
            warnings.simplefilter("ignore", Image.DecompressionBombWarning)
            with Image.open(io.BytesIO(data)) as image:
                _validate_image_dimensions(*image.size)
                return _rgba_digest(image)
    except ImageDecodeError:
        raise
    except Image.DecompressionBombError as e:
        log(f"图片像素数超过上限，拒绝计算像素哈希：{e}")
        raise ImageDecodeError(f"图片像素数超过上限（上限 {MAX_IMAGE_PIXELS}）") from e


def recent_imports(now):
    try:
        saved = json.loads(RECENT_IMPORTS.read_text(encoding="utf-8"))
        recent = {}
        for key, entry in saved.items():
            # Earlier releases stored just the timestamp.
            timestamp, source = (entry.get("time"), entry.get("source")) if isinstance(entry, dict) else (entry, None)
            if isinstance(timestamp, (int, float)) and 0 <= now - timestamp < CLIP_MATCH_SECONDS:
                item = {"time": timestamp, "source": source}
                if isinstance(entry, dict):
                    if isinstance(entry.get("path"), str) and entry["path"]:
                        item["path"] = entry["path"]
                    if isinstance(entry.get("pixel_hash"), str) and entry["pixel_hash"]:
                        item["pixel_hash"] = entry["pixel_hash"]
                        item["sig"] = entry.get("sig")
                recent[key] = item
        return recent
    except (OSError, ValueError, AttributeError):
        return {}


def _save_recent_imports(recent):
    DATA.mkdir(parents=True, exist_ok=True)
    tmp = RECENT_IMPORTS.with_suffix(".tmp")
    tmp.write_text(json.dumps(recent, ensure_ascii=False), encoding="utf-8")
    tmp.replace(RECENT_IMPORTS)


def file_identity(path):
    return _identity(path.stat())


def _identity(st):
    return f"{st.st_dev}:{st.st_ino}"


def _recent_pixels(path, st, entry):
    if isinstance(entry, dict) and entry.get("sig") == _file_sig(st) and entry.get("pixel_hash"):
        return entry["pixel_hash"]
    return pixel_hash(path.read_bytes())


def find_recent_pixels(root, data, recent, *, digest=None):
    if not recent:
        return None
    if digest is None:
        digest = pixel_hash(data)
    fallback = {}
    for identity, entry in recent.items():
        stored_path = entry.get("path") if isinstance(entry, dict) else None
        if not stored_path:
            fallback[identity] = entry
            continue
        path = Path(stored_path)
        try:
            if not _is_owned(path, root):
                fallback[identity] = entry
                continue
            st = path.stat()
            if not S_ISREG(st.st_mode) or _identity(st) != identity:
                fallback[identity] = entry
                continue
        except OSError:
            fallback[identity] = entry
            continue
        try:
            if _recent_pixels(path, st, entry) == digest:
                return path
        except (OSError, ValueError, ImageDecodeError):
            continue
    if not fallback:
        return None
    for path in owned_files(root):
        try:
            st = path.stat()
            identity = _identity(st)
            if identity in fallback and _recent_pixels(path, st, fallback[identity]) == digest:
                return path
        except (OSError, ValueError, ImageDecodeError):
            continue
    return None


def _file_sig(st):
    return f"{_identity(st)}:{st.st_size}:{st.st_mtime_ns}:{st.st_ctime_ns}"


def _rebuild_hash_index(cache):
    by_hash = {}
    for key, entry in cache.items():
        if isinstance(entry, dict):
            h = entry.get("hash")
            if isinstance(h, str):
                by_hash.setdefault(h, []).append(key)
    return by_hash


def _hash_cache_stat_key():
    try:
        st = HASH_CACHE.stat()
        return (str(HASH_CACHE), st.st_dev, st.st_ino, st.st_size, st.st_mtime_ns)
    except OSError:
        return None


def _load_hash_cache_state():
    stat_key = _hash_cache_stat_key()
    if stat_key is not None and _HASH_MEM["key"] == stat_key:
        return dict(_HASH_MEM["cache"]), _HASH_MEM["by_hash"]
    try:
        data = json.loads(HASH_CACHE.read_text(encoding="utf-8"))
        cache = data if isinstance(data, dict) else {}
    except Exception:
        cache = {}
    by_hash = _rebuild_hash_index(cache)
    _HASH_MEM["key"] = stat_key
    _HASH_MEM["cache"] = dict(cache)
    _HASH_MEM["by_hash"] = by_hash
    return cache, by_hash


def load_hash_cache():
    cache, _ = _load_hash_cache_state()
    return cache


def _save_hash_cache(cache):
    DATA.mkdir(parents=True, exist_ok=True)
    tmp = HASH_CACHE.with_suffix(".tmp")
    tmp.write_text(json.dumps(cache, ensure_ascii=False), encoding="utf-8")
    tmp.replace(HASH_CACHE)
    _HASH_MEM["key"] = _hash_cache_stat_key()
    _HASH_MEM["cache"] = dict(cache)
    _HASH_MEM["by_hash"] = _rebuild_hash_index(cache)


def _remember_hash_entry(path, digest):
    try:
        sig = _file_sig(path.stat())
    except OSError:
        return
    cache = load_hash_cache()
    key = str(path)
    entry = {"sig": sig, "hash": digest}
    if cache.get(key) == entry:
        return
    cache[key] = entry
    _save_hash_cache(cache)


def _flush_favorite_moves(moves):
    """锁内按移动顺序更新，每种缓存最多写一次。"""
    if not moves:
        return
    cache = load_hash_cache()
    recent = recent_imports(time.time())
    hashes_changed = recent_changed = False
    for src, original, dest, before, after in moves:
        entry = cache.pop(src, None)
        alias = cache.pop(original, None)
        stale = cache.pop(dest, None)
        if entry is None:
            entry = alias
        if entry is not None or stale is not None:
            hashes_changed = True
        # rename 可改变 ctime。只迁移移动前签名可信、移动后身份和内容属性未变的条目。
        unchanged = (after is not None and os.path.samestat(before, after)
                     and before.st_size == after.st_size and before.st_mtime_ns == after.st_mtime_ns)
        if (unchanged and isinstance(entry, dict) and entry.get("sig") == _file_sig(before)
                and isinstance(entry.get("hash"), str)):
            cache[dest] = {"sig": _file_sig(after), "hash": entry["hash"]}
        item = recent.get(_identity(before))
        if item:
            item["path"] = dest
            if unchanged and item.get("sig") == _file_sig(before):
                item["sig"] = _file_sig(after)
            else:
                item.pop("pixel_hash", None)
                item.pop("sig", None)
            recent_changed = True

    for changed, save, data, path in (
        (hashes_changed, _save_hash_cache, cache, HASH_CACHE),
        (recent_changed, _save_recent_imports, recent, RECENT_IMPORTS),
    ):
        if changed:
            try:
                save(data)
            except OSError as e:
                try:
                    log(f"收藏缓存写入失败 {path}：{e}")
                except OSError:
                    pass


def find_by_hash(root, digest):
    """图库里有没有内容相同的。按路径和文件签名缓存哈希，并用反查索引 O(1) 命中。"""
    cache, by_hash = _load_hash_cache_state()
    dirty = False

    for key in list(by_hash.get(digest, ())):
        entry = cache.get(key)
        if not isinstance(entry, dict) or entry.get("hash") != digest:
            continue
        path = Path(key)
        if not _is_owned(path, root):
            continue
        try:
            st = path.stat()
            if not S_ISREG(st.st_mode):
                continue
        except OSError:
            cache.pop(key, None)
            dirty = True
            continue
        sig = _file_sig(st)
        if entry.get("sig") == sig:
            if dirty:
                _save_hash_cache(cache)
            return path
        try:
            h = sha256_bytes(path.read_bytes())
        except OSError:
            cache.pop(key, None)
            dirty = True
            continue
        cache[key] = {"sig": sig, "hash": h}
        dirty = True
        if h == digest:
            _save_hash_cache(cache)
            return path

    seen = set()
    hit = None
    for f in owned_files(root):
        key = str(f)
        seen.add(key)
        try:
            st = f.stat()
        except OSError:
            continue
        sig = _file_sig(st)
        entry = cache.get(key)
        if isinstance(entry, dict) and entry.get("sig") == sig and isinstance(entry.get("hash"), str):
            h = entry["hash"]
        else:
            try:
                h = sha256_bytes(f.read_bytes())
            except OSError:
                continue
            cache[key] = {"sig": sig, "hash": h}
            dirty = True
        if h == digest:
            hit = f
            break

    if hit is None:
        stale = [k for k in cache if k not in seen]
        if stale:
            for k in stale:
                del cache[k]
            dirty = True

    if dirty:
        _save_hash_cache(cache)
    return hit


def _prepare_image(data, *, need_pixels=False):
    """单次解码验证图片，按需复用像素算 pixel_hash 并规范为 PNG，避免二次解码。"""
    try:
        Image = _load_pil_image()
    except ImportError:
        if (len(data) >= 24
                and data.startswith(PNG_SIGNATURE + b"\x00\x00\x00\x0dIHDR")
                and data.endswith(PNG_IEND)):
            width, height = struct.unpack(">II", data[16:24])
            _validate_image_dimensions(width, height)
            digest = sha256_bytes(data)
            return data, digest, digest if need_pixels else None
        raise ImageDecodeError("需要 Pillow 解码图片") from None
    try:
        with warnings.catch_warnings():
            warnings.simplefilter("ignore", Image.DecompressionBombWarning)
            with Image.open(io.BytesIO(data)) as im:
                _validate_image_dimensions(*im.size)
                im.load()
                if (im.format or "").upper() == "PNG":
                    png = data
                    px = _rgba_digest(im) if need_pixels else None
                else:
                    out = im if im.mode in ("1", "L", "LA", "RGB", "RGBA", "P") else im.convert("RGBA")
                    px = _rgba_digest(out) if need_pixels else None
                    buf = io.BytesIO()
                    out.save(buf, "PNG")
                    png = buf.getvalue()
                return png, sha256_bytes(png), px
    except ImageDecodeError as e:
        log(f"图片解不开，不进图库：{e}")
        raise
    except Image.DecompressionBombError as e:
        msg = f"图片像素数超过上限（上限 {MAX_IMAGE_PIXELS}）"
        log(f"图片解不开，不进图库：{msg}")
        raise ImageDecodeError(msg) from e
    except Exception as e:
        log(f"图片解不开，不进图库：{e}")
        raise ImageDecodeError(str(e)) from e


def to_png(data):
    """有 Pillow 时完整解码，无 Pillow 时只接受有完整首尾且尺寸合法的原始 PNG。"""
    png, _, _ = _prepare_image(data, need_pixels=False)
    return png


def is_owned(path):
    return _is_owned(Path(path), library_root())


def import_bytes(data, label, when=None):
    path, _ = _import_bytes(data, label, when, from_clipboard=label == "剪贴板")
    return path


def _import_bytes_prepared(data, label, when=None, *, from_clipboard=False):
    """在 import.lock 之外完成单次解码与哈希计算，缩短全局锁持有时间。"""
    import fcntl
    if label not in LABELS:
        label = "其他"
    need_pixels = from_clipboard or label == "截图"
    try:
        prepared = _prepare_image(data, need_pixels=need_pixels)
    except ImageDecodeError as e:
        return None, False, str(e), None
    DATA.mkdir(parents=True, exist_ok=True)
    with open(DATA / "import.lock", "w") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        path, recent_match = _import_locked_prepared(prepared, label, when, from_clipboard)
        return path, recent_match, None, prepared


def _import_bytes_with_error(data, label, when=None, *, from_clipboard=False):
    """截图键会同时写文件夹和剪贴板，两路几乎同时进来；加锁，免得两边都以为图库里还没有而各存一份。

    解不开时返回 (None, False, error_message)，不写文件。
    """
    path, recent_match, err, _ = _import_bytes_prepared(data, label, when, from_clipboard=from_clipboard)
    return path, recent_match, err


def _import_bytes(data, label, when=None, *, from_clipboard=False):
    path, recent_match, _ = _import_bytes_with_error(data, label, when, from_clipboard=from_clipboard)
    return path, recent_match


def _import_locked_prepared(prepared, label, when, from_clipboard):
    png, digest, px_digest = prepared
    root = library_root()
    recent = recent_imports(time.time())
    if from_clipboard:
        candidates = recent
    elif label == "截图":
        candidates = {key: entry for key, entry in recent.items() if entry["source"] == "clipboard"}
    else:
        candidates = {}
    if candidates:
        if px_digest is None:
            px_digest = pixel_hash(png)
        hit = find_recent_pixels(root, png, candidates, digest=px_digest)
        if hit:
            return hit, True
    source = "clipboard" if from_clipboard else label
    hit = find_by_hash(root, digest)
    if hit:
        _remember_recent_import(hit, recent, source, pixel_digest=px_digest)
        return hit, False
    p = unique_path(root, label, when or datetime.now())
    tmp = p.with_suffix(".tmp")
    tmp.write_bytes(png)
    tmp.replace(p)
    _remember_hash_entry(p, digest)
    _remember_recent_import(p, recent, source, pixel_digest=px_digest)
    log(f"进图库 {p}")
    return p, False


def _remember_recent_import(path, recent, source, pixel_digest=None):
    # 用入库时间而非原图时间。按文件身份记，移到收藏目录后仍能匹配。
    entry = {"time": time.time(), "source": source, "path": str(path)}
    st = path.stat()
    if pixel_digest:
        entry["sig"] = _file_sig(st)
        entry["pixel_hash"] = pixel_digest
    recent[_identity(st)] = entry
    _save_recent_imports(recent)


def _file_has_complete_png_markers(path):
    try:
        with open(path, "rb") as f:
            head = f.read(len(PNG_SIGNATURE))
            if head != PNG_SIGNATURE:
                return False
            f.seek(0, os.SEEK_END)
            if f.tell() < len(PNG_SIGNATURE) + len(PNG_IEND):
                return False
            f.seek(-len(PNG_IEND), os.SEEK_END)
            return f.read(len(PNG_IEND)) == PNG_IEND
    except OSError:
        return False


def wait_stable(path, deadline=3.0):
    """截图工具可能还在写，等大小稳定；若已是带完整 PNG 首尾的文件则立即放行（0ms 等待）。"""
    if str(path).lower().endswith(".png") and _file_has_complete_png_markers(path):
        return True
    last = -1
    step = 0.04
    end = time.time() + deadline
    while time.time() < end:
        try:
            size = os.path.getsize(path)
        except OSError:
            size = -1
        if size > 0 and size == last:
            return True
        last = size
        time.sleep(min(step, max(0.0, end - time.time())))
        step = min(0.15, step * 2)
    return last > 0


def _read_bounded(stream, max_bytes, chunk_size=64 * 1024):
    chunks = []
    got = 0
    while True:
        want = min(chunk_size, max_bytes - got + 1)
        block = stream.read(want)
        if not block:
            break
        got += len(block)
        if got > max_bytes:
            return None
        chunks.append(block)
    return b"".join(chunks)


def _size_limit_message():
    if FETCH_MAX % (1024 * 1024):
        return f"图片超过 {FETCH_MAX} 字节"
    return f"图片超过 {FETCH_MAX // (1024 * 1024)} MB"


def _b64_read_limit(max_bytes=None):
    limit = FETCH_MAX if max_bytes is None else max_bytes
    encoded = ((limit + 2) // 3) * 4
    return encoded + encoded // 16 + 64


def _read_file_bounded(path, max_bytes=None):
    limit = FETCH_MAX if max_bytes is None else max_bytes
    st = path.stat()
    if st.st_size > limit:
        return None, st
    with open(path, "rb") as f:
        data = _read_bounded(f, limit)
    return data, st


def _emit_result(dest, err):
    if err:
        print(err, file=sys.stderr)
        return 1
    if dest:
        print(dest)
    return 0


def cmd_import_b64(label, raw_bytes=None):
    raw = _read_bounded(sys.stdin.buffer, _b64_read_limit()) if raw_bytes is None else raw_bytes
    if raw is None:
        print(_size_limit_message(), file=sys.stderr)
        log("import-b64 输入超过上限")
        return 1
    return _emit_result(*_import_b64_result(label, raw))


def _http_only_opener():
    import urllib.error
    import urllib.request

    class _HttpOnlyRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, req, fp, code, msg, headers, newurl):
            scheme = urllib.parse.urlsplit(newurl).scheme
            if scheme and scheme not in ("http", "https"):
                raise urllib.error.URLError(f"拒绝跳转到 {scheme} 协议")
            return super().redirect_request(req, fp, code, msg, headers, newurl)

    return urllib.request.build_opener(_HttpOnlyRedirect)


def cmd_fetch(url):
    return _emit_result(*_fetch_result(url))


def _is_complete_png_bytes(data):
    return data.startswith(PNG_SIGNATURE) and data.endswith(PNG_IEND)


def cmd_auto_import(path, created=False, ready=False):
    """截图文件夹里的新文件。Collect 为 own 时不收，什么也不输出。"""
    return _emit_result(*_import_file_result(path, "截图", auto=True, created=created, ready=ready))


def cmd_import(path, label, *, auto=False, ready=False):
    return _emit_result(*_import_file_result(path, label, auto=auto, ready=ready))


def clip_types():
    r = subprocess.run(["wl-paste", "--list-types"], capture_output=True, text=True, timeout=3)
    return [t.strip() for t in r.stdout.splitlines() if t.strip()]


def html_is_lone_image():
    """剪贴板的 text/html 是不是只有一张图（浏览器「复制图片」会附一个 <img> 标签）。
    WPS 复制单元格附带的是表格和文字，不算。读不到也不算。规则同 Windows 版 ScreenshotWatcher.HtmlIsLoneImage。"""
    try:
        html = subprocess.run(
            ["wl-paste", "--no-newline", "--type", "text/html"],
            capture_output=True, timeout=3,
        ).stdout[:200_000].decode("utf-8", "replace")
    except subprocess.TimeoutExpired:
        return False
    return html_lone_image(html)


def html_lone_image(html):
    """HTML 里只有一张图、没有表格和文字。不读剪贴板，方便测试。"""
    if not re.search(r"<img\b", html, re.I) or re.search(r"<(table|td|tr)\b", html, re.I):
        return False
    text = re.sub(r"<[^>]*>", "", html)
    text = re.sub(r"&nbsp;|&#160;", "", text)
    return text.strip() == ""


COLLECT_MODES = ("all", "screenshots", "own")


def collect_mode(settings):
    """设置 Collect：自动收哪些图。两端同名同义（Windows Settings.cs CollectMode）。
      all          截图文件夹、剪贴板截图、复制的图片（如浏览器「复制图片」）都收（默认）
      screenshots  只收截图文件夹和剪贴板截图，复制的图片不收
      own          只收系图自己截的图；截图文件夹和剪贴板都不看
    拖进来的、ipc hang 的不受影响。"""
    v = settings.get("Collect")
    return v if v in COLLECT_MODES else "all"


IMAGE_FORMATS = {"png", "jpg", "jpeg", "webp", "gif", "bmp", "tif", "tiff", "avif"}
FORMAT_KEYS = {"format", "wx_fmt", "fm", "ext", "img_format"}


X_PHOTO_HOSTS = {
    "x.com", "www.x.com", "mobile.x.com", "twitter.com", "www.twitter.com",
    "mobile.twitter.com", "fxtwitter.com", "vxtwitter.com", "fixupx.com", "fixvx.com",
}
X_PHOTO_PATH = re.compile(r"/([A-Za-z0-9_]{1,30})/status/([0-9]{1,25})/photo/([1-4])/?", re.I | re.ASCII)


def _http_parts(url):
    if len(url) > 4096 or re.search(r"[\s\x00-\x1f\x7f]", url):
        raise ValueError("无效的链接")
    parts = urllib.parse.urlsplit(url)
    if (parts.scheme not in ("http", "https") or not parts.hostname
            or parts.username is not None or parts.password is not None or parts.port == 0):
        raise ValueError("无效的 HTTP 地址")
    return parts


def parse_clipboard_image_url(text):
    text = text.strip()
    if not text or re.search(r"\s", text):
        return None
    if text[:5].lower() == "data:":
        header, _, payload = text.partition(",")
        match = re.fullmatch(r"data:image/([a-z]+)(?:;[^;=,]+=[^;,]+)*;base64", header, re.I | re.ASCII)
        if (match and match[1].lower() in IMAGE_FORMATS and len(payload) <= _b64_read_limit(FETCH_MAX)
                and re.fullmatch(r"[A-Za-z0-9+/]+={0,2}", payload)):
            return "data", payload
        return None
    try:
        parts = _http_parts(text)
    except ValueError:
        return None
    if parts.hostname.lower() in X_PHOTO_HOSTS:
        match = X_PHOTO_PATH.fullmatch(parts.path)
        if match:
            user, tweet_id, index = match.groups()
            return "x_photo", f"{user}/status/{tweet_id}/photo/{index}"
    name = parts.path.rsplit("/", 1)[-1].lower()
    for candidate in (name, re.sub(r"[:!@].*$", "", name)):
        _, dot, ext = candidate.rpartition(".")
        if dot and ext in IMAGE_FORMATS:
            return "http", text
    for key, value in urllib.parse.parse_qsl(parts.query, keep_blank_values=True):
        key, value = key.lower(), value.lower()
        if ((key in FORMAT_KEYS and value.strip(".") in IMAGE_FORMATS)
                or (key == "x-oss-process" and value.startswith("image/"))
                or key.startswith(("imageview2", "imagemogr2"))):
            return "http", text
    return None


def clip_should_take(types, settings):
    return _clip_source(types, settings) is not None


def _clip_source(types, settings):
    """一次判定并保留读到的链接，避免剪贴板变化后再取一次文本。"""
    mode = collect_mode(settings)
    bases = [t.split(";")[0].strip().lower() for t in types]
    if mode == "own" or any(t == "text/uri-list" or t in RICH_TYPES for t in bases):
        return None
    images = [t for t, base in zip(types, bases) if base.startswith("image/")]
    if images:
        # 只有位图的是截图。带 HTML 的仅收浏览器复制的单张图片。
        has_html = "text/html" in bases
        has_text = any(t.startswith("text/") or t in PLAIN_TEXT_ATOMS for t in bases)
        if not has_text or (has_html and mode == "all" and html_is_lone_image()):
            return "bitmap", "image/png" if "image/png" in images else images[0]
        return None
    if mode == "all" and collect_image_urls(settings):
        text_mime = _pick_plain_text_mime(types, bases)
        if text_mime is not None:
            return parse_clipboard_image_url(_read_clipboard_text(text_mime))
    return None


def _pick_plain_text_mime(types, bases):
    candidates = [(mime, base) for mime, base in zip(types, bases)
                  if base == "text/plain" or base in PLAIN_TEXT_ATOMS]
    if not candidates:
        return None
    for preferred in ("text/plain;charset=utf-8", "text/plain"):
        for mime, _ in candidates:
            if mime.replace(" ", "").lower() == preferred:
                return mime
    for mime, base in candidates:
        if base == "text/plain":
            return mime
    for mime, base in candidates:
        if base == "utf8_string":
            return mime
    return candidates[0][0]


def _terminate_proc(proc):
    try:
        proc.terminate()
    except OSError:
        pass
    try:
        proc.wait(timeout=1)
    except subprocess.TimeoutExpired:
        try:
            proc.kill()
        except OSError:
            pass
        proc.wait()


def _read_clipboard_image(image_type, max_bytes=None, timeout=5):
    import selectors
    limit = FETCH_MAX if max_bytes is None else max_bytes
    cmd = ["wl-paste", "--no-newline", "--type", image_type]
    if subprocess.run is not _SUBPROCESS_RUN:
        data = subprocess.run(cmd, capture_output=True, timeout=timeout).stdout
        if len(data) > limit:
            return "too_large", None
        return "ok", data
    proc = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, bufsize=0)
    reaped = False
    try:
        with closing(proc.stdout) as stdout, selectors.DefaultSelector() as sel:
            deadline = time.monotonic() + timeout
            chunks = []
            got = 0
            try:
                sel.register(stdout, selectors.EVENT_READ)
                use_selector = True
            except (AttributeError, OSError, ValueError):
                use_selector = False
            while True:
                remaining = deadline - time.monotonic()
                if remaining <= 0 or (use_selector and not sel.select(timeout=remaining)):
                    raise subprocess.TimeoutExpired(cmd, timeout)
                block = stdout.read(min(64 * 1024, limit - got + 1))
                if not block:
                    break
                got += len(block)
                if got > limit:
                    return "too_large", None
                chunks.append(block)
        proc.wait(timeout=max(0.0, deadline - time.monotonic()))
        reaped = True
        return "ok", b"".join(chunks)
    finally:
        if not reaped:
            _terminate_proc(proc)


def _read_clipboard_text(text_type, max_bytes=None, timeout=5):
    limit = _b64_read_limit(FETCH_MAX) + 4096 if max_bytes is None else max_bytes
    try:
        status, data = _read_clipboard_image(text_type, limit, timeout)
        if status == "ok":
            return data.decode("utf-8")
        log("剪贴板文本过长，跳过")
    except (OSError, UnicodeError, subprocess.TimeoutExpired):
        log("剪贴板文本读取失败")
    return ""


_FAKE_IP_NET = None


def _fake_ip_net():
    global _FAKE_IP_NET
    if _FAKE_IP_NET is None:
        import ipaddress
        _FAKE_IP_NET = ipaddress.ip_network("198.18.0.0/15")
    return _FAKE_IP_NET


def _is_ip_literal(host):
    import ipaddress
    try:
        ipaddress.ip_address(host)
        return True
    except ValueError:
        return False


def _is_public_or_domain_fake_ip(ip, is_ip_literal):
    import ipaddress
    if isinstance(ip, ipaddress.IPv6Address) and ip.ipv4_mapped:
        ip = ip.ipv4_mapped
    if (ip.is_global and not ip.is_private and not ip.is_loopback and not ip.is_link_local
            and not ip.is_multicast and not ip.is_reserved and not ip.is_unspecified):
        return True
    # 透明代理（Clash/Mihomo/sing-box 等）常把公网域名解析到 RFC 2544 FakeIP 段，
    # 仅放行域名解析结果，仍拒绝直接访问裸 IP。
    return not is_ip_literal and isinstance(ip, ipaddress.IPv4Address) and ip in _fake_ip_net()


def _resolve_public_addresses(host, port):
    import ipaddress
    is_literal = _is_ip_literal(host)
    addresses = socket.getaddrinfo(host, port, type=socket.SOCK_STREAM)
    if not addresses:
        raise ValueError("域名没有可用地址")
    for _, _, _, _, address in addresses:
        ip = ipaddress.ip_address(address[0])
        if not _is_public_or_domain_fake_ip(ip, is_literal):
            raise ValueError("拒绝非公网地址")
    return addresses


def _dl_remaining():
    deadline = getattr(_DL_STATE, "deadline", None)
    if deadline is None:
        return FETCH_TIMEOUT
    rem = deadline - time.monotonic()
    if rem <= 0:
        raise _DownloadTimeoutError("图片下载超时")
    return rem


def _connect_public(address_pair, timeout, source_address=None):
    # 只连接本轮解析并逐个检查过的数字地址。HTTP Host、TLS SNI 和证书校验仍用原域名。
    addresses = _resolve_public_addresses(*address_pair)
    rem = min(timeout, _dl_remaining())
    for family, socktype, proto, _, address in addresses:
        sock = socket.socket(family, socktype, proto)
        try:
            sock.settimeout(rem)
            sock.connect(address)
            return sock
        except TimeoutError:
            sock.close()
            raise
        except OSError as exc:
            sock.close()
            last_error = exc
    raise last_error


class _DownloadTimeoutError(TimeoutError):
    """整个下载链已超时，不能再尝试备用接口。"""


@contextmanager
def _download_timeout():
    # 为整个请求链计时（覆盖 DNS 及慢速响应）；主线程叠加 SIGALRM，工作线程走线程本地截止时间。
    prev_deadline = getattr(_DL_STATE, "deadline", None)
    _DL_STATE.deadline = time.monotonic() + FETCH_TIMEOUT
    use_alarm = threading.current_thread() is threading.main_thread()
    previous = None
    if use_alarm:
        import signal

        def expired(signum, frame):
            raise _DownloadTimeoutError("图片下载超时")

        previous = signal.signal(signal.SIGALRM, expired)
        signal.setitimer(signal.ITIMER_REAL, FETCH_TIMEOUT)
    try:
        yield
    finally:
        _DL_STATE.deadline = prev_deadline
        if use_alarm:
            import signal
            signal.setitimer(signal.ITIMER_REAL, 0)
            signal.signal(signal.SIGALRM, previous)


def _download_clipboard_image(url):
    with _download_timeout():
        return _fetch_public_image(url)


def _fetch_public_image(url):
    return _fetch_public(url, accept="image/*,*/*;q=0.8", limit=FETCH_MAX, image=True)


def _fetch_public_json(url):
    return json.loads(_fetch_public(url, accept="application/json", limit=1024 * 1024))


def _fetch_public(url, *, accept, limit, image=False):
    import http.client
    import ipaddress
    headers = {"User-Agent": "SnapShelf/1.0", "Accept": accept}
    for hop in range(6):
        rem = _dl_remaining()
        parts = _http_parts(url)
        try:
            ipaddress.ip_address(parts.hostname)
            host = parts.hostname
        except ValueError:
            host = parts.hostname.encode("idna").decode("ascii")
        cls = http.client.HTTPSConnection if parts.scheme == "https" else http.client.HTTPConnection
        with closing(cls(host, parts.port or cls.default_port, timeout=rem)) as conn:
            conn._create_connection = _connect_public
            target = urllib.parse.urlunsplit(("", "", parts.path or "/", parts.query, ""))
            conn.request("GET", urllib.parse.quote(target, safe="/?%&=:+,;@!$'()*~-._"), headers=headers)
            with conn.getresponse() as response:
                if response.status in (301, 302, 303, 307, 308):
                    location = response.getheader("Location")
                    if not location or hop == 5:
                        raise ValueError("无效或过多的重定向")
                    url = urllib.parse.urljoin(url, location)
                    continue
                if response.status != 200:
                    raise ValueError("请求失败")
                mime = response.getheader("Content-Type", "").split(";", 1)[0].strip().lower()
                if image and (not re.fullmatch(r"image/[a-z0-9.+_-]+", mime) or mime == "image/svg+xml"):
                    raise ValueError("不是位图")
                length = response.getheader("Content-Length")
                if length is not None and (not length.isdecimal() or int(length) > limit):
                    raise ValueError("响应长度无效或过大")
                _dl_remaining()
                data = _read_bounded(response, limit)
                if not data or (length is not None and len(data) != int(length)):
                    raise ValueError("响应为空、过大或不完整")
                return data


def _media_url(items, index, media_type=None, *, raw=False):
    if not isinstance(items, list) or not 1 <= index <= min(4, len(items)):
        return None
    item = items[index - 1]
    if raw:
        url = item
    else:
        if not isinstance(item, dict) or (media_type and item.get("type") != media_type):
            return None
        url = item.get("url")
    if not isinstance(url, str):
        return None
    try:
        _http_parts(url)
    except ValueError:
        return None
    return url


def _extract_fxtwitter_photo_url(payload, index):
    tweet = payload.get("tweet") if isinstance(payload, dict) else None
    media = tweet.get("media") if isinstance(tweet, dict) else None
    if not isinstance(media, dict):
        return None
    return (_media_url(media.get("all"), index, "photo")
            or _media_url(media.get("photos"), index))


def _extract_vxtwitter_photo_url(payload, index):
    if not isinstance(payload, dict):
        return None
    extended = payload.get("media_extended")
    if isinstance(extended, list):
        url = _media_url(extended, index, "image")
        if url:
            return url
        images = [item for item in extended if isinstance(item, dict) and item.get("type") == "image"]
        url = _media_url(images, index)
        if url:
            return url
    return _media_url(payload.get("mediaURLs"), index, raw=True)


def _download_x_photo(spec):
    import http.client
    user, _, tweet_id, _, index = spec.split("/")
    sources = (("api.fxtwitter.com", _extract_fxtwitter_photo_url),
               ("api.vxtwitter.com", _extract_vxtwitter_photo_url))
    with _download_timeout():
        for host, extract in sources:
            try:
                payload = _fetch_public_json(f"https://{host}/{user}/status/{tweet_id}")
                url = extract(payload, int(index))
                if url:
                    return _fetch_public_image(url)
            except _DownloadTimeoutError:
                break
            except (ValueError, OSError, http.client.HTTPException, RecursionError):
                continue
    raise ValueError("X 图片链接解析失败")


def _import_clipboard_url(kind, value):
    dest = _clip_import_url_result(kind, value)
    if dest:
        print(dest)
    return 0


def _read_clipboard_bitmap_retry(image):
    for attempt in range(2):
        try:
            return _read_clipboard_image(image, timeout=5)
        except subprocess.TimeoutExpired:
            if attempt == 0:
                log("剪贴板读取超时，1 秒后重试")
                time.sleep(1)
    return "timeout", None


def cmd_clip():
    source = _clip_source(clip_types(), load_settings())
    if source is None:
        return 0
    kind, image = source
    if kind != "bitmap":
        return _import_clipboard_url(kind, image)
    status, data = _read_clipboard_bitmap_retry(image)
    if status == "too_large":
        log("剪贴板" + _size_limit_message())
        print(_size_limit_message(), file=sys.stderr)
        return 1
    if data is None:
        log("剪贴板读取超时，放弃这次导入")
        print("剪贴板读取超时，放弃这次导入", file=sys.stderr)
        return 1
    return _emit_result(*_clip_import_bitmap_data(data))


def _copy_prepared(data, digest=None, pixels=None):
    DATA.mkdir(parents=True, exist_ok=True)
    own = {"hash": digest or sha256_bytes(data), "time": time.time()}
    if pixels:
        own["pixels"] = pixels
    else:
        try:
            own["pixels"] = pixel_hash(data)
        except (OSError, ValueError, ImageDecodeError):
            pass
    OWN_CLIP.write_text(json.dumps(own), encoding="utf-8")
    # wl-copy 会留在后台提供剪贴板内容，不等它
    p = subprocess.Popen(["wl-copy", "--type", "image/png"], stdin=subprocess.PIPE,
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
    p.stdin.write(data)
    p.stdin.close()
    return 0


def cmd_copy(path):
    return _copy_prepared(Path(path).read_bytes())


_CMD_COPY = cmd_copy


def cmd_missing(paths):
    for p in paths:
        if not os.path.exists(p):
            print(p)
    return 0


def cmd_missing_daemon():
    """常驻检查路径是否存在：逐行读 JSON 路径数组，逐行输出不存在的路径 JSON 数组。"""
    try:
        while True:
            line = sys.stdin.readline()
            if not line:
                break
            raw = line.strip()
            if not raw:
                continue
            try:
                paths = json.loads(raw)
            except ValueError:
                paths = []
            if not isinstance(paths, list):
                paths = []
            missing = [p for p in paths if isinstance(p, str) and p and not os.path.exists(p)]
            sys.stdout.write(json.dumps(missing, ensure_ascii=False) + "\n")
            sys.stdout.flush()
    except BrokenPipeError:
        return 0
    return 0


def _load_state_list():
    try:
        paths = json.loads(STATE_FILE.read_text(encoding="utf-8")).get("Paths", [])
    except Exception:
        paths = []
    return [p for p in paths if isinstance(p, str) and os.path.exists(p)]


def cmd_load_state():
    for p in _load_state_list():
        print(p)
    return 0


def cmd_save_state(paths):
    import tempfile
    DATA.mkdir(parents=True, exist_ok=True)
    tmp_path = None
    try:
        with tempfile.NamedTemporaryFile(
            dir=DATA, prefix=".state.", suffix=".tmp", mode="w", encoding="utf-8", delete=False
        ) as f:
            tmp_path = Path(f.name)
            f.write(json.dumps({"Paths": paths}, ensure_ascii=False, indent=2))
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp_path, STATE_FILE)
        tmp_path = None
    finally:
        if tmp_path is not None:
            try:
                tmp_path.unlink()
            except OSError:
                pass
    return 0


def _libc():
    """能调 prctl 的 libc。glibc 和 musl 都行：先看进程里已经载入的，再按名字找。"""
    import ctypes
    import ctypes.util
    for name in (None, ctypes.util.find_library("c"), "libc.so.6", "libc.so"):
        try:
            lib = ctypes.CDLL(name, use_errno=True)
            lib.prctl  # 没有这个符号会抛 AttributeError
            return lib
        except (OSError, AttributeError, TypeError):
            continue
    return None


def _set_pdeathsig():
    import signal
    libc = _libc()
    if libc is not None:
        libc.prctl(1, signal.SIGTERM)
        return True
    return False


def cmd_run(args):
    """设好「父进程退出就跟着退出」再 exec。命令不存在时记日志、等 5 分钟再退出：
    界面那边退出 5 秒就重启监听，没装 wl-paste 时别一直刷（缺依赖由 check-deps 弹通知）。"""
    import shutil
    if not shutil.which(args[0]):
        log(f"没有 {args[0]}，5 分钟后再试")
        time.sleep(300)
        return 127
    if not _set_pdeathsig():
        log("找不到 libc 的 prctl，父进程退出时监听进程不会跟着退出")
    os.execvp(args[0], args)


def _nearest_existing_parent(path):
    """返回尚未创建的路径的最近已存在祖先目录。"""
    cur = path.parent
    while cur != cur.parent:
        if cur.is_dir():
            return cur
        cur = cur.parent
    return cur if cur.is_dir() else None


def _watch_plan():
    """返回 (active_dirs, missing_targets, parent_watches)。
    active_dirs: 已存在的截图目标目录（resolve 后的 Path 集合）
    missing_targets: 尚未创建的截图目标目录列表
    parent_watches: 为发现缺失目录创建而额外订阅的最近祖先目录集合
    """
    active = []
    missing = []
    for d, _ in configured_screenshot_targets():
        if d.is_dir():
            active.append(d)
        else:
            missing.append(d)
    active_resolved = {d.resolve() for d in active}
    parents = []
    seen = set(active_resolved)
    for m in missing:
        p = _nearest_existing_parent(m)
        if p is not None:
            pr = p.resolve()
            if pr not in seen:
                seen.add(pr)
                parents.append(p)
    return active, missing, parents


def _emit_watch_event(event, path):
    sys.stdout.write(json.dumps({"event": event, "path": str(path)}, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def _rescan_new_dir(directory, since_ts, emit=_emit_watch_event):
    """新出现的截图目录里补扫自 since_ts 以来写入的图片文件。"""
    try:
        entries = sorted(directory.iterdir(), key=lambda p: p.stat().st_mtime)
    except OSError:
        return
    for entry in entries:
        if not entry.is_file():
            continue
        if entry.suffix.lower() not in (".png", ".jpg", ".jpeg", ".webp"):
            continue
        try:
            if entry.stat().st_mtime >= since_ts - 2.0:
                emit("RESCAN", entry)
        except OSError:
            continue


def _watch_shots_loop(on_event, stop_event=None, proc_hook=None):
    """盯截图文件夹（含尚未创建目录的最近祖先），把事件交给 on_event(event, path)。"""
    import shutil
    if not shutil.which("inotifywait"):
        log("没装 inotifywait（inotify-tools），截图文件夹不会自动挂上")
        if stop_event is not None:
            stop_event.wait(300)
        else:
            time.sleep(300)
        return 0

    while stop_event is None or not stop_event.is_set():
        active, missing, parents = _watch_plan()
        watch_dirs = [str(d) for d in active] + [str(p) for p in parents]
        if not watch_dirs:
            log("没有可盯的截图文件夹（可设 XITU_SCREENSHOT_DIR），60 秒后再看")
            if stop_event is not None:
                stop_event.wait(60)
            else:
                time.sleep(60)
            continue

        active_resolved = {d.resolve() for d in active}
        missing_targets = list(missing)
        started_at = time.time()
        proc = subprocess.Popen(
            ["inotifywait", "-m", "-q", "-e", "create,close_write,moved_to", "--format", "%e\t%w%f", *watch_dirs],
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            preexec_fn=_set_pdeathsig,
        )
        if proc_hook is not None:
            proc_hook(proc)
        need_rearm = False
        try:
            assert proc.stdout is not None
            for raw in proc.stdout:
                if stop_event is not None and stop_event.is_set():
                    break
                line = raw.rstrip("\r\n")
                sep = line.find("\t")
                if sep < 0:
                    continue
                ev_str, file_path = line[:sep], line[sep + 1:]
                events = set(ev_str.split(","))
                p = Path(file_path)

                if missing_targets and ("ISDIR" in events or p.is_dir()):
                    newly_ready = [m for m in missing_targets if m.is_dir()]
                    if newly_ready:
                        for d in newly_ready:
                            _rescan_new_dir(d, started_at, on_event)
                        need_rearm = True
                        break
                    try:
                        p_res = p.resolve()
                        if any(p_res in m.parents for m in missing_targets):
                            need_rearm = True
                            break
                    except OSError:
                        pass
                    continue

                if "ISDIR" in events:
                    continue
                try:
                    parent_res = p.parent.resolve()
                except OSError:
                    continue
                if parent_res not in active_resolved:
                    continue
                if "CLOSE_WRITE" in events:
                    primary = "CLOSE_WRITE"
                elif "MOVED_TO" in events:
                    primary = "MOVED_TO"
                elif "CREATE" in events:
                    primary = "CREATE"
                else:
                    primary = ev_str
                on_event(primary, file_path)
        finally:
            if proc_hook is not None:
                proc_hook(None)
            if proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=2)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait(timeout=2)

        if not need_rearm:
            return proc.returncode or 0
    return 0


def cmd_watch_shots():
    """盯截图文件夹（含尚未创建目录的最近祖先），每行输出 JSON 事件 {"event","path"}。
    当缺失的目标目录被首次创建时自动补扫新文件并重新挂载 inotifywait。"""
    _set_pdeathsig()
    return _watch_shots_loop(_emit_watch_event)


# 启动时查一遍。(命令, 用途, 是否必需)。必需的缺了会弹一次通知。
DEPENDENCIES = (
    ("wl-paste", "剪贴板里的截图自动挂上（wl-clipboard）", True),
    ("wl-copy", "单击复制（wl-clipboard）", True),
    ("inotifywait", "截图文件夹自动挂上、编辑后刷新（inotify-tools）", True),
    ("xdg-open", "双击打开、打开图库（xdg-utils）", True),
    ("gio", "删除进回收站（glib2）", True),
    ("xdg-user-dir", "找「图片」文件夹（xdg-user-dirs）", False),
)


def missing_dependencies(which=None):
    """[(命令, 用途, 是否必需)]，缺的那些。Pillow 也算一项。"""
    import shutil
    which = which or shutil.which
    if is_kde_session():
        capture_tools = (("spectacle", "KDE 自带截图与编辑", False),
                         ("gdbus", "KDE 聚焦屏与快捷键登记", False))
    else:
        capture_tools = (("grim", "自带截图 Ctrl+Shift+A", False), ("slurp", "自带截图框选", False))
    missing = [d for d in DEPENDENCIES + capture_tools if not which(d[0])]
    try:
        import PIL  # noqa: F401
    except ImportError:
        missing.insert(0, ("Pillow", "读写图片（python3-pillow）", True))
    return missing


def _check_deps_run(notify=False):
    import shutil
    missing = missing_dependencies()
    needed = [m for m in missing if m[2]]
    if needed:
        msg = "缺少 " + "、".join(m[0] for m in needed) + "，" + "；".join(m[1] for m in needed) + " 用不了。运行 install.sh --check 看安装命令。"
        log(msg)
        if notify and shutil.which("notify-send"):
            subprocess.Popen(["notify-send", "-a", "系图", "-u", "critical", "系图缺少依赖", msg],
                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
    return missing, bool(needed)


def cmd_check_deps(notify=False):
    """输出缺的依赖，每行「命令\t必需|可选\t用途」。notify 时必需的缺了就 notify-send 一次。退出码：缺必需的为 1。"""
    missing, has_needed = _check_deps_run(notify=notify)
    for name, use, required in missing:
        print(f"{name}\t{'必需' if required else '可选'}\t{use}")
    return 1 if has_needed else 0


def load_settings():
    try:
        return read_settings_obj()
    except (OSError, ValueError) as e:
        log(f"读取 settings.json 失败：{e}")
        return {"_load_corrupted": True}


def _scan_data():
    root = library_root()
    settings = load_settings()
    items = []
    total = 0
    for entry, is_fav, match in iter_owned_entries(root):
        d = match.group(2)
        t = match.group(3)
        try:
            datetime(int(d[0:4]), int(d[4:6]), int(d[6:8]), int(t[0:2]), int(t[2:4]), int(t[4:6]))
        except ValueError:
            continue
        try:
            size = entry.stat(follow_symlinks=False).st_size
            total += size
        except OSError:
            continue
        items.append({
            "path": entry.path,
            "source": match.group(1),
            "time": f"{d[0:4]}-{d[4:6]}-{d[6:8]}T{t[0:2]}:{t[2:4]}:{t[4:6]}",
            "favorite": is_fav,
            "size": size,
        })
    items.sort(key=lambda it: it["time"], reverse=True)
    return {
        "retention": retention_label(settings),
        "occupied": total,
        "capture": capture_label(settings),
        "items": items,
    }


def cmd_scan():
    json.dump(_scan_data(), sys.stdout, ensure_ascii=False)
    sys.stdout.write("\n")
    return 0


def _with_import_lock(fn):
    import fcntl
    DATA.mkdir(parents=True, exist_ok=True)
    with open(DATA / "import.lock", "w", encoding="utf-8") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        return fn()


TRASH_CHUNK_SIZE = 200


def _favorite_one(path, want, moves):
    """移动单个归属图库的文件到「收藏」或对应月份文件夹。调用方须已持有 import.lock。"""
    if not isinstance(path, (str, os.PathLike)) or not path or not is_owned(path):
        return None, "不是图库自己的文件，拒绝收藏"
    try:
        src = Path(path).resolve()
    except (OSError, RuntimeError) as e:
        return None, str(e)
    if not is_owned(src) or not src.is_file():
        return None, "不是图库自己的文件，拒绝收藏"
    if want == (src.parent.name == FAVORITES):
        return str(src), ""
    parsed = _stamp_of(src.name)
    if not parsed:
        return None, "不是图库自己的文件，拒绝收藏"
    when, label = parsed
    root = library_root()
    dest_dir = (root / FAVORITES) if want else (root / when.strftime("%Y-%m"))
    try:
        dest_dir.mkdir(exist_ok=True)
        if dest_dir.is_symlink() or dest_dir.resolve(strict=True).parent != root.resolve(strict=True):
            return None, "目标目录不是图库直属目录，拒绝移动"
        # 固定目标目录，避免检查后目录被换成指向图库外的链接。
        fd = os.open(dest_dir, os.O_DIRECTORY | os.O_NOFOLLOW | getattr(os, "O_PATH", os.O_RDONLY))
        try:
            dest = dest_dir / src.name
            if dest.exists():
                dest = unique_named(dest_dir, label, when)
            before = src.stat()
            os.rename(src, dest.name, dst_dir_fd=fd)
            try:
                after = os.stat(dest.name, dir_fd=fd, follow_symlinks=False)
            except OSError:
                after = None
            moves.append((str(src), str(path), str(dest), before, after))
        finally:
            os.close(fd)
        resolved = str(dest.resolve())
    except (OSError, RuntimeError) as e:
        return None, str(e)
    try:
        log(("收藏 " if want else "取消收藏 ") + str(dest))
    except OSError:
        pass
    return resolved, ""


def cmd_favorite(path, flag):
    if flag not in ("0", "1"):
        print("favorite 的第二个参数是 0 或 1", file=sys.stderr)
        return 1

    def go():
        moves = []
        dest, err = _favorite_one(path, flag == "1", moves)
        if err:
            print(err, file=sys.stderr)
            return 1
        _flush_favorite_moves(moves)
        print(dest)
        return 0

    return _with_import_lock(go)


def _favorite_batch_run(items):
    if not items:
        return []

    def go():
        results = []
        moves = []
        for item in items:
            if not isinstance(item, dict):
                err = "favorite-batch 项必须是对象"
                log(err)
                results.append({"old": "", "new": "", "ok": False, "error": err})
                continue
            raw_path = item.get("path", "")
            raw_want = item.get("want")
            if isinstance(raw_want, bool):
                want = raw_want
            elif raw_want in ("0", "1"):
                want = raw_want == "1"
            else:
                err = "favorite-batch 的 want 必须是布尔值或 0/1"
                log(f"{err}: {raw_path}")
                results.append({"old": str(raw_path) if raw_path is not None else "", "new": "", "ok": False, "error": err})
                continue
            if not isinstance(raw_path, str) or not raw_path:
                err = "不是图库自己的文件，拒绝收藏"
                log(f"{err}: {raw_path}")
                results.append({"old": str(raw_path) if raw_path is not None else "", "new": "", "ok": False, "error": err})
                continue
            try:
                dest, err = _favorite_one(raw_path, want, moves)
            except OSError as e:
                dest, err = None, str(e)
            if err:
                log(f"批量收藏失败 {raw_path}: {err}")
                results.append({"old": raw_path, "new": "", "ok": False, "error": err})
            else:
                results.append({"old": raw_path, "new": dest, "ok": True, "error": ""})
        _flush_favorite_moves(moves)
        return results

    return _with_import_lock(go)


def cmd_favorite_batch(raw_input=None):
    text = sys.stdin.read() if raw_input is None else raw_input
    try:
        items = json.loads(text)
    except ValueError as e:
        msg = f"favorite-batch 输入不是有效 JSON：{e}"
        log(msg)
        print(msg, file=sys.stderr)
        return 1
    if not isinstance(items, list):
        msg = "favorite-batch 输入必须是 JSON 数组"
        log(msg)
        print(msg, file=sys.stderr)
        return 1
    results = _favorite_batch_run(items)
    for item in results:
        if not item["ok"]:
            print(f"{item['old']}: {item['error']}" if item["old"] else item["error"], file=sys.stderr)
    json.dump(results, sys.stdout, ensure_ascii=False)
    sys.stdout.write("\n")
    return 0


def _gio_trash(paths):
    result = subprocess.run(["gio", "trash", *paths], capture_output=True, text=True)
    if result.returncode:
        return (result.stderr or result.stdout or "").strip() or "无法放入回收站"
    return ""


def _trash_paths(paths, chunk_size=TRASH_CHUNK_SIZE):
    """gio 可能只移走部分文件。失败时只重试仍指向原文件的路径。"""
    trashed = []
    errors = {}
    items = list(dict.fromkeys(map(str, paths)))
    for i in range(0, len(items), chunk_size):
        with ExitStack() as stack:
            originals = {}
            for path in items[i:i + chunk_size]:
                try:
                    # 保留句柄，避免 unlink 后同名新文件复用原 inode。
                    fd = os.open(path, getattr(os, "O_PATH", os.O_RDONLY) | os.O_NOFOLLOW)
                    stack.callback(os.close, fd)
                    originals[path] = os.fstat(fd)
                except OSError as e:
                    errors[path] = str(e)
            if not originals:
                continue
            try:
                error = _gio_trash(originals)
            except OSError as e:
                errors.update(dict.fromkeys(originals, str(e)))
                continue
            if not error:
                trashed.extend(originals)
                continue
            for path, original in originals.items():
                try:
                    current = os.lstat(path)
                except FileNotFoundError:
                    trashed.append(path)
                    continue
                except OSError as e:
                    errors[path] = str(e)
                    continue
                if not os.path.samestat(original, current):
                    errors[path] = "文件已被替换，跳过删除"
                    continue
                try:
                    reason = error if len(originals) == 1 else _gio_trash([path])
                except OSError as e:
                    reason = str(e)
                if reason:
                    errors[path] = reason
                else:
                    trashed.append(path)
    for path, reason in errors.items():
        log(f"无法放入回收站 {path}: {reason}")
    return trashed, errors


def cmd_trash(path):
    if not is_owned(path):
        print("不是图库自己的文件，拒绝删除", file=sys.stderr)
        return 1
    src = Path(path).resolve()
    if not is_owned(src) or not src.is_file():
        print("不是图库自己的文件，拒绝删除", file=sys.stderr)
        return 1
    _, errors = _trash_paths([src])
    if errors:
        err = errors[str(src)]
        print(err, file=sys.stderr)
        return 1
    log("图库进回收站 " + str(src))
    print(src)
    return 0


def _trash_batch_run(paths):
    if not paths:
        return []
    results = [None] * len(paths)
    valid_entries = []
    unique_srcs = []
    seen_srcs = set()

    for idx, raw in enumerate(paths):
        if not isinstance(raw, str) or not raw or not is_owned(raw):
            err = "不是图库自己的文件，拒绝删除"
            log(f"批量删除拒绝 {raw}: {err}")
            results[idx] = {"path": str(raw) if raw is not None else "", "ok": False, "error": err}
            continue
        try:
            src = Path(raw).resolve()
        except (OSError, RuntimeError) as e:
            err = str(e)
            log(f"批量删除失败 {raw}: {err}")
            results[idx] = {"path": raw, "ok": False, "error": err}
            continue
        if not is_owned(src) or not src.is_file():
            err = "不是图库自己的文件，拒绝删除"
            log(f"批量删除拒绝 {raw}: {err}")
            results[idx] = {"path": raw, "ok": False, "error": err}
            continue
        src_str = str(src)
        valid_entries.append((idx, raw, src_str))
        if src_str not in seen_srcs:
            seen_srcs.add(src_str)
            unique_srcs.append(src_str)

    trashed_list, errors = _trash_paths(unique_srcs)
    trashed_set = set(trashed_list)
    for src_str in trashed_list:
        log("图库进回收站 " + src_str)
    for idx, raw, src_str in valid_entries:
        if src_str in trashed_set:
            results[idx] = {"path": raw, "ok": True, "error": ""}
        else:
            err = errors.get(src_str, "无法放入回收站")
            results[idx] = {"path": raw, "ok": False, "error": err}
    return results


def cmd_trash_batch(raw_input=None):
    text = sys.stdin.read() if raw_input is None else raw_input
    try:
        paths = json.loads(text)
    except ValueError as e:
        msg = f"trash-batch 输入不是有效 JSON：{e}"
        log(msg)
        print(msg, file=sys.stderr)
        return 1
    if not isinstance(paths, list):
        msg = "trash-batch 输入必须是 JSON 数组"
        log(msg)
        print(msg, file=sys.stderr)
        return 1
    results = _trash_batch_run(paths)
    for item in results:
        if not item["ok"]:
            print(f"{item['path']}: {item['error']}", file=sys.stderr)
    json.dump(results, sys.stdout, ensure_ascii=False)
    sys.stdout.write("\n")
    return 0


def _sweep_run(keep):
    settings = load_settings()
    if settings.get("_load_corrupted"):
        log("设置损坏，暂停自动清理")
        return 0
    days = retention_days(settings)
    if days <= 0:
        log("保存时间为永久，跳过清理")
        return 0
    cutoff = time.time() - timedelta(days=days).total_seconds()
    keep_set = set()
    for k in keep:
        try:
            keep_set.add(str(Path(k).resolve()))
        except (OSError, RuntimeError):
            keep_set.add(k)
    expired = []
    for path in owned_files(library_root()):
        if path.parent.name == FAVORITES or path.is_symlink():
            continue
        try:
            if str(path.resolve()) in keep_set:
                continue
            stat = path.stat()
        except (OSError, RuntimeError):
            continue
        # 文件名日期供展示。入库写新文件，mtime 无回填；ctime 可兜底旧文件保留了原 mtime 的情况。
        if _stamp_of(path.name) is None or max(stat.st_mtime, stat.st_ctime) >= cutoff:
            continue
        if not path.is_file() or not is_owned(path):
            continue
        expired.append(path)
    trashed, _errors = _trash_paths(expired)
    n = len(trashed)
    log(f"清理过期 {n} 张")
    return n


def cmd_sweep(keep):
    """同 Windows 版 Retention.SweepNow。绳上的路径由调用方传进来。"""
    print(_sweep_run(keep))
    return 0


def _reveal_run(path):
    if not is_owned(path):
        return False, "不是图库自己的文件"
    src = Path(path).resolve()
    if not src.is_file():
        return False, "文件不存在"
    result = subprocess.run(
        [
            "dbus-send", "--session", "--print-reply",
            "--dest=org.freedesktop.FileManager1",
            "/org/freedesktop/FileManager1",
            "org.freedesktop.FileManager1.ShowItems",
            "array:string:" + src.as_uri(),
            "string:",
        ],
        capture_output=True, text=True,
    )
    if result.returncode != 0:
        log("文件管理器接口失败，改为打开所在文件夹: " + (result.stderr or "").strip())
        subprocess.Popen(["xdg-open", str(src.parent)], start_new_session=True,
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return True, ""


def cmd_reveal(path):
    ok, err = _reveal_run(path)
    if not ok:
        print(err, file=sys.stderr)
        return 1
    return 0


# 内置主题和 Windows 版共用一份：仓库根目录 shared/themes。只拷了 linux/ 目录的安装退回 linux/themes。
BUILTIN_THEMES = next((d for d in (_HERE.parent / "shared" / "themes", _HERE / "themes") if d.is_dir()),
                      _HERE.parent / "shared" / "themes")
def read_settings_obj():
    return _settings.read_settings_obj(SETTINGS_FILE, log)


def save_settings(data):
    DATA.mkdir(parents=True, exist_ok=True)
    _settings.save_settings(SETTINGS_FILE, data)


def set_setting(key, value):
    """多个设置进程并行时，串行读改写，保留彼此写入的字段。"""
    import fcntl
    DATA.mkdir(parents=True, exist_ok=True)
    with open(DATA / "settings.lock", "a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        settings = read_settings_obj()
        settings[key] = value
        save_settings(settings)


def _theme_template():
    path = BUILTIN_THEMES / "polaroid-blue.json"
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        if isinstance(data, dict):
            return data
    except Exception as e:
        log(f"内置默认主题读不了：{e}")
    return THEME_FALLBACK


def normalize_theme(data, template=None):
    return _normalize_theme(data, _theme_template() if template is None else template)


def theme_file(tid):
    if not isinstance(tid, str) or not THEME_ID.match(tid):
        return None
    user = DATA / "themes" / f"{tid}.json"
    if user.is_file():
        return user
    builtin = BUILTIN_THEMES / f"{tid}.json"
    if builtin.is_file():
        return builtin
    return None


def load_theme(tid, *, template=None):
    if tid == "omarchy":
        spec = normalize_theme({"name": "跟随 Omarchy"}, template=template)
        spec["id"] = tid
        return spec
    path = theme_file(tid)
    if path is None:
        return None
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except Exception as e:
        log(f"主题 {tid} 读不了（{path}）：{e}，改用默认")
        return None
    if not isinstance(data, dict):
        log(f"主题 {tid} 不是对象，改用默认")
        return None
    spec = normalize_theme(data, template=template)
    spec["id"] = tid
    return spec


def default_theme(template=None):
    spec = load_theme("polaroid-blue", template=template)
    if spec is not None:
        return spec
    spec = normalize_theme(THEME_FALLBACK, template=template)
    spec["id"] = "polaroid-blue"
    return spec


def current_theme_id():
    try:
        data = read_settings_obj()
    except Exception:
        return "polaroid-blue"
    if "Theme" not in data and os.environ.get("OMARCHY_PATH", "").strip():
        return "omarchy"
    tid = data.get("Theme") or "polaroid-blue"
    if not isinstance(tid, str) or not THEME_ID.match(tid):
        return "polaroid-blue"
    return tid


def theme_options(*, previews=False, template=None):
    ids = []
    seen = set()
    for tid in ("polaroid-blue", "red-rope", "graphite", "linen"):
        if theme_file(tid):
            ids.append(tid)
            seen.add(tid)
    ids.append("omarchy")
    seen.add("omarchy")
    if BUILTIN_THEMES.is_dir():
        for path in sorted(BUILTIN_THEMES.glob("*.json")):
            if path.stem not in seen and THEME_ID.match(path.stem):
                ids.append(path.stem)
                seen.add(path.stem)
    user_dir = DATA / "themes"
    if user_dir.is_dir():
        for path in sorted(user_dir.glob("*.json")):
            if path.stem not in seen and THEME_ID.match(path.stem):
                ids.append(path.stem)
                seen.add(path.stem)
    tmpl = _theme_template() if template is None else template
    out = []
    for tid in ids:
        spec = load_theme(tid, template=tmpl)
        option = {"id": tid, "name": spec["name"] if spec else tid}
        if previews and spec and tid not in ("omarchy", "caelestia"):
            color = spec["rope"]["color"]
            if color in ("accent", "accent-strong"):
                color = spec["accent"]
            if color not in ("accent", "accent-strong"):
                option["preview"] = color
        out.append(option)
    return out


def list_themes():
    return [(option["id"], option["name"]) for option in theme_options()]


def emit_theme(spec):
    json.dump(spec, sys.stdout, ensure_ascii=False)
    sys.stdout.write("\n")
    sys.stdout.flush()


def _current_theme_spec(template=None):
    tid = current_theme_id()
    spec = load_theme(tid, template=template)
    if spec is None:
        log(f"当前主题 {tid} 不可用，退回默认")
        spec = default_theme(template=template)
    return spec


def cmd_theme_current():
    emit_theme(_current_theme_spec())
    return 0


def cmd_theme_init():
    tmpl = _theme_template()
    emit_theme({
        "current": _current_theme_spec(template=tmpl),
        "options": theme_options(previews=True, template=tmpl),
    })
    return 0


def cmd_theme_list(*, as_json=False, previews=False):
    if as_json:
        emit_theme(theme_options(previews=previews))
    else:
        for tid, name in list_themes():
            print(f"{tid} {name}")
    return 0


def _theme_set_run(tid):
    spec = load_theme(tid)
    if spec is None:
        return None, f"没有主题 {tid}"
    set_setting("Theme", tid)
    log(f"切换主题 {tid}")
    return spec, ""


def _theme_next_run():
    themes = list_themes()
    if not themes:
        return None, "没有主题"
    ids = [tid for tid, _ in themes]
    cur = current_theme_id()
    return _theme_set_run(ids[(ids.index(cur) + 1) % len(ids)] if cur in ids else ids[0])


def cmd_theme_set(tid):
    spec, err = _theme_set_run(tid)
    if err:
        print(err, file=sys.stderr)
        return 1
    emit_theme(spec)
    return 0


def cmd_theme_next():
    spec, err = _theme_next_run()
    if err:
        print(err, file=sys.stderr)
        return 1
    emit_theme(spec)
    return 0


# ---- 设置窗口（同 Windows SettingsWindow.cs）----

def _settings_get_data(*, include_themes=True):
    settings = load_settings()
    root = library_root()
    count, total = 0, 0
    for entry, _, _ in iter_owned_entries(root):
        try:
            total += entry.stat(follow_symlinks=False).st_size
            count += 1
        except OSError:
            pass
    days = retention_days(settings)
    data = {
        "libraryPath": str(root),
        "defaultLibraryPath": str(pictures_dir() / "系图"),
        "retentionDays": days if days in [d for d, _ in RETENTION_OPTIONS] else 30,
        "retentionOptions": [{"days": d, "label": label} for d, label in RETENTION_OPTIONS],
        "collect": collect_mode(settings),
        "collectImageUrls": collect_image_urls(settings),
        "collectOptions": [{"value": v, "label": label} for v, label in COLLECT_OPTIONS],
        "ui": "rope" if settings.get("ui") == "rope" else "drawer",
        "theme": current_theme_id(),
        "count": count,
        "occupied": total,
    }
    if include_themes:
        data["themes"] = theme_options()
    return data


def cmd_settings_get():
    """设置窗口打开时读一次：当前值、可选项、图库占用和张数。"""
    json.dump(_settings_get_data(), sys.stdout, ensure_ascii=False)
    sys.stdout.write("\n")
    return 0


def _settings_set_run(key, value):
    raw = str(value)
    if key == "RetentionDays":
        try:
            parsed = int(raw)
        except ValueError:
            parsed = None
        if parsed not in [d for d, _ in RETENTION_OPTIONS]:
            return None, f"RetentionDays 只能是 {', '.join(str(d) for d, _ in RETENTION_OPTIONS)}"
    elif key == "Collect":
        if raw not in COLLECT_MODES:
            return None, f"Collect 只能是 {', '.join(COLLECT_MODES)}"
        parsed = raw
    elif key == "CollectImageUrls":
        if raw.lower() not in ("true", "false", "1", "0"):
            return None, "CollectImageUrls 只能是 true、false、1 或 0"
        parsed = raw.lower() in ("true", "1")
    elif key == "ui":
        if raw not in ("drawer", "rope"):
            return None, "ui 只能是 drawer 或 rope"
        parsed = raw
    else:
        return None, f"settings-set 不管 {key}"
    set_setting(key, parsed)
    log(f"设置 {key} = {parsed}")
    return parsed, ""


def cmd_settings_set(key, value):
    """只改设置窗口管理的字段，其他字段原样保留。"""
    parsed, err = _settings_set_run(key, value)
    if err:
        print(err, file=sys.stderr)
        return 1
    print(parsed)
    return 0


def _same_dir(a, b):
    try:
        return a.resolve() == b.resolve()
    except OSError:
        return False


def _library_move_run(dest, move):
    if move not in ("0", "1"):
        return None, "library-move 的第二个参数是 0 或 1"
    target = Path(dest).expanduser()
    if not target.is_absolute():
        return None, "图库位置要写绝对路径"
    import shutil

    def go():
        old_root = library_root()
        if old_root.is_dir() and old_root.resolve() in target.resolve().parents:
            return None, "新位置不能放在原图库里面"
        target.mkdir(parents=True, exist_ok=True)
        (target / FAVORITES).mkdir(exist_ok=True)
        new_root = target.resolve()
        moved = []
        if move == "1" and old_root.is_dir() and not _same_dir(old_root, new_root):
            for f in list(owned_files(old_root)):
                parsed = _stamp_of(f.name)
                if not parsed:
                    continue
                when, label = parsed
                dest_dir = new_root / f.parent.name
                dest_dir.mkdir(parents=True, exist_ok=True)
                out = dest_dir / f.name
                if out.exists():
                    out = unique_named(dest_dir, label, when)
                src = str(f.resolve())
                shutil.move(str(f), str(out))
                moved.append([src, str(out.resolve())])
        set_setting("LibraryPath", str(new_root))
        try:
            HASH_CACHE.unlink()
        except FileNotFoundError:
            pass
        _HASH_MEM["key"] = None
        log(f"图库位置 {new_root}，搬了 {len(moved)} 张")
        return {"root": str(new_root), "moved": moved}, ""

    return _with_import_lock(go)


def cmd_library_move(dest, move):
    """换图库位置（同 Library.ChangeRoot）。move 为 1 时把系图自己的文件按原来的子文件夹搬过去，
    重名另起 _n。别的文件不碰。输出一行 JSON：root 和 moved（[旧路径, 新路径] 列表），绳上路径按它改。"""
    out, err = _library_move_run(dest, move)
    if err:
        print(err, file=sys.stderr)
        return 1
    json.dump(out, sys.stdout, ensure_ascii=False)
    sys.stdout.write("\n")
    return 0


def _pick_folder_run(start):
    import shutil
    if shutil.which("zenity"):
        cmd = ["zenity", "--file-selection", "--directory", "--title=选择图库位置", f"--filename={start}/"]
    elif shutil.which("kdialog"):
        cmd = ["kdialog", "--getexistingdirectory", start, "--title", "选择图库位置"]
    else:
        return "", "没有 zenity 或 kdialog，直接在框里输入路径", 3
    return subprocess.run(cmd, capture_output=True, text=True).stdout.strip(), "", 0


def cmd_pick_folder(start):
    """有 zenity 或 kdialog 就弹系统的选文件夹对话框，输出选中的路径；取消或都没有时什么也不输出。"""
    out, err, code = _pick_folder_run(start)
    if err:
        print(err, file=sys.stderr)
        return code
    if out:
        print(out)
    return 0


# ---- 编辑（同 Windows 长按 / 「用画图编辑」）----

def is_kde_session(env=None):
    env = os.environ if env is None else env
    if env.get("HYPRLAND_INSTANCE_SIGNATURE") or env.get("SWAYSOCK"):
        return False
    return ("kde" in env.get("XDG_CURRENT_DESKTOP", "").lower().split(":")
            or env.get("KDE_FULL_SESSION") == "true")


def editor_command(path, env=None, which=None):
    """按顺序挑编辑器：$XITU_EDITOR（可带参数，路径接在最后；写了 {} 就替换成路径），
    KDE 上接着用 Spectacle，其余依次为 satty、swappy 和 xdg-open。返回 (名字, 命令)。"""
    import shlex
    import shutil
    env = os.environ if env is None else env
    which = which or shutil.which
    custom = (env.get("XITU_EDITOR") or "").strip()
    if custom:
        try:
            parts = shlex.split(custom)
        except ValueError:
            parts = []
        if parts:
            if any("{}" in a for a in parts):
                parts = [a.replace("{}", path) for a in parts]
            else:
                parts.append(path)
            return parts[0], parts
    if is_kde_session(env) and which("spectacle"):
        return "spectacle", ["spectacle", "-E", path]
    if which("satty"):
        return "satty", ["satty", "--filename", path, "--output-filename", path]
    if which("swappy"):
        return "swappy", ["swappy", "-f", path, "-o", path]
    return "xdg-open", ["xdg-open", path]


def _edit_run(path):
    if not is_owned(path) or not Path(path).is_file():
        return "", "不是图库自己的文件，拒绝编辑"
    name, cmd = editor_command(str(Path(path).resolve()))
    try:
        subprocess.Popen(cmd, start_new_session=True, stdin=subprocess.DEVNULL,
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    except OSError as e:
        return "", f"打不开编辑器 {name}：{e}"
    log(f"编辑 {path}（{name}）")
    return name, ""


def cmd_edit(path):
    """打开编辑器后马上返回，输出用的编辑器名字。只编辑系图自己的文件。"""
    name, err = _edit_run(path)
    if err:
        print(err, file=sys.stderr)
        return 1
    print(name)
    return 0


# ---- 自带截图（同 Windows Ctrl+Shift+A）：slurp 框选，grim 截 ----

def window_boxes(clients, monitors):
    """slurp 的预设框：当前各屏可见工作区上的窗口，每行「x,y wxh 标题」。点一下窗口就截这个窗口。"""
    active = set()
    for m in monitors or []:
        ws = (m.get("activeWorkspace") or {}).get("id")
        if ws is not None:
            active.add(ws)
        special = (m.get("specialWorkspace") or {}).get("id")
        if special:
            active.add(special)
    lines = []
    for c in clients or []:
        if not c.get("mapped", True) or c.get("hidden"):
            continue
        if (c.get("workspace") or {}).get("id") not in active:
            continue
        at, size = c.get("at") or [0, 0], c.get("size") or [0, 0]
        if size[0] <= 0 or size[1] <= 0:
            continue
        title = " ".join(str(c.get("title") or c.get("class") or "").split())
        lines.append(f"{int(at[0])},{int(at[1])} {int(size[0])}x{int(size[1])} {title}".rstrip())
    return lines


def _hypr_json(what):
    try:
        out = subprocess.run(["hyprctl", "-j", what], capture_output=True, text=True, timeout=3)
        return json.loads(out.stdout) if out.returncode == 0 else []
    except Exception:
        return []


def sway_window_boxes(tree):
    """Sway（swaymsg -t get_tree）里各屏当前看得见的窗口，格式同 window_boxes。"""
    lines = []

    def walk(node):
        kids = list(node.get("nodes") or []) + list(node.get("floating_nodes") or [])
        if node.get("type") in ("con", "floating_con") and not kids:
            r = node.get("rect") or {}
            w, h = int(r.get("width") or 0), int(r.get("height") or 0)
            if node.get("visible") and w > 0 and h > 0:
                title = " ".join(str(node.get("name") or node.get("app_id") or "").split())
                lines.append(f"{int(r.get('x') or 0)},{int(r.get('y') or 0)} {w}x{h} {title}".rstrip())
            return
        for k in kids:
            walk(k)

    if isinstance(tree, dict):
        walk(tree)
    return lines


def _sway_tree():
    try:
        out = subprocess.run(["swaymsg", "-t", "get_tree", "-r"], capture_output=True, text=True, timeout=3)
        return json.loads(out.stdout) if out.returncode == 0 else {}
    except Exception:
        return {}


def capture_boxes(which=None):
    """slurp 的预设窗口框：Hyprland 走 hyprctl，Sway 走 swaymsg；别的桌面没有，只能拖框或选整块屏。"""
    import shutil
    which = which or shutil.which
    if os.environ.get("HYPRLAND_INSTANCE_SIGNATURE") and which("hyprctl"):
        return window_boxes(_hypr_json("clients"), _hypr_json("monitors"))
    if os.environ.get("SWAYSOCK") and which("swaymsg"):
        return sway_window_boxes(_sway_tree())
    return []


def copy_to_clipboard_enabled(settings):
    """设置 CopyToClipboard，默认开（同 Windows Settings.cs）。"""
    v = settings.get("CopyToClipboard")
    return True if v is None else bool(v)


def capture_grim():
    boxes = capture_boxes()
    # 没有预设框时 stdin 必须是空的：slurp 把一个空行当成「invalid box format」直接退出
    sel = subprocess.run(["slurp", "-o", "-d"], input="".join(b + "\n" for b in boxes), capture_output=True, text=True)
    geom = sel.stdout.strip()
    if sel.returncode != 0 or not geom:
        log("截图已取消")
        return None, ""
    shot = subprocess.run(["grim", "-g", geom, "-"], capture_output=True)
    if shot.returncode != 0 or not shot.stdout:
        raise OSError("grim 截图失败：" + shot.stderr.decode(errors="replace").strip())
    return shot.stdout, geom


def capture_spectacle():
    import tempfile
    runtime = os.environ.get("XDG_RUNTIME_DIR", "")
    if not os.path.isabs(runtime):
        raise OSError("Spectacle 截图需要有效的 XDG_RUNTIME_DIR")
    # 子目录避开截图文件夹的非递归监听，统一由本次 capture 导入。
    with tempfile.TemporaryDirectory(prefix="xitu-capture-", dir=runtime) as directory:
        path = Path(directory) / "capture.png"
        subprocess.run(["spectacle", "-b", "-n", "-r", "-k", "-o", str(path)],
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        return path.read_bytes() if path.is_file() else None


# KWin 6 的叠放顺序从下到上；几何保留为 QRectF 对应的逻辑坐标。
KWIN_CAPTURE_SCRIPT = """
var windows = [];
var stack = workspace.stackingOrder;
var desktop = workspace.currentDesktop;
var screen = workspace.activeScreen;
for (var i = 0; i < stack.length; i++) {
    var win = stack[i];
    if (!win || win.deleted) continue;
    var desktops = [];
    for (var j = 0; j < win.desktops.length; j++)
        desktops.push(win.desktops[j].id);
    var g = win.frameGeometry;
    windows.push({
        app: String(win.resourceClass), output: win.output ? win.output.name : "",
        normal: win.normalWindow, minimized: win.minimized,
        desktops: desktops, activities: win.activities ? Array.from(win.activities) : [],
        x: g.x, y: g.y, w: g.width, h: g.height
    });
}
var cursor = workspace.cursorPos;
callDBus("%SERVICE%", "/", "org.xitu.Capture", "windows", JSON.stringify({
    screen: screen ? screen.name : "",
    cursor: cursor ? {x: cursor.x, y: cursor.y} : null,
    desktop: desktop ? desktop.id : "",
    activity: workspace.currentActivity || "",
    windows: windows
}));
"""


def query_kwin_capture(directory):
    """临时载入 KWin 脚本，在会话总线上收一次窗口快照。"""
    from uuid import uuid4

    import dbus.service
    from dbus.mainloop.glib import DBusGMainLoop
    from gi.repository import GLib

    name = "org.xitu.Capture.p" + uuid4().hex
    script = directory / "windows.js"
    script.write_text(KWIN_CAPTURE_SCRIPT.replace("%SERVICE%", name), encoding="utf-8")
    bus = dbus.SessionBus(private=True, mainloop=DBusGMainLoop())
    loop = GLib.MainLoop()
    payload = None
    run_error = None

    class _QuietBusName(dbus.service.BusName):
        # 私有连接在 finally 里已关闭，BusName 析构时再去释放名字会报 Connection is closed；
        # 名字随连接关闭已由总线收回，这里吞掉这条无害的异常，免得 stderr 被当成截图错误弹通知
        def __del__(self):
            try:
                super().__del__()
            except Exception:
                pass

    class Receiver(dbus.service.Object):
        @dbus.service.method("org.xitu.Capture", in_signature="s", out_signature="")
        def windows(self, value):
            nonlocal payload
            payload = str(value)
            loop.quit()

    def failed(error):
        nonlocal run_error
        run_error = error
        loop.quit()

    def timed_out():
        failed(TimeoutError("KWin 未返回窗口列表"))
        return GLib.SOURCE_CONTINUE  # 统一在 finally 中移除

    service = "org.kde.KWin"
    scripting = "org.kde.kwin.Scripting"
    try:
        bus_name = _QuietBusName(name, bus=bus, do_not_queue=True)
        receiver = Receiver(bus_name, "/")
        try:
            script_id = bus.call_blocking(service, "/Scripting", scripting, "loadScript",
                                          "ss", (str(script), name), timeout=1)
            if script_id < 0:
                raise OSError("KWin 无法载入截图脚本")
            timer = GLib.timeout_add(3000, timed_out)
            try:
                bus.call_async(service, f"/Scripting/Script{script_id}", "org.kde.kwin.Script",
                               "run", "", (), lambda: None, failed, timeout=3)
                loop.run()
                if run_error is not None:
                    raise run_error
                return json.loads(payload)
            finally:
                GLib.source_remove(timer)
        finally:
            try:
                bus.call_blocking(service, "/Scripting", scripting, "unloadScript",
                                  "s", (name,), timeout=1)
            finally:
                receiver.remove_from_connection()
    finally:
        bus.close()


def kwin_capture_boxes(snapshot, screen, x, y, w, h):
    """保留当前活动、桌面和屏幕上的窗口，裁到屏内，最上层在前。"""
    boxes = []
    for win in reversed(snapshot["windows"]):
        if (not win["normal"] or win["minimized"] or win["output"] != screen
                or win["app"].lower() in {"quickshell", "org.quickshell"}):
            continue
        if win["desktops"] and snapshot["desktop"] not in win["desktops"]:
            continue
        if snapshot["activity"] and win["activities"] and snapshot["activity"] not in win["activities"]:
            continue
        left, top = max(0, win["x"] - x), max(0, win["y"] - y)
        right = min(w, win["x"] - x + win["w"])
        bottom = min(h, win["y"] - y + win["h"])
        if right > left and bottom > top:
            boxes.append({"x": left, "y": top, "w": right - left, "h": bottom - top})
    return boxes


def kwin_capture_cursor(snapshot, x, y, w, h):
    """按快捷键时的光标位置，换算到这块屏内；不在屏上或取不到时返回 None。"""
    cursor = snapshot.get("cursor")
    try:
        cx, cy = float(cursor["x"]) - x, float(cursor["y"]) - y
    except (KeyError, TypeError, ValueError):
        return None
    return {"x": cx, "y": cy} if 0 <= cx < w and 0 <= cy < h else None


def freeze_spectacle(path):
    from PIL import Image

    # 单独启动，避免请求转发给已打开的 Spectacle 编辑窗口，导致命令提前退出。
    result = subprocess.run(["spectacle", "-b", "-n", "-m", "--new-instance", "-o", str(path)],
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=5)
    if result.returncode != 0 or not path.is_file():
        raise OSError("Spectacle 未保存当前屏幕")
    with Image.open(path) as image:
        return image.size


def cmd_capture_prepare(screen, x, y, w, h, dpr):
    from concurrent.futures import ThreadPoolExecutor
    import math
    import signal
    import tempfile
    from shutil import which

    if not which("spectacle"):
        return 3  # 由原来的 capture 路径统一提示缺少截图工具
    runtime = os.environ.get("XDG_RUNTIME_DIR", "")
    if not os.path.isabs(runtime):
        raise OSError("冻结截图需要有效的 XDG_RUNTIME_DIR")
    x, y, w, h, dpr = map(float, (x, y, w, h, dpr))
    if not screen or not all(map(math.isfinite, (x, y, w, h, dpr))) or min(w, h, dpr) <= 0:
        raise ValueError("无有效的截图屏幕")

    def terminate(signum, _frame):
        raise SystemExit(128 + signum)

    old_handler = signal.signal(signal.SIGTERM, terminate)
    try:
        with tempfile.TemporaryDirectory(prefix="xitu-capture-", dir=runtime) as directory:
            directory = Path(directory)
            path = directory / "frozen.png"
            boxes = []
            cursor = None
            active = ""
            with ThreadPoolExecutor(max_workers=1) as workers:
                image = workers.submit(freeze_spectacle, path)
                try:
                    snapshot = query_kwin_capture(directory)
                    active = snapshot["screen"]
                    boxes = kwin_capture_boxes(snapshot, screen, x, y, w, h)
                    cursor = kwin_capture_cursor(snapshot, x, y, w, h)
                except Exception as e:
                    log(f"KWin 窗口列表不可用：{e}")
                pw, ph = image.result()
            # 当前输出可能在快捷键触发后变化，所以核对屏名和长宽比。不用 dpr 比对像素：
            # Wayland 分数缩放（如 1.1、1.25）时 Qt 报的 devicePixelRatio 是取整后的 2，
            # 乘出来和冻结图对不上；裁剪用的缩放系数一律按冻结图实际像素 / 逻辑尺寸计算。
            if (active and active != screen) or abs(pw / ph - w / h) > 0.01 * (w / h):
                raise OSError("冻结图与目标屏幕不一致")
            shot = {"path": str(path), "screen": screen, "x": x, "y": y, "w": w, "h": h,
                    "scale": pw / w, "scaleY": ph / h, "windows": boxes, "cursor": cursor}
            print(json.dumps(shot, ensure_ascii=False), flush=True)
            # 界面关闭或裁剪完成后释放 stdin；临时图始终由创建它的进程清理。
            sys.stdin.readline()
    finally:
        signal.signal(signal.SIGTERM, old_handler)
    return 0


def cmd_capture_crop(path, x, y, w, h, sx, sy, screen_x, screen_y):
    import math

    from PIL import Image

    x, y, w, h, sx, sy, screen_x, screen_y = values = tuple(
        map(float, (x, y, w, h, sx, sy, screen_x, screen_y)))
    if not all(map(math.isfinite, values)) or min(w, h, sx, sy) <= 0:
        raise ValueError("截图裁剪区域无效")
    with Image.open(path) as image:
        left, top = max(0, x), max(0, y)
        right, bottom = min(image.width / sx, x + w), min(image.height / sy, y + h)
        if right <= left or bottom <= top:
            raise ValueError("截图裁剪区域在屏幕外")
        pixels = (math.floor(left * sx), math.floor(top * sy),
                  min(image.width, math.ceil(right * sx)), min(image.height, math.ceil(bottom * sy)))
        data = io.BytesIO()
        image.crop(pixels).save(data, format="PNG")
    # 飞行动画沿用全局逻辑坐标；只有裁剪本身使用物理像素。
    box = {"x": screen_x + left, "y": screen_y + top, "w": right - left, "h": bottom - top}
    return finish_capture(data.getvalue(), box, "KWin")


def cmd_capture():
    """框选截图进图库，输出 JSON；取消时无输出。"""
    import shutil
    kde = is_kde_session()
    missing = [tool for tool in (("spectacle",) if kde else ("grim", "slurp"))
               if not shutil.which(tool)]
    use_spectacle = kde or bool(missing and shutil.which("spectacle"))
    if missing and (kde or not use_spectacle):
        print("没装 " + " / ".join(missing) + "，先用系统截图键；截到截图文件夹的图会自动挂上", file=sys.stderr)
        return 3
    try:
        data, geom = (capture_spectacle(), "") if use_spectacle else capture_grim()
    except OSError as e:
        print(str(e) + "。可用系统截图键继续收图", file=sys.stderr)
        return 1
    if not data:
        return 0
    box = parse_geometry(geom)
    if use_spectacle:
        # PNG 的 IHDR 里是图片尺寸，供无框选坐标时按原比例从屏幕中央起飞。
        box = {"imageWidth": int.from_bytes(data[16:20], "big"),
               "imageHeight": int.from_bytes(data[20:24], "big")}
    return finish_capture(data, box, geom or "Spectacle")


def finish_capture(data, geometry, description):
    dest, _, err, prepared = _import_bytes_prepared(data, "截图")
    if dest is None:
        print("截到的图解不开", file=sys.stderr)
        return 1
    log(f"截图 {description} {dest}")
    if copy_to_clipboard_enabled(load_settings()):
        try:
            if cmd_copy is _CMD_COPY and prepared is not None:
                _copy_prepared(*prepared)
            else:
                cmd_copy(str(dest))
        except Exception as e:
            log(f"截图复制失败：{e}")
    out = {"path": str(Path(dest).resolve())}
    out.update(geometry or {})
    json.dump(out, sys.stdout, ensure_ascii=False)
    sys.stdout.write("\n")
    return 0


def parse_geometry(geom):
    """slurp 的「x,y wxh」→ {x, y, w, h}（全局逻辑坐标），界面拿它从框选处起飞。读不懂返回 None。"""
    m = re.match(r"^\s*(-?\d+),(-?\d+)\s+(\d+)x(\d+)", geom or "")
    if not m:
        return None
    x, y, w, h = (int(v) for v in m.groups())
    return {"x": x, "y": y, "w": w, "h": h}


# ---- 另存为（同 Windows GrabArea.SaveAs）----

def save_dialog_command(start, which=None):
    """有 zenity 或 kdialog 就用它弹保存对话框（会问要不要覆盖），都没有返回 None。"""
    import shutil
    which = which or shutil.which
    if which("zenity"):
        return ["zenity", "--file-selection", "--save", "--confirm-overwrite",
                "--title=另存为", f"--filename={start}", "--file-filter=PNG 图片 | *.png"]
    if which("kdialog"):
        return ["kdialog", "--getsavefilename", str(start), "*.png", "--title", "另存为"]
    return None


def _save_as_run(path, dest=None):
    import shutil
    if not is_owned(path) or not Path(path).is_file():
        return "", "不是图库自己的文件", 1
    src = Path(path).resolve()
    if dest is None:
        cmd = save_dialog_command(pictures_dir() / src.name)
        if cmd is None:
            return "", "没有 zenity 或 kdialog，弹不出保存对话框；可以右键「在文件管理器中显示」再复制", 3
        dest = subprocess.run(cmd, capture_output=True, text=True).stdout.strip()
        if not dest:
            return "", "", 0
    out = Path(dest).expanduser()
    if out.suffix == "":
        out = out.with_suffix(".png")
    if out.exists() and out.resolve() == src:
        return str(out), "", 0
    out.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(src, out)
    log(f"另存为 {out}")
    return str(out), "", 0


def cmd_save_as(path, dest=None):
    """把系图自己的一张图复制一份到 dest；没给 dest 就弹对话框问。输出保存的位置，取消时不输出。
    没加扩展名就补 .png。没有对话框工具时退出码 3。"""
    out, err, code = _save_as_run(path, dest)
    if err:
        print(err, file=sys.stderr)
        return code
    if out:
        print(out)
    return 0


def _import_file_result(path, label, *, auto=False, created=False, ready=False):
    if auto:
        if collect_mode(load_settings()) == "own" or not is_screenshot_file(path):
            return "", ""
        if created:
            p = Path(path)
            if p.suffix.lower() != ".png" or not p.is_file():
                return "", ""
            try:
                data, st = _read_file_bounded(p)
            except OSError:
                return "", ""
            if data is None:
                log(f"太大 {p}")
                return "", _size_limit_message()
            if not _is_complete_png_bytes(data):
                return "", ""
            dest, recent_match, err = _import_bytes_with_error(data, "截图", datetime.fromtimestamp(st.st_mtime))
            if recent_match:
                return "", ""
            return (str(dest), "") if dest else ("", f"图片解不开，不进图库：{err}" if err else "图片解不开，不进图库")
    p = Path(path)
    if is_owned(p):
        return str(p.resolve()), ""
    if ready:
        try:
            if p.stat().st_size <= 0 and not wait_stable(p):
                log(f"读不到稳定的文件 {p}")
                return "", f"读不到稳定的文件 {p}"
        except OSError:
            if not wait_stable(p):
                log(f"读不到稳定的文件 {p}")
                return "", f"读不到稳定的文件 {p}"
    elif not wait_stable(p):
        log(f"读不到稳定的文件 {p}")
        return "", f"读不到稳定的文件 {p}"
    try:
        data, st = _read_file_bounded(p)
    except OSError as e:
        log(f"读不到文件 {p}：{e}")
        return "", f"读不到文件：{e}"
    if data is None:
        log(f"太大 {p}")
        return "", _size_limit_message()
    when = datetime.fromtimestamp(st.st_mtime)
    dest, recent_match, err = _import_bytes_with_error(
        data, "截图" if auto else label, when, from_clipboard=(not auto and label == "剪贴板")
    )
    if auto and recent_match:
        return "", ""
    if dest is None:
        return "", f"图片解不开，不进图库：{err}" if err else "图片解不开，不进图库"
    return str(dest), ""


def _fetch_result(url):
    import urllib.request
    parts = urllib.parse.urlsplit(url)
    if parts.scheme not in ("http", "https") or not parts.netloc:
        log(f"拒绝的地址 {url}")
        return "", "只接受 http(s) 图片地址"
    req = urllib.request.Request(url, headers={"User-Agent": "Xitu/1.0"})
    try:
        resp = _http_only_opener().open(req, timeout=FETCH_TIMEOUT)
    except Exception as e:
        log(f"下载失败 {url}：{e}")
        return "", f"下载失败：{e}"
    with resp:
        final = resp.geturl()
        if urllib.parse.urlsplit(final).scheme not in ("http", "https"):
            log(f"拒绝的最终地址 {final}")
            return "", "拒绝跳转到非 http(s)"
        ctype = resp.headers.get("Content-Type", "").split(";")[0].strip().lower()
        if not ctype.startswith("image/"):
            log(f"不是图片 {url} Content-Type={ctype or '空'}")
            return "", f"不是图片：{ctype or '无 Content-Type'}"
        declared = resp.headers.get("Content-Length")
        if declared:
            try:
                if int(declared) > FETCH_MAX:
                    log(f"太大 {url} Content-Length={declared}")
                    return "", _size_limit_message()
            except ValueError:
                pass
        data = _read_bounded(resp, FETCH_MAX)
        if data is None:
            log(f"太大 {url}")
            return "", _size_limit_message()
    if not data:
        return "", "空的图片"
    dest, _, err = _import_bytes_with_error(data, "拖入")
    if dest is None:
        return "", f"图片解不开，不进图库：{err}" if err else "图片解不开，不进图库"
    return str(dest), ""


def _import_b64_result(label, payload_text):
    import base64
    raw = payload_text.encode("ascii", "ignore") if isinstance(payload_text, str) else payload_text
    if len(raw) > _b64_read_limit():
        log("import-b64 输入超过上限")
        return "", _size_limit_message()
    try:
        data = base64.b64decode(raw.strip(), validate=False)
    except Exception as e:
        return "", f"图像数据解不开：{e}"
    if not data:
        return "", "图像数据是空的"
    if len(data) > FETCH_MAX:
        return "", _size_limit_message()
    dest, _, err = _import_bytes_with_error(data, label or "拖入")
    if dest is None:
        return "", f"图片解不开，不进图库：{err}" if err else "图片解不开，不进图库"
    return str(dest), ""


def _clip_import_bitmap_data(data):
    if not data:
        return "", ""
    digest = sha256_bytes(data)
    now = time.time()
    try:
        own = json.loads(OWN_CLIP.read_text(encoding="utf-8"))
        if 0 <= now - own.get("time", 0) < OWN_CLIP_SECONDS:
            if own.get("hash") == digest or (own.get("pixels") and own["pixels"] == pixel_hash(data)):
                return "", ""
    except (OSError, ValueError, TypeError, AttributeError, ImageDecodeError):
        pass
    label = "剪贴板"
    data_len = len(data)
    for shots, _ in screenshot_dirs():
        try:
            with os.scandir(shots) as entries:
                for entry in entries:
                    if not entry.name.lower().endswith(".png"):
                        continue
                    try:
                        st = entry.stat()
                    except OSError:
                        continue
                    if now - st.st_mtime < 5 and st.st_size == data_len and sha256_bytes(Path(entry.path).read_bytes()) == digest:
                        label = "截图"
                        break
            if label == "截图":
                break
        except OSError:
            pass
    path, recent_match, err = _import_bytes_with_error(data, label, from_clipboard=True)
    if recent_match:
        return "", ""
    if path is None:
        return "", f"图片解不开，不进图库：{err}" if err else "图片解不开，不进图库"
    return str(path), ""


def _clip_import_url_result(kind, value):
    import base64
    import http.client
    try:
        if kind == "data":
            data = base64.b64decode(value, validate=True)
        elif kind == "x_photo":
            data = _download_x_photo(value)
        else:
            data = _download_clipboard_image(value)
        if not data or len(data) > FETCH_MAX:
            raise ValueError("无效的图片长度")
        path, recent_match, err = _import_bytes_with_error(data, "剪贴板", from_clipboard=True)
        if err:
            log("剪贴板链接图片解码失败：" + err)
        elif path and not recent_match:
            return str(path)
    except ValueError as exc:
        log(f"剪贴板图片链接导入失败：{exc}")
    except (OSError, http.client.HTTPException) as exc:
        log(f"剪贴板图片链接导入失败：{type(exc).__name__}")
    return ""


def _theme_init_data():
    tmpl = _theme_template()
    return {"current": _current_theme_spec(template=tmpl), "options": theme_options(previews=True, template=tmpl)}


def _worker_dispatch(cmd, args):
    a = args if isinstance(args, dict) else {}
    table = {
        "missing": lambda: ([p for p in (a.get("paths") or []) if isinstance(p, str) and p and not os.path.exists(p)], ""),
        "load-state": lambda: (_load_state_list(), ""),
        "save-state": lambda: (cmd_save_state(a.get("paths") or []) == 0, ""),
        "scan": lambda: (_scan_data(), ""),
        "favorite-batch": lambda: (_favorite_batch_run(a.get("items") or []), ""),
        "trash-batch": lambda: (_trash_batch_run(a.get("paths") or []), ""),
        "sweep": lambda: (_sweep_run(a.get("keep") or []), ""),
        "copy": lambda: (cmd_copy(a["path"]) == 0, ""),
        "reveal": lambda: _reveal_run(a["path"]),
        "edit": lambda: _edit_run(a["path"]),
        "save-as": lambda: _save_as_run(a["path"], a.get("dest"))[:2],
        "pick-folder": lambda: _pick_folder_run(a.get("start") or str(HOME))[:2],
        "library-root": lambda: (str(library_root()), ""),
        "library-move": lambda: _library_move_run(a["dest"], "1" if a.get("move") else "0"),
        "settings-get": lambda: (_settings_get_data(include_themes=bool(a.get("themes", False))), ""),
        "settings-set": lambda: (lambda v, e: (None, e) if e else ({"key": a["key"], "value": v}, ""))(*_settings_set_run(a["key"], a["value"])),
        "theme-init": lambda: (_theme_init_data(), ""),
        "theme-current": lambda: (_current_theme_spec(), ""),
        "theme-list": lambda: (theme_options(previews=bool(a.get("previews", True))), ""),
        "theme-set": lambda: _theme_set_run(a.get("id") or ""),
        "theme-next": _theme_next_run,
        "import": lambda: _import_file_result(a["path"], a.get("source") or "文件",
                                              auto=bool(a.get("auto")), created=bool(a.get("created")), ready=bool(a.get("ready"))),
        "import-b64": lambda: _import_b64_result(a.get("source") or "拖入", a.get("payload") or ""),
        "fetch": lambda: _fetch_result(a["url"]),
        "check-deps": lambda: ([{"name": n, "use": u, "required": r} for n, u, r in _check_deps_run(notify=bool(a.get("notify")))[0]], ""),
    }
    fn = table.get(cmd)
    return fn() if fn is not None else (None, f"不认识的命令 {cmd}")


_WORKER_ASYNC_CMDS = frozenset({
    "import", "import-b64", "fetch", "sweep", "library-move", "save-as", "pick-folder", "reveal", "check-deps"
})


def cmd_worker(watch=False):
    """统一常驻助手：stdin 收 JSON-RPC 请求，stdout 发响应与后台监听推送，避免高频起解释器。"""
    from concurrent.futures import ThreadPoolExecutor
    import shutil

    _set_pdeathsig()
    emit_lock = threading.Lock()
    stop_event = threading.Event()
    child_procs = [None, None]
    child_lock = threading.Lock()
    pool = ThreadPoolExecutor(max_workers=4)

    def emit(obj):
        line = json.dumps(obj, ensure_ascii=False) + "\n"
        with emit_lock:
            try:
                sys.stdout.write(line)
                sys.stdout.flush()
            except BrokenPipeError:
                stop_event.set()

    def set_proc(slot, proc):
        with child_lock:
            child_procs[slot] = proc

    def emit_import(dest, err):
        if dest:
            emit({"event": "hang", "path": dest})
        elif err:
            emit({"event": "log", "message": err})

    def handle_request(req_id, cmd, args):
        try:
            result, err = _worker_dispatch(cmd, args)
            emit({"id": req_id, "ok": not err, "result": result, "error": err or ""})
        except Exception as exc:
            log(f"worker {cmd} 失败：{exc!r}")
            emit({"id": req_id, "ok": False, "result": None, "error": str(exc)})

    def shots_thread():
        def on_shot(event, file_path):
            if not re.search(r"\.(png|jpe?g|webp)$", str(file_path), re.I):
                return
            pool.submit(lambda: emit_import(*_import_file_result(
                str(file_path), "截图", auto=True,
                created=(event == "CREATE"), ready=(event in ("CLOSE_WRITE", "MOVED_TO")),
            )))
        while not stop_event.is_set():
            try:
                _watch_shots_loop(on_shot, stop_event=stop_event, proc_hook=lambda p: set_proc(0, p))
            except Exception as exc:
                log(f"截图监听异常：{exc!r}")
            if not stop_event.is_set():
                stop_event.wait(5)

    def clip_thread():
        if not shutil.which("wl-paste"):
            log("没有 wl-paste，剪贴板自动收集停用")
            return
        while not stop_event.is_set():
            armed_at = time.monotonic() + 2.0
            proc = None
            try:
                proc = subprocess.Popen(["wl-paste", "--watch", "echo"], stdout=subprocess.PIPE,
                                        stderr=subprocess.DEVNULL, text=True, preexec_fn=_set_pdeathsig)
                set_proc(1, proc)
                for _ in proc.stdout:
                    if stop_event.is_set():
                        break
                    if time.monotonic() < armed_at:
                        continue
                    try:
                        source = _clip_source(clip_types(), load_settings())
                    except Exception as exc:
                        log(f"剪贴板检测失败：{exc!r}")
                        continue
                    if source is None:
                        continue
                    kind, value = source
                    if kind == "bitmap":
                        status, data = _read_clipboard_bitmap_retry(value)
                        if status == "too_large":
                            log("剪贴板" + _size_limit_message())
                        elif data:
                            pool.submit(lambda raw=data: emit_import(*_clip_import_bitmap_data(raw)))
                    else:
                        pool.submit(lambda k=kind, v=value: emit_import(_clip_import_url_result(k, v), ""))
            except Exception as exc:
                log(f"剪贴板监听异常：{exc!r}")
            finally:
                set_proc(1, None)
                if proc is not None and proc.poll() is None:
                    _terminate_proc(proc)
            if not stop_event.is_set():
                stop_event.wait(5)

    if watch:
        for name, target in (("xitu-shots", shots_thread), ("xitu-clip", clip_thread)):
            threading.Thread(target=target, name=name, daemon=True).start()

    try:
        for line in sys.stdin:
            if stop_event.is_set():
                break
            raw = line.strip()
            if not raw:
                continue
            try:
                req = json.loads(raw)
            except ValueError:
                continue
            if not isinstance(req, dict):
                continue
            req_id, cmd, args = req.get("id"), str(req.get("cmd") or ""), req.get("args") or {}
            if cmd in _WORKER_ASYNC_CMDS:
                pool.submit(handle_request, req_id, cmd, args)
            else:
                handle_request(req_id, cmd, args)
    except BrokenPipeError:
        pass
    finally:
        stop_event.set()
        with child_lock:
            for p in child_procs:
                if p is not None and p.poll() is None:
                    _terminate_proc(p)
        pool.shutdown(wait=False)
    return 0


def _cli_omarchy_palette():
    palette = omarchy_palette.read_palette(HOME)
    if palette is None:
        return 1
    emit_theme(palette)
    return 0


def main(argv):
    if not argv:
        print(__doc__, file=sys.stderr)
        return 2
    cmd, a = argv[0], argv[1:]
    dispatch = {
        "worker": lambda: cmd_worker(watch="--watch" in a),
        "import": lambda: cmd_import(a[0], a[1] if len(a) > 1 else "文件", ready="--ready" in a[1:]),
        "auto-import": lambda: cmd_auto_import(a[0], created="--created" in a[1:], ready="--ready" in a[1:]),
        "import-b64": lambda: cmd_import_b64(a[0] if a else "拖入"),
        "fetch": lambda: cmd_fetch(a[0]),
        "clip": cmd_clip,
        "copy": lambda: cmd_copy(a[0]),
        "missing": lambda: cmd_missing(a),
        "missing-daemon": cmd_missing_daemon,
        "load-state": cmd_load_state,
        "save-state": lambda: cmd_save_state(a),
        "run": lambda: cmd_run(a),
        "screenshot-dir": lambda: (print("\n".join(str(d) for d, _ in screenshot_dirs())) if screenshot_dirs() else None) or 0,
        "watch-shots": cmd_watch_shots,
        "check-deps": lambda: cmd_check_deps(notify="--notify" in a),
        "library-root": lambda: print(library_root()) or 0,
        "scan": cmd_scan,
        "favorite": lambda: cmd_favorite(a[0], a[1] if len(a) > 1 else ""),
        "favorite-batch": cmd_favorite_batch,
        "trash": lambda: cmd_trash(a[0]),
        "trash-batch": cmd_trash_batch,
        "sweep": lambda: cmd_sweep(a),
        "reveal": lambda: cmd_reveal(a[0]),
        "omarchy-palette": _cli_omarchy_palette,
        "watch-omarchy": lambda: (_set_pdeathsig(), omarchy_palette.watch(HOME, emit_theme))[1],
        "theme-init": cmd_theme_init,
        "theme-current": cmd_theme_current,
        "theme-list": lambda: cmd_theme_list(as_json="--json" in a, previews="--previews" in a),
        "theme-set": lambda: cmd_theme_set(a[0] if a else ""),
        "theme-next": cmd_theme_next,
        "save-as": lambda: cmd_save_as(a[0], a[1] if len(a) > 1 else None),
        "capture": cmd_capture,
        "capture-prepare": lambda: cmd_capture_prepare(*a),
        "capture-crop": lambda: cmd_capture_crop(*a),
        "edit": lambda: cmd_edit(a[0]),
        "settings-get": cmd_settings_get,
        "settings-set": lambda: cmd_settings_set(a[0], a[1]),
        "library-move": lambda: cmd_library_move(a[0], a[1] if len(a) > 1 else ""),
        "pick-folder": lambda: cmd_pick_folder(a[0] if a else str(HOME)),
    }
    fn = dispatch.get(cmd)
    if fn is None:
        print(f"不认识的命令 {cmd}", file=sys.stderr)
        return 2
    try:
        return fn()
    except Exception as e:  # 记日志，别让 QML 那边卡住
        log(f"{cmd} 失败：{e!r}")
        print(f"{cmd} 失败：{e}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
