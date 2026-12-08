import os
from datetime import datetime
from types import SimpleNamespace

import pytest


@pytest.mark.parametrize("directory_link", [False, True])
def test_symlink_escape_is_rejected(helper, library, tmp_path, monkeypatch, directory_link):
    outside = tmp_path / "outside"
    outside.mkdir()
    image = outside / "文件_20000101_010203.png"
    image.write_bytes(b"outside")
    month = library / "2000-01"
    if directory_link:
        month.symlink_to(outside, target_is_directory=True)
    else:
        month.mkdir()
        (month / image.name).symlink_to(image)

    def no_trash(*args, **kwargs):
        pytest.fail("must not call gio for a symlink")

    monkeypatch.setattr(helper.subprocess, "run", no_trash)
    assert not helper.is_owned(month / image.name)
    assert list(helper.owned_files(library)) == []
    assert helper.cmd_trash(month / image.name) == 1
    assert helper.cmd_sweep([]) == 0
    assert image.read_bytes() == b"outside"


@pytest.mark.parametrize("broken", ["{", "null", "[]", '"text"'])
def test_corrupted_settings_pause_sweep(helper, library, monkeypatch, capsys, broken):
    helper.SETTINGS_FILE.write_text(broken, encoding="utf-8")
    assert helper.load_settings()["_load_corrupted"]

    def no_scan(*args):
        pytest.fail("must not enumerate a fallback library")

    monkeypatch.setattr(helper, "owned_files", no_scan)
    assert helper.cmd_sweep([]) == 0
    assert capsys.readouterr().out.strip() == "0"
    assert helper.SETTINGS_FILE.read_text(encoding="utf-8") == broken
    assert "暂停自动清理" in helper.LOG_FILE.read_text(encoding="utf-8")


def test_fresh_import_with_old_display_date_is_kept(helper, library, sample_png, monkeypatch, capsys):
    when = datetime(2000, 1, 1, 1, 2, 3)
    image = helper.import_bytes(sample_png, "文件", when)
    assert helper._stamp_of(image.name)[0] == when
    assert image.stat().st_mtime > when.timestamp()

    def no_trash(*args, **kwargs):
        pytest.fail("must not trash a newly ingested file")

    monkeypatch.setattr(helper.subprocess, "run", no_trash)
    assert helper.cmd_sweep([]) == 0
    # 历史文件即使保留了原图 mtime，刚入库时的 ctime 仍保住它。
    os.utime(image, (when.timestamp(), when.timestamp()))
    assert helper.cmd_sweep([]) == 0
    assert capsys.readouterr().out.splitlines() == ["0", "0"]
    assert image.is_file()


def test_sweep_rechecks_ownership_before_trash(helper, library, sample_png, monkeypatch, capsys):
    image = helper.import_bytes(sample_png, "文件", datetime(2000, 1, 1))
    later = helper.time.time() + 31 * 86400
    monkeypatch.setattr(helper, "time", SimpleNamespace(time=lambda: later))
    checked = []

    def deny(path):
        checked.append(path)
        return False

    def no_trash(*args, **kwargs):
        pytest.fail("must respect the ownership recheck")

    monkeypatch.setattr(helper, "is_owned", deny)
    monkeypatch.setattr(helper.subprocess, "run", no_trash)
    assert helper.cmd_sweep([]) == 0
    assert checked == [image]
    assert capsys.readouterr().out.strip() == "0"
    assert image.is_file()
