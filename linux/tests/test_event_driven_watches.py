"""Regression tests for Linux event-driven file watches (watch-live, watch-files, omarchy, QML)."""

import json
import os
import re
import select
import shutil
import subprocess
import sys
import threading
import time
from pathlib import Path

import pytest

from test_pr3_omarchy_and_dedup import configure_omarchy

REPO = Path(__file__).resolve().parents[2]
HELPER = REPO / "linux" / "xitu_helper.py"


def _read_line_timeout(stream, timeout=3.0):
    fd = stream.fileno()
    ready, _, _ = select.select([fd], [], [], timeout)
    if not ready:
        return None
    line = stream.readline()
    return line.rstrip("\r\n") if line else None


@pytest.mark.skipif(not shutil.which("inotifywait"), reason="inotifywait unavailable")
def test_watch_live_emits_deleted_and_moved_and_ignores_unrelated(tmp_path):
    d1 = tmp_path / "dir1"
    d1.mkdir()
    live_del = d1 / "live_del.png"
    live_move = d1 / "live_move.png"
    live_keep = d1 / "live_keep.png"
    unrelated = d1 / "unrelated.png"
    for p in (live_del, live_move, live_keep, unrelated):
        p.write_bytes(b"png")

    already_gone = d1 / "already_gone.png"

    proc = subprocess.Popen(
        [sys.executable, str(HELPER), "watch-live",
         str(already_gone), str(live_del), str(live_move), str(live_keep)],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )
    try:
        # 1. Startup existence check emits already-missing path immediately.
        assert _read_line_timeout(proc.stdout, timeout=3.0) == str(already_gone)
        time.sleep(0.15)

        # 2. Deleting an unrelated file in the same directory must emit nothing.
        unrelated.unlink()
        assert _read_line_timeout(proc.stdout, timeout=0.35) is None

        # 3. Deleting a tracked live file emits its path within 1 second.
        t0 = time.monotonic()
        live_del.unlink()
        assert _read_line_timeout(proc.stdout, timeout=1.0) == str(live_del)
        assert time.monotonic() - t0 < 1.0

        # 4. Moving a tracked live file out of the directory emits its path within 1 second.
        t0 = time.monotonic()
        live_move.rename(tmp_path / "moved_away.png")
        assert _read_line_timeout(proc.stdout, timeout=1.0) == str(live_move)
        assert time.monotonic() - t0 < 1.0

        # 5. Adding a new live file in a new directory via stdin re-arms and catches its deletion.
        d2 = tmp_path / "dir2"
        d2.mkdir()
        live_d2 = d2 / "fav.png"
        live_d2.write_bytes(b"png")
        proc.stdin.write(json.dumps([str(live_keep), str(live_d2)]) + "\n")
        proc.stdin.flush()
        time.sleep(0.2)

        live_d2.unlink()
        assert _read_line_timeout(proc.stdout, timeout=1.0) == str(live_d2)
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=2)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()


@pytest.mark.skipif(not shutil.which("inotifywait"), reason="inotifywait unavailable")
def test_watch_live_rearms_only_when_parent_dirs_change(helper, tmp_path, monkeypatch):
    d1 = tmp_path / "d1"
    d2 = tmp_path / "d2"
    d1.mkdir()
    d2.mkdir()
    f1 = d1 / "a.png"
    f2 = d1 / "b.png"
    f3 = d2 / "c.png"
    for f in (f1, f2, f3):
        f.write_bytes(b"png")

    popen_calls = []
    real_popen = helper.subprocess.Popen

    def spy_popen(*args, **kwargs):
        p = real_popen(*args, **kwargs)
        popen_calls.append(p)
        return p

    monkeypatch.setattr(helper.subprocess, "Popen", spy_popen)

    r_fd, w_fd = os.pipe()
    real_stdin = sys.stdin
    try:
        sys.stdin = os.fdopen(r_fd, "r")
        thread = threading.Thread(target=helper.cmd_watch_live, args=([str(f1)],), daemon=True)
        thread.start()

        # Wait for initial inotifywait spawn.
        deadline = time.monotonic() + 3.0
        while len(popen_calls) < 1 and time.monotonic() < deadline:
            time.sleep(0.02)
        assert len(popen_calls) == 1
        time.sleep(0.1)

        # Updating with another file in the SAME parent dir must NOT re-arm inotifywait.
        os.write(w_fd, (json.dumps([str(f1), str(f2)]) + "\n").encode("utf-8"))
        time.sleep(0.25)
        assert len(popen_calls) == 1

        # Adding a file in a DIFFERENT parent dir MUST re-arm inotifywait once.
        os.write(w_fd, (json.dumps([str(f1), str(f2), str(f3)]) + "\n").encode("utf-8"))
        deadline = time.monotonic() + 3.0
        while len(popen_calls) < 2 and time.monotonic() < deadline:
            time.sleep(0.02)
        assert len(popen_calls) == 2
    finally:
        os.close(w_fd)
        for p in list(popen_calls):
            if p.poll() is None:
                p.terminate()
        thread.join(timeout=3.0)
        sys.stdin.close()
        sys.stdin = real_stdin


def test_watch_live_fallback_when_inotifywait_missing(helper, tmp_path, monkeypatch, capsys):
    f1 = tmp_path / "shot.png"
    f1.write_bytes(b"png")
    sleeps = []

    def fake_sleep(seconds):
        sleeps.append(seconds)
        f1.unlink()

    monkeypatch.setattr(shutil, "which", lambda cmd: None)
    monkeypatch.setattr(helper.time, "sleep", fake_sleep)
    monkeypatch.setattr(sys, "stdin", open(os.devnull, "r"))
    try:
        rc = helper.cmd_watch_live([str(f1)], fallback_interval=60.0)
    finally:
        sys.stdin.close()

    assert rc == 0
    assert sleeps == [60.0]
    assert capsys.readouterr().out.strip() == str(f1)


@pytest.mark.skipif(not shutil.which("inotifywait"), reason="inotifywait unavailable")
def test_watch_files_detects_atomic_replace_and_new_parent_dir(tmp_path):
    scheme = tmp_path / "state" / "caelestia" / "scheme.json"
    (tmp_path / "state").mkdir()

    proc = subprocess.Popen(
        [sys.executable, str(HELPER), "watch-files", str(scheme)],
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )
    try:
        # Wait for python + inotifywait child to arm before creating the missing parent dir.
        deadline = time.monotonic() + 3.0
        while time.monotonic() < deadline:
            r = subprocess.run(["pgrep", "-P", str(proc.pid)], capture_output=True, text=True)
            if r.stdout.strip():
                break
            time.sleep(0.05)
        time.sleep(0.15)
        # Create missing parent dir and write scheme.json atomically.
        scheme.parent.mkdir()
        tmp_file = scheme.with_suffix(".tmp")
        tmp_file.write_text('{"colours":{"surface":"111111","onSurface":"eeeeee"}}', encoding="utf-8")
        tmp_file.replace(scheme)

        assert _read_line_timeout(proc.stdout, timeout=3.0) == str(scheme)
        time.sleep(0.15)

        # Atomic rename replacement on existing directory.
        tmp_file2 = scheme.with_suffix(".tmp2")
        tmp_file2.write_text('{"colours":{"surface":"222222","onSurface":"ffffff"}}', encoding="utf-8")
        tmp_file2.replace(scheme)

        assert _read_line_timeout(proc.stdout, timeout=2.0) == str(scheme)
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=2)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()


@pytest.mark.skipif(not shutil.which("inotifywait"), reason="inotifywait unavailable")
def test_omarchy_watch_zero_idle_wakeups(helper, tmp_path, monkeypatch):
    palette = helper.omarchy_palette
    if palette.tomllib is None:
        pytest.skip("TOML parser unavailable")
    configure_omarchy(tmp_path, "#000000", "#ffffff")

    values = []
    ready = threading.Event()
    snapshot_calls = []
    real_snapshot = palette._snapshot
    procs = []
    real_popen = palette.subprocess.Popen

    def spy_snapshot(paths):
        snapshot_calls.append(time.monotonic())
        return real_snapshot(paths)

    def spy_popen(*args, **kwargs):
        p = real_popen(*args, **kwargs)
        procs.append(p)
        return p

    def emit(val):
        values.append(val)
        ready.set()

    monkeypatch.setattr(palette, "_snapshot", spy_snapshot)
    monkeypatch.setattr(palette.subprocess, "Popen", spy_popen)

    thread = threading.Thread(target=palette.watch, args=(tmp_path, emit), daemon=True)
    thread.start()
    try:
        assert ready.wait(timeout=3.0)
        deadline = time.monotonic() + 3.0
        while not procs and time.monotonic() < deadline:
            time.sleep(0.02)
        time.sleep(0.2)
        before_idle = len(snapshot_calls)
        # Idle for 1.5 seconds (would have been 3+ polling wakeups under the old 500 ms loop).
        time.sleep(1.5)
        after_idle = len(snapshot_calls)
        assert after_idle == before_idle, f"expected 0 idle _snapshot() calls, got {after_idle - before_idle}"
    finally:
        for p in list(procs):
            if p.poll() is None:
                p.terminate()
        thread.join(timeout=3.0)


def test_omarchy_watch_fallback_when_inotifywait_missing(helper, tmp_path, monkeypatch):
    palette = helper.omarchy_palette
    if palette.tomllib is None:
        pytest.skip("TOML parser unavailable")
    configure_omarchy(tmp_path, "#000000", "#ffffff")
    values = []
    sleeps = []

    class StopFallback(Exception):
        pass

    def fake_sleep(seconds):
        sleeps.append(seconds)
        raise StopFallback

    monkeypatch.setattr(palette.shutil, "which", lambda cmd: None)
    monkeypatch.setattr(palette.time, "sleep", fake_sleep)

    with pytest.raises(StopFallback):
        palette.watch(tmp_path, values.append, fallback_interval=60.0)

    assert len(values) == 1
    assert sleeps == [60.0]


def test_theme_engine_has_no_unconditional_reload_timer_and_nonblocking_fileviews():
    qml = (REPO / "linux" / "ThemeEngine.qml").read_text(encoding="utf-8")

    # No repeating Timer in ThemeEngine.qml (all recovery timers must be one-shot).
    assert not re.search(r"Timer\s*\{[^}]*repeat\s*:\s*true", qml, re.S)
    # No FileView with blockLoading: true.
    assert "blockLoading: true" not in qml
    assert qml.count("blockLoading: false") >= 3
    # kdeWatch recovery is driven by onExited -> restartKdeWatch.
    assert re.search(r"id:\s*kdeWatch[\s\S]*?onExited:[\s\S]*?restartKdeWatch\.start\(\)", qml)
    # Parent-directory watcher for scheme.json and external accent files is wired.
    assert "watch-files" in qml


def test_xitu_core_uses_watch_live_instead_of_prune_timer():
    qml = (REPO / "linux" / "XituCore.qml").read_text(encoding="utf-8")
    assert "pruneProc" not in qml
    assert '"watch-live"' in qml
    assert "interval: 3000" not in qml
