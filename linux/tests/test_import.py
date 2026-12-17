"""进图库：解码、命名、去重、各个 import 入口。"""

import base64
import io
import json
import os
import threading
from datetime import datetime
from http.server import BaseHTTPRequestHandler, HTTPServer

import pytest
from PIL import Image

from conftest import make_image


# ---- to_png ----

def test_to_png_keeps_png_bytes_unchanged(helper, sample_png):
    assert helper.to_png(sample_png) == sample_png


def test_to_png_converts_jpeg(helper, sample_jpeg):
    out = helper.to_png(sample_jpeg)
    with Image.open(io.BytesIO(out)) as im:
        assert im.format == "PNG"
        assert im.size == (8, 6)


def test_to_png_converts_cmyk_to_rgba(helper):
    out = helper.to_png(make_image("JPEG", mode="CMYK"))
    with Image.open(io.BytesIO(out)) as im:
        assert im.format == "PNG"
        assert im.mode == "RGBA"


def test_to_png_rejects_truncated_png(helper):
    big = make_image("PNG", size=(64, 64), color=(1, 2, 3))
    with pytest.raises(helper.ImageDecodeError):
        helper.to_png(big[: len(big) // 2])


def test_to_png_rejects_garbage(helper):
    with pytest.raises(helper.ImageDecodeError):
        helper.to_png(b"not an image")


# ---- 命名 ----

WHEN = datetime(2026, 3, 4, 5, 6, 7)


def test_unique_named_counts_from_two(helper, tmp_path):
    d = tmp_path / "2026-03"
    first = helper.unique_named(d, "截图", WHEN)
    assert first.name == "截图_20260304_050607.png"
    first.write_bytes(b"x")
    second = helper.unique_named(d, "截图", WHEN)
    assert second.name == "截图_20260304_050607_2.png"
    second.write_bytes(b"x")
    assert helper.unique_named(d, "截图", WHEN).name == "截图_20260304_050607_3.png"


def test_unique_path_uses_month_folder(helper, tmp_path):
    p = helper.unique_path(tmp_path, "文件", WHEN)
    assert p.parent == tmp_path / "2026-03"


@pytest.mark.parametrize("name, ok", [
    ("截图_20260304_050607.png", True),
    ("剪贴板_20260304_050607_12.PNG", True),
    ("其他_20260304_050607.png", True),
    ("截图_2026034_050607.png", False),
    ("random.png", False),
    ("截图_20260304_050607.jpg", False),
])
def test_name_pattern(helper, name, ok):
    assert (helper.NAME_PATTERN.match(name) is not None) == ok


def test_is_owned(helper, library):
    (library / "2026-03").mkdir()
    (library / "收藏").mkdir()
    (library / "misc").mkdir()
    assert helper.is_owned(library / "2026-03" / "截图_20260304_050607.png")
    assert helper.is_owned(library / "收藏" / "截图_20260304_050607.png")
    assert not helper.is_owned(library / "misc" / "截图_20260304_050607.png")
    assert not helper.is_owned(library / "2026-03" / "holiday.png")
    assert not helper.is_owned(library / "截图_20260304_050607.png")
    assert not helper.is_owned(library.parent / "2026-03" / "截图_20260304_050607.png")


# ---- import_bytes ----

def test_import_bytes_writes_png_into_month_folder(helper, library, sample_png):
    p = helper.import_bytes(sample_png, "截图", WHEN)
    assert p == library / "2026-03" / "截图_20260304_050607.png"
    assert p.read_bytes() == sample_png
    assert not p.with_suffix(".tmp").exists()


def test_import_bytes_dedupes_same_content(helper, library, sample_png):
    first = helper.import_bytes(sample_png, "截图", WHEN)
    second = helper.import_bytes(sample_png, "剪贴板", datetime(2026, 5, 1))
    assert second == first
    assert len(list(helper.owned_files(library))) == 1


def test_import_bytes_dedupes_after_jpeg_conversion(helper, library, sample_jpeg):
    first = helper.import_bytes(sample_jpeg, "拖入", WHEN)
    assert helper.import_bytes(sample_jpeg, "拖入", WHEN) == first


def test_import_bytes_different_content_gets_suffix(helper, library):
    a = helper.import_bytes(make_image(color=(1, 1, 1)), "截图", WHEN)
    b = helper.import_bytes(make_image(color=(2, 2, 2)), "截图", WHEN)
    assert a.name == "截图_20260304_050607.png"
    assert b.name == "截图_20260304_050607_2.png"


def test_import_bytes_unknown_label_becomes_other(helper, library, sample_png):
    p = helper.import_bytes(sample_png, "whatever", WHEN)
    assert p.name.startswith("其他_")


def test_import_bytes_bad_data_returns_none(helper, library):
    assert helper.import_bytes(b"\x89PNG\r\n\x1a\nbroken", "截图", WHEN) is None
    assert list(library.rglob("*")) == []


def test_hash_cache_is_written_and_reused(helper, library, sample_png, monkeypatch):
    helper.import_bytes(sample_png, "截图", WHEN)
    other = make_image(color=(9, 9, 9))
    helper.import_bytes(other, "截图", WHEN)
    helper.find_by_hash(library, "0" * 64)   # 刚写进去的那张这时才进缓存
    assert len(json.loads(helper.HASH_CACHE.read_text(encoding="utf-8"))) == 2
    # 缓存命中后不该再读文件内容
    calls = []
    real = helper.sha256_bytes
    monkeypatch.setattr(helper, "sha256_bytes", lambda d: calls.append(len(d)) or real(d))
    helper.find_by_hash(library, real(sample_png))
    assert calls == []


def test_import_bytes_inserts_into_hash_cache_immediately(helper, library, sample_png, monkeypatch):
    first = helper.import_bytes(sample_png, "截图", WHEN)
    cache = json.loads(helper.HASH_CACHE.read_text(encoding="utf-8"))
    assert str(first) in cache
    assert cache[str(first)]["hash"] == helper.sha256_bytes(sample_png)

    # Next import must not re-read the already-cached first file.
    read_paths = []
    real_read_bytes = type(first).read_bytes

    def track_read(self):
        read_paths.append(self)
        return real_read_bytes(self)

    monkeypatch.setattr(type(first), "read_bytes", track_read)
    second = helper.import_bytes(make_image(color=(12, 34, 56)), "文件", WHEN)
    assert first not in read_paths
    cache_after = json.loads(helper.HASH_CACHE.read_text(encoding="utf-8"))
    assert str(first) in cache_after and str(second) in cache_after


def test_find_by_hash_fast_path_skips_scan_and_clean_rewrite(helper, library, sample_png, monkeypatch):
    first = helper.import_bytes(sample_png, "截图", WHEN)
    digest = helper.sha256_bytes(sample_png)

    monkeypatch.setattr(helper, "owned_files", lambda root: (_ for _ in ()).throw(AssertionError("should not scan")))
    monkeypatch.setattr(helper, "_save_hash_cache", lambda cache: (_ for _ in ()).throw(AssertionError("should not rewrite")))
    assert helper.find_by_hash(library, digest) == first


def test_find_by_hash_skips_rewrite_when_clean_on_miss(helper, library, sample_png, monkeypatch):
    helper.import_bytes(sample_png, "截图", WHEN)
    monkeypatch.setattr(helper, "_save_hash_cache", lambda cache: (_ for _ in ()).throw(AssertionError("should not rewrite")))
    assert helper.find_by_hash(library, "0" * 64) is None


def test_find_by_hash_fallback_exits_early_and_preserves_unvisited_cache(helper, library, monkeypatch):
    a = helper.import_bytes(make_image(color=(1, 2, 3)), "截图", WHEN)
    b = helper.import_bytes(make_image(color=(4, 5, 6)), "截图", WHEN)
    c = helper.import_bytes(make_image(color=(7, 8, 9)), "截图", WHEN)
    # Remove `a` from cache so find_by_hash must fall back to scanning owned_files.
    cache = json.loads(helper.HASH_CACHE.read_text(encoding="utf-8"))
    del cache[str(a)]
    helper.HASH_CACHE.write_text(json.dumps(cache, ensure_ascii=False), encoding="utf-8")

    visited = []

    def ordered_owned(root):
        for p in (a, b, c):
            visited.append(p)
            yield p

    monkeypatch.setattr(helper, "owned_files", ordered_owned)
    hit = helper.find_by_hash(library, helper.sha256_bytes(a.read_bytes()))
    assert hit == a
    assert visited == [a]
    updated = json.loads(helper.HASH_CACHE.read_text(encoding="utf-8"))
    assert set(updated) == {str(a), str(b), str(c)}


def test_owned_files_rejects_symlinks_and_non_regular_entries(helper, library, tmp_path, sample_png):
    outside = tmp_path / "outside"
    outside.mkdir()
    outside_img = outside / "截图_20260304_050607.png"
    outside_img.write_bytes(sample_png)

    # Real owned file
    real = helper.import_bytes(sample_png, "截图", WHEN)

    # Symlinked month folder and favorites folder
    (library / "2026-04").symlink_to(outside, target_is_directory=True)
    (library / "收藏").symlink_to(outside, target_is_directory=True)

    # Symlinked PNG file and directory disguised as a PNG inside a valid month folder
    month = library / "2026-03"
    (month / "文件_20260304_050608.png").symlink_to(outside_img)
    (month / "文件_20260304_050609.png").mkdir()

    assert list(helper.owned_files(library)) == [real]

    # Symlinked library root itself must yield nothing
    root_link = tmp_path / "library-link"
    root_link.symlink_to(library, target_is_directory=True)
    assert list(helper.owned_files(root_link)) == []


# ---- 命令入口 ----

def test_cmd_import_uses_file_mtime(helper, library, tmp_path, sample_png, capsys):
    src = tmp_path / "shot.png"
    src.write_bytes(sample_png)
    stamp = WHEN.timestamp()
    os.utime(src, (stamp, stamp))
    assert helper.cmd_import(str(src), "截图") == 0
    out = capsys.readouterr().out.strip()
    assert out == str(library / "2026-03" / "截图_20260304_050607.png")


def test_cmd_import_owned_file_returns_itself(helper, library, sample_png, capsys):
    p = helper.import_bytes(sample_png, "截图", WHEN)
    capsys.readouterr()
    assert helper.cmd_import(str(p), "文件") == 0
    assert capsys.readouterr().out.strip() == str(p.resolve())


def test_cmd_import_bad_file_fails(helper, library, tmp_path, capsys):
    src = tmp_path / "bad.png"
    src.write_bytes(b"nope")
    assert helper.cmd_import(str(src), "文件") == 1
    assert "解不开" in capsys.readouterr().err


def test_cmd_import_b64(helper, library, sample_png, monkeypatch, capsys):
    monkeypatch.setattr("sys.stdin", io.TextIOWrapper(io.BytesIO(base64.b64encode(sample_png))))
    assert helper.cmd_import_b64("拖入") == 0
    out = capsys.readouterr().out.strip()
    assert os.path.basename(out).startswith("拖入_")


def test_cmd_import_b64_wrapped_at_limit(helper, library, sample_png, monkeypatch):
    assert helper._size_limit_message() == "图片超过 30 MB"
    data = sample_png.ljust(3072, b"\0")
    monkeypatch.setattr(helper, "FETCH_MAX", len(data))
    encoded = base64.b64encode(data)
    raw = b"\r\n".join(encoded[i:i + 64] for i in range(0, len(encoded), 64)) + b"\r\n\r\n"
    monkeypatch.setattr("sys.stdin", io.TextIOWrapper(io.BytesIO(raw)))
    assert helper.cmd_import_b64("拖入") == 0


def test_cmd_import_b64_empty(helper, library, monkeypatch, capsys):
    monkeypatch.setattr("sys.stdin", io.TextIOWrapper(io.BytesIO(b"")))
    assert helper.cmd_import_b64("拖入") == 1


# ---- fetch ----

@pytest.mark.parametrize("url", ["file:///etc/passwd", "ftp://example.com/a.png", "http://", "a.png"])
def test_fetch_rejects_non_http(helper, url, capsys):
    assert helper.cmd_fetch(url) == 1
    assert "http(s)" in capsys.readouterr().err


@pytest.fixture
def image_server(sample_png, monkeypatch):
    for var in ("http_proxy", "HTTP_PROXY", "https_proxy", "HTTPS_PROXY", "all_proxy", "ALL_PROXY"):
        monkeypatch.delenv(var, raising=False)
    routes = {
        "/a.png": ("image/png", sample_png),
        "/page.html": ("text/html", b"<html></html>"),
    }

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path == "/to-file":
                self.send_response(302)
                self.send_header("Location", "file:///etc/passwd")
                self.end_headers()
                return
            ctype, body = routes.get(self.path, ("text/plain", b""))
            self.send_response(200 if self.path in routes else 404)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *args):
            pass

    server = HTTPServer(("127.0.0.1", 0), Handler)
    t = threading.Thread(target=server.serve_forever, daemon=True)
    t.start()
    yield f"http://127.0.0.1:{server.server_port}"
    server.shutdown()


def test_fetch_downloads_into_library(helper, library, image_server, sample_png, capsys):
    assert helper.cmd_fetch(image_server + "/a.png") == 0
    out = capsys.readouterr().out.strip()
    assert os.path.basename(out).startswith("拖入_")
    with open(out, "rb") as f:
        assert f.read() == sample_png
    assert list((helper.DATA / "fetch-tmp").iterdir()) == []


def test_fetch_rejects_non_image(helper, library, image_server, capsys):
    assert helper.cmd_fetch(image_server + "/page.html") == 1
    assert "不是图片" in capsys.readouterr().err


def test_fetch_refuses_redirect_to_file(helper, library, image_server, capsys):
    assert helper.cmd_fetch(image_server + "/to-file") == 1
    assert list(library.rglob("*.png")) == []


def test_fetch_rejects_oversized(helper, library, image_server, monkeypatch, capsys):
    monkeypatch.setattr(helper, "FETCH_MAX", 10)
    assert helper.cmd_fetch(image_server + "/a.png") == 1
    assert "图片超过 10 字节" in capsys.readouterr().err


# ---- 像素与输入大小上限 ----

def test_tall_screenshot_and_limit_boundaries(helper, monkeypatch):
    monkeypatch.setattr(Image, "MAX_IMAGE_PIXELS", Image.MAX_IMAGE_PIXELS)
    buf = io.BytesIO()
    Image.new("1", (1920, 20000)).save(buf, "PNG")
    png = buf.getvalue()
    assert helper.to_png(png) == png
    assert Image.MAX_IMAGE_PIXELS == 100_000_000
    helper._validate_image_dimensions(1, 32_768)
    helper._validate_image_dimensions(10_000, 10_000)
    monkeypatch.setitem(__import__("sys").modules, "PIL", None)
    assert helper.to_png(png) == png


def test_to_png_rejects_oversized_dimension_before_load(helper, monkeypatch):
    monkeypatch.setattr(Image, "MAX_IMAGE_PIXELS", Image.MAX_IMAGE_PIXELS)
    wide = make_image("PNG", size=(32_769, 4))
    load_called = False

    def fail_load(self):
        nonlocal load_called
        load_called = True
        raise AssertionError("im.load() should not be called for oversized dimensions")

    monkeypatch.setattr(Image.Image, "load", fail_load)
    with pytest.raises(helper.ImageDecodeError, match="尺寸超过上限.*32768"):
        helper.to_png(wide)
    assert not load_called


def test_to_png_rejects_oversized_pixel_count_before_load(helper, monkeypatch):
    monkeypatch.setattr(Image, "MAX_IMAGE_PIXELS", Image.MAX_IMAGE_PIXELS)
    # A one-bit PNG keeps the 100 MP boundary test small.
    buf = io.BytesIO()
    Image.new("1", (10_001, 10_000)).save(buf, "PNG")
    img = buf.getvalue()
    load_called = False

    def fail_load(self):
        nonlocal load_called
        load_called = True
        raise AssertionError("im.load() should not be called for oversized pixel count")

    monkeypatch.setattr(Image.Image, "load", fail_load)
    with pytest.raises(helper.ImageDecodeError, match="像素数超过上限.*100000000"):
        helper.to_png(img)
    assert not load_called


def test_to_png_converts_decompression_bomb_error(helper, monkeypatch):
    monkeypatch.setattr(Image, "MAX_IMAGE_PIXELS", Image.MAX_IMAGE_PIXELS)
    monkeypatch.setattr(helper, "MAX_IMAGE_PIXELS", 100)
    bomb = make_image("PNG", size=(20, 20))  # 400 px > 2 * 100 -> Pillow DecompressionBombError
    with pytest.raises(helper.ImageDecodeError, match="像素数超过上限"):
        helper.to_png(bomb)


def test_to_png_without_pillow_validates_ihdr_dimensions(helper, sample_png, monkeypatch):
    wide = make_image("PNG", size=(20, 4))
    many = make_image("PNG", size=(12, 12))
    monkeypatch.setitem(__import__("sys").modules, "PIL", None)
    monkeypatch.setattr(helper, "MAX_IMAGE_DIM", 16)
    monkeypatch.setattr(helper, "MAX_IMAGE_PIXELS", 100)

    assert helper.to_png(sample_png) == sample_png
    with pytest.raises(helper.ImageDecodeError, match="尺寸超过上限"):
        helper.to_png(wide)
    with pytest.raises(helper.ImageDecodeError, match="像素数超过上限"):
        helper.to_png(many)


@pytest.mark.parametrize("size", [(12, 12), (20, 20)])
def test_pixel_hash_rejects_oversized_before_convert(helper, monkeypatch, size):
    monkeypatch.setattr(Image, "MAX_IMAGE_PIXELS", Image.MAX_IMAGE_PIXELS)
    monkeypatch.setattr(helper, "MAX_IMAGE_PIXELS", 100)
    img = make_image("PNG", size=size)

    def fail_convert(self, *args, **kwargs):
        raise AssertionError("image.convert() should not be called for oversized images")

    def fail_tobytes(self, *args, **kwargs):
        raise AssertionError("rgba.tobytes() should not be called for oversized images")

    monkeypatch.setattr(Image.Image, "convert", fail_convert)
    monkeypatch.setattr(Image.Image, "tobytes", fail_tobytes)
    with pytest.raises(helper.ImageDecodeError, match="像素数超过上限"):
        helper.pixel_hash(img)


@pytest.mark.parametrize("fmt", ["PNG", "JPEG", "WEBP", "GIF", "BMP", "TIFF"])
def test_to_png_preserves_valid_formats_under_limits(helper, fmt):
    raw = make_image(fmt, size=(10, 8))
    out = helper.to_png(raw)
    with Image.open(io.BytesIO(out)) as im:
        assert im.format == "PNG"
        assert im.size == (10, 8)


def test_cmd_import_b64_stops_reading_early_when_oversized(helper, library, monkeypatch, capsys):
    monkeypatch.setattr(helper, "FETCH_MAX", 64)

    class TrackingStream:
        def __init__(self, total):
            self.remaining = total
            self.bytes_read = 0

        def read(self, size=-1):
            if self.remaining <= 0:
                return b""
            n = self.remaining if size is None or size < 0 else min(size, self.remaining)
            self.remaining -= n
            self.bytes_read += n
            return b"A" * n

    stream = TrackingStream(10_000)
    fake_stdin = type("FakeStdin", (), {"buffer": stream})()
    monkeypatch.setattr("sys.stdin", fake_stdin)
    monkeypatch.setattr(
        base64,
        "b64decode",
        lambda *a, **kw: (_ for _ in ()).throw(AssertionError("b64decode should not be called")),
    )

    assert helper.cmd_import_b64("拖入") == 1
    assert "图片超过 64 字节" in capsys.readouterr().err
    assert stream.bytes_read <= helper._b64_read_limit() + 1
    assert stream.bytes_read < 10_000
    assert list(library.rglob("*.png")) == []


def test_cmd_import_rejects_oversized_file_without_reading(helper, library, tmp_path, monkeypatch, capsys):
    monkeypatch.setattr(helper, "FETCH_MAX", 64)
    monkeypatch.setattr(helper, "wait_stable", lambda _: True)
    src = tmp_path / "huge.png"
    src.write_bytes(b"X" * 200)

    real_open = open

    def guard_open(file, *args, **kwargs):
        if os.fspath(file) == str(src):
            raise AssertionError("oversized file should not be opened after stat check")
        return real_open(file, *args, **kwargs)

    monkeypatch.setattr("builtins.open", guard_open)
    assert helper.cmd_import(str(src), "文件") == 1
    assert "图片超过 64 字节" in capsys.readouterr().err
    assert list(library.rglob("*.png")) == []


@pytest.mark.parametrize("created", [True, False])
def test_cmd_auto_import_rejects_oversized_file(helper, library, monkeypatch, capsys, created):
    shots = helper.pictures_dir() / "Screenshots"
    shots.mkdir()
    shot = shots / "huge.png"
    shot.write_bytes(b"X" * 200)
    monkeypatch.setattr(helper, "FETCH_MAX", 64)
    monkeypatch.setattr(helper, "wait_stable", lambda _: True)

    assert helper.cmd_auto_import(str(shot), created=created) == 1
    assert "图片超过 64 字节" in capsys.readouterr().err
    assert list(library.rglob("*.png")) == []


def test_clipboard_read_error_closes_pipe_before_reaping(helper, monkeypatch):
    from unittest.mock import Mock

    proc = Mock()
    proc.stdout.fileno.side_effect = ValueError
    proc.stdout.read.side_effect = RuntimeError("read failed")
    monkeypatch.setattr(helper.subprocess, "Popen", lambda *a, **kw: proc)
    with pytest.raises(RuntimeError, match="read failed"):
        helper._read_clipboard_image("image/png")
    assert [call[0] for call in proc.mock_calls[-3:]] == ["stdout.close", "terminate", "wait"]


def test_cmd_clip_rejects_oversized_stream_and_terminates_process(helper, library, monkeypatch, capsys):
    monkeypatch.setattr(helper, "FETCH_MAX", 64)
    monkeypatch.setattr(helper, "clip_types", lambda: ["image/png"])

    class TrackingStream:
        def __init__(self, total):
            self.remaining = total
            self.bytes_read = 0
            self.closed = False

        def read(self, size=-1):
            if self.remaining <= 0:
                return b""
            n = self.remaining if size is None or size < 0 else min(size, self.remaining)
            self.remaining -= n
            self.bytes_read += n
            return b"A" * n

        def close(self):
            self.closed = True

    class FakeProc:
        def __init__(self):
            self.stdout = TrackingStream(10_000)
            self.terminated = False

        def terminate(self):
            self.terminated = True

        def kill(self):
            self.terminated = True

        def wait(self, timeout=None):
            return 0

    proc = FakeProc()
    monkeypatch.setattr(helper.subprocess, "Popen", lambda *a, **kw: proc)

    assert helper.cmd_clip() == 1
    assert "图片超过 64 字节" in capsys.readouterr().err
    assert proc.terminated
    assert proc.stdout.closed
    assert proc.stdout.bytes_read <= 65
    assert list(library.rglob("*.png")) == []


def test_fetch_rejects_oversized_pixel_dimensions(helper, library, monkeypatch, capsys):
    monkeypatch.setattr(Image, "MAX_IMAGE_PIXELS", Image.MAX_IMAGE_PIXELS)
    for var in ("http_proxy", "HTTP_PROXY", "https_proxy", "HTTPS_PROXY", "all_proxy", "ALL_PROXY"):
        monkeypatch.delenv(var, raising=False)
    bomb = make_image("PNG", size=(20, 20))

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            self.send_response(200)
            self.send_header("Content-Type", "image/png")
            self.send_header("Content-Length", str(len(bomb)))
            self.end_headers()
            self.wfile.write(bomb)

        def log_message(self, *args):
            pass

    server = HTTPServer(("127.0.0.1", 0), Handler)
    t = threading.Thread(target=server.serve_forever, daemon=True)
    t.start()
    try:
        monkeypatch.setattr(helper, "MAX_IMAGE_PIXELS", 100)
        assert helper.cmd_fetch(f"http://127.0.0.1:{server.server_port}/bomb.png") == 1
        err = capsys.readouterr().err
        assert "解不开" in err
        assert "像素数超过上限" in err
        assert list(library.rglob("*.png")) == []
        assert list((helper.DATA / "fetch-tmp").iterdir()) == []
    finally:
        server.shutdown()



@pytest.mark.parametrize("label", ["文件", "拖入"])
def test_plain_import_skips_pixel_hash(helper, library, sample_png, monkeypatch, label):
    monkeypatch.setattr(helper, "pixel_hash", lambda data: pytest.fail("unexpected pixel decode"))
    first = helper.import_bytes(sample_png, label, WHEN)
    assert first.is_file()
    assert helper.import_bytes(sample_png, label, WHEN) == first
