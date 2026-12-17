"""PR 3 regressions for Omarchy, package distribution, and screenshot dedup."""

import io
import json
from pathlib import Path

import pytest
from PIL import Image

from conftest import make_image
from test_library import FakeWlPaste


def configure_omarchy(home, background, foreground):
    current = home / ".local/state/omarchy/current"
    theme = current / "theme"
    theme.mkdir(parents=True)
    (current / "theme.generation").write_text("1\n", encoding="utf-8")
    (current / "theme.name").write_text("test-theme\n", encoding="utf-8")
    (theme / "colors.toml").write_text(
        f'background = "{background}"\nforeground = "{foreground}"\n'
        'accent = "#777777"\nselection = "#777777"\n',
        encoding="utf-8",
    )
    (theme / "shell.toml").write_text('[popups]\ntext = "text"\n', encoding="utf-8")
    override = home / ".config/omarchy/shell.toml"
    override.parent.mkdir(parents=True)
    return override


@pytest.mark.parametrize("background", ["#000000", "#777777", "#ffffff"])
def test_omarchy_text_contrast_and_shell_overrides(helper, tmp_path, background):
    palette = helper.omarchy_palette
    if palette.tomllib is None:
        pytest.skip("TOML parser unavailable")
    foreground = "#ffffff" if background == "#000000" else "#000000"
    override = configure_omarchy(tmp_path, foreground, foreground)
    override.write_text(
        f'[popups]\nbackground = "{background}"\ntext = "{background}"\n'
        'border = "rgba(778899ff) rgb(112233) 45deg"\n',
        encoding="utf-8",
    )

    result = palette.read_palette(tmp_path)
    assert result["name"] == "test-theme"
    assert result["surface"] == background
    for ink, surface in [
        ("onSurface", "surface"), ("onSurfaceVariant", "surface"), ("onView", "viewSurface"),
        ("onButton", "surfaceContainer"), ("primary", "surface"), ("onSelection", "selection"),
    ]:
        assert palette.contrast(result[ink], result[surface]) >= 4.5
    assert palette.contrast(result["outlineVariant"], background) >= 3
    assert palette.contrast("#000000", "#ffffff") == 21


def test_watch_retries_then_reloads_replaced_override_and_theme(helper, tmp_path, monkeypatch):
    import shutil
    import threading
    import time

    palette = helper.omarchy_palette
    if palette.tomllib is None:
        pytest.skip("TOML parser unavailable")
    if not shutil.which("inotifywait"):
        pytest.skip("inotifywait unavailable")

    override = configure_omarchy(tmp_path, "#000000", "#ffffff")
    values = []
    calls = []
    real_read = palette.read_palette
    value_event = threading.Event()
    calls_at_five = threading.Event()
    stop_flag = threading.Event()

    def read(home):
        calls.append(home)
        if len(calls) >= 5:
            calls_at_five.set()
        return real_read(home)

    def emit(val):
        values.append(val)
        value_event.set()

    # Track spawned inotifywait processes so we can cleanly terminate the watcher thread.
    procs = []
    real_popen = palette.subprocess.Popen

    def tracked_popen(*args, **kwargs):
        p = real_popen(*args, **kwargs)
        procs.append(p)
        return p

    monkeypatch.setattr(palette, "read_palette", read)
    monkeypatch.setattr(palette.subprocess, "Popen", tracked_popen)

    def run_watch():
        try:
            palette.watch(tmp_path, emit, retry_delay=0.02, coalesce_delay=0.04)
        except Exception:
            if not stop_flag.is_set():
                raise

    thread = threading.Thread(target=run_watch, daemon=True)
    thread.start()
    try:
        # 1. Initial palette emitted.
        assert value_event.wait(timeout=3.0), "initial palette not emitted"
        assert len(values) == 1
        # Give inotifywait a brief moment to arm watches.
        deadline = time.monotonic() + 3.0
        while not procs and time.monotonic() < deadline:
            time.sleep(0.02)
        time.sleep(0.1)

        # 2. Broken TOML triggers 4 retries and keeps the last good palette.
        override.write_text("[popups\n", encoding="utf-8")
        assert calls_at_five.wait(timeout=3.0), f"expected 5 read calls, got {len(calls)}"
        time.sleep(0.15)
        assert len(values) == 1  # Keep last good palette.
        assert len(calls) == 5  # One initial read and four attempts for the broken change.

        # 3. Atomic replacement of override file reloads palette immediately.
        value_event.clear()
        replacement = override.with_suffix(".new")
        replacement.write_text('[popups]\nbackground = "#777"\n', encoding="utf-8")
        replacement.replace(override)
        assert value_event.wait(timeout=3.0), "atomic override replacement not detected"
        assert len(values) == 2

        # 4. Removing override and swapping current/theme directory re-arms and reloads.
        value_event.clear()
        override.unlink()
        current = tmp_path / ".local/state/omarchy/current"
        (current / "theme").rename(current / "old-theme")
        (current / "theme").mkdir()
        (current / "theme/colors.toml").write_text(
            'background = "#ffffff"\nforeground = "#000000"\n', encoding="utf-8",
        )
        (current / "theme.generation").write_text("2\n", encoding="utf-8")
        (current / "theme.name").write_text("next-theme\n", encoding="utf-8")
        assert value_event.wait(timeout=3.0), "theme directory swap not detected"
        # Wait briefly in case a second coalesced read completes.
        deadline = time.monotonic() + 2.0
        while values[-1]["name"] != "next-theme" and time.monotonic() < deadline:
            time.sleep(0.05)
    finally:
        stop_flag.set()
        for p in list(procs):
            if p.poll() is None:
                p.terminate()
        thread.join(timeout=3.0)

    assert (values[0]["name"], values[0]["surface"]) == ("test-theme", "#000000")
    assert (values[1]["name"], values[1]["surface"]) == ("test-theme", "#777777")
    assert (values[-1]["name"], values[-1]["surface"]) == ("next-theme", "#ffffff")


def test_missing_tomllib_keeps_cli_usable(helper, tmp_path, monkeypatch):
    monkeypatch.setattr(helper.omarchy_palette, "tomllib", None)
    monkeypatch.setattr(helper, "HOME", tmp_path)
    assert helper.main(["omarchy-palette"]) == 1
    assert helper.main(["watch-omarchy"]) == 0


def test_omarchy_default_only_without_theme(helper, monkeypatch, capsys):
    monkeypatch.delenv("OMARCHY_PATH", raising=False)
    assert helper.current_theme_id() == "polaroid-blue"
    assert dict(helper.list_themes())["omarchy"] == "跟随 Omarchy"
    assert helper.main(["theme-list", "--json"]) == 0
    assert {"id": "omarchy", "name": "跟随 Omarchy"} in json.loads(capsys.readouterr().out)

    monkeypatch.setenv("OMARCHY_PATH", "/opt/omarchy")
    assert helper.main(["theme-current"]) == 0
    assert json.loads(capsys.readouterr().out)["id"] == "omarchy"
    assert not helper.SETTINGS_FILE.exists()

    helper.save_settings({"Theme": "linen", "Collect": "own"})
    original = helper.SETTINGS_FILE.read_bytes()
    assert helper.main(["theme-current"]) == 0
    assert json.loads(capsys.readouterr().out)["id"] == "linen"
    assert helper.SETTINGS_FILE.read_bytes() == original

    helper.save_settings({"Collect": "own"})
    assert helper.current_theme_id() == "omarchy"
    helper.save_settings({"Theme": None})
    assert helper.current_theme_id() == "polaroid-blue"


@pytest.mark.parametrize("clipboard_first", [True, False])
@pytest.mark.parametrize("created", [True, False])
def test_auto_import_and_clip_dedupe_in_both_orders(
    helper, library, tmp_path, monkeypatch, capsys, sample_png, clipboard_first, created
):
    screenshots = tmp_path / "screenshots"
    screenshots.mkdir()
    monkeypatch.setenv("XITU_SCREENSHOT_DIR", str(screenshots))
    monkeypatch.setattr(helper, "wait_stable", lambda _: True)
    monkeypatch.setattr(helper.subprocess, "run", FakeWlPaste(["image/png"], {"image/png": sample_png}))

    path = screenshots / "system-shot.png"
    other_encoding = io.BytesIO()
    with Image.open(io.BytesIO(sample_png)) as image:
        image.convert("RGBA").save(other_encoding, format="PNG", compress_level=0)
    path.write_bytes(other_encoding.getvalue())
    assert path.read_bytes() != sample_png
    file_import = lambda: helper.cmd_auto_import(path, created=created)
    first, second = (helper.cmd_clip, file_import) if clipboard_first else (file_import, helper.cmd_clip)
    assert first() == 0
    assert capsys.readouterr().out.strip()
    assert second() == 0
    assert capsys.readouterr().out == ""
    assert len(list(helper.owned_files(library))) == 1

    path.write_bytes(make_image(color=(50, 60, 70)))
    assert file_import() == 0
    assert len(list(helper.owned_files(library))) == 2


def test_manifest_lists_all_runtime_python_modules():
    linux = Path(__file__).resolve().parents[1]
    entries = {line.split("#", 1)[0].strip() for line in (linux / "manifest.txt").read_text().splitlines()}
    expected = {path.relative_to(linux.parent).as_posix() for path in (linux / "xitu_lib").rglob("*.py")}
    assert expected
    assert expected <= entries
