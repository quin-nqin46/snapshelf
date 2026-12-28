"""PR 1 回归测试：state.json 原子写入、Omasnap CREATE 收图、首建目录监听计划、manifest 与 install.sh 升级/回滚。"""

import concurrent.futures
import json
import os
import stat
import subprocess
import time
from pathlib import Path

from conftest import make_image

REPO = Path(__file__).resolve().parents[2]


def test_save_state_concurrent_atomic(helper):
    """多线程并发写 state.json 不应因固定临时文件冲突或留下损坏 JSON。"""
    def write_one(i):
        paths = [f"/tmp/fake_{i}_{j}.png" for j in range(3)]
        assert helper.cmd_save_state(paths) == 0

    with concurrent.futures.ThreadPoolExecutor(max_workers=8) as ex:
        futs = [ex.submit(write_one, i) for i in range(24)]
        for f in futs:
            f.result()

    data = json.loads(helper.STATE_FILE.read_text(encoding="utf-8"))
    assert isinstance(data.get("Paths"), list) and len(data["Paths"]) == 3
    leftovers = list(helper.DATA.glob(".state.*.tmp"))
    assert leftovers == []


def test_auto_import_created_omasnap_and_partial(helper, monkeypatch, tmp_path, capsys):
    shots = tmp_path / "shots"
    shots.mkdir()
    monkeypatch.setenv("XITU_SCREENSHOT_DIR", str(shots))

    # 1. Omasnap：CREATE 时已是完整 PNG（带 IEND）→ 立即导入
    full_png = shots / "omasnap_full.png"
    full_png.write_bytes(make_image("PNG", color=(10, 200, 100)))
    assert helper.cmd_auto_import(str(full_png), created=True) == 0
    out = capsys.readouterr().out.strip()
    assert out and Path(out).is_file()

    # 2. 普通分段写：CREATE 时只有 PNG 头、无 IEND → 忽略不导入，等 CLOSE_WRITE
    partial_png = shots / "partial.png"
    valid_bytes = make_image("PNG", color=(220, 50, 50))
    partial_png.write_bytes(valid_bytes[:-12])
    assert helper.cmd_auto_import(str(partial_png), created=True) == 0
    assert capsys.readouterr().out.strip() == ""

    # 写完后收到 CLOSE_WRITE（created=False）→ 正常导入
    partial_png.write_bytes(valid_bytes)
    assert helper.cmd_auto_import(str(partial_png), created=False) == 0
    out2 = capsys.readouterr().out.strip()
    assert out2 and Path(out2).is_file() and out2 != out


def test_env_screenshot_dir_precedence_and_watch_plan(helper, monkeypatch, tmp_path):
    d1 = tmp_path / "xitu_dir"
    d2 = tmp_path / "omasnap_dir"
    d3 = tmp_path / "omarchy_dir"

    monkeypatch.delenv("XITU_SCREENSHOT_DIR", raising=False)
    monkeypatch.delenv("OMASNAP_SCREENSHOT_DIR", raising=False)
    monkeypatch.setenv("OMARCHY_SCREENSHOT_DIR", str(d3))
    assert helper._env_screenshot_dir() == d3

    monkeypatch.setenv("OMASNAP_SCREENSHOT_DIR", str(d2))
    assert helper._env_screenshot_dir() == d2

    monkeypatch.setenv("XITU_SCREENSHOT_DIR", str(d1))
    assert helper._env_screenshot_dir() == d1

    # d1 尚未创建 → active 为空，missing 包含 d1，parent_watches 盯住 tmp_path
    active, missing, parents = helper._watch_plan()
    assert active == []
    assert missing == [d1]
    assert [p.resolve() for p in parents] == [tmp_path.resolve()]


def test_rescan_new_dir_emits_recent_images(helper, tmp_path, capsys):
    new_dir = tmp_path / "Screenshots"
    new_dir.mkdir()
    started = time.time()
    img = new_dir / "shot.png"
    img.write_bytes(make_image("PNG", color=(1, 2, 3)))
    note = new_dir / "readme.txt"
    note.write_text("hi", encoding="utf-8")

    helper._rescan_new_dir(new_dir, started)
    lines = [l for l in capsys.readouterr().out.splitlines() if l.strip()]
    assert len(lines) == 1
    ev = json.loads(lines[0])
    assert ev["event"] == "RESCAN"
    assert Path(ev["path"]) == img


def test_manifest_complete_and_valid():
    manifest = REPO / "linux" / "manifest.txt"
    entries = []
    for raw in manifest.read_text(encoding="utf-8").splitlines():
        item = raw.split("#", 1)[0].strip()
        if item:
            entries.append(item)
            assert (REPO / item).exists(), f"manifest 缺失路径: {item}"

    # 仓库 linux/ 下所有顶层 .qml / .js 与 xitu_helper.py 都必须在清单内
    expected = {f"linux/{p.name}" for p in (REPO / "linux").glob("*.qml")}
    expected |= {f"linux/{p.name}" for p in (REPO / "linux").glob("*.js")}
    expected.add("linux/xitu_helper.py")
    expected.add("shared/themes")
    assert expected.issubset(set(entries))


def _make_exec(path: Path, body: str):
    path.write_text(body, encoding="utf-8")
    path.chmod(path.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)


def test_install_sh_upgrade_preserve_rollback_and_uninstall(tmp_path):
    home = tmp_path / "home"
    stubs = tmp_path / "stubs"
    home.mkdir()
    stubs.mkdir()

    # 准备最小 hypr/sway 配置，额外塞一条容易被粗暴子串误删的自定义配置
    hypr_dir = home / ".config" / "hypr"
    hypr_dir.mkdir(parents=True)
    hypr_conf = hypr_dir / "hyprland.conf"
    hypr_conf.write_text("# user\nsource = ~/.config/hypr/my-xitu.conf\n", encoding="utf-8")

    # 假 qs 替身（默认支持 ipc themes/appInfo/quit，并可记录 argv0 验证进程名隔离）
    fake_qs = stubs / "qs"
    _make_exec(
        fake_qs,
        "#!/bin/sh\n"
        "if [ -n \"${XITU_FAKE_ARGV0_LOG:-}\" ]; then printf '%s\\n' \"$0\" >> \"$XITU_FAKE_ARGV0_LOG\"; fi\n"
        "if [ \"$1\" = ipc ]; then\n"
        "  if [ \"${XITU_FAKE_FAIL:-0}\" = 1 ]; then exit 1; fi\n"
        "  exit 0\n"
        "fi\n"
        "exit 0\n",
    )

    env = os.environ.copy()
    env["HOME"] = str(home)
    env["PATH"] = f"{stubs}:{env.get('PATH', '')}"
    env["XITU_QS"] = str(fake_qs)
    env["XITU_PYTHON"] = str(Path(os.sys.executable))
    env.pop("XDG_CONFIG_HOME", None)
    env.pop("XDG_DATA_HOME", None)
    env.pop("WAYLAND_DISPLAY", None)

    # 1. 首次安装（--no-start）
    r = subprocess.run(["sh", str(REPO / "linux" / "install.sh"), "--yes", "--no-start"], env=env, capture_output=True, text=True)
    assert r.returncode == 0, r.stdout + r.stderr
    app = home / ".local" / "share" / "Xitu" / "app"
    assert (app / "linux" / "xitu_helper.py").is_file()
    assert (app / "shared" / "themes" / "polaroid-blue.json").is_file()
    assert (home / ".local" / "bin" / "snapshelf").is_file()
    assert (home / ".local" / "bin" / "xitu").is_symlink()
    qs_link = home / ".local" / "bin" / "snapshelf-qs"
    assert qs_link.is_symlink()
    assert os.readlink(qs_link) == str(fake_qs)
    launcher_text = (home / ".local" / "bin" / "snapshelf").read_text(encoding="utf-8")
    assert str(qs_link) in launcher_text

    # 未覆写 XITU_QS 时，启动器通过 snapshelf-qs 软链拉起进程（避免裸 qs 撞上锁屏恢复检测）
    argv0_log = tmp_path / "argv0.log"
    run_env = env.copy()
    run_env.pop("XITU_QS", None)
    run_env["XITU_FAKE_ARGV0_LOG"] = str(argv0_log)
    r_launch = subprocess.run([str(home / ".local" / "bin" / "snapshelf"), "start"], env=run_env, capture_output=True, text=True)
    assert r_launch.returncode == 0, r_launch.stdout + r_launch.stderr
    assert Path(argv0_log.read_text(encoding="utf-8").strip()).name == "snapshelf-qs"

    # 2. 升级默认保留用户自定义快捷键
    xitu_conf = hypr_dir / "xitu.conf"
    xitu_conf.write_text(xitu_conf.read_text(encoding="utf-8") + "# custom-shortcut\n", encoding="utf-8")
    r2 = subprocess.run(["sh", str(REPO / "linux" / "install.sh"), "--yes", "--no-start"], env=env, capture_output=True, text=True)
    assert r2.returncode == 0, r2.stdout + r2.stderr
    assert "# custom-shortcut" in xitu_conf.read_text(encoding="utf-8")

    # 3. --reconfigure 强制重写
    r3 = subprocess.run(["sh", str(REPO / "linux" / "install.sh"), "--yes", "--no-start", "--reconfigure"], env=env, capture_output=True, text=True)
    assert r3.returncode == 0, r3.stdout + r3.stderr
    assert "# custom-shortcut" not in xitu_conf.read_text(encoding="utf-8")

    # 4. 升级启动校验失败时自动回滚到上一版本
    marker = app / "OLD_VERSION_MARKER"
    marker.write_text("v0.4.0", encoding="utf-8")
    # 模拟 Wayland + 依赖齐全，但新版本启动后 IPC 始终失败
    for cmd_name in ("wl-paste", "wl-copy", "inotifywait", "xdg-open", "gio"):
        _make_exec(stubs / cmd_name, "#!/bin/sh\nexit 0\n")
    fail_env = env.copy()
    fail_env["WAYLAND_DISPLAY"] = "wayland-1"
    fail_env["XDG_CURRENT_DESKTOP"] = "Hyprland"
    fail_env["XITU_FAKE_FAIL"] = "1"
    r4 = subprocess.run(["sh", str(REPO / "linux" / "install.sh"), "--yes"], env=fail_env, capture_output=True, text=True)
    assert r4.returncode != 0
    assert marker.is_file(), "启动校验失败后未回滚旧版本"

    # 5. 卸载精确清理：只删安装器写入的 xitu.conf 行，保留用户 my-xitu.conf
    r5 = subprocess.run(["sh", str(REPO / "linux" / "install.sh"), "--uninstall"], env=env, capture_output=True, text=True)
    assert r5.returncode == 0, r5.stdout + r5.stderr
    assert not app.exists()
    assert not qs_link.exists() and not qs_link.is_symlink()
    remaining = hypr_conf.read_text(encoding="utf-8")
    assert "my-xitu.conf" in remaining
    assert str(xitu_conf) not in remaining
