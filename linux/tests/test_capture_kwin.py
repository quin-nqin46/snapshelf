import io
import json
import sys
from pathlib import Path
from threading import Event
from types import SimpleNamespace

import pytest
from PIL import Image


@pytest.fixture
def runtime(tmp_path, monkeypatch):
    runtime = tmp_path / "runtime"
    runtime.mkdir()
    monkeypatch.setenv("XDG_RUNTIME_DIR", str(runtime))
    monkeypatch.setattr("shutil.which", lambda name: "/usr/bin/" + name)
    return runtime


def kwin_window(**fields):
    return dict({
        "app": "foot", "output": "DP-2", "normal": True, "minimized": False,
        "desktops": [], "activities": [], "x": -140.5, "y": 40.25, "w": 35.25, "h": 60.5,
    }, **fields)


def test_prepare_filters_clips_and_reverses_window_stack(helper, runtime, monkeypatch, capsys):
    started = Event()
    queried = Event()

    def run(command, **kwargs):
        assert command[:-1] == ["spectacle", "-b", "-n", "-m", "--new-instance", "-o"]
        path = Path(command[-1])
        assert path.parent.parent == runtime
        started.set()
        assert queried.wait(2)
        Image.new("RGB", (200, 125)).save(path)
        return SimpleNamespace(returncode=0)

    def query(_directory):
        assert started.wait(2)
        queried.set()
        return {
            "screen": "DP-2", "desktop": "d1", "activity": "a1",
            "windows": [
                kwin_window(x=-170.5, y=20.5, w=90, h=50.5),
                kwin_window(app="Quickshell"),
                kwin_window(app="org.quickshell"),
                kwin_window(output="eDP-1"),
                kwin_window(normal=False),
                kwin_window(minimized=True),
                kwin_window(desktops=["d2"]),
                kwin_window(activities=["a2"]),
                kwin_window(x=1),
                kwin_window(x=-30, y=105.5, w=60, h=40, desktops=["d1"], activities=["a1"]),
            ],
        }

    def release():
        shot = json.loads(capsys.readouterr().out)
        assert Path(shot.pop("path")).is_file()
        assert shot == {
            "screen": "DP-2", "x": -160, "y": 30, "w": 160, "h": 100, "scale": 1.25, "scaleY": 1.25,
            "windows": [
                {"x": 130, "y": 75.5, "w": 30, "h": 24.5},
                {"x": 0, "y": 0, "w": 79.5, "h": 41},
            ],
            "cursor": None,   # 替身快照不带光标
        }
        return "done\n"

    monkeypatch.setattr(helper.subprocess, "run", run)
    monkeypatch.setattr(helper, "query_kwin_capture", query)
    monkeypatch.setattr(sys, "stdin", SimpleNamespace(readline=release))
    assert helper.main(["capture-prepare", "DP-2", "-160", "30", "160", "100", "1.25"]) == 0
    assert list(runtime.iterdir()) == []


@pytest.mark.parametrize("failure", [ImportError("没有 dbus-python"), TimeoutError("脚本超时")])
def test_prepare_without_window_list_keeps_frozen_screen(helper, runtime, monkeypatch, capsys, failure):
    def query(_directory):
        raise failure

    def freeze(path):
        Image.new("RGB", (200, 124)).save(path)
        return (200, 124)

    monkeypatch.setattr(helper, "query_kwin_capture", query)
    monkeypatch.setattr(helper, "freeze_spectacle", freeze)
    monkeypatch.setattr(sys, "stdin", io.StringIO(""))  # 壳退出时关闭管道
    assert helper.main(["capture-prepare", "DP-2", "0", "0", "160", "100", "1.25"]) == 0
    shot = json.loads(capsys.readouterr().out)
    assert shot["windows"] == []
    assert (shot["scale"], shot["scaleY"]) == (1.25, 1.24)
    assert not Path(shot["path"]).exists()
    assert list(runtime.iterdir()) == []


def test_prepare_ignores_rounded_qt_pixel_ratio(helper, runtime, monkeypatch, capsys):
    """Wayland 分数缩放 1.1 时 Qt 报 devicePixelRatio=2；按冻结图实际像素算缩放，不能判成屏幕不一致。"""
    def freeze(path):
        Image.new("RGB", (2560, 1440)).save(path)
        return (2560, 1440)

    monkeypatch.setattr(helper, "query_kwin_capture", lambda _: {"screen": "DP-8", "windows": []})
    monkeypatch.setattr(helper, "freeze_spectacle", freeze)
    monkeypatch.setattr(sys, "stdin", io.StringIO(""))
    assert helper.main(["capture-prepare", "DP-8", "0", "0", "2327", "1309", "2"]) == 0
    shot = json.loads(capsys.readouterr().out)
    assert round(shot["scale"], 3) == 1.100 and round(shot["scaleY"], 3) == 1.100


@pytest.mark.parametrize("cursor, expected", [
    ({"x": 1700.5, "y": 300}, {"x": 194.5, "y": 300.0}),   # 右边那块屏，减去屏幕偏移
    ({"x": 1200, "y": 300}, None),                          # 在左边的笔记本屏上
    (None, None),                                           # 脚本取不到光标
])
def test_prepare_reports_cursor_inside_target_screen(helper, runtime, monkeypatch, capsys, cursor, expected):
    """浮层映射前就按光标所在窗口高亮，避免先整屏压暗再亮起的一闪。"""
    def freeze(path):
        Image.new("RGB", (2560, 1440)).save(path)
        return (2560, 1440)

    monkeypatch.setattr(helper, "query_kwin_capture",
                        lambda _: {"screen": "DP-8", "windows": [], "cursor": cursor})
    monkeypatch.setattr(helper, "freeze_spectacle", freeze)
    monkeypatch.setattr(sys, "stdin", io.StringIO(""))
    assert helper.main(["capture-prepare", "DP-8", "1506", "0", "2327", "1309", "2"]) == 0
    assert json.loads(capsys.readouterr().out)["cursor"] == expected


def test_prepare_rejects_frozen_image_from_other_screen(helper, runtime, monkeypatch, capsys):
    def freeze(path):
        Image.new("RGB", (1506, 942)).save(path)   # 冻成了另一块 16:10 的屏
        return (1506, 942)

    monkeypatch.setattr(helper, "query_kwin_capture", lambda _: {"screen": "DP-8", "windows": []})
    monkeypatch.setattr(helper, "freeze_spectacle", freeze)
    monkeypatch.setattr(sys, "stdin", io.StringIO(""))
    assert helper.main(["capture-prepare", "DP-8", "0", "0", "2327", "1309", "2"]) != 0
    assert capsys.readouterr().out == ""
    assert list(runtime.iterdir()) == []


def test_prepare_failed_spectacle_has_no_result_and_cleans_up(helper, runtime, monkeypatch, capsys):
    def run(command, **kwargs):
        Path(command[-1]).write_bytes(b"partial")
        return SimpleNamespace(returncode=1)

    monkeypatch.setattr(helper.subprocess, "run", run)
    monkeypatch.setattr(helper, "query_kwin_capture", lambda _: {"screen": "DP-2", "windows": []})
    assert helper.main(["capture-prepare", "DP-2", "0", "0", "160", "100", "1.25"]) == 1
    out = capsys.readouterr()
    assert out.out == "" and "Spectacle" in out.err
    assert list(runtime.iterdir()) == []


@pytest.mark.parametrize("copy", [True, False])
def test_crop_scales_clips_and_imports(helper, library, tmp_path, monkeypatch, capsys, copy):
    source = tmp_path / "frozen.png"
    with Image.new("RGB", (10, 8)) as image:
        image.putdata([(x, y, 0) for y in range(image.height) for x in range(image.width)])
        image.save(source)
    helper.SETTINGS_FILE.write_text(json.dumps({"LibraryPath": str(library), "CopyToClipboard": copy}))
    copied = []
    monkeypatch.setattr(helper, "cmd_copy", copied.append)

    args = ["capture-crop", str(source), "4.2", "-1", "6", "4.1", "1.25", "1.2", "-160", "30"]
    assert helper.main(args) == 0
    shot = json.loads(capsys.readouterr().out)
    assert {k: shot[k] for k in ("x", "y", "w", "h")} == pytest.approx(
        {"x": -155.8, "y": 30, "w": 3.8, "h": 3.1})
    path = Path(shot["path"])
    assert path.name.startswith("截图_")
    with Image.open(path) as image:
        assert image.size == (5, 4)
        assert image.getpixel((0, 0)) == (5, 0, 0)
        assert image.getpixel((4, 3)) == (9, 3, 0)
    assert helper.main(args) == 0
    assert json.loads(capsys.readouterr().out)["path"] == str(path)
    assert copied == ([str(path)] * 2 if copy else [])
