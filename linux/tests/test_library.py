"""图库管理：scan、收藏、删除、状态文件、剪贴板判断和一些小工具。"""

import json
import os
import subprocess
import sys
import time
from datetime import datetime
from pathlib import Path
from types import SimpleNamespace

import pytest

from conftest import make_image

WHEN = datetime(2026, 3, 4, 5, 6, 7)


def put(helper, color, label="截图", when=WHEN):
    return helper.import_bytes(make_image(color=color), label, when)


# ---- scan ----

def test_scan_lists_owned_files_newest_first(helper, library, capsys):
    old = put(helper, (1, 0, 0), "截图", datetime(2026, 1, 2, 3, 4, 5))
    new = put(helper, (2, 0, 0), "剪贴板", datetime(2026, 2, 3, 4, 5, 6))
    (library / "2026-01" / "notes.png").write_bytes(b"x")       # 名字不对，不认
    (library / "2026-01" / "截图_20269999_999999.png").write_bytes(b"x")  # 非法日期，跳过
    (library / "misc").mkdir()
    (library / "misc" / "截图_20260101_000000.png").write_bytes(b"x")  # 文件夹不对，不认
    assert helper.cmd_scan() == 0
    data = json.loads(capsys.readouterr().out)
    assert [it["path"] for it in data["items"]] == [str(new.resolve()), str(old.resolve())]
    assert data["items"][0]["source"] == "剪贴板"
    assert data["items"][0]["time"] == "2026-02-03T04:05:06"
    assert data["items"][0]["favorite"] is False
    assert all("size" in it for it in data["items"])
    assert data["items"][0]["size"] == new.stat().st_size
    assert data["occupied"] == old.stat().st_size + new.stat().st_size
    assert data["retention"] == "30 天"
    assert data["capture"] == "Ctrl+Shift+A"


def test_uppercase_png_is_not_owned_scanned_or_swept(helper, library, capsys):
    folder = library / "2020-01"
    folder.mkdir(parents=True)
    path = folder / "截图_20200101_000000.PNG"
    path.write_bytes(make_image(color=(1, 2, 3)))
    os.utime(path, (1, 1))

    assert list(helper.owned_files(library)) == []
    assert helper.cmd_scan() == 0
    data = json.loads(capsys.readouterr().out)
    assert data["items"] == []
    assert data["occupied"] == 0
    assert helper.cmd_sweep([]) == 0
    assert path.exists()


def test_scan_resolves_root_once_without_per_file_resolve(helper, library, monkeypatch, capsys):
    for i in range(6):
        put(helper, (i, 10, 20), "截图", datetime(2026, 3, 4, 5, 6, i))
    fav = put(helper, (99, 10, 20), "剪贴板", datetime(2026, 3, 4, 5, 7, 0))
    assert helper.cmd_favorite(str(fav), "1") == 0
    capsys.readouterr()

    orig_resolve = Path.resolve
    calls = []

    def counting_resolve(self, *args, **kwargs):
        calls.append(self)
        return orig_resolve(self, *args, **kwargs)

    monkeypatch.setattr(Path, "resolve", counting_resolve)
    assert helper.cmd_scan() == 0
    data = json.loads(capsys.readouterr().out)
    assert len(data["items"]) == 7
    assert len(calls) == 1
    assert calls[0] == library


def test_scan_empty_library(helper, tmp_path, capsys):
    helper.DATA.mkdir(parents=True)
    helper.SETTINGS_FILE.write_text(json.dumps({"LibraryPath": str(tmp_path / "nope")}), encoding="utf-8")
    assert helper.cmd_scan() == 0
    assert json.loads(capsys.readouterr().out)["items"] == []


@pytest.mark.parametrize("days, label", [(None, "30 天"), (7, "7 天"), (365, "1 年"), (0, "永久"), (14, "14 天"), ("x", "30 天")])
def test_retention_label(helper, days, label):
    settings = {} if days is None else {"RetentionDays": days}
    assert helper.retention_label(settings) == label


@pytest.mark.parametrize("settings, label", [
    ({}, "Ctrl+Shift+A"),
    ({"CaptureModifiers": 0x0006, "CaptureKey": 0x41}, "Ctrl+Shift+A"),
    ({"CaptureModifiers": 0x0009, "CaptureKey": 0x73}, "Alt+Win+F4"),
    ({"CaptureModifiers": 0, "CaptureKey": 0x2C}, "PrtSc"),
    ({"CaptureModifiers": 0, "CaptureKey": 0x41}, "Ctrl+Shift+A"),   # 没修饰键的普通键不算
    ({"CaptureModifiers": 2, "CaptureKey": 0x11}, "Ctrl+Shift+A"),   # 只有修饰键
    ({"CaptureModifiers": "bad", "CaptureKey": 1}, "Ctrl+Shift+A"),
])
def test_capture_label(helper, settings, label):
    assert helper.capture_label(settings) == label


# ---- favorite ----

def test_favorite_round_trip(helper, library, capsys):
    p = put(helper, (3, 0, 0))
    assert helper.cmd_favorite(str(p), "1") == 0
    fav = library / "收藏" / p.name
    assert capsys.readouterr().out.strip() == str(fav.resolve())
    assert fav.exists() and not p.exists()
    assert helper.cmd_favorite(str(fav), "0") == 0
    assert capsys.readouterr().out.strip() == str(p.resolve())
    assert p.exists() and not fav.exists()


def test_favorite_already_favorite_is_noop(helper, library, capsys):
    p = put(helper, (3, 1, 0))
    helper.cmd_favorite(str(p), "1")
    capsys.readouterr()
    fav = library / "收藏" / p.name
    assert helper.cmd_favorite(str(fav), "1") == 0
    assert capsys.readouterr().out.strip() == str(fav.resolve())


def test_favorite_name_clash_gets_suffix(helper, library, capsys):
    p = put(helper, (4, 0, 0))
    (library / "收藏").mkdir()
    (library / "收藏" / p.name).write_bytes(b"other")
    assert helper.cmd_favorite(str(p), "1") == 0
    out = capsys.readouterr().out.strip()
    assert out.endswith("_2.png")


def test_favorite_rejects_foreign_file(helper, library, tmp_path, capsys):
    foreign = tmp_path / "截图_20260304_050607.png"
    foreign.write_bytes(make_image())
    assert helper.cmd_favorite(str(foreign), "1") == 1
    assert foreign.exists()


def test_favorite_rejects_bad_flag(helper, library):
    assert helper.cmd_favorite("whatever", "yes") == 1


# ---- trash / reveal ----

def test_trash_refuses_foreign_file(helper, library, tmp_path, monkeypatch):
    foreign = tmp_path / "x.png"
    foreign.write_bytes(b"x")
    called = []
    monkeypatch.setattr(subprocess, "run", lambda *a, **k: called.append(a))
    assert helper.cmd_trash(str(foreign)) == 1
    assert called == []
    assert foreign.exists()


def test_trash_calls_gio(helper, library, monkeypatch, capsys):
    p = put(helper, (5, 0, 0))
    seen = []

    def fake_run(cmd, **kw):
        seen.append(cmd)
        return SimpleNamespace(returncode=0, stdout="", stderr="")

    monkeypatch.setattr(subprocess, "run", fake_run)
    assert helper.cmd_trash(str(p)) == 0
    assert seen == [["gio", "trash", str(p.resolve())]]


def test_trash_reports_gio_failure(helper, library, monkeypatch, capsys):
    p = put(helper, (5, 1, 0))
    monkeypatch.setattr(subprocess, "run", lambda *a, **k: SimpleNamespace(returncode=1, stdout="", stderr="boom"))
    assert helper.cmd_trash(str(p)) == 1
    assert "boom" in capsys.readouterr().err


# ---- sweep（过期清理，同 Windows Retention.cs）----

def _old(helper, library, name, folder="2020-01"):
    d = library / folder
    d.mkdir(exist_ok=True)
    p = d / name
    p.write_bytes(b"x")
    return p


def _fake_gio(monkeypatch):
    seen = []

    def fake_run(cmd, **kw):
        seen.append(cmd)
        return SimpleNamespace(returncode=0, stdout="", stderr="")

    monkeypatch.setattr(subprocess, "run", fake_run)
    return seen


def test_sweep_trashes_only_expired_unkept(helper, library, monkeypatch, capsys):
    old = _old(helper, library, "截图_20200101_000000.png")
    kept = _old(helper, library, "截图_20200102_000000.png")
    fav = _old(helper, library, "截图_20200103_000000.png", folder="收藏")
    new = _old(helper, library, datetime.now().strftime("截图_%Y%m%d_%H%M%S.png"),
               folder=datetime.now().strftime("%Y-%m"))
    foreign = _old(helper, library, "notmine.png")
    # 模拟 31 天前入库，文件名仍可使用任何展示日期。
    now = time.time()
    monkeypatch.setattr(helper, "time", SimpleNamespace(time=lambda: now + 31 * 86400))
    os.utime(new, (now + 86400, now + 86400))
    seen = _fake_gio(monkeypatch)
    assert helper.cmd_sweep([str(kept)]) == 0
    assert capsys.readouterr().out.strip() == "1"
    assert seen == [["gio", "trash", str(old)]]
    for p in (kept, fav, new, foreign):
        assert p.exists()


def test_sweep_forever_does_nothing(helper, library, monkeypatch, capsys):
    helper.SETTINGS_FILE.write_text(json.dumps({"LibraryPath": str(library), "RetentionDays": 0}))
    _old(helper, library, "截图_20200101_000000.png")
    seen = _fake_gio(monkeypatch)
    assert helper.cmd_sweep([]) == 0
    assert capsys.readouterr().out.strip() == "0"
    assert seen == []


def test_reveal_refuses_foreign_file(helper, library, tmp_path):
    assert helper.cmd_reveal(str(tmp_path / "x.png")) == 1


# ---- state / missing ----

def test_save_and_load_state(helper, tmp_path, capsys):
    a = tmp_path / "a.png"
    a.write_bytes(b"x")
    gone = tmp_path / "gone.png"
    assert helper.cmd_save_state([str(a), str(gone)]) == 0
    assert json.loads(helper.STATE_FILE.read_text(encoding="utf-8")) == {"Paths": [str(a), str(gone)]}
    assert helper.cmd_load_state() == 0
    assert capsys.readouterr().out.splitlines() == [str(a)]


def test_load_state_missing_or_broken(helper, capsys):
    assert helper.cmd_load_state() == 0
    helper.DATA.mkdir(parents=True)
    helper.STATE_FILE.write_text("{oops", encoding="utf-8")
    assert helper.cmd_load_state() == 0
    assert capsys.readouterr().out == ""


def test_missing(helper, tmp_path, capsys):
    a = tmp_path / "a"
    a.write_text("x")
    helper.cmd_missing([str(a), str(tmp_path / "b")])
    assert capsys.readouterr().out.splitlines() == [str(tmp_path / "b")]


# ---- 目录 ----

def test_library_root_defaults_to_pictures(helper):
    assert helper.library_root() == helper.pictures_dir() / "系图"


def test_library_root_from_settings(helper, library):
    assert helper.library_root() == library


def test_screenshot_dir_env(helper, monkeypatch, tmp_path):
    shots = tmp_path / "shots"
    monkeypatch.setenv("XITU_SCREENSHOT_DIR", str(shots))
    assert helper.screenshot_dirs() == []            # 不存在就不盯，也不替用户建
    assert not shots.exists()
    shots.mkdir()
    assert helper.screenshot_dirs() == [(shots, False)]
    assert helper.screenshot_dir() == shots


def test_screenshot_dir_xdg(helper, monkeypatch, tmp_path):
    xdg = tmp_path / "xdg-shots"
    xdg.mkdir()
    monkeypatch.setenv("XDG_SCREENSHOTS_DIR", str(xdg))
    monkeypatch.setattr(helper, "_xdg_screenshots_dir", lambda: xdg)
    assert helper.screenshot_dirs() == [(xdg, False)]


def test_screenshot_dirs_default(helper):
    pics = helper.pictures_dir()
    # 什么都没有时只盯「图片」根目录（grim / grimblast / hyprshot 默认存这里），不建 Screenshots
    assert helper.screenshot_dirs() == [(pics, True)]
    assert not (pics / "Screenshots").exists()
    (pics / "屏幕截图").mkdir()
    (pics / "Screenshots").mkdir()
    assert helper.screenshot_dirs() == [(pics / "Screenshots", False), (pics / "屏幕截图", False), (pics, True)]
    assert helper.screenshot_dir() == pics / "Screenshots"


@pytest.mark.parametrize("name, ok", [
    ("20261106_07h47m35s_grim.png", True),
    ("2026-11-06-074735_hyprshot.png", True),
    ("2026-11-06T07:47:35+08:00.png", True),
    ("Screenshot from 2026-11-06 07-47-35.png", True),
    ("截图_20261106.png", True),
    ("holiday.png", False),
    ("wallpaper-4k.jpg", False),
])
def test_pictures_root_only_takes_screenshot_names(helper, name, ok):
    pics = helper.pictures_dir()
    assert helper.is_screenshot_file(pics / name) is ok
    (pics / "Screenshots").mkdir()
    assert helper.is_screenshot_file(pics / "Screenshots" / "holiday.png") is True
    assert helper.is_screenshot_file(pics / "elsewhere" / name) is False


def test_auto_import_skips_non_screenshots_in_pictures_root(helper, library, sample_png, capsys):
    pics = helper.pictures_dir()
    (pics / "holiday.png").write_bytes(sample_png)
    assert helper.cmd_auto_import(str(pics / "holiday.png")) == 0
    assert capsys.readouterr().out == ""
    (pics / "20261106_07h47m35s_grim.png").write_bytes(sample_png)
    assert helper.cmd_auto_import(str(pics / "20261106_07h47m35s_grim.png")) == 0
    assert "截图_" in capsys.readouterr().out


def test_libc_prctl_is_linux_only(helper):
    assert (helper._libc() is not None) == sys.platform.startswith("linux")


def test_run_missing_command_does_not_spin(helper, monkeypatch):
    slept = []
    monkeypatch.setattr(helper.time, "sleep", slept.append)
    assert helper.cmd_run(["definitely-not-a-command-xitu"]) == 127
    assert slept == [300]


def test_check_deps(helper, monkeypatch, capsys):
    import shutil
    monkeypatch.setattr(shutil, "which", lambda name: None if name in ("wl-paste", "grim") else "/usr/bin/" + name)
    assert helper.cmd_check_deps() == 1
    out = capsys.readouterr().out.splitlines()
    assert out == [line for line in out if line.split("\t")[0] in ("wl-paste", "grim")]
    assert any(line.startswith("wl-paste\t必需") for line in out)
    assert any(line.startswith("grim\t可选") for line in out)
    monkeypatch.setattr(shutil, "which", lambda name: None if name == "grim" else "/usr/bin/" + name)
    assert helper.cmd_check_deps() == 0        # 只缺可选的不算失败


# ---- 剪贴板 ----

class FakeWlPaste:
    """替 subprocess.run 扮演 wl-paste。"""

    def __init__(self, types, payloads):
        self.types = types
        self.payloads = payloads

    def __call__(self, cmd, **kw):
        if "--list-types" in cmd:
            return SimpleNamespace(stdout="\n".join(self.types) + "\n", returncode=0)
        mime = cmd[cmd.index("--type") + 1]
        return SimpleNamespace(stdout=self.payloads.get(mime, b""), returncode=0)


def test_clip_imports_plain_image(helper, library, monkeypatch, sample_png, capsys):
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(["image/png"], {"image/png": sample_png}))
    assert helper.cmd_clip() == 0
    out = capsys.readouterr().out.strip()
    assert "剪贴板_" in out


@pytest.mark.parametrize("elapsed, suppressed", [(14, True), (15, False)])
def test_clip_matches_recent_pixels_after_reencoding(helper, library, monkeypatch, sample_png, capsys,
                                              elapsed, suppressed):
    clock = [1000.0]
    monkeypatch.setattr(helper.time, "time", lambda: clock[0])
    original = helper.import_bytes(sample_png, "截图", WHEN)
    # 收藏后路径改变，像素和入库时间不变。
    assert helper.cmd_favorite(str(original), "1") == 0
    capsys.readouterr()
    encoded = make_image(mode="RGBA", color=(200, 30, 60, 255))
    assert encoded != sample_png
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(["image/png"], {"image/png": encoded}))
    clock[0] += elapsed
    assert helper.cmd_clip() == 0
    assert (capsys.readouterr().out == "") is suppressed
    assert len(list(helper.owned_files(library))) == (1 if suppressed else 2)


def test_clip_pixel_match_falls_back_to_bytes_without_pillow(helper, library, monkeypatch, sample_png, capsys):
    monkeypatch.setitem(sys.modules, "PIL", None)
    assert helper.pixel_hash(sample_png) == helper.sha256_bytes(sample_png)
    assert helper.import_bytes(sample_png, "文件") is not None
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(["image/png"], {"image/png": sample_png}))
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out == ""
    assert len(list(helper.owned_files(library))) == 1


def test_clip_recent_match_and_hash_cache_stay_direct_after_favorite(
    helper, library, monkeypatch, sample_png, capsys
):
    clock = [1000.0]
    monkeypatch.setattr(helper.time, "time", lambda: clock[0])
    original = helper.import_bytes(sample_png, "截图", WHEN)
    assert helper.cmd_favorite(str(original), "1") == 0
    fav = Path(capsys.readouterr().out.strip())

    # Both recent-imports.json and hashes.json should now point to the favorited path.
    recent_data = json.loads(helper.RECENT_IMPORTS.read_text(encoding="utf-8"))
    ident = helper.file_identity(fav)
    assert recent_data[ident]["path"] == str(library / "收藏" / fav.name)
    assert recent_data[ident]["pixel_hash"] == helper.pixel_hash(sample_png)
    hash_cache = json.loads(helper.HASH_CACHE.read_text(encoding="utf-8"))
    assert str(original) not in hash_cache
    assert str(library / "收藏" / fav.name) in hash_cache

    # Matching re-encoded clipboard pixels and exact hash must not scan owned_files.
    encoded = make_image(mode="RGBA", color=(200, 30, 60, 255))
    assert encoded != sample_png
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(["image/png"], {"image/png": encoded}))
    monkeypatch.setattr(helper, "owned_files", lambda root: (_ for _ in ()).throw(AssertionError("should not scan")))
    clock[0] += 5
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out == ""
    assert helper.find_by_hash(library, helper.sha256_bytes(sample_png)) == library / "收藏" / fav.name


def test_find_recent_pixels_falls_back_for_legacy_and_externally_moved_entries(
    helper, library, sample_png
):
    original = helper.import_bytes(sample_png, "截图", WHEN)
    ident = helper.file_identity(original)
    now = time.time()

    # Legacy dict without path/pixel_hash and legacy bare float timestamp
    for legacy_payload in (
        {ident: {"time": now, "source": "截图"}},
        {ident: now},
    ):
        helper.RECENT_IMPORTS.write_text(json.dumps(legacy_payload), encoding="utf-8")
        recent = helper.recent_imports(now + 1)
        assert helper.find_recent_pixels(library, sample_png, recent) == original

    # File moved externally (outside xitu_helper.py) so stored path is stale
    (library / "收藏").mkdir(exist_ok=True)
    moved = library / "收藏" / original.name
    original.rename(moved)
    stale_payload = {
        ident: {"time": now, "source": "截图", "path": str(original), "pixel_hash": helper.pixel_hash(sample_png)}
    }
    helper.RECENT_IMPORTS.write_text(json.dumps(stale_payload), encoding="utf-8")
    recent = helper.recent_imports(now + 1)
    assert helper.find_recent_pixels(library, sample_png, recent) == moved


def test_clip_ignores_text(helper, library, monkeypatch, capsys):
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(["text/plain"], {}))
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out == ""


def test_clip_skips_office_bitmap(helper, library, monkeypatch, sample_png, capsys):
    html = b"<table><tr><td>1</td></tr></table>"
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(
        ["text/html", "image/png"], {"image/png": sample_png, "text/html": html}))
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out == ""


BROWSER_HTML = b'<meta charset="utf-8"><img src="https://example.com/a.png">&nbsp;'


@pytest.mark.parametrize("types", [["text/html", "image/png"], ["text/html", "text/plain", "image/png"]])
def test_clip_accepts_browser_copy_image_by_default(helper, library, monkeypatch, sample_png, capsys, types):
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(types, {"image/png": sample_png, "text/html": BROWSER_HTML}))
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out.strip() != ""


def _collect(helper, library, mode):
    helper.SETTINGS_FILE.write_text(json.dumps({"LibraryPath": str(library), "Collect": mode}))


def test_clip_screenshots_mode_skips_copied_image(helper, library, monkeypatch, sample_png, capsys):
    _collect(helper, library, "screenshots")
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(
        ["text/html", "image/png"], {"image/png": sample_png, "text/html": BROWSER_HTML}))
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out == ""


def test_clip_screenshots_mode_keeps_plain_image(helper, library, monkeypatch, sample_png, capsys):
    _collect(helper, library, "screenshots")
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(["image/png"], {"image/png": sample_png}))
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out.strip() != ""


def test_clip_own_mode_takes_nothing(helper, library, monkeypatch, sample_png, capsys):
    _collect(helper, library, "own")
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(["image/png"], {"image/png": sample_png}))
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out == ""


def test_auto_import_respects_own_mode(helper, library, tmp_path, sample_png, capsys):
    (helper.pictures_dir() / "Screenshots").mkdir()
    shot = helper.pictures_dir() / "Screenshots" / "shot.png"
    shot.write_bytes(sample_png)
    _collect(helper, library, "own")
    assert helper.cmd_auto_import(str(shot)) == 0
    assert capsys.readouterr().out == ""
    _collect(helper, library, "all")
    assert helper.cmd_auto_import(str(shot)) == 0
    assert "截图_" in capsys.readouterr().out


def test_collect_mode_defaults_to_all(helper):
    assert helper.collect_mode({}) == "all"
    assert helper.collect_mode({"Collect": "bogus"}) == "all"


@pytest.mark.parametrize("extra", ["text/plain;charset=utf-8", "UTF8_STRING", "text/uri-list"])
def test_clip_skips_image_with_text_or_files(helper, library, monkeypatch, sample_png, capsys, extra):
    monkeypatch.setattr(subprocess, "run", FakeWlPaste([extra, "image/png"], {"image/png": sample_png}))
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out == ""


def test_clip_skips_rtf(helper, library, monkeypatch, sample_png, capsys):
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(
        ["text/rtf", "image/png"], {"image/png": sample_png}))
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out == ""


def test_clip_skips_own_copy(helper, library, monkeypatch, sample_png, capsys):
    helper.DATA.mkdir(parents=True, exist_ok=True)
    helper.OWN_CLIP.write_text(json.dumps({"hash": helper.sha256_bytes(sample_png), "time": time.time()}))
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(["image/png"], {"image/png": sample_png}))
    assert helper.cmd_clip() == 0
    assert capsys.readouterr().out == ""


def test_clip_labels_screenshot_in_custom_dir(helper, library, monkeypatch, tmp_path, sample_png, capsys):
    shots = tmp_path / "shots"
    shots.mkdir()
    (shots / "s.png").write_bytes(sample_png)
    monkeypatch.setenv("XITU_SCREENSHOT_DIR", str(shots))
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(["image/png"], {"image/png": sample_png}))
    assert helper.cmd_clip() == 0
    assert "截图_" in capsys.readouterr().out


def test_clip_labels_fresh_screenshot(helper, library, monkeypatch, sample_png, capsys):
    shots = helper.pictures_dir() / "屏幕截图"
    shots.mkdir()
    (shots / "s.png").write_bytes(sample_png)
    monkeypatch.setattr(subprocess, "run", FakeWlPaste(["image/png"], {"image/png": sample_png}))
    assert helper.cmd_clip() == 0
    assert "截图_" in capsys.readouterr().out


# ---- main ----

def test_main_unknown_command(helper, capsys):
    assert helper.main(["nope"]) == 2


def test_main_no_args_prints_usage(helper, capsys):
    assert helper.main([]) == 2
    assert "子命令" in capsys.readouterr().err


def test_main_logs_exceptions(helper, capsys):
    assert helper.main(["import"]) == 1       # 缺参数 -> IndexError，被兜住
    assert "import 失败" in helper.LOG_FILE.read_text(encoding="utf-8")


# ---- 设置窗口 ----

def test_settings_get_defaults(helper, library, capsys):
    put(helper, (9, 0, 0))
    assert helper.cmd_settings_get() == 0
    data = json.loads(capsys.readouterr().out)
    assert data["libraryPath"] == str(library)
    assert data["retentionDays"] == 30
    assert [o["days"] for o in data["retentionOptions"]] == [7, 30, 90, 365, 0]
    assert data["collect"] == "all"
    assert data["ui"] == "drawer"
    assert [o["value"] for o in data["collectOptions"]] == ["all", "screenshots", "own"]
    assert data["theme"] == "polaroid-blue"
    assert any(t["id"] == "red-rope" for t in data["themes"])
    assert data["count"] == 1
    assert data["occupied"] > 0


@pytest.mark.parametrize("key, value, stored", [
    ("RetentionDays", "7", 7), ("RetentionDays", "0", 0), ("Collect", "own", "own"),
    ("ui", "rope", "rope"), ("ui", "drawer", "drawer"),
])
def test_settings_set_keeps_other_fields(helper, library, key, value, stored):
    assert helper.cmd_settings_set(key, value) == 0
    data = json.loads(helper.SETTINGS_FILE.read_text(encoding="utf-8"))
    assert data[key] == stored
    assert data["LibraryPath"] == str(library)


@pytest.mark.parametrize("key, value", [
    ("RetentionDays", "14"), ("RetentionDays", "x"), ("Collect", "nope"), ("Theme", "red-rope"),
    ("ui", "edge"),
])
def test_settings_set_rejects_bad_values(helper, library, key, value):
    before = helper.SETTINGS_FILE.read_text(encoding="utf-8")
    assert helper.cmd_settings_set(key, value) == 1
    assert helper.SETTINGS_FILE.read_text(encoding="utf-8") == before


def test_library_move_moves_owned_files_only(helper, library, tmp_path, capsys):
    a = put(helper, (1, 2, 3))
    fav = helper.import_bytes(make_image(color=(4, 5, 6)), "剪贴板", WHEN)
    assert helper.cmd_favorite(str(fav), "1") == 0
    fav = library / "收藏" / fav.name
    stray = library / "2026-03" / "notes.png"
    stray.write_bytes(b"x")
    capsys.readouterr()
    dest = tmp_path / "elsewhere"
    assert helper.cmd_library_move(str(dest), "1") == 0
    out = json.loads(capsys.readouterr().out)
    assert out["root"] == str(dest.resolve())
    pairs = {old: new for old, new in out["moved"]}
    assert pairs[str(a.resolve())] == str((dest / "2026-03" / a.name).resolve())
    assert pairs[str(fav.resolve())] == str((dest / "收藏" / fav.name).resolve())
    assert stray.exists()  # 别人的文件不碰
    assert not a.exists()
    assert helper.library_root() == dest.resolve()


def test_library_move_without_moving_keeps_files(helper, library, tmp_path, capsys):
    a = put(helper, (1, 2, 3))
    capsys.readouterr()
    dest = tmp_path / "fresh"
    assert helper.cmd_library_move(str(dest), "0") == 0
    assert json.loads(capsys.readouterr().out)["moved"] == []
    assert a.exists()
    assert (dest / "收藏").is_dir()
    assert helper.library_root() == dest.resolve()


def test_library_move_renames_on_clash(helper, library, tmp_path, capsys):
    a = put(helper, (1, 2, 3))
    dest = tmp_path / "other"
    (dest / "2026-03").mkdir(parents=True)
    (dest / "2026-03" / a.name).write_bytes(b"old")
    capsys.readouterr()
    assert helper.cmd_library_move(str(dest), "1") == 0
    new = json.loads(capsys.readouterr().out)["moved"][0][1]
    assert new.endswith("_2.png")
    assert helper.NAME_PATTERN.match(new.rsplit("/", 1)[1])
    assert (dest / "2026-03" / a.name).read_bytes() == b"old"


def test_library_move_refuses_inside_old_library(helper, library):
    before = helper.SETTINGS_FILE.read_text(encoding="utf-8")
    assert helper.cmd_library_move(str(library / "sub"), "1") == 1
    assert not (library / "sub").exists()
    assert helper.SETTINGS_FILE.read_text(encoding="utf-8") == before


def test_library_move_refuses_relative_path(helper, library):
    assert helper.cmd_library_move("relative/dir", "1") == 1


# ---- 编辑 ----

def _which(*have):
    return lambda name: "/usr/bin/" + name if name in have else None


def test_editor_prefers_env(helper):
    name, cmd = helper.editor_command("/p/a.png", {"XITU_EDITOR": "gimp -n"}, _which("satty"))
    assert name == "gimp" and cmd == ["gimp", "-n", "/p/a.png"]


def test_editor_env_placeholder(helper):
    _, cmd = helper.editor_command("/p/a b.png", {"XITU_EDITOR": "pinta --open {}"}, _which())
    assert cmd == ["pinta", "--open", "/p/a b.png"]


@pytest.mark.parametrize("have, name, cmd", [
    (("satty", "swappy"), "satty", ["satty", "--filename", "/p/a.png", "--output-filename", "/p/a.png"]),
    (("swappy",), "swappy", ["swappy", "-f", "/p/a.png", "-o", "/p/a.png"]),
    ((), "xdg-open", ["xdg-open", "/p/a.png"]),
])
def test_editor_fallbacks(helper, have, name, cmd):
    assert helper.editor_command("/p/a.png", {}, _which(*have)) == (name, cmd)


def test_edit_refuses_foreign_file(helper, library, tmp_path):
    other = tmp_path / "x.png"
    other.write_bytes(make_image())
    assert helper.cmd_edit(str(other)) == 1


def test_edit_launches_editor(helper, library, monkeypatch, capsys):
    a = put(helper, (7, 7, 7))
    launched = []
    monkeypatch.setattr(helper.subprocess, "Popen", lambda cmd, **kw: launched.append(cmd))
    monkeypatch.setenv("XITU_EDITOR", "myedit")
    assert helper.cmd_edit(str(a)) == 0
    assert launched == [["myedit", str(a.resolve())]]
    assert capsys.readouterr().out.strip() == "myedit"


# ---- 自带截图 ----

def test_window_boxes_only_visible_workspaces(helper):
    monitors = [{"activeWorkspace": {"id": 1}, "specialWorkspace": {"id": 0}},
                {"activeWorkspace": {"id": 4}, "specialWorkspace": {"id": -98}}]
    clients = [
        {"at": [10, 20], "size": [300, 200], "workspace": {"id": 1}, "title": "终端  窗口"},
        {"at": [0, 0], "size": [100, 100], "workspace": {"id": 2}, "title": "看不见"},
        {"at": [1920, 0], "size": [800, 600], "workspace": {"id": 4}, "class": "firefox"},
        {"at": [5, 5], "size": [50, 50], "workspace": {"id": -98}, "title": "special"},
        {"at": [1, 1], "size": [9, 9], "workspace": {"id": 1}, "hidden": True},
        {"at": [1, 1], "size": [0, 9], "workspace": {"id": 1}},
    ]
    assert helper.window_boxes(clients, monitors) == [
        "10,20 300x200 终端 窗口",
        "1920,0 800x600 firefox",
        "5,5 50x50 special",
    ]


def _fake_run(helper, monkeypatch, slurp_out, slurp_code=0, png=None):
    calls = []

    def run(cmd, **kw):
        calls.append(cmd)
        if cmd[0] == "hyprctl":
            return SimpleNamespace(returncode=0, stdout="[]")
        if cmd[0] == "slurp":
            return SimpleNamespace(returncode=slurp_code, stdout=slurp_out)
        if cmd[0] == "grim":
            return SimpleNamespace(returncode=0, stdout=png, stderr=b"")
        raise AssertionError(cmd)

    monkeypatch.setattr(helper.subprocess, "run", run)
    monkeypatch.setattr("shutil.which", lambda name: "/usr/bin/" + name)
    return calls


def test_capture_imports_and_copies(helper, library, monkeypatch, capsys):
    calls = _fake_run(helper, monkeypatch, "10,20 30x40\n", png=make_image(color=(3, 3, 3)))
    copied = []
    monkeypatch.setattr(helper, "cmd_copy", lambda p: copied.append(p))
    assert helper.cmd_capture() == 0
    out = json.loads(capsys.readouterr().out)
    assert out["path"].startswith(str(library.resolve())) and "/截图_" in out["path"]
    assert (out["x"], out["y"], out["w"], out["h"]) == (10, 20, 30, 40)
    assert ["grim", "-g", "10,20 30x40", "-"] in calls
    assert copied == [out["path"]]


@pytest.mark.parametrize("geom, box", [
    ("10,20 30x40", {"x": 10, "y": 20, "w": 30, "h": 40}),
    ("-1920,0 1920x1080", {"x": -1920, "y": 0, "w": 1920, "h": 1080}),
    ("", None),
    ("nope", None),
])
def test_parse_geometry(helper, geom, box):
    assert helper.parse_geometry(geom) == box


def test_capture_respects_copy_setting(helper, library, monkeypatch, capsys):
    helper.SETTINGS_FILE.write_text(json.dumps({"LibraryPath": str(library), "CopyToClipboard": False}), encoding="utf-8")
    _fake_run(helper, monkeypatch, "0,0 5x5\n", png=make_image(color=(4, 4, 4)))
    copied = []
    monkeypatch.setattr(helper, "cmd_copy", lambda p: copied.append(p))
    assert helper.cmd_capture() == 0
    assert copied == []


def test_capture_cancelled(helper, library, monkeypatch, capsys):
    calls = _fake_run(helper, monkeypatch, "", slurp_code=1)
    assert helper.cmd_capture() == 0
    assert capsys.readouterr().out == ""
    assert not any(c[0] == "grim" for c in calls)


@pytest.mark.parametrize("env, expected", [
    ({"XDG_CURRENT_DESKTOP": "wayland:kDe"}, True),
    ({"KDE_FULL_SESSION": "true"}, True),
    ({"XDG_CURRENT_DESKTOP": "mockKDE"}, False),
    ({"XDG_CURRENT_DESKTOP": "KDE", "SWAYSOCK": "/sway"}, False),
    ({"KDE_FULL_SESSION": "true", "HYPRLAND_INSTANCE_SIGNATURE": "hypr"}, False),
])
def test_kde_session_and_editor(helper, env, expected):
    assert helper.is_kde_session(env) is expected
    name, command = helper.editor_command("/p/a.png", env, _which("spectacle", "satty"))
    assert name == ("spectacle" if expected else "satty")
    if expected:
        assert command == ["spectacle", "-E", "/p/a.png"]
        assert helper.editor_command("/p/a.png", dict(env, XITU_EDITOR="custom"), _which("spectacle"))[0] == "custom"


@pytest.mark.parametrize("kde, save, copy", [
    (True, True, True), (True, False, True), (False, True, False),
])
def test_capture_spectacle(helper, library, monkeypatch, tmp_path, sample_png, capsys, kde, save, copy):
    if kde:
        monkeypatch.setenv("XDG_CURRENT_DESKTOP", "plasma:KDE")
    monkeypatch.setenv("XDG_RUNTIME_DIR", str(tmp_path))
    monkeypatch.setattr("shutil.which", _which(*(["spectacle", "grim", "slurp"] if kde else ["spectacle"])))
    helper.SETTINGS_FILE.write_text(json.dumps({"LibraryPath": str(library), "CopyToClipboard": copy}))
    copied = []
    monkeypatch.setattr(helper, "cmd_copy", copied.append)

    def run(cmd, **kwargs):
        assert cmd[:-1] == ["spectacle", "-b", "-n", "-r", "-k", "-o"]
        out = Path(cmd[-1])
        assert out.parent.parent == tmp_path
        assert out.name.endswith(".png")
        if save:
            out.write_bytes(sample_png)
        return SimpleNamespace(returncode=0 if save else 1)

    monkeypatch.setattr(helper.subprocess, "run", run)
    assert helper.cmd_capture() == 0
    assert list(tmp_path.glob("xitu-capture-*")) == []
    out, err = capsys.readouterr()
    assert err == ""
    if save:
        result = json.loads(out)
        assert set(result) == {"path", "imageWidth", "imageHeight"}
        assert (result["imageWidth"], result["imageHeight"]) == (8, 6)
        assert Path(result["path"]).read_bytes() == sample_png
        assert copied == ([result["path"]] if copy else [])
    else:
        assert out == "" and copied == [] and not list(helper.owned_files(library))


@pytest.mark.parametrize("clients, want", [
    ([], ""),   # 空工作区、Sway 等没有 hyprctl：不能给 slurp 一个空行，否则它报 invalid box format 退出
    ([{"at": [1, 2], "size": [3, 4], "workspace": {"id": 1}, "title": "t"}], "1,2 3x4 t\n"),
])
def test_capture_slurp_stdin(helper, library, monkeypatch, clients, want):
    fed = []

    def run(cmd, **kw):
        if cmd[0] == "hyprctl":
            data = clients if cmd[-1] == "clients" else [{"activeWorkspace": {"id": 1}}]
            return SimpleNamespace(returncode=0, stdout=json.dumps(data))
        if cmd[0] == "slurp":
            fed.append(kw.get("input"))
            return SimpleNamespace(returncode=1, stdout="")
        raise AssertionError(cmd)

    monkeypatch.setattr(helper.subprocess, "run", run)
    monkeypatch.setattr("shutil.which", lambda name: "/usr/bin/" + name)
    monkeypatch.setenv("HYPRLAND_INSTANCE_SIGNATURE", "x")
    monkeypatch.delenv("SWAYSOCK", raising=False)
    assert helper.cmd_capture() == 0
    assert fed == [want]


SWAY_TREE = {
    "type": "root", "nodes": [
        {"type": "output", "name": "__i3", "nodes": [
            {"type": "workspace", "nodes": [
                {"type": "con", "name": "暂存", "visible": False, "rect": {"x": 0, "y": 0, "width": 9, "height": 9}, "nodes": []},
            ]},
        ]},
        {"type": "output", "name": "HEADLESS-1", "nodes": [
            {"type": "workspace", "name": "1", "nodes": [
                {"type": "con", "layout": "splith", "nodes": [
                    {"type": "con", "name": "foot  终端", "visible": True, "rect": {"x": 0, "y": 0, "width": 640, "height": 720}, "nodes": []},
                    {"type": "con", "name": None, "app_id": "imv", "visible": True, "rect": {"x": 640, "y": 0, "width": 640, "height": 720}, "nodes": []},
                ]},
            ], "floating_nodes": [
                {"type": "floating_con", "name": "浮动", "visible": True, "rect": {"x": 100, "y": 100, "width": 200, "height": 100}, "nodes": []},
            ]},
            {"type": "workspace", "name": "2", "nodes": [
                {"type": "con", "name": "别的工作区", "visible": False, "rect": {"x": 0, "y": 0, "width": 1280, "height": 720}, "nodes": []},
            ]},
        ]},
    ],
}


def test_sway_window_boxes(helper):
    assert helper.sway_window_boxes(SWAY_TREE) == [
        "0,0 640x720 foot 终端",
        "640,0 640x720 imv",
        "100,100 200x100 浮动",
    ]
    assert helper.sway_window_boxes({}) == []
    assert helper.sway_window_boxes([]) == []


@pytest.mark.parametrize("env, want", [
    ({"HYPRLAND_INSTANCE_SIGNATURE": "x"}, "hyprctl"),
    ({"SWAYSOCK": "/run/sway.sock"}, "swaymsg"),
    ({}, None),   # niri、KDE 等：没有预设框，slurp 只拖框或选整块屏
])
def test_capture_boxes_by_desktop(helper, monkeypatch, env, want):
    for k in ("HYPRLAND_INSTANCE_SIGNATURE", "SWAYSOCK"):
        monkeypatch.delenv(k, raising=False)
    for k, v in env.items():
        monkeypatch.setenv(k, v)
    used = []

    def run(cmd, **kw):
        used.append(cmd[0])
        if cmd[0] == "hyprctl":
            data = [{"at": [1, 2], "size": [3, 4], "workspace": {"id": 1}, "title": "h"}] if cmd[-1] == "clients" \
                else [{"activeWorkspace": {"id": 1}}]
            return SimpleNamespace(returncode=0, stdout=json.dumps(data))
        if cmd[0] == "swaymsg":
            return SimpleNamespace(returncode=0, stdout=json.dumps(SWAY_TREE))
        raise AssertionError(cmd)

    monkeypatch.setattr(helper.subprocess, "run", run)
    boxes = helper.capture_boxes(which=lambda name: "/usr/bin/" + name)
    if want is None:
        assert boxes == [] and used == []
    else:
        assert set(used) == {want} and boxes


def test_capture_without_tools(helper, library, monkeypatch):
    monkeypatch.setattr("shutil.which", _which("grim"))
    assert helper.cmd_capture() == 3


def test_capture_kde_requires_spectacle(helper, monkeypatch, capsys):
    monkeypatch.setenv("KDE_FULL_SESSION", "true")
    monkeypatch.setattr("shutil.which", _which("grim", "slurp"))
    assert helper.cmd_capture() == 3
    assert "Spectacle".lower() in capsys.readouterr().err.lower()


# ---- 另存为 ----

def test_save_as_copies_and_adds_extension(helper, library, tmp_path, capsys):
    a = put(helper, (8, 8, 8))
    dest = tmp_path / "out" / "给同事"
    assert helper.cmd_save_as(str(a), str(dest)) == 0
    saved = tmp_path / "out" / "给同事.png"
    assert capsys.readouterr().out.strip() == str(saved)
    assert saved.read_bytes() == a.read_bytes()
    assert a.exists()  # 原图不动


def test_save_as_refuses_foreign_file(helper, library, tmp_path):
    other = tmp_path / "x.png"
    other.write_bytes(make_image())
    assert helper.cmd_save_as(str(other), str(tmp_path / "y.png")) == 1


def test_save_as_onto_itself_is_noop(helper, library, capsys):
    a = put(helper, (9, 9, 9))
    before = a.read_bytes()
    assert helper.cmd_save_as(str(a), str(a)) == 0
    assert a.read_bytes() == before


def test_save_as_dialog_cancelled(helper, library, monkeypatch, capsys):
    a = put(helper, (10, 10, 10))
    monkeypatch.setattr("shutil.which", lambda name: "/usr/bin/zenity" if name == "zenity" else None)
    monkeypatch.setattr(helper.subprocess, "run", lambda cmd, **kw: SimpleNamespace(returncode=1, stdout=""))
    assert helper.cmd_save_as(str(a)) == 0
    assert capsys.readouterr().out == ""


def test_save_as_without_dialog_tool(helper, library, monkeypatch):
    a = put(helper, (11, 11, 11))
    monkeypatch.setattr("shutil.which", lambda name: None)
    assert helper.cmd_save_as(str(a)) == 3


def test_save_dialog_prefers_zenity(helper):
    cmd = helper.save_dialog_command("/p/a.png", lambda n: "/usr/bin/" + n)
    assert cmd[0] == "zenity" and "--save" in cmd and "--filename=/p/a.png" in cmd
    cmd = helper.save_dialog_command("/p/a.png", lambda n: "/usr/bin/kdialog" if n == "kdialog" else None)
    assert cmd[:3] == ["kdialog", "--getsavefilename", "/p/a.png"]


# ---- 批量收藏 / 批量删除 / 批量过期清理 ----

def test_favorite_batch_round_trip_acquires_lock_once(helper, library, monkeypatch, capsys):
    files = [put(helper, (20 + i, 1, 2), when=datetime(2026, 3, 4, 5, 6, i)) for i in range(5)]
    lock_calls = []
    real_lock = helper._with_import_lock

    def counting_lock(fn):
        lock_calls.append(1)
        return real_lock(fn)

    monkeypatch.setattr(helper, "_with_import_lock", counting_lock)
    payload = json.dumps([{"path": str(p), "want": True} for p in files])
    assert helper.cmd_favorite_batch(payload) == 0
    assert len(lock_calls) == 1
    results = json.loads(capsys.readouterr().out)
    assert len(results) == 5
    for p, res in zip(files, results):
        expected = (library / "收藏" / p.name).resolve()
        assert res == {"old": str(p), "new": str(expected), "ok": True, "error": ""}
        assert expected.exists() and not p.exists()

    # 取消收藏
    unfav_payload = json.dumps([{"path": res["new"], "want": False} for res in results])
    assert helper.cmd_favorite_batch(unfav_payload) == 0
    assert len(lock_calls) == 2
    back = json.loads(capsys.readouterr().out)
    for p, res in zip(files, back):
        assert res["ok"] is True
        assert res["new"] == str(p.resolve())
        assert p.exists()


def test_favorite_batch_partial_failure_and_clash(helper, library, tmp_path, capsys):
    a = put(helper, (30, 0, 1), when=datetime(2026, 3, 4, 6, 0, 1))
    b = put(helper, (30, 0, 2), when=datetime(2026, 3, 4, 6, 0, 2))
    (library / "收藏").mkdir(exist_ok=True)
    (library / "收藏" / b.name).write_bytes(b"existing")
    foreign = tmp_path / "截图_20260304_060003.png"
    foreign.write_bytes(make_image())
    missing = library / "2026-03" / "截图_20260304_060004.png"

    payload = json.dumps([
        {"path": str(a), "want": True},
        {"path": str(foreign), "want": True},
        {"path": str(missing), "want": True},
        {"path": str(b), "want": True},
    ])
    assert helper.cmd_favorite_batch(payload) == 0
    captured = capsys.readouterr()
    results = json.loads(captured.out)
    assert [r["ok"] for r in results] == [True, False, False, True]
    assert results[0]["new"] == str((library / "收藏" / a.name).resolve())
    assert results[1]["error"] != "" and foreign.exists()
    assert results[2]["error"] != ""
    assert results[3]["new"].endswith("_2.png")
    assert Path(results[3]["new"]).exists()
    assert "批量收藏失败" in helper.LOG_FILE.read_text(encoding="utf-8")


def test_favorite_batch_main_reads_stdin(helper, library, monkeypatch, capsys):
    import io
    p = put(helper, (31, 0, 1))
    monkeypatch.setattr(sys, "stdin", io.StringIO(json.dumps([{"path": str(p), "want": True}])))
    assert helper.main(["favorite-batch"]) == 0
    results = json.loads(capsys.readouterr().out)
    assert len(results) == 1 and results[0]["ok"] is True
    assert Path(results[0]["new"]).parent.name == "收藏"


def test_favorite_batch_invalid_payload(helper, library, capsys):
    assert helper.cmd_favorite_batch("{bad") == 1
    assert helper.cmd_favorite_batch("{}") == 1
    assert helper.cmd_favorite_batch("[]") == 0
    assert json.loads(capsys.readouterr().out) == []


def test_trash_batch_invokes_gio_once(helper, library, monkeypatch, capsys):
    files = [put(helper, (40 + i, 2, 3), when=datetime(2026, 3, 4, 7, 0, i)) for i in range(10)]
    seen = _fake_gio(monkeypatch)
    assert helper.cmd_trash_batch(json.dumps([str(p) for p in files])) == 0
    assert len(seen) == 1
    assert seen[0] == ["gio", "trash", *[str(p.resolve()) for p in files]]
    results = json.loads(capsys.readouterr().out)
    assert results == [{"path": str(p), "ok": True, "error": ""} for p in files]


def test_trash_batch_chunks_at_200(helper, library, monkeypatch, capsys):
    files = []
    month = library / "2026-03"
    month.mkdir(exist_ok=True)
    for i in range(205):
        p = month / f"截图_20260304_{i // 3600:02d}{(i // 60) % 60:02d}{i % 60:02d}.png"
        p.write_bytes(b"x")
        files.append(p)
    seen = _fake_gio(monkeypatch)
    assert helper.cmd_trash_batch(json.dumps([str(p) for p in files])) == 0
    assert len(seen) == 2
    assert len(seen[0]) == 2 + 200
    assert len(seen[1]) == 2 + 5
    results = json.loads(capsys.readouterr().out)
    assert len(results) == 205 and all(r["ok"] for r in results)


def test_trash_batch_partial_failure_rejects_foreign_and_missing(helper, library, tmp_path, monkeypatch, capsys):
    a = put(helper, (41, 0, 1), when=datetime(2026, 3, 4, 8, 0, 1))
    b = put(helper, (41, 0, 2), when=datetime(2026, 3, 4, 8, 0, 2))
    foreign = tmp_path / "outside.png"
    foreign.write_bytes(b"x")
    missing = library / "2026-03" / "截图_20260304_080003.png"
    seen = _fake_gio(monkeypatch)

    payload = json.dumps([str(a), str(foreign), str(missing), str(b)])
    assert helper.cmd_trash_batch(payload) == 0
    assert seen == [["gio", "trash", str(a.resolve()), str(b.resolve())]]
    results = json.loads(capsys.readouterr().out)
    assert [r["ok"] for r in results] == [True, False, False, True]
    assert foreign.exists()
    assert "批量删除拒绝" in helper.LOG_FILE.read_text(encoding="utf-8")


def test_trash_batch_chunk_failure_falls_back_per_file(helper, library, monkeypatch, capsys):
    a = put(helper, (42, 0, 1), when=datetime(2026, 3, 4, 9, 0, 1))
    bad = put(helper, (42, 0, 2), when=datetime(2026, 3, 4, 9, 0, 2))
    c = put(helper, (42, 0, 3), when=datetime(2026, 3, 4, 9, 0, 3))
    seen = []

    def fake_run(cmd, **kw):
        seen.append(cmd)
        if str(bad.resolve()) in cmd:
            return SimpleNamespace(returncode=1, stdout="", stderr="permission denied")
        return SimpleNamespace(returncode=0, stdout="", stderr="")

    monkeypatch.setattr(subprocess, "run", fake_run)
    assert helper.cmd_trash_batch(json.dumps([str(a), str(bad), str(c)])) == 0
    # 1 次整批调用失败 + 3 次逐个回退调用
    assert len(seen) == 4
    assert seen[0] == ["gio", "trash", str(a.resolve()), str(bad.resolve()), str(c.resolve())]
    results = json.loads(capsys.readouterr().out)
    assert [r["ok"] for r in results] == [True, False, True]
    assert "permission denied" in results[1]["error"]
    assert "permission denied" in helper.LOG_FILE.read_text(encoding="utf-8")


def test_trash_batch_main_reads_stdin(helper, library, monkeypatch, capsys):
    import io
    p = put(helper, (43, 0, 1))
    seen = _fake_gio(monkeypatch)
    monkeypatch.setattr(sys, "stdin", io.StringIO(json.dumps([str(p)])))
    assert helper.main(["trash-batch"]) == 0
    assert seen == [["gio", "trash", str(p.resolve())]]
    results = json.loads(capsys.readouterr().out)
    assert results == [{"path": str(p), "ok": True, "error": ""}]


def test_sweep_batches_expired_into_single_gio_call(helper, library, monkeypatch, capsys):
    expired = [
        _old(helper, library, f"截图_20200101_{i // 3600:02d}{(i // 60) % 60:02d}{i % 60:02d}.png")
        for i in range(50)
    ]
    now = time.time()
    monkeypatch.setattr(helper, "time", SimpleNamespace(time=lambda: now + 31 * 86400))
    seen = _fake_gio(monkeypatch)
    assert helper.cmd_sweep([]) == 0
    assert capsys.readouterr().out.strip() == "50"
    assert len(seen) == 1
    assert seen[0][:2] == ["gio", "trash"]
    assert set(seen[0][2:]) == {str(p) for p in expired}


def test_sweep_chunk_failure_falls_back_and_counts_succeeded(helper, library, monkeypatch, capsys):
    a = _old(helper, library, "截图_20200101_000001.png")
    bad = _old(helper, library, "截图_20200101_000002.png")
    c = _old(helper, library, "截图_20200101_000003.png")
    now = time.time()
    monkeypatch.setattr(helper, "time", SimpleNamespace(time=lambda: now + 31 * 86400))
    seen = []

    def fake_run(cmd, **kw):
        seen.append(cmd)
        if str(bad) in cmd:
            return SimpleNamespace(returncode=1, stdout="", stderr="locked")
        return SimpleNamespace(returncode=0, stdout="", stderr="")

    monkeypatch.setattr(subprocess, "run", fake_run)
    assert helper.cmd_sweep([]) == 0
    assert capsys.readouterr().out.strip() == "2"
    assert len(seen) == 4
    assert "locked" in helper.LOG_FILE.read_text(encoding="utf-8")



@pytest.mark.parametrize("replace", [False, True])
def test_trash_batch_retries_only_original_survivors(helper, library, monkeypatch, capsys, replace):
    a, b, c = [put(helper, (80, i, 1), when=WHEN.replace(second=i)) for i in range(3)]
    calls = []

    def run(cmd, **kwargs):
        calls.append(cmd[2:])
        if len(calls) == 1:
            a.unlink()
            c.unlink()
            if replace:
                a.write_bytes(b"replacement")
            return SimpleNamespace(returncode=1, stderr="partial")
        assert cmd[2:] == [str(b.resolve())]
        b.unlink()
        return SimpleNamespace(returncode=0)

    monkeypatch.setattr(subprocess, "run", run)
    assert helper.cmd_trash_batch(json.dumps(list(map(str, (a, b, c))))) == 0
    results = json.loads(capsys.readouterr().out)
    assert len(calls) == 2
    assert [r["ok"] for r in results] == [not replace, True, True]
    if replace:
        assert a.read_bytes() == b"replacement"
        assert "替换" in results[0]["error"]


@pytest.mark.parametrize("fallback", [False, True])
def test_trash_batch_reports_launch_error(helper, library, monkeypatch, capsys, fallback):
    paths = [str(put(helper, (90, i, 1), when=WHEN.replace(second=i))) for i in range(2)]

    def run(cmd, **kwargs):
        if fallback and len(cmd) > 3:
            return SimpleNamespace(returncode=1, stderr="partial")
        raise OSError("gio unavailable")

    monkeypatch.setattr(subprocess, "run", run)
    assert helper.cmd_trash_batch(json.dumps(paths)) == 0
    assert json.loads(capsys.readouterr().out) == [
        {"path": p, "ok": False, "error": "gio unavailable"} for p in paths
    ]


@pytest.mark.parametrize("want", [True, False])
def test_favorite_rejects_symlink_destination(helper, library, tmp_path, monkeypatch, capsys, want):
    src = put(helper, (91, 1, 1))
    target = library / "收藏"
    if not want:
        target.mkdir()
        month = src.parent
        src = src.rename(target / src.name)
        month.rmdir()
        target = month
    outside = tmp_path / "outside"
    outside.mkdir()
    target.symlink_to(outside, target_is_directory=True)
    monkeypatch.setattr(os, "rename", lambda *a, **kw: pytest.fail("unexpected rename"))
    assert helper.cmd_favorite_batch(json.dumps([{"path": str(src), "want": want}])) == 0
    result, = json.loads(capsys.readouterr().out)
    assert not result["ok"] and result["error"]
    assert src.exists() and not list(outside.iterdir())


def test_edited_favorite_does_not_inherit_original_hash(helper, library, sample_png, capsys):
    src = helper.import_bytes(sample_png, "截图", WHEN)
    edited = make_image(color=(4, 5, 6))
    src.write_bytes(edited)
    assert helper.cmd_favorite(str(src), "1") == 0
    moved = Path(capsys.readouterr().out.strip())
    assert "pixel_hash" not in helper.recent_imports(time.time())[helper.file_identity(moved)]
    restored = helper.import_bytes(sample_png, "截图", WHEN)
    assert restored != moved and restored.read_bytes() == sample_png
    assert moved.read_bytes() == edited


@pytest.mark.parametrize("fallback", [False, True])
def test_recent_pixels_recheck_in_place_edit(helper, library, sample_png, fallback):
    path = helper.import_bytes(sample_png, "截图", WHEN)
    recent = helper.recent_imports(time.time())
    identity = helper.file_identity(path)
    assert recent[identity]["sig"] == helper._file_sig(path.stat())
    if fallback:
        recent[identity].pop("path")
    edited = make_image(color=(20, 40, 60))
    path.write_bytes(edited)
    assert helper.file_identity(path) == identity
    assert helper.find_recent_pixels(library, sample_png, recent) is None
    assert helper.find_recent_pixels(library, edited, recent) == path


@pytest.mark.parametrize("fail", [None, "_save_hash_cache", "_save_recent_imports"])
def test_favorite_batch_saves_once_and_tolerates_cache_errors(helper, library, monkeypatch, capsys, fail):
    from unittest.mock import Mock

    paths = [put(helper, (12, i, 10)) for i in range(3)]
    saves = {}
    for name in ("_save_hash_cache", "_save_recent_imports"):
        saves[name] = Mock(wraps=getattr(helper, name))
        if name == fail:
            saves[name].side_effect = OSError("cache unavailable")
        monkeypatch.setattr(helper, name, saves[name])
    assert helper.cmd_favorite_batch(json.dumps([{"path": str(p), "want": True} for p in paths])) == 0
    results = json.loads(capsys.readouterr().out)
    assert len(results) == len(paths)
    for save in saves.values():
        save.assert_called_once()
    for result in results:
        moved = Path(result["new"])
        assert result["ok"] and moved.is_file()
        if fail != "_save_hash_cache":
            assert helper.load_hash_cache()[str(moved)]["sig"] == helper._file_sig(moved.stat())
        if fail != "_save_recent_imports":
            assert helper.recent_imports(time.time())[helper.file_identity(moved)]["path"] == str(moved)
    if fail:
        assert "cache unavailable" in helper.LOG_FILE.read_text(encoding="utf-8")
